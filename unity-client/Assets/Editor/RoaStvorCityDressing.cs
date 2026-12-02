#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Kromka.Authoring;
using Kromka.EditorTools;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Measures native city dressing without changing the saved city or prefab assets.</summary>
    public static partial class RoaStvorCityDressing
    {
        const string ScenePath = "Assets/Scenes/Kromka/Locations/sluiceCity.unity";
        const string AssetRoot = "Assets/Synty/PolygonApocalypse/Prefabs";
        const string Work = "D:/FOnline-work-runtime/stvor-city-dressing";
        const string Owner = "StvorCityDressing";
        const string IdPrefix = "stvor_dress_";

        [MenuItem("Realm of Ashes/Stvor/Inventory native city dressing (read only)")]
        public static void Inventory()
        {
            RequireEditMode();
            string inputPath = Work + "/planPrefabCandidates.json";
            Need(File.Exists(inputPath), "Missing external prefab candidate list: " + inputPath);
            JToken input = JToken.Parse(File.ReadAllText(inputPath));
            var candidates = CandidateItems(input).ToArray();
            Need(candidates.Length > 0, "No prefab candidates were supplied");
            Directory.CreateDirectory(Work);
            var scene = EditorSceneManager.OpenPreviewScene(ScenePath);
            try
            {
                var location = scene.GetRootGameObjects().SelectMany(r => r.GetComponentsInChildren<RoaUnityLocationScene>(true)).Single();
                var groundFilter = location.GroundRenderer.GetComponent<MeshFilter>();
                Need(groundFilter != null && groundFilter.sharedMesh != null, "Missing saved indexed city ground");
                var ground = new RoaMeshSurfaceHeight(groundFilter.sharedMesh.vertices.Select(groundFilter.transform.TransformPoint).ToArray(), groundFilter.sharedMesh.triangles);
                var results = new JArray();
                foreach (var candidate in candidates)
                {
                    string name = candidate.Value<string>("prefab");
                    var result = new JObject { ["prefab"] = name, ["candidate"] = candidate.DeepClone() };
                    try { MeasureCandidate(scene, ground, candidate, result); result["status"] = "MEASURED"; }
                    catch (Exception error) { result["status"] = "ERROR"; result["error"] = error.Message; }
                    results.Add(result);
                }
                var report = new JObject
                {
                    ["status"] = "READ_ONLY_INVENTORY", ["scene"] = ScenePath, ["locationId"] = "sluiceCity",
                    ["input"] = inputPath, ["placementCoordinates"] = "x/z are actual rendered bounds centre; native root TRS is preserved under a yaw frame",
                    ["ground"] = B(ground.Bounds), ["candidates"] = results,
                    ["protectedScene"] = ProtectedInventory(location),
                    ["notes"] = new JArray("No city scene, data, terrain or prefab asset is saved.", "Ground range clips actual saved ground triangles to the conservative rendered AABB.", "Inventory ground seating alone does not approve feet contact, clearance or a tabletop placement.", "Unsupported MeshColliders require a measured walking slice during preparation; hollow buildings must retain their interior passages.")
                };
                File.WriteAllText(Work + "/inventory.json", report.ToString(Formatting.Indented) + "\n");
                Need(!results.OfType<JObject>().Any(r => r.Value<string>("status") == "ERROR"), "Some native candidates failed; inspect " + Work + "/inventory.json");
                Debug.Log("[STVOR DRESSING] Read-only native inventory: " + results.Count + " candidates; " + Work + "/inventory.json");
            }
            finally { EditorSceneManager.ClosePreviewScene(scene); }
        }

        static IEnumerable<JObject> CandidateItems(JToken input)
        {
            JArray list = input as JArray ?? input["prefabs"] as JArray ?? input["candidates"] as JArray;
            if (list != null)
            {
                foreach (var item in list)
                    yield return item.Type == JTokenType.String ? new JObject { ["prefab"] = item.Value<string>() } : (JObject)item.DeepClone();
                yield break;
            }
            foreach (var group in input["groups"] as JArray ?? new JArray())
                foreach (var item in group["items"] as JArray ?? new JArray()) yield return (JObject)item.DeepClone();
        }

        static string PrefabPath(string name)
        {
            Need(!string.IsNullOrWhiteSpace(name), "Candidate has no prefab name");
            var paths = AssetDatabase.FindAssets(name + " t:Prefab", new[] { AssetRoot }).Select(AssetDatabase.GUIDToAssetPath)
                .Where(p => string.Equals(Path.GetFileNameWithoutExtension(p), name, StringComparison.Ordinal)).ToArray();
            Need(paths.Length == 1, "Native prefab must resolve uniquely: " + name + " (" + paths.Length + ")");
            return paths[0];
        }

        static void MeasureCandidate(Scene scene, RoaMeshSurfaceHeight ground, JObject spec, JObject result)
        {
            string path = PrefabPath(spec.Value<string>("prefab"));
            var asset = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            var frame = new GameObject("ReadOnlyNativeMeasurement");
            SceneManager.MoveGameObjectToScene(frame, scene);
            try
            {
                var instance = (GameObject)PrefabUtility.InstantiatePrefab(asset, scene);
                instance.transform.SetParent(frame.transform, false);
                var original = instance.transform.localScale;
                result["path"] = path;
                result["nativeRootTRS"] = Trs(asset.transform);
                var baseVertices = RenderedVertices(instance);
                Need(baseVertices.Length > 0, "Native prefab has no enabled rendered mesh vertices: " + path);
                var nativeBounds = BoundsOf(baseVertices);
                result["nativeRendered"] = B(nativeBounds);
                result["renderedMeshCount"] = instance.GetComponentsInChildren<MeshRenderer>(true).Count(r => r.enabled && r.gameObject.activeInHierarchy);
                result["renderedVertexCount"] = baseVertices.Length;
                float yaw = spec.Value<float?>("yaw") ?? 0;
                frame.transform.rotation = Quaternion.Euler(0, yaw, 0);
                var turned = BoundsOf(RenderedVertices(instance));
                bool hasPosition = spec["x"] != null && spec["z"] != null;
                float x = spec.Value<float?>("x") ?? 0, z = spec.Value<float?>("z") ?? 0;
                frame.transform.position = new Vector3(x - turned.center.x, -turned.min.y, z - turned.center.z);
                var flat = BoundsOf(RenderedVertices(instance));
                result["centredGroundLevelRendered"] = B(flat);
                result["nativePoseAfterCentring"] = Trs(instance.transform);
                result["hasProposedPosition"] = hasPosition;
                result["fullFootprintGroundRangeAvailable"] = ground.TryHeightRange(flat.min.x, flat.max.x, flat.min.z, flat.max.z, out float low, out float high);
                if (result.Value<bool>("fullFootprintGroundRangeAvailable"))
                {
                    frame.transform.position += Vector3.up * high;
                    result["groundMinimum"] = low; result["groundMaximum"] = high;
                    result["conservativeMaximumFoundationDepth"] = high - low;
                    result["proposedGroundSeatedRendered"] = B(BoundsOf(RenderedVertices(instance)));
                    result["proposedFramePosition"] = V(frame.transform.position);
                    result["groundPlacementPossibleWithoutResizing"] = true;
                }
                else result["groundPlacementPossibleWithoutResizing"] = false;
                Physics.SyncTransforms();
                result["nativeColliders"] = new JArray(instance.GetComponentsInChildren<Collider>(true).Select(ColliderRecord));
                var placement = frame.AddComponent<RoaTerrainPlacement>(); placement.GroundOffset = result.Value<bool>("fullFootprintGroundRangeAvailable") ? high : 0;
                try
                {
                    var shapes = KromkaWalkCollision.Shapes(frame);
                    result["nativeWalkingShapes"] = KromkaWalkCollision.Parts(shapes, frame.transform.position, yaw * Mathf.Deg2Rad, Vector3.one);
                    result["nativeWalkingExportSupported"] = true;
                }
                catch (Exception error) { result["nativeWalkingExportSupported"] = false; result["nativeWalkingExportError"] = error.Message; }
                var seatedVertices = RenderedVertices(instance); float renderedBottom = BoundsOf(seatedVertices).min.y;
                result["lowerRenderedVertices"] = new JArray(seatedVertices.Where(v => v.y <= renderedBottom + .035f)
                    .GroupBy(v => Mathf.RoundToInt(v.x * 100) + ":" + Mathf.RoundToInt(v.z * 100)).Select(g => V(g.First())));
                Need(Vector3.Distance(instance.transform.localScale, original) < .000001f, "Inventory changed native scale");
                result["nativeScalePreserved"] = true;
            }
            finally { Object.DestroyImmediate(frame); }
        }

        static JArray ProtectedInventory(RoaUnityLocationScene location)
        {
            var records = new JArray();
            foreach (var marker in location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true).Where(m => !m.StableObjectId.StartsWith(IdPrefix, StringComparison.Ordinal)).OrderBy(m => m.StableObjectId, StringComparer.Ordinal))
            {
                var meshes = RenderedVertices(marker.gameObject);
                var row = new JObject { ["id"] = marker.StableObjectId, ["active"] = marker.gameObject.activeInHierarchy, ["position"] = V(marker.transform.position), ["blocksMovement"] = marker.BlocksMovement };
                if (meshes.Length > 0) row["rendered"] = B(BoundsOf(meshes));
                row["colliders"] = new JArray(marker.GetComponentsInChildren<Collider>(true).Where(c => c.enabled && !c.isTrigger).Select(ColliderRecord));
                records.Add(row);
            }
            return records;
        }

        static JObject ColliderRecord(Collider c)
        {
            var row = new JObject { ["name"] = c.name, ["type"] = c.GetType().Name, ["enabled"] = c.enabled, ["active"] = c.gameObject.activeInHierarchy, ["trigger"] = c.isTrigger, ["localTRS"] = Trs(c.transform), ["worldPosition"] = V(c.transform.position), ["worldEuler"] = V(c.transform.eulerAngles), ["worldLossyScale"] = V(c.transform.lossyScale) };
            if (c is BoxCollider box) { row["center"] = V(box.center); row["size"] = V(box.size); }
            else if (c is CapsuleCollider capsule) { row["center"] = V(capsule.center); row["radius"] = capsule.radius; row["height"] = capsule.height; row["direction"] = capsule.direction; }
            else if (c is SphereCollider sphere) { row["center"] = V(sphere.center); row["radius"] = sphere.radius; }
            else if (c is MeshCollider mesh) { row["mesh"] = AssetDatabase.GetAssetPath(mesh.sharedMesh); row["convex"] = mesh.convex; if (mesh.sharedMesh != null) row["actualMeshBounds"] = B(BoundsOf(mesh.sharedMesh.vertices.Select(mesh.transform.TransformPoint))); }
            if (c.enabled && c.gameObject.activeInHierarchy) row["worldBounds"] = B(c.bounds);
            return row;
        }

        static Vector3[] RenderedVertices(GameObject root) => root.GetComponentsInChildren<MeshRenderer>(true).Where(r => r.enabled && r.gameObject.activeInHierarchy)
            .SelectMany(r => { var f = r.GetComponent<MeshFilter>(); return f != null && f.sharedMesh != null ? f.sharedMesh.vertices.Select(f.transform.TransformPoint) : Enumerable.Empty<Vector3>(); }).ToArray();
        static Bounds BoundsOf(IEnumerable<Vector3> points)
        {
            using var e = points.GetEnumerator(); Need(e.MoveNext(), "No measured geometry"); var bounds = new Bounds(e.Current, Vector3.zero); while (e.MoveNext()) bounds.Encapsulate(e.Current); return bounds;
        }
        static JObject Trs(Transform t) => new JObject { ["localPosition"] = V(t.localPosition), ["localEuler"] = V(t.localEulerAngles), ["localScale"] = V(t.localScale) };
        static JObject V(Vector3 v) => new JObject { ["x"] = Math.Round(v.x, 5), ["y"] = Math.Round(v.y, 5), ["z"] = Math.Round(v.z, 5) };
        static JObject B(Bounds b) => new JObject { ["min"] = V(b.min), ["max"] = V(b.max), ["size"] = V(b.size), ["center"] = V(b.center) };
        static void Need(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
        static void RequireEditMode() { Need(!EditorApplication.isPlayingOrWillChangePlaymode, "Exit Play before city authoring"); }

    }
}
#endif
