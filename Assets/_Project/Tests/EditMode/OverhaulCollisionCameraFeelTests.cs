using System.IO;
using Explorator.Bootstrap;
using Explorator.Config;
using Explorator.Core.Authority;
using Explorator.Core.Enums;
using Explorator.Core.Identifiers;
using Explorator.Core.Optimization.Spatial;
using Explorator.Modules.LocationalInjury;
using Explorator.Modules.LocomotionAndTraversal;
using Explorator.Modules.SituationalAwarenessUI;
using NUnit.Framework;
using UnityEngine;

namespace Explorator.Tests.EditMode
{
    public sealed class OverhaulCollisionCameraFeelTests
    {
        /// <summary>
        /// Deterministic plane-wall collision backend at z = WallZ (solid wall blocking z >= WallZ)
        /// and ground plane at y = 0, verifying zero wall clipping across sprint, strafe, air-steer, and cover lean.
        /// </summary>
        private sealed class SolidWallPlaneProbeBackend : ITraversalProbeBackend
        {
            public readonly float WallZ;

            public SolidWallPlaneProbeBackend(float wallZ)
            {
                WallZ = wallZ;
            }

            public bool IsPathClear(Vector3 capsuleBottom, Vector3 capsuleTop, float radius, Vector3 direction, float maxDistance) => true;

            public bool CheckGround(Vector3 origin, float maxDistance, out Vector3 groundPoint, out Vector3 groundNormal, out SurfaceAcousticType surfaceType)
            {
                if (origin.y >= 0f && origin.y - maxDistance <= 0.05f)
                {
                    groundPoint = new Vector3(origin.x, 0f, origin.z);
                    groundNormal = Vector3.up;
                    surfaceType = SurfaceAcousticType.Default;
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
                hitNormal = Vector3.back;
                return false;
            }

            public bool TryDetectHighWallMantle(
                Vector3 actorPosition,
                Vector3 forwardDirection,
                float capsuleRadius,
                float standingHeight,
                float crouchHeight,
                float skinWidth,
                float minClimbHeight,
                float maxClimbHeight,
                float forwardProbeDistance,
                float landingForwardInset,
                out HighWallMantleCandidate candidate)
            {
                candidate = default;
                return false;
            }

            public SweptCapsuleMoveResult MoveAndSlideCapsule(
                Vector3 startPosition,
                Vector3 displacement,
                Vector3 currentVelocity,
                float capsuleRadius,
                float capsuleHeight,
                float skinWidth,
                int maxIterations,
                float maxSlopeAngleDegrees)
            {
                Vector3 next = startPosition + displacement;
                Vector3 vel = currentVelocity;
                bool hitWall = false;
                bool hitGround = false;

                float maxZ = WallZ - capsuleRadius - skinWidth;
                if (next.z > maxZ)
                {
                    next.z = maxZ;
                    if (vel.z > 0f) vel.z = 0f;
                    hitWall = true;
                }

                if (next.y < 0f)
                {
                    next.y = 0f;
                    if (vel.y < 0f) vel.y = 0f;
                    hitGround = true;
                }

                return new SweptCapsuleMoveResult(
                    next,
                    vel,
                    hitWall,
                    hitGround,
                    hitCeiling: false,
                    hitWall ? Vector3.back : Vector3.zero,
                    Vector3.up,
                    SurfaceAcousticType.Default);
            }

            public Vector3 ResolveCapsuleDepenetration(Vector3 candidatePosition, float capsuleRadius, float capsuleHeight, float skinWidth)
            {
                float maxZ = WallZ - capsuleRadius - skinWidth;
                if (candidatePosition.z > maxZ)
                {
                    candidatePosition.z = maxZ;
                }
                return candidatePosition;
            }
        }

        private sealed class MockCameraCollisionBackend : IOtsCameraCollisionBackend
        {
            public bool WallBehindCamera;
            public float WallHitDistance = 1.1f;
            public Vector3 MockAimHitPoint = new Vector3(0f, 1.5f, 25f);

            public bool SphereCastCamera(Vector3 origin, float radius, Vector3 direction, float maxDistance, out float hitDistance)
            {
                if (WallBehindCamera && Vector3.Dot(direction, Vector3.back) > 0.5f)
                {
                    hitDistance = WallHitDistance;
                    return true;
                }
                hitDistance = maxDistance;
                return false;
            }

            public bool RaycastAim(Vector3 origin, Vector3 direction, float maxDistance, out Vector3 hitPoint, out Vector3 hitNormal)
            {
                hitPoint = MockAimHitPoint;
                hitNormal = Vector3.back;
                return true;
            }
        }

        private static GameArchitectureContext CreateContext(GameSessionMode mode = GameSessionMode.SinglePlayer)
        {
            string jsonPath = Path.Combine(Application.streamingAssetsPath, GameBalanceConfigProvider.DefaultRelativeJsonPath);
            AuthorityRole role = mode == GameSessionMode.TwoPlayerCoop
                ? AuthorityRole.AuthoritativeHost
                : AuthorityRole.LocalSinglePlayer;
            return new GameArchitectureContext(mode, role, balanceConfigJsonPath: jsonPath);
        }

        [Test]
        public void SweptCapsuleCollision_BlocksWallClippingDuringSprintDiagonalStrafeAirSteerAndCover()
        {
            using var ctx = CreateContext(GameSessionMode.SinglePlayer);
            const float wallZ = 2.0f;
            var wallBackend = new SolidWallPlaneProbeBackend(wallZ);
            using var rig = new TacticalPlayerRig(ctx, PlayerSlotId.Player1, true, Vector3.zero, wallBackend);

            float radius = ctx.ConfigProvider.Current.LocomotionAndTraversal.CapsuleRadius;
            float skin = ctx.ConfigProvider.Current.LocomotionAndTraversal.CapsuleSkinWidth;
            float maxAllowedZ = wallZ - radius - skin + 0.001f;

            // 1. Diagonal sprint directly into wall -> slides along X, never crosses maxAllowedZ
            var diagSprint = new LocomotionInputSnapshot(
                new Vector2(0.7f, 1.0f),
                Vector3.forward,
                MovementStance.Standing,
                sprintHeld: true,
                slowWalkHeld: false,
                coverTogglePressed: false,
                traversalInteractPressed: false,
                requestedLean: LeanDirection.None);

            for (int i = 0; i < 40; i++)
            {
                rig.TickPlayer(in diagSprint, 0.02f);
                Assert.IsTrue(rig.HsmController.Position.z <= maxAllowedZ, "Sprinting into wall must never clip past wall plane.");
            }
            Assert.IsTrue(rig.HsmController.Position.x > 0.5f, "Diagonal sprint against wall should slide smoothly along wall.");

            // 2. Jump and air-steer forward into wall -> slides cleanly, never clips
            var jumpIntoWall = new LocomotionInputSnapshot(
                Vector2.up, Vector3.forward, MovementStance.Standing, false, false, false, false, LeanDirection.None, jumpPressed: true);
            rig.TickPlayer(in jumpIntoWall, 0.02f);

            var airSteerIntoWall = new LocomotionInputSnapshot(
                new Vector2(-1f, 1f), Vector3.forward, MovementStance.Standing, false, false, false, false, LeanDirection.None);
            for (int i = 0; i < 20; i++)
            {
                rig.TickPlayer(in airSteerIntoWall, 0.02f);
                Assert.IsTrue(rig.HsmController.Position.z <= maxAllowedZ, "Mid-air steering into wall must never clip.");
            }

            // 3. Cover node placed too close to wall gets depenetrated cleanly on attach
            ctx.SpatialService.CoverNodes.Insert(new CoverNodeSpatialRecord
            {
                NodeEntityId = ctx.Authority.AllocateAuthoritativeEntityId(),
                CoverNodeId = new CoverNodeId(701),
                Position = new Vector3(rig.HsmController.Position.x, 0f, wallZ - 0.1f),
                CoverNormal = Vector3.back,
                CoverHeightType = CoverAttachmentState.HighCover,
                SupportsLeftLean = true,
                SupportsRightLean = true
            });
            rig.HsmController.ResetToGroundedAt(new Vector3(rig.HsmController.Position.x, 0f, wallZ - 0.8f));
            var attachCover = new LocomotionInputSnapshot(Vector2.zero, Vector3.forward, MovementStance.Standing, false, false, coverTogglePressed: true, false, LeanDirection.None);
            rig.TickPlayer(in attachCover, 0.02f);
            Assert.IsTrue(rig.HsmController.Position.z <= maxAllowedZ, "Cover attach must depenetrate capsule away from solid wall.");
        }

        [Test]
        public void OtsCameraRig_MouseLookPitchClamp_RightShoulderOffset_SpringArmPullIn_AndCenterAimRay()
        {
            using var ctx = CreateContext(GameSessionMode.SinglePlayer);
            var camBackend = new MockCameraCollisionBackend();
            var camRig = new OtsThirdPersonCameraRig(ctx.ConfigProvider, camBackend, 0f, 0f);
            OtsCameraAndReticleConfig cfg = ctx.ConfigProvider.Current.OtsCameraAndReticle;

            // Unrestricted 360 yaw & clamped pitch [-75, +75]
            camRig.ApplyRawMouseDelta(new Vector2(2500f, -10000f));
            Assert.IsTrue(camRig.YawDegrees >= 0f && camRig.YawDegrees < 360f);
            Assert.AreEqual(cfg.CameraMaxPitchDegrees, camRig.PitchDegrees, 0.01f);

            camRig.ApplyRawMouseDelta(new Vector2(0f, 20000f));
            Assert.AreEqual(cfg.CameraMinPitchDegrees, camRig.PitchDegrees, 0.01f);

            // Reset to straight forward look, verify right-shoulder OTS offset
            camRig.SetYawPitch(0f, 0f);
            camRig.EvaluateCameraTransform(Vector3.zero, MovementStance.Standing, Vector3.zero, 0.1f);
            Assert.IsTrue(camRig.ShoulderPivotPosition.x > 0.3f, "OTS camera must offset over character right shoulder.");
            Assert.AreEqual(cfg.OtsCameraDistance, camRig.CurrentArmDistance, 0.05f);
            Assert.IsFalse(camRig.IsPulledInByWall);

            // Backing against a wall pulls spring-arm forward cleanly
            camBackend.WallBehindCamera = true;
            camBackend.WallHitDistance = 1.1f;
            for (int i = 0; i < 15; i++)
            {
                camRig.EvaluateCameraTransform(Vector3.zero, MovementStance.Standing, Vector3.zero, 0.02f);
            }
            Assert.IsTrue(camRig.IsPulledInByWall);
            Assert.IsTrue(camRig.CurrentArmDistance <= 1.1f, "Spring-arm must pull camera forward when wall is behind player.");

            // Center-screen aim ray with parallax correction
            CenterAimRayResult aimRay = camRig.EvaluateCenterScreenAimRay(new Vector3(0f, 1.55f, 0f));
            Assert.IsTrue(aimRay.HitWorldGeometry);
            Assert.AreEqual(camBackend.MockAimHitPoint, aimRay.WorldAimPoint);
            Assert.IsTrue(aimRay.ParallaxCorrectedDirection.z > 0.9f);
        }

        [Test]
        public void CenterReticleEvaluator_ScalesWithMovementAndVisiblySwaysWithUpperLimbInjury()
        {
            using var ctx = CreateContext(GameSessionMode.SinglePlayer);
            var eval = new ReticleHudStateEvaluator(ctx.ConfigProvider);

            // Crouch tightest < Walk < Sprint
            ReticleVisualState crouchState = eval.Evaluate(CharacterRootState.Grounded, MovementStance.Crouching, LocomotionGait.Idle, LimbInjurySeverity.Intact, 1f, 1f, 0.5f);
            for (int i = 0; i < 20; i++) crouchState = eval.Evaluate(CharacterRootState.Grounded, MovementStance.Crouching, LocomotionGait.Idle, LimbInjurySeverity.Intact, 1f, 1f, 0.05f);

            ReticleVisualState sprintState = default;
            for (int i = 0; i < 20; i++) sprintState = eval.Evaluate(CharacterRootState.Grounded, MovementStance.Standing, LocomotionGait.Sprint, LimbInjurySeverity.Intact, 1f, 1f, 0.05f);

            Assert.IsTrue(sprintState.SpreadPixels > crouchState.SpreadPixels, "Sprint reticle spread must be wider than crouched spread.");
            Assert.AreEqual(0f, crouchState.SwayOffsetPixels.magnitude, 0.001f, "Healthy arms must have zero injury sway.");

            // Upper Limb injury -> visible reticle sway offset & expanded spread
            LocationalInjuryConfig injCfg = ctx.ConfigProvider.Current.LocationalInjury;
            ReticleVisualState injuredState = default;
            for (int i = 0; i < 20; i++)
            {
                injuredState = eval.Evaluate(
                    CharacterRootState.Grounded,
                    MovementStance.Crouching,
                    LocomotionGait.Idle,
                    LimbInjurySeverity.Impaired,
                    injCfg.UpperLimbImpairedAimSwayMultiplier,
                    injCfg.UpperLimbImpairedAccuracySpreadMultiplier,
                    0.04f);
            }

            Assert.IsTrue(injuredState.IsUpperLimbImpaired);
            Assert.IsTrue(injuredState.SpreadPixels > crouchState.SpreadPixels, "Upper Limb injury must expand reticle spread.");
            Assert.IsTrue(injuredState.SwayOffsetPixels.magnitude > 1.0f, "Upper Limb injury must visibly drive procedural reticle sway.");
        }

        [Test]
        public void BattlefieldLocomotion_SnappyCounterStrafeReversal_AndActiveMidAirSteering_PreserveCoopReplication()
        {
            using var ctx = CreateContext(GameSessionMode.TwoPlayerCoop);
            using var p1 = new TacticalPlayerRig(ctx, PlayerSlotId.Player1, true, Vector3.zero);

            // 1. Accelerate rapidly rightward (D), then counter-strafe leftward (A) -> DirectionChangeBoost flips velocity rapidly
            var moveRight = new LocomotionInputSnapshot(Vector2.right, Vector3.forward, MovementStance.Standing, false, false, false, false, LeanDirection.None, aimYawDegrees: 45f, aimPitchDegrees: -12f, orientTowardAim: true);
            for (int i = 0; i < 8; i++) p1.TickPlayer(in moveRight, 0.02f);
            Assert.IsTrue(p1.HsmController.Velocity.x > 3.0f, "Ground acceleration should rapidly reach walk speed.");

            // Replicate aim yaw/pitch cleanly for 2P Co-op
            TraversalReplicationState rep = p1.HsmController.CaptureAuthoritativeState(1);
            Assert.AreEqual(45f, rep.AimYawDegrees, 0.01f);
            Assert.AreEqual(-12f, rep.AimPitchDegrees, 0.01f);

            var moveLeft = new LocomotionInputSnapshot(new Vector2(-1f, 0f), Vector3.forward, MovementStance.Standing, false, false, false, false, LeanDirection.None);
            for (int i = 0; i < 6; i++) p1.TickPlayer(in moveLeft, 0.02f); // 0.12s total reversal
            Assert.IsTrue(p1.HsmController.Velocity.x < -1.5f, "Counter-strafe DirectionChangeBoost must reverse direction crisply.");

            // 2. Jump while moving left, then actively steer RIGHT mid-air using WASD (no double-jump!)
            var jumpLeft = new LocomotionInputSnapshot(new Vector2(-1f, 0f), Vector3.forward, MovementStance.Standing, false, false, false, false, LeanDirection.None, jumpPressed: true);
            p1.TickPlayer(in jumpLeft, 0.02f);
            Assert.AreEqual(CharacterRootState.Airborne, p1.HsmController.CurrentRootState);

            var steerRightMidAir = new LocomotionInputSnapshot(Vector2.right, Vector3.forward, MovementStance.Standing, false, false, false, false, LeanDirection.None, jumpPressed: true);
            for (int i = 0; i < 15; i++) p1.TickPlayer(in steerRightMidAir, 0.02f);
            Assert.IsTrue(p1.HsmController.Velocity.x > 1.5f, "Active mid-air WASD steering must curve trajectory rightward mid-flight.");
        }
    }
}
