using System;
using System.Collections.Generic;
using Explorator.Config;
using Explorator.Core.Authority;
using Explorator.Core.Enums;
using Explorator.Core.Events;
using Explorator.Core.Identifiers;
using Explorator.Core.Optimization.Pooling;
using Explorator.Core.Optimization.Spatial;
using UnityEngine;

namespace Explorator.Modules.AcousticPropagation
{
    /// <summary>
    /// Concrete GDO v1.0 Acoustic Propagation &amp; Geometry Occlusion subsystem.
    /// Routes emitted impulses through pre-allocated pools, spatial listener grids, cached room-portal paths,
    /// throttled batched occlusion queries, the typed event bus, and 2P co-op state replication.
    /// </summary>
    public sealed class AcousticPropagationModule : IAcousticPropagationModule
    {
        private readonly IGameBalanceConfigProvider _configProvider;
        private readonly IEventBus _eventBus;
        private readonly INetworkAuthority _authority;
        private readonly IDomainPoolRegistry _poolRegistry;
        private readonly ISpatialPartitioningService _spatialService;

        private readonly Dictionary<SimEntityId, IAcousticListener> _listeners = new Dictionary<SimEntityId, IAcousticListener>(64);
        private readonly Dictionary<SimEntityId, AcousticListenerSpatialRecord> _spatialRecords = new Dictionary<SimEntityId, AcousticListenerSpatialRecord>(64);
        private readonly List<AcousticListenerSpatialRecord> _queryScratch = new List<AcousticListenerSpatialRecord>(32);
        private readonly AcousticDebugRay[] _debugRayRing = new AcousticDebugRay[64];
        private int _debugRayWriteCursor;
        private int _debugRayCount;
        private readonly Action<AcousticOcclusionResult> _deliverResultCallback;

        public IAcousticGraphCache GraphCache { get; }
        public IAcousticOcclusionBatcher OcclusionBatcher { get; }
        public int ActiveDebugRayCount => _debugRayCount;

        public AcousticPropagationModule(
            IGameBalanceConfigProvider configProvider,
            IEventBus eventBus,
            INetworkAuthority authority,
            IDomainPoolRegistry poolRegistry,
            ISpatialPartitioningService spatialService,
            IAcousticGraphCache graphCache,
            IAcousticOcclusionBatcher occlusionBatcher)
        {
            _configProvider = configProvider ?? throw new ArgumentNullException(nameof(configProvider));
            _eventBus = eventBus;
            _authority = authority;
            _poolRegistry = poolRegistry;
            _spatialService = spatialService;
            GraphCache = graphCache ?? throw new ArgumentNullException(nameof(graphCache));
            OcclusionBatcher = occlusionBatcher ?? throw new ArgumentNullException(nameof(occlusionBatcher));
            _deliverResultCallback = DeliverOcclusionResult;
        }

        public bool RegisterListener(IAcousticListener listener)
        {
            if (listener == null || !listener.ListenerEntityId.IsValid || _listeners.ContainsKey(listener.ListenerEntityId))
            {
                return false;
            }

            _listeners[listener.ListenerEntityId] = listener;
            var record = new AcousticListenerSpatialRecord
            {
                EntityId = listener.ListenerEntityId,
                CurrentRoomId = listener.CurrentRoomId,
                Position = listener.ListenerPosition,
                HearingSensitivityMultiplier = listener.HearingSensitivityMultiplier,
                IsListening = true
            };
            _spatialRecords[listener.ListenerEntityId] = record;
            _spatialService?.AIListeners.Insert(record);
            return true;
        }

        public bool UnregisterListener(SimEntityId listenerEntityId)
        {
            if (!_listeners.Remove(listenerEntityId))
            {
                return false;
            }

            _spatialRecords.Remove(listenerEntityId);
            _spatialService?.AIListeners.Remove(listenerEntityId);
            return true;
        }

        public void SyncListenerPosition(SimEntityId listenerEntityId, Vector3 worldPosition, RoomId roomId)
        {
            if (_spatialRecords.TryGetValue(listenerEntityId, out AcousticListenerSpatialRecord record))
            {
                record.Position = worldPosition;
                record.CurrentRoomId = roomId;
                _spatialService?.AIListeners.UpdatePosition(listenerEntityId, worldPosition);
            }
        }

        public void EmitAcousticImpulse(in AcousticEmissionRequest request)
        {
            if (request.BaseRadiusOverride <= 0.0001f && request.BaseIntensity <= 0.0001f)
            {
                return;
            }

            double now = _authority != null ? _authority.AuthoritativeTime : 0.0;
            if (request.Category == AcousticImpulseCategory.Footstep
                && OcclusionBatcher.ShouldThrottleFootstep(request.SourceEntityId, now))
            {
                return;
            }

            AcousticPropagationConfig cfg = _configProvider.Current.AcousticPropagation;
            float baseRadius = request.BaseRadiusOverride >= 0f
                ? request.BaseRadiusOverride
                : cfg.StandingWalkNoiseRadius;

            float surfaceMult = cfg.GetSurfaceMultiplier(request.SurfaceType);
            float envMult = request.EnvironmentType == AcousticEnvironmentType.Corridor
                ? Mathf.Max(0.1f, cfg.CorridorPropagationMultiplier)
                : 1f;

            float effectiveRadius = baseRadius * surfaceMult * envMult;
            if (effectiveRadius <= 0.01f)
            {
                return;
            }

            if (request.Category == AcousticImpulseCategory.Footstep)
            {
                OcclusionBatcher.RecordFootstepEmission(request.SourceEntityId, now);
            }

            PooledAcousticImpulse pooled = _poolRegistry != null ? _poolRegistry.AcousticImpulses.Rent() : null;
            if (pooled != null)
            {
                pooled.SourceEntityId = request.SourceEntityId;
                pooled.SourceRoomId = request.SourceRoomId;
                pooled.WorldPosition = request.WorldPosition;
                pooled.Category = request.Category;
                pooled.EnvironmentType = request.EnvironmentType;
                pooled.SurfaceType = request.SurfaceType;
                pooled.EffectiveRadius = effectiveRadius;
                pooled.Intensity = request.BaseIntensity;
                pooled.CreatedAtTime = now;
            }

            try
            {
                // 1. Publish zero-alloc struct event for UI/debug visualizers & subscribers
                _eventBus?.Publish(new AcousticImpulseEvent(
                    request.SourceEntityId,
                    request.SourceRoomId,
                    request.WorldPosition,
                    request.Category,
                    request.EnvironmentType,
                    request.SurfaceType,
                    effectiveRadius,
                    request.BaseIntensity,
                    now));

                // 2. Authoritative replication for 2-Player Co-op
                if (_authority != null && _authority.HasStateAuthority)
                {
                    var rep = new AcousticEventReplicationData
                    {
                        SequenceTick = _authority.CurrentSimulationTick,
                        SourceEntityId = request.SourceEntityId,
                        SourceRoomId = request.SourceRoomId,
                        WorldPosition = request.WorldPosition,
                        Category = request.Category,
                        EnvironmentType = request.EnvironmentType,
                        SurfaceType = request.SurfaceType,
                        EffectiveRadius = effectiveRadius,
                        Intensity = request.BaseIntensity,
                        ServerTimestamp = now
                    };
                    _authority.Replicator?.ReplicateAcousticEvent(in rep);
                }

                // 3. Localized O(1) spatial query + cached room/portal diffraction + solid wall occlusion batching
                if (_spatialService != null && _listeners.Count > 0)
                {
                    int candidateCount = _spatialService.AIListeners.QueryRadius(request.WorldPosition, effectiveRadius, _queryScratch);
                    float attenuationPerMeter = cfg.GetEnvironmentAttenuation(request.EnvironmentType);
                    float minAudible = cfg.MinimumAudibleIntensityThreshold;
                    float hopRetention = Mathf.Clamp01(1f - cfg.PortalDiffractionLossPerHop);

                    for (int i = 0; i < candidateCount; i++)
                    {
                        AcousticListenerSpatialRecord listenerRec = _queryScratch[i];
                        if (!listenerRec.IsListening || listenerRec.EntityId == request.SourceEntityId)
                        {
                            continue;
                        }

                        float directDistance = Vector3.Distance(request.WorldPosition, listenerRec.Position);
                        if (directDistance > effectiveRadius)
                        {
                            continue;
                        }

                        bool differentRooms = request.SourceRoomId.IsValid
                            && listenerRec.CurrentRoomId.IsValid
                            && request.SourceRoomId != listenerRec.CurrentRoomId;

                        float directDistFactor = Mathf.Clamp01(1f - (directDistance / effectiveRadius));
                        float directUnoccludedIntensity = request.BaseIntensity
                            * directDistFactor
                            * Mathf.Clamp01(1f - (directDistance * attenuationPerMeter * 0.25f))
                            * listenerRec.HearingSensitivityMultiplier;

                        bool hasPortalDiffraction = false;
                        float portalDiffractionIntensity = 0f;

                        if (differentRooms)
                        {
                            CachedAcousticPath roomPath = GraphCache.GetOrComputePath(request.SourceRoomId, listenerRec.CurrentRoomId);
                            if (roomPath.IsReachable)
                            {
                                float portalTotalDistance = directDistance + roomPath.PortalTraversalDistance;
                                if (portalTotalDistance <= effectiveRadius)
                                {
                                    float portalDistFactor = Mathf.Clamp01(1f - (portalTotalDistance / effectiveRadius));
                                    float diffractionFactor = 1f;
                                    for (int h = 0; h < roomPath.HopCount; h++)
                                    {
                                        diffractionFactor *= hopRetention;
                                    }

                                    portalDiffractionIntensity = request.BaseIntensity
                                        * portalDistFactor
                                        * roomPath.CumulativeTransmittance
                                        * diffractionFactor
                                        * listenerRec.HearingSensitivityMultiplier;

                                    hasPortalDiffraction = portalDiffractionIntensity >= minAudible;
                                }
                            }
                            else
                            {
                                // Separated rooms with no open/reachable portal: thick partition blocks direct transmission.
                                directUnoccludedIntensity *= Mathf.Clamp01(cfg.SolidWallOcclusionAttenuation);
                            }
                        }

                        if (directUnoccludedIntensity < minAudible && !hasPortalDiffraction)
                        {
                            continue;
                        }

                        OcclusionBatcher.EnqueueOcclusionQuery(new AcousticOcclusionQuery(
                            request.SourceEntityId,
                            listenerRec.EntityId,
                            request.WorldPosition,
                            listenerRec.Position,
                            directUnoccludedIntensity,
                            request.Category,
                            now,
                            useSolidWallAttenuation: true,
                            hasPortalDiffractionPath: hasPortalDiffraction,
                            portalDiffractionIntensity: portalDiffractionIntensity));
                    }
                }
            }
            finally
            {
                if (pooled != null)
                {
                    _poolRegistry.AcousticImpulses.Return(pooled);
                }
            }
        }

        public void ProcessPendingOcclusionQueries()
        {
            OcclusionBatcher.ProcessBatch(_deliverResultCallback);
        }

        public int CopyRecentDebugRays(AcousticDebugRay[] destination, double currentSimulationTime, float maxAgeSeconds)
        {
            if (destination == null || _debugRayCount == 0)
            {
                return 0;
            }

            int written = 0;
            for (int i = 0; i < _debugRayCount && written < destination.Length; i++)
            {
                AcousticDebugRay ray = _debugRayRing[i];
                if ((currentSimulationTime - ray.RecordedAtTime) <= maxAgeSeconds)
                {
                    destination[written++] = ray;
                }
            }
            return written;
        }

        public void ClearDebugRays()
        {
            _debugRayWriteCursor = 0;
            _debugRayCount = 0;
        }

        private void DeliverOcclusionResult(AcousticOcclusionResult result)
        {
            _debugRayRing[_debugRayWriteCursor] = new AcousticDebugRay(
                result.Query.Origin,
                result.Query.Target,
                result.IsOccluded,
                result.IsOccluded && result.Query.HasPortalDiffractionPath,
                result.FinalAudibleIntensity,
                result.Query.SimulationTime);
            _debugRayWriteCursor = (_debugRayWriteCursor + 1) % _debugRayRing.Length;
            if (_debugRayCount < _debugRayRing.Length)
            {
                _debugRayCount++;
            }

            if (_listeners.TryGetValue(result.Query.ListenerEntityId, out IAcousticListener listener))
            {
                listener.OnAcousticStimulusReceived(in result);
            }
        }
    }
}
