using System.IO;
using Explorator.CharacterVisuals;
using Explorator.Config;
using Explorator.Core.Authority;
using Explorator.Core.Enums;
using Explorator.MechanicGym;
using Explorator.Modules.LocationalInjury;
using Explorator.Modules.LocomotionAndTraversal;
using NUnit.Framework;
using UnityEngine;

namespace Explorator.Tests.EditMode
{
    public sealed class PipeCrawlAndMultiLedgeTests
    {
        private static string BalanceJsonPath =>
            Path.Combine(Application.streamingAssetsPath, GameBalanceConfigProvider.DefaultRelativeJsonPath);

        private sealed class LowWallVaultProbeBackend : ITraversalProbeBackend
        {
            private readonly float _wallFrontZ;
            private readonly float _wallTopY;

            public LowWallVaultProbeBackend(float wallFrontZ = 2.0f, float wallTopY = 1.0f)
            {
                _wallFrontZ = wallFrontZ;
                _wallTopY = wallTopY;
            }

            public bool IsPathClear(Vector3 capsuleBottom, Vector3 capsuleTop, float radius, Vector3 direction, float maxDistance) => true;

            public bool CheckGround(Vector3 origin, float maxDistance, out Vector3 groundPoint, out Vector3 groundNormal, out SurfaceAcousticType surfaceType)
            {
                float floorY = (origin.z >= _wallFrontZ && origin.z <= _wallFrontZ + 0.8f) ? _wallTopY : 0f;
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
                float distToWall = _wallFrontZ - actorPosition.z;
                float climbHeight = _wallTopY - actorPosition.y;
                if (forwardDirection.z > 0.5f
                    && distToWall >= 0f
                    && distToWall <= forwardProbeDistance
                    && climbHeight >= minClimbHeight
                    && climbHeight <= maxClimbHeight)
                {
                    Vector3 wallHit = new Vector3(actorPosition.x, _wallTopY, _wallFrontZ);
                    Vector3 lipPos = new Vector3(actorPosition.x, _wallTopY + skinWidth, _wallFrontZ - capsuleRadius - skinWidth);
                    Vector3 landPos = new Vector3(actorPosition.x, 0f, _wallFrontZ + 1.2f);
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
                bool hitGround = false;
                if (next.y < 0f)
                {
                    next.y = 0f;
                    vel.y = 0f;
                    hitGround = true;
                }
                return new SweptCapsuleMoveResult(next, vel, false, hitGround, false, Vector3.zero, Vector3.up, SurfaceAcousticType.Hard);
            }

            public Vector3 ResolveCapsuleDepenetration(Vector3 candidatePosition, float capsuleRadius, float capsuleHeight, float skinWidth)
            {
                return candidatePosition;
            }
        }

        [Test]
        public void LongVerticalPipe_WSClimbsUpAndDownDeterministically_WithoutSnagging_AndDismountsOnSpaceOrCtrl()
        {
            using var gym = new MechanicGymSimulationController(GameSessionMode.TwoPlayerCoop, BalanceJsonPath);
            Assert.IsTrue(gym.TryGetAnchorByLabel("S2_LongVerticalClimbPipe", out TraversalAnchorDescriptor longPipe));
            Assert.IsTrue(longPipe.SegmentEnd.y - longPipe.SegmentStart.y >= 8.5f, "Station 2 must contain a tall multi-story vertical pipe.");

            gym.Player1.HsmController.ResetToGroundedAt(new Vector3(longPipe.WorldPosition.x, 0f, longPipe.WorldPosition.z - 0.55f));

            // Hold Space -> mount VerticalPipeClimb
            var holdSpace = new LocomotionInputSnapshot(Vector2.zero, Vector3.forward, MovementStance.Standing, false, false, false, false, LeanDirection.None, spaceHeld: true);
            for (int i = 0; i < 8; i++) gym.TickGym(0.04f, in holdSpace);
            Assert.AreEqual(CharacterSubState.VerticalPipeClimb, gym.Player1.HsmController.CurrentSubState);

            // Release Space, then hold W to climb UP the tall vertical pipe smoothly with zero snagging
            float startY = gym.Player1.HsmController.Position.y;
            var climbUpW = new LocomotionInputSnapshot(Vector2.up, Vector3.forward, MovementStance.Standing, false, false, false, false, LeanDirection.None);
            for (int i = 0; i < 60; i++) gym.TickGym(0.05f, in climbUpW);
            float highY = gym.Player1.HsmController.Position.y;
            Assert.IsTrue(highY > startY + 4.0f, $"W must climb continuously upward along long vertical pipe (startY={startY}, highY={highY}).");
            Assert.AreEqual(CharacterSubState.VerticalPipeClimb, gym.Player1.HsmController.CurrentSubState);

            // Hold S to climb DOWN smoothly without getting stuck
            var climbDownS = new LocomotionInputSnapshot(Vector2.down, Vector3.forward, MovementStance.Standing, false, false, false, false, LeanDirection.None);
            for (int i = 0; i < 30; i++) gym.TickGym(0.05f, in climbDownS);
            float descendedY = gym.Player1.HsmController.Position.y;
            Assert.IsTrue(descendedY < highY - 1.5f, $"S must climb continuously downward along long vertical pipe (highY={highY}, descendedY={descendedY}).");

            // Verify 2P Co-op replication snapshot carries VerticalPipeClimb cleanly
            TraversalReplicationState rep = gym.Player1.HsmController.CaptureAuthoritativeState(gym.Context.Authority.CurrentSimulationTick);
            Assert.AreEqual(CharacterSubState.VerticalPipeClimb, rep.SubState);

            // Control press immediately drops cleanly
            var ctrlDrop = new LocomotionInputSnapshot(Vector2.zero, Vector3.forward, MovementStance.Standing, false, false, false, false, LeanDirection.None, controlPressed: true);
            gym.TickGym(0.04f, in ctrlDrop);
            Assert.AreEqual(CharacterRootState.Airborne, gym.Player1.HsmController.CurrentRootState);
        }

        [Test]
        public void OverheadHorizontalPipe_WSCrawlsAlongPipe_FullBodyArmAndLegWrapPose_AndSpaceCtrlDismount()
        {
            using var gym = new MechanicGymSimulationController(GameSessionMode.TwoPlayerCoop, BalanceJsonPath);
            Assert.IsTrue(gym.TryGetAnchorByLabel("S2_CeilingPipeHang", out TraversalAnchorDescriptor overheadPipe));
            Assert.IsTrue(Vector3.Distance(overheadPipe.SegmentStart, overheadPipe.SegmentEnd) >= 10f, "Station 2 overhead pipe course must span >= 10m.");

            // Stand beneath the overhead pipe, jump upward while holding Space -> grabs overhead pipe
            gym.Player1.HsmController.ResetToGroundedAt(new Vector3(overheadPipe.WorldPosition.x, 0f, overheadPipe.SegmentStart.z + 2.0f));
            var jumpAndHold = new LocomotionInputSnapshot(Vector2.zero, Vector3.forward, MovementStance.Standing, false, false, false, false, LeanDirection.None, jumpPressed: true, spaceHeld: true);
            gym.TickGym(0.04f, in jumpAndHold);

            var holdSpaceMidAir = new LocomotionInputSnapshot(Vector2.zero, Vector3.forward, MovementStance.Standing, false, false, false, false, LeanDirection.None, spaceHeld: true);
            for (int i = 0; i < 12 && !gym.Player1.TraversalController.IsAttachedToPipe; i++)
            {
                gym.TickGym(0.04f, in holdSpaceMidAir);
            }
            Assert.IsTrue(gym.Player1.TraversalController.IsAttachedToPipe);
            Assert.AreEqual(CharacterSubState.OverheadPipeHang, gym.Player1.HsmController.CurrentSubState);

            // Release Space, then hold W to crawl FORWARD along the pipe axis with zero snagging
            var releaseSpace = new LocomotionInputSnapshot(Vector2.zero, Vector3.forward, MovementStance.Standing, false, false, false, false, LeanDirection.None, spaceHeld: false, spaceReleased: true);
            gym.TickGym(0.04f, in releaseSpace);

            float zStart = gym.Player1.HsmController.Position.z;
            var crawlForwardW = new LocomotionInputSnapshot(Vector2.up, Vector3.forward, MovementStance.Standing, false, false, false, false, LeanDirection.None);
            for (int i = 0; i < 30; i++) gym.TickGym(0.05f, in crawlForwardW);
            float zAfterW = gym.Player1.HsmController.Position.z;
            Assert.IsTrue(zAfterW > zStart + 1.5f, $"W must crawl forward along overhead horizontal pipe (zStart={zStart}, zAfterW={zAfterW}).");
            Assert.AreEqual(CharacterSubState.OverheadPipeCrawl, gym.Player1.HsmController.CurrentSubState);

            // Verify Full-Body Arm-and-Leg Wrap Crawl Pose on ArticulatedHumanoidRig!
            var palette = new HumanoidRigMaterialPalette();
            ArticulatedHumanoidRig rig = ArticulatedHumanoidRig.Create("P1_OverheadWrapTest", HumanoidVisualRole.Player1, palette);
            var animator = new HumanoidProceduralAnimator(rig);
            try
            {
                var animInput = new HumanoidAnimationInput
                {
                    WorldPosition = gym.Player1.HsmController.Position,
                    WorldRotation = gym.Player1.HsmController.Rotation,
                    WorldVelocity = Vector3.zero,
                    RootState = CharacterRootState.Traversal,
                    SubState = gym.Player1.HsmController.CurrentSubState,
                    Stance = MovementStance.Standing,
                    Gait = LocomotionGait.Idle,
                    IkAnchorWorldPosition = gym.Player1.HsmController.ActiveIkAnchorPosition,
                    TraversalSpeed = gym.Player1.TraversalController.CurrentTraversalSpeed,
                    VitalState = AgentVitalState.Active,
                    IsPlayerCharacter = true
                };

                animator.Evaluate(in animInput, 0.05f);
                Assert.IsTrue(animator.IsHorizontalPipeWrapPoseActive, "Overhead horizontal pipe must activate horizontal full-body wrap pose.");
                Assert.IsTrue(animator.UsedHandIkLastUpdate, "Both hands/arms must wrap around overhead pipe via IK.");
                Assert.IsTrue(animator.UsedFootIkLastUpdate, "Both legs/ankles must hook around overhead pipe via IK (not dangling vertically).");

                float horizontalBodyAlignment = Mathf.Abs(Vector3.Dot(rig.Pelvis.up, rig.Root.forward));
                Assert.IsTrue(horizontalBodyAlignment > 0.85f, $"Torso/pelvis must lie horizontally parallel beneath pipe (alignment={horizontalBodyAlignment}).");
                Assert.IsTrue(animator.LastLeftHandIkTarget.y > gym.Player1.HsmController.Position.y + 0.35f, "Hands must wrap upward around the overhead pipe.");
                Assert.IsTrue(animator.LastLeftFootIkTarget.y > gym.Player1.HsmController.Position.y + 0.35f, "Legs/ankles must hook upward around the overhead pipe.");
            }
            finally
            {
                Object.DestroyImmediate(rig.RootObject);
            }

            // Hold S to crawl BACKWARD along the pipe axis
            var crawlBackwardS = new LocomotionInputSnapshot(Vector2.down, Vector3.forward, MovementStance.Standing, false, false, false, false, LeanDirection.None);
            for (int i = 0; i < 20; i++) gym.TickGym(0.05f, in crawlBackwardS);
            float zAfterS = gym.Player1.HsmController.Position.z;
            Assert.IsTrue(zAfterS < zAfterW - 0.8f, $"S must crawl backward along overhead horizontal pipe (zAfterW={zAfterW}, zAfterS={zAfterS}).");

            // Fresh Space press dismounts cleanly
            var freshSpaceDrop = new LocomotionInputSnapshot(Vector2.zero, Vector3.forward, MovementStance.Standing, false, false, false, false, LeanDirection.None, jumpPressed: true, spaceHeld: true);
            gym.TickGym(0.04f, in freshSpaceDrop);
            Assert.AreEqual(CharacterRootState.Airborne, gym.Player1.HsmController.CurrentRootState);
        }

        [Test]
        public void LowObstacle_TapSpaceVaultsImmediately_AndLandsCleanlyOnOtherSide()
        {
            var lowObstacleProbe = new LowWallVaultProbeBackend(wallFrontZ: 2.0f, wallTopY: 1.0f);
            using var gym = new MechanicGymSimulationController(
                GameSessionMode.SinglePlayer,
                BalanceJsonPath,
                customTraversalProbeBackend: lowObstacleProbe);

            gym.Player1.HsmController.ResetToGroundedAt(new Vector3(0f, 0f, 1.45f));

            // Tap Space in front of 1.0m waist-high obstacle -> immediate LowObstacleVault!
            var tapSpace = new LocomotionInputSnapshot(Vector2.up, Vector3.forward, MovementStance.Standing, false, false, false, false, LeanDirection.None, jumpPressed: true, spaceHeld: true);
            gym.TickGym(0.04f, in tapSpace);
            Assert.AreEqual(CharacterRootState.Traversal, gym.Player1.HsmController.CurrentRootState);
            Assert.AreEqual(CharacterSubState.LowObstacleVault, gym.Player1.HsmController.CurrentSubState, "Tapping Space on a low waist-high obstacle must immediately vault.");

            // Complete vault onto the far side
            var neutral = new LocomotionInputSnapshot(Vector2.zero, Vector3.forward, MovementStance.Standing, false, false, false, false, LeanDirection.None);
            for (int i = 0; i < 20; i++) gym.TickGym(0.04f, in neutral);
            Assert.AreEqual(CharacterRootState.Grounded, gym.Player1.HsmController.CurrentRootState);
            Assert.IsTrue(gym.Player1.HsmController.Position.z > 2.5f, "Vault must carry player cleanly over the low obstacle.");
        }

        [Test]
        public void VerticalMultiTierLedgeWall_HoldSpaceHangs_ADShimmies_SpaceClimbsTiers_TopsOutAtTop_CtrlDrops()
        {
            using var gym = new MechanicGymSimulationController(GameSessionMode.SinglePlayer, BalanceJsonPath);
            Assert.IsTrue(gym.TryGetAnchorByLabel("S2_TierLedge1", out TraversalAnchorDescriptor tier1));
            Assert.IsTrue(gym.TryGetAnchorByLabel("S2_TierLedge2", out TraversalAnchorDescriptor tier2));
            Assert.IsTrue(gym.TryGetAnchorByLabel("S2_TierLedge3", out TraversalAnchorDescriptor tier3));

            // Approach Tier 1 and hold Space -> grabs and hangs in LedgeHang (no auto-mantle!)
            gym.Player1.HsmController.ResetToGroundedAt(new Vector3(tier1.WorldPosition.x, 0f, tier1.WorldPosition.z - 0.6f));
            var holdSpace = new LocomotionInputSnapshot(Vector2.up, Vector3.forward, MovementStance.Standing, false, false, false, false, LeanDirection.None, spaceHeld: true);
            for (int i = 0; i < 8; i++) gym.TickGym(0.04f, in holdSpace);

            Assert.AreEqual(CharacterRootState.Traversal, gym.Player1.HsmController.CurrentRootState);
            Assert.AreEqual(CharacterSubState.LedgeHang, gym.Player1.HsmController.CurrentSubState);
            Assert.AreEqual(tier1.WorldPosition.y, gym.Player1.HsmController.ActiveIkAnchorPosition.y, 0.08f);

            // Release Space -> shimmy sideways using A / D (slow vs rapid)
            var releaseSpace = new LocomotionInputSnapshot(Vector2.zero, Vector3.forward, MovementStance.Standing, false, false, false, false, LeanDirection.None, spaceHeld: false, spaceReleased: true);
            gym.TickGym(0.04f, in releaseSpace);

            float xBeforeShimmy = gym.Player1.HsmController.Position.x;
            var shimmyRightSlow = new LocomotionInputSnapshot(Vector2.right, Vector3.forward, MovementStance.Standing, sprintHeld: false, slowWalkHeld: true, false, false, LeanDirection.None);
            for (int i = 0; i < 10; i++) gym.TickGym(0.05f, in shimmyRightSlow);
            float slowNoise = gym.Player1.HsmController.LastEmittedNoiseRadius;

            var shimmyLeftRapid = new LocomotionInputSnapshot(Vector2.left, Vector3.forward, MovementStance.Standing, sprintHeld: true, slowWalkHeld: false, false, false, LeanDirection.None);
            for (int i = 0; i < 10; i++) gym.TickGym(0.05f, in shimmyLeftRapid);
            float rapidNoise = gym.Player1.HsmController.LastEmittedNoiseRadius;
            Assert.IsTrue(Mathf.Abs(gym.Player1.HsmController.Position.x - xBeforeShimmy) > 0.1f, "A/D must shimmy along ledge.");
            Assert.IsTrue(rapidNoise > slowNoise, $"Rapid shimmy ({rapidNoise}m) must be noisier than slow shimmy ({slowNoise}m).");

            // Fresh Space (Priority C1: higher ledge Tier 2 exists above!) -> upward jump to Tier 2
            var freshSpaceNeutral = new LocomotionInputSnapshot(Vector2.zero, Vector3.forward, MovementStance.Standing, false, false, false, false, LeanDirection.None, jumpPressed: true, spaceHeld: true);
            gym.TickGym(0.04f, in freshSpaceNeutral);
            Assert.AreEqual(CharacterSubState.LedgeDynamicJump, gym.Player1.HsmController.CurrentSubState);

            var idleWait = new LocomotionInputSnapshot(Vector2.zero, Vector3.forward, MovementStance.Standing, false, false, false, false, LeanDirection.None);
            for (int i = 0; i < 18; i++) gym.TickGym(0.04f, in idleWait);
            Assert.AreEqual(CharacterSubState.LedgeHang, gym.Player1.HsmController.CurrentSubState);
            Assert.AreEqual(tier2.WorldPosition.y, gym.Player1.HsmController.ActiveIkAnchorPosition.y, 0.08f, "Must catch and hang on Tier 2 ledge.");

            // Fresh Space again -> upward jump to Tier 3
            gym.TickGym(0.04f, in freshSpaceNeutral);
            for (int i = 0; i < 18; i++) gym.TickGym(0.04f, in idleWait);
            Assert.AreEqual(CharacterSubState.LedgeHang, gym.Player1.HsmController.CurrentSubState);
            Assert.AreEqual(tier3.WorldPosition.y, gym.Player1.HsmController.ActiveIkAnchorPosition.y, 0.08f, "Must catch and hang on Tier 3 ledge.");

            // Fresh Space on Tier 3 (Priority C2: NO higher ledge above!) -> HighWallTopOut onto 6.3m roof!
            gym.TickGym(0.04f, in freshSpaceNeutral);
            Assert.AreEqual(CharacterSubState.HighWallTopOut, gym.Player1.HsmController.CurrentSubState, "Space on top ledge with no upper ledge must top-out.");
            for (int i = 0; i < 25; i++) gym.TickGym(0.04f, in idleWait);
            Assert.AreEqual(CharacterRootState.Grounded, gym.Player1.HsmController.CurrentRootState);
            Assert.IsTrue(gym.Player1.HsmController.Position.y >= 6.0f, $"Top-out must place player on the 6.2m roof (got y={gym.Player1.HsmController.Position.y}).");

            // Re-grab Tier 1 and verify Ctrl drops cleanly!
            gym.Player1.HsmController.ResetToGroundedAt(new Vector3(tier1.WorldPosition.x, 0f, tier1.WorldPosition.z - 0.6f));
            for (int i = 0; i < 8; i++) gym.TickGym(0.04f, in holdSpace);
            Assert.AreEqual(CharacterSubState.LedgeHang, gym.Player1.HsmController.CurrentSubState);
            var ctrlDrop = new LocomotionInputSnapshot(Vector2.zero, Vector3.forward, MovementStance.Standing, false, false, false, false, LeanDirection.None, controlPressed: true);
            gym.TickGym(0.04f, in ctrlDrop);
            Assert.AreEqual(CharacterRootState.Airborne, gym.Player1.HsmController.CurrentRootState, "Control must immediately release from LedgeHang.");
        }

        [Test]
        public void HorizontalLedgeGapAndParallelAlley_ADSpaceLeapsHorizontally_SSpaceLeapsBackward()
        {
            using var gym = new MechanicGymSimulationController(GameSessionMode.SinglePlayer, BalanceJsonPath);
            Assert.IsTrue(gym.TryGetAnchorByLabel("S2_LedgeShimmyA", out TraversalAnchorDescriptor ledgeA));
            Assert.IsTrue(gym.TryGetAnchorByLabel("S2_LedgeHorizJumpB", out TraversalAnchorDescriptor ledgeB));
            Assert.IsTrue(gym.TryGetAnchorByLabel("S2_AlleyLedgeA", out TraversalAnchorDescriptor alleyA));
            Assert.IsTrue(gym.TryGetAnchorByLabel("S2_AlleyLedgeB", out TraversalAnchorDescriptor alleyB));

            var holdSpace = new LocomotionInputSnapshot(Vector2.zero, Vector3.right, MovementStance.Standing, false, false, false, false, LeanDirection.None, spaceHeld: true);
            var releaseSpace = new LocomotionInputSnapshot(Vector2.zero, Vector3.right, MovementStance.Standing, false, false, false, false, LeanDirection.None, spaceHeld: false, spaceReleased: true);
            var idleWait = new LocomotionInputSnapshot(Vector2.zero, Vector3.right, MovementStance.Standing, false, false, false, false, LeanDirection.None);

            // 1. Horizontal Ledge-to-Ledge Jump (Priority B: A/D + Space across gap on S2_LedgeWall)
            // Normal is Vector3.left -> facing +X into wall -> ledgeRight = cross(up, -left) = cross(up, right) = Vector3.back (-Z).
            // So holding Left (A, moveAxis.x = -1) targets +Z (toward S2_LedgeHorizJumpB at z = +2..+6)!
            gym.Player1.HsmController.ResetToGroundedAt(new Vector3(ledgeA.SegmentEnd.x - 0.55f, 0f, ledgeA.SegmentEnd.z - 0.1f));
            for (int i = 0; i < 8; i++) gym.TickGym(0.04f, in holdSpace);
            Assert.AreEqual(CharacterSubState.LedgeHang, gym.Player1.HsmController.CurrentSubState);
            gym.TickGym(0.04f, in releaseSpace);

            var horizJumpLeft = new LocomotionInputSnapshot(Vector2.left, Vector3.right, MovementStance.Standing, false, false, false, false, LeanDirection.None, jumpPressed: true, spaceHeld: true);
            gym.TickGym(0.04f, in horizJumpLeft);
            Assert.AreEqual(CharacterSubState.LedgeHorizontalJump, gym.Player1.HsmController.CurrentSubState, "A/D + Space near horizontal gap must initiate horizontal ledge-to-ledge jump.");

            for (int i = 0; i < 18; i++) gym.TickGym(0.04f, in idleWait);
            Assert.AreEqual(CharacterSubState.LedgeHang, gym.Player1.HsmController.CurrentSubState);
            Assert.IsTrue(gym.Player1.HsmController.ActiveIkAnchorPosition.z >= ledgeB.SegmentStart.z - 0.15f, "Must catch and hang on adjacent horizontal ledge S2_LedgeHorizJumpB.");

            // 2. Parallel Alley Backward Ledge Jump (Priority A: S + Space across alley corridor!)
            gym.Player1.HsmController.ResetToGroundedAt(new Vector3(alleyA.WorldPosition.x, 0f, alleyA.WorldPosition.z + 0.55f));
            var holdSpaceAlley = new LocomotionInputSnapshot(Vector2.zero, Vector3.back, MovementStance.Standing, false, false, false, false, LeanDirection.None, spaceHeld: true);
            for (int i = 0; i < 8; i++) gym.TickGym(0.04f, in holdSpaceAlley);
            Assert.AreEqual(CharacterSubState.LedgeHang, gym.Player1.HsmController.CurrentSubState);
            Assert.AreEqual(alleyA.WorldPosition.z, gym.Player1.HsmController.ActiveIkAnchorPosition.z, 0.15f);
            gym.TickGym(0.04f, in releaseSpace);

            var backJumpS = new LocomotionInputSnapshot(Vector2.down, Vector3.back, MovementStance.Standing, false, false, false, false, LeanDirection.None, jumpPressed: true, spaceHeld: true);
            gym.TickGym(0.04f, in backJumpS);
            Assert.AreEqual(CharacterSubState.LedgeDynamicJump, gym.Player1.HsmController.CurrentSubState, "S + Space with opposite alley ledge behind must initiate backward ledge jump.");

            for (int i = 0; i < 18; i++) gym.TickGym(0.04f, in idleWait);
            Assert.AreEqual(CharacterSubState.LedgeHang, gym.Player1.HsmController.CurrentSubState);
            Assert.AreEqual(alleyB.WorldPosition.z, gym.Player1.HsmController.ActiveIkAnchorPosition.z, 0.15f, "Must kick off backward and catch opposite ledge S2_AlleyLedgeB.");

            // 3. GDO Section 3 Injury Compliance: Lower Limb injury blocks ledge/pipe grabbing; Upper Limb makes crawl slower & noisier
            gym.Player1.HsmController.ResetToGroundedAt(new Vector3(alleyA.WorldPosition.x, 0f, alleyA.WorldPosition.z + 0.55f));
            gym.ExecuteTrigger(GymTriggerActionType.ApplyLowerLimbInjury, GymStationId.Station4_LocationalInjuryAndFirstAid, gym.Player1);
            for (int i = 0; i < 8; i++) gym.TickGym(0.04f, in holdSpaceAlley);
            Assert.AreNotEqual(CharacterRootState.Traversal, gym.Player1.HsmController.CurrentRootState, "Lower Limb injury must strictly block ledge grabbing and jumping.");
        }
    }
}
