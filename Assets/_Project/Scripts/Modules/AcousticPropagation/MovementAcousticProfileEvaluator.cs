using Explorator.Config;
using Explorator.Core.Enums;
using UnityEngine;

namespace Explorator.Modules.AcousticPropagation
{
    /// <summary>
    /// Result of evaluating a character's current locomotion or traversal state against GDO Section 2.2
    /// movement acoustic profiles.
    /// </summary>
    public readonly struct MovementAcousticSample
    {
        public readonly MovementAcousticProfile Profile;
        public readonly AcousticImpulseCategory Category;
        public readonly float BaseNoiseRadius;
        public readonly float EmissionIntervalSeconds;
        public readonly bool ShouldEmit;

        public MovementAcousticSample(
            MovementAcousticProfile profile,
            AcousticImpulseCategory category,
            float baseNoiseRadius,
            float emissionIntervalSeconds,
            bool shouldEmit)
        {
            Profile = profile;
            Category = category;
            BaseNoiseRadius = baseNoiseRadius;
            EmissionIntervalSeconds = emissionIntervalSeconds;
            ShouldEmit = shouldEmit;
        }
    }

    /// <summary>
    /// Pure config-driven evaluator mapping the 4 GDO Section 2.2 movement/noise profiles:
    /// (1) Sprint Very High, (2) Standard Walk Medium, (3) Stealth Minimal (analog-speed scaled),
    /// and (4) Traversal Dynamic-Velocity (silent below slow threshold, loud on rapid shimmy/grab/jump + Upper Limb penalty).
    /// </summary>
    public static class MovementAcousticProfileEvaluator
    {
        public static MovementAcousticSample EvaluateGrounded(
            MovementStance stance,
            LocomotionGait gait,
            float normalizedAnalogInput,
            float horizontalSpeed,
            AcousticPropagationConfig cfg)
        {
            if (gait == LocomotionGait.Idle || horizontalSpeed <= 0.05f || cfg == null)
            {
                return new MovementAcousticSample(MovementAcousticProfile.Silent, AcousticImpulseCategory.Footstep, 0f, 0f, false);
            }

            if (gait == LocomotionGait.Sprint)
            {
                return new MovementAcousticSample(
                    MovementAcousticProfile.SprintVeryHigh,
                    AcousticImpulseCategory.Footstep,
                    cfg.StandingSprintNoiseRadius,
                    cfg.SprintNoiseIntervalSeconds,
                    true);
            }

            if (stance == MovementStance.Crouching || stance == MovementStance.Prone || gait == LocomotionGait.SlowStealth)
            {
                float t = Mathf.Clamp01(normalizedAnalogInput);
                float baseRadius = stance == MovementStance.Prone
                    ? Mathf.Lerp(cfg.StealthMinNoiseRadius * 0.75f, cfg.ProneCrawlNoiseRadius, t)
                    : Mathf.Lerp(cfg.StealthMinNoiseRadius, cfg.StealthMaxNoiseRadius, t);

                return new MovementAcousticSample(
                    MovementAcousticProfile.StealthMinimal,
                    AcousticImpulseCategory.Footstep,
                    baseRadius,
                    cfg.StealthNoiseIntervalSeconds,
                    baseRadius > 0.01f);
            }

            // Standard Walk
            return new MovementAcousticSample(
                MovementAcousticProfile.StandardWalkMedium,
                AcousticImpulseCategory.Footstep,
                cfg.StandingWalkNoiseRadius,
                cfg.WalkNoiseIntervalSeconds,
                true);
        }

        public static MovementAcousticSample EvaluateTraversalContinuous(
            float traversalVelocityMetersPerSecond,
            float upperLimbClimbNoiseMultiplier,
            AcousticPropagationConfig cfg)
        {
            if (cfg == null || traversalVelocityMetersPerSecond <= cfg.TraversalSilentVelocityThreshold)
            {
                // GDO Section 2.2: Slow, deliberate ledge/pipe movement is completely silent.
                return new MovementAcousticSample(MovementAcousticProfile.Silent, AcousticImpulseCategory.Traversal, 0f, 0f, false);
            }

            float denom = Mathf.Max(0.05f, cfg.TraversalMaxVelocityForFullNoise - cfg.TraversalSilentVelocityThreshold);
            float velocityRatio = Mathf.Clamp01((traversalVelocityMetersPerSecond - cfg.TraversalSilentVelocityThreshold) / denom);
            float scaledRadius = cfg.TraversalActionNoiseRadius * velocityRatio * Mathf.Max(1f, upperLimbClimbNoiseMultiplier);

            return new MovementAcousticSample(
                MovementAcousticProfile.TraversalDynamic,
                AcousticImpulseCategory.Traversal,
                scaledRadius,
                cfg.TraversalNoiseIntervalSeconds,
                scaledRadius > 0.01f);
        }

        public static float EvaluateTraversalGrabNoiseRadius(float upperLimbClimbNoiseMultiplier, AcousticPropagationConfig cfg)
        {
            return cfg != null
                ? cfg.TraversalDynamicGrabNoiseRadius * Mathf.Max(1f, upperLimbClimbNoiseMultiplier)
                : 0f;
        }

        public static float EvaluateTraversalJumpNoiseRadius(float upperLimbClimbNoiseMultiplier, AcousticPropagationConfig cfg)
        {
            return cfg != null
                ? cfg.TraversalDynamicJumpNoiseRadius * Mathf.Max(1f, upperLimbClimbNoiseMultiplier)
                : 0f;
        }
    }
}
