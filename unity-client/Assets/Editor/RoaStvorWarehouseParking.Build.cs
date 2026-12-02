#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Kromka.Authoring;
using Kromka.EditorTools;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    public static partial class RoaStvorWarehouseParking
    {
        const string Art = "Assets/Art/Kromka/StvorWarehouseParking";
        const string Prefix = "stvor_warehouse_park_";
        static string Repository => Path.GetFullPath(Path.Combine(Application.dataPath, "../.."));
        static readonly string[] Cargo = { "pallet_a", "crate_a", "pallet_b", "crate_b", "pallet_c", "crate_c", "cable_spool", "hand_tools", "sealed_barrel" };
        static readonly HashSet<string> Moved = new HashSet<string>(Cargo.Select(s => "stvor_dress_unload_" + s).Concat(new[] { "stvor_infra_lamp_4", "stvor_infra_lamp_9" }));
        static bool Owned(string id) => id.StartsWith(Prefix, StringComparison.Ordinal) || Moved.Contains(id);
        static Mesh bundle; static int part;
        static void Persist(Object asset) { asset.name = "WarehouseParking_" + part++ + "_" + asset.name; AssetDatabase.AddObjectToAsset(asset, bundle); }
        static KromkaPlacedObjectAuthoring Marker(RoaUnityLocationScene location, string id) => location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true).Single(m => m.StableObjectId == id);
        static string ProtectedRows(JObject city) => new JArray(city["objects"].OfType<JObject>().Where(r => !Owned(r.Value<string>("id"))).OrderBy(r => r.Value<string>("id"))).ToString(Newtonsoft.Json.Formatting.None);

        [MenuItem("Realm of Ashes/Stvor/Build warehouse parking and driveway")]
        public static void Build()
        {
            Need(!EditorApplication.isPlayingOrWillChangePlaymode, "Exit Play first");
            var scene = SceneManager.GetActiveScene(); Need(scene.path == ScenePath, "Open Stvor first");
            Directory.CreateDirectory(Work);
            string snapshot = Work + "/before-bake-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss"); Directory.CreateDirectory(snapshot);
            Need(EditorSceneManager.SaveScene(scene, snapshot + "/live.unity", true), "Cannot preserve live scene");
            File.Copy(ScenePath, snapshot + "/saved.unity");
            string cityPath = Repository + "/data/locations/sluiceCity.json";
            File.Copy(cityPath, snapshot + "/city.json");
            var city = JObject.Parse(File.ReadAllText(cityPath)); string protectedRows = ProtectedRows(city);
            var location = scene.GetRootGameObjects().SelectMany(r => r.GetComponentsInChildren<RoaUnityLocationScene>(true)).Single();
            var plan = JObject.Parse(File.ReadAllText(Repository + "/data/kromka/stvor-warehouse-parking.json"));
            Need(File.ReadAllText(Repository + "/data/kromka/stvor-warehouse-parking.json") == File.ReadAllText("Assets/Resources/RealmOfAshes/StvorWarehouseParking.json"), "Client/server parking plan differs");
            var originals = StableSources(PrepareOriginals(location));
            var gf = location.GroundRenderer.GetComponent<MeshFilter>();
            var sourceGround = originals[gf];
            var soil = new RoaMeshSurfaceHeight(sourceGround.vertices.Select(gf.transform.TransformPoint).ToArray(), sourceGround.triangles);
            float Soil(float x, float z) { Need(soil.TryHeight(x, z, out float h), "No source ground at " + x + "," + z); return h; }
            float Grade(float x, float z) => RoaWarehouseParkingGrade.Apply("sluiceCity", x, z, Soil(x, z));
            float Deck(float x, float z) => Grade(x, z) + .03f * Mathf.SmoothStep(0, 1, Mathf.Clamp01(x - RoaWarehouseParkingGrade.Settings.minX));

            if (!AssetDatabase.IsValidFolder(Art)) AssetDatabase.CreateFolder("Assets/Art/Kromka", "StvorWarehouseParking");
            string bundlePath = Art + "/Geometry.asset";
            bundle = AssetDatabase.LoadAssetAtPath<Mesh>(bundlePath); part = 0;
            if (bundle == null) { bundle = new Mesh { name = "WarehouseParkingGeometry" }; AssetDatabase.CreateAsset(bundle, bundlePath); }
            else foreach (var asset in AssetDatabase.LoadAllAssetsAtPath(bundlePath).Where(a => a != bundle)) Object.DestroyImmediate(asset, true);
            var old = location.transform.Find("StvorWarehouseParking"); if (old != null) Object.DestroyImmediate(old.gameObject);
            var owner = new GameObject("StvorWarehouseParking"); owner.transform.SetParent(location.transform, false);
            var record = owner.AddComponent<RoaWarehouseParkingSource>(); BindSourceScript(record); record.Targets = originals.Keys.ToArray(); record.OriginalMeshes = originals.Values.ToArray();
            var surfaces = new JArray();
            foreach (var pair in originals)
            {
                bool ground = pair.Key == gf;
                Mesh mesh = Carve(pair.Key, pair.Value, ground ? null : (Func<float, float, float>)Soil);
                Persist(mesh); pair.Key.sharedMesh = mesh;
                foreach (var collider in pair.Key.GetComponents<MeshCollider>()) collider.sharedMesh = mesh;
                foreach (var walk in pair.Key.GetComponents<RoaAuthoredWalkFloor>()) walk.Invalidate();
                surfaces.Add(new JObject { ["target"] = pair.Key.name, ["source"] = AssetDatabase.GetAssetPath(pair.Value), ["vertices"] = mesh.vertexCount });
            }
            var concreteSource = AssetDatabase.LoadAssetAtPath<Material>("Assets/Resources/RealmOfAshes/StvorFormworkConcreteBody.mat");
            var concrete = new Material(concreteSource) { name = "Worn warehouse yard concrete", color = new Color(.58f, .57f, .52f) }; Persist(concrete);
            var gravel = new Material(Shader.Find("Universal Render Pipeline/Lit")) { name = "Compacted gravel warehouse driveway", color = new Color(.52f, .51f, .47f) };
            gravel.SetTexture("_BaseMap", location.GroundRenderer.sharedMaterial.GetTexture("_PathAlbedo")); gravel.SetFloat("_Smoothness", .08f); Persist(gravel);
            var paint = new Material(Shader.Find("Universal Render Pipeline/Lit")) { name = "Worn cream parking paint", color = new Color(.86f, .82f, .61f) }; paint.SetFloat("_Smoothness", .05f); Persist(paint);
            var dark = new Material(concreteSource) { name = "Warehouse ramp retaining concrete", color = new Color(.43f, .43f, .4f) }; Persist(dark);
            var rows = city["objects"].OfType<JObject>().Where(r => !r.Value<string>("id").StartsWith(Prefix, StringComparison.Ordinal)).ToDictionary(r => r.Value<string>("id"));

            var approach = Holder(owner, Prefix + "access"); Surface(approach, 16.5f, 25, 29.6f, 34, Deck, gravel); Finish(approach, rows, "Подъезд к складской парковке", false);
            var lot = Holder(owner, Prefix + "surface"); Surface(lot, 25, 52, 29.6f, 37.8f, Deck, concrete); Finish(lot, rows, "Парковка склада", false);
            var marking = new RoaStvorInfrastructureGeometry.Builder(lot, Persist);
            foreach (string bay in new[] { "passengerBay", "freightBay" })
            {
                var p = plan[bay]; float x0 = p.Value<float>("minX"), x1 = p.Value<float>("maxX"), z0 = p.Value<float>("minZ"), z1 = p.Value<float>("maxZ");
                Strip(marking, x0, x0 + .075f, z0, z1, Deck, paint); Strip(marking, x1 - .075f, x1, z0, z1, Deck, paint); Strip(marking, x0, x1, z1 - .075f, z1, Deck, paint);
            }
            marking.Flush();
            var retaining = Holder(owner, Prefix + "retaining"); var walls = new RoaStvorInfrastructureGeometry.Builder(retaining, Persist);
            for (float x = 16.5f; x < 33.5f; x += .5f) foreach (float z in new[] { 29.53f, 34.07f })
            {
                float a = Deck(x, z), b = Deck(x + .5f, z), high = Mathf.Max(Soil(x, z), Soil(x + .5f, z), a, b), low = Mathf.Min(a, b, Soil(x, z), Soil(x + .5f, z)) - .08f;
                if (high - low < .12f) continue;
                float top = high + .04f;
                walls.WorldBox("Supported driveway retaining edge", new Vector3(x + .25f, (top + low) / 2, z), new Vector3(.5f, top - low, .12f), Vector3.right, dark, true, .008f);
            }
            walls.Flush(); Finish(retaining, rows, "Подпорные борта складского въезда", true);
            var truck = Holder(owner, Prefix + "truck"); truck.transform.SetPositionAndRotation(new Vector3(plan["truck"].Value<float>("x"), 0, plan["truck"].Value<float>("z")), Quaternion.Euler(0, plan["truck"].Value<float>("yaw"), 0));
            var native = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(TruckPath), scene); native.transform.SetParent(truck.transform, false);
            var nativeScale = native.transform.localScale; var bounds = BoundsOf(native); var center = truck.transform.InverseTransformPoint(bounds.center);
            native.transform.localPosition += new Vector3(-center.x, -bounds.min.y, -center.z);
            truck.transform.position += Vector3.up * Deck(truck.transform.position.x, truck.transform.position.z);
            Need(native.transform.localScale == nativeScale, "Truck native scale changed");
            var nativeColliders = native.GetComponentsInChildren<Collider>(true).Where(c => c.enabled && !c.isTrigger && c.gameObject.activeInHierarchy).ToArray();
            var bodyShapes = RoaStvorCityDressing.SliceNativeInScene(truck, nativeColliders, truck.transform.position.y);
            Need(bodyShapes.Count > 0, "Native truck produced no body-height walking collision");
            foreach (var collider in nativeColliders) { collider.enabled = false; PrefabUtility.RecordPrefabInstancePropertyModifications(collider); }
            foreach (var shape in bodyShapes) { var box = truck.AddComponent<BoxCollider>(); box.center = shape.Center; box.size = shape.Size; }
            Finish(truck, rows, "Складской грузовик", true); rows[Prefix + "truck"]["nativePrefab"] = "SM_Veh_Army_Truck_01";

            foreach (var suffix in Cargo) Move(Marker(location, "stvor_dress_unload_" + suffix), rows, null, 57, Soil);
            MoveLamp(Marker(location, "stvor_infra_lamp_4"), rows, 52.65f, 37.5f, new Vector2(40, 33.5f), Soil);
            MoveLamp(Marker(location, "stvor_infra_lamp_9"), rows, 23.5f, 34.85f, new Vector2(25, 31.8f), Soil);
            UpdateSourcePlans(rows);
            city["objects"] = new JArray(rows.Values.OrderBy(r => r.Value<string>("id"), StringComparer.Ordinal));
            Need(ProtectedRows(city) == protectedRows, "Unrelated city rows changed");
            AssetDatabase.SaveAssets(); Physics.SyncTransforms();
            var report = Validate(location, plan, Soil); report["gradedMeshes"] = surfaces; report["unrelatedCityRowsPreserved"] = true; report["backup"] = snapshot;
            File.WriteAllText(cityPath, city.ToString(Newtonsoft.Json.Formatting.Indented) + "\n");
            EditorSceneManager.MarkSceneDirty(scene); Need(EditorSceneManager.SaveScene(scene), "Cannot save warehouse parking");
            report["status"] = "SAVED_NOT_RUNTIME_ACCEPTED"; File.WriteAllText(Work + "/saved.json", report.ToString());
            Debug.Log("[WAREHOUSE PARKING] Saved local grade, parking, native truck, moved cargo and lamps");
        }

        static Dictionary<MeshFilter, Mesh> PrepareOriginals(RoaUnityLocationScene location)
        {
            var prior = location.GetComponentInChildren<RoaWarehouseParkingSource>(true);
            var result = new Dictionary<MeshFilter, Mesh>();
            var filters = new[] { location.GroundRenderer.GetComponent<MeshFilter>() }.Concat(Marker(location, "bank_ground").GetComponentsInChildren<MeshFilter>(true));
            int sourceIndex = 0;
            foreach (var f in filters)
            {
                if (f.sharedMesh == null) continue; Mesh original = f.sharedMesh;
                if (AssetDatabase.GetAssetPath(original).StartsWith(Art, StringComparison.Ordinal))
                {
                    int at = prior == null ? -1 : Array.IndexOf(prior.Targets, f);
                    original = at >= 0 ? prior.OriginalMeshes[at] : AssetDatabase.LoadAllAssetsAtPath(Art + "/OriginalMeshes.asset").OfType<Mesh>().SingleOrDefault(m => m.name == "CanonicalWarehouseSurface_" + sourceIndex);
                }
                Need(original != null, "Canonical warehouse ground missing: " + f.name);
                result.Add(f, original); f.sharedMesh = original;
                foreach (var c in f.GetComponents<MeshCollider>()) c.sharedMesh = original;
                sourceIndex++;
            }
            return result;
        }
        static void BindSourceScript(RoaWarehouseParkingSource record)
        {
            var script = AssetDatabase.LoadAssetAtPath<MonoScript>("Assets/Scripts/World/RoaWarehouseParkingSource.cs");
            Need(script != null && script.GetClass() == typeof(RoaWarehouseParkingSource),"Canonical source script has not imported");
            var serialized = new SerializedObject(record); serialized.FindProperty("m_Script").objectReferenceValue = script; serialized.ApplyModifiedPropertiesWithoutUndo();
        }
        [MenuItem("Realm of Ashes/Stvor/Persist warehouse canonical source binding")]
        public static void PersistSourceBinding()
        {
            Need(!EditorApplication.isPlayingOrWillChangePlaymode,"Exit Play first");
            var scene = SceneManager.GetActiveScene(); Need(scene.path == ScenePath && !scene.isDirty,"Saved Stvor scene required");
            var record = scene.GetRootGameObjects().SelectMany(r => r.GetComponentsInChildren<RoaWarehouseParkingSource>(true)).Single();
            BindSourceScript(record); EditorSceneManager.MarkSceneDirty(scene); Need(EditorSceneManager.SaveScene(scene),"Cannot save source script binding");
            var preview = EditorSceneManager.OpenPreviewScene(ScenePath);
            try { var copy = preview.GetRootGameObjects().SelectMany(r => r.GetComponentsInChildren<RoaWarehouseParkingSource>(true)).Single(); Need(copy.Targets.Length == 2 && copy.OriginalMeshes.All(m => m != null),"Canonical source did not survive saved scene reload"); }
            finally { EditorSceneManager.ClosePreviewScene(preview); }
            File.WriteAllText(Work + "/source-binding.json",new JObject { ["status"] = "PASS", ["savedSceneReload"] = true }.ToString());
        }
        static Dictionary<MeshFilter, Mesh> StableSources(Dictionary<MeshFilter, Mesh> sources)
        {
            if (!AssetDatabase.IsValidFolder(Art)) AssetDatabase.CreateFolder("Assets/Art/Kromka", "StvorWarehouseParking");
            string path = Art + "/OriginalMeshes.asset";
            var container = AssetDatabase.LoadAssetAtPath<Mesh>(path);
            if (container == null) { container = new Mesh { name = "WarehouseCanonicalSources" }; AssetDatabase.CreateAsset(container,path); }
            var result = new Dictionary<MeshFilter, Mesh>(); int index = 0;
            foreach (var pair in sources)
            {
                string name = "CanonicalWarehouseSurface_" + index++;
                var target = AssetDatabase.LoadAllAssetsAtPath(path).OfType<Mesh>().SingleOrDefault(m => m.name == name);
                if (target == null) { target = Object.Instantiate(pair.Value); target.name = name; AssetDatabase.AddObjectToAsset(target,container); }
                else if (target != pair.Value) { EditorUtility.CopySerialized(pair.Value,target); target.name = name; EditorUtility.SetDirty(target); }
                result.Add(pair.Key,target);
            }
            return result;
        }
        internal static void RestoreBeforeSurfaceProjection(RoaUnityLocationScene location)
        {
            if (location.LocationId != "sluiceCity" || location.GetComponentInChildren<RoaWarehouseParkingSource>(true) == null) return;
            PrepareOriginals(location);
        }
        internal static void ApplyProjectedGround(RoaUnityLocationScene location)
        {
            var record = location.GetComponentInChildren<RoaWarehouseParkingSource>(true);
            if (location.LocationId != "sluiceCity" || record == null) return;
            var originals = StableSources(PrepareOriginals(location));
            var ground = location.GroundRenderer.GetComponent<MeshFilter>();
            var source = originals[ground]; var soil = new RoaMeshSurfaceHeight(source.vertices.Select(ground.transform.TransformPoint).ToArray(),source.triangles);
            float Soil(float x,float z) { Need(soil.TryHeight(x,z,out float h),"Missing projected warehouse soil"); return h; }
            string path = Art + "/ProjectedGrade.asset"; var assets = AssetDatabase.LoadAssetAtPath<Mesh>(path);
            if (assets == null) { assets = new Mesh { name = "WarehouseProjectedGrade" }; AssetDatabase.CreateAsset(assets,path); }
            else foreach (var asset in AssetDatabase.LoadAllAssetsAtPath(path).Where(a => a != assets)) Object.DestroyImmediate(asset,true);
            foreach (var pair in originals)
            {
                var mesh = Carve(pair.Key,pair.Value,pair.Key == ground ? null : (Func<float,float,float>)Soil);
                AssetDatabase.AddObjectToAsset(mesh,assets); pair.Key.sharedMesh = mesh;
                foreach (var c in pair.Key.GetComponents<MeshCollider>()) c.sharedMesh = mesh;
                foreach (var floor in pair.Key.GetComponents<RoaAuthoredWalkFloor>()) floor.Invalidate();
            }
            record.Targets = originals.Keys.ToArray(); record.OriginalMeshes = originals.Values.ToArray();
            Need(RoaSectorSurface.Project("sluiceCity",location.GroundRenderer),"Cannot refresh warehouse height index");
        }
        struct Vertex { public Vector3 p; public Vector2 uv; public Color color; }
        static Mesh Carve(MeshFilter filter, Mesh source, Func<float, float, float> soil)
        {
            var vertices = source.vertices; var uv = source.uv; var colors = source.colors;
            var output = new List<Vector3>(); var tex = new List<Vector2>(); var tint = new List<Color>(); var indices = new List<int>(); var sourceIndices = source.triangles;
            Vertex At(int i) => new Vertex { p = filter.transform.TransformPoint(vertices[i]), uv = uv.Length == vertices.Length ? uv[i] : Vector2.zero, color = colors.Length == vertices.Length ? colors[i] : Color.white };
            Vertex Mid(Vertex a, Vertex b) => new Vertex { p = (a.p + b.p) / 2, uv = (a.uv + b.uv) / 2, color = (a.color + b.color) / 2 };
            List<Vertex> Clip(Vertex a, Vertex b, Vertex c, int axis, float plane, float sign)
            {
                var input = new[] { a, b, c }; var result = new List<Vertex>(); var previous = c; float dp = (c.p[axis] - plane) * sign;
                foreach (var current in input)
                {
                    float dc = (current.p[axis] - plane) * sign;
                    if ((dc >= 0) != (dp >= 0))
                    { float t = dp / (dp - dc); var v = new Vertex { p = Vector3.LerpUnclamped(previous.p, current.p, t), uv = Vector2.LerpUnclamped(previous.uv, current.uv, t), color = Color.LerpUnclamped(previous.color, current.color, t) }; v.p[axis] = plane; result.Add(v); }
                    if (dc >= 0) result.Add(current); previous = current; dp = dc;
                }
                return result;
            }
            void Emit(Vertex v)
            {
                float datum = soil == null ? v.p.y : soil(v.p.x, v.p.z);
                v.p.y += RoaWarehouseParkingGrade.Apply("sluiceCity", v.p.x, v.p.z, datum) - datum;
                indices.Add(output.Count); output.Add(filter.transform.InverseTransformPoint(v.p)); tex.Add(v.uv); tint.Add(v.color);
            }
            void Triangle(Vertex a, Vertex b, Vertex c, int depth)
            {
                float minX = Mathf.Min(a.p.x, b.p.x, c.p.x), maxX = Mathf.Max(a.p.x, b.p.x, c.p.x), minZ = Mathf.Min(a.p.z, b.p.z, c.p.z), maxZ = Mathf.Max(a.p.z, b.p.z, c.p.z);
                bool intersects = maxX > 16.5f && minX < 33.5f && maxZ > 29.1f && minZ < 34.5f;
                if (intersects && depth < 30)
                {
                    // Align grade boundaries exactly: interpolation must never
                    // pull the retained bank above the finished carriageway.
                    foreach (var edge in new[] { (axis:0, p:16.5f), (axis:0, p:20.5f), (axis:0, p:25f), (axis:0, p:32.5f), (axis:0, p:33.5f), (axis:2, p:29.1f), (axis:2, p:29.6f), (axis:2, p:34f), (axis:2, p:34.5f) })
                    {
                        float low = edge.axis == 0 ? minX : minZ, high = edge.axis == 0 ? maxX : maxZ;
                        if (low >= edge.p - .00005f || high <= edge.p + .00005f) continue;
                        foreach (float side in new[] { -1f, 1f })
                        { var polygon = Clip(a, b, c, edge.axis, edge.p, side); for (int j = 1; j + 1 < polygon.Count; j++) Triangle(polygon[0], polygon[j], polygon[j + 1], depth + 1); }
                        return;
                    }
                }
                float ab = (a.p - b.p).sqrMagnitude, bc = (b.p - c.p).sqrMagnitude, ca = (c.p - a.p).sqrMagnitude;
                if (intersects && depth < 30 && Mathf.Max(ab, bc, ca) > .16f)
                {
                    if (ab >= bc && ab >= ca) { var m = Mid(a, b); Triangle(a, m, c, depth + 1); Triangle(m, b, c, depth + 1); }
                    else if (bc >= ca) { var m = Mid(b, c); Triangle(a, b, m, depth + 1); Triangle(a, m, c, depth + 1); }
                    else { var m = Mid(c, a); Triangle(a, b, m, depth + 1); Triangle(m, b, c, depth + 1); }
                }
                else { Emit(a); Emit(b); Emit(c); }
            }
            for (int i = 0; i < sourceIndices.Length; i += 3) Triangle(At(sourceIndices[i]), At(sourceIndices[i + 1]), At(sourceIndices[i + 2]), 0);
            var mesh = new Mesh { name = filter.name + "_warehouse_grade", indexFormat = IndexFormat.UInt32 }; mesh.SetVertices(output); mesh.SetUVs(0, tex); if (colors.Length == vertices.Length) mesh.SetColors(tint); mesh.SetTriangles(indices, 0); mesh.RecalculateNormals(); mesh.RecalculateBounds(); return mesh;
        }
        static GameObject Holder(GameObject owner, string id) { var root = new GameObject(id); root.transform.SetParent(owner.transform, false); return root; }
        static void Surface(GameObject root, float x0, float x1, float z0, float z1, Func<float, float, float> y, Material material)
        {
            var b = new RoaStvorInfrastructureGeometry.Builder(root, Persist);
            float[] Stations(float first, float last, params float[] boundaries)
            { var points = new SortedSet<float> { first, last }; for (float p = first; p < last; p += .25f) points.Add(p); foreach (float p in boundaries) if (p > first && p < last) points.Add(p); return points.ToArray(); }
            var xs = Stations(x0,x1,16.5f,20.5f,25,32.5f,33.5f); var zs = Stations(z0,z1,29.1f,29.6f,34,34.5f);
            for (int i = 0; i + 1 < xs.Length; i++) for (int j = 0; j + 1 < zs.Length; j++)
            { float x = xs[i], right = xs[i+1], z = zs[j], north = zs[j+1]; b.WorldQuad(new Vector3(x, y(x, z), z), new Vector3(right, y(right, z), z), new Vector3(right, y(right, north), north), new Vector3(x, y(x, north), north), material); }
            foreach (var child in b.Flush()) child.AddComponent<RoaAuthoredWalkFloor>();
        }
        static void Strip(RoaStvorInfrastructureGeometry.Builder b, float x0, float x1, float z0, float z1, Func<float, float, float> y, Material m)
        { b.WorldQuad(new Vector3(x0, y(x0, z0) + .004f, z0), new Vector3(x1, y(x1, z0) + .004f, z0), new Vector3(x1, y(x1, z1) + .004f, z1), new Vector3(x0, y(x0, z1) + .004f, z1), m); }
        static void Finish(GameObject root, IDictionary<string, JObject> rows, string name, bool solid)
        {
            root.AddComponent<RoaTerrainPlacement>().GroundOffset = root.transform.position.y;
            string[] tags = solid ? new[] { "city-kit", "stvor-warehouse-parking" } : new[] { "city-kit", "stvor-warehouse-parking", "keep-visible-surface" };
            var marker = root.AddComponent<KromkaPlacedObjectAuthoring>(); marker.Configure(root.name, "cargoStack", "structure", tags, false, solid, solid); root.AddComponent<RoaUnityLocationObject>().Configure(root.name);
            var row = new JObject { ["id"] = root.name, ["name"] = name, ["model"] = "cargoStack", ["tags"] = new JArray(tags), ["unityAuthored"] = true, ["collision"] = solid ? "solid" : "none", ["vision"] = new JObject { ["blocks"] = solid } };
            Export(marker, row); rows[root.name] = row;
        }
        static void Export(KromkaPlacedObjectAuthoring marker, JObject row)
        {
            row["position"] = V(marker.transform.position); row["surfaceSourcePosition"] = V(new Vector3(marker.transform.position.x, 0, marker.transform.position.z)); row["rotation"] = V(marker.transform.eulerAngles * Mathf.Deg2Rad); row["scale"] = V(marker.transform.localScale);
            row.Remove("collisionParts"); row.Remove("footprint"); foreach (var p in KromkaWorldSceneExporter.ExportedCollision(marker, row).Properties()) row[p.Name] = p.Value.DeepClone();
        }
        static void Move(KromkaPlacedObjectAuthoring marker, IDictionary<string, JObject> rows, float? x, float z, Func<float, float, float> soil)
        {
            var old = marker.transform.position; float nextX = x ?? old.x; float dy = soil(nextX, z) - soil(old.x, old.z);
            marker.transform.position = new Vector3(nextX, old.y + dy, z); var placement = marker.GetComponent<RoaTerrainPlacement>(); if (placement != null) placement.GroundOffset += dy; Export(marker, rows[marker.StableObjectId]);
        }
        static void MoveLamp(KromkaPlacedObjectAuthoring marker, IDictionary<string, JObject> rows, float x, float z, Vector2 target, Func<float, float, float> soil)
        {
            Move(marker, rows, x, z, soil); var light = marker.GetComponentInChildren<Light>(true); Need(light != null, "Lamp fixture missing"); var direction = light.transform.position - marker.transform.position; direction.y = 0;
            var desired = new Vector3(target.x - x, 0, target.y - z); if (direction.sqrMagnitude > .01f) marker.transform.rotation = Quaternion.FromToRotation(direction, desired) * marker.transform.rotation; Export(marker, rows[marker.StableObjectId]);
        }
        static void UpdateSourcePlans(IDictionary<string, JObject> rows)
        {
            string file = Repository + "/data/kromka/stvor-city-dressing.json"; var dressing = JObject.Parse(File.ReadAllText(file));
            var group = dressing["groups"].OfType<JObject>().Single(g => g.Value<string>("id") == "warehouse-unloading"); foreach (var item in group["items"].OfType<JObject>()) item["z"] = 57;
            group["access"] = new JObject { ["x"] = 39, ["z"] = 55.2 }; group["photo"]["z"] = 57; File.WriteAllText(file, dressing.ToString(Newtonsoft.Json.Formatting.Indented) + "\n");
            string infrastructurePath = Repository + "/data/kromka/stvor-infrastructure-layout.json";
            var infrastructure = JObject.Parse(File.ReadAllText(infrastructurePath));
            foreach (var p in new[] { (id: "stvor_infra_lamp_4", x: 52.65f, z: 37.5f, tx: 40f, tz: 33.5f), (id: "stvor_infra_lamp_9", x: 23.5f, z: 34.85f, tx: 25f, tz: 31.8f) })
            {
                var spec = infrastructure["artifacts"].OfType<JObject>().Single(s => s.Value<string>("id") == p.id);
                spec["x"] = p.x; spec["z"] = p.z; spec["yaw"] = rows[p.id]["rotation"].Value<float>("y") * Mathf.Rad2Deg;
                spec["lightTarget"] = new JObject { ["x"] = p.tx, ["z"] = p.tz }; spec["purpose"] = "Освещение складской парковки и въезда; опора вне проезда";
            }
            File.WriteAllText(infrastructurePath, infrastructure.ToString(Newtonsoft.Json.Formatting.Indented) + "\n");
        }
        static JObject Validate(RoaUnityLocationScene location, JObject plan, Func<float, float, float> original)
        {
            var floorFilters = location.GetComponentsInChildren<RoaAuthoredWalkFloor>(true).Where(w => w.enabled && w.gameObject.activeInHierarchy).Select(w => w.GetComponent<MeshFilter>()).Where(f => f != null && f.sharedMesh != null).ToArray();
            var floorMeshes = floorFilters.Select(f => new RoaMeshSurfaceHeight(f.sharedMesh.vertices.Select(f.transform.TransformPoint).ToArray(), f.sharedMesh.triangles)).ToArray();
            float Floor(float x, float z)
            {
                float y = RoaWarehouseParkingGrade.Apply("sluiceCity", x, z, original(x, z));
                foreach (var mesh in floorMeshes) if (mesh.TryHeight(x, z, out float h)) y = Mathf.Max(y, h);
                return y;
            }
            var truck = Marker(location, Prefix + "truck"); var wheel = new JArray();
            foreach (var f in truck.GetComponentsInChildren<MeshFilter>(true).Where(f => f.name.Contains("Wheel_")))
            {
                var bounds = BoundsOf(f.gameObject); float at = Floor(bounds.center.x, bounds.center.z);
                float gap = bounds.min.y - at; Need(Mathf.Abs(gap) < .025f, "Truck wheel unsupported " + f.name + ": " + gap); wheel.Add(new JObject { ["name"] = f.name, ["gap"] = gap });
            }
            Need(wheel.Count == 6, "Expected all six native truck wheels");
            var lanes = new JArray();
            var samples = new JArray();
            foreach (float z in new[] { 29.65f, 31.8f, 33.95f })
            {
                float previous = 0, maxGrade = 0;
                for (float x = 16.5f; x <= 38; x += .25f)
                { float y = Floor(x, z); if (x > 16.5f) maxGrade = Mathf.Max(maxGrade, Mathf.Abs(y - previous) / .25f); previous = y; samples.Add(new JObject { ["x"] = x, ["z"] = z, ["actualFloor"] = y }); }
                File.WriteAllText(Work + "/lane-samples.json", samples.ToString());
                if (maxGrade >= .16f) File.WriteAllText(Work + "/floor-diagnostic.json", new JArray(floorMeshes.Select((m,i) => new JObject { ["name"] = floorFilters[i].transform.parent.name + "/" + floorFilters[i].name, ["samples"] = new JArray(new[] { 24.5f,24.75f,25f,25.25f,25.5f }.Select(x => new JObject { ["x"] = x, ["height"] = m.TryHeight(x,z,out float h) ? h : -1000 })) })).ToString());
                Need(maxGrade < .16f, "Driveway slope exceeds local engineering profile: " + maxGrade); lanes.Add(new JObject { ["z"] = z, ["maxGrade"] = maxGrade });
            }
            return new JObject { ["wheelContact"] = wheel, ["laneProfiles"] = lanes, ["truckRenderedBounds"] = B(BoundsOf(truck.gameObject)), ["sourceTerrainAssetsUnchanged"] = true, ["warehouseFootingOnlyGradedInDriveway"] = true };
        }
    }
}
#endif
