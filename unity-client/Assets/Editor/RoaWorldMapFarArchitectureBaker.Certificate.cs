#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace RealmOfAshes.EditorTools
{
    public static partial class RoaWorldMapFarArchitectureBaker
    {
        static JObject FacingWitness(Source source, Matrix4x4 frame, int submesh, int triangleIndex,
            Triangle triangle, int a, int b, int c, bool beforeValid, bool afterValid, Vector3 before, Vector3 after, float cosine, float required)
        {
            JArray Vector(Vector3 value) => new JArray(value.x, value.y, value.z);
            JArray Points(int x, int y, int z, bool rounded) => new JArray(Vector(rounded ? source.MapPoints[x] : source.Points[x]),
                Vector(rounded ? source.MapPoints[y] : source.Points[y]), Vector(rounded ? source.MapPoints[z] : source.Points[z]));
            bool legacyBefore = Area(source.MapPoints[triangle.A], source.MapPoints[triangle.B], source.MapPoints[triangle.C], out var legacyBeforeNormal);
            bool legacyAfter = Area(source.MapPoints[a], source.MapPoints[b], source.MapPoints[c], out var legacyAfterNormal);
            return new JObject { ["schema"] = "roa.actualFarFacingWitness.v1", ["sourceName"] = source.Mesh.name,
                ["sourceAssetPath"] = AssetDatabase.GetAssetPath(source.Mesh), ["sourceGeometryFingerprint"] = source.Fingerprint,
                ["submesh"] = submesh, ["sourceTriangleIndex"] = triangleIndex,
                ["sourceVertexIndices"] = new JArray(triangle.A, triangle.B, triangle.C), ["representativeVertexIndices"] = new JArray(a, b, c),
                ["identityMapping"] = triangle.A == a && triangle.B == b && triangle.C == c,
                ["localSourceVertices"] = Points(triangle.A, triangle.B, triangle.C, false), ["localRepresentativeVertices"] = Points(a, b, c, false),
                ["roundedMapSourceVertices"] = Points(triangle.A, triangle.B, triangle.C, true), ["roundedMapRepresentativeVertices"] = Points(a, b, c, true),
                ["sourceToMapColumnMajorFloatValues"] = new JArray(Enumerable.Range(0, 16).Select(i => frame[i])),
                ["sourceToMapColumnMajorFloatBits"] = new JArray(Enumerable.Range(0, 16).Select(i => BitConverter.SingleToInt32Bits(frame[i]))),
                ["affineSourceNormalValid"] = beforeValid, ["affineRepresentativeNormalValid"] = afterValid,
                ["affineSourceNormal"] = Vector(before), ["affineRepresentativeNormal"] = Vector(after),
                ["facingCosine"] = cosine, ["requiredMinimumCosine"] = required,
                ["legacyRoundedSourceNormalValid"] = legacyBefore, ["legacyRoundedRepresentativeNormalValid"] = legacyAfter,
                ["legacyRoundedFacingCosine"] = Vector3.Dot(legacyBeforeNormal.normalized, legacyAfterNormal.normalized),
                ["affineCornerDisplacementUpperBounds"] = new JArray(AffineDistanceUpper(frame, source.Points[triangle.A], source.Points[a]),
                    AffineDistanceUpper(frame, source.Points[triangle.B], source.Points[b]), AffineDistanceUpper(frame, source.Points[triangle.C], source.Points[c])),
                ["protectedSourceCorners"] = new JArray(source.Protected[source.Geometry[triangle.A]], source.Protected[source.Geometry[triangle.B]], source.Protected[source.Geometry[triangle.C]]),
                ["gpuRasterizationVerified"] = false };
        }
        internal sealed class Disjoint
        {
            readonly int[] _parents; readonly byte[] _ranks;
            public Disjoint(int count) { _parents = new int[count]; _ranks = new byte[count]; for (int i = 0; i < count; i++) _parents[i] = i; }
            public int Root(int node)
            {
                int root = node; while (_parents[root] != root) root = _parents[root];
                while (_parents[node] != node) { int next = _parents[node]; _parents[node] = root; node = next; } return root;
            }
            public void Join(int a, int b)
            {
                a = Root(a); b = Root(b); if (a == b) return;
                if (_ranks[a] < _ranks[b]) _parents[a] = b;
                else { _parents[b] = a; if (_ranks[a] == _ranks[b]) _ranks[a]++; }
            }
        }

        /// <summary>Re-read a candidate Mesh independently of the constructor output buffers.
        /// The provenance arrays are checked against real expanded bytes and real triangle topology.
        /// Changing an array, a candidate index, an attribute byte or a protected edge invalidates this proof.</summary>
        public static Report Verify(Mesh source, Matrix4x4 localToMap, Options options, Result candidate)
        {
            using var input = new Source(source, localToMap); return Verify(input, localToMap, options, candidate);
        }
        static void MeasureVisualAttributes(Source input, int a, int b, ref float angle, ref float uvDistance)
        {
            foreach (var attribute in input.Attributes)
            {
                if (attribute.format != UnityEngine.Rendering.VertexAttributeFormat.Float32) continue;
                if (attribute.attribute == UnityEngine.Rendering.VertexAttribute.Normal && attribute.dimension == 3)
                {
                    var x = new Vector3(input.AttributeFloat(a, attribute.attribute, 0), input.AttributeFloat(a, attribute.attribute, 1), input.AttributeFloat(a, attribute.attribute, 2));
                    var y = new Vector3(input.AttributeFloat(b, attribute.attribute, 0), input.AttributeFloat(b, attribute.attribute, 1), input.AttributeFloat(b, attribute.attribute, 2));
                    Need(Finite(x.x) && Finite(x.y) && Finite(x.z) && Finite(y.x) && Finite(y.y) && Finite(y.z), "nonfinite visual-trial normal");
                    angle = Mathf.Max(angle, x.sqrMagnitude == 0 || y.sqrMagnitude == 0 ? (x == y ? 0 : 180) : Vector3.Angle(x, y));
                }
                if (attribute.attribute == UnityEngine.Rendering.VertexAttribute.TexCoord0 && attribute.dimension == 2)
                {
                    double x = (double)input.AttributeFloat(a, attribute.attribute, 0) - input.AttributeFloat(b, attribute.attribute, 0);
                    double y = (double)input.AttributeFloat(a, attribute.attribute, 1) - input.AttributeFloat(b, attribute.attribute, 1);
                    uvDistance = Mathf.Max(uvDistance, UpperFloat(Math.Sqrt(x * x + y * y)));
                }
            }
        }
        static Report Verify(Source input, Matrix4x4 localToMap, Options options, Result candidate)
        {
            Need(options != null && Finite(options.MaximumMapDeviation) && options.MaximumMapDeviation > 0
                && Finite(options.MinimumFacingCosine) && options.MinimumFacingCosine > 0 && options.MinimumFacingCosine <= 1
                && options.MaximumOutputRawBytes > 0 && candidate?.Mesh != null && candidate.SourceVertexForOutput != null
                && candidate.RepresentativeForSource != null, "candidate certificate inputs missing");
            Need(!options.VisualTrialMergeNearbyComponents || options.VisualTrialNormalUv0Deviation, "cross-component visual trial must explicitly declare nonexact visual attributes");
            var mesh = candidate.Mesh; var outputOriginal = candidate.SourceVertexForOutput; var map = candidate.RepresentativeForSource;
            Need(mesh != input.Mesh && mesh.vertexCount == outputOriginal.Length && map.Length == input.Points.Length
                && mesh.subMeshCount == input.Faces.Length && input.Attributes.SequenceEqual(mesh.GetVertexAttributes())
                && mesh.vertexBufferCount == input.Streams.Length, "candidate declaration/provenance changed");
            for (int axis = 0; axis < 3; axis++)
                Need(Bits(mesh.bounds.center[axis]) == Bits(input.Mesh.bounds.center[axis])
                    && Bits(mesh.bounds.extents[axis]) == Bits(input.Mesh.bounds.extents[axis]), "candidate conservative source bounds changed");
            var actualPoints = new Vector3[outputOriginal.Length]; long outputRaw = 0;
            using (var lease = MeshUtility.AcquireReadOnlyMeshData(mesh))
            {
                var data = lease[0];
                for (int stream = 0; stream < input.Streams.Length; stream++)
                {
                    int stride = input.Strides[stream]; Need(mesh.GetVertexBufferStride(stream) == stride, "candidate stream stride differs");
                    foreach (var attribute in input.Attributes.Where(value => value.stream == stream))
                        Need(mesh.GetVertexAttributeOffset(attribute.attribute) == input.Mesh.GetVertexAttributeOffset(attribute.attribute), "candidate attribute offset differs");
                    var bytes = data.GetVertexData<byte>(stream); outputRaw += bytes.Length;
                    Need(bytes.Length == checked(outputOriginal.Length * stride), "candidate record extent differs");
                    for (int i = 0; i < outputOriginal.Length; i++)
                    {
                        int sourceVertex = outputOriginal[i]; Need((uint)sourceVertex < (uint)input.Points.Length, "foreign candidate vertex provenance");
                        for (int k = 0; k < stride; k++)
                            Need(bytes[i * stride + k] == input.Streams[stream][sourceVertex * stride + k], "candidate expanded original vertex record differs");
                        actualPoints[i] = input.Points[sourceVertex];
                    }
                }
                outputRaw += data.GetIndexData<byte>().Length;
            }
            if (input.Faces.All(faces => faces.All(t => !Area(input.Points[t.A], input.Points[t.B], input.Points[t.C], out _))))
            {
                Need(outputOriginal.SequenceEqual(Enumerable.Range(0, input.Points.Length))
                    && map.SequenceEqual(Enumerable.Range(0, input.Points.Length))
                    && RoaWorldMapWebGlSceneBudget.ExactGeometryFingerprint(mesh) == input.Fingerprint
                    && outputRaw == input.RawBytes, "degenerate source must retain its exact records, indices and provenance");
                Need(outputRaw <= options.MaximumOutputRawBytes, "candidate exceeds the explicit raw byte cap");
                Need(input.Fingerprint == RoaWorldMapWebGlSceneBudget.ExactGeometryFingerprint(input.Mesh), "source Mesh changed during far derivation");
                return new Report { SourceName = input.Mesh.name, SourceVertices = input.Points.Length, OutputVertices = mesh.vertexCount,
                    SubMeshes = input.Faces.Length, SourceRawBytes = input.RawBytes, OutputRawBytes = outputRaw,
                    RequestedMapDeviation = options.MaximumMapDeviation, MinimumFacingCosine = 1,
                    DegenerateSourceRetainedExactly = true, ExactNonPositionRecords = true, ExactProtectedBoundaries = true,
                    CompleteSurfaceCertificate = true, ComponentIdentityPreserved = true, CoincidentSourceVerticesPreserved = true,
                    BidirectionalContinuousDistanceCertified = true, SourceUnchanged = true,
                    Limitation = "Source has no nondegenerate triangle; entire original mesh retained exactly. No rendering or runtime acceptance." };
            }
            float maxDeviation = 0, minFacing = 1, maxNormalAngle = 0, maxUvDistance = 0; int changedMappings = 0; int inputTriangles = 0, outputTriangles = 0, segmentCount = 0, pointCount = 0;
            JObject firstRoundedFrameWitness = null;
            int sourceComponents = 0, coveredComponents = 0, outputComponents = 0;
            var used = new bool[input.Points.Length];
            var geometricDestinations = Enumerable.Repeat(-1, input.GeometryCount).ToArray();
            foreach (var faces in input.Faces) foreach (var triangle in faces)
                if (Area(input.Points[triangle.A], input.Points[triangle.B], input.Points[triangle.C], out _))
                { used[triangle.A] = true; used[triangle.B] = true; used[triangle.C] = true; }
            for (int i = 0; i < map.Length; i++)
            {
                Need((uint)map[i] < (uint)input.Points.Length, "foreign cluster representative");
                Need(input.SameRecord(i, map[i], options.VisualTrialNormalUv0Deviation), "source-to-representative non-position attribute differs");
                if (!input.SameRecord(i, map[i])) changedMappings++;
                if (options.VisualTrialNormalUv0Deviation) MeasureVisualAttributes(input, i, map[i], ref maxNormalAngle, ref maxUvDistance);
                if (!options.VisualTrialMergeNearbyComponents)
                    Need(input.Components[input.Geometry[i]] == input.Components[input.Geometry[map[i]]], "cluster joined disconnected source components");
                if (input.Protected[input.Geometry[i]])
                    Need(input.Geometry[i] == input.Geometry[map[i]] && input.SameRecord(i, map[i]), "protected open/non-manifold/material boundary moved");
                if (!used[i]) continue;
                int originGeometry = input.Geometry[i], targetGeometry = input.Geometry[map[i]];
                if (geometricDestinations[originGeometry] < 0) geometricDestinations[originGeometry] = targetGeometry;
                else Need(geometricDestinations[originGeometry] == targetGeometry, "candidate split a coincident source vertex");
                float distance = AffineDistanceUpper(localToMap, input.Points[i], input.Points[map[i]]);
                Need(Finite(distance) && distance <= options.MaximumMapDeviation, "continuous surface displacement exceeds requested bound");
                maxDeviation = Mathf.Max(maxDeviation, distance);
            }
            for (int sub = 0; sub < input.Faces.Length; sub++)
            {
                var descriptor = mesh.GetSubMesh(sub); Need(descriptor.topology == MeshTopology.Triangles, "candidate primitive topology changed");
                var actual = mesh.GetIndices(sub, true); Need(actual.Length % 3 == 0, "malformed candidate triangles");
                var actualFaces = new HashSet<Face>(); var actualEdges = new HashSet<ulong>(EdgeEquality); var occupied = new HashSet<int>();
                var outputConnected = new Disjoint(input.GeometryCount);
                var outputUsed = new HashSet<int>();
                var connected = new Disjoint(input.GeometryCount); var sourceRoots = new HashSet<int>(); var covered = new HashSet<int>();
                foreach (var t in input.Faces[sub])
                    if (Area(input.Points[t.A], input.Points[t.B], input.Points[t.C], out _))
                    { connected.Join(input.Geometry[t.A], input.Geometry[t.B]); connected.Join(input.Geometry[t.B], input.Geometry[t.C]); }
                foreach (var t in input.Faces[sub])
                    if (Area(input.Points[t.A], input.Points[t.B], input.Points[t.C], out _)) sourceRoots.Add(connected.Root(input.Geometry[t.A]));
                for (int i = 0; i < actual.Length; i += 3)
                {
                    int ai = actual[i], bi = actual[i + 1], ci = actual[i + 2];
                    Need((uint)ai < (uint)actualPoints.Length && (uint)bi < (uint)actualPoints.Length
                        && (uint)ci < (uint)actualPoints.Length, "invalid candidate index");
                    Need(Area(actualPoints[ai], actualPoints[bi], actualPoints[ci], out _), "candidate contains a geometrically degenerate triangle");
                    int a = outputOriginal[ai], b = outputOriginal[bi], c = outputOriginal[ci];
                    Need(actualFaces.Add(new Face(a, b, c)), "candidate duplicates a rendered triangle");
                    int ga = input.Geometry[a], gb = input.Geometry[b], gc = input.Geometry[c];
                    actualEdges.Add(Edge(ga, gb)); actualEdges.Add(Edge(gb, gc)); actualEdges.Add(Edge(gc, ga));
                    occupied.Add(ga); occupied.Add(gb); occupied.Add(gc); outputTriangles++;
                    int root = connected.Root(ga);
                    if (!options.VisualTrialMergeNearbyComponents) Need(root == connected.Root(gb) && root == connected.Root(gc), "candidate spans disconnected source components");
                    covered.Add(root); outputConnected.Join(ga, gb); outputConnected.Join(gb, gc);
                    outputUsed.Add(ga); outputUsed.Add(gb); outputUsed.Add(gc);
                }
                var expectedFaces = new HashSet<Face>();
                for (int triangleIndex = 0; triangleIndex < input.Faces[sub].Length; triangleIndex++)
                {
                    var t = input.Faces[sub][triangleIndex];
                    if (!Area(input.Points[t.A], input.Points[t.B], input.Points[t.C], out _)) continue;
                    inputTriangles++; int a = map[t.A], b = map[t.B], c = map[t.C];
                    if (Area(input.Points[a], input.Points[b], input.Points[c], out _))
                    {
                        var face = new Face(a, b, c); expectedFaces.Add(face);
                        Need(actualFaces.Contains(face), "mapped continuous source face is absent from real candidate triangles");
                        bool beforeValid = AffineArea(localToMap, input.Points[t.A], input.Points[t.B], input.Points[t.C], out var before);
                        bool afterValid = AffineArea(localToMap, input.Points[a], input.Points[b], input.Points[c], out var after);
                        float cosine = Vector3.Dot(before.normalized, after.normalized);
                        if (!beforeValid || !afterValid || !Finite(cosine) || cosine < options.MinimumFacingCosine)
                        {
                            var failure = new InvalidOperationException("Far architecture: candidate inverted/over-rotated a mapped source face; source="
                                + input.Mesh.name + "; submesh=" + sub + "; triangle=" + triangleIndex + "; cosine=" + cosine.ToString("R"));
                            failure.Data["farFacingWitness"] = FacingWitness(input, localToMap, sub, triangleIndex, t, a, b, c,
                                beforeValid, afterValid, before, after, cosine, options.MinimumFacingCosine);
                            throw failure;
                        }
                        if (firstRoundedFrameWitness == null)
                        {
                            bool oldBeforeValid = Area(input.MapPoints[t.A], input.MapPoints[t.B], input.MapPoints[t.C], out var oldBefore);
                            bool oldAfterValid = Area(input.MapPoints[a], input.MapPoints[b], input.MapPoints[c], out var oldAfter);
                            float oldCosine = Vector3.Dot(oldBefore.normalized, oldAfter.normalized);
                            if (!oldBeforeValid || !oldAfterValid || !Finite(oldCosine) || oldCosine < options.MinimumFacingCosine)
                                firstRoundedFrameWitness = FacingWitness(input, localToMap, sub, triangleIndex, t, a, b, c,
                                    beforeValid, afterValid, before, after, cosine, options.MinimumFacingCosine);
                        }
                        minFacing = Mathf.Min(minFacing, cosine);
                    }
                    else
                    {
                        int ga = input.Geometry[a], gb = input.Geometry[b], gc = input.Geometry[c];
                        if (ga == gb && gb == gc)
                        { Need(occupied.Contains(ga), "collapsed point is absent from every surviving face"); pointCount++; }
                        else
                        {
                            // A whole mapped segment must be precisely a surviving face edge.
                            // Merely finding both endpoints somewhere in the candidate is insufficient.
                            ulong edge = ga == gb ? Edge(ga, gc) : gb == gc ? Edge(ga, gb) : Edge(ga, gb);
                            Need((ga == gb || gb == gc || ga == gc) && actualEdges.Contains(edge), "collapsed triangle segment is not wholly owned by a surviving face edge");
                            segmentCount++;
                        }
                    }
                }
                Need(actualFaces.SetEquals(expectedFaces), "candidate introduced geometry without a mapped source face");
                // Every original nondegenerate triangle above has a real candidate face, wholly-owned edge
                // or owned point. Vertex displacement bounds extend by barycentric interpolation in
                // both directions; visual-trial islands may therefore merge without losing coverage.
                if (!options.VisualTrialMergeNearbyComponents) Need(sourceRoots.SetEquals(covered), "candidate lost a connected source surface component");
                sourceComponents += sourceRoots.Count; coveredComponents += options.VisualTrialMergeNearbyComponents ? sourceRoots.Count : covered.Count;
                int actualComponentCount = outputUsed.Select(outputConnected.Root).Distinct().Count();
                if (!options.VisualTrialMergeNearbyComponents)
                    Need(actualComponentCount == sourceRoots.Count, "candidate split a connected source surface component");
                outputComponents += actualComponentCount;
            }
            Need(inputTriangles > 0 && outputTriangles > 0, "empty source/candidate surface");
            Need(outputRaw <= options.MaximumOutputRawBytes, "candidate exceeds the explicit raw byte cap");
            Need(input.Fingerprint == RoaWorldMapWebGlSceneBudget.ExactGeometryFingerprint(input.Mesh), "source Mesh changed during far derivation");
            return new Report
            {
                SourceName = input.Mesh.name, SourceVertices = input.Points.Length, OutputVertices = mesh.vertexCount,
                SourceTriangles = inputTriangles, OutputTriangles = outputTriangles, SubMeshes = input.Faces.Length,
                ProtectedGeometricVertices = input.Protected.Count(value => value), SurfaceComponents = sourceComponents, CoveredComponents = coveredComponents,
                MappedSegments = segmentCount, MappedPoints = pointCount, SourceRawBytes = input.RawBytes, OutputRawBytes = outputRaw,
                RequestedMapDeviation = options.MaximumMapDeviation, MaximumMapDeviation = maxDeviation, MinimumFacingCosine = minFacing,
                ExactNonPositionRecords = !options.VisualTrialNormalUv0Deviation, ExactProtectedBoundaries = true, CompleteSurfaceCertificate = true,
                VisualTrialNormalUv0Deviation = options.VisualTrialNormalUv0Deviation, VisualTrialMergeNearbyComponents = options.VisualTrialMergeNearbyComponents, VisualAttributesAccepted = false,
                ComponentIdentityPreserved = !options.VisualTrialMergeNearbyComponents, BidirectionalContinuousDistanceCertified = true, OutputSurfaceComponents = outputComponents,
                CoincidentSourceVerticesPreserved = true,
                ChangedNonPositionMappings = changedMappings, MaximumNormalAngleDegrees = maxNormalAngle, MaximumUv0Distance = maxUvDistance,
                Limitation = options.VisualTrialNormalUv0Deviation ? "Continuous bidirectional distance and exact boundary certificate only; interior NORMAL/UV0 mapping and component identity are NOT exact or visually accepted. Retained vertex records and materials are unchanged. Real critic renders at100% resolution required." : new Report().Limitation,
                SourceUnchanged = true, ReductionAchieved = outputRaw < input.RawBytes,
                FirstRoundedFrameWitnessJson = firstRoundedFrameWitness?.ToString(Newtonsoft.Json.Formatting.None)
            };
        }
    }
}
#endif
