using System;
using System.Collections.Generic;
using Explorator.Config;
using Explorator.Core.Authority;
using Explorator.Core.Enums;
using Explorator.Core.Events;
using Explorator.Core.Identifiers;
using Explorator.Core.Optimization.Pooling;
using Explorator.Core.Optimization.Scheduling;
using Explorator.Core.Optimization.Spatial;
using UnityEngine;

namespace Explorator.Modules.AISocialNetwork
{
    /// <summary>
    /// Concrete facade for the GDO v1.0 Living AI Communication Network subsystem.
    /// Coordinates AI agents, shared event-driven Blackboard, Conversational Continuity,
    /// Scheduled HQ Check-ins, Simultaneous 2P Takedowns, Spatial Minimap indexing, and Time-Sliced LOD updates.
    /// </summary>
    public sealed class AISocialNetworkModule : IAISocialNetworkModule
    {
        private readonly IGameBalanceConfigProvider _configProvider;
        private readonly IEventBus _eventBus;
        private readonly INetworkAuthority _authority;
        private readonly ISpatialPartitioningService _spatialService;
        private readonly IDomainPoolRegistry _poolRegistry;
        private readonly ITimeSlicedUpdateScheduler _lodScheduler;
        private readonly Action<SimEntityId, RoomId, Vector3, AcousticImpulseCategory, float> _onEmitNeutralizationNoise;

        private readonly Dictionary<SimEntityId, IAIAgent> _agents = new Dictionary<SimEntityId, IAIAgent>(64);
        private readonly Dictionary<SimEntityId, MinimapEntitySpatialRecord> _minimapRecords = new Dictionary<SimEntityId, MinimapEntitySpatialRecord>(64);

        public IAIBlackboardNetwork BlackboardNetwork { get; }
        public IConversationCoordinator ConversationCoordinator { get; }
        public IHQCheckInScheduler HQCheckInScheduler { get; }
        public ISimultaneousTakedownCoordinator SimultaneousTakedownCoordinator { get; }

        public AISocialNetworkModule(
            IGameBalanceConfigProvider configProvider,
            IEventBus eventBus,
            INetworkAuthority authority,
            ISpatialPartitioningService spatialService,
            IDomainPoolRegistry poolRegistry,
            ITimeSlicedUpdateScheduler lodScheduler,
            Action<SimEntityId, RoomId, Vector3, AcousticImpulseCategory, float> onEmitNeutralizationNoise = null)
        {
            _configProvider = configProvider ?? throw new ArgumentNullException(nameof(configProvider));
            _eventBus = eventBus;
            _authority = authority;
            _spatialService = spatialService;
            _poolRegistry = poolRegistry;
            _lodScheduler = lodScheduler;
            _onEmitNeutralizationNoise = onEmitNeutralizationNoise;

            BlackboardNetwork = new AIBlackboardNetwork(eventBus, () => _agents.Values);
            ConversationCoordinator = new ConversationalContinuityCoordinator(configProvider, eventBus, authority, LookupAgent, BlackboardNetwork);
            HQCheckInScheduler = new HQCheckInScheduler(configProvider, eventBus, authority, LookupAgent, BlackboardNetwork);
            SimultaneousTakedownCoordinator = new SimultaneousTakedownCoordinator(configProvider, eventBus, authority, LookupAgent);
        }

        /// <summary>
        /// Factory helper creating and registering a fully wired <see cref="AIAgentController"/>.
        /// </summary>
        public AIAgentController SpawnAndRegisterAgent(
            Vector3 position,
            Vector3 forward,
            RoomId roomId,
            IAIVisionLosBackend visionLosBackend = null,
            Func<Vector3[], int> playerPositionsProvider = null,
            bool enrollInScheduledHQCheckIns = false,
            double firstCheckInDueTime = -1.0)
        {
            SimEntityId id = _authority.AllocateAuthoritativeEntityId();
            var agent = new AIAgentController(
                id,
                position,
                forward,
                roomId,
                _configProvider,
                _eventBus,
                _authority,
                _spatialService,
                _poolRegistry,
                BlackboardNetwork,
                visionLosBackend,
                HandleAgentNeutralized,
                HandleUnconsciousAllyDiscovered,
                playerPositionsProvider);

            RegisterAgent(agent);

            if (enrollInScheduledHQCheckIns)
            {
                double nextTime = firstCheckInDueTime >= 0.0
                    ? firstCheckInDueTime
                    : _authority.AuthoritativeTime + _configProvider.Current.AISocialNetwork.CheckInIntervalSeconds;
                HQCheckInScheduler.RegisterRadioLinkedAgent(id, nextTime);
            }

            return agent;
        }

        public bool RegisterAgent(IAIAgent agent)
        {
            if (agent == null || !agent.AgentId.IsValid || _agents.ContainsKey(agent.AgentId))
            {
                return false;
            }

            _agents[agent.AgentId] = agent;
            _lodScheduler?.Register(agent);

            // Register in spatial minimap index as UNTAGGED by default (GDO Section 5: No Free Radar Data!)
            if (_spatialService != null)
            {
                var minimapRec = new MinimapEntitySpatialRecord
                {
                    EntityId = agent.AgentId,
                    Position = agent.WorldPosition,
                    Forward = agent.ForwardDirection,
                    IsManuallyTagged = false
                };
                _minimapRecords[agent.AgentId] = minimapRec;
                _spatialService.MinimapEntities.Insert(minimapRec);
            }

            return true;
        }

        public bool UnregisterAgent(SimEntityId agentId)
        {
            if (!_agents.Remove(agentId))
            {
                return false;
            }

            _lodScheduler?.Unregister(agentId);
            HQCheckInScheduler.UnregisterAgent(agentId);

            if (_minimapRecords.Remove(agentId))
            {
                _spatialService?.MinimapEntities.Remove(agentId);
            }

            _spatialService?.Bodies.Remove(agentId);
            return true;
        }

        public bool TryGetAgent(SimEntityId agentId, out IAIAgent agent)
        {
            return _agents.TryGetValue(agentId, out agent);
        }

        public void SyncAgentSpatialTelemetry(SimEntityId agentId)
        {
            if (!_agents.TryGetValue(agentId, out IAIAgent agent))
            {
                return;
            }

            if (_minimapRecords.TryGetValue(agentId, out MinimapEntitySpatialRecord rec))
            {
                rec.Position = agent.WorldPosition;
                rec.Forward = agent.ForwardDirection;
                _spatialService?.MinimapEntities.UpdatePosition(agentId, agent.WorldPosition);
            }
        }

        public void TickSocialNetwork(float deltaTime, double simulationTime)
        {
            ConversationCoordinator.TickConversations(deltaTime, simulationTime);
            HQCheckInScheduler.TickCheckInTimers(simulationTime);

            // Keep spatial minimap coordinates synchronized with live AI poses
            foreach (KeyValuePair<SimEntityId, IAIAgent> kvp in _agents)
            {
                if (_minimapRecords.TryGetValue(kvp.Key, out MinimapEntitySpatialRecord rec))
                {
                    IAIAgent agent = kvp.Value;
                    rec.Position = agent.WorldPosition;
                    rec.Forward = agent.ForwardDirection;
                    _spatialService?.MinimapEntities.UpdatePosition(kvp.Key, agent.WorldPosition);
                }
            }
        }

        public void ReturnAllBloodMarkersToPool()
        {
            foreach (IAIAgent agent in _agents.Values)
            {
                if (agent is AIAgentController controller)
                {
                    controller.ReturnSpawnedBloodMarkersToPool();
                }
            }
        }

        private IAIAgent LookupAgent(SimEntityId agentId)
        {
            _agents.TryGetValue(agentId, out IAIAgent agent);
            return agent;
        }

        private void HandleAgentNeutralized(
            SimEntityId agentId,
            NeutralizationMethod method,
            Vector3 worldPosition,
            RoomId roomId,
            float toolAcousticMultiplier)
        {
            double now = _authority != null ? _authority.AuthoritativeTime : 0.0;

            // Notify Conversational Continuity (detects mid-sentence cutoff or synchronous 2P elimination)
            ConversationCoordinator.NotifyAgentSilentOrNeutralized(agentId, now);

            // Notify HQ Check-In Scheduler (starts ticking-clock countdown to next scheduled check-in)
            HQCheckInScheduler.NotifyAgentNeutralized(agentId, now);

            // Emit neutralization acoustic impulse scaled by tool/method
            if (_onEmitNeutralizationNoise != null && toolAcousticMultiplier > 0.001f)
            {
                AcousticPropagationConfig acCfg = _configProvider.Current.AcousticPropagation;
                float baseRadius = method == NeutralizationMethod.Lethal
                    ? acCfg.NeutralizationLethalNoiseRadius * toolAcousticMultiplier
                    : acCfg.NeutralizationNonLethalNoiseRadius * toolAcousticMultiplier;

                if (baseRadius > 0.01f)
                {
                    _onEmitNeutralizationNoise(agentId, roomId, worldPosition, AcousticImpulseCategory.Neutralization, baseRadius);
                }
            }
        }

        private void HandleUnconsciousAllyDiscovered(SimEntityId discovererId, SimEntityId unconsciousAllyId, double simulationTime)
        {
            if (_agents.TryGetValue(unconsciousAllyId, out IAIAgent ally))
            {
                ally.WakeFromUnconscious(discovererId, simulationTime);
            }
        }
    }
}
