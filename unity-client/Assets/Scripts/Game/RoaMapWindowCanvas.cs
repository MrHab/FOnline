using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using UnityEngine;
using UnityEngine.UI;

namespace RealmOfAshes.Game
{
    /// <summary>
    /// Окно карты локации — клавиша M, как #map-window в web: заголовок с именем
    /// локации и холст 680×520 с тем же рендером, что у HUD-миникарты
    /// (drawMinimap, 13_minimap_hud_loop.js:194), только крупно.
    ///
    /// Сам рендер не дублируется: окно запрашивает детальный снимок RoaMinimap,
    /// поверх — его же маркеры. Web в этом режиме («legacy») рисует врагов и игрока;
    /// здесь остальные маркеры (игроки, предметы, контейнеры) тоже показаны —
    /// туман войны их и так уже отфильтровал в RoaMinimap.
    /// </summary>
    public sealed class RoaMapWindowCanvas : MonoBehaviour
    {
        private static readonly Color PanelBg = new Color(0.075f, 0.071f, 0.055f, 0.97f);
        private static readonly Color PanelBorder = new Color(0.82f, 0.694f, 0.404f, 0.58f);
        private static readonly Color Ink = new Color(0.937f, 0.867f, 0.678f, 1f);
        private static readonly Color Accent = new Color(1f, 0.82f, 0.42f, 1f);

        public RoaMinimap Minimap;
        public RoaPlayerController Player;
        public bool InputEnabled = true;

        /// <summary>Размер холста web (#minimap 680×520).</summary>
        // Карта локации квадратная: снимок нельзя растягивать, иначе он разойдётся
        // с миром. Окно остаётся прежней ширины, холст стоит по центру.
        private const float MapWidth = 520f;
        private const float MapHeight = 520f;
        private const float PanelWidth = 680f;

        private Canvas _canvas;
        private GameObject _root;
        private Text _title;
        private Text _hint;
        private RawImage _mapImage;
        private RectTransform _markerLayer;
        private readonly List<Image> _markers = new List<Image>();
        private readonly List<RoaHuntingGroundGlyph> _siteIcons = new List<RoaHuntingGroundGlyph>();
        private readonly List<JObject> _visibleSites = new List<JObject>();
        private RectTransform _siteLayer;
        private RoaHuntingGroundAreaGraphic _siteArea;
        private Text _siteTooltip;
        private RoaHuntingGroundGlyph _tooltipIcon;
        private RawImage _siteRewardIcon;
        private JObject _hoveredSite;
        private RectTransform _panel;
        private RectTransform _mapFrame;
        private RectTransform _mapRotor;
        private RectTransform _playerArrow;
        private float _zoom = RoaMinimap.MinZoom;
        private Vector2 _mapFocus = new Vector2(0.5f, 0.5f);
        private Vector2 _lastDragPosition;
        private bool _draggingMap;

        public bool IsOpen { get { return _root != null && _root.activeSelf; } }

        private void Update()
        {
            // Закрываемся только когда bootstrap отключает ввод (меню, кат-сцена).
            // BlocksWorldHud сюда нельзя: он учитывает и это окно —
            // карта закрывала бы себя в кадр открытия.
            if (!InputEnabled)
            {
                if (IsOpen) Close();
                return;
            }

            if (Input.GetKeyDown(KeyCode.M)) Toggle();
            else if (IsOpen && Input.GetKeyDown(KeyCode.Escape)) Close();

            if (IsOpen)
            {
                HandleMapPan();
                if (_mapFrame != null && RectTransformUtility.RectangleContainsScreenPoint(
                    _mapFrame, Input.mousePosition, null))
                {
                    float scroll = Input.mouseScrollDelta.y;
                    if (Mathf.Abs(scroll) > 0.01f) ZoomBy(scroll > 0f ? 1 : -1);
                }
                Refresh();
            }
        }

        public void ZoomBy(int steps)
        {
            _zoom = Mathf.Clamp(Mathf.Round(_zoom + steps), RoaMinimap.MinZoom, RoaMinimap.MaxZoom);
            if (IsOpen) Refresh();
        }

        private void RequestDetailedMap()
        {
            Minimap?.RequestBakedMap();
        }

        private void HandleMapPan()
        {
            if (_mapFrame == null) return;
            if (Input.touchCount > 0)
            {
                Touch touch = Input.GetTouch(0);
                if (touch.phase == TouchPhase.Began)
                {
                    RoaMobileControls mobile = RoaGameBootstrap.Active?.MobileControls;
                    Vector2 gui = new Vector2(touch.position.x, Screen.height - touch.position.y);
                    bool joystickTouch = mobile != null && mobile.ControlsEnabled
                        && RoaMobileControls.IsJoystickStart(gui, Screen.width, Screen.height, Screen.safeArea);
                    _draggingMap = !joystickTouch && RectTransformUtility.RectangleContainsScreenPoint(
                        _mapFrame, touch.position, null);
                    _lastDragPosition = touch.position;
                }
                else if (touch.phase == TouchPhase.Moved && _draggingMap)
                {
                    PanByScreenDelta(touch.position - _lastDragPosition);
                    _lastDragPosition = touch.position;
                }
                else if (touch.phase == TouchPhase.Ended || touch.phase == TouchPhase.Canceled)
                    _draggingMap = false;
                return;
            }

            if (Input.GetMouseButtonDown(0))
            {
                _draggingMap = RectTransformUtility.RectangleContainsScreenPoint(_mapFrame, Input.mousePosition, null);
                _lastDragPosition = Input.mousePosition;
            }
            else if (Input.GetMouseButtonUp(0)) _draggingMap = false;
            else if (_draggingMap && Input.GetMouseButton(0))
            {
                Vector2 position = Input.mousePosition;
                PanByScreenDelta(position - _lastDragPosition);
                _lastDragPosition = position;
            }
        }

        private void PanByScreenDelta(Vector2 screenDelta)
        {
            if (_zoom <= RoaMinimap.MinZoom) return;
            float pixelsPerMapUnit = Mathf.Max(0.01f, MapWidth * RoaMinimap.CameraAlignScale
                * _zoom * (_canvas != null ? _canvas.scaleFactor : 1f));
            float radians = RoaMinimap.CameraAlignDeg * Mathf.Deg2Rad;
            float sin = Mathf.Sin(radians);
            float cos = Mathf.Cos(radians);
            Vector2 unrotated = new Vector2(screenDelta.x * cos + screenDelta.y * sin,
                -screenDelta.x * sin + screenDelta.y * cos);
            _mapFocus = new Vector2(
                Mathf.Clamp01(_mapFocus.x - unrotated.x / pixelsPerMapUnit),
                Mathf.Clamp01(_mapFocus.y - unrotated.y / pixelsPerMapUnit));
        }

        public void Toggle()
        {
            if (IsOpen) Close();
            else Open();
        }

        public void Open()
        {
            // Карта локации — окно: терминал и карта мира при этом закрываются.
            RoaGameBootstrap.FocusGameplayWindow(this);
            EnsureBuilt();
            _mapFocus = new Vector2(0.5f, 0.5f);
            _draggingMap = false;
            RequestDetailedMap();
            _root.SetActive(true);
            Refresh();
        }

        public void Close()
        {
            if (_root != null) _root.SetActive(false);
            _draggingMap = false;
            _hoveredSite = null;
            if (_siteArea != null) _siteArea.gameObject.SetActive(false);
            if (_siteTooltip != null) _siteTooltip.transform.parent.gameObject.SetActive(false);
        }

        private void EnsureBuilt()
        {
            if (_root != null) return;

            var canvasGo = new GameObject("MapWindowCanvas", typeof(RectTransform), typeof(Canvas),
                                          typeof(CanvasScaler), typeof(GraphicRaycaster));
            canvasGo.transform.SetParent(transform, false);
            _canvas = canvasGo.GetComponent<Canvas>();
            _canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            _canvas.sortingOrder = 41;
            var scaler = canvasGo.GetComponent<CanvasScaler>();
            RoaUiScale.Apply(scaler);

            _root = new GameObject("MapWindow", typeof(RectTransform));
            var rootRect = (RectTransform)_root.transform;
            rootRect.SetParent(canvasGo.transform, false);
            rootRect.anchorMin = Vector2.zero;
            rootRect.anchorMax = Vector2.one;
            rootRect.offsetMin = Vector2.zero;
            rootRect.offsetMax = Vector2.zero;
            var dim = _root.AddComponent<Image>();
            dim.color = new Color(0f, 0f, 0f, 0.4f);

            RectTransform panel = Child("Panel", rootRect);
            _panel = panel;
            panel.anchorMin = panel.anchorMax = new Vector2(0.5f, 0.5f);
            panel.pivot = new Vector2(0.5f, 0.5f);
            panel.sizeDelta = new Vector2(PanelWidth + 32f, MapHeight + 92f);
            var back = panel.gameObject.AddComponent<Image>();
            back.color = PanelBg;
            RoaApocalypseUiKit.StyleWindow(back, true);
            var outline = panel.gameObject.AddComponent<Outline>();
            outline.effectColor = PanelBorder;
            outline.effectDistance = new Vector2(1.5f, -1.5f);

            _title = Label("Title", panel, 20, TextAnchor.MiddleLeft, Accent, FontStyle.Bold);
            _title.supportRichText = true; // значок тира локации цветом тира
            _title.rectTransform.anchorMin = new Vector2(0f, 1f);
            _title.rectTransform.anchorMax = new Vector2(1f, 1f);
            _title.rectTransform.pivot = new Vector2(0.5f, 1f);
            _title.rectTransform.offsetMin = new Vector2(16f, -44f);
            _title.rectTransform.offsetMax = new Vector2(-176f, -8f);

            Button close = TextButton("Close", panel, "×", 24, out Text closeText);
            var closeRect = (RectTransform)close.transform;
            closeRect.anchorMin = closeRect.anchorMax = new Vector2(1f, 1f);
            closeRect.pivot = new Vector2(1f, 1f);
            closeRect.anchoredPosition = new Vector2(-8f, -8f);
            closeRect.sizeDelta = new Vector2(36f, 32f);
            closeText.color = Accent;
            close.onClick.AddListener(Close);

            // Отсюда же — карта мира с флажком там, где игрок.
            Button world = TextButton("WorldMap", panel, "КАРТА МИРА", 12, out _);
            var worldRect = (RectTransform)world.transform;
            worldRect.anchorMin = worldRect.anchorMax = new Vector2(1f, 1f);
            worldRect.pivot = new Vector2(1f, 1f);
            worldRect.anchoredPosition = new Vector2(-52f, -8f);
            worldRect.sizeDelta = new Vector2(118f, 32f);
            world.onClick.AddListener(() =>
            {
                Close();
                RoaGameBootstrap.Active?.WorldOverview?.Open();
            });

            RectTransform map = Child("Map", panel);
            _mapFrame = map;
            map.anchorMin = new Vector2(0.5f, 1f);
            map.anchorMax = new Vector2(0.5f, 1f);
            map.pivot = new Vector2(0.5f, 1f);
            map.anchoredPosition = new Vector2(0f, -52f);
            map.sizeDelta = new Vector2(MapWidth, MapHeight);
            var mapBack = map.gameObject.AddComponent<Image>();
            mapBack.color = new Color(0.027f, 0.047f, 0.051f, 1f); // #070c0d — фон холста web
            mapBack.raycastTarget = false;

            map.gameObject.AddComponent<RectMask2D>();
            // Карта развёрнута под камеру — так же, как миникарта: квадратная локация
            // видна ромбом, и что на экране вверху, то вверху и на карте.
            RectTransform rotor = Child("Rotor", map);
            _mapRotor = rotor;
            Stretch(rotor, 0f);
            rotor.localRotation = Quaternion.Euler(0f, 0f, RoaMinimap.CameraAlignDeg);
            rotor.localScale = Vector3.one * RoaMinimap.CameraAlignScale;

            _mapImage = Child("Tiles", rotor).gameObject.AddComponent<RawImage>();
            Stretch(_mapImage.rectTransform, 0f);
            _mapImage.raycastTarget = false;
            // Буря выброса поверх карты локации, под метками.
            RoaStormMapOverlay.Attach(rotor).ShowScene();

            _markerLayer = Child("Markers", rotor);
            Stretch(_markerLayer, 0f);
            RectTransform huntingArea = Child("HuntingTerritory", _markerLayer);
            huntingArea.gameObject.AddComponent<CanvasRenderer>();
            _siteArea = huntingArea.gameObject.AddComponent<RoaHuntingGroundAreaGraphic>();
            Stretch(_siteArea.rectTransform, 0f);
            _siteArea.color = new Color(0.94f, 0.32f, 0.24f, 1f);
            _siteArea.raycastTarget = false;
            _siteArea.gameObject.SetActive(false);
            _siteLayer = Child("AlifeSites", _markerLayer);
            Stretch(_siteLayer, 0f);
            BuildCompass(map);

            MapZoomButton(panel, "+", new Vector2(-306f, 212f), 1);
            MapZoomButton(panel, "−", new Vector2(-306f, 172f), -1);

            _playerArrow = Child("Player", _markerLayer);
            _playerArrow.anchorMin = _playerArrow.anchorMax = Vector2.zero;
            _playerArrow.pivot = new Vector2(0.5f, 0.5f);
            _playerArrow.sizeDelta = new Vector2(26f, 26f);
            // Тот же значок, что и на миникарте: «navigation» из Material Design Icons.
            var arrow = _playerArrow.gameObject.AddComponent<Image>();
            arrow.sprite = RoaMinimapPlayerIcon.Sprite;
            arrow.preserveAspect = true;
            arrow.color = new Color(0.902f, 0.839f, 0.561f, 1f); // #e6d68f
            arrow.raycastTarget = false;
            var arrowOutline = _playerArrow.gameObject.AddComponent<Outline>();
            arrowOutline.effectColor = new Color(0f, 0f, 0f, 0.85f);
            arrowOutline.effectDistance = new Vector2(1.6f, -1.6f);

            BuildSiteTooltip(panel);

            _hint = Label("Hint", panel, 12, TextAnchor.MiddleCenter, new Color(Ink.r, Ink.g, Ink.b, 0.55f));
            _hint.rectTransform.anchorMin = new Vector2(0f, 0f);
            _hint.rectTransform.anchorMax = new Vector2(1f, 0f);
            _hint.rectTransform.pivot = new Vector2(0.5f, 0f);
            _hint.rectTransform.offsetMin = new Vector2(16f, 14f);
            _hint.rectTransform.offsetMax = new Vector2(-16f, 38f);
            _hint.text = "M / Esc — закрыть · колесо или +/− — масштаб · перетаскивание — обзор";

            _root.SetActive(false);
        }

        private void Refresh()
        {
            if (Minimap == null) return;
            RequestDetailedMap();

            _title.text = Minimap.TitleWithTier(string.IsNullOrEmpty(Minimap.LocationName) ? "Карта" : Minimap.LocationName);

            if (!Minimap.IsReady)
            {
                _mapImage.enabled = false;
                SetMarkerCount(0);
                SetSiteCount(0);
                ShowSiteHover(null, Vector2.zero);
                _playerArrow.gameObject.SetActive(false);
                return;
            }

            _mapImage.enabled = true;
            // Обе карты используют один запечённый снимок; до загрузки видна схема.
            _mapImage.texture = Minimap.MapTexture;
            RoaMinimap.Viewport(_zoom, _mapFocus, MapWidth, _zoom <= RoaMinimap.MinZoom,
                out float mapScale, out Vector2 mapOffset);
            _mapRotor.localScale = Vector3.one * mapScale;
            _mapRotor.anchoredPosition = mapOffset;
            Vector3 iconScale = Vector3.one / _zoom;

            int count = Minimap.Markers.Count;
            SetMarkerCount(count);
            int shown = 0;
            for (int i = 0; i < count; i++)
            {
                RoaMinimap.Marker marker = Minimap.Markers[i];
                Vector2 p = Minimap.WorldToMapNormalized(marker.Position);
                Image image = _markers[i];
                bool visible = p.x >= 0f && p.y >= 0f && p.x <= 1f && p.y <= 1f;
                image.gameObject.SetActive(visible);
                if (marker.Kind == RoaMinimap.MarkerKind.Lair || marker.Kind == RoaMinimap.MarkerKind.HuntingGround
                    || marker.Kind == RoaMinimap.MarkerKind.RaiderBase || marker.Kind == RoaMinimap.MarkerKind.AnomalyCluster)
                {
                    image.gameObject.SetActive(false);
                    continue;
                }
                if (!visible) continue;
                shown++;
                image.rectTransform.anchoredPosition = new Vector2(p.x * MapWidth, p.y * MapHeight);
                image.rectTransform.localScale = iconScale;
                Style(image, marker.Kind);
                // Узел добычи — цветом своего тира.
                if (marker.Kind == RoaMinimap.MarkerKind.Resource && marker.Tier > 0)
                    image.color = RoaTierData.TierColor(marker.Tier);
            }

            RefreshSites();
            UpdateSiteHover();

            Vector2 player = Minimap.PlayerMapNormalized;
            bool playerVisible = Minimap.HasPlayer && player.x >= 0f && player.y >= 0f && player.x <= 1f && player.y <= 1f;
            _playerArrow.gameObject.SetActive(playerVisible);
            _playerArrow.localScale = iconScale;
            if (playerVisible)
            {
                _playerArrow.anchoredPosition = new Vector2(player.x * MapWidth, player.y * MapHeight);
                _playerArrow.localEulerAngles = new Vector3(0f, 0f, RoaMinimap.PlayerIconRotation(Minimap.PlayerHeading));
            }
        }

        private void SetMarkerCount(int count)
        {
            while (_markers.Count < count)
            {
                RectTransform rect = Child("Marker" + _markers.Count, _markerLayer);
                rect.anchorMin = rect.anchorMax = Vector2.zero;
                rect.pivot = new Vector2(0.5f, 0.5f);
                var image = rect.gameObject.AddComponent<Image>();
                image.raycastTarget = false;
                _markers.Add(image);
            }
            for (int i = count; i < _markers.Count; i++) _markers[i].gameObject.SetActive(false);
            _siteLayer.SetAsLastSibling();
            _playerArrow.SetAsLastSibling();
        }

        private void BuildSiteTooltip(RectTransform panel)
        {
            RectTransform box = Child("AlifeTooltip", panel);
            box.anchorMin = box.anchorMax = new Vector2(0.5f, 0.5f);
            box.sizeDelta = new Vector2(240f, 158f);
            Image background = box.gameObject.AddComponent<Image>();
            background.color = new Color(0.075f, 0.075f, 0.073f, 0.97f);
            background.raycastTarget = false;

            RectTransform header = Child("Header", box);
            header.anchorMin = new Vector2(0f, 1f);
            header.anchorMax = Vector2.one;
            header.offsetMin = new Vector2(0f, -27f);
            header.offsetMax = Vector2.zero;
            Image headerImage = header.gameObject.AddComponent<Image>();
            headerImage.color = new Color(0.035f, 0.035f, 0.034f, 0.94f);
            headerImage.raycastTarget = false;

            _siteTooltip = Label("Text", box, 10, TextAnchor.UpperLeft, new Color(0.75f, 0.75f, 0.72f));
            _siteTooltip.supportRichText = true;
            _siteTooltip.horizontalOverflow = HorizontalWrapMode.Wrap;
            Stretch(_siteTooltip.rectTransform, 8f);
            _siteTooltip.rectTransform.offsetMax = new Vector2(-7f, -6f);
            RectTransform icon = Child("Species", box);
            icon.anchorMin = icon.anchorMax = new Vector2(0f, 1f);
            icon.anchoredPosition = new Vector2(14f, -14f);
            icon.sizeDelta = new Vector2(19f, 19f);
            _tooltipIcon = icon.gameObject.AddComponent<RoaHuntingGroundGlyph>();
            _tooltipIcon.color = new Color(0.94f, 0.32f, 0.24f, 1f);
            _tooltipIcon.raycastTarget = false;

            RectTransform divider = Child("LootDivider", box);
            divider.anchorMin = new Vector2(0f, 0f);
            divider.anchorMax = new Vector2(1f, 0f);
            divider.offsetMin = new Vector2(8f, 50f);
            divider.offsetMax = new Vector2(-8f, 51f);
            Image line = divider.gameObject.AddComponent<Image>();
            line.color = new Color(0.38f, 0.38f, 0.36f, 0.75f);
            line.raycastTarget = false;

            RectTransform reward = Child("MonsterLoot", box);
            reward.anchorMin = reward.anchorMax = Vector2.zero;
            reward.anchoredPosition = new Vector2(17f, 18f);
            reward.sizeDelta = new Vector2(23f, 23f);
            Image rewardSlot = reward.gameObject.AddComponent<Image>();
            rewardSlot.color = new Color(0.13f, 0.13f, 0.12f, 0.96f);
            rewardSlot.raycastTarget = false;
            RectTransform rewardIcon = Child("TrophyIcon", reward);
            Stretch(rewardIcon, 2f);
            RawImage trophy = rewardIcon.gameObject.AddComponent<RawImage>();
            trophy.texture = Resources.Load<Texture2D>("RealmUi/items/item_trophy");
            trophy.raycastTarget = false;
            _siteRewardIcon = trophy;

            box.gameObject.SetActive(false);
        }

        private void SetSiteCount(int count)
        {
            while (_siteIcons.Count < count)
            {
                RectTransform rect = Child("AlifeSite" + _siteIcons.Count, _siteLayer);
                rect.anchorMin = rect.anchorMax = Vector2.zero;
                rect.pivot = new Vector2(0.5f, 0.5f);
                // Keep the species portrait upright while the map follows the camera.
                rect.localRotation = Quaternion.Euler(0f, 0f, -RoaMinimap.CameraAlignDeg);
                var icon = rect.gameObject.AddComponent<RoaHuntingGroundGlyph>();
                icon.color = new Color(0.94f, 0.32f, 0.24f, 1f);
                icon.raycastTarget = false;
                _siteIcons.Add(icon);
            }
            for (int i = count; i < _siteIcons.Count; i++) _siteIcons[i].gameObject.SetActive(false);
        }

        private Vector2 SiteMapPoint(float x, float z)
        {
            return new Vector2(MapWidth * (0.5f + x / (Minimap.MapWidth * RoaCoords.Tile)),
                MapHeight * (0.5f + z / (Minimap.MapDepth * RoaCoords.Tile)));
        }

        private void RefreshSites()
        {
            _visibleSites.Clear();
            JArray sites = Minimap.WorldEvents?.CurrentAlifeSites;
            string locationId = Minimap.LocationId;
            if (sites != null)
            {
                foreach (JToken token in sites)
                {
                    if (!(token is JObject site) || site["locationId"]?.ToString() != locationId) continue;
                    string kind = site["kind"]?.ToString();
                    if (kind != "lair" && kind != "huntingGround" && kind != "anomalyCluster" && kind != "outpost" && kind != "caravan" && kind != "patrol" && kind != "raiderBase") continue;
                    if (kind == "lair" && site["active"]?.Value<bool>() != true) continue;
                    Vector2 point = SiteMapPoint(site["x"]?.Value<float>() ?? 0f, site["z"]?.Value<float>() ?? 0f);
                    if (point.x < 0f || point.x > MapWidth || point.y < 0f || point.y > MapHeight) continue;
                    _visibleSites.Add(site);
                }
            }
            SetSiteCount(_visibleSites.Count);
            for (int i = 0; i < _visibleSites.Count; i++)
            {
                JObject site = _visibleSites[i];
                RoaHuntingGroundGlyph icon = _siteIcons[i];
                icon.gameObject.SetActive(true);
                bool lair = site["kind"]?.ToString() == "lair";
                string species = site["speciesId"]?.ToString() ?? string.Empty;
                string kind = site["kind"]?.ToString();
                if (kind == "outpost" || kind == "caravan" || kind == "patrol" || kind == "raiderBase" || kind == "anomalyCluster")
                    icon.SetWorldSite(kind, RoaWorldSiteIconCatalog.FactionForSite(site));
                else if (lair) icon.SetLairSpecies(species);
                else icon.SetSpecies(species);
                float pixels = 40f; // 28 screen pixels after the rotated map's 1/√2 scale.
                icon.rectTransform.sizeDelta = new Vector2(pixels, pixels);
                icon.rectTransform.localScale = Vector3.one / _zoom;
                icon.SetIconSize(pixels);
                icon.rectTransform.anchoredPosition = SiteMapPoint(site["x"].Value<float>(), site["z"].Value<float>());
            }
            _siteLayer.SetAsLastSibling();
            _playerArrow.SetAsLastSibling();
        }

        private void UpdateSiteHover()
        {
            Vector2 cursor = Input.touchCount > 0 ? Input.GetTouch(0).position : (Vector2)Input.mousePosition;
            JObject hovered = null;
            if (Input.mousePresent || Input.touchCount > 0)
            {
                for (int i = 0; i < _visibleSites.Count; i++)
                    if (RectTransformUtility.RectangleContainsScreenPoint(_siteIcons[i].rectTransform, cursor, null))
                    { hovered = _visibleSites[i]; break; }
            }
            ShowSiteHover(hovered, cursor);
        }

        private void ShowSiteHover(JObject site, Vector2 cursor)
        {
            if (site == null)
            {
                _hoveredSite = null;
                _siteArea.gameObject.SetActive(false);
                _siteTooltip.transform.parent.gameObject.SetActive(false);
                return;
            }
            if (!ReferenceEquals(_hoveredSite, site))
            {
                _hoveredSite = site;
                string kind = site["kind"]?.ToString();
                bool lair = kind == "lair";
                _siteArea.color = kind == "anomalyCluster"
                    ? new Color(0.42f, 0.91f, 0.90f, 1f) : new Color(0.94f, 0.32f, 0.24f, 1f);
                if (kind != "huntingGround" && kind != "anomalyCluster") _siteArea.gameObject.SetActive(false);
                else
                {
                    JObject authored = RoaGameBootstrap.Active?.WorldOverview?.FindAlifeSite(
                        Minimap.LocationId, site["id"]?.ToString());
                    JObject contour = authored != null && authored["outline"] is JArray ? authored : site;
                    float x = site["x"]?.Value<float>() ?? 0f;
                    float z = site["z"]?.Value<float>() ?? 0f;
                    var boundary = new List<Vector2>(5);
                    foreach (Vector2 offset in RoaWorldOverviewCanvas.HuntingOutline(contour))
                    {
                        Vector2 point = SiteMapPoint(x + offset.x, z - offset.y);
                        boundary.Add(point - new Vector2(MapWidth * 0.5f, MapHeight * 0.5f));
                    }
                    _siteArea.SetBoundary(boundary);
                }
                JObject tier = new JObject { ["tier"] = Mathf.Max(1, Minimap.LocationTier) };
                _siteTooltip.text = RoaWorldOverviewCanvas.HuntingTooltipText(tier, site);
                if (kind == "outpost" || kind == "caravan" || kind == "patrol" || kind == "raiderBase" || kind == "anomalyCluster")
                    _tooltipIcon.SetWorldSite(kind, RoaWorldSiteIconCatalog.FactionForSite(site));
                else if (lair) _tooltipIcon.SetLairSpecies(site["speciesId"]?.ToString());
                else _tooltipIcon.SetSpecies(site["speciesId"]?.ToString());
                _siteRewardIcon.texture = Resources.Load<Texture2D>(kind == "anomalyCluster"
                    ? "RealmUi/items/item_artifactAnchor" : "RealmUi/items/item_trophy");
            }
            if (site["kind"]?.ToString() == "raiderBase")
                _siteTooltip.text = RoaWorldOverviewCanvas.HuntingTooltipText(
                    new JObject { ["tier"] = Mathf.Max(1, Minimap.LocationTier) }, site);
            RectTransform box = (RectTransform)_siteTooltip.transform.parent;
            if (RectTransformUtility.ScreenPointToLocalPointInRectangle(_panel, cursor, null, out Vector2 local))
            {
                Rect bounds = _panel.rect;
                box.anchoredPosition = new Vector2(
                    Mathf.Clamp(local.x + 145f, bounds.xMin + 120f, bounds.xMax - 120f),
                    Mathf.Clamp(local.y - 76f, bounds.yMin + 79f, bounds.yMax - 79f));
            }
            box.gameObject.SetActive(true);
            box.SetAsLastSibling();
        }

        /// <summary>Цвета как в drawMinimapActors (13:85), размер в 2.5 раза крупнее миникарты.</summary>
        private static void Style(Image image, RoaMinimap.MarkerKind kind)
        {
            float size;
            image.sprite = kind == RoaMinimap.MarkerKind.Death ? RoaDeathMapMarker.Sprite : null;
            switch (kind)
            {
                case RoaMinimap.MarkerKind.Enemy:
                    image.color = new Color(0.878f, 0.314f, 0.216f); size = 10f; break;
                case RoaMinimap.MarkerKind.FriendlyNpc:
                    image.color = new Color(0.46f, 0.75f, 0.62f); size = 10f; break;
                case RoaMinimap.MarkerKind.ServiceNpc:
                    image.color = new Color(0.95f, 0.75f, 0.30f); size = 13f; break;
                case RoaMinimap.MarkerKind.RemotePlayer:
                    image.color = new Color(0.439f, 0.675f, 0.902f); size = 12f; break;
                case RoaMinimap.MarkerKind.GroundItem:
                    image.color = new Color(0.902f, 0.839f, 0.502f); size = 8f; break;
                case RoaMinimap.MarkerKind.Container:
                    image.color = new Color(0.898f, 0.710f, 0.345f); size = 10f; break;
                case RoaMinimap.MarkerKind.Objective:
                    image.color = new Color(0.95f, 0.78f, 0.25f); size = 15f; break;
                case RoaMinimap.MarkerKind.Threat:
                    image.color = new Color(0.96f, 0.24f, 0.16f); size = 19f; break;
                case RoaMinimap.MarkerKind.Extraction:
                    image.color = new Color(0.42f, 0.82f, 0.40f); size = 17f; break;
                case RoaMinimap.MarkerKind.Death:
                    image.color = Color.white; size = 28f; break;
                default:
                    image.color = new Color(0.78f, 0.62f, 0.30f); size = 8f; break;
            }
            image.rectTransform.sizeDelta = new Vector2(size, size);
        }

        /// <summary>Стороны света по углам окна: карта повёрнута, буквы стоят прямо.</summary>
        private static void BuildCompass(RectTransform frame)
        {
            var sides = new (string Name, Vector2 Anchor, Vector2 Offset)[]
            {
                ("N", new Vector2(0f, 1f), new Vector2(14f, -14f)),
                ("E", new Vector2(1f, 1f), new Vector2(-14f, -14f)),
                ("S", new Vector2(1f, 0f), new Vector2(-14f, 14f)),
                ("W", new Vector2(0f, 0f), new Vector2(14f, 14f))
            };
            foreach ((string name, Vector2 anchor, Vector2 offset) in sides)
            {
                Text label = Label("Compass" + name, frame, 14, TextAnchor.MiddleCenter,
                                   new Color(0.902f, 0.839f, 0.561f, 0.9f), FontStyle.Bold);
                RectTransform rect = label.rectTransform;
                rect.anchorMin = rect.anchorMax = anchor;
                rect.pivot = new Vector2(0.5f, 0.5f);
                rect.anchoredPosition = offset;
                rect.sizeDelta = new Vector2(22f, 20f);
                label.text = name;
            }
        }

        private void MapZoomButton(RectTransform panel, string caption, Vector2 position, int steps)
        {
            Button button = TextButton("MapZoom" + (steps > 0 ? "In" : "Out"), panel,
                caption, 20, out Text label);
            RectTransform rect = (RectTransform)button.transform;
            rect.anchorMin = rect.anchorMax = new Vector2(0.5f, 0.5f);
            rect.pivot = new Vector2(0.5f, 0.5f);
            rect.anchoredPosition = position;
            rect.sizeDelta = new Vector2(34f, 34f);
            label.color = Accent;
            button.onClick.AddListener(() => ZoomBy(steps));
        }

        private static RectTransform Child(string name, RectTransform parent)
        {
            var go = new GameObject(name, typeof(RectTransform));
            var rect = (RectTransform)go.transform;
            rect.SetParent(parent, false);
            return rect;
        }

        private static void Stretch(RectTransform rect, float inset)
        {
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = new Vector2(inset, inset);
            rect.offsetMax = new Vector2(-inset, -inset);
        }

        private static Text Label(string name, RectTransform parent, int size, TextAnchor anchor,
                                  Color color, FontStyle style = FontStyle.Normal)
        {
            RectTransform rect = Child(name, parent);
            var text = rect.gameObject.AddComponent<Text>();
            text.font = RoaUiFont.Default;
            text.fontSize = size;
            text.alignment = anchor;
            text.color = color;
            text.fontStyle = style;
            text.raycastTarget = false;
            text.horizontalOverflow = HorizontalWrapMode.Overflow;
            text.verticalOverflow = VerticalWrapMode.Overflow;
            return text;
        }

        private static Button TextButton(string name, RectTransform parent, string caption, int size, out Text label)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent, false);
            var image = go.AddComponent<Image>();
            image.color = new Color(0f, 0f, 0f, 0.3f);
            var button = go.AddComponent<Button>();
            button.targetGraphic = image;
            label = Label("Label", (RectTransform)go.transform, size, TextAnchor.MiddleCenter, Ink);
            Stretch(label.rectTransform, 2f);
            label.text = caption;
            return button;
        }
    }
}
