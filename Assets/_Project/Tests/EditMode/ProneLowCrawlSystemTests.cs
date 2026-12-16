using System;
using System.IO;
using Explorator.CharacterVisuals;
using Explorator.Config;
using Explorator.Core.Authority;
using Explorator.Core.Enums;
using Explorator.MechanicGym;
using Explorator.Modules.AISocialNetwork;
using Explorator.Modules.LocationalInjury;
using Explorator.Modules.LocomotionAndTraversal;
using NUnit.Framework;
using UnityEngine;

namespace Explorator.Tests.EditMode
{
    public sealed class ProneLowCrawlSystemTests
    {
        private static string BalanceJsonPath =>
            Path.Combine(Application.streamingAssetsPath, GameBalanceConfigProvider.DefaultRelativeJsonPath);

        /// <summary>
        /// Deterministic backend simulating the Station 1 Low-Clearance Crawl Underpass:
        /// Solid overhead beam spanning z in [1.0, 4.0] with bottom clearance at y = 0.85m.
        /// Standing (1.8m) and Crouching (1.2m) collide with the beam and fail overhead clearance,
        /// while Prone (0.55m) crawls cleanly underneath!
        /// </summary>
        private sealed class LowUnderpassProbeBackend : IOverheadClearanceProbeBackend
        {
            private const float BeamMinZ = 1.0f;
            private const float BeamMaxZ = 4.0f;
            private const float BeamBottomY = 0.85f;

            public bool CheckOverheadClearance(Vector3 feetPosition, float capsuleRadius, float targetHeight, float skinWidth)
            {
                bool underBeam = feetPosition.z >= BeamMinZ - capsuleRadius && feetPosition.z <= BeamMaxZ + capsuleRadius;
                if (underBeam && targetHeight > BeamBottomY - 0.02f)
                {
                    return false;
                }
                return true;
            }

            public bool IsPathClear(Vector3 capsuleBottom, Vector3 capsuleTop, float radius, Vector3 direction, float maxDistance) => true;

            public bool CheckGround(Vector3 origin, float maxDistance, out Vector3 groundPoint, out Vector3 groundNormal, out SurfaceAcousticType surfaceType)
            {
                groundPoint = new Vector3(origin.x, 0f, origin.z);
                groundNormal = Vector3.up;
                surfaceType = SurfaceAcousticType.Hard;
                return true;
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

            public SweptCapsuleMoveResult MoveAndSlideCapsule(
                Vector3 startPosition, Vector3 displacement, Vector3 currentVelocity,
                float capsuleRadius, float capsuleHeight, float skinWidth, int maxIterations, float maxSlopeAngleDegrees)
            {
                Vector3 nextPos = startPosition + displacement;
                // Block entering underpass if capsule height exceeds 0.85m clearance!
                bool enteringBeam = nextPos.z >= BeamMinZ - capsuleRadius && nextPos.z <= BeamMaxZ + capsuleRadius;
                if (enteringBeam && capsuleHeight > BeamBottomY - 0.02f)
                {
                    Vector3 blockedPos = startPosition;
                    if (startPosition.z < BeamMinZ - capsuleRadius)
                    {
                        blockedPos.z = BeamMinZ - capsuleRadius - 0.01f;
                    }
                    return new SweptCapsuleMoveResult(
                        blockedPos,
                        Vector3.zero,
                        hitWall: true,
                        hitGround: true,
                        hitCeiling: false,
                        lastWallNormal: Vector3.back,
                        groundNormal: Vector3.up,
                        groundSurface: SurfaceAcousticType.Hard);
                }

                return new SweptCapsuleMoveResult(
                    new Vector3(nextPos.x, 0f, nextPos.z),
                    currentVelocity,
                    hitWall: false,
                    hitGround: true,
                    hitCeiling: false,
                    lastWallNormal: Vector3.zero,
                    groundNormal: Vector3.up,
                    groundSurface: SurfaceAcousticType.Hard);
            }

            public Vector3 ResolveCapsuleDepenetration(Vector3 candidatePosition, float capsuleRadius, float capsuleHeight, float skinWidth) => candidatePosition;
        }

        private sealed class LowBarrierVisionLosBackend : IAIVisionLosBackend
        {
            private const float BarrierHeightY = 0.80f;

            public bool HasLineOfSight(Vector3 eyePosition, Vector3 targetPosition)
            {
                // Low barrier at 0.80m blocks sightline to targets below 0.80m (e.g. Prone at 0.275m),
                // while exposing Standing (1.30m) and Crouching (0.86m) targets!
                return targetPosition.y >= BarrierHeightY;
            }
        }

        private sealed class FlatFloorCameraCollisionBackend : IOtsCameraCollisionBackend
        {
            public bool SphereCastCamera(Vector3 origin, float radius, Vector3 direction, float maxDistance, out float hitDistance)
            {
                hitDistance = maxDistance;
                return false;
            }

            public bool RaycastAim(Vector3 origin, Vector3 direction, float maxDistance, out Vector3 hitPoint, out Vector3 hitNormal)
            {
                if (direction.y < -0.5f && origin.y >= 0f)
                {
                    hitPoint = new Vector3(origin.x, 0f, origin.z);
                    hitNormal = Vector3.up;
                    return true;
                }
                hitPoint = origin + direction * maxDistance;
                hitNormal = -direction;
                return false;
            }
        }

        [Test]
        public void ProneCapsuleDownsize_CrawlsUnderLowUnderpass_AndBlocksRisingUntilClear()
        {
            var probe = new LowUnderpassProbeBackend();
            using (var sim = new MechanicGymSimulationController(GameSessionMode.TwoPlayerCoop, BalanceJsonPath, customTraversalProbeBackend: probe))
            {
                TacticalCharacterHsmController hsm = sim.Player1.HsmController;
                LocomotionAndTraversalConfig locoCfg = sim.Context.ConfigProvider.Current.LocomotionAndTraversal;
                hsm.ResetToGroundedAt(new Vector3(0f, 0f, 0f));

                // 1. Standing is blocked by the 0.85m low underpass beam at z = 1.0
                var walkStand = new LocomotionInputSnapshot(Vector2.up, Vector3.forward, MovementStance.Standing, false, false, false, false, LeanDirection.None);
                for (int i = 0; i < 40; i++) sim.TickGym(0.02f, in walkStand);
                Assert.IsTrue(hsm.Position.z < 1.0f, "Standing character must be blocked by the 0.85m low underpass.");

                // 2. Enter Prone: capsule smoothly shrinks to ProneCapsuleHeight (0.55m) & crawls underneath!
                var proneIdle = new LocomotionInputSnapshot(Vector2.zero, Vector3.forward, MovementStance.Prone, false, false, false, false, LeanDirection.None);
                for (int i = 0; i < 25; i++) sim.TickGym(0.02f, in proneIdle);

                Assert.AreEqual(MovementStance.Prone, hsm.CurrentStance);
                Assert.AreEqual(CharacterSubState.StealthProneCrawl, hsm.CurrentSubState);
                Assert.AreEqual(locoCfg.ProneCapsuleHeight, hsm.CurrentCapsuleHeight, 0.03f);
                Assert.AreEqual(locoCfg.ProneCapsuleCenterY, hsm.CurrentCapsuleCenterY, 0.03f);

                // Verify 2P Co-op replication captures MovementStance.Prone + StealthProneCrawl cleanly
                TraversalReplicationState rep = hsm.CaptureAuthoritativeState(sim.Context.Authority.CurrentSimulationTick);
                Assert.AreEqual(MovementStance.Prone, rep.Stance);
                Assert.AreEqual(CharacterSubState.StealthProneCrawl, rep.SubState);

                // Crawl directly underneath the beam to z ~= 2.5m
                var crawlForward = new LocomotionInputSnapshot(Vector2.up, Vector3.forward, MovementStance.Prone, false, false, false, false, LeanDirection.None);
                for (int i = 0; i < 160; i++) sim.TickGym(0.02f, in crawlForward);
                Assert.IsTrue(hsm.Position.z > 1.5f && hsm.Position.z < 3.8f, $"Prone operative must fit cleanly beneath 0.85m underpass (z={hsm.Position.z:F2}).");

                // 3. Mandatory Overhead Clearance Check: trying to rise to Crouch, Stand, Sprint, or Jump while underneath MUST be blocked!
                var tryStand = new LocomotionInputSnapshot(Vector2.zero, Vector3.forward, MovementStance.Standing, false, false, false, false, LeanDirection.None);
                sim.TickGym(0.02f, in tryStand);
                Assert.AreEqual(MovementStance.Prone, hsm.CurrentStance, "Overhead beam must block rising to Standing.");
                Assert.IsTrue(hsm.IsRiseBlockedByOverhead, "IsRiseBlockedByOverhead notice must trigger when ceiling blocks rising.");

                var tryJumpSprint = new LocomotionInputSnapshot(Vector2.up, Vector3.forward, MovementStance.Prone, sprintHeld: true, false, false, false, LeanDirection.None, jumpPressed: true);
                sim.TickGym(0.02f, in tryJumpSprint);
                Assert.AreEqual(MovementStance.Prone, hsm.CurrentStance, "Sprint/Jump under low beam must NOT pop through overhead geometry.");
                Assert.AreEqual(CharacterRootState.Grounded, hsm.CurrentRootState);

                // 4. Crawl completely out past z > 4.5m -> rising via Sprint/Stand now succeeds cleanly!
                for (int i = 0; i < 160; i++) sim.TickGym(0.02f, in crawlForward);
                Assert.IsTrue(hsm.Position.z > 4.5f, "Must exit far side of underpass.");

                var sprintRise = new LocomotionInputSnapshot(Vector2.up, Vector3.forward, MovementStance.Prone, sprintHeld: true, false, false, false, LeanDirection.None);
                sim.TickGym(0.02f, in sprintRise);
                Assert.AreEqual(MovementStance.Standing, hsm.CurrentStance, "Pressing Sprint in open space while Prone must rise smoothly into Standing/Sprint.");
            }
        }

        [Test]
        public void ProneAcoustics_AndInjuries_AndProneFirstAidBehindCover()
        {
            using (var sim = new MechanicGymSimulationController(GameSessionMode.SinglePlayer, BalanceJsonPath))
            {
                TacticalCharacterHsmController hsm = sim.Player1.HsmController;
                AcousticPropagationConfig acCfg = sim.Context.ConfigProvider.Current.AcousticPropagation;
                LocomotionAndTraversalConfig locoCfg = sim.Context.ConfigProvider.Current.LocomotionAndTraversal;
                LocationalInjuryConfig injCfg = sim.Context.ConfigProvider.Current.LocationalInjury;

                // 1. Stationary Prone emits ZERO noise
                var proneIdle = new LocomotionInputSnapshot(Vector2.zero, Vector3.forward, MovementStance.Prone, false, false, false, false, LeanDirection.None);
                for (int i = 0; i < 5; i++) sim.TickGym(0.02f, in proneIdle);
                Assert.AreEqual(0f, hsm.LastEmittedNoiseRadius, 0.001f);
                Assert.AreEqual(MovementAcousticProfile.Silent, hsm.LastEmittedAcousticProfile);

                // 2. Healthy Prone crawl emits ultra-low noise within [ProneNoiseRadiusMin, ProneNoiseRadiusMax]
                var proneCrawl = new LocomotionInputSnapshot(Vector2.up, Vector3.forward, MovementStance.Prone, false, false, false, false, LeanDirection.None);
                for (int i = 0; i < 20; i++) sim.TickGym(0.02f, in proneCrawl);
                float healthyCrawlSpeed = new Vector3(hsm.Velocity.x, 0f, hsm.Velocity.z).magnitude;
                float healthyCrawlNoise = hsm.LastEmittedNoiseRadius;
                Assert.IsTrue(healthyCrawlSpeed > 0.5f && healthyCrawlSpeed <= locoCfg.ProneCrawlSpeed + 0.05f);
                Assert.IsTrue(healthyCrawlNoise >= acCfg.ProneNoiseRadiusMin - 0.01f && healthyCrawlNoise <= acCfg.ProneNoiseRadiusMax + 0.01f);

                // 3. Lower Limb (Legs) Injury: Prone crawling remains ENABLED at InjuredLegProneSpeedMultiplier!
                sim.ExecuteTrigger(GymTriggerActionType.ApplyLowerLimbInjury, GymStationId.Station4_LocationalInjuryAndFirstAid, sim.Player1);
                for (int i = 0; i < 20; i++) sim.TickGym(0.02f, in proneCrawl);
                float injuredLegCrawlSpeed = new Vector3(hsm.Velocity.x, 0f, hsm.Velocity.z).magnitude;
                Assert.IsTrue(injuredLegCrawlSpeed > 0.25f, "Lower Limb injury must still allow crawling behind cover.");
                Assert.AreEqual(locoCfg.ProneCrawlSpeed * injCfg.InjuredLegProneSpeedMultiplier, injuredLegCrawlSpeed, 0.08f);

                // 4. Upper Limb (Arms) Injury: Slows crawling AND increases localized crawl noise!
                sim.Player1.InjuryController.ResetToHealthy();
                sim.ExecuteTrigger(GymTriggerActionType.ApplyUpperLimbInjury, GymStationId.Station4_LocationalInjuryAndFirstAid, sim.Player1);
                for (int i = 0; i < 20; i++) sim.TickGym(0.02f, in proneCrawl);
                float injuredArmCrawlSpeed = new Vector3(hsm.Velocity.x, 0f, hsm.Velocity.z).magnitude;
                float injuredArmCrawlNoise = hsm.LastEmittedNoiseRadius;
                Assert.IsTrue(injuredArmCrawlSpeed < healthyCrawlSpeed, "Upper Limb injury must slow prone crawl speed.");
                Assert.IsTrue(injuredArmCrawlNoise > healthyCrawlNoise, "Upper Limb injury must increase prone crawl noise.");

                // 5. Combat First Aid behind Low Cover works while staying in Prone!
                Vector3 coverPos = sim.Player1.HsmController.Position;
                for (int i = 0; i < sim.Blueprint.CoverNodes.Count; i++)
                {
                    if (sim.Blueprint.CoverNodes[i].HeightType == CoverAttachmentState.LowCover)
                    {
                        var c = sim.Blueprint.CoverNodes[i];
                        coverPos = c.Position + c.Normal * 0.45f;
                        break;
                    }
                }
                hsm.ResetToGroundedAt(coverPos);
                // Go Prone, attach to Low Cover, then start First Aid
                for (int i = 0; i < 5; i++) sim.TickGym(0.02f, in proneIdle);
                var attachCoverProne = new LocomotionInputSnapshot(Vector2.zero, Vector3.forward, MovementStance.Prone, false, false, coverTogglePressed: true, false, LeanDirection.None);
                sim.TickGym(0.02f, in attachCoverProne);
                Assert.IsTrue(hsm.IsInSafeCover);
                Assert.AreEqual(MovementStance.Prone, hsm.CurrentStance, "Low cover attachment while Prone must preserve Prone stance.");

                var startFirstAid = new LocomotionInputSnapshot(Vector2.zero, Vector3.forward, MovementStance.Prone, false, false, false, false, LeanDirection.None, firstAidTogglePressed: true);
                sim.TickGym(0.02f, in startFirstAid);
                Assert.IsTrue(sim.Context.InjuryModule.FirstAidCoordinator.IsFirstAidActive(sim.Player1.EntityId));

                int steps = (int)Math.Ceiling((injCfg.SelfFirstAidDurationSeconds + 1f) / 0.05f);
                for (int i = 0; i < steps; i++)
                {
                    sim.TickGym(0.05f, in proneIdle);
                    if (sim.Player1.InjuryController.UpperLimbSeverity == LimbInjurySeverity.Intact) break;
                }
                Assert.AreEqual(LimbInjurySeverity.Intact, sim.Player1.InjuryController.UpperLimbSeverity, "Prone Combat First Aid behind cover must heal Upper Limb injury cleanly.");
            }
        }

        [Test]
        public void ProneLoweredVisualPerception_ConcealsPlayerBehindLowBarrier_AndCameraClampsAboveFloor()
        {
            var losBackend = new LowBarrierVisionLosBackend();
            using (var sim = new MechanicGymSimulationController(GameSessionMode.SinglePlayer, BalanceJsonPath, customVisionBackend: losBackend))
            {
                // Pick an active guard (S1_Listener_3m) and place player directly inside its forward vision cone behind a 0.80m barrier
                Assert.IsTrue(sim.TryGetAgentByLabel("S1_Listener_3m", out ManagedGymAgent guard));
                Vector3 guardPos = guard.Controller.WorldPosition;
                Vector3 guardFwd = guard.Controller.ForwardDirection;
                Vector3 playerSpot = guardPos + guardFwd * 5.0f;

                // Prone player target height (0.275m) is BELOW 0.80m barrier -> guard MUST remain Unaware!
                sim.Player1.HsmController.ResetToGroundedAt(playerSpot);
                var proneIdle = new LocomotionInputSnapshot(Vector2.zero, Vector3.forward, MovementStance.Prone, false, false, false, false, LeanDirection.None);
                for (int i = 0; i < 40; i++) sim.TickGym(0.05f, in proneIdle);
                Assert.IsTrue(sim.Player1.HsmController.VisualPerceptionTargetPosition.y < 0.45f);
                Assert.AreEqual(AIAlertTier.Unaware, guard.Controller.CurrentAlertTier, "Prone player behind 0.80m low barrier must remain concealed from guard FOV.");

                // Standing player target height (1.30m) is ABOVE 0.80m barrier -> guard detects player!
                var standIdle = new LocomotionInputSnapshot(Vector2.zero, Vector3.forward, MovementStance.Standing, false, false, false, false, LeanDirection.None);
                for (int i = 0; i < 40; i++) sim.TickGym(0.05f, in standIdle);
                Assert.IsTrue(guard.Controller.CurrentAlertTier >= AIAlertTier.Suspicious, "Standing player above 0.80m barrier must be spotted by guard.");

                // OTS Prone Camera Floor-Safety: looking steep upward (+70 pitch puts camera behind & downward) MUST clamp above floor!
                var camBackend = new FlatFloorCameraCollisionBackend();
                var camRig = new OtsThirdPersonCameraRig(sim.Context.ConfigProvider, camBackend, initialYawDegrees: 0f, initialPitchDegrees: -65f);
                OtsCameraAndReticleConfig camCfg = sim.Context.ConfigProvider.Current.OtsCameraAndReticle;

                camRig.EvaluateCameraTransform(Vector3.zero, MovementStance.Prone, Vector3.zero, 0.5f);
                Assert.IsTrue(camRig.CameraPosition.y >= camCfg.OtsProneMinFloorClearance - 0.001f,
                    $"Prone OTS camera must never clip below floor clearance ({camRig.CameraPosition.y:F3} < {camCfg.OtsProneMinFloorClearance:F3}).");
                Assert.IsTrue(camRig.IsClampedAboveFloor);
            }
        }

        [Test]
        public void ProneHumanoidAnimation_MechanicGymUnderpass_AndControlsDocumentation_Verified()
        {
            // 1. Articulated Humanoid Rig Prone / Low-Crawl animation test
            var palette = new HumanoidRigMaterialPalette();
            ArticulatedHumanoidRig rig = ArticulatedHumanoidRig.Create("ProneTestRig", HumanoidVisualRole.Player1, palette);
            var animator = new HumanoidProceduralAnimator(rig);

            var idleProneInput = new HumanoidAnimationInput
            {
                WorldPosition = Vector3.zero,
                WorldRotation = Quaternion.identity,
                WorldVelocity = Vector3.zero,
                RootState = CharacterRootState.Grounded,
                SubState = CharacterSubState.StealthProneCrawl,
                Stance = MovementStance.Prone,
                Gait = LocomotionGait.Idle,
                VitalState = AgentVitalState.Active,
                IsPlayerCharacter = true
            };
            animator.Evaluate(in idleProneInput, 0.02f);
            Assert.IsTrue(animator.IsProneCrawlPoseActive);
            Assert.IsTrue(animator.CurrentPelvisLocalY < 0.30f, "Prone pelvis must drop close to the floor.");
            float idlePhase = animator.CurrentCrawlPhase;

            var crawlInput = idleProneInput;
            crawlInput.WorldVelocity = new Vector3(0f, 0f, 0.85f);
            crawlInput.Gait = LocomotionGait.SlowStealth;
            animator.Evaluate(in crawlInput, 0.1f);
            Assert.IsTrue(animator.CurrentCrawlPhase > idlePhase, "Active crawling must advance elbow-pull / knee-drive phase proportionally to speed.");

            // 2. Mechanic Gym Station 1 Low-Clearance Prone Crawl Underpass geometry check
            var bp = MechanicGymLayoutBlueprint.BuildDefault();
            bool foundUnderpassBeam = false;
            for (int i = 0; i < bp.GeometryBlocks.Count; i++)
            {
                if (bp.GeometryBlocks[i].Name == "S1_ProneUnderpass_Beam")
                {
                    float bottomY = bp.GeometryBlocks[i].Center.y - bp.GeometryBlocks[i].Size.y * 0.5f;
                    Assert.AreEqual(0.85f, bottomY, 0.02f, "Underpass beam bottom clearance must be 0.85m (blocks Stand/Crouch, fits Prone 0.55m).");
                    foundUnderpassBeam = true;
                    break;
                }
            }
            Assert.IsTrue(foundUnderpassBeam, "Mechanic Gym must contain S1_ProneUnderpass_Beam.");

            // 3. CONTROLS_REFERENCE.md documents [X] Prone / Low Crawl
            string projectRoot = Path.GetFullPath(Path.Combine(Application.streamingAssetsPath, "..", ".."));
            string docContent = File.ReadAllText(Path.Combine(projectRoot, "CONTROLS_REFERENCE.md"));
            Assert.IsTrue(docContent.Contains("`X`") && docContent.Contains("StealthProneCrawl"),
                "CONTROLS_REFERENCE.md must document [X] Prone / Low Crawl (StealthProneCrawl).");
        }
    }
}
