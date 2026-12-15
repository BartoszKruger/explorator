using System.Collections.Generic;
using Explorator.Core.Enums;
using UnityEngine;

namespace Explorator.CharacterVisuals
{
    /// <summary>
    /// Self-contained, engine-native articulated humanoid proxy rig (zero external asset dependencies).
    /// Exposes pre-cached joint Transforms for Pelvis, Spine, Chest, Neck, Head, Shoulders, UpperArms,
    /// Forearms, Hands, Thighs, Shins, Feet, baseline Weapon Proxy, and optional HQ Sentry Radio Antenna.
    /// </summary>
    public sealed class ArticulatedHumanoidRig
    {
        public const float PelvisRestHeight = 0.94f;
        public const float UpperArmLength = 0.28f;
        public const float ForearmLength = 0.26f;
        public const float ThighLength = 0.44f;
        public const float ShinLength = 0.44f;

        public readonly HumanoidVisualRole Role;
        public readonly GameObject RootObject;
        public readonly Transform Root;
        public readonly Transform Pelvis;
        public readonly Transform Spine;
        public readonly Transform Chest;
        public readonly Transform Neck;
        public readonly Transform Head;

        public readonly Transform LeftShoulder;
        public readonly Transform LeftUpperArm;
        public readonly Transform LeftForearm;
        public readonly Transform LeftHand;

        public readonly Transform RightShoulder;
        public readonly Transform RightUpperArm;
        public readonly Transform RightForearm;
        public readonly Transform RightHand;
        public readonly Transform WeaponProxyRoot;

        public readonly Transform LeftHip;
        public readonly Transform LeftThigh;
        public readonly Transform LeftShin;
        public readonly Transform LeftFoot;

        public readonly Transform RightHip;
        public readonly Transform RightThigh;
        public readonly Transform RightShin;
        public readonly Transform RightFoot;

        public readonly Transform RadioPackRoot;
        public readonly Transform RadioAntennaTip;

        private readonly Renderer[] _otsNearClipRenderers;
        private bool _otsNearClipHidden;

        public bool HasRadioAntennaSilhouette => RadioPackRoot != null;
        public bool IsOtsNearClipHidden => _otsNearClipHidden;

        private ArticulatedHumanoidRig(
            HumanoidVisualRole role,
            GameObject rootObject,
            Transform pelvis,
            Transform spine,
            Transform chest,
            Transform neck,
            Transform head,
            Transform leftShoulder,
            Transform leftUpperArm,
            Transform leftForearm,
            Transform leftHand,
            Transform rightShoulder,
            Transform rightUpperArm,
            Transform rightForearm,
            Transform rightHand,
            Transform weaponProxyRoot,
            Transform leftHip,
            Transform leftThigh,
            Transform leftShin,
            Transform leftFoot,
            Transform rightHip,
            Transform rightThigh,
            Transform rightShin,
            Transform rightFoot,
            Transform radioPackRoot,
            Transform radioAntennaTip,
            Renderer[] otsNearClipRenderers)
        {
            Role = role;
            RootObject = rootObject;
            Root = rootObject.transform;
            Pelvis = pelvis;
            Spine = spine;
            Chest = chest;
            Neck = neck;
            Head = head;
            LeftShoulder = leftShoulder;
            LeftUpperArm = leftUpperArm;
            LeftForearm = leftForearm;
            LeftHand = leftHand;
            RightShoulder = rightShoulder;
            RightUpperArm = rightUpperArm;
            RightForearm = rightForearm;
            RightHand = rightHand;
            WeaponProxyRoot = weaponProxyRoot;
            LeftHip = leftHip;
            LeftThigh = leftThigh;
            LeftShin = leftShin;
            LeftFoot = leftFoot;
            RightHip = rightHip;
            RightThigh = rightThigh;
            RightShin = rightShin;
            RightFoot = rightFoot;
            RadioPackRoot = radioPackRoot;
            RadioAntennaTip = radioAntennaTip;
            _otsNearClipRenderers = otsNearClipRenderers;
        }

        public static ArticulatedHumanoidRig Create(
            string rigName,
            HumanoidVisualRole role,
            HumanoidRigMaterialPalette palette,
            Transform parent = null,
            bool addSelfDepenetrationCollider = false,
            CapsuleCollider existingColliderOut = null)
        {
            return CreateWithCollider(rigName, role, palette, parent, addSelfDepenetrationCollider, out _);
        }

        public static ArticulatedHumanoidRig CreateWithCollider(
            string rigName,
            HumanoidVisualRole role,
            HumanoidRigMaterialPalette palette,
            Transform parent,
            bool addSelfDepenetrationCollider,
            out CapsuleCollider depenetrationCollider)
        {
            var rootObj = new GameObject(rigName);
            rootObj.layer = 2; // Ignore Raycast layer so character visuals never obstruct physics sweeps or OTS camera
            if (parent != null)
            {
                rootObj.transform.SetParent(parent, false);
            }

            depenetrationCollider = null;
            if (addSelfDepenetrationCollider)
            {
                depenetrationCollider = rootObj.AddComponent<CapsuleCollider>();
                depenetrationCollider.radius = 0.38f;
                depenetrationCollider.height = 1.80f;
                depenetrationCollider.center = new Vector3(0f, 0.90f, 0f);
                depenetrationCollider.isTrigger = false;
            }

            Material bodyMat = palette.GetBodyMaterial(role);
            Material trimMat = palette.GetTrimMaterial(role);
            Material jointMat = palette.DarkJointMat;
            var nearClipCollector = new List<Renderer>(8);

            // Pelvis & Torso Hierarchy
            Transform pelvis = CreateJoint("Pelvis", rootObj.transform, new Vector3(0f, PelvisRestHeight, 0f));
            AddLimbSegment("PelvisMesh", pelvis, Vector3.zero, new Vector3(0.30f, 0.16f, 0.20f), PrimitiveType.Cube, jointMat);

            Transform spine = CreateJoint("Spine", pelvis, new Vector3(0f, 0.12f, 0f));
            AddLimbSegment("AbdomenMesh", spine, new Vector3(0f, 0.10f, 0f), new Vector3(0.28f, 0.22f, 0.19f), PrimitiveType.Cube, bodyMat);

            Transform chest = CreateJoint("Chest", spine, new Vector3(0f, 0.22f, 0f));
            AddLimbSegment("ChestMesh", chest, new Vector3(0f, 0.14f, 0f), new Vector3(0.36f, 0.28f, 0.22f), PrimitiveType.Cube, bodyMat);
            // Subtle functional collar/shoulder trim strip for instant P1/P2/Enemy readability
            AddLimbSegment("CollarTrim", chest, new Vector3(0f, 0.27f, 0f), new Vector3(0.38f, 0.05f, 0.23f), PrimitiveType.Cube, trimMat);

            // Neck & Head (tracked for OTS near-clip fade safety)
            Transform neck = CreateJoint("Neck", chest, new Vector3(0f, 0.30f, 0f));
            AddLimbSegment("NeckMesh", neck, new Vector3(0f, 0.04f, 0f), new Vector3(0.10f, 0.09f, 0.10f), PrimitiveType.Cylinder, jointMat, nearClipCollector);

            Transform head = CreateJoint("Head", neck, new Vector3(0f, 0.09f, 0f));
            AddLimbSegment("HeadMesh", head, new Vector3(0f, 0.10f, 0f), new Vector3(0.20f, 0.22f, 0.21f), PrimitiveType.Cube, bodyMat, nearClipCollector);
            AddLimbSegment("FaceDirectionStrip", head, new Vector3(0f, 0.11f, 0.105f), new Vector3(0.15f, 0.045f, 0.02f), PrimitiveType.Cube, palette.VisorStripMat, nearClipCollector);

            // Optional Scheduled HQ Check-In Sentry Shoulder-Mounted Radio Antenna Silhouette (GDO Section 4.4)
            Transform radioPackRoot = null;
            Transform radioAntennaTip = null;
            if (role == HumanoidVisualRole.HQCheckInSentryAI)
            {
                radioPackRoot = CreateJoint("HQRadioPack", chest, new Vector3(-0.14f, 0.16f, -0.14f));
                AddLimbSegment("RadioBody", radioPackRoot, Vector3.zero, new Vector3(0.12f, 0.22f, 0.09f), PrimitiveType.Cube, palette.RadioHardwareMat);
                AddLimbSegment("RadioWhipAntenna", radioPackRoot, new Vector3(-0.03f, 0.36f, 0f), new Vector3(0.018f, 0.56f, 0.018f), PrimitiveType.Cylinder, palette.RadioHardwareMat);
                radioAntennaTip = CreateJoint("RadioAntennaTip", radioPackRoot, new Vector3(-0.03f, 0.64f, 0f));
                AddLimbSegment("RadioTipBeacon", radioAntennaTip, Vector3.zero, new Vector3(0.045f, 0.045f, 0.045f), PrimitiveType.Sphere, palette.RadioAntennaTipMat);
            }

            // Left Arm Chain (local -Y points down the arm)
            Transform leftShoulder = CreateJoint("LeftShoulder", chest, new Vector3(-0.22f, 0.24f, 0f));
            AddLimbSegment("LeftShoulderPad", leftShoulder, Vector3.zero, new Vector3(0.11f, 0.10f, 0.12f), PrimitiveType.Sphere, trimMat);
            Transform leftUpperArm = CreateJoint("LeftUpperArm", leftShoulder, Vector3.zero);
            AddLimbSegment("LeftUpperArmMesh", leftUpperArm, new Vector3(0f, -UpperArmLength * 0.5f, 0f), new Vector3(0.095f, UpperArmLength, 0.095f), PrimitiveType.Cube, bodyMat);
            Transform leftForearm = CreateJoint("LeftForearm", leftUpperArm, new Vector3(0f, -UpperArmLength, 0f));
            AddLimbSegment("LeftForearmMesh", leftForearm, new Vector3(0f, -ForearmLength * 0.5f, 0f), new Vector3(0.08f, ForearmLength, 0.08f), PrimitiveType.Cube, jointMat);
            Transform leftHand = CreateJoint("LeftHand", leftForearm, new Vector3(0f, -ForearmLength, 0f));
            AddLimbSegment("LeftHandMesh", leftHand, new Vector3(0f, -0.04f, 0f), new Vector3(0.075f, 0.09f, 0.06f), PrimitiveType.Cube, jointMat);

            // Right Arm Chain (tracked for OTS near-clip fade safety) + Baseline Weapon Proxy
            Transform rightShoulder = CreateJoint("RightShoulder", chest, new Vector3(0.22f, 0.24f, 0f));
            AddLimbSegment("RightShoulderPad", rightShoulder, Vector3.zero, new Vector3(0.11f, 0.10f, 0.12f), PrimitiveType.Sphere, trimMat, nearClipCollector);
            Transform rightUpperArm = CreateJoint("RightUpperArm", rightShoulder, Vector3.zero);
            AddLimbSegment("RightUpperArmMesh", rightUpperArm, new Vector3(0f, -UpperArmLength * 0.5f, 0f), new Vector3(0.095f, UpperArmLength, 0.095f), PrimitiveType.Cube, bodyMat, nearClipCollector);
            Transform rightForearm = CreateJoint("RightForearm", rightUpperArm, new Vector3(0f, -UpperArmLength, 0f));
            AddLimbSegment("RightForearmMesh", rightForearm, new Vector3(0f, -ForearmLength * 0.5f, 0f), new Vector3(0.08f, ForearmLength, 0.08f), PrimitiveType.Cube, jointMat);
            Transform rightHand = CreateJoint("RightHand", rightForearm, new Vector3(0f, -ForearmLength, 0f));
            AddLimbSegment("RightHandMesh", rightHand, new Vector3(0f, -0.04f, 0f), new Vector3(0.075f, 0.09f, 0.06f), PrimitiveType.Cube, jointMat);

            // Minimalist baseline weapon proxy (no invented specific weapon model/lore)
            Transform weaponProxyRoot = CreateJoint("BaselineWeaponProxy", rightHand, new Vector3(0f, -0.05f, 0.16f));
            AddLimbSegment("WeaponReceiver", weaponProxyRoot, new Vector3(0f, 0f, 0.04f), new Vector3(0.055f, 0.09f, 0.42f), PrimitiveType.Cube, palette.WeaponProxyMat);
            AddLimbSegment("WeaponBarrel", weaponProxyRoot, new Vector3(0f, 0.015f, 0.36f), new Vector3(0.03f, 0.03f, 0.28f), PrimitiveType.Cube, palette.WeaponProxyMat);
            AddLimbSegment("WeaponStock", weaponProxyRoot, new Vector3(0f, -0.02f, -0.22f), new Vector3(0.045f, 0.085f, 0.18f), PrimitiveType.Cube, palette.WeaponProxyMat);

            // Left Leg Chain
            Transform leftHip = CreateJoint("LeftHip", pelvis, new Vector3(-0.11f, -0.06f, 0f));
            Transform leftThigh = CreateJoint("LeftThigh", leftHip, Vector3.zero);
            AddLimbSegment("LeftThighMesh", leftThigh, new Vector3(0f, -ThighLength * 0.5f, 0f), new Vector3(0.13f, ThighLength, 0.13f), PrimitiveType.Cube, bodyMat);
            Transform leftShin = CreateJoint("LeftShin", leftThigh, new Vector3(0f, -ThighLength, 0f));
            AddLimbSegment("LeftShinMesh", leftShin, new Vector3(0f, -ShinLength * 0.5f, 0f), new Vector3(0.105f, ShinLength, 0.105f), PrimitiveType.Cube, jointMat);
            Transform leftFoot = CreateJoint("LeftFoot", leftShin, new Vector3(0f, -ShinLength, 0f));
            AddLimbSegment("LeftFootMesh", leftFoot, new Vector3(0f, -0.035f, 0.05f), new Vector3(0.10f, 0.07f, 0.21f), PrimitiveType.Cube, jointMat);

            // Right Leg Chain
            Transform rightHip = CreateJoint("RightHip", pelvis, new Vector3(0.11f, -0.06f, 0f));
            Transform rightThigh = CreateJoint("RightThigh", rightHip, Vector3.zero);
            AddLimbSegment("RightThighMesh", rightThigh, new Vector3(0f, -ThighLength * 0.5f, 0f), new Vector3(0.13f, ThighLength, 0.13f), PrimitiveType.Cube, bodyMat);
            Transform rightShin = CreateJoint("RightShin", rightThigh, new Vector3(0f, -ThighLength, 0f));
            AddLimbSegment("RightShinMesh", rightShin, new Vector3(0f, -ShinLength * 0.5f, 0f), new Vector3(0.105f, ShinLength, 0.105f), PrimitiveType.Cube, jointMat);
            Transform rightFoot = CreateJoint("RightFoot", rightShin, new Vector3(0f, -ShinLength, 0f));
            AddLimbSegment("RightFootMesh", rightFoot, new Vector3(0f, -0.035f, 0.05f), new Vector3(0.10f, 0.07f, 0.21f), PrimitiveType.Cube, jointMat);

            return new ArticulatedHumanoidRig(
                role,
                rootObj,
                pelvis,
                spine,
                chest,
                neck,
                head,
                leftShoulder,
                leftUpperArm,
                leftForearm,
                leftHand,
                rightShoulder,
                rightUpperArm,
                rightForearm,
                rightHand,
                weaponProxyRoot,
                leftHip,
                leftThigh,
                leftShin,
                leftFoot,
                rightHip,
                rightThigh,
                rightShin,
                rightFoot,
                radioPackRoot,
                radioAntennaTip,
                nearClipCollector.ToArray());
        }

        public void SetWeaponVisible(bool visible)
        {
            if (WeaponProxyRoot != null && WeaponProxyRoot.gameObject != null)
            {
                WeaponProxyRoot.gameObject.SetActive(visible);
            }
        }

        /// <summary>
        /// OTS Camera Near-Clip Safety: hides the local player's head and right-shoulder meshes ONLY when
        /// the OTS camera spring-arm pulls closer than <paramref name="minSafeDistance"/> (e.g. tight wall corner)
        /// so the local player's head/shoulder never clip into or block the camera near plane.
        /// </summary>
        public void ApplyOtsCameraNearClipSafety(Vector3 cameraWorldPosition, float minSafeDistance)
        {
            if (_otsNearClipRenderers == null || _otsNearClipRenderers.Length == 0 || Head == null)
            {
                return;
            }

            float distSqr = (Head.position - cameraWorldPosition).sqrMagnitude;
            bool shouldHide = distSqr < (minSafeDistance * minSafeDistance);
            if (shouldHide == _otsNearClipHidden)
            {
                return;
            }

            _otsNearClipHidden = shouldHide;
            for (int i = 0; i < _otsNearClipRenderers.Length; i++)
            {
                if (_otsNearClipRenderers[i] != null)
                {
                    _otsNearClipRenderers[i].enabled = !shouldHide;
                }
            }
        }

        private static Transform CreateJoint(string jointName, Transform parent, Vector3 localPos)
        {
            var go = new GameObject(jointName);
            go.layer = 2;
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPos;
            go.transform.localRotation = Quaternion.identity;
            return go.transform;
        }

        private static void AddLimbSegment(
            string partName,
            Transform parent,
            Vector3 localCenter,
            Vector3 localScale,
            PrimitiveType primitive,
            Material sharedMaterial,
            List<Renderer> nearClipCollector = null)
        {
            GameObject go = GameObject.CreatePrimitive(primitive);
            go.name = partName;
            go.layer = 2;
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localCenter;
            go.transform.localRotation = Quaternion.identity;
            go.transform.localScale = localScale;

            Collider col = go.GetComponent<Collider>();
            if (col != null)
            {
                Object.Destroy(col);
            }

            Renderer rend = go.GetComponent<Renderer>();
            if (rend != null)
            {
                rend.sharedMaterial = sharedMaterial;
                nearClipCollector?.Add(rend);
            }
        }
    }
}
