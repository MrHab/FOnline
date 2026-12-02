using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Kromka;
using UnityEngine;

namespace RealmOfAshes.World
{
    /// <summary>String metadata only: loading the catalog never loads source meshes or index assets.</summary>
    public static class RoaWorldMapHeightCatalog
    {
        public const int SchemaVersion = 1;
        public const string ResourceKey = "RealmOfAshes/WorldMapHeightCatalog";
        public const string CatalogAssetPath = "Assets/Resources/RealmOfAshes/WorldMapHeightCatalog.json";
        public const string IndexAssetFolder = "Assets/Resources/RealmOfAshes/WorldMapHeightIndices/";
        public const string IndexResourcePrefix = "RealmOfAshes/WorldMapHeightIndices/";
        public const string DesktopRole = "desktop", MobileRole = "mobile";

        [Serializable]
        public sealed class Document
        {
            public int SchemaVersion = RoaWorldMapHeightCatalog.SchemaVersion;
            public int FormatVersion = RoaWorldMapMeshHeightIndex.FormatVersion;
            public string ScenePath, SourceSceneFingerprint, ProducerFingerprint;
            public Entry[] Entries;
        }
        [Serializable]
        public sealed class Entry
        {
            public string Context, MeshName, SourceGuid, SourcePath, SourceDependencyHash, GeometryFingerprint, ResourceKey;
            public long SourceLocalId, IndexBytes;
            public int VertexCount, IndexCount, PositionStream, PositionOffset, PositionStride, IndexFormat;
            public float[] Bounds;
            public int[] SubMeshes;
        }

        public sealed class Binding
        {
            internal readonly Mesh Source;
            internal readonly Entry Metadata;
            internal bool Failed;
            public string FailureReason { get; internal set; }
            public string Context => Metadata.Context;
            public string IndexResourceKey => Metadata.ResourceKey;
            public bool Matches(Mesh source) => !Failed && source != null && ReferenceEquals(Source, source);
            internal Binding(Mesh source, Entry entry) { Source = source; Metadata = entry; }
        }

        static Dictionary<string, Entry> _entries;
        static bool _loadAttempted;
        static string _sourceSceneFingerprint;
        public static string SourceSceneFingerprint { get { EnsureLoaded(); return _sourceSceneFingerprint; } }
        public static string LastIssue { get; private set; }
        public static int MissingBindingCount { get; private set; }
        public static int EntryCount => _entries == null ? 0 : _entries.Count;
        public static int Revision { get; private set; }
        public static long LoadedCatalogBytes { get; private set; }
        public static double CatalogLoadMilliseconds { get; private set; }

        static string FloatKey(float value) => unchecked((uint)BitConverter.SingleToInt32Bits(value)).ToString("x8", CultureInfo.InvariantCulture);
        public static string SectorContext(string name, Vector2 minimum, Vector2 maximum, string role) =>
            "sector/" + name + "/" + FloatKey(minimum.x) + FloatKey(minimum.y) + FloatKey(maximum.x) + FloatKey(maximum.y) + "/" + role;
        public static string ExteriorContext(string name, string role) => "exterior/" + name + "/" + role;
        public static string CoverRole(int slot) => "cover:" + slot.ToString(CultureInfo.InvariantCulture);
        public static string IndexResourceKey(string guid, long id) => IndexResourcePrefix + guid + "_" + id.ToString(CultureInfo.InvariantCulture);

        static bool Hash(string value, int length)
        {
            if (value == null || value.Length != length) return false;
            foreach (char c in value) if (!(c >= '0' && c <= '9') && !(c >= 'a' && c <= 'f')) return false;
            return true;
        }

        public static Document Parse(string json)
        {
            var document = JsonUtility.FromJson<Document>(json);
            Validate(document); return document;
        }
        public static string Serialize(Document document)
        {
            Validate(document);
            document.Entries = document.Entries.OrderBy(entry => entry.Context, StringComparer.Ordinal).ToArray();
            return JsonUtility.ToJson(document, true) + "\n";
        }
        public static void Validate(Document document)
        {
            if (document == null || document.SchemaVersion != SchemaVersion || document.FormatVersion != RoaWorldMapMeshHeightIndex.FormatVersion
                || document.ScenePath != KromkaLocationSceneCatalog.WorldMapScenePath || !Hash(document.SourceSceneFingerprint, 64)
                || !Hash(document.ProducerFingerprint, 64)
                || document.Entries == null || document.Entries.Length == 0)
                throw new InvalidOperationException("Unsupported or empty world-map height catalog.");
            var contexts = new HashSet<string>(StringComparer.Ordinal);
            var resources = new Dictionary<string, Entry>(StringComparer.Ordinal);
            foreach (var entry in document.Entries)
            {
                if (entry == null || string.IsNullOrEmpty(entry.Context) || !contexts.Add(entry.Context) || string.IsNullOrEmpty(entry.MeshName)
                    || !Hash(entry.SourceGuid, 32) || string.IsNullOrEmpty(entry.SourcePath) || !entry.SourcePath.StartsWith("Assets/", StringComparison.Ordinal)
                    || !Hash(entry.SourceDependencyHash, 32)
                    || !Hash(entry.GeometryFingerprint, 64) || entry.ResourceKey != IndexResourceKey(entry.SourceGuid, entry.SourceLocalId)
                    || entry.IndexBytes <= 0 || entry.IndexBytes > RoaWorldMapMeshHeightIndex.MaximumIndexBytes
                    || entry.VertexCount < 0 || entry.IndexCount < 0 || entry.IndexCount % 3 != 0
                    || entry.IndexFormat != (int)UnityEngine.Rendering.IndexFormat.UInt16 && entry.IndexFormat != (int)UnityEngine.Rendering.IndexFormat.UInt32
                    || entry.PositionStream < 0 || entry.PositionOffset < 0 || entry.PositionOffset % 4 != 0
                    || entry.PositionStride <= 0 || entry.PositionStride % 4 != 0 || entry.PositionOffset + 12 > entry.PositionStride
                    || entry.Bounds == null || entry.Bounds.Length != 6 || entry.SubMeshes == null || entry.SubMeshes.Length % 6 != 0)
                    throw new InvalidOperationException("Invalid or ambiguous world-map height catalog entry.");
                foreach (float value in entry.Bounds) if (!RoaWorldMapMeshHeightIndex.Finite(value)) throw new InvalidOperationException("Nonfinite height catalog bounds.");
                if (entry.Bounds[3] < 0 || entry.Bounds[4] < 0 || entry.Bounds[5] < 0) throw new InvalidOperationException("Negative height catalog extent.");
                if (entry.IndexBytes + (long)entry.SubMeshes.Length * 4 + 512 > RoaWorldMapHeightCache.BudgetBytes)
                    throw new InvalidOperationException("Published height index cannot fit the shared reader budget.");
                long indices = 0;
                for (int at = 0; at < entry.SubMeshes.Length; at += 6)
                {
                    if (entry.SubMeshes[at] < 0 || entry.SubMeshes[at + 1] < 0 || entry.SubMeshes[at + 1] % 3 != 0
                        || entry.SubMeshes[at + 2] < 0 || entry.SubMeshes[at + 3] < 0 || entry.SubMeshes[at + 4] < 0
                        || (long)entry.SubMeshes[at + 3] + entry.SubMeshes[at + 4] > entry.VertexCount || entry.SubMeshes[at + 5] != indices / 3)
                        throw new InvalidOperationException("Invalid height catalog submesh metadata.");
                    indices += entry.SubMeshes[at + 1];
                }
                if (indices != entry.IndexCount) throw new InvalidOperationException("Height catalog index counts disagree.");
                if (resources.TryGetValue(entry.ResourceKey, out var previous)
                    && (previous.SourceGuid != entry.SourceGuid || previous.SourceLocalId != entry.SourceLocalId
                        || previous.GeometryFingerprint != entry.GeometryFingerprint || previous.IndexBytes != entry.IndexBytes))
                    throw new InvalidOperationException("One height resource resolves to inconsistent source geometry.");
                resources[entry.ResourceKey] = entry;
            }
        }

        public static Entry DescribeEntry(Mesh mesh, string context, string guid, long localId, string path, string fingerprint, string resourceKey, long indexBytes)
        {
            var layout = RoaWorldMapMeshHeightIndex.Describe(mesh);
            Vector3 c = layout.Bounds.center, e = layout.Bounds.extents;
            var subMeshes = new int[layout.SubMeshes.Length * 6];
            for (int i = 0; i < layout.SubMeshes.Length; i++)
            {
                var sub = layout.SubMeshes[i]; int at = i * 6;
                subMeshes[at] = sub.IndexStart; subMeshes[at + 1] = sub.IndexCount; subMeshes[at + 2] = sub.BaseVertex;
                subMeshes[at + 3] = sub.FirstVertex; subMeshes[at + 4] = sub.VertexCount; subMeshes[at + 5] = sub.TriangleStart;
            }
            var entry = new Entry { Context = context, MeshName = mesh.name, SourceGuid = guid, SourceLocalId = localId, SourcePath = path,
                SourceDependencyHash = new string('0', 32),
                GeometryFingerprint = fingerprint, ResourceKey = resourceKey, IndexBytes = indexBytes,
                VertexCount = layout.VertexCount, IndexCount = layout.IndexCount, PositionStream = layout.PositionStream,
                PositionOffset = layout.PositionOffset, PositionStride = layout.PositionStride, IndexFormat = (int)layout.IndexFormat,
                Bounds = new[] { c.x, c.y, c.z, e.x, e.y, e.z }, SubMeshes = subMeshes };
#if UNITY_EDITOR
            if (!string.IsNullOrEmpty(UnityEditor.AssetDatabase.AssetPathToGUID(path)))
                entry.SourceDependencyHash = UnityEditor.AssetDatabase.GetAssetDependencyHash(path).ToString();
#endif
            return entry;
        }

        static bool LayoutMatches(Mesh mesh, Entry entry)
        {
            var actual = DescribeEntry(mesh, entry.Context, entry.SourceGuid, entry.SourceLocalId, entry.SourcePath,
                entry.GeometryFingerprint, entry.ResourceKey, entry.IndexBytes);
            if (actual.MeshName != entry.MeshName || actual.VertexCount != entry.VertexCount || actual.IndexCount != entry.IndexCount
                || actual.PositionStream != entry.PositionStream || actual.PositionOffset != entry.PositionOffset
                || actual.PositionStride != entry.PositionStride || actual.IndexFormat != entry.IndexFormat
                || actual.SubMeshes.Length != entry.SubMeshes.Length) return false;
            for (int i = 0; i < 6; i++) if (BitConverter.SingleToInt32Bits(actual.Bounds[i]) != BitConverter.SingleToInt32Bits(entry.Bounds[i])) return false;
            for (int i = 0; i < actual.SubMeshes.Length; i++) if (actual.SubMeshes[i] != entry.SubMeshes[i]) return false;
            return true;
        }

        static void EnsureLoaded()
        {
            if (_loadAttempted) return;
            _loadAttempted = true; long started = System.Diagnostics.Stopwatch.GetTimestamp(); TextAsset asset = null;
            try
            {
                asset = Resources.Load<TextAsset>(ResourceKey);
                if (asset == null) { LastIssue = "World-map height catalog is not published; using protected legacy sampling."; return; }
                LoadedCatalogBytes = asset.GetData<byte>().Length;
                Install(Parse(asset.text));
            }
            catch (Exception error) when (!(error is OutOfMemoryException)) { LastIssue = error.Message; }
            finally
            {
                CatalogLoadMilliseconds = (System.Diagnostics.Stopwatch.GetTimestamp() - started) * (1000.0 / System.Diagnostics.Stopwatch.Frequency);
                if (asset != null) Resources.UnloadAsset(asset);
            }
        }
        static void Install(Document document)
        {
            Validate(document); _entries = new Dictionary<string, Entry>(StringComparer.Ordinal);
            foreach (var entry in document.Entries) _entries.Add(entry.Context, entry);
            _sourceSceneFingerprint = document.SourceSceneFingerprint;
            Revision++;
        }
        /// <summary>Identity metadata only; this does not authorize a readable-mesh reader or acquire MeshData.</summary>
        public static bool TryGetMetadata(string context, out Entry entry)
        {
            EnsureLoaded(); entry = null;
            return context != null && _entries != null && _entries.TryGetValue(context, out entry);
        }
        public static void Reload()
        {
            RoaWorldMapHeightCache.Clear(); _entries = null; _sourceSceneFingerprint = null; _loadAttempted = false; Revision++; LastIssue = null;
        }

        /// <summary>Call once while capturing the component's original saved references, before any replacement.</summary>
        public static Binding Bind(MonoBehaviour owner, Mesh originalSource, string context)
        {
            if (owner == null || originalSource == null || owner.gameObject.scene.path != KromkaLocationSceneCatalog.WorldMapScenePath) return null;
#if UNITY_EDITOR
            if (!UnityEditor.AssetDatabase.Contains(originalSource) || UnityEditor.EditorUtility.IsDirty(originalSource)) return null;
#endif
            var binding = BindSource(originalSource, context);
#if UNITY_EDITOR
            if (binding != null && (!UnityEditor.AssetDatabase.TryGetGUIDAndLocalFileIdentifier(originalSource, out string guid, out long id)
                || guid != binding.Metadata.SourceGuid || id != binding.Metadata.SourceLocalId
                || UnityEditor.AssetDatabase.GetAssetPath(originalSource) != binding.Metadata.SourcePath
                || UnityEditor.AssetDatabase.GetAssetDependencyHash(binding.Metadata.SourcePath).ToString() != binding.Metadata.SourceDependencyHash))
            { LastIssue = "Saved source identity changed: " + context; return null; }
#endif
            return binding;
        }
        static Binding BindSource(Mesh source, string context)
        {
            EnsureLoaded();
            if (_entries == null || !_entries.TryGetValue(context, out var entry))
            { MissingBindingCount++; LastIssue = "Missing saved height binding: " + context; return null; }
            try
            {
                if (!LayoutMatches(source, entry)) { LastIssue = "Saved height binding layout changed: " + context; return null; }
                return new Binding(source, entry);
            }
            catch (Exception error) when (!(error is OutOfMemoryException)) { LastIssue = error.Message; return null; }
        }

#if UNITY_EDITOR
        static IDictionary<string, TextAsset> _probeAssets;
        internal static bool TryProbeAsset(string key, out TextAsset asset)
        { asset = null; if (_probeAssets == null) return false; _probeAssets.TryGetValue(key, out asset); return true; }
        public static Binding BindForProbe(Mesh source, string context)
        {
            if (Application.isPlaying || _probeAssets == null) throw new InvalidOperationException("An Edit-mode catalog probe scope is required.");
            return BindSource(source, context);
        }
        public static Binding BindSavedForProbe(Mesh source, string context)
        {
            if (Application.isPlaying || source == null || !UnityEditor.AssetDatabase.Contains(source))
                throw new InvalidOperationException("Published binding probe requires an actual saved source in Edit mode.");
            var binding = BindSource(source, context);
            if (binding == null || !UnityEditor.AssetDatabase.TryGetGUIDAndLocalFileIdentifier(source, out string guid, out long id)
                || guid != binding.Metadata.SourceGuid || id != binding.Metadata.SourceLocalId
                || UnityEditor.AssetDatabase.GetAssetPath(source) != binding.Metadata.SourcePath
                || UnityEditor.EditorUtility.IsDirty(source)
                || UnityEditor.AssetDatabase.GetAssetDependencyHash(binding.Metadata.SourcePath).ToString() != binding.Metadata.SourceDependencyHash)
                throw new InvalidOperationException("Published binding does not match the actual saved source.");
            return binding;
        }
        public static IDisposable InstallForProbe(Document document, IDictionary<string, TextAsset> assets)
        {
            if (Application.isPlaying || assets == null || _probeAssets != null) throw new InvalidOperationException("Catalog probe requires an exclusive Edit-mode scope.");
            var scope = new ProbeScope(_entries, _loadAttempted, LastIssue, MissingBindingCount);
            Install(document); _loadAttempted = true; _probeAssets = assets; return scope;
        }
        sealed class ProbeScope : IDisposable
        {
            readonly Dictionary<string, Entry> _previous; readonly bool _attempted; readonly string _issue; readonly int _missing;
            readonly string _sourceFingerprint = _sourceSceneFingerprint;
            bool _disposed;
            public ProbeScope(Dictionary<string, Entry> previous, bool attempted, string issue, int missing)
            { _previous = previous; _attempted = attempted; _issue = issue; _missing = missing; }
            public void Dispose()
            {
                if (_disposed) return; _disposed = true; RoaWorldMapHeightCache.Clear();
                _entries = _previous; _sourceSceneFingerprint = _sourceFingerprint; _loadAttempted = _attempted; LastIssue = _issue; MissingBindingCount = _missing; _probeAssets = null; Revision++;
            }
        }
#endif
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void Reset()
        {
            _entries = null; _sourceSceneFingerprint = null; _loadAttempted = false; LastIssue = null; MissingBindingCount = 0; Revision++;
            LoadedCatalogBytes = 0; CatalogLoadMilliseconds = 0;
#if UNITY_EDITOR
            _probeAssets = null;
#endif
        }
    }
}
