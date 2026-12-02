using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Net;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace RealmOfAshes.Game
{
    public sealed partial class RoaChatCanvas
    {
        private const string ChatSettingsKeyPrefix = "roa.chat.views.v1.";
        private const int MaxFilterViews = 3;
        private const int MaxNamedChannels = 5;
        private sealed class ChatView
        {
            public string Id;
            public string Title;
            public readonly HashSet<string> Channels = new HashSet<string>();
            public string SendChannel;
            public bool IsFilter;
            public bool IsNamed;
        }

        private readonly List<ChatView> _views = new List<ChatView>();
        private readonly HashSet<string> _joinedCustom = new HashSet<string>();
        private readonly List<GameObject> _settingsManageObjects = new List<GameObject>();
        private readonly List<GameObject> _settingsPromptObjects = new List<GameObject>();
        private readonly List<KeyValuePair<GameObject, bool>> _chatBackdropStates =
            new List<KeyValuePair<GameObject, bool>>();
        private readonly List<string> _channelOptions = new List<string>();
        private readonly Button[] _channelButtons = new Button[11];
        private string _settingsCharacterId = string.Empty;
        private int _pageStart;
        private Button _tabPrevious;
        private Button _tabNext;
        private GameObject _settingsPanel;
        private TextMeshProUGUI _settingsViewTitle;
        private TextMeshProUGUI _settingsPromptTitle;
        private TextMeshProUGUI _settingsStatus;
        private Button _sendChannelButton;
        private Button _renameButton;
        private Button _removeViewButton;
        private TMP_InputField _settingsActionInput;
        private string _promptMode = string.Empty;

        private ChatView CurrentView
        {
            get
            {
                EnsureChatViews();
                return _views[Mathf.Clamp(_selected, 0, _views.Count - 1)];
            }
        }

        private void EnsureChatViews()
        {
            if (_views.Count > 0) return;
            for (int i = 0; i < ChannelIds.Length; i++)
            {
                var view = new ChatView {
                    Id = ChannelIds[i], Title = ChannelTabNames[i],
                    SendChannel = i == 0 ? string.Empty : ChannelIds[i]
                };
                view.Channels.Add(ChannelIds[i]);
                _views.Add(view);
            }
        }

        private static bool IsNamedId(string id)
        {
            return !string.IsNullOrEmpty(id) && id.StartsWith("custom:", StringComparison.Ordinal)
                && id.Length >= 10 && id.Length <= 31;
        }

        private void LoadChatViews(string characterId)
        {
            _settingsCharacterId = characterId ?? string.Empty;
            _views.Clear();
            _joinedCustom.Clear();
            _history.Clear();
            _pageStart = 0;
            _selected = 0;
            EnsureChatViews();
            if (string.IsNullOrEmpty(_settingsCharacterId)) return;
            try
            {
                string saved = PlayerPrefs.GetString(ChatSettingsKeyPrefix + _settingsCharacterId, "");
                if (string.IsNullOrEmpty(saved)) return;
                JArray rows = JObject.Parse(saved)["views"] as JArray;
                if (rows == null) return;
                foreach (JObject row in rows.OfType<JObject>())
                {
                    string id = row.Value<string>("id") ?? string.Empty;
                    ChatView view = _views.Find(item => item.Id == id);
                    if (view == null)
                    {
                        bool filter = id.StartsWith("filter:", StringComparison.Ordinal);
                        bool named = IsNamedId(id);
                        if (!filter && !named) continue;
                        if (filter && CountViews(true) >= MaxFilterViews) continue;
                        if (named && CountViews(false) >= MaxNamedChannels) continue;
                        view = new ChatView { Id = id, IsFilter = filter, IsNamed = named };
                        _views.Add(view);
                    }
                    string title = CleanViewTitle(row.Value<string>("title"));
                    if (!string.IsNullOrEmpty(title) && id != "system") view.Title = title;
                    if (view.IsNamed && string.IsNullOrEmpty(view.Title)) view.Title = id.Substring(7);
                    var channels = row["channels"] as JArray;
                    if (channels != null)
                    {
                        view.Channels.Clear();
                        foreach (JToken item in channels)
                        {
                            string channel = item.ToString();
                            if (IsBuiltInChannel(channel) || IsNamedId(channel))
                                view.Channels.Add(channel);
                        }
                    }
                    if (id == "system") view.Channels.Add("system");
                    if (view.Channels.Count == 0) view.Channels.Add(view.IsNamed ? id : "world");
                    view.SendChannel = row.Value<string>("send") ?? string.Empty;
                    NormalizeSendChannel(view);
                }
            }
            catch (Exception error)
            {
                Debug.LogWarning("Chat settings could not be loaded: " + error.Message);
                _views.Clear();
                EnsureChatViews();
            }
            if (_content != null) SelectChannel(0);
        }

        private void SaveChatViews()
        {
            if (string.IsNullOrEmpty(_settingsCharacterId)) return;
            var rows = new JArray();
            foreach (ChatView view in _views)
                rows.Add(new JObject {
                    ["id"] = view.Id, ["title"] = view.Title,
                    ["channels"] = new JArray(view.Channels), ["send"] = view.SendChannel
                });
            PlayerPrefs.SetString(ChatSettingsKeyPrefix + _settingsCharacterId,
                new JObject { ["views"] = rows }.ToString(Newtonsoft.Json.Formatting.None));
            PlayerPrefs.Save();
        }

        private int CountViews(bool filters)
        {
            int count = 0;
            foreach (ChatView view in _views)
                if (filters ? view.IsFilter : view.IsNamed) count++;
            return count;
        }

        private static string CleanViewTitle(string value)
        {
            string name = string.Join(" ", (value ?? string.Empty).Split(
                (char[])null, StringSplitOptions.RemoveEmptyEntries));
            name = name.Replace("<", "").Replace(">", "");
            return name.Length > 24 ? name.Substring(0, 24) : name;
        }

        private static bool IsBuiltInChannel(string channel)
        {
            return Array.IndexOf(ChannelIds, channel) >= 0;
        }

        private static void NormalizeSendChannel(ChatView view)
        {
            if (view.Id == "system") { view.SendChannel = string.Empty; return; }
            if (view.Channels.Contains(view.SendChannel) && view.SendChannel != "system") return;
            view.SendChannel = string.Empty;
            foreach (string channel in view.Channels)
                if (channel != "system") { view.SendChannel = channel; break; }
        }

        private bool CanSendCurrentView()
        {
            ChatView view = CurrentView;
            if (view.Id == "system" || string.IsNullOrEmpty(view.SendChannel)) return false;
            return !view.SendChannel.StartsWith("custom:", StringComparison.Ordinal)
                || _joinedCustom.Contains(view.SendChannel);
        }

        private string ChatChannelLabel(string channel)
        {
            for (int i = 0; i < ChannelIds.Length; i++)
                if (ChannelIds[i] == channel) return ChannelTabNames[i];
            ChatView view = _views.Find(item => item.Id == channel);
            return view != null ? view.Title : channel;
        }

        private void HandleChatJoined(JoinAck ack)
        {
            if (ack == null) return;
            string characterId = !string.IsNullOrEmpty(ack.CharacterId)
                ? ack.CharacterId : ack.Id;
            if (_settingsCharacterId != characterId) LoadChatViews(characterId);
            foreach (ChatView view in _views)
                if (view.IsNamed && !_joinedCustom.Contains(view.Id))
                    JoinNamedChannel(view.Title, false);
        }

        private void HandleChatDisconnected(string reason)
        {
            _joinedCustom.Clear();
            if (_content != null) SelectChannel(_selected);
        }

        private void JoinNamedChannel(string name, bool select)
        {
            if (_socket == null) return;
            _socket.EmitWithAck("chatCustomJoin", new { name }, ack =>
            {
                if (ack?.Value<bool>("ok") != true)
                {
                    string error = ack?.Value<string>("error") ?? "Канал недоступен.";
                    if (select) SetChatSettingsStatus(error);
                    else WriteSystem("Канал «" + name + "»: " + error);
                    return;
                }
                string id = ack.Value<string>("id") ?? string.Empty;
                if (!IsNamedId(id)) return;
                _joinedCustom.Add(id);
                ChatView view = _views.Find(item => item.Id == id);
                if (view == null)
                {
                    if (CountViews(false) >= MaxNamedChannels) return;
                    view = new ChatView { Id = id, Title = CleanViewTitle(ack.Value<string>("name")),
                        SendChannel = id, IsNamed = true };
                    view.Channels.Add(id);
                    _views.Add(view);
                }
                SaveChatViews();
                if (select) { SelectChannel(_views.IndexOf(view)); CloseChatSettings(); }
                else if (_content != null) SelectChannel(_selected);
            });
        }

        private void EnsureSelectedPage()
        {
            if (_selected > 0 && (_selected <= _pageStart || _selected > _pageStart + 5))
                _pageStart = ((_selected - 1) / 5) * 5;
        }

        private void SelectTabSlot(int slot)
        {
            SelectChannel(slot == 0 ? 0 : _pageStart + slot);
        }

        private void ChangeTabPage(int direction)
        {
            _pageStart = Mathf.Clamp(_pageStart + direction * 5, 0,
                Mathf.Max(0, ((_views.Count - 2) / 5) * 5));
            RefreshChatTabControls();
        }

        private void BuildChatTabControls(Transform header, Transform template)
        {
            if (header == null || template == null) return;
            _tabPrevious = HeaderControl(header, template, "ChatPrevious", "‹",
                () => ChangeTabPage(-1));
            _tabNext = HeaderControl(header, template, "ChatNext", "›",
                () => ChangeTabPage(1));
            Button settings = HeaderControl(header, template, "ChatSettings", "", OpenChatSettings);
            Color gearInk = settings.transform.Find("Title")?.GetComponent<TextMeshProUGUI>()?.color ?? Color.white;
            RoaChatGearGraphic.Attach(settings.transform, gearInk);
            Button collapse = HeaderControl(header, template, "ChatCollapse", "−", CollapseChat);
            collapse.GetComponent<LayoutElement>().preferredWidth = 48f;
            RefreshChatTabControls();
        }

        private static Button HeaderControl(Transform header, Transform template, string name,
            string caption, Action action)
        {
            Transform tab = Instantiate(template.gameObject, header, false).transform;
            tab.name = name;
            Animator animator = tab.GetComponent<Animator>();
            if (animator != null) animator.enabled = false;
            Transform selected = tab.Find("Selected");
            if (selected != null) selected.gameObject.SetActive(false);
            TextMeshProUGUI title = tab.Find("Title")?.GetComponent<TextMeshProUGUI>();
            if (title != null) { title.text = caption; title.fontSize = 26f; }
            LayoutElement width = tab.GetComponent<LayoutElement>();
            if (width == null) width = tab.gameObject.AddComponent<LayoutElement>();
            width.minWidth = 0f;
            width.preferredWidth = 34f;
            width.flexibleWidth = 0f;
            Button button = tab.GetComponent<Button>();
            button.onClick = new Button.ButtonClickedEvent();
            button.onClick.AddListener(() => action());
            return button;
        }

        private void RefreshChatTabControls()
        {
            RefreshMobileChannelTitle();
            if (_tabs[0] == null) return;
            for (int slot = 0; slot < _tabs.Length; slot++)
            {
                int viewIndex = slot == 0 ? 0 : _pageStart + slot;
                Button tab = _tabs[slot];
                bool visible = viewIndex < _views.Count;
                tab.gameObject.SetActive(visible);
                if (!visible) continue;
                ChatView view = _views[viewIndex];
                tab.name = "Channel_" + view.Id;
                TextMeshProUGUI title = tab.transform.Find("Title")?.GetComponent<TextMeshProUGUI>();
                if (title != null) title.text = view.Title.Length > 8
                    ? view.Title.Substring(0, 7) + "…" : view.Title;
                Transform selected = tab.transform.Find("Selected");
                if (selected != null) selected.gameObject.SetActive(viewIndex == _selected);
            }
            if (_tabPrevious != null) _tabPrevious.interactable = _pageStart > 0;
            if (_tabNext != null) _tabNext.interactable = _pageStart + 5 < _views.Count - 1;
        }

        private void BuildChatSettings()
        {
            _settingsPanel = new GameObject("ChatSettingsPanel", typeof(RectTransform),
                typeof(CanvasRenderer), typeof(Image));
            _settingsPanel.transform.SetParent(_panel.transform, false);
            RectTransform rect = (RectTransform)_settingsPanel.transform;
            rect.anchorMin = rect.anchorMax = new Vector2(0f, 0f);
            rect.pivot = Vector2.zero;
            rect.anchoredPosition = Vector2.zero;
            rect.sizeDelta = new Vector2(600f, 420f);
            Image background = _settingsPanel.GetComponent<Image>();
            background.sprite = RoaUiPalette.Plate();
            background.type = Image.Type.Sliced;
            background.color = RoaUiPalette.CanvasBg;
            var headerBand = new GameObject("HeaderBand", typeof(RectTransform),
                typeof(CanvasRenderer), typeof(Image));
            headerBand.transform.SetParent(_settingsPanel.transform, false);
            RectTransform bandRect = (RectTransform)headerBand.transform;
            bandRect.anchorMin = bandRect.anchorMax = Vector2.zero;
            bandRect.pivot = Vector2.zero;
            bandRect.anchoredPosition = new Vector2(10f, 360f);
            bandRect.sizeDelta = new Vector2(580f, 52f);
            Image bandImage = headerBand.GetComponent<Image>();
            bandImage.sprite = RoaUiPalette.Plate();
            bandImage.type = Image.Type.Sliced;
            bandImage.color = RoaUiPalette.PanelBg;
            bandImage.raycastTarget = false;
            SettingsText("Title", "НАСТРОЙКИ ЧАТА", 26, 20f, 377f, 480f, 34f);
            SettingsButton("Close", "×", 25, 536f, 373f, 44f, 38f,
                CloseChatSettings, false);
            _settingsStatus = SettingsText("Status", "", 16, 20f, 51f, 560f, 24f);
            _settingsViewTitle = SettingsText("ViewTitle", "", 23, 94f, 328f, 412f, 32f);
            SettingsButton("ViewPrevious", "‹", 25, 20f, 326f, 55f, 34f,
                () => SelectSettingsView(-1), true);
            SettingsButton("ViewNext", "›", 25, 525f, 326f, 55f, 34f,
                () => SelectSettingsView(1), true);
            _sendChannelButton = SettingsButton("SendTarget", "", 18, 20f, 282f,
                310f, 36f, CycleSendChannel, true);
            _renameButton = SettingsButton("Rename", "Переименовать", 18, 348f, 282f, 232f, 36f,
                () => OpenSettingsPrompt("rename"), true);
            for (int i = 0; i < _channelButtons.Length; i++)
            {
                int index = i;
                _channelButtons[i] = SettingsButton("Feed:" + i, "", 17,
                    20f + (i % 2) * 285f, 243f - (i / 2) * 31f, 270f, 27f,
                    () => ToggleViewChannel(index), true);
            }
            SettingsButton("NewView", "Новая вкладка", 17, 20f, 12f, 180f, 34f,
                () => OpenSettingsPrompt("view"), true);
            SettingsButton("JoinRoom", "Именованный канал", 17, 210f, 12f, 190f, 34f,
                () => OpenSettingsPrompt("room"), true);
            _removeViewButton = SettingsButton("RemoveView", "Удалить вкладку", 17, 410f, 12f, 170f, 34f,
                RemoveSelectedView, true);
            _settingsPromptTitle = SettingsText("PromptTitle", "", 23, 20f, 258f, 560f, 42f);
            _settingsPromptObjects.Add(_settingsPromptTitle.gameObject);
            GameObject inputObject = Instantiate(_input.gameObject, _settingsPanel.transform, false);
            inputObject.name = "ChatSettingsInput";
            _settingsActionInput = inputObject.GetComponent<TMP_InputField>();
            _settingsActionInput.onSubmit = new TMP_InputField.SubmitEvent();
            _settingsActionInput.characterLimit = 24;
            StyleChatControl(_settingsActionInput);
            _settingsActionInput.textComponent.color = RoaUiPalette.InkPrimary;
            if (_settingsActionInput.placeholder is TMP_Text placeholder)
                placeholder.color = RoaUiPalette.InkLabel;
            Transform icon = inputObject.transform.Find("ICON");
            if (icon != null) icon.gameObject.SetActive(false);
            RectTransform inputRect = (RectTransform)inputObject.transform;
            inputRect.anchorMin = inputRect.anchorMax = Vector2.zero;
            inputRect.pivot = Vector2.zero;
            inputRect.anchoredPosition = new Vector2(20f, 170f);
            inputRect.sizeDelta = new Vector2(560f, 58f);
            _settingsPromptObjects.Add(inputObject);
            SettingsButton("PromptConfirm", "Подтвердить", 19, 20f, 107f, 260f, 44f,
                ConfirmSettingsPrompt, false, true);
            SettingsButton("PromptCancel", "Назад", 19, 320f, 107f, 260f, 44f,
                () => ShowSettingsMode(false), false, true);
            _settingsPanel.SetActive(false);
        }

        private TextMeshProUGUI SettingsText(string name, string value, int size,
            float x, float y, float width, float height)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(CanvasRenderer),
                typeof(TextMeshProUGUI));
            go.transform.SetParent(_settingsPanel.transform, false);
            RectTransform rect = (RectTransform)go.transform;
            rect.anchorMin = rect.anchorMax = Vector2.zero;
            rect.pivot = Vector2.zero;
            rect.anchoredPosition = new Vector2(x, y);
            rect.sizeDelta = new Vector2(width, height);
            TextMeshProUGUI label = go.GetComponent<TextMeshProUGUI>();
            label.text = value;
            label.fontSize = size;
            label.color = name == "Title" || name == "PromptTitle"
                ? RoaUiPalette.Accent : RoaUiPalette.InkPrimary;
            label.raycastTarget = false;
            label.textWrappingMode = TextWrappingModes.NoWrap;
            return label;
        }

        private Button SettingsButton(string name, string caption, int size,
            float x, float y, float width, float height, Action action,
            bool manage, bool prompt = false)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(CanvasRenderer),
                typeof(Image), typeof(Button));
            go.transform.SetParent(_settingsPanel.transform, false);
            RectTransform rect = (RectTransform)go.transform;
            rect.anchorMin = rect.anchorMax = Vector2.zero;
            rect.pivot = Vector2.zero;
            rect.anchoredPosition = new Vector2(x, y);
            rect.sizeDelta = new Vector2(width, height);
            Image background = go.GetComponent<Image>();
            Button button = go.GetComponent<Button>();
            StyleChatControl(button);
            button.onClick.AddListener(() => action());
            var text = new GameObject("Title", typeof(RectTransform), typeof(CanvasRenderer),
                typeof(TextMeshProUGUI));
            text.transform.SetParent(go.transform, false);
            RectTransform labelRect = (RectTransform)text.transform;
            labelRect.anchorMin = Vector2.zero;
            labelRect.anchorMax = Vector2.one;
            labelRect.offsetMin = Vector2.zero;
            labelRect.offsetMax = Vector2.zero;
            TextMeshProUGUI label = text.GetComponent<TextMeshProUGUI>();
            label.text = caption;
            label.fontSize = size;
            label.alignment = TextAlignmentOptions.Center;
            label.color = RoaUiPalette.InkPrimary;
            label.raycastTarget = false;
            if (manage) _settingsManageObjects.Add(go);
            if (prompt) _settingsPromptObjects.Add(go);
            return button;
        }

        private static void CopyChatImage(Image source, Image target)
        {
            target.sprite = source.sprite;
            target.type = source.type;
            target.preserveAspect = source.preserveAspect;
            target.pixelsPerUnitMultiplier = source.pixelsPerUnitMultiplier;
        }

        private void OpenChatSettings()
        {
            if (_settingsPanel == null) return;
            if (_input != null) _input.DeactivateInputField();
            _chatBackdropStates.Clear();
            foreach (Transform child in _panel.transform)
            {
                if (child.gameObject == _settingsPanel) continue;
                _chatBackdropStates.Add(new KeyValuePair<GameObject, bool>(
                    child.gameObject, child.gameObject.activeSelf));
                child.gameObject.SetActive(false);
            }
            _settingsPanel.SetActive(true);
            ShowSettingsMode(false);
        }

        private void CloseChatSettings()
        {
            if (_chatLayoutCanvas != null && _chatLayoutCanvas.sortingOrder != 32)
                _chatLayoutCanvas.sortingOrder = 32;
            if (_settingsPanel != null) _settingsPanel.SetActive(false);
            if (_settingsActionInput != null) _settingsActionInput.DeactivateInputField();
            foreach (KeyValuePair<GameObject, bool> entry in _chatBackdropStates)
                if (entry.Key != null) entry.Key.SetActive(entry.Value);
            _chatBackdropStates.Clear();
            if (_content != null) SelectChannel(_selected);
        }

        private void ShowSettingsMode(bool prompt)
        {
            _chatPanelLayoutDirty = true;
            if (!prompt && _settingsActionInput.isFocused) _settingsActionInput.DeactivateInputField();
            foreach (GameObject go in _settingsManageObjects) go.SetActive(!prompt);
            foreach (GameObject go in _settingsPromptObjects) go.SetActive(prompt);
            _settingsViewTitle.gameObject.SetActive(!prompt);
            _settingsStatus.text = string.Empty;
            if (!prompt) RefreshChatSettings();
        }

        private void OpenSettingsPrompt(string mode)
        {
            _promptMode = mode;
            _settingsPromptTitle.text = mode == "view" ? "НОВАЯ ВКЛАДКА"
                : mode == "room" ? "СОЗДАТЬ ИЛИ ОТКРЫТЬ КАНАЛ ПО НАЗВАНИЮ"
                : "НОВОЕ НАЗВАНИЕ ВКЛАДКИ";
            _settingsActionInput.text = mode == "rename" ? CurrentView.Title : string.Empty;
            ShowSettingsMode(true);
            _settingsActionInput.Select();
            _settingsActionInput.ActivateInputField();
        }

        private void ConfirmSettingsPrompt()
        {
            string name = CleanViewTitle(_settingsActionInput.text);
            if (name.Length < 3) { SetChatSettingsStatus("Нужно не менее трёх символов."); return; }
            if (_promptMode == "room")
            {
                if (CountViews(false) >= MaxNamedChannels) {
                    SetChatSettingsStatus("Доступно не более пяти именованных каналов."); return;
                }
                JoinNamedChannel(name, true);
                return;
            }
            if (_promptMode == "view")
            {
                if (CountViews(true) >= MaxFilterViews) {
                    SetChatSettingsStatus("Доступно не более трёх своих вкладок."); return;
                }
                var view = new ChatView { Id = "filter:" + Guid.NewGuid().ToString("N"),
                    Title = name, SendChannel = "world", IsFilter = true };
                view.Channels.Add("world");
                view.Channels.Add("local");
                _views.Add(view);
                SaveChatViews();
                SelectChannel(_views.Count - 1);
                ShowSettingsMode(false);
            }
            else if (_promptMode == "rename" && CurrentView.IsFilter)
            {
                CurrentView.Title = name;
                SaveChatViews();
                RefreshChatTabControls();
                ShowSettingsMode(false);
            }
        }

        private void SetChatSettingsStatus(string value)
        {
            if (_settingsStatus != null)
            {
                _chatPanelLayoutDirty |= string.IsNullOrEmpty(_settingsStatus.text) != string.IsNullOrEmpty(value);
                _settingsStatus.text = value ?? string.Empty;
            }
            else if (_status != null) _status.text = value ?? string.Empty;
        }

        private void SelectSettingsView(int direction)
        {
            SelectChannel((_selected + direction + _views.Count) % _views.Count);
            RefreshChatSettings();
        }

        private void RefreshChatSettings()
        {
            if (_settingsPanel == null || !_settingsPanel.activeSelf) return;
            ChatView view = CurrentView;
            _settingsViewTitle.text = view.Title + (view.IsNamed ? " · именованный" : "");
            if (_renameButton != null) _renameButton.interactable = view.IsFilter;
            if (_removeViewButton != null) _removeViewButton.interactable = view.IsFilter || view.IsNamed;
            TextMeshProUGUI sendLabel = _sendChannelButton?.GetComponentInChildren<TextMeshProUGUI>();
            if (sendLabel != null) sendLabel.text = view.Id == "system" ? "Только чтение"
                : "Отправка: " + (string.IsNullOrEmpty(view.SendChannel)
                    ? "выберите канал" : ChatChannelLabel(view.SendChannel)) + " ›";
            _sendChannelButton.interactable = view.Id != "system";
            int oldOptionCount = _channelOptions.Count;
            _channelOptions.Clear();
            _channelOptions.AddRange(ChannelIds);
            foreach (ChatView named in _views)
                if (named.IsNamed) _channelOptions.Add(named.Id);
            _chatPanelLayoutDirty |= oldOptionCount != _channelOptions.Count;
            for (int i = 0; i < _channelButtons.Length; i++)
            {
                Button button = _channelButtons[i];
                bool visible = i < _channelOptions.Count;
                button.gameObject.SetActive(visible);
                if (!visible) continue;
                string channel = _channelOptions[i];
                button.interactable = view.Id != "system" || channel != "system";
                TextMeshProUGUI label = button.GetComponentInChildren<TextMeshProUGUI>();
                if (label != null) label.text = (view.Channels.Contains(channel) ? "[x] " : "[ ] ")
                    + ChatChannelLabel(channel);
            }
        }

        private void ToggleViewChannel(int option)
        {
            if (option < 0 || option >= _channelOptions.Count) return;
            string channel = _channelOptions[option];
            ChatView view = CurrentView;
            if (view.Id == "system" && channel == "system") return;
            if (view.Channels.Contains(channel))
            {
                if (view.Channels.Count == 1) {
                    SetChatSettingsStatus("Вкладке нужен хотя бы один канал."); return;
                }
                view.Channels.Remove(channel);
            }
            else view.Channels.Add(channel);
            NormalizeSendChannel(view);
            SaveChatViews();
            SelectChannel(_selected);
            RefreshChatSettings();
        }

        private void CycleSendChannel()
        {
            ChatView view = CurrentView;
            var candidates = new List<string>();
            foreach (string option in _channelOptions)
                if (option != "system" && view.Channels.Contains(option)) candidates.Add(option);
            if (candidates.Count == 0) return;
            int index = candidates.IndexOf(view.SendChannel);
            view.SendChannel = candidates[(index + 1) % candidates.Count];
            SaveChatViews();
            SelectChannel(_selected);
            RefreshChatSettings();
        }

        private void RemoveSelectedView()
        {
            ChatView view = CurrentView;
            if (!view.IsFilter && !view.IsNamed) {
                SetChatSettingsStatus("Стандартную вкладку удалить нельзя."); return;
            }
            if (view.IsNamed && _joinedCustom.Contains(view.Id) && _socket != null)
                _socket.EmitWithAck("chatCustomLeave", new { id = view.Id }, _ => { });
            _joinedCustom.Remove(view.Id);
            _views.Remove(view);
            foreach (ChatView other in _views)
            {
                other.Channels.Remove(view.Id);
                if (other.Channels.Count == 0) other.Channels.Add("world");
                NormalizeSendChannel(other);
            }
            SaveChatViews();
            SelectChannel(Mathf.Clamp(_selected, 0, _views.Count - 1));
            RefreshChatSettings();
        }
    }

    // Both settings buttons draw the gear without a font glyph.
    internal sealed class RoaChatGearGraphic : MaskableGraphic
    {
        public static void Attach(Transform parent, Color ink)
        {
            var icon = new GameObject("GearIcon", typeof(RectTransform),
                typeof(CanvasRenderer), typeof(RoaChatGearGraphic));
            icon.transform.SetParent(parent, false);
            RectTransform rect = (RectTransform)icon.transform;
            rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0.5f, 0.5f);
            rect.anchoredPosition = Vector2.zero;
            rect.sizeDelta = new Vector2(26f, 26f);
            RoaChatGearGraphic graphic = icon.GetComponent<RoaChatGearGraphic>();
            graphic.color = ink;
            graphic.raycastTarget = false;
        }

        protected override void OnPopulateMesh(VertexHelper mesh)
        {
            mesh.Clear();
            const int steps = 32;
            Vector2 center = rectTransform.rect.center;
            float outer = Mathf.Min(rectTransform.rect.width, rectTransform.rect.height) * 0.5f;
            float inner = outer * 0.34f;
            for (int i = 0; i < steps; i++)
            {
                float angle = (i * Mathf.PI * 2f / steps) - Mathf.PI * 0.5f;
                float radius = outer * ((i % 4 == 1 || i % 4 == 2) ? 1f : 0.76f);
                Vector2 direction = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle));
                mesh.AddVert(center + direction * radius, color, Vector2.zero);
                mesh.AddVert(center + direction * inner, color, Vector2.zero);
            }
            for (int i = 0; i < steps; i++)
            {
                int current = i * 2;
                int next = ((i + 1) % steps) * 2;
                mesh.AddTriangle(current, next, current + 1);
                mesh.AddTriangle(next, next + 1, current + 1);
            }
        }
    }
}
