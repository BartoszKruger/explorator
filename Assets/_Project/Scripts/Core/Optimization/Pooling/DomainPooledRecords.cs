using Explorator.Core.Enums;
using Explorator.Core.Identifiers;
using Explorator.Core.Optimization.Spatial;
using UnityEngine;

namespace Explorator.Core.Optimization.Pooling
{
    /// <summary>
    /// Pooled record representing a transient acoustic event propagated through the world.
    /// </summary>
    public sealed class PooledAcousticImpulse : IPoolable
    {
        public SimEntityId SourceEntityId;
        public RoomId SourceRoomId;
        public Vector3 WorldPosition;
        public AcousticImpulseCategory Category;
        public AcousticEnvironmentType EnvironmentType;
        public SurfaceAcousticType SurfaceType;
        public float EffectiveRadius;
        public float Intensity;
        public double CreatedAtTime;

        public void OnSpawned()
        {
        }

        public void OnDespawned()
        {
            SourceEntityId = SimEntityId.Invalid;
            SourceRoomId = RoomId.Invalid;
            WorldPosition = Vector3.zero;
            Category = AcousticImpulseCategory.Footstep;
            EnvironmentType = AcousticEnvironmentType.OpenSpace;
            SurfaceType = SurfaceAcousticType.Default;
            EffectiveRadius = 0f;
            Intensity = 0f;
            CreatedAtTime = 0.0;
        }
    }

    /// <summary>
    /// Pooled evidence record representing a world blood stain / trail node detectable by AI.
    /// Implements <see cref="ISpatialEntry"/> for direct spatial hash grid indexing.
    /// </summary>
    public sealed class PooledBloodStainMarker : IPoolable, ISpatialEntry
    {
        public SimEntityId MarkerId;
        public SimEntityId SourceEntityId;
        public Vector3 WorldPosition;
        public Vector3 SurfaceNormal;
        public double CreatedAtTime;
        public double ExpiresAtTime;
        public bool DiscoveredByAI;

        public SimEntityId SpatialId => MarkerId;
        public Vector3 SpatialPosition => WorldPosition;

        public void OnSpawned()
        {
        }

        public void OnDespawned()
        {
            MarkerId = SimEntityId.Invalid;
            SourceEntityId = SimEntityId.Invalid;
            WorldPosition = Vector3.zero;
            SurfaceNormal = Vector3.up;
            CreatedAtTime = 0.0;
            ExpiresAtTime = 0.0;
            DiscoveredByAI = false;
        }
    }

    /// <summary>
    /// Pooled record representing a transient projectile or ballistic impact trace.
    /// </summary>
    public sealed class PooledImpactTrace : IPoolable
    {
        public SimEntityId InstigatorId;
        public Vector3 Origin;
        public Vector3 HitPoint;
        public Vector3 HitNormal;
        public SurfaceAcousticType SurfaceType;
        public double CreatedAtTime;

        public void OnSpawned()
        {
        }

        public void OnDespawned()
        {
            InstigatorId = SimEntityId.Invalid;
            Origin = Vector3.zero;
            HitPoint = Vector3.zero;
            HitNormal = Vector3.up;
            SurfaceType = SurfaceAcousticType.Default;
            CreatedAtTime = 0.0;
        }
    }

    /// <summary>
    /// Pooled UI minimap marker record for persistent manually tagged targets and transient direct-LoS spotted targets.
    /// </summary>
    public sealed class PooledMinimapMarker : IPoolable
    {
        public TagId TagId;
        public SimEntityId TargetEntityId;
        public PlayerSlotId TaggedBySlot;
        public MinimapVisibilitySource VisibilitySource;
        public byte DirectSightBitmask;
        public Vector3 WorldPosition;
        public Vector3 ForwardDirection;
        public float VisionRange;
        public float VisionHalfAngleDegrees;
        public AIAlertTier AlertTier;
        public bool IsVisibleOnMinimap;

        public void OnSpawned()
        {
        }

        public void OnDespawned()
        {
            TagId = TagId.Invalid;
            TargetEntityId = SimEntityId.Invalid;
            TaggedBySlot = PlayerSlotId.Invalid;
            VisibilitySource = MinimapVisibilitySource.None;
            DirectSightBitmask = 0;
            WorldPosition = Vector3.zero;
            ForwardDirection = Vector3.forward;
            VisionRange = 0f;
            VisionHalfAngleDegrees = 0f;
            AlertTier = AIAlertTier.Unaware;
            IsVisibleOnMinimap = false;
        }
    }

    /// <summary>
    /// Pre-warmed capacities injected from externalized <c>GameBalanceConfig</c> (zero hardcoded sizes).
    /// </summary>
    public readonly struct DomainPoolSizing
    {
        public readonly int AcousticImpulseInitial;
        public readonly int AcousticImpulseMax;
        public readonly int BloodStainInitial;
        public readonly int BloodStainMax;
        public readonly int ImpactTraceInitial;
        public readonly int ImpactTraceMax;
        public readonly int MinimapMarkerInitial;
        public readonly int MinimapMarkerMax;

        public DomainPoolSizing(
            int acousticImpulseInitial,
            int acousticImpulseMax,
            int bloodStainInitial,
            int bloodStainMax,
            int impactTraceInitial,
            int impactTraceMax,
            int minimapMarkerInitial,
            int minimapMarkerMax)
        {
            AcousticImpulseInitial = acousticImpulseInitial;
            AcousticImpulseMax = acousticImpulseMax;
            BloodStainInitial = bloodStainInitial;
            BloodStainMax = bloodStainMax;
            ImpactTraceInitial = impactTraceInitial;
            ImpactTraceMax = impactTraceMax;
            MinimapMarkerInitial = minimapMarkerInitial;
            MinimapMarkerMax = minimapMarkerMax;
        }
    }

    public interface IDomainPoolRegistry
    {
        IObjectPool<PooledAcousticImpulse> AcousticImpulses { get; }
        IObjectPool<PooledBloodStainMarker> BloodStainMarkers { get; }
        IObjectPool<PooledImpactTrace> ImpactTraces { get; }
        IObjectPool<PooledMinimapMarker> MinimapMarkers { get; }
        void ClearAll();
    }

    /// <summary>
    /// Central pre-allocated pool registry for all GDO v1.0 transient hot-path records.
    /// </summary>
    public sealed class DomainPoolRegistry : IDomainPoolRegistry
    {
        public IObjectPool<PooledAcousticImpulse> AcousticImpulses { get; }
        public IObjectPool<PooledBloodStainMarker> BloodStainMarkers { get; }
        public IObjectPool<PooledImpactTrace> ImpactTraces { get; }
        public IObjectPool<PooledMinimapMarker> MinimapMarkers { get; }

        public DomainPoolRegistry(in DomainPoolSizing sizing)
        {
            AcousticImpulses = new ObjectPool<PooledAcousticImpulse>(
                () => new PooledAcousticImpulse(),
                sizing.AcousticImpulseInitial,
                sizing.AcousticImpulseMax);

            BloodStainMarkers = new ObjectPool<PooledBloodStainMarker>(
                () => new PooledBloodStainMarker(),
                sizing.BloodStainInitial,
                sizing.BloodStainMax);

            ImpactTraces = new ObjectPool<PooledImpactTrace>(
                () => new PooledImpactTrace(),
                sizing.ImpactTraceInitial,
                sizing.ImpactTraceMax);

            MinimapMarkers = new ObjectPool<PooledMinimapMarker>(
                () => new PooledMinimapMarker(),
                sizing.MinimapMarkerInitial,
                sizing.MinimapMarkerMax);
        }

        public void ClearAll()
        {
            AcousticImpulses.Clear();
            BloodStainMarkers.Clear();
            ImpactTraces.Clear();
            MinimapMarkers.Clear();
        }
    }
}
