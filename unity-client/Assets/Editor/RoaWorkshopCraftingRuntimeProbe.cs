#if UNITY_EDITOR
using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace RealmOfAshes.EditorTools
{
    public static class RoaWorkshopCraftingRuntimeProbe
    {
        const string Output = "D:/FOnline-work-runtime/craft-npc-only/runtime";
        const string Copies = "Library/WorkshopCraftingProbe";
        static readonly string[] Keys = { "ROA_UNITY_AUTOMATION", "ROA_UNITY_BASE_URL", "ROA_UNITY_LOGIN", "ROA_UNITY_PASSWORD" };
        static readonly BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        static string[] previous;
        static bool oldOptions;
        static EnterPlayModeOptions oldMode;
        static SceneAsset oldStart;
        static JArray snapshots;
        static bool desktopOnly;
        static JObject carriedReport;
        static void Need(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
        static string Sha(string p) { using var h = SHA256.Create(); return BitConverter.ToString(h.ComputeHash(File.ReadAllBytes(p))).Replace("-", "").ToLowerInvariant(); }

        [MenuItem("Realm of Ashes/Checks/Workshop NPC crafting in game (preserve editor state)")]
        public static void Run() => Start(false);

        [MenuItem("Realm of Ashes/Checks/Retake workshop desktop photo only")]
        public static void RetakeDesktop() => Start(true);

        static void Start(bool onlyDesktop)
        {
            Need(!EditorApplication.isPlayingOrWillChangePlaymode, "Exit Play first");
            Directory.CreateDirectory(Output); Directory.CreateDirectory(Copies);
            desktopOnly = onlyDesktop;
            if (desktopOnly)
            {
                carriedReport = JObject.Parse(File.ReadAllText(Output + "/report.json"));
                Need(carriedReport.Value<string>("status") == "PASS", "A passed gameplay receipt is required before photos-only work");
                File.Copy(Output + "/report.json", Output + "/before-desktop-retake.json", true);
            }
            string copyFolder = Copies + "/" + Guid.NewGuid().ToString("N");
            Directory.CreateDirectory(copyFolder);
            snapshots = new JArray();
            // Normal Play restores named dirty scenes from its editor cache.
            // Preserve additional exact copies and verify restoration afterwards;
            // never save the user's scene to its original path.
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                var scene = SceneManager.GetSceneAt(i);
                Need(!string.IsNullOrEmpty(scene.path), "An untitled user scene needs a chosen path before this probe");
                string copy = copyFolder + "/before-play-" + i + ".unity";
                Need(EditorSceneManager.SaveScene(scene, copy, true), "Cannot preserve editor scene copy");
                snapshots.Add(new JObject { ["path"] = scene.path, ["dirty"] = scene.isDirty, ["copy"] = copy,
                    ["copySHA256"] = Sha(copy), ["savedFileSHA256"] = Sha(scene.path) });
            }
            var fixture = JObject.Parse(File.ReadAllText("Library/StvorPopulationProbe/server.json"));
            previous = Keys.Select(Environment.GetEnvironmentVariable).ToArray();
            string[] values = { "1", fixture.Value<string>("baseUrl"), fixture.Value<string>("login"), fixture.Value<string>("password") };
            for (int i = 0; i < Keys.Length; i++) Environment.SetEnvironmentVariable(Keys[i], values[i]);
            oldOptions = EditorSettings.enterPlayModeOptionsEnabled; oldMode = EditorSettings.enterPlayModeOptions;
            oldStart = EditorSceneManager.playModeStartScene;
            EditorSettings.enterPlayModeOptionsEnabled = true; EditorSettings.enterPlayModeOptions = EnterPlayModeOptions.DisableDomainReload;
            EditorSceneManager.playModeStartScene = AssetDatabase.LoadAssetAtPath<SceneAsset>("Assets/Scenes/Wasteland.unity");
            File.WriteAllText(Output + "/report.json", new JObject { ["status"] = "STARTING", ["editorSnapshots"] = snapshots.DeepClone() }.ToString());
            EditorApplication.playModeStateChanged += Changed;
            EditorApplication.EnterPlaymode();
        }

        static async void Changed(PlayModeStateChange change)
        {
            if (change == PlayModeStateChange.EnteredEditMode)
            {
                EditorApplication.playModeStateChanged -= Changed;
                EditorSettings.enterPlayModeOptionsEnabled = oldOptions; EditorSettings.enterPlayModeOptions = oldMode;
                EditorSceneManager.playModeStartScene = oldStart;
                EditorApplication.delayCall += VerifyEditorRestored;
                return;
            }
            if (change != PlayModeStateChange.EnteredPlayMode) return;
            var report = desktopOnly ? (JObject)carriedReport.DeepClone() : new JObject();
            report["status"] = "RUNNING"; report["editorSnapshots"] = snapshots.DeepClone();
            try
            {
                await RoaStvorPopulationProbe.Wait(() => RoaGameBootstrap.Active?.InGame == true && !RoaGameBootstrap.Active.LoadingVisible, "Workshop fixture login failed", 180);
                var game = RoaGameBootstrap.Active;
                game.WorldOverview?.StopAllCoroutines(); game.MenuOpenGameMenu(false); game.MenuOpenTutorial(false);
                var rows = game.Loader.Current.Objects.Where(o => o.Interactive?.Value<string>("kind") == "workshopDecoration").ToArray();
                Need(rows.Length == 6, "Expected six municipal workshop decorations");
                var results = desktopOnly ? (JArray)report["workshops"] : new JArray();
                if (!desktopOnly) report["workshops"] = results;
                if (desktopOnly) rows = rows.Where(o => o.Id == "station_plot_14").ToArray();
                foreach (var shell in rows)
                {
                    var actor = RoaStvorPopulationProbe.Actors(game).Single(a => a.Value<string>("stationObjectId") == shell.Id);
                    var travel = await RoaStvorPopulationProbe.Ack(game, "qaTravel", ("to", "sluiceCity"), ("x", actor.Value<float>("x")), ("z", actor.Value<float>("z") + 1.3f));
                    RoaStvorPopulationProbe.Ok(travel, "Approach corresponding master");
                    await RoaStvorPopulationProbe.Wait(() => game.InGame && !game.LoadingVisible, "Workshop approach failed");
                    await Task.Delay(300);
                    await RoaStvorPopulationProbe.Approach(game, new Vector2(travel.Value<float>("x"), travel.Value<float>("z")));
                    Need(game.Enemies.TryFindInteractable(game.Interaction.Player.transform.position, game.Interaction.ActorRange, out JObject selected, out Vector3 at)
                        && selected.Value<string>("stationObjectId") == shell.Id, "Corresponding living master cannot be selected: " + shell.Id);
                    typeof(RoaInteraction).GetField("_candidate", Private).SetValue(game.Interaction, selected);
                    var kind = typeof(RoaInteraction).GetField("_candidateKind", Private);
                    kind.SetValue(game.Interaction, Enum.Parse(kind.FieldType, "Actor"));
                    typeof(RoaInteraction).GetMethod("Interact", Private).Invoke(game.Interaction, null);
                    await RoaStvorPopulationProbe.Wait(() => game.Interaction.CraftingOpen && game.Interaction.CraftingPlot != null, "Master crafting UI did not open");
                    await RoaStvorPopulationProbe.Wait(() =>
                    {
                        var canvas = UnityEngine.Object.FindFirstObjectByType<RoaCraftingCanvas>();
                        var panel = canvas == null ? null : (GameObject)typeof(RoaCraftingCanvas).GetField("_root", Private).GetValue(canvas);
                        return panel != null && panel.activeInHierarchy;
                    }, "Crafting canvas has not finished creating its live overlay");
                    var authoredMaster = game.Loader.Current.Objects.Single(o => o.Id == shell.Interactive.Value<string>("craftingNpcId"));
                    string station = authoredMaster.Entity["craftingStations"][0].ToString();
                    Need(game.Interaction.CraftingStation == station, "Master opened another profession");
                    var targets = (IEnumerable)typeof(RoaInteraction).GetField("_staticTargets", Private).GetValue(game.Interaction);
                    foreach (object target in targets)
                    {
                        var data = (JObject)target.GetType().GetField("Data").GetValue(target);
                        Need(data.Value<string>("id") != shell.Id, "Decorative shell still has an interaction target");
                    }
                    var result = new JObject { ["id"] = shell.Id, ["profession"] = station,
                        ["recipeCount"] = RoaCraftingData.Recipes.Count(r => r.Station == station), ["npcSelected"] = true,
                        ["buildingTier"] = game.Interaction.CraftingPlot.Value<int>("buildingTier") };
                    if (!desktopOnly) results.Add(result);
                    foreach (bool mobile in desktopOnly ? new[] { false } : new[] { false, true })
                        await RoaStvorPopulationProbe.Capture(game, mobile ? 1280 : 1920, mobile ? 720 : 1080,
                            station + (mobile ? "-mobile.png" : "-desktop.png"), mobile, Output);
                    if (!desktopOnly && station == "weapon_bench")
                    {
                        game.Interaction.CraftRecipe(RoaCraftingData.Recipes.Single(r => r.Id == "knifecraft"));
                        await RoaStvorPopulationProbe.Wait(() => !(bool)typeof(RoaInteraction).GetField("_craftPending", Private).GetValue(game.Interaction), "Actual Unity craft acknowledgement missing");
                        string status = (string)typeof(RoaInteraction).GetField("_status", Private).GetValue(game.Interaction);
                        Need(status.StartsWith("Создано:", StringComparison.Ordinal), "Unity craft refused: " + status);
                        result["realCraft"] = "PASS";
                    }
                    game.Interaction.CraftingClose();
                    File.WriteAllText(Output + "/report.json", report.ToString());
                }
                report["status"] = "PASS_RUNTIME_EDITOR_RESTORE_PENDING";
                if (desktopOnly) report["desktopPhotoRetakenAfterCanvasReady"] = true;
            }
            catch (Exception error) { report["status"] = "FAIL"; report["error"] = error.ToString(); Debug.LogException(error); }
            finally
            {
                File.WriteAllText(Output + "/report.json", report.ToString());
                for (int i = 0; i < Keys.Length; i++) Environment.SetEnvironmentVariable(Keys[i], previous[i]);
                EditorApplication.isPlaying = false;
            }
        }

        [MenuItem("Realm of Ashes/Checks/Verify workshop test editor restoration (copy only)")]
        public static void VerifyEditorRestored()
        {
            var report = JObject.Parse(File.ReadAllText(Output + "/report.json"));
            snapshots = (JArray)report["editorSnapshots"];
            try
            {
                Need(SceneManager.sceneCount == snapshots.Count, "Editor scene count changed");
                for (int i = 0; i < snapshots.Count; i++)
                {
                    var scene = SceneManager.GetSceneAt(i); var snapshot = snapshots[i];
                    Need(scene.path == snapshot.Value<string>("path"), "Editor scene path changed");
                    Need(Sha(scene.path) == snapshot.Value<string>("savedFileSHA256"), "Original scene file changed during Play");
                    string copy = Path.GetDirectoryName(snapshot.Value<string>("copy")) + "/after-play-" + i + ".unity";
                    Need(EditorSceneManager.SaveScene(scene, copy, true), "Cannot compare restored scene");
                    Need(Sha(copy) == snapshot.Value<string>("copySHA256"), "Restored unsaved editor state differs; exact before/after copies retained");
                }
                report["editorStatePreserved"] = true;
                if (report.Value<string>("status") == "PASS_RUNTIME_EDITOR_RESTORE_PENDING") report["status"] = "PASS";
            }
            catch (Exception error) { report["editorStatePreserved"] = false; report["editorRestoreError"] = error.ToString(); }
            File.WriteAllText(Output + "/report.json", report.ToString());
        }
    }
}
#endif
