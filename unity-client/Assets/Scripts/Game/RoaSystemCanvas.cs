using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.UI;

namespace RealmOfAshes.Game
{
    /// <summary>
    /// Системные окна в структуре web-клиента:
    /// - кнопка ⚙ (#game-settings-btn) справа сверху и панель «Меню»
    ///   (#game-settings-panel, 310px под кнопкой): Сменить персонажа, Выйти
    ///   из аккаунта, Редактировать HUD, Сбросить HUD, Настройки графики,
    ///   плюс «Обучение» (в web — отдельная кнопка F1/рельса);
    /// - «Настройки графики» (#graphics-window, 420px по центру): четыре
    ///   пресета, «Текущий режим», строки параметров, заметка;
    /// - «Обучение» (#tutorial-window, 520px по центру): h4/p;
    /// - тулбар редактирования HUD (body.hud-edit-mode): «Сохранить HUD» и
    ///   «Сбросить позиции».
    /// Состояния и действия остаются в RoaGameBootstrap (фасад Menu*).
    /// </summary>
    public sealed class RoaSystemCanvas : MonoBehaviour
    {
        private static readonly Color PanelBg = new Color(0.051f, 0.063f, 0.063f, 0.88f);
        private static readonly Color PanelBorder = new Color(0.682f, 0.545f, 0.282f, 0.45f);
        private static readonly Color TitleInk = new Color(0.941f, 0.824f, 0.541f, 1f);
        private static readonly Color ButtonBg = new Color(0.165f, 0.141f, 0.098f, 0.94f);   // .ui-btn
        private static readonly Color ButtonInk = new Color(0.898f, 0.78f, 0.486f, 1f);      // #e5c77c
        private static readonly Color ButtonBorder = new Color(0.682f, 0.545f, 0.282f, 0.65f);
        private static readonly Color ActiveBg = new Color(0.298f, 0.227f, 0.114f, 0.94f);
        private static readonly Color ActiveInk = new Color(1f, 0.886f, 0.627f, 1f);
        private static readonly Color NoteInk = new Color(0.557f, 0.627f, 0.49f, 1f);        // #8ea07d
        private static readonly Color BodyInk = new Color(0.725f, 0.678f, 0.525f, 1f);       // #b9ad86
        private static readonly Color RowBorder = new Color(0.353f, 0.314f, 0.216f, 0.45f);
        private static readonly Color RowValue = new Color(0.91f, 0.792f, 0.514f, 1f);       // #e8ca83

        public RoaGameBootstrap Bootstrap;

        private Canvas _canvas;
        private RectTransform _root;
        private GameObject _gearButton;
        private RoaMobileControlsCanvas _mobileCanvas;
        private GameObject _menu;
        private GameObject _graphics;
        private GameObject _tutorial;
        private GameObject _hudToolbar;
        private Text _menuStatus;
        private Text _audioButtonLabel;
        private Text _menuHeading;
        private Button _menuClose;
        private ScrollRect _menuScroll;
        private readonly List<Button> _menuActions = new List<Button>(7);
        private Rect _menuSafe;
        private Rect _menuScreen;
        private float _menuScale;
        private float _menuDensity;
        private bool _menuTouch;
        private bool _menuPending;
        private bool _menuLayoutValid;
        private Text _graphicsCurrent;
        private readonly List<Button> _presetButtons = new List<Button>();
        private readonly Dictionary<string, Text> _graphicsRows = new Dictionary<string, Text>();
        private float _refreshAt;

        private void Update()
        {
            bool inGame = Bootstrap != null && Bootstrap.SystemCanvasDriven && Bootstrap.InGame;
            if (!inGame)
            {
                if (_root != null && _root.gameObject.activeSelf) _root.gameObject.SetActive(false);
                return;
            }
            EnsureBuilt();
            if (!_root.gameObject.activeSelf) _root.gameObject.SetActive(true);

            bool editing = RoaHudLayout.Editing;
            bool touchMenuVisible = _mobileCanvas != null && _mobileCanvas.Visible;
            _gearButton.SetActive(!editing && !RoaGameBootstrap.BlocksWorldHud && !touchMenuVisible && Bootstrap.HudCanvas?.DesktopField != true);
            ((RectTransform)_gearButton.transform).anchoredPosition = new Vector2(-10f, -10f);
            bool showMenu = Bootstrap.GameMenuOpen && !editing;
            if (showMenu)
            {
                bool touch = Bootstrap.MobileControls != null
                    ? Bootstrap.MobileControls.ControlsEnabled : Application.isMobilePlatform;
                LayoutGameMenu(touch, !(_menu.activeInHierarchy && _menuLayoutValid));
            }
            _menu.SetActive(showMenu);
            _graphics.SetActive(Bootstrap.GraphicsOpen && !editing);
            _tutorial.SetActive(Bootstrap.TutorialOpen && !editing);
            _hudToolbar.SetActive(editing);

            if (Time.unscaledTime < _refreshAt) return;
            _refreshAt = Time.unscaledTime + 0.25f;
            if (_menu.activeSelf)
            {
                _menuStatus.text = Bootstrap.GameMenuActionPending ? Bootstrap.StatusText
                    : (_menuTouch ? "" : "Локальная локация · Esc — закрыть");
                _menuActions[0].interactable = _menuActions[1].interactable = !Bootstrap.GameMenuActionPending;
                RefreshAudioLabel();
            }
            if (_graphics.activeSelf) RefreshGraphics();
        }

        // ------------------------------------------------------------------

        private void EnsureBuilt()
        {
            if (_root != null) return;
            _mobileCanvas = Bootstrap.GetComponent<RoaMobileControlsCanvas>();

            var canvasGo = new GameObject("SystemCanvas", typeof(RectTransform), typeof(Canvas),
                                          typeof(CanvasScaler), typeof(GraphicRaycaster));
            canvasGo.transform.SetParent(transform, false);
            _canvas = canvasGo.GetComponent<Canvas>();
            _canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            _canvas.sortingOrder = 45; // z-index 180 в web: над игровыми окнами, под экраном аккаунта
            var scaler = canvasGo.GetComponent<CanvasScaler>();
            RoaUiScale.Apply(scaler);

            _root = Child("Root", (RectTransform)canvasGo.transform);
            Stretch(_root, 0f);

            BuildGearButton();
            BuildMenu();
            BuildGraphics();
            BuildTutorial();
            BuildHudToolbar();
        }

        /// <summary>#game-settings-btn: ⚙ в правом верхнем углу.</summary>
        private void BuildGearButton()
        {
            Button gear = UiButton("GearButton", _root, null, 22, () => Bootstrap.MenuOpenGameMenu(!Bootstrap.GameMenuOpen));
            var rect = (RectTransform)gear.transform;
            rect.anchorMin = rect.anchorMax = new Vector2(1f, 1f);
            rect.pivot = new Vector2(1f, 1f);
            rect.anchoredPosition = new Vector2(-10f, -10f);
            rect.sizeDelta = new Vector2(40f, 40f);
            RoaChatGearGraphic.Attach(rect, ButtonInk);
            _gearButton = gear.gameObject;
        }

        /// <summary>#game-settings-panel: 310px под ⚙, список кнопок и заметка.</summary>
        private void BuildMenu()
        {
            RectTransform panel = Panel("GameMenu", new Vector2(1f, 1f), new Vector2(-10f, -58f), new Vector2(310f, 404f), fieldMenu: true);
            _menu = panel.gameObject;
            PanelTitle(panel, "Меню", () => Bootstrap.MenuOpenGameMenu(false));

            _menuHeading = panel.Find("Title").GetComponent<Text>();
            _menuClose = panel.Find("Close").GetComponent<Button>();
            _menuHeading.color = RoaUiPalette.Accent;
            StyleGameMenuButton(_menuClose, RoaUiPalette.InkPrimary);
            RectTransform viewport = Child("ActionsViewport", panel);
            _menuScroll = viewport.gameObject.AddComponent<ScrollRect>();
            RoaUiScroll.Configure(_menuScroll);
            viewport.gameObject.AddComponent<RectMask2D>();
            _menuScroll.content = Child("Actions", viewport);

            string[] names = { "SwitchCharacter", "Logout", "EditHud", "ResetHud", "Graphics", "Audio", "Tutorial" };
            string[] labels = { "Сменить персонажа", "Выйти из аккаунта", "Редактировать HUD", "Сбросить HUD", "Настройки графики", "Звук", "Обучение и управление (F1)" };
            System.Action[] actions =
            {
                () => Bootstrap.ReturnToCharacterPicker(),
                () => Bootstrap.MenuLogout(),
                () => Bootstrap.MenuBeginHudEdit(),
                () => Bootstrap.MenuResetHud(),
                () => Bootstrap.MenuOpenGraphics(true),
                () => { RoaAudio.Active?.CycleMasterVolume(); RefreshAudioLabel(); },
                () => Bootstrap.MenuOpenTutorial(true)
            };
            for (int i = 0; i < names.Length; i++)
            {
                Button button = UiButton(names[i], _menuScroll.content, labels[i], 12, actions[i]);
                StyleGameMenuButton(button, names[i] == "Logout" ? RoaUiPalette.Negative : RoaUiPalette.InkPrimary);
                _menuActions.Add(button);
                Text buttonLabel = button.GetComponentInChildren<Text>();
                buttonLabel.alignment = TextAnchor.MiddleLeft;
                if (names[i] == "Audio") _audioButtonLabel = buttonLabel;
            }
            RefreshAudioLabel();

            _menuStatus = Label("Note", panel, 10, TextAnchor.UpperLeft, RoaUiPalette.InkLabel);
            _menuStatus.horizontalOverflow = HorizontalWrapMode.Wrap;
            Place(_menuStatus.rectTransform, 0f, 0f, 1f, 0f, new Vector2(12f, 8f), new Vector2(-12f, 34f));
        }

        private static void StyleGameMenuButton(Button button, Color ink)
        {
            Image image = button.image;
            image.sprite = RoaUiPalette.Plate();
            image.type = Image.Type.Sliced;
            image.color = Color.white;
            button.GetComponent<Outline>().effectColor = RoaUiPalette.TileBorder;
            button.GetComponentInChildren<Text>(true).color = ink;
            ColorBlock colors = button.colors;
            colors.normalColor = RoaUiPalette.TileBg;
            colors.highlightedColor = new Color32(56, 73, 76, 255);
            colors.selectedColor = colors.highlightedColor;
            colors.pressedColor = RoaUiPalette.TileSelected;
            colors.disabledColor = RoaUiPalette.PanelBg;
            button.colors = colors;
        }

        private void LayoutGameMenu(bool touch, bool opening)
        {
            Rect screen = _canvas.pixelRect;
            Rect safe = Screen.safeArea;
            float scale = Mathf.Max(0.01f, _canvas.scaleFactor);
            float density = RoaUiViewport.PixelsPerCssPixel(_canvas);
            bool pending = Bootstrap.GameMenuActionPending;
            if (!opening && _menuScreen == screen && _menuSafe == safe && _menuTouch == touch
                && _menuPending == pending && Mathf.Approximately(scale, _menuScale)
                && Mathf.Approximately(density, _menuDensity)) return;

            _menuLayoutValid = true;
            _menuScreen = screen;
            _menuSafe = safe;
            _menuTouch = touch;
            _menuPending = pending;
            _menuScale = scale;
            _menuDensity = density;

            // Mobile layout dimensions are CSS pixels. Desktop retains authored units when
            // seven 36-unit rows already meet the same minimum hit height.
            float cssUnit = density / scale;
            float unit = touch ? cssUnit : Mathf.Max(1f, 44f * cssUnit / 36f);
            float unitsToPixels = unit * scale;
            float safeWidth = safe.width / unitsToPixels;
            float safeHeight = safe.height / unitsToPixels;
            float preferredWidth = touch ? Mathf.Clamp(safeWidth * 0.48f, 304f, 400f) : 310f;
            float width = Mathf.Min(preferredWidth, Mathf.Max(1f, safeWidth - 16f));
            bool grid = touch && width >= 300f;
            float rowHeight = touch ? 48f : 36f;
            float gap = touch ? 6f : 8f;
            int rows = grid ? 4 : 7;
            float contentHeight = rows * rowHeight + (rows - 1) * gap;
            float head = touch ? 62f : 48f;
            float foot = touch ? (pending ? 42f : 10f) : 56f;
            float topMargin = touch ? 8f : Mathf.Min(58f, Mathf.Max(8f, safeHeight - head - foot - rowHeight - 8f));
            float height = Mathf.Min(head + contentHeight + foot, Mathf.Max(1f, safeHeight - topMargin - 8f));
            RectTransform panel = (RectTransform)_menu.transform;
            panel.pivot = new Vector2(1f, 1f);
            float right = Mathf.Min(touch ? 8f : 10f, safeWidth - width);
            float top = touch ? (safeHeight - height) * 0.5f : topMargin;
            panel.anchoredPosition = new Vector2((safe.xMax - screen.xMax) / scale - right * unit,
                (safe.yMax - screen.yMax) / scale - top * unit);
            panel.sizeDelta = new Vector2(width, height) * unit;

            float side = touch ? 10f : 12f;
            float closeHeight = touch ? 46f : Mathf.Max(26f, 44f * cssUnit / unit);
            Place((RectTransform)_menuClose.transform, 1f, 1f, 1f, 1f,
                new Vector2(-90f, -8f - closeHeight) * unit, new Vector2(-10f, -8f) * unit);
            Text closeLabel = _menuClose.GetComponentInChildren<Text>(true);
            closeLabel.fontSize = Mathf.RoundToInt((touch ? 15f : 11f) * unit);
            Stretch(closeLabel.rectTransform, 2f * unit);
            _menuHeading.fontSize = Mathf.RoundToInt((touch ? 19f : 16f) * unit);
            Place(_menuHeading.rectTransform, 0f, 1f, 1f, 1f,
                new Vector2(side, -head + 6f) * unit, new Vector2(-102f, -5f) * unit);

            RectTransform viewport = _menuScroll.viewport;
            Place(viewport, 0f, 0f, 1f, 1f, new Vector2(side, foot) * unit, new Vector2(-side, -head) * unit);
            RectTransform content = _menuScroll.content;
            content.anchorMin = new Vector2(0f, 1f);
            content.anchorMax = Vector2.one;
            content.pivot = new Vector2(0f, 1f);
            content.sizeDelta = new Vector2(0f, contentHeight * unit);
            bool overflow = head + foot + contentHeight > height + .01f;
            _menuScroll.vertical = overflow;
            if (opening || !overflow)
            {
                _menuScroll.StopMovement();
                content.anchoredPosition = Vector2.zero;
            }

            for (int i = 0; i < _menuActions.Count; i++)
            {
                // Touch: graphics/audio, HUD edit/reset, help, then account actions.
                int row = !grid ? i : i < 2 ? 3 : i < 4 ? 1 : i < 6 ? 0 : 2;
                bool half = grid && i != 6;
                bool rightColumn = half && i % 2 == 1;
                float xMin = rightColumn ? .5f : 0f;
                float xMax = half && !rightColumn ? .5f : 1f;
                float rowTop = -row * (rowHeight + gap);
                Button button = _menuActions[i];
                Place((RectTransform)button.transform, xMin, 1f, xMax, 1f,
                    new Vector2(rightColumn ? gap / 2f : 0f, rowTop - rowHeight) * unit,
                    new Vector2(half && !rightColumn ? -gap / 2f : 0f, rowTop) * unit);
                Text label = button.GetComponentInChildren<Text>(true);
                label.fontSize = Mathf.RoundToInt((touch ? 15f : 12f) * unit);
                label.horizontalOverflow = touch ? HorizontalWrapMode.Wrap : HorizontalWrapMode.Overflow;
                label.rectTransform.offsetMin = new Vector2(8f, touch ? 2f : 8f) * unit;
                label.rectTransform.offsetMax = -label.rectTransform.offsetMin;
                if (i == 6) label.text = touch ? "Обучение и управление" : "Обучение и управление (F1)";
            }

            _menuStatus.gameObject.SetActive(!touch || pending);
            _menuStatus.fontSize = Mathf.RoundToInt((touch ? 14f : 10f) * unit);
            _menuStatus.text = pending ? Bootstrap.StatusText : (touch ? "" : "Локальная локация · Esc — закрыть");
            Place(_menuStatus.rectTransform, 0f, 0f, 1f, 0f,
                new Vector2(side, 6f) * unit, new Vector2(-side, touch ? 38f : 34f) * unit);
        }

        private void RefreshAudioLabel()
        {
            if (_audioButtonLabel == null) return;
            RoaAudio audio = RoaAudio.Active;
            _audioButtonLabel.text = audio == null ? "Звук: —"
                : audio.Muted ? "Звук: выключен"
                : "Звук: " + audio.VolumePercent + "%";
        }
        /// <summary>#graphics-window: пресеты, текущий режим, строки параметров.</summary>
        private void BuildGraphics()
        {
            RectTransform panel = Panel("GraphicsWindow", new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(480f, 420f));
            panel.pivot = new Vector2(0.5f, 0.5f);
            _graphics = panel.gameObject;
            PanelTitle(panel, "Настройки графики", () => Bootstrap.MenuOpenGraphics(false));

            string[] names = QualitySettings.names;
            int count = Mathf.Max(1, names.Length);
            float width = (480f - 24f - 8f * (count - 1)) / count;
            _presetButtons.Clear();
            for (int i = 0; i < names.Length; i++)
            {
                int index = i;
                Button button = UiButton("Preset:" + names[i], panel, RoaGameBootstrap.MenuQualityLabel(names[i]), 11,
                    () => { RoaGameBootstrap.MenuSetQuality(index); _refreshAt = 0f; });
                var rect = (RectTransform)button.transform;
                rect.anchorMin = rect.anchorMax = new Vector2(0f, 1f);
                rect.pivot = new Vector2(0f, 1f);
                rect.anchoredPosition = new Vector2(12f + i * (width + 8f), -48f);
                rect.sizeDelta = new Vector2(width, 34f);
                _presetButtons.Add(button);
            }

            _graphicsCurrent = Label("Current", panel, 12, TextAnchor.MiddleLeft, TitleInk);
            Place(_graphicsCurrent.rectTransform, 0f, 1f, 1f, 1f, new Vector2(12f, -112f), new Vector2(-12f, -90f));

            string[] rowKeys = { "scale", "shadows", "fog", "culling", "aa", "textures", "screen" };
            string[] rowLabels = { "Разрешение рендера", "Тени", "Туман войны", "Дальность статики", "Сглаживание", "Текстуры", "Экран" };
            for (int i = 0; i < rowKeys.Length; i++)
            {
                RectTransform row = Child("Row:" + rowKeys[i], panel);
                Place(row, 0f, 1f, 1f, 1f, new Vector2(12f, -118f - i * 34f - 28f), new Vector2(-12f, -118f - i * 34f));
                row.gameObject.AddComponent<Image>().color = new Color(0f, 0f, 0f, 0.2f);
                Outline outline = row.gameObject.AddComponent<Outline>();
                outline.effectColor = RowBorder;
                outline.effectDistance = new Vector2(1f, -1f);
                Text key = Label("Key", row, 11, TextAnchor.MiddleLeft, RowValue, FontStyle.Bold);
                key.text = rowLabels[i];
                Stretch(key.rectTransform, 8f);
                Text value = Label("Value", row, 11, TextAnchor.MiddleRight, BodyInk);
                Stretch(value.rectTransform, 8f);
                _graphicsRows[rowKeys[i]] = value;
            }

            // Строка «Экран» кликабельна на ПК — полноэкранный режим, как ⛶ в web.
            if (!Application.isMobilePlatform)
            {
                var fullscreen = _graphicsRows["screen"].transform.parent.gameObject.AddComponent<Button>();
                fullscreen.onClick.AddListener(() => { Screen.fullScreen = !Screen.fullScreen; _refreshAt = 0f; });
            }

            Text note = Label("Note", panel, 10, TextAnchor.UpperLeft, NoteInk);
            note.horizontalOverflow = HorizontalWrapMode.Wrap;
            note.text = "Пресет управляет тенями, дальностью, освещением, сглаживанием и качеством текстур URP. Настройки применяются сразу и запоминаются. Esc — закрыть.";
            Place(note.rectTransform, 0f, 0f, 1f, 0f, new Vector2(12f, 8f), new Vector2(-12f, 48f));
        }

        private void RefreshGraphics()
        {
            string[] names = QualitySettings.names;
            int level = QualitySettings.GetQualityLevel();
            for (int i = 0; i < _presetButtons.Count; i++)
            {
                bool active = i == level;
                _presetButtons[i].GetComponent<Image>().color = active ? ActiveBg : ButtonBg;
                _presetButtons[i].GetComponent<Outline>().effectColor = active ? new Color(0.941f, 0.776f, 0.357f, 1f) : ButtonBorder;
                _presetButtons[i].GetComponentInChildren<Text>().color = active ? ActiveInk : ButtonInk;
            }
            _graphicsCurrent.text = "Текущий режим: " + (level < names.Length ? RoaGameBootstrap.MenuQualityLabel(names[level]) : "—");

            var urp = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
            _graphicsRows["scale"].text = urp != null
                ? Mathf.RoundToInt(urp.renderScale * 100f) + "% · " + Screen.width + "×" + Screen.height
                : Screen.width + "×" + Screen.height;
            _graphicsRows["shadows"].text = urp != null
                ? (urp.supportsMainLightShadows && urp.shadowDistance > 0f ? "вкл · " + Mathf.RoundToInt(urp.shadowDistance) + " м" : "выкл")
                : (QualitySettings.shadows == UnityEngine.ShadowQuality.Disable ? "выкл" : "вкл");
            RoaFogOfWar fog = FindAnyObjectByType<RoaFogOfWar>();
            _graphicsRows["fog"].text = fog == null ? "—" : (fog.ShowVisualFog ? "вкл · обзор " + fog.Radius + " кл." : "только видимость · обзор " + fog.Radius + " кл.");
            _graphicsRows["culling"].text = QualitySettings.lodBias.ToString("0.0") + "× LOD";
            _graphicsRows["aa"].text = urp != null && urp.msaaSampleCount > 1 ? "MSAA " + urp.msaaSampleCount + "×" : "выкл";
            _graphicsRows["textures"].text = QualitySettings.globalTextureMipmapLimit == 0 ? "полные"
                : "1/" + (1 << QualitySettings.globalTextureMipmapLimit);
            _graphicsRows["screen"].text = Application.isMobilePlatform ? "мобильный"
                : (Screen.fullScreen ? "полный экран · нажмите для окна" : "окно · нажмите для полного экрана");
        }

        /// <summary>#tutorial-window: разделы h4 + p.</summary>
        private void BuildTutorial()
        {
            RectTransform panel = Panel("TutorialWindow", new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(560f, 580f));
            panel.pivot = new Vector2(0.5f, 0.5f);
            _tutorial = panel.gameObject;
            PanelTitle(panel, "Обучение", () => Bootstrap.MenuOpenTutorial(false));

            RectTransform scrollArea = Child("Scroll", panel);
            Place(scrollArea, 0f, 0f, 1f, 1f, new Vector2(14f, 38f), new Vector2(-14f, -48f));
            var scroll = scrollArea.gameObject.AddComponent<ScrollRect>();
            scroll.horizontal = false;
            RoaUiScroll.Configure(scroll);
            scrollArea.gameObject.AddComponent<RectMask2D>();
            RectTransform list = Child("List", scrollArea);
            list.anchorMin = new Vector2(0f, 1f);
            list.anchorMax = new Vector2(1f, 1f);
            list.pivot = new Vector2(0f, 1f);
            list.sizeDelta = Vector2.zero;
            var layout = list.gameObject.AddComponent<VerticalLayoutGroup>();
            layout.spacing = 4f;
            layout.childForceExpandHeight = false;
            layout.childControlHeight = true;
            list.gameObject.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            scroll.content = list;

            BuildTutorialControls(list);

            string[][] sections =
            {
                new[] { "Передвижение", "ПК: WASD, мышь — направление взгляда, Ctrl/C — присесть, колесо — масштаб. Телефон: левое касание создаёт плавающий стик, правый палец — прицел и стрельба удержанием." },
                new[] { "Транспорт", "Мопед, мотоцикл, пикап или грузовик надевают в слот «Транспорт» на странице «Персонаж». B (на телефоне — ЕХАТЬ) вызывает его и отпускает. Мотоцикл самый быстрый, грузовик везёт больше всех; надетый транспорт прибавляет к переносимому весу. За рулём не стреляют, а удар высаживает." },
                new[] { "Бой", "ЛКМ или ОГОНЬ атакует выбранную точку/цель. R — перезарядка, X — режим оружия. Урон, ОД, магазин и попадание всегда подтверждает сервер." },
                new[] { "Взаимодействие", "Короткое E открывает разговор, торговлю, хранилище, контейнер, ресурс, станок, доску работ или переход между локациями. Удержание E открывает круг быстрых слотов; клавиши 1–6 используют слот сразу." },
                new[] { "ПУТНИК", "Tab — состояние, I — инвентарь, K — навыки, P — крафт, Esc — закрыть. M — карта локации, нажатие колеса мыши — бросить болт. В инвентаре вкладки категорий и сортировка; кнопка «быстро» назначает предмет в быстрый слот." },
                new[] { "HUD", "Имя, здоровье, опыт, миникарта и панель действий всегда видны во время игры. В игровом меню можно включить «Редактировать HUD» и перетащить панели; «Сбросить HUD» возвращает раскладку." },
                new[] { "Зоны и ворота", "Мир — сетка зон. Ворота на краю зоны ведут в соседнюю, золотая полоса на краю поселения — в его зону. Кнопка «КАРТА МИРА» у миникарты показывает, где вы. Проводник в городе фракции бесплатно ведёт в другой город, но только налегке: без экипировки и с пустым рюкзаком." },
                new[] { "Активности", "Задания берут на доске работ. В локации следуйте золотым целям; после основной задачи доберитесь до зелёной «ЭВАКУАЦИИ». Результат и начисленную награду подтверждает сервер." }
            };
            foreach (string[] section in sections)
            {
                Text h4 = Label("H4", list, 13, TextAnchor.UpperLeft, TitleInk, FontStyle.Bold);
                h4.text = section[0];
                h4.gameObject.AddComponent<LayoutElement>().preferredHeight = 24f;
                Text p = Label("P", list, 12, TextAnchor.UpperLeft, BodyInk);
                p.horizontalOverflow = HorizontalWrapMode.Wrap;
                p.text = section[1];
                p.gameObject.AddComponent<LayoutElement>().preferredHeight = 18f * Mathf.Max(1, Mathf.CeilToInt(section[1].Length / 78f)) + 6f;
            }

            Text hint = Label("Hint", panel, 10, TextAnchor.MiddleLeft, NoteInk);
            hint.text = "F1 / Esc — закрыть";
            Place(hint.rectTransform, 0f, 0f, 1f, 0f, new Vector2(14f, 6f), new Vector2(-202f, 30f));
            Button restartCoach = UiButton("RestartFirstRunCoach", panel, "Повторить первый выход", 10,
                () => Bootstrap.MenuRestartFirstRunCoach());
            Place((RectTransform)restartCoach.transform, 1f, 0f, 1f, 0f,
                new Vector2(-194f, 6f), new Vector2(-14f, 30f));
        }

        private static void BuildTutorialControls(RectTransform list)
        {
            GameObject rowPrefab = Resources.Load<GameObject>(
                "ApocalypseHud/AssetDemo_Apocalypse_Input_ControlSet_01");
            GameObject keyPrefab = Resources.Load<GameObject>(
                "ApocalypseHud/Input_Apocalypse_Hotkey_01");
            if (rowPrefab == null || keyPrefab == null) return;

            Text heading = Label("ControlsHeading", list, 16,
                TextAnchor.MiddleCenter, TitleInk, FontStyle.Bold);
            heading.text = "УПРАВЛЕНИЕ · КЛАВИАТУРА И МЫШЬ";
            heading.gameObject.AddComponent<LayoutElement>().preferredHeight = 34f;

            string[][] bindings =
            {
                new[] { "W", "A", "S", "D", "Передвижение" },
                new[] { "МЫШЬ", "Прицеливание" },
                new[] { "ЛКМ", "Атака" },
                new[] { "E", "Взаимодействие · удержать: круг предметов" },
                new[] { "1–6", "Использовать быстрый слот" },
                new[] { "R", "Перезарядка" },
                new[] { "X", "Смена режима оружия" },
                new[] { "TAB", "ПУТНИК" },
                new[] { "I", "K", "P", "Инвентарь · навыки · крафт" },
                new[] { "M", "Карта локации" },
                new[] { "ENTER", "Открыть чат · Esc закрыть" },
                new[] { "F1", "ESC", "Обучение · закрыть окно" }
            };
            foreach (string[] binding in bindings)
            {
                RectTransform wrapper = Child("ControlRow", list);
                wrapper.gameObject.AddComponent<LayoutElement>().preferredHeight = 46f;
                GameObject instance = Object.Instantiate(rowPrefab, wrapper, false);
                instance.name = "ApocalypseControlSet";
                RectTransform row = (RectTransform)instance.transform;
                row.anchorMin = row.anchorMax = new Vector2(0f, 1f);
                row.pivot = new Vector2(0f, 1f);
                row.anchoredPosition = Vector2.zero;
                row.localScale = Vector3.one * 0.43f;

                Transform sampleIcon = row.Find("Input_Buttons/ICON");
                if (sampleIcon != null) sampleIcon.gameObject.SetActive(false);
                Transform sampleLabel = row.Find("Label_Input");
                if (sampleLabel != null)
                {
                    Behaviour sampleText = sampleLabel.GetComponent("TextMeshProUGUI") as Behaviour;
                    if (sampleText != null) sampleText.enabled = false;
                }
                Text action = Label("LiveAction", row, 31,
                    TextAnchor.MiddleLeft, BodyInk);
                action.text = binding[binding.Length - 1];
                action.rectTransform.anchorMin = new Vector2(0.5f, 0f);
                action.rectTransform.anchorMax = new Vector2(1f, 1f);
                action.rectTransform.offsetMin = new Vector2(18f, 0f);
                action.rectTransform.offsetMax = new Vector2(-10f, 0f);

                RectTransform keys = row.Find("Input_Buttons") as RectTransform;
                for (int i = 0; i < binding.Length - 1; i++)
                {
                    GameObject key = Object.Instantiate(keyPrefab, keys, false);
                    key.name = "Key_" + binding[i];
                    RectTransform keyRect = (RectTransform)key.transform;
                    keyRect.sizeDelta = new Vector2(80f, 80f);
                    HorizontalLayoutGroup innerLayout = key.GetComponent<HorizontalLayoutGroup>();
                    if (innerLayout != null) innerLayout.enabled = false;
                    ContentSizeFitter fitter = key.GetComponent<ContentSizeFitter>();
                    if (fitter != null) fitter.enabled = false;
                    foreach (Graphic graphic in key.GetComponentsInChildren<Graphic>(true))
                        if (!(graphic is Image)) graphic.enabled = false;
                    Transform icon = key.transform.Find("Icon");
                    if (icon != null) icon.gameObject.SetActive(false);
                    Text label = Label("LiveKey", keyRect,
                        binding[i].Length > 3 ? 23 : 34,
                        TextAnchor.MiddleCenter, Color.white, FontStyle.Bold);
                    label.text = binding[i];
                    Stretch(label.rectTransform, 0f);
                }
            }
        }

        /// <summary>Тулбар редактирования HUD внизу экрана.</summary>
        private void BuildHudToolbar()
        {
            RectTransform panel = Panel("HudToolbar", new Vector2(0.5f, 1f), new Vector2(0f, -12f), new Vector2(460f, 84f));
            panel.pivot = new Vector2(0.5f, 1f);
            _hudToolbar = panel.gameObject;
            Text text = Label("Text", panel, 11, TextAnchor.UpperLeft, BodyInk);
            text.text = "Перетаскивайте золотые рамки. Игровое управление отключено.";
            Place(text.rectTransform, 0f, 1f, 1f, 1f, new Vector2(12f, -30f), new Vector2(-12f, -8f));
            Button save = UiButton("SaveHud", panel, "Сохранить HUD", 12, () => Bootstrap.MenuEndHudEdit());
            Place((RectTransform)save.transform, 0f, 0f, 0.5f, 0f, new Vector2(12f, 10f), new Vector2(-4f, 44f));
            Button reset = UiButton("ResetHudPositions", panel, "Сбросить позиции", 12, () => Bootstrap.MenuResetHud());
            Place((RectTransform)reset.transform, 0.5f, 0f, 1f, 0f, new Vector2(4f, 10f), new Vector2(-12f, 44f));
        }

        // --- Утилиты ---------------------------------------------------------

        private RectTransform Panel(string name, Vector2 anchor, Vector2 position, Vector2 size, bool fieldMenu = false)
        {
            RectTransform panel = Child(name, _root);
            panel.anchorMin = panel.anchorMax = anchor;
            panel.pivot = anchor;
            panel.anchoredPosition = position;
            panel.sizeDelta = size;
            Image surface = panel.gameObject.AddComponent<Image>();
            surface.color = PanelBg;
            if (fieldMenu)
            {
                surface.sprite = RoaUiPalette.Plate();
                surface.type = Image.Type.Sliced;
                surface.color = RoaUiPalette.CanvasBg;
            }
            else RoaApocalypseUiKit.StyleWindow(surface, true);
            Outline outline = panel.gameObject.AddComponent<Outline>();
            outline.effectColor = fieldMenu ? RoaUiPalette.PanelBorder : PanelBorder;
            outline.effectDistance = new Vector2(1f, -1f);
            panel.gameObject.SetActive(false);
            return panel;
        }

        /// <summary>.panel-title: заголовок капсом слева, «Закрыть» справа.</summary>
        private void PanelTitle(RectTransform panel, string caption, System.Action onClose)
        {
            Text title = Label("Title", panel, 11, TextAnchor.MiddleLeft, TitleInk, FontStyle.Bold);
            title.text = caption.ToUpperInvariant();
            Place(title.rectTransform, 0f, 1f, 1f, 1f, new Vector2(12f, -38f), new Vector2(-100f, -10f));
            Button close = UiButton("Close", panel, "Закрыть", 11, onClose);
            var rect = (RectTransform)close.transform;
            rect.anchorMin = rect.anchorMax = new Vector2(1f, 1f);
            rect.pivot = new Vector2(1f, 1f);
            rect.anchoredPosition = new Vector2(-10f, -10f);
            rect.sizeDelta = new Vector2(80f, 26f);
        }

        private static Button UiButton(string name, RectTransform parent, string caption, int size, System.Action onClick)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent, false);
            var image = go.AddComponent<Image>();
            image.color = ButtonBg;
            Outline outline = go.AddComponent<Outline>();
            outline.effectColor = ButtonBorder;
            outline.effectDistance = new Vector2(1f, -1f);
            var button = go.AddComponent<Button>();
            button.targetGraphic = image;
            if (caption != null)
            {
                Text label = Label("Label", (RectTransform)go.transform, size, TextAnchor.MiddleCenter, ButtonInk);
                Stretch(label.rectTransform, 8f);
                label.text = caption;
            }
            button.onClick.AddListener(() => onClick());
            return button;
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

        private static void Place(RectTransform rect, float minX, float minY, float maxX, float maxY,
                                  Vector2 offsetMin, Vector2 offsetMax)
        {
            rect.anchorMin = new Vector2(minX, minY);
            rect.anchorMax = new Vector2(maxX, maxY);
            rect.offsetMin = offsetMin;
            rect.offsetMax = offsetMax;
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
    }
}
