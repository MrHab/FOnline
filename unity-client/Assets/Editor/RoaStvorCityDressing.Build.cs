#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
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
    public static partial class RoaStvorCityDressing
    {
        const string Art = "Assets/Art/Kromka/StvorCityDressing";
        const string GeometryPath = Art + "/CityDressingGeometry.asset";
        const string FoundationName = "Measured native sole foundations";
        static string Repository => Path.GetFullPath(Path.Combine(Application.dataPath, "../.."));
        static string PlanPath => Repository + "/data/kromka/stvor-city-dressing.json";
        static string CityPath => Repository + "/data/locations/sluiceCity.json";

        sealed class DressingBuild
        {
            public Scene scene;
            public RoaUnityLocationScene location;
            public JObject city, plan, infrastructure;
            public RoaMeshSurfaceHeight ground;
            public RoaStvorConformingPavement soil;
            public RoaStvorRoadsidePavement roads;
            public GameObject owner;
            public readonly Dictionary<string, GameObject> instances = new Dictionary<string, GameObject>(StringComparer.Ordinal);
            public readonly Dictionary<string, JObject> specs = new Dictionary<string, JObject>(StringComparer.Ordinal);
            public readonly Dictionary<string, JObject> rows = new Dictionary<string, JObject>(StringComparer.Ordinal);
            public readonly Dictionary<string, JObject> supports = new Dictionary<string, JObject>(StringComparer.Ordinal);
            public readonly List<Mesh> generated = new List<Mesh>();
            public readonly JArray errors = new JArray();
            public readonly JArray measured = new JArray();
        }

        [MenuItem("Realm of Ashes/Stvor/Preflight city dressing plan (preview only)")]
        public static void Preflight()
        {
            RequireEditMode(); Directory.CreateDirectory(Work);
            var scene = EditorSceneManager.OpenPreviewScene(ScenePath);
            DressingBuild build = null; bool reportWritten = false;
            try
            {
                build = Context(scene); string before = ProtectedGeometry(build.location);
                Assemble(build); Inspect(build);
                Need(ProtectedGeometry(build.location) == before, "Preview dressing changed protected geometry");
                WriteBuildReport(build, Work + "/preflight.json", "PREVIEW_ONLY");
                reportWritten = true;
                Need(build.errors.Count == 0, "Dressing preflight found " + build.errors.Count + " conflicts; inspect " + Work + "/preflight.json");
                Debug.Log("[STVOR DRESSING] Preview plan: " + build.instances.Count + " native items; no clearance/support conflicts");
            }
            catch (Exception error)
            {
                if (!reportWritten)
                {
                    if (build != null) { Error(build, null, "preflight-handler", error.ToString()); WriteBuildReport(build, Work + "/preflight.json", "PREVIEW_FAILED"); }
                    else File.WriteAllText(Work + "/preflight.json", new JObject { ["status"] = "CONTEXT_FAILED", ["error"] = error.ToString() }.ToString(Formatting.Indented) + "\n");
                }
                throw;
            }
            finally
            {
                EditorSceneManager.ClosePreviewScene(scene);
                if (build != null) foreach (var mesh in build.generated.Where(m => m != null && !AssetDatabase.Contains(m))) Object.DestroyImmediate(mesh);
            }
        }

        // Kept as a separate entry point so automation can prepare a plan without saving authored content.
        [MenuItem("Realm of Ashes/Stvor/Prepare city dressing plan (preview only)")]
        public static void Prepare() => Preflight();

        [MenuItem("Realm of Ashes/Stvor/Bake city dressing only (save and reopen)")]
        public static void Bake()
        {
            RequireEditMode();
            for (int i = 0; i < SceneManager.sceneCount; i++) Need(!SceneManager.GetSceneAt(i).isDirty, "Save open scenes before city dressing bake");
            Preflight();
            string backup = Work + "/before-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff"); Directory.CreateDirectory(backup);
            File.Copy(ScenePath, backup + "/sluiceCity.unity"); File.Copy(CityPath, backup + "/sluiceCity.json");
            if (File.Exists(GeometryPath)) File.Copy(GeometryPath, backup + "/CityDressingGeometry.asset");
            try { BakeCore(); }
            catch (Exception error)
            {
                File.Copy(backup + "/sluiceCity.unity", ScenePath, true); File.Copy(backup + "/sluiceCity.json", CityPath, true);
                if (File.Exists(backup + "/CityDressingGeometry.asset"))
                { File.Copy(backup + "/CityDressingGeometry.asset", GeometryPath, true); AssetDatabase.ImportAsset(GeometryPath, ImportAssetOptions.ForceUpdate); }
                EditorSceneManager.OpenScene(ScenePath);
                File.WriteAllText(Work + "/bake-failed.json", new JObject { ["status"] = "FAILED_CITY_AND_SCENE_RESTORED", ["backup"] = backup, ["error"] = error.ToString() }.ToString(Formatting.Indented) + "\n");
                throw;
            }
        }
        static void BakeCore()
        {
            var scene = EditorSceneManager.OpenScene(ScenePath);
            var build = Context(scene);
            string protectedBefore = ProtectedGeometry(build.location), rowsBefore = ProtectedCity(build.city);
            Assemble(build); Inspect(build); WriteBuildReport(build, Work + "/before-save.json", "BUILT_NOT_SAVED");
            Need(build.errors.Count == 0, "Dressing bake conflicts; inspect before-save.json");
            Need(ProtectedGeometry(build.location) == protectedBefore, "Dressing changed unrelated scene geometry");
            var objects = new JArray(build.city["objects"].OfType<JObject>().Where(r => !Owned(r.Value<string>("id"))).Select(r => r.DeepClone()));
            foreach (var row in build.rows.OrderBy(p => p.Key, StringComparer.Ordinal)) objects.Add(row.Value);
            build.city["objects"] = objects;
            Need(ProtectedCity(build.city) == rowsBefore, "Dressing changed unrelated city rows or top-level contracts");
            PersistGeometry(build);
            AssetDatabase.SaveAssetIfDirty(AssetDatabase.LoadAssetAtPath<Mesh>(GeometryPath));
            File.WriteAllText(CityPath, build.city.ToString(Formatting.Indented) + "\n");
            EditorSceneManager.MarkSceneDirty(scene);
            Need(EditorSceneManager.SaveScene(scene), "Could not save city dressing scene");
            scene = EditorSceneManager.OpenScene(ScenePath);
            var reopened = Context(scene);
            Need(ProtectedGeometry(reopened.location) == protectedBefore, "Saved/reopened dressing changed unrelated geometry");
            Need(ProtectedCity(reopened.city) == rowsBefore, "Saved/reopened dressing changed unrelated rows");
            reopened.owner = reopened.location.transform.Find(Owner)?.gameObject;
            Need(reopened.owner != null, "Saved dressing owner root is missing");
            foreach (var spec in PlanItems(reopened.plan))
            {
                string id = spec.Value<string>("id"); reopened.specs.Add(id, spec);
                var marker = reopened.owner.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true).SingleOrDefault(m => m.StableObjectId == id);
                Need(marker != null, "Saved dressing marker missing: " + id);
                reopened.instances.Add(id, marker.gameObject);
                reopened.rows.Add(id, reopened.city["objects"].OfType<JObject>().Single(r => r.Value<string>("id") == id));
                reopened.supports.Add(id, build.supports[id]);
            }
            Inspect(reopened); WriteBuildReport(reopened, Work + "/saved.json", "SAVED_REOPENED_NOT_MOVEMENT_OR_VISUAL_ACCEPTED");
            Need(reopened.errors.Count == 0, "Saved/reopened dressing failed inspection; inspect saved.json");
            Debug.Log("[STVOR DRESSING] Saved/reopened " + reopened.instances.Count + " native items; unrelated city rows and geometry unchanged");
        }

        static DressingBuild Context(Scene scene)
        {
            var build = new DressingBuild { scene = scene, city = JObject.Parse(File.ReadAllText(CityPath)), plan = JObject.Parse(File.ReadAllText(PlanPath)), infrastructure = JObject.Parse(File.ReadAllText(Repository + "/data/kromka/stvor-infrastructure-layout.json")) };
            Need(build.city.Value<string>("id") == "sluiceCity" && build.plan.Value<string>("locationId") == "sluiceCity", "Wrong city dressing location");
            build.location = scene.GetRootGameObjects().SelectMany(r => r.GetComponentsInChildren<RoaUnityLocationScene>(true)).Single();
            var filter = build.location.GroundRenderer.GetComponent<MeshFilter>();
            build.ground = new RoaMeshSurfaceHeight(filter.sharedMesh.vertices.Select(filter.transform.TransformPoint).ToArray(), filter.sharedMesh.triangles);
            build.soil = new RoaStvorConformingPavement(filter.sharedMesh, filter.transform);
            build.roads = new RoaStvorRoadsidePavement(build.location.GroundRenderer, (x, z) => { Need(build.ground.TryHeight(x, z, out float h), "No saved city ground"); return h; });
            Need(build.city["objects"].OfType<JObject>().Count(r => r.Value<string>("id").StartsWith("plot_", StringComparison.Ordinal) && r.Value<string>("id").EndsWith("_ground", StringComparison.Ordinal)) == 32, "Expected 32 protected city parcels");
            return build;
        }

        static IEnumerable<JObject> PlanItems(JObject plan)
        {
            foreach (var group in (plan["groups"] as JArray ?? throw new InvalidOperationException("Dressing groups are missing")).OfType<JObject>())
                foreach (var source in (group["items"] as JArray ?? new JArray()).OfType<JObject>())
                { var row = (JObject)source.DeepClone(); row["groupId"] = group["id"]?.DeepClone(); yield return row; }
        }
        static bool Owned(string id) => id != null && id.StartsWith(IdPrefix, StringComparison.Ordinal);
        static void Assemble(DressingBuild build)
        {
            var prior = build.location.transform.Find(Owner);
            foreach (var marker in build.location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true).Where(m => Owned(m.StableObjectId)))
                Need(prior != null && marker.transform.IsChildOf(prior), "Owned ID appears outside dressing root: " + marker.StableObjectId);
            if (prior != null) Object.DestroyImmediate(prior.gameObject);
            build.owner = new GameObject(Owner); build.owner.transform.SetParent(build.location.transform, false);
            foreach (var spec in PlanItems(build.plan))
            {
                string id = spec.Value<string>("id"); Need(Owned(id), "Dressing ID must start with " + IdPrefix + ": " + id);
                Need(!build.specs.ContainsKey(id), "Duplicate dressing ID " + id); build.specs.Add(id, spec);
            }
            var pending = build.specs.Values.ToList();
            while (pending.Count > 0)
            {
                bool progressed = false;
                foreach (var spec in pending.ToArray())
                {
                    string supportId = spec.Value<string>("supportId");
                    if (!string.IsNullOrEmpty(supportId) && build.specs.ContainsKey(supportId) && !build.instances.ContainsKey(supportId) && pending.Any(p => p.Value<string>("id") == supportId)) continue;
                    string hostId = spec.Value<string>("hostId");
                    if (!string.IsNullOrEmpty(hostId) && build.specs.ContainsKey(hostId) && !build.instances.ContainsKey(hostId) && pending.Any(p => p.Value<string>("id") == hostId)) continue;
                    string datumId = spec.Value<string>("groundDatumId");
                    if (!string.IsNullOrEmpty(datumId) && build.specs.ContainsKey(datumId) && !build.instances.ContainsKey(datumId) && pending.Any(p => p.Value<string>("id") == datumId)) continue;
                    string id = spec.Value<string>("id");
                    try { BuildItem(build, spec); }
                    catch (Exception error) { Error(build, id, "construction", error.Message); }
                    pending.Remove(spec); progressed = true;
                }
                if (!progressed)
                {
                    foreach (var unresolved in pending) Error(build, unresolved.Value<string>("id"), "cyclic-support-host-dependency", "No valid construction order for supportId=" + unresolved.Value<string>("supportId") + ", hostId=" + unresolved.Value<string>("hostId") + ", groundDatumId=" + unresolved.Value<string>("groundDatumId"));
                    break;
                }
            }
            foreach (var spec in build.specs.Values.Where(s => s.Value<bool?>("pressureFiltration") == true))
            {
                try { BuildPressureFiltration(build, spec); }
                catch (Exception error) { Error(build, spec.Value<string>("id"), "pressure-filtration", error.Message); }
            }
            Physics.SyncTransforms();
        }

        static void BuildItem(DressingBuild build, JObject spec)
        {
            string id = spec.Value<string>("id"), path = PrefabPath(spec.Value<string>("prefab"));
            var asset = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            var root = new GameObject(id); root.transform.SetParent(build.owner.transform, false);
            root.transform.SetPositionAndRotation(new Vector3(spec.Value<float>("x"), 0, spec.Value<float>("z")), Quaternion.Euler(0, spec.Value<float>("yaw"), 0));
            var frame = new GameObject("Native pose frame"); frame.transform.SetParent(root.transform, false);
            var native = (GameObject)PrefabUtility.InstantiatePrefab(asset, build.scene); native.transform.SetParent(frame.transform, false);
            var bounds = BoundsOf(RenderedVertices(native));
            Vector3 center = root.transform.InverseTransformPoint(bounds.center);
            frame.transform.localPosition = new Vector3(-center.x, -bounds.min.y, -center.z);
            var vertices = RenderedVertices(native); var outline = ConvexHull(vertices);
            string supportId = spec.Value<string>("supportId"); JObject support;
            if (string.IsNullOrEmpty(supportId)) support = GroundSupport(build, root, native, outline, spec);
            else support = ParentSupport(build, root, native, supportId, spec.Value<string>("supportSurface") == "walk-floor");
            build.supports.Add(id, support);
            var placement = root.AddComponent<RoaTerrainPlacement>(); placement.GroundOffset = root.transform.position.y;
            if (supportId != null)
            {
                var parent = build.instances.TryGetValue(supportId, out var proposed) ? proposed : build.location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true).Single(m => m.StableObjectId == supportId).gameObject;
                placement.GroundOffset = parent.GetComponent<RoaTerrainPlacement>()?.GroundOffset ?? (build.ground.TryHeight(spec.Value<float>("x"), spec.Value<float>("z"), out float soil) ? soil : throw new InvalidOperationException("Supported prop has no underlying walking ground"));
            }
            ConfigureCollision(root, frame.transform, native, asset, path);
            var row = new JObject { ["id"] = id, ["name"] = spec.Value<string>("name") ?? id, ["model"] = "cargoStack", ["nativePrefab"] = spec["prefab"].DeepClone(), ["nativeSupport"] = true, ["unityAuthored"] = true, ["dressingGroup"] = spec["groupId"]?.DeepClone(), ["tags"] = new JArray("city-kit", "municipal-detail", "stvor-city-dressing") };
            if (supportId != null) row["supportId"] = supportId;
            if (spec["hostId"] != null) row["hostId"] = spec["hostId"].DeepClone();
            if (spec["groundDatumId"] != null) row["groundDatumId"] = spec["groundDatumId"].DeepClone();
            if (spec["groundDatumOffset"] != null) row["groundDatumOffset"] = spec["groundDatumOffset"].DeepClone();
            bool blocks = KromkaWalkCollision.BlocksWalking(root);
            var marker = root.AddComponent<KromkaPlacedObjectAuthoring>(); marker.Configure(id, "cargoStack", "structure", row["tags"].ToObject<string[]>(), false, blocks, blocks);
            root.AddComponent<RoaUnityLocationObject>().Configure(id);
            row["position"] = V(root.transform.position); row["rotation"] = V(root.transform.eulerAngles * Mathf.Deg2Rad); row["scale"] = V(Vector3.one);
            row["surfaceSourcePosition"] = V(new Vector3(root.transform.position.x, 0, root.transform.position.z));
            row["collision"] = blocks ? "solid" : "none"; row["vision"] = new JObject { ["blocks"] = blocks };
            foreach (var property in KromkaWorldSceneExporter.ExportedCollision(marker, row).Properties()) row[property.Name] = property.Value.DeepClone();
            build.instances.Add(id, root); build.rows.Add(id, row);
        }

        static void ConfigureCollision(GameObject root, Transform frame, GameObject native, GameObject asset, string path)
        {
            var colliders = native.GetComponentsInChildren<Collider>(true).Where(c => c.enabled && !c.isTrigger && c.gameObject.activeInHierarchy).ToArray();
            bool supported = colliders.Length > 0 && colliders.All(c => c is BoxCollider || c is SphereCollider || c is CapsuleCollider);
            if (supported)
            {
                try { KromkaWalkCollision.Shapes(root); return; }
                catch (InvalidOperationException) { supported = false; }
            }
            // The slice producer samples the native colliders at body height. It preserves hollow passages.
            Need(colliders.Length > 0, "Native prefab has no solid colliders; explicit collision authoring is required: " + path);
            float groundOffset = root.GetComponent<RoaTerrainPlacement>().GroundOffset;
            var shapes = SliceNativeInScene(root, colliders, groundOffset);
            foreach (var collider in native.GetComponentsInChildren<Collider>(true))
            { collider.enabled = false; PrefabUtility.RecordPrefabInstancePropertyModifications(collider); }
            var collision = new GameObject("Native walking slice"); collision.transform.SetParent(root.transform, false);
            foreach (var shape in shapes) { var box = collision.AddComponent<BoxCollider>(); box.center = shape.Center; box.size = shape.Size; }
            var bounds = BoundsOf(RenderedVertices(native));
            Need(shapes.Count > 0 || bounds.max.y < groundOffset + .2f || bounds.min.y > groundOffset + 1.75f, "Native body produced no walking slice; inspect collider coverage: " + path);
        }

        static JObject GroundSupport(DressingBuild build, GameObject root, GameObject native, Vector2[] outline, JObject spec)
        {
            var clipped = new List<(Vector3 a, Vector3 b, Vector3 c)>();
            build.soil.Clip(outline, 0, (a, b, c) => clipped.Add((a, b, c)));
            Need(clipped.Count > 0, "Native rendered footprint leaves saved city soil");
            float low = clipped.Min(t => Mathf.Min(t.a.y, t.b.y, t.c.y)), high = clipped.Max(t => Mathf.Max(t.a.y, t.b.y, t.c.y));
            float foundationLimit = spec.Value<float?>("foundationLimit") ?? .65f;
            Need(foundationLimit > 0 && foundationLimit <= 1.5f, "Foundation limit must be positive and at most 1.5m; larger structures need a dedicated engineering authoring plan");
            if (foundationLimit > .65f) Need(!string.IsNullOrWhiteSpace(spec.Value<string>("foundationPurpose")), "An explicitly engineered tall foundation needs foundationPurpose");
            float datumY = high + .02f, datumReferenceY = datumY, datumOffset = spec.Value<float?>("groundDatumOffset") ?? 0; string datumId = spec.Value<string>("groundDatumId");
            Need(datumOffset >= 0 && datumOffset <= .3f, "An explicit equipment datum offset must be between 0 and 0.3m");
            Need(datumOffset == 0 || !string.IsNullOrEmpty(datumId), "groundDatumOffset needs an explicit groundDatumId");
            if (!string.IsNullOrEmpty(datumId))
            {
                var datum = build.instances.TryGetValue(datumId, out var proposedDatum) ? proposedDatum : build.location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true).SingleOrDefault(m => m.StableObjectId == datumId)?.gameObject;
                Need(datum != null, "Missing explicit groundDatumId " + datumId); datumReferenceY = datum.transform.position.y; datumY = datumReferenceY + datumOffset;
                Need(datumY >= high + .02f - .002f, "Explicit industrial ground datum would bury the native equipment below saved soil+0.02m: " + datumId);
            }
            root.transform.position += Vector3.up * datumY;
            var bottom = BottomTriangles(native);
            Need(bottom.Count > 0, "Native feet/sole triangles could not be measured; choose a supported asset");
            var vertices = new List<Vector3>(); var indices = new List<int>();
            float maxDepth = 0; int contacts = 0;
            void Triangle(Vector3 a, Vector3 b, Vector3 c) { int n = vertices.Count; vertices.Add(root.transform.InverseTransformPoint(a)); vertices.Add(root.transform.InverseTransformPoint(b)); vertices.Add(root.transform.InverseTransformPoint(c)); indices.Add(n); indices.Add(n + 1); indices.Add(n + 2); }
            foreach (var sole in bottom)
            {
                var boundary = sole.Select(p => new Vector2(p.x, p.z)).ToArray();
                build.soil.Clip(boundary, 0, (a, b, c) =>
                {
                    Vector3 Top(Vector3 p) => new Vector3(p.x, PlaneHeight(sole, p.x, p.z), p.z);
                    var top = new[] { Top(a), Top(b), Top(c) }; var basePoints = new[] { a - Vector3.up * .06f, b - Vector3.up * .06f, c - Vector3.up * .06f };
                    for (int j = 0; j < 3; j++) { Need(top[j].y >= basePoints[j].y + .059f, "Soil penetrates native sole"); maxDepth = Mathf.Max(maxDepth, top[j].y - basePoints[j].y); }
                    if (Vector3.Cross(top[1] - top[0], top[2] - top[0]).y < 0) { Array.Reverse(top); Array.Reverse(basePoints); }
                    Triangle(top[0], top[1], top[2]); Triangle(basePoints[2], basePoints[1], basePoints[0]);
                    for (int j = 0; j < 3; j++) { int k = (j + 1) % 3; Triangle(basePoints[j], basePoints[k], top[k]); Triangle(basePoints[j], top[k], top[j]); }
                    contacts++;
                });
            }
            Need(contacts > 0, "No actual native feet have saved soil support");
            Need(maxDepth <= foundationLimit + .002f, "Actual native sole foundation depth " + maxDepth.ToString("0.###") + "m exceeds explicit foundationLimit " + foundationLimit.ToString("0.###") + "m (full rendered footprint ground range " + (high - low).ToString("0.###") + "m)");
            var mesh = new Mesh { name = root.name + "_native_sole_support" }; mesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32; mesh.SetVertices(vertices); mesh.SetTriangles(indices, 0); mesh.RecalculateNormals(); mesh.RecalculateBounds(); build.generated.Add(mesh);
            var foundations = new GameObject(FoundationName); foundations.transform.SetParent(root.transform, false); foundations.AddComponent<MeshFilter>().sharedMesh = mesh;
            foundations.AddComponent<MeshRenderer>().sharedMaterial = AssetDatabase.LoadAssetAtPath<Material>("Assets/Resources/RealmOfAshes/StvorFormworkConcreteCrest.mat") ?? throw new InvalidOperationException("Missing native concrete footing material");
            return new JObject { ["type"] = "actual-native-sole-prisms-to-saved-soil", ["groundMinimum"] = low, ["groundMaximum"] = high, ["nativeBaseY"] = root.transform.position.y, ["groundDatumId"] = datumId, ["groundDatumReferenceY"] = datumReferenceY, ["groundDatumOffset"] = datumOffset, ["groundDatumY"] = datumY, ["minimumFullFootprintGroundClearance"] = datumY - high, ["maximumFoundationDepth"] = maxDepth, ["foundationLimit"] = foundationLimit, ["foundationPurpose"] = spec.Value<string>("foundationPurpose"), ["groundEmbed"] = .06, ["soleTriangles"] = bottom.Count, ["clippedGroundContactTriangles"] = contacts, ["nativeScalePreserved"] = true };
        }

        static List<Vector3[]> BottomTriangles(GameObject native)
        {
            float minimum = RenderedVertices(native).Min(p => p.y); var triangles = new List<Vector3[]>();
            foreach (var r in native.GetComponentsInChildren<MeshRenderer>(true).Where(r => r.enabled && r.gameObject.activeInHierarchy))
            {
                var f = r.GetComponent<MeshFilter>(); if (f == null || f.sharedMesh == null) continue;
                var vertices = f.sharedMesh.vertices; var indices = f.sharedMesh.triangles;
                for (int i = 0; i < indices.Length; i += 3)
                {
                    var p = new[] { f.transform.TransformPoint(vertices[indices[i]]), f.transform.TransformPoint(vertices[indices[i + 1]]), f.transform.TransformPoint(vertices[indices[i + 2]]) };
                    if (p.Max(v => v.y) <= minimum + .045f && Vector3.Cross(p[1] - p[0], p[2] - p[0]).normalized.y < -.2f && Mathf.Abs(Cross2(p[0], p[1], p[2])) > 1e-7f) triangles.Add(p);
                }
            }
            if (triangles.Count == 0)
            {
                // Curved soles have no horizontal bottom face. Only the actual lowest 4.5 cm contact strip is supported.
                var lower = ConvexHull(RenderedVertices(native).Where(p => p.y <= minimum + .045f));
                if (lower.Length >= 3) for (int i = 1; i < lower.Length - 1; i++) triangles.Add(new[] { new Vector3(lower[0].x, minimum, lower[0].y), new Vector3(lower[i].x, minimum, lower[i].y), new Vector3(lower[i + 1].x, minimum, lower[i + 1].y) });
            }
            return triangles;
        }

        static JObject ParentSupport(DressingBuild build, GameObject root, GameObject native, string id, bool walkFloorOnly)
        {
            GameObject parent = build.instances.TryGetValue(id, out var own) ? own : build.location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true).SingleOrDefault(m => m.StableObjectId == id)?.gameObject;
            Need(parent != null, "Missing explicit supportId " + id);
            var receipt = NativeBearingSupport(parent, root, native, true, walkFloorOnly); receipt["supportId"] = id;
            receipt["walkFloorOnly"] = walkFloorOnly; return receipt;
        }

        static bool TryMeshTop(GameObject root, float x, float z, out float height)
        {
            height = float.NegativeInfinity;
            foreach (var r in root.GetComponentsInChildren<MeshRenderer>(true).Where(r => r.enabled && r.gameObject.activeInHierarchy && r.name != FoundationName))
            {
                var f = r.GetComponent<MeshFilter>(); if (f == null || f.sharedMesh == null) continue;
                var v = f.sharedMesh.vertices; var ids = f.sharedMesh.triangles;
                for (int i = 0; i < ids.Length; i += 3)
                {
                    var p = new[] { f.transform.TransformPoint(v[ids[i]]), f.transform.TransformPoint(v[ids[i + 1]]), f.transform.TransformPoint(v[ids[i + 2]]) };
                    var normal = Vector3.Cross(p[1] - p[0], p[2] - p[0]).normalized;
                    if (normal.y < .95f || !InsideTriangle(new Vector2(x, z), p)) continue;
                    height = Mathf.Max(height, PlaneHeight(p, x, z));
                }
            }
            return !float.IsNegativeInfinity(height);
        }

        static void PersistGeometry(DressingBuild build)
        {
            if (!AssetDatabase.IsValidFolder(Art)) AssetDatabase.CreateFolder("Assets/Art/Kromka", "StvorCityDressing");
            var bundle = AssetDatabase.LoadAssetAtPath<Mesh>(GeometryPath);
            if (bundle == null) { bundle = new Mesh { name = "StvorCityDressingGeometry" }; AssetDatabase.CreateAsset(bundle, GeometryPath); }
            else foreach (var old in AssetDatabase.LoadAllAssetsAtPath(GeometryPath).Where(a => a != bundle)) Object.DestroyImmediate(old, true);
            foreach (var mesh in build.generated) AssetDatabase.AddObjectToAsset(mesh, bundle);
            EditorUtility.SetDirty(bundle);
        }

        static void Error(DressingBuild build, string id, string kind, string detail) => build.errors.Add(new JObject { ["id"] = id, ["kind"] = kind, ["detail"] = detail });
        static string ShaText(string value) { using var sha = SHA256.Create(); return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(value))).Replace("-", "").ToLowerInvariant(); }
        static string FileSha(string path) { using var sha = SHA256.Create(); return BitConverter.ToString(sha.ComputeHash(File.ReadAllBytes(path))).Replace("-", "").ToLowerInvariant(); }
        static string ProtectedCity(JObject city) { var copy = (JObject)city.DeepClone(); copy["objects"] = new JArray(city["objects"].OfType<JObject>().Where(r => !Owned(r.Value<string>("id"))).OrderBy(r => r.Value<string>("id"), StringComparer.Ordinal).Select(r => r.DeepClone())); return ShaText(copy.ToString(Formatting.None)); }
        static string ProtectedGeometry(RoaUnityLocationScene location)
        {
            string AssetId(Object asset) => asset == null ? null : AssetDatabase.TryGetGUIDAndLocalFileIdentifier(asset, out string guid, out long local) ? guid + ":" + local : asset.name;
            var rows = new JArray(); var hashes = new Dictionary<Mesh, string>();
            foreach (var t in location.GetComponentsInChildren<Transform>(true).Where(t => t != location.transform.Find(Owner) && !HasOwnedAncestor(t, location.transform)).OrderBy(t => AnimationUtility.CalculateTransformPath(t, location.transform), StringComparer.Ordinal))
            {
                var row = new JObject { ["path"] = AnimationUtility.CalculateTransformPath(t, location.transform), ["trs"] = Trs(t), ["active"] = t.gameObject.activeSelf };
                var f = t.GetComponent<MeshFilter>();
                if (f != null && f.sharedMesh != null)
                {
                    if (!hashes.TryGetValue(f.sharedMesh, out string digest)) { digest = MeshDigest(f.sharedMesh); hashes.Add(f.sharedMesh, digest); }
                    row["mesh"] = AssetId(f.sharedMesh); row["geometrySHA256"] = digest;
                }
                var r = t.GetComponent<Renderer>(); if (r != null) row["renderer"] = new JObject { ["enabled"] = r.enabled, ["materials"] = new JArray(r.sharedMaterials.Select(AssetId)) };
                row["colliders"] = new JArray(t.GetComponents<Collider>().Select(ColliderRecord)); rows.Add(row);
            }
            return ShaText(rows.ToString(Formatting.None));
        }
        static string MeshDigest(Mesh mesh)
        {
            using var stream = new MemoryStream(); using var writer = new BinaryWriter(stream);
            foreach (var p in mesh.vertices) { writer.Write(p.x); writer.Write(p.y); writer.Write(p.z); }
            foreach (var i in mesh.triangles) writer.Write(i);
            foreach (var uv in mesh.uv) { writer.Write(uv.x); writer.Write(uv.y); }
            foreach (var c in mesh.colors32) { writer.Write(c.r); writer.Write(c.g); writer.Write(c.b); writer.Write(c.a); }
            writer.Flush(); using var sha = SHA256.Create(); return BitConverter.ToString(sha.ComputeHash(stream.ToArray())).Replace("-", "").ToLowerInvariant();
        }
        static bool HasOwnedAncestor(Transform t, Transform location) { while (t != null && t != location) { if (t.name == Owner) return true; t = t.parent; } return false; }
        static void WriteBuildReport(DressingBuild build, string path, string status)
        {
            var report = new JObject { ["status"] = status, ["locationId"] = "sluiceCity", ["scene"] = ScenePath, ["planSHA256"] = FileSha(PlanPath), ["roadMask"] = build.roads.MaskPath, ["roadMaskSHA256"] = build.roads.MaskSHA256, ["roadClearance"] = build.roads.Clearance, ["protectedCitySHA256"] = ProtectedCity(build.city), ["protectedGeometrySHA256"] = ProtectedGeometry(build.location), ["items"] = build.measured, ["errors"] = build.errors, ["itemCount"] = build.instances.Count, ["plotCount"] = 32, ["movementAccepted"] = false, ["visualAccepted"] = false };
            if (status.StartsWith("SAVED", StringComparison.Ordinal)) { report["sceneSHA256"] = FileSha(ScenePath); report["citySHA256"] = FileSha(CityPath); }
            File.WriteAllText(path, report.ToString(Formatting.Indented) + "\n");
        }
    }
}
#endif
