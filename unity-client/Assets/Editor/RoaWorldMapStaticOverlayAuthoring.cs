#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Kromka;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Exact, bounded overlay bake. It never paints ground or saves the authored scene.</summary>
    [InitializeOnLoad]
    public sealed class RoaWorldMapStaticOverlayAuthoring : IPreprocessBuildWithReport
    {
        const string ReceiptPath = "Assets/Art/Kromka/WorldMapHeightIndices/static-overlay-receipt.json";
        const string TopologyPath = "../data/kromka/zone-graph.json";
        static Job _job;
        static readonly string[] ProducerSources = {
            "Assets/Scripts/Game/RoaWorldMap3D.cs", "Assets/Scripts/Game/RoaWorldMap3D.StaticOverlay.cs",
            "Assets/Scripts/Game/RoaWorldMap3D.StaticOverlayAuthoring.cs", "Assets/Scripts/Game/RoaWorldMapStaticOverlay.cs",
            "Assets/Scripts/Game/RoaWorldMapRoute.cs", "Assets/Editor/RoaWorldMapStaticOverlayAuthoring.cs" };
        public int callbackOrder => 95;
        public void OnPreprocessBuild(BuildReport report) { ValidateFresh(); }
        static RoaWorldMapStaticOverlayAuthoring()
        {
            EditorApplication.playModeStateChanged += state => {
                if (state != PlayModeStateChange.ExitingEditMode) return;
                try { Need(_job == null, "Static overlay bake is still running."); ValidateFresh(); }
                catch (Exception error) { EditorApplication.isPlaying = false; Debug.LogException(error); }
            };
            AssemblyReloadEvents.beforeAssemblyReload += Abort;
            EditorApplication.quitting += Abort;
        }
        static void Need(bool valid, string message) { if (!valid) throw new InvalidOperationException(message); }
        static string Hash(byte[] bytes)
        { using var sha = SHA256.Create(); return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant(); }
        static string FileHash(string path)
        { using var sha = SHA256.Create(); using var stream = File.OpenRead(RoaWorldMapBuildSceneProjection.AuthorityPath(path)); return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "").ToLowerInvariant(); }
        public static string ProducerFingerprint()
        { return Hash(Encoding.UTF8.GetBytes(string.Join("\n", ProducerSources.Select(path => path + ":" + FileHash(path))))); }
        static (Vector2Int[] cells, float size, float width, float height, string fingerprint) Topology()
        {
            var graph = JObject.Parse(File.ReadAllText(TopologyPath));
            float size = graph["grid"]?["zoneKm"]?.ToObject<float>() ?? 20;
            int cols = graph["grid"]?["cols"]?.ToObject<int>() ?? 19, rows = graph["grid"]?["rows"]?.ToObject<int>() ?? 15;
            var cells = (graph["zones"] as JArray ?? throw new InvalidOperationException("No authoritative topology cells."))
                .OfType<JObject>().Select(zone => new Vector2Int(zone["col"]?.ToObject<int>() ?? -1, zone["row"]?.ToObject<int>() ?? -1))
                .OrderBy(at => at.x).ThenBy(at => at.y).ToArray();
            Need(!float.IsInfinity(size) && !float.IsNaN(size) && size >= 1 && cols > 0 && rows > 0 && cells.Length > 0 && cells.Distinct().Count() == cells.Length
                && cells.All(at => at.x >= 0 && at.x < cols && at.y >= 0 && at.y < rows && at.x < 1000 && at.y < 1000), "Invalid authoritative topology cells.");
            string key = BitConverter.SingleToInt32Bits(size) + "|" + cols + "|" + rows + "|" + string.Join(";", cells.Select(at => at.x + "," + at.y));
            return (cells, size, cols * size, rows * size, Hash(Encoding.UTF8.GetBytes(key)));
        }
        static string InputsFingerprint()
        {
            RoaWorldMapHeightCatalogAuthoring.ValidatePlayInputs();
            var relief = Resources.Load<RoaGlobalMapRelief>(RoaGlobalMapRelief.ResourceKey);
            string reliefPath = relief == null ? null : AssetDatabase.GetAssetPath(relief);
            Need(relief == null || !EditorUtility.IsDirty(relief), "Save the authored global relief before overlay baking.");
            return Hash(Encoding.UTF8.GetBytes(ProducerFingerprint() + "\n" + FileHash(KromkaLocationSceneCatalog.WorldMapScenePath)
                + "\n" + FileHash(RoaWorldMapHeightCatalog.CatalogAssetPath) + "\n" + Topology().fingerprint
                + "\n" + (reliefPath == null ? "null" : reliefPath + ":" + FileHash(reliefPath) + ":" + AssetDatabase.GetAssetDependencyHash(reliefPath))));
        }
        public static string AssetPath(bool mobile) => RoaWorldMapStaticOverlay.AssetPrefix + RoaWorldMapStaticOverlay.Role(mobile) + ".asset";
        static JObject Output(string path) => new JObject { ["path"] = path, ["sha256"] = FileHash(path),
            ["metaSHA256"] = FileHash(path + ".meta"), ["dependencyHash"] = AssetDatabase.GetAssetDependencyHash(path).ToString() };

        [MenuItem("Realm of Ashes/World map/Bake exact static zone overlay")]
        public static void Bake()
        {
            Need(!EditorApplication.isPlayingOrWillChangePlaymode && _job == null, "Static overlay authoring requires idle Edit mode.");
            string inputs = InputsFingerprint(); var topology = Topology();
            _job = new Job(inputs, ProducerFingerprint(), topology.cells, topology.size, topology.width, topology.height);
            EditorApplication.update += Tick;
        }
        [MenuItem("Realm of Ashes/World map/Validate exact static zone overlay freshness")]
        public static void ValidateFresh()
        {
            Need(_job == null, "Cannot validate a partially baked static overlay.");
            string inputs = InputsFingerprint(), producer = ProducerFingerprint(); var topology = Topology();
            Need(File.Exists(ReceiptPath), "Bake the exact static world-map overlay before Play/build.");
            var receipt = JObject.Parse(File.ReadAllText(ReceiptPath));
            Need(receipt["schema"]?.ToString() == "roa.worldMapStaticOverlay.v1" && receipt["inputsFingerprint"]?.ToString() == inputs
                && receipt["producerFingerprint"]?.ToString() == producer && receipt["outputs"] is JArray outputs && outputs.Count == 2,
                "Static world-map overlay inputs changed; rebake before Play/build.");
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (JObject saved in (JArray)receipt["outputs"])
            {
                string path = saved["path"]?.ToString();
                Need((path == AssetPath(false) || path == AssetPath(true)) && seen.Add(path) && File.Exists(path)
                    && JToken.DeepEquals(saved, Output(path)), "Saved static overlay payload/import state changed.");
                var data = AssetDatabase.LoadAssetAtPath<RoaWorldMapStaticOverlay>(path);
                Need(data != null && !EditorUtility.IsDirty(data) && data.Validate(out _) && data.ProducerFingerprint == producer
                    && data.InputsFingerprint == inputs && data.Mobile == (path == AssetPath(true))
                    && RoaWorldMapStaticOverlay.BitsEqual(data.WorldWidth, topology.width) && RoaWorldMapStaticOverlay.BitsEqual(data.WorldHeight, topology.height)
                    && RoaWorldMapStaticOverlay.BitsEqual(data.ZoneKm, topology.size) && data.Cells.Length == topology.cells.Length,
                    "Invalid saved static overlay metadata.");
                for (int i = 0; i < topology.cells.Length; i++) Need(data.Cells[i].Col == topology.cells[i].x && data.Cells[i].Row == topology.cells[i].y,
                    "Saved static overlay coverage changed.");
            }
        }
        public static RoaWorldMapStaticOverlay CreateForProbe(RoaWorldMap3D map, Vector2Int[] cells, float zoneKm, bool mobile)
        {
            Need(!Application.isPlaying && map != null, "Static overlay probe requires Edit mode.");
            var data = map.CreateStaticOverlayForAuthoring(cells, zoneKm, true);
            Need(data.Mobile == mobile, "Static overlay probe role does not match its map fixture.");
            data.ProducerFingerprint = new string('1', 64); data.InputsFingerprint = new string('2', 64);
            Need(data.Validate(out string reason), reason); return data;
        }
        static void Tick()
        {
            Job job = _job; if (job == null) return;
            // Resources.LoadAsync completion needs the player loop even when
            // the saved preview scene and the hidden Editor stay unchanged.
            EditorApplication.QueuePlayerLoopUpdate();
            try { if (!job.Step()) { _job = null; EditorApplication.update -= Tick; job.Dispose(); Debug.Log("[WORLD MAP OVERLAY] PASS exact static bake/reload/freshness: " + job.ReportPath); }
                else job.WriteProgress(); }
            catch (Exception error)
            { _job = null; EditorApplication.update -= Tick; job.Failure(error); job.Dispose(); Debug.LogException(error); }
        }
        static void Abort()
        { if (_job == null) return; Job job = _job; _job = null; EditorApplication.update -= Tick; job.Failure(new OperationCanceledException("Overlay bake interrupted.")); job.Dispose(); }

        sealed class Job : IDisposable
        {
            readonly string _inputs, _producer;
            readonly Vector2Int[] _cells; readonly float _size, _width, _height;
            readonly Stack<IEnumerator> _stack = new Stack<IEnumerator>();
            readonly List<RoaWorldMapStaticOverlay> _results = new List<RoaWorldMapStaticOverlay>();
            readonly JArray _reloadMetadata = new JArray();
            readonly Dictionary<string, byte[]> _backups = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            readonly double _deadline = EditorApplication.timeSinceStartup + 1200;
            Scene _preview; GameObject _helper; RoaWorldMap3D _map; bool _published;
            long _moves; double _nextProgress; string _phase = "opening-preview";
            public readonly string ReportPath = "Library/WorldMapStaticOverlayBake/run_" + DateTime.UtcNow.ToString("yyyyMMdd_HHmmss_fffffff") + "/report.json";
            public Job(string inputs, string producer, Vector2Int[] cells, float size, float width, float height)
            { _inputs = inputs; _producer = producer; _cells = cells; _size = size; _width = width; _height = height; _stack.Push(Run()); }
            public bool Step()
            {
                Need(EditorApplication.timeSinceStartup < _deadline, "Static overlay bake exceeded its bounded 20-minute offline deadline.");
                while (_stack.Count > 0)
                {
                    var current = _stack.Peek();
                    _moves++;
                    if (!current.MoveNext()) { (current as IDisposable)?.Dispose(); _stack.Pop(); continue; }
                    if (current.Current is IEnumerator nested) { _stack.Push(nested); continue; }
                    return true;
                }
                return false;
            }
            public void WriteProgress()
            {
                if (EditorApplication.timeSinceStartup < _nextProgress) return;
                _nextProgress = EditorApplication.timeSinceStartup + 2;
                Directory.CreateDirectory(Path.GetDirectoryName(ReportPath));
                string progressPath = Path.Combine(Path.GetDirectoryName(ReportPath), "progress.json");
                File.WriteAllText(progressPath, new JObject { ["status"] = "RUNNING", ["atUtc"] = DateTime.UtcNow.ToString("o"),
                    ["phase"] = _phase, ["moves"] = _moves, ["depth"] = _stack.Count,
                    ["iterator"] = _stack.Count == 0 ? "" : _stack.Peek().GetType().FullName,
                    ["completedRoles"] = _results.Count, ["indexLoads"] = RoaWorldMapHeightCache.ResourceLoadCount,
                    ["asyncPrefetches"] = RoaWorldMapHeightCache.PrefetchCount,
                    ["retainedBytes"] = RoaWorldMapHeightCache.RetainedBytes,
                    ["reservedPrefetchBytes"] = RoaWorldMapHeightCache.ReservedPrefetchBytes }.ToString() + "\n", new UTF8Encoding(false));
                File.WriteAllText("Library/world-map-static-overlay-bake-latest.json", new JObject {
                    ["report"] = ReportPath, ["progress"] = progressPath }.ToString() + "\n", new UTF8Encoding(false));
            }
            IEnumerator Run()
            {
                _preview = EditorSceneManager.OpenPreviewScene(KromkaLocationSceneCatalog.WorldMapScenePath);
                var authored = _preview.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<RoaUnityGlobalMapScene>(true)).Single();
                _helper = new GameObject("Owned exact overlay producer") { hideFlags = HideFlags.HideAndDontSave };
                SceneManager.MoveGameObjectToScene(_helper, _preview); _map = _helper.AddComponent<RoaWorldMap3D>();
                var relief = Resources.Load<RoaGlobalMapRelief>(RoaGlobalMapRelief.ResourceKey);
                for (int role = 0; role < 2; role++)
                {
                    bool mobile = role == 1;
                    _phase = mobile ? "producing-mobile" : "producing-desktop";
                    _map.PrepareStaticOverlayAuthoring(authored.transform, mobile, _width, _height, relief);
                    RoaWorldMapStaticOverlay result = null;
                    yield return _map.CreateStaticOverlayIncrementallyForAuthoring(_cells, _size, data => result = data);
                    Need(result != null, "Static overlay production was cancelled before completion.");
                    result.ProducerFingerprint = _producer; result.InputsFingerprint = _inputs;
                    Need(result.Validate(out string reason), reason); _results.Add(result); RoaWorldMapHeightCache.Clear(); yield return null;
                }
                Need(InputsFingerprint() == _inputs && ProducerFingerprint() == _producer, "Static overlay sources changed while baking.");
                _phase = "saving-and-reloading";
                string[] paths = { AssetPath(false), AssetPath(true), ReceiptPath };
                foreach (string path in paths) foreach (string file in new[] { path, path + ".meta" })
                    _backups[file] = File.Exists(file) ? File.ReadAllBytes(file) : null;
                Directory.CreateDirectory(Path.GetDirectoryName(AssetPath(false))); Directory.CreateDirectory(Path.GetDirectoryName(ReceiptPath));
                for (int role = 0; role < 2; role++)
                {
                    string path = AssetPath(role == 1); var source = _results[role];
                    var destination = AssetDatabase.LoadAssetAtPath<RoaWorldMapStaticOverlay>(path);
                    if (destination == null) { destination = Object.Instantiate(source); AssetDatabase.CreateAsset(destination, path); }
                    else { EditorUtility.CopySerialized(source, destination); EditorUtility.SetDirty(destination); }
                    AssetDatabase.SaveAssetIfDirty(destination); Resources.UnloadAsset(destination);
                    var reloaded = AssetDatabase.LoadAssetAtPath<RoaWorldMapStaticOverlay>(path);
                    Need(reloaded != null && reloaded.Validate(out _), "Saved static overlay failed actual asset reload.");
                    _reloadMetadata.Add(new JObject { ["role"] = role == 1 ? "mobile" : "desktop",
                        ["ignoredUnityObjectMetadataDifferences"] = Equal(source, reloaded) }); yield return null;
                }
                Need(InputsFingerprint() == _inputs, "Static overlay inputs changed at publication.");
                var receipt = new JObject { ["schema"] = "roa.worldMapStaticOverlay.v1", ["producerFingerprint"] = _producer,
                    ["inputsFingerprint"] = _inputs, ["outputs"] = new JArray(Output(AssetPath(false)), Output(AssetPath(true))) };
                File.WriteAllText(ReceiptPath, receipt.ToString() + "\n", new UTF8Encoding(false)); AssetDatabase.ImportAsset(ReceiptPath, ImportAssetOptions.ForceSynchronousImport);
                _published = true;
                Directory.CreateDirectory(Path.GetDirectoryName(ReportPath)); File.WriteAllText(ReportPath,
                    new JObject { ["status"] = "PASS", ["schema"] = "roa.worldMapStaticOverlayBake.v1", ["cellsPerRole"] = _cells.Length,
                        ["reloadFloatBitsExact"] = true, ["sourceSceneSaved"] = false, ["inputsFingerprint"] = _inputs,
                        ["desktopVertices"] = _results[0].Vertices.Length, ["mobileVertices"] = _results[1].Vertices.Length,
                        ["allDeclaredDataFieldsExact"] = true, ["reloadMetadata"] = _reloadMetadata,
                        ["runtimeOrWebGlVerified"] = false }.ToString() + "\n", new UTF8Encoding(false));
            }
            static JArray Equal(RoaWorldMapStaticOverlay expected, RoaWorldMapStaticOverlay actual)
            {
                Need(expected.Vertices.Length == actual.Vertices.Length && expected.Indices.Length == actual.Indices.Length, "Static overlay reload counts changed.");
                for (int i = 0; i < expected.Vertices.Length; i++)
                {
                    var a = expected.Vertices[i]; var b = actual.Vertices[i];
                    Need(RoaWorldMapStaticOverlay.BitsEqual(a.x, b.x) && RoaWorldMapStaticOverlay.BitsEqual(a.y, b.y) && RoaWorldMapStaticOverlay.BitsEqual(a.z, b.z), "Static overlay vertex float bits changed on reload.");
                }
                for (int i = 0; i < expected.Indices.Length; i++) Need(expected.Indices[i] == actual.Indices[i], "Static overlay indices changed on reload.");
                var aJson = SerializedFields(expected); var bJson = SerializedFields(actual);
                // Persistent assets and transient objects have different Unity
                // identities. Compare every declared serialized data field,
                // including all cell/range metadata; never compare host IDs.
                var dataNames = new HashSet<string>(typeof(RoaWorldMapStaticOverlay)
                    .GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly).Select(field => field.Name));
                foreach (string name in dataNames)
                    Need(aJson.TryGetValue(name, out JToken a) && bJson.TryGetValue(name, out JToken b)
                        && JToken.DeepEquals(a, b), "Static overlay data changed on reload: " + name);
                Need(RoaWorldMapStaticOverlay.BitsEqual(expected.WorldWidth, actual.WorldWidth)
                    && RoaWorldMapStaticOverlay.BitsEqual(expected.WorldHeight, actual.WorldHeight)
                    && RoaWorldMapStaticOverlay.BitsEqual(expected.ZoneKm, actual.ZoneKm), "Static overlay dimension float bits changed on reload.");
                return new JArray(aJson.Properties().Select(p => p.Name).Concat(bJson.Properties().Select(p => p.Name))
                    .Distinct().Where(name => !dataNames.Contains(name) && !JToken.DeepEquals(aJson[name], bJson[name])));
            }
            static JObject SerializedFields(RoaWorldMapStaticOverlay data)
            {
                var json = JObject.Parse(EditorJsonUtility.ToJson(data));
                // EditorJsonUtility emits the native SerializedObject wrapper.
                // The actual tiny asset roundtrip verifies this shape before
                // the expensive map bake. Never treat a missing field as equal.
                Need(json.Count == 1 && json["MonoBehaviour"] is JObject,
                    "Unexpected static overlay Editor JSON wrapper.");
                return (JObject)json["MonoBehaviour"];
            }
            public void Failure(Exception error)
            { Directory.CreateDirectory(Path.GetDirectoryName(ReportPath)); File.WriteAllText(ReportPath, new JObject { ["status"] = "FAIL", ["error"] = error.ToString() }.ToString() + "\n"); }
            public void Dispose()
            {
                while (_stack.Count > 0) { try { (_stack.Pop() as IDisposable)?.Dispose(); } catch { } }
                try
                {
                    if (!_published) foreach (var pair in _backups.Where(pair => pair.Value == null && !pair.Key.EndsWith(".meta", StringComparison.Ordinal)))
                        if (File.Exists(pair.Key)) AssetDatabase.DeleteAsset(pair.Key);
                    if (!_published) foreach (var pair in _backups)
                    {
                        if (pair.Value == null) { if (File.Exists(pair.Key)) File.Delete(pair.Key); }
                        else File.WriteAllBytes(pair.Key, pair.Value);
                    }
                    if (!_published && _backups.Count > 0) foreach (string path in _backups.Keys.Where(path => !path.EndsWith(".meta", StringComparison.Ordinal)))
                        if (File.Exists(path)) AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
                }
                finally
                {
                    foreach (var result in _results) if (result != null) Object.DestroyImmediate(result);
                    if (_helper != null) Object.DestroyImmediate(_helper);
                    if (_preview.IsValid()) EditorSceneManager.ClosePreviewScene(_preview);
                    RoaWorldMapHeightCache.Clear(); EditorUtility.ClearProgressBar();
                }
            }
        }
    }
}
#endif
