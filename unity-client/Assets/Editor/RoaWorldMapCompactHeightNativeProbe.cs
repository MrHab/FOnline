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
using Unity.Collections;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    // Focused native-IO complement to the already recorded all-214 format proof.
    // Builds only uniquely owned Win64 bundles; never switches target, publishes
    // a catalog, loads a source Mesh, opens a scene or reruns the V1 round trip.
    public static class RoaWorldMapCompactHeightNativeProbe
    {
        const string Key = "Roa.CompactHeightNativeProbe";
        const string ReceiptPath = "Assets/Art/Kromka/PackedMapHeights/publication.json";
        const string FormatPath = "Logs/game-quality-goal/compact-height-format-proof/828a2452a3fe48c0b27f9006640764dd/report.json";
        const string FormatSHA = "d135abfbb1e50a594a35b0b439834c5ed0d3fc102f1f4607715f8b608edd3576";
        const string Success = "PASS_V2_SELECTED_NATIVE_LIFECYCLE_ONLY";
        static readonly BindingFlags Hidden = BindingFlags.Static | BindingFlags.NonPublic;
        static readonly FieldInfo EntriesField = typeof(RoaWorldMapPackedHeightCache).GetField("Entries", Hidden);
        static readonly Stack<IEnumerator> Work = new Stack<IEnumerator>();
        static readonly Dictionary<string, string> Files = new Dictionary<string, string>(StringComparer.Ordinal);
        static readonly List<TextAsset> NativeAssets = new List<TextAsset>();
        static readonly List<Case> Cases = new List<Case>();
        static JObject _report;
        static string _id, _bundleRoot, _previousRoot;
        static bool _cleaning, _locked, _ownsCache;
        static double _deadline, _cleanupDeadline;
        static int _initialReaders, _initialLeases;
        static Scene _activeScene;
        static (Scene scene, bool loaded, bool dirty)[] _scenes;
        static Object[] _selection;
        static Object _activeSelection;
        static string[] _initialBundles;
        static IDisposable _resident;
        public static bool IsRunning { get; private set; }
        public static bool LastSucceeded { get; private set; }
        public static string CurrentReportPath { get; private set; }
        sealed class Case
        {
            public RoaWorldMapPackedHeightCatalog.Entry Published, Native;
            public string Path, SHA, Layout, Reason;
            public int Broad;
            public readonly List<Expected> Samples = new List<Expected>();
        }
        struct Expected
        {
            public Vector2 Point;
            public bool Found;
            public int HeightBits, Candidates, BoundsPassed, Planes;
        }
        static void Need(bool valid, string message) { if (!valid) throw new InvalidOperationException(message); }
        static string Hex(byte[] bytes) => BitConverter.ToString(bytes).Replace("-", "").ToLowerInvariant();
        static string Hash(byte[] bytes) { using var sha = SHA256.Create(); return Hex(sha.ComputeHash(bytes)); }
        static string HashFile(string path)
        { if (!File.Exists(path)) return null; using var sha = SHA256.Create(); using var stream = File.OpenRead(path); return Hex(sha.ComputeHash(stream)); }
        static string HashNative(NativeArray<byte> bytes)
        {
            using var sha = SHA256.Create(); var buffer = new byte[65536];
            for (int at = 0; at < bytes.Length;)
            {
                int count = Math.Min(buffer.Length, bytes.Length - at);
                NativeArray<byte>.Copy(bytes, at, buffer, 0, count); sha.TransformBlock(buffer, 0, count, buffer, 0); at += count;
            }
            sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0); return Hex(sha.Hash);
        }
        static void Bind(string path)
        {
            string sha = HashFile(path);
            if (Files.TryGetValue(path, out string old)) Need(old == sha, "Frozen native fixture input changed: " + path);
            else Files.Add(path, sha);
        }
        static JObject State() => new JObject {
            ["count"] = RoaWorldMapPackedHeightCache.Count, ["accountedBytes"] = RoaWorldMapPackedHeightCache.AccountedBytes,
            ["retainedBytes"] = RoaWorldMapPackedHeightCache.RetainedBytes, ["retiringBytes"] = RoaWorldMapPackedHeightCache.RetiringBytes,
            ["pendingLoads"] = RoaWorldMapPackedHeightCache.PendingLoads, ["pendingUnloads"] = RoaWorldMapPackedHeightCache.PendingUnloads,
            ["readers"] = RoaWorldMapPackedHeightIndex.LiveReaders, ["geometryLeases"] = RoaWorldMapMeshHeightIndex.LiveGeometryLeases,
            ["owners"] = RoaWorldMapPackedHeightCache.ResidentOwnerCount, ["ready"] = RoaWorldMapPackedHeightCache.IsPublicationReady,
            ["generation"] = RoaWorldMapPackedHeightCache.ResidentGeneration, ["budget"] = RoaWorldMapPackedHeightCache.ActiveBudgetBytes,
            ["maximumEntries"] = RoaWorldMapPackedHeightCache.ActiveMaximumEntries };
        static bool Drained => RoaWorldMapPackedHeightCache.Count == 0 && RoaWorldMapPackedHeightCache.AccountedBytes == 0
            && RoaWorldMapPackedHeightCache.PendingLoads == 0 && RoaWorldMapPackedHeightCache.PendingUnloads == 0
            && RoaWorldMapPackedHeightIndex.LiveReaders == _initialReaders;
        static void Bound()
        {
            Need(RoaWorldMapPackedHeightCache.PendingLoads <= 1
                && RoaWorldMapPackedHeightCache.Count <= RoaWorldMapPackedHeightCache.ActiveMaximumEntries
                && RoaWorldMapPackedHeightCache.AccountedBytes <= RoaWorldMapPackedHeightCache.ActiveBudgetBytes,
                "Native V2 cache ownership exceeded its fixed logical policy.");
            Need(RoaWorldMapMeshHeightIndex.LiveGeometryLeases == _initialLeases, "Native V2 IO acquired a source Mesh lease.");
        }
        static string[] LoadedBundleIds() => AssetBundle.GetAllLoadedAssetBundles().Where(b => b != null)
            .Select(b => b.GetEntityId().ToString()).OrderBy(s => s, StringComparer.Ordinal).ToArray();
        static void NoOtherProbe()
        {
            foreach (Type type in typeof(RoaWorldMapCompactHeightNativeProbe).Assembly.GetTypes())
            {
                if (type == typeof(RoaWorldMapCompactHeightNativeProbe) || type.Namespace != "RealmOfAshes.EditorTools") continue;
                foreach (var field in type.GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic))
                    if (field.IsLiteral && field.FieldType == typeof(string) && field.Name.EndsWith("Key", StringComparison.Ordinal))
                    {
                        string key = field.GetRawConstantValue() as string;
                        Need(string.IsNullOrEmpty(key) || !SessionState.GetBool(key, false), "Another owned Editor probe is active: " + type.Name);
                    }
            }
        }
        public static void Begin(string expectedCatalogSHA256, string expectedReceiptSHA256,
            string publicationReportPath, string expectedPublicationReportSHA256)
        {
            Need(!IsRunning && !SessionState.GetBool(Key, false) && !AssetDatabase.IsAssetImportWorkerProcess()
                && !EditorApplication.isPlayingOrWillChangePlaymode && !EditorApplication.isCompiling && !EditorApplication.isUpdating
                && !BuildPipeline.isBuildingPlayer, "Native V2 probe requires idle primary Edit mode.");
            Need(EditorUserBuildSettings.activeBuildTarget == BuildTarget.StandaloneWindows64
                && RoaWorldMapPackedHeightCatalog.RuntimeTarget == "StandaloneWindows64", "Start a separate owned Editor with -buildTarget Win64.");
            NoOtherProbe();
            Need(RoaWorldMapPackedHeightCache.Count == 0 && RoaWorldMapPackedHeightCache.AccountedBytes == 0
                && RoaWorldMapPackedHeightCache.PendingLoads == 0 && RoaWorldMapPackedHeightCache.PendingUnloads == 0
                && RoaWorldMapPackedHeightCache.ResidentOwnerCount == 0 && RoaWorldMapPackedHeightIndex.LiveReaders == 0
                && !RoaWorldMapPackedHeightCache.IsResidentRetirementPending
                && RoaWorldMapPackedHeightCache.ActiveBudgetBytes == RoaWorldMapPackedHeightCache.BudgetBytes,
                "Refusing to clear or replace another owner's cache.");
            _id = Guid.NewGuid().ToString("N"); _bundleRoot = Path.GetFullPath("Library/CompactHeightNativeProbe_" + _id);
            string dir = "Logs/game-quality-goal/compact-height-native-proof/" + _id; Directory.CreateDirectory(dir);
            CurrentReportPath = dir + "/report.json";
            _report = new JObject { ["status"] = "RUNNING", ["runId"] = _id, ["startedUtc"] = DateTime.UtcNow.ToString("o"),
                ["scope"] = "Two largest V2 payloads plus smallest representative of every other actual integer-width/grid layout; actual Win64 bundle/cache IO only",
                ["cases"] = new JArray(), ["selection"] = new JArray(), ["knownMathProof"] = FormatPath, ["knownMathProofSHA256"] = FormatSHA,
                ["sourceMeshLoads"] = 0, ["formatRoundTrips"] = 0, ["publicationWrites"] = 0, ["sceneSaves"] = 0,
                ["webGlBundlesLoaded"] = false, ["all214NativeIOVerified"] = false, ["webGlBrowserAccepted"] = false,
                ["totalWasmOrGpuMemoryBoundProved"] = false, ["nativeTarget"] = "StandaloneWindows64" };
            Cases.Clear(); Files.Clear(); NativeAssets.Clear(); Work.Clear(); _resident = null; _cleaning = false;
            _initialReaders = RoaWorldMapPackedHeightIndex.LiveReaders; _initialLeases = RoaWorldMapMeshHeightIndex.LiveGeometryLeases;
            _activeScene = SceneManager.GetActiveScene(); _scenes = Enumerable.Range(0, SceneManager.sceneCount)
                .Select(i => SceneManager.GetSceneAt(i)).Select(s => (s, s.isLoaded, s.isDirty)).ToArray();
            _selection = Selection.objects; _activeSelection = Selection.activeObject; _initialBundles = LoadedBundleIds();
            _previousRoot = RoaWorldMapPackedHeightCache.BundleRootForProbe; _ownsCache = true;
            IsRunning = true; LastSucceeded = false; SessionState.SetBool(Key, true);
            EditorApplication.LockReloadAssemblies(); _locked = true; _deadline = EditorApplication.timeSinceStartup + 300;
            Work.Push(Exercise(expectedCatalogSHA256, expectedReceiptSHA256, publicationReportPath, expectedPublicationReportSHA256)); Write();
            EditorApplication.update += Tick; EditorApplication.quitting += Quit; AssemblyReloadEvents.beforeAssemblyReload += Reload;
            EditorApplication.playModeStateChanged += Play;
        }
        static void Write() => File.WriteAllText(CurrentReportPath, _report.ToString() + "\n");
        static void Row(string name, JObject row = null)
        { row ??= new JObject(); row["case"] = name; row["state"] = State(); row["outcome"] = "PASS"; ((JArray)_report["cases"]).Add(row); Write(); }
        static void Quit() => Cleanup("ABORTED", "Editor quitting; incomplete native drain must not be accepted.");
        static void Reload() => Cleanup("ABORTED", "Assembly reload requested.");
        static void Play(PlayModeStateChange state) { if (state == PlayModeStateChange.ExitingEditMode) Cleanup("ABORTED", "Play mode requested."); }
        static void Cleanup(string status, string error = null)
        {
            if (!IsRunning || _cleaning) return; _cleaning = true; _report["status"] = status;
            if (error != null) _report["error"] = error;
            while (Work.Count != 0) try { (Work.Pop() as IDisposable)?.Dispose(); } catch (Exception e) { _report["iteratorCleanupError"] = e.ToString(); }
            _resident?.Dispose(); _resident = null;
            if (_ownsCache) RoaWorldMapPackedHeightCache.Clear(); _cleanupDeadline = EditorApplication.timeSinceStartup + 30; Write();
        }
        static void Tick()
        {
            if (_cleaning) { CleanupTick(); return; }
            try
            {
                Need(EditorApplication.timeSinceStartup < _deadline, "Native V2 probe exceeded its bounded deadline."); Bound();
                int burst = 0;
                while (Work.Count != 0)
                {
                    Need(++burst < 10000, "Unbounded native probe work."); var work = Work.Peek();
                    if (!work.MoveNext()) { Work.Pop(); (work as IDisposable)?.Dispose(); continue; }
                    if (work.Current is IEnumerator child) { Work.Push(child); Need(Work.Count < 16, "Recursive native probe work."); continue; }
                    Need(work.Current == null, "Unsupported native probe wait."); return;
                }
                Cleanup(Success);
            }
            catch (Exception error) { Cleanup("FAIL", error.ToString()); Debug.LogException(error); }
        }
        static IEnumerator Drain()
        {
            double deadline = EditorApplication.timeSinceStartup + 30;
            while (!Drained) { Need(EditorApplication.timeSinceStartup < deadline, "Native V2 callbacks did not drain."); Bound(); yield return null; }
        }
        static RoaWorldMapPackedHeightCatalog.Entry Clone(RoaWorldMapPackedHeightCatalog.Entry source) =>
            JsonUtility.FromJson<RoaWorldMapPackedHeightCatalog.Entry>(JsonUtility.ToJson(source));
        static (TextAsset asset, RoaWorldMapPackedHeightIndex reader, AssetBundle bundle) Loaded(Case item)
        {
            Need(EntriesField != null, "Native cache inspection contract is unavailable.");
            var dictionary = EntriesField.GetValue(null) as IDictionary; Need(dictionary != null, "Native cache entry collection unavailable.");
            foreach (DictionaryEntry pair in dictionary)
            {
                object loaded = pair.Value.GetType().GetProperty("Value").GetValue(pair.Value);
                var type = loaded.GetType(); var specification = (RoaWorldMapPackedHeightCatalog.Entry)type.GetField("Specification").GetValue(loaded);
                if (specification.Context != item.Native.Context) continue;
                return ((TextAsset)type.GetField("Asset").GetValue(loaded), (RoaWorldMapPackedHeightIndex)type.GetField("Reader").GetValue(loaded),
                    (AssetBundle)type.GetField("Bundle").GetValue(loaded));
            }
            throw new InvalidOperationException("Actual V2 cache load did not admit " + item.Native.Context + ": " + RoaWorldMapPackedHeightCache.LastIssue);
        }
        static void Query(Case item)
        {
            var native = Loaded(item); Need(native.asset != null && native.reader != null && native.bundle != null, "Actual bundle ownership is incomplete.");
            foreach (var sample in item.Samples)
            {
                Need(RoaWorldMapPackedHeightCache.TryQuery(item.Native, sample.Point.x, sample.Point.y, out bool found, out float height), "Loaded V2 query went cold.");
                Need(found == sample.Found && BitConverter.SingleToInt32Bits(height) == sample.HeightBits
                    && native.reader.LastQueryCandidateCount == sample.Candidates && native.reader.LastQueryBoundsPassCount == sample.BoundsPassed
                    && native.reader.LastQueryPlaneCount == sample.Planes, "Native V2 found/Float32 bits/candidate counters differ: " + item.Native.Context);
            }
        }
        static JObject AssertLoaded(Case item)
        {
            var loaded = Loaded(item); Need(loaded.asset != null && loaded.bundle != null, "Native V2 bundle/TextAsset missing.");
            var bytes = loaded.asset.GetData<byte>(); Need(bytes.Length == item.Native.IndexBytes && HashNative(bytes) == item.SHA, "Bundled V2 bytes differ from exact published source.");
            Need(loaded.reader.GeometryFingerprint == item.Native.GeometryFingerprint && loaded.reader.PayloadFingerprint == item.Native.PayloadFingerprint
                && loaded.reader.VertexCount == item.Native.VertexCount && loaded.reader.TriangleCount == item.Native.TriangleCount
                && loaded.reader.EstimatedStorageBytes == item.Native.ReservationBytes, "Bundled V2 reader metadata differs.");
            NativeAssets.Add(loaded.asset); Query(item);
            return new JObject { ["context"] = item.Native.Context, ["nativeAssetId"] = loaded.asset.GetEntityId().ToString(),
                ["nativeBundleId"] = loaded.bundle.GetEntityId().ToString(), ["bundle"] = item.Native.BundleFile,
                ["assetSHA256"] = item.SHA, ["bytes"] = bytes.Length, ["samples"] = item.Samples.Count,
                ["hits"] = item.Samples.Count(s => s.Found), ["exactHeightBitsAndCounters"] = true, ["layout"] = item.Layout };
        }
        static void ExpectedSamples(Case item)
        {
            TextAsset source = null;
            try
            {
                byte[] bytes = File.ReadAllBytes(item.Path); Need(Hash(bytes) == item.SHA, "Published V2 oracle bytes changed.");
                source = new TextAsset(new ReadOnlySpan<byte>(bytes)) { hideFlags = HideFlags.DontSave };
                var storage = new RoaWorldMapCompactHeightStorage(source, item.Published.GeometryFingerprint);
                using var reader = RoaWorldMapPackedHeightIndex.Open(source, item.Published.GeometryFingerprint);
                var points = new List<Vector2>(); Bounds bounds = reader.Bounds;
                for (int z = 0; z <= 4; z++) for (int x = 0; x <= 4; x++)
                    points.Add(new Vector2(Mathf.Lerp(bounds.min.x, bounds.max.x, x / 4f), Mathf.Lerp(bounds.min.z, bounds.max.z, z / 4f)));
                int count = Math.Min(128, reader.TriangleCount);
                for (int i = 0; i < count; i++)
                {
                    int face = count == 1 ? 0 : (int)((long)i * (reader.TriangleCount - 1) / (count - 1));
                    Vector3 a = storage.Vertex(storage.TriangleIndex(face * 3)), b = storage.Vertex(storage.TriangleIndex(face * 3 + 1)), c = storage.Vertex(storage.TriangleIndex(face * 3 + 2));
                    Vector3 centre = (a + b + c) / 3; points.Add(new Vector2(centre.x, centre.z));
                }
                points.Add(new Vector2(bounds.min.x - 1, bounds.min.z - 1)); points.Add(new Vector2(bounds.max.x + 1, bounds.max.z + 1));
                points.Add(new Vector2(float.NaN, 0)); points.Add(new Vector2(0, float.PositiveInfinity));
                foreach (Vector2 point in points)
                {
                    bool found = reader.TryHeight(point.x, point.y, out float height);
                    item.Samples.Add(new Expected { Point = point, Found = found, HeightBits = BitConverter.SingleToInt32Bits(height),
                        Candidates = reader.LastQueryCandidateCount, BoundsPassed = reader.LastQueryBoundsPassCount, Planes = reader.LastQueryPlaneCount });
                }
                Need(item.Samples.Any(s => s.Found) && item.Samples.Any(s => !s.Found), "Selected native source lacks meaningful found/miss sample coverage.");
            }
            finally { if (source != null) Object.DestroyImmediate(source); }
            Need(source == null && RoaWorldMapPackedHeightIndex.LiveReaders == _initialReaders, "Oracle TextAsset/reader survived before actual bundle IO.");
        }
        static IEnumerator Exercise(string expectedCatalog, string expectedReceipt, string publicationPath, string expectedPublication)
        {
            Need(!string.IsNullOrEmpty(expectedCatalog) && expectedCatalog.Length == 64 && !string.IsNullOrEmpty(expectedReceipt) && expectedReceipt.Length == 64
                && !string.IsNullOrEmpty(expectedPublication) && expectedPublication.Length == 64, "Explicit frozen publication hashes are required.");
            string catalog = RoaWorldMapPackedHeightCatalog.CatalogAssetPath;
            byte[] catalogBytes = File.ReadAllBytes(catalog), receiptBytes = File.ReadAllBytes(ReceiptPath), publicationBytes = File.ReadAllBytes(publicationPath);
            Need(Hash(catalogBytes) == expectedCatalog && Hash(receiptBytes) == expectedReceipt && Hash(publicationBytes) == expectedPublication,
                "Frozen V2 publication inputs differ before native fixture setup.");
            Bind(catalog); Bind(ReceiptPath); Bind(publicationPath); Bind(FormatPath);
            Need(Files[catalog] == expectedCatalog && Files[ReceiptPath] == expectedReceipt && Files[publicationPath] == expectedPublication && Files[FormatPath] == FormatSHA,
                "Captured bytes and source snapshots are not the same frozen inputs.");
            var document = RoaWorldMapPackedHeightCatalog.Parse(System.Text.Encoding.UTF8.GetString(catalogBytes).TrimStart('\uFEFF'));
            var receipt = JObject.Parse(System.Text.Encoding.UTF8.GetString(receiptBytes));
            var publication = JObject.Parse(System.Text.Encoding.UTF8.GetString(publicationBytes));
            Need(document.Target == "WebGL" && (string)receipt["target"] == "WebGL" && document.Entries.Length == 214
                && (string)receipt["catalogSHA256"] == expectedCatalog && (string)receipt["producerFingerprint"] == document.ProducerFingerprint,
                "Native fixture must derive from the exact full WebGL publication.");
            Need((string)publication["status"] == "PASS_OFFLINE_V2_PUBLICATION_NOT_NATIVE_OR_BROWSER_ACCEPTANCE"
                && (int)publication["roundTripPayloads"] == 214 && (string)publication["catalogSHA256"] == expectedCatalog
                && (string)publication["receiptSHA256"] == expectedReceipt, "Current V2 offline publication is not accepted by its frozen report.");
            byte[] formatBytes = File.ReadAllBytes(FormatPath); Need(Hash(formatBytes) == FormatSHA, "Captured historical format report differs from its fixed digest.");
            var format = JObject.Parse(System.Text.Encoding.UTF8.GetString(formatBytes));
            Need((string)format["status"] == "PASS_FORMAT_ROUNDTRIP_214_NOT_BUNDLE_OR_BROWSER_ACCEPTANCE" && (int)format["payloads"] == 214, "All-214 format proof unavailable.");
            var formatRows = ((JArray)format["rows"]).OfType<JObject>().ToDictionary(row => (string)row["label"], StringComparer.Ordinal);
            var outputs = ((JArray)receipt["outputs"]).OfType<JObject>().ToDictionary(row => (string)row["bundle"], StringComparer.Ordinal);
            Need(outputs.Count == 214 && formatRows.Count == 214, "Unique current/format publication coverage differs.");
            var layouts = new List<Case>();
            foreach (var entry in document.Entries.OrderBy(e => e.Context, StringComparer.Ordinal))
            {
                bool hasOutput = outputs.TryGetValue(entry.BundleFile, out var output);
                bool hasProof = formatRows.TryGetValue(entry.Context, out var proved);
                Need(hasOutput && hasProof, "Current entry is absent from receipt or format proof.");
                string path = (string)output["asset"], sha = (string)output["assetSHA256"];
                Need(path != null && path.StartsWith("Assets/Art/Kromka/PackedMapHeights/v2_", StringComparison.Ordinal) && !path.Contains("..")
                    && path.ToLowerInvariant() == entry.AssetName && sha == (string)proved["compactSHA256"]
                    && entry.IndexBytes == (long)proved["compactBytes"] && entry.GeometryFingerprint == (string)proved["geometryFingerprint"],
                    "Current V2 identity differs from full-214 format proof: " + entry.Context);
                byte[] header = new byte[160]; using (var file = File.OpenRead(path))
                { Need(file.Length == entry.IndexBytes && file.Read(header, 0, header.Length) == header.Length, "V2 header/length unavailable."); }
                int Word(int n) => BitConverter.ToInt32(header, n * 4);
                Need(Word(0) == RoaWorldMapPackedHeightIndex.PackedMagic && Word(1) == 2 && Word(2) == entry.IndexBytes
                    && Word(5) == entry.VertexCount && Word(19) == entry.TriangleCount, "Actual V2 header differs from publication.");
                layouts.Add(new Case { Published = entry, Path = path, SHA = sha, Broad = Word(16),
                    Layout = Word(8) + "/" + Word(17) + "/" + Word(20) + "/" + entry.SubMeshCount });
            }
            var largest = layouts.OrderByDescending(c => c.Published.IndexBytes).ThenBy(c => c.Published.Context, StringComparer.Ordinal).Take(2).ToArray();
            Need(largest.Any(c => c.Published.Context.Contains("/z_15_10_")) && largest.Any(c => c.Published.Context.Contains("/z_10_07_")),
                "The two mandatory heaviest contexts changed; review selection explicitly.");
            foreach (var item in largest) { item.Reason = "mandatory two largest actual V2 payloads"; Cases.Add(item); }
            foreach (var group in layouts.GroupBy(c => c.Layout).OrderBy(g => g.Key, StringComparer.Ordinal))
                if (!Cases.Any(c => c.Layout == group.Key))
                { var item = group.OrderBy(c => c.Published.IndexBytes).ThenBy(c => c.Published.Context, StringComparer.Ordinal).First(); item.Reason = "smallest representative of otherwise uncovered actual layout"; Cases.Add(item); }
            Need(Cases.Count == 6 && layouts.Select(c => c.Layout).Distinct().Count() == 5 && Cases.Any(c => c.Broad > 0)
                && Cases.Any(c => c.Published.Context.Contains("/cover:")), "Focused actual layout/broad/cover selection changed.");
            _report["layoutPopulation"] = new JArray(layouts.GroupBy(c => c.Layout).OrderBy(g => g.Key, StringComparer.Ordinal)
                .Select(g => new JObject { ["layout"] = g.Key, ["entries"] = g.Count() }));
            long reservation = 0;
            foreach (var item in Cases)
            {
                var output = outputs[item.Published.BundleFile]; string webBundle = "Assets/StreamingAssets/" + RoaWorldMapPackedHeightCatalog.BundleFolder + "/WebGL/" + item.Published.BundleFile;
                foreach (string path in new[] { item.Path, item.Path + ".meta", webBundle, webBundle + ".manifest", catalog + ".meta", ReceiptPath + ".meta" }) Bind(path);
                Need(Files[item.Path] == item.SHA && new FileInfo(webBundle).Length == (long)output["bundleBytes"]
                    && Files[webBundle] == (string)output["bundleSHA256"] && new FileInfo(webBundle + ".manifest").Length == (long)output["manifestBytes"]
                    && Files[webBundle + ".manifest"] == (string)output["manifestSHA256"], "Selected published bytes differ from exact receipt.");
                Need(item.Published.ReservationBytes <= RoaWorldMapPackedHeightCache.BudgetBytes, "A mandatory source exceeds default cache capacity.");
                reservation += item.Published.ReservationBytes; ExpectedSamples(item);
                ((JArray)_report["selection"]).Add(new JObject { ["context"] = item.Published.Context, ["asset"] = item.Path, ["sha256"] = item.SHA,
                    ["bytes"] = item.Published.IndexBytes, ["layout"] = item.Layout, ["broad"] = item.Broad, ["reason"] = item.Reason,
                    ["sourceAssetDestroyedBeforeNativeLoad"] = true });
            }
            Need(reservation <= RoaWorldMapPackedHeightCache.ResidentBudgetBytes, "Selected native resident fixture exceeds fixed cap.");
            foreach (string path in Directory.GetFiles("ProjectSettings", "*.asset")) Bind(path);
            Bind("Assets/Scenes/Kromka/KromkaGlobalMap.unity"); Bind("Assets/Scenes/Kromka/KromkaGlobalMap.unity.meta");
            Bind(RoaWorldMapHeightCatalog.CatalogAssetPath); Bind(RoaWorldMapHeightCatalog.CatalogAssetPath + ".meta");
            foreach (var pair in Files) Need(HashFile(pair.Key) == pair.Value, "Inputs changed before native build: " + pair.Key);
            Directory.CreateDirectory(_bundleRoot);
            var builds = Cases.Select((item, index) => new AssetBundleBuild { assetBundleName = "n2_" + _id + "_" + index + ".bundle", assetNames = new[] { item.Path } }).ToArray();
            var manifest = BuildPipeline.BuildAssetBundles(_bundleRoot, builds,
                BuildAssetBundleOptions.ChunkBasedCompression | BuildAssetBundleOptions.StrictMode, BuildTarget.StandaloneWindows64);
            Need(manifest != null, "Focused Win64 V2 bundle build failed.");
            try
            {
                for (int i = 0; i < Cases.Count; i++)
                {
                    var item = Cases[i]; item.Native = Clone(item.Published); item.Native.BundleFile = builds[i].assetBundleName;
                    Need(manifest.GetAllDependencies(item.Native.BundleFile).Length == 0, "V2 TextAsset native fixture acquired hidden dependencies.");
                    Need(BuildPipeline.GetCRCForAssetBundle(_bundleRoot + "/" + item.Native.BundleFile, out uint crc), "Native sidecar CRC metadata unavailable.");
                    item.Native.Crc = crc;
                }
            }
            finally { Object.DestroyImmediate(manifest); }
            foreach (var pair in Files) Need(HashFile(pair.Key) == pair.Value, "Native bundle build changed a frozen source: " + pair.Key);
            RoaWorldMapPackedHeightCache.BundleRootForProbe = _bundleRoot;
            _report["selectedPayloadBytes"] = Cases.Sum(c => c.Published.IndexBytes); _report["selectedReservationBytes"] = reservation;
            _report["selectedEntries"] = Cases.Count; _report["productionCatalogInstalledForProbe"] = false; Write(); yield return null;
            foreach (var item in Cases)
            {
                Need(!RoaWorldMapPackedHeightCache.TryQuery(item.Native, 0, 0, out _, out _), "A fresh native V2 entry was already hot.");
                yield return RoaWorldMapPackedHeightCache.Prefetch(item.Native); Row("default native V2 bytes and queries", AssertLoaded(item));
                var asset = Loaded(item).asset; RoaWorldMapPackedHeightCache.Clear(); yield return Drain();
                Need(asset == null, "Actual UnloadAsync(true) did not destroy native V2 TextAsset."); Row("default native V2 destroyed and drained");
            }
            var heavy = Cases[0]; yield return RoaWorldMapPackedHeightCache.Prefetch(heavy.Native); var previous = Loaded(heavy).asset;
            RoaWorldMapPackedHeightCache.Clear(); Need(RoaWorldMapPackedHeightCache.PendingUnloads > 0, "Reload race fixture did not observe actual retirement.");
            long opens = RoaWorldMapPackedHeightCache.OpenCount; int waited = 0;
            var reload = RoaWorldMapPackedHeightCache.Prefetch(heavy.Native);
            try
            {
                Need(reload.MoveNext() && reload.Current == null && RoaWorldMapPackedHeightCache.OpenCount == opens
                    && RoaWorldMapPackedHeightCache.PendingLoads == 0, "Immediate reload did not wait for previous native retirement.");
                waited++;
                while (reload.MoveNext()) { Need(reload.Current == null, "Unexpected native prefetch yield."); waited++; yield return null; }
            }
            finally { (reload as IDisposable)?.Dispose(); }
            Need(previous == null && RoaWorldMapPackedHeightCache.OpenCount == opens + 1, "Retired V2 asset survived or reload opened more than once.");
            var reloadRow = AssertLoaded(heavy); reloadRow["waitIterations"] = waited; Row("Clear then immediate V2 prefetch without explicit drain", reloadRow);
            RoaWorldMapPackedHeightCache.Clear(); yield return Drain();
            _resident = RoaWorldMapPackedHeightCache.RetainPublication(Cases.Select(c => c.Native).ToArray());
            Need(!RoaWorldMapPackedHeightCache.IsPublicationReady && RoaWorldMapPackedHeightCache.ResidentOwnerCount == 1, "Resident V2 policy became ready while cold.");
            foreach (var item in Cases) { yield return RoaWorldMapPackedHeightCache.Prefetch(item.Native); AssertLoaded(item); }
            Need(RoaWorldMapPackedHeightCache.IsPublicationReady && RoaWorldMapPackedHeightCache.Count == Cases.Count
                && RoaWorldMapPackedHeightCache.AccountedBytes == reservation, "All selected V2 entries were not retained hot together.");
            opens = RoaWorldMapPackedHeightCache.OpenCount;
            foreach (var item in Cases) Query(item);
            Need(RoaWorldMapPackedHeightCache.OpenCount == opens, "Hot selected V2 queries started native IO."); Row("selected V2 resident hot-all exact queries");
            int generation = RoaWorldMapPackedHeightCache.ResidentGeneration; RoaWorldMapPackedHeightCache.Clear();
            Need(!RoaWorldMapPackedHeightCache.IsPublicationReady && RoaWorldMapPackedHeightCache.ResidentOwnerCount == 1
                && RoaWorldMapPackedHeightCache.ResidentGeneration != generation, "Clear did not invalidate selected resident V2 readiness.");
            foreach (var item in Cases)
            {
                yield return RoaWorldMapPackedHeightCache.Prefetch(item.Native);
                NativeAssets.Add(Loaded(item).asset); Query(item);
            }
            Need(RoaWorldMapPackedHeightCache.IsPublicationReady, "Resident V2 reload after Clear did not recover exact hot-all readiness.");
            Row("resident Clear then immediate V2 reload without explicit drain");
            _resident.Dispose(); _resident = null; yield return Drain();
            Need(NativeAssets.All(asset => asset == null) && RoaWorldMapPackedHeightCache.ActiveBudgetBytes == RoaWorldMapPackedHeightCache.BudgetBytes
                && RoaWorldMapPackedHeightCache.ActiveMaximumEntries == RoaWorldMapPackedHeightCache.MaximumEntries,
                "Last resident V2 lease did not destroy actual assets and restore defaults."); Row("resident last-release actual destruction and default-policy restoration");
        }
        static void CleanupTick()
        {
            try
            {
                Need(EditorApplication.timeSinceStartup < _cleanupDeadline, "Cleanup could not prove native V2 drain within 30 seconds.");
                if (!Drained) return;
                bool actualDestroyed = NativeAssets.All(asset => asset == null);
                var names = new HashSet<string>(Cases.Where(c => c.Native != null).Select(c => c.Native.BundleFile), StringComparer.Ordinal);
                string[] ownedLoaded = AssetBundle.GetAllLoadedAssetBundles().Where(b => b != null && names.Contains(b.name)).Select(b => b.name).ToArray();
                Need(actualDestroyed && ownedLoaded.Length == 0 && LoadedBundleIds().SequenceEqual(_initialBundles), "Native V2 assets/bundles remain or foreign bundle state changed.");
                RoaWorldMapPackedHeightCache.BundleRootForProbe = _previousRoot; _ownsCache = false;
                Need(Path.GetFullPath(_bundleRoot) == Path.GetFullPath("Library/CompactHeightNativeProbe_" + _id), "Unsafe native fixture cleanup path.");
                if (Directory.Exists(_bundleRoot))
                {
                    Need((File.GetAttributes(_bundleRoot) & FileAttributes.ReparsePoint) == 0 && !Directory.EnumerateDirectories(_bundleRoot).Any(), "Unexpected native fixture subdirectory/reparse point.");
                    foreach (string file in Directory.EnumerateFiles(_bundleRoot))
                    { Need((File.GetAttributes(file) & FileAttributes.ReparsePoint) == 0, "Unexpected native fixture file reparse point."); File.Delete(file); }
                    Directory.Delete(_bundleRoot, false);
                }
                bool sources = Files.All(pair => HashFile(pair.Key) == pair.Value);
                bool scenes = SceneManager.GetActiveScene() == _activeScene && SceneManager.sceneCount == _scenes.Length
                    && _scenes.All(s => s.scene.IsValid() && s.scene.isLoaded == s.loaded && s.scene.isDirty == s.dirty);
                bool selection = Selection.activeObject == _activeSelection && Selection.objects.SequenceEqual(_selection);
                _report["cleanup"] = new JObject { ["state"] = State(), ["actualNativeAssetsDestroyed"] = actualDestroyed,
                    ["actualLoadedOwnedBundleNames"] = JArray.FromObject(ownedLoaded), ["foreignBundleIdsUnchanged"] = true,
                    ["bundleRootOverrideRestored"] = RoaWorldMapPackedHeightCache.BundleRootForProbe == _previousRoot,
                    ["ownedLibraryFolderRemoved"] = !Directory.Exists(_bundleRoot), ["productionAndSettingsBytesUnchanged"] = sources,
                    ["sceneLoadActiveDirtyUnchanged"] = scenes, ["selectionUnchanged"] = selection,
                    ["productionCatalogOverrideInstalled"] = false, ["sourceGeometryLeasesRestored"] = RoaWorldMapMeshHeightIndex.LiveGeometryLeases == _initialLeases };
                _report["immutableInputs"] = new JArray(Files.Select(pair => new JObject { ["path"] = pair.Key, ["sha256"] = pair.Value }));
                Need(sources && scenes && selection && RoaWorldMapMeshHeightIndex.LiveGeometryLeases == _initialLeases
                    && RoaWorldMapPackedHeightCache.ActiveBudgetBytes == RoaWorldMapPackedHeightCache.BudgetBytes
                    && RoaWorldMapPackedHeightCache.ResidentOwnerCount == 0, "Native V2 proof changed source/Editor/default-policy state.");
                Finish();
            }
            catch (Exception error) { _report["status"] = "FAIL"; _report["cleanupError"] = error.ToString(); Finish(); }
        }
        static void Finish()
        {
            LastSucceeded = (string)_report["status"] == Success; _report["finishedUtc"] = DateTime.UtcNow.ToString("o");
            Write(); IsRunning = false; EditorApplication.update -= Tick; EditorApplication.quitting -= Quit;
            AssemblyReloadEvents.beforeAssemblyReload -= Reload; EditorApplication.playModeStateChanged -= Play;
            SessionState.EraseBool(Key); if (_locked) { _locked = false; EditorApplication.UnlockReloadAssemblies(); }
        }
    }
}
#endif
