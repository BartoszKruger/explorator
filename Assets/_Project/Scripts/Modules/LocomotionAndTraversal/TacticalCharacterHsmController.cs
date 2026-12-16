using System;
using Explorator.Config;
using Explorator.Core.Authority;
using Explorator.Core.Enums;
using Explorator.Core.Identifiers;
using UnityEngine;

namespace Explorator.Modules.LocomotionAndTraversal
{
    /// <summary>
    /// Grounded, weighty Third-Person Character Controller driven by a deterministic Hierarchical State Machine (HSM).
    /// Implements GDO v1.0 Sections 2, 2.1, 2.2, 3, and 6:
    /// - 4 movement/acoustic profiles (Sprint Very High, Standard Walk Medium, Stealth analog-scaled Minimal, Traversal Dynamic)
    /// - Selective spatial-filtered traversal &amp; cover probes (probing ONLY when airborne, near climbable volumes, or cover-seeking)
    /// - Lower Limb injury limping + hard locks on Sprint, Obstacle Jump, and Vertical Traversal
    /// - Fall-height detection triggering discrete Lower Limb fall trauma
    /// - Defenseless Combat First Aid HSM override behind cover
    /// - Compact deterministic <see cref="TraversalReplicationState"/> emission for 2-Player Co-op sync
    /// </summary>
    public sealed class TacticalCharacterHsmController : ILocomotionController
    {
        private readonly IGameBalanceConfigProvider _configProvider;
        private readonly INetworkAuthority _authority;
        private readonly TraversalEnvironmentRegistry _environmentRegistry;
        private readonly ICoverController _coverController;
        private readonly ITraversalController _traversalController;
        private readonly ITraversalProbeBackend _probeBackend;
        private readonly Action<CharacterNoiseEmission> _onEmitNoise;
        private readonly Action<float, Vector3> _onFallTraumaDetected;

        private Vector3 _position;
        private Quaternion _rotation = Quaternion.identity;
        private Vector3 _velocity;
        private float _airbornePeakY;
        private float _airLaunchHorizontalSpeed;
        private float _noiseEmissionTimer;
        private float _aimYawDegrees;
        private float _aimPitchDegrees;
        private float _spaceHoldDuration;
        private float _pipeRegrabCooldownRemaining;
        private float _blockedActionStaggerTimer;
        private bool _wasSpaceHeldLastTick;
        private bool _spaceDeferredForHoldCheck;
        private bool _ignoreSpaceUntilReleasedOnPipe;
        private bool _wasControlHeldLastTick;
        private float _controlHoldDuration;
        private bool _controlPressPendingOnLedge;
        private bool _ignoreControlUntilReleased;
        private bool _bypassLedgeCatch;
        private float _airborneEdgeStuckTimer;
        private Vector3 _lastAirborneWallNormal;
        private float _currentCapsuleHeight;
        private float _currentCapsuleCenterY;
        private float _stanceRiseBlockedNoticeTimer;
        private bool _isGrounded = true;
        private SimEntityId _activeCoopPartnerId = SimEntityId.Invalid;
        private TraversalReplicationState _lastReplicatedState;
        private bool _hasReplicatedOnce;

        public SimEntityId AuthorityEntityId { get; }
        public CharacterRootState CurrentRootState { get; private set; } = CharacterRootState.Grounded;
        public CharacterSubState CurrentSubState { get; private set; } = CharacterSubState.Idle;
        public MovementStance CurrentStance { get; private set; } = MovementStance.Standing;
        public LocomotionGait CurrentGait { get; private set; } = LocomotionGait.Idle;
        public Vector3 Position => _position;
        public Quaternion Rotation => _rotation;
        public Vector3 Velocity => _velocity;
        public float AimYawDegrees => _aimYawDegrees;
        public float AimPitchDegrees => _aimPitchDegrees;
        public bool IsGrounded => _isGrounded;
        public bool IsInSafeCover => (CurrentRootState == CharacterRootState.Cover || CurrentRootState == CharacterRootState.FirstAid)
            && _coverController != null
            && _coverController.AttachmentState != CoverAttachmentState.None
            && !_coverController.IsTransitioningBetweenCover;
        public float NormalizedActionProgress { get; private set; }
        public SurfaceAcousticType CurrentGroundSurface { get; private set; } = SurfaceAcousticType.Default;
        public MovementAcousticProfile LastEmittedAcousticProfile { get; private set; } = MovementAcousticProfile.Silent;
        public float LastEmittedNoiseRadius { get; private set; }
        public int TraversalProbesExecutedLastTick { get; private set; }
        public float PipeRegrabCooldownRemaining => _pipeRegrabCooldownRemaining;
        public bool IsBlockedActionStaggerActive => _blockedActionStaggerTimer > 0f;
        public bool BypassLedgeCatch => _bypassLedgeCatch;
        public int EdgeSlideOffResolutionsCount { get; private set; }
        public float CurrentCapsuleHeight => _currentCapsuleHeight;
        public float CurrentCapsuleCenterY => _currentCapsuleCenterY;
        public bool IsRiseBlockedByOverhead => _stanceRiseBlockedNoticeTimer > 0f;
        public float CurrentVisualTargetHeightOffset
        {
            get
            {
                if (CurrentStance == MovementStance.Prone)
                {
                    LocomotionAndTraversalConfig cfg = _configProvider.Current.LocomotionAndTraversal;
                    float proneCenter = cfg.ProneCapsuleCenterY > 0.1f ? cfg.ProneCapsuleCenterY : 0.275f;
                    return Mathf.Clamp(proneCenter, 0.22f, 0.35f);
                }

                // Overhead horizontal pipe full-body wrap: eyes hang cleanly below the pipe (not above in the ceiling!)
                if (CurrentRootState == CharacterRootState.Traversal
                    && (CurrentSubState == CharacterSubState.OverheadPipeHang
                        || CurrentSubState == CharacterSubState.OverheadPipeCrawl))
                {
                    return 0.36f;
                }

                // Dynamic Cover Height Matching: keep AI visibility anchor strictly below coverTopY - coverHeadSafetyMargin
                // unless the operative is actively peeking/aiming out of cover!
                if (CurrentRootState == CharacterRootState.Cover && _coverController != null)
                {
                    if (_coverController.ActiveLean != LeanDirection.None)
                    {
                        float peekHeight = _coverController.CurrentLocalCoverHeightMeters > 0.3f
                            ? _coverController.CurrentLocalCoverHeightMeters + 0.15f
                            : 1.25f;
                        return Mathf.Clamp(peekHeight, 0.85f, 1.55f);
                    }

                    LocomotionAndTraversalConfig coverCfg = _configProvider.Current.LocomotionAndTraversal;
                    float margin = coverCfg.CoverHeadSafetyMargin > 0.01f ? coverCfg.CoverHeadSafetyMargin : 0.12f;
                    float maxConcealedY = _coverController.CurrentLocalCoverHeightMeters > 0.3f
                        ? _coverController.CurrentLocalCoverHeightMeters - margin
                        : _coverController.CurrentCompressedHeightMeters;
                    return Mathf.Clamp(Mathf.Min(_currentCapsuleHeight - 0.06f, maxConcealedY), 0.28f, 1.30f);
                }

                return CurrentStance == MovementStance.Crouching ? 0.86f : 1.30f;
            }
        }
        public Vector3 VisualPerceptionTargetPosition => _position + Vector3.up * CurrentVisualTargetHeightOffset;
        public Vector3 ActiveIkAnchorPosition
        {
            get
            {
                if (_traversalController == null || !_traversalController.IsTraversing)
                {
                    return Vector3.zero;
                }

                if (_traversalController is TacticalParkourTraversalController parkour
                    && parkour.CurrentLedgeOrPipePoint.sqrMagnitude > 0.0001f)
                {
                    return parkour.CurrentLedgeOrPipePoint;
                }

                return _traversalController.ActiveAnchor.WorldPosition;
            }
        }

        public TacticalCharacterHsmController(
            SimEntityId entityId,
            Vector3 initialPosition,
            IGameBalanceConfigProvider configProvider,
            INetworkAuthority authority,
            TraversalEnvironmentRegistry environmentRegistry,
            ICoverController coverController,
            ITraversalController traversalController,
            ITraversalProbeBackend probeBackend = null,
            Action<CharacterNoiseEmission> onEmitNoise = null,
            Action<float, Vector3> onFallTraumaDetected = null)
        {
            if (!entityId.IsValid)
            {
                throw new ArgumentException("SimEntityId must be valid.", nameof(entityId));
            }

            AuthorityEntityId = entityId;
            _position = initialPosition;
            _airbornePeakY = initialPosition.y;
            _configProvider = configProvider ?? throw new ArgumentNullException(nameof(configProvider));
            _authority = authority;
            _environmentRegistry = environmentRegistry ?? throw new ArgumentNullException(nameof(environmentRegistry));
            _coverController = coverController ?? throw new ArgumentNullException(nameof(coverController));
            _traversalController = traversalController ?? throw new ArgumentNullException(nameof(traversalController));
            _probeBackend = probeBackend;
            _onEmitNoise = onEmitNoise;
            _onFallTraumaDetected = onFallTraumaDetected;
            LocomotionAndTraversalConfig initLoco = _configProvider.Current.LocomotionAndTraversal;
            _currentCapsuleHeight = initLoco.CapsuleHeight > 0.5f ? initLoco.CapsuleHeight : 1.8f;
            _currentCapsuleCenterY = _currentCapsuleHeight * 0.5f;
        }

        /// <summary>
        /// Zero-allocation overhead ceiling/obstacle clearance probe required before rising
        /// from Prone to Crouch/Stand or from Crouch to Stand.
        /// </summary>
        public bool CheckOverheadClearanceForHeight(float targetHeight)
        {
            if (_probeBackend == null || targetHeight <= _currentCapsuleHeight + 0.02f)
            {
                return true;
            }

            LocomotionAndTraversalConfig locoCfg = _configProvider.Current.LocomotionAndTraversal;
            if (_probeBackend is IOverheadClearanceProbeBackend overheadBackend)
            {
                return overheadBackend.CheckOverheadClearance(_position, locoCfg.CapsuleRadius, targetHeight, locoCfg.CapsuleSkinWidth);
            }

            float radius = Mathf.Clamp(locoCfg.CapsuleRadius * 0.85f, 0.14f, 0.35f);
            float startH = Mathf.Max(radius * 2f + 0.05f, _currentCapsuleHeight);
            float travel = Mathf.Max(0.05f, targetHeight - startH);
            Vector3 bottom = _position + Vector3.up * (radius + 0.04f);
            Vector3 top = _position + Vector3.up * (startH - radius);
            return _probeBackend.IsPathClear(bottom, top, radius, Vector3.up, travel);
        }

        public void SetWorldPosition(Vector3 worldPosition, bool grounded)
        {
            _position = worldPosition;
            _isGrounded = grounded;
            if (grounded)
            {
                _airbornePeakY = worldPosition.y;
            }
        }

        public void RecordExternalAcousticEmission(MovementAcousticProfile profile, float noiseRadius)
        {
            LastEmittedAcousticProfile = profile;
            LastEmittedNoiseRadius = noiseRadius;
        }

        public void ResetToGroundedAt(Vector3 worldPosition)
        {
            _coverController?.DetachCover();
            _traversalController?.AbortTraversal();
            _position = worldPosition;
            _velocity = Vector3.zero;
            _isGrounded = true;
            _airbornePeakY = worldPosition.y;
            _activeCoopPartnerId = SimEntityId.Invalid;
            CurrentRootState = CharacterRootState.Grounded;
            CurrentSubState = CharacterSubState.Idle;
            CurrentStance = MovementStance.Standing;
            CurrentGait = LocomotionGait.Idle;
            NormalizedActionProgress = 0f;
            LastEmittedAcousticProfile = MovementAcousticProfile.Silent;
            LastEmittedNoiseRadius = 0f;
            _spaceHoldDuration = 0f;
            _pipeRegrabCooldownRemaining = 0f;
            _wasSpaceHeldLastTick = false;
            _spaceDeferredForHoldCheck = false;
            _ignoreSpaceUntilReleasedOnPipe = false;
            _wasControlHeldLastTick = false;
            _controlHoldDuration = 0f;
            _controlPressPendingOnLedge = false;
            _ignoreControlUntilReleased = false;
            _bypassLedgeCatch = false;
            _airborneEdgeStuckTimer = 0f;
            _lastAirborneWallNormal = Vector3.zero;
            _stanceRiseBlockedNoticeTimer = 0f;
            LocomotionAndTraversalConfig resetLoco = _configProvider.Current.LocomotionAndTraversal;
            _currentCapsuleHeight = resetLoco.CapsuleHeight > 0.5f ? resetLoco.CapsuleHeight : 1.8f;
            _currentCapsuleCenterY = _currentCapsuleHeight * 0.5f;
        }

        public void SetCoopBoostState(bool isActive, bool isBooster, SimEntityId partnerEntityId, float normalizedProgress)
        {
            if (!isActive)
            {
                if (CurrentRootState == CharacterRootState.Traversal
                    && (CurrentSubState == CharacterSubState.CoopBoostLaunch
                        || CurrentSubState == CharacterSubState.CoopBoostReceive
                        || CurrentSubState == CharacterSubState.CoopBoostPrepare))
                {
                    CurrentRootState = CharacterRootState.Grounded;
                    CurrentSubState = CharacterSubState.Idle;
                    NormalizedActionProgress = 0f;
                    _activeCoopPartnerId = SimEntityId.Invalid;
                }
                return;
            }

            _coverController.DetachCover();
            _traversalController.AbortTraversal();
            CurrentRootState = CharacterRootState.Traversal;
            CurrentSubState = isBooster ? CharacterSubState.CoopBoostLaunch : CharacterSubState.CoopBoostReceive;
            NormalizedActionProgress = Mathf.Clamp01(normalizedProgress);
            _activeCoopPartnerId = partnerEntityId;
            _velocity = Vector3.zero;
        }

        public void AttachToElevatedAnchorAfterCoopBoost(in TraversalAnchorDescriptor anchor, in CharacterCapabilityContext capabilityContext)
        {
            _activeCoopPartnerId = SimEntityId.Invalid;
            if (_traversalController.TryBeginTraversalAt(in anchor, anchor.WorldPosition, in capabilityContext))
            {
                _position = _traversalController.CurrentAnchorPosition;
                CurrentRootState = CharacterRootState.Traversal;
                CurrentSubState = _traversalController.ActiveTraversalSubState;
                _isGrounded = false;
            }
            else
            {
                _position = anchor.MantleDestination;
                CurrentRootState = CharacterRootState.Grounded;
                CurrentSubState = CharacterSubState.Idle;
                _isGrounded = true;
            }
        }

        public void TickLocomotion(
            in LocomotionInputSnapshot input,
            MechanicalCapabilityFlags allowedCapabilities,
            float limbSpeedMultiplier,
            float deltaTime)
        {
            var context = new CharacterCapabilityContext(
                allowedCapabilities,
                limbSpeedMultiplier,
                climbSpeedMultiplier: 1f,
                climbNoiseMultiplier: 1f,
                isLimping: limbSpeedMultiplier < 0.9f,
                isInFirstAid: false,
                activeFirstAidMode: FirstAidMode.None,
                firstAidNormalizedProgress: 0f);

            TickCharacterHsm(in input, in context, deltaTime);
        }

        public void TickCharacterHsm(
            in LocomotionInputSnapshot input,
            in CharacterCapabilityContext capabilityContext,
            float deltaTime)
        {
            if (deltaTime <= 0f)
            {
                return;
            }

            if (_authority != null && !_authority.HasEntityAuthority(AuthorityEntityId))
            {
                return;
            }

            TraversalProbesExecutedLastTick = 0;
            _aimYawDegrees = input.AimYawDegrees;
            _aimPitchDegrees = input.AimPitchDegrees;

            // Update deterministic Spacebar Tap/Hold tracker & pipe re-grab cooldown
            if (_pipeRegrabCooldownRemaining > 0f)
            {
                _pipeRegrabCooldownRemaining = Mathf.Max(0f, _pipeRegrabCooldownRemaining - deltaTime);
            }
            if (_blockedActionStaggerTimer > 0f)
            {
                _blockedActionStaggerTimer = Mathf.Max(0f, _blockedActionStaggerTimer - deltaTime);
            }
            if (_stanceRiseBlockedNoticeTimer > 0f)
            {
                _stanceRiseBlockedNoticeTimer = Mathf.Max(0f, _stanceRiseBlockedNoticeTimer - deltaTime);
            }

            bool freshSpaceDown = input.JumpPressed || (input.SpaceHeld && !_wasSpaceHeldLastTick);
            bool spaceReleased = input.SpaceReleased || (!input.SpaceHeld && _wasSpaceHeldLastTick);
            if (input.SpaceHeld)
            {
                _spaceHoldDuration += deltaTime;
            }
            else
            {
                _spaceHoldDuration = 0f;
                _ignoreSpaceUntilReleasedOnPipe = false;
            }

            // Deterministic Control (Ctrl) Tap vs Hold tracker with mount-latch safety
            bool freshControlDown = input.ControlPressed || (input.ControlHeld && !_wasControlHeldLastTick);
            bool controlReleased = input.ControlReleased || (!input.ControlHeld && _wasControlHeldLastTick);
            if (input.ControlHeld)
            {
                _controlHoldDuration += deltaTime;
            }
            else
            {
                if (!_controlPressPendingOnLedge)
                {
                    _controlHoldDuration = 0f;
                }
                if (!input.ControlPressed)
                {
                    _ignoreControlUntilReleased = false;
                }
            }

            // 1. Highest priority HSM override: Combat First Aid defenseless lock (GDO Section 3)
            if (capabilityContext.IsInFirstAid)
            {
                _velocity = Vector3.zero;
                _spaceDeferredForHoldCheck = false;
                CurrentGait = LocomotionGait.Idle;
                CurrentRootState = CharacterRootState.FirstAid;
                CurrentSubState = capabilityContext.ActiveFirstAidMode == FirstAidMode.CoopPartnerAssisted
                    ? CharacterSubState.CoopAssistedBandaging
                    : CharacterSubState.SelfBandaging;
                NormalizedActionProgress = capabilityContext.FirstAidNormalizedProgress;
                _wasSpaceHeldLastTick = input.SpaceHeld;
                _wasControlHeldLastTick = input.ControlHeld;
                ReplicateIfChanged();
                return;
            }
            else if (CurrentRootState == CharacterRootState.FirstAid)
            {
                // Return to Cover if still attached, otherwise Grounded
                CurrentRootState = _coverController.AttachmentState != CoverAttachmentState.None
                    ? CharacterRootState.Cover
                    : CharacterRootState.Grounded;
                CurrentSubState = _coverController.AttachmentState == CoverAttachmentState.HighCover
                    ? CharacterSubState.HighCoverAttached
                    : (_coverController.AttachmentState == CoverAttachmentState.LowCover
                        ? CharacterSubState.LowCoverAttached
                        : CharacterSubState.Idle);
                NormalizedActionProgress = 0f;
            }

            // 2. Dispatch active HSM root state
            switch (CurrentRootState)
            {
                case CharacterRootState.Traversal:
                    TickTraversalRootState(in input, in capabilityContext, freshSpaceDown, freshControlDown, controlReleased, deltaTime);
                    break;

                case CharacterRootState.Cover:
                    TickCoverRootState(in input, in capabilityContext, freshSpaceDown, deltaTime);
                    break;

                case CharacterRootState.Airborne:
                    TickAirborneRootState(in input, in capabilityContext, deltaTime);
                    break;

                default:
                    TickGroundedRootState(in input, in capabilityContext, freshSpaceDown, spaceReleased, deltaTime);
                    break;
            }

            _wasSpaceHeldLastTick = input.SpaceHeld;
            _wasControlHeldLastTick = input.ControlHeld;
            ReplicateIfChanged();
        }

        private void TickGroundedRootState(
            in LocomotionInputSnapshot input,
            in CharacterCapabilityContext capabilityContext,
            bool freshSpaceDown,
            bool spaceReleased,
            float deltaTime)
        {
            LocomotionAndTraversalConfig locoCfg = _configProvider.Current.LocomotionAndTraversal;
            AcousticPropagationConfig acCfg = _configProvider.Current.AcousticPropagation;

            // Cover-seek transition (probing cover nodes ONLY when cover toggle is requested)
            if (input.CoverTogglePressed)
            {
                _spaceDeferredForHoldCheck = false;
                TraversalProbesExecutedLastTick++;
                if (_coverController.TryAttachNearestCover(_position, _rotation * Vector3.forward, locoCfg.CoverAttachMaxDistance))
                {
                    _velocity = Vector3.zero;
                    CurrentGait = LocomotionGait.Idle;
                    _position = _coverController.CurrentCoverPosition;
                    CurrentRootState = CharacterRootState.Cover;
                    CurrentSubState = _coverController.AttachmentState == CoverAttachmentState.HighCover
                        ? CharacterSubState.HighCoverAttached
                        : CharacterSubState.LowCoverAttached;
                    if (_coverController.AttachmentState == CoverAttachmentState.LowCover)
                    {
                        // Preserve Prone behind low cover (allows Prone Combat First Aid behind cover per GDO Sec 3)
                        if (CurrentStance != MovementStance.Prone)
                        {
                            CurrentStance = MovementStance.Crouching;
                        }
                    }
                    else
                    {
                        CurrentStance = CheckOverheadClearanceForHeight(locoCfg.CapsuleHeight)
                            ? MovementStance.Standing
                            : (CheckOverheadClearanceForHeight(locoCfg.CapsuleCrouchHeight) ? MovementStance.Crouching : MovementStance.Prone);
                    }
                    UpdateCapsuleDimensionsForCurrentStance(locoCfg, deltaTime, snapImmediately: false);
                    return;
                }
            }

            // Compute move intent first so Sprint/Jump auto-rise out of Prone can be evaluated cleanly
            Vector3 moveDir = ComputePlanarMoveDirection(input.MoveAxis, input.CameraForwardPlanar, out float analogMagnitude);

            // Top-Down Edge Mount (Approach elevated walkable edge + Hold Control -> climb down into LedgeHang)
            if (CurrentStance != MovementStance.Prone
                && input.ControlHeld
                && !_ignoreControlUntilReleased
                && _isGrounded
                && _pipeRegrabCooldownRemaining <= 0f)
            {
                if (capabilityContext.HasCapability(MechanicalCapabilityFlags.VerticalTraversal))
                {
                    if (TryEngageTopEdgeLedgeMount(in input, in capabilityContext, locoCfg))
                    {
                        // CRITICAL INPUT LATCH SAFETY: consume active Control hold so character stays safely hanging
                        // on the top ledge and does NOT immediately drop until Control is released and re-pressed!
                        _ignoreControlUntilReleased = true;
                        _controlPressPendingOnLedge = false;
                        _controlHoldDuration = 0f;
                        _spaceDeferredForHoldCheck = false;
                        return;
                    }
                }
                else if (capabilityContext.IsLimping && _position.y >= 0.8f)
                {
                    // GDO Section 3: Lower Limb injury blocks top-edge ledge mounting
                    _blockedActionStaggerTimer = 0.35f;
                }
            }

            // Hold Space (>= spaceClimbHoldThresholdSec): Climb High Walls / Containers / Roofs OR Attach to Pipes
            if (CurrentStance != MovementStance.Prone
                && input.SpaceHeld
                && _spaceHoldDuration >= locoCfg.SpaceClimbHoldThresholdSec
                && _pipeRegrabCooldownRemaining <= 0f
                && capabilityContext.HasCapability(MechanicalCapabilityFlags.VerticalTraversal))
            {
                if (TryEngageSpaceHoldPipeOrWall(in input, in capabilityContext, locoCfg))
                {
                    _spaceDeferredForHoldCheck = false;
                    return;
                }
            }

            // Explicit interact press (E) for ledges/pipes/anchors near climbable volumes
            if (CurrentStance != MovementStance.Prone
                && input.TraversalInteractPressed
                && _pipeRegrabCooldownRemaining <= 0f
                && capabilityContext.HasCapability(MechanicalCapabilityFlags.VerticalTraversal)
                && _environmentRegistry.HasNearbyClimbableVolume(_position, locoCfg.TraversalProbeRadius))
            {
                TraversalProbesExecutedLastTick++;
                if (_environmentRegistry.TryFindBestAnchor(
                    _position,
                    _rotation * Vector3.forward,
                    locoCfg.TraversalProbeRadius,
                    locoCfg.MaxGrabReachDistance,
                    allowCoopOnlyAnchors: false,
                    out TraversalAnchorDescriptor anchor)
                    && _traversalController.TryBeginTraversalAt(in anchor, _position, in capabilityContext))
                {
                    EnterTraversalFromCurrentAnchor(input.SpaceHeld);
                    return;
                }
            }

            // Spacebar Tap vs Hold disambiguation for Grounded Tactical Jump (strictly gated by Lower Limb injury lock)
            bool triggerJump = false;
            if (_spaceDeferredForHoldCheck)
            {
                if (spaceReleased || !input.SpaceHeld)
                {
                    _spaceDeferredForHoldCheck = false;
                    triggerJump = true;
                }
                else if (_spaceHoldDuration >= locoCfg.SpaceClimbHoldThresholdSec)
                {
                    _spaceDeferredForHoldCheck = false;
                    // Hold threshold reached without latching a wall/pipe -> execute jump cleanly
                    triggerJump = true;
                }
            }
            else if (freshSpaceDown && _isGrounded)
            {
                if (CurrentStance != MovementStance.Prone
                    && input.SpaceHeld
                    && _pipeRegrabCooldownRemaining <= 0f
                    && capabilityContext.HasCapability(MechanicalCapabilityFlags.VerticalTraversal)
                    && HasImmediateSpaceHoldClimbTarget(in input, locoCfg))
                {
                    // Standing directly against a climbable wall or vertical pipe: wait up to SpaceClimbHoldThresholdSec
                    // to disambiguate Tap (Jump) vs Hold (Climb/Pipe Attach)
                    _spaceDeferredForHoldCheck = true;
                }
                else
                {
                    // Open space or single-frame tap: zero-latency immediate tactical jump
                    triggerJump = true;
                }
            }

            // Resolve requested stance with mandatory overhead ceiling clearance check before rising
            MovementStance requestedStance = input.RequestedStance;
            bool sprintRequestsRise = CurrentStance == MovementStance.Prone
                && input.SprintHeld
                && analogMagnitude > 0.2f
                && capabilityContext.HasCapability(MechanicalCapabilityFlags.Sprint);
            bool jumpRequestsRise = CurrentStance == MovementStance.Prone
                && triggerJump
                && capabilityContext.HasCapability(MechanicalCapabilityFlags.ObstacleJump);

            if (sprintRequestsRise || jumpRequestsRise)
            {
                requestedStance = MovementStance.Standing;
            }

            CurrentStance = ResolveGroundedStanceWithOverheadCheck(CurrentStance, requestedStance, locoCfg);
            UpdateCapsuleDimensionsForCurrentStance(locoCfg, deltaTime, snapImmediately: false);

            // If ceiling blocked rising out of Prone, disallow jump/vault so head never clips overhead geometry
            if (CurrentStance == MovementStance.Prone)
            {
                triggerJump = false;
            }

            if (triggerJump && _isGrounded)
            {
                if (capabilityContext.HasCapability(MechanicalCapabilityFlags.ObstacleJump))
                {
                    // Check for waist-high Low Obstacle Vault on Space tap (GDO Section 2.1)
                    if (_probeBackend != null
                        && _traversalController is TacticalParkourTraversalController vaultCtrl
                        && _probeBackend.TryDetectHighWallMantle(
                            _position,
                            ResolveClimbProbeForward(in input),
                            locoCfg.CapsuleRadius,
                            locoCfg.CapsuleHeight,
                            locoCfg.CapsuleCrouchHeight,
                            locoCfg.CapsuleSkinWidth,
                            locoCfg.MinHighWallClimbHeight,
                            locoCfg.LowObstacleMaxVaultHeight,
                            locoCfg.HighWallForwardProbeDistance,
                            locoCfg.HighWallLandingForwardInset,
                            out HighWallMantleCandidate lowObs)
                        && lowObs.ClimbHeightMeters <= locoCfg.LowObstacleMaxVaultHeight
                        && vaultCtrl.TryBeginLowObstacleVault(in lowObs, _position, in capabilityContext))
                    {
                        EnterTraversalFromCurrentAnchor(mountedViaSpaceHold: false);
                        return;
                    }

                    _isGrounded = false;
                    _airLaunchHorizontalSpeed = new Vector3(_velocity.x, 0f, _velocity.z).magnitude;
                    _velocity.y = locoCfg.ObstacleJumpVelocity;
                    _airbornePeakY = _position.y;
                    _airborneEdgeStuckTimer = 0f;
                    _lastAirborneWallNormal = Vector3.zero;
                    CurrentRootState = CharacterRootState.Airborne;
                    CurrentSubState = CharacterSubState.ObstacleJump;
                    NormalizedActionProgress = 0f;
                    return;
                }
                else if (capabilityContext.IsLimping)
                {
                    // GDO Section 3: Grounded stagger/refusal visual reaction when jump/climb attempted with Lower Limb injury
                    _blockedActionStaggerTimer = 0.35f;
                }
            }
            else if ((input.SpaceHeld && _spaceHoldDuration >= locoCfg.SpaceClimbHoldThresholdSec || input.TraversalInteractPressed)
                && !capabilityContext.HasCapability(MechanicalCapabilityFlags.VerticalTraversal)
                && capabilityContext.IsLimping)
            {
                _blockedActionStaggerTimer = 0.35f;
            }

            bool wantsSprint = input.SprintHeld
                && analogMagnitude > 0.2f
                && CurrentStance == MovementStance.Standing
                && capabilityContext.HasCapability(MechanicalCapabilityFlags.Sprint);

            bool wantsStealth = CurrentStance == MovementStance.Crouching
                || CurrentStance == MovementStance.Prone
                || input.SlowWalkHeld;

            float targetSpeed;
            if (analogMagnitude <= 0.02f)
            {
                CurrentGait = LocomotionGait.Idle;
                targetSpeed = 0f;
            }
            else if (wantsSprint)
            {
                CurrentGait = LocomotionGait.Sprint;
                targetSpeed = locoCfg.StandingSprintSpeed * Mathf.Clamp01(capabilityContext.MoveSpeedMultiplier);
            }
            else if (wantsStealth)
            {
                CurrentGait = LocomotionGait.SlowStealth;
                if (CurrentStance == MovementStance.Prone)
                {
                    // GDO Section 2.2 & 3: Prone crawl speed uses ProneSpeedMultiplier (allows injured-leg crawling behind cover; slows with injured arms)
                    targetSpeed = locoCfg.ProneCrawlSpeed * analogMagnitude * Mathf.Clamp01(capabilityContext.ProneSpeedMultiplier);
                }
                else
                {
                    // GDO Section 2.2: Stealth mobility scales smoothly with analog input speed
                    targetSpeed = Mathf.Lerp(locoCfg.StealthMinSpeed, locoCfg.StealthMaxSpeed, analogMagnitude) * Mathf.Clamp01(capabilityContext.MoveSpeedMultiplier);
                }
            }
            else
            {
                CurrentGait = LocomotionGait.Walk;
                targetSpeed = locoCfg.StandingWalkSpeed * analogMagnitude * Mathf.Clamp01(capabilityContext.MoveSpeedMultiplier);
            }

            // Battlefield-grade snappy ground acceleration, braking & counter-strafe direction reversal boost
            Vector3 currentPlanarVel = new Vector3(_velocity.x, 0f, _velocity.z);
            Vector3 targetPlanarVel = moveDir * targetSpeed;
            float currentSpeed = currentPlanarVel.magnitude;

            float accel;
            if (targetPlanarVel.sqrMagnitude <= 0.0001f)
            {
                accel = locoCfg.DecelerationRate;
            }
            else if (currentSpeed > 0.2f && Vector3.Dot(currentPlanarVel / currentSpeed, moveDir) < 0.5f)
            {
                // Sharp pivot or counter-strafe (A -> D / W -> S): apply DirectionChangeBoost for crisp turnaround
                float boost = Mathf.Max(1f, locoCfg.DirectionChangeBoost);
                accel = Mathf.Max(locoCfg.AccelerationRate, locoCfg.DecelerationRate) * boost;
            }
            else
            {
                accel = targetPlanarVel.sqrMagnitude >= currentPlanarVel.sqrMagnitude
                    ? locoCfg.AccelerationRate
                    : locoCfg.DecelerationRate;
            }

            Vector3 nextPlanarVel = Vector3.MoveTowards(currentPlanarVel, targetPlanarVel, accel * deltaTime);
            _velocity = new Vector3(nextPlanarVel.x, 0f, nextPlanarVel.z);

            // Deterministic swept capsule collision resolution using live stance-resized capsule height (fits under low barriers in Prone!)
            float activeHeight = _currentCapsuleHeight;

            if (_probeBackend != null)
            {
                SweptCapsuleMoveResult moveRes = _probeBackend.MoveAndSlideCapsule(
                    _position,
                    _velocity * deltaTime,
                    _velocity,
                    locoCfg.CapsuleRadius,
                    activeHeight,
                    locoCfg.CapsuleSkinWidth,
                    locoCfg.MaxCollisionSlideIterations,
                    locoCfg.MaxSlopeAngleDegrees);

                _position = moveRes.FinalPosition;
                _velocity = new Vector3(moveRes.ResultingVelocity.x, 0f, moveRes.ResultingVelocity.z);
            }
            else
            {
                _position += _velocity * deltaTime;
            }

            // Camera-relative tactical orientation (faces aim vector in OTS tactical stance, or move dir when sprinting)
            Vector3 desiredFacing = Vector3.zero;
            if (input.OrientTowardAim && CurrentGait != LocomotionGait.Sprint)
            {
                Vector3 camFwd = new Vector3(input.CameraForwardPlanar.x, 0f, input.CameraForwardPlanar.z);
                if (camFwd.sqrMagnitude > 0.001f)
                {
                    desiredFacing = camFwd.normalized;
                }
            }
            else if (_velocity.sqrMagnitude > 0.01f)
            {
                desiredFacing = new Vector3(_velocity.x, 0f, _velocity.z).normalized;
            }

            if (desiredFacing.sqrMagnitude > 0.001f)
            {
                Quaternion targetRot = Quaternion.LookRotation(desiredFacing, Vector3.up);
                _rotation = Quaternion.RotateTowards(_rotation, targetRot, locoCfg.TurnSpeedDegreesPerSecond * deltaTime);
            }

            // Ground validation & gentle snap when physics backend is attached
            if (_probeBackend != null)
            {
                float groundCheckDist = Mathf.Max(0.45f, locoCfg.MaxStepOffsetMeters + 0.2f);
                if (_probeBackend.CheckGround(_position + Vector3.up * 0.25f, groundCheckDist, out Vector3 groundPt, out _, out SurfaceAcousticType surface))
                {
                    _position.y = groundPt.y;
                    CurrentGroundSurface = surface;
                    _isGrounded = true;
                }
                else
                {
                    _isGrounded = false;
                    _airLaunchHorizontalSpeed = new Vector3(_velocity.x, 0f, _velocity.z).magnitude;
                    _airbornePeakY = _position.y;
                    _airborneEdgeStuckTimer = 0f;
                    _lastAirborneWallNormal = Vector3.zero;
                    CurrentRootState = CharacterRootState.Airborne;
                    CurrentSubState = CharacterSubState.Falling;
                    return;
                }
            }

            // Update deterministic Grounded HSM sub-state
            float horizontalSpeed = new Vector3(_velocity.x, 0f, _velocity.z).magnitude;
            if (CurrentStance == MovementStance.Prone)
            {
                CurrentSubState = CharacterSubState.StealthProneCrawl;
                if (horizontalSpeed <= 0.05f)
                {
                    CurrentGait = LocomotionGait.Idle;
                }
            }
            else if (horizontalSpeed <= 0.05f)
            {
                CurrentSubState = CharacterSubState.Idle;
                CurrentGait = LocomotionGait.Idle;
            }
            else if (capabilityContext.IsLimping)
            {
                CurrentSubState = CharacterSubState.LimpingMove;
            }
            else if (CurrentGait == LocomotionGait.Sprint)
            {
                CurrentSubState = CharacterSubState.Sprint;
            }
            else if (CurrentGait == LocomotionGait.SlowStealth)
            {
                CurrentSubState = CharacterSubState.StealthMove;
            }
            else
            {
                CurrentSubState = CharacterSubState.StandardWalk;
            }

            NormalizedActionProgress = 0f;

            // Evaluate & emit GDO Section 2.2 grounded movement acoustic profile
            EmitGroundedMovementNoise(analogMagnitude, horizontalSpeed, deltaTime, locoCfg, acCfg, in capabilityContext);
        }

        private void TickAirborneRootState(
            in LocomotionInputSnapshot input,
            in CharacterCapabilityContext capabilityContext,
            float deltaTime)
        {
            LocomotionAndTraversalConfig locoCfg = _configProvider.Current.LocomotionAndTraversal;

            // Active mid-air directional steering & counter-strafing (clamped to realistic tactical jump speed)
            Vector3 airWishDir = ComputePlanarMoveDirection(input.MoveAxis, input.CameraForwardPlanar, out float airInputMag);
            Vector3 planarVel = new Vector3(_velocity.x, 0f, _velocity.z);
            float baseAirCap = locoCfg.StandingWalkSpeed * Mathf.Max(0.5f, locoCfg.AirMaxHorizontalSpeedMultiplier);
            float maxAirSpeed = Mathf.Max(_airLaunchHorizontalSpeed, baseAirCap) * Mathf.Clamp01(capabilityContext.MoveSpeedMultiplier);

            if (airInputMag > 0.02f)
            {
                Vector3 desiredAirVel = airWishDir * (maxAirSpeed * airInputMag);
                float airAccel = Mathf.Max(1f, locoCfg.AirControlAcceleration);
                planarVel = Vector3.MoveTowards(planarVel, desiredAirVel, airAccel * deltaTime);
            }
            else if (locoCfg.AirDrag > 0f)
            {
                planarVel = Vector3.MoveTowards(planarVel, Vector3.zero, locoCfg.AirDrag * deltaTime);
            }

            float effectiveGravity = locoCfg.Gravity * Mathf.Max(0.25f, locoCfg.GravityScale);
            float nextVelY = _velocity.y + effectiveGravity * deltaTime;
            _velocity = new Vector3(planarVel.x, nextVelY, planarVel.z);

            // Execute full swept capsule collision mid-air so air-steering into a wall slides cleanly with ZERO clipping
            float prevY = _position.y;
            float minWalkableY = Mathf.Cos(Mathf.Clamp(locoCfg.MaxSlopeAngleDegrees, 5f, 85f) * (Mathf.PI / 180f));
            bool landed = false;
            float landingY = 0f;
            Vector3 edgeWallNormal = Vector3.zero;
            if (_probeBackend != null)
            {
                SweptCapsuleMoveResult airMove = _probeBackend.MoveAndSlideCapsule(
                    _position,
                    _velocity * deltaTime,
                    _velocity,
                    locoCfg.CapsuleRadius,
                    locoCfg.CapsuleHeight,
                    locoCfg.CapsuleSkinWidth,
                    locoCfg.MaxCollisionSlideIterations,
                    locoCfg.MaxSlopeAngleDegrees);

                _position = airMove.FinalPosition;
                _velocity = airMove.ResultingVelocity;
                if (airMove.HitWall && airMove.LastWallNormal.sqrMagnitude > 0.001f)
                {
                    edgeWallNormal = airMove.LastWallNormal;
                    _lastAirborneWallNormal = edgeWallNormal;
                }

                if (airMove.HitGround && _velocity.y <= 0.05f)
                {
                    landed = true;
                    landingY = _position.y;
                    CurrentGroundSurface = airMove.GroundSurface;
                }
                else if (_velocity.y <= 0f
                    && _probeBackend.CheckGround(_position + Vector3.up * 0.25f, 0.35f, out Vector3 groundPt, out Vector3 groundNormal, out SurfaceAcousticType surface)
                    && groundNormal.y >= minWalkableY)
                {
                    landed = true;
                    landingY = groundPt.y;
                    CurrentGroundSurface = surface;
                }

                // Anti-stuck Airborne/Falling failsafe: if capsule wedges on an unwalkable 90-degree block edge
                // with near-zero vertical displacement for >= 0.15s, snap to valid support or slide cleanly off the edge!
                if (!landed && _velocity.y <= 0.05f && Mathf.Abs(_position.y - prevY) < 0.008f)
                {
                    _airborneEdgeStuckTimer += deltaTime;
                    if (_airborneEdgeStuckTimer >= 0.15f)
                    {
                        if (_probeBackend.CheckGround(_position + Vector3.up * 0.30f, 0.55f, out Vector3 recoverPt, out Vector3 recoverNormal, out SurfaceAcousticType recoverSurface)
                            && recoverNormal.y >= minWalkableY)
                        {
                            landed = true;
                            landingY = recoverPt.y;
                            CurrentGroundSurface = recoverSurface;
                        }
                        else
                        {
                            Vector3 pushDir = edgeWallNormal.sqrMagnitude > 0.001f
                                ? edgeWallNormal
                                : (_lastAirborneWallNormal.sqrMagnitude > 0.001f
                                    ? _lastAirborneWallNormal
                                    : (_rotation * Vector3.forward));
                            pushDir.y = 0f;
                            if (pushDir.sqrMagnitude <= 0.001f)
                            {
                                pushDir = Vector3.forward;
                            }
                            pushDir.Normalize();

                            _position += pushDir * 0.18f;
                            _velocity = new Vector3(pushDir.x * 2.5f, Mathf.Min(_velocity.y, -2.5f), pushDir.z * 2.5f);
                            EdgeSlideOffResolutionsCount++;
                        }

                        _airborneEdgeStuckTimer = 0f;
                    }
                }
                else
                {
                    _airborneEdgeStuckTimer = 0f;
                }
            }
            else
            {
                _position += _velocity * deltaTime;
                if (_position.y <= 0f && _velocity.y <= 0f)
                {
                    landed = true;
                    landingY = 0f;
                }
            }

            if (_position.y > _airbornePeakY)
            {
                _airbornePeakY = _position.y;
            }

            // Maintain OTS facing mid-air
            if (input.OrientTowardAim)
            {
                Vector3 camFwd = new Vector3(input.CameraForwardPlanar.x, 0f, input.CameraForwardPlanar.z);
                if (camFwd.sqrMagnitude > 0.001f)
                {
                    Quaternion targetRot = Quaternion.LookRotation(camFwd.normalized, Vector3.up);
                    _rotation = Quaternion.RotateTowards(_rotation, targetRot, locoCfg.TurnSpeedDegreesPerSecond * deltaTime);
                }
            }

            CurrentSubState = _velocity.y > 0f ? CharacterSubState.ObstacleJump : CharacterSubState.Falling;

            // Airborne Hold-Space Pipe Grab (overhead ceiling pipes & vertical pipes) & High-Wall Mantle
            // Skipped completely while BypassLedgeCatch is active (Hold Control full bypass drop to ground!)
            if (!landed
                && !_bypassLedgeCatch
                && _pipeRegrabCooldownRemaining <= 0f
                && capabilityContext.HasCapability(MechanicalCapabilityFlags.VerticalTraversal))
            {
                if (input.SpaceHeld && TryEngageSpaceHoldPipeOrWall(in input, in capabilityContext, locoCfg))
                {
                    // Residual upward jump velocity is smoothly cancelled inside EnterTraversalFromCurrentAnchor
                    return;
                }

                // Selective airborne ledge/anchor probe near climbable volumes
                if (_environmentRegistry.HasNearbyClimbableVolume(_position, locoCfg.TraversalProbeRadius))
                {
                    TraversalProbesExecutedLastTick++;
                    if ((input.TraversalInteractPressed || input.SpaceHeld || _velocity.y <= 0.5f)
                        && _environmentRegistry.TryFindBestAnchor(
                            _position,
                            _rotation * Vector3.forward,
                            locoCfg.TraversalProbeRadius,
                            locoCfg.MaxGrabReachDistance,
                            allowCoopOnlyAnchors: false,
                            out TraversalAnchorDescriptor anchor)
                        && _traversalController.TryBeginTraversalAt(in anchor, _position, in capabilityContext))
                    {
                        EnterTraversalFromCurrentAnchor(input.SpaceHeld);
                        return;
                    }
                }
            }

            if (landed)
            {
                _position.y = landingY;
                float fallHeight = _airbornePeakY - landingY;
                _velocity.y = 0f;
                _isGrounded = true;
                _bypassLedgeCatch = false;
                _airborneEdgeStuckTimer = 0f;
                _lastAirborneWallNormal = Vector3.zero;
                CurrentRootState = CharacterRootState.Grounded;
                CurrentSubState = CharacterSubState.Idle;

                // GDO Section 4.1: Emit landing acoustic impulse proportional to fall height
                if (fallHeight >= 0.8f)
                {
                    AcousticPropagationConfig acCfg = _configProvider.Current.AcousticPropagation;
                    float heightFactor = Mathf.Clamp(fallHeight / 3.0f, 0.35f, 1.5f);
                    float landingNoiseRadius = acCfg.TraversalDynamicJumpNoiseRadius * heightFactor;
                    LastEmittedAcousticProfile = MovementAcousticProfile.TraversalDynamic;
                    LastEmittedNoiseRadius = landingNoiseRadius;
                    _onEmitNoise?.Invoke(new CharacterNoiseEmission(
                        AuthorityEntityId,
                        _position,
                        MovementAcousticProfile.TraversalDynamic,
                        AcousticImpulseCategory.Traversal,
                        CurrentGroundSurface,
                        landingNoiseRadius,
                        Mathf.Clamp01(heightFactor)));
                }

                // GDO Section 3: High falls apply discrete Lower Limb trauma!
                if (fallHeight >= locoCfg.MinFallHeightForLegInjuryMeters)
                {
                    _onFallTraumaDetected?.Invoke(fallHeight, _position);
                }
            }
        }

        private void TickCoverRootState(
            in LocomotionInputSnapshot input,
            in CharacterCapabilityContext capabilityContext,
            bool freshSpaceDown,
            float deltaTime)
        {
            LocomotionAndTraversalConfig locoCfg = _configProvider.Current.LocomotionAndTraversal;
            AcousticPropagationConfig acCfg = _configProvider.Current.AcousticPropagation;

            if (input.CoverTogglePressed)
            {
                _coverController.DetachCover();
                CurrentRootState = CharacterRootState.Grounded;
                CurrentSubState = CharacterSubState.Idle;
                NormalizedActionProgress = 0f;
                return;
            }

            // Evaluate 3D camera-directed Cover-to-Cover highlight while attached to cover (zero allocations)
            if (!_coverController.IsTransitioningBetweenCover)
            {
                Vector3 camLook3D = (Mathf.Abs(_aimYawDegrees) > 0.001f || Mathf.Abs(_aimPitchDegrees) > 0.001f)
                    ? Quaternion.Euler(_aimPitchDegrees, _aimYawDegrees, 0f) * Vector3.forward
                    : (input.CameraForwardPlanar.sqrMagnitude > 0.001f ? input.CameraForwardPlanar.normalized : (_rotation * Vector3.forward));
                Vector3 camEyeOrigin = _position + Vector3.up * Mathf.Clamp(_currentCapsuleHeight, 0.65f, 1.55f);
                _coverController.UpdateCameraCoverTarget(camEyeOrigin, camLook3D);
            }

            // Camera-directed automatic Cover-to-Cover transition on [Space] or [V] (respects Lower Limb injury speed cap!)
            if (!_coverController.IsTransitioningBetweenCover && (freshSpaceDown || input.CoverTransitionPressed))
            {
                TraversalProbesExecutedLastTick++;
                bool startedCameraTransfer = _coverController.TryBeginCameraDirectedCoverTransition(capabilityContext.MoveSpeedMultiplier);
                if (!startedCameraTransfer && input.CoverTransitionPressed)
                {
                    Vector3 desiredDir = ComputePlanarMoveDirection(input.MoveAxis, input.CameraForwardPlanar, out float mag);
                    if (mag > 0.1f)
                    {
                        _coverController.TryBeginAdjacentCoverTransition(desiredDir);
                    }
                }
            }

            if (!_coverController.IsTransitioningBetweenCover)
            {
                _coverController.TrySetLean(input.RequestedLean, capabilityContext.AllowedCapabilities);
            }

            // Smooth lateral A/D movement along cover & camera-directed transition execution
            Vector3 moveDir = ComputePlanarMoveDirection(input.MoveAxis, input.CameraForwardPlanar, out float moveMag);
            Vector3 prevPos = _position;
            _coverController.TickCover(
                deltaTime,
                moveDir * moveMag,
                capabilityContext.MoveSpeedMultiplier,
                out Vector3 desiredPos,
                out bool emittedTransitionNoise);

            _position = desiredPos;
            Vector3 frameDisplacement = desiredPos - prevPos;
            _velocity = deltaTime > 0.0001f ? frameDisplacement / deltaTime : Vector3.zero;
            float planarSpeed = new Vector3(_velocity.x, 0f, _velocity.z).magnitude;
            CurrentGait = planarSpeed > 0.08f ? LocomotionGait.SlowStealth : LocomotionGait.Idle;

            // Emit proportional acoustic noise during Cover-to-Cover transitions or lateral cover movement (GDO Section 2.2)
            if (emittedTransitionNoise)
            {
                float c2cNoise = locoCfg.CoverToCoverNoiseRadius > 0.1f ? locoCfg.CoverToCoverNoiseRadius : acCfg.StealthMaxNoiseRadius;
                LastEmittedAcousticProfile = MovementAcousticProfile.StealthMinimal;
                LastEmittedNoiseRadius = c2cNoise;
                _onEmitNoise?.Invoke(new CharacterNoiseEmission(
                    AuthorityEntityId,
                    _position,
                    MovementAcousticProfile.StealthMinimal,
                    AcousticImpulseCategory.Footstep,
                    CurrentGroundSurface,
                    c2cNoise,
                    1f));
            }
            else if (!_coverController.IsTransitioningBetweenCover && _coverController.CurrentLateralSpeed > 0.08f)
            {
                EmitGroundedMovementNoise(0.25f, _coverController.CurrentLateralSpeed, deltaTime, locoCfg, acCfg, in capabilityContext);
            }
            else if (!_coverController.IsTransitioningBetweenCover)
            {
                LastEmittedAcousticProfile = MovementAcousticProfile.Silent;
                LastEmittedNoiseRadius = 0f;
            }

            // Sync stance & compressed capsule height dynamically to exact local cover height (ZERO head protrusion!)
            if (!_coverController.IsTransitioningBetweenCover && _coverController.ActiveLean == LeanDirection.None)
            {
                if (_coverController.AttachmentState == CoverAttachmentState.LowCover && input.RequestedStance == MovementStance.Prone)
                {
                    CurrentStance = MovementStance.Prone;
                    UpdateCapsuleDimensionsForCurrentStance(locoCfg, deltaTime, snapImmediately: false);
                }
                else
                {
                    CurrentStance = _coverController.AttachmentState == CoverAttachmentState.HighCover
                        ? MovementStance.Standing
                        : MovementStance.Crouching;
                    _currentCapsuleHeight = _coverController.CurrentCompressedHeightMeters;
                    _currentCapsuleCenterY = _currentCapsuleHeight * 0.5f;
                }
            }
            else if (_coverController.IsTransitioningBetweenCover)
            {
                CurrentStance = MovementStance.Crouching;
                _currentCapsuleHeight = _coverController.CurrentCompressedHeightMeters;
                _currentCapsuleCenterY = _currentCapsuleHeight * 0.5f;
            }

            // Orient character cleanly: travel direction during CoverToCoverMove, aim during peek, or Left/Right along cover!
            Vector3 targetFacingDir = Vector3.zero;
            if (_coverController.IsTransitioningBetweenCover)
            {
                Vector3 travelFlat = new Vector3(frameDisplacement.x, 0f, frameDisplacement.z);
                if (travelFlat.sqrMagnitude > 0.00001f)
                {
                    targetFacingDir = travelFlat.normalized;
                }
            }
            else if (_coverController.ActiveLean != LeanDirection.None)
            {
                Vector3 aimFlat = new Vector3(input.CameraForwardPlanar.x, 0f, input.CameraForwardPlanar.z);
                targetFacingDir = aimFlat.sqrMagnitude > 0.001f ? aimFlat.normalized : -_coverController.CurrentCoverNormal;
            }
            else
            {
                // Flush against cover wall facing Left or Right along the cover tangent (preserved when idle!)
                Vector3 tan = _coverController.CurrentCoverTangent;
                Vector3 lateralDir = _coverController.CurrentCoverFacing == CoverFacingDirection.Right ? tan : -tan;
                targetFacingDir = (lateralDir * 0.90f + _coverController.CurrentCoverNormal * 0.43f).normalized;
            }

            if (targetFacingDir.sqrMagnitude > 0.001f)
            {
                Quaternion targetRot = Quaternion.LookRotation(targetFacingDir, Vector3.up);
                _rotation = Quaternion.RotateTowards(_rotation, targetRot, locoCfg.TurnSpeedDegreesPerSecond * deltaTime);
            }

            if (_coverController.IsTransitioningBetweenCover)
            {
                CurrentSubState = CharacterSubState.CoverToCoverMove;
                NormalizedActionProgress = _coverController.CoverTransitionProgress;
            }
            else if (_coverController.ActiveLean != LeanDirection.None)
            {
                CurrentSubState = CharacterSubState.CoverLeaning;
                NormalizedActionProgress = 0f;
            }
            else
            {
                CurrentSubState = _coverController.AttachmentState == CoverAttachmentState.HighCover
                    ? CharacterSubState.CoverHighStand
                    : CharacterSubState.CoverLowCrouch;
                NormalizedActionProgress = 0f;
            }
        }

        private void TickTraversalRootState(
            in LocomotionInputSnapshot input,
            in CharacterCapabilityContext capabilityContext,
            bool freshSpaceDown,
            bool freshControlDown,
            bool controlReleased,
            float deltaTime)
        {
            // Co-op boost sub-states are advanced externally by CoopBoostCoordinator
            if (CurrentSubState == CharacterSubState.CoopBoostLaunch
                || CurrentSubState == CharacterSubState.CoopBoostReceive
                || CurrentSubState == CharacterSubState.CoopBoostPrepare)
            {
                return;
            }

            LocomotionAndTraversalConfig locoCfg = _configProvider.Current.LocomotionAndTraversal;
            bool isAttachedToPipe = _traversalController.ActiveTraversalMode == TraversalMode.PipeClimb
                || _traversalController.ActiveTraversalMode == TraversalMode.HorizontalPipeHang;
            bool isHangingOnLedge = _traversalController.ActiveTraversalMode == TraversalMode.LedgeHang
                || _traversalController.ActiveTraversalMode == TraversalMode.LedgeShimmy;

            // Pipe-to-Ledge Jump (VerticalPipeClimb -> LedgeHang):
            // While climbing a vertical pipe, holding A/D + fresh Space leaps sideways onto an adjacent ledge!
            if (_traversalController.ActiveTraversalMode == TraversalMode.PipeClimb
                && freshSpaceDown
                && !_ignoreSpaceUntilReleasedOnPipe
                && _traversalController is TacticalParkourTraversalController pipeCtrl
                && pipeCtrl.TryExecuteVerticalPipeSpaceAction(input.MoveAxis, in capabilityContext))
            {
                _ignoreSpaceUntilReleasedOnPipe = input.SpaceHeld;
                CurrentSubState = _traversalController.ActiveTraversalSubState;
                return;
            }

            // Deterministic Control (Ctrl) Ledge Descent State Machine (Tap Control = 1-Tier Drop, Hold Control = Full Ground Bypass):
            bool triggerStandardDrop = false;
            bool triggerBypassDrop = false;

            if (isHangingOnLedge)
            {
                float holdThreshold = locoCfg.ControlDropHoldThresholdSec > 0.05f ? locoCfg.ControlDropHoldThresholdSec : 0.25f;

                if (freshControlDown && !_ignoreControlUntilReleased)
                {
                    if (input.ControlHeld)
                    {
                        // Start tracking Tap vs Hold while hanging on ledge
                        _controlPressPendingOnLedge = true;
                        _controlHoldDuration = deltaTime;
                    }
                    else
                    {
                        // Single-frame Control tap (ControlPressed without ControlHeld)
                        _controlPressPendingOnLedge = false;
                        if (TryExecuteTapControlSingleTierDrop(in capabilityContext))
                        {
                            return;
                        }
                        triggerStandardDrop = true;
                    }
                }
                else if (_controlPressPendingOnLedge)
                {
                    if (controlReleased || !input.ControlHeld)
                    {
                        // Released before hold threshold -> TAP CONTROL (single-tier drop & catch if lower ledge exists!)
                        _controlPressPendingOnLedge = false;
                        _controlHoldDuration = 0f;
                        if (TryExecuteTapControlSingleTierDrop(in capabilityContext))
                        {
                            return;
                        }
                        triggerStandardDrop = true;
                    }
                    else if (_controlHoldDuration >= holdThreshold)
                    {
                        // Held >= controlDropHoldThresholdSec -> HOLD CONTROL (full bypass drop straight to ground!)
                        _controlPressPendingOnLedge = false;
                        _ignoreControlUntilReleased = true;
                        triggerBypassDrop = true;
                    }
                }
            }
            else
            {
                _controlPressPendingOnLedge = false;
            }

            // Dismount Rules:
            // - On Pipes: Fresh Space press (when not leaping onto an adjacent ledge) OR Control (Ctrl) OR explicit drop releases immediately.
            // - On Ledges: Tap Control (no lower ledge below) OR Hold Control (full bypass drop) OR explicit drop releases into Airborne.
            bool dismountByFreshSpace = isAttachedToPipe && freshSpaceDown && !_ignoreSpaceUntilReleasedOnPipe;
            bool dismountPipeByControl = isAttachedToPipe && freshControlDown && !_ignoreControlUntilReleased;

            if (dismountByFreshSpace || dismountPipeByControl || triggerStandardDrop || triggerBypassDrop || input.DropFromTraversalPressed)
            {
                Vector3 releasePos = _position;
                if ((isAttachedToPipe || isHangingOnLedge) && _traversalController is TacticalParkourTraversalController concreteTraversal)
                {
                    releasePos = concreteTraversal.ComputePipeOrLedgeDismountPosition(_position);
                }

                _traversalController.AbortTraversal();
                _position = releasePos;
                _isGrounded = false;
                _airbornePeakY = _position.y;
                _airLaunchHorizontalSpeed = 0f;
                _velocity = Vector3.zero;
                _pipeRegrabCooldownRemaining = locoCfg.PipeRegrabCooldownSec;
                _ignoreSpaceUntilReleasedOnPipe = false;
                _controlPressPendingOnLedge = false;
                _bypassLedgeCatch = triggerBypassDrop;
                CurrentRootState = CharacterRootState.Airborne;
                CurrentSubState = CharacterSubState.Falling;
                NormalizedActionProgress = 0f;
                return;
            }

            // Fresh Space press while in LedgeHang -> Priority 1 (Horizontal A/D+Space) -> Priority 2 (Backward S+Space)
            // -> Priority 3A (Upward Ledge Jump) vs Priority 3B (HighWallTopOut Mantle if Neutral/W and no upper ledge exists)
            if (isHangingOnLedge && freshSpaceDown && !_ignoreSpaceUntilReleasedOnPipe)
            {
                TraversalProbesExecutedLastTick++;
                if (_traversalController is TacticalParkourTraversalController ledgeCtrl
                    && ledgeCtrl.TryExecuteLedgeHangSpaceAction(input.MoveAxis, in capabilityContext))
                {
                    _ignoreSpaceUntilReleasedOnPipe = input.SpaceHeld;
                    CurrentSubState = _traversalController.ActiveTraversalSubState;
                    return;
                }
            }

            Vector3 updatedPos;
            bool completedTraversal;
            if (_traversalController is TacticalParkourTraversalController parkourCtrl)
            {
                parkourCtrl.TickTraversal(
                    input.MoveAxis,
                    mantlePressed: input.TraversalInteractPressed,
                    sprintHeld: input.SprintHeld,
                    slowHeld: input.SlowWalkHeld,
                    in capabilityContext,
                    deltaTime,
                    out updatedPos,
                    out completedTraversal);
                _rotation = parkourCtrl.DesiredTraversalRotation;
            }
            else
            {
                _traversalController.TickTraversal(
                    input.MoveAxis,
                    mantlePressed: input.TraversalInteractPressed,
                    in capabilityContext,
                    deltaTime,
                    out updatedPos,
                    out completedTraversal);
            }

            _position = updatedPos;
            NormalizedActionProgress = _traversalController.NormalizedTraversalProgress;

            if (completedTraversal || !_traversalController.IsTraversing)
            {
                // Clean HighWallTopOut -> Grounded state & physics handoff: explicitly clear all residual traversal/ledge flags
                _traversalController.AbortTraversal();
                _isGrounded = true;
                _airbornePeakY = _position.y;
                _velocity = Vector3.zero;
                _ignoreSpaceUntilReleasedOnPipe = false;
                _controlPressPendingOnLedge = false;
                _bypassLedgeCatch = false;
                CurrentRootState = CharacterRootState.Grounded;
                CurrentSubState = CharacterSubState.Idle;
                NormalizedActionProgress = 0f;
            }
            else
            {
                CurrentSubState = _traversalController.ActiveTraversalSubState;
            }
        }

        private bool TryExecuteTapControlSingleTierDrop(in CharacterCapabilityContext capabilityContext)
        {
            TraversalProbesExecutedLastTick++;
            if (_traversalController is TacticalParkourTraversalController ledgeCtrl
                && ledgeCtrl.TryBeginDropToLowerLedge(in capabilityContext))
            {
                CurrentSubState = _traversalController.ActiveTraversalSubState;
                return true;
            }

            return false;
        }

        private bool TryEngageTopEdgeLedgeMount(
            in LocomotionInputSnapshot input,
            in CharacterCapabilityContext capabilityContext,
            LocomotionAndTraversalConfig locoCfg)
        {
            if (!(_traversalController is TacticalParkourTraversalController parkourCtrl))
            {
                return false;
            }

            TraversalProbesExecutedLastTick++;
            Vector3 approachDir = ResolveClimbProbeForward(in input);
            float forwardReach = locoCfg.TopEdgeMountForwardReach > 0.2f ? locoCfg.TopEdgeMountForwardReach : 1.15f;

            // 1. Registered perimeter ledge spline right beneath/at the walkable drop-off edge
            if (_environmentRegistry.TryFindTopEdgeLedgeMountTarget(
                _position,
                approachDir,
                forwardReach,
                out TraversalAnchorDescriptor topLedge,
                out Vector3 lipEntryPoint))
            {
                if (parkourCtrl.TryBeginTopEdgeMount(in topLedge, _position, lipEntryPoint, _rotation, in capabilityContext))
                {
                    EnterTraversalFromCurrentAnchor(mountedViaSpaceHold: false);
                    return true;
                }
            }

            // 2. Fallback auto-bind for climbable wall/container/roof drop-off lips with no explicit ledge anchor
            if (_probeBackend != null && _position.y >= 0.9f)
            {
                Vector3 edgeOutOrigin = _position + approachDir * forwardReach + Vector3.up * 0.25f;
                bool hasDropOff = !_probeBackend.CheckGround(edgeOutOrigin, 1.35f, out _, out _, out _);
                if (hasDropOff
                    && _probeBackend.ValidateGeometrySurface(
                        edgeOutOrigin + Vector3.down * 0.55f,
                        -approachDir,
                        forwardReach + 0.55f,
                        out Vector3 wallHitPt,
                        out Vector3 wallHitNormal))
                {
                    Vector3 flatN = new Vector3(wallHitNormal.x, 0f, wallHitNormal.z);
                    if (flatN.sqrMagnitude > 0.001f)
                    {
                        flatN.Normalize();
                        Vector3 lipPt = new Vector3(wallHitPt.x, _position.y, wallHitPt.z);
                        Vector3 rightTangent = Vector3.Cross(Vector3.up, -flatN).normalized;
                        var syntheticTopEdge = new TraversalAnchorDescriptor(
                            SimEntityId.Invalid,
                            TraversalMode.LedgeHang,
                            lipPt,
                            flatN,
                            _position.y,
                            requiresCoopBoost: false,
                            segmentStart: lipPt - rightTangent * 1.4f,
                            segmentEnd: lipPt + rightTangent * 1.4f,
                            mantleDestination: _position);

                        if (parkourCtrl.TryBeginTopEdgeMount(in syntheticTopEdge, _position, lipPt, _rotation, in capabilityContext))
                        {
                            EnterTraversalFromCurrentAnchor(mountedViaSpaceHold: false);
                            return true;
                        }
                    }
                }
            }

            return false;
        }

        private bool HasImmediateSpaceHoldClimbTarget(in LocomotionInputSnapshot input, LocomotionAndTraversalConfig locoCfg)
        {
            TraversalProbesExecutedLastTick++;
            if (_environmentRegistry.TryFindBestPipeAnchor(
                _position,
                locoCfg.VerticalPipeGrabRadius,
                locoCfg.OverheadPipeGrabReach,
                out _))
            {
                return true;
            }

            Vector3 probeForward = ResolveClimbProbeForward(in input);
            if (_probeBackend != null
                && _probeBackend.TryDetectHighWallMantle(
                    _position,
                    probeForward,
                    locoCfg.CapsuleRadius,
                    locoCfg.CapsuleHeight,
                    locoCfg.CapsuleCrouchHeight,
                    locoCfg.CapsuleSkinWidth,
                    locoCfg.HighWallLedgeMinHeight,
                    locoCfg.MaxHighWallClimbHeight,
                    locoCfg.HighWallForwardProbeDistance,
                    locoCfg.HighWallLandingForwardInset,
                    out _))
            {
                return true;
            }

            return _environmentRegistry.TryFindBestAnchor(
                _position,
                probeForward,
                locoCfg.TraversalProbeRadius,
                locoCfg.MaxGrabReachDistance,
                allowCoopOnlyAnchors: false,
                out TraversalAnchorDescriptor anchor)
                && (anchor.SupportedMode == TraversalMode.WallScale
                    || anchor.SupportedMode == TraversalMode.LedgeHang
                    || anchor.SupportedMode == TraversalMode.LedgeShimmy
                    || anchor.SupportedMode == TraversalMode.LedgeMantle);
        }

        private bool TryEngageSpaceHoldPipeOrWall(
            in LocomotionInputSnapshot input,
            in CharacterCapabilityContext capabilityContext,
            LocomotionAndTraversalConfig locoCfg)
        {
            TraversalProbesExecutedLastTick++;
            Vector3 probeForward = ResolveClimbProbeForward(in input);
            TacticalParkourTraversalController parkourCtrl = _traversalController as TacticalParkourTraversalController;

            // 1. Vertical or Overhead Horizontal Pipe Attachment
            if (_environmentRegistry.TryFindBestPipeAnchor(
                _position,
                locoCfg.VerticalPipeGrabRadius,
                locoCfg.OverheadPipeGrabReach,
                out TraversalAnchorDescriptor pipeAnchor))
            {
                bool attached = parkourCtrl != null
                    ? parkourCtrl.TryBeginTraversalAt(in pipeAnchor, _position, probeForward, in capabilityContext)
                    : _traversalController.TryBeginTraversalAt(in pipeAnchor, _position, in capabilityContext);
                if (attached)
                {
                    EnterTraversalFromCurrentAnchor(mountedViaSpaceHold: true);
                    return true;
                }
            }

            // 2. Registered Architectural Ledge (grab & hang in LedgeHang, never auto-mantle!)
            if (_environmentRegistry.TryFindBestAnchor(
                _position,
                probeForward,
                locoCfg.TraversalProbeRadius,
                locoCfg.MaxGrabReachDistance,
                allowCoopOnlyAnchors: false,
                out TraversalAnchorDescriptor ledgeAnchor)
                && (ledgeAnchor.SupportedMode == TraversalMode.LedgeHang || ledgeAnchor.SupportedMode == TraversalMode.LedgeShimmy))
            {
                bool attached = parkourCtrl != null
                    ? parkourCtrl.TryBeginTraversalAt(in ledgeAnchor, _position, probeForward, in capabilityContext)
                    : _traversalController.TryBeginTraversalAt(in ledgeAnchor, _position, in capabilityContext);
                if (attached)
                {
                    EnterTraversalFromCurrentAnchor(mountedViaSpaceHold: true);
                    return true;
                }
            }

            // 3. High Wall / Container / Roof Edge -> Grab & Hang in LedgeHang on Hold Space (NO auto-mantle!)
            if (_probeBackend != null
                && _probeBackend.TryDetectHighWallMantle(
                    _position,
                    probeForward,
                    locoCfg.CapsuleRadius,
                    locoCfg.CapsuleHeight,
                    locoCfg.CapsuleCrouchHeight,
                    locoCfg.CapsuleSkinWidth,
                    locoCfg.HighWallLedgeMinHeight,
                    locoCfg.MaxHighWallClimbHeight,
                    locoCfg.HighWallForwardProbeDistance,
                    locoCfg.HighWallLandingForwardInset,
                    out HighWallMantleCandidate highWallCandidate))
            {
                bool hung = parkourCtrl != null
                    ? parkourCtrl.TryBeginLedgeHangFromHighWall(in highWallCandidate, _position, in capabilityContext)
                    : _traversalController.TryBeginHighWallMantle(in highWallCandidate, _position, in capabilityContext);
                if (hung)
                {
                    EnterTraversalFromCurrentAnchor(mountedViaSpaceHold: true);
                    return true;
                }
            }

            // 4. Fallback to registered WallScale / LedgeMantle spatial anchor -> hang on top lip
            if (_environmentRegistry.TryFindBestAnchor(
                _position,
                probeForward,
                locoCfg.TraversalProbeRadius,
                locoCfg.MaxGrabReachDistance,
                allowCoopOnlyAnchors: false,
                out TraversalAnchorDescriptor wallAnchor)
                && (wallAnchor.SupportedMode == TraversalMode.WallScale || wallAnchor.SupportedMode == TraversalMode.LedgeMantle))
            {
                var hangOverride = new TraversalAnchorDescriptor(
                    wallAnchor.AnchorEntityId,
                    TraversalMode.LedgeHang,
                    wallAnchor.WorldPosition,
                    wallAnchor.SurfaceNormal,
                    wallAnchor.HeightMeters,
                    wallAnchor.RequiresCoopBoost,
                    wallAnchor.SegmentStart,
                    wallAnchor.SegmentEnd,
                    wallAnchor.MantleDestination);
                bool attached = parkourCtrl != null
                    ? parkourCtrl.TryBeginTraversalAt(in hangOverride, _position, probeForward, in capabilityContext)
                    : _traversalController.TryBeginTraversalAt(in hangOverride, _position, in capabilityContext);
                if (attached)
                {
                    EnterTraversalFromCurrentAnchor(mountedViaSpaceHold: true);
                    return true;
                }
            }

            return false;
        }

        private void EnterTraversalFromCurrentAnchor(bool mountedViaSpaceHold)
        {
            _velocity = Vector3.zero;
            _position = _traversalController.CurrentAnchorPosition;
            if (_traversalController is TacticalParkourTraversalController parkourCtrl)
            {
                _rotation = parkourCtrl.DesiredTraversalRotation;
            }
            _isGrounded = false;
            _spaceDeferredForHoldCheck = false;
            _ignoreSpaceUntilReleasedOnPipe = mountedViaSpaceHold;
            CurrentGait = LocomotionGait.Idle;
            CurrentRootState = CharacterRootState.Traversal;
            CurrentSubState = _traversalController.ActiveTraversalSubState;
            NormalizedActionProgress = _traversalController.NormalizedTraversalProgress;
        }

        private Vector3 ResolveClimbProbeForward(in LocomotionInputSnapshot input)
        {
            Vector3 moveDir = ComputePlanarMoveDirection(input.MoveAxis, input.CameraForwardPlanar, out float mag);
            if (mag > 0.15f)
            {
                return moveDir;
            }

            Vector3 camFwd = new Vector3(input.CameraForwardPlanar.x, 0f, input.CameraForwardPlanar.z);
            if (camFwd.sqrMagnitude > 0.001f)
            {
                return camFwd.normalized;
            }

            return _rotation * Vector3.forward;
        }

        private MovementStance ResolveGroundedStanceWithOverheadCheck(
            MovementStance currentStance,
            MovementStance requestedStance,
            LocomotionAndTraversalConfig locoCfg)
        {
            if (requestedStance == currentStance)
            {
                return currentStance;
            }

            // Dropping lower (Stand -> Crouch -> Prone) never increases collider height and is always permitted on ground
            if (requestedStance == MovementStance.Prone
                || (requestedStance == MovementStance.Crouching && currentStance == MovementStance.Standing))
            {
                return requestedStance;
            }

            // Rising upward requires verified overhead clearance so head/torso never clip into low barriers or ceilings
            float targetHeight = requestedStance == MovementStance.Standing
                ? locoCfg.CapsuleHeight
                : locoCfg.CapsuleCrouchHeight;

            if (CheckOverheadClearanceForHeight(targetHeight))
            {
                return requestedStance;
            }

            // If rising Prone -> Standing is blocked, fall back cleanly to Crouching if Crouch clearance exists
            if (currentStance == MovementStance.Prone
                && requestedStance == MovementStance.Standing
                && CheckOverheadClearanceForHeight(locoCfg.CapsuleCrouchHeight))
            {
                _stanceRiseBlockedNoticeTimer = 1.25f;
                return MovementStance.Crouching;
            }

            _stanceRiseBlockedNoticeTimer = 1.25f;
            return currentStance;
        }

        private void UpdateCapsuleDimensionsForCurrentStance(
            LocomotionAndTraversalConfig locoCfg,
            float deltaTime,
            bool snapImmediately)
        {
            float proneHeight = locoCfg.ProneCapsuleHeight > 0.25f ? locoCfg.ProneCapsuleHeight : 0.55f;
            float proneCenterY = locoCfg.ProneCapsuleCenterY > 0.1f ? locoCfg.ProneCapsuleCenterY : (proneHeight * 0.5f);
            float standHeight = locoCfg.CapsuleHeight > 0.5f ? locoCfg.CapsuleHeight : 1.8f;
            float crouchHeight = locoCfg.CapsuleCrouchHeight > 0.4f ? locoCfg.CapsuleCrouchHeight : 1.2f;

            float targetHeight;
            float targetCenterY;
            if (CurrentStance == MovementStance.Prone)
            {
                targetHeight = proneHeight;
                targetCenterY = proneCenterY;
            }
            else if (CurrentStance == MovementStance.Crouching)
            {
                targetHeight = crouchHeight;
                targetCenterY = crouchHeight * 0.5f;
            }
            else
            {
                targetHeight = standHeight;
                targetCenterY = standHeight * 0.5f;
            }

            if (snapImmediately || deltaTime <= 0f)
            {
                _currentCapsuleHeight = targetHeight;
                _currentCapsuleCenterY = targetCenterY;
                return;
            }

            float transitionDuration = Mathf.Max(0.05f,
                locoCfg.ProneStanceTransitionDurationSec > 0.01f
                    ? locoCfg.ProneStanceTransitionDurationSec
                    : locoCfg.StanceTransitionDurationSeconds);
            float heightSpan = Mathf.Max(0.5f, standHeight - proneHeight);
            float heightStep = (heightSpan / transitionDuration) * deltaTime;
            float centerStep = (heightSpan * 0.5f / transitionDuration) * deltaTime;

            _currentCapsuleHeight = Mathf.MoveTowards(_currentCapsuleHeight, targetHeight, heightStep);
            _currentCapsuleCenterY = Mathf.MoveTowards(_currentCapsuleCenterY, targetCenterY, centerStep);
        }

        private void EmitGroundedMovementNoise(
            float analogMagnitude,
            float horizontalSpeed,
            float deltaTime,
            LocomotionAndTraversalConfig locoCfg,
            AcousticPropagationConfig acCfg,
            in CharacterCapabilityContext capabilityContext)
        {
            if (CurrentGait == LocomotionGait.Idle || horizontalSpeed <= 0.05f)
            {
                _noiseEmissionTimer = 0f;
                LastEmittedAcousticProfile = MovementAcousticProfile.Silent;
                LastEmittedNoiseRadius = 0f;
                return;
            }

            MovementAcousticProfile profile;
            float baseRadius;
            float interval;

            if (CurrentGait == LocomotionGait.Sprint)
            {
                profile = MovementAcousticProfile.SprintVeryHigh;
                baseRadius = acCfg.StandingSprintNoiseRadius;
                interval = acCfg.SprintNoiseIntervalSeconds;
            }
            else if (CurrentGait == LocomotionGait.SlowStealth)
            {
                profile = MovementAcousticProfile.StealthMinimal;
                if (CurrentStance == MovementStance.Prone)
                {
                    float speedRatio = Mathf.Clamp01(horizontalSpeed / Mathf.Max(0.1f, locoCfg.ProneCrawlSpeed));
                    float minR = acCfg.ProneNoiseRadiusMin > 0.01f ? acCfg.ProneNoiseRadiusMin : 0.22f;
                    float maxR = acCfg.ProneNoiseRadiusMax > minR ? acCfg.ProneNoiseRadiusMax : acCfg.ProneCrawlNoiseRadius;
                    baseRadius = Mathf.Lerp(minR, maxR, speedRatio) * Mathf.Max(0.5f, capabilityContext.ProneNoiseMultiplier);
                }
                else
                {
                    float t = Mathf.Clamp01(analogMagnitude);
                    baseRadius = Mathf.Lerp(acCfg.StealthMinNoiseRadius, acCfg.StealthMaxNoiseRadius, t);
                }
                interval = acCfg.StealthNoiseIntervalSeconds;
            }
            else
            {
                profile = MovementAcousticProfile.StandardWalkMedium;
                baseRadius = acCfg.StandingWalkNoiseRadius;
                interval = acCfg.WalkNoiseIntervalSeconds;
            }

            LastEmittedAcousticProfile = profile;
            LastEmittedNoiseRadius = baseRadius;

            _noiseEmissionTimer += deltaTime;
            if (_noiseEmissionTimer >= Mathf.Max(0.05f, interval))
            {
                _noiseEmissionTimer = 0f;
                _onEmitNoise?.Invoke(new CharacterNoiseEmission(
                    AuthorityEntityId,
                    _position,
                    profile,
                    AcousticImpulseCategory.Footstep,
                    CurrentGroundSurface,
                    baseRadius,
                    1f));
            }
        }

        public TraversalReplicationState CaptureAuthoritativeState(uint tick)
        {
            CharacterAnimationFlags animFlags = CharacterAnimationFlags.None;
            if (CurrentSubState == CharacterSubState.LimpingMove) animFlags |= CharacterAnimationFlags.IsLimping;
            if (_blockedActionStaggerTimer > 0f) animFlags |= CharacterAnimationFlags.IsBlockedActionStagger;
            if (CurrentSubState == CharacterSubState.SelfBandaging) animFlags |= CharacterAnimationFlags.IsSelfBandaging;
            if (CurrentSubState == CharacterSubState.CoopAssistedBandaging) animFlags |= CharacterAnimationFlags.IsCoopAssistingFirstAid;

            return new TraversalReplicationState
            {
                EntityId = AuthorityEntityId,
                SequenceTick = tick,
                Position = _position,
                Rotation = _rotation,
                Velocity = _velocity,
                IkAnchorPosition = ActiveIkAnchorPosition,
                RootState = CurrentRootState,
                SubState = CurrentSubState,
                Stance = CurrentStance,
                Gait = CurrentGait,
                TraversalMode = _traversalController != null ? _traversalController.ActiveTraversalMode : TraversalMode.None,
                CoverState = _coverController != null ? _coverController.AttachmentState : CoverAttachmentState.None,
                AttachedCoverNodeId = _coverController != null ? _coverController.AttachedNodeId : CoverNodeId.Invalid,
                CoverFacing = _coverController != null ? _coverController.CurrentCoverFacing : CoverFacingDirection.Right,
                CompressedCoverHeightMeters = _coverController != null ? _coverController.CurrentCompressedHeightMeters : _currentCapsuleHeight,
                LeanDirection = _coverController != null ? _coverController.ActiveLean : LeanDirection.None,
                AimYawDegrees = _aimYawDegrees,
                AimPitchDegrees = _aimPitchDegrees,
                NormalizedActionProgress = NormalizedActionProgress,
                IsLimping = CurrentSubState == CharacterSubState.LimpingMove,
                BypassLedgeCatch = _bypassLedgeCatch,
                AnimationFlags = animFlags,
                CoopPartnerEntityId = _activeCoopPartnerId
            };
        }

        public void ApplyAuthoritativeState(in TraversalReplicationState state)
        {
            if (state.EntityId != AuthorityEntityId)
            {
                return;
            }

            _position = state.Position;
            _rotation = state.Rotation;
            CurrentRootState = state.RootState;
            CurrentSubState = state.SubState;
            CurrentStance = state.Stance;
            CurrentGait = state.Gait;
            _aimYawDegrees = state.AimYawDegrees;
            _aimPitchDegrees = state.AimPitchDegrees;
            NormalizedActionProgress = state.NormalizedActionProgress;
            _activeCoopPartnerId = state.CoopPartnerEntityId;
            _isGrounded = state.RootState == CharacterRootState.Grounded
                || state.RootState == CharacterRootState.Cover
                || state.RootState == CharacterRootState.FirstAid;
        }

        private void ReplicateIfChanged()
        {
            if (_authority == null || !_authority.HasStateAuthority)
            {
                return;
            }

            TraversalReplicationState snapshot = CaptureAuthoritativeState(_authority.CurrentSimulationTick);
            if (!_hasReplicatedOnce || !snapshot.Equals(_lastReplicatedState))
            {
                _hasReplicatedOnce = true;
                _lastReplicatedState = snapshot;
                _authority.Replicator?.ReplicateTraversal(in snapshot);
            }
        }

        private static Vector3 ComputePlanarMoveDirection(Vector2 moveAxis, Vector3 cameraForwardPlanar, out float analogMagnitude)
        {
            analogMagnitude = Mathf.Clamp01(moveAxis.magnitude);
            if (analogMagnitude <= 0.001f)
            {
                return Vector3.zero;
            }

            Vector3 forward = new Vector3(cameraForwardPlanar.x, 0f, cameraForwardPlanar.z);
            if (forward.sqrMagnitude <= 0.0001f)
            {
                forward = Vector3.forward;
            }
            else
            {
                forward.Normalize();
            }

            Vector3 right = Vector3.Cross(Vector3.up, forward).normalized;
            Vector3 dir = (forward * moveAxis.y) + (right * moveAxis.x);
            return dir.sqrMagnitude > 0.0001f ? dir.normalized : Vector3.zero;
        }
    }
}
