using System;
using System.Collections;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Net;
using RealmOfAshes.World;
using UnityEngine;
using UnityEngine.Networking;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using UnityEngine.SceneManagement;

namespace RealmOfAshes.Game
{
    /// <summary>
    /// Карта мира. Основной вид — 3D-сцена мира (RoaWorldMap3D): рельеф, реки, дороги и
    /// города, поверх — сетка зон из /api/world-map с цветом опасности, номерами и
    /// проёмами открытых ворот, места и флажок игрока. Клик по зоне или месту открывает
    /// карточку; «Проложить путь» подсвечивает цепочку зон через открытые ворота, а строка
    /// под миникартой ведёт по ней. Серверные логова, угодья, аванпосты и караваны
    /// имеют свои маркеры. Если сцена не загрузилась, окно рисует плоскую сетку зон.
    /// Открывается кнопкой «КАРТА МИРА» у миникарты и в окне локальной карты, а у проводника —
    /// в режиме выбора города (RoaWorldOverviewCanvas.Travel.cs).
    /// </summary>
    // The 3D map applies pan/zoom/rotation in its LateUpdate (default order 0).
    // Project screen-space labels only after that camera pose is final for this frame.
    [DefaultExecutionOrder(100)]
    public sealed partial class RoaWorldOverviewCanvas : MonoBehaviour
    {
        private static readonly Color PanelBg = new Color(0.055f, 0.066f, 0.052f, 0.94f);
        private static readonly Color PanelBorder = new Color(0.82f, 0.694f, 0.404f, 0.58f);
        private static readonly Color Ink = new Color(0.937f, 0.867f, 0.678f, 1f);
        private static readonly Color MutedInk = new Color(0.72f, 0.7f, 0.6f, 1f);
        private static readonly Color Accent = new Color(1f, 0.82f, 0.42f, 1f);
        private static readonly Color FlagColor = new Color(0.96f, 0.27f, 0.2f, 1f);
        private static readonly Color Void = new Color(0.08f, 0.08f, 0.07f, 1f);
        private static readonly Color Wall = new Color(0.05f, 0.05f, 0.04f, 1f);

        public static readonly Color PeacefulZoneColor = new Color(0.36f, 0.82f, 0.46f, 1f);
        public static readonly Color BlueZoneColor = new Color(0.33f, 0.62f, 1f, 1f);
        public static readonly Color YellowZoneColor = new Color(0.97f, 0.8f, 0.3f, 1f);
        public static readonly Color RedZoneColor = new Color(0.9f, 0.2f, 0.14f, 1f);
        public static readonly Color BlackZoneColor = new Color(0.36f, 0.06f, 0.24f, 1f);
        private const int PixelsPerZone = 32;
        // Подписи 3D-вида: номера зон — только вблизи, имена мест — ближе среднего, столицы — всегда.
        private const float ZoneNumbersDistance = 16f;
        private const float PlaceNamesDistance = 24f;
        private const float PlacePickKm = 7f;

        public RoaSocketClient Socket;
        public RoaMinimap Minimap;
        public RoaLocationLoader Loader;
        public bool InputEnabled = true;

        private Canvas _canvas;
        private GameObject _root;
        private Image _backdrop;
        private RectTransform _panel;
        private Text _flatTitle;
        private Text _subtitle;
        private Text _status;
        private RectTransform _map;
        private RawImage _mapImage;
        private RectTransform _labels;
        private RectTransform _flag;
        private Text _pointer;
        private Texture2D _texture;

        private RectTransform _view;
        private RectTransform _viewTop;
        private RectTransform _viewBottom;
        private Text _viewLegend;
        private Text _viewControls;
        private RectTransform _viewFocus;
        private RectTransform _viewClose;
        private Image _mapShiftPanel;
        private Text _mapShiftText;
        private RoaKromkaShiftAndDetector _shiftSource;
        private float _chromeScale;
        private Vector2 _chromeViewport;
        private string _chromeWarning;
        private string _chromeTravelText;
        private bool _chromeMobile;
        private bool _chromeTravel;
        private Color _chromeWarningColor;
        private float _viewChromeTopReserve;
        private float _viewChromeBottomReserve;
        private Text _viewTitle;
        private Text _viewSubtitle;
        private Text _viewStatus;
        private Image _preparationFill;
        private RectTransform _viewLabels;
        private RectTransform _card;
        private Text _cardTitle;
        private Text _cardBody;
        private Button _routeButton;
        private Text _routeButtonLabel;
        private Text _routeHint;
        private readonly List<Text> _viewLabelPool = new List<Text>();
        private readonly RoaWorldMapLabelAnchors _staticLabelAnchors = new RoaWorldMapLabelAnchors();
        private RoaUnityGlobalMapScene _labelSource;
        private RoaWorldMapSectorAppearance[] _labelSectors;
        private RoaWorldExteriorSurface[] _labelExteriors;
        private Func<Vector2, Vector3> _sampleLabelAnchor;
        public int StaticLabelAnchorCount => _staticLabelAnchors.Count;
        public int StaticLabelHeightQueries => _staticLabelAnchors.HeightQueries;
        public int StaticLabelMaximumQueriesInFrame => _staticLabelAnchors.MaximumQueriesInFrame;
        public int StaticLabelAnchorInvalidations => _staticLabelAnchors.Invalidations;

        /// <summary>For a producer which edits mesh contents in place without replacing the mesh asset.</summary>
        public void InvalidateStaticLabelAnchors() => _staticLabelAnchors.Invalidate();

        private RoaWorldMap3D _map3D;
        private bool _use3D = true;
        private JObject _world;
        private JObject _caravanPositions;
        private JObject _raiderBaseSites;
        private readonly Dictionary<string, JObject> _zonesById = new Dictionary<string, JObject>(StringComparer.Ordinal);
        private readonly HashSet<string> _capitals = new HashSet<string>(StringComparer.Ordinal);
        private readonly List<Text> _labelPool = new List<Text>();
        private bool _loading;
        private Texture2D _bakedOverview;
        private JObject _bundledWorld;
        private bool _bundledLoaded;
        private bool _opening3D;
        private bool _prewarming3D;
        private int _openRevision;
        private string _shownPreparedRenderIssue;
        private int _cols = 19;
        private int _rows = 15;
        private float _zoneKm = 20f;

        private JObject _selectedZone;
        private JObject _selectedPlace;
        private string _routeTargetZone = string.Empty;
        private string _routeTargetName = string.Empty;
        private string _routeFromZone = string.Empty;
        private float _arrivedUntil;
        private float _nextRouteCheck;

        /// <summary>Состояние игрока для проб без сокета.</summary>
        public JObject ProbeSelf;

        public bool IsOpen { get { return _root != null && _root.activeSelf; } }
        private JObject CurrentSelf { get { return Socket?.Session?.Self ?? ProbeSelf; } }
        public bool Uses3D { get { return _use3D && _map3D != null && _map3D.IsOpen; } }
        public RoaWorldMap3D Map3D { get { return _map3D; } }
        /// <summary>The map shows the same live warning in its own readable, non-overlapping strip.</summary>
        public bool PresentsShiftWarning => IsOpen && _view != null && _view.gameObject.activeSelf
            && _mapShiftPanel != null && _mapShiftPanel.gameObject.activeSelf;
        public string RouteHint { get { return _routeHint != null ? _routeHint.text : string.Empty; } }

        /// <summary>Порядок опасности: 0 мирная … 4 чёрная, -1 — вне мира.</summary>
        public static int DangerRank(string mode)
        {
            switch ((mode ?? string.Empty).ToLowerInvariant())
            {
                case "peaceful": return 0;
                case "pve": return 1;
                case "pvp": return 2;
                case "pvpfulldrop": return 3;
                case "pvpblack": return 4;
                default: return -1;
            }
        }

        public static Color DangerZoneColor(string mode)
        {
            switch (DangerRank(mode))
            {
                case 0: return PeacefulZoneColor;
                case 1: return BlueZoneColor;
                case 3: return RedZoneColor;
                case 4: return BlackZoneColor;
                default: return YellowZoneColor;
            }
        }

        public static string DangerLegendText()
        {
            return "<color=#5cd175>•</color> мирная  <color=#549eff>•</color> синяя — PvE, вещи при себе  "
                + "<color=#f7cc4d>•</color> жёлтая — PvP, вещи при себе  <color=#e63324>•</color> красная — выпадает инвентарь  "
                + "<color=#9e1452>•</color> чёрная — выпадает всё";
        }

        /// <summary>Тир зоны или места из /api/world-map (0 — не пришёл).</summary>
        public static int Tier(JObject row) => row?["tier"]?.ToObject<int?>() ?? 0;

        /// <summary>Строка карточки о тире: какие здесь ресурсы и враги.</summary>
        public static string TierRulesText(int tier)
        {
            if (tier < 1) return string.Empty;
            return "Тир " + RoaTierData.Badge(tier) + ": ресурсы и враги только " + tier + "-го тира";
        }

        /// <summary>Семейство ресурсов по-русски: ore → «руда».</summary>
        public static string FamilyName(string family)
        {
            switch (family)
            {
                case "ore": return "руда";
                case "wood": return "дерево";
                case "fiber": return "волокно";
                case "oil": return "нефть";
                case "hide": return "шкуры";
                default: return family ?? string.Empty;
            }
        }

        /// <summary>
        /// Строки карточки об угодьях (библия, 4.5): чьи угодья и три семейства
        /// ресурсов по убыванию, а если зона — жила, то её имя и тир.
        /// </summary>
        public static string GroundsText(JObject zone)
        {
            var text = new System.Text.StringBuilder();
            JObject grounds = zone?["grounds"] as JObject;
            if (grounds != null)
            {
                var families = new List<string>();
                foreach (JToken token in grounds["families"] as JArray ?? new JArray()) families.Add(FamilyName(token?.ToString()));
                text.Append(grounds["name"]?.ToString() ?? "Угодья").Append(": ").Append(string.Join(", ", families));
            }
            JObject hotspot = zone?["hotspot"] as JObject;
            if (hotspot != null)
            {
                if (text.Length > 0) text.Append('\n');
                int tier = hotspot["tier"]?.ToObject<int?>() ?? 0;
                text.Append("Жила ").Append(tier > 0 ? RoaTierData.Badge(tier) + ": " : ": ")
                    .Append(hotspot["name"]?.ToString() ?? string.Empty)
                    .Append(" — ").Append(FamilyName(hotspot["family"]?.ToString())).Append(" ×2");
            }
            return text.ToString();
        }

        public static string DangerRulesText(string mode)
        {
            switch (DangerRank(mode))
            {
                case 0: return "мирная: PvP нет, вещи при себе";
                case 1: return "синяя: PvE, вещи при себе";
                case 3: return "красная: PvP, при смерти выпадает инвентарь";
                case 4: return "чёрная: PvP, при смерти выпадает всё";
                default: return "жёлтая: PvP, вещи при себе";
            }
        }

        private void Update()
        {
            if (!InputEnabled)
            {
                if (IsOpen) Close();
                UpdateRouteHint();
                return;
            }
            UpdateRouteHint();
            if (IsOpen && _use3D && !_opening3D && _map3D != null
                && _map3D.PreparedRenderIssue != null)
            {
                string issue = _map3D.PreparedRenderIssue;
                if (_shownPreparedRenderIssue != issue)
                {
                    _shownPreparedRenderIssue = issue;
                    InvalidatePreparedPreview();
                    _map3D.Close(); ReleasePreparedRoads();
                    Show3DError(issue);
                }
                return;
            }
            if (IsOpen && !Uses3D && _preparationFill != null
                && _preparationFill.transform.parent.gameObject.activeSelf)
                RefreshPreparation3D();
            if (!IsOpen || _world == null) return;
            if (Uses3D)
            {
                _map3D.InputEnabled = true;
                return;
            }
            UpdateDeathMarker(false);
            UpdateHuntingHover(false);
            UpdatePreviewHuntingHover();
            if (_map == null) return;
            // Плоский вид: зона под курсором — её номер, название и цвет.
            if (Input.mousePresent && RectTransformUtility.ScreenPointToLocalPointInRectangle(_map, Input.mousePosition, null, out Vector2 local))
            {
                JObject zone = ZoneAtLocalPoint(local);
                _pointer.text = zone == null ? string.Empty : ZoneCaption(zone);
            }
        }

        private void LateUpdate()
        {
            if (!IsOpen) return;
            RefreshViewChrome();
            if (!Uses3D) return;
            UpdateStormView();
            LayoutViewLabels();
            UpdateDeathMarker(true);
            UpdateHuntingHover(true);
            UpdatePreviewHuntingHover();
            LayoutTravelButtons();
            UpdateCompass();
        }

        private void OnDestroy()
        {
            if(_preparedRoads!=null){if(_map3D!=null)_map3D.Close();ReleasePreparedRoads();}
            if (Socket != null) Socket.OnCaravanPositions -= ApplyCaravanPositions;
            if (Socket != null) Socket.OnRaiderBaseSites -= ApplyRaiderBaseSites;
            if (Socket != null) Socket.OnAlifeUpdate -= ApplyAlifeSiteOwnership;
            ReleaseZoneWindow();
            if (_texture != null) Destroy(_texture);
        }

#if UNITY_EDITOR
        public new Coroutine StartCoroutine(IEnumerator routine) => base.StartCoroutine(RoaStartupCoroutineObserver.WrapIfOwned(this, routine));
#endif

        private void Start()
        {
            if (Socket != null) Socket.OnCaravanPositions += ApplyCaravanPositions;
            if (Socket != null) Socket.OnRaiderBaseSites += ApplyRaiderBaseSites;
            if (Socket != null) Socket.OnAlifeUpdate += ApplyAlifeSiteOwnership;
            EnsureBuilt();
            LoadBundledWorld();
            EnsureMap3D();
            LayoutLabels(1f); // Allocate the label pool before the first click.
            // The browser shares its bounded native heap with the live location.
            // Loading a closed overview here can stop otherwise playable entry;
            // its explicit OpenFor request starts the same preparation below.
            if (_use3D && Application.isPlaying && MapPreparationPlatform != RuntimePlatform.WebGLPlayer)
                StartCoroutine(Prewarm3D());
        }

        private void LoadBundledWorld()
        {
            if (_bundledLoaded) return;
            _bundledLoaded = true;
            TextAsset cached = Resources.Load<TextAsset>("RealmOfAshes/WorldMapOverview");
            if (cached == null) return;
            _bundledWorld = JObject.Parse(cached.text);
            if (_world == null) ApplyWorld(_bundledWorld);
            else MergeBundledStaticSites(_bundledWorld);
        }

        private void EnsureMap3D()
        {
            if (_map3D != null) return;
            _map3D = GetComponent<RoaWorldMap3D>() ?? gameObject.AddComponent<RoaWorldMap3D>();
            _map3D.PointPicked += OnPointPicked;
        }

        private bool MobileMap => Application.isMobilePlatform ||
            (RoaGameBootstrap.Active?.MobileControls != null && RoaGameBootstrap.Active.MobileControls.ControlsEnabled);

        public void Toggle()
        {
            if (IsOpen) Close();
            else Open();
        }

        public void Open()
        {
            EndTravel();
            OpenFor(CurrentSelf);
        }

        /// <summary>Открыть карту для состояния игрока (self сервера); пробы подают своё.</summary>
        public void OpenFor(JObject self)
        {
            // Карта мира — окно: терминал, карта локации и верстак при этом закрываются.
            RoaGameBootstrap.FocusGameplayWindow(this);
            EnsureBuilt();
            LoadBundledWorld();
            _root.SetActive(true);
            ++_openRevision;
            if (_world == null)
            {
                ShowPreparing3D();
                if (!_prewarming3D) StartCoroutine(Prewarm3D());
                if (!_loading) StartCoroutine(FetchWorld(self));
                return;
            }
            if (_use3D && _map3D != null && _map3D.Ready)
            {
                if (!_opening3D) StartCoroutine(Open3D(self));
            }
            else
            {
                ShowPreparing3D();
                if (_use3D && !_prewarming3D) StartCoroutine(Prewarm3D());
            }
            // Refresh live ownership and capture markers whenever the map is opened.
            if (Socket != null && !_loading) StartCoroutine(FetchWorld(self));
        }

        private RoaWorldMapRoadConsumer _preparedRoads;
        private string _preparedRoadIssue;
        private IEnumerator PrepareRoadsIfConfigured()
        {
            _preparedRoadIssue=null;IEnumerator pending=null;
            try
            {
                _preparedRoads=RoaWorldMapRoadConsumer.FindConfigured();
                if(_preparedRoads!=null)
                {
                    if(!_preparedRoads.CanPresent)_map3D.Close();
                    pending=_preparedRoads.PrepareFor(_map3D.MapCamera);
                }
            }
            catch(Exception error)when(!(error is OutOfMemoryException)){_preparedRoadIssue=error.Message;}
            if(pending==null)yield break;
            try
            {
                while(true)
                {
                    bool more;
                    try{more=pending.MoveNext();}catch(Exception error)when(!(error is OutOfMemoryException)){_preparedRoadIssue=error.Message;break;}
                    if(!more)break;yield return pending.Current;
                }
            }
            finally{(pending as IDisposable)?.Dispose();}
            if(_preparedRoads!=null&&!_preparedRoads.CanPresent)
                _preparedRoadIssue=_preparedRoadIssue??_preparedRoads.LastIssue??"Готовые дороги карты недоступны.";
        }
        private void ReleasePreparedRoads()
        {
            if(_preparedRoads!=null)_preparedRoads.StopForClose();
        }

        public void Close()
        {
            ++_openRevision;
            InvalidatePreparedPreview();
            EndTravel();
            _hoveredHuntingSite = null;
            if (_flatHuntingArea != null) _flatHuntingArea.gameObject.SetActive(false);
            if (_viewHuntingArea != null) _viewHuntingArea.gameObject.SetActive(false);
            if (_previewHuntingArea != null) _previewHuntingArea.gameObject.SetActive(false);
            if (_flatHuntingTooltip != null) _flatHuntingTooltip.transform.parent.gameObject.SetActive(false);
            if (_viewHuntingTooltip != null) _viewHuntingTooltip.transform.parent.gameObject.SetActive(false);
            if (_previewHuntingTooltip != null) _previewHuntingTooltip.transform.parent.gameObject.SetActive(false);
            if (_map3D != null) _map3D.Close();
            ReleasePreparedRoads();
            if (_root != null) _root.SetActive(false);
        }

        private IEnumerator FetchWorld(JObject self)
        {
            _loading = true;
            string baseUrl = Loader != null ? Loader.BaseUrl : "http://127.0.0.1:3000";
            using (UnityWebRequest request = UnityWebRequest.Get(baseUrl.TrimEnd('/') + "/api/world-map"))
            {
                request.timeout = 10;
                yield return request.SendWebRequest();
                _loading = false;
                if (request.result != UnityWebRequest.Result.Success)
                {
                    if (_world == null) _status.text = "Карта недоступна: " + request.error;
                    if (_world == null && _use3D) _viewStatus.text = _status.text;
                    yield break;
                }
                try
                {
                    ApplyWorld(JObject.Parse(request.downloadHandler.text)["map"] as JObject);
                    // Keep authored hunting grounds visible when an older server
                    // still serves a map without their markers.
                    MergeBundledStaticSites(_bundledWorld);
                }
                catch (Exception error)
                {
                    _status.text = "Карта не разобрана: " + error.Message;
                    if (_use3D) _viewStatus.text = _status.text;
                    yield break;
                }
            }
            _status.text = string.Empty;
            if (!IsOpen) yield break;
            if (_use3D && _map3D != null && _map3D.Ready && !_opening3D)
                StartCoroutine(Open3D(CurrentSelf ?? self));
            else if (!Uses3D) ShowPreparing3D();
        }

        /// <summary>Подставить карту мира без запроса (пробы).</summary>
        public void ApplyWorld(JObject world)
        {
            if (JToken.DeepEquals(_world, world)) return;
            string selectedZoneId = _selectedZone?["id"]?.ToString();
            string selectedPlaceId = _selectedPlace?["id"]?.ToString();
            _world = world;
            _zonesById.Clear();
            _capitals.Clear();
            if (world == null) return;
            _cols = Mathf.Max(1, world["cols"]?.ToObject<int>() ?? 19);
            _rows = Mathf.Max(1, world["rows"]?.ToObject<int>() ?? 15);
            _zoneKm = Mathf.Max(1f, world["zoneKm"]?.ToObject<float>() ?? 20f);
            foreach (JToken token in world["zones"] as JArray ?? new JArray())
            {
                if (token is JObject zone && !string.IsNullOrEmpty(zone["id"]?.ToString())) _zonesById[zone["id"].ToString()] = zone;
            }
            RoaMobilePartyMapMarkers.ReplaceWorldSites(_zonesById, _caravanPositions);
            MergeRaiderBaseSites(_raiderBaseSites, false);
            foreach (JToken id in world["capitals"] as JArray ?? new JArray()) _capitals.Add(id.ToString());
            _selectedZone = !string.IsNullOrEmpty(selectedZoneId) && _zonesById.TryGetValue(selectedZoneId, out JObject selected)
                ? selected : null;
            _selectedPlace = null;
            foreach (JToken token in _selectedZone?["places"] as JArray ?? new JArray())
                if (token is JObject place && place["id"]?.ToString() == selectedPlaceId) _selectedPlace = place;
            if (_map3D != null && _map3D.Ready && (_map3D.HasZones || _map3D.IsBuildingZones))
            {
                _map3D.SetWorldSize(_cols * _zoneKm, _rows * _zoneKm);
                StartCoroutine(_map3D.RefreshZonesIncrementally(new List<JObject>(_zonesById.Values), _zoneKm, DangerZoneColor));
            }
        }

        private void ApplyCaravanPositions(JObject payload)
        {
            _caravanPositions = payload;
            RoaMobilePartyMapMarkers.ReplaceWorldSites(_zonesById, payload);
            if (!IsOpen) return;
            if (_selectedZone != null) RefreshPreviewSiteMarkers(_selectedZone);
        }

        private void ApplyRaiderBaseSites(JObject payload)
        {
            _raiderBaseSites = payload;
            MergeRaiderBaseSites(payload, true);
        }

        private void MergeRaiderBaseSites(JObject payload, bool refresh)
        {
            if (!(payload?["sites"] is JArray updates) || _zonesById.Count == 0) return;
            bool changed = false;
            foreach (JToken token in updates)
            {
                if (!(token is JObject site) || site["kind"]?.ToString() != "raiderBase"
                    || !_zonesById.TryGetValue(site["locationId"]?.ToString() ?? string.Empty, out JObject zone)) continue;
                JArray sites = zone["alifeSites"] as JArray;
                if (sites == null) { sites = new JArray(); zone["alifeSites"] = sites; }
                JObject current = null;
                foreach (JToken candidate in sites)
                    if (candidate is JObject row && row["id"]?.ToString() == site["id"]?.ToString())
                    { current = row; break; }
                if (current == null) { sites.Add(site.DeepClone()); changed = true; continue; }
                foreach (JProperty property in site.Properties())
                {
                    if (JToken.DeepEquals(current[property.Name], property.Value)) continue;
                    current[property.Name] = property.Value.DeepClone();
                    changed = true;
                }
            }
            if (!refresh || !changed || !IsOpen) return;
            if (Uses3D) LayoutViewLabels();
            else if (_map != null) LayoutLabels(_map.rect.width / Mathf.Max(1, _cols));
            if (_selectedZone != null) RefreshPreviewSiteMarkers(_selectedZone);
        }

        private void ApplyAlifeSiteOwnership(JObject payload)
        {
            string locationId = payload?["locationId"]?.ToString();
            if (string.IsNullOrEmpty(locationId) || !_zonesById.TryGetValue(locationId, out JObject zone)
                || !(payload?["sites"] is JArray updatedSites) || !(zone["alifeSites"] is JArray mapSites)) return;
            bool changed = false;
            foreach (JToken token in updatedSites)
            {
                if (!(token is JObject updated) || updated["kind"]?.ToString() != "outpost") continue;
                foreach (JToken mapToken in mapSites)
                {
                    if (!(mapToken is JObject mapSite) || mapSite["id"]?.ToString() != updated["id"]?.ToString()) continue;
                    string owner = updated["ownerFaction"]?.ToString() ?? string.Empty;
                    if (mapSite["ownerFaction"]?.ToString() != owner)
                    {
                        mapSite["ownerFaction"] = owner;
                        changed = true;
                    }
                    mapSite["capturePercent"] = updated["capturePercent"]?.DeepClone();
                    break;
                }
            }
            if (!changed || !IsOpen) return;
            if (_selectedZone != null && _selectedZone["id"]?.ToString() == locationId)
                RefreshPreviewSiteMarkers(_selectedZone);
        }

        // --- 3D-вид -------------------------------------------------------------------------------------

        private bool BackgroundPrewarmReady()
        {
            if (Loader != null && (Loader.Current == null || Loader.IsLoading)) return false;
            var bootstrap = GetComponent<RoaGameBootstrap>() ?? RoaGameBootstrap.Active;
            // Standalone map previews have no login/player lifecycle. Explicit
            // OpenFor below also remains available while a Bootstrap is loading.
            if (bootstrap == null) return true;
            if (!bootstrap.InGame) return false;
            var view = bootstrap.LocalView;
            if (view == null || !view.Ready || !view.gameObject.activeInHierarchy
                || view.PendingEquipmentVisuals || !string.IsNullOrEmpty(view.WeaponLoadingId)) return false;
            var player = view.GetComponentInParent<RoaPlayerController>();
            return player != null && player.InputEnabled;
        }

        private static RuntimePlatform MapPreparationPlatform
        {
            get
            {
#if UNITY_EDITOR && UNITY_WEBGL
                // Play Mode for the web target uses the player's on-demand map policy.
                return RuntimePlatform.WebGLPlayer;
#else
                return Application.platform;
#endif
            }
        }

        private IEnumerator Prewarm3D() => Prewarm3DForPlatform(MapPreparationPlatform);

        private IEnumerator Prewarm3DForPlatform(RuntimePlatform platform)
        {
            if (platform == RuntimePlatform.WebGLPlayer && !IsOpen) yield break;
            if (_prewarming3D || _map3D != null && _map3D.Ready) yield break;
            _prewarming3D = true;
            try
            {
                // A loaded local scene is not yet an interactive player: EnterWorld
                // can still be waiting for its native body, equipment and weapon.
                // Keep the expensive overview scene behind that foreground work.
                yield return null;
                while (!IsOpen)
                {
                    if (platform == RuntimePlatform.WebGLPlayer) yield break;
                    if (!BackgroundPrewarmReady()) { yield return new WaitForSecondsRealtime(0.25f); continue; }
                    yield return new WaitForSecondsRealtime(1f);
                    // A transition/logout or new foreground visual load during the
                    // grace frame must win again. An explicit map request wins now.
                    if (IsOpen || BackgroundPrewarmReady()) break;
                }
                if (IsOpen) yield return new WaitForSecondsRealtime(0.25f);
                if (platform == RuntimePlatform.WebGLPlayer && !IsOpen) yield break;
                EnsureMap3D();
                _map3D.SetWorldSize(_cols * _zoneKm, _rows * _zoneKm);
                yield return _map3D.Prepare(MobileMap);
                if(_map3D.Ready)yield return PrepareRoadsIfConfigured();
            }
            finally { _prewarming3D = false; }
            if (!_map3D.Ready || _preparedRoadIssue!=null)
            {
                if (IsOpen) Show3DError(_preparedRoadIssue??_map3D.FailReason);
                yield break;
            }
            if (_world != null && !_map3D.HasZones && !_map3D.IsBuildingZones)
                StartCoroutine(_map3D.BuildZonesIncrementally(new List<JObject>(_zonesById.Values), _zoneKm, DangerZoneColor));
            if (IsOpen && !Uses3D && !_opening3D) StartCoroutine(Open3D(CurrentSelf));
        }

        private IEnumerator Open3D(JObject self)
        {
            if (_map3D == null || !_map3D.Ready) yield break;
            _opening3D = true;
            int revision = _openRevision;
            EnsureMap3D();
            _map3D.SetWorldSize(_cols * _zoneKm, _rows * _zoneKm);
            yield return PrepareRoadsIfConfigured();
            yield return _map3D.PrepareRenderView();
            _opening3D = false;
            if (!IsOpen) yield break;
            if (revision != _openRevision) { StartCoroutine(Open3D(CurrentSelf)); yield break; }
            if(_preparedRoadIssue!=null)
            { Show3DError(_preparedRoadIssue);yield break; }
            if (!_map3D.OpenPrepared())
            {
                Debug.LogWarning("[ROA] 3D-карта мира недоступна: " + _map3D.FailReason);
                if (IsOpen) Show3DError(_map3D.FailReason);
                yield break;
            }
            if (!IsOpen)
            {
                _map3D.Close();
                ReleasePreparedRoads();
                yield break;
            }
            _shownPreparedRenderIssue = null;
            _viewStatus.text = string.Empty;
            ShowMode(true);
            if (!_map3D.HasZones && !_map3D.IsBuildingZones)
                StartCoroutine(_map3D.BuildZonesIncrementally(new List<JObject>(_zonesById.Values), _zoneKm, DangerZoneColor));
            RefreshRouteView();
            ApplyTravelView();
            Vector2? player = PlayerPoint(CurrentSelf ?? self, out JObject zone);
            _map3D.SetPlayer(player);
            _viewSubtitle.text = zone != null ? "Вы здесь: " + ZoneCaption(zone) : "Где вы — не видно: вы не в зоне мира.";
            // У проводника в кадре все города: они разбросаны по всему миру.
            RefreshViewChrome();
            if (TravelMode) FitTravelView();
            else _map3D.FocusOn(player ?? new Vector2(_cols * _zoneKm * 0.5f, _rows * _zoneKm * 0.5f), 14f);
            if (_selectedZone != null) ShowCard();
        }

        private void OnPointPicked(Vector2 point)
        {
            int col = Mathf.FloorToInt(point.x / _zoneKm);
            int row = Mathf.FloorToInt(point.y / _zoneKm);
            JObject zone = null;
            foreach (JObject candidate in _zonesById.Values)
            {
                if (RoaWorldMapRoute.Col(candidate) == col && RoaWorldMapRoute.Row(candidate) == row) { zone = candidate; break; }
            }
            if (TravelPick(zone)) return;
            _selectedZone = zone;
            _selectedPlace = null;
            if (zone == null)
            {
                _map3D.SetSelection(null);
                InvalidatePreparedPreview();
                _card.gameObject.SetActive(false);
                return;
            }
            // Место рядом с кликом важнее зоны: карточка называет его.
            float best = PlacePickKm;
            foreach (JToken token in zone["places"] as JArray ?? new JArray())
            {
                if (!(token is JObject place)) continue;
                float distance = (PlacePoint(zone, place) - point).magnitude;
                if (distance < best) { best = distance; _selectedPlace = place; }
            }
            _map3D.SetSelection(_selectedPlace != null ? PlacePoint(zone, _selectedPlace) : ZoneCentre(zone));
            ShowCard();
        }

        private void ToggleRoute()
        {
            if (_selectedZone == null) return;
            string target = RoaWorldMapRoute.Id(_selectedZone);
            if (_routeTargetZone == target)
            {
                ClearRoute();
            }
            else
            {
                _routeTargetZone = target;
                _routeTargetName = _selectedPlace != null
                    ? (_selectedPlace["name"]?.ToString() ?? string.Empty)
                    : (_selectedZone["title"]?.ToString() ?? string.Empty);
                _routeFromZone = string.Empty;
                _arrivedUntil = 0f;
            }
            RefreshRouteView();
            ShowCard();
        }

        private void ClearRoute()
        {
            _routeTargetZone = string.Empty;
            _routeTargetName = string.Empty;
            _routeFromZone = string.Empty;
            _map3D?.ShowRoute(null, _zoneKm);
            if (_routeHint != null) _routeHint.text = string.Empty;
        }

        private void RefreshRouteView()
        {
            if (string.IsNullOrEmpty(_routeTargetZone)) { _map3D?.ShowRoute(null, _zoneKm); return; }
            List<JObject> path = RoaWorldMapRoute.Find(_zonesById, CurrentZoneId(), _routeTargetZone);
            _map3D?.ShowRoute(path, _zoneKm);
            if (_routeHint != null) _routeHint.text = RoaWorldMapRoute.Hint(path, _routeTargetName, CurrentPlaceName());
        }

        /// <summary>Место, из которого игрок ещё должен выйти в свою зону; пусто, если он уже в зоне.</summary>
        private string CurrentPlaceName()
        {
            if (!string.IsNullOrEmpty(SelfZoneId(CurrentSelf))) return string.Empty;
            LocationDefinition current = Loader != null ? Loader.Current : null;
            if (current == null || current.ExitZone == null) return string.Empty;
            return string.IsNullOrEmpty(current.Name) ? "места" : current.Name;
        }

        /// <summary>Строка пути под миникартой следует за игроком: новая зона — новая подсказка.</summary>
        private void UpdateRouteHint()
        {
            if (_routeHint == null) return;
            bool inGame = RoaGameBootstrap.Active != null && RoaGameBootstrap.Active.InGame;
            _routeHint.gameObject.SetActive(inGame && !IsOpen && !string.IsNullOrEmpty(_routeHint.text)
                && !RoaGameBootstrap.BlocksWorldHud);
            if (string.IsNullOrEmpty(_routeTargetZone) || _world == null) return;
            if (_arrivedUntil > 0f)
            {
                if (Time.unscaledTime >= _arrivedUntil) { _arrivedUntil = 0f; ClearRoute(); }
                return;
            }
            if (Time.unscaledTime < _nextRouteCheck) return;
            _nextRouteCheck = Time.unscaledTime + 0.5f;
            // Выход из места в его зону тоже меняет подсказку: «выйдите из…» больше не нужно.
            string zone = CurrentZoneId();
            string here = zone + "|" + CurrentPlaceName();
            if (here == _routeFromZone) return;
            _routeFromZone = here;
            if (zone == _routeTargetZone)
            {
                _routeHint.text = "Вы на месте: «" + _routeTargetName + "».";
                _arrivedUntil = Time.unscaledTime + 8f;
                _map3D?.ShowRoute(null, _zoneKm);
                return;
            }
            RefreshRouteView();
        }

        private void LayoutViewLabels()
        {
            foreach (Text label in _viewLabelPool) label.gameObject.SetActive(false);
            ResetHuntingMarkers(_viewHuntingMarkers);
            if (_map3D == null || !_map3D.IsOpen) return;
            UpdateStaticLabelAnchorContext();
            _map3D.BeginLairIcons();
            int used = 0, huntingUsed = 0;
            LayoutEdgeLetters(ref used);
            LayoutStormLabel(ref used);
            float distance = _map3D.Distance;
            foreach (JObject zone in _zonesById.Values)
            {
                // Тир зоны виден на любом масштабе, номер — вблизи.
                int zoneTier = Tier(zone);
                bool near = distance <= ZoneNumbersDistance;
                if ((near || zoneTier > 0) && StaticLabelPointToScreen(ZoneCentre(zone), 0.12f, out Vector2 centre))
                {
                    Text number = TakeViewLabel(ref used);
                    number.fontSize = near ? 11 : 10;
                    number.color = new Color(1f, 1f, 1f, 0.72f);
                    string badge = RoaTierData.Badge(zoneTier);
                    number.text = near ? "№" + zone["n"] + (badge.Length > 0 ? " " + badge : string.Empty) : badge;
                    PlaceViewLabel(number, centre + new Vector2(0f, 12f));
                }
                // Город занял сектор целиком: его имя стоит в центре сектора и видно всегда.
                string city = zone["city"]?.ToString() ?? string.Empty;
                // Имя города назначения несёт кнопка проводника над ним.
                if (IsTravelTarget(city)) city = string.Empty;
                if (!string.IsNullOrEmpty(city) && StaticLabelPointToScreen(ZoneCentre(zone), 0.35f, out Vector2 cityAt))
                {
                    bool capital = _capitals.Contains(city);
                    Text name = TakeViewLabel(ref used);
                    name.fontSize = capital ? 14 : 12;
                    name.color = capital ? Accent : Ink;
                    name.text = zone["title"]?.ToString() ?? city;
                    PlaceViewLabel(name, cityAt + new Vector2(0f, -6f));
                }
                foreach (JToken token in zone["places"] as JArray ?? new JArray())
                {
                    if (!(token is JObject place)) continue;
                    bool capital = _capitals.Contains(place["id"]?.ToString() ?? string.Empty);
                    if (!capital && distance > PlaceNamesDistance) continue;
                    if (IsTravelTarget(place["id"]?.ToString())) continue;
                    if (!StaticLabelPointToScreen(PlacePoint(zone, place), 0.35f, out Vector2 at)) continue;
                    Text name = TakeViewLabel(ref used);
                    name.fontSize = capital ? 14 : 11;
                    name.color = capital ? Accent : Ink;
                    name.text = (place["name"]?.ToString() ?? string.Empty)
                        + PlaceTierSuffix(zone, place);
                    PlaceViewLabel(name, at + new Vector2(0f, 16f));
                }
                foreach (JToken token in zone["alifeSites"] as JArray ?? new JArray())
                {
                    JObject site = token as JObject;
                    string kind = site?["kind"]?.ToString();
                    if (kind != "huntingGround" && kind != "anomalyCluster" && kind != "outpost" && kind != "lair" && kind != "caravan" && kind != "patrol" && kind != "raiderBase") continue;
                    if (kind == "lair" && site["active"]?.Value<bool>() != true) continue;
                    // Grounded 3D decals also serve as precise hover targets.
                    LayoutViewHuntingMarker(ref huntingUsed, zone, site);
                }
            }
            _map3D.FinishLairIcons();
        }

        private Vector3 SampleStaticLabelAnchor(Vector2 point) => _map3D.PointToWorld(point, 0f);

        private bool StaticLabelPointToScreen(Vector2 point, float lift, out Vector2 screen)
        {
            screen = Vector2.zero;
            Camera camera = _map3D?.MapCamera;
            if (_labelSource == null || camera == null || !_map3D.IsOpen) return false;
            if (_sampleLabelAnchor == null) _sampleLabelAnchor = SampleStaticLabelAnchor;
            // A fixed point needs terrain only once. Pending cold labels stay
            // hidden; traversing all 197 sectors in one frame is not permitted.
            if (!_staticLabelAnchors.TryGet(point, Time.frameCount, _sampleLabelAnchor, out Vector3 anchor)) return false;
            Vector3 at = camera.WorldToScreenPoint(anchor + _labelSource.transform.TransformVector(Vector3.up * lift));
            if (at.z <= 0f) return false;
            screen = new Vector2(at.x, at.y);
            return at.x >= -40f && at.y >= -40f && at.x <= camera.pixelWidth + 40f && at.y <= camera.pixelHeight + 40f;
        }

        private void UpdateStaticLabelAnchorContext()
        {
            if (_labelSource == null) {
                Scene scene = SceneManager.GetSceneByName(Kromka.KromkaLocationSceneCatalog.WorldMapSceneName);
                if (!scene.IsValid() || !scene.isLoaded) return;
                foreach (GameObject root in scene.GetRootGameObjects()) {
                    _labelSource = root.GetComponentInChildren<RoaUnityGlobalMapScene>(true);
                    if (_labelSource != null) break;
                }
                if (_labelSource == null) return;
                _labelSectors = _labelSource.SectorAppearances;
                if (_labelSectors == null || _labelSectors.Length == 0)
                    _labelSectors = _labelSource.GetComponentsInChildren<RoaWorldMapSectorAppearance>(true);
                _labelExteriors = _labelSource.GetComponentsInChildren<RoaWorldExteriorSurface>(true);
            }
            if (_labelSource.SectorAppearances != null && _labelSource.SectorAppearances.Length > 0)
                _labelSectors = _labelSource.SectorAppearances;
            ulong stamp = 14695981039346656037UL;
            void Add(int value) { unchecked { stamp = (stamp ^ (uint)value) * 1099511628211UL; } }
            void MeshSource(Mesh mesh) {
                Add(mesh != null ? mesh.GetEntityId().GetHashCode() : 0);
                if (mesh != null) { Add(mesh.vertexCount); Add(mesh.bounds.GetHashCode()); }
            }
            Add(RoaWorldMapHeightCatalog.Revision); Add(RoaWorldMapPackedHeightCatalog.Revision);
            Add(_map3D.GetEntityId().GetHashCode()); Add(_labelSource.GetEntityId().GetHashCode()); Add(_labelSource.gameObject.scene.handle.GetHashCode());
            Add(_labelSource.transform.localToWorldMatrix.GetHashCode()); Add(_cols); Add(_rows); Add(_zoneKm.GetHashCode());
            Add(_map3D.LocalToPoint(Vector3.zero).GetHashCode());
            foreach (var sector in _labelSectors) {
                Add(sector != null ? sector.GetEntityId().GetHashCode() : 0); if (sector == null) continue;
                Add(sector.MapMin.GetHashCode()); Add(sector.MapMax.GetHashCode());
                Add(sector.PackedHeights ? 1 : 0);
                Add(sector.PackedMetadata != null ? System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(sector.PackedMetadata) : 0);
                Add(sector.transform.localToWorldMatrix.GetHashCode());
                Add(sector.DesktopDetail != null && sector.DesktopDetail.activeSelf ? 1 : 0);
                Add(sector.MobileDetail != null && sector.MobileDetail.activeSelf ? 1 : 0);
                MeshSource(sector.DesktopGround); MeshSource(sector.MobileGround);
                if (sector.SurfaceCovers != null) foreach (Mesh cover in sector.SurfaceCovers) MeshSource(cover);
            }
            foreach (var exterior in _labelExteriors) {
                if (exterior == null) { Add(0); continue; }
                Add(exterior.GetEntityId().GetHashCode()); Add(exterior.transform.localToWorldMatrix.GetHashCode());
                Add(exterior.DesktopDetail != null && exterior.DesktopDetail.activeSelf ? 1 : 0);
                Add(exterior.MobileDetail != null && exterior.MobileDetail.activeSelf ? 1 : 0);
                MeshSource(exterior.DesktopMesh); MeshSource(exterior.MobileMesh);
            }
            _staticLabelAnchors.SetContext(stamp);
        }

        private Text TakeViewLabel(ref int used)
        {
            if (used >= _viewLabelPool.Count)
            {
                Text label = Label("ViewLabel", _viewLabels, 11, TextAnchor.MiddleCenter, Ink);
                label.gameObject.AddComponent<Shadow>().effectColor = new Color(0f, 0f, 0f, 0.85f);
                label.rectTransform.sizeDelta = new Vector2(220f, 20f);
                _viewLabelPool.Add(label);
            }
            Text text = _viewLabelPool[used++];
            text.gameObject.SetActive(true);
            text.fontStyle = FontStyle.Normal;
            return text;
        }

        private void PlaceViewLabel(Text label, Vector2 screen)
        {
            if (RectTransformUtility.ScreenPointToLocalPointInRectangle(_viewLabels, screen, CanvasCamera, out Vector2 local))
                label.rectTransform.anchoredPosition = local;
        }

        /// <summary>Камера канвы для экранных точек: у окна в игре (overlay) её нет, снимки проб ставят свою.</summary>
        private Camera CanvasCamera
        {
            get { return _canvas != null && _canvas.renderMode != RenderMode.ScreenSpaceOverlay ? _canvas.worldCamera : null; }
        }

        private void FocusPlayer()
        {
            Vector2? player = PlayerPoint(CurrentSelf, out JObject _);
            if (player.HasValue) _map3D?.FocusOn(player.Value);
        }

        // --- где игрок ----------------------------------------------------------------------------------

        /// <summary>Зона, в которой игрок: сама зона или зона, куда выводит край места.</summary>
        private string CurrentZoneId()
        {
            string zoneId = SelfZoneId(CurrentSelf);
            if (!string.IsNullOrEmpty(zoneId) && _zonesById.ContainsKey(zoneId)) return zoneId;
            ParentZoneInfo exit = Loader != null && Loader.Current != null ? Loader.Current.ExitZone : null;
            return exit != null && _zonesById.ContainsKey(exit.Id ?? string.Empty) ? exit.Id : string.Empty;
        }

        /// <summary>Id зоны из self.zone; вне зоны сервер шлёт null — это JValue, а не объект.</summary>
        public static string SelfZoneId(JObject self)
        {
            return (self?["zone"] as JObject)?["id"]?.ToString() ?? string.Empty;
        }

        /// <summary>Точка игрока на карте (км): в зоне — по его месту в ней, в месте — точка места.</summary>
        private Vector2? PlayerPoint(JObject self, out JObject zone)
        {
            zone = null;
            string zoneId = SelfZoneId(self);
            float u = 0.5f, v = 0.5f;
            if (!string.IsNullOrEmpty(zoneId) && _zonesById.TryGetValue(zoneId, out zone))
            {
                // В зоне: центр зоны — 0,0, север — +z (там северные ворота и туда смотрит
                // компас; так же ложится на карту буря выброса, radiation-storm.js), а v
                // на карте растёт к югу.
                LocationDefinition current = Loader != null ? Loader.Current : null;
                float width = current != null && current.WorldWidth > 0 ? current.WorldWidth : 320f;
                float depth = current != null && current.WorldDepth > 0 ? current.WorldDepth : 320f;
                u = Mathf.Clamp01((self["x"]?.ToObject<float>() ?? 0f) / width + 0.5f);
                v = Mathf.Clamp01(0.5f - (self["z"]?.ToObject<float>() ?? 0f) / depth);
            }
            else
            {
                ParentZoneInfo exit = Loader != null && Loader.Current != null ? Loader.Current.ExitZone : null;
                string placeId = Loader?.Current?.Id ?? string.Empty;
                if (exit == null || !_zonesById.TryGetValue(exit.Id ?? string.Empty, out zone)) return null;
                foreach (JToken token in zone["places"] as JArray ?? new JArray())
                {
                    if (token is JObject place && place["id"]?.ToString() == placeId) return PlacePoint(zone, place);
                }
            }
            if (zone == null) return null;
            return new Vector2((RoaWorldMapRoute.Col(zone) + u) * _zoneKm, (RoaWorldMapRoute.Row(zone) + v) * _zoneKm);
        }

        private Vector2 ZoneCentre(JObject zone)
        {
            return new Vector2((RoaWorldMapRoute.Col(zone) + 0.5f) * _zoneKm, (RoaWorldMapRoute.Row(zone) + 0.5f) * _zoneKm);
        }

        private Vector2 PlacePoint(JObject zone, JObject place)
        {
            float u = place["u"]?.ToObject<float>() ?? 0.5f;
            float v = place["v"]?.ToObject<float>() ?? 0.5f;
            return new Vector2((RoaWorldMapRoute.Col(zone) + u) * _zoneKm, (RoaWorldMapRoute.Row(zone) + v) * _zoneKm);
        }

        // --- плоский вид (запасной) -----------------------------------------------------------------------

        private void ShowPreparing3D()
        {
            _view.gameObject.SetActive(true);
            _panel.gameObject.SetActive(false);
            _backdrop.color = new Color(0.025f, 0.028f, 0.025f, 1f);
            _backdrop.raycastTarget = true;
            _preparationFill.transform.parent.gameObject.SetActive(true);
            RefreshPreparation3D();
        }

        private void RefreshPreparation3D()
        {
            float progress = _map3D != null ? _map3D.PreparationProgress : 0f;
            string stage = _map3D != null ? _map3D.PreparationStage : "Подготовка сцены";
            _viewStatus.text = "Подготовка 3D-карты: "
                + Mathf.RoundToInt(progress * 100f) + "%\n" + stage;
            _preparationFill.rectTransform.anchorMax = new Vector2(progress, 1f);
        }

        private void Show3DError(string reason)
        {
            _view.gameObject.SetActive(true);
            _panel.gameObject.SetActive(false);
            _backdrop.color = new Color(0.025f, 0.028f, 0.025f, 1f);
            _backdrop.raycastTarget = true;
            _preparationFill.transform.parent.gameObject.SetActive(false);
            _viewStatus.text = "3D-карта недоступна: " + (string.IsNullOrWhiteSpace(reason)
                ? "проверьте сборку карты мира" : reason);
        }

        private void ShowFlat(JObject self)
        {
            ShowMode(false);
            Rebuild(self);
            ApplyTravelView();
        }

        private void ShowMode(bool threeD)
        {
            _view.gameObject.SetActive(threeD);
            _panel.gameObject.SetActive(!threeD);
            if (_preparationFill != null) _preparationFill.transform.parent.gameObject.SetActive(false);
            // 3D-вид виден сквозь окно: подложка прозрачна и не ловит клики карты.
            _backdrop.color = threeD ? Color.clear : new Color(0f, 0f, 0f, 0.55f);
            _backdrop.raycastTarget = !threeD;
        }

        private void Rebuild(JObject self)
        {
            if (_world == null || (_bakedOverview == null && _texture == null)) return;
            _mapImage.texture = _bakedOverview != null ? _bakedOverview : _texture;
            _mapImage.enabled = _mapImage.texture != null;
            // Карта вписывается в окно, пропорции сетки сохраняются.
            Rect area = ((RectTransform)_map.parent).rect;
            float scale = Mathf.Min(area.width / _cols, area.height / _rows);
            _map.sizeDelta = new Vector2(_cols * scale, _rows * scale);
            LayoutLabels(scale);
            PlaceFlag(self, scale);
            UpdateDeathMarker(false);
            LayoutTravelButtonsFlat(scale);
        }

        private void BuildTexture()
        {
            int width = _cols * PixelsPerZone;
            int height = _rows * PixelsPerZone;
            if (_texture == null || _texture.width != width || _texture.height != height)
            {
                if (_texture != null) Destroy(_texture);
                _texture = new Texture2D(width, height, TextureFormat.RGBA32, false) { filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp, name = "WorldOverviewZones" };
            }
            var pixels = new Color32[width * height];
            for (int i = 0; i < pixels.Length; i++) pixels[i] = Void;
            foreach (JObject zone in _zonesById.Values)
            {
                int col = zone["col"]?.ToObject<int>() ?? 0;
                int row = zone["row"]?.ToObject<int>() ?? 0;
                Color fill = Color.Lerp(new Color(0.36f, 0.33f, 0.27f, 1f), DangerZoneColor(zone["mode"]?.ToString()), 0.62f);
                string gates = zone["gates"]?.ToString() ?? string.Empty;
                for (int y = 0; y < PixelsPerZone; y++)
                {
                    for (int x = 0; x < PixelsPerZone; x++)
                    {
                        // Строки текстуры идут снизу вверх, ряды зон — с севера на юг.
                        int px = col * PixelsPerZone + x;
                        int py = (_rows - 1 - row) * PixelsPerZone + y;
                        bool edgeN = y >= PixelsPerZone - 1, edgeS = y == 0, edgeW = x == 0, edgeE = x >= PixelsPerZone - 1;
                        bool gap = Mathf.Abs(x - PixelsPerZone / 2) <= 4 || Mathf.Abs(y - PixelsPerZone / 2) <= 4;
                        // Закрытая сторона — сплошная стена, открытая — стена с проходом посередине.
                        bool wall = (edgeN && (gates.IndexOf('n') < 0 || !gap)) || (edgeS && (gates.IndexOf('s') < 0 || !gap))
                            || (edgeW && (gates.IndexOf('w') < 0 || !gap)) || (edgeE && (gates.IndexOf('e') < 0 || !gap));
                        pixels[py * width + px] = wall ? (Color32)Wall : (Color32)fill;
                    }
                }
            }
            _texture.SetPixels32(pixels);
            _texture.Apply(false);
        }

        private void LayoutLabels(float scale)
        {
            foreach (Text label in _labelPool) label.gameObject.SetActive(false);
            ResetHuntingMarkers(_flatHuntingMarkers);
            int used = 0, huntingUsed = 0;
            foreach (JObject zone in _zonesById.Values)
            {
                Vector2 cell = CellOrigin(zone, scale);
                // At overview scale every sector number overlaps its neighbours.
                // The selected sector still shows its number and tier in the zone card.
                if (scale >= 55f)
                {
                    Text number = TakeLabel(ref used);
                    number.fontSize = Mathf.Clamp(Mathf.RoundToInt(scale * 0.28f), 8, 12);
                    number.color = new Color(0f, 0f, 0f, 0.62f);
                    number.alignment = TextAnchor.UpperLeft;
                    string flatBadge = RoaTierData.Badge(Tier(zone));
                    number.text = (zone["n"]?.ToString() ?? string.Empty) + (flatBadge.Length > 0 ? " " + flatBadge : string.Empty);
                    SetLabelRect(number, cell + new Vector2(2f, -2f), new Vector2(scale, scale * 0.4f), new Vector2(0f, 1f));
                }
                // Город занимает сектор: его знак и имя стоят в центре клетки.
                string cityId = zone["city"]?.ToString() ?? string.Empty;
                if (!string.IsNullOrEmpty(cityId))
                {
                    bool cityCapital = _capitals.Contains(cityId);
                    Vector2 middle = cell + new Vector2(scale * 0.5f, -scale * 0.5f);
                    Text mark = TakeLabel(ref used);
                    mark.fontSize = cityCapital ? 24 : 20;
                    mark.color = cityCapital ? Accent : Ink;
                    mark.alignment = TextAnchor.MiddleCenter;
                    mark.text = "•";
                    SetLabelRect(mark, middle, new Vector2(18f, 18f), new Vector2(0.5f, 0.5f));
                    Text cityName = TakeLabel(ref used);
                    cityName.fontSize = cityCapital ? 12 : 10;
                    cityName.color = cityCapital ? Accent : Ink;
                    cityName.alignment = TextAnchor.UpperCenter;
                    cityName.text = zone["title"]?.ToString() ?? cityId;
                    SetLabelRect(cityName, middle + new Vector2(0f, -8f), new Vector2(scale * 2.4f, 16f), new Vector2(0.5f, 1f));
                }
                foreach (JToken token in zone["places"] as JArray ?? new JArray())
                {
                    if (!(token is JObject place)) continue;
                    bool capital = _capitals.Contains(place["id"]?.ToString() ?? string.Empty);
                    float u = place["u"]?.ToObject<float>() ?? 0.5f;
                    float v = place["v"]?.ToObject<float>() ?? 0.5f;
                    Vector2 at = cell + new Vector2(u * scale, -v * scale);
                    Text dot = TakeLabel(ref used);
                    dot.fontSize = capital ? 22 : 18;
                    dot.color = capital ? Accent : Ink;
                    dot.alignment = TextAnchor.MiddleCenter;
                    dot.text = "•";
                    SetLabelRect(dot, at, new Vector2(18f, 18f), new Vector2(0.5f, 0.5f));
                    if (capital || scale >= 55f)
                    {
                        Text name = TakeLabel(ref used);
                        name.fontSize = capital ? 12 : 10;
                        name.color = capital ? Accent : Ink;
                        name.alignment = TextAnchor.UpperCenter;
                        name.text = (place["name"]?.ToString() ?? string.Empty) + PlaceTierSuffix(zone, place);
                        SetLabelRect(name, at + new Vector2(0f, -8f), new Vector2(scale * 2.4f, 16f), new Vector2(0.5f, 1f));
                    }
                }
                foreach (JToken token in zone["alifeSites"] as JArray ?? new JArray())
                {
                    JObject site = token as JObject;
                    string kind = site?["kind"]?.ToString();
                    if (kind != "outpost" && kind != "huntingGround" && kind != "anomalyCluster" && kind != "lair" && kind != "caravan" && kind != "patrol" && kind != "raiderBase") continue;
                    if (kind == "lair" && site["active"]?.Value<bool>() != true) continue;
                    Vector2 uv = SiteUv(site);
                    Vector2 at = cell + new Vector2(uv.x * scale, -uv.y * scale);
                    LayoutFlatHuntingMarker(ref huntingUsed, zone, site, at);
                }
            }
        }

        private void PlaceFlag(JObject self, float scale)
        {
            Vector2? point = PlayerPoint(self, out JObject zone);
            if (!point.HasValue || zone == null)
            {
                _flag.gameObject.SetActive(false);
                _subtitle.text = "Где вы — не видно: вы не в зоне мира.";
                return;
            }
            _flag.gameObject.SetActive(true);
            _flag.anchoredPosition = new Vector2(point.Value.x / _zoneKm * scale, -point.Value.y / _zoneKm * scale);
            _flag.SetAsLastSibling();
            _subtitle.text = "Вы здесь: " + ZoneCaption(zone);
        }

        private static string ZoneCaption(JObject zone)
        {
            string mode;
            switch (DangerRank(zone["mode"]?.ToString()))
            {
                case 0: mode = "мирная"; break;
                case 1: mode = "синяя"; break;
                case 3: mode = "красная"; break;
                case 4: mode = "чёрная"; break;
                default: mode = "жёлтая"; break;
            }
            string badge = RoaTierData.Badge(Tier(zone));
            return (zone["title"]?.ToString() ?? zone["id"]?.ToString() ?? "зона") + " · " + mode + " зона"
                + (badge.Length > 0 ? " · " + badge : string.Empty);
        }

        /// <summary>Значок тира места, когда он не тот, что у его зоны (у прочих мест тир зоны).</summary>
        private static string PlaceTierSuffix(JObject zone, JObject place)
        {
            int tier = Tier(place);
            return tier > 0 && tier != Tier(zone) ? " " + RoaTierData.Badge(tier) : string.Empty;
        }

        /// <summary>Левый верхний угол клетки зоны в координатах карты (начало — левый верхний угол карты).</summary>
        private Vector2 CellOrigin(JObject zone, float scale)
        {
            int col = zone["col"]?.ToObject<int>() ?? 0;
            int row = zone["row"]?.ToObject<int>() ?? 0;
            return new Vector2(col * scale, -row * scale);
        }

        private JObject ZoneAtLocalPoint(Vector2 local)
        {
            Rect rect = _map.rect;
            float scale = rect.width / Mathf.Max(1, _cols);
            int col = Mathf.FloorToInt((local.x - rect.xMin) / scale);
            int row = Mathf.FloorToInt((rect.yMax - local.y) / scale);
            foreach (JObject zone in _zonesById.Values)
            {
                if ((zone["col"]?.ToObject<int>() ?? -1) == col && (zone["row"]?.ToObject<int>() ?? -1) == row) return zone;
            }
            return null;
        }

        private Text TakeLabel(ref int used)
        {
            if (used >= _labelPool.Count)
            {
                Text label = Label("Label", _labels, 10, TextAnchor.MiddleCenter, Ink);
                _labelPool.Add(label);
            }
            Text text = _labelPool[used++];
            text.gameObject.SetActive(true);
            return text;
        }

        private static void SetLabelRect(Text label, Vector2 position, Vector2 size, Vector2 pivot)
        {
            RectTransform rect = label.rectTransform;
            rect.anchorMin = rect.anchorMax = new Vector2(0f, 1f);
            rect.pivot = pivot;
            rect.anchoredPosition = position;
            rect.sizeDelta = size;
        }

        // --- окно ---------------------------------------------------------------------------------------

        private void EnsureBuilt()
        {
            if (_root != null) return;
            var canvasGo = new GameObject("WorldOverviewCanvas", typeof(RectTransform), typeof(Canvas),
                typeof(CanvasScaler), typeof(GraphicRaycaster));
            canvasGo.transform.SetParent(transform, false);
            _canvas = canvasGo.GetComponent<Canvas>();
            _canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            _canvas.sortingOrder = 43;
            RoaUiScale.Apply(canvasGo.GetComponent<CanvasScaler>());
            var canvasRect = (RectTransform)canvasGo.transform;

            // Строка пути под миникартой: живёт вне окна и видна, пока окно закрыто.
            _routeHint = Label("RouteHint", canvasRect, 12, TextAnchor.UpperRight, Accent, FontStyle.Bold);
            _routeHint.horizontalOverflow = HorizontalWrapMode.Wrap;
            _routeHint.gameObject.AddComponent<Shadow>().effectColor = new Color(0f, 0f, 0f, 0.9f);
            Place(_routeHint.rectTransform, 1f, 1f, 1f, 1f, new Vector2(-340f, -290f), new Vector2(-12f, -236f));
            _routeHint.gameObject.SetActive(false);

            _root = new GameObject("WorldOverview", typeof(RectTransform));
            var rootRect = (RectTransform)_root.transform;
            rootRect.SetParent(canvasRect, false);
            Place(rootRect, 0f, 0f, 1f, 1f, Vector2.zero, Vector2.zero);
            _backdrop = _root.AddComponent<Image>();
            _backdrop.color = new Color(0f, 0f, 0f, 0.55f);

            BuildFlatPanel(rootRect);
            BuildView(rootRect);
            _root.SetActive(false);
        }

        private void BuildFlatPanel(RectTransform rootRect)
        {
            _panel = Child("Panel", rootRect);
            Place(_panel, 0.5f, 0.5f, 0.5f, 0.5f, new Vector2(-530f, -350f), new Vector2(530f, 350f));
            Image panelImage = _panel.gameObject.AddComponent<Image>();
            panelImage.color = PanelBg;
            RoaApocalypseUiKit.StyleWindow(panelImage, true);
            var outline = _panel.gameObject.AddComponent<Outline>();
            outline.effectColor = PanelBorder;
            outline.effectDistance = new Vector2(1.5f, -1.5f);

            _flatTitle = Label("Title", _panel, 20, TextAnchor.MiddleLeft, Accent, FontStyle.Bold);
            _flatTitle.text = "КАРТА МИРА";
            Place(_flatTitle.rectTransform, 0f, 1f, 1f, 1f, new Vector2(16f, -44f), new Vector2(-60f, -8f));
            _subtitle = Label("Subtitle", _panel, 13, TextAnchor.MiddleLeft, Ink);
            Place(_subtitle.rectTransform, 0f, 1f, 1f, 1f, new Vector2(16f, -70f), new Vector2(-16f, -44f));

            Button close = MakeButton("Close", _panel, "×", 20, Close);
            Place((RectTransform)close.transform, 1f, 1f, 1f, 1f, new Vector2(-48f, -44f), new Vector2(-10f, -8f));

            RectTransform area = Child("MapArea", _panel);
            Place(area, 0f, 0f, 1f, 1f, new Vector2(16f, 58f), new Vector2(-16f, -78f));
            _map = Child("Map", area);
            _map.anchorMin = _map.anchorMax = new Vector2(0.5f, 0.5f);
            _map.pivot = new Vector2(0.5f, 0.5f);
            _mapImage = _map.gameObject.AddComponent<RawImage>();
            _mapImage.color = Color.white;
            _mapImage.texture = null;
            _mapImage.enabled = false;
            var click = _map.gameObject.AddComponent<EventTrigger>();
            var entry = new EventTrigger.Entry { eventID = EventTriggerType.PointerClick };
            entry.callback.AddListener(data => {
                var pointer = (PointerEventData)data;
                if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(_map, pointer.position, pointer.pressEventCamera, out Vector2 local)) return;
                Rect rect = _map.rect;
                OnPointPicked(new Vector2((local.x-rect.xMin)/rect.width*_cols*_zoneKm,
                    (rect.yMax-local.y)/rect.height*_rows*_zoneKm));
            });
            click.triggers.Add(entry);
            _labels = Child("Labels", _map);
            Place(_labels, 0f, 0f, 1f, 1f, Vector2.zero, Vector2.zero);
            BuildFlatHuntingUi();

            Text flag = Label("Flag", _map, 14, TextAnchor.LowerCenter, FlagColor, FontStyle.Bold);
            flag.text = "Вы";
            _flag = flag.rectTransform;
            _flag.anchorMin = _flag.anchorMax = new Vector2(0f, 1f);
            _flag.pivot = new Vector2(0.5f, 0f);
            _flag.sizeDelta = new Vector2(28f, 28f);
            BuildFlatDeathMarker();
            BuildFlatCompass();

            Text legend = Label("Legend", _panel, 11, TextAnchor.MiddleLeft, MutedInk);
            legend.supportRichText = true;
            legend.text = DangerLegendText();
            Place(legend.rectTransform, 0f, 0f, 1f, 0f, new Vector2(16f, 30f), new Vector2(-16f, 54f));
            _pointer = Label("Pointer", _panel, 12, TextAnchor.MiddleLeft, Ink);
            Place(_pointer.rectTransform, 0f, 0f, 0.7f, 0f, new Vector2(16f, 8f), new Vector2(0f, 30f));
            _status = Label("Status", _panel, 12, TextAnchor.MiddleRight, MutedInk);
            Place(_status.rectTransform, 0.5f, 0f, 1f, 0f, new Vector2(0f, 8f), new Vector2(-16f, 30f));
        }

        /// <summary>Рамка 3D-вида: верхняя строка, карточка справа, легенда внизу, подписи поверх сцены.</summary>
        private void BuildView(RectTransform rootRect)
        {
            _view = Child("View3D", rootRect);
            Place(_view, 0f, 0f, 1f, 1f, Vector2.zero, Vector2.zero);
            _viewLabels = Child("Labels", _view);
            BuildViewDeathMarker();
            Place(_viewLabels, 0f, 0f, 1f, 1f, Vector2.zero, Vector2.zero);
            BuildViewHuntingUi();

            RectTransform top = Child("Top", _view);
            _viewTop = top;
            Place(top, 0f, 1f, 1f, 1f, new Vector2(0f, -62f), Vector2.zero);
            top.gameObject.AddComponent<Image>().color = new Color(PanelBg.r, PanelBg.g, PanelBg.b, 1f);
            _viewTitle = Label("Title", top, 20, TextAnchor.MiddleLeft, Accent, FontStyle.Bold);
            _viewTitle.text = "КАРТА МИРА";
            Place(_viewTitle.rectTransform, 0f, 0f, 0.4f, 1f, new Vector2(16f, 22f), new Vector2(0f, -6f));
            _viewSubtitle = Label("Subtitle", top, 13, TextAnchor.MiddleLeft, Ink);
            Place(_viewSubtitle.rectTransform, 0f, 0f, 0.7f, 0f, new Vector2(16f, 4f), new Vector2(0f, 26f));
            // Self and close remain reachable at physical touch-target size on narrow landscape screens.
            Button focus = MakeButton("FocusPlayer", top, "К СЕБЕ", 13, FocusPlayer);
            _viewFocus = (RectTransform)focus.transform;
            Place((RectTransform)focus.transform, 1f, 0.5f, 1f, 0.5f, new Vector2(-230f, -17f), new Vector2(-118f, 17f));
            Button close = MakeButton("Close", top, "×", 22, Close);
            _viewClose = (RectTransform)close.transform;
            Place((RectTransform)close.transform, 1f, 0.5f, 1f, 0.5f, new Vector2(-110f, -19f), new Vector2(-70f, 19f));

            BuildCompass(_view);
            BuildZoneWindow(rootRect);
            BuildTravelBanner(_view);

            RectTransform bottom = Child("Bottom", _view);
            _viewBottom = bottom;
            Place(bottom, 0f, 0f, 1f, 0f, Vector2.zero, new Vector2(0f, 48f));
            bottom.gameObject.AddComponent<Image>().color = new Color(PanelBg.r, PanelBg.g, PanelBg.b, 1f);
            Text legend = Label("Legend", bottom, 11, TextAnchor.MiddleLeft, Ink);
            _viewLegend = legend;
            legend.horizontalOverflow = HorizontalWrapMode.Wrap;
            legend.supportRichText = true;
            legend.text = DangerLegendText();
            Place(legend.rectTransform, 0f, 0.5f, 1f, 1f, new Vector2(16f, 0f), new Vector2(-16f, -2f));
            Text controls = Label("Controls", bottom, 11, TextAnchor.MiddleLeft, Ink);
            _viewControls = controls;
            controls.horizontalOverflow = HorizontalWrapMode.Wrap;
            controls.text = Application.isMobilePlatform
                ? "Касание — выбрать · палец — сдвиг · два пальца — масштаб, поворот и наклон"
                : "Клик — выбрать · тянуть ЛКМ или WASD — сдвиг · ПКМ — поворот и наклон · колесо — масштаб";
            Place(controls.rectTransform, 0f, 0f, 1f, 0.5f, new Vector2(16f, 2f), new Vector2(-16f, 0f));

            RectTransform warning = Child("ShiftWarning", _view);
            _mapShiftPanel = warning.gameObject.AddComponent<Image>();
            _mapShiftText = Label("Text", warning, 14, TextAnchor.MiddleCenter, Color.white);
            _mapShiftText.horizontalOverflow = HorizontalWrapMode.Wrap;
            warning.gameObject.SetActive(false);
            _shiftSource = GetComponent<RoaKromkaShiftAndDetector>();

            _viewStatus = Label("Status", _view, 28, TextAnchor.MiddleCenter, Ink, FontStyle.Bold);
            Place(_viewStatus.rectTransform, 0.2f, 0.43f, 0.8f, 0.57f, Vector2.zero, Vector2.zero);
            RectTransform progressBar = Child("PreparationBar", _view);
            Place(progressBar, 0.5f, 0.5f, 0.5f, 0.5f,
                new Vector2(-180f, -55f), new Vector2(180f, -45f));
            progressBar.gameObject.AddComponent<Image>().color = new Color(0.19f, 0.17f, 0.12f, 1f);
            RectTransform progressFill = Child("Fill", progressBar);
            Place(progressFill, 0f, 0f, 0f, 1f, Vector2.zero, Vector2.zero);
            _preparationFill = progressFill.gameObject.AddComponent<Image>();
            _preparationFill.color = Accent;
            progressBar.gameObject.SetActive(false);
            _view.gameObject.SetActive(false);
        }

        // Keep map chrome in physical pixels while preserving the shared canvas scale and projected map labels.
        // Terrain, the map camera and world-coordinate conversion do not depend on these rectangles.
        private void RefreshViewChrome()
        {
            if (_canvas == null || _viewTop == null || _viewBottom == null) return;
            float scale = Mathf.Max(0.01f, _canvas.scaleFactor);
            Vector2 viewport = ((RectTransform)_canvas.transform).rect.size * scale;
            bool mobile = MobileMap;
            bool travel = TravelMode;
            if (_shiftSource == null) _shiftSource = RoaGameBootstrap.Active?.ShiftAndDetector;
            string warning = _shiftSource != null ? _shiftSource.WarningText : string.Empty;
            Color warningColor = _shiftSource != null ? _shiftSource.WarningColor : Color.clear;
            string travelText = _travelBannerText != null ? _travelBannerText.text : string.Empty;
            bool changed = Mathf.Abs(_chromeScale - scale) > 0.0001f || _chromeViewport != viewport
                || _chromeWarning != warning || _chromeWarningColor != warningColor || _chromeMobile != mobile
                || _chromeTravel != travel || _chromeTravelText != travelText;
            if (changed)
            {
                float previousTopReserve = _viewChromeTopReserve;
                float previousBottomReserve = _viewChromeBottomReserve;
                _chromeScale = scale;
                _chromeViewport = viewport;
                _chromeWarning = warning;
                _chromeWarningColor = warningColor;
                _chromeMobile = mobile;
                // The 96-unit compass artwork must fit the same 84-pixel face at every canvas scale.
                if (_compassRose != null) _compassRose.localScale = Vector3.one * ChromePixels(84f / 96f);
                _chromeTravel = travel;
                _chromeTravelText = travelText;
                float inset = ChromePixels(14f);
                float header = ChromePixels(64f);
                Place(_viewTop, 0f, 1f, 1f, 1f, new Vector2(0f, -header), Vector2.zero);
                _viewTitle.fontSize = ChromeFont(20f);
                _viewSubtitle.fontSize = ChromeFont(12f);
                _viewSubtitle.horizontalOverflow = HorizontalWrapMode.Wrap;
                _viewSubtitle.verticalOverflow = VerticalWrapMode.Truncate;
                Place(_viewTitle.rectTransform, 0f, 0f, 1f, 1f,
                    new Vector2(inset, ChromePixels(31f)), new Vector2(-ChromePixels(190f), -ChromePixels(5f)));
                Place(_viewSubtitle.rectTransform, 0f, 0f, 1f, 0f,
                    new Vector2(inset, ChromePixels(5f)), new Vector2(-ChromePixels(190f), ChromePixels(30f)));
                Place(_viewFocus, 1f, 0.5f, 1f, 0.5f,
                    new Vector2(-ChromePixels(180f), -ChromePixels(24f)), new Vector2(-ChromePixels(72f), ChromePixels(24f)));
                Place(_viewClose, 1f, 0.5f, 1f, 0.5f,
                    new Vector2(-ChromePixels(60f), -ChromePixels(24f)), new Vector2(-ChromePixels(12f), ChromePixels(24f)));
                _viewFocus.GetComponentInChildren<Text>().fontSize = ChromeFont(14f);
                _viewClose.GetComponentInChildren<Text>().fontSize = ChromeFont(22f);

                _viewLegend.fontSize = ChromeFont(14f);
                _viewControls.fontSize = ChromeFont(14f);
                _viewControls.text = mobile
                    ? "Касание — выбрать · палец — сдвиг · два пальца — масштаб, поворот и наклон"
                    : "Клик — выбрать · тянуть ЛКМ или WASD — сдвиг · ПКМ — поворот и наклон · колесо — масштаб";
                float width = Mathf.Max(1f, viewport.x / scale - inset * 2f);
                float legendHeight = ChromeTextHeight(_viewLegend, width);
                float controlsHeight = ChromeTextHeight(_viewControls, width);
                float footer = legendHeight + controlsHeight + ChromePixels(12f);
                Place(_viewBottom, 0f, 0f, 1f, 0f, Vector2.zero, new Vector2(0f, footer));
                Place(_viewControls.rectTransform, 0f, 0f, 1f, 0f,
                    new Vector2(inset, ChromePixels(4f)), new Vector2(-inset, controlsHeight + ChromePixels(4f)));
                Place(_viewLegend.rectTransform, 0f, 0f, 1f, 0f,
                    new Vector2(inset, controlsHeight + ChromePixels(8f)), new Vector2(-inset, footer - ChromePixels(4f)));

                bool showWarning = !string.IsNullOrEmpty(warning);
                _mapShiftPanel.gameObject.SetActive(showWarning);
                float warningHeight = 0f;
                if (showWarning)
                {
                    _mapShiftText.fontSize = ChromeFont(14f);
                    _mapShiftText.text = warning;
                    _mapShiftPanel.color = new Color(warningColor.r, warningColor.g, warningColor.b, 1f);
                    warningHeight = ChromeTextHeight(_mapShiftText, width) + ChromePixels(10f);
                    Place(_mapShiftPanel.rectTransform, 0f, 0f, 1f, 0f,
                        new Vector2(0f, footer), new Vector2(0f, footer + warningHeight));
                    Place(_mapShiftText.rectTransform, 0f, 0f, 1f, 1f,
                        new Vector2(inset, ChromePixels(5f)), new Vector2(-inset, -ChromePixels(5f)));
                }
                _viewChromeBottomReserve = footer + warningHeight;
                float travelHeight = 0f;
                if (travel && _travelBanner != null && _travelBannerText != null)
                {
                    _travelBannerText.fontSize = ChromeFont(14f);
                    travelHeight = Mathf.Max(ChromePixels(44f), ChromeTextHeight(_travelBannerText, width) + ChromePixels(8f));
                    Place(_travelBanner, 0f, 1f, 1f, 1f,
                        new Vector2(0f, -header - travelHeight), new Vector2(0f, -header));
                    Place(_travelBannerText.rectTransform, 0f, 0f, 1f, 1f,
                        new Vector2(inset, ChromePixels(4f)), new Vector2(-inset, -ChromePixels(4f)));
                }
                _viewChromeTopReserve = header + travelHeight;
                if (travel && (Mathf.Abs(previousTopReserve - _viewChromeTopReserve) > 0.001f
                    || Mathf.Abs(previousBottomReserve - _viewChromeBottomReserve) > 0.001f))
                    _travelFitFrame = default;
            }
            // ApplyTravelView can move the compass after the chrome was laid out; keep it below the actual header.
            if (_compassRose != null && _compassRose.parent is RectTransform compass)
            {
                float top = _viewChromeTopReserve + ChromePixels(12f);
                Place(compass, 0f, 1f, 0f, 1f,
                    new Vector2(ChromePixels(14f), -top - ChromePixels(84f)), new Vector2(ChromePixels(98f), -top));
            }
        }

        private float ChromePixels(float physical) => physical / Mathf.Max(0.01f, _chromeScale);
        private int ChromeFont(float physical) => Mathf.CeilToInt(ChromePixels(physical));

        private float ChromeTextHeight(Text text, float width)
        {
            TextGenerationSettings settings = text.GetGenerationSettings(new Vector2(width, 0f));
            settings.resizeTextForBestFit = false;
            float preferred = text.cachedTextGeneratorForLayout.GetPreferredHeight(text.text, settings) / text.pixelsPerUnit;
            return Mathf.Max(ChromePixels(20f), Mathf.Ceil(preferred) + ChromePixels(2f));
        }

        private static RectTransform Child(string name, RectTransform parent)
        {
            var go = new GameObject(name, typeof(RectTransform));
            var rect = (RectTransform)go.transform;
            rect.SetParent(parent, false);
            return rect;
        }

        private static void Place(RectTransform rect, float minX, float minY, float maxX, float maxY, Vector2 offsetMin, Vector2 offsetMax)
        {
            rect.anchorMin = new Vector2(minX, minY);
            rect.anchorMax = new Vector2(maxX, maxY);
            rect.offsetMin = offsetMin;
            rect.offsetMax = offsetMax;
        }

        private static Text Label(string name, RectTransform parent, int size, TextAnchor anchor, Color color, FontStyle style = FontStyle.Normal)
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

        private static Button MakeButton(string name, RectTransform parent, string caption, int size, Action onClick)
        {
            RectTransform rect = Child(name, parent);
            var image = rect.gameObject.AddComponent<Image>();
            image.color = new Color(0.13f, 0.12f, 0.09f, 0.95f);
            var button = rect.gameObject.AddComponent<Button>();
            button.targetGraphic = image;
            button.onClick.AddListener(() => onClick());
            Text label = Label("Label", rect, size, TextAnchor.MiddleCenter, Accent);
            label.text = caption;
            Place(label.rectTransform, 0f, 0f, 1f, 1f, Vector2.zero, Vector2.zero);
            return button;
        }
    }
}
