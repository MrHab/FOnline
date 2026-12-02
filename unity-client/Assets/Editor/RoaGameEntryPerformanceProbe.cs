#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Reflection;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace RealmOfAshes.EditorTools
{
    [InitializeOnLoad]
    public static class RoaGameEntryPerformanceProbe
    {
        const string Key = "Roa.GameEntryPerformance";
        static readonly string[] Env = { "ROA_UNITY_AUTOMATION", "ROA_UNITY_BASE_URL", "ROA_UNITY_LOGIN", "ROA_UNITY_PASSWORD" };
        static string Fixture => Path.GetFullPath(Path.Combine(Application.dataPath, "../Library/GameEntryProbe/server.json"));
        static string Work => "D:/FOnline-work-runtime/game-entry/" + SessionState.GetString(Key + ".mode", "baseline");
        static JObject report;
        static double started, previous;
        static string stage, step;
        static float readyAt = -1;
        static bool captured;
        static bool fetchStarted, fetchedA, fetchedB, fetchedFresh, fetchOk;
        static int fetchCount;
        static RoaGameEntryPerformanceProbe()
        {
            if (AssetDatabase.IsAssetImportWorkerProcess()) return;
            EditorApplication.playModeStateChanged += state =>
            {
                if (!SessionState.GetBool(Key, false)) return;
                if (state == PlayModeStateChange.EnteredPlayMode)
                {
                    started = previous = EditorApplication.timeSinceStartup; stage = step = null; readyAt = -1; captured = false;
                    fetchStarted = fetchedA = fetchedB = fetchedFresh = false; fetchOk = true;
                    report = new JObject { ["scope"] = "Actual Wasteland client, cold Play domain, HTTP authentication, real Socket.IO join, native scene, player visuals and loading UI", ["stages"] = new JArray(), ["loadingSteps"] = new JArray() };
                    EditorApplication.update += Tick;
                }
                if (state != PlayModeStateChange.EnteredEditMode) return;
                EditorApplication.update -= Tick; SessionState.SetBool(Key, false);
                EditorSceneManager.playModeStartScene = AssetDatabase.LoadAssetAtPath<SceneAsset>(SessionState.GetString(Key + ".start", ""));
                for (int i = 0; i < Env.Length; i++) Environment.SetEnvironmentVariable(Env[i], SessionState.GetString(Key + ".env" + i, ""));
                if (Application.isBatchMode) EditorApplication.Exit(SessionState.GetInt(Key + ".exit", 1));
            };
        }
        [MenuItem("Realm of Ashes/Checks/Game entry baseline (Play Mode)")]
        public static void Baseline() => Run("baseline");
        [MenuItem("Realm of Ashes/Checks/Game entry optimized (Play Mode)")]
        public static void Optimized() => Run("optimized");
        [MenuItem("Realm of Ashes/Checks/Game entry sector loading (Play Mode)")]
        public static void SectorLoading() => Run("sector-loading");
        [MenuItem("Realm of Ashes/Checks/City road surfaces (Play Mode)")]
        public static void RoadSurfaces() => Run("road-surfaces");
        [MenuItem("Realm of Ashes/Checks/Stvor settlement dressing (Play Mode)")]
        public static void StvorDressing() => Run("stvor-dressing");
        static void Run(string mode)
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode) throw new InvalidOperationException("Editor is already playing");
            for (int i = 0; i < SceneManager.sceneCount; i++)
                if (SceneManager.GetSceneAt(i).isDirty) throw new InvalidOperationException("Save open scenes before this probe");
            CheckProfileSplit();
            var fixture = JObject.Parse(File.ReadAllText(Fixture));
            SessionState.SetString(Key + ".location", fixture.Value<string>("location") ?? "sluiceCity");
            SessionState.SetString(Key + ".mode", mode); Directory.CreateDirectory(Work);
            SessionState.SetString(Key + ".start", AssetDatabase.GetAssetPath(EditorSceneManager.playModeStartScene));
            for (int i = 0; i < Env.Length; i++) SessionState.SetString(Key + ".env" + i, Environment.GetEnvironmentVariable(Env[i]) ?? "");
            Environment.SetEnvironmentVariable(Env[0], "1"); Environment.SetEnvironmentVariable(Env[1], fixture.Value<string>("baseUrl"));
            Environment.SetEnvironmentVariable(Env[2], fixture.Value<string>("login")); Environment.SetEnvironmentVariable(Env[3], fixture.Value<string>("password"));
            SessionState.SetBool(Key, true); SessionState.SetInt(Key + ".exit", 1);
            SessionState.SetString(Key + ".wall", DateTime.UtcNow.ToString("O"));
            EditorSceneManager.playModeStartScene = AssetDatabase.LoadAssetAtPath<SceneAsset>("Assets/Scenes/Wasteland.unity");
            EditorApplication.isPlaying = true;
        }
        static void CheckProfileSplit()
        {
            var profile = new JObject { ["zoneId"] = "zone", ["locationId"] = "sector", ["mapMinX"] = 1, ["mapMinY"] = 2,
                ["mapSpan"] = 3, ["width"] = 4, ["depth"] = 5, ["gain"] = .75, ["datum"] = -1,
                ["nested"] = new JObject { ["text"] = "brace } ] and quote \" and slash \\", ["values"] = new JArray(1, 2, 3) } };
            string raw = profile.ToString(Newtonsoft.Json.Formatting.None);
            string source = new JObject { ["other"] = new JObject { ["profiles"] = "ignored" }, ["profiles"] = new JArray(profile, profile.DeepClone()) }.ToString(Newtonsoft.Json.Formatting.None);
            int count = 0;
            foreach (string document in RoaSectorProfileSplit.Documents(source))
            {
                Need(document == raw, "Split changed literal JSON numbers/strings");
                Need(RoaSectorProfileSplit.Header(document).Value<string>("locationId") == "sector", "Split lost identity"); count++;
            }
            Need(count == 2, "Split lost a profile");
            bool rejected = false;
            try { foreach (var doc in RoaSectorProfileSplit.Documents("{\"profiles\":[{\"x\":1")) { } } catch (InvalidOperationException) { rejected = true; }
            Need(rejected, "Split accepted a truncated document");
        }
        static void Need(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
        static void Tick()
        {
            try
            {
                double now = EditorApplication.timeSinceStartup, ms = (now - started) * 1000;
                report["largestObservedTickMs"] = Math.Max(report.Value<double?>("largestObservedTickMs") ?? 0, (now - previous) * 1000); previous = now;
                Need(ms < 180000, "Entry timed out");
                var client = RoaGameBootstrap.Active; if (client == null) return;
                string current = typeof(RoaGameBootstrap).GetField("_stage", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(client).ToString();
                Need(current != "Failed", client.StatusText);
                if (stage != current)
                {
                    stage = current; ((JArray)report["stages"]).Add(new JObject { ["stage"] = stage, ["ms"] = ms });
                    File.WriteAllText(Work + "/progress.json", report.ToString());
                }
                string currentStep = client.LoadingStep;
                if (client.LoadingVisible && step != currentStep)
                {
                    step = currentStep;
                    ((JArray)report["loadingSteps"]).Add(new JObject { ["step"] = step, ["ms"] = ms });
                }
                if (client.Socket?.Session != null && report["joinedMs"] == null) report["joinedMs"] = ms;
                if (client.PlayerView != null && client.PlayerView.Ready && report["modelReadyMs"] == null) report["modelReadyMs"] = ms;
                if (client.InGame && report["inGameMs"] == null) report["inGameMs"] = ms;
                if (client.LoadingVisible || !client.InGame || client.PlayerView == null || !client.PlayerView.Ready) return;
                if (readyAt < 0)
                {
                    readyAt = Time.realtimeSinceStartup; report["visibleReadyMs"] = ms;
                    report["wallIncludingEditorReloadMs"] = (DateTime.UtcNow - DateTime.Parse(SessionState.GetString(Key + ".wall", ""), null, System.Globalization.DateTimeStyles.RoundtripKind)).TotalMilliseconds;
                    var loader = client.Loader;
                    Need(loader.Current?.Id == SessionState.GetString(Key + ".location", "sluiceCity") && loader.CurrentGroundRenderer != null, "Wrong entered room");
                    Need(client.Socket.Phase == RealmOfAshes.Net.RoaSocketClient.ConnectionPhase.Joined, "No joined socket");
                    report["sceneLoadMs"] = loader.LastLoadMilliseconds; report["groundMs"] = loader.LastGroundMilliseconds;
                    report["objectsMs"] = loader.LastObjectsMilliseconds; report["surfaceMs"] = loader.LastSurfaceMilliseconds;
                    report["preparedScene"] = loader.LastLoadUsedPreparedScene;
                    if (SessionState.GetString(Key + ".mode", "") == "stvor-dressing")
                    {
                        report["settlementDressing"] = RoaStvorDressingProbe.Check(client);
                        fetchStarted = fetchedA = fetchedB = fetchedFresh = true;
                    }
                    else if (SessionState.GetString(Key + ".mode", "").StartsWith("road-surface", StringComparison.Ordinal))
                    {
                        report["roadSurfaces"] = RoaRoadSurfaceAudit.CheckRuntime(loader.CurrentGroundRenderer);
                        fetchStarted = fetchedA = fetchedB = fetchedFresh = true;
                    }
                    else
                    {
                        var catalog = typeof(RoaSectorSurface).GetField("_playCatalog", BindingFlags.Static | BindingFlags.NonPublic).GetValue(null) as RoaRuntimeSectorCatalog;
                        Need(catalog != null && catalog.LoadedCount < 10, "Entry decoded the complete authoring world instead of selected profiles");
                        report["decodedSectorProfiles"] = catalog.LoadedCount;
                        int decoded = catalog.LoadedCount, headers = 0;
                        foreach (var header in RoaSectorSurface.ProfileHeaders) headers++;
                        Need(headers >= 197 && catalog.LoadedCount == decoded, "Bounds enumeration decoded terrain geometry");
                        report["headerSelectionWithoutGeometryDecode"] = headers;
                        CheckBoundarySelection(loader.Current.Id, catalog);
                    }
                }
                if (!fetchStarted)
                {
                    fetchStarted = true; fetchCount = client.Loader.DefinitionRequestsStarted;
                    client.Loader.StartCoroutine(client.Loader.FetchDefinition("sluiceCity", (ok, error) => { fetchedA = true; fetchOk &= ok; }));
                    client.Loader.StartCoroutine(client.Loader.FetchDefinition("sluiceCity", (ok, error) => { fetchedB = true; fetchOk &= ok; }));
                    client.Loader.StartCoroutine(client.Loader.FetchDefinition("sluiceCity", (ok, error) => { fetchedFresh = true; fetchOk &= ok; }, forceRefresh: true));
                }
                if (!fetchedA || !fetchedB || !fetchedFresh || Time.realtimeSinceStartup - readyAt < .3f || captured) return;
                if (SessionState.GetString(Key + ".mode", "") != "stvor-dressing"
                    && !SessionState.GetString(Key + ".mode", "").StartsWith("road-surface", StringComparison.Ordinal))
                {
                    Need(fetchOk && client.Loader.DefinitionRequestsStarted - fetchCount == 2, "Shared fetch or forced plot refresh used the wrong request count");
                    report["coalescedDefinitionFetch"] = "PASS: two consumers share one HTTP request; forced plot refresh waits and fetches again";
                }
                captured = true;
                Need(client.PlayerView.GetComponentsInChildren<Renderer>(true).Length > 0, "Ready player has no renderer");
                Physics.SyncTransforms();
                var player = client.PlayerView.GetComponentInParent<RoaPlayerController>();
                Need(player != null && player.GetComponent<CharacterController>().enabled, "Player collision is disabled");
                client.MenuOpenTutorial(false); client.MenuOpenGameMenu(false);
                Capture(client, 1920, 1080, "desktop.png"); Capture(client, 1280, 720, "mobile.png");
                Finish(null);
            }
            catch (Exception error) { Finish(error); }
        }
        static void Finish(Exception error)
        {
            EditorApplication.update -= Tick;
            report["status"] = error == null ? "PASS" : "FAIL"; report["error"] = error?.ToString();
            File.WriteAllText(Work + "/report.json", report.ToString());
            if (error != null) Debug.LogException(error); else Debug.Log("[GAME ENTRY] PASS " + Work);
            SessionState.SetInt(Key + ".exit", error == null ? 0 : 1); EditorApplication.isPlaying = false;
        }
        static void CheckBoundarySelection(string locationId, RoaRuntimeSectorCatalog catalog)
        {
            var p = RoaSectorSurface.Find(locationId);
            var relief = RoaSectorSurface.ReliefFor(p, Resources.Load<RoaGlobalMapRelief>(RoaGlobalMapRelief.ResourceKey));
            const BindingFlags flags = BindingFlags.Static | BindingFlags.NonPublic;
            var method = typeof(RoaSectorSurface).GetMethod("BoundaryHeight", flags);
            var profiles = typeof(RoaSectorSurface).GetField("_profiles", flags);
            var cache = (System.Collections.IDictionary)typeof(RoaSectorSurface).GetField("BoundaryNeighbours", flags).GetValue(null);
            var points = new[] { new Vector2(p.width*.5f, 0), new Vector2(-p.width*.5f, 0),
                new Vector2(0, p.depth*.5f), new Vector2(0, -p.depth*.5f) };
            float Sample(Vector2 point) => (float)method.Invoke(null, new object[] { p, relief, point.x, point.y, true, true });
            cache.Remove(p);
            var actual = points.Select(Sample).ToArray();
            Need(catalog.LoadedCount < 12, "Boundary lookup decoded distant sectors");
            // The old authored path enumerated full profiles. Compare exactly the
            // same local candidates, without decoding the rest of the world.
            var local = RoaSectorSurface.ProfileHeaders.Where(q => Math.Abs(q.mapMinX-p.mapMinX)<=p.mapSpan
                && Math.Abs(q.mapMinY-p.mapMinY)<=p.mapSpan).Select(q => RoaSectorSurface.Find(q.locationId))
                .ToDictionary(q => q.locationId, StringComparer.Ordinal);
            object previousProfiles = profiles.GetValue(null);
            try
            {
                profiles.SetValue(null, local); cache.Remove(p);
                var expected = points.Select(Sample).ToArray();
                for (int i=0; i<actual.Length; i++)
                    Need(!float.IsNaN(actual[i]) && !float.IsInfinity(actual[i]) && actual[i] == expected[i],
                        "Header selection changed boundary terrain height");
            }
            finally { profiles.SetValue(null, previousProfiles); cache.Remove(p); }
            report["boundarySelection"] = new JObject { ["equalBoundarySamples"] = 4,
                ["decodedProfiles"] = catalog.LoadedCount, ["localCandidates"] = local.Count };
        }
        static void Capture(RoaGameBootstrap client, int width, int height, string file)
        {
            var camera = client.CameraRig.GetComponent<Camera>(); var previous = RenderTexture.active;
            var rt = new RenderTexture(width, height, 24); var image = new Texture2D(width, height, TextureFormat.RGB24, false);
            float aspect = camera.aspect;
            try { camera.aspect = width / (float)height; camera.targetTexture = rt; rt.Create(); camera.Render(); RenderTexture.active = rt;
                image.ReadPixels(new Rect(0, 0, width, height), 0, 0); image.Apply(); File.WriteAllBytes(Work + "/" + file, image.EncodeToPNG()); }
            finally { camera.targetTexture = null; camera.aspect = aspect; RenderTexture.active = previous; rt.Release(); UnityEngine.Object.Destroy(rt); UnityEngine.Object.Destroy(image); }
        }
    }
}
#endif
