#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Reflection;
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
    // Native bunker modules retain their authored dimensions. Fill the two gaps
    // between the 2.56 m doorway module and the 5 m wide vestibule, plus its header.
    public static class RoaStvorBankEntranceClosure
    {
        const string RootName = "BankFacadeClosure";
        const string City = "Assets/Scenes/Kromka/Locations/sluiceCity.unity";
        const string Data = "../data/locations/sluiceCity.json";
        const string MeshPath = "Assets/Art/Kromka/StvorBank/EntranceClosure.asset";
        const string Output = "Logs/BankEntranceClosure";
        static void Need(bool ok, string message) { if (!ok) throw new InvalidOperationException(message); }
        public static void ApplyBatch()
        {
            try { Apply(); EditorApplication.Exit(0); }
            catch (Exception error) { Debug.LogException(error); EditorApplication.Exit(1); }
        }
        public static void Apply()
        {
            Need(!EditorApplication.isPlayingOrWillChangePlaymode, "Exit Play before authoring");
            for (int i = 0; i < UnityEngine.SceneManagement.SceneManager.sceneCount; i++)
                Need(!UnityEngine.SceneManagement.SceneManager.GetSceneAt(i).isDirty, "Preserve unsaved scene first");
            Directory.CreateDirectory(Output);
            string backup = Output + "/before-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss"); Directory.CreateDirectory(backup);
            File.Copy(City, backup + "/city.unity"); File.Copy(Data, backup + "/city.json");
            foreach (string path in new[] { MeshPath, MeshPath.Replace(".asset", "Right.asset"), MeshPath.Replace(".asset", "Header.asset") })
                if (File.Exists(path)) File.Copy(path, backup + "/" + Path.GetFileName(path));
            var scene = EditorSceneManager.OpenScene(City);
            var location = scene.GetRootGameObjects().SelectMany(g => g.GetComponentsInChildren<RoaUnityLocationScene>(true)).Single();
            var entry = location.GetComponentsInChildren<RoaUnityLocationObject>(true).Single(o => o.ObjectId == "stvor_bank_entrance");
            string before = ProtectedGeometry(location);
            var data = JObject.Parse(File.ReadAllText(Data)); var beforeData = (JObject)data.DeepClone();
            var row = data["objects"].OfType<JObject>().Single(o => o.Value<string>("id") == entry.ObjectId);
            JObject proof = CompleteShell(entry.transform);
            var collision = KromkaWorldSceneExporter.ExportedCollision(entry.GetComponent<KromkaPlacedObjectAuthoring>(), row);
            foreach (var property in collision.Properties()) row[property.Name] = property.Value.DeepClone();
            var expected = (JObject)beforeData.DeepClone();
            var expectedRow = expected["objects"].OfType<JObject>().Single(o => o.Value<string>("id") == entry.ObjectId);
            foreach (var property in collision.Properties()) expectedRow[property.Name] = property.Value.DeepClone();
            Need(JToken.DeepEquals(data, expected), "Unrelated authored data changed");
            Need(before == ProtectedGeometry(location), "Existing geometry/poses/colliders changed");
            AssetDatabase.SaveAssets(); EditorSceneManager.MarkSceneDirty(scene); Need(EditorSceneManager.SaveScene(scene), "City save failed");
            File.WriteAllText(Data, data.ToString() + "\n");
            scene = EditorSceneManager.OpenScene(City);
            location = scene.GetRootGameObjects().SelectMany(g => g.GetComponentsInChildren<RoaUnityLocationScene>(true)).Single();
            Need(before == ProtectedGeometry(location), "Reload changed existing geometry");
            entry = location.GetComponentsInChildren<RoaUnityLocationObject>(true).Single(o => o.ObjectId == "stvor_bank_entrance");
            VerifyShell(entry.transform);
            proof["status"] = "SAVED_RELOADED_NATIVE_REVIEW_PENDING"; proof["backup"] = backup;
            proof["existingGeometryPreserved"] = true; proof["collisionParts"] = row["collisionParts"].DeepClone();
            File.WriteAllText(Output + "/apply.json", proof.ToString());
            Debug.Log("[BANK ENTRANCE] Closed facade saved; native entry/exit and visual acceptance pending");
        }
        public static JObject CompleteShell(Transform entry)
        {
            var old = entry.Find(RootName); if (old != null) Object.DestroyImmediate(old.gameObject);
            var native = entry.GetComponentsInChildren<MeshRenderer>(true);
            var frame = native.Single(r => r.name == "SM_Bld_Bunker_Wall_Concrete_Door_01");
            var sides = native.Where(r => r.name == "SM_Bld_Bunker_Wall_Concrete_x1_01").OrderBy(r => r.bounds.center.x).ToArray();
            var ceilings = native.Where(r => r.name == "SM_Bld_Bunker_Ceiling_Concrete_01").ToArray();
            Need(sides.Length == 2 && ceilings.Length == 2, "Expected the original two side walls and canopy slabs");
            Need(Quaternion.Angle(entry.rotation, Quaternion.identity) < .01f && entry.lossyScale == Vector3.one, "Unexpected entrance frame");
            var doorway = frame.bounds; float floor = entry.position.y + .025f, top = ceilings.Min(r => r.bounds.min.y) + .015f;
            float left = sides[0].bounds.max.x - .02f, right = sides[1].bounds.min.x + .02f;
            float front = doorway.min.z + .06f, depth = .28f;
            Need(doorway.min.x - left > .5f && right - doorway.max.x > .5f && top - floor > 2.5f, "Unexpected native facade dimensions");
            var root = new GameObject(RootName); root.transform.SetParent(entry, false);
            void Wall(string name, string meshPath, float minX, float maxX, float bottom, float upper)
            {
                Mesh temporary = null;
                var b = new RoaStvorInfrastructureGeometry.Builder(root, asset =>
                {
                    var saved = AssetDatabase.LoadAssetAtPath<Mesh>(meshPath);
                    if (saved == null) AssetDatabase.CreateAsset(asset, meshPath);
                    else { EditorUtility.CopySerialized(asset, saved); EditorUtility.SetDirty(saved); temporary = (Mesh)asset; }
                });
                b.WorldBox(name, new Vector3((minX + maxX) / 2, (bottom + upper) / 2, front + depth / 2),
                    new Vector3(maxX - minX, upper - bottom, depth), Vector3.right, frame.sharedMaterial, true, .012f);
                // Each solid panel needs its own bounds: merging across the doorway makes
                // the obstruction test fade both walls when looking through empty space.
                foreach (var part in b.Flush()) { part.name = "Bank " + name; part.GetComponent<MeshFilter>().sharedMesh = AssetDatabase.LoadAssetAtPath<Mesh>(meshPath); }
                if (temporary != null) Object.DestroyImmediate(temporary);
            }
            Wall("Left concrete facade return", MeshPath, left, doorway.min.x + .025f, floor, top);
            Wall("Right concrete facade return", MeshPath.Replace(".asset", "Right.asset"), doorway.max.x - .025f, right, floor, top);
            if (top - doorway.max.y > .025f) Wall("Concrete facade header", MeshPath.Replace(".asset", "Header.asset"), doorway.min.x, doorway.max.x, doorway.max.y - .02f, top);
            VerifyShell(entry);
            return new JObject { ["floor"] = floor, ["canopySoffit"] = top, ["frontZ"] = front,
                ["doorwayBounds"] = JObject.FromObject(new { min = doorway.min.ToString("R"), max = doorway.max.ToString("R") }),
                ["leftReturnWidth"] = doorway.min.x + .025f - left, ["rightReturnWidth"] = right - doorway.max.x + .025f,
                ["newColliders"] = root.GetComponentsInChildren<BoxCollider>().Length };
        }
        public static void VerifyShell(Transform entry)
        {
            var root = entry.Find(RootName); Need(root != null, "Facade closure missing");
            var meshes = root.GetComponentsInChildren<MeshFilter>(); Need(meshes.Length >= 2 && meshes.All(m => m.sharedMesh != null && m.sharedMesh.vertexCount > 0), "Facade meshes missing");
            var walls = root.GetComponentsInChildren<BoxCollider>(); Need(walls.Length >= 2, "Facade collision missing");
            Physics.SyncTransforms();
            foreach (var wall in walls)
            {
                var bounds = wall.bounds;
                foreach (float x in new[] { -.4f, 0, .4f }) foreach (float y in new[] { -.4f, 0, .4f })
                {
                    var at = bounds.center + new Vector3(bounds.size.x * x, bounds.size.y * y, -1);
                    var ray = new Ray(at, Vector3.forward);
                    Need(wall.Raycast(ray, out _, 2), "Facade collision hole");
                    Need(meshes.Any(mesh => HitsMesh(ray, mesh)), "Visible facade hole");
                }
            }
        }
        static bool HitsMesh(Ray ray, MeshFilter filter)
        {
            var vertices = filter.sharedMesh.vertices; var indices = filter.sharedMesh.triangles;
            for (int i = 0; i < indices.Length; i += 3)
            {
                Vector3 a = filter.transform.TransformPoint(vertices[indices[i]]), e1 = filter.transform.TransformPoint(vertices[indices[i + 1]]) - a,
                    e2 = filter.transform.TransformPoint(vertices[indices[i + 2]]) - a, p = Vector3.Cross(ray.direction, e2);
                float det = Vector3.Dot(e1, p); if (Mathf.Abs(det) < 1e-7f) continue;
                Vector3 t = ray.origin - a; float u = Vector3.Dot(t, p) / det; if (u < 0 || u > 1) continue;
                Vector3 q = Vector3.Cross(t, e1); float v = Vector3.Dot(ray.direction, q) / det;
                if (v >= 0 && u + v <= 1 && Vector3.Dot(e2, q) / det > 0) return true;
            }
            return false;
        }
        static string ProtectedGeometry(RoaUnityLocationScene location)
        {
            var method = typeof(RoaStvorVisualPilot).GetMethod("PhysicalState", BindingFlags.Static | BindingFlags.NonPublic);
            var rows = JArray.Parse((string)method.Invoke(null, new object[] { location }));
            return new JArray(rows.Where(r => !r.Value<string>("path").Split('/').Contains(RootName))).ToString();
        }
    }
}
#endif
