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
    /// Zero-allocation full-body procedural &amp; 2-Bone IK humanoid animator covering every GDO v1.0 state:
    /// Locomotion profiles, Mid-air steering, High-Wall Mantle, Vertical/Overhead Pipes, Ledges,
    /// Co-op Boost, Cover &amp; Leaning, Limb Injuries (Limp/Stagger/Arm Tremor), Combat First Aid,
    /// AI Patrol/Alert scanning, Face-to-Face &amp; Radio gestures, and Lethal/Non-Lethal neutralization &amp; wake-up.
    /// </summary>
    public sealed class HumanoidProceduralAnimator
    {
        private readonly ArticulatedHumanoidRig _rig;

        private float _stridePhase;
        private float _breathClock;
        private float _tremorClock;
        private float _landingCompression;
        private float _neutralizedCollapseBlend;
        private float _wakeUpRecoveryTimer;
        private CharacterRootState _previousRootState = CharacterRootState.Grounded;
        private AgentVitalState _previousVitalState = AgentVitalState.Active;

        // Telemetry exposed for EditMode verification tests (zero allocations)
        public float CurrentPelvisLocalY { get; private set; } = ArticulatedHumanoidRig.PelvisRestHeight;
        public float CurrentSpinePitchDegrees { get; private set; }
        public float CurrentSpineRollDegrees { get; private set; }
        public bool UsedHandIkLastUpdate { get; private set; }
        public bool UsedFootIkLastUpdate { get; private set; }
        public bool IsHorizontalPipeWrapPoseActive { get; private set; }
        public Vector3 LastLeftHandIkTarget { get; private set; }
        public Vector3 LastRightHandIkTarget { get; private set; }
        public Vector3 LastLeftFootIkTarget { get; private set; }
        public Vector3 LastRightFootIkTarget { get; private set; }

        public HumanoidProceduralAnimator(ArticulatedHumanoidRig rig)
        {
            _rig = rig;
        }

        public void Evaluate(in HumanoidAnimationInput input, float deltaTime)
        {
            if (_rig == null || _rig.Root == null)
            {
                return;
            }

            float dt = Mathf.Clamp(deltaTime, 0f, 0.25f);
            _breathClock += dt;
            _tremorClock += dt;
            UsedHandIkLastUpdate = false;
            UsedFootIkLastUpdate = false;
            IsHorizontalPipeWrapPoseActive = false;

            // Detect landing impulse (Airborne -> Grounded) for responsive knee compression
            if (_previousRootState == CharacterRootState.Airborne && input.RootState == CharacterRootState.Grounded)
            {
                _landingCompression = 1f;
            }
            if (_landingCompression > 0f)
            {
                _landingCompression = Mathf.MoveTowards(_landingCompression, 0f, 5.5f * dt);
            }

            // Detect Non-Lethal wake-up transition (Unconscious -> Active) for visible stand-up recovery
            if (_previousVitalState == AgentVitalState.Unconscious && input.VitalState == AgentVitalState.Active)
            {
                _wakeUpRecoveryTimer = 1.0f;
            }
            if (_wakeUpRecoveryTimer > 0f)
            {
                _wakeUpRecoveryTimer = Mathf.MoveTowards(_wakeUpRecoveryTimer, 0f, 1.4f * dt);
            }

            _previousRootState = input.RootState;
            _previousVitalState = input.VitalState;

            // Sync Root world transform cleanly
            _rig.Root.SetPositionAndRotation(input.WorldPosition, input.WorldRotation);

            // Reset joint baselines before applying active layer
            ResetLocalJointBaselines();

            // 1. Neutralized AI poses (Lethal motionless vs Non-Lethal slumped with breathing)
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

            // 3. Combat First Aid & 2P Co-op Medical Support (kneeling behind cover, weapon holstered)
            if (input.RootState == CharacterRootState.FirstAid
                || (input.Flags & CharacterAnimationFlags.IsSelfBandaging) != 0
                || (input.Flags & CharacterAnimationFlags.IsCoopAssistingFirstAid) != 0)
            {
                ApplyFirstAidPose(in input);
                return;
            }

            // 4. Vertical Traversal, Parkour & Co-op Boost (with analytical 2-Bone Hand & Foot IK)
            if (input.RootState == CharacterRootState.Traversal)
            {
                ApplyTraversalPose(in input, dt);
                return;
            }

            // 5. Cover System & Peeking
            if (input.RootState == CharacterRootState.Cover)
            {
                ApplyCoverPose(in input, dt);
                return;
            }

            // 6. Airborne Jump & Active Mid-Air Steering
            if (input.RootState == CharacterRootState.Airborne)
            {
                ApplyAirbornePose(in input);
                return;
            }

            // 7. Grounded Locomotion (Idle, Stealth, Walk, Sprint, Limping, AI Patrol/Alert/Dialogue/Radio)
            ApplyGroundedLocomotionPose(in input, dt);
        }

        private void ResetLocalJointBaselines()
        {
            _rig.SetWeaponVisible(true);
            _rig.Pelvis.localPosition = new Vector3(0f, ArticulatedHumanoidRig.PelvisRestHeight, 0f);
            _rig.Pelvis.localRotation = Quaternion.identity;
            _rig.Spine.localRotation = Quaternion.identity;
            _rig.Chest.localRotation = Quaternion.identity;
            _rig.Neck.localRotation = Quaternion.identity;
            _rig.Head.localRotation = Quaternion.identity;
            _rig.LeftUpperArm.localRotation = Quaternion.identity;
            _rig.LeftForearm.localRotation = Quaternion.identity;
            _rig.RightUpperArm.localRotation = Quaternion.identity;
            _rig.RightForearm.localRotation = Quaternion.identity;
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

        private void ApplyGroundedLocomotionPose(in HumanoidAnimationInput input, float dt)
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

            // Advance stride cycle proportionally to real ground speed
            float cycleRate = isSprinting ? 3.2f : (isLimping ? 2.4f : 2.7f);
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

            // Pelvis elevation: crouch drop, landing knee compression, stride bob, and asymmetric limp hip dip
            float pelvisY = ArticulatedHumanoidRig.PelvisRestHeight;
            if (isCrouched) pelvisY -= 0.28f;
            pelvisY -= _landingCompression * 0.16f;
            pelvisY += Mathf.Abs(sinStride) * (isSprinting ? 0.065f : 0.03f) * moveBlend;

            float spinePitch = isSprinting ? 18f : (isCrouched ? 16f : 5f);
            float spineRoll = 0f;

            // Lower Limb (Legs) Injury: visible asymmetric limp & hip dip + blocked action stagger jolt
            if (isLimping)
            {
                float limpWave = Mathf.Max(0f, sinStride);
                pelvisY -= limpWave * 0.14f * Mathf.Clamp01(speed + 0.35f);
                spineRoll = -10f - (limpWave * 8f);
                spinePitch += 8f;
            }

            if ((input.Flags & CharacterAnimationFlags.IsBlockedActionStagger) != 0)
            {
                pelvisY -= 0.10f;
                spinePitch += 14f;
                spineRoll += 9f;
            }

            _rig.Pelvis.localPosition = new Vector3(0f, pelvisY, 0f);
            CurrentPelvisLocalY = pelvisY;

            // Leg articulation
            float strideAngle = isSprinting ? 48f : (isCrouched ? 28f : 32f);
            float baseKneeBend = (isCrouched ? 52f : 8f) + (_landingCompression * 38f);
            float leftThighPitch = (-sinStride * strideAngle * moveBlend) - (isCrouched ? 30f : 0f);
            float rightThighPitch = (sinStride * strideAngle * moveBlend) - (isCrouched ? 30f : 0f);
            float leftShinPitch = baseKneeBend + Mathf.Max(0f, -cosStride) * (isSprinting ? 55f : 28f) * moveBlend;
            float rightShinPitch = baseKneeBend + Mathf.Max(0f, cosStride) * (isSprinting ? 55f : 28f) * moveBlend;

            if (isLimping)
            {
                // Stiffened/dragged injured right leg with reduced stride & bent compensating left leg
                rightThighPitch *= 0.35f;
                rightShinPitch = 14f;
                leftShinPitch += 16f;
            }

            _rig.LeftThigh.localRotation = Quaternion.Euler(leftThighPitch, 0f, 0f);
            _rig.LeftShin.localRotation = Quaternion.Euler(leftShinPitch, 0f, 0f);
            _rig.RightThigh.localRotation = Quaternion.Euler(rightThighPitch, 0f, 0f);
            _rig.RightShin.localRotation = Quaternion.Euler(rightShinPitch, 0f, 0f);

            // Spine, chest & breathing
            float breath = Mathf.Sin(_breathClock * 2.1f) * 1.4f;
            _rig.Spine.localRotation = Quaternion.Euler(spinePitch + breath, 0f, spineRoll);
            CurrentSpinePitchDegrees = spinePitch;
            CurrentSpineRollDegrees = spineRoll;

            // Head look pitch & AI scanning / conversational gestures
            float headYaw = 0f;
            float headPitch = Mathf.Clamp(input.AimPitchDegrees * 0.55f, -35f, 35f);
            if (!input.IsPlayerCharacter)
            {
                if (input.AlertTier == AIAlertTier.Suspicious || input.AlertTier == AIAlertTier.Alerted)
                {
                    headYaw = Mathf.Sin(_breathClock * 2.4f) * 32f; // Active alert sector scanning
                }
                else if ((input.Flags & CharacterAnimationFlags.IsConversingFaceToFace) != 0)
                {
                    headPitch += Mathf.Sin(_breathClock * 4.2f) * 9f; // Conversational head nod
                    headYaw = Mathf.Sin(_breathClock * 1.7f) * 12f;
                }
            }
            _rig.Head.localRotation = Quaternion.Euler(headPitch, headYaw, 0f);

            // Arm & Weapon Posture
            bool weaponRaised = input.IsPlayerCharacter
                ? !isSprinting
                : (input.AlertTier >= AIAlertTier.Suspicious || (input.Flags & CharacterAnimationFlags.IsWeaponRaised) != 0);

            if (isSprinting)
            {
                // Full athletic sprint arm pump
                float armSwing = sinStride * 46f;
                _rig.LeftUpperArm.localRotation = Quaternion.Euler(armSwing, 0f, -6f);
                _rig.LeftForearm.localRotation = Quaternion.Euler(-55f, 0f, 0f);
                _rig.RightUpperArm.localRotation = Quaternion.Euler(-armSwing * 0.7f - 18f, 0f, 6f);
                _rig.RightForearm.localRotation = Quaternion.Euler(-65f, 0f, 0f);
            }
            else if (weaponRaised)
            {
                // Tactical ready / aiming stance + visible Upper Limb tremor when arms are injured
                float aimPitchOffset = Mathf.Clamp(input.AimPitchDegrees * 0.6f, -40f, 40f);
                float tremorX = 0f;
                float tremorY = 0f;
                if (upperInjured)
                {
                    tremorX = Mathf.Sin(_tremorClock * 18.5f) * 5.5f;
                    tremorY = Mathf.Cos(_tremorClock * 13.0f) * 4.5f;
                }

                _rig.RightUpperArm.localRotation = Quaternion.Euler(-62f + aimPitchOffset + tremorX, -8f + tremorY, 6f);
                _rig.RightForearm.localRotation = Quaternion.Euler(-28f, -10f, 0f);
                _rig.LeftUpperArm.localRotation = Quaternion.Euler(-56f + aimPitchOffset + tremorX * 0.7f, 24f + tremorY, -8f);
                _rig.LeftForearm.localRotation = Quaternion.Euler(-38f, 18f, 0f);
            }
            else
            {
                // Relaxed AI patrol walk (weapon lowered across torso)
                float walkSwing = sinStride * 16f * moveBlend;
                _rig.RightUpperArm.localRotation = Quaternion.Euler(-24f - walkSwing * 0.4f, -10f, 6f);
                _rig.RightForearm.localRotation = Quaternion.Euler(-38f, -8f, 0f);
                _rig.LeftUpperArm.localRotation = Quaternion.Euler(walkSwing - 10f, 12f, -6f);
                _rig.LeftForearm.localRotation = Quaternion.Euler(-28f, 8f, 0f);
            }

            // Conversational Continuity & Scheduled HQ Check-In gestures (GDO Sections 4.3 & 4.4)
            if ((input.Flags & CharacterAnimationFlags.IsRadioGesturing) != 0)
            {
                // Distinct left-hand-to-ear / shoulder-radio gesture via 2-Bone IK
                Vector3 earTarget = _rig.Head.position + (_rig.Root.rotation * new Vector3(-0.14f, 0.04f, 0.04f));
                ApplyArmIk(_rig.LeftUpperArm, _rig.LeftForearm, earTarget, -_rig.Root.right + _rig.Root.forward * 0.4f, isLeft: true);
            }
            else if ((input.Flags & CharacterAnimationFlags.IsConversingFaceToFace) != 0)
            {
                float gesture = Mathf.Sin(_breathClock * 3.8f) * 18f;
                _rig.LeftUpperArm.localRotation = Quaternion.Euler(-38f + gesture * 0.5f, 16f, -12f);
                _rig.LeftForearm.localRotation = Quaternion.Euler(-52f + gesture, 0f, 0f);
            }
        }

        private void ApplyAirbornePose(in HumanoidAnimationInput input)
        {
            // Transform horizontal velocity into character local space for directional mid-air steering tilt
            Vector3 localVel = Quaternion.Inverse(input.WorldRotation) * input.WorldVelocity;
            float pitchTilt = Mathf.Clamp(localVel.z * 3.2f, -16f, 20f);
            float rollTilt = Mathf.Clamp(-localVel.x * 3.8f, -18f, 18f);
            bool rising = input.WorldVelocity.y > 0.2f;

            _rig.Pelvis.localPosition = new Vector3(0f, ArticulatedHumanoidRig.PelvisRestHeight + (rising ? 0.05f : -0.04f), 0f);
            CurrentPelvisLocalY = _rig.Pelvis.localPosition.y;

            _rig.Spine.localRotation = Quaternion.Euler(pitchTilt + 8f, 0f, rollTilt);
            CurrentSpinePitchDegrees = pitchTilt + 8f;
            CurrentSpineRollDegrees = rollTilt;

            // Athletic jump tuck: front knee raised, rear leg extended
            _rig.LeftThigh.localRotation = Quaternion.Euler(rising ? -42f : -28f, 0f, 0f);
            _rig.LeftShin.localRotation = Quaternion.Euler(rising ? 68f : 44f, 0f, 0f);
            _rig.RightThigh.localRotation = Quaternion.Euler(rising ? -14f : -36f, 0f, 0f);
            _rig.RightShin.localRotation = Quaternion.Euler(rising ? 26f : 56f, 0f, 0f);

            // Stabilizing airborne arms
            _rig.LeftUpperArm.localRotation = Quaternion.Euler(-45f, 14f, -22f);
            _rig.LeftForearm.localRotation = Quaternion.Euler(-45f, 0f, 0f);
            _rig.RightUpperArm.localRotation = Quaternion.Euler(-52f, -10f, 18f);
            _rig.RightForearm.localRotation = Quaternion.Euler(-35f, 0f, 0f);
        }

        private void ApplyCoverPose(in HumanoidAnimationInput input, float dt)
        {
            bool lowCover = input.CoverState == CoverAttachmentState.LowCover || input.SubState == CharacterSubState.LowCoverAttached;
            bool transitioning = input.SubState == CharacterSubState.CoverTransitioning;

            float pelvisY = lowCover || transitioning
                ? ArticulatedHumanoidRig.PelvisRestHeight - 0.34f
                : ArticulatedHumanoidRig.PelvisRestHeight - 0.06f;

            if (input.LeanDirection == LeanDirection.Up && lowCover)
            {
                pelvisY += 0.24f; // Vertical peek over low cover
            }

            _rig.Pelvis.localPosition = new Vector3(0f, pelvisY, 0f);
            CurrentPelvisLocalY = pelvisY;

            // Rotate torso/shoulders cleanly against cover surface unless actively leaning out to aim/tag
            float coverBackYaw = input.LeanDirection == LeanDirection.None && !transitioning ? 35f : 0f;
            float leanRoll = 0f;
            if (input.LeanDirection == LeanDirection.Left) leanRoll = 26f;
            else if (input.LeanDirection == LeanDirection.Right) leanRoll = -26f;

            float spinePitch = lowCover ? 18f : 6f;
            if (input.LeanDirection == LeanDirection.Up) spinePitch = 8f;

            _rig.Spine.localRotation = Quaternion.Euler(spinePitch, coverBackYaw, leanRoll);
            CurrentSpinePitchDegrees = spinePitch;
            CurrentSpineRollDegrees = leanRoll;

            float kneeBend = lowCover || transitioning ? 62f : 14f;
            if (transitioning)
            {
                _stridePhase += 11f * dt;
                float s = Mathf.Sin(_stridePhase);
                _rig.LeftThigh.localRotation = Quaternion.Euler(-24f - s * 28f, 0f, 0f);
                _rig.RightThigh.localRotation = Quaternion.Euler(-24f + s * 28f, 0f, 0f);
            }
            else
            {
                _rig.LeftThigh.localRotation = Quaternion.Euler(lowCover ? -38f : -8f, 0f, 0f);
                _rig.RightThigh.localRotation = Quaternion.Euler(lowCover ? -38f : -8f, 0f, 0f);
            }
            _rig.LeftShin.localRotation = Quaternion.Euler(kneeBend, 0f, 0f);
            _rig.RightShin.localRotation = Quaternion.Euler(kneeBend, 0f, 0f);

            // Weapon raised when leaning/peeking, tucked tight when concealed behind cover
            if (input.LeanDirection != LeanDirection.None)
            {
                float aimPitch = Mathf.Clamp(input.AimPitchDegrees * 0.6f, -35f, 35f);
                _rig.RightUpperArm.localRotation = Quaternion.Euler(-66f + aimPitch, -8f, 6f);
                _rig.RightForearm.localRotation = Quaternion.Euler(-24f, -8f, 0f);
                _rig.LeftUpperArm.localRotation = Quaternion.Euler(-58f + aimPitch, 22f, -8f);
                _rig.LeftForearm.localRotation = Quaternion.Euler(-38f, 16f, 0f);
            }
            else
            {
                _rig.RightUpperArm.localRotation = Quaternion.Euler(-34f, -22f, 12f);
                _rig.RightForearm.localRotation = Quaternion.Euler(-76f, -15f, 0f);
                _rig.LeftUpperArm.localRotation = Quaternion.Euler(-28f, 24f, -12f);
                _rig.LeftForearm.localRotation = Quaternion.Euler(-72f, 15f, 0f);
            }
        }

        private void ApplyTraversalPose(in HumanoidAnimationInput input, float dt)
        {
            _rig.SetWeaponVisible(false); // Hands free to grip walls, pipes, and ledges
            bool upperInjured = input.UpperLimbSeverity != LimbInjurySeverity.Intact;
            float strainAsymmetry = upperInjured ? Mathf.Sin(_tremorClock * 11f) * 0.04f : 0f;

            Vector3 fwd = _rig.Root.forward;
            Vector3 right = _rig.Root.right;
            Vector3 up = Vector3.up;

            // 2-Player Co-op Boost stances (GDO Section 6)
            if (input.SubState == CharacterSubState.CoopBoostLaunch || input.SubState == CharacterSubState.CoopBoostPrepare)
            {
                // Lower operative braces in a knee-level cupped-hands boost stance against the wall
                _rig.Pelvis.localPosition = new Vector3(0f, ArticulatedHumanoidRig.PelvisRestHeight - 0.36f, 0f);
                CurrentPelvisLocalY = _rig.Pelvis.localPosition.y;
                _rig.Spine.localRotation = Quaternion.Euler(26f, 0f, 0f);
                _rig.LeftThigh.localRotation = Quaternion.Euler(-48f, 0f, 0f);
                _rig.LeftShin.localRotation = Quaternion.Euler(78f, 0f, 0f);
                _rig.RightThigh.localRotation = Quaternion.Euler(-36f, 0f, 0f);
                _rig.RightShin.localRotation = Quaternion.Euler(64f, 0f, 0f);

                Vector3 boostHandsCenter = _rig.Pelvis.position + fwd * 0.36f + Vector3.down * 0.14f;
                ApplyArmIk(_rig.LeftUpperArm, _rig.LeftForearm, boostHandsCenter - right * 0.08f, -fwd - right, isLeft: true);
                ApplyArmIk(_rig.RightUpperArm, _rig.RightForearm, boostHandsCenter + right * 0.08f, -fwd + right, isLeft: false);
                return;
            }

            if (input.SubState == CharacterSubState.CoopBoostReceive)
            {
                // Partner stepping up and driving upward onto the high ledge
                float p = input.NormalizedActionProgress;
                _rig.Pelvis.localPosition = new Vector3(0f, ArticulatedHumanoidRig.PelvisRestHeight + p * 0.45f, 0f);
                CurrentPelvisLocalY = _rig.Pelvis.localPosition.y;
                _rig.Spine.localRotation = Quaternion.Euler(14f, 0f, 0f);
                Vector3 reachTarget = _rig.Chest.position + up * 0.55f + fwd * 0.30f;
                ApplyArmIk(_rig.LeftUpperArm, _rig.LeftForearm, reachTarget - right * 0.18f, -fwd - right, isLeft: true);
                ApplyArmIk(_rig.RightUpperArm, _rig.RightForearm, reachTarget + right * 0.18f, -fwd + right, isLeft: false);
                _rig.LeftThigh.localRotation = Quaternion.Euler(-55f * (1f - p * 0.5f), 0f, 0f);
                _rig.LeftShin.localRotation = Quaternion.Euler(80f * (1f - p * 0.5f), 0f, 0f);
                return;
            }

            // Overhead Horizontal Pipe Full-Body Arm-and-Leg Wrap Crawl Pose (GDO Section 2.1):
            // Character lies horizontally parallel beneath the pipe, wrapping BOTH hands/arms AND
            // hooking BOTH legs/ankles around the overhead pipe, crawling smoothly as W/S is pressed.
            if (input.SubState == CharacterSubState.OverheadPipeHang
                || input.SubState == CharacterSubState.HorizontalPipeTraverse
                || input.SubState == CharacterSubState.OverheadPipeCrawl)
            {
                IsHorizontalPipeWrapPoseActive = true;
                bool moving = input.SubState == CharacterSubState.HorizontalPipeTraverse
                    || input.SubState == CharacterSubState.OverheadPipeCrawl
                    || input.TraversalSpeed > 0.05f;
                if (moving) _stridePhase += Mathf.Max(2.0f, input.TraversalSpeed * 4.8f) * dt;
                float crawlCycle = moving ? Mathf.Sin(_stridePhase) : Mathf.Sin(_breathClock * 1.4f) * 0.08f;
                float crawlRoll = moving ? Mathf.Cos(_stridePhase) * 6f : 0f;

                // Orient pelvis horizontally beneath the pipe: head/shoulders lead forward (+fwd),
                // chest/belly face UP (+up) toward the pipe, legs extend backward (-fwd) underneath the pipe.
                _rig.Pelvis.localPosition = new Vector3(0f, 0.26f, 0f);
                CurrentPelvisLocalY = 0.26f;
                _rig.Pelvis.localRotation = Quaternion.Euler(-84f, 180f, crawlRoll);
                _rig.Spine.localRotation = Quaternion.Euler(8f, 0f, -crawlRoll * 0.5f);
                _rig.Head.localRotation = Quaternion.Euler(28f, 0f, 0f);
                CurrentSpinePitchDegrees = -84f;
                CurrentSpineRollDegrees = crawlRoll;

                float pipeY = input.IkAnchorWorldPosition.sqrMagnitude > 0.01f
                    ? input.IkAnchorWorldPosition.y
                    : _rig.Root.position.y + 0.62f;
                Vector3 pipeCenter = new Vector3(_rig.Root.position.x, pipeY, _rig.Root.position.z);

                // Both hands/arms wrap upward around the overhead pipe ahead of the chest
                Vector3 leftGrip = pipeCenter + fwd * (0.46f + crawlCycle * 0.14f) - right * 0.10f + up * (0.06f + strainAsymmetry);
                Vector3 rightGrip = pipeCenter + fwd * (0.46f - crawlCycle * 0.14f) + right * 0.10f + up * (0.06f - strainAsymmetry);
                ApplyArmIk(_rig.LeftUpperArm, _rig.LeftForearm, leftGrip, -up * 0.45f - right * 0.85f - fwd * 0.2f, isLeft: true);
                ApplyArmIk(_rig.RightUpperArm, _rig.RightForearm, rightGrip, -up * 0.45f + right * 0.85f - fwd * 0.2f, isLeft: false);

                // Both legs/ankles hook upward and wrap around the overhead pipe behind the pelvis
                Vector3 leftAnkleHook = pipeCenter - fwd * (0.44f - crawlCycle * 0.13f) - right * 0.09f + up * 0.05f;
                Vector3 rightAnkleHook = pipeCenter - fwd * (0.44f + crawlCycle * 0.13f) + right * 0.09f + up * 0.05f;
                ApplyLegIk(_rig.LeftThigh, _rig.LeftShin, leftAnkleHook, up * 0.35f - right * 0.80f + fwd * 0.25f, isLeft: true);
                ApplyLegIk(_rig.RightThigh, _rig.RightShin, rightAnkleHook, up * 0.35f + right * 0.80f + fwd * 0.25f, isLeft: false);
                return;
            }

            // Vertical Pipe Climb: alternating hand-over-hand grip + foot-brace IK strictly clamped <= pipeTopY
            if (input.SubState == CharacterSubState.VerticalPipeClimb)
            {
                if (input.TraversalSpeed > 0.05f) _stridePhase += input.TraversalSpeed * 4.5f * dt;
                float climbCycle = input.TraversalSpeed > 0.05f ? Mathf.Sin(_stridePhase) : 0f;

                Vector3 pipeAxisBase = _rig.Root.position + fwd * 0.34f;
                float maxHandY = input.IkAnchorWorldPosition.sqrMagnitude > 0.01f
                    ? input.IkAnchorWorldPosition.y
                    : _rig.Root.position.y + 1.66f;

                float leftHandY = Mathf.Min(maxHandY, _rig.Root.position.y + 1.48f + climbCycle * 0.16f + strainAsymmetry);
                float rightHandY = Mathf.Min(maxHandY, _rig.Root.position.y + 1.48f - climbCycle * 0.16f - strainAsymmetry);
                Vector3 leftHandTarget = new Vector3(pipeAxisBase.x, leftHandY, pipeAxisBase.z) - right * 0.06f;
                Vector3 rightHandTarget = new Vector3(pipeAxisBase.x, rightHandY, pipeAxisBase.z) + right * 0.06f;
                ApplyArmIk(_rig.LeftUpperArm, _rig.LeftForearm, leftHandTarget, -fwd - right, isLeft: true);
                ApplyArmIk(_rig.RightUpperArm, _rig.RightForearm, rightHandTarget, -fwd + right, isLeft: false);

                Vector3 leftFootTarget = pipeAxisBase + up * (0.28f - climbCycle * 0.16f) - right * 0.08f;
                Vector3 rightFootTarget = pipeAxisBase + up * (0.28f + climbCycle * 0.16f) + right * 0.08f;
                ApplyLegIk(_rig.LeftThigh, _rig.LeftShin, leftFootTarget, fwd - right * 0.4f, isLeft: true);
                ApplyLegIk(_rig.RightThigh, _rig.RightShin, rightFootTarget, fwd + right * 0.4f, isLeft: false);
                return;
            }

            // Low Obstacle / Low Cover Quick Vault (Space Tap)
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
                ApplyArmIk(_rig.LeftUpperArm, _rig.LeftForearm, vaultHandTarget - right * 0.16f, -fwd - right, isLeft: true);
                ApplyArmIk(_rig.RightUpperArm, _rig.RightForearm, vaultHandTarget + right * 0.16f, -fwd + right, isLeft: false);

                // Tucked legs sweeping cleanly over the low obstacle
                _rig.LeftThigh.localRotation = Quaternion.Euler(-68f * arc - 16f, 0f, 0f);
                _rig.LeftShin.localRotation = Quaternion.Euler(96f * arc + 18f, 0f, 0f);
                _rig.RightThigh.localRotation = Quaternion.Euler(-52f * arc - 12f, 0f, 0f);
                _rig.RightShin.localRotation = Quaternion.Euler(84f * arc + 14f, 0f, 0f);
                return;
            }

            // High-Wall / Container / Roof / Pipe-to-Wall Top-Out Mantle (Two-Phase IK: pull up -> drive legs onto top lip)
            if (input.SubState == CharacterSubState.HighWallMantle
                || input.SubState == CharacterSubState.LedgeMantle
                || input.SubState == CharacterSubState.HighWallTopOut
                || input.SubState == CharacterSubState.PipeToWallTopOut)
            {
                float p = input.NormalizedActionProgress;
                float pullPhase = Mathf.Clamp01(p / 0.6f);
                float legDrivePhase = Mathf.Clamp01((p - 0.5f) / 0.5f);

                _rig.Spine.localRotation = Quaternion.Euler(22f + legDrivePhase * 12f, 0f, 0f);
                CurrentSpinePitchDegrees = 22f + legDrivePhase * 12f;

                float lipHeightOffset = Mathf.Lerp(0.45f, -0.18f, pullPhase);
                Vector3 lipCenter = _rig.Chest.position + fwd * 0.34f + up * lipHeightOffset;
                ApplyArmIk(_rig.LeftUpperArm, _rig.LeftForearm, lipCenter - right * 0.22f + up * strainAsymmetry, -fwd - right, isLeft: true);
                ApplyArmIk(_rig.RightUpperArm, _rig.RightForearm, lipCenter + right * 0.22f - up * strainAsymmetry, -fwd + right, isLeft: false);

                // Legs drive up onto the elevated surface in Phase B
                Vector3 driveFoot = _rig.Pelvis.position + fwd * (0.18f + legDrivePhase * 0.26f) + Vector3.down * Mathf.Lerp(0.68f, 0.26f, legDrivePhase);
                ApplyLegIk(_rig.LeftThigh, _rig.LeftShin, driveFoot - right * 0.14f, fwd, isLeft: true);
                _rig.RightThigh.localRotation = Quaternion.Euler(-22f - legDrivePhase * 30f, 0f, 0f);
                _rig.RightShin.localRotation = Quaternion.Euler(46f + legDrivePhase * 28f, 0f, 0f);
                return;
            }

            // Top-Down Edge Mount (lowering smoothly over walkable roof/platform edge into LedgeHang)
            if (input.SubState == CharacterSubState.LedgeTopEdgeMount)
            {
                float p = Mathf.Clamp01(input.NormalizedActionProgress);
                _rig.Spine.localRotation = Quaternion.Euler(Mathf.Lerp(32f, 10f, p), 0f, 0f);
                CurrentSpinePitchDegrees = Mathf.Lerp(32f, 10f, p);

                Vector3 edgeLip = input.IkAnchorWorldPosition.sqrMagnitude > 0.01f
                    ? new Vector3(_rig.Root.position.x, input.IkAnchorWorldPosition.y, _rig.Root.position.z) + fwd * 0.28f
                    : _rig.Chest.position + fwd * 0.28f + up * Mathf.Lerp(-0.15f, 0.40f, p);

                Vector3 leftMountHand = ClampPointToWallFace(edgeLip - right * 0.20f + up * strainAsymmetry, in input);
                Vector3 rightMountHand = ClampPointToWallFace(edgeLip + right * 0.20f - up * strainAsymmetry, in input);
                ApplyArmIk(_rig.LeftUpperArm, _rig.LeftForearm, leftMountHand, -fwd - right, isLeft: true);
                ApplyArmIk(_rig.RightUpperArm, _rig.RightForearm, rightMountHand, -fwd + right, isLeft: false);

                Vector3 lowerFootBase = _rig.Root.position + fwd * Mathf.Lerp(0.10f, 0.30f, p);
                Vector3 leftMountFoot = ClampPointToWallFace(lowerFootBase + up * Mathf.Lerp(0.45f, 0.24f, p) - right * 0.14f, in input);
                Vector3 rightMountFoot = ClampPointToWallFace(lowerFootBase + up * Mathf.Lerp(0.35f, 0.22f, p) + right * 0.14f, in input);
                ApplyLegIk(_rig.LeftThigh, _rig.LeftShin, leftMountFoot, -fwd - right * 0.3f, isLeft: true);
                ApplyLegIk(_rig.RightThigh, _rig.RightShin, rightMountFoot, -fwd + right * 0.3f, isLeft: false);
                return;
            }

            // Single-Tier Ledge Drop-and-Catch (controlled vertical drop with Hand/Foot IK impact absorption)
            if (input.SubState == CharacterSubState.LedgeDropToLower)
            {
                float p = Mathf.Clamp01(input.NormalizedActionProgress);
                float catchImpact = Mathf.Clamp01((p - 0.65f) / 0.35f);
                _rig.Spine.localRotation = Quaternion.Euler(8f + catchImpact * 10f, 0f, 0f);
                CurrentSpinePitchDegrees = 8f + catchImpact * 10f;

                Vector3 catchLip = input.IkAnchorWorldPosition.sqrMagnitude > 0.01f
                    ? new Vector3(_rig.Root.position.x, input.IkAnchorWorldPosition.y, _rig.Root.position.z) + fwd * 0.30f
                    : _rig.Chest.position + fwd * 0.30f + up * Mathf.Lerp(0.58f, 0.36f, catchImpact);

                Vector3 leftDropHand = ClampPointToWallFace(catchLip - right * 0.21f + up * strainAsymmetry, in input);
                Vector3 rightDropHand = ClampPointToWallFace(catchLip + right * 0.21f - up * strainAsymmetry, in input);
                ApplyArmIk(_rig.LeftUpperArm, _rig.LeftForearm, leftDropHand, -fwd - right, isLeft: true);
                ApplyArmIk(_rig.RightUpperArm, _rig.RightForearm, rightDropHand, -fwd + right, isLeft: false);

                Vector3 impactFootBase = _rig.Root.position + fwd * (0.20f + catchImpact * 0.10f);
                Vector3 leftDropFoot = ClampPointToWallFace(impactFootBase + up * (0.34f - catchImpact * 0.12f) - right * 0.14f, in input);
                Vector3 rightDropFoot = ClampPointToWallFace(impactFootBase + up * (0.30f - catchImpact * 0.10f) + right * 0.14f, in input);
                ApplyLegIk(_rig.LeftThigh, _rig.LeftShin, leftDropFoot, -fwd - right * 0.35f, isLeft: true);
                ApplyLegIk(_rig.RightThigh, _rig.RightShin, rightDropFoot, -fwd + right * 0.35f, isLeft: false);
                return;
            }

            // Seamless Corner-to-Corner Ledge Wrap (Outer Convex & Inner Concave ~90-degree corners)
            if (input.SubState == CharacterSubState.LedgeCornerWrap)
            {
                float p = Mathf.Clamp01(input.NormalizedActionProgress);
                float pivotWave = Mathf.Sin(p * Mathf.PI);

                _rig.Spine.localRotation = Quaternion.Euler(10f, pivotWave * 18f, -pivotWave * 12f);
                CurrentSpinePitchDegrees = 10f;
                CurrentSpineRollDegrees = -pivotWave * 12f;

                Vector3 wrapEdge = input.IkAnchorWorldPosition.sqrMagnitude > 0.01f
                    ? new Vector3(_rig.Root.position.x, input.IkAnchorWorldPosition.y, _rig.Root.position.z) + fwd * 0.30f
                    : _rig.Chest.position + fwd * 0.30f + up * 0.38f;

                // Lead hand reaches ahead around the corner while trail hand stabilizes grip
                ApplyArmIk(_rig.LeftUpperArm, _rig.LeftForearm, wrapEdge - right * (0.22f - pivotWave * 0.14f) + up * strainAsymmetry, -fwd - right, isLeft: true);
                ApplyArmIk(_rig.RightUpperArm, _rig.RightForearm, wrapEdge + right * (0.22f + pivotWave * 0.14f) - up * strainAsymmetry, -fwd + right, isLeft: false);

                Vector3 wrapFootBase = _rig.Root.position + fwd * (0.26f - pivotWave * 0.08f);
                ApplyLegIk(_rig.LeftThigh, _rig.LeftShin, wrapFootBase + up * 0.28f - right * 0.16f, -fwd - right * 0.4f, isLeft: true);
                ApplyLegIk(_rig.RightThigh, _rig.RightShin, wrapFootBase + up * 0.22f + right * 0.16f, -fwd + right * 0.4f, isLeft: false);
                return;
            }

            // Architectural Ledges & High-Wall Lip: Hang (hands on lip + feet braced on wall), Slow vs Rapid Shimmy,
            // Horizontal Ledge-to-Ledge Jump (A/D + Space), and Dynamic Upward/Backward Ledge Jump
            bool isHorizontalJump = input.SubState == CharacterSubState.LedgeHorizontalJump;
            bool isDynamicJump = input.SubState == CharacterSubState.LedgeDynamicJump || isHorizontalJump;
            bool isRapidShimmy = input.SubState == CharacterSubState.LedgeShimmy && input.TraversalSpeed > 0.7f;
            if (input.TraversalSpeed > 0.05f) _stridePhase += input.TraversalSpeed * (isRapidShimmy ? 6.5f : 3.2f) * dt;
            float shimmyWave = Mathf.Sin(_stridePhase);
            float shimmyAmp = isRapidShimmy ? 0.18f : 0.07f;

            Vector3 ledgeEdge = input.IkAnchorWorldPosition.sqrMagnitude > 0.01f && !isDynamicJump
                ? new Vector3(_rig.Root.position.x, input.IkAnchorWorldPosition.y, _rig.Root.position.z) + fwd * 0.30f
                : _rig.Chest.position + fwd * 0.32f + up * (isHorizontalJump ? 0.50f : (isDynamicJump ? 0.56f : 0.38f));

            Vector3 leftLedgeHand = ledgeEdge - right * (0.20f - shimmyWave * shimmyAmp) + up * strainAsymmetry;
            Vector3 rightLedgeHand = ledgeEdge + right * (0.20f + shimmyWave * shimmyAmp) - up * strainAsymmetry;
            if (!isDynamicJump)
            {
                // Clamp both Hand IK targets strictly inside [handIKVisualMargin, wallFaceWidth - handIKVisualMargin]
                leftLedgeHand = ClampPointToWallFace(leftLedgeHand, in input);
                rightLedgeHand = ClampPointToWallFace(rightLedgeHand, in input);
            }
            ApplyArmIk(_rig.LeftUpperArm, _rig.LeftForearm, leftLedgeHand, -fwd - right, isLeft: true);
            ApplyArmIk(_rig.RightUpperArm, _rig.RightForearm, rightLedgeHand, -fwd + right, isLeft: false);

            if (isDynamicJump)
            {
                // Athletic leap posture during horizontal, upward, or backward ledge-to-ledge jump
                float arcWave = Mathf.Sin(Mathf.Clamp01(input.NormalizedActionProgress) * Mathf.PI);
                float roll = isHorizontalJump ? 18f * arcWave : 0f;
                _rig.Spine.localRotation = Quaternion.Euler(14f, 0f, roll);
                CurrentSpinePitchDegrees = 14f;
                CurrentSpineRollDegrees = roll;
                _rig.LeftThigh.localRotation = Quaternion.Euler(-48f, 0f, 0f);
                _rig.LeftShin.localRotation = Quaternion.Euler(76f, 0f, 0f);
                _rig.RightThigh.localRotation = Quaternion.Euler(-22f, 0f, 0f);
                _rig.RightShin.localRotation = Quaternion.Euler(46f, 0f, 0f);
            }
            else
            {
                // Feet braced cleanly against the vertical wall face via 2-Bone Foot IK (also clamped inside physical wall width!)
                Vector3 wallFootBase = _rig.Root.position + fwd * 0.30f;
                Vector3 leftWallFoot = ClampPointToWallFace(wallFootBase + up * (0.24f + shimmyWave * 0.06f) - right * (0.14f - shimmyWave * shimmyAmp * 0.5f), in input);
                Vector3 rightWallFoot = ClampPointToWallFace(wallFootBase + up * (0.22f - shimmyWave * 0.06f) + right * (0.14f + shimmyWave * shimmyAmp * 0.5f), in input);
                ApplyLegIk(_rig.LeftThigh, _rig.LeftShin, leftWallFoot, -fwd - right * 0.35f, isLeft: true);
                ApplyLegIk(_rig.RightThigh, _rig.RightShin, rightWallFoot, -fwd + right * 0.35f, isLeft: false);
            }
        }

        private void ApplyFirstAidPose(in HumanoidAnimationInput input)
        {
            // Defenseless kneeling posture behind cover (weapon lowered/hidden, both hands bandaging!)
            _rig.SetWeaponVisible(false);
            bool isPartnerAssist = input.SubState == CharacterSubState.CoopAssistedBandaging
                || (input.Flags & CharacterAnimationFlags.IsCoopAssistingFirstAid) != 0;

            _rig.Pelvis.localPosition = new Vector3(0f, ArticulatedHumanoidRig.PelvisRestHeight - 0.44f, 0f);
            CurrentPelvisLocalY = _rig.Pelvis.localPosition.y;
            _rig.Spine.localRotation = Quaternion.Euler(28f, 0f, 0f);
            CurrentSpinePitchDegrees = 28f;
            _rig.Head.localRotation = Quaternion.Euler(24f, 0f, 0f);

            // Kneeling leg pose
            _rig.LeftThigh.localRotation = Quaternion.Euler(-76f, 0f, 0f);
            _rig.LeftShin.localRotation = Quaternion.Euler(105f, 0f, 0f);
            _rig.RightThigh.localRotation = Quaternion.Euler(-22f, 0f, 0f);
            _rig.RightShin.localRotation = Quaternion.Euler(96f, 0f, 0f);

            // Rhythmic wrapping/bandaging hand IK motion synchronized with First Aid progress
            float wrapAngle = input.NormalizedActionProgress * Mathf.PI * 10f;
            float wrapX = Mathf.Cos(wrapAngle) * 0.08f;
            float wrapY = Mathf.Sin(wrapAngle) * 0.06f;

            Vector3 bandageCenter;
            if (isPartnerAssist)
            {
                // Assisting operative reaches forward toward injured partner behind cover
                bandageCenter = _rig.Chest.position + _rig.Root.forward * 0.44f + Vector3.down * 0.22f;
            }
            else if (input.FirstAidTargetRegion == LimbRegion.LowerLimb || input.LowerLimbSeverity != LimbInjurySeverity.Intact)
            {
                // Self-bandaging injured thigh/leg
                bandageCenter = _rig.RightThigh.position + _rig.Root.forward * 0.18f + Vector3.down * 0.14f;
            }
            else
            {
                // Self-bandaging injured forearm/upper limb
                bandageCenter = _rig.Chest.position + _rig.Root.forward * 0.28f + Vector3.down * 0.06f;
            }

            Vector3 leftBandageTarget = bandageCenter + _rig.Root.right * (-0.06f + wrapX) + Vector3.up * wrapY;
            Vector3 rightBandageTarget = bandageCenter + _rig.Root.right * (0.06f - wrapX) - Vector3.up * wrapY;
            ApplyArmIk(_rig.LeftUpperArm, _rig.LeftForearm, leftBandageTarget, -_rig.Root.forward - _rig.Root.right, isLeft: true);
            ApplyArmIk(_rig.RightUpperArm, _rig.RightForearm, rightBandageTarget, -_rig.Root.forward + _rig.Root.right, isLeft: false);
        }

        private void ApplyNeutralizedPose(bool isUnconsciousNonLethal)
        {
            // Slumped/prone on the floor
            _rig.Pelvis.localPosition = new Vector3(0f, 0.18f, 0f);
            CurrentPelvisLocalY = 0.18f;
            _rig.Pelvis.localRotation = Quaternion.Euler(86f, 0f, isUnconsciousNonLethal ? 14f : -22f);

            // Non-lethal unconscious guard exhibits subtle continuous chest breathing motion; Lethal is completely motionless
            float chestBreath = isUnconsciousNonLethal ? Mathf.Sin(_breathClock * 2.2f) * 3.5f : 0f;
            _rig.Chest.localRotation = Quaternion.Euler(chestBreath, 0f, 0f);
            _rig.LeftUpperArm.localRotation = Quaternion.Euler(-20f, 0f, -38f);
            _rig.RightUpperArm.localRotation = Quaternion.Euler(-15f, 0f, 42f);
            _rig.LeftThigh.localRotation = Quaternion.Euler(8f, 0f, -8f);
            _rig.RightThigh.localRotation = Quaternion.Euler(-6f, 0f, 12f);
        }

        private void ApplyWakeUpStandUpPose(float recoveryRemaining01)
        {
            // Smooth stand-up animation from slumped unconscious pose back to upright alert stance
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

        private void ApplyArmIk(Transform upperArm, Transform forearm, Vector3 worldTarget, Vector3 poleDir, bool isLeft)
        {
            TwoBoneIkSolution sol = TwoBoneIkSolver.Solve(
                upperArm.position,
                worldTarget,
                poleDir,
                ArticulatedHumanoidRig.UpperArmLength,
                ArticulatedHumanoidRig.ForearmLength);

            upperArm.rotation = TwoBoneIkSolver.AlignDownAxis(sol.UpperLimbDirection, _rig.Root.forward);
            forearm.rotation = TwoBoneIkSolver.AlignDownAxis(sol.LowerLimbDirection, _rig.Root.forward);

            UsedHandIkLastUpdate = true;
            if (isLeft) LastLeftHandIkTarget = sol.EndEffectorWorldPosition;
            else LastRightHandIkTarget = sol.EndEffectorWorldPosition;
        }

        private void ApplyLegIk(Transform thigh, Transform shin, Vector3 worldTarget, Vector3 poleDir, bool isLeft)
        {
            TwoBoneIkSolution sol = TwoBoneIkSolver.Solve(
                thigh.position,
                worldTarget,
                poleDir,
                ArticulatedHumanoidRig.ThighLength,
                ArticulatedHumanoidRig.ShinLength);

            thigh.rotation = TwoBoneIkSolver.AlignDownAxis(sol.UpperLimbDirection, _rig.Root.forward);
            shin.rotation = TwoBoneIkSolver.AlignDownAxis(sol.LowerLimbDirection, _rig.Root.forward);

            UsedFootIkLastUpdate = true;
            if (isLeft) LastLeftFootIkTarget = sol.EndEffectorWorldPosition;
            else LastRightFootIkTarget = sol.EndEffectorWorldPosition;
        }
    }
}
