using System.Collections.Generic;
using System.IO;
using Explorator.CharacterVisuals;
using Explorator.Config;
using Explorator.Core.Authority;
using Explorator.Core.Enums;
using Explorator.Core.Events;
using Explorator.MechanicGym;
using Explorator.Modules.LocomotionAndTraversal;
using NUnit.Framework;
using UnityEngine;

namespace Explorator.Tests.EditMode
{
    public sealed class ControlLedgeDescentTests
    {
        private static string BalanceJsonPath =>
            Path.Combine(Application.streamingAssetsPath, GameBalanceConfigProvider.DefaultRelativeJsonPath);

        [Test]
        public void TopDownEdgeMount_HoldControlAtShelfEdge_MountsCleanly_AndInputLatchPreventsImmediateDrop()
        {
            using var gym = new MechanicGymSimulationController(GameSessionMode.TwoPlayerCoop, BalanceJsonPath);
            Assert.IsTrue(gym.TryGetAnchorByLabel("Gauntlet_S5_BackLedge", out TraversalAnchorDescriptor topLedge));

            // Stand on top of Stage 5 walkable shelf (y = 4.5m) facing +Z toward the drop-off edge (z = 17.55)
            gym.Player1.HsmController.ResetToGroundedAt(new Vector3(21.0f, 4.5f, 17.0f));

            // Move toward the drop-off edge while holding Control -> LedgeTopEdgeMount!
            var approachEdgeHoldCtrl = new LocomotionInputSnapshot(
                Vector2.up, Vector3.forward, MovementStance.Crouching, false, false, false, false, LeanDirection.None,
                controlPressed: true, controlHeld: true);
            gym.TickGym(0.04f, in approachEdgeHoldCtrl);

            Assert.AreEqual(CharacterRootState.Traversal, gym.Player1.HsmController.CurrentRootState);
            Assert.AreEqual(CharacterSubState.LedgeTopEdgeMount, gym.Player1.HsmController.CurrentSubState, "Approaching top edge while holding Control must initiate LedgeTopEdgeMount.");

            // Verify 2P Co-op replication and Hand/Foot IK during LedgeTopEdgeMount
            TraversalReplicationState rep = gym.Player1.HsmController.CaptureAuthoritativeState(gym.Context.Authority.CurrentSimulationTick);
            Assert.AreEqual(CharacterSubState.LedgeTopEdgeMount, rep.SubState);

            var palette = new HumanoidRigMaterialPalette();
            ArticulatedHumanoidRig rig = ArticulatedHumanoidRig.Create("P1_TopEdgeMountAnim", HumanoidVisualRole.Player1, palette);
            var animator = new HumanoidProceduralAnimator(rig);
            try
            {
                var animInput = new HumanoidAnimationInput
                {
                    WorldPosition = gym.Player1.HsmController.Position,
                    WorldRotation = gym.Player1.HsmController.Rotation,
                    RootState = CharacterRootState.Traversal,
                    SubState = CharacterSubState.LedgeTopEdgeMount,
                    NormalizedActionProgress = 0.5f,
                    IkAnchorWorldPosition = gym.Player1.HsmController.ActiveIkAnchorPosition,
                    VitalState = AgentVitalState.Active,
                    IsPlayerCharacter = true
                };
                animator.Evaluate(in animInput, 0.04f);
                Assert.IsTrue(animator.UsedHandIkLastUpdate && animator.UsedFootIkLastUpdate, "LedgeTopEdgeMount must drive both Hand & Foot IK.");
            }
            finally
            {
                Object.DestroyImmediate(rig.RootObject);
            }

            // CRITICAL INPUT LATCH SAFETY: Keep holding Control continuously past controlDropHoldThresholdSec (1.2s total)!
            // Character MUST finish mount into LedgeHang on Gauntlet_S5_BackLedge and NOT drop to the ground!
            var keepHoldingCtrl = new LocomotionInputSnapshot(
                Vector2.zero, Vector3.forward, MovementStance.Crouching, false, false, false, false, LeanDirection.None,
                controlHeld: true);
            for (int i = 0; i < 30; i++)
            {
                gym.TickGym(0.04f, in keepHoldingCtrl);
            }

            Assert.AreEqual(CharacterRootState.Traversal, gym.Player1.HsmController.CurrentRootState, "Continuous Control hold from top-edge mount MUST NOT cause immediate drop.");
            Assert.AreEqual(CharacterSubState.LedgeHang, gym.Player1.HsmController.CurrentSubState);
            Assert.AreEqual(topLedge.AnchorEntityId, gym.Player1.TraversalController.ActiveAnchor.AnchorEntityId);
            Assert.IsFalse(gym.Player1.HsmController.BypassLedgeCatch);
        }

        [Test]
        public void TapControl_DropsSingleTierAndCatchesMiddleThenBottomLedge_AndDropsToGroundWhenNoneBelow()
        {
            using var gym = new MechanicGymSimulationController(GameSessionMode.TwoPlayerCoop, BalanceJsonPath);
            Assert.IsTrue(gym.TryGetAnchorByLabel("Gauntlet_S5_BackLedge", out TraversalAnchorDescriptor topLedge));
            Assert.IsTrue(gym.TryGetAnchorByLabel("Gauntlet_S5_MidLedge", out TraversalAnchorDescriptor midLedge));
            Assert.IsTrue(gym.TryGetAnchorByLabel("Gauntlet_S5_LowLedge", out TraversalAnchorDescriptor lowLedge));

            var emittedNoise = new List<AcousticImpulseEvent>();
            gym.Context.EventBus.Subscribe((in AcousticImpulseEvent evt) => emittedNoise.Add(evt));

            // Mount Top Ledge from the 4.5m walkable shelf, then release Control cleanly
            gym.Player1.HsmController.ResetToGroundedAt(new Vector3(21.0f, 4.5f, 17.0f));
            var mountTop = new LocomotionInputSnapshot(Vector2.up, Vector3.forward, MovementStance.Standing, false, false, false, false, LeanDirection.None, controlPressed: true, controlHeld: true);
            gym.TickGym(0.04f, in mountTop);
            var idle = new LocomotionInputSnapshot(Vector2.zero, Vector3.forward, MovementStance.Standing, false, false, false, false, LeanDirection.None);
            for (int i = 0; i < 20; i++) gym.TickGym(0.04f, in idle);
            Assert.AreEqual(topLedge.AnchorEntityId, gym.Player1.TraversalController.ActiveAnchor.AnchorEntityId);

            // TAP CONTROL #1 (pressed for 0.08s < controlDropHoldThresholdSec = 0.25s, then released!) -> drops 1 tier to Middle Ledge!
            emittedNoise.Clear();
            var ctrlDownHold = new LocomotionInputSnapshot(Vector2.zero, Vector3.forward, MovementStance.Standing, false, false, false, false, LeanDirection.None, controlPressed: true, controlHeld: true);
            var ctrlHeldShort = new LocomotionInputSnapshot(Vector2.zero, Vector3.forward, MovementStance.Standing, false, false, false, false, LeanDirection.None, controlHeld: true);
            var ctrlRelease = new LocomotionInputSnapshot(Vector2.zero, Vector3.forward, MovementStance.Standing, false, false, false, false, LeanDirection.None, controlHeld: false, controlReleased: true);

            gym.TickGym(0.04f, in ctrlDownHold);
            gym.TickGym(0.04f, in ctrlHeldShort);
            gym.TickGym(0.04f, in ctrlRelease);

            Assert.AreEqual(CharacterSubState.LedgeDropToLower, gym.Player1.HsmController.CurrentSubState, "Tap Control on Top Ledge must initiate LedgeDropToLower.");
            TraversalReplicationState dropRep = gym.Player1.HsmController.CaptureAuthoritativeState(gym.Context.Authority.CurrentSimulationTick);
            Assert.AreEqual(CharacterSubState.LedgeDropToLower, dropRep.SubState);

            for (int i = 0; i < 20; i++) gym.TickGym(0.04f, in idle);
            Assert.AreEqual(CharacterSubState.LedgeHang, gym.Player1.HsmController.CurrentSubState);
            Assert.AreEqual(midLedge.AnchorEntityId, gym.Player1.TraversalController.ActiveAnchor.AnchorEntityId, "First Tap Control must catch Middle Ledge.");
            Assert.Greater(emittedNoise.Count, 0, "Catching lower ledge must emit traversal acoustic impulse.");

            // TAP CONTROL #2 on Middle Ledge -> drops 1 tier to Bottom Ledge!
            gym.TickGym(0.04f, in ctrlDownHold);
            gym.TickGym(0.04f, in ctrlRelease);
            Assert.AreEqual(CharacterSubState.LedgeDropToLower, gym.Player1.HsmController.CurrentSubState);
            for (int i = 0; i < 20; i++) gym.TickGym(0.04f, in idle);
            Assert.AreEqual(lowLedge.AnchorEntityId, gym.Player1.TraversalController.ActiveAnchor.AnchorEntityId, "Second Tap Control must catch Bottom Ledge.");

            // TAP CONTROL #3 on Bottom Ledge (NO lower ledge below!) -> drops cleanly into Airborne and lands on ground!
            gym.TickGym(0.04f, in ctrlDownHold);
            gym.TickGym(0.04f, in ctrlRelease);
            Assert.AreEqual(CharacterRootState.Airborne, gym.Player1.HsmController.CurrentRootState, "Tap Control with no lower ledge below must drop into Airborne.");
            Assert.IsFalse(gym.Player1.HsmController.BypassLedgeCatch);
        }

        [Test]
        public void HoldControl_FullBypassDrop_IgnoresMiddleAndBottomLedges_AndLandsOnGroundWithAcousticImpulse()
        {
            using var gym = new MechanicGymSimulationController(GameSessionMode.TwoPlayerCoop, BalanceJsonPath);
            Assert.IsTrue(gym.TryGetAnchorByLabel("Gauntlet_S5_BackLedge", out TraversalAnchorDescriptor topLedge));

            var emittedNoise = new List<AcousticImpulseEvent>();
            gym.Context.EventBus.Subscribe((in AcousticImpulseEvent evt) => emittedNoise.Add(evt));

            // Mount Top Ledge (3.6m) from shelf, then release Control
            gym.Player1.HsmController.ResetToGroundedAt(new Vector3(21.0f, 4.5f, 17.0f));
            var mountTop = new LocomotionInputSnapshot(Vector2.up, Vector3.forward, MovementStance.Standing, false, false, false, false, LeanDirection.None, controlPressed: true, controlHeld: true);
            gym.TickGym(0.04f, in mountTop);
            var idle = new LocomotionInputSnapshot(Vector2.zero, Vector3.forward, MovementStance.Standing, false, false, false, false, LeanDirection.None);
            for (int i = 0; i < 20; i++) gym.TickGym(0.04f, in idle);
            Assert.AreEqual(topLedge.AnchorEntityId, gym.Player1.TraversalController.ActiveAnchor.AnchorEntityId);

            // HOLD CONTROL (>= controlDropHoldThresholdSec = 0.25s) -> immediately releases with BypassLedgeCatch = true!
            var ctrlStart = new LocomotionInputSnapshot(Vector2.zero, Vector3.forward, MovementStance.Standing, false, false, false, false, LeanDirection.None, controlPressed: true, controlHeld: true);
            var ctrlHold = new LocomotionInputSnapshot(Vector2.zero, Vector3.forward, MovementStance.Standing, false, false, false, false, LeanDirection.None, controlHeld: true);
            gym.TickGym(0.04f, in ctrlStart);
            for (int i = 0; i < 8 && gym.Player1.HsmController.CurrentRootState == CharacterRootState.Traversal; i++)
            {
                gym.TickGym(0.04f, in ctrlHold);
            }

            Assert.AreEqual(CharacterRootState.Airborne, gym.Player1.HsmController.CurrentRootState, "Hold Control must release ledge into Airborne.");
            Assert.IsTrue(gym.Player1.HsmController.BypassLedgeCatch, "Hold Control must activate BypassLedgeCatch.");

            // Verify BypassLedgeCatch replicates across 2P Co-op layer
            TraversalReplicationState bypassRep = gym.Player1.HsmController.CaptureAuthoritativeState(gym.Context.Authority.CurrentSimulationTick);
            Assert.IsTrue(bypassRep.BypassLedgeCatch, "BypassLedgeCatch must replicate cleanly for 2P Co-op.");

            // Fall all the way past Middle (2.45m) and Bottom (1.35m) ledges to ground (y = 0m) WITHOUT catching anything!
            emittedNoise.Clear();
            bool caughtAnyIntermediateLedge = false;
            for (int i = 0; i < 40 && gym.Player1.HsmController.CurrentRootState != CharacterRootState.Grounded; i++)
            {
                gym.TickGym(0.04f, in idle);
                if (gym.Player1.HsmController.CurrentRootState == CharacterRootState.Traversal)
                {
                    caughtAnyIntermediateLedge = true;
                }
            }

            Assert.IsFalse(caughtAnyIntermediateLedge, "Full bypass drop MUST ignore both middle and bottom ledges on the way down.");
            Assert.AreEqual(CharacterRootState.Grounded, gym.Player1.HsmController.CurrentRootState, "Full bypass drop must land cleanly on ground.");
            Assert.AreEqual(0f, gym.Player1.HsmController.Position.y, 0.05f);
            Assert.IsFalse(gym.Player1.HsmController.BypassLedgeCatch, "BypassLedgeCatch must reset to false upon landing.");
            Assert.Greater(emittedNoise.Count, 0, "Landing from elevated bypass drop must emit proportional landing acoustic impulse.");
        }

        [Test]
        public void GdoSection3Injuries_LowerLimbBlocksTopMountAndDropCatch_UpperLimbIncreasesDropCatchNoise()
        {
            using var gym = new MechanicGymSimulationController(GameSessionMode.SinglePlayer, BalanceJsonPath);
            Assert.IsTrue(gym.TryGetAnchorByLabel("Gauntlet_S5_BackLedge", out TraversalAnchorDescriptor topLedge));

            // 1. Lower Limb injury completely blocks top-edge ledge mounting from the 4.5m shelf
            gym.ExecuteTrigger(GymTriggerActionType.ApplyLowerLimbInjury, GymStationId.Station4_LocationalInjuryAndFirstAid, gym.Player1);
            gym.Player1.HsmController.ResetToGroundedAt(new Vector3(21.0f, 4.5f, 17.0f));
            var mountAttempt = new LocomotionInputSnapshot(Vector2.up, Vector3.forward, MovementStance.Standing, false, false, false, false, LeanDirection.None, controlPressed: true, controlHeld: true);
            for (int i = 0; i < 6; i++) gym.TickGym(0.04f, in mountAttempt);
            Assert.AreEqual(CharacterRootState.Grounded, gym.Player1.HsmController.CurrentRootState, "Lower Limb injury must block top-edge ledge mounting.");

            // 2. Compare healthy vs Upper Limb injured drop-catch noise on Top -> Middle ledge drop
            gym.ResetEntireGym();
            gym.Player1.HsmController.ResetToGroundedAt(new Vector3(21.0f, 4.5f, 17.0f));
            gym.TickGym(0.04f, in mountAttempt);
            var idle = new LocomotionInputSnapshot(Vector2.zero, Vector3.forward, MovementStance.Standing, false, false, false, false, LeanDirection.None);
            for (int i = 0; i < 20; i++) gym.TickGym(0.04f, in idle);
            Assert.AreEqual(topLedge.AnchorEntityId, gym.Player1.TraversalController.ActiveAnchor.AnchorEntityId);

            var tapCtrl = new LocomotionInputSnapshot(Vector2.zero, Vector3.forward, MovementStance.Standing, false, false, false, false, LeanDirection.None, controlPressed: true, controlHeld: false);
            gym.TickGym(0.04f, in tapCtrl);
            for (int i = 0; i < 20; i++) gym.TickGym(0.04f, in idle);
            float healthyCatchNoise = gym.Player1.HsmController.LastEmittedNoiseRadius;

            // Inflict Upper Limb injury -> drop from Middle to Bottom ledge must emit louder clatter!
            gym.ExecuteTrigger(GymTriggerActionType.ApplyUpperLimbInjury, GymStationId.Station4_LocationalInjuryAndFirstAid, gym.Player1);
            gym.TickGym(0.04f, in tapCtrl);
            for (int i = 0; i < 20; i++) gym.TickGym(0.04f, in idle);
            float armInjuredCatchNoise = gym.Player1.HsmController.LastEmittedNoiseRadius;
            Assert.IsTrue(armInjuredCatchNoise > healthyCatchNoise, $"Upper Limb injury drop-catch noise ({armInjuredCatchNoise}m) must exceed healthy catch noise ({healthyCatchNoise}m).");
        }
    }
}
