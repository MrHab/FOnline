#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    public static partial class RoaStvorBank
    {
        const string OverheadOutput = "D:/FOnline-work-runtime/stvor-bank/overhead";
        static bool overheadRunning, overheadOldOptions;
        static EnterPlayModeOptions overheadOldMode;
        static SceneAsset overheadOldStart;
        static string[] overheadOldEnvironment;

        // The bank is presented as an underground cutaway. Keep actual lights
        // active while excluding the ceiling and its fittings from the view.
        static Renderer[] InteriorOverhead(Transform content)
        {
            var roof = content.Find("stvor_bank_roof");
            var engineering = content.Find("stvor_bank_engineering");
            Need(roof != null && engineering != null, "Bank enclosure or engineering root missing");
            return roof.GetComponentsInChildren<Renderer>(true).Concat(
                engineering.GetComponentsInChildren<Renderer>(true).Where(renderer =>
                    renderer.GetComponentsInParent<Transform>(true).Any(parent =>
                        parent.name.StartsWith("SM_Prop_Light_Flurecent_01", StringComparison.Ordinal)
                        || parent.name.StartsWith("SM_Prop_Bunker_RoofWire_01", StringComparison.Ordinal))))
                .Distinct().ToArray();
        }

        static void HideInteriorOverhead(Transform content)
        {
            foreach (Renderer renderer in InteriorOverhead(content))
            {
                renderer.enabled = false;
                if (PrefabUtility.IsPartOfPrefabInstance(renderer))
                    PrefabUtility.RecordPrefabInstancePropertyModifications(renderer);
            }
        }

        [InitializeOnLoadMethod]
        static void RegisterOverheadRequest() { EditorApplication.update -= PollOverhead; EditorApplication.update += PollOverhead; }
        static void PollOverhead()
        {
            string request = Path.GetFullPath(Application.dataPath + "/../Library/StvorBankOverhead.request");
            if (overheadRunning || EditorApplication.isCompiling || EditorApplication.isUpdating || !File.Exists(request)) return;
            string action = File.ReadAllText(request).Trim(); File.Delete(request);
            try
            {
                if (action == "save") SaveOpenBankView();
                else if (action == "probe") CheckOpenBankView();
                else throw new InvalidOperationException("Unknown bank overhead action");
            }
            catch (Exception error)
            {
                Directory.CreateDirectory(OverheadOutput);
                File.WriteAllText(OverheadOutput + "/request-error.txt", error.ToString()); Debug.LogException(error);
            }
        }

        [MenuItem("Realm of Ashes/Stvor/Hide bank ceiling and fittings (save)")]
        public static void SaveOpenBankView()
        {
            Need(!EditorApplication.isPlayingOrWillChangePlaymode, "Exit Play before saving bank");
            Directory.CreateDirectory(OverheadOutput);
            Scene previous = SceneManager.GetActiveScene();
            Scene scene = SceneManager.GetSceneByPath(BankScene);
            bool opened = !scene.IsValid() || !scene.isLoaded;
            if (opened) scene = EditorSceneManager.OpenScene(BankScene, OpenSceneMode.Additive);
            try
            {
                Need(!scene.isDirty, "Preserve unsaved bank edits before applying the cutaway");
                File.Copy(BankScene, OverheadOutput + "/before-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fffffff") + ".unity");
                Transform content = scene.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<Transform>(true))
                    .Single(part => part.name == "StaticContent_EDITABLE");
                Renderer[] overhead = InteriorOverhead(content);
                Need(overhead.Length > 48, "Bank ceiling fittings were not identified");
                var untouched = content.GetComponentsInChildren<Renderer>(true).Except(overhead).ToDictionary(renderer => renderer, renderer => renderer.enabled);
                var lights = content.GetComponentsInChildren<Light>(true).ToDictionary(light => light, light => light.enabled);
                HideInteriorOverhead(content);
                Need(untouched.All(pair => pair.Key.enabled == pair.Value) && lights.All(pair => pair.Key.enabled == pair.Value), "Unrelated bank visibility or lighting changed");
                EditorSceneManager.MarkSceneDirty(scene);
                Need(EditorSceneManager.SaveScene(scene), "Could not save bank cutaway");
                File.WriteAllText(OverheadOutput + "/saved.json", new JObject { ["status"] = "PASS", ["hiddenRenderers"] = overhead.Length,
                    ["preservedOtherRenderers"] = untouched.Count, ["preservedLights"] = lights.Count }.ToString());
                Debug.Log("[STVOR BANK] Saved open underground view; ceiling fittings hidden, lighting preserved");
            }
            finally { if (opened) EditorSceneManager.CloseScene(scene, true); if (previous.IsValid() && previous.isLoaded) SceneManager.SetActiveScene(previous); }
        }

        [MenuItem("Realm of Ashes/Stvor/Check open bank view (Play Mode)")]
        public static void CheckOpenBankView()
        {
            Need(!EditorApplication.isPlayingOrWillChangePlaymode, "Exit Play before bank view probe");
            for (int i = 0; i < SceneManager.sceneCount; i++) Need(!SceneManager.GetSceneAt(i).isDirty, "Save edited scenes before bank probe");
            var fixture = JObject.Parse(File.ReadAllText(Application.dataPath + "/../Library/GameEntryProbe/server.json"));
            Need(fixture.Value<string>("location") == "stvorBank", "Use an isolated bank fixture");
            overheadOldOptions = EditorSettings.enterPlayModeOptionsEnabled; overheadOldMode = EditorSettings.enterPlayModeOptions;
            overheadOldStart = EditorSceneManager.playModeStartScene; overheadOldEnvironment = Env.Select(Environment.GetEnvironmentVariable).ToArray();
            var values = new[] { "1", fixture.Value<string>("baseUrl"), fixture.Value<string>("login"), fixture.Value<string>("password") };
            for (int i = 0; i < Env.Length; i++) Environment.SetEnvironmentVariable(Env[i], values[i]);
            EditorSettings.enterPlayModeOptionsEnabled = true; EditorSettings.enterPlayModeOptions = EnterPlayModeOptions.DisableDomainReload;
            EditorSceneManager.playModeStartScene = AssetDatabase.LoadAssetAtPath<SceneAsset>("Assets/Scenes/Wasteland.unity");
            overheadRunning = true; EditorApplication.playModeStateChanged += OverheadPlay;
            EditorApplication.EnterPlaymode();
        }

        static async void OverheadPlay(PlayModeStateChange state)
        {
            if (state == PlayModeStateChange.EnteredEditMode)
            {
                for (int i = 0; i < Env.Length; i++) Environment.SetEnvironmentVariable(Env[i], overheadOldEnvironment[i]);
                EditorSettings.enterPlayModeOptionsEnabled = overheadOldOptions; EditorSettings.enterPlayModeOptions = overheadOldMode;
                EditorSceneManager.playModeStartScene = overheadOldStart; overheadRunning = false;
                EditorApplication.playModeStateChanged -= OverheadPlay; return;
            }
            if (state != PlayModeStateChange.EnteredPlayMode) return;
            var report = new JObject { ["status"] = "RUNNING" };
            try
            {
                await RoaStvorPopulationProbe.Wait(() => RoaGameBootstrap.Active?.InGame == true && !RoaGameBootstrap.Active.LoadingVisible, "Bank fixture entry timed out", 150);
                var game = RoaGameBootstrap.Active; game.WorldOverview?.StopAllCoroutines();
                Need(game.Loader.Current.Id == "stvorBank", "Bank fixture entered another location");
                var content = Object.FindObjectsByType<RoaUnityLocationScene>(FindObjectsInactive.Include).Single(location => location.LocationId == "stvorBank")
                    .transform.Find("StaticContent_EDITABLE");
                var overhead = InteriorOverhead(content);
                Need(overhead.All(renderer => !renderer.enabled), "Ceiling or fitting was restored at runtime");
                var lights = content.GetComponentsInChildren<Light>(true);
                Need(lights.Length == 8 && lights.All(light => light.enabled && light.gameObject.activeInHierarchy && light.intensity > 0), "Bank lighting was disabled");
                var focus = new GameObject("Bank cutaway review focus"); focus.transform.position = new Vector3(0, 1, 0);
                Transform oldTarget = game.CameraRig.Target;
                try
                {
                    game.CameraRig.Target = focus.transform; game.CameraRig.PitchDeg = 53; game.CameraRig.YawDeg = 0;
                    game.CameraRig.SetDistance(26, false); game.CameraRig.SnapToTarget(); await Task.Delay(500);
                    await RoaStvorPopulationProbe.Capture(game, 1920, 1080, "desktop.png", false, OverheadOutput);
                    await RoaStvorPopulationProbe.Capture(game, 844, 390, "mobile.png", true, OverheadOutput);
                }
                finally { game.CameraRig.Target = oldTarget; Object.Destroy(focus); }
                Need(overhead.All(renderer => !renderer.enabled), "Capture or visibility update restored overhead geometry");
                report["status"] = "PASS"; report["hiddenRenderers"] = overhead.Length; report["activeLights"] = lights.Length;
            }
            catch (Exception error) { report["status"] = "FAIL"; report["error"] = error.ToString(); Debug.LogException(error); }
            finally
            {
                Directory.CreateDirectory(OverheadOutput); File.WriteAllText(OverheadOutput + "/runtime.json", report.ToString());
                EditorApplication.ExitPlaymode();
            }
        }
    }
}
#endif
