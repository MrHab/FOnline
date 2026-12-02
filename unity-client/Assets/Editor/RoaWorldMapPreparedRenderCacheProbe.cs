#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Isolated actual native bundle lifecycle proof. Never publishes a production catalog or saves an authored scene.</summary>
    public static partial class RoaWorldMapPreparedRenderCacheProbe
    {
        const string Key = "Roa.WorldMapPreparedRenderCacheProbe";
        const string Parent = "Assets/Art/Kromka";
        static readonly Stack<IEnumerator> Work = new Stack<IEnumerator>();
        static readonly List<RoaWorldMapPreparedRenderCache> Caches = new List<RoaWorldMapPreparedRenderCache>();
        static readonly Dictionary<string, string> Preserved = new Dictionary<string, string>(StringComparer.Ordinal);
        static readonly Dictionary<string, JObject> Expected = new Dictionary<string, JObject>(StringComparer.Ordinal);
        static readonly Dictionary<int, long> FrameInstantiations = new Dictionary<int, long>();
        static readonly HashSet<string> OwnedBundleNames = new HashSet<string>(StringComparer.Ordinal);
        static readonly Dictionary<RoaWorldMapPreparedRenderCache, long> PreviousInstantiations = new Dictionary<RoaWorldMapPreparedRenderCache, long>();
        static RoaWorldMapPreparedRenderCatalog.Document _document;
        static string _assets, _bundleRoot, _reportPath, _id;
        static JObject _report;
        static string[] _keys;
        static long _budget;
        static Scene _preview, _active;
        static (Scene scene, bool dirty)[] _scenes;
        static Object[] _selection;
        static Object _activeSelection;
        static GameObject _parent;
        static bool _running, _cleanup, _published, _locked, _exitWhenDone, _visibilityOnly, _farOnly;
        public static bool IsRunning => _running;
        public static bool LastSucceeded { get; private set; }
        public static string CurrentReportPath => _reportPath;
        static double _deadline, _cleanupDeadline;
        static int _maximumNative;
        static long _peakGlobal;
        static void Need(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
        static string Hash(string path)
        {
            if (!File.Exists(path)) return null;
            using var sha = SHA256.Create(); using var input = File.OpenRead(path);
            return BitConverter.ToString(sha.ComputeHash(input)).Replace("-", "").ToLowerInvariant();
        }
        static JObject State(RoaWorldMapPreparedRenderCache cache) => new JObject {
            ["accountedBytes"] = cache.AccountedBytes, ["reservedBytes"] = cache.ReservedBytes, ["liveBytes"] = cache.LiveBytes,
            ["retiringBytes"] = cache.RetiringBytes, ["peakBytes"] = cache.PeakAccountedBytes, ["liveRawBytes"] = cache.LiveRawGeometryBytes,
            ["live"] = cache.LiveCount, ["pending"] = cache.PendingCount, ["retiring"] = cache.RetiringCount, ["shared"] = cache.SharedCount,
            ["stage"] = cache.InFlightStage, ["opens"] = cache.TotalBundleOpens, ["unloads"] = cache.TotalBundleUnloads,
            ["instances"] = cache.TotalInstantiations, ["disposed"] = cache.IsDisposed, ["drained"] = cache.IsDrained,
            ["globalBytes"] = RoaWorldMapPreparedRenderCache.GlobalAccountedBytes,
            ["globalNative"] = RoaWorldMapPreparedRenderCache.GlobalNativeOperations };
        static void Write() => File.WriteAllText(_reportPath, _report.ToString() + "\n");
        static void Row(string name, JObject data = null)
        { data ??= new JObject(); data["case"] = name; data["outcome"] = "PASS"; ((JArray)_report["cases"]).Add(data); Write(); }
        [MenuItem("Realm of Ashes/Prepared map rendering/Check isolated native cache lifecycle")]
        public static void Run() => BeginNativeFixtureProbe();
        /// <summary>Consume a previously exported native two-heavy publication; does not invoke its authoring producer.</summary>
        public static void RunPublished() => BeginPublishedProbe();
        public static void BeginNativeFixtureProbe(bool exitWhenDone = true) => Begin(false, exitWhenDone);
        public static void BeginPublishedProbe(bool exitWhenDone = true) => Begin(true, exitWhenDone);
        public static void BeginVisibilityFixtureProbe(bool exitWhenDone = true) => Begin(false, exitWhenDone, true);
        static void Begin(bool published, bool exitWhenDone, bool visibilityOnly = false, bool farOnly = false)
        {
            Need(!_running && !SessionState.GetBool(Key, false) && !EditorApplication.isPlayingOrWillChangePlaymode
                && !EditorApplication.isCompiling && !EditorApplication.isUpdating && !BuildPipeline.isBuildingPlayer,
                "Prepared render cache proof requires idle Edit mode.");
            Need(Application.platform == RuntimePlatform.WindowsEditor && EditorUserBuildSettings.activeBuildTarget == BuildTarget.StandaloneWindows64,
                "Start this native fixture with -buildTarget Win64; no platform switch occurs in the proof.");
            Need(RoaWorldMapPreparedRenderCache.GlobalAccountedBytes == 0 && RoaWorldMapPreparedRenderCache.GlobalNativeOperations == 0
                && RoaWorldMapPreparedRenderCache.GlobalRetirementJobs == 0, "Another prepared cache owns native resources.");
            _published = published; _exitWhenDone = exitWhenDone; _visibilityOnly = visibilityOnly; _farOnly = farOnly; LastSucceeded = false;
            _id = Guid.NewGuid().ToString("N"); _assets = Parent + "/PreparedRenderCacheProbe_" + _id;
            _bundleRoot = Path.GetFullPath("Library/PreparedRenderCacheProbe_" + _id + "/bundles");
            string output = "Library/PreparedRenderCacheProbe/run_" + DateTime.UtcNow.ToString("yyyyMMddTHHmmssfffZ") + "_" + _id;
            Directory.CreateDirectory(output); _reportPath = output + "/report.json";
            _active = SceneManager.GetActiveScene(); _scenes = Enumerable.Range(0, SceneManager.sceneCount)
                .Select(i => SceneManager.GetSceneAt(i)).Select(scene => (scene, scene.isDirty)).ToArray();
            _selection = Selection.objects; _activeSelection = Selection.activeObject;
            Preserved.Clear(); Expected.Clear(); Caches.Clear(); PreviousInstantiations.Clear(); FrameInstantiations.Clear(); OwnedBundleNames.Clear(); Work.Clear();
            foreach (string path in new[] { "Assets/Scenes/Kromka/KromkaGlobalMap.unity", "Assets/Scenes/Kromka/KromkaGlobalMap.unity.meta",
                "Assets/Resources/RealmOfAshes/WorldMapPackedHeightCatalog.json", "Assets/Resources/RealmOfAshes/WorldMapHeightCatalog.json",
                "Assets/Scripts/Game/RoaWorldMapPreparedRenderCache.cs", "Assets/Scripts/Game/RoaWorldMapPreparedRenderCatalog.cs",
                "Assets/Editor/RoaWorldMapPreparedRenderCacheProbe.cs", "Assets/Editor/RoaWorldMapPreparedRenderCacheProbe.Http.cs",
                "Assets/Editor/RoaWorldMapPreparedRenderCacheProbe.Visibility.cs" }
                .Concat(farOnly ? new[] { "Assets/Editor/RoaWorldMapPreparedRenderCacheProbe.FarContainers.cs" } : Array.Empty<string>()))
            { Need(File.Exists(path), "A named preservation boundary is missing: " + path); Preserved.Add(path, Hash(path)); }
            _report = new JObject { ["status"] = "RUNNING", ["runId"] = _id, ["startedUtc"] = DateTime.UtcNow.ToString("o"),
                ["visibilityOwnerOnly"] = visibilityOnly, ["farContainerOnly"] = farOnly, ["mode"] = published ? "actual-two-heavy-native-publication" : "synthetic-geometry-actual-native-bundles",
                ["scope"] = "Prepared render cache admission, actual native IO, instantiation, dependency ownership and retirement",
                ["editModeDestroyImmediate"] = true, ["playerEndOfFrameDestroyVerified"] = false,
                ["webGlHttpVerified"] = false, ["productionFarBaseOrFullMapVerified"] = false,
                ["gpuWasmOrProcessMemoryBoundVerified"] = false, ["cases"] = new JArray() };
            _maximumNative = 0; _peakGlobal = 0; _running = true; _cleanup = false;
            SessionState.SetBool(Key, true); EditorApplication.LockReloadAssemblies(); _locked = true;
            _deadline = EditorApplication.timeSinceStartup + 300;
            EditorApplication.update += Tick; AssemblyReloadEvents.beforeAssemblyReload += Reload;
            EditorApplication.quitting += Quit; EditorApplication.playModeStateChanged += Play;
            Work.Push(farOnly ? ExerciseFarContainers() : visibilityOnly ? ExerciseVisibility() : Exercise()); Write();
        }
        static void Reload() => BeginCleanup("ABORTED", "Assembly reload requested; native cleanup is not assumed.");
        static void Quit() => BeginCleanup("ABORTED", "Editor shutdown requested; native cleanup is not assumed.");
        static void Play(PlayModeStateChange state) { if (state == PlayModeStateChange.ExitingEditMode) BeginCleanup("ABORTED", "Play requested."); }
        static void CheckBounds()
        {
            int native = RoaWorldMapPreparedRenderCache.GlobalNativeOperations;
            _maximumNative = Math.Max(_maximumNative, native);
            _peakGlobal = Math.Max(_peakGlobal, RoaWorldMapPreparedRenderCache.GlobalAccountedBytes);
            Need(native <= 1 && RoaWorldMapPreparedRenderCache.GlobalAccountedBytes <= RoaWorldMapPreparedRenderCache.DefaultBudgetBytes,
                "Global actual reservation/native operation bound exceeded.");
            long sum = 0;
            foreach (var cache in Caches)
            {
                Need(cache.AccountedBytes >= 0 && cache.AccountedBytes <= cache.BudgetBytes
                    && cache.LiveBytes + cache.ReservedBytes + cache.RetiringBytes == cache.AccountedBytes,
                    "Cache reservation categories do not account for all owned bytes.");
                sum += cache.AccountedBytes;
                PreviousInstantiations.TryGetValue(cache, out long previous);
                long delta = cache.TotalInstantiations - previous; PreviousInstantiations[cache] = cache.TotalInstantiations;
                if (delta != 0)
                {
                    FrameInstantiations.TryGetValue(cache.LastInstantiationFrame, out long count); count += delta;
                    Need(count <= 1 && FrameInstantiations.Count < 256, "More than one native prefab instantiated in a Unity frame.");
                    FrameInstantiations[cache.LastInstantiationFrame] = count;
                }
            }
            Need(sum == RoaWorldMapPreparedRenderCache.GlobalAccountedBytes, "Global bytes differ from all fixture cache owners.");
        }
        static void Tick()
        {
            EditorApplication.QueuePlayerLoopUpdate();
            if (_cleanup) { CleanupTick(); return; }
            try
            {
                Need(EditorApplication.timeSinceStartup < _deadline, "Prepared native proof timed out.");
                RoaWorldMapPreparedRenderCache.PumpNativeRetirementsForProbe();
                foreach (var cache in Caches) cache.Pump(); CheckBounds();
                int burst = 0;
                while (Work.Count != 0)
                {
                    Need(++burst < 1024 && Work.Count <= 16, "Unbounded proof iterator work.");
                    var work = Work.Peek();
                    if (!work.MoveNext()) { Work.Pop(); (work as IDisposable)?.Dispose(); continue; }
                    if (work.Current is IEnumerator child) { Work.Push(child); continue; }
                    Need(work.Current == null, "Native proof waits must poll actual callback state."); return;
                }
                BeginCleanup(_farOnly ? "PASS_CACHE_FAR_CONTAINERS_ONLY" : _visibilityOnly ? "PASS_CACHE_VISIBILITY_ONLY" : "PASS_CACHE_ONLY");
            }
            catch (Exception error) { BeginCleanup("FAIL", error.ToString()); Debug.LogException(error); }
        }
        static void BeginCleanup(string status, string error = null)
        {
            if (!_running || _cleanup) return;
            // Capture BEFORE Dispose/Clear erase failures, selection and native phase ownership.
            if (error != null) _report["failureSnapshotBeforeCleanup"] = new JObject {
                ["unityFrameCount"] = Time.frameCount,
                ["globalLastInstantiationFrame"] = RoaWorldMapPreparedRenderCache.LastInstantiationFrameForProbe,
                ["isPlaying"] = Application.isPlaying, ["nativeRetirementJobs"] = RoaWorldMapPreparedRenderCache.GlobalRetirementJobs,
                ["caches"] = new JArray(Caches.Select(cache => new JObject { ["state"] = State(cache),
                    ["issues"] = JObject.FromObject(cache.IssuesSnapshot()), ["phases"] = JArray.FromObject(cache.DescribeStatesForProbe()) })) };
            _cleanup = true; _report["status"] = status; if (error != null) _report["error"] = error;
            while (Work.Count != 0) { try { (Work.Pop() as IDisposable)?.Dispose(); } catch (Exception e) { _report["iteratorCleanupError"] = e.ToString(); } }
            foreach (var cache in Caches) cache.Dispose();
            _http?.Dispose(); _http = null;
            _cleanupDeadline = EditorApplication.timeSinceStartup + 30; Write();
        }
        static void CleanupTick()
        {
            try
            {
                RoaWorldMapPreparedRenderCache.PumpNativeRetirementsForProbe(); CheckBounds();
                if (Caches.Any(cache => !cache.IsDrained) || RoaWorldMapPreparedRenderCache.GlobalRetirementJobs != 0)
                { Need(EditorApplication.timeSinceStartup < _cleanupDeadline, "Owned native cache callbacks did not drain."); return; }
                string[] loaded = AssetBundle.GetAllLoadedAssetBundles().Where(bundle => bundle != null && OwnedBundleNames.Contains(bundle.name))
                    .Select(bundle => bundle.name).ToArray();
                Need(loaded.Length == 0 && RoaWorldMapPreparedRenderCache.GlobalAccountedBytes == 0
                    && RoaWorldMapPreparedRenderCache.GlobalNativeOperations == 0, "Owned native bundles remain after accounting drained.");
                if (_parent != null) Object.DestroyImmediate(_parent);
                if (_preview.IsValid()) EditorSceneManager.ClosePreviewScene(_preview);
                if (!_published && AssetDatabase.IsValidFolder(_assets))
                {
                    Need(Path.GetFullPath(_assets) == Path.GetFullPath(Parent + "/PreparedRenderCacheProbe_" + _id), "Unsafe fixture asset deletion path.");
                    Need(AssetDatabase.DeleteAsset(_assets), "Owned fixture asset deletion failed.");
                }
                if (!_published && Directory.Exists(_bundleRoot))
                {
                    Need(Path.GetFullPath(_bundleRoot) == Path.GetFullPath("Library/PreparedRenderCacheProbe_" + _id + "/bundles")
                        && !Directory.EnumerateDirectories(_bundleRoot).Any(), "Unsafe native fixture output cleanup.");
                    foreach (string file in Directory.EnumerateFiles(_bundleRoot)) File.Delete(file);
                    Directory.Delete(_bundleRoot, false);
                    string parent = Path.GetDirectoryName(_bundleRoot);
                    if (!Directory.EnumerateFileSystemEntries(parent).Any()) Directory.Delete(parent, false);
                }
                Selection.objects = _selection; Selection.activeObject = _activeSelection;
                bool scenes = SceneManager.GetActiveScene() == _active && SceneManager.sceneCount == _scenes.Length
                    && _scenes.All(value => value.scene.IsValid() && value.scene.isLoaded && value.scene.isDirty == value.dirty);
                bool files = Preserved.All(value => Hash(value.Key) == value.Value);
                _report["cleanup"] = new JObject { ["allOwnersDrained"] = true, ["loadedOwnedBundles"] = JArray.FromObject(loaded),
                    ["authoredAndRuntimeFilesUnchanged"] = files, ["sceneAndDirtyStateUnchanged"] = scenes,
                    ["ownedFixtureAssetsRemoved"] = _published ? new JValue("not-owned") : new JValue(!Directory.Exists(_assets)),
                    ["ownedFixtureBundlesRemoved"] = _published ? new JValue("not-owned") : new JValue(!Directory.Exists(_bundleRoot)) };
                Need(scenes && files, "Probe did not preserve the original project/scene boundary."); Finish();
            }
            catch (Exception error) { _report["status"] = "FAIL"; _report["cleanupError"] = error.ToString(); Finish(); Debug.LogException(error); }
        }
        static void Finish()
        {
            _report["finishedUtc"] = DateTime.UtcNow.ToString("o"); _report["maximumConcurrentNativeOperations"] = _maximumNative;
            _report["peakLogicalGlobalReservationBytes"] = _peakGlobal;
            _report["instantiationsByActualUnityFrame"] = JObject.FromObject(FrameInstantiations.ToDictionary(pair => pair.Key.ToString(), pair => pair.Value));
            _report["sourceBindings"] = JObject.FromObject(Preserved); Write();
            _running = false; SessionState.SetBool(Key, false); EditorApplication.update -= Tick;
            AssemblyReloadEvents.beforeAssemblyReload -= Reload; EditorApplication.quitting -= Quit; EditorApplication.playModeStateChanged -= Play;
            if (_locked) { _locked = false; EditorApplication.UnlockReloadAssemblies(); }
            bool pass = (string)_report["status"] == (_farOnly ? "PASS_CACHE_FAR_CONTAINERS_ONLY" : _visibilityOnly ? "PASS_CACHE_VISIBILITY_ONLY" : "PASS_CACHE_ONLY");
            LastSucceeded = pass;
            Debug.Log("[PREPARED RENDER CACHE PROBE] " + _report["status"] + ": " + Path.GetFullPath(_reportPath));
            if (Application.isBatchMode && _exitWhenDone) EditorApplication.Exit(pass ? 0 : 1);
        }
        static RoaWorldMapPreparedRenderCache New(RoaWorldMapPreparedRenderCatalog.Document document = null, long? budget = null, string root = null,
            RoaWorldMapPreparedRenderCache.IVisibilityOwner visibilityOwner = null)
        {
            var cache = new RoaWorldMapPreparedRenderCache(); cache.Configure(document ?? _document, _parent.transform, root ?? _bundleRoot, budget ?? _budget, visibilityOwner);
            Caches.Add(cache); PreviousInstantiations[cache] = 0; return cache;
        }
        static IEnumerator Until(Func<bool> done, string message)
        {
            double end = EditorApplication.timeSinceStartup + 30;
            while (!done()) { Need(EditorApplication.timeSinceStartup < end, message); CheckBounds(); yield return null; }
        }
        static IEnumerator Drain(RoaWorldMapPreparedRenderCache cache) => Until(() => cache.IsDrained, "Native cache did not drain.");
        static IEnumerator Ready(RoaWorldMapPreparedRenderCache cache, params string[] keys)
        {
            double end = EditorApplication.timeSinceStartup + 30;
            while (!keys.All(key => cache.TryGetInstance(key, out _)))
            {
                foreach (string key in keys)
                    if (cache.TryGetIssue(key, out string issue) && issue.StartsWith("failed:", StringComparison.Ordinal))
                        throw new InvalidOperationException("Selected exact native chunk rejected: " + key + ": " + issue);
                Need(EditorApplication.timeSinceStartup < end, "Selected exact native chunk failed to become ready: " + string.Join(",", keys));
                CheckBounds(); yield return null;
            }
        }
        static JObject Bits(Vector3 value) => new JObject { ["x"] = BitConverter.SingleToInt32Bits(value.x),
            ["y"] = BitConverter.SingleToInt32Bits(value.y), ["z"] = BitConverter.SingleToInt32Bits(value.z) };
        static JObject Snapshot(GameObject root)
        {
            var transforms = new JArray();
            foreach (var at in root.GetComponentsInChildren<Transform>(true))
            {
                Quaternion q = at.localRotation;
                transforms.Add(new JObject { ["path"] = at == root.transform ? "." : AnimationUtility.CalculateTransformPath(at, root.transform),
                    ["position"] = Bits(at.localPosition), ["scale"] = Bits(at.localScale),
                    ["rotation"] = new JArray(BitConverter.SingleToInt32Bits(q.x), BitConverter.SingleToInt32Bits(q.y),
                        BitConverter.SingleToInt32Bits(q.z), BitConverter.SingleToInt32Bits(q.w)), ["active"] = at.gameObject.activeSelf });
            }
            var filter = root.GetComponentInChildren<MeshFilter>(true); var renderer = root.GetComponentInChildren<MeshRenderer>(true); Mesh mesh = filter.sharedMesh;
            return new JObject { ["transforms"] = transforms, ["meshName"] = mesh.name, ["vertices"] = mesh.vertexCount,
                ["subMeshes"] = mesh.subMeshCount, ["indices"] = mesh.GetIndexCount(0), ["indexFormat"] = mesh.indexFormat.ToString(),
                ["boundsCenter"] = Bits(mesh.bounds.center), ["boundsExtents"] = Bits(mesh.bounds.extents),
                ["attributes"] = JArray.FromObject(mesh.GetVertexAttributes().Select(value => value.ToString()).ToArray()),
                ["rendererEnabled"] = renderer.enabled, ["castShadows"] = renderer.shadowCastingMode.ToString(),
                ["receiveShadows"] = renderer.receiveShadows, ["sortingOrder"] = renderer.sortingOrder,
                ["materialName"] = renderer.sharedMaterial.name };
        }
        static void AssertInstance(RoaWorldMapPreparedRenderCache cache, string key)
        {
            Need(cache.TryGetInstance(key, out var instance) && instance.transform.parent == _parent.transform && instance.scene == _preview,
                "Actual instance does not belong to the selected exact map parent/preview scene.");
            Need(!instance.GetComponentInChildren<MeshFilter>(true).sharedMesh.isReadable, "Native render mesh unexpectedly retains readable CPU geometry.");
            JObject actual = Snapshot(instance);
            if (Expected.TryGetValue(key, out var expected)) Need(JToken.DeepEquals(expected, actual), "Native clone hierarchy/TRS/attributes differ from the prepared source or earlier exact load.");
            else Expected.Add(key, actual);
        }
        static void Fixture()
        {
            _preview = EditorSceneManager.NewPreviewScene(); _parent = new GameObject("Owned prepared cache parent");
            SceneManager.MoveGameObjectToScene(_parent, _preview);
            _parent.transform.localPosition = new Vector3(10, 3, -7); _parent.transform.localRotation = Quaternion.Euler(0, 23, 0);
            if (_published)
            {
                string manifest = Environment.GetEnvironmentVariable("ROA_PREPARED_RENDER_PROBE_MANIFEST");
                string root = Environment.GetEnvironmentVariable("ROA_PREPARED_RENDER_PROBE_ROOT");
                Need(!string.IsNullOrEmpty(manifest) && !string.IsNullOrEmpty(root), "RunPublished requires explicit native manifest and bundle root environment paths.");
                manifest = Path.GetFullPath(manifest); _bundleRoot = Path.GetFullPath(root);
                Need(File.Exists(manifest) && new FileInfo(manifest).Length <= RoaWorldMapPreparedRenderCatalog.MaximumJsonCharacters,
                    "Published native fixture manifest is missing/oversized.");
                _document = RoaWorldMapPreparedRenderCatalog.Parse(File.ReadAllText(manifest));
                Need(_document.Target == "StandaloneWindows64" && _document.PublicationKind == RoaWorldMapPreparedRenderCatalog.ProbePublication,
                    "RunPublished requires the explicit native two-heavy publication.");
                Preserved.Add(manifest, Hash(manifest));
                foreach (var bundle in _document.Shared.Concat(_document.Chunks.Select(value => value.Bundle)))
                {
                    string path = Path.Combine(_bundleRoot, bundle.File);
                    Need(File.Exists(path) && new FileInfo(path).Length == bundle.Bytes && Hash(path) == bundle.SHA256,
                        "Published native bundle differs from its exact receipt.");
                    Preserved.Add(path, bundle.SHA256); OwnedBundleNames.Add(bundle.File);
                }
            }
            else BuildFixture();
            var first = _document.Chunks.Where(value => value.ZoneId == "z_15_10")
                .OrderByDescending(value => value.RawGeometryBytes).ThenBy(value => value.Key, StringComparer.Ordinal).Take(2).ToArray();
            var last = _document.Chunks.Where(value => value.ZoneId == "z_10_07")
                .OrderByDescending(value => value.RawGeometryBytes).ThenBy(value => value.Key, StringComparer.Ordinal).FirstOrDefault();
            Need(first.Length == 2 && last != null, "Native lifecycle proof needs two distinct chunks in the first heavy sector and one in the second.");
            _keys = new[] { first[0].Key, first[1].Key, last.Key };
            var chosen = _document.Chunks.Where(value => _keys.Contains(value.Key)).ToArray();
            var deps = new HashSet<string>(chosen.SelectMany(value => value.SharedKeys), StringComparer.Ordinal);
            long shared = _document.Shared.Where(value => deps.Contains(value.Key)).Sum(value => value.NativeReservationBytes);
            long[] costs = chosen.Select(value => value.NativeReservationBytes).OrderByDescending(value => value).ToArray();
            _budget = checked(shared + costs[0] + costs[1]);
            Need(_budget <= RoaWorldMapPreparedRenderCache.DefaultBudgetBytes && costs[2] > 0, "Chosen native fixture cannot fit two chunks and shared dependencies within the fixed cap.");
            Row("fixture-native-bundles-ready", new JObject { ["selectedKeys"] = JArray.FromObject(_keys), ["publicationChunks"] = _document.Chunks.Length,
                ["selectedRawBytes"] = chosen.Sum(value => value.RawGeometryBytes), ["sharedReservationBytes"] = shared, ["cacheBudgetBytes"] = _budget,
                ["selectionPolicy"] = "two-largest-raw-z_15_10-and-largest-raw-z_10_07-key-ordinal-tie",
                ["selectedChunkRawBytes"] = JArray.FromObject(_keys.Select(key => _document.Chunks.Single(value => value.Key == key).RawGeometryBytes).ToArray()),
                ["allGeometryBitwiseVerifiedAtRuntime"] = false, ["producerNativePublication"] = _published });
        }
        static void BuildFixture()
        {
            Need(AssetDatabase.IsValidFolder(Parent) && !Directory.Exists(_assets), "Fresh owned fixture path is required.");
            Need(!string.IsNullOrEmpty(AssetDatabase.CreateFolder(Parent, "PreparedRenderCacheProbe_" + _id)), "Could not create isolated native fixture folder.");
            Directory.CreateDirectory(_bundleRoot);
            var texture = new Texture2D(32, 32, TextureFormat.RGBA32, false) { name = "OwnedPreparedSharedTexture" };
            texture.SetPixels32(Enumerable.Repeat(new Color32(173, 145, 90, 255), 1024).ToArray()); texture.Apply(false, true);
            string texturePath = _assets + "/shared_texture.asset"; AssetDatabase.CreateAsset(texture, texturePath);
            Shader shader = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Unlit/Texture"); Need(shader != null, "A native fixture shader is required.");
            var material = new Material(shader) { name = "OwnedPreparedSharedMaterial" };
            material.mainTexture = texture; string materialPath = _assets + "/shared_material.mat"; AssetDatabase.CreateAsset(material, materialPath);
            string sharedFile = "prepared_probe_" + _id + "_shared.bundle";
            var builds = new List<AssetBundleBuild> { new AssetBundleBuild { assetBundleName = sharedFile, assetNames = new[] { materialPath, texturePath } } };
            var chunks = new List<RoaWorldMapPreparedRenderCatalog.Chunk>();
            for (int number = 0; number < 3; number++)
            {
                const int triangles = 4096; int count = triangles * 3;
                var positions = new Vector3[count]; var normals = new Vector3[count]; var tangents = new Vector4[count];
                var uv = new Vector2[count]; var uv2 = new Vector2[count]; var colors = new Color32[count]; var indices = new int[count];
                for (int i = 0; i < count; i++)
                {
                    positions[i] = new Vector3((i % 97) * .03125f, number + (i % 7) * .015625f, (i / 97) * .03125f);
                    normals[i] = Vector3.up; tangents[i] = new Vector4(1, 0, 0, -1);
                    uv[i] = new Vector2((i % 17) * .0625f, (i % 13) * .0625f); uv2[i] = uv[i] * .5f;
                    colors[i] = new Color32((byte)(i % 255), 150, 200, 255); indices[i] = i;
                }
                var mesh = new Mesh { name = "OwnedPreparedExactMesh_" + number, indexFormat = IndexFormat.UInt32 };
                mesh.vertices = positions; mesh.normals = normals; mesh.tangents = tangents; mesh.uv = uv; mesh.uv2 = uv2; mesh.colors32 = colors;
                mesh.triangles = indices; mesh.RecalculateBounds();
                long raw = count * (12L + 12 + 16 + 8 + 8 + 4 + 4);
                string meshPath = _assets + "/mesh_" + number + ".asset"; AssetDatabase.CreateAsset(mesh, meshPath);
                Need(AssetDatabase.TryGetGUIDAndLocalFileIdentifier(mesh, out string guid, out long local), "Fixture Mesh has no stable source identity.");
                var root = new GameObject("ExactPreparedRoot_" + number); SceneManager.MoveGameObjectToScene(root, _preview);
                root.transform.localPosition = new Vector3(.125f, number, -.25f); root.transform.localRotation = Quaternion.Euler(0, 13, 0);
                var chain = new GameObject("AuthoredChain"); chain.transform.SetParent(root.transform, false);
                chain.transform.localPosition = new Vector3(.5f, .25f, -.125f); chain.transform.localRotation = Quaternion.Euler(4, 0, 7);
                chain.transform.localScale = new Vector3(1.125f, .875f, 1.0625f); // Synthetic authoring, never an imported model resize.
                var leaf = new GameObject("RenderLeaf"); leaf.transform.SetParent(chain.transform, false);
                leaf.AddComponent<MeshFilter>().sharedMesh = mesh; var renderer = leaf.AddComponent<MeshRenderer>(); renderer.sharedMaterial = material;
                renderer.shadowCastingMode = ShadowCastingMode.TwoSided; renderer.receiveShadows = false; renderer.sortingOrder = number;
                string key = "chunk_" + number, prefabPath = _assets + "/chunk_" + number + ".prefab";
                Expected.Add(key, Snapshot(root)); mesh.UploadMeshData(true); EditorUtility.SetDirty(mesh); AssetDatabase.SaveAssetIfDirty(mesh);
                Need(!mesh.isReadable, "Fixture Mesh did not release CPU-readable geometry.");
                string freshPath = _assets + "/fresh_mesh_" + number + ".asset";
                File.Copy(meshPath, freshPath, false); AssetDatabase.ImportAsset(freshPath, ImportAssetOptions.ForceSynchronousImport);
                try
                {
                    Mesh fresh = AssetDatabase.LoadAssetAtPath<Mesh>(freshPath);
                    Need(fresh != null && fresh != mesh && !fresh.isReadable && fresh.vertexCount == mesh.vertexCount
                        && fresh.GetVertexAttributes().SequenceEqual(mesh.GetVertexAttributes()),
                        "Fresh GUID fixture import lost the saved non-readable flag or native vertex layout.");
                }
                finally { Need(AssetDatabase.DeleteAsset(freshPath), "Could not delete only the owned fresh-import fixture."); }
                Need(PrefabUtility.SaveAsPrefabAsset(root, prefabPath) != null, "Could not save owned native prefab."); Object.DestroyImmediate(root);
                string file = "prepared_probe_" + _id + "_" + number + ".bundle";
                builds.Add(new AssetBundleBuild { assetBundleName = file, assetNames = new[] { prefabPath } });
                chunks.Add(new RoaWorldMapPreparedRenderCatalog.Chunk { Key = key, ZoneId = number < 2 ? "z_15_10" : "z_10_07",
                    AssetName = prefabPath.ToLowerInvariant(), Bundle = new RoaWorldMapPreparedRenderCatalog.Bundle { Key = "bundle_" + number, File = file,
                        AssetNames = new[] { prefabPath.ToLowerInvariant() } }, SharedKeys = new[] { "shared" }, RawGeometryBytes = raw,
                    MapBounds = new[] { mesh.bounds.center.x, mesh.bounds.center.y, mesh.bounds.center.z, mesh.bounds.extents.x, mesh.bounds.extents.y, mesh.bounds.extents.z },
                    SourceMeshName = mesh.name, SourcePath = meshPath, SourceGuid = guid, SourceLocalId = local.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    GeometryFingerprint = new string((char)('a' + number), 64), SubMesh = 0, FirstTriangle = 0, TriangleCount = triangles });
            }
            if (_farOnly) AddFarFixture(builds, chunks);
            var native = RoaPreparedRenderBundleBuildPolicy.Build(_bundleRoot, builds.ToArray(), BuildTarget.StandaloneWindows64);
            Need(native != null, "Native fixture bundle build failed.");
            var shared = new RoaWorldMapPreparedRenderCatalog.Bundle { Key = "shared", File = sharedFile,
                AssetNames = new[] { materialPath.ToLowerInvariant(), texturePath.ToLowerInvariant() } };
            foreach (var bundle in new[] { shared }.Concat(chunks.Select(value => value.Bundle)))
            {
                string path = Path.Combine(_bundleRoot, bundle.File); bundle.Bytes = new FileInfo(path).Length; bundle.SHA256 = Hash(path);
                Need(BuildPipeline.GetCRCForAssetBundle(path, out uint crc), "Native fixture sidecar CRC is missing."); bundle.Crc = crc;
                bundle.NativeReservationBytes = bundle == shared ? checked(bundle.Bytes * 3 + 4L * 1024 * 1024) : bundle.Bytes;
                OwnedBundleNames.Add(bundle.File);
            }
            foreach (var chunk in chunks)
            {
                chunk.NativeReservationBytes = RoaWorldMapPreparedRenderCatalog.IsFarContainer(chunk)
                    ? RoaWorldMapPreparedRenderCatalog.MinimumFarReservationBytes(chunk.RawGeometryBytes, chunk.Bundle.NativeReservationBytes, chunk.FarLeaves.Length)
                    : checked(chunk.RawGeometryBytes * 2 + chunk.Bundle.Bytes + 65536);
                string[] dependencies = native.GetAllDependencies(chunk.Bundle.File);
                Need(dependencies.Length == 1 && dependencies[0] == sharedFile, "Native prefab dependency closure is not exactly the shared material/texture bundle.");
            }
            if (_farOnly) FinishFarFixture(native, sharedFile);
            _document = new RoaWorldMapPreparedRenderCatalog.Document { Version = _farOnly ? 2 : 1, Target = "StandaloneWindows64", PublicationId = _id,
                PublicationKind = RoaWorldMapPreparedRenderCatalog.ProbePublication, SourceSceneSHA256 = new string('a', 64), ProducerFingerprint = new string('b', 64),
                HeightPublicationSHA256 = new string('c', 64), SourceZoneCount = 2, Shared = new[] { shared }, Chunks = chunks.ToArray(),
                Zones = new[] { new RoaWorldMapPreparedRenderCatalog.Zone { Id = "z_15_10", Context = "synthetic/first", MapMin = Vector2.zero,
                    MapMax = new Vector2(20,20), SourceArchitectureMeshes = 2, SourceRawGeometryBytes = chunks[0].RawGeometryBytes + chunks[1].RawGeometryBytes },
                    new RoaWorldMapPreparedRenderCatalog.Zone { Id = "z_10_07", Context = "synthetic/second", MapMin = new Vector2(20,0),
                    MapMax = new Vector2(40,20), SourceArchitectureMeshes = 1, SourceRawGeometryBytes = chunks[2].RawGeometryBytes } } };
            RoaWorldMapPreparedRenderCatalog.Validate(_document);
        }
        static IEnumerator Exercise()
        {
            Fixture(); var cache = New();
            cache.SetSelection(Array.Empty<string>(), new[] { _keys[0] });
            for (int i = 0; i < 3; i++) yield return null;
            Need(cache.AccountedBytes == 0 && cache.TotalBundleOpens == 0 && !cache.HasPendingWork, "Retained-only selection started a cold native load.");
            Row("retained-only-does-not-admit-cold-chunk", State(cache));

            cache.SetSelection(new[] { _keys[0], _keys[1] }, Array.Empty<string>()); yield return Ready(cache, _keys[0], _keys[1]);
            AssertInstance(cache, _keys[0]); AssertInstance(cache, _keys[1]);
            Need(cache.LiveCount == 2 && cache.SharedCount >= 1 && cache.IsSelectionReady && !cache.HasPendingWork,
                "Completed visible selection did not become quiescent/ready.");
            cache.TryGetInstance(_keys[0], out var first); cache.TryGetInstance(_keys[1], out var second);
            if (!_published) Need(first.GetComponentInChildren<MeshRenderer>().sharedMaterial == second.GetComponentInChildren<MeshRenderer>().sharedMaterial,
                "Shared material was duplicated between actual native chunk instances.");
            Row("native-exact-clone-transforms-attributes-shared-identity", State(cache));

            cache.SetSelection(new[] { _keys[1] }, Array.Empty<string>());
            yield return Until(() => cache.LiveCount == 1 && cache.RetiringCount == 0 && cache.PendingCount == 0, "Evicted native chunk failed to retire.");
            Need(first == null && cache.TryGetInstance(_keys[1], out _) && cache.SharedCount > 0,
                "Eviction retained an instance or unloaded a shared dependency still referenced by another chunk.");
            AssertInstance(cache, _keys[1]); Row("eviction-destroys-instance-keeps-live-shared-dependency", State(cache));

            cache.SetSelection(new[] { _keys[0], _keys[1] }, Array.Empty<string>()); yield return Ready(cache, _keys[0], _keys[1]);
            cache.SetSelection(new[] { _keys[2], _keys[0], _keys[1] }, Array.Empty<string>());
            yield return Ready(cache, _keys[2], _keys[0]);
            for (int i = 0; i < 3; i++) yield return null;
            Need(!cache.TryGetInstance(_keys[1], out _) && cache.TryGetIssue(_keys[1], out _) && !cache.IsSelectionReady,
                "Higher-priority visible chunk could not displace lower-priority visible geometry under actual pressure.");
            AssertInstance(cache, _keys[2]); AssertInstance(cache, _keys[0]); Row("byte-pressure-visible-priority-inversion-regression", State(cache));

            cache.TryGetInstance(_keys[0], out var oldInstance); long opens = cache.TotalBundleOpens;
            cache.Clear(); cache.SetSelection(new[] { _keys[0] }, Array.Empty<string>());
            Need(oldInstance == null && !cache.TryGetInstance(_keys[0], out _) && cache.AccountedBytes > 0,
                "Clear dropped native retirement reservations or retained a ready instance.");
            yield return Ready(cache, _keys[0]);
            Need(cache.TotalBundleOpens > opens, "Clearв†’immediate reopen did not perform a fresh native load.");
            AssertInstance(cache, _keys[0]); Row("clear-immediate-same-bundle-reopen-waits-native-retirement", State(cache));
            cache.Dispose(); yield return Drain(cache);

            // Cancel synchronously after actual file-request ownership, before its first completion update.
            var old = New(); old.SetSelection(new[] { _keys[0] }, Array.Empty<string>()); old.Pump();
            Need(old.InFlightStage == "bundle" && old.AccountedBytes > 0, "Could not observe an actual pending native bundle request.");
            long reservation = old.AccountedBytes; old.Dispose();
            var reopened = New(); reopened.SetSelection(new[] { _keys[0] }, Array.Empty<string>()); reopened.Pump();
            Need(old.AccountedBytes > 0 && reopened.TotalBundleOpens == 0 && RoaWorldMapPreparedRenderCache.GlobalAccountedBytes >= reservation,
                "A new cache bypassed the old cache's pending native bundle identity/retirement.");
            yield return Ready(reopened, _keys[0]); yield return Drain(old); AssertInstance(reopened, _keys[0]);
            Row("dispose-pending-file-new-cache-immediate-reopen-retains-old-reservation", State(reopened));
            reopened.Dispose(); yield return Drain(reopened);

            var assetOwner = New(); assetOwner.SetSelection(new[] { _keys[0] }, Array.Empty<string>());
            yield return Until(() => assetOwner.InFlightStage == "asset", "Could not observe a real native prefab asset request.");
            Need(assetOwner.AccountedBytes > 0, "Asset request has no retained reservation.");
            assetOwner.Dispose();
            // No further owner Pump: only the detached retirement driver/native callbacks can complete cleanup.
            yield return Drain(assetOwner);
            Need(assetOwner.TotalInstantiations == 0, "Cancelled asset callback instantiated stale geometry after owner disposal.");
            Row("dispose-pending-asset-late-callback-drains-without-instantiation", State(assetOwner));

            var selected = _document.Chunks.First(value => value.Key == _keys[0]);
            long minimum = selected.NativeReservationBytes + _document.Shared.Where(value => selected.SharedKeys.Contains(value.Key)).Sum(value => value.NativeReservationBytes);
            var tooSmall = New(budget: minimum - 1); tooSmall.SetSelection(new[] { _keys[0] }, Array.Empty<string>()); tooSmall.Pump();
            Need(tooSmall.TryGetIssue(_keys[0], out string reason) && reason.StartsWith("blocked:", StringComparison.Ordinal)
                && tooSmall.AccountedBytes == 0 && tooSmall.TotalBundleOpens == 0 && !tooSmall.HasPendingWork && !tooSmall.IsSelectionReady,
                "An impossible chunk/dependency admission was reported ready, spun a fake pending load or started IO.");
            Row("impossible-budget-explicit-blocked-no-io", new JObject { ["issue"] = reason, ["state"] = State(tooSmall) }); tooSmall.Dispose();

            var bad = RoaWorldMapPreparedRenderCatalog.Clone(_document); var altered = bad.Chunks.First(value => value.Key == _keys[0]);
            altered.Bundle.Crc = altered.Bundle.Crc == 1 ? 2u : 1u;
            var rejected = New(bad); rejected.SetSelection(new[] { _keys[0] }, Array.Empty<string>());
            yield return Until(() => rejected.TryGetIssue(_keys[0], out string issue) && issue.StartsWith("failed:", StringComparison.Ordinal),
                "Actual wrong-CRC bundle did not fail closed.");
            yield return Drain(rejected);
            Need(rejected.TotalInstantiations == 0 && !rejected.TryGetInstance(_keys[0], out _), "Wrong-CRC native bundle produced an instance.");
            Row("actual-native-wrong-crc-failure-drains-shared-and-chunk-reservations", State(rejected)); rejected.Dispose();

            var cancelledFailure = New(bad); cancelledFailure.SetSelection(new[] { _keys[0] }, Array.Empty<string>());
            int dependencyCount = selected.SharedKeys.Length;
            yield return Until(() => cancelledFailure.InFlightStage == "bundle" && cancelledFailure.TotalBundleOpens >= dependencyCount,
                "Could not observe the actual pending wrong-CRC chunk request before its failure callback.");
            cancelledFailure.Clear(); yield return Drain(cancelledFailure);
            Need(cancelledFailure.IssueCount == 0, "A cancelled failing native callback poisoned a future same-key admission.");
            cancelledFailure.Configure(_document, _parent.transform, _bundleRoot, _budget);
            cancelledFailure.SetSelection(new[] { _keys[0] }, Array.Empty<string>()); yield return Ready(cancelledFailure, _keys[0]);
            AssertInstance(cancelledFailure, _keys[0]);
            Row("cancelled-native-error-does-not-poison-same-key-reconfigure", State(cancelledFailure));
            cancelledFailure.Dispose(); yield return Drain(cancelledFailure);

            yield return HttpCancellation();

            var mutation = RoaWorldMapPreparedRenderCatalog.Clone(_document); var frozen = New(mutation);
            mutation.Chunks.First(value => value.Key == _keys[0]).AssetName = "assets/missing.prefab";
            mutation.Shared[0].File = "mutated.bundle";
            frozen.SetSelection(new[] { _keys[0] }, Array.Empty<string>()); yield return Ready(frozen, _keys[0]); AssertInstance(frozen, _keys[0]);
            Row("configured-metadata-frozen-against-caller-mutation-and-failure-recovery", State(frozen)); frozen.Dispose(); yield return Drain(frozen);
            _report["remaining"] = new JArray("Full production 197-zone publication and exact far/base geometry closure",
                "Actual WebGL HTTP, native heap/GPU peak and browser map open/reopen with all overlays and picking",
                "Player end-of-frame Destroy scheduling (this Editor native proof uses DestroyImmediate)",
                "Runtime full vertex/index float-bit identity is supplied by authoring proof, not this non-readable native metadata probe",
                "WebGL-specific browser delivery, codec/range rules and timeout/oversize/corrupt-response handling; the loopback HTTP case uses native Windows bundles");
        }
    }
}
#endif
