#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using UnityEditor;
using UnityEngine;

namespace RealmOfAshes.EditorTools
{
    /// <summary>
    /// Комиссия заказа на участке станка (экономика v3) считается на клиенте
    /// так же, как сервер (plotCraftFee): без участка — комиссия рецепта,
    /// своему арендатору — даром, гостю — доля стоимости изделия по ставке
    /// арендатора, свободный участок — ставка поселения, не меньше комиссии.
    /// Unity.exe -batchmode -executeMethod RealmOfAshes.EditorTools.RoaCraftingPlotsProbe.Run -quit
    /// </summary>
    public static class RoaCraftingPlotsProbe
    {
        [MenuItem("Realm of Ashes/Проверить плату участков станков")]
        public static void Run()
        {
            string root = Path.GetFullPath(Path.Combine(Application.dataPath, "../.."));
            JObject items = JObject.Parse(File.ReadAllText(Path.Combine(root, "data/kromka/items.json")));
            Require(RoaItemData.ApplyCatalog(items, out string itemError), "каталог предметов отклонён: " + itemError);
            JObject recipes = JObject.Parse(File.ReadAllText(Path.Combine(root, "data/kromka/field-recipes.json")));
            Require(RoaCraftingData.ApplyCatalog(recipes, out string recipeError), "каталог рецептов отклонён: " + recipeError);

            RoaCraftRecipe knife = RoaCraftingData.Recipes.FirstOrDefault(row => row.Id == "knifecraft");
            RoaCraftRecipe pistol = RoaCraftingData.Recipes.FirstOrDefault(row => row.Id == "pistolcraft");
            Require(knife != null && pistol != null, "в каталоге нет ножа или пистолета");
            int knifePrice = RoaItemData.BasePrice("knife");
            int pistolPrice = RoaItemData.BasePrice("pistol");

            try
            {
                RoaCraftingPlots.Clear();
                Require(knife.Fee == knife.BaseFee, "без участка комиссия не совпадает с рецептом");
                var t5Recipe = new RoaCraftRecipe { Station = "weapon_bench", Tier = 5 };
                Require(RoaCraftingPlots.TierAllows(t5Recipe), "авторский станок без участка потерял прежний доступ");
                RoaCraftingPlots.Apply(JObject.Parse("{'plots':[{'objectId':'tier_bench','station':'weapon_bench','buildingTier':1,'effects':{'craftMaxTier':1}}]}"));
                Require(!RoaCraftingPlots.TierAllows(t5Recipe), "новый T1 станок разрешил T5 рецепт");
                RoaCraftingPlots.Apply(JObject.Parse("{'plots':[{'objectId':'tier_bench','station':'weapon_bench','buildingTier':5,'effects':{'craftMaxTier':5}}]}"));
                Require(RoaCraftingPlots.TierAllows(t5Recipe), "T5 станок не открыл рецепт после улучшения");
                var refineT2 = new RoaCraftRecipe { Station = "tool_bench", Tier = 2, RequiredStationTier = 1 };
                var refineT3 = new RoaCraftRecipe { Station = "tool_bench", Tier = 3, RequiredStationTier = 2 };
                var toolT2 = new RoaCraftRecipe { Station = "tool_bench", Tier = 2 };
                RoaCraftingPlots.Apply(JObject.Parse("{'plots':[{'objectId':'refiner','station':'tool_bench','buildingTier':1,'effects':{'craftMaxTier':1}}]}"));
                Require(RoaCraftingPlots.TierAllows(refineT2), "T1 станок не открыл серверный рецепт переработки T2");
                Require(!RoaCraftingPlots.TierAllows(refineT3), "T1 станок пропустил два тира переработки");
                Require(!RoaCraftingPlots.TierAllows(toolT2), "T1 станок открыл инструмент T2");
                var metadata = (JObject)recipes.DeepClone();
                ((JObject)metadata["recipes"][0])["requiredStationTier"] = 2;
                Require(RoaCraftingData.ApplyCatalog(metadata, out string metadataError), "серверный DTO отклонён: " + metadataError);
                Require(RoaCraftingData.Recipes[0].StationTierRequirement == 2, "серверное требование не прочитано");
                ((JObject)metadata["recipes"][0])["requiredStationTier"] = 0;
                Require(!RoaCraftingData.ApplyCatalog(metadata, out _), "нулевое требование DTO принято");
                Require(RoaCraftingData.Recipes[0].StationTierRequirement == 2, "отказ частично заменил каталог");
                Require(RoaCraftingData.ApplyCatalog(recipes, out _), "старый каталог потерял совместимость");
                JObject tierPolicy = JObject.Parse(File.ReadAllText(Path.Combine(root, "data/kromka/building-tiers.json")));
                var upgrade = new JObject { ["ok"] = true, ["fromTier"] = 4, ["toTier"] = 5,
                    ["cost"] = tierPolicy["profiles"]["cityStation"]["costs"]["5"].DeepClone(),
                    ["effects"] = tierPolicy["profiles"]["cityStation"]["effects"][4].DeepClone() };
                string description = RoaBuildingTierUi.Upgrade(upgrade);
                Require(description.Contains("T4 → T5") && description.Contains("2500") && description.Contains("изделия до T5") && description.Contains("переработка сырья до T5"),
                    "окно улучшения не показывает фактическую цену и эффект");
                Require(!RoaBuildingTierUi.Effects(upgrade["effects"] as JObject).Contains("плата"), "неиспользуемая настройка выдана за действующий эффект");

                RoaCraftingPlots.Apply(JObject.Parse(
                    "{\"locationId\":\"scrapTown\",\"payout\":7,\"plots\":["
                    + "{\"plotId\":\"a\",\"objectId\":\"bench_weapon\",\"station\":\"weapon_bench\",\"leased\":true,\"mine\":false,\"feePct\":0.2},"
                    + "{\"plotId\":\"b\",\"objectId\":\"bench_tool\",\"station\":\"tool_bench\",\"leased\":false,\"mine\":false,\"feePct\":0.15}]}"));
                Require(RoaCraftingPlots.LastPayout == 7, "выплата участков не прочитана");
                Require(RoaCraftingPlots.ForObject("bench_tool")?["plotId"]?.ToString() == "b", "участок не находится по объекту");
                // 15 × 0,2 в double — 3,0000000000000004; плата всё равно 3, как на сервере.
                int expectedKnife = Math.Max(knife.BaseFee, (int)Math.Ceiling(Math.Round(knifePrice * 0.2d, 6)));
                Require(knife.Fee == expectedKnife, "плата гостя за нож " + knife.Fee + " вместо " + expectedKnife);
                int expectedPistol = Math.Max(pistol.BaseFee, (int)Math.Ceiling(Math.Round(pistolPrice * 0.2d, 6)));
                Require(pistol.Fee == expectedPistol, "плата гостя за пистолет " + pistol.Fee + " вместо " + expectedPistol);

                RoaCraftingPlots.Apply(JObject.Parse(
                    "{\"locationId\":\"scrapTown\",\"plots\":[{\"plotId\":\"a\",\"objectId\":\"bench_weapon\",\"station\":\"weapon_bench\",\"leased\":true,\"mine\":true,\"feePct\":0.2}]}"));
                Require(knife.Fee == 0, "арендатор платит за свой станок");

                RoaCraftingPlots.Apply(JObject.Parse(
                    "{\"locationId\":\"scrapTown\",\"plots\":[{\"plotId\":\"a\",\"objectId\":\"bench_weapon\",\"station\":\"weapon_bench\",\"leased\":false,\"mine\":false,\"feePct\":0}]}"));
                Require(knife.Fee == knife.BaseFee, "плата ниже комиссии рецепта");
                Debug.Log("RoaCraftingPlotsProbe: knife " + expectedKnife + ", pistol " + expectedPistol + "\nOK");
            }
            finally
            {
                RoaCraftingPlots.Clear();
            }
        }

        private static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException("RoaCraftingPlotsProbe: " + message);
        }
    }
}
#endif
