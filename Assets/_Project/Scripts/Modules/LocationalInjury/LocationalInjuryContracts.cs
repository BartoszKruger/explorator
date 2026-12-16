using Explorator.Core.Authority;
using Explorator.Core.Enums;
using Explorator.Core.Identifiers;
using UnityEngine;

namespace Explorator.Modules.LocationalInjury
{
    /// <summary>
    /// Discrete locational trauma event from gunshots or falls applied directly to Upper or Lower limbs (no global HP bar).
    /// </summary>
    public readonly struct LimbTraumaImpact
    {
        public readonly SimEntityId InstigatorEntityId;
        public readonly InjuryDamageSource DamageSource;
        public readonly LimbRegion TargetRegion;
        public readonly LimbInjurySeverity ResultingMinimumSeverity;
        public readonly bool CausesBleeding;
        public readonly Vector3 ImpactWorldPoint;

        public LimbTraumaImpact(
            SimEntityId instigatorEntityId,
            LimbRegion targetRegion,
            LimbInjurySeverity resultingMinimumSeverity,
            bool causesBleeding,
            Vector3 impactWorldPoint,
            InjuryDamageSource damageSource = InjuryDamageSource.Gunshot)
        {
            InstigatorEntityId = instigatorEntityId;
            DamageSource = damageSource;
            TargetRegion = targetRegion;
            ResultingMinimumSeverity = resultingMinimumSeverity;
            CausesBleeding = causesBleeding;
            ImpactWorldPoint = impactWorldPoint;
        }
    }

    /// <summary>
    /// Biomechanical capability locks and performance modifiers derived exclusively from discrete
    /// Upper/Lower limb injury states, First Aid defenseless lock, and externalized <c>GameBalanceConfig</c>.
    /// </summary>
    public readonly struct LimbMechanicalProfile
    {
        public readonly MechanicalCapabilityFlags AllowedCapabilities;
        public readonly float MoveSpeedMultiplier;
        public readonly float AimSwayMultiplier;
        public readonly float RecoilMultiplier;
        public readonly float ReloadSpeedMultiplier;
        public readonly float AccuracySpreadMultiplier;
        public readonly float ClimbSpeedMultiplier;
        public readonly float ClimbNoiseMultiplier;
        public readonly float ProneSpeedMultiplier;
        public readonly float ProneNoiseMultiplier;
        public readonly bool IsLimping;
        public readonly bool IsDefenselessInFirstAid;

        public LimbMechanicalProfile(
            MechanicalCapabilityFlags allowedCapabilities,
            float moveSpeedMultiplier,
            float aimSwayMultiplier,
            float recoilMultiplier,
            float reloadSpeedMultiplier,
            float accuracySpreadMultiplier,
            float climbSpeedMultiplier,
            float climbNoiseMultiplier,
            bool isLimping,
            bool isDefenselessInFirstAid,
            float proneSpeedMultiplier = 1f,
            float proneNoiseMultiplier = 1f)
        {
            AllowedCapabilities = allowedCapabilities;
            MoveSpeedMultiplier = moveSpeedMultiplier;
            AimSwayMultiplier = aimSwayMultiplier;
            RecoilMultiplier = recoilMultiplier;
            ReloadSpeedMultiplier = reloadSpeedMultiplier;
            AccuracySpreadMultiplier = accuracySpreadMultiplier;
            ClimbSpeedMultiplier = climbSpeedMultiplier;
            ClimbNoiseMultiplier = climbNoiseMultiplier;
            ProneSpeedMultiplier = proneSpeedMultiplier;
            ProneNoiseMultiplier = proneNoiseMultiplier;
            IsLimping = isLimping;
            IsDefenselessInFirstAid = isDefenselessInFirstAid;
        }

        public bool HasCapability(MechanicalCapabilityFlags flag) => (AllowedCapabilities & flag) == flag;
    }

    /// <summary>
    /// Request to initiate self-administered or 2-player co-op partner-assisted First Aid behind cover.
    /// </summary>
    public readonly struct FirstAidRequest
    {
        public readonly SimEntityId PatientEntityId;
        public readonly SimEntityId ProviderEntityId;
        public readonly LimbRegion TargetRegion;
        public readonly FirstAidMode Mode;
        public readonly bool PatientIsInSafeCover;
        public readonly Vector3 PatientPosition;
        public readonly Vector3 ProviderPosition;

        public FirstAidRequest(
            SimEntityId patientEntityId,
            SimEntityId providerEntityId,
            LimbRegion targetRegion,
            FirstAidMode mode,
            bool patientIsInSafeCover,
            Vector3 patientPosition,
            Vector3 providerPosition)
        {
            PatientEntityId = patientEntityId;
            ProviderEntityId = providerEntityId;
            TargetRegion = targetRegion;
            Mode = mode;
            PatientIsInSafeCover = patientIsInSafeCover;
            PatientPosition = patientPosition;
            ProviderPosition = providerPosition;
        }
    }

    /// <summary>
    /// Per-actor locational injury state container (no scalar health bar).
    /// </summary>
    public interface IInjuryReceiver : IAuthoritativeState<LocationalInjuryReplicationState>
    {
        LimbInjurySeverity UpperLimbSeverity { get; }
        LimbInjurySeverity LowerLimbSeverity { get; }
        bool IsBleeding { get; }
        bool IsInFirstAid { get; }
        bool HasAnyInjury { get; }

        void ApplyLocationalTrauma(in LimbTraumaImpact impact);
        void RestoreLimbSeverity(LimbRegion region, LimbInjurySeverity restoredSeverity, bool stopBleeding);
        void SetFirstAidDefenselessLock(bool isDefenseless);
        void ResetToHealthy();
        LimbMechanicalProfile EvaluateMechanicalProfile();
    }

    /// <summary>
    /// Authoritative Combat First Aid coordinator supporting self-bandaging behind cover
    /// and 2-player co-op partner assistance that accelerates completion.
    /// </summary>
    public interface IFirstAidCoordinator : IAuthoritativeState<FirstAidReplicationState>
    {
        bool IsFirstAidActive(SimEntityId patientEntityId);
        bool TryGetActiveSession(SimEntityId patientEntityId, out FirstAidReplicationState sessionState);
        bool TryBeginFirstAid(in FirstAidRequest request);
        bool TryAttachCoopAssistant(SimEntityId patientEntityId, SimEntityId partnerEntityId, Vector3 patientPos, Vector3 partnerPos);
        bool TryDetachCoopAssistant(SimEntityId patientEntityId, SimEntityId partnerEntityId);
        void TickFirstAid(float deltaTime);
        void ValidatePatientContinuity(SimEntityId patientEntityId, Vector3 currentPatientPosition, bool isInSafeCover);
        void CancelFirstAid(SimEntityId patientEntityId);
    }

    /// <summary>
    /// Top-level facade for the GDO v1.0 Locational Injury &amp; Combat First Aid subsystem.
    /// </summary>
    public interface ILocationalInjuryModule
    {
        IFirstAidCoordinator FirstAidCoordinator { get; }
        bool RegisterReceiver(IInjuryReceiver receiver);
        bool UnregisterReceiver(SimEntityId entityId);
        bool TryGetReceiver(SimEntityId entityId, out IInjuryReceiver receiver);
        bool TryGetMechanicalProfile(SimEntityId entityId, out LimbMechanicalProfile profile);
        void ApplyTrauma(SimEntityId targetEntityId, in LimbTraumaImpact impact);
        void TickBleedingAndFirstAid(float deltaTime, System.Func<SimEntityId, Vector3> positionLookup);
        void ReturnAllBloodMarkersToPool();
    }
}
