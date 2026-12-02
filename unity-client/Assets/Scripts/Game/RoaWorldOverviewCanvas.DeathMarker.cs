using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.UI;

namespace RealmOfAshes.Game
{
    public sealed partial class RoaWorldOverviewCanvas
    {
        private Image _flatDeathMarker;
        private Image _viewDeathMarker;

        private static Image CreateDeathMarker(RectTransform parent, string name, float size)
        {
            RectTransform rect = Child(name, parent);
            rect.anchorMin = rect.anchorMax = new Vector2(0f, 1f);
            rect.pivot = new Vector2(0.5f, 0.5f);
            rect.sizeDelta = new Vector2(size, size);
            Image image = rect.gameObject.AddComponent<Image>();
            image.sprite = RoaDeathMapMarker.Sprite;
            image.color = Color.white;
            image.preserveAspect = true;
            image.raycastTarget = false;
            image.gameObject.SetActive(false);
            return image;
        }

        private void BuildFlatDeathMarker()
        {
            _flatDeathMarker = CreateDeathMarker(_map, "LastDeath", 25f);
        }

        private void BuildViewDeathMarker()
        {
            _viewDeathMarker = CreateDeathMarker(_viewLabels, "LastDeath", 30f);
            _viewDeathMarker.rectTransform.anchorMin = _viewDeathMarker.rectTransform.anchorMax
                = new Vector2(0.5f, 0.5f);
        }

        private Vector2? DeathPoint(JObject death)
        {
            string locationId = death?["locationId"]?.ToString() ?? string.Empty;
            if (string.IsNullOrEmpty(locationId)) return null;
            if (_zonesById.TryGetValue(locationId, out JObject zone))
            {
                float width = Mathf.Max(1f, death["width"]?.Value<float>() ?? 320f);
                float depth = Mathf.Max(1f, death["depth"]?.Value<float>() ?? 320f);
                float u = Mathf.Clamp01((death["x"]?.Value<float>() ?? 0f) / width + 0.5f);
                float v = Mathf.Clamp01(0.5f - (death["z"]?.Value<float>() ?? 0f) / depth);
                return new Vector2((RoaWorldMapRoute.Col(zone) + u) * _zoneKm,
                    (RoaWorldMapRoute.Row(zone) + v) * _zoneKm);
            }
            foreach (JObject candidate in _zonesById.Values)
            foreach (JToken token in candidate["places"] as JArray ?? new JArray())
                if (token is JObject place && place["id"]?.ToString() == locationId)
                    return PlacePoint(candidate, place);
            return null;
        }

        private void UpdateDeathMarker(bool threeD)
        {
            Image icon = threeD ? _viewDeathMarker : _flatDeathMarker;
            if (icon == null) return;
            JObject self = CurrentSelf;
            Vector2? point = RoaDeathMapMarker.TryRead(self, out JObject death) ? DeathPoint(death) : null;
            if (!point.HasValue || threeD && (_map3D == null || !_map3D.PointToScreen(point.Value, 0.45f, out _)))
            {
                icon.gameObject.SetActive(false);
                return;
            }
            Vector2 position;
            if (threeD)
            {
                _map3D.PointToScreen(point.Value, 0.45f, out Vector2 screen);
                if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(_viewLabels, screen, CanvasCamera, out position))
                {
                    icon.gameObject.SetActive(false);
                    return;
                }
            }
            else
            {
                Rect area = ((RectTransform)_map.parent).rect;
                float scale = Mathf.Min(area.width / _cols, area.height / _rows);
                position = new Vector2(point.Value.x / _zoneKm * scale, -point.Value.y / _zoneKm * scale);
            }
            icon.rectTransform.anchoredPosition = position;
            icon.gameObject.SetActive(true);
            icon.transform.SetAsLastSibling();
        }
    }
}
