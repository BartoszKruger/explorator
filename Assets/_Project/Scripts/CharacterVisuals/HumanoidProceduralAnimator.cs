using Explorator.Config;
using Explorator.Core.Enums;
using UnityEngine;

namespace Explorator.CharacterVisuals
{
    /// <summary>
    /// Compact, zero-allocation input snapshot feeding <see cref="HumanoidProceduralAnimator"/>
    /// for Player 1, Player 2 (local or replicated), and AI Guards.
    /// </summary>
    public struct HumanoidAnimationInput
    {
        public Vector3 WorldPosition;
        public Quaternion WorldRotation;
        public Vector3 WorldVelocity;
        public CharacterRootState RootState;
        public CharacterSubState SubState;
        public MovementStance Stance;
        public LocomotionGait Gait;
        public CoverAttachmentState CoverState;
        public CoverFacingDirection CoverFacing;
        public float CoverCompressedHeightMeters;
        public float CoverLateralSpeed;
        public Vector3 CoverNormal;
        public LeanDirection LeanDirection;
        public float AimPitchDegrees;
        public float NormalizedActionProgress;
        public Vector3 IkAnchorWorldPosition;
        public Vector3 TraversalSurfaceNormal;
        public float TraversalSpeed;
        public bool HasLedgeWallFaceBounds;
        public Vector3 LedgeWallP0;
        public Vector3 LedgeWallP1;
        public float HandIkVisualMargin;
        public LimbInjurySeverity UpperLimbSeverity;
        public LimbInjurySeverity LowerLimbSeverity;
        public LimbRegion FirstAidTargetRegion;
        public AgentVitalState VitalState;
        public AIAlertTier AlertTier;
        public CharacterAnimationFlags Flags;
        public bool IsPlayerCharacter;
    }

    /// <summary>
    /// Unified, multi-layered, zero-allocation procedural &amp; 2-Bone IK humanoid animation pipeline for
    /// Player 1, Player 2, and all AI Guards (GDO v1.0 Sections 1-6):
    /// 1. Full-body 19-joint Multi-State Crossfade Pose Blender (cubic smoothstep, zero state snapping).
    /// 2. Second-Order Critically Damped Spring-Damper smoothing on pelvis height, torso lean/banking,
    ///    head look-at, weapon aim pitch, and cover Left/Right pivots.
    /// 3. Smooth Hand &amp; Foot IK Weight Ramping (0 -&gt; 1 on grab, 1 -&gt; 0 on release).
    /// 4. Secondary motion: idle breathing, pelvis/thorax counter-rotation, heel-to-toe foot articulation,
    ///    sharp-turn banking, jump takeoff spring, velocity-scaled landing shock absorption, prone drop-to-knee /
    ///    push-up transitions, ledge catch swing damping, lead-hand-first 90-degree corner wrap,
    ///    limb-specific injuries &amp; First Aid bandaging, and AI social / radio / revive gestures.
    /// </summary>
    public sealed class HumanoidProceduralAnimator
    {
        private readonly ArticulatedHumanoidRig _rig;
        private readonly IGameBalanceConfigProvider _configProvider;
        private readonly AnimationPolishConfig _fallbackConfig = AnimationPolishConfig.CreateDefault();

        // Dual-buffer full-body pose crossfader (value types, zero heap allocations)
        private HumanoidRigPose _previousPose;
        private HumanoidRigPose _lastAppliedPose;
        private bool _hasEvaluatedOnce;
        private float _crossfadeElapsed;
        private float _crossfadeDuration;

        // Second-order critically damped springs
        private ScalarSpringDamper _pelvisHeightSpring;
        private ScalarSpringDamper _torsoPitchSpring;
        private ScalarSpringDamper _torsoRollSpring;
        private ScalarSpringDamper _headPitchSpring;
        private ScalarSpringDamper _headYawSpring;
        private ScalarSpringDamper _weaponAimPitchSpring;
        private ScalarSpringDamper _coverFacingSpring;
        private ScalarSpringDamper _turnBankSpring;
        private ScalarSpringDamper _ledgeCatchSwingSpring;

        // Smooth Hand & Foot IK weight-ramping channels
        private IkLimbBlendChannel _leftHandIk;
        private IkLimbBlendChannel _rightHandIk;
        private IkLimbBlendChannel _leftFootIk;
        private IkLimbBlendChannel _rightFootIk;

        // Clocks, cycle phases & transition trackers
        private float _stridePhase;
        private float _crawlPhase;
        private float _breathClock;
        private float _tremorClock;
        private float _landingCompression;
        private float _jumpTakeoffTimer;
        private float _proneTransitionTimer;
        private bool _isTransitioningIntoProne;
        private float _neutralizedCollapseBlend;
        private float _wakeUpRecoveryTimer;

        // Previous-frame state keys for deterministic transition & acceleration detection
        private CharacterRootState _previousRootState = CharacterRootState.Grounded;
        private CharacterSubState _previousSubState = CharacterSubState.Idle;
        private MovementStance _previousStance = MovementStance.Standing;
        private AgentVitalState _previousVitalState = AgentVitalState.Active;
        private Vector3 _previousVelocity;
        private bool _targetWeaponVisible = true;

        // Authoritative & live-blended telemetry exposed for EditMode verification (zero allocations)
        public float CurrentPelvisLocalY { get; private set; } = ArticulatedHumanoidRig.PelvisRestHeight;
        public float BlendedPelvisLocalY { get; private set; } = ArticulatedHumanoidRig.PelvisRestHeight;
        public float CurrentSpinePitchDegrees { get; private set; }
        public float CurrentSpineRollDegrees { get; private set; }
        public float CurrentTurnBankRollDegrees => _turnBankSpring.Value;
        public float CurrentLedgeCatchSwingDegrees => _ledgeCatchSwingSpring.Value;
        public float CurrentCrossfadeProgress => _crossfadeDuration > 0.0001f ? Mathf.Clamp01(_crossfadeElapsed / _crossfadeDuration) : 1f;
        public bool IsCrossfading => _crossfadeDuration > 0.0001f && _crossfadeElapsed < _crossfadeDuration;
        public float LeftHandIkWeight => _leftHandIk.Weight;
        public float RightHandIkWeight => _rightHandIk.Weight;
        public float LeftFootIkWeight => _leftFootIk.Weight;
        public float RightFootIkWeight => _rightFootIk.Weight;
        public bool UsedHandIkLastUpdate { get; private set; }
        public bool UsedFootIkLastUpdate { get; private set; }
        public bool IsHorizontalPipeWrapPoseActive { get; private set; }
        public bool IsProneCrawlPoseActive { get; private set; }
        public bool IsAiRevivePoseActive { get; private set; }
        public float CurrentCrawlPhase => _crawlPhase;
        public Vector3 LastLeftHandIkTarget { get; private set; }
        public Vector3 LastRightHandIkTarget { get; private set; }
        public Vector3 LastLeftFootIkTarget { get; private set; }
        public Vector3 LastRightFootIkTarget { get; private set; }

        public HumanoidProceduralAnimator(ArticulatedHumanoidRig rig, IGameBalanceConfigProvider configProvider = null)
        {
            _rig = rig;
            _configProvider = configProvider;
            _coverFacingSpring.Snap(1f);
            _pelvisHeightSpring.Snap(ArticulatedHumanoidRig.PelvisRestHeight);
        }

        private AnimationPolishConfig ActiveConfig
        {
            get
            {
                if (_configProvider != null && _configProvider.Current != null && _configProvider.Current.AnimationPolish != null)
                {
                    return _configProvider.Current.AnimationPolish;
                }
                return _fallbackConfig;
            }
        }

        public void Evaluate(in HumanoidAnimationInput input, float deltaTime)
        {
            if (_rig == null || _rig.Root == null)
            {
                return;
            }

            AnimationPolishConfig cfg = ActiveConfig;
            float dt = Mathf.Clamp(deltaTime, 0f, 0.25f);
            _breathClock += dt;
            _tremorClock += dt;

            UsedHandIkLastUpdate = false;
            UsedFootIkLastUpdate = false;
            IsHorizontalPipeWrapPoseActive = false;
            IsProneCrawlPoseActive = false;
            IsAiRevivePoseActive = false;

            _leftHandIk.BeginFrame();
            _rightHandIk.BeginFrame();
            _leftFootIk.BeginFrame();
            _rightFootIk.BeginFrame();

            // Detect state transitions & trigger crossfade pose blending + secondary transition impulses
            if (_hasEvaluatedOnce)
            {
                DetectStateTransitionsAndImpulses(in input, cfg, dt);
            }

            // Decay secondary motion timers cleanly
            if (_landingCompression > 0f)
            {
                float recSpeed = cfg.LandingCompressionRecoverySpeed > 0.5f ? cfg.LandingCompressionRecoverySpeed : 5.2f;
                _landingCompression = Mathf.MoveTowards(_landingCompression, 0f, recSpeed * dt);
            }
            if (_jumpTakeoffTimer > 0f)
            {
                _jumpTakeoffTimer = Mathf.Max(0f, _jumpTakeoffTimer - dt);
            }
            if (_proneTransitionTimer > 0f)
            {
                _proneTransitionTimer = Mathf.Max(0f, _proneTransitionTimer - dt);
            }
            if (_wakeUpRecoveryTimer > 0f)
            {
                _wakeUpRecoveryTimer = Mathf.MoveTowards(_wakeUpRecoveryTimer, 0f, 1.4f * dt);
            }

            // Step damped ledge-catch pendulum swing back toward 0
            _ledgeCatchSwingSpring.Step(0f, 48f, cfg.LedgeCatchSwingDamping > 0.5f ? cfg.LedgeCatchSwingDamping : 6.5f, dt);

            // Sync Root world transform cleanly
            _rig.Root.SetPositionAndRotation(input.WorldPosition, input.WorldRotation);

            // Layer 1: Reset baselines & author target FK pose + IK requests for active domain state
            ResetLocalJointBaselines();
            EvaluateActivePoseLayer(in input, cfg, dt);

            // Capture authored target pose into zero-alloc value struct
            HumanoidRigPose targetPose = HumanoidRigPose.CaptureFromRig(_rig, _targetWeaponVisible);

            // Layer 2: Multi-State Cubic Smoothstep Crossfade Pose Blender (zero single-frame bone snapping!)
            HumanoidRigPose finalPose;
            if (_hasEvaluatedOnce && _crossfadeDuration > 0.0001f && _crossfadeElapsed < _crossfadeDuration)
            {
                _crossfadeElapsed = Mathf.Min(_crossfadeDuration, _crossfadeElapsed + dt);
                float alpha = Mathf.Clamp01(_crossfadeElapsed / _crossfadeDuration);
                finalPose = HumanoidRigPose.Blend(in _previousPose, in targetPose, alpha);
            }
            else
            {
                finalPose = targetPose;
            }

            HumanoidRigPose.ApplyToRig(_rig, in finalPose);
            _lastAppliedPose = finalPose;
            BlendedPelvisLocalY = finalPose.PelvisLocalPosition.y;

            // Layer 3: Smooth Hand & Foot IK Weight-Ramping Overlay (0 -> 1 on grab, 1 -> 0 on release)
            ApplyRampedIkChannels(cfg, dt);

            _previousRootState = input.RootState;
            _previousSubState = input.SubState;
            _previousStance = input.Stance;
            _previousVitalState = input.VitalState;
            _previousVelocity = input.WorldVelocity;
            _hasEvaluatedOnce = true;
        }

        private void DetectStateTransitionsAndImpulses(in HumanoidAnimationInput input, AnimationPolishConfig cfg, float dt)
        {
            bool rootChanged = input.RootState != _previousRootState;
            bool subChanged = input.SubState != _previousSubState;
            bool stanceChanged = input.Stance != _previousStance;
            bool vitalChanged = input.VitalState != _previousVitalState;

            // Landing impact: velocity-scaled knee & pelvis shock absorption
            if (_previousRootState == CharacterRootState.Airborne && input.RootState == CharacterRootState.Grounded)
            {
                float impactSpeed = Mathf.Max(2.5f, Mathf.Abs(_previousVelocity.y));
                float scale = cfg.LandingCompressionScale > 0.01f ? cfg.LandingCompressionScale : 0.22f;
                _landingCompression = Mathf.Clamp01((impactSpeed / 9.5f) * (scale / 0.22f));
            }

            // Jump takeoff spring anticipation
            if (_previousRootState == CharacterRootState.Grounded
                && input.RootState == CharacterRootState.Airborne
                && input.SubState == CharacterSubState.ObstacleJump)
            {
                _jumpTakeoffTimer = 0.14f;
            }

            // Non-Lethal wake-up transition (Unconscious -> Active)
            if (_previousVitalState == AgentVitalState.Unconscious && input.VitalState == AgentVitalState.Active)
            {
                _wakeUpRecoveryTimer = 1.0f;
            }

            // Coordinated Stand/Crouch <-> Prone drop-to-knee & push-up knee-rise transition timers
            if (stanceChanged && input.RootState == CharacterRootState.Grounded)
            {
                float stanceBlendSec = cfg.StanceTransitionBlendDurationSec > 0.05f ? cfg.StanceTransitionBlendDurationSec : 0.26f;
                if (input.Stance == MovementStance.Prone)
                {
                    _isTransitioningIntoProne = true;
                    _proneTransitionTimer = stanceBlendSec;
                }
                else if (_previousStance == MovementStance.Prone)
                {
                    _isTransitioningIntoProne = false;
                    _proneTransitionTimer = stanceBlendSec;
                }
            }

            // Ledge catch subtle body-swing pendulum impulse on catching a ledge or 1-tier drop catch
            if ((input.SubState == CharacterSubState.LedgeHang && _previousSubState != CharacterSubState.LedgeHang && _previousSubState != CharacterSubState.LedgeShimmy)
                || (input.SubState == CharacterSubState.LedgeDropToLower && _previousSubState != CharacterSubState.LedgeDropToLower))
            {
                float amp = cfg.LedgeCatchSwingAmplitude > 0.1f ? cfg.LedgeCatchSwingAmplitude : 14f;
                _ledgeCatchSwingSpring.Velocity += amp * 4.5f;
            }

            // Start multi-state full-body pose crossfade whenever state key changes
            if (rootChanged || subChanged || stanceChanged || vitalChanged)
            {
                _previousPose = _lastAppliedPose;
                _crossfadeElapsed = 0f;

                if (input.RootState == CharacterRootState.FirstAid || _previousRootState == CharacterRootState.FirstAid)
                {
                    _crossfadeDuration = cfg.FirstAidBlendDurationSec > 0.02f ? cfg.FirstAidBlendDurationSec : 0.24f;
                }
                else if (stanceChanged)
                {
                    _crossfadeDuration = cfg.StanceTransitionBlendDurationSec > 0.02f ? cfg.StanceTransitionBlendDurationSec : 0.26f;
                }
                else if (input.RootState == CharacterRootState.Traversal || _previousRootState == CharacterRootState.Traversal)
                {
                    _crossfadeDuration = cfg.TraversalEntryBlendDurationSec > 0.02f ? cfg.TraversalEntryBlendDurationSec : 0.14f;
                }
                else if (input.RootState == CharacterRootState.Cover || _previousRootState == CharacterRootState.Cover)
                {
                    _crossfadeDuration = cfg.CoverEntryBlendDurationSec > 0.02f ? cfg.CoverEntryBlendDurationSec : 0.18f;
                }
                else
                {
                    _crossfadeDuration = cfg.DefaultStateBlendDurationSec > 0.02f ? cfg.DefaultStateBlendDurationSec : 0.16f;
                }
            }

            // Update sharp-turn banking / leaning spring from lateral ground acceleration (Battlefield counter-strafing)
            float targetBankRoll = 0f;
            if (input.RootState == CharacterRootState.Grounded && input.Stance != MovementStance.Prone && dt > 0.0001f)
            {
                Vector3 planarDeltaVel = new Vector3(input.WorldVelocity.x - _previousVelocity.x, 0f, input.WorldVelocity.z - _previousVelocity.z);
                Vector3 localAccel = Quaternion.Inverse(input.WorldRotation) * (planarDeltaVel / dt);
                float bankScale = cfg.TurnBankLeanScale > 0.1f ? cfg.TurnBankLeanScale : 16f;
                targetBankRoll = Mathf.Clamp(-localAccel.x * 0.42f, -bankScale, bankScale);
            }
            _turnBankSpring.Step(targetBankRoll, cfg.TorsoLeanSpringStiffness, cfg.TorsoLeanSpringDamping, dt);
        }

        private void EvaluateActivePoseLayer(in HumanoidAnimationInput input, AnimationPolishConfig cfg, float dt)
        {
            // 1. Neutralized AI poses (Lethal motionless vs Non-Lethal slumped with chest breathing)
            if (input.VitalState == AgentVitalState.Unconscious || input.VitalState == AgentVitalState.Deceased)
            {
                _neutralizedCollapseBlend = Mathf.MoveTowards(_neutralizedCollapseBlend, 1f, 4.5f * dt);
                ApplyNeutralizedPose(input.VitalState == AgentVitalState.Unconscious);
                return;
            }
            _neutralizedCollapseBlend = 0f;

            // 2. Wake-up stand-up recovery blend after Non-Lethal knockout
            if (_wakeUpRecoveryTimer > 0.01f)
            {
                ApplyWakeUpStandUpPose(_wakeUpRecoveryTimer);
                return;
            }

            // 3. AI Guard kneeling down to shake/revive an unconscious comrade (GDO Section 4.2)
            if (!input.IsPlayerCharacter && (input.Flags & CharacterAnimationFlags.IsRevivingUnconsciousAlly) != 0)
            {
                ApplyAiReviveAllyPose(in input);
                return;
            }

            // 4. Combat First Aid & 2P Co-op Medical Support (kneeling behind cover or propped on elbow if prone)
            if (input.RootState == CharacterRootState.FirstAid
                || (input.Flags & CharacterAnimationFlags.IsSelfBandaging) != 0
                || (input.Flags & CharacterAnimationFlags.IsCoopAssistingFirstAid) != 0)
            {
                ApplyFirstAidPose(in input);
                return;
            }

            // 5. Vertical Traversal, Parkour & 2P Co-op Boost (with ramped Hand & Foot 2-Bone IK)
            if (input.RootState == CharacterRootState.Traversal)
            {
                ApplyTraversalPose(in input, dt);
                return;
            }

            // 6. Cover System & Peeking (dynamic height compression, spring Left/Right pivot, CoverToCoverMove)
            if (input.RootState == CharacterRootState.Cover)
            {
                if (input.Stance == MovementStance.Prone && input.LeanDirection == LeanDirection.None)
                {
                    ApplyProneCrawlPose(in input, cfg, dt);
                }
                else
                {
                    ApplyCoverPose(in input, cfg, dt);
                }
                return;
            }

            // 7. Airborne Jump Anticipation, Active Air Steering & Tuck
            if (input.RootState == CharacterRootState.Airborne)
            {
                ApplyAirbornePose(in input, cfg, dt);
                return;
            }

            // 8. Grounded Prone / Low Crawl Pose (including drop-to-knee transition!)
            if (input.Stance == MovementStance.Prone || input.SubState == CharacterSubState.StealthProneCrawl)
            {
                ApplyProneCrawlPose(in input, cfg, dt);
                return;
            }

            // 9. Grounded Locomotion (Idle breathing, Walk/Sprint counter-rotation, heel-to-toe feet, turn banking, aim layer, limp)
            ApplyGroundedLocomotionPose(in input, cfg, dt);
        }

        private void ResetLocalJointBaselines()
        {
            _targetWeaponVisible = true;
            _rig.Pelvis.localPosition = new Vector3(0f, ArticulatedHumanoidRig.PelvisRestHeight, 0f);
            _rig.Pelvis.localRotation = Quaternion.identity;
            _rig.Spine.localRotation = Quaternion.identity;
            _rig.Chest.localRotation = Quaternion.identity;
            _rig.Neck.localRotation = Quaternion.identity;
            _rig.Head.localRotation = Quaternion.identity;
            _rig.LeftShoulder.localRotation = Quaternion.identity;
            _rig.LeftUpperArm.localRotation = Quaternion.identity;
            _rig.LeftForearm.localRotation = Quaternion.identity;
            _rig.LeftHand.localRotation = Quaternion.identity;
            _rig.RightShoulder.localRotation = Quaternion.identity;
            _rig.RightUpperArm.localRotation = Quaternion.identity;
            _rig.RightForearm.localRotation = Quaternion.identity;
            _rig.RightHand.localRotation = Quaternion.identity;
            _rig.LeftThigh.localRotation = Quaternion.identity;
            _rig.LeftShin.localRotation = Quaternion.identity;
            _rig.LeftFoot.localRotation = Quaternion.identity;
            _rig.RightThigh.localRotation = Quaternion.identity;
            _rig.RightShin.localRotation = Quaternion.identity;
            _rig.RightFoot.localRotation = Quaternion.identity;

            CurrentPelvisLocalY = ArticulatedHumanoidRig.PelvisRestHeight;
            CurrentSpinePitchDegrees = 0f;
            CurrentSpineRollDegrees = 0f;
        }

        private void ApplyGroundedLocomotionPose(in HumanoidAnimationInput input, AnimationPolishConfig cfg, float dt)
        {
            Vector3 planarVel = new Vector3(input.WorldVelocity.x, 0f, input.WorldVelocity.z);
            float speed = planarVel.magnitude;
            bool isCrouched = input.Stance != MovementStance.Standing;
            bool isSprinting = input.SubState == CharacterSubState.Sprint || input.Gait == LocomotionGait.Sprint;
            bool isLimping = input.LowerLimbSeverity != LimbInjurySeverity.Intact
                || (input.Flags & CharacterAnimationFlags.IsLimping) != 0
                || input.SubState == CharacterSubState.LimpingMove;
            bool upperInjured = input.UpperLimbSeverity != LimbInjurySeverity.Intact
                || (input.Flags & CharacterAnimationFlags.IsUpperLimbInjured) != 0;

            float cycleRate = isSprinting ? 3.25f : (isLimping ? 2.35f : 2.75f);
            if (speed > 0.08f)
            {
                _stridePhase += speed * cycleRate * dt;
            }
            else
            {
                _stridePhase = Mathf.MoveTowards(_stridePhase, Mathf.Floor(_stridePhase / (Mathf.PI * 2f)) * (Mathf.PI * 2f), 8f * dt);
            }

            float sinStride = Mathf.Sin(_stridePhase);
            float cosStride = Mathf.Cos(_stridePhase);
            float moveBlend = Mathf.Clamp01(speed / 3.5f);
            float idleBlend = 1f - moveBlend;

            // Idle breathing & subtle micro weight-shift
            float breathAmp = cfg.IdleBreathingAmplitude > 0.1f ? cfg.IdleBreathingAmplitude : 1.6f;
            float breathWave = Mathf.Sin(_breathClock * 2.1f);
            float idleShiftX = Mathf.Sin(_breathClock * 0.95f) * 0.014f * idleBlend;

            // Push-up knee-rise transient when standing up from Prone
            float proneRiseFactor = (!_isTransitioningIntoProne && _proneTransitionTimer > 0.001f)
                ? Mathf.Clamp01(_proneTransitionTimer / Mathf.Max(0.05f, cfg.StanceTransitionBlendDurationSec))
                : 0f;

            // Pelvis elevation with spring-damper smoothing, landing shock absorption & asymmetric limp dip
            float targetPelvisY = ArticulatedHumanoidRig.PelvisRestHeight;
            if (isCrouched) targetPelvisY -= 0.28f;
            targetPelvisY -= proneRiseFactor * 0.34f;
            targetPelvisY -= _landingCompression * (cfg.LandingCompressionScale > 0.01f ? cfg.LandingCompressionScale : 0.22f);
            targetPelvisY += Mathf.Abs(sinStride) * (isSprinting ? 0.068f : 0.032f) * moveBlend;

            float targetSpinePitch = isSprinting ? 19f : (isCrouched ? 16f : 5f);
            targetSpinePitch += proneRiseFactor * 26f + (_landingCompression * 12f);
            float targetSpineRoll = _turnBankSpring.Value;

            // Counter-rotating pelvis sway & upper-thorax twist during Walk and Sprint
            float pelvisYaw = sinStride * (isSprinting ? 11f : 6f) * moveBlend;
            float pelvisRoll = -cosStride * (isSprinting ? 4.5f : 2.5f) * moveBlend;
            float thoraxCounterYaw = -pelvisYaw * 1.15f;

            // Lower Limb (Legs) Injury: asymmetric hip drop, guarded foot placement & compensatory arm swing
            if (isLimping)
            {
                float limpWave = Mathf.Max(0f, sinStride);
                targetPelvisY -= limpWave * 0.14f * Mathf.Clamp01(speed + 0.35f);
                targetSpineRoll += -10f - (limpWave * 8f);
                targetSpinePitch += 8f;
            }

            if ((input.Flags & CharacterAnimationFlags.IsBlockedActionStagger) != 0)
            {
                targetPelvisY -= 0.10f;
                targetSpinePitch += 14f;
                targetSpineRoll += 9f;
            }

            float smoothedPelvisY = _pelvisHeightSpring.Step(targetPelvisY, cfg.PelvisHeightSpringStiffness, cfg.PelvisHeightSpringDamping, dt);
            float smoothedSpinePitch = _torsoPitchSpring.Step(targetSpinePitch, cfg.TorsoLeanSpringStiffness, cfg.TorsoLeanSpringDamping, dt);
            float smoothedSpineRoll = _torsoRollSpring.Step(targetSpineRoll, cfg.TorsoLeanSpringStiffness, cfg.TorsoLeanSpringDamping, dt);

            _rig.Pelvis.localPosition = new Vector3(idleShiftX + (-sinStride * 0.022f * moveBlend), smoothedPelvisY, 0f);
            _rig.Pelvis.localRotation = Quaternion.Euler(0f, pelvisYaw, pelvisRoll);
            CurrentPelvisLocalY = targetPelvisY;

            // Leg articulation with knee-drive arcs & natural heel-to-toe foot pitch (zero straight-leg marching!)
            float strideAngle = isSprinting ? 48f : (isCrouched ? 28f : 33f);
            float baseKneeBend = (isCrouched ? 52f : 8f) + (_landingCompression * 44f) + (proneRiseFactor * 52f);
            float leftThighPitch = (-sinStride * strideAngle * moveBlend) - (isCrouched ? 30f : 0f) - (proneRiseFactor * 36f);
            float rightThighPitch = (sinStride * strideAngle * moveBlend) - (isCrouched ? 30f : 0f) - (proneRiseFactor * 16f);
            float leftShinPitch = baseKneeBend + Mathf.Max(0f, -cosStride) * (isSprinting ? 58f : 30f) * moveBlend;
            float rightShinPitch = baseKneeBend + Mathf.Max(0f, cosStride) * (isSprinting ? 58f : 30f) * moveBlend;

            // Natural heel-strike dorsiflexion -> toe-off plantarflexion
            float leftFootPitch = (cosStride * 18f - Mathf.Max(0f, sinStride) * 14f) * moveBlend;
            float rightFootPitch = (-cosStride * 18f - Mathf.Max(0f, -sinStride) * 14f) * moveBlend;

            if (isLimping)
            {
                // Guarded/dragged injured right leg with shorter stride & compensating bent left leg
                rightThighPitch *= 0.34f;
                rightShinPitch = 14f + Mathf.Max(0f, cosStride) * 8f;
                rightFootPitch = 12f * moveBlend;
                leftShinPitch += 16f;
            }

            _rig.LeftThigh.localRotation = Quaternion.Euler(leftThighPitch, 0f, 0f);
            _rig.LeftShin.localRotation = Quaternion.Euler(leftShinPitch, 0f, 0f);
            _rig.LeftFoot.localRotation = Quaternion.Euler(leftFootPitch, 0f, 0f);
            _rig.RightThigh.localRotation = Quaternion.Euler(rightThighPitch, 0f, 0f);
            _rig.RightShin.localRotation = Quaternion.Euler(rightShinPitch, 0f, 0f);
            _rig.RightFoot.localRotation = Quaternion.Euler(rightFootPitch, 0f, 0f);

            // Spine, chest counter-twist & shoulder breathing secondary motion
            _rig.Spine.localRotation = Quaternion.Euler(smoothedSpinePitch + breathWave * breathAmp * 0.6f, thoraxCounterYaw * 0.55f, smoothedSpineRoll);
            _rig.Chest.localRotation = Quaternion.Euler(breathWave * breathAmp * 0.8f, thoraxCounterYaw * 0.45f, 0f);
            _rig.LeftShoulder.localRotation = Quaternion.Euler(0f, 0f, breathWave * 1.4f);
            _rig.RightShoulder.localRotation = Quaternion.Euler(0f, 0f, -breathWave * 1.4f);
            CurrentSpinePitchDegrees = targetSpinePitch;
            CurrentSpineRollDegrees = targetSpineRoll;

            // Spring-smoothed Upper-Body Aim & Head Look-At Layer
            float targetHeadYaw = 0f;
            float targetHeadPitch = Mathf.Clamp(input.AimPitchDegrees * 0.55f, -35f, 35f);
            if (!input.IsPlayerCharacter)
            {
                if (input.AlertTier == AIAlertTier.Suspicious || input.AlertTier == AIAlertTier.Alerted)
                {
                    targetHeadYaw = Mathf.Sin(_breathClock * 2.2f) * 34f;
                }
                else if ((input.Flags & CharacterAnimationFlags.IsConversingFaceToFace) != 0)
                {
                    targetHeadPitch += Mathf.Sin(_breathClock * 4.0f) * 9f;
                    targetHeadYaw = Mathf.Sin(_breathClock * 1.6f) * 13f;
                }
            }
            else
            {
                targetHeadYaw = Mathf.Clamp(-_turnBankSpring.Value * 0.7f, -15f, 15f);
            }

            float smoothedHeadPitch = _headPitchSpring.Step(targetHeadPitch, cfg.HeadLookSpringStiffness, cfg.HeadLookSpringDamping, dt);
            float smoothedHeadYaw = _headYawSpring.Step(targetHeadYaw, cfg.HeadLookSpringStiffness, cfg.HeadLookSpringDamping, dt);
            _rig.Neck.localRotation = Quaternion.Euler(smoothedHeadPitch * 0.35f, smoothedHeadYaw * 0.35f, 0f);
            _rig.Head.localRotation = Quaternion.Euler(smoothedHeadPitch * 0.65f, smoothedHeadYaw * 0.65f, 0f);

            // Arm & Weapon Posture with spring-smoothed aim pitch & multi-frequency Upper Limb tremor
            bool weaponRaised = input.IsPlayerCharacter
                ? !isSprinting
                : (input.AlertTier >= AIAlertTier.Suspicious || (input.Flags & CharacterAnimationFlags.IsWeaponRaised) != 0);

            if (isSprinting)
            {
                float armSwing = sinStride * 48f;
                _rig.LeftUpperArm.localRotation = Quaternion.Euler(armSwing, 0f, -6f);
                _rig.LeftForearm.localRotation = Quaternion.Euler(-58f - Mathf.Max(0f, -sinStride) * 14f, 0f, 0f);
                _rig.RightUpperArm.localRotation = Quaternion.Euler(-armSwing * 0.7f - 18f, 0f, 6f);
                _rig.RightForearm.localRotation = Quaternion.Euler(-65f, 0f, 0f);
            }
            else if (weaponRaised)
            {
                float aimTarget = Mathf.Clamp(input.AimPitchDegrees * 0.6f, -40f, 40f);
                float smoothedAim = _weaponAimPitchSpring.Step(aimTarget, cfg.WeaponAimSpringStiffness, cfg.WeaponAimSpringDamping, dt);
                float tremorX = 0f;
                float tremorY = 0f;
                if (upperInjured)
                {
                    // Multi-frequency physiological hand/forearm tremor during Upper Limb injury
                    tremorX = Mathf.Sin(_tremorClock * 18.5f) * 4.5f + Mathf.Sin(_tremorClock * 7.3f) * 2.4f;
                    tremorY = Mathf.Cos(_tremorClock * 13.0f) * 3.8f + Mathf.Cos(_tremorClock * 5.9f) * 1.9f;
                }

                // Compensatory opposite-arm bob when limping
                float limpArmComp = isLimping ? Mathf.Max(0f, sinStride) * 7f * moveBlend : 0f;
                _rig.RightUpperArm.localRotation = Quaternion.Euler(-62f + smoothedAim + tremorX, -8f + tremorY, 6f);
                _rig.RightForearm.localRotation = Quaternion.Euler(-28f, -10f, 0f);
                _rig.LeftUpperArm.localRotation = Quaternion.Euler(-56f + smoothedAim + tremorX * 0.7f + limpArmComp, 24f + tremorY, -8f);
                _rig.LeftForearm.localRotation = Quaternion.Euler(-38f, 18f, 0f);
            }
            else
            {
                float walkSwing = sinStride * (isLimping ? 26f : 18f) * moveBlend;
                _rig.RightUpperArm.localRotation = Quaternion.Euler(-24f - walkSwing * 0.4f, -10f, 6f);
                _rig.RightForearm.localRotation = Quaternion.Euler(-38f, -8f, 0f);
                _rig.LeftUpperArm.localRotation = Quaternion.Euler(walkSwing - 10f, 12f, -6f);
                _rig.LeftForearm.localRotation = Quaternion.Euler(-28f, 8f, 0f);
            }

            // Conversational Continuity & Scheduled HQ Check-In gestures (GDO Sections 4.3 & 4.4)
            if ((input.Flags & CharacterAnimationFlags.IsRadioGesturing) != 0)
            {
                Vector3 earTarget = _rig.Head.position + (_rig.Root.rotation * new Vector3(-0.14f, 0.04f, 0.04f));
                RequestArmIk(earTarget, -_rig.Root.right + _rig.Root.forward * 0.4f, isLeft: true);
            }
            else if ((input.Flags & CharacterAnimationFlags.IsConversingFaceToFace) != 0)
            {
                float gesture = Mathf.Sin(_breathClock * 3.8f) * 20f;
                _rig.Chest.localRotation = Quaternion.Euler(3f, Mathf.Sin(_breathClock * 1.5f) * 8f, 0f);
                _rig.LeftUpperArm.localRotation = Quaternion.Euler(-38f + gesture * 0.5f, 16f, -12f);
                _rig.LeftForearm.localRotation = Quaternion.Euler(-52f + gesture, 0f, 0f);
            }
        }

        private void ApplyProneCrawlPose(in HumanoidAnimationInput input, AnimationPolishConfig cfg, float dt)
        {
            IsProneCrawlPoseActive = true;

            Vector3 planarVel = new Vector3(input.WorldVelocity.x, 0f, input.WorldVelocity.z);
            float speed = planarVel.magnitude;
            bool upperInjured = input.UpperLimbSeverity != LimbInjurySeverity.Intact
                || (input.Flags & CharacterAnimationFlags.IsUpperLimbInjured) != 0;
            bool lowerInjured = input.LowerLimbSeverity != LimbInjurySeverity.Intact
                || (input.Flags & CharacterAnimationFlags.IsLimping) != 0;

            float moveBlend = Mathf.Clamp01(speed / 0.55f);
            if (speed > 0.04f)
            {
                _crawlPhase += speed * 5.2f * dt;
            }

            // Coordinated drop-to-one-knee & hand-brace transition curve when entering Prone
            float dropBrace01 = (_isTransitioningIntoProne && _proneTransitionTimer > 0.001f)
                ? Mathf.Clamp01(_proneTransitionTimer / Mathf.Max(0.05f, cfg.StanceTransitionBlendDurationSec))
                : 0f;

            float sinCrawl = Mathf.Sin(_crawlPhase);
            float cosCrawl = Mathf.Cos(_crawlPhase);
            float breath = Mathf.Sin(_breathClock * 2.0f) * (cfg.IdleBreathingAmplitude > 0.1f ? cfg.IdleBreathingAmplitude : 1.6f);

            float lateralSway = sinCrawl * 0.04f * moveBlend;
            float targetPelvisY = 0.21f + Mathf.Abs(cosCrawl) * 0.015f * moveBlend + (dropBrace01 * 0.22f);
            float smoothedPelvisY = _pelvisHeightSpring.Step(targetPelvisY, cfg.PelvisHeightSpringStiffness, cfg.PelvisHeightSpringDamping, dt);

            float torsoRoll = sinCrawl * (upperInjured ? 11f : 7f) * moveBlend + (upperInjured ? -5f : 0f);
            float torsoYaw = -sinCrawl * 8f * moveBlend;
            float bodyLayPitch = Mathf.Lerp(84f, 44f, dropBrace01);

            _rig.Pelvis.localPosition = new Vector3(lateralSway, smoothedPelvisY, 0f);
            CurrentPelvisLocalY = targetPelvisY;
            _rig.Pelvis.localRotation = Quaternion.Euler(bodyLayPitch, torsoYaw, torsoRoll);

            float spinePitch = -14f + breath;
            _rig.Spine.localRotation = Quaternion.Euler(spinePitch, torsoYaw * 0.5f, -torsoRoll * 0.4f);
            _rig.Chest.localRotation = Quaternion.Euler(-12f, 0f, 0f);
            CurrentSpinePitchDegrees = bodyLayPitch + spinePitch;
            CurrentSpineRollDegrees = torsoRoll;

            float aimPitch = _headPitchSpring.Step(Mathf.Clamp(input.AimPitchDegrees * 0.35f, -18f, 22f), cfg.HeadLookSpringStiffness, cfg.HeadLookSpringDamping, dt);
            _rig.Neck.localRotation = Quaternion.Euler(Mathf.Lerp(-46f, -20f, dropBrace01), 0f, 0f);
            _rig.Head.localRotation = Quaternion.Euler(-18f + aimPitch, 0f, 0f);

            // Multi-frequency upper limb tremor + alternating elbow-pull synchronized with displacement
            float tremorX = upperInjured ? (Mathf.Sin(_tremorClock * 17f) * 4.5f + Mathf.Sin(_tremorClock * 6.8f) * 2.2f) : 0f;
            float leftArmReach = sinCrawl * 28f * moveBlend;
            float rightArmReach = -sinCrawl * (upperInjured ? 16f : 28f) * moveBlend;

            _rig.LeftUpperArm.localRotation = Quaternion.Euler(Mathf.Lerp(-118f, -72f, dropBrace01) + leftArmReach + tremorX, 18f, -24f - sinCrawl * 10f * moveBlend);
            _rig.LeftForearm.localRotation = Quaternion.Euler(-58f - Mathf.Max(0f, -sinCrawl) * 26f * moveBlend, 14f, 0f);
            _rig.RightUpperArm.localRotation = Quaternion.Euler(Mathf.Lerp(-116f, -72f, dropBrace01) + rightArmReach - tremorX, -18f, 24f + sinCrawl * 10f * moveBlend);
            _rig.RightForearm.localRotation = Quaternion.Euler(-60f - Mathf.Max(0f, sinCrawl) * 26f * moveBlend, -14f, 0f);

            // Contralateral knee-drive synced to elbow pull (with drop-to-one-knee brace during entry)
            float leftLegDrive = Mathf.Max(0f, -sinCrawl) * moveBlend;
            float rightLegDrive = Mathf.Max(0f, sinCrawl) * moveBlend * (lowerInjured ? 0.35f : 1f);

            _rig.LeftThigh.localRotation = Quaternion.Euler(-6f - leftLegDrive * 38f - dropBrace01 * 56f, -8f - leftLegDrive * 24f, -10f - leftLegDrive * 16f);
            _rig.LeftShin.localRotation = Quaternion.Euler(14f + leftLegDrive * 52f + dropBrace01 * 84f, 0f, 0f);
            _rig.LeftFoot.localRotation = Quaternion.Euler(28f, 0f, 0f);

            _rig.RightThigh.localRotation = Quaternion.Euler(-6f - rightLegDrive * 38f - dropBrace01 * 22f, 8f + rightLegDrive * 24f, 10f + rightLegDrive * 16f);
            _rig.RightShin.localRotation = Quaternion.Euler(14f + rightLegDrive * 52f + dropBrace01 * 64f, 0f, 0f);
            _rig.RightFoot.localRotation = Quaternion.Euler(28f, 0f, 0f);
        }

        private void ApplyAirbornePose(in HumanoidAnimationInput input, AnimationPolishConfig cfg, float dt)
        {
            Vector3 localVel = Quaternion.Inverse(input.WorldRotation) * input.WorldVelocity;
            float takeoffExt = _jumpTakeoffTimer > 0f ? Mathf.Clamp01(_jumpTakeoffTimer / 0.14f) : 0f;
            bool rising = input.WorldVelocity.y > 0.2f;

            float targetPitch = Mathf.Clamp(localVel.z * 3.2f, -16f, 20f) + 8f - (takeoffExt * 10f);
            float targetRoll = Mathf.Clamp(-localVel.x * 3.8f, -18f, 18f);
            float smoothedPitch = _torsoPitchSpring.Step(targetPitch, cfg.TorsoLeanSpringStiffness, cfg.TorsoLeanSpringDamping, dt);
            float smoothedRoll = _torsoRollSpring.Step(targetRoll, cfg.TorsoLeanSpringStiffness, cfg.TorsoLeanSpringDamping, dt);

            float targetPelvisY = ArticulatedHumanoidRig.PelvisRestHeight + (rising ? 0.06f : -0.04f) - (takeoffExt * 0.08f);
            float smoothedPelvisY = _pelvisHeightSpring.Step(targetPelvisY, cfg.PelvisHeightSpringStiffness, cfg.PelvisHeightSpringDamping, dt);
            _rig.Pelvis.localPosition = new Vector3(0f, smoothedPelvisY, 0f);
            CurrentPelvisLocalY = targetPelvisY;

            _rig.Spine.localRotation = Quaternion.Euler(smoothedPitch, 0f, smoothedRoll);
            CurrentSpinePitchDegrees = targetPitch;
            CurrentSpineRollDegrees = targetRoll;

            // Spring-extension takeoff -> athletic mid-air tuck & counter-balance legs
            float tuckFactor = 1f - takeoffExt * 0.6f;
            _rig.LeftThigh.localRotation = Quaternion.Euler((rising ? -44f : -28f) * tuckFactor, 0f, 0f);
            _rig.LeftShin.localRotation = Quaternion.Euler((rising ? 70f : 44f) * tuckFactor, 0f, 0f);
            _rig.LeftFoot.localRotation = Quaternion.Euler(rising ? 22f : -10f, 0f, 0f);
            _rig.RightThigh.localRotation = Quaternion.Euler((rising ? -14f : -38f) * tuckFactor, 0f, 0f);
            _rig.RightShin.localRotation = Quaternion.Euler((rising ? 26f : 58f) * tuckFactor, 0f, 0f);
            _rig.RightFoot.localRotation = Quaternion.Euler(rising ? 18f : -8f, 0f, 0f);

            _rig.LeftUpperArm.localRotation = Quaternion.Euler(-45f - takeoffExt * 18f, 14f, -22f);
            _rig.LeftForearm.localRotation = Quaternion.Euler(-45f, 0f, 0f);
            _rig.RightUpperArm.localRotation = Quaternion.Euler(-52f - takeoffExt * 14f, -10f, 18f);
            _rig.RightForearm.localRotation = Quaternion.Euler(-35f, 0f, 0f);
        }

        private void ApplyCoverPose(in HumanoidAnimationInput input, AnimationPolishConfig cfg, float dt)
        {
            bool lowCover = input.CoverState == CoverAttachmentState.LowCover || input.SubState == CharacterSubState.CoverLowCrouch;
            bool transitioning = input.SubState == CharacterSubState.CoverToCoverMove;
            bool peeking = input.LeanDirection != LeanDirection.None;
            bool upperInjured = input.UpperLimbSeverity != LimbInjurySeverity.Intact
                || (input.Flags & CharacterAnimationFlags.IsUpperLimbInjured) != 0;

            // Dynamic Cover Height Compression smoothed via second-order spring-damper
            float targetHeight = input.CoverCompressedHeightMeters > 0.35f
                ? input.CoverCompressedHeightMeters
                : (lowCover ? 0.98f : 1.80f);
            float compression01 = lowCover && !peeking
                ? Mathf.Clamp01((1.45f - targetHeight) / 0.85f)
                : (transitioning ? 0.65f : 0f);

            float targetPelvisY = lowCover || transitioning
                ? Mathf.Lerp(ArticulatedHumanoidRig.PelvisRestHeight - 0.24f, 0.28f, compression01)
                : ArticulatedHumanoidRig.PelvisRestHeight - 0.05f;

            if (input.LeanDirection == LeanDirection.Up && lowCover)
            {
                targetPelvisY = ArticulatedHumanoidRig.PelvisRestHeight - 0.12f;
            }

            // Smooth spring-damper Left <-> Right torso/shoulder pivot (eliminates abrupt flips!)
            float targetFacingSign = input.CoverFacing == CoverFacingDirection.Left ? -1f : 1f;
            float smoothedFacingSign = _coverFacingSpring.Step(targetFacingSign, cfg.CoverPivotSpringStiffness, cfg.CoverPivotSpringDamping, dt);

            float lateralShuffleSpeed = input.CoverLateralSpeed;
            if (transitioning)
            {
                _stridePhase += 11f * dt;
            }
            else if (lateralShuffleSpeed > 0.06f && !peeking)
            {
                _stridePhase += lateralShuffleSpeed * 4.4f * dt;
            }

            float strideSin = Mathf.Sin(_stridePhase);
            float shuffleBlend = !transitioning && !peeking ? Mathf.Clamp01(lateralShuffleSpeed / 1.4f) : 0f;
            targetPelvisY += Mathf.Abs(strideSin) * 0.025f * shuffleBlend;

            float smoothedPelvisY = _pelvisHeightSpring.Step(targetPelvisY, cfg.PelvisHeightSpringStiffness, cfg.PelvisHeightSpringDamping, dt);
            _rig.Pelvis.localPosition = new Vector3(0f, smoothedPelvisY, 0f);
            CurrentPelvisLocalY = targetPelvisY;

            float coverBackYaw = !peeking && !transitioning ? (-22f * smoothedFacingSign) : 0f;
            float targetLeanRoll = 0f;
            if (input.LeanDirection == LeanDirection.Left) targetLeanRoll = 26f;
            else if (input.LeanDirection == LeanDirection.Right) targetLeanRoll = -26f;

            float targetSpinePitch = lowCover && !peeking
                ? Mathf.Lerp(18f, 54f, compression01)
                : (transitioning ? 34f : 6f);
            if (input.LeanDirection == LeanDirection.Up) targetSpinePitch = 8f;

            float smoothedPitch = _torsoPitchSpring.Step(targetSpinePitch, cfg.TorsoLeanSpringStiffness, cfg.TorsoLeanSpringDamping, dt);
            float smoothedRoll = _torsoRollSpring.Step(targetLeanRoll, cfg.TorsoLeanSpringStiffness, cfg.TorsoLeanSpringDamping, dt);

            _rig.Spine.localRotation = Quaternion.Euler(smoothedPitch, coverBackYaw, smoothedRoll);
            CurrentSpinePitchDegrees = targetSpinePitch;
            CurrentSpineRollDegrees = targetLeanRoll;

            float targetHeadPitch = !peeking && lowCover ? Mathf.Lerp(-8f, -24f, compression01) : Mathf.Clamp(input.AimPitchDegrees * 0.45f, -30f, 30f);
            float targetHeadYaw = !peeking && !transitioning ? (16f * smoothedFacingSign) : 0f;
            float smoothedHeadPitch = _headPitchSpring.Step(targetHeadPitch, cfg.HeadLookSpringStiffness, cfg.HeadLookSpringDamping, dt);
            float smoothedHeadYaw = _headYawSpring.Step(targetHeadYaw, cfg.HeadLookSpringStiffness, cfg.HeadLookSpringDamping, dt);
            _rig.Head.localRotation = Quaternion.Euler(smoothedHeadPitch, smoothedHeadYaw, 0f);

            float kneeBend = lowCover || transitioning ? Mathf.Lerp(58f, 108f, compression01) : 14f;
            if (transitioning)
            {
                _rig.LeftThigh.localRotation = Quaternion.Euler(-28f - strideSin * 30f, 0f, 0f);
                _rig.RightThigh.localRotation = Quaternion.Euler(-28f + strideSin * 30f, 0f, 0f);
            }
            else if (shuffleBlend > 0.05f)
            {
                float baseThigh = lowCover ? Mathf.Lerp(-36f, -72f, compression01) : -10f;
                float stepSwing = strideSin * 20f * shuffleBlend;
                _rig.LeftThigh.localRotation = Quaternion.Euler(baseThigh - stepSwing, 0f, 0f);
                _rig.RightThigh.localRotation = Quaternion.Euler(baseThigh + stepSwing, 0f, 0f);
            }
            else
            {
                float baseThigh = lowCover ? Mathf.Lerp(-36f, -74f, compression01) : -8f;
                _rig.LeftThigh.localRotation = Quaternion.Euler(baseThigh, 0f, 0f);
                _rig.RightThigh.localRotation = Quaternion.Euler(baseThigh, 0f, 0f);
            }
            _rig.LeftShin.localRotation = Quaternion.Euler(kneeBend, 0f, 0f);
            _rig.RightShin.localRotation = Quaternion.Euler(kneeBend, 0f, 0f);

            if (peeking)
            {
                float aimPitch = _weaponAimPitchSpring.Step(Mathf.Clamp(input.AimPitchDegrees * 0.6f, -35f, 35f), cfg.WeaponAimSpringStiffness, cfg.WeaponAimSpringDamping, dt);
                float tremorX = upperInjured ? (Mathf.Sin(_tremorClock * 18.5f) * 4.5f + Mathf.Sin(_tremorClock * 7.1f) * 2.2f) : 0f;
                float tremorY = upperInjured ? (Mathf.Cos(_tremorClock * 13.0f) * 3.8f + Mathf.Cos(_tremorClock * 5.7f) * 1.9f) : 0f;
                _rig.RightUpperArm.localRotation = Quaternion.Euler(-66f + aimPitch + tremorX, -8f + tremorY, 6f);
                _rig.RightForearm.localRotation = Quaternion.Euler(-24f, -8f, 0f);
                _rig.LeftUpperArm.localRotation = Quaternion.Euler(-58f + aimPitch + tremorX * 0.7f, 22f + tremorY, -8f);
                _rig.LeftForearm.localRotation = Quaternion.Euler(-38f, 16f, 0f);
            }
            else
            {
                _rig.RightUpperArm.localRotation = Quaternion.Euler(-34f, -22f * smoothedFacingSign, 12f);
                _rig.RightForearm.localRotation = Quaternion.Euler(-76f, -15f, 0f);
                _rig.LeftUpperArm.localRotation = Quaternion.Euler(-28f, 24f * smoothedFacingSign, -12f);
                _rig.LeftForearm.localRotation = Quaternion.Euler(-72f, 15f, 0f);
            }
        }

        private void ApplyTraversalPose(in HumanoidAnimationInput input, float dt)
        {
            _targetWeaponVisible = false;
            bool upperInjured = input.UpperLimbSeverity != LimbInjurySeverity.Intact
                || (input.Flags & CharacterAnimationFlags.IsUpperLimbInjured) != 0;
            float strainAsymmetry = upperInjured ? 0.09f * Mathf.Sin(_tremorClock * 6.5f) : 0f;

            Vector3 fwd = _rig.Root.forward;
            Vector3 right = _rig.Root.right;
            Vector3 up = Vector3.up;

            // 2-Player Co-op Boost: synchronized two-hand boost cradle (booster) & step-up/overhead reach (climber)
            if (input.SubState == CharacterSubState.CoopBoostPrepare || input.SubState == CharacterSubState.CoopBoostLaunch)
            {
                float liftWave = Mathf.Sin(Mathf.Clamp01(input.NormalizedActionProgress) * Mathf.PI);
                _rig.Pelvis.localPosition = new Vector3(0f, ArticulatedHumanoidRig.PelvisRestHeight - 0.34f + liftWave * 0.16f, 0f);
                CurrentPelvisLocalY = _rig.Pelvis.localPosition.y;
                _rig.Spine.localRotation = Quaternion.Euler(26f - liftWave * 14f, 0f, 0f);
                CurrentSpinePitchDegrees = 26f - liftWave * 14f;
                _rig.LeftThigh.localRotation = Quaternion.Euler(-56f, 0f, 0f);
                _rig.LeftShin.localRotation = Quaternion.Euler(84f, 0f, 0f);
                _rig.RightThigh.localRotation = Quaternion.Euler(-36f, 0f, 0f);
                _rig.RightShin.localRotation = Quaternion.Euler(74f, 0f, 0f);

                Vector3 cradleTarget = _rig.Pelvis.position + fwd * 0.36f + up * (-0.08f + liftWave * 0.42f);
                RequestArmIk(cradleTarget - right * 0.08f, -fwd - right, isLeft: true);
                RequestArmIk(cradleTarget + right * 0.08f, -fwd + right, isLeft: false);
                return;
            }

            if (input.SubState == CharacterSubState.CoopBoostReceive)
            {
                float p = Mathf.Clamp01(input.NormalizedActionProgress);
                _rig.Pelvis.localPosition = new Vector3(0f, ArticulatedHumanoidRig.PelvisRestHeight + p * 0.18f, 0f);
                CurrentPelvisLocalY = _rig.Pelvis.localPosition.y;
                _rig.Spine.localRotation = Quaternion.Euler(-8f + p * 14f, 0f, 0f);
                CurrentSpinePitchDegrees = -8f + p * 14f;

                Vector3 overheadReach = _rig.Chest.position + fwd * 0.32f + up * (0.48f + p * 0.20f);
                RequestArmIk(overheadReach - right * 0.18f, -fwd - right, isLeft: true);
                RequestArmIk(overheadReach + right * 0.18f, -fwd + right, isLeft: false);

                Vector3 boostStepFoot = _rig.Pelvis.position + fwd * 0.16f - up * (0.58f - p * 0.24f);
                RequestLegIk(boostStepFoot - right * 0.12f, fwd - right * 0.2f, isLeft: true);
                _rig.RightThigh.localRotation = Quaternion.Euler(-48f * p - 12f, 0f, 0f);
                _rig.RightShin.localRotation = Quaternion.Euler(68f * p + 24f, 0f, 0f);
                return;
            }

            // Overhead Horizontal Pipe Full-Body Arm-and-Leg Wrap Crawl (rhythmic alternating crawl along pipe!)
            if (input.SubState == CharacterSubState.OverheadPipeHang
                || input.SubState == CharacterSubState.OverheadPipeCrawl)
            {
                IsHorizontalPipeWrapPoseActive = true;
                float crawlRate = upperInjured ? 3.2f : 5.4f;
                if (input.TraversalSpeed > 0.05f) _stridePhase += input.TraversalSpeed * crawlRate * dt;
                float cycle = Mathf.Sin(_stridePhase);
                float moveAmt = input.TraversalSpeed > 0.05f ? 1f : 0f;
                float handReach = cycle * 0.22f * moveAmt;
                float legReach = -cycle * 0.20f * moveAmt;

                float bodyRoll = cycle * (upperInjured ? 10f : 6f) * moveAmt;
                _rig.Pelvis.localPosition = new Vector3(0f, 0.44f, 0f);
                CurrentPelvisLocalY = 0.44f;
                _rig.Pelvis.localRotation = Quaternion.Euler(-84f, 0f, bodyRoll);
                _rig.Spine.localRotation = Quaternion.Euler(12f, 0f, -bodyRoll * 0.4f);
                CurrentSpinePitchDegrees = 12f;
                CurrentSpineRollDegrees = bodyRoll;
                _rig.Head.localRotation = Quaternion.Euler(34f, 0f, 0f);

                Vector3 pipeCenter = input.IkAnchorWorldPosition.sqrMagnitude > 0.01f
                    ? new Vector3(_rig.Root.position.x, input.IkAnchorWorldPosition.y, _rig.Root.position.z)
                    : _rig.Root.position + up * Mathf.Max(0.68f, _lastAppliedPose.PelvisLocalPosition.y + 0.58f);

                Vector3 leftHandWrap = pipeCenter + fwd * (0.48f + handReach) - right * 0.09f + up * (0.04f + strainAsymmetry);
                Vector3 rightHandWrap = pipeCenter + fwd * (0.48f - handReach) + right * 0.09f + up * (0.04f - strainAsymmetry);
                RequestArmIk(leftHandWrap, -up - right * 0.7f, isLeft: true);
                RequestArmIk(rightHandWrap, -up + right * 0.7f, isLeft: false);

                Vector3 leftAnkleWrap = pipeCenter - fwd * (0.56f + legReach) - right * 0.07f + up * 0.06f;
                Vector3 rightAnkleWrap = pipeCenter - fwd * (0.56f - legReach) + right * 0.07f + up * 0.06f;
                RequestLegIk(leftAnkleWrap, -up - right * 0.9f, isLeft: true);
                RequestLegIk(rightAnkleWrap, -up + right * 0.9f, isLeft: false);
                return;
            }

            // Vertical Pipe Climb (alternating hand-over-hand & foot-brace with top-cap clamping)
            if (input.SubState == CharacterSubState.VerticalPipeClimb)
            {
                float climbRate = upperInjured ? 3.2f : 5.2f;
                if (input.TraversalSpeed > 0.05f) _stridePhase += input.TraversalSpeed * climbRate * dt;
                float climbCycle = Mathf.Sin(_stridePhase);
                float bodyTwist = climbCycle * (upperInjured ? 9f : 5.5f);

                _rig.Spine.localRotation = Quaternion.Euler(8f, bodyTwist, -bodyTwist * 0.4f);
                CurrentSpinePitchDegrees = 8f;
                CurrentSpineRollDegrees = -bodyTwist * 0.4f;

                Vector3 pipeAxisBase = _rig.Root.position + fwd * 0.28f;
                float maxHandY = input.IkAnchorWorldPosition.sqrMagnitude > 0.01f
                    ? input.IkAnchorWorldPosition.y
                    : _rig.Root.position.y + 1.65f;

                float leftHandY = Mathf.Min(maxHandY, _rig.Root.position.y + 1.48f + climbCycle * 0.16f + strainAsymmetry);
                float rightHandY = Mathf.Min(maxHandY, _rig.Root.position.y + 1.48f - climbCycle * 0.16f - strainAsymmetry);
                RequestArmIk(new Vector3(pipeAxisBase.x, leftHandY, pipeAxisBase.z) - right * 0.06f, -fwd - right, isLeft: true);
                RequestArmIk(new Vector3(pipeAxisBase.x, rightHandY, pipeAxisBase.z) + right * 0.06f, -fwd + right, isLeft: false);

                RequestLegIk(pipeAxisBase + up * (0.28f - climbCycle * 0.16f) - right * 0.08f, fwd - right * 0.4f, isLeft: true);
                RequestLegIk(pipeAxisBase + up * (0.28f + climbCycle * 0.16f) + right * 0.08f, fwd + right * 0.4f, isLeft: false);
                return;
            }

            // Low Obstacle Vault (fluid hurdle sweep)
            if (input.SubState == CharacterSubState.LowObstacleVault)
            {
                float p = Mathf.Clamp01(input.NormalizedActionProgress);
                float arc = Mathf.Sin(p * Mathf.PI);

                _rig.Pelvis.localPosition = new Vector3(0f, ArticulatedHumanoidRig.PelvisRestHeight + arc * 0.18f, 0f);
                CurrentPelvisLocalY = _rig.Pelvis.localPosition.y;
                _rig.Spine.localRotation = Quaternion.Euler(28f * (1f - p * 0.4f), 0f, -14f * arc);
                CurrentSpinePitchDegrees = 28f * (1f - p * 0.4f);
                CurrentSpineRollDegrees = -14f * arc;

                Vector3 vaultHandTarget = _rig.Pelvis.position + fwd * 0.28f + Vector3.down * (0.14f + p * 0.18f);
                RequestArmIk(vaultHandTarget - right * 0.16f, -fwd - right, isLeft: true);
                RequestArmIk(vaultHandTarget + right * 0.16f, -fwd + right, isLeft: false);

                _rig.LeftThigh.localRotation = Quaternion.Euler(-68f * arc - 16f, 0f, 0f);
                _rig.LeftShin.localRotation = Quaternion.Euler(96f * arc + 18f, 0f, 0f);
                _rig.RightThigh.localRotation = Quaternion.Euler(-52f * arc - 12f, 0f, 0f);
                _rig.RightShin.localRotation = Quaternion.Euler(84f * arc + 14f, 0f, 0f);
                return;
            }

            // High-Wall / Container / Roof / Pipe-to-Wall Top-Out Mantle (continuous fluid climb-over)
            if (input.SubState == CharacterSubState.HighWallMantle
                || input.SubState == CharacterSubState.LedgeMantle
                || input.SubState == CharacterSubState.HighWallTopOut
                || input.SubState == CharacterSubState.PipeToWallTopOut)
            {
                float p = Mathf.Clamp01(input.NormalizedActionProgress);
                float pullPhase = Mathf.Clamp01(p / 0.58f);
                float legDrivePhase = Mathf.Clamp01((p - 0.45f) / 0.55f);

                _rig.Spine.localRotation = Quaternion.Euler(22f + legDrivePhase * 14f - pullPhase * 4f, 0f, 0f);
                CurrentSpinePitchDegrees = 22f + legDrivePhase * 14f - pullPhase * 4f;

                float lipHeightOffset = Mathf.Lerp(0.46f, -0.20f, pullPhase);
                Vector3 lipCenter = _rig.Chest.position + fwd * 0.34f + up * lipHeightOffset;
                RequestArmIk(lipCenter - right * 0.22f + up * strainAsymmetry, -fwd - right, isLeft: true);
                RequestArmIk(lipCenter + right * 0.22f - up * strainAsymmetry, -fwd + right, isLeft: false);

                Vector3 driveFoot = _rig.Pelvis.position + fwd * (0.18f + legDrivePhase * 0.28f) + Vector3.down * Mathf.Lerp(0.68f, 0.24f, legDrivePhase);
                RequestLegIk(driveFoot - right * 0.14f, fwd, isLeft: true);
                _rig.RightThigh.localRotation = Quaternion.Euler(-22f - legDrivePhase * 34f, 0f, 0f);
                _rig.RightShin.localRotation = Quaternion.Euler(46f + legDrivePhase * 32f, 0f, 0f);
                return;
            }

            // Top-Down Edge Mount (careful backward step-over & hand-catch over roof/shelf edge)
            if (input.SubState == CharacterSubState.LedgeTopEdgeMount)
            {
                float p = Mathf.Clamp01(input.NormalizedActionProgress);
                float stepOverArc = Mathf.Sin(p * Mathf.PI);
                _rig.Spine.localRotation = Quaternion.Euler(Mathf.Lerp(34f, 10f, p), stepOverArc * 10f, 0f);
                CurrentSpinePitchDegrees = Mathf.Lerp(34f, 10f, p);

                Vector3 edgeLip = input.IkAnchorWorldPosition.sqrMagnitude > 0.01f
                    ? new Vector3(_rig.Root.position.x, input.IkAnchorWorldPosition.y, _rig.Root.position.z) + fwd * 0.28f
                    : _rig.Chest.position + fwd * 0.28f + up * Mathf.Lerp(-0.15f, 0.40f, p);

                RequestArmIk(ClampPointToWallFace(edgeLip - right * 0.20f + up * strainAsymmetry, in input), -fwd - right, isLeft: true);
                RequestArmIk(ClampPointToWallFace(edgeLip + right * 0.20f - up * strainAsymmetry, in input), -fwd + right, isLeft: false);

                Vector3 lowerFootBase = _rig.Root.position + fwd * Mathf.Lerp(0.10f, 0.30f, p);
                RequestLegIk(ClampPointToWallFace(lowerFootBase + up * Mathf.Lerp(0.48f, 0.24f, p) - right * 0.14f, in input), -fwd - right * 0.3f, isLeft: true);
                RequestLegIk(ClampPointToWallFace(lowerFootBase + up * Mathf.Lerp(0.32f, 0.22f, p) + right * 0.14f, in input), -fwd + right * 0.3f, isLeft: false);
                return;
            }

            // Single-Tier Ledge Drop-and-Catch (controlled drop + damped catch impact absorption)
            if (input.SubState == CharacterSubState.LedgeDropToLower)
            {
                float p = Mathf.Clamp01(input.NormalizedActionProgress);
                float catchImpact = Mathf.Clamp01((p - 0.62f) / 0.38f);
                float swing = _ledgeCatchSwingSpring.Value * 0.4f;
                _rig.Spine.localRotation = Quaternion.Euler(8f + catchImpact * 12f + swing, 0f, 0f);
                CurrentSpinePitchDegrees = 8f + catchImpact * 12f + swing;

                Vector3 catchLip = input.IkAnchorWorldPosition.sqrMagnitude > 0.01f
                    ? new Vector3(_rig.Root.position.x, input.IkAnchorWorldPosition.y, _rig.Root.position.z) + fwd * 0.30f
                    : _rig.Chest.position + fwd * 0.30f + up * Mathf.Lerp(0.58f, 0.36f, catchImpact);

                RequestArmIk(ClampPointToWallFace(catchLip - right * 0.21f + up * strainAsymmetry, in input), -fwd - right, isLeft: true);
                RequestArmIk(ClampPointToWallFace(catchLip + right * 0.21f - up * strainAsymmetry, in input), -fwd + right, isLeft: false);

                Vector3 impactFootBase = _rig.Root.position + fwd * (0.20f + catchImpact * 0.10f);
                RequestLegIk(ClampPointToWallFace(impactFootBase + up * (0.34f - catchImpact * 0.12f) - right * 0.14f, in input), -fwd - right * 0.35f, isLeft: true);
                RequestLegIk(ClampPointToWallFace(impactFootBase + up * (0.30f - catchImpact * 0.10f) + right * 0.14f, in input), -fwd + right * 0.35f, isLeft: false);
                return;
            }

            // Natural 90-Degree Corner Wrapping (Lead hand reaches around corner FIRST -> torso rotates -> trailing hand releases!)
            if (input.SubState == CharacterSubState.LedgeCornerWrap)
            {
                float p = Mathf.Clamp01(input.NormalizedActionProgress);
                float leadReachPhase = Mathf.Clamp01(p / 0.45f);
                float torsoFollowPhase = Mathf.Clamp01((p - 0.20f) / 0.60f);
                float trailFollowPhase = Mathf.Clamp01((p - 0.55f) / 0.45f);
                float pivotWave = Mathf.Sin(torsoFollowPhase * Mathf.PI);

                _rig.Spine.localRotation = Quaternion.Euler(10f, pivotWave * 22f, -pivotWave * 14f);
                CurrentSpinePitchDegrees = 10f;
                CurrentSpineRollDegrees = -pivotWave * 14f;

                Vector3 wrapEdge = input.IkAnchorWorldPosition.sqrMagnitude > 0.01f
                    ? new Vector3(_rig.Root.position.x, input.IkAnchorWorldPosition.y, _rig.Root.position.z) + fwd * 0.30f
                    : _rig.Chest.position + fwd * 0.30f + up * 0.38f;

                // Lead (right) hand reaches out & around the corner first; trailing (left) hand holds anchor then follows smoothly
                Vector3 leadHand = wrapEdge + right * (0.20f + leadReachPhase * 0.18f) + fwd * (leadReachPhase * 0.10f) - up * strainAsymmetry;
                Vector3 trailHand = wrapEdge - right * (0.22f - trailFollowPhase * 0.16f) + up * strainAsymmetry;
                RequestArmIk(trailHand, -fwd - right, isLeft: true);
                RequestArmIk(leadHand, -fwd + right, isLeft: false);

                Vector3 wrapFootBase = _rig.Root.position + fwd * (0.26f - pivotWave * 0.08f);
                RequestLegIk(wrapFootBase + up * 0.28f - right * 0.16f, -fwd - right * 0.4f, isLeft: true);
                RequestLegIk(wrapFootBase + up * 0.22f + right * 0.16f, -fwd + right * 0.4f, isLeft: false);
                return;
            }

            // Architectural Ledges & High-Wall Lip: Catch Swing Damping, Slow vs Rapid Shimmy, & Directional Ledge Jumps
            bool isHorizontalJump = input.SubState == CharacterSubState.LedgeHorizontalJump;
            bool isDynamicJump = input.SubState == CharacterSubState.LedgeDynamicJump || isHorizontalJump;
            bool isRapidShimmy = input.SubState == CharacterSubState.LedgeShimmy && input.TraversalSpeed > 0.7f;
            if (input.TraversalSpeed > 0.05f) _stridePhase += input.TraversalSpeed * (isRapidShimmy ? 6.5f : 3.2f) * dt;
            float shimmyWave = Mathf.Sin(_stridePhase);
            float shimmyAmp = isRapidShimmy ? 0.18f : 0.07f;

            Vector3 ledgeEdge = input.IkAnchorWorldPosition.sqrMagnitude > 0.01f && !isDynamicJump
                ? new Vector3(_rig.Root.position.x, input.IkAnchorWorldPosition.y, _rig.Root.position.z) + fwd * 0.30f
                : _rig.Chest.position + fwd * 0.32f + up * (isHorizontalJump ? 0.50f : (isDynamicJump ? 0.56f : 0.38f));

            Vector3 leftLedgeHand = ledgeEdge - right * (0.20f - shimmyWave * shimmyAmp) + up * (Mathf.Max(0f, shimmyWave) * (isRapidShimmy ? 0.07f : 0.02f) + strainAsymmetry);
            Vector3 rightLedgeHand = ledgeEdge + right * (0.20f + shimmyWave * shimmyAmp) + up * (Mathf.Max(0f, -shimmyWave) * (isRapidShimmy ? 0.07f : 0.02f) - strainAsymmetry);
            if (!isDynamicJump)
            {
                leftLedgeHand = ClampPointToWallFace(leftLedgeHand, in input);
                rightLedgeHand = ClampPointToWallFace(rightLedgeHand, in input);
            }
            RequestArmIk(leftLedgeHand, -fwd - right, isLeft: true);
            RequestArmIk(rightLedgeHand, -fwd + right, isLeft: false);

            if (isDynamicJump)
            {
                float p = Mathf.Clamp01(input.NormalizedActionProgress);
                float coilPhase = Mathf.Clamp01(1f - p / 0.25f);
                float arcWave = Mathf.Sin(p * Mathf.PI);
                float roll = isHorizontalJump ? 20f * arcWave : 0f;
                _rig.Spine.localRotation = Quaternion.Euler(14f + coilPhase * 12f, 0f, roll);
                CurrentSpinePitchDegrees = 14f + coilPhase * 12f;
                CurrentSpineRollDegrees = roll;
                _rig.LeftThigh.localRotation = Quaternion.Euler(-48f - coilPhase * 18f, 0f, 0f);
                _rig.LeftShin.localRotation = Quaternion.Euler(76f + coilPhase * 24f, 0f, 0f);
                _rig.RightThigh.localRotation = Quaternion.Euler(-22f - coilPhase * 14f, 0f, 0f);
                _rig.RightShin.localRotation = Quaternion.Euler(46f + coilPhase * 18f, 0f, 0f);
            }
            else
            {
                // Subtle damped pendulum body-swing on ledge catch + braced alternating foot steps against wall
                float catchSwing = _ledgeCatchSwingSpring.Value;
                _rig.Spine.localRotation = Quaternion.Euler(6f + catchSwing, 0f, shimmyWave * (isRapidShimmy ? 6f : 2.5f));
                CurrentSpinePitchDegrees = 6f + catchSwing;
                CurrentSpineRollDegrees = shimmyWave * (isRapidShimmy ? 6f : 2.5f);

                Vector3 wallFootBase = _rig.Root.position + fwd * 0.30f;
                Vector3 leftWallFoot = ClampPointToWallFace(wallFootBase + up * (0.24f + shimmyWave * 0.06f) - right * (0.14f - shimmyWave * shimmyAmp * 0.5f), in input);
                Vector3 rightWallFoot = ClampPointToWallFace(wallFootBase + up * (0.22f - shimmyWave * 0.06f) + right * (0.14f + shimmyWave * shimmyAmp * 0.5f), in input);
                RequestLegIk(leftWallFoot, -fwd - right * 0.35f, isLeft: true);
                RequestLegIk(rightWallFoot, -fwd + right * 0.35f, isLeft: false);
            }
        }

        private void ApplyFirstAidPose(in HumanoidAnimationInput input)
        {
            _targetWeaponVisible = false;
            bool isPartnerAssist = input.SubState == CharacterSubState.CoopAssistedBandaging
                || (input.Flags & CharacterAnimationFlags.IsCoopAssistingFirstAid) != 0;

            float pelvisY = ArticulatedHumanoidRig.PelvisRestHeight - 0.44f;
            _rig.Pelvis.localPosition = new Vector3(0f, pelvisY, 0f);
            CurrentPelvisLocalY = pelvisY;
            _rig.Spine.localRotation = Quaternion.Euler(28f, 0f, 0f);
            CurrentSpinePitchDegrees = 28f;
            _rig.Head.localRotation = Quaternion.Euler(24f, 0f, 0f);

            if (!isPartnerAssist && input.Stance == MovementStance.Prone)
            {
                // Propped low on one elbow while bandaging behind low cover in Prone
                _rig.Pelvis.localPosition = new Vector3(0f, 0.24f, 0f);
                CurrentPelvisLocalY = 0.24f;
                _rig.Pelvis.localRotation = Quaternion.Euler(74f, 0f, -12f);
                _rig.Spine.localRotation = Quaternion.Euler(-18f, 0f, 8f);
                _rig.LeftThigh.localRotation = Quaternion.Euler(-12f, -8f, -8f);
                _rig.LeftShin.localRotation = Quaternion.Euler(22f, 0f, 0f);
                _rig.RightThigh.localRotation = Quaternion.Euler(-12f, 8f, 8f);
                _rig.RightShin.localRotation = Quaternion.Euler(22f, 0f, 0f);
            }
            else
            {
                _rig.LeftThigh.localRotation = Quaternion.Euler(-76f, 0f, 0f);
                _rig.LeftShin.localRotation = Quaternion.Euler(105f, 0f, 0f);
                _rig.RightThigh.localRotation = Quaternion.Euler(-22f, 0f, 0f);
                _rig.RightShin.localRotation = Quaternion.Euler(96f, 0f, 0f);
            }

            // Cyclic limb-targeted wrapping/bandaging hand IK motion synchronized with First Aid progress
            float wrapAngle = input.NormalizedActionProgress * Mathf.PI * 10f;
            float wrapX = Mathf.Cos(wrapAngle) * 0.08f;
            float wrapY = Mathf.Sin(wrapAngle) * 0.06f;

            Vector3 bandageCenter;
            if (isPartnerAssist)
            {
                bandageCenter = _rig.Chest.position + _rig.Root.forward * 0.44f + Vector3.down * 0.22f;
            }
            else if (input.FirstAidTargetRegion == LimbRegion.LowerLimb || input.LowerLimbSeverity != LimbInjurySeverity.Intact)
            {
                bandageCenter = _rig.RightThigh.position + _rig.Root.forward * 0.18f + Vector3.down * 0.14f;
            }
            else
            {
                bandageCenter = _rig.Chest.position + _rig.Root.forward * 0.28f + Vector3.down * 0.06f;
            }

            RequestArmIk(bandageCenter + _rig.Root.right * (-0.06f + wrapX) + Vector3.up * wrapY, -_rig.Root.forward - _rig.Root.right, isLeft: true);
            RequestArmIk(bandageCenter + _rig.Root.right * (0.06f - wrapX) - Vector3.up * wrapY, -_rig.Root.forward + _rig.Root.right, isLeft: false);
        }

        private void ApplyAiReviveAllyPose(in HumanoidAnimationInput input)
        {
            IsAiRevivePoseActive = true;
            _targetWeaponVisible = true;

            // Knee-down beside unconscious comrade with rhythmic two-hand shoulder-shake revive motion
            float pelvisY = ArticulatedHumanoidRig.PelvisRestHeight - 0.42f;
            _rig.Pelvis.localPosition = new Vector3(0f, pelvisY, 0f);
            CurrentPelvisLocalY = pelvisY;
            _rig.Spine.localRotation = Quaternion.Euler(34f, 0f, 0f);
            CurrentSpinePitchDegrees = 34f;
            _rig.Head.localRotation = Quaternion.Euler(28f, 0f, 0f);

            _rig.LeftThigh.localRotation = Quaternion.Euler(-74f, 0f, 0f);
            _rig.LeftShin.localRotation = Quaternion.Euler(102f, 0f, 0f);
            _rig.RightThigh.localRotation = Quaternion.Euler(-28f, 0f, 0f);
            _rig.RightShin.localRotation = Quaternion.Euler(94f, 0f, 0f);

            float shake = Mathf.Sin(_breathClock * 11f) * 0.07f;
            Vector3 shoulderCenter = _rig.Chest.position + _rig.Root.forward * 0.46f + Vector3.down * 0.30f;
            RequestArmIk(shoulderCenter - _rig.Root.right * 0.14f + _rig.Root.forward * shake, -_rig.Root.forward - _rig.Root.right, isLeft: true);
            RequestArmIk(shoulderCenter + _rig.Root.right * 0.14f - _rig.Root.forward * shake, -_rig.Root.forward + _rig.Root.right, isLeft: false);
        }

        private void ApplyNeutralizedPose(bool isUnconsciousNonLethal)
        {
            float c = Mathf.Clamp01(_neutralizedCollapseBlend);
            float pelvisY = Mathf.Lerp(ArticulatedHumanoidRig.PelvisRestHeight * 0.55f, 0.18f, c);
            _rig.Pelvis.localPosition = new Vector3(0f, pelvisY, 0f);
            CurrentPelvisLocalY = 0.18f;
            _rig.Pelvis.localRotation = Quaternion.Euler(86f * c, 0f, (isUnconsciousNonLethal ? 14f : -22f) * c);

            float chestBreath = isUnconsciousNonLethal ? Mathf.Sin(_breathClock * 2.2f) * 3.5f : 0f;
            _rig.Chest.localRotation = Quaternion.Euler(chestBreath, 0f, 0f);
            _rig.LeftUpperArm.localRotation = Quaternion.Euler(-20f, 0f, -38f);
            _rig.RightUpperArm.localRotation = Quaternion.Euler(-15f, 0f, 42f);
            _rig.LeftThigh.localRotation = Quaternion.Euler(8f, 0f, -8f);
            _rig.RightThigh.localRotation = Quaternion.Euler(-6f, 0f, 12f);
        }

        private void ApplyWakeUpStandUpPose(float recoveryRemaining01)
        {
            float t = Mathf.Clamp01(recoveryRemaining01);
            float pelvisY = Mathf.Lerp(ArticulatedHumanoidRig.PelvisRestHeight, 0.28f, t);
            _rig.Pelvis.localPosition = new Vector3(0f, pelvisY, 0f);
            CurrentPelvisLocalY = pelvisY;
            _rig.Pelvis.localRotation = Quaternion.Euler(55f * t, 0f, 0f);
            _rig.Spine.localRotation = Quaternion.Euler(28f * t, 0f, 0f);
            _rig.LeftThigh.localRotation = Quaternion.Euler(-55f * t, 0f, 0f);
            _rig.LeftShin.localRotation = Quaternion.Euler(90f * t, 0f, 0f);
            _rig.RightThigh.localRotation = Quaternion.Euler(-35f * t, 0f, 0f);
            _rig.RightShin.localRotation = Quaternion.Euler(75f * t, 0f, 0f);
        }

        private void RequestArmIk(Vector3 worldTarget, Vector3 poleDir, bool isLeft)
        {
            UsedHandIkLastUpdate = true;
            if (isLeft)
            {
                _leftHandIk.Request(worldTarget, poleDir);
                LastLeftHandIkTarget = worldTarget;
            }
            else
            {
                _rightHandIk.Request(worldTarget, poleDir);
                LastRightHandIkTarget = worldTarget;
            }
        }

        private void RequestLegIk(Vector3 worldTarget, Vector3 poleDir, bool isLeft)
        {
            UsedFootIkLastUpdate = true;
            if (isLeft)
            {
                _leftFootIk.Request(worldTarget, poleDir);
                LastLeftFootIkTarget = worldTarget;
            }
            else
            {
                _rightFootIk.Request(worldTarget, poleDir);
                LastRightFootIkTarget = worldTarget;
            }
        }

        private void ApplyRampedIkChannels(AnimationPolishConfig cfg, float dt)
        {
            float inSec = cfg.IkBlendInDurationSec > 0.01f ? cfg.IkBlendInDurationSec : 0.11f;
            float outSec = cfg.IkBlendOutDurationSec > 0.01f ? cfg.IkBlendOutDurationSec : 0.13f;

            float lw = _leftHandIk.AdvanceWeight(inSec, outSec, dt);
            if (lw > 0.001f)
            {
                ApplyBlendedArmIk(_rig.LeftUpperArm, _rig.LeftForearm, _leftHandIk.TargetWorldPosition, _leftHandIk.PoleWorldDirection, lw, isLeft: true);
            }

            float rw = _rightHandIk.AdvanceWeight(inSec, outSec, dt);
            if (rw > 0.001f)
            {
                ApplyBlendedArmIk(_rig.RightUpperArm, _rig.RightForearm, _rightHandIk.TargetWorldPosition, _rightHandIk.PoleWorldDirection, rw, isLeft: false);
            }

            float lfw = _leftFootIk.AdvanceWeight(inSec, outSec, dt);
            if (lfw > 0.001f)
            {
                ApplyBlendedLegIk(_rig.LeftThigh, _rig.LeftShin, _leftFootIk.TargetWorldPosition, _leftFootIk.PoleWorldDirection, lfw, isLeft: true);
            }

            float rfw = _rightFootIk.AdvanceWeight(inSec, outSec, dt);
            if (rfw > 0.001f)
            {
                ApplyBlendedLegIk(_rig.RightThigh, _rig.RightShin, _rightFootIk.TargetWorldPosition, _rightFootIk.PoleWorldDirection, rfw, isLeft: false);
            }
        }

        private void ApplyBlendedArmIk(Transform upperArm, Transform forearm, Vector3 worldTarget, Vector3 poleDir, float weight, bool isLeft)
        {
            TwoBoneIkSolution sol = TwoBoneIkSolver.Solve(
                upperArm.position,
                worldTarget,
                poleDir,
                ArticulatedHumanoidRig.UpperArmLength,
                ArticulatedHumanoidRig.ForearmLength);

            Quaternion ikUpper = TwoBoneIkSolver.AlignDownAxis(sol.UpperLimbDirection, _rig.Root.forward);
            Quaternion ikLower = TwoBoneIkSolver.AlignDownAxis(sol.LowerLimbDirection, _rig.Root.forward);

            upperArm.rotation = Quaternion.Slerp(upperArm.rotation, ikUpper, weight);
            forearm.rotation = Quaternion.Slerp(forearm.rotation, ikLower, weight);

            if (isLeft) LastLeftHandIkTarget = sol.EndEffectorWorldPosition;
            else LastRightHandIkTarget = sol.EndEffectorWorldPosition;
        }

        private void ApplyBlendedLegIk(Transform thigh, Transform shin, Vector3 worldTarget, Vector3 poleDir, float weight, bool isLeft)
        {
            TwoBoneIkSolution sol = TwoBoneIkSolver.Solve(
                thigh.position,
                worldTarget,
                poleDir,
                ArticulatedHumanoidRig.ThighLength,
                ArticulatedHumanoidRig.ShinLength);

            Quaternion ikUpper = TwoBoneIkSolver.AlignDownAxis(sol.UpperLimbDirection, _rig.Root.forward);
            Quaternion ikLower = TwoBoneIkSolver.AlignDownAxis(sol.LowerLimbDirection, _rig.Root.forward);

            thigh.rotation = Quaternion.Slerp(thigh.rotation, ikUpper, weight);
            shin.rotation = Quaternion.Slerp(shin.rotation, ikLower, weight);

            if (isLeft) LastLeftFootIkTarget = sol.EndEffectorWorldPosition;
            else LastRightFootIkTarget = sol.EndEffectorWorldPosition;
        }

        private static Vector3 ClampPointToWallFace(Vector3 worldTarget, in HumanoidAnimationInput input)
        {
            if (!input.HasLedgeWallFaceBounds)
            {
                return worldTarget;
            }

            Vector3 seg = input.LedgeWallP1 - input.LedgeWallP0;
            float faceWidth = seg.magnitude;
            if (faceWidth <= 0.02f)
            {
                return worldTarget;
            }

            Vector3 tangent = seg / faceWidth;
            float margin = input.HandIkVisualMargin > 0.01f ? input.HandIkVisualMargin : 0.12f;
            float minS = Mathf.Min(margin, faceWidth * 0.45f);
            float maxS = Mathf.Max(minS, faceWidth - margin);

            Vector3 rel = worldTarget - input.LedgeWallP0;
            float projS = Vector3.Dot(rel, tangent);
            float clampedS = Mathf.Clamp(projS, minS, maxS);
            return worldTarget + tangent * (clampedS - projS);
        }
    }
}
