#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using Explorator.MechanicGym;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Explorator.Editor
{
    /// <summary>
    /// Unity Editor builder generating and saving the complete GDO v1.0 Mechanic Gym scene
    /// (<c>Assets/_Project/Scenes/MechanicGym.unity</c>) with Static Batching, Occlusion Culling flags,
    /// GPU-instanced URP Lit greybox materials, and zero dynamic mesh generation at runtime.
    /// </summary>
    public static class MechanicGymSceneBuilder
    {
        public const string SceneOutputPath = "Assets/_Project/Scenes/MechanicGym.unity";
        private const string MaterialFolder = "Assets/_Project/Materials/MechanicGym";

        [MenuItem("Explorator/Build & Bake Mechanic Gym Scene", priority = 10)]
        public static void BuildAndSaveMechanicGymScene()
        {
            EnsureDirectoryExists(Path.GetDirectoryName(SceneOutputPath));
            EnsureDirectoryExists(MaterialFolder);

            Scene scene = EditorSceneManager.NewScene(NewSceneSetup.DefaultGameObjects, NewSceneMode.Single);
            Dictionary<GreyboxVisualCategory, Material> materials = CreateOrLoadInstancedMaterials();

            var rootObj = new GameObject("MechanicGymRoot");
            rootObj.AddComponent<MechanicGymSceneRunner>();
            rootObj.AddComponent<MechanicGymDiagnosticOverlay>();

            MechanicGymLayoutBlueprint blueprint = MechanicGymLayoutBlueprint.BuildDefault();
            MechanicGymGeometryBuilder.BuildGreyboxHierarchy(
                blueprint,
                rootObj.transform,
                cat => materials[cat],
                ConfigureStaticFlags);

            // Position default camera looking at Central Hub
            Camera mainCam = Camera.main;
            if (mainCam != null)
            {
                mainCam.transform.position = new Vector3(0f, 6f, -12f);
                mainCam.transform.LookAt(new Vector3(0f, 1.5f, 4f));
            }

            EditorSceneManager.SaveScene(scene, SceneOutputPath);
            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();
            Debug.Log($"[Explorator] Built and baked Mechanic Gym scene at: {SceneOutputPath}");
        }

        private static void ConfigureStaticFlags(GameObject go, bool isOccluder)
        {
            StaticEditorFlags flags = StaticEditorFlags.BatchingStatic | StaticEditorFlags.OccludeeStatic;
            if (isOccluder)
            {
                flags |= StaticEditorFlags.OccluderStatic;
            }

            GameObjectUtility.SetStaticEditorFlags(go, flags);
        }

        private static Dictionary<GreyboxVisualCategory, Material> CreateOrLoadInstancedMaterials()
        {
            Shader shader = Shader.Find("Universal Render Pipeline/Lit")
                ?? Shader.Find("Standard")
                ?? Shader.Find("Sprites/Default");

            var dict = new Dictionary<GreyboxVisualCategory, Material>(10);
            foreach (GreyboxVisualCategory cat in Enum.GetValues(typeof(GreyboxVisualCategory)))
            {
                string assetPath = $"{MaterialFolder}/Mat_Greybox_{cat}.mat";
                Material mat = AssetDatabase.LoadAssetAtPath<Material>(assetPath);
                if (mat == null)
                {
                    mat = new Material(shader);
                    mat.enableInstancing = true;
                    Color c = MechanicGymGeometryBuilder.GetColorForCategory(cat);
                    if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", c);
                    else if (mat.HasProperty("_Color")) mat.SetColor("_Color", c);
                    AssetDatabase.CreateAsset(mat, assetPath);
                }
                dict[cat] = mat;
            }

            return dict;
        }

        private static void EnsureDirectoryExists(string assetRelativeDir)
        {
            if (string.IsNullOrEmpty(assetRelativeDir)) return;
            string fullPath = Path.Combine(Directory.GetCurrentDirectory(), assetRelativeDir);
            if (!Directory.Exists(fullPath))
            {
                Directory.CreateDirectory(fullPath);
            }
        }
    }
}
#endif
