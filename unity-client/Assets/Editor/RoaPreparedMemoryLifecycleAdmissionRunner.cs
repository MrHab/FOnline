#if UNITY_EDITOR
using System;
using System.IO;
using System.Security.Cryptography;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Focused native diagnostics; never builds or accepts a player.</summary>
    public static class RoaPreparedMemoryLifecycleAdmissionRunner
    {
        static JObject _repackReport;
        static string _repackReportPath;
        static double _repackDeadline;
        static bool _measuringTextures, _sharedDiagnosticFailed, _existingTextureOnly, _compactHeightOnly, _compactHeightPublication, _compactHeightNative;

        static string Hash(string path)
        {
            using var algorithm = SHA256.Create();
            using var stream = File.OpenRead(path);
            return BitConverter.ToString(algorithm.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
        }

        public static void RunCompactHeightFormat()
        {
            if (_repackReport != null) throw new InvalidOperationException("A native diagnostic is already owned by this runner.");
            _compactHeightOnly = true;
            _repackReportPath = "Logs/game-quality-goal/prepared-compact-height-format-admission-" + Guid.NewGuid().ToString("N") + ".json";
            _repackReport = new JObject { ["schema"] = "roa.preparedCompactHeightFormatAdmission.v1", ["status"] = "RUNNING",
                ["startedUtc"] = DateTime.UtcNow.ToString("o"), ["productionMapAccepted"] = false,
                ["nativeCacheAccepted"] = false, ["browserOrMobileAccepted"] = false,
                ["actualFpsMeasured"] = false, ["publicationRebuilt"] = false };
            try
            {
                var synthetic = RoaWorldMapCompactHeightProbe.VerifySynthetic();
                _repackReport["syntheticFormat"] = synthetic;
                if ((string)synthetic["status"] != "PASS_SYNTHETIC_FORMAT_ONLY")
                    throw new InvalidOperationException("Synthetic compact format checks failed.");
                RoaWorldMapCompactHeightProbe.BeginCurrentPublication();
                _repackDeadline = EditorApplication.timeSinceStartup + 960;
                EditorApplication.update += RepackTick;
                File.WriteAllText(_repackReportPath, _repackReport.ToString());
            }
            catch (Exception error) when (!(error is OutOfMemoryException)) { FinishRepack(error); }
        }

        public static void RunCompactHeightPublication()
        {
            if (_repackReport != null) throw new InvalidOperationException("A native diagnostic is already owned by this runner.");
            _compactHeightPublication = true;
            _repackReportPath = "Logs/game-quality-goal/prepared-compact-height-publication-admission-" + Guid.NewGuid().ToString("N") + ".json";
            _repackReport = new JObject { ["schema"] = "roa.preparedCompactHeightPublicationAdmission.v1", ["status"] = "RUNNING",
                ["startedUtc"] = DateTime.UtcNow.ToString("o"), ["productionMapAccepted"] = false,
                ["nativeCacheAccepted"] = false, ["browserOrMobileAccepted"] = false,
                ["actualFpsMeasured"] = false, ["publicationRebuilt"] = false };
            File.WriteAllText(_repackReportPath, _repackReport.ToString());
            try
            {
                if (EditorUserBuildSettings.activeBuildTarget != BuildTarget.WebGL)
                    throw new InvalidOperationException("Start the owned publication process with -buildTarget WebGL.");
                string path = RoaWorldMapPackedHeightAuthoring.RepackExistingLosslessV2(BuildTarget.WebGL,
                    "39e4bc5faa0528a316e3a891c8727dc78c4a3c3481c12d08ff4f71cd3a0cca2a",
                    "23f09921df6e34b759310b189d8c782dd7867f6e2d86c87a4c0d0978b6c55043");
                var child = JObject.Parse(File.ReadAllText(path));
                _repackReport["report"] = path; _repackReport["reportSHA256"] = Hash(path);
                _repackReport["childStatus"] = (string)child["status"];
                if ((string)child["status"] != "PASS_OFFLINE_V2_PUBLICATION_NOT_NATIVE_OR_BROWSER_ACCEPTANCE"
                    || (int?)child["roundTripPayloads"] != 214 || ((long?)child["savingBytes"] ?? 0) <= 0
                    || (int?)child["sourceMeshLoads"] != 0 || (int?)child["terrainPaintRuns"] != 0
                    || (int?)child["originalV4Bakes"] != 0 || (int?)child["sourceSceneSaves"] != 0
                    || (bool?)child["architectureHeightBindingsUpdated"] != false)
                    throw new InvalidOperationException("The compact publication did not satisfy its focused contract.");
                _repackReport["publicationRebuilt"] = true;
                _repackReport["savingBytes"] = child["savingBytes"].DeepClone();
                FinishRepack(null);
            }
            catch (Exception error) when (!(error is OutOfMemoryException))
            {
                string path = RoaWorldMapPackedHeightAuthoring.LastCompactRepackReportPath;
                if (!string.IsNullOrEmpty(path) && File.Exists(path))
                {
                    _repackReport["report"] = path; _repackReport["reportSHA256"] = Hash(path);
                }
                FinishRepack(error);
            }
        }

        public static void RunCompactHeightNative()
        {
            if (_repackReport != null) throw new InvalidOperationException("A native diagnostic is already owned by this runner.");
            _compactHeightNative = true;
            _repackReportPath = "Logs/game-quality-goal/prepared-compact-height-native-admission-" + Guid.NewGuid().ToString("N") + ".json";
            _repackReport = new JObject { ["schema"] = "roa.preparedCompactHeightNativeAdmission.v1", ["status"] = "RUNNING",
                ["startedUtc"] = DateTime.UtcNow.ToString("o"), ["productionMapAccepted"] = false,
                ["browserOrMobileAccepted"] = false, ["actualFpsMeasured"] = false, ["publicationRebuilt"] = false };
            File.WriteAllText(_repackReportPath, _repackReport.ToString());
            try
            {
                RoaWorldMapPackedHeightAuthoring.ValidatePublished(BuildTarget.WebGL);
                _repackReport["strictPublicationValidationAfterArchive"] = true;
                RoaWorldMapCompactHeightNativeProbe.Begin(
                    "9d69a2aa8c22f16a772e3af6d0ef03703fda13fa5ae1de8e69ac91fd0dfeafdc",
                    "84b2a78af278092751f999bb04cbd5b722969ada41e8dc90a8c1d282fea865bd",
                    "Logs/game-quality-goal/packed-height-v2-publication/38c0212b8af14d7cb9b1240132f2c01e/report.json",
                    "49e0df2c40fbe80f065f046e6a4fafdfa320836693fa8041b08cf68a807ef906");
                _repackDeadline = EditorApplication.timeSinceStartup + 360;
                EditorApplication.update += RepackTick;
                File.WriteAllText(_repackReportPath, _repackReport.ToString());
            }
            catch (Exception error) when (!(error is OutOfMemoryException)) { FinishRepack(error); }
        }

        public static void RunExistingTextureMeasurement()
        {
            if (_repackReport != null) throw new InvalidOperationException("A native diagnostic is already owned by this runner.");
            const string manifest = "Assets/Art/Kromka/PreparedArchitecture/a6aa5a153b034643a17bf0e2c78fab75/manifest.json";
            const string publication = "Logs/game-quality-goal/prepared-architecture-authoring-a6aa5a153b034643a17bf0e2c78fab75.json";
            const string bundles = "Library/PreparedArchitecturePublication/a6aa5a153b034643a17bf0e2c78fab75/StandaloneWindows64";
            _existingTextureOnly = true;
            _repackReportPath = "Logs/game-quality-goal/prepared-existing-texture-admission-" + Guid.NewGuid().ToString("N") + ".json";
            _repackReport = new JObject { ["schema"] = "roa.preparedExistingTextureAdmission.v1", ["status"] = "RUNNING",
                ["startedUtc"] = DateTime.UtcNow.ToString("o"), ["manifest"] = manifest, ["publicationReport"] = publication,
                ["productionMapAccepted"] = false, ["nativeCacheAccepted"] = false,
                ["browserOrMobileAccepted"] = false, ["actualFpsMeasured"] = false, ["publicationRebuilt"] = false };
            try
            {
                if (Hash(manifest) != "de66b70c9adb6e299fd4cfe38361deaf655059268333f30230127a41dcb6f073"
                    || Hash(publication) != "29e3b6b1fcc7176c5e97a2361e9492cc0ec7e0b62be63bbad7538caf20981704")
                    throw new InvalidOperationException("The completed publication differs from the explicitly bound receipt.");
                RoaPreparedTargetTextureMeasurementProbe.Begin(manifest, bundles, publication);
                _measuringTextures = true; _repackDeadline = EditorApplication.timeSinceStartup + 660;
                EditorApplication.update += RepackTick;
                File.WriteAllText(_repackReportPath, _repackReport.ToString());
            }
            catch (Exception error) when (!(error is OutOfMemoryException)) { FinishRepack(error); }
        }

        public static void RunDependencyRepack()
        {
            if (_repackReport != null) throw new InvalidOperationException("A dependency repack is already owned by this runner.");
            const string previousManifest = "Assets/Art/Kromka/PreparedArchitecture/4abee13443114adc8906126890063f3c/manifest.json";
            const string previousReport = "Logs/game-quality-goal/prepared-architecture-authoring-4abee13443114adc8906126890063f3c.json";
            _repackReportPath = "Logs/game-quality-goal/prepared-dependency-repack-admission-" + Guid.NewGuid().ToString("N") + ".json";
            _repackReport = new JObject { ["schema"] = "roa.preparedDependencyRepackAdmission.v1", ["status"] = "RUNNING",
                ["startedUtc"] = DateTime.UtcNow.ToString("o"), ["previousManifest"] = previousManifest,
                ["previousGeometryProof"] = previousReport, ["productionMapAccepted"] = false,
                ["nativeCacheAccepted"] = false, ["browserOrMobileAccepted"] = false, ["actualFpsMeasured"] = false };
            try
            {
                try
                {
                    string sharedPath = RoaPreparedSharedInstanceReconstructionProbe.Execute();
                    var shared = JObject.Parse(File.ReadAllText(sharedPath));
                    string status = (string)shared["status"];
                    _repackReport["sharedDiagnostic"] = new JObject { ["path"] = sharedPath, ["sha256"] = Hash(sharedPath), ["status"] = status };
                    if (status != "PASS_ACCOUNTING_AND_EXACT_RECONSTRUCTION_SUBSET_ONLY"
                        && status != "ACCOUNTING_COMPLETE_NO_NATIVE_RECONSTRUCTION_ADMITTED") _sharedDiagnosticFailed = true;
                }
                catch (Exception error) when (!(error is OutOfMemoryException))
                {
                    _sharedDiagnosticFailed = true;
                    _repackReport["sharedDiagnostic"] = new JObject { ["path"] = RoaPreparedSharedInstanceReconstructionProbe.CurrentReportPath,
                        ["status"] = "FAIL", ["error"] = error.ToString() };
                    Debug.LogException(error);
                }
                _repackReport["dependencyPartitionLogic"] = RoaWorldMapPreparedArchitectureAuthoring.VerifyDependencyPartitionLogic();
                RoaWorldMapPreparedArchitectureAuthoring.RepackExistingForActiveTarget(previousManifest, previousReport);
                _repackDeadline = EditorApplication.timeSinceStartup + 1200;
                EditorApplication.update += RepackTick;
                File.WriteAllText(_repackReportPath, _repackReport.ToString());
            }
            catch (Exception error) when (!(error is OutOfMemoryException)) { FinishRepack(error); }
        }

        static void RepackTick()
        {
            if (_compactHeightNative)
            {
                if (RoaWorldMapCompactHeightNativeProbe.IsRunning)
                {
                    if (EditorApplication.timeSinceStartup > _repackDeadline)
                        FinishRepack(new TimeoutException("Owned compact height native proof exceeded its deadline."));
                    return;
                }
                try
                {
                    string path = RoaWorldMapCompactHeightNativeProbe.CurrentReportPath;
                    var child = JObject.Parse(File.ReadAllText(path)); var cleanup = child["cleanup"];
                    var state = cleanup?["state"];
                    _repackReport["report"] = path; _repackReport["reportSHA256"] = Hash(path);
                    _repackReport["childStatus"] = (string)child["status"];
                    if (!RoaWorldMapCompactHeightNativeProbe.LastSucceeded
                        || (string)child["status"] != "PASS_V2_SELECTED_NATIVE_LIFECYCLE_ONLY"
                        || (int?)child["selectedEntries"] != 6 || (child["cases"] as JArray)?.Count != 16
                        || (cleanup?["actualLoadedOwnedBundleNames"] as JArray)?.Count != 0)
                        throw new InvalidOperationException("Selected native V2 proof did not satisfy its focused contract.");
                    foreach (string key in new[] { "actualNativeAssetsDestroyed", "foreignBundleIdsUnchanged", "ownedLibraryFolderRemoved",
                        "productionAndSettingsBytesUnchanged", "sceneLoadActiveDirtyUnchanged", "selectionUnchanged", "sourceGeometryLeasesRestored", "bundleRootOverrideRestored" })
                        if ((bool?)cleanup[key] != true) throw new InvalidOperationException("Native V2 cleanup guard failed: " + key);
                    foreach (string key in new[] { "count", "accountedBytes", "pendingLoads", "pendingUnloads", "readers", "owners" })
                        if ((long?)state?[key] != 0) throw new InvalidOperationException("Native V2 ownership remained: " + key);
                    if ((long?)state?["budget"] != 67108864 || (int?)state?["maximumEntries"] != 8)
                        throw new InvalidOperationException("Native V2 default policy was not restored.");
                    FinishRepack(null);
                }
                catch (Exception error) when (!(error is OutOfMemoryException)) { FinishRepack(error); }
                return;
            }
            if (_compactHeightOnly)
            {
                if (RoaWorldMapCompactHeightProbe.IsRunning)
                {
                    if (EditorApplication.timeSinceStartup > _repackDeadline)
                        FinishRepack(new TimeoutException("Owned compact height format proof exceeded its960second deadline."));
                    return;
                }
                try
                {
                    string path = RoaWorldMapCompactHeightProbe.CurrentReportPath;
                    var child = JObject.Parse(File.ReadAllText(path));
                    _repackReport["compactHeightFormat"] = new JObject { ["path"] = path, ["sha256"] = Hash(path),
                        ["status"] = (string)child["status"], ["payloads"] = child["payloads"]?.DeepClone(),
                        ["savingBytes"] = child["savingBytes"]?.DeepClone() };
                    if (!RoaWorldMapCompactHeightProbe.LastSucceeded
                        || (string)child["status"] != "PASS_FORMAT_ROUNDTRIP_214_NOT_BUNDLE_OR_BROWSER_ACCEPTANCE"
                        || (int?)child["payloads"] != 214 || (bool?)child["editorSourcesAndLeasesUnchanged"] != true)
                        throw new InvalidOperationException("Compact height format proof failed; inspect its preserved report.");
                    FinishRepack(null);
                }
                catch (Exception error) when (!(error is OutOfMemoryException)) { FinishRepack(error); }
                return;
            }
            if (_measuringTextures)
            {
                if (RoaPreparedTargetTextureMeasurementProbe.IsRunning)
                {
                    if (EditorApplication.timeSinceStartup > _repackDeadline)
                        FinishRepack(new TimeoutException("Owned target texture measurement exceeded its660second deadline."));
                    return;
                }
                try
                {
                    string path = RoaPreparedTargetTextureMeasurementProbe.CurrentReportPath;
                    var child = JObject.Parse(File.ReadAllText(path));
                    _repackReport["textureMeasurement"] = new JObject { ["path"] = path, ["sha256"] = Hash(path), ["status"] = (string)child["status"] };
                    if (!RoaPreparedTargetTextureMeasurementProbe.LastSucceeded || (string)child["status"] != "PASS_NATIVE_TEXTURE_MEASUREMENT_ONLY")
                        throw new InvalidOperationException("Native target texture measurement failed; inspect its preserved report.");
                    FinishRepack(null);
                }
                catch (Exception error) when (!(error is OutOfMemoryException)) { FinishRepack(error); }
                return;
            }
            if (RoaWorldMapPreparedArchitectureAuthoring.IsRunning)
            {
                if (EditorApplication.timeSinceStartup > _repackDeadline)
                    FinishRepack(new TimeoutException("Owned dependency repack exceeded its1200second deadline."));
                return;
            }
            try
            {
                string path = RoaWorldMapPreparedArchitectureAuthoring.CurrentReportPath;
                var child = JObject.Parse(File.ReadAllText(path));
                _repackReport["report"] = path; _repackReport["reportSHA256"] = Hash(path);
                _repackReport["childStatus"] = (string)child["status"];
                _repackReport["chunksWithinReservationCap"] = child["chunksWithinReservationCap"]?.DeepClone();
                _repackReport["chunksBlockedByReservationCap"] = child["chunksBlockedByReservationCap"]?.DeepClone();
                if (!RoaWorldMapPreparedArchitectureAuthoring.LastSucceeded || (string)child["status"] != "PASS")
                    throw new InvalidOperationException("Dependency-only publication failed; inspect the preserved child report.");
                RoaPreparedTargetTextureMeasurementProbe.Begin(RoaWorldMapPreparedArchitectureAuthoring.CurrentManifestPath,
                    RoaWorldMapPreparedArchitectureAuthoring.CurrentBundleRoot, path);
                _measuringTextures = true; _repackDeadline = EditorApplication.timeSinceStartup + 660;
                File.WriteAllText(_repackReportPath, _repackReport.ToString());
            }
            catch (Exception error) when (!(error is OutOfMemoryException)) { FinishRepack(error); }
        }

        static void FinishRepack(Exception error)
        {
            EditorApplication.update -= RepackTick;
            _repackReport["status"] = error == null && !_sharedDiagnosticFailed
                ? (_compactHeightNative ? "PASS_COMPACT_HEIGHT_SELECTED_NATIVE_ONLY" : _compactHeightPublication ? "PASS_COMPACT_HEIGHT_OFFLINE_PUBLICATION_ONLY" : _compactHeightOnly ? "PASS_COMPACT_HEIGHT_FORMAT_ONLY" : _existingTextureOnly
                    ? "PASS_EXISTING_NATIVE_TEXTURE_MEASUREMENT_ONLY" : "PASS_DEPENDENCY_REPACK_AND_NATIVE_TEXTURES_ONLY") : "FAIL";
            _repackReport["finishedUtc"] = DateTime.UtcNow.ToString("o");
            if (error != null) { _repackReport["error"] = error.ToString(); Debug.LogException(error); }
            File.WriteAllText(_repackReportPath, _repackReport.ToString());
            EditorApplication.Exit(error == null && !_sharedDiagnosticFailed ? 0 : 1);
        }

        public static void Run()
        {
            string folder = "Logs/game-quality-goal";
            Directory.CreateDirectory(folder);
            string path = folder + "/prepared-memory-lifecycle-admission-" + Guid.NewGuid().ToString("N") + ".json";
            var steps = new JArray();
            var report = new JObject { ["schema"] = "roa.preparedMemoryLifecycleAdmission.v1", ["status"] = "RUNNING",
                ["startedUtc"] = DateTime.UtcNow.ToString("o"), ["steps"] = steps,
                ["productionMapAccepted"] = false, ["browserOrMobileAccepted"] = false, ["actualFpsMeasured"] = false };
            bool passed = true;
            void Step(string name, Func<string> execute, Func<string, bool> accepts)
            {
                var step = new JObject { ["step"] = name }; steps.Add(step);
                try
                {
                    string childPath = execute();
                    var child = JObject.Parse(File.ReadAllText(childPath));
                    string status = (string)child["status"];
                    step["path"] = childPath; step["sha256"] = Hash(childPath); step["status"] = status;
                    if (!accepts(status)) passed = false;
                }
                catch (Exception error) when (!(error is OutOfMemoryException))
                {
                    passed = false; step["status"] = "FAIL"; step["error"] = error.ToString(); Debug.LogException(error);
                }
                File.WriteAllText(path, report.ToString());
            }
            Step("shared-instance-material-and-readable-oracle", RoaPreparedSharedInstanceReconstructionProbe.Execute,
                status => status == "PASS_ACCOUNTING_AND_EXACT_RECONSTRUCTION_SUBSET_ONLY"
                    || status == "ACCOUNTING_COMPLETE_NO_NATIVE_RECONSTRUCTION_ADMITTED");
            Step("height-index-editor-lifecycle", () =>
            {
                RoaWorldMapHeightEditorLifecycleProbe.Execute();
                return RoaWorldMapHeightEditorLifecycleProbe.CurrentReportPath;
            }, status => status == "PASS");
            report["status"] = passed ? "PASS_NATIVE_DIAGNOSTICS_ONLY" : "FAIL";
            report["finishedUtc"] = DateTime.UtcNow.ToString("o");
            File.WriteAllText(path, report.ToString());
            Debug.Log("[PREPARED MEMORY LIFECYCLE] " + report["status"] + ": " + Path.GetFullPath(path));
            EditorApplication.Exit(passed ? 0 : 1);
        }
    }
}
#endif
