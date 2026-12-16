using System;
using System.Collections.Generic;
using Explorator.Config;
using Explorator.Core.Authority;
using Explorator.Core.Enums;
using Explorator.Core.Identifiers;
using Explorator.Core.Optimization.Pooling;
using Explorator.Core.Optimization.Spatial;
using UnityEngine;

namespace Explorator.Modules.SituationalAwarenessUI
{
    /// <summary>
    /// Projects dynamic FOV cones and pooled minimap markers under Team-Synchronized Dual Minimap Visibility Rules
    /// (GDO v1.0 Sections 5 &amp; 6 + Shared Direct Line-of-Sight Amendment):
    /// - Per-Enemy 2-Bit Mask (<c>DirectSightBitmask</c>):
    ///   - Bit 0 (1 &lt;&lt; 0): Unobstructed Direct Line-of-Sight from Player 1 within range &amp; 3D look cone.
    ///   - Bit 1 (1 &lt;&lt; 1): Unobstructed Direct Line-of-Sight from Player 2 within range &amp; 3D look cone.
    /// - Display Rule (Shared on BOTH players' minimaps): <c>(DirectSightBitmask != 0) || IsManuallyTagged</c>.
    /// - Hide Rule: Untagged enemies vanish immediately from BOTH minimaps when <c>DirectSightBitmask == 0</c>.
    /// - Delta Replication: Broadcasts <see cref="DirectSightBitmaskReplicationState"/> strictly on bitmask transitions.
    /// </summary>
    public sealed class TaggedTargetFovProjector : ITaggedTargetFovProjector
    {
        private struct DirectSightCacheEntry
        {
            public double LastCheckedTime;
            public Vector3 LastEyePosition;
            public Vector3 LastTargetPosition;
            public bool HasClearLoS;
        }

        private readonly IGameBalanceConfigProvider _configProvider;
        private readonly ISpatialPartitioningService _spatialService;
        private readonly IDomainPoolRegistry _poolRegistry;
        private readonly IManualTaggingService _taggingService;
        private readonly Func<SimEntityId, TaggedTargetTelemetry> _telemetryLookup;
        private readonly ITagLineOfSightValidator _losValidator;
        private readonly INetworkAuthority _authority;

        private readonly List<MinimapEntitySpatialRecord> _spatialQueryScratch = new List<MinimapEntitySpatialRecord>(32);
        private readonly Dictionary<SimEntityId, DirectSightCacheEntry> _p1LoSCache = new Dictionary<SimEntityId, DirectSightCacheEntry>(32);
        private readonly Dictionary<SimEntityId, DirectSightCacheEntry> _p2LoSCache = new Dictionary<SimEntityId, DirectSightCacheEntry>(32);
        private readonly Dictionary<SimEntityId, byte> _directSightBitmasks = new Dictionary<SimEntityId, byte>(32);
        private readonly Dictionary<SimEntityId, byte> _nextBitmasksScratch = new Dictionary<SimEntityId, byte>(32);
        private readonly List<SimEntityId> _staleIdsScratch = new List<SimEntityId>(32);

        public int ActiveDirectSightCount { get; private set; }
        public int LastDirectSightLosRaycastCount { get; private set; }

        public TaggedTargetFovProjector(
            IGameBalanceConfigProvider configProvider,
            ISpatialPartitioningService spatialService,
            IDomainPoolRegistry poolRegistry,
            IManualTaggingService taggingService,
            Func<SimEntityId, TaggedTargetTelemetry> telemetryLookup,
            ITagLineOfSightValidator losValidator = null,
            INetworkAuthority authority = null)
        {
            _configProvider = configProvider ?? throw new ArgumentNullException(nameof(configProvider));
            _spatialService = spatialService ?? throw new ArgumentNullException(nameof(spatialService));
            _poolRegistry = poolRegistry ?? throw new ArgumentNullException(nameof(poolRegistry));
            _taggingService = taggingService ?? throw new ArgumentNullException(nameof(taggingService));
            _telemetryLookup = telemetryLookup ?? throw new ArgumentNullException(nameof(telemetryLookup));
            _losValidator = losValidator;
            _authority = authority;
        }

        public byte GetDirectSightBitmask(SimEntityId targetEntityId)
        {
            return targetEntityId.IsValid && _directSightBitmasks.TryGetValue(targetEntityId, out byte mask)
                ? mask
                : (byte)0;
        }

        public void ApplyReplicatedDirectSightBitmask(in DirectSightBitmaskReplicationState state)
        {
            if (!state.TargetEntityId.IsValid)
            {
                return;
            }

            if (state.DirectSightBitmask == 0)
            {
                _directSightBitmasks.Remove(state.TargetEntityId);
            }
            else
            {
                _directSightBitmasks[state.TargetEntityId] = state.DirectSightBitmask;
            }
        }

        public int CollectTaggedFovCones(
            Vector3 viewerWorldPosition,
            float minimapZoomMeters,
            List<TaggedFovConeProjection> destination,
            bool clearDestination = true)
        {
            if (destination == null)
            {
                throw new ArgumentNullException(nameof(destination));
            }

            if (clearDestination)
            {
                destination.Clear();
            }

            if (_taggingService.ActiveTagCount == 0)
            {
                return 0;
            }

            SituationalAwarenessUIConfig uiCfg = _configProvider.Current.SituationalAwarenessUI;
            float zoom = minimapZoomMeters > 0f ? minimapZoomMeters : uiCfg.DefaultMinimapZoomMeters;
            int found = _spatialService.MinimapEntities.QueryRadius(viewerWorldPosition, zoom, _spatialQueryScratch);

            int added = 0;
            for (int i = 0; i < found; i++)
            {
                MinimapEntitySpatialRecord rec = _spatialQueryScratch[i];

                if (!rec.IsManuallyTagged || !_taggingService.TryGetTag(rec.EntityId, out ManualTagRecord tag))
                {
                    continue;
                }

                TaggedTargetTelemetry telemetry = _telemetryLookup(rec.EntityId);
                if (!telemetry.Exists || !telemetry.IsActiveThreat)
                {
                    continue;
                }

                destination.Add(new TaggedFovConeProjection(
                    tag.TagId,
                    rec.EntityId,
                    telemetry.WorldPosition,
                    telemetry.ForwardDirection,
                    telemetry.VisionRangeMeters,
                    telemetry.VisionHalfAngleDegrees,
                    telemetry.AlertTier,
                    MinimapVisibilitySource.PersistentManualTag,
                    GetDirectSightBitmask(rec.EntityId)));
                added++;
            }

            return added;
        }

        public int CollectVisibleFovConesWithDirectSight(
            Vector3 viewerEyePosition,
            Vector3 viewerLookDirection3D,
            Vector3 viewerWorldPosition,
            float minimapZoomMeters,
            double currentTimeSeconds,
            List<TaggedFovConeProjection> destination,
            bool clearDestination = true)
        {
            var singlePose = new OperativeSightPose(PlayerSlotId.Player1, viewerEyePosition, viewerLookDirection3D, isActive: true);
            OperativeSightPose inactiveP2 = OperativeSightPose.Inactive;
            return CollectVisibleFovConesForTeamDirectSight(
                in singlePose,
                in inactiveP2,
                viewerWorldPosition,
                minimapZoomMeters,
                currentTimeSeconds,
                destination,
                clearDestination);
        }

        public int CollectVisibleFovConesForTeamDirectSight(
            in OperativeSightPose player1Sight,
            in OperativeSightPose player2Sight,
            Vector3 minimapCenterWorldPosition,
            float minimapZoomMeters,
            double currentTimeSeconds,
            List<TaggedFovConeProjection> destination,
            bool clearDestination = true)
        {
            if (destination == null)
            {
                throw new ArgumentNullException(nameof(destination));
            }

            if (clearDestination)
            {
                destination.Clear();
            }

            SituationalAwarenessUIConfig uiCfg = _configProvider.Current.SituationalAwarenessUI;
            float zoom = minimapZoomMeters > 0f ? minimapZoomMeters : uiCfg.DefaultMinimapZoomMeters;

            EvaluateTeamDirectSightBitmasks(in player1Sight, in player2Sight, uiCfg, currentTimeSeconds);

            int found = _spatialService.MinimapEntities.QueryRadius(minimapCenterWorldPosition, zoom, _spatialQueryScratch);
            ActiveDirectSightCount = 0;

            int added = 0;
            for (int i = 0; i < found; i++)
            {
                MinimapEntitySpatialRecord rec = _spatialQueryScratch[i];
                byte sightMask = GetDirectSightBitmask(rec.EntityId);
                ManualTagRecord tag = default;
                bool isTagged = rec.IsManuallyTagged && _taggingService.TryGetTag(rec.EntityId, out tag);
                if (!isTagged && sightMask == 0)
                {
                    continue;
                }

                TaggedTargetTelemetry telemetry = _telemetryLookup(rec.EntityId);
                if (!telemetry.Exists || !telemetry.IsActiveThreat)
                {
                    continue;
                }

                MinimapVisibilitySource visSource = isTagged
                    ? MinimapVisibilitySource.PersistentManualTag
                    : MinimapVisibilitySource.DirectLineOfSight;

                if (!isTagged)
                {
                    ActiveDirectSightCount++;
                }

                destination.Add(new TaggedFovConeProjection(
                    isTagged ? tag.TagId : TagId.Invalid,
                    rec.EntityId,
                    telemetry.WorldPosition,
                    telemetry.ForwardDirection,
                    telemetry.VisionRangeMeters,
                    telemetry.VisionHalfAngleDegrees,
                    telemetry.AlertTier,
                    visSource,
                    sightMask));
                added++;
            }

            return added;
        }

        public int SyncPooledMinimapMarkers(
            Vector3 viewerWorldPosition,
            float minimapZoomMeters,
            List<PooledMinimapMarker> activeMarkers)
        {
            if (activeMarkers == null)
            {
                throw new ArgumentNullException(nameof(activeMarkers));
            }

            for (int i = 0; i < activeMarkers.Count; i++)
            {
                _poolRegistry.MinimapMarkers.Return(activeMarkers[i]);
            }
            activeMarkers.Clear();

            ActiveDirectSightCount = 0;
            LastDirectSightLosRaycastCount = 0;

            if (_taggingService.ActiveTagCount == 0)
            {
                return 0;
            }

            SituationalAwarenessUIConfig uiCfg = _configProvider.Current.SituationalAwarenessUI;
            float zoom = minimapZoomMeters > 0f ? minimapZoomMeters : uiCfg.DefaultMinimapZoomMeters;
            int found = _spatialService.MinimapEntities.QueryRadius(viewerWorldPosition, zoom, _spatialQueryScratch);

            for (int i = 0; i < found; i++)
            {
                MinimapEntitySpatialRecord rec = _spatialQueryScratch[i];
                if (!rec.IsManuallyTagged || !_taggingService.TryGetTag(rec.EntityId, out ManualTagRecord tag))
                {
                    continue;
                }

                TaggedTargetTelemetry telemetry = _telemetryLookup(rec.EntityId);
                if (!telemetry.Exists)
                {
                    continue;
                }

                PooledMinimapMarker marker = _poolRegistry.MinimapMarkers.Rent();
                marker.TagId = tag.TagId;
                marker.TargetEntityId = rec.EntityId;
                marker.TaggedBySlot = tag.TaggedBySlot;
                marker.VisibilitySource = MinimapVisibilitySource.PersistentManualTag;
                marker.DirectSightBitmask = GetDirectSightBitmask(rec.EntityId);
                marker.WorldPosition = telemetry.WorldPosition;
                marker.ForwardDirection = telemetry.ForwardDirection;
                marker.VisionRange = telemetry.IsActiveThreat ? telemetry.VisionRangeMeters : 0f;
                marker.VisionHalfAngleDegrees = telemetry.IsActiveThreat ? telemetry.VisionHalfAngleDegrees : 0f;
                marker.AlertTier = telemetry.AlertTier;
                marker.IsVisibleOnMinimap = true;

                activeMarkers.Add(marker);
            }

            return activeMarkers.Count;
        }

        public int SyncPooledMinimapMarkersWithDirectSight(
            Vector3 viewerEyePosition,
            Vector3 viewerLookDirection3D,
            Vector3 viewerWorldPosition,
            float minimapZoomMeters,
            double currentTimeSeconds,
            List<PooledMinimapMarker> activeMarkers)
        {
            var singlePose = new OperativeSightPose(PlayerSlotId.Player1, viewerEyePosition, viewerLookDirection3D, isActive: true);
            OperativeSightPose inactiveP2 = OperativeSightPose.Inactive;
            return SyncPooledMinimapMarkersForTeamDirectSight(
                in singlePose,
                in inactiveP2,
                viewerWorldPosition,
                minimapZoomMeters,
                currentTimeSeconds,
                activeMarkers);
        }

        public int SyncPooledMinimapMarkersForTeamDirectSight(
            in OperativeSightPose player1Sight,
            in OperativeSightPose player2Sight,
            Vector3 minimapCenterWorldPosition,
            float minimapZoomMeters,
            double currentTimeSeconds,
            List<PooledMinimapMarker> activeMarkers)
        {
            if (activeMarkers == null)
            {
                throw new ArgumentNullException(nameof(activeMarkers));
            }

            // Return previous frame's markers cleanly to the pre-allocated pool (zero GC spikes)
            for (int i = 0; i < activeMarkers.Count; i++)
            {
                _poolRegistry.MinimapMarkers.Return(activeMarkers[i]);
            }
            activeMarkers.Clear();

            SituationalAwarenessUIConfig uiCfg = _configProvider.Current.SituationalAwarenessUI;
            float zoom = minimapZoomMeters > 0f ? minimapZoomMeters : uiCfg.DefaultMinimapZoomMeters;

            // Update team 2-bit DirectSightBitmask (Bit 0 = P1, Bit 1 = P2) & broadcast delta-only replication updates
            EvaluateTeamDirectSightBitmasks(in player1Sight, in player2Sight, uiCfg, currentTimeSeconds);

            // Spatial grid query for minimap viewport centered on the local active operative
            int found = _spatialService.MinimapEntities.QueryRadius(minimapCenterWorldPosition, zoom, _spatialQueryScratch);
            ActiveDirectSightCount = 0;

            for (int i = 0; i < found; i++)
            {
                MinimapEntitySpatialRecord rec = _spatialQueryScratch[i];
                byte sightMask = GetDirectSightBitmask(rec.EntityId);
                ManualTagRecord tag = default;
                bool isTagged = rec.IsManuallyTagged && _taggingService.TryGetTag(rec.EntityId, out tag);

                // Team Synchronized Minimap Display Rule: (DirectSightBitmask != 0) || IsManuallyTagged
                if (!isTagged && sightMask == 0)
                {
                    continue;
                }

                TaggedTargetTelemetry telemetry = _telemetryLookup(rec.EntityId);
                if (!telemetry.Exists)
                {
                    continue;
                }

                if (!isTagged && !telemetry.IsActiveThreat)
                {
                    continue;
                }

                PooledMinimapMarker marker = _poolRegistry.MinimapMarkers.Rent();
                marker.TagId = isTagged ? tag.TagId : TagId.Invalid;
                marker.TargetEntityId = rec.EntityId;
                marker.TaggedBySlot = isTagged ? tag.TaggedBySlot : PlayerSlotId.Invalid;
                marker.VisibilitySource = isTagged
                    ? MinimapVisibilitySource.PersistentManualTag
                    : MinimapVisibilitySource.DirectLineOfSight;
                marker.DirectSightBitmask = sightMask;
                marker.WorldPosition = telemetry.WorldPosition;
                marker.ForwardDirection = telemetry.ForwardDirection;
                marker.VisionRange = telemetry.IsActiveThreat ? telemetry.VisionRangeMeters : 0f;
                marker.VisionHalfAngleDegrees = telemetry.IsActiveThreat ? telemetry.VisionHalfAngleDegrees : 0f;
                marker.AlertTier = telemetry.AlertTier;
                marker.IsVisibleOnMinimap = true;

                if (!isTagged)
                {
                    ActiveDirectSightCount++;
                }

                activeMarkers.Add(marker);
            }

            return activeMarkers.Count;
        }

        private void EvaluateTeamDirectSightBitmasks(
            in OperativeSightPose player1Sight,
            in OperativeSightPose player2Sight,
            SituationalAwarenessUIConfig uiCfg,
            double currentTimeSeconds)
        {
            LastDirectSightLosRaycastCount = 0;

            // If neither local operative pose is active (e.g., remote client consuming replicated bitmasks), keep replicated state intact
            if (!player1Sight.IsActive && !player2Sight.IsActive)
            {
                return;
            }

            float directRange = uiCfg.DirectSightMinimapMaxRange > 0f ? uiCfg.DirectSightMinimapMaxRange : 32f;
            float directHalfAngleDeg = uiCfg.DirectSightMinimapHalfAngleDeg > 0f ? uiCfg.DirectSightMinimapHalfAngleDeg : 28f;
            float losIntervalSec = uiCfg.DirectSightLoSUpdateIntervalSec >= 0f ? uiCfg.DirectSightLoSUpdateIntervalSec : 0.05f;
            float cosHalfAngle = Mathf.Cos(Mathf.Clamp(directHalfAngleDeg, 1f, 89f) * (Mathf.PI / 180f));
            float maxDirectRangeSqr = directRange * directRange;

            _nextBitmasksScratch.Clear();

            // Evaluate Bit 0 (Player 1) using spatial cells strictly overlapping Player 1's directSightMinimapMaxRange
            if (player1Sight.IsActive)
            {
                AccumulateOperativeDirectSightBit(
                    in player1Sight,
                    DirectSightBitmaskReplicationState.Player1Bit,
                    _p1LoSCache,
                    directRange,
                    maxDirectRangeSqr,
                    cosHalfAngle,
                    losIntervalSec,
                    currentTimeSeconds);
            }

            // Evaluate Bit 1 (Player 2) using spatial cells strictly overlapping Player 2's directSightMinimapMaxRange
            if (player2Sight.IsActive)
            {
                AccumulateOperativeDirectSightBit(
                    in player2Sight,
                    DirectSightBitmaskReplicationState.Player2Bit,
                    _p2LoSCache,
                    directRange,
                    maxDirectRangeSqr,
                    cosHalfAngle,
                    losIntervalSec,
                    currentTimeSeconds);
            }

            // Delta-only commit & replication: broadcast strictly when an enemy's DirectSightBitmask changes
            uint tick = _authority != null ? _authority.CurrentSimulationTick : 0u;
            bool canReplicate = _authority != null && _authority.HasStateAuthority && _authority.Replicator != null;

            _staleIdsScratch.Clear();
            foreach (KeyValuePair<SimEntityId, byte> existing in _directSightBitmasks)
            {
                if (!_nextBitmasksScratch.ContainsKey(existing.Key))
                {
                    _staleIdsScratch.Add(existing.Key);
                }
            }

            for (int i = 0; i < _staleIdsScratch.Count; i++)
            {
                SimEntityId clearedId = _staleIdsScratch[i];
                _directSightBitmasks.Remove(clearedId);
                if (canReplicate)
                {
                    var delta = new DirectSightBitmaskReplicationState
                    {
                        TargetEntityId = clearedId,
                        SequenceTick = tick,
                        DirectSightBitmask = 0
                    };
                    _authority.Replicator.ReplicateDirectSightBitmask(in delta);
                }
            }

            foreach (KeyValuePair<SimEntityId, byte> next in _nextBitmasksScratch)
            {
                _directSightBitmasks.TryGetValue(next.Key, out byte previousMask);
                if (next.Value != previousMask)
                {
                    _directSightBitmasks[next.Key] = next.Value;
                    if (canReplicate)
                    {
                        var delta = new DirectSightBitmaskReplicationState
                        {
                            TargetEntityId = next.Key,
                            SequenceTick = tick,
                            DirectSightBitmask = next.Value
                        };
                        _authority.Replicator.ReplicateDirectSightBitmask(in delta);
                    }
                }
            }
        }

        private void AccumulateOperativeDirectSightBit(
            in OperativeSightPose operativeSight,
            byte operativeBit,
            Dictionary<SimEntityId, DirectSightCacheEntry> slotLoSCache,
            float directRange,
            float maxDirectRangeSqr,
            float cosHalfAngle,
            float losIntervalSec,
            double currentTimeSeconds)
        {
            Vector3 lookDir = operativeSight.LookDirection3D.normalized;
            int found = _spatialService.MinimapEntities.QueryRadius(operativeSight.EyePosition, directRange, _spatialQueryScratch);

            for (int i = 0; i < found; i++)
            {
                MinimapEntitySpatialRecord rec = _spatialQueryScratch[i];
                TaggedTargetTelemetry telemetry = _telemetryLookup(rec.EntityId);
                if (!telemetry.Exists || !telemetry.IsActiveThreat)
                {
                    continue;
                }

                if (!IsVisibleByOperativeDirectSight(
                    rec.EntityId,
                    operativeSight.EyePosition,
                    lookDir,
                    telemetry.WorldPosition,
                    maxDirectRangeSqr,
                    cosHalfAngle,
                    losIntervalSec,
                    currentTimeSeconds,
                    slotLoSCache))
                {
                    continue;
                }

                _nextBitmasksScratch.TryGetValue(rec.EntityId, out byte existingMask);
                _nextBitmasksScratch[rec.EntityId] = (byte)(existingMask | operativeBit);
            }
        }

        private bool IsVisibleByOperativeDirectSight(
            SimEntityId entityId,
            Vector3 viewerEyePosition,
            Vector3 normalizedLookDir3D,
            Vector3 enemyWorldPosition,
            float maxDirectRangeSqr,
            float cosHalfAngle,
            float losIntervalSec,
            double currentTimeSeconds,
            Dictionary<SimEntityId, DirectSightCacheEntry> slotLoSCache)
        {
            // 1. Fast O(1) Squared-Distance Check (3D, supports overhead pipes & elevated catwalks)
            Vector3 targetAnchor = enemyWorldPosition + Vector3.up * 1.25f;
            Vector3 toTarget = targetAnchor - viewerEyePosition;
            float distSqr = toTarget.sqrMagnitude;
            if (distSqr <= 0.0001f || distSqr > maxDirectRangeSqr)
            {
                return false;
            }

            // 2. Fast O(1) 3D Look-Cone Dot-Product Pre-Filter BEFORE any physics raycast!
            float dist = Mathf.Sqrt(distSqr);
            float dot = Vector3.Dot(normalizedLookDir3D, toTarget / dist);
            if (dot < cosHalfAngle)
            {
                return false;
            }

            // 3. Strict Unobstructed Physics Line-of-Sight Check (NEVER through solid walls)
            if (_losValidator == null)
            {
                return true;
            }

            const float movementInvalidationSqr = 0.15f * 0.15f;
            if (losIntervalSec > 0.0001f
                && slotLoSCache.TryGetValue(entityId, out DirectSightCacheEntry cached)
                && (currentTimeSeconds - cached.LastCheckedTime) >= 0.0
                && (currentTimeSeconds - cached.LastCheckedTime) < losIntervalSec
                && (cached.LastEyePosition - viewerEyePosition).sqrMagnitude <= movementInvalidationSqr
                && (cached.LastTargetPosition - enemyWorldPosition).sqrMagnitude <= movementInvalidationSqr)
            {
                return cached.HasClearLoS;
            }

            LastDirectSightLosRaycastCount++;
            bool clearLoS = _losValidator.CanVisuallySpotTarget(viewerEyePosition, enemyWorldPosition);

            slotLoSCache[entityId] = new DirectSightCacheEntry
            {
                LastCheckedTime = currentTimeSeconds,
                LastEyePosition = viewerEyePosition,
                LastTargetPosition = enemyWorldPosition,
                HasClearLoS = clearLoS
            };

            return clearLoS;
        }
    }
}
