using Explorator.Config;
using Explorator.Core.Enums;
using UnityEngine;

namespace Explorator.CharacterVisuals
{
    /// <summary>
    /// Zero-allocation distance-based Animation LOD throttler for AI humanoid rigs.
    /// Keeps nearby guards at full 60+ Hz bone evaluation while throttling distant AI bone updates
    /// based on <see cref="PerformanceBudgetsConfig"/> without touching authoritative AI logic.
    /// </summary>
    public sealed class AnimationLodThrottler
    {
        private float _accumulatedDelta;

        public UpdateLodTier LastEvaluatedTier { get; private set; } = UpdateLodTier.High;

        public bool ShouldUpdateThisFrame(
            Vector3 agentPosition,
            Vector3 viewer1Pos,
            bool hasViewer2,
            Vector3 viewer2Pos,
            float deltaTime,
            PerformanceBudgetsConfig cfg,
            out float effectiveAnimationDelta)
        {
            _accumulatedDelta += deltaTime;

            float minDistSqr = (agentPosition - viewer1Pos).sqrMagnitude;
            if (hasViewer2)
            {
                float d2 = (agentPosition - viewer2Pos).sqrMagnitude;
                if (d2 < minDistSqr) minDistSqr = d2;
            }

            float highMax = cfg.AnimationLodHighMaxDistance;
            float medMax = cfg.AnimationLodMediumMaxDistance;
            float requiredInterval;

            if (minDistSqr <= highMax * highMax)
            {
                LastEvaluatedTier = UpdateLodTier.High;
                requiredInterval = 0f;
            }
            else if (minDistSqr <= medMax * medMax)
            {
                LastEvaluatedTier = UpdateLodTier.Medium;
                requiredInterval = cfg.AnimationLodMediumIntervalSeconds;
            }
            else
            {
                LastEvaluatedTier = UpdateLodTier.Low;
                requiredInterval = cfg.AnimationLodLowIntervalSeconds;
            }

            if (_accumulatedDelta >= requiredInterval)
            {
                effectiveAnimationDelta = _accumulatedDelta;
                _accumulatedDelta = 0f;
                return true;
            }

            effectiveAnimationDelta = 0f;
            return false;
        }
    }
}
