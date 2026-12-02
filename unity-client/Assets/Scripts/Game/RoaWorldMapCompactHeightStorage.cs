using System;
using System.Text;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;

namespace RealmOfAshes.World
{
    // DRAFT ONLY. Borrows the same TextAsset for its complete lifetime. No decoded
    // vertex/index/CSR arrays, MeshData, native allocation, cache or lazy file IO.
    public sealed class RoaWorldMapCompactHeightStorage
    {
        public const int Version = 2, HeaderWords = 40, GeometryWord = 24, PayloadWord = 32;
        readonly NativeArray<byte> _bytes;
        readonly NativeArray<int> _header, _metadata, _offsets, _counts, _bounds, _positions;
        readonly int _positionAt, _triangleAt, _indexWidth, _referenceAt, _referenceBytes;
        readonly int _broadAt, _broadWidth;
        public readonly RoaWorldMapPackedHeightIndex.SourceLayout Layout;
        public readonly int Side, References, BroadCount, MaximumCandidates;
        public readonly string GeometryFingerprint, PayloadFingerprint;
        public long StorageBytes => _bytes.Length + Layout.SubMeshes.Length * 24L + 512;

        static void Need(bool valid, string message)
        { if (!valid) throw new InvalidOperationException("Compact height: " + message); }
        public static int Width(int count) => count <= 0 ? throw new InvalidOperationException("Invalid compact integer domain.")
            : count <= 65536 ? 2 : count <= 16777216 ? 3 : 4;
        static int Align4(long at)
        { Need(at >= 0 && at <= int.MaxValue - 3, "section overflow"); return (int)((at + 3) & ~3L); }
        static int Exact(long actual, int expected)
        { Need(actual >= 0 && actual <= int.MaxValue && actual == expected, "noncanonical section boundary"); return expected; }
        static string Fingerprint(NativeArray<int> words, int at)
        {
            var text = new StringBuilder(64);
            for (int i = 0; i < 8; i++) for (int b = 0; b < 4; b++)
                text.Append(((unchecked((uint)words[at + i]) >> (b * 8)) & 255).ToString("x2"));
            return text.ToString();
        }
        static float Float(int value) => BitConverter.Int32BitsToSingle(value);
        static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
        public RoaWorldMapCompactHeightStorage(TextAsset asset, string expectedGeometry)
        {
            Need(BitConverter.IsLittleEndian, "little-endian Float32 words required");
            Need(asset != null, "missing borrowed TextAsset"); _bytes = asset.GetData<byte>();
            Need(_bytes.Length >= HeaderWords * 4 && _bytes.Length % 4 == 0
                && _bytes.Length <= RoaWorldMapPackedHeightIndex.MaximumIndexBytes, "invalid payload length");
            var allWords = asset.GetData<int>(); _header = allWords.GetSubArray(0, HeaderWords);
            Need(_header[0] == RoaWorldMapPackedHeightIndex.PackedMagic && _header[1] == Version
                && _header[2] == _bytes.Length && _header[3] == HeaderWords, "header/version/flags");
            int vertices = _header[5], indices = _header[7], triangles = _header[19];
            Need(vertices > 0 && indices > 0 && indices % 3 == 0 && triangles == indices / 3, "source counts");
            _positionAt = Exact(HeaderWords * 4L, _header[4]);
            _triangleAt = Exact(_positionAt + vertices * 12L, _header[6]);
            _indexWidth = _header[8]; Need(_indexWidth == Width(vertices), "noncanonical triangle width");
            int metadataAt = Exact(Align4(_triangleAt + indices * (long)_indexWidth), _header[9]);
            int metadataWords = _header[10];
            Need(metadataWords >= 46 && metadataWords <= 40 + 65536 * 6, "metadata count");
            int offsetsAt = Exact(metadataAt + metadataWords * 4L, _header[11]);
            Side = _header[20]; Need(RoaWorldMapPackedHeightIndex.SupportedSide(Side), "bucket side");
            int offsets = _header[12]; Need(offsets == Side * Side + 1, "bucket offset count");
            int countsAt = Exact(offsetsAt + offsets * 4L, _header[23]);
            _referenceAt = Exact(countsAt + offsets * 4L, _header[13]);
            _referenceBytes = _header[14]; References = _header[21]; MaximumCandidates = _header[22];
            Need(References >= 0 && MaximumCandidates >= 0 && MaximumCandidates <= triangles
                && _referenceBytes >= References && _referenceBytes <= References * 5L, "CSR sizes");
            _broadAt = Exact(_referenceAt + (long)_referenceBytes, _header[15]);
            BroadCount = _header[16]; _broadWidth = _header[17];
            Need(BroadCount >= 0 && BroadCount <= triangles && _broadWidth == Width(triangles), "broad domain/width");
            int boundsAt = Exact(Align4(_broadAt + BroadCount * (long)_broadWidth), _header[18]);
            Exact(boundsAt + triangles * 8L, _bytes.Length);
            _positions = allWords.GetSubArray(_positionAt / 4, checked(vertices * 3));
            _metadata = allWords.GetSubArray(metadataAt / 4, metadataWords);
            _offsets = allWords.GetSubArray(offsetsAt / 4, offsets);
            _counts = allWords.GetSubArray(countsAt / 4, offsets);
            _bounds = allWords.GetSubArray(boundsAt / 4, checked(triangles * 2));
            for (int i = checked(_triangleAt + indices * _indexWidth); i < metadataAt; i++) Need(_bytes[i] == 0, "triangle padding");
            for (int i = checked(_broadAt + BroadCount * _broadWidth); i < boundsAt; i++) Need(_bytes[i] == 0, "broad padding");
            GeometryFingerprint = Fingerprint(_header, GeometryWord); PayloadFingerprint = Fingerprint(_header, PayloadWord);
            Need(expectedGeometry != null && expectedGeometry.Length == 64
                && GeometryFingerprint == expectedGeometry && Fingerprint(_metadata, 20) == expectedGeometry, "geometry identity");
            int subCount = _metadata[6];
            Need(subCount >= 1 && subCount <= 65536 && metadataWords == 40 + subCount * 6
                && _metadata[0] == RoaWorldMapPackedHeightIndex.Magic && _metadata[1] == 4 && _metadata[2] == Side
                && _metadata[4] == vertices && _metadata[5] == indices && _metadata[7] == triangles
                && _metadata[8] == References && _metadata[30] == BroadCount && _metadata[31] == 64
                && _metadata[28] == (int)VertexAttributeFormat.Float32 && _metadata[29] == 3,
                "original source metadata identity");
            long oldReferenceStart = metadataWords + (long)offsets;
            Need(_metadata[19] == oldReferenceStart
                && _metadata[3] == oldReferenceStart + References + BroadCount + triangles * 2L,
                "original V4 section metadata");
            Need(_metadata[9] >= 0 && _metadata[10] >= 0 && _metadata[10] % 4 == 0
                && _metadata[11] >= 12 && _metadata[11] % 4 == 0 && _metadata[10] + 12L <= _metadata[11]
                && (_metadata[12] == (int)IndexFormat.UInt16 || _metadata[12] == (int)IndexFormat.UInt32), "original vertex layout");
            var bounds = new Bounds { center = new Vector3(Float(_metadata[13]), Float(_metadata[14]), Float(_metadata[15])),
                extents = new Vector3(Float(_metadata[16]), Float(_metadata[17]), Float(_metadata[18])) };
            Vector3 c = bounds.center, e = bounds.extents;
            Need(Finite(c.x) && Finite(c.y) && Finite(c.z) && Finite(e.x) && Finite(e.y) && Finite(e.z)
                && e.x >= 0 && e.y >= 0 && e.z >= 0, "source bounds");
            Layout = new RoaWorldMapPackedHeightIndex.SourceLayout { VertexCount = vertices, IndexCount = indices,
                TriangleCount = triangles, PositionStream = _metadata[9], PositionOffset = _metadata[10],
                PositionStride = _metadata[11], IndexFormat = (IndexFormat)_metadata[12], Bounds = bounds,
                SubMeshes = new RoaWorldMapPackedHeightIndex.SubMeshLayout[subCount] };
            long count = 0;
            for (int s = 0; s < subCount; s++)
            {
                int at = 40 + s * 6;
                var sub = new RoaWorldMapPackedHeightIndex.SubMeshLayout { IndexStart = _metadata[at], IndexCount = _metadata[at + 1],
                    BaseVertex = _metadata[at + 2], FirstVertex = _metadata[at + 3], VertexCount = _metadata[at + 4], TriangleStart = _metadata[at + 5] };
                Need(sub.IndexStart >= 0 && sub.IndexCount >= 0 && sub.IndexCount % 3 == 0 && sub.BaseVertex >= 0
                    && sub.FirstVertex >= 0 && sub.VertexCount >= 0 && sub.FirstVertex + (long)sub.VertexCount <= vertices
                    && sub.TriangleStart == count / 3, "submesh layout");
                count += sub.IndexCount; Layout.SubMeshes[s] = sub;
            }
            Need(count == indices, "submesh coverage");
            int previous = 0, previousCount = 0, maximum = 0;
            for (int i = 0; i < offsets; i++)
            {
                int next = _offsets[i], ordinalCount = _counts[i];
                Need(next >= previous && next <= _referenceBytes && ordinalCount >= previousCount && ordinalCount <= References
                    && (i != 0 || next == 0 && ordinalCount == 0), "CSR byte/count offsets");
                int candidates = ordinalCount - previousCount, span = next - previous;
                Need(candidates <= triangles && span >= candidates && span <= candidates * 5L, "CSR byte/count span");
                maximum = Math.Max(maximum, candidates); previous = next; previousCount = ordinalCount;
            }
            Need(previous == _referenceBytes && previousCount == References && maximum == MaximumCandidates, "CSR terminal/max counts");
            previous = -1;
            for (int i = 0; i < BroadCount; i++)
            { int triangle = Broad(i); Need(triangle > previous && triangle < triangles, "broad order/range"); previous = triangle; }
            // Full payload SHA and EVERY decoded triangle/reference/Float32 word
            // are checked by the offline transcoder/probe. Runtime retains the
            // old trusted-publication contract and does not scan all 214 streams.
        }
        public int Offset(int bucket) => _offsets[bucket];
        public int Count(int bucket) => _counts[bucket + 1] - _counts[bucket];
        public uint Lower(int triangle) => unchecked((uint)_bounds[checked(triangle * 2)]);
        public uint Upper(int triangle) => unchecked((uint)_bounds[checked(triangle * 2 + 1)]);
        public int Broad(int index) => Unsigned(checked(_broadAt + index * _broadWidth), _broadWidth);
        public int TriangleIndex(int index)
        {
            Need((uint)index < (uint)Layout.IndexCount, "triangle index range");
            int value = Unsigned(checked(_triangleAt + index * _indexWidth), _indexWidth);
            Need((uint)value < (uint)Layout.VertexCount, "triangle vertex range"); return value;
        }
        int Unsigned(int at, int width)
        {
            uint value = 0; for (int i = 0; i < width; i++) value |= (uint)_bytes[checked(at + i)] << (8 * i);
            Need(value <= int.MaxValue, "integer overflow"); return (int)value;
        }
        public Vector3 Vertex(int index)
        {
            Need((uint)index < (uint)Layout.VertexCount, "vertex range"); int at = checked(index * 3);
            return new Vector3(Float(_positions[at]), Float(_positions[at + 1]), Float(_positions[at + 2]));
        }
        public int NextReference(ref int cursor, int end, ref int previous)
        {
            Need(cursor >= 0 && cursor < end && end <= _referenceBytes, "CSR reference bounds");
            uint delta = 0; int n = 0;
            for (; n < 5; n++)
            {
                Need(cursor < end, "truncated varint"); byte value = _bytes[checked(_referenceAt + cursor++)];
                Need(n != 4 || (value & 0xf8) == 0, "varint integer overflow");
                delta |= (uint)(value & 127) << (n * 7);
                if ((value & 128) == 0)
                {
                    Need(n == 0 || (value & 127) != 0, "noncanonical varint");
                    long triangle = previous < 0 ? delta : previous + (long)delta;
                    Need(triangle >= 0 && triangle < Layout.TriangleCount && (previous < 0 || delta > 0), "CSR order/range");
                    previous = (int)triangle; return previous;
                }
            }
            throw new InvalidOperationException("Compact height: unterminated varint");
        }
#if UNITY_EDITOR
        public int MetadataWordCountForProof => _metadata.Length;
        public int MetadataWordForProof(int word) => _metadata[word];
#endif
    }
}
