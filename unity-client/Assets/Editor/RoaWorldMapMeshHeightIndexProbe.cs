#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Small unsaved meshes only; safe in the open editor without changing its scenes.</summary>
    public static class RoaWorldMapMeshHeightIndexProbe
    {
        public const string MenuPath = "Realm of Ashes/Check baked world map height index (synthetic)";
        public const string SavedMeshesMenuPath = "Realm of Ashes/Check baked world map height index (two saved meshes)";
        static void Need(bool value, string message) { if (!value) throw new InvalidOperationException(message); }

        [MenuItem(MenuPath)]
        public static void Run()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode) throw new InvalidOperationException("Synthetic height-index probe requires Edit mode.");
            var report = new JObject { ["status"] = "RUNNING", ["formatVersion"] = RoaWorldMapMeshHeightIndex.FormatVersion,
                ["scope"] = "Unsaved synthetic meshes; no scene or authored mesh edits" };
            var owned = new List<Object>(); int leases = RoaWorldMapMeshHeightIndex.LiveGeometryLeases;
            try
            {
                var cases = new[] { Ordinary(), BaseVertex(), InterleavedStreams(), UInt32(), ThinAndDegenerate(), DegenerateThreshold(), DegenerateOnly() };
                owned.AddRange(cases); var rows = new JArray(); int samples = 0; float maximumError = 0;
                foreach (Mesh mesh in cases)
                {
                    var bake = RoaWorldMapMeshHeightIndexBaker.Bake(mesh);
                    if (mesh.name == "legacy-degenerate-cutoff")
                        Need(bake.Triangles == 3 && bake.IndexedTriangles == 1 && bake.SkippedDegenerateTriangles == 2,
                            "Baked determinant filtering changed the reference cutoff.");
                    if (mesh.name == "all-degenerate-empty-index")
                        Need(bake.IndexedTriangles == 0 && bake.SkippedDegenerateTriangles == 1 && bake.BucketReferences == 0,
                            "An entirely rejected surface retained candidates.");
                    var repeated = RoaWorldMapMeshHeightIndexBaker.Bake(mesh);
                    Need(bake.GeometryFingerprint == repeated.GeometryFingerprint && bake.Bytes.SequenceEqual(repeated.Bytes), "Height bake is not deterministic: " + mesh.name);
                    var asset = Asset(bake.Bytes); owned.Add(asset);
                    RoaWorldMapMeshHeightIndexBaker.ValidateForBuild(mesh, asset, bake.GeometryFingerprint);
                    var reference = new RoaMeshSurfaceHeight(mesh);
                    int compared = 0, maximumCandidates = 0; long candidates = 0, boundsPasses = 0; float error = 0;
                    using (var reader = RoaWorldMapMeshHeightIndex.Open(mesh, asset, bake.GeometryFingerprint))
                    {
                        foreach (Vector2 point in Points(mesh))
                        {
                            bool wanted = reference.TryHeight(point.x, point.y, out float expected);
                            bool hit = reader.TryHeight(point.x, point.y, out float actual);
                            candidates += reader.LastQueryCandidateCount; maximumCandidates = Math.Max(maximumCandidates, reader.LastQueryCandidateCount);
                            boundsPasses += reader.LastQueryBoundsPassCount;
                            Need(hit == wanted && (!hit || Mathf.Abs(expected - actual) <= .00001f), "Exact triangle height changed: " + mesh.name + " at " + point);
                            if (hit) error = Mathf.Max(error, Mathf.Abs(expected - actual));
                            compared++;
                        }
                        Need(!reader.TryHeight(float.NaN, 0, out _) && !reader.TryHeight(0, float.PositiveInfinity, out _), "Nonfinite query was accepted.");
                        // Warm up before checking the query-only allocation path.
                        reader.TryHeight(mesh.bounds.center.x, mesh.bounds.center.z, out _);
                        long counterBefore = GC.GetAllocatedBytesForCurrentThread();
                        var counterSample = new byte[1024]; bool allocationCounterAvailable = GC.GetAllocatedBytesForCurrentThread() > counterBefore;
                        GC.KeepAlive(counterSample);
                        long before = GC.GetAllocatedBytesForCurrentThread();
                        for (int i = 0; i < 1000; i++) reader.TryHeight(mesh.bounds.center.x, mesh.bounds.center.z, out _);
                        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
                        Need(!allocationCounterAvailable || allocated == 0, "Baked height queries allocated managed memory: " + allocated);
                        rows.Add(new JObject { ["mesh"] = mesh.name, ["samples"] = compared, ["maximumHeightError"] = error,
                            ["indexBytes"] = bake.Bytes.Length, ["referenceSamplerBytes"] = reference.EstimatedStorageBytes,
                            ["quantizedBoundsBytes"] = reader.QuantizedBoundsBytes,
                            ["triangles"] = bake.Triangles, ["indexedTriangles"] = bake.IndexedTriangles,
                            ["skippedDegenerateTriangles"] = bake.SkippedDegenerateTriangles, ["bucketReferences"] = bake.BucketReferences,
                            ["gridSide"] = reader.GridSide, ["localBucketReferences"] = reader.LocalBucketReferences,
                            ["overflowTriangles"] = reader.OverflowTriangles, ["maximumLocalBucketCandidates"] = reader.MaximumLocalBucketCandidates,
                            ["sampleMeanCandidates"] = (double)candidates / compared, ["sampleMaximumCandidates"] = maximumCandidates,
                            ["sampleMeanQuantizedBoundsPasses"] = (double)boundsPasses / compared,
                            ["positionStream"] = mesh.GetVertexAttributeStream(VertexAttribute.Position),
                            ["positionStride"] = mesh.GetVertexBufferStride(mesh.GetVertexAttributeStream(VertexAttribute.Position)),
                            ["indexFormat"] = mesh.indexFormat.ToString(), ["allocationCounterAvailable"] = allocationCounterAvailable,
                            ["warmQueryManagedBytes"] = allocationCounterAvailable ? (JToken)allocated : JValue.CreateNull() });
                    }
                    Need(RoaWorldMapMeshHeightIndex.LiveGeometryLeases == leases, "Reader disposal retained a geometry lease.");
                    samples += compared; maximumError = Mathf.Max(maximumError, error);
                }
                CheckStaleAndMalformed(cases[0], owned, leases);
                CheckCache(cases, owned, leases);
                CheckFineGrid(owned, report);
                CheckQuantizedBounds(owned, report);
                CheckUnsupported(owned);
                Need(RoaWorldMapMeshHeightIndex.LiveGeometryLeases == leases, "Synthetic probe leaked a geometry lease.");
                report["status"] = "PASS"; report["meshes"] = rows; report["samples"] = samples; report["maximumHeightError"] = maximumError;
                report["deterministicBytes"] = true; report["sameSizeGeometryEditRejected"] = true;
                report["malformedDataRejected"] = true; report["cacheEvictionDisposesLeases"] = true;
                report["unsupportedPositionAndTopologyRejected"] = true; report["legacyHeightCacheChanged"] = false;
                report["externalDisposeReopensReader"] = true;
            }
            catch (Exception error) { report["status"] = "FAIL"; report["error"] = error.ToString(); throw; }
            finally
            {
                foreach (Object obj in owned) if (obj != null) Object.DestroyImmediate(obj);
                Directory.CreateDirectory("Logs"); File.WriteAllText("Logs/world-map-mesh-height-index-probe.json", report.ToString());
                Debug.Log("[WORLD MAP HEIGHT INDEX] " + report.ToString(Newtonsoft.Json.Formatting.None));
            }
        }

        static TextAsset Asset(byte[] bytes) => new TextAsset(new ReadOnlySpan<byte>(bytes)) { name = "Unsaved height-index probe bytes", hideFlags = HideFlags.DontSave };
        static Mesh Ordinary()
        {
            // Two islands leave a real hole between them; overlapping faces
            // check containing-triangle priority and highest-surface behavior.
            var mesh = new Mesh { name = "islands-overlap-and-hole", hideFlags = HideFlags.DontSave };
            mesh.vertices = new[] { new Vector3(-4, 0, -2), new Vector3(-1, 1, -2), new Vector3(-4, 2, 2),
                new Vector3(1, 0, -2), new Vector3(4, 2, -2), new Vector3(4, 1, 2),
                new Vector3(-4, 3, -2), new Vector3(-1, 4, -2), new Vector3(-4, 5, 2) };
            mesh.triangles = new[] { 0, 1, 2, 3, 4, 5, 6, 7, 8 }; mesh.RecalculateBounds(); return mesh;
        }
        static Mesh BaseVertex()
        {
            var mesh = new Mesh { name = "uint16-submeshes-baseVertex-and-indexStart", hideFlags = HideFlags.DontSave };
            mesh.vertices = new[] { new Vector3(0, 0, 0), new Vector3(2, 1, 0), new Vector3(0, 2, 2),
                new Vector3(0, 4, 0), new Vector3(2, 5, 0), new Vector3(0, 6, 2) };
            mesh.SetIndexBufferParams(12, IndexFormat.UInt16);
            mesh.SetIndexBufferData(new ushort[] { 0, 0, 0, 0, 1, 2, 0, 1, 2, 0, 0, 0 }, 0, 0, 12);
            mesh.subMeshCount = 3;
            mesh.SetSubMesh(0, new SubMeshDescriptor(3, 3) { baseVertex = 3 });
            mesh.SetSubMesh(1, new SubMeshDescriptor(6, 0));
            mesh.SetSubMesh(2, new SubMeshDescriptor(6, 3)); mesh.RecalculateBounds(); return mesh;
        }
        struct PositionUv { public Vector3 Position; public Vector2 Uv; }
        static Mesh InterleavedStreams()
        {
            var mesh = new Mesh { name = "separate-position-stream-with-20-byte-stride", hideFlags = HideFlags.DontSave };
            mesh.SetVertexBufferParams(3, new VertexAttributeDescriptor(VertexAttribute.Position, VertexAttributeFormat.Float32, 3, 1),
                new VertexAttributeDescriptor(VertexAttribute.Normal, VertexAttributeFormat.Float32, 3, 0),
                new VertexAttributeDescriptor(VertexAttribute.TexCoord0, VertexAttributeFormat.Float32, 2, 1));
            mesh.SetVertexBufferData(new[] { Vector3.up, Vector3.up, Vector3.up }, 0, 0, 3, 0);
            mesh.SetVertexBufferData(new[] { new PositionUv { Position = new Vector3(-2, 0, -2), Uv = Vector2.zero },
                new PositionUv { Position = new Vector3(2, 4, -2), Uv = Vector2.right }, new PositionUv { Position = new Vector3(-2, 2, 2), Uv = Vector2.up } }, 0, 0, 3, 1);
            mesh.SetTriangles(new[] { 0, 1, 2 }, 0); mesh.RecalculateBounds(); return mesh;
        }
        static Mesh UInt32()
        {
            var mesh = new Mesh { name = "uint32-index-buffer", indexFormat = IndexFormat.UInt32, hideFlags = HideFlags.DontSave };
            mesh.vertices = new[] { new Vector3(-2, 0, -2), new Vector3(2, 1, -2), new Vector3(-2, 3, 2), new Vector3(2, 4, 2) };
            mesh.triangles = new[] { 0, 1, 2, 1, 3, 2 }; mesh.RecalculateBounds(); return mesh;
        }
        static Mesh ThinAndDegenerate()
        {
            var mesh = new Mesh { name = "thin-serialized-bank-and-degenerate-face", hideFlags = HideFlags.DontSave };
            mesh.vertices = new[] { new Vector3(400.003f, 3.4f, 190.001f), new Vector3(420.039f, 7.6f, 190.011f),
                new Vector3(419.993f, 8.1f, 190.013f), new Vector3(420, 80, 191), new Vector3(420, 0, 192), new Vector3(420, 8, 193) };
            mesh.triangles = new[] { 0, 1, 2, 3, 4, 5 }; mesh.RecalculateBounds(); return mesh;
        }
        static Mesh DegenerateThreshold()
        {
            var mesh = new Mesh { name = "legacy-degenerate-cutoff", hideFlags = HideFlags.DontSave };
            mesh.vertices = new[] { new Vector3(0, 80, 0), new Vector3(1, 80, 0), new Vector3(0, 80, .000000099f),
                new Vector3(0, 2, 0), new Vector3(1, 2, 0), new Vector3(0, 2, .000000101f),
                new Vector3(0, 90, 0), new Vector3(1, 90, 0), new Vector3(2, 90, 0) };
            mesh.triangles = new[] { 0, 1, 2, 3, 4, 5, 6, 7, 8 }; mesh.RecalculateBounds(); return mesh;
        }
        static Mesh DegenerateOnly()
        {
            var mesh = new Mesh { name = "all-degenerate-empty-index", hideFlags = HideFlags.DontSave };
            mesh.vertices = new[] { new Vector3(0, 1, 0), new Vector3(1, 2, 1), new Vector3(2, 3, 2) };
            mesh.triangles = new[] { 0, 1, 2 }; mesh.RecalculateBounds(); return mesh;
        }
        static IEnumerable<Vector2> Points(Mesh mesh)
        {
            Bounds bounds = mesh.bounds;
            for (int z = 0; z <= 16; z++) for (int x = 0; x <= 16; x++)
                yield return new Vector2(Mathf.Lerp(bounds.min.x, bounds.max.x, x / 16f), Mathf.Lerp(bounds.min.z, bounds.max.z, z / 16f));
            foreach (Vector3 vertex in mesh.vertices)
            {
                yield return new Vector2(vertex.x, vertex.z);
                yield return new Vector2(vertex.x - .000001f, vertex.z + .000001f);
                yield return new Vector2(vertex.x + .000001f, vertex.z - .000001f);
            }
            Vector3[] vertices = mesh.vertices; int[] indices = mesh.triangles;
            for (int i = 0; i < indices.Length; i += 3)
            {
                Vector3 centre = (vertices[indices[i]] + vertices[indices[i + 1]] + vertices[indices[i + 2]]) / 3;
                yield return new Vector2(centre.x, centre.z);
            }
            var random = new System.Random(1937);
            for (int i = 0; i < 128; i++) yield return new Vector2(Mathf.Lerp(bounds.min.x, bounds.max.x, (float)random.NextDouble()), Mathf.Lerp(bounds.min.z, bounds.max.z, (float)random.NextDouble()));
            yield return new Vector2(bounds.min.x - 1, bounds.min.z - 1);
            yield return new Vector2(bounds.max.x + 1, bounds.max.z + 1);
        }
        static void Reject(Action action, string message)
        {
            bool rejected = false;
            try { action(); } catch (InvalidOperationException) { rejected = true; } catch (ArgumentException) { rejected = true; } catch (NotSupportedException) { rejected = true; }
            Need(rejected, message);
        }
        static void CheckStaleAndMalformed(Mesh mesh, List<Object> owned, int leases)
        {
            var baked = RoaWorldMapMeshHeightIndexBaker.Bake(mesh); var asset = Asset(baked.Bytes); owned.Add(asset);
            Reject(() => { using var reader = RoaWorldMapMeshHeightIndex.Open(mesh, asset, new string('0', 64)); }, "Wrong geometry stamp was accepted.");
            foreach (int word in new[] { 0, 1, 2, 3, 11, 19, 31 })
            {
                byte[] invalid = (byte[])baked.Bytes.Clone(); invalid[word * 4] ^= 1; var corrupt = Asset(invalid); owned.Add(corrupt);
                Reject(() => { using var reader = RoaWorldMapMeshHeightIndex.Open(mesh, corrupt, baked.GeometryFingerprint); }, "Malformed index header was accepted: " + word);
                Need(RoaWorldMapMeshHeightIndex.LiveGeometryLeases == leases, "Rejected index retained a lease.");
            }
            byte[] truncated = new byte[baked.Bytes.Length - 1]; Array.Copy(baked.Bytes, truncated, truncated.Length); var shortAsset = Asset(truncated); owned.Add(shortAsset);
            Reject(() => { using var reader = RoaWorldMapMeshHeightIndex.Open(mesh, shortAsset, baked.GeometryFingerprint); }, "Truncated index was accepted.");
            byte[] alteredPayload = (byte[])baked.Bytes.Clone(); alteredPayload[alteredPayload.Length - 1] ^= 1;
            var changedPayload = Asset(alteredPayload); owned.Add(changedPayload);
            Reject(() => RoaWorldMapMeshHeightIndexBaker.ValidateForBuild(mesh, changedPayload, baked.GeometryFingerprint), "Changed bucket payload bypassed the build gate.");
            Bounds savedBounds = mesh.bounds; Vector3[] vertices = mesh.vertices; vertices[1].y += .125f; mesh.vertices = vertices; mesh.bounds = savedBounds;
            Reject(() => RoaWorldMapMeshHeightIndexBaker.ValidateForBuild(mesh, asset, baked.GeometryFingerprint), "Same-size interior geometry edit bypassed the build gate.");
            vertices[1].y -= .125f; mesh.vertices = vertices; mesh.bounds = savedBounds;
            using (var reader = RoaWorldMapMeshHeightIndex.Open(mesh, asset, baked.GeometryFingerprint))
            { reader.Dispose(); reader.Dispose(); Reject(() => reader.TryHeight(0, 0, out _), "Disposed reader was reusable."); }
            Need(RoaWorldMapMeshHeightIndex.LiveGeometryLeases == leases, "Disposal was not idempotent.");
        }
        static void CheckCache(Mesh[] meshes, List<Object> owned, int leases)
        {
            using var cache = new RoaWorldMapMeshHeightIndexCache(256 * 1024, 2);
            var readers = new List<RoaWorldMapMeshHeightIndex>();
            for (int i = 0; i < 3; i++)
            {
                var bake = RoaWorldMapMeshHeightIndexBaker.Bake(meshes[i]); var asset = Asset(bake.Bytes); owned.Add(asset);
                var reader = cache.Get(meshes[i], asset, bake.GeometryFingerprint);
                Need(ReferenceEquals(reader, cache.Get(meshes[i], asset, bake.GeometryFingerprint)), "Warm cache reopened a geometry lease.");
                if (i == 0)
                {
                    reader.Dispose();
                    Need(RoaWorldMapMeshHeightIndex.LiveGeometryLeases == leases, "External reader disposal retained a lease.");
                    var recovered = cache.Get(meshes[i], asset, bake.GeometryFingerprint);
                    Need(!ReferenceEquals(reader, recovered) && !recovered.IsDisposed
                        && recovered.TryHeight(meshes[i].bounds.min.x, meshes[i].bounds.min.z, out _),
                        "Cache returned an externally disposed reader instead of reopening it.");
                    Need(RoaWorldMapMeshHeightIndex.LiveGeometryLeases == leases + 1, "Cache recovery lost or duplicated a lease.");
                    reader = recovered;
                }
                readers.Add(reader);
                Need(cache.Count <= 2 && cache.RetainedBytes <= 256 * 1024, "Baked cache exceeded its limit.");
            }
            Need(readers[0].IsDisposed && !readers[1].IsDisposed && !readers[2].IsDisposed, "LRU eviction did not release only the oldest lease.");
            cache.Clear(); Need(cache.Count == 0 && cache.RetainedBytes == 0 && readers.TrueForAll(r => r.IsDisposed), "Cache clear retained native readers.");
            Need(RoaWorldMapMeshHeightIndex.LiveGeometryLeases == leases, "Cache clear leaked a native lease.");
        }

        static void CheckFineGrid(List<Object> owned, JObject report)
        {
            var mesh = new Mesh { name = "fine-cell-extrapolation-and-old-coarse-membership", hideFlags = HideFlags.DontSave }; owned.Add(mesh);
            mesh.vertices = new[] {
                new Vector3(8.125f, 2, 8.125f), new Vector3(8.2f, 2.01f, 8.125f), new Vector3(8.125f, 2.02f, 8.2f),
                new Vector3(8, 3, 10.125f), new Vector3(8.075f, 3.01f, 10.125f), new Vector3(8, 3.02f, 10.2f),
                new Vector3(0, 0, 9), new Vector3(32, 0, 9), new Vector3(0, 0, 32), new Vector3(0, 0, 0) };
            mesh.triangles = new[] { 0, 1, 2, 3, 4, 5, 6, 7, 8 }; mesh.RecalculateBounds();
            var baked = RoaWorldMapMeshHeightIndexBaker.Bake(mesh, 256); var asset = Asset(baked.Bytes); owned.Add(asset);
            RoaWorldMapMeshHeightIndexBaker.ValidateForBuild(mesh, asset, baked.GeometryFingerprint);
            var reference = new RoaMeshSurfaceHeight(mesh);
            // The broad ground contains the coarse-edge test, but leaves the
            // fine-edge query uncovered: a containing face must otherwise win
            // over the elevated extrapolation in the reference sampler.
            float fineOutside = 8.125f - .000001f;
            Need(RoaWorldMapMeshHeightIndex.Bucket(fineOutside, 0, 32, 256) < RoaWorldMapMeshHeightIndex.Bucket(8.125f, 0, 32, 256)
                && RoaWorldMapMeshHeightIndex.Bucket(fineOutside, 0, 32) == RoaWorldMapMeshHeightIndex.Bucket(8.125f, 0, 32),
                "Fine-grid fixture did not cross only a fine-cell boundary after float serialization.");
            Need(reference.TryHeight(fineOutside, 8.14f, out float fineFallback) && fineFallback > 1,
                "Fine-grid fixture did not exercise accepted legacy extrapolation across a fine-cell boundary.");
            Need(reference.TryHeight(8 - .000001f, 10.14f, out float coarseFallback) && coarseFallback < 1,
                "Fine-grid fixture did not exercise legacy coarse-bucket exclusion.");
            int queries = 0;
            using (var reader = RoaWorldMapMeshHeightIndex.Open(mesh, asset, baked.GeometryFingerprint))
            {
                foreach (Vector2 p in Points(mesh))
                {
                    bool wanted = reference.TryHeight(p.x, p.y, out float expected), hit = reader.TryHeight(p.x, p.y, out float actual);
                    Need(hit == wanted && (!hit || Mathf.Abs(expected - actual) <= .00001f), "Fine grid changed old coarse edge eligibility at " + p); queries++;
                }
                foreach (Vector2 p in new[] { new Vector2(8.125f - .000001f, 8.14f), new Vector2(8.14f, 8.125f - .000001f),
                    new Vector2(8 - .000001f, 10.14f), new Vector2(8, 10.14f) })
                {
                    bool wanted = reference.TryHeight(p.x, p.y, out float expected), hit = reader.TryHeight(p.x, p.y, out float actual);
                    Need(hit == wanted && (!hit || Mathf.Abs(expected - actual) <= .00001f), "Fine edge fallback changed at " + p); queries++;
                }
                Need(reader.GridSide == 256 && reader.OverflowTriangles == 1 && reader.LocalBucketReferences <= 2 * RoaWorldMapMeshHeightIndex.MaximumBucketCopies,
                    "Fine index did not separate its broad triangle from the two small local faces.");
            }
            var broad = new Mesh { name = "hundred-full-span-triangles", hideFlags = HideFlags.DontSave }; owned.Add(broad);
            var vertices = new Vector3[300]; var indices = new int[300];
            for (int i = 0; i < 100; i++)
            {
                vertices[i * 3] = new Vector3(0, i * .01f, 0); vertices[i * 3 + 1] = new Vector3(32, i * .01f, 0);
                vertices[i * 3 + 2] = new Vector3(0, i * .01f, 32);
                indices[i * 3] = i * 3; indices[i * 3 + 1] = i * 3 + 1; indices[i * 3 + 2] = i * 3 + 2;
            }
            broad.vertices = vertices; broad.triangles = indices; broad.RecalculateBounds();
            var broadBake = RoaWorldMapMeshHeightIndexBaker.Bake(broad, 256); var broadAsset = Asset(broadBake.Bytes); owned.Add(broadAsset);
            Need(broadBake.OverflowTriangles == 100 && broadBake.LocalBucketReferences == 0 && broadBake.Bytes.Length < 300000,
                "Broad triangles were replicated into the 256-grid instead of stored once.");
            using (var reader = RoaWorldMapMeshHeightIndex.Open(broad, broadAsset, broadBake.GeometryFingerprint))
                Need(reader.TryHeight(3, 4, out float height) && Mathf.Abs(height - .99f) < .00001f && reader.LastQueryCandidateCount == 100,
                    "Broad-triangle merge changed the highest overlapping surface.");
            Need(RoaWorldMapMeshHeightIndexBaker.SelectGridSide(100) == 32 && RoaWorldMapMeshHeightIndexBaker.SelectGridSide(1000000) == 256,
                "Adaptive index resolution lost its small/dense mesh bounds.");
            Reject(() => RoaWorldMapMeshHeightIndexBaker.Bake(mesh, 48), "Unsupported grid resolution was accepted.");
            report["fineGrid"] = new JObject { ["side"] = 256, ["exactComparisons"] = queries, ["expandedFineEdgeFallback"] = true,
                ["oldCoarseExclusion"] = true, ["broadTriangles"] = 100, ["broadIndexBytes"] = broadBake.Bytes.Length,
                ["fullSpanReferenceCount"] = broadBake.BucketReferences, ["localReferenceCount"] = broadBake.LocalBucketReferences };
        }

        static float AdjacentFloat(float value, bool greater)
        {
            if (value == 0) return greater ? float.Epsilon : -float.Epsilon;
            int bits = BitConverter.SingleToInt32Bits(value);
            return BitConverter.Int32BitsToSingle(bits + ((value > 0) == greater ? 1 : -1));
        }

        static void CheckQuantizedBounds(List<Object> owned, JObject report)
        {
            int boundaryComparisons = 0;
            foreach (Vector2 domain in new[] { new Vector2(-512.03125f, 3072.0625f), new Vector2(400.003f, 420.039f),
                new Vector2(-.00001f, .00001f), new Vector2(100000000, 100000128), Vector2.zero })
            {
                double scale = RoaWorldMapMeshHeightIndex.QuantizationScale(domain.x, domain.y);
                foreach (int code in new[] { 0, 1, 2, 12345, 32767, 32768, 65533, 65534, 65535 })
                {
                    float at = scale == 0 ? domain.x : (float)(domain.x + code / scale);
                    var nearby = new[] { AdjacentFloat(at, false), at, AdjacentFloat(at, true) };
                    foreach (float low in nearby) foreach (float high in nearby) foreach (float point in nearby)
                    {
                        if (low > point || point > high) continue;
                        int lower = RoaWorldMapMeshHeightIndex.QuantizeCoordinate(low, domain.x, scale);
                        int upper = RoaWorldMapMeshHeightIndex.QuantizeCoordinate(high, domain.x, scale, true);
                        int query = RoaWorldMapMeshHeightIndex.QuantizeCoordinate(point, domain.x, scale);
                        Need(lower <= query && query <= upper, "Outward packed bounds rejected an exact interval hit at a quantization boundary.");
                        boundaryComparisons++;
                    }
                }
            }

            var mesh = new Mesh { name = "packed-bounds-reject-before-vertex-plane", hideFlags = HideFlags.DontSave }; owned.Add(mesh);
            mesh.vertices = new[] { new Vector3(8.125f, 2, 8.125f), new Vector3(8.2f, 2.01f, 8.125f), new Vector3(8.125f, 2.02f, 8.2f),
                new Vector3(0, 0, 0), new Vector3(32, 0, 32) };
            mesh.triangles = new[] { 0, 1, 2 }; mesh.RecalculateBounds();
            var bake = RoaWorldMapMeshHeightIndexBaker.Bake(mesh, 32); var asset = Asset(bake.Bytes); owned.Add(asset);
            var reference = new RoaMeshSurfaceHeight(mesh); int exactComparisons = 0;
            using (var reader = RoaWorldMapMeshHeightIndex.Open(mesh, asset, bake.GeometryFingerprint))
            {
                Need(!reader.TryHeight(8.9f, 8.9f, out _) && reader.LastQueryCandidateCount == 1
                    && reader.LastQueryBoundsPassCount == 0 && reader.LastQueryPlaneCount == 0,
                    "Packed bounds failed to reject a shared-bucket miss before triangle vertex/plane evaluation.");
                foreach (Vector2 point in Points(mesh))
                {
                    bool wanted = reference.TryHeight(point.x, point.y, out float expected), hit = reader.TryHeight(point.x, point.y, out float actual);
                    Need(hit == wanted && (!hit || Mathf.Abs(expected - actual) <= .00001f), "Packed bounds changed exact triangle behavior at " + point);
                    exactComparisons++;
                }
                Need(reader.QuantizedBoundsBytes == 8 && bake.QuantizedBoundsBytes == 8
                    && reader.EstimatedStorageBytes >= bake.Bytes.Length,
                    "Packed candidate bounds were omitted from the owned-byte accounting.");
            }
            report["quantizedBounds"] = new JObject { ["coordinateBits"] = 16, ["bytesPerOriginalTriangle"] = 8,
                ["boundaryComparisons"] = boundaryComparisons, ["exactComparisons"] = exactComparisons,
                ["sharedBucketMissRejectedBeforeVertices"] = true, ["outwardRounding"] = true };
        }

        [MenuItem(SavedMeshesMenuPath)]
        public static void RunTwoSavedMeshes()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode) throw new InvalidOperationException("Saved height-index probe requires Edit mode.");
            int leases = RoaWorldMapMeshHeightIndex.LiveGeometryLeases;
            var rows = new JArray();
            var report = new JObject { ["status"] = "RUNNING", ["formatVersion"] = RoaWorldMapMeshHeightIndex.FormatVersion,
                ["startedUtc"] = DateTime.UtcNow.ToString("o"), ["meshes"] = rows,
                ["scope"] = "Two existing saved mobile ground meshes, one at a time; no global scene load, asset bake or scene annotation",
                ["timingScope"] = "Synchronous editor measurements with resident source/index data; excludes browser/network/Resources asset-load latency",
                ["sourceAssetsExplicitlyUnloaded"] = false };
            try
            {
                foreach (string zone in new[] { "z_15_10", "z_10_07" })
                {
                    rows.Add(MeasureSavedMesh(zone, leases));
                    Need(RoaWorldMapMeshHeightIndex.LiveGeometryLeases == leases, "Saved-mesh check retained a native lease.");
                }
                bool performancePassed = rows.All(row => (bool)row["warmQueryWithin25PercentReferenceMargin"]);
                report["correctnessStatus"] = "PASS";
                report["performanceStatus"] = performancePassed ? "PASS" : "FAIL";
                report["status"] = performancePassed ? "PASS" : "QUALIFIED_FAIL";
                report["finishedUtc"] = DateTime.UtcNow.ToString("o");
                report["savedSceneOrSourceMeshWritten"] = false;
                report["legacyHeightCacheRetainedBytesAtFinish"] = RoaWorldMapHeightCache.RetainedBytes;
            }
            catch (Exception error) { report["status"] = "FAIL"; report["error"] = error.ToString(); throw; }
            finally
            {
                RoaWorldMapHeightCache.Clear();
                Directory.CreateDirectory("Logs"); File.WriteAllText("Logs/world-map-mesh-height-index-saved-probe-v" + RoaWorldMapMeshHeightIndex.FormatVersion + ".json", report.ToString());
                Debug.Log("[WORLD MAP SAVED HEIGHT INDEX] " + report.ToString(Newtonsoft.Json.Formatting.None));
            }
        }

        static double Elapsed(long started) => (System.Diagnostics.Stopwatch.GetTimestamp() - started) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;

        static JObject MeasureSavedMesh(string zone, int leases)
        {
            string path = "Assets/Art/Kromka/WorldSectorSurfaces/" + zone + ".asset";
            long started = System.Diagnostics.Stopwatch.GetTimestamp();
            // Loading subassets never opens a scene or changes its objects.
            Mesh mesh = AssetDatabase.LoadAllAssetsAtPath(path).OfType<Mesh>()
                .Single(m => m.name == "WorldSectorGround_" + zone + "_16_3");
            double sourceLoadMs = Elapsed(started);
            Need(mesh.isReadable && mesh.vertexCount >= 3, "Saved mobile height source is not readable: " + zone);
            TextAsset asset = null;
            RoaWorldMapMeshHeightIndex reader = null;
            RoaWorldMapHeightCache.Clear();
            try
            {
                started = System.Diagnostics.Stopwatch.GetTimestamp();
                var bake = RoaWorldMapMeshHeightIndexBaker.Bake(mesh);
                double bakeMs = Elapsed(started);
                started = System.Diagnostics.Stopwatch.GetTimestamp(); asset = Asset(bake.Bytes);
                double indexAssetCreationMs = Elapsed(started);
                // This is the same mandatory gate required before publishing a
                // mesh/index pair. It detects changes beyond counts and bounds.
                started = System.Diagnostics.Stopwatch.GetTimestamp();
                RoaWorldMapMeshHeightIndexBaker.ValidateForBuild(mesh, asset, bake.GeometryFingerprint);
                double validationMs = Elapsed(started);
                Vector2[] points = SavedPoints(mesh).ToArray();
                Need(points.Length >= 1089, "Saved mesh verification lost its full bounds grid.");

                int collections = RoaWorldMapHeightCache.PressureCollectionCount;
                long builds = RoaWorldMapHeightCache.SamplerBuildCount;
                started = System.Diagnostics.Stopwatch.GetTimestamp();
                var reference = RoaWorldMapHeightCache.Get(mesh);
                double fallbackColdMs = Elapsed(started);
                int pressureCollections = RoaWorldMapHeightCache.PressureCollectionCount - collections;
                Need(pressureCollections > 0 && RoaWorldMapHeightCache.SamplerBuildCount == builds + 1,
                    "Existing large-mesh cold fallback no longer exercises its memory-pressure collection.");
                Need(RoaWorldMapHeightCache.RetainedBytes <= RoaWorldMapHeightCache.BudgetBytes,
                    "Existing cold fallback exceeded its retained-memory budget.");

                var expected = new float[points.Length]; var hits = new bool[points.Length];
                var referenceTicks = new long[points.Length];
                for (int i = 0; i < points.Length; i++)
                {
                    long before = System.Diagnostics.Stopwatch.GetTimestamp();
                    hits[i] = reference.TryHeight(points[i].x, points[i].y, out expected[i]);
                    referenceTicks[i] = System.Diagnostics.Stopwatch.GetTimestamp() - before;
                }
                collections = RoaWorldMapHeightCache.PressureCollectionCount; builds = RoaWorldMapHeightCache.SamplerBuildCount;
                started = System.Diagnostics.Stopwatch.GetTimestamp();
                reader = RoaWorldMapMeshHeightIndex.Open(mesh, asset, bake.GeometryFingerprint);
                double coldOpenMs = Elapsed(started);
                long storage = reader.EstimatedStorageBytes;
                Need(storage < reference.EstimatedStorageBytes / 2, "Baked index did not materially reduce the two worst sampler allocations.");
                Vector2 first = points[points.Length / 2];
                started = System.Diagnostics.Stopwatch.GetTimestamp(); reader.TryHeight(first.x, first.y, out _);
                double firstQueryMs = Elapsed(started);
                var queryTicks = new long[points.Length]; var queryCandidates = new long[points.Length];
                var queryBoundsPasses = new long[points.Length]; var queryPlanes = new long[points.Length];
                float maximumError = 0; int hitCount = 0;
                for (int i = 0; i < points.Length; i++)
                {
                    long before = System.Diagnostics.Stopwatch.GetTimestamp();
                    bool hit = reader.TryHeight(points[i].x, points[i].y, out float actual);
                    queryTicks[i] = System.Diagnostics.Stopwatch.GetTimestamp() - before;
                    queryCandidates[i] = reader.LastQueryCandidateCount; queryPlanes[i] = reader.LastQueryPlaneCount;
                    queryBoundsPasses[i] = reader.LastQueryBoundsPassCount;
                    Need(hit == hits[i] && (!hit || Mathf.Abs(expected[i] - actual) <= .00001f),
                        "Saved mesh exact height differs: " + zone + " at " + points[i]);
                    if (hit) { hitCount++; maximumError = Mathf.Max(maximumError, Mathf.Abs(actual - expected[i])); }
                }
                long counterBefore = GC.GetAllocatedBytesForCurrentThread(); var allocationSample = new byte[1024];
                bool allocationCounterAvailable = GC.GetAllocatedBytesForCurrentThread() > counterBefore; GC.KeepAlive(allocationSample);
                long beforeQueries = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < points.Length; i++) reader.TryHeight(points[i].x, points[i].y, out _);
                long queryAllocation = GC.GetAllocatedBytesForCurrentThread() - beforeQueries;
                Need(!allocationCounterAvailable || queryAllocation == 0, "Saved baked queries allocate managed memory.");
                Need(RoaWorldMapHeightCache.PressureCollectionCount == collections && RoaWorldMapHeightCache.SamplerBuildCount == builds,
                    "Baked index path rebuilt the old sampler or invoked its pressure collection.");
                reader.Dispose(); reader = null;
                Need(RoaWorldMapMeshHeightIndex.LiveGeometryLeases == leases, "Saved reader disposal retained its source geometry.");
                double coldCacheOpenMs;
                using (var cache = new RoaWorldMapMeshHeightIndexCache())
                {
                    started = System.Diagnostics.Stopwatch.GetTimestamp();
                    var cached = cache.Get(mesh, asset, bake.GeometryFingerprint); coldCacheOpenMs = Elapsed(started);
                    Need(ReferenceEquals(cached, cache.Get(mesh, asset, bake.GeometryFingerprint)), "Saved cache warm hit rebuilt the index.");
                    Need(cache.RetainedBytes == storage && cache.RetainedBytes <= RoaWorldMapHeightCache.BudgetBytes,
                        "Saved native index cache exceeded its budget.");
                    cache.Clear(); Need(cached.IsDisposed && cache.Count == 0 && cache.RetainedBytes == 0,
                        "Saved cache clear retained the native index.");
                }
                int worstQuery = Array.IndexOf(queryTicks, queryTicks.Max());
                var worstQuerySample = new JObject { ["x"] = points[worstQuery].x, ["z"] = points[worstQuery].y,
                    ["milliseconds"] = queryTicks[worstQuery] * (1000.0 / System.Diagnostics.Stopwatch.Frequency),
                    ["candidates"] = queryCandidates[worstQuery], ["quantizedBoundsPasses"] = queryBoundsPasses[worstQuery],
                    ["planes"] = queryPlanes[worstQuery] };
                JObject referenceDistribution = Distribution(referenceTicks), bakedDistribution = Distribution(queryTicks);
                double totalRatio = (double)bakedDistribution["totalMilliseconds"] / Math.Max(.000001, (double)referenceDistribution["totalMilliseconds"]);
                double p95Ratio = (double)bakedDistribution["p95Milliseconds"] / Math.Max(.000001, (double)referenceDistribution["p95Milliseconds"]);
                return new JObject { ["zone"] = zone, ["asset"] = path, ["mesh"] = mesh.name, ["mobile"] = true,
                    ["vertexCount"] = mesh.vertexCount, ["triangles"] = bake.Triangles, ["indexedTriangles"] = bake.IndexedTriangles,
                    ["skippedDegenerateTriangles"] = bake.SkippedDegenerateTriangles, ["bucketReferences"] = bake.BucketReferences,
                    ["gridSide"] = bake.GridSide, ["localBucketReferences"] = bake.LocalBucketReferences,
                    ["overflowTriangles"] = bake.OverflowTriangles, ["maximumLocalBucketCandidates"] = bake.MaximumLocalBucketCandidates,
                    ["referenceAmplification"] = (double)bake.BucketReferences / Math.Max(1, bake.Triangles),
                    ["indexedTriangleReferenceAmplification"] = (double)bake.BucketReferences / Math.Max(1, bake.IndexedTriangles),
                    ["geometryFingerprint"] = bake.GeometryFingerprint, ["samples"] = points.Length, ["heightHits"] = hitCount,
                    ["maximumHeightError"] = maximumError, ["savedSourceAssetLoadMilliseconds"] = sourceLoadMs,
                    ["editorBakeMilliseconds"] = bakeMs, ["unsavedIndexAssetCreationMilliseconds"] = indexAssetCreationMs,
                    ["buildGateMilliseconds"] = validationMs, ["legacyColdSamplerIncludingPressureGcMilliseconds"] = fallbackColdMs,
                    ["legacyColdPressureCollections"] = pressureCollections, ["legacySamplerEstimatedBytes"] = reference.EstimatedStorageBytes,
                    ["bakedIndexAssetBytes"] = bake.Bytes.Length, ["bakedReaderEstimatedOwnedBytes"] = storage,
                    ["quantizedBoundsBytesWithinIndexAsset"] = bake.QuantizedBoundsBytes,
                    ["readerEstimatedMetadataBytes"] = storage - bake.Bytes.Length,
                    ["sharedExistingMeshBuffersExcludedFromOwnedBytes"] = true,
                    ["readerFirstOpenMilliseconds"] = coldOpenMs, ["readerFirstQueryMilliseconds"] = firstQueryMs,
                    ["cacheFirstOpenMilliseconds"] = coldCacheOpenMs, ["referenceQueries"] = referenceDistribution,
                    ["bakedQueries"] = bakedDistribution, ["queryCandidates"] = CountDistribution(queryCandidates),
                    ["queryQuantizedBoundsPasses"] = CountDistribution(queryBoundsPasses), ["queryPlanes"] = CountDistribution(queryPlanes),
                    ["worstBakedQuerySample"] = worstQuerySample,
                    ["warmQueryTotalRatioToReference"] = totalRatio, ["warmQueryP95RatioToReference"] = p95Ratio,
                    ["warmQueryWithin25PercentReferenceMargin"] = totalRatio <= 1.25 && p95Ratio <= 1.25,
                    ["allocationCounterAvailable"] = allocationCounterAvailable,
                    ["bakedQueryManagedBytes"] = allocationCounterAvailable ? (JToken)queryAllocation : JValue.CreateNull(),
                    ["bakedPathLegacySamplerBuilds"] = 0, ["bakedPathPressureCollections"] = 0,
                    ["nativeLeasesAfterDisposal"] = RoaWorldMapMeshHeightIndex.LiveGeometryLeases - leases };
            }
            finally
            {
                reader?.Dispose(); RoaWorldMapHeightCache.Clear();
                if (asset != null) Object.DestroyImmediate(asset);
            }
        }

        static JObject Distribution(long[] ticks)
        {
            long total = 0; foreach (long value in ticks) total += value;
            Array.Sort(ticks); double scale = 1000.0 / System.Diagnostics.Stopwatch.Frequency;
            return new JObject { ["count"] = ticks.Length, ["totalMilliseconds"] = total * scale,
                ["medianMilliseconds"] = ticks[ticks.Length / 2] * scale,
                ["p95Milliseconds"] = ticks[Math.Min(ticks.Length - 1, (int)(ticks.Length * .95))] * scale,
                ["maximumMilliseconds"] = ticks[ticks.Length - 1] * scale };
        }

        static JObject CountDistribution(long[] counts)
        {
            long total = 0; foreach (long value in counts) total += value;
            Array.Sort(counts);
            return new JObject { ["queries"] = counts.Length, ["mean"] = (double)total / counts.Length,
                ["median"] = counts[counts.Length / 2], ["p95"] = counts[Math.Min(counts.Length - 1, (int)(counts.Length * .95))],
                ["maximum"] = counts[counts.Length - 1] };
        }

        static IEnumerable<Vector2> SavedPoints(Mesh mesh)
        {
            Bounds bounds = mesh.bounds;
            for (int z = 0; z <= 32; z++) for (int x = 0; x <= 32; x++)
                yield return new Vector2(Mathf.Lerp(bounds.min.x, bounds.max.x, x / 32f), Mathf.Lerp(bounds.min.z, bounds.max.z, z / 32f));
            var layout = RoaWorldMapMeshHeightIndex.Describe(mesh);
            using var lease = Mesh.AcquireReadOnlyMeshData(mesh);
            var vertices = lease[0].GetVertexData<float>(layout.PositionStream);
            var indices16 = layout.IndexFormat == IndexFormat.UInt16 ? lease[0].GetIndexData<ushort>() : default;
            var indices32 = layout.IndexFormat == IndexFormat.UInt32 ? lease[0].GetIndexData<uint>() : default;
            Vector3 Vertex(int index)
            {
                int at = checked((index * layout.PositionStride + layout.PositionOffset) / 4);
                return new Vector3(vertices[at], vertices[at + 1], vertices[at + 2]);
            }
            foreach (var sub in layout.SubMeshes)
            {
                if (sub.IndexCount == 0) continue;
                int triangles = sub.IndexCount / 3, samples = Mathf.Min(64, triangles);
                for (int i = 0; i < samples; i++)
                {
                    int triangle = samples > 1 ? (int)((long)i * (triangles - 1) / (samples - 1)) : 0;
                    int at = sub.IndexStart + triangle * 3;
                    int Index(int index) => checked((int)(layout.IndexFormat == IndexFormat.UInt16 ? indices16[index] : indices32[index]) + sub.BaseVertex);
                    Vector3 a = Vertex(Index(at)), b = Vertex(Index(at + 1)), c = Vertex(Index(at + 2));
                    Vector3 centre = (a + b + c) / 3;
                    yield return new Vector2(centre.x, centre.z);
                    yield return new Vector2(a.x, a.z);
                    yield return new Vector2(b.x, b.z);
                    yield return new Vector2(c.x, c.z);
                    yield return new Vector2(a.x - .000001f, a.z + .000001f);
                }
            }
            yield return new Vector2(bounds.min.x - 1, bounds.min.z - 1);
            yield return new Vector2(bounds.max.x + 1, bounds.max.z + 1);
        }
        static void CheckUnsupported(List<Object> owned)
        {
            var compressed = new Mesh { name = "unsupported-compressed-position", hideFlags = HideFlags.DontSave }; owned.Add(compressed);
            compressed.SetVertexBufferParams(3, new VertexAttributeDescriptor(VertexAttribute.Position, VertexAttributeFormat.Float16, 4));
            Reject(() => RoaWorldMapMeshHeightIndexBaker.Bake(compressed), "Compressed vertex layout was silently reinterpreted.");
            var lines = new Mesh { name = "unsupported-line-topology", hideFlags = HideFlags.DontSave }; owned.Add(lines);
            lines.vertices = new[] { Vector3.zero, Vector3.one }; lines.SetIndices(new[] { 0, 1 }, MeshTopology.Lines, 0);
            Reject(() => RoaWorldMapMeshHeightIndexBaker.Bake(lines), "Non-triangle topology was accepted.");
        }
    }
}
#endif
