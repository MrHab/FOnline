using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;

namespace RealmOfAshes.World
{
    /// <summary>One bounded LRU for saved indexed sources and protected legacy fallbacks.</summary>
    public static class RoaWorldMapHeightCache
    {
        public const long BudgetBytes = 64L * 1024 * 1024;
        public const int MaximumEntries = 8;
        public const long CollectionPressureBytes = 32L * 1024 * 1024;
        /// <summary>Reusable result for cooperative exact queries; no per-point result allocation.</summary>
        public sealed class HeightSample
        {
            public bool Found, Cancelled;
            public float Height;
            public void Reset() { Found = Cancelled = false; Height = 0; }
        }
        sealed class Entry
        {
            public Mesh Mesh;
            public RoaMeshSurfaceHeight Surface;
            public RoaWorldMapMeshHeightIndex Reader;
            public TextAsset Asset;
            public string ResourceKey, Fingerprint;
            public bool OwnsAsset;
            public long Bytes;
        }
        sealed class Pending
        {
            public RoaWorldMapHeightCatalog.Binding Binding;
            public ResourceRequest Request;
            public long ReservedBytes, Started;
            public int Generation;
            public bool Completed;
        }
        static readonly Dictionary<Mesh, LinkedListNode<Entry>> Entries = new Dictionary<Mesh, LinkedListNode<Entry>>();
        static readonly LinkedList<Entry> Recent = new LinkedList<Entry>();
        static long _bytesBuiltSinceCollection;
        static int _generation;
        static Pending _pending;
        public static long RetainedBytes { get; private set; }
        public static long ReservedPrefetchBytes => _pending == null ? 0 : _pending.ReservedBytes;
        public static int Count => Entries.Count;
        public static int IndexedCount { get; private set; }
        public static long SamplerBuildCount { get; private set; }
        public static long TotalConstructedBytes { get; private set; }
        public static int PressureCollectionCount { get; private set; }
        public static long IndexedOpenCount { get; private set; }
        public static long FallbackQueryCount { get; private set; }
        public static string LastFallbackReason { get; private set; }
        public static long ResourceLoadCount { get; private set; }
        public static double ResourceLoadMilliseconds { get; private set; }
        public static double MaximumResourceLoadMilliseconds { get; private set; }
        public static long AsyncResourceLoadCount { get; private set; }
        public static double AsyncResourceLoadMilliseconds { get; private set; }
        public static double MaximumAsyncResourceLoadMilliseconds { get; private set; }
        public static double ReaderOpenMilliseconds { get; private set; }
        public static double MaximumReaderOpenMilliseconds { get; private set; }
        public static long PrefetchCount { get; private set; }
        public static long CancelledPrefetchCount { get; private set; }

        static long Now() => System.Diagnostics.Stopwatch.GetTimestamp();
        static double Elapsed(long started) => (Now() - started) * (1000.0 / System.Diagnostics.Stopwatch.Frequency);
        static void Touch(LinkedListNode<Entry> node) { Recent.Remove(node); Recent.AddFirst(node); }
        static void MakeRoom(long bytes)
        {
            while (Recent.Count > 0 && (Count >= MaximumEntries || RetainedBytes + ReservedPrefetchBytes + bytes > BudgetBytes)) Remove(Recent.Last);
        }
        static void RecordLoad(long started, bool asynchronous = false)
        {
            double elapsed = Elapsed(started); ResourceLoadCount++; ResourceLoadMilliseconds += elapsed;
            MaximumResourceLoadMilliseconds = Math.Max(MaximumResourceLoadMilliseconds, elapsed);
            if (asynchronous)
            {
                AsyncResourceLoadCount++; AsyncResourceLoadMilliseconds += elapsed;
                MaximumAsyncResourceLoadMilliseconds = Math.Max(MaximumAsyncResourceLoadMilliseconds, elapsed);
            }
        }
        static long Estimate(RoaWorldMapHeightCatalog.Binding binding) => binding.Metadata.IndexBytes
            + binding.Source.subMeshCount * RoaWorldMapMeshHeightIndex.SubMeshWords * 4L + 512;
        static bool Warm(RoaWorldMapHeightCatalog.Binding binding, out RoaWorldMapMeshHeightIndex reader)
        {
            reader = null;
            if (!Entries.TryGetValue(binding.Source, out var node)) return false;
            var entry = node.Value;
            if (entry.Reader == null || entry.Reader.IsDisposed || entry.Fingerprint != binding.Metadata.GeometryFingerprint
                || entry.ResourceKey != binding.Metadata.ResourceKey) return false;
            Touch(node); reader = entry.Reader; return true;
        }
        static void Disable(RoaWorldMapHeightCatalog.Binding binding, string reason)
        { binding.Failed = true; binding.FailureReason = reason; LastFallbackReason = reason; }

        // Corrupt candidate IDs can be discovered only when their bucket is queried.
        // Reject the reader before its owned resource can be unloaded, then use the
        // protected legacy sampler rather than letting an exception escape gameplay.
        static bool TryIndexed(RoaWorldMapHeightCatalog.Binding binding, float x, float z, out bool found, out float height)
        {
            found = false; height = 0;
            if (!Warm(binding, out var reader)) return false;
            try { found = reader.TryHeight(x, z, out height); return true; }
            catch (Exception error) when (!(error is OutOfMemoryException))
            {
                if (Entries.TryGetValue(binding.Source, out var node) && ReferenceEquals(node.Value.Reader, reader)) Remove(node);
                Disable(binding, "Height query rejected: " + binding.Context + ": " + error.Message);
                return false;
            }
        }

        /// <summary>Compatibility immediate query; cooperative consumers call SampleHeight to keep resource IO asynchronous.</summary>
        public static bool TryHeight(Mesh mesh, RoaWorldMapHeightCatalog.Binding binding, float x, float z, out float height)
        {
            height = 0;
            if (mesh == null) return false;
            if (binding != null && binding.Matches(mesh))
            {
                if (TryIndexed(binding, x, z, out bool found, out height)) return found;
                if (binding.Matches(mesh))
                {
                    Load(binding);
                    if (TryIndexed(binding, x, z, out found, out height)) return found;
                }
            }
            FallbackQueryCount++;
            return Get(mesh).TryHeight(x, z, out height);
        }

        /// <summary>
        /// Prepare and query one source before the next source can evict it. This
        /// avoids preloading an entire zone whose readers may exceed the LRU budget.
        /// A cache clear cancels the consumer instead of admitting a late reader.
        /// </summary>
        public static IEnumerator SampleHeight(Mesh mesh, RoaWorldMapHeightCatalog.Binding binding, float x, float z, HeightSample result)
        {
            result.Reset();
            if (mesh == null) yield break;
            int generation = _generation;
            while (binding != null && binding.Matches(mesh))
            {
                yield return Prefetch(binding);
                if (generation != _generation) { result.Cancelled = true; yield break; }
                if (TryIndexed(binding, x, z, out bool found, out float height))
                { result.Found = found; result.Height = height; yield break; }
                // Another height consumer may evict a completed reader before this
                // coroutine resumes. Retry asynchronously; never turn that race
                // into a synchronous Resources.Load on the overlay-build path.
                if (binding.Matches(mesh)) yield return null;
            }
            FallbackQueryCount++;
            result.Found = Get(mesh).TryHeight(x, z, out float fallback); result.Height = fallback;
        }
        static RoaWorldMapMeshHeightIndex Load(RoaWorldMapHeightCatalog.Binding binding)
        {
            long estimate = Estimate(binding);
            if (estimate > BudgetBytes) { Disable(binding, "Indexed source exceeds the shared height budget: " + binding.Context); return null; }
            if (Entries.TryGetValue(binding.Source, out var previous)) Remove(previous);
            MakeRoom(estimate);
            // A pending native request owns its reservation until completion.
            if (RetainedBytes + ReservedPrefetchBytes + estimate > BudgetBytes)
            { LastFallbackReason = "Height prefetch reservation prevented indexed admission: " + binding.Context; return null; }
            TextAsset asset = null; bool owns = true;
            try
            {
#if UNITY_EDITOR
                if (RoaWorldMapHeightCatalog.TryProbeAsset(binding.Metadata.ResourceKey, out asset)) owns = false;
                else
#endif
                { long started = Now(); try { asset = Resources.Load<TextAsset>(binding.Metadata.ResourceKey); } finally { RecordLoad(started); } }
                return Admit(binding, asset, owns);
            }
            catch (Exception error) when (!(error is OutOfMemoryException))
            {
                Disable(binding, "Height resource rejected: " + binding.Context + ": " + error.Message); return null;
            }
            finally { if (owns) ReleaseIfUnused(asset); }
        }
        static RoaWorldMapMeshHeightIndex Admit(RoaWorldMapHeightCatalog.Binding binding, TextAsset asset, bool owns)
        {
            if (asset == null) { Disable(binding, "Missing height resource: " + binding.Metadata.ResourceKey); return null; }
            if (Warm(binding, out var warm)) return warm;
            long bytes = (long)asset.GetData<byte>().Length + binding.Source.subMeshCount * RoaWorldMapMeshHeightIndex.SubMeshWords * 4L + 512;
            if (asset.GetData<byte>().Length != binding.Metadata.IndexBytes || bytes > BudgetBytes)
                throw new InvalidOperationException("Height resource byte count changed or exceeds the shared cache budget.");
            if (Entries.TryGetValue(binding.Source, out var old)) Remove(old, asset);
            MakeRoom(bytes);
            if (RetainedBytes + ReservedPrefetchBytes + bytes > BudgetBytes)
                throw new InvalidOperationException("Height resource cannot fit alongside the pending native reservation.");
            long started = Now(); var reader = RoaWorldMapMeshHeightIndex.Open(binding.Source, asset, binding.Metadata.GeometryFingerprint);
            double elapsed = Elapsed(started); ReaderOpenMilliseconds += elapsed; MaximumReaderOpenMilliseconds = Math.Max(MaximumReaderOpenMilliseconds, elapsed);
            var entry = new Entry { Mesh = binding.Source, Reader = reader, Asset = asset, OwnsAsset = owns,
                ResourceKey = binding.Metadata.ResourceKey, Fingerprint = binding.Metadata.GeometryFingerprint, Bytes = reader.EstimatedStorageBytes };
            var node = Recent.AddFirst(entry); Entries.Add(entry.Mesh, node);
            RetainedBytes += entry.Bytes; IndexedCount++; IndexedOpenCount++; return reader;
        }

        /// <summary>At most one native request. Its bytes share the LRU budget, including cancellation until IO completes.</summary>
        public static IEnumerator Prefetch(RoaWorldMapHeightCatalog.Binding binding)
        {
            if (binding == null || !binding.Matches(binding.Source)) yield break;
            if (Warm(binding, out _)) yield break;
            int generation = _generation;
            while (_pending != null)
            {
                if (generation != _generation || !binding.Matches(binding.Source)) yield break;
                yield return null;
            }
            if (generation != _generation || Warm(binding, out _)) yield break;
#if UNITY_EDITOR
            if (RoaWorldMapHeightCatalog.TryProbeAsset(binding.Metadata.ResourceKey, out var probeAsset))
            {
                try { Admit(binding, probeAsset, false); }
                catch (Exception error) when (!(error is OutOfMemoryException)) { Disable(binding, error.Message); }
                yield break;
            }
#endif
            long estimate = Estimate(binding);
            if (estimate > BudgetBytes) { Disable(binding, "Indexed prefetch exceeds shared height budget."); yield break; }
            if (Entries.TryGetValue(binding.Source, out var old)) Remove(old);
            MakeRoom(estimate);
            var pending = new Pending { Binding = binding, ReservedBytes = estimate, Started = Now(), Generation = generation };
            _pending = pending; PrefetchCount++;
            try
            {
                pending.Request = Resources.LoadAsync<TextAsset>(binding.Metadata.ResourceKey);
                pending.Request.completed += _ => Complete(pending);
                if (pending.Request.isDone) Complete(pending);
            }
            catch (Exception error) when (!(error is OutOfMemoryException))
            { pending.Completed = true; _pending = null; RecordLoad(pending.Started, true); Disable(binding, error.Message); }
            while (!pending.Completed) yield return null;
        }
        static void Complete(Pending pending)
        {
            if (pending.Completed) return;
            pending.Completed = true; RecordLoad(pending.Started, true);
            TextAsset asset = pending.Request.asset as TextAsset;
            if (ReferenceEquals(_pending, pending)) _pending = null;
            if (pending.Generation != _generation || !pending.Binding.Matches(pending.Binding.Source))
            { CancelledPrefetchCount++; ReleaseIfUnused(asset); return; }
            try { Admit(pending.Binding, asset, true); }
            catch (Exception error) when (!(error is OutOfMemoryException))
            { Disable(pending.Binding, error.Message); }
            finally { ReleaseIfUnused(asset); }
        }

        /// <summary>Compatibility API for range probes and transient sources. Its pressure protection is retained.</summary>
        public static RoaMeshSurfaceHeight Get(Mesh mesh)
        {
            if (mesh == null) return null;
            if (Entries.TryGetValue(mesh, out var node))
            {
                if (node.Value.Surface != null) { Touch(node); return node.Value.Surface; }
                Remove(node);
            }
            long indices = 0;
            for (int i = 0; i < mesh.subMeshCount; i++) indices += (long)mesh.GetIndexCount(i);
            long estimate = 12L * mesh.vertexCount + 12L * indices + 128L * 1024;
            MakeRoom(estimate);
#if UNITY_WEBGL || UNITY_EDITOR
            if (_bytesBuiltSinceCollection + estimate > CollectionPressureBytes)
            { GC.Collect(); PressureCollectionCount++; _bytesBuiltSinceCollection = 0; }
#endif
            var surface = new RoaMeshSurfaceHeight(mesh); long bytes = surface.EstimatedStorageBytes;
            SamplerBuildCount++; TotalConstructedBytes += bytes; _bytesBuiltSinceCollection += bytes;
            MakeRoom(bytes);
            // An exceptional source remains usable for this query without becoming a permanent allocation.
            if (bytes + ReservedPrefetchBytes > BudgetBytes) return surface;
            node = Recent.AddFirst(new Entry { Mesh = mesh, Surface = surface, Bytes = bytes });
            Entries.Add(mesh, node); RetainedBytes += bytes; return surface;
        }
        static void ReleaseIfUnused(TextAsset asset)
        {
            if (asset == null) return;
            foreach (var entry in Recent) if (ReferenceEquals(entry.Asset, asset)) return;
            Resources.UnloadAsset(asset);
        }
        static void Remove(LinkedListNode<Entry> node, TextAsset preserve = null)
        {
            var entry = node.Value; Recent.Remove(node); Entries.Remove(entry.Mesh); RetainedBytes -= entry.Bytes;
            if (entry.Reader != null) { entry.Reader.Dispose(); IndexedCount--; }
            if (entry.OwnsAsset && entry.Asset != null && !ReferenceEquals(entry.Asset, preserve)) ReleaseIfUnused(entry.Asset);
            entry.Reader = null; entry.Surface = null; entry.Asset = null; entry.Mesh = null;
        }
        public static void Clear()
        {
            _generation++;
            while (Recent.Count > 0) Remove(Recent.Last);
            _bytesBuiltSinceCollection = 0;
        }
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void Reset()
        {
            Clear(); SamplerBuildCount = 0; TotalConstructedBytes = 0; PressureCollectionCount = 0;
            IndexedOpenCount = 0; FallbackQueryCount = 0; LastFallbackReason = null;
            ResourceLoadCount = 0; ResourceLoadMilliseconds = MaximumResourceLoadMilliseconds = 0;
            AsyncResourceLoadCount = 0; AsyncResourceLoadMilliseconds = MaximumAsyncResourceLoadMilliseconds = 0;
            ReaderOpenMilliseconds = MaximumReaderOpenMilliseconds = 0; PrefetchCount = CancelledPrefetchCount = 0;
        }
    }
}
