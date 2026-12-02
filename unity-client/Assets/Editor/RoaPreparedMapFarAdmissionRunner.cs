#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Owned batch wrapper for the real far-geometry probe; no scene publication or production admission.</summary>
    public static class RoaPreparedMapFarAdmissionRunner
    {
        static readonly Dictionary<string, string> Inputs = new Dictionary<string, string>(StringComparer.Ordinal);
        static readonly List<(Scene scene, bool loaded, bool dirty)> Scenes = new List<(Scene, bool, bool)>();
        static JObject _report;
        static string _path;
        static Object[] _selection;
        static Scene _active;
        static bool _running, _locked;
        static double _deadline, _nextLog;

        static void Need(bool value, string message)
        { if (!value) throw new InvalidOperationException("Far native admission: " + message); }
        static string Hash(string path)
        {
            using var sha = SHA256.Create(); using var stream = File.OpenRead(path);
            return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
        }
        static void Write() => File.WriteAllText(_path, _report.ToString() + "\n");

        public static void RunTwoHeavy()
        {
            try
            {
                Need(Application.isBatchMode && !_running && !EditorApplication.isCompiling && !EditorApplication.isUpdating
                    && !EditorApplication.isPlayingOrWillChangePlaymode && !BuildPipeline.isBuildingPlayer,
                    "an idle owned Edit-mode batch is required");
                Need(EditorUserBuildSettings.activeBuildTarget == BuildTarget.StandaloneWindows64,
                    "explicit -buildTarget Win64 is required");
                Directory.CreateDirectory("Logs/game-quality-goal");
                _path = "Logs/game-quality-goal/prepared-map-far-native-admission-" + Guid.NewGuid().ToString("N") + ".json";
                Inputs.Clear(); Scenes.Clear();
                foreach (string path in new[] {
                    "Assets/Editor/RoaWorldMapFarArchitectureBaker.cs", "Assets/Editor/RoaWorldMapFarArchitectureBaker.Certificate.cs",
                    "Assets/Editor/RoaWorldMapFarArchitectureProbe.cs", "Assets/Editor/RoaPreparedMapFarAdmissionRunner.cs",
                    "Assets/Editor/RoaWorldMapPreparedArchitectureAuthoring.cs", "Assets/Editor/RoaWorldMapPreparedArchitectureAuthoring.Extraction.cs",
                    "Assets/Editor/RoaWorldMapWebGlSceneBudget.cs", "Assets/Scenes/Kromka/KromkaGlobalMap.unity",
                    "Assets/Art/Kromka/WorldSectorSurfaces/z_10_07.asset", "Assets/Art/Kromka/WorldSectorSurfaces/z_15_10.asset",
                    "Assets/Resources/RealmOfAshes/WorldMapHeightCatalog.json", "Assets/Resources/RealmOfAshes/WorldMapPackedHeightCatalog.json" })
                { Need(File.Exists(path), "missing proof input: " + path); Inputs.Add(path, Hash(path)); }
                foreach (string path in Directory.GetFiles("ProjectSettings").OrderBy(value => value, StringComparer.Ordinal))
                    Inputs.Add(path, Hash(path));
                for (int i = 0; i < SceneManager.sceneCount; i++)
                { var scene = SceneManager.GetSceneAt(i); Scenes.Add((scene, scene.isLoaded, scene.isDirty)); }
                _active = SceneManager.GetActiveScene(); _selection = Selection.objects;
                _report = new JObject { ["schema"] = "roa.preparedMapFarNativeAdmission.v1", ["status"] = "RUNNING",
                    ["startedUtc"] = DateTime.UtcNow.ToString("o"), ["sourceHashes"] = JObject.FromObject(Inputs),
                    ["requestedMapDeviation"] = Environment.GetEnvironmentVariable("ROA_FAR_MAX_MAP_DEVIATION"),
                    ["requestedOutputByteCap"] = Environment.GetEnvironmentVariable("ROA_FAR_MAX_OUTPUT_BYTES"),
                    ["productionMapAccepted"] = false, ["browserOrMobileAccepted"] = false, ["actualFpsMeasured"] = false };
                _running = true; _deadline = EditorApplication.timeSinceStartup + 7300; _nextLog = 0;
                EditorApplication.LockReloadAssemblies(); _locked = true;
                EditorApplication.update += Tick; Write();
                RoaWorldMapFarArchitectureProbe.RunTwoHeavy();
            }
            catch (Exception error) { Finish(error); }
        }
        static void Tick()
        {
            if (!_running) return;
            try
            {
                Need(EditorApplication.timeSinceStartup < _deadline, "probe exceeded its owned batch deadline");
                if (EditorApplication.timeSinceStartup >= _nextLog)
                { _nextLog = EditorApplication.timeSinceStartup + 30; Debug.Log("[FAR NATIVE ADMISSION] waiting " + RoaWorldMapFarArchitectureProbe.CurrentReportPath); }
                if (RoaWorldMapFarArchitectureProbe.IsRunning) return;
                string child = RoaWorldMapFarArchitectureProbe.CurrentReportPath;
                Need(File.Exists(child), "missing terminal child report");
                var result = JObject.Parse(File.ReadAllText(child));
                _report["probe"] = new JObject { ["path"] = child, ["sha256"] = Hash(child), ["status"] = result.Value<string>("status") };
                Need(RoaWorldMapFarArchitectureProbe.LastSucceeded, "actual far-geometry probe failed");
                Need(result.Value<bool>("twoHeavySourceGeometryVerified") && result.Value<bool>("previewClosed"),
                    "actual two-heavy source coverage or owned preview cleanup is missing");
                var rows = (JArray)result["sourceRows"];
                _report["measuredSources"] = rows.Count;
                _report["reducedSources"] = rows.Count(row => row["certificate"].Value<bool>("ReductionAchieved"));
                _report["sourceRawBytes"] = rows.Sum(row => row["certificate"].Value<long>("SourceRawBytes"));
                _report["outputRawBytes"] = rows.Sum(row => row["certificate"].Value<long>("OutputRawBytes"));
                Finish(null);
            }
            catch (Exception error) { Finish(error); }
        }
        static void Finish(Exception error)
        {
            _running = false; EditorApplication.update -= Tick;
            try
            {
                Need(Inputs.All(pair => File.Exists(pair.Key) && Hash(pair.Key) == pair.Value), "a proof input changed");
                Need(SceneManager.sceneCount == Scenes.Count && Scenes.All(before => before.scene.IsValid()
                    && before.scene.isLoaded == before.loaded && before.scene.isDirty == before.dirty), "original scene state changed");
                Need(!_active.IsValid() || SceneManager.GetActiveScene() == _active, "original active scene changed");
                Need(_selection == null || Selection.objects.SequenceEqual(_selection), "original selection changed");
                if (_report != null) _report["inputsAndEditorStateUnchanged"] = true;
            }
            catch (Exception cleanup) { error = error == null ? cleanup : new AggregateException(error, cleanup); }
            if (_report != null)
            {
                _report["status"] = error == null ? "PASS_SCOPED_NATIVE_FAR_GEOMETRY_ONLY" : "FAIL";
                _report["error"] = error?.ToString(); _report["finishedUtc"] = DateTime.UtcNow.ToString("o");
                _report["limitations"] = new JArray("No production projection or far/base memory budget is accepted by this probe.",
                    "Exact-attribute reduction may be zero; a geometric PASS does not imply a useful far representation.",
                    "No197-sector publication, runtime integration, WebGL build, rendered visual acceptance or FPS measurement.");
                Write(); Debug.Log("[FAR NATIVE ADMISSION] terminal " + _path);
            }
            if (error != null) Debug.LogException(error);
            if (_locked) { _locked = false; EditorApplication.UnlockReloadAssemblies(); }
            if (Application.isBatchMode) EditorApplication.Exit(error == null ? 0 : 1);
        }
    }
}
#endif
