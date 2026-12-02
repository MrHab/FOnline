using System.Collections.Generic;
using Newtonsoft.Json.Linq;

namespace RealmOfAshes.Game
{
    public static class RoaBuildingTierUi
    {
        public static string Cost(JObject cost)
        {
            var rows = new List<string>();
            if (cost != null) foreach (JProperty row in cost.Properties())
                rows.Add((row.Name == "silver" ? "марки" : RoaItemData.Name(row.Name)) + " ×" + row.Value);
            return string.Join(", ", rows);
        }

        public static string Effects(JObject effects)
        {
            var rows = new List<string>();
            if (effects == null) return string.Empty;
            foreach (JProperty row in effects.Properties())
            {
                double value = row.Value.Value<double>();
                switch (row.Name)
                {
                    case "craftMaxTier": rows.Add("изделия до T" + value + " · переработка сырья до T" + System.Math.Min(5, value + 1)); break;
                    case "jobSpeed": rows.Add("скорость ×" + value.ToString("0.##")); break;
                    case "supportJobSpeed": if (value > 1) rows.Add("поддержка работ +" + ((value - 1) * 100).ToString("0.#") + "% (суммарно до 10%)"); break;
                    case "energyOutputMultiplier": rows.Add("баланс энергии ×" + value.ToString("0.##")); break;
                    case "waterOutputMultiplier": rows.Add("баланс воды ×" + value.ToString("0.##")); break;
                    case "storageCapacity": if (value > 0) rows.Add("склад +" + value); break;
                    case "objectCapacity": if (value > 0) rows.Add("постройки +" + value); break;
                    case "queueCapacity": if (value > 0) rows.Add("очередь +" + value); break;
                    case "defenseMultiplier": rows.Add("защита ×" + value.ToString("0.##")); break;
                    case "productionMultiplier": rows.Add("выпуск ×" + value.ToString("0.##")); break;
                }
            }
            return string.Join(" · ", rows);
        }

        public static string Upgrade(JObject quote)
        {
            return quote?["ok"]?.Value<bool>() == true
                ? "T" + quote["fromTier"] + " → T" + quote["toTier"] + ": " + Cost(quote["cost"] as JObject)
                    + "\nПосле улучшения: " + Effects(quote["effects"] as JObject)
                : "Достигнут T5";
        }
    }
}
