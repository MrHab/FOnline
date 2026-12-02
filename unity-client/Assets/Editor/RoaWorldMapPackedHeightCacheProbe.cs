#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Native bundle ownership proof. Does not publish a production catalog or open/save a scene.</summary>
    public static class RoaWorldMapPackedHeightCacheProbe
    {
        const string Key = "Roa.WorldMapPackedHeightCacheProbe";
        const string AssetParent = "Assets/Art/Kromka/PackedMapHeights";
        const string ReportRoot = "Logs/game-quality-goal";
        static readonly Stack<IEnumerator> Work = new Stack<IEnumerator>();
        static readonly BindingFlags Hidden = BindingFlags.Static | BindingFlags.NonPublic;
        static readonly FieldInfo PendingField = typeof(RoaWorldMapPackedHeightCache).GetField("_pending", Hidden);
        static JObject _report;
        static string _id, _assets, _bundles, _reportPath, _previousRoot;
        static double _deadline, _cleanupDeadline;
        static bool _running, _cleaning, _restoredCatalog, _reloadLocked;
        static int _initialReaders, _initialLeases;
        static Object[] _selection;
        static Object _activeSelection;
        static Scene _activeScene;
        static (Scene scene, bool dirty)[] _scenes;
        static readonly Dictionary<string, string> PreservedFiles = new Dictionary<string, string>();
        static readonly List<Mesh> OwnedMeshes = new List<Mesh>();
        static readonly List<IDisposable> OwnedResidentLeases = new List<IDisposable>();
        static RoaWorldMapPackedHeightCatalog.Entry[] _entries;
        static Expected[][] _expected;
        static readonly Vector2[] Points = { new Vector2(-3, -1), new Vector2(2, -1), new Vector2(0, 0),
            new Vector2(-4, -2), new Vector2(4, 2), new Vector2(-3.5f, -.5f), new Vector2(8, 8) };
        struct Expected { public bool Found; public int Bits; }
        static void Need(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
        static int Bits(float value) => BitConverter.SingleToInt32Bits(value);
        static string Hash(string path)
        {
            if (!File.Exists(path)) return null;
            using var sha = SHA256.Create(); using var input = File.OpenRead(path);
            return BitConverter.ToString(sha.ComputeHash(input)).Replace("-", "").ToLowerInvariant();
        }
        static void Write()
        {
            File.WriteAllText(_reportPath, _report.ToString() + "\n");
            File.WriteAllText(ReportRoot + "/world-map-packed-height-cache-probe-current.json", _report.ToString() + "\n");
        }
        static JObject State() => new JObject {
            ["entries"] = RoaWorldMapPackedHeightCache.Count, ["retainedBytes"] = RoaWorldMapPackedHeightCache.RetainedBytes,
            ["reservedBytes"] = RoaWorldMapPackedHeightCache.ReservedBytes, ["retiringBytes"] = RoaWorldMapPackedHeightCache.RetiringBytes,
            ["pendingLoads"] = RoaWorldMapPackedHeightCache.PendingLoads, ["pendingUnloads"] = RoaWorldMapPackedHeightCache.PendingUnloads,
            ["accountedBytes"] = RoaWorldMapPackedHeightCache.AccountedBytes, ["liveReaders"] = RoaWorldMapPackedHeightIndex.LiveReaders,
            ["activeBudgetBytes"] = RoaWorldMapPackedHeightCache.ActiveBudgetBytes, ["activeMaximumEntries"] = RoaWorldMapPackedHeightCache.ActiveMaximumEntries,
            ["residentOwners"] = RoaWorldMapPackedHeightCache.ResidentOwnerCount, ["residentReady"] = RoaWorldMapPackedHeightCache.IsPublicationReady,
            ["residentGeneration"] = RoaWorldMapPackedHeightCache.ResidentGeneration,
            ["residentRetirementPending"] = RoaWorldMapPackedHeightCache.IsResidentRetirementPending };
        static bool Drained => RoaWorldMapPackedHeightCache.Count == 0 && RoaWorldMapPackedHeightCache.AccountedBytes == 0
            && RoaWorldMapPackedHeightCache.PendingLoads == 0 && RoaWorldMapPackedHeightCache.PendingUnloads == 0
            && RoaWorldMapPackedHeightIndex.LiveReaders == _initialReaders;
        static void Bound()
        {
            Need(RoaWorldMapPackedHeightCache.Count <= RoaWorldMapPackedHeightCache.ActiveMaximumEntries
                && RoaWorldMapPackedHeightCache.AccountedBytes <= RoaWorldMapPackedHeightCache.ActiveBudgetBytes,
                "Packed cache exceeded its logical payload/count budget.");
            Need(RoaWorldMapMeshHeightIndex.LiveGeometryLeases == _initialLeases, "Packed cache acquired a source mesh lease.");
        }
        static void NoOtherProbe()
        {
            // Read literal SessionState keys without invoking other probe initializers.
            foreach (Type type in typeof(RoaWorldMapPackedHeightCacheProbe).Assembly.GetTypes())
            {
                if (type == typeof(RoaWorldMapPackedHeightCacheProbe) || type.Namespace != "RealmOfAshes.EditorTools") continue;
                foreach (var field in type.GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic))
                    if (field.IsLiteral && field.FieldType == typeof(string) && field.Name.EndsWith("Key", StringComparison.Ordinal))
                    {
                        var value = field.GetRawConstantValue() as string;
                        Need(string.IsNullOrEmpty(value) || !SessionState.GetBool(value, false), "Another session-owned editor probe is active: " + type.Name);
                    }
            }
            var stack = typeof(RoaWorldMapPackedHeightIndexProbe).GetField("Stack", Hidden)?.GetValue(null) as ICollection;
            Need(stack == null || stack.Count == 0, "The packed index reader probe is active.");
        }
        [MenuItem("Realm of Ashes/World map packed picking/Check native cache lifecycle (isolated)")]
        public static void Run()
        {
            Need(!AssetDatabase.IsAssetImportWorkerProcess() && !_running && !SessionState.GetBool(Key, false)
                && !EditorApplication.isPlayingOrWillChangePlaymode && !EditorApplication.isCompiling
                && !EditorApplication.isUpdating && !BuildPipeline.isBuildingPlayer, "Native packed cache proof requires idle Edit mode.");
            Need(RoaWorldMapPackedHeightCatalog.RuntimeTarget == "StandaloneWindows64", "This focused native fixture targets Windows Editor only.");
            Need(EditorUserBuildSettings.activeBuildTarget == BuildTarget.StandaloneWindows64,
                "Start this native fixture with -buildTarget Win64; do not switch platform during asynchronous ownership checks.");
            NoOtherProbe();
            Need(RoaWorldMapPackedHeightCache.Count == 0 && RoaWorldMapPackedHeightCache.AccountedBytes == 0
                && RoaWorldMapPackedHeightCache.PendingLoads == 0 && RoaWorldMapPackedHeightCache.PendingUnloads == 0
                && RoaWorldMapPackedHeightIndex.LiveReaders == 0 && RoaWorldMapPackedHeightCache.ResidentOwnerCount == 0
                && RoaWorldMapPackedHeightCache.ActiveBudgetBytes == RoaWorldMapPackedHeightCache.BudgetBytes,
                "Do not replace another owner's live packed cache or resident policy.");
            _id = Guid.NewGuid().ToString("N"); _assets = AssetParent + "/Probe_" + _id;
            _bundles = Path.GetFullPath("Library/PackedHeightCacheProbe_" + _id);
            Directory.CreateDirectory(ReportRoot + "/packed-height-cache-probe-" + _id);
            _reportPath = ReportRoot + "/packed-height-cache-probe-" + _id + "/report.json";
            _previousRoot = RoaWorldMapPackedHeightCache.BundleRootForProbe;
            _initialReaders = RoaWorldMapPackedHeightIndex.LiveReaders; _initialLeases = RoaWorldMapMeshHeightIndex.LiveGeometryLeases;
            _activeScene = SceneManager.GetActiveScene(); _selection = Selection.objects; _activeSelection = Selection.activeObject;
            _scenes = Enumerable.Range(0, SceneManager.sceneCount).Select(i => SceneManager.GetSceneAt(i)).Select(scene => (scene, scene.isDirty)).ToArray();
            PreservedFiles.Clear();
            foreach (string path in new[] { RoaWorldMapPackedHeightCatalog.CatalogAssetPath, RoaWorldMapHeightCatalog.CatalogAssetPath,
                "Assets/Art/Kromka/PackedMapHeights/publication.json", "Assets/Scenes/Kromka/KromkaGlobalMap.unity" }) PreservedFiles.Add(path, Hash(path));
            _report = new JObject { ["status"] = "RUNNING", ["runId"] = _id, ["startedUtc"] = DateTime.UtcNow.ToString("o"),
                ["scope"] = "Synthetic exact height data through actual native AssetBundle IO and cache callbacks; production component routing is excluded",
                ["target"] = "StandaloneWindows64", ["cases"] = new JArray(), ["expectedSourceDestroyedBeforeCacheLoad"] = true,
                ["webGlHttpVerified"] = false, ["productionSceneOrComponentIntegrationVerified"] = false,
                ["largePayloadBudgetEvictionVerified"] = false, ["nativeWasmOrGpuMemoryCapVerified"] = false,
                ["residentPolicyNativeVerified"] = false, ["actualFullPublicationPayloadVerified"] = false,
                ["sceneFilesSaved"] = false, ["productionCatalogPublished"] = false };
            _running = true; _cleaning = _restoredCatalog = false; SessionState.SetBool(Key, true);
            EditorApplication.LockReloadAssemblies(); _reloadLocked = true;
            _deadline = EditorApplication.timeSinceStartup + 240; Work.Push(Exercise()); Write();
            EditorApplication.update += Tick; AssemblyReloadEvents.beforeAssemblyReload += Reload;
            EditorApplication.quitting += Quitting; EditorApplication.playModeStateChanged += Play;
        }
        static void Row(string name, JObject detail = null)
        {
            var row = detail ?? new JObject(); row["case"] = name; row["outcome"] = "PASS"; row["state"] = State();
            ((JArray)_report["cases"]).Add(row); Write();
        }
        static void Reload() => BeginCleanup("ABORTED", "Assembly reload requested; do not infer completed native cleanup.");
        static void Quitting() => BeginCleanup("ABORTED", "Editor shutdown requested; native cleanup may remain incomplete.");
        static void Play(PlayModeStateChange state) { if (state == PlayModeStateChange.ExitingEditMode) BeginCleanup("ABORTED", "Play requested."); }
        static void BeginCleanup(string status, string error = null)
        {
            if (!_running || _cleaning) return;
            _cleaning = true; _report["status"] = status; if (error != null) _report["error"] = error;
            while (Work.Count > 0) { try { (Work.Pop() as IDisposable)?.Dispose(); } catch (Exception problem) { _report["iteratorDisposeError"] = problem.ToString(); } }
            foreach (var lease in OwnedResidentLeases) lease.Dispose(); OwnedResidentLeases.Clear();
            RoaWorldMapPackedHeightCache.Clear(); _cleanupDeadline = EditorApplication.timeSinceStartup + 30; Write();
        }
        static void Tick()
        {
            if (_cleaning) { CleanupTick(); return; }
            try
            {
                Need(EditorApplication.timeSinceStartup < _deadline, "Native packed cache proof exceeded its deadline."); Bound();
                int burst = 0;
                while (Work.Count > 0)
                {
                    Need(++burst < 10000, "Unbounded probe iterator work."); var work = Work.Peek();
                    if (!work.MoveNext()) { Work.Pop(); (work as IDisposable)?.Dispose(); continue; }
                    if (work.Current is IEnumerator child) { Work.Push(child); Need(Work.Count < 16, "Recursive probe iterator."); continue; }
                    Need(work.Current == null, "Probe waits must be explicit native callback polling."); return;
                }
                BeginCleanup("PASS");
            }
            catch (Exception error) { BeginCleanup("FAIL", error.ToString()); Debug.LogException(error); }
        }
        static void CleanupTick()
        {
            try
            {
                if (!Drained)
                {
                    Need(EditorApplication.timeSinceStartup < _cleanupDeadline, "Native callbacks did not drain during cleanup."); return;
                }
                var ownedNames = new HashSet<string>((_entries ?? Array.Empty<RoaWorldMapPackedHeightCatalog.Entry>())
                    .Where(entry => entry != null).Select(entry => entry.BundleFile), StringComparer.Ordinal);
                string[] loadedOwnedBundles = AssetBundle.GetAllLoadedAssetBundles()
                    .Where(bundle => bundle != null && ownedNames.Contains(bundle.name)).Select(bundle => bundle.name).ToArray();
                Need(loadedOwnedBundles.Length == 0, "Unity still retains an owned fixture bundle after the cache reports drained.");
                if (!_restoredCatalog)
                {
                    _restoredCatalog = true; RoaWorldMapPackedHeightCatalog.Reload();
                    RoaWorldMapPackedHeightCache.BundleRootForProbe = _previousRoot;
                }
                foreach (var mesh in OwnedMeshes) if (mesh != null) Object.DestroyImmediate(mesh); OwnedMeshes.Clear();
                Need(Path.GetFullPath(_assets) == Path.GetFullPath(AssetParent + "/Probe_" + _id), "Unsafe fixture asset cleanup path.");
                if (AssetDatabase.IsValidFolder(_assets)) Need(AssetDatabase.DeleteAsset(_assets), "Owned fixture assets were not deleted.");
                Need(Path.GetFullPath(_bundles) == Path.GetFullPath("Library/PackedHeightCacheProbe_" + _id), "Unsafe bundle cleanup path.");
                if (Directory.Exists(_bundles))
                {
                    Need(!Directory.EnumerateDirectories(_bundles).Any(), "Unexpected nested bundle fixture directory; retain it for inspection.");
                    foreach (string file in Directory.EnumerateFiles(_bundles)) File.Delete(file);
                    Directory.Delete(_bundles, false);
                }
                Selection.objects = _selection; Selection.activeObject = _activeSelection;
                bool scenes = SceneManager.GetActiveScene() == _activeScene && SceneManager.sceneCount == _scenes.Length
                    && _scenes.All(before => before.scene.IsValid() && before.scene.isLoaded && before.scene.isDirty == before.dirty);
                bool preserved = PreservedFiles.All(before => Hash(before.Key) == before.Value);
                _report["cleanup"] = new JObject { ["state"] = State(), ["fixtureAssetsRemoved"] = !Directory.Exists(_assets),
                    ["fixtureBundlesRemoved"] = !Directory.Exists(_bundles), ["productionFilesUnchanged"] = preserved,
                    ["sceneAndDirtyStateUnchanged"] = scenes, ["catalogOverrideReset"] = true,
                    ["actualLoadedOwnedBundleNames"] = JArray.FromObject(loadedOwnedBundles),
                    ["nativeGeometryLeasesRestored"] = RoaWorldMapMeshHeightIndex.LiveGeometryLeases == _initialLeases };
                Need(scenes && preserved && Drained && RoaWorldMapMeshHeightIndex.LiveGeometryLeases == _initialLeases
                    && RoaWorldMapPackedHeightCache.ResidentOwnerCount == 0
                    && RoaWorldMapPackedHeightCache.ActiveBudgetBytes == RoaWorldMapPackedHeightCache.BudgetBytes
                    && RoaWorldMapPackedHeightCache.ActiveMaximumEntries == RoaWorldMapPackedHeightCache.MaximumEntries,
                    "Probe failed to restore its ownership/default-policy boundary.");
                Finish();
            }
            catch (Exception error) { _report["status"] = "FAIL"; _report["cleanupError"] = error.ToString(); _report["cleanupState"] = State(); Finish(); Debug.LogException(error); }
        }
        static void Finish()
        {
            _report["finishedUtc"] = DateTime.UtcNow.ToString("o"); Write(); _running = false; SessionState.SetBool(Key, false);
            EditorApplication.update -= Tick; AssemblyReloadEvents.beforeAssemblyReload -= Reload;
            EditorApplication.quitting -= Quitting; EditorApplication.playModeStateChanged -= Play;
            bool passed = (string)_report["status"] == "PASS";
            Debug.Log("[PACKED MAP CACHE PROBE] " + _report["status"] + ": " + Path.GetFullPath(_reportPath));
            if (_reloadLocked) { _reloadLocked = false; EditorApplication.UnlockReloadAssemblies(); }
            if (Application.isBatchMode) EditorApplication.Exit(passed ? 0 : 1);
        }
        static Mesh Source(int number)
        {
            float y = number + .125f;
            var mesh = new Mesh { name = "OwnedPackedCacheSource_" + number, hideFlags = HideFlags.DontSave };
            mesh.vertices = new[] { new Vector3(-4,y,-2), new Vector3(-1,y+1,-2), new Vector3(-4,y+2,2),
                new Vector3(1,y,-2), new Vector3(4,y+2,-2), new Vector3(4,y+1,2),
                new Vector3(-4,y+3,-2), new Vector3(-1,y+4,-2), new Vector3(-4,y+5,2) };
            mesh.triangles = new[] { 0,1,2, 3,4,5, 6,7,8 }; mesh.RecalculateBounds(); return mesh;
        }
        static void Fixture()
        {
            Need(PendingField != null, "Packed pending ownership field is unavailable.");
            if (!AssetDatabase.IsValidFolder(AssetParent))
            {
                string current = "Assets";
                foreach (string part in AssetParent.Split('/').Skip(1)) { string next = current + "/" + part; if (!AssetDatabase.IsValidFolder(next)) AssetDatabase.CreateFolder(current, part); current = next; }
            }
            Need(!AssetDatabase.IsValidFolder(_assets) && !Directory.Exists(_assets) && !Directory.Exists(_bundles), "Fresh probe fixture paths already exist.");
            Need(!string.IsNullOrEmpty(AssetDatabase.CreateFolder(AssetParent, "Probe_" + _id)), "Could not create isolated fixture assets.");
            Directory.CreateDirectory(_bundles); var builds = new List<AssetBundleBuild>();
            _entries = new RoaWorldMapPackedHeightCatalog.Entry[9]; _expected = new Expected[9][];
            for (int i = 0; i < _entries.Length; i++)
            {
                Mesh source = Source(i); TextAsset v4 = null;
                try
                {
                    var index = RoaWorldMapMeshHeightIndexBaker.Bake(source); v4 = new TextAsset(new ReadOnlySpan<byte>(index.Bytes));
                    var payload = RoaWorldMapPackedHeightIndexBaker.Bake(source, v4, index.GeometryFingerprint);
                    _expected[i] = new Expected[Points.Length];
                    using (var oracle = RoaWorldMapMeshHeightIndex.Open(source, v4, index.GeometryFingerprint))
                        for (int at = 0; at < Points.Length; at++)
                        { bool hit = oracle.TryHeight(Points[at].x, Points[at].y, out float height); _expected[i][at] = new Expected { Found = hit, Bits = Bits(height) }; }
                    Need(_expected[i].Any(value => value.Found) && _expected[i].Any(value => !value.Found), "Synthetic oracle must include hits and real holes.");
                    var renderOnly = Object.Instantiate(source); renderOnly.UploadMeshData(true); OwnedMeshes.Add(renderOnly);
                    Need(!renderOnly.isReadable && renderOnly.vertexCount == source.vertexCount && renderOnly.bounds == source.bounds, "Non-readable fixture clone changed metadata.");
                    string asset = _assets + "/height_" + i + ".bytes", bundle = "probe_" + _id + "_" + i + ".bundle";
                    File.WriteAllBytes(asset, payload.Bytes); AssetDatabase.ImportAsset(asset, ImportAssetOptions.ForceSynchronousImport);
                    Bounds bounds = source.bounds;
                    _entries[i] = new RoaWorldMapPackedHeightCatalog.Entry { Context = "native-cache-probe/" + _id + "/" + i,
                        GeometryFingerprint = payload.GeometryFingerprint, PayloadFingerprint = payload.PayloadFingerprint,
                        BundleFile = bundle, AssetName = asset.ToLowerInvariant(), IndexBytes = payload.Bytes.LongLength,
                        Bounds = new[] { bounds.center.x,bounds.center.y,bounds.center.z,bounds.extents.x,bounds.extents.y,bounds.extents.z },
                        VertexCount = source.vertexCount, TriangleCount = 3, SubMeshCount = source.subMeshCount };
                    builds.Add(new AssetBundleBuild { assetBundleName = bundle, assetNames = new[] { asset } });
                }
                finally { if (v4 != null) Object.DestroyImmediate(v4); Object.DestroyImmediate(source); }
                Need(source == null, "Owned source Mesh remained alive before cache loading.");
            }
            var manifest = BuildPipeline.BuildAssetBundles(_bundles, builds.ToArray(),
                BuildAssetBundleOptions.ChunkBasedCompression | BuildAssetBundleOptions.StrictMode, BuildTarget.StandaloneWindows64);
            Need(manifest != null, "Native fixture bundle build failed.");
            foreach (var entry in _entries)
            {
                Need(manifest.GetAllDependencies(entry.BundleFile).Length == 0, "Fixture bundle unexpectedly depends on another bundle.");
                Need(BuildPipeline.GetCRCForAssetBundle(_bundles + "/" + entry.BundleFile, out uint crc), "Fixture bundle CRC missing."); entry.Crc = crc;
            }
            var document = new RoaWorldMapPackedHeightCatalog.Document { Target = "StandaloneWindows64", SourceSceneFingerprint = new string('a',64),
                HeightCatalogSHA256 = new string('b',64), ProducerFingerprint = new string('c',64), Entries = _entries };
            RoaWorldMapPackedHeightCatalog.InstallForProbe(document); RoaWorldMapPackedHeightCache.BundleRootForProbe = _bundles;
            Row("native-fixture-built-source-destroyed", new JObject { ["bundleCount"] = _entries.Length,
                ["unreadableRenderClones"] = OwnedMeshes.Count, ["expectedSamples"] = Points.Length * _entries.Length });
        }
        static IEnumerator Drain()
        {
            double end = EditorApplication.timeSinceStartup + 20;
            while (!Drained) { Bound(); Need(EditorApplication.timeSinceStartup < end, "Native cache did not drain."); yield return null; }
        }
        static IEnumerator Sample(int number)
        {
            for (int i = 0; i < Points.Length; i++)
            {
                var result = new RoaWorldMapHeightCache.HeightSample();
                yield return RoaWorldMapPackedHeightCache.SampleHeight(_entries[number], Points[i].x, Points[i].y, result);
                var wanted = _expected[number][i];
                Need(!result.Cancelled && result.Found == wanted.Found && Bits(result.Height) == wanted.Bits,
                    "Native packed found/Float32 parity failed for fixture " + number + " sample " + i);
                Bound();
            }
        }
        static object Pending() => PendingField.GetValue(null);
        static T Field<T>(object target, string name) where T : class => target?.GetType().GetField(name, BindingFlags.Public | BindingFlags.Instance)?.GetValue(target) as T;
        static IEnumerator StartPending(RoaWorldMapPackedHeightCatalog.Entry entry)
        {
            var routine = RoaWorldMapPackedHeightCache.Prefetch(entry);
            Need(routine.MoveNext() && Pending() != null && RoaWorldMapPackedHeightCache.ReservedBytes > 0, "Native prefetch did not expose real pending ownership.");
            return routine;
        }
        static IEnumerator Cancellation(bool duringAsset)
        {
            RoaWorldMapPackedHeightCache.Clear(); yield return Drain(); long opened = RoaWorldMapPackedHeightCache.OpenCount;
            var routine = StartPending(_entries[0]); object pending = Pending();
            var request = Field<AssetBundleCreateRequest>(pending, "FileRequest"); Need(request != null, "Expected native FileRequest, not a mocked or HTTP request.");
            bool observed = false; string callbackFailure = null; bool assetDone = false;
            if (duringAsset)
            {
                // Registered after the product's callback: it has started its real
                // LoadAssetAsync, and its completion has not yet admitted a reader.
                request.completed += _ => {
                    try
                    {
                        var asset = Field<AssetBundleRequest>(pending, "AssetRequest");
                        Need(ReferenceEquals(Pending(), pending) && asset != null, "Real AssetRequest phase was not observed.");
                        assetDone = asset.isDone; observed = true; RoaWorldMapPackedHeightCache.Clear();
                    }
                    catch (Exception error) { callbackFailure = error.ToString(); RoaWorldMapPackedHeightCache.Clear(); }
                };
                double end = EditorApplication.timeSinceStartup + 20;
                while (!observed && callbackFailure == null) { Need(EditorApplication.timeSinceStartup < end, "AssetRequest phase callback timed out."); yield return null; }
                Need(callbackFailure == null && observed, callbackFailure ?? "AssetRequest phase was not exercised.");
            }
            else { observed = true; RoaWorldMapPackedHeightCache.Clear(); }
            (routine as IDisposable)?.Dispose(); yield return Drain();
            Need(RoaWorldMapPackedHeightCache.OpenCount == opened, "Cancelled native load admitted a late reader.");
            Row(duringAsset ? "clear-during-real-asset-request" : "clear-during-real-file-request",
                new JObject { ["pendingPhaseObserved"] = observed, ["assetRequestNativeDoneAtClear"] = duringAsset ? (JToken)assetDone : JValue.CreateNull(), ["lateReadersAdmitted"] = 0 });
        }
        static RoaWorldMapPackedHeightCatalog.Entry Copy(RoaWorldMapPackedHeightCatalog.Entry entry) =>
            JsonUtility.FromJson<RoaWorldMapPackedHeightCatalog.Entry>(JsonUtility.ToJson(entry));
        static IDisposable Retain(RoaWorldMapPackedHeightCatalog.Entry[] entries)
        {
            var lease = RoaWorldMapPackedHeightCache.RetainPublication(entries); OwnedResidentLeases.Add(lease); return lease;
        }
        static RoaWorldMapPackedHeightCatalog.Entry[] PolicyEntries(int count, long? reservation = null)
        {
            return Enumerable.Range(0, count).Select(i => {
                var entry = Copy(_entries[0]); entry.Context = "resident-policy/" + i;
                entry.BundleFile = "resident_policy_" + i + ".bundle";
                if (reservation.HasValue) entry.IndexBytes = reservation.Value - entry.SubMeshCount * 24L - 512;
                return entry;
            }).ToArray();
        }
        static void RejectPolicy(string name, RoaWorldMapPackedHeightCatalog.Entry[] entries)
        {
            JObject before = State(); long opened = RoaWorldMapPackedHeightCache.OpenCount; bool rejected = false;
            try { using var unexpected = RoaWorldMapPackedHeightCache.RetainPublication(entries); }
            catch (InvalidOperationException) { rejected = true; }
            Need(rejected && JToken.DeepEquals(before, State()) && RoaWorldMapPackedHeightCache.OpenCount == opened,
                "Resident policy accepted invalid metadata or mutated live ownership: " + name);
            Row(name);
        }
        static IEnumerator ImmediateClearReload(bool resident)
        {
            yield return Sample(0);
            long opened = RoaWorldMapPackedHeightCache.OpenCount;
            long budget = RoaWorldMapPackedHeightCache.ActiveBudgetBytes;
            int owners = RoaWorldMapPackedHeightCache.ResidentOwnerCount;
            int generation = RoaWorldMapPackedHeightCache.ResidentGeneration;
            RoaWorldMapPackedHeightCache.Clear();
            int unloads = RoaWorldMapPackedHeightCache.PendingUnloads;
            long retiring = RoaWorldMapPackedHeightCache.RetiringBytes;
            Need(unloads > 0 && retiring > 0 && RoaWorldMapPackedHeightCache.Count == 0
                && !RoaWorldMapPackedHeightCache.IsPublicationReady
                && RoaWorldMapPackedHeightCache.ResidentGeneration != generation
                && RoaWorldMapPackedHeightCache.ResidentOwnerCount == owners,
                "Immediate reload fixture did not expose actual native retirement with preserved policy ownership.");
            var routine = RoaWorldMapPackedHeightCache.Prefetch(_entries[0]);
            try
            {
                Need(routine.MoveNext() && RoaWorldMapPackedHeightCache.PendingLoads == 0
                    && RoaWorldMapPackedHeightCache.OpenCount == opened
                    && RoaWorldMapPackedHeightCache.RetiringBytes == retiring,
                    "Immediate Prefetch admitted native IO before the prior UnloadAsync callback.");
                // No Drain: the actual product coroutine must own its wait and
                // resume the exact same bundle once Unity finishes retiring it.
                yield return routine;
            }
            finally { (routine as IDisposable)?.Dispose(); }
            Need(RoaWorldMapPackedHeightCache.PendingUnloads == 0
                && RoaWorldMapPackedHeightCache.OpenCount == opened + 1
                && RoaWorldMapPackedHeightCache.ActiveBudgetBytes == budget
                && RoaWorldMapPackedHeightCache.ResidentOwnerCount == owners
                && string.IsNullOrEmpty(RoaWorldMapPackedHeightCache.LastIssue),
                "Immediate native reload did not finish once under the unchanged policy.");
            yield return Sample(0);
            Row(resident ? "resident-clear-immediate-prefetch-waits-native-retirement-no-explicit-drain"
                : "default-clear-immediate-prefetch-waits-native-retirement-no-explicit-drain",
                new JObject { ["observedPendingUnloadsBeforePrefetch"] = unloads, ["observedRetiringBytes"] = retiring,
                    ["newLoadsBeforeUnloadCallback"] = 0, ["sameBundleReopens"] = 1, ["explicitDrainBeforeReload"] = false });
        }
        static IEnumerator ResidentPolicy()
        {
            RejectPolicy("resident-reject-over224MiB-before-IO", PolicyEntries(8, 32L * 1024 * 1024));
            RejectPolicy("resident-reject-over256-entries-before-IO", PolicyEntries(257));
            var duplicates = new[] { Copy(_entries[0]), Copy(_entries[0]) }; duplicates[1].Context += "/duplicate";
            RejectPolicy("resident-reject-duplicate-payload-before-IO", duplicates);
            // Metadata boundary only: no large byte buffers or fake native IO.
            var boundary = Retain(PolicyEntries(4, 56L * 1024 * 1024));
            Need(RoaWorldMapPackedHeightCache.ActiveBudgetBytes == 224L * 1024 * 1024
                && RoaWorldMapPackedHeightCache.ResidentOwnerCount == 1 && !RoaWorldMapPackedHeightCache.IsPublicationReady
                && RoaWorldMapPackedHeightCache.Count == 0, "Exactly224MiB metadata did not enter the fixed policy without IO.");
            boundary.Dispose(); yield return Drain();
            Need(RoaWorldMapPackedHeightCache.ActiveBudgetBytes == RoaWorldMapPackedHeightCache.BudgetBytes,
                "Unused resident metadata lease did not restore default policy.");
            Row("resident-exact224MiB-metadata-boundary-no-payload-loaded");

            var supplied = _entries.Select(Copy).ToArray(); int generation = RoaWorldMapPackedHeightCache.ResidentGeneration;
            var first = Retain(supplied);
            Need(RoaWorldMapPackedHeightCache.ActiveBudgetBytes == RoaWorldMapPackedHeightCache.ResidentBudgetBytes
                && RoaWorldMapPackedHeightCache.ActiveMaximumEntries == RoaWorldMapPackedHeightCache.ResidentMaximumEntries
                && RoaWorldMapPackedHeightCache.ResidentGeneration != generation && !RoaWorldMapPackedHeightCache.IsPublicationReady,
                "Resident publication did not start cold in its fixed policy.");
            supplied[0].Bounds[0] += .125f; // The caller cannot mutate the cache's frozen identity.
            var second = Retain(_entries.Reverse().Select(Copy).ToArray());
            generation = RoaWorldMapPackedHeightCache.ResidentGeneration;
            Need(RoaWorldMapPackedHeightCache.ResidentOwnerCount == 2, "Identical publication did not refcount.");
            var other = _entries.Select(Copy).ToArray(); other[0].Context += "/different-publication";
            RejectPolicy("resident-refuses-different-publication-without-clear", other);
            for (int i = 0; i < _entries.Length; i++) yield return Sample(i);
            Need(RoaWorldMapPackedHeightCache.Count == 9 && RoaWorldMapPackedHeightCache.IsPublicationReady,
                "Resident policy did not retain all nine real native sources as hot.");
            for (int i = 0; i < _entries.Length; i++)
                Need(RoaWorldMapPackedHeightCache.TryQuery(_entries[i], Points[0].x, Points[0].y, out bool found, out float height)
                    && found == _expected[i][0].Found && Bits(height) == _expected[i][0].Bits, "Resident ready source was cold or inexact.");
            Need(!RoaWorldMapPackedHeightCache.TryQuery(supplied[0], -3, -1, out _, out _)
                && RoaWorldMapPackedHeightCache.IsPublicationReady, "Mutated caller metadata changed or poisoned the retained publication.");
            Need(RoaWorldMapPackedHeightCache.TryQuery(supplied[1], -3, -1, out _, out _), "Unchanged caller reference was not admitted.");
            string originalFile = supplied[1].BundleFile; supplied[1].BundleFile = "mutated_after_hot_query.bundle";
            Need(!RoaWorldMapPackedHeightCache.TryQuery(supplied[1], -3, -1, out _, out _), "Memoized caller identity ignored a changed bundle key.");
            supplied[1].BundleFile = originalFile;
            Need(RoaWorldMapPackedHeightCache.TryQuery(supplied[1], -3, -1, out bool restoredFound, out float restoredHeight)
                && restoredFound == _expected[1][0].Found && Bits(restoredHeight) == _expected[1][0].Bits,
                "Rejected key mutation poisoned the unchanged retained source.");
            var foreign = Copy(_entries[0]); foreign.BundleFile = "not_in_retained_publication.bundle";
            var refused = new RoaWorldMapHeightCache.HeightSample(); long opens = RoaWorldMapPackedHeightCache.OpenCount;
            yield return RoaWorldMapPackedHeightCache.SampleHeight(foreign, -3, -1, refused);
            Need(!refused.Found && !refused.Cancelled && RoaWorldMapPackedHeightCache.OpenCount == opens
                && RoaWorldMapPackedHeightCache.Count == 9 && RoaWorldMapPackedHeightCache.IsPublicationReady,
                "Foreign query evicted or reloaded retained native sources.");
            second.Dispose(); second.Dispose();
            Need(RoaWorldMapPackedHeightCache.ResidentOwnerCount == 1 && RoaWorldMapPackedHeightCache.IsPublicationReady
                && RoaWorldMapPackedHeightCache.ResidentGeneration == generation, "Nonfinal/double lease disposal cleared the resident publication.");
            Row("resident-nine-native-sources-hot-frozen-refcounted-and-pinned");

            yield return ImmediateClearReload(true);
            Need(!RoaWorldMapPackedHeightCache.IsPublicationReady && RoaWorldMapPackedHeightCache.ResidentOwnerCount == 1
                && RoaWorldMapPackedHeightCache.ResidentGeneration != generation
                && RoaWorldMapPackedHeightCache.ActiveBudgetBytes == RoaWorldMapPackedHeightCache.ResidentBudgetBytes,
                "Clear did not invalidate readiness while preserving its owner/policy.");
            for (int i = 0; i < _entries.Length; i++) yield return Sample(i);
            Need(RoaWorldMapPackedHeightCache.IsPublicationReady && RoaWorldMapPackedHeightCache.Count == 9,
                "Cleared retained publication could not become fully ready again.");
            first.Dispose();
            Need(RoaWorldMapPackedHeightCache.ResidentOwnerCount == 0 && !RoaWorldMapPackedHeightCache.IsPublicationReady,
                "Last resident lease did not invalidate ownership/readiness.");
            bool nativeRetirement = RoaWorldMapPackedHeightCache.PendingUnloads > 0;
            using (var waiting = RoaWorldMapPackedHeightCache.Prefetch(_entries[0]) as IDisposable)
            {
                var routine = (IEnumerator)waiting;
                if (nativeRetirement)
                    Need(routine.MoveNext() && RoaWorldMapPackedHeightCache.PendingLoads == 0
                        && RoaWorldMapPackedHeightCache.ActiveBudgetBytes == RoaWorldMapPackedHeightCache.ResidentBudgetBytes,
                        "Default load started or its cap shrank while resident native bytes were retiring.");
                yield return Drain();
                Need(RoaWorldMapPackedHeightCache.ActiveBudgetBytes == RoaWorldMapPackedHeightCache.BudgetBytes
                    && RoaWorldMapPackedHeightCache.ActiveMaximumEntries == RoaWorldMapPackedHeightCache.MaximumEntries,
                    "Native retirement did not restore default64MiB/max8 policy.");
                yield return routine;
            }
            yield return Sample(0); RoaWorldMapPackedHeightCache.Clear(); yield return Drain();
            Row("resident-clear-reload-last-release-drains-before-default-load",
                new JObject { ["nativeRetirementObserved"] = nativeRetirement, ["largeNativePayloadLoaded"] = false });

            // A file request exposes ownership synchronously before any editor
            // update. This proves the pending-reservation branch even if a
            // small loaded bundle happens to retire before the observation.
            var pendingOwner = Retain(_entries.Select(Copy).ToArray());
            var abandoned = StartPending(_entries[0]); long reservation = RoaWorldMapPackedHeightCache.ReservedBytes;
            pendingOwner.Dispose(); (abandoned as IDisposable)?.Dispose();
            Need(RoaWorldMapPackedHeightCache.ResidentOwnerCount == 0 && !RoaWorldMapPackedHeightCache.IsPublicationReady
                && RoaWorldMapPackedHeightCache.ReservedBytes == reservation && reservation > 0
                && RoaWorldMapPackedHeightCache.ActiveBudgetBytes == RoaWorldMapPackedHeightCache.ResidentBudgetBytes,
                "Last lease disposal dropped the native request reservation or prematurely restored the default cap.");
            var blockedDefault = RoaWorldMapPackedHeightCache.Prefetch(_entries[1]);
            try
            {
                Need(blockedDefault.MoveNext() && RoaWorldMapPackedHeightCache.PendingLoads == 1
                    && RoaWorldMapPackedHeightCache.ReservedBytes == reservation,
                    "Default load bypassed the retiring resident request.");
                yield return Drain();
                Need(RoaWorldMapPackedHeightCache.ActiveBudgetBytes == RoaWorldMapPackedHeightCache.BudgetBytes,
                    "Abandoned resident native request did not drain back to the default cap.");
                yield return blockedDefault;
            }
            finally { (blockedDefault as IDisposable)?.Dispose(); }
            yield return Sample(1); RoaWorldMapPackedHeightCache.Clear(); yield return Drain();
            Row("resident-last-release-pending-native-request-keeps-reservation-blocks-default-then-drains");
            _report["residentPolicyNativeVerified"] = true;
        }
        static IEnumerator Reject(string name, Action<RoaWorldMapPackedHeightCatalog.Entry> alter)
        {
            RoaWorldMapPackedHeightCache.Clear(); yield return Drain(); var entry = Copy(_entries[0]); alter(entry);
            long opened = RoaWorldMapPackedHeightCache.OpenCount; var result = new RoaWorldMapHeightCache.HeightSample();
            yield return RoaWorldMapPackedHeightCache.SampleHeight(entry, -3, -1, result); yield return Drain();
            Need(!result.Found && !result.Cancelled && RoaWorldMapPackedHeightCache.OpenCount == opened
                && !string.IsNullOrEmpty(RoaWorldMapPackedHeightCache.LastIssue), "Invalid native packed input did not fail closed: " + name);
            Row(name, new JObject { ["found"] = result.Found, ["cancelled"] = result.Cancelled, ["issue"] = RoaWorldMapPackedHeightCache.LastIssue });
        }
        static IEnumerator Exercise()
        {
            Fixture();
            yield return ResidentPolicy();
            Need(!RoaWorldMapPackedHeightCache.TryQuery(_entries[0], -3, -1, out bool coldFound, out float coldHeight)
                && !coldFound && Bits(coldHeight) == 0 && RoaWorldMapPackedHeightCache.PendingLoads == 0,
                "A cold query must not invent height or start synchronous IO."); Row("cold-query-no-approximation-or-sync-load");
            yield return ImmediateClearReload(false);
            for (int i = 0; i < _entries.Length; i++) yield return Sample(i);
            Need(RoaWorldMapPackedHeightCache.Count == 8, "Nine small native sources did not exercise the max8 LRU.");
            Need(!RoaWorldMapPackedHeightCache.TryQuery(_entries[0], -3, -1, out _, out _)
                && RoaWorldMapPackedHeightCache.TryQuery(_entries[8], -3, -1, out _, out _), "Native LRU retained or evicted the wrong source.");
            long opened = RoaWorldMapPackedHeightCache.OpenCount; yield return Sample(0);
            Need(RoaWorldMapPackedHeightCache.OpenCount == opened + 1, "Evicted exact source was not reopened once.");
            Row("nine-native-bundles-exact-samples-max8-eviction-reopen", new JObject { ["samples"] = 10 * Points.Length });
            yield return Cancellation(false); yield return Cancellation(true);
            var abandoned = StartPending(_entries[1]); (abandoned as IDisposable)?.Dispose();
            double end = EditorApplication.timeSinceStartup + 20;
            while (RoaWorldMapPackedHeightCache.PendingLoads != 0) { Need(EditorApplication.timeSinceStartup < end, "Abandoned iterator lost its native callback."); yield return null; }
            Need(RoaWorldMapPackedHeightCache.TryQuery(_entries[1], -3, -1, out bool found, out float height)
                && found == _expected[1][0].Found && Bits(height) == _expected[1][0].Bits,
                "Native callbacks stopped when the consumer iterator was abandoned.");
            RoaWorldMapPackedHeightCache.Clear(); yield return Drain(); Row("abandoned-iterator-callback-completion-and-clear");
            yield return Reject("wrong-asset-name", entry => entry.AssetName = _assets.ToLowerInvariant() + "/missing.bytes");
            yield return Reject("wrong-native-bundle-crc", entry => entry.Crc = entry.Crc == 1 ? 2u : 1u);
            yield return Reject("wrong-packed-length", entry => entry.IndexBytes += 4);
            yield return Reject("wrong-geometry-fingerprint", entry => entry.GeometryFingerprint = new string('f', 64));
            yield return Reject("wrong-payload-fingerprint", entry => entry.PayloadFingerprint = new string('e', 64));
            yield return Reject("wrong-exact-bounds", entry => entry.Bounds[0] += .125f);
            yield return Reject("wrong-submesh-count", entry => entry.SubMeshCount++);
            RoaWorldMapPackedHeightCache.Clear(); yield return Drain(); yield return Sample(0);
            Row("failure-clear-allows-fresh-exact-reload");
            _report["peakAccountedBytes"] = RoaWorldMapPackedHeightCache.PeakAccountedBytes;
            _report["remaining"] = new JArray("Actual WebGL HTTP/CRC path and player first-entry memory", "Production SectorAppearance/Exterior and scene clone integration",
                "Actual full214-source212MiB residency and browser allocation peak; small fixture only checks fixed224MiB policy and metadata limits",
                "Default64MiB byte-pressure eviction with large actual payloads", "HTTP timeout and network errors; this probe uses native file IO only");
        }
    }
}
#endif
