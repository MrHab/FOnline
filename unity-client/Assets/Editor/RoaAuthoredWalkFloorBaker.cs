#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Exact world-space floor snapshots; independent of map publication and render materials.</summary>
    public sealed class RoaAuthoredWalkFloorBaker : IProcessSceneWithReport
    {
        public const string StvorScene = "Assets/Scenes/Kromka/Locations/sluiceCity.unity";
        const string OutputRoot = "Assets/Art/Kromka/AuthoredFloorHeightIndices";
        public sealed class Result
        {
            public byte[] Bytes;
            public Bounds Bounds;
            public string Fingerprint;
            public Matrix4x4 LocalToWorld;
        }
        static void Need(bool condition, string message)
        { if (!condition) throw new InvalidOperationException("Authored floor bake: " + message); }
        static int Bits(float value) => BitConverter.SingleToInt32Bits(value);
        public static bool SameMatrix(Matrix4x4 a, Matrix4x4 b)
        {
            for (int i = 0; i < 16; i++) if (Bits(a[i]) != Bits(b[i])) return false;
            return true;
        }
        public static bool SameBounds(Bounds a, Bounds b)
        {
            for (int i = 0; i < 3; i++)
                if (Bits(a.center[i]) != Bits(b.center[i]) || Bits(a.extents[i]) != Bits(b.extents[i])) return false;
            return true;
        }
        static Mesh Snapshot(Mesh source, Transform frame, out Matrix4x4 matrix)
        {
            Need(source != null && frame != null && source.isReadable, "a readable source mesh and actual Transform are required");
            matrix = frame.localToWorldMatrix;
            for (int i = 0; i < 16; i++) Need(RoaWorldMapPackedHeightIndex.Finite(matrix[i]), "nonfinite source transform");
            var vertices = source.vertices;
            Need(vertices.Length > 0, "empty source vertices");
            // Must match the scalar runtime snapshot. Bulk TransformPoints and
            // Matrix4x4.MultiplyPoint can round differently in transformed parents.
            for (int i = 0; i < vertices.Length; i++)
            {
                vertices[i] = frame.TransformPoint(vertices[i]);
                Need(RoaWorldMapPackedHeightIndex.Finite(vertices[i].x)
                    && RoaWorldMapPackedHeightIndex.Finite(vertices[i].y)
                    && RoaWorldMapPackedHeightIndex.Finite(vertices[i].z), "nonfinite world vertex");
            }
            var indices = source.triangles;
            Need(indices.Length % 3 == 0, "incomplete source triangle");
            foreach (int index in indices) Need((uint)index < (uint)vertices.Length, "source triangle index out of range");
            var bounds = new Bounds(vertices[0], Vector3.zero);
            for (int i = 1; i < vertices.Length; i++) bounds.Encapsulate(vertices[i]);
            var mesh = new Mesh { name = "AuthoredFloorWorldSnapshot", hideFlags = HideFlags.DontSave,
                indexFormat = IndexFormat.UInt32 };
            try
            {
                mesh.vertices = vertices;
                mesh.triangles = indices;
                mesh.bounds = bounds;
                Need(SameMatrix(matrix, frame.localToWorldMatrix), "transform changed during snapshot");
                return mesh;
            }
            catch { Object.DestroyImmediate(mesh); throw; }
        }
        public static Result BakeSnapshot(Mesh source, Transform frame)
        {
            Mesh world = null; TextAsset v4 = null;
            try
            {
                world = Snapshot(source, frame, out Matrix4x4 matrix);
                var indexed = RoaWorldMapMeshHeightIndexBaker.Bake(world);
                v4 = new TextAsset(new ReadOnlySpan<byte>(indexed.Bytes)) { hideFlags = HideFlags.DontSave };
                var packed = RoaWorldMapPackedHeightIndexBaker.Bake(world, v4, indexed.GeometryFingerprint);
                return new Result { Bytes = packed.Bytes, Bounds = world.bounds,
                    Fingerprint = packed.GeometryFingerprint, LocalToWorld = matrix };
            }
            finally { if (v4 != null) Object.DestroyImmediate(v4); if (world != null) Object.DestroyImmediate(world); }
        }
        public static void ValidateBinding(RoaAuthoredWalkFloor floor)
        {
            Need(floor != null, "missing floor");
            var source = floor.GetComponent<MeshFilter>()?.sharedMesh;
            Need(floor.BindingVersion == 1 && floor.BakedIndex != null && source != null
                && source == floor.BakedSourceMesh, "missing/stale source binding on " + floor.name);
            Mesh world = null;
            try
            {
                world = Snapshot(source, floor.transform, out Matrix4x4 matrix);
                Need(SameMatrix(matrix, floor.BakedLocalToWorld), "world transform changed on " + floor.name);
                Need(SameBounds(world.bounds, floor.BakedBounds), "world bounds changed on " + floor.name);
                string fingerprint = RoaWorldMapMeshHeightIndexBaker.GeometryFingerprint(world);
                Need(fingerprint == floor.BakedFingerprint, "world geometry changed on " + floor.name);
                RoaWorldMapPackedHeightIndexBaker.ValidatePayload(floor.BakedIndex.bytes);
                using var reader = RoaWorldMapPackedHeightIndex.Open(floor.BakedIndex, fingerprint);
                Need(SameBounds(reader.Bounds, world.bounds) && reader.VertexCount == world.vertexCount
                    && reader.TriangleCount == world.triangles.Length / 3, "packed geometry metadata differs on " + floor.name);
            }
            finally { if (world != null) Object.DestroyImmediate(world); }
        }
        static RoaAuthoredWalkFloor[] Floors(Scene scene) => scene.GetRootGameObjects()
            .SelectMany(root => root.GetComponentsInChildren<RoaAuthoredWalkFloor>(true)).ToArray();
        public static void ValidateScene(Scene scene)
        {
            var floors = Floors(scene);
            bool required = scene.path == StvorScene;
            if (required) Need(floors.Length > 0, "required Stvor floor coverage is empty");
            foreach (var floor in floors)
            {
                bool bound = floor.BindingVersion != 0 || floor.BakedIndex != null || floor.BakedSourceMesh != null
                    || !string.IsNullOrEmpty(floor.BakedFingerprint);
                if (required || bound) ValidateBinding(floor);
            }
        }
        public int callbackOrder => 91;
        public void OnProcessScene(Scene scene, BuildReport report)
        {
            if (!BuildPipeline.isBuildingPlayer || report == null) return;
            try { ValidateScene(scene); }
            catch (Exception error) { throw new BuildFailedException(error.Message); }
        }
        static string Hash(byte[] bytes)
        { using var hash = SHA256.Create(); return BitConverter.ToString(hash.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant(); }
        static SortedDictionary<string, JObject> ProtectedSceneState(Scene scene)
        {
            var rows = new SortedDictionary<string, JObject>(StringComparer.Ordinal);
            string PathOf(Transform frame) => frame.parent == null ? frame.name + "[" + frame.GetSiblingIndex() + "]"
                : PathOf(frame.parent) + "/" + frame.name + "[" + frame.GetSiblingIndex() + "]";
            void Add(Object value, string path)
            {
                var raw = JObject.Parse(EditorJsonUtility.ToJson(value));
                var state = (JObject)raw.DeepClone();
                string envelope = null;
                if (value is RoaAuthoredWalkFloor)
                {
                    // Unity 6 wraps editor-serialized MonoBehaviours. Fail closed
                    // on an unknown envelope instead of dropping a whole object.
                    JObject fields;
                    if (state.Count == 1 && state["MonoBehaviour"] is JObject body)
                    { fields = body; envelope = "MonoBehaviour"; }
                    else
                    { fields = state; envelope = "direct"; }
                    foreach (string field in new[] { "bakedIndex", "bakedSourceMesh", "bakedLocalToWorld", "bakedBounds", "bakedFingerprint", "bindingVersion" })
                        Need(fields.Remove(field), "serialized floor binding field is absent: " + envelope + "." + field);
                }
                rows.Add(value.GetEntityId().ToString(), new JObject { ["path"] = path,
                    ["type"] = value.GetType().FullName, ["bindingEnvelope"] = envelope, ["raw"] = raw, ["protected"] = state });
            }
            foreach (var root in scene.GetRootGameObjects())
            foreach (var frame in root.GetComponentsInChildren<Transform>(true))
            {
                string path = PathOf(frame);
                Add(frame.gameObject, path);
                foreach (var component in frame.GetComponents<Component>())
                {
                    Need(component != null, "missing script in authored scene");
                    Add(component, path);
                }
            }
            return rows;
        }
        static void ValidateProtectedSceneState(SortedDictionary<string, JObject> before,
            SortedDictionary<string, JObject> after, string output, JObject report)
        {
            var differences = new JArray();
            foreach (string id in before.Keys.Union(after.Keys).OrderBy(id => id, StringComparer.Ordinal))
            {
                before.TryGetValue(id, out JObject a); after.TryGetValue(id, out JObject b);
                if (a == null || b == null || !JToken.DeepEquals(a["protected"], b["protected"])
                    || !JToken.DeepEquals(a["path"], b["path"]) || !JToken.DeepEquals(a["type"], b["type"]))
                    differences.Add(new JObject { ["entityId"] = id, ["before"] = a?.DeepClone(), ["after"] = b?.DeepClone() });
            }
            var floor = before.FirstOrDefault(row => row.Value["bindingEnvelope"]?.Type == JTokenType.String);
            if (floor.Value != null && after.TryGetValue(floor.Key, out JObject current))
                report["bindingSerializationWitness"] = new JObject { ["before"] = floor.Value.DeepClone(), ["after"] = current.DeepClone() };
            report["protectedSceneObjectCount"] = before.Count;
            report["nonBindingDifferenceCount"] = differences.Count;
            if (differences.Count == 0) return;
            report["nonBindingDifferences"] = differences.DeepClone();
            File.WriteAllText(System.IO.Path.Combine(output, "protected-scene-before.json"), JObject.FromObject(before).ToString() + "\n");
            File.WriteAllText(System.IO.Path.Combine(output, "protected-scene-after.json"), JObject.FromObject(after).ToString() + "\n");
            File.WriteAllText(System.IO.Path.Combine(output, "protected-scene-diff.json"), differences.ToString() + "\n");
            Need(false, "non-binding scene components, hierarchy or transforms changed; see protected-scene-diff.json");
        }

        [MenuItem("Realm of Ashes/Stvor/Bake exact authored floor height indices")]
        public static void BakeSavedStvor()
        {
            Need(!EditorApplication.isPlayingOrWillChangePlaymode, "stop Play before saving floor bindings");
            for (int i = 0; i < SceneManager.sceneCount; i++) Need(!SceneManager.GetSceneAt(i).isDirty, "an open scene has unsaved changes");
            var setup = EditorSceneManager.GetSceneManagerSetup();
            string output = Environment.GetEnvironmentVariable("ROA_FLOOR_BAKE_OUTPUT")
                ?? Path.Combine("Logs/CisternPrewarm", "floor-bake-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(output);
            var evidence = new JObject { ["status"] = "RUNNING", ["scene"] = StvorScene, ["floors"] = new JArray() };
            byte[] before = File.ReadAllBytes(StvorScene);
            File.WriteAllBytes(Path.Combine(output, "before.unity"), before);
            evidence["sceneSHA256Before"] = Hash(before);
            using var previewSuspension = KromkaNpcPreview.SuspendForAudit();
            try
            {
                var scene = EditorSceneManager.OpenScene(StvorScene, OpenSceneMode.Single);
                var floors = Floors(scene);
                Need(floors.Length > 0, "saved Stvor contains no floors");
                var protectedBefore = ProtectedSceneState(scene);
                var sourceGeometry = floors.Select(f => f.GetComponent<MeshFilter>()?.sharedMesh).Distinct()
                    .ToDictionary(mesh => mesh, mesh => RoaWorldMapWebGlSceneBudget.ExactGeometryFingerprint(mesh));
                string sceneGuid = AssetDatabase.AssetPathToGUID(StvorScene);
                Need(!string.IsNullOrEmpty(sceneGuid), "saved scene GUID missing");
                foreach (var floor in floors)
                {
                    var source = floor.GetComponent<MeshFilter>()?.sharedMesh;
                    Need(source != null, "saved floor mesh missing");
                    Need(AssetDatabase.TryGetGUIDAndLocalFileIdentifier(source, out string sourceGuid, out long sourceId), "saved floor mesh identity missing");
                    var identity = GlobalObjectId.GetGlobalObjectIdSlow(floor);
                    Need(identity.targetObjectId != 0 && identity.assetGUID.ToString() == sceneGuid, "saved floor component identity missing");
                    var baked = BakeSnapshot(source, floor.transform);
                    string path = OutputRoot + "/" + sceneGuid + "/" + identity.targetObjectId + "_" + baked.Fingerprint + ".bytes";
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    if (File.Exists(path)) Need(File.ReadAllBytes(path).SequenceEqual(baked.Bytes), "immutable generated asset differs: " + path);
                    else File.WriteAllBytes(path, baked.Bytes);
                    AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
                    var asset = AssetDatabase.LoadAssetAtPath<TextAsset>(path);
                    Need(asset != null, "packed asset import failed: " + path);
                    floor.SetBakedIndex(asset, source, baked.LocalToWorld, baked.Bounds, baked.Fingerprint);
                    EditorUtility.SetDirty(floor);
                    ValidateBinding(floor);
                    ((JArray)evidence["floors"]).Add(new JObject { ["name"] = floor.name,
                        ["componentLocalId"] = identity.targetObjectId.ToString(), ["sourceGuid"] = sourceGuid,
                        ["sourceLocalId"] = sourceId.ToString(), ["index"] = path, ["bytes"] = baked.Bytes.Length,
                        ["fingerprint"] = baked.Fingerprint, ["payloadSHA256"] = Hash(baked.Bytes) });
                }
                ValidateScene(scene);
                ValidateProtectedSceneState(protectedBefore, ProtectedSceneState(scene), output, evidence);
                foreach (var pair in sourceGeometry)
                    Need(pair.Key != null && RoaWorldMapWebGlSceneBudget.ExactGeometryFingerprint(pair.Key) == pair.Value,
                        "authored floor source mesh changed");
                evidence["nonBindingSceneStatePreserved"] = true;
                evidence["sourceGeometryPreserved"] = true;
                Need(Hash(File.ReadAllBytes(StvorScene)) == Hash(before), "saved scene changed during bake");
                EditorSceneManager.MarkSceneDirty(scene);
                Need(EditorSceneManager.SaveScene(scene), "saving Stvor bindings failed");
                evidence["sceneSHA256After"] = Hash(File.ReadAllBytes(StvorScene));
                evidence["floorCount"] = floors.Length;
                scene = EditorSceneManager.OpenScene(StvorScene, OpenSceneMode.Single);
                Need(Floors(scene).Length == floors.Length, "saved/reloaded floor coverage changed");
                ValidateScene(scene);
                evidence["savedReloadValidated"] = true;
                evidence["status"] = "PASS_BAKED_AND_VALIDATED";
            }
            catch (Exception error) { evidence["status"] = "FAIL"; evidence["error"] = error.ToString(); throw; }
            finally
            {
                try
                {
                    if (setup.Length > 0 && setup.All(item => !string.IsNullOrEmpty(item.path)))
                        EditorSceneManager.RestoreSceneManagerSetup(setup);
                    else EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
                }
                catch (Exception error) { evidence["status"] = "FAIL_RESTORE"; evidence["restoreError"] = error.ToString(); throw; }
                finally { File.WriteAllText(Path.Combine(output, "report.json"), evidence.ToString() + "\n"); }
            }
        }
    }
}
#endif
