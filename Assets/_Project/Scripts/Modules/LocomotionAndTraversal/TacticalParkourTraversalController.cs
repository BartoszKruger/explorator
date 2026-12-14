using System;
using Explorator.Config;
using Explorator.Core.Enums;
using Explorator.Core.Identifiers;
using UnityEngine;

namespace Explorator.Modules.LocomotionAndTraversal
{
    /// <summary>
    /// Modular Tactical Parkour &amp; Vertical Traversal controller (GDO Section 2.1):
    /// - High Walls &amp; Obstacles (mantle / pull-up onto elevated surfaces)
    /// - Vertical Facade Pipes (climbing up/down along vertical pipe splines)
    /// - Horizontal Ceiling Pipes (jumping onto &amp; hanging suspended above patrols, horizontal traverse)
    /// - Architectural Ledges (grab, velocity-controlled sideways shimmy, mantle, dynamic horizontal/vertical ledge jump)
    /// Strictly respects Lower Limb hard locks and Upper Limb slower + noisier climbing penalties.
    /// </summary>
    public sealed class TacticalParkourTraversalController : ITraversalController
    {
        private readonly SimEntityId _actorEntityId;
        private readonly IGameBalanceConfigProvider _configProvider;
        private readonly TraversalEnvironmentRegistry _environmentRegistry;
        private readonly Action<CharacterNoiseEmission> _onEmitNoise;

        private TraversalAnchorDescriptor _activeAnchor;
        private TraversalAnchorDescriptor _dynamicJumpTargetAnchor;
        private Vector3 _currentPosition;
        private Vector3 _actionStartPosition;
        private Vector3 _actionEndPosition;
        private float _actionElapsed;
        private float _actionDuration;
        private float _continuousNoiseCooldown;

        public TraversalMode ActiveTraversalMode { get; private set; }
        public CharacterSubState ActiveTraversalSubState { get; private set; }
        public TraversalAnchorDescriptor ActiveAnchor => _activeAnchor;
        public bool IsTraversing => ActiveTraversalMode != TraversalMode.None;
        public float NormalizedTraversalProgress { get; private set; }
        public float CurrentTraversalSpeed { get; private set; }
        public Vector3 CurrentAnchorPosition => _currentPosition;

        public TacticalParkourTraversalController(
            SimEntityId actorEntityId,
            IGameBalanceConfigProvider configProvider,
            TraversalEnvironmentRegistry environmentRegistry,
            Action<CharacterNoiseEmission> onEmitNoise = null)
        {
            _actorEntityId = actorEntityId;
            _configProvider = configProvider ?? throw new ArgumentNullException(nameof(configProvider));
            _environmentRegistry = environmentRegistry ?? throw new ArgumentNullException(nameof(environmentRegistry));
            _onEmitNoise = onEmitNoise;
        }

        public bool TryBeginTraversal(in TraversalAnchorDescriptor anchor, MechanicalCapabilityFlags allowedCapabilities)
        {
            var ctx = new CharacterCapabilityContext(
                allowedCapabilities,
                moveSpeedMultiplier: 1f,
                climbSpeedMultiplier: 1f,
                climbNoiseMultiplier: 1f,
                isLimping: false,
                isInFirstAid: false,
                activeFirstAidMode: FirstAidMode.None,
                firstAidNormalizedProgress: 0f);

            return TryBeginTraversalAt(in anchor, anchor.WorldPosition, in ctx);
        }

        public bool TryBeginTraversalAt(
            in TraversalAnchorDescriptor anchor,
            Vector3 actorPosition,
            in CharacterCapabilityContext capabilityContext)
        {
            if (!anchor.AnchorEntityId.IsValid || anchor.SupportedMode == TraversalMode.None)
            {
                return false;
            }

            // GDO Section 3: Lower Limb injury completely blocks climbing walls, pipes, and ledges.
            if (capabilityContext.IsInFirstAid || !capabilityContext.HasCapability(MechanicalCapabilityFlags.VerticalTraversal))
            {
                return false;
            }

            LocomotionAndTraversalConfig locoCfg = _configProvider.Current.LocomotionAndTraversal;
            AcousticPropagationConfig acCfg = _configProvider.Current.AcousticPropagation;
            float climbSpeedMult = Mathf.Max(0.15f, capabilityContext.ClimbSpeedMultiplier);

            _activeAnchor = anchor;
            _actionStartPosition = actorPosition;
            _currentPosition = TraversalEnvironmentRegistry.ClosestPointOnSegment(anchor.SegmentStart, anchor.SegmentEnd, actorPosition);
            _actionElapsed = 0f;
            NormalizedTraversalProgress = 0f;
            CurrentTraversalSpeed = 0f;
            _continuousNoiseCooldown = 0f;

            switch (anchor.SupportedMode)
            {
                case TraversalMode.WallScale:
                case TraversalMode.LedgeMantle:
                    ActiveTraversalMode = anchor.SupportedMode;
                    ActiveTraversalSubState = anchor.SupportedMode == TraversalMode.WallScale
                        ? CharacterSubState.WallMantle
                        : CharacterSubState.LedgeMantle;
                    _actionEndPosition = anchor.MantleDestination;
                    float baseDuration = anchor.SupportedMode == TraversalMode.WallScale
                        ? locoCfg.WallMantleDurationSeconds
                        : locoCfg.LedgeMantleDurationSeconds;
                    _actionDuration = Mathf.Max(0.1f, baseDuration / climbSpeedMult);
                    EmitGrabClatterNoise(capabilityContext.ClimbNoiseMultiplier, acCfg);
                    return true;

                case TraversalMode.LedgeHang:
                case TraversalMode.LedgeShimmy:
                    ActiveTraversalMode = TraversalMode.LedgeHang;
                    ActiveTraversalSubState = CharacterSubState.LedgeHang;
                    _actionDuration = 0f;
                    EmitGrabClatterNoise(capabilityContext.ClimbNoiseMultiplier, acCfg);
                    return true;

                case TraversalMode.PipeClimb:
                    ActiveTraversalMode = TraversalMode.PipeClimb;
                    ActiveTraversalSubState = CharacterSubState.VerticalPipeClimb;
                    _actionDuration = 0f;
                    EmitGrabClatterNoise(capabilityContext.ClimbNoiseMultiplier, acCfg);
                    return true;

                case TraversalMode.HorizontalPipeHang:
                    ActiveTraversalMode = TraversalMode.HorizontalPipeHang;
                    ActiveTraversalSubState = CharacterSubState.HorizontalPipeHang;
                    _actionDuration = 0f;
                    EmitGrabClatterNoise(capabilityContext.ClimbNoiseMultiplier, acCfg);
                    return true;

                default:
                    return false;
            }
        }

        /// <summary>
        /// Dynamic ledge-to-ledge jump (horizontally or vertically) from current ledge or pipe.
        /// Generates localized dynamic jump clatter scaled by Upper Limb noise multiplier.
        /// </summary>
        public bool TryDynamicLedgeJump(
            Vector2 jumpDirectionInput,
            Vector3 actorForward,
            in CharacterCapabilityContext capabilityContext)
        {
            if (!IsTraversing
                || ActiveTraversalMode == TraversalMode.LedgeDynamicJump
                || ActiveTraversalMode == TraversalMode.WallScale
                || ActiveTraversalMode == TraversalMode.LedgeMantle)
            {
                return false;
            }

            if (capabilityContext.IsInFirstAid || !capabilityContext.HasCapability(MechanicalCapabilityFlags.VerticalTraversal))
            {
                return false;
            }

            if (jumpDirectionInput.sqrMagnitude <= 0.04f)
            {
                return false;
            }

            // Compute desired jump direction along ledge tangent (X) and world up (Y)
            Vector3 tangent = GetAnchorTangent(_activeAnchor, actorForward);
            Vector3 desiredWorldDir = (tangent * jumpDirectionInput.x) + (Vector3.up * jumpDirectionInput.y);
            if (desiredWorldDir.sqrMagnitude <= 0.01f)
            {
                return false;
            }

            LocomotionAndTraversalConfig locoCfg = _configProvider.Current.LocomotionAndTraversal;
            if (!_environmentRegistry.TryFindDynamicJumpTarget(
                _activeAnchor.AnchorEntityId,
                _currentPosition,
                desiredWorldDir,
                locoCfg.LedgeDynamicJumpMaxHorizontalDistance,
                locoCfg.LedgeDynamicJumpMaxVerticalDistance,
                out TraversalAnchorDescriptor target))
            {
                return false;
            }

            _dynamicJumpTargetAnchor = target;
            _actionStartPosition = _currentPosition;
            _actionEndPosition = TraversalEnvironmentRegistry.ClosestPointOnSegment(target.SegmentStart, target.SegmentEnd, _currentPosition);
            _actionElapsed = 0f;
            float climbSpeedMult = Mathf.Max(0.25f, capabilityContext.ClimbSpeedMultiplier);
            _actionDuration = Mathf.Max(0.1f, locoCfg.LedgeDynamicJumpDurationSeconds / climbSpeedMult);
            NormalizedTraversalProgress = 0f;
            ActiveTraversalMode = TraversalMode.LedgeDynamicJump;
            ActiveTraversalSubState = CharacterSubState.LedgeDynamicJump;

            // Dynamic jumps always emit localized clatter/thud noise (GDO Section 2.2)
            AcousticPropagationConfig acCfg = _configProvider.Current.AcousticPropagation;
            float jumpNoiseRadius = acCfg.TraversalDynamicJumpNoiseRadius * Mathf.Max(1f, capabilityContext.ClimbNoiseMultiplier);
            EmitNoise(MovementAcousticProfile.TraversalDynamic, jumpNoiseRadius, SurfaceAcousticType.Hard);

            return true;
        }

        public void TickTraversal(Vector2 climbInput, float deltaTime)
        {
            TickTraversal(
                climbInput,
                mantlePressed: false,
                CharacterCapabilityContext.HealthyDefault,
                deltaTime,
                out _,
                out _);
        }

        public void TickTraversal(
            Vector2 climbInput,
            bool mantlePressed,
            in CharacterCapabilityContext capabilityContext,
            float deltaTime,
            out Vector3 updatedPosition,
            out bool completedTraversal)
        {
            updatedPosition = _currentPosition;
            completedTraversal = false;

            if (!IsTraversing || deltaTime <= 0f)
            {
                return;
            }

            // If Lower Limb becomes injured mid-climb or First Aid triggers, abort traversal safely.
            if (capabilityContext.IsInFirstAid || !capabilityContext.HasCapability(MechanicalCapabilityFlags.VerticalTraversal))
            {
                AbortTraversal();
                completedTraversal = true;
                return;
            }

            LocomotionAndTraversalConfig locoCfg = _configProvider.Current.LocomotionAndTraversal;
            AcousticPropagationConfig acCfg = _configProvider.Current.AcousticPropagation;
            float climbSpeedMult = Mathf.Max(0.15f, capabilityContext.ClimbSpeedMultiplier);

            // Timed transitions: Wall Mantle, Ledge Mantle, or Dynamic Ledge-to-Ledge Jump
            if (ActiveTraversalMode == TraversalMode.WallScale
                || ActiveTraversalMode == TraversalMode.LedgeMantle
                || ActiveTraversalMode == TraversalMode.LedgeDynamicJump)
            {
                _actionElapsed += deltaTime;
                NormalizedTraversalProgress = Mathf.Clamp01(_actionElapsed / Mathf.Max(0.05f, _actionDuration));
                float t = NormalizedTraversalProgress * NormalizedTraversalProgress * (3f - 2f * NormalizedTraversalProgress);
                _currentPosition = Vector3.Lerp(_actionStartPosition, _actionEndPosition, t);
                CurrentTraversalSpeed = Vector3.Distance(_actionStartPosition, _actionEndPosition) / Mathf.Max(0.05f, _actionDuration);
                updatedPosition = _currentPosition;

                if (NormalizedTraversalProgress >= 1f)
                {
                    if (ActiveTraversalMode == TraversalMode.LedgeDynamicJump)
                    {
                        // Land on target ledge/pipe anchor
                        _activeAnchor = _dynamicJumpTargetAnchor;
                        _currentPosition = _actionEndPosition;
                        updatedPosition = _currentPosition;
                        NormalizedTraversalProgress = 0f;
                        ActiveTraversalMode = ResolveHoldMode(_activeAnchor.SupportedMode);
                        ActiveTraversalSubState = ResolveHoldSubState(ActiveTraversalMode);
                        EmitGrabClatterNoise(capabilityContext.ClimbNoiseMultiplier, acCfg);
                    }
                    else
                    {
                        // Mantle finished onto elevated surface
                        AbortTraversal();
                        completedTraversal = true;
                    }
                }
                return;
            }

            // Mantle pull-up requested from a hanging ledge or top of a vertical pipe
            if (mantlePressed && (ActiveTraversalMode == TraversalMode.LedgeHang
                || ActiveTraversalMode == TraversalMode.LedgeShimmy
                || ActiveTraversalMode == TraversalMode.PipeClimb))
            {
                ActiveTraversalMode = TraversalMode.LedgeMantle;
                ActiveTraversalSubState = CharacterSubState.LedgeMantle;
                _actionStartPosition = _currentPosition;
                _actionEndPosition = _activeAnchor.MantleDestination;
                _actionElapsed = 0f;
                _actionDuration = Mathf.Max(0.1f, locoCfg.LedgeMantleDurationSeconds / climbSpeedMult);
                NormalizedTraversalProgress = 0f;
                return;
            }

            // Continuous spline/segment traversal (Ledge Shimmy, Vertical Pipe Climb, Horizontal Ceiling Pipe)
            Vector3 segmentVector = _activeAnchor.SegmentEnd - _activeAnchor.SegmentStart;
            float segmentLength = segmentVector.magnitude;

            if (ActiveTraversalMode == TraversalMode.PipeClimb)
            {
                float inputVal = Mathf.Clamp(climbInput.y, -1f, 1f);
                float speed = Mathf.Abs(inputVal) * locoCfg.PipeClimbSpeed * climbSpeedMult;
                MoveAlongSegment(segmentVector, segmentLength, inputVal, speed, deltaTime);
                ActiveTraversalSubState = CharacterSubState.VerticalPipeClimb;
                EvaluateAndEmitDynamicTraversalNoise(speed, capabilityContext.ClimbNoiseMultiplier, SurfaceAcousticType.Metallic, deltaTime, acCfg);
            }
            else if (ActiveTraversalMode == TraversalMode.HorizontalPipeHang)
            {
                // Player can hang motionless directly above patrolling enemies (speed = 0 -> completely silent!)
                // or traverse horizontally along the ceiling pipe.
                float inputVal = Mathf.Clamp(climbInput.x, -1f, 1f);
                float speed = Mathf.Abs(inputVal) * locoCfg.HorizontalPipeTraverseSpeed * climbSpeedMult;
                MoveAlongSegment(segmentVector, segmentLength, inputVal, speed, deltaTime);
                ActiveTraversalSubState = speed > 0.05f
                    ? CharacterSubState.HorizontalPipeTraverse
                    : CharacterSubState.HorizontalPipeHang;
                EvaluateAndEmitDynamicTraversalNoise(speed, capabilityContext.ClimbNoiseMultiplier, SurfaceAcousticType.Metallic, deltaTime, acCfg);
            }
            else // LedgeHang / LedgeShimmy
            {
                float inputVal = Mathf.Clamp(climbInput.x, -1f, 1f);
                float speed = Mathf.Abs(inputVal) * locoCfg.LedgeShimmySpeed * climbSpeedMult;
                MoveAlongSegment(segmentVector, segmentLength, inputVal, speed, deltaTime);

                if (speed > 0.05f)
                {
                    ActiveTraversalMode = TraversalMode.LedgeShimmy;
                    ActiveTraversalSubState = CharacterSubState.LedgeShimmy;
                }
                else
                {
                    ActiveTraversalMode = TraversalMode.LedgeHang;
                    ActiveTraversalSubState = CharacterSubState.LedgeHang;
                }

                EvaluateAndEmitDynamicTraversalNoise(speed, capabilityContext.ClimbNoiseMultiplier, SurfaceAcousticType.Hard, deltaTime, acCfg);
            }

            updatedPosition = _currentPosition;
        }

        public void AbortTraversal()
        {
            ActiveTraversalMode = TraversalMode.None;
            ActiveTraversalSubState = CharacterSubState.None;
            _activeAnchor = default;
            _dynamicJumpTargetAnchor = default;
            NormalizedTraversalProgress = 0f;
            CurrentTraversalSpeed = 0f;
            _actionElapsed = 0f;
            _actionDuration = 0f;
        }

        private void MoveAlongSegment(Vector3 segmentVector, float segmentLength, float signedInput, float speed, float deltaTime)
        {
            CurrentTraversalSpeed = speed;
            if (segmentLength <= 0.001f || Mathf.Abs(signedInput) <= 0.01f || speed <= 0.001f)
            {
                return;
            }

            Vector3 dir = segmentVector / segmentLength;
            float sign = signedInput >= 0f ? 1f : -1f;
            Vector3 candidate = _currentPosition + dir * (sign * speed * deltaTime);
            _currentPosition = TraversalEnvironmentRegistry.ClosestPointOnSegment(
                _activeAnchor.SegmentStart,
                _activeAnchor.SegmentEnd,
                candidate);

            float along = Vector3.Dot(_currentPosition - _activeAnchor.SegmentStart, dir);
            NormalizedTraversalProgress = Mathf.Clamp01(along / segmentLength);
        }

        private void EvaluateAndEmitDynamicTraversalNoise(
            float velocity,
            float upperLimbClimbNoiseMult,
            SurfaceAcousticType surfaceType,
            float deltaTime,
            AcousticPropagationConfig cfg)
        {
            _continuousNoiseCooldown = Mathf.Max(0f, _continuousNoiseCooldown - deltaTime);
            if (velocity <= cfg.TraversalSilentVelocityThreshold)
            {
                // GDO Section 2.2: Slow, deliberate ledge/pipe traversal is silent.
                return;
            }

            if (_continuousNoiseCooldown > 0f)
            {
                return;
            }

            float denom = Mathf.Max(0.05f, cfg.TraversalMaxVelocityForFullNoise - cfg.TraversalSilentVelocityThreshold);
            float velocityRatio = Mathf.Clamp01((velocity - cfg.TraversalSilentVelocityThreshold) / denom);
            float radius = cfg.TraversalActionNoiseRadius * velocityRatio * Mathf.Max(1f, upperLimbClimbNoiseMult);

            if (radius > 0.01f)
            {
                _continuousNoiseCooldown = cfg.TraversalNoiseIntervalSeconds;
                EmitNoise(MovementAcousticProfile.TraversalDynamic, radius, surfaceType);
            }
        }

        private void EmitGrabClatterNoise(float upperLimbClimbNoiseMult, AcousticPropagationConfig cfg)
        {
            float radius = cfg.TraversalDynamicGrabNoiseRadius * Mathf.Max(1f, upperLimbClimbNoiseMult);
            if (radius > 0.01f)
            {
                SurfaceAcousticType surf = (ActiveTraversalMode == TraversalMode.PipeClimb || ActiveTraversalMode == TraversalMode.HorizontalPipeHang)
                    ? SurfaceAcousticType.Metallic
                    : SurfaceAcousticType.Hard;
                EmitNoise(MovementAcousticProfile.TraversalDynamic, radius, surf);
            }
        }

        private void EmitNoise(MovementAcousticProfile profile, float radius, SurfaceAcousticType surface)
        {
            _onEmitNoise?.Invoke(new CharacterNoiseEmission(
                _actorEntityId,
                _currentPosition,
                profile,
                AcousticImpulseCategory.Traversal,
                surface,
                radius,
                1f));
        }

        private static Vector3 GetAnchorTangent(in TraversalAnchorDescriptor anchor, Vector3 fallbackForward)
        {
            Vector3 seg = anchor.SegmentEnd - anchor.SegmentStart;
            Vector3 flatSeg = new Vector3(seg.x, 0f, seg.z);
            if (flatSeg.sqrMagnitude > 0.001f)
            {
                return flatSeg.normalized;
            }

            Vector3 right = Vector3.Cross(Vector3.up, anchor.SurfaceNormal);
            if (right.sqrMagnitude > 0.001f)
            {
                return right.normalized;
            }

            return fallbackForward.sqrMagnitude > 0.001f ? fallbackForward.normalized : Vector3.right;
        }

        private static TraversalMode ResolveHoldMode(TraversalMode targetSupported)
        {
            switch (targetSupported)
            {
                case TraversalMode.PipeClimb: return TraversalMode.PipeClimb;
                case TraversalMode.HorizontalPipeHang: return TraversalMode.HorizontalPipeHang;
                default: return TraversalMode.LedgeHang;
            }
        }

        private static CharacterSubState ResolveHoldSubState(TraversalMode mode)
        {
            switch (mode)
            {
                case TraversalMode.PipeClimb: return CharacterSubState.VerticalPipeClimb;
                case TraversalMode.HorizontalPipeHang: return CharacterSubState.HorizontalPipeHang;
                default: return CharacterSubState.LedgeHang;
            }
        }
    }
}
