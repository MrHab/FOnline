#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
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
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Saved bindings and lifecycle proof against original scalar height math.</summary>
    public static class RoaBakedAuthoredFloorProbe
    {
        const string ScenePath = "Assets/Scenes/Kromka/Locations/sluiceCity.unity";
        static string Output => Environment.GetEnvironmentVariable("ROA_BAKED_FLOOR_PROBE_OUTPUT")
            ?? "Logs/CisternPrewarm/baked-floor/report.json";
        const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        static readonly FieldInfo Surface = typeof(RoaAuthoredWalkFloor).GetField("surface", Hidden);
        static readonly FieldInfo Vertices = Surface?.FieldType.GetField("vertices", Hidden);
        static readonly FieldInfo Reader = Surface?.FieldType.GetField("packedReader", Hidden);
        static readonly FieldInfo Registry = typeof(RoaAuthoredWalkFloor).GetField("ActiveFloors", BindingFlags.Static | BindingFlags.NonPublic);
        static void Need(bool ok, string why) { if (!ok) throw new InvalidOperationException(why); }
        static int Bits(float value) => BitConverter.SingleToInt32Bits(value);
        static int Registered() => ((IEnumerable)Registry.GetValue(null)).Cast<object>().Count();
        static void Lifecycle(RoaAuthoredWalkFloor f, bool on) => typeof(RoaAuthoredWalkFloor)
            .GetMethod(on ? "OnEnable" : "OnDisable", Hidden).Invoke(f, null);
        static RoaWorldMapPackedHeightIndex[] Readers(IEnumerable<RoaAuthoredWalkFloor> floors) => floors
            .Where(f => f != null).Select(f => Surface.GetValue(f)).Where(s => s != null)
            .Select(s => Reader.GetValue(s) as RoaWorldMapPackedHeightIndex).Where(r => r != null).ToArray();
        static string Hash(string path)
        {
            using var sha = SHA256.Create();
            return BitConverter.ToString(sha.ComputeHash(File.ReadAllBytes(path))).Replace("-", "").ToLowerInvariant();
        }
        sealed class Reference
        {
            public RoaAuthoredWalkFloor Floor;
            public RoaMeshSurfaceHeight Oracle;
            public Vector2[] Points;
            public void Refresh()
            {
                var mesh = Floor.GetComponent<MeshFilter>().sharedMesh;
                var vertices = mesh.vertices.Select(Floor.transform.TransformPoint).ToArray();
                var indices = mesh.triangles;
                Oracle = new RoaMeshSurfaceHeight(vertices, indices);
                var b = Oracle.Bounds;
                var points = new List<Vector2>();
                foreach (float x in new[] { b.min.x - .00002f, b.min.x, b.center.x, b.max.x, b.max.x + .00002f })
                foreach (float z in new[] { b.min.z - .00002f, b.min.z, b.center.z, b.max.z, b.max.z + .00002f })
                    points.Add(new Vector2(x, z));
                for (int i = 0; i < vertices.Length; i += Math.Max(1, vertices.Length / 64))
                    points.Add(new Vector2(vertices[i].x, vertices[i].z));
                for (int i = 0; i < indices.Length; i += 3 * Math.Max(1, indices.Length / 192))
                {
                    Vector3 p = (vertices[indices[i]] + vertices[indices[i + 1]] + vertices[indices[i + 2]]) / 3;
                    points.Add(new Vector2(p.x, p.z));
                }
                var random = new System.Random(7281);
                for (int i = 0; i < 64; i++) points.Add(new Vector2(
                    b.min.x + (float)random.NextDouble() * b.size.x, b.min.z + (float)random.NextDouble() * b.size.z));
                Points = points.ToArray();
            }
        }
        static int Compare(List<Reference> references, string label)
        {
            int count = 0;
            foreach (var item in references.Where(r => r.Floor != null))
            foreach (Vector2 p in item.Points)
            foreach (float baseline in new[] { -10000f, 0f, 3f })
            {
                float expected = baseline;
                foreach (var r in references)
                    if (r.Floor != null && r.Floor.isActiveAndEnabled && r.Oracle.TryHeight(p.x, p.y, out float h)) expected = Mathf.Max(expected, h);
                float actual = RoaAuthoredWalkFloor.HeightAt(p.x, p.y, baseline);
                Need(Bits(actual) == Bits(expected), label + " exact height mismatch at " + p + ": " + actual + " != " + expected);
                count++;
            }
            return count;
        }
        static JObject TimedQuery(RoaAuthoredWalkFloor[] floors, string label)
        {
            int readersBefore = RoaWorldMapPackedHeightIndex.LiveReaders;
            long start = System.Diagnostics.Stopwatch.GetTimestamp();
            float height = RoaAuthoredWalkFloor.HeightAt(0, 0, -10000);
            long end = System.Diagnostics.Stopwatch.GetTimestamp();
            var snapshots = floors.Select(f => Surface.GetValue(f)).Where(s => s != null).ToArray();
            return new JObject { ["label"] = label, ["height"] = height,
                ["heightAtMs"] = (end - start) * 1000.0 / System.Diagnostics.Stopwatch.Frequency,
                ["snapshotObjects"] = snapshots.Length,
                ["vertexSnapshots"] = snapshots.Count(s => Vertices.GetValue(s) != null),
                ["packedReadersOpened"] = RoaWorldMapPackedHeightIndex.LiveReaders - readersBefore,
                ["packedReadersOnFloors"] = Readers(floors).Length };
        }
        static void DisableAll(IEnumerable<RoaAuthoredWalkFloor> floors, int initialReaders)
        {
            var old = Readers(floors);
            foreach (var f in floors) if (f != null) Lifecycle(f, false);
            Need(old.All(r => r.IsDisposed), "Disable did not dispose every opened reader");
            Need(RoaWorldMapPackedHeightIndex.LiveReaders == initialReaders, "Reader count did not return to initial value");
            Need(Registered() == 0, "Floors remain registered after cleanup");
        }
        static void Bind(RoaAuthoredWalkFloor floor, List<TextAsset> assets)
        {
            var mesh = floor.GetComponent<MeshFilter>().sharedMesh;
            var baked = RoaAuthoredWalkFloorBaker.BakeSnapshot(mesh, floor.transform);
            var asset = new TextAsset(new ReadOnlySpan<byte>(baked.Bytes)) { hideFlags = HideFlags.DontSave };
            assets.Add(asset);
            floor.SetBakedIndex(asset, mesh, baked.LocalToWorld, baked.Bounds, baked.Fingerprint);
            RoaAuthoredWalkFloorBaker.ValidateBinding(floor);
        }
        static JObject BuildReject(Action validate, string label, string expectedMessage)
        {
            int readersBefore = RoaWorldMapPackedHeightIndex.LiveReaders;
            string rejection = null;
            try { validate(); }
            catch (InvalidOperationException ex) { rejection = ex.Message; }
            Need(rejection != null && rejection.IndexOf(expectedMessage, StringComparison.OrdinalIgnoreCase) >= 0,
                label + " was not rejected by the expected build guard: " + rejection);
            Need(RoaWorldMapPackedHeightIndex.LiveReaders == readersBefore, label + " build guard leaked readers");
            return new JObject { ["case"] = label, ["rejected"] = true, ["reason"] = rejection, ["readerLeak"] = false };
        }
        static JObject MissingRequiredBinding(Scene scene, RoaAuthoredWalkFloor floor)
        {
            TextAsset asset = floor.BakedIndex; Mesh mesh = floor.BakedSourceMesh;
            Matrix4x4 matrix = floor.BakedLocalToWorld; Bounds bounds = floor.BakedBounds;
            string fingerprint = floor.BakedFingerprint;
            try
            {
                floor.SetBakedIndex(null, null, default, default, null);
                // A completely unbound component tests required-Stvor admission,
                // not merely validation of an otherwise present partial binding.
                var version = typeof(RoaAuthoredWalkFloor).GetField("bindingVersion", Hidden);
                Need(version != null, "Missing binding version contract"); version.SetValue(floor, 0);
                Need(floor.BindingVersion == 0 && floor.BakedIndex == null && floor.BakedSourceMesh == null
                    && string.IsNullOrEmpty(floor.BakedFingerprint), "Fixture is not fully unbound");
                Need(scene.path == RoaAuthoredWalkFloorBaker.StvorScene, "Required-Stvor negative has wrong scene path");
                return BuildReject(() => RoaAuthoredWalkFloorBaker.ValidateScene(scene), "required Stvor missing binding", "missing/stale source binding");
            }
            finally { floor.SetBakedIndex(asset, mesh, matrix, bounds, fingerprint); }
        }
        static JObject CorruptBinding(Reference item, List<Reference> all, List<TextAsset> assets, bool queryTime)
        {
            var floor = item.Floor; var mesh = floor.GetComponent<MeshFilter>().sharedMesh;
            var baked = RoaAuthoredWalkFloorBaker.BakeSnapshot(mesh, floor.transform);
            byte[] bytes = (byte[])baked.Bytes.Clone();
            if (queryTime)
            {
                int start = BitConverter.ToInt32(bytes, 7 * 4), count = BitConverter.ToInt32(bytes, 8 * 4);
                Need(start >= RoaWorldMapPackedHeightIndex.PackedHeaderWords && count > 0, "Unexpected negative fixture packed layout");
                // Keep header and fingerprint unchanged. Do not rehash corrupt data.
                // Every native triangle is poisoned so the selected containing one fails at query time.
                for (int i = 0; i < count; i++) Buffer.BlockCopy(BitConverter.GetBytes(int.MaxValue), 0, bytes, (start + i) * 4, 4);
            }
            else Buffer.BlockCopy(BitConverter.GetBytes(0), 0, bytes, 0, 4);
            var asset = new TextAsset(new ReadOnlySpan<byte>(bytes)) { hideFlags = HideFlags.DontSave }; assets.Add(asset);
            var v = mesh.vertices; var t = mesh.triangles;
            Vector3 p = (floor.transform.TransformPoint(v[t[0]]) + floor.transform.TransformPoint(v[t[1]]) + floor.transform.TransformPoint(v[t[2]])) / 3;
            int initial = RoaWorldMapPackedHeightIndex.LiveReaders;
            bool rejected = false;
            if (queryTime)
            {
                using var proofReader = RoaWorldMapPackedHeightIndex.Open(asset, baked.Fingerprint);
                try { proofReader.TryHeight(p.x, p.z, out _); } catch (InvalidOperationException) { rejected = true; }
                Need(rejected, "Valid-header corrupt triangle must fail specifically during TryHeight");
            }
            else
            {
                try { using var proofReader = RoaWorldMapPackedHeightIndex.Open(asset, baked.Fingerprint); }
                catch (InvalidOperationException) { rejected = true; }
                Need(rejected, "Malformed header was admitted");
            }
            Need(RoaWorldMapPackedHeightIndex.LiveReaders == initial, "Negative reader fixture leaked");
            floor.SetBakedIndex(asset, mesh, baked.LocalToWorld, baked.Bounds, baked.Fingerprint);
            JObject buildRejection = BuildReject(() => RoaAuthoredWalkFloorBaker.ValidateBinding(floor),
                queryTime ? "valid header corrupt triangles" : "corrupt packed header", "checksum");
            int before = RoaWorldMapPackedHeightIndex.LiveReaders;
            var expectedLogs = new List<string>();
            void Log(string message, string stack, LogType type)
            {
                if (type == LogType.Error || type == LogType.Exception || type == LogType.Assert) expectedLogs.Add(message);
            }
            float actual = 0, repeated = 0;
            Application.logMessageReceived += Log;
            try
            {
                actual = RoaAuthoredWalkFloor.HeightAt(p.x, p.z, -10000);
                repeated = RoaAuthoredWalkFloor.HeightAt(p.x, p.z, -10000);
            }
            finally { Application.logMessageReceived -= Log; }
            float expected = -10000;
            foreach (var r in all)
                if (r.Floor != null && r.Floor.isActiveAndEnabled && r.Oracle.TryHeight(p.x, p.z, out float h)) expected = Mathf.Max(expected, h);
            Need(Bits(actual) == Bits(expected) && Bits(repeated) == Bits(expected), "Corrupt binding did not return exact native fallback height");
            Need(expectedLogs.Count == 1 && expectedLogs[0].StartsWith("[ROA] Authored floor bake rejected at " + floor.name + ":"), "Missing, repeated or unrelated negative-case diagnostic");
            Need(Readers(new[] { floor }).Length == 0 && RoaWorldMapPackedHeightIndex.LiveReaders == before, "Rejected runtime reader leaked");
            return new JObject { ["stage"] = queryTime ? "TryHeight" : "Open", ["exactFallback"] = true,
                ["readerLeak"] = false, ["expectedDiagnostic"] = expectedLogs[0], ["buildGuard"] = buildRejection };
        }

        public static void Run()
        {
            Need(Application.isBatchMode && !EditorApplication.isPlayingOrWillChangePlaymode, "Isolated Edit batch required");
            Need(Surface != null && Reader != null && Vertices != null && Registry != null, "Floor reflection contract changed");
            Need(Registered() == 0, "Existing active floor registry");
            for (int i = 0; i < SceneManager.sceneCount; i++) Need(!SceneManager.GetSceneAt(i).isDirty, "Refusing dirty scene replacement");
            var setup = EditorSceneManager.GetSceneManagerSetup();
            var ownedFloors = new List<RoaAuthoredWalkFloor>();
            var ownedMeshes = new List<Mesh>(); var ownedAssets = new List<TextAsset>();
            GameObject syntheticRoot = null;
            int initialReaders = RoaWorldMapPackedHeightIndex.LiveReaders;
            string sceneHash = Hash(ScenePath);
            var report = new JObject { ["status"] = "FAIL", ["sceneSHA256"] = sceneHash,
                ["scope"] = "Saved baked bindings and exact scalar height oracle in Edit batch. Timings cover HeightAt only; reference construction and assertions are excluded. No WebGL FPS claim." };
            Exception failure = null;
            using var previews = KromkaNpcPreview.SuspendForAudit();
            try
            {
                var scene = EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
                var floors = scene.GetRootGameObjects().SelectMany(r => r.GetComponentsInChildren<RoaAuthoredWalkFloor>()).Where(f => f.isActiveAndEnabled).ToArray();
                Need(floors.Length == 38, "Expected current 38 saved floors; inspect scene changes explicitly");
                foreach (var f in floors) { Need(f.BakedIndex != null, "Bake saved city before this probe: " + f.name); Lifecycle(f, true); ownedFloors.Add(f); }
                var fresh = TimedQuery(floors, "savedFreshPacked"); report["fresh"] = fresh;
                Need((int)fresh["snapshotObjects"] == 38 && (int)fresh["vertexSnapshots"] == 0 && (int)fresh["packedReadersOpened"] > 0, "Fresh saved query did not use packed bindings");
                var refs = floors.Select(f => new Reference { Floor = f }).ToList();
                foreach (var r in refs) { RoaAuthoredWalkFloorBaker.ValidateBinding(r.Floor); r.Refresh(); }
                report["savedPackedExactQueries"] = Compare(refs, "saved packed");
                report["missingRequiredBindingBuildGuard"] = MissingRequiredBinding(scene, floors[0]);
                var oldReaders = Readers(floors);
                DisableAll(floors, initialReaders);
                foreach (var f in floors) Lifecycle(f, true);
                report["savedReenabledExactQueries"] = Compare(refs, "saved reenabled");
                Need(Readers(floors).Length > 0 && Readers(floors).All(r => !oldReaders.Contains(r)), "Reenabled floor did not reopen fresh readers");
                oldReaders = Readers(floors);
                foreach (var f in floors) f.Invalidate();
                Need(oldReaders.All(r => r.IsDisposed), "Invalidate leaked readers");
                var fallback = TimedQuery(floors, "savedInvalidatedFallback"); report["fallback"] = fallback;
                Need((int)fallback["vertexSnapshots"] == 38 && (int)fallback["packedReadersOnFloors"] == 0, "Invalidate reused stale saved binding");
                Need(Bits((float)fresh["height"]) == Bits((float)fallback["height"]), "Fresh/fallback origin heights differ");
                report["savedFallbackExactQueries"] = Compare(refs, "saved fallback");
                DisableAll(floors, initialReaders);
                foreach (var f in floors) Lifecycle(f, true);
                var permanent = TimedQuery(floors, "savedInvalidatedThenReenabled"); report["permanentInvalidation"] = permanent;
                Need((int)permanent["vertexSnapshots"] == 38 && (int)permanent["packedReadersOnFloors"] == 0, "Disable/enable resurrected invalidated binding");
                DisableAll(floors, initialReaders);
                Need(Hash(ScenePath) == sceneHash, "Saved city changed");

                syntheticRoot = new GameObject("Owned baked floor proof");
                syntheticRoot.transform.rotation = Quaternion.Euler(7, 19, -4);
                var synthetic = new List<Reference>();
                for (int i = 0; i < 4; i++)
                {
                    var go = new GameObject("tilted-mirrored-hole-" + i); go.transform.SetParent(syntheticRoot.transform, false);
                    go.transform.localPosition = new Vector3(i * 13, 2 + i, 10);
                    go.transform.localRotation = Quaternion.Euler(13 + i * 3, 29 * i, -7);
                    go.transform.localScale = new Vector3(i % 2 == 0 ? 1.2f : -1.2f, .8f, 1.4f);
                    var mesh = new Mesh { name = "Owned floor native source" };
                    mesh.vertices = new[] { new Vector3(-4, 0, -3), new Vector3(4, .3f, -3), new Vector3(-4, .1f, 3), new Vector3(4, .7f, 3) };
                    mesh.triangles = i % 2 == 0 ? new[] { 0, 2, 1, 1, 2, 3 } : new[] { 0, 2, 1 };
                    ownedMeshes.Add(mesh); go.AddComponent<MeshFilter>().sharedMesh = mesh;
                    var floor = go.AddComponent<RoaAuthoredWalkFloor>(); ownedFloors.Add(floor);
                    Bind(floor, ownedAssets); Lifecycle(floor, true);
                    var r = new Reference { Floor = floor }; r.Refresh(); synthetic.Add(r);
                }
                report["syntheticPackedExactQueries"] = Compare(synthetic, "tilted/mirrored/hole packed");
                Need(Readers(synthetic.Select(r => r.Floor)).Length == 4, "Synthetic bindings were not opened");
                var changed = synthetic[0];
                var previousReader = Readers(new[] { changed.Floor }).Single();
                changed.Floor.Invalidate(); Need(previousReader.IsDisposed, "Mutation invalidation did not dispose reader");
                var changedMesh = changed.Floor.GetComponent<MeshFilter>().sharedMesh;
                var changedVertices = changedMesh.vertices;
                for (int i = 0; i < changedVertices.Length; i++) changedVertices[i].y += 2;
                changedMesh.vertices = changedVertices; changed.Refresh();
                report["inPlaceMutationBuildGuard"] = BuildReject(() => RoaAuthoredWalkFloorBaker.ValidateBinding(changed.Floor),
                    "in-place source geometry mutation", "world bounds changed");
                report["inPlaceMutationExactQueries"] = Compare(synthetic, "in-place mesh edit after Invalidate");
                Need(Readers(new[] { changed.Floor }).Length == 0 && Vertices.GetValue(Surface.GetValue(changed.Floor)) != null, "Mutated floor did not use native fallback");
                Lifecycle(changed.Floor, false); Lifecycle(changed.Floor, true);
                report["mutatedReenableExactQueries"] = Compare(synthetic, "mutated disable/enable");
                Need(Readers(new[] { changed.Floor }).Length == 0, "Mutated reenabled floor reused old bake");

                var moved = synthetic[1];
                var movedReader = Readers(new[] { moved.Floor }).Single();
                Lifecycle(moved.Floor, false); Need(movedReader.IsDisposed, "Move disable leaked reader");
                moved.Floor.transform.position += new Vector3(2, 1, -1); Lifecycle(moved.Floor, true); moved.Refresh();
                report["movedTransformBuildGuard"] = BuildReject(() => RoaAuthoredWalkFloorBaker.ValidateBinding(moved.Floor),
                    "changed transform", "world transform changed");
                report["matrixMismatchExactQueries"] = Compare(synthetic, "changed transform without matching bake");
                Need(Readers(new[] { moved.Floor }).Length == 0, "Matrix mismatch admitted stale binding");

                var negative = synthetic[3];
                report["malformedHeader"] = CorruptBinding(negative, synthetic, ownedAssets, false);
                report["malformedTriangle"] = CorruptBinding(negative, synthetic, ownedAssets, true);

                var destroyed = synthetic[2];
                var destroyedReader = Readers(new[] { destroyed.Floor }).Single();
                typeof(RoaAuthoredWalkFloor).GetMethod("OnDestroy", Hidden).Invoke(destroyed.Floor, null);
                Need(destroyedReader.IsDisposed, "Destroy leaked packed reader");
                Object.DestroyImmediate(destroyed.Floor.gameObject); synthetic.Remove(destroyed);
                report["destroyExactQueries"] = Compare(synthetic, "destroyed floor absent");
                DisableAll(synthetic.Select(r => r.Floor), initialReaders);
                Need(Hash(ScenePath) == sceneHash, "Saved city changed during synthetic proof");
                report["status"] = "PASS";
            }
            catch (Exception ex) { failure = ex; report["error"] = ex.ToString(); }
            finally
            {
                try
                {
                    DisableAll(ownedFloors, initialReaders);
                    if (syntheticRoot != null) Object.DestroyImmediate(syntheticRoot);
                    foreach (var mesh in ownedMeshes) if (mesh != null) Object.DestroyImmediate(mesh);
                    foreach (var asset in ownedAssets) if (asset != null) Object.DestroyImmediate(asset);
                    if (setup.Length > 0 && setup.All(s => !string.IsNullOrEmpty(s.path))) EditorSceneManager.RestoreSceneManagerSetup(setup);
                    else EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
                }
                catch (Exception ex) { failure ??= ex; report["status"] = "FAIL"; report["cleanupError"] = ex.ToString(); }
                string output = Path.GetFullPath(Output); Directory.CreateDirectory(Path.GetDirectoryName(output)); File.WriteAllText(output, report.ToString());
            }
            if (failure != null) throw new InvalidOperationException("Baked floor proof failed: " + Output, failure);
            Debug.Log("[ROA] Baked authored floors PASS: " + Output);
        }
    }
}
#endif
