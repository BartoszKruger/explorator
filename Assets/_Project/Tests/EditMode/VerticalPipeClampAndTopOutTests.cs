using System.Collections.Generic;
using System.IO;
using Explorator.CharacterVisuals;
using Explorator.Config;
using Explorator.Core.Authority;
using Explorator.Core.Enums;
using Explorator.MechanicGym;
using Explorator.Modules.LocomotionAndTraversal;
using NUnit.Framework;
using UnityEngine;

namespace Explorator.Tests.EditMode
{
    public sealed class VerticalPipeClampAndTopOutTests
    {
        private static string BalanceJsonPath =>
            Path.Combine(Application.streamingAssetsPath, GameBalanceConfigProvider.DefaultRelativeJsonPath);

        private sealed class BlueprintRoofSurfaceProbeBackend : ITraversalProbeBackend
        {
            private readonly List<Bounds> _solidBlocks = new List<Bounds>(128);

            public BlueprintRoofSurfaceProbeBackend(MechanicGymLayoutBlueprint blueprint)
            {
                for (int i = 0; i < blueprint.GeometryBlocks.Count; i++)
                {
                    GreyboxBlockSpec b = blueprint.GeometryBlocks[i];
                    if (b.IsTriggerColliderOnly
                        || b.Category == GreyboxVisualCategory.Pipe
                        || b.Category == GreyboxVisualCategory.Ledge
                        || b.Category == GreyboxVisualCategory.TriggerZone)
                    {
                        continue;
                    }
                    _solidBlocks.Add(new Bounds { center = b.Center, extents = b.Size * 0.5f });
                }
            }

            public bool IsPathClear(Vector3 capsuleBottom, Vector3 capsuleTop, float radius, Vector3 direction, float maxDistance) => true;

            public bool CheckGround(Vector3 origin, float maxDistance, out Vector3 groundPoint, out Vector3 groundNormal, out SurfaceAcousticType surfaceType)
            {
                float bestY = float.MinValue;
                bool found = false;
                for (int i = 0; i < _solidBlocks.Count; i++)
                {
                    Bounds b = _solidBlocks[i];
                    if (origin.x >= b.min.x && origin.x <= b.max.x && origin.z >= b.min.z && origin.z <= b.max.z)
                    {
                        float topY = b.max.y;
                        if (topY <= origin.y + 0.05f && origin.y - topY <= maxDistance && topY > bestY)
                        {
                            bestY = topY;
                            found = true;
                        }
                    }
                }

                if (found)
                {
                    groundPoint = new Vector3(origin.x, bestY, origin.z);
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

            public SweptCapsuleMoveResult MoveAndSlideCapsule(
                Vector3 startPosition, Vector3 displacement, Vector3 currentVelocity, float capsuleRadius, float capsuleHeight,
                float skinWidth, int maxIterations, float maxSlopeAngleDegrees)
            {
                return new SweptCapsuleMoveResult(startPosition + displacement, currentVelocity, false, false, false, Vector3.zero, Vector3.up, SurfaceAcousticType.Hard);
            }

            public Vector3 ResolveCapsuleDepenetration(Vector3 candidatePosition, float capsuleRadius, float capsuleHeight, float skinWidth) => candidatePosition;
        }

        [Test]
        public void VerticalPipe_TopAndBottomClamping_NeverSticksOutAbovePipeCap_AndClampsHandIK()
        {
            using var gym = new MechanicGymSimulationController(GameSessionMode.TwoPlayerCoop, BalanceJsonPath);
            Assert.IsTrue(gym.TryGetAnchorByLabel("Gauntlet_S1_VerticalPipe", out TraversalAnchorDescriptor s1Pipe));

            var locoCfg = gym.Context.ConfigProvider.Current.LocomotionAndTraversal;
            float pipeBottomY = Mathf.Min(s1Pipe.SegmentStart.y, s1Pipe.SegmentEnd.y);
            float pipeTopY = Mathf.Max(s1Pipe.SegmentStart.y, s1Pipe.SegmentEnd.y);
            float expectedMinRootY = pipeBottomY + locoCfg.VerticalPipeBottomFootOffset;
            float expectedMaxRootY = pipeTopY - locoCfg.VerticalPipeTopHandReachOffset;

            // Mount vertical pipe and hold W aggressively well past top of pipe
            gym.Player1.HsmController.ResetToGroundedAt(new Vector3(s1Pipe.WorldPosition.x, 0f, s1Pipe.WorldPosition.z - 0.55f));
            var holdSpace = new LocomotionInputSnapshot(Vector2.zero, Vector3.forward, MovementStance.Standing, false, false, false, false, LeanDirection.None, spaceHeld: true);
            for (int i = 0; i < 8; i++) gym.TickGym(0.04f, in holdSpace);
            Assert.AreEqual(CharacterSubState.VerticalPipeClimb, gym.Player1.HsmController.CurrentSubState);

            var climbUpW = new LocomotionInputSnapshot(Vector2.up, Vector3.forward, MovementStance.Standing, false, false, false, false, LeanDirection.None);
            for (int i = 0; i < 120; i++)
            {
                gym.TickGym(0.05f, in climbUpW);
                Assert.IsTrue(gym.Player1.HsmController.Position.y <= expectedMaxRootY + 0.005f,
                    $"Character root Y ({gym.Player1.HsmController.Position.y}) MUST NOT exceed pipeTopY - topHandReachOffset ({expectedMaxRootY})!");
                Assert.IsTrue(gym.Player1.HsmController.ActiveIkAnchorPosition.y <= pipeTopY + 0.005f,
                    $"Upper hand anchor Y ({gym.Player1.HsmController.ActiveIkAnchorPosition.y}) MUST NOT exceed pipeTopY ({pipeTopY})!");
            }
            Assert.AreEqual(expectedMaxRootY, gym.Player1.HsmController.Position.y, 0.02f);

            // Verify ArticulatedHumanoidRig Hand IK targets stay physically <= pipeTopY at max upward W!
            var palette = new HumanoidRigMaterialPalette();
            ArticulatedHumanoidRig rig = ArticulatedHumanoidRig.Create("P1_PipeTopClampRig", HumanoidVisualRole.Player1, palette);
            var animator = new HumanoidProceduralAnimator(rig);
            try
            {
                var animIn = new HumanoidAnimationInput
                {
                    WorldPosition = gym.Player1.HsmController.Position,
                    WorldRotation = gym.Player1.HsmController.Rotation,
                    RootState = CharacterRootState.Traversal,
                    SubState = CharacterSubState.VerticalPipeClimb,
                    IkAnchorWorldPosition = gym.Player1.HsmController.ActiveIkAnchorPosition,
                    TraversalSpeed = gym.Player1.TraversalController.CurrentTraversalSpeed,
                    VitalState = AgentVitalState.Active,
                    IsPlayerCharacter = true
                };
                animator.Evaluate(in animIn, 0.05f);
                Assert.IsTrue(animator.UsedHandIkLastUpdate && animator.UsedFootIkLastUpdate);
                Assert.IsTrue(animator.LastLeftHandIkTarget.y <= pipeTopY + 0.02f, $"Left hand IK ({animator.LastLeftHandIkTarget.y}) must stay <= pipeTopY ({pipeTopY}).");
                Assert.IsTrue(animator.LastRightHandIkTarget.y <= pipeTopY + 0.02f, $"Right hand IK ({animator.LastRightHandIkTarget.y}) must stay <= pipeTopY ({pipeTopY}).");
            }
            finally
            {
                Object.DestroyImmediate(rig.RootObject);
            }

            // Hold S aggressively downward -> clamps strictly at pipeBottomY + bottomFootOffset
            var climbDownS = new LocomotionInputSnapshot(Vector2.down, Vector3.forward, MovementStance.Standing, false, false, false, false, LeanDirection.None);
            for (int i = 0; i < 100; i++)
            {
                gym.TickGym(0.05f, in climbDownS);
                Assert.IsTrue(gym.Player1.HsmController.Position.y >= expectedMinRootY - 0.005f,
                    $"Character root Y ({gym.Player1.HsmController.Position.y}) must not drop below pipeBottomY + bottomFootOffset ({expectedMinRootY}).");
            }
            Assert.AreEqual(expectedMinRootY, gym.Player1.HsmController.Position.y, 0.02f);
        }

        [Test]
        public void VerticalPipe_SpaceAtTop_ExecutesPipeToWallTopOut_LandsGroundedOnWallTop_AndReplicatesInCoop()
        {
            var blueprint = MechanicGymLayoutBlueprint.BuildDefault();
            var roofProbe = new BlueprintRoofSurfaceProbeBackend(blueprint);
            using var gym = new MechanicGymSimulationController(GameSessionMode.TwoPlayerCoop, BalanceJsonPath, customTraversalProbeBackend: roofProbe);

            // Test 1: Gauntlet Stage 1 Vertical Pipe (pipeTopY = 4.6m) -> Top-Out onto Gauntlet_S1_Wall (top = 5.0m)!
            Assert.IsTrue(gym.TryGetAnchorByLabel("Gauntlet_S1_VerticalPipe", out TraversalAnchorDescriptor s1Pipe));
            gym.Player1.HsmController.ResetToGroundedAt(new Vector3(s1Pipe.WorldPosition.x, 0f, s1Pipe.WorldPosition.z - 0.55f));

            var holdSpace = new LocomotionInputSnapshot(Vector2.zero, Vector3.forward, MovementStance.Standing, false, false, false, false, LeanDirection.None, spaceHeld: true);
            var releaseSpace = new LocomotionInputSnapshot(Vector2.zero, Vector3.forward, MovementStance.Standing, false, false, false, false, LeanDirection.None, spaceHeld: false, spaceReleased: true);
            var climbUpW = new LocomotionInputSnapshot(Vector2.up, Vector3.forward, MovementStance.Standing, false, false, false, false, LeanDirection.None);
            var idle = new LocomotionInputSnapshot(Vector2.zero, Vector3.forward, MovementStance.Standing, false, false, false, false, LeanDirection.None);

            for (int i = 0; i < 8; i++) gym.TickGym(0.04f, in holdSpace);
            gym.TickGym(0.04f, in releaseSpace);

            // Climb all the way to the clamped top of the pipe
            for (int i = 0; i < 70; i++) gym.TickGym(0.05f, in climbUpW);

            // Press W + Space at top of pipe -> Priority 1 executes PipeToWallTopOut!
            var topOutSpace = new LocomotionInputSnapshot(Vector2.up, Vector3.forward, MovementStance.Standing, false, false, false, false, LeanDirection.None, jumpPressed: true, spaceHeld: true);
            gym.TickGym(0.04f, in topOutSpace);
            Assert.AreEqual(CharacterSubState.PipeToWallTopOut, gym.Player1.HsmController.CurrentSubState,
                "Pressing Space near top of wall-mounted vertical pipe must initiate PipeToWallTopOut.");

            // Verify 2P Co-op replication snapshot carries PipeToWallTopOut cleanly
            TraversalReplicationState rep = gym.Player1.HsmController.CaptureAuthoritativeState(gym.Context.Authority.CurrentSimulationTick);
            Assert.AreEqual(CharacterSubState.PipeToWallTopOut, rep.SubState);

            // Finish top-out -> hands off cleanly to Grounded on top of Gauntlet_S1_Wall (y = 5.0m)!
            for (int i = 0; i < 30; i++) gym.TickGym(0.04f, in idle);
            Assert.AreEqual(CharacterRootState.Grounded, gym.Player1.HsmController.CurrentRootState, "PipeToWallTopOut must finish Grounded on wall top.");
            Assert.IsFalse(gym.Player1.TraversalController.IsAttachedToPipe);
            Assert.AreEqual(5.0f, gym.Player1.HsmController.Position.y, 0.08f, "Must stand solidly on the 5.0m Gauntlet_S1_Wall top deck.");
            Assert.IsTrue(gym.Player1.HsmController.Position.z >= 4.0f && gym.Player1.HsmController.Position.z <= 6.0f,
                $"Landing Z ({gym.Player1.HsmController.Position.z}) must be safely on Gauntlet_S1_Wall [4.0, 6.0].");

            // Test 2: Station 2 Long Vertical Climb Pipe (pipeTopY = 9.7m) -> Neutral Space tops out onto 10.0m tower roof!
            Assert.IsTrue(gym.TryGetAnchorByLabel("S2_LongVerticalClimbPipe", out TraversalAnchorDescriptor longPipe));
            gym.Player1.HsmController.ResetToGroundedAt(new Vector3(longPipe.WorldPosition.x, 0f, longPipe.WorldPosition.z - 0.55f));
            for (int i = 0; i < 8; i++) gym.TickGym(0.04f, in holdSpace);
            gym.TickGym(0.04f, in releaseSpace);
            for (int i = 0; i < 120; i++) gym.TickGym(0.05f, in climbUpW);

            var neutralSpace = new LocomotionInputSnapshot(Vector2.zero, Vector3.forward, MovementStance.Standing, false, false, false, false, LeanDirection.None, jumpPressed: true, spaceHeld: true);
            gym.TickGym(0.04f, in neutralSpace);
            Assert.AreEqual(CharacterSubState.PipeToWallTopOut, gym.Player1.HsmController.CurrentSubState,
                "Neutral Space at top of S2_LongVerticalClimbPipe must top-out onto 10.0m tower roof.");

            for (int i = 0; i < 30; i++) gym.TickGym(0.04f, in idle);
            Assert.AreEqual(CharacterRootState.Grounded, gym.Player1.HsmController.CurrentRootState);
            Assert.AreEqual(10.0f, gym.Player1.HsmController.Position.y, 0.1f, "Must stand solidly on 10.0m S2_TallPipeTower roof.");
        }

        [Test]
        public void VerticalPipe_PriorityFallback_MidPipeLedgeCatch_Dismount_AndUpperLimbInjuryPenalty()
        {
            var blueprint = MechanicGymLayoutBlueprint.BuildDefault();
            var roofProbe = new BlueprintRoofSurfaceProbeBackend(blueprint);
            using var gym = new MechanicGymSimulationController(GameSessionMode.SinglePlayer, BalanceJsonPath, customTraversalProbeBackend: roofProbe);

            Assert.IsTrue(gym.TryGetAnchorByLabel("Gauntlet_S1_VerticalPipe", out TraversalAnchorDescriptor s1Pipe));
            Assert.IsTrue(gym.TryGetAnchorByLabel("Gauntlet_S1_UpperLedge", out TraversalAnchorDescriptor s1Ledge));

            var holdSpace = new LocomotionInputSnapshot(Vector2.zero, Vector3.forward, MovementStance.Standing, false, false, false, false, LeanDirection.None, spaceHeld: true);
            var releaseSpace = new LocomotionInputSnapshot(Vector2.zero, Vector3.forward, MovementStance.Standing, false, false, false, false, LeanDirection.None, spaceHeld: false, spaceReleased: true);
            var climbUpW = new LocomotionInputSnapshot(Vector2.up, Vector3.forward, MovementStance.Standing, false, false, false, false, LeanDirection.None);
            var idle = new LocomotionInputSnapshot(Vector2.zero, Vector3.forward, MovementStance.Standing, false, false, false, false, LeanDirection.None);

            // 1. Mid-pipe neutral Space (wall top 5.0m is > maxDeltaY away!) -> Priority 3 dismounts cleanly!
            gym.Player1.HsmController.ResetToGroundedAt(new Vector3(s1Pipe.WorldPosition.x, 0f, s1Pipe.WorldPosition.z - 0.55f));
            for (int i = 0; i < 8; i++) gym.TickGym(0.04f, in holdSpace);
            gym.TickGym(0.04f, in releaseSpace);

            var neutralSpace = new LocomotionInputSnapshot(Vector2.zero, Vector3.forward, MovementStance.Standing, false, false, false, false, LeanDirection.None, jumpPressed: true, spaceHeld: true);
            gym.TickGym(0.04f, in neutralSpace);
            Assert.AreEqual(CharacterRootState.Airborne, gym.Player1.HsmController.CurrentRootState, "Neutral Space at bottom of pipe (far from roof) must dismount.");

            // 2. Climb to mid-upper height -> D + Space executes Priority 2 (PipeToLedgeHang -> catches Gauntlet_S1_UpperLedge!)
            gym.Player1.HsmController.ResetToGroundedAt(new Vector3(s1Pipe.WorldPosition.x, 0f, s1Pipe.WorldPosition.z - 0.55f));
            for (int i = 0; i < 8; i++) gym.TickGym(0.04f, in holdSpace);
            gym.TickGym(0.04f, in releaseSpace);
            for (int i = 0; i < 18; i++) gym.TickGym(0.05f, in climbUpW);

            var jumpRightToLedge = new LocomotionInputSnapshot(Vector2.right, Vector3.forward, MovementStance.Standing, false, false, false, false, LeanDirection.None, jumpPressed: true, spaceHeld: true);
            gym.TickGym(0.04f, in jumpRightToLedge);
            Assert.AreEqual(CharacterSubState.LedgeHorizontalJump, gym.Player1.HsmController.CurrentSubState);
            for (int i = 0; i < 20; i++) gym.TickGym(0.04f, in idle);
            Assert.AreEqual(s1Ledge.AnchorEntityId, gym.Player1.TraversalController.ActiveAnchor.AnchorEntityId);

            // 3. Control at top of pipe ALWAYS dismounts immediately even when wall top-out is in reach!
            gym.Player1.HsmController.ResetToGroundedAt(new Vector3(s1Pipe.WorldPosition.x, 0f, s1Pipe.WorldPosition.z - 0.55f));
            for (int i = 0; i < 8; i++) gym.TickGym(0.04f, in holdSpace);
            gym.TickGym(0.04f, in releaseSpace);
            for (int i = 0; i < 70; i++) gym.TickGym(0.05f, in climbUpW);

            var ctrlDrop = new LocomotionInputSnapshot(Vector2.zero, Vector3.forward, MovementStance.Standing, false, false, false, false, LeanDirection.None, controlPressed: true);
            gym.TickGym(0.04f, in ctrlDrop);
            Assert.AreEqual(CharacterRootState.Airborne, gym.Player1.HsmController.CurrentRootState, "Control must immediately dismount pipe at any height.");
        }
    }
}
