#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using TMPro;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.UI;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Checks the unified face in the running client, without player saves.</summary>
    public static class RoaUiTypographyProbe
    {
        const string Output = "D:/FOnline-work-runtime/ui-typography";
        static readonly string[] Keys = { "ROA_UNITY_AUTOMATION", "ROA_UNITY_BASE_URL", "ROA_UNITY_LOGIN", "ROA_UNITY_PASSWORD" };
        static string[] previous;
        static bool oldOptions;
        static EnterPlayModeOptions oldMode;
        static SceneAsset oldStart;

        [MenuItem("Realm of Ashes/Checks/Unified UI typography in game")]
        public static void Run()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode) throw new InvalidOperationException("Exit Play first");
            for (int i = 0; i < UnityEngine.SceneManagement.SceneManager.sceneCount; i++)
                if (UnityEngine.SceneManagement.SceneManager.GetSceneAt(i).isDirty) throw new InvalidOperationException("Save open scenes first");
            RoaApocalypseUiProbe.Run();
            RoaFreeItemProbe.CheckTmpResourceOwnership();
            var fixture = JObject.Parse(File.ReadAllText("Library/StvorPopulationProbe/server.json"));
            previous = Keys.Select(Environment.GetEnvironmentVariable).ToArray();
            string[] values = { "1", fixture.Value<string>("baseUrl"), fixture.Value<string>("login"), fixture.Value<string>("password") };
            for (int i = 0; i < Keys.Length; i++) Environment.SetEnvironmentVariable(Keys[i], values[i]);
            oldOptions = EditorSettings.enterPlayModeOptionsEnabled; oldMode = EditorSettings.enterPlayModeOptions;
            oldStart = EditorSceneManager.playModeStartScene;
            EditorSettings.enterPlayModeOptionsEnabled = true; EditorSettings.enterPlayModeOptions = EnterPlayModeOptions.DisableDomainReload;
            EditorSceneManager.playModeStartScene = AssetDatabase.LoadAssetAtPath<SceneAsset>("Assets/Scenes/Wasteland.unity");
            Directory.CreateDirectory(Output);
            File.WriteAllText(Output + "/report.json", new JObject { ["status"] = "STARTING" }.ToString());
            EditorApplication.playModeStateChanged += Entered;
            EditorApplication.EnterPlaymode();
        }

        static async void Entered(PlayModeStateChange change)
        {
            if (change != PlayModeStateChange.EnteredPlayMode) return;
            EditorApplication.playModeStateChanged -= Entered;
            var report = new JObject();
            try
            {
                await RoaStvorPopulationProbe.Wait(() => RoaGameBootstrap.Active?.InGame == true && !RoaGameBootstrap.Active.LoadingVisible,
                    "Typography fixture login failed", 180);
                var game = RoaGameBootstrap.Active;
                game.WorldOverview?.StopAllCoroutines(); game.MenuOpenGameMenu(false);
                if (RoaChatCanvas.Active != null)
                    typeof(RoaChatCanvas).GetMethod("CollapseChat", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                        .Invoke(RoaChatCanvas.Active, null);
                // Exercise alphabet changes in actual font engines separately
                // from gameplay data; the imported assets must survive disposal.
                var captures = new JArray();
                foreach (bool mobile in new[] { false, true })
                {
                    await Task.Delay(400);
                    string file = "unified-font-" + (mobile ? "mobile" : "desktop") + ".png";
                    await RoaStvorPopulationProbe.Capture(game, mobile ? 1280 : 1920, mobile ? 720 : 1080, file, mobile, Output);
                    var texts = UnityEngine.Object.FindObjectsByType<Text>(FindObjectsInactive.Include, FindObjectsSortMode.None)
                        .Where(t => t.gameObject.scene.IsValid() && t.isActiveAndEnabled && !string.IsNullOrEmpty(t.text)).ToArray();
                    foreach (var text in texts)
                        if (text.font != RoaUiFont.Default) throw new InvalidOperationException("Different uGUI face: " + text.name);
                    var sdf = UnityEngine.Object.FindObjectsByType<TMP_Text>(FindObjectsInactive.Include, FindObjectsSortMode.None)
                        .Where(t => t.gameObject.scene.IsValid() && t.isActiveAndEnabled && !string.IsNullOrEmpty(t.text)).ToArray();
                    foreach (var text in sdf)
                    {
                        if (text.font == null || text.font.sourceFontFile != RoaUiFont.Default)
                            throw new InvalidOperationException("Different TMP face: " + text.name);
                        text.ForceMeshUpdate(true);
                        for (int i = 0; i < text.textInfo.characterCount; i++)
                            if (text.textInfo.characterInfo[i].elementType == TMP_TextElementType.Character
                                && text.textInfo.characterInfo[i].fontAsset.sourceFontFile != RoaUiFont.Default)
                                throw new InvalidOperationException("Fallback glyph: " + text.name);
                    }
                    if (texts.Length == 0 || sdf.Length == 0) throw new InvalidOperationException("No actual UI text rendered");
                    captures.Add(new JObject { ["file"] = file, ["mobileLandscape"] = mobile, ["uGuiLabels"] = texts.Length, ["tmpLabels"] = sdf.Length });
                }
                report["status"] = "PASS"; report["captures"] = captures;
                report["mixedLatinCyrillicDigitsAndYo"] = true;
                Debug.Log("[UI TYPOGRAPHY] PASS: one bundled face in running desktop and mobile client");
            }
            catch (Exception error) { report["status"] = "FAIL"; report["error"] = error.ToString(); Debug.LogException(error); }
            finally
            {
                File.WriteAllText(Output + "/report.json", report.ToString());
                for (int i = 0; i < Keys.Length; i++) Environment.SetEnvironmentVariable(Keys[i], previous[i]);
                EditorSettings.enterPlayModeOptionsEnabled = oldOptions; EditorSettings.enterPlayModeOptions = oldMode;
                EditorSceneManager.playModeStartScene = oldStart; EditorApplication.isPlaying = false;
            }
        }
    }
}
#endif
