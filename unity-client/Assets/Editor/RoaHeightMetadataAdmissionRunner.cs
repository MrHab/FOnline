#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace RealmOfAshes.EditorTools
{
    // One root-owned batch. Existing authoring APIs establish freshness; this
    // wrapper does not substitute source hashes or introduce a renewal schema.
    public static class RoaHeightMetadataAdmissionRunner
    {
        const string GroundReceipt = "Assets/Art/Kromka/PreparedGround/settlement/paint-receipt.json";
        const string PackedReceipt = "Assets/Art/Kromka/PackedMapHeights/publication.json";
        const string V4Receipt = "Assets/Art/Kromka/WorldMapHeightIndices/catalog-receipt.json";
        const string RevalidationReport = "Logs/game-quality-goal/packed-map-height-revalidation.json";
        const string Success = "PASS_HEIGHT_METADATA_SERIALIZED_NATIVE_ONLY";
        static JObject _report;
        static string _reportPath, _artifacts, _scratch;
        static SceneSetup[] _setup;
        static readonly Dictionary<string, string> FixedFiles = new Dictionary<string, string>(StringComparer.Ordinal);
        static JObject _currentInputs;
        static double _deadline;
        static bool _finished;
        static void Need(bool valid, string message) { if (!valid) throw new InvalidOperationException(message); }
        static string Hash(byte[] bytes)
        { using var sha = SHA256.Create(); return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant(); }
        static string Hash(string path)
        {
            if (!File.Exists(path)) return null;
            using var sha = SHA256.Create(); using var stream = File.OpenRead(path);
            return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
        }
        static void Write() => File.WriteAllText(_reportPath, _report.ToString() + "\n");
        static JObject Snapshot(string label, string source)
        {
            byte[] bytes = File.ReadAllBytes(source); string path = _artifacts + "/" + label + ".json";
            Need(!File.Exists(path), "Refusing to overwrite an evidence snapshot."); File.WriteAllBytes(path, bytes);
            string hash = Hash(bytes); Need(Hash(source) == hash, "Metadata changed during snapshot: " + source);
            ((JArray)_report["snapshots"]).Add(new JObject { ["label"] = label, ["source"] = source, ["path"] = path, ["sha256"] = hash });
            Write(); return JObject.Parse(Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF'));
        }
        static JArray Setup(SceneSetup[] setup) => new JArray(setup.Select(s => new JObject { ["path"] = s.path, ["loaded"] = s.isLoaded, ["active"] = s.isActive }));
        static void Stage(string name) { _report["stage"] = name; _report["updatedUtc"] = DateTime.UtcNow.ToString("o"); Write(); }
        static void PrepareSceneIfNeeded()
        {
            _setup = EditorSceneManager.GetSceneManagerSetup(); _report["initialSceneSetup"] = Setup(_setup);
            for (int i = 0; i < SceneManager.sceneCount; i++) Need(!SceneManager.GetSceneAt(i).isDirty, "An open scene is dirty.");
            Need(!SceneManager.GetSceneByPath(RoaPreparedSettlementGroundBaker.ScenePath).isLoaded, "Klyuchi must not already be open.");
            if (_setup.Length != 0) return;
            // Established preparation pattern: batch starts with an unsaved
            // empty scene, which Additive OpenScene otherwise may reject.
            _scratch = "Assets/Editor/HeightMetadataScratch_" + Guid.NewGuid().ToString("N");
            Need(!Directory.Exists(_scratch) && !File.Exists(_scratch + ".meta"), "Scratch identity collision.");
            Need(!string.IsNullOrEmpty(AssetDatabase.CreateFolder("Assets/Editor", Path.GetFileName(_scratch))), "Could not create owned scratch folder.");
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            Need(EditorSceneManager.SaveScene(scene, _scratch + "/Empty.unity"), "Could not save owned empty admission scene.");
            _report["ownedScratchFolder"] = _scratch;
        }
        public static void Run()
        {
            Need(_report == null && Application.isBatchMode && !AssetDatabase.IsAssetImportWorkerProcess()
                && !EditorApplication.isPlayingOrWillChangePlaymode && !EditorApplication.isCompiling && !BuildPipeline.isBuildingPlayer,
                "Use one root-owned idle primary batch Editor.");
            Need(EditorUserBuildSettings.activeBuildTarget == BuildTarget.StandaloneWindows64,
                "Start this metadata/native fixture process with -buildTarget Win64; no platform switch is performed.");
            string id = Guid.NewGuid().ToString("N"); string prefix = "Logs/game-quality-goal/prepared-height-metadata-admission-" + id;
            _reportPath = prefix + ".json"; _artifacts = prefix; Directory.CreateDirectory(_artifacts);
            _report = new JObject { ["schema"] = "roa.heightMetadataAdmission.v1", ["status"] = "RUNNING", ["startedUtc"] = DateTime.UtcNow.ToString("o"),
                ["snapshots"] = new JArray(), ["nativeTarget"] = "StandaloneWindows64", ["existingPackedPublicationTarget"] = "WebGL",
                ["newFreshnessCertificate"] = false, ["fullPlayerBuilt"] = false, ["productionMapAccepted"] = false,
                ["browserOrMobileAccepted"] = false, ["actualFpsMeasured"] = false };
            try
            {
                PrepareSceneIfNeeded(); Stage("capturing-before-authoring"); FixedFiles.Clear();
                foreach (string path in new[] { RoaPreparedSettlementGroundBaker.ScenePath, RoaPreparedSettlementGroundBaker.ScenePath + ".meta",
                    Kromka.KromkaLocationSceneCatalog.WorldMapScenePath, Kromka.KromkaLocationSceneCatalog.WorldMapScenePath + ".meta",
                    RoaWorldMapHeightCatalog.CatalogAssetPath, RoaWorldMapHeightCatalog.CatalogAssetPath + ".meta", V4Receipt, V4Receipt + ".meta",
                    RoaWorldMapPackedHeightCatalog.CatalogAssetPath + ".meta", GroundReceipt + ".meta", PackedReceipt + ".meta" })
                    FixedFiles.Add(path, Hash(path));
                var groundBefore = Snapshot("before-ground-receipt", GroundReceipt);
                var packedBefore = Snapshot("before-packed-receipt", PackedReceipt);
                var catalogBefore = Snapshot("before-packed-catalog", RoaWorldMapPackedHeightCatalog.CatalogAssetPath);
                Snapshot("before-v4-catalog", RoaWorldMapHeightCatalog.CatalogAssetPath); Snapshot("before-v4-receipt", V4Receipt);
                _currentInputs = RoaPreparedSettlementGroundBaker.InputHashes();
                File.WriteAllText(_artifacts + "/before-current-ground-inputs.json", _currentInputs.ToString() + "\n");
                _report["beforePhysicalSHA256"] = groundBefore["physicalSHA256"]?.DeepClone();
                Stage("existing-focused-klyuchi-bake-two-variants"); RoaPreparedSettlementGroundBaker.Bake();
                var groundAfter = Snapshot("after-ground-receipt", GroundReceipt); RoaPreparedSettlementGroundBaker.ValidateFresh();
                Need((string)groundAfter["status"] == "SAVED_RELOADED_EQUIVALENT" && (string)groundBefore["status"] == "SAVED_RELOADED_EQUIVALENT",
                    "Ground before/after receipts do not represent saved/reloaded equivalence.");
                Need(JToken.DeepEquals(groundBefore["outputs"], groundAfter["outputs"])
                    && (string)groundBefore["physicalSHA256"] == (string)groundAfter["physicalSHA256"]
                    && (string)groundBefore["sceneSHA"] == (string)groundAfter["sceneSHA"], "Map-only code change altered prepared ground outputs, physical scene or saved scene bytes.");
                Need(JToken.DeepEquals(_currentInputs, groundAfter["inputs"]) && JToken.DeepEquals(_currentInputs, RoaPreparedSettlementGroundBaker.InputHashes()),
                    "Current paint input closure changed across the focused bake.");
                _report["ground"] = new JObject { ["status"] = "PASS_EXISTING_TWO_VARIANT_BAKE", ["outputFilesIncludingMeta"] = ((JObject)groundAfter["outputs"]).Count,
                    ["outputsUnchanged"] = true, ["physicalAndSavedSceneUnchanged"] = true, ["currentInputsStable"] = true,
                    ["evidence"] = groundAfter["baselineEvidence"]?.DeepClone(), ["receiptSHA256"] = Hash(GroundReceipt) };
                Stage("existing-packed-webgl-revalidation-no-bundle-build");
                RoaWorldMapPackedHeightAuthoring.RevalidateExistingOutputs(BuildTarget.WebGL);
                var revalidation = Snapshot("packed-revalidation-report", RevalidationReport);
                Need((string)revalidation["status"] == "PASS_REVALIDATED_EXISTING_OUTPUTS" && (int?)revalidation["regeneratedEqual"] == 214
                    && (int?)revalidation["bundleBuilds"] == 0 && (int?)revalidation["payloadFilesWritten"] == 0 && (int?)revalidation["bundleFilesWritten"] == 0
                    && (bool?)revalidation["payloadAndBundleBytesUnchanged"] == true && (bool?)revalidation["existingOutputReceiptFieldsUnchanged"] == true
                    && (bool?)revalidation["sourceSceneUntouched"] == true && (int?)revalidation["manifestSidecarsBootstrapped"] == 0,
                    "Existing packed revalidation did not preserve the complete current publication.");
                var packedAfter = Snapshot("after-packed-receipt", PackedReceipt);
                var catalogAfter = Snapshot("after-packed-catalog", RoaWorldMapPackedHeightCatalog.CatalogAssetPath);
                var expectedCatalog = (JObject)catalogBefore.DeepClone(); expectedCatalog["ProducerFingerprint"] = catalogAfter["ProducerFingerprint"]?.DeepClone();
                var expectedReceipt = (JObject)packedBefore.DeepClone(); expectedReceipt["producerFingerprint"] = packedAfter["producerFingerprint"]?.DeepClone();
                expectedReceipt["catalogSHA256"] = packedAfter["catalogSHA256"]?.DeepClone();
                Need(JToken.DeepEquals(expectedCatalog, catalogAfter) && JToken.DeepEquals(expectedReceipt, packedAfter)
                    && (string)packedAfter["catalogSHA256"] == Hash(RoaWorldMapPackedHeightCatalog.CatalogAssetPath)
                    && (string)packedAfter["producerFingerprint"] == (string)catalogAfter["ProducerFingerprint"],
                    "Packed revalidation changed fields beyond the existing producer/catalog binding metadata.");
                Need(FixedFiles.All(pair => Hash(pair.Key) == pair.Value), "Existing authoring changed a fixed scene, V4 publication or metadata GUID file.");
                _report["packed"] = new JObject { ["status"] = "PASS_EXISTING_REVALIDATION_214", ["reportSHA256"] = Hash(RevalidationReport),
                    ["catalogSHA256"] = Hash(RoaWorldMapPackedHeightCatalog.CatalogAssetPath), ["receiptSHA256"] = Hash(PackedReceipt),
                    ["payloadsBundlesAndAllOutputRowsUnchanged"] = true, ["onlyProducerBindingMetadataChanged"] = true,
                    ["geometryAndV4BytesNotRewritten"] = true };
                Stage("actual-serialized-metadata-and-native-owner-fixture");
                RoaWorldMapPackedHeightMetadataProbe.Begin(Hash(RoaWorldMapPackedHeightCatalog.CatalogAssetPath), Hash(PackedReceipt));
                _deadline = EditorApplication.timeSinceStartup + 900; EditorApplication.update += Tick; Write();
            }
            catch (Exception error) when (!(error is OutOfMemoryException)) { Finish(error); }
        }
        static void Tick()
        {
            if (RoaWorldMapPackedHeightMetadataProbe.IsRunning)
            {
                if (EditorApplication.timeSinceStartup > _deadline) Finish(new TimeoutException("Owned metadata fixture exceeded its900second deadline; cleanup is not accepted."));
                return;
            }
            try
            {
                string path = RoaWorldMapPackedHeightMetadataProbe.CurrentReportPath;
                var child = Snapshot("metadata-native-fixture", path);
                _report["fixture"] = new JObject { ["path"] = path, ["sha256"] = Hash(path), ["status"] = child["status"]?.DeepClone() };
                Need(RoaWorldMapPackedHeightMetadataProbe.LastSucceeded
                    && (string)child["status"] == "PASS_METADATA32_CANONICAL_AND_ONE_NATIVE_SERIALIZED_OWNER_ONLY", "Metadata/native fixture failed.");
                var cleanup = child["cleanup"] as JObject; Need(cleanup != null, "Metadata/native fixture cleanup proof missing.");
                foreach (string field in new[] { "nativeAssetsDestroyed", "foreignBundlesUnchanged", "previewClosedOwnedClonesDisposed",
                    "catalogProbeOverrideRemoved", "bundleRootRestored", "ownedPrefabAndNativeOutputsRemoved",
                    "sourceFilesAndImportsUnchanged", "originalSceneStateAndSelectionRestored" })
                    Need((bool?)cleanup[field] == true, "Metadata/native fixture cleanup failed: " + field);
                var state = cleanup["state"] as JObject; Need(state != null, "Metadata/native fixture cleanup counters missing.");
                foreach (string field in new[] { "entries", "accountedBytes", "loads", "unloads", "readers", "geometryLeases", "borrowedLeases", "legacyReaders", "residentOwners" })
                    Need((long?)state[field] == 0, "Metadata/native fixture counter did not drain: " + field);
                Need(FixedFiles.All(pair => Hash(pair.Key) == pair.Value), "Metadata/native fixture changed a fixed scene/V4/meta file.");
                Need(JToken.DeepEquals(_currentInputs, RoaPreparedSettlementGroundBaker.InputHashes()), "Metadata fixture changed current ground inputs.");
                Need(Hash(GroundReceipt) == (string)_report["ground"]["receiptSHA256"]
                    && Hash(PackedReceipt) == (string)_report["packed"]["receiptSHA256"]
                    && Hash(RoaWorldMapPackedHeightCatalog.CatalogAssetPath) == (string)_report["packed"]["catalogSHA256"], "Metadata/native fixture changed newly validated receipts/catalog.");
                Finish(null);
            }
            catch (Exception error) when (!(error is OutOfMemoryException)) { Finish(error); }
        }
        static void Finish(Exception error)
        {
            if (_finished) return; _finished = true; EditorApplication.update -= Tick;
            _report["status"] = error == null ? Success : "FAIL"; if (error != null) { _report["error"] = error.ToString(); Debug.LogException(error); }
            try
            {
                if (_scratch != null)
                {
                    Need(Path.GetFullPath(_scratch).StartsWith(Path.GetFullPath("Assets/Editor") + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                        && Path.GetFileName(_scratch).StartsWith("HeightMetadataScratch_", StringComparison.Ordinal), "Unsafe scratch cleanup path.");
                    Need(SceneManager.sceneCount == 1 && SceneManager.GetActiveScene().path == _scratch + "/Empty.unity"
                        && !SceneManager.GetActiveScene().isDirty, "Scratch setup changed; preserve it rather than discarding unrelated scene state.");
                    EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
                    Need(AssetDatabase.DeleteAsset(_scratch), "Owned scratch scene folder was not removed.");
                }
                bool restored = _setup != null && JToken.DeepEquals(Setup(_setup), Setup(EditorSceneManager.GetSceneManagerSetup()));
                _report["wrapperCleanup"] = new JObject { ["initialSceneSetupRestored"] = restored,
                    ["ownedScratchRemoved"] = _scratch == null || !Directory.Exists(_scratch) && !File.Exists(_scratch + ".meta"),
                    ["fixedFilesUnchanged"] = FixedFiles.All(pair => Hash(pair.Key) == pair.Value) };
                Need(restored, "Initial saved/empty batch scene setup was not restored.");
            }
            catch (Exception cleanup) { _report["status"] = "FAIL"; _report["wrapperCleanupError"] = cleanup.ToString(); }
            _report["finishedUtc"] = DateTime.UtcNow.ToString("o"); Write();
            EditorApplication.Exit((string)_report["status"] == Success ? 0 : 1);
        }
    }
}
#endif
