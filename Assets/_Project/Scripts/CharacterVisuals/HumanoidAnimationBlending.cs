using UnityEngine;

namespace Explorator.CharacterVisuals
{
    /// <summary>
    /// Zero-allocation value-type full-body joint pose snapshot covering all articulated humanoid proxy rig bones.
    /// Used by the multi-state crossfade pose blender so zero state transitions ever snap instantaneously.
    /// </summary>
    public struct HumanoidRigPose
    {
        public Vector3 PelvisLocalPosition;
        public Quaternion PelvisLocalRotation;
        public Quaternion SpineLocalRotation;
        public Quaternion ChestLocalRotation;
        public Quaternion NeckLocalRotation;
        public Quaternion HeadLocalRotation;
        public Quaternion LeftShoulderLocalRotation;
        public Quaternion LeftUpperArmLocalRotation;
        public Quaternion LeftForearmLocalRotation;
        public Quaternion LeftHandLocalRotation;
        public Quaternion RightShoulderLocalRotation;
        public Quaternion RightUpperArmLocalRotation;
        public Quaternion RightForearmLocalRotation;
        public Quaternion RightHandLocalRotation;
        public Quaternion LeftThighLocalRotation;
        public Quaternion LeftShinLocalRotation;
        public Quaternion LeftFootLocalRotation;
        public Quaternion RightThighLocalRotation;
        public Quaternion RightShinLocalRotation;
        public Quaternion RightFootLocalRotation;
        public bool WeaponVisible;

        public static HumanoidRigPose CaptureFromRig(ArticulatedHumanoidRig rig, bool weaponVisible)
        {
            return new HumanoidRigPose
            {
                PelvisLocalPosition = rig.Pelvis.localPosition,
                PelvisLocalRotation = rig.Pelvis.localRotation,
                SpineLocalRotation = rig.Spine.localRotation,
                ChestLocalRotation = rig.Chest.localRotation,
                NeckLocalRotation = rig.Neck.localRotation,
                HeadLocalRotation = rig.Head.localRotation,
                LeftShoulderLocalRotation = rig.LeftShoulder.localRotation,
                LeftUpperArmLocalRotation = rig.LeftUpperArm.localRotation,
                LeftForearmLocalRotation = rig.LeftForearm.localRotation,
                LeftHandLocalRotation = rig.LeftHand.localRotation,
                RightShoulderLocalRotation = rig.RightShoulder.localRotation,
                RightUpperArmLocalRotation = rig.RightUpperArm.localRotation,
                RightForearmLocalRotation = rig.RightForearm.localRotation,
                RightHandLocalRotation = rig.RightHand.localRotation,
                LeftThighLocalRotation = rig.LeftThigh.localRotation,
                LeftShinLocalRotation = rig.LeftShin.localRotation,
                LeftFootLocalRotation = rig.LeftFoot.localRotation,
                RightThighLocalRotation = rig.RightThigh.localRotation,
                RightShinLocalRotation = rig.RightShin.localRotation,
                RightFootLocalRotation = rig.RightFoot.localRotation,
                WeaponVisible = weaponVisible
            };
        }

        public static void ApplyToRig(ArticulatedHumanoidRig rig, in HumanoidRigPose pose)
        {
            rig.SetWeaponVisible(pose.WeaponVisible);
            rig.Pelvis.localPosition = pose.PelvisLocalPosition;
            rig.Pelvis.localRotation = pose.PelvisLocalRotation;
            rig.Spine.localRotation = pose.SpineLocalRotation;
            rig.Chest.localRotation = pose.ChestLocalRotation;
            rig.Neck.localRotation = pose.NeckLocalRotation;
            rig.Head.localRotation = pose.HeadLocalRotation;
            rig.LeftShoulder.localRotation = pose.LeftShoulderLocalRotation;
            rig.LeftUpperArm.localRotation = pose.LeftUpperArmLocalRotation;
            rig.LeftForearm.localRotation = pose.LeftForearmLocalRotation;
            rig.LeftHand.localRotation = pose.LeftHandLocalRotation;
            rig.RightShoulder.localRotation = pose.RightShoulderLocalRotation;
            rig.RightUpperArm.localRotation = pose.RightUpperArmLocalRotation;
            rig.RightForearm.localRotation = pose.RightForearmLocalRotation;
            rig.RightHand.localRotation = pose.RightHandLocalRotation;
            rig.LeftThigh.localRotation = pose.LeftThighLocalRotation;
            rig.LeftShin.localRotation = pose.LeftShinLocalRotation;
            rig.LeftFoot.localRotation = pose.LeftFootLocalRotation;
            rig.RightThigh.localRotation = pose.RightThighLocalRotation;
            rig.RightShin.localRotation = pose.RightShinLocalRotation;
            rig.RightFoot.localRotation = pose.RightFootLocalRotation;
        }

        /// <summary>
        /// Cubic smoothstep crossfade across all 19 articulated joints (zero heap allocations).
        /// </summary>
        public static HumanoidRigPose Blend(in HumanoidRigPose from, in HumanoidRigPose to, float normalizedT)
        {
            float c = Mathf.Clamp01(normalizedT);
            float t = c * c * (3f - 2f * c);

            return new HumanoidRigPose
            {
                PelvisLocalPosition = Vector3.Lerp(from.PelvisLocalPosition, to.PelvisLocalPosition, t),
                PelvisLocalRotation = Quaternion.Slerp(from.PelvisLocalRotation, to.PelvisLocalRotation, t),
                SpineLocalRotation = Quaternion.Slerp(from.SpineLocalRotation, to.SpineLocalRotation, t),
                ChestLocalRotation = Quaternion.Slerp(from.ChestLocalRotation, to.ChestLocalRotation, t),
                NeckLocalRotation = Quaternion.Slerp(from.NeckLocalRotation, to.NeckLocalRotation, t),
                HeadLocalRotation = Quaternion.Slerp(from.HeadLocalRotation, to.HeadLocalRotation, t),
                LeftShoulderLocalRotation = Quaternion.Slerp(from.LeftShoulderLocalRotation, to.LeftShoulderLocalRotation, t),
                LeftUpperArmLocalRotation = Quaternion.Slerp(from.LeftUpperArmLocalRotation, to.LeftUpperArmLocalRotation, t),
                LeftForearmLocalRotation = Quaternion.Slerp(from.LeftForearmLocalRotation, to.LeftForearmLocalRotation, t),
                LeftHandLocalRotation = Quaternion.Slerp(from.LeftHandLocalRotation, to.LeftHandLocalRotation, t),
                RightShoulderLocalRotation = Quaternion.Slerp(from.RightShoulderLocalRotation, to.RightShoulderLocalRotation, t),
                RightUpperArmLocalRotation = Quaternion.Slerp(from.RightUpperArmLocalRotation, to.RightUpperArmLocalRotation, t),
                RightForearmLocalRotation = Quaternion.Slerp(from.RightForearmLocalRotation, to.RightForearmLocalRotation, t),
                RightHandLocalRotation = Quaternion.Slerp(from.RightHandLocalRotation, to.RightHandLocalRotation, t),
                LeftThighLocalRotation = Quaternion.Slerp(from.LeftThighLocalRotation, to.LeftThighLocalRotation, t),
                LeftShinLocalRotation = Quaternion.Slerp(from.LeftShinLocalRotation, to.LeftShinLocalRotation, t),
                LeftFootLocalRotation = Quaternion.Slerp(from.LeftFootLocalRotation, to.LeftFootLocalRotation, t),
                RightThighLocalRotation = Quaternion.Slerp(from.RightThighLocalRotation, to.RightThighLocalRotation, t),
                RightShinLocalRotation = Quaternion.Slerp(from.RightShinLocalRotation, to.RightShinLocalRotation, t),
                RightFootLocalRotation = Quaternion.Slerp(from.RightFootLocalRotation, to.RightFootLocalRotation, t),
                WeaponVisible = t >= 0.35f ? to.WeaponVisible : from.WeaponVisible
            };
        }
    }

    /// <summary>
    /// Zero-allocation second-order critically damped spring-damper integrator for physical momentum
    /// and smooth settling on pelvis elevation, torso banking/lean, head look-at, weapon aim, and cover pivots.
    /// </summary>
    public struct ScalarSpringDamper
    {
        public float Value;
        public float Velocity;
        private bool _initialized;

        public bool IsInitialized => _initialized;

        public void Snap(float value)
        {
            Value = value;
            Velocity = 0f;
            _initialized = true;
        }

        public float Step(float target, float stiffness, float damping, float deltaTime)
        {
            if (!_initialized || deltaTime <= 0.00001f)
            {
                Snap(target);
                return Value;
            }

            // Sub-step if frame dt is large (e.g., distant Animation LOD tick) to guarantee unconditional numerical stability
            float remaining = Mathf.Min(deltaTime, 0.25f);
            float k = Mathf.Max(1f, stiffness);
            float c = Mathf.Max(0.5f, damping);

            while (remaining > 0.0001f)
            {
                float h = Mathf.Min(remaining, 0.02f);
                float accel = (target - Value) * k - Velocity * c;
                Velocity += accel * h;
                Value += Velocity * h;
                remaining -= h;
            }

            if (float.IsNaN(Value) || float.IsInfinity(Value))
            {
                Snap(target);
            }

            return Value;
        }
    }

    /// <summary>
    /// Zero-allocation smooth IK weight ramp channel (0 -> 1 on grab, 1 -> 0 on release)
    /// ensuring hands and feet never snap onto or off pipes, ledges, cover walls, or floors in a single frame.
    /// </summary>
    public struct IkLimbBlendChannel
    {
        public float Weight;
        public Vector3 TargetWorldPosition;
        public Vector3 PoleWorldDirection;
        public bool RequestedThisFrame;

        public void BeginFrame()
        {
            RequestedThisFrame = false;
        }

        public void Request(Vector3 targetWorld, Vector3 poleWorld)
        {
            TargetWorldPosition = targetWorld;
            PoleWorldDirection = poleWorld;
            RequestedThisFrame = true;
        }

        public float AdvanceWeight(float blendInDurationSec, float blendOutDurationSec, float deltaTime)
        {
            float dt = Mathf.Max(0.0001f, deltaTime);
            if (RequestedThisFrame)
            {
                float rate = 1f / Mathf.Max(0.01f, blendInDurationSec);
                Weight = Mathf.MoveTowards(Weight, 1f, rate * dt);
            }
            else
            {
                float rate = 1f / Mathf.Max(0.01f, blendOutDurationSec);
                Weight = Mathf.MoveTowards(Weight, 0f, rate * dt);
            }

            return Weight;
        }

        public void Reset()
        {
            Weight = 0f;
            RequestedThisFrame = false;
        }
    }
}
