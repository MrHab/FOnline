#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace RealmOfAshes.EditorTools
{
    // Uses run-game-entry-fixture.js --artifacts: never opens a user's save.
    [InitializeOnLoad]
    public static class RoaArtifactFlowProbe
    {
        const string Output = "D:/FOnline-work-runtime/artifact-flow";
        const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        static readonly string[] Keys = { "ROA_UNITY_AUTOMATION", "ROA_UNITY_BASE_URL", "ROA_UNITY_LOGIN", "ROA_UNITY_PASSWORD" };
        static string[] oldEnvironment;
        static bool running, oldOptions, targetedOnly, captureOnly;
        static EnterPlayModeOptions oldMode;
        static SceneAsset oldStart;
        static RoaArtifactFlowProbe() { EditorApplication.update += Poll; }
        static void Poll()
        {
            string request = Application.dataPath + "/../Library/ArtifactFlow.request";
            if (running || EditorApplication.isCompiling || EditorApplication.isUpdating || !File.Exists(request)) return;
            targetedOnly = File.ReadAllText(request).Trim() == "targeted";
            captureOnly = File.ReadAllText(request).Trim() == "capture";
            File.Delete(request);
            try { Run(); }
            catch (Exception error) { Directory.CreateDirectory(Output); File.WriteAllText(Output + "/request-error.txt", error.ToString()); Debug.LogException(error); }
        }
        [MenuItem("Realm of Ashes/Checks/Artifact equipment and ability flow (Play Mode)")]
        public static void Run()
        {
            Need(!EditorApplication.isPlayingOrWillChangePlaymode, "Exit Play before artifact flow probe");
            if (!targetedOnly && !captureOnly) RealmOfAshes.Editor.RoaQuickbarProbe.Run();
            var fixture = JObject.Parse(File.ReadAllText(Application.dataPath + "/../Library/GameEntryProbe/server.json"));
            oldEnvironment = Keys.Select(Environment.GetEnvironmentVariable).ToArray();
            oldOptions = EditorSettings.enterPlayModeOptionsEnabled; oldMode = EditorSettings.enterPlayModeOptions;
            oldStart = EditorSceneManager.playModeStartScene;
            string[] values = { "1", fixture.Value<string>("baseUrl"), fixture.Value<string>("login"), fixture.Value<string>("password") };
            for (int i = 0; i < Keys.Length; i++) Environment.SetEnvironmentVariable(Keys[i], values[i]);
            EditorSettings.enterPlayModeOptionsEnabled = true; EditorSettings.enterPlayModeOptions = EnterPlayModeOptions.DisableDomainReload;
            EditorSceneManager.playModeStartScene = AssetDatabase.LoadAssetAtPath<SceneAsset>("Assets/Scenes/Wasteland.unity");
            Directory.CreateDirectory(Output); running = true;
            EditorApplication.playModeStateChanged += Changed; EditorApplication.EnterPlaymode();
        }
        static async void Changed(PlayModeStateChange state)
        {
            if (state == PlayModeStateChange.EnteredEditMode)
            {
                for (int i = 0; i < Keys.Length; i++) Environment.SetEnvironmentVariable(Keys[i], oldEnvironment[i]);
                EditorSettings.enterPlayModeOptionsEnabled = oldOptions; EditorSettings.enterPlayModeOptions = oldMode;
                EditorSceneManager.playModeStartScene = oldStart; running = false; EditorApplication.playModeStateChanged -= Changed; return;
            }
            if (state != PlayModeStateChange.EnteredPlayMode) return;
            var report = new JObject { ["status"] = "RUNNING", ["screens"] = new JArray() };
            try
            {
                await RoaStvorPopulationProbe.Wait(() => RoaGameBootstrap.Active?.InGame == true && !RoaGameBootstrap.Active.LoadingVisible,
                    "Artifact fixture entry timed out", 150);
                var game = RoaGameBootstrap.Active; game.WorldOverview?.StopAllCoroutines();
                var inventory = game.Inventory; var quickbar = game.Quickbar;
                await RoaStvorPopulationProbe.Wait(() => (bool)typeof(RoaQuickbar).GetField("_loaded", Private).GetValue(quickbar), "Quickbar never loaded");
                if (captureOnly)
                {
                    Need(quickbar.Activate(0), "Shield did not activate for timer capture");
                    await RoaStvorPopulationProbe.Wait(() => !inventory.ActionPending, "Shield acknowledgement missing");
                    await RoaStvorPopulationProbe.Capture(game, 844, 390, "cooldown-844-final.png", true, Output, () =>
                    {
                        Text[] labels = (Text[])typeof(RoaHudCanvas).GetField("_artifactCooldownLabels", Private).GetValue(game.HudCanvas);
                        Text timer = labels[0];
                        Need(timer.text.Contains("с") && timer.fontSize >= 50 && timer.cachedTextGenerator.characterCountVisible >= 3,
                            "Mobile cooldown text was clipped or too small");
                        report["timer"] = timer.text; report["fontSize"] = timer.fontSize;
                        report["renderedCharacters"] = timer.cachedTextGenerator.characterCountVisible;
                    });
                    report["status"] = "PASS"; return;
                }
                if (targetedOnly)
                {
                    await CastSpring(game);
                    Need(quickbar.SlotCooldownSeconds(1) > 30f, "Targeted movement did not start cooldown");
                    await RoaStvorPopulationProbe.Capture(game, 844, 390, "targeted-cooldown-844.png", true, Output);
                    report["status"] = "WAITING_FOR_REAL_COOLDOWN"; File.WriteAllText(Output + "/targeted.json", report.ToString());
                    await RoaStvorPopulationProbe.Wait(() => quickbar.IsSlotAvailable(1), "Targeted ability never recharged", 42);
                    await CastSpring(game);
                    Need(quickbar.SlotCooldownSeconds(1) > 30f, "Recharged ability could not be used again");
                    report["status"] = "PASS"; report["targetedMovementAccepted"] = true;
                    report["actualCooldownExpired"] = true; report["secondCastAccepted"] = true;
                    return;
                }
                game.PipboyCanvas.Open(RoaPipboyCanvas.Page.Items);
                foreach (string type in new[] { "spring", "memory" })
                {
                    if (inventory.ArtifactEquipped("flow_" + type)) continue;
                    Menu(game, type).First(option => option.Label.StartsWith("Установить на пояс")).Action();
                    await RoaStvorPopulationProbe.Wait(() => !inventory.ActionPending, "Artifact equip acknowledgement missing");
                    Need(inventory.ArtifactEquipped("flow_" + type), "Inventory equip failed: " + inventory.ActionStatus);
                }
                // Exercise the actual nested menu and its button callbacks for each instance.
                string[] types = { "shell", "spring", "memory" };
                for (int i = 0; i < types.Length; i++)
                {
                    Menu(game, types[i]).First(option => option.Label.StartsWith("В быстрый слот")).Action();
                    // Old menu rows use Destroy and disappear at frame end, just
                    // as they do between two real pointer clicks.
                    await Task.Delay(80);
                    Button button = RoaItemPopups.Instance.GetComponentsInChildren<Button>(true).First(b =>
                        b.gameObject.activeInHierarchy && b.GetComponentInChildren<Text>()?.text == "Слот " + (i + 1));
                    button.onClick.Invoke();
                    Need(quickbar.Slots[i] == "flow_" + types[i], "Nested slot assignment lost " + types[i] + ": " + quickbar.Slots[i]);
                }
                await RoaStvorPopulationProbe.Wait(() => !(bool)typeof(RoaQuickbar).GetField("_saving", Private).GetValue(quickbar), "Slot save timed out");
                Need(!quickbar.CanvasStatus.Contains("не сохран"), "Slot persistence failed");
                Need((bool)typeof(RoaQuickbar).GetMethod("AnyPanelOpen", Private).Invoke(quickbar, null), "Open canvas Pipboy did not block world shortcuts");
                game.PipboyCanvas.Close();
                Need(quickbar.Activate(1) && inventory.IsArtifactAiming, "Equipped targeted skill could not enter aim mode");
                foreach (var screen in new[] { (1920, 1080, false), (844, 390, true) })
                {
                    await RoaStvorPopulationProbe.Capture(game, screen.Item1, screen.Item2, "aim-" + screen.Item1 + ".png", screen.Item3, Output, () =>
                    {
                        Button[] buttons = (Button[])typeof(RoaHudCanvas).GetField("_slotButtons", Private).GetValue(game.HudCanvas);
                        Vector2 point = RectTransformUtility.WorldToScreenPoint(buttons[0].GetComponentInParent<Canvas>().worldCamera,
                            ((RectTransform)buttons[0].transform).TransformPoint(((RectTransform)buttons[0].transform).rect.center));
                        Need(!inventory.TryArtifactAimAtScreen(point) && inventory.IsArtifactAiming && !inventory.ActionPending,
                            "A UI click consumed the targeted ability");
                    });
                }
                inventory.CancelArtifactAim();
                Need(quickbar.Activate(0), "Shield could not be activated from its assigned slot");
                await RoaStvorPopulationProbe.Wait(() => !inventory.ActionPending, "Shield acknowledgement missing");
                Need(quickbar.SlotCooldownSeconds(0) > 85f && !quickbar.IsSlotAvailable(0), "Successful ability did not start its instance cooldown");
                Need(quickbar.SlotCooldownSeconds(2) > 0f && !quickbar.IsSlotAvailable(2), "Shared cooldown missing on another artifact");
                Need(!quickbar.Activate(0) && quickbar.CanvasStatus.Contains("Восстановление"), "Repeated activation lost the cooldown reason");
                foreach (var screen in new[] { (1920, 1080, false), (844, 390, true) })
                    await RoaStvorPopulationProbe.Capture(game, screen.Item1, screen.Item2, "cooldown-" + screen.Item1 + ".png", screen.Item3, Output, () =>
                    {
                        Text[] labels = (Text[])typeof(RoaHudCanvas).GetField("_artifactCooldownLabels", Private).GetValue(game.HudCanvas);
                        Need(labels[0] != null && labels[0].text.Contains("с") && labels[0].gameObject.activeInHierarchy, "Visible action slot has no cooldown timer");
                        ((JArray)report["screens"]).Add(new JObject { ["width"] = screen.Item1, ["height"] = screen.Item2, ["cooldownLabel"] = labels[0].text, ["uiAimBlocked"] = true });
                    });
                await RoaStvorPopulationProbe.Wait(() => quickbar.IsSlotAvailable(2), "Shared cooldown never expired", 8);
                Need(quickbar.Activate(2), "A different ability did not become available after shared cooldown");
                await RoaStvorPopulationProbe.Wait(() => !inventory.ActionPending, "Memory acknowledgement missing");
                Need(quickbar.SlotCooldownSeconds(2) > 85f, "Second ability was not accepted");
                var unequip = await RoaStvorPopulationProbe.Ack(game, "artifactLoadoutAction", ("action", "unequip"), ("recordId", "flow_shell"));
                RoaStvorPopulationProbe.Ok(unequip, "Unequip shield"); game.Socket.ApplyGameplayAck(unequip);
                Need(!quickbar.IsSlotAvailable(0) && quickbar.Slots[0] == "flow_shell", "Unequip lost or left enabled the shortcut");
                var equip = await RoaStvorPopulationProbe.Ack(game, "artifactLoadoutAction", ("action", "equip"), ("recordId", "flow_shell"), ("slotIndex", 2));
                RoaStvorPopulationProbe.Ok(equip, "Reequip shield"); game.Socket.ApplyGameplayAck(equip);
                Need(quickbar.SlotCooldownSeconds(0) > 75f, "Reequip reset the instance cooldown");
                report["status"] = "PASS"; report["instanceAssignment"] = true; report["sharedCooldownExpires"] = true;
                report["reequipPreservesCooldown"] = true; report["realServerAbilities"] = new JArray("shell", "memory");
            }
            catch (Exception error) { report["status"] = "FAIL"; report["error"] = error.ToString(); Debug.LogException(error); }
            finally { File.WriteAllText(Output + (captureOnly ? "/mobile-timer.json" : targetedOnly ? "/targeted.json" : "/runtime.json"), report.ToString()); EditorApplication.ExitPlaymode(); }
        }
        static async Task CastSpring(RoaGameBootstrap game)
        {
            await RoaStvorPopulationProbe.Wait(() => game.Quickbar.IsSlotAvailable(1), "Spring is not ready", 42);
            for (int i = 0; i < 8; i++)
            {
                Need(game.Quickbar.Activate(1) && game.Inventory.IsArtifactAiming, "Spring did not enter aim mode");
                float angle = i * Mathf.PI / 4f;
                JObject self = game.Socket.Session.Self;
                float x = self.Value<float>("x") + Mathf.Cos(angle) * 1.5f;
                float z = self.Value<float>("z") + Mathf.Sin(angle) * 1.5f;
                Vector3 target = new Vector3(x, RealmOfAshes.World.RoaZoneReliefProjection.GroundHeightAt(x, z), z);
                Vector2 screen = Camera.main.WorldToScreenPoint(target);
                JObject receipt = null;
                Vector3 bodyAtAck = Vector3.zero;
                typeof(RoaInventory).GetField("_artifactAimCompleted", Private).SetValue(game.Inventory, (Action<JObject>)(ack =>
                {
                    receipt = ack; bodyAtAck = game.PlayerView.GetComponentInParent<RoaPlayerController>().transform.position;
                }));
                bool sent = game.Inventory.TryArtifactAimAtScreen(screen);
                if (sent)
                {
                    await RoaStvorPopulationProbe.Wait(() => receipt != null, "Targeted ability acknowledgement missing");
                    if (receipt.Value<bool?>("ok") == true)
                    {
                        JObject moved = (JObject)receipt["self"];
                        Need(Vector2.Distance(new Vector2(moved.Value<float>("x"), moved.Value<float>("z")), new Vector2(x, z)) < .12f,
                            "Ground aiming selected another X/Z point: expected " + x + "," + z + " received " + moved["x"] + "," + moved["z"]);
                        await Task.Delay(250);
                        Vector3 body = game.PlayerView.GetComponentInParent<RoaPlayerController>().transform.position;
                        File.WriteAllText(Output + "/last-movement.json", new JObject { ["expectedX"] = x, ["expectedZ"] = z,
                            ["atAckX"] = bodyAtAck.x, ["atAckZ"] = bodyAtAck.z, ["after250msX"] = body.x, ["after250msZ"] = body.z }.ToString());
                        Need(Vector2.Distance(new Vector2(bodyAtAck.x, bodyAtAck.z), new Vector2(x, z)) < .15f,
                            "Artifact movement did not move the Unity controller: expected " + x + "," + z + " received " + bodyAtAck.x + "," + bodyAtAck.z);
                        return;
                    }
                }
                game.Inventory.CancelArtifactAim(false);
                await Task.Delay(60);
            }
            throw new InvalidOperationException("No nearby ground target was accepted: " + game.Inventory.ActionStatus);
        }
        static List<RoaItemPopups.Option> Menu(RoaGameBootstrap game, string type)
        {
            string item = game.Inventory.ArtifactRecord("flow_" + type).Value<string>("itemId");
            return (List<RoaItemPopups.Option>)typeof(RoaPipboyCanvas).GetMethod("BuildArtifactContextPage", Private)
                .Invoke(game.PipboyCanvas, new object[] { item, 0 });
        }
        static void Need(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
    }
}
#endif
