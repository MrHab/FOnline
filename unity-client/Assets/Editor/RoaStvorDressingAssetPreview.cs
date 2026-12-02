#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    internal static class RoaStvorDressingAssetPreview
    {
        [MenuItem("Realm of Ashes/Stvor/Inspect native water equipment (read only)")]
        static void Run()
        {
            const string folder = "D:/FOnline-work-runtime/stvor-city-dressing/equipment";
            Directory.CreateDirectory(folder);
            var scenes = new JArray();
            for (int i = 0; i < UnityEngine.SceneManagement.SceneManager.sceneCount; i++)
            {
                var scene = UnityEngine.SceneManagement.SceneManager.GetSceneAt(i);
                scenes.Add(new JObject { ["name"] = scene.name, ["path"] = scene.path, ["dirty"] = scene.isDirty, ["roots"] = new JArray(scene.GetRootGameObjects().Select(r => r.name)) });
            }
            File.WriteAllText(folder + "/open-scenes.json", scenes.ToString());
            foreach (string name in new[] { "SM_Bld_WaterTank_01", "SM_Bld_Trailer_01", "SM_Bld_Trailer_02", "SM_Prop_Pipes_Valves_01", "SM_Prop_Bunker_WallPipe_01", "SM_Prop_Pipe_Valve_01", "SM_Prop_Pipe_Valve_02" })
            {
                string path = AssetDatabase.FindAssets(name + " t:Prefab", new[] { "Assets/Synty/PolygonApocalypse/Prefabs" }).Select(AssetDatabase.GUIDToAssetPath).Single(p => Path.GetFileNameWithoutExtension(p) == name);
                var preview = new PreviewRenderUtility();
                var ambientMode = RenderSettings.ambientMode; var ambient = RenderSettings.ambientLight; var probe = RenderSettings.ambientProbe;
                try
                {
                    var root = Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>(path)); preview.AddSingleGO(root);
                    var renderers = root.GetComponentsInChildren<Renderer>(true).Where(r => r.enabled).ToArray();
                    var bounds = renderers[0].bounds; foreach (var r in renderers.Skip(1)) bounds.Encapsulate(r.bounds);
                    var meshes = new JArray();
                    foreach (var filter in root.GetComponentsInChildren<MeshFilter>(true).Where(f => f.sharedMesh != null))
                        meshes.Add(new JObject { ["name"] = filter.name, ["vertices"] = new JArray(filter.sharedMesh.vertices.Select(v => { var p = filter.transform.TransformPoint(v); return new JArray(p.x, p.y, p.z); })), ["triangles"] = new JArray(filter.sharedMesh.triangles) });
                    File.WriteAllText(folder + "/" + name + "-geometry.json", new JObject { ["prefab"] = name, ["meshes"] = meshes }.ToString());
                    preview.camera.clearFlags = CameraClearFlags.SolidColor; preview.camera.backgroundColor = new Color(.2f, .24f, .27f);
                    preview.camera.fieldOfView = 35; preview.camera.nearClipPlane = .01f; preview.camera.farClipPlane = 100;
                    preview.lights[0].intensity = 1.4f; preview.lights[0].transform.rotation = Quaternion.Euler(45, -30, 0);
                    preview.lights[1].intensity = .7f; preview.ambientColor = new Color(.5f, .5f, .5f);
                    RenderSettings.ambientMode = AmbientMode.Flat; RenderSettings.ambientLight = new Color(.5f, .5f, .5f);
                    var light = new SphericalHarmonicsL2(); light.AddAmbientLight(RenderSettings.ambientLight); RenderSettings.ambientProbe = light;
                    float distance = Mathf.Max(bounds.size.x, Mathf.Max(bounds.size.y, bounds.size.z)) * 2.5f;
                    foreach (int yaw in new[] { 35, 215 })
                    {
                        var direction = Quaternion.Euler(22, yaw, 0) * Vector3.forward;
                        preview.camera.transform.position = bounds.center - direction * distance;
                        preview.camera.transform.LookAt(bounds.center);
                        preview.BeginStaticPreview(new Rect(0, 0, 1100, 800)); preview.Render(true);
                        var image = preview.EndStaticPreview(); File.WriteAllBytes(folder + "/" + name + "-" + yaw + ".png", image.EncodeToPNG()); Object.DestroyImmediate(image);
                    }
                }
                finally { RenderSettings.ambientMode = ambientMode; RenderSettings.ambientLight = ambient; RenderSettings.ambientProbe = probe; preview.Cleanup(); }
            }
            Debug.Log("[STVOR DRESSING] Native water equipment images: " + folder);
        }
    }
}
#endif
