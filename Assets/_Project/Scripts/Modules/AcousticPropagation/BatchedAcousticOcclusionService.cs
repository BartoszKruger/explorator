using System;
using System.Collections.Generic;
using Explorator.Config;
using Explorator.Core.Identifiers;
using UnityEngine;

namespace Explorator.Modules.AcousticPropagation
{
    /// <summary>
    /// Default Unity Physics backend for geometry occlusion linecasts.
    /// </summary>
    public sealed class UnityPhysicsOcclusionBackend : IAcousticOcclusionQueryBackend
    {
        private readonly int _occlusionLayerMask;

        public UnityPhysicsOcclusionBackend(int occlusionLayerMask = Physics.DefaultRaycastLayers)
        {
            _occlusionLayerMask = occlusionLayerMask;
        }

        public bool IsLineOccluded(Vector3 origin, Vector3 target)
        {
            return Physics.Linecast(origin, target, _occlusionLayerMask, QueryTriggerInteraction.Ignore);
        }
    }

    /// <summary>
    /// Fixed-capacity ring-buffer occlusion batcher with configurable per-emitter footstep throttling
    /// and per-frame query budgeting read directly from <see cref="IGameBalanceConfigProvider"/>.
    /// Eliminates brute-force raycast spam on every footstep and allocates zero memory in hot paths.
    /// </summary>
    public sealed class BatchedAcousticOcclusionService : IAcousticOcclusionBatcher
    {
        private readonly IGameBalanceConfigProvider _configProvider;
        private readonly IAcousticOcclusionQueryBackend _queryBackend;
        private readonly AcousticOcclusionQuery[] _ringBuffer;
        private readonly Dictionary<SimEntityId, double> _lastFootstepTimeByEmitter;

        private int _head;
        private int _tail;
        private int _count;

        public int PendingQueryCount => _count;

        public BatchedAcousticOcclusionService(
            IGameBalanceConfigProvider configProvider,
            IAcousticOcclusionQueryBackend queryBackend = null,
            int ringBufferCapacity = 256)
        {
            _configProvider = configProvider ?? throw new ArgumentNullException(nameof(configProvider));
            _queryBackend = queryBackend ?? new UnityPhysicsOcclusionBackend();
            _ringBuffer = new AcousticOcclusionQuery[Math.Max(16, ringBufferCapacity)];
            _lastFootstepTimeByEmitter = new Dictionary<SimEntityId, double>(32);
        }

        public bool ShouldThrottleFootstep(SimEntityId emitterEntityId, double currentSimulationTime)
        {
            if (!emitterEntityId.IsValid)
            {
                return true;
            }

            float minInterval = _configProvider.Current.AcousticPropagation.FootstepEmissionMinIntervalSeconds;
            if (minInterval <= 0f)
            {
                return false;
            }

            if (_lastFootstepTimeByEmitter.TryGetValue(emitterEntityId, out double lastTime))
            {
                return (currentSimulationTime - lastTime) < minInterval;
            }

            return false;
        }

        public void RecordFootstepEmission(SimEntityId emitterEntityId, double currentSimulationTime)
        {
            if (emitterEntityId.IsValid)
            {
                _lastFootstepTimeByEmitter[emitterEntityId] = currentSimulationTime;
            }
        }

        public bool EnqueueOcclusionQuery(in AcousticOcclusionQuery query)
        {
            if (_count >= _ringBuffer.Length)
            {
                return false;
            }

            _ringBuffer[_tail] = query;
            _tail = (_tail + 1) % _ringBuffer.Length;
            _count++;
            return true;
        }

        public int ProcessBatch(Action<AcousticOcclusionResult> onResultProcessed)
        {
            if (_count == 0)
            {
                return 0;
            }

            AcousticPropagationConfig cfg = _configProvider.Current.AcousticPropagation;
            int budget = cfg.MaxOcclusionQueriesPerFrame > 0 ? cfg.MaxOcclusionQueriesPerFrame : _count;
            int toProcess = Math.Min(_count, budget);
            float genericOcclusionFactor = Mathf.Clamp01(cfg.GeometryOcclusionAttenuationFactor);
            float solidWallFactor = Mathf.Clamp01(cfg.SolidWallOcclusionAttenuation);
            float floorCeilingFactor = Mathf.Clamp01(cfg.FloorCeilingOcclusionAttenuation);
            float minAudible = cfg.MinimumAudibleIntensityThreshold;

            for (int i = 0; i < toProcess; i++)
            {
                AcousticOcclusionQuery query = _ringBuffer[_head];
                _head = (_head + 1) % _ringBuffer.Length;
                _count--;

                bool occluded = _queryBackend.IsLineOccluded(query.Origin, query.Target);
                float directIntensity;
                if (!occluded)
                {
                    directIntensity = query.UnoccludedIntensity;
                }
                else if (query.UseSolidWallAttenuation)
                {
                    // Thick walls, floors, and closed partitions physically block/heavily attenuate direct sound waves.
                    float verticalDelta = Mathf.Abs(query.Target.y - query.Origin.y);
                    float barrierFactor = verticalDelta > 2.2f ? floorCeilingFactor : solidWallFactor;
                    directIntensity = query.UnoccludedIntensity * barrierFactor;
                }
                else
                {
                    directIntensity = query.UnoccludedIntensity * genericOcclusionFactor;
                }

                // If direct path is occluded by a corner/partition, sound can still diffract physically
                // along a cached open portal/corridor path.
                float finalIntensity = query.HasPortalDiffractionPath
                    ? Mathf.Max(directIntensity, query.PortalDiffractionIntensity)
                    : directIntensity;

                if (finalIntensity >= minAudible)
                {
                    onResultProcessed?.Invoke(new AcousticOcclusionResult(query, occluded, finalIntensity));
                }
            }

            return toProcess;
        }

        public void Clear()
        {
            _head = 0;
            _tail = 0;
            _count = 0;
            _lastFootstepTimeByEmitter.Clear();
        }
    }
}
