#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEditor;

namespace RealmOfAshes.EditorTools
{
    public static partial class RoaWorldMapPreparedArchitectureAuthoring
    {
        static string _nearAdmissionPath;
        static JObject _nearAdmission;
        static double _nearAdmissionDeadline;
        static bool _nearExactPrecheckPending;
        public static void RunTwoHeavyExactNearFoundationAdmission() => StartNearAdmission(false);
        public static void RunTwoHeavyProjectedExactNearFoundationAdmission() => StartNearAdmission(true);
        static void StartNearAdmission(bool projectedSource)
        {
            Need(UnityEngine.Application.isBatchMode && !IsRunning && !BuildPipeline.isBuildingPlayer
                && !EditorApplication.isCompiling && !EditorApplication.isUpdating && !EditorApplication.isPlayingOrWillChangePlaymode
                && EditorUserBuildSettings.activeBuildTarget == BuildTarget.StandaloneWindows64,
                "near admission requires an idle owned primary Win64 batch Editor");
            Need(_nearAdmission == null, "near admission already started");
            _nearAdmissionPath = "Logs/game-quality-goal/prepared-near-foundation-admission-" + Guid.NewGuid().ToString("N") + ".json";
            _nearAdmission = new JObject { ["schema"] = "roa.exactNearFoundationAdmission.v1", ["status"] = "RUNNING",
                ["startedUtc"] = DateTime.UtcNow.ToString("o"), ["admitted"] = false, ["farReady"] = false,
                ["productionStripAllowed"] = false, ["wholeMapAccepted"] = false, ["fpsMeasured"] = false,
                ["projectedSourceRequested"] = projectedSource, ["sourceProjectionVerified"] = false,
                ["scope"] = "Two-heavy exact near derivatives only; no runtime catalog, far generation, native render bundles or scene stripping" };
            Directory.CreateDirectory(Path.GetDirectoryName(_nearAdmissionPath)); WriteNearAdmission();
            _nearAdmissionDeadline = EditorApplication.timeSinceStartup + (projectedSource ? 1650 : 1500);
            EditorApplication.update += PollNearAdmission;
            try
            {
                if (projectedSource)
                {
                    var arithmetic = RoaPreparedMapBoundsArithmeticProbe.Verify();
                    var cases = arithmetic["cases"] as JArray;
                    Need((string)arithmetic["status"] == "PASS_PREPARED_BOUNDS_ARITHMETIC_ONLY"
                        && cases != null && cases.Count == 10 && cases.All(row => (string)row["status"] == "PASS")
                        && cases.Select(row => (string)row["name"]).Distinct(StringComparer.Ordinal).Count() == 10
                        && (bool?)arithmetic["oldHalfUlpBugWitnessVerified"] == true,
                        "outward bounds arithmetic did not pass its independent exact-coordinate oracle");
                    _nearAdmission["boundsArithmetic"] = arithmetic; WriteNearAdmission();
                    Need(!RoaWorldMapExactRenderChunkProbe.IsRunning, "synthetic exact-record probe is already running");
                    RoaWorldMapExactRenderChunkProbe.Run();
                    _nearExactPrecheckPending = true;
                    _nearAdmission["exactRecordPrecheckPath"] = RoaWorldMapExactRenderChunkProbe.CurrentReportPath;
                    WriteNearAdmission();
                }
                else BeginTwoHeavyExactNearFoundation();
                if (!projectedSource) { _nearAdmission["childPath"] = CurrentReportPath; WriteNearAdmission(); }
            }
            catch (Exception error) { FinishNearAdmission(error); }
        }
        static void WriteNearAdmission() => File.WriteAllText(_nearAdmissionPath, _nearAdmission.ToString() + "\n");
        static void PollNearAdmission()
        {
            try
            {
                if (EditorApplication.timeSinceStartup > _nearAdmissionDeadline)
                { Abort(); throw new TimeoutException("Exact near foundation admission timed out."); }
                if (_nearExactPrecheckPending)
                {
                    if (RoaWorldMapExactRenderChunkProbe.IsRunning) return;
                    string precheckPath = (string)_nearAdmission["exactRecordPrecheckPath"];
                    Need(!string.IsNullOrEmpty(precheckPath) && File.Exists(precheckPath), "synthetic exact-record precheck report is missing");
                    var precheck = JObject.Parse(File.ReadAllText(precheckPath));
                    Need((string)precheck["status"] == "PASS"
                        && (bool?)precheck["allStreamsAndAttributesExact"] == true
                        && (bool?)precheck["trianglePriorityAndSubmeshCoverageExact"] == true
                        && (bool?)precheck["uint32AbsoluteIndicesAndBaseVertex"] == true
                        && (bool?)precheck["savedNonReadableMeshFreshDiskImportVerified"] == true
                        && (bool?)precheck["byteIdenticalSerializedFileCopies"] == true
                        && (bool?)precheck["distinctImportedGuidAndMeshIdentity"] == true
                        && (bool?)precheck["sourceGeometryAndMetadataUnchanged"] == true
                        && (bool?)precheck["ownedAssetFolderRemoved"] == true
                        && (long?)precheck["expandedRawBytesComparedBeforeSave"] > 0
                        && (long?)precheck["expandedRawBytesComparedBeforeSave"] == (long?)precheck["expandedRawBytesComparedAfterFreshDiskImport"],
                        "synthetic independent byte/fresh-import precheck failed");
                    _nearAdmission["exactRecordPrecheckSHA256"] = FileHash(precheckPath);
                    _nearAdmission["exactRecordPrecheck"] = precheck;
                    _nearExactPrecheckPending = false;
                    // Optional read-only scalar/importer capture shares this owned Editor
                    // startup; it never switches the source project to WebGL.
                    string capturePath = Environment.GetEnvironmentVariable("ROA_WEBGL25_CAPTURE_OUTPUT");
                    if (!string.IsNullOrEmpty(capturePath))
                    {
                        RoaWebGl25CaptureOriginal.Capture();
                        Need(File.Exists(capturePath), "read-only WebGL source profile capture is missing");
                        _nearAdmission["readOnlyWebGlProfilePath"] = capturePath;
                        _nearAdmission["readOnlyWebGlProfileSHA256"] = FileHash(capturePath);
                    }
                    BeginTwoHeavyExactNearFromProjectedSource();
                    _nearAdmission["childPath"] = CurrentReportPath; WriteNearAdmission();
                }
                if (IsRunning) return;
                string childPath = (string)_nearAdmission["childPath"];
                Need(!string.IsNullOrEmpty(childPath) && File.Exists(childPath), "publisher child report is missing");
                var child = JObject.Parse(File.ReadAllText(childPath)); var pilot = child["pilotGeometry"];
                _nearAdmission["childSHA256"] = FileHash(childPath); _nearAdmission["childStatus"] = child["status"]?.DeepClone();
                Need(LastSucceeded && (string)child["status"] == "PASS_EXACT_NEAR_FOUNDATION_ONLY"
                    && (bool?)pilot?["nearFoundationVerified"] == true && (bool?)pilot?["nearOnlyRequested"] == true
                    && (int?)pilot?["sourceMeshCount"] == 33 && (long?)pilot?["sourceRawBytes"] == 218788420L,
                    "exact 33-source near foundation did not pass");
                Need((bool?)child["sourceBytesAndImportsUnchanged"] == true && (bool?)child["originalEditorStateRestored"] == true
                    && (bool?)child["canonicalSceneSaved"] == false && (bool?)child["sourceAssetsOrHeightPublicationWritten"] == false
                    && (bool?)child["losslessBundleBuildInvoked"] == false && (bool?)child["productionStripAllowed"] == false
                    && (bool?)child["farReady"] == false && (bool?)pilot?["farDerivationExecuted"] == false
                    && (int?)pilot?["farContainers"] == 0 && (long?)pilot?["farRawBytes"] == 0,
                    "near-only publication changed its scope or failed cleanup");
                if ((bool?)_nearAdmission["projectedSourceRequested"] == true)
                {
                    var projection = child["sourceProjection"];
                    Need((bool?)projection?["requested"] == true && (bool?)projection?["nativeProjectionVerified"] == true
                        && (bool?)projection?["geometryOnly"] == true && (bool?)projection?["canonicalFullSceneOpened"] == false
                        && (bool?)projection?["fullLightingOrPixelsAccepted"] == false && (bool?)projection?["ownedProjectionDeleted"] == true
                        && (int?)projection?["projectedDocuments"] == 146 && (int?)projection?["gameObjects"] == 40
                        && (int?)projection?["sourceMeshes"] == 33 && (long?)projection?["sourceRawBytes"] == 218788420L,
                        "script-free exact source projection identity/coverage/cleanup did not pass");
                    _nearAdmission["sourceProjectionVerified"] = true;
                }
                string assetRoot = (string)child["assetsRoot"], foundation = assetRoot + "/near-foundation.json";
                Need(assetRoot != null && assetRoot.StartsWith(Parent + "/", StringComparison.Ordinal)
                    && !assetRoot.Contains("..") && assetRoot == Parent + "/" + (string)child["publicationId"]
                    && File.Exists(foundation) && FileHash(foundation) == (string)pilot?["nearFoundationSHA256"]
                    && !File.Exists((string)child["manifest"]) && !Directory.Exists((string)child["bundleRoot"]),
                    "near foundation identity changed or target render output was generated");
                var recipe = JObject.Parse(File.ReadAllText(foundation)); var rows = recipe["near"] as JArray;
                Need((string)recipe["status"] == "EXACT_NEAR_OFFLINE_PROOF_ONLY_NOT_RUNTIME_CATALOG"
                    && (bool?)recipe["allExpandedRecordsAndFreshGuidDiskImportsVerified"] == true
                    && (bool?)recipe["nativeRelativeTrsBoundsAndProbeContextVerified"] == true
                    && rows != null && rows.Count == (int?)pilot?["nearPartitions"] && rows.Count == (int?)child["chunks"]
                    && rows.Count > 0 && (int?)child["maxRawChunkBytes"] <= RealmOfAshes.Game.RoaWorldMapPreparedRenderCatalog.MaximumChunkRawBytes,
                    "near recipe coverage/geometry proof differs");
                // The publisher owns expanded-record/native-transform verification. This outer admission independently
                // rechecks every serialized derivative hash and import identity before accepting its retained recipe.
                var materials = recipe["sharedMaterialDerivatives"] as JArray;
                Need(materials != null && materials.Count > 0, "near recipe has no material identities");
                var materialPaths = materials.Select(row => (string)row["path"]).ToArray();
                Need(materialPaths.Distinct(StringComparer.Ordinal).Count() == materialPaths.Length, "near recipe repeats material identities");
                int files = 0;
                foreach (var row in rows)
                {
                    Need(materialPaths.Contains((string)row["materialPath"], StringComparer.Ordinal), "near row has an unbound material identity");
                    foreach (string kind in new[] { "mesh", "prefab" })
                    {
                        string path = (string)row[kind + "Path"];
                        Need(path != null && path.StartsWith(assetRoot + "/", StringComparison.Ordinal) && !path.Contains("..")
                            && File.Exists(path) && FileHash(path) == (string)row[kind + "SHA256"]
                            && FileHash(path + ".meta") == (string)row[kind + "MetaSHA256"], "retained derivative bytes changed: " + path);
                        Need(AssetDatabase.GetAssetDependencyHash(path).ToString() == (string)row[kind + "ImportHash"], "retained derivative import changed: " + path);
                        files++;
                    }
                }
                foreach (var material in materials)
                {
                    string path = (string)material["path"];
                    Need(path != null && path.StartsWith(assetRoot + "/", StringComparison.Ordinal) && !path.Contains("..")
                        && FileHash(path) == (string)material["sha256"] && FileHash(path + ".meta") == (string)material["metaSHA256"]
                        && AssetDatabase.GetAssetDependencyHash(path).ToString() == (string)material["importHash"], "retained material changed: " + path);
                    files++;
                }
                _nearAdmission["nearFoundationPath"] = foundation; _nearAdmission["nearFoundationSHA256"] = FileHash(foundation);
                _nearAdmission["nearPartitions"] = rows.Count; _nearAdmission["sourceMeshCount"] = 33;
                _nearAdmission["sourceRawBytes"] = 218788420L; _nearAdmission["derivativeFileHashChecks"] = files;
                _nearAdmission["earlySharedFloorBlocked"] = pilot?["earlySharedFloorBlocked"]?.DeepClone();
                _nearAdmission["sharedLogicalReservationBytes"] = pilot?["residentFarSharedReservationBytes"]?.DeepClone();
                _nearAdmission["admitted"] = true; FinishNearAdmission(null);
            }
            catch (Exception error) { if (IsRunning) Abort(); FinishNearAdmission(error); }
        }
        static void FinishNearAdmission(Exception error)
        {
            EditorApplication.update -= PollNearAdmission;
            _nearAdmission["admitted"] = error == null;
            _nearAdmission["status"] = error == null ? "PASS_EXACT_NEAR_FOUNDATION_ADMISSION_ONLY" : "FAIL";
            _nearAdmission["completedUtc"] = DateTime.UtcNow.ToString("o"); _nearAdmission["error"] = error?.ToString();
            WriteNearAdmission();
            EditorApplication.Exit(error == null ? 0 : 2);
        }
    }
}
#endif
