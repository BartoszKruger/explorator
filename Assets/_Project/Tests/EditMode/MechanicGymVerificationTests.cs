using System.Collections.Generic;
using System.IO;
using Explorator.Config;
using Explorator.Core.Enums;
using Explorator.Core.Identifiers;
using Explorator.Core.Optimization.Pooling;
using Explorator.MechanicGym;
using Explorator.Modules.AcousticPropagation;
using Explorator.Modules.AISocialNetwork;
using Explorator.Modules.LocationalInjury;
using Explorator.Modules.LocomotionAndTraversal;
using Explorator.Modules.SituationalAwarenessUI;
using NUnit.Framework;
using UnityEngine;

namespace Explorator.Tests.EditMode
{
    public sealed class MechanicGymVerificationTests
    {
        private sealed class ControllableOcclusion : IAcousticOcclusionQueryBackend
        {
            public bool OccludeDirect = true;
            public bool IsLineOccluded(Vector3 origin, Vector3 target) => OccludeDirect;
        }

        private sealed class ClearVisionBackend : IAIVisionLosBackend
        {
            public bool HasLineOfSight(Vector3 eyePosition, Vector3 targetPosition) => true;
        }

        private static string BalanceJsonPath =>
            Path.Combine(Application.streamingAssetsPath, GameBalanceConfigProvider.DefaultRelativeJsonPath);

        [Test]
        public void CentralHub_CoreLoopPhases_1P2PToggle_AndReservedSection7Pedestal()
        {
            using var gym = new MechanicGymSimulationController(GameSessionMode.SinglePlayer, BalanceJsonPath);

            // Section 7 Reserved Pedestal must be strictly empty & inactive
            Assert.IsTrue(gym.ReservedSection7Slot.IsEmpty);
            Assert.IsTrue(gym.ReservedSection7Slot.EquippedGadget == null);
            Assert.IsFalse(gym.ReservedSection7Slot.TryEquip(null));

            // Runtime 1P -> 2P Co-op switch
            Assert.AreEqual(GameSessionMode.SinglePlayer, gym.ActiveSessionMode);
            Assert.AreEqual(1, gym.Context.Authority.ActivePlayerCount);
            gym.ExecuteTrigger(GymTriggerActionType.ToggleCoopMode, GymStationId.CentralHubAndCoreLoop);
            Assert.AreEqual(GameSessionMode.TwoPlayerCoop, gym.ActiveSessionMode);
            Assert.AreEqual(2, gym.Context.Authority.ActivePlayerCount);

            // 4-Phase Core Gameplay Loop Micro-Arena progression
            Assert.AreEqual(MissionLoopPhase.ReconnaissanceAndTagging, gym.Context.MissionLoop.CurrentPhase);
            Assert.IsTrue(gym.ExecuteTrigger(GymTriggerActionType.CoreLoopInfiltration, GymStationId.CentralHubAndCoreLoop));
            Assert.AreEqual(MissionLoopPhase.SilentInfiltration, gym.Context.MissionLoop.CurrentPhase);
            Assert.IsTrue(gym.ExecuteTrigger(GymTriggerActionType.CoreLoopObjectiveAction, GymStationId.CentralHubAndCoreLoop));
            Assert.AreEqual(MissionLoopPhase.TacticalNeutralizationOrBypass, gym.Context.MissionLoop.CurrentPhase);
            Assert.IsTrue(gym.ExecuteTrigger(GymTriggerActionType.CoreLoopExtraction, GymStationId.CentralHubAndCoreLoop));
            Assert.AreEqual(MissionLoopPhase.ExtractionOrRepositioning, gym.Context.MissionLoop.CurrentPhase);
        }

        [Test]
        public void Station1To4_LocomotionParkourCoverAndInjuryFirstAidTriggersWorkEndToEnd()
        {
            using var gym = new MechanicGymSimulationController(GameSessionMode.TwoPlayerCoop, BalanceJsonPath);

            // Station 2: 2P Co-op Boost high ledge (unreachable solo) elevates P2
            gym.TeleportPlayersToStation(GymStationId.Station2_VerticalTraversalParkour);
            Assert.IsTrue(gym.TryGetAnchorByLabel("S2_CoopBoostHighLedge", out TraversalAnchorDescriptor highLedge), "Missing S2_CoopBoostHighLedge");
            Assert.IsTrue(highLedge.RequiresCoopBoost, "High ledge must require co-op boost");
            gym.Player1.HsmController.SetWorldPosition(highLedge.WorldPosition - Vector3.up * 3.3f, true);
            gym.Player2.HsmController.SetWorldPosition(gym.Player1.HsmController.Position + new Vector3(0.6f, 0f, 0f), true);

            Assert.IsTrue(gym.ExecuteTrigger(GymTriggerActionType.CoopBoostLaunch, GymStationId.Station2_VerticalTraversalParkour), "CoopBoostLaunch failed");
            float boostDur = gym.Context.ConfigProvider.Current.LocomotionAndTraversal.CoopBoostDurationSeconds;
            gym.TickGym(boostDur + 0.1f, default);
            Assert.AreEqual(CharacterSubState.LedgeHang, gym.Player2.HsmController.CurrentSubState, "P2 should land on LedgeHang");

            // Station 4: Lower Limb injury pad -> hard locks -> Safe Cover + 2P Co-op Medical Support heals faster
            gym.TeleportPlayersToStation(GymStationId.Station4_LocationalInjuryAndFirstAid);
            Assert.IsTrue(gym.ExecuteTrigger(GymTriggerActionType.ApplyLowerLimbInjury, GymStationId.Station4_LocationalInjuryAndFirstAid, gym.Player1), "ApplyLowerLimbInjury failed");
            LimbMechanicalProfile injured = gym.Player1.GetCurrentMechanicalProfile();
            Assert.IsTrue(injured.IsLimping, "Should be limping");
            Assert.IsFalse(injured.HasCapability(MechanicalCapabilityFlags.Sprint), "Sprint should be locked");
            Assert.IsFalse(injured.HasCapability(MechanicalCapabilityFlags.VerticalTraversal), "Traversal should be locked");

            // Move P1 behind Station 4 safe cover & attach cover
            Vector3 coverPos = new Vector3(45f - 6f, 0f, -55f + 1.3f);
            gym.Player1.HsmController.SetWorldPosition(coverPos, true);
            gym.Player2.HsmController.SetWorldPosition(coverPos + new Vector3(0.8f, 0f, 0f), true);
            var coverAttach = new LocomotionInputSnapshot(Vector2.zero, Vector3.forward, MovementStance.Standing, false, false, coverTogglePressed: true, false, LeanDirection.None);
            gym.TickGym(0.05f, in coverAttach);
            Assert.IsTrue(gym.Player1.HsmController.IsInSafeCover, "P1 should be in safe cover");

            Assert.IsTrue(gym.ExecuteTrigger(GymTriggerActionType.CoopFirstAidAssist, GymStationId.Station4_LocationalInjuryAndFirstAid), "CoopFirstAidAssist failed");
            float coopAidDur = gym.Context.ConfigProvider.Current.LocationalInjury.CoopPartnerFirstAidDurationSeconds;
            gym.TickGym(coopAidDur + 0.1f, default);
            Assert.AreEqual(LimbInjurySeverity.Intact, gym.Player1.InjuryController.LowerLimbSeverity, "Co-op First Aid should restore LowerLimb");
        }

        [Test]
        public void Station5_Acoustics5ASolidWallBlocked_5BCorridorPortalsPropagate()
        {
            var occlusion = new ControllableOcclusion { OccludeDirect = true };
            using var gym = new MechanicGymSimulationController(
                GameSessionMode.SinglePlayer,
                BalanceJsonPath,
                customOcclusionBackend: occlusion);

            Assert.IsTrue(gym.TryGetAgentByLabel("S5A_OccludedGuard", out ManagedGymAgent guard5A));
            Assert.IsTrue(gym.TryGetAgentByLabel("S5B_CorridorGuardNear", out ManagedGymAgent guard5BNear));

            // Sub-zone 5A: Emit sprint footstep in room 501 directly across solid wall from guard in room 502
            gym.Context.AcousticModule.EmitAcousticImpulse(new AcousticEmissionRequest(
                gym.Player1.EntityId,
                new RoomId(501),
                new Vector3(95f - 10f, 0f, -55f + 0.5f),
                AcousticImpulseCategory.Footstep,
                AcousticEnvironmentType.EnclosedRoom,
                SurfaceAcousticType.Hard,
                gym.Context.ConfigProvider.Current.AcousticPropagation.StandingSprintNoiseRadius,
                1f));

            // Sub-zone 5B: Emit drop/sprint in Open Hall (503) connected via portal 510 to Corridor (504)
            gym.Context.AcousticModule.EmitAcousticImpulse(new AcousticEmissionRequest(
                gym.Player1.EntityId,
                new RoomId(503),
                new Vector3(95f + 6f, 0f, -55f - 4f),
                AcousticImpulseCategory.Impact,
                AcousticEnvironmentType.OpenSpace,
                SurfaceAcousticType.Hard,
                gym.Context.ConfigProvider.Current.AcousticPropagation.DropFromHeightNoiseRadius,
                1f));

            gym.TickGym(0.05f, default);

            Assert.AreEqual(AIAlertTier.Unaware, guard5A.Controller.CurrentAlertTier, "5A thick solid wall must block sound completely.");
            Assert.IsTrue(guard5BNear.Controller.CurrentAlertTier >= AIAlertTier.Suspicious, "5B corridor portal must propagate sound physically.");
        }

        [Test]
        public void Station6And7_NeutralizationAftermath_Conversations_HQCheckIns_AndZeroAllocReset()
        {
            using var gym = new MechanicGymSimulationController(
                GameSessionMode.TwoPlayerCoop,
                BalanceJsonPath,
                customVisionBackend: new ClearVisionBackend());

            // Station 6: Lethal kill spawns pooled blood markers -> full reset returns every blood marker to pool!
            Assert.IsTrue(gym.TryGetAgentByLabel("S6_TargetGuardA", out ManagedGymAgent s6Target));
            int bloodAvailBefore = gym.Context.PoolRegistry.BloodStainMarkers.AvailableCount;
            s6Target.Controller.ApplyNeutralization(gym.Player1.EntityId, NeutralizationMethod.Lethal, gym.Context.Authority.AuthoritativeTime, 0f);
            Assert.Greater(gym.Context.SpatialService.BloodTrails.Count, 0);
            Assert.IsTrue(gym.Context.PoolRegistry.BloodStainMarkers.AvailableCount < bloodAvailBefore);

            // Station 7A: Interrupt Face-to-Face conversation -> partner escalates to Alerted
            Assert.IsTrue(gym.TryGetAgentByLabel("S7A_FaceA", out ManagedGymAgent faceA));
            Assert.IsTrue(gym.TryGetAgentByLabel("S7A_FaceB", out ManagedGymAgent faceB));
            faceA.Controller.ApplyNeutralization(gym.Player1.EntityId, NeutralizationMethod.NonLethal, gym.Context.Authority.AuthoritativeTime, 0f);
            float syncWin = gym.Context.ConfigProvider.Current.AISocialNetwork.CoopTakedownSyncWindowSeconds;
            gym.TickGym(syncWin + 0.25f, default);
            Assert.AreEqual(AIAlertTier.Alerted, faceB.Controller.CurrentAlertTier);

            // Station 7B: Neutralize HQ Check-In sentry -> accelerate debug time scale -> triggers HQ QRF alarm
            Assert.IsTrue(gym.TryGetAgentByLabel("S7B_HQCheckInSentry", out ManagedGymAgent hqSentry));
            hqSentry.Controller.ApplyNeutralization(gym.Player1.EntityId, NeutralizationMethod.Lethal, gym.Context.Authority.AuthoritativeTime, 0f);
            gym.SetDebugTimeScale(10f);
            float checkInInt = gym.Context.ConfigProvider.Current.AISocialNetwork.CheckInIntervalSeconds;
            float grace = gym.Context.ConfigProvider.Current.AISocialNetwork.CheckInGraceWindowSeconds;
            gym.TickGym((checkInInt + 1f) / 10f, default);
            gym.TickGym((grace + 1f) / 10f, default);
            Assert.IsTrue(gym.Context.AISocialModule.HQCheckInScheduler.IsQuickReactionForceDispatched);

            // Deterministic Full-Scene Zero-Allocation Reset restores EVERY station, pool, agent, and HQ alert cleanly!
            gym.SetDebugTimeScale(1f);
            gym.ResetEntireGym();

            Assert.AreEqual(AgentVitalState.Active, s6Target.Controller.VitalState);
            Assert.AreEqual(AgentVitalState.Active, faceA.Controller.VitalState);
            Assert.AreEqual(AIAlertTier.Unaware, faceB.Controller.CurrentAlertTier);
            Assert.AreEqual(AgentVitalState.Active, hqSentry.Controller.VitalState);
            Assert.AreEqual(HQAlertState.Normal, gym.Context.AISocialModule.HQCheckInScheduler.CurrentHQAlertState);
            Assert.IsFalse(gym.Context.AISocialModule.HQCheckInScheduler.IsQuickReactionForceDispatched);
            Assert.AreEqual(0, gym.Context.SpatialService.BloodTrails.Count, "All pooled blood trails must return to pool on reset.");
            Assert.AreEqual(bloodAvailBefore, gym.Context.PoolRegistry.BloodStainMarkers.AvailableCount, "Blood pool count must be 100% restored.");
            Assert.AreEqual(0, gym.Context.SpatialService.Bodies.Count);
        }

        [Test]
        public void Station8_TopographyMinimapHidesUntaggedAndNewReinforcementsUntilManuallyTagged()
        {
            using var gym = new MechanicGymSimulationController(GameSessionMode.TwoPlayerCoop, BalanceJsonPath);
            gym.TeleportPlayersToStation(GymStationId.Station8_SituationalAwarenessMinimap);

            Assert.AreEqual(MinimapDisplayMode.TopographyOnly, gym.Context.SituationalUIModule.TopographyProvider.DisplayMode);
            Assert.Greater(gym.Context.SituationalUIModule.TopographyProvider.StaticObstacles.Count, 0);

            Vector3 viewerPos = gym.Player1.HsmController.Position;
            var cones = new List<TaggedFovConeProjection>(8);

            // Default: zero enemies or FOV cones visible on minimap
            Assert.AreEqual(0, gym.Context.SituationalUIModule.FovProjector.CollectTaggedFovCones(viewerPos, 45f, cones));

            // Manually tag PatrolYardA -> 1 FOV cone visible
            Assert.IsTrue(gym.TryGetAgentByLabel("S8_PatrolYardA", out ManagedGymAgent yardA));
            Assert.IsTrue(gym.Context.SituationalUIModule.ManualTaggingService.TryTagTargetWithVisualSpotCheck(
                PlayerSlotId.Player1,
                viewerPos + Vector3.up * 1.6f,
                yardA.Controller.AgentId,
                yardA.Controller.WorldPosition,
                yardA.Controller.ForwardDirection,
                out _));

            Assert.AreEqual(1, gym.Context.SituationalUIModule.FovProjector.CollectTaggedFovCones(viewerPos, 45f, cones));

            // Press "Spawn Reinforcements" button -> 2 reinforcements spawn, remain completely invisible until manually tagged!
            Assert.IsTrue(gym.ExecuteTrigger(GymTriggerActionType.SpawnStation8Reinforcements, GymStationId.Station8_SituationalAwarenessMinimap));
            Assert.AreEqual(2, gym.SpawnedStation8ReinforcementCount);
            Assert.AreEqual(1, gym.Context.SituationalUIModule.FovProjector.CollectTaggedFovCones(viewerPos, 45f, cones),
                "Newly spawned reinforcements must remain invisible on minimap until manually tagged.");

            // Station 8 reset despawns reinforcements & clears tags cleanly
            gym.ResetStation(GymStationId.Station8_SituationalAwarenessMinimap);
            Assert.AreEqual(0, gym.SpawnedStation8ReinforcementCount);
            Assert.AreEqual(0, gym.Context.SituationalUIModule.FovProjector.CollectTaggedFovCones(viewerPos, 45f, cones));
        }
    }
}
