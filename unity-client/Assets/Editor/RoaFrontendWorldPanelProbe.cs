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
    public static class RoaFrontendWorldPanelProbe
    {
        const string Output = "D:/FOnline-work-runtime/frontend-world-panel";
        static bool running, oldOptions, tailOnly;
        static EnterPlayModeOptions oldMode;
        static SceneAsset oldStart;
        static string oldAutomation;
        static JObject report;
        static RoaFrontendWorldPanelProbe() { EditorApplication.update += Poll; }
        static void Poll()
        {
            string request = Path.GetFullPath(Application.dataPath + "/../Library/FrontendWorldPanel.request");
            if (running || EditorApplication.isCompiling || EditorApplication.isUpdating || !File.Exists(request)) return;
            string action = File.ReadAllText(request).Trim(); File.Delete(request);
            try
            {
                if (action == "build") RoaFrontendSceneBuilder.Build();
                else if (action == "probe" || action == "probe-tail") { tailOnly = action == "probe-tail"; Run(); }
                else throw new InvalidOperationException("Unknown frontend action");
            }
            catch (Exception error) { Directory.CreateDirectory(Output); File.WriteAllText(Output + "/request-error.txt", error.ToString()); Debug.LogException(error); }
        }
        [MenuItem("Realm of Ashes/Frontend/Check physical account terminal")]
        public static void Run()
        {
            Need(!EditorApplication.isPlayingOrWillChangePlaymode, "Stop Play before the frontend probe");
            oldOptions = EditorSettings.enterPlayModeOptionsEnabled; oldMode = EditorSettings.enterPlayModeOptions;
            oldStart = EditorSceneManager.playModeStartScene;
            oldAutomation = Environment.GetEnvironmentVariable("ROA_UNITY_AUTOMATION");
            Environment.SetEnvironmentVariable("ROA_UNITY_AUTOMATION", "0");
            EditorSettings.enterPlayModeOptionsEnabled = true;
            EditorSettings.enterPlayModeOptions = EnterPlayModeOptions.DisableDomainReload;
            EditorSceneManager.playModeStartScene = AssetDatabase.LoadAssetAtPath<SceneAsset>("Assets/Scenes/Wasteland.unity");
            Directory.CreateDirectory(Output);
            report = new JObject { ["status"] = "RUNNING", ["screens"] = new JArray() };
            running = true; EditorApplication.playModeStateChanged += Changed;
            EditorApplication.EnterPlaymode();
        }
        static async void Changed(PlayModeStateChange state)
        {
            if (state == PlayModeStateChange.EnteredEditMode)
            {
                EditorSettings.enterPlayModeOptionsEnabled = oldOptions; EditorSettings.enterPlayModeOptions = oldMode;
                EditorSceneManager.playModeStartScene = oldStart;
                Environment.SetEnvironmentVariable("ROA_UNITY_AUTOMATION", oldAutomation);
                running = false; EditorApplication.playModeStateChanged -= Changed; return;
            }
            if (state != PlayModeStateChange.EnteredPlayMode) return;
            try { await Audit(); report["status"] = "PASS"; }
            catch (Exception error) { report["status"] = "FAIL"; report["error"] = error.ToString(); Debug.LogException(error); }
            finally
            {
                File.WriteAllText(Output + (tailOnly ? "/tail-report.json" : "/runtime-report.json"), report.ToString());
                EditorApplication.ExitPlaymode();
            }
        }
        static async Task Audit()
        {
            await Wait(() => RoaGameBootstrap.Active != null, 45);
            var game = RoaGameBootstrap.Active; game.WorldOverview?.StopAllCoroutines();
            Need(!game.InGame && game.AuthStep == "login", "Unexpected automatic admission");
            var auth = game.GetComponent<RoaAuthCanvas>();
            await Wait(() => auth != null && auth.Presentation != null && auth.Presentation.Ready, 60);
            auth.ServerFieldOverride = false;
            if (!tailOnly) foreach (var screen in new[] { (1920, 1080, false), (1024, 768, false), (844, 390, true) })
            {
                await Capture(auth, screen.Item1, screen.Item2, screen.Item3, "login");
                var canvas = auth.transform.Find("AuthCanvas").GetComponent<Canvas>();
                var login = canvas.GetComponentsInChildren<InputField>().Single(f => f.name == "Input-login");
                var password = canvas.GetComponentsInChildren<InputField>().Single(f => f.name == "Input-password");
                login.text = "terminal-input-check"; password.text = "masked-check";
                Need(game.AuthLogin == login.text && game.AuthPassword == password.text
                    && password.contentType == InputField.ContentType.Password, "Input binding or password masking failed");
                login.text = ""; password.text = "";
                game.AuthShowPanel("register"); await Task.Delay(250);
                await Capture(auth, screen.Item1, screen.Item2, screen.Item3, "register");
                game.AuthShowPanel("reset"); await Task.Delay(250);
                await Capture(auth, screen.Item1, screen.Item2, screen.Item3, "reset");
                game.AuthShowPanel("resetConfirm"); await Task.Delay(250);
                await Capture(auth, screen.Item1, screen.Item2, screen.Item3, "resetConfirm");
                game.AuthShowPanel("login"); await Task.Delay(250);
            }
            JObject fixture = JObject.Parse(File.ReadAllText(Application.dataPath + "/../Library/GameEntryProbe/server.json"));
            game.AuthServerUrl = fixture.Value<string>("baseUrl");
            game.AuthLogin = fixture.Value<string>("login"); game.AuthPassword = fixture.Value<string>("password");
            game.AuthSubmitLogin();
            await Wait(() => game.AuthStep == "select" || game.AuthFailed, 60);
            Need(game.AuthStep == "select" && !game.AuthFailed && !game.InGame, "Fixture login failed or admitted before explicit Play");
            await Wait(() => auth.Presentation.Ready && auth.Presentation.PreviewView != null && !auth.Presentation.LoadingPreview, 90);
            foreach (var screen in new[] { (1920, 1080, false), (1024, 768, false), (844, 390, true) })
                await Capture(auth, screen.Item1, screen.Item2, screen.Item3, "select");
            var animation = auth.Presentation.PreviewView.GetComponentInChildren<Animation>();
            Need(animation != null && animation.IsPlaying("idle"), "Selected character is not animated");
            game.AuthOpenCreator(); await Task.Delay(500);
            foreach (var screen in new[] { (1920, 1080, false), (1024, 768, false), (844, 390, true) })
                await Capture(auth, screen.Item1, screen.Item2, screen.Item3, "creator");
            Need(!game.InGame && (game.Loader == null || game.Loader.Current == null), "Selection joined the world");
            report["realLogin"] = true; report["selectionStayedLocal"] = true;
        }
        static async Task Capture(RoaAuthCanvas auth, int width, int height, bool touch, string step)
        {
            auth.TouchLayoutOverride = touch;
            Camera camera = auth.Presentation.Camera;
            var target = new RenderTexture(width, height, 24, RenderTextureFormat.ARGB32);
            var previous = camera.targetTexture; float aspect = camera.aspect;
            try
            {
                target.Create(); camera.targetTexture = target; camera.aspect = width / (float)height;
                await Task.Delay(350); Canvas.ForceUpdateCanvases(); camera.Render();
                var canvas = auth.transform.Find("AuthCanvas").GetComponent<Canvas>();
                Need(canvas.renderMode == RenderMode.WorldSpace && canvas.worldCamera == camera, "Form is not a world-space screen");
                Need(Vector3.Distance(canvas.transform.position, auth.Presentation.PanelAnchor.position) < .001f, "Form detached from terminal");
                var canvasRect = (RectTransform)canvas.transform;
                var corners = new Vector3[4]; canvasRect.GetWorldCorners(corners);
                foreach (var corner in corners)
                {
                    var point = camera.WorldToViewportPoint(corner);
                    Need(point.z > 0 && point.x >= 0 && point.x <= 1 && point.y >= 0 && point.y <= 1, "Terminal clipped by viewport");
                }
                JObject portrait = null;
                if (step == "select")
                {
                    Rect body = ProjectBody(auth.Presentation.PreviewView, camera);
                    float panelLeft = corners.Min(p => camera.WorldToScreenPoint(p).x);
                    Need(body.xMin >= 0 && body.yMin >= 0 && body.xMax < panelLeft && body.yMax <= height,
                        "Selected character is clipped or obscured by the terminal: " + body);
                    portrait = new JObject { ["x"] = body.x, ["y"] = body.y, ["width"] = body.width,
                        ["height"] = body.height, ["clearanceToTerminalPx"] = panelLeft - body.xMax };
                }
                var controls = new JArray();
                foreach (var control in canvas.GetComponentsInChildren<Selectable>())
                {
                    RectTransform rect = (RectTransform)control.transform; rect.GetWorldCorners(corners);
                    var points = corners.Select(p => camera.WorldToScreenPoint(p)).ToArray();
                    float w = points.Max(p => p.x) - points.Min(p => p.x), h = points.Max(p => p.y) - points.Min(p => p.y);
                    if (touch) Need(w >= 43.5f && h >= 43.5f, "Touch target too small: " + control.name + " " + w + "x" + h);
                    controls.Add(new JObject { ["name"] = control.name, ["width"] = w, ["height"] = h });
                }
                // Exercise the actual world-camera GraphicRaycaster at a visible field/button.
                bool pointerHit = canvas.GetComponentsInChildren<Selectable>().Any(control => Hit(canvas, control, camera));
                camera.Render(); var active = RenderTexture.active; RenderTexture.active = target;
                var png = new Texture2D(width, height, TextureFormat.RGB24, false);
                png.ReadPixels(new Rect(0, 0, width, height), 0, 0); png.Apply(); RenderTexture.active = active;
                string file = step + "-" + width + "x" + height + ".png";
                File.WriteAllBytes(Output + "/" + file, png.EncodeToPNG()); UnityEngine.Object.Destroy(png);
                Need(pointerHit, "World-screen pointer missed visible controls: " + step + ", count=" + controls.Count);
                var firstView = new JArray();
                if (step == "login" || step == "select")
                {
                    string[] names = step == "login" ? new[] { "Input-login", "Input-password", "SubmitLogin" } : new[] { "Play" };
                    var available = canvas.GetComponentsInChildren<Selectable>();
                    foreach (string name in names)
                    {
                        Selectable control = available.FirstOrDefault(c => c.name == name);
                        Need(control != null && control.IsInteractable(), "Missing initial action: " + name);
                        foreach (float y in new[] { .12f, .5f, .88f })
                            Need(Hit(canvas, control, camera, y), name + " is covered or requires an initial scroll at " + width + "x" + height);
                        firstView.Add(name);
                    }
                }
                if (touch && step != "creator")
                {
                    var scroll = canvas.GetComponentsInChildren<ScrollRect>().First();
                    if (scroll.content.rect.height > ((RectTransform)scroll.transform).rect.height)
                    {
                        var hint = canvas.GetComponentsInChildren<Text>().Single(t => t.name == "ScrollHint");
                        Need(hint.gameObject.activeInHierarchy, "Overflow has no discoverable scroll hint");
                        // Exercise the ScrollRect's real wheel/drag handler, not content teleportation.
                        var pointer = new PointerEventData(EventSystem.current) { scrollDelta = new Vector2(0f, -100f) };
                        ExecuteEvents.Execute(scroll.gameObject, pointer, ExecuteEvents.scrollHandler);
                        await Task.Delay(200); Canvas.ForceUpdateCanvases();
                        Button end = canvas.GetComponentsInChildren<Button>().Last();
                        Need(Hit(canvas, end, camera), "Bottom action remains unreachable after scrolling: " + end.name);
                        camera.Render(); active = RenderTexture.active; RenderTexture.active = target;
                        png = new Texture2D(width, height, TextureFormat.RGB24, false);
                        png.ReadPixels(new Rect(0, 0, width, height), 0, 0); png.Apply(); RenderTexture.active = active;
                        File.WriteAllBytes(Output + "/" + step + "-scrolled-" + width + "x" + height + ".png", png.EncodeToPNG()); UnityEngine.Object.Destroy(png);
                        ExecuteEvents.Execute(scroll.gameObject, new PointerEventData(EventSystem.current) { scrollDelta = new Vector2(0f, 100f) }, ExecuteEvents.scrollHandler);
                    }
                }
                var sample = new JObject { ["file"] = file, ["worldSpace"] = true, ["raycast"] = true, ["controls"] = controls, ["initialActions"] = firstView };
                if (portrait != null) sample["selectedBody"] = portrait;
                ((JArray)report["screens"]).Add(sample);
            }
            finally { camera.targetTexture = previous; camera.aspect = aspect; target.Release(); UnityEngine.Object.Destroy(target); }
        }
        // Use the current pose, since the bounds for an entire animation can extend
        // past the visible silhouette even while the character is standing still.
        static Rect ProjectBody(RoaCharacterView view, Camera camera)
        {
            Need(view != null && view.Ready, "Selected character is still loading");
            var low = new Vector2(float.PositiveInfinity, float.PositiveInfinity);
            var high = new Vector2(float.NegativeInfinity, float.NegativeInfinity);
            var vertices = new List<Vector3>();
            var pose = new Mesh();
            try
            {
                foreach (var skin in view.GetComponentsInChildren<SkinnedMeshRenderer>())
                {
                    if (!skin.enabled || skin.forceRenderingOff || skin.sharedMesh == null) continue;
                    skin.BakeMesh(pose);
                    pose.GetVertices(vertices);
                    foreach (Vector3 vertex in vertices)
                    {
                        Vector3 p = camera.WorldToScreenPoint(skin.transform.TransformPoint(vertex));
                        Need(p.z > 0f, "Character vertex behind the presentation camera");
                        low = Vector2.Min(low, p);
                        high = Vector2.Max(high, p);
                    }
                }
            }
            finally { UnityEngine.Object.Destroy(pose); }
            Need(high.x > low.x && high.y > low.y, "No visible skinned body");
            return Rect.MinMaxRect(low.x, low.y, high.x, high.y);
        }

        static bool Hit(Canvas canvas, Selectable control, Camera camera, float normalizedY = .5f)
        {
            Rect rect = ((RectTransform)control.transform).rect;
            Vector2 point = new Vector2(rect.center.x, Mathf.Lerp(rect.yMin, rect.yMax, normalizedY));
            Vector3 center = camera.WorldToScreenPoint(control.transform.TransformPoint(point));
            var hits = new List<RaycastResult>();
            canvas.GetComponent<GraphicRaycaster>().Raycast(new PointerEventData(EventSystem.current) { position = center }, hits);
            return hits.Count > 0 && hits[0].gameObject.GetComponentInParent<Selectable>() == control;
        }
        static async Task Wait(Func<bool> condition, float seconds)
        {
            float end = Time.realtimeSinceStartup + seconds;
            while (!condition()) { Need(EditorApplication.isPlaying && Time.realtimeSinceStartup < end, "Frontend operation timed out"); await Task.Delay(50); }
        }
        static void Need(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
    }
}
