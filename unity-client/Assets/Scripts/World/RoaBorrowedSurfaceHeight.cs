using System;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;

namespace RealmOfAshes.World
{
    /// <summary>
    /// Exact saved Float32 mesh geometry, borrowed for the owner's enabled lifetime.
    /// No managed vertex/index copies. MeshData snapshots are copy-on-write, so a
    /// second view detects same-Mesh edits without rescanning unchanged geometry.
    /// </summary>
    public sealed class RoaBorrowedSurfaceHeight : IDisposable
    {
        const int Side = 32, TrianglesPerBlock = 64, MaximumCellsPerBlock = 16;
        struct Part { public int Start, Count, BaseVertex, FirstTriangle; }
        Mesh _source;
        Mesh.MeshDataArray _lease;
        bool _hasLease, _disposed, _indexed, _hasBounds;
        NativeArray<float> _positions;
        NativeArray<ushort> _indices16;
        NativeArray<uint> _indices32;
        NativeArray<Vector4> _blocks;
        NativeArray<int> _starts, _references, _broad;
        readonly Matrix4x4 _frame;
        readonly Part[] _parts;
        readonly int _stream, _offset, _stride;
        readonly IndexFormat _indexFormat;
        Bounds _bounds;

        public static int LiveGeometryLeases { get; private set; }
        public static long LiveOwnedNativeBytes { get; private set; }
        public int VertexCount { get; }
        public int TriangleCount { get; }
        public int IndexBuildCount { get; private set; }
        public int BufferIdentityChecks { get; private set; }
        public int FullComparisonScans => 0;
        public int IndexedBlockCount => _blocks.IsCreated ? _blocks.Length : 0;
        public int BroadBlockCount => _broad.IsCreated ? _broad.Length : 0;
        public int LocalReferenceCount => _references.IsCreated ? _references.Length : 0;
        public long OwnedManagedGeometryBytes => 0;
        public long OwnedNativeBytes { get; private set; }
        public long PeakScratchBytes { get; private set; }
        public long BorrowedSourceBytes => (long)_positions.Length * 4
            + (_indexFormat == IndexFormat.UInt16 ? (long)_indices16.Length * 2 : (long)_indices32.Length * 4);
        // At most 16 CSR references and one broad-list slot per 64 triangles.
        // Bounds are exact floats, not quantized geometry or sampled heights.
        public long MaximumIndexBytes => 84L * ((TriangleCount + 63L) / 64) + (Side * Side + 1L) * 4;

        public RoaBorrowedSurfaceHeight(Mesh mesh, Matrix4x4 frame)
        {
            if (mesh == null) throw new ArgumentNullException(nameof(mesh));
            if (!mesh.isReadable || !mesh.HasVertexAttribute(VertexAttribute.Position)
                || mesh.GetVertexAttributeFormat(VertexAttribute.Position) != VertexAttributeFormat.Float32
                || mesh.GetVertexAttributeDimension(VertexAttribute.Position) != 3)
                throw new NotSupportedException("Saved surface requires readable exact Float32 xyz positions.");
            _stream = mesh.GetVertexAttributeStream(VertexAttribute.Position);
            int byteOffset = mesh.GetVertexAttributeOffset(VertexAttribute.Position), byteStride = mesh.GetVertexBufferStride(_stream);
            if (byteOffset < 0 || byteOffset % 4 != 0 || byteStride <= 0 || byteStride % 4 != 0 || byteOffset + 12 > byteStride)
                throw new NotSupportedException("Unsupported saved surface position layout.");
            _offset = byteOffset / 4; _stride = byteStride / 4;
            _indexFormat = mesh.indexFormat;
            if (_indexFormat != IndexFormat.UInt16 && _indexFormat != IndexFormat.UInt32)
                throw new NotSupportedException("Unsupported saved surface index format.");
            _frame = frame; _source = mesh; VertexCount = mesh.vertexCount;
            _parts = new Part[mesh.subMeshCount];
            try
            {
                _lease = Mesh.AcquireReadOnlyMeshData(mesh); _hasLease = true; LiveGeometryLeases++;
                var data = _lease[0]; _positions = data.GetVertexData<float>(_stream);
                if (_indexFormat == IndexFormat.UInt16) _indices16 = data.GetIndexData<ushort>();
                else _indices32 = data.GetIndexData<uint>();
                int capacity = _indexFormat == IndexFormat.UInt16 ? _indices16.Length : _indices32.Length;
                int triangles = 0;
                for (int i = 0; i < _parts.Length; i++)
                {
                    var sub = data.GetSubMesh(i);
                    if (sub.topology != MeshTopology.Triangles || sub.indexCount % 3 != 0
                        || sub.indexStart < 0 || (long)sub.indexStart + sub.indexCount > capacity)
                        throw new NotSupportedException("Saved surface contains invalid/non-triangle topology.");
                    _parts[i] = new Part { Start = sub.indexStart, Count = sub.indexCount,
                        BaseVertex = sub.baseVertex, FirstTriangle = triangles };
                    triangles = checked(triangles + sub.indexCount / 3);
                }
                TriangleCount = triangles;
                if (VertexCount == 0 || (long)(VertexCount - 1) * _stride + _offset + 3 > _positions.Length)
                    throw new InvalidOperationException("Saved surface position buffer is incomplete.");
            }
            catch { Dispose(); throw; }
        }

        public bool Matches(Mesh mesh, Matrix4x4 frame)
        {
            if (_disposed || mesh != _source || !_frame.Equals(frame) || mesh.vertexCount != VertexCount
                || mesh.subMeshCount != _parts.Length || mesh.indexFormat != _indexFormat
                || mesh.GetVertexAttributeStream(VertexAttribute.Position) != _stream
                || mesh.GetVertexAttributeOffset(VertexAttribute.Position) != _offset * 4
                || mesh.GetVertexBufferStride(_stream) != _stride * 4
                || mesh.GetVertexAttributeFormat(VertexAttribute.Position) != VertexAttributeFormat.Float32
                || mesh.GetVertexAttributeDimension(VertexAttribute.Position) != 3) return false;
            BufferIdentityChecks++;
            using (var current = Mesh.AcquireReadOnlyMeshData(mesh))
            {
                var data = current[0];
                // NativeArray.Equals checks backing-buffer identity and length,
                // not values. A held read-only MeshData snapshot makes a write
                // detach its buffers; no managed geometry/hash scan is needed.
                if (!_positions.Equals(data.GetVertexData<float>(_stream))) return false;
                if (_indexFormat == IndexFormat.UInt16 ? !_indices16.Equals(data.GetIndexData<ushort>())
                    : !_indices32.Equals(data.GetIndexData<uint>())) return false;
                for (int i = 0; i < _parts.Length; i++)
                {
                    var sub = data.GetSubMesh(i); var old = _parts[i];
                    if (sub.topology != MeshTopology.Triangles || sub.indexStart != old.Start
                        || sub.indexCount != old.Count || sub.baseVertex != old.BaseVertex) return false;
                }
                return true;
            }
        }

        // Cached only on this held snapshot, never on a Mesh reference or a later lease.
        string _preparedUvMirrorGeometryHash128;
        public int PreparedUvMirrorHashBuildCount { get; private set; }
        public long PreparedUvMirrorHashedBytes { get; private set; }
        internal bool MatchesPreparedUvMirror(Mesh mesh, Matrix4x4 frame, string expectedHash128)
        {
            if (mesh == null || !mesh.isReadable) return false;
            try
            {
                if (!LiteralHash128(expectedHash128) || !Matches(mesh, frame)
                    || !UvMirrorLayoutMatches(mesh, _lease[0])) return false;
                if (_preparedUvMirrorGeometryHash128 == null)
                {
                    _preparedUvMirrorGeometryHash128 = UvMirrorHash128(_lease[0], out long bytes);
                    PreparedUvMirrorHashedBytes = bytes; PreparedUvMirrorHashBuildCount++;
                }
                return string.Equals(_preparedUvMirrorGeometryHash128, expectedHash128, StringComparison.Ordinal)
                    && Matches(mesh, frame) && UvMirrorLayoutMatches(mesh, _lease[0]);
            }
            catch (NotSupportedException) { return false; }
        }
        static bool LiteralHash128(string value)
        {
            if (value == null || value.Length != 32) return false;
            foreach (char c in value) if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f'))) return false;
            return true;
        }
        static bool UvMirrorLayout(Mesh.MeshData data)
        {
            if (!data.HasVertexAttribute(VertexAttribute.Position) || !data.HasVertexAttribute(VertexAttribute.TexCoord0)
                || data.GetVertexAttributeFormat(VertexAttribute.Position) != VertexAttributeFormat.Float32
                || data.GetVertexAttributeDimension(VertexAttribute.Position) != 3
                || data.GetVertexAttributeFormat(VertexAttribute.TexCoord0) != VertexAttributeFormat.Float32
                || data.GetVertexAttributeDimension(VertexAttribute.TexCoord0) != 2) return false;
            int stream = data.GetVertexAttributeStream(VertexAttribute.Position), stride = data.GetVertexBufferStride(stream);
            int position = data.GetVertexAttributeOffset(VertexAttribute.Position), uv = data.GetVertexAttributeOffset(VertexAttribute.TexCoord0);
            return data.GetVertexAttributeStream(VertexAttribute.TexCoord0) == stream
                && position >= 0 && uv >= 0 && stride > 0 && position + 12 <= stride && uv + 8 <= stride
                && (data.indexFormat == IndexFormat.UInt16 || data.indexFormat == IndexFormat.UInt32);
        }
        static bool UvMirrorLayoutMatches(Mesh mesh, Mesh.MeshData data)
            => UvMirrorLayout(data) && mesh.HasVertexAttribute(VertexAttribute.TexCoord0)
                && mesh.GetVertexAttributeFormat(VertexAttribute.TexCoord0) == data.GetVertexAttributeFormat(VertexAttribute.TexCoord0)
                && mesh.GetVertexAttributeDimension(VertexAttribute.TexCoord0) == data.GetVertexAttributeDimension(VertexAttribute.TexCoord0)
                && mesh.GetVertexAttributeStream(VertexAttribute.TexCoord0) == data.GetVertexAttributeStream(VertexAttribute.TexCoord0)
                && mesh.GetVertexAttributeOffset(VertexAttribute.TexCoord0) == data.GetVertexAttributeOffset(VertexAttribute.TexCoord0);
        static string UvMirrorHash128(Mesh.MeshData data, out long bytes)
        {
            if (!UvMirrorLayout(data)) throw new NotSupportedException("Prepared UV mirror requires exact interleaved Float32 position3/UV0_2.");
            int stream = data.GetVertexAttributeStream(VertexAttribute.Position);
            var vertexBytes = data.GetVertexData<byte>(stream); var indexBytes = data.GetIndexData<byte>();
            bytes = (long)vertexBytes.Length + indexBytes.Length;
            using (var header = new System.IO.MemoryStream())
            {
                using (var writer = new System.IO.BinaryWriter(header, System.Text.Encoding.UTF8, true))
                {
                    writer.Write("roa.preparedUvMirrorGeometry.nativeHash128.v2"); writer.Write(data.vertexCount);
                    foreach (var attribute in new[] { VertexAttribute.Position, VertexAttribute.TexCoord0 })
                    {
                        writer.Write((int)attribute); writer.Write((int)data.GetVertexAttributeFormat(attribute));
                        writer.Write(data.GetVertexAttributeDimension(attribute)); writer.Write(data.GetVertexAttributeStream(attribute));
                        writer.Write(data.GetVertexAttributeOffset(attribute));
                    }
                    writer.Write(data.GetVertexBufferStride(stream)); writer.Write((int)data.indexFormat);
                    writer.Write(vertexBytes.Length); writer.Write(indexBytes.Length); writer.Write(data.subMeshCount);
                    for (int i = 0; i < data.subMeshCount; i++)
                    {
                        var sub = data.GetSubMesh(i);
                        writer.Write((int)sub.topology); writer.Write(sub.indexStart); writer.Write(sub.indexCount);
                        writer.Write(sub.baseVertex); writer.Write(sub.firstVertex); writer.Write(sub.vertexCount);
                    }
                    writer.Flush();
                }
                // Fixed three-part domain: one small serialized header, one full
                // native vertex view, one full native index view. Append boundaries
                // are identical in authoring/player; no geometry copy or SHA loop.
                Hash128 hash = Hash128.Compute<byte>(header.GetBuffer(), 0, checked((int)header.Length));
                hash.Append<byte>(vertexBytes); hash.Append<byte>(indexBytes);
                return hash.ToString();
            }
        }
#if UNITY_EDITOR
        public static bool TryUvMirrorGeometryHash128ForBake(Mesh mesh, out string geometryHash128)
        {
            geometryHash128 = null;
            if (mesh == null || !mesh.isReadable) return false;
            using (var lease = Mesh.AcquireReadOnlyMeshData(mesh))
            {
                if (!UvMirrorLayout(lease[0])) return false;
                geometryHash128 = UvMirrorHash128(lease[0], out _); return true;
            }
        }
#endif

        public Vector3 WorldVertex(int index)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(RoaBorrowedSurfaceHeight));
            if ((uint)index >= (uint)VertexCount) throw new InvalidOperationException("Saved surface index exceeds its vertex buffer.");
            int at = index * _stride + _offset;
            return _frame.MultiplyPoint3x4(new Vector3(_positions[at], _positions[at + 1], _positions[at + 2]));
        }
        int Index(int offset, int baseVertex)
        {
            long value = (_indexFormat == IndexFormat.UInt16 ? _indices16[offset] : (long)_indices32[offset]) + baseVertex;
            if (value < 0 || value >= VertexCount) throw new InvalidOperationException("Saved surface has an invalid base-vertex index.");
            return (int)value;
        }
        void Triangle(int triangle, out Vector3 a, out Vector3 b, out Vector3 c)
        {
            for (int i = 0; i < _parts.Length; i++)
            {
                var part = _parts[i]; int relative = triangle - part.FirstTriangle;
                if (relative < 0 || relative >= part.Count / 3) continue;
                int at = part.Start + relative * 3;
                a = WorldVertex(Index(at, part.BaseVertex)); b = WorldVertex(Index(at + 1, part.BaseVertex)); c = WorldVertex(Index(at + 2, part.BaseVertex)); return;
            }
            throw new InvalidOperationException("Saved surface triangle is outside its submeshes.");
        }
        void EnsureBounds()
        {
            if (_hasBounds) return;
            _bounds = new Bounds(WorldVertex(0), Vector3.zero);
            for (int i = 1; i < VertexCount; i++) _bounds.Encapsulate(WorldVertex(i));
            _hasBounds = true;
        }
        int X(float x) => _bounds.size.x > 0 ? Mathf.Clamp(Mathf.FloorToInt((x - _bounds.min.x) / _bounds.size.x * Side), 0, Side - 1) : 0;
        int Z(float z) => _bounds.size.z > 0 ? Mathf.Clamp(Mathf.FloorToInt((z - _bounds.min.z) / _bounds.size.z * Side), 0, Side - 1) : 0;
        static Vector4 TriangleBounds(Vector3 a, Vector3 b, Vector3 c) => new Vector4(
            Mathf.Min(a.x, Mathf.Min(b.x, c.x)), Mathf.Max(a.x, Mathf.Max(b.x, c.x)),
            Mathf.Min(a.z, Mathf.Min(b.z, c.z)), Mathf.Max(a.z, Mathf.Max(b.z, c.z)));

        void EnsureIndex()
        {
            if (_indexed) return;
            EnsureBounds();
            int blockCount = (int)((TriangleCount + 63L) / 64);
            try
            {
                _blocks = new NativeArray<Vector4>(blockCount, Allocator.Persistent, NativeArrayOptions.UninitializedMemory);
                _starts = new NativeArray<int>(Side * Side + 1, Allocator.Persistent);
                var counts = new NativeArray<int>(Side * Side, Allocator.Temp);
                try
                {
                    PeakScratchBytes = counts.Length * 4L;
                    int referenceCount = 0, broadCount = 0;
                    for (int block = 0; block < blockCount; block++)
                    {
                        var box = new Vector4(float.PositiveInfinity, float.NegativeInfinity, float.PositiveInfinity, float.NegativeInfinity);
                        int end = Math.Min(TriangleCount, (block + 1) * TrianglesPerBlock);
                        for (int t = block * TrianglesPerBlock; t < end; t++)
                        {
                            Triangle(t, out var a, out var b, out var c); var q = TriangleBounds(a, b, c);
                            box.x = Mathf.Min(box.x, q.x); box.y = Mathf.Max(box.y, q.y);
                            box.z = Mathf.Min(box.z, q.z); box.w = Mathf.Max(box.w, q.w);
                        }
                        _blocks[block] = box;
                        int cells = (X(box.y) - X(box.x) + 1) * (Z(box.w) - Z(box.z) + 1);
                        if (cells > MaximumCellsPerBlock) { broadCount++; continue; }
                        for (int z = Z(box.z); z <= Z(box.w); z++) for (int x = X(box.x); x <= X(box.y); x++)
                        { counts[z * Side + x]++; referenceCount = checked(referenceCount + 1); }
                    }
                    int total = 0;
                    for (int i = 0; i < counts.Length; i++) { _starts[i] = total; total += counts[i]; counts[i] = _starts[i]; }
                    _starts[counts.Length] = total;
                    if (total != referenceCount) throw new InvalidOperationException("Saved surface block index count differs.");
                    _references = new NativeArray<int>(referenceCount, Allocator.Persistent, NativeArrayOptions.UninitializedMemory);
                    _broad = new NativeArray<int>(broadCount, Allocator.Persistent, NativeArrayOptions.UninitializedMemory);
                    int broad = 0;
                    for (int block = 0; block < blockCount; block++)
                    {
                        var box = _blocks[block];
                        if ((X(box.y) - X(box.x) + 1) * (Z(box.w) - Z(box.z) + 1) > MaximumCellsPerBlock) { _broad[broad++] = block; continue; }
                        for (int z = Z(box.z); z <= Z(box.w); z++) for (int x = X(box.x); x <= X(box.y); x++)
                        { int key = z * Side + x; _references[counts[key]++] = block; }
                    }
                }
                finally { counts.Dispose(); }
                OwnedNativeBytes = _blocks.Length * 16L + (_starts.Length + (long)_references.Length + _broad.Length) * 4;
                if (OwnedNativeBytes > MaximumIndexBytes) throw new InvalidOperationException("Saved surface block index exceeded its proven storage bound.");
                LiveOwnedNativeBytes += OwnedNativeBytes; _indexed = true; IndexBuildCount++;
            }
            catch { ReleaseIndex(); throw; }
        }

        public bool TryHeight(float x, float z, out float height)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(RoaBorrowedSurfaceHeight));
            EnsureBounds(); height = 0;
            if (x < _bounds.min.x - .00001f || x > _bounds.max.x + .00001f
                || z < _bounds.min.z - .00001f || z > _bounds.max.z + .00001f) return false;
            EnsureIndex(); int cx = X(x), cz = Z(z), cell = cz * Side + cx;
            bool found = false, contained = false;
            for (int at = _starts[cell]; at < _starts[cell + 1]; at++) Visit(_references[at], x, z, cx, cz, ref found, ref contained, ref height);
            for (int at = 0; at < _broad.Length; at++) Visit(_broad[at], x, z, cx, cz, ref found, ref contained, ref height);
            return found;
        }
        void Visit(int block, float x, float z, int cx, int cz, ref bool found, ref bool contained, ref float height)
        {
            var box = _blocks[block];
            float ex = (box.y - box.x) * .00004f + .00001f, ez = (box.w - box.z) * .00004f + .00001f;
            if (x < box.x - ex || x > box.y + ex || z < box.z - ez || z > box.w + ez) return;
            int end = Math.Min(TriangleCount, (block + 1) * TrianglesPerBlock);
            for (int t = block * TrianglesPerBlock; t < end; t++)
            {
                Triangle(t, out var a, out var b, out var c); var q = TriangleBounds(a, b, c);
                // A block can span cells its individual triangle does not.
                // Preserve the old triangle-level 32x32 candidate membership,
                // including exactly its edge-extrapolation fallback contract.
                if (cx < X(q.x) || cx > X(q.y) || cz < Z(q.z) || cz > Z(q.w)) continue;
                ex = (q.y - q.x) * .00004f + .00001f; ez = (q.w - q.z) * .00004f + .00001f;
                if (x < q.x - ex || x > q.y + ex || z < q.z - ez || z > q.w + ez) continue;
                double az = (double)a.z - c.z, ax = (double)a.x - c.x,
                    bz = (double)b.z - c.z, bx = (double)b.x - c.x;
                double area = bz * ax - bx * az;
                if (Math.Abs(area) < .0000001) continue;
                double inverse = 1 / area, qx = (double)x - c.x, qz = (double)z - c.z;
                double u = (bz * qx - bx * qz) * inverse, w = (-az * qx + ax * qz) * inverse;
                if (u < -.00002f || w < -.00002f || u + w > 1.00002f) continue;
                bool inside = u >= -1e-10 && w >= -1e-10 && u + w <= 1 + 1e-10;
                float hit = (float)(u * a.y + w * b.y + (1 - u - w) * c.y);
                if (contained && !inside) continue;
                if (inside && !contained) { height = hit; found = true; contained = true; continue; }
                if (!found || hit > height) height = hit; found = true;
            }
        }
        void ReleaseIndex()
        {
            if (_indexed) LiveOwnedNativeBytes -= OwnedNativeBytes;
            if (_blocks.IsCreated) _blocks.Dispose(); if (_starts.IsCreated) _starts.Dispose();
            if (_references.IsCreated) _references.Dispose(); if (_broad.IsCreated) _broad.Dispose();
            _blocks = default; _starts = default; _references = default; _broad = default;
            OwnedNativeBytes = 0; _indexed = false;
        }
        public void Dispose()
        {
            if (_disposed) return;
            ReleaseIndex();
            if (_hasLease) { _lease.Dispose(); _hasLease = false; LiveGeometryLeases--; }
            _positions = default; _indices16 = default; _indices32 = default; _source = null; _disposed = true;
        }
    }
}
