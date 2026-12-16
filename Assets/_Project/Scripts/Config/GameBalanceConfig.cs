using System;
using Explorator.Core.Enums;
using Explorator.Core.Optimization.Pooling;
using Explorator.Core.Optimization.Scheduling;
using Explorator.Core.Optimization.Spatial;

namespace Explorator.Config
{
    /// <summary>
    /// Master Data Configuration schema for GDO v1.0.
    /// All gameplay balance numbers, timers, radii, multipliers, and optimization budgets live exclusively
    /// in externalized JSON / ScriptableObject data so future GDO revisions require zero code refactoring.
    /// Compatible with Unity JsonUtility and Inspector serialization.
    /// </summary>
    [Serializable]
    public sealed class GameBalanceConfig
    {
        public string SchemaVersion = "1.0.0";
        public LocomotionAndTraversalConfig LocomotionAndTraversal = new LocomotionAndTraversalConfig();
        public OtsCameraAndReticleConfig OtsCameraAndReticle = new OtsCameraAndReticleConfig();
        public AcousticPropagationConfig AcousticPropagation = new AcousticPropagationConfig();
        public LocationalInjuryConfig LocationalInjury = new LocationalInjuryConfig();
        public AISocialNetworkConfig AISocialNetwork = new AISocialNetworkConfig();
        public SituationalAwarenessUIConfig SituationalAwarenessUI = new SituationalAwarenessUIConfig();
        public PerformanceBudgetsConfig PerformanceBudgets = new PerformanceBudgetsConfig();
        public AnimationPolishConfig AnimationPolish = AnimationPolishConfig.CreateDefault();

        /// <summary>
        /// Builds a typed <see cref="DomainPoolSizing"/> snapshot from the active config.
        /// </summary>
        public DomainPoolSizing BuildPoolSizing()
        {
            PerformanceBudgetsConfig p = PerformanceBudgets;
            return new DomainPoolSizing(
                p.AcousticImpulsePoolInitial,
                p.AcousticImpulsePoolMax,
                p.BloodStainPoolInitial,
                p.BloodStainPoolMax,
                p.ImpactTracePoolInitial,
                p.ImpactTracePoolMax,
                p.MinimapMarkerPoolInitial,
                p.MinimapMarkerPoolMax);
        }

        /// <summary>
        /// Builds a typed <see cref="SpatialGridCellSizing"/> snapshot from the active config.
        /// </summary>
        public SpatialGridCellSizing BuildSpatialCellSizing()
        {
            PerformanceBudgetsConfig p = PerformanceBudgets;
            return new SpatialGridCellSizing(
                p.AIListenerCellSize,
                p.BloodTrailCellSize,
                p.BodyCellSize,
                p.CoverNodeCellSize,
                p.MinimapEntityCellSize);
        }

        /// <summary>
        /// Builds a typed <see cref="LodScheduleSettings"/> snapshot from the active config.
        /// </summary>
        public LodScheduleSettings BuildLodScheduleSettings()
        {
            PerformanceBudgetsConfig p = PerformanceBudgets;
            return new LodScheduleSettings(
                p.HighTierMaxDistance,
                p.MediumTierMaxDistance,
                p.LowTierMaxDistance,
                p.HighTierIntervalSeconds,
                p.MediumTierIntervalSeconds,
                p.LowTierIntervalSeconds,
                p.DormantTierIntervalSeconds,
                p.MaxAgentsUpdatedPerFrame);
        }
    }

    [Serializable]
    public sealed class LocomotionAndTraversalConfig
    {
        // Movement speeds (meters / second)
        public float StandingSlowSpeed;
        public float StandingWalkSpeed;
        public float StandingSprintSpeed;
        public float CrouchingSlowSpeed;
        public float CrouchingWalkSpeed;
        public float ProneCrawlSpeed;
        public float ProneStanceTransitionDurationSec;
        public float StealthMinSpeed;
        public float StealthMaxSpeed;
        public float StanceTransitionDurationSeconds;

        // Responsive Battlefield-grade ground locomotion, direction reversal, jump arc & mid-air control
        public float AccelerationRate;
        public float DecelerationRate;
        public float DirectionChangeBoost;
        public float TurnSpeedDegreesPerSecond;
        public float Gravity;
        public float GravityScale;
        public float ObstacleJumpVelocity;
        public float AirControlAcceleration;
        public float AirDrag;
        public float AirMaxHorizontalSpeedMultiplier;
        public float MinFallHeightForLegInjuryMeters;

        // Swept capsule collision geometry & depenetration
        public float CapsuleRadius;
        public float CapsuleHeight;
        public float CapsuleCrouchHeight;
        public float ProneCapsuleHeight;
        public float ProneCapsuleCenterY;
        public float CapsuleSkinWidth;
        public int MaxCollisionSlideIterations;
        public float MaxStepOffsetMeters;
        public float MaxSlopeAngleDegrees;

        // Cover, dynamic height matching, lateral traversal, camera-directed cover-to-cover, and leaning
        public float CoverAttachMaxDistance;
        public float CoverSnapDurationSeconds;
        public float CoverTransitionMaxDistance;
        public float CoverTransitionDurationSeconds;
        public float CoverProbeRadius;
        public float HighCoverMinHeight;
        public float CoverHeadSafetyMargin;
        public float CoverEdgeSafeInset;
        public float CoverLateralMoveSpeed;
        public float MaxCoverToCoverRange;
        public float CoverToCoverAimConeDeg;
        public float CoverToCoverMoveSpeed;
        public float CoverToCoverNoiseRadius;
        public float LeanHorizontalOffset;
        public float LeanVerticalOffset;
        public float LeanTransitionDurationSeconds;

        // Vertical traversal, high-wall ledge hang, directional ledge jumps, pipe mount/dismount, and 2P co-op boost
        public float SpaceClimbHoldThresholdSec;
        public float LowObstacleMaxVaultHeight;
        public float LowObstacleVaultDurationSeconds;
        public float HighWallLedgeMinHeight;
        public float MaxHighWallClimbHeight;
        public float MinHighWallClimbHeight;
        public float HighWallForwardProbeDistance;
        public float HighWallLandingForwardInset;
        public float HighWallVerticalPhaseRatio;
        public float LedgeHangVerticalOffset;
        public float HandSpanHalfWidth;
        public float LedgeEndSafeInset;
        public float HandIKVisualMargin;
        public float TopOutLateralEdgeInset;
        public float WallStandoffOffset;
        public float CornerConnectionRadius;
        public float PipeToLedgeJumpRange;
        public float LedgeWallStandoffBuffer;
        public float LedgeCornerEndpointMargin;
        public float LedgeCornerWrapReach;
        public float LedgeCornerTransitionDurationSec;
        public float LedgeShimmySlowSpeed;
        public float LedgeShimmyRapidSpeed;
        public float BackwardLedgeJumpRange;
        public float HorizontalLedgeJumpRange;
        public float HorizontalLedgeJumpMinGap;
        public float HorizontalLedgeJumpMaxRange;
        public float HorizontalLedgeVerticalTolerance;
        public float VerticalLedgeJumpRange;
        public float LedgeJumpCatchRadius;
        public float ControlDropHoldThresholdSec;
        public float MaxLedgeDropCatchDistance;
        public float TopEdgeMountForwardReach;
        public float LedgeDropCatchNoiseMultiplier;
        public float LedgeTopEdgeMountDurationSec;
        public float LedgeDropToLowerDurationSec;
        public float VerticalPipeGrabRadius;
        public float VerticalPipeTopHandReachOffset;
        public float VerticalPipeBottomFootOffset;
        public float PipeToWallTopOutHorizontalReach;
        public float PipeToWallTopOutMinDeltaY;
        public float PipeToWallTopOutMaxDeltaY;
        public float OverheadPipeGrabReach;
        public float OverheadPipeHangVerticalOffset;
        public float PipeDismountSeparation;
        public float PipeDismountDownwardOffset;
        public float PipeRegrabCooldownSec;
        public float WallScaleSpeed;
        public float WallMantleDurationSeconds;
        public float LedgeShimmySpeed;
        public float LedgeMantleDurationSeconds;
        public float LedgeDynamicJumpMaxHorizontalDistance;
        public float LedgeDynamicJumpMaxVerticalDistance;
        public float LedgeDynamicJumpDurationSeconds;
        public float PipeClimbSpeed;
        public float HorizontalPipeTraverseSpeed;
        public float MaxGrabReachDistance;
        public float TraversalProbeRadius;
        public float CoopBoostAssistRadius;
        public float CoopBoostMaxHeight;
        public float CoopBoostDurationSeconds;

        // Generic handling stability baseline (modified by Upper Limb injury state)
        public float BaseAimSwayMultiplier;
        public float BaseRecoilMultiplier;
        public float BaseReloadSpeedMultiplier;
        public float BaseAccuracySpreadMultiplier;
    }

    [Serializable]
    public sealed class OtsCameraAndReticleConfig
    {
        // Mouse look sensitivity & pitch clamp
        public float MouseSensitivityX;
        public float MouseSensitivityY;
        public bool InvertMouseY;
        public float CameraMinPitchDegrees;
        public float CameraMaxPitchDegrees;

        // Over-the-Shoulder (OTS) positioning
        public float OtsCameraOffsetX;
        public float OtsCameraDistance;
        public float OtsCameraHeight;
        public float OtsCrouchHeightOffset;
        public float OtsProneCameraHeightOffset;
        public float OtsProneMinFloorClearance;
        public float OtsOverheadPipePivotDropOffset;
        public float OtsOverheadPipeCameraDistance;
        public float OtsOverheadPipeSideOffset;
        public float OtsOverheadPipeMaxCeilingMargin;
        public float OtsPipeCameraTransitionDurationSec;
        public float OtsLeanCameraOffsetMultiplier;

        // Spring-arm wall-collision avoidance & near-clip safety
        public float OtsCameraCollisionRadius;
        public float OtsCameraCollisionPadding;
        public float OtsCameraMinDistance;
        public float OtsCameraNearFadeDistance;
        public float OtsCameraPullInSpeed;
        public float OtsCameraReturnSpeed;

        // Center-screen aim raycast & systemic reticle HUD
        public float MaxAimRayDistanceMeters;
        public float ManualTagReticleConeDegrees;
        public float ReticleSpreadIdlePixels;
        public float ReticleSpreadCrouchPixels;
        public float ReticleSpreadPronePixels;
        public float ReticleSpreadWalkPixels;
        public float ReticleSpreadSprintPixels;
        public float ReticleSpreadAirbornePixels;
        public float ReticleSpreadLerpSpeed;
        public float ReticleTickLengthPixels;
        public float ReticleTickThicknessPixels;
        public float UpperLimbReticleSwayAmplitudePixels;
        public float UpperLimbReticleSwayFrequencyHz;
    }

    [Serializable]
    public sealed class AcousticPropagationConfig
    {
        // Base movement & action noise radii (meters)
        public float StandingSlowNoiseRadius;
        public float StandingWalkNoiseRadius;
        public float StandingSprintNoiseRadius;
        public float CrouchingSlowNoiseRadius;
        public float CrouchingWalkNoiseRadius;
        public float ProneCrawlNoiseRadius;
        public float ProneNoiseRadiusMin;
        public float ProneNoiseRadiusMax;
        public float StealthMinNoiseRadius;
        public float StealthMaxNoiseRadius;
        public float TraversalActionNoiseRadius;
        public float TraversalDynamicGrabNoiseRadius;
        public float TraversalDynamicJumpNoiseRadius;
        public float TraversalSilentVelocityThreshold;
        public float TraversalMaxVelocityForFullNoise;
        public float SprintNoiseIntervalSeconds;
        public float WalkNoiseIntervalSeconds;
        public float StealthNoiseIntervalSeconds;
        public float TraversalNoiseIntervalSeconds;
        public float NeutralizationLethalNoiseRadius;
        public float NeutralizationNonLethalNoiseRadius;

        // Surface acoustic multipliers
        public float DefaultSurfaceMultiplier;
        public float SoftSurfaceMultiplier;
        public float HardSurfaceMultiplier;
        public float MetallicSurfaceMultiplier;
        public float WetSurfaceMultiplier;
        public float DebrisSurfaceMultiplier;

        // Geometry & wave propagation parameters (GDO Section 4.1 & 8.2)
        public float OpenSpaceAttenuationPerMeter;
        public float CorridorPropagationMultiplier;
        public float EnclosedRoomAttenuationPerMeter;
        public float SemiEnclosedAttenuationPerMeter;
        public float GeometryOcclusionAttenuationFactor;
        public float SolidWallOcclusionAttenuation;
        public float FloorCeilingOcclusionAttenuation;
        public float PortalDiffractionLossPerHop;
        public float DropFromHeightNoiseRadius;
        public float ClosedPortalTransmittance;
        public float OpenPortalTransmittance;
        public float MinimumAudibleIntensityThreshold;

        // Optimization & throttling budgets
        public int MaxPortalGraphHops;
        public float FootstepEmissionMinIntervalSeconds;
        public int MaxOcclusionQueriesPerFrame;

        public float GetSurfaceMultiplier(SurfaceAcousticType surfaceType)
        {
            switch (surfaceType)
            {
                case SurfaceAcousticType.Soft: return SoftSurfaceMultiplier;
                case SurfaceAcousticType.Hard: return HardSurfaceMultiplier;
                case SurfaceAcousticType.Metallic: return MetallicSurfaceMultiplier;
                case SurfaceAcousticType.Wet: return WetSurfaceMultiplier;
                case SurfaceAcousticType.Debris: return DebrisSurfaceMultiplier;
                default: return DefaultSurfaceMultiplier;
            }
        }

        public float GetEnvironmentAttenuation(AcousticEnvironmentType environmentType)
        {
            switch (environmentType)
            {
                case AcousticEnvironmentType.Corridor:
                    return OpenSpaceAttenuationPerMeter / (CorridorPropagationMultiplier > 0.001f ? CorridorPropagationMultiplier : 1f);
                case AcousticEnvironmentType.EnclosedRoom:
                    return EnclosedRoomAttenuationPerMeter;
                case AcousticEnvironmentType.SemiEnclosed:
                    return SemiEnclosedAttenuationPerMeter;
                default:
                    return OpenSpaceAttenuationPerMeter;
            }
        }
    }

    [Serializable]
    public sealed class LocationalInjuryConfig
    {
        // Discrete Upper Limb mechanical penalties (no global HP bar)
        public float UpperLimbImpairedAimSwayMultiplier;
        public float UpperLimbImpairedRecoilMultiplier;
        public float UpperLimbImpairedReloadSpeedMultiplier;
        public float UpperLimbImpairedAccuracySpreadMultiplier;
        public float UpperLimbImpairedClimbSpeedMultiplier;
        public float UpperLimbImpairedClimbNoiseMultiplier;
        public float UpperLimbIncapacitatedAimSwayMultiplier;
        public float UpperLimbIncapacitatedRecoilMultiplier;
        public float UpperLimbIncapacitatedReloadSpeedMultiplier;
        public float UpperLimbIncapacitatedAccuracySpreadMultiplier;
        public float UpperLimbIncapacitatedClimbSpeedMultiplier;
        public float UpperLimbIncapacitatedClimbNoiseMultiplier;
        public bool UpperLimbImpairedBlocksTwoHanded;
        public bool UpperLimbIncapacitatedBlocksVerticalTraversal;
        public bool UpperLimbIncapacitatedBlocksTakedown;
        public bool UpperLimbIncapacitatedBlocksBodyCarry;

        // Discrete Lower Limb mechanical penalties (GDO Section 3 hard locks)
        public float LowerLimbImpairedMoveSpeedMultiplier;
        public float LowerLimbIncapacitatedMoveSpeedMultiplier;
        public bool LowerLimbImpairedCausesLimp;
        public bool LowerLimbImpairedBlocksSprint;
        public bool LowerLimbImpairedBlocksObstacleJump;
        public bool LowerLimbImpairedBlocksVerticalTraversal;
        public bool LowerLimbIncapacitatedBlocksVerticalTraversal;
        public bool LowerLimbIncapacitatedBlocksCoopBoost;

        // Prone crawl injury modifiers (GDO Section 3: legs still allow crawling behind cover; arms slow & roughen crawl)
        public float InjuredLegProneSpeedMultiplier;
        public float InjuredArmProneSpeedMultiplier;
        public float InjuredArmProneNoiseMultiplier;

        // Bleeding & Combat First Aid recovery (GDO Sections 3 & 6)
        public float BleedingTrailDropIntervalSeconds;
        public float BloodStainLifetimeSeconds;
        public bool RequireCoverForFirstAid;
        public float SelfFirstAidDurationSeconds;
        public float CoopPartnerFirstAidDurationSeconds;
        public float CoopFirstAidAssistRangeMeters;
        public float FirstAidNoiseRadius;
        public float FirstAidCancelMovementThreshold;
    }

    [Serializable]
    public sealed class AISocialNetworkConfig
    {
        // Sensory perception
        public float BaseVisionRangeMeters;
        public float BaseVisionHalfAngleDegrees;
        public float PeripheralVisionRangeMeters;
        public float PeripheralVisionHalfAngleDegrees;
        public float HearingSuspicionThreshold;
        public float HearingAlertThreshold;
        public float SuspicionFillRatePerSecond;
        public float SuspicionDecayRatePerSecond;
        public float AlertEscalationThreshold;
        public float CombatEscalationThreshold;
        public float AlertDecayToUnawareSeconds;

        // Neutralization aftermath & evidence detection
        public float NonLethalUnconsciousDurationSeconds;
        public float LethalBloodTrailSpawnDelaySeconds;
        public int LethalBloodTrailMarkerCount;
        public float BloodTrailMarkerSpacingMeters;
        public float EvidenceDetectionRangeMeters;
        public float BodyDiscoveryAlertEscalationSeconds;
        public bool UnconsciousDiscoveryTriggersAlarm;

        // Conversational Continuity
        public float ConversationMaxPartnerDistanceMeters;
        public float ConversationSilenceToleranceSeconds;
        public float ConversationInterruptionInvestigationDelaySeconds;

        // Scheduled HQ Check-ins
        public float CheckInIntervalSeconds;
        public float CheckInGraceWindowSeconds;
        public int MissedCheckInsForLocalizedSearch;
        public int MissedCheckInsForFullLockdown;
        public float HQResponseDispatchDelaySeconds;

        // Simultaneous 2-Player Co-op Takedowns
        public float CoopTakedownSyncWindowSeconds;
        public float CoopTakedownMaxPartnerDistanceMeters;
    }

    [Serializable]
    public sealed class SituationalAwarenessUIConfig
    {
        // Topography-only minimap by default (GDO v1.0)
        public bool TopographyOnlyByDefault;
        public bool ShowFovConeOnlyForTaggedTargets;
        public float DefaultMinimapZoomMeters;
        public float MinMinimapZoomMeters;
        public float MaxMinimapZoomMeters;

        // Manual Threat Tagging
        public float MaxTagRangeMeters;
        public float TagAcquisitionHoldSeconds;
        public int MaxSimultaneousTaggedTargets;
        public float TaggedFovConeUpdateIntervalSeconds;

        // Transient Direct Line-of-Sight Minimap Projection (untagged enemies in clear direct sight)
        public float DirectSightMinimapMaxRange;
        public float DirectSightMinimapHalfAngleDeg;
        public float DirectSightLoSUpdateIntervalSec;
    }

    [Serializable]
    public sealed class PerformanceBudgetsConfig
    {
        // Spatial hash grid cell sizes (meters)
        public float AIListenerCellSize;
        public float BloodTrailCellSize;
        public float BodyCellSize;
        public float CoverNodeCellSize;
        public float MinimapEntityCellSize;

        // Time-sliced distance LOD scheduling
        public float HighTierMaxDistance;
        public float MediumTierMaxDistance;
        public float LowTierMaxDistance;
        public float HighTierIntervalSeconds;
        public float MediumTierIntervalSeconds;
        public float LowTierIntervalSeconds;
        public float DormantTierIntervalSeconds;
        public int MaxAgentsUpdatedPerFrame;

        // Pre-allocated object pool capacities
        public int AcousticImpulsePoolInitial;
        public int AcousticImpulsePoolMax;
        public int BloodStainPoolInitial;
        public int BloodStainPoolMax;
        public int ImpactTracePoolInitial;
        public int ImpactTracePoolMax;
        public int MinimapMarkerPoolInitial;
        public int MinimapMarkerPoolMax;

        // Animation Distance LOD throttling for distant AI humanoid rigs
        public float AnimationLodHighMaxDistance;
        public float AnimationLodMediumMaxDistance;
        public float AnimationLodMediumIntervalSeconds;
        public float AnimationLodLowIntervalSeconds;

        // Hot-reload polling cadence
        public float ConfigFilePollIntervalSeconds;
    }

    /// <summary>
    /// Externalized pose-blending, second-order spring-damper, IK weight-ramping, and secondary-motion parameters
    /// for articulated Player 1, Player 2, and AI Guard procedural animation (zero hardcoded magic numbers).
    /// </summary>
    [Serializable]
    public sealed class AnimationPolishConfig
    {
        // Multi-state crossfade blend durations (seconds)
        public float DefaultStateBlendDurationSec;
        public float StanceTransitionBlendDurationSec;
        public float TraversalEntryBlendDurationSec;
        public float CoverEntryBlendDurationSec;
        public float FirstAidBlendDurationSec;

        // Second-order critically damped spring-damper stiffness & damping coefficients
        public float PelvisHeightSpringStiffness;
        public float PelvisHeightSpringDamping;
        public float TorsoLeanSpringStiffness;
        public float TorsoLeanSpringDamping;
        public float HeadLookSpringStiffness;
        public float HeadLookSpringDamping;
        public float WeaponAimSpringStiffness;
        public float WeaponAimSpringDamping;
        public float CoverPivotSpringStiffness;
        public float CoverPivotSpringDamping;

        // Smooth Hand & Foot IK weight ramping durations (seconds)
        public float IkBlendInDurationSec;
        public float IkBlendOutDurationSec;

        // Secondary motion, jump/land shock absorption, sharp-turn banking & ledge catch damping
        public float LandingCompressionScale;
        public float LandingCompressionRecoverySpeed;
        public float TurnBankLeanScale;
        public float IdleBreathingAmplitude;
        public float LedgeCatchSwingAmplitude;
        public float LedgeCatchSwingDamping;

        public static AnimationPolishConfig CreateDefault()
        {
            return new AnimationPolishConfig
            {
                DefaultStateBlendDurationSec = 0.16f,
                StanceTransitionBlendDurationSec = 0.26f,
                TraversalEntryBlendDurationSec = 0.14f,
                CoverEntryBlendDurationSec = 0.18f,
                FirstAidBlendDurationSec = 0.24f,
                PelvisHeightSpringStiffness = 180.0f,
                PelvisHeightSpringDamping = 26.0f,
                TorsoLeanSpringStiffness = 140.0f,
                TorsoLeanSpringDamping = 22.0f,
                HeadLookSpringStiffness = 160.0f,
                HeadLookSpringDamping = 24.0f,
                WeaponAimSpringStiffness = 210.0f,
                WeaponAimSpringDamping = 28.0f,
                CoverPivotSpringStiffness = 150.0f,
                CoverPivotSpringDamping = 23.0f,
                IkBlendInDurationSec = 0.11f,
                IkBlendOutDurationSec = 0.13f,
                LandingCompressionScale = 0.22f,
                LandingCompressionRecoverySpeed = 5.2f,
                TurnBankLeanScale = 16.0f,
                IdleBreathingAmplitude = 1.6f,
                LedgeCatchSwingAmplitude = 14.0f,
                LedgeCatchSwingDamping = 6.5f
            };
        }
    }
}
