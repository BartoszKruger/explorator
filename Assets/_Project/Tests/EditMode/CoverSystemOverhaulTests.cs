using System;
using System.IO;
using Explorator.CharacterVisuals;
using Explorator.Config;
using Explorator.Core.Authority;
using Explorator.Core.Enums;
using Explorator.MechanicGym;
using Explorator.Modules.AISocialNetwork;
using Explorator.Modules.LocomotionAndTraversal;
using NUnit.Framework;
using UnityEngine;

namespace Explorator.Tests.EditMode
{
    public sealed class CoverSystemOverhaulTests
    {
        private static string BalanceJsonPath =>
            Path.Combine(Application.streamingAssetsPath, GameBalanceConfigProvider.DefaultRelativeJsonPath);

        private sealed class ExtraLowCoverBarrierLosBackend : IAIVisionLosBackend
        {
            private const float ExtraLowCoverTopY = 0.75f;

            public bool HasLineOfSight(Vector3 eyePosition, Vector3 targetPosition)
            {
                // Blocks guard vision for concealed targets strictly below 0.75m cover lip;
                // exposes targets peeking above 0.75m!
                return targetPosition.y >= ExtraLowCoverTopY;
            }
        }

        [Test]
        public void SteppedCoverWall_DynamicallyAdaptsHeight_ZeroHeadProtrusion_AndConcealsFromAI()
        {
            var losBackend = new ExtraLowCoverBarrierLosBackend();
            using (var sim = new MechanicGymSimulationController(GameSessionMode.SinglePlayer, BalanceJsonPath, customVisionBackend: losBackend))
            {
                LocomotionAndTraversalConfig cfg = sim.Context.ConfigProvider.Current.LocomotionAndTraversal;
                Vector3 s3Origin = new Vector3(145f, 0f, 0f);
                // Start at the High Cover (2.0m) left end of Station 3's Continuous Stepped Cover Wall
                Vector3 highStartPos = s3Origin + new Vector3(-10f, 0f, -8.2f);
                sim.Player1.HsmController.ResetToGroundedAt(highStartPos);

                // 1. Attach to High Cover (2.0m >= HighCoverMinHeight 1.55m) -> upright CoverHighStand!
                var attachCover = new LocomotionInputSnapshot(Vector2.zero, Vector3.forward, MovementStance.Standing, false, false, coverTogglePressed: true, false, LeanDirection.None);
                sim.TickGym(0.02f, in attachCover);

                Assert.AreEqual(CharacterRootState.Cover, sim.Player1.HsmController.CurrentRootState);
                Assert.AreEqual(CharacterSubState.CoverHighStand, sim.Player1.HsmController.CurrentSubState);
                Assert.AreEqual(CoverAttachmentState.HighCover, sim.Player1.CoverController.AttachmentState);
                Assert.AreEqual(cfg.CapsuleHeight, sim.Player1.CoverController.CurrentCompressedHeightMeters, 0.05f);

                // 2. Hold D (Right) to move continuously along High (2.0m) -> Low (1.0m) -> Extra-Low (0.75m) stepped cover!
                var moveRightInCover = new LocomotionInputSnapshot(Vector2.right, Vector3.forward, MovementStance.Standing, false, false, false, false, LeanDirection.None);
                bool observedLow1m = false;
                for (int i = 0; i < 320; i++)
                {
                    sim.TickGym(0.02f, in moveRightInCover);
                    if (sim.Player1.CoverController.CurrentLocalCoverHeightMeters > 0.9f && sim.Player1.CoverController.CurrentLocalCoverHeightMeters < 1.15f)
                    {
                        observedLow1m = true;
                    }
                }

                Assert.IsTrue(observedLow1m, "Player must smoothly traverse the 1.0m Low Cover middle section.");
                Assert.AreEqual(CoverAttachmentState.LowCover, sim.Player1.CoverController.AttachmentState);
                Assert.AreEqual(CharacterSubState.CoverLowCrouch, sim.Player1.HsmController.CurrentSubState);
                Assert.AreEqual(0.75f, sim.Player1.CoverController.CurrentLocalCoverHeightMeters, 0.05f,
                    "Player must transition seamlessly onto the 0.75m Extra-Low stepped cover section.");

                // Verify ZERO head protrusion: compressed height & AI visual anchor strictly <= 0.75 - CoverHeadSafetyMargin!
                float maxAllowedHeadY = 0.75f - cfg.CoverHeadSafetyMargin + 0.01f;
                Assert.IsTrue(sim.Player1.CoverController.CurrentCompressedHeightMeters <= maxAllowedHeadY,
                    $"Compressed height ({sim.Player1.CoverController.CurrentCompressedHeightMeters:F2}m) must stay <= coverTopY - safetyMargin ({maxAllowedHeadY:F2}m).");
                Assert.IsTrue(sim.Player1.HsmController.CurrentCapsuleHeight <= maxAllowedHeadY);
                Assert.IsTrue(sim.Player1.HsmController.VisualPerceptionTargetPosition.y <= maxAllowedHeadY,
                    "AI visibility anchor must stay strictly below the 0.75m cover lip when concealed.");

                // 3. Guard looking directly at concealed operative behind 0.75m cover MUST stay Unaware; peeking exposes!
                Assert.IsTrue(sim.TryGetAgentByLabel("S3_CorridorSentry", out ManagedGymAgent sentry));
                sentry.Controller.SetPose(sim.Player1.HsmController.Position + new Vector3(0f, 0f, 5f), Vector3.back, sentry.Spec.RoomId);

                var idleInCover = new LocomotionInputSnapshot(Vector2.zero, Vector3.forward, MovementStance.Crouching, false, false, false, false, LeanDirection.None);
                for (int i = 0; i < 30; i++) sim.TickGym(0.05f, in idleInCover);
                Assert.AreEqual(AIAlertTier.Unaware, sentry.Controller.CurrentAlertTier, "Concealed player behind 0.75m extra-low cover must NOT be spotted over cover.");

                // Actively peek over low cover (R / LeanDirection.Up) -> visual anchor rises above 0.75m!
                var peekUp = new LocomotionInputSnapshot(Vector2.zero, Vector3.forward, MovementStance.Crouching, false, false, false, false, LeanDirection.Up);
                for (int i = 0; i < 20; i++) sim.TickGym(0.05f, in peekUp);
                Assert.IsTrue(sim.Player1.HsmController.VisualPerceptionTargetPosition.y > 0.75f, "Peeking over cover must raise visibility anchor above cover top.");
            }
        }

        [Test]
        public void LateralCoverMovement_TurnsLeftAndRight_PreservesIdleFacing_ClampsEdges_AndSlowsWhenLegInjured()
        {
            using (var sim = new MechanicGymSimulationController(GameSessionMode.SinglePlayer, BalanceJsonPath))
            {
                LocomotionAndTraversalConfig cfg = sim.Context.ConfigProvider.Current.LocomotionAndTraversal;
                Vector3 s3Origin = new Vector3(145f, 0f, 0f);
                // Attach to Station 3 isolated cover block S3_CoverLow_1 (x in [135.6..138.4], z = -2.7)
                Vector3 blockCenter = s3Origin + new Vector3(-8f, 0f, -2.7f);
                sim.Player1.HsmController.ResetToGroundedAt(blockCenter);

                var attach = new LocomotionInputSnapshot(Vector2.zero, Vector3.forward, MovementStance.Crouching, false, false, coverTogglePressed: true, false, LeanDirection.None);
                sim.TickGym(0.02f, in attach);
                Assert.AreEqual(CharacterRootState.Cover, sim.Player1.HsmController.CurrentRootState);

                // Hold A (Left) -> turns Left and stops cleanly at [sMin = coverEdgeSafeInset] (never slides off end!)
                var moveLeft = new LocomotionInputSnapshot(Vector2.left, Vector3.forward, MovementStance.Crouching, false, false, false, false, LeanDirection.None);
                for (int i = 0; i < 100; i++) sim.TickGym(0.02f, in moveLeft);

                Assert.AreEqual(CoverFacingDirection.Left, sim.Player1.CoverController.CurrentCoverFacing);
                float leftWallEndX = (s3Origin.x - 9.4f);
                float minAllowedX = leftWallEndX + cfg.CoverEdgeSafeInset - 0.02f;
                Assert.IsTrue(sim.Player1.HsmController.Position.x >= minAllowedX,
                    $"Character must stop cleanly at coverEdgeSafeInset ({minAllowedX:F2}), got x={sim.Player1.HsmController.Position.x:F2}.");

                // Release input (Idle) -> preserves Left facing!
                var idle = new LocomotionInputSnapshot(Vector2.zero, Vector3.forward, MovementStance.Crouching, false, false, false, false, LeanDirection.None);
                for (int i = 0; i < 10; i++) sim.TickGym(0.02f, in idle);
                Assert.AreEqual(CoverFacingDirection.Left, sim.Player1.CoverController.CurrentCoverFacing, "Idle in cover must preserve Left facing.");

                // Hold D (Right) -> flips smoothly to Right facing and measure healthy lateral displacement
                float xBeforeHealthy = sim.Player1.HsmController.Position.x;
                var moveRight = new LocomotionInputSnapshot(Vector2.right, Vector3.forward, MovementStance.Crouching, false, false, false, false, LeanDirection.None);
                for (int i = 0; i < 15; i++) sim.TickGym(0.02f, in moveRight);
                float healthyDeltaX = sim.Player1.HsmController.Position.x - xBeforeHealthy;
                Assert.AreEqual(CoverFacingDirection.Right, sim.Player1.CoverController.CurrentCoverFacing);
                Assert.IsTrue(healthyDeltaX > 0.35f);

                // Apply Lower Limb injury -> lateral cover movement speed slows cleanly (GDO Section 3)
                sim.ExecuteTrigger(GymTriggerActionType.ApplyLowerLimbInjury, GymStationId.Station4_LocationalInjuryAndFirstAid, sim.Player1);
                float xBeforeInjured = sim.Player1.HsmController.Position.x;
                for (int i = 0; i < 15; i++) sim.TickGym(0.02f, in moveRight);
                float injuredDeltaX = sim.Player1.HsmController.Position.x - xBeforeInjured;
                Assert.IsTrue(injuredDeltaX > 0.05f && injuredDeltaX < healthyDeltaX * 0.75f,
                    $"Lower Limb injury must slow lateral cover speed (injured={injuredDeltaX:F2}m vs healthy={healthyDeltaX:F2}m).");
            }
        }

        [Test]
        public void CameraDirectedCoverToCover_HighlightsTarget_MovesAutomaticallyOnSpace_EmitsNoise_AndRespectsLegInjury()
        {
            using (var sim = new MechanicGymSimulationController(GameSessionMode.TwoPlayerCoop, BalanceJsonPath))
            {
                LocomotionAndTraversalConfig cfg = sim.Context.ConfigProvider.Current.LocomotionAndTraversal;
                Vector3 s3Origin = new Vector3(145f, 0f, 0f);

                // Attach Player 1 to S3_CoverLow_1 (3001 at -8, -2.7) and aim OTS camera directly toward S3_CoverHigh_2 (3002 at -3.4, -2.7)
                Vector3 startCoverPos = s3Origin + new Vector3(-8f, 0f, -2.7f);
                sim.Player1.HsmController.ResetToGroundedAt(startCoverPos);

                var attach = new LocomotionInputSnapshot(Vector2.zero, Vector3.right, MovementStance.Crouching, false, false, coverTogglePressed: true, false, LeanDirection.None, aimYawDegrees: 90f, aimPitchDegrees: 0f);
                sim.TickGym(0.02f, in attach);
                Assert.AreEqual(CoverAttachmentState.LowCover, sim.Player1.CoverController.AttachmentState);

                // Aim camera right (+X, yaw=90°) toward S3_CoverHigh_2 -> highlights destination cover target!
                var aimAtNextCover = new LocomotionInputSnapshot(Vector2.zero, Vector3.right, MovementStance.Crouching, false, false, false, false, LeanDirection.None, aimYawDegrees: 90f, aimPitchDegrees: 0f);
                sim.TickGym(0.02f, in aimAtNextCover);
                Assert.IsTrue(sim.Player1.CoverController.HasCameraCoverTarget, "Aiming OTS camera at adjacent cover within maxCoverToCoverRange must highlight target.");
                Assert.AreEqual(3002, sim.Player1.CoverController.ActiveCameraCoverTarget.TargetNodeId.Value);

                // Press [Space] -> initiates automatic CoverToCoverMove & emits CoverToCoverNoiseRadius!
                var pressSpace = new LocomotionInputSnapshot(Vector2.zero, Vector3.right, MovementStance.Crouching, false, false, false, false, LeanDirection.None, jumpPressed: true, aimYawDegrees: 90f, aimPitchDegrees: 0f);
                sim.TickGym(0.02f, in pressSpace);
                Assert.AreEqual(CharacterSubState.CoverToCoverMove, sim.Player1.HsmController.CurrentSubState);
                Assert.IsTrue(sim.Player1.CoverController.IsTransitioningBetweenCover);
                Assert.AreEqual(cfg.CoverToCoverNoiseRadius, sim.Player1.HsmController.LastEmittedNoiseRadius, 0.05f);

                // Verify 2P Co-op replication captures CoverToCoverMove & CoverFacing cleanly
                TraversalReplicationState rep = sim.Player1.HsmController.CaptureAuthoritativeState(sim.Context.Authority.CurrentSimulationTick);
                Assert.AreEqual(CharacterSubState.CoverToCoverMove, rep.SubState);

                // Tick until automatic arrival -> auto-attaches to High Cover (3002) as CoverHighStand without second button press!
                int healthyTicks = 0;
                for (int i = 0; i < 150; i++)
                {
                    sim.TickGym(0.02f, in aimAtNextCover);
                    healthyTicks++;
                    if (!sim.Player1.CoverController.IsTransitioningBetweenCover) break;
                }

                Assert.IsFalse(sim.Player1.CoverController.IsTransitioningBetweenCover);
                Assert.AreEqual(3002, sim.Player1.CoverController.AttachedNodeId.Value);
                Assert.AreEqual(CharacterSubState.CoverHighStand, sim.Player1.HsmController.CurrentSubState,
                    "Destination High Cover must automatically switch operative into CoverHighStand.");

                // Now inflict Lower Limb injury and transfer back from 3002 -> 3001 (yaw=270°): MUST be slower (more ticks)!
                sim.ExecuteTrigger(GymTriggerActionType.ApplyLowerLimbInjury, GymStationId.Station4_LocationalInjuryAndFirstAid, sim.Player1);
                var aimBack = new LocomotionInputSnapshot(Vector2.zero, Vector3.left, MovementStance.Standing, false, false, false, false, LeanDirection.None, aimYawDegrees: 270f, aimPitchDegrees: 0f);
                sim.TickGym(0.02f, in aimBack);
                Assert.IsTrue(sim.Player1.CoverController.HasCameraCoverTarget);

                var pressSpaceBack = new LocomotionInputSnapshot(Vector2.zero, Vector3.left, MovementStance.Standing, false, false, false, false, LeanDirection.None, jumpPressed: true, aimYawDegrees: 270f, aimPitchDegrees: 0f);
                sim.TickGym(0.02f, in pressSpaceBack);
                int injuredTicks = 0;
                for (int i = 0; i < 250; i++)
                {
                    sim.TickGym(0.02f, in aimBack);
                    injuredTicks++;
                    if (!sim.Player1.CoverController.IsTransitioningBetweenCover) break;
                }
                Assert.IsFalse(sim.Player1.CoverController.IsTransitioningBetweenCover);
                Assert.IsTrue(injuredTicks > healthyTicks, $"Lower Limb injury must slow Cover-to-Cover transition (injured={injuredTicks} ticks vs healthy={healthyTicks} ticks).");
            }
        }

        [Test]
        public void ArticulatedRigCoverCompression_Station3Geometry_AndControlsDocs_Verified()
        {
            // 1. Articulated humanoid rig dynamically compresses pelvis & spine pitch for 0.75m extra-low cover vs 2.0m high cover
            var palette = new HumanoidRigMaterialPalette();
            ArticulatedHumanoidRig rig = ArticulatedHumanoidRig.Create("CoverTestRig", HumanoidVisualRole.Player1, palette);
            var animator = new HumanoidProceduralAnimator(rig);

            var highCoverInput = new HumanoidAnimationInput
            {
                WorldPosition = Vector3.zero,
                WorldRotation = Quaternion.identity,
                RootState = CharacterRootState.Cover,
                SubState = CharacterSubState.CoverHighStand,
                CoverState = CoverAttachmentState.HighCover,
                CoverFacing = CoverFacingDirection.Right,
                CoverCompressedHeightMeters = 1.80f,
                CoverNormal = Vector3.back,
                VitalState = AgentVitalState.Active,
                IsPlayerCharacter = true
            };
            animator.Evaluate(in highCoverInput, 0.02f);
            float highPelvisY = animator.CurrentPelvisLocalY;

            var extraLowInput = highCoverInput;
            extraLowInput.SubState = CharacterSubState.CoverLowCrouch;
            extraLowInput.CoverState = CoverAttachmentState.LowCover;
            extraLowInput.CoverFacing = CoverFacingDirection.Left;
            extraLowInput.CoverCompressedHeightMeters = 0.63f;
            extraLowInput.CoverLateralSpeed = 1.5f;
            animator.Evaluate(in extraLowInput, 0.05f);
            Assert.IsTrue(animator.CurrentPelvisLocalY < highPelvisY - 0.45f,
                $"Extra-low cover must compress pelvis deeply (low={animator.CurrentPelvisLocalY:F2} vs high={highPelvisY:F2}).");
            Assert.IsTrue(animator.CurrentSpinePitchDegrees > 35f, "Extra-low cover must compress spine forward so head never protrudes.");

            // 2. Station 3 blueprint contains Continuous Stepped Cover Wall (High / Low / ExtraLow)
            var bp = MechanicGymLayoutBlueprint.BuildDefault();
            bool hasSteppedHigh = false, hasSteppedLow = false, hasSteppedExtraLow = false;
            for (int i = 0; i < bp.GeometryBlocks.Count; i++)
            {
                if (bp.GeometryBlocks[i].Name == "S3_SteppedCover_High") hasSteppedHigh = true;
                if (bp.GeometryBlocks[i].Name == "S3_SteppedCover_Low") hasSteppedLow = true;
                if (bp.GeometryBlocks[i].Name == "S3_SteppedCover_ExtraLow") hasSteppedExtraLow = true;
            }
            Assert.IsTrue(hasSteppedHigh && hasSteppedLow && hasSteppedExtraLow, "Station 3 must contain the 2.0m -> 1.0m -> 0.75m stepped cover wall.");

            // 3. CONTROLS_REFERENCE.md documents dynamic cover height, A/D lateral movement, and [Space]/[V] camera cover-to-cover
            string projectRoot = Path.GetFullPath(Path.Combine(Application.streamingAssetsPath, "..", ".."));
            string docContent = File.ReadAllText(Path.Combine(projectRoot, "CONTROLS_REFERENCE.md"));
            Assert.IsTrue(docContent.Contains("CoverToCoverMove"), "CONTROLS_REFERENCE.md must document CoverToCoverMove.");
            Assert.IsTrue(docContent.Contains("Dynamic Cover Height Matching"), "CONTROLS_REFERENCE.md must document Dynamic Cover Height Matching.");
        }
    }
}
