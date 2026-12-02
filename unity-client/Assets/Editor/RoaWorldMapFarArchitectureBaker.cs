#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Linq;
using Unity.Collections;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace RealmOfAshes.EditorTools
{
    /// <summary>
    /// Offline source-derived LOD. Every retained vertex is a complete original record.
    /// The certificate covers the entire continuous triangle surface, not sparse samples.
    /// No source Mesh, imported model, transform or material is modified.
    /// </summary>
    public static partial class RoaWorldMapFarArchitectureBaker
    {
        [Serializable] public sealed class Options
        {
            // Canonical map-root units, before its presentation scale. The caller must
            // choose this from an explicit projection contract; no viewport is assumed.
            public float MaximumMapDeviation;
            public float MinimumFacingCosine = .995f;
            public int MaximumRepairPasses = 12;
            public long MaximumOutputRawBytes = 64L * 1024 * 1024;
            // Explicit offline visual trial ONLY. Retained records stay exact; the mapping
            // may vary Float32 NORMAL.xyz and TEXCOORD0.xy inside protected boundaries.
            // The default exact certificate and its existing callers are unchanged.
            public bool VisualTrialNormalUv0Deviation;
            // Complete mapped-face/edge/point coverage is still required in BOTH directions.
            // This permits nearby source islands to share representatives; it does not
            // permit dropping an uncovered island or changing exact protected seams.
            public bool VisualTrialMergeNearbyComponents;
        }
        [Serializable] public sealed class Report
        {
            public string SourceName;
            public int SourceVertices, OutputVertices, SourceTriangles, OutputTriangles;
            public int SubMeshes, ProtectedGeometricVertices, SurfaceComponents, CoveredComponents;
            public int MappedSegments, MappedPoints, RepairedVertices, RepairPasses;
            public long SourceRawBytes, OutputRawBytes;
            public float RequestedMapDeviation, MaximumMapDeviation, MinimumFacingCosine;
            public bool ExactNonPositionRecords, ExactProtectedBoundaries, CompleteSurfaceCertificate;
            public bool SourceUnchanged, ReductionAchieved;
            public bool VisualTrialNormalUv0Deviation, VisualTrialMergeNearbyComponents, VisualAttributesAccepted;
            public bool ComponentIdentityPreserved, BidirectionalContinuousDistanceCertified;
            public bool CoincidentSourceVerticesPreserved;
            public bool DegenerateSourceRetainedExactly;
            public int ChangedNonPositionMappings, OutputSurfaceComponents;
            public float MaximumNormalAngleDegrees, MaximumUv0Distance;
            public string FirstRoundedFrameWitnessJson;
            public string Limitation = "Geometric certificate only. Source materials and complete non-position records are retained; real desktop/mobile renders and critic acceptance are still required.";
        }
        public sealed class Result : IDisposable
        {
            public Mesh Mesh;
            public Report Certificate;
            // These are part of the inspectable certificate, not runtime scene data.
            public int[] SourceVertexForOutput, RepresentativeForSource;
            public void Dispose() { if (Mesh != null) UnityEngine.Object.DestroyImmediate(Mesh); Mesh = null; }
        }
        internal static void Need(bool value, string message)
        { if (!value) throw new InvalidOperationException("Far architecture: " + message); }
        internal static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
        internal static int Bits(float value) => value == 0f ? 0 : BitConverter.SingleToInt32Bits(value);
        internal static float UpperFloat(double value)
        {
            Need(value >= 0 && value <= float.MaxValue, "nonfinite or overflowing conservative bound");
            float rounded = (float)value;
            return rounded < value ? BitConverter.Int32BitsToSingle(BitConverter.SingleToInt32Bits(rounded) + 1) : rounded;
        }
        internal static float AffineDistanceUpper(Matrix4x4 frame, Vector3 a, Vector3 b)
        {
            // Translation cancels analytically. Subtracting translated Float32 points
            // can turn a real displacement into zero far from the map origin.
            double dx = (double)a.x - b.x, dy = (double)a.y - b.y, dz = (double)a.z - b.z;
            if (dx == 0 && dy == 0 && dz == 0) return 0;
            double Component(int row)
            {
                double x = frame[row, 0] * dx, y = frame[row, 1] * dy, z = frame[row, 2] * dz;
                // Conservative double dot-product roundoff envelope, then an upward
                // Float32 conversion. This is not a GPU rasterisation-error claim.
                double error = 16d * 2.2204460492503131e-16 * (Math.Abs(x) + Math.Abs(y) + Math.Abs(z));
                return Math.Abs(x + y + z) + error;
            }
            double mx = Component(0), my = Component(1), mz = Component(2);
            return UpperFloat(Math.Sqrt(mx * mx + my * my + mz * mz));
        }

        internal readonly struct Position : IEquatable<Position>
        {
            readonly int _x, _y, _z;
            public Position(Vector3 value) { _x = Bits(value.x); _y = Bits(value.y); _z = Bits(value.z); }
            public bool Equals(Position other) => _x == other._x && _y == other._y && _z == other._z;
            public override bool Equals(object value) => value is Position other && Equals(other);
            public override int GetHashCode() { unchecked { return ((_x * 397) ^ _y) * 397 ^ _z; } }
        }
        internal readonly struct Cell : IEquatable<Cell>
        {
            readonly long _x, _y, _z; readonly ulong _record; readonly int _component;
            public Cell(Vector3 point, double side, ulong record, int component)
            {
                _x = checked((long)Math.Floor(point.x / side)); _y = checked((long)Math.Floor(point.y / side));
                _z = checked((long)Math.Floor(point.z / side)); _record = record; _component = component;
            }
            public bool Equals(Cell value) => _x == value._x && _y == value._y && _z == value._z && _record == value._record && _component == value._component;
            public override bool Equals(object value) => value is Cell other && Equals(other);
            public override int GetHashCode() { unchecked { return ((((_x.GetHashCode() * 397 ^ _y.GetHashCode()) * 397 ^ _z.GetHashCode()) * 397) ^ _record.GetHashCode()) * 397 ^ _component; } }
        }
        internal readonly struct Face : IEquatable<Face>
        {
            public readonly int A, B, C;
            public Face(int a, int b, int c)
            {
                if (b < a && b < c) { A = b; B = c; C = a; }
                else if (c < a && c < b) { A = c; B = a; C = b; }
                else { A = a; B = b; C = c; }
            }
            public bool Equals(Face value) => A == value.A && B == value.B && C == value.C;
            public override bool Equals(object value) => value is Face other && Equals(other);
            public override int GetHashCode() { unchecked { return ((A * 397) ^ B) * 397 ^ C; } }
        }
        // Packed mesh edges commonly have adjacent endpoint IDs. UInt64's default
        // high-word XOR low-word hash maps such families to a few giant chains.
        // Mix all64 bits before folding, while preserving exact ulong equality.
        internal sealed class MixedEdgeEquality : IEqualityComparer<ulong>
        {
            public bool Equals(ulong a, ulong b) => a == b;
            public int GetHashCode(ulong value)
            {
                unchecked
                {
                    ulong mixed = value + 0x9e3779b97f4a7c15UL;
                    mixed = (mixed ^ (mixed >> 30)) * 0xbf58476d1ce4e5b9UL;
                    mixed = (mixed ^ (mixed >> 27)) * 0x94d049bb133111ebUL;
                    mixed ^= mixed >> 31;
                    return (int)(mixed ^ (mixed >> 32));
                }
            }
        }
        internal static readonly IEqualityComparer<ulong> EdgeEquality = new MixedEdgeEquality();
        internal readonly struct Triangle
        {
            public readonly int A, B, C;
            public Triangle(int a, int b, int c) { A = a; B = b; C = c; }
        }
        internal sealed class Source : IDisposable
        {
            public readonly Mesh Mesh;
            public readonly Matrix4x4 Frame;
            public readonly Vector3[] Points, MapPoints;
            public readonly int[] Geometry;
            public readonly int[] Components;
            public readonly int GeometryCount;
            public readonly bool[] Protected;
            public readonly Triangle[][] Faces;
            public readonly byte[][] Streams;
            public readonly int[] Strides;
            public readonly VertexAttributeDescriptor[] Attributes;
            public readonly int PositionStream, PositionOffset;
            public readonly string Fingerprint;
            public readonly long RawBytes;
            public Source(Mesh mesh, Matrix4x4 localToMap)
            {
                Mesh = mesh; Frame = localToMap;
                Need(mesh != null && mesh.vertexCount > 0 && mesh.subMeshCount > 0 && mesh.bindposes.Length == 0 && mesh.blendShapeCount == 0,
                    "a saved non-skinned triangle Mesh is required");
                for (int i = 0; i < 16; i++) Need(Finite(localToMap[i]), "nonfinite source-to-map matrix");
                Need(Math.Abs(localToMap.determinant) > 1e-20f && localToMap[3, 0] == 0 && localToMap[3, 1] == 0
                    && localToMap[3, 2] == 0 && localToMap[3, 3] == 1, "source-to-map must be a nonsingular affine frame");
                Attributes = mesh.GetVertexAttributes();
                var position = Attributes.Single(value => value.attribute == VertexAttribute.Position);
                Need(position.format == VertexAttributeFormat.Float32 && position.dimension == 3,
                    "unsupported source position format; no implicit vertex conversion is allowed");
                PositionStream = position.stream; PositionOffset = mesh.GetVertexAttributeOffset(VertexAttribute.Position);
                Fingerprint = RoaWorldMapWebGlSceneBudget.ExactGeometryFingerprint(mesh);
                using var lease = MeshUtility.AcquireReadOnlyMeshData(mesh); var data = lease[0];
                using var positions = new NativeArray<Vector3>(mesh.vertexCount, Allocator.Temp);
                data.GetVertices(positions); Points = positions.ToArray(); MapPoints = new Vector3[Points.Length];
                Strides = new int[mesh.vertexBufferCount]; Streams = new byte[Strides.Length][];
                for (int i = 0; i < Strides.Length; i++)
                { Strides[i] = mesh.GetVertexBufferStride(i); Streams[i] = data.GetVertexData<byte>(i).ToArray(); RawBytes += Streams[i].LongLength; }
                RawBytes += data.GetIndexData<byte>().Length;
                var geometry = new Dictionary<Position, int>(); Geometry = new int[Points.Length];
                for (int i = 0; i < Points.Length; i++)
                {
                    Vector3 p = Points[i]; Need(Finite(p.x) && Finite(p.y) && Finite(p.z), "nonfinite source vertex");
                    MapPoints[i] = localToMap.MultiplyPoint3x4(p); p = MapPoints[i];
                    Need(Finite(p.x) && Finite(p.y) && Finite(p.z), "nonfinite transformed source vertex");
                    var key = new Position(Points[i]);
                    if (!geometry.TryGetValue(key, out int id)) { id = geometry.Count; geometry.Add(key, id); }
                    Geometry[i] = id;
                }
                GeometryCount = geometry.Count; Protected = new bool[GeometryCount]; Faces = new Triangle[mesh.subMeshCount][];
                var indices16 = mesh.indexFormat == IndexFormat.UInt16 ? data.GetIndexData<ushort>() : default;
                var indices32 = mesh.indexFormat == IndexFormat.UInt32 ? data.GetIndexData<uint>() : default;
                for (int s = 0; s < Faces.Length; s++)
                {
                    var sub = mesh.GetSubMesh(s);
                    Need(sub.topology == MeshTopology.Triangles && sub.indexCount % 3 == 0 && sub.indexCount >= 0, "non-triangle source submesh");
                    int Index(int offset)
                    {
                        int index = checked(sub.indexStart + offset);
                        int absolute = checked((int)(mesh.indexFormat == IndexFormat.UInt16 ? indices16[index] : indices32[index]) + sub.baseVertex);
                        Need((uint)absolute < (uint)Points.Length, "invalid source triangle index"); return absolute;
                    }
                    var faces = Faces[s] = new Triangle[sub.indexCount / 3];
                    for (int i = 0; i < faces.Length; i++) faces[i] = new Triangle(Index(i * 3), Index(i * 3 + 1), Index(i * 3 + 2));
                    ProtectBoundary(faces, Geometry, Protected, Points);
                }
                var connected = new Disjoint(GeometryCount);
                foreach (var faces in Faces) foreach (var t in faces)
                    if (Area(Points[t.A], Points[t.B], Points[t.C], out _))
                    { connected.Join(Geometry[t.A], Geometry[t.B]); connected.Join(Geometry[t.B], Geometry[t.C]); }
                Components = new int[GeometryCount]; for (int i = 0; i < Components.Length; i++) Components[i] = connected.Root(i);
            }
            public void Dispose() { }
            bool VisualByte(int stream, int offset)
            {
                foreach (var attribute in Attributes)
                    if (attribute.stream == stream && attribute.format == VertexAttributeFormat.Float32
                        && (attribute.attribute == VertexAttribute.Normal && attribute.dimension == 3
                            || attribute.attribute == VertexAttribute.TexCoord0 && attribute.dimension == 2))
                    { int start = Mesh.GetVertexAttributeOffset(attribute.attribute); if (offset >= start && offset < start + attribute.dimension * 4) return true; }
                return false;
            }
            public float AttributeFloat(int vertex, VertexAttribute attribute, int component)
            {
                int stream = Mesh.GetVertexAttributeStream(attribute), offset = Mesh.GetVertexAttributeOffset(attribute);
                return BitConverter.ToSingle(Streams[stream], checked(vertex * Strides[stream] + offset + component * 4));
            }
            public bool SameRecord(int a, int b, bool visualTrial = false)
            {
                for (int stream = 0; stream < Streams.Length; stream++) for (int k = 0; k < Strides[stream]; k++)
                {
                    if (stream == PositionStream && k >= PositionOffset && k < PositionOffset + 12) continue;
                    if (visualTrial && VisualByte(stream, k)) continue;
                    if (Streams[stream][a * Strides[stream] + k] != Streams[stream][b * Strides[stream] + k]) return false;
                }
                return true;
            }
            public ulong RecordHash(int vertex, bool visualTrial = false)
            {
                unchecked
                {
                    ulong hash = 14695981039346656037UL;
                    for (int stream = 0; stream < Streams.Length; stream++) for (int k = 0; k < Strides[stream]; k++)
                    {
                        if (stream == PositionStream && k >= PositionOffset && k < PositionOffset + 12) continue;
                        if (visualTrial && VisualByte(stream, k)) continue;
                        hash = (hash ^ Streams[stream][vertex * Strides[stream] + k]) * 1099511628211UL;
                    }
                    return hash;
                }
            }
        }
        internal static ulong Edge(int a, int b) => a < b ? ((ulong)(uint)a << 32) | (uint)b : ((ulong)(uint)b << 32) | (uint)a;
        internal static bool Area(Vector3 a, Vector3 b, Vector3 c, out Vector3 normal)
        {
            // Double arithmetic prevents a real, very small float-coordinate triangle
            // from being mistaken for a collapsed face by float squared-area underflow.
            double ux = (double)b.x - a.x, uy = (double)b.y - a.y, uz = (double)b.z - a.z;
            double vx = (double)c.x - a.x, vy = (double)c.y - a.y, vz = (double)c.z - a.z;
            return NormalFromEdges(ux, uy, uz, vx, vy, vz, out normal);
        }
        static bool NormalFromEdges(double ux, double uy, double uz, double vx, double vy, double vz, out Vector3 normal)
        {
            double x = uy * vz - uz * vy, y = uz * vx - ux * vz, z = ux * vy - uy * vx;
            double scale = Math.Max(Math.Abs(x), Math.Max(Math.Abs(y), Math.Abs(z)));
            normal = scale > 0 ? new Vector3((float)(x / scale), (float)(y / scale), (float)(z / scale)) : Vector3.zero;
            return scale > 0;
        }
        internal static bool AffineArea(Matrix4x4 frame, Vector3 a, Vector3 b, Vector3 c, out Vector3 normal)
        {
            // Transform local EDGE differences in double, never rounded translated
            // point positions. A nonsingular affine frame cannot erase a valid face.
            double ux = (double)b.x - a.x, uy = (double)b.y - a.y, uz = (double)b.z - a.z;
            double vx = (double)c.x - a.x, vy = (double)c.y - a.y, vz = (double)c.z - a.z;
            double U(int row) => frame[row, 0] * ux + frame[row, 1] * uy + frame[row, 2] * uz;
            double V(int row) => frame[row, 0] * vx + frame[row, 1] * vy + frame[row, 2] * vz;
            return NormalFromEdges(U(0), U(1), U(2), V(0), V(1), V(2), out normal);
        }
        internal static void ProtectBoundary(Triangle[] faces, int[] geometry, bool[] protect, Vector3[] points)
        {
            var edges = new ulong[checked(faces.Length * 3)]; int count = 0;
            foreach (var t in faces)
            {
                if (!Area(points[t.A], points[t.B], points[t.C], out _)) continue;
                int a = geometry[t.A], b = geometry[t.B], c = geometry[t.C];
                edges[count++] = Edge(a, b); edges[count++] = Edge(b, c); edges[count++] = Edge(c, a);
            }
            Array.Sort(edges, 0, count);
            for (int i = 0; i < count;)
            {
                int end = i + 1; while (end < count && edges[end] == edges[i]) end++;
                // Non-manifold edges are also immutable. Materials are certified independently,
                // so a seam between different submeshes remains exact on both sides.
                if (end - i != 2) { protect[(int)(edges[i] >> 32)] = true; protect[(int)(uint)edges[i]] = true; }
                i = end;
            }
        }

        public static Result Bake(Mesh mesh, Matrix4x4 localToMap, Options options)
        {
            Need(options != null && Finite(options.MaximumMapDeviation) && options.MaximumMapDeviation > 0
                && Finite(options.MinimumFacingCosine) && options.MinimumFacingCosine > 0 && options.MinimumFacingCosine <= 1
                && options.MaximumRepairPasses >= 1 && options.MaximumRepairPasses <= 64 && options.MaximumOutputRawBytes > 0,
                "explicit finite geometric tolerances, repair bound and raw byte cap are required");
            Need(!options.VisualTrialMergeNearbyComponents || options.VisualTrialNormalUv0Deviation, "cross-component visual trial must explicitly declare nonexact visual attributes");
            using var source = new Source(mesh, localToMap); var representatives = new int[source.Points.Length];
            var cells = new Dictionary<Cell, List<int>>(); double cellSide = options.MaximumMapDeviation / Math.Sqrt(3d);
            for (int i = 0; i < representatives.Length; i++)
            {
                representatives[i] = i; if (source.Protected[source.Geometry[i]]) continue;
                var cell = new Cell(source.MapPoints[i], cellSide, source.RecordHash(i, options.VisualTrialNormalUv0Deviation), options.VisualTrialMergeNearbyComponents ? 0 : source.Components[source.Geometry[i]]);
                if (!cells.TryGetValue(cell, out var candidates)) cells.Add(cell, candidates = new List<int>());
                int representative = -1;
                foreach (int candidate in candidates)
                    if (source.SameRecord(i, candidate, options.VisualTrialNormalUv0Deviation) && AffineDistanceUpper(source.Frame, source.Points[i], source.Points[candidate]) <= options.MaximumMapDeviation)
                    { representative = candidate; break; }
                if (representative < 0) candidates.Add(i); else representatives[i] = representative;
            }
            cells.Clear();
            int repairs = 0, passes = 0;
            for (; passes < options.MaximumRepairPasses; passes++)
            {
                var restore = FindUnsafeMappings(source, representatives, options.MinimumFacingCosine);
                if (restore.Count == 0) break;
                foreach (int vertex in restore) if (representatives[vertex] != vertex) { representatives[vertex] = vertex; repairs++; }
            }
            // A pathological thin/malformed source is retained exactly instead of allowing a
            // heuristic to escape its proof. This cannot satisfy a separate byte-budget gate.
            if (FindUnsafeMappings(source, representatives, options.MinimumFacingCosine).Count != 0)
                for (int i = 0; i < representatives.Length; i++) { if (representatives[i] != i) repairs++; representatives[i] = i; }
            var result = Write(source, representatives);
            try
            {
                result.Certificate = Verify(source, localToMap, options, result);
                result.Certificate.RepairedVertices = repairs; result.Certificate.RepairPasses = passes;
                Need(result.Certificate.OutputRawBytes <= options.MaximumOutputRawBytes, "certified candidate exceeds its explicit raw byte cap");
                return result;
            }
            catch { result.Dispose(); throw; }
        }

        static HashSet<int> FindUnsafeMappings(Source source, int[] map, float facing)
        {
            var restore = new HashSet<int>();
            // UV/normal seams use separate vertex records at the same position.
            // Their attribute-specific clusters must not pull that one geometric
            // vertex apart. Later face repairs can also break this agreement, so
            // reconsider it on every repair pass.
            var destination = Enumerable.Repeat(-1, source.GeometryCount).ToArray();
            var split = new bool[source.GeometryCount];
            void Observe(int vertex)
            {
                int origin = source.Geometry[vertex], target = source.Geometry[map[vertex]];
                if (destination[origin] < 0) destination[origin] = target;
                else if (destination[origin] != target) split[origin] = true;
            }
            foreach (var faces in source.Faces) foreach (var triangle in faces)
                if (Area(source.Points[triangle.A], source.Points[triangle.B], source.Points[triangle.C], out _))
                { Observe(triangle.A); Observe(triangle.B); Observe(triangle.C); }
            for (int vertex = 0; vertex < map.Length; vertex++)
                if (split[source.Geometry[vertex]]) restore.Add(vertex);
            foreach (var faces in source.Faces)
            {
                var edges = new HashSet<ulong>(EdgeEquality); var occupied = new HashSet<int>();
                foreach (var t in faces)
                {
                    if (!Area(source.Points[t.A], source.Points[t.B], source.Points[t.C], out _)) continue;
                    int a = map[t.A], b = map[t.B], c = map[t.C];
                    if (!Area(source.Points[a], source.Points[b], source.Points[c], out _)) continue;
                    int ga = source.Geometry[a], gb = source.Geometry[b], gc = source.Geometry[c];
                    edges.Add(Edge(ga, gb)); edges.Add(Edge(gb, gc)); edges.Add(Edge(gc, ga));
                    occupied.Add(ga); occupied.Add(gb); occupied.Add(gc);
                }
                foreach (var t in faces)
                {
                    if (!Area(source.Points[t.A], source.Points[t.B], source.Points[t.C], out _)) continue;
                    int a = map[t.A], b = map[t.B], c = map[t.C]; bool safe;
                    if (Area(source.Points[a], source.Points[b], source.Points[c], out _))
                    {
                        bool beforeValid = AffineArea(source.Frame, source.Points[t.A], source.Points[t.B], source.Points[t.C], out var before);
                        bool afterValid = AffineArea(source.Frame, source.Points[a], source.Points[b], source.Points[c], out var after);
                        safe = beforeValid && afterValid && Vector3.Dot(before.normalized, after.normalized) >= facing;
                    }
                    else
                    {
                        int ga = source.Geometry[a], gb = source.Geometry[b], gc = source.Geometry[c];
                        safe = ga == gb && gb == gc ? occupied.Contains(ga)
                            : (ga == gb ? edges.Contains(Edge(ga, gc)) : gb == gc ? edges.Contains(Edge(ga, gb))
                                : ga == gc && edges.Contains(Edge(ga, gb)));
                    }
                    if (!safe) { restore.Add(t.A); restore.Add(t.B); restore.Add(t.C); }
                }
            }
            return restore;
        }
        static Result Write(Source source, int[] map)
        {
            var original = new List<int>(); var remap = new Dictionary<int, int>(); var submeshes = new List<int[]>();
            int Vertex(int sourceIndex)
            {
                if (!remap.TryGetValue(sourceIndex, out int target))
                { target = original.Count; remap.Add(sourceIndex, target); original.Add(sourceIndex); }
                return target;
            }
            foreach (var faces in source.Faces)
            {
                var indices = new List<int>(); var distinct = new HashSet<Face>();
                foreach (var t in faces)
                {
                    if (!Area(source.Points[t.A], source.Points[t.B], source.Points[t.C], out _)) continue;
                    int a = map[t.A], b = map[t.B], c = map[t.C];
                    if (!Area(source.Points[a], source.Points[b], source.Points[c], out _) || !distinct.Add(new Face(a, b, c))) continue;
                    indices.Add(Vertex(a)); indices.Add(Vertex(b)); indices.Add(Vertex(c));
                }
                submeshes.Add(indices.ToArray());
            }
            if (original.Count == 0)
            {
                // Clipping authored surfaces at sector boundaries can leave only
                // zero-area triangles. Preserve that source byte-for-byte; never
                // use this path to excuse loss of a nondegenerate source face.
                Need(source.Faces.All(faces => faces.All(t => !Area(source.Points[t.A], source.Points[t.B], source.Points[t.C], out _))),
                    "candidate has no rendered surface");
                var exact = UnityEngine.Object.Instantiate(source.Mesh);
                exact.name = source.Mesh.name;
                return new Result { Mesh = exact, SourceVertexForOutput = Enumerable.Range(0, source.Points.Length).ToArray(),
                    RepresentativeForSource = Enumerable.Range(0, source.Points.Length).ToArray() };
            }
            var mesh = new Mesh { name = source.Mesh.name + "_CertifiedFar", indexFormat = original.Count <= ushort.MaxValue ? IndexFormat.UInt16 : IndexFormat.UInt32 };
            try
            {
                mesh.SetVertexBufferParams(original.Count, source.Attributes);
                for (int stream = 0; stream < source.Strides.Length; stream++)
                {
                    int stride = source.Strides[stream]; Need(mesh.GetVertexBufferStride(stream) == stride, "output stream packing changed");
                    var bytes = new byte[checked(stride * original.Count)];
                    for (int i = 0; i < original.Count; i++) Buffer.BlockCopy(source.Streams[stream], original[i] * stride, bytes, i * stride, stride);
                    mesh.SetVertexBufferData(bytes, 0, 0, bytes.Length, stream, MeshUpdateFlags.DontRecalculateBounds | MeshUpdateFlags.DontValidateIndices);
                }
                mesh.subMeshCount = submeshes.Count;
                for (int s = 0; s < submeshes.Count; s++) mesh.SetIndices(submeshes[s], MeshTopology.Triangles, s, false);
                mesh.bounds = source.Mesh.bounds;
                return new Result { Mesh = mesh, SourceVertexForOutput = original.ToArray(), RepresentativeForSource = map };
            }
            catch { UnityEngine.Object.DestroyImmediate(mesh); throw; }
        }
        /// <summary>Conservative Euclidean displacement projection bound for a perspective camera.
        /// NearestDepth is a lower bound for BOTH surfaces, Radius is an upper bound on xy camera-space
        /// radius for BOTH. This handles authored nonuniform TRS through the supplied canonical-map certificate.
        /// The caller must convert map units into the same camera units; omitted/invalid contracts throw.</summary>
        public static float MaximumProjectedPixels(float displacement, float nearestDepth, float radius,
            float verticalFieldOfViewDegrees, int viewportHeight)
        {
            Need(Finite(displacement) && displacement >= 0 && Finite(nearestDepth) && nearestDepth > 0
                && Finite(radius) && radius >= 0 && Finite(verticalFieldOfViewDegrees)
                && verticalFieldOfViewDegrees > 0 && verticalFieldOfViewDegrees < 179 && viewportHeight > 0,
                "an actual perspective camera/viewport/depth/radius contract is required");
            double focal = viewportHeight * .5d / Math.Tan(verticalFieldOfViewDegrees * Math.PI / 360d);
            // |x/z - x'/z'| <= e/zmin + R*e/zmin^2 in each projected axis.
            double bound = Math.Sqrt(2d) * focal * displacement * (1d / nearestDepth + radius / (nearestDepth * (double)nearestDepth));
            Need(bound <= float.MaxValue, "unbounded projected error"); return UpperFloat(bound);
        }
    }
}
#endif
