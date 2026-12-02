#if UNITY_EDITOR
using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace RealmOfAshes.EditorTools
{
        // Focused cold/warm query diagnostic against a saved native scene.
    // No scene saves, product changes, physics queries, or production surface oracle.
    public static class RoaColdAuthoredFloorProbe
    {
        const string ScenePath = "Assets/Scenes/Kromka/Locations/sluiceCity.unity";
        static string Output => Environment.GetEnvironmentVariable("ROA_COLD_FLOOR_OUTPUT") ?? "Logs/CisternPrewarm/cold-floor/report.json";
        const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;
        static readonly FieldInfo Surface = typeof(RoaAuthoredWalkFloor).GetField("surface", PrivateInstance);
        static readonly FieldInfo Sampler = Surface?.FieldType.GetField("sampler", PrivateInstance);
        static readonly FieldInfo Registry = typeof(RoaAuthoredWalkFloor).GetField("ActiveFloors", BindingFlags.Static | BindingFlags.NonPublic);
        static readonly MethodInfo Enable = typeof(RoaAuthoredWalkFloor).GetMethod("OnEnable", PrivateInstance);
        static readonly MethodInfo Disable = typeof(RoaAuthoredWalkFloor).GetMethod("OnDisable", PrivateInstance);
        static void Need(bool ok, string why) { if (!ok) throw new InvalidOperationException(why); }
        static int Registered() => ((IEnumerable)Registry.GetValue(null)).Cast<object>().Count();
        static int Constructed(RoaAuthoredWalkFloor[] floors) => floors.Count(f => Surface.GetValue(f) != null);
        static int QueryIndexes(RoaAuthoredWalkFloor[] floors) => floors.Count(f =>
            Surface.GetValue(f) is object snapshot && Sampler.GetValue(snapshot) is RoaMeshSurfaceHeight);
        static string Hash(string path)
        {
            using var sha = SHA256.Create();
            return BitConverter.ToString(sha.ComputeHash(File.ReadAllBytes(path))).Replace("-", "").ToLowerInvariant();
        }

        // Exhaustive saved native triangles, transformed to world space. No buckets,
        // RoaMeshSurfaceHeight, ground providers, or collider cooking are used.
        static float Oracle(RoaAuthoredWalkFloor[] floors, float x, float z, float baseline, out int hits)
        {
            float result = baseline; hits = 0;
            foreach (var floor in floors)
            {
                var mesh = floor.GetComponent<MeshFilter>()?.sharedMesh;
                if (mesh == null) continue;
                Vector3[] vertices = mesh.vertices.Select(floor.transform.TransformPoint).ToArray();
                int[] indices = mesh.triangles;
                Need(vertices.Length > 0, "Empty native floor mesh");
                var bounds = new Bounds(vertices[0], Vector3.zero);
                foreach (var vertex in vertices) bounds.Encapsulate(vertex);
                if (x < bounds.min.x - .00001f || x > bounds.max.x + .00001f ||
                    z < bounds.min.z - .00001f || z > bounds.max.z + .00001f) continue;
                bool found = false, contained = false; float height = 0;
                for (int i = 0; i < indices.Length; i += 3)
                {
                    Vector3 a = vertices[indices[i]], b = vertices[indices[i + 1]], c = vertices[indices[i + 2]];
                    float minX = Mathf.Min(a.x, Mathf.Min(b.x, c.x)), maxX = Mathf.Max(a.x, Mathf.Max(b.x, c.x));
                    float minZ = Mathf.Min(a.z, Mathf.Min(b.z, c.z)), maxZ = Mathf.Max(a.z, Mathf.Max(b.z, c.z));
                    float ex = (maxX - minX) * .00004f + .00001f, ez = (maxZ - minZ) * .00004f + .00001f;
                    if (x < minX - ex || x > maxX + ex || z < minZ - ez || z > maxZ + ez) continue;
                    double ax = (double)a.x - c.x, az = (double)a.z - c.z;
                    double bx = (double)b.x - c.x, bz = (double)b.z - c.z;
                    double area = bz * ax - bx * az;
                    if (Math.Abs(area) < 1e-7) continue;
                    double qx = (double)x - c.x, qz = (double)z - c.z;
                    double u = (bz * qx - bx * qz) / area, w = (ax * qz - az * qx) / area;
                    if (u < -.00002f || w < -.00002f || u + w > 1.00002f) continue;
                    bool inside = u >= -1e-10 && w >= -1e-10 && u + w <= 1 + 1e-10;
                    if (contained && !inside) continue;
                    float y = (float)(u * a.y + w * b.y + (1 - u - w) * c.y);
                    if (inside && !contained) { height = y; found = true; contained = true; continue; }
                    if (!found || y > height) height = y;
                    found = true;
                }
                if (found) { result = Mathf.Max(result, height); hits++; }
            }
            return result;
        }

        static JObject Sample(RoaAuthoredWalkFloor[] floors, string name, float x, float z)
        {
            // Deliberately below the saved scene: isolates floor result and cannot
            // accidentally prewarm floors through RoaCoords/default ground queries.
            const float baseline = -10000f;
            foreach (var floor in floors) floor.Invalidate();
            int before = Constructed(floors);
            Need(before == 0, "Cold sample already has constructed surfaces");
            long allocBefore = GC.GetAllocatedBytesForCurrentThread();
            long start = System.Diagnostics.Stopwatch.GetTimestamp();
            float coldHeight = RoaAuthoredWalkFloor.HeightAt(x, z, baseline);
            long end = System.Diagnostics.Stopwatch.GetTimestamp();
            long coldAllocated = GC.GetAllocatedBytesForCurrentThread() - allocBefore;
            int after = Constructed(floors);

            const int warmCalls = 64;
            var warmHeights = new float[warmCalls];
            allocBefore = GC.GetAllocatedBytesForCurrentThread();
            double coldMs = (end - start) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
            long warmStart = System.Diagnostics.Stopwatch.GetTimestamp();
            for (int i = 0; i < warmCalls; i++) warmHeights[i] = RoaAuthoredWalkFloor.HeightAt(x, z, baseline);
            long warmEnd = System.Diagnostics.Stopwatch.GetTimestamp();
            long warmAllocated = GC.GetAllocatedBytesForCurrentThread() - allocBefore;
            Need(warmHeights.All(h => h == coldHeight), "Warm query changed height");
            Need(Constructed(floors) == after, "Warm queries constructed extra surfaces");

            // Reference allocations and reflection checks are outside timed spans.
            float expected = Oracle(floors, x, z, baseline, out int hits);
            Need(Mathf.Abs(coldHeight - expected) <= .0001f, name + " native triangle mismatch: " + coldHeight + " != " + expected);
            return new JObject
            {
                ["name"] = name, ["x"] = x, ["z"] = z, ["baseline"] = baseline,
                ["coldHeightAtMs"] = coldMs, ["coldThreadAllocatedBytes"] = coldAllocated,
                ["surfacesBefore"] = before, ["surfacesAfter"] = after,
                ["queryIndexesAfter"] = QueryIndexes(floors),
                ["warmCalls"] = warmCalls,
                ["warmLoopMs"] = (warmEnd - warmStart) * 1000.0 / System.Diagnostics.Stopwatch.Frequency,
                ["warmThreadAllocatedBytes"] = warmAllocated,
                ["height"] = coldHeight, ["oracleHeight"] = expected, ["oracleHitFloors"] = hits
            };
        }

        public static void Run()
        {
            Need(Application.isBatchMode && !EditorApplication.isPlayingOrWillChangePlaymode, "Isolated Edit batch only");
            Need(Surface != null && Sampler != null && Registry != null && Enable != null && Disable != null, "Floor diagnostic contract changed");
            Need(Registered() == 0, "Existing floor registrations; use an isolated batch process");
            for (int i = 0; i < SceneManager.sceneCount; i++)
                Need(!SceneManager.GetSceneAt(i).isDirty, "Refusing to replace a dirty scene");
            var setup = EditorSceneManager.GetSceneManagerSetup();
            string sceneHash = Hash(ScenePath);
            var floors = Array.Empty<RoaAuthoredWalkFloor>();
            var report = new JObject
            {
                ["status"] = "FAIL", ["scene"] = ScenePath, ["sceneSHA256"] = sceneHash,
                ["scope"] = "Native Edit batch CPU diagnostic. Cold span is only HeightAt; managed thread allocation includes timestamp bookkeeping. Not WebGL FPS. First sample may include JIT; second invalidated sample repeats construction with warm code. Oracle and surface counting are excluded.",
                ["samples"] = new JArray()
            };
            Exception failure = null;
            using var previews = KromkaNpcPreview.SuspendForAudit();
            try
            {
                var scene = EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
                floors = scene.GetRootGameObjects().SelectMany(r => r.GetComponentsInChildren<RoaAuthoredWalkFloor>())
                    .Where(f => f.isActiveAndEnabled).ToArray();
                Need(floors.Length > 0, "Saved city has no authored floors");
                foreach (var floor in floors) { floor.Invalidate(); Enable.Invoke(floor, null); }
                Need(Registered() == floors.Length, "Floor registration differs from saved active floors");
                report["activeFloors"] = floors.Length;
                report["meshFloors"] = floors.Count(f => f.GetComponent<MeshFilter>()?.sharedMesh != null);
                var samples = (JArray)report["samples"];
                samples.Add(Sample(floors, "origin-first", 0, 0));
                samples.Add(Sample(floors, "origin-reinvalidated", 0, 0));
                samples.Add(Sample(floors, "west-gate-reinvalidated", -61, 1));
                Need(Hash(ScenePath) == sceneHash, "Saved city file changed during diagnostic");
                report["status"] = "PASS";
            }
            catch (Exception ex) { failure = ex; report["error"] = ex.ToString(); }
            finally
            {
                foreach (var floor in floors) if (floor != null) Disable.Invoke(floor, null);
                try
                {
                    Need(Registered() == 0, "Diagnostic left active floor registrations");
                    if (setup.Length > 0 && setup.All(s => !string.IsNullOrEmpty(s.path))) EditorSceneManager.RestoreSceneManagerSetup(setup);
                    else EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
                }
                catch (Exception ex) { failure ??= ex; report["status"] = "FAIL"; report["cleanupError"] = ex.ToString(); }
                Directory.CreateDirectory(Path.GetDirectoryName(Output));
                File.WriteAllText(Output, report.ToString());
            }
            if (failure != null) throw new InvalidOperationException("Cold authored floor diagnostic failed; see " + Output, failure);
            Debug.Log("[ROA] Cold authored floor diagnostic PASS: " + Output);
        }
    }
}
#endif
