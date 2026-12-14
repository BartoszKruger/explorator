using System;
using System.Collections.Generic;
using Explorator.Config;
using Explorator.Core.Authority;
using Explorator.Core.Events;
using Explorator.Core.Identifiers;
using Explorator.Core.Optimization.Pooling;
using Explorator.Core.Optimization.Spatial;
using UnityEngine;

namespace Explorator.Modules.LocationalInjury
{
    /// <summary>
    /// Concrete facade for the GDO v1.0 Locational Injury &amp; Combat First Aid subsystem.
    /// Coordinates injury receivers, trauma-induced First Aid interruption, and pooled bleeding trail markers
    /// indexed into <see cref="ISpatialPartitioningService.BloodTrails"/>.
    /// </summary>
    public sealed class LocationalInjuryModule : ILocationalInjuryModule
    {
        private readonly IGameBalanceConfigProvider _configProvider;
        private readonly INetworkAuthority _authority;
        private readonly IDomainPoolRegistry _poolRegistry;
        private readonly ISpatialPartitioningService _spatialService;

        private readonly Dictionary<SimEntityId, IInjuryReceiver> _receivers = new Dictionary<SimEntityId, IInjuryReceiver>(4);
        private readonly Dictionary<SimEntityId, float> _bleedDropTimers = new Dictionary<SimEntityId, float>(4);
        private readonly List<PooledBloodStainMarker> _activeBloodMarkers = new List<PooledBloodStainMarker>(64);
        private readonly List<SimEntityId> _receiverKeysScratch = new List<SimEntityId>(4);

        public IFirstAidCoordinator FirstAidCoordinator { get; }

        public LocationalInjuryModule(
            IGameBalanceConfigProvider configProvider,
            IEventBus eventBus,
            INetworkAuthority authority,
            IDomainPoolRegistry poolRegistry,
            ISpatialPartitioningService spatialService)
        {
            _configProvider = configProvider ?? throw new ArgumentNullException(nameof(configProvider));
            _authority = authority;
            _poolRegistry = poolRegistry;
            _spatialService = spatialService;

            FirstAidCoordinator = new CombatFirstAidCoordinator(
                configProvider,
                eventBus,
                authority,
                LookupReceiver);
        }

        public bool RegisterReceiver(IInjuryReceiver receiver)
        {
            if (receiver == null || !receiver.AuthorityEntityId.IsValid || _receivers.ContainsKey(receiver.AuthorityEntityId))
            {
                return false;
            }

            _receivers[receiver.AuthorityEntityId] = receiver;
            _bleedDropTimers[receiver.AuthorityEntityId] = 0f;
            return true;
        }

        public bool UnregisterReceiver(SimEntityId entityId)
        {
            if (!_receivers.Remove(entityId))
            {
                return false;
            }

            _bleedDropTimers.Remove(entityId);
            FirstAidCoordinator.CancelFirstAid(entityId);
            return true;
        }

        public bool TryGetReceiver(SimEntityId entityId, out IInjuryReceiver receiver)
        {
            return _receivers.TryGetValue(entityId, out receiver);
        }

        public bool TryGetMechanicalProfile(SimEntityId entityId, out LimbMechanicalProfile profile)
        {
            if (_receivers.TryGetValue(entityId, out IInjuryReceiver receiver))
            {
                profile = receiver.EvaluateMechanicalProfile();
                return true;
            }

            profile = default;
            return false;
        }

        public void ApplyTrauma(SimEntityId targetEntityId, in LimbTraumaImpact impact)
        {
            if (!_receivers.TryGetValue(targetEntityId, out IInjuryReceiver receiver))
            {
                return;
            }

            // Taking trauma while bandaging interrupts First Aid immediately (GDO Section 3).
            if (FirstAidCoordinator.IsFirstAidActive(targetEntityId))
            {
                FirstAidCoordinator.CancelFirstAid(targetEntityId);
            }

            receiver.ApplyLocationalTrauma(in impact);
        }

        public void TickBleedingAndFirstAid(float deltaTime, Func<SimEntityId, Vector3> positionLookup)
        {
            FirstAidCoordinator.TickFirstAid(deltaTime);

            if (deltaTime <= 0f)
            {
                return;
            }

            double now = _authority != null ? _authority.AuthoritativeTime : 0.0;
            LocationalInjuryConfig cfg = _configProvider.Current.LocationalInjury;

            // Expire old pooled blood stains and return them cleanly to pool
            for (int i = _activeBloodMarkers.Count - 1; i >= 0; i--)
            {
                PooledBloodStainMarker marker = _activeBloodMarkers[i];
                if (now >= marker.ExpiresAtTime)
                {
                    _spatialService?.BloodTrails.Remove(marker.MarkerId);
                    _poolRegistry?.BloodStainMarkers.Return(marker);
                    int last = _activeBloodMarkers.Count - 1;
                    _activeBloodMarkers[i] = _activeBloodMarkers[last];
                    _activeBloodMarkers.RemoveAt(last);
                }
            }

            if (positionLookup == null || _poolRegistry == null || _spatialService == null)
            {
                return;
            }

            float dropInterval = cfg.BleedingTrailDropIntervalSeconds;
            if (dropInterval <= 0f)
            {
                return;
            }

            _receiverKeysScratch.Clear();
            foreach (SimEntityId id in _receivers.Keys)
            {
                _receiverKeysScratch.Add(id);
            }

            for (int i = 0; i < _receiverKeysScratch.Count; i++)
            {
                SimEntityId id = _receiverKeysScratch[i];
                IInjuryReceiver receiver = _receivers[id];
                if (!receiver.IsBleeding)
                {
                    _bleedDropTimers[id] = 0f;
                    continue;
                }

                float timer = _bleedDropTimers[id] + deltaTime;
                if (timer >= dropInterval)
                {
                    timer = 0f;
                    SpawnBloodStainMarker(id, positionLookup(id), now, cfg.BloodStainLifetimeSeconds);
                }
                _bleedDropTimers[id] = timer;
            }
        }

        public void ReturnAllBloodMarkersToPool()
        {
            for (int i = _activeBloodMarkers.Count - 1; i >= 0; i--)
            {
                PooledBloodStainMarker marker = _activeBloodMarkers[i];
                _spatialService?.BloodTrails.Remove(marker.MarkerId);
                _poolRegistry?.BloodStainMarkers.Return(marker);
            }
            _activeBloodMarkers.Clear();
        }

        private void SpawnBloodStainMarker(SimEntityId sourceId, Vector3 position, double now, float lifetime)
        {
            SimEntityId markerId = _authority != null ? _authority.AllocateAuthoritativeEntityId() : SimEntityId.Invalid;
            if (!markerId.IsValid)
            {
                return;
            }

            PooledBloodStainMarker marker = _poolRegistry.BloodStainMarkers.Rent();
            marker.MarkerId = markerId;
            marker.SourceEntityId = sourceId;
            marker.WorldPosition = position;
            marker.SurfaceNormal = Vector3.up;
            marker.CreatedAtTime = now;
            marker.ExpiresAtTime = now + lifetime;
            marker.DiscoveredByAI = false;

            _spatialService.BloodTrails.Insert(marker);
            _activeBloodMarkers.Add(marker);
        }

        private IInjuryReceiver LookupReceiver(SimEntityId entityId)
        {
            _receivers.TryGetValue(entityId, out IInjuryReceiver receiver);
            return receiver;
        }
    }
}
