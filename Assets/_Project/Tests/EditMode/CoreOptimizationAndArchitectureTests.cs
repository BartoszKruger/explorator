using System.Collections.Generic;
using System.IO;
using Explorator.Bootstrap;
using Explorator.Config;
using Explorator.Core.Authority;
using Explorator.Core.Enums;
using Explorator.Core.Events;
using Explorator.Core.Identifiers;
using Explorator.Core.MissionLoop;
using Explorator.Core.Optimization.Blackboard;
using Explorator.Core.Optimization.Pooling;
using Explorator.Core.Optimization.Scheduling;
using Explorator.Core.Optimization.Spatial;
using Explorator.Modules.AcousticPropagation;
using NUnit.Framework;
using UnityEngine;

namespace Explorator.Tests.EditMode
{
    public sealed class CoreOptimizationAndArchitectureTests
    {
        private sealed class TestSpatialItem : ISpatialEntry
        {
            public SimEntityId SpatialId { get; }
            public Vector3 SpatialPosition { get; set; }

            public TestSpatialItem(ulong id, Vector3 pos)
            {
                SpatialId = new SimEntityId(id);
                SpatialPosition = pos;
            }
        }

        private sealed class FakeTimeSlicedAgent : ITimeSlicedUpdatable
        {
            public SimEntityId AgentId { get; }
            public Vector3 WorldPosition { get; set; }
            public AIAlertTier CurrentAlertTier { get; set; }
            public bool IsActiveForScheduling { get; set; } = true;

            public int TickCount { get; private set; }
            public float LastDelta { get; private set; }
            public UpdateLodTier LastTier { get; private set; }

            public FakeTimeSlicedAgent(ulong id, Vector3 pos, AIAlertTier alertTier = AIAlertTier.Unaware)
            {
                AgentId = new SimEntityId(id);
                WorldPosition = pos;
                CurrentAlertTier = alertTier;
            }

            public void OnTimeSlicedTick(float accumulatedDeltaTime, UpdateLodTier assignedTier)
            {
                TickCount++;
                LastDelta = accumulatedDeltaTime;
                LastTier = assignedTier;
            }
        }

        private sealed class FakeOcclusionBackend : IAcousticOcclusionQueryBackend
        {
            public bool ReturnOccluded;
            public int QueryCount;

            public bool IsLineOccluded(Vector3 origin, Vector3 target)
            {
                QueryCount++;
                return ReturnOccluded;
            }
        }

        [Test]
        public void TypedEventBus_DispatchesEvents_AndHandlesReentrantUnsubscribe()
        {
            var bus = new TypedEventBus();
            int firstCalls = 0;
            int secondCalls = 0;

            GameEventHandler<MissionPhaseChangedEvent> firstHandler = null;
            firstHandler = (in MissionPhaseChangedEvent evt) =>
            {
                firstCalls++;
                bus.Unsubscribe(firstHandler);
            };

            GameEventHandler<MissionPhaseChangedEvent> secondHandler = (in MissionPhaseChangedEvent evt) =>
            {
                secondCalls++;
            };

            bus.Subscribe(firstHandler);
            bus.Subscribe(secondHandler);

            bus.Publish(new MissionPhaseChangedEvent(
                MissionLoopPhase.ReconnaissanceAndTagging,
                MissionLoopPhase.SilentInfiltration,
                1.0));
            bus.Publish(new MissionPhaseChangedEvent(
                MissionLoopPhase.SilentInfiltration,
                MissionLoopPhase.TacticalNeutralizationOrBypass,
                2.0));

            Assert.AreEqual(1, firstCalls);
            Assert.AreEqual(2, secondCalls);
        }

        [Test]
        public void SpatialHashGrid_InsertMoveQueryRemove_ReturnsExactNeighbors()
        {
            var grid = new SpatialHashGrid<TestSpatialItem>(cellSize: 4f);
            var itemA = new TestSpatialItem(1, new Vector3(1f, 0f, 1f));
            var itemB = new TestSpatialItem(2, new Vector3(20f, 0f, 20f));

            Assert.IsTrue(grid.Insert(itemA));
            Assert.IsTrue(grid.Insert(itemB));
            Assert.AreEqual(2, grid.Count);

            var results = new List<TestSpatialItem>(8);
            int found = grid.QueryRadius(new Vector3(0f, 0f, 0f), 5f, results);
            Assert.AreEqual(1, found);
            Assert.AreSame(itemA, results[0]);

            // Move itemB across cells into query radius
            itemB.SpatialPosition = new Vector3(2f, 0f, 2f);
            Assert.IsTrue(grid.UpdatePosition(itemB));

            found = grid.QueryRadius(new Vector3(0f, 0f, 0f), 5f, results);
            Assert.AreEqual(2, found);

            Assert.IsTrue(grid.Remove(itemA.SpatialId));
            Assert.AreEqual(1, grid.Count);
        }

        [Test]
        public void ObjectPool_PrewarmsRentsAndReturnsWithoutExceedingCap()
        {
            var pool = new ObjectPool<PooledAcousticImpulse>(
                () => new PooledAcousticImpulse(),
                initialCapacity: 4,
                maxCapacity: 6);

            Assert.AreEqual(4, pool.AvailableCount);
            Assert.AreEqual(0, pool.ActiveCount);

            PooledAcousticImpulse rented = pool.Rent();
            rented.EffectiveRadius = 12f;
            Assert.AreEqual(1, pool.ActiveCount);
            Assert.AreEqual(3, pool.AvailableCount);

            pool.Return(rented);
            Assert.AreEqual(0, pool.ActiveCount);
            Assert.AreEqual(4, pool.AvailableCount);
            Assert.AreEqual(0f, rented.EffectiveRadius);
        }

        [Test]
        public void DistanceLodScheduler_AppliesDistanceAndAlertOverridesWithinFrameBudget()
        {
            var settings = new LodScheduleSettings(
                highTierMaxDistance: 10f,
                mediumTierMaxDistance: 30f,
                lowTierMaxDistance: 60f,
                highTierIntervalSeconds: 0.05f,
                mediumTierIntervalSeconds: 0.2f,
                lowTierIntervalSeconds: 0.5f,
                dormantTierIntervalSeconds: 1.0f,
                maxAgentsUpdatedPerFrame: 2);

            var scheduler = new DistanceLodScheduler(in settings);
            var nearAgent = new FakeTimeSlicedAgent(1, new Vector3(5f, 0f, 0f), AIAlertTier.Unaware);
            var farAlertedAgent = new FakeTimeSlicedAgent(2, new Vector3(120f, 0f, 0f), AIAlertTier.Alerted);
            var farUnawareAgent = new FakeTimeSlicedAgent(3, new Vector3(120f, 0f, 0f), AIAlertTier.Unaware);

            scheduler.Register(nearAgent);
            scheduler.Register(farAlertedAgent);
            scheduler.Register(farUnawareAgent);

            var players = new[] { Vector3.zero, new Vector3(2f, 0f, 0f) };
            scheduler.Tick(0.1f, players, 2);

            Assert.AreEqual(1, nearAgent.TickCount);
            Assert.AreEqual(UpdateLodTier.High, nearAgent.LastTier);
            Assert.AreEqual(1, farAlertedAgent.TickCount);
            Assert.AreEqual(UpdateLodTier.High, farAlertedAgent.LastTier);
            Assert.AreEqual(0, farUnawareAgent.TickCount);
        }

        [Test]
        public void EventDrivenBlackboard_PublishesOnlyOnActualValueMutation()
        {
            var bus = new TypedEventBus();
            int changeCount = 0;
            bus.Subscribe((in BlackboardFactChangedEvent evt) => changeCount++);

            var bb = new EventDrivenBlackboard(new SimEntityId(42), bus);
            var key = new BlackboardKey("LastKnownThreatPos");

            bb.SetVector3(key, new Vector3(1f, 2f, 3f), 1.0);
            bb.SetVector3(key, new Vector3(1f, 2f, 3f), 2.0);
            bb.SetVector3(key, new Vector3(4f, 5f, 6f), 3.0);

            Assert.AreEqual(2, changeCount);
            Assert.IsTrue(bb.TryGetVector3(key, out Vector3 stored));
            Assert.AreEqual(new Vector3(4f, 5f, 6f), stored);
        }

        [Test]
        public void AcousticGraphCache_ComputesPortalTransmittanceAndInvalidatesOnChange()
        {
            string jsonPath = Path.Combine(Application.streamingAssetsPath, GameBalanceConfigProvider.DefaultRelativeJsonPath);
            var bus = new TypedEventBus();
            var authority = new UnifiedNetworkAuthority();
            using var config = new GameBalanceConfigProvider(bus, authority, jsonPath);
            using var graph = new AcousticGraphCache(config, bus);

            var r1 = new RoomId(1);
            var r2 = new RoomId(2);
            var r3 = new RoomId(3);
            graph.RegisterRoom(new AcousticRoomDescriptor(r1, AcousticEnvironmentType.EnclosedRoom, Vector3.zero));
            graph.RegisterRoom(new AcousticRoomDescriptor(r2, AcousticEnvironmentType.Corridor, new Vector3(10f, 0f, 0f)));
            graph.RegisterRoom(new AcousticRoomDescriptor(r3, AcousticEnvironmentType.EnclosedRoom, new Vector3(20f, 0f, 0f)));

            var p1 = new PortalId(10);
            var p2 = new PortalId(11);
            graph.RegisterPortal(new AcousticPortalDescriptor { PortalId = p1, RoomA = r1, RoomB = r2, WorldPosition = new Vector3(5f, 0f, 0f), Transmittance = 0.8f });
            graph.RegisterPortal(new AcousticPortalDescriptor { PortalId = p2, RoomA = r2, RoomB = r3, WorldPosition = new Vector3(15f, 0f, 0f), Transmittance = 0.5f });

            CachedAcousticPath path = graph.GetOrComputePath(r1, r3);
            Assert.IsTrue(path.IsReachable);
            Assert.AreEqual(2, path.HopCount);
            Assert.AreEqual(0.4f, path.CumulativeTransmittance, 0.001f);
            Assert.AreEqual(1, graph.CachedPathCount);

            graph.UpdatePortalTransmittance(p2, 0.9f);
            Assert.AreEqual(0, graph.CachedPathCount);

            CachedAcousticPath recomputed = graph.GetOrComputePath(r1, r3);
            Assert.AreEqual(0.72f, recomputed.CumulativeTransmittance, 0.001f);
        }

        [Test]
        public void BatchedAcousticOcclusionService_EnforcesThrottlingAndFrameBudget()
        {
            string jsonPath = Path.Combine(Application.streamingAssetsPath, GameBalanceConfigProvider.DefaultRelativeJsonPath);
            var bus = new TypedEventBus();
            var authority = new UnifiedNetworkAuthority();
            using var config = new GameBalanceConfigProvider(bus, authority, jsonPath);

            var backend = new FakeOcclusionBackend { ReturnOccluded = true };
            var batcher = new BatchedAcousticOcclusionService(config, backend);
            var emitter = new SimEntityId(100);

            Assert.IsFalse(batcher.ShouldThrottleFootstep(emitter, 1.0));
            batcher.RecordFootstepEmission(emitter, 1.0);
            Assert.IsTrue(batcher.ShouldThrottleFootstep(emitter, 1.05));
            Assert.IsFalse(batcher.ShouldThrottleFootstep(emitter, 2.0));

            for (int i = 0; i < 20; i++)
            {
                batcher.EnqueueOcclusionQuery(new AcousticOcclusionQuery(
                    emitter,
                    new SimEntityId((ulong)(200 + i)),
                    Vector3.zero,
                    Vector3.forward * 5f,
                    1.0f,
                    AcousticImpulseCategory.Footstep,
                    2.0));
            }

            int delivered = 0;
            int processed = batcher.ProcessBatch(_ => delivered++);

            Assert.AreEqual(config.Current.AcousticPropagation.MaxOcclusionQueriesPerFrame, processed);
            Assert.AreEqual(processed, backend.QueryCount);
            Assert.AreEqual(processed, delivered);
            Assert.AreEqual(20 - processed, batcher.PendingQueryCount);
        }

        [Test]
        public void MissionLoopStateMachine_AndUnifiedAuthority_EnforceGdoV1Constraints()
        {
            var spAuthority = new UnifiedNetworkAuthority(GameSessionMode.SinglePlayer, AuthorityRole.LocalSinglePlayer);
            Assert.IsTrue(spAuthority.TryRegisterPlayer(PlayerSlotId.Player1, spAuthority.AllocateAuthoritativeEntityId(), true));
            Assert.IsFalse(spAuthority.TryRegisterPlayer(PlayerSlotId.Player2, spAuthority.AllocateAuthoritativeEntityId(), false));

            var coopAuthority = new UnifiedNetworkAuthority(GameSessionMode.TwoPlayerCoop, AuthorityRole.AuthoritativeHost);
            Assert.IsTrue(coopAuthority.TryRegisterPlayer(PlayerSlotId.Player1, coopAuthority.AllocateAuthoritativeEntityId(), true));
            Assert.IsTrue(coopAuthority.TryRegisterPlayer(PlayerSlotId.Player2, coopAuthority.AllocateAuthoritativeEntityId(), false));
            Assert.AreEqual(2, coopAuthority.ActivePlayerCount);

            var bus = new TypedEventBus();
            var phases = new List<MissionLoopPhase>();
            bus.Subscribe((in MissionPhaseChangedEvent evt) => phases.Add(evt.CurrentPhase));

            var loop = new MissionLoopStateMachine(bus, coopAuthority);
            Assert.AreEqual(MissionLoopPhase.ReconnaissanceAndTagging, loop.CurrentPhase);
            Assert.IsFalse(loop.TryTransitionTo(MissionLoopPhase.TacticalNeutralizationOrBypass));
            Assert.IsTrue(loop.TryTransitionTo(MissionLoopPhase.SilentInfiltration));
            Assert.IsTrue(loop.TryTransitionTo(MissionLoopPhase.TacticalNeutralizationOrBypass));
            Assert.IsTrue(loop.TryTransitionTo(MissionLoopPhase.ExtractionOrRepositioning));
            Assert.AreEqual(3, phases.Count);
        }

        [Test]
        public void GameArchitectureContext_LoadsExternalJsonConfig_AndHotReloads()
        {
            string jsonPath = Path.Combine(Application.streamingAssetsPath, GameBalanceConfigProvider.DefaultRelativeJsonPath);
            Assert.IsTrue(File.Exists(jsonPath), "Expected externalized game_balance_config.json to exist.");

            using var context = new GameArchitectureContext(
                GameSessionMode.TwoPlayerCoop,
                AuthorityRole.AuthoritativeHost,
                balanceConfigJsonPath: jsonPath,
                customOcclusionBackend: new FakeOcclusionBackend());

            Assert.IsTrue(context.ConfigProvider.Current.SituationalAwarenessUI.TopographyOnlyByDefault);
            Assert.IsTrue(context.ConfigProvider.Current.SituationalAwarenessUI.ShowFovConeOnlyForTaggedTargets);
            Assert.Greater(context.PoolRegistry.AcousticImpulses.AvailableCount, 0);

            int reloadEvents = 0;
            context.EventBus.Subscribe((in BalanceConfigReloadedEvent evt) => reloadEvents++);
            Assert.IsTrue(context.ConfigProvider.TryReloadFromJson());
            Assert.AreEqual(1, reloadEvents);
        }
    }
}
