using System;
using System.Collections.Generic;
using System.Globalization;
using Newtonsoft.Json.Linq;

namespace RealmOfAshes.Game
{
    /// <summary>Presentation of server-authored food; gameplay bonuses are applied by the server.</summary>
    public static class RoaFoodData
    {
        private static readonly CultureInfo Ru = CultureInfo.GetCultureInfo("ru-RU");

        public static bool IsMeal(string id)
        {
            return RoaItemData.CulinaryRole(id) == "meal" && RoaItemData.Food(id) != null;
        }

        public static string Effects(JObject effects)
        {
            if (effects == null) return string.Empty;
            var rows = new List<string>();
            Add(rows, effects, "moveSpeedPct", "скорость", "%");
            Add(rows, effects, "carryKg", "груз", " кг");
            Add(rows, effects, "perception", "наблюдательность", "");
            Add(rows, effects, "physicalResist", "физ. защита", " п.п.", 100);
            Add(rows, effects, "toxicResist", "защита от токсинов", " п.п.", 100);
            Add(rows, effects, "apRegenPct", "восстановление ОД", "%");
            Add(rows, effects, "healthRegenPerSec", "регенерация", " HP/с");
            return string.Join(" · ", rows);
        }

        public static string Stats(string id)
        {
            JObject food = RoaItemData.Food(id);
            if (food == null) return string.Empty;
            int duration = Math.Max(0, food["durationSeconds"]?.ToObject<int?>() ?? 0);
            double heal = food["heal"]?.ToObject<double?>() ?? 0;
            string effects = Effects(food["effects"] as JObject);
            return "T" + RoaItemData.Tier(id) + " · восстановление " + Number(heal) + " HP"
                + (string.IsNullOrEmpty(effects) ? string.Empty : " · " + effects)
                + " · эффект " + Clock(duration) + " · заменяет предыдущее блюдо"
                + " · повторный приём через 30 с · Вес " + Number(RoaItemData.Weight(id)) + " кг";
        }

        public static int RemainingSeconds(JObject self, double nowMs)
        {
            if (!(self?["foodBuff"] is JObject buff) || string.IsNullOrEmpty(buff["itemId"]?.ToString())) return 0;
            double expires = buff["expiresAt"]?.ToObject<double?>() ?? 0;
            return (int)Math.Min(int.MaxValue, Math.Max(0, Math.Ceiling((expires - nowMs) / 1000)));
        }

        public static string Clock(int seconds)
        {
            seconds = Math.Max(0, seconds);
            return seconds / 60 + ":" + (seconds % 60).ToString("00");
        }

        private static string Number(double value) => value.ToString("0.##", Ru);

        private static void Add(List<string> rows, JObject effects, string key, string caption,
            string suffix, double scale = 1)
        {
            double value = (effects[key]?.ToObject<double?>() ?? 0) * scale;
            if (Math.Abs(value) < .00001) return;
            rows.Add(caption + " " + (value > 0 ? "+" : string.Empty) + Number(value) + suffix);
        }
    }
}
