#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json.Linq;
using Kromka.Authoring;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Actual saved-scene activation and exact source geometry; no server/bootstrap or world edits.</summary>
    [InitializeOnLoad]
    public static class RoaBorrowedSurfaceProbe
    {
        const string Key = "Roa.BorrowedSurfaceProbe";
        internal static string Output => SessionState.GetString(Key + ".output", "");
        static RoaBorrowedSurfaceProbe()
        {
            if (AssetDatabase.IsAssetImportWorkerProcess()) return;
            EditorApplication.playModeStateChanged += Changed;
            EditorApplication.update += Watchdog;
        }
        public static void RunBatch() => Run();
        [MenuItem("Realm of Ashes/Checks/Borrowed saved surface activation")]
        public static void Run()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode || BuildPipeline.isBuildingPlayer
                || EditorApplication.isCompiling || EditorApplication.isUpdating || SessionState.GetBool(Key, false))
                throw new InvalidOperationException("Saved-surface probe requires an idle owned Editor session.");
            var setup = EditorSceneManager.GetSceneManagerSetup();
            if (!Application.isBatchMode && (setup.Any(s => string.IsNullOrEmpty(s.path))
                || Enumerable.Range(0, SceneManager.sceneCount).Any(i => SceneManager.GetSceneAt(i).isDirty)))
                throw new InvalidOperationException("Save open scenes before the saved-surface probe.");
            string project = Directory.GetParent(Application.dataPath).FullName;
            string output = Path.Combine(project, "Library", "BorrowedSurfaceProbe", "run_" + DateTime.UtcNow.ToString("yyyyMMddTHHmmssfff"));
            Directory.CreateDirectory(output);
            SessionState.SetString(Key + ".output", output);
            SessionState.SetString(Key + ".setup", new JArray(setup.Where(s => !string.IsNullOrEmpty(s.path)).Select(s => new JObject {
                ["path"] = s.path, ["loaded"] = s.isLoaded, ["active"] = s.isActive })).ToString());
            SessionState.SetString(Key + ".startScene", AssetDatabase.GetAssetPath(EditorSceneManager.playModeStartScene));
            SessionState.SetInt(Key + ".leases", RoaBorrowedSurfaceHeight.LiveGeometryLeases);
            SessionState.SetFloat(Key + ".deadline", (float)EditorApplication.timeSinceStartup + 420);
            SessionState.SetBool(Key, true);
            try
            {
                File.WriteAllText(Path.Combine(output, "report.json"), new JObject {
                    ["status"] = "RUNNING_NOT_ACCEPTED", ["scope"] = "Actual Editor Play activation of saved settlement and patched z_10_13. Not matching-WebGL acceptance.",
                    ["serverStarted"] = false, ["savedSceneModified"] = false }.ToString());
                EditorSceneManager.playModeStartScene = null;
                EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
                EditorApplication.isPlaying = true;
            }
            catch (Exception error) { Finish(error, new JObject()); }
        }
        static void Changed(PlayModeStateChange state)
        {
            if (!SessionState.GetBool(Key, false)) return;
            if (state == PlayModeStateChange.EnteredPlayMode)
                EditorApplication.delayCall += () => {
                    if (SessionState.GetBool(Key, false) && EditorApplication.isPlaying)
                        new GameObject("OwnedBorrowedSurfaceProbe").AddComponent<RoaBorrowedSurfaceProbeDriver>().Begin();
                };
            if (state != PlayModeStateChange.EnteredEditMode) return;
            RestoreOwned();
        }
        static void RestoreOwned()
        {
            if (!SessionState.GetBool(Key, false)) return;
            string output = Output; bool restored = false;
            try
            {
                var report = JObject.Parse(File.ReadAllText(Path.Combine(output, "report.json")));
                if (report["status"]?.ToString() == "RUNNING_NOT_ACCEPTED")
                { report["status"] = "FAIL"; report["error"] = "Play was rejected/exited before the actual saved-scene probe completed."; }
                string start = SessionState.GetString(Key + ".startScene", "");
                EditorSceneManager.playModeStartScene = string.IsNullOrEmpty(start) ? null : AssetDatabase.LoadAssetAtPath<SceneAsset>(start);
                var setup = JArray.Parse(SessionState.GetString(Key + ".setup", "[]")).OfType<JObject>().Select(s => new SceneSetup {
                    path = s["path"].ToString(), isLoaded = s["loaded"].Value<bool>(), isActive = s["active"].Value<bool>() }).ToArray();
                if (setup.Length > 0) EditorSceneManager.RestoreSceneManagerSetup(setup);
                else EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
                restored = RoaBorrowedSurfaceHeight.LiveGeometryLeases == SessionState.GetInt(Key + ".leases", 0)
                    && RoaBorrowedSurfaceHeight.LiveOwnedNativeBytes == 0;
                report["restoration"] = new JObject { ["sceneSetupRestored"] = true, ["borrowedLeasesReturnedToBaseline"] = restored,
                    ["liveLeases"] = RoaBorrowedSurfaceHeight.LiveGeometryLeases, ["liveOwnedNativeBytes"] = RoaBorrowedSurfaceHeight.LiveOwnedNativeBytes };
                if (!restored) { report["status"] = "FAIL"; report["cleanupError"] = "Borrowed surface native resources leaked."; }
                File.WriteAllText(Path.Combine(output, "report.json"), report.ToString());
                bool pass = report["status"]?.ToString() == "PASS_SCOPED_EDITOR_SAVED_SURFACE";
                SessionState.SetBool(Key, false);
                if (Application.isBatchMode) EditorApplication.Exit(pass && restored ? 0 : 1);
            }
            catch (Exception error) { SessionState.SetBool(Key, false); Debug.LogException(error); if (Application.isBatchMode) EditorApplication.Exit(1); }
        }
        static void Watchdog()
        {
            if (SessionState.GetBool(Key, false) && EditorApplication.timeSinceStartup > SessionState.GetFloat(Key + ".deadline", float.MaxValue))
                Finish(new TimeoutException("Saved-surface probe exceeded its owned 420 second deadline."), new JObject());
        }
        internal static void Finish(Exception error, JObject report)
        {
            report["status"] = error == null ? "PASS_SCOPED_EDITOR_SAVED_SURFACE" : "FAIL";
            if (error != null) report["error"] = error.ToString();
            report["matchingWebGlFirstEntry"] = "NOT_RUN_ROOT_OWNS_LATER_ACCEPTANCE";
            report["serverStarted"] = false; report["savedSceneModified"] = false;
            File.WriteAllText(Path.Combine(Output, "report.json"), report.ToString());
            if (EditorApplication.isPlayingOrWillChangePlaymode) EditorApplication.isPlaying = false;
            else RestoreOwned();
        }
    }

    public sealed class RoaBorrowedSurfaceProbeDriver : MonoBehaviour
    {
        const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        delegate bool Query(float x, float z, out float height);
        readonly JObject _report = new JObject();
        public void Begin() { StartCoroutine(Run()); }
        static void Need(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
        IEnumerator Run()
        {
            _report["cases"] = new JArray();
            foreach (string id in new[] { "settlement", "z_10_13" })
            {
                if (RealmOfAshes.Game.RoaGameBootstrap.Active != null)
                { RoaBorrowedSurfaceProbe.Finish(new InvalidOperationException("Probe must not run a gameplay bootstrap/server connection."), _report); yield break; }
                string path = "Assets/Scenes/Kromka/Locations/" + id + ".unity";
                AsyncOperation load = null; Exception failure = null;
                int leasesBefore = RoaBorrowedSurfaceHeight.LiveGeometryLeases;
                try { load = EditorSceneManager.LoadSceneAsyncInPlayMode(path, new LoadSceneParameters(LoadSceneMode.Additive)); }
                catch (Exception error) { failure = error; }
                if (failure == null)
                {
                    while (!load.isDone) yield return null;
                    var scene = SceneManager.GetSceneByPath(path);
                    try { ((JArray)_report["cases"]).Add(AuditLoaded(scene, id)); }
                    catch (Exception error) { failure = error; }
                    var unload = SceneManager.UnloadSceneAsync(scene);
                    if (unload != null) while (!unload.isDone) yield return null;
                    if (RoaBorrowedSurfaceHeight.LiveGeometryLeases != leasesBefore || RoaBorrowedSurfaceHeight.LiveOwnedNativeBytes != 0)
                        failure = failure ?? new InvalidOperationException("Scene unload retained surface leases/index storage.");
                    RoaSectorSurface.ReleaseRuntimeProfiles();
                    GC.Collect();
                    yield return Resources.UnloadUnusedAssets();
                }
                File.WriteAllText(Path.Combine(RoaBorrowedSurfaceProbe.Output, "case-progress.json"), _report.ToString());
                if (failure != null) { RoaBorrowedSurfaceProbe.Finish(failure, _report); yield break; }
            }
            try { _report["syntheticArbitraryTopology"] = CheckArbitraryTopology(); }
            catch (Exception error) { RoaBorrowedSurfaceProbe.Finish(error, _report); yield break; }
            RoaBorrowedSurfaceProbe.Finish(null, _report);
        }
        static Query HeightQuery(RoaSectorSurface surface) => (Query)Delegate.CreateDelegate(typeof(Query), surface,
            typeof(RoaSectorSurface).GetMethod("TryMeshHeight", Hidden));
        static JObject Stats(RoaSectorSurface surface) => new JObject {
            ["cacheBuilds"] = surface.SurfaceCacheBuildCount, ["indexBuilds"] = surface.SurfaceIndexBuildCount,
            ["ownedManagedGeometryBytes"] = surface.SurfaceOwnedManagedGeometryBytes,
            ["ownedNativeIndexBytes"] = surface.SurfaceOwnedNativeBytes, ["maximumIndexBytes"] = surface.SurfaceMaximumIndexBytes,
            ["borrowedSourceBytesNotOwnedCopies"] = surface.SurfaceBorrowedSourceBytes,
            ["bufferIdentityChecks"] = surface.SurfaceBufferIdentityChecks, ["fullComparisonScans"] = surface.SurfaceFullComparisonScans };
        static JObject AuditLoaded(Scene scene, string id)
        {
            Need(scene.IsValid() && scene.isLoaded && Application.isPlaying, "Actual saved scene was not activated in Play.");
            var location = scene.GetRootGameObjects().SelectMany(r => r.GetComponentsInChildren<RoaUnityLocationScene>(true)).Single();
            var ground = location.GroundRenderer; var surface = ground.GetComponent<RoaSectorSurface>();
            Need(surface != null && surface.SurfaceCacheBuildCount > 0 && surface.Sector != null,
                "Actual saved RoaSectorSurface.OnEnable did not bind.");
            Need(surface.SurfaceOwnedManagedGeometryBytes == 0, "Saved runtime activation materialized managed geometry.");
            if (id == "z_10_13") Need(surface.Sector.surfacePatches?.Length > 0, "Real dam fixture is not an arbitrary patched surface.");
            var filter = ground.GetComponent<MeshFilter>(); Mesh original = filter.sharedMesh;
            Need(AssetDatabase.Contains(original), "Probe did not load the saved authored mesh.");
            string[] markerIds = scene.GetRootGameObjects().SelectMany(r => r.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true))
                .Select(m => m.StableObjectId).OrderBy(value => value, StringComparer.Ordinal).ToArray();
            var row = new JObject { ["id"] = id, ["actualSavedScenePlayActivation"] = true,
                ["meshAsset"] = AssetDatabase.GetAssetPath(original), ["vertices"] = original.vertexCount,
                ["afterActualOnEnable"] = Stats(surface), ["authorIdCount"] = markerIds.Length,
                ["oracleScope"] = "Probe-only managed reference arrays/index; they are not production cache memory." };
            Mesh fixture = null; Vector3 position = ground.transform.position;
            try
            {
                // Independent legacy oracle is explicitly materialized only in
                // this owned Editor probe, after real saved-runtime activation.
                var vertices = original.vertices; var indices = original.triangles;
                var frame = ground.transform.localToWorldMatrix;
                for (int i = 0; i < vertices.Length; i++) vertices[i] = frame.MultiplyPoint3x4(vertices[i]);
                var reference = new RoaMeshSurfaceHeight(vertices, indices);
                int segments = (int)typeof(RoaSectorSurface).GetField("_surfaceSegments", Hidden).GetValue(surface);
                bool patched = surface.Sector.surfacePatches?.Length > 0;
                var points = new List<Vector2>();
                for (int i = 0; i < 48; i++)
                {
                    int at = (int)((long)i * (indices.Length / 3 - 1) / 47) * 3;
                    Vector3 a = vertices[indices[at]], b = vertices[indices[at + 1]], c = vertices[indices[at + 2]];
                    Vector3 middle = (a + b + c) / 3; points.Add(new Vector2(middle.x, middle.z));
                    points.Add(new Vector2(a.x, a.z));
                }
                var query = HeightQuery(surface); int hits = 0;
                foreach (var p in points)
                {
                    bool expected = patched ? reference.TryHeight(p.x, p.y, out float h) : RegularReference(vertices, surface.Sector, segments, p.x, p.y, out h);
                    bool actual = query(p.x, p.y, out float value);
                    Need(expected == actual && (!expected || h.Equals(value)), "Exact saved geometry height differs at " + id + "/" + p);
                    if (actual) hits++;
                }
                Need(hits > 0, "Real saved surface parity had no contact hits.");
                row["exactHeightParityPoints"] = points.Count; row["validContacts"] = hits;
                row["legacyMinimumRetainedManagedGeometryAndTriangleQueryBytes"] = 24L * vertices.Length + 4L * indices.Length + 24L * (indices.Length / 3);
                RoaSectorSurface.Project(id, ground);
                int before = surface.SurfaceCacheBuildCount, indexBefore = surface.SurfaceIndexBuildCount;
                for (int i = 0; i < 3; i++) RoaSectorSurface.Project(id, ground);
                var timer = new System.Diagnostics.Stopwatch();
                long begin = GC.GetAllocatedBytesForCurrentThread(); timer.Start();
                for (int i = 0; i < 8; i++) RoaSectorSurface.Project(id, ground);
                timer.Stop(); long allocated = GC.GetAllocatedBytesForCurrentThread() - begin;
                double elapsed = timer.Elapsed.TotalMilliseconds;
                row["eightUnchangedRebinds"] = new JObject { ["milliseconds"] = elapsed,
                    ["measuredManagedBytes"] = allocated,
                    ["cacheRebuilds"] = surface.SurfaceCacheBuildCount - before, ["indexRebuilds"] = surface.SurfaceIndexBuildCount - indexBefore,
                    ["fullGeometryComparisonScans"] = surface.SurfaceFullComparisonScans };
                Need(surface.SurfaceCacheBuildCount == before && surface.SurfaceIndexBuildCount == indexBefore,
                    "Unchanged saved mesh rebuilt its cache/index.");
                Need(surface.SurfaceOwnedManagedGeometryBytes == 0 && surface.SurfaceFullComparisonScans == 0,
                    "Unchanged rebind copied/scanned full geometry.");
                Need(allocated == 0, "Unchanged saved surface Bind allocated managed memory after warmup.");
                begin = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < 128; i++) { var p = points[i % points.Count]; query(p.x, p.y, out _); }
                long queryAllocated = GC.GetAllocatedBytesForCurrentThread() - begin;
                Need(queryAllocated == 0, "Warm saved-surface height queries allocated managed memory.");
                row["warm128HeightQueryManagedBytes"] = queryAllocated;
                Need(surface.SurfaceOwnedNativeBytes <= surface.SurfaceMaximumIndexBytes, "Native block index exceeded its storage bound.");
                row["afterQueriesAndRebind"] = Stats(surface);

                fixture = Object.Instantiate(original); fixture.name = "OwnedSurfaceMutationFixture"; filter.sharedMesh = fixture;
                RoaSectorSurface.Project(id, ground); Need(surface.SurfaceCacheBuildCount == before + 1, "Mesh replacement did not invalidate.");
                var anchor = points.First(p => query(p.x, p.y, out _)); query(anchor.x, anchor.y, out float originalHeight);
                var changed = fixture.vertices; for (int i = 0; i < changed.Length; i++) changed[i].y += .5f;
                fixture.vertices = changed; fixture.RecalculateBounds(); RoaSectorSurface.Project(id, ground);
                Need(surface.SurfaceCacheBuildCount == before + 2, "Same-Mesh vertex edit did not detach/invalidate its borrowed snapshot.");
                Need(query(anchor.x, anchor.y, out float raised) && Mathf.Abs(raised - originalHeight - .5f) < .002f,
                    "Same-Mesh mutation did not change actual height.");
                var winding = fixture.triangles; int first = winding[0]; winding[0] = winding[1]; winding[1] = first;
                fixture.triangles = winding; RoaSectorSurface.Project(id, ground);
                Need(surface.SurfaceCacheBuildCount == before + 3, "Same-Mesh index-buffer edit did not invalidate.");
                ground.transform.position += Vector3.up * .7f; RoaSectorSurface.Project(id, ground);
                Need(surface.SurfaceCacheBuildCount == before + 4, "Terrain frame edit did not invalidate.");
                Need(query(anchor.x, anchor.y, out float moved) && Mathf.Abs(moved - raised - .7f) < .002f,
                    "Terrain frame movement did not change actual height.");
                row["meshReplacementInvalidated"] = true; row["sameMeshVertexAndIndexEditsInvalidated"] = true;
                row["worldFrameMovementChangesHeight"] = true;
            }
            finally
            {
                ground.transform.position = position; filter.sharedMesh = original;
                RoaSectorSurface.Project(id, ground);
                if (fixture != null) Object.Destroy(fixture);
            }
            int leases = RoaBorrowedSurfaceHeight.LiveGeometryLeases;
            surface.enabled = false;
            Need(surface.SurfaceOwnedNativeBytes == 0 && RoaBorrowedSurfaceHeight.LiveGeometryLeases < leases,
                "Disabling saved surface retained its read-only snapshot/index.");
            surface.enabled = true;
            Need(surface.SurfaceOwnedManagedGeometryBytes == 0 && surface.SurfaceCacheBuildCount > 0,
                "Re-enable did not restore actual saved borrowed height provider.");
            Need(markerIds.SequenceEqual(scene.GetRootGameObjects().SelectMany(r => r.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true))
                .Select(m => m.StableObjectId).OrderBy(value => value, StringComparer.Ordinal)), "Authored stable IDs changed.");
            row["disableReenableReleasedAndRestored"] = true; row["authorIdsPreserved"] = true;
            return row;
        }
        static bool RegularReference(Vector3[] vertices, RoaSectorSurface.Profile p, int segments, float x, float z, out float height)
        {
            height = 0; int side = segments + 1;
            int ix = Mathf.Clamp(Mathf.FloorToInt((x / p.width + .5f) * segments), 0, segments - 1), iz = Mathf.Clamp(Mathf.FloorToInt((z / p.depth + .5f) * segments), 0, segments - 1);
            for (int dz = -1; dz <= 1; dz++) for (int dx = -1; dx <= 1; dx++)
            {
                int cx = ix + dx, cz = iz + dz; if (cx < 0 || cz < 0 || cx >= segments || cz >= segments) continue;
                int a = cz * side + cx, b = a + 1, c = a + side, d = c + 1;
                if (Triangle(a, c, b, out height) || Triangle(b, c, d, out height)) return true;
            }
            return false;
            bool Triangle(int ia, int ib, int ic, out float h)
            {
                Vector3 a = vertices[ia], b = vertices[ib], c = vertices[ic]; float den = (b.z - c.z) * (a.x - c.x) + (c.x - b.x) * (a.z - c.z); h = 0;
                if (Mathf.Abs(den) < .0000001f) return false;
                float u = ((b.z - c.z) * (x - c.x) + (c.x - b.x) * (z - c.z)) / den, w = ((c.z - a.z) * (x - c.x) + (a.x - c.x) * (z - c.z)) / den;
                if (u < -.00001f || w < -.00001f || u + w > 1.00001f) return false;
                h = u * a.y + w * b.y + (1 - u - w) * c.y; return true;
            }
        }
        static JObject CheckArbitraryTopology()
        {
            var mesh = new Mesh { indexFormat = UnityEngine.Rendering.IndexFormat.UInt16 };
            int leases = RoaBorrowedSurfaceHeight.LiveGeometryLeases;
            try
            {
                mesh.vertices = new[] { new Vector3(-3, 2, -3), new Vector3(3, 2, -3), new Vector3(-3, 2, 3),
                    new Vector3(-3, 9, -3), new Vector3(3, 9, -3), new Vector3(-3, 9, 3),
                    new Vector3(10, 1, 10), new Vector3(11, 3, 10), new Vector3(10, 1, 11),
                    new Vector3(-1000, -30, -1000), new Vector3(1000, -35, -1000), new Vector3(-1000, -25, 1000),
                    new Vector3(20, 4, 20), new Vector3(20.0001f, 10, 20), new Vector3(20, 4, 24),
                    new Vector3(30, 1, 30), new Vector3(31, 3, 30), new Vector3(32, 1, 30) };
                mesh.normals = Enumerable.Repeat(Vector3.up, mesh.vertexCount).ToArray();
                int[] repeated = Enumerable.Range(0, 64).SelectMany(_ => new[] { 0, 2, 1 }).ToArray();
                // 64 local + 64 broad + 64 upper-layer + 3 small/thin/degenerate
                // triangles cross four blocks and both CSR candidate streams.
                mesh.subMeshCount = 6;
                mesh.SetIndices(repeated, MeshTopology.Triangles, 0);
                mesh.SetIndices(repeated, MeshTopology.Triangles, 1, true, 9);
                mesh.SetIndices(repeated, MeshTopology.Triangles, 2, true, 3);
                mesh.SetIndices(new[] { 0, 2, 1 }, MeshTopology.Triangles, 3, true, 6);
                mesh.SetIndices(new[] { 0, 2, 1 }, MeshTopology.Triangles, 4, true, 12);
                mesh.SetIndices(new[] { 0, 2, 1 }, MeshTopology.Triangles, 5, true, 15);
                var frame = Matrix4x4.TRS(new Vector3(7, -1, 4), Quaternion.Euler(0, 15, 0), new Vector3(1.2f, .8f, .9f));
                var world = mesh.vertices; for (int i = 0; i < world.Length; i++) world[i] = frame.MultiplyPoint3x4(world[i]);
                var legacy = new RoaMeshSurfaceHeight(world, mesh.triangles); int cases = 0;
                using (var reader = new RoaBorrowedSurfaceHeight(mesh, frame))
                {
                    foreach (var p in new[] { new Vector2(-2, -2), new Vector2(0, 0), new Vector2(2, 2),
                        new Vector2(-3, -3), new Vector2(-3.000005f, -3), new Vector2(10.1f, 10.1f), new Vector2(6, 6),
                        new Vector2(20.000025f, 20.5f), new Vector2(31, 30), new Vector2(-500, -700) })
                    {
                        Vector3 point = frame.MultiplyPoint3x4(new Vector3(p.x, 0, p.y));
                        bool expected = legacy.TryHeight(point.x, point.z, out float a), actual = reader.TryHeight(point.x, point.z, out float b);
                        Need(expected == actual && (!expected || a.Equals(b)), "Arbitrary holes/layers/baseVertex/edge parity differs."); cases++;
                    }
                    Vector3 at = frame.MultiplyPoint3x4(new Vector3(-2, 0, -2));
                    Need(reader.TryHeight(at.x, at.z, out float top) && top.Equals(frame.MultiplyPoint3x4(new Vector3(-2, 9, -2)).y),
                        "Highest containing layer was not retained.");
                    Need(reader.IndexedBlockCount > 1 && reader.BroadBlockCount > 0 && reader.LocalReferenceCount > 0,
                        "Fixture did not exercise multiple blocks and both local/broad streams.");
                    Need(reader.OwnedNativeBytes <= reader.MaximumIndexBytes && reader.OwnedManagedGeometryBytes == 0,
                        "Synthetic exact reader exceeded native storage/no managed geometry contracts.");
                    var relocatedTop = Enumerable.Range(0, 64).SelectMany(_ => new[] { 3, 5, 4 }).ToArray();
                    mesh.SetIndices(relocatedTop, MeshTopology.Triangles, 2, true, 3);
                    Need(!reader.Matches(mesh, frame), "Same-Mesh real topology change was not detected by snapshot identity.");
                    Need(reader.TryHeight(at.x, at.z, out float oldTop) && oldTop.Equals(top), "Held read-only snapshot changed underneath its owner.");
                }
                using (var updated = new RoaBorrowedSurfaceHeight(mesh, frame))
                {
                    Vector3 at = frame.MultiplyPoint3x4(new Vector3(-2, 0, -2));
                    Need(updated.TryHeight(at.x, at.z, out float now) && now.Equals(frame.MultiplyPoint3x4(new Vector3(-2, 2, -2)).y),
                        "Changed topology did not remove the old highest surface.");
                }
                Need(RoaBorrowedSurfaceHeight.LiveGeometryLeases == leases, "Synthetic reader leaked its snapshot.");
                return new JObject { ["status"] = "PASS_EXPLICIT_SYNTHETIC_FIXTURE", ["cases"] = cases,
                    ["holeLayerBaseVertexEdgeParity"] = true, ["multipleBlocksAndLocalBroadStreams"] = true,
                    ["thinAndDegenerateTriangles"] = true, ["nonIdentityFrame"] = true,
                    ["sameMeshTopologyChangesHighestLayer"] = true, ["notWorldGeometryAcceptance"] = true };
            }
            finally { Object.Destroy(mesh); }
        }
    }
}
#endif
