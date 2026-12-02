#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Kromka;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using UnityEngine.Profiling;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Actual geometry verification, including deliberate corruptions. It does not
    /// publish production assets, strip the base scene, or claim visual acceptance.</summary>
    public static class RoaWorldMapFarArchitectureProbe
    {
        static Job _job;
        public static bool IsRunning => _job != null;
        public static bool LastSucceeded { get; private set; }
        public static string CurrentReportPath { get; private set; }
        static void Need(bool value, string message) { if (!value) throw new InvalidOperationException("Far geometry proof: " + message); }
        static void Rejected(Action action, string reason)
        {
            bool rejected = false; try { action(); } catch (InvalidOperationException) { rejected = true; }
            Need(rejected, "corrupted candidate was accepted: " + reason);
        }
        static string RejectedAt(Action action, string expected)
        {
            string message = null; try { action(); } catch (InvalidOperationException error) { message = error.Message; }
            Need(message != null && message.Contains(expected), "expected rejection at '" + expected + "', got: " + message);
            return message;
        }
        static RoaWorldMapFarArchitectureBaker.Options Options(float tolerance) => new RoaWorldMapFarArchitectureBaker.Options
        { MaximumMapDeviation = tolerance, MaximumOutputRawBytes = 64L * 1024 * 1024 };
        static JObject StructuredEdges()
        {
            const int vertices = 65536; var offsets = new[] { 1, 17, 256 };
            var exact = new HashSet<ulong>(RoaWorldMapFarArchitectureBaker.EdgeEquality);
            var mixedHashes = new Dictionary<int, int>(); var defaultHashes = new Dictionary<int, int>();
            int defaultMaximum = 0, mixedMaximum = 0;
            foreach (int offset in offsets) for (int a = 0; a < vertices; a++)
            {
                // Deliberately structured source IDs, not random test values.
                ulong edge = ((ulong)(uint)a << 32) | (uint)(a + offset);
                Need(exact.Add(edge), "structured edge oracle accidentally repeated a distinct edge");
                int oldHash = edge.GetHashCode(), newHash = RoaWorldMapFarArchitectureBaker.EdgeEquality.GetHashCode(edge);
                defaultHashes.TryGetValue(oldHash, out int oldCount); defaultHashes[oldHash] = ++oldCount;
                mixedHashes.TryGetValue(newHash, out int newCount); mixedHashes[newHash] = ++newCount;
                defaultMaximum = Math.Max(defaultMaximum, oldCount); mixedMaximum = Math.Max(mixedMaximum, newCount);
            }
            Need(exact.Count == vertices * offsets.Length && defaultMaximum >= 16384 && mixedMaximum <= 16,
                "packed adjacent-ID edge hash distribution regressed");
            foreach (int offset in offsets) for (int a = 0; a < vertices; a += 127)
            {
                ulong edge = ((ulong)(uint)a << 32) | (uint)(a + offset);
                Need(exact.Contains(edge) && !exact.Add(edge)
                    && RoaWorldMapFarArchitectureBaker.EdgeEquality.Equals(edge, edge)
                    && !RoaWorldMapFarArchitectureBaker.EdgeEquality.Equals(edge, edge ^ (1UL << 63)),
                    "mixed hash changed exact edge equality or membership");
            }
            return new JObject { ["case"] = "structured-packed-edge-equality-and-collision-regression", ["edges"] = exact.Count,
                ["defaultDistinctHashes"] = defaultHashes.Count, ["defaultMaximumSameHashMultiplicity"] = defaultMaximum,
                ["mixedDistinctHashes"] = mixedHashes.Count, ["mixedMaximumSameHashMultiplicity"] = mixedMaximum,
                ["exactEqualityAndMembership"] = true, ["timingAcceptanceGate"] = false };
        }

        [MenuItem("Realm of Ashes/Prepared architecture/Check certified far geometry (synthetic only)")]
        public static void RunSynthetic() => Begin(false);
        [MenuItem("Realm of Ashes/Prepared architecture/Check certified far geometry (actual two-heavy)")]
        public static void RunTwoHeavy() => Begin(true);
        // Focused batch regression against a pinned authored source. Generates only
        // transient meshes; the original scene and source asset are never saved.
        public static void RunTopologyRegression()
        {
            string folder = "Logs/game-quality-goal/far-topology-native-" + Guid.NewGuid().ToString("N");
            Directory.CreateDirectory(folder);
            string Hash(string path)
            {
                using var algorithm = System.Security.Cryptography.SHA256.Create(); using var stream = File.OpenRead(path);
                return BitConverter.ToString(algorithm.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
            }
            var report = new JObject { ["status"] = "FAIL", ["visualAccepted"] = false, ["webglVerified"] = false };
            Exception failure = null;
            try
            {
                Need(Application.isBatchMode && !EditorApplication.isPlayingOrWillChangePlaymode && !BuildPipeline.isBuildingPlayer,
                    "idle owned batch required");
                string inputPath = Environment.GetEnvironmentVariable("ROA_FAR_TOPOLOGY_INPUT");
                string expectedHash = Environment.GetEnvironmentVariable("ROA_FAR_TOPOLOGY_INPUT_SHA256");
                Need(!string.IsNullOrEmpty(inputPath) && Hash(inputPath) == expectedHash, "topology input changed");
                var input = JObject.Parse(File.ReadAllText(inputPath)); report["inputSHA256"] = expectedHash;
                string path = input.Value<string>("sourcePath");
                Need(Hash(path) == input.Value<string>("sourceSHA256") && Hash(path + ".meta") == input.Value<string>("sourceMetaSHA256"),
                    "topology source changed before probe");
                var source = AssetDatabase.LoadAllAssetsAtPath(path).OfType<Mesh>().Single(mesh =>
                    AssetDatabase.TryGetGUIDAndLocalFileIdentifier(mesh, out string guid, out long localId)
                    && guid == input.Value<string>("sourceGuid") && localId.ToString(CultureInfo.InvariantCulture) == input.Value<string>("sourceLocalId"));
                Need(!EditorUtility.IsDirty(source), "topology source dirty");
                string fingerprint = RoaWorldMapWebGlSceneBudget.ExactGeometryFingerprint(source);
                Need(fingerprint == input.Value<string>("sourceFingerprint"), "topology native source differs");
                var frame = new Matrix4x4(); var bits = (JArray)input["frameBits"]; Need(bits.Count == 16, "frame arity");
                for (int i = 0; i < 16; i++) frame[i] = BitConverter.Int32BitsToSingle(bits[i].Value<int>());
                report["syntheticCases"] = Synthetic();
                if (input["reportSlices"] is JArray reportSlices)
                {
                    var seen = new HashSet<string>(StringComparer.Ordinal);
                    foreach (var slice in reportSlices)
                    {
                        string reportPath = slice.Value<string>("path");
                        Need(Hash(reportPath) == slice.Value<string>("sha256"), "selected native report changed");
                        var nativeReport = JObject.Parse(File.ReadAllText(reportPath));
                        Need(nativeReport.Value<string>("status") == "DERIVED_EXPLICIT_FULL_INVENTORY_BATCH_GEOMETRY_AND_FAR_IMAGES_NOT_VISUALLY_ADMITTED"
                            && nativeReport.Value<bool>("cleanupVerified"), "selected native report not complete");
                        foreach (var row in RoaWorldMapPreparedArchitectureAuthoring.SelectFarReportRows(nativeReport, slice))
                        {
                            RoaWorldMapPreparedArchitectureAuthoring.ValidateFarContinuityCertificate(row);
                            Need(seen.Add(row.Value<string>("key")), "selected native reports repeat a source");
                        }
                    }
                    Need(seen.SetEquals(((JArray)input["expectedReportKeys"]).Values<string>()), "selected native report coverage differs");
                    report["selectedNativeReportSourceCount"] = seen.Count;
                    report["selectedNativeReportSlicesVerified"] = true;
                }
                var options = Options(input.Value<float>("maximumMapDeviation"));
                options.MinimumFacingCosine = input.Value<float>("minimumFacingCosine");
                using (var result = RoaWorldMapFarArchitectureBaker.Bake(source, frame, options))
                {
                    var verified = RoaWorldMapFarArchitectureBaker.Verify(source, frame, options, result);
                    Need(verified.SurfaceComponents == input.Value<int>("expectedSourceComponents")
                        && verified.OutputSurfaceComponents == verified.SurfaceComponents && verified.CoveredComponents == verified.SurfaceComponents,
                        "actual source topology differs");
                    report["certificate"] = JObject.FromObject(verified); report["actualSourceTopologyPreserved"] = true;
                }
                Need(!EditorUtility.IsDirty(source) && RoaWorldMapWebGlSceneBudget.ExactGeometryFingerprint(source) == fingerprint
                    && Hash(path) == input.Value<string>("sourceSHA256") && Hash(path + ".meta") == input.Value<string>("sourceMetaSHA256"),
                    "original topology source changed");
                report["sourceUnchanged"] = true; report["cleanupVerified"] = true;
            }
            catch (Exception error) { failure = error; }
            report["error"] = failure?.ToString(); report["status"] = failure == null ? "PASS_FAR_TOPOLOGY_REGRESSION" : "FAIL";
            File.WriteAllText(folder + "/report.json", report.ToString()); EditorApplication.Exit(failure == null ? 0 : 1);
        }
        static void Begin(bool source)
        {
            Need(_job == null && !EditorApplication.isCompiling && !EditorApplication.isUpdating
                && !EditorApplication.isPlayingOrWillChangePlaymode && !BuildPipeline.isBuildingPlayer,
                "idle main Editor/Edit mode required");
            LastSucceeded = false; _job = new Job(source); CurrentReportPath = _job.Path;
            EditorApplication.update += Tick; AssemblyReloadEvents.beforeAssemblyReload += Abort;
            EditorApplication.quitting += Abort;
        }
        static void Tick()
        {
            var job = _job; if (job == null) return;
            try { if (!job.Step()) Finish(null); }
            catch (Exception error) { Finish(error); Debug.LogException(error); }
        }
        static void Abort() => Finish(new OperationCanceledException("Far geometry proof interrupted by Editor state change."));
        static void Finish(Exception error)
        {
            var job = _job; if (job == null) return; _job = null;
            EditorApplication.update -= Tick; AssemblyReloadEvents.beforeAssemblyReload -= Abort; EditorApplication.quitting -= Abort;
            try { job.Dispose(); } catch (Exception cleanup) { error = error == null ? cleanup : new AggregateException(error, cleanup); }
            job.Finish(error); LastSucceeded = error == null;
            if (error == null) Debug.Log("[FAR GEOMETRY PROOF] Scoped PASS: " + job.Path + "; production197/far budgets/renders remain unverified.");
        }

        static Mesh Grid(int size, bool seam = false)
        {
            var mesh = new Mesh { name = seam ? "FarOracleExactUvGrid" : "FarOracleOpenWaterGrid" };
            var positions = new Vector3[size * size]; var normals = new Vector3[positions.Length]; var uv = new Vector2[positions.Length];
            for (int z = 0; z < size; z++) for (int x = 0; x < size; x++)
            { int i = z * size + x; positions[i] = new Vector3(x * .0625f, 0, z * .0625f); normals[i] = Vector3.up; uv[i] = seam ? new Vector2(x * .03125f, z * .03125f) : Vector2.zero; }
            var triangles = new int[(size - 1) * (size - 1) * 6]; int offset = 0;
            for (int z = 0; z < size - 1; z++) for (int x = 0; x < size - 1; x++)
            {
                int a = z * size + x, b = a + 1, c = a + size, d = c + 1;
                triangles[offset++] = a; triangles[offset++] = c; triangles[offset++] = b;
                triangles[offset++] = b; triangles[offset++] = c; triangles[offset++] = d;
            }
            mesh.vertices = positions; mesh.normals = normals; mesh.uv = uv; mesh.triangles = triangles; mesh.RecalculateBounds(); return mesh;
        }
        static Mesh Islands()
        {
            var mesh = new Mesh { name = "FarOracleDisconnectedSmallSolids" };
            var points = new List<Vector3>(); var triangles = new List<int>();
            // A large tolerance must never erase or join the two closed components.
            foreach (float shift in new[] { 0f, .03125f })
            {
                int b = points.Count;
                points.AddRange(new[] { new Vector3(shift, 0, 0), new Vector3(shift + .015625f, 0, 0),
                    new Vector3(shift, .015625f, 0), new Vector3(shift, 0, .015625f) });
                triangles.AddRange(new[] { b, b + 2, b + 1, b, b + 1, b + 3, b, b + 3, b + 2, b + 1, b + 2, b + 3 });
            }
            mesh.vertices = points.ToArray(); mesh.normals = Enumerable.Repeat(Vector3.up, points.Count).ToArray();
            mesh.triangles = triangles.ToArray(); mesh.RecalculateBounds(); return mesh;
        }
        static Mesh OrphanSegment()
        {
            // Two surviving closed tetrahedra share only vertices A/B with a closed
            // prism. Collapsing the prism to AB leaves both endpoints rendered, but
            // no surviving face owns segment AB. Every original geometric edge has
            // two incident faces, so an earlier boundary check cannot mask this test.
            var mesh = new Mesh { name = "FarOracleEndpointsPresentWholeSegmentAbsent" };
            mesh.vertices = new[] { Vector3.zero, new Vector3(-.25f, 0, 0), new Vector3(0, -.25f, 0), new Vector3(0, 0, -.25f),
                Vector3.right, new Vector3(1.25f, 0, 0), new Vector3(1, -.25f, 0), new Vector3(1, 0, -.25f),
                Vector3.zero, new Vector3(0, .125f, 0), new Vector3(0, 0, .125f),
                Vector3.right, new Vector3(1, .125f, 0), new Vector3(1, 0, .125f) };
            mesh.normals = Enumerable.Repeat(Vector3.up, mesh.vertexCount).ToArray();
            mesh.triangles = new[] { 0, 2, 1, 0, 1, 3, 0, 3, 2, 1, 2, 3,
                4, 6, 5, 4, 5, 7, 4, 7, 6, 5, 6, 7,
                8, 10, 9, 11, 12, 13, 8, 9, 11, 9, 12, 11,
                9, 10, 12, 10, 13, 12, 10, 8, 13, 8, 11, 13 };
            mesh.RecalculateBounds(); return mesh;
        }
        static Mesh NonManifold()
        {
            var mesh = new Mesh { name = "FarOracleThreeFacesAtSharedEdge" };
            mesh.vertices = new[] { Vector3.zero, Vector3.right, Vector3.up, Vector3.forward, -Vector3.up };
            mesh.normals = Enumerable.Repeat(Vector3.up, mesh.vertexCount).ToArray();
            mesh.triangles = new[] { 0, 1, 2, 1, 0, 3, 0, 1, 4 }; mesh.RecalculateBounds(); return mesh;
        }
        static Mesh MaterialSeam()
        {
            var mesh = Grid(5); mesh.name = "FarOracleInteriorMaterialSeam";
            int[] original = mesh.triangles; var a = new List<int>(); var b = new List<int>();
            for (int cell = 0; cell < 16; cell++)
                (cell % 4 < 2 ? a : b).AddRange(original.Skip(cell * 6).Take(6));
            mesh.subMeshCount = 2; mesh.SetTriangles(a, 0, false); mesh.SetTriangles(b, 1, false); return mesh;
        }
        // Independent oracle constructor: no call to the production baker/write/repair.
        // All source records remain present; only explicitly supplied triangle mappings
        // are emitted. The verifier must reject bad continuous coverage/winding itself.
        static RoaWorldMapFarArchitectureBaker.Result MappedOracle(Mesh source, int[] map)
        {
            var mesh = Object.Instantiate(source); mesh.name = source.name + "_AdversarialCandidate";
            var points = source.vertices;
            for (int sub = 0; sub < source.subMeshCount; sub++)
            {
                var output = new List<int>(); var seen = new HashSet<string>(); int[] indices = source.GetIndices(sub);
                for (int i = 0; i < indices.Length; i += 3)
                {
                    int a = map[indices[i]], b = map[indices[i + 1]], c = map[indices[i + 2]];
                    if (Vector3.Cross(points[b] - points[a], points[c] - points[a]).sqrMagnitude == 0) continue;
                    string key = a < b && a < c ? a + ":" + b + ":" + c : b < c ? b + ":" + c + ":" + a : c + ":" + a + ":" + b;
                    if (!seen.Add(key)) continue; output.Add(a); output.Add(b); output.Add(c);
                }
                mesh.SetIndices(output, MeshTopology.Triangles, sub, false);
            }
            mesh.bounds = source.bounds;
            return new RoaWorldMapFarArchitectureBaker.Result { Mesh = mesh, RepresentativeForSource = map,
                SourceVertexForOutput = Enumerable.Range(0, source.vertexCount).ToArray() };
        }
        static JArray Adversarial()
        {
            var rows = new JArray(); Mesh orphan = OrphanSegment(), islands = Islands(), nonManifold = NonManifold(), seam = MaterialSeam(), uv = Grid(5, true);
            try
            {
                using (var identity = RoaWorldMapFarArchitectureBaker.Bake(orphan, Matrix4x4.identity, Options(.0001f)))
                    Need(identity.Certificate.ProtectedGeometricVertices == 0 && identity.Certificate.SurfaceComponents == 1,
                        "whole-edge oracle must be closed and connected before deliberate collapse");
                var map = Enumerable.Range(0, orphan.vertexCount).ToArray();
                for (int i = 8; i < 11; i++) map[i] = 0; for (int i = 11; i < 14; i++) map[i] = 4;
                using (var candidate = MappedOracle(orphan, map))
                    rows.Add(new JObject { ["case"] = "endpoints-present-but-whole-segment-unowned", ["rejection"] = RejectedAt(
                        () => RoaWorldMapFarArchitectureBaker.Verify(orphan, Matrix4x4.identity, Options(2f), candidate),
                        "collapsed triangle segment is not wholly owned by a surviving face edge") });
                map = Enumerable.Range(0, islands.vertexCount).ToArray(); map[1] = 2; map[2] = 1;
                using (var candidate = MappedOracle(islands, map))
                    rows.Add(new JObject { ["case"] = "closed-solid-mapped-face-deliberately-inverted", ["rejection"] = RejectedAt(
                        () => RoaWorldMapFarArchitectureBaker.Verify(islands, Matrix4x4.identity, Options(2f), candidate),
                        "candidate inverted/over-rotated a mapped source face") });
                using (var result = RoaWorldMapFarArchitectureBaker.Bake(nonManifold, Matrix4x4.identity, Options(100f)))
                {
                    Need(result.Certificate.ProtectedGeometricVertices == 5 && result.Certificate.MaximumMapDeviation == 0
                        && result.Certificate.OutputTriangles == 3, "non-manifold shared edge or its open boundaries moved");
                    result.RepresentativeForSource[0] = 1;
                    rows.Add(new JObject { ["case"] = "non-manifold-edge-immutable-and-tamper-rejected", ["protectedVertices"] = 5,
                        ["rejection"] = RejectedAt(() => RoaWorldMapFarArchitectureBaker.Verify(nonManifold, Matrix4x4.identity, Options(100f), result),
                            "protected open/non-manifold/material boundary moved") });
                }
                using (var result = RoaWorldMapFarArchitectureBaker.Bake(seam, Matrix4x4.identity, Options(100f)))
                {
                    Need(result.Certificate.ProtectedGeometricVertices == 19 && result.RepresentativeForSource[12] == 12,
                        "interior material seam was not protected independently of exterior boundary");
                    result.RepresentativeForSource[12] = 11;
                    rows.Add(new JObject { ["case"] = "interior-material-seam-immutable-and-tamper-rejected", ["protectedVertices"] = 19,
                        ["rejection"] = RejectedAt(() => RoaWorldMapFarArchitectureBaker.Verify(seam, Matrix4x4.identity, Options(100f), result),
                            "protected open/non-manifold/material boundary moved") });
                }
                using (var result = RoaWorldMapFarArchitectureBaker.Bake(uv, Matrix4x4.identity, Options(.4f)))
                {
                    var texcoords = result.Mesh.uv; Vector2 saved = texcoords[0]; texcoords[0] += new Vector2(.001f, 0); result.Mesh.uv = texcoords;
                    rows.Add(new JObject { ["case"] = "actual-candidate-uv-record-tampered", ["rejection"] = RejectedAt(
                        () => RoaWorldMapFarArchitectureBaker.Verify(uv, Matrix4x4.identity, Options(.4f), result), "candidate expanded original vertex record differs") });
                    texcoords[0] = saved; result.Mesh.uv = texcoords;
                    var normals = result.Mesh.normals; normals[0] = Vector3.right; result.Mesh.normals = normals;
                    rows.Add(new JObject { ["case"] = "actual-candidate-nonposition-normal-record-tampered", ["rejection"] = RejectedAt(
                        () => RoaWorldMapFarArchitectureBaker.Verify(uv, Matrix4x4.identity, Options(.4f), result), "candidate expanded original vertex record differs") });
                }
                return rows;
            }
            finally
            { Object.DestroyImmediate(orphan); Object.DestroyImmediate(islands); Object.DestroyImmediate(nonManifold); Object.DestroyImmediate(seam); Object.DestroyImmediate(uv); }
        }
        static JObject CoincidentUvSeam()
        {
            var mesh = Grid(5);
            try
            {
                var points = mesh.vertices; var normals = mesh.normals; var uv = mesh.uv; var triangles = mesh.triangles;
                mesh.name = "FarOracleCoincidentUvSeam";
                mesh.vertices = points.Concat(new[] { points[12] }).ToArray();
                mesh.normals = normals.Concat(new[] { normals[12] }).ToArray();
                mesh.uv = uv.Concat(new[] { Vector2.one }).ToArray();
                int corner = Array.IndexOf(triangles, 12); Need(corner >= 0, "seam fixture interior vertex absent");
                triangles[corner] = 25; mesh.triangles = triangles; mesh.RecalculateBounds();
                string before = RoaWorldMapWebGlSceneBudget.ExactGeometryFingerprint(mesh);
                JObject certificate;
                using (var result = RoaWorldMapFarArchitectureBaker.Bake(mesh, Matrix4x4.identity, Options(.4f)))
                {
                    var sourcePoints = mesh.vertices;
                    Need(sourcePoints[result.RepresentativeForSource[12]].Equals(sourcePoints[result.RepresentativeForSource[25]])
                        && result.Certificate.SurfaceComponents == 1 && result.Certificate.OutputSurfaceComponents == 1,
                        "attribute seam split during simplification");
                    certificate = JObject.FromObject(result.Certificate);
                }
                string rejection;
                using (var result = RoaWorldMapFarArchitectureBaker.Bake(mesh, Matrix4x4.identity, Options(.000001f)))
                {
                    // Records remain intact and the interior move is within tolerance,
                    // but just one side of the coincident seam now moves away.
                    result.RepresentativeForSource[12] = 11;
                    rejection = RejectedAt(() => RoaWorldMapFarArchitectureBaker.Verify(mesh, Matrix4x4.identity, Options(.4f), result),
                        "candidate split a coincident source vertex");
                }
                Need(RoaWorldMapWebGlSceneBudget.ExactGeometryFingerprint(mesh) == before, "seam fixture source changed");
                var admission = new JObject { ["geometricCertificate"] = certificate.DeepClone() };
                RoaWorldMapPreparedArchitectureAuthoring.ValidateFarContinuityCertificate(admission);
                ((JObject)admission["geometricCertificate"]).Remove("CoincidentSourceVerticesPreserved");
                string legacyRejection = RejectedAt(() => RoaWorldMapPreparedArchitectureAuthoring.ValidateFarContinuityCertificate(admission),
                    "current continuous topology certificate");
                admission["geometricCertificate"]["CoincidentSourceVerticesPreserved"] = true;
                admission["geometricCertificate"]["OutputSurfaceComponents"] = 2;
                RejectedAt(() => RoaWorldMapPreparedArchitectureAuthoring.ValidateFarContinuityCertificate(admission),
                    "current continuous topology certificate");
                return new JObject { ["case"] = "coincident-uv-seam-continuity-and-corruption-rejected", ["certificate"] = certificate,
                    ["rejection"] = rejection, ["legacyPublicationRejection"] = legacyRejection, ["sourceUnchanged"] = true };
            }
            finally { Object.DestroyImmediate(mesh); }
        }
        static JObject ReportSelection()
        {
            var report = new JObject { ["completedSourceCount"] = 2,
                ["outputs"] = new JArray(new JObject { ["key"] = "a" }, new JObject { ["key"] = "b" }) };
            var all = RoaWorldMapPreparedArchitectureAuthoring.SelectFarReportRows(report, new JObject());
            Need(all.Length == 2, "unfiltered native report changed");
            var pointer = new JObject { ["selectedKeys"] = new JArray("b") };
            var selected = RoaWorldMapPreparedArchitectureAuthoring.SelectFarReportRows(report, pointer);
            Need(selected.Length == 1 && selected[0].Value<string>("key") == "b" && report["outputs"].Count() == 2,
                "explicit native report selection changed its input");
            pointer["selectedKeys"] = new JArray("missing");
            RejectedAt(() => RoaWorldMapPreparedArchitectureAuthoring.SelectFarReportRows(report, pointer), "repeated/foreign");
            pointer["selectedKeys"] = new JArray("a", "a");
            RejectedAt(() => RoaWorldMapPreparedArchitectureAuthoring.SelectFarReportRows(report, pointer), "repeated/foreign");
            pointer["selectedKeys"] = new JArray();
            RejectedAt(() => RoaWorldMapPreparedArchitectureAuthoring.SelectFarReportRows(report, pointer), "missing/invalid");
            report["completedSourceCount"] = 1;
            RejectedAt(() => RoaWorldMapPreparedArchitectureAuthoring.SelectFarReportRows(report, new JObject()), "output domain differs");
            return new JObject { ["case"] = "explicit-native-report-subsets-preserve-source-and-reject-invalid-selection",
                ["wholeReportPreserved"] = true, ["selectedSourceCount"] = 1, ["rejectedInvalidSelections"] = 4 };
        }
        static JObject DegenerateOriginal()
        {
            var mesh = new Mesh { name = "zero-area-sector-boundary-original" };
            mesh.vertices = new[] { Vector3.zero, Vector3.right, Vector3.right * 2 };
            mesh.triangles = new[] { 0, 1, 2, 0, 1, 1 };
            try
            {
                var options = Options(.01f);
                using var result = RoaWorldMapFarArchitectureBaker.Bake(mesh, Matrix4x4.identity, options);
                var certificate = RoaWorldMapFarArchitectureBaker.Verify(mesh, Matrix4x4.identity, options, result);
                Need(certificate.DegenerateSourceRetainedExactly && certificate.SourceTriangles == 0 && certificate.OutputTriangles == 0
                    && certificate.SourceRawBytes == certificate.OutputRawBytes && !certificate.ReductionAchieved,
                    "zero-area original was not preserved exactly");
                var row = new JObject { ["geometricCertificate"] = JObject.FromObject(certificate) };
                RoaWorldMapPreparedArchitectureAuthoring.ValidateFarContinuityCertificate(row);
                ((JObject)row["geometricCertificate"]).Remove("DegenerateSourceRetainedExactly");
                RejectedAt(() => RoaWorldMapPreparedArchitectureAuthoring.ValidateFarContinuityCertificate(row), "continuous topology certificate");
                result.Mesh.triangles = new[] { 2, 1, 0, 0, 1, 1 };
                RejectedAt(() => RoaWorldMapFarArchitectureBaker.Verify(mesh, Matrix4x4.identity, options, result), "exact records");
                result.Mesh.triangles = mesh.triangles;
                result.RepresentativeForSource[1] = 0;
                RejectedAt(() => RoaWorldMapFarArchitectureBaker.Verify(mesh, Matrix4x4.identity, options, result), "exact records");
                return new JObject { ["case"] = "zero-area-original-exact-copy-and-tampering-rejected", ["certificate"] = JObject.FromObject(certificate),
                    ["missingProofRejected"] = true, ["changedIndicesRejected"] = true, ["changedMappingRejected"] = true };
            }
            finally { Object.DestroyImmediate(mesh); }
        }
        static JObject MaterialStorageNames()
        {
            string Safe(string name, string identity = "guid:42") => RoaWorldMapPreparedArchitectureAuthoring.FarMaterialStorageName(name, identity);
            foreach (string name in new[] { "Concrete", "Бетон стены", "Concrete.01" }) Need(Safe(name) == name, "safe authored material label changed");
            var unsafeNames = new[] { "AuthoredFacilityConcrete:z_07_07:wall", "../wall", "folder\\wall", "CON", "nul.mat", "LPT1", "name.", "name ", "", new string('x', 129), "line\nname" };
            foreach (string name in unsafeNames)
            {
                string encoded = Safe(name);
                Need(encoded.StartsWith("Material_", StringComparison.Ordinal) && encoded.Length == 73
                    && Path.GetFileName(encoded) == encoded && encoded.IndexOfAny(Path.GetInvalidFileNameChars()) < 0
                    && Safe(name) == encoded && Safe(name, "guid:43") != encoded, "material storage identity unsafe or unstable");
            }
            RejectedAt(() => RoaWorldMapPreparedArchitectureAuthoring.FarMaterialStorageName("Concrete", ""), "source identity missing");
            var material = new Material(Shader.Find("Universal Render Pipeline/Lit")) { name = "Authored:Concrete" };
            try
            {
                string original = EditorJsonUtility.ToJson(material);
                var renamed = RoaWorldMapPreparedArchitectureAuthoring.FarMaterialCopyState(original, "Material_encoded");
                material.name = "Material_encoded";
                Need(JToken.DeepEquals(renamed, JObject.Parse(EditorJsonUtility.ToJson(material))), "storage rename changed properties beyond the actual Unity name envelope");
                Need(JObject.Parse(original)["Material"].Value<string>("m_Name") == "Authored:Concrete", "source name snapshot changed");
            }
            finally { Object.DestroyImmediate(material); }
            return new JObject { ["case"] = "material-storage-names-preserve-safe-labels-and-encode-unsafe-labels", ["unsafeNamesVerified"] = unsafeNames.Length,
                ["sameIdentityStable"] = true, ["differentIdentityDistinct"] = true, ["actualUnityNameEnvelopeVerified"] = true };
        }
        static JArray Synthetic()
        {
            var rows = new JArray { StructuredEdges(), CoincidentUvSeam(), ReportSelection(), DegenerateOriginal(), MaterialStorageNames() }; var identity = Matrix4x4.identity;
            Mesh grid = Grid(33), uv = Grid(17, true), islands = Islands();
            try
            {
                using (var result = RoaWorldMapFarArchitectureBaker.Bake(grid, identity, Options(.4f)))
                {
                    Need(result.Certificate.ReductionAchieved && result.Certificate.OutputTriangles < result.Certificate.SourceTriangles,
                        "planar boundary-preserving grid did not simplify");
                    Need(result.Certificate.ProtectedGeometricVertices == 128 && result.Certificate.SurfaceComponents == 1
                        && result.Certificate.CoveredComponents == 1, "open-water boundary/component oracle failed");
                    rows.Add(new JObject { ["case"] = "open-water-grid-exact-boundary", ["certificate"] = JObject.FromObject(result.Certificate) });
                    var vertices = result.Mesh.vertices; Vector3 saved = vertices[0]; vertices[0] += Vector3.up;
                    result.Mesh.vertices = vertices;
                    Rejected(() => RoaWorldMapFarArchitectureBaker.Verify(grid, identity, Options(.4f), result), "expanded candidate record changed");
                    vertices[0] = saved; result.Mesh.vertices = vertices;
                    int[] provenance = result.RepresentativeForSource; int old = provenance[0]; provenance[0] = 34;
                    Rejected(() => RoaWorldMapFarArchitectureBaker.Verify(grid, identity, Options(.4f), result), "protected boundary provenance moved");
                    provenance[0] = old;
                    var indices = result.Mesh.GetIndices(0); int savedIndex = indices[0]; indices[0] = indices[1]; result.Mesh.SetIndices(indices, MeshTopology.Triangles, 0, false);
                    Rejected(() => RoaWorldMapFarArchitectureBaker.Verify(grid, identity, Options(.4f), result), "candidate triangle corrupted");
                    indices[0] = savedIndex; result.Mesh.SetIndices(indices, MeshTopology.Triangles, 0, false);
                    RoaWorldMapFarArchitectureBaker.Verify(grid, identity, Options(.4f), result);
                    rows.Add(new JObject { ["case"] = "three-candidate-corruptions", ["rejected"] = 3 });
                }
                using (var result = RoaWorldMapFarArchitectureBaker.Bake(uv, identity, Options(.4f)))
                {
                    Need(result.Certificate.MaximumMapDeviation == 0 && result.Certificate.OutputTriangles == result.Certificate.SourceTriangles,
                        "exact UV gradients were silently approximated");
                    rows.Add(new JObject { ["case"] = "exact-uv-gradient-not-approximated", ["certificate"] = JObject.FromObject(result.Certificate) });
                }
                var nonuniform = Matrix4x4.TRS(new Vector3(17, -5, 3), Quaternion.Euler(17, 39, 3), new Vector3(.125f, 3, 2));
                using (var result = RoaWorldMapFarArchitectureBaker.Bake(grid, nonuniform, Options(.1f)))
                {
                    Need(result.Certificate.MaximumMapDeviation <= .1f, "nonuniform authored frame exceeded map-space bound");
                    rows.Add(new JObject { ["case"] = "nonuniform-rotated-translated-source-frame", ["certificate"] = JObject.FromObject(result.Certificate) });
                }
                using (var result = RoaWorldMapFarArchitectureBaker.Bake(islands, identity, Options(2f)))
                {
                    Need(result.Certificate.SurfaceComponents == 2 && result.Certificate.CoveredComponents == 2, "a closed disconnected source island vanished");
                    rows.Add(new JObject { ["case"] = "two-small-closed-islands-retained", ["certificate"] = JObject.FromObject(result.Certificate) });
                }
                var tiny = new Mesh { name = "FarOracleTinyFaceAtTranslatedNonuniformFrame" };
                try
                {
                    tiny.vertices = new[] { Vector3.zero, new Vector3(1f / 1024, 0, 0), new Vector3(0, 0, 1f / 1024) };
                    tiny.normals = new[] { Vector3.up, Vector3.up, Vector3.up }; tiny.triangles = new[] { 0, 2, 1 }; tiny.RecalculateBounds();
                    var translated = Matrix4x4.TRS(new Vector3(16, 8, 32), Quaternion.identity, new Vector3(1f / 4096, 1f / 2048, 1f / 8192));
                    var local = tiny.vertices; var rounded = local.Select(translated.MultiplyPoint3x4).ToArray();
                    Need(Vector3.Cross(rounded[1] - rounded[0], rounded[2] - rounded[0]).sqrMagnitude == 0,
                        "tiny translated fixture must demonstrate the previous rounded-point collapse");
                    float affineDistance = RoaWorldMapFarArchitectureBaker.AffineDistanceUpper(translated, local[0], local[1]);
                    double expectedDistance = 1d / 1024d / 4096d;
                    Need(affineDistance >= expectedDistance && affineDistance < expectedDistance * 1.000001d,
                        "double affine displacement lost a real local delta or its conservative bound");
                    using var result = RoaWorldMapFarArchitectureBaker.Bake(tiny, translated, Options(.0000001f));
                    Need(result.Certificate.OutputTriangles == 1 && result.Certificate.MaximumMapDeviation == 0
                        && result.Certificate.MinimumFacingCosine >= .995f && !string.IsNullOrEmpty(result.Certificate.FirstRoundedFrameWitnessJson),
                        "identity tiny face was rejected, silently removed, or lacked its numerical witness");
                    rows.Add(new JObject { ["case"] = "tiny-translated-face-and-displacement-preserved-in-double-affine-frame",
                        ["legacyRoundedPointAreaWasZero"] = true, ["analyticDisplacement"] = expectedDistance,
                        ["conservativeAffineDisplacement"] = affineDistance, ["certificate"] = JObject.FromObject(result.Certificate) });
                }
                finally { Object.DestroyImmediate(tiny); }
                Rejected(() => RoaWorldMapFarArchitectureBaker.MaximumProjectedPixels(.01f, 0, 1, 40, 1080), "missing positive camera depth");
                float bound = RoaWorldMapFarArchitectureBaker.MaximumProjectedPixels(.01f, 10, 3, 40, 1080);
                var random = new System.Random(41027); float observed = 0;
                float focal = 540f / Mathf.Tan(20f * Mathf.Deg2Rad);
                for (int i = 0; i < 4096; i++)
                {
                    var a = new Vector3((float)(random.NextDouble() - .5) * 4, (float)(random.NextDouble() - .5) * 4, 10.02f + (float)random.NextDouble() * 5);
                    var delta = new Vector3((float)(random.NextDouble() - .5), (float)(random.NextDouble() - .5), (float)(random.NextDouble() - .5)).normalized * .01f;
                    Vector3 b = a + delta;
                    float pixels = Vector2.Distance(new Vector2(a.x / a.z, a.y / a.z), new Vector2(b.x / b.z, b.y / b.z)) * focal;
                    Need(pixels <= bound, "explicit perspective bound underestimated a projection"); observed = Mathf.Max(observed, pixels);
                }
                rows.Add(new JObject { ["case"] = "explicit-projection-envelope", ["samples"] = 4096, ["certifiedBoundPixels"] = bound,
                    ["observedMaximumPixels"] = observed, ["productionCameraContract"] = false });
                foreach (var row in Adversarial()) rows.Add(row);
                return rows;
            }
            finally { Object.DestroyImmediate(grid); Object.DestroyImmediate(uv); Object.DestroyImmediate(islands); }
        }
        static JObject HeapObservation(string phase)
        {
            var row = new JObject { ["phase"] = phase, ["atUtc"] = DateTime.UtcNow.ToString("o"),
                ["managedLiveBytes"] = GC.GetTotalMemory(false), ["unityAllocatedBytes"] = Profiler.GetTotalAllocatedMemoryLong(),
                ["unityReservedBytes"] = Profiler.GetTotalReservedMemoryLong(), ["monoUsedBytes"] = Profiler.GetMonoUsedSizeLong(),
                ["monoHeapBytes"] = Profiler.GetMonoHeapSizeLong(), ["gc0"] = GC.CollectionCount(0),
                ["gc1"] = GC.CollectionCount(1), ["gc2"] = GC.CollectionCount(2) };
            try
            {
                using var process = System.Diagnostics.Process.GetCurrentProcess(); process.Refresh();
                long privateBytes = process.PrivateMemorySize64, workingBytes = process.WorkingSet64;
                bool available = privateBytes > 0 && workingBytes > 0;
                row["processPrivateBytes"] = available ? new JValue(privateBytes) : JValue.CreateNull();
                row["processWorkingSetBytes"] = available ? new JValue(workingBytes) : JValue.CreateNull();
                row["processObservationAvailable"] = available;
                row["processObservationStatus"] = available ? "AVAILABLE" : "UNAVAILABLE_ZERO_RETURNED_BY_RUNTIME_PROCESS_API";
            }
            catch (Exception error)
            { row["processObservationAvailable"] = false; row["processObservationStatus"] = "UNAVAILABLE_EXCEPTION";
                row["processObservationError"] = error.GetType().Name + ": " + error.Message; }
            return row;
        }
        // Own-process/managed observations only on the sampler thread. Unity APIs above
        // are called exclusively at main-thread stage boundaries. Sampled maxima are
        // lower bounds on real peaks; a synchronous bake can peak between samples.
        sealed class ProcessSampler : IDisposable
        {
            readonly object _gate = new object(); readonly System.Diagnostics.Process _process = System.Diagnostics.Process.GetCurrentProcess();
            readonly System.Threading.Timer _timer; readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
            long _private, _working, _managed; int _samples, _errors, _validProcessSamples, _unavailableProcessSamples; bool _stopped;
            public ProcessSampler() { _timer = new System.Threading.Timer(Sample, null, 0, 100); }
            void Sample(object state)
            {
                lock (_gate)
                {
                    if (_stopped) return;
                    try
                    {
                        _process.Refresh(); long privateBytes = _process.PrivateMemorySize64, workingBytes = _process.WorkingSet64;
                        if (privateBytes > 0 && workingBytes > 0)
                        { _private = Math.Max(_private, privateBytes); _working = Math.Max(_working, workingBytes); _validProcessSamples++; }
                        else _unavailableProcessSamples++;
                        _managed = Math.Max(_managed, GC.GetTotalMemory(false)); _samples++;
                    }
                    catch { _errors++; }
                }
            }
            public JObject Stop()
            {
                lock (_gate)
                {
                    if (!_stopped) { _stopped = true; _timer.Dispose(); _process.Dispose(); _clock.Stop(); }
                    return new JObject { ["intervalMs"] = 100, ["samples"] = _samples, ["observationErrors"] = _errors,
                        ["elapsedMs"] = _clock.Elapsed.TotalMilliseconds,
                        ["observedMaximumPrivateBytes"] = _validProcessSamples > 0 ? new JValue(_private) : JValue.CreateNull(),
                        ["observedMaximumWorkingSetBytes"] = _validProcessSamples > 0 ? new JValue(_working) : JValue.CreateNull(),
                        ["validProcessSamples"] = _validProcessSamples, ["unavailableProcessSamples"] = _unavailableProcessSamples,
                        ["processObservationAvailable"] = _validProcessSamples > 0,
                        ["observedMaximumManagedLiveBytes"] = _managed,
                        ["exactPeakMeasurement"] = false, ["unityNativePeakMeasured"] = false,
                        ["limitation"] = "100ms own-process/managed sampling includes unrelated Editor allocations and may miss intervening peaks. Unity native heap is observed only at main-thread stage boundaries. No forced GC/unload or budget acceptance." };
                }
            }
            public void Dispose() => Stop();
        }
        sealed class Job : IDisposable
        {
            readonly bool _source; readonly IEnumerator _work; readonly JObject _report;
            readonly double _started = EditorApplication.timeSinceStartup;
            Scene _preview; bool _closed;
            public readonly string Path = "Logs/game-quality-goal/far-architecture-proof-" + Guid.NewGuid().ToString("N") + ".json";
            public Job(bool source)
            {
                _source = source;
                _report = new JObject { ["schema"] = "roa.worldMapFarArchitectureProof.v1", ["atUtc"] = DateTime.UtcNow.ToString("o"),
                    ["mode"] = source ? "synthetic-and-actual-two-heavy" : "synthetic-only", ["status"] = "RUNNING",
                    ["production197Verified"] = false, ["visualAcceptance"] = false, ["baseBudgetAcceptance"] = false,
                    ["sourceRows"] = new JArray() };
                _work = Execute(); Save();
            }
            public bool Step()
            {
                Need(!EditorApplication.isPlayingOrWillChangePlaymode && EditorApplication.timeSinceStartup - _started < 7200,
                    "Edit-mode ownership/deadline changed");
                EditorApplication.QueuePlayerLoopUpdate(); return _work.MoveNext();
            }
            void Save() { Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)); File.WriteAllText(Path, _report.ToString() + "\n"); }
            IEnumerator Execute()
            {
                _report["synthetic"] = Synthetic(); Save(); yield return null;
                if (!_source) yield break;
                string tolerance = Environment.GetEnvironmentVariable("ROA_FAR_MAX_MAP_DEVIATION");
                string cap = Environment.GetEnvironmentVariable("ROA_FAR_MAX_OUTPUT_BYTES");
                bool validTolerance = float.TryParse(tolerance, NumberStyles.Float, CultureInfo.InvariantCulture, out float error) && error > 0;
                bool validCap = long.TryParse(cap, NumberStyles.Integer, CultureInfo.InvariantCulture, out long bytes) && bytes > 0;
                Need(validTolerance && validCap,
                    "actual-source probe requires explicit ROA_FAR_MAX_MAP_DEVIATION and ROA_FAR_MAX_OUTPUT_BYTES; no production projection is assumed");
                var options = Options(error); options.MaximumOutputRawBytes = bytes;
                _report["options"] = JObject.FromObject(options);
                _preview = EditorSceneManager.OpenPreviewScene(KromkaLocationSceneCatalog.WorldMapScenePath);
                var map = _preview.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<RoaUnityGlobalMapScene>(true)).Single();
                var owners = map.SectorAppearances.Where(owner => owner.name == "z_15_10_LocalAppearance" || owner.name == "z_10_07_LocalAppearance")
                    .OrderBy(owner => owner.name, StringComparer.Ordinal).ToArray();
                Need(owners.Length == 2 && map.SectorAppearances.Length == 197, "actual two-heavy/full197 source hierarchy missing");
                foreach (var owner in owners)
                {
                    var renderers = RoaWorldMapPreparedArchitectureAuthoring.CollectArchitectureRenderers(owner);
                    Need(renderers.Length > 0, "source has no actual architecture");
                    foreach (var renderer in renderers)
                    {
                        var source = renderer.GetComponent<MeshFilter>().sharedMesh;
                        _report["currentSource"] = owner.name + "/" + renderer.name; Save();
                        var frame = RoaWorldMapPreparedArchitectureAuthoring.RelativeMapFrame(renderer.transform, map.transform);
                        var observations = new JArray { HeapObservation("before-bake") };
                        var row = new JObject { ["zone"] = owner.name, ["renderer"] = renderer.name, ["status"] = "RUNNING",
                            ["sourcePath"] = AssetDatabase.GetAssetPath(source), ["observations"] = observations,
                            ["productionProjectionVerified"] = false, ["productionBudgetVerified"] = false };
                        ((JArray)_report["sourceRows"]).Add(row); Save();
                        RoaWorldMapFarArchitectureBaker.Result result = null;
                        var timer = System.Diagnostics.Stopwatch.StartNew(); using var sampler = new ProcessSampler();
                        try
                        {
                            result = RoaWorldMapFarArchitectureBaker.Bake(source, frame, options);
                            row["bakeAndCertificateMs"] = timer.Elapsed.TotalMilliseconds;
                            row["certificate"] = JObject.FromObject(result.Certificate); observations.Add(HeapObservation("after-bake-with-candidate"));
                            if (!string.IsNullOrEmpty(result.Certificate.FirstRoundedFrameWitnessJson))
                                row["numericFrameWitness"] = JObject.Parse(result.Certificate.FirstRoundedFrameWitnessJson);
                            row["status"] = "PASS_SCOPED_GEOMETRY_ONLY";
                        }
                        catch (Exception bakeFailure)
                        { row["status"] = "FAIL"; row["error"] = bakeFailure.ToString();
                            if (bakeFailure.Data["farFacingWitness"] is JToken witness) row["facingWitness"] = witness;
                            observations.Add(HeapObservation("bake-failed")); throw; }
                        finally
                        {
                            var disposal = System.Diagnostics.Stopwatch.StartNew(); result?.Dispose(); disposal.Stop();
                            row["candidateDisposeMs"] = disposal.Elapsed.TotalMilliseconds;
                            observations.Add(HeapObservation("after-owned-candidate-dispose")); row["sampledProcessMemory"] = sampler.Stop();
                            timer.Stop(); row["sourceElapsedMs"] = timer.Elapsed.TotalMilliseconds; Save();
                        }
                        Save(); yield return null;
                    }
                }
                _report["twoHeavySourceGeometryVerified"] = true;
            }
            public void Dispose()
            {
                (_work as IDisposable)?.Dispose();
                if (_preview.IsValid()) EditorSceneManager.ClosePreviewScene(_preview); _closed = true;
            }
            public void Finish(Exception error)
            {
                _report["status"] = error == null ? "PASS_SCOPED_GEOMETRY_ONLY" : "FAIL";
                _report["error"] = error?.ToString(); _report["elapsedSeconds"] = EditorApplication.timeSinceStartup - _started;
                _report["previewClosed"] = _closed; Save();
            }
        }
    }
}
#endif
