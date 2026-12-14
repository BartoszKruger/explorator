using System;
using System.Collections.Generic;
using Explorator.Config;
using Explorator.Core.Authority;
using Explorator.Core.Events;
using Explorator.Core.Identifiers;
using Explorator.Core.Optimization.Spatial;
using UnityEngine;

namespace Explorator.Modules.SituationalAwarenessUI
{
    /// <summary>
    /// Authoritative Manual Threat Tagging service (GDO Section 5 &amp; 6):
    /// - Enforces visual spotting range &amp; LOS validation (no X-ray tagging through walls).
    /// - Enforces <c>MaxSimultaneousTaggedTargets</c> from <see cref="GameBalanceConfig"/>.
    /// - Replicates <see cref="ManualTagReplicationState"/> so both players in 2-Player Co-op share tagged targets.
    /// </summary>
    public sealed class ManualTaggingService : IManualTaggingService
    {
        private readonly IGameBalanceConfigProvider _configProvider;
        private readonly IEventBus _eventBus;
        private readonly INetworkAuthority _authority;
        private readonly ISpatialPartitioningService _spatialService;
        private readonly ITagLineOfSightValidator _losValidator;

        private readonly Dictionary<SimEntityId, ManualTagRecord> _tagsByTarget = new Dictionary<SimEntityId, ManualTagRecord>(32);
        private uint _nextTagSequence = 1;
        private ManualTagReplicationState _lastReplicatedState;

        public SimEntityId AuthorityEntityId => SimEntityId.Invalid;
        public int ActiveTagCount => _tagsByTarget.Count;

        public ManualTaggingService(
            IGameBalanceConfigProvider configProvider,
            IEventBus eventBus,
            INetworkAuthority authority,
            ISpatialPartitioningService spatialService,
            ITagLineOfSightValidator losValidator = null)
        {
            _configProvider = configProvider ?? throw new ArgumentNullException(nameof(configProvider));
            _eventBus = eventBus;
            _authority = authority;
            _spatialService = spatialService;
            _losValidator = losValidator;
        }

        public bool IsTargetTagged(SimEntityId targetEntityId)
        {
            return targetEntityId.IsValid && _tagsByTarget.ContainsKey(targetEntityId);
        }

        public bool TryGetTag(SimEntityId targetEntityId, out ManualTagRecord record)
        {
            return _tagsByTarget.TryGetValue(targetEntityId, out record);
        }

        public bool TryTagTargetWithVisualSpotCheck(
            PlayerSlotId playerSlot,
            Vector3 viewerEyePosition,
            SimEntityId targetEntityId,
            Vector3 targetPos,
            Vector3 targetForward,
            out TagId tagId)
        {
            tagId = TagId.Invalid;
            float maxRange = _configProvider.Current.SituationalAwarenessUI.MaxTagRangeMeters;
            if ((targetPos - viewerEyePosition).sqrMagnitude > maxRange * maxRange)
            {
                return false;
            }

            if (_losValidator != null && !_losValidator.CanVisuallySpotTarget(viewerEyePosition, targetPos))
            {
                return false;
            }

            return TryTagTarget(playerSlot, targetEntityId, targetPos, targetForward, out tagId);
        }

        public bool TryTagTarget(
            PlayerSlotId playerSlot,
            SimEntityId targetEntityId,
            Vector3 targetPos,
            Vector3 targetForward,
            out TagId tagId)
        {
            tagId = TagId.Invalid;
            if (!targetEntityId.IsValid || playerSlot == PlayerSlotId.Invalid)
            {
                return false;
            }

            if (_tagsByTarget.TryGetValue(targetEntityId, out ManualTagRecord existing))
            {
                tagId = existing.TagId;
                return true;
            }

            int maxTags = _configProvider.Current.SituationalAwarenessUI.MaxSimultaneousTaggedTargets;
            if (maxTags > 0 && _tagsByTarget.Count >= maxTags)
            {
                return false;
            }

            double now = _authority != null ? _authority.AuthoritativeTime : 0.0;
            tagId = new TagId(_nextTagSequence++);
            Vector3 fwd = targetForward.sqrMagnitude > 0.0001f ? targetForward.normalized : Vector3.forward;

            var record = new ManualTagRecord(tagId, targetEntityId, playerSlot, targetPos, fwd, now);
            _tagsByTarget[targetEntityId] = record;
            SyncSpatialTaggedFlag(targetEntityId, isTagged: true);

            PublishAndReplicate(in record, isActive: true);
            return true;
        }

        public bool TryUntagTarget(SimEntityId targetEntityId)
        {
            if (!_tagsByTarget.TryGetValue(targetEntityId, out ManualTagRecord removed))
            {
                return false;
            }

            _tagsByTarget.Remove(targetEntityId);
            SyncSpatialTaggedFlag(targetEntityId, isTagged: false);
            PublishAndReplicate(in removed, isActive: false);
            return true;
        }

        public void ClearAllTags()
        {
            if (_tagsByTarget.Count == 0)
            {
                return;
            }

            foreach (KeyValuePair<SimEntityId, ManualTagRecord> kvp in _tagsByTarget)
            {
                SyncSpatialTaggedFlag(kvp.Key, isTagged: false);
            }
            _tagsByTarget.Clear();
        }

        public int CopyActiveTags(List<ManualTagRecord> destination, bool clearDestination = true)
        {
            if (destination == null)
            {
                throw new ArgumentNullException(nameof(destination));
            }

            if (clearDestination)
            {
                destination.Clear();
            }

            int added = 0;
            foreach (ManualTagRecord rec in _tagsByTarget.Values)
            {
                destination.Add(rec);
                added++;
            }

            return added;
        }

        public ManualTagReplicationState CaptureAuthoritativeState(uint tick)
        {
            _lastReplicatedState.SequenceTick = tick;
            return _lastReplicatedState;
        }

        public void ApplyAuthoritativeState(in ManualTagReplicationState state)
        {
            _lastReplicatedState = state;
            if (!state.TargetEntityId.IsValid)
            {
                return;
            }

            if (!state.IsActive)
            {
                _tagsByTarget.Remove(state.TargetEntityId);
                SyncSpatialTaggedFlag(state.TargetEntityId, isTagged: false);
                return;
            }

            double now = _authority != null ? _authority.AuthoritativeTime : 0.0;
            var record = new ManualTagRecord(
                state.TagId,
                state.TargetEntityId,
                state.TaggedBySlot,
                state.LastKnownPosition,
                state.LastKnownForward,
                now);

            _tagsByTarget[state.TargetEntityId] = record;
            SyncSpatialTaggedFlag(state.TargetEntityId, isTagged: true);
        }

        private void SyncSpatialTaggedFlag(SimEntityId targetEntityId, bool isTagged)
        {
            if (_spatialService != null && _spatialService.MinimapEntities.TryGet(targetEntityId, out MinimapEntitySpatialRecord rec))
            {
                rec.IsManuallyTagged = isTagged;
            }
        }

        private void PublishAndReplicate(in ManualTagRecord record, bool isActive)
        {
            _eventBus?.Publish(new TargetTagChangedEvent(
                record.TagId,
                record.TargetEntityId,
                record.TaggedBySlot,
                isActive,
                record.LastKnownPosition));

            _lastReplicatedState = new ManualTagReplicationState
            {
                TagId = record.TagId,
                TargetEntityId = record.TargetEntityId,
                TaggedBySlot = record.TaggedBySlot,
                SequenceTick = _authority != null ? _authority.CurrentSimulationTick : 0u,
                IsActive = isActive,
                LastKnownPosition = record.LastKnownPosition,
                LastKnownForward = record.LastKnownForward
            };

            if (_authority != null && _authority.HasStateAuthority)
            {
                _authority.Replicator?.ReplicateManualTag(in _lastReplicatedState);
            }
        }
    }
}
