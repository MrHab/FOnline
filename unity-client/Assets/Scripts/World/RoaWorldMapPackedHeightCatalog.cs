using System;
using System.Collections.Generic;
using System.Linq;
using Kromka;
using UnityEngine;

namespace RealmOfAshes.World
{
    /// <summary>String-only publication for exact picking without retaining the render mesh's CPU buffers.</summary>
    public static class RoaWorldMapPackedHeightCatalog
    {
        public const string ResourceKey = "RealmOfAshes/WorldMapPackedHeightCatalog";
        public const string CatalogAssetPath = "Assets/Resources/RealmOfAshes/WorldMapPackedHeightCatalog.json";
        public const string BundleFolder = "KromkaPackedMapHeights";
        [Serializable] public sealed class Document
        {
            public int Version = 1;
            public string Target, SourceSceneFingerprint, HeightCatalogSHA256, ProducerFingerprint;
            public Entry[] Entries;
        }
        [Serializable] public sealed class Entry
        {
            public string Context, GeometryFingerprint, PayloadFingerprint, BundleFile, AssetName;
            public uint Crc;
            public long IndexBytes;
            public float[] Bounds;
            public int VertexCount, TriangleCount, SubMeshCount;
            public long ReservationBytes => checked(IndexBytes + SubMeshCount * 24L + 512);
            public UnityEngine.Bounds SourceBounds => new UnityEngine.Bounds
            {
                center = new Vector3(Bounds[0], Bounds[1], Bounds[2]),
                extents = new Vector3(Bounds[3], Bounds[4], Bounds[5])
            };
        }
        static Dictionary<string, Entry> _entries;
        static bool _attempted;
        static string _target;
        static string _sourceSceneFingerprint;
#if UNITY_EDITOR
        static bool _probeInstalled;
#endif
        public static string LastIssue { get; private set; }
        public static int Revision { get; private set; }
        public static string SourceSceneFingerprint { get { EnsureLoaded(); return _sourceSceneFingerprint; } }
        public static int Count => _entries?.Count ?? 0;

        static bool Hash(string value)
        {
            if (value == null || value.Length != 64) return false;
            foreach (char c in value) if (!(c >= '0' && c <= '9') && !(c >= 'a' && c <= 'f')) return false;
            return true;
        }
        static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
        public static void Validate(Document document)
        {
            if (document == null || document.Version != 1 || document.Entries == null
                || document.Entries.Length == 0 || document.Entries.Length > 512
                || !Hash(document.SourceSceneFingerprint) || !Hash(document.HeightCatalogSHA256)
                || !Hash(document.ProducerFingerprint)
                || document.Target != "WebGL" && document.Target != "StandaloneWindows64"
                && document.Target != "StandaloneOSX" && document.Target != "StandaloneLinux64")
                throw new InvalidOperationException("Unsupported packed world-map height publication.");
            ValidateEntries(document.Entries);
            long bytes = 0;
            foreach (var entry in document.Entries) bytes = checked(bytes + entry.ReservationBytes);
            if (document.Entries.Length > RoaWorldMapPackedHeightCache.ResidentMaximumEntries
                || bytes > RoaWorldMapPackedHeightCache.ResidentBudgetBytes)
                throw new InvalidOperationException("Complete packed height publication exceeds the fixed resident policy.");
        }
        public static void ValidateEntries(Entry[] entries)
        {
            if (entries == null || entries.Length == 0 || entries.Length > 512)
                throw new InvalidOperationException("Missing or oversized packed world-map height entries.");
            var contexts = new HashSet<string>(StringComparer.Ordinal);
            var files = new HashSet<string>(StringComparer.Ordinal);
            foreach (Entry entry in entries)
            {
                if (entry == null || string.IsNullOrEmpty(entry.Context) || entry.Context.Length > 512 || !contexts.Add(entry.Context)
                    || !Hash(entry.GeometryFingerprint) || !Hash(entry.PayloadFingerprint)
                    || entry.VertexCount < 3 || entry.TriangleCount < 1 || entry.SubMeshCount < 1 || entry.SubMeshCount > 65536
                    || entry.IndexBytes < 160 || entry.IndexBytes % 4 != 0
                    || entry.ReservationBytes > RoaWorldMapHeightCache.BudgetBytes
                    || entry.Bounds == null || entry.Bounds.Length != 6)
                    throw new InvalidOperationException("Invalid packed world-map height metadata.");
                for (int i = 0; i < 6; i++)
                    if (!Finite(entry.Bounds[i]) || i >= 3 && entry.Bounds[i] < 0)
                        throw new InvalidOperationException("Invalid packed world-map height bounds.");
                if (string.IsNullOrEmpty(entry.BundleFile) || entry.BundleFile.Length > 192 || entry.BundleFile.Contains("..")
                    || entry.BundleFile.IndexOfAny(new[] { '/', '\\', ':', '?', '#' }) >= 0
                    || !files.Add(entry.BundleFile)
                    || string.IsNullOrEmpty(entry.AssetName) || entry.AssetName.Length > 512
                    || !entry.AssetName.StartsWith("assets/art/kromka/packedmapheights/", StringComparison.Ordinal)
                    || !entry.AssetName.EndsWith(".bytes", StringComparison.Ordinal)
                    || entry.AssetName.Contains("..") || entry.AssetName.IndexOfAny(new[] { '\\', ':', '?', '#' }) >= 0)
                    throw new InvalidOperationException("Invalid packed world-map height bundle identity.");
            }
        }
        public static Document Parse(string json)
        {
            if (string.IsNullOrEmpty(json) || json.Length > 1024 * 1024)
                throw new InvalidOperationException("Missing or oversized packed height catalog.");
            var document = JsonUtility.FromJson<Document>(json); Validate(document); return document;
        }
        public static string RuntimeTarget
        {
            get
            {
                switch (Application.platform)
                {
                    case RuntimePlatform.WebGLPlayer: return "WebGL";
                    case RuntimePlatform.WindowsEditor: case RuntimePlatform.WindowsPlayer: return "StandaloneWindows64";
                    case RuntimePlatform.OSXEditor: case RuntimePlatform.OSXPlayer: return "StandaloneOSX";
                    case RuntimePlatform.LinuxEditor: case RuntimePlatform.LinuxPlayer: return "StandaloneLinux64";
                    default: return null;
                }
            }
        }
        static void EnsureLoaded()
        {
            if (_attempted) return;
            _attempted = true; TextAsset asset = null;
            try
            {
                asset = Resources.Load<TextAsset>(ResourceKey);
                if (asset == null) throw new InvalidOperationException("Packed height publication is absent.");
                Install(Parse(asset.text));
            }
            catch (Exception error) when (!(error is OutOfMemoryException)) { LastIssue = error.Message; }
            finally { if (asset != null) Resources.UnloadAsset(asset); }
        }
        static void Install(Document document)
        {
            if (document.Target != RuntimeTarget)
                throw new InvalidOperationException("Packed height bundles target " + document.Target + ", current player is " + RuntimeTarget + ".");
            _entries = new Dictionary<string, Entry>(StringComparer.Ordinal);
            foreach (Entry entry in document.Entries) _entries.Add(entry.Context, entry);
            _target = document.Target; _sourceSceneFingerprint = document.SourceSceneFingerprint; LastIssue = null; Revision++;
        }
        public static bool TryGet(string context, out Entry entry)
        {
            EnsureLoaded(); entry = null;
            return context != null && _entries != null && _entries.TryGetValue(context, out entry);
        }
        public static Entry[] GetEntries()
        {
            EnsureLoaded();
            if (_entries == null) throw new InvalidOperationException(LastIssue ?? "Packed height publication is unavailable.");
            return _entries.Values.OrderBy(entry => entry.Context, StringComparer.Ordinal).ToArray();
        }
        /// <summary>The build verifies full source geometry before making an exact, non-readable clone.
        /// Runtime binding checks the saved identity publication and the captured clone's public layout,
        /// without reading or rebuilding vertex/index buffers.</summary>
        public static bool TryGetForSource(MonoBehaviour owner, Mesh source, string context, out Entry entry,
            out RoaWorldMapHeightCatalog.Entry metadata)
        {
            entry = null; metadata = null;
            bool allowed = owner != null && owner.gameObject.scene.path == KromkaLocationSceneCatalog.WorldMapScenePath;
#if UNITY_EDITOR
            allowed |= _probeInstalled && !Application.isPlaying;
#endif
            if (!allowed || source == null || !TryGet(context, out var packed)
                || !RoaWorldMapHeightCatalog.TryGetMetadata(context, out var original)
                || _sourceSceneFingerprint != RoaWorldMapHeightCatalog.SourceSceneFingerprint
                || packed.GeometryFingerprint != original.GeometryFingerprint
                || packed.VertexCount != original.VertexCount || (long)packed.TriangleCount * 3 != original.IndexCount
                || packed.SubMeshCount != original.SubMeshes.Length / 6
                || source.name != original.MeshName || source.vertexCount != packed.VertexCount || source.subMeshCount != packed.SubMeshCount)
                return false;
            Bounds bounds = source.bounds;
            float[] actual = { bounds.center.x, bounds.center.y, bounds.center.z, bounds.extents.x, bounds.extents.y, bounds.extents.z };
            for (int i = 0; i < actual.Length; i++)
                if (BitConverter.SingleToInt32Bits(actual[i]) != BitConverter.SingleToInt32Bits(packed.Bounds[i])
                    || BitConverter.SingleToInt32Bits(actual[i]) != BitConverter.SingleToInt32Bits(original.Bounds[i])) return false;
            entry = packed; metadata = original; return true;
        }
        public static string BundleRoot
        {
            get { EnsureLoaded(); return Application.streamingAssetsPath.TrimEnd('/', '\\') + "/" + BundleFolder + "/" + _target; }
        }
        public static void Reload()
        {
            RoaWorldMapPackedHeightCache.Clear(); _entries = null; _attempted = false; _target = null; _sourceSceneFingerprint = null; LastIssue = null; Revision++;
#if UNITY_EDITOR
            _probeInstalled = false;
#endif
        }
#if UNITY_EDITOR
        public static void InstallForProbe(Document document)
        {
            Validate(document); RoaWorldMapPackedHeightCache.Clear(); Install(document); _attempted = true; _probeInstalled = true;
        }
#endif
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void Reset() => Reload();
    }
}
