using System;
using System.Collections.Generic;
using System.Text;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;

namespace RealmOfAshes.World
{
    /// <summary>
    /// Self-contained exact float32 positions, flattened triangles and unchanged
    /// V4 buckets. No Mesh references, native geometry leases or vertex copies.
    /// The owner must keep the borrowed TextAsset loaded until Dispose.
    /// </summary>
    public sealed class RoaWorldMapPackedHeightIndex : IDisposable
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

        RoaWorldMapCompactHeightStorage _compact;
        NativeArray<int> _packed;
        int _positionStart, _triangleStart;
        NativeArray<int> _words;
        SourceLayout _layout;
        TextAsset _asset;
        int _offsetStart, _referenceStart, _overflowStart, _overflowCount, _boundsStart, _side;
        float _quantMinimumX, _quantMinimumZ;
        double _quantScaleX, _quantScaleZ;
        bool _opened, _disposed;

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
        public static int LiveReaders { get; private set; }
        public int VertexCount => _layout.VertexCount;
        public int TriangleCount => _layout.TriangleCount;
        public const int PackedMagic = 0x50484f52;
        public const int PackedVersion = 1;
        public const int PackedHeaderWords = 32;

        RoaWorldMapPackedHeightIndex() { }

        /// <summary>
        /// expectedFingerprint must come from the matching, build-verified bake.
        /// This method deliberately does not scan the complete packed payload.
        /// Build/export must verify its complete SHA; Dispose before unloading.
        /// </summary>
        public static RoaWorldMapPackedHeightIndex Open(TextAsset asset, string expectedFingerprint)
        {
            var reader = new RoaWorldMapPackedHeightIndex();
            try { reader.Initialize(asset, expectedFingerprint); return reader; }
            catch { reader.Dispose(); throw; }
        }

        void Initialize(TextAsset asset, string expectedFingerprint)
        {
            if (asset == null) throw new ArgumentNullException(nameof(asset));
            if (expectedFingerprint == null || expectedFingerprint.Length != 64)
                throw new ArgumentException("A verified SHA-256 geometry fingerprint is required.", nameof(expectedFingerprint));
            var bytes = asset.GetData<byte>();
            if (bytes.Length % 4 != 0 || bytes.Length < HeaderWords * 4 || bytes.Length > MaximumIndexBytes)
                throw new InvalidOperationException("Invalid world-map height index length.");
            if (!BitConverter.IsLittleEndian) throw new PlatformNotSupportedException("Packed height indices require little-endian float32 words.");
            _packed = asset.GetData<int>();
            if (_packed.Length >= RoaWorldMapCompactHeightStorage.HeaderWords
                && _packed[0] == PackedMagic && _packed[1] == RoaWorldMapCompactHeightStorage.Version)
            {
                _compact = new RoaWorldMapCompactHeightStorage(asset, expectedFingerprint);
                _layout = _compact.Layout; _side = _compact.Side; _overflowCount = _compact.BroadCount;
                GeometryFingerprint = _compact.GeometryFingerprint; PayloadFingerprint = _compact.PayloadFingerprint;
                LocalBucketReferences = _compact.References; MaximumLocalBucketCandidates = _compact.MaximumCandidates;
                _quantMinimumX = _layout.Bounds.min.x - .00001f; _quantMinimumZ = _layout.Bounds.min.z - .00001f;
                _quantScaleX = QuantizationScale(_quantMinimumX, _layout.Bounds.max.x + .00001f);
                _quantScaleZ = QuantizationScale(_quantMinimumZ, _layout.Bounds.max.z + .00001f);
                EstimatedStorageBytes = _compact.StorageBytes; _asset = asset; _opened = true; LiveReaders++; return;
            }
            if (_packed.Length < PackedHeaderWords || _packed[0] != PackedMagic || _packed[1] != PackedVersion || _packed[2] != _packed.Length)
                throw new InvalidOperationException("Unsupported packed height header.");
            _positionStart = _packed[5]; _triangleStart = _packed[7];
            long positionEnd = PackedHeaderWords + (long)_packed[6] * 3;
            long triangleEnd = positionEnd + _packed[8];
            if (_packed[6] < 0 || _packed[8] < 0 || _packed[8] % 3 != 0 || _positionStart != PackedHeaderWords
                || _triangleStart != positionEnd || _packed[3] != triangleEnd || _packed[4] < HeaderWords
                || triangleEnd + _packed[4] != _packed.Length)
                throw new InvalidOperationException("Invalid packed height sections.");
            if (_packed[9] != 0) throw new InvalidOperationException("Unsupported packed height flags.");
            for (int i = 18; i < PackedHeaderWords; i++) if (_packed[i] != 0) throw new InvalidOperationException("Unsupported packed height reserved fields.");
            _words = _packed.GetSubArray(_packed[3], _packed[4]);
            if (_words[0] != Magic || _words[1] != FormatVersion || !SupportedSide(_words[2]) || _words[3] != _words.Length
                || _words[31] != MaximumBucketCopies)
                throw new InvalidOperationException("Unsupported world-map height index header.");
            _side = _words[2];
            GeometryFingerprint = ReadFingerprint(_words, FingerprintWord);
            PayloadFingerprint = ReadFingerprint(_packed, 10);
            if (!string.Equals(GeometryFingerprint, expectedFingerprint, StringComparison.Ordinal))
                throw new InvalidOperationException("World-map height index fingerprint does not match its verified source.");

            if (_words[4] != _packed[6] || _words[5] != _packed[8] || _words[6] < 1 || _words[6] > 65536
                || _words[7] != _words[5] / 3 || _words[9] < 0 || _words[10] < 0 || _words[10] % 4 != 0
                || _words[11] < 12 || _words[11] % 4 != 0 || _words[10] + 12 > _words[11]
                || _words[12] != (int)IndexFormat.UInt16 && _words[12] != (int)IndexFormat.UInt32)
                throw new InvalidOperationException("Invalid packed height source metadata.");
            _layout = new SourceLayout { VertexCount = _words[4], IndexCount = _words[5], TriangleCount = _words[7],
                PositionStream = _words[9], PositionOffset = _words[10], PositionStride = _words[11], IndexFormat = (IndexFormat)_words[12],
                SubMeshes = new SubMeshLayout[_words[6]] };
            var savedBounds = new Bounds { center = new Vector3(Float(_words[13]), Float(_words[14]), Float(_words[15])),
                extents = new Vector3(Float(_words[16]), Float(_words[17]), Float(_words[18])) };
            _layout.Bounds = savedBounds;
            Vector3 center = _layout.Bounds.center, extent = _layout.Bounds.extents;
            if (!Finite(center.x) || !Finite(center.y) || !Finite(center.z) || !Finite(extent.x) || !Finite(extent.y) || !Finite(extent.z)
                || extent.x < 0 || extent.y < 0 || extent.z < 0 || HeaderWords + (long)SubMeshWords * _layout.SubMeshes.Length > _words.Length)
                throw new InvalidOperationException("Invalid packed height bounds/layout.");
            long totalIndices = 0;
            for (int i = 0; i < _layout.SubMeshes.Length; i++)
            {
                int at = HeaderWords + i * SubMeshWords;
                var sub = new SubMeshLayout { IndexStart = _words[at], IndexCount = _words[at+1], BaseVertex = _words[at+2],
                    FirstVertex = _words[at+3], VertexCount = _words[at+4], TriangleStart = _words[at+5] };
                if (sub.IndexStart < 0 || sub.IndexCount < 0 || sub.IndexCount % 3 != 0 || sub.BaseVertex < 0 || sub.FirstVertex < 0 || sub.VertexCount < 0
                    || (long)sub.FirstVertex + sub.VertexCount > _layout.VertexCount || sub.TriangleStart != totalIndices / 3)
                    throw new InvalidOperationException("Invalid packed height submesh metadata.");
                _layout.SubMeshes[i] = sub; totalIndices += sub.IndexCount;
            }
            if (totalIndices != _layout.IndexCount) throw new InvalidOperationException("Incomplete packed height triangle stream.");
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

            // One borrowed TextAsset view owns positions, triangles and buckets.
            // This reader never acquires MeshData and retains no Mesh reference.
            _asset = asset; _opened = true; LiveReaders++;
            EstimatedStorageBytes = (long)_packed.Length * 4 + _layout.SubMeshes.Length * SubMeshWords * 4L + 512;
        }
        static float Float(int word) => BitConverter.Int32BitsToSingle(word);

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
            if ((uint)index >= (uint)_layout.VertexCount) throw new InvalidOperationException("Packed height triangle has an invalid vertex.");
            if (_compact != null) return _compact.Vertex(index);
            int at = checked(_positionStart + index * 3);
            return new Vector3(Float(_packed[at]), Float(_packed[at + 1]), Float(_packed[at + 2]));
        }
        void Triangle(int triangle, out Vector3 a, out Vector3 b, out Vector3 c)
        {
            if ((uint)triangle >= (uint)_layout.TriangleCount) throw new InvalidOperationException("Packed height bucket has an invalid triangle.");
            int at = checked(_triangleStart + triangle * 3);
            if (_compact != null)
            {
                int first = checked(triangle * 3);
                a = Vertex(_compact.TriangleIndex(first)); b = Vertex(_compact.TriangleIndex(first + 1)); c = Vertex(_compact.TriangleIndex(first + 2));
            }
            else { a = Vertex(_packed[at]); b = Vertex(_packed[at + 1]); c = Vertex(_packed[at + 2]); }
        }

        public bool TryHeight(float x, float z, out float height)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(RoaWorldMapPackedHeightIndex));
            height = 0;
            LastQueryCandidateCount = LastQueryBoundsPassCount = LastQueryPlaneCount = 0;
            if (!Finite(x) || !Finite(z)) return false;
            Bounds bounds = _layout.Bounds;
            if (x < bounds.min.x - .00001f || x > bounds.max.x + .00001f || z < bounds.min.z - .00001f || z > bounds.max.z + .00001f) return false;
            int bucket = Bucket(z, bounds.min.z, bounds.size.z, _side) * _side + Bucket(x, bounds.min.x, bounds.size.x, _side);
            int begin = _compact != null ? _compact.Offset(bucket) : _words[_offsetStart + bucket];
            int end = _compact != null ? _compact.Offset(bucket + 1) : _words[_offsetStart + bucket + 1];
            int expectedLocal = _compact != null ? _compact.Count(bucket) : end - begin;
            LastQueryCandidateCount = expectedLocal + _overflowCount;
            int quantizedX = QuantizeCoordinate(x, _quantMinimumX, _quantScaleX);
            int quantizedZ = QuantizeCoordinate(z, _quantMinimumZ, _quantScaleZ);
            int coarseX = _overflowCount > 0 ? Bucket(x, bounds.min.x, bounds.size.x) : 0;
            int coarseZ = _overflowCount > 0 ? Bucket(z, bounds.min.z, bounds.size.z) : 0;
            bool found = false, contained = false;
            int local = begin, broad = 0, previousLocal = -1, nextLocal = -1, localCount = 0;
            bool localReady = false;
            while (local < end || localReady || broad < _overflowCount)
            {
                // The two sorted streams retain the old flattened triangle
                // order without copying a broad face into thousands of cells.
                if (_compact != null && !localReady && local < end)
                {
                    nextLocal = _compact.NextReference(ref local, end, ref previousLocal); localReady = true;
                    if (++localCount > expectedLocal) throw new InvalidOperationException("Compact height bucket exceeds recorded triangle count.");
                }
                int broadTriangle = broad < _overflowCount ? (_compact != null ? _compact.Broad(broad) : _words[_overflowStart + broad]) : int.MaxValue;
                bool fromBroad = _compact != null ? !localReady || broad < _overflowCount && broadTriangle < nextLocal
                    : local >= end || broad < _overflowCount && broadTriangle < _words[_referenceStart + local];
                int triangle;
                if (fromBroad) { triangle = broadTriangle; broad++; }
                else if (_compact != null) { triangle = nextLocal; localReady = false; }
                else triangle = _words[_referenceStart + local++];

                if ((uint)triangle >= (uint)_layout.TriangleCount)
                    throw new InvalidOperationException("World-map height bucket has an invalid triangle.");
                int boundAt = _boundsStart + triangle * QuantizedBoundsWordsPerTriangle;
                uint lower = _compact != null ? _compact.Lower(triangle) : unchecked((uint)_words[boundAt]);
                uint upper = _compact != null ? _compact.Upper(triangle) : unchecked((uint)_words[boundAt + 1]);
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
            if (_compact != null && (localCount != expectedLocal || local != end))
                throw new InvalidOperationException("Compact height bucket does not match recorded byte/count boundaries.");
            return found;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            if (_opened) { _opened = false; LiveReaders--; }
            _packed = default; _words = default; _compact = null; _asset = null;
        }
    }

}
