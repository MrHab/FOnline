using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Net;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace RealmOfAshes.Game
{
    /// <summary>
    /// Терминал PIP-ASH — окно инвентаря и Pip-Boy в структуре web-клиента
    /// (#inventory-window в index.html:55): латунная рамка, фосфорный экран,
    /// сводка WG/HP/AP/DT/Caps/СИЛА, страницы и ряд вкладок снизу.
    ///
    /// Клавиши: TAB и I — персонаж и инвентарь, K — навыки, P — крафт
    /// (B — транспорт, его ведёт RoaVehicleController). Данные и действия остаются в RoaInventory и RoaPipboy —
    /// этот класс только рисует их в новом виде; старые IMGUI-окна выключены
    /// флагом CanvasDriven, как это уже сделано с HUD.
    ///
    /// Разделы, ещё не перенесённые из web, показывают честную заглушку,
    /// а не пустую страницу: игрок должен видеть, что раздел существует.
    /// </summary>
    public sealed partial class RoaPipboyCanvas : MonoBehaviour
    {
        public enum Page { Status, Items, Skills, Perks, Craft, Quests, Friends, Clan, Base, Radio }

        private static readonly Color ScreenInk = RoaUiPalette.InkPrimary;
        private static readonly Color ScreenInkDim = RoaUiPalette.InkLabel;
        private static readonly Color ScreenBg = RoaUiPalette.CanvasBg;
        private static readonly Color ScreenBorder = RoaUiPalette.PanelBorder;
        private static readonly Color FrameBg = new Color32(12, 18, 20, 255);
        private static readonly Color FrameBorder = new Color32(74, 89, 91, 255);
        private static readonly Color CardBg = RoaUiPalette.TileBg;
        private static readonly Color CardSelected = RoaUiPalette.TileSelected;
        private static readonly Color AccentWarm = RoaUiPalette.Accent;

        public RoaInventory Inventory;
        public RoaPipboy Pipboy;
        public RoaHud Hud;
        public RoaSocketClient Socket;
        public RoaCombat Combat;
        public RealmOfAshes.World.RoaLocationLoader Loader;
        public RoaPlayerController Player;
        public RoaInteraction Interaction;
        public RoaPersonalBaseCanvas PersonalBaseCanvas;
        public RoaFogOfWar Fog;
        public bool InputEnabled = true;

        public bool IsOpen { get { return _root != null && _root.activeSelf; } }
        public Page ActivePage { get { return _page; } }

        private Canvas _canvas;
        private GameObject _root;
        private RectTransform _frameRect;
        private CanvasScaler _frameScaler;
        private bool _compactCanvasRaster;
        private CanvasScaler.ScaleMode _frameScaleMode;
        private float _frameScaleFactor;
        private RectTransform _screenRect, _pageArea, _pageTabs, _pageTabsViewport, _categoryViewport;
        private RectTransform _compactViews, _compactEquipmentViewport, _compactQuickPanel;
        private readonly List<Button> _compactViewButtons = new List<Button>();
        private Text _compactQuickMessage;
        private int _compactView;
        private Vector2 _layoutPixels;
        private readonly Dictionary<RectTransform, RectPose> _desktopLayout = new Dictionary<RectTransform, RectPose>();
        private readonly Dictionary<Text, int> _desktopFontSizes = new Dictionary<Text, int>();
        private struct RectPose
        {
            public Vector2 Min, Max, Pivot, Position, Size;
            public RectPose(RectTransform rect)
            { Min = rect.anchorMin; Max = rect.anchorMax; Pivot = rect.pivot; Position = rect.anchoredPosition; Size = rect.sizeDelta; }
            public void Restore(RectTransform rect)
            { rect.anchorMin = Min; rect.anchorMax = Max; rect.pivot = Pivot; rect.sizeDelta = Size; rect.anchoredPosition = Position; }
        }
        private Page _page = Page.Items;

        private Text _locationLine;
        private Text _topline;
        private readonly Dictionary<Page, GameObject> _pages = new Dictionary<Page, GameObject>();
        private readonly Dictionary<Page, Button> _tabs = new Dictionary<Page, Button>();
        private readonly Dictionary<Page, Text> _tabLabels = new Dictionary<Page, Text>();

        // ITEMS
        private Text _carryLine;
        public RoaQuickbar Quickbar;
        private Text _itemsPanelName;
        private Text _itemsPanelSlots;
        private readonly List<(Button button, Text label)> _quickSlots = new List<(Button, Text)>();
        private RectTransform _itemsGrid;
        private Text _itemsStatus;
        private string _selectedItemId = string.Empty;
        /// <summary>Выбранный в ПУТНИКе предмет — его же выставляет аукционер базы.</summary>
        public string SelectedItemId { get { return _selectedItemId; } }
        // Выбрана плитка, а не вид предмета: надетый пистолет и такой же запасной
        // в сумке — две разные вещи с разными действиями.
        private string _selectedTileKey = string.Empty;
        private string _selectedRuntimeId = string.Empty;
        private string _selectedSlot = string.Empty;
        private readonly List<GameObject> _itemCards = new List<GameObject>();
        private readonly Dictionary<string, ItemCardView> _itemCardViews = new Dictionary<string, ItemCardView>(StringComparer.Ordinal);
        private int _itemCardCatalogRevision;
        private readonly HashSet<string> _currentItemCardKeys = new HashSet<string>(StringComparer.Ordinal);
        private readonly List<string> _removedItemCardKeys = new List<string>();

        private sealed class ItemCardView
        {
            public GameObject Root;
            public ItemTile Tile;
            public Image Background;
            public Text Condition, Weight, Corner, QuickLabel;
            public Text Meta, Name;
            public RectTransform Art;
            public Vector2 ArtSourceSize = Vector2.one;
            public RectTransform Quick;
            public Image ConditionBar;
            public float ConditionPercent;
            public int QuickIndex = -2;
            public bool Initialized, Selected;
            public ItemCardHover Hover;
        }

        // Only hover interfaces: scrolling and dragging still reach the grid's ScrollRect.
        private sealed class ItemCardHover : MonoBehaviour, IPointerEnterHandler, IPointerExitHandler
        {
            public RoaPipboyCanvas Owner;
            public ItemCardView Card;
            private bool _hovered;
            private string _shownItem, _shownExtra;
            public void OnPointerEnter(PointerEventData eventData) { _hovered = true; Refresh(true); }
            public void OnPointerExit(PointerEventData eventData) { _hovered = false; RoaItemPopups.Instance?.HideFrom(gameObject); }
            private void OnDisable() { OnPointerExit(null); }
            public void Refresh(bool force = false)
            {
                if (!_hovered || Owner == null || Card == null) return;
                string extra = Owner.ItemExtraStat(Card.Tile.BaseId, Card.Condition != null ? Card.ConditionPercent : -1f);
                if (!force && _shownItem == Card.Tile.BaseId && _shownExtra == extra) return;
                _shownItem = Card.Tile.BaseId; _shownExtra = extra;
                RoaItemPopups.Instance?.ShowItemFrom(gameObject, Card.Tile.BaseId, extra);
            }
        }

        // Equipment must allow a drag to reach the compact equipment ScrollRect.
        private sealed class EquipCellHover : MonoBehaviour, IPointerEnterHandler, IPointerExitHandler
        {
            public RoaPipboyCanvas Owner;
            public string Slot;
            public void OnPointerEnter(PointerEventData eventData)
            {
                if (Owner.Inventory != null && Owner.Inventory.EquipmentSlots.TryGetValue(Slot, out string id)
                    && !string.IsNullOrEmpty(id))
                    RoaItemPopups.Instance?.ShowItemFrom(gameObject, RoaArmorData.BaseId(id), Owner.ItemExtraStat(RoaArmorData.BaseId(id)));
            }
            public void OnPointerExit(PointerEventData eventData) { RoaItemPopups.Instance?.HideFrom(gameObject); }
            private void OnDisable() { OnPointerExit(null); }
        }

        /// <summary>
        /// Плитка сетки предметов. Надетая вещь — всегда своя плитка; экипировка из
        /// сумки лежит по одной; стопкой остаются только расходники и материалы.
        /// </summary>
        private struct ItemTile
        {
            /// <summary>"eq:{слот}" для надетого, "bag:{baseId}:{номер}" для сумки.</summary>
            public string Key;
            public string BaseId;
            /// <summary>Экземпляр для запроса серверу; у стопки и брони — базовый id.</summary>
            public string RuntimeId;
            /// <summary>Слот, в котором вещь надета; у вещи из сумки пусто.</summary>
            public string Slot;
            public int Qty;
            public bool Equipped { get { return !string.IsNullOrEmpty(Slot); } }
        }
        // Категории и сортировка — как itemCategoryFilters / sortModes в web.
        private RectTransform _categoryTabs;
        private readonly Dictionary<string, Button> _categoryButtons = new Dictionary<string, Button>();
        private string _activeCategory = "all";
        private string _sortMode = "type";
        private Text _sortLabel;
        private Text _categoryEmpty;
        private Button _equipButton;
        private Button _useButton;
        private Button _dropButton;
        private Text _equipLabel;
        private Text _selectedTitle;
        private Button[] _itemActionButtons;
        private int _compactActionMask = -1;
        private int _compactActionColumns;

        // CRAFT
        private RectTransform _craftList;
        private Text _craftStatus;
        private RectTransform _craftScroll;
        private float _craftStatusWidth = -1f;
        private Button _craftFocus;
        private Text _craftFocusLabel;
        private readonly List<GameObject> _craftRows = new List<GameObject>();

        private sealed class CraftPageState
        {
            public readonly List<(RoaCraftRecipe Recipe, string StationId, int Fee, int? FocusCost, bool Pending, bool TierOpen, bool Ready)> Cards = new();
            public readonly List<bool> Ingredients = new();
            public RectTransform List;
            public float Width;
            public int ItemCatalogRevision;

            public bool Matches(CraftPageState other)
            {
                return List == other.List && Width == other.Width && ItemCatalogRevision == other.ItemCatalogRevision
                    && Cards.SequenceEqual(other.Cards)
                    && Ingredients.SequenceEqual(other.Ingredients);
            }
        }

        private CraftPageState _drawnCraft = new();
        private CraftPageState _nextCraft = new();
        private readonly Dictionary<string, string> _craftStations = new();

        private readonly HashSet<string> _pendingRecipes = new HashSet<string>();

        // QUESTS / FRIENDS / CLAN / RADIO
        private RectTransform _questsList;
        private RectTransform _friendsList;
        private RectTransform _clanList;
        private RectTransform _radioList;
        private Text _socialStatus;
        private InputField _clanNameInput;
        private readonly List<GameObject> _questRows = new List<GameObject>();
        private readonly List<GameObject> _friendRows = new List<GameObject>();
        private readonly List<GameObject> _clanRows = new List<GameObject>();
        private readonly List<GameObject> _radioRows = new List<GameObject>();

        // STATUS / SKILLS / PERKS
        private RectTransform _skillsList;
        private RectTransform _perksList;
        private Text _progressionStatus;
        private readonly List<GameObject> _skillRows = new List<GameObject>();
        private readonly List<GameObject> _perkRows = new List<GameObject>();

        private float _refreshAt;

        private static readonly (Page page, string label)[] TabOrder =
        {
            (Page.Items, "Персонаж"), (Page.Skills, "Навыки"),
            (Page.Perks, "Перки"), (Page.Craft, "Крафт"), (Page.Quests, "Журнал"),
            (Page.Friends, "Друзья"),
            (Page.Clan, "Клан"), (Page.Base, "Укрытие"), (Page.Radio, "Радио")
        };

        private void Update()
        {
            if (!InputEnabled || Socket == null || Socket.Phase != RoaSocketClient.ConnectionPhase.Joined)
            {
                if (IsOpen) Close();
                return;
            }

            // Escape закрывает окно всегда, даже из поля ввода: иначе набранное имя
            // клана запирало бы игрока в терминале.
            if (IsOpen && Input.GetKeyDown(KeyCode.Escape))
            {
                if (Interaction != null && Interaction.QuantityOpen) Interaction.QuantityCancel();
                else Close();
                return;
            }

            // Во время набора текста буквы принадлежат полю ввода, а не терминалу.
            if (TypingInInputField()) return;

            // Tab и I — экран персонажа, K — навыки, P — крафт. Повторное нажатие
            // своей клавиши закрывает. Клавишу B занимает транспорт (RoaVehicleController),
            // болт бросают нажатием колеса мыши.
            if (Input.GetKeyDown(KeyCode.Tab)) TogglePage(Page.Items);
            else if (Input.GetKeyDown(KeyCode.I)) TogglePage(Page.Items);
            else if (Input.GetKeyDown(KeyCode.K)) TogglePage(Page.Skills);
            else if (Input.GetKeyDown(KeyCode.P)) TogglePage(Page.Craft);

            if (!IsOpen) return;
            FitFrameToViewport();

            // Rebuilding a page during a press destroys the Button that received
            // pointer-down; EventSystem then has nothing to click on release.
            if (Time.unscaledTime >= _refreshAt && !RoaUiPointerGesture.Active)
            {
                _refreshAt = Time.unscaledTime + 0.25f;
                Refresh();
            }
        }

        /// <summary>
        /// Фокус стоит в поле ввода: имя клана, поиск перка. Пока игрок печатает,
        /// буквы принадлежат полю, иначе «wasd» уводил персонажа гулять, а «i» и «p»
        /// переключали страницы прямо посреди слова.
        /// </summary>
        public static bool TypingInInputField()
        {
            EventSystem events = EventSystem.current;
            GameObject focus = events != null ? events.currentSelectedGameObject : null;
            if (focus == null) return false;
            var field = focus.GetComponent<InputField>();
            if (field != null && field.isFocused) return true;
            var tmpField = focus.GetComponent<TMPro.TMP_InputField>();
            return tmpField != null && tmpField.isFocused;
        }

        public void TogglePage(Page page)
        {
            if (IsOpen && _page == Resolve(page)) { Close(); return; }
            Open(page);
        }

        /// <summary>
        /// Отдельной страницы «Статус» больше нет: экипировка, характеристики и
        /// состояние живут на экране персонажа. Член перечисления остаётся —
        /// на него ссылается мобильная панель (RoaMobileControls.cs:445), и её
        /// кнопка обязана открывать что-то осмысленное, а не пустоту.
        /// </summary>
        private static Page Resolve(Page page)
        {
            return page == Page.Status ? Page.Items : page;
        }

        public void Open(Page page)
        {
            // Терминал — окно: карта локации, карта мира и верстак при этом закрываются.
            RoaGameBootstrap.FocusGameplayWindow(this);
            EnsureBuilt();
            _page = Resolve(page);
            _root.SetActive(true);
            ApplyPage();
            Canvas.ForceUpdateCanvases();
            FitFrameToViewport();
            Canvas.ForceUpdateCanvases();
            Refresh();
            if (_compactLayout == true && _tabs.TryGetValue(_page, out Button tab))
            {
                // A keyboard shortcut or a HUD button can open a page beyond the visible rail.
                var bounds = RectTransformUtility.CalculateRelativeRectTransformBounds(_pageTabsViewport, tab.transform);
                Rect visible = _pageTabsViewport.rect;
                float shift = Mathf.Min(0, bounds.min.x - visible.xMin) + Mathf.Max(0, bounds.max.x - visible.xMax);
                float travel = _pageTabs.rect.width - visible.width;
                if (travel > 0 && Mathf.Abs(shift) > .5f)
                {
                    var scroll = _pageTabsViewport.GetComponent<ScrollRect>();
                    scroll.StopMovement();
                    scroll.horizontalNormalizedPosition = Mathf.Clamp01(scroll.horizontalNormalizedPosition + shift / travel);
                }
            }
        }

        /// <summary>
        /// Рама шире экрана-предшественника: на 16:9 множитель выходит ровно 1.00,
        /// то есть терминал наконец рисуется пиксель в пиксель. Со старыми 980x800
        /// он всегда ужимался до 0.9875 и мылил подписи в 9-10 пунктов.
        /// </summary>
        public const float FrameWidth = 1344f;
        public const float FrameHeight = 780f;

        private void FitFrameToViewport()
        {
            if (_frameRect == null || _canvas == null) return;
            // CanvasScaler's logical width is larger than a landscape phone.
            // Use the actual camera/overlay pixel viewport, including capture RTs.
            Vector2 pixels = RoaUiViewport.Read(_canvas, out float pixelsPerCssPixel);
            if (pixels.x <= 0 || pixels.y <= 0) return;
            bool compact = pixels.x < 1000f || pixels.y < 550f;
            ApplyFrameRasterScale(compact, pixelsPerCssPixel);
            Rect viewport = ((RectTransform)_canvas.transform).rect;
            bool changed = !_compactLayout.HasValue || _compactLayout.Value != compact || _layoutPixels != pixels;
            if (changed)
            {
                ApplyCompactLayout(compact);
                _layoutPixels = pixels;
                _screenRect.Find("TitleRow/Contours").gameObject.SetActive(!compact || pixels.x >= 640f);
                if (compact) LayoutCompactInventory(pixels);
            }
            if (compact)
            {
                _frameRect.sizeDelta = new Vector2(Mathf.Max(240f, pixels.x - 12f), Mathf.Max(240f, pixels.y - 12f));
                _frameRect.localScale = Vector3.one;
                return;
            }
            _frameRect.sizeDelta = new Vector2(FrameWidth, FrameHeight);
            Vector2 frame = new Vector2(FrameWidth, FrameHeight);
            float fit = Mathf.Min(1f, (viewport.width - 20f) / Mathf.Max(1f, frame.x),
                                      (viewport.height - 20f) / Mathf.Max(1f, frame.y));
            _frameRect.localScale = Vector3.one * Mathf.Max(0.1f, fit);
        }

        private void ApplyFrameRasterScale(bool compact, float pixelsPerCssPixel)
        {
            if (_frameScaler == null) _frameScaler = _canvas.GetComponent<CanvasScaler>();
            bool changed = false;
            if (compact)
            {
                if (!_compactCanvasRaster)
                {
                    _frameScaleMode = _frameScaler.uiScaleMode;
                    _frameScaleFactor = _frameScaler.scaleFactor;
                    _compactCanvasRaster = true;
                    changed = true;
                }
                if (_frameScaler.uiScaleMode != CanvasScaler.ScaleMode.ConstantPixelSize)
                {
                    _frameScaler.uiScaleMode = CanvasScaler.ScaleMode.ConstantPixelSize;
                    changed = true;
                }
                if (!Mathf.Approximately(_frameScaler.scaleFactor, pixelsPerCssPixel))
                {
                    _frameScaler.scaleFactor = pixelsPerCssPixel;
                    changed = true;
                }
                // Dynamic uGUI Text rasterizes at Canvas.scaleFactor. Scaling
                // only Frame afterwards enlarges undersampled glyphs.
                if (!Mathf.Approximately(_canvas.scaleFactor, pixelsPerCssPixel))
                {
                    _canvas.scaleFactor = pixelsPerCssPixel;
                    changed = true;
                }
            }
            else if (_compactCanvasRaster)
            {
                _frameScaler.uiScaleMode = _frameScaleMode;
                _frameScaler.scaleFactor = _frameScaleFactor;
                _compactCanvasRaster = false;
                changed = true;
            }
            // Synchronize the scaler before using its logical viewport after a
            // policy/DPR transition. Steady frames do not rebuild the canvas.
            if (changed) Canvas.ForceUpdateCanvases();
        }

        /// <summary>
        /// Телефон: сумка, снаряжение и быстрые слоты открываются отдельно.
        /// Рамка и подписи задаются в реальных пикселях; прежняя раскладка
        /// восстанавливается при возвращении на большой экран.
        /// </summary>
        private void ApplyCompactLayout(bool compact)
        {
            if (_compactLayout.HasValue && _compactLayout.Value == compact) return;
            _compactLayout = compact;
            if (_equipPanel == null || _bagPanel == null) return;
            _sidebarSurface.gameObject.SetActive(!compact);
            _pageTabs.GetComponent<HorizontalLayoutGroup>().enabled = compact;
            if (compact)
            {
                _equipPanel.SetParent(_compactEquipmentViewport, false);
                _quickRow.SetParent(_compactQuickPanel, false);
                _pageTabs.SetParent(_pageTabsViewport, false);
                _categoryTabs.SetParent(_categoryViewport, false);
            }
            else
            {
                _equipPanel.SetParent(_pages[Page.Items].transform, false);
                _quickRow.SetParent(_bagPanel, false);
                _pageTabs.SetParent(_screenRect, false);
                _categoryTabs.SetParent(_bagPanel, false);
                foreach (var entry in _desktopLayout) if (entry.Key != null) entry.Value.Restore(entry.Key);
                foreach (var entry in _desktopFontSizes) if (entry.Key != null) entry.Key.fontSize = entry.Value;
                _equipPanel.gameObject.SetActive(true);
                _bagPanel.gameObject.SetActive(true);
                _bagPanel.Find("Header").gameObject.SetActive(true);
                _topline.transform.parent.gameObject.SetActive(true);
                foreach (Button tab in _tabs.Values) tab.GetComponent<LayoutElement>().enabled = false;
                foreach (Button category in _categoryButtons.Values)
                    category.GetComponent<LayoutElement>().preferredWidth = 10f + category.GetComponentInChildren<Text>().text.Length * 7f;
                _itemsGridLayout.cellSize = new Vector2(126f, 132f);
                _itemsGridLayout.padding = new RectOffset(8, 8, 8, 8);
                _compactActionMask = -1;
                _selectedTitle.verticalOverflow = _itemsStatus.verticalOverflow = VerticalWrapMode.Overflow;
                foreach (var slot in _quickSlots) slot.label.verticalOverflow = VerticalWrapMode.Overflow;
            }
            _compactViews.gameObject.SetActive(compact);
            LayoutPageNavigation(compact);
            _pageTabsViewport.gameObject.SetActive(compact);
            _categoryViewport.gameObject.SetActive(compact);
            _compactEquipmentViewport.gameObject.SetActive(compact && _compactView == 1);
            _compactQuickPanel.gameObject.SetActive(compact && _compactView == 2);
            if (_hintBar != null) _hintBar.gameObject.SetActive(!compact);
            if (_hintTouch != null) _hintTouch.gameObject.SetActive(false);
            foreach (ItemCardView view in _itemCardViews.Values) ApplyItemCardLayout(view, compact);
            _refreshAt = 0f;
        }

        private void MobilePlace(RectTransform rect, float minX, float minY, float maxX, float maxY, Vector2 min, Vector2 max)
        {
            if (!_desktopLayout.ContainsKey(rect)) _desktopLayout.Add(rect, new RectPose(rect));
            Place_(rect, minX, minY, maxX, maxY, min, max);
        }

        private void MobileFont(Text text, int size)
        {
            if (!_desktopFontSizes.ContainsKey(text)) _desktopFontSizes.Add(text, text.fontSize);
            text.fontSize = size;
        }

        private void LayoutCompactInventory(Vector2 pixels)
        {
            MobilePlace(_screenRect, 0, 0, 1, 1, new Vector2(6, 6), new Vector2(-6, -6));
            var title = (RectTransform)_screenRect.Find("TitleRow");
            MobilePlace(title, 0, 1, 1, 1, new Vector2(8, -44), new Vector2(-4, 0));
            MobilePlace((RectTransform)title.Find("Title"), 0, 0, 0, 1, new Vector2(28, 0), new Vector2(120, 0));
            MobileFont(title.Find("Title").GetComponent<Text>(), 18);
            bool wideHeader = pixels.x >= 640f;
            MobilePlace(_locationLine.rectTransform, 0, 0, wideHeader ? .7f : 1f, 1, new Vector2(128, 0),
                new Vector2(wideHeader ? 0f : -48f, 0));
            MobileFont(_locationLine, 12);
            MobilePlace((RectTransform)title.Find("Close"), 1, 0, 1, 1, new Vector2(-44, 0), Vector2.zero);
            _topline.transform.parent.gameObject.SetActive(false);
            MobilePlace(_pageArea, 0, 0, 1, 1, new Vector2(6, 48), new Vector2(-6, -44));
            Place_(_pageTabsViewport, 0, 0, 1, 0, new Vector2(6, 2), new Vector2(-6, 46));
            LayoutRail(_pageTabs, _tabs.Values, true);
            Place_(_compactViews, 0, 1, 1, 1, new Vector2(0, -44), Vector2.zero);
            for (int i = 0; i < _compactViewButtons.Count; i++)
                Place_((RectTransform)_compactViewButtons[i].transform, i / 3f, 0, (i + 1) / 3f, 1, new Vector2(2, 0), new Vector2(-2, -2));
            MobilePlace(_bagPanel, 0, 0, 1, 1, Vector2.zero, new Vector2(0, -46));
            _bagPanel.Find("Header").gameObject.SetActive(false);
            Place_(_categoryViewport, 0, 1, 1, 1, new Vector2(4, -44), new Vector2(-112, 0));
            LayoutRail(_categoryTabs, _categoryButtons.Values, false);
            MobilePlace((RectTransform)_bagPanel.Find("Sort"), 1, 1, 1, 1, new Vector2(-108, -44), new Vector2(-4, 0));
            MobileFont(_sortLabel, 13);
            MobilePlace((RectTransform)_bagPanel.Find("Scroll"), 0, 0, 1, 1, new Vector2(4, 66), new Vector2(-4, -46));
            _itemsGridLayout.cellSize = new Vector2(146, 138);
            _itemsGridLayout.padding = new RectOffset(4, 4, 4, 4);
            var actions = (RectTransform)_bagPanel.Find("Actions");
            MobilePlace(actions, 0, 0, 1, 0, new Vector2(4, 0), new Vector2(-4, 64));
            MobilePlace(_selectedTitle.rectTransform, 0, 1, .6f, 1, new Vector2(2, -20), Vector2.zero);
            MobilePlace(_itemsStatus.rectTransform, .6f, 1, 1, 1, new Vector2(0, -20), new Vector2(-2, 0));
            MobileFont(_selectedTitle, 12); MobileFont(_itemsStatus, 12);
            _selectedTitle.verticalOverflow = _itemsStatus.verticalOverflow = VerticalWrapMode.Truncate;
            foreach (Button action in _itemActionButtons) MobileFont(action.GetComponentInChildren<Text>(), 14);
            LayoutCompactActions(true);
            Place_(_compactQuickPanel, 0, 0, 1, 1, Vector2.zero, new Vector2(0, -46));
            MobilePlace(_quickRow, 0, .5f, 1, .5f, new Vector2(6, -24), new Vector2(-6, 24));
            for (int i = 0; i < _quickSlots.Count; i++)
            {
                MobilePlace((RectTransform)_quickSlots[i].button.transform, i / 6f, 0, (i + 1) / 6f, 1, new Vector2(2, 0), new Vector2(-2, 0));
                MobileFont(_quickSlots[i].label, 14);
                _quickSlots[i].label.verticalOverflow = VerticalWrapMode.Truncate;
            }
            Place_(_compactEquipmentViewport, 0, 0, 1, 1, Vector2.zero, new Vector2(0, -46));
            float width = Mathf.Max(536, pixels.x - 36);
            if (!_desktopLayout.ContainsKey(_equipPanel)) _desktopLayout.Add(_equipPanel, new RectPose(_equipPanel));
            _equipPanel.pivot = new Vector2(0, 1);
            MobilePlace(_equipPanel, 0, 1, 0, 1, new Vector2(0, -556), new Vector2(width, 0));
            var stats = (RectTransform)_equipPanel.Find("StatsScroll");
            MobilePlace(stats, 0, 0, 1, 1, new Vector2(316, 6), new Vector2(-6, -78));
            MobilePlace((RectTransform)_statsTabSelf.transform, 0, 1, .5f, 1, new Vector2(316, -74), new Vector2(158, -30));
            MobilePlace((RectTransform)_statsTabEffects.transform, .5f, 1, 1, 1, new Vector2(160, -74), new Vector2(-6, -30));
            foreach (Text text in _equipPanel.GetComponentsInChildren<Text>(true)) MobileFont(text, Mathf.Max(12, _desktopFontSizes.TryGetValue(text, out int original) ? original : text.fontSize));
            foreach (EquipCell cell in _equipCells.Values) MobileFont(cell.Name, 14);
            SetCompactView(_compactView, false);
        }

        private void LayoutRail(RectTransform content, IEnumerable<Button> buttons, bool pages)
        {
            float width = 0;
            var layout = content.GetComponent<HorizontalLayoutGroup>();
            layout.childForceExpandWidth = false;
            float railWidth = _layoutPixels.x - 36f;
            int visiblePages = Mathf.Clamp(Mathf.FloorToInt((railWidth + layout.spacing) / 86f), 1, _tabs.Count);
            float pageWidth = (railWidth + layout.spacing) / visiblePages - layout.spacing;
            foreach (Button button in buttons)
            {
                Text text = button.GetComponentInChildren<Text>();
                MobileFont(text, pages ? 12 : 14);
                var element = button.GetComponent<LayoutElement>();
                element.enabled = true;
                element.ignoreLayout = false;
                element.preferredWidth = pages ? pageWidth : Mathf.Max(70, text.text.Length * 8 + 20);
                width += element.preferredWidth + layout.spacing;
            }
            if (!_desktopLayout.ContainsKey(content)) _desktopLayout.Add(content, new RectPose(content));
            content.pivot = new Vector2(0, .5f);
            MobilePlace(content, 0, 0, 0, 1, Vector2.zero, new Vector2(width - layout.spacing, 0));
        }

        private void SetCompactView(int view, bool clearPopup = true)
        {
            _compactView = view;
            if (_compactLayout != true) return;
            if (clearPopup) { RoaItemPopups.Instance?.Hide(); RoaItemPopups.Instance?.HideMenu(); }
            _bagPanel.gameObject.SetActive(view == 0);
            _equipPanel.gameObject.SetActive(true);
            _compactEquipmentViewport.gameObject.SetActive(view == 1);
            _compactQuickPanel.gameObject.SetActive(view == 2);
            for (int i = 0; i < _compactViewButtons.Count; i++)
                _compactViewButtons[i].GetComponent<Image>().color = i == view ? CardSelected : CardBg;
            _refreshAt = 0;
        }

        private void LayoutCompactActions(bool force = false)
        {
            if (_compactLayout != true || _itemActionButtons == null) return;
            int mask = 0, count = 0;
            for (int i = 0; i < _itemActionButtons.Length; i++)
                if (_itemActionButtons[i].gameObject.activeSelf) { mask |= 1 << i; count++; }
            int availableColumns = Mathf.Max(1, Mathf.FloorToInt((_layoutPixels.x - 36f) / 112f));
            int rows = Mathf.CeilToInt(count / (float)availableColumns);
            int columns = rows > 0 ? Mathf.CeilToInt(count / (float)rows) : 1;
            if (!force && mask == _compactActionMask && columns == _compactActionColumns) return;
            _compactActionMask = mask;
            _compactActionColumns = columns;
            MobilePlace((RectTransform)_bagPanel.Find("Actions"), 0, 0, 1, 0, new Vector2(4, 0), new Vector2(-4, rows * 44 + 20));
            MobilePlace((RectTransform)_bagPanel.Find("Scroll"), 0, 0, 1, 1, new Vector2(4, rows * 44 + 22), new Vector2(-4, -46));
            int index = 0;
            foreach (Button action in _itemActionButtons)
            {
                if (!action.gameObject.activeSelf) continue;
                int row = index / columns, column = index % columns;
                int inRow = Mathf.Min(columns, count - row * columns);
                float bottom = (rows - row - 1) * 44;
                MobilePlace((RectTransform)action.transform, column / (float)inRow, 0, (column + 1) / (float)inRow, 0,
                    new Vector2(2, bottom), new Vector2(-2, bottom + 44));
                index++;
            }
        }

        public void Close()
        {
            if (_root != null) _root.SetActive(false);
            if (RoaItemPopups.Instance != null) { RoaItemPopups.Instance.Hide(); RoaItemPopups.Instance.HideMenu(); }
        }

        private void ApplyPage()
        {
            foreach (KeyValuePair<Page, GameObject> entry in _pages)
                entry.Value.SetActive(entry.Key == _page);

            foreach (KeyValuePair<Page, Text> entry in _tabLabels)
            {
                bool active = entry.Key == _page;
                entry.Value.color = active ? FrameBg : ScreenInkDim;
                entry.Value.fontStyle = active ? FontStyle.Bold : FontStyle.Normal;
                var button = _tabs[entry.Key];
                button.image.color = active ? AccentWarm : RoaUiPalette.PanelBg;
                button.transform.Find("Symbol").GetComponent<RoaTerminalSymbol>().color = active ? FrameBg : RoaUiPalette.InkLabel;
            }
        }

        // ------------------------------------------------------------------
        // Построение
        // ------------------------------------------------------------------

        private void EnsureBuilt()
        {
            if (_root != null) return;

            var canvasGo = new GameObject("PipboyCanvas", typeof(RectTransform), typeof(Canvas),
                                          typeof(CanvasScaler), typeof(GraphicRaycaster));
            canvasGo.transform.SetParent(transform, false);
            _canvas = canvasGo.GetComponent<Canvas>();
            _canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            _canvas.sortingOrder = 40; // выше HUD (30)
            var scaler = canvasGo.GetComponent<CanvasScaler>();
            RoaUiScale.Apply(scaler);

            // Затемнение мира: web даёт box-shadow 0 0 0 9999px rgba(0,0,0,.46).
            _root = new GameObject("PipboyWindow", typeof(RectTransform));
            var rootRect = (RectTransform)_root.transform;
            rootRect.SetParent(canvasGo.transform, false);
            rootRect.anchorMin = Vector2.zero;
            rootRect.anchorMax = Vector2.one;
            rootRect.offsetMin = Vector2.zero;
            rootRect.offsetMax = Vector2.zero;
            // A backdrop is a sibling behind the frame. A Button on the common
            // root also receives clicks from non-interactive frame descendants:
            // an Image blocks raycasts but does not stop handler lookup upward.
            RectTransform backdrop = Child("Backdrop", rootRect);
            Stretch(backdrop, 0f);
            var dim = backdrop.gameObject.AddComponent<Image>();
            dim.color = new Color(.025f, .04f, .045f, .7f);
            // Тап по затемнению закрывает окно. На телефоне рамка ужимается под экран
            // вместе с крестиком, поэтому крупная зона выхода обязательна: клавиши Esc
            // там нет. Подложка не является родителем содержимого окна.
            var dimButton = backdrop.gameObject.AddComponent<Button>();
            dimButton.transition = Selectable.Transition.None;
            dimButton.onClick.AddListener(Close);

            // Полноразмерный рабочий стол терминала.
            RectTransform frame = Child("Frame", rootRect);
            _frameRect = frame;
            frame.anchorMin = frame.anchorMax = new Vector2(0.5f, 0.5f);
            frame.pivot = new Vector2(0.5f, 0.5f);
            frame.sizeDelta = new Vector2(FrameWidth, FrameHeight);
            var frameImage = frame.gameObject.AddComponent<Image>();
            frameImage.color = FrameBg;
            var frameOutline = frame.gameObject.AddComponent<Outline>();
            frameOutline.effectColor = FrameBorder;
            frameOutline.effectDistance = new Vector2(1f, -1f);

            RectTransform screen = Child("Screen", frame);
            _screenRect = screen;
            Stretch(screen, 8f);
            var screenImage = screen.gameObject.AddComponent<Image>();
            screenImage.color = ScreenBg;
            var screenOutline = screen.gameObject.AddComponent<Outline>();
            screenOutline.effectColor = ScreenBorder;
            screenOutline.effectDistance = new Vector2(1f, -1f);

            _sidebarSurface = Child("NavigationSurface", screen);
            Place_(_sidebarSurface, 0, 0, 0, 1, Vector2.zero, new Vector2(164, 0));
            var sidebarImage = _sidebarSurface.gameObject.AddComponent<Image>();
            sidebarImage.color = RoaUiPalette.PanelBg;
            sidebarImage.raycastTarget = false;
            BuildTitleRow(screen);
            BuildTopline(screen);
            BuildTabs(screen);

            RectTransform pageArea = Child("Pages", screen);
            _pageArea = pageArea;
            pageArea.anchorMin = new Vector2(0f, 0f);
            pageArea.anchorMax = new Vector2(1f, 1f);
            pageArea.offsetMin = new Vector2(180f, 14f);
            pageArea.offsetMax = new Vector2(-16f, -100f);

            BuildItemsPage(pageArea);
            BuildSkillsPage(pageArea);
            BuildPerksPage(pageArea);
            BuildCraftPage(pageArea);
            BuildQuestsPage(pageArea);
            BuildFriendsPage(pageArea);
            BuildClanPage(pageArea);
            BuildPersonalBasePage(pageArea);
            BuildRadioPage(pageArea);

            foreach ((Page page, string label) in TabOrder)
            {
                if (_pages.ContainsKey(page)) continue;
                RectTransform stub = Page_(page, pageArea);
                Text text = Label("Stub", stub, 16, TextAnchor.MiddleCenter, ScreenInkDim);
                Stretch(text.rectTransform, 8f);
                text.text = label.ToUpperInvariant() + "\n\nРаздел ещё не перенесён в Unity-клиент.\nОн доступен в браузерной версии игры.";
            }

            BuildCompactInventoryControls();
            _root.SetActive(false);
        }

        private void BuildCompactInventoryControls()
        {
            _pageTabsViewport = HorizontalRail("CompactPageNavigation", _screenRect, _pageTabs);
            _categoryViewport = HorizontalRail("CompactCategories", _bagPanel, _categoryTabs);
            RectTransform page = (RectTransform)_pages[Page.Items].transform;
            _compactViews = Child("CompactInventoryViews", page);
            string[] captions = { "Рюкзак", "Экипировка", "Слоты 1–6" };
            for (int i = 0; i < captions.Length; i++)
            {
                Button button = TextButton("View:" + i, _compactViews, captions[i], 14, out _);
                int view = i;
                button.onClick.AddListener(() => SetCompactView(view));
                _compactViewButtons.Add(button);
            }
            _compactEquipmentViewport = Child("CompactEquipmentScroll", page);
            _compactEquipmentViewport.gameObject.AddComponent<Image>().color = PlateBg;
            _compactEquipmentViewport.gameObject.AddComponent<RectMask2D>();
            var scroll = _compactEquipmentViewport.gameObject.AddComponent<ScrollRect>();
            RoaUiScroll.Configure(scroll);
            scroll.horizontal = scroll.vertical = true;
            scroll.viewport = _compactEquipmentViewport;
            scroll.content = _equipPanel;
            _compactQuickPanel = Panel_(page, PlateBg, PlateBorder);
            _compactQuickPanel.name = "CompactQuickSlots";
            _compactQuickMessage = Label("QuickHelp", _compactQuickPanel, 14, TextAnchor.UpperLeft, ScreenInk);
            Place_(_compactQuickMessage.rectTransform, 0, 1, 1, 1, new Vector2(12, -74), new Vector2(-12, -12));
            foreach (RectTransform rect in new[] { _equipPanel, _quickRow, _pageTabs, _categoryTabs })
                _desktopLayout.Add(rect, new RectPose(rect));
            _compactViews.gameObject.SetActive(false);
            _compactEquipmentViewport.gameObject.SetActive(false);
            _compactQuickPanel.gameObject.SetActive(false);
        }

        private static RectTransform HorizontalRail(string name, Transform parent, RectTransform content)
        {
            RectTransform viewport = Child(name, (RectTransform)parent);
            viewport.gameObject.AddComponent<Image>().color = new Color(0, 0, 0, .18f);
            viewport.gameObject.AddComponent<RectMask2D>();
            var scroll = viewport.gameObject.AddComponent<ScrollRect>();
            RoaUiScroll.Configure(scroll);
            scroll.horizontal = true; scroll.vertical = false;
            scroll.viewport = viewport; scroll.content = content;
            viewport.gameObject.SetActive(false);
            return viewport;
        }

        private RectTransform _sidebarSurface;

        private void BuildTitleRow(RectTransform screen)
        {
            RectTransform row = Child("TitleRow", screen);
            row.anchorMin = new Vector2(0f, 1f);
            row.anchorMax = new Vector2(1f, 1f);
            row.pivot = new Vector2(0.5f, 1f);
            row.offsetMin = new Vector2(18f, -46f);
            row.offsetMax = new Vector2(-14f, -6f);

            var cartography = Child("Contours", row);
            Place_(cartography, .72f, 0, 1, 1, Vector2.zero, new Vector2(-60, 0));
            var contours = cartography.gameObject.AddComponent<RoaTerminalCartography>();
            contours.color = new Color32(104, 139, 141, 76);
            contours.raycastTarget = false;
            var emblem = Child("Emblem", row);
            Place_(emblem, 0, .5f, 0, .5f, new Vector2(0, -12), new Vector2(24, 12));
            var symbol = emblem.gameObject.AddComponent<RoaTerminalSymbol>();
            symbol.Page = Page.Status;
            symbol.color = AccentWarm;
            symbol.raycastTarget = false;
            Text title = Label("Title", row, 22, TextAnchor.MiddleLeft, ScreenInk, FontStyle.Bold);
            title.rectTransform.anchorMin = new Vector2(0f, 0f);
            title.rectTransform.anchorMax = new Vector2(0.5f, 1f);
            title.rectTransform.offsetMin = new Vector2(30, 0);
            title.rectTransform.offsetMax = Vector2.zero;
            title.text = "ПУТНИК";

            _locationLine = Label("Location", row, 13, TextAnchor.MiddleLeft, ScreenInkDim);
            _locationLine.rectTransform.anchorMin = new Vector2(0.13f, 0f);
            _locationLine.rectTransform.anchorMax = new Vector2(0.7f, 1f);
            _locationLine.rectTransform.offsetMin = Vector2.zero;
            _locationLine.rectTransform.offsetMax = Vector2.zero;

            Button close = TextButton("Close", row, "×", 24, out Text closeText);
            var closeRect = (RectTransform)close.transform;
            closeRect.anchorMin = new Vector2(1f, 0.5f);
            closeRect.anchorMax = new Vector2(1f, 0.5f);
            closeRect.pivot = new Vector2(1f, 0.5f);
            closeRect.sizeDelta = new Vector2(56f, 46f);
            close.image.color = RoaUiPalette.TileBg;
            closeText.color = ScreenInk;
            close.onClick.AddListener(Close);
        }

        private void BuildTopline(RectTransform screen)
        {
            RectTransform line = Child("Topline", screen);
            line.anchorMin = new Vector2(0f, 1f);
            line.anchorMax = new Vector2(1f, 1f);
            line.pivot = new Vector2(0.5f, 1f);
            line.offsetMin = new Vector2(180f, -82f);
            line.offsetMax = new Vector2(-16f, -50f);
            var back = line.gameObject.AddComponent<Image>();
            back.color = RoaUiPalette.PanelBg;

            _topline = Label("Values", line, 14, TextAnchor.MiddleLeft, ScreenInk, FontStyle.Bold);
            Place_(_topline.rectTransform, 0, 0, 1, 1, new Vector2(10, 0), new Vector2(-10, 0));
            _topline.supportRichText = true;
        }

        private void BuildTabs(RectTransform screen)
        {
            RectTransform tabs = Child("Tabs", screen);
            _pageTabs = tabs;
            Place_(tabs, 0, 0, 0, 1, new Vector2(8, 12), new Vector2(156, -76));

            var layout = tabs.gameObject.AddComponent<HorizontalLayoutGroup>();
            layout.spacing = 4f;
            layout.childForceExpandWidth = true;
            layout.childForceExpandHeight = true;
            layout.childControlWidth = true;
            layout.childControlHeight = true;

            foreach ((Page page, string label) in TabOrder)
            {
                Button button = TextButton("Tab:" + page, tabs, label, 15, out Text text);
                button.gameObject.AddComponent<LayoutElement>().enabled = false;
                var glyph = Child("Symbol", (RectTransform)button.transform).gameObject.AddComponent<RoaTerminalSymbol>();
                glyph.Page = page;
                glyph.raycastTarget = false;
                Page target = page;
                button.onClick.AddListener(() => { _page = target; ApplyPage(); Refresh(); });
                _tabs[page] = button;
                _tabLabels[page] = text;
            }
        }

        private void LayoutPageNavigation(bool compact)
        {
            for (int i = 0; i < TabOrder.Length; i++)
            {
                Page page = TabOrder[i].page;
                var tab = (RectTransform)_tabs[page].transform;
                var glyph = (RectTransform)tab.Find("Symbol");
                Text label = _tabLabels[page];
                if (compact)
                {
                    Place_(glyph, .5f, 1, .5f, 1, new Vector2(-8, -21), new Vector2(8, -5));
                    Place_(label.rectTransform, 0, 0, 1, 0, new Vector2(1, 2), new Vector2(-1, 22));
                    label.alignment = TextAnchor.MiddleCenter;
                }
                else
                {
                    float top = -i * 48 - (i >= 4 ? 16 : 0);
                    Place_(tab, 0, 1, 1, 1, new Vector2(0, top - 44), new Vector2(0, top));
                    Place_(glyph, 0, .5f, 0, .5f, new Vector2(10, -10), new Vector2(30, 10));
                    Place_(label.rectTransform, 0, 0, 1, 1, new Vector2(42, 0), new Vector2(-4, 0));
                    label.alignment = TextAnchor.MiddleLeft;
                    label.fontSize = 15;
                }
            }
        }

        private RectTransform Page_(Page page, RectTransform parent)
        {
            RectTransform rect = Child("Page:" + page, parent);
            Stretch(rect, 0f);
            _pages[page] = rect.gameObject;
            rect.gameObject.SetActive(false);
            return rect;
        }

        // --- STATUS (pipboy-status-layout web: 370 / 500, gap 16) -----------------

        private static readonly Color PlateBg = RoaUiPalette.PanelBg;
        private static readonly Color PlateBorder = RoaUiPalette.PanelBorder;
        private static readonly Color PlateName = RoaUiPalette.InkLabel;
        private static readonly Color SlotBg = RoaUiPalette.TileBg;
        private static readonly Color SlotBorder = RoaUiPalette.TileBorder;
        /// <summary>Занятая ячейка держит границу заметнее пустой — решётка читается без чтения подписей.</summary>
        private static readonly Color EquippedSlotBorder = RoaUiPalette.EquippedEdge;
        private static readonly Color SlotName = RoaUiPalette.InkPrimary;
        private static readonly Color SpecialValue = RoaUiPalette.Accent;
        private static readonly Color CellBg = RoaUiPalette.TileBg;
        private static readonly Color CellBorder = RoaUiPalette.TileBorder;


        private static RectTransform Panel_(RectTransform parent, Color bg, Color border)
        {
            RectTransform rect = Child("Panel", parent);
            var image = rect.gameObject.AddComponent<Image>();
            image.color = bg;
            image.raycastTarget = false;
            var outline = rect.gameObject.AddComponent<Outline>();
            outline.effectColor = border;
            outline.effectDistance = new Vector2(1f, -1f);
            return rect;
        }

        private static void Place_(RectTransform rect, float minX, float minY, float maxX, float maxY, Vector2 offsetMin, Vector2 offsetMax)
        {
            rect.anchorMin = new Vector2(minX, minY);
            rect.anchorMax = new Vector2(maxX, maxY);
            rect.offsetMin = offsetMin;
            rect.offsetMax = offsetMax;
        }


        // ------------------------------------------------------------------
        // ЭКРАН ПЕРСОНАЖА: экипировка | характеристики | сумка
        //
        // Композиция взята из современных выживалок: слева решётка надетого,
        // посередине колонка чисел, справа сумка, снизу полоса подсказок.
        // Страница живёт в 1112x586. SectionTitle здесь снят намеренно — эти
        // 26 px отданы решётке, а название экрана и так написано на вкладке.
        //
        // Все координаты ниже абсолютные (якорь в левом нижнем углу страницы),
        // потому что колонки обязаны держать ширину: на дробных якорях решётка
        // 94-пиксельных ячеек разъезжается на первом же нестандартном аспекте.
        // ------------------------------------------------------------------

        private RectTransform _hintBar; // полоса подсказок внизу экрана персонажа
        private Text _hintTouch;
        private RectTransform _equipPanel;
        private RectTransform _bagPanel;
        private GridLayoutGroup _itemsGridLayout;
        /// <summary>null — режим ещё ни разу не применяли; иначе текущий.</summary>
        private bool? _compactLayout;
        private RectTransform _quickRow;
        private Text _gearPowerLine;
        private Text _invClanLine;
        private Text _invFundsLine;
        private RectTransform _weightFill;
        private Image _weightFillImage;

        /// <summary>Ячейка надетого предмета: больше частей, чем у прежнего слота.</summary>
        private sealed class EquipCell
        {
            public Button Button;
            public RawImage Art;
            public Text Name;
            public Text Type;
            public Text Empty;
            public Text Weight;
            public Text Meta;
            public Image Condition;
        }

        private readonly Dictionary<string, EquipCell> _equipCells = new Dictionary<string, EquipCell>();

        private void BuildItemsPage(RectTransform parent)
        {
            RectTransform page = Page_(Page.Items, parent);

            BuildHintBar(page);

            _equipPanel = Panel_(page, PlateBg, PlateBorder);
            Place_(_equipPanel, 0, 0, 0, 1, new Vector2(0, 30), new Vector2(536, 0));
            BuildEquipPanel(_equipPanel);

            _bagPanel = Panel_(page, PlateBg, PlateBorder);
            Place_(_bagPanel, 0, 0, 1, 1, new Vector2(548, 30), Vector2.zero);
            BuildBagPanel(_bagPanel);
        }

        /// <summary>
        /// Подсказки пишем только про то, что экран действительно умеет: обещать
        /// «выбросить по G» нельзя — эта клавиша уже занята в мире и окна не знает.
        /// </summary>
        private void BuildHintBar(RectTransform page)
        {
            _hintBar = Child("HintBar", page);
            Place_(_hintBar, 0f, 0f, 1f, 0f, new Vector2(0f, 0f), new Vector2(0f, 24f));
            var layout = _hintBar.gameObject.AddComponent<HorizontalLayoutGroup>();
            layout.spacing = 18f;
            layout.childAlignment = TextAnchor.MiddleCenter;
            layout.childForceExpandWidth = false;
            layout.childForceExpandHeight = false;
            layout.childControlWidth = true;
            layout.childControlHeight = true;

            AddHint("SHIFT+ЛКМ", "Экипировать");
            AddHint("ПКМ", "Действия");
            AddHint("Наведение", "Сведения");
            AddHint("1–6", "Быстрый доступ");

            // На телефоне клавиш нет — и обещать их нельзя.
            _hintTouch = Label("HintTouch", page, 10, TextAnchor.MiddleCenter, RoaUiPalette.InkLabel);
            _hintTouch.text = "Касание — выбрать · Долгое нажатие — действия";
            Place_(_hintTouch.rectTransform, 0f, 0f, 1f, 0f, new Vector2(0f, 0f), new Vector2(0f, 24f));
            _hintTouch.gameObject.SetActive(false);
        }

        private void AddHint(string key, string caption)
        {
            RectTransform row = Child("Hint:" + key, _hintBar);
            var rowLayout = row.gameObject.AddComponent<HorizontalLayoutGroup>();
            rowLayout.spacing = 5f;
            rowLayout.childAlignment = TextAnchor.MiddleLeft;
            rowLayout.childForceExpandWidth = false;
            rowLayout.childForceExpandHeight = false;
            rowLayout.childControlWidth = true;
            rowLayout.childControlHeight = true;

            RectTransform badge = Child("Key", row);
            var badgeImage = badge.gameObject.AddComponent<Image>();
            badgeImage.sprite = RoaUiPalette.Plate();
            badgeImage.type = Image.Type.Sliced;
            badgeImage.color = FrameBg;
            badgeImage.raycastTarget = false;
            var badgeOutline = badge.gameObject.AddComponent<Outline>();
            badgeOutline.effectColor = RoaUiPalette.TileBorder;
            badgeOutline.effectDistance = new Vector2(1f, -1f);
            Text keyLabel = Label("Label", badge, 9, TextAnchor.MiddleCenter, RoaUiPalette.Accent);
            keyLabel.text = key;
            // Без Overflow узкий бейдж переносит подпись и она ложится сама на себя.
            keyLabel.horizontalOverflow = HorizontalWrapMode.Overflow;
            Stretch(keyLabel.rectTransform, 1f);
            badge.gameObject.AddComponent<LayoutElement>().preferredWidth = 14f + key.Length * 7.5f;

            Text text = Label("Caption", row, 10, TextAnchor.MiddleLeft, RoaUiPalette.InkLabel);
            text.text = caption;
            text.horizontalOverflow = HorizontalWrapMode.Overflow;
            text.gameObject.AddComponent<LayoutElement>().preferredWidth = 6f + caption.Length * 6.5f;
        }

        /// <summary>Шапка панели: заголовок слева, счётчик справа.</summary>
        private Text PanelHeader(RectTransform panel, string caption, out Text counter)
        {
            Text title = Label("Header", panel, 15, TextAnchor.MiddleLeft, ScreenInk, FontStyle.Bold);
            title.text = caption;
            Place_(title.rectTransform, 0f, 1f, 0.6f, 1f, new Vector2(10f, -26f), new Vector2(0f, -4f));
            counter = Label("HeaderCounter", panel, 11, TextAnchor.MiddleRight, RoaUiPalette.InkLabel);
            Place_(counter.rectTransform, 0.4f, 1f, 1f, 1f, new Vector2(0f, -26f), new Vector2(-10f, -4f));
            return title;
        }

        // --- ЛЕВАЯ ПАНЕЛЬ: решётка надетого и колонка характеристик ----------

        private void BuildEquipPanel(RectTransform panel)
        {
            PanelHeader(panel, "ЭКИПИРОВКА", out _itemsPanelSlots);

            RectTransform lattice = Child("Lattice", panel);
            Place_(lattice, 0f, 0f, 0f, 1f, new Vector2(6f, 32f), new Vector2(306f, -30f));

            string[] leftSlots = { "weapon", "armor", "boots", "detector" };
            string[] rightSlots = { "offhand", "helmet", "backpack", "artifactBelt" };
            string[] leftTitles = { "Правая рука", "Корпус", "Ноги", "Детектор" };
            string[] rightTitles = { "Левая рука", "Голова", "Спина", "Арт-пояс" };

            // Геометрия решётки 3x5 в шаге 100: оружие во всю ширину, вторая рука
            // на две клетки, рядом с ней транспорт; корпус крупным квадратом 2x2,
            // остальное — обычные ячейки.
            BuildEquipCell(lattice, leftSlots[0], leftTitles[0], 0, 0, 3, 1);
            BuildEquipCell(lattice, rightSlots[0], rightTitles[0], 0, 1, 2, 1);
            BuildEquipCell(lattice, RoaVehicleCatalog.Slot, "Транспорт", 2, 1, 1, 1);
            BuildEquipCell(lattice, leftSlots[1], leftTitles[1], 0, 2, 2, 2);
            BuildEquipCell(lattice, rightSlots[1], rightTitles[1], 2, 2, 1, 1);
            BuildEquipCell(lattice, leftSlots[2], leftTitles[2], 2, 3, 1, 1);
            BuildEquipCell(lattice, rightSlots[2], rightTitles[2], 0, 4, 1, 1);
            BuildEquipCell(lattice, leftSlots[3], leftTitles[3], 1, 4, 1, 1);
            BuildEquipCell(lattice, rightSlots[3], rightTitles[3], 2, 4, 1, 1);

            _gearPowerLine = Label("GearPower", panel, 10, TextAnchor.MiddleLeft, RoaUiPalette.InkLabel);
            Place_(_gearPowerLine.rectTransform, 0f, 0f, 0f, 0f, new Vector2(6f, 6f), new Vector2(306f, 30f));

            RectTransform divider = Child("Divider", panel);
            Place_(divider, 0f, 0f, 0f, 1f, new Vector2(310f, 32f), new Vector2(311f, -30f));
            var dividerImage = divider.gameObject.AddComponent<Image>();
            dividerImage.color = RoaUiPalette.Divider;
            dividerImage.raycastTarget = false;

            BuildStatsColumn(panel);
        }

        // --- ПРАВАЯ ПАНЕЛЬ: владелец, сумка, быстрый доступ, действия --------

        private void BuildBagPanel(RectTransform panel)
        {
            // Шапка: кто это, из какого клана, сколько денег, сколько несёт.
            RectTransform header = Child("Header", panel);
            Place_(header, 0f, 1f, 1f, 1f, new Vector2(6f, -54f), new Vector2(-6f, 0f));

            _itemsPanelName = Label("Owner", header, 14, TextAnchor.LowerLeft, RoaUiPalette.InkPrimary, FontStyle.Bold);
            Place_(_itemsPanelName.rectTransform, 0f, 0.5f, 0.55f, 1f, new Vector2(4f, 0f), new Vector2(0f, -4f));
            _invClanLine = Label("Clan", header, 10, TextAnchor.UpperLeft, RoaUiPalette.InkLabel);
            Place_(_invClanLine.rectTransform, 0f, 0f, 0.55f, 0.5f, new Vector2(4f, 4f), new Vector2(0f, 0f));

            _invFundsLine = Label("Funds", header, 12, TextAnchor.LowerRight, RoaUiPalette.Accent, FontStyle.Bold);
            Place_(_invFundsLine.rectTransform, 0.55f, 0.5f, 1f, 1f, new Vector2(0f, 0f), new Vector2(-4f, -4f));

            _carryLine = Label("Carry", header, 10, TextAnchor.UpperRight, RoaUiPalette.InkLabel);
            Place_(_carryLine.rectTransform, 0.55f, 0f, 0.82f, 0.5f, new Vector2(0f, 4f), new Vector2(0f, 0f));

            RectTransform weightTrack = Child("WeightTrack", header);
            Place_(weightTrack, 0.82f, 0f, 1f, 0.5f, new Vector2(6f, 9f), new Vector2(-4f, -3f));
            var trackImage = weightTrack.gameObject.AddComponent<Image>();
            trackImage.color = new Color(0f, 0f, 0f, 0.45f);
            trackImage.raycastTarget = false;
            _weightFill = Child("Fill", weightTrack);
            _weightFill.anchorMin = new Vector2(0f, 0f);
            _weightFill.anchorMax = new Vector2(1f, 1f);
            _weightFill.offsetMin = Vector2.zero;
            _weightFill.offsetMax = Vector2.zero;
            _weightFillImage = _weightFill.gameObject.AddComponent<Image>();
            _weightFillImage.color = RoaUiPalette.InkPrimary;
            _weightFillImage.raycastTarget = false;

            // Рейка категорий и сортировка.
            _categoryTabs = Child("CategoryTabs", panel);
            Place_(_categoryTabs, 0f, 1f, 1f, 1f, new Vector2(6f, -86f), new Vector2(-104f, -60f));
            var tabsLayout = _categoryTabs.gameObject.AddComponent<HorizontalLayoutGroup>();
            tabsLayout.spacing = 5f;
            tabsLayout.childForceExpandWidth = false;
            tabsLayout.childForceExpandHeight = true;
            tabsLayout.childControlWidth = true;
            tabsLayout.childControlHeight = true;
            foreach (RoaItemCategories.Tab tab in RoaItemCategories.Tabs)
            {
                Button button = TextButton("Tab:" + tab.Id, _categoryTabs, tab.Label, 10, out Text label);
                button.gameObject.AddComponent<LayoutElement>().preferredWidth = 10f + tab.Label.Length * 7f;
                var outline = button.gameObject.AddComponent<Outline>();
                outline.effectDistance = new Vector2(1f, -1f);
                string id = tab.Id;
                button.onClick.AddListener(() =>
                {
                    _activeCategory = id;
                    _refreshAt = 0f;
                });
                _categoryButtons[id] = button;
            }

            Button sort = TextButton("Sort", panel, "Сортировать", 10, out _sortLabel);
            var sortRect = (RectTransform)sort.transform;
            Place_(sortRect, 1f, 1f, 1f, 1f, new Vector2(-100f, -84f), new Vector2(-6f, -62f));
            sort.GetComponent<Image>().color = RoaUiPalette.TileBg;
            sort.onClick.AddListener(() =>
            {
                _sortMode = _sortMode == "type" ? "weight" : "type";
                _refreshAt = 0f;
            });

            // Сетка предметов.
            RectTransform scrollArea = Child("Scroll", panel);
            Place_(scrollArea, 0f, 0f, 1f, 1f, new Vector2(6f, 98f), new Vector2(-6f, -92f));
            var scrollImage = scrollArea.gameObject.AddComponent<Image>();
            scrollImage.color = new Color(0f, 0f, 0f, 0.25f);
            var scroll = scrollArea.gameObject.AddComponent<ScrollRect>();
            scroll.horizontal = false;
            RoaUiScroll.Configure(scroll);
            scrollArea.gameObject.AddComponent<RectMask2D>();

            _categoryEmpty = Label("CategoryEmpty", scrollArea, 12, TextAnchor.MiddleCenter, RoaUiPalette.InkLabel);
            Place_(_categoryEmpty.rectTransform, 0f, 1f, 1f, 1f, new Vector2(8f, -60f), new Vector2(-8f, -8f));
            _categoryEmpty.gameObject.SetActive(false);

            _itemsGrid = Child("Grid", scrollArea);
            _itemsGrid.anchorMin = new Vector2(0f, 1f);
            _itemsGrid.anchorMax = new Vector2(1f, 1f);
            // Pivot строго в левый верх: с центральным pivot контент, чуть
            // переросший viewport, съезжал влево и резал первую колонку.
            _itemsGrid.pivot = new Vector2(0f, 1f);
            _itemsGrid.sizeDelta = Vector2.zero; // иначе контейнер на 100 px шире области прокрутки
            var grid = _itemsGrid.gameObject.AddComponent<GridLayoutGroup>();
            // 5 колонок: 5*102 + 4*6 + 16 = 550 при ширине области 554.
            // Высота 104, а не 96: 8 px уходят арту — рендер предмета в 34 px
            // сливается в пятно, ради чего его тогда печь.
            grid.cellSize = new Vector2(126f, 132f);
            grid.childAlignment = TextAnchor.UpperLeft;
            grid.spacing = new Vector2(6f, 6f);
            grid.padding = new RectOffset(8, 8, 8, 8);
            _itemsGridLayout = grid;
            var fitter = _itemsGrid.gameObject.AddComponent<ContentSizeFitter>();
            fitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            scroll.content = _itemsGrid;

            // Быстрый доступ 1-6: все слоты доступны прямо из инвентаря.
            _quickRow = Child("QuickRow", panel);
            Place_(_quickRow, 0f, 0f, 1f, 0f, new Vector2(6f, 56f), new Vector2(-6f, 92f));
            for (int i = 0; i < RoaQuickbar.SlotCount; i++)
            {
                Button slot = TextButton("Quick" + (i + 1), _quickRow, (i + 1) + "\n—", 9, out Text label);
                var srect = (RectTransform)slot.transform;
                srect.anchorMin = srect.anchorMax = new Vector2(0f, 0f);
                srect.pivot = new Vector2(0f, 0f);
                srect.anchoredPosition = new Vector2(i * 69f, 0f);
                srect.sizeDelta = new Vector2(64f, 36f);
                slot.GetComponent<Image>().color = FrameBg;
                var outline = slot.gameObject.AddComponent<Outline>();
                outline.effectColor = SlotBorder;
                outline.effectDistance = new Vector2(1f, -1f);
                label.color = ScreenInkDim;
                int index = i;
                slot.onClick.AddListener(() => OnQuickSlotClicked(index));
                _quickSlots.Add((slot, label));
            }

            // Действия по выбранному предмету.
            RectTransform actions = Child("Actions", panel);
            Place_(actions, 0f, 0f, 1f, 0f, new Vector2(6f, 0f), new Vector2(-6f, 52f));

            _selectedTitle = Label("Selected", actions, 11, TextAnchor.UpperLeft, RoaUiPalette.InkLabel);
            Place_(_selectedTitle.rectTransform, 0f, 0.56f, 0.62f, 1f, new Vector2(2f, 0f), new Vector2(0f, 0f));
            _itemsStatus = Label("Status", actions, 10, TextAnchor.UpperRight, RoaUiPalette.InkLabel);
            Place_(_itemsStatus.rectTransform, 0.62f, 0.56f, 1f, 1f, new Vector2(0f, 0f), new Vector2(-2f, 0f));

            _equipButton = ActionButton(actions, 0f, "Экипировать", out _equipLabel, OnEquipClicked);
            _useButton = ActionButton(actions, 0.255f, "Использовать", out _, OnUseClicked);
            _dropButton = ActionButton(actions, 0.51f, "Выбросить", out _, OnDropClicked);
            _modifyButton = ActionButton(actions, 0.765f, "Модификация", out _, OnModifyClicked);
            _itemActionButtons = new[] { _equipButton, _useButton, _dropButton, _modifyButton };
        }
        private Button ActionButton(RectTransform parent, float left, string caption,
                                    out Text label, UnityEngine.Events.UnityAction onClick)
        {
            Button button = TextButton("Action:" + caption, parent, caption, 13, out label);
            var rect = (RectTransform)button.transform;
            rect.anchorMin = new Vector2(left, 0f);
            rect.anchorMax = new Vector2(left + 0.235f, 0.5f);
            rect.offsetMin = Vector2.zero;
            rect.offsetMax = Vector2.zero;
            button.GetComponent<Image>().color = RoaUiPalette.TileBg;
            button.onClick.AddListener(onClick);
            return button;
        }

        private RectTransform ListArea(RectTransform page, out ScrollRect scroll)
        {
            RectTransform scrollArea = Child("Scroll", page);
            scrollArea.anchorMin = new Vector2(0f, 0f);
            scrollArea.anchorMax = new Vector2(1f, 1f);
            scrollArea.offsetMin = new Vector2(4f, 30f);
            scrollArea.offsetMax = new Vector2(-4f, -34f);
            var image = scrollArea.gameObject.AddComponent<Image>();
            image.color = new Color(0f, 0f, 0f, 0.22f);
            scroll = scrollArea.gameObject.AddComponent<ScrollRect>();
            scroll.horizontal = false;
            RoaUiScroll.Configure(scroll);
            scrollArea.gameObject.AddComponent<RectMask2D>();

            RectTransform list = Child("List", scrollArea);
            list.anchorMin = new Vector2(0f, 1f);
            list.anchorMax = new Vector2(1f, 1f);
            // Левый верхний pivot: с центральным контент съезжает влево,
            // как это уже было с сеткой предметов.
            list.pivot = new Vector2(0f, 1f);
            list.sizeDelta = Vector2.zero; // иначе контейнер на 100 px шире области прокрутки
            var layout = list.gameObject.AddComponent<VerticalLayoutGroup>();
            layout.spacing = 4f;
            layout.padding = new RectOffset(8, 8, 8, 8);
            layout.childForceExpandHeight = false;
            layout.childControlHeight = true;
            var fitter = list.gameObject.AddComponent<ContentSizeFitter>();
            fitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            scroll.content = list;
            return list;
        }

        // ------------------------------------------------------------------
        // Обновление данных
        // ------------------------------------------------------------------

        private void Refresh()
        {
            JObject self = Pipboy != null ? Pipboy.Self : null;

            _locationLine.text = _compactLayout == true && Inventory != null
                ? "Марки · " + CapsCount().ToString("N0") + "   Вес · " + Inventory.CarryWeight.ToString("0.#") + "/" + Inventory.CarryCapacity.ToString("0") + " кг"
                : Loader?.GetDefinition(Socket?.Session?.LocationId)?.Name ?? string.Empty;
            if (_compactQuickMessage != null)
                _compactQuickMessage.text = string.IsNullOrEmpty(_selectedItemId)
                    ? "Выберите предмет в рюкзаке, затем коснитесь слота. Без выбранного предмета касание очищает слот."
                    : "Выбрано: " + ItemName(_selectedItemId) + "\nКоснитесь слота, чтобы назначить предмет. Возврат — «Рюкзак».";

            if (_compactLayout != true)
            {
                string load = Inventory == null ? string.Empty : Chip("ВЕС", Inventory.CarryWeight.ToString("0.0") + "/" + Inventory.CarryCapacity.ToString("0"));
                string vitals = Hud == null ? string.Empty : Chip("ОЗ", Hud.Hp + "/" + Mathf.Max(1, Hud.MaxHp))
                    + Chip("ОД", Mathf.FloorToInt(Hud.Ap) + "/" + Mathf.Max(1, Hud.MaxAp)) + Chip("БРОНЯ", Hud.ArmorThreshold.ToString());
                string money = Inventory == null ? string.Empty : Chip("МАРКИ", CapsCount().ToString());
                string level = Hud == null ? string.Empty : Chip("УРОВЕНЬ", Hud.Level.ToString());
                _topline.text = load + vitals + money + level;
            }

            switch (_page)
            {
                case Page.Items: RefreshItems(); break;
                case Page.Skills: RefreshSkills(self); break;
                case Page.Perks: RefreshPerks(self); break;
                case Page.Craft: RefreshCraft(); break;
                case Page.Quests: RefreshQuests(); break;
                case Page.Friends: RefreshFriends(); break;
                case Page.Clan: RefreshClan(); break;
                case Page.Base: RefreshPersonalBasePage(); break;
                case Page.Radio: RefreshRadio(); break;
            }
        }

        private static string Chip(string label, string value)
        {
            return "<color=#A9BCBC>" + label + "</color>  <color=#F4EFE4>" + value + "</color>       ";
        }

        /// <summary>Марки на счёте аккаунта (не строка рюкзака).</summary>
        private int CapsCount()
        {
            return Inventory != null ? Inventory.Marks : 0;
        }

        private static string ItemName(string baseId)
        {
            string name = RoaItemData.Name(baseId);
            if (!string.IsNullOrEmpty(name)) return name;
            RoaWeaponData.Weapon weapon = RoaWeaponData.Get(baseId);
            return weapon.Id == baseId ? weapon.Name : baseId;
        }

        private void RefreshItems()
        {
            if (Inventory == null) return;

            _carryLine.text = Inventory.CarryWeight.ToString("0.0")
                + " / " + Inventory.CarryCapacity.ToString("0") + " кг";

            if (_itemCardCatalogRevision != RoaItemData.CatalogRevision)
            {
                foreach (ItemCardView view in _itemCardViews.Values) ReleaseItemCard(view);
                _itemCardViews.Clear();
                _itemCardCatalogRevision = RoaItemData.CatalogRevision;
            }

            RefreshItemsPanel();

            _itemCards.Clear();

            _sortLabel.text = "Сортировать · " + (_sortMode == "weight" ? "по весу" : "по типу");

            // Полный список (надетое первым, как в web), затем доступность категорий.
            List<ItemTile> all = BuildItemTiles();

            _currentItemCardKeys.Clear();
            foreach (ItemTile tile in all)
            {
                _currentItemCardKeys.Add(tile.Key);
                // Slot keys survive an equipment change; discard the previous
                // item's static art even when the new item is filtered out.
                if (_itemCardViews.TryGetValue(tile.Key, out ItemCardView previous) && previous.Tile.BaseId != tile.BaseId)
                {
                    ReleaseItemCard(previous);
                    _itemCardViews.Remove(tile.Key);
                }
            }
            _removedItemCardKeys.Clear();
            foreach (KeyValuePair<string, ItemCardView> entry in _itemCardViews)
                if (!_currentItemCardKeys.Contains(entry.Key)) _removedItemCardKeys.Add(entry.Key);
            foreach (string key in _removedItemCardKeys)
            {
                ReleaseItemCard(_itemCardViews[key]);
                _itemCardViews.Remove(key);
            }
            foreach (ItemCardView view in _itemCardViews.Values)
                if (view.Root != null && !RoaItemCategories.Matches(view.Tile.BaseId, _activeCategory))
                    HideItemCard(view);

            var available = new HashSet<string>();
            foreach (ItemTile tile in all) available.Add(RoaItemCategories.Category(tile.BaseId));
            foreach (KeyValuePair<string, Button> entry in _categoryButtons)
            {
                bool active = entry.Key == _activeCategory;
                bool enabled = entry.Key == "all" || available.Contains(entry.Key);
                entry.Value.interactable = enabled;
                var image = entry.Value.GetComponent<Image>();
                image.color = active ? CardSelected : ScreenBg;
                entry.Value.GetComponent<Outline>().effectColor = active
                    ? AccentWarm
                    : RoaUiPalette.Divider;
                Text label = entry.Value.GetComponentInChildren<Text>();
                label.color = active ? AccentWarm : enabled ? ScreenInkDim : RoaUiPalette.InkMuted;
            }

            ResolveSelectedTile(all);

            // Бейдж быстрого слота — один на вид предмета: три запасных пистолета
            // с одной и той же цифрой читались бы как три разные привязки.
            var badged = new HashSet<string>();
            int visible = 0;
            foreach (ItemTile tile in all)
            {
                if (!RoaItemCategories.Matches(tile.BaseId, _activeCategory)) continue;
                if (!_itemCardViews.TryGetValue(tile.Key, out ItemCardView view)
                    || view.Root == null || view.Tile.BaseId != tile.BaseId)
                {
                    if (view != null) ReleaseItemCard(view);
                    _itemCardViews[tile.Key] = view = BuildItemCard(tile);
                }
                RefreshItemCard(view, tile, badged.Add(tile.BaseId));
                if (!view.Root.activeSelf) view.Root.SetActive(true);
                if (view.Root.transform.GetSiblingIndex() != visible) view.Root.transform.SetSiblingIndex(visible);
                _itemCards.Add(view.Root);
                visible++;
            }
            _categoryEmpty.gameObject.SetActive(visible == 0 && _activeCategory != "all");
            _categoryEmpty.text = "В разделе «" + RoaItemCategories.Label(_activeCategory) + "» пока пусто.";

            RefreshSelection();
        }

        private static void HideItemCard(ItemCardView view)
        {
            if (view.Root == null) return;
            // Clear ownership before deactivation/destruction; an Editor preview
            // does not necessarily dispatch this non-ExecuteAlways relay's OnDisable.
            // HideFrom closes only this card's tooltip, preserving a newer hover.
            if (view.Hover != null) view.Hover.OnPointerExit(null);
            else RoaItemPopups.Instance?.HideFrom(view.Root);
            view.Root.SetActive(false);
        }

        private static void ReleaseItemCard(ItemCardView view)
        {
            if (view.Root == null) return;
            HideItemCard(view);
            if (Application.isPlaying) Destroy(view.Root);
            else DestroyImmediate(view.Root);
        }

        /// <summary>
        /// Надетое идёт первым и никогда не сливается с сумкой: строка сумки сервера —
        /// это запасные вещи, даже если такая же сейчас на персонаже. Экипировка из
        /// сумки раскладывается по одной плитке на экземпляр.
        /// </summary>
        private List<ItemTile> BuildItemTiles()
        {
            var tiles = new List<ItemTile>();
            foreach (KeyValuePair<string, string> slot in Inventory.EquipmentSlots)
            {
                string baseId = RoaArmorData.BaseId(slot.Value);
                if (string.IsNullOrEmpty(baseId) || baseId == "fists") continue;
                tiles.Add(new ItemTile { Key = "eq:" + slot.Key, BaseId = baseId, RuntimeId = slot.Value, Slot = slot.Key, Qty = 1 });
            }

            var rest = new List<RoaInventory.Row>();
            var seen = new HashSet<string>();
            foreach (RoaInventory.Row row in Inventory.Items)
            {
                if (row.Qty <= 0 || !seen.Add(row.Id)) continue;
                rest.Add(row);
            }
            if (_sortMode == "weight")
                rest.Sort((a, b) =>
                {
                    float aw = TileWeight(a), bw = TileWeight(b);
                    if (!Mathf.Approximately(aw, bw)) return bw.CompareTo(aw);
                    return string.Compare(ItemName(a.Id), ItemName(b.Id), System.StringComparison.CurrentCulture);
                });
            else
                rest.Sort((a, b) =>
                {
                    int cmp = CategoryOrder(a.Id).CompareTo(CategoryOrder(b.Id));
                    if (cmp != 0) return cmp;
                    return string.Compare(ItemName(a.Id), ItemName(b.Id), System.StringComparison.CurrentCulture);
                });

            foreach (RoaInventory.Row row in rest)
            {
                string baseId = RoaArmorData.BaseId(row.Id);
                if (!RoaInventory.IsGear(baseId))
                {
                    tiles.Add(new ItemTile { Key = "bag:" + baseId + ":0", BaseId = baseId, RuntimeId = row.Id, Slot = string.Empty, Qty = row.Qty });
                    continue;
                }
                List<string> instances = Inventory.BagInstanceIds(baseId, row.Qty);
                for (int i = 0; i < instances.Count; i++)
                    tiles.Add(new ItemTile { Key = "bag:" + baseId + ":" + i, BaseId = baseId, RuntimeId = instances[i], Slot = string.Empty, Qty = 1 });
            }
            return tiles;
        }

        /// <summary>Вес одной плитки: экипировка лежит поштучно, стопка весит целиком.</summary>
        private static float TileWeight(RoaInventory.Row row)
        {
            return RoaItemData.Weight(row.Id) * (RoaInventory.IsGear(row.Id) ? 1 : Mathf.Max(1, row.Qty));
        }

        /// <summary>
        /// Привязать выбор к плитке свежего списка. Если именно эта плитка исчезла
        /// (последний экземпляр надели, сняли или выбросили), выбор переходит на
        /// соседнюю того же вида — иначе серия «выбросить» обрывалась бы на каждом шаге.
        /// </summary>
        private void ResolveSelectedTile(List<ItemTile> tiles)
        {
            if (string.IsNullOrEmpty(_selectedItemId)) { ClearSelection(); return; }
            int found = -1, sameKind = -1;
            bool wantEquipped = _selectedTileKey.StartsWith("eq:", StringComparison.Ordinal);
            for (int i = 0; i < tiles.Count; i++)
            {
                if (tiles[i].Key == _selectedTileKey) { found = i; break; }
                if (tiles[i].BaseId != _selectedItemId) continue;
                if (sameKind < 0 || tiles[i].Equipped == wantEquipped) sameKind = i;
            }
            if (found < 0) found = sameKind;
            if (found < 0) { ClearSelection(); return; }
            SelectTile(tiles[found]);
        }

        private void SelectTile(ItemTile tile)
        {
            _selectedItemId = tile.BaseId;
            _selectedTileKey = tile.Key;
            _selectedRuntimeId = tile.RuntimeId;
            _selectedSlot = tile.Slot;
        }

        private void ClearSelection()
        {
            _selectedItemId = string.Empty;
            _selectedTileKey = string.Empty;
            _selectedRuntimeId = string.Empty;
            _selectedSlot = string.Empty;
        }

        // --- КОЛОНКА ХАРАКТЕРИСТИК ------------------------------------------
        //
        // Строки создаются ОДИН раз и потом только меняют текст. Прежний экран
        // пересобирал списки через Destroy четыре раза в секунду; для колонки из
        // трёх десятков строк это мусор на каждом такте.

        private RectTransform _statsSelfContent;
        private RectTransform _statsEffectsContent;
        private Button _statsTabSelf;
        private Button _statsTabEffects;
        private Text _statsTabSelfLabel;
        private Text _statsTabEffectsLabel;
        private bool _statsShowEffects;
        private readonly Dictionary<string, Text> _statCells = new Dictionary<string, Text>();
        private readonly Dictionary<string, Text> _specialCells = new Dictionary<string, Text>();
        private readonly Dictionary<string, GameObject> _statRows = new Dictionary<string, GameObject>();

        private void BuildStatsColumn(RectTransform panel)
        {
            _statsTabSelf = TextButton("StatsTabSelf", panel, "Персонаж", 10, out _statsTabSelfLabel);
            Place_((RectTransform)_statsTabSelf.transform, 0f, 1f, 0f, 1f, new Vector2(316f, -54f), new Vector2(420f, -30f));
            _statsTabSelf.onClick.AddListener(() => SetStatsTab(false));

            _statsTabEffects = TextButton("StatsTabEffects", panel, "Эффекты", 10, out _statsTabEffectsLabel);
            Place_((RectTransform)_statsTabEffects.transform, 0f, 1f, 0f, 1f, new Vector2(426f, -54f), new Vector2(530f, -30f));
            _statsTabEffects.onClick.AddListener(() => SetStatsTab(true));

            RectTransform scrollArea = Child("StatsScroll", panel);
            Place_(scrollArea, 0f, 0f, 0f, 1f, new Vector2(316f, 6f), new Vector2(530f, -58f));
            var scroll = scrollArea.gameObject.AddComponent<ScrollRect>();
            scroll.horizontal = false;
            RoaUiScroll.Configure(scroll);
            scrollArea.gameObject.AddComponent<RectMask2D>();

            _statsSelfContent = StatsContent("StatsSelf", scrollArea);
            _statsEffectsContent = StatsContent("StatsEffects", scrollArea);
            scroll.content = _statsSelfContent;

            // SPECIAL переехал сюда вместе с закрытием отдельной страницы «Статус»:
            // это единственное место в клиенте, где игрок видит семь характеристик.
            AddStatGroup(_statsSelfContent, "ОСОБЫЕ");
            AddSpecialRow(_statsSelfContent);

            AddStatGroup(_statsSelfContent, "ОСНОВНОЕ");
            AddStatRow(_statsSelfContent, "hp", "Живучесть");
            AddStatRow(_statsSelfContent, "ap", "Очки действий");
            AddStatRow(_statsSelfContent, "speed", "Скорость");
            AddStatRow(_statsSelfContent, "carry", "Переносимый вес");
            AddStatRow(_statsSelfContent, "vision", "Обзор");
            AddStatRow(_statsSelfContent, "power", "Сила снаряжения");
            AddStatRow(_statsSelfContent, "heal", "Эффективность лечения");
            AddStatRow(_statsSelfContent, "regen", "Регенерация");

            AddStatGroup(_statsSelfContent, "ЗАЩИТА");
            foreach ((string id, string label) in ProtectionOrder)
                AddStatRow(_statsSelfContent, "prot:" + id, label);

            AddStatGroup(_statsSelfContent, "БОЙ");
            AddStatRow(_statsSelfContent, "hand", "Правая рука");
            AddStatRow(_statsSelfContent, "offhand", "Левая рука");
            AddStatRow(_statsSelfContent, "damage", "Урон");
            AddStatRow(_statsSelfContent, "range", "Дальность");
            AddStatRow(_statsSelfContent, "ammo", "Патроны");
            AddStatRow(_statsSelfContent, "weaponSkill", "Навык оружия");

            AddStatGroup(_statsSelfContent, "РАЗВИТИЕ");
            AddStatRow(_statsSelfContent, "level", "Уровень");
            AddStatRow(_statsSelfContent, "faction", "Фракция");
            AddStatRow(_statsSelfContent, "skillPoints", "Свободные очки навыков");
            AddStatRow(_statsSelfContent, "perkPoints", "Свободные перки");
            AddStatRow(_statsSelfContent, "focus", "Фокус");

            AddStatGroup(_statsEffectsContent, "СОСТОЯНИЕ");
            AddStatRow(_statsEffectsContent, "injuries", "Травмы");

            AddStatGroup(_statsEffectsContent, "АРТЕФАКТЫ");
            AddStatRow(_statsEffectsContent, "belt", "Пояс");
            AddStatRow(_statsEffectsContent, "beltTotals", "Итог пояса");
            AddStatRow(_statsEffectsContent, "artifactStatus", "Состояние");

            SetStatsTab(false);
        }

        /// <summary>Порядок типов защиты фиксирован: игрок читает колонку глазами, а не поиском.</summary>
        private static readonly (string id, string label)[] ProtectionOrder =
        {
            ("bullet", "Пуля"), ("explosion", "Взрыв"), ("energy", "Энергия"), ("fire", "Огонь"),
            ("electric", "Электр."), ("toxin", "Токсины"), ("radiation", "Радиация"), ("anomaly", "Аномалия")
        };

        private static RectTransform StatsContent(string name, RectTransform scrollArea)
        {
            RectTransform content = Child(name, scrollArea);
            content.anchorMin = new Vector2(0f, 1f);
            content.anchorMax = new Vector2(1f, 1f);
            content.pivot = new Vector2(0f, 1f);
            content.sizeDelta = Vector2.zero; // иначе Child оставляет 100x100
            var layout = content.gameObject.AddComponent<VerticalLayoutGroup>();
            layout.spacing = 2f;
            layout.padding = new RectOffset(6, 6, 6, 6);
            layout.childForceExpandHeight = false;
            layout.childControlHeight = true;
            layout.childForceExpandWidth = true;
            layout.childControlWidth = true;
            var fitter = content.gameObject.AddComponent<ContentSizeFitter>();
            fitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            return content;
        }

        private void SetStatsTab(bool effects)
        {
            _statsShowEffects = effects;
            if (_statsSelfContent != null) _statsSelfContent.gameObject.SetActive(!effects);
            if (_statsEffectsContent != null) _statsEffectsContent.gameObject.SetActive(effects);
            if (_statsTabSelfLabel != null)
            {
                _statsTabSelfLabel.color = effects ? RoaUiPalette.InkLabel : RoaUiPalette.Accent;
                _statsTabSelfLabel.fontStyle = effects ? FontStyle.Normal : FontStyle.Bold;
            }
            if (_statsTabEffectsLabel != null)
            {
                _statsTabEffectsLabel.color = effects ? RoaUiPalette.Accent : RoaUiPalette.InkLabel;
                _statsTabEffectsLabel.fontStyle = effects ? FontStyle.Bold : FontStyle.Normal;
            }
            _refreshAt = 0f;
        }

        private void AddStatGroup(RectTransform content, string caption)
        {
            RectTransform row = Child("Group:" + caption, content);
            row.gameObject.AddComponent<LayoutElement>().preferredHeight = 22f;
            Text title = Label("Title", row, 10, TextAnchor.LowerLeft, RoaUiPalette.Accent, FontStyle.Bold);
            title.text = caption;
            Place_(title.rectTransform, 0f, 0f, 1f, 1f, new Vector2(0f, 3f), new Vector2(0f, 0f));
            RectTransform line = Child("Rule", row);
            Place_(line, 0f, 0f, 1f, 0f, new Vector2(0f, 1f), new Vector2(0f, 2f));
            var image = line.gameObject.AddComponent<Image>();
            image.color = RoaUiPalette.Divider;
            image.raycastTarget = false;
        }

        /// <summary>Семь ячеек SPECIAL одной строкой: код сверху, число снизу.</summary>
        private void AddSpecialRow(RectTransform content)
        {
            string[] keys = { "str", "per", "end", "cha", "int", "agi", "luck" };
            string[] codes = { "МЩ", "НБ", "СТ", "ВЛ", "ИН", "РЕ", "ЧУ" };

            RectTransform row = Child("Special", content);
            row.gameObject.AddComponent<LayoutElement>().preferredHeight = 34f;
            for (int i = 0; i < keys.Length; i++)
            {
                RectTransform cell = Panel_(row, CellBg, CellBorder);
                Place_(cell, i / 7f, 0f, (i + 1) / 7f, 1f, new Vector2(1f, 0f), new Vector2(-1f, 0f));
                Text code = Label("Code", cell, 8, TextAnchor.UpperCenter, RoaUiPalette.InkLabel);
                code.horizontalOverflow = HorizontalWrapMode.Overflow;
                code.text = codes[i];
                Place_(code.rectTransform, 0f, 1f, 1f, 1f, new Vector2(0f, -13f), new Vector2(0f, -2f));
                Text value = Label("Value", cell, 14, TextAnchor.LowerCenter, SpecialValue, FontStyle.Bold);
                value.horizontalOverflow = HorizontalWrapMode.Overflow;
                Place_(value.rectTransform, 0f, 0f, 1f, 0f, new Vector2(0f, 1f), new Vector2(0f, 19f));
                _specialCells[keys[i]] = value;
            }
        }

        private void AddStatRow(RectTransform content, string id, string label)
        {
            RectTransform row = Child("Stat:" + id, content);
            row.gameObject.AddComponent<LayoutElement>().preferredHeight = 16f;
            Text caption = Label("Label", row, 10, TextAnchor.MiddleLeft, RoaUiPalette.InkLabel);
            caption.text = label;
            caption.horizontalOverflow = HorizontalWrapMode.Overflow;
            Place_(caption.rectTransform, 0f, 0f, 0.55f, 1f, Vector2.zero, Vector2.zero);
            Text value = Label("Value", row, 10, TextAnchor.MiddleRight, RoaUiPalette.InkPrimary);
            value.horizontalOverflow = HorizontalWrapMode.Overflow;
            Place_(value.rectTransform, 0.55f, 0f, 1f, 1f, Vector2.zero, Vector2.zero);
            _statCells[id] = value;
            _statRows[id] = row.gameObject;
        }

        /// <summary>Строка есть — значит, за ней стоит число. Пустую прячем, а не рисуем прочерк.</summary>
        private void SetStat(string id, string value, Color? color = null)
        {
            if (!_statCells.TryGetValue(id, out Text cell)) return;
            bool has = !string.IsNullOrEmpty(value);
            if (_statRows.TryGetValue(id, out GameObject row) && row.activeSelf != has) row.SetActive(has);
            if (!has) return;
            cell.text = value;
            cell.color = color ?? RoaUiPalette.InkPrimary;
        }

        // --- ЯЧЕЙКА НАДЕТОГО ПРЕДМЕТА ---------------------------------------

        /// <summary>
        /// Ячейка решётки: адрес задаётся клеткой (col,row) и охватом (wSpan,hSpan)
        /// при шаге 100 и зазоре 6. Крупные ячейки показывают больше — вес, тир и
        /// состояние; мелкие ограничиваются артом и именем.
        /// </summary>
        private void BuildEquipCell(RectTransform lattice, string slot, string title,
                                    int col, int row, int wSpan, int hSpan)
        {
            Button button = TextButton("Slot:" + slot, lattice, string.Empty, 9, out Text _);
            var rect = (RectTransform)button.transform;
            rect.anchorMin = rect.anchorMax = new Vector2(0f, 1f);
            rect.pivot = new Vector2(0f, 1f);
            rect.anchoredPosition = new Vector2(col * 100f, -row * 100f);
            rect.sizeDelta = new Vector2(wSpan * 100f - 6f, hSpan * 100f - 6f);
            var image = button.GetComponent<Image>();
            image.sprite = RoaUiPalette.Plate();
            image.type = Image.Type.Sliced;
            image.color = SlotBg;
            var outline = button.gameObject.AddComponent<Outline>();
            outline.effectColor = SlotBorder;
            outline.effectDistance = new Vector2(1f, -1f);

            bool big = wSpan > 1 || hSpan > 1;
            string slotId = slot;

            // Правый клик по слоту — то же меню, что и в списке; подсказка по надетому.
            RoaItemPopups.BindMenu(button.gameObject, () => BuildSlotContextOptions(slotId));
            var hover = button.gameObject.AddComponent<EquipCellHover>();
            hover.Owner = this; hover.Slot = slotId;

            var cell = new EquipCell { Button = button };

            cell.Type = Label("Type", rect, 8, TextAnchor.UpperLeft, RoaUiPalette.InkLabel);
            cell.Type.text = title.ToUpperInvariant();
            Place_(cell.Type.rectTransform, 0f, 1f, 1f, 1f, new Vector2(6f, -16f), new Vector2(-6f, -4f));

            cell.Name = Label("Name", rect, big ? 11 : 9, TextAnchor.UpperLeft, RoaUiPalette.InkPrimary);
            cell.Name.verticalOverflow = VerticalWrapMode.Truncate;
            Place_(cell.Name.rectTransform, 0f, 1f, 1f, 1f, new Vector2(6f, -34f), new Vector2(-6f, -16f));

            RectTransform artRect = Child("Art", rect);
            float art = big ? (hSpan > 1 ? 104f : 60f) : 46f;
            if (big && hSpan == 1)
            {
                artRect.anchorMin = artRect.anchorMax = new Vector2(0f, 0.5f);
                artRect.pivot = new Vector2(0f, 0.5f);
                artRect.anchoredPosition = new Vector2(10f, -4f);
            }
            else
            {
                artRect.anchorMin = artRect.anchorMax = new Vector2(0.5f, 0.5f);
                artRect.pivot = new Vector2(0.5f, 0.5f);
                artRect.anchoredPosition = new Vector2(0f, big ? -4f : -2f);
            }
            artRect.sizeDelta = new Vector2(art, art);
            cell.Art = artRect.gameObject.AddComponent<RawImage>();
            cell.Art.raycastTarget = false;

            cell.Empty = Label("Empty", rect, 12, TextAnchor.MiddleCenter, RoaUiPalette.InkMuted);
            cell.Empty.text = "—";
            Place_(cell.Empty.rectTransform, 0f, 0f, 1f, 1f, new Vector2(0f, 6f), new Vector2(0f, -30f));

            cell.Weight = Label("Weight", rect, 9, TextAnchor.LowerLeft, ScreenInk);
            Place_(cell.Weight.rectTransform, 0f, 0f, 0.5f, 0f, new Vector2(6f, 4f), new Vector2(0f, 16f));
            cell.Meta = Label("Meta", rect, 9, TextAnchor.LowerRight, RoaUiPalette.Accent);
            Place_(cell.Meta.rectTransform, 0.5f, 0f, 1f, 0f, new Vector2(0f, 4f), new Vector2(-6f, 16f));

            RectTransform bar = Child("Condition", rect);
            Place_(bar, 0f, 0f, 1f, 0f, new Vector2(1f, 1f), new Vector2(-1f, 3f));
            cell.Condition = bar.gameObject.AddComponent<Image>();
            cell.Condition.raycastTarget = false;
            cell.Condition.color = RoaUiPalette.InkPrimary;

            button.onClick.AddListener(() => OnItemsSlotClicked(slotId));
            _equipCells[slot] = cell;
        }
        private void OnItemsSlotClicked(string slot)
        {
            if (Inventory == null) return;
            Inventory.EquipmentSlots.TryGetValue(slot, out string current);
            string currentBase = RoaArmorData.BaseId(current ?? string.Empty);
            // Выбрана подходящая вещь из сумки — надеть (в том числе такую же на замену
            // надетой); иначе клик по занятому слоту снимает (equip-clear ×).
            bool bagTileSelected = !string.IsNullOrEmpty(_selectedItemId) && string.IsNullOrEmpty(_selectedSlot);
            if (bagTileSelected && RoaInventory.SlotFor(_selectedItemId) == slot)
            {
                SubmitEquip(slot, _selectedRuntimeId);
                return;
            }
            if (!string.IsNullOrEmpty(currentBase) && currentBase != "fists") SubmitUnequip(slot);
        }

        private void OnQuickSlotClicked(int index)
        {
            if (Quickbar == null) return;
            if (!string.IsNullOrEmpty(_selectedItemId) && Inventory != null && Inventory.IsQuickAssignable(_selectedItemId))
            {
                Quickbar.Assign(index, _selectedItemId);
                _itemsStatus.text = "Слот " + (index + 1) + ": " + ItemName(_selectedItemId);
            }
            else if (index < Quickbar.Slots.Count && !string.IsNullOrEmpty(Quickbar.Slots[index]))
            {
                Quickbar.ClearSlot(index);
                _itemsStatus.text = "Слот " + (index + 1) + " очищен.";
            }
            else _itemsStatus.text = "Выберите предмет для быстрого доступа.";
            _refreshAt = 0f;
        }

        private void RefreshItemsPanel()
        {
            JObject self = Socket != null && Socket.Session != null ? Socket.Session.Self : null;
            _itemsPanelName.text = (self?["name"]?.ToString() ?? "Странник").ToUpperInvariant();

            string clan = self?["socialState"]?["clan"]?["name"]?.ToString();
            string faction = RoaPipboy.FactionLabel(self?["worldFactionId"]?.ToString() ?? self?["factionId"]?.ToString());
            _invClanLine.text = string.IsNullOrEmpty(clan) ? faction : clan + " · " + faction;
            _invFundsLine.text = "Марки · " + CapsCount().ToString("N0", System.Globalization.CultureInfo.CurrentCulture);

            float capacity = Mathf.Max(0.01f, Inventory.CarryCapacity);
            float share = Inventory.CarryWeight / capacity;
            _weightFill.anchorMax = new Vector2(Mathf.Clamp01(share), 1f);
            _weightFillImage.color = share > 1f ? RoaUiPalette.Negative
                : share > 0.85f ? RoaUiPalette.Accent : RoaUiPalette.InkPrimary;

            int filled = 0;
            foreach (KeyValuePair<string, EquipCell> entry in _equipCells)
            {
                EquipCell cell = entry.Value;
                string runtimeId = Inventory.EquipmentSlots.TryGetValue(entry.Key, out string id) ? id : string.Empty;
                string baseId = RoaArmorData.BaseId(runtimeId ?? string.Empty);
                bool has = !string.IsNullOrEmpty(baseId) && baseId != "fists";
                if (has) filled++;

                cell.Art.texture = has ? RoaItemCategories.Art(baseId) : null;
                cell.Art.enabled = has && cell.Art.texture != null;
                cell.Empty.gameObject.SetActive(!has);
                cell.Name.text = has ? ItemName(baseId) : string.Empty;
                cell.Name.color = has ? RoaUiPalette.TierInk(RoaGearData.Tier(baseId)) : RoaUiPalette.InkLabel;

                cell.Weight.text = has ? RoaItemData.Weight(baseId).ToString("0.#") + " кг" : string.Empty;

                // Состояние показываем только у того, что вообще изнашивается:
                // у пояса и детектора шкалы прочности нет, и рисовать её — врать.
                bool wears = has && Inventory.IsRepairable(baseId);
                float condition = wears ? Inventory.ConditionPercent(runtimeId) : 0f;
                int tier = has ? RoaGearData.Tier(baseId) : 0;
                string tierLabel = tier > 0 ? RoaGearData.TierShortLabel(tier) : string.Empty;
                string metaText = wears ? condition.ToString("0") + "%" : string.Empty;
                if (!string.IsNullOrEmpty(tierLabel))
                    metaText = string.IsNullOrEmpty(metaText) ? tierLabel : tierLabel + " · " + metaText;
                cell.Meta.text = metaText;

                cell.Condition.enabled = wears;
                if (wears)
                {
                    var barRect = (RectTransform)cell.Condition.transform;
                    barRect.anchorMax = new Vector2(Mathf.Clamp01(condition / 100f), 0f);
                    cell.Condition.color = condition < 25f ? RoaUiPalette.Negative
                        : condition < 60f ? RoaUiPalette.Accent : RoaUiPalette.InkPrimary;
                }

                bool highlight = !string.IsNullOrEmpty(_selectedItemId) && RoaInventory.SlotFor(_selectedItemId) == entry.Key;
                cell.Button.GetComponent<Outline>().effectColor = highlight ? AccentWarm
                    : has ? EquippedSlotBorder : SlotBorder;
            }
            _itemsPanelSlots.text = filled + "/" + RoaInventory.SlotCount + " СЛОТОВ";

            int power = RoaGearData.PowerTotal(Inventory.EquipmentSlots,
                itemId => Mathf.RoundToInt(Inventory.ConditionOf(itemId)));
            _gearPowerLine.text = "СИЛА СНАРЯЖЕНИЯ · " + power;

            RefreshStatsColumn(self);

            if (Quickbar != null)
            {
                for (int i = 0; i < _quickSlots.Count; i++)
                {
                    string item = i < Quickbar.Slots.Count ? Quickbar.Slots[i] : null;
                    _quickSlots[i].label.text = Quickbar.SlotLabel(i, item);
                    _quickSlots[i].label.color = string.IsNullOrEmpty(item) ? ScreenInkDim : SlotName;
                }
            }
        }

        /// <summary>
        /// Колонка чисел. Правило одно: нет числа — нет строки. Единственное
        /// исключение — нулевая защита: её показываем приглушённой, потому что
        /// «защиты нет» это тоже сведение, и игрок обязан его получить до боя.
        /// </summary>
        private void RefreshStatsColumn(JObject self)
        {
            if (_statsShowEffects) { RefreshEffectsColumn(self); return; }

            JObject special = self?["special"] as JObject;
            foreach (KeyValuePair<string, Text> cell in _specialCells)
                cell.Value.text = (special?[cell.Key]?.ToObject<int>() ?? 5).ToString();

            SetStat("hp", Hud != null ? Hud.Hp + " / " + Mathf.Max(1, Hud.MaxHp) : null);
            SetStat("ap", Hud != null ? Mathf.FloorToInt(Hud.Ap) + " / " + Mathf.Max(1, Hud.MaxAp) : null);
            SetStat("speed", Player != null ? Player.Speed.ToString("0.0") + " м/с" : null);
            SetStat("carry", Inventory.CarryCapacity.ToString("0") + " кг");
            SetStat("vision", Fog != null ? Fog.Radius + " кл." : null);
            SetStat("power", RoaGearData.PowerTotal(Inventory.EquipmentSlots,
                itemId => Mathf.RoundToInt(Inventory.ConditionOf(itemId))).ToString());

            JObject effects = self?["artifactEffects"] as JObject;
            float heal = effects?["medkitEffectPct"]?.ToObject<float>() ?? 0f;
            SetStat("heal", Mathf.Approximately(heal, 0f) ? null : (heal > 0f ? "+" : string.Empty) + heal.ToString("0.#") + " %");
            float regen = effects?["regenHpPerSecond"]?.ToObject<float>() ?? 0f;
            // Подпись прямо называет источник: естественной регенерации в игре нет,
            // и без пояса эта строка обязана исчезать, а не показывать ноль.
            SetStat("regen", Mathf.Approximately(regen, 0f) ? null : regen.ToString("0.##") + " ОЗ/с (пояс)");

            JObject protection = self?["combatProtection"] as JObject;
            foreach ((string id, string _) in ProtectionOrder)
            {
                JToken row = protection?[id];
                if (row == null) { SetStat("prot:" + id, null); continue; }
                int threshold = row["threshold"]?.ToObject<int>() ?? 0;
                int percent = row["protection"]?.ToObject<int>() ?? row["resistance"]?.ToObject<int>() ?? 0;
                bool none = threshold == 0 && percent == 0;
                SetStat("prot:" + id, "порог " + threshold + " · " + percent + " %",
                        none ? RoaUiPalette.InkMuted : RoaUiPalette.InkPrimary);
            }

            string weaponId = Inventory.EquipmentSlots.TryGetValue("weapon", out string w) ? RoaArmorData.BaseId(w) : string.Empty;
            string offhandId = Inventory.EquipmentSlots.TryGetValue("offhand", out string o) ? RoaArmorData.BaseId(o) : string.Empty;
            string heldId = !string.IsNullOrEmpty(weaponId) && weaponId != "fists" ? weaponId
                : (!string.IsNullOrEmpty(offhandId) ? offhandId : "fists");
            SetStat("hand", !string.IsNullOrEmpty(weaponId) && weaponId != "fists" ? ItemName(weaponId) : "Кулаки");
            SetStat("offhand", !string.IsNullOrEmpty(offhandId) ? ItemName(offhandId) : null);

            RoaWeaponData.Weapon weapon = RoaWeaponData.Get(heldId);
            SetStat("damage", weapon.DmgMin + "-" + weapon.DmgMax);
            SetStat("range", RoaGearData.Range(heldId).ToString("0.##"));
            // Магазин и запас сервер шлёт только для активного оружия — для всего
            // остального честнее назвать тип патрона, чем выдумывать числа.
            SetStat("ammo", string.IsNullOrEmpty(weapon.AmmoType) ? null
                : Hud != null && Hud.MagSize > 0
                    ? Hud.Loaded + " / " + Hud.MagSize + " · запас " + Hud.ReserveAmmo
                    : RoaWeaponData.AmmoLabel(weapon.AmmoType));
            SetStat("weaponSkill", Hud != null ? Hud.WeaponSkillPercent + " %" : null);

            SetStat("level", self?["level"]?.ToObject<int>().ToString());
            SetStat("faction", RoaPipboy.FactionLabel(self?["worldFactionId"]?.ToString() ?? self?["factionId"]?.ToString()));
            int skillPoints = self?["skillPoints"]?.ToObject<int>() ?? 0;
            SetStat("skillPoints", skillPoints > 0 ? skillPoints.ToString() : null, RoaUiPalette.Accent);
            int perkPoints = self?["talentPoints"]?.ToObject<int>() ?? self?["perkPoints"]?.ToObject<int>() ?? 0;
            SetStat("perkPoints", perkPoints > 0 ? perkPoints.ToString() : null, RoaUiPalette.Accent);
            // Фокус премиума: тратится у станков участков на возврат материалов.
            SetStat("focus", RoaCraftingPlots.FocusText(self?["account"] as JObject));
        }

        private void RefreshEffectsColumn(JObject self)
        {
            JObject injuries = self?["injuries"] as JObject;
            var names = new List<string>();
            if (injuries?["brokenArm"]?.ToObject<bool>() == true) names.Add("перелом руки");
            if (injuries?["brokenLeg"]?.ToObject<bool>() == true) names.Add("перелом ноги");
            if (injuries?["concussion"]?.ToObject<bool>() == true) names.Add("сотрясение");
            if (injuries?["infection"]?.ToObject<bool>() == true) names.Add("инфекция");
            SetStat("injuries", names.Count > 0 ? string.Join(" · ", names) : "нет",
                    names.Count > 0 ? RoaUiPalette.Negative : RoaUiPalette.InkPrimary);


            int belt = 0;
            foreach (KeyValuePair<string, string> entry in Inventory.EquipmentSlots)
                if (entry.Key == "artifactBelt" && !string.IsNullOrEmpty(entry.Value)) belt++;
            int capacity = self?["artifactBeltCapacity"]?.ToObject<int>() ?? 0;
            SetStat("belt", capacity > 0 ? belt + " / " + capacity : null);
            string totals = BeltTotalsLine(self?["artifactEffects"] as JObject);
            SetStat("beltTotals", string.IsNullOrEmpty(totals) ? null : totals);
            SetStat("artifactStatus", string.IsNullOrEmpty(Inventory.ArtifactStatus) ? null : Inventory.ArtifactStatus);
        }
        /// <summary>
        /// Карточка предмета 102x96. Шесть зон вместо прежних трёх: категория и
        /// состояние сверху, имя цветом тира, арт, вес и калибр снизу, полоска
        /// износа по нижней кромке. Всё, кроме имени, появляется только когда за
        /// ним стоит число — пустых подписей на карточке нет.
        /// </summary>
        private ItemCardView BuildItemCard(ItemTile tile)
        {
            // Дальше карточка читает вид предмета; экземпляр нужен только износу и действиям.
            var row = new RoaInventory.Row { Id = tile.BaseId, Qty = tile.Qty };
            var card = new GameObject("Item:" + tile.Key, typeof(RectTransform));
            card.transform.SetParent(_itemsGrid, false);
            var image = card.AddComponent<Image>();
            var view = new ItemCardView { Root = card, Tile = tile, Background = image };
            bool equipped = tile.Equipped;
            image.sprite = RoaUiPalette.Plate();
            image.type = Image.Type.Sliced;
            image.color = tile.Key == _selectedTileKey ? RoaUiPalette.TileSelected : RoaUiPalette.TileBg;
            var outline = card.AddComponent<Outline>();
            outline.effectColor = equipped ? RoaUiPalette.EquippedEdge : RoaUiPalette.TileBorder;
            outline.effectDistance = new Vector2(1f, -1f);

            var rect = (RectTransform)card.transform;

            // Верхняя строка: к какому разделу предмет относится. Берём подпись
            // категории, а не RoaItemInfo.Type — там у десяти записей лежит
            // английский ключ слота, и карточка прочлась бы как «helmet».
            Text meta = Label("Meta", rect, 9, TextAnchor.UpperLeft, RoaUiPalette.InkLabel);
            view.Meta = meta;
            meta.horizontalOverflow = HorizontalWrapMode.Overflow;
            meta.text = equipped ? "НАДЕТО" : RoaItemCategories.Label(RoaItemCategories.Category(row.Id));
            if (equipped) meta.color = RoaUiPalette.EquippedEdge;
            Place_(meta.rectTransform, 0f, 1f, 0.62f, 1f, new Vector2(5f, -16f), new Vector2(0f, -3f));

            // Состояние — только у того, что изнашивается.
            bool wears = Inventory != null && Inventory.IsRepairable(row.Id);
            float condition = !wears ? 0f
                : equipped ? Inventory.ConditionPercent(tile.RuntimeId)
                : Inventory.BagConditionPercent(tile.RuntimeId);
            if (wears)
            {
                Text state = Label("Condition", rect, 9, TextAnchor.UpperRight, RoaUiPalette.Accent);
                view.Condition = state;
                state.horizontalOverflow = HorizontalWrapMode.Overflow;
                state.text = condition.ToString("0") + "%";
                Place_(state.rectTransform, 0.62f, 1f, 1f, 1f, new Vector2(0f, -16f), new Vector2(-5f, -3f));
            }

            Text name = Label("Name", rect, 10, TextAnchor.UpperLeft, RoaUiPalette.TierInk(RoaGearData.Tier(row.Id)));
            view.Name = name;
            name.horizontalOverflow = HorizontalWrapMode.Wrap;
            name.verticalOverflow = VerticalWrapMode.Truncate;
            name.text = ItemName(row.Id);
            Place_(name.rectTransform, 0f, 1f, 1f, 1f, new Vector2(5f, -38f), new Vector2(-5f, -16f));

            RectTransform artRect = Child("Art", rect);
            view.Art = artRect;
            artRect.anchorMin = artRect.anchorMax = new Vector2(0.5f, 0f);
            artRect.pivot = new Vector2(0.5f, 0f);
            artRect.anchoredPosition = new Vector2(0f, 16f);
            artRect.sizeDelta = new Vector2(50f, 50f);
            var art = artRect.gameObject.AddComponent<RawImage>();
            Sprite inventoryIcon = RoaApocalypseItemIcons.ForInventory(row.Id);
            art.texture = inventoryIcon != null ? inventoryIcon.texture : null;
            if (inventoryIcon != null)
            {
                Rect source = inventoryIcon.textureRect;
                art.uvRect = new Rect(source.x / art.texture.width, source.y / art.texture.height,
                    source.width / art.texture.width, source.height / art.texture.height);
            }
            if (art.texture != null)
                view.ArtSourceSize = new Vector2(Mathf.Abs(art.texture.width * art.uvRect.width),
                    Mathf.Abs(art.texture.height * art.uvRect.height));
            art.raycastTarget = false;
            art.enabled = art.texture != null;

            // Бейдж горячей клавиши рисуем ТОЛЬКО когда предмет действительно
            // назначен: пустой квадрат обещал бы игроку несуществующую привязку.
            // Keep the badge ready for a quick-slot assignment while this card is open.
            {
                RectTransform badge = Child("Quick", rect);
                view.Quick = badge;
                badge.anchorMin = badge.anchorMax = new Vector2(0f, 0f);
                badge.pivot = new Vector2(0f, 0f);
                badge.anchoredPosition = new Vector2(4f, 3f);
                badge.sizeDelta = new Vector2(14f, 14f);
                var badgeImage = badge.gameObject.AddComponent<Image>();
                badgeImage.sprite = RoaUiPalette.Plate();
                badgeImage.type = Image.Type.Sliced;
                badgeImage.color = FrameBg;
                badgeImage.raycastTarget = false;
                Text badgeLabel = Label("Label", badge, 9, TextAnchor.MiddleCenter, RoaUiPalette.Accent);
                view.QuickLabel = badgeLabel;
                badgeLabel.horizontalOverflow = HorizontalWrapMode.Overflow;
                Stretch(badgeLabel.rectTransform, 0f);
            }

            float weight = RoaItemData.Weight(row.Id) * Mathf.Max(1, row.Qty);
            Text weightText = Label("Weight", rect, 9, TextAnchor.LowerLeft, ScreenInk);
            view.Weight = weightText;
            weightText.horizontalOverflow = HorizontalWrapMode.Overflow;
            weightText.text = weight >= 1f ? weight.ToString("0.#") + " кг"
                                           : Mathf.RoundToInt(weight * 1000f) + " г";
            Place_(weightText.rectTransform, 0f, 0f, 0.55f, 0f, new Vector2(5f, 3f), new Vector2(0f, 15f));

            // Правый нижний угол: количество для стопки, иначе калибр у ствола,
            // иначе тир. Боезапас сервер шлёт только для активного оружия, поэтому
            // на карточке в сумке его нет — там честнее назвать патрон.
            string corner = string.Empty;
            if (row.Qty > 1) corner = "×" + row.Qty;
            else if (Inventory != null && Inventory.IsFirearmItem(row.Id))
                corner = RoaWeaponData.AmmoLabel(RoaWeaponData.Get(row.Id).AmmoType);
            else
            {
                int tier = RoaGearData.Tier(row.Id);
                if (tier > 0) corner = RoaGearData.TierShortLabel(tier);
            }
            {
                Text cornerText = Label("Corner", rect, 9, TextAnchor.LowerRight, RoaUiPalette.Accent);
                view.Corner = cornerText;
                cornerText.horizontalOverflow = HorizontalWrapMode.Overflow;
                cornerText.text = corner;
                Place_(cornerText.rectTransform, 0.55f, 0f, 1f, 0f, new Vector2(0f, 3f), new Vector2(-5f, 15f));
            }

            if (wears)
            {
                RectTransform bar = Child("ConditionBar", rect);
                bar.anchorMin = new Vector2(0f, 0f);
                bar.anchorMax = new Vector2(Mathf.Clamp01(condition / 100f), 0f);
                bar.offsetMin = new Vector2(1f, 1f);
                bar.offsetMax = new Vector2(-1f, 3f);
                var barImage = bar.gameObject.AddComponent<Image>();
                view.ConditionBar = barImage;
                barImage.raycastTarget = false;
                barImage.color = condition < 25f ? RoaUiPalette.Negative
                    : condition < 60f ? RoaUiPalette.Accent : RoaUiPalette.InkPrimary;
            }

            var button = card.AddComponent<Button>();
            button.targetGraphic = image;
            button.onClick.AddListener(() => OnCardClicked(view.Tile));
            // Подсказка (showTooltip) и контекстное меню правой кнопкой (showItemContextMenu web 03d:229).
            view.Hover = card.AddComponent<ItemCardHover>();
            view.Hover.Owner = this;
            view.Hover.Card = view;
            RoaItemPopups.BindMenu(card, () => { SelectTile(view.Tile); _refreshAt = 0f; return BuildItemContextOptions(view.Tile); });
            ApplyItemCardLayout(view, _compactLayout == true);
            return view;
        }

        private static Vector2 FitItemCardArt(Vector2 source, float extent)
        {
            if (!(source.x > 0f) || !(source.y > 0f)
                || float.IsInfinity(source.x) || float.IsInfinity(source.y))
                return new Vector2(extent, extent);
            return source * (extent / Mathf.Max(source.x, source.y));
        }

        private static void ApplyItemCardLayout(ItemCardView view, bool compact)
        {
            view.Meta.fontSize = compact ? 11 : 10;
            view.Name.fontSize = compact ? 14 : 13;
            view.Name.fontStyle = FontStyle.Bold;
            view.Name.alignment = TextAnchor.MiddleLeft;
            view.Weight.fontSize = view.Corner.fontSize = compact ? 12 : 10;
            if (view.Condition != null) view.Condition.fontSize = compact ? 12 : 10;
            Place_(view.Meta.rectTransform, 0, 1, .62f, 1, new Vector2(5, compact ? -18 : -16), new Vector2(0, -3));
            if (view.Condition != null) Place_(view.Condition.rectTransform, .62f, 1, 1, 1, new Vector2(0, compact ? -18 : -16), new Vector2(-5, -3));
            Place_(view.Name.rectTransform, 0, 0, 1, 0, new Vector2(7, 21), new Vector2(-7, 55));
            float artExtent = compact ? 58f : 54f;
            Vector2 artSize = FitItemCardArt(view.ArtSourceSize, artExtent);
            view.Art.anchoredPosition = new Vector2(0, 55f + (artExtent - artSize.y) * .5f);
            view.Art.sizeDelta = artSize;
            Place_(view.Weight.rectTransform, 0, 0, .55f, 0, new Vector2(view.QuickIndex >= 0 ? compact ? 26 : 22 : 5, 3), new Vector2(0, compact ? 18 : 15));
            Place_(view.Corner.rectTransform, .55f, 0, 1, 0, new Vector2(0, 3), new Vector2(-5, compact ? 18 : 15));
            view.QuickLabel.fontSize = compact ? 12 : 9;
            view.Quick.sizeDelta = compact ? new Vector2(18, 18) : new Vector2(14, 14);
        }

        private void RefreshItemCard(ItemCardView view, ItemTile tile, bool showQuickBadge)
        {
            // Handlers read this current tile, including the authoritative runtime id
            // when a weapon instance moves to another bag position after a transaction.
            bool quantityChanged = !view.Initialized || view.Tile.Qty != tile.Qty;
            view.Tile = tile;
            bool selected = tile.Key == _selectedTileKey;
            if (!view.Initialized || selected != view.Selected)
                view.Background.color = selected ? RoaUiPalette.TileSelected : RoaUiPalette.TileBg;
            view.Selected = selected;
            if (view.Condition != null)
            {
                float condition = tile.Equipped ? Inventory.ConditionPercent(tile.RuntimeId) : Inventory.BagConditionPercent(tile.RuntimeId);
                if (!view.Initialized || !view.ConditionPercent.Equals(condition))
                {
                    view.Condition.text = condition.ToString("0") + "%";
                    view.ConditionBar.rectTransform.anchorMax = new Vector2(Mathf.Clamp01(condition / 100f), 0f);
                    view.ConditionBar.color = condition < 25f ? RoaUiPalette.Negative
                        : condition < 60f ? RoaUiPalette.Accent : RoaUiPalette.InkPrimary;
                    view.ConditionPercent = condition;
                }
            }

            int quickIndex = showQuickBadge ? QuickSlotOf(tile.BaseId) : -1;
            if (view.QuickIndex != quickIndex)
            {
                bool quick = quickIndex >= 0;
                view.Quick.gameObject.SetActive(quick);
                if (quick) view.QuickLabel.text = (quickIndex + 1).ToString();
                view.Weight.rectTransform.offsetMin = new Vector2(quick ? _compactLayout == true ? 26f : 22f : 5f, 3f);
                view.QuickIndex = quickIndex;
            }
            if (quantityChanged)
            {
                float weight = RoaItemData.Weight(tile.BaseId) * Mathf.Max(1, tile.Qty);
                view.Weight.text = weight >= 1f ? weight.ToString("0.#") + " кг" : Mathf.RoundToInt(weight * 1000f) + " г";
                string corner = tile.Qty > 1 ? "×" + tile.Qty
                    : Inventory.IsFirearmItem(tile.BaseId) ? RoaWeaponData.AmmoLabel(RoaWeaponData.Get(tile.BaseId).AmmoType)
                    : RoaGearData.Tier(tile.BaseId) > 0 ? RoaGearData.TierShortLabel(RoaGearData.Tier(tile.BaseId)) : string.Empty;
                view.Corner.gameObject.SetActive(!string.IsNullOrEmpty(corner));
                view.Corner.text = corner;
            }
            view.Initialized = true;
            view.Hover.Refresh();
        }

        private int QuickSlotOf(string baseId)
        {
            if (Quickbar == null || string.IsNullOrEmpty(baseId)) return -1;
            for (int i = 0; i < Quickbar.Slots.Count; i++)
                if (Quickbar.Slots[i] == baseId) return i;
            return -1;
        }

        /// <summary>
        /// Обычный клик выбирает предмет, SHIFT — сразу экипирует. Полоса подсказок
        /// обещает игроку именно это, и обещание обязано быть правдой.
        /// </summary>
        private void OnCardClicked(ItemTile tile)
        {
            SelectTile(tile);
            _refreshAt = 0f;
            if (Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift)) OnEquipClicked();
        }

        /// <summary>Порядок типов compareItemEntries('type') web: оружие, броня, патроны, мед., инструменты, материалы, разное.</summary>
        private static int CategoryOrder(string id)
        {
            switch (RoaItemCategories.Category(id))
            {
                case "weapons": return 1;
                case "armor": return 2;
                case "ammo": return 3;
                case "aid": return 4;
                case "tools": return 5;
                case "materials": return 6;
                default: return id == "silver" ? 9 : 7;
            }
        }

        private void RefreshSelection()
        {
            bool hasSelection = !string.IsNullOrEmpty(_selectedItemId);
            bool equipped = hasSelection && !string.IsNullOrEmpty(_selectedSlot);
            _selectedTitle.text = hasSelection
                ? "Выбрано: " + ItemName(_selectedItemId) + (equipped ? " · надето" : string.Empty)
                : "Выберите предмет";
            if (!string.IsNullOrEmpty(Inventory.ArtifactStatus)) _selectedTitle.text += "   ·   " + Inventory.ArtifactStatus;

            bool hasArtifact = hasSelection && Inventory.ArtifactsFor(_selectedItemId).Count > 0;
            _equipButton.gameObject.SetActive(hasSelection && (equipped || hasArtifact || RoaInventory.SlotFor(_selectedItemId) != null));
            _useButton.gameObject.SetActive(hasSelection && Inventory.IsQuickAssignable(_selectedItemId));
            _dropButton.gameObject.SetActive(hasSelection && !equipped);
            _modifyButton.gameObject.SetActive(hasSelection && RoaWeaponModificationData.IsFirearm(_selectedItemId));
            _equipLabel.text = hasArtifact ? "Артефакт…" : equipped ? "Снять" : "Экипировать";
            LayoutCompactActions();
        }

        private void OnEquipClicked()
        {
            if (string.IsNullOrEmpty(_selectedItemId) || Inventory == null) return;
            if (Inventory.ArtifactsFor(_selectedItemId).Count > 0)
            {
                RoaItemPopups.Instance?.ShowMenu(BuildArtifactContextOptions(_selectedItemId));
                return;
            }

            if (!string.IsNullOrEmpty(_selectedSlot)) { SubmitUnequip(_selectedSlot); return; }

            string slot = RoaInventory.SlotFor(_selectedItemId);
            if (slot == null) { _itemsStatus.text = "Этот предмет не экипируется."; return; }
            SubmitEquip(slot, _selectedRuntimeId);
        }

        /// <summary>
        /// Надеть именно этот экземпляр. После ответа выбор переходит на надетую
        /// плитку: кнопка сразу читается «Снять», а не предлагает надеть следующий
        /// такой же предмет из сумки.
        /// </summary>
        private void SubmitEquip(string slot, string runtimeId)
        {
            string baseId = RoaArmorData.BaseId(runtimeId);
            Submit(Inventory.SubmitEquipmentAction(slot, runtimeId, ack =>
            {
                OnActionAck(ack);
                if (ack == null || ack["ok"]?.ToObject<bool>() != true || _selectedItemId != baseId) return;
                string target = null;
                foreach (KeyValuePair<string, string> entry in Inventory.EquipmentSlots)
                {
                    if (RoaArmorData.BaseId(entry.Value) != baseId) continue;
                    // Двуручное, надетое «в левую», сервер кладёт в правую — слот берём из ответа.
                    if (runtimeId != baseId && entry.Value == runtimeId) { target = entry.Key; break; }
                    if (target == null || entry.Key == slot) target = entry.Key;
                }
                if (target != null) _selectedTileKey = "eq:" + target;
            }), "Экипирую…");
        }

        /// <summary>Снять вещь из слота; выбор уходит за ней в сумку.</summary>
        private void SubmitUnequip(string slot)
        {
            Inventory.EquipmentSlots.TryGetValue(slot, out string runtimeId);
            string baseId = RoaArmorData.BaseId(runtimeId ?? string.Empty);
            Submit(Inventory.SubmitEquipmentAction(slot, string.Empty, ack =>
            {
                OnActionAck(ack);
                if (ack == null || ack["ok"]?.ToObject<bool>() != true || _selectedTileKey != "eq:" + slot) return;
                int copy = RoaInventory.IsGear(baseId)
                    ? Mathf.Max(0, Inventory.BagInstanceIds(baseId, Inventory.CountOf(baseId)).IndexOf(runtimeId))
                    : 0;
                _selectedTileKey = "bag:" + baseId + ":" + copy;
            }), "Снимаю…");
        }

        private Button _modifyButton;

        /// <summary>Контекстное «Модификация» web (03d:250): только огнестрел.</summary>
        private void OnModifyClicked()
        {
            if (string.IsNullOrEmpty(_selectedItemId) || Inventory == null) return;
            if (Inventory.OpenWorkbench(_selectedRuntimeId)) Close();
            else _itemsStatus.text = Inventory.ActionStatus;
        }

        /// <summary>Динамическая часть строки характеристик: состояние и магазин, как itemStatLine web.</summary>
        private string ItemExtraStat(string baseId, float tileCondition = -1f)
        {
            var parts = new List<string>();
            // У плитки состояние своё: запасной ствол не должен показывать износ надетого.
            if (Inventory != null && (Inventory.IsRepairable(baseId)))
                parts.Add("состояние " + Mathf.RoundToInt(tileCondition >= 0f ? tileCondition : Inventory.ConditionPercent(baseId)) + "%");
            // Пояс показывает, что он сейчас даёт и где потолок: до этого итог
            // эффектов считался на сервере, но игроку его никто не показывал.
            if (baseId != null && baseId.StartsWith("artifactBelt", StringComparison.Ordinal))
            {
                string totals = BeltTotalsLine(Pipboy?.Self?["artifactEffects"] as JObject);
                if (!string.IsNullOrEmpty(totals)) parts.Add(totals);
            }
            var artifacts = Inventory != null ? Inventory.ArtifactsFor(baseId) : new List<JObject>();
            if (artifacts.Count > 0)
            {
                parts.Add(ArtifactCardSummary(artifacts[0], artifacts.Count));
                string note = artifacts[0]["implementationNote"]?.ToString();
                if (!string.IsNullOrEmpty(note)) parts.Add(note);
            }
            return parts.Count > 0 ? string.Join(" · ", parts) : null;
        }

        /// <summary>
        /// Итог пояса одной строкой: что он сейчас даёт и где потолок. Потолки
        /// приходят с сервера вместе с эффектами; без них игрок не понимает,
        /// почему четвёртая «Пружина» уже ничего не добавляет.
        /// </summary>
        public static string BeltTotalsLine(JObject effects)
        {
            if (effects == null) return string.Empty;
            int count = (effects["artifactTypeIds"] as JArray)?.Count ?? 0;
            if (count == 0) return "пояс пуст";
            JObject caps = effects["caps"] as JObject;
            var parts = new List<string>();
            AddTotal(parts, "скорость", effects["speedPct"]?.Value<float>() ?? 0f, caps?["speedPct"]?.Value<float>() ?? 0f, true, string.Empty);
            AddTotal(parts, "груз", effects["carryKg"]?.Value<float>() ?? 0f, caps?["carryKg"]?.Value<float>() ?? 0f, false, " кг");
            AddTotal(parts, "регенерация", effects["regenHpPerSecond"]?.Value<float>() ?? 0f,
                caps?["regenHpPerSecond"]?.Value<float>() ?? 0f, false, " HP/с");
            AddTotal(parts, "ближний урон", effects["meleeDamagePct"]?.Value<float>() ?? 0f, 0f, true, string.Empty);
            if (parts.Count == 0) return "артефактов на поясе: " + count;
            return "пояс (" + count + "): " + string.Join(", ", parts);
        }

        private static void AddTotal(List<string> parts, string name, float value, float cap, bool percent, string unit)
        {
            if (Mathf.Abs(value) < 0.0005f) return;
            string shown = percent
                ? (value > 0f ? "+" : string.Empty) + Mathf.RoundToInt(value * 100f) + "%"
                : (value > 0f ? "+" : string.Empty) + value.ToString("0.#") + unit;
            if (cap > 0f)
            {
                shown += value >= cap - 0.0005f
                    ? " (предел)"
                    : " (до " + (percent ? "+" + Mathf.RoundToInt(cap * 100f) + "%" : "+" + cap.ToString("0.#") + unit) + ")";
            }
            parts.Add(name + " " + shown);
        }

        /// <summary>
        /// Карточка артефакта: тир в цвете шкалы экипировки (RoaGearData.TierTint),
        /// статус, раскрытые свойства или пометка, что они скрыты до стабилизации,
        /// цена стабилизации и выход разбора. Все данные — из записи сервера.
        /// </summary>
        public static string ArtifactCardSummary(JObject record, int count)
        {
            if (record == null) return string.Empty;
            int tier = record["tier"]?.Value<int>() ?? 0;
            string tierHex = ColorUtility.ToHtmlStringRGB(RoaGearData.TierTint(tier));
            string tierLabel = tier > 0
                ? "<color=#" + tierHex + ">" + (record["tierShort"]?.ToString() ?? RoaGearData.TierShortLabel(tier))
                    + " " + (record["tierName"]?.ToString() ?? string.Empty).Trim() + "</color>"
                : string.Empty;
            bool stabilized = record["stabilized"]?.Value<bool>() == true && record["hot"]?.Value<bool>() != true;
            var parts = new List<string>();
            if (!string.IsNullOrEmpty(tierLabel)) parts.Add(tierLabel);
            parts.Add(stabilized ? "стабильный" : "сырой");
            if (count > 1) parts.Add("экз. ×" + count);
            JObject properties = record["properties"] as JObject;
            if (stabilized && properties != null)
            {
                // После стабилизации показываются точные значения экземпляра, а не
                // типовое описание вида: сервер присылает primary/secondary/drawback.
                string values = ArtifactEffectList(properties["primary"], properties["secondary"]);
                if (!string.IsNullOrEmpty(values)) parts.Add(values);
                else
                {
                    string benefit = record["benefit"]?.ToString();
                    if (!string.IsNullOrEmpty(benefit)) parts.Add(benefit);
                }
                string drawbacks = ArtifactEffectList(null, properties["drawback"]);
                if (!string.IsNullOrEmpty(drawbacks)) parts.Add("недостатки: " + drawbacks);
                else
                {
                    string cost = record["cost"]?.ToString();
                    if (!string.IsNullOrEmpty(cost)) parts.Add("недостатки: " + cost);
                }
            }
            else
            {
                parts.Add("свойства скрыты до стабилизации");
                string source = ArtifactSourceLabel(record["sourceAnomalyType"]?.ToString());
                if (!string.IsNullOrEmpty(source)) parts.Add("источник: " + source);
                parts.Add("стабилизация: " + ArtifactCostLabel(record["stabilizationCost"] as JObject));
            }
            string salvage = ArtifactYieldLabel(record["salvageYields"] as JArray);
            if (!string.IsNullOrEmpty(salvage)) parts.Add("разбор: " + salvage);
            return string.Join(" · ", parts);
        }

        /// <summary>
        /// Список эффектов экземпляра «имя значение» из строк сервера
        /// ({ key, value }). Первым идёт основное свойство, затем остальные.
        /// </summary>
        public static string ArtifactEffectList(JToken primary, JToken rest)
        {
            var parts = new List<string>();
            AppendArtifactEffect(parts, primary as JObject);
            if (rest is JArray rows)
            {
                foreach (JToken row in rows) AppendArtifactEffect(parts, row as JObject);
            }
            else AppendArtifactEffect(parts, rest as JObject);
            return parts.Count > 0 ? string.Join(", ", parts) : string.Empty;
        }

        private static void AppendArtifactEffect(List<string> parts, JObject effect)
        {
            if (effect == null) return;
            string key = effect["key"]?.ToString();
            if (string.IsNullOrEmpty(key)) return;
            JToken valueToken = effect["value"];
            if (valueToken == null || (valueToken.Type != JTokenType.Float && valueToken.Type != JTokenType.Integer)) return;
            float value = valueToken.Value<float>();
            if (key.StartsWith("resistances."))
            {
                parts.Add("сопр. " + key.Substring("resistances.".Length) + " " + Signed(value, true));
                return;
            }
            parts.Add(ArtifactStatName(key) + " " + Signed(value, key.EndsWith("Pct")));
        }

        /// <summary>Природный источник вида: тип аномалии, в которой он рождается.</summary>
        public static string ArtifactSourceLabel(string anomalyType)
        {
            switch (anomalyType)
            {
                case "pull": return "Тяга";
                case "seam": return "Шов";
                case "carousel": return "Карусель";
                case "glass": return "Стекло";
                case "dew": return "Роса";
                case "sink": return "Провал";
                case "chime": return "Звон";
                case "mute": return "Молчун";
                default: return string.Empty;
            }
        }

        public static string ArtifactCostLabel(JObject cost)
        {
            if (cost == null) return "—";
            var parts = new List<string>();
            int silver = cost["silver"]?.Value<int>() ?? 0;
            if (silver > 0) parts.Add(RoaPlural.Marks(silver));
            foreach (JToken token in cost["items"] as JArray ?? new JArray())
            {
                string id = token["id"]?.ToString() ?? string.Empty;
                int qty = token["qty"]?.Value<int>() ?? 0;
                if (!string.IsNullOrEmpty(id) && qty > 0) parts.Add(RoaItemData.Name(id) + " ×" + qty);
            }
            return parts.Count > 0 ? string.Join(" + ", parts) : "бесплатно";
        }

        public static string ArtifactYieldLabel(JArray yields)
        {
            if (yields == null) return string.Empty;
            var parts = new List<string>();
            foreach (JToken token in yields)
            {
                string id = token["id"]?.ToString() ?? string.Empty;
                int qty = token["qty"]?.Value<int>() ?? 0;
                if (!string.IsNullOrEmpty(id) && qty > 0) parts.Add(RoaItemData.Name(id) + " ×" + qty);
            }
            return string.Join(", ", parts);
        }

        /// <summary>Дельта предпросмотра контейнера: только изменившиеся характеристики.</summary>
        public static string ArtifactPreviewLabel(JObject preview)
        {
            JObject delta = preview?["delta"] as JObject;
            if (delta == null || !delta.HasValues) return "Характеристики не изменятся.";
            var parts = new List<string>();
            foreach (JProperty property in delta.Properties())
            {
                if (property.Name == "resistances" && property.Value is JObject resistances)
                {
                    foreach (JProperty res in resistances.Properties())
                        parts.Add("сопр. " + res.Name + " " + Signed(res.Value.Value<float>(), true));
                    continue;
                }
                if (property.Value.Type != JTokenType.Float && property.Value.Type != JTokenType.Integer) continue;
                float value = property.Value.Value<float>();
                bool pct = property.Name.EndsWith("Pct");
                parts.Add(ArtifactStatName(property.Name) + " " + Signed(value, pct));
            }
            return parts.Count > 0 ? string.Join(", ", parts) : "Характеристики не изменятся.";
        }

        private static string Signed(float value, bool pct)
        {
            string number = pct ? Mathf.RoundToInt(value * 100f).ToString() + "%" : value.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture);
            return (value > 0 ? "+" : string.Empty) + number;
        }

        private static string ArtifactStatName(string key)
        {
            switch (key)
            {
                case "speedPct": return "скорость";
                case "apRegenPct": return "восст. ОД";
                case "carryKg": return "груз (кг)";
                case "meleeDamagePct": return "ближний урон";
                case "maxHpFlat": return "макс. HP";
                case "medkitEffectPct": return "аптечки";
                case "regenHpPerSecond": return "реген HP/с";
                case "regenDelaySeconds": return "задержка регена (с)";
                case "maxApPct": return "макс. ОД";
                case "movementNoisePct": return "шум";
                case "hearingRangePct": return "слух";
                case "knockbackResistance": return "устойчивость";
                case "stimDurationPct": return "стимуляторы";
                case "detectorTraceDurationPct": return "след детектора";
                case "detectorRangePct": return "радиус детектора";
                case "radiationDoseResistance": return "защита от дозы";
                case "bleedingDurationPct": return "длительность кровотечения";
                case "lowHealthHeal": return "лечение при низком HP";
                case "radiationOnTrigger": return "радиация при срабатывании";
                default: return key;
            }
        }

        /// <summary>Пункты showEquippedItemContextMenu web (03d:265) для слота экипировки.</summary>
        private List<RoaItemPopups.Option> BuildSlotContextOptions(string slot)
        {
            var options = new List<RoaItemPopups.Option>();
            string runtimeId;
            if (Inventory == null || !Inventory.EquipmentSlots.TryGetValue(slot, out runtimeId) || string.IsNullOrEmpty(runtimeId)) return options;
            string baseId = RoaArmorData.BaseId(runtimeId);
            bool hand = slot == "weapon" || slot == "offhand";
            options.Add(new RoaItemPopups.Option(hand ? "Снять из руки" : "Снять", () => Submit(Inventory.SubmitEquipmentAction(slot, string.Empty, OnActionAck), "Снимаю…")));
            if (slot == "weapon" && Inventory.IsFirearmItem(baseId))
                options.Add(new RoaItemPopups.Option("Разрядить", () => { Inventory.ItemAction("unload", runtimeId); Submit(true, "Разряжаю…"); }));
            if (RoaWeaponModificationData.IsFirearm(baseId))
                options.Add(new RoaItemPopups.Option("Модификация", () => { if (Inventory.OpenWorkbench(runtimeId)) Close(); }));
            if (Inventory.IsRepairable(baseId))
            {
                bool intact = Inventory.ConditionPercent(runtimeId) >= 99.995f;
                options.Add(new RoaItemPopups.Option(intact ? "Починить (целый)" : "Починить", () => { Inventory.ItemAction("repair", runtimeId); Submit(true, "Ремонтирую…"); }, intact));
            }
            if (Quickbar != null && Inventory.IsQuickAssignable(baseId))
                for (int i = 0; i < Mathf.Min(RoaQuickbar.SlotCount, Quickbar.Slots.Count); i++) { int idx = i; options.Add(new RoaItemPopups.Option("В быстрый доступ " + (i + 1), () => { Quickbar.Assign(idx, baseId); _refreshAt = 0f; })); }
            return options;
        }

        /// <summary>Пункты showItemContextMenu web (03d:229) в том же порядке.</summary>
        private List<RoaItemPopups.Option> BuildItemContextOptions(ItemTile tile)
        {
            string baseId = tile.BaseId;
            var options = BuildArtifactContextOptions(baseId);
            if (Inventory == null) return options;
            RoaItemInfo.Row info = RoaItemInfo.Get(baseId);
            // Меню относится к плитке: у запасной вещи из сумки нет «Снять», даже
            // если точно такая же сейчас надета.
            string equippedSlot = tile.Equipped ? tile.Slot : null;
            string equippedRuntime = tile.Equipped ? tile.RuntimeId : null;
            string runtimeId = tile.RuntimeId;
            string equipSlot = RoaInventory.SlotFor(baseId);

            if (equippedSlot != null)
            {
                string slotCaptured = equippedSlot;
                bool hand = slotCaptured == "weapon" || slotCaptured == "offhand";
                options.Add(new RoaItemPopups.Option(hand ? "Снять из " + (slotCaptured == "weapon" ? "правой руки" : "левой руки") : "Снять",
                    () => SubmitUnequip(slotCaptured)));
            }
            else if (equipSlot == "weapon")
            {
                if (info != null && info.Hands == 2)
                    options.Add(new RoaItemPopups.Option("В обе руки", () => SubmitEquip("weapon", runtimeId)));
                else
                {
                    options.Add(new RoaItemPopups.Option("В правую руку", () => SubmitEquip("weapon", runtimeId)));
                    options.Add(new RoaItemPopups.Option("В левую руку", () => SubmitEquip("offhand", runtimeId)));
                }
            }
            else if (equipSlot != null)
                options.Add(new RoaItemPopups.Option("Надеть", () => SubmitEquip(equipSlot, runtimeId)));

            if (info != null && info.Usable && Inventory.IsQuickAssignable(baseId))
                options.Add(new RoaItemPopups.Option(RoaFoodData.IsMeal(baseId) ? "Съесть" : "Использовать",
                    () => Submit(Inventory.ActivateQuickItem(baseId, Combat), "Использую…")));
            if (equippedSlot == "weapon" && Inventory.IsFirearmItem(baseId))
            {
                string rt = equippedRuntime;
                options.Add(new RoaItemPopups.Option("Разрядить", () => { Inventory.ItemAction("unload", rt); Submit(true, "Разряжаю…"); }));
            }
            if (RoaWeaponModificationData.IsFirearm(baseId))
                options.Add(new RoaItemPopups.Option("Модификация", OnModifyClicked));
            if (Inventory.IsRepairable(baseId))
            {
                // Плитка — уже конкретный экземпляр, выбирать его из списка незачем.
                bool intact = (tile.Equipped ? Inventory.ConditionPercent(runtimeId) : Inventory.BagConditionPercent(runtimeId)) >= 99.995f;
                options.Add(new RoaItemPopups.Option(intact ? "Починить (целый)" : "Починить", () => { Inventory.ItemAction("repair", runtimeId); Submit(true, "Ремонтирую…"); }, intact));
            }
            if (Inventory.IsSalvageable(baseId) && !tile.Equipped)
                options.Add(new RoaItemPopups.Option("Разобрать", () => { Inventory.ItemAction("salvage", runtimeId); Submit(true, "Разбираю…"); }));
            if (Quickbar != null && Inventory.IsQuickAssignable(baseId))
            {
                for (int i = 0; i < Mathf.Min(RoaQuickbar.SlotCount, Quickbar.Slots.Count); i++)
                {
                    int slotIndex = i;
                    options.Add(new RoaItemPopups.Option("В быстрый доступ " + (i + 1), () => { Quickbar.Assign(slotIndex, baseId); _refreshAt = 0f; }));
                }
            }
            bool cantDrop = equippedSlot != null || baseId == "fists";
            options.Add(new RoaItemPopups.Option(equippedSlot != null ? "Выбросить в сумку (сначала снять)" : "Выбросить в сумку",
                () => RequestDrop(runtimeId, tile.Qty), cantDrop));
            return options;
        }

        private List<RoaItemPopups.Option> BuildArtifactContextOptions(string baseId)
        {
            return BuildArtifactContextPage(baseId, 0);
        }

        private List<RoaItemPopups.Option> BuildArtifactContextPage(string baseId, int page)
        {
            var options = new List<RoaItemPopups.Option>();
            if (Inventory == null) return options;
            var records = Inventory.ArtifactsFor(baseId);
            const int pageSize = 4;
            int start = Mathf.Max(0, page) * pageSize;
            for (int i = start; i < Mathf.Min(start + pageSize, records.Count); i++)
            {
                JObject record = records[i];
                string id = record["id"]?.ToString();
                string suffix = records.Count > 1 ? " · №" + (i + 1) : string.Empty;
                int tier = record["tier"]?.Value<int>() ?? 0;
                if (tier > 0)
                    suffix += " · <color=#" + ColorUtility.ToHtmlStringRGB(RoaGearData.TierTint(tier)) + ">"
                        + (record["tierShort"]?.ToString() ?? RoaGearData.TierShortLabel(tier)) + "</color>";
                bool stable = record["stabilized"]?.ToObject<bool>() == true && record["hot"]?.ToObject<bool>() != true;
                string action = !stable ? "stabilize" : Inventory.ArtifactEquipped(id) ? "unequip" : "equip";
                string label = !stable
                    ? "Стабилизировать (" + ArtifactCostLabel(record["stabilizationCost"] as JObject) + ")"
                    : action == "unequip" ? "Снять с пояса" : "Установить на пояс";
                options.Add(new RoaItemPopups.Option(label + suffix,
                    () => Submit(Inventory.SubmitArtifactAction(action, id, OnActionAck), "Артефакт…")));
                if (stable)
                {
                    // Предпросмотр дельты характеристик без изменения контейнера.
                    options.Add(new RoaItemPopups.Option("Предпросмотр" + suffix, () =>
                        Submit(Inventory.SubmitArtifactAction("preview", id, ack =>
                        {
                            OnActionAck(ack);
                            if (ack?["ok"]?.Value<bool>() == true)
                                RoaItemPopups.Instance?.ShowItem(baseId, ArtifactPreviewLabel(ack));
                        }), "Считаю…")));
                }
                if (stable && Inventory.ArtifactEquipped(id) && record["activeAbility"] is JObject ability)
                {
                    if (Quickbar != null)
                        options.Add(new RoaItemPopups.Option("В быстрый слот…" + suffix, () =>
                        {
                            var quickOptions = new List<RoaItemPopups.Option>();
                            for (int quickIndex = 0; quickIndex < RoaQuickbar.SlotCount; quickIndex++)
                            {
                                int slotIndex = quickIndex;
                                quickOptions.Add(new RoaItemPopups.Option("Слот " + (slotIndex + 1), () =>
                                {
                                    if (Quickbar.Assign(slotIndex, id))
                                        _itemsStatus.text = "Слот " + (slotIndex + 1) + ": " + Inventory.QuickItemName(id);
                                    _refreshAt = 0f;
                                }));
                            }
                            RoaItemPopups.Instance?.ShowMenu(quickOptions);
                        }));
                    string skillName = ability["name"]?.ToString() ?? "Умение";
                    int cooldown = ability["cooldownSeconds"]?.Value<int>() ?? 0;
                    float remaining = Inventory.ArtifactCooldownSeconds(id);
                    options.Add(new RoaItemPopups.Option("Применить: " + skillName
                        + (remaining > 0f ? " · осталось " + Mathf.CeilToInt(remaining) + " с" : " · КД: " + cooldown + " с") + suffix,
                        () =>
                        {
                            bool started = Inventory.BeginArtifactAbility(record, OnActionAck);
                            if (started && Inventory.IsArtifactAiming) Close();
                            Submit(started, "Применяю умение…");
                        }, remaining > 0f || Inventory.ActionPending));
                }
                if (!Inventory.ArtifactEquipped(id))
                {
                    string yields = ArtifactYieldLabel(record["salvageYields"] as JArray);
                    options.Add(new RoaItemPopups.Option("Разобрать" + (string.IsNullOrEmpty(yields) ? string.Empty : " → " + yields) + suffix,
                        () => Submit(Inventory.SubmitArtifactAction("salvage", id, OnActionAck), "Разбираю…")));
                }
            }
            if (start > 0) options.Add(new RoaItemPopups.Option("Предыдущие экземпляры",
                () => RoaItemPopups.Instance?.ShowMenu(BuildArtifactContextPage(baseId, page - 1))));
            if (start + pageSize < records.Count) options.Add(new RoaItemPopups.Option("Следующие экземпляры",
                () => RoaItemPopups.Instance?.ShowMenu(BuildArtifactContextPage(baseId, page + 1))));
            if (records.Count > 0 && !string.IsNullOrEmpty(records[0]["implementationNote"]?.ToString()))
                options.Add(new RoaItemPopups.Option("Не все свойства реализованы",
                    () => RoaItemPopups.Instance?.ShowItem(baseId, ItemExtraStat(baseId))));
            return options;
        }

        private void OnUseClicked()
        {
            if (string.IsNullOrEmpty(_selectedItemId) || Inventory == null) return;
            Submit(Inventory.ActivateQuickItem(_selectedRuntimeId, Combat), "Использую…");
        }

        private void OnDropClicked()
        {
            // Надетое не выбрасывается: кнопка скрыта, но горячий путь проверяем и здесь.
            if (string.IsNullOrEmpty(_selectedItemId) || !string.IsNullOrEmpty(_selectedSlot) || Inventory == null) return;
            RequestDrop(_selectedRuntimeId, RoaInventory.IsGear(_selectedItemId) ? 1 : Inventory.CountOf(_selectedItemId));
        }

        private void RequestDrop(string runtimeId, int available)
        {
            if (Inventory == null || available <= 0) return;
            if (Interaction == null) { Submit(Inventory.SubmitDropItem(runtimeId, 1, OnActionAck), "Бросаю…"); return; }
            Interaction.DropRequest(runtimeId, available, qty =>
                Submit(Inventory.SubmitDropItem(runtimeId, qty, OnActionAck), "Бросаю…"));
        }

        private void Submit(bool accepted, string message)
        {
            _itemsStatus.text = accepted ? message : !string.IsNullOrEmpty(Inventory?.ActionStatus)
                ? Inventory.ActionStatus : "Действие не отправлено.";
            _refreshAt = Time.unscaledTime + 0.4f;
        }

        private void OnActionAck(JObject ack)
        {
            bool ok = ack != null && ack["ok"]?.ToObject<bool>() != false;
            _itemsStatus.text = ok ? string.Empty : (ack?["error"]?.ToString() ?? "Сервер отказал.");
            _refreshAt = 0f;
        }

        private void RebuildRows(List<GameObject> rows, RectTransform list, System.Action fill)
        {
            foreach (GameObject row in rows)
            {
                row.SetActive(false);
                Destroy(row);
            }
            rows.Clear();
            fill();
        }

        private void BuildCraftPage(RectTransform parent)
        {
            RectTransform page = Page_(Page.Craft, parent);
            SectionTitle(page, "КРАФТ");
            _craftList = ListArea(page, out ScrollRect scroll);
            _craftScroll = (RectTransform)scroll.transform;

            // Фокус премиума: переключатель, общий с окном станка участка.
            _craftFocus = TextButton("CraftFocus", page, string.Empty, 11, out _craftFocusLabel);
            var focusRect = (RectTransform)_craftFocus.transform;
            focusRect.anchorMin = focusRect.anchorMax = new Vector2(1f, 1f);
            focusRect.pivot = new Vector2(1f, 1f);
            focusRect.anchoredPosition = new Vector2(-4f, 0f);
            focusRect.sizeDelta = new Vector2(216f, 28f);
            _craftFocus.onClick.AddListener(() =>
            {
                if (!RoaCraftingPlots.Premium(Pipboy?.Self?["account"] as JObject)) return;
                RoaCraftingPlots.UseFocus = !RoaCraftingPlots.UseFocus;
                _refreshAt = 0f;
            });

            _craftStatus = Label("CraftStatus", page, 14, TextAnchor.MiddleLeft, AccentWarm);
            _craftStatus.verticalOverflow = VerticalWrapMode.Truncate;
            _craftStatus.rectTransform.anchorMin = new Vector2(0f, 0f);
            _craftStatus.rectTransform.anchorMax = new Vector2(1f, 0f);
            _craftStatus.rectTransform.pivot = new Vector2(0.5f, 0f);
            Place_(_craftStatus.rectTransform, 0, 0, 1, 0, new Vector2(10, 2), new Vector2(-10, 26));
        }

        private void SetCraftStatus(string message, Color ink)
        {
            _craftStatus.text = message;
            _craftStatus.color = ink;
            FitCraftStatus();
        }

        private void FitCraftStatus()
        {
            var rect = _craftStatus.rectTransform;
            _craftStatusWidth = rect.rect.width;
            float height = string.IsNullOrEmpty(_craftStatus.text) ? 0 : Mathf.Ceil(_craftStatus.preferredHeight) + 8f;
            rect.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, height);
            _craftScroll.offsetMin = new Vector2(_craftScroll.offsetMin.x, height + 4f);
        }

        /// <summary>
        /// Карточки рецептов — как renderCraftingWindow() в web (03d:520):
        /// имя, описание, «Нужно: … → xN», строка станка с комиссией. Карточка
        /// кликабельна, когда рецепт доступен; недоступная приглушена, но
        /// остаётся видимой с причиной.
        /// </summary>
        private RectTransform _craftPairRow;
        private int _craftPairCount;

        /// <summary>
        /// Сетка показывает рецепты выбранного тира, материалы и условия заказа.
        /// Кнопка заказа доступна, когда выполнены условия станка.
        /// </summary>
        private void RefreshCraft()
        {
            if (!Mathf.Approximately(_craftStatusWidth, _craftStatus.rectTransform.rect.width)) FitCraftStatus();
            JObject account = Pipboy?.Self?["account"] as JObject;
            if (_craftFocusLabel != null)
            {
                bool premium = RoaCraftingPlots.Premium(account);
                _craftFocus.interactable = premium;
                _craftFocusLabel.text = premium
                    ? "ФОКУС " + RoaCraftingPlots.FocusText(account) + " · " + (RoaCraftingPlots.UseFocus ? "ТРАТИТЬ ✓" : "НЕ ТРАТИТЬ")
                    : "Фокус доступен с премиумом";
            }
            // Catalog replacement creates new recipe objects. Compare those identities as
            // well as the live values that affect colors, labels and the button target.
            _nextCraft.List = _craftList;
            _nextCraft.Width = _craftList.rect.width;
            _nextCraft.ItemCatalogRevision = RoaItemData.CatalogRevision;
            _nextCraft.Cards.Clear();
            _nextCraft.Ingredients.Clear();
            _craftStations.Clear();
            int marks = CountItem("silver");
            foreach (RoaCraftRecipe recipe in RoaCraftingData.GroupRepresentatives(Pipboy?.Self))
            {
                string stationKey = recipe.Station ?? string.Empty;
                if (!_craftStations.TryGetValue(stationKey, out string stationId))
                {
                    TryFindStation(stationKey, out stationId, out _);
                    _craftStations.Add(stationKey, stationId);
                }
                bool hasResources = true;
                foreach (var part in recipe.Cost)
                {
                    bool enough = CountItem(part.Key) >= part.Value;
                    _nextCraft.Ingredients.Add(enough);
                    hasResources &= enough;
                }
                int fee = recipe.Fee;
                bool pending = _pendingRecipes.Contains(recipe.Id);
                bool tierOpen = RoaCraftingPlots.TierAllows(recipe);
                bool ready = hasResources && marks >= fee && !string.IsNullOrEmpty(stationId) && !pending && tierOpen;
                int? focusCost = RoaCraftingPlots.WantsFocus(recipe, account) ? RoaCraftingPlots.FocusCostFor(recipe, account) : (int?)null;
                _nextCraft.Cards.Add((recipe, stationId, fee, focusCost, pending, tierOpen, ready));
            }
            if (_nextCraft.Matches(_drawnCraft)) return;

            _drawnCraft.List = null;
            RebuildRows(_craftRows, _craftList, () =>
            {
                _craftPairRow = null;
                _craftPairCount = 0;
                int ingredient = 0;
                for (int i = 0; i < _nextCraft.Cards.Count; i++)
                    AddCraftCard(i, ref ingredient, NextCraftCell());
            });
            LayoutRebuilder.ForceRebuildLayoutImmediate(_craftList);
            LayoutCraftCosts();
            (_drawnCraft, _nextCraft) = (_nextCraft, _drawnCraft);
        }

        private void LayoutCraftCosts()
        {
            bool heightChanged = false;
            foreach (GameObject row in _craftRows)
            {
                float height = 0f;
                foreach (Transform cell in row.transform)
                {
                    if (cell.childCount == 0) continue;
                    RectTransform card = cell.GetChild(0) as RectTransform;
                    RectTransform cost = card.Find("Cost") as RectTransform;
                    var title = card.Find("Title").GetComponent<Text>();
                    float titleHeight = Mathf.Max(24, Mathf.Ceil(title.preferredHeight));
                    Place_(title.rectTransform, 0, 1, 1, 1, new Vector2(84, -9 - titleHeight), new Vector2(-12, -9));
                    float costTop = 15 + titleHeight;
                    var description = card.Find("Desc");
                    if (description != null)
                    {
                        var text = description.GetComponent<Text>();
                        float descriptionHeight = Mathf.Ceil(text.preferredHeight);
                        Place_(text.rectTransform, 0, 1, 1, 1, new Vector2(84, -costTop - descriptionHeight), new Vector2(-12, -costTop));
                        costTop += descriptionHeight + 6;
                    }
                    float width = cost.rect.width, x = 0f;
                    int line = 0, index = 0;
                    while (index < cost.childCount)
                    {
                        // Prefix, ingredient icon/count, then the complete output.
                        int count = index == 0 ? 1 : index == cost.childCount - 3 ? 3 : 2;
                        var first = (RectTransform)cost.GetChild(index);
                        var last = (RectTransform)cost.GetChild(index + count - 1);
                        float start = first.anchoredPosition.x;
                        float atomWidth = last.anchoredPosition.x - start + last.rect.width + 5f;
                        if (x > 0f && x + atomWidth > width + 0.01f) { line++; x = 0f; }
                        for (int part = 0; part < count; part++)
                        {
                            var rect = (RectTransform)cost.GetChild(index + part);
                            float offset = rect.anchoredPosition.x - start;
                            rect.anchorMin = rect.anchorMax = new Vector2(0f, 1f);
                            rect.pivot = new Vector2(0f, 1f);
                            rect.anchoredPosition = new Vector2(x + offset, -line * 20f);
                        }
                        x += atomWidth;
                        index += count;
                    }
                    float costBottom = costTop + line * 20f + 18f;
                    Place_(cost, 0, 1, 1, 1, new Vector2(84, -costBottom), new Vector2(-12, -costTop));
                    var station = card.Find("Station") as RectTransform;
                    float stationTop = Mathf.Max(78, costBottom + 12);
                    Place_((RectTransform)card.Find("Divider"), 0, 1, 1, 1, new Vector2(12, -stationTop + 5), new Vector2(-12, -stationTop + 6));
                    float stationBottom = stationTop + Mathf.Ceil(station.GetComponent<Text>().preferredHeight);
                    Place_(station, 0, 1, 1, 1, new Vector2(12, -stationBottom), new Vector2(-12, -stationTop));
                    height = Mathf.Max(height, stationBottom + 17);
                }
                var size = row.GetComponent<LayoutElement>();
                if (!Mathf.Approximately(size.preferredHeight, height)) { size.preferredHeight = height; heightChanged = true; }
            }
            if (heightChanged) LayoutRebuilder.ForceRebuildLayoutImmediate(_craftList);
        }

        private RectTransform NextCraftCell()
        {
            int columns = _craftList.rect.width < 540f ? 1 : 2;
            if (_craftPairRow == null || _craftPairCount >= columns)
            {
                var row = new GameObject("Pair", typeof(RectTransform));
                row.transform.SetParent(_craftList, false);
                row.AddComponent<LayoutElement>().preferredHeight = 118f;
                _craftPairRow = (RectTransform)row.transform;
                _craftPairCount = 0;
                _craftRows.Add(row);
            }
            RectTransform cell = Child("Cell", _craftPairRow);
            Place_(cell, (float)_craftPairCount / columns, 0, (float)(_craftPairCount + 1) / columns, 1,
                new Vector2(_craftPairCount == 0 ? 0 : 4, 3), new Vector2(_craftPairCount + 1 == columns ? 0 : -4, -3));
            _craftPairCount++;
            return cell;
        }

        private void AddCraftCard(int index, ref int ingredient, RectTransform cell)
        {
            var (recipe, objectId, fee, focusCost, pending, tierOpen, ready) = _nextCraft.Cards[index];
            var card = new GameObject("Recipe:" + recipe.Id, typeof(RectTransform));
            var rect = (RectTransform)card.transform;
            rect.SetParent(cell, false);
            Stretch_(rect, 0f);
            var back = card.AddComponent<Image>();
            back.sprite = RoaUiPalette.Plate();
            back.type = Image.Type.Sliced;
            back.color = ready ? new Color32(41, 59, 54, 255) : RoaUiPalette.TileBg;
            var outline = card.AddComponent<Outline>();
            outline.effectColor = ready ? RoaUiPalette.Positive : RoaUiPalette.TileBorder;
            outline.effectDistance = new Vector2(1f, -1f);

            Color titleInk = ScreenInk;
            Color costInk = ScreenInkDim;
            Color warnInk = RoaUiPalette.Negative;

            // .recipe-title: арт + имя.
            var well = Panel_(rect, ScreenBg, RoaUiPalette.Divider);
            Place_(well, 0, 1, 0, 1, new Vector2(10, -69), new Vector2(70, -9));
            var divider = Child("Divider", rect).gameObject.AddComponent<Image>();
            divider.raycastTarget = false;
            divider.color = RoaUiPalette.Divider;
            RectTransform artRect = Child("Art", rect);
            artRect.anchorMin = artRect.anchorMax = new Vector2(0f, 1f);
            artRect.pivot = new Vector2(0f, 1f);
            artRect.anchoredPosition = new Vector2(15f, -14f);
            artRect.sizeDelta = new Vector2(50f, 50f);
            var art = artRect.gameObject.AddComponent<RawImage>();
            art.texture = RoaItemCategories.Art(recipe.OutputId);
            art.raycastTarget = false;
            art.enabled = art.texture != null;
            Text title = Label("Title", rect, 17, TextAnchor.MiddleLeft, titleInk, FontStyle.Bold);
            Place_(title.rectTransform, 0, 1, 1, 1, new Vector2(84, -35), new Vector2(-12, -9));
            title.horizontalOverflow = HorizontalWrapMode.Wrap;
            title.verticalOverflow = VerticalWrapMode.Truncate;
            title.text = recipe.Name;

            // .recipe-desc
            if (!string.IsNullOrWhiteSpace(recipe.Description))
            {
                Text desc = Label("Desc", rect, 13, TextAnchor.UpperLeft, ScreenInkDim);
                Place_(desc.rectTransform, 0, 1, 1, 1, new Vector2(84, -66), new Vector2(-12, -40));
                desc.text = recipe.Description;
            }

            // .recipe-cost: «Нужно: [арт] N … · результат: [арт] xN» — строка иконок на y = -80.
            RectTransform costRow = Child("Cost", rect);
            Place_(costRow, 0, 1, 1, 1, new Vector2(84, -64), new Vector2(-12, -46));
            float x = 0f;
            x = CostLabel_(costRow.gameObject, "Нужно:", x, costInk);
            foreach (KeyValuePair<string, int> part in recipe.Cost)
            {
                bool enough = _nextCraft.Ingredients[ingredient++];
                x = CostIcon_(costRow.gameObject, part.Key, x, enough);
                x = CostLabel_(costRow.gameObject, part.Value + (enough ? "" : "!"), x, enough ? costInk : warnInk);
            }
            x = CostLabel_(costRow.gameObject, "· результат:", x, costInk);
            x = CostIcon_(costRow.gameObject, recipe.OutputId, x, ready);
            CostLabel_(costRow.gameObject, "x" + recipe.OutputQty, x, costInk);

            // Вторая .recipe-cost: станок и комиссия.
            Text station = Label("Station", rect, 12, TextAnchor.UpperLeft, ScreenInkDim);
            Place_(station.rectTransform, 0, 1, 1, 1, new Vector2(12, -103), new Vector2(-12, -81));
            station.horizontalOverflow = HorizontalWrapMode.Wrap;
            station.verticalOverflow = VerticalWrapMode.Truncate;
            string focusNote = focusCost.HasValue ? " · фокус " + focusCost.Value : string.Empty;
            station.text = !tierOpen ? "Нужен станок T" + recipe.StationTierRequirement : pending ? "Сервер создаёт предмет…" : (!string.IsNullOrEmpty(objectId)
                ? RoaCraftingData.StationLabel(recipe.Station) + " рядом · комиссия " + fee
                    + (recipe.WorkSeconds > 0 ? " · " + recipe.WorkSeconds + " с" : string.Empty) + focusNote
                : "Требуется: " + RoaCraftingData.StationLabel(recipe.Station) + " · комиссия " + fee
                    + (recipe.WorkSeconds > 0 ? " · " + recipe.WorkSeconds + " с" : string.Empty) + focusNote);

            var button = card.AddComponent<Button>();
            button.targetGraphic = back;
            ColorBlock colors = button.colors;
            colors.disabledColor = Color.white;
            button.colors = colors;
            button.interactable = ready;
            button.onClick.AddListener(() => SubmitCraft(recipe, objectId));
        }

        private static void Stretch_(RectTransform rect, float inset)
        {
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = new Vector2(inset, inset);
            rect.offsetMax = new Vector2(-inset, -inset);
        }

        private static float CostLabel_(GameObject row, string text, float x, Color color)
        {
            Text label = Label("CostText", (RectTransform)row.transform, 13, TextAnchor.MiddleLeft, color);
            label.horizontalOverflow = HorizontalWrapMode.Overflow;
            label.rectTransform.anchorMin = new Vector2(0f, 0f);
            label.rectTransform.anchorMax = new Vector2(0f, 0f);
            label.rectTransform.pivot = new Vector2(0f, 0f);
            label.rectTransform.anchoredPosition = new Vector2(x, 0f);
            label.text = text;
            label.rectTransform.sizeDelta = new Vector2(label.preferredWidth, 18f);
            return x + label.preferredWidth + 5f;
        }

        private static float CostIcon_(GameObject row, string itemId, float x, bool enough)
        {
            RectTransform rect = Child("CostIcon", (RectTransform)row.transform);
            rect.anchorMin = rect.anchorMax = new Vector2(0f, 0f);
            rect.pivot = new Vector2(0f, 0f);
            rect.anchoredPosition = new Vector2(x, 0f);
            rect.sizeDelta = new Vector2(18f, 18f);
            var image = rect.gameObject.AddComponent<RawImage>();
            image.texture = RoaItemCategories.Art(itemId);
            image.raycastTarget = false;
            image.color = enough ? Color.white : new Color(1f, 0.7f, 0.6f, 0.8f);
            return x + 21f;
        }

        private string CostText(RoaCraftRecipe recipe)
        {
            var parts = new List<string>();
            foreach (KeyValuePair<string, int> row in recipe.Cost)
            {
                bool enough = CountItem(row.Key) >= row.Value;
                parts.Add(RoaItemData.Name(row.Key) + " " + row.Value + (enough ? "" : "!"));
            }
            return string.Join(" · ", parts);
        }

        private int CountItem(string baseId)
        {
            return Inventory != null ? Inventory.CountOf(baseId) : 0;
        }

        /// <summary>
        /// Ближайший станок нужного типа — nearbyCraftingStation() web (03d:389):
        /// объекты локации с моделью станка в радиусе 4.2 м. Сервер проверит
        /// то же самое своей дистанцией 4.6 м, клиентский порог строже.
        /// </summary>
        private bool TryFindStation(string station, out string objectId, out float distance)
        {
            objectId = string.Empty;
            distance = float.MaxValue;

            if (Loader == null || Player == null || Socket == null || Socket.Session == null) return false;

            RealmOfAshes.World.LocationDefinition definition = Loader.GetDefinition(Socket.Session.LocationId);
            if (definition == null || definition.Objects == null) return false;

            string modelKey = RoaCraftingData.StationModelKey(station);
            if (string.IsNullOrEmpty(modelKey)) return false;

            foreach (RealmOfAshes.World.LocationObject row in definition.Objects)
            {
                if (row == null || row.Position == null) continue;
                if ((row.Model ?? string.Empty) != modelKey) continue;

                Vector3 point = RealmOfAshes.World.RoaCoords.ToUnity(row.Position.X, 0f, row.Position.Z);
                Vector3 delta = point - Player.transform.position;
                delta.y = 0f;
                float dist = delta.magnitude;

                if (dist > 4.2f || dist >= distance) continue;
                distance = dist;
                objectId = row.Id ?? string.Empty;
            }

            return !string.IsNullOrEmpty(objectId);
        }

        /// <summary>
        /// Заказ станку. Сервер пере-проверяет рецепт, станок, дистанцию,
        /// материалы и комиссию (recordWastelandCraftingStationFee,
        /// server.js:11444) и возвращает авторитетный self с новым инвентарём.
        /// </summary>
        private void SubmitCraft(RoaCraftRecipe recipe, string stationObjectId)
        {
            if (Socket == null || _pendingRecipes.Contains(recipe.Id)) return;

            _pendingRecipes.Add(recipe.Id);
            SetCraftStatus("Станок принимает заказ…", ScreenInkDim);
            _refreshAt = 0f;

            Socket.EmitWithAck("craftingStationUsed", new Dictionary<string, object>
            {
                ["requestId"] = Guid.NewGuid().ToString("N"),
                ["recipeId"] = recipe.Id,
                ["station"] = recipe.Station,
                ["fee"] = recipe.Fee,
                ["locationId"] = Socket.Session != null ? Socket.Session.LocationId : string.Empty,
                ["stationObjectId"] = stationObjectId,
                ["useFocus"] = RoaCraftingPlots.WantsFocus(recipe, Pipboy?.Self?["account"] as JObject)
            }, ack =>
            {
                _pendingRecipes.Remove(recipe.Id);
                _refreshAt = 0f;

                if (ack == null || ack["ok"]?.ToObject<bool>() != true)
                {
                    SetCraftStatus(ack?["error"]?.ToString() ?? "Станок отклонил заказ.", AccentWarm);
                    return;
                }

                Socket.ApplyGameplayAck(ack);

                JObject output = ack["output"] as JObject;
                string outId = output?["id"]?.ToString() ?? recipe.OutputId;
                int outQty = output?["qty"]?.ToObject<int>() ?? recipe.OutputQty;
                int focusSpent = ack["focusSpent"]?.ToObject<int>() ?? 0;
                SetCraftStatus("Создано: " + ItemName(outId) + " ×" + outQty
                    + (focusSpent > 0 ? " · фокус −" + focusSpent : string.Empty) + ".", ScreenInk);
            });
        }

        // ------------------------------------------------------------------
        // QUESTS — авторский сюжетный журнал
        // ------------------------------------------------------------------

        private void BuildQuestsPage(RectTransform parent)
        {
            RectTransform page = Page_(Page.Quests, parent);
            SectionTitle(page, "СЮЖЕТНЫЙ ЖУРНАЛ");
            _questsList = ListArea(page, out _);
        }

        private void RefreshQuests()
        {
            RebuildRows(_questRows, _questsList, () =>
            {
                AddKromkaJournalCards();
                if (Interaction == null)
                {
                    AddTextCard(_questRows, _questsList, "Заданий нет", "Нет связи с миром.");
                    return;
                }
                AddSectionTitle(_questRows, _questsList, "Активные");
                List<RoaInteraction.StoryQuestCard> active = Interaction.JournalQuests(false);
                if (active.Count == 0)
                    AddTextCard(_questRows, _questsList, "Нет активных сюжетных заданий.",
                        "Новые сюжетные задания можно получить у именных персонажей.");
                foreach (RoaInteraction.StoryQuestCard card in active) AddStoryQuestCard(card);

                AddSectionTitle(_questRows, _questsList, "Выполненные");
                List<RoaInteraction.StoryQuestCard> done = Interaction.JournalQuests(true);
                if (done.Count == 0)
                    AddTextCard(_questRows, _questsList, "Завершённых сюжетных заданий пока нет.", string.Empty);
                foreach (RoaInteraction.StoryQuestCard card in done) AddStoryQuestCard(card);
            });
        }

        private void AddStoryQuestCard(RoaInteraction.StoryQuestCard card)
        {
            var body = new System.Text.StringBuilder();
            if (!string.IsNullOrEmpty(card.Giver)) body.Append("Поручитель: ").Append(card.Giver).Append('.');
            if (!string.IsNullOrEmpty(card.Description))
            {
                if (body.Length > 0) body.Append('\n');
                body.Append(card.Description);
            }
            if (!string.IsNullOrEmpty(card.Objective)) body.Append('\n').Append(card.Objective);
            if (!string.IsNullOrEmpty(card.Reward)) body.Append('\n').Append(card.Reward);
            if (!string.IsNullOrEmpty(card.Hint)) body.Append('\n').Append(card.Hint);
            AddTextCard(_questRows, _questsList,
                card.StateLabel.ToUpperInvariant() + "  " + card.Name, body.ToString(),
                card.State == "active" || card.State == "ready" ? TrackQuestAction(card.Id, true) : null);
        }

        // ------------------------------------------------------------------
        // Сводные плитки социальных страниц.
        // ------------------------------------------------------------------

        private static readonly Color TileBg = RoaUiPalette.TileBg;
        private static readonly Color TileBorder = RoaUiPalette.TileBorder;
        private static readonly Color TileValue = RoaUiPalette.InkPrimary;
        private static readonly Color TileLabel = RoaUiPalette.InkLabel;
        private void AddDashboard(List<GameObject> rows, RectTransform list, params (string label, string value)[] tiles)
        {
            var row = new GameObject("Dashboard", typeof(RectTransform));
            row.transform.SetParent(list, false);
            row.AddComponent<LayoutElement>().preferredHeight = 66f;
            var rect = (RectTransform)row.transform;
            int count = Mathf.Max(1, tiles.Length);
            for (int i = 0; i < tiles.Length; i++)
            {
                RectTransform tile = Panel_(rect, TileBg, TileBorder);
                float minX = i / (float)count, maxX = (i + 1) / (float)count;
                Place_(tile, minX, 0f, maxX, 1f, new Vector2(i == 0 ? 0f : 4f, 4f), new Vector2(i == tiles.Length - 1 ? 0f : -4f, -4f));
                Text label = Label("Label", tile, 10, TextAnchor.UpperLeft, TileLabel);
                label.text = tiles[i].label.ToUpperInvariant();
                Place_(label.rectTransform, 0f, 1f, 1f, 1f, new Vector2(10f, -22f), new Vector2(-10f, -8f));
                Text value = Label("Value", tile, 18, TextAnchor.LowerLeft, TileValue, FontStyle.Bold);
                value.text = tiles[i].value;
                value.horizontalOverflow = HorizontalWrapMode.Overflow;
                value.verticalOverflow = VerticalWrapMode.Overflow;
                Place_(value.rectTransform, 0f, 0f, 1f, 0f, new Vector2(10f, 7f), new Vector2(-10f, 31f));
            }
            rows.Add(row);
        }

        private void BuildFriendsPage(RectTransform parent)
        {
            RectTransform page = Page_(Page.Friends, parent);
            SectionTitle(page, "ДРУЗЬЯ");
            _friendsList = ListArea(page, out _);
            _socialStatus = Label("SocialStatus", page, 13, TextAnchor.LowerLeft, ScreenInkDim);
            _socialStatus.rectTransform.anchorMin = new Vector2(0f, 0f);
            _socialStatus.rectTransform.anchorMax = new Vector2(1f, 0f);
            _socialStatus.rectTransform.pivot = new Vector2(0.5f, 0f);
            _socialStatus.rectTransform.offsetMin = new Vector2(6f, 2f);
            _socialStatus.rectTransform.offsetMax = new Vector2(-6f, 26f);
        }

        private void RefreshFriends()
        {
            JObject social = Pipboy.SocialState();
            _socialStatus.text = Pipboy.ProgressionStatus;

            RebuildRows(_friendRows, _friendsList, () =>
            {
                int friends = (social["friends"] as JArray)?.Count ?? 0;
                int requests = (social["friendRequests"] as JArray)?.Count ?? 0;
                bool online = Socket != null && Socket.Session != null;
                AddDashboard(_friendRows, _friendsList,
                    ("Сеть", online ? "в сети" : "нет связи"),
                    ("В локации", (Pipboy.RemotePlayers != null ? Pipboy.RemotePlayers.Count : 0).ToString()),
                    ("Друзья", friends.ToString()),
                    ("Заявки", requests.ToString()));
                JObject medicalConsent = Pipboy.MedicalConsentRequest;
                if (medicalConsent != null)
                {
                    string healerName = medicalConsent["healerName"]?.ToString() ?? "Игрок";
                    string itemName = RoaItemData.Name(medicalConsent["itemId"]?.ToString() ?? "medkit");
                    AddTextCard(_friendRows, _friendsList, "ЗАПРОС ЛЕЧЕНИЯ",
                        healerName + " хочет применить: " + itemName + ".",
                        new List<(string, System.Action)>
                        {
                            ("Разрешить", () => Pipboy.SubmitMedicalConsent(true)),
                            ("Отклонить", () => Pipboy.SubmitMedicalConsent(false))
                        });
                }
                JObject trade = Pipboy.PlayerTrade;
                if (trade != null)
                {
                    string otherName = trade["otherName"]?.ToString() ?? "Игрок";
                    string status = trade["status"]?.ToString() ?? "pending";
                    bool invitedMe = trade["inviterId"]?.ToString() != trade["selfId"]?.ToString();
                    if (status == "pending")
                    {
                        var inviteActions = invitedMe
                            ? new List<(string, System.Action)>
                            {
                                ("Принять", () => Pipboy.SubmitPlayerTradeAction("acceptInvite")),
                                ("Отклонить", () => Pipboy.SubmitPlayerTradeAction("declineInvite"))
                            }
                            : new List<(string, System.Action)>
                            {
                                ("Отменить", () => Pipboy.SubmitPlayerTradeAction("cancel"))
                            };
                        AddTextCard(_friendRows, _friendsList, "ПРЕДЛОЖЕНИЕ ТОРГОВЛИ",
                            invitedMe ? otherName + " предлагает безопасный обмен." : "Ожидаем ответ: " + otherName + ".",
                            inviteActions);
                    }
                    else
                    {
                        string own = TradeOfferLabel(trade["ownOffer"] as JArray);
                        string other = TradeOfferLabel(trade["otherOffer"] as JArray);
                        bool ownAccepted = trade["ownAccepted"]?.ToObject<bool>() == true;
                        bool otherAccepted = trade["otherAccepted"]?.ToObject<bool>() == true;
                        AddTextCard(_friendRows, _friendsList, "БЕЗОПАСНАЯ СДЕЛКА · " + otherName,
                            "Вы: " + own + (ownAccepted ? " · подтверждено" : "")
                            + "\n" + otherName + ": " + other + (otherAccepted ? " · подтверждено" : ""),
                            new List<(string, System.Action)>
                            {
                                (ownAccepted ? "Подтверждено" : "Подтвердить", () => Pipboy.SubmitPlayerTradeAction("confirm")),
                                ("Отменить", () => Pipboy.SubmitPlayerTradeAction("cancel"))
                            });
                        if (Pipboy.Self?["inventory"] is JArray inventory)
                        {
                            foreach (JToken row in inventory.Take(18))
                            {
                                string itemId = RoaArmorData.BaseId(row["id"]?.ToString() ?? string.Empty);
                                int available = row["qty"]?.ToObject<int>() ?? 0;
                                if (string.IsNullOrEmpty(itemId) || itemId == "fists" || available <= 0) continue;
                                int offered = TradeOfferQty(trade["ownOffer"] as JArray, itemId);
                                var itemActions = new List<(string, System.Action)>();
                                if (offered < available) itemActions.Add(("+1", () => Pipboy.SubmitPlayerTradeOfferDelta(itemId, 1)));
                                if (offered > 0) itemActions.Add(("−1", () => Pipboy.SubmitPlayerTradeOfferDelta(itemId, -1)));
                                AddTextCard(_friendRows, _friendsList, RoaItemData.Name(itemId) + " · " + available,
                                    "В предложении: " + offered, itemActions);
                            }
                        }
                        if (Pipboy.Self?["weaponInventoryRuntime"] is JArray runtimeWeapons)
                        {
                            foreach (JToken token in runtimeWeapons)
                            {
                                string runtimeId = token?["id"]?.ToString() ?? string.Empty;
                                string itemId = token?["baseId"]?.ToString() ?? string.Empty;
                                if (string.IsNullOrEmpty(runtimeId) || string.IsNullOrEmpty(itemId)
                                    || runtimeId == itemId) continue;
                                bool selected = TradeOfferHasRuntime(trade["ownOffer"] as JArray, itemId, runtimeId);
                                int loaded = token?["loaded"]?.ToObject<int>() ?? 0;
                                int condition = Mathf.RoundToInt(token?["condition"]?.ToObject<float>() ?? 100f);
                                JObject mods = token?["weaponMods"] as JObject;
                                int modCount = mods?.Properties().Count() ?? 0;
                                AddTextCard(_friendRows, _friendsList,
                                    RoaItemData.Name(itemId) + " · экземпляр " + runtimeId.Substring(Mathf.Max(0, runtimeId.Length - 6)),
                                    "Состояние " + condition + "% · магазин " + loaded + " · модулей " + modCount,
                                    new List<(string, System.Action)>
                                    {
                                        (selected ? "Убрать экземпляр" : "Предложить экземпляр",
                                            () => Pipboy.SubmitPlayerTradeWeaponToggle(itemId, runtimeId))
                                    });
                            }
                        }
                    }
                }
                AddHeading(_friendRows, _friendsList, "ИГРОК РЯДОМ");
                PublicPlayer target;
                float distance;
                if (Pipboy.TryNearestPlayer(out target, out distance))
                {
                    bool hasClan = !string.IsNullOrEmpty(social["clan"]?["name"]?.ToString());
                    var actions = new List<(string, System.Action)>
                    {
                        ("Торговля", () => Pipboy.SubmitNearbyAction(target, "trade")),
                        ("В друзья", () => Pipboy.SubmitNearbyAction(target, "friend"))
                    };
                    if (hasClan) actions.Add(("В клан", () => Pipboy.SubmitNearbyAction(target, "clan")));
                    AddTextCard(_friendRows, _friendsList,
                        (target.Name ?? "Игрок") + " · ур. " + target.Level + " · " + distance.ToString("0.0") + " м",
                        "HP " + target.Hp + "/" + target.MaxHp, actions);
                    AddTextCard(_friendRows, _friendsList, "Доступ к личной базе",
                        "Гость только входит; работник использует склад и станции; строитель также ставит объекты.",
                        new List<(string, System.Action)>
                        {
                            ("Гость", () => Pipboy.SubmitPersonalBasePermission(target, "guest")),
                            ("Работник", () => Pipboy.SubmitPersonalBasePermission(target, "worker")),
                            ("Строитель", () => Pipboy.SubmitPersonalBasePermission(target, "builder")),
                            ("Закрыть", () => Pipboy.SubmitPersonalBasePermission(target, "revoke")),
                            ("В гости", () => Pipboy.SubmitPersonalBaseVisit(target))
                        });

                    bool inRange = distance <= RoaPipboy.HealRange;
                    var heal = new List<(string, System.Action)>();
                    AddHeal(heal, target, "medkit", "Аптечка", inRange && target.Hp < target.MaxHp);
                    AddHeal(heal, target, "stim", "Стимулятор", inRange && target.Hp < target.MaxHp);
                    AddHeal(heal, target, "doctorBag", "Доктор", inRange && RoaPipboy.HasTreatableInjury(target));
                    AddHeal(heal, target, "antibiotics", "Антибиотик", inRange && RoaPipboy.HasInjury(target, "infection"));
                    AddTextCard(_friendRows, _friendsList, "Лечение",
                        inRange ? "Предметы из вашего рюкзака. Другой игрок должен подтвердить лечение." : "Подойдите ближе, чтобы лечить.", heal);
                }
                else
                {
                    AddTextCard(_friendRows, _friendsList, "Никого рядом", "Подойдите к другому игроку на 4.5 м.");
                }

                AddHeading(_friendRows, _friendsList, "ДРУЗЬЯ");
                AddSocialEntries(_friendRows, _friendsList, social["friends"] as JArray,
                    entry => new List<(string, System.Action)> { ("Удалить", () => Pipboy.SubmitSocialState("removeFriend", entry)) });

                AddHeading(_friendRows, _friendsList, "ЗАЯВКИ В ДРУЗЬЯ");
                AddSocialEntries(_friendRows, _friendsList, social["friendRequests"] as JArray,
                    entry => new List<(string, System.Action)>
                    {
                        ("Принять", () => Pipboy.SubmitSocialState("acceptFriend", entry)),
                        ("Отклонить", () => Pipboy.SubmitSocialState("declineFriend", entry))
                    });
            });
        }

        private void AddHeal(List<(string, System.Action)> into, PublicPlayer target, string itemId, string label, bool applicable)
        {
            int qty = Pipboy.InventoryQty(itemId);
            if (!applicable || qty <= 0) return;
            into.Add((label + " (" + qty + ")", () => Pipboy.SubmitHeal(target, itemId)));
        }

        private static int TradeOfferQty(JArray rows, string itemId)
        {
            if (rows == null) return 0;
            foreach (JToken row in rows)
                if (RoaArmorData.BaseId(row["id"]?.ToString() ?? string.Empty) == itemId)
                    return Mathf.Max(0, row["qty"]?.ToObject<int>() ?? 0);
            return 0;
        }

        private static bool TradeOfferHasRuntime(JArray rows, string itemId, string itemRuntimeId)
        {
            if (rows == null || string.IsNullOrEmpty(itemRuntimeId)) return false;
            foreach (JToken row in rows)
            {
                if (RoaArmorData.BaseId(row?["id"]?.ToString() ?? string.Empty) != itemId) continue;
                foreach (JToken token in row?["itemRuntimeIds"] as JArray ?? new JArray())
                    if (token?.ToString() == itemRuntimeId) return true;
            }
            return false;
        }

        private static string TradeOfferLabel(JArray rows)
        {
            if (rows == null || rows.Count == 0) return "ничего";
            return string.Join(", ", rows.Take(8).Select(row =>
                RoaItemData.Name(RoaArmorData.BaseId(row["id"]?.ToString() ?? string.Empty))
                + " ×" + Mathf.Max(1, row["qty"]?.ToObject<int>() ?? 1)
                + (((row["itemRuntimeIds"] as JArray)?.Count ?? 0) > 0
                    ? " (выбрано экземпляров: " + (row["itemRuntimeIds"] as JArray).Count + ")"
                    : string.Empty)
                + TradeOfferRuntimeSummary(row)));
        }

        private static string TradeOfferRuntimeSummary(JToken row)
        {
            JArray records = row?["itemRuntimeRecords"] as JArray;
            if (records == null || records.Count == 0) return string.Empty;
            return " [" + string.Join("; ", records.Take(3).Select(record =>
                Mathf.RoundToInt(record?["condition"]?.ToObject<float>() ?? 100f) + "%"
                + ", магазин " + (record?["loaded"]?.ToObject<int>() ?? 0)
                + ", модулей " + ((record?["weaponMods"] as JObject)?.Properties().Count() ?? 0))) + "]";
        }

        private void AddSocialEntries(List<GameObject> rows, RectTransform list, JArray entries,
                                      System.Func<string, List<(string, System.Action)>> actionsFor)
        {
            if (entries == null || entries.Count == 0)
            {
                AddTextCard(rows, list, "— пусто —", string.Empty);
                return;
            }

            foreach (JToken entry in entries)
            {
                string id = entry["id"]?.ToString();
                AddTextCard(rows, list, RoaPipboy.SocialEntryLabel(entry), string.Empty, actionsFor(id));
            }
        }

        // ------------------------------------------------------------------
        // CLAN — pipboy-clan-grid (03a:325)
        // ------------------------------------------------------------------

        private void BuildClanPage(RectTransform parent)
        {
            RectTransform page = Page_(Page.Clan, parent);
            SectionTitle(page, "КЛАН");
            _clanList = ListArea(page, out _);
            BuildKromkaClanStatus(page);
        }

        private void RefreshClan()
        {
            ScrollRect scroll = _clanList.GetComponentInParent<ScrollRect>();
            float position = scroll != null ? scroll.verticalNormalizedPosition : 1f;
            JObject social = Pipboy.SocialState();
            JObject clan = social["clan"] as JObject;
            string clanName = clan?["name"]?.ToString() ?? string.Empty;
            RefreshKromkaClanStatus();

            RebuildRows(_clanRows, _clanList, () =>
            {
                int invites = (social["clanInvites"] as JArray)?.Count ?? 0;
                int memberCount = (clan?["members"] as JArray)?.Count ?? 0;
                AddDashboard(_clanRows, _clanList,
                    ("Клан", string.IsNullOrEmpty(clanName) ? "нет" : clanName),
                    ("Ранг", string.IsNullOrEmpty(clanName) ? "-" : (clan?["role"]?.ToString() ?? "Участник")),
                    ("Состав", memberCount.ToString()),
                    ("Приглашения", invites.ToString()));
                if (string.IsNullOrEmpty(clanName))
                {
                    AddHeading(_clanRows, _clanList, "НЕТ КЛАНА");
                    AddClanCreateRow();
                }
                else
                {
                    AddHeading(_clanRows, _clanList, "ВАШ КЛАН");
                    AddTextCard(_clanRows, _clanList, clanName, "Роль: " + (clan["role"]?.ToString() ?? "Участник"),
                        new List<(string, System.Action)> { ("Покинуть", () => SubmitClanSocial("leaveClan")) });

                    AddHeading(_clanRows, _clanList, "УЧАСТНИКИ");
                    JArray members = clan["members"] as JArray;
                    if (members == null || members.Count == 0) AddTextCard(_clanRows, _clanList, "— пока нет —", string.Empty);
                    else foreach (JToken member in members)
                        AddTextCard(_clanRows, _clanList, RoaPipboy.SocialEntryLabel(member), string.Empty);
                }

                AddHeading(_clanRows, _clanList, "ПРИГЛАШЕНИЯ В КЛАН");
                AddSocialEntries(_clanRows, _clanList, social["clanInvites"] as JArray,
                    entry => new List<(string, System.Action)>
                    {
                        ("Принять", () => SubmitClanSocial("acceptClan", entry)),
                        ("Отклонить", () => SubmitClanSocial("declineClan", entry))
                    });
                AddKromkaClanBaseRows(clanName);
            });
            // Rebuilding the clan cards must keep a scrolled module reachable;
            // the layout's temporary empty content otherwise snaps it to top.
            LayoutRebuilder.ForceRebuildLayoutImmediate(_clanList);
            if (scroll != null) scroll.verticalNormalizedPosition = position;
        }

        private void AddClanCreateRow()
        {
            var row = new GameObject("ClanCreate", typeof(RectTransform));
            row.transform.SetParent(_clanList, false);
            var layout = row.AddComponent<LayoutElement>();
            layout.preferredHeight = 44f;
            var back = row.AddComponent<Image>();
            back.color = CardBg;

            var fieldGo = new GameObject("Name", typeof(RectTransform));
            fieldGo.transform.SetParent(row.transform, false);
            var fieldRect = (RectTransform)fieldGo.transform;
            fieldRect.anchorMin = new Vector2(0.01f, 0.15f);
            fieldRect.anchorMax = new Vector2(0.72f, 0.85f);
            fieldRect.offsetMin = Vector2.zero;
            fieldRect.offsetMax = Vector2.zero;
            var fieldBack = fieldGo.AddComponent<Image>();
            fieldBack.color = new Color(0f, 0f, 0f, 0.45f);
            _clanNameInput = fieldGo.AddComponent<InputField>();
            Text fieldText = Label("Text", fieldRect, 14, TextAnchor.MiddleLeft, ScreenInk);
            Stretch(fieldText.rectTransform, 6f);
            fieldText.raycastTarget = false;
            fieldText.supportRichText = false;
            _clanNameInput.textComponent = fieldText;
            _clanNameInput.characterLimit = 42;
            Text placeholder = Label("Placeholder", fieldRect, 14, TextAnchor.MiddleLeft, ScreenInkDim);
            Stretch(placeholder.rectTransform, 6f);
            placeholder.text = "Название клана (от 3 символов)";
            _clanNameInput.placeholder = placeholder;

            Button create = TextButton("Create", (RectTransform)row.transform, "Создать клан", 13, out Text createText);
            var rect = (RectTransform)create.transform;
            rect.anchorMin = new Vector2(0.74f, 0.15f);
            rect.anchorMax = new Vector2(0.99f, 0.85f);
            rect.offsetMin = Vector2.zero;
            rect.offsetMax = Vector2.zero;
            create.GetComponent<Image>().color = RoaUiPalette.TileSelected;
            createText.color = AccentWarm;
            create.onClick.AddListener(() =>
            {
                string name = (_clanNameInput.text ?? string.Empty).Trim();
                if (name.Length < 3)
                {
                    SetKromkaClanStatus("Название клана должно содержать не меньше трёх символов.");
                    return;
                }
                SubmitClanSocial("createClan", null, name);
                _refreshAt = Time.unscaledTime + 0.4f;
            });

            _clanRows.Add(row);
        }

        // ------------------------------------------------------------------
        // RADIO — pipboy-radio-grid (03a:1941)
        // ------------------------------------------------------------------

        private void BuildRadioPage(RectTransform parent)
        {
            RectTransform page = Page_(Page.Radio, parent);
            SectionTitle(page, "РАДИО");
            _radioList = ListArea(page, out _);
        }

        /// <summary>
        /// .pipboy-radio-row web (03a:1941, 13:1446/1815): вся строка — кнопка,
        /// имя ЗАГЛАВНЫМИ, описание ниже; активная — янтарная рамка #d4b35b и
        /// тёплый фон rgba(67,52,20,.42).
        /// </summary>
        private void RefreshRadio()
        {
            RebuildRows(_radioRows, _radioList, () =>
            {
                for (int i = 0; i < RoaPipboy.RadioTitles.Length; i++)
                {
                    int channel = i;
                    bool active = Pipboy.RadioChannel == i;
                    var row = new GameObject("Radio:" + i, typeof(RectTransform));
                    row.transform.SetParent(_radioList, false);
                    row.AddComponent<LayoutElement>().preferredHeight = 58f;
                    var back = row.AddComponent<Image>();
                    back.color = active ? CardSelected : CardBg;
                    var outline = row.AddComponent<Outline>();
                    outline.effectColor = active ? AccentWarm : ScreenBorder;
                    outline.effectDistance = new Vector2(1f, -1f);
                    Text title = Label("Title", (RectTransform)row.transform, 12, TextAnchor.UpperLeft, ScreenInk, FontStyle.Bold);
                    Place_(title.rectTransform, 0f, 1f, 1f, 1f, new Vector2(10f, -26f), new Vector2(-10f, -8f));
                    title.text = RoaPipboy.RadioTitles[i].ToUpperInvariant();
                    Text body = Label("Body", (RectTransform)row.transform, 11, TextAnchor.UpperLeft, ScreenInkDim);
                    Place_(body.rectTransform, 0f, 0f, 1f, 1f, new Vector2(10f, 6f), new Vector2(-10f, -28f));
                    body.horizontalOverflow = HorizontalWrapMode.Wrap;
                    body.verticalOverflow = VerticalWrapMode.Truncate;
                    body.text = RoaPipboy.RadioDescriptions[i];
                    var button = row.AddComponent<Button>();
                    button.targetGraphic = back;
                    button.onClick.AddListener(() => { Pipboy.RadioChannel = channel; _refreshAt = 0f; });
                    _radioRows.Add(row);
                }

                // Живой эфир выбранного канала: статус приёма и последние строки из
                // сводки пустоши. Сам звук ведёт RoaRadio, страница только читает.
                RoaRadio radio = RoaRadio.Active;
                AddHeading(_radioRows, _radioList, "ЭФИР");
                if (radio == null || Pipboy.RadioChannel == RoaRadio.ChannelSilence)
                {
                    AddTextCard(_radioRows, _radioList, "Приёмник отключён", "Остаётся только системный журнал.");
                }
                else
                {
                    AddTextCard(_radioRows, _radioList, radio.StatusLine,
                        string.IsNullOrEmpty(radio.SignalLine) ? "Настройка на несущую…" : radio.SignalLine);
                    // Пластинка из библиотеки (public/radio): сводка может перезаписать
                    // строку сигнала, поэтому «сейчас играет» показывается отдельной карточкой.
                    if (radio.MusicPlaying && !string.IsNullOrEmpty(radio.NowPlayingTitle))
                        AddTextCard(_radioRows, _radioList, "♪ Сейчас играет", radio.NowPlayingTitle);
                    if (!string.IsNullOrEmpty(radio.NextUpTitle))
                        AddTextCard(_radioRows, _radioList, "Далее в эфире", radio.NextUpTitle);
                    IReadOnlyList<RoaRadio.Broadcast> lines = radio.Lines;
                    if (lines.Count == 0)
                        AddTextCard(_radioRows, _radioList, "Несущая", "Эфир пуст — ждём сводку пустоши.");
                    for (int i = 0; i < lines.Count; i++)
                        AddTextCard(_radioRows, _radioList, lines[i].Stamp, lines[i].Text);
                }
            });
        }

        // ------------------------------------------------------------------
        // Общие карточки списков
        // ------------------------------------------------------------------

        private void AddHeading(List<GameObject> rows, RectTransform list, string caption)
        {
            var row = new GameObject("Heading", typeof(RectTransform));
            row.transform.SetParent(list, false);
            var layout = row.AddComponent<LayoutElement>();
            layout.preferredHeight = 24f;
            Text text = Label("Text", (RectTransform)row.transform, 13, TextAnchor.LowerLeft, ScreenInkDim, FontStyle.Bold);
            Stretch(text.rectTransform, 4f);
            text.text = caption;
            rows.Add(row);
        }

        /// <summary>
        /// Карточка с заголовком, описанием и рядом кнопок справа — общая форма
        /// для заданий, точек мира, фракций, друзей и радио. Высота зависит
        /// от числа строк описания.
        /// </summary>
        private void AddTextCard(List<GameObject> rows, RectTransform list, string title, string body,
                                 List<(string, System.Action)> actions = null)
        {
            // Высота с учётом переноса (~135 символов в строке при ширине списка и шрифте 12).
            int lines = 1;
            if (!string.IsNullOrEmpty(body))
                foreach (string segment in body.Split('\n'))
                    lines += Mathf.Max(1, Mathf.CeilToInt(segment.Length / 135f));
            float height = 26f + lines * 16f + (actions != null && actions.Count > 0 ? 30f : 4f);

            var row = new GameObject("Card", typeof(RectTransform));
            row.transform.SetParent(list, false);
            var layout = row.AddComponent<LayoutElement>();
            layout.preferredHeight = height;
            var back = row.AddComponent<Image>();
            back.color = CardBg;

            Text head = Label("Title", (RectTransform)row.transform, 14, TextAnchor.UpperLeft, ScreenInk, FontStyle.Bold);
            head.rectTransform.anchorMin = new Vector2(0f, 1f);
            head.rectTransform.anchorMax = new Vector2(1f, 1f);
            head.rectTransform.pivot = new Vector2(0.5f, 1f);
            head.rectTransform.offsetMin = new Vector2(8f, -24f);
            head.rectTransform.offsetMax = new Vector2(-8f, -4f);
            head.text = title;

            if (!string.IsNullOrEmpty(body))
            {
                Text text = Label("Body", (RectTransform)row.transform, 12, TextAnchor.UpperLeft, ScreenInkDim);
                text.rectTransform.anchorMin = new Vector2(0f, 1f);
                text.rectTransform.anchorMax = new Vector2(1f, 1f);
                text.rectTransform.pivot = new Vector2(0.5f, 1f);
                text.rectTransform.offsetMin = new Vector2(8f, -26f - lines * 16f);
                text.rectTransform.offsetMax = new Vector2(-8f, -26f);
                text.horizontalOverflow = HorizontalWrapMode.Wrap;
                text.text = body;
            }

            if (actions != null && actions.Count > 0)
            {
                float x = 8f;
                foreach ((string caption, System.Action onClick) in actions)
                {
                    Button button = TextButton("Action", (RectTransform)row.transform, caption, 12, out Text label);
                    var rect = (RectTransform)button.transform;
                    rect.anchorMin = new Vector2(0f, 0f);
                    rect.anchorMax = new Vector2(0f, 0f);
                    rect.pivot = new Vector2(0f, 0f);
                    float width = Mathf.Max(96f, caption.Length * 8f + 24f);
                    rect.anchoredPosition = new Vector2(x, 4f);
                    rect.sizeDelta = new Vector2(width, 24f);
                    x += width + 6f;
                    button.GetComponent<Image>().color = RoaUiPalette.TileSelected;
                    label.color = AccentWarm;
                    button.interactable = onClick != null && (Pipboy == null || !Pipboy.ProgressionPending);
                    if (onClick == null) label.color = new Color(AccentWarm.r, AccentWarm.g, AccentWarm.b, 0.55f);
                    System.Action act = onClick;
                    button.onClick.AddListener(() => { if (act == null) return; act(); _refreshAt = Time.unscaledTime + 0.3f; });
                }
            }

            rows.Add(row);
        }

        /// <summary>.pipboy-quest-section-title: золотой заголовок секции капсом.</summary>
        private void AddSectionTitle(List<GameObject> rows, RectTransform list, string caption)
        {
            var row = new GameObject("Section", typeof(RectTransform));
            row.transform.SetParent(list, false);
            row.AddComponent<LayoutElement>().preferredHeight = 22f;
            Text text = Label("Title", (RectTransform)row.transform, 12, TextAnchor.LowerLeft, AccentWarm, FontStyle.Bold);
            text.rectTransform.anchorMin = Vector2.zero;
            text.rectTransform.anchorMax = Vector2.one;
            text.rectTransform.offsetMin = new Vector2(4f, 0f);
            text.rectTransform.offsetMax = new Vector2(-4f, 0f);
            text.text = caption.ToUpperInvariant();
            rows.Add(row);
        }

        private static bool Contains(JArray array, string value)
        {
            if (array == null || string.IsNullOrEmpty(value)) return false;
            foreach (JToken token in array)
                if (token?.ToString() == value) return true;
            return false;
        }

        // ------------------------------------------------------------------
        // Мелкие помощники uGUI
        // ------------------------------------------------------------------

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

        private Text SectionTitle(RectTransform page, string caption)
        {
            Text title = Label("SectionTitle", page, 17, TextAnchor.MiddleLeft, ScreenInk, FontStyle.Bold);
            title.rectTransform.anchorMin = new Vector2(0f, 1f);
            title.rectTransform.anchorMax = new Vector2(1f, 1f);
            title.rectTransform.pivot = new Vector2(0.5f, 1f);
            title.rectTransform.offsetMin = new Vector2(4f, -26f);
            title.rectTransform.offsetMax = new Vector2(-4f, 0f);
            title.text = caption;
            return title;
        }

        private static Text Label(string name, RectTransform parent, int size,
                                  TextAnchor anchor, Color color, FontStyle style = FontStyle.Normal)
        {
            RectTransform rect = Child(name, parent);
            var text = rect.gameObject.AddComponent<Text>();
            text.font = RoaUiFont.Default;
            text.fontSize = size;
            text.alignment = anchor;
            text.color = color;
            text.fontStyle = style;
            text.raycastTarget = false;
            text.supportRichText = false;
            text.horizontalOverflow = HorizontalWrapMode.Wrap;
            text.verticalOverflow = VerticalWrapMode.Overflow;
            return text;
        }

        private static Button TextButton(string name, Transform parent, string caption,
                                         int size, out Text label)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent, false);
            var image = go.AddComponent<Image>();
            image.sprite = RoaUiPalette.Plate();
            image.type = Image.Type.Sliced;
            image.color = CardBg;
            var button = go.AddComponent<Button>();
            button.targetGraphic = image;

            label = Label("Label", (RectTransform)go.transform, size, TextAnchor.MiddleCenter, ScreenInk);
            Stretch(label.rectTransform, 2f);
            label.raycastTarget = false;
            label.text = caption;
            return button;
        }
    }
}
