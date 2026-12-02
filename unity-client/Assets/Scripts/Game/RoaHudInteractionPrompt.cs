using System;
using UnityEngine;
using UnityEngine.UI;
using TMPro;

namespace RealmOfAshes.Game
{
    /// <summary>
    /// Persistent, non-blocking interaction prompt. The system log reports
    /// results, while this strip keeps the currently available action readable.
    /// </summary>
    public sealed partial class RoaHudCanvas
    {
        private const float SyntyPromptDesktopScale = 0.34f;
        private const float SyntyPromptMobileScale = 0.36f;
        private GameObject _interactionPrompt;
        private CanvasGroup _interactionPromptGroup;
        private Text _interactionPromptKey;
        private Text _interactionPromptAction;
        private TextMeshProUGUI _syntyPromptObject;
        private TextMeshProUGUI _syntyPromptAction;
        private TextMeshProUGUI[] _syntyPromptKeys;
        private RectTransform _syntyPromptBackground;
        private GameObject _syntyPromptKeyButton;
        private bool _syntyPromptNeedsCenter;
        private bool _syntyPrompt;
        private string _lastInteractionPrompt = string.Empty;
        private readonly Vector3[] _promptLayoutCorners = new Vector3[4];

        public bool InteractionPromptVisible
        {
            get { return _interactionPrompt != null && _interactionPrompt.activeSelf
                && _interactionPromptGroup != null && _interactionPromptGroup.alpha > 0.01f; }
        }

        public string InteractionPromptText
        {
            get { return _syntyPrompt ? (_syntyPromptObject != null
                ? _syntyPromptObject.text : string.Empty)
                : _interactionPromptAction != null ? _interactionPromptAction.text : string.Empty; }
        }

        public static void FormatInteractionPrompt(string hint, bool mobile, out string key, out string action)
        {
            string value = (hint ?? string.Empty).Trim();
            key = mobile ? "ДЕЙСТВИЕ" : "E";
            action = value;
            int separator = value.IndexOf(" — ", StringComparison.Ordinal);
            if (separator > 0)
            {
                if (!mobile) key = value.Substring(0, separator).Trim().ToUpperInvariant();
                action = value.Substring(separator + 3).Trim();
            }
            if (string.IsNullOrEmpty(action)) action = "Взаимодействовать";
            else action = char.ToUpperInvariant(action[0]) + action.Substring(1);
        }

        private void BuildInteractionPrompt()
        {
            GameObject prefab = Resources.Load<GameObject>(
                "ApocalypseHud/HUD_Apocalypse_Interact_ContextSensitive_03");
            if (prefab != null)
            {
                _interactionPrompt = Instantiate(prefab, _safeRoot, false);
                _interactionPrompt.name = "InteractionPrompt";
                RectTransform sourceRect = (RectTransform)_interactionPrompt.transform;
                sourceRect.anchorMin = sourceRect.anchorMax = new Vector2(0.5f, 0f);
                sourceRect.pivot = new Vector2(0.5f, 0f);
                sourceRect.anchoredPosition = new Vector2(0f, 216f);
                sourceRect.localScale = Vector3.one * SyntyPromptDesktopScale;
                _syntyPromptObject = sourceRect.Find("Content/Label_Object")
                    ?.GetComponent<TextMeshProUGUI>();
                _syntyPromptAction = sourceRect.Find("Content/Input_Action/txtAction")
                    ?.GetComponent<TextMeshProUGUI>();
                _syntyPromptBackground = sourceRect.Find("Content/SPR_Background") as RectTransform;
                if (_syntyPromptObject != null)
                {
                    _syntyPromptObject.color = MutedInk;
                    _syntyPromptObject.fontSize = 44f;
                }
                if (_syntyPromptAction != null)
                {
                    _syntyPromptAction.color = ActionAmber;
                    _syntyPromptAction.fontSize = 56f;
                    _syntyPromptAction.fontStyle |= FontStyles.Bold;
                }
                Transform keyButton = sourceRect.Find("Content/Input_Action/Input_KeyButton");
                _syntyPromptKeyButton = keyButton != null ? keyButton.gameObject : null;
                Transform controllerKey = keyButton?.Find("Input_Button");
                if (controllerKey != null) controllerKey.gameObject.SetActive(false);
                Transform darkKey = keyButton?.Find("Input_Key_Dark_Grunge");
                if (darkKey != null) darkKey.gameObject.SetActive(false);
                Transform keyboardKey = keyButton?.Find("Input_Key_White_Minimal");
                if (keyboardKey != null) keyboardKey.gameObject.SetActive(true);
                foreach (Image image in sourceRect.GetComponentsInChildren<Image>(true))
                {
                    if (image.transform == _syntyPromptBackground) ApplyMatteSurface(image, Panel);
                    else if (keyboardKey != null && image.transform.IsChildOf(keyboardKey))
                        ApplyMatteSurface(image, ActionAmber);
                    else image.enabled = false;
                }
                _syntyPromptKeys = sourceRect.GetComponentsInChildren<TextMeshProUGUI>(true);
                foreach (var label in _syntyPromptKeys)
                    if (label.name == "Label_Input_Key") label.color = Panel;
                foreach (Animator animator in sourceRect.GetComponentsInChildren<Animator>(true))
                    animator.enabled = false;
                foreach (Graphic graphic in sourceRect.GetComponentsInChildren<Graphic>(true))
                    graphic.raycastTarget = false;
                _interactionPromptGroup = _interactionPrompt.AddComponent<CanvasGroup>();
                _interactionPromptGroup.alpha = 0f;
                _interactionPromptGroup.blocksRaycasts = false;
                _interactionPromptGroup.interactable = false;
                _syntyPrompt = true;
                _syntyPromptNeedsCenter = true;
                _interactionPrompt.SetActive(false);
                return;
            }
            RectTransform panel = PanelRect("InteractionPrompt", _safeRoot, new Vector2(0.5f, 0f),
                new Vector2(0.5f, 0f), new Vector2(0f, 216f), new Vector2(470f, 46f));
            _interactionPrompt = panel.gameObject;
            Image background = panel.GetComponent<Image>();
            background.color = new Color(0.035f, 0.041f, 0.036f, 0.94f);
            background.raycastTarget = false;
            Outline outline = panel.GetComponent<Outline>();
            outline.effectColor = new Color(Border.r, Border.g, Border.b, 0.92f);

            RectTransform keyPlate = Rect("KeyPlate", panel, new Vector2(0f, 1f), new Vector2(0f, 1f),
                new Vector2(0f, 1f), new Vector2(8f, -7f), new Vector2(78f, 32f));
            Image keyBackground = keyPlate.gameObject.AddComponent<Image>();
            keyBackground.color = new Color(0.24f, 0.18f, 0.075f, 0.98f);
            keyBackground.raycastTarget = false;
            Outline keyOutline = keyPlate.gameObject.AddComponent<Outline>();
            keyOutline.effectColor = new Color(0.88f, 0.67f, 0.24f, 0.95f);
            keyOutline.effectDistance = new Vector2(1f, -1f);

            _interactionPromptKey = Label("Key", keyPlate, Vector2.zero, keyPlate.sizeDelta, 11,
                TextAnchor.MiddleCenter, new Color(1f, 0.88f, 0.55f, 1f), FontStyle.Bold);
            Stretch(_interactionPromptKey.rectTransform, new Vector2(3f, 2f));
            _interactionPromptAction = Label("Action", panel, new Vector2(98f, -7f), new Vector2(356f, 32f), 13,
                TextAnchor.MiddleLeft, new Color(0.92f, 0.86f, 0.70f, 1f), FontStyle.Bold);
            _interactionPromptAction.horizontalOverflow = HorizontalWrapMode.Wrap;
            _interactionPromptAction.verticalOverflow = VerticalWrapMode.Truncate;

            RectTransform accent = Rect("Accent", panel, new Vector2(0f, 0f), new Vector2(1f, 0f),
                new Vector2(0.5f, 0f), Vector2.zero, new Vector2(0f, 3f));
            Image accentImage = accent.gameObject.AddComponent<Image>();
            accentImage.color = new Color(0.91f, 0.66f, 0.20f, 0.88f);
            accentImage.raycastTarget = false;

            _interactionPromptGroup = panel.gameObject.AddComponent<CanvasGroup>();
            _interactionPromptGroup.alpha = 0f;
            _interactionPromptGroup.blocksRaycasts = false;
            _interactionPromptGroup.interactable = false;
            _interactionPrompt.SetActive(false);
        }

        private void ApplyInteractionPromptLayout(bool mobile)
        {
            if (_interactionPrompt == null) return;
            RectTransform rect = (RectTransform)_interactionPrompt.transform;
            rect.anchoredPosition = new Vector2(0f, mobile ? 302f : 216f);
            rect.localScale = Vector3.one * (_syntyPrompt
                ? (mobile ? SyntyPromptMobileScale : SyntyPromptDesktopScale)
                : (mobile ? 0.86f : 1f));
            if (_syntyPrompt)
            {
                if (_syntyPromptKeyButton != null) _syntyPromptKeyButton.SetActive(!mobile);
                _syntyPromptNeedsCenter = true;
            }
        }

        private void CenterSyntyPrompt()
        {
            if (_syntyPromptBackground == null || _safeRoot == null) return;
            Canvas.ForceUpdateCanvases();
            Bounds bounds = RectTransformUtility.CalculateRelativeRectTransformBounds(
                _safeRoot, _syntyPromptBackground);
            RectTransform rect = (RectTransform)_interactionPrompt.transform;
            Vector2 position = rect.anchoredPosition;
            position.x += _safeRoot.rect.center.x - bounds.center.x;
            rect.anchoredPosition = position;
            _syntyPromptNeedsCenter = false;
        }

        private RectTransform _promptSiegeStatus;
        private RectTransform VisibleInteractionPlate => _syntyPrompt
            ? _syntyPromptBackground : _interactionPrompt?.transform as RectTransform;

        private void PlaceBelowHudNotices(RectTransform rect, RectTransform visible, RectTransform preceding = null)
        {
            if (_safeRoot == null || rect == null || visible == null) return;
            float ceiling = _safeRoot.rect.yMax - ZoneBannerTop - 32f;
            void Reserve(RectTransform panel)
            {
                if (panel == null || !panel.gameObject.activeInHierarchy) return;
                panel.GetWorldCorners(_promptLayoutCorners);
                foreach (var corner in _promptLayoutCorners)
                    ceiling = Mathf.Min(ceiling, _safeRoot.InverseTransformPoint(corner).y);
            }
            Reserve(_pvpPanel != null ? _pvpPanel.transform as RectTransform : null);
            Reserve(_connectionPanel != null ? _connectionPanel.transform as RectTransform : null);
            if (_promptSiegeStatus == null)
                _promptSiegeStatus = RoaGameBootstrap.Active?.SiegePresentation?.transform
                    .Find("KromkaSiegeCanvas/SiegeStatus") as RectTransform;
            Reserve(_promptSiegeStatus);
            Reserve(preceding);
            visible.GetWorldCorners(_promptLayoutCorners);
            var min = new Vector2(float.PositiveInfinity, float.PositiveInfinity);
            var max = -min;
            foreach (var corner in _promptLayoutCorners)
            {
                Vector2 local = _safeRoot.InverseTransformPoint(corner);
                min = Vector2.Min(min, local); max = Vector2.Max(max, local);
            }
            // Use the visible prefab plate, not its root pivot. Keeping the
            // context below top notices clears both the player and bottom HUD.
            Vector2 position = rect.anchoredPosition + new Vector2(
                _safeRoot.rect.center.x - (min.x + max.x) * .5f,
                ceiling - 12f - max.y);
            if ((position - rect.anchoredPosition).sqrMagnitude > .0001f)
                rect.anchoredPosition = position;
        }

        private void RefreshInteractionPrompt(bool worldHud)
        {
            if (_interactionPrompt == null || _interactionPromptGroup == null) return;
            string hint = _interaction != null ? (_interaction.InteractionHint ?? string.Empty) : string.Empty;
            // Находка под ногами важнее обычного взаимодействия: её и поднимают
            // той же клавишей, и только здесь видно, что именно нашлось.
            if (_artifacts != null)
            {
                string pickup = _artifacts.PickupHint;
                if (!string.IsNullOrEmpty(pickup)) hint = pickup;
            }
            bool show = worldHud && !string.IsNullOrWhiteSpace(hint);
            if (show)
            {
                bool mobile = _mobile != null && _mobile.ControlsEnabled;
                FormatInteractionPrompt(hint, mobile, out string key, out string action);
                if (_syntyPrompt)
                {
                    int colon = action.IndexOf(':');
                    if (_syntyPromptObject != null)
                        _syntyPromptObject.text = colon >= 0
                            ? action.Substring(colon + 1).Trim() : action;
                    if (_syntyPromptAction != null)
                        _syntyPromptAction.text = colon >= 0
                            ? action.Substring(0, colon).Trim() : "Взаимодействовать";
                    foreach (TextMeshProUGUI label in _syntyPromptKeys)
                        if (label != null && label.name == "Label_Input_Key")
                            label.text = key;
                }
                else
                {
                    _interactionPromptKey.text = key;
                    _interactionPromptAction.text = action;
                }
                if (!_interactionPrompt.activeSelf)
                {
                    _interactionPrompt.SetActive(true);
                    _interactionPromptGroup.alpha = 0f;
                }
                if (hint != _lastInteractionPrompt)
                {
                    _lastInteractionPrompt = hint;
                    _syntyPromptNeedsCenter = true;
                }
                if (_syntyPrompt && _syntyPromptNeedsCenter) CenterSyntyPrompt();
                PlaceBelowHudNotices((RectTransform)_interactionPrompt.transform, VisibleInteractionPlate);
            }
            else
            {
                _lastInteractionPrompt = string.Empty;
            }

            if (!_interactionPrompt.activeSelf) return;
            float target = show ? 1f : 0f;
            _interactionPromptGroup.alpha = Mathf.MoveTowards(_interactionPromptGroup.alpha, target,
                Time.unscaledDeltaTime * 8f);
            float layoutScale = _syntyPrompt
                ? (_mobile != null && _mobile.ControlsEnabled
                    ? SyntyPromptMobileScale : SyntyPromptDesktopScale)
                : (_mobile != null && _mobile.ControlsEnabled ? 0.86f : 1f);
            _interactionPrompt.transform.localScale = Vector3.one * layoutScale;
            if (!show && _interactionPromptGroup.alpha <= 0.001f) _interactionPrompt.SetActive(false);
        }
    }
}
