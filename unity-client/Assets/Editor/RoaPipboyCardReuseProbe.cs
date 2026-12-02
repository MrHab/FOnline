#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using RealmOfAshes.Net;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    public static class RoaPipboyCardReuseProbe
    {
        private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        private static readonly MethodInfo Refresh = typeof(RoaPipboyCanvas).GetMethod("Refresh", Private);

        [MenuItem("Realm of Ashes/Checks/Inventory card reuse")]
        public static void Run()
        {
            try { Verify(); if (Application.isBatchMode) EditorApplication.Exit(0); }
            catch (Exception error) { UnityEngine.Debug.LogException(error); if (Application.isBatchMode) EditorApplication.Exit(1); else throw; }
        }

        public static void Verify()
        {
            Need(!EditorApplication.isPlayingOrWillChangePlaymode, "Inventory reuse probe requires Edit mode.");
            Scene scene = EditorSceneManager.NewPreviewScene();
            GameObject host = null;
            RoaItemPopups previousPopup = RoaItemPopups.Instance;
            var catalog = (Dictionary<string, RoaItemData.Definition>)typeof(RoaItemData)
                .GetField("ById", BindingFlags.Static | BindingFlags.NonPublic).GetValue(null);
            var previousCatalog = new Dictionary<string, RoaItemData.Definition>(catalog);
            int previousCatalogVersion = RoaItemData.CatalogVersion;
            try
            {
                // A fresh Editor has emergency labels/weights only. Normal game
                // entry applies this authored catalog before exposing inventory.
                string catalogPath = Path.GetFullPath(Path.Combine(Application.dataPath, "../../data/kromka/items.json"));
                Need(RoaItemData.ApplyCatalog(JObject.Parse(File.ReadAllText(catalogPath)), out string catalogError), catalogError);
                Need(RoaInventory.IsGear("pistol") && !RoaInventory.IsGear("medkit"), "Authored fixture catalog lost gear/consumable semantics.");
                host = new GameObject("InventoryCardReuseProbe");
                SceneManager.MoveGameObjectToScene(host, scene);
                var socket = host.AddComponent<RoaSocketClient>(); socket.enabled = false;
                var inventory = host.AddComponent<RoaInventory>(); inventory.enabled = false; inventory.Socket = socket;
                var pipboy = host.AddComponent<RoaPipboy>(); pipboy.enabled = false; pipboy.Socket = socket;
                var quickbar = host.AddComponent<RoaQuickbar>(); quickbar.enabled = false;
                Set(quickbar, "_inventory", inventory);
                // Exercise local quick-slot buttons without starting persistence/auth coroutines.
                Set(quickbar, "_loadPending", true);
                var canvas = host.AddComponent<RoaPipboyCanvas>(); canvas.enabled = false;
                canvas.Socket = socket; canvas.Inventory = inventory; canvas.Pipboy = pipboy; canvas.Quickbar = quickbar;
                JObject self = Self();
                Apply(socket, inventory, pipboy, self);
                Invoke(canvas, "EnsureBuilt");
                ((GameObject)Get(canvas, "_root")).SetActive(true);
                Invoke(canvas, "ApplyPage");
                Refresh.Invoke(canvas, null);

                RectTransform grid = (RectTransform)Get(canvas, "_itemsGrid");
                var original = Cards(canvas).ToDictionary(card => card.name, StringComparer.Ordinal);
                Transform[] hierarchy = grid.GetComponentsInChildren<Transform>(true);
                var expectedKeys = new HashSet<string>(new[] { "Item:eq:weapon", "Item:eq:helmet", "Item:bag:pistol:0", "Item:bag:pistol:1", "Item:bag:medkit:0", "Item:bag:ore:0" }, StringComparer.Ordinal);
                Need(original.Count == 6 && expectedKeys.SetEquals(original.Keys), "Fixture lost equipped items, two distinct bag weapons or stacked supplies. Actual cards (" + original.Count + "): " + string.Join(", ", original.Keys.OrderBy(key => key, StringComparer.Ordinal)));
                long? allocationStart = AllocatedBytes();
                var timer = Stopwatch.StartNew();
                for (int tick = 0; tick < 200; tick++) Refresh.Invoke(canvas, null);
                timer.Stop();
                long? allocationEnd = AllocatedBytes();
                long? allocated = allocationStart.HasValue && allocationEnd.HasValue
                    ? allocationEnd.Value - allocationStart.Value : (long?)null;
                Need(hierarchy.SequenceEqual(grid.GetComponentsInChildren<Transform>(true)), "Unchanged polling replaced or added card descendants.");
                foreach (GameObject card in Cards(canvas)) Need(original[card.name] == card, "Unchanged polling replaced an item card.");
                JObject responsive = CheckResponsive(canvas, host, original);

                GameObject bag = Card(canvas, "bag:pistol:0"), medkit = Card(canvas, "bag:medkit:0");
                bag.GetComponent<Button>().onClick.Invoke(); Refresh.Invoke(canvas, null);
                Need((string)Get(canvas, "_selectedRuntimeId") == "ui_pistol_1_2", "Card click selected another weapon instance.");
                Need(bag.GetComponent<Image>().color == RoaUiPalette.TileSelected, "Selection did not update the reused background.");
                Need(((Button)Get(canvas, "_dropButton")).gameObject.activeSelf, "Bag selection lost its drop action.");

                self["inventory"][1]["qty"] = 7;
                self["weaponInventoryRuntime"][0]["condition"] = 18f;
                self["itemConditions"]["pistol"] = 42f;
                Apply(socket, inventory, pipboy, self); Refresh.Invoke(canvas, null);
                Need(Card(canvas, "bag:pistol:0") == bag && Card(canvas, "bag:medkit:0") == medkit, "Count or durability update rebuilt an existing card.");
                Need(TextAt(bag, "Condition") == "18%", "Bag weapon shows equipped durability.");
                Need(TextAt(Card(canvas, "eq:weapon"), "Condition") == "42%", "Equipped durability did not update.");
                Need(Mathf.Abs(bag.transform.Find("ConditionBar").GetComponent<RectTransform>().anchorMax.x - .18f) < .00001f, "Durability bar stayed stale.");
                Need(TextAt(medkit, "Corner") == "×7", "Stack count stayed stale.");
                float medkitWeight = RoaItemData.Weight("medkit") * 7;
                string expectedWeight = medkitWeight >= 1f ? medkitWeight.ToString("0.#") + " кг" : Mathf.RoundToInt(medkitWeight * 1000f) + " г";
                Need(TextAt(medkit, "Weight") == expectedWeight, "Stack weight stayed stale.");

                string[] slots = (string[])Get(quickbar, "_slots"); slots[2] = "pistol";
                Refresh.Invoke(canvas, null);
                GameObject equipped = Card(canvas, "eq:weapon");
                Need(equipped.transform.Find("Quick").gameObject.activeSelf && TextAt(equipped, "Quick/Label") == "3", "New quick-slot badge did not appear.");
                Need(!bag.transform.Find("Quick").gameObject.activeSelf, "One weapon kind received multiple quick-slot badges.");
                slots[2] = null; Refresh.Invoke(canvas, null);
                Need(!equipped.transform.Find("Quick").gameObject.activeSelf && Card(canvas, "eq:weapon") == equipped, "Clearing quick access replaced or retained its badge.");

                var categories = (Dictionary<string, Button>)Get(canvas, "_categoryButtons");
                categories["aid"].onClick.Invoke(); Refresh.Invoke(canvas, null);
                Need(Cards(canvas).Count == 1 && Cards(canvas)[0] == medkit && !bag.activeSelf, "Category filtering left unrelated cards visible.");
                categories["all"].onClick.Invoke(); Refresh.Invoke(canvas, null);
                Need(Card(canvas, "bag:pistol:0") == bag && Card(canvas, "bag:medkit:0") == medkit, "Changing filters discarded reusable cards.");
                Set(canvas, "_sortMode", "weight"); Refresh.Invoke(canvas, null);
                foreach (GameObject card in Cards(canvas)) Need(original[card.name] == card, "Sorting rebuilt cards.");
                Need(Cards(canvas).Select(card => card.transform.GetSiblingIndex()).SequenceEqual(Enumerable.Range(0, Cards(canvas).Count)), "Sorted visible cards do not follow grid order.");

                GameObject helmet = Card(canvas, "eq:helmet");
                self["equipmentRuntime"]["helmet"] = "tacticalHelmet";
                Apply(socket, inventory, pipboy, self); Refresh.Invoke(canvas, null);
                Need(helmet == null && TextAt(Card(canvas, "eq:helmet"), "Name") == RoaItemData.Name("tacticalHelmet"), "Equipment slot reused the previous item's art or name.");
                Need(Card(canvas, "bag:pistol:0") == bag && Card(canvas, "bag:medkit:0") == medkit, "Changing one equipped item rebuilt unrelated cards.");

                // A completed transaction can change the instance occupying bag index 0.
                // The existing Button and context relay must read the new runtime id.
                self["weaponInventoryRuntime"][0]["id"] = "ui_pistol_1_9";
                self["weaponInventoryRuntime"][0]["condition"] = 63f;
                Apply(socket, inventory, pipboy, self); Refresh.Invoke(canvas, null);
                bag.GetComponent<Button>().onClick.Invoke();
                Need(Card(canvas, "bag:pistol:0") == bag && (string)Get(canvas, "_selectedRuntimeId") == "ui_pistol_1_9", "Reused click handler retained a pre-transaction runtime id.");
                Refresh.Invoke(canvas, null);

                var popup = host.AddComponent<RoaItemPopups>(); popup.enabled = false;
                typeof(RoaItemPopups).GetProperty("Instance").SetValue(null, popup);
                var pointer = new PointerEventData(null);
                Need(ExecuteEvents.Execute(bag, pointer, ExecuteEvents.pointerEnterHandler), "Reusable card lost hover handling.");
                Need(((Text)Get(popup, "_tipStat")).text.Contains("63%"), "Tooltip retained old instance durability.");
                self["weaponInventoryRuntime"][0]["condition"] = 22f;
                Apply(socket, inventory, pipboy, self); Refresh.Invoke(canvas, null);
                Need(((Text)Get(popup, "_tipStat")).text.Contains("22%"), "An already hovered card kept stale durability.");
                Need(!bag.GetComponents<MonoBehaviour>().Any(component => component is IScrollHandler || component is IDragHandler || component is IBeginDragHandler), "Card relays intercept ScrollRect scrolling or dragging.");

                categories["aid"].onClick.Invoke(); Refresh.Invoke(canvas, null);
                Need(!((RectTransform)Get(popup, "_tip")).gameObject.activeSelf, "Filtering a hovered card left its tooltip visible.");
                categories["all"].onClick.Invoke(); Refresh.Invoke(canvas, null);
                ExecuteEvents.Execute(bag, pointer, ExecuteEvents.pointerEnterHandler);
                // A new hover can arrive before the preceding card's exit event.
                // Hiding the old card must preserve the new card's tooltip.
                ExecuteEvents.Execute(medkit, pointer, ExecuteEvents.pointerEnterHandler);
                categories["aid"].onClick.Invoke(); Refresh.Invoke(canvas, null);
                Need(((RectTransform)Get(popup, "_tip")).gameObject.activeSelf && (GameObject)Get(popup, "_hoverSource") == medkit,
                    "Hiding another card closed the current tooltip owner.");
                categories["all"].onClick.Invoke(); Refresh.Invoke(canvas, null);
                ExecuteEvents.Execute(medkit, pointer, ExecuteEvents.pointerExitHandler);
                GameObject replacedHelmet = Card(canvas, "eq:helmet");
                ExecuteEvents.Execute(replacedHelmet, pointer, ExecuteEvents.pointerEnterHandler);
                self["equipmentRuntime"]["helmet"] = "helmet";
                Apply(socket, inventory, pipboy, self); Refresh.Invoke(canvas, null);
                Need(replacedHelmet == null && !((RectTransform)Get(popup, "_tip")).gameObject.activeSelf,
                    "Replacing a hovered equipment item left its tooltip visible.");
                ExecuteEvents.Execute(bag, pointer, ExecuteEvents.pointerEnterHandler);
                pointer.button = PointerEventData.InputButton.Right;
                Need(ExecuteEvents.Execute(bag, pointer, ExecuteEvents.pointerClickHandler), "Reusable card lost its context menu.");
                Need(popup.MenuOpen && (string)Get(canvas, "_selectedRuntimeId") == "ui_pistol_1_9", "Context menu retained a stale instance selection.");
                var contextRelay = bag.GetComponents<MonoBehaviour>().Single(component => component.GetType().GetField("OnRightClick") != null);
                var rightClick = (Action)contextRelay.GetType().GetField("OnRightClick").GetValue(contextRelay);
                Need(rightClick.GetInvocationList().Length == 1, "Polling accumulated duplicate context handlers.");

                Card(canvas, "bag:pistol:1").GetComponent<Button>().onClick.Invoke(); Refresh.Invoke(canvas, null);
                self["equipmentRuntime"]["weapon"] = "fists";
                self["inventory"][0]["qty"] = 1;
                ((JArray)self["weaponInventoryRuntime"]).RemoveAt(1);
                Apply(socket, inventory, pipboy, self); Refresh.Invoke(canvas, null);
                Need(equipped == null && !Cards(canvas).Any(card => card.name == "Item:eq:weapon"), "Removed equipment left a stale card.");
                Need(Cards(canvas).Count == 4 && Card(canvas, "bag:pistol:0") == bag, "Removing a weapon instance replaced surviving inventory cards.");
                Need((string)Get(canvas, "_selectedRuntimeId") == "ui_pistol_1_9", "Removing the selected copy did not select its surviving sibling.");

                canvas.Close();
                Need(!canvas.IsOpen && !popup.MenuOpen && !((RectTransform)Get(popup, "_tip")).gameObject.activeSelf, "Closing inventory left a popup visible.");
                ((GameObject)Get(canvas, "_root")).SetActive(true); Refresh.Invoke(canvas, null);
                Need(Card(canvas, "bag:pistol:0") == bag && Card(canvas, "bag:medkit:0") == medkit, "Reopening the inventory rebuilt surviving cards.");
                ExecuteEvents.Execute(bag, pointer, ExecuteEvents.pointerEnterHandler);
                self["inventory"][0]["qty"] = 0;
                ((JArray)self["weaponInventoryRuntime"]).Clear();
                Apply(socket, inventory, pipboy, self); Refresh.Invoke(canvas, null);
                Need(bag == null && string.IsNullOrEmpty(canvas.SelectedItemId), "Removing the last selected copy retained a stale selection or card.");
                Need(!((RectTransform)Get(popup, "_tip")).gameObject.activeSelf, "Removing a hovered card left its tooltip visible.");
                Need(!((Button)Get(canvas, "_dropButton")).gameObject.activeSelf && Card(canvas, "bag:medkit:0") == medkit, "Removal left a stale action or rebuilt another item.");

                string output = Environment.GetEnvironmentVariable("ROA_INVENTORY_REUSE_PROBE_OUT");
                if (string.IsNullOrEmpty(output)) output = Path.GetFullPath("Logs/pipboy-card-reuse-probe.json");
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output)));
                File.WriteAllText(output, new JObject {
                    ["status"] = "PASS", ["unchangedRefreshes"] = 200, ["originalCards"] = original.Count,
                    ["fixtureCatalogVersion"] = RoaItemData.CatalogVersion,
                    ["preservedCardHierarchy"] = true, ["countAndWeightUpdate"] = true, ["distinctBagAndEquippedDurability"] = true,
                    ["quickAssignmentAndClear"] = true, ["filtersAndSortingReuseCards"] = true, ["currentRuntimeClickAndMenu"] = true,
                    ["hoverUpdatesInPlace"] = true, ["scrollAndDragPropagation"] = true, ["removedRowsReleased"] = true,
                    ["filterAndReplacementCloseOwnedTooltip"] = true, ["otherCardTooltipOwnerPreserved"] = true,
                    ["closeAndReopenReuseCards"] = true, ["meanRefreshMs"] = timer.Elapsed.TotalMilliseconds / 200,
                    ["responsiveLayout"] = responsive,
                    ["allocationCounterAvailable"] = allocated.HasValue,
                    ["managedBytesPerRefreshIncludingReflectionAndOtherPanels"] = allocated.HasValue
                        ? new JValue(allocated.Value / 200d) : JValue.CreateNull(),
                    ["scope"] = "Real canvas components in isolated Editor preview scene, authoritative fixture updates; no network/account access. Runtime desktop/mobile acceptance remains separate."
                }.ToString());
                UnityEngine.Debug.Log("[PIPBOY CARD REUSE] PASS: stable hierarchy, count, durability, quick access, filters/sort, current runtime callbacks, hover, removal and reopening.");
            }
            finally
            {
                if (host != null) Object.DestroyImmediate(host);
                typeof(RoaItemPopups).GetProperty("Instance").SetValue(null, previousPopup);
                catalog.Clear();
                foreach (var entry in previousCatalog) catalog.Add(entry.Key, entry.Value);
                typeof(RoaItemData).GetProperty("CatalogVersion").SetValue(null, previousCatalogVersion);
                EditorSceneManager.ClosePreviewScene(scene);
            }
        }

        private static JObject CheckResponsive(RoaPipboyCanvas terminal, GameObject host, Dictionary<string, GameObject> original)
        {
            Canvas canvas = (Canvas)Get(terminal, "_canvas");
            CanvasScaler scaler = canvas.GetComponent<CanvasScaler>();
            RenderMode mode = canvas.renderMode;
            Camera previousCamera = canvas.worldCamera;
            float previousDistance = canvas.planeDistance;
            Vector2 reference = scaler.referenceResolution;
            PropertyInfo ratioOverride = typeof(RoaUiViewport).GetProperty("DiagnosticPixelRatio", BindingFlags.Static | BindingFlags.NonPublic);
            object previousRatioOverride = ratioOverride.GetValue(null);
            float pixelsPerCssPixel = 1f;
            var cameraObject = new GameObject("InventoryResponsiveProbeCamera");
            SceneManager.MoveGameObjectToScene(cameraObject, host.scene);
            Camera camera = cameraObject.AddComponent<Camera>(); camera.enabled = false; camera.scene = host.scene; camera.orthographic = true;
            RenderTexture target = null;
            var rows = new JArray();
            var views = (List<Button>)Get(terminal, "_compactViewButtons");
            var frame = (RectTransform)Get(terminal, "_frameRect");
            var equipmentViewport = (RectTransform)Get(terminal, "_compactEquipmentViewport");
            var grid = (RectTransform)Get(terminal, "_itemsGrid");
            var raycaster = canvas.GetComponent<GraphicRaycaster>();
            canvas.renderMode = RenderMode.ScreenSpaceCamera; canvas.worldCamera = camera; canvas.planeDistance = 1;
            Rect Bounds(RectTransform rect)
            {
                var corners = new Vector3[4]; rect.GetWorldCorners(corners);
                Vector2 min = RectTransformUtility.WorldToScreenPoint(camera, corners[0]);
                Vector2 max = min;
                for (int i = 1; i < corners.Length; i++)
                {
                    Vector2 point = RectTransformUtility.WorldToScreenPoint(camera, corners[i]);
                    min = Vector2.Min(min, point); max = Vector2.Max(max, point);
                }
                return Rect.MinMaxRect(min.x, min.y, max.x, max.y);
            }
            bool Inside(Rect outer, Rect inner) => inner.xMin >= outer.xMin - .6f && inner.yMin >= outer.yMin - .6f
                && inner.xMax <= outer.xMax + .6f && inner.yMax <= outer.yMax + .6f;
            void RenderLayout()
            {
                Canvas.ForceUpdateCanvases();
                // Edit mode does not assign Graphic.depth until a real render.
                // The camera is restricted to this owned preview scene.
                if (GraphicsSettings.currentRenderPipeline != null)
                    RenderPipeline.SubmitRenderRequest(camera, new RenderPipeline.StandardRequest { destination = target });
                else camera.Render();
            }
            void Reachable(Button button)
            {
                Rect rect = Bounds((RectTransform)button.transform);
                Need(rect.height >= 39.9f * pixelsPerCssPixel && Inside(Bounds(frame), rect), "Compact control is too small or outside the frame: " + button.name);
                var pointer = new PointerEventData(null) { position = rect.center };
                var hits = new List<RaycastResult>(); raycaster.Raycast(pointer, hits);
                Need(hits.Count > 0 && ExecuteEvents.GetEventHandler<IPointerClickHandler>(hits[0].gameObject) == button.gameObject,
                    "Compact control is clipped or covered at its center: " + button.name);
            }
            void Layout(int width, int height, bool mobile, float ratio = 1f)
            {
                pixelsPerCssPixel = ratio;
                ratioOverride.SetValue(null, (float?)ratio);
                camera.targetTexture = null;
                if (target != null) { target.Release(); Object.DestroyImmediate(target); }
                target = new RenderTexture(width, height, 24); target.Create(); camera.targetTexture = target; camera.ResetAspect(); camera.ResetProjectionMatrix();
                RoaUiScale.Apply(scaler, mobile);
                typeof(CanvasScaler).GetMethod("Handle", Private).Invoke(scaler, null);
                Canvas.ForceUpdateCanvases(); Invoke(terminal, "FitFrameToViewport");
                Refresh.Invoke(terminal, null); RenderLayout();
                foreach (GameObject card in Cards(terminal)) Need(original[card.name] == card, "Viewport resize rebuilt a persistent inventory card.");
            }
            try
            {
                Layout(1440, 810, false);
                Need((bool?)Get(terminal, "_compactLayout") == false, "Desktop entered compact mode.");
                foreach (var size in new[] { (width: 844, height: 390, ratio: 1f), (width: 390, height: 844, ratio: 1f), (width: 1688, height: 780, ratio: 2f) })
                {
                    Layout(size.width, size.height, true, size.ratio);
                    Need((bool?)Get(terminal, "_compactLayout") == true, "Actual mobile pixel viewport did not enter compact mode.");
                    Rect frameBounds = Bounds(frame);
                    Need(frameBounds.width >= size.width - 13 * size.ratio && frameBounds.height >= size.height - 13 * size.ratio
                        && Inside(new Rect(0, 0, size.width, size.height), frameBounds), "Compact frame still shrinks the desktop design instead of filling the viewport.");
                    views[0].onClick.Invoke(); Refresh.Invoke(terminal, null); RenderLayout();
                    foreach (Button view in views) Reachable(view);
                    Reachable(frame.Find("Screen/TitleRow/Close").GetComponent<Button>());
                    GameObject first = Cards(terminal)[0];
                    Rect scrollBounds = Bounds((RectTransform)grid.parent), cardBounds = Bounds((RectTransform)first.transform);
                    Need(scrollBounds.height >= 115.9f * size.ratio && cardBounds.height >= 111.9f * size.ratio && Inside(scrollBounds, cardBounds), "Compact bag lacks one complete readable card row.");
                    float cardScale = cardBounds.width / ((RectTransform)first.transform).rect.width / size.ratio;
                    Need(first.transform.Find("Name").GetComponent<Text>().fontSize * cardScale >= 13.9f
                        && first.transform.Find("Meta").GetComponent<Text>().fontSize * cardScale >= 11.9f,
                        "Compact card text remains below rendered 14/12 pixels.");
                    Card(terminal, "bag:pistol:0").GetComponent<Button>().onClick.Invoke(); Refresh.Invoke(terminal, null); RenderLayout();
                    foreach (string field in new[] { "_equipButton", "_useButton", "_dropButton", "_modifyButton" })
                    {
                        var button = (Button)Get(terminal, field);
                        if (!button.gameObject.activeSelf) continue;
                        Reachable(button);
                        Text caption = button.GetComponentInChildren<Text>();
                        Need(caption.preferredWidth <= caption.rectTransform.rect.width + .5f,
                            "Compact action caption must fit without breaking inside a word: " + caption.text);
                    }
                    Card(terminal, "bag:medkit:0").GetComponent<Button>().onClick.Invoke(); Refresh.Invoke(terminal, null); RenderLayout();
                    var visibleActions = ((Button[])Get(terminal, "_itemActionButtons")).Where(b => b.gameObject.activeSelf).ToArray();
                    Need(visibleActions.Length == 3, "Consumable fixture did not expose the three mobile actions.");
                    foreach (Button action in visibleActions)
                    {
                        Reachable(action);
                        Text caption = action.GetComponentInChildren<Text>();
                        Need(caption.preferredWidth <= caption.rectTransform.rect.width + .5f,
                            "Three-action mobile row kept an empty modification column: " + caption.text);
                    }
                    Card(terminal, "bag:pistol:0").GetComponent<Button>().onClick.Invoke(); Refresh.Invoke(terminal, null); RenderLayout();
                    foreach (string field in new[] { "_pageTabsViewport", "_categoryViewport" })
                    {
                        var rail = (RectTransform)Get(terminal, field);
                        ScrollRect scroll = rail.GetComponent<ScrollRect>();
                        LayoutRebuilder.ForceRebuildLayoutImmediate(scroll.content);
                        scroll.horizontalNormalizedPosition = 1; RenderLayout();
                        Button last = scroll.content.GetComponentsInChildren<Button>().Last();
                        Need(Inside(Bounds(rail), Bounds((RectTransform)last.transform)), "Horizontal navigation cannot expose its last entry: " + field);
                        Reachable(last);
                        scroll.horizontalNormalizedPosition = 0;
                    }
                    // Clicking a non-interactive descendant must not bubble to the outside-close backdrop.
                    var blankPointer = new PointerEventData(null) { position = Bounds(((Text)Get(terminal, "_selectedTitle")).rectTransform).center };
                    var blankHits = new List<RaycastResult>(); raycaster.Raycast(blankPointer, blankHits);
                    Need(blankHits.Count > 0, "Inventory blank area has no raycast surface.");
                    ExecuteEvents.ExecuteHierarchy(blankHits[0].gameObject, blankPointer, ExecuteEvents.pointerClickHandler);
                    Need(terminal.IsOpen, "Inside inventory click closed the terminal through its backdrop.");
                    views[1].onClick.Invoke(); Canvas.ForceUpdateCanvases();
                    Need(equipmentViewport.gameObject.activeInHierarchy && !((RectTransform)Get(terminal, "_bagPanel")).gameObject.activeSelf,
                        "Equipment subview is absent or still competes with bag columns.");
                    ScrollRect equipmentScroll = equipmentViewport.GetComponent<ScrollRect>();
                    var equipment = (RectTransform)Get(terminal, "_equipPanel");
                    equipmentScroll.verticalNormalizedPosition = 1; equipmentScroll.horizontalNormalizedPosition = 0;
                    Canvas.ForceUpdateCanvases();
                    Button weapon = equipment.Find("Lattice/Slot:weapon").GetComponent<Button>();
                    Need(Inside(Bounds(equipmentViewport), Bounds((RectTransform)weapon.transform)), "Equipment top slot is unreachable.");
                    Need(ExecuteEvents.GetEventHandler<IDragHandler>(weapon.gameObject) == equipmentViewport.gameObject,
                        "Equipment hover intercepts a drag before its ScrollRect.");
                    equipmentScroll.verticalNormalizedPosition = 0; Canvas.ForceUpdateCanvases();
                    Need(Inside(Bounds(equipmentViewport), Bounds((RectTransform)equipment.Find("Lattice/Slot:detector"))), "Equipment bottom slots cannot scroll into view.");
                    equipmentScroll.verticalNormalizedPosition = 1; equipmentScroll.horizontalNormalizedPosition = 1; RenderLayout();
                    Reachable(equipment.Find("StatsTabEffects").GetComponent<Button>());
                    views[2].onClick.Invoke(); Refresh.Invoke(terminal, null); RenderLayout();
                    Need(((RectTransform)Get(terminal, "_compactQuickPanel")).gameObject.activeInHierarchy, "Explicit quick-slot subview is inaccessible.");
                    var quickSlots = (List<(Button button, Text label)>)Get(terminal, "_quickSlots");
                    foreach (var slot in quickSlots) Reachable(slot.button);
                    quickSlots[0].button.onClick.Invoke(); Refresh.Invoke(terminal, null);
                    Need(terminal.Quickbar.Slots[0] == "pistol", "Mobile quick-slot button did not assign the selected item.");
                    Set(terminal, "_selectedItemId", string.Empty); Set(terminal, "_selectedTileKey", string.Empty);
                    quickSlots[0].button.onClick.Invoke(); Refresh.Invoke(terminal, null);
                    Need(string.IsNullOrEmpty(terminal.Quickbar.Slots[0]), "Mobile quick-slot button could not clear its assignment.");
                    views[0].onClick.Invoke(); Canvas.ForceUpdateCanvases();
                    Need(grid.gameObject.activeInHierarchy, "Bag cannot be restored from mobile subviews.");
                    rows.Add(new JObject { ["width"] = size.width, ["height"] = size.height, ["pixelsPerCssPixel"] = size.ratio,
                        ["cssViewport"] = new JArray(size.width / size.ratio, size.height / size.ratio),
                        ["framePixels"] = new JArray(frameBounds.width, frameBounds.height),
                        ["frameCssPixels"] = new JArray(frameBounds.width / size.ratio, frameBounds.height / size.ratio),
                        ["oneFullCardRow"] = true, ["cardNamePixels"] = first.transform.Find("Name").GetComponent<Text>().fontSize * cardScale,
                        ["touchControlsAndRaycastCenters"] = true, ["lastNavigationEntriesAccessible"] = true,
                        ["visibleActionColumnsAndUnbrokenCaptions"] = true,
                        ["equipmentScrollTopAndBottom"] = true, ["allSixQuickSlotsAccessible"] = true, ["insideClickDoesNotClose"] = true });
                }
                Layout(1440, 810, false);
                var bag = (RectTransform)Get(terminal, "_bagPanel");
                Need(frame.sizeDelta == new Vector2(RoaPipboyCanvas.FrameWidth, RoaPipboyCanvas.FrameHeight)
                    && bag.offsetMin == new Vector2(546, 30) && bag.offsetMax == new Vector2(1112, 586), "Returning to desktop did not restore original panel geometry.");
                Need(((RectTransform)Get(terminal, "_equipPanel")).gameObject.activeInHierarchy
                    && ((RectTransform)Get(terminal, "_quickRow")).parent == bag
                    && Cards(terminal)[0].transform.Find("Name").GetComponent<Text>().fontSize == 10,
                    "Returning to desktop lost equipment/quick slots or retained compact card typography.");
                return new JObject { ["status"] = "PASS", ["persistentCardsAcrossResize"] = true,
                    ["desktopRestored"] = true, ["viewports"] = rows,
                    ["scope"] = "Actual camera pixel viewports, CanvasScaler and uGUI layout/raycast behavior; visual PNG and touch-device acceptance remain separate." };
            }
            finally
            {
                ratioOverride.SetValue(null, previousRatioOverride);
                canvas.renderMode = mode; canvas.worldCamera = previousCamera; canvas.planeDistance = previousDistance;
                scaler.referenceResolution = reference;
                camera.targetTexture = null;
                if (target != null) { target.Release(); Object.DestroyImmediate(target); }
                Object.DestroyImmediate(cameraObject);
                Canvas.ForceUpdateCanvases(); Invoke(terminal, "FitFrameToViewport");
            }
        }

        private static long? AllocatedBytes()
        {
            try { long value = GC.GetAllocatedBytesForCurrentThread(); return value > 0 ? value : (long?)null; }
            catch (NotSupportedException) { return null; }
            catch (NotImplementedException) { return null; }
        }

        private static JObject Self() => new JObject {
            ["name"] = "Проверка инвентаря", ["level"] = 4, ["special"] = new JObject { ["str"] = 6 },
            ["account"] = new JObject { ["marks"] = 50 }, ["equipmentRevision"] = 1,
            ["equipmentRuntime"] = new JObject { ["weapon"] = "ui_pistol_1_1", ["helmet"] = "helmet" },
            ["inventory"] = new JArray(new JObject { ["id"] = "pistol", ["qty"] = 2 }, new JObject { ["id"] = "medkit", ["qty"] = 3 }, new JObject { ["id"] = "ore", ["qty"] = 12 }),
            ["weaponInventoryRuntime"] = new JArray(new JObject { ["id"] = "ui_pistol_1_2", ["baseId"] = "pistol", ["qty"] = 1, ["condition"] = 91f }, new JObject { ["id"] = "ui_pistol_1_3", ["baseId"] = "pistol", ["qty"] = 1, ["condition"] = 55f }),
            ["itemConditions"] = new JObject { ["pistol"] = 88f, ["helmet"] = 74f }
        };

        private static void Apply(RoaSocketClient socket, RoaInventory inventory, RoaPipboy pipboy, JObject self)
        {
            typeof(RoaSocketClient).GetProperty("Session").SetValue(socket, new JoinAck { Self = (JObject)self.DeepClone(), LocationId = "probe" });
            Invoke(inventory, "ApplySelf", self); Invoke(pipboy, "ApplySelf", self);
        }
        private static List<GameObject> Cards(RoaPipboyCanvas canvas) => (List<GameObject>)Get(canvas, "_itemCards");
        private static GameObject Card(RoaPipboyCanvas canvas, string key) => Cards(canvas).Single(card => card.name == "Item:" + key);
        private static string TextAt(GameObject card, string path) => card.transform.Find(path).GetComponent<Text>().text;
        private static object Get(object value, string field) => value.GetType().GetField(field, Private).GetValue(value);
        private static void Set(object value, string field, object data) => value.GetType().GetField(field, Private).SetValue(value, data);
        private static object Invoke(object value, string method, params object[] args) => value.GetType().GetMethod(method, Private).Invoke(value, args);
        private static void Need(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
    }
}
#endif
