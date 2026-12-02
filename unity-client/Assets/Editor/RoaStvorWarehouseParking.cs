#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Kromka.Authoring;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    public static partial class RoaStvorWarehouseParking
    {
        internal const string Work = "D:/FOnline-work-runtime/stvor-warehouse-parking";
        const string ScenePath = "Assets/Scenes/Kromka/Locations/sluiceCity.unity";
        const string TruckPath = "Assets/Synty/PolygonApocalypse/Prefabs/Vehicles/SM_Veh_Army_Truck_01.prefab";
        static void Need(bool value, string reason) { if (!value) throw new InvalidOperationException(reason); }
        static JObject V(Vector3 v) => new JObject { ["x"] = v.x, ["y"] = v.y, ["z"] = v.z };
        static JObject B(Bounds b) => new JObject { ["min"] = V(b.min), ["max"] = V(b.max), ["size"] = V(b.size) };
        static Bounds BoundsOf(GameObject root)
        {
            bool found = false; var result = new Bounds();
            foreach (var f in root.GetComponentsInChildren<MeshFilter>(true))
            {
                var r = f.GetComponent<MeshRenderer>(); if (f.sharedMesh == null || r == null || !r.enabled || !r.gameObject.activeInHierarchy) continue;
                foreach (var p in f.sharedMesh.vertices) { var q = f.transform.TransformPoint(p); if (!found) { result = new Bounds(q, Vector3.zero); found = true; } else result.Encapsulate(q); }
            }
            Need(found, "No rendered mesh on " + root.name); return result;
        }
        [MenuItem("Realm of Ashes/Stvor/Measure warehouse parking (read only)")]
        public static void Measure()
        {
            Need(!EditorApplication.isPlayingOrWillChangePlaymode, "Exit Play first"); Directory.CreateDirectory(Work);
            var active = SceneManager.GetActiveScene(); Need(active.path == ScenePath, "Open Stvor first");
            Need(EditorSceneManager.SaveScene(active, Work + "/before-live.unity", true), "Cannot preserve current city scene");
            File.Copy(ScenePath, Work + "/before-saved.unity", true);
            var scene = EditorSceneManager.OpenPreviewScene(Work + "/before-live.unity");
            try
            {
                var location = scene.GetRootGameObjects().SelectMany(r => r.GetComponentsInChildren<RoaUnityLocationScene>(true)).Single();
                var f = location.GroundRenderer.GetComponent<MeshFilter>();
                var ground = new RoaMeshSurfaceHeight(f.sharedMesh.vertices.Select(f.transform.TransformPoint).ToArray(), f.sharedMesh.triangles);
                var native = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(TruckPath), scene);
                var wheels = new JArray(native.GetComponentsInChildren<MeshFilter>(true).Where(m => m.name.Contains("Wheel_")).Select(m => new JObject { ["name"] = m.name, ["bounds"] = B(BoundsOf(m.gameObject)) }));
                var heights = new JArray();
                string maskPath = AssetDatabase.GetAssetPath(location.GroundRenderer.sharedMaterial.GetTexture("_SurfaceMask"));
                var mask = new Texture2D(2, 2, TextureFormat.RGBA32, false, true); Need(mask.LoadImage(File.ReadAllBytes(maskPath)), "Cannot read actual road mask");
                for (float z = 10; z <= 40; z += 1) for (float x = 8; x <= 56; x += 1)
                    if (ground.TryHeight(x, z, out float h)) heights.Add(new JObject { ["x"] = x, ["z"] = z, ["y"] = h,
                        ["road"] = mask.GetPixelBilinear((x + 80) / 160, (z + 80) / 160).r });
                Object.DestroyImmediate(mask);
                var objects = new JArray(location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true).Where(m => m.transform.position.x >= 5 && m.transform.position.x <= 58 && m.transform.position.z >= 20 && m.transform.position.z <= 55)
                    .Select(m => new JObject { ["id"] = m.StableObjectId, ["position"] = V(m.transform.position), ["active"] = m.gameObject.activeInHierarchy,
                        ["solids"] = new JArray(m.GetComponentsInChildren<Collider>(true).Where(c => c.enabled && !c.isTrigger && c.gameObject.activeInHierarchy).Select(c => B(c.bounds))) }));
                File.WriteAllText(Work + "/measurement.json", new JObject { ["status"] = "MEASURED_READ_ONLY", ["mask"] = maskPath, ["truckBounds"] = B(BoundsOf(native)), ["nativeScale"] = V(native.transform.localScale), ["wheels"] = wheels, ["heights"] = heights, ["objects"] = objects }.ToString());
                Object.DestroyImmediate(native);
                Debug.Log("[WAREHOUSE PARKING] Current scene preserved; native truck and local ground measured");
            }
            finally { EditorSceneManager.ClosePreviewScene(scene); }
        }

        [MenuItem("Realm of Ashes/Stvor/Restore saved warehouse model position only")]
        public static void RestoreWarehouse()
        {
            Need(!EditorApplication.isPlayingOrWillChangePlaymode, "Exit Play first"); var scene = SceneManager.GetActiveScene();
            Need(scene.path == ScenePath, "Open Stvor first");
            var saved = EditorSceneManager.OpenPreviewScene(ScenePath);
            GameObject Native(Scene s) => s.GetRootGameObjects().SelectMany(r => r.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true)).Single(m => m.StableObjectId == "stvor_warehouse")
                .GetComponentsInChildren<Transform>(true).Single(t => PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(t.gameObject).EndsWith("SM_Bld_Warehouse_Brick_01.prefab") && PrefabUtility.IsAnyPrefabInstanceRoot(t.gameObject)).gameObject;
            try
            {
                var current = Native(scene); var reference = Native(saved); var before = current.transform.localPosition;
                Undo.RecordObject(current.transform, "Restore saved warehouse model position"); current.transform.localPosition = reference.transform.localPosition;
                PrefabUtility.RecordPrefabInstancePropertyModifications(current.transform); EditorSceneManager.MarkSceneDirty(scene);
                File.WriteAllText(Work + "/warehouse-restored.json", new JObject { ["before"] = V(before), ["after"] = V(current.transform.localPosition), ["userRequestedRestore"] = true, ["onlyNativeModelPositionChanged"] = true }.ToString());
            }
            finally { EditorSceneManager.ClosePreviewScene(saved); }
        }
    }
}
#endif
