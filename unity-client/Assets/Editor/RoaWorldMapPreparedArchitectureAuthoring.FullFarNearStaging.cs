#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Kromka;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using RealmOfAshes.World;
using Unity.Collections;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    public static partial class RoaWorldMapPreparedArchitectureAuthoring
    {
        internal static JObject[] SelectFarReportRows(JObject report, JToken pointer)
        {
            var outputs = report?["outputs"] as JArray;
            Need(outputs != null && outputs.All(row => row is JObject), "Far report output rows missing");
            var rows = outputs.Cast<JObject>().ToArray();
            var keys = rows.Select(row => row.Value<string>("key")).ToArray();
            Need(rows.Length == report.Value<int?>("completedSourceCount")
                && keys.All(key => !string.IsNullOrEmpty(key)) && keys.Distinct(StringComparer.Ordinal).Count() == keys.Length,
                "Far report output domain differs");
            var selection = pointer?["selectedKeys"];
            if (selection == null) return rows;
            Need(selection is JArray && selection.Count() > 0 && selection.All(key => key.Type == JTokenType.String),
                "explicit Far report selection missing/invalid");
            var selected = selection.Values<string>().ToArray();
            var selectedSet = new HashSet<string>(selected, StringComparer.Ordinal);
            Need(selectedSet.Count == selected.Length && selected.All(key => keys.Contains(key, StringComparer.Ordinal)),
                "explicit Far report selection repeated/foreign");
            return rows.Where(row => selectedSet.Contains(row.Value<string>("key"))).ToArray();
        }
        internal static void ValidateFarContinuityCertificate(JObject row)
        {
            var certificate = row?["geometricCertificate"] as JObject;
            Need(certificate != null, "Far topology certificate missing");
            // Contact geometry has its own exact-copy or native face/border proof;
            // it never uses the attribute-clustering architecture simplifier.
            if (row.Value<bool?>("contactSensitiveExactFallback") == true)
            {
                Need(certificate.Value<string>("policy") == "exact-contact-sensitive-source-fallback"
                    && certificate.Value<bool?>("geometricApproximationUsed") == false, "exact Far topology policy differs");
                return;
            }
            if (row.Value<bool?>("protectedNativeGroundDerivativeUsed") == true)
            {
                Need(certificate.Value<string>("policy") == "existing-native-protected-ground-trial"
                    && certificate.Value<bool?>("nativeOpaqueRecordsReplayedAgainstOriginal") == true,
                    "protected Far topology policy differs");
                return;
            }
            Need(certificate.Value<bool?>("CoincidentSourceVerticesPreserved") == true
                && certificate.Value<bool?>("ComponentIdentityPreserved") == true
                && certificate.Value<bool?>("CompleteSurfaceCertificate") == true
                && (certificate.Value<int?>("SurfaceComponents") > 0
                    || (certificate.Value<bool?>("DegenerateSourceRetainedExactly") == true
                        && certificate.Value<int?>("SurfaceComponents") == 0
                        && certificate.Value<int?>("SourceTriangles") == 0 && certificate.Value<int?>("OutputTriangles") == 0
                        && certificate.Value<int?>("SourceVertices") > 0
                        && certificate.Value<int?>("SourceVertices") == certificate.Value<int?>("OutputVertices")
                        && certificate.Value<long?>("SourceRawBytes") > 0
                        && certificate.Value<long?>("SourceRawBytes") == certificate.Value<long?>("OutputRawBytes")
                        && certificate.Value<bool?>("SourceUnchanged") == true && certificate.Value<bool?>("ReductionAchieved") == false))
                && certificate.Value<int?>("SurfaceComponents") == certificate.Value<int?>("CoveredComponents")
                && certificate.Value<int?>("SurfaceComponents") == certificate.Value<int?>("OutputSurfaceComponents"),
                "ordinary Far source requires current continuous topology certificate");
        }
        // Same Job, exact chunk baker and bundle publisher. No canonical scene load.
        public static void RunFullFarNearStaging()
        {
            Need(_job == null && _farCandidate == null && Application.isBatchMode
                && !BuildPipeline.isBuildingPlayer && !EditorApplication.isCompiling
                && !EditorApplication.isUpdating && !EditorApplication.isPlayingOrWillChangePlaymode
                && !AssetDatabase.IsAssetImportWorkerProcess(), "idle owned batch required");
            Need(EditorUserBuildSettings.activeBuildTarget == BuildTarget.WebGL
                || EditorUserBuildSettings.activeBuildTarget == BuildTarget.StandaloneWindows64, "explicit active target required");
            var job = new Job(false);
            job.ConfigureStaging(Environment.GetEnvironmentVariable("ROA_MAP_FAR_NEAR_STAGING_INPUT"),
                Environment.GetEnvironmentVariable("ROA_MAP_FAR_NEAR_STAGING_INPUT_SHA256"));
            _job = job; LastSucceeded = false;
            CurrentReportPath = job.StageReportPath; CurrentManifestPath = job.ManifestPath; CurrentBundleRoot = job.BundleRoot;
            EditorApplication.update += TickStaging;
            AssemblyReloadEvents.beforeAssemblyReload += AbortStaging;
            EditorApplication.quitting += AbortStaging;
        }
        static void AbortStaging() => FinishStaging(new OperationCanceledException("Owned staged payload interrupted."));
        static void TickStaging()
        {
            var job = _job; if (job == null) return;
            EditorApplication.QueuePlayerLoopUpdate();
            try { job.Progress(); if (!job.Step()) FinishStaging(null); }
            catch (Exception error) { FinishStaging(error); }
        }
        static void FinishStaging(Exception error)
        {
            var job = _job; if (job == null) return;
            EditorApplication.update -= TickStaging;
            AssemblyReloadEvents.beforeAssemblyReload -= AbortStaging;
            EditorApplication.quitting -= AbortStaging;
            bool stagedCleanupFailed = false;
            foreach (Action cleanupPhase in new Action[] { job.CleanupStageProjection, job.ReleaseStageSource, job.Cleanup })
            {
                try { cleanupPhase(); }
                catch (Exception cleanup) { stagedCleanupFailed = true; error = error == null ? cleanup : new AggregateException(error, cleanup); }
            }
            try { job.FinishStageReport(error, stagedCleanupFailed); }
            catch (Exception report) { error = error == null ? report : new AggregateException(error, report); }
            _job = null; LastSucceeded = error == null;
            if (error != null) Debug.LogException(error);
            EditorApplication.Exit(error == null ? 0 : 2);
        }

        sealed partial class Job
        {
            const string StageToolSource = "Assets/Editor/RoaWorldMapPreparedArchitectureAuthoring.FullFarNearStaging.cs";
            string _stageInputPath, _stageInputSHA, _stageProjectionPath, _stageProjectionSHA;
            JObject _stageInput, _stageOriginal, _stageRecipe, _stageCoverage;
            readonly Dictionary<string, JObject> _stageFar = new Dictionary<string, JObject>(StringComparer.Ordinal);
            readonly Dictionary<string, string> _stageFarReports = new Dictionary<string, string>(StringComparer.Ordinal);
            readonly Dictionary<string, JObject> _stagePlacements = new Dictionary<string, JObject>(StringComparer.Ordinal);
            readonly Dictionary<long, ProjectionDoc> _stageDocs = new Dictionary<long, ProjectionDoc>();
            readonly Dictionary<long, ProjectionNode> _stageNodes = new Dictionary<long, ProjectionNode>();
            readonly Dictionary<long, ProjectionNode> _stageTransforms = new Dictionary<long, ProjectionNode>();
            readonly HashSet<string> _stageInitialNative = new HashSet<string>(StringComparer.Ordinal);
            readonly HashSet<string> _stageReleasePaths = new HashSet<string>(StringComparer.Ordinal);
            readonly HashSet<string> _stageAllMaterials = new HashSet<string>(StringComparer.Ordinal);
            readonly List<RoaWorldMapPreparedFarNear.Source> _stageContexts = new List<RoaWorldMapPreparedFarNear.Source>();
            RoaWorldMapSelectedSourceEquivalence _stageSelectedSourceEquivalence;
            readonly List<RoaWorldMapPreparedFarNear.Binding> _stageBindings = new List<RoaWorldMapPreparedFarNear.Binding>();
            readonly JArray _stageRows = new JArray(), _stageReleases = new JArray();
            readonly Dictionary<string, string> _stageMaterialWitnesses = new Dictionary<string, string>(StringComparer.Ordinal);
            readonly Dictionary<string, JObject> _stageMaterialIdentities = new Dictionary<string, JObject>(StringComparer.Ordinal);
            readonly JArray _stageMaterialGuardDiagnostics = new JArray(), _stageDirtyDependencyDiagnostics = new JArray();
            GameObject _stageMaterialHolder; MeshRenderer _stageMaterialRetainer;
            readonly List<Material> _stageHeldMaterials = new List<Material>();
            readonly HashSet<string> _stageHeldMaterialIds = new HashSet<string>(StringComparer.Ordinal);
            int _stageMaterialOwnersCreated, _stageMaterialOwnersDestroyed, _stageRetainedMaterialReferences, _stageMaximumHeldMaterials;
            string StageMaterialHolderPrefix => "StagingMaterialLifetime_" + _id + "_";
            readonly List<Mesh> _stagePartMeshes = new List<Mesh>();
            string[] _stageSelected; string _stageCoverageSHA, _stageSceneSHA;
            int[] _stageRootBits; int _stageSequence, _stageMeshSequence;
            long _stageNearRaw, _stageFarRaw; int _stageNearParts, _stageFarParts;
            public string StageReportPath => "Logs/game-quality-goal/prepared-full-far-near-staging-" + _id + "/report.json";
            string StageContextPath => AssetsRoot + "/trial-source-bindings.json";
            static int[] StageBits(Matrix4x4 matrix) => Enumerable.Range(0, 16).Select(i => BitConverter.SingleToInt32Bits(matrix[i])).ToArray();
            static int[] StageBits(Bounds b) => new[] { b.center.x, b.center.y, b.center.z, b.extents.x, b.extents.y, b.extents.z }.Select(BitConverter.SingleToInt32Bits).ToArray();
            static string StageId(Object o) => o.GetEntityId().ToString();
            readonly Dictionary<string, JObject> _stageReviewedShaders = new Dictionary<string, JObject>(StringComparer.Ordinal);
            readonly HashSet<string> _stageReviewedShaderDirtyObserved = new HashSet<string>(StringComparer.Ordinal);
            readonly JArray _stageReviewedShaderReleases = new JArray(), _stageShaderWitnessObservations = new JArray(), _stageShaderGuardDiagnostics = new JArray();
            int _stageShaderWitnessObservationsOmitted;
            JObject _stagePrebuildManagedCollection;
            static JObject StageManagedMemorySnapshot() => new JObject
            {
                ["managedLiveEstimateBytes"] = GC.GetTotalMemory(false),
                ["monoUsedBytes"] = UnityEngine.Profiling.Profiler.GetMonoUsedSizeLong(),
                ["monoHeapBytes"] = UnityEngine.Profiling.Profiler.GetMonoHeapSizeLong(),
                ["unityTrackedAllocatedBytes"] = UnityEngine.Profiling.Profiler.GetTotalAllocatedMemoryLong(),
                ["unityTrackedReservedBytes"] = UnityEngine.Profiling.Profiler.GetTotalReservedMemoryLong()
            };
            void CollectStageManagedGarbageBeforeBuild()
            {
                Need(Application.isBatchMode && !EditorApplication.isPlayingOrWillChangePlaymode
                    && !EditorApplication.isCompiling && !BuildPipeline.isBuildingPlayer
                    && _stagePrebuildManagedCollection == null, "prebuild managed collection requires the one owned Edit-mode boundary");
                Need(!_preview.IsValid() && _stageProjectionPath == null && _stagePartMeshes.Count == 0
                    && _stageMaterialHolder == null && _stageMaterialRetainer == null && _stageHeldMaterials.Count == 0 && _stageHeldMaterialIds.Count == 0
                    && _stageReleasePaths.Count == 0 && _stageMaterialWitnesses.Count == 0 && _stageMaterialIdentities.Count == 0
                    && _stageReviewedShaders.Count == 0 && _stageReviewedShaderDirtyObserved.Count == 0
                    && _materials.Count == 0 && _materialRawBefore.Count == 0 && _materialStates.Count == 0 && _selectedMaterialSources.Count == 0
                    && _materialPaths.Count == 0 && !_materialBaselinesCommitted && _meshPaths.Count == 0 && _parts.Count == 0 && _sourceGeometry.Count == 0,
                    "all source lifetimes must pass strict release before prebuild managed collection");
                var before = StageManagedMemorySnapshot(); double started = EditorApplication.timeSinceStartup;
                GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
                var after = StageManagedMemorySnapshot();
                _stagePrebuildManagedCollection = new JObject
                {
                    ["schema"] = "roa.stagingPrebuildManagedCollection.v1", ["phase"] = "after-all-strict-container-releases-before-build-material-registration",
                    ["completedSources"] = _stageContexts.Count, ["selectedSources"] = _stageSelected.Length,
                    ["nativeContainerReleaseCount"] = _stageReleases.Count, ["before"] = before, ["after"] = after,
                    ["elapsedSeconds"] = EditorApplication.timeSinceStartup - started,
                    ["managedCollectCalls"] = 2, ["waitedForPendingFinalizers"] = true,
                    ["unusedNativeAssetsUnloadRequested"] = false, ["nativeWitnessReferencesHeldAtCollection"] = false,
                    ["outputDescriptorsReceiptsAndSourcePinsRetained"] = true, ["gameplayGarbageCollectionChanged"] = false,
                    ["processWorkingSetOrPeakMeasured"] = false, ["memorySavingOrBundleSuccessClaimed"] = false
                };
                string directory = Path.GetDirectoryName(StageReportPath); Directory.CreateDirectory(directory);
                string path = Path.Combine(directory, "prebuild-managed-collection.json");
                using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read))
                {
                    byte[] bytes = new UTF8Encoding(false).GetBytes(_stagePrebuildManagedCollection.ToString() + "\n"); stream.Write(bytes, 0, bytes.Length);
                }
            }

            JObject ReviewedStageShaderState(Shader shader)
            {
                const string path = "Assets/Synty/PolygonGeneric/Shaders/Triplanar_Basic.shadergraph";
                string guid = null; long localId = 0;
                Need(shader != null && shader.name == "Synty/Triplanar_Basic" && AssetDatabase.GetAssetPath(shader) == path
                    && EditorUtility.IsPersistent(shader) && AssetDatabase.Contains(shader) && shader.hideFlags == HideFlags.NotEditable
                    && AssetImporter.GetAtPath(path)?.GetType().FullName == "UnityEditor.ShaderGraph.ShaderGraphImporter"
                    && AssetDatabase.TryGetGUIDAndLocalFileIdentifier(shader, out guid, out localId)
                    && guid == "e17f8fe2503580447a3784d34b316d11" && localId == -6465566751694194690
                    && AssetDatabase.GUIDToAssetPath(guid) == path && AssetDatabase.LoadAssetAtPath<Shader>(path) == shader
                    && FileHash(path) == "d2aaef1e6a3e2ec2b8c49003c584901e5d2de73d6d24f67c070db3baa19795d6"
                    && FileHash(path + ".meta") == "4c584a6f42b476b4b64d47bf40e3ff4b6ce218e4037464c73769200d03e5ebac",
                    "native dependency is not the exact reviewed imported Triplanar Shader");
                string raw = EditorJsonUtility.ToJson(shader); bool dirty = EditorUtility.IsDirty(shader);
                Need(Encoding.UTF8.GetByteCount(raw) <= 262144, "reviewed shader native snapshot byte cap exceeded");
                string imported = AssetDatabase.GetAssetDependencyHash(path).ToString();
                if (_dependencies.TryGetValue(path, out string originalImport)) Need(imported == originalImport, "reviewed shader import identity changed");
                else _dependencies.Add(path, imported); // First successful clean OR dirty check; never reset.
                Need(EditorJsonUtility.ToJson(shader) == raw && EditorUtility.IsDirty(shader) == dirty, "reviewed shader changed while observing its state");
                return new JObject { ["nativeEntityId"] = StageId(shader), ["path"] = path, ["guid"] = guid, ["localId"] = localId,
                    ["dirty"] = dirty, ["hideFlags"] = (int)shader.hideFlags, ["persistent"] = true,
                    ["importerType"] = "UnityEditor.ShaderGraph.ShaderGraphImporter", ["nativeRawJson"] = raw, ["nativeRawSHA256"] = Hash(raw),
                    ["sourceSHA256"] = FileHash(path), ["metaSHA256"] = FileHash(path + ".meta"), ["dependencyHash"] = imported };
            }
            static bool SameReviewedStageShaderImmutableState(JObject before, JObject current)
            {
                // ONLY clean -> dirty is an allowed Editor importer flag transition.
                // Raw bytes and EVERY other recorded field must remain identical.
                var expected = (JObject)before.DeepClone(); expected["dirty"] = current["dirty"].DeepClone();
                return (!before.Value<bool>("dirty") || current.Value<bool>("dirty")) && JToken.DeepEquals(expected, current);
            }
            void SaveStageShaderGuardDiagnostic(string phase, JObject before, JObject current)
            {
                if (_stageShaderGuardDiagnostics.Count >= 8) return;
                var differences = new JArray();
                var left = StageMaterialLeaves(JObject.Parse((string)before["nativeRawJson"]));
                var right = StageMaterialLeaves(JObject.Parse((string)current["nativeRawJson"]));
                int count = 0;
                foreach (string key in left.Keys.Concat(right.Keys).Distinct(StringComparer.Ordinal).OrderBy(k => k, StringComparer.Ordinal))
                {
                    left.TryGetValue(key, out var a); right.TryGetValue(key, out var b);
                    if (JToken.DeepEquals(a, b)) continue; count++;
                    if (differences.Count < 128)
                    {
                        string Small(JToken value) { string text = value?.ToString(Newtonsoft.Json.Formatting.None); return text == null || text.Length <= 2048 ? text : text.Substring(0, 2048) + "[truncated]"; }
                        differences.Add(new JObject { ["path"] = key, ["before"] = Small(a), ["after"] = Small(b) });
                    }
                }
                var value = new JObject { ["schema"] = "roa.stagedFarNearImmutableShaderGuardDiagnostic.v1", ["phase"] = phase,
                    ["firstSuccessfulShaderCheck"] = before.DeepClone(), ["currentObservation"] = current.DeepClone(),
                    ["nativeRawEqual"] = (string)before["nativeRawJson"] == (string)current["nativeRawJson"],
                    ["nativeFieldDifferences"] = differences, ["nativeFieldDifferenceCount"] = count, ["differencesTruncated"] = count > differences.Count,
                    ["previouslyObservedDirty"] = _stageReviewedShaderDirtyObserved.Contains((string)current["nativeEntityId"]),
                    ["baselineReplaced"] = false, ["shaderSetterSaveOrDirtyClearCalled"] = false, ["anyOtherNativeDeltaAccepted"] = false };
                string directory = Path.GetDirectoryName(StageReportPath); Directory.CreateDirectory(directory);
                string file = Path.Combine(directory, "shader-guard-" + Guid.NewGuid().ToString("N") + ".json");
                byte[] bytes = Encoding.UTF8.GetBytes(value.ToString() + "\n");
                using (var stream = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.Read)) stream.Write(bytes, 0, bytes.Length);
                _stageShaderGuardDiagnostics.Add(new JObject { ["path"] = Path.GetFullPath(file), ["sha256"] = FileHash(file), ["bytes"] = bytes.Length,
                    ["phase"] = phase, ["nativeEntityId"] = current["nativeEntityId"].DeepClone(), ["nativeRawEqual"] = value["nativeRawEqual"].DeepClone() });
            }
            void StageShaderWitnessObservation(string phase, JObject first, JObject current)
            {
                if (_stageShaderWitnessObservations.Count == 2048) { _stageShaderWitnessObservationsOmitted++; return; }
                _stageShaderWitnessObservations.Add(new JObject { ["phase"] = phase, ["nativeEntityId"] = first["nativeEntityId"].DeepClone(),
                    ["initialDirty"] = first["dirty"].DeepClone(), ["currentDirty"] = current["dirty"].DeepClone(),
                    ["initialNativeRawSHA256"] = first["nativeRawSHA256"].DeepClone(), ["currentNativeRawSHA256"] = current["nativeRawSHA256"].DeepClone(),
                    ["immutableNativeSourceImportIdentityUnchanged"] = SameReviewedStageShaderImmutableState(first, current),
                    ["dirtyFlagTransitionOnly"] = first.Value<bool>("dirty") != current.Value<bool>("dirty"), ["baselineReplaced"] = false });
            }
            void RememberReviewedStageShader(Shader shader, bool requireExisting = false)
            {
                if (_stageInput == null || shader == null
                    || AssetDatabase.GetAssetPath(shader) != "Assets/Synty/PolygonGeneric/Shaders/Triplanar_Basic.shadergraph"
                    || _stageInitialNative.Contains(StageId(shader))) return;
                var state = ReviewedStageShaderState(shader); string id = StageId(shader);
                if (_stageReviewedShaders.TryGetValue(id, out var prior))
                {
                    bool same = SameReviewedStageShaderImmutableState(prior, state)
                        && (!_stageReviewedShaderDirtyObserved.Contains(id) || state.Value<bool>("dirty"));
                    if (!same) SaveStageShaderGuardDiagnostic("later-shader-check", prior, state);
                    Need(same, "initial reviewed shader immutable native/source/import state changed; bounded witness retained");
                    if (state.Value<bool>("dirty") && _stageReviewedShaderDirtyObserved.Add(id)) StageShaderWitnessObservation("first-dirty-observation", prior, state);
                }
                else
                {
                    Need(!requireExisting, "successful shader memo lacked its initial clean-or-dirty native witness");
                    Need(_stageReviewedShaders.Count < 8, "reviewed shader count cap exceeded"); _stageReviewedShaders.Add(id, state);
                    if (state.Value<bool>("dirty")) _stageReviewedShaderDirtyObserved.Add(id);
                    StageShaderWitnessObservation("first-successful-shader-check", state, state);
                }
            }
            bool VerifyReviewedStageShaderRelease(Object item)
            {
                if (!(item is Shader shader) || !_stageReviewedShaders.TryGetValue(StageId(item), out var before)) return false;
                var current = ReviewedStageShaderState(shader); string id = StageId(shader);
                bool same = SameReviewedStageShaderImmutableState(before, current)
                    && (!_stageReviewedShaderDirtyObserved.Contains(id) || current.Value<bool>("dirty"));
                if (!same) SaveStageShaderGuardDiagnostic("before-native-unload", before, current);
                var proof = new JObject { ["nativeEntityId"] = StageId(shader), ["path"] = current["path"].DeepClone(),
                    ["sourceSHA256"] = current["sourceSHA256"].DeepClone(), ["metaSHA256"] = current["metaSHA256"].DeepClone(),
                    ["dependencyHash"] = current["dependencyHash"].DeepClone(), ["nativeRawSHA256"] = current["nativeRawSHA256"].DeepClone(),
                    ["initialWitnessNativeRawSHA256"] = before["nativeRawSHA256"].DeepClone(),
                    ["initialWitnessCapturedAtSuccessfulShaderCheck"] = true, ["immutableShaderStateUnchangedBeforeUnload"] = same,
                    ["initialDirty"] = before["dirty"].DeepClone(), ["dirtyBeforeUnload"] = current["dirty"].DeepClone(),
                    ["dirtyFlagTransitionOnly"] = before.Value<bool>("dirty") != current.Value<bool>("dirty"),
                    ["nativeIdAbsentAfterUnload"] = false, ["sourceAndImportUnchangedAfterUnload"] = false, ["dirtyClearOrSaveCalled"] = false };
                _stageReviewedShaderReleases.Add(proof);
                Need(same, "initial reviewed shader source/import/native state changed before unload; bounded witness retained");
                if (current.Value<bool>("dirty") && _stageReviewedShaderDirtyObserved.Add(id)) StageShaderWitnessObservation("first-dirty-observation-before-unload", before, current);
                return true; // Still executes Resources.UnloadAsset and the fresh native inventory check.
            }
            static Object[] StageInventory() => Resources.FindObjectsOfTypeAll<Object>().Where(o => o is Mesh || o is Material || o is Texture || o is Shader).ToArray();
            JObject StageRead(JToken pointer)
            {
                Need(pointer is JObject, "explicit metadata pointer required");
                string path = (string)pointer["path"], sha = (string)pointer["sha256"];
                Need(Path.IsPathRooted(path) && RoaWorldMapPreparedRenderCatalog.IsHash(sha), "absolute metadata path/SHA required");
                byte[] bytes = File.ReadAllBytes(path);
                Need(bytes.LongLength == (long)pointer["bytes"] && RoaWorldMapPreparedFarNear.SHA(bytes) == sha, "captured metadata changed: " + path);
                Remember(path); return JObject.Parse(new UTF8Encoding(false, true).GetString(bytes));
            }
            void StagePinAsset(string path, string sha, string metaSHA)
            {
                Need(path != null && path.StartsWith("Assets/", StringComparison.Ordinal) && !path.Contains("..")
                    && File.Exists(path) && FileHash(path) == sha && FileHash(path + ".meta") == metaSHA, "saved asset changed: " + path);
                RememberAsset(path); StageReleasePath(path);
            }
            void StageReleasePath(string path)
            { _stageReleasePaths.Add(path); foreach (string dep in AssetDatabase.GetDependencies(path, true)) _stageReleasePaths.Add(dep); }
            public void ConfigureStaging(string path, string sha)
            {
                Need(_stack.Count == 1 && !_all && !_pilot && _reuseManifest == null, "fresh existing publication Job required");
                Need(Path.IsPathRooted(path) && RoaWorldMapPreparedRenderCatalog.IsHash(sha), "explicit staging input/SHA required");
                _stageInputPath = path; _stageInputSHA = sha; _materialRawOperationDiagnostics = true;
                byte[] bytes = File.ReadAllBytes(path); Need(RoaWorldMapPreparedFarNear.SHA(bytes) == sha, "staging input changed");
                _stageInput = JObject.Parse(new UTF8Encoding(false, true).GetString(bytes)); Remember(path);
                Need((string)_stageInput["schema"] == "roa.full197FarNearStagingInput.v1", "unknown staging input");
                (_stack.Pop() as IDisposable)?.Dispose(); _stack.Push(ExecuteStaging());
                foreach (var item in StageInventory()) _stageInitialNative.Add(StageId(item));
            }
            ProjectionDoc StageDoc(long id, int type)
            { Need(_stageDocs.TryGetValue(id, out var d) && d.Type == type && !d.Stripped, "missing/foreign saved document " + id); return d; }
            void ParseStageScene()
            {
                byte[] bytes = File.ReadAllBytes(KromkaLocationSceneCatalog.WorldMapScenePath);
                Need(RoaWorldMapPreparedFarNear.SHA(bytes) == _stageSceneSHA, "saved scene bytes changed");
                string yaml = new UTF8Encoding(false, true).GetString(bytes); var headers = ProjectionHeaders.Matches(yaml);
                for (int i = 0; i < headers.Count; i++)
                {
                    var h = headers[i]; long id = long.Parse(h.Groups[2].Value, CultureInfo.InvariantCulture);
                    int end = i + 1 == headers.Count ? yaml.Length : headers[i + 1].Index;
                    Need(!_stageDocs.ContainsKey(id), "duplicate saved document ID");
                    _stageDocs.Add(id, new ProjectionDoc { Id = id, Type = int.Parse(h.Groups[1].Value, CultureInfo.InvariantCulture),
                        Stripped = h.Groups[3].Success, Raw = yaml.Substring(h.Index, end - h.Index) });
                }
                foreach (var d in _stageDocs.Values.Where(d => d.Type == 4 && !d.Stripped))
                {
                    long go = ProjectionRef(ProjectionScalar(d.Raw, "m_GameObject")); var gd = StageDoc(go, 1);
                    var n = new ProjectionNode { Go = go, Transform = d.Id, Father = ProjectionRef(ProjectionScalar(d.Raw, "m_Father")),
                        Name = ProjectionName(gd.Raw), Children = ProjectionArray(d.Raw, "m_Children"), Components = ProjectionArray(gd.Raw, "m_Component", true), GameObjectDoc = gd, TransformDoc = d };
                    Need(!_stageNodes.ContainsKey(go), "duplicate saved GO Transform"); _stageNodes.Add(go, n); _stageTransforms.Add(d.Id, n);
                }
            }
            MeshRenderer OpenStageSource(JObject row, JObject placement, out Transform mapRoot)
            {
                Need(!_preview.IsValid() && _stageProjectionPath == null, "previous source preview still live");
                long rendererId = long.Parse((string)placement["rendererId"], CultureInfo.InvariantCulture); var mr = StageDoc(rendererId, 23);
                Need(mr.Raw.EndsWith((string)placement["rendererSavedDocument"], StringComparison.Ordinal), "saved renderer document differs");
                long leafGo = ProjectionRef(ProjectionScalar(mr.Raw, "m_GameObject")); var leaf = _stageNodes[leafGo];
                long filterId = leaf.Components.Single(c => _stageDocs[c].Type == 33); var mf = StageDoc(filterId, 33);
                Need(ProjectionExternal(ProjectionScalar(mf.Raw, "m_Mesh")) == (string)row["sourceGuid"] + ":" + (string)row["sourceLocalId"], "saved source Mesh PPtr differs");
                foreach (string field in new[] { "m_ProbeAnchor", "m_LightProbeVolumeOverride", "m_StaticBatchRoot", "m_AdditionalVertexStreams" })
                    Need(ProjectionRef(ProjectionScalar(mr.Raw, field)) == 0, "unsupported cross-object renderer context: " + field);
                var kept = new Dictionary<long, ProjectionNode>(); var at = leaf;
                while (true) { Need(kept.Count < 64 && !kept.ContainsKey(at.Go), "cyclic/unbounded saved hierarchy"); kept.Add(at.Go, at); if (at.Father == 0) break; at = _stageTransforms[at.Father]; }
                var sourceRoot = at; var projected = new SortedDictionary<long, string>();
                foreach (var node in kept.Values)
                {
                    long[] components = node.Go == leafGo ? new[] { node.Transform, filterId, rendererId } : new[] { node.Transform };
                    long[] children = node.Children.Where(id => kept.ContainsKey(_stageTransforms[id].Go)).ToArray();
                    string go = RewriteProjectionArray(node.GameObjectDoc.Raw, "m_Component", components, true);
                    // Exact existing WebGL mobile role, not a geometry/scale edit.
                    if (node.Name == "MobileDetail")
                    { Need(ProjectionScalar(go, "m_IsActive") == "0", "saved mobile activation changed"); go = Regex.Replace(go, @"^  m_IsActive: 0\r?$", "  m_IsActive: 1", RegexOptions.Multiline); }
                    projected.Add(node.Go, go); projected.Add(node.Transform, RewriteProjectionArray(node.TransformDoc.Raw, "m_Children", children));
                }
                projected.Add(filterId, mf.Raw); projected.Add(rendererId, mr.Raw);
                foreach (string raw in projected.Values) foreach (Match reference in ProjectionPPtrs.Matches(raw))
                    Need(reference.Groups[2].Success || reference.Groups[1].Value == "0" || projected.ContainsKey(long.Parse(reference.Groups[1].Value, CultureInfo.InvariantCulture)), "unresolved projected local reference");
                string text = "%YAML 1.1\n%TAG !u! tag:unity3d.com,2011:\n" + string.Concat(projected.Values)
                    + "--- !u!1660057539 &9223372036854775807\nSceneRoots:\n  m_ObjectHideFlags: 0\n  m_Roots:\n  - {fileID: " + sourceRoot.Transform.ToString(CultureInfo.InvariantCulture) + "}\n";
                _stageProjectionPath = AssetsRoot + "/Validation/source_" + (++_stageSequence).ToString("D5") + ".unity";
                Need(!File.Exists(_stageProjectionPath) && !File.Exists(_stageProjectionPath + ".meta"), "owned projection already exists");
                File.WriteAllText(_stageProjectionPath, text, new UTF8Encoding(false)); _stageProjectionSHA = FileHash(_stageProjectionPath);
                AssetDatabase.ImportAsset(_stageProjectionPath, ImportAssetOptions.ForceSynchronousImport); _preview = EditorSceneManager.OpenPreviewScene(_stageProjectionPath);
                var roots = _preview.GetRootGameObjects(); Need(roots.Length == 1 && roots[0].name == sourceRoot.Name, "native saved root differs"); mapRoot = roots[0].transform;
                var chain = new Stack<ProjectionNode>(); at = leaf; while (at != sourceRoot) { chain.Push(at); at = _stageTransforms[at.Father]; }
                Transform native = mapRoot;
                while (chain.Count > 0) { var n = chain.Pop(); var matches = native.Cast<Transform>().Where(t => t.name == n.Name).ToArray(); Need(matches.Length == 1, "ambiguous native ancestry"); native = matches[0]; }
                Need(roots[0].GetComponentsInChildren<Component>(true).All(c => c is Transform || c is MeshRenderer || c is MeshFilter), "source projection acquired behavior");
                var result = native.GetComponent<MeshRenderer>(); Need(result != null && result.enabled && native.GetComponent<MeshFilter>().sharedMesh != null, "native selected renderer missing/disabled");
                if (_compactGroups.ContainsKey((string)row["key"])) VerifyCompactSourceFrame(native, mapRoot, placement);
                else Need(JToken.DeepEquals(JArray.FromObject(StageBits(RelativeMapFrame(native, mapRoot))), _stageFar[(string)row["key"]]["relativeMapFrameBits"]), "native frame differs from actual Far producer");
                var rootBits = StageBits(mapRoot.localToWorldMatrix); if (_stageRootBits == null) _stageRootBits = rootBits; else Need(rootBits.SequenceEqual(_stageRootBits), "canonical root differs between sources");
                NativeStageMesh(native.GetComponent<MeshFilter>().sharedMesh, row); return result;
            }
            static string StageNativeHash(NativeArray<byte> bytes)
            {
                using var hash = System.Security.Cryptography.SHA256.Create(); var buffer = new byte[65536];
                for (int p = 0; p < bytes.Length; p += buffer.Length) { int n = Math.Min(buffer.Length, bytes.Length - p); NativeArray<byte>.Copy(bytes, p, buffer, 0, n); hash.TransformBlock(buffer, 0, n, buffer, 0); }
                hash.TransformFinalBlock(Array.Empty<byte>(), 0, 0); return Hex(hash.Hash);
            }
            void NativeStageMesh(Mesh mesh, JObject row)
            {
                var layout = row["layout"]; Need(mesh != null && !EditorUtility.IsDirty(mesh) && mesh.vertexBufferCount == 1
                    && mesh.vertexCount == (int)row["sourceVertexCount"] && mesh.GetVertexBufferStride(0) == (int)layout["stride"] && mesh.subMeshCount == layout["submeshes"].Count(), "native original layout differs");
                Need(AssetDatabase.TryGetGUIDAndLocalFileIdentifier(mesh, out string guid, out long local)
                    && guid == (string)row["sourceGuid"] && local.ToString(CultureInfo.InvariantCulture) == (string)row["sourceLocalId"], "native source identity differs");
                var attributes = mesh.GetVertexAttributes(); Need(attributes.Length == layout["channels"].Count(), "native original attributes differ");
                for (int i = 0; i < attributes.Length; i++) { var a = attributes[i]; var e = layout["channels"][i]; Need((int)a.attribute == (int)e["attribute"] && (int)a.format == (int)e["format"] && a.dimension == (int)e["dimension"] && a.stream == (int)e["stream"] && mesh.GetVertexAttributeOffset(a.attribute) == (int)e["offset"], "native original attribute differs"); }
                using var data = MeshUtility.AcquireReadOnlyMeshData(mesh);
                Need(StageNativeHash(data[0].GetVertexData<byte>(0)) == (string)row["sourceVertexSHA256"] && StageNativeHash(data[0].GetIndexData<byte>()) == (string)row["sourceIndexSHA256"], "native full original buffers differ");
                int width = mesh.indexFormat == IndexFormat.UInt16 ? 2 : 4; Need(width == (int)layout["indexWidth"], "native original index width differs");
                for (int sub = 0; sub < mesh.subMeshCount; sub++) { var d = mesh.GetSubMesh(sub); var e = layout["submeshes"][sub]; Need(d.topology == MeshTopology.Triangles && d.indexStart * width == (int)e["firstByte"] && d.indexCount == (int)e["indexCount"] && d.baseVertex == (int)e["baseVertex"], "native original submesh differs"); }
            }
            readonly Dictionary<string, string> _stageEmbeddedNearPaths = new Dictionary<string, string>(StringComparer.Ordinal);
            readonly JArray _stageEmbeddedNearCopies = new JArray();
            Material StageMaterial(Material original, JObject expected)
            {
                string guid = null; long localId = 0;
                Need(original != null && EditorUtility.IsPersistent(original) && !EditorUtility.IsDirty(original)
                    && AssetDatabase.TryGetGUIDAndLocalFileIdentifier(original, out guid, out localId)
                    && guid == (string)expected["guid"] && localId.ToString(CultureInfo.InvariantCulture) == (string)expected["localId"],
                    "Near source Material GUID/localId differs from the saved renderer pass");
                string sourcePath = AssetDatabase.GetAssetPath(original);
                if (AssetDatabase.IsMainAsset(original))
                {
                    var standalone = StageMaterial(sourcePath);
                    Need(ReferenceEquals(standalone, original), "standalone Near Material lookup changed exact native identity");
                    return standalone;
                }
                Need(AssetDatabase.IsSubAsset(original) && !string.IsNullOrEmpty(sourcePath), "saved embedded Near Material required");
                string identity = guid + ":" + localId.ToString(CultureInfo.InvariantCulture);
                string sourceRaw = EditorJsonUtility.ToJson(original);
                // Original subassets are immutable source witnesses, not published material
                // registrations. Counting them in _materialRawBefore would invalidate the
                // one-to-one published-material baseline before any Near geometry is saved.
                string nativeId = StageId(original);
                if (_stageMaterialWitnesses.TryGetValue(nativeId, out string previousRaw))
                    Need(previousRaw == sourceRaw, "embedded Near source raw changed before copying");
                else _stageMaterialWitnesses.Add(nativeId, sourceRaw);
                if (!_stageMaterialIdentities.ContainsKey(nativeId)) _stageMaterialIdentities.Add(nativeId, StageMaterialIdentity(original));
                RememberAsset(sourcePath); StageReleasePath(sourcePath); RetainStageMaterial(original);
                if (_stageEmbeddedNearPaths.TryGetValue(identity, out string previous)) return StageMaterial(previous);
                string name = original.name;
                Need(!string.IsNullOrEmpty(name) && name.Length <= 128 && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0
                    && Path.GetFileName(name) == name && !name.EndsWith(".", StringComparison.Ordinal) && !name.EndsWith(" ", StringComparison.Ordinal)
                    && !Regex.IsMatch(name, @"^(?:CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(?:\.|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant),
                    "embedded material name is not a safe exact filename");
                string folder = AssetsRoot + "/Shared/embedded_near_" + Hash(identity); Folder(folder);
                string path = folder + "/" + name + ".mat";
                var clone = SharedMaterial(original, path);
                _stageEmbeddedNearPaths.Add(identity, path); _stageAllMaterials.Add(path); StageReleasePath(path); RetainStageMaterial(clone);
                _stageEmbeddedNearCopies.Add(new JObject { ["sourceGuid"] = guid, ["sourceLocalId"] = localId.ToString(CultureInfo.InvariantCulture),
                    ["sourcePath"] = sourcePath, ["sourceFileSHA256"] = FileHash(sourcePath), ["sourceMetaSHA256"] = FileHash(sourcePath + ".meta"),
                    ["sourceNativeRawBeforeCopySHA256"] = Hash(sourceRaw), ["path"] = path, ["sha256"] = FileHash(path), ["metaSHA256"] = FileHash(path + ".meta"),
                    ["exactSavedRendererPassIdentityRequired"] = true, ["pathOnlyFirstMaterialUsed"] = false,
                    ["savedSourceNativeRawUnchangedAtCopy"] = !EditorUtility.IsDirty(original) && EditorJsonUtility.ToJson(original) == sourceRaw,
                    ["sourceContainerDependencyExcluded"] = true, ["sourceSetterSaveOrDirtyClearCalled"] = false,
                    ["nativeRenderOrWholeTargetAccepted"] = false });
                return clone;
            }
            Material StageMaterial(string path)
            {
                MaterialRawCheckpoint("StageMaterial.beforeLoad:" + path);
                var material = AssetDatabase.LoadAssetAtPath<Material>(path);
                MaterialRawCheckpoint("StageMaterial.afterLoad:" + path);
                Need(material != null && AssetDatabase.IsMainAsset(material) && !EditorUtility.IsDirty(material), "saved standalone material required");
                if (!_materialPaths.Contains(path)) RegisterMaterialResources(material, path);
                _stageAllMaterials.Add(path); StageReleasePath(path);
                MaterialRawCheckpoint("StageMaterial.afterReleaseDependencyPaths");
                RetainStageMaterial(material);
                MaterialRawCheckpoint("StageMaterial.afterRetainAndVerifyHolder"); return material;
            }
            static string StageDomain(JObject placement) => (string)placement["domain"]["kind"] == "sector" ? (string)placement["domain"]["id"]
                : (string)placement["key"] == "m_00210" ? "world-perimeter" : "world-exterior";
            RoaWorldMapPreparedRenderCatalog.Chunk StageSpec(string key, string path, JObject row, JObject placement,
                RoaWorldMapExactRenderChunkBaker.Chunk part, Matrix4x4 frame, string fingerprint, bool far)
            {
                bool outside = (string)placement["domain"]["kind"] == "exterior";
                return new RoaWorldMapPreparedRenderCatalog.Chunk { Key = key, Role = far ? "FarContainer" : "Near", ZoneId = outside ? null : StageDomain(placement), ExteriorDomainId = outside ? StageDomain(placement) : null,
                    AssetName = path.ToLowerInvariant(), SharedKeys = Array.Empty<string>(), RawGeometryBytes = part.RawBytes,
                    MapBounds = TightMapBounds(PositionBounds(part.Mesh), frame), SourcePath = (string)row["sourcePath"], SourceGuid = (string)row["sourceGuid"], SourceLocalId = (string)row["sourceLocalId"], SourceMeshName = part.Mesh.name,
                    GeometryFingerprint = fingerprint, SubMesh = part.SubMesh, FirstTriangle = part.FirstTriangle, TriangleCount = part.TriangleCount };
            }
            string SaveStageMesh(RoaWorldMapExactRenderChunkBaker.Chunk part)
            {
                if (_meshPaths.TryGetValue(part.Mesh, out string existing)) return existing;
                // This counter survives per-source memo clearing. No native object
                // is retained merely to reserve an already published asset name.
                string path = AssetsRoot + "/Meshes/stage_mesh_" + checked(_stageMeshSequence++).ToString("D5") + ".asset";
                Need(!File.Exists(path) && !File.Exists(path + ".meta") && !AssetDatabase.Contains(part.Mesh), "staged mesh path/object already owned or persistent");
                // Exact new owned path is tracked BEFORE CreateAsset/Save can fail.
                // No dependency query/import is attempted while asset editing is paused.
                _stageReleasePaths.Add(path);
                part.Mesh.UploadMeshData(true); Need(!part.Mesh.isReadable, "render chunk retained CPU readability");
                AssetDatabase.CreateAsset(part.Mesh, path); AssetDatabase.SaveAssetIfDirty(part.Mesh);
                _meshPaths.Add(part.Mesh, path); return path;
            }
            void SaveStagedFarPart(MeshRenderer original, Transform mapRoot, RoaWorldMapExactRenderChunkBaker.Chunk part, Material material,
                RoaWorldMapPreparedRenderCatalog.Chunk spec, string nearKey, string sourceKey, int ordinal)
            {
                string meshPath = SaveStageMesh(part), childName = "part_" + ordinal.ToString("D5");
                var root = new GameObject("FarContainer_" + spec.Key); _transient.Add(root); SceneManager.MoveGameObjectToScene(root, _working);
                try
                {
                    var child = new GameObject(childName); child.transform.SetParent(root.transform, false);
                    var leaf = CloneChain(original.transform, mapRoot, child.transform);
                    leaf.gameObject.AddComponent<MeshFilter>().sharedMesh = part.Mesh;
                    var renderer = leaf.gameObject.AddComponent<MeshRenderer>(); EditorUtility.CopySerialized(original, renderer); renderer.sharedMaterials = new[] { material };
                    Need(PrefabUtility.SaveAsPrefabAsset(root, AssetsRoot + "/Chunks/" + spec.Key + ".prefab", out bool saved) != null && saved, "Far prefab save failed");
                    spec.FarLeaves = new[] { new RoaWorldMapPreparedRenderCatalog.FarLeaf { NearKey = nearKey, ChildName = childName, RawGeometryBytes = part.RawBytes } };
                    _stageBindings.Add(new RoaWorldMapPreparedFarNear.Binding { ChunkKey = spec.Key, SourceKey = sourceKey,
                        RendererPath = AnimationUtility.CalculateTransformPath(renderer.transform, root.transform), WorldMatrixBits = StageBits(original.localToWorldMatrix) });
                }
                finally { Object.DestroyImmediate(root); _transient.Remove(root); }
                string materialPath = AssetDatabase.GetAssetPath(material);
                string prefabPath = AssetsRoot + "/Chunks/" + spec.Key + ".prefab";
                var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath); var meshes = prefab.GetComponentsInChildren<MeshFilter>(true);
                Need(meshes.Length == 1 && meshes[0].sharedMesh == AssetDatabase.LoadAssetAtPath<Mesh>(meshPath), "Far prefab lost saved Mesh identity");
                _chunks.Add(new SavedChunk { IsFar = true, PrefabPath = prefabPath, MeshPath = meshPath, MaterialPath = materialPath, MaterialPaths = new[] { materialPath }, Specification = spec });
                StageReleasePath(meshPath); StageReleasePath(prefabPath);
            }
            RoaWorldMapPreparedFarNear.Source StageSourceContext(MeshRenderer original, Transform root, JObject row, JObject placement, string fingerprint)
            {
                var mesh = original.GetComponent<MeshFilter>().sharedMesh;
                return new RoaWorldMapPreparedFarNear.Source { Key = (string)row["key"], DomainKind = (string)placement["domain"]["kind"], DomainId = StageDomain(placement), RendererPath = AnimationUtility.CalculateTransformPath(original.transform, root),
                    Guid = (string)row["sourceGuid"], LocalId = (string)row["sourceLocalId"], GeometryFingerprint = fingerprint,
                    RendererStateSHA256 = Hash(RoaWorldMapRoadBuildPolicy.RendererState(original)), OriginalRawBytes = RawBytes(mesh),
                    SubMeshTriangleCounts = Enumerable.Range(0, mesh.subMeshCount).Select(s => checked((int)mesh.GetIndexCount(s) / 3)).ToArray(),
                    WorldMatrixBits = StageBits(original.localToWorldMatrix), WorldBoundsBits = StageBits(original.bounds), MeshBoundsBits = StageBits(mesh.bounds),
                    MaximumMapDeviation = (float)_stageOriginal["maximumMapDeviation"], MaximumMapTexelSpan = 0, MaximumScreenErrorPixels = 1,
                    OriginalTextureStateRetained = false, TextureProjectionQualified = false, GeometryAndContextVisuallyAccepted = false,
                    CastsShadows = original.shadowCastingMode != ShadowCastingMode.Off, FarShadowContextAccepted = false };
            }
            IEnumerator SaveStagedNearBatch(List<PendingChunkSave> batch, Transform mapRoot,
                RoaWorldMapPreparedFarNear.Source context, string sourceKey)
            {
                // SaveChunkBatch clears its caller list after StopAssetEditing
                // and native prefab/mesh/material/dependency checks. Retain only
                // this bounded current-source worklist for the expanded oracle.
                var savedRows = batch.Select(pending => pending.Chunk).ToArray();
                // Every exact current-batch prefab path is covered even if a save
                // or the FIRST post-import/native/expanded check refuses the batch.
                foreach (var saved in savedRows) _stageReleasePaths.Add(saved.PrefabPath);
                SaveChunkBatch(batch, mapRoot, SaveStageMesh);
                foreach (var saved in savedRows)
                {
                    var part = saved.Part;
                    RoaWorldMapExactRenderChunkBaker.VerifyExpanded(saved.Source, AssetDatabase.LoadAssetAtPath<Mesh>(saved.MeshPath),
                        part.SubMesh, part.FirstTriangle, part.TriangleCount);
                    RememberAsset(saved.MeshPath); RememberAsset(saved.PrefabPath);
                    _stageBindings.Add(new RoaWorldMapPreparedFarNear.Binding { ChunkKey = saved.Specification.Key, SourceKey = sourceKey,
                        RendererPath = context.RendererPath, WorldMatrixBits = context.WorldMatrixBits });
                    _stageNearRaw = checked(_stageNearRaw + part.RawBytes); _stageNearParts++;
                    StageReleasePath(saved.MeshPath); StageReleasePath(saved.PrefabPath);
                    saved.Source = null; saved.Part = null; part.Mesh = null;
                    yield return null; // Imports are no longer paused.
                }
            }
            IEnumerator StageOneSource(JObject row, JObject placement)
            {
                string key = (string)row["key"], sourcePath = (string)row["sourcePath"]; var far = _stageFar[key];
                StagePinAsset(sourcePath, (string)row["sourceSHA256"], (string)row["sourceMetaSHA256"]);
                Transform mapRoot; var original = OpenStageSource(row, placement, out mapRoot); var source = original.GetComponent<MeshFilter>().sharedMesh;
                string fingerprint = RoaWorldMapWebGlSceneBudget.ExactGeometryFingerprint(source);
                Need(fingerprint == (string)far["sourceFingerprint"] && RawBytes(source) == (long)row["sourceRawBytes"], "source fingerprint/raw differs from native Far proof");
                var context = StageSourceContext(original, mapRoot, row, placement, fingerprint);
                if (key == "m_00001" || key == "m_00002" || key == "m_00003")
                {
                    // Full accounting retains the existing dynamic source/visual pair.
                    // Generic publication does not invalidate SourcePairIntact or COW.
                    Need(original.name == "BridgeGroundCut_VISUAL", "retained source is not a canonical visible cut child");
                    context.Disposition = "retained-dynamic"; context.NearKeys = Array.Empty<string>(); context.FarLeaves = Array.Empty<RoaWorldMapPreparedFarNear.Leaf>();
                    _stageContexts.Add(context); _stageRows.Add(new JObject { ["key"] = key, ["disposition"] = "retained-dynamic", ["sourcePairMustRemainInCanonicalBuild"] = true, ["fullRetainedPairByteClosureMeasured"] = false });
                    CleanupStageProjection(); yield break;
                }
                var frame = RelativeMapFrame(original.transform, mapRoot); var materials = original.sharedMaterials;
                Need(materials.Length == source.subMeshCount && materials.All(m => m != null), "saved material pass count differs");
                var expectedMaterials = (JArray)placement["materials"];
                Need(expectedMaterials.Count == materials.Length, "saved Near material pass count differs");
                var nearMaterials = materials.Select((material, index) => StageMaterial(material, (JObject)expectedMaterials[index])).ToArray();
                StagePinAsset((string)far["meshPath"], (string)far["meshSHA256"], (string)far["meshMetaSHA256"]);
                var farMesh = AssetDatabase.LoadAssetAtPath<Mesh>((string)far["meshPath"]);
                Need(farMesh != null && farMesh.subMeshCount == source.subMeshCount && RawBytes(farMesh) == (long)far["rawGeometryBytes"]
                    && RoaWorldMapWebGlSceneBudget.ExactGeometryFingerprint(farMesh) == (string)far["meshFingerprint"], "saved Far Mesh differs");
                var farMaterials = ((JArray)far["materialBindings"]).Select(m => { StagePinAsset((string)m["path"], (string)m["sha256"], (string)m["metaSHA256"]); return StageMaterial((string)m["path"]); }).ToArray();
                Need(farMaterials.Length == materials.Length, "Far material pass order incomplete");
                PrepareMaterialBaselines(); VerifyMaterialBaselines();
                var nearParts = RoaWorldMapExactRenderChunkBaker.Bake(source); _stagePartMeshes.AddRange(nearParts.Select(p => p.Mesh)); var nearKeys = new List<string>();
                var farLinks = new List<RoaWorldMapPreparedFarNear.Leaf>(); int ordinal = 0;
                var pendingNear = new List<PendingChunkSave>(MaximumOwnedImportBatch); long pendingNearRaw = 0;
                foreach (var part in nearParts)
                {
                    string chunkKey = "n_" + key + "_" + (++ordinal).ToString("D5"), path = AssetsRoot + "/Chunks/" + chunkKey + ".prefab";
                    var spec = StageSpec(chunkKey, path, row, placement, part, frame, fingerprint, false); spec.SourceMeshName = source.name;
                    var saved = new SavedChunk { Source = source, Part = part, PrefabPath = path, MaterialPath = AssetDatabase.GetAssetPath(nearMaterials[part.SubMesh]), Specification = spec };
                    Need(part.RawBytes <= MaximumOwnedImportBatchRawBytes, "single Near part exceeds existing owned import raw bound");
                    if (pendingNear.Count > 0 && (pendingNear.Count == MaximumOwnedImportBatch
                        || checked(pendingNearRaw + part.RawBytes) > MaximumOwnedImportBatchRawBytes))
                    {
                        yield return SaveStagedNearBatch(pendingNear, mapRoot, context, key); pendingNearRaw = 0;
                    }
                    pendingNear.Add(new PendingChunkSave { Chunk = saved, Material = nearMaterials[part.SubMesh], Renderer = original });
                    pendingNearRaw = checked(pendingNearRaw + part.RawBytes); nearKeys.Add(chunkKey);
                }
                if (pendingNear.Count > 0) yield return SaveStagedNearBatch(pendingNear, mapRoot, context, key);
                RoaWorldMapPreparedFarNear.ValidateCompleteNearPartition(context.SubMeshTriangleCounts, _chunks.Where(c => nearKeys.Contains(c.Specification.Key)).Select(c => c.Specification));
                var farParts = RoaWorldMapExactRenderChunkBaker.Bake(farMesh); _stagePartMeshes.AddRange(farParts.Select(p => p.Mesh)); ordinal = 0;
                foreach (var part in farParts)
                {
                    string chunkKey = "f_" + key + "_" + (++ordinal).ToString("D5"), path = AssetsRoot + "/Chunks/" + chunkKey + ".prefab";
                    var spec = StageSpec(chunkKey, path, row, placement, part, frame, fingerprint, true);
                    string referenceNear = _chunks.First(c => nearKeys.Contains(c.Specification.Key) && c.Specification.SubMesh == part.SubMesh).Specification.Key;
                    SaveStagedFarPart(original, mapRoot, part, farMaterials[part.SubMesh], spec, referenceNear, key, ordinal);
                    RoaWorldMapExactRenderChunkBaker.VerifyExpanded(farMesh, AssetDatabase.LoadAssetAtPath<Mesh>(_chunks.Last().MeshPath), part.SubMesh, part.FirstTriangle, part.TriangleCount);
                    RememberAsset(_chunks.Last().MeshPath); RememberAsset(path);
                    farLinks.Add(new RoaWorldMapPreparedFarNear.Leaf { ContainerKey = chunkKey, ChildName = spec.FarLeaves[0].ChildName });
                    _stageFarRaw = checked(_stageFarRaw + part.RawBytes); _stageFarParts++; part.Mesh = null;
                    yield return null;
                }
                context.Disposition = "streamed"; context.NearKeys = nearKeys.ToArray(); context.FarLeaves = farLinks.ToArray(); _stageContexts.Add(context);
                _stageRows.Add(new JObject { ["key"] = key, ["farNativeReportSHA256"] = _stageFarReports[key], ["originalNearPartitions"] = nearKeys.Count, ["actualFarPartitions"] = farLinks.Count,
                    ["wholeOriginalSubmeshCoverageVerified"] = true, ["savedOriginalAndFarExpandedStreamsVerified"] = true,
                    ["trialOnly"] = true, ["sourceRendererStateSHA256"] = context.RendererStateSHA256, ["farGeometryCertificate"] = far["geometricCertificate"].DeepClone(), ["textureDensityPending"] = far["textureDensityAdmission"].DeepClone() });
                NativeStageMesh(source, row); Need(RoaWorldMapWebGlSceneBudget.ExactGeometryFingerprint(source) == fingerprint, "source changed while partitioning");
                VerifyMaterialBaselines(); CleanupStageProjection();
            }
            public void CleanupStageProjection()
            {
                if (_preview.IsValid()) { EditorSceneManager.ClosePreviewScene(_preview); _preview = default; }
                foreach (var mesh in _stagePartMeshes) if (mesh != null && !AssetDatabase.Contains(mesh)) Object.DestroyImmediate(mesh);
                _stagePartMeshes.Clear();
                if (_stageProjectionPath != null)
                {
                    Need(File.Exists(_stageProjectionPath) && FileHash(_stageProjectionPath) == _stageProjectionSHA, "owned projection bytes changed; preserve for review");
                    Need(AssetDatabase.DeleteAsset(_stageProjectionPath) && !File.Exists(_stageProjectionPath) && !File.Exists(_stageProjectionPath + ".meta"), "owned projection cleanup failed");
                    _stageProjectionPath = null; _stageProjectionSHA = null;
                }
            }
            void RetainStageMaterial(Material material)
            {
                if (!_stageHeldMaterialIds.Add(StageId(material))) return;
                Need(_working.IsValid() && _working.isLoaded, "material lifetime requires the owned construction preview");
                if (_stageMaterialHolder == null)
                {
                    _stageMaterialHolder = new GameObject(StageMaterialHolderPrefix + _stageMaterialOwnersCreated.ToString("D5"));
                    _transient.Add(_stageMaterialHolder); _stageMaterialHolder.SetActive(false);
                    SceneManager.MoveGameObjectToScene(_stageMaterialHolder, _working);
                    _stageMaterialRetainer = _stageMaterialHolder.AddComponent<MeshRenderer>();
                    _stageMaterialRetainer.enabled = false; _stageMaterialOwnersCreated++;
                }
                _stageHeldMaterials.Add(material); _stageRetainedMaterialReferences++;
                _stageMaximumHeldMaterials = Math.Max(_stageMaximumHeldMaterials, _stageHeldMaterials.Count);
                // Native component references, not just managed wrappers or asset paths.
                // Both original and Far StageMaterial calls attach BEFORE source preview closure.
                MaterialRawCheckpoint("Holder.beforeSharedMaterialsAssignment");
                _stageMaterialRetainer.sharedMaterials = _stageHeldMaterials.ToArray();
                MaterialRawCheckpoint("Holder.afterSharedMaterialsAssignment");
                VerifyStageMaterialHolder();
            }
            void VerifyStageMaterialHolder()
            {
                if (_stageHeldMaterials.Count == 0) { Need(_stageMaterialHolder == null, "empty material owner remained"); return; }
                Need(_stageMaterialHolder != null && _stageMaterialHolder.scene == _working && !_stageMaterialHolder.activeSelf
                    && _stageMaterialRetainer != null && !_stageMaterialRetainer.enabled
                    && _stageMaterialRetainer.sharedMaterials.SequenceEqual(_stageHeldMaterials), "native material holder lost exact inactive references");
            }
            int SurvivingStageMaterialHolders() => Resources.FindObjectsOfTypeAll<GameObject>().Count(o => o.name.StartsWith(StageMaterialHolderPrefix, StringComparison.Ordinal));
            void DestroyStageMaterialHolder()
            {
                if (_stageMaterialHolder != null)
                {
                    Object.DestroyImmediate(_stageMaterialHolder); _transient.Remove(_stageMaterialHolder);
                    Need(SurvivingStageMaterialHolders() == 0, "native material owner survived destroy");
                    _stageMaterialOwnersDestroyed++;
                }
                _stageMaterialHolder = null; _stageMaterialRetainer = null;
                _stageHeldMaterials.Clear(); _stageHeldMaterialIds.Clear();
            }
            static JObject StageMaterialIdentity(Material material)
            {
                AssetDatabase.TryGetGUIDAndLocalFileIdentifier(material, out string guid, out long local);
                return new JObject { ["nativeEntityId"] = StageId(material), ["path"] = AssetDatabase.GetAssetPath(material),
                    ["name"] = material.name, ["guid"] = guid, ["localId"] = local.ToString(CultureInfo.InvariantCulture) };
            }
            static Dictionary<string, JToken> StageMaterialLeaves(JToken value)
            {
                var result = new Dictionary<string, JToken>(StringComparer.Ordinal);
                void Walk(JToken token, string path)
                {
                    if (token is JObject obj && obj.Count > 0) { foreach (var p in obj.Properties()) Walk(p.Value, path + "/" + p.Name); }
                    else if (token is JArray arr && arr.Count > 0) { for (int i = 0; i < arr.Count; i++) Walk(arr[i], path + "[" + i.ToString(CultureInfo.InvariantCulture) + "]"); }
                    else result.Add(path, token.DeepClone());
                }
                Walk(value, ""); return result;
            }
            void SaveStageMaterialDiagnostic(string phase, string id, string before, Material material, bool found, bool dirty, string after, Material[] inventory)
            {
                var identity = _stageMaterialIdentities.TryGetValue(id, out var captured) ? (JObject)captured.DeepClone() : found ? StageMaterialIdentity(material) : new JObject { ["nativeEntityId"] = id };
                var replacements = new JArray(); string path = (string)identity["path"];
                foreach (var candidate in inventory.Where(m => AssetDatabase.GetAssetPath(m) == path).Take(4))
                {
                    var observation = StageMaterialIdentity(candidate); string json = EditorJsonUtility.ToJson(candidate);
                    observation["dirty"] = EditorUtility.IsDirty(candidate); observation["nativeJsonSHA256"] = Hash(json);
                    observation["nativeJSON"] = json.Length <= 262144 ? json : json.Substring(0, 262144);
                    observation["nativeJSONTruncated"] = json.Length > 262144; replacements.Add(observation);
                }
                var left = StageMaterialLeaves(JObject.Parse(before));
                var right = after == null ? new Dictionary<string, JToken>() : StageMaterialLeaves(JObject.Parse(after));
                var differences = new JArray(); int differenceCount = 0;
                foreach (string key in left.Keys.Concat(right.Keys).Distinct(StringComparer.Ordinal).OrderBy(k => k, StringComparer.Ordinal))
                {
                    bool a = left.TryGetValue(key, out var av), b = right.TryGetValue(key, out var bv);
                    if (a == b && JToken.DeepEquals(av, bv)) continue; differenceCount++;
                    if (differences.Count < 128) differences.Add(new JObject { ["field"] = key, ["beforePresent"] = a, ["afterPresent"] = b, ["before"] = av?.DeepClone(), ["after"] = bv?.DeepClone() });
                }
                var diagnostic = new JObject { ["schema"] = "roa.stagedFarNearMaterialGuardDiagnostic.v1", ["phase"] = phase,
                    ["beforeIdentity"] = identity, ["foundOriginalNativeId"] = found, ["missingOriginalNativeId"] = !found, ["dirtyAfter"] = found ? new JValue(dirty) : JValue.CreateNull(),
                    ["afterIdentity"] = found ? StageMaterialIdentity(material) : null, ["nativeJsonEqual"] = after == before,
                    ["beforeNativeJSON"] = before, ["afterNativeJSON"] = after, ["beforeNativeJsonSHA256"] = Hash(before), ["afterNativeJsonSHA256"] = after == null ? null : Hash(after),
                    ["loadedMaterialsAtSamePath"] = replacements, ["samePathObservationsLimit"] = 4,
                    ["flattenedFieldDifferences"] = differences, ["fieldDifferenceCount"] = differenceCount, ["differencesTruncated"] = differenceCount > differences.Count,
                    ["guardRelaxed"] = false, ["reasonAssumedBenign"] = false, ["materialReloadedOrPrimedByDiagnostic"] = false };
                string directory = Path.GetDirectoryName(StageReportPath); Directory.CreateDirectory(directory);
                string file = Path.Combine(directory, "material-guard-" + Guid.NewGuid().ToString("N") + ".json");
                byte[] bytes = Encoding.UTF8.GetBytes(diagnostic.ToString() + "\n");
                using (var stream = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.Read)) stream.Write(bytes, 0, bytes.Length);
                _stageMaterialGuardDiagnostics.Add(new JObject { ["path"] = Path.GetFullPath(file), ["sha256"] = FileHash(file), ["bytes"] = bytes.Length,
                    ["phase"] = phase, ["identity"] = identity.DeepClone(), ["foundOriginalNativeId"] = found, ["dirtyAfter"] = found ? new JValue(dirty) : JValue.CreateNull(), ["nativeJsonEqual"] = after == before });
            }
            void ForgetStageSourceReferences()
            {
                // Preserve exact stable guards as STRINGS across this one container,
                // never Material keys across the full world. Reuse loaded sibling
                // meshes instead of reimporting the same large asset per source.
                foreach (var pair in _materialStates)
                {
                    string id = StageId(pair.Key);
                    if (!_stageMaterialIdentities.ContainsKey(id)) _stageMaterialIdentities.Add(id, StageMaterialIdentity(pair.Key));
                    bool dirty = EditorUtility.IsDirty(pair.Key); string current = EditorJsonUtility.ToJson(pair.Key);
                    if (dirty || current != pair.Value) SaveStageMaterialDiagnostic("before-managed-reference-release", id, pair.Value, pair.Key, true, dirty, current, StageInventory().OfType<Material>().ToArray());
                    Need(!dirty && current == pair.Value, "source material changed before releasing managed references");
                    if (_stageMaterialWitnesses.TryGetValue(id, out string prior))
                    {
                        if (prior != pair.Value) SaveStageMaterialDiagnostic("same-container-baseline", id, prior, pair.Key, true, dirty, current, StageInventory().OfType<Material>().ToArray());
                        Need(prior == pair.Value, "same container material baseline drifted");
                    }
                    else _stageMaterialWitnesses.Add(id, pair.Value);
                }
                _materials.Clear(); _materialRawBefore.Clear(); _materialStates.Clear(); _selectedMaterialSources.Clear(); _materialPaths.Clear();
                _materialBaselinesCommitted = false; _checkedShaders.Clear(); _positionBounds.Clear(); _meshPaths.Clear(); _parts.Clear(); _sourceGeometry.Clear();
            }
            public void ReleaseStageSource()
            {
                int retainedMaterialCount = _stageHeldMaterials.Count;
                try
                {
                    ForgetStageSourceReferences();
                    var materials = StageInventory().OfType<Material>().ToDictionary(StageId, StringComparer.Ordinal);
                    foreach (var witness in _stageMaterialWitnesses)
                    {
                        bool found = materials.TryGetValue(witness.Key, out var material), dirty = found && EditorUtility.IsDirty(material);
                        string current = found ? EditorJsonUtility.ToJson(material) : null;
                        if (!found || dirty || current != witness.Value) SaveStageMaterialDiagnostic("container-release", witness.Key, witness.Value, material, found, dirty, current, materials.Values.ToArray());
                        Need(found && !dirty && current == witness.Value, "container material changed after source baseline; nativeId=" + witness.Key);
                    }
                    VerifyStageMaterialHolder();
                }
                finally { DestroyStageMaterialHolder(); } // Also on strict guard failure. Original Job.Cleanup remains a second owned cleanup attempt.
                // The exact material guards ran with the native holder ALIVE. No
                // source holder or managed Material memo may remain during unload.
                Need(_stageMaterialHolder == null && _stageHeldMaterials.Count == 0 && SurvivingStageMaterialHolders() == 0, "material holder remained before source unload");
                var inventory = StageInventory();
                var fresh = inventory.Where(o => !_stageInitialNative.Contains(StageId(o)) && _stageReleasePaths.Contains(AssetDatabase.GetAssetPath(o)))
                    .OrderBy(o => o is Mesh ? 0 : o is Material ? 1 : o is Texture ? 2 : 3).ToArray();
                var ids = new HashSet<string>(fresh.Select(StageId), StringComparer.Ordinal);
                Need(_stageReviewedShaders.Keys.All(ids.Contains), "reviewed shader witness was not included in the actual fresh unload request set");
                foreach (var item in fresh)
                {
                    bool dirty = EditorUtility.IsDirty(item);
                    if (dirty && _stageDirtyDependencyDiagnostics.Count < 16)
                    {
                        string path = AssetDatabase.GetAssetPath(item);
                        _stageDirtyDependencyDiagnostics.Add(new JObject { ["nativeEntityId"] = StageId(item), ["path"] = path,
                            ["type"] = item.GetType().FullName, ["name"] = item.name, ["hideFlags"] = item.hideFlags.ToString(),
                            ["dirty"] = true, ["persistent"] = EditorUtility.IsPersistent(item),
                            ["sourceFileSHA256"] = File.Exists(PhysicalPath(path)) ? FileHash(PhysicalPath(path)) : null,
                            ["dependencyHash"] = string.IsNullOrEmpty(path) ? null : AssetDatabase.GetAssetDependencyHash(path).ToString(), ["policyRelaxed"] = false });
                    }
                    bool reviewed = VerifyReviewedStageShaderRelease(item);
                    Need(!dirty || reviewed, "new dependency dirty before release; bounded identity retained"); Resources.UnloadAsset(item);
                }
                // Never inspect any old wrapper after UnloadAsset.
                foreach (var pair in _stageReviewedShaders)
                {
                    var state = pair.Value; string path = (string)state["path"];
                    Need(FileHash(path) == (string)state["sourceSHA256"] && FileHash(path + ".meta") == (string)state["metaSHA256"]
                        && AssetDatabase.GetAssetDependencyHash(path).ToString() == (string)state["dependencyHash"], "reviewed shader source/import changed after unload");
                }
                var remaining = StageInventory();
                Need(!remaining.Any(o => ids.Contains(StageId(o))) && !remaining.Any(o => !_stageInitialNative.Contains(StageId(o)) && _stageReleasePaths.Contains(AssetDatabase.GetAssetPath(o))), "native inventory retained source dependencies");
                _stageReleases.Add(new JObject { ["releasedNativeObjects"] = ids.Count, ["requestedIdsAbsentAfterUnload"] = true, ["newDependencyPathResidues"] = 0, ["retainedMaterialCount"] = retainedMaterialCount, ["materialHolderDestroyedBeforeUnload"] = true, ["survivingMaterialHolders"] = 0 });
                foreach (JObject release in _stageReviewedShaderReleases)
                    if (ids.Contains((string)release["nativeEntityId"]) && _stageReviewedShaders.ContainsKey((string)release["nativeEntityId"]))
                    { release["nativeIdAbsentAfterUnload"] = true; release["sourceAndImportUnchangedAfterUnload"] = true; }
                _stageReviewedShaders.Clear(); _stageReviewedShaderDirtyObserved.Clear();
                _stageReleasePaths.Clear(); _stageMaterialWitnesses.Clear(); _stageMaterialIdentities.Clear();
            }
            int _stageInventorySourceCount;
            IEnumerator ExecuteStaging()
            {
                _stageOriginal = StageRead(_stageInput["farSourceInput"]); _stageRecipe = StageRead(_stageOriginal["sourceAuthority"]); _stageCoverage = StageRead(_stageOriginal["rendererCoverage"]);
                _stageCoverageSHA = (string)_stageOriginal["rendererCoverage"]["sha256"]; _stageSceneSHA = (string)_stageOriginal["sceneAuthority"]["sha256"];
                Need((string)_stageRecipe["coverageInputsSHA256"] == _stageCoverageSHA && (string)_stageCoverage["sceneSHA256"] == _stageSceneSHA
                    && FileHash(KromkaLocationSceneCatalog.WorldMapScenePath) == _stageSceneSHA, "inventory/coverage/scene chain differs");
                _stageInventorySourceCount = ValidateFullSourceInventory(_stageRecipe, _stageCoverage, _stageOriginal);
                var sources = ((JArray)_stageRecipe["rows"]).OfType<JObject>().ToDictionary(r => (string)r["key"], StringComparer.Ordinal);
                Need(sources.Count == _stageInventorySourceCount, "original unique inventory differs");
                foreach (JObject p in (JArray)_stageOriginal["placements"]) _stagePlacements.Add((string)p["key"], p);
                Need(_stagePlacements.Count == _stageInventorySourceCount, "complete source placements required");
                PrepareCompactStageInputs(sources);
                foreach (var pointer in (JArray)_stageInput["farBatchReports"])
                {
                    var report = StageRead(pointer);
                    Need((string)report["schema"] == "roa.full197FarCandidatePublication.v1"
                        && (string)report["status"] == "DERIVED_EXPLICIT_FULL_INVENTORY_BATCH_GEOMETRY_AND_FAR_IMAGES_NOT_VISUALLY_ADMITTED"
                        && (bool)report["cleanupVerified"] && (int)report["completedSourceCount"] == (int)report["selectedSourceCount"], "native Far batch not complete/clean");
                    var original = StageRead(new JObject { ["path"] = report["inputPath"], ["sha256"] = report["inputSHA256"], ["bytes"] = new FileInfo((string)report["inputPath"]).Length });
                    var selectedFarRows = SelectFarReportRows(report, pointer);
                    RoaWorldMapSelectedSourceEquivalence.Proof selectedEquivalence = null;
                    if (pointer["sourceEquivalence"] != null)
                    {
                        // Explicit pinned selected-data equivalence, never relabel a historical Native report.
                        _stageSelectedSourceEquivalence ??= new RoaWorldMapSelectedSourceEquivalence(
                            _stageOriginal, _stageRecipe, _stageCoverage, File.ReadAllBytes(KromkaLocationSceneCatalog.WorldMapScenePath),
                            StageRead, (path, expected) => { Need(File.Exists(path) && FileHash(path) == expected, "equivalence asset changed: " + path); Remember(path); }, PhysicalPath);
                        selectedEquivalence = _stageSelectedSourceEquivalence.Prove(original, report, selectedFarRows);
                        selectedEquivalence.RequireExpected(StageRead(pointer["sourceEquivalence"]));
                        Remember("Assets/Editor/RoaWorldMapSelectedSourceEquivalence.cs");
                    }
                    else foreach (string field in new[] { "sourceAuthority", "rendererCoverage", "sceneAuthority" })
                        Need(JToken.DeepEquals(original[field], _stageOriginal[field]), "Far batches use different source authority");
                    var batchPlacements = ((JArray)original["placements"]).OfType<JObject>().ToDictionary(p => (string)p["key"], StringComparer.Ordinal);
                    foreach (JObject row in selectedFarRows)
                    {
                        ValidateFarContinuityCertificate(row);
                        string key = (string)row["key"]; Need(sources.ContainsKey(key) && !_stageFar.ContainsKey(key), "unknown/repeated Far source output");
                        var authority = sources[key]; var placement = _stagePlacements[key];
                        Need(batchPlacements.TryGetValue(key, out var batchPlacement) && (selectedEquivalence == null ? JToken.DeepEquals(batchPlacement, placement) : selectedEquivalence.PlacementMatches(key, batchPlacement, placement)), "Far batch saved placement differs");
                        Need((string)row["sourceGuid"] == (string)authority["sourceGuid"] && (string)row["sourceLocalId"] == (string)authority["sourceLocalId"]
                            && (long)row["sourceRawBytes"] == (long)authority["sourceRawBytes"] && (string)row["savedRendererId"] == (string)placement["rendererId"]
                            && (string)row["savedRendererDocument"] == (string)placement["rendererSavedDocument"]
                            && (string)row["savedRendererDocumentSHA256"] == (string)placement["rendererSavedDocumentSHA256"]
                            && (selectedEquivalence == null ? JToken.DeepEquals(row["nativeFrameInput"], placement["nativeFrameInput"]) : selectedEquivalence.FramesMatch(key, row["nativeFrameInput"], placement["nativeFrameInput"])) && JToken.DeepEquals(row["domain"], placement["domain"]), "Far output original identity/frame/renderer differs");
                        string[] expectedMaterials = ((JArray)placement["materials"]).Select(m => (string)m["guid"] + ":" + (string)m["localId"]).ToArray();
                        Need(((JArray)row["materialBindings"]).Select(m => (string)m["source"]).SequenceEqual(expectedMaterials), "Far material source/pass order differs");
                        // Keep only admitted records; a child token otherwise retains
                        // its entire original report through its Parent reference.
                        _stageFar.Add(key, (JObject)row.DeepClone()); _stageFarReports.Add(key, (string)pointer["sha256"]);
                    }
                }
                _stageSelected = ((JArray)_stageInput["selectedKeys"]).Select(t => (string)t).ToArray();
                Need(_stageSelected.Length > 0 && _stageSelected.Length <= _stageInventorySourceCount && _stageSelected.Distinct(StringComparer.Ordinal).Count() == _stageSelected.Length
                    && _stageSelected.All(k => sources.ContainsKey(k) && (_stageFar.ContainsKey(k) || _compactGroups.ContainsKey(k))), "selected originals have no unique native Far result");
                Need((bool)_stageInput["allowPartialTrial"] || _stageSelected.Length == _stageInventorySourceCount, "partial trial must be explicit");
                foreach (var selectedSector in _stageSelected.Where(k => (string)_stagePlacements[k]["domain"]["kind"] == "sector").GroupBy(k => StageDomain(_stagePlacements[k]), StringComparer.Ordinal))
                    Need(selectedSector.Any(k => k != "m_00001" && k != "m_00002" && k != "m_00003"), "retained-only sector subset has no staged chunk; include a streamed source from that sector");
                Need(!Directory.Exists(AssetsRoot) && !Directory.Exists(BundleRoot), "owned output already exists");
                VerifyMaterialInitializationPolicyCases();
                Remember(StageToolSource); Remember("Assets/Scripts/Game/RoaWorldMapPreparedRenderCatalog.cs");
                Remember(KromkaLocationSceneCatalog.WorldMapScenePath); ProtectHeightPublication(); ParseStageScene();
                Folder(Parent); _rootGuid = AssetDatabase.CreateFolder(Parent, _id);
                foreach (string folder in new[] { "/Meshes", "/Chunks", "/Shared", "/Validation" }) Folder(AssetsRoot + folder);
                _working = EditorSceneManager.NewPreviewScene(); Need(_working.IsValid(), "construction preview failed");
                foreach (var container in _stageSelected.Select(k => sources[k]).GroupBy(r => (string)r["sourcePath"], StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal))
                {
                    _phase = "staging-original-and-far-" + Path.GetFileName(container.Key); Progress(true);
                    foreach (var row in container.OrderBy(r => (string)r["key"], StringComparer.Ordinal))
                    { if (_compactGroups.ContainsKey((string)row["key"])) yield return StageOneCompactSource(row, _stagePlacements[(string)row["key"]]);
                      else yield return StageOneSource(row, _stagePlacements[(string)row["key"]]); ForgetStageSourceReferences(); }
                    ReleaseStageSource(); CheckSources(); yield return null;
                }
                var zones = _stageContexts.Where(s => s.DomainKind == "sector").GroupBy(s => s.DomainId, StringComparer.Ordinal).Select(group =>
                {
                    var sector = _stageNodes.Values.Single(n => n.Name == group.Key + "_LocalAppearance");
                    var component = sector.Components.Select(id => _stageDocs[id]).Single(d => d.Type == 114 && d.Raw.Contains("MapMin:"));
                    float[] min = ProjectionVector(component.Raw, "MapMin", 2), max = ProjectionVector(component.Raw, "MapMax", 2);
                    return new RoaWorldMapPreparedRenderCatalog.Zone { Id = group.Key, Context = "staging-saved-source:" + group.Key,
                        MapMin = new Vector2(min[0], min[1]), MapMax = new Vector2(max[0], max[1]), SourceArchitectureMeshes = group.Count(), SourceRawGeometryBytes = group.Sum(s => s.OriginalRawBytes) };
                }).OrderBy(z => z.Id, StringComparer.Ordinal).ToArray();
                var outside = _stageContexts.Where(s => s.DomainKind == "exterior").GroupBy(s => s.DomainId, StringComparer.Ordinal)
                    .Select(g => new RoaWorldMapPreparedRenderCatalog.ExteriorDomain { Id = g.Key, Context = "staging-saved-source:" + g.Key, SourceMeshes = g.Count(), SourceRawGeometryBytes = g.Sum(s => s.OriginalRawBytes) }).ToArray();
                _document = new RoaWorldMapPreparedRenderCatalog.Document { Version = CompactStageEnabled ? 4 : 3, PublicationId = _id, Target = _target.ToString(), PublicationKind = RoaWorldMapPreparedRenderCatalog.StagingPublication,
                    ProducerFingerprint = Hash(_producer + "\n" + _sources[StageToolSource] + "\n" + _sources["Assets/Scripts/Game/RoaWorldMapPreparedRenderCatalog.cs"]
                        + (CompactStageEnabled ? "\n" + _sources[CompactStageToolSource] : "")), SourceSceneSHA256 = _stageSceneSHA, HeightPublicationSHA256 = _sources[RoaWorldMapPackedHeightCatalog.CatalogAssetPath], SourceZoneCount = zones.Length, Zones = zones, ExteriorDomains = outside,
                    FarReady = false, BaseBudgetVerified = false, BaseRawGeometryBytes = checked(_stageFarRaw + _compactMeshSpecs.Values.Sum(mesh => mesh.RawGeometryBytes)) };
                CollectStageManagedGarbageBeforeBuild();
                // A previous container's imported native shader was actually unloaded.
                // Establish this final build phase's material/shader lifetime BEFORE
                // mutable bundle work, using the existing registration and exact
                // whole-set initialization guards. The native holder spans BuildBundles
                // and is released only by the same strict ReleaseStageSource path.
                foreach (string path in _stageAllMaterials.OrderBy(p => p, StringComparer.Ordinal).ToArray()) StageMaterial(path);
                PrepareMaterialBaselines(); VerifyMaterialBaselines();
                foreach (var material in _stageHeldMaterials)
                {
                    CheckShader(material);
                    // Existing IDs compare against their pre-getter witness; never
                    // reset a surviving native shader baseline after proof getters.
                    RememberReviewedStageShader(material.shader, true);
                }
                VerifyMaterialBaselines(); VerifyStageMaterialHolder();
                foreach (string path in _stageAllMaterials) StageReleasePath(path);
                foreach (var chunk in _chunks) { StageReleasePath(chunk.MeshPath); StageReleasePath(chunk.PrefabPath); }
                PruneUnusedCompactOriginalMaterialBundles();
                _phase = "building-staged-target-bundles"; Progress(true); yield return BuildBundles(); VerifyMaterialBaselines(); FinalizeCompactCatalog(); PublishManifest();
                var publication = new RoaWorldMapPreparedFarNear.Publication { ExpectedSources = _stageInventorySourceCount, ExpectedSectors = 197, ExpectedOutsideSources = 4, CatalogSHA256 = FileHash(ManifestPath), SourceSceneSHA256 = _stageSceneSHA,
                    CompleteSourceCoverageSHA256 = _stageCoverageSHA, RootWorldMatrixBits = _stageRootBits, Sources = _stageContexts.ToArray(), Bindings = _stageBindings.ToArray(),
                    SharedNativePublicationSHA256 = CompactStageEnabled ? AcceptedNativeSharedSHA : null };
                publication.ContextSHA256 = RoaWorldMapPreparedFarNear.ContextSHA(publication);
                var context = JObject.Parse(JsonUtility.ToJson(publication)); context["schema"] = "roa.full197FarNearStagingContext.v1";
                context["trialUnaccepted"] = true; context["fullInventorySources"] = _stageInventorySourceCount; context["selectedSources"] = _stageSelected.Length;
                context["missingInventoryKeys"] = new JArray(sources.Keys.Except(_stageSelected).OrderBy(k => k, StringComparer.Ordinal));
                context["full197OrProductionStripAccepted"] = false; context["actualBrowserHeapOrPixelsAccepted"] = false;
                File.WriteAllText(StageContextPath, context.ToString() + "\n", new UTF8Encoding(false)); AssetDatabase.ImportAsset(StageContextPath, ImportAssetOptions.ForceSynchronousImport);
                Need(AssetDatabase.GetDependencies(StageContextPath, true).SequenceEqual(new[] { StageContextPath }), "trial context has render dependencies");
                _phase = "staged-payloads-published-not-visually-admitted"; CheckSources();
            }
            public void FinishStageReport(Exception error, bool stagedCleanupFailed)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(StageReportPath));
                var report = new JObject { ["schema"] = "roa.full197FarNearStagingPublication.v1", ["status"] = error == null && _publicationComplete && _cleanupComplete ? "PUBLISHED_EXPLICIT_STAGING_TRIAL_PAYLOADS_NOT_VISUALLY_ADMITTED" : "FAIL",
                    ["inputPath"] = _stageInputPath, ["inputSHA256"] = _stageInputSHA, ["target"] = _target.ToString(), ["assetsRoot"] = AssetsRoot, ["bundleRoot"] = BundleRoot,
                    ["manifest"] = File.Exists(ManifestPath) ? ManifestPath : null, ["manifestSHA256"] = File.Exists(ManifestPath) ? FileHash(ManifestPath) : null,
                    ["trialSourceBindings"] = File.Exists(StageContextPath) ? StageContextPath : null, ["trialSourceBindingsSHA256"] = File.Exists(StageContextPath) ? FileHash(StageContextPath) : null,
                    ["fullInventorySources"] = _stageInventorySourceCount, ["fullCanonicalSectors"] = 197, ["fullOutsideSources"] = 4, ["selectedSources"] = _stageSelected?.Length ?? 0,
                    ["completedSources"] = _stageContexts.Count, ["originalNearParts"] = _stageNearParts, ["candidateFarParts"] = _stageFarParts,
                    ["originalNearRawBytes"] = _stageNearRaw, ["candidatePartitionedFarRawBytes"] = _stageFarRaw,
                    ["nearChunkImportBatches"] = _chunkImportBatches, ["maximumNearChunksPerImportBatch"] = _maximumChunkImportBatch,
                    ["nearImportBatchItemLimit"] = MaximumOwnedImportBatch, ["nearImportBatchRawByteLimit"] = MaximumOwnedImportBatchRawBytes,
                    ["embeddedNearMaterialCopies"] = _stageEmbeddedNearCopies,
                    ["materialHolderOwnersCreated"] = _stageMaterialOwnersCreated, ["materialHolderOwnersDestroyed"] = _stageMaterialOwnersDestroyed,
                    ["materialHolderRetainedReferences"] = _stageRetainedMaterialReferences, ["materialHolderMaximumMaterialsPerContainer"] = _stageMaximumHeldMaterials,
                    ["survivingMaterialHolders"] = SurvivingStageMaterialHolders(),
                    ["materialBaselineWarmups"] = _materialBaselineWarmups,
                    ["genericAlphaInitializationPolicyCases"] = _genericAlphaInitializationPolicyCases,
                    ["materialRawOperationCheckpoints"] = _materialRawOperationCheckpoints,
                    ["materialRawOperationCheckpointsOmitted"] = _materialRawCheckpointsOmitted,
                    ["materialGuardDiagnostics"] = _stageMaterialGuardDiagnostics,
                    ["materialCopyDiagnostics"] = _materialCopyDiagnostics, ["materialCopyReadOnlyWarmups"] = _materialCopyWarmups,
                    ["triplanarQueueInitializationPolicyCases"] = _triplanarQueueInitializationPolicyCases,
                    ["dirtyDependencyDiagnostics"] = _stageDirtyDependencyDiagnostics, ["reviewedShaderReleases"] = _stageReviewedShaderReleases,
                    ["prebuildManagedCollection"] = _stagePrebuildManagedCollection,
                    ["shaderInputs"] = _shaderInputs, ["shaderWitnessObservations"] = _stageShaderWitnessObservations,
                    ["shaderWitnessObservationsOmitted"] = _stageShaderWitnessObservationsOmitted, ["shaderGuardDiagnostics"] = _stageShaderGuardDiagnostics,
                    ["sharedExactSources"] = _compactSourceCount, ["sharedExactMaterialPassRecords"] = _compactPassCount, ["sharedOriginalRawBytes"] = _compactOriginalRaw,
                    ["sharedUniqueViewRawBytes"] = _compactMeshSpecs.Values.Sum(m => m.RawGeometryBytes),
                    ["instancingMaterialVariants"] = _compactMaterialVariants, ["sharedCompactShaderPixelsOrTargetAccepted"] = false,
                    ["sourceReceipts"] = _stageRows, ["nativeContainerReleases"] = _stageReleases, ["catalogPublicationKind"] = _document?.PublicationKind,
                    ["canonicalFullSceneOpenedOrSaved"] = false, ["sourceAssetsWritten"] = false, ["sourceScaleChanged"] = false,
                    ["sourceBytesAndObservedImportsUnchanged"] = _cleanupComplete, ["cleanupVerified"] = _cleanupComplete && !stagedCleanupFailed, ["allStagedCleanupPhasesSucceeded"] = !stagedCleanupFailed,
                    ["bundleBuildScratchMeasured"] = false, ["internal96PolicyChanged"] = false, ["nativeCache96FitClaimed"] = false,
                    ["full197FarReady"] = false, ["visualAccepted"] = false, ["runtimePlayerMemoryOrFpsAccepted"] = false, ["productionStripAuthorized"] = false,
                    ["trialUse"] = "Render the generated prefabs with the existing paired capture, or use PreparedRenderCache.Configure with this explicit staging catalog/bundleRoot. Production owner/strip acceptance is separate.",
                    ["limitations"] = new JArray("Three dynamic cuts are accounted retained, not generic COW replacements; complete native pair closure remains outside cache.", "Sampler/density and actual camera/light/pixels are not admitted.", "Original Near textures and whole scene/prefab/build scratch are measured separately from logical reservations.", "Source input native mesh/material lifetime is bounded per container; BuildPipeline scratch/unused persistent Prefab objects have no peak-memory claim."),
                    ["error"] = error?.ToString() };
                File.WriteAllText(StageReportPath, report.ToString() + "\n", new UTF8Encoding(false));
            }
        }
    }
}
#endif
