using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using TMPro;
using Newtonsoft.Json.Linq;

namespace RealmOfAshes.Game
{
    public sealed partial class RoaHudCanvas
    {
        private GameObject _apocalypseCompass;
        private RectTransform _apocalypseCompassTape;
        private Text _navigationHeading, _navigationCaption;
        private readonly RectTransform[] _navigationTicks = new RectTransform[9];
        private readonly Text[] _navigationTickLabels = new Text[9];
        private int _navigationStep = int.MinValue;
        private bool _navigationLayoutSet, _navigationMobile, _navigationNarrow;
        private static readonly string[] NavigationSides = { "С", "СВ", "В", "ЮВ", "Ю", "ЮЗ", "З", "СЗ" };
        private static readonly string[] NavigationReadouts = BuildNavigationReadouts();
        private static readonly string[] NavigationTickCaptions = BuildNavigationTickCaptions();
        private GameObject _apocalypseActionBar;
        private readonly Image[] _apocalypseSlotIcons = new Image[RoaQuickbar.SlotCount];
        private readonly Text[] _artifactCooldownLabels = new Text[RoaQuickbar.SlotCount];
        private RectTransform _apocalypseApLampRow;
        private GameObject _apocalypseApLampSample;
        private readonly List<RectTransform> _apocalypseApLamps = new List<RectTransform>();
        private GameObject _apocalypseWeapon;
        private TextMeshProUGUI _apocalypseWeaponName;
        private TextMeshProUGUI _apocalypseWeaponAmmo;
        private Image _apocalypseWeaponIcon;
        private readonly Toggle[] _apocalypseBullets = new Toggle[16];
        private GameObject _apocalypseQuest;
        private TextMeshProUGUI _apocalypseQuestTitle;
        private readonly TextMeshProUGUI[] _apocalypseQuestRows =
            new TextMeshProUGUI[3];
        private readonly GameObject[] _apocalypseQuestItems = new GameObject[3];
        private GameObject _apocalypseLevelUp;
        private Text _apocalypseLevelNumber;
        private Image _apocalypseCursor;
        private Material _hudReadableTextMaterial;
        private int _observedLevel = -1;
        private float _levelUpUntil;

        private static string[] BuildNavigationReadouts()
        {
            var labels = new string[360];
            for (int i = 0; i < labels.Length; i++) labels[i] = NavigationSides[((i + 22) / 45) % 8] + " · " + i.ToString("000") + "°";
            return labels;
        }

        private static string[] BuildNavigationTickCaptions()
        {
            var labels = new string[24];
            for (int i = 0; i < labels.Length; i++) labels[i] = i % 3 == 0 ? NavigationSides[i / 3] : (i * 15).ToString();
            return labels;
        }

        private void BuildNavigationCompass()
        {
            RectTransform panel = PanelRect("ApocalypseCompass", _safeRoot, new Vector2(.5f, 1f),
                new Vector2(.5f, 1f), new Vector2(0f, -12f), new Vector2(288f, 42f));
            _apocalypseCompass = panel.gameObject;
            _navigationCaption = NavigationLabel("CourseCaption", panel, new Vector2(12f, -4f), new Vector2(62f, 12f), 8,
                TextAnchor.MiddleLeft, MutedInk);
            _navigationCaption.text = "КУРС";
            _navigationHeading = NavigationLabel("Course", panel, new Vector2(12f, -17f), new Vector2(92f, 24f), 15,
                TextAnchor.MiddleLeft, ActionAmber);
            _navigationHeading.text = "—";
            RectTransform tape = Rect("HeadingTape", panel, new Vector2(0f, 1f), new Vector2(0f, 1f),
                new Vector2(0f, 1f), new Vector2(102f, -7f), new Vector2(174f, 28f));
            tape.gameObject.AddComponent<RectMask2D>();
            _apocalypseCompassTape = tape;
            for (int i = 0; i < _navigationTicks.Length; i++)
            {
                RectTransform tick = Rect("Bearing" + i, tape, new Vector2(.5f, 1f), new Vector2(.5f, 1f),
                    new Vector2(.5f, 1f), Vector2.zero, new Vector2(32f, 28f));
                _navigationTicks[i] = tick;
                RectTransform line = Rect("Tick", tick, new Vector2(.5f, 1f), new Vector2(.5f, 1f),
                    new Vector2(.5f, 1f), Vector2.zero, new Vector2(1f, 5f));
                Image stroke = line.gameObject.AddComponent<Image>();stroke.color = Border;stroke.raycastTarget = false;
                _navigationTickLabels[i] = NavigationLabel("Label", tick, new Vector2(0f, -9f), new Vector2(32f, 18f), 10,
                    TextAnchor.MiddleCenter, MutedInk);
            }
            RectTransform cursor = Rect("CourseNeedle", tape, new Vector2(.5f, 1f), new Vector2(.5f, 1f),
                new Vector2(.5f, 1f), Vector2.zero, new Vector2(2f, 8f));
            Image needle = cursor.gameObject.AddComponent<Image>();needle.color = ActionAmber;needle.raycastTarget = false;
            panel.gameObject.SetActive(false);
        }

        private void RefreshNavigationCompass(bool mobile)
        {
            bool narrow = mobile && _safeRoot.rect.width < 900f;
            if (!_navigationLayoutSet || _navigationMobile != mobile || _navigationNarrow != narrow)
            {
                _navigationLayoutSet = true;_navigationMobile = mobile;_navigationNarrow = narrow;
                RectTransform panel = (RectTransform)_apocalypseCompass.transform;
                panel.anchorMin = panel.anchorMax = narrow ? new Vector2(0f, 1f) : new Vector2(.5f, 1f);
                panel.pivot = narrow ? new Vector2(0f, 1f) : new Vector2(.5f, 1f);
                panel.anchoredPosition = narrow ? new Vector2(12f, -126f) : new Vector2(0f, -12f);
                panel.sizeDelta = new Vector2(narrow ? 108f : 288f, 42f);
                panel.localScale = Vector3.one * (mobile ? 1.25f : 1f);
                _apocalypseCompassTape.gameObject.SetActive(!narrow);
                _navigationHeading.fontSize = (mobile ? 18 : 15) * NavigationFontDensity;
                _navigationCaption.fontSize = (mobile ? 12 : 9) * NavigationFontDensity;
                for (int i = 0; i < _navigationTickLabels.Length; i++) _navigationTickLabels[i].fontSize = (mobile ? 14 : 11) * NavigationFontDensity;
            }
            // This retains the existing player/aim heading; it is not camera yaw.
            if (_minimap == null || !_minimap.HasPlayer)
            {
                _navigationHeading.text = "—";
                _apocalypseCompassTape.gameObject.SetActive(false);
                return;
            }
            _apocalypseCompassTape.gameObject.SetActive(!narrow);
            float heading = Mathf.Repeat(_minimap.PlayerHeading, 360f);
            int degrees = Mathf.RoundToInt(heading) % 360;
            if (_navigationHeading.text != NavigationReadouts[degrees]) _navigationHeading.text = NavigationReadouts[degrees];
            int step = Mathf.FloorToInt(heading / 15f);
            float fraction = heading / 15f - step;
            for (int i = 0; i < _navigationTicks.Length; i++)
            {
                _navigationTicks[i].anchoredPosition = new Vector2((i - 4 - fraction) * 30f, 0f);
                if (_navigationStep != step)
                {
                    int bearing = (step + i - 4 + 24) % 24;
                    _navigationTickLabels[i].text = NavigationTickCaptions[bearing];
                    _navigationTickLabels[i].color = bearing % 3 == 0 ? Ink : MutedInk;
                }
            }
            _navigationStep = step;
        }


        private Text _apocalypseApValue;

        private bool TryBuildApocalypseActionBar(RectTransform panel)
        {
            // Keep item icons, cooldowns and real Button callbacks; the HUD shell
            // is lightweight geometry rather than the decorative machinery rig.
            panel.GetComponent<Image>().enabled = false;
            panel.GetComponent<Outline>().enabled = false;
            _apocalypseActionBar = new GameObject("ApocalypseHotBar", typeof(RectTransform));
            RectTransform bar = (RectTransform)_apocalypseActionBar.transform;
            bar.SetParent(panel, false);
            bar.anchorMin = bar.anchorMax = new Vector2(0.5f, 0f);
            bar.pivot = new Vector2(0.5f, 0f);
            bar.anchoredPosition = new Vector2(0f, 50f);
            bar.sizeDelta = new Vector2(800f, 190f);
            bar.localScale = Vector3.one * 0.5f;
            Image tray = bar.gameObject.AddComponent<Image>();
            ApplyMatteSurface(tray, Panel);tray.raycastTarget = false;
            panel.sizeDelta = new Vector2(400f, 190f);
            RectTransform items = Rect("ActionBar", bar, new Vector2(.5f, 0f), new Vector2(.5f, 0f),
                new Vector2(.5f, 0f), Vector2.zero, new Vector2(800f, 120f));
            RectTransform retiredFrame = Rect("Frame", items, Vector2.zero, Vector2.one,
                new Vector2(.5f, .5f), Vector2.zero, Vector2.zero);
            retiredFrame.gameObject.SetActive(false);
            for (int i = 0; i < RoaQuickbar.SlotCount; i++)
            {
                int index = i;
                RectTransform slot = Rect("Item_" + i.ToString("00"), items,
                    new Vector2(.5f, 0f), new Vector2(.5f, 0f), new Vector2(.5f, 0f),
                    new Vector2((i - 2.5f) * (800f / 6f), 0f), new Vector2(126f, 120f));
                Image plate = slot.gameObject.AddComponent<Image>();
                ApplyMatteSurface(plate, new Color(.115f, .14f, .16f, 1f));plate.raycastTarget = true;
                Button button = slot.gameObject.AddComponent<Button>();button.targetGraphic = plate;
                ColorBlock colors = button.colors;
                colors.normalColor = Color.white;
                colors.highlightedColor = new Color(1.30f, 1.30f, 1.30f, 1f);
                colors.selectedColor = colors.highlightedColor;
                colors.pressedColor = new Color(.75f, .75f, .75f, 1f);
                colors.disabledColor = new Color(.55f, .55f, .55f, 1f);
                button.colors = colors;
                button.onClick.AddListener(() => UseHudSlot(index));
                _slotButtons[i] = button;
                RectTransform selected = Rect("Selected", slot, Vector2.zero, new Vector2(1f, 0f),
                    new Vector2(.5f, 0f), new Vector2(0f, 0f), new Vector2(-20f, 4f));
                Image selectedImage = selected.gameObject.AddComponent<Image>();
                selectedImage.color = ActionAmber;selectedImage.raycastTarget = false;selected.gameObject.SetActive(false);
                RectTransform icon = Rect("ItemIcon", slot, new Vector2(.5f, .5f), new Vector2(.5f, .5f),
                    new Vector2(.5f, .5f), new Vector2(0f, -3f), new Vector2(76f, 70f));
                _apocalypseSlotIcons[i] = icon.gameObject.AddComponent<Image>();
                _apocalypseSlotIcons[i].preserveAspect = true;_apocalypseSlotIcons[i].raycastTarget = false;
                _apocalypseSlotIcons[i].enabled = false;
                _slotTexts[i] = Label("LiveSlotLabel_" + i, slot, new Vector2(12f, -7f),
                    new Vector2(40f, 40f), 24, TextAnchor.UpperLeft, MutedInk);
                _slotTexts[i].text = (i + 1).ToString();
                Text cooldown = Label("ArtifactCooldown", slot, Vector2.zero, new Vector2(116f, 48f),
                    34, TextAnchor.MiddleCenter, Ink, FontStyle.Bold);
                cooldown.rectTransform.anchorMin = cooldown.rectTransform.anchorMax = new Vector2(.5f, .5f);
                cooldown.rectTransform.pivot = new Vector2(.5f, .5f);
                _artifactCooldownLabels[i] = cooldown;
            }
            _apocalypseApLampRow = Rect("ActionPointLamps", bar, new Vector2(.5f, 0f), new Vector2(.5f, 0f),
                new Vector2(.5f, 0f), Vector2.zero, new Vector2(800f, 190f));
            RectTransform sample = Rect("ActionPointSample", bar, new Vector2(.5f, 0f), new Vector2(.5f, 0f),
                new Vector2(.5f, .5f), Vector2.zero, new Vector2(70f, 8f));
            Image sampleBack = sample.gameObject.AddComponent<Image>();
            sampleBack.color = new Color(.20f, .24f, .25f, 1f);sampleBack.raycastTarget = false;
            RectTransform glow = Rect("Valve_Active", sample, Vector2.zero, Vector2.one,
                new Vector2(.5f, .5f), Vector2.zero, Vector2.zero);
            Image glowImage = glow.gameObject.AddComponent<Image>();glowImage.color = HpHealthy;glowImage.raycastTarget = false;
            _apocalypseApLampSample = sample.gameObject;sample.gameObject.SetActive(false);
            _apocalypseApValue = Label("ActionPointValue", bar, new Vector2(-400f, 184f), new Vector2(300f, 38f),
                30, TextAnchor.MiddleLeft, MutedInk);
            _apocalypseApValue.rectTransform.anchorMin = _apocalypseApValue.rectTransform.anchorMax = new Vector2(.5f, 0f);
            _quickStatus = Label("Status", bar, new Vector2(400f, 184f), new Vector2(450f, 38f),
                24, TextAnchor.MiddleRight, MutedInk);
            _quickStatus.rectTransform.anchorMin = _quickStatus.rectTransform.anchorMax = new Vector2(.5f, 0f);
            _quickStatus.rectTransform.pivot = new Vector2(1f, 1f);
            return true;
        }

        private void RefreshApocalypseActionBar()
        {
            if (_quickbar == null || _hud == null) return;
            RefreshApocalypseApLamps(_hud.MaxAp, _hud.Ap);

            for (int i = 0; i < _slotButtons.Length; i++)
            {
                string item = i < _quickbar.Slots.Count ? _quickbar.Slots[i] : string.Empty;
                Sprite sprite = RoaApocalypseItemIcons.For(_quickbar.SlotItemId(i));
                Image icon = _apocalypseSlotIcons[i];
                if (icon != null)
                {
                    icon.sprite = sprite;
                    icon.enabled = sprite != null;
                    icon.preserveAspect = true;
                    icon.color = _quickbar.IsSlotAvailable(i) ? Color.white
                        : new Color(0.5f, 0.5f, 0.5f, 0.7f);
                }
                Transform selected = _slotButtons[i].transform.Find("Selected");
                if (selected != null)
                    selected.gameObject.SetActive(_quickbar.IsSlotActive(i));
                if (_artifactCooldownLabels[i] != null)
                {
                    float remaining = _quickbar.SlotCooldownSeconds(i);
                    _artifactCooldownLabels[i].fontSize = MobileHudMode ? 52 : 34;
                    _artifactCooldownLabels[i].rectTransform.sizeDelta = new Vector2(116f, MobileHudMode ? 76f : 48f);
                    _artifactCooldownLabels[i].rectTransform.anchoredPosition = new Vector2(0f, MobileHudMode ? -14f : -24f);
                    _artifactCooldownLabels[i].text = remaining > 0f ? Mathf.CeilToInt(remaining) + " с" : string.Empty;
                }
            }
            _quickStatus.text = _quickbar.CanvasStatus;
        }

        private void RefreshApocalypseApLamps(int maxAp, float currentAp)
        {
            if (_apocalypseApLampRow == null || _apocalypseApLampSample == null) return;
            int count = Mathf.Clamp(maxAp, 0, 99);
            while (_apocalypseApLamps.Count < count)
            {
                GameObject lamp = Instantiate(_apocalypseApLampSample,
                    _apocalypseApLampRow, false);
                lamp.name = "ActionPoint_" + (_apocalypseApLamps.Count + 1).ToString("00");
                lamp.SetActive(true);
                RectTransform rect = (RectTransform)lamp.transform;
                rect.anchorMin = rect.anchorMax = new Vector2(0.5f, 0f);
                rect.pivot = new Vector2(0.5f, 0.5f);
                foreach (Graphic graphic in lamp.GetComponentsInChildren<Graphic>(true))
                    graphic.raycastTarget = false;
                _apocalypseApLamps.Add(rect);
            }

            int lit = Mathf.Clamp(Mathf.FloorToInt(currentAp), 0, count);
            int columns = count <= 24 ? count : Mathf.CeilToInt(count / 3f);
            float barWidth = CompactQuickbarLayout ? 720f : 800f;
            float innerWidth = barWidth - 32f;
            float pitch = columns > 0 ? innerWidth / columns : innerWidth;
            for (int i = 0; i < _apocalypseApLamps.Count; i++)
            {
                RectTransform lamp = _apocalypseApLamps[i];
                bool shown = i < count;lamp.gameObject.SetActive(shown);
                if (!shown) continue;
                int row = i / columns;
                int rowCount = Mathf.Min(columns, count - row * columns);
                int column = i % columns;
                lamp.anchoredPosition = new Vector2((column - (rowCount - 1) * .5f) * pitch, 140f + row * 14f);
                lamp.localScale = Vector3.one;lamp.sizeDelta = new Vector2(Mathf.Max(2f, pitch - 5f), 7f);
                Transform glow = lamp.Find("Valve_Active");
                if (glow != null) glow.gameObject.SetActive(i < lit);
            }
            if (_apocalypseApValue != null)
            {
                _apocalypseApValue.text = "ОД  " + currentAp.ToString("0.#") + " / " + count;
                float textHeight = Mathf.Max(44f, Mathf.Ceil(Mathf.Max(
                    _apocalypseApValue.preferredHeight, _quickStatus.preferredHeight)) + 4f);
                float headerTop = 152f + textHeight
                    + (columns > 0 ? (Mathf.Max(0, count - 1) / columns) * 14f : 0f);
                ((RectTransform)_apocalypseActionBar.transform).sizeDelta = new Vector2(barWidth, headerTop + 8f);
                _apocalypseApValue.rectTransform.sizeDelta = new Vector2(innerWidth * .375f, textHeight);
                _quickStatus.rectTransform.sizeDelta = new Vector2(innerWidth * .5625f, textHeight);
                _apocalypseApValue.rectTransform.anchoredPosition = new Vector2(-innerWidth * .5f, headerTop);
                _quickStatus.rectTransform.anchoredPosition = new Vector2(innerWidth * .5f, headerTop);
            }
        }

        private static TextMeshProUGUI ModernWeaponLabel(string name, RectTransform parent,
            Vector2 position, Vector2 size, float fontSize, TextAlignmentOptions alignment)
        {
            RectTransform rect = Rect(name, parent, new Vector2(0f, 1f), new Vector2(0f, 1f),
                new Vector2(0f, 1f), position, size);
            var text = rect.gameObject.AddComponent<TextMeshProUGUI>();
            text.fontSize = fontSize;text.color = Ink;text.alignment = alignment;
            text.enableAutoSizing = true;text.fontSizeMin = fontSize - 2f;text.fontSizeMax = fontSize;
            text.textWrappingMode = TextWrappingModes.NoWrap;text.overflowMode = TextOverflowModes.Ellipsis;
            text.raycastTarget = false;return text;
        }

        private void BuildApocalypseReferenceOverlays()
        {
            GameObject questPrefab = Resources.Load<GameObject>(
                "ApocalypseHud/HUD_Apocalypse_Objective_02");
            if (questPrefab != null)
            {
                _apocalypseQuest = Instantiate(questPrefab, _safeRoot, false);
                _apocalypseQuest.name = "ApocalypseCurrentQuest";
                RectTransform rect = (RectTransform)_apocalypseQuest.transform;
                rect.anchorMin = rect.anchorMax = new Vector2(1f, 1f);
                rect.pivot = new Vector2(1f, 1f);
                rect.localScale = Vector3.one * 0.27f;
                _apocalypseQuestTitle = rect.Find(
                    "Content/HUD_ChapterHeader/Content/Label_Location")
                    ?.GetComponent<TextMeshProUGUI>();
                for (int i = 0; i < _apocalypseQuestRows.Length; i++)
                {
                    Transform item = rect.Find("Content/Objective_List/Objective_Item_"
                        + i.ToString("00"));
                    _apocalypseQuestItems[i] = item != null ? item.gameObject : null;
                    _apocalypseQuestRows[i] = item?.Find("Content/Text/Label_Objective")
                        ?.GetComponent<TextMeshProUGUI>();
                }
                foreach (Animator animator in rect.GetComponentsInChildren<Animator>(true))
                    animator.enabled = false;
                foreach (Graphic graphic in rect.GetComponentsInChildren<Graphic>(true))
                    graphic.raycastTarget = false;
                _apocalypseQuest.SetActive(false);
            }

            RectTransform weapon = PanelRect("ApocalypseEquippedWeapon", _safeRoot,
                new Vector2(1f, 0f), new Vector2(1f, 0f), new Vector2(-16f, 16f), new Vector2(216f, 112f));
            _apocalypseWeapon = weapon.gameObject;
            weapon.localScale = Vector3.one * .8f;
            _apocalypseWeaponName = ModernWeaponLabel("Label_GunName", weapon,
                new Vector2(12f, -10f), new Vector2(192f, 28f), 18f, TextAlignmentOptions.TopLeft);
            _apocalypseWeaponName.color = MutedInk;
            _apocalypseWeaponAmmo = ModernWeaponLabel("Label_AmmoCount", weapon,
                new Vector2(88f, -40f), new Vector2(116f, 56f), 32f, TextAlignmentOptions.MidlineRight);
            RectTransform weaponIcon = Rect("Icon_CurrentWeapon", weapon, new Vector2(0f, 1f), new Vector2(0f, 1f),
                new Vector2(0f, 1f), new Vector2(12f, -40f), new Vector2(64f, 46f));
            _apocalypseWeaponIcon = weaponIcon.gameObject.AddComponent<Image>();
            _apocalypseWeaponIcon.preserveAspect = true;_apocalypseWeaponIcon.raycastTarget = false;
            for (int i = 0; i < _apocalypseBullets.Length; i++)
            {
                RectTransform bullet = Rect("Bullet_" + i.ToString("00"), weapon,
                    new Vector2(1f, 0f), new Vector2(1f, 0f), new Vector2(1f, 0f),
                    new Vector2(-12f - (15 - i) * 6f, 8f), new Vector2(3f, 6f));
                Image back = bullet.gameObject.AddComponent<Image>();back.color = Border;back.raycastTarget = false;
                RectTransform active = Rect("Active", bullet, Vector2.zero, Vector2.one,
                    new Vector2(.5f, .5f), Vector2.zero, Vector2.zero);
                Image fill = active.gameObject.AddComponent<Image>();fill.color = Ink;fill.raycastTarget = false;
                Toggle toggle = bullet.gameObject.AddComponent<Toggle>();toggle.targetGraphic = back;toggle.graphic = fill;
                toggle.interactable = false;toggle.transition = Selectable.Transition.None;
                _apocalypseBullets[i] = toggle;
            }
            _apocalypseWeapon.SetActive(false);

            AddWeaponTextBacking(_apocalypseWeaponName, "WeaponNameBacking");
            AddWeaponTextBacking(_apocalypseWeaponAmmo, "WeaponAmmoBacking");

            BuildNavigationCompass();

            GameObject levelPrefab = Resources.Load<GameObject>(
                "ApocalypseHud/HUD_Apocalypse_Event_LevelUp_01");
            if (levelPrefab != null)
            {
                _apocalypseLevelUp = Instantiate(levelPrefab, _safeRoot, false);
                _apocalypseLevelUp.name = "ApocalypseLevelUp";
                RectTransform rect = (RectTransform)_apocalypseLevelUp.transform;
                rect.anchorMin = rect.anchorMax = new Vector2(0.5f, 0.5f);
                rect.pivot = new Vector2(0.5f, 0.5f);
                rect.anchoredPosition = new Vector2(0f, 50f);
                rect.localScale = Vector3.one * 0.38f;
                foreach (Animator animator in rect.GetComponentsInChildren<Animator>(true))
                    animator.enabled = false;
                foreach (CanvasGroup group in rect.GetComponentsInChildren<CanvasGroup>(true))
                {
                    group.alpha = 1f;
                    group.blocksRaycasts = false;
                    group.interactable = false;
                }
                foreach (Graphic graphic in rect.GetComponentsInChildren<Graphic>(true))
                    graphic.raycastTarget = false;
                Transform number = rect.Find("LevelBox/Label_PlayerLevel");
                if (number != null)
                {
                    Behaviour sampleText = number.GetComponent("TextMeshProUGUI") as Behaviour;
                    if (sampleText != null) sampleText.enabled = false;
                    _apocalypseLevelNumber = Label("LiveLevelNumber", number,
                        Vector2.zero, new Vector2(220f, 195f), 86,
                        TextAnchor.MiddleCenter, new Color(0.20f, 0.17f, 0.11f),
                        FontStyle.Bold);
                    Stretch(_apocalypseLevelNumber.rectTransform, Vector2.zero);
                    _apocalypseLevelNumber.raycastTarget = false;
                }
                _apocalypseLevelUp.SetActive(false);
            }

            Sprite crosshair = Resources.Load<Sprite>(
                "ApocalypseHud/SPR_Apocalypse_MouseCursor_Crosshair_01");
            if (crosshair != null)
            {
                RectTransform rect = Rect("ApocalypseCursor", _canvas.transform,
                    Vector2.zero, Vector2.zero, new Vector2(0.5f, 0.5f),
                    Vector2.zero, new Vector2(30f, 30f));
                _apocalypseCursor = rect.gameObject.AddComponent<Image>();
                _apocalypseCursor.sprite = crosshair;
                _apocalypseCursor.preserveAspect = true;
                _apocalypseCursor.raycastTarget = false;
                _apocalypseCursor.gameObject.SetActive(false);
            }
        }

        private void RefreshApocalypseReferenceOverlays(bool worldHud, bool mobile, bool details)
        {
            bool visible = worldHud && _hud != null && _hud.HasState;
            bool showPanels = visible && details;
            if (showPanels && _apocalypseQuest != null)
            {
                RectTransform quest = (RectTransform)_apocalypseQuest.transform;
                quest.localScale = Vector3.one * (mobile ? 0.30f : 0.27f);
                RectTransform mapPanel = _mapPanel != null ? (RectTransform)_mapPanel.transform : null;
                float belowMap = mapPanel != null
                    ? -mapPanel.anchoredPosition.y + mapPanel.rect.height * mapPanel.localScale.y + 12f
                    : mobile ? 153f : 225f;
                quest.anchoredPosition = new Vector2(-12f, -belowMap);
            }
            RefreshApocalypseCurrentQuest(showPanels);
            if (showPanels && _apocalypseActionBar != null)
            {
                _apocalypseActionBar.transform.localScale = Vector3.one * (mobile ? 0.625f : 0.5f);
                ((RectTransform)_apocalypseActionBar.transform).anchoredPosition = Vector2.zero;
                RectTransform bar = (RectTransform)_apocalypseActionBar.transform;
                float contentHeight = bar.anchoredPosition.y + bar.rect.height * bar.localScale.y + 8f;
                ((RectTransform)_quickPanel.transform).sizeDelta = new Vector2(bar.rect.width * bar.localScale.x,
                    mobile ? contentHeight : Mathf.Max(190f, contentHeight));
                ApplyQuickbarLayout(mobile);
            }
            if (_apocalypseWeapon != null) _apocalypseWeapon.SetActive(showPanels && _hud.WeaponId != "fists");
            if (_apocalypseWeapon != null && _apocalypseWeapon.activeSelf)
            {
                // Keep the weapon readout on the same bottom line as the quick slots.
                RectTransform weaponRect = (RectTransform)_apocalypseWeapon.transform;
                weaponRect.localScale = Vector3.one * (mobile ? .9f : .8f);
                if (_apocalypseWeaponName != null)
                {
                    _apocalypseWeaponName.fontSizeMin = mobile ? 20f : 16f;
                    _apocalypseWeaponName.fontSizeMax = mobile ? 22f : 18f;
                }
                RectTransform quickbarRect = _quickPanel != null
                    ? (RectTransform)_quickPanel.transform : null;
                if (quickbarRect != null && _safeRoot.rect.width > 1f)
                {
                    float quickbarRight = quickbarRect.anchoredPosition.x
                        + quickbarRect.rect.width * quickbarRect.localScale.x * 0.5f;
                    float weaponWidth = weaponRect.rect.width * weaponRect.localScale.x;
                    float rightEdge = Mathf.Min(quickbarRight + weaponWidth + 16f,
                        _safeRoot.rect.width * 0.5f - 16f);
                    weaponRect.anchoredPosition = new Vector2(
                        rightEdge - _safeRoot.rect.width * 0.5f,
                        quickbarRect.anchoredPosition.y + (_apocalypseActionBar != null
                            ? ((RectTransform)_apocalypseActionBar.transform).anchoredPosition.y : 2f) * quickbarRect.localScale.y);
                }
                if (mobile && _mobileCanvas != null
                    && _mobileCanvas.TryGetButtonScreenRect("Menu", out Rect menu))
                {
                    // The left column is clear below Menu while the command tray is open.
                    Vector2 topLeft = new Vector2(menu.xMin, menu.yMin - 8f * HudPixelsPerCssPixel);
                    if (RectTransformUtility.ScreenPointToLocalPointInRectangle(_safeRoot, topLeft, null, out Vector2 local))
                    {
                        Vector2 size = Vector2.Scale(weaponRect.rect.size, weaponRect.localScale);
                        weaponRect.anchoredPosition = local - new Vector2(_safeRoot.rect.xMax, _safeRoot.rect.yMin)
                            + new Vector2(size.x, -size.y);
                    }
                }
                if (_apocalypseWeaponName != null)
                    _apocalypseWeaponName.text = RoaWeaponData.Get(_hud.WeaponId).Name;
                if (_apocalypseWeaponAmmo != null)
                    _apocalypseWeaponAmmo.text = _hud.MagSize > 0
                        ? _hud.Loaded + "/" + _hud.ReserveAmmo : "—";
                if (_apocalypseWeaponIcon != null)
                {
                    _apocalypseWeaponIcon.sprite = RoaApocalypseItemIcons.For(_hud.WeaponId);
                    _apocalypseWeaponIcon.enabled = _apocalypseWeaponIcon.sprite != null;
                    _apocalypseWeaponIcon.preserveAspect = true;
                }
                for (int i = 0; i < _apocalypseBullets.Length; i++)
                    if (_apocalypseBullets[i] != null)
                        _apocalypseBullets[i].isOn = i < _hud.Loaded;
            }
            if (_apocalypseCompass != null)
            {
                _apocalypseCompass.SetActive(showPanels);
                if (showPanels) RefreshNavigationCompass(mobile);
            }

            if (_hud != null && _hud.HasState)
            {
                int level = _hud.Level;
                if (_observedLevel >= 0 && level > _observedLevel)
                    _levelUpUntil = Time.unscaledTime + 3.5f;
                _observedLevel = level;
                if (_apocalypseLevelNumber != null)
                    _apocalypseLevelNumber.text = level.ToString();
            }
            else _observedLevel = -1;
            if (_apocalypseLevelUp != null)
                _apocalypseLevelUp.SetActive(visible && Time.unscaledTime < _levelUpUntil);

            if (_apocalypseCursor != null)
            {
                bool overUi = EventSystem.current != null
                    && EventSystem.current.IsPointerOverGameObject();
                bool show = visible && !mobile && !overUi && !RoaHudLayout.Editing;
                _apocalypseCursor.gameObject.SetActive(show);
                if (show)
                {
                    RectTransform rect = (RectTransform)_apocalypseCursor.transform;
                    Vector2 pointer = Input.mousePosition;
                    rect.anchoredPosition = pointer / Mathf.Max(0.01f, _canvas.scaleFactor);
                }
                Cursor.visible = !show;
            }
        }

        private void RefreshApocalypseCurrentQuest(bool visible)
        {
            if (_apocalypseQuest == null) return;
            JObject current = visible ? ActiveJournalQuest() : null;
            _apocalypseQuest.SetActive(visible && current != null);
            if (!visible || current == null) return;
            if (_apocalypseQuestTitle != null)
                _apocalypseQuestTitle.text = current.Value<string>("title") ?? "Задание";
            string objective = current.Value<string>("currentObjectiveLabel") ?? string.Empty;
            int count = current.Value<int?>("objectiveProgressCurrent") ?? 0;
            int target = current.Value<int?>("objectiveProgressTarget") ?? 0;
            if (target > 1) objective += " (" + count + "/" + target + ")";
            string hint = current.Value<string>("currentObjectiveHint") ?? string.Empty;
            string[] lines = { objective, hint, string.Empty };
            for (int i = 0; i < _apocalypseQuestRows.Length; i++)
            {
                bool show = !string.IsNullOrWhiteSpace(lines[i]);
                if (_apocalypseQuestItems[i] != null)
                    _apocalypseQuestItems[i].SetActive(show);
                if (_apocalypseQuestRows[i] != null)
                    _apocalypseQuestRows[i].text = lines[i];
            }
        }

        private Image _mapTap;
        private bool _mapSimple;
        private RectTransform _touchJournal;
        private Text _touchObjective;
        private Image _touchJournalPlate;
        private string _touchFullObjective, _storyPin, _otherObjective;
        private float _nextObjectiveCheck;
        private JObject ActiveJournalQuest() => RoaGameBootstrap.Active?.PipboyCanvas?.PinnedKromkaQuest();

        private string PinnedObjectiveText()
        {
            var bootstrap = RoaGameBootstrap.Active;
            var journal = bootstrap?.PipboyCanvas;
            string pinned = journal?.PinnedKromkaObjective();
            if (!string.IsNullOrEmpty(pinned)) return pinned;
            string story = journal?.TrackedStoryQuestId;
            if (story != _storyPin || Time.unscaledTime >= _nextObjectiveCheck)
            {
                _storyPin = story;
                _nextObjectiveCheck = Time.unscaledTime + .5f;
                var interaction = bootstrap?.Interaction;
                _otherObjective = story != null ? interaction?.ActiveStoryObjective(story)
                    : interaction?.TrackedWorldTask?.Value<string>("title");
            }
            return _otherObjective;
        }

        public string TrackedObjectiveId => DesktopField || MobileHudMode
            ? ActiveJournalQuest()?.Value<string>("currentObjective") : null;

        public bool IsTrackedQuestNpc(string npcId)
        {
            if (string.IsNullOrEmpty(npcId) || (!DesktopField && !MobileHudMode)) return false;
            JObject quest = ActiveJournalQuest();
            string state = quest?.Value<string>("status");
            if (state == "choice" || state == "turnin") return npcId == quest.Value<string>("npcId");
            if (quest?["currentObjectiveNpcIds"] is JArray ids)
                foreach (var id in ids) if (npcId == (string)id) return true;
            return false;
        }

        private void BuildTouchJournal()
        {
            _touchJournal = ContextButton("TouchJournal", OpenQuestJournal);
            _touchJournalPlate = RoaTouchSkin.Plate(_touchJournal, "journal", DesktopArt("quest-compact"));
            _touchJournalPlate.rectTransform.anchorMin = _touchJournalPlate.rectTransform.anchorMax = new Vector2(.5f,.5f);
            _touchJournalPlate.rectTransform.pivot = new Vector2(.5f,.5f);
            _touchJournalPlate.rectTransform.anchoredPosition = Vector2.zero;
            _touchJournalPlate.rectTransform.sizeDelta = new Vector2(36f,27f);
            _touchJournalPlate.raycastTarget = false;
            _touchJournal.gameObject.SetActive(false);
        }

        private static void AddWeaponTextBacking(TMP_Text label, string name)
        {
            if (label == null) return;
            RectTransform target = label.rectTransform;
            RectTransform plate = Rect(name, target.parent, target.anchorMin, target.anchorMax,
                target.pivot, target.anchoredPosition, target.sizeDelta);
            plate.offsetMin = target.offsetMin - new Vector2(6f, 4f);
            plate.offsetMax = target.offsetMax + new Vector2(6f, 4f);
            Image background = plate.gameObject.AddComponent<Image>();
            background.color = Color.clear;
            background.raycastTarget = false;
            plate.SetSiblingIndex(target.GetSiblingIndex());
        }

        private void ApplyHudTextContrast()
        {
            TMP_Text first = _apocalypseWeaponName != null ? _apocalypseWeaponName : _syntyPromptAction;
            if (first == null || first.fontSharedMaterial == null
                || !first.fontSharedMaterial.HasProperty(ShaderUtilities.ID_OutlineWidth)) return;
            // Share one local material; keep the imported font and UI atlas intact.
            _hudReadableTextMaterial = new Material(first.fontSharedMaterial) { name = "HUD readable text" };
            _hudReadableTextMaterial.SetColor(ShaderUtilities.ID_OutlineColor, new Color(0f, 0f, 0f, 0.85f));
            _hudReadableTextMaterial.SetFloat(ShaderUtilities.ID_OutlineWidth, 0.12f);
            _hudReadableTextMaterial.EnableKeyword("OUTLINE_ON");
            foreach (TMP_Text label in new TMP_Text[] { _apocalypseWeaponName, _apocalypseWeaponAmmo,
                _syntyPromptObject, _syntyPromptAction })
                if (label != null)
                {
                    label.fontSharedMaterial = _hudReadableTextMaterial;
                    label.UpdateMeshPadding();
                }
        }

        private void ReleaseApocalypseReferenceOverlays()
        {
            if (_apocalypseCursor != null) Cursor.visible = true;
            if (_hudReadableTextMaterial != null)
            {
                if (Application.isPlaying) Destroy(_hudReadableTextMaterial);
                else DestroyImmediate(_hudReadableTextMaterial);
                _hudReadableTextMaterial = null;
            }
        }
    }
}
