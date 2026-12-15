using System.IO;
using Explorator.CharacterVisuals;
using Explorator.Config;
using Explorator.Core.Authority;
using Explorator.Core.Enums;
using Explorator.Core.Events;
using Explorator.Modules.LocomotionAndTraversal;
using NUnit.Framework;
using UnityEngine;

namespace Explorator.Tests.EditMode
{
    public sealed class HumanoidRigAndAnimationTests
    {
        private static string BalanceJsonPath =>
            Path.Combine(Application.streamingAssetsPath, GameBalanceConfigProvider.DefaultRelativeJsonPath);

        [Test]
        public void ArticulatedHumanoidRig_BuildsCompleteHierarchy_RadioAntennaOnSentry_AndOtsNearFade()
        {
            var palette = new HumanoidRigMaterialPalette();
            ArticulatedHumanoidRig p1 = ArticulatedHumanoidRig.Create("P1", HumanoidVisualRole.Player1, palette);
            ArticulatedHumanoidRig p2 = ArticulatedHumanoidRig.Create("P2", HumanoidVisualRole.Player2, palette);
            ArticulatedHumanoidRig patrol = ArticulatedHumanoidRig.Create("Patrol", HumanoidVisualRole.StandardPatrolAI, palette);
            ArticulatedHumanoidRig sentry = ArticulatedHumanoidRig.Create("Sentry", HumanoidVisualRole.HQCheckInSentryAI, palette);

            Assert.IsTrue(p1.Pelvis != null && p1.Spine != null && p1.Chest != null && p1.Neck != null && p1.Head != null);
            Assert.IsTrue(p1.LeftUpperArm != null && p1.LeftForearm != null && p1.LeftHand != null);
            Assert.IsTrue(p1.RightUpperArm != null && p1.RightForearm != null && p1.RightHand != null && p1.WeaponProxyRoot != null);
            Assert.IsTrue(p1.LeftThigh != null && p1.LeftShin != null && p1.LeftFoot != null);
            Assert.IsTrue(p1.RightThigh != null && p1.RightShin != null && p1.RightFoot != null);

            // Functional silhouette differentiation: HQ Check-In Sentry has shoulder radio antenna; standard patrol & players do not
            Assert.IsFalse(p1.HasRadioAntennaSilhouette);
            Assert.IsFalse(p2.HasRadioAntennaSilhouette);
            Assert.IsFalse(patrol.HasRadioAntennaSilhouette);
            Assert.IsTrue(sentry.HasRadioAntennaSilhouette, "HQ Check-In Sentry must have readable shoulder-mounted radio antenna.");

            // Shared GPU-instanced material reuse (zero per-agent allocations)
            Assert.IsTrue(palette.GetBodyMaterial(HumanoidVisualRole.Player1).enableInstancing);
            Assert.AreSame(palette.GetBodyMaterial(HumanoidVisualRole.StandardPatrolAI), palette.GetBodyMaterial(HumanoidVisualRole.StandardPatrolAI));

            // OTS Camera Near-Clip Safety: hides head/right-shoulder when camera pulls too close
            p1.ApplyOtsCameraNearClipSafety(p1.Head.position + Vector3.back * 2.5f, minSafeDistance: 0.85f);
            Assert.IsFalse(p1.IsOtsNearClipHidden);

            p1.ApplyOtsCameraNearClipSafety(p1.Head.position + Vector3.back * 0.35f, minSafeDistance: 0.85f);
            Assert.IsTrue(p1.IsOtsNearClipHidden, "OTS near-clip safety must hide head/right shoulder when camera is closer than safe distance.");

            p1.ApplyOtsCameraNearClipSafety(p1.Head.position + Vector3.back * 2.0f, minSafeDistance: 0.85f);
            Assert.IsFalse(p1.IsOtsNearClipHidden);
        }

        [Test]
        public void TwoBoneIkSolver_ReachesValidTargetAccurately_AndClampsUnreachableTargetSafely()
        {
            Vector3 root = new Vector3(0f, 1.5f, 0f);
            Vector3 reachableTarget = new Vector3(0f, 1.85f, 0.25f);
            const float l1 = 0.28f;
            const float l2 = 0.26f;

            TwoBoneIkSolution sol = TwoBoneIkSolver.Solve(root, reachableTarget, Vector3.back, l1, l2);
            Assert.AreEqual(l1, Vector3.Distance(root, sol.MidJointWorldPosition), 0.005f);
            Assert.AreEqual(l2, Vector3.Distance(sol.MidJointWorldPosition, sol.EndEffectorWorldPosition), 0.005f);
            Assert.AreEqual(0f, Vector3.Distance(reachableTarget, sol.EndEffectorWorldPosition), 0.01f);

            // Unreachable far target clamps cleanly with zero NaN
            TwoBoneIkSolution clamped = TwoBoneIkSolver.Solve(root, new Vector3(0f, 10f, 10f), Vector3.back, l1, l2);
            Assert.IsFalse(float.IsNaN(clamped.MidJointWorldPosition.x) || float.IsNaN(clamped.EndEffectorWorldPosition.y));
            Assert.IsTrue(Vector3.Distance(root, clamped.EndEffectorWorldPosition) <= (l1 + l2));
        }

        [Test]
        public void ProceduralAnimator_DrivesAllGdoV1States_LocomotionParkourIkCoverInjuryFirstAidAndAI()
        {
            var palette = new HumanoidRigMaterialPalette();
            ArticulatedHumanoidRig rig = ArticulatedHumanoidRig.Create("AnimTestRig", HumanoidVisualRole.Player1, palette);
            var animator = new HumanoidProceduralAnimator(rig);

            // 1. Stealth Crouch lowers pelvis vs Standing Idle
            var standingIdle = new HumanoidAnimationInput
            {
                WorldPosition = Vector3.zero,
                WorldRotation = Quaternion.identity,
                RootState = CharacterRootState.Grounded,
                SubState = CharacterSubState.Idle,
                Stance = MovementStance.Standing,
                VitalState = AgentVitalState.Active,
                IsPlayerCharacter = true
            };
            animator.Evaluate(in standingIdle, 0.02f);
            float standPelvisY = animator.CurrentPelvisLocalY;

            var crouchStealth = standingIdle;
            crouchStealth.Stance = MovementStance.Crouching;
            crouchStealth.SubState = CharacterSubState.StealthMove;
            crouchStealth.WorldVelocity = Vector3.forward * 1.1f;
            animator.Evaluate(in crouchStealth, 0.02f);
            Assert.IsTrue(animator.CurrentPelvisLocalY < standPelvisY - 0.2f, "Stealth crouch must visibly lower pelvis.");

            // 2. Sprint produces dynamic forward torso lean
            var sprint = standingIdle;
            sprint.SubState = CharacterSubState.Sprint;
            sprint.Gait = LocomotionGait.Sprint;
            sprint.WorldVelocity = Vector3.forward * 6.0f;
            animator.Evaluate(in sprint, 0.02f);
            Assert.IsTrue(animator.CurrentSpinePitchDegrees >= 15f, "Sprint must apply dynamic forward torso lean.");

            // 3. Vertical Pipe Climb engages BOTH Hand IK and Foot IK
            var verticalPipe = standingIdle;
            verticalPipe.RootState = CharacterRootState.Traversal;
            verticalPipe.SubState = CharacterSubState.VerticalPipeClimb;
            verticalPipe.TraversalSpeed = 1.4f;
            animator.Evaluate(in verticalPipe, 0.02f);
            Assert.IsTrue(animator.UsedHandIkLastUpdate && animator.UsedFootIkLastUpdate, "Vertical pipe climb must drive Hand and Foot IK.");

            // 4. Overhead Horizontal Pipe Hang engages overhead Hand IK above chest
            var overheadPipe = standingIdle;
            overheadPipe.RootState = CharacterRootState.Traversal;
            overheadPipe.SubState = CharacterSubState.OverheadPipeHang;
            animator.Evaluate(in overheadPipe, 0.02f);
            Assert.IsTrue(animator.UsedHandIkLastUpdate);
            Assert.IsTrue(animator.LastLeftHandIkTarget.y > rig.Chest.position.y, "Overhead pipe hang must place hands above chest.");

            // 5. High-Wall Mantle engages Hand IK & Foot IK across two phases
            var mantle = standingIdle;
            mantle.RootState = CharacterRootState.Traversal;
            mantle.SubState = CharacterSubState.HighWallMantle;
            mantle.NormalizedActionProgress = 0.65f;
            animator.Evaluate(in mantle, 0.02f);
            Assert.IsTrue(animator.UsedHandIkLastUpdate && animator.UsedFootIkLastUpdate);

            // 6. Cover Leaning applies clear lateral spine roll
            var coverLean = standingIdle;
            coverLean.RootState = CharacterRootState.Cover;
            coverLean.SubState = CharacterSubState.CoverLeaning;
            coverLean.CoverState = CoverAttachmentState.HighCover;
            coverLean.LeanDirection = LeanDirection.Right;
            animator.Evaluate(in coverLean, 0.02f);
            Assert.IsTrue(animator.CurrentSpineRollDegrees < -20f, "Cover lean right must apply visible lateral roll.");

            // 7. Lower Limb Injury limping + blocked action stagger
            var limp = standingIdle;
            limp.SubState = CharacterSubState.LimpingMove;
            limp.LowerLimbSeverity = LimbInjurySeverity.Impaired;
            limp.Flags = CharacterAnimationFlags.IsLimping | CharacterAnimationFlags.IsBlockedActionStagger;
            limp.WorldVelocity = Vector3.forward * 1.5f;
            animator.Evaluate(in limp, 0.02f);
            Assert.IsTrue(animator.CurrentPelvisLocalY < standPelvisY - 0.08f, "Limping + blocked stagger must visibly dip pelvis.");

            // 8. Combat First Aid kneels behind cover & uses Hand IK bandaging
            var firstAid = standingIdle;
            firstAid.RootState = CharacterRootState.FirstAid;
            firstAid.SubState = CharacterSubState.SelfBandaging;
            firstAid.NormalizedActionProgress = 0.4f;
            firstAid.LowerLimbSeverity = LimbInjurySeverity.Impaired;
            animator.Evaluate(in firstAid, 0.02f);
            Assert.IsTrue(animator.UsedHandIkLastUpdate, "First Aid must drive dual-hand IK bandaging.");
            Assert.IsTrue(animator.CurrentPelvisLocalY < standPelvisY - 0.35f, "First Aid must kneel behind cover.");

            // 9. AI Radio Check-In gesture engages left-hand-to-ear IK
            var aiRadio = standingIdle;
            aiRadio.IsPlayerCharacter = false;
            aiRadio.Flags = CharacterAnimationFlags.IsRadioGesturing;
            animator.Evaluate(in aiRadio, 0.02f);
            Assert.IsTrue(animator.UsedHandIkLastUpdate, "AI radio check-in/hail must drive hand-to-ear IK gesture.");

            // 10. Non-Lethal Unconscious -> Wake-Up Recovery transition
            var unconscious = aiRadio;
            unconscious.VitalState = AgentVitalState.Unconscious;
            animator.Evaluate(in unconscious, 0.1f);
            Assert.AreEqual(0.18f, animator.CurrentPelvisLocalY, 0.02f, "Unconscious pose must collapse pelvis to floor.");

            var wakeUp = unconscious;
            wakeUp.VitalState = AgentVitalState.Active;
            animator.Evaluate(in wakeUp, 0.05f);
            Assert.IsTrue(animator.CurrentPelvisLocalY > 0.25f && animator.CurrentPelvisLocalY < standPelvisY, "Wake-up transition must smoothly stand up.");
        }

        [Test]
        public void AnimationLodThrottler_ThrottlesDistantGuards_AndRespectsTwoPlayerCoopProximity()
        {
            var bus = new TypedEventBus();
            var auth = new UnifiedNetworkAuthority(GameSessionMode.TwoPlayerCoop, AuthorityRole.AuthoritativeHost);
            using var config = new GameBalanceConfigProvider(bus, auth, BalanceJsonPath);
            PerformanceBudgetsConfig perf = config.Current.PerformanceBudgets;

            var lod = new AnimationLodThrottler();
            Vector3 distantGuard = new Vector3(100f, 0f, 0f);

            // Distant from P1 (0,0,0) and P2 (5,0,0) -> Low LOD tier, skips rapid 0.016s frames until LowInterval reached
            bool updatedFrame1 = lod.ShouldUpdateThisFrame(distantGuard, Vector3.zero, true, new Vector3(5f, 0f, 0f), 0.016f, perf, out _);
            Assert.IsFalse(updatedFrame1, "Distant AI rig must throttle per-frame bone evaluation.");
            Assert.AreEqual(UpdateLodTier.Low, lod.LastEvaluatedTier);

            // Accumulating past LowInterval triggers batched update with accurate accumulated delta
            bool updatedAfterAccum = lod.ShouldUpdateThisFrame(distantGuard, Vector3.zero, true, new Vector3(5f, 0f, 0f), perf.AnimationLodLowIntervalSeconds, perf, out float effectiveDt);
            Assert.IsTrue(updatedAfterAccum);
            Assert.IsTrue(effectiveDt >= perf.AnimationLodLowIntervalSeconds);

            // When Player 2 approaches the distant guard -> immediately promotes to High LOD tier (every frame)!
            bool nearP2 = lod.ShouldUpdateThisFrame(distantGuard, Vector3.zero, true, new Vector3(95f, 0f, 0f), 0.016f, perf, out _);
            Assert.IsTrue(nearP2);
            Assert.AreEqual(UpdateLodTier.High, lod.LastEvaluatedTier);
        }
    }
}
