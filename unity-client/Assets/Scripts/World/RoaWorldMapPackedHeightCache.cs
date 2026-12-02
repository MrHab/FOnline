using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using UnityEngine;
using UnityEngine.Networking;

namespace RealmOfAshes.World
{
    /// <summary>Exact, streamed CPU picking data. The payload budget includes pending IO and native retirement;
    /// it is not a bound on Unity/network/graphics allocator overhead or total process memory.</summary>
    public static class RoaWorldMapPackedHeightCache
    {
        public const long BudgetBytes = 64L * 1024 * 1024;
        public const int MaximumEntries = 8;
        public const long ResidentBudgetBytes = 224L * 1024 * 1024;
        public const int ResidentMaximumEntries = 256;
        sealed class Loaded
        {
            public RoaWorldMapPackedHeightCatalog.Entry Specification;
            public AssetBundle Bundle;
            public TextAsset Asset;
            public RoaWorldMapPackedHeightIndex Reader;
            public long Bytes;
        }
        sealed class Pending
        {
            public RoaWorldMapPackedHeightCatalog.Entry Specification;
            public AssetBundle Bundle;
            public AssetBundleCreateRequest FileRequest;
            public UnityWebRequest WebRequest;
            public AssetBundleRequest AssetRequest;
            public int Generation;
            public long Bytes;
            public bool Completed;
        }
        static readonly Dictionary<string, LinkedListNode<Loaded>> Entries = new Dictionary<string, LinkedListNode<Loaded>>(StringComparer.Ordinal);
        static readonly LinkedList<Loaded> Recent = new LinkedList<Loaded>();
        static readonly Dictionary<string, string> Failures = new Dictionary<string, string>(StringComparer.Ordinal);
        sealed class CachedKey
        {
            public string Bundle, Geometry, Payload, Value;
        }
        // Entry has reference identity. The bounded memo avoids concatenating
        // three long strings for every ray/storm sample; changed key fields
        // recompute the identity and full frozen metadata is still checked.
        static readonly Dictionary<RoaWorldMapPackedHeightCatalog.Entry, CachedKey> Keys = new Dictionary<RoaWorldMapPackedHeightCatalog.Entry, CachedKey>();
        static Pending _pending;
        static int _generation;
        static Dictionary<string, RoaWorldMapPackedHeightCatalog.Entry> _resident;
        static string _residentIdentity;
        static int _residentToken, _residentOwners, _residentLoaded;
        static bool _restoreDefaults;
        public static long ActiveBudgetBytes { get; private set; } = BudgetBytes;
        public static int ActiveMaximumEntries { get; private set; } = MaximumEntries;
        public static int ResidentGeneration => _generation;
        public static int ResidentOwnerCount => _residentOwners;
        public static int ResidentEntryCount => _resident?.Count ?? 0;
        public static bool IsResidentRetirementPending => _restoreDefaults;
        public static bool IsPublicationReady => _residentOwners > 0 && _resident != null && _residentLoaded == _resident.Count;
        public static long RetainedBytes { get; private set; }
        public static long RetiringBytes { get; private set; }
        public static long ReservedBytes => _pending?.Bytes ?? 0;
        public static long AccountedBytes => RetainedBytes + RetiringBytes + ReservedBytes;
        public static long PeakAccountedBytes { get; private set; }
        public static int Count => Entries.Count;
        public static int PendingLoads => _pending == null ? 0 : 1;
        public static int PendingUnloads { get; private set; }
        public static long OpenCount { get; private set; }
        public static string LastIssue { get; private set; }
#if UNITY_EDITOR
        public static string BundleRootForProbe { get; set; }
#endif
        static string Key(RoaWorldMapPackedHeightCatalog.Entry entry)
        {
            if (Keys.TryGetValue(entry, out var cached) && cached.Bundle == entry.BundleFile
                && cached.Geometry == entry.GeometryFingerprint && cached.Payload == entry.PayloadFingerprint) return cached.Value;
            if (Keys.Count >= 1024) Keys.Clear();
            var value = new CachedKey { Bundle = entry.BundleFile, Geometry = entry.GeometryFingerprint, Payload = entry.PayloadFingerprint,
                Value = entry.BundleFile + ":" + entry.GeometryFingerprint + ":" + entry.PayloadFingerprint };
            Keys[entry] = value; return value.Value;
        }
        static RoaWorldMapPackedHeightCatalog.Entry Snapshot(RoaWorldMapPackedHeightCatalog.Entry entry) =>
            new RoaWorldMapPackedHeightCatalog.Entry {
                Context = entry.Context, GeometryFingerprint = entry.GeometryFingerprint, PayloadFingerprint = entry.PayloadFingerprint,
                BundleFile = entry.BundleFile, AssetName = entry.AssetName, Crc = entry.Crc, IndexBytes = entry.IndexBytes,
                Bounds = entry.Bounds == null ? null : (float[])entry.Bounds.Clone(), VertexCount = entry.VertexCount,
                TriangleCount = entry.TriangleCount, SubMeshCount = entry.SubMeshCount };
        static bool Same(RoaWorldMapPackedHeightCatalog.Entry a, RoaWorldMapPackedHeightCatalog.Entry b)
        {
            if (a == null || b == null || a.Context != b.Context || a.GeometryFingerprint != b.GeometryFingerprint
                || a.PayloadFingerprint != b.PayloadFingerprint || a.BundleFile != b.BundleFile || a.AssetName != b.AssetName
                || a.Crc != b.Crc || a.IndexBytes != b.IndexBytes || a.VertexCount != b.VertexCount
                || a.TriangleCount != b.TriangleCount || a.SubMeshCount != b.SubMeshCount
                || a.Bounds == null || b.Bounds == null || a.Bounds.Length != b.Bounds.Length) return false;
            for (int i = 0; i < a.Bounds.Length; i++)
                if (BitConverter.SingleToInt32Bits(a.Bounds[i]) != BitConverter.SingleToInt32Bits(b.Bounds[i])) return false;
            return true;
        }
        static string Identity(IEnumerable<RoaWorldMapPackedHeightCatalog.Entry> entries)
        {
            using var sha = SHA256.Create(); using var stream = new MemoryStream();
            using (var writer = new BinaryWriter(stream, Encoding.UTF8, true))
                foreach (var entry in entries.OrderBy(value => value.Context, StringComparer.Ordinal))
                {
                    writer.Write(entry.Context); writer.Write(entry.GeometryFingerprint); writer.Write(entry.PayloadFingerprint);
                    writer.Write(entry.BundleFile); writer.Write(entry.AssetName); writer.Write(entry.Crc); writer.Write(entry.IndexBytes);
                    writer.Write(entry.VertexCount); writer.Write(entry.TriangleCount); writer.Write(entry.SubMeshCount);
                    foreach (float value in entry.Bounds) writer.Write(BitConverter.SingleToInt32Bits(value));
                }
            stream.Position = 0;
            return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
        }
        sealed class PublicationLease : IDisposable
        {
            readonly int _token;
            bool _disposed;
            public PublicationLease(int token) { _token = token; }
            public void Dispose()
            {
                if (_disposed) return; _disposed = true;
                if (_token != _residentToken || _residentOwners == 0) return;
                if (--_residentOwners != 0) return;
                _resident = null; _residentIdentity = null; _residentLoaded = 0;
                _restoreDefaults = true; Clear(); FinishPolicyRetirement();
            }
        }
        /// <summary>
        /// Retain one complete, frozen publication for synchronous hot queries.
        /// This is a logical payload cap, not a total Unity/WASM/native memory cap.
        /// No IO occurs here; the owner must prefetch every entry before using Ready.
        /// </summary>
        public static IDisposable RetainPublication(RoaWorldMapPackedHeightCatalog.Entry[] entries)
        {
            RoaWorldMapPackedHeightCatalog.ValidateEntries(entries);
            if (entries.Length > ResidentMaximumEntries) throw new InvalidOperationException("Packed publication exceeds the fixed resident entry limit.");
            long bytes = 0; var frozen = new Dictionary<string, RoaWorldMapPackedHeightCatalog.Entry>(StringComparer.Ordinal);
            foreach (var entry in entries)
            {
                bytes = checked(bytes + entry.ReservationBytes);
                if (bytes > ResidentBudgetBytes) throw new InvalidOperationException("Packed publication exceeds the fixed 224 MiB payload budget.");
                if (frozen.ContainsKey(Key(entry))) throw new InvalidOperationException("Packed publication contains duplicate payload keys.");
                frozen.Add(Key(entry), Snapshot(entry));
            }
            string identity = Identity(frozen.Values);
            if (_residentOwners > 0)
            {
                if (_residentIdentity != identity || _resident.Count != frozen.Count
                    || frozen.Any(pair => !_resident.TryGetValue(pair.Key, out var previous) || !Same(previous, pair.Value)))
                    throw new InvalidOperationException("Another exact packed publication is already retained.");
                _residentOwners = checked(_residentOwners + 1); return new PublicationLease(_residentToken);
            }
            // Clear previous default/retiring ownership under its existing cap.
            // An earlier uncancellable request keeps its reservation and generation.
            Clear();
            _resident = frozen; _residentIdentity = identity; _residentLoaded = 0; _residentOwners = 1;
            _residentToken = unchecked(_residentToken + 1); _restoreDefaults = false;
            ActiveBudgetBytes = ResidentBudgetBytes; ActiveMaximumEntries = ResidentMaximumEntries; Account();
            return new PublicationLease(_residentToken);
        }
        static void FinishPolicyRetirement()
        {
            if (!_restoreDefaults || _residentOwners != 0 || Count != 0 || PendingLoads != 0 || PendingUnloads != 0 || AccountedBytes != 0) return;
            ActiveBudgetBytes = BudgetBytes; ActiveMaximumEntries = MaximumEntries; _restoreDefaults = false;
        }
        static bool Allowed(RoaWorldMapPackedHeightCatalog.Entry entry, out RoaWorldMapPackedHeightCatalog.Entry source)
        {
            source = entry; if (entry == null) return false;
            if (_residentOwners == 0)
            {
                if (_restoreDefaults) return false;
                if (Entries.TryGetValue(Key(entry), out var current) && !Same(current.Value.Specification, entry))
                { LastIssue = "Packed height metadata differs from its loaded immutable source."; return false; }
                return true;
            }
            if (_resident.TryGetValue(Key(entry), out var frozen) && Same(frozen, entry)) { source = frozen; return true; }
            // A foreign/mutated caller must neither evict required entries nor
            // poison the failure state of a valid entry sharing its payload key.
            LastIssue = "Packed height query does not belong to the retained publication."; return false;
        }
        static bool Pinned(RoaWorldMapPackedHeightCatalog.Entry entry) => _residentOwners > 0 && _resident != null
            && _resident.TryGetValue(Key(entry), out var frozen) && Same(frozen, entry);
        static LinkedListNode<Loaded> Evictable()
        {
            for (var node = Recent.Last; node != null; node = node.Previous) if (!Pinned(node.Value.Specification)) return node;
            return null;
        }
        static void Account()
        {
            PeakAccountedBytes = Math.Max(PeakAccountedBytes, AccountedBytes);
            if (AccountedBytes > ActiveBudgetBytes) throw new InvalidOperationException("Packed height ownership exceeded its active payload budget.");
        }
        static bool Warm(RoaWorldMapPackedHeightCatalog.Entry entry, out Loaded loaded)
        {
            loaded = null;
            if (entry == null || !Entries.TryGetValue(Key(entry), out var node)) return false;
            loaded = node.Value; Recent.Remove(node); Recent.AddFirst(node); return true;
        }
        /// <summary>Returns false while cold. Consumers must await SampleHeight; a cold result is never an approximate height.</summary>
        public static bool TryQuery(RoaWorldMapPackedHeightCatalog.Entry entry, float x, float z, out bool found, out float height)
        {
            found = false; height = 0;
            if (!Allowed(entry, out entry)) return false;
            if (!Warm(entry, out var loaded)) return false;
            try { found = loaded.Reader.TryHeight(x, z, out height); return true; }
            catch (Exception error) when (!(error is OutOfMemoryException))
            {
                Fail(entry, error); Remove(Entries[Key(entry)]); return false;
            }
        }
        static void Fail(RoaWorldMapPackedHeightCatalog.Entry entry, Exception error)
        { LastIssue = "Packed height rejected: " + entry.Context + ": " + error.Message; Failures[Key(entry)] = LastIssue; }
        static void Retire(AssetBundle bundle, long bytes, Action done = null)
        {
            if (bundle == null) { done?.Invoke(); return; }
            RetiringBytes += bytes; PendingUnloads++; Account();
            var operation = bundle.UnloadAsync(true);
            operation.completed += _ => { RetiringBytes -= bytes; PendingUnloads--; FinishPolicyRetirement(); done?.Invoke(); };
        }
        static void Remove(LinkedListNode<Loaded> node)
        {
            Loaded loaded = node.Value; Entries.Remove(Key(loaded.Specification)); Recent.Remove(node);
            if (Pinned(loaded.Specification)) _residentLoaded--;
            loaded.Reader.Dispose(); RetainedBytes -= loaded.Bytes;
            Retire(loaded.Bundle, loaded.Bytes); loaded.Asset = null; loaded.Bundle = null;
        }
        static void ReleasePending(Pending pending)
        {
            if (pending.Completed) return;
            pending.Completed = true;
            if (ReferenceEquals(_pending, pending)) _pending = null;
            long bytes = pending.Bytes; pending.Bytes = 0;
            Retire(pending.Bundle, bytes); pending.Bundle = null;
            FinishPolicyRetirement();
        }
        static bool Current(Pending pending) => pending.Generation == _generation && ReferenceEquals(_pending, pending);
        static void BundleLoaded(Pending pending, AssetBundle bundle, Exception error = null)
        {
            pending.Bundle = bundle;
            if (!Current(pending)) { ReleasePending(pending); return; }
            if (error != null || bundle == null)
            { Fail(pending.Specification, error ?? new IOException("Bundle did not load.")); ReleasePending(pending); return; }
            try
            {
                pending.AssetRequest = bundle.LoadAssetAsync<TextAsset>(pending.Specification.AssetName);
                pending.AssetRequest.completed += _ => AssetLoaded(pending);
            }
            catch (Exception problem) when (!(problem is OutOfMemoryException))
            { Fail(pending.Specification, problem); ReleasePending(pending); }
        }
        static void AssetLoaded(Pending pending)
        {
            if (!Current(pending)) { ReleasePending(pending); return; }
            RoaWorldMapPackedHeightIndex reader = null;
            try
            {
                var asset = pending.AssetRequest.asset as TextAsset;
                var spec = pending.Specification;
                if (asset == null || asset.GetData<byte>().Length != spec.IndexBytes)
                    throw new InvalidOperationException("Packed asset length differs from its publication.");
                reader = RoaWorldMapPackedHeightIndex.Open(asset, spec.GeometryFingerprint);
                if (reader.PayloadFingerprint != spec.PayloadFingerprint || reader.VertexCount != spec.VertexCount
                    || reader.TriangleCount != spec.TriangleCount || reader.EstimatedStorageBytes != pending.Bytes)
                    throw new InvalidOperationException("Packed reader differs from its publication.");
                Bounds bounds = reader.Bounds;
                float[] actual = { bounds.center.x, bounds.center.y, bounds.center.z, bounds.extents.x, bounds.extents.y, bounds.extents.z };
                for (int i = 0; i < actual.Length; i++)
                    if (BitConverter.SingleToInt32Bits(actual[i]) != BitConverter.SingleToInt32Bits(spec.Bounds[i]))
                        throw new InvalidOperationException("Packed bounds differ from their publication.");
                var loaded = new Loaded { Specification = spec, Bundle = pending.Bundle, Asset = asset, Reader = reader, Bytes = pending.Bytes };
                reader = null; pending.Bundle = null; pending.Bytes = 0; pending.Completed = true; _pending = null;
                Entries.Add(Key(spec), Recent.AddFirst(loaded)); RetainedBytes += loaded.Bytes; OpenCount++; Account();
                if (Pinned(spec)) _residentLoaded++;
            }
            catch (Exception error) when (!(error is OutOfMemoryException))
            { reader?.Dispose(); Fail(pending.Specification, error); ReleasePending(pending); }
        }
        static void Begin(Pending pending)
        {
            string root = RoaWorldMapPackedHeightCatalog.BundleRoot;
#if UNITY_EDITOR
            if (!string.IsNullOrEmpty(BundleRootForProbe)) root = BundleRootForProbe.TrimEnd('/', '\\');
#endif
            string path = root + "/" + pending.Specification.BundleFile;
            try
            {
                if (path.Contains("://"))
                {
                    var request = UnityWebRequestAssetBundle.GetAssetBundle(path, pending.Specification.Crc);
                    request.timeout = 30;
                    pending.WebRequest = request;
                    request.SendWebRequest().completed += _ =>
                    {
                        AssetBundle bundle = null; Exception error = null;
                        try
                        {
                            if (request.result != UnityWebRequest.Result.Success) throw new IOException(request.error);
                            bundle = DownloadHandlerAssetBundle.GetContent(request);
                        }
                        catch (Exception problem) when (!(problem is OutOfMemoryException)) { error = problem; }
                        finally { pending.WebRequest = null; request.Dispose(); }
                        BundleLoaded(pending, bundle, error);
                    };
                }
                else
                {
                    pending.FileRequest = AssetBundle.LoadFromFileAsync(path, pending.Specification.Crc);
                    pending.FileRequest.completed += _ => BundleLoaded(pending, pending.FileRequest.assetBundle);
                }
            }
            catch (Exception error) when (!(error is OutOfMemoryException))
            {
                pending.WebRequest?.Dispose(); pending.WebRequest = null;
                Fail(pending.Specification, error); ReleasePending(pending);
            }
        }
        public static IEnumerator Prefetch(RoaWorldMapPackedHeightCatalog.Entry entry)
        {
            int generation = _generation;
            while (_restoreDefaults && generation == _generation) yield return null;
            if (generation != _generation || !Allowed(entry, out entry) || Warm(entry, out _)) yield break;
            string key = Key(entry);
            while (generation == _generation && !Failures.ContainsKey(key))
            {
                if (Warm(entry, out _)) yield break;
                if (_pending != null || PendingUnloads > 0) { yield return null; continue; }
                long bytes = entry.ReservationBytes;
                if (!Allowed(entry, out entry)) yield break;
                if (bytes > ActiveBudgetBytes) { Fail(entry, new InvalidOperationException("Index exceeds the active payload budget.")); yield break; }
                while (Count >= ActiveMaximumEntries || AccountedBytes + bytes > ActiveBudgetBytes)
                { var victim = Evictable(); if (victim == null) break; Remove(victim); }
                // Unity rejects a bundle while an older copy with the same
                // files is still registered by UnloadAsync. An eviction above
                // can also start retirement in this very iteration.
                if (PendingUnloads > 0 || Count >= ActiveMaximumEntries || AccountedBytes + bytes > ActiveBudgetBytes) { yield return null; continue; }
                var pending = new Pending { Specification = Snapshot(entry), Generation = generation, Bytes = bytes };
                _pending = pending; Account(); Begin(pending);
                while (!pending.Completed && generation == _generation) yield return null;
            }
        }
        public static IEnumerator SampleHeight(RoaWorldMapPackedHeightCatalog.Entry entry, float x, float z, RoaWorldMapHeightCache.HeightSample result)
        {
            result.Reset(); int generation = _generation;
            if (entry == null) yield break;
            while (_restoreDefaults && generation == _generation) yield return null;
            if (generation != _generation) { result.Cancelled = true; yield break; }
            if (!Allowed(entry, out entry)) yield break;
            string key = Key(entry);
            while (generation == _generation && !Failures.ContainsKey(key))
            {
                yield return Prefetch(entry);
                if (generation != _generation) break;
                if (TryQuery(entry, x, z, out bool found, out float height))
                { result.Found = found; result.Height = height; yield break; }
                yield return null;
            }
            result.Cancelled = generation != _generation;
        }
        public static void Clear()
        {
            _generation++; Failures.Clear(); LastIssue = null;
            while (Recent.Count > 0) Remove(Recent.Last);
            Keys.Clear();
            // Native file/asset requests cannot be cancelled. Keep their reservation
            // until callbacks retire the result, even when their coroutine is gone.
            _pending?.WebRequest?.Abort();
            FinishPolicyRetirement();
        }
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void Reset()
        {
            _residentOwners = 0; _resident = null; _residentIdentity = null; _residentLoaded = 0;
            _residentToken = unchecked(_residentToken + 1); _restoreDefaults = ActiveBudgetBytes != BudgetBytes;
            Clear(); OpenCount = 0; PeakAccountedBytes = AccountedBytes;
#if UNITY_EDITOR
            BundleRootForProbe = null;
#endif
        }
    }
}
