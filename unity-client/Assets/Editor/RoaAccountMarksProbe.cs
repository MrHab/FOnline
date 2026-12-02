#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

namespace RealmOfAshes.EditorTools
{
    public static class RoaAccountMarksProbe
    {
        private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

        [MenuItem("Realm of Ashes/Probe/Account marks balance")]
        public static void Run()
        {
            RequireFeedback();
            RequireReceipts();
            RequirePremiumDescription();
            var host = new GameObject("AccountMarksProbe");
            try
            {
                var inventory = host.AddComponent<RoaInventory>(); inventory.enabled = false;
                var interaction = host.AddComponent<RoaInteraction>(); interaction.enabled = false;
                var pipboy = host.AddComponent<RoaPipboyCanvas>(); pipboy.enabled = false;
                pipboy.Inventory = inventory;
                var barter = host.AddComponent<RoaBarterCanvas>(); barter.enabled = false;
                barter.Inventory = inventory; barter.Interaction = interaction;
                Set(interaction, "_panel", Enum.Parse(typeof(RoaInteraction)
                    .GetNestedType("PanelKind", BindingFlags.NonPublic), "Trade"));
                Set(interaction, "_active", new JObject { ["id"] = "fixture", ["name"] = "Караванщик",
                    ["tradeOpen"] = true, ["hostileToPlayer"] = false });
                Set(interaction, "_market", new JObject {
                    ["caps"] = 1000, ["sharedRewardMarket"] = true, ["sellCoefficient"] = 1.35,
                    ["buyCoefficient"] = .65, ["sellPrices"] = new JObject(),
                    ["stock"] = new JArray(new JObject { ["id"] = "medkit", ["qty"] = 5, ["price"] = 5 }) });
                Invoke(barter, "EnsureBuilt");
                ((GameObject)Get(barter, "_root")).SetActive(true);

                JObject accountOnly = Self(50);
                Apply(inventory, interaction, accountOnly);
                Require(inventory.Marks == 50 && inventory.CountOf("silver") == 50,
                    "account-only payload lost its usable balance");
                Require(inventory.Items.All(row => row.Id != "silver"), "marks became a backpack item");
                Require((int)Invoke(pipboy, "CountItem", "silver") == 50
                    && (int)Invoke(pipboy, "CountItem", "ore") == 2, "Pip-Boy craft quantities ignore the account balance");
                interaction.TradeQueueAdd("medkit", true, 1);
                Invoke(barter, "Refresh");
                Require(((Button)Get(barter, "_confirm")).interactable,
                    "account-only balance cannot pay for the queued caravan supply");
                object playerColumn = Get(barter, "_player");
                Require(((Text)playerColumn.GetType().GetField("Meta").GetValue(playerColumn)).text == "50 мар.",
                    "barter displays a legacy backpack balance");

                var recipe = new RoaCraftRecipe { Id = "marks_probe", OutputId = "medkit", OutputQty = 1,
                    Station = "account_marks_probe_station", SilverFee = 7,
                    Cost = new Dictionary<string, int> { ["ore"] = 2 } };
                Require(interaction.CanCraft(recipe), "account-only balance cannot pay the crafting fee");

                Apply(inventory, interaction, Self(0, 99));
                Require(inventory.Marks == 0 && (int)Invoke(pipboy, "CountItem", "silver") == 0,
                    "authoritative zero was replaced by legacy silver99");
                Invoke(barter, "Refresh");
                Require(!((Button)Get(barter, "_confirm")).interactable && !interaction.CanCraft(recipe),
                    "legacy silver99 enabled trade/craft despite authoritative zero");

                Apply(inventory, interaction, Self(null, 9));
                Require(inventory.Marks == 9 && interaction.CanCraft(recipe), "legacy balance fallback stopped working");
                Invoke(barter, "Refresh");
                Require(((Button)Get(barter, "_confirm")).interactable, "legacy balance cannot pay for caravan supplies");
                JObject missingMaterial = Self(50);
                ((JArray)missingMaterial["inventory"])[0]["qty"] = 1;
                Apply(inventory, interaction, missingMaterial);
                Require(!interaction.CanCraft(recipe), "account funds replaced a missing physical crafting material");
            }
            finally { UnityEngine.Object.DestroyImmediate(host); }
            Debug.Log("[ROA ACCOUNT MARKS] PASS: account-only balance, zero overrides legacy, trade/craft gating, marks feedback, activity receipt, legacy fallback and premium description on desktop/mobile.");
        }

        // Render the real account page without entering Play, connecting to a
        // server, changing preferences or placing fixture objects in Wasteland.
        private static void RequirePremiumDescription()
        {
            Require(!EditorApplication.isPlayingOrWillChangePlaymode, "premium layout probe cannot interrupt Play");
            Scene previous = SceneManager.GetActiveScene();
            bool dirty = previous.isDirty;
            int sceneCount = SceneManager.sceneCount;
            string output = Path.Combine(Directory.GetParent(Application.dataPath).FullName,
                "Library", "AgentCaptures", "PremiumRewardDescription");
            Directory.CreateDirectory(output);
            var measurements = new JArray();
            foreach (bool mobile in new[] { false, true })
            foreach (bool premium in new[] { false, true })
            {
                Scene scene = EditorSceneManager.NewPreviewScene();
                GameObject host = null, cameraObject = null;
                RenderTexture target = null;
                try
                {
                    host = new GameObject("PremiumDescriptionProbe");
                    SceneManager.MoveGameObjectToScene(host, scene);
                    var auction = host.AddComponent<RoaAuctionCanvas>(); auction.enabled = false;
                    Set(auction, "_state", new JObject { ["marketName"] = "Ключи", ["categories"] = new JArray() });
                    Set(auction, "_sinAccount", new JObject { ["sin"] = 120, ["premium"] = premium,
                        ["premiumUntil"] = 1800000000000L, ["premiumPriceSin"] = 30, ["premiumDays"] = 30,
                        ["focus"] = premium ? 300 : 0, ["focusCap"] = 300 });
                    Set(auction, "_sinExchange", new JObject { ["orders"] = new JArray(), ["orderFee"] = 1 });
                    Set(auction, "_tab", Enum.Parse(typeof(RoaAuctionCanvas).GetNestedType("Tab", BindingFlags.NonPublic), "Sin"));
                    Invoke(auction, "EnsureBuilt");
                    Canvas canvas = host.GetComponentInChildren<Canvas>(true);
                    CanvasScaler scaler = canvas.GetComponent<CanvasScaler>();
                    RoaUiScale.Apply(scaler, mobile);
                    // Match the native ScaleWithScreenSize calculation for this
                    // offscreen target rather than the editor Game view size.
                    int width = mobile ? 896 : 1920, height = mobile ? 414 : 1080;
                    Vector2 reference = scaler.referenceResolution;
                    scaler.enabled = false;
                    canvas.scaleFactor = Mathf.Sqrt(width / reference.x * height / reference.y);
                    cameraObject = new GameObject("PremiumDescriptionCamera", typeof(Camera));
                    SceneManager.MoveGameObjectToScene(cameraObject, scene);
                    Camera camera = cameraObject.GetComponent<Camera>();
                    camera.enabled = false; camera.scene = scene; camera.cullingMask = 1 << 31;
                    camera.clearFlags = CameraClearFlags.SolidColor;
                    camera.backgroundColor = new Color(0.03f, 0.035f, 0.04f, 1f);
                    target = new RenderTexture(width, height, 24, RenderTextureFormat.ARGB32);
                    target.Create(); camera.targetTexture = target;
                    canvas.renderMode = RenderMode.ScreenSpaceCamera;
                    canvas.worldCamera = camera; canvas.planeDistance = 1f;
                    Canvas.ForceUpdateCanvases();
                    Invoke(auction, "Rebuild");
                    RoaCreatorCardLayoutProbe.ToCaptureLayer(canvas);
                    Canvas.ForceUpdateCanvases();
                    LayoutRebuilder.ForceRebuildLayoutImmediate((RectTransform)Get(auction, "_list"));
                    Canvas.ForceUpdateCanvases();
                    Text note = canvas.GetComponentsInChildren<Text>(false)
                        .Single(text => text.text.StartsWith("Премиум: ", StringComparison.Ordinal));
                    Require(note.text.Contains("+50% опыта и марок PvE")
                        && note.text.Contains("+50% добычи PvE и при сборе")
                        && note.text.Contains("Шанс готовых вещей +50% при наличии на складе"),
                        "account page omitted the personal PvE loot or finite ready-gear chance bonus");
                    foreach (Text paragraph in canvas.GetComponentsInChildren<Text>(false)
                        .Where(text => text.transform.parent.name == "Note"))
                        Require(paragraph.preferredHeight <= paragraph.rectTransform.rect.height + .5f,
                            "account page clips a premium paragraph: " + paragraph.text);
                    Rect box = note.rectTransform.rect;
                    Require(note.preferredHeight <= box.height + .5f,
                        "premium description is clipped on " + (mobile ? "mobile" : "desktop") + ": "
                        + note.preferredHeight + " / " + box.height);
                    var viewport = (RectTransform)((ScrollRect)Get(auction, "_listScroll")).viewport;
                    Require(RoaCreatorCardLayoutProbe.Contains(viewport.rect,
                        RoaCreatorCardLayoutProbe.RectIn(note.rectTransform, viewport)),
                        "premium description starts outside the visible account page");
                    string name = (mobile ? "mobile-896x414" : "desktop-1920x1080") + (premium ? "-active" : "-offer");
                    string capture = Path.Combine(output, name + ".png");
                    RoaCreatorCardLayoutProbe.Render(camera, target, capture);
                    measurements.Add(new JObject { ["case"] = name, ["text"] = note.text,
                        ["width"] = box.width, ["height"] = box.height, ["preferredHeight"] = note.preferredHeight,
                        ["fontPixels"] = note.fontSize * canvas.scaleFactor, ["capture"] = capture });
                }
                finally
                {
                    if (target != null) { target.Release(); UnityEngine.Object.DestroyImmediate(target); }
                    if (cameraObject != null) UnityEngine.Object.DestroyImmediate(cameraObject);
                    if (host != null) UnityEngine.Object.DestroyImmediate(host);
                    EditorSceneManager.ClosePreviewScene(scene);
                }
            }
            Require(SceneManager.GetActiveScene() == previous && previous.isDirty == dirty
                && SceneManager.sceneCount == sceneCount && !EditorApplication.isPlayingOrWillChangePlaymode,
                "premium probe changed the active scene, its dirty flag or Play session");
            File.WriteAllText(Path.Combine(output, "report.json"), new JObject { ["status"] = "PASS",
                ["scope"] = "Real RoaAuctionCanvas in isolated Unity preview scenes; no network or Play session",
                ["scenePreserved"] = true, ["preferencesWritten"] = false, ["cases"] = measurements }.ToString());
        }

        private static void RequireFeedback()
        {
            RoaEconomySnapshot baseline = RoaEconomyFeedback.Read(Self(10));
            RoaEconomySnapshot gain = RoaEconomyFeedback.Read(new JObject {
                ["account"] = new JObject { ["marks"] = 13 } }, baseline);
            List<RoaEconomyNotice> notices = RoaEconomyFeedback.Diff(baseline, gain);
            Require(notices.Count == 1 && notices[0].Kind == RoaEconomyNoticeKind.Gain
                && notices[0].ItemId == "silver" && notices[0].Amount == 3,
                "account-only gain did not produce exactly one confirmed currency notification");
            Require(gain.Items["ore"] == 2 && !gain.Items.ContainsKey("silver")
                && !gain.BagItems.ContainsKey("silver"), "currency entered physical item custody");
            RoaEconomySnapshot spend = RoaEconomyFeedback.Read(Self(0, 99), gain);
            notices = RoaEconomyFeedback.Diff(gain, spend);
            Require(notices.Count == 1 && notices[0].Kind == RoaEconomyNoticeKind.Spend
                && notices[0].Amount == 13, "zero/legacy mirror generated duplicate or incorrect currency feedback");
            RoaEconomySnapshot partial = RoaEconomyFeedback.Read(new JObject { ["hp"] = 42 }, gain);
            Require(partial.Marks == 13 && RoaEconomyFeedback.Diff(gain, partial).Count == 0,
                "partial vitals changed the account balance");
            RoaEconomySnapshot legacy = RoaEconomyFeedback.Read(Self(null, 9));
            RoaEconomySnapshot legacyGain = RoaEconomyFeedback.Read(Self(null, 11), legacy);
            Require(RoaEconomyFeedback.Diff(legacy, legacyGain).Single().Amount == 2,
                "legacy fallback lost confirmed currency feedback");
            RoaEconomySnapshot large = RoaEconomyFeedback.Read(Self(1000003));
            RoaEconomySnapshot largeGain = RoaEconomyFeedback.Read(Self(1000005), large);
            Require(RoaEconomyFeedback.Diff(large, largeGain).Single().Amount == 2,
                "account balance was clamped to the physical item notification limit");
        }

        private static void RequireReceipts()
        {
            var result = new JObject { ["status"] = "completed", ["rewardClaimed"] = true,
                ["reward"] = new JObject { ["caps"] = 3 } };
            Require(RoaWorldActivityCanvas.RewardReceipt(result, new JObject {
                ["account"] = new JObject { ["marks"] = 37 } }).Contains("баланс " + RoaPlural.Marks(37)),
                "activity receipt requires a backpack currency row");
            string receipt = RoaWorldActivityCanvas.RewardReceipt(result, Self(0, 99));
            Require(receipt.Contains("баланс " + RoaPlural.Marks(0))
                && !receipt.Contains("баланс " + RoaPlural.Marks(99)), "activity receipt ignored authoritative zero");
            Require(RoaWorldActivityCanvas.RewardReceipt(result, Self(null, 9)).Contains("баланс " + RoaPlural.Marks(9)),
                "legacy activity receipt lost its confirmed balance");
        }

        private static JObject Self(int? marks, int? legacy = null)
        {
            var inventory = new JArray(new JObject { ["id"] = "ore", ["qty"] = 2 });
            if (legacy.HasValue) inventory.Add(new JObject { ["id"] = "silver", ["qty"] = legacy.Value });
            var self = new JObject { ["inventory"] = inventory, ["equipmentRuntime"] = new JObject(),
                ["special"] = new JObject { ["str"] = 10 }, ["skillRanks"] = new JObject(),
                ["level"] = 1, ["xp"] = 0, ["xpNeeded"] = 100 };
            if (marks.HasValue) self["account"] = new JObject { ["marks"] = marks.Value };
            return self;
        }

        private static void Apply(RoaInventory inventory, RoaInteraction interaction, JObject self)
        {
            Invoke(inventory, "ApplySelf", self);
            Set(interaction, "_self", self);
        }
        private static object Invoke(object host, string method, params object[] args)
            => host.GetType().GetMethod(method, Private).Invoke(host, args);
        private static object Get(object host, string field) => host.GetType().GetField(field, Private).GetValue(host);
        private static void Set(object host, string field, object value) => host.GetType().GetField(field, Private).SetValue(host, value);
        private static void Require(bool value, string message)
        { if (!value) throw new InvalidOperationException("[ROA ACCOUNT MARKS] " + message); }
    }
}
#endif
