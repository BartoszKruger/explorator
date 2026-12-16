using System;
using System.IO;
using Explorator.Bootstrap;
using Explorator.Config;
using Explorator.Core.Authority;
using Explorator.Core.Enums;
using Explorator.Core.Identifiers;
using Explorator.MechanicGym;
using Explorator.Modules.LocationalInjury;
using Explorator.Modules.LocomotionAndTraversal;
using NUnit.Framework;
using UnityEngine;

namespace Explorator.Tests.EditMode
{
    public sealed class EdgeSlideOffAndCoopControlsTests
    {
        private static string BalanceJsonPath =>
            Path.Combine(Application.streamingAssetsPath, GameBalanceConfigProvider.DefaultRelativeJsonPath);

        /// <summary>
        /// Deterministic probe backend simulating a sharp 90-degree block corner at y = 2.5m.
        /// While the capsule center is wedged on the unwalkable corner lip (z in [-0.15, 0.15]),
        /// CheckGround returns false (unwalkable bevel) and MoveAndSlideCapsule stalls vertically
        /// while reporting outward corner normal (0, 0, -1). Once slid outward past z &lt; -0.15,
        /// the capsule drops unobstructed to ground at y = 0.
        /// </summary>
        private sealed class SharpCornerLipProbeBackend : ITraversalProbeBackend
        {
            private const float BlockTopY = 2.5f;

            public bool IsPathClear(Vector3 capsuleBottom, Vector3 capsuleTop, float radius, Vector3 direction, float maxDistance) => true;

            public bool CheckGround(Vector3 origin, float maxDistance, out Vector3 groundPoint, out Vector3 groundNormal, out SurfaceAcousticType surfaceType)
            {
                // Solid walkable top deck ONLY for z >= 0.15 (inside perimeter foot support)
                if (origin.z >= 0.15f && origin.y >= BlockTopY - 0.1f && origin.y - maxDistance <= BlockTopY + 0.05f)
                {
                    groundPoint = new Vector3(origin.x, BlockTopY, origin.z);
                    groundNormal = Vector3.up;
                    surfaceType = SurfaceAcousticType.Hard;
                    return true;
                }

                // Ground floor at y = 0
                if (origin.y >= -0.1f && origin.y - maxDistance <= 0.05f)
                {
                    groundPoint = new Vector3(origin.x, 0f, origin.z);
                    groundNormal = Vector3.up;
                    surfaceType = SurfaceAcousticType.Hard;
                    return true;
                }

                groundPoint = origin;
                groundNormal = Vector3.up;
                surfaceType = SurfaceAcousticType.Default;
                return false;
            }

            public bool ValidateGeometrySurface(Vector3 origin, Vector3 direction, float maxDistance, out Vector3 hitPoint, out Vector3 hitNormal)
            {
                hitPoint = origin;
                hitNormal = Vector3.up;
                return false;
            }

            public bool TryDetectHighWallMantle(
                Vector3 actorPosition, Vector3 forwardDirection, float capsuleRadius, float standingHeight, float crouchHeight,
                float skinWidth, float minClimbHeight, float maxClimbHeight, float forwardProbeDistance, float landingForwardInset,
                out HighWallMantleCandidate candidate)
            {
                candidate = default;
                return false;
            }

            public bool IsCapsuleClear(Vector3 basePosition, float capsuleRadius, float capsuleHeight, float skinWidth) => true;

            public SweptCapsuleMoveResult MoveAndSlideCapsule(
                Vector3 startPosition, Vector3 displacement, Vector3 currentVelocity,
                float capsuleRadius, float capsuleHeight, float skinWidth, int maxIterations, float maxSlopeAngleDegrees)
            {
                // Simulate sharp 90-degree corner lip trapping vertical fall when z in [-0.15, 0.15] at y ~= BlockTopY
                bool wedgedOnSharpCorner = startPosition.z > -0.15f && startPosition.z < 0.15f
                    && startPosition.y >= BlockTopY - 0.08f && startPosition.y <= BlockTopY + 0.12f
                    && displacement.y < 0f;

                if (wedgedOnSharpCorner)
                {
                    // Vertical motion is snagged by the bevel; outward normal points along -Z (Vector3.back)
                    Vector3 stalledPos = new Vector3(startPosition.x + displacement.x, BlockTopY, startPosition.z);
                    Vector3 stalledVel = new Vector3(currentVelocity.x, 0f, currentVelocity.z);
                    return new SweptCapsuleMoveResult(
                        stalledPos,
                        stalledVel,
                        hitWall: true,
                        hitGround: false,
                        hitCeiling: false,
                        lastWallNormal: Vector3.back,
                        groundNormal: Vector3.up,
                        groundSurface: SurfaceAcousticType.Hard);
                }

                Vector3 nextPos = startPosition + displacement;
                Vector3 nextVel = currentVelocity;
                bool hitGround = false;

                if (nextPos.z >= 0.15f && startPosition.y >= BlockTopY - 0.05f && nextPos.y <= BlockTopY)
                {
                    nextPos.y = BlockTopY;
                    if (nextVel.y < 0f) nextVel.y = 0f;
                    hitGround = true;
                }
                else if (nextPos.y <= 0f)
                {
                    nextPos.y = 0f;
                    if (nextVel.y < 0f) nextVel.y = 0f;
                    hitGround = true;
                }

                return new SweptCapsuleMoveResult(
                    nextPos,
                    nextVel,
                    hitWall: false,
                    hitGround: hitGround,
                    hitCeiling: false,
                    lastWallNormal: Vector3.zero,
                    groundNormal: Vector3.up,
                    groundSurface: SurfaceAcousticType.Hard);
            }

            public Vector3 ResolveCapsuleDepenetration(Vector3 candidatePosition, float capsuleRadius, float capsuleHeight, float skinWidth) => candidatePosition;
        }

        [Test]
        public void AirborneEdgeHover_ResolvesOutwardSlideOffAndDropsCleanlyToGround()
        {
            var probe = new SharpCornerLipProbeBackend();
            using (var sim = new MechanicGymSimulationController(GameSessionMode.SinglePlayer, BalanceJsonPath, customTraversalProbeBackend: probe))
            {
                TacticalCharacterHsmController hsm = sim.Player1.HsmController;
                // Place player right on the unwalkable sharp 90-degree corner lip at y = 2.5m, z = 0.0m
                hsm.ResetToGroundedAt(new Vector3(0f, 2.5f, 0f));

                var idle = new LocomotionInputSnapshot(Vector2.zero, Vector3.forward, MovementStance.Standing, false, false, false, false, LeanDirection.None);
                // First tick transitions from Grounded -> Airborne/Falling because z=0.0 has no walkable support
                sim.TickGym(0.02f, in idle);
                Assert.AreEqual(CharacterRootState.Airborne, hsm.CurrentRootState);
                Assert.AreEqual(CharacterSubState.Falling, hsm.CurrentSubState);

                // Tick 2.0 seconds: the 0.15s anti-stuck failsafe MUST push the capsule outward off the corner lip
                // so the player slides cleanly off and lands on the floor at y = 0 (zero infinite levitation!)
                for (int i = 0; i < 100; i++)
                {
                    sim.TickGym(0.02f, in idle);
                }

                Assert.IsTrue(hsm.EdgeSlideOffResolutionsCount >= 1, "Anti-stuck Airborne/Falling failsafe must resolve corner-lip wedging.");
                Assert.AreEqual(CharacterRootState.Grounded, hsm.CurrentRootState, "Player must land cleanly on ground after sliding off corner edge.");
                Assert.IsTrue(hsm.Position.y <= 0.05f, $"Player must drop cleanly to floor (y=0) instead of hovering at y={hsm.Position.y:F2}m.");
            }
        }

        [Test]
        public void FootPerimeterSupport_KeepsCharacterGroundedOnWalkableBlockEdge()
        {
            var probe = new SharpCornerLipProbeBackend();
            using (var sim = new MechanicGymSimulationController(GameSessionMode.SinglePlayer, BalanceJsonPath, customTraversalProbeBackend: probe))
            {
                TacticalCharacterHsmController hsm = sim.Player1.HsmController;
                hsm.ResetToGroundedAt(new Vector3(0f, 2.5f, 0.5f));

                var walkToPerimeter = new LocomotionInputSnapshot(new Vector2(0f, -0.3f), Vector3.forward, MovementStance.Standing, false, false, false, false, LeanDirection.None);
                // Step slightly toward edge while staying within walkable perimeter support (z >= 0.15)
                for (int i = 0; i < 6; i++)
                {
                    sim.TickGym(0.02f, in walkToPerimeter);
                }

                Assert.AreEqual(CharacterRootState.Grounded, hsm.CurrentRootState, "Valid flat walkable perimeter support must keep character Grounded.");
                Assert.AreEqual(2.5f, hsm.Position.y, 0.05f);
            }
        }

        [Test]
        public void CoopActiveOperativeSwitch_TogglesP1AndP2WhileKeepingPartnerParked()
        {
            using (var sim = new MechanicGymSimulationController(GameSessionMode.TwoPlayerCoop, BalanceJsonPath))
            {
                Assert.AreEqual(PlayerSlotId.Player1, sim.ActiveControlledPlayerSlot);
                Assert.AreSame(sim.Player1, sim.ActiveControlledPlayer);
                Assert.AreSame(sim.Player2, sim.InactivePartnerPlayer);

                Vector3 p1Start = sim.Player1.HsmController.Position;
                Vector3 p2Start = sim.Player2.HsmController.Position;

                // Switch active control to Player 2 (simulates [Tab])
                bool switched = sim.ToggleActiveControlledPlayer();
                Assert.IsTrue(switched);
                Assert.AreEqual(PlayerSlotId.Player2, sim.ActiveControlledPlayerSlot);
                Assert.AreSame(sim.Player2, sim.ActiveControlledPlayer);

                var moveForward = new LocomotionInputSnapshot(Vector2.up, Vector3.forward, MovementStance.Standing, false, false, false, false, LeanDirection.None);
                for (int i = 0; i < 30; i++)
                {
                    sim.TickGymForActivePlayer(0.02f, in moveForward);
                }

                float p1Moved = Vector3.Distance(p1Start, sim.Player1.HsmController.Position);
                float p2Moved = Vector3.Distance(p2Start, sim.Player2.HsmController.Position);
                Assert.IsTrue(p1Moved < 0.02f, "Inactive Player 1 must stay safely parked when Player 2 is controlled.");
                Assert.IsTrue(p2Moved > 1.0f, "Active Player 2 must respond smoothly to movement input after [Tab] switch.");
                Assert.AreEqual(CharacterRootState.Grounded, sim.Player1.HsmController.CurrentRootState);
                Assert.AreEqual(CharacterSubState.Idle, sim.Player1.HsmController.CurrentSubState);

                // Switch back to Player 1
                Assert.IsTrue(sim.ToggleActiveControlledPlayer());
                Assert.AreEqual(PlayerSlotId.Player1, sim.ActiveControlledPlayerSlot);
            }
        }

        [Test]
        public void CombatFirstAid_BehindCover_SoloAndCoopMedicalAssistWorkEndToEnd()
        {
            using (var sim = new MechanicGymSimulationController(GameSessionMode.TwoPlayerCoop, BalanceJsonPath))
            {
                // Teleport both operatives to Station 4 (Locational Injury & Combat First Aid)
                sim.TeleportPlayersToStation(GymStationId.Station4_LocationalInjuryAndFirstAid);

                // Find Station 4 safe cover block position from blueprint (S4_SafeCoverBlock)
                Vector3 coverSidePos = sim.Player1.HsmController.Position;
                for (int i = 0; i < sim.Blueprint.CoverNodes.Count; i++)
                {
                    if (sim.Blueprint.CoverNodes[i].Station == GymStationId.Station4_LocationalInjuryAndFirstAid)
                    {
                        var c = sim.Blueprint.CoverNodes[i];
                        coverSidePos = c.Position + c.Normal * 0.45f;
                        break;
                    }
                }

                sim.Player1.HsmController.ResetToGroundedAt(coverSidePos);
                sim.Player2.HsmController.ResetToGroundedAt(coverSidePos + new Vector3(0.6f, 0f, 0f));

                // Apply Lower Limb injury to Player 1 (GDO Section 3)
                Assert.IsTrue(sim.ExecuteTrigger(GymTriggerActionType.ApplyLowerLimbInjury, GymStationId.Station4_LocationalInjuryAndFirstAid, sim.Player1));
                Assert.AreEqual(LimbInjurySeverity.Impaired, sim.Player1.InjuryController.LowerLimbSeverity);

                // Attach Player 1 to safe cover ([C])
                var attachCover = new LocomotionInputSnapshot(Vector2.zero, Vector3.forward, MovementStance.Crouching, false, false, coverTogglePressed: true, false, LeanDirection.None);
                sim.TickGymForActivePlayer(0.02f, in attachCover);
                Assert.IsTrue(sim.Player1.HsmController.IsInSafeCover, "Player 1 must be safely attached to cover before First Aid.");

                // Start solo Combat First Aid ([F])
                var pressF = new LocomotionInputSnapshot(Vector2.zero, Vector3.forward, MovementStance.Crouching, false, false, false, false, LeanDirection.None, firstAidTogglePressed: true);
                sim.TickGymForActivePlayer(0.02f, in pressF);
                Assert.IsTrue(sim.Context.InjuryModule.FirstAidCoordinator.IsFirstAidActive(sim.Player1.EntityId), "[F] must initiate Combat First Aid behind cover.");

                // Switch to Player 2 ([Tab]) and press [F] to provide accelerated 2P Co-op Medical Support!
                Assert.IsTrue(sim.ToggleActiveControlledPlayer());
                bool assisted = sim.TryTriggerCoopMedicalAssistFromActivePlayer();
                Assert.IsTrue(assisted, "[F] while controlling Player 2 near injured Player 1 behind cover must activate Co-op Medical Support.");

                Assert.IsTrue(sim.Context.InjuryModule.FirstAidCoordinator.TryGetActiveSession(sim.Player1.EntityId, out FirstAidReplicationState aidState));
                Assert.AreEqual(FirstAidMode.CoopPartnerAssisted, aidState.Mode);

                // Advance until First Aid completes (P1 stays parked in First Aid uninterrupted while P2 assists)
                var idle = new LocomotionInputSnapshot(Vector2.zero, Vector3.forward, MovementStance.Crouching, false, false, false, false, LeanDirection.None);
                float maxAidWait = sim.Context.ConfigProvider.Current.LocationalInjury.SelfFirstAidDurationSeconds + 1f;
                int steps = (int)Math.Ceiling(maxAidWait / 0.05f);
                for (int i = 0; i < steps; i++)
                {
                    sim.TickGymForActivePlayer(0.05f, in idle);
                    if (sim.Player1.InjuryController.LowerLimbSeverity == LimbInjurySeverity.Intact)
                    {
                        break;
                    }
                }

                Assert.AreEqual(LimbInjurySeverity.Intact, sim.Player1.InjuryController.LowerLimbSeverity, "Completed Combat First Aid must fully restore Lower Limb.");
                Assert.IsTrue(sim.Player1.GetCurrentMechanicalProfile().AllowedCapabilities.HasFlag(MechanicalCapabilityFlags.Sprint));
                Assert.IsTrue(sim.Player1.GetCurrentMechanicalProfile().AllowedCapabilities.HasFlag(MechanicalCapabilityFlags.ObstacleJump));
            }
        }

        [Test]
        public void ControlsReferenceDocumentation_ExistsAndCoversAllRequiredBindings()
        {
            string projectRoot = Path.GetFullPath(Path.Combine(Application.streamingAssetsPath, "..", ".."));
            string docPath = Path.Combine(projectRoot, "CONTROLS_REFERENCE.md");
            Assert.IsTrue(File.Exists(docPath), $"CONTROLS_REFERENCE.md must exist at project root: {docPath}");

            string content = File.ReadAllText(docPath);
            Assert.IsTrue(content.Contains("`Tab`"), "CONTROLS_REFERENCE.md must document [Tab] P1/P2 operative switching.");
            Assert.IsTrue(content.Contains("`F`"), "CONTROLS_REFERENCE.md must document [F] Combat First Aid & 2P Medical Support.");
            Assert.IsTrue(content.Contains("`H`"), "CONTROLS_REFERENCE.md must document [H] In-Game Controls Reference Overlay.");
            Assert.IsTrue(content.Contains("`B`"), "CONTROLS_REFERENCE.md must document [B] 2P Co-op Vertical Boost.");
            Assert.IsTrue(content.Contains("`Esc`"), "CONTROLS_REFERENCE.md must document [Esc] cursor lock toggle.");
            Assert.IsTrue(content.Contains("`MMB`"), "CONTROLS_REFERENCE.md must document [T]/[MMB] Manual Target Tagging.");
            Assert.IsTrue(content.Contains("LedgeTopEdgeMount"), "CONTROLS_REFERENCE.md must document Ctrl vertical ledge descent.");
        }
    }
}
