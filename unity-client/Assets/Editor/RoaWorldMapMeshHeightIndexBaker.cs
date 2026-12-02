#if UNITY_EDITOR
using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using RealmOfAshes.World;
using Unity.Collections;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace RealmOfAshes.EditorTools
{
    /// <summary>
    /// Deterministic, map-only bucket authoring. Does not modify source meshes,
    /// scenes, import settings or the existing runtime height-cache fallback.
    /// </summary>
    public static class RoaWorldMapMeshHeightIndexBaker
    {
        public sealed class Result
        {
            public byte[] Bytes;
            public string GeometryFingerprint;
            public long QuantizedBoundsBytes;
            public int Triangles, IndexedTriangles, SkippedDegenerateTriangles, BucketReferences, GridSide, LocalBucketReferences, OverflowTriangles, MaximumLocalBucketCandidates;
        }

        sealed class Geometry : IDisposable
        {
            public readonly RoaWorldMapMeshHeightIndex.SourceLayout Layout;
            readonly Mesh.MeshDataArray _lease;
            readonly NativeArray<float> _vertices;
            readonly NativeArray<ushort> _indices16;
            readonly NativeArray<uint> _indices32;
            public Geometry(Mesh mesh)
            {
                Layout = RoaWorldMapMeshHeightIndex.Describe(mesh);
                _lease = Mesh.AcquireReadOnlyMeshData(mesh);
                try
                {
                    _vertices = _lease[0].GetVertexData<float>(Layout.PositionStream);
                    if (Layout.IndexFormat == IndexFormat.UInt16) _indices16 = _lease[0].GetIndexData<ushort>();
                    else _indices32 = _lease[0].GetIndexData<uint>();
                    int capacity = Layout.IndexFormat == IndexFormat.UInt16 ? _indices16.Length : _indices32.Length;
                    foreach (var sub in Layout.SubMeshes)
                        if ((long)sub.IndexStart + sub.IndexCount > capacity)
                            throw new InvalidOperationException("Height bake submesh exceeds the actual index buffer.");
                }
                catch { _lease.Dispose(); throw; }
            }
            public Vector3 Vertex(int index)
            {
                if ((uint)index >= (uint)Layout.VertexCount) throw new InvalidOperationException("Height bake has an invalid vertex index.");
                int at = checked((index * Layout.PositionStride + Layout.PositionOffset) / 4);
                var vertex = new Vector3(_vertices[at], _vertices[at + 1], _vertices[at + 2]);
                if (!RoaWorldMapMeshHeightIndex.Finite(vertex.x) || !RoaWorldMapMeshHeightIndex.Finite(vertex.y) || !RoaWorldMapMeshHeightIndex.Finite(vertex.z))
                    throw new InvalidOperationException("Height bake has a nonfinite vertex.");
                return vertex;
            }
            public uint RawIndex(int at) => Layout.IndexFormat == IndexFormat.UInt16 ? _indices16[at] : _indices32[at];
            public void Triangle(RoaWorldMapMeshHeightIndex.SubMeshLayout sub, int offset, out Vector3 a, out Vector3 b, out Vector3 c)
            {
                int at = sub.IndexStart + offset;
                a = Vertex(checked((int)RawIndex(at) + sub.BaseVertex));
                b = Vertex(checked((int)RawIndex(at + 1) + sub.BaseVertex));
                c = Vertex(checked((int)RawIndex(at + 2) + sub.BaseVertex));
            }
            public void Dispose() => _lease.Dispose();
        }

        static string Hex(byte[] hash) => BitConverter.ToString(hash).Replace("-", "").ToLowerInvariant();
        static byte[] Fingerprint(Geometry source)
        {
            // Stream the semantic geometry into SHA-256; never duplicate the
            // full vertex/index buffers into another temporary byte array.
            using var hash = SHA256.Create();
            using var stream = new CryptoStream(Stream.Null, hash, CryptoStreamMode.Write);
            using var writer = new BinaryWriter(stream, Encoding.UTF8, true);
            var layout = source.Layout;
            writer.Write(RoaWorldMapMeshHeightIndex.FormatVersion);
            writer.Write(layout.VertexCount); writer.Write(layout.IndexCount); writer.Write((int)layout.IndexFormat);
            writer.Write(layout.PositionStream); writer.Write(layout.PositionOffset); writer.Write(layout.PositionStride);
            Vector3 centre = layout.Bounds.center, extent = layout.Bounds.extents;
            writer.Write(centre.x); writer.Write(centre.y); writer.Write(centre.z);
            writer.Write(extent.x); writer.Write(extent.y); writer.Write(extent.z);
            writer.Write(layout.SubMeshes.Length);
            foreach (var sub in layout.SubMeshes)
            {
                writer.Write(sub.IndexStart); writer.Write(sub.IndexCount); writer.Write(sub.BaseVertex);
                writer.Write(sub.FirstVertex); writer.Write(sub.VertexCount); writer.Write(sub.TriangleStart);
            }
            for (int i = 0; i < layout.VertexCount; i++)
            { Vector3 v = source.Vertex(i); writer.Write(v.x); writer.Write(v.y); writer.Write(v.z); }
            foreach (var sub in layout.SubMeshes) for (int i = 0; i < sub.IndexCount; i++) writer.Write(source.RawIndex(sub.IndexStart + i));
            writer.Flush(); stream.FlushFinalBlock(); return hash.Hash;
        }

        public static string GeometryFingerprint(Mesh mesh)
        {
            using var source = new Geometry(mesh); return Hex(Fingerprint(source));
        }

        static void Extent(Vector3 a, Vector3 b, Vector3 c, Bounds bounds, int side, out int minX, out int maxX, out int minZ, out int maxZ)
        {
            float loX = Mathf.Min(a.x, Mathf.Min(b.x, c.x)), hiX = Mathf.Max(a.x, Mathf.Max(b.x, c.x));
            float loZ = Mathf.Min(a.z, Mathf.Min(b.z, c.z)), hiZ = Mathf.Max(a.z, Mathf.Max(b.z, c.z));
            float ex = (hiX - loX) * .00004f + .00001f, ez = (hiZ - loZ) * .00004f + .00001f;
            int ratio = side / RoaWorldMapMeshHeightIndex.BucketSide;
            // Fine buckets include the full query AABB tolerance, but never
            // extend outside the old raw-AABB 32-grid membership. Both are
            // required to preserve edge fallback on serialized thin faces.
            minX = Math.Max(RoaWorldMapMeshHeightIndex.Bucket(loX - ex, bounds.min.x, bounds.size.x, side),
                RoaWorldMapMeshHeightIndex.Bucket(loX, bounds.min.x, bounds.size.x) * ratio);
            maxX = Math.Min(RoaWorldMapMeshHeightIndex.Bucket(hiX + ex, bounds.min.x, bounds.size.x, side),
                (RoaWorldMapMeshHeightIndex.Bucket(hiX, bounds.min.x, bounds.size.x) + 1) * ratio - 1);
            minZ = Math.Max(RoaWorldMapMeshHeightIndex.Bucket(loZ - ez, bounds.min.z, bounds.size.z, side),
                RoaWorldMapMeshHeightIndex.Bucket(loZ, bounds.min.z, bounds.size.z) * ratio);
            maxZ = Math.Min(RoaWorldMapMeshHeightIndex.Bucket(hiZ + ez, bounds.min.z, bounds.size.z, side),
                (RoaWorldMapMeshHeightIndex.Bucket(hiZ, bounds.min.z, bounds.size.z) + 1) * ratio - 1);
        }

        public static int SelectGridSide(int triangles)
        {
            int side = RoaWorldMapMeshHeightIndex.BucketSide;
            while (side < RoaWorldMapMeshHeightIndex.MaximumBucketSide && triangles > side * side * 16) side *= 2;
            return side;
        }

        static bool LegacyDegenerate(Vector3 a, Vector3 b, Vector3 c)
        {
            // Use exactly the reference sampler's double expression and cutoff.
            // These faces are never queried there, including its edge fallback.
            double area = ((double)b.z - c.z) * ((double)a.x - c.x) - ((double)b.x - c.x) * ((double)a.z - c.z);
            return Math.Abs(area) < .0000001;
        }

        public static Result Bake(Mesh mesh, int gridSide = 0)
        {
            if (!BitConverter.IsLittleEndian) throw new NotSupportedException("Height index format requires a little-endian target.");
            using var source = new Geometry(mesh);
            var layout = source.Layout;
            byte[] fingerprint = Fingerprint(source);
            int side = gridSide == 0 ? SelectGridSide(layout.TriangleCount) : gridSide;
            if (!RoaWorldMapMeshHeightIndex.SupportedSide(side)) throw new ArgumentOutOfRangeException(nameof(gridSide));
            int buckets = side * side;
            var counts = new int[buckets];
            long references = 0; int broadTriangles = 0, skippedDegenerateTriangles = 0;
            long fixedWords = RoaWorldMapMeshHeightIndex.HeaderWords + (long)layout.SubMeshes.Length * RoaWorldMapMeshHeightIndex.SubMeshWords + buckets + 1;
            long quantizedBoundsWords = (long)layout.TriangleCount * RoaWorldMapMeshHeightIndex.QuantizedBoundsWordsPerTriangle;
            long maximumReferences = RoaWorldMapMeshHeightIndex.MaximumIndexBytes / 4 - fixedWords - quantizedBoundsWords;
            if (maximumReferences < 0) throw new InvalidOperationException("Baked height bounds exceed the bounded format budget.");
            // Two passes allocate the exact final capacity, avoiding the old
            // 1024 independently growing List<int> arrays and their garbage.
            foreach (var sub in layout.SubMeshes) for (int i = 0; i < sub.IndexCount; i += 3)
            {
                source.Triangle(sub, i, out Vector3 a, out Vector3 b, out Vector3 c);
                if (LegacyDegenerate(a, b, c)) { skippedDegenerateTriangles++; continue; }
                Extent(a, b, c, layout.Bounds, side, out int minX, out int maxX, out int minZ, out int maxZ);
                long copies = (maxX - minX + 1L) * (maxZ - minZ + 1L);
                if (copies > RoaWorldMapMeshHeightIndex.MaximumBucketCopies)
                {
                    broadTriangles++;
                    if (references + broadTriangles > maximumReferences) throw new InvalidOperationException("Baked height index exceeds the bounded format budget.");
                    continue;
                }
                references += copies;
                if (references + broadTriangles > maximumReferences) throw new InvalidOperationException("Baked height index exceeds the bounded format budget.");
                for (int z = minZ; z <= maxZ; z++) for (int x = minX; x <= maxX; x++) counts[z * side + x]++;
            }
            var offsets = new int[buckets + 1];
            int maximumLocalCandidates = 0;
            for (int i = 0; i < buckets; i++)
            { maximumLocalCandidates = Math.Max(maximumLocalCandidates, counts[i]); offsets[i + 1] = checked(offsets[i] + counts[i]); }
            var candidates = new int[(int)references];
            var broad = new int[broadTriangles]; int broadAt = 0;
            Array.Copy(offsets, counts, buckets);
            foreach (var sub in layout.SubMeshes) for (int i = 0; i < sub.IndexCount; i += 3)
            {
                source.Triangle(sub, i, out Vector3 a, out Vector3 b, out Vector3 c);
                if (LegacyDegenerate(a, b, c)) continue;
                Extent(a, b, c, layout.Bounds, side, out int minX, out int maxX, out int minZ, out int maxZ);
                int triangle = sub.TriangleStart + i / 3;
                if ((maxX - minX + 1L) * (maxZ - minZ + 1L) > RoaWorldMapMeshHeightIndex.MaximumBucketCopies)
                { broad[broadAt++] = triangle; continue; }
                // Preserve the original triangle order within every bucket.
                for (int z = minZ; z <= maxZ; z++) for (int x = minX; x <= maxX; x++) candidates[counts[z * side + x]++] = triangle;
            }
            int totalWords = checked((int)(fixedWords + references + broadTriangles + quantizedBoundsWords));
            var header = new int[RoaWorldMapMeshHeightIndex.HeaderWords];
            header[0] = RoaWorldMapMeshHeightIndex.Magic; header[1] = RoaWorldMapMeshHeightIndex.FormatVersion;
            header[2] = side; header[3] = totalWords; header[4] = layout.VertexCount; header[5] = layout.IndexCount;
            header[6] = layout.SubMeshes.Length; header[7] = layout.TriangleCount; header[8] = (int)references;
            header[9] = layout.PositionStream; header[10] = layout.PositionOffset; header[11] = layout.PositionStride; header[12] = (int)layout.IndexFormat;
            Vector3 centre = layout.Bounds.center, extent = layout.Bounds.extents;
            header[13] = BitConverter.SingleToInt32Bits(centre.x); header[14] = BitConverter.SingleToInt32Bits(centre.y); header[15] = BitConverter.SingleToInt32Bits(centre.z);
            header[16] = BitConverter.SingleToInt32Bits(extent.x); header[17] = BitConverter.SingleToInt32Bits(extent.y); header[18] = BitConverter.SingleToInt32Bits(extent.z);
            header[19] = (int)fixedWords;
            for (int i = 0; i < RoaWorldMapMeshHeightIndex.FingerprintWords; i++) header[RoaWorldMapMeshHeightIndex.FingerprintWord + i] = BitConverter.ToInt32(fingerprint, i * 4);
            header[28] = (int)VertexAttributeFormat.Float32; header[29] = 3;
            header[30] = broadTriangles; header[31] = RoaWorldMapMeshHeightIndex.MaximumBucketCopies;
            using var output = new MemoryStream(checked(totalWords * 4));
            using var writer = new BinaryWriter(output, Encoding.UTF8, true);
            foreach (int word in header) writer.Write(word);
            foreach (var sub in layout.SubMeshes)
            {
                writer.Write(sub.IndexStart); writer.Write(sub.IndexCount); writer.Write(sub.BaseVertex);
                writer.Write(sub.FirstVertex); writer.Write(sub.VertexCount); writer.Write(sub.TriangleStart);
            }
            foreach (int value in offsets) writer.Write(value);
            foreach (int value in candidates) writer.Write(value);
            foreach (int value in broad) writer.Write(value);
            float minimumX = layout.Bounds.min.x - .00001f, minimumZ = layout.Bounds.min.z - .00001f;
            double scaleX = RoaWorldMapMeshHeightIndex.QuantizationScale(minimumX, layout.Bounds.max.x + .00001f);
            double scaleZ = RoaWorldMapMeshHeightIndex.QuantizationScale(minimumZ, layout.Bounds.max.z + .00001f);
            // Write one compact bound per original triangle directly into the
            // final stream. There is no second retained bound array or copied
            // geometry buffer, and candidate IDs keep their original order.
            foreach (var sub in layout.SubMeshes) for (int i = 0; i < sub.IndexCount; i += 3)
            {
                source.Triangle(sub, i, out Vector3 a, out Vector3 b, out Vector3 c);
                float loX = Mathf.Min(a.x, Mathf.Min(b.x, c.x)), hiX = Mathf.Max(a.x, Mathf.Max(b.x, c.x));
                float loZ = Mathf.Min(a.z, Mathf.Min(b.z, c.z)), hiZ = Mathf.Max(a.z, Mathf.Max(b.z, c.z));
                float ex = (hiX - loX) * .00004f + .00001f, ez = (hiZ - loZ) * .00004f + .00001f;
                int lowX = RoaWorldMapMeshHeightIndex.QuantizeCoordinate(loX - ex, minimumX, scaleX);
                int lowZ = RoaWorldMapMeshHeightIndex.QuantizeCoordinate(loZ - ez, minimumZ, scaleZ);
                int highX = RoaWorldMapMeshHeightIndex.QuantizeCoordinate(hiX + ex, minimumX, scaleX, true);
                int highZ = RoaWorldMapMeshHeightIndex.QuantizeCoordinate(hiZ + ez, minimumZ, scaleZ, true);
                writer.Write(unchecked((uint)(lowX | lowZ << 16)));
                writer.Write(unchecked((uint)(highX | highZ << 16)));
            }
            writer.Flush(); byte[] bytes = output.ToArray();
            using (var hash = SHA256.Create())
            {
                byte[] payload = hash.ComputeHash(bytes, RoaWorldMapMeshHeightIndex.HeaderWords * 4, bytes.Length - RoaWorldMapMeshHeightIndex.HeaderWords * 4);
                Buffer.BlockCopy(payload, 0, bytes, RoaWorldMapMeshHeightIndex.PayloadFingerprintWord * 4, payload.Length);
            }
            return new Result { Bytes = bytes, GeometryFingerprint = Hex(fingerprint),
                Triangles = layout.TriangleCount, IndexedTriangles = layout.TriangleCount - skippedDegenerateTriangles,
                SkippedDegenerateTriangles = skippedDegenerateTriangles, BucketReferences = (int)references + broadTriangles, GridSide = side,
                QuantizedBoundsBytes = quantizedBoundsWords * 4,
                LocalBucketReferences = (int)references, OverflowTriangles = broadTriangles, MaximumLocalBucketCandidates = maximumLocalCandidates };
        }

        /// <summary>
        /// Required gate for later scene/build integration. Counts and bounds
        /// alone cannot detect a same-size edit to an interior terrain vertex.
        /// </summary>
        public static void ValidateForBuild(Mesh mesh, TextAsset asset, string expectedFingerprint)
        {
            string actual = GeometryFingerprint(mesh);
            if (!string.Equals(actual, expectedFingerprint, StringComparison.Ordinal))
                throw new InvalidOperationException("Stale world-map height bake: source geometry fingerprint changed.");
            using var reader = RoaWorldMapMeshHeightIndex.Open(mesh, asset, actual);
            // Payload validation belongs to authoring/build acceptance, not a
            // cold runtime query over a multi-megabyte index. Unity owns the
            // already verified build asset's transport and integrity checks.
            byte[] bytes = asset.bytes;
            using var hash = SHA256.Create();
            string payload = Hex(hash.ComputeHash(bytes, RoaWorldMapMeshHeightIndex.HeaderWords * 4, bytes.Length - RoaWorldMapMeshHeightIndex.HeaderWords * 4));
            if (payload != reader.PayloadFingerprint) throw new InvalidOperationException("World-map height index payload checksum changed.");
        }

        /// <summary>Explicit single-mesh authoring only; never invoked by the synthetic probe.</summary>
        public static Result BakeToAsset(Mesh mesh, string assetPath)
        {
            const string prefix = "Assets/Art/Kromka/WorldMapHeightIndices/";
            if (string.IsNullOrEmpty(assetPath) || !assetPath.StartsWith(prefix, StringComparison.Ordinal)
                || !assetPath.EndsWith(".bytes", StringComparison.Ordinal) || assetPath.Contains("..") || assetPath.Contains('\\'))
                throw new ArgumentException("Height index output must be an explicit .bytes asset under " + prefix, nameof(assetPath));
            var baked = Bake(mesh);
            string absolute = Path.GetFullPath(Path.Combine(Application.dataPath, "..", assetPath));
            Directory.CreateDirectory(Path.GetDirectoryName(absolute));
            bool changed = !File.Exists(absolute);
            if (!changed)
            {
                byte[] previous = File.ReadAllBytes(absolute);
                changed = previous.Length != baked.Bytes.Length;
                for (int i = 0; !changed && i < previous.Length; i++) changed = previous[i] != baked.Bytes[i];
            }
            if (changed) { File.WriteAllBytes(absolute, baked.Bytes); AssetDatabase.ImportAsset(assetPath, ImportAssetOptions.ForceSynchronousImport); }
            var asset = AssetDatabase.LoadAssetAtPath<TextAsset>(assetPath);
            if (asset == null) throw new InvalidOperationException("Height index asset import failed.");
            ValidateForBuild(mesh, asset, baked.GeometryFingerprint); return baked;
        }
    }
}
#endif
