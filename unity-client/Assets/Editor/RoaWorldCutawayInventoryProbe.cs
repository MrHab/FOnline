using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Kromka.Authoring;
using Newtonsoft.Json;
using RealmOfAshes.Game;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Inventories the same renderers the runtime discovers in authored locations.</summary>
    public static class RoaWorldCutawayInventoryProbe
    {
        private static readonly int AlphaClipId = Shader.PropertyToID("_AlphaClip");
        private static readonly int SurfaceId = Shader.PropertyToID("_Surface");

        [MenuItem("Realm of Ashes/Checks/World cutaway inventory")]
        public static void Run()
        {
            const string locationPrefix = "Assets/Scenes/Kromka/Locations/";
            var scenes = EditorBuildSettings.scenes
                .Where(s => s.enabled && s.path.StartsWith(locationPrefix, StringComparison.Ordinal))
                .Select(s => s.path).Distinct().OrderBy(path => path, StringComparer.Ordinal).ToArray();
            if (scenes.Length == 0) throw new InvalidOperationException("No authored locations in Build Settings.");
            var setup = EditorSceneManager.GetSceneManagerSetup();
            if (Enumerable.Range(0, SceneManager.sceneCount).Any(i => SceneManager.GetSceneAt(i).isDirty))
                throw new InvalidOperationException("Save open scenes before starting the inventory.");
            string destination = Environment.GetEnvironmentVariable("ROA_CUTAWAY_INVENTORY")
                ?? Path.GetFullPath(Path.Combine(Application.dataPath, "../../output/acceptance/world-cutaway"));
            Directory.CreateDirectory(destination);
            var meshKeys = new Dictionary<string, object>(StringComparer.Ordinal);
            var meshKeyByInstance = new Dictionary<Mesh, string>();
            var materialBuffer = new List<Material>();
            string file = Path.Combine(destination, "scenes.ndjson");
            int completed = 0;
            using (var log = new StreamWriter(file))
            try
            {
                foreach (string path in scenes)
                {
                    Scene scene = EditorSceneManager.OpenScene(path, OpenSceneMode.Single);
                    var roots = scene.GetRootGameObjects();
                    var owner = roots.SelectMany(r => r.GetComponentsInChildren<RoaUnityLocationScene>(true)).Single();
                    RoaCoreZoneSceneFilter.HideRetired(owner);
                    var meshes = new Dictionary<string, int>(StringComparer.Ordinal);
                    int active = 0, unavailable = 0, ground = 0, walkFloors = 0, excluded = 0, skin = 0;
                    int nonPersistent = 0, roofParts = 0, orientedParts = 0;
                    int cutout = 0, blended = 0, buildBatched = 0, lod = 0;
                    foreach (var r in owner.GetComponentsInChildren<Renderer>(true))
                    {
                        if (!r.enabled || !r.gameObject.activeInHierarchy) { unavailable++; continue; }
                        active++;
                        if (r == owner.GroundRenderer) ground++;
                        if (r.GetComponentInParent<RoaAuthoredWalkFloor>() != null) walkFloors++;
                        if (!RoaRoofCutaway.IsEnvironmentCandidate(r, owner.GroundRenderer)) { excluded++; continue; }
                        if (r is SkinnedMeshRenderer) { skin++; continue; }
                        if ((GameObjectUtility.GetStaticEditorFlags(r.gameObject) & StaticEditorFlags.BatchingStatic) != 0)
                            buildBatched++;
                        if (r.GetComponentInParent<LODGroup>() != null) lod++;
                        r.GetSharedMaterials(materialBuffer);
                        if (materialBuffer.Exists(UsesCutout)) cutout++;
                        if (materialBuffer.Exists(UsesBlending)) blended++;
                        var authored = r.GetComponentInParent<KromkaPlacedObjectAuthoring>();
                        if (authored != null)
                        {
                            if (authored.GameplayTags.Contains("roof-cutaway")) roofParts++;
                            if (authored.GameplayTags.Contains("cutaway-oriented-bounds")) orientedParts++;
                        }
                        var filter = r.GetComponent<MeshFilter>();
                        if (filter == null || filter.sharedMesh == null) continue;
                        Mesh mesh = filter.sharedMesh;
                        string key;
                        if (!meshKeyByInstance.TryGetValue(mesh, out key))
                        {
                            if (!AssetDatabase.TryGetGUIDAndLocalFileIdentifier(mesh, out string guid, out long localId))
                            { nonPersistent++; continue; }
                            key = guid + ":" + localId;
                            meshKeyByInstance.Add(mesh, key);
                            if (!meshKeys.ContainsKey(key))
                            {
                                ulong triangles = 0;
                                for (int i = 0; i < mesh.subMeshCount; ++i)
                                    if (mesh.GetTopology(i) == MeshTopology.Triangles) triangles += mesh.GetIndexCount(i) / 3;
                                meshKeys.Add(key, new { name = mesh.name, asset = AssetDatabase.GetAssetPath(mesh),
                                    vertices = mesh.vertexCount, triangles, readable = mesh.isReadable });
                            }
                        }
                        meshes[key] = meshes.TryGetValue(key, out int current) ? current + 1 : 1;
                    }
                    log.WriteLine(JsonConvert.SerializeObject(new { id = owner.LocationId, path, active,
                        unavailable, ground, walkFloors, excluded, skin, nonPersistent, roofParts, orientedParts,
                        cutout, blended, buildBatched, lod, meshes }));
                    log.Flush();
                    if (++completed % 10 == 0)
                    {
                        meshKeyByInstance.Clear();
                        EditorUtility.UnloadUnusedAssetsImmediate(false);
                        GC.Collect();
                        File.WriteAllText(Path.Combine(destination, "mesh-catalog.json"), JsonConvert.SerializeObject(meshKeys));
                        Debug.Log($"[WORLD CUTAWAY] Inventoried {completed}/{scenes.Length}");
                    }
                }
                File.WriteAllText(Path.Combine(destination, "mesh-catalog.json"), JsonConvert.SerializeObject(meshKeys));
                Debug.Log($"[WORLD CUTAWAY] PASS: {completed} saved scenes, {meshKeys.Count} distinct meshes.");
            }
            finally
            {
                if (!Application.isBatchMode) EditorSceneManager.RestoreSceneManagerSetup(setup);
            }
        }

        private static bool UsesCutout(Material material)
            => material != null && (material.IsKeywordEnabled("_ALPHATEST_ON")
                || material.HasProperty(AlphaClipId) && material.GetFloat(AlphaClipId) > .5f
                || material.GetTag("RenderType", false, "") == "TransparentCutout");

        private static bool UsesBlending(Material material)
            => material != null && (material.IsKeywordEnabled("_SURFACE_TYPE_TRANSPARENT")
                || material.HasProperty(SurfaceId) && material.GetFloat(SurfaceId) > .5f
                || material.GetTag("RenderType", false, "") == "Transparent");
    }
}
