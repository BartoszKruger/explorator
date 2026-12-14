using System.Collections.Generic;
using System.IO;
using Explorator.Config;
using Explorator.Core.Enums;
using Explorator.Core.Identifiers;
using Explorator.Core.Optimization.Pooling;
using Explorator.Modules.AcousticPropagation;
using Explorator.Modules.AISocialNetwork;
using Explorator.Modules.SituationalAwarenessUI;
using UnityEngine;

namespace Explorator.Bootstrap
{
    /// <summary>
    /// Structured pass/fail verification summary produced by <see cref="GdoV1SimulationHarness"/>.
    /// </summary>
    public readonly struct GdoV1SimulationReport
    {
        public readonly bool WallOcclusionVsCorridorPropagationPassed;
        public readonly bool InterruptedDialogueVs2PSyncTakedownPassed;
        public readonly bool MissedHQCheckInAlarmPassed;
        public readonly bool UntaggedVsTaggedMinimapVisibilityPassed;

        public bool AllPassed => WallOcclusionVsCorridorPropagationPassed
            && InterruptedDialogueVs2PSyncTakedownPassed
            && MissedHQCheckInAlarmPassed
            && UntaggedVsTaggedMinimapVisibilityPassed;

        public GdoV1SimulationReport(
            bool wallOcclusionVsCorridorPropagationPassed,
            bool interruptedDialogueVs2PSyncTakedownPassed,
            bool missedHQCheckInAlarmPassed,
            bool untaggedVsTaggedMinimapVisibilityPassed)
        {
            WallOcclusionVsCorridorPropagationPassed = wallOcclusionVsCorridorPropagationPassed;
            InterruptedDialogueVs2PSyncTakedownPassed = interruptedDialogueVs2PSyncTakedownPassed;
            MissedHQCheckInAlarmPassed = missedHQCheckInAlarmPassed;
            UntaggedVsTaggedMinimapVisibilityPassed = untaggedVsTaggedMinimapVisibilityPassed;
        }
    }

    /// <summary>
    /// Headless &amp; in-editor end-to-end simulation test harness verifying the 4 core GDO v1.0 Pillar/Section 4-6 invariants:
    /// (a) Solid wall sound occlusion vs. connected corridor propagation,
    /// (b) Interrupted dialogue escalation vs. 2-Player Co-op synchronous elimination,
    /// (c) Missed scheduled HQ check-in automatic sector alarm / QRF escalation,
    /// (d) Earned-information minimap (untagged &amp; reinforcement invisibility vs. manual tagging + dynamic FOV cone).
    /// </summary>
    public static class GdoV1SimulationHarness
    {
        private sealed class StaticWallBackend : IAcousticOcclusionQueryBackend
        {
            public bool DirectLineBlocked = true;
            public bool IsLineOccluded(Vector3 origin, Vector3 target) => DirectLineBlocked;
        }

        public static GdoV1SimulationReport RunAllScenarios(string balanceConfigJsonPath = null)
        {
            string path = string.IsNullOrEmpty(balanceConfigJsonPath)
                ? Path.Combine(Application.streamingAssetsPath, GameBalanceConfigProvider.DefaultRelativeJsonPath)
                : balanceConfigJsonPath;

            bool a = VerifyWallOcclusionVsCorridorPropagation(path);
            bool b = VerifyInterruptedDialogueVsCoopSyncTakedown(path);
            bool c = VerifyMissedHQCheckInAlarm(path);
            bool d = VerifyUntaggedVsTaggedMinimap(path);

            return new GdoV1SimulationReport(a, b, c, d);
        }

        private static bool VerifyWallOcclusionVsCorridorPropagation(string jsonPath)
        {
            var wallBackend = new StaticWallBackend { DirectLineBlocked = true };
            using var ctx = new GameArchitectureContext(
                GameSessionMode.SinglePlayer,
                AuthorityRole.LocalSinglePlayer,
                jsonPath,
                customOcclusionBackend: wallBackend);

            var roomEmitter = new RoomId(1);
            var roomBlocked = new RoomId(2);
            var roomCorridor = new RoomId(3);

            ctx.AcousticGraphCache.RegisterRoom(new AcousticRoomDescriptor(roomEmitter, AcousticEnvironmentType.Corridor, Vector3.zero));
            ctx.AcousticGraphCache.RegisterRoom(new AcousticRoomDescriptor(roomBlocked, AcousticEnvironmentType.EnclosedRoom, new Vector3(0f, 0f, 3f)));
            ctx.AcousticGraphCache.RegisterRoom(new AcousticRoomDescriptor(roomCorridor, AcousticEnvironmentType.Corridor, new Vector3(5f, 0f, 0f)));

            // Open portal connects roomEmitter <-> roomCorridor; NO portal connects roomEmitter <-> roomBlocked (solid thick wall!)
            ctx.AcousticGraphCache.RegisterPortal(new AcousticPortalDescriptor
            {
                PortalId = new PortalId(100),
                RoomA = roomEmitter,
                RoomB = roomCorridor,
                WorldPosition = new Vector3(2.5f, 0f, 0f),
                Transmittance = 0.95f
            });

            AIAgentController guardBehindSolidWall = ctx.SpawnAIUnit(new Vector3(0f, 0f, 3f), Vector3.forward, roomBlocked);
            AIAgentController guardDownCorridor = ctx.SpawnAIUnit(new Vector3(5f, 0f, 0f), Vector3.back, roomCorridor);

            SimEntityId playerEntity = ctx.Authority.AllocateAuthoritativeEntityId();
            ctx.AcousticModule.EmitAcousticImpulse(new AcousticEmissionRequest(
                playerEntity,
                roomEmitter,
                Vector3.zero,
                AcousticImpulseCategory.Footstep,
                AcousticEnvironmentType.Corridor,
                SurfaceAcousticType.Hard,
                ctx.ConfigProvider.Current.AcousticPropagation.StandingSprintNoiseRadius,
                1.0f));

            ctx.TickFrame(0.05f);

            bool solidWallBlocked = guardBehindSolidWall.CurrentAlertTier == AIAlertTier.Unaware;
            bool corridorPropagated = guardDownCorridor.CurrentAlertTier >= AIAlertTier.Suspicious;
            return solidWallBlocked && corridorPropagated;
        }

        private static bool VerifyInterruptedDialogueVsCoopSyncTakedown(string jsonPath)
        {
            using var ctx = new GameArchitectureContext(
                GameSessionMode.TwoPlayerCoop,
                AuthorityRole.AuthoritativeHost,
                jsonPath,
                customOcclusionBackend: new StaticWallBackend { DirectLineBlocked = false });

            SimEntityId p1 = ctx.Authority.AllocateAuthoritativeEntityId();
            SimEntityId p2 = ctx.Authority.AllocateAuthoritativeEntityId();
            ctx.Authority.TryRegisterPlayer(PlayerSlotId.Player1, p1, true);
            ctx.Authority.TryRegisterPlayer(PlayerSlotId.Player2, p2, false);

            // Case 1: Single neutralization mid-radio conversation -> surviving partner escalates to Alerted
            AIAgentController g1 = ctx.SpawnAIUnit(new Vector3(0f, 0f, 0f), Vector3.forward);
            AIAgentController g2 = ctx.SpawnAIUnit(new Vector3(30f, 0f, 0f), Vector3.forward);
            ctx.AISocialModule.ConversationCoordinator.TryStartConversation(g1.AgentId, g2.AgentId, ConversationMedium.Radio, out _);

            g1.ApplyNeutralization(p1, NeutralizationMethod.NonLethal, ctx.Authority.AuthoritativeTime, toolAcousticMultiplier: 0f);
            float syncWindow = ctx.ConfigProvider.Current.AISocialNetwork.CoopTakedownSyncWindowSeconds;
            ctx.TickFrame(syncWindow + 0.25f);
            bool interruptedEscalated = g2.CurrentAlertTier == AIAlertTier.Alerted;

            // Case 2: 2-Player Simultaneous Radio Elimination -> both neutralized cleanly, zero interrupted alert
            AIAgentController g3 = ctx.SpawnAIUnit(new Vector3(50f, 0f, 0f), Vector3.forward);
            AIAgentController g4 = ctx.SpawnAIUnit(new Vector3(85f, 0f, 0f), Vector3.forward);
            ctx.AISocialModule.ConversationCoordinator.TryStartConversation(g3.AgentId, g4.AgentId, ConversationMedium.Radio, out _);

            bool prepared = ctx.AISocialModule.SimultaneousTakedownCoordinator.TryPrepareTakedown(
                new SimultaneousTakedownRequest(PlayerSlotId.Player1, g3.AgentId, g4.AgentId, NeutralizationMethod.NonLethal),
                ctx.Authority.AuthoritativeTime);
            bool committed = ctx.AISocialModule.SimultaneousTakedownCoordinator.TryConfirmPartnerReady(
                PlayerSlotId.Player2,
                ctx.Authority.AuthoritativeTime + 0.1);

            ctx.TickFrame(syncWindow + 0.25f);
            bool syncEliminationSilent = prepared && committed
                && g3.VitalState == AgentVitalState.Unconscious
                && g4.VitalState == AgentVitalState.Unconscious
                && g3.CurrentAlertTier == AIAlertTier.Unaware
                && g4.CurrentAlertTier == AIAlertTier.Unaware;

            return interruptedEscalated && syncEliminationSilent;
        }

        private static bool VerifyMissedHQCheckInAlarm(string jsonPath)
        {
            using var ctx = new GameArchitectureContext(
                GameSessionMode.SinglePlayer,
                AuthorityRole.LocalSinglePlayer,
                jsonPath);

            double checkInDue = 10.0;
            AIAgentController sentry = ctx.SpawnAIUnit(Vector3.zero, Vector3.forward, enrollInScheduledHQCheckIns: true, firstCheckInDueTime: checkInDue);
            AIAgentController nearbyUnit = ctx.SpawnAIUnit(new Vector3(20f, 0f, 0f), Vector3.forward);

            sentry.ApplyNeutralization(SimEntityId.Invalid, NeutralizationMethod.Lethal, ctx.Authority.AuthoritativeTime, toolAcousticMultiplier: 0f);

            // Advance past check-in due time + grace window
            float grace = ctx.ConfigProvider.Current.AISocialNetwork.CheckInGraceWindowSeconds;
            ctx.TickFrame(10.5f); // Hits CheckInOverdue
            ctx.TickFrame(grace + 1.0f); // Hits ContactLost -> HQ Alarm & QRF

            return ctx.AISocialModule.HQCheckInScheduler.CurrentHQAlertState >= HQAlertState.LocalizedSearch
                && ctx.AISocialModule.HQCheckInScheduler.IsQuickReactionForceDispatched
                && nearbyUnit.CurrentAlertTier == AIAlertTier.Alerted;
        }

        private static bool VerifyUntaggedVsTaggedMinimap(string jsonPath)
        {
            using var ctx = new GameArchitectureContext(
                GameSessionMode.TwoPlayerCoop,
                AuthorityRole.AuthoritativeHost,
                jsonPath);

            AIAgentController guardA = ctx.SpawnAIUnit(new Vector3(5f, 0f, 5f), Vector3.right);
            AIAgentController reinforcementB = ctx.SpawnAIUnit(new Vector3(8f, 0f, 5f), Vector3.back);

            var cones = new List<TaggedFovConeProjection>(8);
            var markers = new List<PooledMinimapMarker>(8);

            // Before tagging: zero visible enemies on minimap (topography-only!)
            int untaggedCones = ctx.SituationalUIModule.FovProjector.CollectTaggedFovCones(Vector3.zero, 45f, cones);
            int untaggedMarkers = ctx.SituationalUIModule.FovProjector.SyncPooledMinimapMarkers(Vector3.zero, 45f, markers);

            // Manually tag guardA only; reinforcementB stays untagged
            bool tagged = ctx.SituationalUIModule.ManualTaggingService.TryTagTargetWithVisualSpotCheck(
                PlayerSlotId.Player1,
                Vector3.zero,
                guardA.AgentId,
                guardA.WorldPosition,
                guardA.ForwardDirection,
                out _);

            // Rotate guardA to verify live dynamic FOV orientation updates on minimap
            guardA.SetPose(guardA.WorldPosition, Vector3.back);
            ctx.TickFrame(0.05f);

            int taggedCones = ctx.SituationalUIModule.FovProjector.CollectTaggedFovCones(Vector3.zero, 45f, cones);
            int taggedMarkers = ctx.SituationalUIModule.FovProjector.SyncPooledMinimapMarkers(Vector3.zero, 45f, markers);

            bool ok = untaggedCones == 0
                && untaggedMarkers == 0
                && tagged
                && taggedCones == 1
                && taggedMarkers == 1
                && cones[0].TargetEntityId == guardA.AgentId
                && cones[0].ForwardDirection == Vector3.back
                && !ctx.SituationalUIModule.ManualTaggingService.IsTargetTagged(reinforcementB.AgentId);

            // Return markers cleanly to pool
            for (int i = 0; i < markers.Count; i++)
            {
                ctx.PoolRegistry.MinimapMarkers.Return(markers[i]);
            }

            return ok;
        }
    }
}
