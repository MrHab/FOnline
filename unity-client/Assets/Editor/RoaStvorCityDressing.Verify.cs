#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Linq;
using Kromka.Authoring;
using Kromka.EditorTools;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using UnityEditor;
using UnityEngine;

namespace RealmOfAshes.EditorTools
{
    public static partial class RoaStvorCityDressing
    {
        sealed class ProtectedRegion
        {
            public string id, kind;
            public Vector2[] polygon;
            public Rect bounds;
            public float clearance;
            public float minY = float.NegativeInfinity, maxY = float.PositiveInfinity;
        }
        static void Inspect(DressingBuild build)
        {
            Physics.SyncTransforms(); build.measured.Clear();
            var regions = ProtectedRegions(build);
            var priorItems = new List<(string id, Vector2[] polygon)>();
            foreach (var pair in build.instances.OrderBy(p => p.Key, StringComparer.Ordinal))
            {
                string id = pair.Key; var root = pair.Value; var spec = build.specs[id];
                try
                {
                    var nativeRoots = root.GetComponentsInChildren<Transform>(true).Where(t => PrefabUtility.IsAnyPrefabInstanceRoot(t.gameObject)).ToArray();
                    Need(nativeRoots.Length == 1, "Expected exactly one native prefab instance");
                    var native = nativeRoots[0]; var asset = PrefabUtility.GetCorrespondingObjectFromSource(native.gameObject);
                    Need(asset != null, "Native instance lost source prefab");
                    Need((native.localScale - asset.transform.localScale).sqrMagnitude < 1e-10f, "Native prefab local scale changed");
                    Need((native.localPosition - asset.transform.localPosition).sqrMagnitude < 1e-10f && Quaternion.Angle(native.localRotation, asset.transform.localRotation) < .001f, "Native root pose changed inside placement frame");
                    Need((root.transform.localScale - Vector3.one).sqrMagnitude < 1e-10f && (native.parent.localScale - Vector3.one).sqrMagnitude < 1e-10f, "Native placement frame resized imported asset");
                    var nativeVertices = RenderedVertices(native.gameObject); var actualBounds = BoundsOf(nativeVertices);
                    Need(Mathf.Abs(actualBounds.center.x - spec.Value<float>("x")) < .002f && Mathf.Abs(actualBounds.center.z - spec.Value<float>("z")) < .002f, "Rendered bounds centre differs from authored x/z");
                    var allVertices = RenderedVertices(root); var wholeBounds = BoundsOf(allVertices); var hull = ConvexHull(allVertices); var footprint = PolygonJson(hull);
                    var polygons = new List<Vector2[]> { hull }; polygons.AddRange(BlockingPolygons(root));
                    foreach (var polygon in polygons)
                    {
                        if (polygon.Length < 3) continue;
                        Rect bounds = PolygonBounds(polygon);
                        if (bounds.xMin < -76 || bounds.xMax > 76 || bounds.yMin < -76 || bounds.yMax > 76) Error(build, id, "city-extent", "Rendered/blocking footprint leaves inner wall extent");
                        if (!build.roads.ClearPolygon(polygon.Select(p => new Vector3(p.x, 0, p.y)).ToArray())) Error(build, id, "road-material-mask", "Actual rendered/blocking footprint enters saved R road mask including 0.25m clearance");
                        foreach (var region in regions)
                        {
                            if ((region.id == spec.Value<string>("supportId") && spec.Value<string>("supportSurface") != "walk-floor") || region.id == spec.Value<string>("hostId")) continue;
                            if (wholeBounds.max.y < region.minY - region.clearance || wholeBounds.min.y > region.maxY + region.clearance) continue;
                            if (!Near(bounds, region.bounds, region.clearance)) continue;
                            float distance = Separation(polygon, region.polygon);
                            if (distance < region.clearance - .0001f) Error(build, id, region.kind, "Footprint clearance " + distance.ToString("0.###") + "m to " + region.id + "; required " + region.clearance.ToString("0.###") + "m");
                        }
                        foreach (var previous in priorItems)
                        {
                            if (SupportAncestor(build, id, previous.id) || SupportAncestor(build, previous.id, id)) continue;
                            if (spec.Value<string>("hostId") == previous.id || build.specs[previous.id].Value<string>("hostId") == id) continue;
                            if (Near(bounds, PolygonBounds(previous.polygon), .12f) && Separation(polygon, previous.polygon) < .1199f)
                                Error(build, id, "new-neighbour", "Rendered/blocking footprint conflicts with " + previous.id + "; retain 0.12m separation or use explicit supportId");
                        }
                    }
                    priorItems.Add((id, hull));
                    var row = build.rows[id]; var marker = root.GetComponent<KromkaPlacedObjectAuthoring>();
                    var export = KromkaWorldSceneExporter.ExportedCollision(marker, row);
                    foreach (var p in export.Properties())
                        Need(JToken.DeepEquals(row[p.Name], p.Value), "Saved collision/export mismatch at " + p.Name);
                    var support = VerifySupport(build, root, native.gameObject, build.supports[id]);
                    if (spec["hostId"] != null)
                    {
                        var mounting = VerifyMount(build, root, native.gameObject, spec); support["mounting"] = mounting;
                        if (!mounting.Value<bool>("valid")) Error(build, id, "native-host-mounting", mounting.Value<string>("failure") ?? "Native backface is not supported by actual host mesh");
                    }
                    if (spec.Value<bool?>("pressureFiltration") == true) support["pressureFiltration"] = VerifyPressureFiltration(build, root);
                    build.measured.Add(new JObject { ["id"] = id, ["groupId"] = spec["groupId"]?.DeepClone(), ["prefab"] = spec["prefab"].DeepClone(), ["renderedNativeBounds"] = B(actualBounds), ["renderedWholeBounds"] = B(BoundsOf(allVertices)), ["actualRenderedFootprintXZ"] = footprint, ["actualBlockingPolygonsXZ"] = new JArray(BlockingPolygons(root).Select(PolygonJson)), ["nativeRootTRS"] = Trs(native), ["nativeWorldLossyScale"] = V(native.lossyScale), ["nativeScalePreserved"] = true, ["support"] = support, ["rootGroundOffset"] = root.GetComponent<RoaTerrainPlacement>().GroundOffset, ["collisionParts"] = export["collisionParts"]?.DeepClone(), ["solidColliderCount"] = KromkaWalkCollision.SolidColliders(root).Count, ["walkingShapeCount"] = KromkaWalkCollision.Shapes(root).Count });
                }
                catch (Exception error) { Error(build, id, "saved-geometry-contract", error.Message); }
            }
            // Keep one concise error per object/protected region instead of repeating it for every collision part.
            var distinct = build.errors.OfType<JObject>().GroupBy(e => e.ToString()).Select(g => g.First()).ToArray(); build.errors.Clear(); foreach (var e in distinct) build.errors.Add(e);
        }
        static bool SupportAncestor(DressingBuild build, string child, string ancestor)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            while (build.specs.TryGetValue(child, out var spec) && seen.Add(child))
            { child = spec.Value<string>("supportId"); if (child == ancestor) return true; if (string.IsNullOrEmpty(child)) break; }
            return false;
        }

        static JObject VerifySupport(DressingBuild build, GameObject root, GameObject native, JObject prior)
        {
            var receipt = (JObject)prior.DeepClone();
            if (prior.Value<string>("type") == "explicit-native-bearing-contact")
            {
                string id = prior.Value<string>("supportId");
                var parent = build.instances.TryGetValue(id, out var own) ? own : build.location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true).Single(m => m.StableObjectId == id).gameObject;
                bool floorOnly = prior.Value<bool?>("walkFloorOnly") == true;
                var measured = NativeBearingSupport(parent, root, native, false, floorOnly); measured["supportId"] = id;
                measured["walkFloorOnly"] = floorOnly; return measured;
            }
            var foundations = root.transform.Find(FoundationName); Need(foundations != null, "Saved sole foundations missing");
            string datumId = prior.Value<string>("groundDatumId");
            if (!string.IsNullOrEmpty(datumId))
            {
                var datum = build.instances.TryGetValue(datumId, out var proposedDatum) ? proposedDatum : build.location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true).Single(m => m.StableObjectId == datumId).gameObject;
                float expected = datum.transform.position.y + (prior.Value<float?>("groundDatumOffset") ?? 0);
                Need(Mathf.Abs(root.transform.position.y - expected) <= .002f, "Saved equipment no longer follows its explicit industrial ground datum");
                receipt["actualSavedGroundDatumReferenceY"] = datum.transform.position.y; receipt["actualSavedGroundDatumError"] = Mathf.Abs(root.transform.position.y - expected);
            }
            var mesh = foundations.GetComponent<MeshFilter>()?.sharedMesh; Need(mesh != null, "Saved foundation mesh missing");
            var points = mesh.vertices.Select(foundations.TransformPoint).ToArray();
            var bottomTriangles = BottomTriangles(native); Need(bottomTriangles.Count > 0, "Saved native sole no longer measurable");
            float minEmbed = float.PositiveInfinity, maxGap = 0; int embedded = 0, supported = 0;
            foreach (var p in points)
            {
                Need(build.ground.TryHeight(p.x, p.z, out float h), "Saved foundation leaves saved ground");
                if (p.y <= h + .001f) { float embed = h - p.y; Need(Mathf.Abs(embed - .06f) < .003f, "Saved foundation lower vertex does not fit actual soil"); minEmbed = Mathf.Min(minEmbed, embed); embedded++; }
                else
                {
                    float best = float.PositiveInfinity;
                    foreach (var sole in bottomTriangles) if (InsideTriangle(new Vector2(p.x, p.z), sole)) best = Mathf.Min(best, Mathf.Abs(PlaneHeight(sole, p.x, p.z) - p.y));
                    Need(best < .003f, "Saved foundation top does not contact an actual native sole triangle"); maxGap = Mathf.Max(maxGap, best); supported++;
                }
            }
            Need(embedded > 0 && supported > 0, "Saved foundation has no soil/sole contact vertices");
            receipt["savedFoundationMesh"] = AssetDatabase.GetAssetPath(mesh); receipt["actualEmbeddedVertexCount"] = embedded; receipt["actualSoleContactVertexCount"] = supported; receipt["actualMinimumSoilEmbed"] = minEmbed; receipt["actualMaximumSoleContactError"] = maxGap;
            return receipt;
        }

        static List<ProtectedRegion> ProtectedRegions(DressingBuild build)
        {
            var regions = new List<ProtectedRegion>();
            void Add(string id, string kind, Vector2[] polygon, float clearance, float minY = float.NegativeInfinity, float maxY = float.PositiveInfinity) { if (polygon.Length >= 3) regions.Add(new ProtectedRegion { id = id, kind = kind, polygon = polygon, bounds = PolygonBounds(polygon), clearance = clearance, minY = minY, maxY = maxY }); }
            foreach (var plot in build.city["objects"].OfType<JObject>().Where(r => r.Value<string>("id").StartsWith("plot_", StringComparison.Ordinal) && r.Value<string>("id").EndsWith("_ground", StringComparison.Ordinal)))
            {
                float x = plot["position"].Value<float>("x"), z = plot["position"].Value<float>("z");
                float hx = (plot["footprint"]?.Value<float?>("x") ?? 14) / 2, hz = (plot["footprint"]?.Value<float?>("z") ?? 14) / 2;
                Add(plot.Value<string>("id"), "protected-parcel", Rectangle(x - hx, z - hz, x + hx, z + hz), .01f);
            }
            foreach (var gate in build.infrastructure["gates"].OfType<JObject>())
            { var c = gate["corridor"]; Add("gate-" + gate.Value<string>("direction"), "protected-gate", Rectangle(c.Value<float>("minX"), c.Value<float>("minZ"), c.Value<float>("maxX"), c.Value<float>("maxZ")), .01f); }
            // Existing truck turning area west of the warehouse is an authored movement contract.
            Add("warehouse-truck-turning-circle", "protected-turning-area", Circle(8, 46, 14, 64), .01f);
            foreach (var group in build.plan["groups"].OfType<JObject>().Where(g => g["access"] is JObject))
            {
                var access = group["access"];
                Add("dressing-access-" + group.Value<string>("id"), "protected-dressing-access", Circle(access.Value<float>("x"), access.Value<float>("z"), (build.plan.Value<float?>("pathClearance") ?? 2) / 2, 24), .01f);
            }
            foreach (var row in build.city["objects"].OfType<JObject>().Where(r => !Owned(r.Value<string>("id")) && (r["entity"] != null || r["interactive"] != null)))
            {
                if (row["position"] == null) continue;
                float radius = row["entity"] != null ? build.plan.Value<float?>("npcClearance") ?? 2 : 1.5f;
                Add(row.Value<string>("id"), row["entity"] != null ? "protected-actor-approach" : "protected-service-approach", Circle(row["position"].Value<float>("x"), row["position"].Value<float>("z"), radius, 24), .01f);
            }
            foreach (var marker in build.location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true).Where(m => !Owned(m.StableObjectId) && m.gameObject.activeInHierarchy && m.Role != "terrain" && !m.StableObjectId.StartsWith("plot_", StringComparison.Ordinal)))
            {
                var row = build.city["objects"].OfType<JObject>().FirstOrDefault(r => r.Value<string>("id") == marker.StableObjectId);
                bool pavement = row?.Value<string>("infrastructureKind") == "sidewalk" || row?.Value<string>("infrastructureKind") == "apron" || marker.GameplayTags.Contains("keep-visible-surface");
                if (pavement)
                {
                    foreach (var floor in marker.GetComponentsInChildren<RoaAuthoredWalkFloor>(true))
                    {
                        var f = floor.GetComponent<MeshFilter>(); if (f == null || f.sharedMesh == null) continue;
                        var v = f.sharedMesh.vertices; var indices = f.sharedMesh.triangles;
                        for (int i = 0; i < indices.Length; i += 3)
                        {
                            var a = f.transform.TransformPoint(v[indices[i]]); var b = f.transform.TransformPoint(v[indices[i + 1]]); var c = f.transform.TransformPoint(v[indices[i + 2]]);
                            if (Vector3.Cross(b - a, c - a).y > 1e-6f) Add(marker.StableObjectId, "actual-pavement-triangle", new[] { new Vector2(a.x, a.z), new Vector2(b.x, b.z), new Vector2(c.x, c.z) }, .25f);
                        }
                    }
                    continue;
                }
                foreach (var renderer in marker.GetComponentsInChildren<MeshRenderer>(true).Where(r => r.enabled && r.gameObject.activeInHierarchy))
                {
                    // A walk floor is a support surface. Its triangles are protected above only when
                    // explicitly authored as pavement; it is never an invisible solid building volume.
                    if (renderer.GetComponent<RoaAuthoredWalkFloor>() != null) continue;
                    var f = renderer.GetComponent<MeshFilter>(); if (f == null || f.sharedMesh == null) continue;
                    var vertices = f.sharedMesh.vertices.Select(f.transform.TransformPoint).ToArray(); var measuredBounds = BoundsOf(vertices);
                    bool sparse = measuredBounds.size.x > 12 || measuredBounds.size.z > 12 || marker.StableObjectId.Contains("_cable_") || marker.StableObjectId == "stvor_infra_electrical_service";
                    if (sparse)
                    {
                        var indices = f.sharedMesh.triangles;
                        for (int i = 0; i < indices.Length; i += 3)
                        {
                            var triangle = new[] { vertices[indices[i]], vertices[indices[i + 1]], vertices[indices[i + 2]] };
                            Add(marker.StableObjectId, "existing-rendered-triangle", TriangleFootprint(triangle), .08f, triangle.Min(p => p.y), triangle.Max(p => p.y));
                        }
                    }
                    else Add(marker.StableObjectId, "existing-rendered-footprint", ConvexHull(vertices), .08f, measuredBounds.min.y, measuredBounds.max.y);
                }
                foreach (var polygon in BlockingPolygons(marker.gameObject)) Add(marker.StableObjectId, "existing-blocking-footprint", polygon, .08f);
            }
            return regions;
        }

        static List<Vector2[]> BlockingPolygons(GameObject root)
        {
            var polygons = new List<Vector2[]>();
            foreach (var shape in KromkaWalkCollision.Shapes(root))
            {
                if (shape.Round) polygons.Add(Circle((float)shape.X, (float)shape.Z, (float)shape.Radius, 24));
                else
                {
                    float c = Mathf.Cos((float)shape.Yaw), s = Mathf.Sin((float)shape.Yaw);
                    polygons.Add(Rectangle((float)-shape.SizeX / 2, (float)-shape.SizeZ / 2, (float)shape.SizeX / 2, (float)shape.SizeZ / 2).Select(p => new Vector2((float)shape.X + p.x * c + p.y * s, (float)shape.Z - p.x * s + p.y * c)).ToArray());
                }
            }
            return polygons;
        }
        static Vector2[] ConvexHull(IEnumerable<Vector3> vertices)
        {
            var points = vertices.Select(v => new Vector2(v.x, v.z)).Distinct().OrderBy(v => v.x).ThenBy(v => v.y).ToArray();
            if (points.Length < 3) return points;
            var hull = new List<Vector2>();
            foreach (var p in points) { while (hull.Count >= 2 && Cross(hull[hull.Count - 2], hull[hull.Count - 1], p) <= 0) hull.RemoveAt(hull.Count - 1); hull.Add(p); }
            int lower = hull.Count;
            for (int i = points.Length - 2; i >= 0; i--) { var p = points[i]; while (hull.Count > lower && Cross(hull[hull.Count - 2], hull[hull.Count - 1], p) <= 0) hull.RemoveAt(hull.Count - 1); hull.Add(p); }
            hull.RemoveAt(hull.Count - 1); return hull.ToArray();
        }
        static Vector2[] TriangleFootprint(Vector3[] points)
        {
            var hull = ConvexHull(points); if (hull.Length >= 3) return hull;
            if (hull.Length == 1) return Circle(hull[0].x, hull[0].y, .001f, 8);
            var direction = (hull[1] - hull[0]).normalized; var normal = new Vector2(-direction.y, direction.x) * .001f;
            return new[] { hull[0] + normal, hull[1] + normal, hull[1] - normal, hull[0] - normal };
        }
        static JArray PolygonJson(IEnumerable<Vector2> points) => new JArray(points.Select(p => new JObject { ["x"] = Math.Round(p.x, 5), ["z"] = Math.Round(p.y, 5) }));
        static float Cross(Vector2 a, Vector2 b, Vector2 c) => (b.x - a.x) * (c.y - a.y) - (b.y - a.y) * (c.x - a.x);
        static float Cross2(Vector3 a, Vector3 b, Vector3 c) => (b.x - a.x) * (c.z - a.z) - (b.z - a.z) * (c.x - a.x);
        static float PlaneHeight(Vector3[] triangle, float x, float z)
        {
            var a = triangle[0]; var b = triangle[1]; var c = triangle[2]; float d = Cross2(a, b, c); Need(Mathf.Abs(d) > 1e-10f, "Vertical support triangle has no ground plane");
            float u = ((b.z - c.z) * (x - c.x) + (c.x - b.x) * (z - c.z)) / ((b.z - c.z) * (a.x - c.x) + (c.x - b.x) * (a.z - c.z));
            float v = ((c.z - a.z) * (x - c.x) + (a.x - c.x) * (z - c.z)) / ((b.z - c.z) * (a.x - c.x) + (c.x - b.x) * (a.z - c.z));
            return u * a.y + v * b.y + (1 - u - v) * c.y;
        }
        static bool InsideTriangle(Vector2 point, Vector3[] t)
        {
            float a = Cross(new Vector2(t[0].x, t[0].z), new Vector2(t[1].x, t[1].z), point), b = Cross(new Vector2(t[1].x, t[1].z), new Vector2(t[2].x, t[2].z), point), c = Cross(new Vector2(t[2].x, t[2].z), new Vector2(t[0].x, t[0].z), point);
            return !(Mathf.Min(a, b, c) < -.0001f && Mathf.Max(a, b, c) > .0001f);
        }
        static Vector2[] Rectangle(float minX, float minZ, float maxX, float maxZ) => new[] { new Vector2(minX, minZ), new Vector2(maxX, minZ), new Vector2(maxX, maxZ), new Vector2(minX, maxZ) };
        static Vector2[] Circle(float x, float z, float radius, int count)
        {
            float conservativeRadius = radius / Mathf.Cos(Mathf.PI / count);
            return Enumerable.Range(0, count).Select(i => new Vector2(x + Mathf.Cos(i * Mathf.PI * 2 / count) * conservativeRadius, z + Mathf.Sin(i * Mathf.PI * 2 / count) * conservativeRadius)).ToArray();
        }
        static Rect PolygonBounds(IReadOnlyList<Vector2> p) => Rect.MinMaxRect(p.Min(v => v.x), p.Min(v => v.y), p.Max(v => v.x), p.Max(v => v.y));
        static bool Near(Rect a, Rect b, float margin) => a.xMin <= b.xMax + margin && a.xMax >= b.xMin - margin && a.yMin <= b.yMax + margin && a.yMax >= b.yMin - margin;
        static bool Contains(IReadOnlyList<Vector2> polygon, Vector2 point)
        {
            bool positive = false, negative = false; for (int i = 0; i < polygon.Count; i++) { float d = Cross(polygon[i], polygon[(i + 1) % polygon.Count], point); positive |= d > 1e-6f; negative |= d < -1e-6f; } return !(positive && negative);
        }
        static float EdgeDistance(Vector2 p, Vector2 a, Vector2 b) { var d = b - a; return (p - (a + d * Mathf.Clamp01(Vector2.Dot(p - a, d) / Mathf.Max(d.sqrMagnitude, 1e-12f)))).magnitude; }
        static float Separation(IReadOnlyList<Vector2> a, IReadOnlyList<Vector2> b)
        {
            if (a.Count < 3 || b.Count < 3) return float.PositiveInfinity;
            if (Contains(a, b[0]) || Contains(b, a[0])) return 0;
            float minimum = float.PositiveInfinity;
            for (int i = 0; i < a.Count; i++) for (int j = 0; j < b.Count; j++)
            {
                var p = a[i]; var q = a[(i + 1) % a.Count]; var r = b[j]; var s = b[(j + 1) % b.Count];
                if (Cross(p, q, r) * Cross(p, q, s) < -1e-10f && Cross(r, s, p) * Cross(r, s, q) < -1e-10f) return 0;
                minimum = Mathf.Min(minimum, EdgeDistance(p, r, s), EdgeDistance(q, r, s), EdgeDistance(r, p, q), EdgeDistance(s, p, q));
            }
            return minimum;
        }
    }
}
#endif
