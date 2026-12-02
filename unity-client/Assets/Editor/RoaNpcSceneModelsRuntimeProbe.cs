#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    public static class RoaNpcSceneModelsRuntimeProbe
    {
        static bool parkingMode;
        static string Folder => parkingMode ? RoaStvorWarehouseParking.Work : RoaNpcScenePreviewProbe.Folder;
        static readonly string[] Keys = { "ROA_UNITY_AUTOMATION", "ROA_UNITY_BASE_URL", "ROA_UNITY_LOGIN", "ROA_UNITY_PASSWORD" };
        static string[] previous;
        static bool oldOptions;
        static EnterPlayModeOptions oldMode;
        static SceneAsset oldStart;
        static JArray copies;
        static void Need(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
        static string Hash(string file) { using var sha = SHA256.Create(); return BitConverter.ToString(sha.ComputeHash(File.ReadAllBytes(file))).Replace("-", "").ToLowerInvariant(); }

        [MenuItem("Realm of Ashes/Checks/Current NPC models in game (preserve scene)")]
        public static void Start() => StartCore(false);

        [MenuItem("Realm of Ashes/Stvor/Check warehouse parking in game (preserve scene)")]
        public static void StartParking() => StartCore(true);

        static void StartCore(bool parking)
        {
            parkingMode = parking;
            Need(!EditorApplication.isPlayingOrWillChangePlaymode, "Exit Play first");
            var fixture = JObject.Parse(File.ReadAllText("Library/StvorPopulationProbe/server.json"));
            string folder = "Library/NpcSceneModelsProbe/" + Guid.NewGuid().ToString("N");
            Directory.CreateDirectory(folder);
            copies = new JArray();
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                var scene = SceneManager.GetSceneAt(i);
                Need(!string.IsNullOrEmpty(scene.path), "Untitled scene cannot be restored by normal Play");
                string copy = folder + "/before-" + i + ".unity";
                Need(EditorSceneManager.SaveScene(scene, copy, true), "Cannot preserve user scene");
                copies.Add(new JObject { ["path"] = scene.path, ["dirty"] = scene.isDirty, ["copy"] = copy,
                    ["copyHash"] = Hash(copy), ["savedHash"] = Hash(scene.path) });
            }
            previous = Keys.Select(Environment.GetEnvironmentVariable).ToArray();
            var values = new[] { "1", fixture.Value<string>("baseUrl"), fixture.Value<string>("login"), fixture.Value<string>("password") };
            for (int i = 0; i < Keys.Length; i++) Environment.SetEnvironmentVariable(Keys[i], values[i]);
            oldOptions = EditorSettings.enterPlayModeOptionsEnabled; oldMode = EditorSettings.enterPlayModeOptions;
            oldStart = EditorSceneManager.playModeStartScene;
            EditorSettings.enterPlayModeOptionsEnabled = true; EditorSettings.enterPlayModeOptions = EnterPlayModeOptions.DisableDomainReload;
            EditorSceneManager.playModeStartScene = AssetDatabase.LoadAssetAtPath<SceneAsset>("Assets/Scenes/Wasteland.unity");
            File.WriteAllText(Folder + "/runtime.json", new JObject { ["status"] = "STARTING", ["copies"] = copies.DeepClone() }.ToString());
            EditorApplication.playModeStateChanged += Changed;
            EditorApplication.EnterPlaymode();
        }

        static async void Changed(PlayModeStateChange state)
        {
            if (state == PlayModeStateChange.EnteredEditMode)
            {
                EditorApplication.playModeStateChanged -= Changed;
                EditorSettings.enterPlayModeOptionsEnabled = oldOptions; EditorSettings.enterPlayModeOptions = oldMode;
                EditorSceneManager.playModeStartScene = oldStart;
                return;
            }
            if (state != PlayModeStateChange.EnteredPlayMode) return;
            var report = new JObject { ["status"] = "RUNNING", ["copies"] = copies.DeepClone() };
            try
            {
                await RoaStvorPopulationProbe.Wait(() => RoaGameBootstrap.Active?.InGame == true && !RoaGameBootstrap.Active.LoadingVisible, "Native fixture login timed out", 180);
                var game = RoaGameBootstrap.Active;
                game.WorldOverview?.StopAllCoroutines(); game.MenuOpenTutorial(false); game.MenuOpenGameMenu(false);
                if (parkingMode)
                {
                    await RoaStvorWarehouseParking.CheckRuntime(game, report);
                    report["status"] = "PASS_RUNTIME_RESTORE_PENDING";
                    return;
                }
                await RoaNpcPresentationProbe.MeasureRuntime(game, report);
                var city = JObject.Parse(File.ReadAllText(Path.GetFullPath(Path.Combine(Application.dataPath, "../../data/locations/sluiceCity.json"))));
                var photos = new JArray(); report["photos"] = photos;
                foreach (string id in new[] { "marina_velskaya", "stvor_guard_north" })
                {
                    var row = city["objects"].OfType<JObject>().Single(r => r.Value<string>("id") == id);
                    await RoaNpcVisiblePresentationProbe.Show(game, row);
                    var rig = game.CameraRig; var oldTarget = rig.Target;
                    float oldDistance = rig.Distance, oldMinimum = rig.MinDistance, oldYaw = rig.YawDeg, oldPitch = rig.PitchDeg;
                    var focus = new GameObject("Current NPC photo focus");
                    try
                    {
                        var actor = game.Enemies.GetComponentsInChildren<RoaCharacterView>(true).Single(v => v.transform.parent.name == "Enemy:" + row.Value<string>("name"));
                        focus.transform.position = actor.transform.position + Vector3.up * .9f;
                        rig.Target = focus.transform; rig.MinDistance = 5; rig.PitchDeg = 35; rig.YawDeg = 225; rig.SetDistance(6.5f, false); rig.SnapToTarget();
                        await Task.Delay(250);
                        foreach (bool mobile in new[] { false, true })
                        {
                            string file = id + (mobile ? "-mobile.png" : "-desktop.png");
                            await RoaStvorPopulationProbe.Capture(game, mobile ? 1280 : 1920, mobile ? 720 : 1080, file, mobile, Folder);
                            photos.Add(file);
                        }
                    }
                    finally { rig.Target = oldTarget; rig.MinDistance = oldMinimum; rig.YawDeg = oldYaw; rig.PitchDeg = oldPitch; rig.SetDistance(oldDistance, false); rig.SnapToTarget(); Object.Destroy(focus); }
                }
                report["status"] = "PASS_RUNTIME_RESTORE_PENDING";
                Debug.Log("[NPC SCENE MODELS] Runtime PASS: 15 actual actors, current equipment, desktop/mobile photos");
            }
            catch (Exception e) { report["status"] = "FAIL"; report["error"] = e.ToString(); Debug.LogException(e); }
            finally
            {
                File.WriteAllText(Folder + "/runtime.json", report.ToString());
                for (int i = 0; i < Keys.Length; i++) Environment.SetEnvironmentVariable(Keys[i], previous[i]);
                EditorSettings.enterPlayModeOptionsEnabled = oldOptions; EditorSettings.enterPlayModeOptions = oldMode;
                EditorSceneManager.playModeStartScene = oldStart;
                EditorApplication.isPlaying = false;
            }
        }

        [MenuItem("Realm of Ashes/Checks/Verify NPC models editor restoration (copy only)")]
        public static void VerifyRestored()
        {
            Need(!EditorApplication.isPlayingOrWillChangePlaymode, "Wait for edit mode");
            var report = JObject.Parse(File.ReadAllText(Folder + "/runtime.json"));
            foreach (var copy in report["copies"].OfType<JObject>())
            {
                var scene = SceneManager.GetSceneByPath(copy.Value<string>("path"));
                string after = Path.ChangeExtension(copy.Value<string>("copy"), ".after.unity");
                Need(scene.isLoaded && scene.isDirty == copy.Value<bool>("dirty"), "User scene state changed");
                Need(EditorSceneManager.SaveScene(scene, after, true), "Cannot verify editor copy");
                Need(Hash(after) == copy.Value<string>("copyHash") && Hash(scene.path) == copy.Value<string>("savedHash"), "User scene content changed during runtime verification");
            }
            report["editorStatePreserved"] = true;
            if (report.Value<string>("status") == "PASS_RUNTIME_RESTORE_PENDING") report["status"] = "PASS";
            File.WriteAllText(Folder + "/runtime.json", report.ToString());
            Debug.Log("[NPC SCENE MODELS] Dirty editor scene restored exactly; original saved scene unchanged");
        }
    }
}
#endif
