#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.Rendering;
using UnityEngine.Events;
using UnityEngine.UI;

namespace RealmOfAshes.EditorTools
{
    [InitializeOnLoad]
    public static class RoaWorldMapOpeningProbe
    {
        const string Key = "RoaWorldMapOpeningProbe";
        static string Output => Environment.GetEnvironmentVariable("ROA_MAP_OPEN_OUT")
            ?? Path.Combine(Directory.GetParent(Application.dataPath).FullName, "Library", "RoaWorldMapOpeningProbe");
        static string SetupFile => Path.Combine(Output, "scene-setup.json");
        static RoaWorldMapOpeningProbe()
        {
            if (AssetDatabase.IsAssetImportWorkerProcess()) return;
            EditorApplication.update += TryRestoreAfterPlay;
            EditorApplication.playModeStateChanged += state => {
                if (!SessionState.GetBool(Key, false)) return;
                if (state == PlayModeStateChange.EnteredPlayMode) EditorApplication.delayCall += () =>
                    new GameObject("MapOpeningProbe").AddComponent<RoaWorldMapOpeningProbeDriver>().Begin();
                if (state == PlayModeStateChange.EnteredEditMode)
                {
                    SessionState.SetBool(Key, false);
                    if (Application.isBatchMode) EditorApplication.Exit(SessionState.GetInt(Key+".exit", 1));
                    else EditorApplication.delayCall += RestoreSceneSetup;
                }
            };
        }
        private static void TryRestoreAfterPlay()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode || !System.IO.File.Exists(SetupFile)) return;
            Scene active = SceneManager.GetActiveScene();
            if (active.isDirty || !string.IsNullOrEmpty(active.name)) return;
            RestoreSceneSetup();
        }
        [MenuItem("Realm of Ashes/Checks/World map opening")]
        public static void Run()
        {
            if (!Application.isBatchMode)
            {
                var setup = EditorSceneManager.GetSceneManagerSetup();
                if (setup.Any(scene => string.IsNullOrEmpty(scene.path)) ||
                    Enumerable.Range(0, SceneManager.sceneCount).Any(i => SceneManager.GetSceneAt(i).isDirty))
                    throw new InvalidOperationException("Save the open Unity scenes before running the map opening probe.");
                SessionState.SetString(Key + ".setup", new JArray(setup.Select(scene => new JObject
                {
                    ["path"] = scene.path, ["loaded"] = scene.isLoaded, ["active"] = scene.isActive
                })).ToString());
            }
            Directory.CreateDirectory(Output);
            if (!Application.isBatchMode)
                System.IO.File.WriteAllText(SetupFile, SessionState.GetString(Key + ".setup", string.Empty));
            EditorSceneManager.playModeStartScene = null;
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            SessionState.SetBool(Key, true); SessionState.SetInt(Key+".exit", 1);
            EditorApplication.isPlaying = true;
        }
        private static void RestoreSceneSetup()
        {
            string saved = SessionState.GetString(Key + ".setup", string.Empty);
            if (string.IsNullOrEmpty(saved) && System.IO.File.Exists(SetupFile)) saved = System.IO.File.ReadAllText(SetupFile);
            if (string.IsNullOrEmpty(saved)) return;
            var setup = JArray.Parse(saved).OfType<JObject>().Select(scene => new SceneSetup
            {
                path = scene["path"]?.ToString(),
                isLoaded = scene["loaded"]?.Value<bool>() ?? false,
                isActive = scene["active"]?.Value<bool>() ?? false
            }).ToArray();
            EditorSceneManager.RestoreSceneManagerSetup(setup);
            SessionState.EraseString(Key + ".setup");
            if (System.IO.File.Exists(SetupFile)) System.IO.File.Delete(SetupFile);
        }
        [MenuItem("Realm of Ashes/Checks/Recover world map opening scene")]
        public static void RecoverScene()
        {
            if (EditorApplication.isPlaying || SceneManager.GetActiveScene().isDirty)
                throw new InvalidOperationException("Exit Play Mode and save the current scene before recovery.");
            string saved = SessionState.GetString(Key + ".setup", string.Empty);
            if (!string.IsNullOrEmpty(saved) || System.IO.File.Exists(SetupFile)) RestoreSceneSetup();
            else if (string.IsNullOrEmpty(SceneManager.GetActiveScene().name))
                EditorSceneManager.OpenScene("Assets/Scenes/Wasteland.unity", OpenSceneMode.Single);
        }
        internal static void Finish(Exception error, JObject report)
        {
            report["status"] = error == null ? "PASS" : "FAIL";
            if (error != null) { report["error"] = error.ToString(); Debug.LogError(error); }
            System.IO.File.WriteAllText(Path.Combine(Output, "report.json"), report.ToString());
            SessionState.SetInt(Key+".exit", error == null ? 0 : 1);
            EditorApplication.isPlaying = false;
        }
        internal static string File(string name) => Path.Combine(Output, name);
    }

    public sealed class RoaWorldMapOpeningProbeDriver : MonoBehaviour
    {
        readonly JObject report = new JObject();
        const BindingFlags Hidden = BindingFlags.NonPublic | BindingFlags.Instance;
        public void Begin() => StartCoroutine(Guard());
        IEnumerator Guard()
        {
            var stack = new Stack<IEnumerator>(); stack.Push(Audit());
            Exception error = null;
            while (stack.Count > 0)
            {
                object next = null; bool moved = false;
                try { moved = stack.Peek().MoveNext(); if (moved) next = stack.Peek().Current; }
                catch (Exception e) { error = e; break; }
                if (!moved) { stack.Pop(); continue; }
                if (next is IEnumerator nested) { stack.Push(nested); continue; }
                yield return next;
            }
            RoaWorldMapOpeningProbe.Finish(error, report);
        }
        IEnumerator Audit()
        {
            var local = new GameObject("MainCamera").AddComponent<Camera>(); local.tag = "MainCamera";
            local.cullingMask = ~(1<<RoaWorldMap3D.MapLayer); int mask = local.cullingMask;
            bool fog = RenderSettings.fog;
            var host = new GameObject("OverviewFixture");
            var overview = host.AddComponent<RoaWorldOverviewCanvas>(); overview.enabled = false;
            overview.ProbeSelf = JObject.Parse("{\"zone\":{\"id\":\"z_02_10\",\"u\":0.5,\"v\":0.5}}");
            overview.ProbeSelf["deathMapMarker"] = new JObject {
                ["locationId"] = "z_02_10", ["x"] = 100, ["z"] = 80,
                ["width"] = 320, ["depth"] = 320,
                ["expiresAt"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + 300000
            };
            typeof(RoaWorldOverviewCanvas).GetMethod("Start", Hidden).Invoke(overview, null);
            Require(overview.Map3D != null && !overview.Map3D.Ready && !overview.Map3D.IsLoading,
                "Startup prewarm must leave the first gameplay frame responsive");
            report["startupDefers3DUntilGameplay"] = true;
            const string detailName = "KromkaGlobalMapDetails";
            long detailLoadedAt = 0;
            UnityAction<Scene, LoadSceneMode> detailObserver = (scene, mode) =>
            {
                if (scene.name == detailName) detailLoadedAt = System.Diagnostics.Stopwatch.GetTimestamp();
            };
            SceneManager.sceneLoaded += detailObserver;
            var baseSceneAsset = new FileInfo(Path.Combine(Application.dataPath,
                "Scenes", "Kromka", "KromkaGlobalMap.unity"));
            if (baseSceneAsset.Exists) report["authoredBaseSceneYamlBytes"] = baseSceneAsset.Length;
            var watch = System.Diagnostics.Stopwatch.StartNew();
            overview.OpenFor(overview.ProbeSelf);
            report["coldOpenMilliseconds"] = watch.Elapsed.TotalMilliseconds;
            var validationWatch = System.Diagnostics.Stopwatch.StartNew();
            Require(overview.IsOpen && !overview.Uses3D, "Cold open must show preparation before 3D is ready");
            var canvas = host.GetComponentInChildren<Canvas>(true);
            Require(canvas.GetComponentsInChildren<Text>(true).Any(t => t.isActiveAndEnabled
                && t.text.Contains("Подготовка 3D-карты")),
                "Cold open must show the 3D preparation screen immediately");
            Require(!overview.Map3D.IsLoading,
                "The heavy scene load started before the preparation screen could render");
            Require(local.cullingMask == mask && RenderSettings.fog == fog, "Preparation changed gameplay camera or fog");
            validationWatch.Stop();
            report["probeValidationMilliseconds"] = validationWatch.Elapsed.TotalMilliseconds;
            if (Application.isBatchMode)
            {
                // Headless editor runs have no presented frame. The 0% checks
                // above still run before the preparation coroutine resumes.
                yield return null;
                report["coldClickToFirstOverlayFrameMilliseconds"] = JValue.CreateNull();
                report["coldClickToFirstOverlayUpdateMilliseconds"] =
                    watch.Elapsed.TotalMilliseconds - validationWatch.Elapsed.TotalMilliseconds;
            }
            else
            {
                yield return new WaitForEndOfFrame();
                report["coldClickToFirstOverlayFrameMilliseconds"] =
                    watch.Elapsed.TotalMilliseconds - validationWatch.Elapsed.TotalMilliseconds;
            }
            float deadline = Time.realtimeSinceStartup + 240;
            float lastProgress = 0f;
            float highestPreparingProgress = 0f;
            while (!overview.Uses3D)
            {
                Require(Time.realtimeSinceStartup < deadline, "On-demand preparation timed out");
                float progress = overview.Map3D.PreparationProgress;
                Require(progress + 0.0001f >= lastProgress, "Preparation percentage went backwards");
                lastProgress = progress;
                if (overview.Map3D.IsLoading) highestPreparingProgress = Mathf.Max(highestPreparingProgress, progress);
                yield return null;
            }
            report["coldClickToUsable3DMilliseconds"] =
                watch.Elapsed.TotalMilliseconds - validationWatch.Elapsed.TotalMilliseconds;
            var firstFrameRoot = (Transform)typeof(RoaWorldMap3D)
                .GetField("_root", Hidden).GetValue(overview.Map3D);
            Require(firstFrameRoot != null && firstFrameRoot.GetComponentsInChildren<Transform>(true)
                .Any(node => node.name == "EnvironmentModels_ModelPass_EDITABLE"),
                "The base scene must retain a parent for streamed 3D models");
            Require(!firstFrameRoot.GetComponentsInChildren<Transform>(true)
                .Any(node => node.name == "WorldMapStaticCombines_BAKED"),
                "Decorative model mesh remained embedded in the base scene");
            report["baseSceneHasStreamedModelParent"] = true;
            deadline = Time.realtimeSinceStartup + 30;
            while (overview.Map3D.LoadedModelTileCount == 0)
            {
                Require(Time.realtimeSinceStartup < deadline, "Nearby 3D model tile did not stream");
                yield return null;
            }
            report["nearbyModelTilesLoaded"] = overview.Map3D.LoadedModelTileCount;
            bool detailAvailable = Application.CanStreamedLevelBeLoaded(detailName);
            report["detailSceneAvailable"] = detailAvailable;
            Require(!SceneManager.GetSceneByName(detailName).isLoaded,
                "Detail scene loaded before the base map became usable");
            report["detailDeferredUntilBaseUsable"] = true;
            if (Application.isBatchMode)
            {
                yield return null;
                report["coldClickToFirst3DFrameMilliseconds"] = JValue.CreateNull();
                report["coldClickToFirst3DUpdateMilliseconds"] =
                    watch.Elapsed.TotalMilliseconds - validationWatch.Elapsed.TotalMilliseconds;
            }
            else
            {
                yield return new WaitForEndOfFrame();
                report["coldClickToFirst3DFrameMilliseconds"] =
                    watch.Elapsed.TotalMilliseconds - validationWatch.Elapsed.TotalMilliseconds;
                Require(!SceneManager.GetSceneByName(detailName).isLoaded,
                    "Detail scene loaded before the first base-map frame finished");
                // Read the presented Game view before any explicit Camera.Render or
                // render request. A manual capture can mask a cold shader/RT issue.
                var firstFrame = ScreenCapture.CaptureScreenshotAsTexture();
                System.IO.File.WriteAllBytes(RoaWorldMapOpeningProbe.File("first-3d-desktop.png"),
                    firstFrame.EncodeToPNG());
                Color32[] firstPixels = firstFrame.GetPixels32();
                int visible = 0, samples = 0;
                for (int y = firstFrame.height / 4; y < firstFrame.height * 3 / 4; y += 8)
                for (int x = firstFrame.width / 4; x < firstFrame.width * 3 / 4; x += 8)
                {
                    Color32 color = firstPixels[y * firstFrame.width + x];
                    if (Mathf.Max(color.r, color.g, color.b) > 35) visible++;
                    samples++;
                }
                report["first3DFrameVisibleTerrainSamples"] = visible;
                report["first3DFrameTerrainSamples"] = samples;
                Destroy(firstFrame);
                Require(visible > samples / 5,
                    "First presented 3D frame has no visible terrain");
            }
            long firstBaseFrameAt = System.Diagnostics.Stopwatch.GetTimestamp();
            watch.Stop();
            report["sceneLoadMilliseconds"] = overview.Map3D.SceneLoadMilliseconds;
            report["sceneActivationMilliseconds"] = overview.Map3D.SceneActivationMilliseconds;
            report["sceneActivationObserved"] = overview.Map3D.SceneReachedActivation;
            report["isolationMilliseconds"] = overview.Map3D.IsolationMilliseconds;
            report["setupMilliseconds"] = overview.Map3D.SetupMilliseconds;
            var authoredRoot = (Transform)typeof(RoaWorldMap3D).GetField("_root", Hidden).GetValue(overview.Map3D);
            Require(authoredRoot != null, "Prepared map lost its authored root");
            var authored = authoredRoot.GetComponent<RoaUnityGlobalMapScene>();
            Require(authored != null && authored.RuntimeIsolationBaked,
                "Base map is missing baked runtime isolation");
            Require(authored.SectorAppearances != null && authored.SectorAppearances.Length > 0,
                "Base map is missing authored sector appearances");
            var runtimeSectors = (RoaWorldMapSectorAppearance[])typeof(RoaWorldMap3D)
                .GetField("_sectorAppearances", Hidden).GetValue(overview.Map3D);
            Require(ReferenceEquals(runtimeSectors, authored.SectorAppearances),
                "Runtime did not use the authored sector index source");
            var sectorIndex = (IDictionary)typeof(RoaWorldMap3D).GetField("_sectorIndex", Hidden).GetValue(overview.Map3D);
            Require(sectorIndex != null && sectorIndex.Count > 0,
                "Prepared map has no usable sector lookup");
            RequireBakedIsolation(authored.gameObject.scene);
            report["bakedIsolationAndSectorIndex"] = true;
            if (detailAvailable)
            {
                deadline = Time.realtimeSinceStartup + 240;
                while (!SceneManager.GetSceneByName(detailName).isLoaded)
                {
                    Require(Time.realtimeSinceStartup < deadline, "Deferred detail scene did not load");
                    yield return null;
                }
                report["detailSceneEventuallyLoaded"] = true;
                Require(!SceneManager.GetSceneByName(detailName).GetRootGameObjects()
                    .Any(root => root.name == "EnvironmentModels_ModelPass_EDITABLE"),
                    "Visible world models were deferred into the effects scene");
                long loadedAt = detailLoadedAt != 0 ? detailLoadedAt : System.Diagnostics.Stopwatch.GetTimestamp();
                report["detailLoadAfterBaseSeconds"] = Math.Max(0.0,
                    (loadedAt - firstBaseFrameAt) / (double)System.Diagnostics.Stopwatch.Frequency);
            }
            else report["detailSceneEventuallyLoaded"] = JValue.CreateNull();
            SceneManager.sceneLoaded -= detailObserver;
            Require(overview.Map3D.PreparationProgress >= 1f && highestPreparingProgress > 0.8f,
                "Preparation did not report scene and object progress through 100%");
            report["highestPreparingPercent"] = Mathf.FloorToInt(highestPreparingProgress * 100f);
            Require(overview.IsOpen && overview.Map3D.IsOpen, "The prepared 3D scene did not become usable");
            overview.Close();
            Require(!overview.IsOpen && !overview.Map3D.IsOpen && local.cullingMask == mask,
                "Cold close did not restore gameplay");
            Require((bool)typeof(RoaWorldMap3D).GetField("_foreignLightsInitialized", Hidden).GetValue(overview.Map3D),
                "Initial map open did not initialize the foreign-light cache");
            var warmScanSentinel = new GameObject("WarmLightScanSentinel").AddComponent<Light>();
            warmScanSentinel.enabled = false;
            warmScanSentinel.cullingMask = 1 << RoaWorldMap3D.MapLayer;
            Camera camera = overview.Map3D.MapCamera;
            for (int i=0; i<3; i++)
            {
                watch.Restart(); overview.OpenFor(overview.ProbeSelf); watch.Stop();
                report["warmOpenMilliseconds"+i] = watch.Elapsed.TotalMilliseconds;
                Require(overview.Uses3D, "Prepared map did not open synchronously");
                if (i == 0)
                {
                    Require(warmScanSentinel.cullingMask == 1 << RoaWorldMap3D.MapLayer,
                        "Warm map open rescanned all foreign lights");
                    Destroy(warmScanSentinel.gameObject);
                }
                if (i == 0) Require(watch.Elapsed.TotalMilliseconds < 500,
                    "Building zone overlays blocked the first 3D frame");
                Require(overview.Map3D.MapCamera == camera, "Reopening recreated the camera");
                if (i == 0)
                {
                    // An additive map can contain another map controller. Its
                    // render callback must not remove the active map camera layer.
                    var otherMap = new GameObject("OtherMapControllerProbe").AddComponent<RoaWorldMap3D>();
                    try
                    {
                        typeof(RoaWorldMap3D).GetMethod("BeginMapFog", Hidden).Invoke(otherMap,
                            new object[] { default(ScriptableRenderContext), camera });
                        Require(camera.cullingMask == 1 << RoaWorldMap3D.MapLayer,
                            "Another map controller removed the active map camera layer");
                    }
                    finally { Destroy(otherMap.gameObject); }
                }
                if (i==0) { Capture(overview, canvas, "warm-desktop.png", 1280, 720); Capture(overview, canvas, "warm-mobile.png", 844, 390); }
                if (i==0)
                {
                    overview.SelectForProbe("z_02_10");
                    Require(overview.ZoneWindowOpen, "3D map cannot open zone cards");
                    typeof(RoaWorldOverviewCanvas).GetMethod("CloseCard", Hidden).Invoke(overview, null);
                    var route = new List<JObject> {
                        JObject.Parse("{\"id\":\"z_02_10\",\"col\":2,\"row\":10}"),
                        JObject.Parse("{\"id\":\"z_03_10\",\"col\":3,\"row\":10}")
                    };
                    overview.Map3D.ShowRoute(route, 20f);
                    object routeView = typeof(RoaWorldMap3D).GetField("_routeView", Hidden).GetValue(overview.Map3D);
                    overview.Map3D.ShowRoute(route, 20f);
                    Require(ReferenceEquals(routeView, typeof(RoaWorldMap3D).GetField("_routeView", Hidden).GetValue(overview.Map3D)),
                        "Repeated route refresh rebuilt the same mesh");
                    overview.Map3D.ShowRoute(null, 20f);
                }
                overview.Close();
                if (i == 0)
                {
                    deadline = Time.realtimeSinceStartup + 240;
                    float overlayStarted = Time.realtimeSinceStartup;
                    while (overview.Map3D.IsBuildingZones)
                    { Require(Time.realtimeSinceStartup < deadline, "Zone overlays did not finish"); yield return null; }
                    report["zoneOverlaySeconds"] = Time.realtimeSinceStartup - overlayStarted;
                }
                Require(overview.Map3D.Ready && overview.Map3D.HasZones && !overview.Map3D.IsLoading, "Close discarded the cache");
                Require(authoredRoot.gameObject.activeInHierarchy, "Close deactivated the entire authored scene");
                Require(local.cullingMask == mask && RenderSettings.fog == fog, "Close did not restore gameplay");
                yield return null;
            }
            // The mobile close path uses the same cache policy even with reduced presentation.
            typeof(RoaWorldMap3D).GetField("_mobile", Hidden).SetValue(overview.Map3D, true);
            yield return overview.Map3D.Open(true); overview.Map3D.Close();
            Require(overview.Map3D.Ready && overview.Map3D.HasZones, "Mobile close unloaded prepared terrain");
            report["mobileRetainsScene"] = true;
            report["warmZoneCard"] = true;
            // A newly streamed gameplay scene still needs its lights isolated.
            Scene lateScene = SceneManager.CreateScene("MapLightingProbeScene");
            var lateLightObject = new GameObject("LateGameplayLight");
            SceneManager.MoveGameObjectToScene(lateLightObject, lateScene);
            var lateLight = lateLightObject.AddComponent<Light>();
            lateLight.enabled = false;
            lateLight.cullingMask = ~0;
            typeof(RoaWorldMap3D).GetMethod("OnSceneLoadedForLighting", Hidden)
                .Invoke(overview.Map3D, new object[] { lateScene, LoadSceneMode.Additive });
            Require((lateLight.cullingMask & 1 << RoaWorldMap3D.MapLayer) == 0,
                "A later gameplay scene's light still reaches the map");
            yield return SceneManager.UnloadSceneAsync(lateScene);
            report["foreignLightCacheAndLaterScene"] = true;
            // Exercise cancellation independently of the cold-open timing above.
            // This second fixture reuses the loaded authored scene but still has
            // its own preparation coroutine and opening revision.
            var closeHost = new GameObject("CloseDuringPreparationFixture");
            var closingOverview = closeHost.AddComponent<RoaWorldOverviewCanvas>();
            closingOverview.enabled = false;
            closingOverview.ProbeSelf = overview.ProbeSelf;
            typeof(RoaWorldOverviewCanvas).GetMethod("Start", Hidden).Invoke(closingOverview, null);
            closingOverview.OpenFor(closingOverview.ProbeSelf);
            Require(closingOverview.IsOpen && !closingOverview.Uses3D,
                "Close fixture did not enter preparation");
            var closingCanvas = closeHost.GetComponentInChildren<Canvas>(true);
            Capture(closingOverview, closingCanvas, "cold-desktop.png", 1280, 720);
            Capture(closingOverview, closingCanvas, "cold-mobile.png", 844, 390);
            closingOverview.Close();
            deadline = Time.realtimeSinceStartup + 240;
            while (!closingOverview.Map3D.Ready || closingOverview.Map3D.IsLoading)
            {
                Require(Time.realtimeSinceStartup < deadline, "Close-during-preparation fixture timed out");
                yield return null;
            }
            Require(!closingOverview.IsOpen && !closingOverview.Map3D.IsOpen && local.cullingMask == mask,
                "Close during preparation reopened the map");
            Destroy(closeHost);
            report["closeDuringPreparation"] = true;
            report["instant3DPreparationScreen"] = true;
        }
        static void RequireBakedIsolation(Scene scene)
        {
            Require(scene.IsValid() && scene.isLoaded, "Base map scene is invalid");
            foreach (GameObject root in scene.GetRootGameObjects())
            {
                foreach (Transform node in root.GetComponentsInChildren<Transform>(true))
                    Require(node.gameObject.layer == RoaWorldMap3D.MapLayer,
                        "Base map contains an object outside the map rendering layer");
                foreach (Collider collider in root.GetComponentsInChildren<Collider>(true))
                    Require(!collider.enabled, "Base map has an active collider");
                foreach (Camera camera in root.GetComponentsInChildren<Camera>(true))
                    Require(!camera.enabled, "Base map has an active authored camera");
                foreach (AudioListener listener in root.GetComponentsInChildren<AudioListener>(true))
                    Require(!listener.enabled, "Base map has an active audio listener");
                foreach (Light light in root.GetComponentsInChildren<Light>(true))
                    Require(light.cullingMask == 1 << RoaWorldMap3D.MapLayer,
                        "Base map light reaches non-map layers");
            }
        }
        static void Capture(RoaWorldOverviewCanvas overview, Canvas canvas, string name, int width, int height)
        {
            const int layer = 29;
            var ui = new GameObject("CaptureUI").AddComponent<Camera>(); ui.enabled = false;
            ui.cullingMask = 1<<layer; ui.clearFlags = CameraClearFlags.SolidColor; ui.backgroundColor = Color.clear;
            ui.nearClipPlane = .1f; ui.farClipPlane = 100;
            var target = new RenderTexture(width, height, 24, RenderTextureFormat.ARGB32);
            ui.targetTexture = target; ui.rect = new Rect(0,0,1,1);
            canvas.renderMode = RenderMode.ScreenSpaceCamera; canvas.worldCamera = ui; canvas.planeDistance = 10;
            foreach (Transform t in canvas.GetComponentsInChildren<Transform>(true)) t.gameObject.layer = layer;
            Canvas.ForceUpdateCanvases();
            typeof(RoaWorldOverviewCanvas).GetMethod("Rebuild", Hidden).Invoke(overview, new object[]{overview.ProbeSelf});
            Camera mapCamera = overview.Uses3D ? overview.Map3D.MapCamera : null;
            RenderTexture previousMapTarget = mapCamera != null ? mapCamera.targetTexture : null;
            if (mapCamera != null) mapCamera.targetTexture = target;
            if (overview.Uses3D) typeof(RoaWorldOverviewCanvas).GetMethod("LayoutViewLabels", Hidden).Invoke(overview, null);
            typeof(RoaWorldOverviewCanvas).GetMethod("UpdateDeathMarker", Hidden)
                .Invoke(overview, new object[]{overview.Uses3D});
            if (mapCamera != null) mapCamera.targetTexture = previousMapTarget;
            Image deathIcon = canvas.GetComponentsInChildren<Image>(true).FirstOrDefault(image => image.name == "LastDeath"
                && image.gameObject.activeInHierarchy && image.sprite == RoaDeathMapMarker.Sprite);
            if (overview.Uses3D)
            {
                Require(deathIcon != null, "last-death skull missing from map capture");
                Vector2 deathScreen = RectTransformUtility.WorldToScreenPoint(ui, deathIcon.rectTransform.position);
                Require(deathScreen.x >= 0 && deathScreen.x <= width
                    && deathScreen.y >= 0 && deathScreen.y <= height,
                    "last-death skull fell outside " + name + ": " + deathScreen);
            }
            Canvas.ForceUpdateCanvases();
            Color32[] background = overview.Uses3D ? Pixels(overview.Map3D.MapCamera, width, height) : null;
            ui.backgroundColor = Color.black;
            Color32[] foreground = Pixels(ui, width, height);
            if (background != null)
            {
                // URP's offscreen render request returns opaque alpha even when
                // the clear color is transparent. Two clear colors reveal UI
                // coverage, including translucent panels and antialiased text.
                ui.backgroundColor = Color.white;
                Color32[] onWhite = Pixels(ui, width, height);
                for (int i = 0; i < foreground.Length; i++)
                {
                    Color32 black = foreground[i], white = onWhite[i], map = background[i];
                    float transparent = Mathf.Clamp01(((int)white.r - black.r
                        + (int)white.g - black.g + (int)white.b - black.b) / 765f);
                    foreground[i] = new Color32(
                        (byte)Mathf.Clamp(black.r + map.r * transparent, 0, 255),
                        (byte)Mathf.Clamp(black.g + map.g * transparent, 0, 255),
                        (byte)Mathf.Clamp(black.b + map.b * transparent, 0, 255), 255);
                }
            }
            var image = new Texture2D(width, height, TextureFormat.RGB24, false);
            image.SetPixels32(foreground);
            image.Apply();
            if (overview.Uses3D && name.StartsWith("warm-", StringComparison.Ordinal))
            {
                Color32[] pixels = image.GetPixels32();
                int colored = 0, sampled = 0;
                for (int y = height / 4; y < height * 3 / 4; y += 8)
                for (int x = width / 4; x < width * 3 / 4; x += 8)
                {
                    Color32 color = pixels[y * width + x];
                    if (Mathf.Max(color.r, color.g, color.b) > 35) colored++;
                    sampled++;
                }
                Require(colored > sampled / 5, "3D map capture lost terrain behind the UI");
            }
            System.IO.File.WriteAllBytes(RoaWorldMapOpeningProbe.File(name),image.EncodeToPNG());
            DestroyImmediate(image); canvas.renderMode=RenderMode.ScreenSpaceOverlay;canvas.worldCamera=null;
            ui.targetTexture=null;DestroyImmediate(target);DestroyImmediate(ui.gameObject);
        }
        static Color32[] Pixels(Camera camera, int width, int height)
        {
            var target = new RenderTexture(width, height, 24, RenderTextureFormat.ARGB32);
            var request = new UnityEngine.Rendering.Universal.UniversalRenderPipeline.SingleCameraRequest { destination=target };
            if(UnityEngine.Rendering.RenderPipeline.SupportsRenderRequest(camera,request)) UnityEngine.Rendering.RenderPipeline.SubmitRenderRequest(camera,request);
            else { camera.targetTexture=target;camera.Render();camera.targetTexture=null; }
            RenderTexture.active = target;
            var image = new Texture2D(width, height, TextureFormat.RGBA32, false);
            image.ReadPixels(new Rect(0, 0, width, height), 0, 0);
            image.Apply();
            RenderTexture.active = null;
            Color32[] pixels = image.GetPixels32();
            DestroyImmediate(image);
            DestroyImmediate(target);
            return pixels;
        }
        static void Require(bool condition,string message) { if(!condition)throw new Exception(message); }
    }
}
#endif
