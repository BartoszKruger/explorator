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
    /// Projected dynamic FOV cone strictly for a manually tagged target.
    /// Untagged agents and newly arrived reinforcements MUST NEVER produce FOV cone projections or minimap blips.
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

        public TaggedFovConeProjection(
            TagId tagId,
            SimEntityId targetEntityId,
            Vector3 originPosition,
            Vector3 forwardDirection,
            float visionRangeMeters,
            float visionHalfAngleDegrees,
            AIAlertTier alertTier)
        {
            TagId = tagId;
            TargetEntityId = targetEntityId;
            OriginPosition = originPosition;
            ForwardDirection = forwardDirection;
            VisionRangeMeters = visionRangeMeters;
            VisionHalfAngleDegrees = visionHalfAngleDegrees;
            AlertTier = alertTier;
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
    /// Projects dynamic FOV cones onto the topography minimap exclusively for manually tagged targets
    /// using pre-allocated pooled minimap marker records.
    /// </summary>
    public interface ITaggedTargetFovProjector
    {
        int CollectTaggedFovCones(
            Vector3 viewerWorldPosition,
            float minimapZoomMeters,
            List<TaggedFovConeProjection> destination,
            bool clearDestination = true);

        int SyncPooledMinimapMarkers(
            Vector3 viewerWorldPosition,
            float minimapZoomMeters,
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
