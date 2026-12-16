using System.IO;
using Explorator.CharacterVisuals;
using Explorator.Config;
using Explorator.Core.Enums;
using Explorator.MechanicGym;
using NUnit.Framework;
using UnityEngine;

namespace Explorator.Tests.EditMode
{
    public sealed class AnimationFluidityAndBlendingTests
    {
        private static string BalanceJsonPath =>
            Path.Combine(Application.streamingAssetsPath, GameBalanceConfigProvider.DefaultRelativeJsonPath);

        [Test]
        public void MultiStateCrossfadePoseBlender_SmoothlyBlendsAcrossTransitionsWithZeroSnapping()
        {
            using (var sim = new MechanicGymSimulationController(GameSessionMode.SinglePlayer, BalanceJsonPath))
            {
                var palette = new HumanoidRigMaterialPalette();
                ArticulatedHumanoidRig rig = ArticulatedHumanoidRig.Create("CrossfadeRig", HumanoidVisualRole.Player1, palette);
                var animator = new HumanoidProceduralAnimator(rig, sim.Context.ConfigProvider);

                // Frame 1: Grounded Standing Idle
                var standIdle = new HumanoidAnimationInput
                {
                    WorldPosition = Vector3.zero,
                    WorldRotation = Quaternion.identity,
                    RootState = CharacterRootState.Grounded,
                    SubState = CharacterSubState.Idle,
                    Stance = MovementStance.Standing,
                    Gait = LocomotionGait.Idle,
                    VitalState = AgentVitalState.Active,
                    IsPlayerCharacter = true
                };
                animator.Evaluate(in standIdle, 0.02f);
                float startBlendedPelvisY = animator.BlendedPelvisLocalY;
                Assert.IsFalse(animator.IsCrossfading);

                // Transition Standing -> Prone: MUST engage multi-state smoothstep crossfade (no single-frame snap!)
                var prone = standIdle;
                prone.Stance = MovementStance.Prone;
                prone.SubState = CharacterSubState.StealthProneCrawl;
                animator.Evaluate(in prone, 0.04f);

                Assert.IsTrue(animator.IsCrossfading, "Transitioning Standing -> Prone must initiate multi-state crossfade.");
                Assert.IsTrue(animator.CurrentCrossfadeProgress > 0f && animator.CurrentCrossfadeProgress < 1f);
                Assert.IsTrue(animator.BlendedPelvisLocalY < startBlendedPelvisY && animator.BlendedPelvisLocalY > 0.35f,
                    $"Crossfade must produce smooth intermediate pelvis height (got {animator.BlendedPelvisLocalY:F3}m).");

                // Finish crossfade smoothly over remaining duration -> settles cleanly near Prone floor height
                for (int i = 0; i < 20; i++)
                {
                    animator.Evaluate(in prone, 0.02f);
                }
                Assert.IsFalse(animator.IsCrossfading);
                Assert.AreEqual(1f, animator.CurrentCrossfadeProgress, 0.01f);
                Assert.IsTrue(animator.BlendedPelvisLocalY < 0.28f, "After crossfade completes, pelvis must settle at Prone elevation.");
            }
        }

        [Test]
        public void SmoothHandAndFootIkWeightRamping_RampsInAndOutOverConfiguredDurations()
        {
            using (var sim = new MechanicGymSimulationController(GameSessionMode.SinglePlayer, BalanceJsonPath))
            {
                AnimationPolishConfig animCfg = sim.Context.ConfigProvider.Current.AnimationPolish;
                var palette = new HumanoidRigMaterialPalette();
                ArticulatedHumanoidRig rig = ArticulatedHumanoidRig.Create("IkRampRig", HumanoidVisualRole.Player1, palette);
                var animator = new HumanoidProceduralAnimator(rig, sim.Context.ConfigProvider);

                var idle = new HumanoidAnimationInput
                {
                    WorldPosition = Vector3.zero,
                    WorldRotation = Quaternion.identity,
                    RootState = CharacterRootState.Grounded,
                    SubState = CharacterSubState.Idle,
                    Stance = MovementStance.Standing,
                    VitalState = AgentVitalState.Active,
                    IsPlayerCharacter = true
                };
                animator.Evaluate(in idle, 0.02f);
                Assert.AreEqual(0f, animator.LeftHandIkWeight, 0.001f);
                Assert.AreEqual(0f, animator.LeftFootIkWeight, 0.001f);

                // Grab ledge: IK weights must ramp smoothly (strictly between 0 and 1 on first 0.02s tick!)
                var ledgeHang = idle;
                ledgeHang.RootState = CharacterRootState.Traversal;
                ledgeHang.SubState = CharacterSubState.LedgeHang;
                ledgeHang.IkAnchorWorldPosition = new Vector3(0f, 1.7f, 0.35f);
                animator.Evaluate(in ledgeHang, 0.02f);

                Assert.IsTrue(animator.UsedHandIkLastUpdate && animator.UsedFootIkLastUpdate);
                Assert.IsTrue(animator.LeftHandIkWeight > 0.05f && animator.LeftHandIkWeight < 0.95f,
                    $"Hand IK weight must ramp smoothly instead of snapping (got {animator.LeftHandIkWeight:F2}).");
                Assert.IsTrue(animator.LeftFootIkWeight > 0.05f && animator.LeftFootIkWeight < 0.95f);

                // Continue for >= IkBlendInDurationSec -> ramps cleanly to 1.0
                for (int i = 0; i < 10; i++)
                {
                    animator.Evaluate(in ledgeHang, animCfg.IkBlendInDurationSec * 0.25f);
                }
                Assert.AreEqual(1f, animator.LeftHandIkWeight, 0.01f);
                Assert.AreEqual(1f, animator.RightHandIkWeight, 0.01f);
                Assert.AreEqual(1f, animator.LeftFootIkWeight, 0.01f);
                Assert.AreEqual(1f, animator.RightFootIkWeight, 0.01f);

                // Release ledge -> IK weights ramp smoothly downward (1 -> 0) over IkBlendOutDurationSec!
                animator.Evaluate(in idle, 0.02f);
                Assert.IsTrue(animator.LeftHandIkWeight > 0.05f && animator.LeftHandIkWeight < 0.99f,
                    "Releasing ledge must ramp IK weight smoothly downward rather than snapping off.");

                for (int i = 0; i < 12; i++)
                {
                    animator.Evaluate(in idle, animCfg.IkBlendOutDurationSec * 0.25f);
                }
                Assert.AreEqual(0f, animator.LeftHandIkWeight, 0.01f);
                Assert.AreEqual(0f, animator.LeftFootIkWeight, 0.01f);
            }
        }

        [Test]
        public void SecondOrderSprings_SharpTurnBanking_LandingCompression_LedgeSwing_AndAiRevive()
        {
            using (var sim = new MechanicGymSimulationController(GameSessionMode.TwoPlayerCoop, BalanceJsonPath))
            {
                AnimationPolishConfig animCfg = sim.Context.ConfigProvider.Current.AnimationPolish;
                Assert.IsTrue(animCfg.DefaultStateBlendDurationSec > 0.05f);
                Assert.IsTrue(animCfg.PelvisHeightSpringStiffness > 50f);
                Assert.IsTrue(animCfg.IkBlendInDurationSec > 0.02f);
                Assert.IsTrue(animCfg.LandingCompressionScale > 0.05f);

                var palette = new HumanoidRigMaterialPalette();
                ArticulatedHumanoidRig rig = ArticulatedHumanoidRig.Create("SpringRig", HumanoidVisualRole.Player1, palette);
                var animator = new HumanoidProceduralAnimator(rig, sim.Context.ConfigProvider);

                // 1. Sharp counter-strafe turn reversal (+X -> -X) induces smooth banking roll
                var strafeRight = new HumanoidAnimationInput
                {
                    WorldPosition = Vector3.zero,
                    WorldRotation = Quaternion.identity,
                    WorldVelocity = Vector3.right * 4.5f,
                    RootState = CharacterRootState.Grounded,
                    SubState = CharacterSubState.StandardWalk,
                    Stance = MovementStance.Standing,
                    Gait = LocomotionGait.Walk,
                    VitalState = AgentVitalState.Active,
                    IsPlayerCharacter = true
                };
                animator.Evaluate(in strafeRight, 0.02f);

                var reverseLeft = strafeRight;
                reverseLeft.WorldVelocity = Vector3.left * 4.5f;
                for (int i = 0; i < 3; i++) animator.Evaluate(in reverseLeft, 0.02f);
                Assert.IsTrue(Mathf.Abs(animator.CurrentTurnBankRollDegrees) > 1.5f,
                    $"Sharp direction reversal must apply banking roll via spring (got {animator.CurrentTurnBankRollDegrees:F2} deg).");

                // 2. High-velocity Airborne -> Grounded landing applies shock-absorption pelvis compression
                var fallingFast = strafeRight;
                fallingFast.RootState = CharacterRootState.Airborne;
                fallingFast.SubState = CharacterSubState.Falling;
                fallingFast.WorldVelocity = new Vector3(0f, -8.5f, 0f);
                animator.Evaluate(in fallingFast, 0.02f);

                var landed = strafeRight;
                landed.SubState = CharacterSubState.Idle;
                landed.WorldVelocity = Vector3.zero;
                animator.Evaluate(in landed, 0.02f);
                Assert.IsTrue(animator.CurrentPelvisLocalY < ArticulatedHumanoidRig.PelvisRestHeight - 0.12f,
                    "High-velocity landing must apply shock-absorption pelvis compression.");

                // 3. Catching a ledge triggers subtle damped pendulum swing
                var ledgeCatch = landed;
                ledgeCatch.RootState = CharacterRootState.Traversal;
                ledgeCatch.SubState = CharacterSubState.LedgeHang;
                ledgeCatch.IkAnchorWorldPosition = new Vector3(0f, 1.7f, 0.35f);
                animator.Evaluate(in ledgeCatch, 0.03f);
                animator.Evaluate(in ledgeCatch, 0.03f);
                Assert.IsTrue(Mathf.Abs(animator.CurrentLedgeCatchSwingDegrees) > 0.5f,
                    "Catching a ledge must apply subtle damped body-swing motion.");

                // 4. AI Guard knee-down shake/revive animation when waking an unconscious comrade
                ArticulatedHumanoidRig aiRig = ArticulatedHumanoidRig.Create("AiReviveRig", HumanoidVisualRole.StandardPatrolAI, palette);
                var aiAnim = new HumanoidProceduralAnimator(aiRig, sim.Context.ConfigProvider);
                var reviveInput = new HumanoidAnimationInput
                {
                    WorldPosition = Vector3.zero,
                    WorldRotation = Quaternion.identity,
                    RootState = CharacterRootState.Grounded,
                    SubState = CharacterSubState.Idle,
                    VitalState = AgentVitalState.Active,
                    AlertTier = AIAlertTier.Alerted,
                    Flags = CharacterAnimationFlags.IsRevivingUnconsciousAlly,
                    IsPlayerCharacter = false
                };
                aiAnim.Evaluate(in reviveInput, 0.05f);
                Assert.IsTrue(aiAnim.IsAiRevivePoseActive, "AI guard reviving unconscious comrade must enter knee-down revive pose.");
                Assert.IsTrue(aiAnim.UsedHandIkLastUpdate, "AI revive pose must engage dual-hand shoulder-shake IK.");
                Assert.IsTrue(aiAnim.CurrentPelvisLocalY < ArticulatedHumanoidRig.PelvisRestHeight - 0.35f);
            }
        }
    }
}
