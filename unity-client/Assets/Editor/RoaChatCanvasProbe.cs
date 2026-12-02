#if UNITY_EDITOR
using System;
using System.IO;
using System.Reflection;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using RealmOfAshes.Net;
using TMPro;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.UI;

namespace RealmOfAshes.EditorTools
{
    public static class RoaChatCanvasProbe
    {
        [MenuItem("Realm of Ashes/Probe/Apocalypse Chat Mobile")]
        public static void RunMobile()
        {
            string previous = Environment.GetEnvironmentVariable("ROA_CHAT_CAPTURE_MOBILE");
            try
            {
                Environment.SetEnvironmentVariable("ROA_CHAT_CAPTURE_MOBILE", "1");
                Run();
            }
            finally { Environment.SetEnvironmentVariable("ROA_CHAT_CAPTURE_MOBILE", previous); }
        }

        [MenuItem("Realm of Ashes/Probe/Apocalypse Chat")]
        public static void Run()
        {
            GameObject host = null;
            GameObject cameraObject = null;
            RenderTexture target = null;
            Texture2D image = null;
            RenderTexture previous = RenderTexture.active;
            try
            {
                host = new GameObject("ChatProbeHost");
                RoaChatCanvas chat = host.AddComponent<RoaChatCanvas>();
                Invoke(chat, "Build");
                Transform panel = host.transform.Find("ApocalypseChatCanvas/ApocalypseChat");
                Require(panel != null, "Apocalypse chat prefab was not installed");
                Require(!panel.parent.gameObject.activeSelf,
                    "chat should open on Enter instead of covering the fixed HUD");
                Require(host.transform.Find("ApocalypseChatLauncher/OpenChat")
                    ?.GetComponent<Button>() != null,
                    "chat expand button is missing");
                panel.parent.gameObject.SetActive(true);
                RectTransform chatRect = (RectTransform)panel;
                bool mobileCapture = string.Equals(
                    Environment.GetEnvironmentVariable("ROA_CHAT_CAPTURE_MOBILE"), "1",
                    StringComparison.Ordinal);
                Require(chatRect.sizeDelta == new Vector2(600f, 420f),
                    "chat should fit beside the HUD action bar");
                Invoke(chat, "ApplyChatLayout", mobileCapture);
                Require(Mathf.Approximately(chatRect.localScale.x,
                    mobileCapture ? 0.76f : 0.55f), "chat did not use compact scale");
                Require(Mathf.Approximately(chatRect.anchoredPosition.y,
                    RoaHudCanvas.QuickbarFocusPosition(mobileCapture,
                        RoaHudCanvas.HudFocusMode.Detailed).y),
                    "chat did not align with the quickbar baseline");
                var messageRect = panel.Find("ScrollRect") as RectTransform;
                Require(chatRect.sizeDelta == new Vector2(600f, 300f)
                    && messageRect != null && Mathf.Approximately(messageRect.offsetMin.y, 0f)
                    && Mathf.Approximately(messageRect.rect.height, 220f),
                    "system feed retained the hidden input row below its messages");
                Button collapse = panel.Find("Header/ChatCollapse")?.GetComponent<Button>();
                Button expand = host.transform.Find("ApocalypseChatLauncher/OpenChat")
                    ?.GetComponent<Button>();
                Require(collapse != null && expand != null,
                    "chat collapse or expand button is missing");
                Button settingsButton = panel.Find("Header/ChatSettings")?.GetComponent<Button>();
                Require(settingsButton != null && settingsButton.transform.Find("GearIcon")
                    ?.GetComponent<MaskableGraphic>() != null,
                    "chat settings button should display a gear");
                settingsButton.onClick.Invoke();
                Require(panel.Find("ChatSettingsPanel")?.gameObject.activeSelf == true,
                    "chat settings gear did not open settings");
                Invoke(chat, "CloseChatSettings");
                collapse.onClick.Invoke();
                Require(!panel.parent.gameObject.activeSelf && expand.gameObject.activeInHierarchy,
                    "collapsing chat did not leave the expand button visible");
                expand.onClick.Invoke();
                Require(panel.parent.gameObject.activeSelf && !expand.gameObject.activeInHierarchy,
                    "expanding chat did not restore the panel");
                for (int i = 0; i < 6; i++)
                    Require(panel.Find("Header/Channel_" +
                        new[] { "system", "world", "local", "faction", "group", "clan" }[i]) != null,
                        "Chat channel tab is missing: " + i);
                var input = panel.Find("Input")?.GetComponent<TMPro.TMP_InputField>();
                Require(input != null,
                    "Chat input is missing");
                Require(input.textComponent != null
                    && Mathf.Approximately(input.textComponent.fontSize, 32f),
                    "chat input text is too large");
                Require(!input.gameObject.activeSelf, "system channel must be read-only");
                chat.PostSystem("Сервер подтвердил действие.");
                var content = panel.Find("ScrollRect/Messages/Content");
                Require(content != null && content.GetComponentInChildren<TMPro.TextMeshProUGUI>()?.text
                    == "Система: Сервер подтвердил действие.", "system message was not displayed");
                Require(Mathf.Approximately(content.GetComponentInChildren<TMPro.TextMeshProUGUI>()
                    .fontSize, 32f), "chat message text is too large");
                int messageCount = ((System.Collections.ICollection)typeof(RoaChatCanvas)
                    .GetField("_history", BindingFlags.Instance | BindingFlags.NonPublic)
                    .GetValue(chat)).Count;
                Invoke(chat, "Receive", new JObject {
                    ["channel"] = "system", ["senderName"] = "Подмена", ["text"] = "ложное сообщение" });
                Require(((System.Collections.ICollection)typeof(RoaChatCanvas)
                    .GetField("_history", BindingFlags.Instance | BindingFlags.NonPublic)
                    .GetValue(chat)).Count == messageCount,
                    "network message spoofed the system channel");
                RoaSocketClient socket = host.AddComponent<RoaSocketClient>();
                chat.Configure(null, socket);
                var notice = typeof(RoaSocketClient).GetField("OnSystemNotice",
                    BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(socket) as Action<JObject>;
                Require(notice != null, "chat did not subscribe to authoritative server notices");
                notice(new JObject { ["id"] = "quest-overflow-probe",
                    ["text"] = "Часть награды ждёт на полке аукциона: Ключи." });
                Require(((System.Collections.ICollection)typeof(RoaChatCanvas)
                    .GetField("_history", BindingFlags.Instance | BindingFlags.NonPublic)
                    .GetValue(chat)).Count == messageCount + 1,
                    "server reward notice did not enter the read-only system feed");
                Invoke(chat, "SelectChannel", 1);
                Require(input.gameObject.activeSelf, "player chat input was not restored");
                Invoke(chat, "ApplyChatLayout", mobileCapture);
                Require(chatRect.sizeDelta == new Vector2(600f, 420f)
                    && Mathf.Approximately(messageRect.offsetMin.y, 120f),
                    "player chat did not restore room for its input row");
                foreach (var message in new[] {
                    new { senderName = "Странник", text = "Кто идёт к лагерю?" },
                    new { senderName = "Проводник", text = "Отряд уже на месте." },
                    new { senderName = "Странник", text = "Встречаемся у ворот." }
                })
                    Invoke(chat, "Receive", new JObject {
                        ["channel"] = "world", ["senderName"] = message.senderName,
                        ["text"] = message.text });
                Invoke(chat, "SelectChannel", 0);

                Invoke(chat, "ApplyChatLayout", mobileCapture);
                string path = Environment.GetEnvironmentVariable("ROA_CHAT_CAPTURE");
                if (string.IsNullOrWhiteSpace(path))
                    path = Path.Combine(Application.dataPath, "../Logs/ChatSystem_"
                        + (mobileCapture ? "mobile" : "desktop") + ".png");
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                Canvas canvas = host.GetComponentInChildren<Canvas>(true);
                cameraObject = new GameObject("ChatCaptureCamera");
                Camera camera = cameraObject.AddComponent<Camera>();
                camera.enabled = false;
                camera.clearFlags = CameraClearFlags.SolidColor;
                camera.backgroundColor = new Color(0.17f, 0.18f, 0.16f, 1f);
                canvas.renderMode = RenderMode.ScreenSpaceCamera;
                canvas.worldCamera = camera;
                canvas.planeDistance = 1f;
                target = new RenderTexture(mobileCapture ? 896 : 1280,
                    mobileCapture ? 414 : 720, 24, RenderTextureFormat.ARGB32);
                target.Create();
                camera.targetTexture = target;
                foreach (RectMask2D mask in host.GetComponentsInChildren<RectMask2D>(true))
                    mask.enabled = false;
                foreach (TMPro.TMP_Text label in host.GetComponentsInChildren<TMPro.TMP_Text>(true))
                {
                    if (label.gameObject.activeInHierarchy && label.enabled)
                        label.ForceMeshUpdate(true, true);
                    Debug.Log("[ROA PROBE] Chat text " + label.name + " font="
                        + (label.font != null ? label.font.name : "null")
                        + " content=" + label.text);
                }
                Canvas.ForceUpdateCanvases();
                if (GraphicsSettings.currentRenderPipeline != null)
                {
                    var request = new RenderPipeline.StandardRequest { destination = target };
                    RenderPipeline.SubmitRenderRequest(camera, request);
                }
                else camera.Render();
                RenderTexture.active = target;
                image = new Texture2D(target.width, target.height, TextureFormat.RGBA32, false);
                image.ReadPixels(new Rect(0f, 0f, target.width, target.height), 0, 0);
                image.Apply(false, false);
                File.WriteAllBytes(path, image.EncodeToPNG());
                Debug.Log("[ROA PROBE] Apocalypse chat capture: " + path);
                Invoke(chat, "SelectChannel", 1);
                Invoke(chat, "OpenChatSettings");
                Invoke(chat, "ApplyChatLayout", mobileCapture);
                Transform settings = panel.Find("ChatSettingsPanel");
                Require(settings != null && settings.gameObject.activeSelf,
                    "chat settings did not open");
                Require(settings.GetComponent<Image>()?.sprite
                    == panel.Find("ScrollRect")?.GetComponent<Image>()?.sprite,
                    "chat settings did not use the chat panel background");
                Require(settings.Find("NewView")?.GetComponent<Image>()?.sprite
                    == panel.Find("Header/Channel_system")?.GetComponent<Image>()?.sprite,
                    "chat settings buttons did not use the chat tab style");
                Canvas.ForceUpdateCanvases();
                if (GraphicsSettings.currentRenderPipeline != null)
                {
                    var request = new RenderPipeline.StandardRequest { destination = target };
                    RenderPipeline.SubmitRenderRequest(camera, request);
                }
                else camera.Render();
                RenderTexture.active = target;
                image.ReadPixels(new Rect(0f, 0f, target.width, target.height), 0, 0);
                image.Apply(false, false);
                string settingsPath = Path.Combine(Path.GetDirectoryName(path),
                    "ChatSettings_" + (mobileCapture ? "mobile" : "desktop") + ".png");
                File.WriteAllBytes(settingsPath, image.EncodeToPNG());
                Debug.Log("[ROA PROBE] Chat settings capture: " + settingsPath);
                Invoke(chat, "OpenSettingsPrompt", "view");
                TMP_InputField nameInput = settings.Find("ChatSettingsInput")
                    ?.GetComponent<TMP_InputField>();
                Require(nameInput != null, "custom tab name input is missing");
                nameInput.text = "Разведка";
                Invoke(chat, "ConfirmSettingsPrompt");
                var views = typeof(RoaChatCanvas).GetField("_views",
                    BindingFlags.Instance | BindingFlags.NonPublic).GetValue(chat)
                    as System.Collections.ICollection;
                Require(views != null && views.Count == 7,
                    "custom filtered chat tab was not created");
                chat.PostSystem("Только в системном потоке");
                bool systemVisible = false;
                foreach (TMPro.TextMeshProUGUI row in content.GetComponentsInChildren<TMPro.TextMeshProUGUI>(true))
                    systemVisible |= row.text.Contains("Только в системном потоке");
                Require(!systemVisible, "custom tab ignored its channel filter");
                Invoke(chat, "ToggleViewChannel", 0);
                chat.PostSystem("Теперь виден в фильтре");
                systemVisible = false;
                foreach (TMPro.TextMeshProUGUI row in content.GetComponentsInChildren<TMPro.TextMeshProUGUI>(true))
                    systemVisible |= row.text.Contains("Теперь виден в фильтре");
                Require(systemVisible, "custom tab did not include the selected channel");
                const string probeCharacter = "__roa_chat_probe__";
                const string preferenceKey = "roa.chat.views.v1." + probeCharacter;
                try
                {
                    typeof(RoaChatCanvas).GetField("_settingsCharacterId",
                        BindingFlags.Instance | BindingFlags.NonPublic).SetValue(chat, probeCharacter);
                    Invoke(chat, "SaveChatViews");
                    Invoke(chat, "LoadChatViews", probeCharacter);
                    views = typeof(RoaChatCanvas).GetField("_views",
                        BindingFlags.Instance | BindingFlags.NonPublic).GetValue(chat)
                        as System.Collections.ICollection;
                    Require(views != null && views.Count == 7,
                        "custom chat tab was not restored from player settings");
                    Invoke(chat, "HandleChatJoined", new JoinAck {
                        Id = "temporary-socket-id", CharacterId = probeCharacter
                    });
                    Require(views.Count == 7,
                        "chat settings were bound to the socket instead of the character");
                }
                finally { PlayerPrefs.DeleteKey(preferenceKey); }
            }
            finally
            {
                RenderTexture.active = previous;
                if (image != null) UnityEngine.Object.DestroyImmediate(image);
                if (target != null) { target.Release(); UnityEngine.Object.DestroyImmediate(target); }
                if (cameraObject != null) UnityEngine.Object.DestroyImmediate(cameraObject);
                if (host != null) UnityEngine.Object.DestroyImmediate(host);
            }
        }

        private static void Invoke(object target, string method, object arg = null)
        {
            MethodInfo info = target.GetType().GetMethod(method,
                BindingFlags.Instance | BindingFlags.NonPublic);
            Require(info != null, "Chat probe method is missing: " + method);
            info.Invoke(target, arg == null ? null : new[] { arg });
        }

        private static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }
}
#endif
