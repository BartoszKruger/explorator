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
        private float _noiseEmissionTimer;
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
        public bool IsGrounded => _isGrounded;
        public bool IsInSafeCover => CurrentRootState == CharacterRootState.Cover
            && _coverController != null
            && _coverController.AttachmentState != CoverAttachmentState.None
            && !_coverController.IsTransitioningBetweenCover;
        public float NormalizedActionProgress { get; private set; }
        public SurfaceAcousticType CurrentGroundSurface { get; private set; } = SurfaceAcousticType.Default;
        public MovementAcousticProfile LastEmittedAcousticProfile { get; private set; } = MovementAcousticProfile.Silent;
        public float LastEmittedNoiseRadius { get; private set; }
        public int TraversalProbesExecutedLastTick { get; private set; }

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

            // 1. Highest priority HSM override: Combat First Aid defenseless lock (GDO Section 3)
            if (capabilityContext.IsInFirstAid)
            {
                _velocity = Vector3.zero;
                CurrentGait = LocomotionGait.Idle;
                CurrentRootState = CharacterRootState.FirstAid;
                CurrentSubState = capabilityContext.ActiveFirstAidMode == FirstAidMode.CoopPartnerAssisted
                    ? CharacterSubState.CoopAssistedBandaging
                    : CharacterSubState.SelfBandaging;
                NormalizedActionProgress = capabilityContext.FirstAidNormalizedProgress;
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
                    TickTraversalRootState(in input, in capabilityContext, deltaTime);
                    break;

                case CharacterRootState.Cover:
                    TickCoverRootState(in input, in capabilityContext, deltaTime);
                    break;

                case CharacterRootState.Airborne:
                    TickAirborneRootState(in input, in capabilityContext, deltaTime);
                    break;

                default:
                    TickGroundedRootState(in input, in capabilityContext, deltaTime);
                    break;
            }

            ReplicateIfChanged();
        }

        private void TickGroundedRootState(
            in LocomotionInputSnapshot input,
            in CharacterCapabilityContext capabilityContext,
            float deltaTime)
        {
            LocomotionAndTraversalConfig locoCfg = _configProvider.Current.LocomotionAndTraversal;
            AcousticPropagationConfig acCfg = _configProvider.Current.AcousticPropagation;

            // Cover-seek transition (probing cover nodes ONLY when cover toggle is requested)
            if (input.CoverTogglePressed)
            {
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
                    CurrentStance = _coverController.AttachmentState == CoverAttachmentState.LowCover
                        ? MovementStance.Crouching
                        : MovementStance.Standing;
                    return;
                }
            }

            // Selective vertical traversal entry: probe ONLY when near a climbable volume & interact pressed
            if (input.TraversalInteractPressed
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
                    _velocity = Vector3.zero;
                    _position = _traversalController.CurrentAnchorPosition;
                    _isGrounded = false;
                    CurrentGait = LocomotionGait.Idle;
                    CurrentRootState = CharacterRootState.Traversal;
                    CurrentSubState = _traversalController.ActiveTraversalSubState;
                    return;
                }
            }

            // Obstacle jump — strictly gated by Lower Limb injury lock (NO double-jumps!)
            if (input.JumpPressed && _isGrounded && capabilityContext.HasCapability(MechanicalCapabilityFlags.ObstacleJump))
            {
                _isGrounded = false;
                _velocity.y = locoCfg.ObstacleJumpVelocity;
                _airbornePeakY = _position.y;
                CurrentRootState = CharacterRootState.Airborne;
                CurrentSubState = CharacterSubState.ObstacleJump;
                NormalizedActionProgress = 0f;
                return;
            }

            // Compute desired stance & gait strictly per GDO Section 2 & 3
            Vector3 moveDir = ComputePlanarMoveDirection(input.MoveAxis, input.CameraForwardPlanar, out float analogMagnitude);
            CurrentStance = input.RequestedStance;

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
                targetSpeed = locoCfg.StandingSprintSpeed;
            }
            else if (wantsStealth)
            {
                CurrentGait = LocomotionGait.SlowStealth;
                if (CurrentStance == MovementStance.Prone)
                {
                    targetSpeed = locoCfg.ProneCrawlSpeed * analogMagnitude;
                }
                else
                {
                    // GDO Section 2.2: Stealth mobility scales smoothly with analog input speed
                    targetSpeed = Mathf.Lerp(locoCfg.StealthMinSpeed, locoCfg.StealthMaxSpeed, analogMagnitude);
                }
            }
            else
            {
                CurrentGait = LocomotionGait.Walk;
                targetSpeed = locoCfg.StandingWalkSpeed * analogMagnitude;
            }

            // Apply Lower Limb injury speed penalty
            targetSpeed *= Mathf.Clamp01(capabilityContext.MoveSpeedMultiplier);

            // Weighty grounded inertia (acceleration / deceleration)
            Vector3 currentPlanarVel = new Vector3(_velocity.x, 0f, _velocity.z);
            Vector3 targetPlanarVel = moveDir * targetSpeed;
            float accel = targetPlanarVel.sqrMagnitude > currentPlanarVel.sqrMagnitude
                ? locoCfg.AccelerationRate
                : locoCfg.DecelerationRate;

            Vector3 nextPlanarVel = Vector3.MoveTowards(currentPlanarVel, targetPlanarVel, accel * deltaTime);
            _velocity = new Vector3(nextPlanarVel.x, 0f, nextPlanarVel.z);
            _position += _velocity * deltaTime;

            // Smooth weighty facing rotation
            if (nextPlanarVel.sqrMagnitude > 0.01f)
            {
                Quaternion targetRot = Quaternion.LookRotation(nextPlanarVel.normalized, Vector3.up);
                _rotation = Quaternion.RotateTowards(_rotation, targetRot, locoCfg.TurnSpeedDegreesPerSecond * deltaTime);
            }

            // Ground validation if physics backend is attached
            if (_probeBackend != null)
            {
                if (_probeBackend.CheckGround(_position + Vector3.up * 0.25f, 0.55f, out Vector3 groundPt, out _, out SurfaceAcousticType surface))
                {
                    _position.y = groundPt.y;
                    CurrentGroundSurface = surface;
                    _isGrounded = true;
                }
                else
                {
                    _isGrounded = false;
                    _airbornePeakY = _position.y;
                    CurrentRootState = CharacterRootState.Airborne;
                    CurrentSubState = CharacterSubState.Falling;
                    return;
                }
            }

            // Update deterministic Grounded HSM sub-state
            float horizontalSpeed = nextPlanarVel.magnitude;
            if (horizontalSpeed <= 0.05f)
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
            EmitGroundedMovementNoise(analogMagnitude, horizontalSpeed, deltaTime, acCfg);
        }

        private void TickAirborneRootState(
            in LocomotionInputSnapshot input,
            in CharacterCapabilityContext capabilityContext,
            float deltaTime)
        {
            LocomotionAndTraversalConfig locoCfg = _configProvider.Current.LocomotionAndTraversal;

            _velocity.y += locoCfg.Gravity * deltaTime;
            _position += _velocity * deltaTime;
            if (_position.y > _airbornePeakY)
            {
                _airbornePeakY = _position.y;
            }

            CurrentSubState = _velocity.y > 0f ? CharacterSubState.ObstacleJump : CharacterSubState.Falling;

            // Selective airborne traversal probe: automatically detect ledges / horizontal ceiling pipes while airborne
            if (capabilityContext.HasCapability(MechanicalCapabilityFlags.VerticalTraversal)
                && _environmentRegistry.HasNearbyClimbableVolume(_position, locoCfg.TraversalProbeRadius))
            {
                TraversalProbesExecutedLastTick++;
                if ((input.TraversalInteractPressed || input.JumpPressed || _velocity.y <= 0.5f)
                    && _environmentRegistry.TryFindBestAnchor(
                        _position,
                        _rotation * Vector3.forward,
                        locoCfg.TraversalProbeRadius,
                        locoCfg.MaxGrabReachDistance,
                        allowCoopOnlyAnchors: false,
                        out TraversalAnchorDescriptor anchor)
                    && _traversalController.TryBeginTraversalAt(in anchor, _position, in capabilityContext))
                {
                    _velocity = Vector3.zero;
                    _position = _traversalController.CurrentAnchorPosition;
                    CurrentRootState = CharacterRootState.Traversal;
                    CurrentSubState = _traversalController.ActiveTraversalSubState;
                    return;
                }
            }

            // Ground landing check (via physics backend or y <= 0 plane fallback for headless simulation)
            bool landed = false;
            float landingY = 0f;
            if (_probeBackend != null)
            {
                if (_velocity.y <= 0f
                    && _probeBackend.CheckGround(_position + Vector3.up * 0.25f, 0.5f, out Vector3 groundPt, out _, out SurfaceAcousticType surface))
                {
                    landed = true;
                    landingY = groundPt.y;
                    CurrentGroundSurface = surface;
                }
            }
            else if (_position.y <= 0f && _velocity.y <= 0f)
            {
                landed = true;
                landingY = 0f;
            }

            if (landed)
            {
                _position.y = landingY;
                float fallHeight = _airbornePeakY - landingY;
                _velocity.y = 0f;
                _isGrounded = true;
                CurrentRootState = CharacterRootState.Grounded;
                CurrentSubState = CharacterSubState.Idle;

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
            float deltaTime)
        {
            if (input.CoverTogglePressed)
            {
                _coverController.DetachCover();
                CurrentRootState = CharacterRootState.Grounded;
                CurrentSubState = CharacterSubState.Idle;
                NormalizedActionProgress = 0f;
                return;
            }

            // Unbroken adjacent cover-to-cover transition without exposing character
            if (input.CoverTransitionPressed && !_coverController.IsTransitioningBetweenCover)
            {
                Vector3 desiredDir = ComputePlanarMoveDirection(input.MoveAxis, input.CameraForwardPlanar, out float mag);
                if (mag > 0.1f)
                {
                    TraversalProbesExecutedLastTick++;
                    _coverController.TryBeginAdjacentCoverTransition(desiredDir);
                }
            }

            if (!_coverController.IsTransitioningBetweenCover)
            {
                _coverController.TrySetLean(input.RequestedLean, capabilityContext.AllowedCapabilities);
            }

            _coverController.TickCover(deltaTime, out Vector3 desiredPos);
            _position = desiredPos;
            _velocity = Vector3.zero;
            CurrentGait = LocomotionGait.Idle;

            if (_coverController.IsTransitioningBetweenCover)
            {
                CurrentSubState = CharacterSubState.CoverTransitioning;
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
                    ? CharacterSubState.HighCoverAttached
                    : CharacterSubState.LowCoverAttached;
                NormalizedActionProgress = 0f;
            }
        }

        private void TickTraversalRootState(
            in LocomotionInputSnapshot input,
            in CharacterCapabilityContext capabilityContext,
            float deltaTime)
        {
            // Co-op boost sub-states are advanced externally by CoopBoostCoordinator
            if (CurrentSubState == CharacterSubState.CoopBoostLaunch
                || CurrentSubState == CharacterSubState.CoopBoostReceive
                || CurrentSubState == CharacterSubState.CoopBoostPrepare)
            {
                return;
            }

            if (input.DropFromTraversalPressed)
            {
                _traversalController.AbortTraversal();
                _isGrounded = false;
                _airbornePeakY = _position.y;
                _velocity = Vector3.zero;
                CurrentRootState = CharacterRootState.Airborne;
                CurrentSubState = CharacterSubState.Falling;
                NormalizedActionProgress = 0f;
                return;
            }

            // Dynamic horizontal or vertical ledge-to-ledge jump
            if (input.JumpPressed && input.MoveAxis.sqrMagnitude > 0.04f)
            {
                TraversalProbesExecutedLastTick++;
                if (_traversalController.TryDynamicLedgeJump(input.MoveAxis, _rotation * Vector3.forward, in capabilityContext))
                {
                    CurrentSubState = _traversalController.ActiveTraversalSubState;
                    return;
                }
            }

            _traversalController.TickTraversal(
                input.MoveAxis,
                mantlePressed: input.TraversalInteractPressed,
                in capabilityContext,
                deltaTime,
                out Vector3 updatedPos,
                out bool completedTraversal);

            _position = updatedPos;
            NormalizedActionProgress = _traversalController.NormalizedTraversalProgress;

            if (completedTraversal || !_traversalController.IsTraversing)
            {
                _isGrounded = true;
                _airbornePeakY = _position.y;
                CurrentRootState = CharacterRootState.Grounded;
                CurrentSubState = CharacterSubState.Idle;
                NormalizedActionProgress = 0f;
            }
            else
            {
                CurrentSubState = _traversalController.ActiveTraversalSubState;
            }
        }

        private void EmitGroundedMovementNoise(
            float analogMagnitude,
            float horizontalSpeed,
            float deltaTime,
            AcousticPropagationConfig acCfg)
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
                float t = Mathf.Clamp01(analogMagnitude);
                baseRadius = CurrentStance == MovementStance.Prone
                    ? Mathf.Lerp(acCfg.StealthMinNoiseRadius * 0.75f, acCfg.ProneCrawlNoiseRadius, t)
                    : Mathf.Lerp(acCfg.StealthMinNoiseRadius, acCfg.StealthMaxNoiseRadius, t);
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
            return new TraversalReplicationState
            {
                EntityId = AuthorityEntityId,
                SequenceTick = tick,
                Position = _position,
                Rotation = _rotation,
                RootState = CurrentRootState,
                SubState = CurrentSubState,
                Stance = CurrentStance,
                Gait = CurrentGait,
                TraversalMode = _traversalController != null ? _traversalController.ActiveTraversalMode : TraversalMode.None,
                CoverState = _coverController != null ? _coverController.AttachmentState : CoverAttachmentState.None,
                AttachedCoverNodeId = _coverController != null ? _coverController.AttachedNodeId : CoverNodeId.Invalid,
                LeanDirection = _coverController != null ? _coverController.ActiveLean : LeanDirection.None,
                NormalizedActionProgress = NormalizedActionProgress,
                IsLimping = CurrentSubState == CharacterSubState.LimpingMove,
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
