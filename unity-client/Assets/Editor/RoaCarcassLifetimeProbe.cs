#if UNITY_EDITOR
using System;
using System.Collections;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    [InitializeOnLoad]
    public static class RoaCarcassLifetimeProbe
    {
        const string Key = "Roa.CarcassLifetimeProbe";
        static string Output => Environment.GetEnvironmentVariable("ROA_CARCASS_REVIEW_DIR")
            ?? Path.GetFullPath("Library/CarcassLifetimeProbe");
        static RoaCarcassLifetimeProbe()
        {
            EditorApplication.playModeStateChanged += state =>
            {
                if (state == PlayModeStateChange.EnteredPlayMode && SessionState.GetBool(Key, false)) RunPlay();
            };
        }

        [MenuItem("Realm of Ashes/Checks/Skinnable corpse snapshot lifetime")]
        public static void RunBatch()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode) throw new InvalidOperationException("Exit Play first");
            for (int i = 0; i < UnityEngine.SceneManagement.SceneManager.sceneCount; i++)
                if (UnityEngine.SceneManagement.SceneManager.GetSceneAt(i).isDirty)
                    throw new InvalidOperationException("Save open scenes first");
            Directory.CreateDirectory(Output);
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            EditorSceneManager.playModeStartScene = null;
            SessionState.SetBool(Key, true);
            EditorApplication.EnterPlaymode();
        }

        static async void RunPlay()
        {
            SessionState.SetBool(Key, false);
            int code = 1;
            try
            {
                var ground = GameObject.CreatePrimitive(PrimitiveType.Plane);
                ground.name = "Corpse probe floor";
                var material = new Material(Shader.Find("Universal Render Pipeline/Lit"));
                material.SetColor("_BaseColor", new Color(.32f, .30f, .25f));
                ground.GetComponent<Renderer>().sharedMaterial = material;
                var light = new GameObject("Sun").AddComponent<Light>();
                light.type = LightType.Directional; light.intensity = 1.5f;
                light.transform.rotation = Quaternion.Euler(45, -30, 0);
                RenderSettings.ambientLight = Color.gray;
                var camera = new GameObject("Corpse camera").AddComponent<Camera>();
                camera.transform.position = new Vector3(3, 3, -4);
                camera.transform.LookAt(new Vector3(0, .25f, 0));
                camera.nearClipPlane = .03f;
                var manager = new GameObject("Production enemies").AddComponent<RoaEnemies>();
                // HTTP exercises the normal versioned/lite model resolver. A file URI
                // cannot provide the server's models-lite -> authored model fallback.
                manager.BaseUrl = Environment.GetEnvironmentVariable("ROA_CARCASS_ASSET_BASE_URL")
                    ?? "http://127.0.0.1:3000";
                var row = new JObject { ["id"] = "skinnable_probe", ["modelKey"] = "kromkaGari",
                    ["creatureTypeId"] = "gari", ["name"] = "Гарь", ["dead"] = true,
                    ["hp"] = 0, ["maxHp"] = 100, ["x"] = 0, ["z"] = 0 };
                var snapshot = typeof(RoaEnemies).GetMethod("HandleSnapshot", BindingFlags.Instance | BindingFlags.NonPublic);
                var actors = (IDictionary)typeof(RoaEnemies).GetField("_enemies", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(manager);
                snapshot.Invoke(manager, new object[] { new JObject { ["enemies"] = new JArray(row) } });
                object actor = actors["skinnable_probe"];
                var root = (GameObject)actor.GetType().GetField("Root").GetValue(actor);
                var animationField = actor.GetType().GetField("Animation");
                var deadline = DateTime.UtcNow.AddSeconds(60);
                while (animationField.GetValue(actor) == null && DateTime.UtcNow < deadline) await Task.Delay(100);
                Require(animationField.GetValue(actor) is Animation, "Real creature skin/animation did not load");
                await Task.Delay(3000);
                Require(root != null && root.GetComponentsInChildren<SkinnedMeshRenderer>().Length > 0, "Corpse has no real mesh");
                snapshot.Invoke(manager, new object[] { new JObject { ["enemies"] = new JArray(row.DeepClone()) } });
                Require(ReferenceEquals(actors["skinnable_probe"], actor) && root.activeInHierarchy,
                    "Repeated dead snapshot removed or recreated the retained model");
                var animation = (Animation)animationField.GetValue(actor);
                Require(!animation.IsPlaying("idle"), "Retained corpse returned to idle");
                Capture(camera, "retained-desktop.png", 1600, 900);
                Capture(camera, "retained-mobile.png", 844, 390);
                snapshot.Invoke(manager, new object[] { new JObject { ["enemies"] = new JArray() } });
                await Task.Delay(150);
                Require(actors.Count == 0 && root == null, "Removed snapshot retained the corpse GameObject");
                Capture(camera, "removed-desktop.png", 1600, 900);
                Capture(camera, "removed-mobile.png", 844, 390);
                File.WriteAllText(Path.Combine(Output, "native-report.txt"),
                    "PASS actual RoaEnemies snapshot handling in Play Mode: authored Gari skin, death pose, retained root identity, snapshot omission destroys GameObject; desktop/mobile landscape renders. Server deadline verified separately by check-carcass-lifetime-network.js.");
                Debug.Log("[CARCASS LIFETIME] PASS"); code = 0;
            }
            catch (Exception error)
            {
                File.WriteAllText(Path.Combine(Output, "native-report.txt"), "FAIL " + error);
                Debug.LogException(error);
            }
            finally
            {
                if (Application.isBatchMode) EditorApplication.Exit(code);
                else EditorApplication.ExitPlaymode();
            }
        }

        static void Require(bool valid, string message)
        { if (!valid) throw new InvalidOperationException(message); }

        static void Capture(Camera camera, string name, int width, int height)
        {
            var rt = RenderTexture.GetTemporary(width, height, 24);
            var previous = camera.targetTexture; var active = RenderTexture.active;
            try
            {
                camera.targetTexture = rt; camera.Render(); RenderTexture.active = rt;
                var image = new Texture2D(width, height, TextureFormat.RGB24, false);
                image.ReadPixels(new Rect(0, 0, width, height), 0, 0); image.Apply();
                File.WriteAllBytes(Path.Combine(Output, name), image.EncodeToPNG()); Object.Destroy(image);
            }
            finally { camera.targetTexture = previous; RenderTexture.active = active; RenderTexture.ReleaseTemporary(rt); }
        }
    }
}
#endif
