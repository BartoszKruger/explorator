using System.Collections.Generic;
using System.IO;
using Explorator.Bootstrap;
using Explorator.Config;
using Explorator.Core.Authority;
using Explorator.Core.Enums;
using Explorator.Core.Events;
using Explorator.Core.Identifiers;
using Explorator.Core.Optimization.Spatial;
using Explorator.Modules.AcousticPropagation;
using Explorator.Modules.LocationalInjury;
using Explorator.Modules.LocomotionAndTraversal;
using NUnit.Framework;
using UnityEngine;

namespace Explorator.Tests.EditMode
{
    public sealed class PlayerLocomotionInjuryCoopTests
    {
        private sealed class FakeOcclusionBackend : IAcousticOcclusionQueryBackend
        {
            public bool IsLineOccluded(Vector3 origin, Vector3 target) => false;
        }

        private static GameArchitectureContext CreateContext(GameSessionMode mode = GameSessionMode.SinglePlayer)
        {
            string jsonPath = Path.Combine(Application.streamingAssetsPath, GameBalanceConfigProvider.DefaultRelativeJsonPath);
            AuthorityRole role = mode == GameSessionMode.TwoPlayerCoop
                ? AuthorityRole.AuthoritativeHost
                : AuthorityRole.LocalSinglePlayer;

            return new GameArchitectureContext(
                mode,
                role,
                balanceConfigJsonPath: jsonPath,
                customOcclusionBackend: new FakeOcclusionBackend());
        }

        [Test]
        public void Locomotion_FourAcousticProfiles_ScaleSprintWalkStealthAndSilentSlowTraversal()
        {
            using var ctx = CreateContext(GameSessionMode.SinglePlayer);
            using var rig = new TacticalPlayerRig(ctx, PlayerSlotId.Player1, true, Vector3.zero);

            var emitted = new List<AcousticImpulseEvent>();
            ctx.EventBus.Subscribe((in AcousticImpulseEvent evt) => emitted.Add(evt));

            // 1. Sprint: Very High radius & Sprint sub-state; zero traversal probes in open space!
            var sprintInput = new LocomotionInputSnapshot(
                moveAxis: Vector2.up,
                cameraForwardPlanar: Vector3.forward,
                requestedStance: MovementStance.Standing,
                sprintHeld: true,
                slowWalkHeld: false,
                coverTogglePressed: false,
                traversalInteractPressed: false,
                requestedLean: LeanDirection.None);

            for (int i = 0; i < 6; i++)
            {
                ctx.TickFrame(0.1f);
                rig.TickPlayer(in sprintInput, 0.1f);
            }

            Assert.AreEqual(CharacterSubState.Sprint, rig.HsmController.CurrentSubState);
            Assert.AreEqual(0, rig.HsmController.TraversalProbesExecutedLastTick);
            Assert.Greater(emitted.Count, 0);
            float sprintRadius = emitted[emitted.Count - 1].EffectiveRadius;

            // 2. Standard Walk: Medium radius (< Sprint)
            emitted.Clear();
            var walkInput = new LocomotionInputSnapshot(Vector2.up, Vector3.forward, MovementStance.Standing, false, false, false, false, LeanDirection.None);
            for (int i = 0; i < 8; i++)
            {
                ctx.TickFrame(0.1f);
                rig.TickPlayer(in walkInput, 0.1f);
            }
            Assert.AreEqual(CharacterSubState.StandardWalk, rig.HsmController.CurrentSubState);
            Assert.Greater(emitted.Count, 0);
            float walkRadius = emitted[emitted.Count - 1].EffectiveRadius;
            Assert.IsTrue(walkRadius < sprintRadius, "Standard Walk noise radius must be smaller than Sprint.");

            // 3. Stealth (Crouch / Analog Slow Walk): Minimal radius scaling with analog input speed
            emitted.Clear();
            var stealthFullInput = new LocomotionInputSnapshot(new Vector2(0f, 1.0f), Vector3.forward, MovementStance.Crouching, false, true, false, false, LeanDirection.None);
            for (int i = 0; i < 10; i++)
            {
                ctx.TickFrame(0.1f);
                rig.TickPlayer(in stealthFullInput, 0.1f);
            }
            float stealthHighAnalogRadius = emitted[emitted.Count - 1].EffectiveRadius;

            emitted.Clear();
            var stealthCreepInput = new LocomotionInputSnapshot(new Vector2(0f, 0.15f), Vector3.forward, MovementStance.Crouching, false, true, false, false, LeanDirection.None);
            for (int i = 0; i < 10; i++)
            {
                ctx.TickFrame(0.1f);
                rig.TickPlayer(in stealthCreepInput, 0.1f);
            }
            float stealthLowAnalogRadius = emitted[emitted.Count - 1].EffectiveRadius;
            Assert.IsTrue(stealthHighAnalogRadius < walkRadius, "Stealth noise must be smaller than Standard Walk.");
            Assert.IsTrue(stealthLowAnalogRadius < stealthHighAnalogRadius, "Analog stealth creep must emit minimal/near-silent noise.");
        }

        [Test]
        public void Traversal_PipesLedgesDynamicJumpAndVelocityDependentAcoustics()
        {
            using var ctx = CreateContext(GameSessionMode.SinglePlayer);
            using var rig = new TacticalPlayerRig(ctx, PlayerSlotId.Player1, true, Vector3.zero);

            var ledgeA = new TraversalAnchorDescriptor(
                ctx.Authority.AllocateAuthoritativeEntityId(),
                TraversalMode.LedgeHang,
                new Vector3(0f, 1.0f, 0.8f),
                Vector3.back,
                1.0f,
                requiresCoopBoost: false,
                segmentStart: new Vector3(-3f, 1.0f, 0.8f),
                segmentEnd: new Vector3(3f, 1.0f, 0.8f));

            var ledgeB = new TraversalAnchorDescriptor(
                ctx.Authority.AllocateAuthoritativeEntityId(),
                TraversalMode.HorizontalPipeHang,
                new Vector3(2.2f, 2.0f, 0.8f),
                Vector3.down,
                2.0f,
                requiresCoopBoost: false,
                segmentStart: new Vector3(1.5f, 2.0f, 0.8f),
                segmentEnd: new Vector3(6.5f, 2.0f, 0.8f));

            ctx.LocomotionModule.EnvironmentRegistry.RegisterAnchor(in ledgeA);
            ctx.LocomotionModule.EnvironmentRegistry.RegisterAnchor(in ledgeB);

            var emitted = new List<AcousticImpulseEvent>();
            ctx.EventBus.Subscribe((in AcousticImpulseEvent evt) => emitted.Add(evt));

            // Grab Ledge A
            var grabInput = new LocomotionInputSnapshot(Vector2.zero, Vector3.forward, MovementStance.Standing, false, false, false, traversalInteractPressed: true, LeanDirection.None);
            rig.TickPlayer(in grabInput, 0.05f);
            Assert.AreEqual(CharacterRootState.Traversal, rig.HsmController.CurrentRootState);
            Assert.AreEqual(CharacterSubState.LedgeHang, rig.HsmController.CurrentSubState);

            // Slow, deliberate shimmy below silent velocity threshold emits ZERO noise
            emitted.Clear();
            var slowShimmy = new LocomotionInputSnapshot(new Vector2(0.25f, 0f), Vector3.forward, MovementStance.Standing, false, false, false, false, LeanDirection.None);
            for (int i = 0; i < 10; i++)
            {
                rig.TickPlayer(in slowShimmy, 0.1f);
            }
            Assert.AreEqual(CharacterSubState.LedgeShimmy, rig.HsmController.CurrentSubState);
            Assert.AreEqual(0, emitted.Count, "Slow deliberate ledge shimmy must be silent per GDO Section 2.2.");

            // Fast shimmy exceeds silent velocity threshold -> generates dynamic clatter noise
            var fastShimmy = new LocomotionInputSnapshot(new Vector2(1.0f, 0f), Vector3.forward, MovementStance.Standing, false, false, false, false, LeanDirection.None);
            for (int i = 0; i < 6; i++)
            {
                rig.TickPlayer(in fastShimmy, 0.1f);
            }
            Assert.Greater(emitted.Count, 0, "Rapid ledge shimmy must emit localized clatter noise.");

            // Dynamic ledge jump horizontally/vertically onto Horizontal Ceiling Pipe B
            emitted.Clear();
            var dynamicJump = new LocomotionInputSnapshot(new Vector2(1f, 0.8f), Vector3.forward, MovementStance.Standing, false, false, false, false, LeanDirection.None, jumpPressed: true);
            rig.TickPlayer(in dynamicJump, 0.05f);
            Assert.AreEqual(CharacterSubState.LedgeDynamicJump, rig.HsmController.CurrentSubState);
            Assert.Greater(emitted.Count, 0, "Dynamic ledge jump must emit localized clatter/thud noise.");

            // Complete dynamic jump -> lands hanging on Horizontal Ceiling Pipe above patrols
            var holdInput = new LocomotionInputSnapshot(Vector2.zero, Vector3.forward, MovementStance.Standing, false, false, false, false, LeanDirection.None);
            for (int i = 0; i < 12; i++)
            {
                rig.TickPlayer(in holdInput, 0.06f);
            }
            Assert.AreEqual(CharacterSubState.HorizontalPipeHang, rig.HsmController.CurrentSubState);
        }

        [Test]
        public void CoverSystem_AttachesLowAndHighCover_TransitionsUnbroken_AndSupportsLeaning()
        {
            using var ctx = CreateContext(GameSessionMode.SinglePlayer);
            using var rig = new TacticalPlayerRig(ctx, PlayerSlotId.Player1, true, Vector3.zero);

            ctx.SpatialService.CoverNodes.Insert(new CoverNodeSpatialRecord
            {
                NodeEntityId = ctx.Authority.AllocateAuthoritativeEntityId(),
                CoverNodeId = new CoverNodeId(1),
                Position = new Vector3(0f, 0f, 0.6f),
                CoverNormal = Vector3.back,
                CoverHeightType = CoverAttachmentState.LowCover,
                SupportsLeftLean = true,
                SupportsRightLean = true,
                SupportsUpLean = true
            });

            ctx.SpatialService.CoverNodes.Insert(new CoverNodeSpatialRecord
            {
                NodeEntityId = ctx.Authority.AllocateAuthoritativeEntityId(),
                CoverNodeId = new CoverNodeId(2),
                Position = new Vector3(2.5f, 0f, 0.6f),
                CoverNormal = Vector3.back,
                CoverHeightType = CoverAttachmentState.HighCover,
                SupportsLeftLean = true,
                SupportsRightLean = true,
                SupportsUpLean = false
            });

            // Attach Low Cover
            var attach = new LocomotionInputSnapshot(Vector2.zero, Vector3.forward, MovementStance.Standing, false, false, coverTogglePressed: true, false, LeanDirection.None);
            rig.TickPlayer(in attach, 0.05f);
            Assert.AreEqual(CharacterRootState.Cover, rig.HsmController.CurrentRootState);
            Assert.AreEqual(CharacterSubState.LowCoverAttached, rig.HsmController.CurrentSubState);

            // Lean Up (vertical peek over Low Cover)
            var leanUp = new LocomotionInputSnapshot(Vector2.zero, Vector3.forward, MovementStance.Crouching, false, false, false, false, LeanDirection.Up);
            rig.TickPlayer(in leanUp, 0.1f);
            Assert.AreEqual(CharacterSubState.CoverLeaning, rig.HsmController.CurrentSubState);
            Assert.AreEqual(LeanDirection.Up, rig.CoverController.ActiveLean);

            // Unbroken transition to adjacent High Cover node on the right
            var transInput = new LocomotionInputSnapshot(Vector2.right, Vector3.forward, MovementStance.Crouching, false, false, false, false, LeanDirection.None, coverTransitionPressed: true);
            rig.TickPlayer(in transInput, 0.05f);
            Assert.AreEqual(CharacterSubState.CoverTransitioning, rig.HsmController.CurrentSubState);
            Assert.IsTrue(rig.CoverController.IsTransitioningBetweenCover);

            var neutralCover = new LocomotionInputSnapshot(Vector2.zero, Vector3.forward, MovementStance.Crouching, false, false, false, false, LeanDirection.None);
            for (int i = 0; i < 12; i++)
            {
                rig.TickPlayer(in neutralCover, 0.06f);
            }
            Assert.AreEqual(CharacterSubState.HighCoverAttached, rig.HsmController.CurrentSubState);
            Assert.AreEqual(new CoverNodeId(2), rig.CoverController.AttachedNodeId);
        }

        [Test]
        public void LowerLimbInjury_EnforcesLimpingAndHardLocks_AndRestoresOnlyAfterFullFirstAidInCover()
        {
            using var ctx = CreateContext(GameSessionMode.SinglePlayer);
            using var rig = new TacticalPlayerRig(ctx, PlayerSlotId.Player1, true, Vector3.zero);

            ctx.SpatialService.CoverNodes.Insert(new CoverNodeSpatialRecord
            {
                NodeEntityId = ctx.Authority.AllocateAuthoritativeEntityId(),
                CoverNodeId = new CoverNodeId(10),
                Position = new Vector3(0f, 0f, 0.4f),
                CoverNormal = Vector3.back,
                CoverHeightType = CoverAttachmentState.HighCover,
                SupportsLeftLean = true,
                SupportsRightLean = true,
                SupportsUpLean = false
            });

            // Gunshot trauma to Lower Limb (Legs)
            ctx.InjuryModule.ApplyTrauma(rig.EntityId, new LimbTraumaImpact(
                new SimEntityId(999),
                LimbRegion.LowerLimb,
                LimbInjurySeverity.Impaired,
                causesBleeding: true,
                Vector3.zero,
                InjuryDamageSource.Gunshot));

            LimbMechanicalProfile injuredProfile = rig.GetCurrentMechanicalProfile();
            Assert.IsTrue(injuredProfile.IsLimping);
            Assert.IsFalse(injuredProfile.HasCapability(MechanicalCapabilityFlags.Sprint), "Lower limb injury must block Sprint.");
            Assert.IsFalse(injuredProfile.HasCapability(MechanicalCapabilityFlags.ObstacleJump), "Lower limb injury must block obstacle jumping.");
            Assert.IsFalse(injuredProfile.HasCapability(MechanicalCapabilityFlags.VerticalTraversal), "Lower limb injury must block climbing.");

            // Trying to sprint enters LimpingMove instead of Sprint
            var sprintTry = new LocomotionInputSnapshot(Vector2.up, Vector3.forward, MovementStance.Standing, sprintHeld: true, false, false, false, LeanDirection.None);
            rig.TickPlayer(in sprintTry, 0.1f);
            Assert.AreEqual(CharacterSubState.LimpingMove, rig.HsmController.CurrentSubState);

            // Trying to jump is hard-blocked
            var jumpTry = new LocomotionInputSnapshot(Vector2.zero, Vector3.forward, MovementStance.Standing, false, false, false, false, LeanDirection.None, jumpPressed: true);
            rig.TickPlayer(in jumpTry, 0.05f);
            Assert.AreEqual(CharacterRootState.Grounded, rig.HsmController.CurrentRootState);

            // Attempting First Aid outside cover is rejected (GDO Section 3)
            var aidStart = new LocomotionInputSnapshot(Vector2.zero, Vector3.forward, MovementStance.Standing, false, false, false, false, LeanDirection.None, firstAidTogglePressed: true);
            rig.TickPlayer(in aidStart, 0.05f);
            Assert.IsFalse(ctx.InjuryModule.FirstAidCoordinator.IsFirstAidActive(rig.EntityId));

            // Retreat behind safe cover & start First Aid
            rig.HsmController.SetWorldPosition(new Vector3(0f, 0f, 0.2f), true);
            var enterCover = new LocomotionInputSnapshot(Vector2.zero, Vector3.forward, MovementStance.Standing, false, false, coverTogglePressed: true, false, LeanDirection.None);
            rig.TickPlayer(in enterCover, 0.05f);
            Assert.IsTrue(rig.HsmController.IsInSafeCover);

            rig.TickPlayer(in aidStart, 0.05f);
            Assert.IsTrue(ctx.InjuryModule.FirstAidCoordinator.IsFirstAidActive(rig.EntityId));
            Assert.AreEqual(CharacterRootState.FirstAid, rig.HsmController.CurrentRootState);
            Assert.AreEqual(MechanicalCapabilityFlags.None, rig.GetCurrentMechanicalProfile().AllowedCapabilities, "Must be completely defenseless during First Aid.");

            // Advance partway then interrupt by moving -> cancels recovery with zero healing
            ctx.TickFrame(2.0f);
            var interruptMove = new LocomotionInputSnapshot(Vector2.up, Vector3.forward, MovementStance.Standing, false, false, false, false, LeanDirection.None);
            rig.TickPlayer(in interruptMove, 0.05f);
            Assert.IsFalse(ctx.InjuryModule.FirstAidCoordinator.IsFirstAidActive(rig.EntityId));
            Assert.AreEqual(LimbInjurySeverity.Impaired, rig.InjuryController.LowerLimbSeverity, "Interrupted First Aid must NOT restore limb.");

            // Restart First Aid behind cover and run to full completion
            rig.TickPlayer(in aidStart, 0.05f);
            float fullDuration = ctx.ConfigProvider.Current.LocationalInjury.SelfFirstAidDurationSeconds;
            var waitInput = new LocomotionInputSnapshot(Vector2.zero, Vector3.forward, MovementStance.Standing, false, false, false, false, LeanDirection.None);
            ctx.TickFrame(fullDuration + 0.1f);
            rig.TickPlayer(in waitInput, 0.05f);

            Assert.AreEqual(LimbInjurySeverity.Intact, rig.InjuryController.LowerLimbSeverity);
            LimbMechanicalProfile restored = rig.GetCurrentMechanicalProfile();
            Assert.IsFalse(restored.IsLimping);
            Assert.IsTrue(restored.HasCapability(MechanicalCapabilityFlags.Sprint));
            Assert.IsTrue(restored.HasCapability(MechanicalCapabilityFlags.ObstacleJump));
            Assert.IsTrue(restored.HasCapability(MechanicalCapabilityFlags.VerticalTraversal));
        }

        [Test]
        public void UpperLimbInjury_AppliesCombatPenalties_AndSlowerNoisierClimbing()
        {
            using var ctx = CreateContext(GameSessionMode.SinglePlayer);
            using var rig = new TacticalPlayerRig(ctx, PlayerSlotId.Player1, true, Vector3.zero);

            LimbMechanicalProfile healthy = rig.GetCurrentMechanicalProfile();

            ctx.InjuryModule.ApplyTrauma(rig.EntityId, new LimbTraumaImpact(
                new SimEntityId(888),
                LimbRegion.UpperLimb,
                LimbInjurySeverity.Impaired,
                causesBleeding: false,
                Vector3.zero,
                InjuryDamageSource.Gunshot));

            LimbMechanicalProfile injured = rig.GetCurrentMechanicalProfile();
            Assert.IsTrue(injured.AimSwayMultiplier > healthy.AimSwayMultiplier, "Upper limb injury must increase aim sway.");
            Assert.IsTrue(injured.RecoilMultiplier > healthy.RecoilMultiplier, "Upper limb injury must increase recoil.");
            Assert.IsTrue(injured.ReloadSpeedMultiplier < healthy.ReloadSpeedMultiplier, "Upper limb injury must slow reload speed.");
            Assert.IsTrue(injured.AccuracySpreadMultiplier > healthy.AccuracySpreadMultiplier, "Upper limb injury must reduce accuracy at range.");
            Assert.IsTrue(injured.ClimbSpeedMultiplier < healthy.ClimbSpeedMultiplier, "Upper limb injury must slow climbing.");
            Assert.IsTrue(injured.ClimbNoiseMultiplier > healthy.ClimbNoiseMultiplier, "Upper limb injury must make climbing noisier.");
            Assert.IsTrue(injured.HasCapability(MechanicalCapabilityFlags.VerticalTraversal), "Impaired arm still allows slower/noisier climbing.");
        }

        [Test]
        public void FallFromHeight_InflictsLowerLimbInjury()
        {
            using var ctx = CreateContext(GameSessionMode.SinglePlayer);
            using var rig = new TacticalPlayerRig(ctx, PlayerSlotId.Player1, true, new Vector3(0f, 6.0f, 0f));
            rig.HsmController.SetWorldPosition(new Vector3(0f, 6.0f, 0f), grounded: false);

            // Force airborne fall to y = 0
            var jumpTrigger = new LocomotionInputSnapshot(Vector2.zero, Vector3.forward, MovementStance.Standing, false, false, false, false, LeanDirection.None, jumpPressed: true);
            rig.HsmController.SetWorldPosition(new Vector3(0f, 5.5f, 0f), grounded: true);
            rig.TickPlayer(in jumpTrigger, 0.05f);

            var fallInput = new LocomotionInputSnapshot(Vector2.zero, Vector3.forward, MovementStance.Standing, false, false, false, false, LeanDirection.None);
            for (int i = 0; i < 40; i++)
            {
                rig.TickPlayer(in fallInput, 0.05f);
            }

            Assert.AreEqual(LimbInjurySeverity.Impaired, rig.InjuryController.LowerLimbSeverity, "High fall must inflict discrete Lower Limb injury.");
        }

        [Test]
        public void CoopMedicalSupport_AndCoopVerticalBoost_WorkSynchronizedForTwoPlayers()
        {
            using var ctx = CreateContext(GameSessionMode.TwoPlayerCoop);
            using var p1 = new TacticalPlayerRig(ctx, PlayerSlotId.Player1, true, Vector3.zero);
            using var p2 = new TacticalPlayerRig(ctx, PlayerSlotId.Player2, false, new Vector3(0.8f, 0f, 0f));

            // Setup safe cover for P1
            ctx.SpatialService.CoverNodes.Insert(new CoverNodeSpatialRecord
            {
                NodeEntityId = ctx.Authority.AllocateAuthoritativeEntityId(),
                CoverNodeId = new CoverNodeId(20),
                Position = new Vector3(0f, 0f, 0.3f),
                CoverNormal = Vector3.back,
                CoverHeightType = CoverAttachmentState.HighCover
            });

            var enterCover = new LocomotionInputSnapshot(Vector2.zero, Vector3.forward, MovementStance.Standing, false, false, coverTogglePressed: true, false, LeanDirection.None);
            p1.TickPlayer(in enterCover, 0.05f);

            // Injure P1 Lower Limb -> P2 assists behind cover for accelerated First Aid
            ctx.InjuryModule.ApplyTrauma(p1.EntityId, new LimbTraumaImpact(new SimEntityId(777), LimbRegion.LowerLimb, LimbInjurySeverity.Impaired, false, Vector3.zero));
            Assert.IsTrue(p2.TryAssistPartnerFirstAid(p1));

            float coopDuration = ctx.ConfigProvider.Current.LocationalInjury.CoopPartnerFirstAidDurationSeconds;
            float selfDuration = ctx.ConfigProvider.Current.LocationalInjury.SelfFirstAidDurationSeconds;
            Assert.IsTrue(coopDuration < selfDuration, "Co-op partner assistance must accelerate First Aid.");

            ctx.TickFrame(coopDuration + 0.1f);
            Assert.AreEqual(LimbInjurySeverity.Intact, p1.InjuryController.LowerLimbSeverity, "Co-op assisted First Aid should complete within accelerated duration.");

            // Detach cover and perform 2-Player Co-op Boost to a high ledge unreachable by 1 player
            p1.TickPlayer(in enterCover, 0.05f);
            var highCoopLedge = new TraversalAnchorDescriptor(
                ctx.Authority.AllocateAuthoritativeEntityId(),
                TraversalMode.LedgeHang,
                new Vector3(0f, 3.2f, 0.8f),
                Vector3.back,
                heightMeters: 3.2f,
                requiresCoopBoost: true,
                segmentStart: new Vector3(-2f, 3.2f, 0.8f),
                segmentEnd: new Vector3(2f, 3.2f, 0.8f));

            ctx.LocomotionModule.EnvironmentRegistry.RegisterAnchor(in highCoopLedge);
            Assert.IsTrue(p1.TryBoostPartnerToAnchor(p2, in highCoopLedge));
            Assert.AreEqual(CharacterSubState.CoopBoostLaunch, p1.HsmController.CurrentSubState);
            Assert.AreEqual(CharacterSubState.CoopBoostReceive, p2.HsmController.CurrentSubState);

            float boostDuration = ctx.ConfigProvider.Current.LocomotionAndTraversal.CoopBoostDurationSeconds;
            TacticalPlayerRig.TickCoopBoostPair(ctx, p1, p2, boostDuration + 0.05f);

            Assert.AreEqual(CharacterRootState.Grounded, p1.HsmController.CurrentRootState);
            Assert.AreEqual(CharacterRootState.Traversal, p2.HsmController.CurrentRootState);
            Assert.AreEqual(CharacterSubState.LedgeHang, p2.HsmController.CurrentSubState);
            Assert.AreEqual(3.2f, p2.HsmController.ActiveIkAnchorPosition.y, 0.05f);
            float expectedHangFeetY = 3.2f - ctx.ConfigProvider.Current.LocomotionAndTraversal.LedgeHangVerticalOffset;
            Assert.AreEqual(expectedHangFeetY, p2.HsmController.Position.y, 0.05f);
        }
    }
}
