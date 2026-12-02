#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Kromka.Authoring;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    public static partial class RoaStvorSigns
    {
        static readonly string[] EnvNames = { "ROA_UNITY_AUTOMATION", "ROA_UNITY_BASE_URL", "ROA_UNITY_LOGIN", "ROA_UNITY_PASSWORD" };
        static string[] oldEnv; static bool oldOptions; static EnterPlayModeOptions oldMode; static SceneAsset oldStart; static string cityHash, bankHash;
        static bool exitOnly;
        [MenuItem("Realm of Ashes/Stvor/Check mounted signs in game")]
        public static void CheckGame() => StartCheck(false);
        [MenuItem("Realm of Ashes/Stvor/Check bank exit sign clearance in game")]
        public static void CheckExitGame() => StartCheck(true);
        static void StartCheck(bool onlyExit)
        {
            exitOnly = onlyExit;
            Need(!EditorApplication.isPlayingOrWillChangePlaymode, "Exit Play first"); Need(JObject.Parse(File.ReadAllText(Work + "/saved.json")).Value<string>("status") == "PASS_SAVED_REOPENED_GEOMETRY", "Save verified signs first");
            foreach (var s in EditorSceneManager.GetSceneManagerSetup()) Need(!UnityEngine.SceneManagement.SceneManager.GetSceneByPath(s.path).isDirty, "Save open scenes first");
            cityHash = Hash(CityScene); bankHash = Hash(BankScene); var fixture = JObject.Parse(File.ReadAllText("Library/StvorPopulationProbe/server.json")); oldEnv = EnvNames.Select(Environment.GetEnvironmentVariable).ToArray(); var values = new[] { "1", fixture.Value<string>("baseUrl"), fixture.Value<string>("login"), fixture.Value<string>("password") };
            for (int i = 0; i < EnvNames.Length; i++) Environment.SetEnvironmentVariable(EnvNames[i], values[i]); oldOptions = EditorSettings.enterPlayModeOptionsEnabled; oldMode = EditorSettings.enterPlayModeOptions; oldStart = EditorSceneManager.playModeStartScene;
            EditorSettings.enterPlayModeOptionsEnabled = true; EditorSettings.enterPlayModeOptions = EnterPlayModeOptions.DisableDomainReload; EditorSceneManager.playModeStartScene = AssetDatabase.LoadAssetAtPath<SceneAsset>("Assets/Scenes/Wasteland.unity"); File.WriteAllText(Work + "/runtime.json", new JObject { ["status"] = "STARTING" }.ToString()); EditorApplication.playModeStateChanged += SignsPlay; EditorApplication.EnterPlaymode();
        }
        static async void SignsPlay(PlayModeStateChange state)
        {
            if (state != PlayModeStateChange.EnteredPlayMode) return; EditorApplication.playModeStateChanged -= SignsPlay;
            var r = new JObject { ["status"] = "RUNNING", ["citySHA256"] = cityHash, ["bankSHA256"] = bankHash }; var rows = new JArray(); if (exitOnly) foreach (var row in JObject.Parse(File.ReadAllText(Work + "/runtime-progress.json"))["signs"].Where(s => s.Value<string>("owner") != "stvor_bank_exit_door")) rows.Add(row.DeepClone()); r["signs"] = rows;
            try
            {
                await RoaStvorPopulationProbe.Wait(() => RoaGameBootstrap.Active?.InGame == true && !RoaGameBootstrap.Active.LoadingVisible, "Fixture login failed", 150); var g = RoaGameBootstrap.Active; g.WorldOverview?.StopAllCoroutines(); g.MenuOpenTutorial(false); g.MenuOpenGameMenu(false);
                var saved = JObject.Parse(File.ReadAllText(Work + "/saved.json")); int ordinal = 0;
                foreach (var record in saved["scenes"])
                {
                    string id = record.Value<string>("path") == CityScene ? "sluiceCity" : "stvorBank";
                    if (exitOnly && id == "sluiceCity") { ordinal += record["signs"].Count(); continue; }
                    var enter = await RoaStvorPopulationProbe.Ack(g, "qaTravel", ("to", id)); RoaStvorPopulationProbe.Ok(enter, "Load signage"); await RoaStvorPopulationProbe.Wait(() => !g.LoadingVisible && g.Loader.Current?.Id == id, "Sign scene did not load", 75);
                    var captions = g.Loader.GetComponentsInChildren<TextMesh>(true).Where(t => t.transform.parent != null && t.transform.parent.name == RoaMountedSign.RootName).ToArray();
                    // Authored scenes are loaded additively, outside the loader's own transform.
                    if (captions.Length == 0) captions = Object.FindObjectsByType<TextMesh>(FindObjectsInactive.Include, FindObjectsSortMode.None).Where(t => t.transform.parent != null && t.transform.parent.name == RoaMountedSign.RootName && t.GetComponentInParent<RealmOfAshes.World.RoaUnityLocationScene>()?.LocationId == id).ToArray();
                    Need(captions.Length == record["signs"].Count(), "Actual game lost a saved sign");
                    foreach (var specification in record["signs"].OfType<JObject>())
                    {
                        string owner = specification.Value<string>("owner"), caption = specification.Value<string>("caption"); var q = specification["position"]; var pos = new Vector3(q.Value<float>("x"), q.Value<float>("y"), q.Value<float>("z"));
                        string file = "sign-" + (++ordinal).ToString("00"); if (exitOnly && owner != "stvor_bank_exit_door") continue;
                        TextMesh FindCaption() => Object.FindObjectsByType<TextMesh>(FindObjectsInactive.Include, FindObjectsSortMode.None).Where(t => t.transform.parent?.name == RoaMountedSign.RootName && t.text == caption && t.GetComponentInParent<KromkaPlacedObjectAuthoring>()?.StableObjectId == owner).OrderBy(t => Vector3.Distance(t.transform.parent.position, pos)).First();
                        var text = FindCaption(); var outward = -text.transform.parent.forward;
                        var stage = pos + outward * 4; var placed = await RoaStvorPopulationProbe.Ack(g, "qaTravel", ("to", id), ("x", stage.x), ("z", stage.z)); RoaStvorPopulationProbe.Ok(placed, "Sign viewpoint"); await RoaStvorPopulationProbe.Wait(() => !g.LoadingVisible && g.Loader.Current?.Id == id, "Sign viewpoint failed", 60); await Task.Delay(350);
                        text = FindCaption(); var sign = text.transform.parent;
                        float width = record["signs"].OfType<JObject>().Where(s => s.Value<string>("owner") == owner && s.Value<string>("caption") == text.text).First().Value<float>("panelWidth");
                        var rig = g.CameraRig; var old = rig.Target; float d = rig.Distance, y = rig.YawDeg, p = rig.PitchDeg; var focus = new GameObject("Sign review focus");
                        try { focus.transform.position = pos; rig.Target = focus.transform; rig.YawDeg = sign.eulerAngles.y; rig.PitchDeg = 12; rig.SetDistance(Mathf.Max(4.2f, width * 1.15f), false); rig.SnapToTarget(); await Task.Delay(450); foreach (bool mobile in new[] { false, true }) await RoaStvorPopulationProbe.Capture(g, mobile ? 1280 : 1920, mobile ? 720 : 1080, file + (mobile ? "-mobile.png" : "-desktop.png"), mobile, Work); }
                        finally { rig.Target = old; rig.YawDeg = y; rig.PitchDeg = p; rig.SetDistance(d, false); rig.SnapToTarget(); Object.Destroy(focus); }
                        Need(text.GetComponent<Renderer>().enabled && text.GetComponent<Renderer>().sharedMaterial.mainTexture != null, "Actual lettering renderer unavailable"); rows.Add(new JObject { ["owner"] = owner, ["caption"] = text.text, ["position"] = V(pos), ["filePrefix"] = file, ["actualGlyphBounds"] = B(text.GetComponent<Renderer>().localBounds), ["letterPosition"] = V(text.transform.localPosition) }); File.WriteAllText(Work + "/runtime-progress.json", r.ToString());
                    }
                }
                Need(rows.Count == 13, "Incomplete gameplay signage capture"); r["status"] = "PASS_RUNTIME_RESTORE_PENDING";
            }
            catch (Exception e) { r["status"] = "FAIL"; r["error"] = e.ToString(); Debug.LogException(e); }
            finally { File.WriteAllText(Work + "/runtime.json", r.ToString()); for (int i = 0; i < EnvNames.Length; i++) Environment.SetEnvironmentVariable(EnvNames[i], oldEnv[i]); EditorSettings.enterPlayModeOptionsEnabled = oldOptions; EditorSettings.enterPlayModeOptions = oldMode; EditorSceneManager.playModeStartScene = oldStart; EditorApplication.isPlaying = false; }
        }
        [MenuItem("Realm of Ashes/Stvor/Verify sign test restoration")]
        public static void VerifySignsRestoration()
        {
            Need(!EditorApplication.isPlayingOrWillChangePlaymode, "Wait for edit mode"); var r = JObject.Parse(File.ReadAllText(Work + "/runtime.json")); Need(Hash(CityScene) == r.Value<string>("citySHA256") && Hash(BankScene) == r.Value<string>("bankSHA256"), "Saved scenes changed during game probe");
            for (int i = 0; i < UnityEngine.SceneManagement.SceneManager.sceneCount; i++) Need(!UnityEngine.SceneManagement.SceneManager.GetSceneAt(i).isDirty, "Preserve unsaved editor changes before restoring Stvor");
            var scene = UnityEngine.SceneManagement.SceneManager.GetSceneByPath(CityScene); if (!scene.isLoaded) scene = EditorSceneManager.OpenScene(CityScene); Need(!scene.isDirty, "Stvor not restored cleanly"); Need(EditorSceneManager.SaveScene(scene, Work + "/restored-city-copy.unity", true) && Hash(Work + "/restored-city-copy.unity") == Hash(CityScene), "Editor differs from saved scene"); r["editorStatePreserved"] = true; if (r.Value<string>("status") == "PASS_RUNTIME_RESTORE_PENDING") r["status"] = "PASS"; File.WriteAllText(Work + "/runtime.json", r.ToString());
        }
    }
}
#endif
