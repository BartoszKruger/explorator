using System;
using System.Collections.Generic;
using Explorator.Core.Enums;
using UnityEngine;

namespace Explorator.CharacterVisuals
{
    /// <summary>
    /// Shared GPU-instanced URP Lit material palette for all articulated humanoid proxy rigs.
    /// Zero per-agent material allocations; clear functional role differentiation per GDO v1.0.
    /// </summary>
    public sealed class HumanoidRigMaterialPalette
    {
        public readonly Material DarkJointMat;
        public readonly Material WeaponProxyMat;
        public readonly Material VisorStripMat;
        public readonly Material RadioHardwareMat;
        public readonly Material RadioAntennaTipMat;

        private readonly Dictionary<HumanoidVisualRole, Material> _bodyMaterials = new Dictionary<HumanoidVisualRole, Material>(4);
        private readonly Dictionary<HumanoidVisualRole, Material> _trimMaterials = new Dictionary<HumanoidVisualRole, Material>(4);

        public HumanoidRigMaterialPalette()
        {
            Shader shader = Shader.Find("Universal Render Pipeline/Lit")
                ?? Shader.Find("Standard")
                ?? Shader.Find("Sprites/Default");

            DarkJointMat = CreateInstancedMat(shader, "Mat_Humanoid_Joints", new Color(0.14f, 0.15f, 0.17f, 1f));
            WeaponProxyMat = CreateInstancedMat(shader, "Mat_Humanoid_WeaponProxy", new Color(0.10f, 0.11f, 0.12f, 1f));
            VisorStripMat = CreateInstancedMat(shader, "Mat_Humanoid_FaceStrip", new Color(0.75f, 0.80f, 0.85f, 1f));
            RadioHardwareMat = CreateInstancedMat(shader, "Mat_Humanoid_RadioPack", new Color(0.18f, 0.20f, 0.22f, 1f));
            RadioAntennaTipMat = CreateInstancedMat(shader, "Mat_Humanoid_RadioTip", new Color(0.95f, 0.55f, 0.10f, 1f));

            // Purely functional silhouettes (zero narrative outfits or sci-fi armor)
            _bodyMaterials[HumanoidVisualRole.Player1] = CreateInstancedMat(shader, "Mat_P1_Body", new Color(0.20f, 0.24f, 0.26f, 1f));
            _trimMaterials[HumanoidVisualRole.Player1] = CreateInstancedMat(shader, "Mat_P1_Trim", new Color(0.24f, 0.72f, 0.42f, 1f));

            _bodyMaterials[HumanoidVisualRole.Player2] = CreateInstancedMat(shader, "Mat_P2_Body", new Color(0.20f, 0.24f, 0.28f, 1f));
            _trimMaterials[HumanoidVisualRole.Player2] = CreateInstancedMat(shader, "Mat_P2_Trim", new Color(0.25f, 0.62f, 0.92f, 1f));

            _bodyMaterials[HumanoidVisualRole.StandardPatrolAI] = CreateInstancedMat(shader, "Mat_AI_PatrolBody", new Color(0.38f, 0.22f, 0.20f, 1f));
            _trimMaterials[HumanoidVisualRole.StandardPatrolAI] = CreateInstancedMat(shader, "Mat_AI_PatrolTrim", new Color(0.78f, 0.28f, 0.22f, 1f));

            _bodyMaterials[HumanoidVisualRole.HQCheckInSentryAI] = CreateInstancedMat(shader, "Mat_AI_SentryBody", new Color(0.38f, 0.22f, 0.20f, 1f));
            _trimMaterials[HumanoidVisualRole.HQCheckInSentryAI] = CreateInstancedMat(shader, "Mat_AI_SentryTrim", new Color(0.92f, 0.60f, 0.14f, 1f));
        }

        public Material GetBodyMaterial(HumanoidVisualRole role) => _bodyMaterials[role];
        public Material GetTrimMaterial(HumanoidVisualRole role) => _trimMaterials[role];

        private static Material CreateInstancedMat(Shader shader, string matName, Color color)
        {
            var mat = new Material(shader)
            {
                name = matName,
                enableInstancing = true
            };
            if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", color);
            else if (mat.HasProperty("_Color")) mat.SetColor("_Color", color);
            return mat;
        }
    }
}
