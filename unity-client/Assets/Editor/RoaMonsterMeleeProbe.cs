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
    public static class RoaMonsterMeleeProbe
    {
        const string Key = "Roa.MonsterMeleeProbe";
        static string Output => Environment.GetEnvironmentVariable("ROA_MELEE_REVIEW_DIR")
            ?? Path.GetFullPath("Library/MonsterMeleeProbe");
        static RoaMonsterMeleeProbe()
        {
            EditorApplication.playModeStateChanged += state =>
            {
                if (state == PlayModeStateChange.EnteredPlayMode && SessionState.GetBool(Key, false)) RunPlay();
            };
        }

        [MenuItem("Realm of Ashes/Checks/Listener melee presentation")]
        public static void RunBatch()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode) throw new InvalidOperationException("Exit Play first");
            for (int i = 0; i < UnityEngine.SceneManagement.SceneManager.sceneCount; i++)
                if (UnityEngine.SceneManagement.SceneManager.GetSceneAt(i).isDirty)
                    throw new InvalidOperationException("Save open scenes first");
            Directory.CreateDirectory(Output);
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            EditorSceneManager.playModeStartScene = null;
            SessionState.SetBool(Key, true); EditorApplication.EnterPlaymode();
        }

        static async void RunPlay()
        {
            SessionState.SetBool(Key, false); int code = 1;
            try
            {
                string baseUrl = Environment.GetEnvironmentVariable("ROA_MELEE_ASSET_BASE_URL") ?? "http://127.0.0.1:3000";
                var ground = GameObject.CreatePrimitive(PrimitiveType.Plane);
                var material = new Material(Shader.Find("Universal Render Pipeline/Lit"));
                material.SetColor("_BaseColor", new Color(.32f, .30f, .25f));
                ground.GetComponent<Renderer>().sharedMaterial = material;
                var sun = new GameObject("Sun").AddComponent<Light>();
                sun.type = LightType.Directional; sun.intensity = 1.5f; sun.transform.rotation = Quaternion.Euler(45, -30, 0);
                RenderSettings.ambientLight = Color.gray;
                var camera = new GameObject("Melee camera").AddComponent<Camera>();
                camera.transform.position = new Vector3(3, 4, -5);
                camera.transform.LookAt(new Vector3(0, .7f, .4f)); camera.nearClipPlane = .03f;
                var hero = new GameObject("Player").AddComponent<RoaCharacterView>();
                await hero.Load(baseUrl, new JObject { ["sex"] = "male", ["skinToneId"] = "skin_03", ["hairId"] = "short_crop" });
                Require(hero.Ready, "Real player skin did not load");
                var enemies = new GameObject("Production enemy presentation").AddComponent<RoaEnemies>();
                enemies.BaseUrl = baseUrl;
                var row = new JObject { ["id"] = "listener_probe", ["modelKey"] = "kromkaListener",
                    ["creatureTypeId"] = "listener", ["name"] = "Слухач", ["hp"] = 100, ["maxHp"] = 100,
                    ["dead"] = false, ["x"] = 0, ["z"] = 1.6f, ["activityFacing"] = Math.PI, ["activityRevision"] = 1 };
                const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
                typeof(RoaEnemies).GetMethod("HandleSnapshot", flags).Invoke(enemies,
                    new object[] { new JObject { ["enemies"] = new JArray(row) } });
                var actors = (IDictionary)typeof(RoaEnemies).GetField("_enemies", flags).GetValue(enemies);
                object actor = actors["listener_probe"];
                var animationField = actor.GetType().GetField("Animation");
                var deadline = DateTime.UtcNow.AddSeconds(60);
                while (animationField.GetValue(actor) == null && DateTime.UtcNow < deadline) await Task.Delay(100);
                Require(animationField.GetValue(actor) is Animation, "Real listener skin did not load");
                var animation = (Animation)animationField.GetValue(actor);
                Require(animation.GetClip("echo_pounce") != null, "Authored listener pounce clip is missing");
                var melee = typeof(RoaEnemies).GetMethod("HandleEnemyMelee", flags);
                for (int strike = 0; strike < 2; strike++)
                {
                    melee.Invoke(enemies, new object[] { new JObject { ["enemyId"] = "listener_probe",
                        ["creatureTypeId"] = "listener", ["attackId"] = "echo_pounce", ["weapon"] = "fists" } });
                    await Task.Delay(180);
                    Require(animation.IsPlaying("echo_pounce"), "Melee event did not play the listener pounce");
                    if (strike == 0)
                    {
                        Capture(camera, "listener-melee-desktop.png", 1600, 900);
                        Capture(camera, "listener-melee-mobile.png", 844, 390);
                    }
                    await Task.Delay(1400);
                }
                File.WriteAllText(Path.Combine(Output, "native-report.txt"),
                    "PASS Unity Play Mode: real player and listener skins at contact, production enemy snapshot and enemyMelee event handling, repeated echo_pounce animation, desktop/mobile landscape renders. Actual pursuit/damage for six species verified by check-monster-melee-network.js.");
                Debug.Log("[MONSTER MELEE] PASS"); code = 0;
            }
            catch (Exception error)
            { File.WriteAllText(Path.Combine(Output, "native-report.txt"), "FAIL " + error); Debug.LogException(error); }
            finally
            { if (Application.isBatchMode) EditorApplication.Exit(code); else EditorApplication.ExitPlaymode(); }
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
