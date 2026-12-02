#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Exact native scalar/bulk transform comparison; no product changes.</summary>
    public static class RoaFloorTransformPointsProbe
    {
        const string ScenePath = "Assets/Scenes/Kromka/Locations/sluiceCity.unity";
        static string Output => Environment.GetEnvironmentVariable("ROA_FLOOR_TRANSFORM_PROBE_OUTPUT")
            ?? "Logs/CisternPrewarm/floor-transform-points/report.json";
        static void Need(bool ok, string why) { if (!ok) throw new InvalidOperationException(why); }
        static int Bits(float value) => BitConverter.SingleToInt32Bits(value);
        static bool Same(Vector3 a, Vector3 b) => Bits(a.x) == Bits(b.x) && Bits(a.y) == Bits(b.y) && Bits(a.z) == Bits(b.z);
        static bool Same(Vector3[] a, Vector3[] b) => a.Length == b.Length && a.Select((v, i) => Same(v, b[i])).All(v => v);
        static Bounds Extent(Vector3[] vertices)
        {
            Need(vertices.Length > 0, "Empty probe mesh");
            var bounds = new Bounds(vertices[0], Vector3.zero);
            for (int i = 1; i < vertices.Length; i++) bounds.Encapsulate(vertices[i]);
            return bounds;
        }
        static string Hash(string path)
        {
            using var sha = SHA256.Create();
            return BitConverter.ToString(sha.ComputeHash(File.ReadAllBytes(path))).Replace("-", "").ToLowerInvariant();
        }
        static string PathOf(Transform t) => t.parent == null ? t.name : PathOf(t.parent) + "/" + t.name;

        static JObject Compare(string name, Mesh mesh, Transform transform)
        {
            Matrix4x4 frame = transform.localToWorldMatrix;
            var matrixValues = new JArray();
            bool identityExact = true;
            for (int row = 0; row < 4; row++)
            for (int column = 0; column < 4; column++)
            {
                matrixValues.Add(frame[row, column]);
                identityExact &= Bits(frame[row, column]) == Bits(row == column ? 1f : 0f);
            }
            Vector3[] source = mesh.vertices;
            int[] originalIndices = mesh.triangles;
            Vector3[] scalar = null, bulk = null;
            int[] scalarIndices = null, bulkIndices = null;
            long scalarTicks = 0, bulkTicks = 0;
            long componentDiffs = 0; double maxError = 0;
            bool boundsEqual = true, trianglesEqual = true;
            const int repeats = 4;
            // Alternate order; all comparisons and mesh ownership checks are outside
            // the capture spans. Both paths capture triangle arrays at the same stage.
            void Capture(bool useBulk)
            {
                long start = System.Diagnostics.Stopwatch.GetTimestamp();
                if (useBulk)
                {
                    bulk = mesh.vertices;
                    transform.TransformPoints(bulk.AsSpan());
                    bulkIndices = mesh.triangles;
                    bulkTicks += System.Diagnostics.Stopwatch.GetTimestamp() - start;
                }
                else
                {
                    scalar = mesh.vertices.Select(transform.TransformPoint).ToArray();
                    scalarIndices = mesh.triangles;
                    scalarTicks += System.Diagnostics.Stopwatch.GetTimestamp() - start;
                }
            }
            for (int repeat = 0; repeat < repeats; repeat++)
            {
                Capture(repeat % 2 == 0); Capture(repeat % 2 != 0);
                Need(scalar.Length == bulk.Length && scalar.Length == source.Length, "Vertex count changed");
                for (int i = 0; i < scalar.Length; i++)
                for (int axis = 0; axis < 3; axis++)
                {
                    float a = scalar[i][axis], b = bulk[i][axis];
                    Need(float.IsFinite(a) && float.IsFinite(b), "Nonfinite transform output");
                    if (Bits(a) != Bits(b)) componentDiffs++;
                    maxError = Math.Max(maxError, Math.Abs((double)a - b));
                }
                var aBounds = Extent(scalar); var bBounds = Extent(bulk);
                boundsEqual &= Same(aBounds.center, bBounds.center) && Same(aBounds.extents, bBounds.extents)
                    && Same(aBounds.min, bBounds.min) && Same(aBounds.max, bBounds.max);
                trianglesEqual &= originalIndices.SequenceEqual(scalarIndices) && originalIndices.SequenceEqual(bulkIndices);
            }
            Need(Same(source, mesh.vertices) && originalIndices.SequenceEqual(mesh.triangles), "Capture changed source mesh");
            Need(!ReferenceEquals(scalar, bulk) && !ReferenceEquals(scalarIndices, bulkIndices), "Captures share owned arrays");
            // Mutating either captured copy must not mutate the other copy or mesh.
            Vector3 scalarFirst = scalar[0], bulkFirst = bulk[0];
            bulk[0] = new Vector3(12345, -54321, 9876);
            Need(Same(scalar[0], scalarFirst) && Same(source, mesh.vertices), "Bulk vertex copy aliases source/scalar");
            bulk[0] = bulkFirst; scalar[0] = new Vector3(-12345, 54321, -9876);
            Need(Same(bulk[0], bulkFirst) && Same(source, mesh.vertices), "Scalar vertex copy aliases source/bulk");
            if (originalIndices.Length > 0)
            {
                bulkIndices[0] = -1;
                Need(scalarIndices[0] == originalIndices[0] && originalIndices.SequenceEqual(mesh.triangles), "Bulk indices alias source/scalar");
                bulkIndices[0] = originalIndices[0]; scalarIndices[0] = -1;
                Need(bulkIndices[0] == originalIndices[0] && originalIndices.SequenceEqual(mesh.triangles), "Scalar indices alias source/bulk");
            }
            return new JObject
            {
                ["name"] = name, ["meshAssetPath"] = AssetDatabase.GetAssetPath(mesh),
                ["vertices"] = source.Length, ["indices"] = originalIndices.Length, ["triangles"] = originalIndices.Length / 3,
                ["localToWorldMatrixIdentityBitwiseExact"] = identityExact,
                ["localToWorldMatrixRowMajor"] = matrixValues,
                ["repeats"] = repeats, ["componentComparisons"] = (long)source.Length * 3 * repeats,
                ["bitwiseComponentDifferences"] = componentDiffs, ["maxAbsoluteComponentError"] = maxError,
                ["boundsBitwiseEqual"] = boundsEqual, ["triangleCopiesEqual"] = trianglesEqual,
                ["sourceAndCaptureOwnership"] = "PASS",
                ["scalarCaptureTotalMs"] = scalarTicks * 1000.0 / System.Diagnostics.Stopwatch.Frequency,
                ["bulkCaptureTotalMs"] = bulkTicks * 1000.0 / System.Diagnostics.Stopwatch.Frequency,
                ["pass"] = componentDiffs == 0 && boundsEqual && trianglesEqual
            };
        }

        public static void Run()
        {
            Need(Application.isBatchMode && !EditorApplication.isPlayingOrWillChangePlaymode, "Isolated Edit batch only");
            for (int i = 0; i < SceneManager.sceneCount; i++) Need(!SceneManager.GetSceneAt(i).isDirty, "Refusing dirty scene replacement");
            var setup = EditorSceneManager.GetSceneManagerSetup();
            string sceneHash = Hash(ScenePath);
            var cases = new JArray();
            var report = new JObject { ["status"] = "FAIL", ["sceneSHA256"] = sceneHash, ["cases"] = cases,
                ["scope"] = "Native Edit batch. Strict bitwise coordinates and Bounds; no tolerance relaxation. Capture timings include mesh vertex/triangle copies and transformation, exclude comparison/oracle. Four alternating-order repeats; first may include JIT. Not WebGL FPS." };
            Exception failure = null;
            Mesh syntheticMesh = null;
            GameObject syntheticRoot = null;
            using var previews = KromkaNpcPreview.SuspendForAudit();
            try
            {
                var scene = EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
                var floors = scene.GetRootGameObjects().SelectMany(r => r.GetComponentsInChildren<RoaAuthoredWalkFloor>())
                    .Where(f => f.isActiveAndEnabled).ToArray();
                Need(floors.Length == 38, "Expected the current 38 saved Stvor floors; inspect changed scene explicitly");
                foreach (var floor in floors)
                {
                    var mesh = floor.GetComponent<MeshFilter>()?.sharedMesh;
                    Need(mesh != null, "Saved floor missing mesh: " + floor.name);
                    cases.Add(Compare("saved/" + PathOf(floor.transform), mesh, floor.transform));
                }
                syntheticRoot = new GameObject("Temporary transform comparison hierarchy");
                var middle = new GameObject("middle").transform; middle.SetParent(syntheticRoot.transform, false);
                var leaf = new GameObject("leaf").transform; leaf.SetParent(middle, false);
                var random = new System.Random(7341);
                var vertices = new Vector3[2049];
                for (int i = 0; i < vertices.Length; i++) vertices[i] = new Vector3(
                    (float)(random.NextDouble() * 200 - 100), (float)(random.NextDouble() * 4 - 2), (float)(random.NextDouble() * 200 - 100));
                vertices[0] = Vector3.zero;
                syntheticMesh = new Mesh { name = "Owned transform parity mesh", vertices = vertices, triangles = Enumerable.Range(0, vertices.Length).ToArray() };
                for (int variant = 0; variant < 6; variant++)
                {
                    syntheticRoot.transform.position = variant == 0 ? Vector3.zero : new Vector3(371.125f, -4.75f, -192.625f);
                    syntheticRoot.transform.rotation = variant == 0 ? Quaternion.identity : Quaternion.Euler(17, 43, -12);
                    syntheticRoot.transform.localScale = variant < 2 ? Vector3.one : new Vector3(2.3f, .7f, variant >= 4 ? -1.4f : 1.4f);
                    middle.localPosition = variant == 0 ? Vector3.zero : new Vector3(-7.1f, 3.2f, 19.125f);
                    middle.localRotation = variant == 0 ? Quaternion.identity : Quaternion.Euler(-31, 79, 23);
                    middle.localScale = variant < 3 ? Vector3.one : new Vector3(variant >= 5 ? -1.7f : 1.7f, 2.1f, .3f);
                    leaf.localPosition = variant == 0 ? Vector3.zero : new Vector3(5.05f, -.01f, -3.125f);
                    leaf.localRotation = variant == 0 ? Quaternion.identity : Quaternion.Euler(11, -63, 39);
                    leaf.localScale = variant < 4 ? Vector3.one : new Vector3(.6f, -1.2f, 3.1f);
                    cases.Add(Compare("synthetic/nested-variant-" + variant, syntheticMesh, leaf));
                }
                Need(Hash(ScenePath) == sceneHash, "Saved scene changed");
                report["savedFloorCases"] = floors.Length;
                report["sourceSceneUnchanged"] = true;
                Need(cases.Cast<JObject>().All(c => (bool)c["pass"]), "Scalar/bulk bitwise mismatch; inspect every case, do not relax tolerance");
                report["status"] = "PASS";
            }
            catch (Exception ex) { failure = ex; report["error"] = ex.ToString(); }
            finally
            {
                if (syntheticRoot != null) UnityEngine.Object.DestroyImmediate(syntheticRoot);
                if (syntheticMesh != null) UnityEngine.Object.DestroyImmediate(syntheticMesh);
                try
                {
                    if (setup.Length > 0 && setup.All(s => !string.IsNullOrEmpty(s.path))) EditorSceneManager.RestoreSceneManagerSetup(setup);
                    else EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
                }
                catch (Exception ex) { failure ??= ex; report["status"] = "FAIL"; report["cleanupError"] = ex.ToString(); }
                string output = Path.GetFullPath(Output);
                Directory.CreateDirectory(Path.GetDirectoryName(output));
                File.WriteAllText(output, report.ToString());
            }
            if (failure != null) throw new InvalidOperationException("Floor transform comparison failed: " + Output, failure);
            Debug.Log("[ROA] Floor transform comparison PASS: " + Output);
        }
    }
}
#endif
