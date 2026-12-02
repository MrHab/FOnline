using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Net;
using UnityEngine;

namespace RealmOfAshes.Game
{
    /// <summary>
    /// Черновик персонажа для экрана создания (RoaAuthCanvas): пол, причёска и
    /// цвет волос, SPECIAL, навыки и перки. Создаёт и проверяет персонажа сервер.
    /// </summary>
    public sealed class RoaCharacterCreator
    {
        public const int MaxNameLength = 9;
        public const int MinNameLength = 3;
        public sealed class StatDef
        {
            public readonly string Id;
            public string Code;
            public string Name;
            public string Description;

            public StatDef(string id, string code, string name, string description)
            {
                Id = id;
                Code = code;
                Name = name;
                Description = description;
            }
        }

        public sealed class TraitDef
        {
            public readonly string Id;
            public string Name;
            public string Description;

            public TraitDef(string id, string name, string description)
            {
                Id = id;
                Name = name;
                Description = description;
            }
        }

        public struct DerivedStats
        {
            public int MaxHp;
            public int MaxAp;
            public float Speed;
            public int Carry;
            public int Hit;
            public int CriticalChance;
            public int VisionRadius;
            public int ResistAll;
            public int Sell;
            public int GatherBonus;
            public int LuckChecks;
        }

        public static int SpecialTotal { get; private set; } = 40;
        public static int SpecialMin { get; private set; } = 1;
        public static int SpecialMax { get; private set; } = 10;
        public static int MaxTaggedSkills { get; private set; } = 2;
        public static int MaxTraits { get; private set; } = 2;
        public static int CatalogVersion { get; private set; }

        public static readonly StatDef[] Stats =
        {
            new StatDef("str", "МЩ", "Мощь", "Формулы: переносимый вес = 30 + Мощь×8; штраф оружия −5.5 п.п. за каждую недостающую единицу Мощи; ближний урон +floor((Мощь−5)/2)."),
            new StatDef("per", "НБ", "Наблюдательность", "Формулы: меткость оружием +(Наблюдательность−5)×2.5 п.п.; обзор = clamp 6–16 клеток: round(5.5 + Наблюдательность×0.7). Влияет на боевые и технические базовые навыки."),
            new StatDef("end", "СТ", "Стойкость", "Формулы: HP = 55 + Стойкость×9 + уровни×12 + перки; сопротивление = round(Стойкость×0.7)%. Влияет на выживание и базовые навыки."),
            new StatDef("cha", "ВЛ", "Влияние", "Формулы: продажа +(Влияние−5)×4%; речь +(Влияние−5)×3.5 п.п.; награды квестов +(Влияние−5)×2%. Даёт базу речи и бартера."),
            new StatDef("int", "ИН", "Интеллект", "Формулы: терминалы +(Интеллект−5)×3 п.п.; лечение Доктором +(Интеллект−5)×2.5 п.п.; энергоурон +floor((Интеллект−5)/2). Даёт базу науки, ремонта и медицины."),
            new StatDef("agi", "РЕ", "Реакция", "Формулы: ОД = 5 + floor(Реакция/2) + Живчик; скорость = 4.35 + Реакция×0.13; взлом замков получает бонус от Реакции. Даёт базу оружейных и скрытных навыков."),
            new StatDef("luck", "ЧУ", "Чутьё", "Формулы: шанс критического выстрела = Чутьё%; крит удваивает сырой урон до брони; меткость +max(0, Чутьё−5)×0.6 п.п.; проверки чутья +max(0, Чутьё−5)×2.5 п.п.")
        };

        public static readonly TraitDef[] Traits =
        {
            new TraitDef("trainedEye", "Меткий глаз", "+6% к шансу попадания из огнестрельного оружия."),
            new TraitDef("bruiser", "Тяжёлый удар", "+18 HP и +2 урона в ближнем бою, но немного ниже скорость."),
            new TraitDef("scavengerStart", "Падальщик", "Существо, с которого падают трофеи, с шансом 25% оставляет на 1 больше."),
            new TraitDef("porterStart", "Носильщик", "+8 кг к переносимому весу."),
            new TraitDef("craftsmanStart", "Ремесленник", "+18 п.п. к шансу дополнительного ресурса при сборе."),
            new TraitDef("educatedStart", "Образованный", "+5 свободных очков навыков после создания персонажа.")
        };

        private static readonly Dictionary<string, int> QuickStartSpecial = new Dictionary<string, int>
        {
            ["str"] = 5, ["per"] = 7, ["end"] = 6, ["cha"] = 5,
            ["int"] = 5, ["agi"] = 7, ["luck"] = 5
        };
        private static string[] QuickStartSkills = { "lightWeapons", "stealth" };
        private static string[] QuickStartTraits = { "trainedEye", "scavengerStart" };

        public static bool ApplyCatalog(JObject catalog, out string error)
        {
            error = string.Empty;
            JArray statRows = catalog?["special"]?["stats"] as JArray;
            JArray traitRows = catalog?["startTraits"]?["items"] as JArray;
            if (statRows == null || statRows.Count != Stats.Length
                || traitRows == null || traitRows.Count != Traits.Length)
            {
                error = "Каталог содержит неверное число характеристик или стартовых перков.";
                return false;
            }
            var statsById = RowsById(statRows, out error);
            if (statsById == null) return false;
            var traitsById = RowsById(traitRows, out error);
            if (traitsById == null) return false;
            foreach (StatDef stat in Stats) if (!statsById.ContainsKey(stat.Id))
            {
                error = "Каталог не содержит характеристику " + stat.Id + ".";
                return false;
            }
            foreach (TraitDef trait in Traits) if (!traitsById.ContainsKey(trait.Id))
            {
                error = "Каталог не содержит стартовый перк " + trait.Id + ".";
                return false;
            }

            SpecialTotal = NonNegativeInt(catalog["special"]?["budget"], 40);
            SpecialMin = NonNegativeInt(catalog["special"]?["min"], 1);
            SpecialMax = Mathf.Max(SpecialMin, NonNegativeInt(catalog["special"]?["max"], 10));
            MaxTaggedSkills = NonNegativeInt(catalog["taggedSkills"]?["max"], 2);
            MaxTraits = NonNegativeInt(catalog["startTraits"]?["max"], 2);
            foreach (StatDef stat in Stats)
            {
                JObject row = statsById[stat.Id];
                stat.Code = CatalogText(row, "code", stat.Code);
                stat.Name = CatalogText(row, "name", stat.Name);
                stat.Description = CatalogText(row, "description", stat.Description);
            }
            foreach (TraitDef trait in Traits)
            {
                JObject row = traitsById[trait.Id];
                trait.Name = CatalogText(row, "name", trait.Name);
                trait.Description = CatalogText(row, "description", trait.Description);
            }

            JObject preset = catalog["quickStarts"]?.First as JObject;
            JObject presetSpecial = preset?["special"] as JObject;
            if (presetSpecial != null)
            {
                QuickStartSpecial.Clear();
                foreach (StatDef stat in Stats)
                    QuickStartSpecial[stat.Id] = NonNegativeInt(presetSpecial[stat.Id], 5);
                QuickStartSkills = StringArray(preset["taggedSkills"] as JArray);
                QuickStartTraits = StringArray(preset["traits"] as JArray);
            }
            CatalogVersion = NonNegativeInt(catalog["version"], CatalogVersion + 1);
            return true;
        }

        public static string StatName(string id)
        {
            StatDef stat = Array.Find(Stats, row => row.Id == id);
            return stat != null ? stat.Name : (id ?? string.Empty).ToUpperInvariant();
        }

        private static Dictionary<string, JObject> RowsById(JArray rows, out string error)
        {
            error = string.Empty;
            var output = new Dictionary<string, JObject>();
            foreach (JToken token in rows)
            {
                JObject row = token as JObject;
                string id = row?["id"]?.ToString() ?? string.Empty;
                if (string.IsNullOrEmpty(id) || output.ContainsKey(id))
                {
                    error = "В каталоге повторяется или отсутствует ID.";
                    return null;
                }
                output[id] = row;
            }
            return output;
        }

        private static string CatalogText(JObject row, string key, string fallback)
        {
            string value = row?[key]?.ToString()?.Trim();
            return string.IsNullOrEmpty(value) ? fallback : value;
        }

        private static int NonNegativeInt(JToken token, int fallback)
        {
            if (token == null || token.Type != JTokenType.Integer) return fallback;
            try
            {
                int? value = token.Value<int?>();
                return value.HasValue && value.Value >= 0 ? value.Value : fallback;
            }
            catch (Exception)
            {
                return fallback;
            }
        }

        private static string[] StringArray(JArray rows)
        {
            if (rows == null) return new string[0];
            var output = new List<string>();
            foreach (JToken row in rows)
            {
                string value = row?.ToString() ?? string.Empty;
                if (!string.IsNullOrEmpty(value) && !output.Contains(value)) output.Add(value);
            }
            return output.ToArray();
        }

        private static readonly string[] SexIds = { "male", "female" };
        private static readonly string[] SexLabels = { "Мужской", "Женский" };
        private static readonly string[] HairColorIds =
        {
            "hair_01", "hair_02", "hair_03", "hair_04",
            "hair_05", "hair_06", "hair_07", "hair_08"
        };
        private static readonly string[] HairColorLabels =
        {
            "Чёрный", "Тёмно-коричневый", "Каштановый", "Коричневый",
            "Светло-коричневый", "Русый", "Седой", "Рыжий"
        };

        private readonly Dictionary<string, int> _stats = new Dictionary<string, int>();
        private readonly List<string> _taggedSkills = new List<string>();
        private readonly List<string> _traits = new List<string>();
        private string _notice = string.Empty;

        public CharacterAppearance Appearance { get; private set; }

        // --- Фасад для канва-экрана создания (RoaAuthCanvas, шаг creator). ---
        public string Notice { get { return _notice; } }
        public string SexLabelText { get { return SexLabel(Appearance.Sex); } }
        public string HairLabelText { get { return HairLabel(Appearance.HairId); } }
        public string HairColorLabelText { get { return LabelFor(HairColorIds, HairColorLabels, Appearance.HairColorId); } }
        public bool HasSkill(string id) { return _taggedSkills.Contains(id); }
        public bool HasTrait(string id) { return _traits.Contains(id); }

        /// <summary>Цвет образца причёски — hex из CHARACTER_HAIR_COLOR_OPTIONS web.</summary>
        public static Color HairColorSwatch(string id)
        {
            string hex = id == "hair_01" ? "#1A1512" : id == "hair_02" ? "#2A1B16" : id == "hair_04" ? "#6B452A"
                : id == "hair_05" ? "#8A6040" : id == "hair_06" ? "#A27A4B" : id == "hair_07" ? "#7B7D76"
                : id == "hair_08" ? "#5B2922" : "#4B3023";
            return ColorUtility.TryParseHtmlString(hex, out Color parsed) ? parsed : new Color(0.294f, 0.188f, 0.137f);
        }
        public int PointsLeft { get { return SpecialTotal - SpecialSum; } }
        public int SpecialSum
        {
            get
            {
                int total = 0;
                foreach (StatDef stat in Stats) total += _stats[stat.Id];
                return total;
            }
        }
        public int SelectedSkillCount { get { return _taggedSkills.Count; } }
        public int SelectedTraitCount { get { return _traits.Count; } }
        public string[] TaggedSkills { get { return _taggedSkills.ToArray(); } }
        public string[] SelectedTraits { get { return _traits.ToArray(); } }

        public RoaCharacterCreator()
        {
            Reset();
        }

        public void Reset()
        {
            _stats.Clear();
            foreach (StatDef stat in Stats) _stats[stat.Id] = 5;
            _taggedSkills.Clear();
            _traits.Clear();
            Appearance = DefaultAppearance("male");
            _notice = string.Empty;
        }

        /// <summary>
        /// Шаблон быстрого старта — prepareQuickStartCharacter web (08:585):
        /// SPECIAL 5/7/6/5/5/7/5, навыки lightWeapons + stealth, черты
        /// trainedEye + scavengerStart, внешность по умолчанию (male).
        /// </summary>
        public void PrepareQuickStart()
        {
            Reset();
            foreach (StatDef stat in Stats)
                if (QuickStartSpecial.TryGetValue(stat.Id, out int value))
                    _stats[stat.Id] = Mathf.Clamp(value, SpecialMin, SpecialMax);
            foreach (string id in QuickStartSkills) ToggleSkill(id);
            foreach (string id in QuickStartTraits) ToggleTrait(id);
        }

        /// <summary>Deterministic valid draft used only by the opt-in debug auto-login flow.</summary>
        public void PrepareAutomaticDefault()
        {
            Reset();
            foreach (string id in new[] { "per", "end", "int", "agi", "luck" }) AdjustStat(id, 1);
            ToggleSkill("lightWeapons");
            ToggleTrait("trainedEye");
        }

        public int Stat(string id)
        {
            int value;
            return id != null && _stats.TryGetValue(id, out value) ? value : 5;
        }

        public bool AdjustStat(string id, int delta)
        {
            int value;
            if (!_stats.TryGetValue(id ?? string.Empty, out value) || delta == 0) return false;
            int step = delta > 0 ? 1 : -1;
            if (step > 0 && (PointsLeft <= 0 || value >= SpecialMax)) return false;
            if (step < 0 && value <= SpecialMin) return false;
            _stats[id] = value + step;
            _notice = string.Empty;
            return true;
        }

        public bool ToggleSkill(string id)
        {
            if (RoaProgressionData.FindSkill(id) == null) return false;
            if (_taggedSkills.Remove(id)) return true;
            if (_taggedSkills.Count >= MaxTaggedSkills)
            {
                _notice = "Можно выбрать не больше двух профильных навыков.";
                return false;
            }
            _taggedSkills.Add(id);
            _notice = string.Empty;
            return true;
        }

        public bool ToggleTrait(string id)
        {
            if (Array.Find(Traits, row => row.Id == id) == null) return false;
            if (_traits.Remove(id)) return true;
            if (_traits.Count >= MaxTraits)
            {
                _notice = "Можно выбрать не больше двух стартовых перков.";
                return false;
            }
            _traits.Add(id);
            _notice = string.Empty;
            return true;
        }

        public void SetSex(string sex)
        {
            string normalized = sex == "female" ? "female" : "male";
            if (Appearance != null && Appearance.Sex == normalized) return;
            string color = Appearance != null ? Appearance.HairColorId : "hair_03";
            Appearance = DefaultAppearance(normalized);
            Appearance.HairColorId = color;
        }

        public CharacterSpecial BuildSpecial()
        {
            return new CharacterSpecial
            {
                Strength = Stat("str"),
                Perception = Stat("per"),
                Endurance = Stat("end"),
                Charisma = Stat("cha"),
                Intelligence = Stat("int"),
                Agility = Stat("agi"),
                Luck = Stat("luck")
            };
        }

        public bool Ready(string name)
        {
            return SpecialSum == SpecialTotal
                && !string.IsNullOrWhiteSpace(name)
                && name.Trim().Length >= MinNameLength
                && name.Trim().Length <= MaxNameLength
                && _taggedSkills.Count >= 1 && _taggedSkills.Count <= MaxTaggedSkills
                && _traits.Count >= 1 && _traits.Count <= MaxTraits
                && AppearanceIsValid(Appearance);
        }

        public DerivedStats Derived()
        {
            int str = Stat("str");
            int per = Stat("per");
            int end = Stat("end");
            int cha = Stat("cha");
            int intelligence = Stat("int");
            int agi = Stat("agi");
            int luck = Stat("luck");
            bool bruiser = _traits.Contains("bruiser");
            bool trainedEye = _traits.Contains("trainedEye");
            bool porter = _traits.Contains("porterStart");
            bool craftsman = _traits.Contains("craftsmanStart");
            return new DerivedStats
            {
                MaxHp = 55 + end * 9 + (bruiser ? 18 : 0),
                MaxAp = Mathf.Max(5, 5 + Mathf.FloorToInt(agi / 2f)),
                Speed = 4.35f + agi * 0.13f - (bruiser ? 0.18f : 0f),
                Carry = (int)RoaItemData.CarryCapacity(str, false, porter),
                Hit = JsRound((per - 5) * 2.5f + (trainedEye ? 6f : 0f)),
                CriticalChance = Mathf.Clamp(luck, 1, 15),
                VisionRadius = Mathf.Clamp(Mathf.FloorToInt(5.5f + per * 0.7f + 0.5f), 6, 16),
                ResistAll = Mathf.Max(0, JsRound(end * 0.7f)),
                Sell = JsRound((cha - 5) * 4f),
                // Прибавка к шансу второго ресурса при сборе: src/server/harvest-bonus.js.
                GatherBonus = JsRound(Mathf.Max(0, intelligence - 5) * 2.5f + Mathf.Max(0, luck - 5)
                                      + (craftsman ? 18f : 0f)),
                LuckChecks = JsRound(Mathf.Max(0, luck - 5) * 2.5f)
            };
        }

        public static bool AppearanceIsValid(CharacterAppearance appearance)
        {
            if (appearance == null) return false;
            bool sex = appearance.Sex == "male" || appearance.Sex == "female";
            bool hair = Array.IndexOf(HairIds(appearance.Sex), appearance.HairId) >= 0;
            bool color = Array.IndexOf(HairColorIds, appearance.HairColorId) >= 0;
            return appearance.Schema == "realm.character-appearance.v1"
                && appearance.SkinToneId == "skin_03"
                && sex && hair && color;
        }

        public int SkillBasePercent(string id, bool tagged)
        {
            int str = Stat("str");
            int per = Stat("per");
            int end = Stat("end");
            int cha = Stat("cha");
            int intelligence = Stat("int");
            int agi = Stat("agi");
            int luck = Stat("luck");
            int raw;
            switch (id)
            {
                case "lightWeapons": raw = 15 + agi * 2 + per; break;
                case "heavyWeapons": raw = 10 + str * 2 + end; break;
                case "energyWeapons": raw = 10 + intelligence * 2 + per; break;
                case "throwing": raw = 10 + agi * 2 + str; break;
                case "melee": raw = 15 + str * 2 + agi; break;
                case "unarmed": raw = 15 + str + agi + end; break;
                case "doctor": raw = 10 + intelligence * 2 + per; break;
                case "firstAid": raw = 12 + intelligence + per + end; break;
                case "stealth": raw = 10 + agi * 2 + luck; break;
                case "lockpick": raw = 10 + agi * 2 + per; break;
                case "traps": raw = 10 + per + agi + intelligence; break;
                case "science": raw = 10 + intelligence * 3; break;
                case "repair": raw = 10 + intelligence * 2 + per; break;
                case "speech": raw = 10 + cha * 3; break;
                case "barter": raw = 10 + cha * 2 + intelligence; break;
                default: raw = 20; break;
            }
            int baseValue = Mathf.Clamp(raw, 20, 45);
            return Mathf.Min(50, baseValue + (tagged ? 5 : 0));
        }

        public string ReadinessHint(string name)
        {
            if (PointsLeft != 0) return "Распределите ещё " + PointsLeft + " очк. характеристик.";
            if (string.IsNullOrWhiteSpace(name) || name.Trim().Length < MinNameLength)
                return "Введите имя минимум из " + MinNameLength + " символов.";
            if (name.Trim().Length > MaxNameLength)
                return "Имя: не более " + MaxNameLength + " символов.";
            if (_taggedSkills.Count == 0) return "Выберите хотя бы один профильный навык.";
            if (_traits.Count == 0) return "Выберите хотя бы один стартовый перк.";
            return AppearanceIsValid(Appearance) ? string.Empty : "Завершите выбор внешности.";
        }

        public void CycleSex(int offset)
        {
            int index = IndexOf(SexIds, Appearance.Sex);
            SetSex(SexIds[Wrap(index + offset, SexIds.Length)]);
        }

        public void CycleHair(int offset)
        {
            string[] ids = HairIds(Appearance.Sex);
            Appearance.HairId = Cycle(ids, Appearance.HairId, offset);
        }

        public void CycleHairColor(int offset)
        {
            Appearance.HairColorId = Cycle(HairColorIds, Appearance.HairColorId, offset);
        }

        private static CharacterAppearance DefaultAppearance(string sex)
        {
            bool female = sex == "female";
            return new CharacterAppearance
            {
                Sex = female ? "female" : "male",
                HairId = female ? "tied_back" : "short_crop",
                HairColorId = "hair_03"
            };
        }

        private static string[] HairIds(string sex)
        {
            return sex == "female"
                ? new[] { "shaved", "tied_back" }
                : new[] { "shaved", "short_crop" };
        }

        private static string HairLabel(string id)
        {
            if (id == "shaved") return "Без волос";
            if (id == "tied_back") return "Собранная";
            return "Короткая";
        }

        private static string SexLabel(string id)
        {
            return LabelFor(SexIds, SexLabels, id);
        }

        private static string LabelFor(string[] ids, string[] labels, string id)
        {
            int index = IndexOf(ids, id);
            return index >= 0 && index < labels.Length ? labels[index] : id;
        }

        private static string Cycle(string[] ids, string current, int offset)
        {
            int index = IndexOf(ids, current);
            return ids[Wrap(index + offset, ids.Length)];
        }

        private static int IndexOf(string[] values, string value)
        {
            int index = Array.IndexOf(values, value);
            return index >= 0 ? index : 0;
        }

        private static int Wrap(int value, int count)
        {
            value %= count;
            return value < 0 ? value + count : value;
        }

        private static int JsRound(float value)
        {
            return Mathf.FloorToInt(value + 0.5f);
        }

    }
}
