using UnityEngine;
using UnityEngine.UI;

namespace RealmOfAshes.Game
{
    /// <summary>
    /// Полоса сбора под уведомлениями и подсказкой взаимодействия: что добывается, сколько
    /// осталось в узле и сколько прошло от текущего цикла (как полоса сбора
    /// в Albion Online). Видна, только пока идёт сбор.
    /// </summary>
    public sealed partial class RoaHudCanvas
    {
        private GameObject _gatherBar;
        private CanvasGroup _gatherBarGroup;
        private Text _gatherBarTitle;
        private Text _gatherBarCharges;
        private RectTransform _gatherBarFill;

        public bool GatherBarVisible
        {
            get { return _gatherBar != null && _gatherBar.activeSelf && _gatherBarGroup != null && _gatherBarGroup.alpha > 0.01f; }
        }

        public string GatherBarText
        {
            get { return _gatherBarTitle != null ? _gatherBarTitle.text + " · " + _gatherBarCharges.text : string.Empty; }
        }

        private void BuildGatherBar()
        {
            RectTransform panel = PanelRect("GatherBar", _safeRoot, new Vector2(0.5f, 1f),
                new Vector2(0.5f, 1f), Vector2.zero, Vector2.zero);
            _gatherBar = panel.gameObject;
            Color text = new Color(0.92f, 0.86f, 0.70f, 1f);
            _gatherBarTitle = Label("Title", panel, new Vector2(10f, -4f), Vector2.zero, 13,
                TextAnchor.MiddleLeft, text, FontStyle.Bold);
            _gatherBarCharges = Label("Charges", panel, Vector2.zero, Vector2.zero, 12,
                TextAnchor.MiddleRight, text);
            Image fill = Bar("Progress", panel, Vector2.zero, Vector2.zero,
                new Color(0.91f, 0.66f, 0.20f, 0.95f));
            _gatherBarFill = fill.rectTransform;
            _gatherBarGroup = panel.gameObject.AddComponent<CanvasGroup>();
            _gatherBarGroup.alpha = 0f;
            _gatherBarGroup.blocksRaycasts = false;
            _gatherBarGroup.interactable = false;
            _gatherBar.SetActive(false);
        }

        private void ApplyGatherBarLayout(bool mobile)
        {
            float width = mobile ? 492f : 360f;
            float chargesWidth = mobile ? 150f : 110f;
            float lineHeight = mobile ? 30f : 20f;
            ((RectTransform)_gatherBar.transform).sizeDelta = new Vector2(width, 46f);
            _gatherBarTitle.fontSize = mobile ? 22 : 13;
            _gatherBarTitle.rectTransform.sizeDelta = new Vector2(width - chargesWidth - 20f, lineHeight);
            _gatherBarCharges.fontSize = mobile ? 20 : 12;
            _gatherBarCharges.rectTransform.anchoredPosition = new Vector2(width - chargesWidth - 10f, -4f);
            _gatherBarCharges.rectTransform.sizeDelta = new Vector2(chargesWidth, lineHeight);
            var track = (RectTransform)_gatherBarFill.parent;
            track.anchoredPosition = new Vector2(10f, mobile ? -32f : -27f);
            track.sizeDelta = new Vector2(width - 20f, mobile ? 8f : 12f);
        }

        private void RefreshGatherBar(bool worldHud)
        {
            if (_gatherBar == null || _gatherBarGroup == null) return;
            bool show = worldHud && _interaction != null && _interaction.GatherActive;
            if (show)
            {
                if (!_gatherBar.activeSelf)
                {
                    _gatherBar.SetActive(true);
                    _gatherBarGroup.alpha = 0f;
                }
                RectTransform rect = (RectTransform)_gatherBar.transform;
                PlaceBelowHudNotices(rect, rect, VisibleInteractionPlate);
                _gatherBarTitle.text = _interaction.GatherTitle;
                _gatherBarCharges.text = RoaInteraction.FormatCharges(_interaction.GatherCharges, _interaction.GatherMaxCharges);
                _gatherBarFill.anchorMax = new Vector2(Mathf.Clamp01(_interaction.GatherProgress), 1f);
            }
            if (!_gatherBar.activeSelf) return;
            _gatherBarGroup.alpha = Mathf.MoveTowards(_gatherBarGroup.alpha, show ? 1f : 0f, Time.unscaledDeltaTime * 8f);
            if (!show && _gatherBarGroup.alpha <= 0.001f) _gatherBar.SetActive(false);
        }
    }
}
