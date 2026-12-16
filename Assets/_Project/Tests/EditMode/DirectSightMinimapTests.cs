using System;
using System.Collections.Generic;
using System.IO;
using Explorator.Config;
using Explorator.Core.Authority;
using Explorator.Core.Enums;
using Explorator.Core.Identifiers;
using Explorator.Core.Optimization.Pooling;
using Explorator.MechanicGym;
using Explorator.Modules.LocomotionAndTraversal;
using Explorator.Modules.SituationalAwarenessUI;
using NUnit.Framework;
using UnityEngine;

namespace Explorator.Tests.EditMode
{
    public sealed class DirectSightMinimapTests
    {
        private static string BalanceJsonPath =>
            Path.Combine(Application.streamingAssetsPath, GameBalanceConfigProvider.DefaultRelativeJsonPath);

        private sealed class ToggleableWallLosValidator : ITagLineOfSightValidator
        {
            public bool WallBlocksSight;
            public int TotalRaycastCalls;

            public bool CanVisuallySpotTarget(Vector3 viewerEyePosition, Vector3 targetPosition)
            {
                TotalRaycastCalls++;
                return !WallBlocksSight;
            }
        }

        private sealed class PositionThresholdWallLosValidator : ITagLineOfSightValidator
        {
            public float BlockingWallMinX;
            public int TotalRaycastCalls;

            public bool CanVisuallySpotTarget(Vector3 viewerEyePosition, Vector3 targetPosition)
            {
                TotalRaycastCalls++;
                // Operatives standing behind the thick wall at x <= BlockingWallMinX are strictly occluded
                return viewerEyePosition.x > BlockingWallMinX;
            }
        }

        [Test]
        public void Station8_DirectSight_ProjectsUntaggedGuardAndFovCone_AndHidesImmediatelyOnLookAwayOrWall()
        {
            var los = new ToggleableWallLosValidator { WallBlocksSight = false };
            using (var sim = new MechanicGymSimulationController(GameSessionMode.SinglePlayer, BalanceJsonPath, customTagLosValidator: los))
            {
                sim.TeleportPlayersToStation(GymStationId.Station8_SituationalAwarenessMinimap);
                Assert.IsTrue(sim.TryGetAgentByLabel("S8_PatrolYardA", out ManagedGymAgent guard1));

                Vector3 guardPos = guard1.Controller.WorldPosition;
                Vector3 playerPos = guardPos + new Vector3(0f, 0f, -8f);
                sim.Player1.HsmController.ResetToGroundedAt(playerPos);

                Vector3 eyePos = sim.Player1.HsmController.VisualPerceptionTargetPosition;
                Vector3 lookAtGuard = ((guardPos + Vector3.up * 1.25f) - eyePos).normalized;
                float zoom = sim.Context.ConfigProvider.Current.SituationalAwarenessUI.DefaultMinimapZoomMeters;
                var markers = new List<PooledMinimapMarker>(16);

                // 1. Looking directly at untagged guard in clear sight projects icon + real-time FOV cone!
                sim.Context.SituationalUIModule.FovProjector.SyncPooledMinimapMarkersWithDirectSight(
                    eyePos, lookAtGuard, playerPos, zoom, currentTimeSeconds: 1.0, markers);

                PooledMinimapMarker foundGuard = FindMarker(markers, guard1.Controller.AgentId);
                Assert.IsTrue(foundGuard != null, "Untagged guard in clear direct sight must appear on minimap.");
                Assert.AreEqual(MinimapVisibilitySource.DirectLineOfSight, foundGuard.VisibilitySource);
                Assert.IsTrue(foundGuard.VisionRange > 1f, "Direct-sight marker must project real-time enemy FOV cone.");
                Assert.IsTrue(foundGuard.ForwardDirection.sqrMagnitude > 0.9f);
                Assert.IsTrue(sim.Context.SituationalUIModule.FovProjector.ActiveDirectSightCount >= 1);

                // 2. Turning camera away (outside directSightMinimapHalfAngleDeg) hides untagged guard IMMEDIATELY with ZERO raycasts!
                int callsBeforeLookAway = los.TotalRaycastCalls;
                Vector3 lookAway = -lookAtGuard;
                sim.Context.SituationalUIModule.FovProjector.SyncPooledMinimapMarkersWithDirectSight(
                    eyePos, lookAway, playerPos, zoom, currentTimeSeconds: 1.02, markers);

                Assert.IsTrue(FindMarker(markers, guard1.Controller.AgentId) == null, "Untagged guard must vanish immediately when player looks away.");
                Assert.AreEqual(0, sim.Context.SituationalUIModule.FovProjector.LastDirectSightLosRaycastCount,
                    "Enemies outside look cone must cost ZERO physics LoS raycasts.");
                Assert.AreEqual(callsBeforeLookAway, los.TotalRaycastCalls);

                // 3. Stepping behind a solid wall breaks Line-of-Sight -> guard MUST NOT appear through wall!
                los.WallBlocksSight = true;
                Vector3 behindWallPos = playerPos + new Vector3(0.5f, 0f, 0f);
                Vector3 behindWallEye = behindWallPos + Vector3.up * 1.3f;
                Vector3 lookThroughWall = ((guardPos + Vector3.up * 1.25f) - behindWallEye).normalized;

                sim.Context.SituationalUIModule.FovProjector.SyncPooledMinimapMarkersWithDirectSight(
                    behindWallEye, lookThroughWall, behindWallPos, zoom, currentTimeSeconds: 1.04, markers);

                Assert.IsTrue(FindMarker(markers, guard1.Controller.AgentId) == null, "Solid wall must strictly block Direct-Sight minimap visibility.");

                // Cleanly return markers to pool
                sim.Context.SituationalUIModule.FovProjector.SyncPooledMinimapMarkers(playerPos, zoom, markers);
            }
        }

        [Test]
        public void DirectSight_3DVerticalVantage_AndLoSIntervalCache_AndZeroPoolLeak()
        {
            var los = new ToggleableWallLosValidator { WallBlocksSight = false };
            using (var sim = new MechanicGymSimulationController(GameSessionMode.SinglePlayer, BalanceJsonPath, customTagLosValidator: los))
            {
                Assert.IsTrue(sim.TryGetAgentByLabel("S8_PatrolYardA", out ManagedGymAgent guard1));
                Vector3 guardPos = guard1.Controller.WorldPosition;

                // Elevated overhead pipe / catwalk vantage point 6m above & 4m behind guard looking steeply downward in 3D
                Vector3 vantagePos = guardPos + new Vector3(0f, 6.0f, -4.0f);
                Vector3 vantageEye = vantagePos + Vector3.up * 0.6f;
                Vector3 lookDown3D = ((guardPos + Vector3.up * 1.25f) - vantageEye).normalized;
                float zoom = sim.Context.ConfigProvider.Current.SituationalAwarenessUI.DefaultMinimapZoomMeters;
                var markers = new List<PooledMinimapMarker>(16);

                int initialPoolAvail = sim.Context.PoolRegistry.MinimapMarkers.AvailableCount;

                // Call 1 at t = 2.0s executes LoS check and projects guard
                sim.Context.SituationalUIModule.FovProjector.SyncPooledMinimapMarkersWithDirectSight(
                    vantageEye, lookDown3D, vantagePos, zoom, currentTimeSeconds: 2.0, markers);
                Assert.IsTrue(FindMarker(markers, guard1.Controller.AgentId) != null, "3D downward look cone from overhead pipe/catwalk must detect guard below.");
                int callsAfterFirst = los.TotalRaycastCalls;
                Assert.Greater(callsAfterFirst, 0);

                // Call 2 within DirectSightLoSUpdateIntervalSec (0.01s later, stationary) reuses LoS cache (0 new raycasts!)
                sim.Context.SituationalUIModule.FovProjector.SyncPooledMinimapMarkersWithDirectSight(
                    vantageEye, lookDown3D, vantagePos, zoom, currentTimeSeconds: 2.01, markers);
                Assert.IsTrue(FindMarker(markers, guard1.Controller.AgentId) != null);
                Assert.AreEqual(callsAfterFirst, los.TotalRaycastCalls, "Stationary frame within DirectSightLoSUpdateIntervalSec must reuse LoS cache.");

                // Call 3 after DirectSightLoSUpdateIntervalSec (0.10s later) refreshes LoS cleanly
                sim.Context.SituationalUIModule.FovProjector.SyncPooledMinimapMarkersWithDirectSight(
                    vantageEye, lookDown3D, vantagePos, zoom, currentTimeSeconds: 2.10, markers);
                Assert.Greater(los.TotalRaycastCalls, callsAfterFirst);

                // Return all markers when looking straight up at sky -> pool count restores cleanly (zero leak!)
                sim.Context.SituationalUIModule.FovProjector.SyncPooledMinimapMarkersWithDirectSight(
                    vantageEye, Vector3.up, vantagePos, zoom, currentTimeSeconds: 2.20, markers);
                Assert.AreEqual(0, markers.Count);
                Assert.AreEqual(initialPoolAvail, sim.Context.PoolRegistry.MinimapMarkers.AvailableCount, "Pooled minimap markers must return cleanly with zero leaks.");
            }
        }

        [Test]
        public void DualVisibility_PersistentManualTagPersistsBehindWalls_While2PCoopSharesTagsAndUsesLocalDirectSight()
        {
            var los = new ToggleableWallLosValidator { WallBlocksSight = false };
            using (var sim = new MechanicGymSimulationController(GameSessionMode.TwoPlayerCoop, BalanceJsonPath, customTagLosValidator: los))
            {
                Assert.IsTrue(sim.TryGetAgentByLabel("S8_PatrolYardA", out ManagedGymAgent guard1));
                Assert.IsTrue(sim.TryGetAgentByLabel("S8_PatrolYardB", out ManagedGymAgent guard2));

                Vector3 g1Pos = guard1.Controller.WorldPosition;
                Vector3 g2Pos = guard2.Controller.WorldPosition;
                float zoom = sim.Context.ConfigProvider.Current.SituationalAwarenessUI.DefaultMinimapZoomMeters;
                var markers = new List<PooledMinimapMarker>(16);

                // 1. Player 1 manually tags Guard 1 in clear sight
                Vector3 p1Pos = g1Pos + new Vector3(0f, 0f, -6f);
                sim.Player1.HsmController.ResetToGroundedAt(p1Pos);
                Assert.IsTrue(sim.Context.SituationalUIModule.ManualTaggingService.TryTagTargetWithVisualSpotCheck(
                    PlayerSlotId.Player1,
                    p1Pos + Vector3.up * 1.3f,
                    guard1.Controller.AgentId,
                    g1Pos,
                    guard1.Controller.ForwardDirection,
                    out _));

                // 2. Player 1 turns away behind a solid wall -> Tagged Guard 1 STILL persists on minimap with FOV cone!
                los.WallBlocksSight = true;
                sim.Context.SituationalUIModule.FovProjector.SyncPooledMinimapMarkersWithDirectSight(
                    p1Pos + Vector3.up * 1.3f, Vector3.back, p1Pos, zoom, currentTimeSeconds: 3.0, markers);

                PooledMinimapMarker m1 = FindMarker(markers, guard1.Controller.AgentId);
                Assert.IsTrue(m1 != null, "Manually tagged guard must persist on minimap even behind walls & when looking away.");
                Assert.AreEqual(MinimapVisibilitySource.PersistentManualTag, m1.VisibilitySource);
                Assert.IsTrue(m1.VisionRange > 1f);
                Assert.IsTrue(FindMarker(markers, guard2.Controller.AgentId) == null, "Untagged Guard 2 behind wall must remain hidden.");

                // 3. Switch to Player 2 ([Tab]): Player 2 has clear sight on untagged Guard 2 -> sees BOTH shared Tag (G1) AND local Direct-Sight (G2)!
                Assert.IsTrue(sim.ToggleActiveControlledPlayer());
                los.WallBlocksSight = false;
                Vector3 p2Pos = g2Pos + new Vector3(0f, 0f, -6f);
                sim.Player2.HsmController.ResetToGroundedAt(p2Pos);
                Vector3 p2Eye = sim.Player2.HsmController.VisualPerceptionTargetPosition;
                Vector3 p2LookAtG2 = ((g2Pos + Vector3.up * 1.25f) - p2Eye).normalized;

                sim.Context.SituationalUIModule.FovProjector.SyncPooledMinimapMarkersWithDirectSight(
                    p2Eye, p2LookAtG2, p2Pos, zoom, currentTimeSeconds: 3.2, markers);

                PooledMinimapMarker p2SeesG1 = FindMarker(markers, guard1.Controller.AgentId);
                PooledMinimapMarker p2SeesG2 = FindMarker(markers, guard2.Controller.AgentId);
                Assert.IsTrue(p2SeesG1 != null && p2SeesG1.VisibilitySource == MinimapVisibilitySource.PersistentManualTag,
                    "2P Co-op must share Player 1's Persistent Manual Tag on Player 2's minimap.");
                Assert.IsTrue(p2SeesG2 != null && p2SeesG2.VisibilitySource == MinimapVisibilitySource.DirectLineOfSight,
                    "Player 2 looking directly at untagged Guard 2 must show transient Direct-Sight icon & FOV cone.");

                // Player 2 looks away -> untagged Guard 2 disappears immediately, shared tag Guard 1 remains!
                sim.Context.SituationalUIModule.FovProjector.SyncPooledMinimapMarkersWithDirectSight(
                    p2Eye, -p2LookAtG2, p2Pos, zoom, currentTimeSeconds: 3.3, markers);
                Assert.IsTrue(FindMarker(markers, guard1.Controller.AgentId) != null);
                Assert.IsTrue(FindMarker(markers, guard2.Controller.AgentId) == null);
            }
        }

        [Test]
        public void DirectSightConfig_AndControlsReferenceMinimapSection_Verified()
        {
            using (var sim = new MechanicGymSimulationController(GameSessionMode.SinglePlayer, BalanceJsonPath))
            {
                SituationalAwarenessUIConfig uiCfg = sim.Context.ConfigProvider.Current.SituationalAwarenessUI;
                Assert.IsTrue(uiCfg.DirectSightMinimapMaxRange >= 15f);
                Assert.IsTrue(uiCfg.DirectSightMinimapHalfAngleDeg >= 10f && uiCfg.DirectSightMinimapHalfAngleDeg <= 60f);
                Assert.IsTrue(uiCfg.DirectSightLoSUpdateIntervalSec > 0f && uiCfg.DirectSightLoSUpdateIntervalSec <= 0.25f);
            }

            string projectRoot = Path.GetFullPath(Path.Combine(Application.streamingAssetsPath, "..", ".."));
            string docContent = File.ReadAllText(Path.Combine(projectRoot, "CONTROLS_REFERENCE.md"));
            Assert.IsTrue(docContent.Contains("Transient Shared Direct Line-of-Sight"), "CONTROLS_REFERENCE.md must document Shared Direct Line-of-Sight minimap projection.");
            Assert.IsTrue(docContent.Contains("Persistent Manual Tagging"), "CONTROLS_REFERENCE.md must document Persistent Manual Tagging.");
            Assert.IsTrue(docContent.Contains("Shared Team Line-of-Sight Minimap Telemetry"), "CONTROLS_REFERENCE.md must document 2P Co-op shared Line-of-Sight telemetry.");
        }

        [Test]
        public void CoopSharedDirectSight_P2OverlooksGuard_P1BehindWallSeesGuardAndFov_AndHidesWhenBothLoseSight()
        {
            var wallLos = new PositionThresholdWallLosValidator();
            using (var sim = new MechanicGymSimulationController(GameSessionMode.TwoPlayerCoop, BalanceJsonPath, customTagLosValidator: wallLos))
            {
                Assert.IsTrue(sim.TryGetAgentByLabel("S8_PatrolYardA", out ManagedGymAgent guardA));
                Vector3 guardPos = guardA.Controller.WorldPosition;
                float zoom = sim.Context.ConfigProvider.Current.SituationalAwarenessUI.DefaultMinimapZoomMeters;

                // Thick wall separates P1 (x = guardPos.x - 10, occluded) from P2 (x = guardPos.x + 2, clear overlook!)
                wallLos.BlockingWallMinX = guardPos.x - 4f;

                Vector3 p1BehindWallPos = new Vector3(guardPos.x - 10f, 0f, guardPos.z - 5f);
                Vector3 p2OverlookPos = new Vector3(guardPos.x + 2f, 3.8f, guardPos.z - 6f);
                sim.Player1.HsmController.ResetToGroundedAt(p1BehindWallPos);
                sim.Player2.HsmController.ResetToGroundedAt(p2OverlookPos);

                // Switch to Player 2, aim Player 2 directly down at untagged guardA, then switch back to Player 1 ([Tab])!
                Assert.IsTrue(sim.ToggleActiveControlledPlayer());
                Assert.AreEqual(PlayerSlotId.Player2, sim.ActiveControlledPlayerSlot);

                Vector3 p2Eye = sim.Player2.HsmController.VisualPerceptionTargetPosition;
                Vector3 toGuardFromP2 = ((guardPos + Vector3.up * 1.25f) - p2Eye).normalized;
                float p2Yaw = (float)Math.Atan2(toGuardFromP2.x, toGuardFromP2.z) * (180f / Mathf.PI);
                float p2Pitch = -(float)Math.Asin(Mathf.Clamp(toGuardFromP2.y, -1f, 1f)) * (180f / Mathf.PI);

                var p2AimInput = new LocomotionInputSnapshot(
                    Vector2.zero,
                    new Vector3(toGuardFromP2.x, 0f, toGuardFromP2.z).normalized,
                    MovementStance.Standing,
                    false, false, false, false, LeanDirection.None,
                    aimYawDegrees: p2Yaw,
                    aimPitchDegrees: p2Pitch,
                    orientTowardAim: true);
                sim.TickGymForActivePlayer(0.02f, in p2AimInput);

                // Switch active control back to Player 1 behind the solid wall (P2 stays parked aiming at guardA!)
                Assert.IsTrue(sim.ToggleActiveControlledPlayer());
                Assert.AreEqual(PlayerSlotId.Player1, sim.ActiveControlledPlayerSlot);

                var p1BehindWallInput = new LocomotionInputSnapshot(
                    Vector2.zero, Vector3.back, MovementStance.Standing,
                    false, false, false, false, LeanDirection.None,
                    aimYawDegrees: 180f, aimPitchDegrees: 0f, orientTowardAim: true);
                for (int i = 0; i < 5; i++)
                {
                    sim.TickGymForActivePlayer(0.02f, in p1BehindWallInput);
                }

                // Build simultaneous P1 + P2 sight poses and evaluate Player 1's minimap!
                OperativeSightPose p1Sight = MechanicGymSimulationController.BuildOperativeSightPose(sim.Player1);
                OperativeSightPose p2Sight = MechanicGymSimulationController.BuildOperativeSightPose(sim.Player2);
                var p1Markers = new List<PooledMinimapMarker>(16);

                sim.Context.SituationalUIModule.FovProjector.SyncPooledMinimapMarkersForTeamDirectSight(
                    in p1Sight, in p2Sight, p1BehindWallPos, zoom, currentTimeSeconds: 5.0, p1Markers);

                PooledMinimapMarker m = FindMarker(p1Markers, guardA.Controller.AgentId);
                Assert.IsTrue(m != null, "Player 1 behind solid wall MUST see untagged guard watched by Player 2 on Player 1's minimap.");
                Assert.AreEqual(MinimapVisibilitySource.DirectLineOfSight, m.VisibilitySource);
                Assert.AreEqual(DirectSightBitmaskReplicationState.Player2Bit, m.DirectSightBitmask);
                Assert.IsTrue(m.VisionRange > 1f, "Shared Direct-Sight marker must include real-time enemy FOV cone.");

                // Rotate Player 2 away while Player 1 remains behind wall -> guard MUST vanish immediately from Player 1's minimap!
                var p2LookAway = new OperativeSightPose(PlayerSlotId.Player2, p2Sight.EyePosition, -toGuardFromP2, isActive: true);
                sim.Context.SituationalUIModule.FovProjector.SyncPooledMinimapMarkersForTeamDirectSight(
                    in p1Sight, in p2LookAway, p1BehindWallPos, zoom, currentTimeSeconds: 5.1, p1Markers);

                Assert.IsTrue(FindMarker(p1Markers, guardA.Controller.AgentId) == null,
                    "Untagged guard must vanish immediately from BOTH minimaps once neither operative has Line-of-Sight.");
                Assert.AreEqual((byte)0, sim.Context.SituationalUIModule.FovProjector.GetDirectSightBitmask(guardA.Controller.AgentId));

                // Manually tag guardA with Player 2 -> persists on Player 1's minimap even when DirectSightBitmask == 0!
                Assert.IsTrue(sim.Context.SituationalUIModule.ManualTaggingService.TryTagTargetWithVisualSpotCheck(
                    PlayerSlotId.Player2, p2Eye, guardA.Controller.AgentId, guardPos, guardA.Controller.ForwardDirection, out _));

                sim.Context.SituationalUIModule.FovProjector.SyncPooledMinimapMarkersForTeamDirectSight(
                    in p1Sight, in p2LookAway, p1BehindWallPos, zoom, currentTimeSeconds: 5.2, p1Markers);

                PooledMinimapMarker taggedM = FindMarker(p1Markers, guardA.Controller.AgentId);
                Assert.IsTrue(taggedM != null && taggedM.VisibilitySource == MinimapVisibilitySource.PersistentManualTag,
                    "Manually tagged guard must persist on both minimaps even when DirectSightBitmask == 0.");
                Assert.AreEqual((byte)0, taggedM.DirectSightBitmask);
            }
        }

        [Test]
        public void CoopDirectSight_DeltaReplication_BroadcastsOnlyOnTransitions_AndAppliesToRemotePeer()
        {
            var los = new ToggleableWallLosValidator { WallBlocksSight = false };
            using (var sim = new MechanicGymSimulationController(GameSessionMode.TwoPlayerCoop, BalanceJsonPath, customTagLosValidator: los))
            {
                Assert.IsTrue(sim.TryGetAgentByLabel("S8_PatrolYardA", out ManagedGymAgent guardA));
                Vector3 guardPos = guardA.Controller.WorldPosition;
                float zoom = sim.Context.ConfigProvider.Current.SituationalAwarenessUI.DefaultMinimapZoomMeters;

                var replicatedDeltas = new List<DirectSightBitmaskReplicationState>(8);
                var loopback = sim.Context.Authority.Replicator as LocalLoopbackReplicator;
                Assert.IsTrue(loopback != null);
                loopback.OnDirectSightBitmaskReplicated += state =>
                {
                    if (state.TargetEntityId == guardA.Controller.AgentId)
                    {
                        replicatedDeltas.Add(state);
                    }
                };

                Vector3 p1Eye = guardPos + new Vector3(0f, 1.3f, -7f);
                Vector3 p2Eye = guardPos + new Vector3(3f, 1.3f, -7f);
                Vector3 p1LookAt = ((guardPos + Vector3.up * 1.25f) - p1Eye).normalized;
                Vector3 p2LookAt = ((guardPos + Vector3.up * 1.25f) - p2Eye).normalized;
                var markers = new List<PooledMinimapMarker>(16);

                // Transition 1: P2 spots guard (0 -> Bit 1) -> 1 delta broadcast
                var p1Away = new OperativeSightPose(PlayerSlotId.Player1, p1Eye, -p1LookAt, isActive: true);
                var p2Seeing = new OperativeSightPose(PlayerSlotId.Player2, p2Eye, p2LookAt, isActive: true);
                sim.Context.SituationalUIModule.FovProjector.SyncPooledMinimapMarkersForTeamDirectSight(
                    in p1Away, in p2Seeing, p1Eye, zoom, currentTimeSeconds: 10.0, markers);
                Assert.AreEqual(1, replicatedDeltas.Count);
                Assert.AreEqual(DirectSightBitmaskReplicationState.Player2Bit, replicatedDeltas[0].DirectSightBitmask);

                // Unchanged steady frame -> ZERO new delta broadcasts!
                sim.Context.SituationalUIModule.FovProjector.SyncPooledMinimapMarkersForTeamDirectSight(
                    in p1Away, in p2Seeing, p1Eye, zoom, currentTimeSeconds: 10.1, markers);
                Assert.AreEqual(1, replicatedDeltas.Count, "Unchanged DirectSightBitmask must emit ZERO redundant replication deltas.");

                // Transition 2: P1 ALSO spots guard (Bit 1 -> Bit 0 | Bit 1) -> 2nd delta broadcast
                var p1Seeing = new OperativeSightPose(PlayerSlotId.Player1, p1Eye, p1LookAt, isActive: true);
                sim.Context.SituationalUIModule.FovProjector.SyncPooledMinimapMarkersForTeamDirectSight(
                    in p1Seeing, in p2Seeing, p1Eye, zoom, currentTimeSeconds: 10.2, markers);
                Assert.AreEqual(2, replicatedDeltas.Count);
                Assert.AreEqual((byte)(DirectSightBitmaskReplicationState.Player1Bit | DirectSightBitmaskReplicationState.Player2Bit),
                    replicatedDeltas[1].DirectSightBitmask);

                // Transition 3: Both lose sight (0b11 -> 0) -> 3rd delta broadcast
                var p2Away = new OperativeSightPose(PlayerSlotId.Player2, p2Eye, -p2LookAt, isActive: true);
                sim.Context.SituationalUIModule.FovProjector.SyncPooledMinimapMarkersForTeamDirectSight(
                    in p1Away, in p2Away, p1Eye, zoom, currentTimeSeconds: 10.3, markers);
                Assert.AreEqual(3, replicatedDeltas.Count);
                Assert.AreEqual((byte)0, replicatedDeltas[2].DirectSightBitmask);

                // Applying replicated delta directly onto a remote client reproduces exact bitmask without local LoS
                sim.Context.SituationalUIModule.FovProjector.ApplyReplicatedDirectSightBitmask(replicatedDeltas[1]);
                Assert.AreEqual((byte)(DirectSightBitmaskReplicationState.Player1Bit | DirectSightBitmaskReplicationState.Player2Bit),
                    sim.Context.SituationalUIModule.FovProjector.GetDirectSightBitmask(guardA.Controller.AgentId));

                OperativeSightPose none = OperativeSightPose.Inactive;
                sim.Context.SituationalUIModule.FovProjector.SyncPooledMinimapMarkersForTeamDirectSight(
                    in none, in none, p1Eye, zoom, currentTimeSeconds: 10.4, markers);
                Assert.IsTrue(FindMarker(markers, guardA.Controller.AgentId) != null, "Remote peer must render enemy from replicated DirectSightBitmask.");
            }
        }

        private static PooledMinimapMarker FindMarker(List<PooledMinimapMarker> markers, Core.Identifiers.SimEntityId id)
        {
            for (int i = 0; i < markers.Count; i++)
            {
                if (markers[i].TargetEntityId == id)
                {
                    return markers[i];
                }
            }
            return null;
        }
    }
}
