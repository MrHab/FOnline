using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.UI;

namespace RealmOfAshes.Game
{
    public sealed partial class RoaWorldOverviewCanvas
    {
        private const float HuntingZoneMetres = 320f;
        private static readonly Color HuntingColor = new Color(0.94f, 0.32f, 0.24f, 1f);

        private sealed class HuntingMarker
        {
            public RoaHuntingGroundGlyph Glyph;
            public JObject Zone;
            public JObject Site;
        }

        private sealed class HuntingInset
        {
            public RoaHuntingGroundGlyph Glyph;
            public RawImage Reward;
        }

        private readonly List<HuntingMarker> _flatHuntingMarkers = new List<HuntingMarker>();
        private readonly List<HuntingMarker> _viewHuntingMarkers = new List<HuntingMarker>();
        private readonly List<HuntingMarker> _previewHuntingMarkers = new List<HuntingMarker>();
        private RoaHuntingGroundAreaGraphic _flatHuntingArea;
        private RoaHuntingGroundAreaGraphic _viewHuntingArea;
        private RoaHuntingGroundAreaGraphic _previewHuntingArea;
        private Text _flatHuntingTooltip;
        private Text _viewHuntingTooltip;
        private Text _previewHuntingTooltip;
        private HuntingInset _flatHuntingInset;
        private HuntingInset _viewHuntingInset;
        private HuntingInset _previewHuntingInset;
        private JObject _hoveredHuntingSite;

        private static string HuntingName(JObject site)
        {
            string given = site?["displayName"]?.ToString();
            if (!string.IsNullOrWhiteSpace(given)) return given;
            string species = site?["speciesId"]?.ToString() ?? string.Empty;
            if (species.Contains("listener")) return "Угодья слухачей";
            if (species.Contains("dust")) return "Угодья пыльников";
            if (species.Contains("gari")) return "Угодья гарей";
            return "Охотничьи угодья";
        }

        private static float HuntingRadius(JObject site) => Mathf.Max(0f, site?["radius"]?.Value<float>() ?? 0f);

        // Five offsets in local metres, x east and z north. World-map y grows south.
        internal static List<Vector2> HuntingOutline(JObject site)
        {
            var points = new List<Vector2>(5);
            if (site?["outline"] is JArray authored && authored.Count == 5)
            {
                foreach (JToken token in authored)
                {
                    if (!(token is JArray pair) || pair.Count != 2) { points.Clear(); break; }
                    points.Add(new Vector2(pair[0].Value<float>(), -pair[1].Value<float>()));
                }
            }
            if (points.Count == 5) return points;
            float radius = HuntingRadius(site);
            for (int i = 0; i < 5; i++)
            {
                float a = (i * 72f - 100f) * Mathf.Deg2Rad;
                points.Add(new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * radius);
            }
            return points;
        }

        private static List<Vector2> HuntingWorldOutline(JObject zone, JObject site, float zoneKm)
        {
            Vector2 centre = SiteWorldPoint(zone, site, zoneKm);
            var result = new List<Vector2>(5);
            foreach (Vector2 metres in HuntingOutline(site)) result.Add(centre + metres * (zoneKm / HuntingZoneMetres));
            return result;
        }

        internal static string HuntingTooltipText(JObject zone, JObject site)
        {
            string siteKind = site?["kind"]?.ToString() ?? string.Empty;
            if (siteKind == "caravan")
                return "        <color=#e6a65c>" + (site["displayName"]?.ToString() ?? "Караван") + "</color>\n\n"
                    + "Торговля: расходники и трофеи\n"
                    + "Маршрут: между городами и мирными точками\n"
                    + "Местоположение обновляется сервером";
            if (siteKind == "patrol")
                return "        <color=#e6a65c>" + (site["displayName"]?.ToString() ?? "Патруль") + "</color>\n\n"
                    + "Фракция: <color=#" + RoaWorldSiteIconCatalog.FactionHex(site["faction"]?.ToString()) + ">"
                    + RoaPipboy.FactionLabel(site["faction"]?.ToString() ?? "") + "</color>\n"
                    + "Маршрут: между зонами и точками интереса\n"
                    + "Местоположение обновляется сервером";
            if (siteKind == "outpost")
                return "        <color=#e6a65c>" + (site["displayName"]?.ToString() ?? "Аванпост") + "</color>\n\n"
                    + "Владелец: <color=#" + RoaWorldSiteIconCatalog.FactionHex(site["ownerFaction"]?.ToString()) + ">"
                    + RoaPipboy.FactionLabel(site["ownerFaction"]?.ToString() ?? "") + "</color>\n"
                    + "Захват: " + (site["capturePercent"]?.ToString() ?? "0") + "%\n"
                    + "Укрытие от бури";
            if (siteKind == "raiderBase")
            {
                if (site["active"]?.Value<bool>() == false)
                {
                    long until = (site["nextActiveAt"]?.Value<long?>() ?? 0L)
                        - DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                    int seconds = Mathf.Max(0, Mathf.CeilToInt(until / 1000f));
                    string timer = (site["nextActiveAt"]?.Value<long?>() ?? 0L) <= 0L
                        ? "расписание загружается" : seconds > 0
                        ? string.Format("{0:00}:{1:00}", seconds / 60, seconds % 60) : "скоро";
                    return "        <color=#a5a5a5>" + (site["displayName"]?.ToString() ?? "База налётчиков") + "</color>\n\n"
                        + "Состояние: неактивна\n"
                        + (site["cleared"]?.Value<bool>() == true ? "Награда ожидает участников\n" : "")
                        + "До появления налётчиков: " + timer;
                }
                return "        <color=#d75a46>" + (site["displayName"]?.ToString() ?? "База налётчиков") + "</color>\n\n"
                    + "Цель: зачистить базу налётчиков\n"
                    + "Опасность: " + (site["danger"]?.ToString() ?? "3") + "\n"
                    + (site["cleared"]?.Value<bool>() == true ? "Зачищена; награда ожидает участников" : "Награда после зачистки");
            }
            if (siteKind == "anomalyCluster")
                return "        <color=#6ce7e5>" + (site["displayName"]?.ToString() ?? "Скопление аномалий") + "</color>\n\n"
                    + "Цель: поиск артефактов\n"
                    + "Опасность: несколько действующих полей\n"
                    + "Период активности: всегда\n\n"
                    + "Возможная добыча: артефакты";
            if (site?["kind"]?.ToString() == "lair")
            {
                string lairName = site["displayName"]?.ToString() ?? "Логово";
                int lairTier = Mathf.Max(1, zone?["tier"]?.Value<int>() ?? zone?["difficulty"]?.Value<int>() ?? 1);
                return "        <color=#d75a46>" + lairName + "</color>\n\n"
                    + "Цель: зачистить охрану логова\n"
                    + "Сложность: T" + lairTier + "\n"
                    + "После зачистки: обыск тайника\n"
                    + "Восстановление: 5 минут";
            }
            string name = HuntingName(site).Replace("Угодья", "Территория");
            int tier = Mathf.Max(1, zone?["tier"]?.Value<int>() ?? zone?["difficulty"]?.Value<int>() ?? 1);
            string difficulty = tier <= 1 ? "низкая" : tier <= 2 ? "средняя" : tier <= 3 ? "высокая" : "очень высокая";
            return "        <color=#d75a46>" + name + "</color>\n\n"
                + "Цель: охота на мутантов\n"
                + "Сложность: " + difficulty + "\n"
                + "Период активности: всегда\n\n"
                + "Возможная добыча с мутантов:";
        }

        // The Editor can enter Play Mode before its authored overview is rebaked.
        // Restore authored sites if a running server still serves an older map.
        // Existing server markers keep their live owner and capture progress.
        private void MergeBundledStaticSites(JObject bundled)
        {
            if (_world == null || bundled == null) return;
            foreach (JToken token in bundled["zones"] as JArray ?? new JArray())
            {
                if (!(token is JObject source) || !_zonesById.TryGetValue(source["id"]?.ToString() ?? "", out JObject zone)) continue;
                foreach (JToken marker in source["alifeSites"] as JArray ?? new JArray())
                {
                    if (!(marker is JObject site) ||
                        (site["kind"]?.ToString() != "huntingGround"
                            && site["kind"]?.ToString() != "anomalyCluster"
                            && site["kind"]?.ToString() != "outpost"
                            && site["kind"]?.ToString() != "raiderBase")) continue;
                    JArray sites = zone["alifeSites"] as JArray;
                    if (sites == null) { sites = new JArray(); zone["alifeSites"] = sites; }
                    string id = site["id"]?.ToString() ?? "";
                    bool present = false;
                    foreach (JToken current in sites)
                        if (current is JObject currentSite && currentSite["id"]?.ToString() == id)
                        {
                            present = true;
                            // A running server can still publish the older marker shape.
                            // Authored map geometry stays available to the current editor build.
                            if (site["outline"] is JArray outline && !JToken.DeepEquals(currentSite["outline"], outline))
                            {
                                currentSite["outline"] = outline.DeepClone();
                            }
                            break;
                        }
                    if (present) continue;
                    sites.Add(site.DeepClone());
                }
            }
            // Zone objects are already indexed by reference. The next visible map
            // layout reads the merged markers without rebuilding its texture.
        }

        internal JObject FindAlifeSite(string locationId, string siteId)
        {
            if (string.IsNullOrEmpty(locationId) || string.IsNullOrEmpty(siteId)) return null;
            LoadBundledWorld();
            if (!_zonesById.TryGetValue(locationId, out JObject zone)) return null;
            foreach (JToken token in zone["alifeSites"] as JArray ?? new JArray())
                if (token is JObject site && site["id"]?.ToString() == siteId) return site;
            return null;
        }

        private static RoaHuntingGroundAreaGraphic MakeHuntingArea(RectTransform parent)
        {
            RectTransform rect = Child("HuntingTerritory", parent);
            Place(rect, 0f, 0f, 1f, 1f, Vector2.zero, Vector2.zero);
            rect.gameObject.AddComponent<CanvasRenderer>();
            var graphic = rect.gameObject.AddComponent<RoaHuntingGroundAreaGraphic>();
            graphic.color = HuntingColor;
            graphic.raycastTarget = false;
            rect.SetAsFirstSibling();
            graphic.gameObject.SetActive(false);
            return graphic;
        }

        private static Text MakeHuntingTooltip(RectTransform parent, bool magnify, out HuntingInset inset)
        {
            inset = null;
            RectTransform box = Child("HuntingTooltip", parent);
            box.anchorMin = box.anchorMax = new Vector2(0.5f, 0.5f);
            box.sizeDelta = new Vector2(240f, 158f);
            Image bg = box.gameObject.AddComponent<Image>();
            bg.color = new Color(0.075f, 0.075f, 0.073f, 0.97f);
            bg.raycastTarget = false;
            RectTransform header = Child("Header", box);
            Place(header, 0f, 1f, 1f, 1f, new Vector2(0f, -27f), Vector2.zero);
            Image headerBg = header.gameObject.AddComponent<Image>();
            headerBg.color = new Color(0.035f, 0.035f, 0.034f, 0.94f);
            headerBg.raycastTarget = false;
            RectTransform divider = Child("LootDivider", box);
            Place(divider, 0f, 0f, 1f, 0f, new Vector2(8f, 50f), new Vector2(-8f, 51f));
            Image dividerImage = divider.gameObject.AddComponent<Image>();
            dividerImage.color = new Color(0.38f, 0.38f, 0.36f, 0.75f);
            dividerImage.raycastTarget = false;
            Text label = Label("Text", box, 10, TextAnchor.UpperLeft, new Color(0.75f, 0.75f, 0.72f));
            label.horizontalOverflow = HorizontalWrapMode.Wrap;
            label.supportRichText = true;
            Place(label.rectTransform, 0f, 0f, 1f, 1f, new Vector2(8f, 5f), new Vector2(-7f, -6f));
            RectTransform icon = Child("Species", box);
            icon.anchorMin = icon.anchorMax = new Vector2(0f, 1f);
            icon.anchoredPosition = new Vector2(14f, -14f);
            icon.sizeDelta = new Vector2(19f, 19f);
            RoaHuntingGroundGlyph glyph = icon.gameObject.AddComponent<RoaHuntingGroundGlyph>();
            glyph.color = HuntingColor;
            glyph.raycastTarget = false;
            RectTransform reward = Child("MonsterLoot", box);
            reward.anchorMin = reward.anchorMax = new Vector2(0f, 0f);
            reward.anchoredPosition = new Vector2(17f, 18f);
            reward.sizeDelta = new Vector2(23f, 23f);
            Image rewardSlot = reward.gameObject.AddComponent<Image>();
            rewardSlot.color = new Color(0.13f, 0.13f, 0.12f, 0.96f);
            rewardSlot.raycastTarget = false;
            RectTransform rewardIcon = Child("TrophyIcon", reward);
            Place(rewardIcon, 0f, 0f, 1f, 1f, new Vector2(2f, 2f), new Vector2(-2f, -2f));
            RawImage trophy = rewardIcon.gameObject.AddComponent<RawImage>();
            trophy.texture = Resources.Load<Texture2D>("RealmUi/items/item_trophy");
            trophy.raycastTarget = false;
            inset = new HuntingInset { Glyph = glyph, Reward = trophy };
            box.gameObject.SetActive(false);
            return label;
        }

        private void BuildFlatHuntingUi()
        {
            _flatHuntingArea = MakeHuntingArea(_labels);
            _flatHuntingTooltip = MakeHuntingTooltip(_panel, true, out _flatHuntingInset);
        }

        private void BuildViewHuntingUi()
        {
            _viewHuntingArea = MakeHuntingArea(_viewLabels);
            _viewHuntingTooltip = MakeHuntingTooltip(_view, true, out _viewHuntingInset);
        }

        private void BuildPreviewHuntingUi()
        {
            _previewHuntingArea = MakeHuntingArea(_previewLabels);
            _previewHuntingTooltip = MakeHuntingTooltip(_card, false, out _previewHuntingInset);
        }

        private static HuntingMarker TakeHuntingMarker(List<HuntingMarker> pool, int index, RectTransform parent)
        {
            if (index >= pool.Count)
            {
                RectTransform rect = Child("MonsterHuntingGround", parent);
                rect.anchorMin = rect.anchorMax = new Vector2(0.5f, 0.5f);
                rect.sizeDelta = new Vector2(30f, 30f);
                var glyph = rect.gameObject.AddComponent<RoaHuntingGroundGlyph>();
                glyph.color = HuntingColor;
                glyph.raycastTarget = false;
                pool.Add(new HuntingMarker { Glyph = glyph });
            }
            HuntingMarker marker = pool[index];
            marker.Glyph.gameObject.SetActive(true);
            return marker;
        }

        private void ResetHuntingMarkers(List<HuntingMarker> pool)
        {
            foreach (HuntingMarker marker in pool)
            {
                marker.Glyph.gameObject.SetActive(false);
                marker.Site = null;
                marker.Zone = null;
            }
        }

        private void LayoutFlatHuntingMarker(ref int count, JObject zone, JObject site, Vector2 at)
        {
            HuntingMarker marker = TakeHuntingMarker(_flatHuntingMarkers, count++, _labels);
            marker.Zone = zone;
            marker.Site = site;
            SetSiteGlyph(marker.Glyph, site);
            marker.Glyph.SetIconVisible(true);
            RectTransform rect = marker.Glyph.rectTransform;
            rect.anchorMin = rect.anchorMax = new Vector2(0f, 1f);
            rect.anchoredPosition = at;
            float size = site["kind"]?.ToString() == "lair"
                ? Mathf.Clamp(_map.rect.width / Mathf.Max(1, _cols) * 0.42f, 14f, 25f) : 30f;
            rect.sizeDelta = new Vector2(size, size);
            marker.Glyph.SetIconSize(size);
        }

        private void LayoutViewHuntingMarker(ref int count, JObject zone, JObject site)
        {
            HuntingMarker marker = TakeHuntingMarker(_viewHuntingMarkers, count++, _viewLabels);
            marker.Zone = zone;
            marker.Site = site;
            SetSiteGlyph(marker.Glyph, site);
            if (_map3D != null)
            {
                string species = site["speciesId"]?.ToString() ?? string.Empty;
                string kind = site["kind"]?.ToString();
                if (kind == "lair")
                    _map3D.ShowLairIcon(site["id"]?.ToString(), SiteWorldPoint(zone, site, _zoneKm), species);
                else if (kind == "outpost" || kind == "caravan" || kind == "patrol" || kind == "raiderBase")
                    _map3D.ShowWorldSiteIcon(site["id"]?.ToString(), SiteWorldPoint(zone, site, _zoneKm), kind,
                        RoaWorldSiteIconCatalog.FactionForSite(site));
                else if (kind == "anomalyCluster")
                    _map3D.ShowHuntingIcon(site["id"]?.ToString(), SiteWorldPoint(zone, site, _zoneKm),
                        RoaWorldSiteIconCatalog.Texture(kind));
                else
                {
                    string icon = species.Contains("listener") ? "listener" : species.Contains("dust") ? "dustling" : "gari";
                    _map3D.ShowHuntingIcon(site["id"]?.ToString(), SiteWorldPoint(zone, site, _zoneKm),
                        Resources.Load<Texture2D>("RealmUi/Hunting/" + icon));
                }
            }
            // The grounded decal is the visible icon and its projected mesh is
            // the hover target; a fixed-size UI rectangle drifts at close zoom.
            marker.Glyph.color = new Color(1f, 1f, 1f, 0f);
            marker.Glyph.SetIconVisible(false);
        }

        private void LayoutPreviewHuntingMarker(ref int count, JObject zone, JObject site, Vector2 at)
        {
            HuntingMarker marker = TakeHuntingMarker(_previewHuntingMarkers, count++, _previewLabels);
            marker.Zone = zone;
            marker.Site = site;
            SetSiteGlyph(marker.Glyph, site);
            marker.Glyph.SetIconVisible(true);
            RectTransform rect = marker.Glyph.rectTransform;
            rect.anchorMin = rect.anchorMax = new Vector2(0f, 1f);
            rect.anchoredPosition = at;
            rect.sizeDelta = new Vector2(29f, 29f);
            marker.Glyph.SetIconSize(29f);
        }

        private void UpdatePreviewHuntingHover()
        {
            if (_previewHuntingArea == null || _previewHuntingTooltip == null || !ZoneWindowOpen) return;
            Vector2 cursor = Input.touchCount > 0 ? Input.GetTouch(0).position : (Vector2)Input.mousePosition;
            HuntingMarker hovered = null;
            if (Input.mousePresent || Input.touchCount > 0)
            {
                foreach (HuntingMarker marker in _previewHuntingMarkers)
                {
                    if (marker.Site != null && marker.Glyph.gameObject.activeInHierarchy &&
                        RectTransformUtility.RectangleContainsScreenPoint(marker.Glyph.rectTransform, cursor, CanvasCamera))
                    { hovered = marker; break; }
                }
            }
            ShowPreviewHuntingHover(hovered, cursor);
        }

        private void ShowPreviewHuntingHover(HuntingMarker hovered, Vector2 cursor)
        {
            if (hovered == null)
            {
                _previewHuntingArea.gameObject.SetActive(false);
                _previewHuntingTooltip.transform.parent.gameObject.SetActive(false);
                return;
            }
            bool hunting = hovered.Site["kind"]?.ToString() == "huntingGround"
                || hovered.Site["kind"]?.ToString() == "anomalyCluster";
            _previewHuntingArea.color = hovered.Site["kind"]?.ToString() == "anomalyCluster"
                ? new Color(0.42f, 0.91f, 0.90f, 1f) : HuntingColor;
            if (!hunting) _previewHuntingArea.gameObject.SetActive(false);
            else
            {
                Vector2 centre = PreviewPosition(SiteUv(hovered.Site));
                float scale = PreviewSize / ((1f + 2f * _previewMargin) * HuntingZoneMetres);
                var boundary = new List<Vector2>(5);
                foreach (Vector2 offset in HuntingOutline(hovered.Site))
                {
                    Vector2 point = centre + new Vector2(offset.x, -offset.y) * scale;
                    boundary.Add(new Vector2(_previewLabels.rect.xMin + point.x, _previewLabels.rect.yMax + point.y));
                }
                _previewHuntingArea.SetBoundary(boundary);
            }
            RectTransform box = (RectTransform)_previewHuntingTooltip.transform.parent;
            if (RectTransformUtility.ScreenPointToLocalPointInRectangle(_card, cursor, CanvasCamera, out Vector2 local))
            {
                box.anchoredPosition = new Vector2(Mathf.Clamp(local.x + 150f, -WindowWidth * 0.5f + 148f, WindowWidth * 0.5f - 148f),
                    Mathf.Clamp(local.y - 45f, -WindowHeight * 0.5f + 103f, WindowHeight * 0.5f - 103f));
            }
            _previewHuntingTooltip.text = HuntingTooltipText(hovered.Zone, hovered.Site);
            UpdateHuntingInset(_previewHuntingInset, hovered.Zone, hovered.Site);
            box.gameObject.SetActive(true);
            box.SetAsLastSibling();
        }

        private static Vector2 SiteWorldPoint(JObject zone, JObject site, float zoneKm)
        {
            Vector2 uv = SiteUv(site);
            return new Vector2((RoaWorldMapRoute.Col(zone) + uv.x) * zoneKm,
                (RoaWorldMapRoute.Row(zone) + uv.y) * zoneKm);
        }

        private void UpdateHuntingHover(bool threeD)
        {
            List<HuntingMarker> pool = threeD ? _viewHuntingMarkers : _flatHuntingMarkers;
            Vector2 cursor = Input.mousePosition;
            if (Input.touchCount > 0) cursor = Input.GetTouch(0).position;
            HuntingMarker hovered = null;
            if (Input.mousePresent || Input.touchCount > 0)
            {
                foreach (HuntingMarker marker in pool)
                {
                    if (!marker.Glyph.gameObject.activeInHierarchy || marker.Site == null) continue;
                    string kind = marker.Site["kind"]?.ToString();
                    bool contains = threeD
                        ? _map3D != null && (kind == "lair" || kind == "outpost" || kind == "caravan" || kind == "patrol" || kind == "raiderBase"
                            ? _map3D.LairIconContainsScreenPoint(marker.Site["id"]?.ToString(), cursor)
                            : _map3D.HuntingIconContainsScreenPoint(marker.Site["id"]?.ToString(), cursor))
                        : RectTransformUtility.RectangleContainsScreenPoint(marker.Glyph.rectTransform, cursor, CanvasCamera);
                    if (contains)
                    { hovered = marker; break; }
                }
            }
            ShowHuntingHover(hovered, threeD, cursor);
        }

        private void ShowHuntingHover(HuntingMarker hovered, bool threeD, Vector2 cursor)
        {
            RoaHuntingGroundAreaGraphic area = threeD ? _viewHuntingArea : _flatHuntingArea;
            Text tooltip = threeD ? _viewHuntingTooltip : _flatHuntingTooltip;
            if (area == null || tooltip == null) return;
            if (hovered == null)
            {
                _hoveredHuntingSite = null;
                area.gameObject.SetActive(false);
                if (threeD) _map3D?.ShowHuntingTerritory(null, null);
                tooltip.transform.parent.gameObject.SetActive(false);
                return;
            }
            _hoveredHuntingSite = hovered.Site;
            bool hunting = hovered.Site["kind"]?.ToString() == "huntingGround"
                || hovered.Site["kind"]?.ToString() == "anomalyCluster";
            Color territoryColor = hovered.Site["kind"]?.ToString() == "anomalyCluster"
                ? new Color(0.42f, 0.91f, 0.90f, 1f) : HuntingColor;
            area.color = territoryColor;
            List<Vector2> worldBoundary = hunting ? HuntingWorldOutline(hovered.Zone, hovered.Site, _zoneKm) : null;
            if (!hunting)
            {
                area.gameObject.SetActive(false);
                if (threeD) _map3D?.ShowHuntingTerritory(null, null);
            }
            else if (threeD)
            {
                area.gameObject.SetActive(false);
                _map3D?.ShowHuntingTerritory(hovered.Site["id"]?.ToString(), worldBoundary, territoryColor);
            }
            else
            {
                var boundary = new List<Vector2>(5);
                float scale = _map.rect.width / Mathf.Max(1, _cols);
                foreach (Vector2 point in worldBoundary)
                    boundary.Add(new Vector2(_map.rect.xMin + point.x / _zoneKm * scale,
                        _map.rect.yMax - point.y / _zoneKm * scale));
                area.SetBoundary(boundary);
            }
            RectTransform parent = (RectTransform)tooltip.transform.parent.parent;
            if (RectTransformUtility.ScreenPointToLocalPointInRectangle(parent, cursor, CanvasCamera, out Vector2 tip))
            {
                Rect bounds = parent.rect;
                tip += new Vector2(154f, -86f);
                tip.x = Mathf.Clamp(tip.x, bounds.xMin + 120f, bounds.xMax - 120f);
                tip.y = Mathf.Clamp(tip.y, bounds.yMin + 79f, bounds.yMax - 79f);
                ((RectTransform)tooltip.transform.parent).anchoredPosition = tip;
            }
            tooltip.text = HuntingTooltipText(hovered.Zone, hovered.Site);
            UpdateHuntingInset(threeD ? _viewHuntingInset : _flatHuntingInset, hovered.Zone, hovered.Site);
            tooltip.transform.parent.gameObject.SetActive(true);
            tooltip.transform.parent.SetAsLastSibling();
        }

        private static void UpdateHuntingInset(HuntingInset inset, JObject zone, JObject site)
        {
            if (inset?.Glyph != null) SetSiteGlyph(inset.Glyph, site);
            if (inset?.Reward != null)
                inset.Reward.texture = Resources.Load<Texture2D>(site?["kind"]?.ToString() == "anomalyCluster"
                    ? "RealmUi/items/item_artifactAnchor" : "RealmUi/items/item_trophy");
        }

        private static void SetSiteGlyph(RoaHuntingGroundGlyph glyph, JObject site)
        {
            string kind = site?["kind"]?.ToString();
            if (kind == "outpost" || kind == "caravan" || kind == "patrol" || kind == "raiderBase"
                || kind == "anomalyCluster")
                glyph.SetWorldSite(kind, RoaWorldSiteIconCatalog.FactionForSite(site));
            else if (kind == "lair") glyph.SetLairSpecies(site["speciesId"]?.ToString());
            else glyph.SetSpecies(site?["speciesId"]?.ToString());
        }

        /// <summary>Editor probe: feed a site into the same hover presenter used by the map pointer.</summary>
        public void ShowHuntingForProbe(JObject zone, JObject site)
        {
            EnsureBuilt();
            _root.SetActive(true);
            ShowMode(false);
            _cols = 1;
            _zoneKm = 20f;
            _map.sizeDelta = new Vector2(320f, 320f);
            ResetHuntingMarkers(_flatHuntingMarkers);
            int count = 0;
            LayoutFlatHuntingMarker(ref count, zone, site, new Vector2(160f, -160f));
            ShowHuntingHover(_flatHuntingMarkers[0], false, Vector2.zero);
        }

        public void ClearHuntingForProbe()
        {
            ShowHuntingHover(null, false, Vector2.zero);
            if (_previewHuntingArea != null) ShowPreviewHuntingHover(null, Vector2.zero);
        }
        public void ShowPreviewHuntingForProbe(JObject zone, JObject site)
        {
            EnsureBuilt();
            _root.SetActive(true);
            ShowMode(true);
            _card.gameObject.SetActive(true);
            _previewMargin = 0f;
            ResetHuntingMarkers(_previewHuntingMarkers);
            int count = 0;
            LayoutPreviewHuntingMarker(ref count, zone, site, PreviewPosition(SiteUv(site)));
            Canvas.ForceUpdateCanvases();
            Vector2 markerScreen = RectTransformUtility.WorldToScreenPoint(CanvasCamera,
                _previewHuntingMarkers[0].Glyph.rectTransform.position);
            ShowPreviewHuntingHover(_previewHuntingMarkers[0], markerScreen);
        }
        public int PreviewHuntingBoundaryVerticesForProbe => _previewHuntingArea != null ? _previewHuntingArea.VertexCount : 0;
        public RoaHuntingGroundAreaGraphic PreviewHuntingAreaForProbe => _previewHuntingArea;
        public Texture PreviewHuntingIconForProbe => _previewHuntingMarkers.Count > 0 ? _previewHuntingMarkers[0].Glyph.IconTexture : null;
        public Texture PreviewHuntingTooltipIconForProbe => _previewHuntingInset?.Glyph.IconTexture;
        public bool PreviewHuntingTooltipVisibleForProbe => _previewHuntingTooltip != null
            && _previewHuntingTooltip.transform.parent.gameObject.activeInHierarchy;
        public string PreviewSiteTooltipForProbe => PreviewHuntingTooltipVisibleForProbe
            ? _previewHuntingTooltip.text : string.Empty;
        public float HuntingBoundaryWidthForProbe => _flatHuntingArea != null ? _flatHuntingArea.BoundaryWidth : 0f;
        public int HuntingBoundaryVerticesForProbe => _flatHuntingArea != null ? _flatHuntingArea.VertexCount : 0;

        public bool HuntingTerritoryVisibleForProbe => (_flatHuntingArea != null && _flatHuntingArea.gameObject.activeInHierarchy)
            || (_viewHuntingArea != null && _viewHuntingArea.gameObject.activeInHierarchy)
            || (_previewHuntingArea != null && _previewHuntingArea.gameObject.activeInHierarchy);
        public string HuntingTooltipForProbe => _flatHuntingTooltip != null && _flatHuntingTooltip.transform.parent.gameObject.activeInHierarchy
            ? _flatHuntingTooltip.text : _viewHuntingTooltip != null && _viewHuntingTooltip.transform.parent.gameObject.activeInHierarchy
                ? _viewHuntingTooltip.text : string.Empty;
    }
}
