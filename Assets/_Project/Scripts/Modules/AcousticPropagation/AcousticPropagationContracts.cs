using System;
using Explorator.Core.Enums;
using Explorator.Core.Identifiers;
using UnityEngine;

namespace Explorator.Modules.AcousticPropagation
{
    /// <summary>
    /// Request submitted by gameplay actors to emit a sound wave into the acoustic propagation system.
    /// </summary>
    public readonly struct AcousticEmissionRequest
    {
        public readonly SimEntityId SourceEntityId;
        public readonly RoomId SourceRoomId;
        public readonly Vector3 WorldPosition;
        public readonly AcousticImpulseCategory Category;
        public readonly AcousticEnvironmentType EnvironmentType;
        public readonly SurfaceAcousticType SurfaceType;
        public readonly float BaseRadiusOverride;
        public readonly float BaseIntensity;

        public AcousticEmissionRequest(
            SimEntityId sourceEntityId,
            RoomId sourceRoomId,
            Vector3 worldPosition,
            AcousticImpulseCategory category,
            AcousticEnvironmentType environmentType,
            SurfaceAcousticType surfaceType,
            float baseRadiusOverride = -1f,
            float baseIntensity = 1f)
        {
            SourceEntityId = sourceEntityId;
            SourceRoomId = sourceRoomId;
            WorldPosition = worldPosition;
            Category = category;
            EnvironmentType = environmentType;
            SurfaceType = surfaceType;
            BaseRadiusOverride = baseRadiusOverride;
            BaseIntensity = baseIntensity;
        }
    }

    /// <summary>
    /// Static or dynamic room/zone node in the level's acoustic topology graph.
    /// </summary>
    public readonly struct AcousticRoomDescriptor
    {
        public readonly RoomId RoomId;
        public readonly AcousticEnvironmentType EnvironmentType;
        public readonly Vector3 Center;

        public AcousticRoomDescriptor(RoomId roomId, AcousticEnvironmentType environmentType, Vector3 center)
        {
            RoomId = roomId;
            EnvironmentType = environmentType;
            Center = center;
        }
    }

    /// <summary>
    /// Portal (doorway, corridor opening, vent, aperture) linking two acoustic rooms.
    /// </summary>
    public struct AcousticPortalDescriptor
    {
        public PortalId PortalId;
        public RoomId RoomA;
        public RoomId RoomB;
        public Vector3 WorldPosition;
        public float Transmittance;
    }

    /// <summary>
    /// Cached room-to-room wave propagation summary used to avoid brute-force raycasts across geometry.
    /// </summary>
    public readonly struct CachedAcousticPath
    {
        public readonly bool IsReachable;
        public readonly float CumulativeTransmittance;
        public readonly float PortalTraversalDistance;
        public readonly int HopCount;

        public CachedAcousticPath(
            bool isReachable,
            float cumulativeTransmittance,
            float portalTraversalDistance,
            int hopCount)
        {
            IsReachable = isReachable;
            CumulativeTransmittance = cumulativeTransmittance;
            PortalTraversalDistance = portalTraversalDistance;
            HopCount = hopCount;
        }
    }

    /// <summary>
    /// Queued line-of-sound geometry occlusion &amp; portal diffraction check evaluated in frame-budgeted batches.
    /// </summary>
    public readonly struct AcousticOcclusionQuery
    {
        public readonly SimEntityId SourceEntityId;
        public readonly SimEntityId ListenerEntityId;
        public readonly Vector3 Origin;
        public readonly Vector3 Target;
        public readonly float UnoccludedIntensity;
        public readonly AcousticImpulseCategory Category;
        public readonly double SimulationTime;
        public readonly bool UseSolidWallAttenuation;
        public readonly bool HasPortalDiffractionPath;
        public readonly float PortalDiffractionIntensity;

        public AcousticOcclusionQuery(
            SimEntityId sourceEntityId,
            SimEntityId listenerEntityId,
            Vector3 origin,
            Vector3 target,
            float unoccludedIntensity,
            AcousticImpulseCategory category,
            double simulationTime,
            bool useSolidWallAttenuation = false,
            bool hasPortalDiffractionPath = false,
            float portalDiffractionIntensity = 0f)
        {
            SourceEntityId = sourceEntityId;
            ListenerEntityId = listenerEntityId;
            Origin = origin;
            Target = target;
            UnoccludedIntensity = unoccludedIntensity;
            Category = category;
            SimulationTime = simulationTime;
            UseSolidWallAttenuation = useSolidWallAttenuation;
            HasPortalDiffractionPath = hasPortalDiffractionPath;
            PortalDiffractionIntensity = portalDiffractionIntensity;
        }
    }

    /// <summary>
    /// Result produced after evaluating a batched occlusion query.
    /// </summary>
    public readonly struct AcousticOcclusionResult
    {
        public readonly AcousticOcclusionQuery Query;
        public readonly bool IsOccluded;
        public readonly float FinalAudibleIntensity;

        public AcousticOcclusionResult(AcousticOcclusionQuery query, bool isOccluded, float finalAudibleIntensity)
        {
            Query = query;
            IsOccluded = isOccluded;
            FinalAudibleIntensity = finalAudibleIntensity;
        }
    }

    /// <summary>
    /// Abstraction over Unity physics raycast/linecast so acoustic occlusion batching is engine-idiomatic
    /// and fully unit-testable in EditMode without scene physics colliders.
    /// </summary>
    public interface IAcousticOcclusionQueryBackend
    {
        bool IsLineOccluded(Vector3 origin, Vector3 target);
    }

    public interface IAcousticEmitter
    {
        SimEntityId EmitterEntityId { get; }
        RoomId CurrentRoomId { get; }
        AcousticEnvironmentType CurrentEnvironmentType { get; }
    }

    public interface IAcousticListener
    {
        SimEntityId ListenerEntityId { get; }
        RoomId CurrentRoomId { get; }
        Vector3 ListenerPosition { get; }
        float HearingSensitivityMultiplier { get; }
        void OnAcousticStimulusReceived(in AcousticOcclusionResult stimulus);
    }

    public interface IAcousticGraphCache
    {
        int RoomCount { get; }
        int PortalCount { get; }
        int CachedPathCount { get; }

        void RegisterRoom(in AcousticRoomDescriptor room);
        void RegisterPortal(in AcousticPortalDescriptor portal);
        void UpdatePortalTransmittance(PortalId portalId, float newTransmittance);
        CachedAcousticPath GetOrComputePath(RoomId fromRoom, RoomId toRoom);
        void InvalidateCache();
        void ClearAll();
    }

    public interface IAcousticOcclusionBatcher
    {
        int PendingQueryCount { get; }
        bool ShouldThrottleFootstep(SimEntityId emitterEntityId, double currentSimulationTime);
        void RecordFootstepEmission(SimEntityId emitterEntityId, double currentSimulationTime);
        bool EnqueueOcclusionQuery(in AcousticOcclusionQuery query);
        int ProcessBatch(Action<AcousticOcclusionResult> onResultProcessed);
        void Clear();
    }

    /// <summary>
    /// Zero-allocation telemetry record of an evaluated acoustic ray/diffraction path for debug visualization.
    /// </summary>
    public readonly struct AcousticDebugRay
    {
        public readonly Vector3 Origin;
        public readonly Vector3 Target;
        public readonly bool IsOccluded;
        public readonly bool UsedPortalDiffraction;
        public readonly float FinalAudibleIntensity;
        public readonly double RecordedAtTime;

        public AcousticDebugRay(
            Vector3 origin,
            Vector3 target,
            bool isOccluded,
            bool usedPortalDiffraction,
            float finalAudibleIntensity,
            double recordedAtTime)
        {
            Origin = origin;
            Target = target;
            IsOccluded = isOccluded;
            UsedPortalDiffraction = usedPortalDiffraction;
            FinalAudibleIntensity = finalAudibleIntensity;
            RecordedAtTime = recordedAtTime;
        }
    }

    /// <summary>
    /// Top-level facade for the GDO v1.0 Acoustic Propagation &amp; Geometry Occlusion subsystem.
    /// </summary>
    public interface IAcousticPropagationModule
    {
        IAcousticGraphCache GraphCache { get; }
        IAcousticOcclusionBatcher OcclusionBatcher { get; }
        int ActiveDebugRayCount { get; }

        bool RegisterListener(IAcousticListener listener);
        bool UnregisterListener(SimEntityId listenerEntityId);
        void EmitAcousticImpulse(in AcousticEmissionRequest request);
        void ProcessPendingOcclusionQueries();
        int CopyRecentDebugRays(AcousticDebugRay[] destination, double currentSimulationTime, float maxAgeSeconds);
        void ClearDebugRays();
    }
}
