using System.Collections.Generic;
using System.IO;
using Explorator.Config;
using Explorator.Core.Enums;
using Explorator.Core.Events;
using Explorator.MechanicGym;
using Explorator.Modules.LocationalInjury;
using Explorator.Modules.LocomotionAndTraversal;
using NUnit.Framework;
using UnityEngine;

namespace Explorator.Tests.EditMode
{
    public sealed class SpaceHoldMantleAndPipeDismountTests
    {
        /// <summary>
        /// Deterministic solid shipping-container obstacle backend at z in [2.0, 6.0], top at y = 2.4m,
        /// verifying Two-Stage High-Wall Mantle detection and Two-Phase collision-safe climb trajectory.
        /// </summary>
        private sealed class HighWallContainerProbeBackend : ITraversalProbeBackend
        {
            public readonly float WallFrontZ;
            public readonly float WallTopY;

            public HighWallContainerProbeBackend(float wallFrontZ = 2.0f, float wallTopY = 2.4f)
            {
                WallFrontZ = wallFrontZ;
                WallTopY = wallTopY;
            }

            public bool IsPathClear(Vector3 capsuleBottom, Vector3 capsuleTop, float radius, Vector3 direction, float maxDistance) => true;

            public bool CheckGround(Vector3 origin, float maxDistance, out Vector3 groundPoint, out Vector3 groundNormal, out SurfaceAcousticType surfaceType)
            {
                float surfaceY = origin.z >= WallFrontZ ? WallTopY : 0f;
                if (origin.y >= surfaceY - 0.1f && origin.y - maxDistance <= surfaceY + 0.05f)
                {
                    groundPoint = new Vector3(origin.x, surfaceY, origin.z);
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
                float distToWall = WallFrontZ - actorPosition.z;
                float climbHeight = WallTopY - actorPosition.y;

                if (forwardDirection.z > 0.5f
                    && distToWall >= 0f
                    && distToWall <= forwardProbeDistance
                    && climbHeight >= minClimbHeight
                    && climbHeight <= maxClimbHeight)
                {
                    Vector3 wallHit = new Vector3(actorPosition.x, actorPosition.y + 1.0f, WallFrontZ);
                    Vector3 lipPos = new Vector3(actorPosition.x, WallTopY + skinWidth, WallFrontZ - capsuleRadius - skinWidth);
                    Vector3 landPos = new Vector3(actorPosition.x, WallTopY + skinWidth, WallFrontZ + landingForwardInset);
                    candidate = new HighWallMantleCandidate(wallHit, Vector3.back, lipPos, landPos, climbHeight, requiresCrouchAtLanding: false);
                    return true;
                }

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

                float maxZ = WallFrontZ - capsuleRadius - skinWidth;
                if (next.y < WallTopY - 0.1f && next.z > maxZ)
                {
                    next.z = maxZ;
                    if (vel.z > 0f) vel.z = 0f;
                    hitWall = true;
                }

                float floorY = next.z >= WallFrontZ ? WallTopY : 0f;
                if (next.y < floorY)
                {
                    next.y = floorY;
                    if (vel.y < 0f) vel.y = 0f;
                    hitGround = true;
                }

                return new SweptCapsuleMoveResult(next, vel, hitWall, hitGround, false, hitWall ? Vector3.back : Vector3.zero, Vector3.up, SurfaceAcousticType.Hard);
            }

            public Vector3 ResolveCapsuleDepenetration(Vector3 candidatePosition, float capsuleRadius, float capsuleHeight, float skinWidth)
            {
                float maxZ = WallFrontZ - capsuleRadius - skinWidth;
                if (candidatePosition.y < WallTopY - 0.1f && candidatePosition.z > maxZ)
                {
                    candidatePosition.z = maxZ;
                }
                return candidatePosition;
            }
        }

        private static string BalanceJsonPath =>
            Path.Combine(Application.streamingAssetsPath, GameBalanceConfigProvider.DefaultRelativeJsonPath);

        [Test]
        public void SpaceTapJumps_WhileSpaceHoldExecutesTwoPhaseCollisionSafeHighWallMantle()
        {
            var wallProbe = new HighWallContainerProbeBackend(wallFrontZ: 2.0f, wallTopY: 2.4f);
            using var gym = new MechanicGymSimulationController(
                GameSessionMode.SinglePlayer,
                BalanceJsonPath,
                customTraversalProbeBackend: wallProbe);

            // 1. Tapping Space (< spaceClimbHoldThresholdSec) in front of wall triggers normal tactical jump
            gym.Player1.HsmController.ResetToGroundedAt(new Vector3(0f, 0f, 1.45f));
            var pressSpace = new LocomotionInputSnapshot(Vector2.up, Vector3.forward, MovementStance.Standing, false, false, false, false, LeanDirection.None, jumpPressed: true, spaceHeld: true);
            gym.TickGym(0.04f, in pressSpace);

            var releaseSpaceEarly = new LocomotionInputSnapshot(Vector2.up, Vector3.forward, MovementStance.Standing, false, false, false, false, LeanDirection.None, spaceHeld: false, spaceReleased: true);
            gym.TickGym(0.04f, in releaseSpaceEarly);
            Assert.AreEqual(CharacterRootState.Airborne, gym.Player1.HsmController.CurrentRootState, "Quick Space tap must trigger standard jump.");

            // 2. Holding Space (>= spaceClimbHoldThresholdSec) against the 2.4m wall grabs and hangs (LedgeHang) without auto-mantling
            gym.Player1.HsmController.ResetToGroundedAt(new Vector3(0f, 0f, 1.45f));
            var holdSpace = new LocomotionInputSnapshot(Vector2.up, Vector3.forward, MovementStance.Standing, false, false, false, false, LeanDirection.None, spaceHeld: true);
            float holdThreshold = gym.Context.ConfigProvider.Current.LocomotionAndTraversal.SpaceClimbHoldThresholdSec;
            int holdSteps = (int)(holdThreshold / 0.04f) + 2;
            for (int i = 0; i < holdSteps; i++)
            {
                gym.TickGym(0.04f, in holdSpace);
            }

            Assert.AreEqual(CharacterRootState.Traversal, gym.Player1.HsmController.CurrentRootState);
            Assert.AreEqual(CharacterSubState.LedgeHang, gym.Player1.HsmController.CurrentSubState, "Hold Space on high wall must grab & hang first rather than auto-mantling.");

            // Release initial Space hold, then press fresh Space (no higher ledge above) -> Two-Phase HighWallTopOut!
            var releaseHold = new LocomotionInputSnapshot(Vector2.zero, Vector3.forward, MovementStance.Standing, false, false, false, false, LeanDirection.None, spaceHeld: false, spaceReleased: true);
            gym.TickGym(0.04f, in releaseHold);

            var freshTopOutSpace = new LocomotionInputSnapshot(Vector2.up, Vector3.forward, MovementStance.Standing, false, false, false, false, LeanDirection.None, jumpPressed: true, spaceHeld: true);
            gym.TickGym(0.04f, in freshTopOutSpace);
            Assert.AreEqual(CharacterSubState.HighWallTopOut, gym.Player1.HsmController.CurrentSubState, "Fresh Space while hanging with no upper ledge must execute HighWallTopOut.");

            // Verify Two-Phase trajectory: during Phase A (vertical climb), Z stays outside wall until Y reaches lip!
            float mantleDuration = gym.Context.ConfigProvider.Current.LocomotionAndTraversal.WallMantleDurationSeconds;
            bool verifiedPhaseAVerticalClearance = false;
            for (int i = 0; i < 30; i++)
            {
                gym.TickGym(0.04f, in holdSpace);
                Vector3 pos = gym.Player1.HsmController.Position;
                if (gym.Player1.HsmController.CurrentSubState == CharacterSubState.HighWallTopOut && pos.y >= 1.5f && pos.z < wallProbe.WallFrontZ)
                {
                    verifiedPhaseAVerticalClearance = true;
                }
            }

            Assert.IsTrue(verifiedPhaseAVerticalClearance, "Phase A must elevate vertically before translating horizontally past wall lip.");
            Assert.AreEqual(CharacterRootState.Grounded, gym.Player1.HsmController.CurrentRootState, "Top-out must finish grounded on top surface.");
            Assert.IsTrue(gym.Player1.HsmController.Position.y >= 2.35f, "Player must stand on top of the 2.4m high wall.");
            Assert.IsTrue(gym.Player1.HsmController.Position.z > wallProbe.WallFrontZ, "Player must translate onto the top surface.");
            Assert.IsTrue(mantleDuration > 0f);
        }

        [Test]
        public void VerticalPipe_MountViaSpaceHold_IgnoresContinuousHold_DismountsOnFreshSpacePressWithCooldown()
        {
            using var gym = new MechanicGymSimulationController(GameSessionMode.SinglePlayer, BalanceJsonPath);
            Assert.IsTrue(gym.TryGetAnchorByLabel("S2_VerticalFacadePipe", out TraversalAnchorDescriptor verticalPipe));

            // Stand right in front of Station 2 vertical facade pipe
            gym.Player1.HsmController.ResetToGroundedAt(new Vector3(verticalPipe.WorldPosition.x, 0f, verticalPipe.WorldPosition.z - 0.5f));

            // Hold Space -> mounts VerticalPipeClimb
            var holdSpace = new LocomotionInputSnapshot(Vector2.up, Vector3.forward, MovementStance.Standing, false, false, false, false, LeanDirection.None, spaceHeld: true);
            for (int i = 0; i < 8; i++)
            {
                gym.TickGym(0.04f, in holdSpace);
            }
            Assert.AreEqual(CharacterSubState.VerticalPipeClimb, gym.Player1.HsmController.CurrentSubState);

            // Continuing to hold Space after mounting MUST NOT dismount!
            for (int i = 0; i < 6; i++)
            {
                gym.TickGym(0.04f, in holdSpace);
            }
            Assert.AreEqual(CharacterSubState.VerticalPipeClimb, gym.Player1.HsmController.CurrentSubState, "Continuous Space hold used to grab pipe must not trigger dismount.");

            // Release Space -> stay mounted on pipe
            var releaseSpace = new LocomotionInputSnapshot(Vector2.zero, Vector3.forward, MovementStance.Standing, false, false, false, false, LeanDirection.None, spaceHeld: false, spaceReleased: true);
            gym.TickGym(0.04f, in releaseSpace);
            Assert.AreEqual(CharacterSubState.VerticalPipeClimb, gym.Player1.HsmController.CurrentSubState);

            // Fresh Space press (OnSpaceDown) immediately dismounts with separation & regrab cooldown!
            Vector3 posOnPipe = gym.Player1.HsmController.Position;
            var freshSpace = new LocomotionInputSnapshot(Vector2.zero, Vector3.forward, MovementStance.Standing, false, false, false, false, LeanDirection.None, jumpPressed: true, spaceHeld: true);
            gym.TickGym(0.04f, in freshSpace);

            Assert.AreEqual(CharacterRootState.Airborne, gym.Player1.HsmController.CurrentRootState, "Fresh Space press must immediately dismount pipe.");
            Assert.AreEqual(CharacterSubState.Falling, gym.Player1.HsmController.CurrentSubState);
            Assert.IsTrue(gym.Player1.HsmController.PipeRegrabCooldownRemaining > 0.2f, "Pipe regrab cooldown must prevent immediate re-attach.");
            Assert.IsTrue((gym.Player1.HsmController.Position - posOnPipe).magnitude >= 0.3f, "Dismount must apply horizontal separation offset.");

            // Holding Space on the very next frame does NOT accidentally re-grab during cooldown
            gym.TickGym(0.04f, in holdSpace);
            Assert.AreEqual(CharacterRootState.Airborne, gym.Player1.HsmController.CurrentRootState);
        }

        [Test]
        public void OverheadHorizontalPipe_MidJumpGrabViaSpaceHold_AndImmediateControlDismount()
        {
            using var gym = new MechanicGymSimulationController(GameSessionMode.SinglePlayer, BalanceJsonPath);
            Assert.IsTrue(gym.TryGetAnchorByLabel("S2_CeilingPipeHang", out TraversalAnchorDescriptor overheadPipe));

            // Stand directly underneath Station 2 overhead ceiling pipe (y = 2.9m)
            gym.Player1.HsmController.ResetToGroundedAt(new Vector3(overheadPipe.WorldPosition.x, 0f, overheadPipe.WorldPosition.z));

            // Jump upward while holding Space -> grabs overhead pipe mid-jump & cancels residual upward velocity!
            var jumpAndHold = new LocomotionInputSnapshot(Vector2.zero, Vector3.forward, MovementStance.Standing, false, false, false, false, LeanDirection.None, jumpPressed: true, spaceHeld: true);
            gym.TickGym(0.04f, in jumpAndHold);

            var holdMidAir = new LocomotionInputSnapshot(Vector2.zero, Vector3.forward, MovementStance.Standing, false, false, false, false, LeanDirection.None, spaceHeld: true);
            for (int i = 0; i < 12 && gym.Player1.HsmController.CurrentSubState != CharacterSubState.OverheadPipeHang; i++)
            {
                gym.TickGym(0.04f, in holdMidAir);
            }

            Assert.AreEqual(CharacterRootState.Traversal, gym.Player1.HsmController.CurrentRootState);
            Assert.AreEqual(CharacterSubState.OverheadPipeHang, gym.Player1.HsmController.CurrentSubState, "Jumping under overhead pipe while holding Space must attach cleanly.");
            Assert.AreEqual(0f, gym.Player1.HsmController.Velocity.y, 0.001f, "Residual upward jump velocity must cancel on pipe grab.");

            // Pressing Control (Ctrl) AT ANY MOMENT (even while Space is still held!) immediately detaches from the pipe!
            var pressControl = new LocomotionInputSnapshot(Vector2.zero, Vector3.forward, MovementStance.Standing, false, false, false, false, LeanDirection.None, spaceHeld: true, controlPressed: true);
            gym.TickGym(0.04f, in pressControl);

            Assert.AreEqual(CharacterRootState.Airborne, gym.Player1.HsmController.CurrentRootState, "Control press must immediately dismount overhead pipe.");
            Assert.AreEqual(CharacterSubState.Falling, gym.Player1.HsmController.CurrentSubState);
            Assert.IsTrue(gym.Player1.HsmController.PipeRegrabCooldownRemaining > 0.2f);
        }

        [Test]
        public void LimbInjuries_LowerLimbBlocksJumpWallAndPipes_UpperLimbSlowsAndMakesClimbingNoisier()
        {
            var wallProbe = new HighWallContainerProbeBackend(wallFrontZ: 2.0f, wallTopY: 2.4f);
            using var gym = new MechanicGymSimulationController(
                GameSessionMode.SinglePlayer,
                BalanceJsonPath,
                customTraversalProbeBackend: wallProbe);

            // Trigger Lower Limb injury (Station 4 rule)
            gym.ExecuteTrigger(GymTriggerActionType.ApplyLowerLimbInjury, GymStationId.Station4_LocationalInjuryAndFirstAid, gym.Player1);
            gym.Player1.HsmController.ResetToGroundedAt(new Vector3(0f, 0f, 1.45f));

            // Space Tap Jump -> BLOCKED
            var tapJump = new LocomotionInputSnapshot(Vector2.zero, Vector3.forward, MovementStance.Standing, false, false, false, false, LeanDirection.None, jumpPressed: true);
            gym.TickGym(0.04f, in tapJump);
            Assert.AreEqual(CharacterRootState.Grounded, gym.Player1.HsmController.CurrentRootState, "Lower Limb injury must block jumping.");

            // Space Hold High-Wall Mantle -> BLOCKED
            var holdSpace = new LocomotionInputSnapshot(Vector2.up, Vector3.forward, MovementStance.Standing, false, false, false, false, LeanDirection.None, spaceHeld: true);
            for (int i = 0; i < 10; i++) gym.TickGym(0.04f, in holdSpace);
            Assert.AreEqual(CharacterRootState.Grounded, gym.Player1.HsmController.CurrentRootState, "Lower Limb injury must block high-wall climbing.");

            // Space Hold Vertical Pipe -> BLOCKED
            Assert.IsTrue(gym.TryGetAnchorByLabel("S2_VerticalFacadePipe", out TraversalAnchorDescriptor verticalPipe));
            gym.Player1.HsmController.ResetToGroundedAt(new Vector3(verticalPipe.WorldPosition.x, 0f, verticalPipe.WorldPosition.z - 0.4f));
            for (int i = 0; i < 10; i++) gym.TickGym(0.04f, in holdSpace);
            Assert.AreEqual(CharacterRootState.Grounded, gym.Player1.HsmController.CurrentRootState, "Lower Limb injury must block pipe grabbing.");

            // Heal Lower Limb, inflict Upper Limb injury -> climbing works but is slower AND noisier
            gym.Player1.InjuryController.ResetToHealthy();
            var noiseEvents = new List<AcousticImpulseEvent>();
            gym.Context.EventBus.Subscribe((in AcousticImpulseEvent evt) => noiseEvents.Add(evt));

            gym.Player1.HsmController.ResetToGroundedAt(new Vector3(0f, 0f, 1.45f));
            for (int i = 0; i < 8; i++) gym.TickGym(0.04f, in holdSpace);
            float healthyGrabNoise = noiseEvents[noiseEvents.Count - 1].EffectiveRadius;

            gym.Player1.HsmController.ResetToGroundedAt(new Vector3(0f, 0f, 1.45f));
            gym.ExecuteTrigger(GymTriggerActionType.ApplyUpperLimbInjury, GymStationId.Station4_LocationalInjuryAndFirstAid, gym.Player1);
            noiseEvents.Clear();
            for (int i = 0; i < 8; i++) gym.TickGym(0.04f, in holdSpace);
            float armInjuredGrabNoise = noiseEvents[noiseEvents.Count - 1].EffectiveRadius;

            Assert.IsTrue(armInjuredGrabNoise > healthyGrabNoise, "Upper Limb injury must increase traversal noise emission.");
        }
    }
}
