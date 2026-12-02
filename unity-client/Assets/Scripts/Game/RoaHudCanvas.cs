using System.Collections.Generic;
using System.Text;
using RealmOfAshes.Net;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace RealmOfAshes.Game
{
    /// <summary>Single adaptive owner for the always-visible gameplay HUD.</summary>
    public sealed partial class RoaHudCanvas : MonoBehaviour
    {
        public enum ConnectionBannerKind
        {
            Hidden,
            Interrupted,
            Connecting,
            Synchronizing,
            Restored,
            Rejected
        }

        public enum HudFocusMode
        {
            Exploration,
            Activity,
            Combat,
            Detailed
        }

        public enum HudVisualLayer
        {
            Minimap,
            WeaponConsole,
            Quickbar
        }

        public static float FocusLayerAlpha(HudFocusMode focus, HudVisualLayer layer)
        {
            return 1f;
        }

        public readonly struct ConnectionBannerState
        {
            public readonly ConnectionBannerKind Kind;
            public readonly string Title;
            public readonly string Detail;

            public ConnectionBannerState(ConnectionBannerKind kind, string title, string detail)
            {
                Kind = kind;
                Title = title;
                Detail = detail;
            }
        }

        public readonly struct LayoutProfile
        {
            public readonly float PlayerScale;
            public readonly Vector2 PlayerPosition;
            public readonly float ConsoleScale;
            public readonly Vector2 ConsolePosition;
            public readonly float MapScale;
            public readonly Vector2 MapPosition;
            public readonly float QuickbarScale;
            public readonly Vector2 QuickbarPosition;

            public LayoutProfile(float playerScale, Vector2 playerPosition,
                                 float consoleScale, Vector2 consolePosition,
                                 float mapScale, Vector2 mapPosition,
                                 float quickbarScale, Vector2 quickbarPosition)
            {
                PlayerScale = playerScale;
                PlayerPosition = playerPosition;
                ConsoleScale = consoleScale;
                ConsolePosition = consolePosition;
                MapScale = mapScale;
                MapPosition = mapPosition;
                QuickbarScale = quickbarScale;
                QuickbarPosition = quickbarPosition;
            }
        }

        public static LayoutProfile ResolveLayout(bool mobile)
        {
            return mobile
                ? new LayoutProfile(0.9f, new Vector2(12f, -12f),
                    0.625f, new Vector2(0f, 44f),
                    1.35f, new Vector2(-16f, -8f),
                    1f, new Vector2(0f, 208f))
                 : new LayoutProfile(1f, new Vector2(12f, -12f),
                    0.875f, new Vector2(0f, 16f),
                    0.875f, new Vector2(-56f, -18f),
                    0.875f, new Vector2(0f, 242f));
        }

        public static HudFocusMode ResolveFocusMode(bool recentCombat, bool detailHeld,
                                                     bool editingHud)
        {
            return ResolveFocusMode(recentCombat, false, detailHeld, editingHud);
        }

        public static HudFocusMode ResolveFocusMode(bool recentCombat, bool activityActive,
                                                     bool detailHeld, bool editingHud)
        {
            return HudFocusMode.Detailed;
        }

        public static bool ShowsIdentity(HudFocusMode focus)
        {
            return true;
        }

        public static bool ShowsQuickbar(HudFocusMode focus, bool mobile,
                                         bool radialOpen, bool transientStatus)
        {
            return true;
        }

        public static float MapFocusScale(bool mobile, HudFocusMode focus)
        {
            return ResolveLayout(mobile).MapScale;
        }

        public static float CompactConsoleScale(bool mobile)
        {
            return mobile ? 0.75f : 0.875f;
        }

        public static float CompactConsoleFocusScale(bool mobile, HudFocusMode focus)
        {
            return CompactConsoleScale(mobile);
        }

        public static Vector2 CompactConsolePosition(bool mobile)
        {
            return new Vector2(0f, mobile ? 20f : 16f);
        }

        public static Vector2 QuickbarFocusPosition(bool mobile, HudFocusMode focus)
        {
            return new Vector2(0f, 14f);
        }

        public static Vector2 ClampBottomPanelPosition(Vector2 position, Vector2 panelSize,
                                                        float scale, Vector2 parentSize,
                                                        float padding = 8f)
        {
            float safeScale = Mathf.Max(0.01f, Mathf.Abs(scale));
            float safePadding = Mathf.Max(0f, padding);
            float halfWidth = Mathf.Max(0f, panelSize.x) * safeScale * 0.5f;
            float height = Mathf.Max(0f, panelSize.y) * safeScale;

            if (parentSize.x > 1f)
            {
                float minX = -parentSize.x * 0.5f + halfWidth + safePadding;
                float maxX = parentSize.x * 0.5f - halfWidth - safePadding;
                position.x = minX <= maxX ? Mathf.Clamp(position.x, minX, maxX) : 0f;
            }

            if (parentSize.y > 1f)
            {
                float maxY = parentSize.y - height - safePadding;
                position.y = maxY >= safePadding
                    ? Mathf.Clamp(position.y, safePadding, maxY)
                    : safePadding;
            }
            else
            {
                position.y = Mathf.Max(safePadding, position.y);
            }
            return position;
        }

        private static readonly Color Ink = new Color(0.92f, 0.90f, 0.86f, 1f);
        private static readonly Color MutedInk = new Color(0.65f, 0.69f, 0.68f, 1f);
        private static readonly Color Panel = new Color(0.075f, 0.09f, 0.105f, 0.96f);
        private static readonly Color Border = new Color(0.23f, 0.27f, 0.29f, 0.72f);
        private static readonly Color ActionAmber = new Color(0.85f, 0.66f, 0.38f, 1f);

        private RoaHud _hud;
        private RoaQuickbar _quickbar;
        private RoaMinimap _minimap;
        private RoaCombat _combat;
        private RoaMobileControls _mobile;
        private RoaMobileControlsCanvas _mobileCanvas;
        private RoaWorldActivityCanvas _worldActivity;
        private Canvas _canvas;
        private RectTransform _safeRoot;
        private GameObject _playerPanel;
        private GameObject _mapPanel;
        private CanvasGroup _mapGroup;
        private GameObject _quickPanel;
        private CanvasGroup _quickGroup;
        private GameObject _logPanel;
        private GameObject _systemPanel;
        private GameObject _connectionPanel;
        private Image _connectionBack;
        private Outline _connectionOutline;
        private Image _connectionDot;
        private Text _connectionTitle;
        private Text _connectionDetail;
        private GameObject _pvpPanel;

        private Text _pvpText;
        private bool _connectionInterrupted;
        private float _connectionRestoredUntil;
        private GameObject _consolePanel;
        private GameObject _compactConsolePanel;
        private CanvasGroup _consoleGroup;
        private CanvasGroup _compactConsoleGroup;
        private Text _compactHp;
        private Text _compactAp;
        private Text _compactWeapon;
        private Text _compactWeaponState;
        private Text _compactAmmo;
        private Image _compactHpFill;
        private Slider _syntyCompactHealth;
        private HudFocusMode _focusMode;
        private bool _focusInitialized;
        private bool _focusMobile;
        private RawImage _playerFrame;
        private Text _nameText;
        private Text _statsText;
        private Text _identityHpText;
        private Text _mobileApText;
        private RectTransform _mobileApMeter;
        private readonly List<Image> _mobileApSegments = new List<Image>();
        private int _mobileApTenths = -1, _mobileApMax = -1;
        private Image _identityHpFill;
        private int _cachedIdentityHp = int.MinValue, _cachedIdentityMaxHp = int.MinValue;
        private Text _fpsText;

        // Оружейная консоль: значения в боксах поверх арта weapon_ui.
        private readonly Image[] _leds = new Image[LedCount];
        private Text _consoleHp;
        private Text _consoleAp;
        private Text _consoleArmor;
        private Text _consoleDamage;
        private Text _consoleMag;
        private Text _consoleReserve;
        private Text _consoleAmmoType;
        private Text _consoleModeLabel;
        private Text _consoleWeaponState;
        private Text _consoleApCost;
        private Text _consoleAmmoMain;
        private Text _consoleWeaponName;
        private Image _conditionFill;
        private Texture2D _ledCircle;
        private RawImage _weaponArtImage;
        private RoaWeaponArt _weaponArt;

        /// <summary>Диодов на консоли; горит floor(ОД). renderWeaponReadout(), 13:243.</summary>
        private const int LedCount = 15;

        private static readonly Color LedOff = new Color(0.075f, 0.066f, 0.045f, 1f);
        private static readonly Color LedOn = new Color(0.51f, 0.847f, 0.38f, 1f);
        private static readonly Color ConsoleLabel = new Color(0.965f, 0.886f, 0.706f, 1f);
        private static readonly Color ConsoleValue = Color.white;
        private static readonly Color ConsoleAccent = new Color(0.941f, 0.824f, 0.541f, 1f);
        private static readonly Color HpHealthy = new Color(0.60f, 0.75f, 0.65f, 1f);
        private static readonly Color HpWarning = new Color(0.91f, 0.73f, 0.44f, 1f);
        private static readonly Color HpCritical = new Color(0.89f, 0.39f, 0.46f, 1f);
        private static readonly Color AmmoEmpty = new Color(1f, 0.427f, 0.337f, 1f);
        private RawImage _mapImage;
        private RectTransform _mapFrame;
        private RectTransform _mapRotor;
        private Text _mapTitle;
        private RectTransform _mapWorldButton;
        private Text _mapWorldLabel;
        private bool _mapLayoutInitialized, _mapLayoutMobile, _mapLayoutWeather, _mapLayoutTier;
        private float _mapLayoutPixelScale;
        private bool _mapLayoutCompact, _quickbarLayoutSet, _quickbarLayoutMobile;
        private float _quickbarLayoutWidth, _quickbarLayoutParentWidth, _quickbarLayoutPixelScale;
        private Text _mapState, _mapEmptyText;
        private Button _mapZoomIn, _mapZoomOut;
        private static readonly string[] MapSchemeLabels = { "СХЕМА · 1×", "СХЕМА · 2×", "СХЕМА · 3×", "СХЕМА · 4×" };
        private static readonly string[] MapSnapshotLabels = { "ОБЗОР · 1×", "ОБЗОР · 2×", "ОБЗОР · 3×", "ОБЗОР · 4×" };
        private GameObject _tierChip;
        private Text _tierChipText;
        private GameObject _weatherChip;
        private Text _weatherChipText;
        private Text _cellText;
        private RectTransform _markerLayer;
        private Image _playerArrow;

        /// <summary>
        /// Курсор стоит над миникартой: колесо в это время приближает её, а не
        /// камеру мира (RoaCameraRig читает этот флаг).
        /// </summary>
        public static bool PointerOverMinimap { get; private set; }
        private readonly Image[] _markers = new Image[96];
        private readonly Button[] _slotButtons = new Button[RoaQuickbar.SlotCount];
        private readonly Text[] _slotTexts = new Text[RoaQuickbar.SlotCount];
        private Text _quickStatus;
        private Text _logText;
        private Text _systemText;
        private RoaInteraction _interaction;
        private RoaKromkaShiftAndDetector _artifacts;
        private readonly Vector3[] _occupiedScreenCorners = new Vector3[4];

        /// <summary>Источник подсказок взаимодействия и статусов для системного журнала.</summary>
        public void SetInteraction(RoaInteraction interaction)
        {
            _interaction = interaction;
            if (interaction != null) interaction.HintCanvasDriven = true;
        }

        /// <summary>
        /// Источник подсказки подбора артефакта. Постоянной панели детектора в
        /// клиенте нет, поэтому предварительное определение находки (тир у Mk2,
        /// вид у Mk3) показывается той же строкой, что и обычное взаимодействие.
        /// </summary>
        public void SetArtifactSource(RoaKromkaShiftAndDetector artifacts)
        {
            _artifacts = artifacts;
        }

        /// <summary>Appends visible HUD panel bounds in top-left screen-space coordinates.</summary>
        public int CollectOccupiedScreenRects(System.Collections.Generic.List<Rect> output)
        {
            if (output == null) throw new System.ArgumentNullException(nameof(output));
            int before = output.Count;
            AppendOccupiedScreenRect(_playerPanel, output);
            if (DesktopField)
            {
                AppendOccupiedScreenRect(_desktopHealth?.gameObject, output);
                AppendOccupiedScreenRect(_desktopCompass?.gameObject, output);
                AppendOccupiedScreenRect(_desktopWeapon?.gameObject, output);
                AppendOccupiedScreenRect(_desktopChat?.gameObject, output);
            }
            AppendOccupiedScreenRect(_mapPanel, output);
            AppendOccupiedScreenRect(_touchJournal?.gameObject, output);
            AppendOccupiedScreenRect(_apocalypseCompass, output);
            AppendOccupiedScreenRect(_apocalypseQuest, output);
            AppendOccupiedScreenRect(_apocalypseWeapon, output);
            AppendOccupiedScreenRect(_quickPanel, output);
            AppendOccupiedScreenRect(_logPanel, output);
            AppendOccupiedScreenRect(_systemPanel, output);
            AppendOccupiedScreenRect(_connectionPanel, output);
            AppendOccupiedScreenRect(_pvpPanel, output);
            AppendOccupiedScreenRect(_activityButton?.gameObject, output);
            AppendOccupiedScreenRect(_pinnedButton?.gameObject, output);
            AppendOccupiedScreenRect(_zoneDetails?.gameObject, output);
            AppendOccupiedScreenRect(_consolePanel, output);
            AppendOccupiedScreenRect(_compactConsolePanel, output);
            AppendOccupiedScreenRect(_economyRoot, output);
            if (InteractionPromptVisible)
                AppendOccupiedScreenRect(_syntyPrompt && _syntyPromptBackground != null
                    ? _syntyPromptBackground.gameObject : _interactionPrompt, output);
            AppendOccupiedScreenRect(_exitBanner, output);
            if (_mobileCanvas == null && _mobile != null)
                _mobileCanvas = _mobile.GetComponent<RoaMobileControlsCanvas>();
            _mobileCanvas?.CollectOccupiedScreenRects(output);
            return output.Count - before;
        }

        private void AppendOccupiedScreenRect(GameObject panel,
            System.Collections.Generic.List<Rect> output)
        {
            if (panel == null || !panel.activeInHierarchy) return;
            RectTransform rect = panel.transform as RectTransform;
            if (rect == null) return;
            rect.GetWorldCorners(_occupiedScreenCorners);
            Vector2 bottomLeft = RectTransformUtility.WorldToScreenPoint(
                _canvas != null ? _canvas.worldCamera : null, _occupiedScreenCorners[0]);
            Vector2 topRight = RectTransformUtility.WorldToScreenPoint(
                _canvas != null ? _canvas.worldCamera : null, _occupiedScreenCorners[2]);
            if (topRight.x <= bottomLeft.x || topRight.y <= bottomLeft.y) return;
            output.Add(new Rect(bottomLeft.x, Screen.height - topRight.y,
                topRight.x - bottomLeft.x, topRight.y - bottomLeft.y));
        }

        private Rect _lastSafeArea;
        private float _lastHudPixelsPerCssPixel;
        private bool _lastMobile;
        private const float MinimapPixels = 144f;

        public void Configure(RoaHud hud, RoaQuickbar quickbar, RoaMinimap minimap,
                              RoaCombat combat, RoaMobileControls mobile)
        {
            _hud = hud;
            _quickbar = quickbar;
            _minimap = minimap;
            _combat = combat;
            _mobile = mobile;
            _mobileCanvas = mobile != null ? mobile.GetComponent<RoaMobileControlsCanvas>() : null;
            ConfigureEconomyFeedback(hud != null ? hud.Socket : null);
            ClaimLegacyRenderers(true);
            if (_canvas == null) Build();
        }

        private void OnDestroy()
        {
            if (_contextEvents != null) _contextEvents.UseCompactCanvas(false);
            ReleaseApocalypseReferenceOverlays();
            ReleaseEconomyFeedback();
            ClaimLegacyRenderers(false);
        }

        private void ClaimLegacyRenderers(bool claimed)
        {
            if (_hud != null) _hud.CanvasDriven = claimed;
            if (_quickbar != null) _quickbar.CanvasDriven = claimed;
            if (_minimap != null) _minimap.CanvasDriven = claimed;
            if (_combat != null) _combat.CanvasDriven = claimed;
        }

        private void Update()
        {
            using (RoaFrameWorkTrace.Measure(RoaFrameWorkTrace.Stage.Hud))
            using (HudRefreshMarker.Auto()) RefreshFrame();
        }

        private static readonly Unity.Profiling.ProfilerMarker HudRefreshMarker = new Unity.Profiling.ProfilerMarker("ROA.HudRefresh");
        private GameObject _cachedPlayerPanel;
        private string _cachedPlayerName, _cachedMapTitleSource, _cachedMapTitleValue;
        private float _cachedRadiation, _cachedRadiationRate;
        private int _cachedMapTitleTier = -1;

        private void RefreshFrame()
        {
            if (!IsBuilt()) Rebuild();
            if (_canvas == null) return;
            UpdateSafeArea();
            bool worldHud = !RoaGameBootstrap.BlocksWorldHud;
            bool gameplayScreen = RoaGameBootstrap.Active != null
                ? RoaGameBootstrap.Active.InGame
                : _hud != null && _hud.HasState;
            // До входа в мир (экран аккаунта) HUD не показывается — как в web,
            // где #character-screen перекрывает всё.
            if (RoaGameBootstrap.Active != null && RoaGameBootstrap.Active.FrontendVisible) worldHud = false;
            bool mobile = MobileHudMode;
            bool details = DetailsVisible;
            HudFocusMode focus = HudFocusMode.Detailed;
            RefreshHudFocus(worldHud, mobile, focus);

            bool stateVisible = worldHud && _hud != null && _hud.HasState;
            _playerPanel.SetActive(stateVisible && !DesktopField);
            _mapPanel.SetActive(worldHud && _minimap != null);
            UpdateMinimapZoomInput(worldHud && _minimap != null && !mobile);
            _quickPanel.SetActive(stateVisible && details && _quickbar != null);
            // Combat notifications are retained in the system chat instead of a second HUD log.
            _logPanel.SetActive(false);
            RefreshConnectionStatus(gameplayScreen);

            RefreshSystemStatus();
            RefreshEconomyFeedback(worldHud);
            RefreshFoodStatus(stateVisible && details);
            RefreshInteractionPrompt(worldHud);
            RefreshGatherBar(worldHud);
            RefreshExitBanner(worldHud);
            RefreshQuickRadial();
            RefreshPlayer();
            if (details && !DesktopField)
            {
                RefreshConsole();

                RefreshQuickbar();
            }
            RefreshMinimap();
            RefreshLog();
            RefreshApocalypseReferenceOverlays(worldHud, mobile, details && !DesktopField && (!mobile || RoaHudLayout.Editing));
            RefreshContextDock(worldHud && stateVisible, Time.unscaledTime);
            RefreshDesktopHud(DesktopField, stateVisible);
            bool touchVitals = mobile && !RoaHudLayout.Editing;
            _mobileApText.gameObject.SetActive(touchVitals);
            _mobileApMeter.gameObject.SetActive(touchVitals);
            if (mobile && !RoaHudLayout.Editing)
            {
                float art = RoaTouchSkin.CanvasUnit(_canvas);
                RectTransform status = PlayerStatusRect;
                status.localScale = Vector3.one * art;
                status.anchoredPosition = new Vector2(RoaTouchSkin.SideInset, -RoaTouchSkin.TopInset) * art;
                status.sizeDelta = new Vector2(276f, 65f);
                RoaTouchSkin.SnapFace(status);
                Image plate = status.GetComponent<Image>();
                plate.sprite = RoaTouchSkin.Art("health");
                plate.type = Image.Type.Simple;
                plate.color = Color.white;
                _identityHpText.rectTransform.anchoredPosition = new Vector2(69f, 0f);
                _identityHpText.rectTransform.localScale = Vector3.one * .5f;
                _identityHpText.rectTransform.sizeDelta = new Vector2(200f, 84f);
                _identityHpText.fontSize = 48;
                _identityHpText.fontStyle = FontStyle.Normal;
                _identityHpText.color = RoaTouchSkin.Ink;
                RectTransform bar = (RectTransform)_identityHpFill.transform.parent;
                bar.anchoredPosition = new Vector2(23f, -41f);
                bar.sizeDelta = new Vector2(132f, 14f);
                if (stateVisible) RefreshMobileAp();
            }
        }

        private bool IsBuilt()
        {
            return _canvas != null && _safeRoot != null && _playerPanel != null
                && _mapPanel != null && _mapGroup != null && _quickPanel != null
                && _quickGroup != null && _logPanel != null && _systemPanel != null
                && _connectionPanel != null && _connectionTitle != null && _connectionDetail != null
                && _pvpPanel != null && _pvpText != null
                && _economyRoot != null && _consolePanel != null && _compactConsolePanel != null
                && _interactionPrompt != null && _exitBanner != null && _radialRoot != null
                && _slotButtons[0] != null && _slotTexts[0] != null;
        }

        private void Rebuild()
        {
            ReleaseApocalypseReferenceOverlays();
            if (_canvas != null) Destroy(_canvas.gameObject);
            _canvas = null;
            Build();
        }

        private void Build()
        {
            _focusInitialized = false;
            GameObject root = new GameObject("AdaptiveGameplayHud", typeof(RectTransform), typeof(Canvas),
                                             typeof(CanvasScaler), typeof(GraphicRaycaster));
            root.transform.SetParent(transform, false);
            _canvas = root.GetComponent<Canvas>();
            _canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            _canvas.sortingOrder = 30;
            CanvasScaler scaler = root.GetComponent<CanvasScaler>();
            RoaUiScale.Apply(scaler);
            _safeRoot = Rect("SafeArea", root.transform, Vector2.zero, Vector2.one,
                             new Vector2(0.5f, 0.5f), Vector2.zero, Vector2.zero);
            BuildPlayerPanel();
            BuildMinimapPanel();
            BuildWeaponConsole();
            BuildCompactWeaponConsole();
            BuildQuickbar();
            BuildInteractionPrompt();
            BuildGatherBar();
            BuildExitBanner();
            BuildQuickRadial(root.transform);
            BuildSystemStatus();
            BuildConnectionStatus();
            BuildPvpStatus();
            BuildEconomyFeedback();
            BuildFoodStatus();
            BuildCombatLog();
            BuildApocalypseReferenceOverlays();
            RoaApocalypseTmpFonts.Apply(root);
            ApplyHudTextContrast();
            if (FindAnyObjectByType<EventSystem>() == null)
            {
                var events = new GameObject("HudEventSystem", typeof(EventSystem), typeof(StandaloneInputModule));
                events.transform.SetParent(transform, false);
            }
            UpdateSafeArea(true);
        }

        /// <summary>
        /// Панель личности игрока — копия web-раскладки (17_player_frame_hud.css):
        /// готовый PNG, поверх которого в процентах позиционируются FPS с пингом,
        /// имя, здоровье и радиация. Здоровье остаётся доступно и с Synty-панелью,
        /// которая заменяет старую оружейную консоль; ОД показывают её лампы.
        /// </summary>
        private void BuildPlayerPanel()
        {
            RectTransform panel = PanelRect("PlayerStatus", _safeRoot, new Vector2(0f, 1f),
                                            new Vector2(0f, 1f), new Vector2(16f, -16f), new Vector2(224f, 116f));
            _playerPanel = panel.gameObject;
            panel.gameObject.AddComponent<RoaHudDragHandle>().Configure("status");
            Image playerBackground = panel.GetComponent<Image>();
            if (playerBackground != null) playerBackground.color = Panel;
            Outline playerBorder = panel.GetComponent<Outline>();
            if (playerBorder != null) playerBorder.effectColor = Border;

            _playerFrame = Raw("Frame", panel, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
            _playerFrame.raycastTarget = false;
            _playerFrame.color = Color.clear;
            _playerFrame.enabled = false;
            _identityHpFill = Bar("IdentityHealth", panel, new Vector2(16f, -74f),
                new Vector2(192f, 5f), HpHealthy);
            Image healthBack = _identityHpFill.transform.parent.GetComponent<Image>();
            if (healthBack != null) healthBack.color = new Color(0.16f, 0.19f, 0.21f, 1f);

            _fpsText = Label("Diagnostics", panel, Vector2.zero, Vector2.zero, 1,
                             TextAnchor.MiddleLeft, Color.clear);
            _fpsText.gameObject.SetActive(false);
            _nameText = Label("Name", panel, new Vector2(16f, -10f), new Vector2(192f, 28f), 14,
                              TextAnchor.MiddleLeft, MutedInk, FontStyle.Normal);
            _identityHpText = Label("HealthValue", panel, new Vector2(16f, -40f), new Vector2(192f, 30f), 22,
                TextAnchor.MiddleLeft, HpHealthy, FontStyle.Bold);
            _identityHpText.verticalOverflow = VerticalWrapMode.Overflow;
            _mobileApText = Label("TouchActionPoints", panel, new Vector2(158f, 0f), new Vector2(188f, 84f),
                43, TextAnchor.MiddleRight, RoaTouchSkin.Ink);
            _mobileApText.rectTransform.localScale = Vector3.one * .5f;
            _mobileApMeter = Rect("TouchActionMeter", panel, TopLeft, TopLeft, TopLeft,
                new Vector2(165f, -43f), new Vector2(88f, 9f));
            _mobileApSegments.Clear();
            _mobileApMax = -1;
            _statsText = Label("Progress", panel, new Vector2(16f, -88f), new Vector2(192f, 48f), 11,
                               TextAnchor.UpperLeft, MutedInk, FontStyle.Normal);
            _statsText.supportRichText = true;
            _statsText.verticalOverflow = VerticalWrapMode.Overflow;
            _statsText.gameObject.SetActive(true);
        }

        private void RefreshMobileAp()
        {
            int maximum = Mathf.Max(1, _hud.MaxAp);
            int tenths = Mathf.RoundToInt(Mathf.Clamp(_hud.Ap, 0f, maximum) * 10f);
            if (tenths == _mobileApTenths && maximum == _mobileApMax) return;
            _mobileApTenths = tenths;
            _mobileApMax = maximum;
            _mobileApText.text = "ОД " + (tenths / 10f).ToString("0.#") + "/" + maximum;
            int count = Mathf.Min(12, maximum);
            while (_mobileApSegments.Count < count)
            {
                RectTransform cell = Rect("Point", _mobileApMeter, Vector2.zero, Vector2.one,
                    Vector2.zero, Vector2.zero, Vector2.zero);
                var segment = cell.gameObject.AddComponent<Image>();
                segment.raycastTarget = false;
                _mobileApSegments.Add(segment);
            }
            for (int i = 0; i < _mobileApSegments.Count; i++)
            {
                Image cell = _mobileApSegments[i];
                cell.gameObject.SetActive(i < count);
                if (i >= count) continue;
                cell.rectTransform.anchorMin = new Vector2((float)i / count, 0f);
                cell.rectTransform.anchorMax = new Vector2((i + 1f) / count, 1f);
                cell.rectTransform.offsetMin = Vector2.zero;
                cell.rectTransform.offsetMax = new Vector2(-2f, 0f);
                cell.color = Color.Lerp(new Color32(82, 77, 65, 255), new Color32(231, 198, 128, 255),
                    tenths * count / (10f * maximum) - i);
            }
        }

        private void BuildMinimapPanel()
        {
            // Resolve map portraits before the HUD can expose marker Images.
            _mapLayoutInitialized = false;
            RoaLairIconCatalog.Preload();
            RoaWorldSiteIconCatalog.Preload();
            RectTransform panel = PanelRect("Minimap", _safeRoot, new Vector2(1f, 1f),
                                            new Vector2(1f, 1f), new Vector2(-16f, -16f), new Vector2(200f, 266f));
            _mapPanel = panel.gameObject;
            // Moving map pins should not invalidate the other HUD panels.
            panel.gameObject.AddComponent<Canvas>();
            panel.gameObject.AddComponent<GraphicRaycaster>();
            _mapGroup = panel.gameObject.AddComponent<CanvasGroup>();
            panel.gameObject.AddComponent<RoaHudDragHandle>().Configure("minimap");
            _mapTitle = NavigationLabel("Title", panel, new Vector2(12f, -8f), new Vector2(176f, 36f), 14,
                              TextAnchor.MiddleLeft, Ink);
            _mapTitle.verticalOverflow = VerticalWrapMode.Truncate;
            _mapTitle.horizontalOverflow = HorizontalWrapMode.Wrap;
            _mapTitle.resizeTextForBestFit = true;
            _mapTitle.resizeTextMinSize = 12 * NavigationFontDensity;
            _mapTitle.resizeTextMaxSize = 14 * NavigationFontDensity;
            RectTransform frame = Rect("Map", panel, new Vector2(0f, 1f), new Vector2(0f, 1f),
                                       new Vector2(0f, 1f), new Vector2(28f, -48f), new Vector2(MinimapPixels, MinimapPixels));
            Image screenBase = frame.gameObject.AddComponent<Image>();
            screenBase.type = Image.Type.Filled;
            screenBase.fillMethod = Image.FillMethod.Horizontal;
            screenBase.color = new Color(.10f, .14f, .16f, 1f);
            screenBase.raycastTarget = false;
            frame.gameObject.AddComponent<RectMask2D>();
            _mapFrame = frame;
            RectTransform map = MinimapRotor(frame);
            _mapRotor = map;
            _mapImage = map.gameObject.AddComponent<RawImage>();
            _mapImage.color = Color.white;
            _mapImage.raycastTarget = false;
            _markerLayer = Rect("Markers", map, Vector2.zero, Vector2.one,
                                new Vector2(0.5f, 0.5f), Vector2.zero, Vector2.zero);
            BuildCompass(frame);
            // Тир локации — чип в углу экрана миникарты: заголовок под рамкой устройства скрыт.
            RectTransform chip = Rect("Tier", panel, new Vector2(0f, 1f), new Vector2(0f, 1f),
                                      new Vector2(0f, 1f), new Vector2(12f, -199f), new Vector2(28f, 16f));
            Image chipBack = chip.gameObject.AddComponent<Image>();
            ApplyMatteSurface(chipBack, RoaUiPalette.TileBg);
            chipBack.raycastTarget = false;
            _tierChipText = NavigationLabel("Text", chip, Vector2.zero, new Vector2(28f, 16f), 11,
                                  TextAnchor.MiddleCenter, Ink);
            _tierChip = chip.gameObject;
            _tierChip.SetActive(false);
            // Погода, которая меняет игру (дождь, ливень, грязь), — чип рядом с тиром.
            RectTransform weatherChip = Rect("Weather", panel, new Vector2(0f, 1f), new Vector2(0f, 1f),
                                             new Vector2(0f, 1f), new Vector2(12f, -199f), new Vector2(72f, 16f));
            Image weatherBack = weatherChip.gameObject.AddComponent<Image>();
            weatherBack.color = Color.clear;
            weatherBack.raycastTarget = false;
            _weatherChipText = NavigationLabel("Text", weatherChip, Vector2.zero, new Vector2(72f, 16f), 11,
                                     TextAnchor.MiddleCenter, new Color(0.66f, 0.8f, 0.95f), FontStyle.Bold);
            _weatherChip = weatherChip.gameObject;
            _weatherChip.SetActive(false);
            _markerLayer.SetAsLastSibling();
            for (int i = 0; i < _markers.Length; i++)
            {
                RectTransform marker = Rect("Marker" + i, _markerLayer, Vector2.zero, Vector2.zero,
                                            new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(4f, 4f));
                _markers[i] = marker.gameObject.AddComponent<Image>();
                _markers[i].raycastTarget = false;
                _markers[i].gameObject.SetActive(false);
            }
            // \u041c\u0430\u0440\u043a\u0435\u0440 \u0438\u0433\u0440\u043e\u043a\u0430 \u2014 \u0437\u043d\u0430\u0447\u043e\u043a \u00abnavigation\u00bb \u0438\u0437 Material Design Icons (Apache 2.0,
            // \u0441\u043c. Resources/RealmUi/minimap-player.license.txt); \u043e\u0441\u0442\u0440\u0438\u0451 \u0441\u043c\u043e\u0442\u0440\u0438\u0442 \u0432\u0432\u0435\u0440\u0445.
            RectTransform arrow = Rect("Player", _markerLayer, Vector2.zero, Vector2.zero,
                                       new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(18f, 18f));
            _playerArrow = arrow.gameObject.AddComponent<Image>();
            _playerArrow.raycastTarget = false;
            _playerArrow.color = ActionAmber;
            _playerArrow.sprite = RoaMinimapPlayerIcon.Sprite;
            _playerArrow.preserveAspect = true;
            // Снимок локации пёстрый: без тёмной обводки значок на песке теряется.
            var arrowOutline = arrow.gameObject.AddComponent<Outline>();
            arrowOutline.effectColor = new Color(0f, 0f, 0f, 0.85f);
            arrowOutline.effectDistance = new Vector2(1.4f, -1.4f);
            _cellText = NavigationLabel("Cell", panel, new Vector2(13f, -190f), new Vector2(164f, 10f), 10,
                              TextAnchor.MiddleLeft, MutedInk);
            _cellText.gameObject.SetActive(false);

            // Карта мира: сетка зон с флажком там, где игрок. Правый край ряда отдан
            // кнопкам приближения, поэтому кнопка карты мира короче рамки.
            _mapState = NavigationLabel("MapState", panel, new Vector2(12f, -199f), new Vector2(176f, 19f), 13,
                TextAnchor.MiddleCenter, MutedInk);
            _mapState.text = string.Empty;
            _mapEmptyText = NavigationLabel("MapPlaceholder", frame, Vector2.zero, new Vector2(MinimapPixels, MinimapPixels), 13,
                TextAnchor.MiddleCenter, MutedInk);
            _mapEmptyText.text = "Подготовка карты";

            RectTransform world = Rect("WorldMap", panel, new Vector2(0f, 1f), new Vector2(0f, 1f),
                new Vector2(0f, 1f), new Vector2(8f, -222f), new Vector2(104f, 36f));
            Image worldImage = world.gameObject.AddComponent<Image>();
            ApplyMatteSurface(worldImage, RoaUiPalette.TileBg);
            Button worldButton = world.gameObject.AddComponent<Button>();
            ConfigureMapButton(worldButton, worldImage);
            worldButton.onClick.AddListener(() => RoaGameBootstrap.Active?.WorldOverview?.Toggle());
            Text worldLabel = NavigationLabel("Label", world, Vector2.zero, new Vector2(104f, 36f), 12,
                TextAnchor.MiddleCenter, Ink);
            worldLabel.text = "КАРТА МИРА";
            _mapWorldButton = world;
            _mapWorldLabel = worldLabel;
            MinimapZoomButton(panel, "−", new Vector2(116f, -222f), -1);
            MinimapZoomButton(panel, "+", new Vector2(156f, -222f), 1);
            _touchMapFrame = RoaTouchSkin.Plate(panel, "map", DesktopArt("map"));
            Button casing = _touchMapFrame.gameObject.AddComponent<Button>();
            casing.transition = Selectable.Transition.None;
            casing.onClick.AddListener(OpenFieldMap);
            _touchMapFrame.gameObject.SetActive(false);
            _touchMapMask = frame.gameObject.AddComponent<Mask>();
            _touchMapMask.enabled = false;
            _mapTap = Rect("OpenMap", frame, Vector2.zero, Vector2.one, Vector2.one * .5f,
                Vector2.zero, Vector2.zero).gameObject.AddComponent<Image>();
            _mapTap.color = Color.clear;
            _mapTap.gameObject.AddComponent<Button>().onClick.AddListener(OpenFieldMap);
            _mapTap.gameObject.SetActive(false);
            BuildTouchJournal();
        }

        /// <summary>Кнопка приближения миникарты: +1 ближе, −1 дальше.</summary>
        private void MinimapZoomButton(RectTransform panel, string caption, Vector2 position, int steps)
        {
            RectTransform rect = Rect("MinimapZoom" + (steps > 0 ? "In" : "Out"), panel,
                                      new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 1f),
                                      position, new Vector2(36f, 36f));
            var image = rect.gameObject.AddComponent<Image>();
            ApplyMatteSurface(image, RoaUiPalette.TileBg);
            var button = rect.gameObject.AddComponent<Button>();
            ConfigureMapButton(button, image);
            button.onClick.AddListener(() => _minimap?.ZoomBy(steps));
            if (steps > 0) _mapZoomIn = button; else _mapZoomOut = button;
            Text label = NavigationLabel("Label", rect, Vector2.zero, new Vector2(36f, 36f), 22,
                TextAnchor.MiddleCenter, Ink);
            label.text = caption;
        }

        private static void ConfigureMapButton(Button button, Image image)
        {
            image.raycastTarget = true;
            button.targetGraphic = image;
            ColorBlock colors = button.colors;
            colors.normalColor = Color.white;
            colors.highlightedColor = new Color(1.3f, 1.3f, 1.3f, 1f);
            colors.selectedColor = new Color(1.3f, 1.18f, .95f, 1f);
            colors.pressedColor = new Color(.7f, .7f, .7f, 1f);
            colors.disabledColor = new Color(.45f, .45f, .45f, .65f);
            button.colors = colors;
        }

        /// <summary>
        /// Оружейная консоль «Кромки» — центральный нижний модуль HUD.
        /// Точная копия web-раскладки: фон weapon_ui, поверх — проценты из
        /// 15_location_loading_screen.css:649-802. Внутри всегда есть действие,
        /// стоимость ОД, патроны, здоровье и броня — правило HUD web-клиента.
        /// </summary>
        private void BuildWeaponConsole()
        {
            // width min(1060px), aspect 2048/682, bottom 18 — как в css.
            RectTransform panel = Rect("WeaponConsole", _safeRoot, new Vector2(0.5f, 0f),
                                       new Vector2(0.5f, 0f), new Vector2(0.5f, 0f),
                                       new Vector2(0f, 72f), new Vector2(760f, 253f));
            _consolePanel = panel.gameObject;
            _consoleGroup = panel.gameObject.AddComponent<CanvasGroup>();
            _consoleGroup.interactable = false;
            _consoleGroup.blocksRaycasts = false;
            panel.gameObject.AddComponent<RoaHudDragHandle>().Configure("console");

            Sprite apocalypseBackground = RoaApocalypseUiSkin.Background;
            if (apocalypseBackground != null)
            {
                var frame = panel.gameObject.AddComponent<Image>();
                frame.sprite = apocalypseBackground;
                frame.type = Image.Type.Sliced;
                frame.color = new Color(0.79f, 0.74f, 0.64f, 0.96f);
                frame.raycastTarget = false;
            }
            else
            {
                var frame = panel.gameObject.AddComponent<RawImage>();
                frame.texture = Resources.Load<Texture2D>("RealmUi/weapon_ui");
                frame.raycastTarget = false;
            }

            // Ряд диодов: 31.5%/2.8%, ширина 37.5%, поровну по ряду.
            if (_ledCircle == null) _ledCircle = BuildCircleTexture();
            for (int i = 0; i < LedCount; i++)
            {
                float step = 0.375f / LedCount;
                RectTransform led = PercentRect("Led" + i, panel,
                    0.315f + step * i + step * 0.1f, 0.028f, step * 0.8f, 0.082f);
                var image = led.gameObject.AddComponent<Image>();
                image.sprite = Sprite.Create(_ledCircle,
                    new UnityEngine.Rect(0f, 0f, _ledCircle.width, _ledCircle.height),
                    new Vector2(0.5f, 0.5f));
                image.preserveAspect = true;
                image.color = LedOff;
                image.raycastTarget = false;
                _leds[i] = image;
            }

            _consoleHp = ConsoleBox(panel, "Hp", "ЗДОРОВЬЕ", 0.095f, 0.178f, 0.162f, 0.118f);
            _consoleAp = ConsoleBox(panel, "Ap", "ОД", 0.096f, 0.384f, 0.164f, 0.116f);
            _consoleArmor = ConsoleBox(panel, "Armor", "БРОНЯ", 0.094f, 0.605f, 0.18f, 0.122f);
            _consoleDamage = ConsoleBox(panel, "Damage", "УРОН", 0.767f, 0.175f, 0.145f, 0.117f);
            _consoleMag = ConsoleBox(panel, "Mag", "В МАГ.", 0.752f, 0.38f, 0.084f, 0.108f, 15);
            _consoleReserve = ConsoleBox(panel, "Reserve", "ЗАПАС", 0.841f, 0.38f, 0.085f, 0.108f, 15);
            _consoleAmmoType = ConsoleBox(panel, "AmmoType", "КАЛИБР", 0.757f, 0.564f, 0.168f, 0.156f);

            // Центральная сцена: 30%/16.5% 39.2%x56.5%.
            RectTransform stage = PercentRect("Stage", panel, 0.30f, 0.165f, 0.392f, 0.565f);
            _consoleModeLabel = PercentLabel("Mode", stage, 0.08f, 0.04f, 0.84f, 0.15f, 20,
                                             TextAnchor.MiddleCenter, new Color(0.851f, 0.718f, 0.412f), FontStyle.Bold);
            _consoleWeaponState = PercentLabel("WeaponState", stage, 0.08f, 0.19f, 0.84f, 0.10f, 11,
                                               TextAnchor.MiddleCenter, LedOn, FontStyle.Bold);
            // Силуэт оружия по центру сцены — web: 58% x 18% в центре
            // (15_css:787). Рендерится из той же GLB, что держит персонаж.
            RectTransform art = PercentRect("WeaponArt", stage, 0.21f, 0.30f, 0.58f, 0.34f);
            _weaponArtImage = art.gameObject.AddComponent<RawImage>();
            _weaponArtImage.raycastTarget = false;
            _weaponArtImage.enabled = false;

            _consoleApCost = PercentLabel("ApCost", stage, 0.10f, 0.62f, 0.26f, 0.25f, 24,
                                          TextAnchor.MiddleCenter, ConsoleAccent, FontStyle.Bold);
            _consoleAmmoMain = PercentLabel("AmmoMain", stage, 0.64f, 0.62f, 0.26f, 0.25f, 26,
                                            TextAnchor.MiddleCenter, ConsoleAccent, FontStyle.Bold);
            _consoleWeaponName = PercentLabel("WeaponName", stage, 0.23f, 0.68f, 0.54f, 0.16f, 13,
                                              TextAnchor.LowerCenter, new Color(0.902f, 0.808f, 0.592f, 0.72f));

            RectTransform conditionBack = PercentRect("Condition", stage, 0.31f, 0.885f, 0.38f, 0.05f);
            var back = conditionBack.gameObject.AddComponent<Image>();
            back.color = new Color(0.078f, 0.055f, 0.031f, 0.76f);
            back.raycastTarget = false;
            RectTransform fill = Rect("Fill", conditionBack, Vector2.zero, Vector2.one,
                                      new Vector2(0f, 0.5f), Vector2.zero, Vector2.zero);
            fill.offsetMin = new Vector2(1f, 1f);
            fill.offsetMax = new Vector2(-1f, -1f);
            _conditionFill = fill.gameObject.AddComponent<Image>();
            _conditionFill.color = new Color(0.878f, 0.769f, 0.376f, 1f);
            _conditionFill.raycastTarget = false;
        }

        public void SetWorldActivity(RoaWorldActivityCanvas activity)
        {
            _worldActivity = activity;
        }

        public bool IdentityVisible
        {
            get { return _playerPanel != null && _playerPanel.activeSelf; }
        }

        private void BuildCompactWeaponConsole()
        {
            RectTransform panel = PanelRect("CompactWeaponConsole", _safeRoot,
                new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(0f, 16f),
                new Vector2(560f, 66f));
            _compactConsolePanel = panel.gameObject;
            _compactConsoleGroup = panel.gameObject.AddComponent<CanvasGroup>();
            _compactConsoleGroup.interactable = false;
            _compactConsoleGroup.blocksRaycasts = false;
            panel.gameObject.AddComponent<RoaHudDragHandle>().Configure("console");

            Image background = panel.GetComponent<Image>();
            background.color = new Color(0.038f, 0.041f, 0.034f, 0.94f);
            Outline outline = panel.GetComponent<Outline>();
            outline.effectColor = new Color(ConsoleAccent.r, ConsoleAccent.g,
                ConsoleAccent.b, 0.58f);

            RectTransform hpTrack = Rect("HpTrack", panel, new Vector2(0f, 0f),
                new Vector2(0f, 0f), new Vector2(0f, 0f), new Vector2(12f, 8f),
                new Vector2(126f, 4f));
            Image hpBack = hpTrack.gameObject.AddComponent<Image>();
            hpBack.color = new Color(0.12f, 0.09f, 0.06f, 0.9f);
            hpBack.raycastTarget = false;
            RectTransform hpFill = Rect("Fill", hpTrack, Vector2.zero, Vector2.one,
                new Vector2(0f, 0.5f), Vector2.zero, Vector2.zero);
            hpFill.offsetMin = Vector2.zero;
            hpFill.offsetMax = Vector2.zero;
            _compactHpFill = hpFill.gameObject.AddComponent<Image>();
            _compactHpFill.raycastTarget = false;

            GameObject healthPrefab = Resources.Load<GameObject>(
                "ApocalypseHud/HUD_Apocalypse_HealthBar_01");
            bool hasSyntyHealth = healthPrefab != null;
            if (hasSyntyHealth)
            {
                GameObject health = Instantiate(healthPrefab, panel, false);
                health.name = "ApocalypseHudHealthBar";
                RectTransform healthRect = health.GetComponent<RectTransform>();
                healthRect.anchorMin = healthRect.anchorMax = new Vector2(0f, 1f);
                healthRect.pivot = new Vector2(0f, 1f);
                healthRect.anchoredPosition = new Vector2(8f, -7f);
                healthRect.sizeDelta = new Vector2(138f, 28f);
                RectTransform healthIcon = health.transform.Find("Icon") as RectTransform;
                if (healthIcon != null)
                {
                    healthIcon.anchorMin = healthIcon.anchorMax = new Vector2(0f, 0.5f);
                    healthIcon.pivot = new Vector2(0f, 0.5f);
                    healthIcon.anchoredPosition = Vector2.zero;
                    healthIcon.sizeDelta = new Vector2(18f, 18f);
                }
                foreach (Graphic graphic in health.GetComponentsInChildren<Graphic>(true))
                    graphic.raycastTarget = false;
                _syntyCompactHealth = health.GetComponentInChildren<Slider>(true);
                if (_syntyCompactHealth != null)
                {
                    RectTransform sliderRect = _syntyCompactHealth.transform as RectTransform;
                    sliderRect.anchorMin = sliderRect.anchorMax = Vector2.zero;
                    sliderRect.pivot = Vector2.zero;
                    sliderRect.anchoredPosition = new Vector2(25f, 1f);
                    sliderRect.sizeDelta = new Vector2(108f, 8f);
                    RectTransform sliderBackground = sliderRect.Find("Background") as RectTransform;
                    if (sliderBackground != null)
                    {
                        Stretch(sliderBackground, Vector2.zero);
                        Image barBackground = sliderBackground.GetComponent<Image>();
                        if (barBackground != null)
                            barBackground.color = new Color(0.23f, 0.18f, 0.12f, 1f);
                    }
                    RectTransform fillArea = sliderRect.Find("Fill Area") as RectTransform;
                    if (fillArea != null) Stretch(fillArea, Vector2.zero);
                    if (_syntyCompactHealth.fillRect != null)
                    {
                        Image barFill = _syntyCompactHealth.fillRect.GetComponent<Image>();
                        if (barFill != null)
                            barFill.color = new Color(0.90f, 0.62f, 0.30f, 1f);
                    }
                    if (_syntyCompactHealth.handleRect != null)
                    {
                        _syntyCompactHealth.handleRect.gameObject.SetActive(false);
                        _syntyCompactHealth.handleRect = null;
                    }
                    _syntyCompactHealth.interactable = false;
                    _syntyCompactHealth.minValue = 0f;
                    _syntyCompactHealth.maxValue = 1f;
                }
                hpTrack.gameObject.SetActive(false);
            }

            _compactHp = Label("Hp", panel,
                new Vector2(hasSyntyHealth ? 34f : 12f, hasSyntyHealth ? -6f : -8f),
                new Vector2(hasSyntyHealth ? 108f : 126f, hasSyntyHealth ? 16f : 23f),
                13, TextAnchor.MiddleLeft, HpHealthy, FontStyle.Bold);
            _compactAp = Label("Ap", panel, new Vector2(12f, -32f), new Vector2(126f, 20f),
                11, TextAnchor.MiddleLeft, ConsoleAccent, FontStyle.Bold);

            RectTransform leftDividerRect = Rect("LeftDivider", panel,
                new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 1f),
                new Vector2(148f, -10f), new Vector2(2f, 46f));
            Image leftDivider = leftDividerRect.gameObject.AddComponent<Image>();
            leftDivider.color = new Color(ConsoleAccent.r, ConsoleAccent.g,
                ConsoleAccent.b, 0.38f);
            leftDivider.raycastTarget = false;
            RectTransform rightDividerRect = Rect("RightDivider", panel,
                new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 1f),
                new Vector2(426f, -10f), new Vector2(2f, 46f));
            Image rightDivider = rightDividerRect.gameObject.AddComponent<Image>();
            rightDivider.color = new Color(ConsoleAccent.r, ConsoleAccent.g,
                ConsoleAccent.b, 0.38f);
            rightDivider.raycastTarget = false;

            _compactWeapon = Label("Weapon", panel, new Vector2(164f, -7f),
                new Vector2(246f, 25f), 15, TextAnchor.MiddleCenter, Ink, FontStyle.Bold);
            _compactWeaponState = Label("WeaponState", panel, new Vector2(164f, -34f),
                new Vector2(246f, 18f), 10, TextAnchor.MiddleCenter, LedOn, FontStyle.Bold);
            _compactAmmo = Label("Ammo", panel, new Vector2(440f, -10f),
                new Vector2(108f, 42f), 15, TextAnchor.MiddleCenter, ConsoleAccent, FontStyle.Bold);
            _compactAmmo.horizontalOverflow = HorizontalWrapMode.Wrap;
            _compactConsolePanel.SetActive(false);
        }

        /// <summary>Бокс консоли: подпись сверху, значение снизу, по центру.</summary>
        private Text ConsoleBox(RectTransform panel, string name, string title,
                                float left, float top, float width, float height,
                                int valueSize = 19)
        {
            RectTransform box = PercentRect(name, panel, left, top, width, height);
            Sprite bar = RoaApocalypseUiSkin.Bar;
            if (bar != null)
            {
                Image casing = box.gameObject.AddComponent<Image>();
                casing.sprite = bar;
                casing.type = Image.Type.Sliced;
                casing.color = new Color(0.78f, 0.72f, 0.59f, 0.88f);
                casing.raycastTarget = false;
            }
            Text label = PercentLabel("Label", box, 0.04f, 0.02f, 0.92f, 0.36f, 9,
                                      TextAnchor.MiddleCenter, ConsoleLabel, FontStyle.Bold);
            label.text = title;
            Text value = PercentLabel("Value", box, 0.03f, 0.41f, 0.94f, 0.56f,
                Mathf.Min(valueSize, 12), TextAnchor.MiddleCenter, ConsoleValue, FontStyle.Bold);
            return value;
        }

        /// <summary>Дочерний Rect по долям родителя от верхнего левого угла — как проценты в css.</summary>
        private static RectTransform PercentRect(string name, Transform parent,
                                                 float left, float top, float width, float height)
        {
            GameObject child = new GameObject(name, typeof(RectTransform));
            RectTransform rect = child.GetComponent<RectTransform>();
            rect.SetParent(parent, false);
            rect.anchorMin = new Vector2(left, 1f - top - height);
            rect.anchorMax = new Vector2(left + width, 1f - top);
            rect.offsetMin = Vector2.zero;
            rect.offsetMax = Vector2.zero;
            return rect;
        }

        private static Text PercentLabel(string name, Transform parent, float left, float top,
                                         float width, float height, int fontSize,
                                         TextAnchor alignment, Color color,
                                         FontStyle style = FontStyle.Normal)
        {
            RectTransform rect = PercentRect(name, parent, left, top, width, height);
            Text label = rect.gameObject.AddComponent<Text>();
            label.font = RoaUiFont.Default;
            label.fontSize = fontSize;
            label.alignment = alignment;
            label.color = color;
            label.fontStyle = style;
            label.raycastTarget = false;
            label.supportRichText = false;
            label.horizontalOverflow = HorizontalWrapMode.Overflow;
            Shadow shadow = rect.gameObject.AddComponent<Shadow>();
            shadow.effectColor = new Color(0f, 0f, 0f, 0.62f);
            shadow.effectDistance = new Vector2(1f, -1f);
            shadow.useGraphicAlpha = true;

            // Без этого Text выше своей области не рисуется ВООБЩЕ: в узких
            // боксах «В МАГ.»/«ЗАПАС» значения просто исчезали.
            label.verticalOverflow = VerticalWrapMode.Overflow;
            return label;
        }

        /// <summary>Круг для диода: у UI.Image без спрайта форма только квадратная.</summary>
        private static Texture2D BuildCircleTexture()
        {
            const int size = 24;
            var texture = new Texture2D(size, size, TextureFormat.RGBA32, false);
            float half = (size - 1f) * 0.5f;

            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float distance = Mathf.Sqrt((x - half) * (x - half) + (y - half) * (y - half)) / half;
                    float alpha = Mathf.Clamp01((1f - distance) * 6f);
                    texture.SetPixel(x, y, new Color(1f, 1f, 1f, alpha));
                }
            }

            texture.Apply();
            return texture;
        }

        private void BuildQuickbar()
        {
            _quickbarLayoutSet = false;
            RectTransform panel = PanelRect("Quickbar", _safeRoot, new Vector2(0.5f, 0f),
                                            new Vector2(0.5f, 0f), new Vector2(0f, 14f), new Vector2(566f, 54f));
            _quickPanel = panel.gameObject;
            _quickGroup = panel.gameObject.AddComponent<CanvasGroup>();
            panel.gameObject.AddComponent<RoaHudDragHandle>().Configure("quickbar");
            if (TryBuildApocalypseActionBar(panel)) return;
            for (int i = 0; i < _slotButtons.Length; i++)
            {
                int slot = i;
                Button button = RoaApocalypseUiKit.CreateSlotButton(panel, "Slot" + i);
                RectTransform slotRect = (RectTransform)button.transform;
                slotRect.anchorMin = slotRect.anchorMax = new Vector2(0f, 1f);
                slotRect.pivot = new Vector2(0f, 1f);
                slotRect.anchoredPosition = new Vector2(12f + i * 69f, -2f);
                slotRect.sizeDelta = new Vector2(44f, 44f);
                ColorBlock colors = button.colors;
                colors.highlightedColor = new Color(0.30f, 0.24f, 0.11f, 1f);
                colors.pressedColor = new Color(0.48f, 0.35f, 0.13f, 1f);
                button.colors = colors;
                button.onClick.AddListener(() => UseHudSlot(slot));
                _slotButtons[i] = button;
                _slotTexts[i] = Label("Label", slotRect, Vector2.zero, slotRect.sizeDelta, 11,
                                      TextAnchor.MiddleCenter, Ink, FontStyle.Bold);
                Stretch(_slotTexts[i].rectTransform, new Vector2(3f, 3f));
            }
            _quickStatus = Label("Status", panel, new Vector2(10f, -46f), new Vector2(546f, 8f), 9,
                                 TextAnchor.MiddleCenter, MutedInk);
        }

        private void BuildCombatLog()
        {
            // Web держит журнал слева снизу без рамки (#log: left 8, снизу),
            // полупрозрачным текстом поверх мира.
            RectTransform panel = Rect("CombatLog", _safeRoot, new Vector2(0f, 0f),
                                       new Vector2(0f, 0f), new Vector2(0f, 0f),
                                       new Vector2(12f, 12f), new Vector2(360f, 118f));
            _logPanel = panel.gameObject;
            panel.gameObject.AddComponent<RoaHudDragHandle>().Configure("combatLog");
            _logText = Label("Lines", panel, new Vector2(0f, 0f), new Vector2(360f, 118f), 12,
                             TextAnchor.LowerLeft, new Color(0.86f, 0.82f, 0.68f, 0.92f));
            _logText.horizontalOverflow = HorizontalWrapMode.Wrap;
            _logText.verticalOverflow = VerticalWrapMode.Truncate;
        }

        /// <summary>
        /// Мобильный ландшафт по web (02_mobile_fullscreen_touch.css, 13:647, 17:197):
        /// рамка игрока ≈47vw слева сверху, оружейная консоль по центру внизу в
        /// масштабе 0.62 над зоной джойстика, миникарта меньше, системный журнал и
        /// лог боя скрыты — место занимают сенсорные кнопки.
        /// </summary>
        private bool MobileHudMode
        {
            get { return _mobile != null ? _mobile.ControlsEnabled : Application.isMobilePlatform; }
        }

        // Drawer state controls informational panels without changing the world camera or input scale.
        public bool DetailsVisible
        {
            get
            {
                if (!MobileHudMode || RoaHudLayout.Editing) return true;
                if (_mobileCanvas == null && _mobile != null)
                    _mobileCanvas = _mobile.GetComponent<RoaMobileControlsCanvas>();
                return _mobileCanvas != null && _mobileCanvas.NavigationOpen;
            }
        }

        public HudFocusMode CurrentFocusMode { get { return _focusMode; } }

        public RectTransform QuickbarRect => _quickPanel != null && _quickPanel.activeInHierarchy
            ? (RectTransform)_quickPanel.transform : null;
        public RectTransform PlayerStatusRect => _playerPanel != null
            ? _playerPanel.transform as RectTransform : null;
        public RectTransform NavigationCompassRect => _apocalypseCompass != null
            ? _apocalypseCompass.transform as RectTransform : null;

        private void RefreshHudFocus(bool worldHud, bool mobile, HudFocusMode resolved)
        {
            bool visible = worldHud && _hud != null && _hud.HasState;
            if (!visible)
            {
                _consolePanel.SetActive(false);
                _compactConsolePanel.SetActive(false);
                _focusInitialized = false;
                return;
            }

            if (!_focusInitialized || resolved != _focusMode || _focusMobile != mobile)
            {
                _focusMode = resolved;
                _focusMobile = mobile;
                ApplyQuickbarLayout(mobile);
                ApplyPanelLayout((RectTransform)_mapPanel.transform,
                    MapFocusScale(mobile, _focusMode), ResolveLayout(mobile).MapPosition);
                ApplyPanelLayout((RectTransform)_compactConsolePanel.transform,
                    CompactConsoleFocusScale(mobile, _focusMode),
                    CompactConsolePosition(mobile));
                _focusInitialized = true;
            }
            // The selected Apocalypse composition stays in place through combat,
            // activity and input. The legacy console is only a missing-pack fallback.
            _consolePanel.SetActive(DetailsVisible && _apocalypseActionBar == null);
            _compactConsolePanel.SetActive(false);
            _consoleGroup.alpha = 1f;
            _compactConsoleGroup.alpha = 0f;
            if (_mapGroup != null) _mapGroup.alpha = 1f;
            if (_quickGroup != null) _quickGroup.alpha = 1f;
            ClampBottomPanelToSafeArea((RectTransform)_consolePanel.transform);
        }

        private void ApplyAdaptiveLayout(bool mobile)
        {
            LayoutProfile layout = ResolveLayout(mobile);
            ApplyPanelLayout((RectTransform)_playerPanel.transform,
                layout.PlayerScale, layout.PlayerPosition);
            Image hpPlate = _playerPanel.GetComponent<Image>();
            hpPlate.sprite = mobile && !RoaHudLayout.Editing ? RoaUiPalette.Pill() : RoaUiPalette.Plate();
            hpPlate.type = Image.Type.Sliced;
            _nameText.gameObject.SetActive(!mobile || RoaHudLayout.Editing);
            _statsText.gameObject.SetActive(!mobile || RoaHudLayout.Editing);
            bool field = mobile && !RoaHudLayout.Editing;
            _identityHpText.rectTransform.localScale = Vector3.one;
            _identityHpText.rectTransform.sizeDelta = new Vector2(192f, 30f);
            _identityHpText.fontStyle = FontStyle.Bold;
            _identityHpText.GetComponent<Shadow>().enabled = !field;
            ((RectTransform)_identityHpFill.transform.parent).sizeDelta = new Vector2(192f, 5f);
            _identityHpFill.transform.parent.GetComponent<Image>().enabled = !field;
            _identityHpFill.sprite = field ? RoaTouchSkin.Art("vital-fill") : null;
            _identityHpFill.type = field ? Image.Type.Sliced : Image.Type.Simple;
            _playerPanel.GetComponent<Outline>().enabled = !field;
            _identityHpText.rectTransform.anchoredPosition = new Vector2(16f, -40f);
            ((RectTransform)_identityHpFill.transform.parent).anchoredPosition = new Vector2(16f, -74f);
            _cachedPlayerPanel = null;
            _identityHpText.fontSize = mobile ? 24 : 22;
            _nameText.fontSize = mobile ? 20 : 14;
            _statsText.fontSize = mobile ? 17 : 11;
            ApplyPanelLayout((RectTransform)_consolePanel.transform,
                layout.ConsoleScale, _apocalypseActionBar != null && !mobile
                    ? layout.ConsolePosition + new Vector2(0f, 130f)
                    : layout.ConsolePosition);
            ApplyPanelLayout((RectTransform)_compactConsolePanel.transform,
                CompactConsoleFocusScale(mobile, _focusMode), CompactConsolePosition(mobile));
            ApplyPanelLayout((RectTransform)_mapPanel.transform,
                MapFocusScale(mobile, _focusMode), layout.MapPosition);
            ApplyQuickbarLayout(mobile);
        }

        private float HudPixelsPerCssPixel => RoaUiViewport.PixelsPerCssPixel(_canvas);
        private float HudCssPixelsPerUnit => _canvas.scaleFactor / HudPixelsPerCssPixel;

        private bool CompactQuickbarLayout => MobileHudMode && _safeRoot != null
            && _safeRoot.rect.width * HudCssPixelsPerUnit < 720f;

        private void ApplyQuickbarLayout(bool mobile)
        {
            if (_quickPanel == null || _safeRoot == null || _canvas.scaleFactor <= 0f) return;
            RectTransform panel = (RectTransform)_quickPanel.transform;
            float framebufferScale = _canvas.scaleFactor;
            float pixelsPerCssPixel = HudPixelsPerCssPixel;
            float pixelScale = framebufferScale / pixelsPerCssPixel;
            if (_quickbarLayoutSet && _quickbarLayoutMobile == mobile
                && Mathf.Approximately(_quickbarLayoutWidth, panel.rect.width)
                && Mathf.Approximately(_quickbarLayoutParentWidth, _safeRoot.rect.width)
                && Mathf.Approximately(_quickbarLayoutPixelScale, pixelScale)) return;
            _quickbarLayoutSet = true; _quickbarLayoutMobile = mobile;
            _quickbarLayoutWidth = panel.rect.width; _quickbarLayoutParentWidth = _safeRoot.rect.width;
            _quickbarLayoutPixelScale = pixelScale;
            float scale = ResolveLayout(mobile).QuickbarScale;
            Vector2 position = QuickbarFocusPosition(mobile, _focusMode);
            bool compact = mobile && CompactQuickbarLayout;
            if (mobile) scale = Mathf.Max(scale, 44.25f / (120f * .625f * pixelScale));
            if (_apocalypseActionBar != null)
            {
                RectTransform bar = (RectTransform)_apocalypseActionBar.transform;
                RectTransform items = bar.Find("ActionBar") as RectTransform;
                if (items != null) items.sizeDelta = new Vector2(bar.rect.width, items.rect.height);
                for (int i = 0; i < _slotButtons.Length; i++)
                {
                    RectTransform slot = (RectTransform)_slotButtons[i].transform;
                    slot.sizeDelta = new Vector2(compact ? 120f : 126f, 120f);
                    slot.anchoredPosition = new Vector2((i - 2.5f) * (bar.rect.width / 6f), 0f);
                }
            }
            if (mobile)
            {
                _safeRoot.GetWorldCorners(_occupiedScreenCorners);
                Vector2 left = RectTransformUtility.WorldToScreenPoint(null, _occupiedScreenCorners[0]);
                Vector2 right = RectTransformUtility.WorldToScreenPoint(null, _occupiedScreenCorners[2]);
                Rect safe = UnityEngine.Rect.MinMaxRect(left.x, left.y, right.x, right.y);
                RoaMobileControlsCanvas.Layout touch = RoaMobileControlsCanvas.CalculateLayout(Screen.width, Screen.height, safe);
                float half = panel.rect.width * scale * .5f;
                // Keep this reserve stable while a finger is held; the dock does
                // not chase the thumb or move a target during pointer-down.
                float preferredLeft = 88f / pixelScale;
                position.x = Mathf.Max(0f, preferredLeft + half - _safeRoot.rect.width * .5f);
                // CalculateLayout already returns framebuffer rectangles.
                float actionsLeft = Mathf.Min(touch.Extra.xMin, Mathf.Min(touch.Interact.xMin, touch.Fire.xMin));
                float maximum = (actionsLeft - safe.xMin - 8f * pixelsPerCssPixel) / framebufferScale
                    - half - _safeRoot.rect.width * .5f;
                position.x = Mathf.Min(position.x, maximum);
                position.x = Mathf.Max(position.x, -_safeRoot.rect.width * .5f + half + 4f / pixelScale);
            }
            ApplyPanelLayout(panel, scale, position);
        }

        private static void ApplyPanelLayout(RectTransform panel, float scale, Vector2 position)
        {
            panel.localScale = Vector3.one * scale;
            position = new Vector2(Mathf.Round(position.x), Mathf.Round(position.y));
            RoaHudDragHandle drag = panel.GetComponent<RoaHudDragHandle>();
            if (drag != null) drag.SetBasePosition(position);
            else panel.anchoredPosition = position;
        }

        private static void ClampBottomPanelToSafeArea(RectTransform panel)
        {
            if (panel == null) return;
            RectTransform parent = panel.parent as RectTransform;
            Vector2 parentSize = parent != null ? parent.rect.size : Vector2.zero;
            panel.anchoredPosition = ClampBottomPanelPosition(panel.anchoredPosition,
                panel.rect.size, panel.localScale.x, parentSize);
        }

        private void BuildSystemStatus()
        {
            // #system-log-panel: right 12, top 206 (под миникартой), width 190, max-height 138.
            RectTransform panel = PanelRect("SystemStatus", _safeRoot, new Vector2(1f, 1f),
                                            new Vector2(1f, 1f), new Vector2(-16f, -228f), new Vector2(190f, 82f));
            panel.GetComponent<Image>().color = new Color(0.031f, 0.039f, 0.039f, 0.42f);
            panel.GetComponent<Outline>().effectColor = new Color(0.89f, 0.765f, 0.431f, 0.36f);
            _systemPanel = panel.gameObject;
            RectTransform head = Rect("Head", panel, new Vector2(0f, 1f), new Vector2(1f, 1f),
                                      new Vector2(0.5f, 1f), Vector2.zero, new Vector2(0f, 28f));
            head.gameObject.AddComponent<Image>().color = new Color(0f, 0f, 0f, 0.24f);
            Text headText = Label("Title", head, new Vector2(9f, -4f), new Vector2(200f, 20f), 10,
                                  TextAnchor.MiddleLeft, ConsoleAccent, FontStyle.Bold);
            headText.text = "СИСТЕМА";
            _systemText = Label("Text", panel, new Vector2(9f, -32f), new Vector2(172f, 44f), 10,
                                TextAnchor.UpperLeft, new Color(0.624f, 0.784f, 0.816f, 1f));
            _systemText.horizontalOverflow = HorizontalWrapMode.Wrap;
            _systemText.verticalOverflow = VerticalWrapMode.Truncate;
            _systemText.lineSpacing = 1.1f;
            _systemPanel.SetActive(false);
        }

        private void BuildConnectionStatus()
        {
            RectTransform panel = PanelRect("ConnectionStatus", _safeRoot, new Vector2(0.5f, 1f),
                                            new Vector2(0.5f, 1f), new Vector2(0f, -14f),
                                            new Vector2(430f, 58f));
            _connectionPanel = panel.gameObject;
            _connectionBack = panel.GetComponent<Image>();
            _connectionOutline = panel.GetComponent<Outline>();

            if (_ledCircle == null) _ledCircle = BuildCircleTexture();
            RectTransform dot = Rect("State", panel, new Vector2(0f, 1f), new Vector2(0f, 1f),
                                     new Vector2(0.5f, 0.5f), new Vector2(21f, -29f),
                                     new Vector2(11f, 11f));
            _connectionDot = dot.gameObject.AddComponent<Image>();
            _connectionDot.sprite = Sprite.Create(_ledCircle,
                new UnityEngine.Rect(0f, 0f, _ledCircle.width, _ledCircle.height),
                new Vector2(0.5f, 0.5f));
            _connectionDot.preserveAspect = true;
            _connectionDot.raycastTarget = false;

            _connectionTitle = Label("Title", panel, new Vector2(40f, -7f),
                                     new Vector2(374f, 22f), 12,
                                     TextAnchor.MiddleLeft, ConsoleAccent, FontStyle.Bold);
            _connectionDetail = Label("Detail", panel, new Vector2(40f, -30f),
                                      new Vector2(374f, 18f), 10,
                                      TextAnchor.MiddleLeft, MutedInk);
            _connectionPanel.SetActive(false);
        }

        /// <summary>
        /// Верх баннера режима зоны от верха безопасной области, в единицах HUD
        /// (RoaUiScale). Над ним висит баннер Сдвига, под ним — счёт осады.
        /// </summary>
        public const float ZoneBannerTop = 78f;

        /// <summary>
        /// Текст баннера режима зоны — лестница экономики v3: синяя `pve`,
        /// жёлтая `pvp`, красная `pvpFullDrop` (инвентарь выпадает, экипировка
        /// цела) и чёрная `pvpBlack` (выпадает всё, часть становится ломом).
        /// </summary>
        public static string ZoneModeBannerText(string mode)
        {
            switch ((mode ?? string.Empty).Trim())
            {
                case "pvpBlack": return "PvP · ВЫПАДАЕТ ВСЁ · ЧАСТЬ В ЛОМ";
                case "pvpFullDrop": return "PvP · ТЕРЯЕТСЯ ИНВЕНТАРЬ · ЭКИПИРОВКА ЦЕЛА";
                case "pvpEvent": return "PvP · ВЕЩИ СОХРАНЯЮТСЯ";
                case "pvp": return "PvP · ВЕЩИ СОХРАНЯЮТСЯ · ИЗНОС";
                case "pve": return "PvE · PvP ОТКЛЮЧЁН · ВЕЩИ СОХРАНЯЮТСЯ";
                default: return "МИРНЫЙ · PvP ОТКЛЮЧЁН";
            }
        }



        public static ConnectionBannerState DescribeConnection(
            RoaSocketClient.ConnectionPhase phase, int reconnectAttempt,
            float retryRemainingSeconds, string lastError, bool restored)
        {
            if (phase == RoaSocketClient.ConnectionPhase.Joined)
            {
                return restored
                    ? new ConnectionBannerState(ConnectionBannerKind.Restored,
                        "СВЯЗЬ ВОССТАНОВЛЕНА", "Мир снова синхронизирован с сервером")
                    : new ConnectionBannerState(ConnectionBannerKind.Hidden, string.Empty, string.Empty);
            }

            int attempt = Mathf.Max(1, reconnectAttempt);
            switch (phase)
            {
                case RoaSocketClient.ConnectionPhase.Disconnected:
                    int seconds = Mathf.Max(0, Mathf.CeilToInt(retryRemainingSeconds));
                    string retry = seconds > 0
                        ? "Повтор через " + seconds + " с · попытка " + attempt
                        : "Ожидаем повторное подключение · попытка " + attempt;
                    return new ConnectionBannerState(ConnectionBannerKind.Interrupted,
                        "СВЯЗЬ С ПУСТОШЬЮ ПОТЕРЯНА", retry);
                case RoaSocketClient.ConnectionPhase.Connecting:
                    return new ConnectionBannerState(ConnectionBannerKind.Connecting,
                        "ВОССТАНАВЛИВАЕМ СВЯЗЬ", "Подключение к серверу · попытка " + attempt);
                case RoaSocketClient.ConnectionPhase.Connected:
                case RoaSocketClient.ConnectionPhase.Joining:
                    // Пока сервер держит прошлую сессию, вход повторяется по таймеру.
                    // Причину и обратный отсчёт кладёт сюда RoaSocketClient.
                    return new ConnectionBannerState(ConnectionBannerKind.Synchronizing,
                        "СИНХРОНИЗИРУЕМ МИР", string.IsNullOrWhiteSpace(lastError)
                            ? "Сервер отвечает · восстанавливаем персонажа" : lastError.Trim());
                case RoaSocketClient.ConnectionPhase.Rejected:
                    return new ConnectionBannerState(ConnectionBannerKind.Rejected,
                        "СЕССИЯ ОТКЛОНЕНА", string.IsNullOrWhiteSpace(lastError)
                            ? "Вернитесь к выбору персонажа" : lastError.Trim());
                default:
                    return new ConnectionBannerState(ConnectionBannerKind.Hidden,
                        string.Empty, string.Empty);
            }
        }

        private void RefreshConnectionStatus(bool gameplayScreen)
        {
            RoaSocketClient socket = _hud != null ? _hud.Socket : null;
            if (!gameplayScreen || socket == null)
            {
                _connectionInterrupted = false;
                _connectionRestoredUntil = 0f;
                _connectionPanel.SetActive(false);
                return;
            }

            RoaSocketClient.ConnectionPhase phase = socket.Phase;
            if (phase != RoaSocketClient.ConnectionPhase.Joined)
            {
                _connectionInterrupted = true;
                _connectionRestoredUntil = 0f;
            }
            else if (_connectionInterrupted)
            {
                _connectionInterrupted = false;
                _connectionRestoredUntil = Time.unscaledTime + 2.4f;
            }

            bool restored = phase == RoaSocketClient.ConnectionPhase.Joined
                && Time.unscaledTime < _connectionRestoredUntil;
            ConnectionBannerState state = DescribeConnection(phase, socket.ReconnectAttempt,
                socket.ReconnectDelayRemainingSeconds, socket.LastError, restored);
            bool visible = state.Kind != ConnectionBannerKind.Hidden;
            _connectionPanel.SetActive(visible);
            if (!visible) return;

            Color accent;
            if (state.Kind == ConnectionBannerKind.Restored)
                accent = new Color(0.46f, 0.84f, 0.42f, 1f);
            else if (state.Kind == ConnectionBannerKind.Rejected)
                accent = new Color(1f, 0.36f, 0.28f, 1f);
            else
                accent = new Color(1f, 0.72f, 0.25f, 1f);

            _connectionBack.color = new Color(0.035f, 0.04f, 0.035f, 0.94f);
            _connectionOutline.effectColor = new Color(accent.r, accent.g, accent.b, 0.82f);
            float pulse = state.Kind == ConnectionBannerKind.Restored
                ? 1f
                : 0.83f + 0.17f * Mathf.Sin(Time.unscaledTime * 4.6f);
            _connectionDot.color = new Color(accent.r, accent.g, accent.b, Mathf.Clamp01(pulse));
            _connectionTitle.color = accent;
            _connectionTitle.text = state.Title;
            _connectionDetail.text = state.Detail;
        }

        private bool _lastHudEditing;

        private void UpdateSafeArea(bool force = false)
        {
            Rect area = Screen.safeArea;
            bool mobile = MobileHudMode;
            float pixelsPerCssPixel = HudPixelsPerCssPixel;
            if (!force && area == _lastSafeArea && mobile == _lastMobile && _lastHudEditing == RoaHudLayout.Editing
                && Mathf.Approximately(pixelsPerCssPixel, _lastHudPixelsPerCssPixel)) return;
            _lastHudPixelsPerCssPixel = pixelsPerCssPixel;
            _lastHudEditing = RoaHudLayout.Editing;
            _quickbarLayoutSet = false;
            _lastSafeArea = area;
            _lastMobile = mobile;
            RoaUiScale.Apply(_canvas != null ? _canvas.GetComponent<CanvasScaler>() : null, mobile);
            Vector2 min = area.position;
            Vector2 max = area.position + area.size;
            min.x /= Mathf.Max(1f, Screen.width);
            min.y /= Mathf.Max(1f, Screen.height);
            max.x /= Mathf.Max(1f, Screen.width);
            max.y /= Mathf.Max(1f, Screen.height);
            _safeRoot.anchorMin = min;
            _safeRoot.anchorMax = max;
            _safeRoot.offsetMin = Vector2.zero;
            _safeRoot.offsetMax = Vector2.zero;
            ApplyAdaptiveLayout(mobile);
            ((RectTransform)_logPanel.transform).anchoredPosition = new Vector2(12f, mobile ? 142f : 12f);
            ((RectTransform)_systemPanel.transform).anchoredPosition = new Vector2(-16f, mobile ? -184f : -228f);
            ApplyInteractionPromptLayout(mobile);
            ApplyGatherBarLayout(mobile);
        }

        private void RefreshSystemStatus()
        {
            // The artifact detector has no own notice surface. Interaction messages
            // already enter the system chat through RoaInteraction.Show.
            if (_artifacts != null)
            {
                string failure = _artifacts.ConsumePickupFailure();
                if (!string.IsNullOrEmpty(failure)) RoaChatCanvas.WriteSystem(failure);
            }
            _systemPanel.SetActive(false);
        }

        private void RefreshPlayer()
        {
            if (_hud == null || !_playerPanel.activeSelf) return;
            string playerName = _hud.DisplayName;
            if (_cachedPlayerPanel == _playerPanel && _cachedPlayerName == playerName
                && _cachedRadiation == _hud.Radiation && _cachedRadiationRate == _hud.RadiationRate
                && _cachedIdentityHp == _hud.Hp && _cachedIdentityMaxHp == _hud.MaxHp) return;
            _cachedPlayerPanel = _playerPanel; _cachedPlayerName = playerName;
            _cachedRadiation = _hud.Radiation; _cachedRadiationRate = _hud.RadiationRate;
            _playerFrame.texture = null;
            _playerFrame.enabled = false;
            _nameText.text = playerName;
            _cachedIdentityHp = _hud.Hp; _cachedIdentityMaxHp = _hud.MaxHp;
            float hp = _hud.MaxHp > 0 ? Mathf.Clamp01((float)_hud.Hp / _hud.MaxHp) : 0f;
            Color health = hp <= 0.25f ? HpCritical : hp <= 0.55f ? HpWarning : HpHealthy;
            _identityHpText.text = (MobileHudMode && !RoaHudLayout.Editing ? "" : "ОЗ ") + _hud.Hp + "/" + Mathf.Max(1, _hud.MaxHp);
            _identityHpText.color = health;
            _identityHpFill.color = MobileHudMode && !RoaHudLayout.Editing && hp > .55f
                ? new Color32(133, 203, 143, 255) : health;
            SetFill(_identityHpFill, hp);
            bool exposed = _hud.RadiationRate > 0f;
            ((RectTransform)_playerPanel.transform).sizeDelta = new Vector2(224f, exposed ? 144f : 116f);
            _statsText.text = "РАД " + _hud.Radiation.ToString("0.#") + "/500"
                + (exposed ? "\n+" + _hud.RadiationRate.ToString("0.#") + " рад/с" : string.Empty);
            _statsText.color = exposed ? new Color(1f, 0.80f, 0.37f, 1f) : MutedInk;
            Image statusBack = _playerPanel.GetComponent<Image>();
            if (statusBack != null) statusBack.color = exposed
                ? new Color(0.15f, 0.12f, 0.085f, 0.96f) : Panel;
        }

        /// <summary>
        /// Данные оружейной консоли. Формат повторяет renderWeaponReadout()
        /// (13_minimap_hud_loop.js:204): патроны с ведущими нулями, «—» у ближнего
        /// боя, диоды по текущим ОД, цвет здоровья по трети запаса.
        /// </summary>
        private void RefreshConsole()
        {
            if (_hud == null || (!_consolePanel.activeSelf && !_compactConsolePanel.activeSelf)) return;

            RoaWeaponData.Weapon weapon = RoaWeaponData.Get(_hud.WeaponId);
            RoaWeaponData.FireMode mode = RoaWeaponData.Mode(_hud.WeaponId,
                _combat != null ? _combat.FireMode : "single", _hud.WeaponSkillPercent);

            if (_weaponArt == null)
            {
                _weaponArt = gameObject.AddComponent<RoaWeaponArt>();
                _weaponArt.BaseUrl = RoaGameBootstrap.ActiveBaseUrl;
            }
            _weaponArt.Show(_hud.WeaponId, _hud.WeaponMods);
            _weaponArtImage.texture = _weaponArt.ArtTexture;
            _weaponArtImage.enabled = _weaponArt.ArtTexture != null;

            float hpRatio = _hud.MaxHp > 0 ? Mathf.Clamp01((float)_hud.Hp / _hud.MaxHp) : 0f;
            _consoleHp.text = _hud.Hp + "/" + Mathf.Max(1, _hud.MaxHp);
            _consoleHp.color = hpRatio <= 0.25f ? HpCritical : (hpRatio <= 0.55f ? HpWarning : HpHealthy);

            _consoleAp.text = Mathf.FloorToInt(_hud.Ap) + "/" + Mathf.Max(1, _hud.MaxAp);

            _consoleArmor.text = _hud.ArmorThreshold.ToString();

            bool hasAmmo = !string.IsNullOrEmpty(weapon.AmmoType);
            bool hasLoadedRound = _combat != null ? _combat.HasUsableRound : _hud.Loaded > 0;
            int attackApCost = _combat != null ? _combat.CurrentAttackApCost : mode.ApCost;
            RoaWeaponReadiness.Frame readiness = _combat != null
                ? _combat.WeaponReadiness
                : RoaWeaponReadiness.Evaluate(
                    hasAmmo, hasLoadedRound, _hud.ReserveAmmo, _hud.Ap, attackApCost,
                    _hud.CooldownRemainingSeconds, false, 0f);
            _consoleDamage.text = Mathf.Max(1, Mathf.RoundToInt(weapon.DmgMin * mode.DamageMul))
                + "-" + Mathf.Max(1, Mathf.RoundToInt(weapon.DmgMax * mode.DamageMul));
            _consoleMag.text = hasAmmo ? _hud.Loaded + "/" + Mathf.Max(0, _hud.MagSize) : "—";
            _consoleReserve.text = hasAmmo ? _hud.ReserveAmmo.ToString() : "—";
            _consoleAmmoType.text = RoaWeaponData.AmmoLabel(weapon.AmmoType);

            _consoleModeLabel.text = mode.Label;
            _consoleWeaponState.text = readiness.Label;
            _consoleWeaponState.color = WeaponStateColor(readiness.Kind);
            _consoleApCost.text = attackApCost + " ОД";
            _consoleAmmoMain.text = hasAmmo ? _hud.Loaded.ToString("000") : "---";
            _consoleAmmoMain.color = hasAmmo && _hud.Loaded <= 0 ? AmmoEmpty : ConsoleAccent;
            _consoleWeaponName.text = weapon.Name;

            SetFill(_conditionFill, Mathf.Clamp01(_hud.Condition));

            int activeLeds = Mathf.Clamp(Mathf.FloorToInt(_hud.Ap), 0, LedCount);
            for (int i = 0; i < LedCount; i++)
                if (_leds[i] != null) _leds[i].color = i < activeLeds ? LedOn : LedOff;

            _compactHp.text = "HP  " + _hud.Hp + "/" + Mathf.Max(1, _hud.MaxHp);
            _compactHp.color = hpRatio <= 0.25f ? HpCritical
                : hpRatio <= 0.55f ? HpWarning : HpHealthy;
            _compactHpFill.color = _compactHp.color;
            SetFill(_compactHpFill, hpRatio);
            if (_syntyCompactHealth != null) _syntyCompactHealth.value = hpRatio;
            _compactAp.text = "ОД  " + Mathf.FloorToInt(_hud.Ap) + "/" + Mathf.Max(1, _hud.MaxAp)
                + "   БРОНЯ " + _hud.ArmorThreshold;
            _compactWeapon.text = weapon.Name;
            _compactWeaponState.text = mode.Label.ToUpperInvariant() + " · " + readiness.Label
                + " · " + attackApCost + " ОД";
            _compactWeaponState.color = WeaponStateColor(readiness.Kind);
            _compactAmmo.text = hasAmmo
                ? _hud.Loaded + "/" + Mathf.Max(0, _hud.MagSize) + "  +" + _hud.ReserveAmmo
                    + "\n" + RoaWeaponData.AmmoLabel(weapon.AmmoType)
                : "БЛИЖНИЙ\nБОЙ";
            _compactAmmo.color = hasAmmo && _hud.Loaded <= 0 ? AmmoEmpty : ConsoleAccent;
        }

        private static Color WeaponStateColor(RoaWeaponReadinessKind kind)
        {
            switch (kind)
            {
                case RoaWeaponReadinessKind.Ready:
                    return LedOn;
                case RoaWeaponReadinessKind.AttackPending:
                case RoaWeaponReadinessKind.Cooldown:
                case RoaWeaponReadinessKind.ReloadPending:
                case RoaWeaponReadinessKind.Reloading:
                    return ConsoleAccent;
                case RoaWeaponReadinessKind.Empty:
                    return HpWarning;
                default:
                    return AmmoEmpty;
            }
        }

        // Landscape touch controls sit beside the map. The projection remains
        // 144 units; only its presentation contracts in the smallest safe area.
        private Image _touchMapFrame;
        private Mask _touchMapMask;
        private void RefreshMinimapLayout(bool mobile)
        {
            bool desktop = DesktopField;
            bool simple = desktop || mobile && !DetailsVisible;
            if (_mapSimple != simple || !_mapLayoutInitialized)
            {
                _mapSimple = simple;
                _mapLayoutInitialized = false;
                _playerArrow.sprite = simple ? RoaTouchSkin.Art("map-bearing") : RoaMinimapPlayerIcon.Sprite;
                _playerArrow.GetComponent<Outline>().enabled = !simple;
                _mapTitle.gameObject.SetActive(!simple);
                _mapWorldButton.gameObject.SetActive(!simple);
                _mapZoomIn.gameObject.SetActive(!simple);
                _mapZoomOut.gameObject.SetActive(!simple);
                _mapState.gameObject.SetActive(!simple);
                _mapTap.gameObject.SetActive(simple);
                _touchMapFrame.gameObject.SetActive(simple);
                _touchMapMask.enabled = simple;
                _mapFrame.GetComponent<Image>().sprite = simple ? RoaTouchSkin.Art("map-mask") : null;
                _mapPanel.GetComponent<Image>().enabled = !simple;
                _mapPanel.GetComponent<Outline>().enabled = !simple;
                foreach (Transform child in _mapFrame)
                    if (child.name.StartsWith("Compass", System.StringComparison.Ordinal)) child.gameObject.SetActive(!simple);
            }
            if (simple)
            {
                RectTransform plate = (RectTransform)_mapPanel.transform;
                float art = desktop ? DesktopUnit(_canvas) : RoaTouchSkin.CanvasUnit(_canvas);
                _touchMapFrame.raycastTarget = true;
                plate.localScale = Vector3.one * art;
                plate.anchoredPosition = new Vector2(1f - RoaTouchSkin.SideInset, RoaTouchSkin.MapBevel - RoaTouchSkin.TopInset) * art;
                plate.sizeDelta = new Vector2(214f, 193f);
                if (desktop) plate.anchoredPosition = new Vector2(-30,-27)*art + RoaHudLayout.CanvasOffset("minimap");
                RoaTouchSkin.SnapFace(plate);
                _mapFrame.anchoredPosition = new Vector2(27f, -28f);
                _mapFrame.localScale = new Vector3(160f / MinimapPixels, 138f / MinimapPixels, 1f);
                _playerArrow.rectTransform.sizeDelta = Vector2.one * 28f;
                _playerArrow.color = Color.white;
                _tierChip.SetActive(false);
                _weatherChip.SetActive(false);
                _mapLayoutInitialized = true;
                return;
            }
            _playerArrow.color = ActionAmber;
            if (mobile) ApplyPanelLayout((RectTransform)_mapPanel.transform, MapFocusScale(true, _focusMode), ResolveLayout(true).MapPosition);
            bool weather = _weatherChip.activeSelf, tier = _tierChip.activeSelf;
            bool compact = mobile && _safeRoot.rect.width * HudCssPixelsPerUnit < 720f;
            float pixelScale = HudCssPixelsPerUnit * MapFocusScale(mobile, _focusMode);
            if (_mapLayoutInitialized && _mapLayoutMobile == mobile && _mapLayoutCompact == compact
                && _mapLayoutWeather == weather && _mapLayoutTier == tier
                && Mathf.Approximately(_mapLayoutPixelScale, pixelScale)) return;
            _mapLayoutInitialized = true; _mapLayoutCompact = compact;
            _mapLayoutMobile = mobile; _mapLayoutWeather = weather; _mapLayoutTier = tier;
            _mapLayoutPixelScale = pixelScale;
            float zoomSize = mobile ? Mathf.Max(56f, Mathf.Ceil(44f / Mathf.Max(.1f, pixelScale))) : 36f;
            float controlWidth = zoomSize * 2f + 4f, mapSide = compact ? 112f : MinimapPixels;
            float controlLeft = 16f + mapSide;
            int titleFont = mobile ? Mathf.Max(14, Mathf.CeilToInt(11f / Mathf.Max(.1f, pixelScale))) : 14;
            int metadataFont = mobile ? Mathf.Max(13, Mathf.CeilToInt(10.5f / Mathf.Max(.1f, pixelScale))) : 13;
            // Noto's actual Cyrillic line height needs two full lines, not 2.4em.
            float bodyTop = mobile ? Mathf.Max(44f, Mathf.Ceil(titleFont * 3f + 8f)) : 48f;
            float controlsHeight = zoomSize * 2f + 4f;
            float modeTop = bodyTop + (compact ? mapSide : controlsHeight);
            float height = compact ? bodyTop + Mathf.Max(controlsHeight, mapSide + 20f + (weather ? 20f : 0f)) + 8f
                : Mathf.Max(bodyTop + mapSide + 8f, modeTop + 20f + (weather ? 20f : 0f));
            RectTransform panel = (RectTransform)_mapPanel.transform;
            panel.sizeDelta = mobile ? new Vector2(24f + mapSide + controlWidth, height) : new Vector2(200f, 266f);
            _mapFrame.anchoredPosition = mobile ? new Vector2(8f, -bodyTop) : new Vector2(28f, -48f);
            _mapFrame.localScale = Vector3.one * (mapSide / MinimapPixels);
            SetNavigationLabelRect(_mapTitle, mobile ? new Vector2(8f, -4f) : new Vector2(12f, -8f),
                mobile ? new Vector2(panel.rect.width - (tier ? 48f : 16f), bodyTop - 8f) : new Vector2(176f, 36f));
            _mapTitle.resizeTextMaxSize = titleFont * NavigationFontDensity;
            _mapTitle.resizeTextMinSize = (mobile ? Mathf.CeilToInt(10.5f / Mathf.Max(.1f, pixelScale)) : 12) * NavigationFontDensity;
            ((RectTransform)_tierChip.transform).anchoredPosition = mobile ? new Vector2(panel.rect.width - 36f, -12f) : new Vector2(12f, -199f);
            ((RectTransform)_tierChip.transform).sizeDelta = new Vector2(28f, mobile ? 20f : 16f);
            SetNavigationLabelRect(_tierChipText, Vector2.zero, new Vector2(28f, mobile ? 20f : 16f));
            ((RectTransform)_weatherChip.transform).anchoredPosition = mobile
                ? new Vector2(compact ? 8f : controlLeft, -modeTop - 20f) : new Vector2(tier ? 44f : 12f, -199f);
            Vector2 metadataSize = mobile ? new Vector2(compact ? mapSide : controlWidth, 20f) : new Vector2(72f, 16f);
            ((RectTransform)_weatherChip.transform).sizeDelta = metadataSize;
            SetNavigationLabelRect(_weatherChipText, Vector2.zero, metadataSize);
            _weatherChipText.fontSize = (mobile ? metadataFont : 11) * NavigationFontDensity;
            _tierChipText.fontSize = (mobile ? metadataFont : 11) * NavigationFontDensity;
            float stateX = 12f + (tier ? 32f : 0f) + (weather ? 76f : 0f);
            SetNavigationLabelRect(_mapState, mobile ? new Vector2(compact ? 8f : controlLeft, -modeTop) : new Vector2(stateX, -199f),
                mobile ? new Vector2(compact ? mapSide : controlWidth, 20f) : new Vector2(188f - stateX, 19f));
            _mapState.fontSize = metadataFont * NavigationFontDensity;
            _mapWorldButton.anchoredPosition = mobile ? new Vector2(controlLeft, -bodyTop) : new Vector2(8f, -222f);
            _mapWorldButton.sizeDelta = mobile ? new Vector2(controlWidth, zoomSize) : new Vector2(104f, 36f);
            SetNavigationLabelRect(_mapWorldLabel, Vector2.zero, _mapWorldButton.sizeDelta);
            _mapWorldLabel.fontSize = (mobile ? metadataFont : 12) * NavigationFontDensity;
            SetMinimapZoomRect(_mapZoomOut, mobile ? new Vector2(controlLeft, -bodyTop - 4f - zoomSize) : new Vector2(116f, -222f), zoomSize);
            SetMinimapZoomRect(_mapZoomIn, mobile ? new Vector2(controlLeft + zoomSize + 4f, -bodyTop - 4f - zoomSize) : new Vector2(156f, -222f), zoomSize);
            float framePixels = Mathf.Max(.1f, pixelScale * mapSide / MinimapPixels);
            _mapEmptyText.fontSize = (mobile ? Mathf.CeilToInt(11f / framePixels) : 13) * NavigationFontDensity;
            foreach (Text label in _mapFrame.GetComponentsInChildren<Text>())
                if (label.name.StartsWith("Compass", System.StringComparison.Ordinal))
                {
                    label.fontSize = (compact ? Mathf.CeilToInt(9f / framePixels) : 12) * NavigationFontDensity;
                    label.rectTransform.sizeDelta = Vector2.one * (compact ? 20f : 16f) * NavigationFontDensity;
                }
            _playerArrow.rectTransform.sizeDelta = Vector2.one * (compact ? 22f : 18f);
        }

        private static void SetNavigationLabelRect(Text label, Vector2 position, Vector2 size)
        {
            label.rectTransform.anchoredPosition = position;
            label.rectTransform.sizeDelta = size * NavigationFontDensity;
        }

        private static void SetMinimapZoomRect(Button button, Vector2 position, float size)
        {
            RectTransform rect = (RectTransform)button.transform;
            rect.anchoredPosition = position; rect.sizeDelta = new Vector2(size, size);
            SetNavigationLabelRect(button.GetComponentInChildren<Text>(), Vector2.zero, rect.sizeDelta);
        }

        private void RefreshMinimap()
        {
            if (_minimap == null || !_mapPanel.activeSelf) return;
            if (!_minimap.IsReady)
            {
                _mapImage.enabled = false;
                _mapRotor.gameObject.SetActive(false);
                _mapEmptyText.gameObject.SetActive(true);
                _mapState.text = string.Empty;
                _mapZoomIn.interactable = _mapZoomOut.interactable = false;
                _mapTitle.text = "Мини-карта";
                _cellText.text = string.Empty;
                _tierChip.SetActive(false);
                _weatherChip.SetActive(false);
                RefreshMinimapLayout(MobileHudMode);
                for (int i = 0; i < _markers.Length; i++) _markers[i].gameObject.SetActive(false);
                _playerArrow.gameObject.SetActive(false);
                return;
            }
            _mapImage.enabled = true;
            _mapRotor.gameObject.SetActive(true);
            _mapEmptyText.gameObject.SetActive(false);
            _mapImage.color = Color.white;
            int zoomStep = Mathf.Clamp(Mathf.RoundToInt(_minimap.Zoom), 1, 4);
            _mapState.text = (_minimap.HasSnapshot ? MapSnapshotLabels : MapSchemeLabels)[zoomStep - 1];
            _mapZoomIn.interactable = _minimap.Zoom < RoaMinimap.MaxZoom;
            _mapZoomOut.interactable = _minimap.Zoom > RoaMinimap.MinZoom;
            // Запечённый снимок зоны; до его загрузки — схема из данных локации.
            _mapImage.texture = _minimap.MapTexture;
            // В клетке опасных земель — её имя с номером («Меловая чаша №47»).
            // Вне клетки сервер шлёт dangerCell: null — это JValue, а не C#-null: «?.» его
            // пропускает, и индексатор по нему бросал исключение каждый кадр.
            string cellTitle = (_hud?.Socket?.Session?.Self?["dangerCell"] as Newtonsoft.Json.Linq.JObject)?["title"]?.ToString();
            string titleSource = !string.IsNullOrEmpty(cellTitle) ? cellTitle
                : (string.IsNullOrEmpty(_minimap.LocationName) ? "\u041a\u0430\u0440\u0442\u0430" : _minimap.LocationName);
            if (_cachedMapTitleSource != titleSource || _cachedMapTitleTier != _minimap.LocationTier)
            {
                _cachedMapTitleSource = titleSource; _cachedMapTitleTier = _minimap.LocationTier;
                _cachedMapTitleValue = titleSource;
            }
            if (_mapTitle.text != _cachedMapTitleValue) _mapTitle.text = _cachedMapTitleValue;
            _cellText.text = _minimap.CellLabel;
            _tierChip.SetActive((!MobileHudMode || DetailsVisible) && _minimap.LocationTier > 0);
            if (_minimap.LocationTier > 0)
            {
                _tierChipText.text = "T" + _minimap.LocationTier;
                _tierChipText.color = RoaTierData.TierColor(_minimap.LocationTier);
            }
            string weatherChip = RoaGameBootstrap.Active?.Weather?.ChipLabel;
            _weatherChip.SetActive((!MobileHudMode || DetailsVisible) && !string.IsNullOrEmpty(weatherChip));
            if (_weatherChip.activeSelf && _weatherChipText.text != weatherChip) _weatherChipText.text = weatherChip;
            RefreshMinimapLayout(MobileHudMode);
            Vector2 focus = _minimap.HasPlayer ? _minimap.PlayerMapNormalized : new Vector2(0.5f, 0.5f);
            float zoom = ApplyMinimapZoom(focus);
            Vector3 pinScale = Vector3.one / zoom;
            int count = Mathf.Min(_markers.Length, _minimap.Markers.Count);
            for (int i = 0; i < count; i++)
            {
                RoaMinimap.Marker marker = _minimap.Markers[i];
                Vector2 p = _minimap.WorldToMapNormalized(marker.Position);
                bool visible = p.x >= 0f && p.y >= 0f && p.x <= 1f && p.y <= 1f;
                Image image = _markers[i];
                if (!visible)
                {
                    if (image.gameObject.activeSelf) image.gameObject.SetActive(false);
                    continue;
                }
                image.rectTransform.anchoredPosition = new Vector2(p.x * MinimapPixels, p.y * MinimapPixels);
                image.rectTransform.localScale = pinScale;
                ApplyMarkerStyle(image, marker);
                image.rectTransform.localRotation = Quaternion.identity;
                if (_mapSimple && marker.Tracked)
                    PositionTrackedMarker(image);
                if (image.gameObject.activeSelf != image.enabled)
                    image.gameObject.SetActive(image.enabled);
                // Узел добычи — цветом своего тира.
                if (marker.Kind == RoaMinimap.MarkerKind.Resource && marker.Tier > 0)
                    image.color = RoaTierData.TierColor(marker.Tier);
            }
            for (int i = count; i < _markers.Length; i++) _markers[i].gameObject.SetActive(false);
            Vector2 player = _minimap.PlayerMapNormalized;
            bool playerVisible = _minimap.HasPlayer && player.x >= 0f && player.y >= 0f
                && player.x <= 1f && player.y <= 1f;
            _playerArrow.gameObject.SetActive(playerVisible);
            _playerArrow.rectTransform.localScale = pinScale;
            if (playerVisible)
            {
                _playerArrow.rectTransform.anchoredPosition = new Vector2(player.x * MinimapPixels, player.y * MinimapPixels);
                _playerArrow.rectTransform.localEulerAngles =
                    new Vector3(0f, 0f, RoaMinimap.PlayerIconRotation(_minimap.PlayerHeading));
            }
        }

        /// <summary>
        /// Колесо мыши над миникартой приближает её. Пока курсор над рамкой, зум
        /// камеры мира молчит (RoaCameraRig смотрит на PointerOverMinimap): иначе один
        /// поворот колеса двигал бы и карту, и камеру.
        /// </summary>
        private void UpdateMinimapZoomInput(bool active)
        {
            if (!active || _mapFrame == null || !_mapPanel.activeSelf)
            {
                PointerOverMinimap = false;
                return;
            }
            PointerOverMinimap = RectTransformUtility.RectangleContainsScreenPoint(
                _mapFrame, Input.mousePosition, null);
            if (!PointerOverMinimap) return;
            float scroll = Input.mouseScrollDelta.y;
            if (Mathf.Abs(scroll) > 0.01f) _minimap.ZoomBy(scroll > 0f ? 1 : -1);
        }

        /// <summary>
        /// Приближение окна миникарты. Слой карты растёт вместе с зумом и удерживает
        /// игрока в центре даже у края локации. Значок и маркеры гасят масштаб — иначе
        /// на четырёхкратном приближении они расплылись бы кляксами.
        /// </summary>
        private float ApplyMinimapZoom(Vector2 focus)
        {
            float zoom = _minimap != null ? Mathf.Max(1f, _minimap.Zoom) : 1f;
            if (_mapRotor == null) return zoom;
            if (_mapSimple) zoom = Mathf.Clamp(zoom * 2.25f, 1f, RoaMinimap.MaxZoom);
            RoaMinimap.Viewport(zoom, focus, MinimapPixels, false, out float scale, out Vector2 offset);
            _mapRotor.localScale = Vector3.one * scale;
            _mapRotor.anchoredPosition = offset;
            return zoom;
        }

        private void UseHudSlot(int slot)
        {
            _quickbar?.TriggerSlot(slot);
            if (MobileHudMode) _mobileCanvas?.CloseExtraActions();
        }

        private void OpenFieldMap()
        {
            if (DesktopField) RoaGameBootstrap.Active?.MapWindow?.Toggle();
            else _mobile?.TriggerMap();
        }

        private void RefreshQuickbar()
        {
            if (_quickbar == null || !_quickPanel.activeSelf) return;
            if (_apocalypseActionBar != null)
            {
                RefreshApocalypseActionBar();
                return;
            }
            for (int i = 0; i < _slotButtons.Length; i++)
            {
                string item = i < _quickbar.Slots.Count ? _quickbar.Slots[i] : string.Empty;
                _slotTexts[i].text = _quickbar.SlotLabel(i, item);
                Image image = _slotButtons[i].targetGraphic as Image;
                if (image == null) continue;
                Transform selection = _slotButtons[i].transform.Find("Item/Selected");
                if (selection != null)
                {
                    selection.gameObject.SetActive(_quickbar.IsSlotActive(i));
                    image.color = !string.IsNullOrEmpty(item) && !_quickbar.IsSlotAvailable(i)
                        ? new Color(0.55f, 0.55f, 0.55f, 0.82f) : Color.white;
                }
                else if (_quickbar.IsSlotActive(i))
                    image.color = new Color(0.24f, 0.47f, 0.20f, 0.98f);
                else if (!string.IsNullOrEmpty(item) && !_quickbar.IsSlotAvailable(i))
                    image.color = new Color(0.18f, 0.18f, 0.17f, 0.82f);
                else image.color = new Color(0.10f, 0.10f, 0.08f, 0.96f);
            }
            _quickStatus.text = _quickbar.CanvasStatus;
        }

        private void RefreshLog()
        {
            if (_combat == null || !_logPanel.activeSelf) return;
            int start = Mathf.Max(0, _combat.LogLines.Count - 3);
            var text = new StringBuilder();
            for (int i = start; i < _combat.LogLines.Count; i++)
            {
                if (text.Length > 0) text.Append('\n');
                text.Append(_combat.LogLines[i]);
            }
            _logText.text = text.ToString();
        }

        private void PositionTrackedMarker(Image image)
        {
            image.color = Color.white;
            image.sprite = RoaTouchSkin.Art("map-objective");
            RectTransform pin = image.rectTransform;
            pin.sizeDelta = Vector2.one * 39f;
            pin.rotation = _mapFrame.rotation;
            Rect frame = _mapFrame.rect;
            Vector2 delta = (Vector2)_mapFrame.InverseTransformPoint(pin.position) - frame.center;
            // Keep the diamond inside the bevel. An offscreen destination retains
            // its bearing, including at the four diagonal corners.
            Vector2 reach = frame.size * .5f - Vector2.one * 23f;
            float overflow = Mathf.Max(Mathf.Abs(delta.x) / reach.x, Mathf.Abs(delta.y) / reach.y);
            overflow = Mathf.Max(overflow, (Mathf.Abs(delta.x) + Mathf.Abs(delta.y)) / (reach.x + reach.y - 8f));
            if (overflow > 1f)
                pin.position = _mapFrame.TransformPoint(frame.center + delta / overflow);
        }

        private static void ApplyMarkerStyle(Image image, RoaMinimap.Marker marker)
        {
            float size;
            bool portrait = marker.Kind == RoaMinimap.MarkerKind.Lair
                || marker.Kind == RoaMinimap.MarkerKind.Outpost
                || marker.Kind == RoaMinimap.MarkerKind.Caravan
                || marker.Kind == RoaMinimap.MarkerKind.Patrol
                || marker.Kind == RoaMinimap.MarkerKind.RaiderBase;
            portrait = portrait || marker.Kind == RoaMinimap.MarkerKind.AnomalyCluster;
            portrait = portrait || marker.Kind == RoaMinimap.MarkerKind.Death;
            image.sprite = marker.Kind == RoaMinimap.MarkerKind.Lair
                ? RoaLairIconCatalog.Sprite(marker.SpeciesId)
                : marker.Kind == RoaMinimap.MarkerKind.Outpost ? RoaWorldSiteIconCatalog.Sprite("outpost", marker.FactionId)
                : marker.Kind == RoaMinimap.MarkerKind.Caravan ? RoaWorldSiteIconCatalog.Sprite("caravan")
                : marker.Kind == RoaMinimap.MarkerKind.Patrol ? RoaWorldSiteIconCatalog.Sprite("patrol", marker.FactionId)
                : marker.Kind == RoaMinimap.MarkerKind.RaiderBase ? RoaWorldSiteIconCatalog.Sprite("raiderBase", marker.FactionId)
                : marker.Kind == RoaMinimap.MarkerKind.AnomalyCluster ? RoaWorldSiteIconCatalog.Sprite("anomalyCluster")
                : marker.Kind == RoaMinimap.MarkerKind.Death ? RoaDeathMapMarker.Sprite : null;
            image.enabled = !portrait || image.sprite != null;
            image.preserveAspect = image.sprite != null;
            switch (marker.Kind)
            {
                case RoaMinimap.MarkerKind.Enemy:
                    image.color = new Color(0.88f, 0.31f, 0.22f); size = 5f; break;
                case RoaMinimap.MarkerKind.FriendlyNpc:
                    image.color = new Color(0.46f, 0.75f, 0.62f); size = 5f; break;
                case RoaMinimap.MarkerKind.ServiceNpc:
                    image.color = new Color(0.95f, 0.75f, 0.30f); size = 6f; break;
                case RoaMinimap.MarkerKind.RemotePlayer:
                    image.color = new Color(0.44f, 0.67f, 0.90f); size = 6f; break;
                case RoaMinimap.MarkerKind.GroundItem:
                    image.color = new Color(0.90f, 0.84f, 0.50f); size = 4f; break;
                case RoaMinimap.MarkerKind.Container:
                    image.color = new Color(0.90f, 0.71f, 0.35f); size = 5f; break;
                case RoaMinimap.MarkerKind.Objective:
                    image.color = new Color(0.95f, 0.78f, 0.25f); size = 7f; break;
                case RoaMinimap.MarkerKind.Extraction:
                    image.color = new Color(0.42f, 0.82f, 0.40f); size = 8f; break;
                case RoaMinimap.MarkerKind.Lair:
                    image.color = Color.white; size = 23f; break;
                case RoaMinimap.MarkerKind.HuntingGround:
                    image.color = new Color(0.79f, 0.47f, 0.78f); size = 9f; break;
                case RoaMinimap.MarkerKind.Outpost:
                    image.color = Color.white; size = 23f; break;
                case RoaMinimap.MarkerKind.Caravan:
                    image.color = Color.white; size = 23f; break;
                case RoaMinimap.MarkerKind.Patrol:
                    image.color = Color.white; size = 23f; break;
                case RoaMinimap.MarkerKind.RaiderBase:
                    image.color = Color.white; size = 23f; break;
                case RoaMinimap.MarkerKind.AnomalyCluster:
                    image.color = Color.white; size = 23f; break;
                case RoaMinimap.MarkerKind.Death:
                    image.color = Color.white; size = 20f; break;
                default:
                    image.color = new Color(0.78f, 0.62f, 0.30f); size = 4f; break;
            }
            image.rectTransform.sizeDelta = new Vector2(size, size);
        }

        private static void SetFill(Image image, float value)
        {
            RectTransform rect = image.rectTransform;
            rect.anchorMax = new Vector2(Mathf.Clamp01(value), 1f);
        }

        private static Sprite _matteHudSurface;

        private static void ApplyMatteSurface(Image image, Color color)
        {
            if (_matteHudSurface == null)
            {
                const int size = 16;
                var texture = new Texture2D(size, size, TextureFormat.RGBA32, false);
                texture.name = "HUD matte corner";
                texture.hideFlags = HideFlags.HideAndDontSave;
                texture.wrapMode = TextureWrapMode.Clamp;
                texture.filterMode = FilterMode.Bilinear;
                for (int y = 0; y < size; y++) for (int x = 0; x < size; x++)
                {
                    float dx = Mathf.Max(3.5f - x, x - 11.5f, 0f);
                    float dy = Mathf.Max(3.5f - y, y - 11.5f, 0f);
                    float alpha = Mathf.Clamp01(4.5f - Mathf.Sqrt(dx * dx + dy * dy));
                    texture.SetPixel(x, y, new Color(1f, 1f, 1f, alpha));
                }
                texture.Apply(false, true);
                _matteHudSurface = Sprite.Create(texture, new Rect(0f, 0f, size, size),
                    new Vector2(.5f, .5f), 100f, 0, SpriteMeshType.FullRect, new Vector4(4f, 4f, 4f, 4f));
                _matteHudSurface.name = "HUD matte surface";
                _matteHudSurface.hideFlags = HideFlags.HideAndDontSave;
            }
            image.sprite = _matteHudSurface;
            image.type = Image.Type.Sliced;
            image.color = color;
        }

        private static RectTransform PanelRect(string name, Transform parent, Vector2 anchor,
                                               Vector2 pivot, Vector2 position, Vector2 size)
        {
            RectTransform rect = Rect(name, parent, anchor, anchor, pivot, position, size);
            Image image = rect.gameObject.AddComponent<Image>();
            ApplyMatteSurface(image, Panel);
            image.raycastTarget = false;
            Outline outline = rect.gameObject.AddComponent<Outline>();
            outline.effectColor = Border;
            outline.effectDistance = new Vector2(1f, -1f);
            return rect;
        }

        private static Image Bar(string name, Transform parent, Vector2 position, Vector2 size, Color color)
        {
            RectTransform back = Rect(name + "Back", parent, new Vector2(0f, 1f), new Vector2(0f, 1f),
                                      new Vector2(0f, 1f), position, size);
            Image background = back.gameObject.AddComponent<Image>();
            background.color = new Color(0.04f, 0.04f, 0.035f, 0.96f);
            background.raycastTarget = false;
            RectTransform fillRect = Rect(name + "Fill", back, Vector2.zero, Vector2.one,
                                          new Vector2(0f, 0.5f), Vector2.zero, Vector2.zero);
            fillRect.offsetMin = new Vector2(1f, 1f);
            fillRect.offsetMax = new Vector2(-1f, -1f);
            Image fill = fillRect.gameObject.AddComponent<Image>();
            fill.color = color;
            fill.raycastTarget = false;
            return fill;
        }

        private static RawImage Raw(string name, Transform parent, Vector2 anchorMin, Vector2 anchorMax,
                                    Vector2 offsetMin, Vector2 offsetMax)
        {
            RectTransform rect = Rect(name, parent, anchorMin, anchorMax, new Vector2(0.5f, 0.5f),
                                      Vector2.zero, Vector2.zero);
            rect.offsetMin = offsetMin;
            rect.offsetMax = offsetMax;
            return rect.gameObject.AddComponent<RawImage>();
        }

        // Unity rasterizes legacy Text at the Canvas scale before the map panel's transform.
        // Keep enough font atlas samples for small Cyrillic strokes on landscape phones.
        private const int NavigationFontDensity = 3;

        private static Text NavigationLabel(string name, Transform parent, Vector2 position, Vector2 size,
            int fontSize, TextAnchor alignment, Color color, FontStyle style = FontStyle.Normal)
        {
            Text label = Label(name, parent, position, size * NavigationFontDensity,
                fontSize * NavigationFontDensity, alignment, color, style);
            label.rectTransform.localScale = Vector3.one / NavigationFontDensity;
            label.GetComponent<Shadow>().enabled = false;
            label.verticalOverflow = VerticalWrapMode.Overflow;
            return label;
        }

        private static Text Label(string name, Transform parent, Vector2 position, Vector2 size,
                                  int fontSize, TextAnchor alignment, Color color,
                                  FontStyle style = FontStyle.Normal)
        {
            RectTransform rect = Rect(name, parent, new Vector2(0f, 1f), new Vector2(0f, 1f),
                                      new Vector2(0f, 1f), position, size);
            Text label = rect.gameObject.AddComponent<Text>();
            label.font = RoaUiFont.Default;
            label.fontSize = fontSize;
            label.alignment = alignment;
            label.color = color;
            label.fontStyle = style;
            label.raycastTarget = false;
            label.supportRichText = false;
            Shadow shadow = rect.gameObject.AddComponent<Shadow>();
            shadow.effectColor = new Color(0f, 0f, 0f, 0.62f);
            shadow.effectDistance = new Vector2(1f, -1f);
            shadow.useGraphicAlpha = true;
            return label;
        }

        private static RectTransform Rect(string name, Transform parent, Vector2 anchorMin, Vector2 anchorMax,
                                          Vector2 pivot, Vector2 position, Vector2 size)
        {
            GameObject child = new GameObject(name, typeof(RectTransform));
            RectTransform rect = child.GetComponent<RectTransform>();
            rect.SetParent(parent, false);
            rect.anchorMin = anchorMin;
            rect.anchorMax = anchorMax;
            rect.pivot = pivot;
            rect.anchoredPosition = position;
            rect.sizeDelta = size;
            return rect;
        }

        private static void Stretch(RectTransform rect, Vector2 inset)
        {
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.pivot = new Vector2(0.5f, 0.5f);
            rect.offsetMin = inset;
            rect.offsetMax = -inset;
        }

        /// <summary>
        /// Слой карты, развёрнутый под камеру. Камера смотрит на мир под 45°, поэтому
        /// квадратная локация видна ромбом; карта, повёрнутая туда же, читается как то,
        /// что на экране: шаг вперёд на экране — шаг вверх по карте. Масштаб 1/√2 —
        /// чтобы повёрнутый квадрат целиком вписался в окно карты.
        /// </summary>
        private static RectTransform MinimapRotor(RectTransform frame)
        {
            RectTransform rotor = Rect("Rotor", frame, Vector2.zero, Vector2.one,
                                       new Vector2(0.5f, 0.5f), Vector2.zero, Vector2.zero);
            rotor.localRotation = Quaternion.Euler(0f, 0f, RoaMinimap.CameraAlignDeg);
            rotor.localScale = Vector3.one * RoaMinimap.CameraAlignScale;
            return rotor;
        }

        /// <summary>Стороны света по углам окна: карта повёрнута, а буквы стоят прямо.</summary>
        private static void BuildCompass(RectTransform frame)
        {
            var sides = new (string Name, Vector2 Anchor, Vector2 Offset)[]
            {
                ("N", new Vector2(0f, 1f), new Vector2(9f, -9f)),
                ("E", new Vector2(1f, 1f), new Vector2(-9f, -9f)),
                ("S", new Vector2(1f, 0f), new Vector2(-9f, 9f)),
                ("W", new Vector2(0f, 0f), new Vector2(9f, 9f))
            };
            foreach ((string name, Vector2 anchor, Vector2 offset) in sides)
            {
                Text label = NavigationLabel("Compass" + name, frame, offset, new Vector2(16f, 16f), 12,
                                   TextAnchor.MiddleCenter, RoaUiPalette.InkPrimary);
                RectTransform rect = label.rectTransform;
                rect.anchorMin = rect.anchorMax = anchor;
                rect.pivot = new Vector2(0.5f, 0.5f);
                rect.anchoredPosition = offset;
                label.text = name;
                label.raycastTarget = false;
            }
        }

    }
}
