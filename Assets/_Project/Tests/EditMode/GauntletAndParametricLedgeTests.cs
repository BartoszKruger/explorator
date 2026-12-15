using System.Collections.Generic;
using System.IO;
using Explorator.Config;
using Explorator.Core.Enums;
using Explorator.MechanicGym;
using Explorator.Modules.LocomotionAndTraversal;
using NUnit.Framework;
using UnityEngine;

namespace Explorator.Tests.EditMode
{
    public sealed class GauntletAndParametricLedgeTests
    {
        private static string BalanceJsonPath =>
            Path.Combine(Application.streamingAssetsPath, GameBalanceConfigProvider.DefaultRelativeJsonPath);

        [Test]
        public void LedgeHang_HardParametricClamping_NeverSlidesPastSMinOrSMaxIntoMidAir()
        {
            using var gym = new MechanicGymSimulationController(GameSessionMode.SinglePlayer, BalanceJsonPath);
            Assert.IsTrue(gym.TryGetAnchorByLabel("Gauntlet_S1_UpperLedge", out TraversalAnchorDescriptor upperLedge));

            var locoCfg = gym.Context.ConfigProvider.Current.LocomotionAndTraversal;
            float handSpan = Mathf.Max(locoCfg.LedgeEndSafeInset, locoCfg.CapsuleRadius + locoCfg.HandSpanHalfWidth);
            float expectedLen = Vector3.Distance(upperLedge.SegmentStart, upperLedge.SegmentEnd);
            float expectedSMin = handSpan;
            float expectedSMax = expectedLen - handSpan;

            // Attach directly to the isolated upper ledge
            gym.Player1.HsmController.ResetToGroundedAt(new Vector3(upperLedge.WorldPosition.x, 1.5f, upperLedge.WorldPosition.z - 0.55f));
            var holdSpace = new LocomotionInputSnapshot(Vector2.zero, Vector3.forward, MovementStance.Standing, false, false, false, false, LeanDirection.None, spaceHeld: true);
            for (int i = 0; i < 8; i++) gym.TickGym(0.04f, in holdSpace);
            Assert.AreEqual(upperLedge.AnchorEntityId, gym.Player1.TraversalController.ActiveAnchor.AnchorEntityId);

            // Hold D (Right) aggressively past the right end -> MUST clamp strictly at sMax, NEVER float into mid-air!
            var shimmyRight = new LocomotionInputSnapshot(Vector2.right, Vector3.forward, MovementStance.Standing, sprintHeld: true, false, false, false, LeanDirection.None);
            for (int i = 0; i < 120; i++)
            {
                gym.TickGym(0.05f, in shimmyRight);
                float s = gym.Player1.TraversalController.CurrentLedgeParametricS;
                Assert.IsTrue(s >= expectedSMin - 0.001f && s <= expectedSMax + 0.001f, $"1D parametric s={s} drifted outside [{expectedSMin}, {expectedSMax}]!");
            }
            Assert.AreEqual(expectedSMax, gym.Player1.TraversalController.CurrentLedgeParametricS, 0.02f);
            Assert.AreEqual(upperLedge.SegmentEnd.x - handSpan, gym.Player1.HsmController.ActiveIkAnchorPosition.x, 0.02f);

            // Hold A (Left) aggressively past the left end -> MUST clamp strictly at sMin, NEVER float into mid-air!
            var shimmyLeft = new LocomotionInputSnapshot(Vector2.left, Vector3.forward, MovementStance.Standing, sprintHeld: true, false, false, false, LeanDirection.None);
            for (int i = 0; i < 120; i++)
            {
                gym.TickGym(0.05f, in shimmyLeft);
                float s = gym.Player1.TraversalController.CurrentLedgeParametricS;
                Assert.IsTrue(s >= expectedSMin - 0.001f && s <= expectedSMax + 0.001f, $"1D parametric s={s} drifted outside [{expectedSMin}, {expectedSMax}]!");
            }
            Assert.AreEqual(expectedSMin, gym.Player1.TraversalController.CurrentLedgeParametricS, 0.02f);
            Assert.AreEqual(upperLedge.SegmentStart.x + handSpan, gym.Player1.HsmController.ActiveIkAnchorPosition.x, 0.02f);
        }

        [Test]
        public void GauntletStage2_PrecomputedLedgeGraph_WrapsContinuouslyAroundAll4FacesOfSquareBlock()
        {
            using var gym = new MechanicGymSimulationController(GameSessionMode.TwoPlayerCoop, BalanceJsonPath);
            Assert.IsTrue(gym.TryGetAnchorByLabel("Gauntlet_S2_Ledge_South", out TraversalAnchorDescriptor south));
            Assert.IsTrue(gym.TryGetAnchorByLabel("Gauntlet_S2_Ledge_East", out TraversalAnchorDescriptor east));
            Assert.IsTrue(gym.TryGetAnchorByLabel("Gauntlet_S2_Ledge_North", out TraversalAnchorDescriptor north));
            Assert.IsTrue(gym.TryGetAnchorByLabel("Gauntlet_S2_Ledge_West", out TraversalAnchorDescriptor west));

            // 1. Verify O(1) LedgeGraphBuilder precomputed all 4 bidirectional outer corner links at scene load!
            LedgeGraphBuilder graph = gym.Context.LocomotionModule.EnvironmentRegistry.LedgeGraph;
            Assert.IsFalse(graph.IsDirty, "LedgeGraphBuilder must be precomputed at scene initialization.");
            Assert.IsTrue(graph.TryGetNode(south.AnchorEntityId, out LedgeGraphNode southNode));
            Assert.IsTrue(southNode.RightCornerNeighbor.IsValid && southNode.RightCornerNeighbor.TargetAnchorId == east.AnchorEntityId);
            Assert.IsTrue(southNode.LeftCornerNeighbor.IsValid && southNode.LeftCornerNeighbor.TargetAnchorId == west.AnchorEntityId);

            // 2. Grab South face and hold D continuously -> complete 360-degree clockwise wrap: South -> East -> North -> West -> South!
            gym.Player1.HsmController.ResetToGroundedAt(new Vector3(south.WorldPosition.x, 0f, south.WorldPosition.z - 0.55f));
            var holdSpace = new LocomotionInputSnapshot(Vector2.zero, Vector3.forward, MovementStance.Standing, false, false, false, false, LeanDirection.None, spaceHeld: true);
            for (int i = 0; i < 8; i++) gym.TickGym(0.04f, in holdSpace);
            Assert.AreEqual(south.AnchorEntityId, gym.Player1.TraversalController.ActiveAnchor.AnchorEntityId);

            var shimmyRight = new LocomotionInputSnapshot(Vector2.right, Vector3.forward, MovementStance.Standing, false, false, false, false, LeanDirection.None);
            var visitedClockwise = new List<string>(8) { "South" };
            for (int i = 0; i < 420; i++)
            {
                gym.TickGym(0.05f, in shimmyRight);
                var activeId = gym.Player1.TraversalController.ActiveAnchor.AnchorEntityId;
                string face = activeId == south.AnchorEntityId ? "South"
                    : (activeId == east.AnchorEntityId ? "East"
                    : (activeId == north.AnchorEntityId ? "North"
                    : (activeId == west.AnchorEntityId ? "West" : "")));

                if (!string.IsNullOrEmpty(face) && visitedClockwise[visitedClockwise.Count - 1] != face)
                {
                    visitedClockwise.Add(face);
                    if (visitedClockwise.Count == 5) break;
                }
            }

            Assert.AreEqual(5, visitedClockwise.Count, $"Holding D must wrap around all 4 corners back to South (visited: {string.Join("->", visitedClockwise)}).");
            Assert.AreEqual("South", visitedClockwise[0]);
            Assert.AreEqual("East", visitedClockwise[1]);
            Assert.AreEqual("North", visitedClockwise[2]);
            Assert.AreEqual("West", visitedClockwise[3]);
            Assert.AreEqual("South", visitedClockwise[4]);

            // 3. Reverse to holding A continuously -> complete 360-degree counter-clockwise wrap: South -> West -> North -> East -> South!
            var shimmyLeft = new LocomotionInputSnapshot(Vector2.left, Vector3.forward, MovementStance.Standing, false, false, false, false, LeanDirection.None);
            var visitedCCW = new List<string>(8) { "South" };
            for (int i = 0; i < 420; i++)
            {
                gym.TickGym(0.05f, in shimmyLeft);
                var activeId = gym.Player1.TraversalController.ActiveAnchor.AnchorEntityId;
                string face = activeId == south.AnchorEntityId ? "South"
                    : (activeId == east.AnchorEntityId ? "East"
                    : (activeId == north.AnchorEntityId ? "North"
                    : (activeId == west.AnchorEntityId ? "West" : "")));

                if (!string.IsNullOrEmpty(face) && visitedCCW[visitedCCW.Count - 1] != face)
                {
                    visitedCCW.Add(face);
                    if (visitedCCW.Count == 5) break;
                }
            }

            Assert.AreEqual(5, visitedCCW.Count, $"Holding A must wrap back around all 4 corners to South (visited: {string.Join("->", visitedCCW)}).");
            Assert.AreEqual("West", visitedCCW[1]);
            Assert.AreEqual("North", visitedCCW[2]);
            Assert.AreEqual("East", visitedCCW[3]);
            Assert.AreEqual("South", visitedCCW[4]);
        }

        [Test]
        public void TacticalTraversalGauntlet_EndToEnd_Stages1Through5_PipeToLedge_Horiz_Upward_BackJump_AndTopOutShelf()
        {
            using var gym = new MechanicGymSimulationController(GameSessionMode.TwoPlayerCoop, BalanceJsonPath);
            Assert.IsTrue(gym.TryGetAnchorByLabel("Gauntlet_S1_VerticalPipe", out TraversalAnchorDescriptor s1Pipe));
            Assert.IsTrue(gym.TryGetAnchorByLabel("Gauntlet_S1_UpperLedge", out TraversalAnchorDescriptor s1Ledge));
            Assert.IsTrue(gym.TryGetAnchorByLabel("Gauntlet_S3_LedgeLeft", out TraversalAnchorDescriptor s3Left));
            Assert.IsTrue(gym.TryGetAnchorByLabel("Gauntlet_S3_LedgeRight", out TraversalAnchorDescriptor s3Right));
            Assert.IsTrue(gym.TryGetAnchorByLabel("Gauntlet_S4_LedgeUpper", out TraversalAnchorDescriptor s4Upper));
            Assert.IsTrue(gym.TryGetAnchorByLabel("Gauntlet_S5_BackLedge", out TraversalAnchorDescriptor s5Back));

            var holdSpace = new LocomotionInputSnapshot(Vector2.zero, Vector3.forward, MovementStance.Standing, false, false, false, false, LeanDirection.None, spaceHeld: true);
            var releaseSpace = new LocomotionInputSnapshot(Vector2.zero, Vector3.forward, MovementStance.Standing, false, false, false, false, LeanDirection.None, spaceHeld: false, spaceReleased: true);
            var idle = new LocomotionInputSnapshot(Vector2.zero, Vector3.forward, MovementStance.Standing, false, false, false, false, LeanDirection.None);

            // STAGE 1: Climb wall-mounted vertical pipe (Hold Space + W), then jump sideways (D + Space) onto adjacent ledge!
            gym.Player1.HsmController.ResetToGroundedAt(new Vector3(s1Pipe.WorldPosition.x, 0f, s1Pipe.WorldPosition.z - 0.55f));
            for (int i = 0; i < 8; i++) gym.TickGym(0.04f, in holdSpace);
            Assert.AreEqual(CharacterSubState.VerticalPipeClimb, gym.Player1.HsmController.CurrentSubState);
            gym.TickGym(0.04f, in releaseSpace);

            var climbUpW = new LocomotionInputSnapshot(Vector2.up, Vector3.forward, MovementStance.Standing, false, false, false, false, LeanDirection.None);
            for (int i = 0; i < 30; i++) gym.TickGym(0.05f, in climbUpW);
            Assert.IsTrue(gym.Player1.HsmController.ActiveIkAnchorPosition.y >= 2.4f, "W must climb up Stage 1 vertical pipe to upper ledge height.");

            var pipeJumpRight = new LocomotionInputSnapshot(Vector2.right, Vector3.forward, MovementStance.Standing, false, false, false, false, LeanDirection.None, jumpPressed: true, spaceHeld: true);
            gym.TickGym(0.04f, in pipeJumpRight);
            Assert.AreEqual(CharacterSubState.LedgeHorizontalJump, gym.Player1.HsmController.CurrentSubState, "D + Space on vertical pipe must leap onto adjacent Stage 1 ledge.");
            for (int i = 0; i < 20; i++) gym.TickGym(0.04f, in idle);
            Assert.AreEqual(CharacterSubState.LedgeHang, gym.Player1.HsmController.CurrentSubState);
            Assert.AreEqual(s1Ledge.AnchorEntityId, gym.Player1.TraversalController.ActiveAnchor.AnchorEntityId, "Must catch and hang cleanly on Stage 1 upper ledge.");

            // STAGE 3: Grab Left Ledge -> shimmy right -> D+Space jump Right -> A+Space jump back Left -> D+Space back Right!
            gym.Player1.HsmController.ResetToGroundedAt(new Vector3(s3Left.SegmentEnd.x - 0.5f, 0f, s3Left.WorldPosition.z - 0.55f));
            for (int i = 0; i < 8; i++) gym.TickGym(0.04f, in holdSpace);
            Assert.AreEqual(s3Left.AnchorEntityId, gym.Player1.TraversalController.ActiveAnchor.AnchorEntityId);
            gym.TickGym(0.04f, in releaseSpace);

            var jumpRight = new LocomotionInputSnapshot(Vector2.right, Vector3.forward, MovementStance.Standing, false, false, false, false, LeanDirection.None, jumpPressed: true, spaceHeld: true);
            gym.TickGym(0.04f, in jumpRight);
            Assert.AreEqual(CharacterSubState.LedgeHorizontalJump, gym.Player1.HsmController.CurrentSubState);
            for (int i = 0; i < 20; i++) gym.TickGym(0.04f, in idle);
            Assert.AreEqual(s3Right.AnchorEntityId, gym.Player1.TraversalController.ActiveAnchor.AnchorEntityId, "D + Space must jump onto Stage 3 Right Ledge.");

            var jumpLeft = new LocomotionInputSnapshot(Vector2.left, Vector3.forward, MovementStance.Standing, false, false, false, false, LeanDirection.None, jumpPressed: true, spaceHeld: true);
            gym.TickGym(0.04f, in jumpLeft);
            Assert.AreEqual(CharacterSubState.LedgeHorizontalJump, gym.Player1.HsmController.CurrentSubState);
            for (int i = 0; i < 20; i++) gym.TickGym(0.04f, in idle);
            Assert.AreEqual(s3Left.AnchorEntityId, gym.Player1.TraversalController.ActiveAnchor.AnchorEntityId, "A + Space must jump back onto Stage 3 Left Ledge.");

            // Return to Stage 3 Right Ledge
            gym.TickGym(0.04f, in jumpRight);
            for (int i = 0; i < 20; i++) gym.TickGym(0.04f, in idle);
            Assert.AreEqual(s3Right.AnchorEntityId, gym.Player1.TraversalController.ActiveAnchor.AnchorEntityId);

            // STAGE 4: Press Space (Neutral/W) on Stage 3 Right Ledge -> upward jump to Overhead Ledge directly above!
            var neutralSpace = new LocomotionInputSnapshot(Vector2.zero, Vector3.forward, MovementStance.Standing, false, false, false, false, LeanDirection.None, jumpPressed: true, spaceHeld: true);
            gym.TickGym(0.04f, in neutralSpace);
            Assert.AreEqual(CharacterSubState.LedgeDynamicJump, gym.Player1.HsmController.CurrentSubState);
            for (int i = 0; i < 20; i++) gym.TickGym(0.04f, in idle);
            Assert.AreEqual(s4Upper.AnchorEntityId, gym.Player1.TraversalController.ActiveAnchor.AnchorEntityId, "Space on Stage 3 Right Ledge must jump up onto Stage 4 Upper Ledge.");

            // STAGE 5: Hold S + Space on Stage 4 Upper Ledge -> backward jump onto opposing ledge behind -> Space tops out onto walkable top shelf!
            var backJumpS = new LocomotionInputSnapshot(Vector2.down, Vector3.forward, MovementStance.Standing, false, false, false, false, LeanDirection.None, jumpPressed: true, spaceHeld: true);
            gym.TickGym(0.04f, in backJumpS);
            Assert.AreEqual(CharacterSubState.LedgeDynamicJump, gym.Player1.HsmController.CurrentSubState, "S + Space on Stage 4 must initiate backward ledge jump.");
            for (int i = 0; i < 20; i++) gym.TickGym(0.04f, in idle);
            Assert.AreEqual(s5Back.AnchorEntityId, gym.Player1.TraversalController.ActiveAnchor.AnchorEntityId, "Must catch opposing Stage 5 Back Ledge.");

            // Neutral Space on Stage 5 Back Ledge (no higher ledge above) -> HighWallTopOut onto walkable 4.5m top shelf!
            gym.TickGym(0.04f, in neutralSpace);
            Assert.AreEqual(CharacterSubState.HighWallTopOut, gym.Player1.HsmController.CurrentSubState);
            for (int i = 0; i < 25; i++) gym.TickGym(0.04f, in idle);
            Assert.AreEqual(CharacterRootState.Grounded, gym.Player1.HsmController.CurrentRootState, "Must land grounded on Stage 5 walkable top shelf.");
            Assert.IsTrue(gym.Player1.HsmController.Position.y >= 4.4f, $"Must stand on 4.5m walkable top shelf (got y={gym.Player1.HsmController.Position.y}).");
        }
    }
}
