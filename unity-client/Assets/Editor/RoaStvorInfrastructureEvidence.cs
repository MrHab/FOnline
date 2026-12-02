#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Kromka.Authoring;
using Kromka.EditorTools;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using UnityEditor;
using UnityEngine;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Exports measured saved geometry; never converts a proposal to acceptance.</summary>
    public static class RoaStvorInfrastructureEvidence
    {
        static JObject V(Vector3 p) => new JObject { ["x"] = p.x, ["y"] = p.y, ["z"] = p.z };
        static JObject P(Vector3 p) => new JObject { ["x"] = p.x, ["z"] = p.z };
        static bool HasMesh(MeshRenderer renderer)
        {
            var filter = renderer.GetComponent<MeshFilter>();
            return filter != null && filter.sharedMesh != null;
        }
        static string Sha(string file) { using (var h = SHA256.Create()) return BitConverter.ToString(h.ComputeHash(File.ReadAllBytes(file))).Replace("-", "").ToLowerInvariant(); }
        static IEnumerable<Vector3> Corners(Bounds bounds, Transform transform = null)
        {
            for (int i = 0; i < 8; i++)
            {
                var p = bounds.center + Vector3.Scale(bounds.extents, new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1));
                yield return transform == null ? p : transform.TransformPoint(p);
            }
        }
        static JArray Hull(IEnumerable<Vector3> points)
        {
            var sorted = points.Select(p => new Vector2(p.x, p.z)).Distinct().OrderBy(p => p.x).ThenBy(p => p.y).ToList();
            float Cross(Vector2 a, Vector2 b, Vector2 c) => (b.x - a.x) * (c.y - a.y) - (b.y - a.y) * (c.x - a.x);
            var hull = new List<Vector2>();
            foreach (var p in sorted) { while (hull.Count >= 2 && Cross(hull[hull.Count - 2], hull[hull.Count - 1], p) <= 0) hull.RemoveAt(hull.Count - 1); hull.Add(p); }
            int lower = hull.Count;
            for (int i = sorted.Count - 2; i >= 0; i--) { var p = sorted[i]; while (hull.Count > lower && Cross(hull[hull.Count - 2], hull[hull.Count - 1], p) <= 0) hull.RemoveAt(hull.Count - 1); hull.Add(p); }
            if (hull.Count > 1) hull.RemoveAt(hull.Count - 1);
            return new JArray(hull.Select(p => new JObject { ["x"] = p.x, ["z"] = p.y }));
        }
        public static void Write(string scenePath, string dataPath, string blueprintPath, RoaUnityLocationScene location)
        {
            if (location == null || location.gameObject.scene.isDirty || location.gameObject.scene.path != scenePath)
                throw new InvalidOperationException("Evidence requires the reopened saved location");
            var city = JObject.Parse(File.ReadAllText(dataPath)); var blueprint = JObject.Parse(File.ReadAllText(blueprintPath));
            var rows = ((JArray)city["objects"]).OfType<JObject>().ToDictionary(r => r.Value<string>("id"));
            var sources = new Dictionary<string, (string kind, JObject spec)>();
            foreach (string kind in new[] { "walls", "towers", "artifacts", "pedestrianRoutes", "aprons", "cables" })
                foreach (var spec in (blueprint[kind] as JArray ?? new JArray()).OfType<JObject>())
                    sources[spec.Value<string>("id")] = (kind == "pedestrianRoutes" ? "pedestrianRoute" : kind.Substring(0, kind.Length - 1), spec);
            var artifacts = new JArray();
            var groundFilter = location.GroundRenderer.GetComponent<MeshFilter>();
            var ground = new RoaMeshSurfaceHeight(groundFilter.sharedMesh);
            float minimumPavingOffset = float.PositiveInfinity, maximumPavingOffset = float.NegativeInfinity; int pavingSamples = 0;
            void CheckPavingPoint(Vector3 point)
            {
                var local = groundFilter.transform.InverseTransformPoint(point);
                if (!ground.TryHeight(local.x, local.z, out float h)) throw new InvalidOperationException("Paving leaves the saved ground: " + point);
                float height = groundFilter.transform.TransformPoint(new Vector3(local.x, h, local.z)).y;
                float offset = point.y - height;
                minimumPavingOffset = Mathf.Min(minimumPavingOffset, offset); maximumPavingOffset = Mathf.Max(maximumPavingOffset, offset); pavingSamples++;
            }
            foreach (var marker in location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true).Where(m => m.gameObject.activeInHierarchy && m.GameplayTags.Contains("stvor-infrastructure")).OrderBy(m => m.StableObjectId, StringComparer.Ordinal))
            {
                string id = marker.StableObjectId;
                if (!rows.TryGetValue(id, out JObject row)) throw new InvalidOperationException("Infrastructure marker has no authoritative row: " + id);
                sources.TryGetValue(id, out var source);
                var renderers = marker.GetComponentsInChildren<MeshRenderer>(true).Where(r => r.enabled && r.gameObject.activeInHierarchy && HasMesh(r)).ToArray();
                var points = renderers.SelectMany(r => Corners(r.localBounds, r.transform)).ToArray();
                if (points.Length == 0) throw new InvalidOperationException("Infrastructure marker has no saved render geometry: " + id);
                var bounds = new Bounds(points[0], Vector3.zero); foreach (var p in points) bounds.Encapsulate(p);
                var solid = new JArray(); var colliderBounds = new JArray();
                foreach (var collider in marker.GetComponentsInChildren<Collider>(true).Where(c => c.enabled && !c.isTrigger && c.gameObject.activeInHierarchy && c.GetComponentInParent<KromkaPlacedObjectAuthoring>() == marker))
                {
                    Vector3[] actual;
                    if (collider is BoxCollider box) actual = Corners(new Bounds(box.center, box.size), box.transform).ToArray();
                    else actual = Corners(collider.bounds).ToArray();
                    colliderBounds.Add(new JObject { ["min"] = V(collider.bounds.min), ["max"] = V(collider.bounds.max), ["type"] = collider.GetType().Name });
                }
                foreach (var shape in KromkaWalkCollision.Shapes(marker.gameObject))
                {
                    var polygon = new JArray();
                    if (shape.Round)
                    {
                        for (int i = 0; i < 24; i++) { double angle = i * Math.PI / 12; polygon.Add(new JObject { ["x"] = shape.X + Math.Cos(angle) * shape.Radius, ["z"] = shape.Z + Math.Sin(angle) * shape.Radius }); }
                    }
                    else
                    {
                        foreach (var corner in new[] { new Vector2(-1, -1), new Vector2(1, -1), new Vector2(1, 1), new Vector2(-1, 1) })
                        {
                            double x = corner.x * shape.SizeX / 2, z = corner.y * shape.SizeZ / 2;
                            polygon.Add(new JObject { ["x"] = shape.X + x * Math.Cos(shape.Yaw) + z * Math.Sin(shape.Yaw), ["z"] = shape.Z - x * Math.Sin(shape.Yaw) + z * Math.Cos(shape.Yaw) });
                        }
                    }
                    solid.Add(polygon);
                }
                var triangles = new JArray();
                bool engineeredWalk = source.kind == "pedestrianRoute" && source.spec?.Value<string>("surface") == "engineered-roadside-stairwalk";
                int engineeredSamples = 0; float minimumEngineeredClearance = float.PositiveInfinity;
                foreach (var floor in marker.GetComponentsInChildren<RoaAuthoredWalkFloor>(true))
                {
                    var mesh = floor.GetComponent<MeshFilter>()?.sharedMesh; if (mesh == null) continue;
                    var vertices = mesh.vertices; var indices = mesh.triangles;
                    for (int i = 0; i + 2 < indices.Length; i += 3)
                    {
                        var a = floor.transform.TransformPoint(vertices[indices[i]]); var b = floor.transform.TransformPoint(vertices[indices[i + 1]]); var c = floor.transform.TransformPoint(vertices[indices[i + 2]]);
                        var n = Vector3.Cross(b - a, c - a).normalized;
                        if (n.y > .0001f)
                        {
                            triangles.Add(new JArray(P(a), P(b), P(c)));
                            if (row.Value<string>("infrastructureKind") == "sidewalk" || row.Value<string>("infrastructureKind") == "apron")
                                foreach (var point in new[] { a, b, c, (a + b) / 2, (b + c) / 2, (c + a) / 2, (a + b + c) / 3 })
                                {
                                    if (!engineeredWalk) { CheckPavingPoint(point); continue; }
                                    var local = groundFilter.transform.InverseTransformPoint(point);
                                    if (!ground.TryHeight(local.x, local.z, out float h)) throw new InvalidOperationException("Engineered walkway leaves saved ground");
                                    float clearance = point.y - groundFilter.transform.TransformPoint(new Vector3(local.x, h, local.z)).y;
                                    if (clearance < -.002f) throw new InvalidOperationException("Engineered stairwalk is buried in saved ground at " + point);
                                    minimumEngineeredClearance = Mathf.Min(minimumEngineeredClearance, clearance); engineeredSamples++;
                                }
                        }
                    }
                }
                var record = new JObject { ["id"] = id, ["kind"] = row["infrastructureKind"] ?? source.spec?["kind"] ?? source.kind,
                    ["sourceKind"] = source.kind, ["sourceId"] = source.spec?.Value<string>("id") ?? id,
                    ["position"] = V(marker.transform.position), ["scale"] = V(marker.transform.localScale),
                    ["passable"] = !marker.BlocksMovement, ["footprintXZ"] = Hull(points),
                    ["rendererBounds"] = new JObject { ["min"] = V(bounds.min), ["max"] = V(bounds.max) },
                    ["solidFootprintsXZ"] = solid, ["colliderBounds"] = colliderBounds,
                    ["collisionParts"] = KromkaWorldSceneExporter.ExportedCollision(marker, row)["collisionParts"]?.DeepClone(), ["walkTrianglesXZ"] = triangles };
                if (engineeredWalk)
                    record["engineeredWalkingSurface"] = new JObject { ["samples"] = engineeredSamples, ["minimumClearanceAboveSavedGround"] = minimumEngineeredClearance,
                        ["source"] = "saved native floor triangle vertices, edges and centroids; separate actual support audit required" };
                var instances = new JArray();
                foreach (var t in marker.GetComponentsInChildren<Transform>(true).Where(t => PrefabUtility.IsAnyPrefabInstanceRoot(t.gameObject)))
                {
                    var prefab = PrefabUtility.GetCorrespondingObjectFromSource(t.gameObject);
                    if (prefab == null) continue;
                    string path = AssetDatabase.GetAssetPath(prefab);
                    if (path.EndsWith("KromkaNpc.prefab", StringComparison.OrdinalIgnoreCase)) continue;
                    if (Vector3.Distance(prefab.transform.localScale, t.localScale) > .000001f) throw new InvalidOperationException("Imported prefab resized: " + id + " / " + path);
                    instances.Add(new JObject { ["path"] = path, ["nativeScale"] = V(prefab.transform.localScale), ["authoredScale"] = V(t.localScale) });
                }
                if (instances.Count > 0)
                {
                    record["importedInstances"] = instances; record["prefab"] = instances[0]["path"].DeepClone();
                    record["nativeScale"] = instances[0]["nativeScale"].DeepClone(); record["authoredScale"] = instances[0]["authoredScale"].DeepClone();
                }
                else if (source.kind == "tower" && source.spec.Value<string>("construction") == "authored-guard-tower")
                {
                    if (Vector3.Distance(marker.transform.localScale, Vector3.one) > .000001f)
                        throw new InvalidOperationException("Authored guard tower root must retain scale1: " + id);
                    record["authoredConstruction"] = "guard-tower";
                    record["nativeAssetRemoved"] = true;
                    record["authoredScale"] = V(marker.transform.localScale);
                }
                else if (source.kind == "tower")
                {
                    // The legacy mast is a saved scene object, not necessarily a
                    // connected prefab instance. Its measured native root scale
                    // is recorded in the inventoried blueprint and checked here.
                    var expected = source.spec["nativeScale"].ToObject<Vector3>();
                    if (Vector3.Distance(expected, marker.transform.localScale) > .000001f) throw new InvalidOperationException("Existing native tower resized: " + id);
                    record["sourcePrefab"] = source.spec["nativePrefab"].DeepClone();
                    record["nativeScale"] = V(expected); record["authoredScale"] = V(marker.transform.localScale);
                    record["nativeBaseline"] = "inventoried existing scene mast; native-assets.json";
                }
                artifacts.Add(record);
            }
            var output = new JObject { ["status"] = "SAVED", ["nativeAccepted"] = false, ["scenePath"] = scenePath,
                ["sceneSHA256"] = Sha(scenePath), ["blueprintSHA256"] = Sha(blueprintPath), ["locationSHA256"] = Sha(dataPath), ["artifacts"] = artifacts,
                ["pavementContact"] = new JObject { ["samples"] = pavingSamples, ["minimumOffset"] = minimumPavingOffset, ["maximumOffset"] = maximumPavingOffset } };
            const string folder = "D:/FOnline-work-runtime/stvor-infrastructure"; Directory.CreateDirectory(folder);
            File.WriteAllText(folder + "/native-built.json", output.ToString());
            Debug.Log("[STVOR INFRASTRUCTURE] Saved native geometry evidence: " + artifacts.Count + " markers; movement and critic acceptance pending");
        }
    }
}
#endif
