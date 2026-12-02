#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using RealmOfAshes.Net;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace RealmOfAshes.EditorTools
{
    public static class RoaHudCanvasProbe
    {
        [MenuItem("Realm of Ashes/Probe/Adaptive HUD")]
        public static void Run()
        {
            Require(RoaInteraction.DisplayNpcName(JObject.Parse(
                    "{\"name\":\"Перекрёсток: ополчение у баррикады [Лиги Тракта]\"}")) == "ополчение"
                && RoaInteraction.DisplayNpcName(JObject.Parse(
                    "{\"name\":\"Дозорный Управы\",\"traderQuests\":[\"supplies\"]}")) == "Дозорный Управы"
                && RoaInteraction.IsQuestNpc(JObject.Parse(
                    "{\"kromkaNamedNpcId\":\"story_guide\"}")),
                "NPC display names or quest dialogue classification changed");
            Require(RoaEnemies.ReadBoolean(JValue.CreateNull(), true)
                    && !RoaEnemies.ReadBoolean(JValue.CreateNull())
                    && RoaEnemies.ReadBoolean(new JValue(true))
                    && !RoaEnemies.ReadBoolean(new JValue(false), true),
                "explicit JSON null is no longer safe for optional NPC flags");
            Rect first = RoaActorNameplates.AnchorScreenRect(new Vector2(320f, 220f));
            Rect second = RoaActorNameplates.AnchorScreenRect(new Vector2(330f, 220f));
            Require(first.center.x == 320f && first.yMax == 212f
                    && second.center.x == 330f && second.yMax == 212f
                    && first.Overlaps(second),
                "actor labels no longer stay directly over their own models");
            string itemsPath = Path.GetFullPath(Path.Combine(Application.dataPath,
                "..", "..", "data", "kromka", "items.json"));
            Require(RoaItemData.ApplyCatalog(JObject.Parse(File.ReadAllText(itemsPath)),
                    out string catalogError),
                "authored equipment catalog is unavailable: " + catalogError);
            Require(RoaActorNameplates.EquipmentTier(null) == 1
                    && RoaActorNameplates.EquipmentTier(new JObject
                        { ["armor"] = "metalArmor", ["weapon"] = "pistol" }) == 2
                    && RoaActorNameplates.EquipmentTier(new JObject
                        { ["armor"] = "combatArmor", ["weapon"] = "pistol" }) == 4
                    && RoaActorNameplates.RomanTier(4) == "IV",
                "nameplate tier does not follow equipped items");
            Require(RoaActorNameplates.BadgeText(new RoaActorNameplates.Entry
                        { Tier = 4, Level = 99 }) == "IV"
                    && RoaActorNameplates.BadgeText(new RoaActorNameplates.Entry
                        { IsPlayer = true, Level = 12, Tier = 4 }) == "12",
                "NPC tiers or player levels use the wrong nameplate badge");
            Require(RoaActorNameplates.DisplayActorName("ремонтник", "Враг") == "Ремонтник"
                    && RoaActorNameplates.DisplayActorName("  the Wanderer", "Игрок", false) == "The Wanderer"
                    && RoaActorNameplates.DisplayActorName("", "Игрок") == "Игрок"
                    && RoaActorNameplates.DisplayActorName(
                        "Очень длинное имя персонажа для проверки", "Игрок", false)
                        == "Очень длинное имя персонажа для проверки",
                "actor names must start with a capital letter");
            Require(RoaActorNameplates.DisplayActorName("Очень длинное имя персонажа для проверки", "NPC", true) == "Очень"
                && RoaActorNameplates.DisplayActorName("Очень длинное имя персонажа для проверки", "Игрок", false)
                    == "Очень длинное имя персонажа для проверки",
                "compact NPC name cache leaked into full player labels");
            GameObject gateRoot = new GameObject("VisibilityGateProbe");
            try
            {
                RoaVisibilityGate gate = gateRoot.AddComponent<RoaVisibilityGate>();
                MeshRenderer body = new GameObject("VisibleBody").AddComponent<MeshRenderer>();
                body.transform.SetParent(gateRoot.transform, false);
                MeshRenderer hiddenPart = new GameObject("HiddenPart").AddComponent<MeshRenderer>();
                hiddenPart.transform.SetParent(gateRoot.transform, false);
                hiddenPart.enabled = false;
                gate.SetVisible(false);
                MeshRenderer arrivingPart = new GameObject("ArrivingPart").AddComponent<MeshRenderer>();
                arrivingPart.transform.SetParent(gateRoot.transform, false);
                gate.SetVisible(false);
                Require(!body.enabled && !hiddenPart.enabled && !arrivingPart.enabled,
                    "fog gate exposed a newly loaded body part");
                gate.SetVisible(true);
                Require(body.enabled && !hiddenPart.enabled && arrivingPart.enabled,
                    "fog gate revived a deliberately hidden character part");
            }
            finally { UnityEngine.Object.DestroyImmediate(gateRoot); }
            Require(RoaActorNameplates.IsImportantNpc(true, "merchant", string.Empty)
                    && RoaActorNameplates.IsImportantNpc(true, string.Empty, "quartermaster")
                    && !RoaActorNameplates.IsImportantNpc(true, "guard", string.Empty)
                    && !RoaActorNameplates.IsImportantNpc(false, "merchant", string.Empty),
                "Unity nameplates no longer match the important-NPC role filter");
            var healthyExtra = new RoaActorNameplates.Entry { Hp = 100, MaxHp = 100 };
            RoaActorNameplates.Presentation compact = RoaActorNameplates.ResolvePresentation(
                healthyExtra, false, 6f, 20f);
            var woundedExtra = new RoaActorNameplates.Entry { Hp = 42, MaxHp = 100 };
            RoaActorNameplates.Presentation wounded = RoaActorNameplates.ResolvePresentation(
                woundedExtra, false, 6f, 20f);
            var self = new RoaActorNameplates.Entry
                { Name = "Странник", Hp = 87, MaxHp = 100, IsSelf = true, IsPlayer = true };
            RoaActorNameplates.Presentation own = RoaActorNameplates.ResolvePresentation(
                self, false, 19f, 20f);
            var hostileNpc = new RoaActorNameplates.Entry
                { Faction = RoaActorNameplates.NpcFactionLine("raiders", true), Hp = 100, MaxHp = 100, Hostile = true };
            RoaActorNameplates.Presentation hostileNpcPresentation = RoaActorNameplates.ResolvePresentation(
                hostileNpc, false, 6f, 20f);
            Require(!compact.ShowName && !compact.ShowHealthText && compact.Height <= 9f
                    && wounded.ShowHealthText && wounded.HealthText == "тяжело"
                    && own.ShowName && own.ShowHealthText && own.HealthText == "87/100"
                    && Mathf.Approximately(own.Alpha, 1f)
                    && hostileNpcPresentation.ShowFaction
                    && hostileNpc.Faction == "ВРАГ · Рейдеры",
                "compact health-bar/name hierarchy is not deterministic");
            Require(typeof(RoaHudCanvas).IsSubclassOf(typeof(MonoBehaviour)),
                    "adaptive HUD is not a Unity component");
            Vector2 desktopReference = RoaUiScale.ReferenceFor(false);
            Vector2 mobileReference = RoaUiScale.ReferenceFor(true);
            Require(desktopReference == new Vector2(1440f, 810f),
                    "desktop UI reference no longer protects laptop readability");
            Require(mobileReference == new Vector2(1280f, 720f),
                    "mobile UI reference changed unexpectedly");
            GameObject scaleProbe = new GameObject("UiScaleProbe", typeof(Canvas), typeof(UnityEngine.UI.CanvasScaler));
            UnityEngine.UI.CanvasScaler scaleProbeScaler = scaleProbe.GetComponent<UnityEngine.UI.CanvasScaler>();
            RoaUiScale.Apply(scaleProbeScaler);
            Require(scaleProbe.GetComponent<Canvas>().pixelPerfect
                    && scaleProbeScaler.uiScaleMode == UnityEngine.UI.CanvasScaler.ScaleMode.ScaleWithScreenSize
                    && scaleProbeScaler.screenMatchMode == UnityEngine.UI.CanvasScaler.ScreenMatchMode.MatchWidthOrHeight,
                "HUD scaling no longer keeps text pixel-aligned across fullscreen resolution changes");
            UnityEngine.Object.DestroyImmediate(scaleProbe);
            GameObject scrollProbe = new GameObject("UiScrollProbe", typeof(RectTransform),
                typeof(UnityEngine.UI.ScrollRect));
            UnityEngine.UI.ScrollRect wheelScroll = scrollProbe.GetComponent<UnityEngine.UI.ScrollRect>();
            RoaUiScroll.Configure(wheelScroll);
            UnityEngine.UI.Graphic wheelReceiver = scrollProbe.GetComponent<UnityEngine.UI.Graphic>();
            Require(wheelScroll.vertical && !wheelScroll.horizontal
                    && wheelScroll.viewport == scrollProbe.transform
                    && wheelScroll.scrollSensitivity >= 18f
                    && wheelReceiver != null && wheelReceiver.raycastTarget,
                "mouse-wheel scrolling no longer has a raycastable viewport in generated interfaces");
            UnityEngine.Object.DestroyImmediate(scrollProbe);
            RoaHudCanvas.LayoutProfile desktopHud = RoaHudCanvas.ResolveLayout(false);
            RoaHudCanvas.LayoutProfile mobileHud = RoaHudCanvas.ResolveLayout(true);
            float desktopConsoleTop = (desktopHud.ConsolePosition.y
                + 253f * desktopHud.ConsoleScale) / desktopReference.y;
            float mobileConsoleTop = (mobileHud.ConsolePosition.y
                + 253f * mobileHud.ConsoleScale) / mobileReference.y;
            Require(desktopConsoleTop < 0.31f && mobileConsoleTop < 0.29f,
                    "weapon console again obscures too much of the combat view");
            Require(desktopHud.QuickbarPosition.y > desktopHud.ConsolePosition.y
                        + 253f * desktopHud.ConsoleScale
                    && mobileHud.QuickbarPosition.y > mobileHud.ConsolePosition.y
                        + 253f * mobileHud.ConsoleScale,
                    "quickbar overlaps the compact weapon console");
            Require(mobileHud.PlayerScale < desktopHud.PlayerScale,
                "the mobile identity panel must leave room around the player");
            Require(RoaHudCanvas.ResolveFocusMode(false, false, false)
                        == RoaHudCanvas.HudFocusMode.Detailed
                    && RoaHudCanvas.ResolveFocusMode(true, false, false)
                        == RoaHudCanvas.HudFocusMode.Detailed
                    && RoaHudCanvas.ResolveFocusMode(false, true, false)
                        == RoaHudCanvas.HudFocusMode.Detailed
                    && RoaHudCanvas.ResolveFocusMode(false, true, false, false)
                        == RoaHudCanvas.HudFocusMode.Detailed
                    && RoaHudCanvas.ResolveFocusMode(true, true, false, false)
                        == RoaHudCanvas.HudFocusMode.Detailed
                    && RoaHudCanvas.ShowsIdentity(RoaHudCanvas.HudFocusMode.Detailed)
                    && RoaHudCanvas.ShowsIdentity(RoaHudCanvas.HudFocusMode.Combat)
                    && RoaHudCanvas.ShowsQuickbar(RoaHudCanvas.HudFocusMode.Combat,
                        false, false, false)
                    && RoaHudCanvas.ShowsQuickbar(RoaHudCanvas.HudFocusMode.Activity,
                        false, false, false)
                    && RoaHudCanvas.ShowsQuickbar(RoaHudCanvas.HudFocusMode.Combat,
                        true, false, false)
                    && RoaCombat.IsCombatPresentationActive(6.9f, 7f)
                    && !RoaCombat.IsCombatPresentationActive(7f, 7f),
                "the HUD must retain one visible arrangement through combat and activity");
            float desktopCompactTop = (RoaHudCanvas.CompactConsolePosition(false).y
                + 66f * RoaHudCanvas.CompactConsoleScale(false)) / desktopReference.y;
            float mobileCompactTop = (RoaHudCanvas.CompactConsolePosition(true).y
                + 66f * RoaHudCanvas.CompactConsoleScale(true)) / mobileReference.y;
            Require(desktopCompactTop < 0.10f && mobileCompactTop < 0.11f
                    && RoaHudCanvas.QuickbarFocusPosition(false,
                        RoaHudCanvas.HudFocusMode.Exploration).y == 14f
                    && RoaHudCanvas.QuickbarFocusPosition(true,
                        RoaHudCanvas.HudFocusMode.Combat).y == 75f,
                "the fixed action bar left its bottom-centre reference position");
            Vector2 recoveredConsole = RoaHudCanvas.ClampBottomPanelPosition(
                new Vector2(0f, -56f), new Vector2(560f, 66f), 0.94f,
                new Vector2(1920f, 1080f));
            Require(recoveredConsole.y >= 8f,
                "legacy console offsets must not push the compact HUD below the safe area");
            Vector2 recoveredWide = RoaHudCanvas.ClampBottomPanelPosition(
                new Vector2(1600f, 16f), new Vector2(760f, 253f), 0.875f,
                new Vector2(1920f, 1080f));
            Require(recoveredWide.x < 1600f,
                "dragged combat console must remain horizontally reachable");
            GameObject hierarchyProbe = new GameObject("Hud hierarchy probe");
            try
            {
                RoaHudCanvas hierarchyCanvas = hierarchyProbe.AddComponent<RoaHudCanvas>();
                MethodInfo buildHud = typeof(RoaHudCanvas).GetMethod("Build",
                    BindingFlags.Instance | BindingFlags.NonPublic);
                Require(buildHud != null, "adaptive HUD builder is missing");
                buildHud.Invoke(hierarchyCanvas, null);
                Transform compactConsole = hierarchyProbe.transform.Find(
                    "AdaptiveGameplayHud/SafeArea/CompactWeaponConsole");
                Require(compactConsole != null
                        && ((RectTransform)compactConsole).sizeDelta == new Vector2(560f, 66f)
                        && compactConsole.GetComponent<CanvasGroup>() != null
                        && compactConsole.Find("HpTrack/Fill") != null
                        && compactConsole.Find("Weapon") != null
                        && compactConsole.Find("Ammo") != null,
                    "contextual exploration console is incomplete");
                if (Resources.Load<GameObject>("ApocalypseHud/HUD_Apocalypse_HealthBar_01") != null)
                {
                    Transform readyHealth = compactConsole.Find("ApocalypseHudHealthBar/Slider");
                    Require(readyHealth != null &&
                        readyHealth.GetComponent<UnityEngine.UI.Slider>() != null &&
                        !readyHealth.GetComponent<UnityEngine.UI.Slider>().interactable,
                        "the Synty health bar was not installed as a read-only live HUD element");
                }
                var minimap = (RectTransform)hierarchyProbe.transform.Find("AdaptiveGameplayHud/SafeArea/Minimap");
                Require(minimap != null, "missing gameplay minimap");
                float mobileMapLeft = mobileReference.x + mobileHud.MapPosition.x - minimap.rect.width * mobileHud.MapScale;
                Require(mobileMapLeft > mobileReference.x * .5f && mobileHud.MapPosition.x <= 0f,
                    "the minimap intrudes into the player's central view or leaves the screen");
                Transform map = minimap.Find("Map/Rotor");
                Require(map != null && map.GetComponent<UnityEngine.UI.RawImage>() != null
                    && map.Find("Markers") != null && map.Find("GridV1") == null
                    && map.Find("GridH1") == null && map.Find("StormOverlay") == null,
                    "the live terrain and markers must remain unobscured");
                var data = hierarchyProbe.AddComponent<RoaMinimap>();
                Set(hierarchyCanvas, "_minimap", data);
                minimap.gameObject.SetActive(true);
                typeof(RoaHudCanvas).GetMethod("RefreshMinimap", BindingFlags.Instance | BindingFlags.NonPublic)
                    .Invoke(hierarchyCanvas, null);
                Require(minimap.Find("Map/MapPlaceholder").gameObject.activeSelf && !map.gameObject.activeSelf
                    && !minimap.Find("MinimapZoomIn").GetComponent<UnityEngine.UI.Button>().interactable
                    && !minimap.Find("MinimapZoomOut").GetComponent<UnityEngine.UI.Button>().interactable,
                    "while the map loads it must show a placeholder and disable zoom");
                Transform quickbar = hierarchyProbe.transform.Find(
                    "AdaptiveGameplayHud/SafeArea/Quickbar/ApocalypseHotBar");
                Transform slots = quickbar != null ? quickbar.Find("ActionBar") : null;
                Require(slots != null, "the Apocalypse hotbar is missing");
                for (int i = 0; i < RoaQuickbar.SlotCount; i++)
                {
                    Transform slot = slots.Find("Item_" + i.ToString("00"));
                    UnityEngine.UI.Text number = slot?.Find("LiveSlotLabel_" + i)
                        ?.GetComponent<UnityEngine.UI.Text>();
                    Require(slot != null && slot.GetComponent<UnityEngine.UI.Button>() != null
                        && number != null && number.enabled
                        && number.text == (i + 1).ToString(),
                        "hotbar slot " + i + " has no button or number plate");
                }
                MethodInfo refreshLamps = typeof(RoaHudCanvas).GetMethod(
                    "RefreshApocalypseApLamps", BindingFlags.Instance | BindingFlags.NonPublic);
                Require(refreshLamps != null, "action-point lamps cannot be updated");
                refreshLamps.Invoke(hierarchyCanvas, new object[] { 9, 4.8f });
                Transform lamps = quickbar.Find("ActionPointLamps");
                Require(lamps != null && lamps.childCount == 9,
                    "nine maximum action points must produce nine lamps");
                for (int i = 0; i < 9; i++)
                    Require(lamps.GetChild(i).gameObject.activeSelf
                        && lamps.GetChild(i).Find("Valve_Active").gameObject.activeSelf == (i < 4),
                        "each lamp must reflect one current action point");
                refreshLamps.Invoke(hierarchyCanvas, new object[] { 6, 2f });
                for (int i = 0; i < 9; i++)
                    Require(lamps.GetChild(i).gameObject.activeSelf == (i < 6)
                        && (!lamps.GetChild(i).gameObject.activeSelf ||
                            lamps.GetChild(i).Find("Valve_Active").gameObject.activeSelf == (i < 2)),
                        "lamp count and illumination must follow changed action points");
                refreshLamps.Invoke(hierarchyCanvas, new object[] { 26, 13.4f });
                Require(lamps.childCount == 26,
                    "increased maximum action points must add one lamp per point");
                for (int i = 0; i < 26; i++)
                    Require(lamps.GetChild(i).gameObject.activeSelf
                        && lamps.GetChild(i).Find("Valve_Active").gameObject.activeSelf == (i < 13),
                        "lamps must show the new current action points after expansion");
                Transform compass = hierarchyProbe.transform.Find("AdaptiveGameplayHud/SafeArea/ApocalypseCompass");
                typeof(RoaHudCanvas).GetMethod("RefreshNavigationCompass", BindingFlags.Instance | BindingFlags.NonPublic)
                    .Invoke(hierarchyCanvas, new object[] { false });
                Require(compass != null && compass.Find("Course").GetComponent<UnityEngine.UI.Text>().text == "—"
                    && !compass.Find("HeadingTape").gameObject.activeSelf,
                    "the compass must not show a bearing without a player");
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(hierarchyProbe);
            }
            RoaHudCanvas.ConnectionBannerState interrupted = RoaHudCanvas.DescribeConnection(
                RoaSocketClient.ConnectionPhase.Disconnected, 3, 4.2f, string.Empty, false);
            Require(interrupted.Kind == RoaHudCanvas.ConnectionBannerKind.Interrupted
                    && interrupted.Title.Contains("ПОТЕРЯНА")
                    && interrupted.Detail.Contains("5 с")
                    && interrupted.Detail.Contains("3"),
                "offline banner lost retry countdown or attempt number");
            RoaHudCanvas.ConnectionBannerState connecting = RoaHudCanvas.DescribeConnection(
                RoaSocketClient.ConnectionPhase.Connecting, 2, 0f, string.Empty, false);
            Require(connecting.Kind == RoaHudCanvas.ConnectionBannerKind.Connecting
                    && connecting.Detail.Contains("2"),
                "connecting banner no longer explains the current attempt");
            RoaHudCanvas.ConnectionBannerState synchronizing = RoaHudCanvas.DescribeConnection(
                RoaSocketClient.ConnectionPhase.Joining, 2, 0f, string.Empty, false);
            Require(synchronizing.Kind == RoaHudCanvas.ConnectionBannerKind.Synchronizing,
                "join recovery is not presented as world synchronization");
            RoaHudCanvas.ConnectionBannerState restored = RoaHudCanvas.DescribeConnection(
                RoaSocketClient.ConnectionPhase.Joined, 0, 0f, string.Empty, true);
            Require(restored.Kind == RoaHudCanvas.ConnectionBannerKind.Restored,
                "successful reconnect has no confirmation");
            RoaHudCanvas.ConnectionBannerState healthy = RoaHudCanvas.DescribeConnection(
                RoaSocketClient.ConnectionPhase.Joined, 0, 0f, string.Empty, false);
            Require(healthy.Kind == RoaHudCanvas.ConnectionBannerKind.Hidden,
                "healthy connection leaves a permanent banner on screen");
            CaptureIfRequested();
            CaptureNameplatesIfRequested();
            Debug.Log("[HUD CLEANUP 4.1] готово: исследование/активность/бой/детали, "
                + "компактный бой, скрытая личность, приоритетная панель и чёткий Canvas.");
        }

        public static void CaptureRadiationForReview()
        {
            CaptureIfRequested();
        }

        private static void CaptureIfRequested()
        {
            string path = Environment.GetEnvironmentVariable("ROA_HUD_CAPTURE");
            if (string.IsNullOrWhiteSpace(path)) return;
            bool mobileCapture = string.Equals(Environment.GetEnvironmentVariable(
                "ROA_HUD_CAPTURE_MOBILE"), "1", StringComparison.Ordinal);
            if (mobileCapture) Screen.SetResolution(896, 414, false);
            GameObject host = null;
            GameObject cameraObject = null;
            RenderTexture target = null;
            Texture2D readback = null;
            RenderTexture previous = RenderTexture.active;
            try
            {
                host = new GameObject("HudCanvasCapture");
                RoaHud hud = host.AddComponent<RoaHud>();
                Set(hud, "_selfId", "capture-player");
                Set(hud, "_name", "Странник");
                Set(hud, "_hp", 74);
                Set(hud, "_maxHp", 100);
                Set(hud, "_ap", 7f);
                Set(hud, "_maxAp", 10);
                Set(hud, "_level", 8);
                Set(hud, "_xp", 630);
                Set(hud, "_xpNeeded", 1000);
                bool weaponCapture = string.Equals(Environment.GetEnvironmentVariable(
                    "ROA_HUD_CAPTURE_WEAPON"), "1", StringComparison.Ordinal);
                Set(hud, "_weapon", weaponCapture ? "smg" : "fists");
                if (weaponCapture)
                {
                    Set(hud, "_loaded", 17);
                    Set(hud, "_magSize", 30);
                    Set(hud, "_reserveAmmo", 124);
                }
                Set(hud, "_armorThreshold", 4);
                Set(hud, "_condition", 0.72f);
                Set(hud, "_radiation", 248f);
                Set(hud, "_radiationRate", 2.6f);

                if (string.Equals(Environment.GetEnvironmentVariable(
                        "ROA_HUD_CAPTURE_CONNECTION"), "1", StringComparison.Ordinal))
                {
                    RoaSocketClient socket = host.AddComponent<RoaSocketClient>();
                    hud.Socket = socket;
                    Set(socket, "_reconnectAttempt", 3);
                    Set(socket, "_reconnectScheduled", true);
                    Set(socket, "_reconnectAt", Time.realtimeSinceStartup + 4.2f);
                }

                RoaQuickbar quickbar = host.AddComponent<RoaQuickbar>();
                Set(quickbar, "_worldActive", true);
                FieldInfo slots = typeof(RoaQuickbar).GetField("_slots",
                    BindingFlags.Instance | BindingFlags.NonPublic);
                Require(slots != null, "HUD capture cannot access quick slots");
                string[] assigned = (string[])slots.GetValue(quickbar);
                assigned[0] = "pistol";
                assigned[1] = "medkit";
                assigned[2] = "food";
                RoaMinimap minimap = host.AddComponent<RoaMinimap>();
                minimap.enabled = false;
                RoaMobileControls mobile = null;
                if (mobileCapture)
                {
                    mobile = host.AddComponent<RoaMobileControls>();
                    mobile.enabled = false;
                    mobile.ForceVisible = true;
                }
                RoaHudCanvas canvasOwner = host.AddComponent<RoaHudCanvas>();
                canvasOwner.Configure(hud, quickbar, minimap, null, mobile);
                MethodInfo update = typeof(RoaHudCanvas).GetMethod("Update",
                    BindingFlags.Instance | BindingFlags.NonPublic);
                Require(update != null, "HUD capture cannot invoke presentation update");
                update.Invoke(canvasOwner, null);
                if (string.Equals(Environment.GetEnvironmentVariable(
                        "ROA_HUD_CAPTURE_DETAILED"), "1", StringComparison.Ordinal))
                {
                    Set(canvasOwner, "_focusInitialized", false);
                    MethodInfo focus = typeof(RoaHudCanvas).GetMethod("RefreshHudFocus",
                        BindingFlags.Instance | BindingFlags.NonPublic);
                    Require(focus != null, "HUD capture cannot switch to the detailed console");
                    focus.Invoke(canvasOwner, new object[]
                        { true, false, RoaHudCanvas.HudFocusMode.Detailed });
                }

                Canvas canvas = host.GetComponentInChildren<Canvas>(true);
                Require(canvas != null, "HUD capture canvas was not built");
                cameraObject = new GameObject("HudCaptureCamera");
                Camera camera = cameraObject.AddComponent<Camera>();
                camera.enabled = false;
                camera.clearFlags = CameraClearFlags.SolidColor;
                camera.backgroundColor = new Color(0.16f, 0.13f, 0.085f, 1f);
                camera.nearClipPlane = 0.1f;
                camera.farClipPlane = 100f;
                canvas.renderMode = RenderMode.ScreenSpaceCamera;
                canvas.worldCamera = camera;
                canvas.planeDistance = 1f;
                RectTransform safe = canvas.transform.Find("SafeArea") as RectTransform;
                Require(safe != null, "HUD capture safe area was not built");
                safe.anchorMin = Vector2.zero;
                safe.anchorMax = Vector2.one;
                safe.offsetMin = Vector2.zero;
                safe.offsetMax = Vector2.zero;
                Transform quest = safe.Find("ApocalypseCurrentQuest");
                if (quest != null)
                {
                    quest.gameObject.SetActive(true);
                    var title = quest.Find("Content/HUD_ChapterHeader/Content/Label_Location")
                        ?.GetComponent<TMPro.TextMeshProUGUI>();
                    if (title != null) title.text = "ПУТЬ К ЛАГЕРЮ";
                    var line = quest.Find("Content/Objective_List/Objective_Item_00/Content/Text/Label_Objective")
                        ?.GetComponent<TMPro.TextMeshProUGUI>();
                    if (line != null) line.text = "Найти вход в поселение";
                }

                target = new RenderTexture(mobileCapture ? 896 : 1280,
                    mobileCapture ? 414 : 720, 24, RenderTextureFormat.ARGB32)
                {
                    name = "HudCanvasCapture",
                    antiAliasing = 4
                };
                target.Create();
                camera.targetTexture = target;
                foreach (TMPro.TMP_Text label in host.GetComponentsInChildren<TMPro.TMP_Text>(true))
                    if (label != null && label.enabled) label.ForceMeshUpdate(true, true);
                foreach (UnityEngine.UI.RectMask2D mask in
                    host.GetComponentsInChildren<UnityEngine.UI.RectMask2D>(true))
                    if (mask.name != "Map"
                        && mask.GetComponentsInChildren<TMPro.TMP_Text>(true).Length > 0)
                        mask.enabled = false;
                Canvas.ForceUpdateCanvases();
                update.Invoke(canvasOwner, null);
                Canvas.ForceUpdateCanvases();
                if (weaponCapture)
                {
                    RectTransform weapon = safe.Find("ApocalypseEquippedWeapon")
                        as RectTransform;
                    RectTransform quick = safe.Find("Quickbar") as RectTransform;
                    Require(weapon != null && weapon.gameObject.activeSelf && quick != null,
                        "equipped weapon or quickbar is missing from the HUD");
                    var name = weapon.Find("Label_GunName")?.GetComponent<TMPro.TMP_Text>();
                    var ammo = weapon.Find("Label_AmmoCount")?.GetComponent<TMPro.TMP_Text>();
                    Require(name != null && ammo != null
                        && name.text == RoaWeaponData.Get("smg").Name
                        && ammo.text == "17/124", "equipped weapon text is incorrect");
                    name.ForceMeshUpdate(true, true);
                    ammo.ForceMeshUpdate(true, true);
                    Require(name.textInfo.lineCount == 1 && ammo.textInfo.lineCount == 1,
                        "equipped weapon name or ammo count wrapped onto multiple lines");
                    Transform bulletList = weapon.Find("Ammo List");
                    Require(bulletList != null &&
                        RectTransformUtility.CalculateRelativeRectTransformBounds(
                            weapon, ammo.transform).min.y >=
                        RectTransformUtility.CalculateRelativeRectTransformBounds(
                            weapon, bulletList).max.y,
                        "equipped weapon ammo count overlaps the bullet indicator");
                    Bounds weaponBounds = RectTransformUtility.CalculateRelativeRectTransformBounds(
                        safe, weapon);
                    Bounds quickBounds = RectTransformUtility.CalculateRelativeRectTransformBounds(
                        safe, quick);
                    Require(Mathf.Abs(weaponBounds.min.y - quickBounds.min.y) < 24f,
                        "equipped weapon is not aligned with the quick slots");
                    Require(weaponBounds.max.x <= safe.rect.xMax - 8f
                        && weaponBounds.min.x >= quickBounds.max.x - 80f,
                        "equipped weapon is clipped or overlaps the quick slots");
                }
                Transform captureBar = safe.Find("Quickbar/ApocalypseHotBar");
                if (captureBar != null)
                {
                    for (int i = 0; i < RoaQuickbar.SlotCount; i++)
                    {
                        Transform slot = captureBar.Find("ActionBar/Item_" + i.ToString("00"));
                        UnityEngine.UI.Text number = slot?.Find("LiveSlotLabel_" + i)
                            ?.GetComponent<UnityEngine.UI.Text>();
                        Require(number != null && number.enabled && number.text == (i + 1).ToString()
                            && number.cachedTextGenerator.vertexCount > 0,
                            "hotbar slot number " + (i + 1) + " is not rendered");
                    }
                }
                Debug.Log("[ROA PROBE] Capture layout: canvas "
                    + ((RectTransform)canvas.transform).rect + ", safe " + safe.rect
                    + ", quick " + safe.Find("Quickbar")?.gameObject.activeSelf
                    + ", graphic count " + host.GetComponentsInChildren<UnityEngine.UI.Graphic>(false).Length);
                if (GraphicsSettings.currentRenderPipeline != null)
                {
                    var request = new RenderPipeline.StandardRequest { destination = target };
                    RenderPipeline.SubmitRenderRequest(camera, request);
                }
                else camera.Render();

                RenderTexture.active = target;
                readback = new Texture2D(target.width, target.height, TextureFormat.RGBA32, false);
                readback.ReadPixels(new Rect(0f, 0f, target.width, target.height), 0, 0);
                readback.Apply(false, false);
                File.WriteAllBytes(path, readback.EncodeToPNG());
                Debug.Log("[ROA PROBE] HUD capture: " + path);
            }
            finally
            {
                RenderTexture.active = previous;
                if (readback != null) UnityEngine.Object.DestroyImmediate(readback);
                if (target != null)
                {
                    target.Release();
                    UnityEngine.Object.DestroyImmediate(target);
                }
                if (cameraObject != null) UnityEngine.Object.DestroyImmediate(cameraObject);
                if (host != null) UnityEngine.Object.DestroyImmediate(host);
            }
        }

        [MenuItem("Realm of Ashes/Probe/Actor Nameplates")]
        public static void CaptureActorNameplates()
        {
            string directory = Path.GetFullPath(Path.Combine(Application.dataPath,
                "..", "Temp", "NameplateReview"));
            Directory.CreateDirectory(directory);
            CaptureNameplates(Path.Combine(directory, "desktop.png"), false);
            CaptureNameplates(Path.Combine(directory, "mobile-landscape.png"), true);
        }

        private static void CaptureNameplatesIfRequested()
        {
            string path = Environment.GetEnvironmentVariable("ROA_NAMEPLATE_CAPTURE");
            if (string.IsNullOrWhiteSpace(path)) return;
            bool mobile = string.Equals(Environment.GetEnvironmentVariable(
                "ROA_NAMEPLATE_CAPTURE_MOBILE"), "1", StringComparison.Ordinal);
            CaptureNameplates(path, mobile);
        }

        private static void CaptureNameplates(string path, bool mobile)
        {
            Screen.SetResolution(mobile ? 896 : 1280, mobile ? 414 : 720, false);
            GameObject host = null;
            GameObject cameraObject = null;
            RenderTexture target = null;
            Texture2D readback = null;
            RenderTexture previous = RenderTexture.active;
            try
            {
                host = new GameObject("NameplateCapture");
                RoaActorNameplates owner = host.AddComponent<RoaActorNameplates>();
                owner.enabled = false;
                const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
                typeof(RoaActorNameplates).GetMethod("EnsureCanvas", flags).Invoke(owner, null);
                MethodInfo acquire = typeof(RoaActorNameplates).GetMethod("AcquirePlate", flags);
                Canvas canvas = host.GetComponentInChildren<Canvas>(true);
                Require(acquire != null && canvas != null, "nameplate capture cannot build its canvas");
                for (int i = 0; i < 4; i++)
                {
                    object plate = acquire.Invoke(owner, new object[] { i });
                    Type type = plate.GetType();
                    GameObject root = (GameObject)type.GetField("Root").GetValue(plate);
                    RectTransform rect = (RectTransform)type.GetField("Rect").GetValue(plate);
                    GameObject info = (GameObject)type.GetField("ApocalypseInfo").GetValue(plate);
                    var enemyName = (TMPro.TextMeshProUGUI)type.GetField(
                        "ApocalypseEnemyName").GetValue(plate);
                    var allyName = (TMPro.TextMeshProUGUI)type.GetField(
                        "ApocalypseAllyName").GetValue(plate);
                    var level = (TMPro.TextMeshProUGUI)type.GetField(
                        "ApocalypseLevel").GetValue(plate);
                    var health = (UnityEngine.UI.Slider)type.GetField(
                        "ApocalypseHealth").GetValue(plate);
                    var healthFill = (UnityEngine.UI.Image)type.GetField(
                        "ApocalypseHealthFill").GetValue(plate);
                    Require(info != null && enemyName != null && allyName != null
                        && level != null && health != null && healthFill != null,
                        "the Apocalypse name, tier or health prefab is incomplete");
                    RectTransform nameRow = (RectTransform)(i != 1
                        ? enemyName.transform.parent : allyName.transform.parent);
                    RectTransform bar = (RectTransform)info.transform.Find("Health_Bar");
                    RectTransform healthTrack = (RectTransform)info.transform.Find(
                        "Health_Bar/HUD_HealthBar_Enemy");
                    RectTransform badge = (RectTransform)info.transform.Find(
                        "Health_Bar/HUD_EnemyInfo_Level");
                    Bounds healthBounds = RectTransformUtility.CalculateRelativeRectTransformBounds(
                        (RectTransform)info.transform, healthTrack);
                    Bounds badgeBounds = RectTransformUtility.CalculateRelativeRectTransformBounds(
                        (RectTransform)info.transform, badge);
                    Bounds fillBounds = RectTransformUtility.CalculateRelativeRectTransformBounds(
                        (RectTransform)info.transform, healthFill.rectTransform);
                    Require(nameRow.parent == info.transform
                        && Mathf.Abs(nameRow.rect.width - healthBounds.size.x) < 0.1f
                        && Mathf.Abs(nameRow.anchoredPosition.x - healthBounds.min.x) < 0.1f
                        && nameRow.anchoredPosition.y >= badgeBounds.max.y + 2f
                        && Mathf.Approximately(nameRow.pivot.x, 0f)
                        && Mathf.Approximately(nameRow.rect.height, 34f)
                        && Mathf.Approximately(nameRow.localScale.x, 1f)
                        && enemyName.fontSize == RoaActorNameplates.NameFontSize
                        && allyName.fontSize == RoaActorNameplates.NameFontSize
                        && !enemyName.enableAutoSizing && !allyName.enableAutoSizing
                        && enemyName.overflowMode == TMPro.TextOverflowModes.Masking
                        && allyName.overflowMode == TMPro.TextOverflowModes.Masking
                        && enemyName.textWrappingMode == TMPro.TextWrappingModes.NoWrap
                        && allyName.textWrappingMode == TMPro.TextWrappingModes.NoWrap
                        && enemyName.alignment == TMPro.TextAlignmentOptions.BottomLeft
                        && allyName.alignment == TMPro.TextAlignmentOptions.BottomLeft
                        && level.fontSize == RoaActorNameplates.BadgeFontSize
                        && ((RectTransform)level.transform.parent).rect.size
                            == new Vector2(40f, 40f)
                        && !health.enabled
                        && fillBounds.min.x >= badgeBounds.max.x + 1f
                        && fillBounds.max.x <= healthBounds.max.x + 0.1f,
                        "actor name, badge and health bar layout is inconsistent");
                    root.SetActive(true);
                    rect.sizeDelta = new Vector2(190f, 88f);
                    rect.anchoredPosition = new Vector2(
                        (mobile ? 896f : 1280f) * (i % 2 == 0 ? 0.35f : 0.65f),
                        (mobile ? 414f : 720f) * (i < 2 ? 0.68f : 0.36f));
                    info.SetActive(true);
                    enemyName.gameObject.SetActive(i != 1);
                    enemyName.text = RoaActorNameplates.DisplayActorName(
                        i == 0 ? "Охранник каравана" : i == 2 ? "Гуль" : "Мутант", "Враг");
                    Require(RoaActorNameplates.DisplayActorName("Караванщик", "Игрок", false)
                        == "Караванщик", "existing player names must not use NPC aliases");
                    allyName.transform.parent.gameObject.SetActive(i == 1);
                    allyName.text = RoaActorNameplates.DisplayActorName("игрок", "Игрок");
                    if (i == 0)
                        Require(nameRow.rect.height == 34f && enemyName.text.Length <= 9
                            && !enemyName.text.Contains("…"),
                            "long actor names need a short single-line label");
                    level.text = i == 1
                        ? RoaActorNameplates.BadgeText(new RoaActorNameplates.Entry
                            { IsPlayer = true, Level = 12 })
                        : RoaActorNameplates.BadgeText(new RoaActorNameplates.Entry { Tier = 4 });
                    health.minValue = 0f;
                    health.maxValue = 1f;
                    int sampleHp = i == 0 ? 72 : i == 1 ? 10 : i == 2 ? 1 : 0;
                    healthFill.fillAmount = RoaActorNameplates.HealthFillFraction(sampleHp, 100);
                    Require((sampleHp > 0) == (healthFill.fillAmount > 0f),
                        "a black health bar must mean zero HP");
                    enemyName.ForceMeshUpdate(true, true);
                    allyName.ForceMeshUpdate(true, true);
                    level.ForceMeshUpdate(true, true);
                    Require((i == 1 ? allyName.textInfo.characterCount
                        : enemyName.textInfo.characterCount) > 0,
                        "actor name disappeared from its text mesh");
                }

                cameraObject = new GameObject("NameplateCaptureCamera");
                Camera camera = cameraObject.AddComponent<Camera>();
                camera.enabled = false;
                camera.clearFlags = CameraClearFlags.SolidColor;
                camera.backgroundColor = new Color(0.96f, 0.76f, 0.54f, 1f);
                canvas.renderMode = RenderMode.ScreenSpaceCamera;
                canvas.worldCamera = camera;
                canvas.planeDistance = 1f;
                target = new RenderTexture(mobile ? 896 : 1280,
                    mobile ? 414 : 720, 24, RenderTextureFormat.ARGB32) { antiAliasing = 4 };
                target.Create();
                camera.targetTexture = target;
                Canvas.ForceUpdateCanvases();
                if (GraphicsSettings.currentRenderPipeline != null)
                {
                    var request = new RenderPipeline.StandardRequest { destination = target };
                    RenderPipeline.SubmitRenderRequest(camera, request);
                }
                else camera.Render();
                RenderTexture.active = target;
                readback = new Texture2D(target.width, target.height, TextureFormat.RGBA32, false);
                readback.ReadPixels(new Rect(0f, 0f, target.width, target.height), 0, 0);
                readback.Apply(false, false);
                File.WriteAllBytes(path, readback.EncodeToPNG());
                Debug.Log("[ROA PROBE] Nameplate capture: " + path);
            }
            finally
            {
                RenderTexture.active = previous;
                if (readback != null) UnityEngine.Object.DestroyImmediate(readback);
                if (target != null) { target.Release(); UnityEngine.Object.DestroyImmediate(target); }
                if (cameraObject != null) UnityEngine.Object.DestroyImmediate(cameraObject);
                if (host != null) UnityEngine.Object.DestroyImmediate(host);
            }
        }

        private static void Set<T>(object target, string fieldName, T value)
        {
            FieldInfo field = target.GetType().GetField(fieldName,
                BindingFlags.Instance | BindingFlags.NonPublic);
            Require(field != null, "HUD capture field missing: " + fieldName);
            field.SetValue(target, value);
        }

        private static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }
}
#endif
