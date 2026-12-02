using System;
using System.Collections.Generic;
using System.Text;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;

namespace RealmOfAshes.World
{
    /// <summary>
    /// Baked triangle buckets over a read-only view of an unchanged saved mesh.
    /// Owns the MeshData lease, but never the TextAsset or its NativeArray view.
    /// The editor baker verifies the full geometry fingerprint before a build;
    /// opening an index only checks its header, layout and bounded bucket data.
    /// </summary>
    public sealed class RoaWorldMapMeshHeightIndex : IDisposable
    {
        public const int FormatVersion = 4;
        public const int BucketSide = 32;
        public const int MaximumBucketSide = 256;
        public const int MaximumBucketCopies = 64;
        public const int QuantizedCoordinateMaximum = ushort.MaxValue;
        public const int QuantizedBoundsWordsPerTriangle = 2;
        public const long MaximumIndexBytes = 64L * 1024 * 1024;
        public const int Magic = 0x484d4f52;
        public const int HeaderWords = 40;
        public const int SubMeshWords = 6;
        public const int FingerprintWord = 20;
        public const int FingerprintWords = 8;
        public const int PayloadFingerprintWord = 32;

        public struct SubMeshLayout
        {
            public int IndexStart, IndexCount, BaseVertex, FirstVertex, VertexCount, TriangleStart;
        }

        public sealed class SourceLayout
        {
            public int VertexCount, IndexCount, TriangleCount, PositionStream, PositionOffset, PositionStride;
            public IndexFormat IndexFormat;
            public Bounds Bounds;
            public SubMeshLayout[] SubMeshes;
        }

        Mesh.MeshDataArray _lease;
        NativeArray<float> _vertices;
        NativeArray<ushort> _indices16;
        NativeArray<uint> _indices32;
        NativeArray<int> _words;
        SourceLayout _layout;
        Mesh _source;
        TextAsset _asset;
        int _offsetStart, _referenceStart, _overflowStart, _overflowCount, _boundsStart, _side;
        float _quantMinimumX, _quantMinimumZ;
        double _quantScaleX, _quantScaleZ;
        bool _hasLease, _disposed;

        public Bounds Bounds => _layout.Bounds;
        public string GeometryFingerprint { get; private set; }
        public string PayloadFingerprint { get; private set; }
        public long EstimatedStorageBytes { get; private set; }
        public bool IsDisposed => _disposed;
        public int GridSide => _side;
        public int OverflowTriangles => _overflowCount;
        public int LocalBucketReferences { get; private set; }
        public int MaximumLocalBucketCandidates { get; private set; }
        public int LastQueryCandidateCount { get; private set; }
        public int LastQueryBoundsPassCount { get; private set; }
        public int LastQueryPlaneCount { get; private set; }
        public long QuantizedBoundsBytes => (long)_layout.TriangleCount * QuantizedBoundsWordsPerTriangle * 4;
        public static int LiveGeometryLeases { get; private set; }

        RoaWorldMapMeshHeightIndex() { }

        /// <summary>
        /// expectedFingerprint must come from the matching, build-verified bake.
        /// This method deliberately does not rescan millions of mesh vertices.
        /// Dispose the reader before changing the source mesh or unloading asset.
        /// </summary>
        public static RoaWorldMapMeshHeightIndex Open(Mesh source, TextAsset asset, string expectedFingerprint)
        {
            var reader = new RoaWorldMapMeshHeightIndex();
            try { reader.Initialize(source, asset, expectedFingerprint); return reader; }
            catch { reader.Dispose(); throw; }
        }

        void Initialize(Mesh source, TextAsset asset, string expectedFingerprint)
        {
            if (source == null) throw new ArgumentNullException(nameof(source));
            if (asset == null) throw new ArgumentNullException(nameof(asset));
            if (expectedFingerprint == null || expectedFingerprint.Length != 64)
                throw new ArgumentException("A verified SHA-256 geometry fingerprint is required.", nameof(expectedFingerprint));
            var bytes = asset.GetData<byte>();
            if (bytes.Length % 4 != 0 || bytes.Length < HeaderWords * 4 || bytes.Length > MaximumIndexBytes)
                throw new InvalidOperationException("Invalid world-map height index length.");
            _words = asset.GetData<int>();
            if (_words[0] != Magic || _words[1] != FormatVersion || !SupportedSide(_words[2]) || _words[3] != _words.Length
                || _words[31] != MaximumBucketCopies)
                throw new InvalidOperationException("Unsupported world-map height index header.");
            _side = _words[2];
            GeometryFingerprint = ReadFingerprint(_words, FingerprintWord);
            PayloadFingerprint = ReadFingerprint(_words, PayloadFingerprintWord);
            if (!string.Equals(GeometryFingerprint, expectedFingerprint, StringComparison.Ordinal))
                throw new InvalidOperationException("World-map height index fingerprint does not match its verified source.");

            _layout = Describe(source);
            if (_words[4] != _layout.VertexCount || _words[5] != _layout.IndexCount || _words[6] != _layout.SubMeshes.Length
                || _words[7] != _layout.TriangleCount || _words[9] != _layout.PositionStream
                || _words[10] != _layout.PositionOffset || _words[11] != _layout.PositionStride
                || _words[12] != (int)_layout.IndexFormat || _words[28] != (int)VertexAttributeFormat.Float32 || _words[29] != 3
                || !SameBounds(_words, _layout.Bounds))
                throw new InvalidOperationException("World-map height index mesh metadata is stale.");
            long offsetStart = HeaderWords + (long)SubMeshWords * _layout.SubMeshes.Length;
            long referenceStart = offsetStart + _side * _side + 1;
            if (_words[8] < 0 || _words[30] < 0 || _words[30] > _layout.TriangleCount
                || referenceStart > _words.Length || referenceStart != _words[19]
                || referenceStart + _words[8] + _words[30] + (long)_layout.TriangleCount * QuantizedBoundsWordsPerTriangle != _words.Length)
                throw new InvalidOperationException("Invalid world-map height index sections.");
            _offsetStart = (int)offsetStart; _referenceStart = (int)referenceStart;
            _overflowStart = _referenceStart + _words[8]; _overflowCount = _words[30]; LocalBucketReferences = _words[8];
            _boundsStart = _overflowStart + _overflowCount;
            _quantMinimumX = _layout.Bounds.min.x - .00001f; _quantMinimumZ = _layout.Bounds.min.z - .00001f;
            _quantScaleX = QuantizationScale(_quantMinimumX, _layout.Bounds.max.x + .00001f);
            _quantScaleZ = QuantizationScale(_quantMinimumZ, _layout.Bounds.max.z + .00001f);
            for (int i = 0; i < _layout.SubMeshes.Length; i++)
            {
                var sub = _layout.SubMeshes[i]; int at = HeaderWords + i * SubMeshWords;
                if (_words[at] != sub.IndexStart || _words[at + 1] != sub.IndexCount || _words[at + 2] != sub.BaseVertex
                    || _words[at + 3] != sub.FirstVertex || _words[at + 4] != sub.VertexCount || _words[at + 5] != sub.TriangleStart)
                    throw new InvalidOperationException("World-map height index submesh metadata is stale.");
            }
            int previous = 0;
            for (int bucket = 0; bucket <= _side * _side; bucket++)
            {
                int next = _words[_offsetStart + bucket];
                if (next < previous || next > _words[8] || bucket == 0 && next != 0)
                    throw new InvalidOperationException("Invalid world-map height bucket offsets.");
                MaximumLocalBucketCandidates = Math.Max(MaximumLocalBucketCandidates, next - previous); previous = next;
            }
            if (previous != _words[8]) throw new InvalidOperationException("Incomplete world-map height bucket data.");
            previous = -1;
            for (int i = 0; i < _overflowCount; i++)
            {
                int triangle = _words[_overflowStart + i];
                if (triangle <= previous || triangle >= _layout.TriangleCount)
                    throw new InvalidOperationException("Invalid world-map broad-triangle order.");
                previous = triangle;
            }

            // Keep the source and asset alive for the lifetime of their native views.
            _source = source; _asset = asset;
            _lease = Mesh.AcquireReadOnlyMeshData(source); _hasLease = true; LiveGeometryLeases++;
            var data = _lease[0];
            _vertices = data.GetVertexData<float>(_layout.PositionStream);
            if (_layout.IndexFormat == IndexFormat.UInt16) _indices16 = data.GetIndexData<ushort>();
            else _indices32 = data.GetIndexData<uint>();
            int indexCapacity = _layout.IndexFormat == IndexFormat.UInt16 ? _indices16.Length : _indices32.Length;
            foreach (var sub in _layout.SubMeshes)
                if ((long)sub.IndexStart + sub.IndexCount > indexCapacity)
                    throw new InvalidOperationException("World-map height index exceeds its source index buffer.");
            if (_layout.VertexCount > 0 && ((long)(_layout.VertexCount - 1) * _layout.PositionStride + _layout.PositionOffset + 12) / 4 > _vertices.Length)
                throw new InvalidOperationException("World-map height source vertex layout exceeds its buffer.");
            EstimatedStorageBytes = (long)_words.Length * 4 + _layout.SubMeshes.Length * SubMeshWords * 4L + 512;
        }

        public static SourceLayout Describe(Mesh source)
        {
            if (source == null) throw new ArgumentNullException(nameof(source));
            if (!source.isReadable) throw new InvalidOperationException("World-map height source must retain readable geometry.");
            if (!source.HasVertexAttribute(VertexAttribute.Position)
                || source.GetVertexAttributeFormat(VertexAttribute.Position) != VertexAttributeFormat.Float32
                || source.GetVertexAttributeDimension(VertexAttribute.Position) != 3)
                throw new NotSupportedException("World-map height indexes require validated Float32 xyz positions.");
            int stream = source.GetVertexAttributeStream(VertexAttribute.Position);
            int offset = source.GetVertexAttributeOffset(VertexAttribute.Position), stride = source.GetVertexBufferStride(stream);
            if (offset < 0 || offset % 4 != 0 || stride <= 0 || stride % 4 != 0 || offset + 12 > stride)
                throw new NotSupportedException("Unsupported world-map height position buffer layout.");
            if (source.indexFormat != IndexFormat.UInt16 && source.indexFormat != IndexFormat.UInt32)
                throw new NotSupportedException("Unsupported world-map height index format.");
            var layout = new SourceLayout { VertexCount = source.vertexCount, PositionStream = stream, PositionOffset = offset,
                PositionStride = stride, IndexFormat = source.indexFormat, Bounds = source.bounds,
                SubMeshes = new SubMeshLayout[source.subMeshCount] };
            Vector3 c = layout.Bounds.center, e = layout.Bounds.extents;
            if (!Finite(c.x) || !Finite(c.y) || !Finite(c.z) || !Finite(e.x) || !Finite(e.y) || !Finite(e.z)
                || e.x < 0 || e.y < 0 || e.z < 0) throw new InvalidOperationException("Nonfinite world-map height bounds.");
            long indices = 0;
            for (int i = 0; i < source.subMeshCount; i++)
            {
                var sub = source.GetSubMesh(i);
                if (sub.topology != MeshTopology.Triangles || sub.indexStart < 0 || sub.indexCount < 0 || sub.indexCount % 3 != 0
                    || sub.baseVertex < 0 || sub.firstVertex < 0 || sub.vertexCount < 0
                    || (long)sub.firstVertex + sub.vertexCount > source.vertexCount)
                    throw new NotSupportedException("World-map height indexes require valid triangle submeshes.");
                layout.SubMeshes[i] = new SubMeshLayout { IndexStart = sub.indexStart, IndexCount = sub.indexCount,
                    BaseVertex = sub.baseVertex, FirstVertex = sub.firstVertex, VertexCount = sub.vertexCount, TriangleStart = checked((int)(indices / 3)) };
                indices += sub.indexCount;
                if (indices > int.MaxValue) throw new NotSupportedException("World-map height index is too large.");
            }
            layout.IndexCount = (int)indices; layout.TriangleCount = (int)(indices / 3); return layout;
        }

        public static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
        public static bool SupportedSide(int side) => side >= BucketSide && side <= MaximumBucketSide && (side & (side - 1)) == 0;
        public static int Bucket(float at, float minimum, float size, int side = BucketSide) => size > 0
            ? Mathf.Clamp(Mathf.FloorToInt((at - minimum) / size * side), 0, side - 1) : 0;
        public static double QuantizationScale(float minimum, float maximum)
        {
            if (!Finite(minimum) || !Finite(maximum) || maximum < minimum)
                throw new InvalidOperationException("Invalid world-map height quantization bounds.");
            return maximum > minimum ? QuantizedCoordinateMaximum / ((double)maximum - minimum) : 0;
        }
        public static int QuantizeCoordinate(float at, float minimum, double scale, bool roundUp = false)
        {
            double value = ((double)at - minimum) * scale;
            if (value <= 0) return 0;
            if (value >= QuantizedCoordinateMaximum) return QuantizedCoordinateMaximum;
            return (int)(roundUp ? Math.Ceiling(value) : Math.Floor(value));
        }
        static bool SameBounds(NativeArray<int> words, Bounds bounds)
        {
            Vector3 c = bounds.center, e = bounds.extents;
            return words[13] == BitConverter.SingleToInt32Bits(c.x) && words[14] == BitConverter.SingleToInt32Bits(c.y)
                && words[15] == BitConverter.SingleToInt32Bits(c.z) && words[16] == BitConverter.SingleToInt32Bits(e.x)
                && words[17] == BitConverter.SingleToInt32Bits(e.y) && words[18] == BitConverter.SingleToInt32Bits(e.z);
        }
        static string ReadFingerprint(NativeArray<int> words, int firstWord)
        {
            var text = new StringBuilder(64);
            for (int i = 0; i < FingerprintWords; i++)
            {
                uint value = unchecked((uint)words[firstWord + i]);
                for (int b = 0; b < 4; b++) text.Append(((value >> (b * 8)) & 255).ToString("x2"));
            }
            return text.ToString();
        }

        Vector3 Vertex(int index)
        {
            if ((uint)index >= (uint)_layout.VertexCount) throw new InvalidOperationException("World-map height triangle has an invalid vertex.");
            int at = checked((index * _layout.PositionStride + _layout.PositionOffset) / 4);
            return new Vector3(_vertices[at], _vertices[at + 1], _vertices[at + 2]);
        }
        void Triangle(int triangle, out Vector3 a, out Vector3 b, out Vector3 c)
        {
            if ((uint)triangle >= (uint)_layout.TriangleCount) throw new InvalidOperationException("World-map height bucket has an invalid triangle.");
            // Find the final submesh whose flattened triangle range starts here.
            int selected = 0;
            if (_layout.SubMeshes.Length > 1)
            {
                int low = 0, high = _layout.SubMeshes.Length;
                while (low < high)
                {
                    int middle = (low + high) / 2;
                    if (_layout.SubMeshes[middle].TriangleStart <= triangle) low = middle + 1; else high = middle;
                }
                selected = low - 1;
            }
            var sub = _layout.SubMeshes[selected]; int at = sub.IndexStart + (triangle - sub.TriangleStart) * 3;
            a = Vertex(Index(at, sub.BaseVertex)); b = Vertex(Index(at + 1, sub.BaseVertex)); c = Vertex(Index(at + 2, sub.BaseVertex));
        }
        int Index(int at, int baseVertex) => checked((int)(_layout.IndexFormat == IndexFormat.UInt16 ? _indices16[at] : _indices32[at]) + baseVertex);

        public bool TryHeight(float x, float z, out float height)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(RoaWorldMapMeshHeightIndex));
            height = 0;
            LastQueryCandidateCount = LastQueryBoundsPassCount = LastQueryPlaneCount = 0;
            if (!Finite(x) || !Finite(z)) return false;
            Bounds bounds = _layout.Bounds;
            if (x < bounds.min.x - .00001f || x > bounds.max.x + .00001f || z < bounds.min.z - .00001f || z > bounds.max.z + .00001f) return false;
            int bucket = Bucket(z, bounds.min.z, bounds.size.z, _side) * _side + Bucket(x, bounds.min.x, bounds.size.x, _side);
            int begin = _words[_offsetStart + bucket], end = _words[_offsetStart + bucket + 1];
            LastQueryCandidateCount = end - begin + _overflowCount;
            int quantizedX = QuantizeCoordinate(x, _quantMinimumX, _quantScaleX);
            int quantizedZ = QuantizeCoordinate(z, _quantMinimumZ, _quantScaleZ);
            int coarseX = _overflowCount > 0 ? Bucket(x, bounds.min.x, bounds.size.x) : 0;
            int coarseZ = _overflowCount > 0 ? Bucket(z, bounds.min.z, bounds.size.z) : 0;
            bool found = false, contained = false;
            int local = begin, broad = 0;
            while (local < end || broad < _overflowCount)
            {
                // The two sorted streams retain the old flattened triangle
                // order without copying a broad face into thousands of cells.
                bool fromBroad = local >= end || broad < _overflowCount && _words[_overflowStart + broad] < _words[_referenceStart + local];
                int triangle = fromBroad ? _words[_overflowStart + broad++] : _words[_referenceStart + local++];
                if ((uint)triangle >= (uint)_layout.TriangleCount)
                    throw new InvalidOperationException("World-map height bucket has an invalid triangle.");
                int boundAt = _boundsStart + triangle * QuantizedBoundsWordsPerTriangle;
                uint lower = unchecked((uint)_words[boundAt]), upper = unchecked((uint)_words[boundAt + 1]);
                // Floor(lower) <= floor(query) <= ceil(upper) whenever the
                // exact expanded AABB contains the query. This conservative
                // filter may retain extra faces, but cannot reject such a hit.
                if ((uint)quantizedX < (lower & 65535) || (uint)quantizedZ < (lower >> 16)
                    || (uint)quantizedX > (upper & 65535) || (uint)quantizedZ > (upper >> 16)) continue;
                LastQueryBoundsPassCount++;
                Triangle(triangle, out Vector3 a, out Vector3 b, out Vector3 c);
                float minX = Mathf.Min(a.x, Mathf.Min(b.x, c.x)), maxX = Mathf.Max(a.x, Mathf.Max(b.x, c.x));
                float minZ = Mathf.Min(a.z, Mathf.Min(b.z, c.z)), maxZ = Mathf.Max(a.z, Mathf.Max(b.z, c.z));
                float ex = (maxX - minX) * .00004f + .00001f, ez = (maxZ - minZ) * .00004f + .00001f;
                if (x < minX - ex || x > maxX + ex || z < minZ - ez || z > maxZ + ez) continue;
                // Legacy queries saw only faces whose raw AABB covered their
                // original 32-grid bucket. Broad faces must keep that rule;
                // local fine-grid ranges are clipped to it by the baker.
                if (fromBroad && (coarseX < Bucket(minX, bounds.min.x, bounds.size.x) || coarseX > Bucket(maxX, bounds.min.x, bounds.size.x)
                    || coarseZ < Bucket(minZ, bounds.min.z, bounds.size.z) || coarseZ > Bucket(maxZ, bounds.min.z, bounds.size.z))) continue;
                double az = (double)a.z - c.z, ax = (double)a.x - c.x, bz = (double)b.z - c.z, bx = (double)b.x - c.x;
                double area = bz * ax - bx * az;
                if (Math.Abs(area) < .0000001) continue;
                LastQueryPlaneCount++;
                double inverse = 1 / area, qx = (double)x - c.x, qz = (double)z - c.z;
                double u = (bz * qx - bx * qz) * inverse, w = (-az * qx + ax * qz) * inverse;
                if (u < -.00002f || w < -.00002f || u + w > 1.00002f) continue;
                bool inside = u >= -1e-10 && w >= -1e-10 && u + w <= 1 + 1e-10;
                float hit = (float)(u * a.y + w * b.y + (1 - u - w) * c.y);
                if (contained && !inside) continue;
                if (inside && !contained) { height = hit; found = true; contained = true; continue; }
                if (!found || hit > height) height = hit; found = true;
            }
            return found;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            if (_hasLease) { _lease.Dispose(); _hasLease = false; LiveGeometryLeases--; }
            _vertices = default; _indices16 = default; _indices32 = default; _words = default;
            _source = null; _asset = null;
        }
    }

    /// <summary>
    /// Optional cache for the new baked path. The existing height-cache Get API
    /// and its legacy memory-pressure collection remain untouched in phase one.
    /// A cache that unloads assets must exclusively own their Resources loads.
    /// </summary>
    public sealed class RoaWorldMapMeshHeightIndexCache : IDisposable
    {
        sealed class Entry
        {
            public Mesh Mesh; public TextAsset Asset; public string Fingerprint;
            public RoaWorldMapMeshHeightIndex Reader;
        }
        readonly Dictionary<Mesh, LinkedListNode<Entry>> _entries = new Dictionary<Mesh, LinkedListNode<Entry>>();
        readonly LinkedList<Entry> _recent = new LinkedList<Entry>();
        readonly long _budget;
        readonly int _maximumEntries;
        readonly bool _unloadAssets;
        public int Count => _entries.Count;
        public long RetainedBytes { get; private set; }
        public RoaWorldMapMeshHeightIndexCache(long budget = 64L * 1024 * 1024, int maximumEntries = 8, bool unloadAssets = false)
        {
            if (budget <= 0 || maximumEntries <= 0) throw new ArgumentOutOfRangeException(nameof(budget));
            _budget = budget; _maximumEntries = maximumEntries; _unloadAssets = unloadAssets;
        }
        public RoaWorldMapMeshHeightIndex Get(Mesh mesh, TextAsset asset, string fingerprint)
        {
            if (mesh == null || asset == null) throw new ArgumentNullException(mesh == null ? nameof(mesh) : nameof(asset));
            if (_entries.TryGetValue(mesh, out var existing))
            {
                if (existing.Value.Asset == asset && existing.Value.Fingerprint == fingerprint && !existing.Value.Reader.IsDisposed)
                { _recent.Remove(existing); _recent.AddFirst(existing); return existing.Value.Reader; }
                Remove(existing, asset);
            }
            long estimate = (long)asset.GetData<byte>().Length + mesh.subMeshCount * RoaWorldMapMeshHeightIndex.SubMeshWords * 4L + 512;
            if (estimate > _budget) throw new InvalidOperationException("Baked height index exceeds its cache budget.");
            while (_recent.Count > 0 && (Count >= _maximumEntries || RetainedBytes + estimate > _budget)) Remove(_recent.Last, asset);
            var reader = RoaWorldMapMeshHeightIndex.Open(mesh, asset, fingerprint);
            var node = _recent.AddFirst(new Entry { Mesh = mesh, Asset = asset, Fingerprint = fingerprint, Reader = reader });
            _entries.Add(mesh, node); RetainedBytes += reader.EstimatedStorageBytes; return reader;
        }
        void Remove(LinkedListNode<Entry> node, TextAsset preserve = null)
        {
            var entry = node.Value; _recent.Remove(node); _entries.Remove(entry.Mesh);
            RetainedBytes -= entry.Reader.EstimatedStorageBytes; entry.Reader.Dispose();
            if (_unloadAssets && entry.Asset != null && entry.Asset != preserve)
            {
                bool shared = false; foreach (var retained in _recent) if (retained.Asset == entry.Asset) { shared = true; break; }
                if (!shared) Resources.UnloadAsset(entry.Asset);
            }
        }
        public void Clear() { while (_recent.Count > 0) Remove(_recent.Last); }
        public void Dispose() => Clear();
    }
}
