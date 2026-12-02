using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace RealmOfAshes.Game
{
    /// <summary>
    /// Adaptive landscape uGUI for touch play. Gameplay authority remains in
    /// RoaMobileControls; this component owns presentation, safe-area layout and
    /// pointer states so the active mobile HUD no longer depends on IMGUI.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class RoaMobileControlsCanvas : MonoBehaviour
    {
        public struct Presentation
        {
            public bool Visible;
            public bool InputSuppressed;
            public bool PanelOpen;
            public bool InventoryOpen;
            public bool TargetSelected;
            public bool Crouching;
            public bool PingAvailable;
            public bool BoltAiming;
            /// <summary>В слоте «Транспорт» что-то надето: кнопка «ЕХАТЬ» имеет смысл.</summary>
            public bool VehicleAvailable;
            public bool Mounted;
            public string FireMode;
            public int Loaded;
            public int MagazineSize;
            public int ReserveAmmo;
            public bool JoystickActive;
            public Vector2 JoystickBase;
            public Vector2 JoystickPoint;
            public float JoystickRadius;
        }

        public struct Layout
        {
            public Rect SafeArea;
            public Rect Inventory;
            public Rect Map;
            public Rect Pipboy;
            public Rect Menu;
            public Rect Settings;
            public Rect Extra;
            public Rect Fire;
            public Rect Interact;
            public Rect Target;
            public Rect Crouch;
            public Rect Reload;
            public Rect Mode;
            public Rect Player;
            public Rect Bolt;
            public Rect Vehicle;

            public Rect Action(int index)
            {
                switch (index)
                {
                    case 1: return Interact;
                    case 2: return Target;
                    case 3: return Crouch;
                    case 4: return Reload;
                    case 5: return Mode;
                    case 6: return Player;
                    case 7: return Bolt;
                    case 8: return Vehicle;
                    default: return default;
                }
            }
        }

        private sealed class ButtonView
        {
            public string Id;
            public RectTransform Rect;
            public Rect ScreenRect;
            public RawImage Back;
            public string Skin;
            public RawImage Icon;
            public Image SyntyIcon;
            public Text Label;
            public int BaseFontSize;
            public RoaMobileControlPress Press;
        }

        // Мельче 11 пикселей экрана вложенный Noto Sans (Hinted Raster) теряет форму
        // букв: «ДЕЙСТВИЕ» читается как «дейСтвие». Размер глифа округляется до целых
        // пикселей, поэтому порог подгонки подписи — 10,5 пикселя.
        public const float MinLabelPixels = 10.5f;

        private static readonly Color Ink = RoaUiPalette.InkPrimary;
        private static readonly Color Normal = new Color32(27, 35, 36, 222);
        private static readonly Color Selected = new Color32(50, 73, 68, 230);
        private static readonly Color Fire = new Color32(235, 170, 68, 250);
        private static Image _syntyIconTemplate;
        private static RoaHudCanvas _navigationHud;
        private static RectTransform _quickbar;
        private static readonly Vector3[] NavigationStatusCorners = new Vector3[4];

        public RoaMobileControls Controls;
        public RoaBoltThrower BoltThrower;
        public RoaVehicleController Vehicles;

        /// <summary>Touch actions, including both expandable groups.</summary>
        public const int TotalButtons = 16 + RoaQuickbar.SlotCount;
        public RoaQuickbar Quickbar;
        private readonly ButtonView[] _pocketSlots = new ButtonView[RoaQuickbar.SlotCount];
        private readonly string[] _pocketItems = new string[RoaQuickbar.SlotCount];
        private readonly int[] _pocketQuantities = new int[RoaQuickbar.SlotCount];
        private bool _pocketsOpen;
        private static readonly string[] ExtraActionIds =
        {
            "Target", "Crouch", "Mode", "Bolt"
        };
        private static readonly string[] NavigationIds =
            { "Inventory", "Map", "Pipboy", "Player", "Vehicle", "Settings" };
        private bool _navigationOpen;
        private RoaTouchHudGlyph _menuGlyph;
        public bool NavigationOpen => _navigationOpen && Visible && GameplayButtonsVisible;
        public static RoaMobileControlsCanvas Active { get; private set; }
        private bool _extraActionsOpen;
        private string _fireCaption;
        private string _fireText;
        private int _fireLoaded = -1;
        private int _fireMagazine = -1;
        private int _fireReserve = -1;
        public bool ExtraActionsOpen => _extraActionsOpen && Visible && GameplayButtonsVisible;

        public void CloseExtraActions()
        {
            _pocketsOpen = false;
            _extraActionsOpen = false;
            _navigationOpen = false;
            foreach (string id in NavigationIds) SetVisible(id, false);
            foreach (string id in ExtraActionIds) SetVisible(id, false);
        }

        private void ToggleExtraActions()
        {
            if (BoltThrower != null && BoltThrower.IsAiming)
            {
                BoltThrower.CancelAim();
                CloseExtraActions();
                return;
            }
            if (!Visible || !GameplayButtonsVisible) return;
            if (_extraActionsOpen) CloseExtraActions();
            else
            {
                RoaChatCanvas.Active?.CloseForTouchCommands();
                Controls?.SetFireHeld(false);
                _navigationOpen = false;
                _pocketsOpen = false;
                _extraActionsOpen = true;
            }
        }

        private string FireButtonText(Presentation state)
        {
            string caption = Controls != null ? Controls.FireLabel : "ОГОНЬ";
            int magazine = caption == "ЛЕЧИТЬ" ? 0 : state.MagazineSize;
            if (_fireCaption != caption || _fireLoaded != state.Loaded || _fireMagazine != magazine || _fireReserve != state.ReserveAmmo)
            {
                _fireCaption = caption;
                _fireLoaded = state.Loaded;
                _fireMagazine = magazine;
                _fireReserve = state.ReserveAmmo;
                _fireText = magazine > 0 ? state.Loaded + "/" + state.ReserveAmmo : caption;
            }
            return _fireText;
        }

        public bool ContainsVisibleControl(Vector2 screenPoint)
        {
            if (!Visible) return false;
            foreach (ButtonView view in _buttons.Values)
                if (view.Rect.gameObject.activeInHierarchy && TryGetButtonScreenRect(view.Id, out Rect rect)
                    && rect.Contains(screenPoint)) return true;
            return false;
        }

        private Canvas _canvas;
        private CanvasScaler _scaler;
        private GraphicRaycaster _raycaster;
        private RectTransform _layer;
        private RectTransform _joystickOuter;
        private RectTransform _joystickKnob;
        private RawImage _joystickOuterImage;
        private RawImage _joystickKnobImage;
        private Texture2D _disc, _fireDisc;
        private readonly Dictionary<string, ButtonView> _buttons =
            new Dictionary<string, ButtonView>(StringComparer.Ordinal);
        private Layout _layout;
        private int _layoutWidth;
        private int _layoutHeight;
        private Rect _layoutSafe;
        private float _layoutScale;
        private readonly Vector3[] _occupiedCorners = new Vector3[4];
        private bool _visible;
        private bool _gameplayButtonsVisible;

        public bool CanvasReady { get { return _canvas != null && _layer != null; } }
        public bool Visible { get { return _visible && _canvas != null && _canvas.enabled; } }
        public bool GameplayButtonsVisible { get { return _gameplayButtonsVisible; } }
        public bool JoystickVisible
        {
            get { return _joystickOuter != null && _joystickOuter.gameObject.activeSelf; }
        }
        public int ButtonCount { get { return _buttons.Count; } }
        public int ActiveButtonCount
        {
            get
            {
                int count = 0;
                foreach (ButtonView view in _buttons.Values)
                    if (view.Rect.gameObject.activeSelf) count++;
                return count;
            }
        }
        public bool InputReady
        {
            get
            {
                if (_raycaster == null || _buttons.Count != TotalButtons) return false;
                foreach (ButtonView view in _buttons.Values)
                {
                    if (!view.Back.raycastTarget || view.Icon.raycastTarget
                        || view.Label.raycastTarget || view.Press == null) return false;
                }
                return _joystickOuterImage != null && !_joystickOuterImage.raycastTarget
                    && _joystickKnobImage != null && !_joystickKnobImage.raycastTarget;
            }
        }

        private void Awake()
        {
            Active = this;
            EnsureCanvas();
        }

        private void OnDisable()
        {
            Controls?.SetFireHeld(false);
            Hide();
        }

        private void OnDestroy()
        {
            if (Active == this) Active = null;
            foreach (Texture2D tex in new[] { _disc, _fireDisc })
            {
                if (tex == null) continue;
                if (Application.isPlaying) Destroy(tex);
                else DestroyImmediate(tex);
            }
        }

        private void LateUpdate()
        {
            PresentFromControls();
        }

        public void Configure(RoaMobileControls controls, RoaBoltThrower boltThrower = null,
                              RoaVehicleController vehicles = null)
        {
            Controls = controls;
            BoltThrower = boltThrower;
            Vehicles = vehicles;
            EnsureCanvas();
            PresentFromControls();
        }

        public void RefreshNow()
        {
            PresentFromControls();
        }

        public void PresentNow(Presentation state, int width, int height, Rect safeArea)
        {
            EnsureCanvas();
            width = Mathf.Max(1, width);
            height = Mathf.Max(1, height);
            Layout next = CalculateLayout(width, height, safeArea, RoaUiViewport.PixelsPerCssPixel(_canvas));
            float scale = CanvasScale(width, height);
            if (_layoutWidth != width || _layoutHeight != height || _layoutSafe != safeArea
                || _layout.Inventory != next.Inventory || _layout.Bolt != next.Bolt
                || _layout.Menu != next.Menu || _layout.Extra != next.Extra
                || !Mathf.Approximately(_layoutScale, scale))
                ApplyLayout(width, height, safeArea, next);

            _visible = state.Visible;
            _canvas.enabled = state.Visible;
            _layer.gameObject.SetActive(state.Visible);
            if (!state.Visible)
            {
                Controls?.SetFireHeld(false);
                CloseExtraActions();
                return;
            }

            bool leftActions = !state.InputSuppressed;
            SetVisible("Menu", true);

            bool closeMenu = state.InputSuppressed || _navigationOpen;
            _menuGlyph.gameObject.SetActive(false);
            _buttons["Menu"].Icon.enabled = !closeMenu;
            _buttons["Menu"].Label.enabled = closeMenu;
            SetSelected("Menu", closeMenu, false);
            SetLabel("Menu", closeMenu ? "×" : "МЕНЮ");
            SetSelected("Inventory", state.InventoryOpen, false);

            _gameplayButtonsVisible = leftActions && !state.PanelOpen;
            if (!_gameplayButtonsVisible) CloseExtraActions();
            bool extra = _gameplayButtonsVisible && _extraActionsOpen;
            RefreshPockets(_gameplayButtonsVisible && !extra && !NavigationOpen
                && !state.BoltAiming && !RoaHudLayout.Editing && Quickbar != null && Quickbar.InputEnabled);
            SetVisible("Fire", _gameplayButtonsVisible && !state.BoltAiming);
            SetVisible("Interact", _gameplayButtonsVisible);
            SetVisible("Extra", _gameplayButtonsVisible);
            SetVisible("Reload", _gameplayButtonsVisible && !state.BoltAiming);
            foreach (string id in ExtraActionIds) SetVisible(id, extra);
            foreach (string id in NavigationIds) SetVisible(id, NavigationOpen);
            SetVisible("Vehicle", NavigationOpen && (state.VehicleAvailable || state.Mounted));
            _buttons["Extra"].Icon.enabled = !extra && !state.BoltAiming;
            _buttons["Extra"].Label.enabled = extra || state.BoltAiming;
            SetSelected("Extra", extra || state.BoltAiming, false);
            SetLabel("Extra", state.BoltAiming || extra ? "×" : "•••");
            SetSelected("Vehicle", state.Mounted, false);
            SetLabel("Vehicle", state.Mounted ? "ВЫЙТИ" : "ЕХАТЬ");
            SetSelected("Target", state.TargetSelected, false);
            // Галки U+2713 нет во вложенном Noto Sans, а в WebGL нет системных
            // шрифтов, которые бы её подставили; точка U+2022 в шрифте есть.
            SetLabel("Target", state.TargetSelected ? "ЦЕЛЬ •" : "ЦЕЛЬ");
            SetLabel("Fire", FireButtonText(state));
            SetSelected("Crouch", state.Crouching, false);
            SetLabel("Crouch", state.Crouching ? "ВСТАТЬ" : "ПРИСЕСТЬ");
            SetLabel("Mode", FireModeLabel(state.FireMode));
            SetSelected("Player", state.PingAvailable, false);
            SetLabel("Player", state.PingAvailable ? "МЕТКА" : "ИГРОК");
            SetSelected("Bolt", state.BoltAiming, false);
            SetLabel("Bolt", state.BoltAiming ? "ОТМЕНА" : "БОЛТ");

            bool joystickVisible = _gameplayButtonsVisible;
            _joystickOuter.gameObject.SetActive(joystickVisible);
            _joystickKnob.gameObject.SetActive(joystickVisible);
            if (joystickVisible)
            {
                float unit = RoaUiViewport.PixelsPerCssPixel(_canvas);
                float art = unit * RoaTouchSkin.Factor(_layout.SafeArea.height / unit);
                float radius = 111f * art;
                Vector2 idle = _layout.SafeArea.min + new Vector2((RoaTouchSkin.SideInset + 113.5f) * art, radius + 6f * unit);
                ApplyJoystick(state.JoystickActive ? state.JoystickBase : idle,
                    state.JoystickActive ? state.JoystickPoint : idle,
                    state.JoystickActive ? state.JoystickRadius : radius, width, height, state.JoystickActive);
            }
            if (!_gameplayButtonsVisible) Controls?.SetFireHeld(false);
        }

        public bool TryGetButtonScreenRect(string id, out Rect rect)
        {
            if (_buttons.TryGetValue(id, out ButtonView view))
            {
                rect = view.ScreenRect;
                return rect.width > 0f && rect.height > 0f;
            }
            rect = default;
            return false;
        }

        /// <summary>Appends only visible controls in top-left screen coordinates.</summary>
        public void CollectOccupiedScreenRects(List<Rect> output)
        {
            if (output == null) throw new ArgumentNullException(nameof(output));
            if (!Visible || !_canvas.isActiveAndEnabled || !_layer.gameObject.activeInHierarchy) return;
            foreach (ButtonView view in _buttons.Values)
                if (view.Back.isActiveAndEnabled && (view.Skin != null || view.Back.color.a > 0f))
                    AppendOccupiedRect(view.Rect, output);
            if (_joystickOuterImage != null && _joystickOuterImage.isActiveAndEnabled)
                AppendOccupiedRect(_joystickOuter, output);
            if (_joystickKnobImage != null && _joystickKnobImage.isActiveAndEnabled)
                AppendOccupiedRect(_joystickKnob, output);
        }

        private void AppendOccupiedRect(RectTransform rect, List<Rect> output)
        {
            if (rect == null || !rect.gameObject.activeInHierarchy) return;
            CanvasGroup group = rect.GetComponent<CanvasGroup>();
            if (group != null && group.alpha <= 0f) return;
            rect.GetWorldCorners(_occupiedCorners);
            Camera camera = _canvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : _canvas.worldCamera;
            Vector2 min = new Vector2(float.PositiveInfinity, float.PositiveInfinity);
            Vector2 max = new Vector2(float.NegativeInfinity, float.NegativeInfinity);
            foreach (Vector3 corner in _occupiedCorners)
            {
                Vector2 point = RectTransformUtility.WorldToScreenPoint(camera, corner);
                min = Vector2.Min(min, point); max = Vector2.Max(max, point);
            }
            if (max.x > min.x && max.y > min.y)
                output.Add(new Rect(min.x, Screen.height - max.y, max.x - min.x, max.y - min.y));
        }

        public string ButtonLabel(string id)
        {
            return _buttons.TryGetValue(id, out ButtonView view) ? view.Label.text : string.Empty;
        }

        public bool ButtonHasIcon(string id)
        {
            return _buttons.TryGetValue(id, out ButtonView view) &&
                (view.Icon.enabled || view.SyntyIcon != null && view.SyntyIcon.enabled);
        }

        public bool ButtonUsesSyntyPrefab(string id)
        {
            return _buttons.TryGetValue(id, out ButtonView view) && view.SyntyIcon != null;
        }

        public bool SimulatePressForProbe(string id, bool pressed)
        {
            if (!_buttons.TryGetValue(id, out ButtonView view) || !view.Rect.gameObject.activeInHierarchy) return false;
            view.Press.SimulatePress(pressed);
            return true;
        }

        public bool SimulateClickForProbe(string id)
        {
            if (!_buttons.TryGetValue(id, out ButtonView view) || !view.Rect.gameObject.activeInHierarchy) return false;
            view.Press.SimulateClick();
            return true;
        }

        // Callers, hit tests and touch input use framebuffer coordinates. Lay out
        // controls in CSS pixels so a high-density canvas retains the same finger targets.
        public static Layout CalculateLayout(int width, int height, Rect safeArea)
        {
            return CalculateLayout(width, height, safeArea, RoaUiViewport.PixelsPerCssPixel());
        }

        private static Layout CalculateLayout(int width, int height, Rect safeArea, float ratio)
        {
            float cssWidth = Mathf.Max(1, width) / ratio;
            float cssHeight = Mathf.Max(1, height) / ratio;
            Rect viewport = new Rect(0f, 0f, cssWidth, cssHeight);
            safeArea = Intersect(RoaUiViewport.ScaleRect(safeArea, 1f / ratio), viewport);
            if (safeArea.width <= 0f || safeArea.height <= 0f) safeArea = viewport;

            Rect ScreenRect(Rect cssRect) => RoaUiViewport.ScaleRect(cssRect, ratio);
            float factor = RoaTouchSkin.Factor(safeArea.height);
            const float gap = 6f;
            float inset = RoaTouchSkin.SideInset * factor;
            Rect Corner(float xFromRight, float yFromBottom, float size)
            {
                float hit = Mathf.Max(44f, size * factor);
                return new Rect(safeArea.xMax - xFromRight * factor - hit / 2,
                    safeArea.yMin + yFromBottom * factor - hit / 2, hit, hit);
            }
            const float fireColumn = 117.5f;
            Rect fire = Corner(fireColumn, 0, 186);
            fire.y = safeArea.yMin + gap;
            Rect interact = Corner(279, 0, 96);
            interact.y = fire.y;
            Rect extra = Corner(388, 0, 94);
            extra.y = fire.y;
            extra.x = Mathf.Min(extra.x, interact.xMin - extra.width - 2f);
            Rect reload = Corner(fireColumn, 0, 103);
            reload.y = fire.yMax + gap;
            float menuSize = Mathf.Max(44f, 66f * factor);
            Rect menu = new Rect(safeArea.xMin + 339f * factor - menuSize / 2f,
                safeArea.yMax - (RoaTouchSkin.TopInset + 32.5f) * factor - menuSize / 2f, menuSize, menuSize);
            Rect Command(int index) => ScreenRect(new Rect(reload.xMin - gap - (2 - index % 2) * 72f
                - (1 - index % 2) * gap, fire.yMax + gap + index / 2 * (44f + gap), 72f, 44f));
            Rect Navigation(int index) => ScreenRect(new Rect(safeArea.xMin + inset + index % 2 * 88f,
                menu.yMin - gap - 44f - index / 2 * (44f + gap), 82f, 44f));
            return new Layout
            {
                SafeArea = ScreenRect(safeArea), Menu = ScreenRect(menu), Extra = ScreenRect(extra),
                Fire = ScreenRect(fire), Interact = ScreenRect(interact), Reload = ScreenRect(reload),
                Target = Command(0), Crouch = Command(1), Mode = Command(2), Bolt = Command(3),
                Inventory = Navigation(0), Pipboy = Navigation(1), Map = Navigation(2),
                Player = Navigation(3), Vehicle = Navigation(4), Settings = Navigation(5)
            };
        }

        private static bool TryHudScreenRect(string name, ref RectTransform panel,
            float width, float height, out Rect result)
        {
            result = default;
            RoaHudCanvas hud = RoaGameBootstrap.Active?.HudCanvas;
            if (hud == null) return false;
            if (_navigationHud != hud)
            {
                _navigationHud = hud;
                _quickbar = null;
            }
            if (panel == null)
            {
                foreach (RectTransform rect in hud.GetComponentsInChildren<RectTransform>(true))
                    if (rect.name == name) { panel = rect; break; }
            }
            if (panel == null || !panel.gameObject.activeInHierarchy) return false;
            Canvas canvas = panel.GetComponentInParent<Canvas>()?.rootCanvas;
            if (canvas == null || !canvas.isActiveAndEnabled) return false;
            Camera camera = canvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : canvas.worldCamera;
            // WorldToScreenPoint already returns projected pixels. A nested
            // panel Canvas has panel-sized geometry, not a viewport; scaling
            // by that geometry would put the controls back over their HUD.
            Rect viewport = camera != null ? camera.pixelRect : new Rect(0f, 0f, Screen.width, Screen.height);
            if (viewport.width <= 0f || viewport.height <= 0f) return false;
            panel.GetWorldCorners(NavigationStatusCorners);
            Vector2 min = new Vector2(float.PositiveInfinity, float.PositiveInfinity);
            Vector2 max = new Vector2(float.NegativeInfinity, float.NegativeInfinity);
            foreach (Vector3 corner in NavigationStatusCorners)
            {
                Vector2 point = RectTransformUtility.WorldToScreenPoint(camera, corner);
                point = new Vector2((point.x - viewport.x) * width / viewport.width,
                    (point.y - viewport.y) * height / viewport.height);
                min = Vector2.Min(min, point); max = Vector2.Max(max, point);
            }
            if (max.x <= min.x || max.y <= min.y) return false;
            result = Rect.MinMaxRect(min.x, min.y, max.x, max.y);
            return true;
        }

        /// <summary>
        /// Подпись кнопки режима. RoaCombat.FireMode — id режима (single, aimed…),
        /// который раньше и выводился заглавными латинскими буквами; полные названия
        /// из журнала боя («Автоматический», «Парный залп») в кнопку не влезают.
        /// </summary>
        public static string FireModeLabel(string mode)
        {
            switch (mode)
            {
                case "single": return "ОДИН.";
                case "aimed": return "ПРИЦ.";
                case "auto": return "АВТО";
                case "dual": return "ПАРА";
                case "melee": return "БЛИЖН.";
                default: return "РЕЖИМ";
            }
        }

        private void PresentFromControls()
        {
            EnsureCanvas();
            if (Controls == null)
            {
                Hide();
                return;
            }

            bool joystick = Controls.TryGetJoystickVisual(
                out Vector2 guiBase, out Vector2 guiPoint, out float radius);
            // A camera capture or a resized player can have a viewport that
            // differs from Screen. Keep physical target sizes in that viewport.
            // Canvas geometry can still describe the previous viewport until
            // its layout pass. Read the output directly, otherwise a resize
            // briefly produces oversized buttons and stale exclusion areas.
            Camera outputCamera = _canvas.renderMode == RenderMode.ScreenSpaceOverlay
                ? null : _canvas.worldCamera;
            Rect viewport = outputCamera != null ? outputCamera.pixelRect
                : new Rect(0f, 0f, Screen.width, Screen.height);
            int width = Mathf.Max(1, Mathf.RoundToInt(viewport.width));
            int height = Mathf.Max(1, Mathf.RoundToInt(viewport.height));
            float sx = width / (float)Mathf.Max(1, Screen.width);
            float sy = height / (float)Mathf.Max(1, Screen.height);
            Rect safe = Screen.safeArea;
            safe = new Rect(safe.x * sx, safe.y * sy, safe.width * sx, safe.height * sy);
            var state = new Presentation
            {
                Visible = Controls.ControlsEnabled && Controls.PlayerReady && !Controls.PipboyOpen
                    && RoaGameBootstrap.Active?.WorldOverview?.IsOpen != true,
                InputSuppressed = Controls.InputSuppressed,
                PanelOpen = Controls.PanelOpen,
                InventoryOpen = Controls.InventoryOpen,
                TargetSelected = Controls.TargetSelected,
                Crouching = Controls.Crouching,
                PingAvailable = Controls.PingAvailable,
                BoltAiming = BoltThrower != null && BoltThrower.IsAiming,
                VehicleAvailable = Vehicles != null && Vehicles.HasVehicleEquipped,
                Mounted = Vehicles != null && Vehicles.Mounted,
                FireMode = Controls.CurrentFireMode,
                Loaded = RoaGameBootstrap.Active?.Hud?.Loaded ?? 0,
                MagazineSize = RoaGameBootstrap.Active?.Hud?.MagSize ?? 0,
                ReserveAmmo = RoaGameBootstrap.Active?.Hud?.ReserveAmmo ?? 0,
                JoystickActive = joystick,
                JoystickBase = new Vector2(guiBase.x * sx, (Screen.height - guiBase.y) * sy),
                JoystickPoint = new Vector2(guiPoint.x * sx, (Screen.height - guiPoint.y) * sy),
                JoystickRadius = radius * Mathf.Min(sx, sy)
            };
            PresentNow(state, width, height, safe);
        }

        private void Hide()
        {
            CloseExtraActions();
            _visible = false;
            _gameplayButtonsVisible = false;
            if (_canvas != null) _canvas.enabled = false;
            if (_layer != null) _layer.gameObject.SetActive(false);
        }

        private void EnsureCanvas()
        {
            if (_canvas != null) return;
            var canvasRoot = new GameObject("MobileControlsCanvas", typeof(RectTransform),
                typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
            canvasRoot.transform.SetParent(transform, false);
            _canvas = canvasRoot.GetComponent<Canvas>();
            _canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            _canvas.sortingOrder = 26;
            _scaler = canvasRoot.GetComponent<CanvasScaler>();
            RoaUiScale.Apply(_scaler);
            _raycaster = canvasRoot.GetComponent<GraphicRaycaster>();

            if (FindAnyObjectByType<EventSystem>() == null)
            {
                var events = new GameObject("MobileControlsEventSystem",
                    typeof(EventSystem), typeof(StandaloneInputModule));
                events.transform.SetParent(canvasRoot.transform, false);
            }

            var layer = new GameObject("MobileControlsLayer", typeof(RectTransform));
            layer.transform.SetParent(canvasRoot.transform, false);
            _layer = (RectTransform)layer.transform;
            _layer.anchorMin = Vector2.zero;
            _layer.anchorMax = Vector2.one;
            _layer.offsetMin = Vector2.zero;
            _layer.offsetMax = Vector2.zero;

            _disc = CreateDiscTexture(new Color32(32, 37, 37, 222), new Color32(185, 178, 157, 235));
            _fireDisc = CreateDiscTexture(new Color32(38, 39, 37, 239), new Color32(246, 182, 78, 255));
            CreateExtraButton("Inventory", "СУМКА", "ApocalypseHud/ICON_Apocalpyse_Inventory_Backpack_01",
                () => Controls?.TriggerInventory());
            CreateExtraButton("Map", "КАРТА", "ApocalypseHud/ICON_Apocalpyse_Map_Quest_01",
                () => Controls?.TriggerMap());
            CreateExtraButton("Pipboy", "ПУТНИК", "ApocalypseHud/ICON_Apocalpyse_Inventory_Notes_01",
                () => Controls?.TriggerPipboy());
            CreateExtraButton("Settings", "НАСТРОЙКИ", null, () => Controls?.TriggerMenu());
            CreateButton("Menu", "МЕНЮ", null,
                () =>
                {
                    if (!GameplayButtonsVisible) { Controls?.TriggerMenu(); return; }
                    bool open = !_navigationOpen;
                    CloseExtraActions();
                    RoaChatCanvas.Active?.CloseForTouchCommands();
                    Controls?.SetFireHeld(false);
                    _navigationOpen = open;
                });
            _menuGlyph = RoaTouchHudGlyph.Attach(_buttons["Menu"].Rect, RoaTouchHudGlyph.Shape.Menu);
            CreateButton("Extra", "ЕЩЁ", null, ToggleExtraActions);
            CreateButton("Fire", "ОГОНЬ", "ApocalypseHud/ICON_Apocalpyse_Inventory_Weapon_01", null,
                held =>
                {
                    if (held) CloseExtraActions();
                    Controls?.SetFireHeld(held);
                }, true);
            CreateButton("Interact", "ДЕЙСТВИЕ", null,
                () =>
                {
                    CloseExtraActions();
                    Controls?.TriggerInteract();
                });
            CreateExtraButton("Target", "ЦЕЛЬ", "ApocalypseHud/ICON_Apocalpyse_Map_Target_01",
                () => Controls?.TriggerTargetCycle());
            CreateExtraButton("Crouch", "ПРИСЕСТЬ", "ApocalypseHud/ICON_Input_PC_Arrow_Down_Clean",
                () => Controls?.TriggerCrouch());
            CreateExtraButton("Reload", "ПЕРЕЗАР.", null,
                () => Controls?.TriggerReload());
            CreateExtraButton("Mode", "РЕЖИМ", "ApocalypseHud/ICON_Input_PC_Tab_Clean",
                () => Controls?.TriggerFireMode());
            CreateExtraButton("Player", "ИГРОК", "ApocalypseHud/ICON_Apocalpyse_Map_Message_01",
                () => Controls?.TriggerPlayerOrPing());
            CreateExtraButton("Bolt", "БОЛТ", "ApocalypseHud/ICON_SM_Wep_CrossBow_Bolt_01",
                () => BoltThrower?.ToggleAim());
            CreateExtraButton("Vehicle", "ЕХАТЬ", "ApocalypseHud/ICON_Apocalpyse_Map_Vehicle_01",
                () => Vehicles?.Toggle());
            CreatePockets();
            CreateJoystick();
            Hide();
        }

        private void CreatePockets()
        {
            for (int i = 0; i < _pocketSlots.Length; i++)
            {
                int slot = i;
                string id = "Pocket" + (i + 1);
                CreateExtraButton(id, "", null, () => Quickbar?.TriggerSlot(slot));
                ButtonView view = _pocketSlots[i] = _buttons[id];
                StylePocketButton(view);
                var image = new GameObject("InventoryIcon", typeof(RectTransform), typeof(Image)).GetComponent<Image>();
                image.transform.SetParent(view.Icon.transform, false);
                image.rectTransform.anchorMin = Vector2.zero;
                image.rectTransform.anchorMax = Vector2.one;
                image.rectTransform.offsetMin = image.rectTransform.offsetMax = Vector2.zero;
                view.SyntyIcon = image;
                view.Icon.rectTransform.anchorMin = new Vector2(.13f, .22f);
                view.Icon.rectTransform.anchorMax = new Vector2(.83f, .92f);
                image.preserveAspect = true;
                image.raycastTarget = false;
                image.enabled = false;
                view.Label.alignment = TextAnchor.LowerRight;
                view.Label.rectTransform.anchorMin = new Vector2(.13f, .09f);
                view.Label.rectTransform.anchorMax = new Vector2(.82f, .91f);
                Shadow shadow = view.Label.gameObject.AddComponent<Shadow>();
                shadow.effectDistance = new Vector2(1f, -1f);
                shadow.effectColor = new Color(0f, 0f, 0f, .85f);
                _pocketQuantities[i] = -1;
            }
            CreateButton("Pockets", "", null, () => _pocketsOpen = !_pocketsOpen);
            StylePocketButton(_buttons["Pockets"]);
            RectTransform grid = _buttons["Pockets"].Rect;
            for (int i = 0; i < 4; i++)
            {
                var mark = new GameObject("Cell", typeof(RectTransform), typeof(Image)).GetComponent<Image>();
                mark.transform.SetParent(grid, false);
                mark.raycastTarget = false;
                mark.color = Ink;
                Vector2 corner = new Vector2(.29f + i % 2 * .24f, .29f + i / 2 * .24f);
                mark.rectTransform.anchorMin = corner;
                mark.rectTransform.anchorMax = corner + Vector2.one * .18f;
                mark.rectTransform.offsetMin = mark.rectTransform.offsetMax = Vector2.zero;
            }
        }

        private void StylePocketButton(ButtonView view)
        {
            view.Back.texture = _disc;
            view.Press.SetNormalColor(Color.white);
        }

        private void RefreshPockets(bool visible)
        {
            if (!visible) _pocketsOpen = false;
            SetVisible("Pockets", visible);
            SetSelected("Pockets", _pocketsOpen, false);
            for (int i = 0; i < _pocketSlots.Length; i++)
            {
                ButtonView view = _pocketSlots[i];
                bool shown = visible && (i < 2 || _pocketsOpen);
                SetVisible(view.Id, shown);
                if (!shown) continue;
                string id = Quickbar.SlotItemId(i);
                bool changed = _pocketItems[i] != id;
                if (changed)
                {
                    _pocketItems[i] = id;
                    view.SyntyIcon.sprite = RoaApocalypseItemIcons.ForInventory(id);
                    view.SyntyIcon.enabled = view.SyntyIcon.sprite != null;
                }
                int qty = Quickbar.SlotQuantity(i);
                if (changed || _pocketQuantities[i] != qty)
                {
                    _pocketQuantities[i] = qty;
                    bool empty = string.IsNullOrEmpty(id);
                    view.Label.alignment = empty ? TextAnchor.MiddleCenter : TextAnchor.LowerRight;
                    view.Label.color = empty ? new Color32(170, 163, 148, 255) : Ink;
                    view.Label.text = empty ? (i + 1).ToString() : qty.ToString();
                }
                view.SyntyIcon.color = Quickbar.IsSlotAvailable(i) ? Color.white : Color.gray;
            }
        }

        private void CreateExtraButton(string id, string label, string iconPath, Action clicked)
        {
            CreateButton(id, label, iconPath, () =>
            {
                CloseExtraActions();
                clicked?.Invoke();
            });
        }

        private void CreateButton(string id, string label, string iconPath, Action clicked,
                                  Action<bool> pressed = null, bool fire = false)
        {
            var root = new GameObject(id, typeof(RectTransform), typeof(CanvasGroup),
                typeof(RawImage), typeof(RoaMobileControlPress));
            root.transform.SetParent(_layer, false);
            RectTransform rect = (RectTransform)root.transform;
            RawImage back = root.GetComponent<RawImage>();
            bool primary = id == "Fire" || id == "Interact" || id == "Reload" || id == "Menu" || id == "Extra";
            back.texture = fire ? _fireDisc : primary ? _disc : Texture2D.whiteTexture;
            back.color = primary ? Color.white : Normal;
            back.raycastTarget = true;
            RoaMobileControlPress press = root.GetComponent<RoaMobileControlPress>();
            press.Configure(back, back.color, clicked, pressed);

            Image syntyIcon = AddSyntyButtonIcon(rect, iconPath, fire);

            var iconRoot = new GameObject("Icon", typeof(RectTransform), typeof(RawImage));
            iconRoot.transform.SetParent(root.transform, false);
            RectTransform iconRect = (RectTransform)iconRoot.transform;
            iconRect.anchorMin = new Vector2(.20f, .48f);
            iconRect.anchorMax = new Vector2(.80f, .90f);
            iconRect.offsetMin = iconRect.offsetMax = Vector2.zero;
            RawImage icon = iconRoot.GetComponent<RawImage>();
            icon.texture = string.IsNullOrEmpty(iconPath)
                ? null : Resources.Load<Texture2D>(iconPath);
            string legacyIcon = LegacyIconPath(id);
            if (icon.texture == null && !string.IsNullOrEmpty(legacyIcon))
                icon.texture = Resources.Load<Texture2D>(legacyIcon);
            icon.color = Color.white;
            icon.raycastTarget = false;
            // RawImage без текстуры рисует сплошной белый квадрат поверх диска:
            // без спрайта кнопка остаётся текстовой, с подписью по центру.
            bool hasIcon = syntyIcon != null || icon.texture != null;
            icon.enabled = hasIcon && syntyIcon == null;

            var labelRoot = new GameObject("Label", typeof(RectTransform), typeof(Text));
            labelRoot.transform.SetParent(root.transform, false);
            RectTransform labelRect = (RectTransform)labelRoot.transform;
            labelRect.anchorMin = new Vector2(.02f, hasIcon ? .02f : .18f);
            labelRect.anchorMax = new Vector2(.98f, hasIcon ? .46f : .82f);
            labelRect.offsetMin = labelRect.offsetMax = Vector2.zero;
            Text text = labelRoot.GetComponent<Text>();
            text.font = RoaUiFont.Default;
            text.fontSize = fire ? 17 : 14;
            text.fontStyle = FontStyle.Bold;
            text.alignment = TextAnchor.MiddleCenter;
            text.color = Ink;
            text.raycastTarget = false;
            text.horizontalOverflow = HorizontalWrapMode.Overflow;
            text.verticalOverflow = VerticalWrapMode.Overflow;
            text.text = label;
            if (primary && !fire)
            {
                if (hasIcon && (id == "Interact" || id == "Reload"))
                {
                    RectTransform glyph = syntyIcon != null ? syntyIcon.rectTransform : iconRect;
                    glyph.anchorMin = Vector2.one * .04f;
                    glyph.anchorMax = Vector2.one * .96f;
                    text.enabled = false;
                }
                else
                {
                    if (syntyIcon != null) syntyIcon.enabled = false;
                    icon.enabled = false;
                    labelRect.anchorMin = Vector2.zero;
                    labelRect.anchorMax = Vector2.one;
                    text.fontSize = id == "Menu" ? 24 : 16;
                }
            }
            string skin = id == "Fire" ? "fire" : id == "Reload" ? "reload" : id == "Menu" ? "menu"
                : id == "Extra" ? "more" : id == "Interact" ? "hand" : null;
            if (skin != null)
            {
                if (syntyIcon != null) syntyIcon.enabled = false;
                icon.texture = RoaTouchSkin.Art(skin).texture;
                icon.color = Color.white;
                icon.enabled = true;
                iconRect.anchorMin = Vector2.zero;
                iconRect.anchorMax = Vector2.one;
                iconRect.offsetMax = iconRect.offsetMin = Vector2.zero;
                text.enabled = fire;
                if (fire)
                {
                    labelRect.anchorMin = new Vector2(.05f, .14f);
                    labelRect.anchorMax = new Vector2(.95f, .495f);
                    text.fontStyle = FontStyle.Normal;
                    text.color = RoaTouchSkin.Ink;
                }
                back.color = Color.clear;
                press.Configure(icon, Color.white, clicked, pressed);
            }
            _buttons[id] = new ButtonView
            {
                Id = id, Rect = rect, Back = back, Icon = icon, Skin = skin, SyntyIcon = syntyIcon,
                Label = text,
                BaseFontSize = text.fontSize, Press = press
            };
        }

        private static Image AddSyntyButtonIcon(RectTransform parent, string iconPath, bool fire)
        {
            if (string.IsNullOrEmpty(iconPath)) return null;
            Sprite sprite = Resources.Load<Sprite>(iconPath);
            if (sprite == null) return null;
            if (_syntyIconTemplate == null)
            {
                var prefab = Resources.Load<GameObject>("ApocalypseHud/Button_Apocalypse_HotBar_Item_01");
                if (prefab == null) return null;
                foreach (Image part in prefab.GetComponentsInChildren<Image>(true))
                {
                    if (part.sprite != null && part.sprite.name == "ICON_SM_Wep_Pistol_Metal_01")
                    {
                        _syntyIconTemplate = part;
                        break;
                    }
                }
            }
            if (_syntyIconTemplate == null) return null;

            // The action borrows the pack icon. Its hit area and caption belong
            // to the touch button and must remain clear of decorative hotbar art.
            Image icon = Instantiate(_syntyIconTemplate, parent, false);
            icon.name = "ActionIcon";
            icon.sprite = sprite;
            icon.color = fire ? Ink : RoaUiPalette.InkLabel;
            icon.enabled = true;
            icon.preserveAspect = true;
            icon.raycastTarget = false;
            RectTransform rect = icon.rectTransform;
            rect.localScale = Vector3.one;
            rect.localRotation = Quaternion.identity;
            rect.anchorMin = new Vector2(.20f, .48f);
            rect.anchorMax = new Vector2(.80f, .90f);
            rect.offsetMin = rect.offsetMax = Vector2.zero;
            return icon;
        }

        private static string LegacyIconPath(string id)
        {
            switch (id)
            {
                case "Inventory": return "RealmUi/mobile/left/inventory";
                case "Map": return "RealmUi/mobile/left/map";
                case "Pipboy": return "RealmUi/mobile/left/skills";
                case "Menu": return "RealmUi/mobile/top/main_menu";
                case "Fire": return "RealmUi/mobile/right/attack";
                case "Interact": return "RealmUi/mobile/right/interact";
                case "Target": return "RealmUi/mobile/right/target";
                case "Crouch": return "RealmUi/mobile/left/crouch";
                case "Reload": return "RealmUi/mobile/right/reload";
                case "Mode": return "RealmUi/mobile/right/mode";
                case "Player": return "RealmUi/mobile/right/radial_menu";
                case "Bolt": return "RealmUi/mobile/right/bolt";
                case "Vehicle": return "RealmUi/mobile/right/vehicle";
                default: return string.Empty;
            }
        }

        private void CreateJoystick()
        {
            _joystickOuter = CreateJoystickPart("JoystickOuter",
                Color.white, out _joystickOuterImage);
            _joystickKnob = CreateJoystickPart("JoystickKnob",
                Color.white, out _joystickKnobImage);
            _joystickOuter.gameObject.SetActive(false);
            _joystickKnob.gameObject.SetActive(false);
        }

        private RectTransform CreateJoystickPart(string name, Color color,
                                                  out RawImage image)
        {
            var root = new GameObject(name, typeof(RectTransform), typeof(RawImage));
            root.transform.SetParent(_layer, false);
            RectTransform rect = (RectTransform)root.transform;
            image = root.GetComponent<RawImage>();
            image.texture = RoaTouchSkin.Art(name == "JoystickOuter" ? "stick-ring" : "stick-thumb").texture;
            image.color = color;
            image.raycastTarget = false;
            return rect;
        }

        private void ApplyLayout(int width, int height, Rect safeArea, Layout next)
        {
            _layoutWidth = width;
            _layoutHeight = height;
            _layoutSafe = safeArea;
            _layoutScale = CanvasScale(width, height);
            _layout = next;
            SetScreenRect("Inventory", _layout.Inventory, width, height);
            SetScreenRect("Map", _layout.Map, width, height);
            SetScreenRect("Pipboy", _layout.Pipboy, width, height);
            SetScreenRect("Settings", _layout.Settings, width, height);
            SetScreenRect("Menu", _layout.Menu, width, height);
            SetScreenRect("Extra", _layout.Extra, width, height);
            float unit = RoaUiViewport.PixelsPerCssPixel(_canvas);
            float gap = 4f * unit;
            float size = 44f * unit;
            float right = _layout.Extra.xMin - gap;
            Rect PocketRect(int column, int row) => new Rect(right - size - column * (size + gap),
                _layout.Extra.yMin + row * (size + gap), size, size);
            SetScreenRect("Pockets", PocketRect(0, 0), width, height);
            for (int i = 0; i < _pocketSlots.Length; i++)
                SetScreenRect(_pocketSlots[i].Id, i < 2 ? PocketRect(2 - i, 0) : PocketRect(5 - i, 1), width, height);
            SetScreenRect("Fire", _layout.Fire, width, height);
            SetScreenRect("Interact", _layout.Interact, width, height);
            SetScreenRect("Target", _layout.Target, width, height);
            SetScreenRect("Crouch", _layout.Crouch, width, height);
            SetScreenRect("Reload", _layout.Reload, width, height);
            SetScreenRect("Mode", _layout.Mode, width, height);
            SetScreenRect("Player", _layout.Player, width, height);
            SetScreenRect("Bolt", _layout.Bolt, width, height);
            SetScreenRect("Vehicle", _layout.Vehicle, width, height);
            foreach (ButtonView view in _buttons.Values) FitLabel(view);
        }

        /// <summary>
        /// Кнопки ограничены в пикселях экрана, а шрифт подписи задан в единицах
        /// канвы и растёт вместе с ней: на телефоне «ДЕЙСТВИЕ» залезал в соседний
        /// столбец, на планшете не влезала ни одна подпись. Шрифт сбрасывается к
        /// базовому и уменьшается, пока подпись шире своей кнопки, но не мельче
        /// MinLabelPixels на экране; влезающая подпись сохраняет размер.
        /// </summary>
        private void FitLabel(ButtonView view)
        {
            Text label = view.Label;
            if (_layoutWidth <= 0 || !TryGetButtonScreenRect(view.Id, out Rect button)) return;
            float scale = CanvasScale(_layoutWidth, _layoutHeight);
            if (view.Skin != null)
            {
                float density = RoaUiViewport.PixelsPerCssPixel(_canvas);
                float art = density * RoaTouchSkin.Factor(_layout.SafeArea.height / density);
                Texture texture = view.Icon.texture;
                // The fire and reload hit targets share a column. Optical offsets centre
                // their different silhouettes inside those targets.
                Vector2 optical = view.Id == "Fire" ? new Vector2(-2.5f, 0f)
                    : view.Id == "Reload" ? new Vector2(3f, -.5f) : Vector2.zero;
                Vector2 center = button.center + optical * art;
                float left = Mathf.Round(center.x - texture.width * art * .5f);
                float top = Mathf.Round(_layoutHeight - center.y - texture.height * art * .5f);
                float right = left + Mathf.Round(texture.width * art);
                float upper = _layoutHeight - top;
                float bottom = upper - Mathf.Round(texture.height * art);
                view.Icon.rectTransform.anchorMin = new Vector2((left - button.xMin) / button.width, (bottom - button.yMin) / button.height);
                view.Icon.rectTransform.anchorMax = new Vector2((right - button.xMin) / button.width, (upper - button.yMin) / button.height);
                if (view.Id == "Fire")
                {
                    label.fontSize = Mathf.RoundToInt(38f * art / scale);
                    return;
                }
            }
            bool navigation = view.Id == "Inventory" || view.Id == "Map" || view.Id == "Pipboy" || view.Id == "Menu";
            float ratio = RoaUiViewport.PixelsPerCssPixel(_canvas);
            int floor = Mathf.CeilToInt((navigation || view.Id == "Extra" ? 14f : 12f) * ratio / scale);
            label.fontSize = Mathf.Max(floor, navigation ? floor : view.BaseFontSize);
            RectTransform box = label.rectTransform;
            float width = button.width * (box.anchorMax.x - box.anchorMin.x) / scale;
            while (label.fontSize > floor && label.preferredWidth > width)
                label.fontSize--;
        }

        /// <summary>
        /// Масштаб, который CanvasScaler (ScaleWithScreenSize, MatchWidthOrHeight)
        /// даст канве на экране этого размера. Размер приходит в PresentNow
        /// параметром, поэтому масштаб считается по нему, а не берётся с канвы.
        /// </summary>
        private float CanvasScale(int width, int height)
        {
            if (_scaler == null) return 1f;
            Vector2 reference = _scaler.referenceResolution;
            float logWidth = Mathf.Log(width / reference.x, 2f);
            float logHeight = Mathf.Log(height / reference.y, 2f);
            return Mathf.Pow(2f, Mathf.Lerp(logWidth, logHeight, _scaler.matchWidthOrHeight));
        }

        private void ApplyJoystick(Vector2 screenBase, Vector2 screenPoint, float radius,
                                   int width, int height, bool dragging)
        {
            float ratio = RoaUiViewport.PixelsPerCssPixel(_canvas);
            radius = Mathf.Clamp(radius, 42f * ratio, 68f * ratio);
            float outer = 111f * ratio * RoaTouchSkin.Factor(_layout.SafeArea.height / ratio);
            // Keep the input origin and full movement range even when the floating
            // visual needs to sit beside a slot or a display cutout.
            Vector2 direction = Vector2.ClampMagnitude((screenPoint - screenBase) / radius, 1f);
            Vector2 center = JoystickCenter(screenBase, outer, width, height);
            float art = outer / 111f;
            Vector2 knobCenter = center + (dragging ? direction * (outer - 44f * art) : new Vector2(1f, 5.5f) * art);
            SetStickArt(_joystickOuter, _joystickOuterImage.texture, center, new Vector2(119.5f, 122.5f), art, width, height);
            SetStickArt(_joystickKnob, _joystickKnobImage.texture, knobCenter, new Vector2(51.5f, 54f), art, width, height);
        }

        private static void SetStickArt(RectTransform target, Texture texture, Vector2 center, Vector2 pivot,
                                       float art, int width, int height)
        {
            Vector2 size = new Vector2(texture.width, texture.height) * art;
            Vector2 corner = center - pivot * art;
            var box = new Rect(Mathf.Round(corner.x), Mathf.Round(corner.y), Mathf.Round(size.x), Mathf.Round(size.y));
            SetScreenRect(target, box, width, height);
        }

        private Vector2 JoystickCenter(Vector2 desired, float radius, int width, int height)
        {
            Rect safe = _layout.SafeArea;
            Vector2 center = new Vector2(Mathf.Clamp(desired.x, safe.xMin + radius, safe.xMax - radius),
                Mathf.Clamp(desired.y, safe.yMin + radius, safe.yMax - radius));
            if (!TryHudScreenRect("Quickbar", ref _quickbar, width, height, out Rect dock))
                return center;

            float gap = radius + 4f * RoaUiViewport.PixelsPerCssPixel(_canvas);
            if (center.x <= dock.xMin - gap || center.x >= dock.xMax + gap ||
                center.y <= dock.yMin - gap || center.y >= dock.yMax + gap) return center;

            // The standard bottom dock leaves space on its left. Also accommodate
            // a player who moved the dock up the screen or into the left corner.
            if (dock.xMin - gap >= safe.xMin + radius)
                center.x = dock.xMin - gap;
            else if (dock.yMax + gap <= safe.yMax - radius)
                center.y = dock.yMax + gap;
            else if (dock.yMin - gap >= safe.yMin + radius)
                center.y = dock.yMin - gap;
            else
                center.x = Mathf.Min(safe.xMax - radius, dock.xMax + gap);
            return center;
        }

        private void SetScreenRect(string id, Rect rect, int width, int height)
        {
            if (_buttons.TryGetValue(id, out ButtonView view))
            {
                view.ScreenRect = rect;
                SetScreenRect(view.Rect, rect, width, height);
            }
        }

        private static void SetScreenRect(RectTransform target, Rect rect, int width, int height)
        {
            target.anchorMin = new Vector2(rect.xMin / width, rect.yMin / height);
            target.anchorMax = new Vector2(rect.xMax / width, rect.yMax / height);
            target.pivot = new Vector2(0.5f, 0.5f);
            target.offsetMin = Vector2.zero;
            target.offsetMax = Vector2.zero;
        }

        private void SetVisible(string id, bool visible)
        {
            if (!_buttons.TryGetValue(id, out ButtonView view)) return;
            view.Rect.gameObject.SetActive(visible);
            if (!visible) view.Press.CancelPress();
        }

        private void SetLabel(string id, string value)
        {
            if (!_buttons.TryGetValue(id, out ButtonView view) || view.Label.text == value) return;
            view.Label.text = value;
            FitLabel(view);
        }

        private void SetSelected(string id, bool selected, bool fire)
        {
            if (!_buttons.TryGetValue(id, out ButtonView view)) return;
            if (view.Skin != null)
            {
                view.Back.color = !view.Icon.enabled ? Normal : Color.clear;
                view.Press.SetNormalColor(Color.white);
                return;
            }
            Color color = view.Back.texture == _disc ? (selected ? new Color(.87f, 1f, .87f) : Color.white) : fire ? Fire : selected ? Selected : Normal;
            view.Press.SetNormalColor(color);
        }

        private static Rect Intersect(Rect a, Rect b)
        {
            float xMin = Mathf.Max(a.xMin, b.xMin);
            float yMin = Mathf.Max(a.yMin, b.yMin);
            float xMax = Mathf.Min(a.xMax, b.xMax);
            float yMax = Mathf.Min(a.yMax, b.yMax);
            return xMax > xMin && yMax > yMin
                ? Rect.MinMaxRect(xMin, yMin, xMax, yMax) : default;
        }

        private static Texture2D CreateDiscTexture(Color fill, Color rim)
        {
            const int size = 64;
            var texture = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                name = "MobileControlDisc",
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
                hideFlags = HideFlags.DontSave
            };
            var pixels = new Color32[size * size];
            Vector2 center = new Vector2((size - 1) * 0.5f, (size - 1) * 0.5f);
            float radius = size * 0.49f;
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float distance = Vector2.Distance(new Vector2(x, y), center) / radius;
                    Color c = Color.Lerp(fill, rim, Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(.88f, .94f, distance)));
                    c.a *= 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(.94f, 1f, distance));
                    pixels[y * size + x] = c;
                }
            }
            texture.SetPixels32(pixels);
            texture.Apply(false, true);
            return texture;
        }
    }

    /// <summary>Small pointer adapter with deterministic held/clicked states.</summary>
    public sealed class RoaMobileControlPress : MonoBehaviour, IPointerDownHandler,
        IPointerUpHandler, IPointerExitHandler, IPointerClickHandler
    {
        private RawImage _graphic;
        private Color _normal;
        private Action _clicked;
        private Action<bool> _pressed;
        private bool _down;

        public bool IsPressed { get { return _down; } }

        public void Configure(RawImage graphic, Color normal, Action clicked,
                              Action<bool> pressed)
        {
            _graphic = graphic;
            _normal = normal;
            _clicked = clicked;
            _pressed = pressed;
            ApplyVisual();
        }

        public void SetNormalColor(Color color)
        {
            _normal = color;
            ApplyVisual();
        }

        public void OnPointerDown(PointerEventData eventData)
        {
            SimulatePress(true);
        }

        public void OnPointerUp(PointerEventData eventData)
        {
            SimulatePress(false);
        }

        public void OnPointerExit(PointerEventData eventData)
        {
            CancelPress();
        }

        public void OnPointerClick(PointerEventData eventData)
        {
            SimulateClick();
        }

        public void SimulatePress(bool pressed)
        {
            if (_down == pressed) return;
            _down = pressed;
            _pressed?.Invoke(pressed);
            ApplyVisual();
        }

        public void SimulateClick()
        {
            _clicked?.Invoke();
        }

        public void CancelPress()
        {
            SimulatePress(false);
        }

        private void OnDisable()
        {
            CancelPress();
        }

        private void ApplyVisual()
        {
            if (_graphic != null)
                _graphic.color = _down ? Color.Lerp(_normal, Color.gray, .35f) : _normal;
            // Keep the raycast area stable during a hold, including at its edges.
        }
    }
}
