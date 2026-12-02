#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Native wall measurement and, after plan acceptance, scoped perimeter authoring.</summary>
    public static partial class RoaStvorQuarantineWalls
    {
        const string Work = "D:/FOnline-work-runtime/stvor-quarantine-walls";
        const string AssetRoot = "Assets/Synty/PolygonApocalypse/Prefabs";
        static JObject V(Vector3 p) => new JObject { ["x"] = p.x, ["y"] = p.y, ["z"] = p.z };
        static JObject B(Bounds b) => new JObject { ["min"] = V(b.min), ["max"] = V(b.max), ["size"] = V(b.size) };
        static string Sha(string file) { using var sha = SHA256.Create(); return BitConverter.ToString(sha.ComputeHash(File.ReadAllBytes(file))).Replace("-", "").ToLowerInvariant(); }
        static string Node(Transform node, Transform root) => node == root ? "." : AnimationUtility.CalculateTransformPath(node, root);
        static Bounds BoundsOf(IEnumerable<Vector3> points)
        {
            var vertices = points.ToArray();
            if (vertices.Length == 0) throw new InvalidOperationException("Native candidate has no mesh vertices");
            var bounds = new Bounds(vertices[0], Vector3.zero);
            foreach (var p in vertices.Skip(1)) bounds.Encapsulate(p);
            return bounds;
        }
        static JObject DescribeCollider(Collider collider, Transform root)
        {
            var data = new JObject { ["node"] = Node(collider.transform, root), ["type"] = collider.GetType().Name,
                ["enabled"] = collider.enabled, ["isTrigger"] = collider.isTrigger, ["worldBounds"] = B(collider.bounds),
                ["position"] = V(collider.transform.position), ["rotationEuler"] = V(collider.transform.eulerAngles),
                ["lossyScale"] = V(collider.transform.lossyScale) };
            if (collider is BoxCollider box) { data["center"] = V(box.center); data["size"] = V(box.size); }
            else if (collider is SphereCollider sphere) { data["center"] = V(sphere.center); data["radius"] = sphere.radius; }
            else if (collider is CapsuleCollider capsule) { data["center"] = V(capsule.center); data["radius"] = capsule.radius; data["height"] = capsule.height; data["direction"] = capsule.direction; }
            else if (collider is MeshCollider mesh) { data["mesh"] = mesh.sharedMesh == null ? null : mesh.sharedMesh.name; data["convex"] = mesh.convex; }
            return data;
        }
        [MenuItem("Realm of Ashes/Stvor/Measure native quarantine wall modules (read only)")]
        public static void MeasureMenu()
        {
            Directory.CreateDirectory(Work);
            try
            {
                if (EditorApplication.isPlayingOrWillChangePlaymode) throw new InvalidOperationException("Native measurement requires edit mode");
                var savedScenes = Enumerable.Range(0, UnityEngine.SceneManagement.SceneManager.sceneCount)
                    .Select(i => UnityEngine.SceneManagement.SceneManager.GetSceneAt(i))
                    .Select(scene => new { scene.path, scene.isDirty, hash = string.IsNullOrEmpty(scene.path) ? null : Sha(scene.path) }).ToArray();
                var paths = AssetDatabase.FindAssets("SM_Prop_Wall_Quarantine t:Prefab", new[] { AssetRoot })
                    .Select(AssetDatabase.GUIDToAssetPath)
                    .Where(path => Path.GetFileNameWithoutExtension(path).StartsWith("SM_Prop_Wall_Quarantine_", StringComparison.Ordinal))
                    .OrderBy(path => path, StringComparer.Ordinal).ToArray();
                if (paths.Length == 0) throw new InvalidOperationException("Native quarantine wall family is missing");
                var preview = EditorSceneManager.NewPreviewScene();
                var modules = new JArray();
                try
                {
                    foreach (string path in paths)
                    {
                        var source = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                        var instance = (GameObject)PrefabUtility.InstantiatePrefab(source, preview);
                        try
                        {
                            // Preserve every source local TRS. No imported asset or instance is resized.
                            var nativeVertices = new List<Vector3>();
                            var allVertices = new List<Vector3>();
                            var renderers = new JArray();
                            var meshes = new JArray();
                            foreach (var renderer in instance.GetComponentsInChildren<MeshRenderer>(true))
                            {
                                var filter = renderer.GetComponent<MeshFilter>();
                                if (filter == null || filter.sharedMesh == null) continue;
                                var mesh = filter.sharedMesh;
                                var vertices = mesh.vertices.Select(renderer.transform.TransformPoint).ToArray();
                                allVertices.AddRange(vertices);
                                if (renderer.enabled && renderer.gameObject.activeInHierarchy) nativeVertices.AddRange(vertices);
                                renderers.Add(new JObject { ["node"] = Node(renderer.transform, instance.transform), ["enabled"] = renderer.enabled,
                                    ["active"] = renderer.gameObject.activeInHierarchy, ["mesh"] = mesh.name,
                                    ["meshAsset"] = AssetDatabase.GetAssetPath(mesh), ["meshLocalBounds"] = B(mesh.bounds),
                                    ["actualVertexBounds"] = B(BoundsOf(vertices)), ["rendererBounds"] = B(renderer.bounds),
                                    ["vertices"] = vertices.Length, ["triangles"] = mesh.triangles.Length / 3,
                                    ["materials"] = new JArray(renderer.sharedMaterials.Select(material => material == null ? null : AssetDatabase.GetAssetPath(material))) });
                                meshes.Add(new JObject { ["node"] = Node(renderer.transform, instance.transform), ["mesh"] = mesh.name,
                                    ["verticesAuthoredSpace"] = new JArray(vertices.Select(V)), ["triangleIndices"] = new JArray(mesh.triangles) });
                            }
                            string name = Path.GetFileNameWithoutExtension(path);
                            string geometry = Work + "/geometry-" + name + ".json";
                            File.WriteAllText(geometry, new JObject { ["prefab"] = path, ["coordinateSpace"] = "Native prefab authored TRS in isolated identity preview scene; metres", ["meshes"] = meshes }.ToString());
                            modules.Add(new JObject { ["name"] = name, ["prefab"] = path, ["prefabSHA256"] = Sha(path),
                                ["authoredLocalPosition"] = V(source.transform.localPosition), ["authoredLocalRotation"] = V(source.transform.localEulerAngles),
                                ["authoredScale"] = V(source.transform.localScale), ["instanceScale"] = V(instance.transform.localScale),
                                ["renderedBounds"] = B(BoundsOf(nativeVertices)), ["allGeometryBounds"] = B(BoundsOf(allVertices)),
                                ["renderers"] = renderers,
                                ["colliders"] = new JArray(instance.GetComponentsInChildren<Collider>(true).Select(collider => DescribeCollider(collider, instance.transform))),
                                ["geometryFile"] = geometry, ["geometrySHA256"] = Sha(geometry) });
                        }
                        finally { Object.DestroyImmediate(instance); }
                    }
                }
                finally { EditorSceneManager.ClosePreviewScene(preview); }
                foreach (var before in savedScenes)
                {
                    var current = Enumerable.Range(0, UnityEngine.SceneManagement.SceneManager.sceneCount)
                        .Select(i => UnityEngine.SceneManagement.SceneManager.GetSceneAt(i)).First(scene => scene.path == before.path);
                    if (current.isDirty != before.isDirty || (!string.IsNullOrEmpty(before.path) && Sha(before.path) != before.hash))
                        throw new InvalidOperationException("Read-only inventory changed an open location scene");
                }
                File.WriteAllText(Work + "/inventory.json", new JObject { ["status"] = "MEASURED_READ_ONLY_NOT_PLACEMENT_ACCEPTED",
                    ["utc"] = DateTime.UtcNow.ToString("O"), ["nativeModuleCount"] = modules.Count, ["sceneFilesUnchanged"] = true,
                    ["nativeTransformsPreserved"] = true, ["modules"] = modules }.ToString());
                Debug.Log("[STVOR QUARANTINE WALLS] Read-only native measurements ready: " + modules.Count + " modules; no scene or location data saved");
            }
            catch (Exception error)
            {
                File.WriteAllText(Work + "/inventory.json", new JObject { ["status"] = "FAIL", ["error"] = error.ToString() }.ToString());
                Debug.LogException(error);
            }
        }
    }
}
#endif
