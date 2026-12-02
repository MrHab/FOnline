using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using RealmOfAshes.World;
using UnityEngine;
using UnityEngine.Networking;
using Object = UnityEngine.Object;

namespace RealmOfAshes.Game
{
    /// <summary>Opt-in standalone experiment. The production overview never instantiates this component.</summary>
    public sealed class RoaWorldMapNativeSlice : MonoBehaviour
    {
        [Serializable] public sealed class Bundle { public string File; public uint Crc; }
        [Serializable] public sealed class Chunk
        { public string Zone, Prefab; public Bundle Bundle; public long RawBytes; }
        [Serializable] public sealed class Zone
        {
            public string Id, PackedAsset, GeometryFingerprint, PayloadFingerprint;
            public Vector2 Minimum, Maximum; public float LocalY, ScaleY;
            public long RetainedBytes;
            public Bundle Picking;
        }
        [Serializable] public sealed class Manifest
        {
            public int Version = 1; public string Target, SourceSceneFingerprint, ProducerFingerprint;
            public Bundle Shared; public Chunk[] Chunks; public Zone[] Zones;
        }
        // This TextAsset contains only strings, numeric provenance, bounds and
        // CRCs. In particular, no serialized prefab/mesh/material/texture refs.
        public TextAsset ManifestAsset;
        public string BundleRootOverride;
        public bool Ready { get; private set; }
        public bool IsLoading { get; private set; }
        public string Failure { get; private set; }
        public int LoadedChunks { get; private set; }
        public int ExpectedChunks => _manifest?.Chunks?.Length ?? 0;
        public int InFlight { get; private set; }
        public int MaximumInFlight { get; private set; }
        public double MaximumInstantiationMilliseconds { get; private set; }
        public double MaximumBundleWallMilliseconds { get; private set; }
        public long RetainedPickerBytes => (_picker?.EstimatedStorageBytes ?? 0) + _pendingPickerBytes + _loadingPickerBytes;
        public static int PendingUnloads { get; private set; }
        public static int PendingFileRequests { get; private set; }
        readonly Dictionary<string, AssetBundle> _bundles = new Dictionary<string, AssetBundle>(StringComparer.Ordinal);
        readonly List<GameObject> _roots = new List<GameObject>();
        readonly HashSet<string> _spawned = new HashSet<string>(StringComparer.Ordinal);
        readonly List<UnityWebRequest> _requests = new List<UnityWebRequest>();
        readonly List<AssetBundleCreateRequest> _fileRequests = new List<AssetBundleCreateRequest>();
        Manifest _manifest; int _generation; bool _destroyed, _pickingLoading;
        RoaWorldMapPackedHeightIndex _picker; AssetBundle _pickingBundle; Zone _pickedZone;
        AssetBundle _sharedBundle, _pendingAssetBundle; AssetBundleRequest _pendingAsset;
        long _pendingPickerBytes, _loadingPickerBytes;

        static void Retire(AssetBundle bundle, AssetBundleRequest pending = null, Action complete = null)
        {
            if (bundle == null) { complete?.Invoke(); return; }
            PendingUnloads++;
            void Begin()
            {
                if (bundle == null) { PendingUnloads--; complete?.Invoke(); return; }
                var operation = bundle.UnloadAsync(true);
                operation.completed += _ => { PendingUnloads--; complete?.Invoke(); };
            }
            // Avoid synchronous unload while native asset integration is pending.
            if (pending != null && !pending.isDone) pending.completed += _ => Begin(); else Begin();
        }

        public static Manifest Parse(TextAsset asset)
        {
            if (asset == null) throw new InvalidOperationException("Missing native-slice string manifest.");
            var value = JsonUtility.FromJson<Manifest>(asset.text);
            if (value == null || value.Version != 1 || value.Zones == null || value.Zones.Length != 2
                || value.Chunks == null || value.Chunks.Length == 0 || value.Shared == null || string.IsNullOrEmpty(value.Target))
                throw new InvalidOperationException("Unsupported native-slice manifest.");
            CheckBundle(value.Shared); var zones = new HashSet<string>(StringComparer.Ordinal);
            var files = new HashSet<string>(StringComparer.Ordinal) { value.Shared.File };
            foreach (var zone in value.Zones)
            {
                if (zone == null || !zones.Add(zone.Id ?? string.Empty) || string.IsNullOrEmpty(zone.Id) || string.IsNullOrEmpty(zone.PackedAsset)
                    || !Hash(zone.GeometryFingerprint) || !Hash(zone.PayloadFingerprint)
                    || !Finite(zone.Minimum.x) || !Finite(zone.Minimum.y) || !Finite(zone.Maximum.x) || !Finite(zone.Maximum.y)
                    || !Finite(zone.LocalY) || !Finite(zone.ScaleY)
                    || zone.RetainedBytes <= 0 || zone.RetainedBytes > RoaWorldMapPackedHeightIndex.MaximumIndexBytes
                    || zone.Minimum.x >= zone.Maximum.x || zone.Minimum.y >= zone.Maximum.y)
                    throw new InvalidOperationException("Invalid native-slice picking metadata.");
                CheckBundle(zone.Picking); if (!files.Add(zone.Picking.File)) throw new InvalidOperationException("Native picking bundles must be independently owned.");
            }
            foreach (var chunk in value.Chunks)
            {
                if (chunk == null || !zones.Contains(chunk.Zone) || string.IsNullOrEmpty(chunk.Prefab)
                    || chunk.RawBytes <= 0 || chunk.RawBytes > 2L * 1024 * 1024) throw new InvalidOperationException("Invalid native render chunk admission.");
                CheckBundle(chunk.Bundle); if (!files.Add(chunk.Bundle.File)) throw new InvalidOperationException("Native render bundles must be independently owned.");
            }
            if (!Hash(value.SourceSceneFingerprint) || !Hash(value.ProducerFingerprint)) throw new InvalidOperationException("Invalid native-slice provenance.");
            return value;
        }
        static bool Hash(string value)
        {
            if (value == null || value.Length != 64) return false;
            foreach (char c in value) if (!(c >= '0' && c <= '9') && !(c >= 'a' && c <= 'f')) return false;
            return true;
        }
        static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
        static void CheckBundle(Bundle value)
        {
            if (value == null || string.IsNullOrEmpty(value.File) || value.File.Contains("..") || value.File.IndexOfAny(new[] { '/', '\\', ':' }) >= 0)
                throw new InvalidOperationException("Invalid native-slice bundle filename.");
        }
        void CheckTarget()
        {
            string expected;
            switch (Application.platform)
            {
                case RuntimePlatform.WindowsEditor: case RuntimePlatform.WindowsPlayer: expected = "StandaloneWindows64"; break;
                case RuntimePlatform.OSXEditor: case RuntimePlatform.OSXPlayer: expected = "StandaloneOSX"; break;
                case RuntimePlatform.LinuxEditor: case RuntimePlatform.LinuxPlayer: expected = "StandaloneLinux64"; break;
                case RuntimePlatform.WebGLPlayer: expected = "WebGL"; break;
                case RuntimePlatform.Android: expected = "Android"; break;
                case RuntimePlatform.IPhonePlayer: expected = "iOS"; break;
                default: throw new PlatformNotSupportedException("Native slice target is not supported by this proof.");
            }
            if (_manifest.Target != expected) throw new PlatformNotSupportedException("Native bundle target " + _manifest.Target + " cannot be measured in " + Application.platform + ".");
        }
        bool UntrackFile(AssetBundleCreateRequest request)
        { if (!_fileRequests.Remove(request)) return false; PendingFileRequests--; return true; }
        string Root => string.IsNullOrEmpty(BundleRootOverride)
            ? Application.streamingAssetsPath.TrimEnd('/', '\\') + "/KromkaNativeSlice/" + _manifest.Target
            : BundleRootOverride.TrimEnd('/', '\\');
        sealed class BundleResult { public AssetBundle Value; }
        IEnumerator Open(Bundle specification, BundleResult result, int generation)
        {
            if (_bundles.TryGetValue(specification.File, out var existing)) { result.Value = existing; yield break; }
            if (InFlight != 0) throw new InvalidOperationException("Native slice permits one in-flight load, including picking.");
            var clock = Stopwatch.StartNew(); InFlight++; MaximumInFlight = Math.Max(MaximumInFlight, InFlight);
            AssetBundle bundle = null;
            try
            {
                string path = Root + "/" + specification.File;
                if (path.Contains("://"))
                {
                    var request = UnityWebRequestAssetBundle.GetAssetBundle(path, specification.Crc); _requests.Add(request);
                    try
                    {
                        var operation = request.SendWebRequest();
                        while (!operation.isDone) yield return null;
                        if (_destroyed || generation != _generation) yield break;
                        if (request.result != UnityWebRequest.Result.Success) throw new IOException(request.error);
                        bundle = DownloadHandlerAssetBundle.GetContent(request);
                    }
                    finally { _requests.Remove(request); if (!_destroyed) request.Dispose(); }
                }
                else
                {
                    var request = AssetBundle.LoadFromFileAsync(path, specification.Crc);
                    _fileRequests.Add(request); PendingFileRequests++;
                    // Unity cannot cancel an in-progress file request. A late result
                    // is explicitly released if its owning component has gone away.
                    request.completed += _ => { if (_destroyed && UntrackFile(request)) Retire(request.assetBundle); };
                    while (!request.isDone) yield return null;
                    if (_destroyed) yield break;
                    bundle = request.assetBundle; UntrackFile(request);
                }
                if (bundle == null) throw new IOException("Native slice bundle did not load: " + specification.File);
                if (_destroyed || generation != _generation) { Retire(bundle); yield break; }
                _bundles.Add(specification.File, bundle); result.Value = bundle;
            }
            finally { InFlight--; MaximumBundleWallMilliseconds = Math.Max(MaximumBundleWallMilliseconds, clock.Elapsed.TotalMilliseconds); }
        }
        public IEnumerator LoadAll()
        {
            if (IsLoading || Ready) yield break;
            if (_pickingLoading) throw new InvalidOperationException("Finish the standalone picker load before rendering.");
            _manifest = Parse(ManifestAsset); CheckTarget(); int generation = ++_generation; IsLoading = true; Failure = null;
            try
            {
                var shared = new BundleResult(); yield return Open(_manifest.Shared, shared, generation);
                if (_destroyed || generation != _generation || shared.Value == null) yield break;
                _sharedBundle = shared.Value;
                foreach (var chunk in _manifest.Chunks)
                {
                    if (_spawned.Contains(chunk.Prefab)) continue;
                    var loaded = new BundleResult(); yield return Open(chunk.Bundle, loaded, generation);
                    if (_destroyed || generation != _generation || loaded.Value == null) yield break;
                    var request = loaded.Value.LoadAssetAsync<GameObject>(chunk.Prefab);
                    _pendingAsset = request; _pendingAssetBundle = loaded.Value;
                    while (!request.isDone) yield return null;
                    if (_pendingAsset == request) { _pendingAsset = null; _pendingAssetBundle = null; }
                    if (_destroyed || generation != _generation) yield break;
                    var prefab = request.asset as GameObject;
                    if (prefab == null) throw new IOException("Native chunk prefab not found: " + chunk.Prefab);
                    var clock = Stopwatch.StartNew(); var instance = Instantiate(prefab, transform, false);
                    MaximumInstantiationMilliseconds = Math.Max(MaximumInstantiationMilliseconds, clock.Elapsed.TotalMilliseconds);
                    _roots.Add(instance); _spawned.Add(chunk.Prefab); LoadedChunks = _spawned.Count; yield return null;
                }
                Ready = LoadedChunks == ExpectedChunks;
            }
            finally { IsLoading = false; }
        }
        /// <summary>Sequential standalone admission. Never prepare a picker concurrently with a render load.</summary>
        public IEnumerator PreparePicking(string zoneId)
        {
            if (IsLoading || _pickingLoading || InFlight != 0) throw new InvalidOperationException("Wait for native loading before the standalone picking probe.");
            _manifest = _manifest ?? Parse(ManifestAsset);
            CheckTarget();
            Zone selected = Array.Find(_manifest.Zones, zone => zone.Id == zoneId);
            if (selected == null) throw new ArgumentException("Unknown standalone zone.", nameof(zoneId));
            if (_pickedZone == selected && _picker != null && !_picker.IsDisposed) yield break;
            ReleasePicker(); _pickingLoading = true;
            try
            {
                int generation = _generation;
                while (_pendingPickerBytes != 0) { if (_destroyed || generation != _generation) yield break; yield return null; }
                _loadingPickerBytes = selected.RetainedBytes;
                var loaded = new BundleResult(); yield return Open(selected.Picking, loaded, generation);
                if (_destroyed || generation != _generation || loaded.Value == null) yield break;
                _pickingBundle = loaded.Value;
                var request = loaded.Value.LoadAssetAsync<TextAsset>(selected.PackedAsset);
                _pendingAsset = request; _pendingAssetBundle = loaded.Value;
                while (!request.isDone) yield return null;
                if (_pendingAsset == request) { _pendingAsset = null; _pendingAssetBundle = null; }
                if (_destroyed || generation != _generation) yield break;
                var asset = request.asset as TextAsset;
                if (asset == null) throw new IOException("Native packed picking asset not found.");
                _picker = RoaWorldMapPackedHeightIndex.Open(asset, selected.GeometryFingerprint);
                if (_picker.PayloadFingerprint != selected.PayloadFingerprint || _picker.EstimatedStorageBytes > RoaWorldMapPackedHeightIndex.MaximumIndexBytes)
                { _picker.Dispose(); _picker = null; throw new InvalidOperationException("Native packed picking identity/admission changed."); }
                if (_picker.EstimatedStorageBytes != selected.RetainedBytes) { _picker.Dispose(); _picker = null; throw new InvalidOperationException("Native packed picking reservation changed."); }
                _loadingPickerBytes = 0;
                _pickedZone = selected; _pickingBundle = loaded.Value;
            }
            finally { if (_picker == null) ReleasePicker(); _loadingPickerBytes = 0; _pickingLoading = false; }
        }
        public bool TryPreparedHeight(Vector2 point, out float height)
        {
            height = 0; var zone = _pickedZone;
            if (_picker == null || zone == null || point.x < zone.Minimum.x || point.x > zone.Maximum.x || point.y < zone.Minimum.y || point.y > zone.Maximum.y) return false;
            Bounds bounds = _picker.Bounds;
            float x = Mathf.Lerp(bounds.min.x, bounds.max.x, (point.x - zone.Minimum.x) / (zone.Maximum.x - zone.Minimum.x));
            float z = Mathf.Lerp(bounds.max.z, bounds.min.z, (point.y - zone.Minimum.y) / (zone.Maximum.y - zone.Minimum.y));
            if (!_picker.TryHeight(x, z, out float local)) return false;
            height = zone.LocalY + local * zone.ScaleY; return true;
        }
        void ReleasePicker()
        {
            long bytes = Math.Max(_picker?.EstimatedStorageBytes ?? 0, _loadingPickerBytes); _loadingPickerBytes = 0;
            _picker?.Dispose(); _picker = null; _pickedZone = null;
            if (_pickingBundle != null)
            {
                string remove = null; foreach (var item in _bundles) if (item.Value == _pickingBundle) { remove = item.Key; break; }
                if (remove != null) _bundles.Remove(remove);
                _pendingPickerBytes += bytes;
                Retire(_pickingBundle, _pendingAssetBundle == _pickingBundle ? _pendingAsset : null, () => _pendingPickerBytes -= bytes);
                _pickingBundle = null;
            }
        }
        public void Cancel() { _generation++; Ready = false; }
        void OnDestroy()
        {
            _destroyed = true; _generation++; ReleasePicker();
            foreach (var request in _fileRequests.ToArray())
                if (request.isDone && UntrackFile(request)) Retire(request.assetBundle);
            foreach (var request in _requests) { request.Abort(); request.Dispose(); } _requests.Clear();
            foreach (var root in _roots) if (root != null) Object.Destroy(root); _roots.Clear();
            _spawned.Clear();
            var remaining = new List<AssetBundle>();
            foreach (var bundle in _bundles.Values) if (bundle != null && bundle != _sharedBundle) remaining.Add(bundle);
            AssetBundle shared = _sharedBundle; _sharedBundle = null; _bundles.Clear();
            if (remaining.Count == 0) Retire(shared);
            else
            {
                int left = remaining.Count;
                foreach (var bundle in remaining) Retire(bundle, _pendingAssetBundle == bundle ? _pendingAsset : null,
                    () => { if (--left == 0) Retire(shared); });
            }
        }
    }
}
