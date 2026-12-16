using Explorator.Core.Enums;
using Explorator.Core.Identifiers;
using Explorator.Core.Optimization.Pooling;
using UnityEngine;

namespace Explorator.Core.Optimization.Spatial
{
    /// <summary>
    /// Spatial record for an active AI listener queried during acoustic wave propagation.
    /// </summary>
    public sealed class AcousticListenerSpatialRecord : ISpatialEntry
    {
        public SimEntityId EntityId;
        public RoomId CurrentRoomId;
        public Vector3 Position;
        public float HearingSensitivityMultiplier;
        public bool IsListening;

        public SimEntityId SpatialId => EntityId;
        public Vector3 SpatialPosition => Position;
    }

    /// <summary>
    /// Spatial record for an unconscious or deceased body discoverable by AI patrols.
    /// </summary>
    public sealed class BodySpatialRecord : ISpatialEntry
    {
        public SimEntityId EntityId;
        public Vector3 Position;
        public AgentVitalState VitalState;
        public bool IsHidden;
        public bool DiscoveredByAI;

        public SimEntityId SpatialId => EntityId;
        public Vector3 SpatialPosition => Position;
    }

    /// <summary>
    /// Spatial record for a static or dynamic cover segment in level geometry, supporting parametric
    /// lateral A/D traversal ([SegmentStart, SegmentEnd]) and continuous local height sampling.
    /// </summary>
    public sealed class CoverNodeSpatialRecord : ISpatialEntry
    {
        public SimEntityId NodeEntityId;
        public CoverNodeId CoverNodeId;
        public Vector3 Position;
        public Vector3 CoverNormal;
        public Vector3 SegmentStart;
        public Vector3 SegmentEnd;
        public float CoverHeightMeters;
        public System.Func<float, float> LocalHeightSampler;
        public CoverAttachmentState CoverHeightType;
        public bool SupportsLeftLean;
        public bool SupportsRightLean;
        public bool SupportsUpLean;

        public SimEntityId SpatialId => NodeEntityId;
        public Vector3 SpatialPosition => Position;
    }

    /// <summary>
    /// Spatial record for entities eligible for minimap projection queries (only rendered if manually tagged).
    /// </summary>
    public sealed class MinimapEntitySpatialRecord : ISpatialEntry
    {
        public SimEntityId EntityId;
        public Vector3 Position;
        public Vector3 Forward;
        public bool IsManuallyTagged;

        public SimEntityId SpatialId => EntityId;
        public Vector3 SpatialPosition => Position;
    }

    /// <summary>
    /// Cell sizes injected from externalized <c>GameBalanceConfig</c> for each domain spatial partition.
    /// </summary>
    public readonly struct SpatialGridCellSizing
    {
        public readonly float AIListenerCellSize;
        public readonly float BloodTrailCellSize;
        public readonly float BodyCellSize;
        public readonly float CoverNodeCellSize;
        public readonly float MinimapEntityCellSize;

        public SpatialGridCellSizing(
            float aiListenerCellSize,
            float bloodTrailCellSize,
            float bodyCellSize,
            float coverNodeCellSize,
            float minimapEntityCellSize)
        {
            AIListenerCellSize = aiListenerCellSize;
            BloodTrailCellSize = bloodTrailCellSize;
            BodyCellSize = bodyCellSize;
            CoverNodeCellSize = coverNodeCellSize;
            MinimapEntityCellSize = minimapEntityCellSize;
        }
    }

    /// <summary>
    /// Unified spatial partitioning service exposing dedicated O(1) spatial indices for
    /// AI listeners, blood trails, bodies, cover nodes, and minimap visibility queries.
    /// </summary>
    public interface ISpatialPartitioningService
    {
        ISpatialIndex<AcousticListenerSpatialRecord> AIListeners { get; }
        ISpatialIndex<PooledBloodStainMarker> BloodTrails { get; }
        ISpatialIndex<BodySpatialRecord> Bodies { get; }
        ISpatialIndex<CoverNodeSpatialRecord> CoverNodes { get; }
        ISpatialIndex<MinimapEntitySpatialRecord> MinimapEntities { get; }
        void ClearAll();
    }

    public sealed class SpatialPartitioningService : ISpatialPartitioningService
    {
        public ISpatialIndex<AcousticListenerSpatialRecord> AIListeners { get; }
        public ISpatialIndex<PooledBloodStainMarker> BloodTrails { get; }
        public ISpatialIndex<BodySpatialRecord> Bodies { get; }
        public ISpatialIndex<CoverNodeSpatialRecord> CoverNodes { get; }
        public ISpatialIndex<MinimapEntitySpatialRecord> MinimapEntities { get; }

        public SpatialPartitioningService(in SpatialGridCellSizing sizing)
        {
            AIListeners = new SpatialHashGrid<AcousticListenerSpatialRecord>(sizing.AIListenerCellSize);
            BloodTrails = new SpatialHashGrid<PooledBloodStainMarker>(sizing.BloodTrailCellSize);
            Bodies = new SpatialHashGrid<BodySpatialRecord>(sizing.BodyCellSize);
            CoverNodes = new SpatialHashGrid<CoverNodeSpatialRecord>(sizing.CoverNodeCellSize);
            MinimapEntities = new SpatialHashGrid<MinimapEntitySpatialRecord>(sizing.MinimapEntityCellSize);
        }

        public void ClearAll()
        {
            AIListeners.Clear();
            BloodTrails.Clear();
            Bodies.Clear();
            CoverNodes.Clear();
            MinimapEntities.Clear();
        }
    }
}
