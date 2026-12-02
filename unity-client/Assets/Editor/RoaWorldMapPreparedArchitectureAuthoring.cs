#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Kromka;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Owned derivative publication only. It never saves or strips the canonical map.</summary>
    public static partial class RoaWorldMapPreparedArchitectureAuthoring
    {
        static readonly string[] HeavyZones = { "z_15_10", "z_10_07" };
        static Job _job;
        public static bool IsRunning => _job != null || _farCandidate != null;
        public static bool LastSucceeded { get; private set; }
        public static string CurrentReportPath { get; private set; }
        public static string CurrentManifestPath { get; private set; }
        public static string CurrentBundleRoot { get; private set; }
        const string Parent = "Assets/Art/Kromka/PreparedArchitecture";
        static void Need(bool value, string message)
        { if (!value) throw new InvalidOperationException("Prepared architecture: " + message); }
        static string FileHash(string path)
        { using var hash = SHA256.Create(); using var file = File.OpenRead(path); return Hex(hash.ComputeHash(file)); }
        static string Hash(string value)
        { using var hash = SHA256.Create(); return Hex(hash.ComputeHash(Encoding.UTF8.GetBytes(value))); }
        static string Hex(byte[] bytes) => BitConverter.ToString(bytes).Replace("-", "").ToLowerInvariant();
        static string Producer() => Hash(string.Join("\n", new[] {
            "Assets/Scripts/Game/RoaWorldMapPreparedRenderCatalog.cs",
            "Assets/Scripts/Game/RoaWorldMapPreparedRenderCache.cs",
            "Assets/Editor/RoaWorldMapPreparedArchitectureAuthoring.cs",
            "Assets/Editor/RoaWorldMapPreparedArchitectureAuthoring.Extraction.cs",
            "Assets/Editor/RoaWorldMapPreparedArchitectureAuthoring.Pilot.cs",
            "Assets/Editor/RoaWorldMapPreparedArchitectureAuthoring.SourceProjection.cs",
            "Assets/Editor/RoaWorldMapHeightCatalogAuthoring.cs",
            "Assets/Editor/RoaWorldMapFarArchitectureBaker.cs",
            "Assets/Editor/RoaWorldMapFarArchitectureBaker.Certificate.cs",
            "Assets/Scripts/Game/RoaWorldMap3D.cs",
            "Assets/Editor/RoaWorldMapExactRenderChunkBaker.cs",
            "Assets/Editor/RoaPreparedRenderBundleBuildPolicy.cs",
            "Assets/Editor/RoaWorldMapWebGlSceneBudget.cs"
        }.Select(path => path + "=" + FileHash(path))));
        static void Folder(string path)
        {
            if (AssetDatabase.IsValidFolder(path)) return;
            string parent = Path.GetDirectoryName(path).Replace('\\', '/'); Folder(parent);
            Need(!string.IsNullOrEmpty(AssetDatabase.CreateFolder(parent, Path.GetFileName(path))), "could not create " + path);
        }
        // AssetBundleManifest.GetAllDependencies has no dependency-order guarantee.
        // The cache deliberately consumes a complete dependency-first flat list.
        static string[] DependencyFirst(string root, IReadOnlyDictionary<string, string[]> graph)
        {
            var result = new List<string>(); var states = new Dictionary<string, byte>(StringComparer.Ordinal);
            void Visit(string key)
            {
                Need(graph.TryGetValue(key, out var children) && children != null, "foreign bundle dependency " + key);
                if (states.TryGetValue(key, out byte state)) { Need(state == 2, "cyclic bundle dependency " + key); return; }
                states[key] = 1;
                Need(children.Distinct(StringComparer.Ordinal).Count() == children.Length, "duplicate direct bundle dependency");
                foreach (string child in children.OrderBy(value => value, StringComparer.Ordinal)) Visit(child);
                states[key] = 2; if (key != root) result.Add(key);
            }
            Visit(root); return result.ToArray();
        }
        public static JObject VerifyDependencyPartitionLogic()
        {
            var graph = new Dictionary<string, string[]>(StringComparer.Ordinal) {
                ["chunk"] = new[] { "material" }, ["material"] = new[] { "texture", "shader" },
                ["shader"] = new[] { "texture" }, ["texture"] = Array.Empty<string>() };
            Need(DependencyFirst("chunk", graph).SequenceEqual(new[] { "texture", "shader", "material" }), "dependency ordering/dedup changed");
            void Reject(Action mutate)
            {
                mutate(); bool failed = false;
                try { DependencyFirst("chunk", graph); } catch (InvalidOperationException) { failed = true; }
                Need(failed, "invalid shared graph accepted");
            }
            Reject(() => graph["texture"] = new[] { "material" }); graph["texture"] = Array.Empty<string>();
            Reject(() => graph["shader"] = new[] { "foreign" }); graph["shader"] = new[] { "texture" };
            Reject(() => graph["material"] = new[] { "texture", "texture" });
            return new JObject { ["status"] = "PASS", ["cases"] = new JArray("dependency-first deterministic diamond dedup",
                "cycle rejected", "foreign dependency rejected", "duplicate direct edge rejected"), ["nativeIOExecuted"] = false };
        }
        [MenuItem("Realm of Ashes/Prepared architecture/Publish two-heavy vertical fixture (active target)")]
        public static void PublishTwoHeavyForActiveTarget() => Begin(false);
        [MenuItem("Realm of Ashes/Prepared architecture/Publish all197 candidate (far not ready)")]
        public static void PublishAllPreparedForActiveTarget() => Begin(true);
        /// <summary>Rebuild dependency bundles from frozen, already-proved derivative files. No map open or geometry bake.</summary>
        public static void RepackExistingForActiveTarget(string manifestPath, string successfulReportPath)
        {
            Need(!string.IsNullOrEmpty(manifestPath) && !string.IsNullOrEmpty(successfulReportPath), "explicit prior manifest and PASS report required");
            Begin(false, manifestPath, successfulReportPath);
        }
        static void Begin(bool all, string reuseManifest = null, string reuseReport = null, bool pilot = false, float pilotDeviation = 0, float[] projection = null, bool nearOnly = false, bool projectedSource = false)
        {
            Need(_job == null && _farCandidate == null && !BuildPipeline.isBuildingPlayer && !EditorApplication.isCompiling
                && !EditorApplication.isUpdating && !EditorApplication.isPlayingOrWillChangePlaymode
                && !AssetDatabase.IsAssetImportWorkerProcess(), "requires idle main Editor process");
            Need(EditorUserBuildSettings.activeBuildTarget == BuildTarget.WebGL
                || EditorUserBuildSettings.activeBuildTarget == BuildTarget.StandaloneWindows64,
                "the first publisher supports the explicitly active WebGL/Windows64 target only");
            LastSucceeded = false; _job = new Job(all, reuseManifest, reuseReport, pilot, pilotDeviation, projection, nearOnly, projectedSource);
            CurrentReportPath = _job.ReportPath; CurrentManifestPath = _job.ManifestPath; CurrentBundleRoot = _job.BundleRoot;
            EditorApplication.update += Tick; AssemblyReloadEvents.beforeAssemblyReload += Abort;
            EditorApplication.quitting += Abort; EditorApplication.playModeStateChanged += Play;
        }
        static void Tick()
        {
            var job = _job; if (job == null) return;
            EditorApplication.QueuePlayerLoopUpdate();
            try { job.Progress(); if (!job.Step()) Finish(null); }
            catch (Exception error) { Finish(error); }
        }
        static void Abort() => Finish(new OperationCanceledException("Owned publication interrupted."));
        static void Play(PlayModeStateChange change) { if (change == PlayModeStateChange.ExitingEditMode) Abort(); }
        static void Finish(Exception error)
        {
            var job = _job; if (job == null) return; _job = null;
            EditorApplication.update -= Tick; AssemblyReloadEvents.beforeAssemblyReload -= Abort;
            EditorApplication.quitting -= Abort; EditorApplication.playModeStateChanged -= Play;
            try { job.Cleanup(); }
            catch (Exception cleanup) { error = error == null ? cleanup : new AggregateException(error, cleanup); }
            try { job.FinishReport(error); }
            catch (Exception reportError) { error = error == null ? reportError : new AggregateException(error, reportError); }
            LastSucceeded = error == null && (job.ExactNearOnlySucceeded || !job.PilotBudgetBlocked);
            if (error != null) Debug.LogException(error);
            else if (job.ExactNearOnlySucceeded) Debug.Log("[PREPARED ARCHITECTURE] PASS_EXACT_NEAR_FOUNDATION_ONLY: " + job.ReportPath);
            else if (job.PilotBudgetBlocked) Debug.LogWarning("[PREPARED ARCHITECTURE] Exact-near derivative proof retained; FAR_BUDGET_BLOCKED: " + job.ReportPath);
            else Debug.Log("[PREPARED ARCHITECTURE] Owned offline publication PASS: " + job.ReportPath
                + "; production stripping, far visuals, runtime memory and WebGL acceptance remain unverified.");
        }

        sealed class SavedChunk
        {
            public Mesh Source;
            public RoaWorldMapExactRenderChunkBaker.Chunk Part;
            public string MeshPath, PrefabPath, MaterialPath;
            public string[] MaterialPaths;
            public bool IsFar;
            public RoaWorldMapPreparedRenderCatalog.Chunk Specification;
        }
        sealed partial class Job
        {
            readonly string _id = Guid.NewGuid().ToString("N");
            readonly bool _all, _pilot;
            readonly string _reuseManifest, _reuseReport;
            readonly string _producer = Producer();
            readonly BuildTarget _target = EditorUserBuildSettings.activeBuildTarget;
            readonly Scene _active = SceneManager.GetActiveScene();
            readonly Object[] _selection = Selection.objects;
            readonly List<(Scene scene, bool loaded, bool dirty)> _scenes = new List<(Scene, bool, bool)>();
            readonly Stack<IEnumerator> _stack = new Stack<IEnumerator>();
            readonly Dictionary<string, string> _sources = new Dictionary<string, string>(StringComparer.Ordinal);
            readonly Dictionary<string, string> _dependencies = new Dictionary<string, string>(StringComparer.Ordinal);
            readonly Dictionary<Mesh, List<RoaWorldMapExactRenderChunkBaker.Chunk>> _parts = new Dictionary<Mesh, List<RoaWorldMapExactRenderChunkBaker.Chunk>>();
            readonly Dictionary<Mesh, string> _meshPaths = new Dictionary<Mesh, string>();
            readonly Dictionary<Mesh, string> _sourceGeometry = new Dictionary<Mesh, string>();
            readonly List<SavedChunk> _chunks = new List<SavedChunk>();
            readonly List<Object> _transient = new List<Object>();
            readonly JArray _sourceRows = new JArray();
            readonly double _deadline = EditorApplication.timeSinceStartup + 3600;
            Scene _preview, _working;
            RoaWorldMapPreparedRenderCatalog.Document _document;
            string _phase = "created", _rootGuid; double _lastProgress;
            bool _publicationComplete, _cleanupComplete;
            JObject _reuseEvidence;
            public string AssetsRoot => Parent + "/" + _id;
            public string ManifestPath => AssetsRoot + "/manifest.json";
            public string BundleRoot => "Library/PreparedArchitecturePublication/" + _id + "/" + _target;
            public string ReportPath => "Logs/game-quality-goal/prepared-architecture-authoring-" + _id + ".json";
            public Job(bool all, string reuseManifest = null, string reuseReport = null, bool pilot = false, float pilotDeviation = 0, float[] projection = null, bool nearOnly = false, bool projectedSource = false)
            {
                _projectedSource = projectedSource; Need(!projectedSource || pilot && nearOnly && !all && reuseManifest == null, "projected source is exact-near two-heavy only");
                _all = all; _pilot = pilot; _pilotNearOnly = nearOnly; _pilotDeviation = pilotDeviation; _pilotProjection = projection == null ? null : (float[])projection.Clone(); _reuseManifest = reuseManifest; _reuseReport = reuseReport;
                Need(!pilot || !all && reuseManifest == null && reuseReport == null && (nearOnly || pilotDeviation > 0 && !float.IsNaN(pilotDeviation) && !float.IsInfinity(pilotDeviation)), "pilot requires explicit finite deviation and cannot repack/claim all197");
                for (int i = 0; i < SceneManager.sceneCount; i++)
                { var scene = SceneManager.GetSceneAt(i); _scenes.Add((scene, scene.isLoaded, scene.isDirty)); }
                _stack.Push(Execute());
            }
            public bool Step()
            {
                Need(!EditorApplication.isPlayingOrWillChangePlaymode && !BuildPipeline.isBuildingPlayer
                    && EditorApplication.timeSinceStartup < _deadline, "publication exceeded its owned Edit-mode deadline");
                while (_stack.Count > 0)
                {
                    var iterator = _stack.Peek();
                    if (!iterator.MoveNext()) { _stack.Pop(); (iterator as IDisposable)?.Dispose(); continue; }
                    if (iterator.Current is IEnumerator nested) { _stack.Push(nested); continue; }
                    return true;
                }
                return false;
            }
            public void Progress(bool force = false)
            {
                if (!force && EditorApplication.timeSinceStartup - _lastProgress < 2) return;
                _lastProgress = EditorApplication.timeSinceStartup; Directory.CreateDirectory(Path.GetDirectoryName(ReportPath));
                File.WriteAllText(ReportPath + ".progress.json", new JObject { ["phase"] = _phase, ["chunks"] = _chunks.Count,
                    ["target"] = _target.ToString(), ["publicationId"] = _id, ["utc"] = DateTime.UtcNow.ToString("o") }.ToString() + "\n");
            }
            void Remember(string path)
            {
                Need(!string.IsNullOrEmpty(path) && File.Exists(path), "missing source " + path);
                if (_sources.ContainsKey(path)) return;
                _sources.Add(path, FileHash(path));
                if (File.Exists(path + ".meta")) _sources.Add(path + ".meta", FileHash(path + ".meta"));
                if (path.StartsWith("Assets/", StringComparison.Ordinal))
                {
                    // Do not load214 protected TextAssets or AssetBundles just to
                    // snapshot their files. Actual render inputs are dirty-checked
                    // when the already loaded Mesh/Material/Texture is consumed.
                    _dependencies.Add(path, AssetDatabase.GetAssetDependencyHash(path).ToString());
                }
            }
            void ProtectHeightPublication()
            {
                Remember(RoaWorldMapHeightCatalog.CatalogAssetPath);
                Remember(RoaWorldMapPackedHeightCatalog.CatalogAssetPath);
                const string receipt = "Assets/Art/Kromka/PackedMapHeights/publication.json"; Remember(receipt);
                var publication = JObject.Parse(File.ReadAllText(receipt)); var outputs = publication["outputs"] as JArray;
                Need(outputs != null && outputs.Count == 214, "current214 height output receipt is required");
                string target = publication.Value<string>("target");
                Need(target == "WebGL", "the protected measured height publication must be the current WebGL output");
                string bundleRoot = "Assets/StreamingAssets/" + RoaWorldMapPackedHeightCatalog.BundleFolder + "/" + target;
                foreach (var row in outputs)
                {
                    string asset = row.Value<string>("asset"), bundle = row.Value<string>("bundle");
                    Need(asset != null && asset.StartsWith("Assets/Art/Kromka/PackedMapHeights/", StringComparison.Ordinal)
                        && !asset.Contains("..") && bundle != null && Path.GetFileName(bundle) == bundle, "unsafe protected height receipt path");
                    Remember(asset); Remember(bundleRoot + "/" + bundle); Remember(bundleRoot + "/" + bundle + ".manifest");
                }
            }
            void CheckSources()
            {
                Need(Producer() == _producer, "publisher source changed during publication");
                foreach (var pair in _sources) Need(File.Exists(pair.Key) && FileHash(pair.Key) == pair.Value, "source bytes changed: " + pair.Key);
                foreach (var pair in _dependencies) Need(AssetDatabase.GetAssetDependencyHash(pair.Key).ToString() == pair.Value, "source import/dependency hash changed: " + pair.Key);
                foreach (var pair in _sourceGeometry)
                    Need(pair.Key != null && RoaWorldMapWebGlSceneBudget.ExactGeometryFingerprint(pair.Key) == pair.Value, "source Mesh was modified: " + pair.Key?.name);
                if (_materialRawBefore.Count > 0) VerifyMaterialBaselines();
            }
            IEnumerator RepackExisting()
            {
                Need(_reuseManifest.StartsWith(Parent + "/", StringComparison.Ordinal) && _reuseManifest.EndsWith("/manifest.json", StringComparison.Ordinal)
                    && !_reuseManifest.Contains("..") && _reuseReport.StartsWith("Logs/game-quality-goal/", StringComparison.Ordinal)
                    && !_reuseReport.Contains(".."), "unsafe prior publication paths");
                Remember(_reuseManifest); Remember(_reuseReport);
                var prior = JObject.Parse(File.ReadAllText(_reuseReport));
                var previous = RoaWorldMapPreparedRenderCatalog.Parse(File.ReadAllText(_reuseManifest));
                Need(prior.Value<string>("status") == "PASS" && prior.Value<string>("manifest") == _reuseManifest
                    && prior.Value<string>("manifestSHA256") == _sources[_reuseManifest]
                    && prior.Value<string>("publicationId") == previous.PublicationId && prior.Value<string>("target") == _target.ToString()
                    && previous.Target == _target.ToString() && previous.PublicationKind == RoaWorldMapPreparedRenderCatalog.ProbePublication
                    && prior.Value<bool>("expandedAllStreamAndFreshDiskImportVerified") && prior.Value<bool>("materialAndRelativeTrsVerified")
                    && prior.Value<bool>("sourceBytesAndImportsUnchanged") && prior.Value<bool>("originalEditorStateRestored"), "prior actual offline geometry PASS is required");
                Need(previous.SourceSceneSHA256 == _sources[KromkaLocationSceneCatalog.WorldMapScenePath]
                    && previous.HeightPublicationSHA256 == _sources[RoaWorldMapPackedHeightCatalog.CatalogAssetPath], "prior scene/height provenance changed");
                Need(prior["sourceInputs"] is JArray, "prior source inputs missing");
                foreach (var row in (JArray)prior["sourceInputs"])
                {
                    string path = row.Value<string>("path");
                    Need(!string.IsNullOrEmpty(path) && File.Exists(path) && FileHash(path) == row.Value<string>("sha256"), "prior source bytes changed: " + path);
                    Remember(path);
                }
                string oldRoot = "Library/PreparedArchitecturePublication/" + previous.PublicationId + "/" + previous.Target;
                foreach (var bundle in previous.Shared.Concat(previous.Chunks.Select(chunk => chunk.Bundle)))
                {
                    string path = oldRoot + "/" + bundle.File; uint crc = 0;
                    Need(File.Exists(path) && new FileInfo(path).Length == bundle.Bytes && FileHash(path) == bundle.SHA256
                        && File.Exists(path + ".manifest") && BuildPipeline.GetCRCForAssetBundle(path, out crc) && crc == bundle.Crc,
                        "prior bundle bytes or CRC metadata changed: " + bundle.File);
                    Remember(path); Remember(path + ".manifest");
                }
                Folder(Parent); _rootGuid = AssetDatabase.CreateFolder(Parent, _id);
                Need(!string.IsNullOrEmpty(_rootGuid), "could not create repack-only derivative root");
                _document = RoaWorldMapPreparedRenderCatalog.Clone(previous); _document.PublicationId = _id; _document.ProducerFingerprint = _producer;
                Need(prior["sourceArchitecture"] is JArray, "prior geometry source rows missing");
                _sourceRows.Merge((JArray)prior["sourceArchitecture"].DeepClone());
                _phase = "freezing-current-derivatives-for-dependency-repack"; Progress(true);
                var oldAssetsRoot = Parent + "/" + previous.PublicationId + "/";
                var materialPaths = new HashSet<string>(StringComparer.Ordinal);
                foreach (var specification in _document.Chunks)
                {
                    string prefabPath = AssetDatabase.GUIDToAssetPath(AssetDatabase.AssetPathToGUID(specification.AssetName));
                    Need(prefabPath.StartsWith(oldAssetsRoot + "Chunks/", StringComparison.Ordinal), "prior prefab is outside its owned publication");
                    var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath);
                    Need(prefab != null && !EditorUtility.IsDirty(prefab), "prior prefab missing or dirty");
                    var renderers = prefab.GetComponentsInChildren<MeshRenderer>(true); var filters = prefab.GetComponentsInChildren<MeshFilter>(true);
                    Need(renderers.Length == 1 && filters.Length == 1 && renderers[0].sharedMaterials.Length == 1
                        && renderers[0].transform == filters[0].transform && filters[0].sharedMesh != null && !filters[0].sharedMesh.isReadable,
                        "prior chunk renderer/mesh contract changed");
                    var mesh = filters[0].sharedMesh; var material = renderers[0].sharedMaterial;
                    string meshPath = AssetDatabase.GetAssetPath(mesh), materialPath = AssetDatabase.GetAssetPath(material);
                    Need(meshPath.StartsWith(oldAssetsRoot + "Meshes/", StringComparison.Ordinal) && materialPath.StartsWith(oldAssetsRoot + "Shared/", StringComparison.Ordinal)
                        && !EditorUtility.IsDirty(mesh) && RawBytes(mesh) == specification.RawGeometryBytes, "prior derivative mesh/material identity changed");
                    foreach (string path in AssetDatabase.GetDependencies(prefabPath, true))
                    {
                        Need(!path.StartsWith("Assets/Art/Kromka/WorldSectorSurfaces/", StringComparison.Ordinal)
                            && path != specification.SourcePath, "prior prefab acquired source geometry dependency");
                        RememberAsset(path);
                    }
                    if (materialPaths.Add(materialPath)) RegisterMaterialResources(material, materialPath);
                    _chunks.Add(new SavedChunk { MeshPath = meshPath, PrefabPath = prefabPath, MaterialPath = materialPath, Specification = specification });
                    yield return null;
                }
                _materialPreflightComplete = true; _materialPreflightCount = materialPaths.Count;
                _reuseEvidence = new JObject { ["manifest"] = _reuseManifest, ["manifestSHA256"] = _sources[_reuseManifest],
                    ["actualGeometryPassReport"] = _reuseReport, ["actualGeometryPassReportSHA256"] = _sources[_reuseReport],
                    ["currentDerivativeSnapshotTiming"] = "captured now before repack; not a pre-original-publication manifest",
                    ["geometryBakedOrExpandedAgain"] = false, ["canonicalMapOpened"] = false,
                    ["reusedPrefabs"] = _chunks.Count, ["reusedMaterialAssets"] = materialPaths.Count };
                PrepareMaterialBaselines(); CheckSources(); _phase = "repacking-target-dependency-bundles"; Progress(true);
                yield return BuildBundles(); PublishManifest();
            }
            IEnumerator Execute()
            {
                VerifyMaterialInitializationPolicyCases();
                Need(!Directory.Exists(AssetsRoot) && !AssetDatabase.IsValidFolder(AssetsRoot) && !Directory.Exists(BundleRoot), "owned output already exists");
                Remember(KromkaLocationSceneCatalog.WorldMapScenePath); ProtectHeightPublication();
                if (_reuseManifest != null) { yield return RepackExisting(); yield break; }
                Folder(Parent); _rootGuid = AssetDatabase.CreateFolder(Parent, _id);
                Need(!string.IsNullOrEmpty(_rootGuid), "could not create owned derivative root");
                foreach (string suffix in new[] { "/Meshes", "/Chunks", "/Shared", "/Validation", "/Far" }) Folder(AssetsRoot + suffix);
                // A separate owned preview hosts prefab construction without changing
                // the caller's active/unsaved scene or the saved-map source preview.
                _working = EditorSceneManager.NewPreviewScene();
                Need(_working.IsValid() && _working.isLoaded, "could not create the owned construction preview");
                Transform mapRoot; PreparedOwnerSource[] appearances;
                if (_projectedSource) appearances = OpenProjectedSources(out mapRoot);
                else
                {
                    _phase = "opening-current-saved-map"; Progress(true);
                    _preview = EditorSceneManager.OpenPreviewScene(KromkaLocationSceneCatalog.WorldMapScenePath);
                    var map = _preview.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<RoaUnityGlobalMapScene>(true)).Single();
                    Need(map.transform.parent == null && map.SectorAppearances.Length == 197, "complete canonical197-sector source required");
                    mapRoot = map.transform;
                    appearances = map.SectorAppearances.Where(owner => _all || HeavyZones.Contains(owner.name.Replace("_LocalAppearance", "")))
                        .OrderBy(owner => owner.name, StringComparer.Ordinal).Select(PreparedOwnerSource.FromLegacy).ToArray();
                }
                _document = new RoaWorldMapPreparedRenderCatalog.Document { Target = _target.ToString(), PublicationId = _id,
                    PublicationKind = _all ? RoaWorldMapPreparedRenderCatalog.FullPublication : RoaWorldMapPreparedRenderCatalog.ProbePublication,
                    ProducerFingerprint = _producer, SourceSceneSHA256 = _sources[KromkaLocationSceneCatalog.WorldMapScenePath],
                    HeightPublicationSHA256 = _sources[RoaWorldMapPackedHeightCatalog.CatalogAssetPath], FarReady = false, BaseBudgetVerified = false };
                Need(appearances.Length == (_all ? 197 : 2), "requested source sectors missing");
                yield return PreflightMaterials(appearances);
                yield return PrepareSelectedSharedMaterials();
                var zones = new List<RoaWorldMapPreparedRenderCatalog.Zone>();
                foreach (var owner in appearances) yield return Extract(owner, mapRoot, zones);
                _document.SourceZoneCount = appearances.Length; _document.Zones = zones.ToArray();
                if (_pilot) _document.Version = 2;
                _phase = "independent-fresh-guid-import-verification"; Progress(true);
                yield return VerifyFreshMeshImports();
                if (_pilot)
                {
                    VerifyMaterialBaselines(); WritePilotNearFoundation();
                    bool sharedBlocked = PilotSharedFloorBlocked();
                    if (_pilotNearOnly || sharedBlocked) { _phase = _pilotNearOnly ? "exact-near-foundation-only-complete" : "FAR_BUDGET_BLOCKED-exact-near-proof-retained"; Progress(true); yield break; }
                    yield return DeriveAndVerifyPilotFar(); yield return GroupPilotFar(mapRoot);
                }
                _phase = "building-owned-target-bundles"; Progress(true);
                if (!_pilot) VerifyMaterialBaselines();
                yield return BuildBundles();
                PublishManifest();
            }
            void PublishManifest()
            {
                _document.Chunks = _chunks.Select(chunk => chunk.Specification).ToArray();
                RoaWorldMapPreparedRenderCatalog.Validate(_document);
                CheckSources();
                byte[] manifest = Encoding.UTF8.GetBytes(RoaWorldMapPreparedRenderCatalog.Serialize(_document, true) + "\n");
                File.WriteAllBytes(ManifestPath, manifest); AssetDatabase.ImportAsset(ManifestPath, ImportAssetOptions.ForceSynchronousImport);
                var reloaded = RoaWorldMapPreparedRenderCatalog.Parse(AssetDatabase.LoadAssetAtPath<TextAsset>(ManifestPath));
                Need(RoaWorldMapPreparedRenderCatalog.Serialize(reloaded) == RoaWorldMapPreparedRenderCatalog.Serialize(_document), "saved manifest canonical typed fields changed");
                string[] closure = AssetDatabase.GetDependencies(ManifestPath, true);
                Need(closure.Length == 1 && closure[0] == ManifestPath, "string-only manifest has hidden render asset dependencies");
                if (_pilot) PublishPilotPairs();
                CheckSources(); _publicationComplete = true; _phase = "offline-publication-complete"; Progress(true);
            }
            public void Cleanup()
            {
                while (_stack.Count > 0) { try { (_stack.Pop() as IDisposable)?.Dispose(); } catch { } }
                foreach (var item in _transient) if (item != null) Object.DestroyImmediate(item); _transient.Clear();
                if (_active.IsValid() && _active.isLoaded && SceneManager.GetActiveScene() != _active) Need(SceneManager.SetActiveScene(_active), "could not restore active scene");
                if (_working.IsValid()) EditorSceneManager.ClosePreviewScene(_working);
                if (_preview.IsValid()) EditorSceneManager.ClosePreviewScene(_preview);
                CleanupSourceProjection();
                foreach (var parts in _parts.Values) foreach (var part in parts)
                    if (part.Mesh != null && !AssetDatabase.Contains(part.Mesh)) Object.DestroyImmediate(part.Mesh);
                Selection.objects = _selection;
                foreach (var before in _scenes) Need(before.scene.IsValid() && before.scene.isLoaded == before.loaded
                    && before.scene.isDirty == before.dirty, "original scene/load/dirty state was not preserved");
                Need(SceneManager.sceneCount == _scenes.Count, "owned construction scene remained open");
                Need(!_active.IsValid() || SceneManager.GetActiveScene() == _active, "original active scene not restored");
                Need(Selection.objects.SequenceEqual(_selection), "selection was not restored");
                Need(_ownedImportDepth == 0 && !_ownedImportStopFailed, "owned asset import batch did not stop cleanly");
                CheckSources(); _cleanupComplete = true;
                // Both success and failure keep their unique owned derivative output for
                // inspection. Nothing in canonical scenes or Resources points at it.
            }
            public void FinishReport(Exception error)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(ReportPath));
                var inputs = new JArray(_sources.Select(pair => new JObject { ["path"] = pair.Key, ["sha256"] = pair.Value }));
                var report = new JObject { ["schema"] = "roa.preparedArchitectureAuthoring.v1", ["status"] = error == null && ExactNearOnlySucceeded ? "PASS_EXACT_NEAR_FOUNDATION_ONLY"
                    : error == null && _cleanupComplete && PilotBudgetBlocked ? "FAR_BUDGET_BLOCKED"
                    : error == null && _publicationComplete && _cleanupComplete ? "PASS" : "FAIL",
                    ["publicationId"] = _id, ["target"] = _target.ToString(), ["sourceSceneSHA256"] = _sources.TryGetValue(KromkaLocationSceneCatalog.WorldMapScenePath, out var hash) ? hash : null,
                    ["producerFingerprint"] = _producer, ["scope"] = _reuseManifest != null ? "two-heavy dependency-only repack; historical actual geometry PASS reused"
                        : _all ? "all197 offline candidate only; far NOT ready" : "two-heavy offline vertical foundation only",
                    ["assetsRoot"] = AssetsRoot, ["assetsRootGuid"] = _rootGuid, ["bundleRoot"] = BundleRoot, ["manifest"] = ManifestPath,
                    ["manifestSHA256"] = File.Exists(ManifestPath) ? FileHash(ManifestPath) : null, ["sourceZoneCount"] = _document?.SourceZoneCount ?? 0,
                    ["sourceArchitecture"] = _sourceRows, ["shaderInputs"] = _shaderInputs, ["versionedMaterialCopies"] = _materialCopies,
                    ["materialImportArtifacts"] = _materialImportArtifacts,
                    ["materialPreflightComplete"] = _materialPreflightComplete, ["materialPreflightUniqueSources"] = _materialPreflightCount,
                    ["materialPreflightFailures"] = _materialPreflightFailures,
                    ["materialBaselineWarmups"] = _materialBaselineWarmups,
                    ["materialInitializationPolicyCases"] = _materialInitializationPolicyCases,
                    ["materialBaselinesCommitted"] = _materialBaselinesCommitted,
                    ["materialBaselineExpectedCount"] = _materialRawBefore.Count, ["materialBaselineCommittedCount"] = _materialStates.Count,
                    ["ownedAssetImportBatching"] = new JObject { ["maximumItems"] = MaximumOwnedImportBatch,
                        ["maximumRawBytes"] = MaximumOwnedImportBatchRawBytes, ["chunkSaveBatches"] = _chunkImportBatches,
                        ["freshImportBatches"] = _freshImportBatches, ["maximumChunkSaveBatch"] = _maximumChunkImportBatch,
                        ["ownPauseDepth"] = _ownedImportDepth, ["stopFailed"] = _ownedImportStopFailed, ["yieldWhilePaused"] = false },
                    ["chunks"] = _chunks.Count, ["maxRawChunkBytes"] = _chunks.Count == 0 ? 0 : _chunks.Max(chunk => chunk.Specification.RawGeometryBytes),
                    ["expandedAllStreamAndFreshDiskImportVerified"] = _publicationComplete && _reuseManifest == null,
                    ["materialAndRelativeTrsVerified"] = _publicationComplete && _reuseManifest == null,
                    ["dependencyOnlyRepack"] = _reuseManifest != null, ["reusedGeometryEvidence"] = _reuseEvidence,
                    ["dependencyPartition"] = _sharedDependencyRows, ["chunkAdmission"] = _chunkAdmissionRows,
                    ["runtimeReservationCapBytes"] = RoaWorldMapPreparedRenderCache.DefaultBudgetBytes,
                    ["chunksWithinReservationCap"] = _chunkAdmissionRows.Count(row => row.Value<bool>("fitsUnchanged96MiBCap")),
                    ["chunksBlockedByReservationCap"] = _chunkAdmissionRows.Count(row => !row.Value<bool>("fitsUnchanged96MiBCap")),
                    ["losslessBundleBuildInvoked"] = _losslessBuildInvoked, ["originalVertexChannelCompressionMask"] = _originalVertexMask,
                    ["vertexChannelCompressionSettingRestored"] = _vertexMaskRestored,
                    ["canonicalSceneSaved"] = false, ["sourceAssetsOrHeightPublicationWritten"] = false, ["sourceBytesAndImportsUnchanged"] = _cleanupComplete,
                    ["originalEditorStateRestored"] = _cleanupComplete, ["ownedDerivativeOutputsRetained"] = Directory.Exists(AssetsRoot), ["sourceInputs"] = inputs,
                    ["pilotGeometry"] = _pilot ? PilotReport() : null,
                    ["productionStripAllowed"] = false, ["farReady"] = false, ["runtimeLoadingAccepted"] = false, ["actualMemoryOrFpsMeasured"] = false,
                    ["limitations"] = new JArray("No production component is wired by this publisher.", "Native reservation is conservative metadata, not a total live heap bound.",
                        "Conservative native renderer bounds are retained; admission uses chunk-position bounds for the guarded static-position shaders.",
                        "Per-asset material/texture/shader bundles have complete dependency-first ownership; conservative RGBA reservation and runtime96MiB cap are unchanged.",
                        "Some exact texture closures can still exceed96MiB. Partitioning is not full-map admission or measured target-format memory acceptance.",
                        "A repack freezes current derivative bytes before this operation and reuses historical geometry proof; it does not invent a pre-original-publication derivative SHA snapshot.",
                        "Far representation and matching saved-base/dependency budget remain required before production stripping."),
                    ["error"] = error?.ToString() };
                Need(!File.Exists(ReportPath), "refusing to overwrite historical authoring evidence");
                report["sourceProjection"] = _sourceProjectionReport;
                File.WriteAllText(ReportPath, report.ToString() + "\n", new UTF8Encoding(false));
            }
        }
    }
}
#endif
