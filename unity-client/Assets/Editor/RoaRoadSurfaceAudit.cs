#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Kromka;
using Kromka.Authoring;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Retires municipal road overlays after the sector terrain takes over their presentation.</summary>
    public static class RoaRoadSurfaceAudit
    {
        const string Work = "D:/FOnline-work-runtime/road-layer-map-refresh";
        static readonly string[] Cities = { "settlement", "caravanCamp", "scrapTown", "relayStation", "sluiceCity", "secondHaven" };
        static RoaRuntimeSectorCatalog _savedCatalog;
        static RoaSectorSurface.Profile Profile(string id) => Application.isPlaying ? RoaSectorSurface.Find(id)
            : (_savedCatalog ?? (_savedCatalog = new RoaRuntimeSectorCatalog())).Find(id);
        static void Restore(SceneSetup[] setup)
        {
            if(setup.Any(s=>s.isLoaded)&&setup.Count(s=>s.isActive)==1)EditorSceneManager.RestoreSceneManagerSetup(setup);
            else EditorSceneManager.NewScene(NewSceneSetup.EmptyScene,NewSceneMode.Single);
        }
        static string Hash(string file)
        {
            using (var sha = SHA256.Create()) using (var stream = File.OpenRead(file))
                return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
        }
        static void Idle()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode) throw new InvalidOperationException("Stop Play before changing saved roads");
            for (int i = 0; i < SceneManager.sceneCount; i++)
                if (SceneManager.GetSceneAt(i).isDirty) throw new InvalidOperationException("Save open scenes before road inspection");
            Directory.CreateDirectory(Work);
        }
        public static JObject CheckRuntime(Renderer ground)
        {
            var location = ground.GetComponentInParent<RoaUnityLocationScene>();
            if (location == null) throw new InvalidOperationException("Missing authored city root");
            var markers = location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true).Where(m => m.ServerArchetypeId == "roadTile").ToArray();
            var streets = markers.Where(m => m.GameplayTags.Contains("city-street")).ToArray();
            int visible = streets.Sum(m => m.GetComponentsInChildren<Renderer>(true).Count(r => r.enabled));
            int graphics = streets.Sum(m => m.GetComponentsInChildren<Renderer>(true).Length + m.GetComponentsInChildren<MeshFilter>(true).Length);
            if (streets.Length != 88 || markers.Length != 121 || visible != 0 || graphics != 0)
                throw new InvalidOperationException("Road overlay identity or visibility differs: " + streets.Length + "/" + visible);
            var material = ground.sharedMaterial;
            if (!ground.enabled || material == null || !material.HasProperty("_SurfaceMask") || material.GetTexture("_SurfaceMask") == null)
                throw new InvalidOperationException("Terrain road presentation is missing");
            var profile = Profile(location.LocationId);
            int routes = profile?.roads?.Count(r => !r.blocked && r.type != "pipeline" && r.type != "railway") ?? 0;
            if (routes == 0) throw new InvalidOperationException("No replacement terrain road routes");
            return new JObject { ["retainedStreetDescriptors"] = streets.Length, ["visibleLegacyOverlays"] = visible,
                ["remainingGraphicsComponents"] = graphics, ["preservedOtherFloorMarkers"] = markers.Length - streets.Length, ["terrainRoutes"] = routes };
        }
        [MenuItem("Realm of Ashes/Checks/Remove all saved road overlays")]
        public static void RemoveAll() => Retire();
        [MenuItem("Realm of Ashes/Checks/Retire saved city road overlays")]
        public static void Retire()
        {
            Idle(); var setup = EditorSceneManager.GetSceneManagerSetup(); var results = new JArray();
            Directory.CreateDirectory(Work + "/scene-backup");
            try
            {
                string[] sceneFiles = Directory.GetFiles("Assets/Scenes/Kromka/Locations", "*.unity", SearchOption.AllDirectories);
                var candidates = new JArray();
                foreach (string file in sceneFiles.OrderBy(f => f, StringComparer.Ordinal))
                    if (File.ReadLines(file).Any(line => line.Trim() == "- city-street"))
                        candidates.Add(new JObject { ["file"] = file });
                var inventory = new JObject { ["scannedScenes"] = sceneFiles.Length, ["candidates"] = candidates };
                foreach (var candidate in (JArray)inventory["candidates"])
                {
                    string id = Path.GetFileNameWithoutExtension(candidate.Value<string>("file"));
                    string path = KromkaLocationSceneCatalog.ScenePath(id);
                    string backup = Work + "/scene-backup/" + id + ".unity";
                    if (!File.Exists(backup)) File.Copy(path, backup);
                    var scene = EditorSceneManager.OpenScene(path);
                    var location = Object.FindFirstObjectByType<RoaUnityLocationScene>();
                    var material = location.GroundRenderer.sharedMaterial;
                    var profile = Profile(id);
                    if (profile == null || !profile.roads.Any(r => !r.blocked && r.type != "pipeline" && r.type != "railway")
                        || !material.HasProperty("_SurfaceMask") || material.GetTexture("_SurfaceMask") == null)
                        throw new InvalidOperationException("No saved terrain road replacement " + id);
                    string asset = "Assets/Art/Kromka/SectorSurfaces/" + id + ".asset", before = Hash(asset);
                    var otherFloors = location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true)
                        .Where(m => m.ServerArchetypeId == "roadTile" && !m.GameplayTags.Contains("city-street"))
                        .SelectMany(m => m.GetComponentsInChildren<Renderer>(true)).Select(r => (renderer: r, enabled: r.enabled)).ToArray();
                    int retired = RoaUrbanGroundPresentation.RetireLegacyStreetOverlays(location.transform);
                    if (otherFloors.Any(r => r.renderer.enabled != r.enabled)) throw new InvalidOperationException("Other floor changed " + id);
                    EditorSceneManager.MarkSceneDirty(scene);
                    if (!EditorSceneManager.SaveScene(scene)) throw new InvalidOperationException("Could not save " + id);
                    EditorSceneManager.OpenScene(path); location = Object.FindFirstObjectByType<RoaUnityLocationScene>();
                    var result = CheckRuntime(location.GroundRenderer); result["location"] = id; result["disabledRenderers"] = retired;
                    if (Hash(asset) != before) throw new InvalidOperationException("Terrain/mesh asset changed " + id);
                    result["terrainAndMeshAssetUnchanged"] = true; results.Add(result);
                }
                File.WriteAllText(Work + "/retired.json", new JObject { ["status"] = "PASS", ["scannedSavedScenes"] = inventory["scannedScenes"], ["locations"] = results }.ToString());
                Debug.Log("[ROAD OVERLAYS] Removed saved graphics from every candidate location; authored markers and other floors retained");
            }
            finally { Restore(setup); }
            Verify();
        }
        [MenuItem("Realm of Ashes/Checks/Verify saved city road overlays")]
        public static void Verify()
        {
            Idle(); var setup = EditorSceneManager.GetSceneManagerSetup();
            string previousIds = Environment.GetEnvironmentVariable("ROA_URBAN_PROBE_LOCATIONS"), previousOut = Environment.GetEnvironmentVariable("ROA_URBAN_PRESENTATION_OUT");
            try
            {
                Environment.SetEnvironmentVariable("ROA_URBAN_PROBE_LOCATIONS", string.Join(",", Cities));
                Environment.SetEnvironmentVariable("ROA_URBAN_PRESENTATION_OUT", Work + "/verified-overlays.json");
                RoaUrbanGroundPresentationProbe.RunForAcceptance();
            }
            finally
            {
                Environment.SetEnvironmentVariable("ROA_URBAN_PROBE_LOCATIONS", previousIds);
                Environment.SetEnvironmentVariable("ROA_URBAN_PRESENTATION_OUT", previousOut);
                Restore(setup);
            }
        }
    }
}
#endif
