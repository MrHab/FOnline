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
using UnityEngine.Profiling;

namespace RealmOfAshes.EditorTools
{
    /// <summary>One owned native batch: frame counter, small real bundles, two saved heavy sectors, then their actual cache lifecycle.</summary>
    public static class RoaPreparedMapNativeAdmissionRunner
    {
        static JObject _report;
        static string _path, _phase, _oldManifest, _oldRoot;
        static readonly Dictionary<string, string> Inputs = new Dictionary<string, string>(StringComparer.Ordinal);
        static double _deadline, _nextLog;
        static bool _locked, _running;
        static long _peakAllocated, _peakReserved;
        static void Need(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
        static string Hash(string path)
        {
            using var sha = SHA256.Create(); using var file = File.OpenRead(path);
            return BitConverter.ToString(sha.ComputeHash(file)).Replace("-", "").ToLowerInvariant();
        }
        static void Write() => File.WriteAllText(_path, _report.ToString() + "\n");
        static void Phase(string phase, double seconds)
        {
            _phase = phase; _deadline = EditorApplication.timeSinceStartup + seconds;
            _report["phase"] = phase; Write(); Debug.Log("[PREPARED MAP NATIVE] " + phase);
        }
        public static void Run() => Begin(true);
        /// <summary>Continue after a separately verified cache-only run without repeating unrelated passing unit probes.</summary>
        public static void RunPublicationAndPublished() => Begin(false);
        static void Begin(bool includeInitialChecks)
        {
            try
            {
                Need(Application.isBatchMode && !_running && !EditorApplication.isPlayingOrWillChangePlaymode
                    && !EditorApplication.isCompiling && !EditorApplication.isUpdating && !BuildPipeline.isBuildingPlayer,
                    "Combined native admission requires an idle owned batch.");
                Need(EditorUserBuildSettings.activeBuildTarget == BuildTarget.StandaloneWindows64,
                    "Combined native admission requires explicit -buildTarget Win64.");
                Directory.CreateDirectory("Logs/game-quality-goal");
                _path = "Logs/game-quality-goal/prepared-map-native-admission-" + Guid.NewGuid().ToString("N") + ".json";
                Inputs.Clear();
                foreach (string path in new[] {
                    "Assets/Scripts/Game/RoaWorldMapPreparedRenderCache.cs", "Assets/Scripts/Game/RoaWorldMapPreparedRenderCatalog.cs",
                    "Assets/Scripts/Game/RoaWebGlFrameWindow.cs", "Assets/Editor/RoaWebGlFrameWindowProbe.cs",
                    "Assets/Editor/RoaWorldMapPreparedRenderCacheProbe.cs", "Assets/Editor/RoaWorldMapPreparedRenderCacheProbe.Http.cs",
                    "Assets/Editor/RoaWorldMapPreparedArchitectureAuthoring.cs",
                    "Assets/Editor/RoaWorldMapPreparedArchitectureAuthoring.Extraction.cs", "Assets/Editor/RoaWorldMapPreparedArchitectureAuthoringProbe.cs",
                    "Assets/Editor/RoaWorldMapExactRenderChunkBaker.cs", "Assets/Editor/RoaPreparedRenderBundleBuildPolicy.cs",
                    "Assets/Editor/RoaWorldMapWebGlSceneBudget.cs", "Assets/Editor/RoaPreparedMapNativeAdmissionRunner.cs" })
                { Need(File.Exists(path), "Missing combined proof source: " + path); Inputs.Add(path, Hash(path)); }
                _report = new JObject { ["schema"] = "roa.preparedMapNativeAdmission.v1", ["status"] = "RUNNING",
                    ["startedUtc"] = DateTime.UtcNow.ToString("o"), ["target"] = EditorUserBuildSettings.activeBuildTarget.ToString(),
                    ["sourceHashes"] = JObject.FromObject(Inputs), ["steps"] = new JArray(),
                    ["productionMapAccepted"] = false, ["browserOrMobileAccepted"] = false, ["actualFpsMeasured"] = false };
                _report["unitAndSmallNativeTestsExecutedInThisBatch"] = includeInitialChecks;
                _peakAllocated = Profiler.GetTotalAllocatedMemoryLong(); _peakReserved = Profiler.GetTotalReservedMemoryLong();
                _report["editorProfilerBaseline"] = new JObject { ["allocatedBytes"] = _peakAllocated, ["reservedBytes"] = _peakReserved };
                _running = true; _nextLog = 0; EditorApplication.LockReloadAssemblies(); _locked = true;
                _oldManifest = Environment.GetEnvironmentVariable("ROA_PREPARED_RENDER_PROBE_MANIFEST");
                _oldRoot = Environment.GetEnvironmentVariable("ROA_PREPARED_RENDER_PROBE_ROOT");
                EditorApplication.update += Tick;
                if (includeInitialChecks)
                {
                    ((JArray)_report["steps"]).Add(new JObject { ["step"] = "frame-window-behaviour", ["result"] = RoaWebGlFrameWindowProbe.Verify() });
                    ((JArray)_report["steps"]).Add(new JObject { ["step"] = "prepared-catalog-behaviour", ["result"] = RoaWorldMapPreparedArchitectureAuthoringProbe.Verify() });
                    Phase("native-small-bundle-lifecycle", 400);
                    RoaWorldMapPreparedRenderCacheProbe.BeginNativeFixtureProbe(false);
                }
                else
                {
                    Phase("publish-two-heavy-saved-sectors", 3700);
                    RoaWorldMapPreparedArchitectureAuthoring.PublishTwoHeavyForActiveTarget();
                }
            }
            catch (Exception error) { Fail(error); }
        }
        static void Record(string step, string path)
        {
            Need(File.Exists(path), "Missing terminal child report: " + path);
            ((JArray)_report["steps"]).Add(new JObject { ["step"] = step, ["path"] = path, ["sha256"] = Hash(path),
                ["status"] = JObject.Parse(File.ReadAllText(path)).Value<string>("status") });
        }
        static void Tick()
        {
            if (!_running) return;
            try
            {
                _peakAllocated = Math.Max(_peakAllocated, Profiler.GetTotalAllocatedMemoryLong());
                _peakReserved = Math.Max(_peakReserved, Profiler.GetTotalReservedMemoryLong());
                Need(EditorApplication.timeSinceStartup < _deadline, "Combined admission exceeded the phase deadline: " + _phase);
                if (EditorApplication.timeSinceStartup >= _nextLog)
                { _nextLog = EditorApplication.timeSinceStartup + 30; Debug.Log("[PREPARED MAP NATIVE] waiting " + _phase); }
                if (_phase == "native-small-bundle-lifecycle")
                {
                    if (RoaWorldMapPreparedRenderCacheProbe.IsRunning) return;
                    Record(_phase, RoaWorldMapPreparedRenderCacheProbe.CurrentReportPath);
                    Need(RoaWorldMapPreparedRenderCacheProbe.LastSucceeded, "Small actual-native cache proof failed.");
                    Phase("publish-two-heavy-saved-sectors", 3700);
                    RoaWorldMapPreparedArchitectureAuthoring.PublishTwoHeavyForActiveTarget();
                }
                else if (_phase == "publish-two-heavy-saved-sectors")
                {
                    if (RoaWorldMapPreparedArchitectureAuthoring.IsRunning) return;
                    Record(_phase, RoaWorldMapPreparedArchitectureAuthoring.CurrentReportPath);
                    Need(RoaWorldMapPreparedArchitectureAuthoring.LastSucceeded, "Saved two-heavy publication failed.");
                    string manifest = RoaWorldMapPreparedArchitectureAuthoring.CurrentManifestPath;
                    var doc = RoaWorldMapPreparedRenderCatalog.Parse(File.ReadAllText(manifest));
                    bool rejected = false;
                    try { RoaWorldMapPreparedRenderCatalog.Validate(doc, true); }
                    catch (InvalidOperationException) { rejected = true; }
                    Need(rejected && doc.SourceZoneCount == 2 && !doc.FarReady && !doc.BaseBudgetVerified,
                        "Partial publication incorrectly passed production admission.");
                    ((JArray)_report["steps"]).Add(new JObject { ["step"] = "two-sector-production-gate", ["status"] = "PASS_REJECTED_INCOMPLETE_PUBLICATION",
                        ["manifest"] = manifest, ["sha256"] = Hash(manifest), ["chunks"] = doc.Chunks.Length });
                    Environment.SetEnvironmentVariable("ROA_PREPARED_RENDER_PROBE_MANIFEST", Path.GetFullPath(manifest));
                    Environment.SetEnvironmentVariable("ROA_PREPARED_RENDER_PROBE_ROOT", Path.GetFullPath(RoaWorldMapPreparedArchitectureAuthoring.CurrentBundleRoot));
                    Phase("native-two-heavy-published-lifecycle", 400);
                    RoaWorldMapPreparedRenderCacheProbe.BeginPublishedProbe(false);
                }
                else if (_phase == "native-two-heavy-published-lifecycle")
                {
                    if (RoaWorldMapPreparedRenderCacheProbe.IsRunning) return;
                    Record(_phase, RoaWorldMapPreparedRenderCacheProbe.CurrentReportPath);
                    Need(RoaWorldMapPreparedRenderCacheProbe.LastSucceeded, "Published two-heavy actual-native proof failed.");
                    Need(Inputs.All(pair => File.Exists(pair.Key) && Hash(pair.Key) == pair.Value), "A tested source changed during native admission.");
                    Need(RoaWorldMapPreparedRenderCache.GlobalAccountedBytes == 0 && RoaWorldMapPreparedRenderCache.GlobalNativeOperations == 0
                        && RoaWorldMapPreparedRenderCache.GlobalRetirementJobs == 0, "Native proof ownership did not drain.");
                    _report["testedInputsUnchanged"] = true; _report["status"] = "PASS_NATIVE_VERTICAL_FOUNDATION_ONLY";
                    _report["remaining"] = new JArray("All197 architecture publication", "Source-derived far geometry and independent visual acceptance",
                        "Measured saved base/far dependency closure", "Production runtime camera selection and atomic far/near switching",
                        "Matching full WebGL map open, close, reopen, desktop/mobile and actual FPS/memory");
                    Finish(0);
                }
            }
            catch (Exception error) { Fail(error); }
        }
        static void Fail(Exception error)
        {
            Debug.LogException(error);
            if (_report != null) { _report["status"] = "FAIL"; _report["error"] = error.ToString(); }
            Finish(1);
        }
        static void Finish(int code)
        {
            _running = false; EditorApplication.update -= Tick;
            Environment.SetEnvironmentVariable("ROA_PREPARED_RENDER_PROBE_MANIFEST", _oldManifest);
            Environment.SetEnvironmentVariable("ROA_PREPARED_RENDER_PROBE_ROOT", _oldRoot);
            if (_report != null)
            {
                _report["finishedUtc"] = DateTime.UtcNow.ToString("o");
                _report["editorProfilerPeak"] = new JObject { ["allocatedBytes"] = _peakAllocated, ["reservedBytes"] = _peakReserved,
                    ["scope"] = "Unity Editor profiler at update boundaries across all phases; not an OS, GPU, WASM or WebGL player memory bound" };
                Write(); Debug.Log("[PREPARED MAP NATIVE] terminal " + _path);
            }
            if (_locked) { _locked = false; EditorApplication.UnlockReloadAssemblies(); }
            if (Application.isBatchMode) EditorApplication.Exit(code);
        }
    }
}
#endif
