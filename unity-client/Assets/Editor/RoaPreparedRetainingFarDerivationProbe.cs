#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using Unity.Collections;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    public static partial class RoaWorldMapPreparedArchitectureAuthoring
    {
        // New probe code is separately pinned. The accepted exact-near producer closure remains unchanged.
        internal static string RetainingFarNearProducer() => Producer();
    }

    /// <summary>Opt-in offline derivation of only the311 existing retained near parts of two DryRoadCut-derived meshes.</summary>
    public static class RoaPreparedRetainingFarDerivationProbe
    {
        const string ScriptPath = "Assets/Editor/RoaPreparedRetainingFarDerivationProbe.cs";
        const string Parent = "Assets/Art/Kromka/PreparedRetainingFarTrials";
        const long WholePilotRawCap = 16L * 1024 * 1024;
        const float MinimumDepth = 8, MaximumAspect = 2.4f, ErrorPixels = 4;
        const int ViewportHeight = 2160;
        static Work _work;
        public static bool IsRunning => _work != null;
        public static bool LastSucceeded { get; private set; }
        public static string CurrentReportPath { get; private set; }
        static void Need(bool value, string text) { if (!value) throw new InvalidOperationException("Retaining far trial: " + text); }
        static string Hash(string path) { using var sha = SHA256.Create(); using var stream = File.OpenRead(path); return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "").ToLowerInvariant(); }
        public static void Run() => Begin(Environment.GetEnvironmentVariable("ROA_RETAINING_FAR_NEAR_ADMISSION"),
            Environment.GetEnvironmentVariable("ROA_RETAINING_FAR_NEAR_ADMISSION_SHA256"), true);
        public static void Begin(string admissionPath, string admissionSHA256, bool exitWhenDone = false)
        {
            Need(_work == null && !RoaWorldMapPreparedArchitectureAuthoring.IsRunning && Application.isBatchMode && Application.unityVersion == "6000.5.8f1"
                && !BuildPipeline.isBuildingPlayer && !EditorApplication.isCompiling && !EditorApplication.isUpdating
                && !EditorApplication.isPlayingOrWillChangePlaymode && !AssetDatabase.IsAssetImportWorkerProcess()
                && EditorUserBuildSettings.activeBuildTarget == BuildTarget.StandaloneWindows64, "idle owned Win64 batch required");
            LastSucceeded = false; _work = new Work(admissionPath, admissionSHA256, exitWhenDone);
            CurrentReportPath = _work.ReportPath;
            EditorApplication.update += Tick; AssemblyReloadEvents.beforeAssemblyReload += Abort;
            EditorApplication.quitting += Abort; EditorApplication.playModeStateChanged += Play;
        }
        static void Play(PlayModeStateChange state) { if (state == PlayModeStateChange.ExitingEditMode) Abort(); }
        static void Abort() { if (_work != null) Complete(new InvalidOperationException("owned derivation interrupted")); }
        static void Tick()
        {
            try { if (!_work.Step()) Complete(null); }
            catch (Exception error) { Complete(error); }
        }
        static void Complete(Exception error)
        {
            var work = _work; if (work == null) return; _work = null;
            EditorApplication.update -= Tick; AssemblyReloadEvents.beforeAssemblyReload -= Abort;
            EditorApplication.quitting -= Abort; EditorApplication.playModeStateChanged -= Play;
            try { work.Cleanup(); } catch (Exception cleanup) { error = error == null ? cleanup : new AggregateException(error, cleanup); }
            try { work.Finish(error); LastSucceeded = error == null; }
            catch (Exception reportError) { Debug.LogException(reportError); error = error == null ? reportError : new AggregateException(error, reportError); LastSucceeded = false; }
            finally { if (work.ExitWhenDone) EditorApplication.Exit(error == null ? 0 : 2); }
        }
        sealed class SourceIdentity
        {
            public string Zone, Path, Guid, LocalId, Name; public int Triangles, Parts; public long Raw;
        }
        static readonly SourceIdentity[] Selected = {
            new SourceIdentity { Zone="z_15_10", Path="Assets/Art/Kromka/WorldSectorSurfaces/z_15_10.asset", Guid="acf4fe1be6ebd234ba989ae2dacc9339", LocalId="5639995187936872970", Name="SectorArchitecture_SectorBridge_5_10", Triangles=1392552, Parts=170, Raw=41776560 },
            new SourceIdentity { Zone="z_10_07", Path="Assets/Art/Kromka/WorldSectorSurfaces/z_10_07.asset", Guid="cf29aaf903138884e9b02756d2f82f4a", LocalId="4525227063053564894", Name="SectorArchitecture_SectorBridge_139_11", Triangles=1153592, Parts=141, Raw=34607760 }
        };
        sealed class Pair
        {
            public JObject Row; public RoaWorldMapPreparedRenderCatalog.Chunk Spec; public string CandidatePath, CopyPath, MappingPath, CopyGuid, CopySHA, CopyMetaSHA;
            public bool CopyCreated;
            public Mesh Input; public RoaWorldMapFarArchitectureBaker.Result Result; public Matrix4x4 Frame;
            public string InputFingerprint; public long Raw; public JObject Attributes;
        }
        sealed class Work
        {
            readonly string _id = Guid.NewGuid().ToString("N"), _admissionPath, _admissionSHA, _producer;
            readonly Scene _active = SceneManager.GetActiveScene(); readonly Object[] _selection = Selection.objects;
            readonly List<(Scene scene, bool loaded, bool dirty)> _scenes = new List<(Scene, bool, bool)>();
            readonly Dictionary<string, string> _inputs = new Dictionary<string, string>(StringComparer.Ordinal);
            readonly Dictionary<string, string> _imports = new Dictionary<string, string>(StringComparer.Ordinal);
            readonly List<Object> _owned = new List<Object>(); readonly List<Pair> _batch = new List<Pair>();
            readonly Stack<IEnumerator> _stack = new Stack<IEnumerator>(); readonly JArray _results = new JArray();
            readonly double _deadline = EditorApplication.timeSinceStartup + 1500;
            readonly float _epsilon; readonly double _projectionFactor;
            JObject _admission, _child, _recipe; List<Pair> _pairs; string _nearRoot, _assetGuid, _recipePath;
            int _editing, _batches; bool _stopFailed, _cleanup, _budgetBlocked; long _raw;
            public readonly bool ExitWhenDone;
            public string AssetsRoot => Parent + "/" + _id;
            public string ReportPath => "Logs/game-quality-goal/retaining-far-derivation-" + _id + ".json";
            string ProofRoot => "Library/RetainingFarTrials/" + _id;
            public Work(string path, string sha, bool exit)
            {
                Need(path != null && path.StartsWith("Logs/game-quality-goal/", StringComparison.Ordinal) && !path.Contains("..")
                    && sha != null && System.Text.RegularExpressions.Regex.IsMatch(sha, "^[a-f0-9]{64}$"), "explicit safe prior admission path/SHA required");
                _admissionPath = path; _admissionSHA = sha; ExitWhenDone = exit;
                _producer = RoaWorldMapPreparedArchitectureAuthoring.RetainingFarNearProducer();
                double tangent = Math.Tan(20d * Math.PI / 180d);
                _projectionFactor = ViewportHeight / (2d * tangent) * (1d + tangent * MaximumAspect);
                double requested = ErrorPixels * MinimumDepth / (_projectionFactor + ErrorPixels);
                _epsilon = (float)requested; if (_epsilon > requested) _epsilon = BitConverter.Int32BitsToSingle(BitConverter.SingleToInt32Bits(_epsilon) - 1);
                Need(_epsilon > 0 && _projectionFactor * _epsilon / (MinimumDepth - _epsilon) <= ErrorPixels, "outward projection bound failed");
                for (int i = 0; i < SceneManager.sceneCount; i++) { var scene = SceneManager.GetSceneAt(i); _scenes.Add((scene, scene.isLoaded, scene.isDirty)); }
                _stack.Push(Execute());
            }
            public bool Step()
            {
                Need(EditorApplication.timeSinceStartup < _deadline && !EditorApplication.isPlayingOrWillChangePlaymode
                    && !BuildPipeline.isBuildingPlayer && _editing == 0, "owned deadline/state/import-pause violation");
                while (_stack.Count > 0)
                {
                    var current = _stack.Peek(); if (!current.MoveNext()) { _stack.Pop(); (current as IDisposable)?.Dispose(); continue; }
                    if (current.Current is IEnumerator nested) { _stack.Push(nested); continue; } return true;
                }
                return false;
            }
            void Pin(string path, string expected = null, string import = null)
            {
                Need(path != null && File.Exists(path), "missing pinned input: " + path); string actual = Hash(path);
                Need(expected == null || actual == expected, "input SHA changed: " + path);
                if (_inputs.TryGetValue(path, out var old)) Need(old == actual, "input rebound: " + path); else _inputs.Add(path, actual);
                if (import != null) { Need(AssetDatabase.GetAssetDependencyHash(path).ToString() == import, "input import changed: " + path); _imports[path] = import; }
            }
            void CheckInputs()
            {
                Need(RoaWorldMapPreparedArchitectureAuthoring.RetainingFarNearProducer() == _producer, "exact-near producer source changed");
                foreach (var pair in _inputs) Need(Hash(pair.Key) == pair.Value, "pinned input changed: " + pair.Key);
                foreach (var pair in _imports) Need(AssetDatabase.GetAssetDependencyHash(pair.Key).ToString() == pair.Value, "pinned import changed: " + pair.Key);
            }
            void BoundPin(string path, string expected, string import = null, bool requireImport = false)
            {
                Need(expected != null && System.Text.RegularExpressions.Regex.IsMatch(expected,"^[a-f0-9]{64}$"), "missing/malformed required receipt SHA: " + path);
                Need(!requireImport || import != null && System.Text.RegularExpressions.Regex.IsMatch(import,"^[a-f0-9]{32}$"), "missing/malformed required import identity: " + path);
                Pin(path,expected,import);
            }
            void PinDerivative(JToken row, string kind)
            {
                string path = (string)row[kind + "Path"];
                Need(path != null && path.StartsWith(_nearRoot + "/", StringComparison.Ordinal) && !path.Contains(".."), "foreign near derivative path");
                BoundPin(path, (string)row[kind + "SHA256"], (string)row[kind + "ImportHash"], true); BoundPin(path + ".meta", (string)row[kind + "MetaSHA256"]);
            }
            void Preflight()
            {
                Pin(ScriptPath); Pin(ScriptPath + ".meta"); BoundPin(_admissionPath, _admissionSHA);
                _admission = JObject.Parse(File.ReadAllText(_admissionPath));
                Need((string)_admission["status"] == "PASS_EXACT_NEAR_FOUNDATION_ADMISSION_ONLY" && (bool?)_admission["admitted"] == true
                    && (bool?)_admission["sourceProjectionVerified"] == true && (bool?)_admission["productionStripAllowed"] == false
                    && (int?)_admission["sourceMeshCount"] == 33 && (long?)_admission["sourceRawBytes"] == 218788420L, "prior complete projected near admission is required");
                string child = (string)_admission["childPath"];
                Need(child != null && child.StartsWith("Logs/game-quality-goal/", StringComparison.Ordinal) && !child.Contains(".."), "unsafe prior child report");
                BoundPin(child, (string)_admission["childSHA256"]); _child = JObject.Parse(File.ReadAllText(child));
                _nearRoot = (string)_child["assetsRoot"];
                Need(_nearRoot == "Assets/Art/Kromka/PreparedArchitecture/" + (string)_child["publicationId"]
                    && !_nearRoot.Contains("..") && (string)_child["producerFingerprint"] == _producer
                    && (string)_child["status"] == "PASS_EXACT_NEAR_FOUNDATION_ONLY"
                    && (bool?)_child["sourceBytesAndImportsUnchanged"] == true && (bool?)_child["originalEditorStateRestored"] == true
                    && (bool?)_child["losslessBundleBuildInvoked"] == false, "prior near authoring scope/source signature changed");
                _recipePath = (string)_admission["nearFoundationPath"];
                Need(_recipePath == _nearRoot + "/near-foundation.json", "near recipe root differs");
                BoundPin(_recipePath, (string)_admission["nearFoundationSHA256"]); _recipe = JObject.Parse(File.ReadAllText(_recipePath));
                Need((string)_recipe["schema"] == "roa.twoHeavyExactNearFoundation.v1"
                    && (string)_recipe["status"] == "EXACT_NEAR_OFFLINE_PROOF_ONLY_NOT_RUNTIME_CATALOG"
                    && (string)_recipe["producerFingerprint"] == _producer && (string)_recipe["target"] == EditorUserBuildSettings.activeBuildTarget.ToString()
                    && (bool?)_recipe["allExpandedRecordsAndFreshGuidDiskImportsVerified"] == true
                    && (bool?)_recipe["nativeRelativeTrsBoundsAndProbeContextVerified"] == true && (bool?)_recipe["productionStripAllowed"] == false,
                    "near recipe is stale, unproved or has a different target");
                foreach (var input in (JArray)_recipe["sourceInputs"]) BoundPin((string)input["path"], (string)input["sha256"]);
                var near = (JArray)_recipe["near"]; var sources = (JArray)_recipe["sourceRows"];
                Need(near != null && near.Count == (int?)_admission["nearPartitions"] && near.Count == (int?)_child["chunks"]
                    && near.Select(r => (string)r["key"]).Distinct(StringComparer.Ordinal).Count() == near.Count
                    && sources != null && sources.Count == 33 && sources.Sum(r => (long)r["rawBytes"]) == 218788420L, "complete near33 coverage changed");
                var materials = (JArray)_recipe["sharedMaterialDerivatives"]; Need(materials != null && materials.Count == 27, "complete27 near material closure required");
                foreach (var material in materials) { string path = (string)material["path"]; Need(path!=null && path.StartsWith(_nearRoot + "/", StringComparison.Ordinal) && !path.Contains(".."), "foreign material"); BoundPin(path, (string)material["sha256"], (string)material["importHash"], true); BoundPin(path + ".meta", (string)material["metaSHA256"]); }
                _pairs = new List<Pair>();
                foreach (var row in near)
                {
                    PinDerivative(row, "mesh"); PinDerivative(row, "prefab");
                    Need(materials.Any(m => (string)m["path"] == (string)row["materialPath"]), "unbound near material");
                    var spec = JsonUtility.FromJson<RoaWorldMapPreparedRenderCatalog.Chunk>(row["specificationWithoutTargetBundle"].ToString());
                    Need(spec != null && spec.Key != null && System.Text.RegularExpressions.Regex.IsMatch(spec.Key,"^c_[0-9]{6}$")
                        && spec.Key == (string)row["key"] && spec.Role == "Near" && spec.RawGeometryBytes > 0
                        && spec.RawGeometryBytes <= RoaWorldMapPreparedRenderCatalog.MaximumChunkRawBytes && spec.TriangleCount > 0 && spec.TriangleCount <= 8192, "invalid exact near partition");
                    var chosen = Selected.SingleOrDefault(s => s.Guid == spec.SourceGuid && s.LocalId == spec.SourceLocalId);
                    if (chosen == null) continue;
                    Need(spec.ZoneId == chosen.Zone && spec.SourcePath == chosen.Path && spec.SourceMeshName == chosen.Name && spec.SubMesh == 0, "selected retaining identity changed");
                    _pairs.Add(new Pair { Row = (JObject)row, Spec = spec });
                }
                foreach (var source in Selected)
                {
                    var row = sources.Single(s => (string)s["sourceGuid"] == source.Guid && (string)s["sourceLocalId"] == source.LocalId);
                    Need((string)row["zoneId"] == source.Zone && (string)row["mesh"] == source.Name && (string)row["sourcePath"] == source.Path
                        && (long)row["rawBytes"] == source.Raw && (int)row["chunks"] == source.Parts, "retaining source tuple changed");
                    int cursor = 0; var parts = _pairs.Where(p => p.Spec.SourceGuid == source.Guid).OrderBy(p => p.Spec.FirstTriangle).ToArray();
                    foreach (var part in parts) { Need(part.Spec.FirstTriangle == cursor && part.Spec.GeometryFingerprint == (string)row["geometryFingerprint"], "retaining partition hole/overlap/fingerprint changed"); cursor = checked(cursor + part.Spec.TriangleCount); }
                    Need(parts.Length == source.Parts && cursor == source.Triangles, "retaining complete triangle/part coverage changed");
                }
                Need(_pairs.Count == 311, "expected exactly311 retained near partitions");
                _pairs = _pairs.OrderBy(p => p.Spec.ZoneId, StringComparer.Ordinal).ThenBy(p => p.Spec.FirstTriangle).ToList(); CheckInputs();
            }
            static long Raw(Mesh mesh)
            {
                long bytes = 0; for (int stream = 0; stream < mesh.vertexBufferCount; stream++) bytes += (long)mesh.vertexCount * mesh.GetVertexBufferStride(stream);
                using var lease = MeshUtility.AcquireReadOnlyMeshData(mesh); return checked(bytes + lease[0].GetIndexData<byte>().Length);
            }
            static JArray MatrixBits(Matrix4x4 matrix) => new JArray(Enumerable.Range(0, 16).Select(i => BitConverter.SingleToInt32Bits(matrix[i])));
            static bool Exact(float a, float b) => BitConverter.SingleToInt32Bits(a)==BitConverter.SingleToInt32Bits(b);
            static bool Exact(Vector3 a, Vector3 b) => Exact(a.x,b.x) && Exact(a.y,b.y) && Exact(a.z,b.z);
            static bool Exact(Quaternion a, Quaternion b) => Exact(a.x,b.x) && Exact(a.y,b.y) && Exact(a.z,b.z) && Exact(a.w,b.w);
            void LoadPart(Pair pair)
            {
                var prefab = AssetDatabase.LoadAssetAtPath<GameObject>((string)pair.Row["prefabPath"]);
                Need(prefab != null && !EditorUtility.IsDirty(prefab), "missing/dirty retained prefab");
                var filters = prefab.GetComponentsInChildren<MeshFilter>(true); var renderers = prefab.GetComponentsInChildren<MeshRenderer>(true);
                Need(filters.Length == 1 && renderers.Length == 1 && filters[0].gameObject == renderers[0].gameObject,
                    "retained prefab no longer has one render leaf");
                var leaf = filters[0].transform; var nodes = prefab.GetComponentsInChildren<Transform>(true);
                Need(nodes.Length >= 2 && nodes.Length <= 64 && Exact(prefab.transform.localPosition, Vector3.zero)
                    && Exact(prefab.transform.localRotation, Quaternion.identity) && Exact(prefab.transform.localScale, Vector3.one), "retained root frame changed");
                foreach (var node in nodes)
                {
                    var components = node.GetComponents<Component>();
                    Need(node.childCount == (node == leaf ? 0 : 1)
                        && components.Length == (node == leaf ? 3 : 1)
                        && components.All(c => c is Transform || node == leaf && (c is MeshFilter || c is MeshRenderer)), "retained render hierarchy has extra behavior/branches");
                }
                pair.Input = filters[0].sharedMesh;
                Need(pair.Input != null && pair.Input == AssetDatabase.LoadAssetAtPath<Mesh>((string)pair.Row["meshPath"])
                    && !pair.Input.isReadable && !EditorUtility.IsDirty(pair.Input) && pair.Input.subMeshCount == 1
                    && pair.Input.GetSubMesh(0).topology == MeshTopology.Triangles
                    && pair.Input.GetSubMesh(0).indexCount == checked(pair.Spec.TriangleCount * 3)
                    && Raw(pair.Input) == pair.Spec.RawGeometryBytes, "retained exact part shape/raw changed");
                var renderer = renderers[0];
                Need(renderer.sharedMaterials.Length == 1 && renderer.sharedMaterial != null
                    && AssetDatabase.GetAssetPath(renderer.sharedMaterial) == (string)pair.Row["materialPath"]
                    && !renderer.HasPropertyBlock() && renderer.additionalVertexStreams == null, "retained material/render context changed");
                pair.Frame = RoaWorldMapPreparedArchitectureAuthoring.RelativeMapFrame(leaf, prefab.transform);
                pair.InputFingerprint = RoaWorldMapWebGlSceneBudget.ExactGeometryFingerprint(pair.Input);
            }
            RoaWorldMapFarArchitectureBaker.Options Options() => new RoaWorldMapFarArchitectureBaker.Options {
                MaximumMapDeviation = _epsilon, MinimumFacingCosine = .995f, MaximumRepairPasses = 12,
                MaximumOutputRawBytes = RoaWorldMapPreparedRenderCatalog.MaximumChunkRawBytes,
                VisualTrialNormalUv0Deviation = true, VisualTrialMergeNearbyComponents = true };
            JObject NormalObservation(Pair pair)
            {
                // The existing certificate's zero/tiny-normal diagnostic uses Vector3 approximate equality.
                // Preserve that field, but independently report robust double-angle observations here; no visual acceptance follows.
                var attrs = pair.Input.GetVertexAttributes();
                Need(attrs.Length == 2 && attrs.Any(a => a.attribute == VertexAttribute.Position && a.format == VertexAttributeFormat.Float32 && a.dimension == 3)
                    && attrs.Any(a => a.attribute == VertexAttribute.Normal && a.format == VertexAttributeFormat.Float32 && a.dimension == 3), "retaining attributes changed from position/normal-only");
                using var lease = MeshUtility.AcquireReadOnlyMeshData(pair.Input);
                using var normals = new NativeArray<Vector3>(pair.Input.vertexCount, Allocator.Temp); lease[0].GetNormals(normals);
                double maximum = 0; int changed = 0, zeroChanges = 0;
                for (int i = 0; i < normals.Length; i++)
                {
                    Vector3 a = normals[i], b = normals[pair.Result.RepresentativeForSource[i]];
                    bool same = a.x == b.x && a.y == b.y && a.z == b.z;
                    if (same) continue; changed++;
                    double aa = (double)a.x*a.x + (double)a.y*a.y + (double)a.z*a.z, bb = (double)b.x*b.x + (double)b.y*b.y + (double)b.z*b.z;
                    double angle;
                    if (aa == 0 || bb == 0) { angle = 180; zeroChanges++; }
                    else { double dot = (double)a.x*b.x + (double)a.y*b.y + (double)a.z*b.z; angle = Math.Acos(Math.Max(-1, Math.Min(1, dot/Math.Sqrt(aa*bb)))) * 180d / Math.PI; }
                    Need(!double.IsNaN(angle) && !double.IsInfinity(angle), "independent normal observation nonfinite"); maximum = Math.Max(maximum, angle);
                }
                return new JObject { ["maximumNormalAngleDegreesDouble"] = maximum, ["changedNormalMappings"] = changed,
                    ["zeroToNonzeroNormalMappings"] = zeroChanges, ["uv0Present"] = false,
                    ["gpuNormalizedNormalOrMaterialPixelsVerified"] = false, ["visualAcceptance"] = false };
            }
            void Derive(Pair pair)
            {
                LoadPart(pair); var clock = System.Diagnostics.Stopwatch.StartNew();
                pair.Result = RoaWorldMapFarArchitectureBaker.Bake(pair.Input, pair.Frame, Options()); _owned.Add(pair.Result.Mesh);
                var proof = pair.Result.Certificate;
                Need(proof.ExactProtectedBoundaries && proof.CompleteSurfaceCertificate && proof.BidirectionalContinuousDistanceCertified
                    && proof.SourceUnchanged && proof.VisualTrialMergeNearbyComponents && proof.VisualTrialNormalUv0Deviation
                    && !proof.ExactNonPositionRecords && !proof.VisualAttributesAccepted
                    && proof.MaximumMapDeviation <= _epsilon && proof.MinimumFacingCosine >= .995f, "far certificate escaped visual-trial geometry contract");
                pair.Raw = proof.OutputRawBytes; Need(pair.Raw == Raw(pair.Result.Mesh), "far raw count changed");
                pair.Attributes = NormalObservation(pair);
                pair.CandidatePath = AssetsRoot + "/Meshes/" + pair.Spec.Key + ".asset";
                pair.CopyPath = AssetsRoot + "/Fresh/" + pair.Spec.Key + ".asset";
                pair.MappingPath = ProofRoot + "/" + pair.Spec.Key + ".mapping.bin";
                using (var writer = new BinaryWriter(File.Open(pair.MappingPath, FileMode.CreateNew), new UTF8Encoding(false)))
                {
                    writer.Write(0x52464131); writer.Write(pair.Result.SourceVertexForOutput.Length);
                    foreach (int value in pair.Result.SourceVertexForOutput) writer.Write(value);
                    writer.Write(pair.Result.RepresentativeForSource.Length); foreach (int value in pair.Result.RepresentativeForSource) writer.Write(value);
                }
                pair.Attributes["bakeSeconds"] = clock.Elapsed.TotalSeconds;
                pair.Attributes["bakeRepairedVertices"] = proof.RepairedVertices; pair.Attributes["bakeRepairPasses"] = proof.RepairPasses;
            }
            void ImportBatch(Action action)
            {
                Need(_editing == 0 && !_stopFailed, "import pause already owned/failed"); AssetDatabase.StartAssetEditing(); _editing = 1;
                try { action(); }
                finally { try { AssetDatabase.StopAssetEditing(); } catch { _stopFailed = true; throw; } finally { _editing = 0; } }
                _batches++;
            }
            void SaveAndVerifyBatch()
            {
                Need(_batch.Count > 0 && _batch.Count <= 8 && _batch.Sum(p => p.Raw) <= 16L*1024*1024, "bounded import batch exceeded");
                try
                {
                    ImportBatch(() => {
                        foreach (var pair in _batch)
                        {
                            pair.Result.Mesh.name = "RetainingFarTrial_" + pair.Spec.Key;
                            pair.Result.Mesh.UploadMeshData(true); Need(!pair.Result.Mesh.isReadable, "candidate retained CPU readability");
                            AssetDatabase.CreateAsset(pair.Result.Mesh, pair.CandidatePath); AssetDatabase.SaveAssetIfDirty(pair.Result.Mesh); _owned.Remove(pair.Result.Mesh);
                            Need(!File.Exists(pair.CopyPath) && !File.Exists(pair.CopyPath + ".meta"), "fresh-GUID path already exists");
                            using (var source = File.OpenRead(pair.CandidatePath))
                            using (var destination = new FileStream(pair.CopyPath,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                            { pair.CopyCreated = true; source.CopyTo(destination); }
                            AssetDatabase.ImportAsset(pair.CopyPath, ImportAssetOptions.ForceSynchronousImport);
                        }
                    });
                }
                finally
                {
                    // Also runs after a mid-batch CreateAsset/copy/import failure, after the owned import pause stopped.
                    foreach (var pair in _batch) CaptureFreshIdentity(pair);
                }
                try
                {
                    foreach (var pair in _batch)
                    {
                        Mesh fresh = AssetDatabase.LoadAssetAtPath<Mesh>(pair.CopyPath), saved = AssetDatabase.LoadAssetAtPath<Mesh>(pair.CandidatePath);
                        Need(fresh != null && saved != null && fresh != saved && !fresh.isReadable && !saved.isReadable
                            && Hash(pair.CopyPath) == Hash(pair.CandidatePath)
                            && AssetDatabase.AssetPathToGUID(pair.CopyPath) != AssetDatabase.AssetPathToGUID(pair.CandidatePath), "independent candidate import failed");
                        // Re-read persisted provenance too, rather than reusing the constructor's arrays.
                        int[] output, mapped;
                        using (var reader = new BinaryReader(File.OpenRead(pair.MappingPath)))
                        {
                            Need(reader.ReadInt32() == 0x52464131, "mapping magic changed"); int count = reader.ReadInt32();
                            Need(count == fresh.vertexCount, "mapping output length changed"); output = new int[count]; for (int i=0;i<count;i++) output[i]=reader.ReadInt32();
                            count = reader.ReadInt32(); Need(count == pair.Input.vertexCount, "mapping source length changed"); mapped = new int[count]; for (int i=0;i<count;i++) mapped[i]=reader.ReadInt32();
                            Need(reader.BaseStream.Position == reader.BaseStream.Length, "mapping has trailing bytes");
                        }
                        var certificate = RoaWorldMapFarArchitectureBaker.Verify(pair.Input, pair.Frame, Options(),
                            new RoaWorldMapFarArchitectureBaker.Result { Mesh=fresh, SourceVertexForOutput=output, RepresentativeForSource=mapped });
                        Need(certificate.OutputRawBytes == pair.Raw && certificate.ExactProtectedBoundaries && certificate.CompleteSurfaceCertificate
                            && certificate.BidirectionalContinuousDistanceCertified && certificate.SourceUnchanged
                            && RoaWorldMapWebGlSceneBudget.ExactGeometryFingerprint(pair.Input) == pair.InputFingerprint, "fresh certificate/input fingerprint changed");
                        _raw = checked(_raw + pair.Raw);
                        _results.Add(new JObject { ["nearKey"]=pair.Spec.Key, ["zoneId"]=pair.Spec.ZoneId,
                            ["sourceGuid"]=pair.Spec.SourceGuid, ["sourceLocalId"]=pair.Spec.SourceLocalId,
                            ["firstTriangle"]=pair.Spec.FirstTriangle, ["triangleCount"]=pair.Spec.TriangleCount,
                            ["nearMeshPath"]=pair.Row["meshPath"].DeepClone(), ["nearPrefabPath"]=pair.Row["prefabPath"].DeepClone(),
                            ["sourcePartGeometryFingerprint"]=pair.InputFingerprint, ["localToMapColumnMajorBits"]=MatrixBits(pair.Frame),
                            ["farMeshPath"]=pair.CandidatePath, ["farSHA256"]=Hash(pair.CandidatePath), ["farMetaSHA256"]=Hash(pair.CandidatePath+".meta"),
                            ["farImportHash"]=AssetDatabase.GetAssetDependencyHash(pair.CandidatePath).ToString(),
                            ["provenancePath"]=pair.MappingPath, ["provenanceSHA256"]=Hash(pair.MappingPath),
                            ["freshGuidIndependentCertificate"]=true, ["certificate"]=JObject.FromObject(certificate),
                            ["visualAttributeObservation"]=pair.Attributes, ["rawBytes"]=pair.Raw,
                            ["maxProjectedPerAxisErrorPixels"]= _projectionFactor*certificate.MaximumMapDeviation/(MinimumDepth-certificate.MaximumMapDeviation) });
                    }
                }
                finally
                {
                    ImportBatch(() => { foreach (var pair in _batch) DeleteFresh(pair); });
                    foreach (var pair in _batch) { pair.Result.SourceVertexForOutput=null; pair.Result.RepresentativeForSource=null; pair.Result=null; pair.Input=null; }
                    _batch.Clear();
                }
            }
            IEnumerator Execute()
            {
                Preflight(); Need(!Directory.Exists(AssetsRoot) && !Directory.Exists(ProofRoot), "owned derivative output must be fresh");
                Folder(AssetsRoot); _assetGuid=AssetDatabase.AssetPathToGUID(AssetsRoot);
                Folder(AssetsRoot+"/Meshes"); Folder(AssetsRoot+"/Fresh"); Directory.CreateDirectory(ProofRoot); Progress(); yield return null;
                foreach (var pair in _pairs)
                {
                    _batch.Add(pair); Derive(pair);
                    if (_batch.Count == 8) { SaveAndVerifyBatch(); Progress(); yield return null; }
                    // A whole-pilot16MiB raw bound is already impossible once this subset alone exceeds it.
                    if (_raw + _batch.Sum(p=>p.Raw) > WholePilotRawCap) { if (_batch.Count>0) SaveAndVerifyBatch(); _budgetBlocked=true; break; }
                }
                if (_batch.Count>0) SaveAndVerifyBatch();
                Need(_budgetBlocked || _results.Count==311, "selected source coverage incomplete"); CheckInputs(); Progress();
            }
            static void Folder(string path)
            {
                if (AssetDatabase.IsValidFolder(path)) return; Folder(Path.GetDirectoryName(path).Replace('\\','/'));
                Need(!string.IsNullOrEmpty(AssetDatabase.CreateFolder(Path.GetDirectoryName(path).Replace('\\','/'),Path.GetFileName(path))), "owned output folder create failed");
            }
            void Progress() => File.WriteAllText(ReportPath+".progress.json", new JObject { ["schema"]="roa.retainingFarProgress.v1", ["utc"]=DateTime.UtcNow.ToString("O"), ["completedParts"]=_results.Count, ["expectedParts"]=311, ["rawBytes"]=_raw, ["assetsRoot"]=AssetsRoot }.ToString()+"\n");
            void DeleteFresh(Pair pair)
            {
                if (pair.CopyPath==null || !File.Exists(pair.CopyPath)) return;
                Need(_assetGuid!=null && AssetDatabase.AssetPathToGUID(AssetsRoot)==_assetGuid
                    && pair.CopyCreated && pair.CopySHA!=null && Hash(pair.CopyPath)==pair.CopySHA,
                    "owned fresh validation identity changed; preserve it instead of deleting");
                string meta=pair.CopyPath+".meta", nativeGuid=AssetDatabase.AssetPathToGUID(pair.CopyPath);
                if (pair.CopyMetaSHA!=null)
                    Need(File.Exists(meta) && Hash(meta)==pair.CopyMetaSHA && (string.IsNullOrEmpty(nativeGuid) || nativeGuid==pair.CopyGuid), "owned fresh meta/GUID changed");
                else Need(!File.Exists(meta) && string.IsNullOrEmpty(nativeGuid), "previously unimported fresh copy acquired an unknown identity");
                if (!string.IsNullOrEmpty(nativeGuid)) Need(AssetDatabase.DeleteAsset(pair.CopyPath), "fresh validation asset deletion failed");
                else { File.Delete(pair.CopyPath); if (pair.CopyMetaSHA!=null) File.Delete(meta); }
            }
            void CaptureFreshIdentity(Pair pair)
            {
                if (!pair.CopyCreated || !File.Exists(pair.CopyPath)) return;
                pair.CopySHA=Hash(pair.CopyPath); string meta=pair.CopyPath+".meta";
                if (!File.Exists(meta)) return;
                pair.CopyMetaSHA=Hash(meta);
                var matches=System.Text.RegularExpressions.Regex.Matches(File.ReadAllText(meta),"^guid: ([a-f0-9]{32})\\r?$",System.Text.RegularExpressions.RegexOptions.Multiline);
                Need(matches.Count==1,"owned imported fresh meta has no unique GUID"); pair.CopyGuid=matches[0].Groups[1].Value;
                string nativeGuid=AssetDatabase.AssetPathToGUID(pair.CopyPath);
                Need(string.IsNullOrEmpty(nativeGuid) || nativeGuid==pair.CopyGuid,"fresh native/serialized identity differs");
            }
            public void Cleanup()
            {
                while (_stack.Count>0) (_stack.Pop() as IDisposable)?.Dispose();
                Need(_editing==0 && !_stopFailed, "owned import pause did not drain");
                foreach (var obj in _owned) if (obj!=null && !EditorUtility.IsPersistent(obj)) Object.DestroyImmediate(obj); _owned.Clear();
                foreach (var pair in _pairs ?? new List<Pair>()) DeleteFresh(pair);
                Need(!Directory.Exists(AssetsRoot) || AssetDatabase.AssetPathToGUID(AssetsRoot)==_assetGuid, "owned output identity changed");
                foreach (var old in _scenes) Need(old.scene.IsValid() && old.scene.isLoaded==old.loaded && old.scene.isDirty==old.dirty, "foreign scene state changed");
                Need(SceneManager.sceneCount==_scenes.Count && (!_active.IsValid() || SceneManager.GetActiveScene()==_active), "foreign scene/active state changed");
                Selection.objects=_selection; Need(Selection.objects.SequenceEqual(_selection), "foreign selection did not restore");
                CheckInputs(); _cleanup=true;
            }
            public void Finish(Exception error)
            {
                var report = new JObject { ["schema"]="roa.retainingFarDerivation.v1",
                    ["status"]=error!=null ? "FAIL" : _budgetBlocked ? "FAR_RAW_BUDGET_BLOCKED" : "PASS_RETAINING_FAR_DERIVATION_ONLY",
                    ["completedUtc"]=DateTime.UtcNow.ToString("O"), ["admissionPath"]=_admissionPath, ["admissionSHA256"]=_admissionSHA,
                    ["nearRecipePath"]=_recipePath, ["nearRecipeSHA256"]=_recipePath!=null && File.Exists(_recipePath) ? Hash(_recipePath) : null,
                    ["exactNearProducerFingerprint"]=_producer, ["scriptSHA256"]=File.Exists(ScriptPath)?Hash(ScriptPath):null,
                    ["assetsRoot"]=AssetsRoot, ["assetsRootGuid"]=_assetGuid, ["proofRoot"]=ProofRoot,
                    ["completedParts"]=_results.Count, ["expectedParts"]=311, ["selectedOriginalRawBytes"]=76384320L,
                    ["selectedOriginalTriangles"]=2546144, ["completeSelectedCoverage"]=_results.Count==311,
                    ["farRawBytes"]=_raw, ["wholePilotRawCapBytes"]=WholePilotRawCap, ["wholePilotRawBudgetAlreadyBlocked"]=_budgetBlocked,
                    ["maximumViewportHeightPixels"]=ViewportHeight, ["maximumAspect"]=MaximumAspect, ["sourceVerticalFovDegrees"]=40,
                    ["minimumCameraDepthMapUnits"]=MinimumDepth, ["maximumRequestedMapDeviation"]=_epsilon,
                    ["maximumPerAxisErrorPixels"]=ErrorPixels, ["pixelMetric"]="L-infinity, not radialEuclidean",
                    ["projectionAssumptions"]="Each source point is in the source camera frustum atZ>=8 canonical map units; verticalFOV40,aspect<=2.4,height<=2160. Runtime admission is NOT implemented by this derivation.",
                    ["parts"]=_results, ["cleanupVerified"]=_cleanup, ["sourceAndRetainedNearInputsUnchanged"]=_cleanup,
                    ["importBatches"]=_batches, ["importPauseDepth"]=_editing, ["stopFailed"]=_stopFailed,
                    ["canonicalSceneOpenedOrSaved"]=false, ["nearRebakeExecuted"]=false, ["bundleBuildExecuted"]=false,
                    ["productionStripAllowed"]=false, ["farReady"]=false, ["wholeMapAccepted"]=false, ["actualPixelsAccepted"]=false,
                    ["reservationPolicyChanged"]=false, ["runtime96MiBCapChanged"]=false, ["GPUAllocatorOrMapFPSMeasured"]=false,
                    ["limitations"]=new JArray("Retaining subset311 only, not all33 sources/full197; other far geometry still required.",
                        "Retained source-part seams/facing/topology and bidirectional continuous displacement are certified; visual normal mappings may vary and require actual100% A/B critic images.",
                        "Raw geometry does not prove shared/native/pending ownership under96MiB. WebGL format storage observations do not lower cache reservations automatically."),
                    ["error"]=error?.ToString() };
                Need(!File.Exists(ReportPath), "historical output report already exists"); Directory.CreateDirectory(Path.GetDirectoryName(ReportPath));
                File.WriteAllText(ReportPath,report.ToString()+"\n",new UTF8Encoding(false));
            }
        }
    }
}
#endif
