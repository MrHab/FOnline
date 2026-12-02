using System.Collections;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Net;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace RealmOfAshes.Game
{
    /// <summary>Read-only system feed with authoritative notices and server-routed player channels.</summary>
    public sealed partial class RoaChatCanvas : MonoBehaviour
    {
        private const float DesktopChatScale = 0.55f;
        private const float MobileChatScale = 0.76f;
        private const float ChatInputReserve = 120f;
        private const float ChatMessageFontSize = 32f;
        private static readonly string[] ChannelIds =
            { "system", "world", "local", "faction", "group", "clan" };
        private static readonly string[] ChannelTabNames =
            { "Система", "Мир", "Лок.", "Фрак.", "Груп.", "Клан" };
        public static RoaChatCanvas Active { get; private set; }
        private readonly List<JObject> _history = new List<JObject>();
        private readonly List<GameObject> _rows = new List<GameObject>();
        private readonly Button[] _tabs = new Button[ChannelIds.Length];
        private RoaGameBootstrap _bootstrap;
        private RoaSocketClient _socket;
        private GameObject _canvasObject;
        private GameObject _launcherObject;
        private GameObject _panel;
        private RectTransform _content;
        private GameObject _rowTemplate;
        private TMP_InputField _input;
        private ScrollRect _scroll;
        private TextMeshProUGUI _status;
        private int _selected;
        private bool _pending;
        private bool _subscribed;
        private bool _expanded;
        private bool _openedForSession;
        private bool _lastMobileChat;
        private bool _desktopExpanded;
        private bool _mobileExpanded;
        private RectTransform _launcherRect;
        private Canvas _launcherCanvas;
        private TextMeshProUGUI _launcherLabel;

        private void Awake() { Active = this; }

        public static void WriteSystem(string message)
        {
            if (Active != null) Active.PostSystem(message);
        }

        public void PostSystem(string message)
        {
            EnsureChatViews();
            string value = (message ?? string.Empty).Trim();
            if (value.Length == 0) return;
            _history.Add(new JObject {
                ["channel"] = "system", ["senderName"] = "Система", ["text"] = value
            });
            TrimHistory("system", 200);
            if (CurrentView.Channels.Contains("system")) RefreshRows();
        }

        public void Configure(RoaGameBootstrap bootstrap, RoaSocketClient socket)
        {
            if (_subscribed && _socket != null) _socket.OnPlayerChatMessage -= Receive;
            if (_subscribed && _socket != null) _socket.OnSystemNotice -= ReceiveSystemNotice;
            if (_subscribed && _socket != null) _socket.OnJoined -= HandleChatJoined;
            if (_subscribed && _socket != null) _socket.OnDisconnected -= HandleChatDisconnected;
            _bootstrap = bootstrap;
            _socket = socket;
            EnsureChatViews();
            if (_socket != null)
            {
                _socket.OnPlayerChatMessage += Receive;
                _socket.OnSystemNotice += ReceiveSystemNotice;
                _socket.OnJoined += HandleChatJoined;
                _socket.OnDisconnected += HandleChatDisconnected;
            }
            _subscribed = _socket != null;
        }

        private void OnDestroy()
        {
            if (_subscribed && _socket != null) _socket.OnPlayerChatMessage -= Receive;
            if (_subscribed && _socket != null) _socket.OnSystemNotice -= ReceiveSystemNotice;
            if (_subscribed && _socket != null) _socket.OnJoined -= HandleChatJoined;
            if (_subscribed && _socket != null) _socket.OnDisconnected -= HandleChatDisconnected;
            if (Active == this) Active = null;
        }

        private void Update()
        {
            bool inGame = _bootstrap != null && _bootstrap.InGame;
            if (!inGame)
            {
                if (_canvasObject != null) _canvasObject.SetActive(false);
                if (_launcherObject != null) _launcherObject.SetActive(false);
                _expanded = false;
                _previewUntil = 0f;
                _previewLast = null;
                _openedForSession = false;
                _desktopExpanded = false;
                _mobileExpanded = false;
                return;
            }
            if (_canvasObject == null) Build();
            if (_canvasObject == null) return;
            bool mobile = _bootstrap.MobileControls != null
                ? _bootstrap.MobileControls.ControlsEnabled : Application.isMobilePlatform;
            if (!_openedForSession || mobile != _lastMobileChat)
            {
                if (_openedForSession)
                {
                    if (_lastMobileChat) _mobileExpanded = _expanded;
                    else _desktopExpanded = _expanded;
                }
                bool expanded = mobile ? _mobileExpanded : _desktopExpanded;
                if (_expanded && !expanded) CollapseChat();
                _expanded = expanded;
                _lastMobileChat = mobile;
                _openedForSession = true;
            }
            if (_canvasObject.activeSelf != _expanded) _canvasObject.SetActive(_expanded);
            if (_launcherObject != null)
                _launcherObject.SetActive(!_expanded && _bootstrap.HudCanvas?.DesktopField != true && (!mobile || (!RoaGameBootstrap.BlocksWorldHud && _bootstrap.HudCanvas?.DetailsVisible != true)));
            ApplyChatLayout(mobile);
            RefreshTouchPreview(mobile && !_expanded);

            if (_input == null) return;
            if (Input.GetKeyDown(KeyCode.Escape) && _settingsPanel != null
                && _settingsPanel.activeSelf)
            {
                CloseChatSettings();
            }
            else if (Input.GetKeyDown(KeyCode.Escape) && _expanded)
            {
                CollapseChat();
            }
            else if ((Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter))
                && !RoaPipboyCanvas.TypingInInputField()
                && (_settingsPanel == null || !_settingsPanel.activeSelf)
                && EventSystem.current != null)
            {
                if (_selected == 0) SelectChannel(1);
                OpenChat();
            }
        }

        internal bool Expanded => _expanded;
        internal string DesktopPreview(int index)
        {
            if (Time.unscaledTime >= _previewUntil || _bootstrap?.Combat?.CombatPresentationActive == true) return null;
            return index == 0 ? _previewPrevious ?? _previewLast : _previewPrevious != null ? _previewLast : null;
        }

        internal void OpenFromHud()
        {
            if (_canvasObject == null) return;
            if (_selected == 0) SelectChannel(1);
            OpenChat();
        }

        private void OpenChat()
        {
            _chatPanelLayoutDirty = true;
            _expanded = true;
            _canvasObject.SetActive(true);
            if (_launcherObject != null) _launcherObject.SetActive(false);
            bool touch = _bootstrap.MobileControls != null
                ? _bootstrap.MobileControls.ControlsEnabled : Application.isMobilePlatform;
            if (touch) _bootstrap.MobileControls?.GetComponent<RoaMobileControlsCanvas>()?.CloseExtraActions();
            if (CanSendCurrentView() && _input != null && !touch)
            {
                _input.Select();
                _input.ActivateInputField();
            }
        }

        public void CloseForTouchCommands()
        {
            if (_expanded && _lastMobileChat) CollapseChat();
        }

        private void CollapseChat()
        {
            _chatPanelLayoutDirty = true;
            if (_settingsPanel != null && _settingsPanel.activeSelf) CloseChatSettings();
            if (_input != null) _input.DeactivateInputField();
            _expanded = false;
            if (_canvasObject != null) _canvasObject.SetActive(false);
            if (_launcherObject != null)
                _launcherObject.SetActive(!_lastMobileChat || (!RoaGameBootstrap.BlocksWorldHud && _bootstrap?.HudCanvas?.DetailsVisible != true));
            var events = EventSystem.current;
            if (events != null && events.currentSelectedGameObject != null
                && events.currentSelectedGameObject.transform.IsChildOf(_canvasObject.transform))
                events.SetSelectedGameObject(null);
        }

        private void ApplyChatLayout(bool mobile)
        {
            if (_panel == null) return;
            if (!_expanded)
            {
                ApplyChatLauncherLayout(mobile);
                return;
            }
            EnsureChatLayoutReferences();
            bool settingsOpen = _settingsPanel != null && _settingsPanel.activeSelf;
            // Raise the actual root canvas while its opaque form is open. A nested
            // canvas did not outrank the world overlay in the real GameView.
            int order = settingsOpen ? 36 : 32;
            if (_chatLayoutCanvas.sortingOrder != order)
                _chatLayoutCanvas.sortingOrder = order;
            if (!ChatPanelNeedsLayout(mobile, settingsOpen)) return;
            var rect = (RectTransform)_panel.transform;
            bool showInput = CanSendCurrentView();
            if (!ApplyMobileChatPanel(mobile, settingsOpen, rect))
            {
                float scale = settingsOpen
                    ? (mobile ? 0.95f : 0.85f)
                    : (mobile ? MobileChatScale : DesktopChatScale);
                rect.localScale = Vector3.one * scale;
                // The system feed has no input row. Remove its reserved space so
                // the visible message panel reaches the same baseline as the hotbar.
                rect.sizeDelta = new Vector2(600f,
                    settingsOpen || showInput ? 420f : 420f - ChatInputReserve);
                if (_scroll != null)
                {
                    var messages = (RectTransform)_scroll.transform;
                    messages.offsetMin = new Vector2(messages.offsetMin.x,
                        showInput ? ChatInputReserve : 0f);
                }
                float bottom = RoaHudCanvas.QuickbarFocusPosition(mobile,
                    RoaHudCanvas.HudFocusMode.Detailed).y;
                RectTransform quickbar = _bootstrap?.HudCanvas?.QuickbarRect;
                var parent = rect.parent as RectTransform;
                if (quickbar != null && parent != null)
                    bottom = parent.InverseTransformPoint(quickbar.TransformPoint(
                        new Vector3(0f, quickbar.rect.yMin, 0f))).y - parent.rect.yMin;
                rect.anchoredPosition = new Vector2(mobile ? 8f : 14f, bottom);
            }
            if (mobile) ClampChatPanelToSafe(rect);
        }

        private void Build()
        {
            EnsureChatViews();
            GameObject prefab = Resources.Load<GameObject>(
                "ApocalypseHud/HUD_Apocalypse_ChatLog_01");
            if (prefab == null)
            {
                Debug.LogWarning("Apocalypse chat prefab is not installed.");
                enabled = false;
                return;
            }
            _canvasObject = new GameObject("ApocalypseChatCanvas", typeof(RectTransform),
                typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
            _canvasObject.transform.SetParent(transform, false);
            Canvas canvas = _canvasObject.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 32;
            RoaUiScale.Apply(_canvasObject.GetComponent<CanvasScaler>());
            _panel = Instantiate(prefab, _canvasObject.transform, false);
            _panel.name = "ApocalypseChat";
            RectTransform rect = (RectTransform)_panel.transform;
            rect.anchorMin = rect.anchorMax = new Vector2(0f, 0f);
            rect.pivot = new Vector2(0f, 0f);
            rect.sizeDelta = new Vector2(600f, 420f);

            Transform header = rect.Find("Header");
            Transform first = header != null ? header.GetChild(0) : null;
            Transform second = header != null && header.childCount > 1
                ? header.GetChild(1) : null;
            if (first != null && second != null)
            {
                for (int i = 0; i < ChannelIds.Length; i++)
                {
                    int index = i;
                    Transform tab = i == 0 ? first : i == 1 ? second
                        : Instantiate(first.gameObject, header, false).transform;
                    tab.name = "Channel_" + ChannelIds[i];
                    Animator animator = tab.GetComponent<Animator>();
                    if (animator != null) animator.enabled = false;
                    var title = tab.Find("Title")?.GetComponent<TextMeshProUGUI>();
                    if (title != null)
                    {
                        title.text = ChannelTabNames[i];
                        title.fontSize = 18f;
                        title.textWrappingMode = TextWrappingModes.NoWrap;
                    }
                    var width = tab.GetComponent<LayoutElement>();
                    if (width == null) width = tab.gameObject.AddComponent<LayoutElement>();
                    width.minWidth = 0f;
                    width.preferredWidth = 72f;
                    width.flexibleWidth = 1f;
                    Button button = tab.GetComponent<Button>();
                    _tabs[i] = button;
                    if (button != null)
                    {
                        button.onClick = new Button.ButtonClickedEvent();
                        button.onClick.AddListener(() => SelectTabSlot(index));
                    }
                }
            }

            _scroll = rect.Find("ScrollRect")?.GetComponent<ScrollRect>();
            _content = rect.Find("ScrollRect/Messages/Content") as RectTransform;
            if (_content != null && _content.childCount > 0)
            {
                _rowTemplate = _content.GetChild(0).gameObject;
                for (int i = 0; i < _content.childCount; i++)
                    _content.GetChild(i).gameObject.SetActive(false);
            }
            _input = rect.Find("Input")?.GetComponent<TMP_InputField>();
            if (_input != null)
            {
                _input.text = string.Empty;
                _input.characterLimit = 240;
                _input.lineType = TMP_InputField.LineType.SingleLine;
                if (_input.textComponent != null) _input.textComponent.fontSize = 32f;
                _input.onSubmit.AddListener(Send);
                var placeholder = rect.Find("Input/Input_Area/Label_TypeMessageHere")
                    ?.GetComponent<TextMeshProUGUI>();
                if (placeholder != null)
                {
                    placeholder.text = "Сообщение... (Enter)";
                    placeholder.fontSize = 28f;
                }
                Transform sendIcon = rect.Find("Input/ICON");
                if (sendIcon != null)
                {
                    Image image = sendIcon.GetComponent<Image>();
                    if (image != null) image.raycastTarget = true;
                    Button sendButton = sendIcon.gameObject.AddComponent<Button>();
                    sendButton.targetGraphic = image;
                    sendButton.onClick.AddListener(() => Send(_input.text));
                }
            }
            var statusObject = new GameObject("ChatStatus", typeof(RectTransform),
                typeof(CanvasRenderer), typeof(TextMeshProUGUI));
            statusObject.transform.SetParent(_panel.transform, false);
            var statusRect = (RectTransform)statusObject.transform;
            statusRect.anchorMin = statusRect.anchorMax = new Vector2(0f, 0f);
            statusRect.pivot = new Vector2(0f, 0f);
            statusRect.anchoredPosition = new Vector2(20f, 105f);
            statusRect.sizeDelta = new Vector2(560f, 64f);
            _status = statusObject.GetComponent<TextMeshProUGUI>();
            _status.fontSize = 20f;
            _status.color = new Color(1f, 0.83f, 0.42f);
            _status.raycastTarget = false;
            BuildChatTabControls(header, first);
            BuildChatSettings();
            RoaApocalypseTmpFonts.Apply(_panel);
            SelectChannel(0);
            BuildMobileLauncher();
            _canvasObject.SetActive(false);
        }

        private void BuildMobileLauncher()
        {
            if (_tabs[0] == null) return;
            _launcherObject = new GameObject("ApocalypseChatLauncher",
                typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler),
                typeof(GraphicRaycaster));
            _launcherObject.transform.SetParent(transform, false);
            Canvas canvas = _launcherObject.GetComponent<Canvas>();
            _launcherCanvas = canvas;
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 32;
            RoaUiScale.Apply(_launcherObject.GetComponent<CanvasScaler>());
            GameObject tab = Instantiate(_tabs[0].gameObject, _launcherObject.transform, false);
            tab.name = "OpenChat";
            RectTransform rect = (RectTransform)tab.transform;
            _launcherRect = rect;
            rect.anchorMin = rect.anchorMax = new Vector2(0f, 0f);
            rect.pivot = new Vector2(0f, 0f);
            rect.anchoredPosition = new Vector2(14f,
                RoaHudCanvas.QuickbarFocusPosition(false, RoaHudCanvas.HudFocusMode.Detailed).y);
            rect.sizeDelta = new Vector2(180f, 72f);
            rect.localScale = Vector3.one * 0.55f;
            Animator animator = tab.GetComponent<Animator>();
            if (animator != null) animator.enabled = false;
            _launcherLabel = tab.transform.Find("Title")?.GetComponent<TextMeshProUGUI>();
            if (_launcherLabel != null)
            {
                _launcherLabel.text = "ЧАТ";
                _launcherLabel.enableAutoSizing = false;
                _launcherLabel.fontStyle = FontStyles.Bold;
                _launcherLabel.color = RoaUiPalette.InkPrimary;
                _launcherLabel.alignment = TextAlignmentOptions.Center;
                _launcherLabel.raycastTarget = false;
                var box = _launcherLabel.rectTransform;
                box.anchorMin = Vector2.zero;
                box.anchorMax = Vector2.one;
                box.offsetMin = box.offsetMax = Vector2.zero;
                box.localScale = Vector3.one;
            }
            Button button = tab.GetComponent<Button>();
            button.onClick = new Button.ButtonClickedEvent();
            button.onClick.AddListener(OpenChat);
            RoaApocalypseTmpFonts.Apply(tab);
            _launcherObject.SetActive(false);
        }

        private void SelectChannel(int index)
        {
            _chatPanelLayoutDirty = true;
            EnsureChatViews();
            _selected = Mathf.Clamp(index, 0, _views.Count - 1);
            EnsureSelectedPage();
            RefreshChatTabControls();
            if (_input != null)
            {
                if (!CanSendCurrentView()) _input.DeactivateInputField();
                _input.gameObject.SetActive(CanSendCurrentView() && (_settingsPanel == null || !_settingsPanel.activeSelf));
            }
            if (_status != null) _status.text = string.Empty;
            RefreshRows();
        }

        private void Send(string raw)
        {
            string value = (raw ?? string.Empty).Trim();
            if (!CanSendCurrentView() || value.Length == 0 || _pending || _socket == null) return;
            _pending = true;
            string channel = CurrentView.SendChannel;
            _socket.EmitWithAck("playerChatSend", new { channel, text = value }, ack =>
            {
                _pending = false;
                if (ack?.Value<bool>("ok") == true)
                {
                    if (_input != null) _input.text = string.Empty;
                    if (_status != null) _status.text = string.Empty;
                }
                else if (_status != null)
                    _status.text = ack?.Value<string>("error") ?? "Сообщение не отправлено.";
            });
            StartCoroutine(RefocusInput());
        }

        private IEnumerator RefocusInput()
        {
            yield return null;
            if (_input != null && CanSendCurrentView() && _bootstrap != null && _bootstrap.InGame)
            {
                _input.Select();
                _input.ActivateInputField();
            }
        }

        private void ReceiveSystemNotice(JObject message)
        {
            PostSystem(message?.Value<string>("text"));
        }

        private void Receive(JObject message)
        {
            string channel = message?.Value<string>("channel") ?? string.Empty;
            // A network peer cannot impersonate the local read-only system feed.
            if (channel == "system" || (System.Array.IndexOf(ChannelIds, channel) < 0
                && !_joinedCustom.Contains(channel))) return;
            _previewPrevious = Time.unscaledTime < _previewUntil ? _previewLast : null;
            _previewLast = ((message.Value<string>("senderName") ?? "Странник") + ": "
                + message.Value<string>("text")).Replace('\n', ' ').Replace('\r', ' ');
            _previewUntil = Time.unscaledTime + 7f;
            _history.Add((JObject)message.DeepClone());
            TrimHistory(channel, 100);
            if (CurrentView.Channels.Contains(channel)) RefreshRows();
        }

        private void TrimHistory(string channel, int limit)
        {
            int count = 0;
            for (int i = _history.Count - 1; i >= 0; i--)
            {
                if (_history[i].Value<string>("channel") != channel) continue;
                if (++count > limit) _history.RemoveAt(i);
            }
        }

        private void RefreshRows()
        {
            if (_content == null || _rowTemplate == null) return;
            foreach (GameObject row in _rows) row.SetActive(false);
            int used = 0;
            foreach (JObject message in _history)
            {
                string channel = message.Value<string>("channel") ?? string.Empty;
                if (!CurrentView.Channels.Contains(channel)) continue;
                GameObject row;
                if (used < _rows.Count) row = _rows[used];
                else
                {
                    row = Instantiate(_rowTemplate, _content, false);
                    row.name = "ChatMessage";
                    _rows.Add(row);
                }
                TextMeshProUGUI label = row.transform.Find("Label_Message")
                    ?.GetComponent<TextMeshProUGUI>();
                if (label != null)
                {
                    label.richText = false;
                    label.fontSize = _mobileChatPanelActive ? 14f : ChatMessageFontSize;
                    if (_mobileChatPanelActive) label.color = RoaUiPalette.InkPrimary;
                    else if (_chatNativeInkReady) label.color = _chatNativeMessageInk;
                    string prefix = CurrentView.Channels.Count > 1 && channel != "system"
                        ? "[" + ChatChannelLabel(channel) + "] " : string.Empty;
                    label.text = prefix + (message.Value<string>("senderName") ?? "Странник")
                        + ": " + (message.Value<string>("text") ?? string.Empty);
                    label.textWrappingMode = TextWrappingModes.Normal;
                }
                LayoutElement layout = row.GetComponent<LayoutElement>();
                if (layout != null)
                {
                    float lineHeight = label != null
                        ? label.GetPreferredValues(label.text, _mobileChatPanelActive
                            ? Mathf.Max(40f, ((RectTransform)_panel.transform).rect.width - 24f)
                            : 500f, 1000f).y : 58f;
                    layout.preferredHeight = _mobileChatPanelActive
                        ? Mathf.Max(20f, lineHeight + 4f) : Mathf.Max(58f, lineHeight + 12f);
                }
                row.SetActive(true);
                used++;
            }
            if (_scroll != null && Application.isPlaying)
                StartCoroutine(ScrollAfterLayout());
        }

        private IEnumerator ScrollAfterLayout()
        {
            yield return null;
            if (_scroll != null && _scroll.gameObject.activeInHierarchy)
                _scroll.verticalNormalizedPosition = 0f;
        }
    }
}
