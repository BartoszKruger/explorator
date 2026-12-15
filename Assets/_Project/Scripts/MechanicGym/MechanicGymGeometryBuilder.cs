using System;
using System.Collections.Generic;
using UnityEngine;

namespace Explorator.MechanicGym
{
    /// <summary>
    /// Builds deterministic greybox architectural geometry and world-space station signage
    /// from <see cref="MechanicGymLayoutBlueprint"/> using GPU-instanced URP Lit greybox materials.
    /// Used once during Editor scene baking (with Static Batching &amp; Occlusion Culling flags)
    /// or once at scene load if launched in an unbaked scene.
    /// </summary>
    public static class MechanicGymGeometryBuilder
    {
        public const string StaticGeometryRootName = "MechanicGym_StaticGeometry";

        public static GameObject BuildGreyboxHierarchy(
            MechanicGymLayoutBlueprint blueprint,
            Transform parent,
            Func<GreyboxVisualCategory, Material> materialResolver = null,
            Action<GameObject, bool> onConfigureStaticObject = null)
        {
            if (blueprint == null)
            {
                return null;
            }

            Dictionary<GreyboxVisualCategory, Material> fallbackMaterials = null;
            if (materialResolver == null)
            {
                fallbackMaterials = CreateRuntimeGreyboxMaterials();
                materialResolver = cat => fallbackMaterials[cat];
            }

            var root = new GameObject(StaticGeometryRootName);
            if (parent != null)
            {
                root.transform.SetParent(parent, false);
            }

            var stationParents = new Dictionary<GymStationId, Transform>(10);
            for (int i = 0; i < blueprint.GeometryBlocks.Count; i++)
            {
                GreyboxBlockSpec block = blueprint.GeometryBlocks[i];
                Transform stationRoot = GetOrCreateStationRoot(block.Station, root.transform, stationParents);

                PrimitiveType primitive = block.Category == GreyboxVisualCategory.Pipe
                    ? PrimitiveType.Cylinder
                    : PrimitiveType.Cube;

                GameObject go = GameObject.CreatePrimitive(primitive);
                go.name = block.Name;
                go.transform.SetParent(stationRoot, false);
                go.transform.position = block.Center;

                if (primitive == PrimitiveType.Cylinder)
                {
                    // Orient cylinder along longest axis for vertical/horizontal pipes
                    if (block.Size.z > block.Size.y && block.Size.z >= block.Size.x)
                    {
                        go.transform.rotation = Quaternion.Euler(90f, 0f, 0f);
                        go.transform.localScale = new Vector3(block.Size.x, block.Size.z * 0.5f, block.Size.y);
                    }
                    else if (block.Size.x > block.Size.y)
                    {
                        go.transform.rotation = Quaternion.Euler(0f, 0f, 90f);
                        go.transform.localScale = new Vector3(block.Size.y, block.Size.x * 0.5f, block.Size.z);
                    }
                    else
                    {
                        go.transform.localScale = new Vector3(block.Size.x, block.Size.y * 0.5f, block.Size.z);
                    }
                }
                else
                {
                    go.transform.localScale = block.Size;
                }

                Renderer renderer = go.GetComponent<Renderer>();
                if (renderer != null)
                {
                    renderer.sharedMaterial = materialResolver(block.Category);
                }

                Collider collider = go.GetComponent<Collider>();
                if (collider != null
                    && (block.IsTriggerColliderOnly
                        || block.Category == GreyboxVisualCategory.Pipe
                        || block.Category == GreyboxVisualCategory.Ledge))
                {
                    collider.isTrigger = true;
                }

                bool isOccluder = !block.IsTriggerColliderOnly
                    && (block.Category == GreyboxVisualCategory.Wall
                        || block.Category == GreyboxVisualCategory.Floor
                        || block.Category == GreyboxVisualCategory.CoverHigh
                        || block.Category == GreyboxVisualCategory.Platform);

                onConfigureStaticObject?.Invoke(go, isOccluder);
            }

            // World-space signage per station
            var signageRoot = new GameObject("StationSignage");
            signageRoot.transform.SetParent(root.transform, false);
            for (int i = 0; i < blueprint.Signage.Count; i++)
            {
                GymSignageSpec sign = blueprint.Signage[i];
                var labelObj = new GameObject($"Sign_{sign.Station}_{i}");
                labelObj.transform.SetParent(signageRoot.transform, false);
                labelObj.transform.position = sign.Position;

                TextMesh textMesh = labelObj.AddComponent<TextMesh>();
                textMesh.text = sign.Label;
                textMesh.fontSize = 32;
                textMesh.characterSize = 0.14f;
                textMesh.anchor = TextAnchor.MiddleCenter;
                textMesh.alignment = TextAlignment.Center;
                textMesh.color = Color.white;
            }

            // Runtime static batching combination when built outside Editor bake
            if (onConfigureStaticObject == null)
            {
                StaticBatchingUtility.Combine(root);
            }

            return root;
        }

        public static Dictionary<GreyboxVisualCategory, Material> CreateRuntimeGreyboxMaterials()
        {
            Shader shader = Shader.Find("Universal Render Pipeline/Lit")
                ?? Shader.Find("Standard")
                ?? Shader.Find("Sprites/Default");

            var dict = new Dictionary<GreyboxVisualCategory, Material>(10);
            foreach (GreyboxVisualCategory cat in Enum.GetValues(typeof(GreyboxVisualCategory)))
            {
                var mat = new Material(shader);
                mat.name = $"Mat_Greybox_{cat}";
                mat.enableInstancing = true;
                Color c = GetColorForCategory(cat);
                if (mat.HasProperty("_BaseColor"))
                {
                    mat.SetColor("_BaseColor", c);
                }
                else if (mat.HasProperty("_Color"))
                {
                    mat.SetColor("_Color", c);
                }
                dict[cat] = mat;
            }

            return dict;
        }

        public static Color GetColorForCategory(GreyboxVisualCategory category)
        {
            switch (category)
            {
                case GreyboxVisualCategory.Floor: return new Color(0.24f, 0.25f, 0.27f, 1f);
                case GreyboxVisualCategory.Wall: return new Color(0.45f, 0.47f, 0.50f, 1f);
                case GreyboxVisualCategory.CoverLow: return new Color(0.25f, 0.45f, 0.72f, 1f);
                case GreyboxVisualCategory.CoverHigh: return new Color(0.18f, 0.62f, 0.75f, 1f);
                case GreyboxVisualCategory.Pipe: return new Color(0.15f, 0.78f, 0.72f, 1f);
                case GreyboxVisualCategory.Ledge: return new Color(0.30f, 0.75f, 0.35f, 1f);
                case GreyboxVisualCategory.CoopBoostAnchor: return new Color(0.75f, 0.28f, 0.78f, 1f);
                case GreyboxVisualCategory.TriggerZone: return new Color(0.88f, 0.65f, 0.15f, 1f);
                case GreyboxVisualCategory.ReservedPedestal: return new Color(0.32f, 0.32f, 0.32f, 1f);
                case GreyboxVisualCategory.Platform: return new Color(0.55f, 0.56f, 0.58f, 1f);
                default: return Color.gray;
            }
        }

        private static Transform GetOrCreateStationRoot(
            GymStationId station,
            Transform root,
            Dictionary<GymStationId, Transform> cache)
        {
            if (cache.TryGetValue(station, out Transform existing))
            {
                return existing;
            }

            var go = new GameObject(station.ToString());
            go.transform.SetParent(root, false);
            cache[station] = go.transform;
            return go.transform;
        }
    }
}
