#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    public static partial class RoaStvorAuditCorrections
    {
        static readonly string[] EnvNames = { "ROA_UNITY_AUTOMATION", "ROA_UNITY_BASE_URL", "ROA_UNITY_LOGIN", "ROA_UNITY_PASSWORD" };
        static string[] oldEnv; static bool oldOptions; static EnterPlayModeOptions oldMode; static SceneAsset oldStart; static string sceneHash;
        [MenuItem("Realm of Ashes/Stvor/Check saved audit corrections in game")]
        public static void CheckInGame()
        {
            Need(!EditorApplication.isPlayingOrWillChangePlaymode, "Exit Play first");
            for (int i = 0; i < UnityEngine.SceneManagement.SceneManager.sceneCount; i++) Need(!UnityEngine.SceneManagement.SceneManager.GetSceneAt(i).isDirty, "Save open scenes first");
            var saved = JObject.Parse(File.ReadAllText(Work + "/saved.json")); Need(saved.Value<string>("status") == "PASS_SAVED_REOPENED_GEOMETRY" && saved.Value<string>("sceneSHA256") == Hash(ScenePath), "Current geometry has not passed saved-scene checks");
            var fixture = JObject.Parse(File.ReadAllText("Library/StvorPopulationProbe/server.json")); sceneHash = Hash(ScenePath);
            oldEnv = EnvNames.Select(Environment.GetEnvironmentVariable).ToArray(); var values = new[] { "1", fixture.Value<string>("baseUrl"), fixture.Value<string>("login"), fixture.Value<string>("password") };
            for (int i = 0; i < EnvNames.Length; i++) Environment.SetEnvironmentVariable(EnvNames[i], values[i]);
            oldOptions = EditorSettings.enterPlayModeOptionsEnabled; oldMode = EditorSettings.enterPlayModeOptions; oldStart = EditorSceneManager.playModeStartScene;
            EditorSettings.enterPlayModeOptionsEnabled = true; EditorSettings.enterPlayModeOptions = EnterPlayModeOptions.DisableDomainReload; EditorSceneManager.playModeStartScene = AssetDatabase.LoadAssetAtPath<SceneAsset>("Assets/Scenes/Wasteland.unity");
            File.WriteAllText(Work + "/runtime.json", new JObject { ["status"] = "STARTING" }.ToString()); EditorApplication.playModeStateChanged += RunPlay; EditorApplication.EnterPlaymode();
        }
        static async void RunPlay(PlayModeStateChange state)
        {
            if (state != PlayModeStateChange.EnteredPlayMode) return; EditorApplication.playModeStateChanged -= RunPlay;
            var report = new JObject { ["status"] = "RUNNING", ["sceneSHA256"] = sceneHash };
            try
            {
                await RoaStvorPopulationProbe.Wait(() => RoaGameBootstrap.Active?.InGame == true && !RoaGameBootstrap.Active.LoadingVisible, "Fixture login failed", 150);
                var g = RoaGameBootstrap.Active; g.WorldOverview?.StopAllCoroutines(); g.MenuOpenTutorial(false); g.MenuOpenGameMenu(false);
                await Position(g, -13, 40); var profile = RoaSectorSurface.Find("sluiceCity"); var walks = new JArray(); report["walks"] = walks;
                var body = g.PlayerView.GetComponentInParent<RoaPlayerController>(); var capsule = body.GetComponent<CharacterController>(); bool active = body.enabled, colliding = capsule.enabled;
                try
                {
                    body.enabled = false; capsule.enabled = false;
                    foreach (var leg in new[] { (id: "townhall-apron-join", a: new Vector2(-16, 40), b: new Vector2(-18.2f, 40)), (id: "clinic-apron-join", a: new Vector2(-14, 28.75f), b: new Vector2(-15.9f, 28.75f)) })
                    {
                        var w = await RoaCityInteractionProbe.WalkRoundTripAsync(profile, leg.id, new List<Vector2> { leg.a, leg.b }); walks.Add(new JObject { ["id"] = leg.id, ["outwardSteps"] = w.outwardSteps, ["returnSteps"] = w.returnSteps, ["maximumFootGap"] = w.maximumFootGap, ["maximumUpwardStep"] = w.maximumUpwardStep });
                    }
                }
                finally { body.enabled = active; capsule.enabled = colliding; }
                await Photo(g, "civic-approaches", new Vector3(-15, 1, 34), 28, 25, 52);
                await Position(g, -71.5f, -28); await Photo(g, "perimeter-poles", new Vector3(-75.7f, -1, -34), 20, -45, 33);
                await Position(g, -58, -7); await Photo(g, "technical-tools", new Vector3(-61, -1.9f, -7), 9, 10, 45);
                report["photos"] = new JArray("civic-approaches-desktop.png", "civic-approaches-mobile.png", "perimeter-poles-desktop.png", "perimeter-poles-mobile.png", "technical-tools-desktop.png", "technical-tools-mobile.png");
                report["status"] = "PASS_RUNTIME_RESTORE_PENDING";
            }
            catch (Exception e) { report["status"] = "FAIL"; report["error"] = e.ToString(); Debug.LogException(e); }
            finally
            {
                File.WriteAllText(Work + "/runtime.json", report.ToString()); for (int i = 0; i < EnvNames.Length; i++) Environment.SetEnvironmentVariable(EnvNames[i], oldEnv[i]);
                EditorSettings.enterPlayModeOptionsEnabled = oldOptions; EditorSettings.enterPlayModeOptions = oldMode; EditorSceneManager.playModeStartScene = oldStart; EditorApplication.isPlaying = false;
            }
        }
        static async Task Position(RoaGameBootstrap g, float x, float z)
        {
            var ack = await RoaStvorPopulationProbe.Ack(g, "qaTravel", ("to", "sluiceCity"), ("x", x), ("z", z)); RoaStvorPopulationProbe.Ok(ack, "City audit viewpoint");
            await RoaStvorPopulationProbe.Wait(() => !g.LoadingVisible && g.Loader.Current?.Id == "sluiceCity", "City load failed", 60); await Task.Delay(1000);
        }
        static async Task Photo(RoaGameBootstrap g, string name, Vector3 at, float distance, float yaw, float pitch)
        {
            var rig = g.CameraRig; var old = rig.Target; float d = rig.Distance, y = rig.YawDeg, p = rig.PitchDeg; var focus = new GameObject("Audit review focus");
            try { focus.transform.position = at; rig.Target = focus.transform; rig.YawDeg = yaw; rig.PitchDeg = pitch; rig.SetDistance(distance, false); rig.SnapToTarget(); await Task.Delay(700); foreach (bool mobile in new[] { false, true }) await RoaStvorPopulationProbe.Capture(g, mobile ? 1280 : 1920, mobile ? 720 : 1080, name + (mobile ? "-mobile.png" : "-desktop.png"), mobile, Work); }
            finally { rig.Target = old; rig.YawDeg = y; rig.PitchDeg = p; rig.SetDistance(d, false); rig.SnapToTarget(); Object.Destroy(focus); }
        }
        [MenuItem("Realm of Ashes/Stvor/Verify audit test restoration")]
        public static void VerifyRestoration()
        {
            Need(!EditorApplication.isPlayingOrWillChangePlaymode, "Wait for edit mode"); var report = JObject.Parse(File.ReadAllText(Work + "/runtime.json")); Need(Hash(ScenePath) == report.Value<string>("sceneSHA256"), "Saved city changed during test");
            var scene = UnityEngine.SceneManagement.SceneManager.GetSceneByPath(ScenePath); Need(scene.isLoaded && !scene.isDirty, "City edit scene was not restored cleanly"); Need(EditorSceneManager.SaveScene(scene, Work + "/restored-copy.unity", true), "Cannot verify editor copy"); Need(Hash(Work + "/restored-copy.unity") == Hash(ScenePath), "Editor copy differs from saved city");
            report["editorStatePreserved"] = true; if (report.Value<string>("status") == "PASS_RUNTIME_RESTORE_PENDING") report["status"] = "PASS"; File.WriteAllText(Work + "/runtime.json", report.ToString());
        }
    }
}
#endif
