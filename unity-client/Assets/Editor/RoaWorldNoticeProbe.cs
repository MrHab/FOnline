#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    public static class RoaWorldNoticeProbe
    {
        private const string Gates = "Вы в зоне мира. Золотая полоса по краю ведёт в соседнюю зону: пересеките её где угодно — и вы на той же линии в соседней зоне. В город ведёт светящийся портал у края. У полосы и портала видно, куда они ведут и насколько там опасно.";
        private const string Map = "Карта мира — кнопка у миникарты: зоны, их цвета, места и где вы стоите.";
        private const string Weather = "Надвигается гроза. Найдите укрытие: сильный дождь снижает видимость.";
        private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        [MenuItem("Realm of Ashes/Probe/World notices")]
        public static void Run()
        {
            if (RoaGameBootstrap.Active != null || RoaChatCanvas.Active != null)
                throw new InvalidOperationException("Run in an empty Editor, not over a live session.");
            string folder = Environment.GetEnvironmentVariable("ROA_WORLD_NOTICE_REPORT_DIR");
            if (string.IsNullOrWhiteSpace(folder)) folder = "Logs/CisternPrewarm/world-notice-" + Guid.NewGuid().ToString("N");
            Directory.CreateDirectory(folder);
            var report = new JObject { ["schema"] = "roa.worldNoticeCanvasProbe.v1", ["status"] = "RUNNING", ["cases"] = new JArray() };
            var errors = new List<string>();
            Application.LogCallback captureError = (message, stack, type) =>
            {
                if (type == LogType.Error || type == LogType.Exception || type == LogType.Assert)
                    errors.Add(message);
            };
            Application.logMessageReceived += captureError;
            try
            {
                RunSize(folder, false, (JArray)report["cases"]);
                RunSize(folder, true, (JArray)report["cases"]);
                Need(errors.Count == 0, "Unity errors during UI probe: " + string.Join(" | ", errors.Take(3)));
                report["status"] = "PASS_NATIVE_CANVAS_BEHAVIOR_REQUIRES_VISUAL_REVIEW";
            }
            catch (Exception error) { report["status"] = "FAIL"; report["error"] = error.ToString(); throw; }
            finally
            {
                Application.logMessageReceived -= captureError;
                report["unityErrorsDuringProbe"] = new JArray(errors);
                File.WriteAllText(Path.Combine(folder, "report.json"), report.ToString());
            }
        }
        private static object Call(object target, string method, params object[] args)
        {
            MethodInfo info = target.GetType().GetMethod(method, Private);
            if (info == null) throw new MissingMethodException(target.GetType().Name, method);
            return info.Invoke(target, args);
        }
        private static T Field<T>(object target, string name) => (T)target.GetType().GetField(name, Private).GetValue(target);
        private static void Need(bool ok, string message) { if (!ok) throw new InvalidOperationException(message); }
        private static void RunSize(string folder, bool mobile, JArray cases)
        {
            GameObject host = null, cameraRoot = null;
            RenderTexture target = null;
            RenderTexture previous = RenderTexture.active;
            int width = mobile ? 896 : 1280, height = mobile ? 414 : 720;
            string prefix = mobile ? "mobile" : "desktop";
            var nameplateCases = new JArray();
            try
            {
                host = new GameObject("WorldNoticeProbe");
                var chat = host.AddComponent<RoaChatCanvas>(); Call(chat, "Awake");
                var hud = host.AddComponent<RoaHudCanvas>(); hud.Configure(null, null, null, null, null);
                var shift = host.AddComponent<RoaKromkaShiftAndDetector>(); Call(shift, "BuildUi");
                var activity = host.AddComponent<RoaWorldActivityCanvas>(); Call(activity, "EnsureBuilt");
                Field<GameObject>(activity, "_root").SetActive(false);
                var feedback = host.AddComponent<RoaCombatFeedbackCanvas>();
                var combat = host.AddComponent<RoaCombat>(); combat.CanvasDriven = true; combat.FeedbackCanvas = feedback;
                cameraRoot = new GameObject("WorldNoticeCamera", typeof(Camera));
                Camera camera = cameraRoot.GetComponent<Camera>(); camera.enabled = false;
                camera.clearFlags = CameraClearFlags.SolidColor; camera.backgroundColor = new Color(.17f, .18f, .16f);
                camera.nearClipPlane = .01f;
                target = new RenderTexture(width, height, 24, RenderTextureFormat.ARGB32); target.Create(); camera.targetTexture = target;
                feedback.Configure(camera);
                foreach (Canvas canvas in host.GetComponentsInChildren<Canvas>(true))
                {
                    canvas.renderMode = RenderMode.ScreenSpaceCamera; canvas.worldCamera = camera; canvas.planeDistance = 1f;
                    var scaler = canvas.GetComponent<CanvasScaler>();
                    if (scaler != null)
                    {
                        // Shift owns its 1600x900 scale; preserve its actual banner geometry.
                        if (canvas != Field<Canvas>(shift, "_canvas")) RoaUiScale.Apply(scaler, mobile);
                        // Canvas.ForceUpdateCanvases below invokes the real preWillRender scaling callback.
                    }
                }
                Call(shift, "ApplyShift", new JObject { ["phase"] = "calm", ["fieldsExcited"] = true,
                    ["fieldsExcitedSeconds"] = 240, ["fieldsChanceMultiplier"] = 1.5f }, null);
                Need(shift.WarningText == RoaKromkaShiftAndDetector.ShiftLine(new JObject {
                    ["phase"] = "calm", ["fieldsExcited"] = true, ["fieldsExcitedSeconds"] = 240,
                    ["fieldsChanceMultiplier"] = 1.5f }), "actual excited-fields banner was not applied");
                // Actual existing HUD panels, not simulated obstacle rectangles.
                foreach (string panel in new[] { "_connectionPanel", "_consolePanel", "_compactConsolePanel", "_interactionPrompt", "_logPanel", "_systemPanel" })
                    Field<GameObject>(hud, panel)?.SetActive(false);
                Field<GameObject>(hud, "_pvpPanel").SetActive(true);
                Field<GameObject>(hud, "_exitBanner").SetActive(true);
                Field<Text>(hud, "_exitBannerTitle").text = "Граница локации";
                Field<Text>(hud, "_exitBannerDetail").text = "Створ → соседняя зона";
                Field<GameObject>(hud, "_economyRoot").SetActive(true);
                Canvas.ForceUpdateCanvases();
                Call(combat, "HandleDangerCellNotice", new JObject { ["text"] = Gates, ["hint"] = "zoneGates" });
                Call(combat, "HandleDangerCellNotice", new JObject { ["text"] = Map, ["hint"] = "worldMap" });
                combat.AnnounceWorld(Weather, Color.cyan);
                var history = Field<IList>(chat, "_history");
                Need(history.Count == 3 && ((JObject)history[0])["text"].ToString() == Gates
                    && ((JObject)history[1])["text"].ToString() == Map && ((JObject)history[2])["text"].ToString() == Weather,
                    "full unchanged notices were not each retained in chat");
                Need(feedback.NoticeCount == 3 && feedback.ActiveFloatingCount == 0, "notices still enter damage float pool");
                float now = 100f;
                Call(feedback, "RefreshNotices", now, true); Canvas.ForceUpdateCanvases();
                var panelRect = Field<RectTransform>(feedback, "_noticeRect");
                var label = Field<Text>(feedback, "_noticeLabel");
                Need(label.horizontalOverflow == HorizontalWrapMode.Wrap && label.verticalOverflow == VerticalWrapMode.Truncate
                    && !label.supportRichText && feedback.InputTransparent, "notice overflow or input capture remains");
                float effectiveFontPixels = label.fontSize * Field<Canvas>(feedback, "_canvas").scaleFactor;
                Need(effectiveFontPixels >= 14f, "notice text is smaller than the desktop reading baseline");
                var assembled = new System.Text.StringBuilder();
                int pages = 0;
                while (feedback.NoticeCount == 3)
                {
                    Call(feedback, "RefreshNotices", now, true); Canvas.ForceUpdateCanvases();
                    Need(panelRect.gameObject.activeSelf && label.text.Length > 0, "queued notice not visible");
                    Need(label.preferredHeight <= label.rectTransform.rect.height + 1f, "notice glyphs clip vertically");
                    Rect screen = ScreenBounds(panelRect, camera);
                    Need(screen.xMin >= -.5f && screen.yMin >= -.5f && screen.xMax <= width + .5f && screen.yMax <= height + .5f,
                        "notice extends outside actual capture Canvas");
                    CheckObstacles(screen, hud, shift, activity);
                    using (RoaWorldNoticeNameplateGeometryProbe.Attach(host, camera, width, height, mobile,
                        hud, shift, activity, feedback, nameplateCases, pages))
                        Capture(camera, target, Path.Combine(folder, prefix + "-hint-page-" + pages + ".png"));
                    assembled.Append(label.text); pages++;
                    Need(pages <= 12, "pagination failed to advance");
                    float life = Field<float>(feedback, "_noticeLifetime");
                    Need(life >= 6f && life <= 18f, "notice reading time outside bound");
                    // Hidden by a full-screen game window: no lifetime consumption.
                    string visiblePage = label.text;
                    Call(feedback, "RefreshNotices", now + 40f, false);
                    Call(feedback, "RefreshNotices", now + 80f, true);
                    Need(label.text == visiblePage && panelRect.gameObject.activeSelf, "hidden notice expired instead of pausing");
                    now += 80f + life + .01f;
                    Call(feedback, "RefreshNotices", now, true); now += .01f;
                }
                Need(assembled.ToString() == Gates, "word pagination lost or duplicated full hint characters");
                Call(feedback, "RefreshNotices", now, true); Canvas.ForceUpdateCanvases();
                Need(label.text == Map && feedback.NoticeCount == 2, "second hint lost or overlapped first");
                Capture(camera, target, Path.Combine(folder, prefix + "-second-hint.png"));
                // Exercise actual activity intro and result panels independently; no invented bounds.
                foreach (string activityPanel in new[] { "_introRoot", "_resultRoot" })
                {
                    GameObject activePanel = Field<GameObject>(activity, activityPanel);
                    activePanel.SetActive(true);
                    Field<Text>(activity, activityPanel == "_introRoot" ? "_introTitle" : "_resultTitle").text = "Активность пустоши";
                    Canvas.ForceUpdateCanvases();
                    Call(feedback, "RefreshNotices", now, true); Canvas.ForceUpdateCanvases();
                    Need(panelRect.gameObject.activeSelf, "activity panel left no usable notice space");
                    CheckObstacles(ScreenBounds(panelRect, camera), hud, shift, activity);
                    Capture(camera, target, Path.Combine(folder, prefix + activityPanel + ".png"));
                    activePanel.SetActive(false);
                }
                Canvas.ForceUpdateCanvases();
                Call(feedback, "RefreshNotices", now, true);
                now += Field<float>(feedback, "_noticeLifetime") + .01f;
                Call(feedback, "RefreshNotices", now, true); Call(feedback, "RefreshNotices", now + .01f, true);
                Need(label.text == Weather && feedback.NoticeCount == 1, "weather source bypassed queue");
                Capture(camera, target, Path.Combine(folder, prefix + "-weather.png"));
                Call(combat, "Float", "КРИТ 42", Vector3.zero, Color.yellow);
                Need(feedback.ActiveFloatingCount == 1 && feedback.NoticeCount == 1, "short combat feedback changed route");
                feedback.Clear();
                for (int i = 0; i < 20; i++) feedback.ShowNotice("Сообщение " + i, Color.white);
                Need(feedback.NoticeCount == 12, "notice backlog is unbounded");
                Call(feedback, "RefreshNotices", now, true);
                Call(feedback, "RefreshNotices", now + 1f, true);
                float elapsed = Field<float>(feedback, "_noticeElapsed");
                feedback.ShowNotice("Сообщение 0", Color.white);
                Need(feedback.NoticeCount == 12 && Field<float>(feedback, "_noticeElapsed") == elapsed,
                    "duplicate notice reset or enlarged queue");
                var queued = Field<IList>(feedback, "_notices");
                Need((string)queued[0].GetType().GetField("Text").GetValue(queued[0]) == "Сообщение 0"
                    && (string)queued[1].GetType().GetField("Text").GetValue(queued[1]) == "Сообщение 9"
                    && (string)queued[11].GetType().GetField("Text").GetValue(queued[11]) == "Сообщение 19",
                    "overflow did not retain current and newest waiting notices");
                // Invoke the real disable callback: Edit-mode probes do not assume Play lifecycle dispatch.
                Call(feedback, "OnDisable");
                Need(feedback.NoticeCount == 0 && !panelRect.gameObject.activeSelf, "disable left notices visible");
                feedback.Clear(); Need(feedback.NoticeCount == 0 && feedback.ActiveFloatingCount == 0, "cleanup left notices/floats");
                cases.Add(new JObject { ["viewport"] = prefix, ["width"] = width, ["height"] = height, ["firstHintPages"] = pages, ["nameplateGeometry"] = nameplateCases, ["effectiveFontPixels"] = effectiveFontPixels,
                    ["realCanvas"] = true, ["fullChatRetained"] = true, ["noCollectedPanelOverlap"] = true, ["actualExcitedFieldsBanner"] = true, ["activityIntroAndResult"] = true, ["inputTransparent"] = true,
                    ["hiddenClockPaused"] = true, ["boundedQueue"] = true, ["shortCombatFloatRetained"] = true });
            }
            finally
            {
                RenderTexture.active = previous;
                if (host != null) Object.DestroyImmediate(host);
                if (cameraRoot != null) Object.DestroyImmediate(cameraRoot);
                if (target != null) { target.Release(); Object.DestroyImmediate(target); }
            }
        }
        private static void CheckObstacles(Rect screen, RoaHudCanvas hud,
            RoaKromkaShiftAndDetector shift, RoaWorldActivityCanvas activity)
        {
            var occupied = new List<Rect>();
            hud.CollectOccupiedScreenRects(occupied);
            Need(shift.CollectOccupiedScreenRects(occupied) == 1, "real shift banner missing from obstacles");
            activity.CollectOccupiedScreenRects(occupied);
            foreach (Rect r in occupied)
            {
                Rect bounds = new Rect(r.xMin, Screen.height - r.yMax, r.width, r.height);
                Need(!screen.Overlaps(bounds), "notice overlaps an actual HUD/shift/activity panel");
            }
        }
        private static Rect ScreenBounds(RectTransform rect, Camera camera)
        {
            var corners = new Vector3[4]; rect.GetWorldCorners(corners);
            Vector2 min = RectTransformUtility.WorldToScreenPoint(camera, corners[0]);
            Vector2 max = RectTransformUtility.WorldToScreenPoint(camera, corners[2]);
            return Rect.MinMaxRect(min.x, min.y, max.x, max.y);
        }
        private static void Capture(Camera camera, RenderTexture target, string path)
        {
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
                throw new InvalidOperationException("Native visual probe requires real graphics; do not use -nographics.");
            Texture2D image = null; RenderTexture previous = RenderTexture.active;
            try
            {
                if (GraphicsSettings.currentRenderPipeline != null)
                    RenderPipeline.SubmitRenderRequest(camera, new RenderPipeline.StandardRequest { destination = target });
                else camera.Render();
                RenderTexture.active = target;
                image = new Texture2D(target.width, target.height, TextureFormat.RGBA32, false);
                image.ReadPixels(new Rect(0, 0, target.width, target.height), 0, 0); image.Apply(false, false);
                File.WriteAllBytes(path, image.EncodeToPNG());
            }
            finally { RenderTexture.active = previous; if (image != null) Object.DestroyImmediate(image); }
        }
    }
}
#endif
