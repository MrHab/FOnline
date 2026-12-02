#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using RealmOfAshes.Net;
using RealmOfAshes.Net.SocketIo;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Uses exported authoritative catalogs; never creates a gameplay server or changes saves.</summary>
    public static class RoaCulinaryProbe
    {
        private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        private static readonly string Output = Path.GetFullPath("Temp/CulinaryReview");
        private static readonly Dictionary<string, int[]> SpeciesTiers = new Dictionary<string, int[]> {
            ["rat"] = new[] { 1 }, ["lantern"] = new[] { 1, 2, 3, 4, 5 }, ["gari"] = new[] { 1, 2, 3, 4, 5 },
            ["dustling"] = new[] { 1, 2, 3 }, ["listener"] = new[] { 2, 3, 4, 5 },
            ["rykhlyak"] = new[] { 3, 4, 5 }, ["mourner"] = new[] { 3, 4, 5 } };

        [MenuItem("Realm of Ashes/Probe/Culinary")]
        public static void Run()
        {
            RunCatalogProbe(false);
        }

        [MenuItem("Realm of Ashes/Probe/Culinary tier ranges")]
        public static void RunTierRanges()
        {
            RunCatalogProbe(true);
        }

        private static void RunCatalogProbe(bool rangesOnly)
        {
            string input = Environment.GetEnvironmentVariable("ROA_CULINARY_CATALOG_DIR");
            if (string.IsNullOrEmpty(input)) input = Output;
            Directory.CreateDirectory(Output);
            JObject items = JObject.Parse(File.ReadAllText(Path.Combine(input, "item-catalog.json")));
            JObject recipes = JObject.Parse(File.ReadAllText(Path.Combine(input, "recipe-catalog.json")));
            Require(RoaItemData.ApplyCatalog(items, out string itemError), itemError);
            Require(RoaCraftingData.ApplyCatalog(recipes, out string recipeError), recipeError);
            VerifyRanges(items);
            Require(RoaCraftingData.CanonicalStation("kitchen") == "cooking_station"
                && RoaCraftingData.CanonicalStation("campfireRest") == string.Empty,
                "ordinary rest campfires became kitchens");
            Require(RoaItemInfo.Get("trophy_listenerT5")?.Usable == false, "raw trophy is edible");
            Require(RoaItemInfo.Get("meal_gariT5")?.Usable == true, "dish has no usable item information");
            Require(RoaFoodData.Stats("meal_gariT5").Contains("+6 п.п."), "fractional resistance has wrong units");
            Require(RoaFoodData.Stats("meal_rat").Contains("+3%"), "movement whole-percent has wrong units");
            Require(RoaFoodData.Stats("meal_listenerT5").Contains("наблюдательность +2"), "SPECIAL food label is not canonical");
            if (!rangesOnly) VerifyFoodVision();
            foreach (bool mobile in new[] { false, true })
            {
                Capture(mobile, true, items, rangesOnly);
                Capture(mobile, false, items, rangesOnly);
                if (!rangesOnly)
                {
                    CaptureConstruction(mobile);
                    CaptureBuilding(mobile);
                }
            }
            File.WriteAllText(Path.Combine(Output, rangesOnly ? "tier-ranges-result.json" : "result.json"), new JObject {
                ["status"] = "passed", ["at"] = DateTimeOffset.UtcNow.ToString("O"),
                ["scope"] = rangesOnly ? "culinary tier ranges" : "culinary full",
                ["checks"] = rangesOnly
                    ? new JArray("24 valid meal and trophy variants", "T2 and T3 group minima without base items",
                        "actual tier button selection", "locked profession at range minimum", "food item information and authoritative expiry")
                    : new JArray("24 meal variants", "owner and guest plot fees", "focus and material returns",
                        "kitchen widget Socket.IO build payload", "authoritative food vision and expiry", "native kitchen model scale and clear visitor positions"),
                ["desktop"] = "1280x720", ["mobileLandscape"] = "896x414"
            }.ToString());
            Debug.Log("[ROA CULINARY] Cooking recipes, tier selection, food/trophy information, quick use and authoritative expiry; desktop/mobile OK.");
        }

        private static JObject Self(JObject catalog)
        {
            var inventory = new JArray(new JObject { ["id"] = "silver", ["qty"] = 100000 });
            var ingredients = RoaCraftingData.Recipes.Where(recipe => recipe.Station == "cooking_station")
                .SelectMany(recipe => recipe.Cost.Keys).ToHashSet();
            foreach (JToken item in (JArray)catalog["items"])
                if (item["culinaryRole"]?.ToString() == "trophy" || item["culinaryRole"]?.ToString() == "herbs"
                    || ingredients.Contains(item["id"]?.ToString()))
                    inventory.Add(new JObject { ["id"] = item["id"], ["qty"] = 100 });
            inventory.Add(new JObject { ["id"] = "meal_gariT5", ["qty"] = 1 });
            return new JObject { ["inventory"] = inventory,
                ["account"] = new JObject { ["premium"] = true, ["focus"] = 10000, ["focusCap"] = 30000, ["focusCostPerValue"] = 10, ["focusMinCost"] = 50 },
                ["professions"] = new JArray(new JObject { ["id"] = "craftCooking", ["name"] = "Кулинария", ["level"] = 80 }),
                ["foodBuff"] = new JObject { ["itemId"] = "meal_gariT5", ["consumedAt"] = 1000000, ["expiresAt"] = 1600000 } };
        }

        private static void Capture(bool mobile, bool kitchen, JObject catalog, bool rangesOnly)
        {
            int width = mobile ? 896 : 1280, height = mobile ? 414 : 720;
            var host = new GameObject("CulinaryProbe");
            var cameraHost = new GameObject("CulinaryCapture");
            var target = new RenderTexture(width, height, 24);
            var pixels = new Texture2D(width, height, TextureFormat.RGBA32, false);
            RenderTexture previous = RenderTexture.active;
            RoaItemPopups oldPopups = RoaItemPopups.Instance;
            JObject oldPlots = PlotSnapshot();
            string oldActive = RoaCraftingPlots.ActivePlotId;
            bool hadFocusPref = PlayerPrefs.HasKey("roa.craft.useFocus");
            int oldFocusPref = PlayerPrefs.GetInt("roa.craft.useFocus", 0);
            try
            {
                JObject self = Self(catalog);
                var inventory = host.AddComponent<RoaInventory>(); inventory.enabled = false;
                Invoke(inventory, "ApplySelf", self);
                Require(inventory.IsQuickAssignable("meal_gariT5"), "cooked food cannot be put in the quickbar");
                Require(!inventory.IsQuickAssignable("trophy_rat"), "raw meat can be put in a use slot");
                Canvas canvas;
                if (kitchen)
                {
                    if (rangesOnly) self["professions"][0]["level"] = 0;
                    JObject plot = KitchenPlot();
                    RoaCraftingPlots.Apply(new JObject { ["locationId"] = "probe_city", ["plots"] = new JArray(plot) });
                    RoaCraftingPlots.ActivePlotId = "probe_cooking";
                    PlayerPrefs.SetInt("roa.craft.useFocus", 1);
                    var interaction = host.AddComponent<RoaInteraction>(); interaction.enabled = false;
                    Set(interaction, "_self", self);
                    Set(interaction, "_active", new JObject { ["id"] = "probe_cooking", ["name"] = "Кухня", ["station"] = "cooking_station" });
                    Set(interaction, "_panel", Enum.Parse(typeof(RoaInteraction).GetNestedType("PanelKind", BindingFlags.NonPublic), "Crafting"));
                    var panel = host.AddComponent<RoaCraftingCanvas>(); panel.enabled = false; panel.Interaction = interaction;
                    Invoke(panel, "EnsureBuilt");
                    ((GameObject)Get(panel, "_root")).SetActive(true);
                    Invoke(panel, "Refresh");
                    Require(((Text)Get(panel, "_note")).text.Contains("Комиссия уходит арендатору участка"), "kitchen does not use rented workshop rules");
                    IList cards = (IList)Get(panel, "_cards");
                    Require(cards.Count == 7, "cooking cards are missing or split by tier");
                    VerifyCards(panel, self, catalog, rangesOnly);
                    object first = cards[0];
                    var selected = (RoaCraftRecipe)first.GetType().GetField("Recipe").GetValue(first);
                    if (!rangesOnly)
                    {
                        Require(selected.Fee == 0 && ((Text)Get(panel, "_plotLease")).text.Contains("сами работаете бесплатно"), "kitchen owner pays a crafting fee");
                        plot["mine"] = false;
                        Invoke(panel, "Refresh");
                        Require(selected.Fee == Math.Max(selected.BaseFee, (int)Math.Ceiling(Math.Round(RoaItemData.BasePrice(selected.OutputId) * .2, 6))),
                            "guest kitchen fee does not use the actual plot rate");
                        Require(((GameObject)Get(panel, "_focusCard")).activeSelf && ((Text)Get(panel, "_focusText")).text.Contains("10000"),
                            "premium focus is unavailable at a built kitchen");
                        Require(((Text)Get(panel, "_plotHead")).text.Contains("15%")
                            && ((Text)Get(panel, "_focusToggleLabel")).text.Contains("44%"), "kitchen material returns missing");
                    }
                    Require(((Text)first.GetType().GetField("Skill").GetValue(first)).text.Contains("Кулинария"), "cooking profession missing");
                    Require(((Button)first.GetType().GetField("Craft").GetValue(first)).interactable,
                        "fully supplied unlocked cooking recipe is unavailable");
                    canvas = host.GetComponentInChildren<Canvas>();
                }
                else
                {
                    var canvasHost = new GameObject("CulinaryEffectsCanvas", typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
                    canvasHost.transform.SetParent(host.transform, false);
                    canvas = canvasHost.GetComponent<Canvas>();
                    var hud = host.AddComponent<RoaHudCanvas>(); hud.enabled = false;
                    Set(hud, "_safeRoot", (RectTransform)canvasHost.transform);
                    Invoke(hud, "BuildFoodStatus");
                    Invoke(hud, "RenderFoodStatus", self, 1000000d, true, mobile);
                    Text label = (Text)Get(hud, "_foodStatusLabel");
                    Require(label.text.Contains("10:00"), "initial authoritative countdown missing");
                    Invoke(hud, "RenderFoodStatus", self, 1001000d, true, mobile);
                    Require(label.text.Contains("9:59"), "countdown did not update between snapshots");
                    Invoke(hud, "RenderFoodStatus", self, 1600000d, true, mobile);
                    Require(!((RectTransform)Get(hud, "_foodStatus")).gameObject.activeSelf, "expired buff remains on screen");
                    Invoke(hud, "RenderFoodStatus", self, 1001000d, true, mobile);
                    var popups = host.AddComponent<RoaItemPopups>(); popups.enabled = false;
                    Invoke(popups, "Awake"); popups.ShowItem("meal_gariT5");
                    RectTransform tip = (RectTransform)Get(popups, "_tip");
                    tip.anchorMin = tip.anchorMax = new Vector2(0, 1); tip.anchoredPosition = new Vector2(12, -98);
                }
                var camera = cameraHost.AddComponent<Camera>(); camera.enabled = false;
                camera.clearFlags = CameraClearFlags.SolidColor; camera.backgroundColor = new Color(.09f, .12f, .10f);
                camera.cullingMask = 1 << 31;
                target.Create(); camera.targetTexture = target;
                foreach (Canvas ui in host.GetComponentsInChildren<Canvas>())
                {
                    RoaUiScale.Apply(ui.GetComponent<CanvasScaler>(), mobile);
                    ui.renderMode = RenderMode.ScreenSpaceCamera; ui.worldCamera = camera; ui.planeDistance = 1;
                }
                foreach (Transform child in host.GetComponentsInChildren<Transform>(true)) child.gameObject.layer = 31;
                Canvas.ForceUpdateCanvases();
                if (kitchen) Invoke(host.GetComponent<RoaCraftingCanvas>(), "Refresh");
                Canvas.ForceUpdateCanvases();
                if (GraphicsSettings.currentRenderPipeline != null)
                    RenderPipeline.SubmitRenderRequest(camera, new RenderPipeline.StandardRequest { destination = target });
                else camera.Render();
                RenderTexture.active = target; pixels.ReadPixels(new Rect(0, 0, width, height), 0, 0); pixels.Apply();
                Directory.CreateDirectory(Output);
                File.WriteAllBytes(Path.Combine(Output, (rangesOnly ? "tier-ranges-" : "") + (kitchen ? "cooking-" : "food-effects-")
                    + (mobile ? "mobile" : "desktop") + ".png"), pixels.EncodeToPNG());
            }
            finally
            {
                RenderTexture.active = previous;
                Object.DestroyImmediate(host); Object.DestroyImmediate(cameraHost);
                RoaCraftingPlots.Apply(oldPlots); RoaCraftingPlots.ActivePlotId = oldActive;
                if (hadFocusPref) PlayerPrefs.SetInt("roa.craft.useFocus", oldFocusPref); else PlayerPrefs.DeleteKey("roa.craft.useFocus");
                typeof(RoaItemPopups).GetField("<Instance>k__BackingField", BindingFlags.Static | BindingFlags.NonPublic)?.SetValue(null, oldPopups);
                target.Release(); Object.DestroyImmediate(target); Object.DestroyImmediate(pixels);
            }
        }

        private static void VerifyRanges(JObject catalog)
        {
            JArray items = (JArray)catalog["items"];
            foreach (string role in new[] { "meal", "trophy" })
            {
                var rows = items.Where(row => row["culinaryRole"]?.ToString() == role).ToArray();
                Require(rows.Length == 24, "expected 24 valid " + role + " variants");
                foreach (var species in SpeciesTiers)
                    Require(rows.Where(row => row["culinarySpecies"]?.ToString() == species.Key)
                        .Select(row => row["tier"].Value<int>()).OrderBy(tier => tier).SequenceEqual(species.Value),
                        role + " species tier range is incorrect: " + species.Key);
            }
            Require(!RoaItemData.Contains("meal_ratT5") && !RoaItemData.Contains("meal_listener")
                && !RoaItemData.Contains("meal_rykhlyak") && !RoaItemData.Contains("meal_mourner"),
                "removed out-of-range meal remains in the item catalog");
            var cooking = RoaCraftingData.Recipes.Where(recipe => recipe.Station == "cooking_station").ToArray();
            Require(cooking.Length == 24 && cooking.Select(recipe => recipe.OutputId).OrderBy(id => id)
                .SequenceEqual(items.Where(row => row["culinaryRole"]?.ToString() == "meal")
                    .Select(row => row["id"].ToString()).OrderBy(id => id)), "recipes do not match the actual valid dish catalog");
        }

        private static void VerifyCards(RoaCraftingCanvas panel, JObject self, JObject catalog, bool startsLocked)
        {
            IList cards = (IList)Get(panel, "_cards");
            foreach (object card in cards)
            {
                var variants = ((IList)card.GetType().GetField("Variants").GetValue(card)).Cast<RoaCraftRecipe>().ToArray();
                var selected = (RoaCraftRecipe)card.GetType().GetField("Recipe").GetValue(card);
                JToken item = ((JArray)catalog["items"]).First(row => row["id"]?.ToString() == selected.OutputId);
                int[] tiers = SpeciesTiers[item["culinarySpecies"].ToString()];
                Require(variants.Select(recipe => recipe.Tier).SequenceEqual(tiers), "card contains a missing or impossible species tier");
                var buttons = (Button[])card.GetType().GetField("TierButtons").GetValue(card);
                Require(tiers.Length == 1 ? buttons == null : buttons != null && buttons.Length == tiers.Length,
                    "tier controls assume five variants or show nonexistent tiers");
                if (buttons != null)
                    for (int i = 0; i < buttons.Length; i++)
                        Require(buttons[i].GetComponentInChildren<Text>().text == "T" + tiers[i], "tier button label uses index instead of the actual tier");
                if (startsLocked)
                {
                    Require(selected.Tier == tiers[0], "new cook defaults to an absent T1 or to a locked high tier");
                    RoaCraftRecipe representative = RoaCraftingData.GroupRepresentatives(self).First(recipe => recipe.GroupKey == selected.GroupKey);
                    Require(representative.Tier == tiers[0], "group representative fails without a T1 base item");
                    Require(((Button)card.GetType().GetField("Craft").GetValue(card)).interactable == (selected.Level == 0),
                        "profession requirements do not lock a T2 or T3 minimum");
                }
            }
            self["professions"][0]["level"] = 80;
            foreach (object card in cards)
            {
                var variants = ((IList)card.GetType().GetField("Variants").GetValue(card)).Cast<RoaCraftRecipe>().ToArray();
                var buttons = (Button[])card.GetType().GetField("TierButtons").GetValue(card);
                if (buttons != null)
                {
                    buttons[0].onClick.Invoke(); Invoke(panel, "Refresh");
                    Require(((RoaCraftRecipe)card.GetType().GetField("Recipe").GetValue(card)).Tier == variants[0].Tier,
                        "lowest actual tier click selected a nonexistent base dish");
                    buttons[buttons.Length - 1].onClick.Invoke();
                }
                Invoke(panel, "Refresh");
                var selected = (RoaCraftRecipe)card.GetType().GetField("Recipe").GetValue(card);
                Require(selected.Tier == variants[variants.Length - 1].Tier
                    && ((Text)card.GetType().GetField("Effects").GetValue(card)).text == RoaFoodData.Stats(selected.OutputId),
                    "highest actual tier selection does not refresh the selected food");
                Require(((Button)card.GetType().GetField("Craft").GetValue(card)).interactable,
                    "valid unlocked dish is unavailable despite supplied ingredients");
            }
        }

        private static JObject KitchenPlot() => new JObject {
            ["plotId"] = "probe_plot", ["objectId"] = "probe_cooking", ["station"] = "cooking_station",
            ["leased"] = true, ["mine"] = true, ["lesseeName"] = "Повар", ["feePct"] = .2, ["maxFeePct"] = .3,
            ["leaseEndsAt"] = 1900000000000L, ["returnRate"] = .1525, ["focusReturnRate"] = .435,
            ["auction"] = new JObject { ["open"] = false } };

        private static JObject PlotSnapshot() => new JObject {
            ["locationId"] = RoaCraftingPlots.LocationId, ["payout"] = RoaCraftingPlots.LastPayout,
            ["stationCosts"] = RoaCraftingPlots.StationCosts?.DeepClone(), ["stationRefundPct"] = RoaCraftingPlots.StationRefundPct,
            ["plots"] = new JArray(RoaCraftingPlots.Plots.Select(plot => plot.DeepClone())) };

        private static void VerifyFoodVision()
        {
            var host = new GameObject("CulinaryVisionProbe");
            try
            {
                var player = host.AddComponent<RoaPlayerController>(); player.enabled = false;
                var fog = host.AddComponent<RoaFogOfWar>(); fog.enabled = false; fog.Observer = player;
                var self = new JObject { ["special"] = new JObject { ["per"] = 6 }, ["foodEffects"] = new JObject { ["perception"] = 2 } };
                player.ApplySpecial(self); Invoke(fog, "EnsureCurrent");
                Require(fog.ComputeRadius(false, false, false) == 6 && player.Perception == 6 && player.FoodPerception == 2,
                    "authoritative food perception was omitted or counted twice in vision");
                self["foodEffects"] = new JObject(); player.ApplySpecial(self);
                Set(fog, "_observerFrame", -1); Invoke(fog, "EnsureCurrent");
                Require(fog.ComputeRadius(false, false, false) == 5, "food vision does not clear after authoritative expiry");
            }
            finally { Object.DestroyImmediate(host); }
        }

        private sealed class CaptureTransport : IRoaWebSocketTransport
        {
            public string Frame;
            public bool IsOpen => true;
            public int BufferedBytes => 0;
            public event Action<string> OnMessage { add { } remove { } }
            public event Action<string> OnClosed { add { } remove { } }
            public event Action<Exception> OnError { add { } remove { } }
            public Task ConnectAsync(Uri uri, CancellationToken token) => Task.CompletedTask;
            public Task SendAsync(string text, CancellationToken token) { Frame = text; return Task.CompletedTask; }
            public void Dispose() { }
        }

        private static void CaptureConstruction(bool mobile)
        {
            var host = new GameObject("KitchenConstructionProbe");
            JObject oldPlots = PlotSnapshot(); string oldActive = RoaCraftingPlots.ActivePlotId;
            RoaSocketIoConnection connection = null;
            try
            {
                JObject plot = KitchenPlot(); plot["station"] = "";
                RoaCraftingPlots.Apply(new JObject { ["locationId"] = "probe_city", ["plots"] = new JArray(plot),
                    ["stationCosts"] = new JObject { ["cooking_station"] = new JObject { ["worth"] = 162,
                        ["materials"] = new JObject { ["metalBar"] = 5, ["wood"] = 10, ["chemicals"] = 2 } } } });
                var transport = new CaptureTransport();
                connection = new RoaSocketIoConnection("http://127.0.0.1:1", null);
                Set(connection, "_transport", transport); Set(connection, "_cancellation", new CancellationTokenSource());
                Set(connection, "<IsConnected>k__BackingField", true);
                var socket = host.AddComponent<RoaSocketClient>(); socket.enabled = false;
                Set(socket, "_connection", connection); Set(socket, "<Phase>k__BackingField", RoaSocketClient.ConnectionPhase.Joined);
                var interaction = host.AddComponent<RoaInteraction>(); interaction.enabled = false; interaction.Socket = socket;
                Set(interaction, "_plotBoardId", "probe_cooking");
                var panel = host.AddComponent<RoaPlotCanvas>(); panel.enabled = false; panel.Interaction = interaction;
                Invoke(panel, "EnsureBuilt"); ((GameObject)Get(panel, "_root")).SetActive(true); Invoke(panel, "Refresh");
                var buttons = (Button[])Get(panel, "_buildButtons");
                Text title = (Text)Get(panel, "_title");
                Require(title.rectTransform.rect.height >= title.preferredHeight, "plot construction title is clipped");
                Require(buttons.Length == 7 && buttons[6].interactable && buttons[6].GetComponentInChildren<Text>().text.Contains("Кухня"),
                    "kitchen build option is missing or disabled");
                SaveUi(host, mobile, "kitchen-construction-");
                buttons[6].onClick.Invoke();
                Require(!string.IsNullOrEmpty(transport.Frame), "kitchen build click sent no request");
                JArray args = JArray.Parse(transport.Frame.Substring(transport.Frame.IndexOf('[')));
                Require(args[0]?.ToString() == "craftingPlotAction" && args[1]?["action"]?.ToString() == "build"
                    && args[1]?["station"]?.ToString() == "cooking_station" && args[1]?["plotId"]?.ToString() == "probe_plot",
                    "actual kitchen widget emitted the wrong plot request");
                ((IDictionary)Get(socket, "_pendingAcks")).Clear(); Set(socket, "_connection", null);
            }
            finally
            {
                connection?.Dispose(); Object.DestroyImmediate(host);
                RoaCraftingPlots.Apply(oldPlots); RoaCraftingPlots.ActivePlotId = oldActive;
            }
        }

        private static void SaveUi(GameObject host, bool mobile, string prefix)
        {
            int width = mobile ? 896 : 1280, height = mobile ? 414 : 720;
            var cameraHost = new GameObject("CulinaryUiCapture");
            var target = new RenderTexture(width, height, 24); var pixels = new Texture2D(width, height, TextureFormat.RGBA32, false);
            RenderTexture previous = RenderTexture.active;
            try
            {
                var camera = cameraHost.AddComponent<Camera>(); camera.enabled = false; camera.cullingMask = 1 << 31;
                camera.clearFlags = CameraClearFlags.SolidColor; camera.backgroundColor = new Color(.09f, .12f, .10f);
                target.Create(); camera.targetTexture = target;
                foreach (Canvas canvas in host.GetComponentsInChildren<Canvas>())
                {
                    RoaUiScale.Apply(canvas.GetComponent<CanvasScaler>(), mobile);
                    canvas.renderMode = RenderMode.ScreenSpaceCamera; canvas.worldCamera = camera; canvas.planeDistance = 1;
                }
                foreach (Transform child in host.GetComponentsInChildren<Transform>(true)) child.gameObject.layer = 31;
                Canvas.ForceUpdateCanvases();
                if (GraphicsSettings.currentRenderPipeline != null) RenderPipeline.SubmitRenderRequest(camera, new RenderPipeline.StandardRequest { destination = target });
                else camera.Render();
                RenderTexture.active = target; pixels.ReadPixels(new Rect(0, 0, width, height), 0, 0); pixels.Apply();
                File.WriteAllBytes(Path.Combine(Output, prefix + (mobile ? "mobile" : "desktop") + ".png"), pixels.EncodeToPNG());
            }
            finally
            {
                RenderTexture.active = previous; Object.DestroyImmediate(cameraHost);
                target.Release(); Object.DestroyImmediate(target); Object.DestroyImmediate(pixels);
            }
        }

        private static void CaptureBuilding(bool mobile)
        {
            var scene = UnityEditor.SceneManagement.EditorSceneManager.NewPreviewScene();
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(RoaPlotWorkshopBuilder.PrefabPath("kitchen"));
            Require(prefab != null, "built kitchen prefab is missing");
            int width = mobile ? 896 : 1280, height = mobile ? 414 : 720;
            var target = new RenderTexture(width, height, 24); var pixels = new Texture2D(width, height, TextureFormat.RGBA32, false);
            RenderTexture previous = RenderTexture.active;
            try
            {
                var kitchen = (GameObject)PrefabUtility.InstantiatePrefab(prefab, scene);
                Require(kitchen.GetComponentsInChildren<Transform>(true).Any(node => node.name.Contains("KitchenCabinet"))
                    && kitchen.GetComponentsInChildren<Transform>(true).Any(node => node.name.Contains("Ceiling_Corrugated")), "kitchen has no furniture or roof");
                Transform collision = kitchen.transform.Find(RoaZoneKitMeasureProbe.KitCollisionName);
                foreach (Vector3 point in new[] { new Vector3(1.4f, 1, 2.2f), new Vector3(1, 1, 3.4f), new Vector3(-1.2f, 1, 3.6f) })
                    Require(!collision.GetComponents<BoxCollider>().Any(box => box.bounds.Contains(point)), "kitchen collision encloses the master or visitors");
                foreach (Transform child in kitchen.GetComponentsInChildren<Transform>(true))
                {
                    if (PrefabUtility.GetNearestPrefabInstanceRoot(child.gameObject) != child.gameObject) continue;
                    GameObject source = PrefabUtility.GetCorrespondingObjectFromSource(child.gameObject);
                    Require(source == null || child.localScale == source.transform.localScale, "imported kitchen model was stretched");
                }
                var cameraHost = new GameObject("KitchenCapture"); UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(cameraHost, scene);
                var camera = cameraHost.AddComponent<Camera>(); camera.enabled = false; camera.scene = scene;
                camera.orthographic = true; camera.orthographicSize = 9; camera.clearFlags = CameraClearFlags.SolidColor;
                camera.backgroundColor = new Color(.18f, .21f, .18f);
                camera.transform.position = new Vector3(12, 8, 19); camera.transform.LookAt(new Vector3(0, 1, -.7f));
                var lightHost = new GameObject("KitchenLight"); UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(lightHost, scene);
                var light = lightHost.AddComponent<Light>(); light.type = LightType.Directional; light.intensity = 1.3f;
                lightHost.transform.rotation = Quaternion.Euler(40, -35, 0);
                target.Create(); camera.targetTexture = target;
                if (GraphicsSettings.currentRenderPipeline != null) RenderPipeline.SubmitRenderRequest(camera, new RenderPipeline.StandardRequest { destination = target });
                else camera.Render();
                RenderTexture.active = target; pixels.ReadPixels(new Rect(0, 0, width, height), 0, 0); pixels.Apply();
                File.WriteAllBytes(Path.Combine(Output, "kitchen-building-" + (mobile ? "mobile" : "desktop") + ".png"), pixels.EncodeToPNG());
            }
            finally
            {
                RenderTexture.active = previous; UnityEditor.SceneManagement.EditorSceneManager.ClosePreviewScene(scene);
                target.Release(); Object.DestroyImmediate(target); Object.DestroyImmediate(pixels);
            }
        }

        private static object Get(object host, string field) => host.GetType().GetField(field, Private).GetValue(host);
        private static void Set(object host, string field, object value) => host.GetType().GetField(field, Private).SetValue(host, value);
        private static object Invoke(object host, string name, params object[] args) => host.GetType().GetMethod(name, Private).Invoke(host, args);
        private static void Require(bool condition, string text) { if (!condition) throw new InvalidOperationException("[ROA CULINARY] " + text); }
    }
}
#endif
