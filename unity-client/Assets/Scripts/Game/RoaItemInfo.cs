using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;

namespace RealmOfAshes.Game
{
    /// <summary>
    /// Описания и строки характеристик предметов — desc/itemStatLine прежнего
    /// браузерного клиента (ITEMS, itemStatLine). Таблица была сгенерирована из
    /// его каталога; клиент и генератор удалены, строки правятся здесь.
    /// Динамические части (магазин, состояние, ОД лечения) добавляет вызывающий.
    /// </summary>
    public static class RoaItemInfo
    {
        public sealed class Row
        {
            public readonly string Type, Desc, Stat;
            public readonly int Hands;
            public readonly bool HasAmmo, Usable;
            public Row(string type, string desc, string stat, int hands, bool hasAmmo, bool usable) { Type = type; Desc = desc; Stat = stat; Hands = hands; HasAmmo = hasAmmo; Usable = usable; }
        }

        private static readonly Dictionary<string, Row> Rows = new Dictionary<string, Row>
        {
            { "culinaryHerbs", new Row("Ингредиент", "Растительное сырьё для кулинарии, химикатов и медикаментов. Собирается вместе с волокном.", "Вес 0,1 кг", 1, false, false) },
            { "pistol", new Row("Оружие", "Лёгкое одноручное оружие. Два пистолета открывают поочерёдный огонь и режим «Парный залп».", "Урон 18-26 · тип баллистический · одноручное · дальность 12 · режимы: одиночный/прицельный · треб. Сила 2 · навык: Лёгкое оружие · Вес 1,5 кг", 1, true, false) },
            { "revolver", new Row("Оружие", "Кустарный барабанник под 9мм. Шесть камор, честный бой на средней дистанции.", "Урон 22-32 · тип баллистический · одноручное · дальность 14 · режимы: одиночный/прицельный · треб. Сила 3 · навык: Лёгкое оружие · Вес 2,0 кг", 1, true, false) },
            { "sawedOffShotgun", new Row("Оружие", "Спиленная двустволка. Два заряда дроби в упор — и разговор окончен.", "Урон 30-44 · тип баллистический · одноручное · дальность 7 · режимы: одиночный/прицельный · треб. Сила 4 · навык: Лёгкое оружие · Вес 2,4 кг", 1, true, false) },
            { "smg", new Row("Оружие", "Трещотка из гнутого листа и трубы. Двуручное автоматическое оружие под 9мм.", "Урон 12-17 · тип баллистический · двуручное · дальность 14 · режимы: одиночный/прицельный/авто · треб. Сила 4 · навык: Лёгкое оружие · Вес 3,2 кг", 2, true, false) },
            { "rifle", new Row("Оружие", "Двуручное лёгкое оружие большой дальности. Режимы: одиночный и прицельный.", "Урон 28-40 · тип баллистический · двуручное · дальность 24 · режимы: одиночный/прицельный · треб. Сила 4 · навык: Лёгкое оружие · Вес 4,0 кг", 2, true, false) },
            { "assaultRifle", new Row("Оружие", "Двуручное автоматическое лёгкое оружие под .223. Режимы: одиночный, прицельный и автоматический. Автоматический режим стреляет одиночными пулями при удержании кнопки.", "Урон 13-19 · тип баллистический · двуручное · дальность 18 · режимы: одиночный/прицельный/авто · треб. Сила 5 · навык: Лёгкое оружие · Вес 4,8 кг", 2, true, false) },
            { "machineGun", new Row("Оружие", "Двуручное тяжёлое автоматическое оружие. Автоматический режим стреляет одиночными пулями при удержании кнопки. Требует высокой Силы.", "Урон 12-18 · тип баллистический · двуручное · дальность 20 · режимы: одиночный/прицельный/авто · треб. Сила 7 · навык: Тяжёлое оружие · Вес 8,8 кг", 2, true, false) },
            { "laserPistol", new Row("Оружие", "Одноручное энергетическое оружие. Два пистолета открывают поочерёдный огонь и режим «Парный залп». Может перегреться или дать сбой.", "Урон 22-32 · тип энергетический · одноручное · дальность 16 · режимы: одиночный/прицельный · треб. Сила 3 · навык: Энергетическое · Вес 2,2 кг", 1, true, false) },
            { "flamethrower", new Row("Оружие", "Двуручное тяжёлое оружие ближнего боя. Наносит огненный урон струёй, поддерживает автоматический режим. Использует напалм.", "Урон 14-22 · тип огненный · двуручное · дальность 8 · режимы: одиночный/прицельный/авто · треб. Сила 6 · навык: Тяжёлое оружие · Вес 7,4 кг", 2, true, false) },
            { "plasmaRifle", new Row("Оружие", "Мощное двуручное энергетическое ружьё. Тяжёлое, точное и опасное.", "Урон 32-48 · тип энергетический · двуручное · дальность 18 · режимы: одиночный/прицельный · треб. Сила 5 · навык: Энергетическое · Вес 5,1 кг", 2, true, false) },
            { "shotgun", new Row("Оружие", "Двуручное оружие для ближней и средней дистанции. Стреляет дробовым зарядом.", "Урон 26-40 · тип баллистический · двуручное · дальность 11 · режимы: одиночный/прицельный · треб. Сила 5 · навык: Лёгкое оружие · Вес 4,2 кг", 2, true, false) },
            { "rocketLauncher", new Row("Оружие", "Двуручное тяжёлое оружие с взрывным уроном по области. Взрыв задевает всех в радиусе, включая стрелка.", "Урон 54-78 · тип взрывной · двуручное · дальность 22 · режимы: одиночный/прицельный · треб. Сила 7 · навык: Тяжёлое оружие · Вес 9,6 кг", 2, true, false) },
            { "knife", new Row("Оружие", "Одноручное оружие ближнего боя. Не требует патронов.", "Урон 9-15 · тип баллистический · одноручное · дальность 2.1 · без патронов · треб. Сила 1 · навык: Ближний бой · Вес 0,5 кг", 1, false, false) },
            { "fists", new Row("Оружие", "Без оружия. Низкий урон, но всегда доступно.", "Урон 2-4 · тип баллистический · одноручное · дальность 1.35 · без патронов · треб. Сила 1 · навык: Без оружия · Вес 0,0 кг", 1, false, false) },
            { "leather", new Row("Броня", "Лёгкая броня. Немного защищает от баллистического урона: слабые удары, укусы, ножи, когти.", "Защита: баллистический 8% / порог 1 · огненный 3% · без слабостей · Вес 3,0 кг", 1, false, false) },
            { "metalArmor", new Row("Броня", "Металлическая броня. Защищает от баллистического урона и частично от взрывного.", "Защита: баллистический 16% / порог 2 · взрывной 6% / порог 1 · огненный 8% · без слабостей · Вес 7,5 кг", 1, false, false) },
            { "ballisticVest", new Row("Броня", "Бронежилет. Хорошо защищает от баллистического урона и немного от взрывного.", "Защита: баллистический 26% / порог 4 · взрывной 5% · без слабостей · Вес 5,5 кг", 1, false, false) },
            { "combatArmor", new Row("Броня", "Боевая броня. Защищает от нескольких типов урона, но не имеет искусственных слабостей.", "Защита: баллистический 28% / порог 4 · взрывной 14% / порог 1 · энергетический 10% / порог 1 · огненный 12% / порог 1 · радиационный 4% · токсичный 4% · без слабостей · Вес 9,0 кг", 1, false, false) },
            { "hazmatSuit", new Row("Броня", "Костюм химзащиты. Защищает от токсичного и радиационного урона.", "Защита: энергетический 4% · огненный 18% / порог 1 · радиационный 32% / порог 2 · токсичный 38% / порог 2 · без слабостей · Вес 4,2 кг", 1, false, false) },
            { "heavyArmor", new Row("Броня", "Тяжёлая броня. Хорошо защищает от баллистического и взрывного урона, частично от энергетического.", "Защита: баллистический 34% / порог 6 · взрывной 22% / порог 3 · энергетический 12% / порог 1 · огненный 18% / порог 2 · без слабостей · Вес 14,0 кг", 1, false, false) },
            { "energySuit", new Row("Броня", "Энергозащитный костюм. Защищает от энергетического и радиационного урона.", "Защита: энергетический 30% / порог 3 · огненный 10% / порог 1 · радиационный 16% / порог 1 · без слабостей · Вес 6,8 кг", 1, false, false) },
            { "preWarHelmet", new Row("helmet", "Армейский шлем старого мира: оливковая эмаль, визор, связь в наушнике. Такие больше не делают.", "Почти не защищает · Вес 2,6 кг", 1, false, false) },
            { "weldedHelmet", new Row("helmet", "Купол из четырёх листов, сваренных крестом. Проволока вместо ремня, ржавчина вместо краски — но голову держит.", "Почти не защищает · Вес 2,4 кг", 1, false, false) },
            { "helmet", new Row("helmet", "Защита головы. Небольшая баллистическая защита.", "Защита: баллистический 5% / порог 1 · без слабостей · Вес 2,0 кг", 1, false, false) },
            { "tacticalHelmet", new Row("helmet", "Современный шлем с закрытым визором. Лучше держит осколки и пули.", "Защита: баллистический 9% / порог 1 · взрывной 3% / порог 1 · огненный 2% · без слабостей · Вес 1,9 кг", 1, false, false) },
            { "assaultHelmet", new Row("helmet", "Тяжёлый шлем с усиленной лицевой частью.", "Защита: баллистический 12% / порог 2 · взрывной 5% / порог 1 · энергетический 3% · огненный 5% · без слабостей · Вес 2,8 кг", 1, false, false) },
            { "boots", new Row("boots", "Уверенный шаг по пустоши.", "Скорость +0.22 · Вес 1,5 кг", 1, false, false) },
            { "scoutBoots", new Row("boots", "Лёгкая обувь для быстрого передвижения.", "Скорость +0.34 · Вес 1,1 кг", 1, false, false) },
            { "assaultBoots", new Row("boots", "Армейская обувь с композитными накладками и полимерной защитой. Пара к штурмовому шлему.", "Скорость +0.12 · Вес 2,6 кг", 1, false, false) },
            { "reinforcedBoots", new Row("boots", "Тяжёлая обувь с защитными накладками.", "Скорость +0.14 · Вес 2,2 кг", 1, false, false) },
            { "backpack", new Row("backpack", "Позволяет носить больше добычи.", "Вес 1,2 кг", 1, false, false) },
            { "ammo9", new Row("Патроны", "Боеприпасы для 9mm пистолета.", "Вес 0,0 кг", 1, false, true) },
            { "ammo556", new Row("Патроны", "Боеприпасы для винтовки, автомата и пулемёта.", "Вес 0,0 кг", 1, false, true) },
            { "energyCell", new Row("Патроны", "Боеприпасы для энергетического оружия.", "Вес 0,0 кг", 1, false, true) },
            { "napalm", new Row("Патроны", "Густая горючая смесь для огнемёта.", "Вес 0,1 кг", 1, false, true) },
            { "shotgunShell", new Row("Патроны", "Боеприпасы для дробовика.", "Вес 0,1 кг", 1, false, true) },
            { "rocketAmmo", new Row("Патроны", "Боеприпас для ракетницы. Даёт взрывной урон по области.", "Вес 0,9 кг", 1, false, true) },
            { "medkit", new Row("Расходник", "Первая помощь: восстанавливает 35 HP. Не лечит переломы, контузию и инфекцию.", "Первая помощь +35 HP · Вес 0,6 кг", 1, false, true) },
            { "stim", new Row("Расходник", "Восстанавливает 18 HP и ускоряет восстановление ОД на 20% на 10 секунд. Роса продлевает эффект до 12 секунд. Повторное применение обновляет срок, но не складывает бонусы.", "Первая помощь +18 HP · ОД +20% на 10 с · Вес 0,2 кг", 1, false, true) },
            { "doctorBag", new Row("Расходник", "Лечит перелом руки, перелом ноги или контузию. Шанс зависит от навыка Доктор.", "Доктор · Вес 0,9 кг", 1, false, true) },
            { "antibiotics", new Row("Расходник", "Лечат инфекцию.", "Лекарство от инфекции · Вес 0,2 кг", 1, false, true) },
            { "ore", new Row("Материал", "Сырьё для крафта деталей, патронов и снаряжения.", "Вес 2,0 кг", 1, false, false) },
            { "wood", new Row("Материал", "Сырьё для крафта ремкомплектов, патронов и снаряжения.", "Вес 1,2 кг", 1, false, false) },
            { "oil", new Row("Материал", "Густая нефть из старых насосов. Нужна для топлива, огнемётов и производства.", "Вес 1,5 кг", 1, false, false) },
            { "chemicals", new Row("Материал", "Реактивы, кислоты и растворители для медицины, напалма и электроники.", "Вес 0,5 кг", 1, false, false) },
            { "medicine", new Row("Материал", "Бинты, порошки и лекарственные компоненты для медицинского производства.", "Вес 0,4 кг", 1, false, false) },
            { "electronics", new Row("Материал", "Платы, реле и исправные детали для энергооружия и сложного ремонта.", "Вес 0,6 кг", 1, false, false) },
            { "food", new Row("Расходник", "Восстанавливает 10 HP. Роса на поясе блокирует лечение едой; при отказе пища не расходуется.", "+10 HP · 1 ОД · Вес 0,7 кг", 1, false, true) },
            { "weaponParts", new Row("Материал", "Стволы, затворы и механизмы: для сборки оружия и полевого ремонта без ремкомплекта.", "Вес 0,9 кг", 1, false, false) },
            { "bioReagent", new Row("Материал", "Биологический реагент из заражённых секций лаборатории «Росток».", "", 1, false, false) },
            { "circuitModule", new Row("Материал", "Уцелевший электронный модуль из энергетических контуров лаборатории «Цепь».", "", 1, false, false) },
            { "alloyPlate", new Row("Материал", "Плотная пластина промышленного сплава из лаборатории «Сплав».", "", 1, false, false) },
            { "spectrumSample", new Row("Материал", "Лабораторная проба спектрально активного вещества из лаборатории «Спектр».", "", 1, false, false) },
            { "stabilizerCatalyst", new Row("Материал", "Катализатор стабилизации из аномальных секций лаборатории «Спектр».", "", 1, false, false) },
            { "artifactDetectorMk1", new Row("Детектор", "Базовый детектор сигнализирует о близком артефакте и позволяет найти его вблизи.", "Дальность сигнала: 12 м · обнаружение: 3 м · тип и тир до подбора не определяет", 1, false, false) },
            { "artifactDetectorMk2", new Row("Детектор", "Улучшенный детектор с большей дальностью и подсказкой о тире находки.", "Дальность сигнала: 18 м · обнаружение: 5 м · подсказывает тир · тип до подбора не определяет", 1, false, false) },
            { "artifactDetectorMk3", new Row("Детектор", "Продвинутый детектор определяет тип артефакта ещё до подбора.", "Дальность сигнала: 24 м · обнаружение: 7 м · определяет тип и подсказывает тир", 1, false, false) },
            { "artifactBelt2", new Row("Снаряжение", "Пояс-контейнер для ношения двух артефактов.", "Ячеек артефактов: 2", 1, false, false) },
            { "artifactBelt3", new Row("Снаряжение", "Пояс-контейнер для ношения трёх артефактов.", "Ячеек артефактов: 3", 1, false, false) },
            { "artifactBelt4", new Row("Снаряжение", "Пояс-контейнер для ношения четырёх артефактов.", "Ячеек артефактов: 4", 1, false, false) },
            { "artifactContainer", new Row("Снаряжение", "Свинцовый контейнер для хранения и переноски артефактов.", "", 1, false, false) },
            { "radioprotector", new Row("Расходник", "На 5 минут уменьшает поступление радиации на 30%.", "", 1, false, true) },
            { "sorbent", new Row("Расходник", "Выводит до 100 рад за 20 секунд.", "", 1, false, true) },
            { "strongAntirad", new Row("Расходник", "Сразу выводит 150 рад; перезарядка 3 минуты.", "", 1, false, true) },
            { "silver", new Row("Валюта", "Местная валюта.", "Вес 0,0 кг", 1, false, false) },
            { "trophy", new Row("Трофей", "Добыча с редкого противника.", "Вес 0,5 кг", 1, false, false) },
            { "pickaxe", new Row("Инструмент", "Двуручный инструмент для добычи железной руды. В бою работает как тяжёлое оружие ближнего боя.", "Урон 13-21 · тип баллистический · двуручное · дальность 2 · без патронов · треб. Сила 4 · навык: Ближний бой · добыча: руда · Вес 3,0 кг", 2, false, false) },
            { "axe", new Row("Инструмент", "Двуручный инструмент для заготовки древесины. В бою работает как оружие ближнего боя.", "Урон 11-19 · тип баллистический · двуручное · дальность 2.1 · без патронов · треб. Сила 3 · навык: Ближний бой · добыча: древесина · Вес 2,5 кг", 2, false, false) },
            { "handPump", new Row("Инструмент", "Двуручный инструмент для откачки воды и нефти. В бою работает как короткое тяжёлое оружие ближнего боя.", "Урон 7-12 · тип баллистический · двуручное · дальность 1.8 · без патронов · треб. Сила 3 · навык: Ближний бой · добыча: вода/нефть · Вес 2,7 кг", 2, false, false) },
            { "repairKit", new Row("Расходник", "Позволяет починить оружие, броню или инструмент.", "Ремонт +40% · Вес 1,5 кг", 1, false, true) }
        };

        // Транспорт: описание по виду, цифры — из серверного каталога транспорта.
        private static readonly Dictionary<string, string> VehicleDescriptions = new Dictionary<string, string>
        {
            { "moped", "Дешёвый мопед для первых вылазок: быстрее бега, лёгкий на руль, багажник на пару мешков." },
            { "motorcycle", "Армейский мотоцикл с оппозитником — самый быстрый транспорт Кромки, груза берёт немного." },
            { "pickup", "Пикап: середина между скоростью и грузом, кузов увозит добычу целой вылазки." },
            { "truck", "Армейский грузовик: медленный и неповоротливый, зато кузов под кунгом вмещает больше всех." }
        };

        private static Row VehicleRow(string id)
        {
            string kind = RoaVehicleCatalog.Kind(id);
            VehicleDescriptions.TryGetValue(kind, out string lead);
            string description = RoaItemData.Description(id);
            if (string.IsNullOrEmpty(description))
                description = lead + " Наденьте в слот «Транспорт»: B (на телефоне — кнопка «ЕХАТЬ») вызывает его и отпускает."
                    + " За рулём не стреляют, а удар, оглушение или аномалия высаживают.";
            CultureInfo ru = CultureInfo.GetCultureInfo("ru-RU");
            string stat;
            if (RoaVehicleCatalog.TryGetStats(id, out RoaVehicleCatalog.Stats stats))
            {
                stat = "Тир " + stats.Tier + " · скорость " + stats.Speed.ToString("0.#", ru) + " м/с"
                    + " · груз +" + stats.CarryKg.ToString("0", ru) + " кг"
                    + " · разворот " + stats.TurnFullDeg.ToString("0", ru) + "°/с на ходу";
            }
            else
            {
                stat = "Характеристики придут с сервера";
            }
            return new Row("Транспорт", description, stat + " · не носится в рюкзаке · Вес 0,0 кг", 1, false, false);
        }

        public static Row Get(string itemOrRuntimeId)
        {
            string id = RoaArmorData.BaseId(itemOrRuntimeId ?? string.Empty);
            if (RoaFoodData.IsMeal(id))
                return new Row("Блюдо", RoaItemData.Description(id), RoaFoodData.Stats(id), 1, false, true);
            string culinaryRole = RoaItemData.CulinaryRole(id);
            if (culinaryRole == "trophy" || culinaryRole == "herbs")
                return new Row(culinaryRole == "trophy" ? "Трофей для кулинарии" : "Кулинарный ресурс",
                    RoaItemData.Description(id), "T" + RoaItemData.Tier(id) + " · Вес "
                    + RoaItemData.Weight(id).ToString("0.##", CultureInfo.GetCultureInfo("ru-RU")) + " кг", 1, false, false);
            if (RoaVehicleCatalog.Contains(id)) return VehicleRow(id);
            string group = RoaItemData.TierGroup(id);
            if (!string.IsNullOrEmpty(group) && group != id) return TierVariant(id, group);
            string description = RoaItemData.Description(id);
            if (RoaItemData.Category(id) == "artifacts")
                return new Row("Артефакт", description, "Пояс-контейнер · Вес "
                    + RoaItemData.Weight(id).ToString("0.##", CultureInfo.GetCultureInfo("ru-RU")) + " кг", 1, false, false);
            if (Rows.TryGetValue(id, out Row row))
                return string.IsNullOrEmpty(description) ? row
                    : new Row(row.Type, description, row.Stat, row.Hands, row.HasAmmo, row.Usable);
            if (!Rows.TryGetValue(RoaApocalypseModels.WeaponCombatId(id), out row)) return null;
            if (!id.StartsWith("polygon", StringComparison.Ordinal)) return row;
            var entries = RoaApocalypseModels.WeaponEntries;
            if (entries == null) return row;
            foreach (RoaApocalypseModels.WeaponEntry entry in entries)
            {
                if (entry.itemId != id) continue;
                string weight = entry.weight.ToString("0.##", CultureInfo.GetCultureInfo("ru-RU"));
                if (RoaApocalypseModels.WeaponRig(id) != RoaApocalypseModels.WeaponCombatId(id))
                    return new Row("Оружие", "Бросковое взрывное оружие.",
                        "Урон 24-38 · тип взрывной · одноручное · дальность 12 · навык: Метание · Вес "
                        + weight + " кг", 1, true, false);
                string stat = Regex.Replace(row.Stat, @"Вес [0-9,.]+ кг", "Вес " + weight + " кг");
                if (id.StartsWith("polygonVeh", StringComparison.Ordinal)
                    || id.StartsWith("polygonAAGun", StringComparison.Ordinal))
                    stat = Regex.Replace(stat, @"треб\. Сила [0-9]+", "треб. Сила 8");
                return new Row(row.Type, string.IsNullOrEmpty(description) ? entry.displayName : description,
                    stat, row.Hands, row.HasAmmo, false);
            }
            return row;
        }

        /// <summary>
        /// Вариант тира: строка исходного предмета, где урон, доля защиты и пороги
        /// пересчитаны по силе тира, плюс строка о самом тире.
        /// </summary>
        private static Row TierVariant(string id, string group)
        {
            Row source = Get(group);
            if (source == null) return null;
            int tier = RoaItemData.Tier(id);
            float ratio = RoaTierData.PowerRatio(RoaItemData.Tier(group), tier);
            string stat = Regex.Replace(source.Stat, @"Урон (\d+)-(\d+)", match =>
                "Урон " + Scale(match.Groups[1].Value, ratio) + "-" + Scale(match.Groups[2].Value, ratio));
            stat = Regex.Replace(stat, @"(\d+)% / порог (\d+)", match =>
                System.Math.Min(60, Scale(match.Groups[1].Value, ratio)) + "% / порог " + Scale(match.Groups[2].Value, ratio));
            RoaTierData.Tier row = RoaTierData.Get(tier);
            string tierLine = "Тир " + tier + (row != null
                ? " · прочность ×" + row.Durability.ToString("0.##", CultureInfo.GetCultureInfo("ru-RU"))
                : string.Empty);
            string description = RoaItemData.Description(id);
            return new Row(source.Type, string.IsNullOrEmpty(description) ? source.Desc : description,
                tierLine + " · " + stat, source.Hands, source.HasAmmo, source.Usable);
        }

        private static int Scale(string value, float ratio)
        {
            return int.TryParse(value, out int number) ? (int)System.Math.Round(number * ratio) : 0;
        }

        public static string Desc(string id) { Row row = Get(id); return row != null ? row.Desc : string.Empty; }
        public static string Stat(string id) { Row row = Get(id); return row != null ? row.Stat : string.Empty; }
        public static string TypeLabel(string id) { Row row = Get(id); return row != null ? row.Type : string.Empty; }
    }
}
