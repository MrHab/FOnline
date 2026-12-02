#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    public static class RoaStvorCivicAssetProbe
    {
        const string Work = "D:/FOnline-work-runtime/stvor-civic-buildings";
        public static void Run()
        {
            Directory.CreateDirectory(Work);
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            var light = new GameObject("Inspection light").AddComponent<Light>();
            light.type = LightType.Directional; light.intensity = 1.3f;
            light.transform.rotation = Quaternion.Euler(45, -35, 0);
            RenderSettings.ambientLight = new Color(.65f, .65f, .65f);
            var camera = new GameObject("Inspection camera").AddComponent<Camera>();
            camera.clearFlags = CameraClearFlags.SolidColor; camera.backgroundColor = new Color(.16f, .19f, .21f);
            camera.orthographic = true;
            var rows = new JArray();
            string[] names = { "SM_Bld_Warehouse_Brick_01", "SM_Bld_Warehouse_Concrete_01", "SM_Bld_Commercial_Small_01", "SM_Bld_Commercial_Medium_01", "SM_Bld_Industrial_Small_01", "SM_Bld_AutoRepair_01", "SM_Bld_Bunker_Wall_Concrete_x1_01", "SM_Bld_Bunker_Wall_Concrete_x2_01", "SM_Bld_Bunker_Wall_Concrete_Door_01", "SM_Bld_Bunker_Concrete_Floor_01", "SM_Bld_Bunker_Ceiling_Concrete_01", "SM_Prop_Desk_02", "SM_Prop_Workbench_01" };
            foreach (string name in names)
            {
                string path = AssetDatabase.FindAssets(name + " t:Prefab", new[] { "Assets/Synty/PolygonApocalypse/Prefabs" }).Select(AssetDatabase.GUIDToAssetPath).FirstOrDefault(p => Path.GetFileNameWithoutExtension(p) == name);
                if (path == null) continue;
                var instance = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(path), scene);
                instance.transform.position = Vector3.zero;
                var renderers = instance.GetComponentsInChildren<Renderer>(true);
                Bounds bounds = renderers[0].bounds; foreach (var r in renderers.Skip(1)) bounds.Encapsulate(r.bounds);
                rows.Add(new JObject { ["name"] = name, ["path"] = path, ["min"] = V(bounds.min), ["max"] = V(bounds.max), ["size"] = V(bounds.size), ["colliders"] = instance.GetComponentsInChildren<Collider>(true).Length });
                camera.orthographicSize = Mathf.Max(bounds.size.x, bounds.size.z, bounds.size.y) * .7f;
                camera.transform.position = bounds.center + new Vector3(1, 1, -1) * Mathf.Max(bounds.size.magnitude, 10);
                camera.transform.LookAt(bounds.center);
                Shot(camera, Work + "/asset-" + name + ".png");
                Object.DestroyImmediate(instance);
            }
            File.WriteAllText(Work + "/assets.json", rows.ToString());
        }
        static JObject V(Vector3 v) => new JObject { ["x"] = v.x, ["y"] = v.y, ["z"] = v.z };
        static void Shot(Camera camera, string path)
        {
            var rt = new RenderTexture(900, 700, 24); var texture = new Texture2D(900, 700, TextureFormat.RGB24, false);
            var previous = RenderTexture.active;
            try { camera.aspect = 900f / 700; camera.targetTexture = rt; rt.Create(); camera.Render(); RenderTexture.active = rt; texture.ReadPixels(new Rect(0, 0, 900, 700), 0, 0); texture.Apply(); File.WriteAllBytes(path, texture.EncodeToPNG()); }
            finally { camera.targetTexture = null; RenderTexture.active = previous; rt.Release(); Object.DestroyImmediate(rt); Object.DestroyImmediate(texture); }
        }
    }
}
#endif
