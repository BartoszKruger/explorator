using System.Collections.Generic;
using System.IO;
using Explorator.Bootstrap;
using Explorator.Config;
using Explorator.Core.Authority;
using Explorator.Core.Enums;
using Explorator.Core.Events;
using Explorator.Core.Identifiers;
using Explorator.Core.Optimization.Pooling;
using Explorator.Modules.AcousticPropagation;
using Explorator.Modules.AISocialNetwork;
using Explorator.Modules.SituationalAwarenessUI;
using NUnit.Framework;
using UnityEngine;

namespace Explorator.Tests.EditMode
{
    public sealed class AISocialAcousticsMinimapTests
    {
        private sealed class ControllableOcclusionBackend : IAcousticOcclusionQueryBackend
        {
            public bool OccludeAll;
            public bool IsLineOccluded(Vector3 origin, Vector3 target) => OccludeAll;
        }

        private sealed class CountingVisionLosBackend : IAIVisionLosBackend
        {
            public bool ClearLos = true;
            public int RaycastCount;
            public bool HasLineOfSight(Vector3 eyePosition, Vector3 targetPosition)
            {
                RaycastCount++;
                return ClearLos;
            }
        }

        private sealed class ControllableTagLosValidator : ITagLineOfSightValidator
        {
            public bool AllowSpot = true;
            public bool CanVisuallySpotTarget(Vector3 viewerEyePosition, Vector3 targetPosition) => AllowSpot;
        }

        private static string BalanceJsonPath =>
            Path.Combine(Application.streamingAssetsPath, GameBalanceConfigProvider.DefaultRelativeJsonPath);

        [Test]
        public void Acoustics_SolidWallBlocksFootsteps_WhileOpenSpaceAndConnectedCorridorPropagate()
        {
            var occlusion = new ControllableOcclusionBackend { OccludeAll = true };
            using var ctx = new GameArchitectureContext(
                GameSessionMode.SinglePlayer,
                AuthorityRole.LocalSinglePlayer,
                BalanceJsonPath,
                customOcclusionBackend: occlusion);

            var roomOrigin = new RoomId(1);
            var roomBehindSolidWall = new RoomId(2);
            var roomConnectedCorridor = new RoomId(3);

            ctx.AcousticGraphCache.RegisterRoom(new AcousticRoomDescriptor(roomOrigin, AcousticEnvironmentType.Corridor, Vector3.zero));
            ctx.AcousticGraphCache.RegisterRoom(new AcousticRoomDescriptor(roomBehindSolidWall, AcousticEnvironmentType.EnclosedRoom, new Vector3(0f, 0f, 3f)));
            ctx.AcousticGraphCache.RegisterRoom(new AcousticRoomDescriptor(roomConnectedCorridor, AcousticEnvironmentType.Corridor, new Vector3(6f, 0f, 0f)));

            // Only the corridor has an open portal; roomBehindSolidWall is sealed by solid thick walls
            ctx.AcousticGraphCache.RegisterPortal(new AcousticPortalDescriptor
            {
                PortalId = new PortalId(1),
                RoomA = roomOrigin,
                RoomB = roomConnectedCorridor,
                WorldPosition = new Vector3(3f, 0f, 0f),
                Transmittance = 0.95f
            });

            AIAgentController wallGuard = ctx.SpawnAIUnit(new Vector3(0f, 0f, 3f), Vector3.forward, roomBehindSolidWall);
            AIAgentController corridorGuard = ctx.SpawnAIUnit(new Vector3(6f, 0f, 0f), Vector3.back, roomConnectedCorridor);

            SimEntityId player = ctx.Authority.AllocateAuthoritativeEntityId();
            ctx.AcousticModule.EmitAcousticImpulse(new AcousticEmissionRequest(
                player,
                roomOrigin,
                Vector3.zero,
                AcousticImpulseCategory.Footstep,
                AcousticEnvironmentType.Corridor,
                SurfaceAcousticType.Hard,
                ctx.ConfigProvider.Current.AcousticPropagation.StandingWalkNoiseRadius,
                1.0f));

            ctx.TickFrame(0.05f);

            Assert.AreEqual(AIAlertTier.Unaware, wallGuard.CurrentAlertTier, "AI must NOT hear footsteps through solid walls.");
            Assert.IsTrue(corridorGuard.CurrentAlertTier >= AIAlertTier.Suspicious, "Sound must diffract down connected corridor portals.");

            // Open-space sprinting / high drop alerts wide open courtyard guard
            occlusion.OccludeAll = false;
            var courtyardRoom = new RoomId(10);
            ctx.AcousticGraphCache.RegisterRoom(new AcousticRoomDescriptor(courtyardRoom, AcousticEnvironmentType.OpenSpace, new Vector3(100f, 0f, 0f)));
            AIAgentController courtyardGuard = ctx.SpawnAIUnit(new Vector3(112f, 0f, 0f), Vector3.forward, courtyardRoom);

            ctx.AcousticModule.EmitAcousticImpulse(new AcousticEmissionRequest(
                player,
                courtyardRoom,
                new Vector3(100f, 0f, 0f),
                AcousticImpulseCategory.Impact,
                AcousticEnvironmentType.OpenSpace,
                SurfaceAcousticType.Hard,
                ctx.ConfigProvider.Current.AcousticPropagation.DropFromHeightNoiseRadius,
                1.0f));

            ctx.TickFrame(0.05f);
            Assert.IsTrue(courtyardGuard.CurrentAlertTier >= AIAlertTier.Suspicious, "Open-space drop/sprint must alert guards across open area.");
        }

        [Test]
        public void Neutralization_NonLethalWakesAndTriggersPatrolAlarm_LethalSpawnsBloodTrailDetectedByVisionCone()
        {
            using var ctx = new GameArchitectureContext(
                GameSessionMode.SinglePlayer,
                AuthorityRole.LocalSinglePlayer,
                BalanceJsonPath);

            var losBackend = new CountingVisionLosBackend { ClearLos = true };
            SimEntityId p1 = ctx.Authority.AllocateAuthoritativeEntityId();
            ctx.Authority.TryRegisterPlayer(PlayerSlotId.Player1, p1, true);
            Vector3 activePlayerPos = Vector3.zero;

            // 1. Non-Lethal knockout: zero blood, wakes when discovered by patrol guard and triggers alarm
            AIAgentController knockedOut = ctx.SpawnAIUnit(new Vector3(0f, 0f, 5f), Vector3.forward, visionLosBackend: losBackend);
            AIAgentController patrolFacingAway = ctx.SpawnAIUnit(new Vector3(0f, 0f, 0f), Vector3.back, visionLosBackend: losBackend);

            knockedOut.ApplyNeutralization(p1, NeutralizationMethod.NonLethal, ctx.Authority.AuthoritativeTime, toolAcousticMultiplier: 0f);
            Assert.AreEqual(AgentVitalState.Unconscious, knockedOut.VitalState);
            Assert.AreEqual(0, ctx.SpatialService.BloodTrails.Count, "Non-lethal neutralization must produce zero bloodshed.");

            // Facing away -> cone math filters body BEFORE any LOS raycast!
            losBackend.RaycastCount = 0;
            ctx.TickFrame(0.1f, _ => activePlayerPos);
            Assert.AreEqual(0, losBackend.RaycastCount, "Vision cone culling must prevent LOS raycasts for targets behind AI.");
            Assert.AreEqual(AgentVitalState.Unconscious, knockedOut.VitalState);

            // Turn patrol toward unconscious body -> detects body, wakes ally, triggers Alerted alarm
            patrolFacingAway.SetPose(Vector3.zero, Vector3.forward);
            ctx.TickFrame(0.1f, _ => activePlayerPos);
            Assert.Greater(losBackend.RaycastCount, 0);
            Assert.AreEqual(AgentVitalState.Active, knockedOut.VitalState, "Patrol discovering unconscious ally must wake them up.");
            Assert.AreEqual(AIAlertTier.Alerted, knockedOut.CurrentAlertTier);
            Assert.AreEqual(AIAlertTier.Alerted, patrolFacingAway.CurrentAlertTier);

            // 2. Lethal kill: permanent removal + pooled blood trail detected by patrol vision cone
            activePlayerPos = new Vector3(40f, 0f, 0f);
            AIAgentController killed = ctx.SpawnAIUnit(new Vector3(40f, 0f, 5f), Vector3.forward, visionLosBackend: losBackend);
            AIAgentController investigator = ctx.SpawnAIUnit(new Vector3(40f, 0f, 0f), Vector3.forward, visionLosBackend: losBackend);

            killed.ApplyNeutralization(p1, NeutralizationMethod.Lethal, ctx.Authority.AuthoritativeTime, toolAcousticMultiplier: 0f);
            Assert.AreEqual(AgentVitalState.Deceased, killed.VitalState);
            Assert.Greater(ctx.SpatialService.BloodTrails.Count, 0, "Lethal neutralization must spawn persistent pooled blood trail markers.");

            // Hide deceased body so investigator discovers ONLY the blood trail first
            Assert.IsTrue(ctx.SpatialService.Bodies.TryGet(killed.AgentId, out var bodyRec));
            bodyRec.IsHidden = true;

            int evidenceEvents = 0;
            ctx.EventBus.Subscribe((in EvidenceDetectedEvent evt) =>
            {
                if (evt.EvidenceType == EvidenceType.BloodTrail) evidenceEvents++;
            });

            ctx.TickFrame(0.1f, _ => activePlayerPos);
            Assert.Greater(evidenceEvents, 0, "Patrol vision cone must detect lethal blood trail markers.");
            Assert.IsTrue(investigator.CurrentAlertTier >= AIAlertTier.Suspicious);
        }

        [Test]
        public void ConversationalContinuity_InterruptedCutoffEscalates_While2PSynchronousEliminationStaysSilent()
        {
            using var ctx = new GameArchitectureContext(
                GameSessionMode.TwoPlayerCoop,
                AuthorityRole.AuthoritativeHost,
                BalanceJsonPath);

            SimEntityId p1 = ctx.Authority.AllocateAuthoritativeEntityId();
            SimEntityId p2 = ctx.Authority.AllocateAuthoritativeEntityId();
            ctx.Authority.TryRegisterPlayer(PlayerSlotId.Player1, p1, true);
            ctx.Authority.TryRegisterPlayer(PlayerSlotId.Player2, p2, false);

            // Face-to-face interrupted conversation
            AIAgentController a1 = ctx.SpawnAIUnit(new Vector3(0f, 0f, 0f), Vector3.right);
            AIAgentController a2 = ctx.SpawnAIUnit(new Vector3(3f, 0f, 0f), Vector3.back);
            Assert.IsTrue(ctx.AISocialModule.ConversationCoordinator.TryStartConversation(a1.AgentId, a2.AgentId, ConversationMedium.FaceToFace, out _));

            int interruptedEvents = 0;
            ctx.EventBus.Subscribe((in ConversationStateChangedEvent evt) =>
            {
                if (evt.CurrentState == ConversationState.InterruptedAbruptly) interruptedEvents++;
            });

            a1.ApplyNeutralization(p1, NeutralizationMethod.NonLethal, ctx.Authority.AuthoritativeTime, toolAcousticMultiplier: 0f);
            float syncWindow = ctx.ConfigProvider.Current.AISocialNetwork.CoopTakedownSyncWindowSeconds;
            ctx.TickFrame(syncWindow + 0.2f);

            Assert.AreEqual(1, interruptedEvents);
            Assert.AreEqual(AIAlertTier.Alerted, a2.CurrentAlertTier, "Surviving guard must escalate to Alerted on interrupted dialogue.");
            Assert.AreEqual(a1.WorldPosition, a2.InterestPosition, "Surviving guard must investigate cut-off partner's last known position.");

            // Remote radio 2P Synchronous Elimination -> zero interrupted events, both cleanly silenced
            AIAgentController r1 = ctx.SpawnAIUnit(new Vector3(50f, 0f, 0f), Vector3.forward);
            AIAgentController r2 = ctx.SpawnAIUnit(new Vector3(110f, 0f, 0f), Vector3.forward);
            Assert.IsTrue(ctx.AISocialModule.ConversationCoordinator.TryStartConversation(r1.AgentId, r2.AgentId, ConversationMedium.Radio, out _));

            r1.ApplyNeutralization(p1, NeutralizationMethod.NonLethal, ctx.Authority.AuthoritativeTime, toolAcousticMultiplier: 0f);
            r2.ApplyNeutralization(p2, NeutralizationMethod.NonLethal, ctx.Authority.AuthoritativeTime + (syncWindow * 0.5f), toolAcousticMultiplier: 0f);

            ctx.TickFrame(syncWindow + 0.3f);
            Assert.AreEqual(1, interruptedEvents, "2P synchronous radio elimination must NOT trigger an interrupted dialogue alert.");
            Assert.AreEqual(AIAlertTier.Unaware, r1.CurrentAlertTier);
            Assert.AreEqual(AIAlertTier.Unaware, r2.CurrentAlertTier);
        }

        [Test]
        public void ScheduledHQCheckIns_NeutralizedPostTriggersTickingClockAlarmAndQrfOnMissedCheckIn()
        {
            using var ctx = new GameArchitectureContext(
                GameSessionMode.SinglePlayer,
                AuthorityRole.LocalSinglePlayer,
                BalanceJsonPath);

            AIAgentController activeSentry = ctx.SpawnAIUnit(new Vector3(0f, 0f, 0f), Vector3.forward, enrollInScheduledHQCheckIns: true, firstCheckInDueTime: 5.0);
            AIAgentController killedSentry = ctx.SpawnAIUnit(new Vector3(15f, 0f, 0f), Vector3.forward, enrollInScheduledHQCheckIns: true, firstCheckInDueTime: 10.0);

            // At t = 6.0: active sentry checks in cleanly -> HQ remains Normal
            ctx.TickFrame(6.0f);
            Assert.AreEqual(HQAlertState.Normal, ctx.AISocialModule.HQCheckInScheduler.CurrentHQAlertState);

            // Neutralize second sentry before its scheduled check-in at t = 10.0
            killedSentry.ApplyNeutralization(SimEntityId.Invalid, NeutralizationMethod.Lethal, ctx.Authority.AuthoritativeTime, toolAcousticMultiplier: 0f);

            // Advance past t = 10.0 -> enters CheckInOverdue
            ctx.TickFrame(4.5f);
            Assert.IsTrue(ctx.AISocialModule.HQCheckInScheduler.TryGetStatus(killedSentry.AgentId, out RadioCheckInStatus overdueStatus));
            Assert.AreEqual(RadioLinkState.CheckInOverdue, overdueStatus.LinkState);

            // Advance past grace window -> ContactLost, HQ escalates, QRF dispatched, active sentry alerted!
            float grace = ctx.ConfigProvider.Current.AISocialNetwork.CheckInGraceWindowSeconds;
            ctx.TickFrame(grace + 0.5f);

            Assert.IsTrue(ctx.AISocialModule.HQCheckInScheduler.TryGetStatus(killedSentry.AgentId, out RadioCheckInStatus lostStatus));
            Assert.AreEqual(RadioLinkState.ContactLost, lostStatus.LinkState);
            Assert.IsTrue(ctx.AISocialModule.HQCheckInScheduler.CurrentHQAlertState >= HQAlertState.LocalizedSearch);
            Assert.IsTrue(ctx.AISocialModule.HQCheckInScheduler.IsQuickReactionForceDispatched);
            Assert.AreEqual(AIAlertTier.Alerted, activeSentry.CurrentAlertTier);
        }

        [Test]
        public void EarnedInformationMinimap_HidesUntaggedAndReinforcements_SharesManualTagsAndLiveFovInCoop()
        {
            var tagLos = new ControllableTagLosValidator { AllowSpot = false };
            var replicator = new LocalLoopbackReplicator();
            var replicatedTags = new List<ManualTagReplicationState>();
            replicator.OnManualTagReplicated += s => replicatedTags.Add(s);

            using var ctx = new GameArchitectureContext(
                GameSessionMode.TwoPlayerCoop,
                AuthorityRole.AuthoritativeHost,
                BalanceJsonPath,
                customReplicator: replicator,
                customTagLosValidator: tagLos);

            Assert.AreEqual(MinimapDisplayMode.TopographyOnly, ctx.SituationalUIModule.TopographyProvider.DisplayMode);

            AIAgentController guard1 = ctx.SpawnAIUnit(new Vector3(6f, 0f, 6f), Vector3.right);
            var cones = new List<TaggedFovConeProjection>(8);
            var markers = new List<PooledMinimapMarker>(8);

            // 1. Default: No free radar data
            Assert.AreEqual(0, ctx.SituationalUIModule.FovProjector.CollectTaggedFovCones(Vector3.zero, 45f, cones));
            Assert.AreEqual(0, ctx.SituationalUIModule.FovProjector.SyncPooledMinimapMarkers(Vector3.zero, 45f, markers));

            // 2. Obstructed LOS prevents X-ray tagging through walls
            Assert.IsFalse(ctx.SituationalUIModule.ManualTaggingService.TryTagTargetWithVisualSpotCheck(
                PlayerSlotId.Player1, Vector3.zero, guard1.AgentId, guard1.WorldPosition, guard1.ForwardDirection, out _));

            // 3. Unobstructed visual spot -> manual tag succeeds, replicates to 2P co-op, reveals dynamic FOV cone
            tagLos.AllowSpot = true;
            Assert.IsTrue(ctx.SituationalUIModule.ManualTaggingService.TryTagTargetWithVisualSpotCheck(
                PlayerSlotId.Player1, Vector3.zero, guard1.AgentId, guard1.WorldPosition, guard1.ForwardDirection, out TagId tagId));
            Assert.IsTrue(tagId.IsValid);
            Assert.AreEqual(1, replicatedTags.Count, "Manual tag must replicate for 2-Player Co-op shared minimap.");

            // Newly arrived reinforcement stays completely invisible until manually tagged
            AIAgentController reinforcement = ctx.SpawnAIUnit(new Vector3(9f, 0f, 6f), Vector3.back);
            guard1.SetPose(new Vector3(7f, 0f, 6f), Vector3.back);
            ctx.TickFrame(0.05f);

            Assert.AreEqual(1, ctx.SituationalUIModule.FovProjector.CollectTaggedFovCones(Vector3.zero, 45f, cones));
            Assert.AreEqual(guard1.AgentId, cones[0].TargetEntityId);
            Assert.AreEqual(Vector3.back, cones[0].ForwardDirection, "Projected FOV cone must reflect real-time orientation.");
            Assert.IsFalse(ctx.SituationalUIModule.ManualTaggingService.IsTargetTagged(reinforcement.AgentId));

            Assert.AreEqual(1, ctx.SituationalUIModule.FovProjector.SyncPooledMinimapMarkers(Vector3.zero, 45f, markers));
            Assert.AreEqual(guard1.AgentId, markers[0].TargetEntityId);
        }

        [Test]
        public void GdoV1SimulationHarness_AllFourEndToEndScenariosPass()
        {
            GdoV1SimulationReport report = GdoV1SimulationHarness.RunAllScenarios(BalanceJsonPath);
            Assert.IsTrue(report.WallOcclusionVsCorridorPropagationPassed, "Scenario (a) wall occlusion vs corridor propagation failed.");
            Assert.IsTrue(report.InterruptedDialogueVs2PSyncTakedownPassed, "Scenario (b) interrupted dialogue vs 2P sync takedown failed.");
            Assert.IsTrue(report.MissedHQCheckInAlarmPassed, "Scenario (c) missed HQ check-in alarm failed.");
            Assert.IsTrue(report.UntaggedVsTaggedMinimapVisibilityPassed, "Scenario (d) untagged vs tagged minimap visibility failed.");
            Assert.IsTrue(report.AllPassed);
        }
    }
}
