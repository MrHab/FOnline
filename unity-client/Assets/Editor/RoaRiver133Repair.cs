#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using Kromka;
using Kromka.Authoring;
using Kromka.EditorTools;
using RealmOfAshes.Game;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    [InitializeOnLoad]
    public static class RoaRiver133Repair
    {
        const string Work = "D:/FOnline-work-runtime/river133";
        const string Id = "z_10_09";
        static RoaRiver133Repair() { if (!AssetDatabase.IsAssetImportWorkerProcess()) EditorApplication.update += Poll; }
        static void Poll()
        {
            string request = Application.dataPath + "/../Library/River133.request";
            if (EditorApplication.isCompiling || EditorApplication.isUpdating || !File.Exists(request)) return;
            string action = File.ReadAllText(request).Trim(); File.Delete(request);
            try { if (action == "survey") Survey(); else if (action == "export") ExportGround(); else if (action == "apply") Apply(); else if (action == "review") Review(); else if (action == "photos") Photos(); else if (action == "release") ReleaseAuthoringCaches(); else throw new InvalidOperationException("Unknown river action: " + action); }
            catch (Exception error) { Directory.CreateDirectory(Work); File.WriteAllText(Work + "/error.txt", error.ToString()); Debug.LogException(error); }
        }
        static void Idle()
        {
            Need(!EditorApplication.isPlayingOrWillChangePlaymode, "Exit Play before editing the river");
            for (int i = 0; i < UnityEngine.SceneManagement.SceneManager.sceneCount; i++)
                Need(!UnityEngine.SceneManagement.SceneManager.GetSceneAt(i).isDirty, "An open scene has unsaved changes");
            Directory.CreateDirectory(Work);
        }
        public static void ExportGround()
        {
            Idle(); string[] names = { "ROA_GROUND_LATTICE_INPUT", "ROA_GROUND_LATTICE_OUT", "ROA_SURFACE_PREVIEW_INPUT" };
            string[] old = names.Select(Environment.GetEnvironmentVariable).ToArray();
            try
            {
                ReleaseAuthoringCaches();
                Environment.SetEnvironmentVariable(names[0], Work + "/lattice-request.json");
                Environment.SetEnvironmentVariable(names[1], Work + "/lattice-export.json");
                Environment.SetEnvironmentVariable(names[2], Work + "/lattice-request.json");
                LoadRequestProfiles(); RoaSectorGroundLatticeExport.Run();
            }
            finally { for (int i = 0; i < names.Length; i++) Environment.SetEnvironmentVariable(names[i], old[i]); RoaSectorSurface.ReloadAuthoredCatalog(); }
        }
        static void LoadRequestProfiles()
        {
            var documents = RoaSectorProfileSplit.Documents(File.ReadAllText(Work + "/lattice-request.json"));
            var profiles = new System.Collections.Generic.Dictionary<string, RoaSectorSurface.Profile>(StringComparer.Ordinal);
            foreach (string document in documents)
            {
                var header = JsonUtility.FromJson<RoaSectorSurface.Profile>(RoaSectorProfileSplit.Header(document).ToString(Newtonsoft.Json.Formatting.None));
                bool neighbour = Mathf.Abs(header.mapMinX - 200) <= 20 && Mathf.Abs(header.mapMinY - 180) <= 20;
                if (neighbour) profiles.Add(header.locationId, RoaFiniteRoadFormation.DecodeCatalog("{\"profiles\":[" + document + "]}").Single());
            }
            Need(profiles.Count == 9, "Incomplete genuine request boundary closure");
            typeof(RoaSectorSurface).GetField("_profiles", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic).SetValue(null, profiles);
            GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
        }
        static void ReleaseAuthoringCaches()
        {
            // These indexes hold old profile instances after a preview reload.
            // Clear only geometry caches in idle authoring, then release temporary
            // managed documents before importing another native request.
            RoaSectorSurface.ReloadAuthoredCatalog();
            foreach (string name in new[] { "WaterIndexes", "RailIndexes", "BoundaryNeighbours" })
                (typeof(RoaSectorSurface).GetField(name, System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)
                    ?.GetValue(null) as System.Collections.IDictionary)?.Clear();
            EditorUtility.UnloadUnusedAssetsImmediate(); GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
        }
        static void Backup(string relative)
        {
            string project = Path.GetFullPath(Application.dataPath + "/..");
            string target = Work + "/backup/" + relative; Directory.CreateDirectory(Path.GetDirectoryName(target));
            if (!File.Exists(target)) File.Copy(Path.Combine(project, relative), target);
        }
        static void LoadSelectedProfiles()
        {
            ReleaseAuthoringCaches();
            RoaRuntimeSectorCatalogBuild.PreparePlayCatalog();
            var catalog = new RoaRuntimeSectorCatalog();
            var target = catalog.Headers.Single(p => p.zoneId == Id);
            var profiles = catalog.Headers.ToDictionary(p => p.locationId,
                p => Mathf.Abs(p.mapMinX - target.mapMinX) <= target.mapSpan && Mathf.Abs(p.mapMinY - target.mapMinY) <= target.mapSpan
                    ? catalog.Find(p.locationId) : p, StringComparer.Ordinal);
            // Same boundary-closure loading used by RoaCivicWorldOverviewRefresh:
            // untouched overview roots need bounds; native neighbours need full profiles.
            typeof(RoaSectorSurface).GetField("_profiles", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic).SetValue(null, profiles);
        }
        public static void Apply()
        {
            Idle(); var setup = EditorSceneManager.GetSceneManagerSetup();
            string sectors = Environment.GetEnvironmentVariable("ROA_SECTOR_IDS"), world = Environment.GetEnvironmentVariable("ROA_WORLD_SECTOR_IDS");
            try
            {
                foreach (string file in new[] { KromkaLocationSceneCatalog.ScenePath(Id), KromkaLocationSceneCatalog.WorldMapScenePath,
                    "Assets/Art/Kromka/SectorSurfaces/" + Id + ".asset", "Assets/Art/Kromka/WorldSectorSurfaces.asset" }) Backup(file);
                LoadSelectedProfiles();
                Environment.SetEnvironmentVariable("ROA_SECTOR_IDS", Id); Environment.SetEnvironmentVariable("ROA_WORLD_SECTOR_IDS", Id);
                RoaSectorSurfaceBaker.Run(false);
                GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
                RoaWorldSurfaceBaker.Run(false);
                File.WriteAllText(Work + "/bake.json", new JObject { ["status"] = "PASS", ["sectors"] = new JArray(Id), ["savedLocalAndWorld"] = true }.ToString());
            }
            finally
            {
                Environment.SetEnvironmentVariable("ROA_SECTOR_IDS", sectors); Environment.SetEnvironmentVariable("ROA_WORLD_SECTOR_IDS", world);
                EditorSceneManager.RestoreSceneManagerSetup(setup);
            }
        }
        static void Review()
        {
            Idle(); var setup = EditorSceneManager.GetSceneManagerSetup();
            string ids = Environment.GetEnvironmentVariable("ROA_SECTOR_IDS"), report = Environment.GetEnvironmentVariable("ROA_WALK_REPORT"), interactions = Environment.GetEnvironmentVariable("ROA_INTERACTION_PATHS");
            try
            {
                LoadSelectedProfiles();
                Environment.SetEnvironmentVariable("ROA_SECTOR_IDS", Id);
                Environment.SetEnvironmentVariable("ROA_WALK_REPORT", Work + "/walk.json");
                RoaSectorWalkProbe.RunForAcceptance();
                Environment.SetEnvironmentVariable("ROA_INTERACTION_PATHS", Work + "/resource-paths.json");
                RoaSectorInteractionProbe.RunForAcceptance();
                EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.ScenePath(Id));
                var local = Object.FindFirstObjectByType<RoaUnityLocationScene>();
                var filter = local.GroundRenderer.GetComponent<MeshFilter>();
                File.WriteAllText(Work + "/native-after.json", new JObject {
                    ["zoneId"] = Id, ["vertices"] = new JArray(filter.sharedMesh.vertices.Select(v => { Vector3 p = local.transform.InverseTransformPoint(filter.transform.TransformPoint(v)); return new JArray(p.x,p.y,p.z); })),
                    ["indices"] = new JArray(filter.sharedMesh.triangles) }.ToString(Newtonsoft.Json.Formatting.None));
                CaptureLocalEvidence(local);
                EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.WorldMapScenePath);
                var map = Object.FindFirstObjectByType<RoaUnityGlobalMapScene>();
                var appearance = map.GetComponentsInChildren<RoaWorldMapSectorAppearance>(true).Single(a => a.name == Id + "_LocalAppearance");
                var ground = appearance.GetComponentsInChildren<MeshFilter>(true).First(f => f.name.StartsWith("WorldSectorGround_"));
                Bounds bounds = ground.GetComponent<Renderer>().bounds;
                foreach (bool mobile in new[] { false, true })
                {
                    appearance.SetMobile(mobile);
                    Capture(bounds.center, Mathf.Max(bounds.size.x, bounds.size.z) * .62f, "after-world", mobile, true);
                }
                File.WriteAllText(Work + "/review.json", "{\"status\":\"PASS\",\"nativeWalking\":true,\"desktopAndMobile\":true}");
            }
            finally
            {
                Environment.SetEnvironmentVariable("ROA_SECTOR_IDS", ids); Environment.SetEnvironmentVariable("ROA_WALK_REPORT", report);
                Environment.SetEnvironmentVariable("ROA_INTERACTION_PATHS", interactions);
                EditorSceneManager.RestoreSceneManagerSetup(setup);
            }
        }
        static void Photos()
        {
            Idle(); var setup = EditorSceneManager.GetSceneManagerSetup();
            try
            {
                LoadSelectedProfiles(); EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.ScenePath(Id));
                CaptureLocalEvidence(Object.FindFirstObjectByType<RoaUnityLocationScene>());
            }
            finally { EditorSceneManager.RestoreSceneManagerSetup(setup); }
        }
        static void CaptureLocalEvidence(RoaUnityLocationScene local)
        {
            var ambientMode = RenderSettings.ambientMode; var ambient = RenderSettings.ambientLight;
            var probe = RenderSettings.ambientProbe; bool fog = RenderSettings.fog;
            var daylight = new GameObject("Temporary river review daylight").AddComponent<Light>();
            try
            {
                daylight.type = LightType.Directional; daylight.intensity = 1.3f; daylight.transform.rotation = Quaternion.Euler(48,-35,0);
                RenderSettings.fog = false; RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Flat;
                RenderSettings.ambientLight = new Color(.38f,.40f,.42f);
                var litProbe = new UnityEngine.Rendering.SphericalHarmonicsL2(); litProbe.AddAmbientLight(RenderSettings.ambientLight); RenderSettings.ambientProbe = litProbe;
                string file = Path.GetFullPath(Application.dataPath + "/../../data/zones/authored/" + Id + ".json");
                var painter = new GameObject("Native gameplay terrain presentation").AddComponent<RoaLocalTerrain>();
                painter.InitializeAuthoredSurface(Newtonsoft.Json.JsonConvert.DeserializeObject<LocationDefinition>(File.ReadAllText(file)),null,local.GroundRenderer);
                Capture(local.transform.TransformPoint(new Vector3(-45, 0, -55)),175,"after-local",false);
                Capture(local.transform.TransformPoint(new Vector3(-45, 0, -55)),175,"after-local",true);
                Capture(local.transform.TransformPoint(new Vector3(-54,-7,-47)),92,"after-bridge-oblique",false,false,true);
                Capture(local.transform.TransformPoint(new Vector3(76,19,126)),45,"after-north-approach",false,false,true);
            }
            finally
            {
                Object.DestroyImmediate(daylight.gameObject); RenderSettings.fog=fog; RenderSettings.ambientMode=ambientMode;
                RenderSettings.ambientLight=ambient; RenderSettings.ambientProbe=probe;
            }
        }
        [MenuItem("Realm of Ashes/World map/Survey river crossing 133")]
        public static void Survey()
        {
            Idle(); var setup = EditorSceneManager.GetSceneManagerSetup();
            try
            {
                EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.ScenePath(Id));
                var location = Object.FindFirstObjectByType<RoaUnityLocationScene>();
                Need(location?.GroundRenderer != null, "Missing saved sector ground");
                MeshFilter filter = location.GroundRenderer.GetComponent<MeshFilter>(); Mesh mesh = filter.sharedMesh;
                var packet = new JObject { ["zoneId"] = Id, ["groundAsset"] = AssetDatabase.GetAssetPath(mesh),
                    ["vertices"] = new JArray(mesh.vertices.Select(v => { Vector3 p = location.transform.InverseTransformPoint(filter.transform.TransformPoint(v)); return new JArray(p.x, p.y, p.z); })),
                    ["indices"] = new JArray(mesh.triangles), ["objects"] = new JArray(location.GetComponentsInChildren<MeshFilter>(true).Select(f =>
                        new JObject { ["name"] = f.name, ["vertices"] = f.sharedMesh != null ? f.sharedMesh.vertexCount : 0, ["asset"] = AssetDatabase.GetAssetPath(f.sharedMesh) })) };
                File.WriteAllText(Work + "/native-before.json", packet.ToString(Newtonsoft.Json.Formatting.None));
                Capture(location.transform.TransformPoint(new Vector3(-45, 0, -55)), 175, "before-local", false);
                EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.WorldMapScenePath);
                var map = Object.FindFirstObjectByType<RoaUnityGlobalMapScene>();
                var appearance = map.GetComponentsInChildren<RoaWorldMapSectorAppearance>(true).Single(a => a.name == Id + "_LocalAppearance");
                var ground = appearance.GetComponentsInChildren<MeshFilter>(true).First(f => f.name.StartsWith("WorldSectorGround_"));
                Bounds bounds = ground.GetComponent<Renderer>().bounds;
                Capture(bounds.center, Mathf.Max(bounds.size.x, bounds.size.z) * .62f, "before-world", false, true);
                File.WriteAllText(Work + "/survey.json", new JObject { ["status"] = "PASS", ["vertices"] = mesh.vertexCount, ["triangles"] = mesh.triangles.Length / 3 }.ToString());
            }
            finally { EditorSceneManager.RestoreSceneManagerSetup(setup); }
        }
        static void Capture(Vector3 focus, float size, string name, bool mobile, bool map = false, bool oblique = false)
        {
            var owner = new GameObject("River crossing review camera"); var camera = owner.AddComponent<Camera>(); camera.enabled = false;
            try
            {
                camera.orthographic = true; camera.orthographicSize = size; camera.nearClipPlane = .001f; camera.farClipPlane = 3000;
                camera.transform.position = focus + (oblique ? new Vector3(size * .6f,size * 1.8f,-size * 1.4f) : new Vector3(0, size * 3, -size * .15f)); camera.transform.LookAt(focus);
                if (map) camera.cullingMask = 1 << RoaWorldMap3D.MapLayer;
                KromkaSceneShot.Capture(camera, Work + "/" + name + (mobile ? "-mobile" : "-desktop") + ".png", mobile ? 844 : 1280, mobile ? 390 : 720);
            }
            finally { Object.DestroyImmediate(owner); }
        }
        static void Need(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
    }
}
#endif
