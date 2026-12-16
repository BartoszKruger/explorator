using Explorator.Config;
using Explorator.Core.Enums;
using UnityEngine;

namespace Explorator.Modules.SituationalAwarenessUI
{
    /// <summary>
    /// Evaluated per-frame visual state for the minimalist center-screen aiming reticle (zero allocations).
    /// Dynamically reflects movement stance/gait AND GDO Section 3 Upper Limb (Arms) injury sway/expansion.
    /// </summary>
    public readonly struct ReticleVisualState
    {
        public readonly float SpreadPixels;
        public readonly Vector2 SwayOffsetPixels;
        public readonly float TickLengthPixels;
        public readonly float TickThicknessPixels;
        public readonly bool IsUpperLimbImpaired;
        public readonly bool IsHiddenInFirstAid;

        public ReticleVisualState(
            float spreadPixels,
            Vector2 swayOffsetPixels,
            float tickLengthPixels,
            float tickThicknessPixels,
            bool isUpperLimbImpaired,
            bool isHiddenInFirstAid)
        {
            SpreadPixels = spreadPixels;
            SwayOffsetPixels = swayOffsetPixels;
            TickLengthPixels = tickLengthPixels;
            TickThicknessPixels = tickThicknessPixels;
            IsUpperLimbImpaired = isUpperLimbImpaired;
            IsHiddenInFirstAid = isHiddenInFirstAid;
        }
    }

    /// <summary>
    /// Stateful, zero-allocation reticle spread and procedural Upper Limb weapon-sway evaluator
    /// reading exclusively from <see cref="IGameBalanceConfigProvider"/>.
    /// </summary>
    public sealed class ReticleHudStateEvaluator
    {
        private readonly IGameBalanceConfigProvider _configProvider;
        private float _currentSpreadPixels;
        private float _swayClock;
        private bool _initialized;

        public ReticleHudStateEvaluator(IGameBalanceConfigProvider configProvider)
        {
            _configProvider = configProvider;
        }

        public ReticleVisualState Evaluate(
            CharacterRootState rootState,
            MovementStance stance,
            LocomotionGait gait,
            LimbInjurySeverity upperLimbSeverity,
            float aimSwayMultiplier,
            float accuracySpreadMultiplier,
            float deltaTime)
        {
            OtsCameraAndReticleConfig cfg = _configProvider.Current.OtsCameraAndReticle;

            float baseSpread;
            if (rootState == CharacterRootState.Airborne)
            {
                baseSpread = cfg.ReticleSpreadAirbornePixels;
            }
            else if (gait == LocomotionGait.Sprint)
            {
                baseSpread = cfg.ReticleSpreadSprintPixels;
            }
            else if (gait == LocomotionGait.Walk)
            {
                baseSpread = cfg.ReticleSpreadWalkPixels;
            }
            else if (stance == MovementStance.Prone)
            {
                baseSpread = cfg.ReticleSpreadPronePixels > 0.1f ? cfg.ReticleSpreadPronePixels : cfg.ReticleSpreadCrouchPixels;
            }
            else if (stance == MovementStance.Crouching)
            {
                baseSpread = cfg.ReticleSpreadCrouchPixels;
            }
            else
            {
                baseSpread = cfg.ReticleSpreadIdlePixels;
            }

            float targetSpread = baseSpread * Mathf.Max(0.5f, accuracySpreadMultiplier);
            if (!_initialized)
            {
                _currentSpreadPixels = targetSpread;
                _initialized = true;
            }
            else if (deltaTime > 0f)
            {
                _currentSpreadPixels = Mathf.Lerp(
                    _currentSpreadPixels,
                    targetSpread,
                    Mathf.Clamp01(cfg.ReticleSpreadLerpSpeed * deltaTime));
            }

            bool upperInjured = upperLimbSeverity != LimbInjurySeverity.Intact;
            Vector2 swayOffset = Vector2.zero;

            if (upperInjured)
            {
                _swayClock += Mathf.Max(0f, deltaTime);
                float omega = cfg.UpperLimbReticleSwayFrequencyHz * (Mathf.PI * 2f);
                float extraSwayRatio = Mathf.Max(0.25f, aimSwayMultiplier - 1f);
                float amplitude = cfg.UpperLimbReticleSwayAmplitudePixels * extraSwayRatio;

                // Figure-8 / Lissajous arm instability sway driven by Upper Limb injury
                swayOffset = new Vector2(
                    Mathf.Sin(_swayClock * omega) * amplitude,
                    Mathf.Sin(_swayClock * omega * 2f) * (amplitude * 0.65f));
            }

            return new ReticleVisualState(
                _currentSpreadPixels,
                swayOffset,
                cfg.ReticleTickLengthPixels,
                cfg.ReticleTickThicknessPixels,
                upperInjured,
                isHiddenInFirstAid: rootState == CharacterRootState.FirstAid);
        }
    }
}
