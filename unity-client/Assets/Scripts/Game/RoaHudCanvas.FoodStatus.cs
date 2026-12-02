using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.UI;

namespace RealmOfAshes.Game
{
    public sealed partial class RoaHudCanvas
    {
        private RectTransform _foodStatus;
        private Text _foodStatusLabel;
        private string _foodStatusItem;

        private void BuildFoodStatus()
        {
            _foodStatus = Rect("FoodStatus", _safeRoot, new Vector2(0, 1), new Vector2(0, 1),
                new Vector2(0, 1), new Vector2(12, -64), new Vector2(310, 24));
            Image background = _foodStatus.gameObject.AddComponent<Image>();
            background.color = new Color(.035f, .045f, .034f, .9f);
            _foodStatusLabel = Label("Food", _foodStatus, new Vector2(8, -2), new Vector2(294, 20),
                11, TextAnchor.MiddleLeft, Ink);
            RoaItemPopups.BindDynamic(_foodStatus.gameObject, () => _foodStatusItem);
            var button = _foodStatus.gameObject.AddComponent<Button>();
            button.targetGraphic = background;
            button.onClick.AddListener(() =>
            {
                if (!string.IsNullOrEmpty(_foodStatusItem))
                {
                    if (MobileHudMode) RoaItemPopups.Instance?.ShowItemForTap(_foodStatusItem);
                    else RoaItemPopups.Instance?.ShowItemFrom(_foodStatus.gameObject, _foodStatusItem);
                }
            });
            _foodStatus.gameObject.SetActive(false);
        }

        private void RefreshFoodStatus(bool visible)
        {
            if (_foodStatus == null) return;
            JObject self = _hud?.Socket?.Session?.Self;
            double now = RoaRadiationStorm.Active != null
                ? RoaRadiationStorm.Active.ServerNowMs : RoaRadiationStorm.UnixNowMs;
            RenderFoodStatus(self, now, visible, MobileHudMode);
        }

        private void RenderFoodStatus(JObject self, double now, bool visible, bool mobile)
        {
            int remaining = RoaFoodData.RemainingSeconds(self, now);
            bool show = visible && remaining > 0;
            _foodStatus.gameObject.SetActive(show);
            _foodStatusItem = show ? self?["foodBuff"]?["itemId"]?.ToString() : string.Empty;
            if (show)
            {
                _foodStatus.localScale = Vector3.one * (mobile ? .88f : 1f);
                _foodStatus.anchoredPosition = new Vector2(12, mobile ? -60 : -64);
                _foodStatusLabel.text = RoaItemData.Name(_foodStatusItem) + " · " + RoaFoodData.Clock(remaining);
            }
            if (_economyRect != null)
                _economyRect.anchoredPosition = new Vector2(12, (mobile ? -82 : -94) - (show ? 28 : 0));
        }
    }
}
