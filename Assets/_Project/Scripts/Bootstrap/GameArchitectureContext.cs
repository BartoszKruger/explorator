using System;
using System.Collections.Generic;
using Explorator.Config;
using Explorator.Core.Authority;
using Explorator.Core.Enums;
using Explorator.Core.Events;
using Explorator.Core.Identifiers;
using Explorator.Core.MissionLoop;
using Explorator.Core.Optimization.Pooling;
using Explorator.Core.Optimization.Scheduling;
using Explorator.Core.Optimization.Spatial;
using Explorator.Modules.AcousticPropagation;
using Explorator.Modules.AISocialNetwork;
using Explorator.Modules.LocationalInjury;
using Explorator.Modules.LocomotionAndTraversal;
using Explorator.Modules.SituationalAwarenessUI;
using UnityEngine;

namespace Explorator.Bootstrap
{
    /// <summary>
    /// Pure C# composition root owning foundational services and all 5 concrete GDO v1.0 gameplay modules
    /// without static singletons. Usable in runtime Unity scenes and headless EditMode test suites.
    /// </summary>
    public sealed class GameArchitectureContext : IDisposable
    {
        /// <summary>
        /// Thin composition adapter bridging an <see cref="IAIAgent"/> into <see cref="IAcousticListener"/>
        /// while keeping <c>Explorator.AISocial</c> and <c>Explorator.Acoustics</c> assembly-decoupled.
        /// </summary>
        private sealed class AgentAcousticListenerAdapter : IAcousticListener
        {
            private readonly IAIAgent _agent;

            public SimEntityId ListenerEntityId => _agent.AgentId;
            public RoomId CurrentRoomId => _agent.CurrentRoomId;
            public Vector3 ListenerPosition => _agent.WorldPosition;
            public float HearingSensitivityMultiplier => _agent.HearingSensitivityMultiplier;

            public AgentAcousticListenerAdapter(IAIAgent agent)
            {
                _agent = agent;
            }

            public void OnAcousticStimulusReceived(in AcousticOcclusionResult stimulus)
            {
                if (_agent.VitalState != AgentVitalState.Active)
                {
                    return;
                }

                _agent.ReceiveHearingStimulus(new HearingStimulusSample(
                    stimulus.Query.SourceEntityId,
                    stimulus.Query.Origin,
                    stimulus.Query.Category,
                    stimulus.FinalAudibleIntensity,
                    stimulus.Query.SimulationTime));
            }
        }

        private readonly Vector3[] _activePlayerPositionBuffer = new Vector3[SessionConstraints.MaxSupportedPlayers];
        private readonly List<IAIAgent> _registeredAcousticAgents = new List<IAIAgent>(64);
        private readonly AcousticPropagationModule _concreteAcousticModule;
        private readonly AISocialNetworkModule _concreteAISocialModule;
        private bool _disposed;

        public IEventBus EventBus { get; }
        public INetworkAuthority Authority { get; }
        public IGameBalanceConfigProvider ConfigProvider { get; }
        public IDomainPoolRegistry PoolRegistry { get; }
        public ISpatialPartitioningService SpatialService { get; }
        public ITimeSlicedUpdateScheduler LodScheduler { get; }
        public IAcousticGraphCache AcousticGraphCache { get; }
        public IAcousticOcclusionBatcher AcousticOcclusionBatcher { get; }
        public IAcousticPropagationModule AcousticModule => _concreteAcousticModule;
        public ILocationalInjuryModule InjuryModule { get; }
        public ILocomotionAndTraversalModule LocomotionModule { get; }
        public IAISocialNetworkModule AISocialModule => _concreteAISocialModule;
        public ISituationalAwarenessUIModule SituationalUIModule { get; }
        public IMissionLoopStateMachine MissionLoop { get; }

        public GameArchitectureContext(
            GameSessionMode sessionMode = GameSessionMode.SinglePlayer,
            AuthorityRole authorityRole = AuthorityRole.LocalSinglePlayer,
            string balanceConfigJsonPath = null,
            GameBalanceConfigSO fallbackConfigAsset = null,
            IStateReplicator customReplicator = null,
            IAcousticOcclusionQueryBackend customOcclusionBackend = null,
            ITagLineOfSightValidator customTagLosValidator = null)
        {
            EventBus = new TypedEventBus();
            Authority = new UnifiedNetworkAuthority(sessionMode, authorityRole, customReplicator);
            ConfigProvider = new GameBalanceConfigProvider(EventBus, Authority, balanceConfigJsonPath, fallbackConfigAsset);

            GameBalanceConfig activeConfig = ConfigProvider.Current;

            PoolRegistry = new DomainPoolRegistry(activeConfig.BuildPoolSizing());
            SpatialService = new SpatialPartitioningService(activeConfig.BuildSpatialCellSizing());
            LodScheduler = new DistanceLodScheduler(activeConfig.BuildLodScheduleSettings());
            AcousticGraphCache = new AcousticGraphCache(ConfigProvider, EventBus);
            AcousticOcclusionBatcher = new BatchedAcousticOcclusionService(ConfigProvider, customOcclusionBackend);

            _concreteAcousticModule = new AcousticPropagationModule(
                ConfigProvider,
                EventBus,
                Authority,
                PoolRegistry,
                SpatialService,
                AcousticGraphCache,
                AcousticOcclusionBatcher);

            InjuryModule = new LocationalInjuryModule(
                ConfigProvider,
                EventBus,
                Authority,
                PoolRegistry,
                SpatialService);

            LocomotionModule = new LocomotionAndTraversalModule(
                ConfigProvider,
                EventBus,
                Authority);

            _concreteAISocialModule = new AISocialNetworkModule(
                ConfigProvider,
                EventBus,
                Authority,
                SpatialService,
                PoolRegistry,
                LodScheduler,
                HandleNeutralizationAcousticEmission);

            SituationalUIModule = new SituationalAwarenessUIModule(
                ConfigProvider,
                EventBus,
                Authority,
                SpatialService,
                PoolRegistry,
                LookupTaggedTargetTelemetry,
                customTagLosValidator);

            MissionLoop = new MissionLoopStateMachine(EventBus, Authority);

            EventBus.Subscribe<BalanceConfigReloadedEvent>(HandleBalanceConfigReloaded);
        }

        /// <summary>
        /// Spawns a fully wired GDO v1.0 AI agent enrolled in Time-Sliced LOD, Spatial Minimap (untagged by default),
        /// Acoustic Listener propagation, and optionally Scheduled HQ Check-ins.
        /// </summary>
        public AIAgentController SpawnAIUnit(
            Vector3 position,
            Vector3 forward,
            RoomId roomId = default,
            IAIVisionLosBackend visionLosBackend = null,
            Func<Vector3[], int> playerPositionsProvider = null,
            bool enrollInScheduledHQCheckIns = false,
            double firstCheckInDueTime = -1.0)
        {
            AIAgentController agent = _concreteAISocialModule.SpawnAndRegisterAgent(
                position,
                forward,
                roomId,
                visionLosBackend,
                playerPositionsProvider,
                enrollInScheduledHQCheckIns,
                firstCheckInDueTime);

            _concreteAcousticModule.RegisterListener(new AgentAcousticListenerAdapter(agent));
            _registeredAcousticAgents.Add(agent);
            return agent;
        }

        /// <summary>
        /// Advances authoritative simulation time, hot-reload config checks, Locational Injury / First Aid,
        /// AI Social Network (conversations &amp; HQ check-ins), time-sliced AI LOD scheduling, and budgeted acoustic occlusion queries.
        /// </summary>
        public void TickFrame(
            float deltaTime,
            Func<SimEntityId, Vector3> playerPositionLookup = null,
            Action<AcousticOcclusionResult> onAcousticOcclusionProcessed = null)
        {
            if (_disposed)
            {
                return;
            }

            Authority.AdvanceSimulationTick(deltaTime);
            ConfigProvider.PollForHotReload(deltaTime);

            InjuryModule.TickBleedingAndFirstAid(deltaTime, playerPositionLookup);
            _concreteAISocialModule.TickSocialNetwork(deltaTime, Authority.AuthoritativeTime);

            // Keep acoustic listener spatial coordinates synchronized with AI movement
            for (int i = 0; i < _registeredAcousticAgents.Count; i++)
            {
                IAIAgent agent = _registeredAcousticAgents[i];
                _concreteAcousticModule.SyncListenerPosition(agent.AgentId, agent.WorldPosition, agent.CurrentRoomId);
            }

            int playerCount = playerPositionLookup != null
                ? Authority.CopyActivePlayerPositions(_activePlayerPositionBuffer, playerPositionLookup)
                : 0;

            LodScheduler.Tick(deltaTime, _activePlayerPositionBuffer, playerCount);

            if (onAcousticOcclusionProcessed != null)
            {
                AcousticOcclusionBatcher.ProcessBatch(onAcousticOcclusionProcessed);
            }
            else
            {
                AcousticModule.ProcessPendingOcclusionQueries();
            }
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            EventBus.Unsubscribe<BalanceConfigReloadedEvent>(HandleBalanceConfigReloaded);

            if (AcousticGraphCache is IDisposable disposableGraph)
            {
                disposableGraph.Dispose();
            }

            if (ConfigProvider is IDisposable disposableConfig)
            {
                disposableConfig.Dispose();
            }

            _registeredAcousticAgents.Clear();
            LodScheduler.Clear();
            SpatialService.ClearAll();
            PoolRegistry.ClearAll();
            EventBus.ClearAll();
        }

        private void HandleNeutralizationAcousticEmission(
            SimEntityId agentId,
            RoomId roomId,
            Vector3 worldPosition,
            AcousticImpulseCategory category,
            float baseRadius)
        {
            _concreteAcousticModule.EmitAcousticImpulse(new AcousticEmissionRequest(
                agentId,
                roomId,
                worldPosition,
                category,
                AcousticEnvironmentType.OpenSpace,
                SurfaceAcousticType.Default,
                baseRadius,
                1f));
        }

        private TaggedTargetTelemetry LookupTaggedTargetTelemetry(SimEntityId targetEntityId)
        {
            if (!_concreteAISocialModule.TryGetAgent(targetEntityId, out IAIAgent agent))
            {
                return default;
            }

            return new TaggedTargetTelemetry(
                exists: true,
                isActiveThreat: agent.VitalState == AgentVitalState.Active,
                worldPosition: agent.WorldPosition,
                forwardDirection: agent.ForwardDirection,
                visionRangeMeters: agent.VisionRangeMeters,
                visionHalfAngleDegrees: agent.VisionHalfAngleDegrees,
                alertTier: agent.CurrentAlertTier);
        }

        private void HandleBalanceConfigReloaded(in BalanceConfigReloadedEvent evt)
        {
            GameBalanceConfig updated = ConfigProvider.Current;
            if (updated != null)
            {
                LodScheduler.ApplySettings(updated.BuildLodScheduleSettings());
            }
        }
    }
}
