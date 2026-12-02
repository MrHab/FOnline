using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace RealmOfAshes.Game
{
    public sealed partial class RoaChatCanvas
    {
        private Matrix4x4 _chatQuickbarMatrix;
        private Rect _chatQuickbarLocal;
        private Image _chatMobileBodyImage;
        private Sprite _chatNativeBodySprite;
        private Material _chatNativeBodyMaterial;
        private Image.Type _chatNativeBodyType;
        private Color _chatNativeBodyColor;
        private Color _chatNativeMessageInk;
        private Color _chatNativeInputInk;
        private Color _chatNativePlaceholderInk;
        private Color _chatNativeStatusInk;
        private bool _chatNativeInkReady;


        private Canvas _chatLayoutCanvas;
        private RectTransform _chatNativeHeader;
        private RectTransform _chatInputArea;
        private RectTransform _chatSendIcon;
        private bool _chatPanelLayoutDirty = true;
        private bool _chatLayoutValid;
        private bool _chatLayoutMobile;
        private bool _chatLayoutSettings;
        private bool _chatLayoutInput;
        private int _chatLayoutSelected;
        private Vector2Int _chatLayoutScreen;
        private Rect _chatLayoutSafe;
        private float _chatLayoutRatio;
        private float _chatLayoutScale;
        private float _chatLayoutBottom;
        private bool _chatLauncherValid;
        private bool _chatLauncherMobile;
        private Vector2Int _chatLauncherScreen;
        private Rect _chatLauncherSafe;
        private float _chatLauncherRatio;
        private float _chatLauncherScale;
        private float _chatLauncherBottom;
        private void EnsureChatLayoutReferences()
        {
            if (_chatLayoutCanvas != null)
                return;
            _chatLayoutCanvas = _canvasObject.GetComponent<Canvas>();
            _chatNativeHeader = _panel.transform.Find("Header") as RectTransform;
            _chatInputArea = _input.transform.Find("Input_Area") as RectTransform;
            _chatSendIcon = _input.transform.Find("ICON") as RectTransform;
            CaptureChatNativeInk();
        }

        private float CurrentChatBaseline(bool mobile)
        {
            float bottom = RoaHudCanvas.QuickbarFocusPosition(mobile, RoaHudCanvas.HudFocusMode.Detailed).y;
            RectTransform quickbar = _bootstrap?.HudCanvas?.QuickbarRect;
            var parent = _panel.transform.parent as RectTransform;
            if (quickbar != null && parent != null)
                bottom = parent.InverseTransformPoint(quickbar.TransformPoint(new Vector3(0f, quickbar.rect.yMin, 0f))).y - parent.rect.yMin;
            return bottom;
        }

        private bool ChatPanelNeedsLayout(bool mobile, bool settingsOpen)
        {
            Vector2Int screen = new Vector2Int(Screen.width, Screen.height);
            Rect safe = Screen.safeArea;
            float ratio = RoaUiViewport.PixelsPerCssPixel(_chatLayoutCanvas);
            float scale = Mathf.Max(.01f, _chatLayoutCanvas.scaleFactor);
            bool input = CanSendCurrentView();
            RectTransform quickbar = _bootstrap?.HudCanvas?.QuickbarRect;
            Matrix4x4 matrix = quickbar != null ? quickbar.localToWorldMatrix : Matrix4x4.identity;
            Rect local = quickbar != null ? quickbar.rect : Rect.zero;
            Rect settingsSafe = mobile && settingsOpen ? SettingsAvailableArea(safe) : safe;
            bool same = _settingsAvailable == settingsSafe && _chatLayoutValid && _chatLayoutScreen == screen && _chatLayoutSafe == safe && _chatLayoutRatio == ratio && _chatLayoutScale == scale && _chatLayoutMobile == mobile && _chatLayoutSettings == settingsOpen && _chatLayoutInput == input && _chatLayoutSelected == _selected && _chatQuickbarMatrix == matrix && _chatQuickbarLocal == local;
            if (same && !_chatPanelLayoutDirty)
                return false;
            _chatLayoutValid = true;
            _chatPanelLayoutDirty = false;
            _chatLayoutScreen = screen;
            _chatLayoutSafe = safe;
            _settingsAvailable = settingsSafe;
            _chatLayoutRatio = ratio;
            _chatLayoutScale = scale;
            _chatLayoutMobile = mobile;
            _chatLayoutSettings = settingsOpen;
            _chatLayoutInput = input;
            _chatLayoutSelected = _selected;
            _chatLayoutBottom = CurrentChatBaseline(mobile);
            _chatQuickbarMatrix = matrix;
            _chatQuickbarLocal = local;
            return true;
        }

        private Image _bubble;
        private Image _previewShadow;
        private readonly Text[] _previewNames = new Text[2];
        private float _previewArt;
        private readonly float[] _previewWidths = new float[2];
        private float _previewUntil;
        private string _previewPrevious, _previewLast;
        private Text[] _previewRows;
        private readonly string[] _renderedPreview = new string[2];
        private void RefreshTouchPreview(bool visible)
        {
            if (_previewRows == null) return;
            float fade = Mathf.Clamp01(_previewUntil - Time.unscaledTime);
            bool preview = visible && _launcherObject.activeInHierarchy && fade > 0f && _previewLast != null;
            _previewShadow.gameObject.SetActive(preview);
            _previewShadow.canvasRenderer.SetAlpha(fade);
            for (int i = 0; i < _previewRows.Length; i++)
            {
                string line = i == 0 ? _previewPrevious ?? _previewLast : _previewPrevious != null ? _previewLast : null;
                var row = _previewRows[i];
                bool show = visible && _launcherObject.activeInHierarchy && fade > 0f && !string.IsNullOrEmpty(line);
                row.gameObject.SetActive(show);
                _previewNames[i].gameObject.SetActive(show);
                if (!show) continue;
                row.canvasRenderer.SetAlpha(fade);
                _previewNames[i].canvasRenderer.SetAlpha(fade);
                if (_renderedPreview[i] == line) continue;
                int split = line.IndexOf(": ", System.StringComparison.Ordinal);
                Text sender = _previewNames[i];
                RoaUiFont.FitSingleLine(sender, split < 0 ? string.Empty : line.Substring(0, split + 1));
                float indent = sender.preferredWidth * sender.rectTransform.localScale.x + 6f * _previewArt;
                row.rectTransform.anchoredPosition = sender.rectTransform.anchoredPosition + Vector2.right * indent;
                row.rectTransform.sizeDelta = new Vector2((378f * _previewArt - indent) * 2f, 76f * _previewArt);
                RoaUiFont.FitSingleLine(row, split < 0 ? line : line.Substring(split + 2));
                _previewWidths[i] = indent + row.preferredWidth * row.rectTransform.localScale.x;
                _renderedPreview[i] = line;
            }
            if (preview)
            {
                bool twoLines = _previewRows[1].gameObject.activeSelf;
                float inkWidth = Mathf.Max(_previewWidths[0], twoLines ? _previewWidths[1] : 0f);
                _previewShadow.rectTransform.sizeDelta = new Vector2(inkWidth + 126f * _previewArt,
                    (twoLines ? 116f : 82f) * _previewArt);
            }
        }

        private void ApplyChatLauncherLayout(bool mobile)
        {
            if (_launcherRect == null || !_launcherObject.activeSelf)
                return;
            Vector2Int screen = new Vector2Int(Screen.width, Screen.height);
            Rect safe = Screen.safeArea;
            float scale = Mathf.Max(.01f, _launcherCanvas.scaleFactor);
            float ratio = RoaUiViewport.PixelsPerCssPixel(_launcherCanvas);
            float bottom = mobile ? 0f : CurrentChatBaseline(false);
            if (_chatLauncherValid && _chatLauncherMobile == mobile && _chatLauncherScreen == screen && _chatLauncherSafe == safe && _chatLauncherScale == scale && _chatLauncherRatio == ratio && _chatLauncherBottom == bottom)
                return;
            _chatLauncherValid = true;
            _chatLauncherMobile = mobile;
            _chatLauncherScreen = screen;
            _chatLauncherSafe = safe;
            _chatLauncherScale = scale;
            _chatLauncherRatio = ratio;
            _chatLauncherBottom = bottom;
            if (mobile)
            {
                float unit = ratio / scale;
                float art = RoaTouchSkin.CanvasUnit(_launcherCanvas);
                _previewArt = art;
                _launcherRect.localScale = Vector3.one;
                _launcherRect.anchorMin = _launcherRect.anchorMax = new Vector2(0f, 1f);
                _launcherRect.pivot = new Vector2(0f, 1f);
                _launcherRect.sizeDelta = Vector2.one * 44f * unit;
                _launcherRect.anchoredPosition = new Vector2(safe.xMin, safe.yMax - Screen.height) / scale
                    + new Vector2(15f, -96f) * art;
                if (_bubble == null)
                    _bubble = RoaTouchSkin.Plate(_launcherRect, "chat");
                _bubble.gameObject.SetActive(true);
                foreach (var image in _launcherRect.GetComponentsInChildren<Image>(true))
                    image.canvasRenderer.SetAlpha(image == _bubble ? 1f : 0f);
                var bubble = _bubble.rectTransform;
                bubble.anchorMin = bubble.anchorMax = bubble.pivot = new Vector2(0f,1f);
                bubble.anchoredPosition = new Vector2(14f,-18f) * art;
                bubble.sizeDelta = new Vector2(42f,39f) * art;
                bubble.localScale = Vector3.one;
                RoaTouchSkin.SnapFace(bubble);
                if (_launcherLabel != null)
                {
                    _launcherLabel.enabled = false;
                    _launcherLabel.fontSize = 12f * unit;
                    if (_previewRows == null)
                    {
                        _previewRows = new Text[2];
                        _previewShadow = RoaTouchSkin.Plate((RectTransform)_launcherObject.transform, "chat-shadow");
                        _previewShadow.transform.SetAsFirstSibling();
                        for (int i = 0; i < 2; i++)
                        {
                            var lineObject = new GameObject("Preview" + i, typeof(RectTransform), typeof(CanvasRenderer));
                            lineObject.transform.SetParent(_launcherObject.transform, false);
                            var row = lineObject.AddComponent<Text>();
                            row.font = RoaUiFont.Default;
                            row.color = RoaTouchSkin.Ink;
                            row.supportRichText = false;
                            row.raycastTarget = false;
                            row.alignment = TextAnchor.MiddleLeft;
                            row.horizontalOverflow = HorizontalWrapMode.Overflow;
                            row.verticalOverflow = VerticalWrapMode.Overflow;
                            var shadow = lineObject.AddComponent<Shadow>();
                            shadow.effectColor = new Color(.035f, .045f, .045f, .8f);
                            shadow.effectDistance = new Vector2(1f, -1f);
                            _previewRows[i] = row;
                            _previewNames[i] = Instantiate(row, row.transform.parent, false);
                            _previewNames[i].name = "Sender" + i;
                            _previewNames[i].color = new Color32(158,216,154,255);
                        }
                    }
                    var shade = _previewShadow.rectTransform;
                    shade.anchorMin = shade.anchorMax = shade.pivot = new Vector2(0f,1f);
                    shade.anchoredPosition = _launcherRect.anchoredPosition + new Vector2(-15f, 14f) * art;
                    for (int i = 0; i < 2; i++)
                    {
                        foreach (Text row in new[] { _previewNames[i], _previewRows[i] })
                        {
                            var rect = row.rectTransform;
                            rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0f,1f);
                            rect.anchoredPosition = _launcherRect.anchoredPosition + new Vector2(78f, -9.5f - i * 34f) * art;
                            rect.localScale = Vector3.one * .5f;
                            rect.sizeDelta = new Vector2(260f, 76f) * art;
                            row.fontSize = Mathf.RoundToInt(52f * art);
                        }
                        _renderedPreview[i] = null;
                    }
                }
            }
            else
            {
                if (_bubble != null)
                {
                    _bubble.gameObject.SetActive(false);
                    foreach (var image in _launcherRect.GetComponentsInChildren<Image>(true))
                        image.canvasRenderer.SetAlpha(1f);
                }
                if (_launcherLabel != null) _launcherLabel.enabled = true;
                _launcherRect.anchorMin = _launcherRect.anchorMax = _launcherRect.pivot = Vector2.zero;
                _launcherRect.localScale = Vector3.one * .55f;
                _launcherRect.sizeDelta = new Vector2(180f, 72f);
                if (_launcherLabel != null)
                    _launcherLabel.fontSize = 18f;
                _launcherRect.anchoredPosition = new Vector2(14f, bottom);
            }
        }

        private RectTransform _mobileChatHeader;
        private TextMeshProUGUI _mobileChannelTitle;
        private readonly Button[] _mobileHeaderButtons = new Button[4];
        private readonly List<ChatRectState> _desktopChatRects = new List<ChatRectState>();
        private bool _mobileChatPanelActive;
        private bool _chatLastMobile;
        private float _chatLastWidth = -1f;
        private float _chatInputFont;
        private float _chatPlaceholderFont;
        private TextMeshProUGUI _chatPlaceholder;
        private readonly struct ChatRectState
        {
            private readonly RectTransform _rect;
            private readonly Vector2 _min, _max, _pivot, _size;
            private readonly Vector3 _position, _scale;
            public ChatRectState(RectTransform rect)
            {
                _rect = rect;
                _min = rect.anchorMin;
                _max = rect.anchorMax;
                _pivot = rect.pivot;
                _size = rect.sizeDelta;
                _position = rect.anchoredPosition3D;
                _scale = rect.localScale;
            }

            public void Restore()
            {
                if (!_rect)
                    return;
                _rect.anchorMin = _min;
                _rect.anchorMax = _max;
                _rect.pivot = _pivot;
                _rect.sizeDelta = _size;
                _rect.anchoredPosition3D = _position;
                _rect.localScale = _scale;
            }
        }

        private void BuildMobileChatHeader()
        {
            if (_mobileChatHeader != null)
                return;
            var go = new GameObject("MobileChatHeader", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
            go.transform.SetParent(_panel.transform, false);
            _mobileChatHeader = (RectTransform)go.transform;
            var background = go.GetComponent<Image>();
            background.sprite = RoaUiPalette.Plate();
            background.type = Image.Type.Sliced;
            background.color = RoaUiPalette.PanelBg;
            background.raycastTarget = false;
            var title = new GameObject("CurrentChannel", typeof(RectTransform), typeof(CanvasRenderer), typeof(TextMeshProUGUI));
            title.transform.SetParent(go.transform, false);
            _mobileChannelTitle = title.GetComponent<TextMeshProUGUI>();
            _mobileChannelTitle.fontSize = 14f;
            _mobileChannelTitle.color = RoaUiPalette.Accent;
            _mobileChannelTitle.raycastTarget = false;
            _mobileChannelTitle.enableAutoSizing = false;
            _mobileChannelTitle.textWrappingMode = TextWrappingModes.Normal;
            _mobileChannelTitle.alignment = TextAlignmentOptions.TopLeft;
            var template = _tabs[0].transform;
            _mobileHeaderButtons[0] = HeaderControl(go.transform, template, "MobileChatPrevious", "‹", () => SelectMobileChannel(-1));
            _mobileHeaderButtons[1] = HeaderControl(go.transform, template, "MobileChatNext", "›", () => SelectMobileChannel(1));
            _mobileHeaderButtons[2] = HeaderControl(go.transform, template, "MobileChatSettings", "Параметры", OpenChatSettings);
            _mobileHeaderButtons[3] = HeaderControl(go.transform, template, "MobileChatCollapse", "Свернуть", CollapseChat);
            foreach (var button in _mobileHeaderButtons)
            {
                StyleChatControl(button);
                var label = button.transform.Find("Title").GetComponent<TextMeshProUGUI>();
                label.enableAutoSizing = false;
                label.fontSize = 14f;
                label.color = RoaUiPalette.InkPrimary;
                label.alignment = TextAlignmentOptions.Center;
                label.raycastTarget = false;
                label.rectTransform.anchorMin = Vector2.zero;
                label.rectTransform.anchorMax = Vector2.one;
                label.rectTransform.offsetMin = label.rectTransform.offsetMax = Vector2.zero;
                label.rectTransform.localScale = Vector3.one;
            }

            _mobileHeaderButtons[0].GetComponentInChildren<TextMeshProUGUI>().fontSize = 26f;
            _mobileHeaderButtons[1].GetComponentInChildren<TextMeshProUGUI>().fontSize = 26f;
            RoaApocalypseTmpFonts.Apply(go);
            _desktopChatRects.Add(new ChatRectState((RectTransform)_scroll.transform));
            _desktopChatRects.Add(new ChatRectState((RectTransform)_input.transform));
            _desktopChatRects.Add(new ChatRectState(_status.rectTransform));
            var inputArea = _chatInputArea as RectTransform;
            var send = _chatSendIcon as RectTransform;
            if (inputArea)
                _desktopChatRects.Add(new ChatRectState(inputArea));
            if (send)
                _desktopChatRects.Add(new ChatRectState(send));
            _chatInputFont = _input.textComponent.fontSize;
            _chatPlaceholder = _input.placeholder as TextMeshProUGUI;
            if (_chatPlaceholder)
                _chatPlaceholderFont = _chatPlaceholder.fontSize;
        }

        private void SelectMobileChannel(int direction)
        {
            EnsureChatViews();
            SelectChannel((_selected + direction + _views.Count) % _views.Count);
        }

        private void RefreshMobileChannelTitle()
        {
            if (_mobileChannelTitle == null)
                return;
            var view = CurrentView;
            string title = view.Title;
            if (view.Id == "local" && title == "Лок.")
                title = "Локальный";
            else if (view.Id == "faction" && title == "Фрак.")
                title = "Фракция";
            else if (view.Id == "group" && title == "Груп.")
                title = "Группа";
            _mobileChannelTitle.text = title;
            _mobileHeaderButtons[0].interactable = _mobileHeaderButtons[1].interactable = _views.Count > 1;
        }

        private bool ApplyMobileChatPanel(bool mobile, bool settingsOpen, RectTransform panel)
        {
            bool compact = mobile && !settingsOpen;
            if (mobile && _mobileChatHeader == null)
                BuildMobileChatHeader();
            bool changed = compact != _mobileChatPanelActive;
            if (_mobileChatHeader != null)
                _mobileChatHeader.gameObject.SetActive(compact);
            if (changed)
            {
                _mobileChatPanelActive = compact;
                if (!compact)
                {
                    ApplyChatFieldPalette(false);
                    foreach (var state in _desktopChatRects)
                        state.Restore();
                    if (_input.textComponent)
                        _input.textComponent.fontSize = _chatInputFont;
                    if (_chatPlaceholder)
                        _chatPlaceholder.fontSize = _chatPlaceholderFont;
                    _status.fontSize = 20f;
                }

                RefreshRows();
            }

            var oldHeader = _chatNativeHeader;
            if (oldHeader != null && !settingsOpen)
                oldHeader.gameObject.SetActive(!compact);
            if (_chatLastMobile && !mobile)
            {
                EnsureSelectedPage();
                RefreshChatTabControls();
            }

            _chatLastMobile = mobile;
            if (mobile && settingsOpen)
            {
                LayoutTouchSettings(panel);
                return true;
            }
            if (_settingsTouchActive) RestoreSettingsGeometry();
            if (!compact)
                return false;
            LayoutCompactChatPanel(panel);
            return true;
        }

        private void ClampChatPanelToSafe(RectTransform panel)
        {
            var canvas = _chatLayoutCanvas;
            float scale = Mathf.Max(.01f, canvas.scaleFactor);
            float margin = 6f * RoaUiViewport.PixelsPerCssPixel(canvas) / scale;
            Rect safe = Screen.safeArea;
            Vector2 size = Vector2.Scale(panel.rect.size, panel.localScale);
            Vector2 p = panel.anchoredPosition;
            p.x = Mathf.Clamp(p.x, safe.xMin / scale + margin, safe.xMax / scale - size.x - margin);
            p.y = Mathf.Clamp(p.y, safe.yMin / scale + margin, safe.yMax / scale - size.y - margin);
            panel.anchoredPosition = p;
        }
        private static Rect ChatScreenBounds(RectTransform rect)
        {
            if (rect == null) return Rect.zero;
            Canvas canvas = rect.GetComponentInParent<Canvas>();
            Camera camera = canvas != null && canvas.renderMode != RenderMode.ScreenSpaceOverlay
                ? canvas.worldCamera : null;
            var corners = new Vector3[4];
            rect.GetWorldCorners(corners);
            Vector2 min = RectTransformUtility.WorldToScreenPoint(camera, corners[0]);
            Vector2 max = min;
            for (int i = 1; i < corners.Length; i++)
            {
                Vector2 point = RectTransformUtility.WorldToScreenPoint(camera, corners[i]);
                min = Vector2.Min(min, point);
                max = Vector2.Max(max, point);
            }
            return Rect.MinMaxRect(min.x, min.y, max.x, max.y);
        }

        private void CaptureChatNativeInk()
        {
            if (_chatNativeInkReady) return;
            _chatMobileBodyImage = _scroll.GetComponent<Image>();
            if (_chatMobileBodyImage != null)
            {
                _chatNativeBodySprite = _chatMobileBodyImage.sprite;
                _chatNativeBodyMaterial = _chatMobileBodyImage.material;
                _chatNativeBodyType = _chatMobileBodyImage.type;
                _chatNativeBodyColor = _chatMobileBodyImage.color;
            }
            TextMeshProUGUI row = _rowTemplate != null
                ? _rowTemplate.transform.Find("Label_Message")?.GetComponent<TextMeshProUGUI>() : null;
            _chatNativeMessageInk = row != null ? row.color : RoaUiPalette.InkPrimary;
            _chatNativeInputInk = _input.textComponent.color;
            var placeholder = _input.placeholder as TextMeshProUGUI;
            if (placeholder != null) _chatNativePlaceholderInk = placeholder.color;
            _chatNativeStatusInk = _status.color;
            _chatNativeInkReady = true;
        }

        private static void StyleChatControl(Selectable button)
        {
            Image fill = button.GetComponent<Image>();
            if (fill == null) fill = button.gameObject.AddComponent<Image>();
            foreach (Image image in button.GetComponentsInChildren<Image>(true))
                if (image != fill) image.enabled = false;
            fill.enabled = true;
            fill.sprite = RoaUiPalette.Plate();
            fill.type = Image.Type.Sliced;
            fill.material = null;
            fill.color = Color.white;
            fill.raycastTarget = true;
            button.targetGraphic = fill;
            button.transition = Selectable.Transition.ColorTint;
            ColorBlock colors = button.colors;
            colors.normalColor = RoaUiPalette.TileBg;
            colors.highlightedColor = RoaUiPalette.TileSelected;
            colors.pressedColor = RoaUiPalette.PanelBg;
            colors.selectedColor = RoaUiPalette.TileSelected;
            colors.disabledColor = RoaUiPalette.CanvasBg;
            button.colors = colors;
        }

        private void ApplyChatFieldPalette(bool compact)
        {
            CaptureChatNativeInk();
            if (_chatMobileBodyImage != null)
            {
                _chatMobileBodyImage.sprite = compact ? RoaUiPalette.Plate() : _chatNativeBodySprite;
                _chatMobileBodyImage.type = compact ? Image.Type.Sliced : _chatNativeBodyType;
                _chatMobileBodyImage.material = compact ? null : _chatNativeBodyMaterial;
                _chatMobileBodyImage.color = compact ? RoaUiPalette.CanvasBg : _chatNativeBodyColor;
            }
            _input.textComponent.color = compact ? RoaUiPalette.InkPrimary : _chatNativeInputInk;
            var placeholder = _input.placeholder as TextMeshProUGUI;
            if (placeholder != null)
                placeholder.color = compact ? RoaUiPalette.InkMuted : _chatNativePlaceholderInk;
            _status.color = compact ? RoaUiPalette.Accent : _chatNativeStatusInk;
        }

        private void LayoutCompactChatPanel(RectTransform panel)
        {
            float scale = _chatLayoutScale;
            float ratio = _chatLayoutRatio;
            float unit = ratio / scale;
            Rect safe = _chatLayoutSafe;
            Vector2 safeMin = safe.min / ratio;
            Vector2 safeMax = safe.max / ratio;
            RectTransform quickbar = _bootstrap?.HudCanvas?.QuickbarRect;
            Rect quick = ChatScreenBounds(quickbar);
            quick = new Rect(quick.position / ratio, quick.size / ratio);
            float left = safeMin.x + 8f;
            float bottom = safeMin.y + 6f;
            float available = quickbar != null ? quick.xMin - left - 8f : safe.width / ratio * .44f;
            bool aboveQuickbar = available < 220f;
            float width = Mathf.Min(320f, aboveQuickbar ? safe.width / ratio - 16f : available);
            if (aboveQuickbar) bottom = Mathf.Max(bottom, quick.yMax + 8f);
            float top = safeMax.y - 8f;
            RectTransform status = _bootstrap?.HudCanvas?.PlayerStatusRect;
            if (status != null)
            {
                Rect player = ChatScreenBounds(status);
                top = Mathf.Min(top, player.yMin / ratio - 8f);
            }
            float height = Mathf.Min(264f, Mathf.Max(0f, top - bottom));
            panel.localScale = Vector3.one * unit;
            panel.sizeDelta = new Vector2(width, height);
            panel.anchoredPosition = new Vector2(left, bottom) * unit;
            _mobileChatHeader.anchorMin = new Vector2(0f, 1f);
            _mobileChatHeader.anchorMax = new Vector2(0f, 1f);
            _mobileChatHeader.pivot = new Vector2(0f, 1f);
            _mobileChatHeader.anchoredPosition = Vector2.zero;
            _mobileChatHeader.sizeDelta = new Vector2(width, 100f);
            RectTransform title = _mobileChannelTitle.rectTransform;
            title.anchorMin = new Vector2(0f, 1f);
            title.anchorMax = new Vector2(0f, 1f);
            title.pivot = new Vector2(0f, 1f);
            title.anchoredPosition = new Vector2(52f, -4f);
            title.sizeDelta = new Vector2(width - 104f, 44f);
            _mobileChannelTitle.alignment = TextAlignmentOptions.Center;
            _mobileChannelTitle.overflowMode = TextOverflowModes.Ellipsis;
            _mobileChannelTitle.maxVisibleLines = 2;
            for (int i = 0; i < _mobileHeaderButtons.Length; i++)
            {
                var button = (RectTransform)_mobileHeaderButtons[i].transform;
                button.localScale = Vector3.one;
                button.anchorMin = new Vector2(0f, 1f);
                button.anchorMax = new Vector2(0f, 1f);
                button.pivot = new Vector2(0f, 1f);
                float w = i < 2 ? 44f : (width - 12f) * .5f;
                float x = i == 0 ? 4f : i == 1 ? width - 48f : i == 2 ? 4f : 8f + w;
                button.anchoredPosition = new Vector2(x, i < 2 ? -4f : -52f);
                button.sizeDelta = new Vector2(w, 44f);
            }
            bool input = CanSendCurrentView();
            var messages = (RectTransform)_scroll.transform;
            messages.anchorMin = Vector2.zero;
            messages.anchorMax = Vector2.one;
            messages.offsetMin = new Vector2(8f, input ? 68f : 20f);
            messages.offsetMax = new Vector2(-8f, -100f);
            var inputRect = (RectTransform)_input.transform;
            inputRect.anchorMin = Vector2.zero;
            inputRect.anchorMax = new Vector2(1f, 0f);
            inputRect.pivot = new Vector2(.5f, 0f);
            inputRect.anchoredPosition = Vector2.zero;
            inputRect.sizeDelta = new Vector2(0f, 48f);
            _input.textComponent.fontSize = 14f;
            if (_chatPlaceholder != null) _chatPlaceholder.fontSize = 14f;
            if (_chatInputArea != null)
            {
                _chatInputArea.offsetMin = new Vector2(8f, 0f);
                _chatInputArea.offsetMax = new Vector2(-48f, 0f);
            }
            if (_chatSendIcon != null)
            {
                _chatSendIcon.anchorMin = new Vector2(1f, 0f);
                _chatSendIcon.anchorMax = new Vector2(1f, 0f);
                _chatSendIcon.pivot = new Vector2(1f, 0f);
                _chatSendIcon.anchoredPosition = new Vector2(-2f, 2f);
                _chatSendIcon.sizeDelta = new Vector2(44f, 44f);
            }
            _status.rectTransform.anchoredPosition = new Vector2(8f, input ? 50f : 2f);
            _status.rectTransform.sizeDelta = new Vector2(width - 16f, 16f);
            _status.fontSize = 12f;
            ApplyChatFieldPalette(true);
            RefreshMobileChannelTitle();
            if (!Mathf.Approximately(width, _chatLastWidth))
            {
                _chatLastWidth = width;
                RefreshRows();
            }
        }

    }

    // Normalized line art keeps both symbols readable on low-density landscape displays.
    internal sealed class RoaTouchHudGlyph : MaskableGraphic
    {
        public enum Shape { Chat, Book, Menu }
        private Shape _shape;
        public static RoaTouchHudGlyph Attach(RectTransform parent, Shape shape)
        {
            var obj = new GameObject(shape.ToString() + "Glyph", typeof(RectTransform), typeof(CanvasRenderer));
            obj.transform.SetParent(parent, false);
            var glyph = obj.AddComponent<RoaTouchHudGlyph>();
            glyph._shape = shape;
            bool book = shape == Shape.Book;
            glyph.raycastTarget = false;
            glyph.color = RoaUiPalette.InkPrimary;
            var rect = glyph.rectTransform;
            rect.anchorMin = Vector2.one * (book ? .07f : .17f);
            rect.anchorMax = Vector2.one * (book ? .93f : .83f);
            rect.offsetMin = rect.offsetMax = Vector2.zero;
            var shadow = obj.AddComponent<Shadow>();
            shadow.effectColor = new Color(0f, 0f, 0f, .85f);
            shadow.effectDistance = new Vector2(1f, -1f);
            return glyph;
        }

        protected override void OnPopulateMesh(VertexHelper mesh)
        {
            mesh.Clear();
            Rect bounds = rectTransform.rect;
            void Line(float x, float y, float u, float v)
            {
                Vector2 start = bounds.min + Vector2.Scale(bounds.size, new Vector2(x,y));
                Vector2 end = bounds.min + Vector2.Scale(bounds.size, new Vector2(u,v));
                Vector2 normal = Vector2.Perpendicular((end-start).normalized) * (bounds.height * .045f);
                int n = mesh.currentVertCount;
                mesh.AddVert(start-normal, color, Vector2.zero);
                mesh.AddVert(start+normal, color, Vector2.zero);
                mesh.AddVert(end+normal, color, Vector2.zero);
                mesh.AddVert(end-normal, color, Vector2.zero);
                mesh.AddTriangle(n,n+1,n+2); mesh.AddTriangle(n,n+2,n+3);
            }
            if (_shape == Shape.Menu)
            {
                for (int i = 0; i < 3; i++) Line(.20f, .31f + i * .19f, .80f, .31f + i * .19f);
            }
            else if (_shape == Shape.Book)
            {
                for (int side=0; side<2; side++)
                {
                    float outer = side == 0 ? .06f : .94f;
                    float mid = side == 0 ? .28f : .72f;
                    Line(.5f,.67f,mid,.81f); Line(mid,.81f,outer,.79f);
                    Line(outer,.79f,outer,.22f); Line(outer,.22f,mid,.24f);
                    Line(mid,.24f,.5f,.14f);
                }
                Line(.5f,.14f,.5f,.67f);
            }
            else
            {
                Line(.1f,.78f,.9f,.78f); Line(.9f,.78f,.9f,.34f);
                Line(.9f,.34f,.43f,.34f); Line(.43f,.34f,.22f,.16f);
                Line(.22f,.16f,.22f,.34f); Line(.22f,.34f,.1f,.34f);
                Line(.1f,.34f,.1f,.78f); Line(.28f,.55f,.72f,.55f);
            }
        }
    }
}
