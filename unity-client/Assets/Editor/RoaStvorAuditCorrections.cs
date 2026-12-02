#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Security.Cryptography;
using Kromka.Authoring;
using Kromka.EditorTools;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Applies only the four confirmed groups from the per-object city review.</summary>
    public static partial class RoaStvorAuditCorrections
    {
        const string ScenePath = "Assets/Scenes/Kromka/Locations/sluiceCity.unity";
        const string Work = "D:/FOnline-work-runtime/stvor-city-dressing/full-object-audit/corrections";
        const string Art = "Assets/Art/Kromka/StvorAuditCorrections";
        static RoaUnityLocationScene location;
        static Dictionary<string, KromkaPlacedObjectAuthoring> markers;
        static Dictionary<string, JObject> rows;
        static RoaMeshSurfaceHeight soil;
        static Mesh bundle;
        static int serial;
        static readonly HashSet<string> changed = new HashSet<string>();
        static string Repo => Path.GetFullPath(Path.Combine(Application.dataPath, "../.."));
        static void Need(bool ok, string message) { if (!ok) throw new InvalidOperationException(message); }
        static string Hash(string file) { using var h = SHA256.Create(); return BitConverter.ToString(h.ComputeHash(File.ReadAllBytes(file))).Replace("-", "").ToLowerInvariant(); }
        static JObject V(Vector3 p) => new JObject { ["x"] = p.x, ["y"] = p.y, ["z"] = p.z };
        static float Height(float x, float z) { Need(soil.TryHeight(x, z, out float h), "Missing saved ground"); return h; }
        static GameObject Root(string id) => markers[id].gameObject;
        static void Save(Object a) { a.name = "Audit_" + serial++ + "_" + a.name; AssetDatabase.AddObjectToAsset(a, bundle); }
        static MeshFilter[] Filters(GameObject root) => root.GetComponentsInChildren<MeshFilter>(true).Where(f => f.sharedMesh != null && f.GetComponent<Renderer>() != null && f.GetComponent<Renderer>().enabled && f.gameObject.activeInHierarchy).ToArray();
        static Vector3[] Vertices(GameObject root) => Filters(root).SelectMany(f => RoaStvorFixtureMountAudit.Read(f.sharedMesh).vertices.Select(f.transform.TransformPoint)).ToArray();
        static Bounds Bounds(Vector3[] vertices) { Need(vertices.Length > 0, "Empty geometry"); var b = new Bounds(vertices[0], Vector3.zero); foreach (var p in vertices) b.Encapsulate(p); return b; }
        static float Gap(Bounds a, Bounds b) { float x = Mathf.Max(0, Mathf.Max(a.min.x - b.max.x, b.min.x - a.max.x)), z = Mathf.Max(0, Mathf.Max(a.min.z - b.max.z, b.min.z - a.max.z)); return Mathf.Sqrt(x * x + z * z); }
        static void Bind()
        {
            location = Object.FindObjectsByType<RoaUnityLocationScene>(FindObjectsSortMode.None).Single(l => l.gameObject.scene.path == ScenePath);
            markers = location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true).ToDictionary(m => m.StableObjectId);
            var f = location.GroundRenderer.GetComponent<MeshFilter>();
            soil = new RoaMeshSurfaceHeight(f.sharedMesh.vertices.Select(f.transform.TransformPoint).ToArray(), f.sharedMesh.triangles);
        }
        static void Export(string id)
        {
            var root = Root(id); var row = rows[id];
            row["position"] = V(root.transform.position);
            row["surfaceSourcePosition"] = V(new Vector3(root.transform.position.x, 0, root.transform.position.z));
            var placement = root.GetComponent<RoaTerrainPlacement>(); if (placement != null) placement.GroundOffset = root.transform.position.y;
            row.Remove("collisionParts"); row.Remove("footprint");
            foreach (var p in KromkaWorldSceneExporter.ExportedCollision(markers[id], row).Properties()) row[p.Name] = p.Value.DeepClone();
        }
        static string ProtectedRows() => new JArray(rows.Values.Where(r => !changed.Contains(r.Value<string>("id"))).OrderBy(r => r.Value<string>("id"), StringComparer.Ordinal)).ToString();
        static string GeometryStamp()
        {
            var r = new JArray();
            foreach (var m in markers.Values.Where(m => !changed.Contains(m.StableObjectId)).OrderBy(m => m.StableObjectId, StringComparer.Ordinal))
            {
                var parts = new JArray();
                foreach (var t in m.GetComponentsInChildren<Transform>(true))
                {
                    var p = new JObject { ["name"] = t.name, ["position"] = V(t.localPosition), ["rotation"] = new JArray(t.localRotation.x, t.localRotation.y, t.localRotation.z, t.localRotation.w), ["scale"] = V(t.localScale), ["active"] = t.gameObject.activeSelf };
                    var f = t.GetComponent<MeshFilter>(); if (f != null && f.sharedMesh != null) { AssetDatabase.TryGetGUIDAndLocalFileIdentifier(f.sharedMesh, out string guid, out long fileId); p["mesh"] = guid + ":" + fileId; }
                    var c = t.GetComponent<BoxCollider>(); if (c != null) p["box"] = new JObject { ["center"] = V(c.center), ["size"] = V(c.size), ["enabled"] = c.enabled, ["trigger"] = c.isTrigger };
                    parts.Add(p);
                }
                r.Add(new JObject { ["id"] = m.StableObjectId, ["parts"] = parts });
            }
            return r.ToString();
        }
        [MenuItem("Realm of Ashes/Stvor/Save confirmed per-object audit corrections")]
        public static void Apply()
        {
            Need(!EditorApplication.isPlayingOrWillChangePlaymode, "Exit Play first");
            for (int i = 0; i < UnityEngine.SceneManagement.SceneManager.sceneCount; i++) Need(!UnityEngine.SceneManagement.SceneManager.GetSceneAt(i).isDirty, "Open scene has unsaved edits; preserve before applying audit");
            Directory.CreateDirectory(Work);
            var report = new JObject { ["status"] = "RUNNING" };
            bool saved = false;
            try
            {
                if (File.Exists(Work + "/before.unity"))
                {
                    Need(Hash(ScenePath) == Hash(Work + "/before.unity") && Hash(Repo + "/data/locations/sluiceCity.json") == Hash(Work + "/before.json") && Hash(Repo + "/data/kromka/stvor-infrastructure-layout.json") == Hash(Work + "/before-layout.json"), "Previous attempt changed saved files; inspect before retrying");
                    Need(!File.Exists(Art + "/Geometry.asset") || AssetDatabase.LoadAllAssetsAtPath(Art + "/Geometry.asset").Length == 1, "Previous attempt created geometry; inspect before retrying");
                }
                else { File.Copy(ScenePath, Work + "/before.unity"); File.Copy(Repo + "/data/locations/sluiceCity.json", Work + "/before.json"); File.Copy(Repo + "/data/kromka/stvor-infrastructure-layout.json", Work + "/before-layout.json"); }
                var city = JObject.Parse(File.ReadAllText(Repo + "/data/locations/sluiceCity.json")); var layout = JObject.Parse(File.ReadAllText(Repo + "/data/kromka/stvor-infrastructure-layout.json"));
                var originalRows = (JArray)city["objects"]; rows = originalRows.OfType<JObject>().ToDictionary(r => r.Value<string>("id"));
                var candidates = JObject.Parse(File.ReadAllText("D:/FOnline-work-runtime/stvor-city-dressing/full-object-audit/pole-move-candidates.json"))["candidates"].OfType<JObject>().ToArray();
                changed.Clear(); foreach (var c in candidates) changed.Add(c.Value<string>("id"));
                foreach (var c in layout["cables"]) changed.Add("stvor_infra_cable_" + c.Value<string>("id"));
                var boardIds = Enumerable.Range(0, 32).Select(i => "plot_" + i + "_board").Concat(new[] { "plaza_board" }).ToArray();
                foreach (string id in boardIds.Concat(new[] { "stvor_technical_tools", "stvor_infra_walk_townhall", "stvor_infra_walk_clinic" })) changed.Add(id);
                // Pole 18 and its building service do not move. Only the west-feed span changes.
                var scene = EditorSceneManager.OpenScene(ScenePath); Bind(); Physics.SyncTransforms();
                string protectedRows = ProtectedRows(), geometry = GeometryStamp(); report["protectedBeforeSceneSHA256"] = Hash(ScenePath);
                if (!AssetDatabase.IsValidFolder(Art)) AssetDatabase.CreateFolder("Assets/Art/Kromka", "StvorAuditCorrections");
                bundle = AssetDatabase.LoadAssetAtPath<Mesh>(Art + "/Geometry.asset"); if (bundle == null) { bundle = new Mesh { name = "Confirmed Stvor audit corrections" }; AssetDatabase.CreateAsset(bundle, Art + "/Geometry.asset"); } serial = 0;
                var allMaterials = AssetDatabase.LoadAllAssetsAtPath("Assets/Art/Kromka/StvorInfrastructure/InfrastructureGeometry.asset").OfType<Material>().ToArray();
                Material Mat(string name) => location.GetComponentsInChildren<MeshRenderer>(true).SelectMany(r => r.sharedMaterials).First(m => m != null && m.name.Contains(name));
                var mats = new RoaStvorInfrastructureGeometry.Materials { concrete = Mat("Stvor dry block concrete"), darkConcrete = Mat("Dark concrete joints"), metal = Mat("Uprava blue steel") };
                foreach (var candidate in candidates)
                {
                    string id = candidate.Value<string>("id"); var root = Root(id); var p = candidate["proposedXZ"]; float x = p.Value<float>("x"), z = p.Value<float>("z");
                    root.transform.position = new Vector3(x, Height(x, z), z); Export(id);
                    var spec = layout["artifacts"].OfType<JObject>().Single(s => s.Value<string>("id") == id); spec["x"] = x; spec["z"] = z;
                }
                foreach (var span in layout["cables"])
                {
                    string id = "stvor_infra_cable_" + span.Value<string>("id"); var root = Root(id); foreach (var t in root.transform.Cast<Transform>().ToArray()) Object.DestroyImmediate(t.gameObject);
                    for (int line = -1; line <= 1; line++) RoaStvorInfrastructureGeometry.Cable(root, Root(span.Value<string>("from")).transform.position + new Vector3(line * .65f, 6.28f, 0), Root(span.Value<string>("to")).transform.position + new Vector3(line * .65f, 6.28f, 0), mats.metal, Save);
                    Export(id);
                }
                foreach (string id in boardIds)
                {
                    var root = Root(id); var native = root.transform.Find("PolygonApocalypse_Visual"); Need(native != null, "Missing native board " + id);
                    var b = Bounds(Vertices(native.gameObject).Select(root.transform.InverseTransformPoint).ToArray());
                    var solid = root.GetComponentsInChildren<BoxCollider>(true).Where(c => c.enabled && !c.isTrigger).ToArray(); Need(solid.Length == 1, "Unexpected board solids " + id);
                    var box = solid[0]; var corners = new List<Vector3>(); for (int i = 0; i < 8; i++) corners.Add(box.transform.InverseTransformPoint(root.transform.TransformPoint(b.center + Vector3.Scale(b.extents, new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1)))));
                    var cb = Bounds(corners.ToArray()); box.center = cb.center; box.size = cb.size; Export(id);
                }
                var crate = Root("stvor_technical_tools"); var nativeCrate = Bounds(Vertices(crate)); Need(soil.TryHeightRange(nativeCrate.min.x, nativeCrate.max.x, nativeCrate.min.z, nativeCrate.max.z, out _, out float high), "Crate soil unavailable");
                float top = high + .015f; crate.transform.position += Vector3.up * (top - nativeCrate.min.y);
                var foundation = new GameObject("Ground-fitted tools footing"); foundation.transform.SetParent(crate.transform, false); var builder = new RoaStvorInfrastructureGeometry.Builder(foundation, Save);
                var polygon = new[] { new Vector2(nativeCrate.min.x, nativeCrate.min.z), new Vector2(nativeCrate.max.x, nativeCrate.min.z), new Vector2(nativeCrate.max.x, nativeCrate.max.z), new Vector2(nativeCrate.min.x, nativeCrate.max.z) };
                var ground = location.GroundRenderer.GetComponent<MeshFilter>(); var clip = new RoaStvorConformingPavement(ground.sharedMesh, ground.transform);
                clip.Clip(polygon, 0, (a, b, c) => builder.WorldTriangle(new Vector3(a.x, top, a.z), new Vector3(b.x, top, b.z), new Vector3(c.x, top, c.z), mats.darkConcrete));
                for (int i = 0; i < polygon.Length; i++) { var a = polygon[i]; var b = polygon[(i + 1) % polygon.Length]; builder.WorldQuad(new Vector3(a.x, Height(a.x, a.y) - .04f, a.y), new Vector3(b.x, Height(b.x, b.y) - .04f, b.y), new Vector3(b.x, top, b.y), new Vector3(a.x, top, a.y), mats.darkConcrete); }
                builder.Flush(); Export("stvor_technical_tools");
                var pavement = new RoaStvorRoadsidePavement(location.GroundRenderer, Height, .25f);
                foreach (string suffix in new[] { "townhall", "clinic" })
                {
                    string id = "stvor_infra_walk_" + suffix; var route = layout["pedestrianRoutes"].OfType<JObject>().Single(r => r.Value<string>("id") == id); var apron = layout["aprons"].OfType<JObject>().Single(r => r.Value<string>("id") == "stvor_infra_apron_" + suffix);
                    var first = route["points"][0]; float oldX = first.Value<float>("x"), z = first.Value<float>("z"); float apronEast = apron.Value<float>("x") + apron.Value<float>("width") / 2 + apron.Value<float>("apronWidth"); float start = apronEast - .03f;
                    var connector = new GameObject("Reviewed apron connection"); connector.transform.SetParent(Root(id).transform, false);
                    var patch = new JObject { ["width"] = route["width"].DeepClone(), ["segments"] = new JArray(new JObject { ["points"] = new JArray(new JObject { ["x"] = start, ["z"] = z }, new JObject { ["x"] = oldX + .03f, ["z"] = z }) }) };
                    pavement.GroundRoute(connector, patch, mats, Save); first["x"] = start; Export(id);
                }
                Physics.SyncTransforms(); Need(ProtectedRows() == protectedRows, "Unrelated city rows changed"); Need(GeometryStamp() == geometry, "Unrelated saved geometry changed");
                AssetDatabase.SaveAssets(); EditorSceneManager.MarkSceneDirty(scene); Need(EditorSceneManager.SaveScene(scene), "City save failed"); saved = true;
                city["objects"] = new JArray(originalRows.Select(r => rows[r.Value<string>("id")]));
                File.WriteAllText(Repo + "/data/locations/sluiceCity.json", city.ToString() + "\n"); File.WriteAllText(Repo + "/data/kromka/stvor-infrastructure-layout.json", layout.ToString() + "\n");
                EditorSceneManager.OpenScene(ScenePath); Bind(); Physics.SyncTransforms(); Need(GeometryStamp() == geometry, "Unrelated geometry changed after reopen");
                report["geometry"] = Verify(layout, boardIds); report["changedIds"] = new JArray(changed.OrderBy(s => s, StringComparer.Ordinal));
                report["unrelatedRowsPreserved"] = true; report["unrelatedGeometryPreserved"] = true; report["bankGatesWarehousePreserved"] = true;
                report["sceneSHA256"] = Hash(ScenePath); report["locationSHA256"] = Hash(Repo + "/data/locations/sluiceCity.json"); report["layoutSHA256"] = Hash(Repo + "/data/kromka/stvor-infrastructure-layout.json"); report["status"] = "PASS_SAVED_REOPENED_GEOMETRY";
            }
            catch (Exception e) { report["status"] = "FAIL"; report["error"] = e.ToString(); if (!saved && File.Exists(Work + "/before.unity")) EditorSceneManager.OpenScene(ScenePath); Debug.LogException(e); }
            finally { File.WriteAllText(Work + "/saved.json", report.ToString()); }
        }
        static JObject Verify(JObject layout, string[] boardIds)
        {
            var poles = new JArray(); var walls = markers.Values.Where(m => m.StableObjectId.StartsWith("wall_quarantine_", StringComparison.Ordinal) && m.gameObject.activeInHierarchy).ToArray();
            foreach (var candidate in JObject.Parse(File.ReadAllText("D:/FOnline-work-runtime/stvor-city-dressing/full-object-audit/pole-move-candidates.json"))["candidates"])
            {
                string id = candidate.Value<string>("id"); var root = Root(id); float min = float.PositiveInfinity; int contacts = 0;
                foreach (var c in root.GetComponentsInChildren<Collider>(true).Where(c => c.enabled && !c.isTrigger)) foreach (var wall in walls.SelectMany(w => w.GetComponentsInChildren<Collider>(true)).Where(c => c.enabled && !c.isTrigger)) if (Physics.ComputePenetration(c, c.transform.position, c.transform.rotation, wall, wall.transform.position, wall.transform.rotation, out _, out float depth) && depth > .001f) contacts++;
                var visible = Bounds(Vertices(root)); foreach (var wall in walls) min = Mathf.Min(min, Gap(visible, Bounds(Vertices(wall.gameObject))));
                Need(contacts == 0 && min > .1f, "Pole still intersects wall " + id); Need(Mathf.Abs(root.transform.position.y - Height(root.transform.position.x, root.transform.position.z)) < .001f, "Pole ground mismatch");
                poles.Add(new JObject { ["id"] = id, ["position"] = V(root.transform.position), ["wallPenetrations"] = contacts, ["minimumNativeWallGap"] = min, ["nativeScale"] = V(root.transform.GetChild(0).localScale) });
            }
            var spans = new JArray();
            foreach (var span in layout["cables"])
            {
                string id = "stvor_infra_cable_" + span.Value<string>("id"); var f = Filters(Root(id)); var gaps = new JArray();
                foreach (int phase in new[] { -1, 0, 1 }) foreach (string end in new[] { "from", "to" }) { var at = Root(span.Value<string>(end)).transform.position + new Vector3(phase * .65f, 6.28f, 0); float gap = RoaStvorFixtureMountAudit.Nearest(at, f).distance; Need(gap < .026f, "Disconnected conductor " + id); gaps.Add(gap); }
                spans.Add(new JObject { ["id"] = id, ["actualEndpointMeshGaps"] = gaps });
            }
            var boards = new JArray(); foreach (string id in boardIds) { var root = Root(id); var native = root.transform.Find("PolygonApocalypse_Visual"); var b = Bounds(Vertices(native.gameObject)); var box = root.GetComponentsInChildren<BoxCollider>(true).Single(c => c.enabled && !c.isTrigger); Need((b.center - box.bounds.center).magnitude < .003f && (b.size - box.bounds.size).magnitude < .003f, "Board collision differs from native " + id); boards.Add(new JObject { ["id"] = id, ["nativeBoundsSize"] = V(b.size), ["solidBoundsSize"] = V(box.bounds.size), ["interactive"] = rows[id]["interactive"]?.DeepClone() }); }
            var crate = Root("stvor_technical_tools"); var nativeFilters = Filters(crate).Where(f => !f.transform.IsChildOf(crate.transform.Find("Ground-fitted tools footing"))).ToArray(); var nb = Bounds(nativeFilters.SelectMany(f => RoaStvorFixtureMountAudit.Read(f.sharedMesh).vertices.Select(f.transform.TransformPoint)).ToArray()); var pad = Bounds(Vertices(crate.transform.Find("Ground-fitted tools footing").gameObject)); Need(Mathf.Abs(nb.min.y - pad.max.y) < .002f, "Crate footing detached");
            var joins = new JArray(); foreach (string suffix in new[] { "townhall", "clinic" })
            {
                var root = Root("stvor_infra_walk_" + suffix); var patch = root.transform.Find("Reviewed apron connection").gameObject; var vertices = Vertices(patch); var checker = new RoaStvorRoadsidePavement(location.GroundRenderer, Height, .25f);
                foreach (var f in Filters(patch)) { var v = f.sharedMesh.vertices; var t = f.sharedMesh.triangles; for (int i = 0; i < t.Length; i += 3) Need(checker.ClearPolygon(new[] { f.transform.TransformPoint(v[t[i]]), f.transform.TransformPoint(v[t[i + 1]]), f.transform.TransformPoint(v[t[i + 2]]) }), "Connector enters road margin"); }
                float groundError = vertices.Max(p => Mathf.Abs(p.y - Height(p.x, p.z) - .035f)); Need(groundError < .002f, "Connector detached from soil");
                var apron = Bounds(Vertices(Root("stvor_infra_apron_" + suffix))); var other = Bounds(Filters(root).Where(f => !f.transform.IsChildOf(patch.transform)).SelectMany(f => f.sharedMesh.vertices.Select(f.transform.TransformPoint)).ToArray()); var b = Bounds(vertices);
                Need(b.min.x < apron.max.x && b.max.x > other.min.x, "Pavement join still open"); joins.Add(new JObject { ["id"] = root.name, ["apronOverlap"] = apron.max.x - b.min.x, ["existingWalkOverlap"] = b.max.x - other.min.x, ["maximumGroundError"] = groundError, ["roadMargin"] = .25f });
            }
            return new JObject { ["poles"] = poles, ["spans"] = spans, ["boards"] = boards, ["crateNativeBounds"] = new JObject { ["min"] = V(nb.min), ["max"] = V(nb.max) }, ["crateSupportGap"] = Mathf.Abs(nb.min.y - pad.max.y), ["pavementJoins"] = joins };
        }
    }
}
#endif
