#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Reflection;
using Kromka.Authoring;
using Kromka.EditorTools;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Owns only Stvor's civic buildings and their service anchors.</summary>
    public static class RoaStvorCivicBaker
    {
        const string ScenePath = "Assets/Scenes/Kromka/Locations/sluiceCity.unity";
        const string Art = "Assets/Art/Kromka/StvorCivic";
        const string Work = "D:/FOnline-work-runtime/stvor-civic-buildings";
        static Mesh bundle;
        static int part;
        static JObject city, layout;
        static Dictionary<string, JObject> rows;
        static RoaUnityLocationScene location;

        [MenuItem("Realm of Ashes/Stvor/Build civic buildings")]
        public static void Run()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode) throw new InvalidOperationException("Exit Play first");
            for (int i = 0; i < UnityEngine.SceneManagement.SceneManager.sceneCount; i++)
                if (UnityEngine.SceneManagement.SceneManager.GetSceneAt(i).isDirty) throw new InvalidOperationException("Save open scenes first");
            Directory.CreateDirectory(Work);
            string repository = Path.GetFullPath(Path.Combine(Application.dataPath, "../.."));
            string dataPath = Path.Combine(repository, "data/locations/sluiceCity.json");
            layout = JObject.Parse(File.ReadAllText(Path.Combine(repository, "data/kromka/stvor-civic-layout.json")));
            city = JObject.Parse(File.ReadAllText(dataPath));
            if (city.Value<string>("id") != "sluiceCity" || layout.Value<string>("locationId") != "sluiceCity") throw new InvalidOperationException("Wrong civic location");
            string backup = Work + "/before"; Directory.CreateDirectory(backup);
            if (!File.Exists(backup + "/sluiceCity.json")) File.Copy(dataPath, backup + "/sluiceCity.json");
            if (!File.Exists(backup + "/sluiceCity.unity")) File.Copy(ScenePath, backup + "/sluiceCity.unity");
            var scene = EditorSceneManager.OpenScene(ScenePath);
            location = Object.FindFirstObjectByType<RoaUnityLocationScene>();
            var ground = location.GroundRenderer;
            string groundBefore = MeshHash(ground.GetComponent<MeshFilter>().sharedMesh);
            using var catalog = new SingleCityCatalog();
            RoaSectorSurface.Project("sluiceCity", ground); // binds the saved indexed surface; no regeneration
            rows = ((JArray)city["objects"]).OfType<JObject>().ToDictionary(r => r.Value<string>("id"));
            var protectedIds = rows.Values.Where(r => r["entity"] != null || r.Value<string>("id").StartsWith("plot_", StringComparison.Ordinal)).Select(r => r.Value<string>("id")).ToArray();
            if (!AssetDatabase.IsValidFolder(Art)) AssetDatabase.CreateFolder("Assets/Art/Kromka", "StvorCivic");
            string assetPath = Art + "/CivicGeometry.asset";
            bundle = AssetDatabase.LoadAssetAtPath<Mesh>(assetPath); part = 0;
            foreach (var spec in ((JArray)layout["buildings"]).OfType<JObject>()) DeleteOwned(spec.Value<string>("id"));
            if (bundle == null) { bundle = new Mesh { name = "StvorCivicGeometry" }; AssetDatabase.CreateAsset(bundle, assetPath); }
            else foreach (Object old in AssetDatabase.LoadAllAssetsAtPath(assetPath)) if (old != bundle) Object.DestroyImmediate(old, true);
            var brick = new Material(Shader.Find("Universal Render Pipeline/Lit")) { name = "StvorCivicBrick", color = new Color(.85f, .8f, .73f) };
            brick.SetTexture("_BaseMap", AssetDatabase.LoadAssetAtPath<Texture2D>("Assets/Synty/PolygonGeneric/Textures/Generic_Brick.png"));
            brick.SetTextureScale("_BaseMap", new Vector2(.5f, .5f)); brick.SetFloat("_Smoothness", .06f); Save(brick);
            Material plaster = CopyMaterial("Assets/Art/Kromka/BunkerInteriors/BunkerWarmConcrete.mat", "StvorCivicPlaster");
            Material concrete = CopyMaterial("Assets/Resources/RealmOfAshes/StvorFormworkConcreteCrest.mat", "StvorCivicPlinth");
            var metal = new Material(Shader.Find("Universal Render Pipeline/Lit")) { name = "StvorCivicBlueMetal", color = new Color(.17f, .29f, .34f) };
            metal.SetFloat("_Metallic", .25f); metal.SetFloat("_Smoothness", .22f); Save(metal);
            PrepareSignFont();
            foreach (string id in layout["retire"].Values<string>()) Retire(id);
            foreach (var spec in ((JArray)layout["buildings"]).OfType<JObject>())
            {
                string id = spec.Value<string>("id"); float floor = spec.Value<float>("floor");
                var holder = Holder(id, spec.Value<float>("x"), floor, spec.Value<float>("z"), spec.Value<float?>("yaw") ?? 0);
                string roof;
                if (spec.Value<string>("kind") == "warehouse") { Native(holder, spec.Value<string>("prefab"), false); SeparateWarehouseRoof(holder); RoaStvorCivicGeometry.WarehouseSign(holder, metal, plaster, Save); roof = "StvorWarehouseRoof"; }
                else { RoaStvorCivicGeometry.Build(holder, spec, brick, plaster, metal, concrete, Save); roof = "CivicRoof"; }
                var row = new JObject { ["id"] = id, ["name"] = spec["name"].DeepClone(), ["model"] = "cargoStack", ["nativeSupport"] = true,
                    ["tags"] = new JArray("city-kit", "city-building", "stvor-civic", "camera-cutaway", "camera-cutaway-renderer:" + roof) };
                if (spec["prefab"] != null) row["nativePrefab"] = spec["prefab"].DeepClone();
                row["civicBuilding"] = spec.Value<string>("kind");
                Finish(holder, row, floor); rows[id] = row;
            }
            foreach (var spec in ((JArray)layout["props"]).OfType<JObject>())
            {
                string id = spec.Value<string>("id"); DeleteOwned(id);
                float floor = FloorFor(spec.Value<string>("building"));
                var holder = Holder(id, spec.Value<float>("x"), floor, spec.Value<float>("z"), spec.Value<float>("yaw"));
                Native(holder, spec.Value<string>("prefab"), true);
                var row = rows.TryGetValue(id, out var prior) ? (JObject)prior.DeepClone() : new JObject { ["id"] = id, ["name"] = id, ["model"] = "cargoStack" };
                row["nativePrefab"] = spec["prefab"].DeepClone(); row["civicBuilding"] = spec["building"].DeepClone();
                row["tags"] = new JArray((row["tags"]?.Values<string>() ?? Enumerable.Empty<string>()).Concat(new[] { "city-kit", "municipal-detail", "stvor-civic" }).Distinct());
                Finish(holder, row, floor); rows[id] = row;
            }
            foreach (var spec in ((JArray)layout["move"]).OfType<JObject>())
            {
                string id = spec.Value<string>("id"); var marker = Find(id) ?? throw new InvalidOperationException("Missing interactive object " + id);
                float floor = spec.Value<float?>("floor") ?? (spec["building"] != null ? FloorFor(spec.Value<string>("building")) : RoaSectorSurface.GroundHeightAt(spec.Value<float>("x"), spec.Value<float>("z")));
                marker.transform.SetPositionAndRotation(new Vector3(spec.Value<float>("x"), floor, spec.Value<float>("z")), Quaternion.Euler(0, spec.Value<float>("yaw"), 0));
                if (spec["building"] != null) rows[id]["civicBuilding"] = spec["building"].DeepClone(); Finish(marker.gameObject, rows[id], floor);
            }
            foreach (var spec in ((JArray)layout["npcs"]).OfType<JObject>())
            {
                var row = rows[spec.Value<string>("id")]; float x = spec.Value<float>("x"), z = spec.Value<float>("z");
                float floor = spec["building"] != null ? FloorFor(spec.Value<string>("building")) : RoaSectorSurface.GroundHeightAt(x, z);
                row["position"] = V(new Vector3(x, floor, z)); row["surfaceSourcePosition"] = V(new Vector3(x, 0, z));
                row["rotation"] = V(new Vector3(0, spec.Value<float>("yaw") * Mathf.Deg2Rad, 0));
                row["entity"]["stationary"] = true; row["entity"]["scenePlaced"] = true;
                if (spec["building"] != null) row["civicBuilding"] = spec["building"].DeepClone();
                if (row["entity"]["guardPost"] is JObject post) { post["x"] = x; post["z"] = z; }
            }
            city["cityPlan"]["dispatcher"] = layout["conductor"]["dispatcher"].DeepClone();
            city["civicArchitecture"] = new JObject { ["schema"] = layout["schema"].DeepClone(), ["theme"] = layout["theme"].DeepClone(), ["layout"] = "data/kromka/stvor-civic-layout.json" };
            city["objects"] = new JArray(rows.Values.OrderBy(r => r.Value<string>("id"), StringComparer.Ordinal));
            KromkaNpcSceneSync.SyncScene(scene, city, true); location.RebuildIndex();
            Physics.SyncTransforms();
            if (MeshHash(ground.GetComponent<MeshFilter>().sharedMesh) != groundBefore) throw new InvalidOperationException("Civic authoring changed terrain");
            if (protectedIds.Any(id => !rows.ContainsKey(id))) throw new InvalidOperationException("Lost protected city content");
            File.WriteAllText(dataPath, city.ToString(Formatting.Indented) + "\n");
            AssetDatabase.SaveAssets(); EditorSceneManager.MarkSceneDirty(scene);
            if (!EditorSceneManager.SaveScene(scene)) throw new InvalidOperationException("Could not save civic city");
            EditorSceneManager.OpenScene(ScenePath); location = Object.FindFirstObjectByType<RoaUnityLocationScene>();
            var report = new JObject { ["status"] = "SAVED", ["terrainUnchanged"] = true, ["buildings"] = layout["buildings"].DeepClone(), ["npcCount"] = location.GetComponentsInChildren<KromkaNpcAuthoring>(true).Length,
                ["retainedPlotIds"] = rows.Keys.Count(id => id.StartsWith("plot_", StringComparison.Ordinal) && id.EndsWith("_ground", StringComparison.Ordinal)) };
            File.WriteAllText(Work + "/saved.json", report.ToString());
            CaptureViews();
            Debug.Log("[STVOR CIVIC] Saved and reloaded three civic buildings, protected services and unchanged terrain");
        }

        static GameObject Holder(string id, float x, float y, float z, float yaw)
        {
            var holder = new GameObject(id); holder.transform.SetParent(location.transform.Find("StaticContent_EDITABLE") ?? location.transform, false);
            holder.transform.SetPositionAndRotation(new Vector3(x, y, z), Quaternion.Euler(0, yaw, 0)); return holder;
        }
        sealed class SingleCityCatalog : IDisposable
        {
            readonly FieldInfo field = typeof(RoaSectorSurface).GetField("_profiles", BindingFlags.Static | BindingFlags.NonPublic);
            readonly object previous;
            public SingleCityCatalog()
            {
                previous = field.GetValue(null);
                field.SetValue(null, new Dictionary<string, RoaSectorSurface.Profile> { ["sluiceCity"] = new RoaRuntimeSectorCatalog().Find("sluiceCity") });
            }
            public void Dispose() => field.SetValue(null, previous);
        }
        static void PrepareSignFont()
        {
            const string path=Art+"/CivicSignFont.ttf";
            if(AssetDatabase.LoadAssetAtPath<Font>(path)==null&&!AssetDatabase.CopyAsset("Assets/Resources/RealmUi/Fonts/NotoSans.ttf",path))throw new InvalidOperationException("Could not copy civic font");
            var importer=(TrueTypeFontImporter)AssetImporter.GetAtPath(path);
            string glyphs=new string("УПРАВА СТВОРА МЕДПУНКТ СКЛАД • АУКЦИОН / РЕМОНТ".Distinct().OrderBy(c=>c).ToArray());
            if(importer.fontTextureCase!=FontTextureCase.CustomSet||importer.fontSize!=64||importer.customCharacters!=glyphs)
            {
                importer.fontTextureCase=FontTextureCase.CustomSet;importer.fontSize=64;importer.customCharacters=glyphs;
                importer.includeFontData=false;importer.fontReferences=Array.Empty<Font>();importer.SaveAndReimport();
            }
            var font=AssetDatabase.LoadAssetAtPath<Font>(path);
            if(font.dynamic||!AssetDatabase.Contains(font.material.mainTexture))throw new InvalidOperationException("Civic glyph atlas is not persistent");
            var material=new Material(Shader.Find("Realm of Ashes/Siege One Sided Text")){name="CivicOneSidedText"};
            material.SetTexture("_MainTex",font.material.mainTexture);material.SetColor("_Color",Color.white);Save(material);
            RoaStvorCivicGeometry.SignFont=font;RoaStvorCivicGeometry.SignMaterial=material;
        }
        static KromkaPlacedObjectAuthoring Find(string id) => location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true).FirstOrDefault(m => m.StableObjectId == id);
        static void DeleteOwned(string id) { var old = Find(id); if (old != null) Object.DestroyImmediate(old.gameObject); }
        static float FloorFor(string building) => ((JArray)layout["buildings"]).OfType<JObject>().Single(b => b.Value<string>("id") == building).Value<float>("floor");
        static void Retire(string id)
        {
            if (!rows.TryGetValue(id, out var row)) return;
            if (row["interactive"] != null || row["entity"] != null) throw new InvalidOperationException("Cannot retire a service " + id);
            row["collision"] = "none"; row.Remove("collisionParts");
            row["vision"] = new JObject { ["blocks"] = false };
            row["tags"] = new JArray((row["tags"]?.Values<string>() ?? Enumerable.Empty<string>()).Concat(new[] { "urban-retired", "urban-retired-civic-replacement" }).Distinct());
            row["urbanPlacement"] = new JObject { ["active"] = false, ["kind"] = "retired-municipal-detail", ["reason"] = "stvor-civic-replacement", ["tags"] = new JArray("urban-retired") };
            var marker = Find(id);
            if (marker != null)
            {
                marker.Configure(id, marker.ServerArchetypeId, marker.Role, row["tags"].ToObject<string[]>(), false, false, false);
                marker.gameObject.SetActive(false);
            }
        }
        static void Finish(GameObject holder, JObject row, float floor)
        {
            bool blocks = false;
            var placement = holder.GetComponent<RoaTerrainPlacement>() ?? holder.AddComponent<RoaTerrainPlacement>(); placement.GroundOffset = floor;
            blocks = KromkaWalkCollision.BlocksWalking(holder);
            var marker = holder.GetComponent<KromkaPlacedObjectAuthoring>() ?? holder.AddComponent<KromkaPlacedObjectAuthoring>();
            marker.Configure(row.Value<string>("id"), row.Value<string>("model"), "structure", row["tags"]?.ToObject<string[]>() ?? Array.Empty<string>(), false, blocks, blocks);
            var entry = holder.GetComponent<RoaUnityLocationObject>() ?? holder.AddComponent<RoaUnityLocationObject>(); entry.Configure(row.Value<string>("id"));
            row["position"] = V(holder.transform.position); row["rotation"] = V(holder.transform.eulerAngles * Mathf.Deg2Rad); row["scale"] = V(Vector3.one);
            row["surfaceSourcePosition"] = V(new Vector3(holder.transform.position.x, 0, holder.transform.position.z));
            row["collision"] = blocks ? "solid" : "none"; row.Remove("collisionParts"); row.Remove("footprint");
            foreach (var property in KromkaWorldSceneExporter.ExportedCollision(marker, row).Properties()) row[property.Name] = property.Value.DeepClone();
            row["vision"] = ExportedVision(marker);
            row["unityAuthored"] = true;
        }
        // Collision export owns footprint/parts only. Keep the saved marker's
        // separate sight/low-cover contract when authoring these scoped rows.
        internal static JObject ExportedVision(KromkaPlacedObjectAuthoring marker) => marker.ProvidesLowCover
            ? new JObject { ["mode"] = "cover" }
            : new JObject { ["blocks"] = marker.BlocksVision };
        static Material CopyMaterial(string path, string name)
        {
            var source = AssetDatabase.LoadAssetAtPath<Material>(path) ?? throw new InvalidOperationException("Missing material " + path);
            var result = new Material(source) { name = name }; Save(result); return result;
        }
        static void Save(Object asset) { asset.name = "Civic_" + part++ + "_" + asset.name; AssetDatabase.AddObjectToAsset(asset, bundle); }
        static JObject V(Vector3 point) => new JObject { ["x"] = Math.Round(point.x, 3), ["y"] = Math.Round(point.y, 3), ["z"] = Math.Round(point.z, 3) };
        public static void ExportCivicCollision()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode) throw new InvalidOperationException("Exit Play first");
            var scene = EditorSceneManager.OpenScene(ScenePath);
            var ids = Object.FindFirstObjectByType<RoaUnityLocationScene>().GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true)
                .Where(m => m.GameplayTags.Contains("stvor-civic")).Select(m => m.StableObjectId).ToArray();
            KromkaWorldSceneExporter.ExportPlacedObjects(scene, ids);
            Debug.Log("[STVOR CIVIC] Exported persisted civic collision and poses: " + ids.Length);
        }
        static void Native(GameObject holder, string name, bool seatBottom)
        {
            string path = AssetDatabase.FindAssets(name + " t:Prefab", new[] { "Assets/Synty/PolygonApocalypse/Prefabs" }).Select(AssetDatabase.GUIDToAssetPath).Single(p => Path.GetFileNameWithoutExtension(p) == name);
            var asset = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            var visual = (GameObject)PrefabUtility.InstantiatePrefab(asset, holder.scene); visual.transform.SetParent(holder.transform, false);
            var renderers = visual.GetComponentsInChildren<Renderer>(true); Bounds bounds = renderers[0].bounds;
            foreach (var renderer in renderers.Skip(1)) bounds.Encapsulate(renderer.bounds);
            Vector3 center = holder.transform.InverseTransformPoint(bounds.center);
            Vector3 offset = new Vector3(-center.x, seatBottom ? holder.transform.position.y - bounds.min.y : 0, -center.z);
            visual.transform.localPosition += offset; PrefabUtility.RecordPrefabInstancePropertyModifications(visual.transform);
            foreach (var collider in visual.GetComponentsInChildren<Collider>(true)) { collider.enabled = false; PrefabUtility.RecordPrefabInstancePropertyModifications(collider); }
            var physics = new GameObject("Collision"); physics.transform.SetParent(holder.transform, false);
            foreach (var shape in KromkaSiteBuilder.Slice(path, asset, seatBottom ? offset.y : 0))
            { var box = physics.AddComponent<BoxCollider>(); box.center = shape.Center + offset; box.size = shape.Size; }
        }
        static void SeparateWarehouseRoof(GameObject holder)
        {
            int count = 0;
            foreach (var filter in holder.GetComponentsInChildren<MeshFilter>(true))
            {
                Mesh source = filter.sharedMesh; if (source == null || filter.GetComponent<MeshRenderer>() == null) continue;
                var vertices = source.vertices; var body = new List<int>[source.subMeshCount]; var roof = new List<int>[source.subMeshCount]; int roofTriangles = 0;
                for (int sub = 0; sub < source.subMeshCount; sub++)
                {
                    body[sub] = new List<int>(); roof[sub] = new List<int>(); var triangles = source.GetTriangles(sub);
                    for (int i = 0; i < triangles.Length; i += 3)
                    {
                        bool high = Enumerable.Range(0, 3).All(k => holder.transform.InverseTransformPoint(filter.transform.TransformPoint(vertices[triangles[i + k]])).y > 5.35f);
                        var target = high ? roof[sub] : body[sub]; target.Add(triangles[i]); target.Add(triangles[i + 1]); target.Add(triangles[i + 2]); if (high) roofTriangles++;
                    }
                }
                if (roofTriangles == 0) continue;
                var lower = Object.Instantiate(source); lower.name = source.name + "_Walls";
                var upper = Object.Instantiate(source); upper.name = source.name + "_Roof";
                for (int sub = 0; sub < source.subMeshCount; sub++) { lower.SetTriangles(body[sub], sub); upper.SetTriangles(roof[sub], sub); }
                lower.RecalculateBounds(); upper.RecalculateBounds(); Save(lower); Save(upper); filter.sharedMesh = lower; PrefabUtility.RecordPrefabInstancePropertyModifications(filter);
                var part = new GameObject("StvorWarehouseRoof"); part.transform.SetParent(filter.transform, false);
                part.AddComponent<MeshFilter>().sharedMesh = upper; part.AddComponent<MeshRenderer>().sharedMaterials = filter.GetComponent<MeshRenderer>().sharedMaterials; count++;
            }
            if (count == 0) throw new InvalidOperationException("Warehouse roof could not be separated");
        }
        static string MeshHash(Mesh mesh)
        {
            using var stream = new MemoryStream(); using var writer = new BinaryWriter(stream);
            foreach (var v in mesh.vertices) { writer.Write(v.x); writer.Write(v.y); writer.Write(v.z); } foreach (int i in mesh.triangles) writer.Write(i);
            using var hash = SHA256.Create(); return Convert.ToBase64String(hash.ComputeHash(stream.ToArray()));
        }
        static void CaptureViews()
        {
            var camera = new GameObject("Civic inspection").AddComponent<Camera>(); camera.orthographic = true;
            var sun = new GameObject("Civic inspection sun").AddComponent<Light>(); sun.type = LightType.Directional; sun.intensity = 1.2f; sun.transform.rotation = Quaternion.Euler(48, -35, 0);
            Color ambient = RenderSettings.ambientLight; RenderSettings.ambientLight = new Color(.6f, .6f, .6f);
            try
            {
                foreach (var shot in new[] { ("city", new Vector3(0, 0, 0), 90f), ("townhall", new Vector3(-25, 1, 40), 12f), ("clinic", new Vector3(-20.25f, 1, 28.75f), 10f), ("warehouse", new Vector3(38, 2, 45), 22f) })
                {
                    camera.transform.position = shot.Item2 + new Vector3(25, 35, -35); camera.transform.LookAt(shot.Item2); camera.orthographicSize = shot.Item3;
                    var rt = new RenderTexture(1600, 1100, 24); var texture = new Texture2D(1600, 1100, TextureFormat.RGB24, false); var previous = RenderTexture.active;
                    try { camera.aspect = 1600f / 1100; camera.targetTexture = rt; rt.Create(); camera.Render(); RenderTexture.active = rt; texture.ReadPixels(new Rect(0, 0, 1600, 1100), 0, 0); texture.Apply(); File.WriteAllBytes(Work + "/exterior-" + shot.Item1 + ".png", texture.EncodeToPNG()); }
                    finally { camera.targetTexture = null; RenderTexture.active = previous; rt.Release(); Object.DestroyImmediate(rt); Object.DestroyImmediate(texture); }
                }
            }
            finally { RenderSettings.ambientLight = ambient; Object.DestroyImmediate(camera.gameObject); Object.DestroyImmediate(sun.gameObject); }
        }
    }
}
#endif
