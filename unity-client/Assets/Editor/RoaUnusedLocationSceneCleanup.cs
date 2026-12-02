#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using Kromka;
using Kromka.Authoring;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Removes obsolete facility objects without rebuilding authored sector scenes.</summary>
    public static class RoaUnusedLocationSceneCleanup
    {
        static readonly string[] Zones = { "z_07_07", "z_09_09", "z_10_06", "z_11_07" };
        static readonly string[] Removed = { "coreBaseUprava", "coreBaseArtels", "coreBaseContour", "coreBaseLeague", "coreMarket" };
        static bool Obsolete(string value) => value != null && Removed.Any(id => value.Contains(id, StringComparison.Ordinal));
        static string Repo => Path.GetFullPath(Path.Combine(Application.dataPath, "../.."));

        public static void Run()
        {
            try
            {
                var report = new JObject();
                foreach (string zone in Zones)
                {
                    var scene = EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.ScenePath(zone));
                    var location = Object.FindFirstObjectByType<RoaUnityLocationScene>();
                    if (location == null || location.LocationId != zone) throw new Exception("Wrong sector: " + zone);
                    var all = scene.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<Transform>(true)).ToArray();
                    var targets = all.Where(t => Obsolete(t.name)
                        || Obsolete(t.GetComponent<KromkaPlacedObjectAuthoring>()?.StableObjectId)
                        || Obsolete(t.GetComponent<KromkaSiteAuthoring>()?.SiteId)
                        || Obsolete(t.GetComponent<RoaUnityLocationObject>()?.ObjectId)).Select(t => t.gameObject).ToArray();
                    if (targets.Any(target => target == location.gameObject || target == location.GroundRenderer.gameObject))
                        throw new Exception("Refusing to remove a sector root/ground");
                    int removed = 0;
                    foreach (var target in targets) if (target != null) { Object.DestroyImmediate(target); removed++; }
                    if (!EditorSceneManager.SaveScene(scene)) throw new Exception("Could not save " + zone);
                    report[zone] = removed;
                }
                Directory.CreateDirectory(Path.Combine(Repo, "Build/RemovedLocations"));
                File.WriteAllText(Path.Combine(Repo, "Build/RemovedLocations/scene-cleanup.json"), report.ToString());
                if (Environment.GetEnvironmentVariable("ROA_CLEANUP_ONLY") == "1")
                {
                    AssetDatabase.SaveAssets();
                    RoaWorldSceneAliasProbe.Run();
                    return;
                }
                Environment.SetEnvironmentVariable("ROA_SECTOR_IDS", string.Join(",", Zones.Concat(new[] { "settlement" })));
                RoaSectorSurfaceBaker.Run();
            }
            catch (Exception error) { Debug.LogException(error); if (Application.isBatchMode) EditorApplication.Exit(1); else throw; }
        }

        public static void BakeGlobal()
        {
            try
            {
                PruneGlobalMap();
                RoaWorldSurfaceBaker.Run();
            }
            catch (Exception error) { Debug.LogException(error); if (Application.isBatchMode) EditorApplication.Exit(1); else throw; }
        }

        public static void CaptureAndVerify()
        {
            try
            {
                string output = Path.Combine(Repo, "Build/RemovedLocations");
                Directory.CreateDirectory(output);
                var knownZones = Zones.Concat(new[] { "z_10_07" }).ToArray();
                string requested = Environment.GetEnvironmentVariable("ROA_CLEANUP_VERIFY_IDS");
                var verifyZones = string.IsNullOrWhiteSpace(requested) ? knownZones : requested.Split(',');
                if (verifyZones.Distinct().Count() != verifyZones.Length || verifyZones.Any(zone => !knownZones.Contains(zone)))
                    throw new Exception("Unknown or duplicated cleanup verification sector");
                if (string.IsNullOrWhiteSpace(requested)) PruneGlobalMap();
                foreach (string zone in verifyZones)
                {
                    string locationId = zone == "z_10_07" ? "settlement" : zone;
                    var scene = EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.ScenePath(locationId));
                    var location = Object.FindFirstObjectByType<RoaUnityLocationScene>();
                    if (location == null || location.LocationId != locationId) throw new Exception("Wrong sector: " + zone);
                    if (location.GetComponentsInChildren<Transform>(true).Any(t => Obsolete(t.name))
                        || location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true).Any(m => Obsolete(m.StableObjectId)))
                        throw new Exception("Obsolete facility still present in " + zone);
                    // Fixed view targets are inside active sectors, independent of deleted data or local recovery files.
                    var focus = zone == "z_07_07" ? new Vector2(103, 0)
                        : zone == "z_09_09" ? new Vector2(3, 104)
                        : zone == "z_10_06" ? new Vector2(54, 48)
                        : zone == "z_11_07" ? new Vector2(-101, 0) : Vector2.zero;
                    var center = new Vector3(focus.x, 0, focus.y);
                    var ground = location.GroundRenderer.GetComponent<MeshCollider>();
                    Physics.SyncTransforms();
                    var bounds = location.GroundRenderer.bounds;
                    var origin = new Vector3(center.x, bounds.max.y + 10, center.z);
                    if (ground == null || !ground.Raycast(new Ray(origin, Vector3.down), out RaycastHit hit, bounds.size.y + 20))
                        throw new Exception("Missing solid terrain at removed facility " + zone
                            + "; collider=" + ground + "; enabled=" + ground?.enabled + "; bounds=" + bounds);
                    center.y = hit.point.y + 1;
                    foreach (var oldCamera in Object.FindObjectsByType<Camera>(FindObjectsSortMode.None)) oldCamera.enabled = false;
                    var camera = new GameObject("Cleanup audit camera").AddComponent<Camera>();
                    camera.orthographic = true; camera.orthographicSize = 42; camera.nearClipPlane = .05f; camera.farClipPlane = 2000;
                    camera.clearFlags = CameraClearFlags.SolidColor; camera.backgroundColor = new Color(.24f, .28f, .29f);
                    camera.transform.position = center + new Vector3(35, 45, -50); camera.transform.LookAt(center);
                    location.GroundRenderer.SetPropertyBlock(null, 0);
                    foreach (var size in new[] { new Vector2Int(1280, 720), new Vector2Int(896, 414) })
                    {
                        var target = new RenderTexture(size.x, size.y, 24);
                        var pixels = new Texture2D(size.x, size.y, TextureFormat.RGB24, false);
                        var previous = RenderTexture.active;
                        try
                        {
                            camera.targetTexture = target; camera.Render(); RenderTexture.active = target;
                            pixels.ReadPixels(new Rect(0, 0, size.x, size.y), 0, 0); pixels.Apply();
                            File.WriteAllBytes(Path.Combine(output, zone + "-" + size.x + "x" + size.y + ".png"), pixels.EncodeToPNG());
                        }
                        finally { camera.targetTexture = null; RenderTexture.active = previous; Object.DestroyImmediate(pixels); Object.DestroyImmediate(target); }
                    }
                }
                Debug.Log("[REMOVED LOCATION SCENES] PASS: " + verifyZones.Length + " sectors, no obsolete objects, solid ground, desktop/mobile landscape renders");
                Environment.SetEnvironmentVariable("ROA_SECTOR_IDS", string.Join(",", verifyZones));
                if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ROA_VISUAL_BOUNDS_OUT")))
                    Environment.SetEnvironmentVariable("ROA_VISUAL_BOUNDS_OUT", Path.Combine(output, "visual-measurements.json"));
                RoaSectorVisualClearanceProbe.Run();
            }
            catch (Exception error) { Debug.LogException(error); if (Application.isBatchMode) EditorApplication.Exit(1); else throw; }
        }

        static void PruneGlobalMap()
        {
            string recovery = Path.Combine(Repo, "Build/RemovedLocations/global-map-before-reference-cleanup.unity");
            Directory.CreateDirectory(Path.GetDirectoryName(recovery));
            if (!File.Exists(recovery)) File.Copy(Path.Combine(Application.dataPath, "../" + KromkaLocationSceneCatalog.WorldMapScenePath), recovery);
            var scene = EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.WorldMapScenePath);
            var targets = scene.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<Transform>(true))
                .Where(t => Obsolete(t.name) || Obsolete(t.GetComponent<RoaGlobalMapNodeAnchor>()?.NodeId))
                .Select(t => t.gameObject).ToArray();
            var deletedRenderers = targets.Where(target => target != null)
                .SelectMany(target => target.GetComponentsInChildren<MeshRenderer>(true)).ToHashSet();
            // Canonical clipping originals are parallel arrays. Remove a deleted node's entries
            // together so subsequent partial world bakes retain a valid reference closure.
            foreach (var owner in scene.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<RoaWorldMapSectorAppearance>(true)))
            {
                if (owner.OriginalRenderers == null || owner.OriginalRenderers.Length == 0) continue;
                if (owner.OriginalMeshes == null || owner.OriginalEnabled == null
                    || owner.OriginalMeshes.Length != owner.OriginalRenderers.Length
                    || owner.OriginalEnabled.Length != owner.OriginalRenderers.Length)
                    throw new Exception("Mismatched canonical clipping original arrays");
                // Model streaming already extracted these renderers into tile prefabs.
                // Keep every live original; dead renderer slots cannot participate in a bake.
                var keep = Enumerable.Range(0, owner.OriginalRenderers.Length)
                    .Where(index => owner.OriginalRenderers[index] != null
                        && !deletedRenderers.Contains(owner.OriginalRenderers[index])).ToArray();
                Debug.Log("[GLOBAL CLIPPING ORIGINALS] retained " + keep.Length + " live entries of " + owner.OriginalRenderers.Length);
                owner.OriginalRenderers = keep.Select(index => owner.OriginalRenderers[index]).ToArray();
                owner.OriginalMeshes = keep.Select(index => owner.OriginalMeshes[index]).ToArray();
                owner.OriginalEnabled = keep.Select(index => owner.OriginalEnabled[index]).ToArray();
            }
            foreach (var target in targets) if (target != null) Object.DestroyImmediate(target);
            if (!EditorSceneManager.SaveScene(scene)) throw new Exception("Could not save cleaned global map");
            EditorSceneManager.OpenScene(scene.path);
            if (Object.FindObjectsByType<RoaGlobalMapNodeAnchor>(FindObjectsInactive.Include, FindObjectsSortMode.None)
                .Any(anchor => Obsolete(anchor.NodeId))) throw new Exception("Deleted global map node remains");
            Debug.Log("[REMOVED GLOBAL LOCATIONS] PASS: obsolete nodes and architecture removed, clipping originals preserved");
        }
    }
}
#endif
