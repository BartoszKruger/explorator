using System.IO;
using Explorator.CharacterVisuals;
using Explorator.Config;
using Explorator.Core.Enums;
using Explorator.MechanicGym;
using Explorator.Modules.LocomotionAndTraversal;
using NUnit.Framework;
using UnityEngine;

namespace Explorator.Tests.EditMode
{
    public sealed class WallEdgeOverhangAndIkContainmentTests
    {
        private static string BalanceJsonPath =>
            Path.Combine(Application.streamingAssetsPath, GameBalanceConfigProvider.DefaultRelativeJsonPath);

        /// <summary>
        /// Deterministic bounded solid wall backend returning exact physical wall face endpoints
        /// <c>[MinX, MaxX]</c> at <c>WallFrontZ</c>, testing dynamic high-wall grabs near open vertical corners.
        /// </summary>
        private sealed class BoundedWallFaceProbeBackend : ITraversalProbeBackend
        {
            public readonly float MinX;
            public readonly float MaxX;
            public readonly float WallFrontZ;
            public readonly float WallBackZ;
            public readonly float WallTopY;

            public BoundedWallFaceProbeBackend(float minX, float maxX, float wallFrontZ = 2.0f, float wallBackZ = 4.0f, float wallTopY = 2.4f)
            {
                MinX = minX;
                MaxX = maxX;
                WallFrontZ = wallFrontZ;
                WallBackZ = wallBackZ;
                WallTopY = wallTopY;
            }

            public bool IsPathClear(Vector3 capsuleBottom, Vector3 capsuleTop, float radius, Vector3 direction, float maxDistance) => true;

            public bool CheckGround(Vector3 origin, float maxDistance, out Vector3 groundPoint, out Vector3 groundNormal, out SurfaceAcousticType surfaceType)
            {
                bool onWallTop = origin.x >= MinX && origin.x <= MaxX && origin.z >= WallFrontZ && origin.z <= WallBackZ;
                float floorY = onWallTop ? WallTopY : 0f;
                if (origin.y >= floorY - 0.1f && origin.y - maxDistance <= floorY + 0.05f)
                {
                    groundPoint = new Vector3(origin.x, floorY, origin.z);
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
                hitNormal = Vector3.back;
                return false;
            }

            public bool TryDetectHighWallMantle(
                Vector3 actorPosition, Vector3 forwardDirection, float capsuleRadius, float standingHeight, float crouchHeight,
                float skinWidth, float minClimbHeight, float maxClimbHeight, float forwardProbeDistance, float landingForwardInset,
                out HighWallMantleCandidate candidate)
            {
                candidate = default;
                float distToWall = WallFrontZ - actorPosition.z;
                float climbHeight = WallTopY - actorPosition.y;
                if (forwardDirection.z > 0.5f
                    && actorPosition.x >= MinX - 0.25f && actorPosition.x <= MaxX + 0.25f
                    && distToWall >= 0f && distToWall <= forwardProbeDistance
                    && climbHeight >= minClimbHeight && climbHeight <= maxClimbHeight)
                {
                    float clampedHitX = Mathf.Clamp(actorPosition.x, MinX, MaxX);
                    Vector3 wallHit = new Vector3(clampedHitX, actorPosition.y + 1.0f, WallFrontZ);
                    Vector3 lipPos = new Vector3(clampedHitX, WallTopY + skinWidth, WallFrontZ - capsuleRadius - skinWidth);
                    Vector3 landPos = new Vector3(clampedHitX, WallTopY + skinWidth, WallFrontZ + landingForwardInset);
                    Vector3 leftEnd = new Vector3(MinX, WallTopY, WallFrontZ);
                    Vector3 rightEnd = new Vector3(MaxX, WallTopY, WallFrontZ);
                    candidate = new HighWallMantleCandidate(
                        wallHit, Vector3.back, lipPos, landPos, climbHeight, false,
                        hasWallFaceBounds: true, wallFaceLeftEndpoint: leftEnd, wallFaceRightEndpoint: rightEnd);
                    return true;
                }
                return false;
            }

            public SweptCapsuleMoveResult MoveAndSlideCapsule(
                Vector3 startPosition, Vector3 displacement, Vector3 currentVelocity, float capsuleRadius, float capsuleHeight,
                float skinWidth, int maxIterations, float maxSlopeAngleDegrees)
            {
                return new SweptCapsuleMoveResult(startPosition + displacement, currentVelocity, false, false, false, Vector3.zero, Vector3.up, SurfaceAcousticType.Hard);
            }

            public Vector3 ResolveCapsuleDepenetration(Vector3 candidatePosition, float capsuleRadius, float capsuleHeight, float skinWidth) => candidatePosition;
        }

        [Test]
        public void DynamicWallGrabNearOpenCorner_ClampsStrictlyAtLedgeEndSafeInset_AndTopsOutInsetFromLateralEdge()
        {
            // Freestanding 3.0m wide wall: x in [10.0, 13.0], z in [2.0, 4.0], top at y = 2.4m
            var wallBackend = new BoundedWallFaceProbeBackend(minX: 10.0f, maxX: 13.0f, wallFrontZ: 2.0f, wallBackZ: 4.0f, wallTopY: 2.4f);
            using var gym = new MechanicGymSimulationController(GameSessionMode.SinglePlayer, BalanceJsonPath, customTraversalProbeBackend: wallBackend);

            var cfg = gym.Context.ConfigProvider.Current.LocomotionAndTraversal;
            float safeInset = Mathf.Max(cfg.LedgeEndSafeInset, cfg.CapsuleRadius + cfg.HandSpanHalfWidth);
            Assert.IsTrue(safeInset >= 0.55f, "ledgeEndSafeInset must be >= 0.55m and >= capsuleRadius + handSpanHalfWidth.");

            // Grab right near the open right corner (x = 12.85m, only 0.15m from corner!)
            gym.Player1.HsmController.ResetToGroundedAt(new Vector3(12.85f, 0f, 1.45f));
            var holdSpace = new LocomotionInputSnapshot(Vector2.up, Vector3.forward, MovementStance.Standing, false, false, false, false, LeanDirection.None, spaceHeld: true);
            for (int i = 0; i < 8; i++) gym.TickGym(0.04f, in holdSpace);
            Assert.AreEqual(CharacterSubState.LedgeHang, gym.Player1.HsmController.CurrentSubState);

            // Pelvis/center X must immediately clamp strictly inside [10.0 + safeInset, 13.0 - safeInset] (zero overhang!)
            Assert.IsTrue(gym.Player1.HsmController.Position.x <= 13.0f - safeInset + 0.01f,
                $"Initial grab near corner must clamp inside wall right safe bound (got x={gym.Player1.HsmController.Position.x}, max={13.0f - safeInset}).");

            var releaseSpace = new LocomotionInputSnapshot(Vector2.zero, Vector3.forward, MovementStance.Standing, false, false, false, false, LeanDirection.None, spaceHeld: false, spaceReleased: true);
            gym.TickGym(0.04f, in releaseSpace);

            // Aggressively hold D (right) toward open corner -> must NEVER overhang past 13.0 - safeInset!
            var shimmyRight = new LocomotionInputSnapshot(Vector2.right, Vector3.forward, MovementStance.Standing, sprintHeld: true, false, false, false, LeanDirection.None);
            for (int i = 0; i < 60; i++)
            {
                gym.TickGym(0.05f, in shimmyRight);
                Assert.IsTrue(gym.Player1.HsmController.Position.x <= 13.0f - safeInset + 0.01f);
                Assert.IsTrue(gym.Player1.HsmController.Position.x >= 10.0f + safeInset - 0.01f);
            }

            // Execute HighWallTopOut right from the right corner boundary -> must land safely inset from BOTH front & lateral edges!
            var topOutSpace = new LocomotionInputSnapshot(Vector2.zero, Vector3.forward, MovementStance.Standing, false, false, false, false, LeanDirection.None, jumpPressed: true, spaceHeld: true);
            gym.TickGym(0.04f, in topOutSpace);
            Assert.AreEqual(CharacterSubState.HighWallTopOut, gym.Player1.HsmController.CurrentSubState);

            var idle = new LocomotionInputSnapshot(Vector2.zero, Vector3.forward, MovementStance.Standing, false, false, false, false, LeanDirection.None);
            for (int i = 0; i < 30; i++) gym.TickGym(0.04f, in idle);
            Assert.AreEqual(CharacterRootState.Grounded, gym.Player1.HsmController.CurrentRootState);
            Assert.IsTrue(gym.Player1.HsmController.Position.x <= 13.0f - cfg.TopOutLateralEdgeInset + 0.02f,
                $"Top-out landing X ({gym.Player1.HsmController.Position.x}) must stay inset >= topOutLateralEdgeInset from right edge.");
            Assert.IsTrue(gym.Player1.HsmController.Position.z >= 2.0f + cfg.CapsuleRadius,
                $"Top-out landing Z ({gym.Player1.HsmController.Position.z}) must stay inset >= capsuleRadius from front drop-off lip.");
        }

        [Test]
        public void NarrowWallSlivers_LockShimmyAtCenter_AndDisallowUltraNarrowWalls()
        {
            // 1. Moderately narrow wall (0.90m wide < 2 * 0.55m): locks s strictly at center (0.45m) with shimmy disabled
            var narrowWall = new BoundedWallFaceProbeBackend(minX: 20.0f, maxX: 20.90f, wallFrontZ: 2.0f, wallBackZ: 4.0f, wallTopY: 2.4f);
            using (var gym = new MechanicGymSimulationController(GameSessionMode.SinglePlayer, BalanceJsonPath, customTraversalProbeBackend: narrowWall))
            {
                gym.Player1.HsmController.ResetToGroundedAt(new Vector3(20.45f, 0f, 1.45f));
                var holdSpace = new LocomotionInputSnapshot(Vector2.up, Vector3.forward, MovementStance.Standing, false, false, false, false, LeanDirection.None, spaceHeld: true);
                for (int i = 0; i < 8; i++) gym.TickGym(0.04f, in holdSpace);
                Assert.AreEqual(CharacterSubState.LedgeHang, gym.Player1.HsmController.CurrentSubState);
                Assert.AreEqual(20.45f, gym.Player1.HsmController.Position.x, 0.02f);

                var shimmyRight = new LocomotionInputSnapshot(Vector2.right, Vector3.forward, MovementStance.Standing, false, false, false, false, LeanDirection.None);
                for (int i = 0; i < 20; i++) gym.TickGym(0.05f, in shimmyRight);
                Assert.AreEqual(20.45f, gym.Player1.HsmController.Position.x, 0.02f, "Narrow wall (< 2*ledgeEndSafeInset) must lock center & disable lateral shimmy.");
            }

            // 2. Ultra-narrow sliver (0.50m wide < 2 * CapsuleRadius = 0.70m): disallows LedgeHang completely
            var ultraNarrow = new BoundedWallFaceProbeBackend(minX: 20.0f, maxX: 20.50f, wallFrontZ: 2.0f, wallBackZ: 4.0f, wallTopY: 2.4f);
            using (var gym = new MechanicGymSimulationController(GameSessionMode.SinglePlayer, BalanceJsonPath, customTraversalProbeBackend: ultraNarrow))
            {
                gym.Player1.HsmController.ResetToGroundedAt(new Vector3(20.25f, 0f, 1.45f));
                var holdSpace = new LocomotionInputSnapshot(Vector2.up, Vector3.forward, MovementStance.Standing, false, false, false, false, LeanDirection.None, spaceHeld: true);
                for (int i = 0; i < 8; i++) gym.TickGym(0.04f, in holdSpace);
                Assert.AreNotEqual(CharacterSubState.LedgeHang, gym.Player1.HsmController.CurrentSubState, "Ultra-narrow sliver (< 2*capsuleRadius) must disallow LedgeHang.");
            }
        }

        [Test]
        public void HandAndFootIkTargets_StrictlyContainedInsideWallFaceWithHandIKVisualMargin()
        {
            var palette = new HumanoidRigMaterialPalette();
            ArticulatedHumanoidRig rig = ArticulatedHumanoidRig.Create("P1_IkContainmentRig", HumanoidVisualRole.Player1, palette);
            var animator = new HumanoidProceduralAnimator(rig);
            try
            {
                Vector3 wallP0 = new Vector3(10.0f, 2.4f, 2.0f);
                Vector3 wallP1 = new Vector3(13.0f, 2.4f, 2.0f);
                const float visualMargin = 0.12f;

                // Test extreme right edge (even if root were nudged very close to 12.90, Hand & Foot IK MUST clamp <= 13.0 - 0.12 = 12.88!)
                var animInputRight = new HumanoidAnimationInput
                {
                    WorldPosition = new Vector3(12.85f, 0.95f, 1.56f),
                    WorldRotation = Quaternion.LookRotation(Vector3.forward, Vector3.up),
                    RootState = CharacterRootState.Traversal,
                    SubState = CharacterSubState.LedgeShimmy,
                    IkAnchorWorldPosition = new Vector3(12.85f, 2.4f, 2.0f),
                    TraversalSpeed = 1.2f,
                    HasLedgeWallFaceBounds = true,
                    LedgeWallP0 = wallP0,
                    LedgeWallP1 = wallP1,
                    HandIkVisualMargin = visualMargin,
                    VitalState = AgentVitalState.Active,
                    IsPlayerCharacter = true
                };

                animator.Evaluate(in animInputRight, 0.05f);
                Assert.IsTrue(animator.UsedHandIkLastUpdate && animator.UsedFootIkLastUpdate);
                Assert.IsTrue(animator.LastRightHandIkTarget.x <= wallP1.x - visualMargin + 0.02f,
                    $"Right Hand IK ({animator.LastRightHandIkTarget.x}) must never protrude past wallP1.x - handIKVisualMargin ({wallP1.x - visualMargin}).");
                Assert.IsTrue(animator.LastRightFootIkTarget.x <= wallP1.x - visualMargin + 0.02f,
                    $"Right Foot IK ({animator.LastRightFootIkTarget.x}) must remain backed by solid wall.");

                // Test extreme left edge -> Left Hand & Foot IK MUST clamp >= 10.0 + 0.12 = 10.12!
                var animInputLeft = animInputRight;
                animInputLeft.WorldPosition = new Vector3(10.15f, 0.95f, 1.56f);
                animInputLeft.IkAnchorWorldPosition = new Vector3(10.15f, 2.4f, 2.0f);

                animator.Evaluate(in animInputLeft, 0.05f);
                Assert.IsTrue(animator.LastLeftHandIkTarget.x >= wallP0.x + visualMargin - 0.02f,
                    $"Left Hand IK ({animator.LastLeftHandIkTarget.x}) must never protrude past wallP0.x + handIKVisualMargin ({wallP0.x + visualMargin}).");
                Assert.IsTrue(animator.LastLeftFootIkTarget.x >= wallP0.x + visualMargin - 0.02f,
                    $"Left Foot IK ({animator.LastLeftFootIkTarget.x}) must remain backed by solid wall.");
            }
            finally
            {
                Object.DestroyImmediate(rig.RootObject);
            }
        }
    }
}
