#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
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
    /// <summary>Two-sector opt-in export. It does not bake terrain, overwrite authored scenes, or wire production.</summary>
    public static class RoaWorldMapNativeSliceAuthoring
    {
        static readonly string[] Zones = { "z_15_10", "z_10_07" };
        static Job _job;
        static void Need(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
        static string FileHash(string path)
        { using var sha = SHA256.Create(); using var stream = File.OpenRead(path); return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "").ToLowerInvariant(); }
        static string Hash(string value)
        { using var sha = SHA256.Create(); return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(value))).Replace("-", "").ToLowerInvariant(); }
        static string PhysicalPath(string path)
        {
            if (!path.StartsWith("Packages/", StringComparison.Ordinal)) return path;
            var package = UnityEditor.PackageManager.PackageInfo.FindForAssetPath(path);
            Need(package != null && path.StartsWith(package.assetPath + "/", StringComparison.Ordinal), "Cannot resolve shader package source.");
            return Path.Combine(package.resolvedPath, path.Substring(package.assetPath.Length + 1));
        }
        static string Producer() => Hash(string.Join("\n", new[] { "Assets/Scripts/Game/RoaWorldMapNativeSlice.cs",
            "Assets/Scripts/Game/RoaWorldMapPackedHeightIndex.cs", "Assets/Editor/RoaWorldMapPackedHeightIndexBaker.cs",
            "Assets/Editor/RoaWorldMapExactRenderChunkBaker.cs", "Assets/Editor/RoaWorldMapNativeSliceAuthoring.cs" }
            .Select(path => path + ":" + FileHash(path))));
        [MenuItem("Realm of Ashes/Native two-heavy slice/Export exact mobile chunks and dependency-free base (active target)")]
        public static void Export()
        {
            Need(_job == null && !EditorApplication.isPlayingOrWillChangePlaymode, "Native slice export requires idle Edit mode.");
            RoaWorldMapHeightCatalogAuthoring.ValidatePlayInputs(); _job = new Job();
            EditorApplication.update += Tick; AssemblyReloadEvents.beforeAssemblyReload += Abort; EditorApplication.quitting += Abort;
            EditorApplication.playModeStateChanged += Play;
        }
        static void Tick()
        {
            Job job = _job; if (job == null) return;
            EditorApplication.QueuePlayerLoopUpdate();
            try { job.Progress(); if (!job.Step()) { Finish(); Debug.Log("[NATIVE TWO-HEAVY] EXPORT PASS; not runtime/visual acceptance: " + job.Report); } }
            catch (Exception error) { job.Fail(error); Finish(); Debug.LogException(error); }
        }
        static void Finish()
        {
            EditorApplication.update -= Tick; AssemblyReloadEvents.beforeAssemblyReload -= Abort; EditorApplication.quitting -= Abort;
            EditorApplication.playModeStateChanged -= Play;
            var job = _job; _job = null; job?.Dispose();
        }
        static void Abort() { _job?.Fail(new OperationCanceledException("Native slice export interrupted.")); Finish(); }
        static void Play(PlayModeStateChange state) { if (state == PlayModeStateChange.ExitingEditMode) Abort(); }
        static void Folder(string path)
        {
            if (AssetDatabase.IsValidFolder(path)) return;
            string parent = Path.GetDirectoryName(path).Replace('\\', '/'); Folder(parent); AssetDatabase.CreateFolder(parent, Path.GetFileName(path));
        }
        sealed class SavedChunk
        {
            public Mesh Source; public int Sub, First, Count; public string MeshPath, PrefabPath;
            public long Bytes; public RoaWorldMapNativeSlice.Chunk Specification;
        }
        sealed class Job : IDisposable
        {
            readonly string _run = DateTime.UtcNow.ToString("yyyyMMdd_HHmmss_fffffff") + "_" + Guid.NewGuid().ToString("N");
            readonly string _producer = Producer(), _sceneHash = FileHash(KromkaLocationSceneCatalog.WorldMapScenePath);
            readonly Stack<IEnumerator> _stack = new Stack<IEnumerator>();
            readonly Dictionary<Mesh, List<RoaWorldMapExactRenderChunkBaker.Chunk>> _partitions = new Dictionary<Mesh, List<RoaWorldMapExactRenderChunkBaker.Chunk>>();
            readonly Dictionary<Mesh, string> _meshPaths = new Dictionary<Mesh, string>();
            readonly Dictionary<Material, Material> _materials = new Dictionary<Material, Material>();
            readonly List<string> _materialPaths = new List<string>();
            readonly List<SavedChunk> _chunks = new List<SavedChunk>();
            readonly Dictionary<string, string> _sourceFiles = new Dictionary<string, string>(StringComparer.Ordinal);
            readonly Dictionary<string, string> _dependencies = new Dictionary<string, string>(StringComparer.Ordinal);
            readonly List<Object> _transient = new List<Object>();
            readonly Scene _previous = SceneManager.GetActiveScene(); readonly Object[] _selection = Selection.objects;
            readonly List<(Scene scene, bool dirty)> _previousScenes = new List<(Scene, bool)>();
            readonly BuildTarget _target = EditorUserBuildSettings.activeBuildTarget;
            string _phase = "created"; double _lastProgress;
            Scene _preview, _base, _working; bool _success;
            readonly double _deadline = EditorApplication.timeSinceStartup + 1800;
            public string AssetsRoot => "Assets/Art/Kromka/NativeMapSlice/" + _run;
            public string Output => "Library/NativeTwoHeavySlice/" + _run + "/bundles/" + _target;
            public string Report => "Library/NativeTwoHeavySlice/" + _run + "/report.json";
            public Job()
            {
                for (int i = 0; i < SceneManager.sceneCount; i++) { var scene = SceneManager.GetSceneAt(i); _previousScenes.Add((scene, scene.isDirty)); }
                _stack.Push(Run());
            }
            public bool Step()
            {
                Need(!EditorApplication.isPlayingOrWillChangePlaymode, "Native slice export cannot run during Play preparation.");
                Need(EditorApplication.timeSinceStartup < _deadline, "Native two-heavy export exceeded its 30-minute offline deadline.");
                while (_stack.Count > 0)
                {
                    var current = _stack.Peek();
                    if (!current.MoveNext()) { _stack.Pop(); (current as IDisposable)?.Dispose(); continue; }
                    if (current.Current is IEnumerator nested) { _stack.Push(nested); continue; }
                    return true;
                }
                return false;
            }
            public void Progress(bool force = false)
            {
                if (!force && EditorApplication.timeSinceStartup - _lastProgress < 2) return;
                _lastProgress = EditorApplication.timeSinceStartup;
                Directory.CreateDirectory(Path.GetDirectoryName(Report));
                File.WriteAllText(Path.GetDirectoryName(Report) + "/progress.json", new JObject { ["phase"] = _phase,
                    ["chunks"] = _chunks.Count, ["meshes"] = _meshPaths.Count, ["target"] = _target.ToString(),
                    ["iterator"] = _stack.Count == 0 ? "complete" : _stack.Peek().GetType().Name,
                    ["utc"] = DateTime.UtcNow.ToString("o") }.ToString() + "\n");
            }
            Material Material(Material source)
            {
                Need(source != null, "A native render leaf has no material.");
                Need(AssetDatabase.Contains(source) && !EditorUtility.IsDirty(source), "A native render material has unsaved or transient state.");
                if (_materials.TryGetValue(source, out var existing)) return existing;
                RememberSource(AssetDatabase.GetAssetPath(source));
                string shaderPath = AssetDatabase.GetAssetPath(source.shader);
                Need(!string.IsNullOrEmpty(shaderPath), "A native material uses an untraceable shader.");
                // Vertex/primitive IDs change when a mesh is partitioned. Such
                // shader semantics require their own proof and are rejected here.
                foreach (string dependency in AssetDatabase.GetDependencies(shaderPath, true))
                    if ((dependency.EndsWith(".shader", StringComparison.OrdinalIgnoreCase)
                        || dependency.EndsWith(".hlsl", StringComparison.OrdinalIgnoreCase) || dependency.EndsWith(".cginc", StringComparison.OrdinalIgnoreCase)))
                        Need(File.Exists(PhysicalPath(dependency)) && !Regex.IsMatch(File.ReadAllText(PhysicalPath(dependency)), @"\bSV_(?:VertexID|PrimitiveID)\b", RegexOptions.IgnoreCase),
                            "Native slicing cannot prove vertex/primitive-ID shader semantics: " + dependency);
                var clone = new Material(source) { name = source.name + "_native_slice" };
                string path = AssetsRoot + "/Shared/material_" + _materials.Count.ToString("D4") + ".mat";
                AssetDatabase.CreateAsset(clone, path); _materials.Add(source, clone); _materialPaths.Add(path); return clone;
            }
            string SaveMesh(RoaWorldMapExactRenderChunkBaker.Chunk part)
            {
                if (_meshPaths.TryGetValue(part.Mesh, out string path)) return path;
                path = AssetsRoot + "/Meshes/mesh_" + _meshPaths.Count.ToString("D5") + ".asset";
                // The saved exact picker has its own binary. Render leaves need
                // no readable CPU vertex copy at runtime.
                part.Mesh.UploadMeshData(true); AssetDatabase.CreateAsset(part.Mesh, path); AssetDatabase.SaveAssetIfDirty(part.Mesh);
                _meshPaths.Add(part.Mesh, path); return path;
            }
            static Transform CloneChain(Transform leaf, Transform mapRoot, Transform target)
            {
                var chain = new Stack<Transform>(); var at = leaf;
                while (at != null && at != mapRoot) { chain.Push(at); at = at.parent; }
                Need(at == mapRoot, "Native render source is outside the canonical map root.");
                while (chain.Count > 0)
                {
                    var source = chain.Pop(); var copy = new GameObject(source.name); copy.layer = source.gameObject.layer;
                    copy.transform.SetParent(target, false); copy.transform.localPosition = source.localPosition;
                    copy.transform.localRotation = source.localRotation; copy.transform.localScale = source.localScale;
                    copy.SetActive(source.gameObject.activeSelf); target = copy.transform;
                }
                return target;
            }
            IEnumerator ExportZone(RoaWorldMapSectorAppearance appearance, Transform mapRoot, RoaWorldMapNativeSlice.Manifest manifest, List<RoaWorldMapNativeSlice.Zone> zones)
            {
                string id = Zones.Single(value => appearance.name == value + "_LocalAppearance");
                Need(appearance.MobileGround != null && appearance.MobileDetail != null
                    && (appearance.SurfaceCovers == null || appearance.SurfaceCovers.All(mesh => mesh == null)),
                    "This initial two-heavy slice requires one exact ground and no unexported picking cover.");
                appearance.SetMobile(true);
                string context = RoaWorldMapHeightCatalog.SectorContext(appearance.name, appearance.MapMin, appearance.MapMax, RoaWorldMapHeightCatalog.MobileRole);
                var document = RoaWorldMapHeightCatalog.Parse(File.ReadAllText(RoaWorldMapHeightCatalog.CatalogAssetPath));
                var entry = document.Entries.Single(value => value.Context == context);
                RememberSource(entry.SourcePath);
                _phase = "packing-exact-picker-" + id; Progress(true);
                var v4 = AssetDatabase.LoadAssetAtPath<TextAsset>("Assets/Resources/" + entry.ResourceKey + ".bytes");
                var packed = RoaWorldMapPackedHeightIndexBaker.Bake(appearance.MobileGround, v4, entry.GeometryFingerprint);
                string packedPath = AssetsRoot + "/Picking/" + id + ".bytes";
                File.WriteAllBytes(packedPath, packed.Bytes); AssetDatabase.ImportAsset(packedPath, ImportAssetOptions.ForceSynchronousImport);
                var packedAsset = AssetDatabase.LoadAssetAtPath<TextAsset>(packedPath);
                long retainedBytes;
                using (var reader = RoaWorldMapPackedHeightIndex.Open(packedAsset, entry.GeometryFingerprint))
                { Need(reader.PayloadFingerprint == packed.PayloadFingerprint, "Saved packed source identity changed."); retainedBytes = reader.EstimatedStorageBytes; }
                zones.Add(new RoaWorldMapNativeSlice.Zone { Id = id, Minimum = appearance.MapMin, Maximum = appearance.MapMax,
                    LocalY = appearance.transform.localPosition.y, ScaleY = appearance.transform.localScale.y,
                    PackedAsset = packedPath.ToLowerInvariant(), GeometryFingerprint = entry.GeometryFingerprint, PayloadFingerprint = packed.PayloadFingerprint, RetainedBytes = retainedBytes,
                    Picking = new RoaWorldMapNativeSlice.Bundle { File = "p_" + id + ".bundle" } });
                packed = null; yield return null;
                Need(appearance.MobileDetail.GetComponentsInChildren<Renderer>(true).All(renderer => renderer is MeshRenderer),
                    "Non-static render leaves require a separate native-slice contract.");
                foreach (var renderer in appearance.MobileDetail.GetComponentsInChildren<MeshRenderer>(true))
                {
                    var filter = renderer.GetComponent<MeshFilter>();
                    Need(filter != null && filter.sharedMesh != null && renderer.additionalVertexStreams == null && !renderer.HasPropertyBlock()
                        && renderer.probeAnchor == null && renderer.lightProbeProxyVolumeOverride == null
                        && (renderer.lightmapIndex < 0 || renderer.lightmapIndex >= 65534)
                        && renderer.GetComponentInParent<LODGroup>() == null,
                        "Native render leaf has unsupported streams, property overrides, lightmap/probe or LOD dependencies: " + renderer.name);
                    Mesh source = filter.sharedMesh; string sourcePath = AssetDatabase.GetAssetPath(source); Need(!string.IsNullOrEmpty(sourcePath), "Transient native render source."); RememberSource(sourcePath);
                    Need(AssetDatabase.Contains(source) && !EditorUtility.IsDirty(source), "A native render mesh has unsaved state.");
                    if (!_partitions.TryGetValue(source, out var parts))
                    { _phase = "partitioning-render-mesh-" + id + ":" + source.name; Progress(true); parts = RoaWorldMapExactRenderChunkBaker.Bake(source); _partitions.Add(source, parts); }
                    Material[] slots = renderer.sharedMaterials;
                    Need(slots.Length == source.subMeshCount, "Native initial slice requires one material pass per saved submesh.");
                    foreach (var part in parts)
                    {
                        Material original = slots[Math.Min(part.SubMesh, slots.Length - 1)];
                        Need(original != null && (original.renderQueue <= 2500 || parts.Count(value => value.SubMesh == part.SubMesh) == 1),
                            "Transparent source cannot be split without a separate sorting proof.");
                        string meshPath = SaveMesh(part); Material material = Material(original);
                        int ordinal = _chunks.Count; string prefabPath = AssetsRoot + "/Chunks/chunk_" + ordinal.ToString("D5") + ".prefab";
                        var root = new GameObject("ExactNativeChunk_" + ordinal); _transient.Add(root);
                        var target = CloneChain(filter.transform, mapRoot, root.transform);
                        target.gameObject.AddComponent<MeshFilter>().sharedMesh = part.Mesh;
                        var copy = target.gameObject.AddComponent<MeshRenderer>(); EditorUtility.CopySerialized(renderer, copy); copy.sharedMaterials = new[] { material };
                        PrefabUtility.SaveAsPrefabAsset(root, prefabPath); Object.DestroyImmediate(root); _transient.Remove(root);
                        var specification = new RoaWorldMapNativeSlice.Chunk { Zone = id, Prefab = prefabPath.ToLowerInvariant(), RawBytes = part.RawBytes,
                            Bundle = new RoaWorldMapNativeSlice.Bundle { File = "c_" + ordinal.ToString("D5") + ".bundle" } };
                        _chunks.Add(new SavedChunk { Source = source, Sub = part.SubMesh, First = part.FirstTriangle, Count = part.TriangleCount,
                            MeshPath = meshPath, PrefabPath = prefabPath, Bytes = part.RawBytes, Specification = specification });
                        yield return null;
                    }
                }
            }
            void RememberSource(string path)
            {
                if (_sourceFiles.ContainsKey(path)) return;
                Need(!EditorUtility.IsDirty(AssetDatabase.LoadMainAssetAtPath(path)), "A native source has unsaved changes.");
                _sourceFiles.Add(path, FileHash(path)); if (File.Exists(path + ".meta")) _sourceFiles.Add(path + ".meta", FileHash(path + ".meta"));
                _dependencies[path] = AssetDatabase.GetAssetDependencyHash(path).ToString();
            }
            IEnumerator Run()
            {
                Need(!AssetDatabase.IsValidFolder(AssetsRoot), "Native slice output must be a new owned folder.");
                foreach (string suffix in new[] { "", "/Meshes", "/Chunks", "/Shared", "/Picking", "/Validation" }) Folder(AssetsRoot + suffix);
                // Preview scenes cannot become active. Put transient prefab
                // construction into an owned ordinary additive scene instead of
                // creating/destroying objects in the user's active scene.
                _working = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive);
                if (SceneManager.GetActiveScene() != _working) SceneManager.SetActiveScene(_working);
                Need(_working.IsValid() && _working.isLoaded && SceneManager.GetActiveScene() == _working,
                    "Could not activate the owned native export working scene.");
                _phase = "opening-saved-map"; Progress(true);
                _preview = EditorSceneManager.OpenPreviewScene(KromkaLocationSceneCatalog.WorldMapScenePath);
                var map = _preview.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<RoaUnityGlobalMapScene>(true)).Single();
                Need(map.transform.parent == null, "Native slice requires the canonical map root frame.");
                var manifest = new RoaWorldMapNativeSlice.Manifest { Target = _target.ToString(), SourceSceneFingerprint = _sceneHash,
                    ProducerFingerprint = _producer, Shared = new RoaWorldMapNativeSlice.Bundle { File = "shared.bundle" } };
                var zones = new List<RoaWorldMapNativeSlice.Zone>();
                var appearances = map.SectorAppearances;
                foreach (string id in Zones) yield return ExportZone(appearances.Single(value => value != null && value.name == id + "_LocalAppearance"), map.transform, manifest, zones);
                manifest.Zones = zones.ToArray(); manifest.Chunks = _chunks.Select(value => value.Specification).ToArray();
                string[] originals = Zones.Select(id => "Assets/Art/Kromka/WorldSectorSurfaces/" + id + ".asset").ToArray();
                var validated = new HashSet<string>(StringComparer.Ordinal);
                _phase = "independent-disk-import-exactness"; Progress(true);
                foreach (var chunk in _chunks)
                {
                    Need(!AssetDatabase.GetDependencies(chunk.PrefabPath, true).Intersect(originals).Any(), "Native chunk still depends on an original heavy container.");
                    if (validated.Add(chunk.MeshPath))
                    {
                        // Import a byte-identical disk copy under a new GUID. This
                        // cannot return the cached source Mesh and does not unload
                        // assets referenced by the just-saved chunk prefabs.
                        string copyPath = AssetsRoot + "/Validation/mesh_" + validated.Count.ToString("D5") + ".asset";
                        File.Copy(chunk.MeshPath, copyPath, false); AssetDatabase.ImportAsset(copyPath, ImportAssetOptions.ForceSynchronousImport);
                        try
                        {
                            var reloaded = AssetDatabase.LoadAssetAtPath<Mesh>(copyPath);
                            Need(reloaded != null && !reloaded.isReadable && reloaded != AssetDatabase.LoadAssetAtPath<Mesh>(chunk.MeshPath)
                                && FileHash(copyPath) == FileHash(chunk.MeshPath), "Independent saved render import changed or retained a CPU copy.");
                            RoaWorldMapExactRenderChunkBaker.VerifyExpanded(chunk.Source, reloaded, chunk.Sub, chunk.First, chunk.Count);
                        }
                        finally { AssetDatabase.DeleteAsset(copyPath); }
                    }
                    yield return null;
                }
                AssetDatabase.DeleteAsset(AssetsRoot + "/Validation");
                var builds = new List<AssetBundleBuild> { new AssetBundleBuild { assetBundleName = manifest.Shared.File, assetNames = _materialPaths.ToArray() } };
                builds.AddRange(_chunks.Select(chunk => new AssetBundleBuild { assetBundleName = chunk.Specification.Bundle.File, assetNames = new[] { chunk.PrefabPath } }));
                builds.AddRange(zones.Select(zone => new AssetBundleBuild { assetBundleName = zone.Picking.File, assetNames = new[] { AssetsRoot + "/Picking/" + zone.Id + ".bytes" } }));
                Directory.CreateDirectory(Output);
                _phase = "building-target-bundles"; Progress(true);
                var bundles = BuildPipeline.BuildAssetBundles(Output, builds.ToArray(), BuildAssetBundleOptions.ChunkBasedCompression | BuildAssetBundleOptions.StrictMode, _target);
                Need(bundles != null, "Native slice bundle build failed.");
                foreach (var spec in new[] { manifest.Shared }.Concat(zones.Select(zone => zone.Picking)).Concat(manifest.Chunks.Select(chunk => chunk.Bundle)))
                { Need(BuildPipeline.GetCRCForAssetBundle(Output + "/" + spec.File, out uint crc), "Native bundle CRC missing."); spec.Crc = crc; }
                string manifestPath = AssetsRoot + "/manifest.json";
                File.WriteAllText(manifestPath, JsonUtility.ToJson(manifest, true) + "\n", new UTF8Encoding(false)); AssetDatabase.ImportAsset(manifestPath, ImportAssetOptions.ForceSynchronousImport);
                var asset = AssetDatabase.LoadAssetAtPath<TextAsset>(manifestPath); RoaWorldMapNativeSlice.Parse(asset);
                _base = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive);
                _phase = "base-dependency-closure"; Progress(true);
                if (SceneManager.GetActiveScene() != _base) SceneManager.SetActiveScene(_base);
                Need(_base.IsValid() && _base.isLoaded && SceneManager.GetActiveScene() == _base, "Could not activate owned native base scene.");
                var host = new GameObject("Owned native two-sector base"); var loader = host.AddComponent<RoaWorldMapNativeSlice>(); loader.ManifestAsset = asset;
                host.transform.localPosition = map.transform.localPosition; host.transform.localRotation = map.transform.localRotation; host.transform.localScale = map.transform.localScale;
                string basePath = AssetsRoot + "/NativeSliceBase.unity"; Need(EditorSceneManager.SaveScene(_base, basePath), "Could not save the owned derivative base scene.");
                string[] dependencies = AssetDatabase.GetDependencies(basePath, true);
                Need(!dependencies.Intersect(originals).Any() && !dependencies.Any(path => path.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase)
                    || path.StartsWith(AssetsRoot + "/Meshes/", StringComparison.Ordinal) || path.StartsWith(AssetsRoot + "/Shared/", StringComparison.Ordinal)
                    || path.StartsWith(AssetsRoot + "/Picking/", StringComparison.Ordinal)), "Initial native base has early heavy/chunk dependencies.");
                Need(host.GetComponentsInChildren<Renderer>(true).Length == 0 && host.GetComponentsInChildren<Collider>(true).Length == 0,
                    "Initial native base retained render/physics sources.");
                Need(FileHash(KromkaLocationSceneCatalog.WorldMapScenePath) == _sceneHash && Producer() == _producer,
                    "Native source scene or producer changed during export.");
                foreach (var before in _sourceFiles) Need(FileHash(before.Key) == before.Value, "An authored native source changed: " + before.Key);
                foreach (var before in _dependencies) Need(AssetDatabase.GetAssetDependencyHash(before.Key).ToString() == before.Value,
                    "A native source dependency/import state changed: " + before.Key);
                _success = true; Directory.CreateDirectory(Path.GetDirectoryName(Report));
                _phase = "offline-export-complete"; Progress(true);
                File.WriteAllText(Report, new JObject { ["status"] = "PASS", ["scope"] = "Offline exact two-sector export only",
                    ["sourceSceneSaved"] = false, ["baseScene"] = basePath, ["manifest"] = manifestPath, ["bundleRoot"] = Output,
                    ["renderChunks"] = _chunks.Count, ["maxRawChunkBytes"] = _chunks.Max(chunk => chunk.Bytes), ["expandedTriangleAllStreamBytesExact"] = true,
                    ["independentDiskCopyImportAllStreamBytesExact"] = true,
                    ["initialOriginalContainerDependencies"] = 0, ["initialChunkDependencies"] = 0, ["initialRenderers"] = 0,
                    ["baseDependencies"] = new JArray(dependencies), ["sourceSceneAndFilesUnchanged"] = true,
                    ["runtimeLoadOrVisualAcceptance"] = false, ["nativeMemorySavingsMeasured"] = false,
                    ["warning"] = "Empty initial base is a measurement fixture. Do not replace the game map until exact detail availability/proxy policy, native counters and independent visual acceptance pass." }.ToString() + "\n", new UTF8Encoding(false));
            }
            public void Fail(Exception error)
            { Directory.CreateDirectory(Path.GetDirectoryName(Report)); File.WriteAllText(Report, new JObject { ["status"] = "FAIL", ["error"] = error.ToString(), ["assetsRoot"] = AssetsRoot }.ToString() + "\n"); }
            public void Dispose()
            {
                while (_stack.Count > 0) { try { (_stack.Pop() as IDisposable)?.Dispose(); } catch { } }
                try
                {
                    foreach (var item in _transient) if (item != null) Object.DestroyImmediate(item);
                    if (_previous.IsValid() && _previous.isLoaded && SceneManager.GetActiveScene() != _previous) SceneManager.SetActiveScene(_previous);
                    if (_base.IsValid() && _base.isLoaded) EditorSceneManager.CloseScene(_base, true);
                    if (_working.IsValid() && _working.isLoaded) EditorSceneManager.CloseScene(_working, true);
                    if (_preview.IsValid()) EditorSceneManager.ClosePreviewScene(_preview);
                    foreach (var partition in _partitions.Values) foreach (var chunk in partition)
                        if (chunk.Mesh != null && !AssetDatabase.Contains(chunk.Mesh)) Object.DestroyImmediate(chunk.Mesh);
                    if (!_success && AssetDatabase.IsValidFolder(AssetsRoot))
                    {
                        string full = Path.GetFullPath(AssetsRoot), parent = Path.GetFullPath("Assets/Art/Kromka/NativeMapSlice") + Path.DirectorySeparatorChar;
                        Need(full.StartsWith(parent, StringComparison.OrdinalIgnoreCase), "Refusing cleanup outside the owned native-slice root."); AssetDatabase.DeleteAsset(AssetsRoot);
                    }
                }
                finally
                {
                    Selection.objects = _selection;
                    foreach (var before in _previousScenes) Need(before.scene.IsValid() && before.scene.isLoaded && before.scene.isDirty == before.dirty,
                        "Native slice export did not preserve existing scene/dirty state.");
                    Need(!_previous.IsValid() || SceneManager.GetActiveScene() == _previous, "Native slice export did not restore the active scene.");
                    RoaWorldMapHeightCache.Clear();
                }
            }
        }
    }
}
#endif
