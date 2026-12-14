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
        public AcousticPropagationConfig AcousticPropagation = new AcousticPropagationConfig();
        public LocationalInjuryConfig LocationalInjury = new LocationalInjuryConfig();
        public AISocialNetworkConfig AISocialNetwork = new AISocialNetworkConfig();
        public SituationalAwarenessUIConfig SituationalAwarenessUI = new SituationalAwarenessUIConfig();
        public PerformanceBudgetsConfig PerformanceBudgets = new PerformanceBudgetsConfig();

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
        public float StealthMinSpeed;
        public float StealthMaxSpeed;
        public float StanceTransitionDurationSeconds;

        // Grounded weighty inertia & fall injury threshold
        public float AccelerationRate;
        public float DecelerationRate;
        public float TurnSpeedDegreesPerSecond;
        public float Gravity;
        public float ObstacleJumpVelocity;
        public float MinFallHeightForLegInjuryMeters;

        // Cover, adjacent cover-to-cover transitions, and leaning
        public float CoverAttachMaxDistance;
        public float CoverSnapDurationSeconds;
        public float CoverTransitionMaxDistance;
        public float CoverTransitionDurationSeconds;
        public float CoverProbeRadius;
        public float LeanHorizontalOffset;
        public float LeanVerticalOffset;
        public float LeanTransitionDurationSeconds;

        // Vertical traversal, horizontal pipes, ledge jumps, and 2-player co-op boost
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
    public sealed class AcousticPropagationConfig
    {
        // Base movement & action noise radii (meters)
        public float StandingSlowNoiseRadius;
        public float StandingWalkNoiseRadius;
        public float StandingSprintNoiseRadius;
        public float CrouchingSlowNoiseRadius;
        public float CrouchingWalkNoiseRadius;
        public float ProneCrawlNoiseRadius;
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

        // Hot-reload polling cadence
        public float ConfigFilePollIntervalSeconds;
    }
}
