using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Exact floor-query and finger-pose checks for crowd CPU optimizations.</summary>
    public static class RoaFpsCostProbe
    {
        static void Need(bool ok, string message) { if (!ok) throw new InvalidOperationException(message); }
        // Non-ExecuteAlways behaviours do not receive enable callbacks in edit
        // mode. Exercise the same lifecycle entry points explicitly in this probe.
        static void Lifecycle(RoaAuthoredWalkFloor floor, bool enabled) => typeof(RoaAuthoredWalkFloor)
            .GetMethod(enabled ? "OnEnable" : "OnDisable", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(floor, null);
        sealed class Floor
        {
            public RoaAuthoredWalkFloor Marker;
            public RoaMeshSurfaceHeight Surface;
            public void Refresh()
            {
                var filter = Marker.GetComponent<MeshFilter>();
                Surface = filter.sharedMesh == null ? null : new RoaMeshSurfaceHeight(
                    filter.sharedMesh.vertices.Select(Marker.transform.TransformPoint).ToArray(), filter.sharedMesh.triangles);
            }
        }
        static float Reference(List<Floor> floors, Vector2 p, float ground)
        {
            foreach (var f in floors)
                if (f.Marker != null && f.Marker.isActiveAndEnabled && f.Surface != null
                    && f.Surface.TryHeight(p.x, p.y, out float h)) ground = Mathf.Max(ground, h);
            return ground;
        }
        static JObject CompareFloors(List<Floor> floors, int seed)
        {
            var random = new System.Random(seed); var points = new List<Vector2>();
            foreach (var f in floors.Where(f => f.Surface != null))
            {
                var b = f.Surface.Bounds;
                foreach (float x in new[] { b.min.x - .00002f, b.min.x, b.center.x, b.max.x, b.max.x + .00002f })
                foreach (float z in new[] { b.min.z - .00002f, b.min.z, b.center.z, b.max.z, b.max.z + .00002f })
                    points.Add(new Vector2(x, z));
            }
            for (int i = 0; i < 6000; i++) points.Add(new Vector2((float)random.NextDouble() * 400 - 200, (float)random.NextDouble() * 400 - 200));
            foreach (Vector2 p in points)
            foreach (float ground in new[] { -3f, 0f, 2.5f })
            {
                float expected = Reference(floors, p, ground), actual = RoaAuthoredWalkFloor.HeightAt(p.x, p.y, ground);
                Need(expected == actual, "Floor height changed at " + p + ": " + expected + " -> " + actual);
            }
            var watch = System.Diagnostics.Stopwatch.StartNew(); double sum = 0;
            foreach (Vector2 p in points) sum += Reference(floors, p, 0);
            double scanMs = watch.Elapsed.TotalMilliseconds; watch.Restart();
            foreach (Vector2 p in points) sum -= RoaAuthoredWalkFloor.HeightAt(p.x, p.y, 0);
            double indexedMs = watch.Elapsed.TotalMilliseconds;
            Need(Math.Abs(sum) < .001, "Benchmark queried different surfaces");
            return new JObject { ["floors"] = floors.Count, ["exactQueries"] = points.Count * 3,
                ["scanMs"] = scanMs, ["indexedMs"] = indexedMs };
        }
        static JObject CheckFloors()
        {
            var floors = new List<Floor>(); var ownedMeshes = new List<Mesh>();
            var root = new GameObject("Synthetic authored floors");
            try
            {
                for (int i = 0; i < 128; i++)
                {
                    var go = new GameObject("Floor " + i); go.transform.SetParent(root.transform);
                    go.transform.position = new Vector3((i % 16 - 8) * 16, i % 5 * .7f, (i / 16 - 4) * 16);
                    go.transform.rotation = Quaternion.Euler(i % 3 * 3, i % 4 * 23, i % 2 * 4);
                    var mesh = new Mesh { name = "Sloping floor with triangle hole" };
                    mesh.vertices = new[] { new Vector3(-5, 0, -4), new Vector3(5, .3f, -4), new Vector3(-5, .1f, 4), new Vector3(5, .6f, 4) };
                    mesh.triangles = i % 7 == 0 ? new[] { 0, 2, 1 } : new[] { 0, 2, 1, 1, 2, 3 };
                    ownedMeshes.Add(mesh); go.AddComponent<MeshFilter>().sharedMesh = mesh;
                    var f = new Floor { Marker = go.AddComponent<RoaAuthoredWalkFloor>() }; Lifecycle(f.Marker, true); f.Refresh(); floors.Add(f);
                }
                // Two layers at one point must keep the highest containing floor.
                floors[1].Marker.transform.position = floors[0].Marker.transform.position + Vector3.up * 3;
                floors[1].Marker.Invalidate(); floors[1].Refresh();
                var result = new JObject { ["initial"] = CompareFloors(floors, 1) };
                floors[0].Marker.enabled = false; floors[2].Marker.gameObject.SetActive(false);
                Lifecycle(floors[0].Marker, false); Lifecycle(floors[2].Marker, false);
                floors[3].Marker.transform.position += new Vector3(25, 4, -12); floors[3].Marker.Invalidate(); floors[3].Refresh();
                result["disabledAndMoved"] = CompareFloors(floors, 2);
                floors[0].Marker.enabled = true; floors[2].Marker.gameObject.SetActive(true);
                Lifecycle(floors[0].Marker, true); Lifecycle(floors[2].Marker, true);
                var empty = new GameObject("Late mesh"); empty.transform.SetParent(root.transform);
                var filter = empty.AddComponent<MeshFilter>(); var late = new Floor { Marker = empty.AddComponent<RoaAuthoredWalkFloor>() };
                Lifecycle(late.Marker, true);
                late.Refresh(); floors.Add(late); RoaAuthoredWalkFloor.HeightAt(0, 0, 0);
                filter.sharedMesh = ownedMeshes[0]; late.Refresh();
                Need(RoaAuthoredWalkFloor.HeightAt(0, 0, -3) == Reference(floors, Vector2.zero, -3), "Late mesh was not discovered");
                result["reactivatedAndLateMesh"] = CompareFloors(floors, 3);
                Lifecycle(floors[4].Marker, false); UnityEngine.Object.DestroyImmediate(floors[4].Marker.gameObject);
                result["destroyed"] = CompareFloors(floors, 4);
                var vertices = ownedMeshes[5].vertices;
                for (int i = 0; i < vertices.Length; i++) vertices[i].y += 2;
                ownedMeshes[5].vertices = vertices; floors[5].Marker.Invalidate(); floors[5].Refresh();
                var huge = new GameObject("Large fallback floor"); huge.transform.SetParent(root.transform);
                huge.transform.position = new Vector3(3000, 7, -3000); huge.transform.localScale = new Vector3(128, 1, 128);
                huge.AddComponent<MeshFilter>().sharedMesh = ownedMeshes[6];
                var large = new Floor { Marker = huge.AddComponent<RoaAuthoredWalkFloor>() }; Lifecycle(large.Marker, true); large.Refresh(); floors.Add(large);
                foreach (Vector2 p in new[] { new Vector2(3000, -3000), new Vector2(3600, -2500), new Vector2(4000, -2000),
                    new Vector2(floors[5].Surface.Bounds.center.x, floors[5].Surface.Bounds.center.z) })
                    Need(RoaAuthoredWalkFloor.HeightAt(p.x, p.y, -3) == Reference(floors, p, -3), "Mesh edit or large-floor fallback changed height");
                result["meshEditAndLargeFloor"] = "PASS";
                return result;
            }
            finally
            {
                foreach (var floor in floors) if (floor.Marker != null) Lifecycle(floor.Marker, false);
                UnityEngine.Object.DestroyImmediate(root);
                foreach (var mesh in ownedMeshes) UnityEngine.Object.DestroyImmediate(mesh);
            }
        }
        static JObject CheckFingers()
        {
            int checkedJoints = 0; long allocated = 0;
            foreach (bool left in new[] { false, true })
            {
                var root = new GameObject("Finger cache probe");
                try
                {
                    root.transform.rotation = Quaternion.Euler(12, left ? 73 : -41, 9);
                    var hand = new GameObject("Hand").transform; hand.SetParent(root.transform, false);
                    Transform[] Chain(string name, float x)
                    {
                        var bones = new Transform[3]; Transform parent = hand;
                        for (int i = 0; i < 3; i++)
                        {
                            bones[i] = new GameObject(name + i).transform; bones[i].SetParent(parent, false);
                            bones[i].localPosition = new Vector3(i == 0 ? x : 0, 0, .035f);
                            bones[i].localRotation = Quaternion.Euler(2 + i * 4, 7, -3);
                            parent = bones[i];
                        }
                        return bones;
                    }
                    var index = Chain("Index", -.018f); var fingers = Chain("Finger", .015f); var thumb = Chain("Thumb", -.03f);
                    var bones = root.GetComponentsInChildren<Transform>();
                    var bind = bones.ToDictionary(b => b, b => b.localToWorldMatrix);
                    var grip = new RoaHandGrip(hand, left, bind, index, fingers, thumb); Need(grip.Ready, "Invalid test grip");
                    var joints = index.Concat(fingers).Concat(thumb).ToArray();
                    var forceCold = typeof(RoaHandGrip).GetField("_hasFingerPose", BindingFlags.Instance | BindingFlags.NonPublic);
                    foreach (RoaFingerPose pose in Enum.GetValues(typeof(RoaFingerPose)))
                    foreach (float radius in new[] { .004f, .012f, .03f, .07f })
                    {
                        forceCold.SetValue(grip, false); grip.ApplyFingers(pose, radius);
                        Quaternion[] expected = joints.Select(t => t.localRotation).ToArray();
                        grip.ApplyFingers(pose == RoaFingerPose.Wrap ? RoaFingerPose.Loose : RoaFingerPose.Wrap, radius + .01f);
                        for (int repeat = 0; repeat < 4; repeat++)
                        {
                            foreach (var joint in joints) joint.localRotation = Quaternion.Euler(repeat * 31, 89, -44);
                            grip.ApplyFingers(pose, radius);
                            for (int i = 0; i < joints.Length; i++)
                            {
                                Need(Quaternion.Angle(expected[i], joints[i].localRotation) < .06f, "Cached grip changed a joint"); checkedJoints++;
                            }
                        }
                    }
                    grip.ApplyFingers(RoaFingerPose.Loose, .03f);
                    long before = GC.GetAllocatedBytesForCurrentThread();
                    for (int i = 0; i < 1000; i++) grip.ApplyFingers(RoaFingerPose.Loose, .03f);
                    allocated += GC.GetAllocatedBytesForCurrentThread() - before;
                }
                finally { UnityEngine.Object.DestroyImmediate(root); }
            }
            Need(allocated == 0, "Repeated hand poses allocated managed memory");
            return new JObject { ["checkedJoints"] = checkedJoints, ["warmPoseAllocatedBytes"] = allocated };
        }
        public static void Run()
        {
            if (!Application.isBatchMode) throw new InvalidOperationException("Run in an isolated batch editor; this probe opens temporary scenes");
            if (EditorApplication.isPlayingOrWillChangePlaymode) throw new InvalidOperationException("Start outside Play");
            var report = new JObject();
            string output = Environment.GetEnvironmentVariable("ROA_FPS_PROBE_OUTPUT") ?? "Temp/FpsCostProbe.json";
            try
            {
                EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
                report["syntheticFloors"] = CheckFloors(); report["fingers"] = CheckFingers();
                var scene = EditorSceneManager.OpenScene("Assets/Scenes/Kromka/Locations/sluiceCity.unity");
                var floors = scene.GetRootGameObjects().SelectMany(go => go.GetComponentsInChildren<RoaAuthoredWalkFloor>())
                    .Where(f => f.isActiveAndEnabled).Select(f => new Floor { Marker = f }).ToList();
                foreach (var floor in floors) { Lifecycle(floor.Marker, true); floor.Refresh(); }
                Need(floors.Count > 10, "Authored city floors did not load");
                try { report["authoredCity"] = CompareFloors(floors, 5); }
                finally { foreach (var floor in floors) Lifecycle(floor.Marker, false); }
                report["status"] = "PASS";
            }
            catch (Exception error) { report["status"] = "FAIL"; report["error"] = error.ToString(); throw; }
            finally
            {
                File.WriteAllText(output, report.ToString());
                EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            }
        }
        public static void RunAndBuild() { Run(); RoaCrowdPlayerProbeBuild.Build(); }
    }
}
