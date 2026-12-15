using System;
using Explorator.Config;
using Explorator.Core.Enums;
using Explorator.Core.Identifiers;
using UnityEngine;

namespace Explorator.Modules.LocomotionAndTraversal
{
    /// <summary>
    /// Modular Tactical Parkour, Zero-Snag Pipe Traversal, and High-Wall / Multi-Ledge State Machine (GDO Section 2.1):
    /// - Vertical Pipe Climb: Deterministic clamped spline climbing via W (up) and S (down) with zero snagging.
    /// - Overhead Horizontal Pipe Crawl: Deterministic W (forward) / S (backward) horizontal crawl along pipe axis.
    /// - Low Obstacle Vault: Crisp vault over waist-high obstacles/low cover.
    /// - High-Wall &amp; Ledge Hang: Grab &amp; hang on Hold Space (no auto-top-out), A/D shimmy, Ctrl drop,
    ///   and fresh-Space directional Priority A (Backward Jump) -> Priority B (Horizontal Jump) ->
    ///   Priority C1 (Upward Ledge Jump) vs Priority C2 (HighWallTopOut Mantle).
    /// </summary>
    public sealed class TacticalParkourTraversalController : ITraversalController
    {
        private readonly SimEntityId _actorEntityId;
        private readonly IGameBalanceConfigProvider _configProvider;
        private readonly TraversalEnvironmentRegistry _environmentRegistry;
        private readonly ITraversalProbeBackend _probeBackend;
        private readonly Action<CharacterNoiseEmission> _onEmitNoise;

        private TraversalAnchorDescriptor _activeAnchor;
        private LedgeGraphNode _activeLedgeNode;
        private float _ledgeS;
        private TraversalAnchorDescriptor _dynamicJumpTargetAnchor;
        private Vector3 _dynamicJumpTargetCatchPoint;
        private TraversalAnchorDescriptor _cornerTargetAnchor;
        private LedgeGraphNode _cornerTargetNode;
        private float _cornerTargetEntryS;
        private Vector3 _cornerTargetAnchorPoint;
        private Vector3 _cornerStartAnchorPoint;
        private Vector3 _cornerPivotPosition;
        private Quaternion _cornerStartRotation = Quaternion.identity;
        private Quaternion _cornerEndRotation = Quaternion.identity;
        private float _pendingDropNoiseHeight;
        private Vector3 _currentPosition;
        private Vector3 _currentAnchorPoint;
        private Vector3 _actionStartPosition;
        private Vector3 _mantleMidpointPosition;
        private Vector3 _actionEndPosition;
        private Vector3 _topOutLipPosition;
        private Vector3 _topOutLandingPosition;
        private bool _hasTopOutLanding;
        private bool _isTwoPhaseMantle;
        private bool _isLowObstacleVault;
        private bool _mantleRequiresCrouchLanding;
        private float _horizontalPipeForwardSign = 1f;
        private float _actionElapsed;
        private float _actionDuration;
        private float _continuousNoiseCooldown;
        private float _cornerWrapCooldown;

        public TraversalMode ActiveTraversalMode { get; private set; }
        public CharacterSubState ActiveTraversalSubState { get; private set; }
        public TraversalAnchorDescriptor ActiveAnchor => _activeAnchor;
        public bool IsTraversing => ActiveTraversalMode != TraversalMode.None;
        public bool IsAttachedToPipe => ActiveTraversalMode == TraversalMode.PipeClimb || ActiveTraversalMode == TraversalMode.HorizontalPipeHang;
        public bool IsHangingOnLedge => ActiveTraversalMode == TraversalMode.LedgeHang || ActiveTraversalMode == TraversalMode.LedgeShimmy;
        public bool IsWrappingCorner => ActiveTraversalMode == TraversalMode.LedgeCornerWrap;
        public bool LastCornerWrapBlockedByWall { get; private set; }
        public float CurrentLedgeParametricS => _ledgeS;
        public LedgeGraphNode ActiveLedgeNode => _activeLedgeNode;
        public bool MantleRequiresCrouchLanding => _mantleRequiresCrouchLanding;
        public float NormalizedTraversalProgress { get; private set; }
        public float CurrentTraversalSpeed { get; private set; }
        public Vector3 CurrentAnchorPosition => _currentPosition;
        public Vector3 CurrentLedgeOrPipePoint => _currentAnchorPoint;
        public Quaternion DesiredTraversalRotation { get; private set; } = Quaternion.identity;

        public TacticalParkourTraversalController(
            SimEntityId actorEntityId,
            IGameBalanceConfigProvider configProvider,
            TraversalEnvironmentRegistry environmentRegistry,
            Action<CharacterNoiseEmission> onEmitNoise = null,
            ITraversalProbeBackend probeBackend = null)
        {
            _actorEntityId = actorEntityId;
            _configProvider = configProvider ?? throw new ArgumentNullException(nameof(configProvider));
            _environmentRegistry = environmentRegistry ?? throw new ArgumentNullException(nameof(environmentRegistry));
            _onEmitNoise = onEmitNoise;
            _probeBackend = probeBackend;
        }

        public bool TryBeginTraversal(in TraversalAnchorDescriptor anchor, MechanicalCapabilityFlags allowedCapabilities)
        {
            var ctx = new CharacterCapabilityContext(
                allowedCapabilities, 1f, 1f, 1f, false, false, FirstAidMode.None, 0f);
            return TryBeginTraversalAt(in anchor, anchor.WorldPosition, in ctx);
        }

        public bool TryBeginTraversalAt(
            in TraversalAnchorDescriptor anchor,
            Vector3 actorPosition,
            in CharacterCapabilityContext capabilityContext)
        {
            return TryBeginTraversalAt(in anchor, actorPosition, Vector3.forward, in capabilityContext);
        }

        public bool TryBeginTraversalAt(
            in TraversalAnchorDescriptor anchor,
            Vector3 actorPosition,
            Vector3 actorForward,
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
            _isTwoPhaseMantle = false;
            _isLowObstacleVault = false;
            _mantleRequiresCrouchLanding = false;
            _hasTopOutLanding = true;

            Vector3 closestOnSegment = TraversalEnvironmentRegistry.ClosestPointOnSegment(anchor.SegmentStart, anchor.SegmentEnd, actorPosition);
            _currentAnchorPoint = closestOnSegment;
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
                        ? CharacterSubState.HighWallMantle
                        : CharacterSubState.HighWallTopOut;
                    _isTwoPhaseMantle = true;
                    _mantleMidpointPosition = new Vector3(actorPosition.x, anchor.MantleDestination.y + locoCfg.CapsuleSkinWidth, actorPosition.z);
                    _actionEndPosition = anchor.MantleDestination;
                    _currentPosition = actorPosition;
                    DesiredTraversalRotation = ComputeFacingIntoWallRotation(anchor.SurfaceNormal, actorForward);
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
                    EnsureLedgeGraphUpToDate(locoCfg);
                    BindActiveLedgeNode(in anchor, closestOnSegment, locoCfg);
                    _topOutLipPosition = new Vector3(
                        _currentAnchorPoint.x + _activeLedgeNode.OutwardNormal.x * ComputeLedgeStandoffDistance(locoCfg),
                        _currentAnchorPoint.y + locoCfg.CapsuleSkinWidth,
                        _currentAnchorPoint.z + _activeLedgeNode.OutwardNormal.z * ComputeLedgeStandoffDistance(locoCfg));
                    _topOutLandingPosition = anchor.MantleDestination;
                    DesiredTraversalRotation = ComputeFacingIntoWallRotation(_activeLedgeNode.OutwardNormal, actorForward);
                    _actionDuration = 0f;
                    EmitGrabClatterNoise(capabilityContext.ClimbNoiseMultiplier, acCfg);
                    return true;

                case TraversalMode.PipeClimb:
                    ActiveTraversalMode = TraversalMode.PipeClimb;
                    ActiveTraversalSubState = CharacterSubState.VerticalPipeClimb;
                    // Strict vertical pipe top/bottom clamping: upper hand NEVER rises past pipeTopY!
                    float clampedPipeRootY = ComputeClampedVerticalPipeRootY(in anchor, actorPosition.y, locoCfg);
                    float topHandOffset = GetVerticalPipeTopHandReachOffset(locoCfg);
                    float pipeTopCapY = Mathf.Max(anchor.SegmentStart.y, anchor.SegmentEnd.y);
                    float pipeBottomCapY = Mathf.Min(anchor.SegmentStart.y, anchor.SegmentEnd.y);
                    Vector3 flatPipeN = new Vector3(anchor.SurfaceNormal.x, 0f, anchor.SurfaceNormal.z);
                    if (flatPipeN.sqrMagnitude > 0.001f) flatPipeN.Normalize();
                    else flatPipeN = Vector3.back;
                    float pipeStandoff = locoCfg.CapsuleRadius + locoCfg.CapsuleSkinWidth;
                    _currentPosition = new Vector3(
                        closestOnSegment.x + flatPipeN.x * pipeStandoff,
                        clampedPipeRootY,
                        closestOnSegment.z + flatPipeN.z * pipeStandoff);
                    _currentAnchorPoint = new Vector3(
                        closestOnSegment.x,
                        Mathf.Clamp(clampedPipeRootY + topHandOffset, pipeBottomCapY, pipeTopCapY),
                        closestOnSegment.z);
                    DesiredTraversalRotation = ComputeFacingIntoWallRotation(flatPipeN, actorForward);
                    _actionDuration = 0f;
                    EmitGrabClatterNoise(capabilityContext.ClimbNoiseMultiplier, acCfg);
                    return true;

                case TraversalMode.HorizontalPipeHang:
                    ActiveTraversalMode = TraversalMode.HorizontalPipeHang;
                    ActiveTraversalSubState = CharacterSubState.OverheadPipeHang;
                    Vector3 segDir = (anchor.SegmentEnd - anchor.SegmentStart).normalized;
                    if (segDir.sqrMagnitude < 0.001f) segDir = Vector3.forward;
                    _horizontalPipeForwardSign = Vector3.Dot(segDir, actorForward) >= 0f ? 1f : -1f;
                    // Position horizontally parallel directly beneath overhead pipe for full-body arm+leg wrap crawl
                    _currentPosition = new Vector3(
                        closestOnSegment.x,
                        closestOnSegment.y - locoCfg.OverheadPipeHangVerticalOffset,
                        closestOnSegment.z);
                    DesiredTraversalRotation = Quaternion.LookRotation(segDir * _horizontalPipeForwardSign, Vector3.up);
                    _actionDuration = 0f;
                    EmitGrabClatterNoise(capabilityContext.ClimbNoiseMultiplier, acCfg);
                    return true;

                default:
                    return false;
            }
        }

        /// <summary>
        /// High-Wall &amp; Ledge Grab-and-Hang: Holding Space against a high wall/container/roof lip
        /// latches the character into <c>LedgeHang</c> rather than immediately climbing over the top.
        /// </summary>
        public bool TryBeginLedgeHangFromHighWall(
            in HighWallMantleCandidate candidate,
            Vector3 actorPosition,
            in CharacterCapabilityContext capabilityContext)
        {
            if (capabilityContext.IsInFirstAid || !capabilityContext.HasCapability(MechanicalCapabilityFlags.VerticalTraversal))
            {
                return false;
            }

            LocomotionAndTraversalConfig locoCfg = _configProvider.Current.LocomotionAndTraversal;
            AcousticPropagationConfig acCfg = _configProvider.Current.AcousticPropagation;

            Vector3 wallNormal = candidate.WallNormal.sqrMagnitude > 0.001f ? candidate.WallNormal.normalized : Vector3.back;
            Vector3 lipCenter = new Vector3(candidate.WallHitPoint.x, candidate.LandingPosition.y, candidate.WallHitPoint.z);
            Vector3 tangent = Vector3.Cross(Vector3.up, -wallNormal).normalized;
            if (tangent.sqrMagnitude <= 0.001f) tangent = Vector3.right;

            Vector3 segStart;
            Vector3 segEnd;
            if (candidate.HasWallFaceBounds)
            {
                // Derive ledge endpoints strictly from the solid backing wall's physical collider face bounds
                segStart = candidate.WallFaceLeftEndpoint;
                segEnd = candidate.WallFaceRightEndpoint;
            }
            else
            {
                segStart = lipCenter - tangent * 1.2f;
                segEnd = lipCenter + tangent * 1.2f;
            }

            // Disallow LedgeHang on ultra-narrow wall slivers narrower than capsule diameter
            float faceWidth = Vector3.Distance(segStart, segEnd);
            if (faceWidth < locoCfg.CapsuleRadius * 2.0f)
            {
                return false;
            }

            // Construct ledge anchored strictly to solid wall face bounds so [sMin, sMax] prevents any corner overhang
            _activeAnchor = new TraversalAnchorDescriptor(
                SimEntityId.Invalid,
                TraversalMode.LedgeHang,
                (segStart + segEnd) * 0.5f,
                wallNormal,
                candidate.ClimbHeightMeters,
                requiresCoopBoost: false,
                segmentStart: segStart,
                segmentEnd: segEnd,
                mantleDestination: candidate.LandingPosition);

            BindActiveLedgeNode(in _activeAnchor, lipCenter, locoCfg);
            _topOutLipPosition = candidate.LipClearancePosition;
            _topOutLandingPosition = candidate.LandingPosition;
            _hasTopOutLanding = true;
            _isTwoPhaseMantle = false;
            _isLowObstacleVault = false;
            _mantleRequiresCrouchLanding = candidate.RequiresCrouchAtLanding;
            _actionElapsed = 0f;
            _actionDuration = 0f;
            NormalizedTraversalProgress = 0f;
            CurrentTraversalSpeed = 0f;
            ActiveTraversalMode = TraversalMode.LedgeHang;
            ActiveTraversalSubState = CharacterSubState.LedgeHang;
            DesiredTraversalRotation = ComputeFacingIntoWallRotation(wallNormal, -wallNormal);

            EmitGrabClatterNoise(capabilityContext.ClimbNoiseMultiplier, acCfg);
            return true;
        }

        /// <summary>
        /// Low-Obstacle Vault (waist-high obstacles / low cover): Tapping Space vaults smoothly over the top.
        /// </summary>
        public bool TryBeginLowObstacleVault(
            in HighWallMantleCandidate candidate,
            Vector3 actorPosition,
            in CharacterCapabilityContext capabilityContext)
        {
            if (capabilityContext.IsInFirstAid || !capabilityContext.HasCapability(MechanicalCapabilityFlags.ObstacleJump))
            {
                return false;
            }

            LocomotionAndTraversalConfig locoCfg = _configProvider.Current.LocomotionAndTraversal;
            AcousticPropagationConfig acCfg = _configProvider.Current.AcousticPropagation;

            _activeAnchor = default;
            _actionStartPosition = actorPosition;
            _mantleMidpointPosition = candidate.LipClearancePosition;
            _actionEndPosition = candidate.LandingPosition;
            _currentPosition = actorPosition;
            _currentAnchorPoint = candidate.WallHitPoint;
            _isTwoPhaseMantle = true;
            _isLowObstacleVault = true;
            _mantleRequiresCrouchLanding = candidate.RequiresCrouchAtLanding;
            _actionElapsed = 0f;
            _actionDuration = Mathf.Max(0.15f, locoCfg.LowObstacleVaultDurationSeconds);
            NormalizedTraversalProgress = 0f;
            CurrentTraversalSpeed = 0f;
            ActiveTraversalMode = TraversalMode.WallScale;
            ActiveTraversalSubState = CharacterSubState.LowObstacleVault;
            DesiredTraversalRotation = ComputeFacingIntoWallRotation(candidate.WallNormal, -candidate.WallNormal);

            EmitGrabClatterNoise(capabilityContext.ClimbNoiseMultiplier, acCfg);
            return true;
        }

        public bool TryBeginHighWallMantle(
            in HighWallMantleCandidate candidate,
            Vector3 actorPosition,
            in CharacterCapabilityContext capabilityContext)
        {
            if (capabilityContext.IsInFirstAid || !capabilityContext.HasCapability(MechanicalCapabilityFlags.VerticalTraversal))
            {
                return false;
            }

            LocomotionAndTraversalConfig locoCfg = _configProvider.Current.LocomotionAndTraversal;
            AcousticPropagationConfig acCfg = _configProvider.Current.AcousticPropagation;
            float climbSpeedMult = Mathf.Max(0.15f, capabilityContext.ClimbSpeedMultiplier);

            _activeAnchor = default;
            _actionStartPosition = actorPosition;
            _mantleMidpointPosition = candidate.LipClearancePosition;
            _actionEndPosition = candidate.LandingPosition;
            _currentPosition = actorPosition;
            _currentAnchorPoint = candidate.WallHitPoint;
            _isTwoPhaseMantle = true;
            _isLowObstacleVault = false;
            _mantleRequiresCrouchLanding = candidate.RequiresCrouchAtLanding;
            _actionElapsed = 0f;
            _actionDuration = Mathf.Max(0.15f, locoCfg.WallMantleDurationSeconds / climbSpeedMult);
            NormalizedTraversalProgress = 0f;
            CurrentTraversalSpeed = 0f;
            ActiveTraversalMode = TraversalMode.WallScale;
            ActiveTraversalSubState = CharacterSubState.HighWallMantle;
            DesiredTraversalRotation = ComputeFacingIntoWallRotation(candidate.WallNormal, -candidate.WallNormal);

            EmitGrabClatterNoise(capabilityContext.ClimbNoiseMultiplier, acCfg);
            return true;
        }

        /// <summary>
        /// Top-Down Edge Mount (Approach walkable roof/shelf edge + Hold Control):
        /// Smoothly rotates character to face the wall, lowers them over the drop-off lip,
        /// and transitions cleanly into <c>LedgeHang</c> at the exact clamped parametric position <c>s</c>.
        /// </summary>
        public bool TryBeginTopEdgeMount(
            in TraversalAnchorDescriptor targetLedge,
            Vector3 actorFeetPosition,
            Vector3 lipEntryPoint,
            Quaternion actorCurrentRotation,
            in CharacterCapabilityContext capabilityContext)
        {
            // GDO Section 3: Lower Limb injury blocks top-edge ledge mounting
            if (capabilityContext.IsInFirstAid || !capabilityContext.HasCapability(MechanicalCapabilityFlags.VerticalTraversal))
            {
                return false;
            }

            LocomotionAndTraversalConfig locoCfg = _configProvider.Current.LocomotionAndTraversal;
            AcousticPropagationConfig acCfg = _configProvider.Current.AcousticPropagation;
            EnsureLedgeGraphUpToDate(locoCfg);

            LedgeGraphNode targetNode = targetLedge.AnchorEntityId.IsValid
                && _environmentRegistry.LedgeGraph.TryGetNode(targetLedge.AnchorEntityId, out LedgeGraphNode graphNode)
                ? graphNode
                : LedgeGraphNode.FromDescriptor(in targetLedge);

            float handSpan = GetHandSpanHalfWidth(locoCfg);
            float standoff = ComputeLedgeStandoffDistance(locoCfg);
            float entryS = targetNode.ProjectPointToClampedS(lipEntryPoint, handSpan);
            Vector3 targetLip = targetNode.EvaluateLipPoint(entryS);
            Vector3 targetFeet = targetNode.EvaluateHangFeetPosition(entryS, standoff, locoCfg.LedgeHangVerticalOffset);

            // Pivot just past the outer edge at top surface height so character never clips through the platform lip
            Vector3 edgePivot = new Vector3(
                targetLip.x + targetNode.OutwardNormal.x * (standoff + 0.08f),
                Mathf.Max(actorFeetPosition.y, targetLip.y),
                targetLip.z + targetNode.OutwardNormal.z * (standoff + 0.08f));

            float climbSpeedMult = Mathf.Max(0.25f, capabilityContext.ClimbSpeedMultiplier);
            float baseDur = locoCfg.LedgeTopEdgeMountDurationSec > 0.08f ? locoCfg.LedgeTopEdgeMountDurationSec : 0.42f;

            _activeAnchor = targetLedge;
            _cornerTargetAnchor = targetLedge;
            _cornerTargetNode = targetNode;
            _cornerTargetEntryS = entryS;
            _cornerStartAnchorPoint = targetLip;
            _cornerTargetAnchorPoint = targetLip;
            _cornerPivotPosition = edgePivot;
            _actionStartPosition = actorFeetPosition;
            _actionEndPosition = targetFeet;
            _currentPosition = actorFeetPosition;
            _currentAnchorPoint = targetLip;
            _cornerStartRotation = actorCurrentRotation;
            _cornerEndRotation = ComputeFacingIntoWallRotation(targetNode.OutwardNormal, Vector3.forward);
            _topOutLandingPosition = targetLedge.MantleDestination;
            _hasTopOutLanding = true;
            _isTwoPhaseMantle = false;
            _isLowObstacleVault = false;
            _actionElapsed = 0f;
            _actionDuration = Mathf.Max(0.15f, baseDur / climbSpeedMult);
            NormalizedTraversalProgress = 0f;
            CurrentTraversalSpeed = 0f;
            ActiveTraversalMode = TraversalMode.LedgeTopEdgeMount;
            ActiveTraversalSubState = CharacterSubState.LedgeTopEdgeMount;

            // Emit subtle mount noise scaled by Upper Limb injury status (GDO Sections 2.2 & 3)
            float mountNoise = acCfg.TraversalDynamicGrabNoiseRadius * 0.75f * Mathf.Max(1f, capabilityContext.ClimbNoiseMultiplier);
            EmitNoise(MovementAcousticProfile.TraversalDynamic, mountNoise, SurfaceAcousticType.Hard);
            return true;
        }

        /// <summary>
        /// Single-Tier Ledge Drop-and-Catch (<c>Tap Control</c> while in <c>LedgeHang</c>):
        /// Queries downward within <c>maxLedgeDropCatchDistance</c> for an aligned lower catchable ledge.
        /// Returns <c>true</c> and enters <c>LedgeDropToLower</c> if a valid lower ledge exists below;
        /// returns <c>false</c> when no lower ledge is within reach (or Lower Limb injured) so caller drops to airborne.
        /// </summary>
        public bool TryBeginDropToLowerLedge(in CharacterCapabilityContext capabilityContext)
        {
            // GDO Section 3: Lower Limb injury completely blocks catching ledges during drop-downs
            if (!IsHangingOnLedge
                || capabilityContext.IsInFirstAid
                || !capabilityContext.HasCapability(MechanicalCapabilityFlags.VerticalTraversal))
            {
                return false;
            }

            LocomotionAndTraversalConfig locoCfg = _configProvider.Current.LocomotionAndTraversal;
            EnsureLedgeGraphUpToDate(locoCfg);

            float maxDrop = locoCfg.MaxLedgeDropCatchDistance > 0.5f ? locoCfg.MaxLedgeDropCatchDistance : 2.4f;
            float latTol = locoCfg.LedgeJumpCatchRadius > 0.25f ? locoCfg.LedgeJumpCatchRadius : 1.15f;
            Vector3 wallNormal = _activeLedgeNode.Length > 0.001f
                ? _activeLedgeNode.OutwardNormal
                : (_activeAnchor.SurfaceNormal.sqrMagnitude > 0.001f ? _activeAnchor.SurfaceNormal.normalized : Vector3.back);

            if (!_environmentRegistry.TryFindLowerLedgeTarget(
                _activeAnchor.AnchorEntityId,
                _currentAnchorPoint,
                wallNormal,
                minDropOffset: 0.45f,
                maxDropDistance: maxDrop,
                lateralTolerance: latTol,
                out TraversalAnchorDescriptor lowerLedge,
                out Vector3 lowerCatchPt))
            {
                return false;
            }

            LedgeGraphNode targetNode = lowerLedge.AnchorEntityId.IsValid
                && _environmentRegistry.LedgeGraph.TryGetNode(lowerLedge.AnchorEntityId, out LedgeGraphNode graphNode)
                ? graphNode
                : LedgeGraphNode.FromDescriptor(in lowerLedge);

            float handSpan = GetHandSpanHalfWidth(locoCfg);
            float standoff = ComputeLedgeStandoffDistance(locoCfg);
            float targetS = targetNode.ProjectPointToClampedS(lowerCatchPt, handSpan);
            Vector3 targetLip = targetNode.EvaluateLipPoint(targetS);
            Vector3 targetFeet = targetNode.EvaluateHangFeetPosition(targetS, standoff, locoCfg.LedgeHangVerticalOffset);

            // Verify vertical drop trajectory is not blocked by a solid floor/protrusion
            if (!IsExternalTraversalStepClear(_currentPosition, targetFeet, locoCfg))
            {
                return false;
            }

            float dropHeight = Mathf.Max(0.45f, _currentAnchorPoint.y - targetLip.y);
            float baseDur = locoCfg.LedgeDropToLowerDurationSec > 0.08f ? locoCfg.LedgeDropToLowerDurationSec : 0.28f;

            _cornerTargetAnchor = lowerLedge;
            _cornerTargetNode = targetNode;
            _cornerTargetEntryS = targetS;
            _cornerStartAnchorPoint = _currentAnchorPoint;
            _cornerTargetAnchorPoint = targetLip;
            _actionStartPosition = _currentPosition;
            _actionEndPosition = targetFeet;
            _cornerStartRotation = DesiredTraversalRotation;
            _cornerEndRotation = ComputeFacingIntoWallRotation(targetNode.OutwardNormal, Vector3.forward);
            _pendingDropNoiseHeight = dropHeight;
            _actionElapsed = 0f;
            _actionDuration = Mathf.Max(0.14f, baseDur * Mathf.Clamp(dropHeight / 1.5f, 0.75f, 1.45f));
            NormalizedTraversalProgress = 0f;
            CurrentTraversalSpeed = dropHeight / _actionDuration;
            ActiveTraversalMode = TraversalMode.LedgeDropToLower;
            ActiveTraversalSubState = CharacterSubState.LedgeDropToLower;
            return true;
        }

        /// <summary>
        /// Vertical Pipe Fresh <c>Space</c> Action (3-Priority Order):
        /// Priority 1 — Adjacent Wall/Roof Top-Out (<c>PipeToWallTopOut</c>): elevates smoothly onto walkable top surface.
        /// Priority 2 — Adjacent Ledge Catch (<c>PipeToLedgeHang</c>): leaps sideways/forward onto nearby ledge within <c>pipeToLedgeJumpRange</c>.
        /// Priority 3 — Returns <c>false</c> so caller falls back to a clean downward pipe dismount.
        /// </summary>
        public bool TryExecuteVerticalPipeSpaceAction(
            Vector2 moveAxis,
            in CharacterCapabilityContext capabilityContext)
        {
            if (ActiveTraversalMode != TraversalMode.PipeClimb
                || capabilityContext.IsInFirstAid
                || !capabilityContext.HasCapability(MechanicalCapabilityFlags.VerticalTraversal))
            {
                return false;
            }

            LocomotionAndTraversalConfig locoCfg = _configProvider.Current.LocomotionAndTraversal;
            AcousticPropagationConfig acCfg = _configProvider.Current.AcousticPropagation;
            Vector3 pipeNormal = _activeAnchor.SurfaceNormal.sqrMagnitude > 0.001f ? _activeAnchor.SurfaceNormal.normalized : Vector3.back;
            Vector3 intoWall = -new Vector3(pipeNormal.x, 0f, pipeNormal.z);
            if (intoWall.sqrMagnitude <= 0.001f) intoWall = Vector3.forward;
            else intoWall.Normalize();
            Vector3 pipeRight = ComputeLedgeRightDirection(pipeNormal);

            // Determine primary directional probe vector
            bool holdingSide = Mathf.Abs(moveAxis.x) > 0.35f;
            bool holdingBack = moveAxis.y < -0.35f;
            Vector3 primaryDir = holdingSide
                ? pipeRight * (moveAxis.x >= 0f ? 1f : -1f)
                : (holdingBack ? -intoWall : intoWall);

            // PRIORITY 1: Adjacent Wall/Roof Top-Out (PipeToWallTopOut)
            bool foundTopOut = TryFindPipeToWallTopOutTarget(primaryDir, locoCfg, out Vector3 topOutLipPos, out Vector3 topOutLandingPos);
            if (!foundTopOut && holdingSide && moveAxis.y > 0.25f)
            {
                foundTopOut = TryFindPipeToWallTopOutTarget(intoWall, locoCfg, out topOutLipPos, out topOutLandingPos);
            }

            if (foundTopOut)
            {
                float climbSpeedMult = Mathf.Max(0.15f, capabilityContext.ClimbSpeedMultiplier);
                _isTwoPhaseMantle = true;
                _isLowObstacleVault = false;
                _mantleRequiresCrouchLanding = false;
                _actionStartPosition = _currentPosition;
                _mantleMidpointPosition = topOutLipPos;
                _actionEndPosition = topOutLandingPos;
                _actionElapsed = 0f;
                _actionDuration = Mathf.Max(0.18f, locoCfg.WallMantleDurationSeconds / climbSpeedMult);
                NormalizedTraversalProgress = 0f;
                ActiveTraversalMode = TraversalMode.PipeToWallTopOut;
                ActiveTraversalSubState = CharacterSubState.PipeToWallTopOut;
                Vector3 toLanding = new Vector3(topOutLandingPos.x - _currentPosition.x, 0f, topOutLandingPos.z - _currentPosition.z);
                if (toLanding.sqrMagnitude > 0.001f)
                {
                    DesiredTraversalRotation = Quaternion.LookRotation(toLanding.normalized, Vector3.up);
                }

                EmitGrabClatterNoise(capabilityContext.ClimbNoiseMultiplier, acCfg);
                return true;
            }

            // PRIORITY 2: Adjacent Ledge Catch (PipeToLedgeHang) in held A/D or W direction
            if (holdingSide || moveAxis.y > 0.35f)
            {
                Vector3 leapDir = holdingSide ? primaryDir : intoWall;
                float maxRange = locoCfg.PipeToLedgeJumpRange > 0.4f ? locoCfg.PipeToLedgeJumpRange : 2.6f;
                float vertTol = locoCfg.HorizontalLedgeVerticalTolerance > 0.1f ? locoCfg.HorizontalLedgeVerticalTolerance : 1.15f;

                // Measure pipe-to-ledge reach from chest/shoulder height (~1.05m above feet, clamped to pipe bounds)
                // so ledges alongside the character's torso/head/hands are reliably catchable even near the pipe top!
                float chestY = Mathf.Clamp(
                    _currentPosition.y + 1.05f,
                    Mathf.Min(_activeAnchor.SegmentStart.y, _activeAnchor.SegmentEnd.y),
                    Mathf.Max(_activeAnchor.SegmentStart.y, _activeAnchor.SegmentEnd.y));
                Vector3 pipeChestOrigin = new Vector3(_currentAnchorPoint.x, chestY, _currentAnchorPoint.z);
                if (_environmentRegistry.TryFindHorizontalLedgeTarget(
                    _activeAnchor.AnchorEntityId,
                    pipeChestOrigin,
                    leapDir,
                    minHorizontalGap: 0.25f,
                    maxHorizontalRange: maxRange,
                    verticalTolerance: vertTol + 0.55f,
                    out TraversalAnchorDescriptor ledgeTarget,
                    out Vector3 catchPt)
                    && (ledgeTarget.SupportedMode == TraversalMode.LedgeHang || ledgeTarget.SupportedMode == TraversalMode.LedgeShimmy))
                {
                    Vector3 targetFeet = ComputeLedgeHangFeetPosition(catchPt, ledgeTarget.SurfaceNormal, locoCfg);
                    if (IsHorizontalJumpArcClear(_currentPosition, targetFeet, pipeNormal, locoCfg))
                    {
                        BeginHorizontalLedgeJumpToAnchor(in ledgeTarget, catchPt, in capabilityContext, locoCfg);
                        return true;
                    }
                }
            }

            // PRIORITY 3: Neither wall top-out nor catchable ledge in range -> return false for clean pipe dismount
            return false;
        }

        /// <summary>
        /// Evaluates directional input and executes directional ledge probes STRICTLY on a fresh <c>Space</c>
        /// press while in <c>LedgeHang</c> in exact Priority Order:
        /// Priority 1: Left/Right Horizontal Ledge-to-Ledge Jump (A/D + Space) — NEVER falls through to top-out!
        /// Priority 2: Backward Ledge Jump (S + Space) — NEVER falls through to top-out!
        /// Priority 3A: Upward Ledge-to-Ledge Jump (Neutral/W + Space when upper ledge exists) ->
        /// Priority 3B: HighWallTopOut Mantle (ONLY when Neutral/W and NO higher ledge exists above).
        /// </summary>
        public bool TryExecuteLedgeHangSpaceAction(
            Vector2 moveAxis,
            in CharacterCapabilityContext capabilityContext)
        {
            if (!IsHangingOnLedge || capabilityContext.IsInFirstAid || !capabilityContext.HasCapability(MechanicalCapabilityFlags.VerticalTraversal))
            {
                return false;
            }

            LocomotionAndTraversalConfig locoCfg = _configProvider.Current.LocomotionAndTraversal;
            Vector3 wallNormal = _activeAnchor.SurfaceNormal.sqrMagnitude > 0.001f ? _activeAnchor.SurfaceNormal.normalized : Vector3.back;
            Vector3 ledgeRight = ComputeLedgeRightDirection(wallNormal);

            // PRIORITY 1: Left/Right Horizontal Ledge-to-Ledge Jump (A or D held + Space)
            // Prioritized BEFORE neutral top-out so A+Space / D+Space NEVER mistakenly climbs over the top of the current wall.
            if (Mathf.Abs(moveAxis.x) > 0.35f)
            {
                Vector3 horizDir = ledgeRight * (moveAxis.x >= 0f ? 1f : -1f);
                float minGap = locoCfg.HorizontalLedgeJumpMinGap > 0.01f ? locoCfg.HorizontalLedgeJumpMinGap : 0.35f;
                float maxRange = locoCfg.HorizontalLedgeJumpMaxRange > minGap ? locoCfg.HorizontalLedgeJumpMaxRange : locoCfg.HorizontalLedgeJumpRange;
                float vertTol = locoCfg.HorizontalLedgeVerticalTolerance > 0.05f ? locoCfg.HorizontalLedgeVerticalTolerance : locoCfg.LedgeJumpCatchRadius;

                if (_environmentRegistry.TryFindHorizontalLedgeTarget(
                    _activeAnchor.AnchorEntityId,
                    _currentAnchorPoint,
                    horizDir,
                    minGap,
                    maxRange,
                    vertTol,
                    out TraversalAnchorDescriptor sideTarget,
                    out Vector3 sideCatchPt))
                {
                    TraversalMode targetHoldMode = ResolveHoldMode(sideTarget.SupportedMode);
                    Vector3 targetFeet = ComputeMountPositionForMode(targetHoldMode, sideCatchPt, sideTarget.SurfaceNormal, locoCfg);
                    if (IsHorizontalJumpArcClear(_currentPosition, targetFeet, wallNormal, locoCfg))
                    {
                        BeginHorizontalLedgeJumpToAnchor(in sideTarget, sideCatchPt, in capabilityContext, locoCfg);
                        return true;
                    }
                }

                // If also holding W (diagonal up-left / up-right), allow jumping up to a higher ledge/overhead pipe,
                // while still NEVER falling through to neutral HighWallTopOut!
                if (moveAxis.y > 0.35f
                    && _environmentRegistry.TryFindUpwardLedgeTarget(
                        _activeAnchor.AnchorEntityId,
                        _currentAnchorPoint,
                        locoCfg.VerticalLedgeJumpRange,
                        locoCfg.LedgeJumpCatchRadius,
                        out TraversalAnchorDescriptor diagUpperTarget))
                {
                    BeginDynamicLeapToAnchor(in diagUpperTarget, in capabilityContext, locoCfg);
                    return true;
                }

                // Do NOT fall through to neutral HighWallTopOut when explicitly holding A or D!
                return false;
            }

            // PRIORITY 2: Backward Ledge Jump (S / away-from-wall input + catchable ledge/pipe behind character)
            if (moveAxis.y < -0.35f)
            {
                if (_environmentRegistry.TryFindBackwardLedgeOrPipeTarget(
                    _activeAnchor.AnchorEntityId,
                    _currentAnchorPoint,
                    wallNormal,
                    locoCfg.BackwardLedgeJumpRange,
                    locoCfg.LedgeJumpCatchRadius,
                    out TraversalAnchorDescriptor backTarget))
                {
                    BeginDynamicLeapToAnchor(in backTarget, in capabilityContext, locoCfg);
                    return true;
                }

                // Do NOT mistakenly top-out when pressing S + Space!
                return false;
            }

            // PRIORITY 3A: Upward Ledge-to-Ledge Jump (Neutral or W + higher catchable ledge exists above)
            if (_environmentRegistry.TryFindUpwardLedgeTarget(
                _activeAnchor.AnchorEntityId,
                _currentAnchorPoint,
                locoCfg.VerticalLedgeJumpRange,
                locoCfg.LedgeJumpCatchRadius,
                out TraversalAnchorDescriptor upperTarget))
            {
                BeginDynamicLeapToAnchor(in upperTarget, in capabilityContext, locoCfg);
                return true;
            }

            // PRIORITY 3B: HighWallTopOut Mantle (ONLY when Neutral/W and NO higher ledge exists above)
            if (_hasTopOutLanding)
            {
                float climbSpeedMult = Mathf.Max(0.15f, capabilityContext.ClimbSpeedMultiplier);
                Vector3 validatedLanding = ComputeValidatedTopOutLandingPosition(_currentAnchorPoint, wallNormal, _topOutLandingPosition.y, locoCfg);
                _isTwoPhaseMantle = true;
                _isLowObstacleVault = false;
                _actionStartPosition = _currentPosition;
                _mantleMidpointPosition = new Vector3(
                    _currentPosition.x,
                    validatedLanding.y + locoCfg.CapsuleSkinWidth,
                    _currentPosition.z);
                _actionEndPosition = validatedLanding;
                _actionElapsed = 0f;
                _actionDuration = Mathf.Max(0.15f, locoCfg.LedgeMantleDurationSeconds / climbSpeedMult);
                NormalizedTraversalProgress = 0f;
                ActiveTraversalMode = TraversalMode.LedgeMantle;
                ActiveTraversalSubState = CharacterSubState.HighWallTopOut;
                return true;
            }

            return false;
        }

        public bool TryDynamicLedgeJump(
            Vector2 jumpDirectionInput,
            Vector3 actorForward,
            in CharacterCapabilityContext capabilityContext)
        {
            if (!IsTraversing
                || ActiveTraversalMode == TraversalMode.LedgeDynamicJump
                || ActiveTraversalMode == TraversalMode.LedgeHorizontalJump
                || ActiveTraversalMode == TraversalMode.LedgeCornerWrap
                || ActiveTraversalMode == TraversalMode.LedgeTopEdgeMount
                || ActiveTraversalMode == TraversalMode.LedgeDropToLower
                || ActiveTraversalMode == TraversalMode.PipeToWallTopOut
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

            Vector3 tangent = GetAnchorTangent(_activeAnchor, actorForward);
            Vector3 desiredWorldDir = (tangent * jumpDirectionInput.x) + (Vector3.up * jumpDirectionInput.y);
            if (desiredWorldDir.sqrMagnitude <= 0.01f)
            {
                return false;
            }

            LocomotionAndTraversalConfig locoCfg = _configProvider.Current.LocomotionAndTraversal;
            if (!_environmentRegistry.TryFindDynamicJumpTarget(
                _activeAnchor.AnchorEntityId,
                _currentAnchorPoint,
                desiredWorldDir,
                locoCfg.LedgeDynamicJumpMaxHorizontalDistance,
                locoCfg.LedgeDynamicJumpMaxVerticalDistance,
                out TraversalAnchorDescriptor target))
            {
                return false;
            }

            BeginDynamicLeapToAnchor(in target, in capabilityContext, locoCfg);
            return true;
        }

        public Vector3 ComputePipeOrLedgeDismountPosition(Vector3 currentActorPosition)
        {
            LocomotionAndTraversalConfig locoCfg = _configProvider.Current.LocomotionAndTraversal;
            Vector3 separated;

            if (ActiveTraversalMode == TraversalMode.PipeClimb || IsHangingOnLedge)
            {
                Vector3 normal = _activeAnchor.SurfaceNormal.sqrMagnitude > 0.001f ? _activeAnchor.SurfaceNormal : Vector3.back;
                separated = currentActorPosition + normal * locoCfg.PipeDismountSeparation;
            }
            else if (ActiveTraversalMode == TraversalMode.HorizontalPipeHang)
            {
                separated = currentActorPosition + Vector3.down * locoCfg.PipeDismountDownwardOffset;
            }
            else
            {
                separated = currentActorPosition;
            }

            if (_probeBackend != null)
            {
                separated = _probeBackend.ResolveCapsuleDepenetration(
                    separated,
                    locoCfg.CapsuleRadius,
                    locoCfg.CapsuleHeight,
                    locoCfg.CapsuleSkinWidth);
            }

            return separated;
        }

        public void TickTraversal(Vector2 climbInput, float deltaTime)
        {
            TickTraversal(climbInput, false, CharacterCapabilityContext.HealthyDefault, deltaTime, out _, out _);
        }

        public void TickTraversal(
            Vector2 climbInput,
            bool mantlePressed,
            in CharacterCapabilityContext capabilityContext,
            float deltaTime,
            out Vector3 updatedPosition,
            out bool completedTraversal)
        {
            TickTraversal(climbInput, mantlePressed, false, false, in capabilityContext, deltaTime, out updatedPosition, out completedTraversal);
        }

        public void TickTraversal(
            Vector2 climbInput,
            bool mantlePressed,
            bool sprintHeld,
            bool slowHeld,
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

            if (capabilityContext.IsInFirstAid
                || (!_isLowObstacleVault && !capabilityContext.HasCapability(MechanicalCapabilityFlags.VerticalTraversal)))
            {
                AbortTraversal();
                completedTraversal = true;
                return;
            }

            LocomotionAndTraversalConfig locoCfg = _configProvider.Current.LocomotionAndTraversal;
            AcousticPropagationConfig acCfg = _configProvider.Current.AcousticPropagation;
            float climbSpeedMult = Mathf.Max(0.15f, capabilityContext.ClimbSpeedMultiplier);

            // Timed transitions: LowObstacleVault, Two-Phase HighWallTopOut/Mantle/PipeToWallTopOut,
            // Seamless LedgeCornerWrap, LedgeTopEdgeMount, LedgeDropToLower, LedgeHorizontalJump, or Dynamic Ledge Jump
            if (ActiveTraversalMode == TraversalMode.WallScale
                || ActiveTraversalMode == TraversalMode.LedgeMantle
                || ActiveTraversalMode == TraversalMode.PipeToWallTopOut
                || ActiveTraversalMode == TraversalMode.LedgeDynamicJump
                || ActiveTraversalMode == TraversalMode.LedgeHorizontalJump
                || ActiveTraversalMode == TraversalMode.LedgeCornerWrap
                || ActiveTraversalMode == TraversalMode.LedgeTopEdgeMount
                || ActiveTraversalMode == TraversalMode.LedgeDropToLower)
            {
                _actionElapsed += deltaTime;
                NormalizedTraversalProgress = Mathf.Clamp01(_actionElapsed / Mathf.Max(0.05f, _actionDuration));

                if (ActiveTraversalMode == TraversalMode.LedgeCornerWrap || ActiveTraversalMode == TraversalMode.LedgeTopEdgeMount)
                {
                    // Smooth quadratic Bezier arc around corner or over top drop-off edge with synchronized yaw turn
                    float s = NormalizedTraversalProgress * NormalizedTraversalProgress * (3f - 2f * NormalizedTraversalProgress);
                    Vector3 p01 = Vector3.Lerp(_actionStartPosition, _cornerPivotPosition, s);
                    Vector3 p12 = Vector3.Lerp(_cornerPivotPosition, _actionEndPosition, s);
                    _currentPosition = Vector3.Lerp(p01, p12, s);
                    _currentAnchorPoint = Vector3.Lerp(_cornerStartAnchorPoint, _cornerTargetAnchorPoint, s);
                    DesiredTraversalRotation = Quaternion.Slerp(_cornerStartRotation, _cornerEndRotation, s);
                }
                else if (ActiveTraversalMode == TraversalMode.LedgeDropToLower)
                {
                    // Fast controlled gravity-accelerated vertical drop into lower ledge catch
                    float t = NormalizedTraversalProgress * NormalizedTraversalProgress;
                    _currentPosition = Vector3.Lerp(_actionStartPosition, _actionEndPosition, t);
                    _currentAnchorPoint = Vector3.Lerp(_cornerStartAnchorPoint, _cornerTargetAnchorPoint, t);
                    DesiredTraversalRotation = Quaternion.Slerp(_cornerStartRotation, _cornerEndRotation, NormalizedTraversalProgress);
                }
                else if (_isTwoPhaseMantle
                    && ActiveTraversalMode != TraversalMode.LedgeDynamicJump
                    && ActiveTraversalMode != TraversalMode.LedgeHorizontalJump)
                {
                    float split = Mathf.Clamp(locoCfg.HighWallVerticalPhaseRatio, 0.25f, 0.85f);
                    if (NormalizedTraversalProgress <= split)
                    {
                        float pA = NormalizedTraversalProgress / split;
                        float sA = pA * pA * (3f - 2f * pA);
                        _currentPosition = Vector3.Lerp(_actionStartPosition, _mantleMidpointPosition, sA);
                    }
                    else
                    {
                        float pB = (NormalizedTraversalProgress - split) / (1f - split);
                        float sB = pB * pB * (3f - 2f * pB);
                        _currentPosition = Vector3.Lerp(_mantleMidpointPosition, _actionEndPosition, sB);
                    }
                }
                else
                {
                    float t = NormalizedTraversalProgress * NormalizedTraversalProgress * (3f - 2f * NormalizedTraversalProgress);
                    Vector3 basePos = Vector3.Lerp(_actionStartPosition, _actionEndPosition, t);
                    if (ActiveTraversalMode == TraversalMode.LedgeHorizontalJump)
                    {
                        // Subtle athletic upward arc across horizontal ledge gap
                        basePos.y += Mathf.Sin(t * Mathf.PI) * 0.22f;
                        DesiredTraversalRotation = Quaternion.Slerp(_cornerStartRotation, _cornerEndRotation, t);
                    }
                    _currentPosition = basePos;
                }

                CurrentTraversalSpeed = Vector3.Distance(_actionStartPosition, _actionEndPosition) / Mathf.Max(0.05f, _actionDuration);
                updatedPosition = _currentPosition;

                if (NormalizedTraversalProgress >= 1f)
                {
                    if (ActiveTraversalMode == TraversalMode.LedgeCornerWrap
                        || ActiveTraversalMode == TraversalMode.LedgeTopEdgeMount
                        || ActiveTraversalMode == TraversalMode.LedgeDropToLower)
                    {
                        bool wasDropCatch = ActiveTraversalMode == TraversalMode.LedgeDropToLower;
                        // Seamless transfer directly onto target ledge node at exact clamped parametric boundary s
                        _activeAnchor = _cornerTargetAnchor;
                        _activeLedgeNode = _cornerTargetNode;
                        float handSpan = GetHandSpanHalfWidth(locoCfg);
                        _ledgeS = Mathf.Clamp(_cornerTargetEntryS, _activeLedgeNode.ComputeSMin(handSpan), _activeLedgeNode.ComputeSMax(handSpan));
                        _currentAnchorPoint = _activeLedgeNode.EvaluateLipPoint(_ledgeS);
                        _currentPosition = _activeLedgeNode.EvaluateHangFeetPosition(_ledgeS, ComputeLedgeStandoffDistance(locoCfg), locoCfg.LedgeHangVerticalOffset);
                        _topOutLandingPosition = _cornerTargetAnchor.MantleDestination;
                        _hasTopOutLanding = true;
                        DesiredTraversalRotation = _cornerEndRotation;
                        NormalizedTraversalProgress = _activeLedgeNode.Length > 0.001f ? Mathf.Clamp01(_ledgeS / _activeLedgeNode.Length) : 0f;
                        CurrentTraversalSpeed = 0f;
                        _cornerWrapCooldown = 0.06f;
                        ActiveTraversalMode = TraversalMode.LedgeHang;
                        ActiveTraversalSubState = CharacterSubState.LedgeHang;
                        updatedPosition = _currentPosition;

                        if (wasDropCatch)
                        {
                            // Emit dynamic traversal catch noise scaled by drop height, config multiplier, and Upper Limb injury (GDO Sec 2.2 & 3)
                            float dropScale = Mathf.Clamp(_pendingDropNoiseHeight / 1.5f, 0.5f, 1.8f);
                            float catchMult = locoCfg.LedgeDropCatchNoiseMultiplier > 0.01f ? locoCfg.LedgeDropCatchNoiseMultiplier : 0.85f;
                            float catchNoiseRadius = acCfg.TraversalDynamicGrabNoiseRadius * dropScale * catchMult * Mathf.Max(1f, capabilityContext.ClimbNoiseMultiplier);
                            EmitNoise(MovementAcousticProfile.TraversalDynamic, catchNoiseRadius, SurfaceAcousticType.Hard);
                        }
                    }
                    else if (ActiveTraversalMode == TraversalMode.LedgeDynamicJump || ActiveTraversalMode == TraversalMode.LedgeHorizontalJump)
                    {
                        // Catch and hang cleanly on the target ledge or pipe (with hard 1D parametric clamping for ledges!)
                        TraversalAnchorDescriptor landedTarget = _dynamicJumpTargetAnchor;
                        _activeAnchor = landedTarget;
                        Vector3 rawCatchPt = _dynamicJumpTargetCatchPoint.sqrMagnitude > 0.0001f
                            ? TraversalEnvironmentRegistry.ClosestPointOnSegment(landedTarget.SegmentStart, landedTarget.SegmentEnd, _dynamicJumpTargetCatchPoint)
                            : TraversalEnvironmentRegistry.ClosestPointOnSegment(landedTarget.SegmentStart, landedTarget.SegmentEnd, _actionEndPosition);
                        _topOutLandingPosition = landedTarget.MantleDestination;
                        _hasTopOutLanding = true;
                        NormalizedTraversalProgress = 0f;
                        ActiveTraversalMode = ResolveHoldMode(landedTarget.SupportedMode);
                        ActiveTraversalSubState = ResolveHoldSubState(ActiveTraversalMode);
                        if (ActiveTraversalMode == TraversalMode.LedgeHang)
                        {
                            EnsureLedgeGraphUpToDate(locoCfg);
                            BindActiveLedgeNode(in landedTarget, rawCatchPt, locoCfg);
                            DesiredTraversalRotation = ComputeFacingIntoWallRotation(_activeLedgeNode.OutwardNormal, Vector3.forward);
                        }
                        else
                        {
                            _currentAnchorPoint = rawCatchPt;
                            _currentPosition = ComputeMountPositionForMode(ActiveTraversalMode, _currentAnchorPoint, landedTarget.SurfaceNormal, locoCfg);
                            DesiredTraversalRotation = ActiveTraversalMode == TraversalMode.HorizontalPipeHang
                                ? Quaternion.LookRotation((landedTarget.SegmentEnd - landedTarget.SegmentStart).normalized, Vector3.up)
                                : ComputeFacingIntoWallRotation(landedTarget.SurfaceNormal, Vector3.forward);
                        }
                        updatedPosition = _currentPosition;
                        EmitGrabClatterNoise(capabilityContext.ClimbNoiseMultiplier, acCfg);
                    }
                    else
                    {
                        Vector3 landedPos = _actionEndPosition;
                        if (_probeBackend != null)
                        {
                            // Snap cleanly onto the validated walkable top deck and resolve any residual contact
                            if (_probeBackend.CheckGround(landedPos + Vector3.up * 0.45f, 1.0f, out Vector3 deckPt, out Vector3 deckNormal, out _)
                                && deckNormal.y >= 0.7f)
                            {
                                landedPos.y = deckPt.y;
                            }

                            float endHeight = _mantleRequiresCrouchLanding ? locoCfg.CapsuleCrouchHeight : locoCfg.CapsuleHeight;
                            landedPos = _probeBackend.ResolveCapsuleDepenetration(
                                landedPos,
                                locoCfg.CapsuleRadius,
                                endHeight,
                                locoCfg.CapsuleSkinWidth);
                        }
                        _currentPosition = landedPos;
                        updatedPosition = landedPos;
                        // Explicitly clear ALL LedgeHang / 1D parametric clamping / CornerWrap state before handing off to Grounded
                        AbortTraversal();
                        completedTraversal = true;
                    }
                }
                return;
            }

            // Explicit mantle/top-out interact (E) on ledge or top of vertical pipe
            if (mantlePressed && (IsHangingOnLedge || ActiveTraversalMode == TraversalMode.PipeClimb))
            {
                Vector3 normal = _activeAnchor.SurfaceNormal.sqrMagnitude > 0.001f ? _activeAnchor.SurfaceNormal.normalized : Vector3.back;
                _isTwoPhaseMantle = true;
                _isLowObstacleVault = false;
                _actionStartPosition = _currentPosition;
                _mantleMidpointPosition = new Vector3(_currentPosition.x, _activeAnchor.MantleDestination.y + locoCfg.CapsuleSkinWidth, _currentPosition.z);
                _actionEndPosition = _activeAnchor.MantleDestination;
                _actionElapsed = 0f;
                _actionDuration = Mathf.Max(0.15f, locoCfg.LedgeMantleDurationSeconds / climbSpeedMult);
                NormalizedTraversalProgress = 0f;
                ActiveTraversalMode = TraversalMode.LedgeMantle;
                ActiveTraversalSubState = CharacterSubState.HighWallTopOut;
                DesiredTraversalRotation = ComputeFacingIntoWallRotation(normal, Vector3.forward);
                return;
            }

            // Continuous deterministic spline traversal (ZERO pipe collider snagging!)
            Vector3 segVec = _activeAnchor.SegmentEnd - _activeAnchor.SegmentStart;
            float segLen = segVec.magnitude;

            if (ActiveTraversalMode == TraversalMode.PipeClimb)
            {
                // VERTICAL PIPE: W climbs UP, S climbs DOWN with strict upper hand-reach clamping
                // so character root stays within [pipeBottomY + bottomFootOffset, pipeTopY - topHandReachOffset]
                float inputVal = Mathf.Clamp(climbInput.y, -1f, 1f);
                float speed = Mathf.Abs(inputVal) * locoCfg.PipeClimbSpeed * climbSpeedMult;
                float pipeBottomY = Mathf.Min(_activeAnchor.SegmentStart.y, _activeAnchor.SegmentEnd.y);
                float pipeTopY = Mathf.Max(_activeAnchor.SegmentStart.y, _activeAnchor.SegmentEnd.y);
                float topHandReach = GetVerticalPipeTopHandReachOffset(locoCfg);
                float minRootY = pipeBottomY + (locoCfg.VerticalPipeBottomFootOffset >= 0f ? locoCfg.VerticalPipeBottomFootOffset : 0.05f);
                float maxRootY = pipeTopY - topHandReach;
                float actualMovedSpeed = 0f;

                Vector3 flatPipeN = new Vector3(_activeAnchor.SurfaceNormal.x, 0f, _activeAnchor.SurfaceNormal.z);
                if (flatPipeN.sqrMagnitude > 0.001f) flatPipeN.Normalize();
                else flatPipeN = Vector3.back;
                float pipeStandoff = locoCfg.CapsuleRadius + locoCfg.CapsuleSkinWidth;
                Vector3 pipeCenterXZ = new Vector3(_activeAnchor.SegmentStart.x, 0f, _activeAnchor.SegmentStart.z);

                if (Mathf.Abs(inputVal) > 0.01f && speed > 0.001f)
                {
                    float desiredY = _currentPosition.y + (inputVal * speed * deltaTime);
                    float clampedY = maxRootY < minRootY ? maxRootY : Mathf.Clamp(desiredY, minRootY, maxRootY);

                    Vector3 candidateFeet = new Vector3(
                        pipeCenterXZ.x + flatPipeN.x * pipeStandoff,
                        clampedY,
                        pipeCenterXZ.z + flatPipeN.z * pipeStandoff);

                    if (Mathf.Abs(clampedY - _currentPosition.y) > 0.0001f
                        && IsExternalTraversalStepClear(_currentPosition, candidateFeet, locoCfg))
                    {
                        actualMovedSpeed = Mathf.Abs(clampedY - _currentPosition.y) / Mathf.Max(0.0001f, deltaTime);
                        _currentPosition = candidateFeet;
                    }
                }
                else
                {
                    // Enforce strict top/bottom clamp even while stationary on pipe
                    float clampedY = maxRootY < minRootY ? maxRootY : Mathf.Clamp(_currentPosition.y, minRootY, maxRootY);
                    _currentPosition = new Vector3(
                        pipeCenterXZ.x + flatPipeN.x * pipeStandoff,
                        clampedY,
                        pipeCenterXZ.z + flatPipeN.z * pipeStandoff);
                }

                // Anchor point tracks clamped upper hand elevation (NEVER exceeds pipeTopY!)
                _currentAnchorPoint = new Vector3(
                    pipeCenterXZ.x,
                    Mathf.Clamp(_currentPosition.y + topHandReach, pipeBottomY, pipeTopY),
                    pipeCenterXZ.z);

                float climbSpan = Mathf.Max(0.05f, maxRootY - minRootY);
                NormalizedTraversalProgress = maxRootY <= minRootY
                    ? 1f
                    : Mathf.Clamp01((_currentPosition.y - minRootY) / climbSpan);

                CurrentTraversalSpeed = actualMovedSpeed;
                ActiveTraversalSubState = CharacterSubState.VerticalPipeClimb;
                EvaluateAndEmitDynamicTraversalNoise(actualMovedSpeed, capabilityContext.ClimbNoiseMultiplier, SurfaceAcousticType.Metallic, deltaTime, acCfg);
            }
            else if (ActiveTraversalMode == TraversalMode.HorizontalPipeHang)
            {
                // OVERHEAD HORIZONTAL PIPE: W crawls FORWARD along facing axis, S crawls BACKWARD (zero snagging!)
                float inputVal = Mathf.Clamp(climbInput.y, -1f, 1f);
                float speed = Mathf.Abs(inputVal) * locoCfg.HorizontalPipeTraverseSpeed * climbSpeedMult;

                if (segLen > 0.001f && Mathf.Abs(inputVal) > 0.01f && speed > 0.001f)
                {
                    Vector3 pipeForward = (segVec / segLen) * _horizontalPipeForwardSign;
                    Vector3 candidateAnchor = TraversalEnvironmentRegistry.ClosestPointOnSegment(
                        _activeAnchor.SegmentStart,
                        _activeAnchor.SegmentEnd,
                        _currentAnchorPoint + pipeForward * (inputVal * speed * deltaTime));

                    Vector3 candidateBody = new Vector3(
                        candidateAnchor.x,
                        candidateAnchor.y - locoCfg.OverheadPipeHangVerticalOffset,
                        candidateAnchor.z);

                    if (IsExternalTraversalStepClear(_currentPosition, candidateBody, locoCfg))
                    {
                        _currentAnchorPoint = candidateAnchor;
                        _currentPosition = candidateBody;
                    }
                    NormalizedTraversalProgress = Mathf.Clamp01(Vector3.Dot(_currentAnchorPoint - _activeAnchor.SegmentStart, segVec / segLen) / segLen);
                }

                CurrentTraversalSpeed = speed;
                ActiveTraversalSubState = speed > 0.05f
                    ? CharacterSubState.OverheadPipeCrawl
                    : CharacterSubState.OverheadPipeHang;
                EvaluateAndEmitDynamicTraversalNoise(speed, capabilityContext.ClimbNoiseMultiplier, SurfaceAcousticType.Metallic, deltaTime, acCfg);
            }
            else // LedgeHang / LedgeShimmy: Strict 1D Parametric Clamping [sMin, sMax] + O(1) Topological Corner Graph Wrapping
            {
                if (_cornerWrapCooldown > 0f)
                {
                    _cornerWrapCooldown = Mathf.Max(0f, _cornerWrapCooldown - deltaTime);
                }
                LastCornerWrapBlockedByWall = false;

                EnsureLedgeGraphUpToDate(locoCfg);
                if (_activeLedgeNode.Length <= 0.001f)
                {
                    BindActiveLedgeNode(in _activeAnchor, _currentAnchorPoint, locoCfg);
                }
                else if (_activeAnchor.AnchorEntityId.IsValid
                    && _environmentRegistry.LedgeGraph.TryGetNode(_activeAnchor.AnchorEntityId, out LedgeGraphNode refreshedNode))
                {
                    _activeLedgeNode = refreshedNode;
                }

                float handSpan = GetLedgeEndSafeInset(locoCfg);
                float standoff = ComputeLedgeStandoffDistance(locoCfg);
                float sMin = _activeLedgeNode.ComputeSMin(handSpan);
                float sMax = _activeLedgeNode.ComputeSMax(handSpan);
                bool shimmyLocked = _activeLedgeNode.IsTooNarrowToShimmy(handSpan);
                _ledgeS = Mathf.Clamp(_ledgeS, sMin, sMax);

                float inputVal = shimmyLocked ? 0f : Mathf.Clamp(climbInput.x, -1f, 1f);
                float baseShimmySpeed = slowHeld
                    ? locoCfg.LedgeShimmySlowSpeed
                    : (sprintHeld ? locoCfg.LedgeShimmyRapidSpeed : locoCfg.LedgeShimmySpeed);
                float speed = Mathf.Abs(inputVal) * baseShimmySpeed * climbSpeedMult;
                float actualMovedSpeed = 0f;

                if (_activeLedgeNode.Length > 0.001f && Mathf.Abs(inputVal) > 0.01f && speed > 0.001f)
                {
                    bool movingRight = inputVal > 0f;
                    Vector3 shimmyDir = movingRight ? _activeLedgeNode.Tangent : -_activeLedgeNode.Tangent;
                    float desiredDeltaS = inputVal * speed * deltaTime;
                    float clampedNextS = Mathf.Clamp(_ledgeS + desiredDeltaS, sMin, sMax);
                    float clampedStepDist = Mathf.Abs(clampedNextS - _ledgeS);

                    // Check ONLY for perpendicular walls blocking lateral shimmy (ignoring backing wall & ledge mesh!)
                    bool blockedByPerpWall = false;
                    float safeStepDist = clampedStepDist;
                    if (clampedStepDist > 0.0001f)
                    {
                        blockedByPerpWall = CheckLateralShimmyBlockedByPerpendicularWall(
                            _currentPosition,
                            shimmyDir,
                            _activeLedgeNode.OutwardNormal,
                            clampedStepDist,
                            locoCfg,
                            out safeStepDist);
                    }

                    if (safeStepDist > 0.0001f)
                    {
                        float signedAdvance = movingRight ? safeStepDist : -safeStepDist;
                        _ledgeS = Mathf.Clamp(_ledgeS + signedAdvance, sMin, sMax);
                        actualMovedSpeed = safeStepDist / Mathf.Max(0.0001f, deltaTime);
                    }

                    // Analytically compute exact world position from clamped 1D scalar s (ZERO floating past ledge ends!)
                    _currentAnchorPoint = _activeLedgeNode.EvaluateLipPoint(_ledgeS);
                    _currentPosition = _activeLedgeNode.EvaluateHangFeetPosition(_ledgeS, standoff, locoCfg.LedgeHangVerticalOffset);
                    DesiredTraversalRotation = ComputeFacingIntoWallRotation(_activeLedgeNode.OutwardNormal, Vector3.forward);
                    NormalizedTraversalProgress = Mathf.Clamp01(_ledgeS / _activeLedgeNode.Length);

                    // O(1) Topological Corner Graph Lookup at sMin (A) or sMax (D) (or inner-corner perpendicular stop)
                    bool atBoundaryInMoveDir = movingRight ? (_ledgeS >= sMax - 0.015f) : (_ledgeS <= sMin + 0.015f);
                    float distToRawEnd = movingRight ? (_activeLedgeNode.Length - _ledgeS) : _ledgeS;
                    float cornerRadius = GetCornerConnectionRadius(locoCfg);
                    bool canAttemptCornerWrap = _cornerWrapCooldown <= 0f
                        && (atBoundaryInMoveDir || (blockedByPerpWall && distToRawEnd <= cornerRadius + standoff));

                    if (canAttemptCornerWrap)
                    {
                        LedgeCornerLink precomputedLink = movingRight
                            ? _activeLedgeNode.RightCornerNeighbor
                            : _activeLedgeNode.LeftCornerNeighbor;

                        if (precomputedLink.IsValid
                            && _environmentRegistry.LedgeGraph.TryGetNode(precomputedLink.TargetAnchorId, out LedgeGraphNode targetNode))
                        {
                            if (TryBeginGraphCornerWrap(in precomputedLink, in targetNode, in capabilityContext, locoCfg))
                            {
                                updatedPosition = _currentPosition;
                                return;
                            }
                            else
                            {
                                LastCornerWrapBlockedByWall = true;
                            }
                        }
                        else
                        {
                            // Diagnostic check: if an adjacent corner ledge exists geometrically but was rejected due to a solid partition wall,
                            // flag LastCornerWrapBlockedByWall so telemetry/tests verify clean wall blocking without clipping.
                            float vertTol = locoCfg.HorizontalLedgeVerticalTolerance > 0.05f ? locoCfg.HorizontalLedgeVerticalTolerance : 0.95f;
                            if (_environmentRegistry.TryFindCornerLedgeTarget(
                                _activeAnchor.AnchorEntityId,
                                _currentAnchorPoint,
                                _activeLedgeNode.OutwardNormal,
                                shimmyDir,
                                cornerRadius + standoff + 0.35f,
                                vertTol,
                                out _, out _, out _, out _))
                            {
                                LastCornerWrapBlockedByWall = true;
                            }
                        }
                    }
                }
                else
                {
                    // Maintain strict analytical clamp even while stationary
                    _currentAnchorPoint = _activeLedgeNode.EvaluateLipPoint(_ledgeS);
                    _currentPosition = _activeLedgeNode.EvaluateHangFeetPosition(_ledgeS, standoff, locoCfg.LedgeHangVerticalOffset);
                }

                CurrentTraversalSpeed = actualMovedSpeed;
                if (actualMovedSpeed > 0.05f)
                {
                    ActiveTraversalMode = TraversalMode.LedgeShimmy;
                    ActiveTraversalSubState = CharacterSubState.LedgeShimmy;
                }
                else
                {
                    ActiveTraversalMode = TraversalMode.LedgeHang;
                    ActiveTraversalSubState = CharacterSubState.LedgeHang;
                }

                EvaluateAndEmitDynamicTraversalNoise(actualMovedSpeed, capabilityContext.ClimbNoiseMultiplier, SurfaceAcousticType.Hard, deltaTime, acCfg);
            }

            updatedPosition = _currentPosition;
        }

        public void AbortTraversal()
        {
            ActiveTraversalMode = TraversalMode.None;
            ActiveTraversalSubState = CharacterSubState.None;
            _activeAnchor = default;
            _activeLedgeNode = default;
            _ledgeS = 0f;
            _dynamicJumpTargetAnchor = default;
            _dynamicJumpTargetCatchPoint = Vector3.zero;
            _cornerTargetAnchor = default;
            _cornerTargetNode = default;
            _cornerTargetEntryS = 0f;
            _cornerTargetAnchorPoint = Vector3.zero;
            _cornerStartAnchorPoint = Vector3.zero;
            _isTwoPhaseMantle = false;
            _isLowObstacleVault = false;
            _hasTopOutLanding = false;
            _mantleRequiresCrouchLanding = false;
            LastCornerWrapBlockedByWall = false;
            NormalizedTraversalProgress = 0f;
            CurrentTraversalSpeed = 0f;
            _actionElapsed = 0f;
            _actionDuration = 0f;
            _cornerWrapCooldown = 0f;
        }

        private void EnsureLedgeGraphUpToDate(LocomotionAndTraversalConfig locoCfg)
        {
            _environmentRegistry.EnsureLedgeGraphBuilt(
                GetCornerConnectionRadius(locoCfg),
                locoCfg.HorizontalLedgeVerticalTolerance > 0.05f ? locoCfg.HorizontalLedgeVerticalTolerance : 0.95f,
                ComputeLedgeStandoffDistance(locoCfg),
                locoCfg.LedgeHangVerticalOffset,
                GetHandSpanHalfWidth(locoCfg),
                locoCfg.CapsuleRadius,
                locoCfg.CapsuleHeight,
                _probeBackend);
        }

        private void BindActiveLedgeNode(in TraversalAnchorDescriptor anchor, Vector3 referenceWorldPoint, LocomotionAndTraversalConfig locoCfg)
        {
            if (anchor.AnchorEntityId.IsValid
                && _environmentRegistry.LedgeGraph.TryGetNode(anchor.AnchorEntityId, out LedgeGraphNode graphNode))
            {
                _activeLedgeNode = graphNode;
            }
            else
            {
                _activeLedgeNode = LedgeGraphNode.FromDescriptor(in anchor);
            }

            float handSpan = GetHandSpanHalfWidth(locoCfg);
            _ledgeS = _activeLedgeNode.ProjectPointToClampedS(referenceWorldPoint, handSpan);
            _currentAnchorPoint = _activeLedgeNode.EvaluateLipPoint(_ledgeS);
            _currentPosition = _activeLedgeNode.EvaluateHangFeetPosition(_ledgeS, ComputeLedgeStandoffDistance(locoCfg), locoCfg.LedgeHangVerticalOffset);
        }

        private bool TryBeginGraphCornerWrap(
            in LedgeCornerLink link,
            in LedgeGraphNode targetNode,
            in CharacterCapabilityContext capabilityContext,
            LocomotionAndTraversalConfig locoCfg)
        {
            float handSpan = GetHandSpanHalfWidth(locoCfg);
            float standoff = ComputeLedgeStandoffDistance(locoCfg);
            float entryS = link.EnterAtTargetLeftEnd
                ? targetNode.ComputeSMin(handSpan)
                : targetNode.ComputeSMax(handSpan);

            if (!link.IsOuterCorner)
            {
                float innerMargin = Mathf.Max(handSpan, standoff + 0.10f);
                entryS = link.EnterAtTargetLeftEnd
                    ? Mathf.Min(innerMargin, targetNode.Length * 0.45f)
                    : Mathf.Max(targetNode.Length * 0.55f, targetNode.Length - innerMargin);
            }

            Vector3 targetLipPt = targetNode.EvaluateLipPoint(entryS);
            Vector3 targetFeet = targetNode.EvaluateHangFeetPosition(entryS, standoff, locoCfg.LedgeHangVerticalOffset);
            Vector3 cornerPivot = LedgeGraphBuilder.ComputeCornerWrapPivot(
                _currentPosition,
                targetFeet,
                link.CornerVertexWorld,
                _activeLedgeNode.OutwardNormal,
                targetNode.OutwardNormal,
                standoff,
                link.IsOuterCorner);

            if (!IsCornerWrapArcClear(_currentPosition, cornerPivot, targetFeet, locoCfg))
            {
                return false;
            }

            float climbSpeedMult = Mathf.Max(0.25f, capabilityContext.ClimbSpeedMultiplier);
            float baseDur = locoCfg.LedgeCornerTransitionDurationSec > 0.05f ? locoCfg.LedgeCornerTransitionDurationSec : 0.34f;

            _cornerTargetAnchor = targetNode.Descriptor;
            _cornerTargetNode = targetNode;
            _cornerTargetEntryS = entryS;
            _cornerStartAnchorPoint = _currentAnchorPoint;
            _cornerTargetAnchorPoint = targetLipPt;
            _cornerPivotPosition = cornerPivot;
            _actionStartPosition = _currentPosition;
            _actionEndPosition = targetFeet;
            _cornerStartRotation = ComputeFacingIntoWallRotation(_activeLedgeNode.OutwardNormal, Vector3.forward);
            _cornerEndRotation = ComputeFacingIntoWallRotation(targetNode.OutwardNormal, Vector3.forward);
            _actionElapsed = 0f;
            _actionDuration = Mathf.Max(0.12f, baseDur / climbSpeedMult);
            NormalizedTraversalProgress = 0f;
            ActiveTraversalMode = TraversalMode.LedgeCornerWrap;
            ActiveTraversalSubState = CharacterSubState.LedgeCornerWrap;
            return true;
        }

        private void BeginHorizontalLedgeJumpToAnchor(
            in TraversalAnchorDescriptor target,
            Vector3 catchPoint,
            in CharacterCapabilityContext capabilityContext,
            LocomotionAndTraversalConfig locoCfg)
        {
            _dynamicJumpTargetAnchor = target;
            _dynamicJumpTargetCatchPoint = catchPoint;
            _actionStartPosition = _currentPosition;
            TraversalMode targetHoldMode = ResolveHoldMode(target.SupportedMode);
            _actionEndPosition = ComputeMountPositionForMode(targetHoldMode, catchPoint, target.SurfaceNormal, locoCfg);
            _cornerStartRotation = DesiredTraversalRotation;
            _cornerEndRotation = ComputeFacingIntoWallRotation(target.SurfaceNormal, Vector3.forward);
            _actionElapsed = 0f;
            float climbSpeedMult = Mathf.Max(0.25f, capabilityContext.ClimbSpeedMultiplier);
            _actionDuration = Mathf.Max(0.14f, locoCfg.LedgeDynamicJumpDurationSeconds / climbSpeedMult);
            NormalizedTraversalProgress = 0f;
            ActiveTraversalMode = TraversalMode.LedgeHorizontalJump;
            ActiveTraversalSubState = CharacterSubState.LedgeHorizontalJump;

            AcousticPropagationConfig acCfg = _configProvider.Current.AcousticPropagation;
            float jumpNoiseRadius = acCfg.TraversalDynamicJumpNoiseRadius * Mathf.Max(1f, capabilityContext.ClimbNoiseMultiplier);
            EmitNoise(MovementAcousticProfile.TraversalDynamic, jumpNoiseRadius, SurfaceAcousticType.Hard);
        }

        private void BeginDynamicLeapToAnchor(
            in TraversalAnchorDescriptor target,
            in CharacterCapabilityContext capabilityContext,
            LocomotionAndTraversalConfig locoCfg)
        {
            _dynamicJumpTargetAnchor = target;
            Vector3 targetAnchorPt = TraversalEnvironmentRegistry.ClosestPointOnSegment(target.SegmentStart, target.SegmentEnd, _currentAnchorPoint);
            _dynamicJumpTargetCatchPoint = targetAnchorPt;
            _actionStartPosition = _currentPosition;
            TraversalMode targetHoldMode = ResolveHoldMode(target.SupportedMode);
            _actionEndPosition = ComputeMountPositionForMode(targetHoldMode, targetAnchorPt, target.SurfaceNormal, locoCfg);
            _actionElapsed = 0f;
            float climbSpeedMult = Mathf.Max(0.25f, capabilityContext.ClimbSpeedMultiplier);
            _actionDuration = Mathf.Max(0.12f, locoCfg.LedgeDynamicJumpDurationSeconds / climbSpeedMult);
            NormalizedTraversalProgress = 0f;
            ActiveTraversalMode = TraversalMode.LedgeDynamicJump;
            ActiveTraversalSubState = CharacterSubState.LedgeDynamicJump;

            AcousticPropagationConfig acCfg = _configProvider.Current.AcousticPropagation;
            float jumpNoiseRadius = acCfg.TraversalDynamicJumpNoiseRadius * Mathf.Max(1f, capabilityContext.ClimbNoiseMultiplier);
            EmitNoise(MovementAcousticProfile.TraversalDynamic, jumpNoiseRadius, SurfaceAcousticType.Hard);
        }

        private bool CheckLateralShimmyBlockedByPerpendicularWall(
            Vector3 actorFeetPos,
            Vector3 shimmyDir,
            Vector3 backingWallNormal,
            float checkDistance,
            LocomotionAndTraversalConfig locoCfg,
            out float safeAdvanceDistance)
        {
            safeAdvanceDistance = checkDistance;
            if (_probeBackend is ILedgeObstacleProbeBackend ledgeProbe)
            {
                return ledgeProbe.IsLateralShimmyBlocked(
                    actorFeetPos,
                    shimmyDir,
                    backingWallNormal,
                    locoCfg.CapsuleRadius,
                    locoCfg.CapsuleHeight,
                    checkDistance,
                    out safeAdvanceDistance);
            }

            return false;
        }

        private bool IsCornerWrapArcClear(
            Vector3 fromFeet,
            Vector3 cornerPivotFeet,
            Vector3 toFeet,
            LocomotionAndTraversalConfig locoCfg)
        {
            if (_probeBackend is ILedgeObstacleProbeBackend ledgeProbe)
            {
                return ledgeProbe.IsCornerWrapArcClear(
                    fromFeet,
                    cornerPivotFeet,
                    toFeet,
                    locoCfg.CapsuleRadius,
                    locoCfg.CapsuleHeight);
            }

            if (_probeBackend != null)
            {
                return IsExternalTraversalStepClear(fromFeet, cornerPivotFeet, locoCfg)
                    && IsExternalTraversalStepClear(cornerPivotFeet, toFeet, locoCfg);
            }

            return true;
        }

        private bool IsHorizontalJumpArcClear(
            Vector3 fromFeet,
            Vector3 toFeet,
            Vector3 backingWallNormal,
            LocomotionAndTraversalConfig locoCfg)
        {
            Vector3 delta = toFeet - fromFeet;
            float dist = delta.magnitude;
            if (dist <= 0.05f || _probeBackend == null)
            {
                return true;
            }

            if (_probeBackend is ILedgeObstacleProbeBackend ledgeProbe)
            {
                Vector3 dir = delta / dist;
                bool blocked = ledgeProbe.IsLateralShimmyBlocked(
                    fromFeet,
                    dir,
                    backingWallNormal,
                    locoCfg.CapsuleRadius,
                    locoCfg.CapsuleHeight,
                    dist,
                    out float safeDist);
                return !blocked || safeDist >= dist - 0.12f;
            }

            return IsExternalTraversalStepClear(fromFeet, toFeet, locoCfg);
        }

        private bool IsExternalTraversalStepClear(Vector3 fromPos, Vector3 toPos, LocomotionAndTraversalConfig locoCfg)
        {
            if (_probeBackend == null) return true;
            Vector3 step = toPos - fromPos;
            float dist = step.magnitude;
            if (dist <= 0.001f) return true;

            float checkRadius = Mathf.Max(0.15f, locoCfg.CapsuleRadius - locoCfg.CapsuleSkinWidth * 2f);
            Vector3 bottom = fromPos + Vector3.up * (checkRadius + 0.05f);
            Vector3 top = fromPos + Vector3.up * Mathf.Max(checkRadius + 0.15f, locoCfg.CapsuleCrouchHeight - checkRadius);
            return _probeBackend.IsPathClear(bottom, top, checkRadius, step / dist, dist);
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

        private Vector3 ComputeValidatedTopOutLandingPosition(
            Vector3 lipPoint,
            Vector3 wallNormal,
            float targetDeckY,
            LocomotionAndTraversalConfig locoCfg)
        {
            Vector3 inwardDir = -new Vector3(wallNormal.x, 0f, wallNormal.z);
            if (inwardDir.sqrMagnitude <= 0.0001f) inwardDir = Vector3.forward;
            else inwardDir.Normalize();

            // Clamp lateral position inward from both left/right side edges of the wall top (topOutLateralEdgeInset)
            Vector3 clampedLip = lipPoint;
            if (_activeLedgeNode.Length > 0.05f)
            {
                float latInset = locoCfg.TopOutLateralEdgeInset > 0.05f ? locoCfg.TopOutLateralEdgeInset : 0.45f;
                float safeLateralS = _activeLedgeNode.ProjectPointToClampedS(lipPoint, latInset);
                clampedLip = _activeLedgeNode.EvaluateLipPoint(safeLateralS);
            }

            // Inset safely from outer drop-off lip by at least capsuleRadius + 0.20m
            float preferredInset = Mathf.Max(locoCfg.CapsuleRadius + 0.20f, locoCfg.HighWallLandingForwardInset);
            Vector3 preferred = new Vector3(
                clampedLip.x + inwardDir.x * preferredInset,
                targetDeckY,
                clampedLip.z + inwardDir.z * preferredInset);

            if (_probeBackend == null)
            {
                return preferred;
            }

            // Confirm preferred inset actually sits over solid walkable deck (never overshooting behind a wall!)
            if (_probeBackend.CheckGround(preferred + Vector3.up * 0.5f, 1.1f, out Vector3 groundPt, out Vector3 groundNormal, out _)
                && groundNormal.y >= 0.7f
                && Mathf.Abs(groundPt.y - targetDeckY) <= 0.45f)
            {
                return new Vector3(preferred.x, groundPt.y, preferred.z);
            }

            // Fallback tighter inset for narrower parapets so capsule centers solidly on the top deck without slipping behind
            float compactInset = locoCfg.CapsuleRadius + 0.06f;
            Vector3 compact = new Vector3(
                clampedLip.x + inwardDir.x * compactInset,
                targetDeckY,
                clampedLip.z + inwardDir.z * compactInset);

            if (_probeBackend.CheckGround(compact + Vector3.up * 0.5f, 1.1f, out Vector3 compactPt, out Vector3 compactNormal, out _)
                && compactNormal.y >= 0.7f
                && Mathf.Abs(compactPt.y - targetDeckY) <= 0.45f)
            {
                return new Vector3(compact.x, compactPt.y, compact.z);
            }

            return preferred;
        }

        private bool TryFindPipeToWallTopOutTarget(
            Vector3 probeDir,
            LocomotionAndTraversalConfig locoCfg,
            out Vector3 lipClearancePos,
            out Vector3 landingPos)
        {
            lipClearancePos = _currentPosition;
            landingPos = _currentPosition;

            Vector3 flatDir = new Vector3(probeDir.x, 0f, probeDir.z);
            if (flatDir.sqrMagnitude <= 0.0001f)
            {
                return false;
            }
            flatDir.Normalize();

            float horizReach = locoCfg.PipeToWallTopOutHorizontalReach > 0.3f ? locoCfg.PipeToWallTopOutHorizontalReach : 1.85f;
            float minDeltaY = locoCfg.PipeToWallTopOutMinDeltaY;
            float maxDeltaY = locoCfg.PipeToWallTopOutMaxDeltaY > minDeltaY ? locoCfg.PipeToWallTopOutMaxDeltaY : 2.45f;
            Vector3 pipeCenter = new Vector3(_activeAnchor.SegmentStart.x, _currentPosition.y, _activeAnchor.SegmentStart.z);

            // 1. Non-alloc physics surface probe along probeDir (checking 3 horizontal insets from pipe centerline)
            if (_probeBackend != null)
            {
                float probeStartY = _currentPosition.y + maxDeltaY + 0.35f;
                float probeDownDist = (maxDeltaY - minDeltaY) + 0.75f;
                float r = Mathf.Max(0.14f, locoCfg.CapsuleRadius - locoCfg.CapsuleSkinWidth);
                float h = Mathf.Max(r * 2f + 0.1f, locoCfg.CapsuleCrouchHeight);

                for (int step = 0; step < 3; step++)
                {
                    float d = step == 0 ? 0.65f : (step == 1 ? 1.15f : horizReach);
                    if (d > horizReach) d = horizReach;

                    Vector3 sampleOrigin = new Vector3(
                        pipeCenter.x + flatDir.x * d,
                        probeStartY,
                        pipeCenter.z + flatDir.z * d);

                    if (_probeBackend.CheckGround(sampleOrigin, probeDownDist, out Vector3 topPt, out Vector3 topNormal, out _)
                        && topNormal.y >= 0.7f)
                    {
                        float deltaY = topPt.y - _currentPosition.y;
                        if (deltaY < minDeltaY || deltaY > maxDeltaY)
                        {
                            continue;
                        }

                        // Inset slightly deeper onto walkable surface when probed near the lip
                        Vector3 candidateLanding = new Vector3(
                            pipeCenter.x + flatDir.x * Mathf.Min(horizReach, d + locoCfg.CapsuleRadius * 0.5f),
                            topPt.y + locoCfg.CapsuleSkinWidth,
                            pipeCenter.z + flatDir.z * Mathf.Min(horizReach, d + locoCfg.CapsuleRadius * 0.5f));

                        if (_probeBackend.CheckGround(candidateLanding + Vector3.up * 0.4f, 0.8f, out Vector3 refinedPt, out Vector3 refinedN, out _)
                            && refinedN.y >= 0.7f
                            && Mathf.Abs(refinedPt.y - topPt.y) <= 0.25f)
                        {
                            candidateLanding.y = refinedPt.y + locoCfg.CapsuleSkinWidth;
                        }
                        else
                        {
                            candidateLanding = new Vector3(topPt.x, topPt.y + locoCfg.CapsuleSkinWidth, topPt.z);
                        }

                        // Verify headroom clearance on top of the wall/roof (zero ceiling/wall overlap)
                        Vector3 bottom = candidateLanding + Vector3.up * (r + 0.06f);
                        Vector3 top = candidateLanding + Vector3.up * (h - r);
                        if (_probeBackend.IsPathClear(bottom, top, r, Vector3.up, 0.18f))
                        {
                            lipClearancePos = new Vector3(_currentPosition.x, candidateLanding.y + locoCfg.CapsuleSkinWidth, _currentPosition.z);
                            landingPos = candidateLanding;
                            return true;
                        }
                    }
                }
            }

            // 2. Fallback / deterministic registered MantleDestination check when near top of vertical pipe
            if (_activeAnchor.MantleDestination.sqrMagnitude > 0.001f)
            {
                Vector3 dest = _activeAnchor.MantleDestination;
                float deltaY = dest.y - _currentPosition.y;
                if (deltaY >= minDeltaY && deltaY <= maxDeltaY)
                {
                    Vector3 flatToDest = new Vector3(dest.x - pipeCenter.x, 0f, dest.z - pipeCenter.z);
                    float flatDist = flatToDest.magnitude;
                    if (flatDist > 0.1f && flatDist <= horizReach && Vector3.Dot(flatDir, flatToDest / flatDist) >= 0.35f)
                    {
                        if (_probeBackend == null
                            || (_probeBackend.CheckGround(dest + Vector3.up * 0.5f, 1.0f, out Vector3 gPt, out Vector3 gN, out _) && gN.y >= 0.7f))
                        {
                            lipClearancePos = new Vector3(_currentPosition.x, dest.y + locoCfg.CapsuleSkinWidth, _currentPosition.z);
                            landingPos = dest;
                            return true;
                        }
                    }
                }
            }

            return false;
        }

        private static float GetVerticalPipeTopHandReachOffset(LocomotionAndTraversalConfig cfg)
        {
            return cfg.VerticalPipeTopHandReachOffset > 0.2f ? cfg.VerticalPipeTopHandReachOffset : 1.68f;
        }

        private static float ComputeClampedVerticalPipeRootY(
            in TraversalAnchorDescriptor pipe,
            float desiredRootY,
            LocomotionAndTraversalConfig cfg)
        {
            float pipeBottomY = Mathf.Min(pipe.SegmentStart.y, pipe.SegmentEnd.y);
            float pipeTopY = Mathf.Max(pipe.SegmentStart.y, pipe.SegmentEnd.y);
            float bottomFootOffset = cfg.VerticalPipeBottomFootOffset >= 0f ? cfg.VerticalPipeBottomFootOffset : 0.05f;
            float topHandReachOffset = GetVerticalPipeTopHandReachOffset(cfg);

            float minRootY = pipeBottomY + bottomFootOffset;
            float maxRootY = pipeTopY - topHandReachOffset;
            if (maxRootY < minRootY)
            {
                return maxRootY;
            }
            return Mathf.Clamp(desiredRootY, minRootY, maxRootY);
        }

        private static float GetLedgeEndSafeInset(LocomotionAndTraversalConfig cfg)
        {
            float configured = cfg.LedgeEndSafeInset > 0.1f ? cfg.LedgeEndSafeInset : 0.55f;
            float handHalf = cfg.HandSpanHalfWidth > 0.05f ? cfg.HandSpanHalfWidth : 0.20f;
            float minPhysical = cfg.CapsuleRadius + handHalf;
            return Mathf.Max(configured, minPhysical);
        }

        private static float GetHandSpanHalfWidth(LocomotionAndTraversalConfig cfg)
        {
            return GetLedgeEndSafeInset(cfg);
        }

        private static float GetCornerConnectionRadius(LocomotionAndTraversalConfig cfg)
        {
            return cfg.CornerConnectionRadius > 0.15f ? cfg.CornerConnectionRadius : 0.85f;
        }

        private static float ComputeLedgeStandoffDistance(LocomotionAndTraversalConfig cfg)
        {
            if (cfg.WallStandoffOffset > 0.1f)
            {
                return cfg.WallStandoffOffset;
            }

            float buffer = cfg.LedgeWallStandoffBuffer > 0f ? cfg.LedgeWallStandoffBuffer : 0.06f;
            return cfg.CapsuleRadius + cfg.CapsuleSkinWidth + buffer;
        }

        private static Vector3 ComputeLedgeHangFeetPosition(Vector3 lipPoint, Vector3 wallNormal, LocomotionAndTraversalConfig cfg)
        {
            Vector3 n = wallNormal.sqrMagnitude > 0.001f ? wallNormal.normalized : Vector3.back;
            float standoff = ComputeLedgeStandoffDistance(cfg);
            return new Vector3(
                lipPoint.x + n.x * standoff,
                lipPoint.y - cfg.LedgeHangVerticalOffset,
                lipPoint.z + n.z * standoff);
        }

        private static Vector3 ComputeMountPositionForMode(TraversalMode mode, Vector3 anchorPt, Vector3 wallNormal, LocomotionAndTraversalConfig cfg)
        {
            if (mode == TraversalMode.HorizontalPipeHang)
            {
                return new Vector3(anchorPt.x, anchorPt.y - cfg.OverheadPipeHangVerticalOffset, anchorPt.z);
            }
            if (mode == TraversalMode.PipeClimb)
            {
                return anchorPt + wallNormal * (cfg.CapsuleRadius + cfg.CapsuleSkinWidth);
            }
            return ComputeLedgeHangFeetPosition(anchorPt, wallNormal, cfg);
        }

        private static Vector3 ComputeLedgeRightDirection(Vector3 wallNormal)
        {
            Vector3 facingWall = -new Vector3(wallNormal.x, 0f, wallNormal.z);
            if (facingWall.sqrMagnitude <= 0.001f) facingWall = Vector3.forward;
            else facingWall.Normalize();
            return Vector3.Cross(Vector3.up, facingWall).normalized;
        }

        private static Quaternion ComputeFacingIntoWallRotation(Vector3 wallNormal, Vector3 fallbackForward)
        {
            Vector3 intoWall = -new Vector3(wallNormal.x, 0f, wallNormal.z);
            if (intoWall.sqrMagnitude <= 0.001f)
            {
                intoWall = new Vector3(fallbackForward.x, 0f, fallbackForward.z);
                if (intoWall.sqrMagnitude <= 0.001f) intoWall = Vector3.forward;
            }
            return Quaternion.LookRotation(intoWall.normalized, Vector3.up);
        }

        private static Vector3 GetAnchorTangent(in TraversalAnchorDescriptor anchor, Vector3 fallbackForward)
        {
            Vector3 seg = anchor.SegmentEnd - anchor.SegmentStart;
            Vector3 flatSeg = new Vector3(seg.x, 0f, seg.z);
            if (flatSeg.sqrMagnitude > 0.001f) return flatSeg.normalized;
            return ComputeLedgeRightDirection(anchor.SurfaceNormal);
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
                case TraversalMode.HorizontalPipeHang: return CharacterSubState.OverheadPipeHang;
                default: return CharacterSubState.LedgeHang;
            }
        }
    }
}
