#if UNITY_EDITOR
using System;
using System.IO;
using System.Security.Cryptography;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

namespace RealmOfAshes.EditorTools
{
    // Explicit one-shot authoring job. No player build, scheduled work, or gate replacement.
    public static class RoaStvorOverviewPublicationBatch
    {
        const string Output = "Logs/StvorVisualPilot/overview-height-packed-batch.json";
        const string Scene = "Assets/Scenes/Kromka/KromkaGlobalMap.unity";
        const string HeightReport = "Logs/game-quality-goal/world-map-height-catalog/bake.json";
        const string PackedReport = "Logs/game-quality-goal/packed-map-height-publication.json";
        static JObject _report;
        static string _heightStarted, _sceneHash;
        static double _deadline, _nextProgress;
        static bool _closed;
        static void Need(bool ok, string message) { if (!ok) throw new InvalidOperationException(message); }
        static string Hash(string path)
        { using var sha = SHA256.Create(); using var file = File.OpenRead(path); return BitConverter.ToString(sha.ComputeHash(file)).Replace("-", "").ToLowerInvariant(); }
        static void Write() { Directory.CreateDirectory(Path.GetDirectoryName(Output)); File.WriteAllText(Output, _report.ToString()); }
        public static void Run() => RunInternal(true);
        // Resume only the post-save gates when the ordinary civic refresh already succeeded.
        public static void ContinueSavedOverview() => RunInternal(false);
        static void RunInternal(bool refresh)
        {
            try
            {
                Need(Application.isBatchMode && !EditorApplication.isPlayingOrWillChangePlaymode && !BuildPipeline.isBuildingPlayer,
                    "Explicit idle batch editor required");
                Need(EditorUserBuildSettings.activeBuildTarget == BuildTarget.WebGL, "Launch with -buildTarget WebGL before authoring");
                Need(_report == null, "Batch already started");
                _report = new JObject { ["status"] = "RUNNING", ["startedUtc"] = DateTime.UtcNow.ToString("o"),
                    ["playerBuildStarted"] = false, ["target"] = "WebGL", ["phase"] = "overview",
                    ["sceneSHA256Before"] = Hash(Scene), ["refreshOverview"] = refresh }; Write();
                if (refresh) RoaStvorOverviewMaterialFrame.RefreshAndVerifySavedStvorOverviewInEditor();
                else
                {
                    UnityEditor.SceneManagement.EditorSceneManager.OpenScene(Scene);
                    RoaStvorOverviewMaterialFrame.VerifySavedStvorOverviewInEditor();
                }
                _sceneHash = Hash(Scene); _report["sceneSHA256After"] = _sceneHash;
                _report["overview"] = RoaStvorOverviewMaterialFrame.LastProof.DeepClone();
                Debug.Log("[STVOR PUBLICATION] overview saved and reloaded; checking picking freshness");
                bool heightCurrent = false;
                try { RoaWorldMapHeightCatalogAuthoring.ValidatePlayInputs(); heightCurrent = true; }
                catch (InvalidOperationException error) { _report["heightFreshnessBefore"] = error.Message; }
                if (heightCurrent) { _report["heightRebakeRequired"] = false; PublishPacked(); return; }
                _report["heightRebakeRequired"] = true; _report["phase"] = "height-bake"; Write();
                RoaWorldMapHeightCatalogAuthoring.BakeSequential();
                var started = JObject.Parse(File.ReadAllText(HeightReport));
                Need((string)started["status"] == "RUNNING" && (string)started["sourceSceneSHA256"] == _sceneHash,
                    "Height job did not start against the saved overview");
                _heightStarted = (string)started["startedUtc"];
                Need(!string.IsNullOrEmpty(_heightStarted), "New height job timestamp missing");
                _deadline = EditorApplication.timeSinceStartup + 7200;
                _nextProgress = 0;
                EditorApplication.update += PollHeight;
                AssemblyReloadEvents.beforeAssemblyReload += Interrupted;
                EditorApplication.quitting += Interrupted;
            }
            catch (Exception error) { Finish(error); }
        }
        static void PollHeight()
        {
            try
            {
                Need(EditorApplication.timeSinceStartup < _deadline, "Height job exceeded two-hour bound");
                var child = JObject.Parse(File.ReadAllText(HeightReport));
                Need((string)child["startedUtc"] == _heightStarted && (string)child["sourceSceneSHA256"] == _sceneHash,
                    "Height receipt was replaced by a foreign/stale job");
                string status = (string)child["status"];
                if (status == "RUNNING")
                {
                    if (EditorApplication.timeSinceStartup >= _nextProgress)
                    {
                        Debug.Log("[STVOR PUBLICATION] height " + child["phase"] + " " + child["completedSourceAssetsInPhase"] + "/" + child["sourceAssets"]);
                        _nextProgress = EditorApplication.timeSinceStartup + 30;
                    }
                    return;
                }
                Need(status == "PASS_PUBLISHED" && (bool?)child["catalogPublished"] == true
                    && (bool?)child["fullGeometryAndPayloadGate"] == true, "Height authoring failed: " + child);
                Need(Hash(Scene) == _sceneHash, "Overview changed during height authoring");
                _report["height"] = child.DeepClone(); Write();
                Unsubscribe(); PublishPacked();
            }
            catch (Exception error) { Finish(error); }
        }
        static void PublishPacked()
        {
            _report["phase"] = "packed-webgl"; Write();
            Debug.Log("[STVOR PUBLICATION] publishing WebGL packed picking through ordinary full gates");
            // This method performs the full height/source gate before packing and validates its publication on return.
            RoaWorldMapPackedHeightAuthoring.BakeWebGl();
            var child = JObject.Parse(File.ReadAllText(PackedReport));
            Need((string)child["status"] == "PASS_OFFLINE_PUBLICATION" && (string)child["target"] == "WebGL",
                "Packed publication did not pass");
            Need(Hash(Scene) == _sceneHash, "Overview changed during packed publication");
            _report["packed"] = child; Finish(null);
        }
        static void Interrupted() { if (!_closed) Finish(new InvalidOperationException("Batch interrupted by editor reload/quit")); }
        static void Unsubscribe()
        { EditorApplication.update -= PollHeight; AssemblyReloadEvents.beforeAssemblyReload -= Interrupted; EditorApplication.quitting -= Interrupted; }
        static void Finish(Exception error)
        {
            if (_closed) return; _closed = true; Unsubscribe();
            if (_report == null) _report = new JObject();
            _report["status"] = error == null ? "PASS_OVERVIEW_HEIGHT_PACKED_WEBGL" : "FAIL";
            _report["finishedUtc"] = DateTime.UtcNow.ToString("o");
            if (error != null) { _report["error"] = error.ToString(); Debug.LogException(error); }
            Write(); Debug.Log("[STVOR PUBLICATION] " + _report["status"]);
            EditorApplication.Exit(error == null ? 0 : 1);
        }
    }
}
#endif
