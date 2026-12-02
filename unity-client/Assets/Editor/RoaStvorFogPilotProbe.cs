#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    // Disposable native fixtures only. Never saves an asset or authored scene.
    [InitializeOnLoad]
    public static class RoaStvorFogPilotProbe
    {
        const string Key = "Roa.StvorFogPilotProbe";
        const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        static IEnumerator routine;
        static readonly List<string> UnityErrors = new List<string>();
        static JObject report;
        static double started;
        static string Folder => SessionState.GetString(Key + ".output", "");
        static RoaStvorFogPilotProbe()
        {
            if (AssetDatabase.IsAssetImportWorkerProcess()) return;
            AssemblyReloadEvents.beforeAssemblyReload += () => Cancel("assembly reload");
            EditorApplication.quitting += () => Cancel("editor quitting");
            EditorApplication.playModeStateChanged += state =>
            {
                if (!SessionState.GetBool(Key, false)) return;
                if (state == PlayModeStateChange.ExitingPlayMode && routine != null) Cancel("Play interrupted");
                if (state == PlayModeStateChange.EnteredPlayMode)
                {
                    report = new JObject { ["schema"] = "roa.stvorFogPilotProbe.v2", ["cases"] = new JArray(),
                        ["startedUTC"] = DateTime.UtcNow.ToString("O"), ["baseline"] = "Existing legacy visual path explicitly selected on disposable control only; identical definitions/map; not a historical binary",
                        ["fogSourceSHA256"] = Hash("Assets/Scripts/Game/RoaFogOfWar.cs"),
                        ["shaderSHA256"] = Hash("Assets/Resources/RealmOfAshes/VisibilityGroundFog.shader") };
                    UnityErrors.Clear(); Application.logMessageReceived += OnUnityLog;
                    started = EditorApplication.timeSinceStartup; routine = Audit(); EditorApplication.update += Tick;
                }
                if (state == PlayModeStateChange.EnteredEditMode)
                {
                    SessionState.SetBool(Key, false);
                    EditorSceneManager.playModeStartScene = AssetDatabase.LoadAssetAtPath<SceneAsset>(SessionState.GetString(Key + ".start", ""));
                    var setup = JsonConvert.DeserializeObject<SceneSetup[]>(SessionState.GetString(Key + ".setup", "[]"));
                    if (setup != null && setup.Length > 0 && setup.All(s => !string.IsNullOrEmpty(s.path)))
                        EditorSceneManager.RestoreSceneManagerSetup(setup);
                    else EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
                    if (Application.isBatchMode) EditorApplication.Exit(SessionState.GetInt(Key + ".exit", 1));
                }
            };
        }
        public static void Run()
        {
            Need(!EditorApplication.isPlayingOrWillChangePlaymode, "Stop Play before starting the owned fixture");
            for (int i = 0; i < SceneManager.sceneCount; i++) Need(!SceneManager.GetSceneAt(i).isDirty, "Open scene is dirty");
            string requested = Environment.GetEnvironmentVariable("ROA_STVOR_FOG_PROBE_OUT");
            Need(!string.IsNullOrWhiteSpace(requested), "ROA_STVOR_FOG_PROBE_OUT is required");
            string output = Path.GetFullPath(requested), root = Path.GetFullPath("Logs/StvorVisualPilot") + Path.DirectorySeparatorChar;
            Need(output.StartsWith(root, StringComparison.OrdinalIgnoreCase), "Output must be under Logs/StvorVisualPilot");
            Need(!File.Exists(Path.Combine(output, "report.json")), "Use a fresh output directory");
            Directory.CreateDirectory(output);
            SessionState.SetString(Key + ".output", output);
            SessionState.SetString(Key + ".start", AssetDatabase.GetAssetPath(EditorSceneManager.playModeStartScene));
            SessionState.SetString(Key + ".setup", JsonConvert.SerializeObject(EditorSceneManager.GetSceneManagerSetup()));
            SessionState.SetBool(Key, true); SessionState.SetInt(Key + ".exit", 1);
            EditorSceneManager.playModeStartScene = null;
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            EditorApplication.isPlaying = true;
        }
        static void OnUnityLog(string message, string stack, LogType type)
        { if ((type == LogType.Error || type == LogType.Exception || type == LogType.Assert) && UnityErrors.Count < 32) UnityErrors.Add(message); }
        static void Cancel(string reason)
        { if (routine != null) Finish(new OperationCanceledException("Owned fog probe: " + reason)); }
        static void Tick()
        {
            try
            {
                Need(Application.isPlaying, "Play ended before probe completion");
                Need(EditorApplication.timeSinceStartup - started < 300, "Owned fixture exceeded 300 seconds");
                if (routine != null && !routine.MoveNext()) Finish(null);
            }
            catch (Exception error) { Finish(error); }
        }
        static void Finish(Exception error)
        {
            EditorApplication.update -= Tick;
            var pending = routine; routine = null;
            try { (pending as IDisposable)?.Dispose(); }
            catch (Exception disposal) { error = error == null ? disposal : new AggregateException(error, disposal); }
            Application.logMessageReceived -= OnUnityLog;
            if (error == null && UnityErrors.Count != 0) error = new InvalidOperationException("Unexpected Unity errors during owned probe");
            if (report == null) report = new JObject();
            report["status"] = error == null ? "PASS" : "FAIL"; report["error"] = error?.ToString();
            report["sceneOrAssetSaved"] = false; report["actualCityOrBrowserAcceptance"] = false;
            report["unityErrorsDuringProbe"] = new JArray(UnityErrors);
            report["finishedUTC"] = DateTime.UtcNow.ToString("O");
            File.WriteAllText(Path.Combine(Folder, "report.json"), report.ToString(Formatting.Indented));
            SessionState.SetInt(Key + ".exit", error == null ? 0 : 1);
            if (error != null) Debug.LogException(error);
            EditorApplication.isPlaying = false;
        }
        static object Fixture(string method, params object[] args) => typeof(RoaSurfaceOverlayProjectionProbe)
            .GetMethod(method, BindingFlags.Static | BindingFlags.NonPublic).Invoke(null, args);
        static T Field<T>(RoaFogOfWar fog, string name) => (T)typeof(RoaFogOfWar).GetField(name, Hidden).GetValue(fog);
        static void ForceRefresh(RoaFogOfWar fog) => typeof(RoaFogOfWar).GetField("_nextSafetyRefreshAt", Hidden).SetValue(fog, -1f);
        static string Hash(string path) { using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(File.ReadAllBytes(path))).Replace("-", "").ToLowerInvariant(); }
        static void Need(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }

        // Test-only selection of the retained legacy presentation; no production ID escape hatch.
        // Build has already initialized exactly the same gameplay state as the smooth component.
        internal static void LegacyPresentation(RoaFogOfWar fog)
        {
            foreach (string name in new[] { "_overlayRoot", "_overlayMesh", "_fogMaterial", "_blockMaterial", "_smoothFogMask" })
            {
                var field = typeof(RoaFogOfWar).GetField(name, Hidden);
                var owned = field.GetValue(fog) as Object;
                if (owned != null) Object.DestroyImmediate(owned);
                field.SetValue(fog, null);
            }
            foreach (string name in new[] { "_smoothMaskPixels", "_smoothMaskPrevious" })
                typeof(RoaFogOfWar).GetField(name, Hidden).SetValue(fog, null);
            typeof(RoaFogOfWar).GetField("_smoothVisualFog", Hidden).SetValue(fog, false);
            typeof(RoaFogOfWar).GetField("_smoothMaskUploaded", Hidden).SetValue(fog, false);
        }
        static JObject MemoryWitness(RoaFogOfWar fog)
        {
            var mask = Field<Texture2D>(fog, "_smoothFogMask");
            var pixels = Field<Color32[]>(fog, "_smoothMaskPixels");
            var previous = Field<Color32[]>(fog, "_smoothMaskPrevious");
            Need(mask != null && pixels.Length == mask.width * mask.height && previous.Length == pixels.Length,
                "Mask CPU arrays disagree with texture dimensions");
            Need(pixels.Length <= 31 * 31, "Mask memory scales with location dimensions");
            return new JObject { ["width"] = mask.width, ["height"] = mask.height,
                ["cpuPixelArrayPayloadBytes"] = (pixels.Length + previous.Length) * 4,
                ["gpuRGBA32PayloadBytes"] = mask.width * mask.height * 4,
                ["textureRuntimeBytes"] = UnityEngine.Profiling.Profiler.GetRuntimeMemorySizeLong(mask),
                ["overlayMeshRuntimeBytes"] = UnityEngine.Profiling.Profiler.GetRuntimeMemorySizeLong(Field<Mesh>(fog, "_overlayMesh")),
                ["excludes"] = "Array headers, dictionary/list overhead and driver allocations are not represented by payload bytes" };
        }
        static JArray WorldMap()
        {
            var map = new JArray();
            for (int z = 0; z < 24; z++) { var row = new JArray(); for (int x = 0; x < 24; x++) row.Add(0); map.Add(row); }
            // Server types: tree full blocker; rock/resource/ruin low cover; water transparent.
            int[] types = { 1, 2, 6, 7, 8, 9, 3 };
            for (int i = 0; i < types.Length; i++) ((JArray)map[10])[9 + i] = types[i];
            return map;
        }

        static LocationDefinition Definition(string id)
        {
            var result = new LocationDefinition { Id = id, Map = new MapDefinition { Width = 48, Depth = 48, Origin = "center" }, Objects = new List<LocationObject>() };
            for (int i = -1; i <= 1; i++) result.Objects.Add(new LocationObject {
                Id = "wall_" + i, Model = "wallBrickBlock", Position = new Vec3 { X = 1 + i * 2, Y = 0, Z = 7 }, Tags = new List<string>() });
            result.Objects.Add(new LocationObject { Id = "low_cover", Model = "crate", Position = new Vec3 { X = 7, Y = 0, Z = 1 }, Tags = new List<string>() });
            return result;
        }
        static JObject Equivalent(RoaFogOfWar baseline, RoaFogOfWar pilot, string label)
        {
            Need(baseline.Radius == pilot.Radius && baseline.VisibleCount == pilot.VisibleCount, "VisibleCount/radius changed: " + label);
            Need(Field<HashSet<int>>(baseline, "_visible").SetEquals(Field<HashSet<int>>(pilot, "_visible")), "Visible tile identities changed: " + label);
            foreach (string field in new[] { "_explored", "_blockTiles", "_coverTiles" })
                Need(Field<HashSet<int>>(baseline, field).SetEquals(Field<HashSet<int>>(pilot, field)), field + " changed: " + label);
            int tests = 0, visible = 0, hidden = 0;
            for (int tz = 0; tz < 24; tz++) for (int tx = 0; tx < 24; tx++)
            for (int crouched = 0; crouched < 2; crouched++)
            {
                Vector3 p = new Vector3((tx - 12 + .5f) * 2, 0, (tz - 12 + .5f) * 2);
                bool oldValue = baseline.IsVisible(p, crouched != 0), nextValue = pilot.IsVisible(p, crouched != 0);
                Need(oldValue == nextValue, "IsVisible changed: " + label + " at " + p);
                Need(baseline.HasStrictLineOfSight(Field<int>(baseline, "_lastTx"), Field<int>(baseline, "_lastTz"), tx, tz, crouched != 0)
                    == pilot.HasStrictLineOfSight(Field<int>(pilot, "_lastTx"), Field<int>(pilot, "_lastTz"), tx, tz, crouched != 0),
                    "Strict tile LOS changed: " + label + " at " + p);
                tests++; if (nextValue) visible++; else hidden++;
            }
            Need(visible > 0 && hidden > 0, "Fixture must include both visible and hidden targets");
            return new JObject { ["label"] = label, ["radius"] = pilot.Radius, ["visibleCells"] = pilot.VisibleCount,
                ["targetComparisons"] = tests, ["visibleTargets"] = visible, ["hiddenTargets"] = hidden, ["sameVisibleTileIdentities"] = true, ["sameExploredAndBlockCoverIdentities"] = true };
        }
        static void ShaderWitness(RoaFogOfWar fog, bool smooth)
        {
            GameObject root = Field<GameObject>(fog, "_overlayRoot");
            Need(root != null && root.activeSelf, "Visual overlay missing");
            var materials = root.GetComponent<MeshRenderer>().sharedMaterials;
            Need(materials.All(m => m != null && m.shader != null && m.shader.isSupported), "Shader unsupported");
            Need(materials.Length == (smooth ? 1 : 2), "Wrong material path after entering location");
            Need((materials[0].shader.name == "Kromka/VisibilityGroundFog") == smooth, "Wrong shader after entering location");
            Need(Field<bool>(fog, "_smoothVisualFog") == smooth, "Pilot scope changed");
            if (!smooth) return;
            var mask = Field<Texture2D>(fog, "_smoothFogMask");
            Need(mask != null && mask.width <= 31 && mask.height == mask.width && mask.mipmapCount == 1
                && mask.filterMode == FilterMode.Bilinear && mask.wrapMode == TextureWrapMode.Clamp, "Mask is not bounded/bilinear");
            Need(materials[0].GetTexture("_VisibilityMask") == mask, "Shader did not bind current mask");
            Need(Mathf.Abs(materials[0].GetColor("_FogColor").a - .22f) < 1e-6f
                && Mathf.Abs(materials[0].GetColor("_BlockColor").a - .045f) < 1e-6f, "Opacity changed");
        }
        static IEnumerator Audit()
        {
            foreach (string kind in new[] { "raised-ridge", "lowered-shore" })
            {
                var fixture = new GameObject("OwnedStvorFogPilot_" + kind);
                Mesh groundMesh = null; Material groundMaterial = null;
                try
                {
                    var ground = (Renderer)Fixture("Ground", fixture.transform, kind);
                    groundMesh = ground.GetComponent<MeshFilter>().sharedMesh; groundMaterial = ground.sharedMaterial;
                    var originalVertices = groundMesh.vertices; var originalTriangles = groundMesh.triangles;
                    var hostA = new GameObject("LegacyControl"); hostA.transform.SetParent(fixture.transform, false);
                    var hostB = new GameObject("Pilot"); hostB.transform.SetParent(fixture.transform, false);
                    var loaderA = hostA.AddComponent<RoaLocationLoader>(); var loaderB = hostB.AddComponent<RoaLocationLoader>();
                    var a = hostA.AddComponent<RoaFogOfWar>(); var b = hostB.AddComponent<RoaFogOfWar>();
                    a.Loader = loaderA; b.Loader = loaderB;
                    a.enabled = b.enabled = false; // Drive both explicitly, never through Update/Observer.
                    foreach (string id in new[] { "sluiceCity", "stvorBank", "z_07_13", "z_09_13" })
                    {
                        var location = Definition(id);
                        Fixture("BindLoader", loaderA, ground, location); a.Build(location); LegacyPresentation(a);
                        Fixture("BindLoader", loaderB, ground, location); b.Build(location);
                        var cases = new JArray(); var timings = new JArray();
                        foreach (int perception in new[] { 1, 15 }) foreach (bool crouch in new[] { false, true })
                        {
                            a.Perception = b.Perception = perception;
                            Vector3 eye = new Vector3(1, (float)Fixture("RayHeight", ground.GetComponent<MeshCollider>(), 1f, 1f), 1);
                            ForceRefresh(a); ForceRefresh(b); a.Rebuild(eye, crouch); b.Rebuild(eye, crouch);
                            cases.Add(Equivalent(a, b, id + "/per=" + perception + "/crouch=" + crouch)); ShaderWitness(a, false); ShaderWitness(b, true);
                            if (perception == 15 && !crouch)
                            {
                                Need(b.IsVisible(new Vector3(1, 0, 7)), "Authored wall itself must remain visible");
                                Need(!b.IsVisible(new Vector3(1, 0, 9)), "Entity behind authored wall became visible");
                                Need(b.IsVisible(new Vector3(1, 0, -3)), "Unobstructed nearby entity became hidden");
                            }
                            int uploads = b.VisualMaskUploads, meshUpdates = b.VisualMeshUpdates, tileBuilds = b.VisualTileBuilds, version = b.Version;
                            var clock = System.Diagnostics.Stopwatch.StartNew();
                            for (int i = 0; i < 20; i++) { ForceRefresh(a); a.Rebuild(eye, crouch); }
                            clock.Stop(); double legacyMs = clock.Elapsed.TotalMilliseconds;
                            clock.Restart();
                            for (int i = 0; i < 20; i++) { ForceRefresh(b); b.Rebuild(eye, crouch); }
                            clock.Stop();
                            timings.Add(new JObject { ["perception"] = perception, ["crouched"] = crouch,
                                ["forcedRefreshes"] = 20, ["legacyElapsedMs"] = legacyMs, ["smoothElapsedMs"] = clock.Elapsed.TotalMilliseconds,
                                ["scope"] = "Warm forced native rebuilds including unchanged gameplay LOS; not FPS or WebGL timing" });
                            Need(b.Version == version + 20, "Stationary fixture did not exercise actual rebuilds");
                            Need(uploads == b.VisualMaskUploads && meshUpdates == b.VisualMeshUpdates && tileBuilds == b.VisualTileBuilds, "Stationary refresh uploads/rebuilds identical presentation");
                        }
                        a.Perception = b.Perception = 15;
                        var moves = new JArray(); int maxCache = 0;
                        for (int i = 0; i < 32; i++)
                        {
                            float x = -15 + (i % 8) * 4, z = -9 + (i / 8) * 6;
                            var eye = new Vector3(x, (float)Fixture("RayHeight", ground.GetComponent<MeshCollider>(), x, z), z);
                            ForceRefresh(a); ForceRefresh(b); a.Rebuild(eye, false); b.Rebuild(eye, false);
                            moves.Add(Equivalent(a, b, id + "/move=" + i));
                            int cache = Field<IDictionary>(b, "_tileGeometry").Count; maxCache = Math.Max(maxCache, cache);
                            Need(cache <= 24 * 24, "Pilot geometry cache contains more than one surface cell per fixture tile");
                            if (i % 8 == 7) yield return null;
                        }
                        var authoritative = WorldMap();
                        a.ApplyWorldMap(authoritative); b.ApplyWorldMap(authoritative);
                        var mapEye = new Vector3(1, (float)Fixture("RayHeight", ground.GetComponent<MeshCollider>(), 1f, 1f), 1);
                        ForceRefresh(a); ForceRefresh(b); a.Rebuild(mapEye, true); b.Rebuild(mapEye, true);
                        var mapParity = Equivalent(a, b, id + "/authoritative-map");
                        Need(Field<HashSet<int>>(b, "_blockTiles").Contains(10 * 4096 + 9), "Server tree blocker missing");
                        for (int x = 10; x <= 14; x++) Need(Field<HashSet<int>>(b, "_coverTiles").Contains(10 * 4096 + x), "Server low cover missing");
                        Need(!Field<HashSet<int>>(b, "_blockTiles").Contains(10 * 4096 + 15)
                            && !Field<HashSet<int>>(b, "_coverTiles").Contains(10 * 4096 + 15), "Server water became an occluder");
                        ((JArray)authoritative[10])[9] = 0;
                        a.ApplyWorldMap(authoritative); b.ApplyWorldMap(authoritative);
                        ForceRefresh(a); ForceRefresh(b); a.Rebuild(mapEye, true); b.Rebuild(mapEye, true);
                        var clearedMapParity = Equivalent(a, b, id + "/removed-authoritative-blocker");
                        Need(!Field<HashSet<int>>(b, "_blockTiles").Contains(10 * 4096 + 9), "Removed server tree retained");
                        var filter = Field<GameObject>(b, "_overlayRoot").GetComponent<MeshFilter>();
                        var projection = (JObject)Fixture("CheckMesh", filter, ground.GetComponent<MeshCollider>(), .16f);
                        ((JArray)report["cases"]).Add(new JObject { ["fixture"] = kind, ["location"] = id,
                            ["visibility"] = cases, ["movement"] = moves, ["maxCachedTiles"] = maxCache,
                            ["stationaryForcedRefreshes"] = 80, ["nativeTiming"] = timings, ["memory"] = MemoryWitness(b),
                            ["authoritativeMapParity"] = mapParity, ["removedBlockerParity"] = clearedMapParity, ["noRedundantMaskUploadsOrMeshRebuilds"] = true, ["projection"] = projection });
                    }
                    // Reuse the same component and verify shader/texture cleanup across changes.
                    var transitions = new JArray();
                    foreach (string id in new[] { "ordinary-sector-fixture", "stvorBank", "sluiceCity", "ordinary-sector-fixture", "sluiceCity" })
                    {
                        var definition = Definition(id); Fixture("BindLoader", loaderB, ground, definition); b.Build(definition);
                        var root = Field<GameObject>(b, "_overlayRoot");
                        Need(root != null && root.GetComponent<MeshFilter>().sharedMesh.vertexCount == 0, "Build retained previous location mesh");
                        b.Rebuild(new Vector3(1, (float)Fixture("RayHeight", ground.GetComponent<MeshCollider>(), 1f, 1f), 1), false);
                        bool smooth = true; ShaderWitness(b, smooth);
                        yield return null; // Deferred Object.Destroy must complete before counting resources.
                        Need(hostB.GetComponentsInChildren<MeshRenderer>(true).Length == 1, "Location transition leaked overlay renderers");
                        transitions.Add(new JObject { ["location"] = id, ["smooth"] = smooth, ["oneRendererAfterDeferredCleanup"] = true });
                    }
                    // Actual callbacks and automatic Update, following bootstrap's Observer-null/disable teardown.
                    var playerNode = new GameObject("OwnedFogObserver"); playerNode.transform.SetParent(fixture.transform, false);
                    var player = playerNode.AddComponent<RoaPlayerController>(); player.InputEnabled = false; player.enabled = false;
                    player.GetComponent<CharacterController>().enabled = false;
                    player.transform.position = new Vector3(1, (float)Fixture("RayHeight", ground.GetComponent<MeshCollider>(), 1f, 1f) + player.GetComponent<CharacterController>().height*.5f, 1);
                    var callbackRoot = Field<GameObject>(b, "_overlayRoot");
                    b.Observer = player; ForceRefresh(b); int callbackVersion = b.Version;
                    b.enabled = true; Need(!callbackRoot.activeSelf, "OnEnable exposed old location fog before Update");
                    int callbackFrame = Time.frameCount; double callbackDeadline = EditorApplication.timeSinceStartup + 15;
                    while (Time.frameCount == callbackFrame || b.Version == callbackVersion)
                    { Need(EditorApplication.timeSinceStartup < callbackDeadline, "Observer Update did not run"); yield return null; }
                    Need(callbackRoot.activeSelf && b.Perception == player.Perception, "Observer Update did not restore current overlay"); ShaderWitness(b, true);
                    b.Observer = null; b.enabled = false; callbackVersion = b.Version;
                    Need(!callbackRoot.activeSelf, "OnDisable left overlay visible");
                    callbackFrame = Time.frameCount; callbackDeadline = EditorApplication.timeSinceStartup + 15;
                    while (Time.frameCount == callbackFrame) { Need(EditorApplication.timeSinceStartup < callbackDeadline, "No actual teardown frame"); yield return null; }
                    Need(b.Version == callbackVersion && !callbackRoot.activeSelf, "Disabled global teardown continued fog updates");
                    b.enabled = true;
                    callbackFrame = Time.frameCount; callbackDeadline = EditorApplication.timeSinceStartup + 15;
                    while (Time.frameCount == callbackFrame) { Need(EditorApplication.timeSinceStartup < callbackDeadline, "No actual enabled frame"); yield return null; }
                    Need(!callbackRoot.activeSelf && b.Version == callbackVersion, "Observer-null enable showed stale fog");
                    var reentry = Definition("z_07_13"); Fixture("BindLoader", loaderB, ground, reentry); b.Build(reentry); b.Observer = player;
                    callbackVersion = b.Version; callbackFrame = Time.frameCount; callbackDeadline = EditorApplication.timeSinceStartup + 15;
                    while (Time.frameCount == callbackFrame || b.Version == callbackVersion)
                    { Need(EditorApplication.timeSinceStartup < callbackDeadline, "Local reentry Update did not run"); yield return null; }
                    ShaderWitness(b, true); b.Observer = null; b.enabled = false;
                    ((JArray)report["cases"]).Add(new JObject { ["fixture"] = kind, ["actualEnableDisableObserverUpdates"] = true,
                        ["observerNullTeardownHidden"] = true, ["localReentryCurrentMask"] = true });
                    // Same radius, different location sizes: presentation memory stays observer-local.
                    var dimensions = new JArray();
                    b.Vigilance = 999; // Exercise the actual production clamp to Radius=9.
                    foreach (int metres in new[] { 16, 512 })
                    {
                        var definition = Definition("size-fixture"); definition.Map.Width = metres; definition.Map.Depth = metres;
                        Fixture("BindLoader", loaderB, ground, definition); b.Build(definition);
                        b.Rebuild(new Vector3(1, (float)Fixture("RayHeight", ground.GetComponent<MeshCollider>(), 1f, 1f), 1), false);
                        Need(b.Radius == 9, "Maximum radius clamp changed"); ShaderWitness(b, true);
                        var memory = MemoryWitness(b); memory["mapMetres"] = metres; dimensions.Add(memory);
                    }
                    Need((int)dimensions[0]["cpuPixelArrayPayloadBytes"] == (int)dimensions[1]["cpuPixelArrayPayloadBytes"], "Mask memory depends on map size");
                    b.Build(null); yield return null;
                    Need(!b.Ready && Field<GameObject>(b, "_overlayRoot") == null && Field<Texture2D>(b, "_smoothFogMask") == null
                        && Field<Color32[]>(b, "_smoothMaskPixels") == null && hostB.GetComponentsInChildren<MeshRenderer>(true).Length == 0,
                        "Null transition retained presentation resources");
                    ((JArray)report["cases"]).Add(new JObject { ["fixture"] = kind, ["dimensionMemory"] = dimensions, ["nullTransitionClean"] = true });
                    Need(originalVertices.SequenceEqual(groundMesh.vertices) && originalTriangles.SequenceEqual(groundMesh.triangles)
                        && ground.GetComponent<MeshCollider>().sharedMesh == groundMesh, "Visual pilot altered native fixture ground/collision");
                    ((JArray)report["cases"]).Add(new JObject { ["fixture"] = kind, ["transitions"] = transitions, ["nativeGroundAndColliderUnchanged"] = true });
                }
                finally
                {
                    Object.DestroyImmediate(fixture);
                    if (groundMesh != null) Object.DestroyImmediate(groundMesh);
                    if (groundMaterial != null) Object.DestroyImmediate(groundMaterial);
                }
                yield return null;
            }
        }
    }
}
#endif
