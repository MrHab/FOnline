#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    public static class RoaRewardMarketProbe
    {
        private const BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Instance;
        [MenuItem("Realm of Ashes/Probe/Shared reward market")]
        public static void Run()
        {
            foreach (bool mobile in new[] { false, true })
                foreach (bool caravan in new[] { false, true }) Capture(mobile, caravan);
            Debug.Log("[ROA REWARD MARKET] Hub orders, caravan supplies, authoritative prices, desktop/mobile OK.");
        }

        private static void Capture(bool mobile, bool caravan)
        {
            int width = mobile ? 896 : 1280, height = mobile ? 414 : 720;
            var host = new GameObject("RewardMarketProbe");
            var cameraHost = new GameObject("RewardMarketCapture");
            var target = new RenderTexture(width, height, 24);
            var pixels = new Texture2D(width, height, TextureFormat.RGBA32, false);
            RenderTexture previous = RenderTexture.active;
            try
            {
                var interaction = host.AddComponent<RoaInteraction>(); interaction.enabled = false;
                Set(interaction, "_panel", Enum.Parse(typeof(RoaInteraction).GetNestedType("PanelKind", BindingFlags.NonPublic), "Trade"));
                Set(interaction, "_active", new JObject { ["id"] = "fixture", ["name"] = caravan ? "Караванщик" : "Скупщик",
                    ["tradeOpen"] = true, ["hostileToPlayer"] = false });
                var self = JObject.Parse("{\"inventory\":[{\"id\":\"silver\",\"qty\":1000},{\"id\":\"pistol\",\"qty\":1},{\"id\":\"scrap\",\"qty\":3}],\"special\":{\"cha\":10},\"skillRanks\":{\"barter\":100},\"itemConditions\":{\"pistol\":100}}");
                var market = new JObject {
                    ["caps"] = 3000000001L, ["sharedRewardMarket"] = true, ["minCondition"] = 100,
                    ["buyCoefficient"] = caravan ? .65 : 1, ["sellCoefficient"] = caravan ? 1.35 : 0,
                    ["sellPrices"] = new JObject { ["pistol"] = caravan ? 31 : 48 },
                    ["stock"] = caravan ? new JArray(new JObject { ["id"] = "medkit", ["qty"] = 1, ["price"] = 30 },
                        new JObject { ["id"] = "ammo9", ["qty"] = 500, ["price"] = 2 }) : new JArray(),
                    ["blackMarket"] = new JObject { ["treasury"] = 3000, ["orders"] = new JArray(
                        new JObject { ["itemId"] = "pistol", ["qty"] = 5, ["price"] = 48 },
                        new JObject { ["itemId"] = "medkit", ["qty"] = 20, ["price"] = 14 }) }
                };
                Set(interaction, "_self", self); Set(interaction, "_market", market);
                Require(RoaBarterCanvas.IsBlackMarket(market) == !caravan, "caravan classified as buy-only hub");
                var inventory = host.AddComponent<RoaInventory>(); inventory.enabled = false;
                typeof(RoaInventory).GetMethod("ApplySelf", Private).Invoke(inventory, new object[] { self });
                var panel = host.AddComponent<RoaBarterCanvas>(); panel.enabled = false;
                panel.Interaction = interaction; panel.Inventory = inventory;
                typeof(RoaBarterCanvas).GetMethod("EnsureBuilt", Private).Invoke(panel, null);
                var root = (GameObject)Get(panel, "_root"); root.SetActive(true);
                typeof(RoaBarterCanvas).GetMethod("Refresh", Private).Invoke(panel, null);
                if (!caravan) Require(((Text)Get(panel, "_skillLine")).text.Contains("3000000001"),
                    "shared funding overflowed or was truncated to a legacy 32-bit wallet");
                int price = (int)typeof(RoaBarterCanvas).GetMethod("TradeBuyPrice", BindingFlags.NonPublic | BindingFlags.Static)
                    .Invoke(null, new object[] { 30, self, market });
                Require(price == 30, "client discounted the authoritative supply price");
                object vendor = Get(panel, "_vendor");
                var rows = (List<GameObject>)vendor.GetType().GetField("Rows").GetValue(vendor);
                Require(rows.Count == 2, "orders/supply rows missing");
                if (caravan)
                {
                    ExecuteEvents.Execute(rows[0], new PointerEventData(null) { button = PointerEventData.InputButton.Left }, ExecuteEvents.pointerClickHandler);
                    Require(interaction.TradeQueuedQuantity("medkit", true) == 1, "caravan supply click did not reach the basket");
                    typeof(RoaBarterCanvas).GetMethod("Refresh", Private).Invoke(panel, null);
                    Require(((Text)Get(panel, "_buyTotal")).text.Contains("30"), "basket discounted the authoritative price");
                }

                Canvas canvas = host.GetComponentInChildren<Canvas>();
                RoaUiScale.Apply(canvas.GetComponent<CanvasScaler>(), mobile);
                var camera = cameraHost.AddComponent<Camera>(); camera.enabled = false;
                camera.clearFlags = CameraClearFlags.SolidColor; camera.backgroundColor = new Color(.09f, .12f, .10f);
                target.Create(); camera.targetTexture = target;
                canvas.renderMode = RenderMode.ScreenSpaceCamera; canvas.worldCamera = camera; canvas.planeDistance = 1;
                Canvas.ForceUpdateCanvases();
                Vector2 size = ((RectTransform)canvas.transform).rect.size;
                float fit = Mathf.Min(1, (size.x - 24) / 1180, (size.y - 24) / 760);
                root.transform.localScale = Vector3.one * Mathf.Max(.4f, fit);
                Canvas.ForceUpdateCanvases();
                if (GraphicsSettings.currentRenderPipeline != null)
                    RenderPipeline.SubmitRenderRequest(camera, new RenderPipeline.StandardRequest { destination = target });
                else camera.Render();
                RenderTexture.active = target;
                pixels.ReadPixels(new Rect(0, 0, width, height), 0, 0); pixels.Apply();
                string output = Path.GetFullPath("Temp/RewardMarketReview"); Directory.CreateDirectory(output);
                File.WriteAllBytes(Path.Combine(output, (caravan ? "caravan-" : "hub-") + (mobile ? "mobile" : "desktop") + ".png"), pixels.EncodeToPNG());
            }
            finally
            {
                RenderTexture.active = previous; Object.DestroyImmediate(host); Object.DestroyImmediate(cameraHost);
                target.Release(); Object.DestroyImmediate(target); Object.DestroyImmediate(pixels);
            }
        }
        private static object Get(object host, string field) => host.GetType().GetField(field, Private).GetValue(host);
        private static void Set(object host, string field, object value) => host.GetType().GetField(field, Private).SetValue(host, value);
        private static void Require(bool value, string text) { if (!value) throw new InvalidOperationException("[ROA REWARD MARKET] " + text); }
    }
}
#endif
