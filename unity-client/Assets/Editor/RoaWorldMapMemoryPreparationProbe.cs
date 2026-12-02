#if UNITY_EDITOR
using System;
using System.IO;
using System.Reflection;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Runs the independent preparation policy and real native picking-bundle ownership probes.</summary>
    public static class RoaWorldMapMemoryPreparationProbe
    {
        static JObject _overlayPublication;
        static string _overlayReportPath;
        static double _overlayDeadline;
        static readonly FieldInfo OverlayJob = typeof(RoaWorldMapStaticOverlayAuthoring)
            .GetField("_job", BindingFlags.Static | BindingFlags.NonPublic);

        /// <summary>Refresh only the derived overlay after a height publication; keep height binaries and scenes intact.</summary>
        public static void PublishStaticOverlayOnly()
        {
            if (!Application.isBatchMode || EditorApplication.isPlayingOrWillChangePlaymode || _overlayPublication != null)
                throw new InvalidOperationException("Use a separate idle batch Editor for static overlay publication.");
            _overlayReportPath = "Logs/game-quality-goal/static-overlay-refresh-" + Guid.NewGuid().ToString("N") + ".json";
            _overlayPublication = new JObject { ["status"] = "RUNNING", ["startedUtc"] = DateTime.UtcNow.ToString("o"),
                ["sceneSaved"] = false, ["heightsRebuilt"] = false, ["runtimeOrWebGlVerified"] = false };
            Directory.CreateDirectory(Path.GetDirectoryName(_overlayReportPath));
            try
            {
                if (OverlayJob == null || OverlayJob.GetValue(null) != null)
                    throw new InvalidOperationException("Static overlay producer is unavailable or already running.");
                RoaWorldMapStaticOverlayAuthoring.Bake();
                var job = OverlayJob.GetValue(null) ?? throw new InvalidOperationException("Overlay bake did not start.");
                _overlayPublication["bakeReport"] = (string)job.GetType().GetField("ReportPath").GetValue(job);
                _overlayDeadline = EditorApplication.timeSinceStartup + 1260;
                File.WriteAllText(_overlayReportPath, _overlayPublication.ToString() + "\n");
                EditorApplication.update += StaticOverlayPublicationTick;
            }
            catch (Exception error) { FinishStaticOverlayPublication(error); }
        }
        static void StaticOverlayPublicationTick()
        {
            try
            {
                if (EditorApplication.timeSinceStartup > _overlayDeadline)
                    throw new TimeoutException("Static overlay publication did not terminate.");
                if (OverlayJob.GetValue(null) != null) return;
                var baked = JObject.Parse(File.ReadAllText((string)_overlayPublication["bakeReport"]));
                if ((string)baked["status"] != "PASS")
                    throw new InvalidOperationException("Static overlay producer failed: " + baked);
                RoaWorldMapStaticOverlayAuthoring.ValidateFresh();
                _overlayPublication["freshnessValidated"] = true;
                FinishStaticOverlayPublication(null);
            }
            catch (Exception error) { FinishStaticOverlayPublication(error); }
        }
        static void FinishStaticOverlayPublication(Exception error)
        {
            EditorApplication.update -= StaticOverlayPublicationTick;
            _overlayPublication["status"] = error == null ? "PASS_STATIC_OVERLAY_PUBLICATION_ONLY" : "FAIL";
            _overlayPublication["finishedUtc"] = DateTime.UtcNow.ToString("o");
            _overlayPublication["updateCallbackRemoved"] = true;
            if (error != null) { _overlayPublication["error"] = error.ToString(); Debug.LogException(error); }
            File.WriteAllText(_overlayReportPath, _overlayPublication.ToString() + "\n");
            Debug.Log("[STATIC OVERLAY PUBLICATION] " + _overlayReportPath);
            EditorApplication.Exit(error == null ? 0 : 1);
        }

        public static void DiagnosePackedPublicationCrc()
        {
            var report = new JObject { ["atUtc"] = DateTime.UtcNow.ToString("o"), ["status"] = "RUNNING", ["rows"] = new JArray() };
            try
            {
                string json = File.ReadAllText(RealmOfAshes.World.RoaWorldMapPackedHeightCatalog.CatalogAssetPath);
                var parsed = RealmOfAshes.World.RoaWorldMapPackedHeightCatalog.Parse(json);
                var raw = JObject.Parse(json); var receipt = JObject.Parse(File.ReadAllText("Assets/Art/Kromka/PackedMapHeights/publication.json"));
                var sample = new RealmOfAshes.World.RoaWorldMapPackedHeightCatalog.Entry { Crc = uint.MaxValue };
                report["jsonUtilityMaxUintRoundtrip"] = JsonUtility.FromJson<RealmOfAshes.World.RoaWorldMapPackedHeightCatalog.Entry>(JsonUtility.ToJson(sample)).Crc;
                foreach (JObject output in (JArray)receipt["outputs"])
                {
                    string bundle = (string)output["bundle"], destination = "Assets/StreamingAssets/KromkaPackedMapHeights/WebGL/" + bundle;
                    var entry = parsed.Entries.Single(value => value.BundleFile == bundle);
                    var rawEntry = ((JArray)raw["Entries"]).OfType<JObject>().Single(value => (string)value["BundleFile"] == bundle);
                    bool relativeOk = BuildPipeline.GetCRCForAssetBundle(destination, out uint relativeCrc);
                    bool absoluteOk = BuildPipeline.GetCRCForAssetBundle(Path.GetFullPath(destination), out uint absoluteCrc);
                    string staged = Directory.GetFiles("Library/PackedMapHeightBundles/WebGL", bundle, SearchOption.AllDirectories).Single();
                    bool stageOk = BuildPipeline.GetCRCForAssetBundle(staged, out uint stageCrc);
                    ((JArray)report["rows"]).Add(new JObject { ["bundle"] = bundle, ["parsedCrc"] = entry.Crc, ["rawCrc"] = (uint)rawEntry["Crc"], ["receiptCrc"] = (uint)output["crc"],
                        ["relativeOk"] = relativeOk, ["relativeCrc"] = relativeCrc, ["absoluteOk"] = absoluteOk, ["absoluteCrc"] = absoluteCrc, ["stageOk"] = stageOk, ["stageCrc"] = stageCrc,
                        ["fileLengthMatches"] = new FileInfo(destination).Length == (long)output["bundleBytes"], ["fileShaMatches"] = Hash(destination) == (string)output["bundleSHA256"] });
                }
                report["status"] = "DIAGNOSTIC_COMPLETE";
            }
            catch (Exception error) { report["status"] = "FAIL"; report["error"] = error.ToString(); }
            File.WriteAllText("Logs/game-quality-goal/packed-map-publication-crc-diagnostic.json", report.ToString() + "\n");
            if (Application.isBatchMode) EditorApplication.Exit((string)report["status"] == "DIAGNOSTIC_COMPLETE" ? 0 : 1);
        }
        const string PublicationReport = "Logs/game-quality-goal/packed-map-production-preparation.json";
        static JObject _publication;
        static double _publicationDeadline;
        static string _worldSceneHash;
        static string _scratchFolder;
        static void CreateOwnedScene()
        {
            if (EditorSceneManager.GetSceneManagerSetup().Length != 0) return;
            if (!Application.isBatchMode) throw new InvalidOperationException("Use a saved, clean scene for offline map publication.");
            _scratchFolder = "Assets/Editor/PackedMapPreparation_" + Guid.NewGuid().ToString("N");
            AssetDatabase.CreateFolder("Assets/Editor", Path.GetFileName(_scratchFolder));
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            if (!EditorSceneManager.SaveScene(scene, _scratchFolder + "/OwnedEmpty.unity"))
                throw new InvalidOperationException("Could not save the owned empty preparation scene.");
            _publication["ownedScratchFolder"] = _scratchFolder;
        }
        static void ReleaseOwnedScene()
        {
            if (_scratchFolder == null) return;
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            bool removed = AssetDatabase.DeleteAsset(_scratchFolder);
            _publication["ownedScratchRemoved"] = removed; _scratchFolder = null;
            if (!removed) throw new InvalidOperationException("Owned preparation scene cleanup failed.");
        }
        static string Hash(string path)
        {
            using var sha = System.Security.Cryptography.SHA256.Create(); using var input = File.OpenRead(path);
            return BitConverter.ToString(sha.ComputeHash(input)).Replace("-", "").ToLowerInvariant();
        }
        static void Progress(string stage)
        {
            _publication["stage"] = stage; _publication["updatedUtc"] = DateTime.UtcNow.ToString("o");
            File.WriteAllText(PublicationReport, _publication.ToString() + "\n");
            Debug.Log("[PACKED MAP PREPARATION] " + stage);
        }
        /// <summary>Explicit offline publication, followed by the actual saved-scene policy proof. Never builds a player.</summary>
        public static void PublishWebGl() => BeginPublication(false);
        public static void RevalidateWebGlAndFinish() => BeginPublication(true);
        static void BeginPublication(bool revalidate)
        {
            if (EditorUserBuildSettings.activeBuildTarget != BuildTarget.WebGL || EditorApplication.isPlayingOrWillChangePlaymode)
                throw new InvalidOperationException("Packed production publication requires idle WebGL Edit mode.");
            _publication = new JObject { ["status"] = "RUNNING", ["startedUtc"] = DateTime.UtcNow.ToString("o"),
                ["target"] = EditorUserBuildSettings.activeBuildTarget.ToString(), ["playerBuiltOrBrowserVerified"] = false };
            Directory.CreateDirectory("Logs/game-quality-goal");
            _worldSceneHash = Hash(Kromka.KromkaLocationSceneCatalog.WorldMapScenePath);
            try
            {
                Progress("renewing-prepared-ground-inputs");
                CreateOwnedScene();
                string receipt = RoaPreparedSettlementGroundBaker.ReceiptPath;
                var before = JObject.Parse(File.ReadAllText(receipt));
                bool current = true;
                try { RoaPreparedSettlementGroundBaker.ValidateFresh(); }
                catch (InvalidOperationException) { current = false; }
                _publication["preparedGroundAlreadyCurrent"] = current;
                if (!current) RoaPreparedSettlementGroundBaker.Bake();
                var after = JObject.Parse(File.ReadAllText(receipt));
                if (!JToken.DeepEquals(before["outputs"], after["outputs"]) || (string)before["physicalSHA256"] != (string)after["physicalSHA256"])
                    throw new InvalidOperationException("Map-only source changes unexpectedly changed prepared ground or physical scene.");
                _publication["preparedGroundOutputsAndPhysicalUnchanged"] = true;
                _publication["reusingPublishedBinaries"] = revalidate;
                Progress(revalidate ? "revalidating-existing-height-binaries" : "publishing-complete-packed-height-set");
                if (revalidate) RoaWorldMapPackedHeightAuthoring.RevalidateWebGlOutputs();
                else RoaWorldMapPackedHeightAuthoring.BakeWebGl();
                _publication["packedCatalogSHA256"] = Hash(RealmOfAshes.World.RoaWorldMapPackedHeightCatalog.CatalogAssetPath);
                GC.Collect(); EditorUtility.UnloadUnusedAssetsImmediate();
                Progress("renewing-static-zone-overlays");
                RoaWorldMapStaticOverlayAuthoring.Bake();
                _publicationDeadline = EditorApplication.timeSinceStartup + 1250;
                EditorApplication.update += PublicationTick;
            }
            catch (Exception error) { PublicationFailed(error); }
        }
        static void PublicationTick()
        {
            try
            {
                if (EditorApplication.timeSinceStartup > _publicationDeadline) throw new TimeoutException("Static overlay publication did not terminate.");
                if (typeof(RoaWorldMapStaticOverlayAuthoring).GetField("_job", BindingFlags.Static | BindingFlags.NonPublic).GetValue(null) != null) return;
                EditorApplication.update -= PublicationTick;
                RoaWorldMapStaticOverlayAuthoring.ValidateFresh();
                Progress("verifying-complete-saved-scene-build-policy");
                GC.Collect(); EditorUtility.UnloadUnusedAssetsImmediate();
                _publication["savedScenePolicy"] = (JObject)typeof(RoaWorldMapWebGlSceneBudgetProbe)
                    .GetMethod("Verify", BindingFlags.Static | BindingFlags.NonPublic).Invoke(null, new object[] { true });
                if (Hash(Kromka.KromkaLocationSceneCatalog.WorldMapScenePath) != _worldSceneHash)
                    throw new InvalidOperationException("Saved world-map scene changed during transient production preparation.");
                _publication["worldMapSavedSceneUnchanged"] = true; _publication["status"] = "PASS_OFFLINE_PUBLICATION_AND_SAVED_SCENE_POLICY";
                ReleaseOwnedScene();
                _publication["finishedUtc"] = DateTime.UtcNow.ToString("o"); Progress("complete");
                if (Application.isBatchMode) EditorApplication.Exit(0);
            }
            catch (Exception error) { PublicationFailed(error); }
        }
        static void PublicationFailed(Exception error)
        {
            EditorApplication.update -= PublicationTick;
            _publication["status"] = "FAIL"; _publication["error"] = error.ToString(); _publication["finishedUtc"] = DateTime.UtcNow.ToString("o");
            try { ReleaseOwnedScene(); } catch (Exception cleanup) { _publication["cleanupError"] = cleanup.ToString(); }
            Progress((string)_publication["stage"]); Debug.LogException(error);
            if (Application.isBatchMode) EditorApplication.Exit(1);
        }
        public static void VerifyRestoredWebGlTarget()
        {
            bool restored = EditorUserBuildSettings.activeBuildTarget == BuildTarget.WebGL;
            string directory = "Logs/game-quality-goal";
            Directory.CreateDirectory(directory);
            File.WriteAllText(directory + "/packed-height-target-restoration.json", new JObject
            {
                ["atUtc"] = DateTime.UtcNow.ToString("o"), ["status"] = restored ? "PASS" : "FAIL",
                ["actualTarget"] = EditorUserBuildSettings.activeBuildTarget.ToString(),
                ["isPlaying"] = EditorApplication.isPlaying, ["buildStarted"] = false
            }.ToString());
            if (!restored) throw new InvalidOperationException("Native picking probe did not restore the WebGL editor target.");
            if (Application.isBatchMode) EditorApplication.Exit(0);
        }
        public static void Run()
        {
            try
            {
                RoaWorldMapPrewarmPolicyProbe.Verify();
                RoaWorldMapPackedHeightCacheProbe.Run();
            }
            catch (Exception error)
            {
                Debug.LogError("[WORLD MAP MEMORY PREPARATION] " + error);
                if (Application.isBatchMode) EditorApplication.Exit(1);
                else throw;
            }
        }
    }
}
#endif
