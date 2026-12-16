using System.Collections.Generic;
using Explorator.Core.Authority;
using Explorator.Core.Enums;
using Explorator.Core.Identifiers;
using Explorator.Core.Optimization.Pooling;
using UnityEngine;

namespace Explorator.Modules.SituationalAwarenessUI
{
    /// <summary>
    /// Static obstacle footprint displayed on the topography-only minimap (walls, cover blocks, structures).
    /// </summary>
    public readonly struct TopographyObstacleDescriptor
    {
        public readonly Vector3 Center;
        public readonly Vector3 Size;
        public readonly float YawDegrees;
        public readonly int ElevationFloorIndex;

        public TopographyObstacleDescriptor(Vector3 center, Vector3 size, float yawDegrees, int elevationFloorIndex = 0)
        {
            Center = center;
            Size = size;
            YawDegrees = yawDegrees;
            ElevationFloorIndex = elevationFloorIndex;
        }
    }

    /// <summary>
    /// Static level topography metadata displayed on the minimap (topography-only by default per GDO v1.0).
    /// </summary>
    public readonly struct TopographyLayerDescriptor
    {
        public readonly Bounds WorldBounds;
        public readonly int ElevationFloorIndex;
        public readonly float MetersPerMapUnit;

        public TopographyLayerDescriptor(Bounds worldBounds, int elevationFloorIndex, float metersPerMapUnit)
        {
            WorldBounds = worldBounds;
            ElevationFloorIndex = elevationFloorIndex;
            MetersPerMapUnit = metersPerMapUnit;
        }
    }

    /// <summary>
    /// Decoupled real-time look/vision telemetry for a manually tagged target, keeping
    /// <c>Explorator.SituationalUI</c> assembly-decoupled from <c>Explorator.AISocial</c>.
    /// </summary>
    public readonly struct TaggedTargetTelemetry
    {
        public readonly bool Exists;
        public readonly bool IsActiveThreat;
        public readonly Vector3 WorldPosition;
        public readonly Vector3 ForwardDirection;
        public readonly float VisionRangeMeters;
        public readonly float VisionHalfAngleDegrees;
        public readonly AIAlertTier AlertTier;

        public TaggedTargetTelemetry(
            bool exists,
            bool isActiveThreat,
            Vector3 worldPosition,
            Vector3 forwardDirection,
            float visionRangeMeters,
            float visionHalfAngleDegrees,
            AIAlertTier alertTier)
        {
            Exists = exists;
            IsActiveThreat = isActiveThreat;
            WorldPosition = worldPosition;
            ForwardDirection = forwardDirection;
            VisionRangeMeters = visionRangeMeters;
            VisionHalfAngleDegrees = visionHalfAngleDegrees;
            AlertTier = alertTier;
        }
    }

    /// <summary>
    /// Visual spotting validator ensuring manual tagging requires unobstructed line-of-sight
    /// (zero X-ray tagging through solid walls).
    /// </summary>
    public interface ITagLineOfSightValidator
    {
        bool CanVisuallySpotTarget(Vector3 viewerEyePosition, Vector3 targetPosition);
    }

    /// <summary>
    /// Authoritative manual threat tag record shared across up to 2 co-op players.
    /// </summary>
    public readonly struct ManualTagRecord
    {
        public readonly TagId TagId;
        public readonly SimEntityId TargetEntityId;
        public readonly PlayerSlotId TaggedBySlot;
        public readonly Vector3 LastKnownPosition;
        public readonly Vector3 LastKnownForward;
        public readonly double TaggedAtTime;

        public ManualTagRecord(
            TagId tagId,
            SimEntityId targetEntityId,
            PlayerSlotId taggedBySlot,
            Vector3 lastKnownPosition,
            Vector3 lastKnownForward,
            double taggedAtTime)
        {
            TagId = tagId;
            TargetEntityId = targetEntityId;
            TaggedBySlot = taggedBySlot;
            LastKnownPosition = lastKnownPosition;
            LastKnownForward = lastKnownForward;
            TaggedAtTime = taggedAtTime;
        }
    }

    /// <summary>
    /// Zero-allocation snapshot of one operative's 3D eye anchor and look vector for team Direct-Sight minimap evaluation.
    /// Bounded strictly to max 2 players (GDO v1.0 Section 6).
    /// </summary>
    public readonly struct OperativeSightPose
    {
        public readonly PlayerSlotId PlayerSlot;
        public readonly Vector3 EyePosition;
        public readonly Vector3 LookDirection3D;
        public readonly bool IsActive;

        public static OperativeSightPose Inactive => new OperativeSightPose(PlayerSlotId.Invalid, Vector3.zero, Vector3.forward, isActive: false);

        public OperativeSightPose(
            PlayerSlotId playerSlot,
            Vector3 eyePosition,
            Vector3 lookDirection3D,
            bool isActive = true)
        {
            PlayerSlot = playerSlot;
            EyePosition = eyePosition;
            LookDirection3D = lookDirection3D;
            IsActive = isActive && playerSlot != PlayerSlotId.Invalid && lookDirection3D.sqrMagnitude > 0.0001f;
        }
    }

    /// <summary>
    /// Projected dynamic FOV cone for a visible minimap target (persistent manual tag or team direct line-of-sight).
    /// </summary>
    public readonly struct TaggedFovConeProjection
    {
        public readonly TagId TagId;
        public readonly SimEntityId TargetEntityId;
        public readonly Vector3 OriginPosition;
        public readonly Vector3 ForwardDirection;
        public readonly float VisionRangeMeters;
        public readonly float VisionHalfAngleDegrees;
        public readonly AIAlertTier AlertTier;
        public readonly MinimapVisibilitySource VisibilitySource;
        public readonly byte DirectSightBitmask;

        public TaggedFovConeProjection(
            TagId tagId,
            SimEntityId targetEntityId,
            Vector3 originPosition,
            Vector3 forwardDirection,
            float visionRangeMeters,
            float visionHalfAngleDegrees,
            AIAlertTier alertTier,
            MinimapVisibilitySource visibilitySource = MinimapVisibilitySource.PersistentManualTag,
            byte directSightBitmask = 0)
        {
            TagId = tagId;
            TargetEntityId = targetEntityId;
            OriginPosition = originPosition;
            ForwardDirection = forwardDirection;
            VisionRangeMeters = visionRangeMeters;
            VisionHalfAngleDegrees = visionHalfAngleDegrees;
            AlertTier = alertTier;
            VisibilitySource = visibilitySource;
            DirectSightBitmask = directSightBitmask;
        }
    }

    public interface IMinimapTopographyProvider
    {
        MinimapDisplayMode DisplayMode { get; }
        TopographyLayerDescriptor CurrentTopography { get; }
        IReadOnlyList<TopographyObstacleDescriptor> StaticObstacles { get; }
        void SetTopography(in TopographyLayerDescriptor topography);
        void RegisterStaticObstacle(in TopographyObstacleDescriptor obstacle);
        Vector2 WorldToMinimapNormalized(Vector3 worldPosition);
    }

    public interface IManualTaggingService : IAuthoritativeState<ManualTagReplicationState>
    {
        int ActiveTagCount { get; }
        bool IsTargetTagged(SimEntityId targetEntityId);
        bool TryGetTag(SimEntityId targetEntityId, out ManualTagRecord record);
        bool TryTagTarget(PlayerSlotId playerSlot, SimEntityId targetEntityId, Vector3 targetPos, Vector3 targetForward, out TagId tagId);
        bool TryTagTargetWithVisualSpotCheck(
            PlayerSlotId playerSlot,
            Vector3 viewerEyePosition,
            SimEntityId targetEntityId,
            Vector3 targetPos,
            Vector3 targetForward,
            out TagId tagId);
        bool TryUntagTarget(SimEntityId targetEntityId);
        void ClearAllTags();
        int CopyActiveTags(List<ManualTagRecord> destination, bool clearDestination = true);
    }

    /// <summary>
    /// Projects dynamic FOV cones onto the topography minimap for:
    /// (A) Transient Direct Line-of-Sight enemies actively seen unobstructed within the player's look cone, and
    /// (B) Persistent Manually Tagged targets (shared across 2-Player Co-op even behind walls / when looking away).
    /// Uses pre-allocated pooled minimap marker records with zero per-frame allocations.
    /// </summary>
    public interface ITaggedTargetFovProjector
    {
        int ActiveDirectSightCount { get; }
        int LastDirectSightLosRaycastCount { get; }

        byte GetDirectSightBitmask(SimEntityId targetEntityId);
        void ApplyReplicatedDirectSightBitmask(in DirectSightBitmaskReplicationState state);

        int CollectTaggedFovCones(
            Vector3 viewerWorldPosition,
            float minimapZoomMeters,
            List<TaggedFovConeProjection> destination,
            bool clearDestination = true);

        int CollectVisibleFovConesWithDirectSight(
            Vector3 viewerEyePosition,
            Vector3 viewerLookDirection3D,
            Vector3 viewerWorldPosition,
            float minimapZoomMeters,
            double currentTimeSeconds,
            List<TaggedFovConeProjection> destination,
            bool clearDestination = true);

        int CollectVisibleFovConesForTeamDirectSight(
            in OperativeSightPose player1Sight,
            in OperativeSightPose player2Sight,
            Vector3 minimapCenterWorldPosition,
            float minimapZoomMeters,
            double currentTimeSeconds,
            List<TaggedFovConeProjection> destination,
            bool clearDestination = true);

        int SyncPooledMinimapMarkers(
            Vector3 viewerWorldPosition,
            float minimapZoomMeters,
            List<PooledMinimapMarker> activeMarkers);

        int SyncPooledMinimapMarkersWithDirectSight(
            Vector3 viewerEyePosition,
            Vector3 viewerLookDirection3D,
            Vector3 viewerWorldPosition,
            float minimapZoomMeters,
            double currentTimeSeconds,
            List<PooledMinimapMarker> activeMarkers);

        int SyncPooledMinimapMarkersForTeamDirectSight(
            in OperativeSightPose player1Sight,
            in OperativeSightPose player2Sight,
            Vector3 minimapCenterWorldPosition,
            float minimapZoomMeters,
            double currentTimeSeconds,
            List<PooledMinimapMarker> activeMarkers);
    }

    /// <summary>
    /// Top-level facade for the GDO v1.0 Situational Awareness UI subsystem.
    /// </summary>
    public interface ISituationalAwarenessUIModule
    {
        IMinimapTopographyProvider TopographyProvider { get; }
        IManualTaggingService ManualTaggingService { get; }
        ITaggedTargetFovProjector FovProjector { get; }
    }
}
