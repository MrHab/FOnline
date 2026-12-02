#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using UnityEditor;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Profiling;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Owned native texture diagnostic. Never changes the runtime reservation policy.</summary>
    public static class RoaPreparedTargetTextureMeasurementProbe
    {
        public const long DiagnosticCeilingBytes = 128L * 1024 * 1024;
        const long MaximumBundleFileBytes = 16L * 1024 * 1024;
        public const long CombinedDiagnosticCeilingBytes = 192L * 1024 * 1024;
        const string HistoricManifest = "Assets/Art/Kromka/PreparedArchitecture/a6aa5a153b034643a17bf0e2c78fab75/manifest.json";
        const string HistoricAuthoring = "Logs/game-quality-goal/prepared-architecture-authoring-a6aa5a153b034643a17bf0e2c78fab75.json";
        const string HistoricMeasurement = "Logs/game-quality-goal/prepared-target-texture-measurement-a9bb1d0abc954083bf52e52214247239.json";
        static Job _job;
        public static bool IsRunning => _job != null;
        public static bool LastSucceeded { get; private set; }
        public static string CurrentReportPath { get; private set; }
        static void Need(bool value, string message)
        { if (!value) throw new InvalidOperationException("Target-built texture diagnostic: " + message); }
        static string Hash(string path)
        {
            using var sha = SHA256.Create(); using var file = File.OpenRead(path);
            return BitConverter.ToString(sha.ComputeHash(file)).Replace("-", "").ToLowerInvariant();
        }
        static string Full(string path) => Path.GetFullPath(path).TrimEnd('/', '\\');

        // No implicit current publication. Caller must bind the actual completed repack.
        public static void Begin(string manifestPath, string bundleRoot, string authoringReport)
        { BeginCore(manifestPath, bundleRoot, authoringReport, false); }

        // Historical target-profile experiment, never a current producer/freshness assertion.
        public static void BeginCombinedHistoric5524()
        {
            BeginCore(HistoricManifest,
                "Library/PreparedArchitecturePublication/a6aa5a153b034643a17bf0e2c78fab75/StandaloneWindows64",
                HistoricAuthoring, true);
        }
        static void BeginCore(string manifestPath, string bundleRoot, string authoringReport, bool combined)
        {
            Need(_job == null && !EditorApplication.isCompiling && !EditorApplication.isUpdating
                && !EditorApplication.isPlayingOrWillChangePlaymode && !BuildPipeline.isBuildingPlayer
                && !AssetDatabase.IsAssetImportWorkerProcess(), "requires idle main Editor");
            Need(EditorUserBuildSettings.activeBuildTarget == BuildTarget.StandaloneWindows64,
                "first diagnostic measures actual Windows64 native bundles only");
            Need(RoaWorldMapPreparedRenderCache.GlobalAccountedBytes == 0
                && RoaWorldMapPreparedRenderCache.GlobalRetirementJobs == 0, "another prepared cache still owns native work");
            LastSucceeded = false;
            var job = new Job(combined); _job = job; CurrentReportPath = job.ReportPath;
            EditorApplication.update += Tick; EditorApplication.quitting += Interrupted;
            AssemblyReloadEvents.beforeAssemblyReload += Interrupted;
            try { job.Prepare(manifestPath, bundleRoot, authoringReport); }
            catch (Exception error) when (!(error is OutOfMemoryException)) { job.Fail(error); }
        }
        public static void Abort()
        { _job?.Fail(new OperationCanceledException("Explicit diagnostic cancellation; actual owned requests must drain.")); }
        static void Interrupted()
        {
            if (_job == null) return;
            _job.Fail(new OperationCanceledException("Editor lifecycle interrupted; native drain is not yet accepted."));
            _job.Report["editorLifecycleInterrupted"] = true; _job.Write();
        }
        static void Tick()
        {
            var job = _job; if (job == null) return;
            EditorApplication.QueuePlayerLoopUpdate();
            try { job.Tick(); }
            catch (Exception error) when (!(error is OutOfMemoryException)) { job.Fail(error); }
            if (!job.Done) return;
            LastSucceeded = (string)job.Report["status"] == (job.Combined
                ? "PASS_NATIVE_COMBINED14_TEXTURE_RESIDENCY_ONLY" : "PASS_NATIVE_TEXTURE_MEASUREMENT_ONLY");
            EditorApplication.update -= Tick; EditorApplication.quitting -= Interrupted;
            AssemblyReloadEvents.beforeAssemblyReload -= Interrupted; _job = null;
        }
        sealed class ProcessSampler
        {
            readonly object _gate = new object();
            // Mono Process metrics returned zero in earlier native observations.
            // Read only our own Win64 pseudo-handle; no real handle is opened/closed.
            [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
            struct MemoryCounters
            {
                public uint Size, PageFaultCount;
                public UIntPtr PeakWorkingSet, WorkingSet, QuotaPeakPaged, QuotaPaged,
                    QuotaPeakNonPaged, QuotaNonPaged, PagefileUsage, PeakPagefileUsage, PrivateUsage;
            }
            [System.Runtime.InteropServices.DllImport("kernel32.dll")]
            static extern IntPtr GetCurrentProcess();
            [System.Runtime.InteropServices.DllImport("psapi.dll", SetLastError = true)]
            [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
            static extern bool GetProcessMemoryInfo(IntPtr process, ref MemoryCounters counters, uint size);
            static (long privateBytes, long workingBytes) ReadOwnProcessMemory()
            {
                var counters = new MemoryCounters { Size = (uint)System.Runtime.InteropServices.Marshal.SizeOf<MemoryCounters>() };
                if (!GetProcessMemoryInfo(GetCurrentProcess(), ref counters, counters.Size))
                    throw new System.ComponentModel.Win32Exception(System.Runtime.InteropServices.Marshal.GetLastWin32Error());
                long privateBytes = checked((long)counters.PrivateUsage.ToUInt64()), workingBytes = checked((long)counters.WorkingSet.ToUInt64());
                Need(privateBytes > 0 && workingBytes > 0, "own-process Win64 memory observation returned unavailable zero metrics");
                return (privateBytes, workingBytes);
            }
            readonly System.Threading.Timer _timer;
            readonly long _baselinePrivate, _baselineWorking;
            long _samples, _peakPrivate, _peakWorking, _peakManaged; string _error; bool _stopped;
            public ProcessSampler()
            {
                Need(Environment.OSVersion.Platform == PlatformID.Win32NT && IntPtr.Size == 8
                    && System.Runtime.InteropServices.Marshal.SizeOf<MemoryCounters>() == 80, "combined process sampler requires the explicit Win64 ABI");
                var baseline = ReadOwnProcessMemory();
                _baselinePrivate = _peakPrivate = baseline.privateBytes; _baselineWorking = _peakWorking = baseline.workingBytes;
                _timer = new System.Threading.Timer(Sample, null, 0, 20);
            }
            void Sample(object unused)
            {
                lock (_gate)
                {
                    if (_stopped) return;
                    try
                    {
                        var memory = ReadOwnProcessMemory(); _peakPrivate = Math.Max(_peakPrivate, memory.privateBytes);
                        _peakWorking = Math.Max(_peakWorking, memory.workingBytes);
                        _peakManaged = Math.Max(_peakManaged, GC.GetTotalMemory(false)); _samples++;
                    }
                    catch (Exception error) when (!(error is OutOfMemoryException)) { _error = error.GetType().FullName + ": " + error.Message; }
                }
            }
            public JObject Snapshot()
            {
                lock (_gate) return new JObject { ["intervalMs"] = 20, ["samples"] = _samples,
                    ["api"] = "Win64 GetProcessMemoryInfo(PROCESS_MEMORY_COUNTERS_EX), own GetCurrentProcess pseudo-handle",
                    ["observationsAvailable"] = _baselinePrivate > 0 && _baselineWorking > 0 && _error == null,
                    ["baselinePrivateBytes"] = _baselinePrivate, ["baselineWorkingSetBytes"] = _baselineWorking,
                    ["peakPrivateBytes"] = _peakPrivate, ["peakWorkingSetBytes"] = _peakWorking,
                    ["peakPrivateDeltaBytes"] = Math.Max(0, _peakPrivate - _baselinePrivate),
                    ["peakWorkingSetDeltaBytes"] = Math.Max(0, _peakWorking - _baselineWorking),
                    ["peakManagedBytes"] = _peakManaged, ["error"] = _error, ["stopped"] = _stopped,
                    ["scope"] = "Own-process20ms samples; not exact inside-allocation, GPU/driver, or WASM highwater." };
            }
            public void Stop()
            {
                using var drained = new System.Threading.ManualResetEvent(false);
                if (_timer.Dispose(drained)) drained.WaitOne();
                lock (_gate) { _stopped = true; }
            }
        }
        sealed class Job
        {
            public readonly string ReportPath;
            public readonly bool Combined;
            long Ceiling => Combined ? CombinedDiagnosticCeilingBytes : DiagnosticCeilingBytes;
            sealed class HeldTexture
            {
                public AssetBundle Bundle; public Texture Texture; public JObject Row;
                public string BundleId; public RoaWorldMapPreparedRenderCatalog.Bundle Spec;
            }
            readonly List<HeldTexture> _held = new List<HeldTexture>();
            readonly Dictionary<string, JObject> _historicRows = new Dictionary<string, JObject>(StringComparer.Ordinal);
            ProcessSampler _processSampler;
            bool _combinedMeasured, _releasingHeld;
            double _heldSince; int _holdFrames; long _samplesAtHold;
            int _maximumHeld;
            public readonly JObject Report = new JObject {
                ["schema"] = "roa.preparedTargetTextureMeasurement.v1", ["status"] = "RUNNING",
                ["startedUtc"] = DateTime.UtcNow.ToString("o"), ["diagnosticCeilingBytes"] = DiagnosticCeilingBytes,
                ["runtimeBudgetPolicyChanged"] = false, ["webGlFormatOrFallbackVerified"] = false,
                ["productionMapAccepted"] = false, ["actualFpsMeasured"] = false,
                ["ceilingScope"] = "One declared bundle reservation and observed positive Editor allocated-memory delta; not an OS/GPU/WASM hard allocator limit." };
            readonly Dictionary<string, string> _inputs = new Dictionary<string, string>(StringComparer.Ordinal);
            readonly List<(Scene scene, bool loaded, bool dirty)> _scenes = new List<(Scene, bool, bool)>();
            readonly Scene _active = SceneManager.GetActiveScene();
            readonly Object[] _selection = Selection.objects;
            readonly JArray _rows = new JArray();
            readonly Dictionary<string, string> _baselineBundles = new Dictionary<string, string>(StringComparer.Ordinal);
            readonly HashSet<string> _baselineTextureIds = new HashSet<string>(StringComparer.Ordinal);
            readonly double _wholeDeadline = EditorApplication.timeSinceStartup + 600;
            RoaWorldMapPreparedRenderCatalog.Bundle[] _specs = Array.Empty<RoaWorldMapPreparedRenderCatalog.Bundle>();
            RoaWorldMapPreparedRenderCatalog.Bundle _current;
            string _root; int _index;
            string _loadedBundleId;
            AssetBundle _bundle; Texture _texture; AsyncOperation _pending;
            JObject _row; bool _stopping, _measured, _unloading;
            double _operationDeadline, _cleanupDeadline;
            long _baselineAllocated, _peakAllocated, _peakDelta;
            int _nativeOperations, _maximumNativeOperations, _unloadCallbacks;
            public bool Done { get; private set; }
            public Job(bool combined)
            {
                Combined = combined;
                ReportPath = "Logs/game-quality-goal/prepared-target-texture-" + (combined ? "combined-" : "measurement-")
                    + Guid.NewGuid().ToString("N") + ".json";
                if (combined)
                {
                    Report["schema"] = "roa.preparedTargetTextureCombinedResidency.v1";
                    Report["diagnosticCeilingBytes"] = Ceiling;
                    Report["historicalProducerFreshnessAsserted"] = false;
                    Report["sequential5524Repeated"] = false;
                    Report["gpuCompletionFenceMeasured"] = false;
                    Report["ceilingScope"] = "Historical compressed native set held together under observed Editor/process positive-delta checks;192MiB diagnostic only, not runtime96 admission or an allocator/GPU/WASM bound.";
                }
                for (int i = 0; i < SceneManager.sceneCount; i++)
                { var scene = SceneManager.GetSceneAt(i); _scenes.Add((scene, scene.isLoaded, scene.isDirty)); }
                foreach (var bundle in AssetBundle.GetAllLoadedAssetBundles())
                    _baselineBundles.Add(bundle.GetEntityId().ToString(), bundle.name);
                // Enumerate only already-live objects. No source texture is loaded
                // through AssetDatabase to establish the bundle's native identity.
                foreach (var texture in Resources.FindObjectsOfTypeAll<Texture>())
                    if (texture != null) _baselineTextureIds.Add(texture.GetEntityId().ToString());
                Report["rows"] = _rows; Report["baselineLoadedBundles"] = JObject.FromObject(_baselineBundles);
                Report["baselineLiveTextureIds"] = new JArray(_baselineTextureIds.OrderBy(id => id, StringComparer.Ordinal));
                Report["device"] = new JObject { ["graphicsDeviceType"] = SystemInfo.graphicsDeviceType.ToString(),
                    ["graphicsDeviceName"] = SystemInfo.graphicsDeviceName, ["globalTextureMipmapLimit"] = QualitySettings.globalTextureMipmapLimit };
                _baselineAllocated = Profiler.GetTotalAllocatedMemoryLong(); Observe();
            }
            void Remember(string path)
            {
                Need(File.Exists(path), "missing bound input " + path);
                string full = Full(path); if (!_inputs.ContainsKey(full)) _inputs.Add(full, Hash(full));
            }
            public void Prepare(string manifestPath, string bundleRoot, string authoringReport)
            {
                Need(QualitySettings.globalTextureMipmapLimit == 0, "full-resolution native measurement requires mipmap limit0");
                Remember(manifestPath); Remember(authoringReport);
                if (File.Exists(manifestPath + ".meta")) Remember(manifestPath + ".meta");
                var document = RoaWorldMapPreparedRenderCatalog.Parse(File.ReadAllText(manifestPath));
                var authoring = JObject.Parse(File.ReadAllText(authoringReport));
                Need(document.Target == BuildTarget.StandaloneWindows64.ToString() && authoring.Value<string>("status") == "PASS"
                    && authoring.Value<string>("manifestSHA256") == Hash(manifestPath)
                    && authoring.Value<string>("publicationId") == document.PublicationId
                    && authoring.Value<string>("producerFingerprint") == document.ProducerFingerprint
                    && authoring.Value<bool>("dependencyOnlyRepack"), "actual completed native dependency-repack receipt required");
                string expected = "Library/PreparedArchitecturePublication/" + document.PublicationId + "/" + document.Target;
                Need(string.Equals(Full(bundleRoot), Full(expected), StringComparison.OrdinalIgnoreCase), "bundle root is not the exact owned publication");
                Need(string.Equals(Full(manifestPath), Full("Assets/Art/Kromka/PreparedArchitecture/" + document.PublicationId + "/manifest.json"),
                    StringComparison.OrdinalIgnoreCase), "manifest is not the exact published derivative root");
                _root = Full(bundleRoot);
                var partition = authoring["dependencyPartition"] as JArray;
                Need(partition != null && partition.Count == document.Shared.Length, "full actual dependency partition missing");
                var byKey = document.Shared.ToDictionary(value => value.Key, StringComparer.Ordinal);
                var textureKeys = new HashSet<string>(StringComparer.Ordinal);
                foreach (var row in partition)
                {
                    Need(byKey.TryGetValue(row.Value<string>("key"), out var spec) && spec.AssetNames.Length == 1
                        && spec.AssetNames[0] == row.Value<string>("asset").ToLowerInvariant(), "partition asset identity mismatch");
                    if (row.Value<string>("kind") != "texture") continue;
                    Need(textureKeys.Add(spec.Key), "duplicate texture key");
                    Need(row["dependencyFirstKeys"] is JArray dependencies && dependencies.Count == 0,
                        "single-texture diagnostic requires dependency-free texture bundles");
                    Need(spec.NativeReservationBytes <= DiagnosticCeilingBytes && spec.Bytes <= MaximumBundleFileBytes,
                        "texture exceeds explicit pre-IO diagnostic ceiling");
                    string path = Path.Combine(_root, spec.File), sidecar = path + ".manifest"; uint crc = 0;
                    Need(File.Exists(path) && new FileInfo(path).Length == spec.Bytes && Hash(path) == spec.SHA256
                        && File.Exists(sidecar) && new FileInfo(sidecar).Length <= 65536
                        && BuildPipeline.GetCRCForAssetBundle(path, out crc) && crc == spec.Crc, "built bundle/CRC metadata mismatch");
                    Remember(path); Remember(sidecar);
                    string source = row.Value<string>("asset"); Remember(source);
                    if (File.Exists(source + ".meta")) Remember(source + ".meta");
                }
                _specs = document.Shared.Where(spec => textureKeys.Contains(spec.Key)).OrderBy(spec => spec.Key, StringComparer.Ordinal).ToArray();
                Need(_specs.Length > 0 && _specs.Length <= 64, "missing or excessive texture fixtures");
                Need(!AssetBundle.GetAllLoadedAssetBundles().Any(bundle => _specs.Any(spec => spec.File == bundle.name)), "a target texture bundle is already loaded");
                foreach (string path in Directory.GetFiles("ProjectSettings", "*.asset")) Remember(path);
                Report["manifest"] = manifestPath; Report["manifestSHA256"] = Hash(manifestPath);
                Report["authoringReport"] = authoringReport; Report["authoringReportSHA256"] = Hash(authoringReport);
                Report["target"] = document.Target; Report["textureCount"] = _specs.Length;
                Report["sourcesAndBundleInputs"] = new JArray(_inputs.Select(pair => new JObject { ["path"] = pair.Key, ["sha256"] = pair.Value }));
                if (Combined) PrepareHistoric5524(manifestPath, authoringReport);
                Write();
            }
            void PrepareHistoric5524(string manifestPath, string authoringReport)
            {
                Need(Hash(manifestPath) == "de66b70c9adb6e299fd4cfe38361deaf655059268333f30230127a41dcb6f073"
                    && Hash(authoringReport) == "29e3b6b1fcc7176c5e97a2361e9492cc0ec7e0b62be63bbad7538caf20981704"
                    && Hash(HistoricMeasurement) == "9e7c6407aed4489aa7fcdc68d6449bca5998f489c3c5bb5f4394709f08d9b11b",
                    "historic manifest/receipt/sequential observation differs from pinned bytes");
                Remember(HistoricMeasurement);
                var historic = JObject.Parse(File.ReadAllText(HistoricMeasurement));
                Need(historic.Value<string>("status") == "PASS_NATIVE_TEXTURE_MEASUREMENT_ONLY"
                    && historic["device"].Value<string>("graphicsDeviceType") == SystemInfo.graphicsDeviceType.ToString()
                    && SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Direct3D11
                    && historic["rows"] is JArray rows && rows.Count == 14 && _specs.Length == 14,
                    "combined5524 requires exact14 and the original D3D11 graphics backend");
                var inputs = ((JArray)historic["sourcesAndBundleInputs"]).ToDictionary(
                    row => Full(row.Value<string>("path")), row => row.Value<string>("sha256"), StringComparer.OrdinalIgnoreCase);
                var partition = (JArray)JObject.Parse(File.ReadAllText(authoringReport))["dependencyPartition"];
                foreach (var value in (JArray)historic["rows"])
                {
                    var row = (JObject)value; string key = row.Value<string>("key");
                    Need(!_historicRows.ContainsKey(key), "duplicate historical texture key"); _historicRows.Add(key, row);
                }
                long fileBytes = 0, priorNative = 0;
                foreach (var spec in _specs)
                {
                    Need(_historicRows.TryGetValue(spec.Key, out var row)
                        && row.Value<string>("file") == spec.File && row.Value<string>("bundleSHA256") == spec.SHA256
                        && row.Value<long>("bundleBytes") == spec.Bytes && row.Value<uint>("manifestCRC") == spec.Crc
                        && row.Value<string>("assetName") == spec.AssetNames[0]
                        && row.Value<bool>("actualUnloadCompleted") && row.Value<bool>("nativeTextureDestroyed"),
                        "historical texture row identity/ownership mismatch: " + spec.Key);
                    var authored = partition.Single(value => value.Value<string>("key") == spec.Key);
                    string asset = authored.Value<string>("asset");
                    foreach (string path in new[] { asset, asset + ".meta", Path.Combine(_root, spec.File), Path.Combine(_root, spec.File) + ".manifest" })
                    {
                        Need(inputs.TryGetValue(Full(path), out string expected) && Hash(path) == expected
                            && _inputs[Full(path)] == expected, "historic texture/source/meta/bundle changed: " + path);
                    }
                    Need(row["measurement"] is JObject measurement && !measurement.Value<bool>("isReadable"), "historical full-mip non-readable measurement missing");
                    fileBytes = checked(fileBytes + spec.Bytes); priorNative = checked(priorNative + row["measurement"].Value<long>("profilerTextureBytes"));
                }
                Need(fileBytes + priorNative < Ceiling, "historical compressed set exceeds explicit diagnostic preflight");
                Report["historicalSequentialReport"] = HistoricMeasurement;
                Report["historicalSequentialReportSHA256"] = Hash(HistoricMeasurement);
                Report["historicalTargetBuiltTextureAndMetaBytesUnchanged"] = true;
                Report["historicalNativePlusBundleBytesNotRuntimeReservation"] = fileBytes + priorNative;
                Report["sourcesAndBundleInputs"] = new JArray(_inputs.Select(pair => new JObject { ["path"] = pair.Key, ["sha256"] = pair.Value }));
                _processSampler = new ProcessSampler();
            }
            void Start(AsyncOperation operation)
            {
                Need(_pending == null && operation != null && _nativeOperations == 0, "overlapping native requests");
                _pending = operation; _nativeOperations++; _maximumNativeOperations = Math.Max(_maximumNativeOperations, _nativeOperations);
                _operationDeadline = EditorApplication.timeSinceStartup + 60;
            }
            void Completed(AsyncOperation operation)
            {
                Need(ReferenceEquals(operation, _pending) && _nativeOperations == 1, "unexpected native callback identity");
                _pending = null; _nativeOperations--; Observe();
            }
            void Observe()
            {
                long allocated = Profiler.GetTotalAllocatedMemoryLong(); _peakAllocated = Math.Max(_peakAllocated, allocated);
                _peakDelta = Math.Max(_peakDelta, allocated - _baselineAllocated);
                if (!_stopping)
                {
                    Need(_peakDelta <= Ceiling, "observed Editor allocated-memory delta exceeded diagnostic ceiling");
                    if (_processSampler != null)
                    {
                        var process = _processSampler.Snapshot();
                        Need(process.Value<string>("error") == null && process.Value<long>("peakPrivateDeltaBytes") <= Ceiling
                            && process.Value<long>("peakWorkingSetDeltaBytes") <= Ceiling, "sampled process delta exceeded diagnostic ceiling or sampler failed");
                    }
                }
            }
            public void Fail(Exception error)
            {
                if (_stopping) return;
                _stopping = true; _cleanupDeadline = EditorApplication.timeSinceStartup + 60;
                Report["status"] = "FAIL"; Report["error"] = error.ToString();
                Report["failurePendingNativeOperation"] = _pending != null; Write();
            }
            public void Tick()
            {
                Observe();
                if (!_stopping && EditorApplication.timeSinceStartup > _wholeDeadline) Fail(new TimeoutException("Whole diagnostic deadline exceeded."));
                if (_pending != null)
                {
                    if (!_stopping && EditorApplication.timeSinceStartup > _operationDeadline) Fail(new TimeoutException("Native request deadline exceeded; awaiting actual callback."));
                    if (_stopping && EditorApplication.timeSinceStartup > _cleanupDeadline && Report["cleanupDeadlineExceeded"] == null)
                    { Report["cleanupDeadlineExceeded"] = true; Write(); }
                    return; // File/asset requests are not fake-cancelled: actual callbacks retain ownership.
                }
                if (Combined && !_stopping && _bundle != null && _measured) { HoldCurrent(); return; }
                if (_bundle != null && (_stopping || _measured || _releasingHeld)) { Unload(); return; }
                if (Combined && (_stopping || _combinedMeasured))
                {
                    if (_held.Count > 0) { RestoreHeldForUnload(); Unload(); return; }
                    Finish(); return;
                }
                if (_stopping) { Finish(); return; }
                if (_bundle != null) { LoadTexture(); return; }
                if (_index == _specs.Length)
                {
                    if (Combined) { MeasureCombined(); return; }
                    Finish(); return;
                }
                _current = _specs[_index]; _row = new JObject { ["key"] = _current.Key, ["file"] = _current.File,
                    ["bundleSHA256"] = _current.SHA256, ["bundleBytes"] = _current.Bytes,
                    ["manifestCRC"] = _current.Crc, ["assetName"] = _current.AssetNames[0],
                    ["declaredConservativeReservationBytes"] = _current.NativeReservationBytes,
                    ["allocatedBeforeLoad"] = Profiler.GetTotalAllocatedMemoryLong() };
                _rows.Add(_row); _measured = false;
                var request = AssetBundle.LoadFromFileAsync(Path.Combine(_root, _current.File), _current.Crc); Start(request);
                request.completed += operation =>
                {
                    // Acquire the returned bundle before any validation can throw, so failure cleanup owns it.
                    _bundle = request.assetBundle;
                    try
                    {
                        Completed(operation); if (_stopping) return;
                        Need(_bundle != null && _bundle.GetAllAssetNames().SequenceEqual(_current.AssetNames), "target bundle load or exact asset set failed");
                        _loadedBundleId = _bundle.GetEntityId().ToString();
                        _row["nativeBundleCRCLoadCompleted"] = true; _row["loadedBundleName"] = _bundle.name;
                        _row["loadedBundleId"] = _loadedBundleId; Write();
                    }
                    catch (Exception error) when (!(error is OutOfMemoryException)) { Fail(error); }
                };
            }
            void LoadTexture()
            {
                var request = _bundle.LoadAssetAsync<Texture>(_current.AssetNames[0]); Start(request);
                request.completed += operation =>
                {
                    _texture = request.asset as Texture;
                    try
                    {
                        // Record the actual callback result before any guard can
                        // reject it. Identity metadata never loads a source asset
                        // or serializes texture pixels/native backing buffers.
                        _row["nativeTextureGuardWitness"] = new JObject {
                            ["requestIsDone"] = request.isDone, ["requestedAssetName"] = _current.AssetNames[0],
                            ["requestAsset"] = DescribeNativeObject(request.asset), ["textureCast"] = DescribeNativeObject(_texture),
                            ["supportedTextureType"] = _texture is Texture2D || _texture is Cubemap,
                            ["bundle"] = DescribeNativeObject(_bundle), ["sourceAssetLoadedAsOracle"] = false,
                            ["scope"] = "Pre-guard callback witness only; not accepted target-built texture measurement." };
                        Completed(operation); if (_stopping) return;
                        Write();
                        Need(_texture != null, "native asset request returned null or an object that is not a Texture");
                        Need(_texture is Texture2D || _texture is Cubemap, "native asset request returned an unsupported Texture subtype");
                        // Contains also accepts serialized bundle objects in this
                        // Editor; it is not proof that an object is a project asset.
                        // Prove the actual CRC-checked request has returned a new
                        // native object without a project identity, then require
                        // its destruction by our bundle's real unload callback.
                        string textureId = _texture.GetEntityId().ToString();
                        string assetPath = AssetDatabase.GetAssetPath(_texture);
                        bool hasIdentity = AssetDatabase.TryGetGUIDAndLocalFileIdentifier(_texture, out string textureGuid, out long textureLocalId);
                        Need(!_baselineTextureIds.Contains(textureId), "bundle request reused a baseline live texture");
                        Need(string.IsNullOrEmpty(assetPath) && !AssetDatabase.IsMainAsset(_texture) && !AssetDatabase.IsSubAsset(_texture)
                            && (!hasIdentity || textureGuid == "00000000000000000000000000000000"),
                            "bundle request returned a texture with a project asset identity");
                        Need(_bundle != null && _bundle.GetEntityId().ToString() == _loadedBundleId
                            && ReferenceEquals(request.asset, _texture), "native bundle/request identity changed");
                        _row["nativeBundleOrigin"] = new JObject { ["nativeTextureId"] = textureId,
                            ["absentFromBaselineLiveTextures"] = true, ["projectAssetIdentityAbsent"] = true,
                            ["sameActualNativeRequestObject"] = true, ["crcAndShaBoundBundleId"] = _loadedBundleId,
                            ["assetDatabaseContains"] = AssetDatabase.Contains(_texture),
                            ["acceptedAfterActualUnloadDestructionOnly"] = true };
                        Need(_texture.width > 0 && _texture.height > 0 && _texture.mipmapCount > 0 && _texture.mipmapCount <= 32, "invalid actual texture dimensions/mips");
                        if (_texture is Texture2D image)
                        {
                            _row["streamingMipmaps"] = image.streamingMipmaps; _row["loadedMipmapLevel"] = image.loadedMipmapLevel;
                            Need(!image.streamingMipmaps || image.loadedMipmapLevel == 0, "partial streamed mip residency cannot prove full texture cost");
                        }
                        string format = _texture is Texture2D image2 ? image2.format.ToString() : ((Cubemap)_texture).format.ToString();
                        int faces = _texture is Cubemap ? 6 : 1; long bytes = 0; var mips = new JArray();
                        for (int mip = 0; mip < _texture.mipmapCount; mip++)
                        {
                            int width = Math.Max(1, _texture.width >> mip), height = Math.Max(1, _texture.height >> mip);
                            long level = checked((long)GraphicsFormatUtility.ComputeMipmapSize(width, height, _texture.graphicsFormat) * faces);
                            bytes = checked(bytes + level); mips.Add(new JObject { ["mip"] = mip, ["width"] = width, ["height"] = height, ["formatStorageBytes"] = level });
                        }
                        long native = Profiler.GetRuntimeMemorySizeLong(_texture);
                        Need(native > 0 && bytes > 0 && native <= DiagnosticCeilingBytes && bytes <= DiagnosticCeilingBytes, "native texture cost is unavailable or exceeds diagnostic ceiling");
                        _row["measurement"] = new JObject { ["width"] = _texture.width, ["height"] = _texture.height,
                            ["dimension"] = _texture.dimension.ToString(), ["faces"] = faces, ["format"] = format,
                            ["graphicsFormat"] = _texture.graphicsFormat.ToString(), ["mipmapCount"] = _texture.mipmapCount,
                            ["isReadable"] = _texture.isReadable, ["profilerTextureBytes"] = native, ["actualFormatMipStorageBytes"] = bytes,
                            ["allocatedAfterTextureLoad"] = Profiler.GetTotalAllocatedMemoryLong(),
                            ["reservedAfterTextureLoad"] = Profiler.GetTotalReservedMemoryLong(),
                            ["bundleObjectProfilerBytes"] = Profiler.GetRuntimeMemorySizeLong(_bundle), ["mips"] = mips,
                            ["nativeTextureId"] = textureId, ["sourceProjectAssetObject"] = false,
                            ["assetDatabaseContains"] = AssetDatabase.Contains(_texture) };
                        if (Combined) VerifyHistoricMeasurement((JObject)_row["measurement"]);
                        _measured = true; Write();
                    }
                    catch (Exception error) when (!(error is OutOfMemoryException)) { Fail(error); }
                };
            }
            void VerifyHistoricMeasurement(JObject actual)
            {
                var expected = (JObject)_historicRows[_current.Key]["measurement"];
                foreach (string field in new[] { "width", "height", "dimension", "faces", "format", "graphicsFormat", "mipmapCount", "isReadable", "actualFormatMipStorageBytes", "mips" })
                    Need(JToken.DeepEquals(actual[field], expected[field]), "target-built compressed metadata changed: " + _current.Key + "/" + field);
                Need(!actual.Value<bool>("isReadable"), "combined target texture unexpectedly readable");
                _row["historicalTargetMetadataExactlyEqual"] = true;
            }
            void HoldCurrent()
            {
                Need(_pending == null && _bundle != null && _texture != null && _measured, "cannot hold an incomplete native texture");
                Need(!_held.Any(value => value.BundleId == _loadedBundleId || ReferenceEquals(value.Texture, _texture)
                    || value.Texture.GetEntityId().ToString() == _texture.GetEntityId().ToString()), "duplicate native co-resident identity");
                _held.Add(new HeldTexture { Bundle = _bundle, Texture = _texture, Row = _row, BundleId = _loadedBundleId, Spec = _current });
                _maximumHeld = Math.Max(_maximumHeld, _held.Count);
                _bundle = null; _texture = null; _loadedBundleId = null; _current = null; _row = null; _measured = false; _index++;
                if (_index == _specs.Length)
                { _heldSince = EditorApplication.timeSinceStartup; _samplesAtHold = _processSampler.Snapshot().Value<long>("samples"); }
                Write();
            }
            void MeasureCombined()
            {
                Need(_held.Count == 14 && _nativeOperations == 0 && _pending == null, "full co-resident set is not owned");
                _holdFrames++;
                if (_holdFrames < 3 || EditorApplication.timeSinceStartup - _heldSince < .25) return;
                var native = AssetBundle.GetAllLoadedAssetBundles().ToDictionary(value => value.GetEntityId().ToString(), StringComparer.Ordinal);
                long textureBytes = 0, mipBytes = 0, bundleBytes = 0;
                foreach (var value in _held)
                {
                    Need(value.Bundle != null && value.Texture != null && native.ContainsKey(value.BundleId)
                        && value.Bundle.GetEntityId().ToString() == value.BundleId && !_baselineTextureIds.Contains(value.Texture.GetEntityId().ToString()),
                        "co-resident native ownership was lost");
                    textureBytes = checked(textureBytes + Profiler.GetRuntimeMemorySizeLong(value.Texture));
                    mipBytes = checked(mipBytes + value.Row["measurement"].Value<long>("actualFormatMipStorageBytes"));
                    bundleBytes = checked(bundleBytes + Profiler.GetRuntimeMemorySizeLong(value.Bundle));
                    value.Row["aliveInCombined14Set"] = true;
                }
                Need(textureBytes > 0 && textureBytes + bundleBytes <= Ceiling && mipBytes <= Ceiling, "observed co-resident object sum exceeds diagnostic ceiling");
                var sample = _processSampler.Snapshot();
                Need(sample.Value<long>("samples") > _samplesAtHold, "no process sample observed during full co-residency");
                Report["combinedResidency"] = new JObject { ["all14NativeTexturesAliveTogether"] = true,
                    ["all14NativeBundlesAliveTogether"] = true, ["textureCount"] = _held.Count, ["nativeRequestsPending"] = 0,
                    ["nativeTextureIds"] = new JArray(_held.Select(value => value.Texture.GetEntityId().ToString())),
                    ["nativeBundleIds"] = new JArray(_held.Select(value => value.BundleId)),
                    ["profilerTextureBytesSum"] = textureBytes, ["actualFormatMipStorageBytesSum"] = mipBytes,
                    ["bundleObjectProfilerBytesSum"] = bundleBytes, ["allocatedBytes"] = Profiler.GetTotalAllocatedMemoryLong(),
                    ["reservedBytes"] = Profiler.GetTotalReservedMemoryLong(), ["heldSeconds"] = EditorApplication.timeSinceStartup - _heldSince,
                    ["heldUpdateFrames"] = _holdFrames, ["processSamplesDuringFullSet"] = sample.Value<long>("samples") - _samplesAtHold,
                    ["sampledProcess"] = sample, ["gpuCompletionFenceMeasured"] = false };
                _combinedMeasured = true; Write();
            }
            void RestoreHeldForUnload()
            {
                Need(_pending == null && _bundle == null && _texture == null && _held.Count > 0, "held retirement overlaps native ownership");
                var value = _held[_held.Count - 1]; _held.RemoveAt(_held.Count - 1);
                _bundle = value.Bundle; _texture = value.Texture; _row = value.Row; _current = value.Spec;
                _loadedBundleId = value.BundleId; _releasingHeld = true;
            }
            static JObject DescribeNativeObject(Object value)
            {
                var row = new JObject { ["referenceNull"] = ReferenceEquals(value, null), ["unityNull"] = value == null,
                    ["managedType"] = ReferenceEquals(value, null) ? null : value.GetType().FullName };
                if (value == null) return row;
                try
                {
                    row["entityId"] = value.GetEntityId().ToString(); row["name"] = value.name;
                    row["hideFlags"] = value.hideFlags.ToString(); row["persistent"] = EditorUtility.IsPersistent(value);
                    row["assetDatabaseContains"] = AssetDatabase.Contains(value); row["assetPath"] = AssetDatabase.GetAssetPath(value);
                    row["mainAsset"] = AssetDatabase.IsMainAsset(value); row["subAsset"] = AssetDatabase.IsSubAsset(value);
                    bool identity = AssetDatabase.TryGetGUIDAndLocalFileIdentifier(value, out string guid, out long localId);
                    row["assetDatabaseIdentityAvailable"] = identity;
                    if (identity) { row["guid"] = guid; row["localId"] = localId.ToString(System.Globalization.CultureInfo.InvariantCulture); }
                    if (value is Texture texture)
                    {
                        row["observedUnacceptedTextureMetadata"] = new JObject { ["width"] = texture.width, ["height"] = texture.height,
                            ["dimension"] = texture.dimension.ToString(), ["mipmapCount"] = texture.mipmapCount,
                            ["graphicsFormat"] = texture.graphicsFormat.ToString(), ["isReadable"] = texture.isReadable,
                            ["format"] = texture is Texture2D image ? image.format.ToString() : texture is Cubemap cube ? cube.format.ToString() : null };
                    }
                }
                catch (Exception error) when (!(error is OutOfMemoryException)) { row["descriptionError"] = error.ToString(); }
                return row;
            }
            void Unload()
            {
                Need(!_unloading && _pending == null, "duplicate native unload"); _unloading = true;
                var request = _bundle.UnloadAsync(true); Start(request);
                request.completed += operation =>
                {
                    try
                    {
                        Completed(operation); _unloadCallbacks++;
                        Need(_texture == null && !AssetBundle.GetAllLoadedAssetBundles().Any(bundle => bundle.GetEntityId().ToString() == _loadedBundleId),
                            "owned native texture/bundle remained after actual UnloadAsync(true) callback");
                        _row["actualUnloadCompleted"] = true; _row["nativeTextureDestroyed"] = true;
                        _row["allocatedAfterUnload"] = Profiler.GetTotalAllocatedMemoryLong();
                    }
                    catch (Exception error) when (!(error is OutOfMemoryException)) { Fail(error); }
                    finally
                    {
                        _bundle = null; _texture = null; _loadedBundleId = null; _unloading = false; _measured = false;
                        if (!Combined) _index++; _releasingHeld = false; Write();
                    }
                };
            }
            void Finish()
            {
                Need(_pending == null && _nativeOperations == 0 && _bundle == null && _texture == null && _held.Count == 0, "native ownership not drained");
                if (_processSampler != null)
                {
                    _processSampler.Stop(); Report["sampledProcessHighwater"] = _processSampler.Snapshot();
                    var sampled = (JObject)Report["sampledProcessHighwater"];
                    if (sampled.Value<string>("error") != null || sampled.Value<long>("peakPrivateDeltaBytes") > Ceiling
                        || sampled.Value<long>("peakWorkingSetDeltaBytes") > Ceiling)
                        Fail(new InvalidOperationException("Final process sampler error or diagnostic ceiling exceeded."));
                }
                bool cleanupVerified = false;
                try
                {
                    var now = AssetBundle.GetAllLoadedAssetBundles().ToDictionary(bundle => bundle.GetEntityId().ToString(), bundle => bundle.name, StringComparer.Ordinal);
                    Need(now.Count == _baselineBundles.Count && _baselineBundles.All(pair => now.TryGetValue(pair.Key, out string name) && name == pair.Value), "baseline loaded bundle identities changed");
                    foreach (var pair in _inputs) Need(File.Exists(pair.Key) && Hash(pair.Key) == pair.Value, "bound input/settings changed: " + pair.Key);
                    Need(SceneManager.sceneCount == _scenes.Count && _scenes.All(before => before.scene.IsValid()
                        && before.scene.isLoaded == before.loaded && before.scene.isDirty == before.dirty)
                        && (!_active.IsValid() || SceneManager.GetActiveScene() == _active) && Selection.objects.SequenceEqual(_selection), "original scene/selection state changed");
                    cleanupVerified = true;
                }
                catch (Exception error) when (!(error is OutOfMemoryException))
                { Fail(error); Report["cleanupValidationError"] = error.ToString(); }
                bool complete = !_stopping && _index == _specs.Length && _rows.Count == _specs.Length
                    && cleanupVerified && _rows.All(row => row["measurement"] is JObject && row["nativeBundleOrigin"] is JObject
                        && row.Value<bool>("actualUnloadCompleted") && row.Value<bool>("nativeTextureDestroyed"));
                if (Combined) complete = complete && _combinedMeasured && _maximumHeld == 14 && _unloadCallbacks == 14
                    && _rows.All(row => row.Value<bool>("historicalTargetMetadataExactlyEqual") && row.Value<bool>("aliveInCombined14Set"));
                Report["status"] = complete ? (Combined ? "PASS_NATIVE_COMBINED14_TEXTURE_RESIDENCY_ONLY" : "PASS_NATIVE_TEXTURE_MEASUREMENT_ONLY") : "FAIL";
                if (Combined) Report["maximumNativeTexturesHeldTogether"] = _maximumHeld;
                Report["finishedUtc"] = DateTime.UtcNow.ToString("o"); Report["maximumConcurrentNativeOperations"] = _maximumNativeOperations;
                Report["actualUnloadCallbacks"] = _unloadCallbacks; Report["baselineAllocatedBytes"] = _baselineAllocated;
                Report["peakEditorAllocatedBytes"] = _peakAllocated; Report["peakPositiveAllocatedDeltaBytes"] = _peakDelta;
                Report["cleanup"] = new JObject { ["allOwnedNativeRequestsDrained"] = true,
                    ["actualLoadedTextureBundleNames"] = new JArray(AssetBundle.GetAllLoadedAssetBundles()
                        .Where(bundle => !_baselineBundles.ContainsKey(bundle.GetEntityId().ToString())).Select(bundle => bundle.name)),
                    ["baselineBundleIdentitiesInputsSettingsScenesVerified"] = cleanupVerified };
                Report["limitations"] = new JArray("Windows64 native target only; no WebGL compressed-format fallback or browser heap acceptance.",
                    "Profiler texture bytes and graphics-format mip storage are distinct observations; neither is a measured total GPU/process/WASM bound.",
                    "Editor allocated delta can include unrelated engine work and is sampled at updates/callbacks; native allocations cannot be preempted.",
                    "No resolution/import/source changes, forced GC, renderer changes, production scene wiring, or runtime96MiB policy changes.");
                if (Combined)
                {
                    ((JArray)Report["limitations"]).Add("Historical SHA-identical Win64 bundles and original texture/meta bytes only; stale producer is not renewed or asserted current.");
                    ((JArray)Report["limitations"]).Add("Co-resident load/asset/decompression interval sampled on this D3D11 Editor device; no GPU completion fence, inside-allocation peak, WebGL fallback, driver total, or runtime96MiB admission proof.");
                    ((JArray)Report["limitations"]).Add("192MiB is an explicit observed diagnostic ceiling with one owned native operation at a time including actual unload callbacks; it is not a process allocator or GPU budget.");
                }
                Write(); Done = true;
            }
            public void Write()
            {
                Directory.CreateDirectory(Path.GetDirectoryName(ReportPath));
                Report["pendingNativeOperation"] = _pending != null; Report["currentTextureIndex"] = _index;
                File.WriteAllText(ReportPath, Report.ToString() + "\n");
            }
        }
    }
}
#endif
