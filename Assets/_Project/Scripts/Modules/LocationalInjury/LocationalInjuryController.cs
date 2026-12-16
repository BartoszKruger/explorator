using System;
using Explorator.Config;
using Explorator.Core.Authority;
using Explorator.Core.Enums;
using Explorator.Core.Events;
using Explorator.Core.Identifiers;

namespace Explorator.Modules.LocationalInjury
{
    /// <summary>
    /// Discrete locational injury tracker for a player entity (GDO Section 3).
    /// Eliminates global numerical health bars in favor of persistent Upper Limb (arms) and Lower Limb (legs)
    /// mechanical locks and modifiers driven strictly from externalized <see cref="GameBalanceConfig"/>.
    /// </summary>
    public sealed class LocationalInjuryController : IInjuryReceiver
    {
        private readonly IGameBalanceConfigProvider _configProvider;
        private readonly IEventBus _eventBus;
        private readonly INetworkAuthority _authority;

        public SimEntityId AuthorityEntityId { get; }
        public LimbInjurySeverity UpperLimbSeverity { get; private set; }
        public LimbInjurySeverity LowerLimbSeverity { get; private set; }
        public bool IsBleeding { get; private set; }
        public bool IsInFirstAid { get; private set; }
        public bool HasAnyInjury => UpperLimbSeverity != LimbInjurySeverity.Intact || LowerLimbSeverity != LimbInjurySeverity.Intact;

        public LocationalInjuryController(
            SimEntityId entityId,
            IGameBalanceConfigProvider configProvider,
            IEventBus eventBus,
            INetworkAuthority authority)
        {
            if (!entityId.IsValid)
            {
                throw new ArgumentException("SimEntityId must be valid.", nameof(entityId));
            }

            AuthorityEntityId = entityId;
            _configProvider = configProvider ?? throw new ArgumentNullException(nameof(configProvider));
            _eventBus = eventBus;
            _authority = authority;
        }

        public void ApplyLocationalTrauma(in LimbTraumaImpact impact)
        {
            if (_authority != null && !_authority.HasEntityAuthority(AuthorityEntityId))
            {
                return;
            }

            if (impact.ResultingMinimumSeverity == LimbInjurySeverity.Intact)
            {
                return;
            }

            LimbInjurySeverity previous = GetRegionSeverity(impact.TargetRegion);
            LimbInjurySeverity next = impact.ResultingMinimumSeverity > previous
                ? impact.ResultingMinimumSeverity
                : previous;

            bool bleedingChanged = impact.CausesBleeding && !IsBleeding;
            if (impact.CausesBleeding)
            {
                IsBleeding = true;
            }

            if (next == previous && !bleedingChanged)
            {
                return;
            }

            SetRegionSeverity(impact.TargetRegion, next);
            PublishAndReplicateChange(impact.TargetRegion, previous, next);
        }

        public void RestoreLimbSeverity(LimbRegion region, LimbInjurySeverity restoredSeverity, bool stopBleeding)
        {
            if (_authority != null && !_authority.HasEntityAuthority(AuthorityEntityId))
            {
                return;
            }

            LimbInjurySeverity previous = GetRegionSeverity(region);
            SetRegionSeverity(region, restoredSeverity);

            bool bleedingChanged = false;
            if (stopBleeding && IsBleeding && !HasAnyInjury)
            {
                IsBleeding = false;
                bleedingChanged = true;
            }
            else if (stopBleeding && IsBleeding && restoredSeverity == LimbInjurySeverity.Intact)
            {
                // Bleeding stops once the treated limb is bandaged if no remaining limb is incapacitated.
                if (UpperLimbSeverity != LimbInjurySeverity.Incapacitated && LowerLimbSeverity != LimbInjurySeverity.Incapacitated)
                {
                    IsBleeding = false;
                    bleedingChanged = true;
                }
            }

            if (previous != restoredSeverity || bleedingChanged)
            {
                PublishAndReplicateChange(region, previous, restoredSeverity);
            }
        }

        public void SetFirstAidDefenselessLock(bool isDefenseless)
        {
            IsInFirstAid = isDefenseless;
        }

        public void ResetToHealthy()
        {
            LimbInjurySeverity prevUpper = UpperLimbSeverity;
            LimbInjurySeverity prevLower = LowerLimbSeverity;
            bool wasBleeding = IsBleeding;

            UpperLimbSeverity = LimbInjurySeverity.Intact;
            LowerLimbSeverity = LimbInjurySeverity.Intact;
            IsBleeding = false;
            IsInFirstAid = false;

            if (prevUpper != LimbInjurySeverity.Intact)
            {
                PublishAndReplicateChange(LimbRegion.UpperLimb, prevUpper, LimbInjurySeverity.Intact);
            }
            if (prevLower != LimbInjurySeverity.Intact || wasBleeding)
            {
                PublishAndReplicateChange(LimbRegion.LowerLimb, prevLower, LimbInjurySeverity.Intact);
            }
        }

        public LimbMechanicalProfile EvaluateMechanicalProfile()
        {
            GameBalanceConfig rootCfg = _configProvider.Current;
            LocomotionAndTraversalConfig locoCfg = rootCfg.LocomotionAndTraversal;
            LocationalInjuryConfig injuryCfg = rootCfg.LocationalInjury;

            if (IsInFirstAid)
            {
                // GDO Section 3: Completely defenseless during First Aid (cannot move, traverse, or fire).
                return new LimbMechanicalProfile(
                    allowedCapabilities: MechanicalCapabilityFlags.None,
                    moveSpeedMultiplier: 0f,
                    aimSwayMultiplier: locoCfg.BaseAimSwayMultiplier,
                    recoilMultiplier: locoCfg.BaseRecoilMultiplier,
                    reloadSpeedMultiplier: 0f,
                    accuracySpreadMultiplier: locoCfg.BaseAccuracySpreadMultiplier,
                    climbSpeedMultiplier: 0f,
                    climbNoiseMultiplier: 1f,
                    isLimping: LowerLimbSeverity != LimbInjurySeverity.Intact && injuryCfg.LowerLimbImpairedCausesLimp,
                    isDefenselessInFirstAid: true,
                    proneSpeedMultiplier: 0f,
                    proneNoiseMultiplier: 1f);
            }

            MechanicalCapabilityFlags capabilities = MechanicalCapabilityFlags.All;
            float moveSpeedMult = 1f;
            float aimSwayMult = locoCfg.BaseAimSwayMultiplier;
            float recoilMult = locoCfg.BaseRecoilMultiplier;
            float reloadSpeedMult = locoCfg.BaseReloadSpeedMultiplier;
            float accuracySpreadMult = locoCfg.BaseAccuracySpreadMultiplier;
            float climbSpeedMult = 1f;
            float climbNoiseMult = 1f;
            float proneSpeedMult = 1f;
            float proneNoiseMult = 1f;
            bool isLimping = false;

            // Lower Limb (Legs) Injury — GDO Section 3 hard locks & limping locomotion
            // Note: Prone crawling remains ENABLED when legs are injured (at InjuredLegProneSpeedMultiplier)
            // so the injured operative can still crawl behind cover to perform Combat First Aid.
            if (LowerLimbSeverity == LimbInjurySeverity.Impaired)
            {
                moveSpeedMult = injuryCfg.LowerLimbImpairedMoveSpeedMultiplier;
                proneSpeedMult *= injuryCfg.InjuredLegProneSpeedMultiplier > 0.05f ? injuryCfg.InjuredLegProneSpeedMultiplier : 0.65f;
                isLimping = injuryCfg.LowerLimbImpairedCausesLimp;

                if (injuryCfg.LowerLimbImpairedBlocksSprint)
                {
                    capabilities &= ~MechanicalCapabilityFlags.Sprint;
                }
                if (injuryCfg.LowerLimbImpairedBlocksObstacleJump)
                {
                    capabilities &= ~MechanicalCapabilityFlags.ObstacleJump;
                }
                if (injuryCfg.LowerLimbImpairedBlocksVerticalTraversal)
                {
                    capabilities &= ~MechanicalCapabilityFlags.VerticalTraversal;
                    capabilities &= ~MechanicalCapabilityFlags.CoopBoostAssist;
                }
            }
            else if (LowerLimbSeverity == LimbInjurySeverity.Incapacitated)
            {
                moveSpeedMult = injuryCfg.LowerLimbIncapacitatedMoveSpeedMultiplier;
                proneSpeedMult *= injuryCfg.InjuredLegProneSpeedMultiplier > 0.05f ? injuryCfg.InjuredLegProneSpeedMultiplier : 0.65f;
                isLimping = true;
                capabilities &= ~MechanicalCapabilityFlags.Sprint;
                capabilities &= ~MechanicalCapabilityFlags.ObstacleJump;

                if (injuryCfg.LowerLimbIncapacitatedBlocksVerticalTraversal)
                {
                    capabilities &= ~MechanicalCapabilityFlags.VerticalTraversal;
                }
                if (injuryCfg.LowerLimbIncapacitatedBlocksCoopBoost)
                {
                    capabilities &= ~MechanicalCapabilityFlags.CoopBoostAssist;
                }
            }

            // Upper Limb (Arms) Injury — GDO Section 3 combat handling, slower/noisier climbing & slower/noisier prone crawl
            if (UpperLimbSeverity == LimbInjurySeverity.Impaired)
            {
                aimSwayMult *= injuryCfg.UpperLimbImpairedAimSwayMultiplier;
                recoilMult *= injuryCfg.UpperLimbImpairedRecoilMultiplier;
                reloadSpeedMult *= injuryCfg.UpperLimbImpairedReloadSpeedMultiplier;
                accuracySpreadMult *= injuryCfg.UpperLimbImpairedAccuracySpreadMultiplier;
                climbSpeedMult *= injuryCfg.UpperLimbImpairedClimbSpeedMultiplier;
                climbNoiseMult *= injuryCfg.UpperLimbImpairedClimbNoiseMultiplier;
                proneSpeedMult *= injuryCfg.InjuredArmProneSpeedMultiplier > 0.05f ? injuryCfg.InjuredArmProneSpeedMultiplier : 0.58f;
                proneNoiseMult *= injuryCfg.InjuredArmProneNoiseMultiplier > 0.1f ? injuryCfg.InjuredArmProneNoiseMultiplier : 1.65f;

                if (injuryCfg.UpperLimbImpairedBlocksTwoHanded)
                {
                    capabilities &= ~MechanicalCapabilityFlags.TwoHandedStabilization;
                }
                capabilities &= ~MechanicalCapabilityFlags.SteadyAim;
            }
            else if (UpperLimbSeverity == LimbInjurySeverity.Incapacitated)
            {
                aimSwayMult *= injuryCfg.UpperLimbIncapacitatedAimSwayMultiplier;
                recoilMult *= injuryCfg.UpperLimbIncapacitatedRecoilMultiplier;
                reloadSpeedMult *= injuryCfg.UpperLimbIncapacitatedReloadSpeedMultiplier;
                accuracySpreadMult *= injuryCfg.UpperLimbIncapacitatedAccuracySpreadMultiplier;
                climbSpeedMult *= injuryCfg.UpperLimbIncapacitatedClimbSpeedMultiplier;
                climbNoiseMult *= injuryCfg.UpperLimbIncapacitatedClimbNoiseMultiplier;
                proneSpeedMult *= injuryCfg.InjuredArmProneSpeedMultiplier > 0.05f ? injuryCfg.InjuredArmProneSpeedMultiplier * 0.85f : 0.5f;
                proneNoiseMult *= injuryCfg.InjuredArmProneNoiseMultiplier > 0.1f ? injuryCfg.InjuredArmProneNoiseMultiplier * 1.15f : 1.9f;

                capabilities &= ~MechanicalCapabilityFlags.SteadyAim;
                capabilities &= ~MechanicalCapabilityFlags.TwoHandedStabilization;

                if (injuryCfg.UpperLimbIncapacitatedBlocksVerticalTraversal)
                {
                    capabilities &= ~MechanicalCapabilityFlags.VerticalTraversal;
                }
                if (injuryCfg.UpperLimbIncapacitatedBlocksTakedown)
                {
                    capabilities &= ~MechanicalCapabilityFlags.TakedownExecution;
                }
                if (injuryCfg.UpperLimbIncapacitatedBlocksBodyCarry)
                {
                    capabilities &= ~MechanicalCapabilityFlags.BodyCarryOrDrag;
                }
            }

            return new LimbMechanicalProfile(
                capabilities,
                moveSpeedMult,
                aimSwayMult,
                recoilMult,
                reloadSpeedMult,
                accuracySpreadMult,
                climbSpeedMult,
                climbNoiseMult,
                isLimping,
                isDefenselessInFirstAid: false,
                proneSpeedMult,
                proneNoiseMult);
        }

        public LocationalInjuryReplicationState CaptureAuthoritativeState(uint tick)
        {
            LimbMechanicalProfile profile = EvaluateMechanicalProfile();
            return new LocationalInjuryReplicationState
            {
                EntityId = AuthorityEntityId,
                SequenceTick = tick,
                UpperLimbSeverity = UpperLimbSeverity,
                LowerLimbSeverity = LowerLimbSeverity,
                ActiveCapabilities = profile.AllowedCapabilities,
                IsBleeding = IsBleeding
            };
        }

        public void ApplyAuthoritativeState(in LocationalInjuryReplicationState state)
        {
            if (state.EntityId != AuthorityEntityId)
            {
                return;
            }

            LimbInjurySeverity prevUpper = UpperLimbSeverity;
            LimbInjurySeverity prevLower = LowerLimbSeverity;

            UpperLimbSeverity = state.UpperLimbSeverity;
            LowerLimbSeverity = state.LowerLimbSeverity;
            IsBleeding = state.IsBleeding;

            LimbMechanicalProfile profile = EvaluateMechanicalProfile();
            if (prevUpper != UpperLimbSeverity)
            {
                _eventBus?.Publish(new LimbInjuryStateChangedEvent(
                    AuthorityEntityId,
                    LimbRegion.UpperLimb,
                    prevUpper,
                    UpperLimbSeverity,
                    profile.AllowedCapabilities,
                    IsBleeding));
            }

            if (prevLower != LowerLimbSeverity)
            {
                _eventBus?.Publish(new LimbInjuryStateChangedEvent(
                    AuthorityEntityId,
                    LimbRegion.LowerLimb,
                    prevLower,
                    LowerLimbSeverity,
                    profile.AllowedCapabilities,
                    IsBleeding));
            }
        }

        private LimbInjurySeverity GetRegionSeverity(LimbRegion region)
        {
            return region == LimbRegion.UpperLimb ? UpperLimbSeverity : LowerLimbSeverity;
        }

        private void SetRegionSeverity(LimbRegion region, LimbInjurySeverity severity)
        {
            if (region == LimbRegion.UpperLimb)
            {
                UpperLimbSeverity = severity;
            }
            else
            {
                LowerLimbSeverity = severity;
            }
        }

        private void PublishAndReplicateChange(LimbRegion region, LimbInjurySeverity previous, LimbInjurySeverity current)
        {
            LimbMechanicalProfile profile = EvaluateMechanicalProfile();

            _eventBus?.Publish(new LimbInjuryStateChangedEvent(
                AuthorityEntityId,
                region,
                previous,
                current,
                profile.AllowedCapabilities,
                IsBleeding));

            if (_authority != null && _authority.HasStateAuthority)
            {
                LocationalInjuryReplicationState snapshot = CaptureAuthoritativeState(_authority.CurrentSimulationTick);
                _authority.Replicator?.ReplicateLocationalInjury(in snapshot);
            }
        }
    }
}
