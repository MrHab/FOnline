#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Networking;

namespace RealmOfAshes.EditorTools
{
    /// <summary>
    /// Запекает карты зон и самостоятельных локаций: каждая зона /api/world-map
    /// строится в Play Mode тем же загрузчиком, что и в игре (сцена сектора или сборка
    /// конструктора, земля, покров), при том же дневном свете, и снимается сверху тем же
    /// RoaMinimapSnapshot, что и локальная карта. Кадры — public/assets/zone-maps/&lt;id&gt;.jpg,
    /// их хэши — в manifest.json рядом (клиент добавляет хэш к адресу, чтобы свежий
    /// снимок не застревал в кеше браузера).
    ///
    /// Определения зон берёт у сервера: ROA_ZONE_MAP_BASE_URL, по умолчанию :3000.
    /// Пакетный запуск: -executeMethod RealmOfAshes.EditorTools.RoaZoneMapBaker.RunBatch (без -quit).
    /// ROA_ZONE_MAP_ONLY (или файл Library/zone-map-bake-only.txt) — через запятую id зон, если нужны не все.
    /// </summary>
    [InitializeOnLoad]
    public static class RoaZoneMapBaker
    {
        public const int Pixels = 1024;
        public const int JpegQuality = 80;
        private const string Key = "Roa.ZoneMapBaker";
        private const string RequestName = "ZoneMapBaker.request";
        private static bool _started;
        private static double _nextRequestCheck;
        private static Dictionary<string, string> _manifestHashes;

        private static string OutputDir => Path.GetFullPath(Environment.GetEnvironmentVariable("ROA_ZONE_MAP_OUTPUT")
            ?? Path.Combine(Application.dataPath, "..", "..", "public", "assets", "zone-maps"));
        private static string ResultFile => Path.GetFullPath(Path.Combine(Application.dataPath, "..", "Library", "zone-map-bake.txt"));

        static RoaZoneMapBaker()
        {
            if (AssetDatabase.IsAssetImportWorkerProcess()) return;
            EditorApplication.update += PollRequest;
            EditorApplication.playModeStateChanged += state =>
            {
                if (!SessionState.GetBool(Key, false)) return;
                if (state == PlayModeStateChange.EnteredPlayMode && !_started)
                {
                    _started = true;
                    var host = new GameObject("ZoneMapBaker");
                    UnityEngine.Object.DontDestroyOnLoad(host);
                    RoaLocationLoader loader = host.AddComponent<RoaLocationLoader>();
                    loader.StartCoroutine(Bake(host, loader));
                }
                if (state == PlayModeStateChange.EnteredEditMode)
                {
                    SessionState.SetBool(Key, false);
                    SessionState.EraseString(Key + ".fixtureBaseUrl");
                    SessionState.EraseString(Key + ".fixtureIds");
                    _started = false;
                    EditorSceneManager.playModeStartScene = AssetDatabase.LoadAssetAtPath<SceneAsset>(SessionState.GetString(Key + ".startScene", string.Empty));
                    // Вернуть сцены, открытые до запекания.
                    string[] scenes = SessionState.GetString(Key + ".scenes", string.Empty).Split(new[] { '|' }, StringSplitOptions.RemoveEmptyEntries);
                    for (int i = 0; i < scenes.Length; i++)
                        if (File.Exists(scenes[i])) EditorSceneManager.OpenScene(scenes[i], i == 0 ? OpenSceneMode.Single : OpenSceneMode.Additive);
                    if (Application.isBatchMode)
                    {
                        string result = File.Exists(ResultFile) ? File.ReadAllText(ResultFile) : "FAIL: no result";
                        EditorApplication.Exit(result.StartsWith("PASS", StringComparison.Ordinal) ? 0 : 1);
                    }
                }
            };
        }

        private static void PollRequest()
        {
            if (EditorApplication.timeSinceStartup < _nextRequestCheck) return;
            _nextRequestCheck = EditorApplication.timeSinceStartup + 0.5d;
            if (EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling
                || EditorApplication.isUpdating || SessionState.GetBool(Key, false)) return;
            string request = Path.Combine(Directory.GetParent(Application.dataPath).FullName,
                "Library", RequestName);
            if (!File.Exists(request)) return;
            File.Delete(request);
            try { Run(); }
            catch (Exception error)
            {
                File.WriteAllText(ResultFile, "FAIL: " + error);
                Debug.LogException(error);
            }
        }

        public static void RefreshLocationsFromFixture(string fixturePath, string[] locationIds)
        {
            var fixture = JObject.Parse(File.ReadAllText(fixturePath));
            if (locationIds == null || locationIds.Length == 0 || locationIds.Distinct(StringComparer.Ordinal).Count() != locationIds.Length)
                throw new InvalidOperationException("An explicit unique location selection is required.");
            SessionState.SetString(Key + ".fixtureBaseUrl", fixture.Value<string>("baseUrl"));
            SessionState.SetString(Key + ".fixtureIds", string.Join(",", locationIds));
            try { Run(); }
            catch { SessionState.EraseString(Key + ".fixtureBaseUrl"); SessionState.EraseString(Key + ".fixtureIds"); throw; }
        }

        [MenuItem("Realm of Ashes/Stvor/Refresh local map from isolated fixture")]
        public static void RefreshStvorFromFixture()
        {
            var fixture = JObject.Parse(File.ReadAllText(Path.Combine(Application.dataPath, "../Library/StvorPopulationProbe/server.json")));
            SessionState.SetString(Key + ".fixtureBaseUrl", fixture.Value<string>("baseUrl"));
            try { Run(); }
            catch { SessionState.EraseString(Key + ".fixtureBaseUrl"); throw; }
        }
        [MenuItem("Realm of Ashes/Stvor/Refresh city and bank maps from isolated fixture")]
        public static void RefreshStvorBankFromFixture()
        {
            SessionState.SetString(Key + ".fixtureIds", "sluiceCity,stvorBank");
            try { RefreshStvorFromFixture(); }
            catch { SessionState.EraseString(Key + ".fixtureIds"); throw; }
        }
        [MenuItem("Realm of Ashes/Stvor/Refresh bank map from isolated fixture")]
        public static void RefreshBankFromFixture()
        {
            SessionState.SetString(Key + ".fixtureIds", "stvorBank");
            try { RefreshStvorFromFixture(); }
            catch { SessionState.EraseString(Key + ".fixtureIds"); throw; }
        }
        [MenuItem("Realm of Ashes/Zones/Bake zone maps")]
        public static void Run()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode) throw new InvalidOperationException("Exit Play Mode first.");
            for (int i = 0; i < UnityEngine.SceneManagement.SceneManager.sceneCount; i++)
                if (UnityEngine.SceneManagement.SceneManager.GetSceneAt(i).isDirty) throw new InvalidOperationException("Save open scenes first.");
            File.WriteAllText(ResultFile, "RUNNING");
            SessionState.SetString(Key + ".startScene", AssetDatabase.GetAssetPath(EditorSceneManager.playModeStartScene));
            var open = new List<string>();
            for (int i = 0; i < UnityEngine.SceneManagement.SceneManager.sceneCount; i++)
            {
                string path = UnityEngine.SceneManagement.SceneManager.GetSceneAt(i).path;
                if (!string.IsNullOrEmpty(path)) open.Add(path);
            }
            SessionState.SetString(Key + ".scenes", string.Join("|", open));
            // Пустая сцена: запекателю не нужен ни бутстрап игры, ни чужие камеры и свет.
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            EditorSceneManager.playModeStartScene = null;
            SessionState.SetBool(Key, true);
            EditorApplication.isPlaying = true;
        }

        public static void RunBatch()
        {
            try { Run(); }
            catch (Exception error)
            {
                File.WriteAllText(ResultFile, "FAIL: " + error);
                Debug.LogException(error);
                EditorApplication.Exit(1);
            }
        }

        private static IEnumerator Bake(GameObject host, RoaLocationLoader loader)
        {
            string baseUrl = Environment.GetEnvironmentVariable("ROA_ZONE_MAP_BASE_URL");
            string fixtureUrl = SessionState.GetString(Key + ".fixtureBaseUrl", "");
            if (!string.IsNullOrEmpty(fixtureUrl)) baseUrl = fixtureUrl;
            if (string.IsNullOrEmpty(baseUrl)) baseUrl = "http://127.0.0.1:3000";
            loader.BaseUrl = baseUrl;
            RoaWorldLighting lighting = host.AddComponent<RoaWorldLighting>();
            lighting.Configure(baseUrl);
            RoaMinimapSnapshot snapshot = host.AddComponent<RoaMinimapSnapshot>();
            var failures = new List<string>();
            int baked = 0;
            _manifestHashes = new Dictionary<string, string>(StringComparer.Ordinal);
            var layerAudit = new JArray();
            float started = Time.realtimeSinceStartup;

            var ids = new List<string>();
            string error = null;
            using (UnityWebRequest request = UnityWebRequest.Get(baseUrl.TrimEnd('/') + "/api/world-map"))
            {
                yield return request.SendWebRequest();
                if (request.result != UnityWebRequest.Result.Success) error = "world map: " + request.error;
                else
                {
                    foreach (JToken zone in JObject.Parse(request.downloadHandler.text)["map"]?["zones"] as JArray ?? new JArray())
                        if (!string.IsNullOrEmpty(zone?["id"]?.ToString())) ids.Add(zone["id"].ToString());
                }
            }
            if (error == null)
            {
                using (UnityWebRequest request = UnityWebRequest.Get(baseUrl.TrimEnd('/') + "/api/locations"))
                {
                    yield return request.SendWebRequest();
                    if (request.result != UnityWebRequest.Result.Success) error = "locations: " + request.error;
                    else
                    {
                        JObject locations = JObject.Parse(request.downloadHandler.text)["locations"] as JObject;
                        if (locations == null) error = "locations: missing definitions";
                        else foreach (JProperty row in locations.Properties())
                            if (!ids.Contains(row.Name)) ids.Add(row.Name);
                    }
                }
            }
            string only = Environment.GetEnvironmentVariable("ROA_ZONE_MAP_ONLY");
            // Из открытого редактора переменную окружения не задать: тот же список можно положить в файл.
            string onlyFile = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "Library", "zone-map-bake-only.txt"));
            if (string.IsNullOrEmpty(only) && File.Exists(onlyFile)) only = File.ReadAllText(onlyFile).Trim();
            if (!string.IsNullOrEmpty(fixtureUrl)) only = SessionState.GetString(Key + ".fixtureIds", "sluiceCity");
            var worldIds = new List<string>(ids);
            if (!string.IsNullOrEmpty(only)) ids = new List<string>(only.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries));
            if (error == null && (worldIds.Count == 0 || ids.Count == 0)) error = "empty zone map selection";
            if (error == null && new HashSet<string>(ids, StringComparer.Ordinal).Count != ids.Count) error = "duplicate zone map selection";
            if (error == null)
                foreach (string id in ids)
                    if (!worldIds.Contains(id)) { error = "unknown zone map selection: " + id; break; }
            if (error == null)
            {
                yield return loader.StartCoroutine(loader.FetchLocationCatalog((ok, message) => { error = ok ? null : message; }));
            }
            if (error != null)
            {
                Finish("FAIL: " + error);
                yield break;
            }

            Directory.CreateDirectory(OutputDir);
            var target = new Texture2D(Pixels, Pixels, TextureFormat.RGB24, false);
            foreach (string id in ids)
            {
                if (loader.GetDefinition(id) == null)
                {
                    bool fetched = false;
                    yield return loader.StartCoroutine(loader.FetchDefinition(id, (ok, message) => fetched = ok));
                    if (!fetched) { failures.Add(id + ": no definition"); continue; }
                }
                bool loaded = false;
                string loadError = null;
                yield return loader.StartCoroutine(loader.LoadLocation(id, (ok, message) => { loaded = ok; if (!ok) loadError = message; }));
                if (!loaded) { failures.Add(id + ": " + loadError); continue; }
                LocationDefinition location = loader.Current;
                if (Environment.GetEnvironmentVariable("ROA_ROAD_CLEANUP_MOVEMENT") == "1")
                {
                    bool pairedDefinitionsReady = true;
                    foreach (string pairedId in location.Transitions.Where(t => t.Type == "zoneGate" && !string.IsNullOrEmpty(t.To)).Select(t => t.To).Distinct())
                    {
                        if (loader.GetDefinition(pairedId) != null) continue;
                        bool pairedFetched = false;
                        string pairedError = null;
                        yield return loader.StartCoroutine(loader.FetchDefinition(pairedId, (ok, message) => { pairedFetched = ok; pairedError = message; }));
                        if (!pairedFetched) { failures.Add(id + ": paired definition " + pairedId + ": " + pairedError); pairedDefinitionsReady = false; }
                    }
                    if (!pairedDefinitionsReady) continue;
                }
                var oldStreets = loader.CurrentGroundRenderer != null
                    ? loader.CurrentGroundRenderer.transform.root.GetComponentsInChildren<Kromka.Authoring.KromkaPlacedObjectAuthoring>(true)
                    : Array.Empty<Kromka.Authoring.KromkaPlacedObjectAuthoring>();
                int streetIds = 0, oldGraphics = 0;
                foreach (var marker in oldStreets)
                {
                    if (marker.ServerArchetypeId != "roadTile" || !System.Linq.Enumerable.Contains(marker.GameplayTags, "city-street")) continue;
                    streetIds++;
                    oldGraphics += marker.GetComponentsInChildren<Renderer>(true).Length + marker.GetComponentsInChildren<MeshFilter>(true).Length;
                }
                if (oldGraphics != 0) { failures.Add(id + ": obsolete road graphics remain " + oldGraphics); continue; }
                layerAudit.Add(new JObject { ["location"] = id, ["authoredStreetIds"] = streetIds, ["oldGraphics"] = oldGraphics });
                lighting.SetLocalWorldActive(true);
                lighting.SetLocation(location, loader.CurrentGroundRenderer);
                // Как миникарта: снимок — когда мир постоял (текстуры, покров, свет дня).
                float until = Time.realtimeSinceStartup + RoaMinimap.SnapshotDelaySeconds;
                while (Time.realtimeSinceStartup < until) yield return null;
                if (Environment.GetEnvironmentVariable("ROA_VERIFY_STVOR_SHORE_SAND") == "1")
                {
                    try { RoaStvorShoreSandBaker.CaptureRuntime(loader, id); }
                    catch (Exception shoreError) { Debug.LogException(shoreError); failures.Add(id + ": shore runtime verification: " + shoreError.Message); continue; }
                }
                if (Environment.GetEnvironmentVariable("ROA_VERIFY_RAIL_TUNNEL_ACCESS") == "1")
                {
                    try { RoaRailTunnelAccessBaker.AuditRuntime(loader, id); }
                    catch (Exception tunnelError) { Debug.LogException(tunnelError); failures.Add(id + ": tunnel runtime verification: " + tunnelError.Message); continue; }
                }
                if(Environment.GetEnvironmentVariable("ROA_VERIFY_RESERVOIR_BOUNDARY")=="1")
                {
                    try{RoaReservoirBoundaryProbe.CaptureRuntime(loader,id);}
                    catch(Exception boundaryError){Debug.LogException(boundaryError);failures.Add(id+": reservoir boundary runtime verification: "+boundaryError.Message);continue;}
                }
                if(Environment.GetEnvironmentVariable("ROA_VERIFY_RESERVOIR_JUNCTION")=="1")
                {
                    try{RoaReservoirJunctionBaker.CaptureRuntime(loader,id);}
                    catch(Exception junctionError){Debug.LogException(junctionError);failures.Add(id+": reservoir junction runtime verification: "+junctionError.Message);continue;}
                }
                if(Environment.GetEnvironmentVariable("ROA_VERIFY_DAM_FINISH")=="1")
                {
                    try{RoaDamFinishRuntimeProbe.Capture(loader,id);}
                    catch(Exception damError){Debug.LogException(damError);failures.Add(id+": dam finish runtime verification: "+damError.Message);continue;}
                }
                Color ground = RoaMinimap.GroundColor(location.Ground?.Preset);
                if(Environment.GetEnvironmentVariable("ROA_VERIFY_STRAIGHT_EASTERN_RAIL")=="1")
                {
                    try{RoaStraightEasternRailDelivery.CaptureRuntime(loader,id);}
                    catch(Exception railError){Debug.LogException(railError);failures.Add(id+": eastern rail runtime verification: "+railError.Message);continue;}
                }
                if(Environment.GetEnvironmentVariable("ROA_ROAD_CLEANUP_SURVEY")=="1")
                {
                    try{RoaRoadCleanupSurvey.CaptureRuntime(loader,id,OutputDir);}
                    catch(Exception surveyError){Debug.LogException(surveyError);failures.Add(id+": road survey: "+surveyError.Message);continue;}
                }
                byte[] jpeg = CaptureJpeg(snapshot, location, ground, target);
                if (jpeg == null) { failures.Add(id + ": nothing to capture"); continue; }
                File.WriteAllBytes(Path.Combine(OutputDir, id + ".jpg"), jpeg);
                _manifestHashes[id] = Hash(jpeg);
                baked++;
                // Манифест пишется после каждой зоны: прерванный прогон не теряет снятого.
                WriteManifest(worldIds);
                File.WriteAllText(Path.ChangeExtension(ResultFile, ".layers.json"), layerAudit.ToString());
                Debug.Log("[ZONE MAPS] " + baked + "/" + ids.Count + " " + id);
                if (baked % 8 == 0)
                {
                    yield return Resources.UnloadUnusedAssets();
                    GC.Collect();
                }
            }
            UnityEngine.Object.Destroy(target);

            string summary = $"{baked} of {ids.Count} zones in {Time.realtimeSinceStartup - started:0} s";
            Finish(failures.Count == 0 ? "PASS: " + summary : "FAIL: " + summary + "\n" + string.Join("\n", failures));
        }

        /// <summary>Манифест — хэши всех снимков зон мира, что лежат в папке, по порядку id.</summary>
        internal static byte[] CaptureJpeg(RoaMinimapSnapshot snapshot, LocationDefinition location, Color ground, Texture2D target)
        {
            ground.a = 1f;
            if (!snapshot.Capture(location, ground, Pixels)) return null;
            var previous = RenderTexture.active;
            try
            {
                RenderTexture.active = snapshot.Texture;
                target.ReadPixels(new Rect(0, 0, Pixels, Pixels), 0, 0);
                target.Apply();
                return target.EncodeToJPG(JpegQuality);
            }
            finally { RenderTexture.active = previous; }
        }

        private static void WriteManifest(List<string> worldIds)
        {
            var names = new List<string>(worldIds);
            names.Sort(StringComparer.Ordinal);
            var zones = new JObject();
            foreach (string name in names)
            {
                string file = Path.Combine(OutputDir, name + ".jpg");
                if (File.Exists(file))
                {
                    if (!_manifestHashes.TryGetValue(name, out string hash)) _manifestHashes[name] = hash = Hash(File.ReadAllBytes(file));
                    zones[name] = hash;
                }
            }
            var manifest = new JObject { ["schema"] = "kromka.zoneMaps.v1", ["pixels"] = Pixels, ["zones"] = zones };
            File.WriteAllText(Path.Combine(OutputDir, "manifest.json"), manifest.ToString(Newtonsoft.Json.Formatting.Indented).Replace("\r\n", "\n") + "\n");
        }

        private static void Finish(string result)
        {
            File.WriteAllText(ResultFile, result);
            Debug.Log("[ZONE MAPS] " + result);
            EditorApplication.isPlaying = false;
        }

        private static string Hash(byte[] bytes)
        {
            using (SHA1 sha = SHA1.Create())
            {
                var text = new StringBuilder();
                byte[] digest = sha.ComputeHash(bytes);
                for (int i = 0; i < 5; i++) text.Append(digest[i].ToString("x2"));
                return text.ToString();
            }
        }
    }
}
#endif
