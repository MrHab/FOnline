using System;
using System.Collections.Generic;
using System.Linq;
using RealmOfAshes.Game;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace RealmOfAshes.EditorTools
{
    /// <summary>
    /// Replaces only the map's decorative model pass with meshes grouped by material
    /// and a 2x2-sector area. The complete editable hierarchy is kept as a prefab
    /// outside the scene so later map bakes can be repeated without losing placements.
    /// Terrain, roads, anchors, live markers and the deferred effects are untouched.
    /// </summary>
    public static class RoaWorldMapStaticModelBaker
    {
        public const string SourcePath = "Assets/Scenes/Kromka/KromkaGlobalMapModelsSource.prefab";
        public const string MeshPath = "Assets/Scenes/Kromka/KromkaGlobalMapCombinedMeshes.asset";
        private const string RootName = "EnvironmentModels_ModelPass_EDITABLE";
        private const string CombinedName = "WorldMapStaticCombines_BAKED";
        private const float ChunkSize = 4f; // two authored 20 km sectors at WorldScale 0.1
        private const int MaxVertices = 60000;

        private sealed class Part
        {
            public Mesh Mesh;
            public int Submesh;
            public Matrix4x4 Transform;
            public Material Material;
            public ShadowCastingMode Shadows;
            public bool ReceiveShadows;
            public int ChunkX;
            public int ChunkZ;
        }

        private sealed class Group
        {
            public Material Material;
            public ShadowCastingMode Shadows;
            public bool ReceiveShadows;
            public int ChunkX;
            public int ChunkZ;
            public readonly List<Part> Parts = new List<Part>();
            public int Vertices;
        }

        [MenuItem("Realm of Ashes/World Map/Bake Static Model Groups")]
        public static void BakeSavedScene()
        {
            if (!Application.isBatchMode && !EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
            Scene scene = EditorSceneManager.OpenScene(RoaWorldMapSceneSplitBaker.BasePath, OpenSceneMode.Single);
            Transform root = scene.GetRootGameObjects()
                .SelectMany(top => top.GetComponentsInChildren<Transform>(true))
                .FirstOrDefault(node => node.name == RootName);
            if (root == null) throw new InvalidOperationException("Missing map model pass");
            Bake(root, true);
            RoaWorldMapStreamedModelsBaker.Extract(root);
            EditorSceneManager.MarkSceneDirty(scene);
            EditorSceneManager.SaveScene(scene);
            AssetDatabase.SaveAssets();
        }

        /// <summary>Called after rebuilding the authored map; an already baked root is left alone.</summary>
        public static void Bake(Transform targetRoot, bool force = false)
        {
            Transform oldCombined = targetRoot.Find(CombinedName);
            if (oldCombined != null && !force) return;
            if (oldCombined == null && !force
                && targetRoot.GetComponentsInChildren<MeshRenderer>(true).Length == 0
                && RoaWorldMapStreamedModelsBaker.TilePrefabPaths().Length > 0)
                return;
            if (oldCombined == null)
            {
                if (targetRoot.GetComponentsInChildren<MeshRenderer>(true).Length == 0
                    && AssetDatabase.LoadAssetAtPath<GameObject>(SourcePath) == null)
                    throw new InvalidOperationException("No decorative models to bake");
                if (targetRoot.GetComponentsInChildren<MeshRenderer>(true).Length > 0)
                {
                    if (PrefabUtility.SaveAsPrefabAsset(targetRoot.gameObject, SourcePath, out bool saved) == null || !saved)
                        throw new InvalidOperationException("Could not preserve editable global map models");
                }
            }
            GameObject source = PrefabUtility.LoadPrefabContents(SourcePath);
            try
            {
                var parts = new List<Part>();
                var extras = new List<Renderer>();
                foreach (Renderer renderer in source.GetComponentsInChildren<Renderer>(true))
                {
                    if (!renderer.gameObject.activeInHierarchy || !renderer.enabled) continue;
                    // An unsupported parent is copied with its complete subtree.
                    // Never add its children to the combined mesh a second time.
                    if (extras.Any(parent => renderer.transform.IsChildOf(parent.transform))) continue;
                    MeshRenderer meshRenderer = renderer as MeshRenderer;
                    MeshFilter filter = meshRenderer != null ? renderer.GetComponent<MeshFilter>() : null;
                    if (meshRenderer == null || filter == null || filter.sharedMesh == null
                        || renderer.lightmapIndex >= 0)
                    {
                        extras.Add(renderer);
                        continue;
                    }
                    Mesh mesh = filter.sharedMesh;
                    Material[] materials = meshRenderer.sharedMaterials;
                    if (materials.Length < mesh.subMeshCount || materials.Take(mesh.subMeshCount).Any(mat => mat == null))
                    {
                        extras.Add(renderer);
                        continue;
                    }
                    Matrix4x4 transform = source.transform.worldToLocalMatrix * renderer.localToWorldMatrix;
                    Vector3 center = transform.MultiplyPoint3x4(mesh.bounds.center);
                    int chunkX = Mathf.FloorToInt((center.x + 19f) / ChunkSize);
                    int chunkZ = Mathf.FloorToInt((15f - center.z) / ChunkSize);
                    for (int submesh = 0; submesh < mesh.subMeshCount; submesh++)
                        parts.Add(new Part
                        {
                            Mesh = mesh,
                            Submesh = submesh,
                            Transform = transform,
                            Material = materials[submesh],
                            Shadows = renderer.shadowCastingMode,
                            ReceiveShadows = renderer.receiveShadows,
                            ChunkX = chunkX,
                            ChunkZ = chunkZ
                        });
                }
                if (parts.Count == 0 && extras.Count == 0)
                    throw new InvalidOperationException("No visible static map models found");

                var groups = new List<Group>();
                foreach (Part part in parts)
                {
                    Group group = groups.LastOrDefault(candidate => candidate.Material == part.Material
                        && candidate.Shadows == part.Shadows && candidate.ReceiveShadows == part.ReceiveShadows
                        && candidate.ChunkX == part.ChunkX && candidate.ChunkZ == part.ChunkZ
                        && candidate.Vertices + part.Mesh.vertexCount <= MaxVertices);
                    if (group == null)
                    {
                        group = new Group { Material = part.Material, Shadows = part.Shadows,
                            ReceiveShadows = part.ReceiveShadows, ChunkX = part.ChunkX, ChunkZ = part.ChunkZ };
                        groups.Add(group);
                    }
                    group.Parts.Add(part);
                    group.Vertices += part.Mesh.vertexCount;
                }

                // Do not delete the authored hierarchy until all source geometry is checked.
                foreach (Transform child in targetRoot.Cast<Transform>().ToArray())
                    UnityEngine.Object.DestroyImmediate(child.gameObject);
                if (AssetDatabase.LoadAssetAtPath<Mesh>(MeshPath) != null) AssetDatabase.DeleteAsset(MeshPath);
                var output = new GameObject(CombinedName);
                output.layer = RoaWorldMap3D.MapLayer;
                output.transform.SetParent(targetRoot, false);
                bool firstMesh = true;
                int index = 0;
                foreach (Group group in groups)
                {
                    var mesh = new Mesh { name = "MapStatic_" + index.ToString("D4"), indexFormat = IndexFormat.UInt32 };
                    var instances = group.Parts.Select(part => new CombineInstance
                    {
                        mesh = part.Mesh,
                        subMeshIndex = part.Submesh,
                        transform = part.Transform
                    }).ToArray();
                    mesh.CombineMeshes(instances, true, true);
                    if (mesh.vertexCount == 0) throw new InvalidOperationException("Empty static map group " + index);
                    if (firstMesh) { AssetDatabase.CreateAsset(mesh, MeshPath); firstMesh = false; }
                    else AssetDatabase.AddObjectToAsset(mesh, MeshPath);
                    var child = new GameObject(mesh.name);
                    child.layer = RoaWorldMap3D.MapLayer;
                    child.transform.SetParent(output.transform, false);
                    child.AddComponent<MeshFilter>().sharedMesh = mesh;
                    MeshRenderer renderer = child.AddComponent<MeshRenderer>();
                    renderer.sharedMaterial = group.Material;
                    renderer.shadowCastingMode = group.Shadows;
                    renderer.receiveShadows = group.ReceiveShadows;
                    index++;
                }
                var copiedParents = new Dictionary<Transform, Transform>
                {
                    [source.transform] = output.transform
                };
                foreach (Renderer extra in extras)
                    CloneRenderer(extra, source.transform, copiedParents);
                EditorUtility.SetDirty(targetRoot.gameObject);
                Debug.Log("[ROA MAP STATIC] " + parts.Count + " mesh parts -> " + index
                    + " combined renderers, "
                    + extras.Count + " renderer subtrees; editable source: " + SourcePath);
            }
            finally { PrefabUtility.UnloadPrefabContents(source); }
        }

        private static void CloneRenderer(Renderer original, Transform sourceRoot,
            Dictionary<Transform, Transform> copiedParents)
        {
            Transform parent = CopyParent(original.transform.parent, sourceRoot, copiedParents);
            GameObject clone = UnityEngine.Object.Instantiate(original.gameObject, parent, false);
            clone.name = original.gameObject.name;
            clone.transform.localPosition = original.transform.localPosition;
            clone.transform.localRotation = original.transform.localRotation;
            clone.transform.localScale = original.transform.localScale;
            foreach (Transform node in clone.GetComponentsInChildren<Transform>(true))
                node.gameObject.layer = RoaWorldMap3D.MapLayer;
        }

        private static Transform CopyParent(Transform original, Transform sourceRoot,
            Dictionary<Transform, Transform> copiedParents)
        {
            if (original == null) throw new InvalidOperationException("Renderer lies outside the source model root");
            if (copiedParents.TryGetValue(original, out Transform copy)) return copy;
            Transform parent = CopyParent(original.parent, sourceRoot, copiedParents);
            var node = new GameObject(original.name + "_Transform");
            node.layer = RoaWorldMap3D.MapLayer;
            node.transform.SetParent(parent, false);
            node.transform.localPosition = original.localPosition;
            node.transform.localRotation = original.localRotation;
            node.transform.localScale = original.localScale;
            copiedParents.Add(original, node.transform);
            return node.transform;
        }
    }
}
