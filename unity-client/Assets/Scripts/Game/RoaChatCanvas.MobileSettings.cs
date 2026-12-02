using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace RealmOfAshes.Game
{
    public sealed partial class RoaChatCanvas
    {
        private Rect _settingsAvailable;
        private bool _settingsTouchActive, _settingsTouchPrompt;
        private float _manageScroll = 1f;
        private ScrollRect _settingsScroll;
        private ChatRectState _settingsRootState, _settingsFieldAreaState;
        private float _settingsInputFont, _settingsPlaceholderFont;
        private string _desktopPlaceholder, _desktopPrompt;
        private TMP_Text _settingsPlaceholder;
        private readonly Dictionary<string, SettingsPart> _settingsParts = new Dictionary<string, SettingsPart>();
        private readonly List<SettingsPart> _settingsOrder = new List<SettingsPart>();

        private sealed class SettingsPart
        {
            public RectTransform Rect;
            public ChatRectState Original;
            public TMP_Text Label;
            public float Font;
            public TextAlignmentOptions Alignment;
            public TextWrappingModes Wrapping;
            public bool InBody;
        }

#if UNITY_WEBGL && !UNITY_EDITOR
        [System.Runtime.InteropServices.DllImport("__Internal")]
        private static extern int RoaUi_ChatFormVisibleY(out float bottom, out float top);
#endif

        private Rect SettingsAvailableArea(Rect safe)
        {
            if (!_settingsActionInput.gameObject.activeInHierarchy) return safe;
#if UNITY_WEBGL && !UNITY_EDITOR
            if (RoaUi_ChatFormVisibleY(out float bottom, out float top) != 0)
            {
                float yMin = Mathf.Max(safe.yMin, bottom);
                float yMax = Mathf.Min(safe.yMax, top);
                if (yMax > yMin) return Rect.MinMaxRect(safe.xMin, yMin, safe.xMax, yMax);
            }
#else
            if (TouchScreenKeyboard.visible)
            {
                Rect keyboard = TouchScreenKeyboard.area;
                if (keyboard.width >= safe.width * .7f && keyboard.yMin <= safe.yMin + 1f &&
                    keyboard.yMax > safe.yMin && keyboard.yMax < safe.yMax)
                    safe.yMin = keyboard.yMax;
            }
#endif
            return safe;
        }

        private static void PlaceSetting(RectTransform rect, float x, float y, float w, float h)
        {
            rect.anchorMin = rect.anchorMax = rect.pivot = Vector2.up;
            rect.anchoredPosition = new Vector2(x, -y);
            rect.sizeDelta = new Vector2(w, h);
        }

        private void BuildSettingsScroll()
        {
            var root = (RectTransform)_settingsPanel.transform;
            _settingsRootState = new ChatRectState(root);
            _settingsFieldAreaState = new ChatRectState(_settingsActionInput.textViewport);
            _settingsInputFont = _settingsActionInput.textComponent.fontSize;
            _settingsPlaceholder = _settingsActionInput.placeholder as TMP_Text;
            if (_settingsPlaceholder)
            {
                _desktopPlaceholder = _settingsPlaceholder.text;
                _settingsPlaceholderFont = _settingsPlaceholder.fontSize;
            }
            foreach (RectTransform child in root)
            {
                var label = child.GetComponent<TMP_Text>();
                if (!label && child.GetComponent<Button>()) label = child.GetComponentInChildren<TMP_Text>(true);
                bool pinned = child.name == "HeaderBand" || child.name == "Title" || child.name == "Close" ||
                    child.name == "PromptTitle" || child.name == "PromptCancel" || child.name == "Status";
                var part = new SettingsPart { Rect = child, Original = new ChatRectState(child), Label = label,
                    Font = label ? label.fontSize : 0f, Alignment = label ? label.alignment : default,
                    Wrapping = label ? label.textWrappingMode : default, InBody = !pinned };
                _settingsParts.Add(child.name, part);
                _settingsOrder.Add(part);
            }
            var viewport = new GameObject("SettingsViewport", typeof(RectTransform), typeof(RectMask2D), typeof(ScrollRect));
            viewport.transform.SetParent(root, false);
            _settingsScroll = viewport.GetComponent<ScrollRect>();
            _settingsScroll.viewport = (RectTransform)viewport.transform;
            var content = new GameObject("SettingsContent", typeof(RectTransform));
            content.transform.SetParent(viewport.transform, false);
            _settingsScroll.content = (RectTransform)content.transform;
            RoaUiScroll.Configure(_settingsScroll);
        }

        private void RestoreSettingsGeometry()
        {
            var root = (RectTransform)_settingsPanel.transform;
            _settingsScroll.StopMovement();
            _settingsScroll.gameObject.SetActive(false);
            for (int i = 0; i < _settingsOrder.Count; ++i)
            {
                SettingsPart part = _settingsOrder[i];
                if (part.InBody) part.Rect.SetParent(root, false);
                part.Rect.SetSiblingIndex(i);
                part.Original.Restore();
                if (!part.Label) continue;
                part.Label.fontSize = part.Font;
                part.Label.alignment = part.Alignment;
                part.Label.textWrappingMode = part.Wrapping;
            }
            _settingsParts["Title"].Rect.gameObject.SetActive(true);
            if (_settingsTouchPrompt) _settingsPromptTitle.text = _desktopPrompt;
            _settingsRootState.Restore();
            _settingsFieldAreaState.Restore();
            _settingsActionInput.textComponent.fontSize = _settingsInputFont;
            if (_settingsPlaceholder)
            {
                _settingsPlaceholder.text = _desktopPlaceholder;
                _settingsPlaceholder.fontSize = _settingsPlaceholderFont;
            }
            _settingsTouchActive = _settingsTouchPrompt = false;
            _manageScroll = 1f;
        }

        private void PlaceSetting(string name, float x, float y, float w, float h, float font)
        {
            var part = _settingsParts[name];
            PlaceSetting(part.Rect, x, y, w, h);
            if (!part.Label) return;
            part.Label.fontSize = font;
            part.Label.textWrappingMode = TextWrappingModes.Normal;
            part.Label.alignment = name == "Title" || name == "Status" ? TextAlignmentOptions.MidlineLeft : TextAlignmentOptions.Center;
        }

        private void LayoutTouchSettings(RectTransform panel)
        {
            if (!_settingsScroll) BuildSettingsScroll();
            bool first = !_settingsTouchActive;
            bool prompt = _settingsActionInput.gameObject.activeSelf;
            bool switched = prompt != _settingsTouchPrompt;
            if (switched && prompt)
            {
                _desktopPrompt = _settingsPromptTitle.text;
                if (!first) _manageScroll = _settingsScroll.verticalNormalizedPosition;
            }
            float position = first ? 1f : switched ? (prompt ? 1f : _manageScroll) : _settingsScroll.verticalNormalizedPosition;
            if (first)
            {
                foreach (var part in _settingsOrder)
                    if (part.InBody) part.Rect.SetParent(_settingsScroll.content, false);
                _settingsScroll.gameObject.SetActive(true);
                _settingsTouchActive = true;
            }
            _settingsTouchPrompt = prompt;
            float ratio = _chatLayoutRatio, unit = ratio / _chatLayoutScale;
            Rect safe = _settingsAvailable;
            float width = Mathf.Min(390f, Mathf.Max(280f, safe.width / ratio * .48f - 8f), safe.width / ratio - 12f);
            float height = Mathf.Min(350f, safe.height / ratio - 8f);
            panel.localScale = Vector3.one * unit;
            panel.sizeDelta = ((RectTransform)_settingsPanel.transform).sizeDelta = new Vector2(width, height);
            panel.anchoredPosition = new Vector2(safe.xMin / _chatLayoutScale + 6f * unit,
                safe.yMax / _chatLayoutScale - (height + 4f) * unit);
            PlaceSetting("HeaderBand", 0, 0, width, 48, 0);
            PlaceSetting("Close", width - 48, 0, 48, 48, 24);
            PlaceSetting("Title", 10, 0, width - 64, 48, 18);
            _settingsParts["Title"].Rect.gameObject.SetActive(!prompt);
            PlaceSetting("PromptCancel", 0, 0, 66, 48, 15);
            PlaceSetting("PromptTitle", 69, 0, width - 120, 48, 16);
            if (prompt) _settingsPromptTitle.text = _promptMode == "view" ? "Новая вкладка" :
                _promptMode == "room" ? "Название канала" : "Название вкладки";

            float statusHeight = string.IsNullOrEmpty(_settingsStatus.text) ? 0 : 36;
            PlaceSetting("Status", 8, 48, width - 16, statusHeight, 14);
            float viewportTop = 48 + statusHeight;
            float viewportHeight = Mathf.Max(1f, height - viewportTop - 4);
            float inner = width - 16, col = (inner - 4) * .5f;
            PlaceSetting(_settingsScroll.viewport, 6, viewportTop, width - 12, viewportHeight);
            float bodyHeight;
            if (prompt)
            {
                bool shortArea = viewportHeight < 100 && inner >= 246;
                PlaceSetting("ChatSettingsInput", 2, 2, shortArea ? inner - 114 : inner, 48, 16);
                PlaceSetting("PromptConfirm", shortArea ? inner - 108 : 2, shortArea ? 2 : 54, shortArea ? 110 : inner, 48, 15);
                bodyHeight = shortArea ? 52 : 104;
                var textArea = _settingsActionInput.textViewport;
                textArea.anchorMin = Vector2.zero;
                textArea.anchorMax = Vector2.one;
                textArea.offsetMin = new Vector2(8, 3);
                textArea.offsetMax = new Vector2(-8, -3);
                _settingsActionInput.textComponent.fontSize = 16;
                if (_settingsPlaceholder) { _settingsPlaceholder.fontSize = 16; _settingsPlaceholder.text = "Название"; }
            }
            else
            {
                PlaceSetting("ViewPrevious", 2, 2, 44, 44, 25);
                PlaceSetting("ViewTitle", 48, 2, inner - 92, 44, 17);
                PlaceSetting("ViewNext", inner - 42, 2, 44, 44, 25);
                PlaceSetting("SendTarget", 2, 50, col, 44, 15);
                PlaceSetting("Rename", col + 6, 50, col, 44, 15);
                for (int i = 0; i < _channelOptions.Count; ++i)
                    PlaceSetting(_channelButtons[i].name, 2 + (i % 2) * (col + 4), 98 + (i / 2) * 48, col, 44, 15);
                float y = 98 + ((_channelOptions.Count + 1) / 2) * 48;
                PlaceSetting("NewView", 2, y, col, 44, 15);
                PlaceSetting("JoinRoom", col + 6, y, col, 44, 15);
                PlaceSetting("RemoveView", 2, y + 48, inner, 44, 15);
                bodyHeight = y + 96;
            }
            _settingsScroll.StopMovement();
            PlaceSetting(_settingsScroll.content, 0, 0, width - 12, Mathf.Max(bodyHeight, viewportHeight));
            _settingsScroll.verticalNormalizedPosition = position;
        }
    }
}
