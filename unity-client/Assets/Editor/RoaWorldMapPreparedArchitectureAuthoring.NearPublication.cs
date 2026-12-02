#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Kromka;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using RealmOfAshes.World;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    // NEW consumer of an immutable geometry receipt. Producer() and its13 sources remain unchanged.
    // This publishes a two-sector NEAR payload, not a usable complete map or96MiB admission.
    public static partial class RoaWorldMapPreparedArchitectureAuthoring
    {
        const string NearPublicationScript = "Assets/Editor/RoaWorldMapPreparedArchitectureAuthoring.NearPublication.cs";
        public static void RunNearPublication()
        {
            Need(Application.isBatchMode, "near payload publication Run requires an owned batch");
            try
            {
                ExecuteNearPublication(Environment.GetEnvironmentVariable("ROA_NEAR_PUBLICATION_ADMISSION"),
                    Environment.GetEnvironmentVariable("ROA_NEAR_PUBLICATION_ADMISSION_SHA256"));
                EditorApplication.Exit(0);
            }
            catch (Exception error) { Debug.LogException(error); EditorApplication.Exit(2); }
        }

        /// <summary>Synchronous batch payload build; returns the new scoped report, never exits the Editor.
        /// Start Unity with -buildTarget WebGL. No active-target switch, map load, Mesh bake or StreamingAssets promotion.</summary>
        public static string ExecuteNearPublication(string admissionPath, string expectedAdmissionSHA256)
        {
            Need(Application.isBatchMode && Application.unityVersion == "6000.5.8f1", "owned matching-engine batch required");
            Need(_job == null && !BuildPipeline.isBuildingPlayer && !EditorApplication.isCompiling && !EditorApplication.isUpdating
                && !EditorApplication.isPlayingOrWillChangePlaymode && !AssetDatabase.IsAssetImportWorkerProcess(), "idle main Editor required");
            Need(EditorUserBuildSettings.activeBuildTarget == BuildTarget.WebGL, "WebGL must be the already active startup target");
            Need(NearPath(admissionPath, "Logs/game-quality-goal/") && RoaWorldMapPreparedRenderCatalog.IsHash(expectedAdmissionSHA256),
                "explicit project-local accepted admission and SHA256 required");
            LastSucceeded = false;
            var job = new Job(false);
            job.ConfigureNearPublication(admissionPath, expectedAdmissionSHA256);
            _job = job;
            CurrentReportPath = job.NearPublicationReportPath; CurrentManifestPath = job.ManifestPath; CurrentBundleRoot = job.BundleRoot;
            Exception failure = null;
            try { while (job.Step()) job.Progress(); }
            catch (Exception error) { failure = error; }
            finally
            {
                try { job.Cleanup(); } catch (Exception cleanup) { failure = failure == null ? cleanup : new AggregateException(failure, cleanup); }
                try { job.FinishNearPublicationReport(failure); } catch (Exception report) { failure = failure == null ? report : new AggregateException(failure, report); }
                _job = null; LastSucceeded = failure == null && job.NearPublicationSucceeded;
            }
            if (failure != null) throw new InvalidOperationException("Retained near publication failed; see " + CurrentReportPath, failure);
            Need(LastSucceeded, "near publication did not finish its scoped payload/cleanup contract");
            return CurrentReportPath;
        }
        static bool NearPath(string value, string prefix) => value != null && value.StartsWith(prefix, StringComparison.Ordinal)
            && !value.Contains("..") && value.IndexOfAny(new[] { '\\', ':', '\0', '\r', '\n' }) < 0;

        sealed partial class Job
        {
            string _nearAdmissionPath, _nearAdmissionSHA256, _nearRecipePath, _nearRecipeSHA256, _nearConsumerFingerprint;
            JObject _nearAdmission, _nearRecipe;
            readonly JArray _nearImportSnapshots = new JArray();
            int _nearReusedPrefabs;
            bool _nearPayloadPublished;
            public string NearPublicationReportPath => "Logs/game-quality-goal/prepared-near-payload-publication-" + _id + ".json";
            public bool NearPublicationSucceeded => _nearPayloadPublished && _publicationComplete && _cleanupComplete;
            public void ConfigureNearPublication(string admissionPath, string admissionSHA256)
            {
                Need(_stack.Count == 1 && _sources.Count == 0 && _chunks.Count == 0, "near consumer requires an unstarted fresh job");
                (_stack.Pop() as IDisposable)?.Dispose(); // The old Execute iterator has never run.
                _nearAdmissionPath = admissionPath; _nearAdmissionSHA256 = admissionSHA256;
                _stack.Push(ExecuteRetainedNearPublication());
            }
            void NearBind(string path, string expectedSHA256)
            {
                Need(!string.IsNullOrEmpty(path) && File.Exists(path) && RoaWorldMapPreparedRenderCatalog.IsHash(expectedSHA256)
                    && FileHash(path) == expectedSHA256, "retained input changed: " + path);
                if (_sources.TryGetValue(path, out string previous)) Need(previous == expectedSHA256, "retained source was rebound: " + path);
                Remember(path);
            }
            JObject NearRead(string path, string expectedSHA256)
            {
                NearBind(path, expectedSHA256);
                byte[] bytes = File.ReadAllBytes(path);
                using var hash = SHA256.Create();
                Need(Hex(hash.ComputeHash(bytes)) == expectedSHA256, "retained JSON changed while reading: " + path);
                return JObject.Parse(Encoding.UTF8.GetString(bytes));
            }
            void NearSnapshotImport(string path, string historicalImportHash)
            {
                Need(Regex.IsMatch(historicalImportHash ?? "", "^[a-f0-9]{32}$"), "missing historical saved-import proof: " + path);
                string current = AssetDatabase.GetAssetDependencyHash(path).ToString();
                Need(_dependencies.TryGetValue(path, out string remembered) && remembered == current, "current target import changed: " + path);
                _nearImportSnapshots.Add(new JObject { ["path"] = path, ["historicalNearTarget"] = _nearRecipe.Value<string>("target"),
                    ["historicalImportHash"] = historicalImportHash, ["currentTarget"] = _target.ToString(), ["currentImportHash"] = current,
                    ["crossTargetImportHashesClaimedEqual"] = false });
            }
            RoaWorldMapPreparedRenderCatalog.Zone[] NearZones(JArray sourceRows)
            {
                var catalog = RoaWorldMapHeightCatalog.Parse(File.ReadAllText(RoaWorldMapHeightCatalog.CatalogAssetPath));
                var result = new List<RoaWorldMapPreparedRenderCatalog.Zone>();
                foreach (string zone in HeavyZones.OrderBy(value => value, StringComparer.Ordinal))
                {
                    var rows = sourceRows.OfType<JObject>().Where(row => row.Value<string>("zoneId") == zone).ToArray();
                    var ground = rows.Single(row => row.Value<string>("kind") == "base" && row.Value<string>("mesh").StartsWith("WorldSectorGround_", StringComparison.Ordinal));
                    string owner = zone + "_LocalAppearance", prefix = "sector/" + owner + "/";
                    var entry = catalog.Entries.Single(item => item.Context.StartsWith(prefix, StringComparison.Ordinal)
                        && item.Context.EndsWith("/" + RoaWorldMapHeightCatalog.MobileRole, StringComparison.Ordinal)
                        && item.SourceGuid == ground.Value<string>("sourceGuid") && item.SourceLocalId.ToString(CultureInfo.InvariantCulture) == ground.Value<string>("sourceLocalId")
                        && item.SourcePath == ground.Value<string>("sourcePath") && item.MeshName == ground.Value<string>("mesh"));
                    string encoded = entry.Context.Split('/')[2]; Need(encoded.Length == 32, "invalid saved sector rectangle context");
                    float F(int at) => BitConverter.Int32BitsToSingle(unchecked((int)uint.Parse(encoded.Substring(at, 8), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture)));
                    var minimum = new Vector2(F(0), F(8)); var maximum = new Vector2(F(16), F(24));
                    Need(RoaWorldMapHeightCatalog.SectorContext(owner, minimum, maximum, RoaWorldMapHeightCatalog.MobileRole) == entry.Context
                        && maximum.x == minimum.x + 20f && maximum.y == minimum.y + 20f, "saved ground context no longer has its exact20km rectangle");
                    result.Add(new RoaWorldMapPreparedRenderCatalog.Zone { Id = zone, Context = entry.Context, MapMin = minimum, MapMax = maximum,
                        SourceArchitectureMeshes = rows.Length, SourceRawGeometryBytes = rows.Sum(row => row.Value<long>("rawBytes")) });
                }
                return result.ToArray();
            }
            IEnumerator ExecuteRetainedNearPublication()
            {
                VerifyMaterialInitializationPolicyCases();
                Need(!Directory.Exists(AssetsRoot) && !AssetDatabase.IsValidFolder(AssetsRoot) && !Directory.Exists(BundleRoot), "refusing reused output paths");
                _phase = "binding-retained-near-admission-and-recipe"; Progress(true);
                _nearAdmission = NearRead(_nearAdmissionPath, _nearAdmissionSHA256);
                Need(_nearAdmission.Value<string>("schema") == "roa.exactNearFoundationAdmission.v1"
                    && _nearAdmission.Value<string>("status") == "PASS_EXACT_NEAR_FOUNDATION_ADMISSION_ONLY" && _nearAdmission.Value<bool>("admitted")
                    && _nearAdmission.Value<bool>("sourceProjectionVerified") && _nearAdmission.Value<int>("sourceMeshCount") == 33
                    && _nearAdmission.Value<int>("nearPartitions") == 721 && _nearAdmission.Value<long>("sourceRawBytes") == 218788420L
                    && !_nearAdmission.Value<bool>("farReady") && !_nearAdmission.Value<bool>("productionStripAllowed"), "complete accepted exact33/721 authority required");
                string childPath = _nearAdmission.Value<string>("childPath");
                Need(NearPath(childPath, "Logs/game-quality-goal/"), "unsafe retained geometry report path");
                var child = NearRead(childPath, _nearAdmission.Value<string>("childSHA256"));
                Need(child.Value<string>("status") == "PASS_EXACT_NEAR_FOUNDATION_ONLY" && child.Value<string>("producerFingerprint") == _producer
                    && child.Value<bool>("sourceBytesAndImportsUnchanged") && child.Value<bool>("originalEditorStateRestored"), "retained geometry producer/cleanup changed");
                string oldRoot = child.Value<string>("assetsRoot"), oldId = child.Value<string>("publicationId");
                Need(Regex.IsMatch(oldId ?? "", "^[a-f0-9]{32}$") && oldRoot == Parent + "/" + oldId, "invalid retained asset owner");
                _nearRecipePath = _nearAdmission.Value<string>("nearFoundationPath"); _nearRecipeSHA256 = _nearAdmission.Value<string>("nearFoundationSHA256");
                Need(_nearRecipePath == oldRoot + "/near-foundation.json", "foreign retained recipe");
                _nearRecipe = NearRead(_nearRecipePath, _nearRecipeSHA256);
                Need(_nearRecipe.Value<string>("schema") == "roa.twoHeavyExactNearFoundation.v1"
                    && _nearRecipe.Value<string>("status") == "EXACT_NEAR_OFFLINE_PROOF_ONLY_NOT_RUNTIME_CATALOG"
                    && _nearRecipe.Value<string>("publicationId") == oldId && _nearRecipe.Value<string>("producerFingerprint") == _producer
                    && _nearRecipe.Value<string>("target") == "StandaloneWindows64"
                    && _nearRecipe.Value<bool>("allExpandedRecordsAndFreshGuidDiskImportsVerified")
                    && _nearRecipe.Value<bool>("nativeRelativeTrsBoundsAndProbeContextVerified") && !_nearRecipe.Value<bool>("productionStripAllowed"), "invalid immutable near proof");
                var inputs = _nearRecipe["sourceInputs"] as JArray; var rows = _nearRecipe["near"] as JArray;
                var sourceRows = _nearRecipe["sourceRows"] as JArray; var materials = _nearRecipe["sharedMaterialDerivatives"] as JArray;
                Need(inputs != null && rows != null && rows.Count == 721 && sourceRows != null && sourceRows.Count == 33
                    && sourceRows.Sum(row => row.Value<long>("rawBytes")) == 218788420L && materials != null && materials.Count == 27,
                    "retained source/part/material coverage changed");
                var expected = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var row in inputs)
                {
                    string path = row.Value<string>("path"), sha = row.Value<string>("sha256");
                    Need(path != null && expected.TryAdd(path, sha), "duplicate/missing retained source file");
                }
                // All immutable source and derivative bytes are checked BEFORE creating any new output or loading render assets.
                foreach (var pair in expected.OrderBy(pair => pair.Key, StringComparer.Ordinal)) NearBind(pair.Key, pair.Value);
                Need(_sources.TryGetValue(KromkaLocationSceneCatalog.WorldMapScenePath, out string sceneSHA) && sceneSHA == _nearRecipe.Value<string>("sourceSceneSHA256"), "retained scene identity changed");
                Need(_sources.TryGetValue(RoaWorldMapPackedHeightCatalog.CatalogAssetPath, out string heightSHA) && heightSHA == _nearRecipe.Value<string>("heightPublicationSHA256"), "retained height publication identity changed");
                Remember(NearPublicationScript); Need(File.Exists(NearPublicationScript + ".meta"), "consumer script meta absent");
                _nearConsumerFingerprint = Hash(_producer + "\n" + NearPublicationScript + "=" + FileHash(NearPublicationScript)
                    + "\nmeta=" + FileHash(NearPublicationScript + ".meta") + "\nnear=" + _nearRecipeSHA256 + "\ntarget=" + _target);
                _document = new RoaWorldMapPreparedRenderCatalog.Document { Version = 2, Target = _target.ToString(), PublicationId = _id,
                    PublicationKind = RoaWorldMapPreparedRenderCatalog.ProbePublication, ProducerFingerprint = _nearConsumerFingerprint,
                    SourceSceneSHA256 = sceneSHA, HeightPublicationSHA256 = heightSHA, SourceZoneCount = 2,
                    FarReady = false, BaseBudgetVerified = false, Zones = NearZones(sourceRows) };
                _sourceRows.Merge(sourceRows.DeepClone());
                var typed = rows.OfType<JObject>().Select(row => (row, spec: JsonUtility.FromJson<RoaWorldMapPreparedRenderCatalog.Chunk>(row["specificationWithoutTargetBundle"].ToString(Formatting.None))))
                    .OrderBy(item => item.spec.Key, StringComparer.Ordinal).ToArray();
                Need(typed.Length == 721 && typed.Select(item => item.spec.Key).Distinct(StringComparer.Ordinal).Count() == typed.Length, "duplicate retained part keys");
                var sourceMembership = new HashSet<string>(StringComparer.Ordinal);
                foreach (var source in sourceRows)
                {
                    var covered = typed.Where(item => item.spec.SourceGuid == source.Value<string>("sourceGuid") && item.spec.SourceLocalId == source.Value<string>("sourceLocalId")
                        && item.spec.SourcePath == source.Value<string>("sourcePath") && item.spec.SourceMeshName == source.Value<string>("mesh")
                        && item.spec.GeometryFingerprint == source.Value<string>("geometryFingerprint") && item.spec.ZoneId == source.Value<string>("zoneId")).ToArray();
                    Need(covered.Length == source.Value<int>("chunks"), "retained source partition membership changed");
                    foreach (var part in covered) Need(sourceMembership.Add(part.spec.Key), "retained part belongs to multiple source rows");
                    foreach (var submesh in covered.GroupBy(item => item.spec.SubMesh))
                    { int first = 0; foreach (var part in submesh.OrderBy(item => item.spec.FirstTriangle)) { Need(part.spec.FirstTriangle == first, "retained triangle order/gap changed"); first = checked(first + part.spec.TriangleCount); } }
                }
                Need(sourceMembership.Count == typed.Length, "retained part has no canonical source row");
                var materialByPath = materials.OfType<JObject>().ToDictionary(row => row.Value<string>("path"), StringComparer.Ordinal);
                foreach (var item in typed)
                {
                    Need(Regex.IsMatch(item.spec.Key ?? "", "^c_[0-9]{6}$") && item.row.Value<string>("key") == item.spec.Key
                        && item.spec.Role == RoaWorldMapPreparedRenderCatalog.NearRole && item.spec.RawGeometryBytes > 0
                        && item.spec.RawGeometryBytes <= RoaWorldMapPreparedRenderCatalog.MaximumChunkRawBytes
                        && item.spec.TriangleCount > 0 && item.spec.TriangleCount <= 8192 && item.spec.SubMesh >= 0, "invalid retained partition");
                    foreach (string kind in new[] { "mesh", "prefab" })
                    {
                        string path = item.row.Value<string>(kind + "Path");
                        Need(NearPath(path, oldRoot + (kind == "mesh" ? "/Meshes/" : "/Chunks/")), "foreign retained derivative path");
                        NearBind(path, item.row.Value<string>(kind + "SHA256")); NearBind(path + ".meta", item.row.Value<string>(kind + "MetaSHA256"));
                        NearSnapshotImport(path, item.row.Value<string>(kind + "ImportHash"));
                    }
                    Need(item.spec.AssetName == item.row.Value<string>("prefabPath").ToLowerInvariant()
                        && materialByPath.ContainsKey(item.row.Value<string>("materialPath")), "retained asset/material linkage changed");
                }
                foreach (var row in materials)
                {
                    string path = row.Value<string>("path"); Need(NearPath(path, oldRoot + "/Shared/"), "foreign retained material");
                    NearBind(path, row.Value<string>("sha256")); NearBind(path + ".meta", row.Value<string>("metaSHA256")); NearSnapshotImport(path, row.Value<string>("importHash"));
                }
                CheckSources();
                Folder(Parent); _rootGuid = AssetDatabase.CreateFolder(Parent, _id); Need(!string.IsNullOrEmpty(_rootGuid), "could not create new manifest owner");
                _phase = "preparing-retained27-material-shared-closure"; Progress(true);
                foreach (var row in materials)
                {
                    string path = row.Value<string>("path"); var material = AssetDatabase.LoadAssetAtPath<Material>(path);
                    Need(material != null && !EditorUtility.IsDirty(material), "retained shared material missing/dirty");
                    RegisterMaterialResources(material, path); _materialPreflightCount++; yield return null;
                }
                _materialPreflightComplete = true; PrepareMaterialBaselines(); CheckSources();
                _phase = "linking-retained721-prefabs-without-geometry-bake"; Progress(true);
                foreach (var item in typed)
                {
                    string prefabPath = item.row.Value<string>("prefabPath"), meshPath = item.row.Value<string>("meshPath"), materialPath = item.row.Value<string>("materialPath");
                    var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath);
                    Need(prefab != null && !EditorUtility.IsDirty(prefab)
                        && prefab.GetComponentsInChildren<Component>(true).All(component => component is Transform || component is MeshFilter || component is MeshRenderer), "retained prefab acquired behavior/unsaved state");
                    var filters = prefab.GetComponentsInChildren<MeshFilter>(true); var renderers = prefab.GetComponentsInChildren<MeshRenderer>(true);
                    Need(filters.Length == 1 && renderers.Length == 1 && filters[0].gameObject == renderers[0].gameObject
                        && renderers[0].sharedMaterials.Length == 1 && renderers[0].sharedMaterial == AssetDatabase.LoadAssetAtPath<Material>(materialPath)
                        && filters[0].sharedMesh == AssetDatabase.LoadAssetAtPath<Mesh>(meshPath), "retained prefab Mesh/material reference changed");
                    Mesh mesh = filters[0].sharedMesh;
                    Need(mesh != null && !mesh.isReadable && !EditorUtility.IsDirty(mesh) && mesh.subMeshCount == 1
                        && mesh.GetTopology(0) == MeshTopology.Triangles && mesh.GetIndexCount(0) == (uint)item.spec.TriangleCount * 3
                        && RawBytes(mesh) == item.spec.RawGeometryBytes, "retained target Mesh metadata differs from accepted file");
                    foreach (string dependency in AssetDatabase.GetDependencies(prefabPath, true))
                    { Need(!dependency.StartsWith("Assets/Art/Kromka/WorldSectorSurfaces/", StringComparison.Ordinal) && dependency != item.spec.SourcePath, "prefab retains whole original source geometry"); RememberAsset(dependency); }
                    _chunks.Add(new SavedChunk { MeshPath = meshPath, PrefabPath = prefabPath, MaterialPath = materialPath, Specification = item.spec });
                    _nearReusedPrefabs++; yield return null;
                }
                Need(_chunks.Count == 721 && _materialPaths.Count == 27, "retained publication coverage incomplete");
                CheckSources(); _phase = "building-webgl-retained-near-payloads"; Progress(true);
                yield return BuildBundles();
                PublishManifest(); _nearPayloadPublished = true; _phase = "near-payload-publication-complete"; Progress(true);
            }
            public void FinishNearPublicationReport(Exception error)
            {
                Need(!File.Exists(NearPublicationReportPath), "refusing historical report overwrite");
                var outputs = new JArray();
                if (_document?.Shared != null && _document.Chunks != null)
                    foreach (var bundle in _document.Shared.Concat(_document.Chunks.Select(chunk => chunk.Bundle)))
                    {
                        string path = BundleRoot + "/" + bundle.File;
                        if (File.Exists(path) && File.Exists(path + ".manifest")) outputs.Add(new JObject { ["path"] = path, ["bytes"] = new FileInfo(path).Length,
                            ["sha256"] = FileHash(path), ["crc"] = bundle.Crc, ["sidecarSHA256"] = FileHash(path + ".manifest"), ["sidecarBytes"] = new FileInfo(path + ".manifest").Length });
                    }
                var report = new JObject { ["schema"] = "roa.retainedNearPayloadPublication.v1",
                    ["status"] = error == null && NearPublicationSucceeded ? "PASS_RETAINED_EXACT_NEAR_WEBGL_PAYLOADS_ONLY" : "FAIL",
                    ["publicationId"] = _id, ["target"] = _target.ToString(), ["consumerFingerprint"] = _nearConsumerFingerprint,
                    ["geometryProducer13Fingerprint"] = _producer, ["producer13Modified"] = false,
                    ["acceptedAdmissionPath"] = _nearAdmissionPath, ["acceptedAdmissionSHA256"] = _nearAdmissionSHA256,
                    ["nearRecipePath"] = _nearRecipePath, ["nearRecipeSHA256"] = _nearRecipeSHA256,
                    ["manifestPath"] = ManifestPath, ["manifestSHA256"] = File.Exists(ManifestPath) ? FileHash(ManifestPath) : null,
                    ["bundleRoot"] = BundleRoot, ["progressPath"] = ReportPath + ".progress.json", ["lastPhase"] = _phase,
                    ["reusedPrefabs"] = _nearReusedPrefabs, ["sourceMeshes"] = _sourceRows.Count, ["sharedMaterials"] = _materialPaths.Count,
                    ["geometryRebaked"] = false, ["expandedByteProofReexecuted"] = false, ["freshGuidProofReexecuted"] = false,
                    ["canonicalMapLoadedOrSaved"] = false, ["activeTargetChangedByThisCode"] = false, ["streamingAssetsPromoted"] = false,
                    ["historicalGeometryAuthorityReused"] = true, ["currentTargetImports"] = _nearImportSnapshots,
                    ["crossTargetNativePayloadGeometryAccepted"] = false, ["sourceArchitecture"] = _sourceRows,
                    ["materialPreflightComplete"] = _materialPreflightComplete, ["materialPreflightUniqueSources"] = _materialPreflightCount,
                    ["materialBaselinesCommitted"] = _materialBaselinesCommitted, ["materialBaselineWarmups"] = _materialBaselineWarmups,
                    ["shaderPositionPolicies"] = _shaderPolicies, ["dependencyPartition"] = _sharedDependencyRows,
                    ["chunkAdmission"] = _chunkAdmissionRows, ["chunksWithinReservationCap"] = _chunkAdmissionRows.Count(row => row.Value<bool>("fitsUnchanged96MiBCap")),
                    ["chunksBlockedByReservationCap"] = _chunkAdmissionRows.Count(row => !row.Value<bool>("fitsUnchanged96MiBCap")),
                    ["reservationFormulaChanged"] = false, ["reservationCapBytes"] = RoaWorldMapPreparedRenderCache.DefaultBudgetBytes,
                    ["losslessBundleBuildInvoked"] = _losslessBuildInvoked, ["originalVertexChannelCompressionMask"] = _originalVertexMask,
                    ["vertexChannelCompressionSettingRestored"] = _vertexMaskRestored, ["outputs"] = outputs,
                    ["sourceBytesAndCurrentImportsUnchanged"] = _cleanupComplete, ["originalEditorStateRestored"] = _cleanupComplete,
                    ["sourceInputs"] = new JArray(_sources.Select(pair => new JObject { ["path"] = pair.Key, ["sha256"] = pair.Value })),
                    ["farReady"] = false, ["productionStripAllowed"] = false, ["wholeMapAccepted"] = false,
                    ["runtimeLoadingOr96MiBAdmissionAccepted"] = false, ["gpuOrFpsOrBrowserAccepted"] = false,
                    ["limits"] = new JArray("Immutable exact33/721 Win64 proof is reused, not re-created or promoted into WebGL native byte proof.",
                        "Current WebGL import hashes are frozen independently; equality to historical Win64 hashes is deliberately not asserted.",
                        "Existing conservative RGBA shared reservations, transitive dependency-first graph checks and lossless bundle build policy are unchanged.",
                        "Outputs remain a new Library payload set plus a string-only derivative manifest. No production scene, StreamingAssets or runtime caller is changed.",
                        "A two-sector near-only publication cannot satisfy the existing production far/base/full197 gates."),
                    ["error"] = error?.ToString() };
                Directory.CreateDirectory(Path.GetDirectoryName(NearPublicationReportPath));
                File.WriteAllText(NearPublicationReportPath, report.ToString() + "\n", new UTF8Encoding(false));
            }
        }
    }
}
#endif
