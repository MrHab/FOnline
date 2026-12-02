#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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
    [InitializeOnLoad]
    public static class RoaPipboyPointerProbe
    {
        const string Output = "D:/FOnline-work-runtime/pipboy-pointer";
        static readonly string[] Keys = { "ROA_UNITY_AUTOMATION", "ROA_UNITY_BASE_URL", "ROA_UNITY_LOGIN", "ROA_UNITY_PASSWORD" };
        static string[] oldEnvironment;
        static bool running, oldOptions;
        static EnterPlayModeOptions oldMode;
        static SceneAsset oldStart;
        static RoaPipboyPointerProbe() { EditorApplication.update += Poll; }
        static void Poll()
        {
            string request = Application.dataPath + "/../Library/PipboyPointer.request";
            if (running || EditorApplication.isCompiling || EditorApplication.isUpdating || !File.Exists(request)) return;
            File.Delete(request);
            try { Run(); }
            catch (Exception error) { Directory.CreateDirectory(Output); File.WriteAllText(Output + "/request-error.txt", error.ToString()); Debug.LogException(error); }
        }
        [MenuItem("Realm of Ashes/Checks/Pipboy pointer containment (Play Mode)")]
        public static void Run()
        {
            Need(!EditorApplication.isPlayingOrWillChangePlaymode, "Exit Play before pointer probe");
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
                await RoaStvorPopulationProbe.Wait(() => RoaGameBootstrap.Active?.InGame == true && !RoaGameBootstrap.Active.LoadingVisible, "Pointer fixture entry timed out", 150);
                var game = RoaGameBootstrap.Active; game.WorldOverview?.StopAllCoroutines();
                foreach (var screen in new[] { (1920, 1080, false), (844, 390, true) })
                {
                    game.PipboyCanvas.Open(RoaPipboyCanvas.Page.Items);
                    await Task.Delay(150);
                    await RoaStvorPopulationProbe.Capture(game, screen.Item1, screen.Item2, "pipboy-" + screen.Item1 + "x" + screen.Item2 + ".png", screen.Item3, Output,
                        () => ((JArray)report["screens"]).Add(Audit(game.PipboyCanvas)));
                }
                report["status"] = "PASS";
            }
            catch (Exception error) { report["status"] = "FAIL"; report["error"] = error.ToString(); Debug.LogException(error); }
            finally { File.WriteAllText(Output + "/runtime.json", report.ToString()); EditorApplication.ExitPlaymode(); }
        }
        static JObject Audit(RoaPipboyCanvas pipboy)
        {
            Canvas.ForceUpdateCanvases();
            var canvas = pipboy.transform.Find("PipboyCanvas").GetComponent<Canvas>();
            canvas.worldCamera.Render();
            var frame = (RectTransform)canvas.transform.Find("PipboyWindow/Frame");
            Vector2 Point(RectTransform rect, Vector2 uv) => RectTransformUtility.WorldToScreenPoint(canvas.worldCamera,
                rect.TransformPoint(new Vector3(Mathf.Lerp(rect.rect.xMin, rect.rect.xMax, uv.x), Mathf.Lerp(rect.rect.yMin, rect.rect.yMax, uv.y), 0)));
            int inside = 0;
            foreach (float x in new[] { .03f, .35f, .65f, .97f }) foreach (float y in new[] { .03f, .3f, .65f, .97f })
            {
                Vector2 point = Point(frame, new Vector2(x, y));
                GameObject hit = Hit(point);
                if (hit == null || !hit.transform.IsChildOf(frame)) continue;
                GameObject handler = ExecuteEvents.GetEventHandler<IPointerClickHandler>(hit);
                // Do not invoke gameplay item actions while sampling blank panel regions.
                if (handler != null && handler.transform.IsChildOf(frame)) continue;
                Click(point); inside++;
                Need(pipboy.IsOpen, "An interior panel click closed Pipboy");
            }
            Need(inside >= 4, "Too few panel regions received real pointer hits");
            int tabs = 0;
            foreach (Button tab in frame.Find("Screen/Tabs").GetComponentsInChildren<Button>(true))
            {
                string name = tab.name.Substring(4);
                Click(Point((RectTransform)tab.transform, new Vector2(.5f, .5f)));
                Need(pipboy.IsOpen && pipboy.ActivePage.ToString() == name, "Tab click closed Pipboy or selected wrong page: " + name);
                Click(Point((RectTransform)tab.transform, new Vector2(.5f, .5f)));
                Need(pipboy.IsOpen, "Clicking active tab closed Pipboy"); tabs++;
            }
            Need(tabs == 9, "Missing real Pipboy tabs");
            var close = (RectTransform)frame.Find("Screen/TitleRow/Close");
            Click(Point(close, new Vector2(.5f, .5f))); Need(!pipboy.IsOpen, "Close button stopped closing Pipboy");
            pipboy.Open(RoaPipboyCanvas.Page.Items); Canvas.ForceUpdateCanvases(); canvas.worldCamera.Render();
            var root = (RectTransform)canvas.transform.Find("PipboyWindow");
            Vector2 outside = Point(root, new Vector2(.001f, .5f));
            Need(!RectTransformUtility.RectangleContainsScreenPoint(frame, outside, canvas.worldCamera), "Outside click was inside the frame");
            Click(outside); Need(!pipboy.IsOpen, "Backdrop stopped closing Pipboy");
            pipboy.Open(RoaPipboyCanvas.Page.Items); Canvas.ForceUpdateCanvases();
            return new JObject { ["insidePanelClicks"] = inside, ["tabClicks"] = tabs * 2, ["closeButton"] = true, ["outsideClick"] = true };
        }
        static GameObject Hit(Vector2 point)
        {
            var hits = new List<RaycastResult>(); EventSystem.current.RaycastAll(new PointerEventData(EventSystem.current) { position = point }, hits);
            return hits.Count > 0 ? hits[0].gameObject : null;
        }
        static void Click(Vector2 point)
        {
            GameObject hit = Hit(point); Need(hit != null, "Pointer did not hit UI");
            var data = new PointerEventData(EventSystem.current) { position = point, button = PointerEventData.InputButton.Left, eligibleForClick = true };
            var down = ExecuteEvents.ExecuteHierarchy(hit, data, ExecuteEvents.pointerDownHandler);
            var click = ExecuteEvents.GetEventHandler<IPointerClickHandler>(hit);
            if (down != null) ExecuteEvents.Execute(down, data, ExecuteEvents.pointerUpHandler);
            if (click != null) ExecuteEvents.Execute(click, data, ExecuteEvents.pointerClickHandler);
        }
        static void Need(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
    }
}
#endif
