using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Net;
using UnityEngine;
using UnityEngine.UI;
using TMPro;
using Unity.Profiling;

namespace RealmOfAshes.Game
{
    /// <summary>
    /// Имена и состояние здоровья разговорных NPC и других игроков. Точное HP
    /// открывает только серверно сохранённый талант «Осведомлённость».
    /// </summary>
    // Плашки проецируют мир в экран, поэтому обязаны обновляться после того,
    // как RoaCameraRig (LateUpdate с порядком по умолчанию) довёл камеру:
    // иначе подписи целый кадр живут по прошлой проекции и «плывут».
    [DefaultExecutionOrder(50)]
    public sealed class RoaActorNameplates : MonoBehaviour
    {
        public const float NameFontSize = 22f;
        public const float BadgeFontSize = 20f;

        public RoaSocketClient Socket;
        public RoaEnemies Enemies;
        public RoaRemotePlayers RemotePlayers;
        public RoaPlayerController Player;
        public Camera WorldCamera;
        public float MaxDistance = 20f;

        public struct Entry
        {
            /// <summary>Устойчивый ключ актёра.</summary>
            public string Key;
            public string Name;
            public string Faction;
            public int Hp;
            public int MaxHp;
            public int Level;
            public int Tier;
            public Vector3 World;
            public bool Hostile;
            public bool IsPlayer;
            /// <summary>Свой персонаж: здоровье всегда числом, без перка «Осведомлённость».</summary>
            public bool IsSelf;
            /// <summary>
            /// Только имя: мастер мастерской участка — не боец, а служащий у станка,
            /// здоровье и тир снаряжения над ним ничего не значат.
            /// </summary>
            public bool NameOnly;
        }

        public readonly struct Presentation
        {
            public readonly bool ShowName;
            public readonly bool ShowFaction;
            public readonly bool ShowHealthText;
            public readonly string HealthText;
            public readonly float Width;
            public readonly float Height;
            public readonly float Alpha;

            public Presentation(bool showName, bool showFaction, bool showHealthText, string healthText,
                                float width, float height, float alpha)
            {
                ShowName = showName;
                ShowFaction = showFaction;
                ShowHealthText = showHealthText;
                HealthText = healthText;
                Width = width;
                Height = height;
                Alpha = alpha;
            }
        }

        public static bool IsImportantNpc(bool canDialogue, string role, string encounterRole)
        {
            if (!canDialogue) return false;
            string value = string.IsNullOrWhiteSpace(role) ? encounterRole : role;
            switch ((value ?? string.Empty).Trim().ToLowerInvariant())
            {
                case "merchant":
                case "trader":
                case "quartermaster":
                case "shopkeeper":
                    return true;
                default:
                    return false;
            }
        }

        public static Presentation ResolvePresentation(Entry entry, bool awareness,
                                                       float distance, float maxDistance)
        {
            bool showName = !string.IsNullOrWhiteSpace(entry.Name);
            bool showFaction = !entry.IsPlayer && !string.IsNullOrWhiteSpace(entry.Faction);
            float ratio = entry.Hp / (float)Mathf.Max(1, entry.MaxHp);
            bool exact = awareness || entry.IsSelf;
            bool showHealthText = exact || ratio < 0.995f;
            string healthText = exact
                ? Mathf.Max(0, entry.Hp) + "/" + Mathf.Max(1, entry.MaxHp)
                : CompactHealthState(entry.Hp, entry.MaxHp);
            float alpha = PresentationAlpha(entry.IsSelf, distance, maxDistance);
            float width = showName || showFaction ? 164f : showHealthText ? 88f : 68f;
            float healthHeight = showHealthText ? 12f : 7f;
            float height = healthHeight + (showFaction ? 14f : 0f) + (showName ? 14f : 0f);
            return new Presentation(showName, showFaction, showHealthText, healthText,
                width, height, alpha);
        }

        private static float PresentationAlpha(bool self, float distance, float maxDistance)
        {
            float t = Mathf.Clamp01(distance / Mathf.Max(0.01f, maxDistance));
            return Mathf.Lerp(self ? 1f : .86f, 1f, 1f - Mathf.SmoothStep(.45f, 1f, t));
        }

        public static string NpcFactionLine(string factionId, bool hostile)
        {
            return (hostile ? "ВРАГ" : "МИРНЫЙ") + " · " + RoaPipboy.FactionLabel(factionId);
        }

        private readonly List<Entry> _entries = new List<Entry>();
        private readonly RoaNameplateCrowdLayout _crowdLayout = new RoaNameplateCrowdLayout();
        public int ShownPlateCount => _crowdLayout.Shown;
        public int SuppressedPlateCount => _crowdLayout.Suppressed;
        private static readonly string[] TierSlots =
            { "weapon", "offhand", "armor", "helmet", "boots", "backpack", "detector", "artifactBelt" };

        public static int EquipmentTier(JObject equipment, string weaponId = null)
        {
            int tier = Mathf.Max(1, ItemTier(weaponId));
            if (equipment != null)
                foreach (string slot in TierSlots)
                    tier = Mathf.Max(tier, ItemTier(equipment[slot]?.ToString()));
            return Mathf.Clamp(tier, 1, 5);
        }

        private static int ItemTier(string id) => string.IsNullOrWhiteSpace(id)
            ? 0 : RoaItemData.Tier(id);

        public static string RomanTier(int tier)
        {
            switch (Mathf.Clamp(tier, 1, 5))
            {
                case 2: return "II";
                case 3: return "III";
                case 4: return "IV";
                case 5: return "V";
                default: return "I";
            }
        }

        public static string BadgeText(Entry entry) => entry.IsPlayer
            ? Mathf.Max(1, entry.Level).ToString() : RomanTier(entry.Tier);

        public static float HealthFillFraction(int hp, int maxHp)
        {
            if (hp <= 0) return 0f;
            // A positive HP value must leave a visible sliver at screen size.
            return Mathf.Max(0.02f, Mathf.Clamp01(hp / (float)Mathf.Max(1, maxHp)));
        }

        private static readonly Dictionary<(string, bool), string> CapitalizedNames =
            new Dictionary<(string, bool), string>();

        // Nameplates have one line above the level badge. These are short combat labels;
        // full authored names remain available in conversations and quests.
        private static readonly Dictionary<string, string> ShortActorNames =
            new Dictionary<string, string>(System.StringComparer.OrdinalIgnoreCase)
            {
                ["Авенир Ключ"] = "Авенир", ["Аркадий Актов"] = "Аркадий",
                ["Артельный дозорный"] = "Дозорный", ["Артельщик с киркой"] = "Артель",
                ["Аукционер Ключей"] = "Аукционер", ["Аукционист"] = "Торговец",
                ["Ведущая Гарь"] = "Гарь", ["Вера Рубеж"] = "Вера",
                ["Возчик Лиги"] = "Возчик", ["Грач-Жестянщик"] = "Грач",
                ["Грузчик Шурик"] = "Шурик", ["Дозорный Управы"] = "Дозорный",
                ["Доктор Рада Меньшова"] = "Рада", ["Инструктор Лада"] = "Лада",
                ["Ирена «Верста» Белова"] = "Верста", ["Исследователь аномалий"] = "Учёный",
                ["Караванщица Сайла"] = "Сайла", ["Караульный Управы"] = "Страж",
                ["Командир патруля"] = "Командир", ["Конвойный Лиги"] = "Конвойный",
                ["Костяной Рыхляк"] = "Рыхляк", ["Марина Вельская"] = "Марина",
                ["Медик базы"] = "Медик", ["Медик Ключей"] = "Медик",
                ["Медик поселения"] = "Медик", ["Механик Влас"] = "Влас",
                ["Молодой Рыхляк"] = "Рыхляк", ["Молодой Фонарник"] = "Фонарник",
                ["Неполный Складень"] = "Складень", ["Ника Резник"] = "Ника",
                ["Николай Северов"] = "Николай", ["Носильщик артели"] = "Носильщик",
                ["Охрана Контура"] = "Охранник", ["Охрана рынка"] = "Охранник",
                ["Охранник обоза"] = "Охранник", ["Охранник Тракта"] = "Охранник",
                ["Охранница Тракта"] = "Охранница", ["Охранник каравана"] = "Охранник",
                ["Страж каравана"] = "Страж",
                ["Приёмщик Нестор"] = "Нестор", ["Проводница Ася"] = "Ася",
                ["Разведчик Ланин"] = "Ланин", ["Раненый кладовщик"] = "Кладовщик",
                ["Регистратор Управы"] = "Писарь", ["Регистратор фракции"] = "Писарь",
                ["Рейдер склада"] = "Рейдер", ["Ремонтник Ключей"] = "Ремонтник",
                ["Сборщик чужого"] = "Сборщик", ["Сборщик чужого груза"] = "Сборщик",
                ["Связист Дан"] = "Дан", ["Складень с рубцом"] = "Складень",
                ["Скупщик Чёрного рынка"] = "Скупщик", ["Скупщик Ядра"] = "Скупщик",
                ["Смотрящий склада"] = "Смотрящий", ["Снабженец артефактного снаряжения"] = "Снабженец",
                ["Снабженец базы"] = "Снабженец", ["Снабженец Глеб"] = "Глеб",
                ["Старшая артели"] = "Старшая", ["Старшая дозора Управы"] = "Старшая",
                ["Старший колонны Мирон"] = "Мирон", ["Старший охотник"] = "Охотник",
                ["Старший Складень"] = "Складень", ["Старый Слухач"] = "Слухач",
                ["Счётчик Лиги"] = "Счётчик", ["Тимур Арсеньев"] = "Тимур",
                ["Фельдшер Дина"] = "Дина", ["Хранитель Нуля"] = "Хранитель",
                ["Яра Коваль"] = "Яра", ["Караванщик"] = "Возчик",
                ["Караванщица"] = "Возчица", ["Патрульный"] = "Патруль",
                ["Плакальщик"] = "Плакса", ["Плакальщик-приманка"] = "Плакса",
                ["Плакальщик: «Я здесь!»"] = "Плакса", ["Пыльник-матёрый"] = "Пыльник",
                ["Пыльник-носитель"] = "Пыльник", ["Пыльник-разведчик"] = "Пыльник",
                ["Пыльник с поднятыми створками"] = "Пыльник",
                ["Выжженная беглянка"] = "Беглянка", ["Выжженная дорожница"] = "Дорожница",
                ["Выжженная связистка"] = "Связистка", ["Выжженный беглец"] = "Беглец",
                ["Выжженный без жетона"] = "Выжженный", ["Выжженный грузчик"] = "Грузчик",
                ["Выжженный дозорный"] = "Дозорный", ["Выжженный с номером"] = "Выжженный",
                ["Гарь в синем свете"] = "Гарь", ["Гарь под приманкой"] = "Гарь",
                ["Налётчик без знаков"] = "Налётчик", ["Налётчик окраин"] = "Налётчик",
                ["Налётчик с дробовиком"] = "Налётчик", ["Налётчик с топором"] = "Налётчик",
                ["Налётчик у насыпи"] = "Налётчик", ["Налётчик-стрелок"] = "Налётчик",
                ["Учебная мишень"] = "Мишень", ["Бешеный гуль"] = "Гуль",
                ["Огненный геккон"] = "Геккон", ["Геккон пустоши"] = "Геккон",
                ["Гуль пустоши"] = "Гуль", ["Пепельный волк"] = "Волк",
                ["Радскорпион"] = "Скорпион", ["Большой мутировавший муравей"] = "Муравей"
            };

        public static string DisplayActorName(string name, string fallback, bool compactNpc = true)
        {
            if (string.IsNullOrWhiteSpace(name)) return fallback;
            var key = (name, compactNpc);
            if (CapitalizedNames.TryGetValue(key, out string display)) return display;
            display = name.Trim();
            if (compactNpc && ShortActorNames.TryGetValue(display, out string shortName))
                display = shortName;
            else if (compactNpc && display.Length > RoaCharacterCreator.MaxNameLength)
            {
                int separator = display.IndexOfAny(new[] { ' ', '-', ':' });
                if (separator > 0) display = display.Substring(0, separator);
                // Unknown future labels still stay within the single-line plate.
                if (display.Length > RoaCharacterCreator.MaxNameLength)
                    display = display.Substring(0, RoaCharacterCreator.MaxNameLength);
            }
            for (int i = 0; i < display.Length; i++)
            {
                if (!char.IsLetter(display[i])) continue;
                char upper = char.ToUpperInvariant(display[i]);
                if (upper != display[i])
                    display = display.Substring(0, i) + upper + display.Substring(i + 1);
                break;
            }
            if (CapitalizedNames.Count >= 512) CapitalizedNames.Clear();
            CapitalizedNames[key] = display;
            return display;
        }

        public void Configure(RoaSocketClient socket, RoaEnemies enemies,
                              RoaRemotePlayers remotePlayers, Camera worldCamera)
        {
            Socket = socket;
            Enemies = enemies;
            RemotePlayers = remotePlayers;
            WorldCamera = worldCamera;
        }

        public void SetPlayer(RoaPlayerController player)
        {
            Player = player;
        }

        // --- uGUI-вариант (.actor-nameplate, 04_mobile_inventory_trade_quality.css:114) ---

        /// <summary>Подписи рисует канва; IMGUI-вариант молчит.</summary>
        public bool CanvasDriven { get; set; }

        private sealed class Plate
        {
            public string Key;
            public int VisibleFrame;
            public bool HasContent, Awareness;
            public Entry Content;
            public Presentation Presentation;
            public CanvasGroup Group;
            public GameObject Root;
            public RectTransform Rect;
            public Image Back;
            public Text Name;
            public Text Faction;
            public Text Health;
            public Image HealthTrack;
            public Image HealthFill;
            public GameObject ApocalypseInfo;
            public TextMeshProUGUI ApocalypseEnemyName;
            public TextMeshProUGUI ApocalypseAllyName;
            public TextMeshProUGUI ApocalypseLevel;
            public Slider ApocalypseHealth;
            public Image ApocalypseHealthFill;
            public GameObject ApocalypseHealthBar;
            public RoaNameplateGraphics.Shape[] Shapes;
            public RoaNameplateGraphics.Shape[] NameShapes,LevelShapes,BadgeShapes;
            public Entry TextContent;
            public bool TextReady;
            public int TextRevision;
            public bool Compact;
            public Rect NameBounds, BodyBounds;
            public bool HasNameBounds, HasBodyBounds;
        }

        private Canvas _canvas;
        private RectTransform _layer;
        private RoaNameplateGraphics _graphics;
        private Plate _template;
        // Current-frame geometry of accepted Apocalypse plates. The other HUD path
        // retains its existing RectTransforms and does not enter the batched draw.
        private struct BatchPlate
        {
            public Plate Plate;
            public Vector2 Position, NamePosition;
            public float Alpha, Health;
            public bool NameOnly;
        }

        private struct ScreenObstacle
        {
            public int Owner;
            public Rect Bounds;
        }

        private readonly List<BatchPlate> _batchPlates = new List<BatchPlate>(64);
        private readonly List<List<ScreenObstacle>> _nameColumns = new List<List<ScreenObstacle>>();
        private const int NameColumnPixels = 128;

        private static int NameColumn(float x, int count) =>
            Mathf.Clamp(Mathf.FloorToInt(x / NameColumnPixels), 0, count - 1);

        private void ReserveNameRect(int owner, Rect bounds)
        {
            var obstacle = new ScreenObstacle { Owner = owner, Bounds = bounds };
            int first = NameColumn(bounds.xMin, _nameColumns.Count);
            int last = NameColumn(bounds.xMax, _nameColumns.Count);
            for (int i = first; i <= last; i++) _nameColumns[i].Add(obstacle);
        }

        private bool HitsOtherPlate(int owner, Rect bounds)
        {
            int first = NameColumn(bounds.xMin, _nameColumns.Count);
            int last = NameColumn(bounds.xMax, _nameColumns.Count);
            for (int i = first; i <= last; i++)
                foreach (var other in _nameColumns[i])
                    if (other.Owner != owner && bounds.Overlaps(other.Bounds)) return true;
            return false;
        }

        private bool NameFits(int owner, Rect bounds, Rect safe)
        {
            if (bounds.xMin < safe.xMin || bounds.xMax > safe.xMax ||
                bounds.yMin < safe.yMin || bounds.yMax > safe.yMax || HitsOtherPlate(owner, bounds))
                return false;
            foreach (Rect hud in _nameHudRects) if (bounds.Overlaps(hud)) return false;
            return true;
        }

        private Vector2 ResolveActorName(int owner, BatchPlate row, Rect safe, Rect screenSafe, float height)
        {
            var plate = row.Plate;
            var origin = row.Position;
            var name = plate.NameBounds;
            var body = plate.BodyBounds;
            float preferred = AdjacentNameOffset(name, body, origin, _nameHudRects, screenSafe, height);
            Vector2 chosen = origin + Vector2.up * preferred;
            if (_batchPlates.Count == 1 || !HitsOtherPlate(owner, NameScreenRect(name, chosen, height)))
                return chosen;

            // Try both adjacent rows at the original x first. If another actor
            // blocks them, the glyph centre can slide to either end of its own HP.
            float below = body.yMin - 4f - name.yMax;
            float left = body.xMin - name.center.x, right = body.xMax - name.center.x;
            float first = left, second = right;
            if (Mathf.Abs(right) < Mathf.Abs(left)) { first = right; second = left; }
            float alternate = preferred == 0f ? below : 0f;
            if (TryNameSlot(owner, name, origin, 0f, alternate, safe, height, out var candidate) ||
                TryNameSlot(owner, name, origin, first, preferred, safe, height, out candidate) ||
                TryNameSlot(owner, name, origin, second, preferred, safe, height, out candidate) ||
                TryNameSlot(owner, name, origin, first, alternate, safe, height, out candidate) ||
                TryNameSlot(owner, name, origin, second, alternate, safe, height, out candidate))
                return candidate;
            return chosen;
        }

        private bool TryNameSlot(int owner, Rect name, Vector2 origin, float x, float y,
            Rect safe, float height, out Vector2 candidate)
        {
            candidate = origin + new Vector2(x, y);
            return y >= -64f && y <= 0f && NameFits(owner, NameScreenRect(name, candidate, height), safe);
        }

        private void DrawBatchPlates()
        {
            if (_batchPlates.Count == 0) return;
            float height = Screen.height;
            Rect area = Screen.safeArea;
            Rect safe = new Rect(area.xMin, height - area.yMax, area.width, area.height);
            int count = Mathf.Max(1, Mathf.CeilToInt(Screen.width / (float)NameColumnPixels));
            while (_nameColumns.Count < count) _nameColumns.Add(new List<ScreenObstacle>(16));
            foreach (var column in _nameColumns) column.Clear();
            for (int i = 0; i < _batchPlates.Count; i++)
            {
                var row = _batchPlates[i];
                if (!row.NameOnly && row.Plate.HasBodyBounds)
                    ReserveNameRect(i, NameScreenRect(row.Plate.BodyBounds, row.Position, height));
            }
            // All bodies are already reserved. Self and focused entries in the
            // existing painter order get the first choice of a readable name.
            for (int i = _batchPlates.Count - 1; i >= 0; i--)
            {
                var row = _batchPlates[i];
                if (!row.Plate.HasNameBounds) continue;
                if (!row.NameOnly && row.Plate.HasBodyBounds)
                    row.NamePosition = ResolveActorName(i, row, safe, area, height);
                ReserveNameRect(i, NameScreenRect(row.Plate.NameBounds, row.NamePosition, height));
                _batchPlates[i] = row;
            }
            foreach (var row in _batchPlates)
            {
                var plate = row.Plate;
                if (!row.NameOnly)
                {
                    _graphics.Draw(plate.Shapes, row.Position, row.Alpha, row.Health);
                    _graphics.Draw(plate.BadgeShapes, row.Position, row.Alpha, 1);
                }
                _graphics.Draw(plate.NameShapes, row.NamePosition, row.Alpha, 1);
                if (!row.NameOnly) _graphics.Draw(plate.LevelShapes, row.Position, row.Alpha, 1);
            }
        }

        private readonly List<Rect> _nameHudRects = new List<Rect>(48);
        public int SharedGraphicBatches => _graphics != null ? _graphics.BatchCount : 0;
        public int CompactPlateCount => _template != null ? Mathf.Max(0,_pool.Count-1) : 0;
        private readonly List<Plate> _pool = new List<Plate>();
        private readonly Dictionary<string, Plate> _actors = new Dictionary<string, Plate>();
        private readonly HashSet<string> _liveKeys = new HashSet<string>();
        private readonly List<string> _releasedKeys = new List<string>();
        private static readonly ProfilerMarker NameplateMarker = new ProfilerMarker("ROA.Nameplates");
        private static readonly Dictionary<Material, Material> NameMaterials = new Dictionary<Material, Material>();
        private GameObject _infoPrefab;
        private bool _prefabLoaded;
        private int _createdThisFrame;
        private double _creationStarted;
        private int _textRebuilds;
        private double _textStarted;
        private int _glyphRevision=1;
        private float _textScale=float.NaN;
        private static readonly ProfilerMarker TextRebuildMarker=new ProfilerMarker("ROA.NameplateTextRebuild");
        public int CachedTextPlateCount { get { int count=0;foreach(var p in _pool)if(p.TextReady)count++;return count; } }
        private void OnEnable()=>TMPro_EventManager.FONT_PROPERTY_EVENT.Add(FontChanged);
        private void OnDisable()=>TMPro_EventManager.FONT_PROPERTY_EVENT.Remove(FontChanged);
        private void FontChanged(bool changed,UnityEngine.Object font){if(changed)_glyphRevision++;}

        private Plate ActorPlate(string key)
        {
            if (_actors.TryGetValue(key, out Plate existing)) return existing;
            Plate plate = null;
            foreach (Plate candidate in _pool)
                if (candidate.Key == null) { plate = candidate; break; }
            if (plate == null)
            {
                // Instantiating a crowded room's entire UI at once causes a long
                // frame. Existing labels always update; new labels fill gradually.
                if (_createdThisFrame >= 4 || (_createdThisFrame > 0
                    && Time.realtimeSinceStartupAsDouble - _creationStarted >= .0015)) return null;
                plate = AcquirePlate(_pool.Count);
                _createdThisFrame++;
            }
            plate.Key = key; plate.HasContent = false;
            _actors.Add(key, plate);
            return plate;
        }

        private static bool SameContent(Entry a, Entry b) => a.Name == b.Name && a.Faction == b.Faction
            && a.Hp == b.Hp && a.MaxHp == b.MaxHp && a.Level == b.Level && a.Tier == b.Tier
            && a.Hostile == b.Hostile && a.IsPlayer == b.IsPlayer && a.IsSelf == b.IsSelf && a.NameOnly == b.NameOnly;

        private static bool SameTextContent(Entry a,Entry b) => a.Name==b.Name && a.Level==b.Level
            && a.Tier==b.Tier && a.Hostile==b.Hostile && a.IsPlayer==b.IsPlayer;

        private void UpdateSharedText(Plate plate,Entry entry)
        {
            using(TextRebuildMarker.Auto())
            {
            bool ally=entry.IsPlayer || !entry.Hostile;
            var name=plate.ApocalypseEnemyName;
            if(name!=null)
            {
                name.text=DisplayActorName(entry.Name,ally?"Союзник":"Враг",!entry.IsPlayer);
                name.color=ally?Color.white:NameHostile;
                plate.NameShapes=_graphics.CaptureText(name,plate.Rect);
            }
            if(plate.ApocalypseLevel!=null)
            {
                plate.ApocalypseLevel.text=BadgeText(entry);
                plate.LevelShapes=_graphics.CaptureText(plate.ApocalypseLevel,plate.Rect);
            }
            plate.HasNameBounds = CachedShapeBounds(plate.NameShapes, out plate.NameBounds);
            plate.HasBodyBounds = CachedShapeBounds(plate.Shapes, out plate.BodyBounds);
            IncludeCachedShapeBounds(plate.BadgeShapes, ref plate.BodyBounds, ref plate.HasBodyBounds);
            IncludeCachedShapeBounds(plate.LevelShapes, ref plate.BodyBounds, ref plate.HasBodyBounds);
            plate.TextContent=entry;plate.TextReady=true;plate.TextRevision=_glyphRevision;
            }
        }

        private static readonly Color PlateBg = new Color(0.035f, 0.055f, 0.039f, 0.52f);
        private static readonly Color PlateBorder = new Color(0.494f, 0.62f, 0.424f, 0.34f);
        private static readonly Color NameInk = new Color(0.859f, 0.906f, 0.784f, 1f);    // #dbe7c8
        private static readonly Color NamePlayer = new Color(0.561f, 0.827f, 1f, 1f);     // #8fd3ff
        private static readonly Color NameHostile = new Color(0.953f, 0.71f, 0.541f, 1f); // #f3b58a
        private static readonly Color HealthInk = new Color(0.624f, 0.843f, 0.627f, 1f);  // #9fd7a0
        private static readonly Color HealthHurt = new Color(0.941f, 0.776f, 0.357f, 1f); // #f0c65b
        private static readonly Color HealthCritical = new Color(1f, 0.416f, 0.322f, 1f); // #ff6a52

        private void EnsureCanvas()
        {
            if (_canvas != null) return;
            var go = new GameObject("ActorNameplates", typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler));
            go.transform.SetParent(transform, false);
            _canvas = go.GetComponent<Canvas>();
            _canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            _canvas.sortingOrder = 5; // z-index 6 web: под всеми окнами, слой не ловит указатель
            _canvas.additionalShaderChannels |= AdditionalCanvasShaderChannels.TexCoord1 | AdditionalCanvasShaderChannels.Normal | AdditionalCanvasShaderChannels.Tangent;
            var scaler = go.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ConstantPixelSize;
            _layer = (RectTransform)go.transform;
            _graphics = new RoaNameplateGraphics(_layer);
        }

        private Plate AcquirePlate(int index)
        {
            while (_pool.Count <= index)
            {
                var root = new GameObject("Plate", typeof(RectTransform));
                root.transform.SetParent(_layer, false);
                var rect = (RectTransform)root.transform;
                rect.anchorMin = rect.anchorMax = Vector2.zero;
                rect.pivot = new Vector2(0.5f, 0f); // translate(-50%, -100%): центр снизу над точкой
                rect.sizeDelta=new Vector2(190f,88f);
                if (_template != null)
                {
                    var compact = new Plate { Root=root, Rect=rect, Compact=true, Shapes=_template.Shapes, BadgeShapes=_template.BadgeShapes };
                    compact.ApocalypseInfo = new GameObject("Compact actor info",typeof(RectTransform),typeof(CanvasGroup));
                    var info=(RectTransform)compact.ApocalypseInfo.transform;info.SetParent(rect,false);
                    var template=(RectTransform)_template.ApocalypseInfo.transform;
                    info.anchorMin=template.anchorMin;info.anchorMax=template.anchorMax;info.pivot=template.pivot;
                    info.sizeDelta=template.sizeDelta;info.anchoredPosition=template.anchoredPosition;info.localScale=template.localScale;
                    compact.Group=info.GetComponent<CanvasGroup>();
                    compact.ApocalypseEnemyName=CopyPlateText(_template.ApocalypseEnemyName,template,info);
                    compact.ApocalypseLevel=CopyPlateText(_template.ApocalypseLevel,template,info,true);
                    root.SetActive(false);
                    _pool.Add(compact);continue;
                }
                // Как в браузере: только текст с тенью, без фона и рамки.
                var back = root.AddComponent<Image>();
                back.color = new Color(0f, 0f, 0f, 0f);
                back.raycastTarget = false;
                Text name = PlateText("Name", rect, 11, FontStyle.Bold);
                name.alignment = TextAnchor.LowerLeft;
                name.horizontalOverflow = HorizontalWrapMode.Overflow;
                name.verticalOverflow = VerticalWrapMode.Truncate;
                name.rectTransform.anchorMin = new Vector2(0f, 0.5f);
                name.rectTransform.anchorMax = new Vector2(1f, 1f);
                name.rectTransform.offsetMin = new Vector2(6f, -1f);
                name.rectTransform.offsetMax = new Vector2(-6f, -1f);
                Text health = PlateText("Health", rect, 9, FontStyle.Bold);
                Text faction = PlateText("Faction", rect, 9, FontStyle.Bold);
                health.rectTransform.anchorMin = new Vector2(0f, 0f);
                health.rectTransform.anchorMax = new Vector2(1f, 0.5f);
                health.rectTransform.offsetMin = new Vector2(6f, 2f);
                health.rectTransform.offsetMax = new Vector2(-6f, 1f);
                var trackObject = new GameObject("HealthTrack", typeof(RectTransform), typeof(Image));
                trackObject.transform.SetParent(rect, false);
                var trackRect = (RectTransform)trackObject.transform;
                trackRect.anchorMin = trackRect.anchorMax = new Vector2(0.5f, 0f);
                trackRect.pivot = new Vector2(0.5f, 0f);
                trackRect.sizeDelta = new Vector2(64f, 6f);
                trackRect.anchoredPosition = new Vector2(0f, 1f);
                Image track = trackObject.GetComponent<Image>();
                track.color = new Color(0.015f, 0.018f, 0.014f, 0.82f);
                track.raycastTarget = false;
                var fillObject = new GameObject("Fill", typeof(RectTransform), typeof(Image));
                fillObject.transform.SetParent(trackRect, false);
                var fillRect = (RectTransform)fillObject.transform;
                fillRect.anchorMin = Vector2.zero;
                fillRect.anchorMax = Vector2.one;
                fillRect.offsetMin = new Vector2(1f, 1f);
                fillRect.offsetMax = new Vector2(-1f, -1f);
                Image fill = fillObject.GetComponent<Image>();
                fill.type = Image.Type.Filled;
                fill.fillMethod = Image.FillMethod.Horizontal;
                fill.fillOrigin = 0;
                fill.raycastTarget = false;
                health.transform.SetAsLastSibling();
                var plate = new Plate { Root = root, Rect = rect, Back = back, Name = name,
                    Faction = faction, Health = health, HealthTrack = track, HealthFill = fill };
                if (!_prefabLoaded)
                {
                    _prefabLoaded = true;
                    _infoPrefab = Resources.Load<GameObject>("ApocalypseHud/HUD_Apocalypse_WorldSpace_EnemyInfo_01");
                }
                GameObject infoPrefab = _infoPrefab;
                if (infoPrefab != null)
                {
                    plate.ApocalypseInfo = Instantiate(infoPrefab, rect, false);
                    plate.Group = plate.ApocalypseInfo.GetComponent<CanvasGroup>();
                    if (plate.Group == null) plate.Group = plate.ApocalypseInfo.AddComponent<CanvasGroup>();
                    RoaApocalypseTmpFonts.Apply(plate.ApocalypseInfo);
                    plate.ApocalypseInfo.name = "ApocalypseActorInfo";
                    RectTransform infoRect = (RectTransform)plate.ApocalypseInfo.transform;
                    infoRect.anchorMin = infoRect.anchorMax = new Vector2(0.5f, 0f);
                    infoRect.pivot = new Vector2(0.5f, 0f);
                    infoRect.anchoredPosition = Vector2.zero;
                    infoRect.localScale = Vector3.one * 0.78f;
                    RectTransform healthBar = infoRect.Find(
                        "Health_Bar/HUD_HealthBar_Enemy") as RectTransform;
                    if (healthBar != null)
                        healthBar.localScale = new Vector3(0.72f, 0.8f, 1f);
                    plate.ApocalypseEnemyName = infoRect.Find(
                        "HUD_WorldSpace_NameEnemy/Label_NameEnemy")
                        ?.GetComponent<TextMeshProUGUI>();
                    plate.ApocalypseLevel = infoRect.Find(
                        "Health_Bar/HUD_EnemyInfo_Level/Label_EnemyLevel")
                        ?.GetComponent<TextMeshProUGUI>();
                    plate.ApocalypseHealthBar = infoRect.Find("Health_Bar")?.gameObject;
                    plate.ApocalypseHealth = infoRect.Find(
                        "Health_Bar/HUD_HealthBar_Enemy/Slider")?.GetComponent<Slider>();
                    if (plate.ApocalypseLevel != null)
                    {
                        plate.ApocalypseLevel.enableAutoSizing = false;
                        plate.ApocalypseLevel.fontSize = BadgeFontSize;
                        plate.ApocalypseLevel.textWrappingMode=TextWrappingModes.NoWrap;
                        plate.ApocalypseLevel.overflowMode=TextOverflowModes.Overflow;
                        plate.ApocalypseLevel.alignment=TextAlignmentOptions.Center;
                        plate.ApocalypseLevel.margin=Vector4.zero;
                        RectTransform digits=plate.ApocalypseLevel.rectTransform;
                        digits.anchorMin=Vector2.zero;digits.anchorMax=Vector2.one;
                        digits.pivot=new Vector2(.5f,.5f);digits.sizeDelta=Vector2.zero;digits.anchoredPosition=Vector2.zero;
                        RectTransform badge = (RectTransform)plate.ApocalypseLevel.transform.parent;
                        badge.sizeDelta = new Vector2(40f, 40f);
                        badge.anchoredPosition += new Vector2(10f, 0f);
                    }
                    if (plate.ApocalypseHealth != null && healthBar != null
                        && plate.ApocalypseLevel != null)
                    {
                        Image oldFill = plate.ApocalypseHealth.fillRect
                            ?.GetComponent<Image>();
                        if (oldFill != null) oldFill.enabled = false;
                        plate.ApocalypseHealth.enabled = false;
                        plate.ApocalypseHealthFill = CreateVisibleHealthFill(infoRect,
                            healthBar, (RectTransform)plate.ApocalypseLevel.transform.parent,
                            oldFill != null ? oldFill.color : HealthCritical,
                            oldFill != null ? oldFill.sprite : null);
                    }
                    PositionName(plate.ApocalypseEnemyName, infoRect);
                    StyleName(plate.ApocalypseEnemyName, NameHostile);
                    GameObject allyPrefab = Resources.Load<GameObject>(
                        "ApocalypseHud/HUD_Apocalypse_WorldSpace_NameAlly_01");
                    if (allyPrefab != null)
                    {
                        GameObject ally = Instantiate(allyPrefab, infoRect, false);
                        RoaApocalypseTmpFonts.Apply(ally);
                        ally.name = "ApocalypseAllyName";
                        RectTransform allyRect = (RectTransform)ally.transform;
                        plate.ApocalypseAllyName = allyRect.Find("Label_NameAlly")
                            ?.GetComponent<TextMeshProUGUI>();
                        PositionName(plate.ApocalypseAllyName, infoRect);
                        StyleName(plate.ApocalypseAllyName, Color.white);
                        ally.SetActive(false);
                    }
                    foreach (Animator animator in plate.ApocalypseInfo.GetComponentsInChildren<Animator>(true))
                        animator.enabled = false;
                    foreach (Graphic graphic in plate.ApocalypseInfo.GetComponentsInChildren<Graphic>(true))
                        graphic.raycastTarget = false;
                    plate.Shapes = _graphics.Capture(plate.ApocalypseInfo,rect,plate.ApocalypseHealthFill,
                        plate.ApocalypseLevel!=null?plate.ApocalypseLevel.transform.parent:null);
                    if(plate.ApocalypseLevel!=null)
                    {
                        plate.ApocalypseLevel.ForceMeshUpdate(true);
                        plate.BadgeShapes=_graphics.Capture(plate.ApocalypseInfo,rect,null,plate.ApocalypseLevel.transform.parent,true);
                    }
                    back.enabled = false;
                    _template = plate;
                    name.gameObject.SetActive(false);
                    faction.gameObject.SetActive(false);
                    health.gameObject.SetActive(false);
                    trackObject.SetActive(false);
                    root.SetActive(false);
                }
                _pool.Add(plate);
            }
            return _pool[index];
        }

        private static TextMeshProUGUI CopyPlateText(TextMeshProUGUI source,RectTransform oldRoot,RectTransform root,bool keepBadge=false)
        {
            if(source==null)return null;
            // Keep the label's local scale: TMP derives its font scale from it.
            // Flattening the ancestors preserves rect corners but changes glyph placement.
            var ancestors=new Stack<RectTransform>();
            for(Transform up=source.transform.parent;up!=oldRoot && up!=null;up=up.parent)
                if(up is RectTransform rect)ancestors.Push(rect);
            Transform parent=root;
            while(ancestors.Count>0)
            {
                RectTransform from=ancestors.Pop();
                if(keepBadge && from==source.transform.parent)
                {
                    var badge=Instantiate(from.gameObject,parent,false);
                    return badge.transform.Find(source.name).GetComponent<TextMeshProUGUI>();
                }
                var to=(RectTransform)new GameObject(from.name,typeof(RectTransform)).transform;
                to.SetParent(parent,false);to.anchorMin=from.anchorMin;to.anchorMax=from.anchorMax;
                to.pivot=from.pivot;to.sizeDelta=from.sizeDelta;to.anchoredPosition3D=from.anchoredPosition3D;
                to.localRotation=from.localRotation;to.localScale=from.localScale;
                parent=to;
            }
            return Instantiate(source.gameObject,parent,false).GetComponent<TextMeshProUGUI>();
        }

        private static Text PlateText(string name, RectTransform parent, int size, FontStyle style)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent, false);
            var text = go.AddComponent<Text>();
            text.font = RoaUiFont.Default;
            text.fontSize = size;
            text.fontStyle = style;
            text.alignment = TextAnchor.MiddleCenter;
            text.raycastTarget = false;
            text.horizontalOverflow = HorizontalWrapMode.Overflow;
            text.verticalOverflow = VerticalWrapMode.Overflow;
            var shadow = go.AddComponent<Shadow>();
            shadow.effectColor = new Color(0f, 0f, 0f, 0.85f);
            shadow.effectDistance = new Vector2(0f, -1f);
            return text;
        }

        private static void StyleName(TextMeshProUGUI label, Color color)
        {
            if (label == null) return;
            label.color = color;
            Material source = label.font != null ? label.font.material : label.fontSharedMaterial;
            if (source != null)
            {
                if (!NameMaterials.TryGetValue(source, out Material shared) || shared == null)
                {
                    shared = new Material(source) { name = "Shared actor name outline", hideFlags = HideFlags.DontSave };
                    shared.SetColor(ShaderUtilities.ID_FaceColor, Color.white);
                    shared.SetColor(ShaderUtilities.ID_OutlineColor, Color.black);
                    shared.SetFloat(ShaderUtilities.ID_OutlineWidth, .16f);
                    shared.EnableKeyword(ShaderUtilities.Keyword_Outline);
                    NameMaterials[source] = shared;
                }
                label.fontSharedMaterial = shared;
                label.UpdateMeshPadding();
            }
            label.fontSize = NameFontSize;
            label.enableAutoSizing = false;
            label.textWrappingMode = TextWrappingModes.NoWrap;
            label.overflowMode = TextOverflowModes.Masking;
            label.alignment = TextAlignmentOptions.BottomLeft;
            label.margin = new Vector4(2f, 0f, 2f, 0f);
        }

        private static Image CreateVisibleHealthFill(RectTransform infoRoot,
            RectTransform healthTrack, RectTransform levelBadge, Color color,
            Sprite sprite)
        {
            Bounds track = RectTransformUtility.CalculateRelativeRectTransformBounds(
                infoRoot, healthTrack);
            Bounds badge = RectTransformUtility.CalculateRelativeRectTransformBounds(
                infoRoot, levelBadge);
            float left = Mathf.Max(track.min.x, badge.max.x + 2f);
            var fillObject = new GameObject("RoaVisibleHealthFill", typeof(RectTransform),
                typeof(Image));
            fillObject.transform.SetParent(infoRoot, false);
            RectTransform rect = (RectTransform)fillObject.transform;
            rect.anchorMin = rect.anchorMax = new Vector2(0.5f, 0f);
            rect.pivot = Vector2.zero;
            rect.anchoredPosition = new Vector2(left, track.min.y + 2f);
            rect.sizeDelta = new Vector2(Mathf.Max(1f, track.max.x - left),
                Mathf.Max(1f, track.size.y - 4f));
            Image fill = fillObject.GetComponent<Image>();
            fill.sprite = sprite;
            fill.color = color;
            fill.type = Image.Type.Filled;
            fill.fillMethod = Image.FillMethod.Horizontal;
            fill.fillOrigin = 0;
            fill.fillAmount = 1f;
            fill.raycastTarget = false;
            return fill;
        }

        private static void PositionName(TextMeshProUGUI label, RectTransform infoRoot)
        {
            if (label == null) return;
            RectTransform healthTrack = infoRoot.Find(
                "Health_Bar/HUD_HealthBar_Enemy") as RectTransform;
            RectTransform healthBar = infoRoot.Find("Health_Bar") as RectTransform;
            RectTransform levelBadge = infoRoot.Find(
                "Health_Bar/HUD_EnemyInfo_Level") as RectTransform;
            Bounds healthBounds = healthTrack != null
                ? RectTransformUtility.CalculateRelativeRectTransformBounds(infoRoot, healthTrack)
                : new Bounds(Vector3.zero, new Vector3(300f, 0f, 0f));
            Bounds badgeBounds = levelBadge != null
                ? RectTransformUtility.CalculateRelativeRectTransformBounds(infoRoot, levelBadge)
                : new Bounds(Vector3.zero, Vector3.zero);
            RectTransform row = (RectTransform)label.transform.parent;
            row.SetParent(infoRoot, false);
            row.anchorMin = row.anchorMax = new Vector2(0.5f, 0f);
            row.pivot = new Vector2(0f, 0f);
            row.sizeDelta = new Vector2(Mathf.Max(1f, healthBounds.size.x), 34f);
            row.anchoredPosition = new Vector2(healthBounds.min.x,
                Mathf.Max((healthBar != null ? healthBar.rect.yMax : 30f) - 5f,
                    badgeBounds.max.y + 2f));
            row.localScale = Vector3.one;
            RectTransform text = label.rectTransform;
            text.anchorMin = Vector2.zero;
            text.anchorMax = Vector2.one;
            text.offsetMin = text.offsetMax = Vector2.zero;
            text.localScale = Vector3.one;
        }

        // --- Подсказка цели (#target-hint): имя и шанс попадания у курсора ---

        public RoaCombat Combat;
        public RoaHud Hud;
        private GameObject _hint;
        private RectTransform _hintRect;
        private Text _hintName;
        private Text _hintChance;

        private void EnsureHint()
        {
            if (_hint != null) return;
            var go = new GameObject("TargetHint", typeof(RectTransform), typeof(Canvas));
            go.transform.SetParent(transform, false);
            var canvas = go.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 50; // z-index 12020 web: поверх всего
            var panel = new GameObject("Panel", typeof(RectTransform));
            panel.transform.SetParent(go.transform, false);
            _hintRect = (RectTransform)panel.transform;
            _hintRect.anchorMin = _hintRect.anchorMax = Vector2.zero;
            _hintRect.pivot = new Vector2(0f, 1f);
            _hintRect.sizeDelta = new Vector2(170f, 44f);
            // По просьбе игрока: только цифра шанса, без фона и рамки.
            _hintName = PlateText("Name", _hintRect, 12, FontStyle.Bold);
            _hintName.alignment = TextAnchor.MiddleLeft;
            _hintName.color = new Color(0.941f, 0.824f, 0.541f, 1f); // #f0d28a
            _hintName.rectTransform.anchorMin = new Vector2(0f, 0.5f);
            _hintName.rectTransform.anchorMax = new Vector2(1f, 1f);
            _hintName.rectTransform.offsetMin = new Vector2(10f, 0f);
            _hintName.rectTransform.offsetMax = new Vector2(-10f, -4f);
            _hintChance = PlateText("Chance", _hintRect, 11, FontStyle.Bold);
            _hintChance.alignment = TextAnchor.MiddleLeft;
            _hintChance.color = new Color(1f, 0.176f, 0.122f, 1f); // .hit-chance #ff2d1f
            _hintChance.rectTransform.anchorMin = new Vector2(0f, 0f);
            _hintChance.rectTransform.anchorMax = new Vector2(1f, 0.5f);
            _hintChance.rectTransform.offsetMin = new Vector2(10f, 4f);
            _hintChance.rectTransform.offsetMax = new Vector2(-10f, 0f);
            _hint = panel;
            _hint.SetActive(false);
        }

        private void RefreshHint(bool show)
        {
            EnsureHint();
            string label = string.Empty;
            Color color = Color.white;
            bool visible = show && Combat != null
                && Combat.TryGetTargetDisplay(out _, out label, out color);
            if (!visible)
            {
                if (_hint.activeSelf) _hint.SetActive(false);
                return;
            }

            _hint.SetActive(true);
            // Keep the deliberately compact target hint: one value beside the
            // pointer. Invalid shots now explain why instead of looking like 0%.
            _hintName.text = string.Empty;
            _hintChance.text = label;
            _hintChance.color = color;
            bool detailed = label.Contains("·") || label.Contains("\n");
            _hintChance.fontSize = detailed ? 11 : (label.EndsWith("%") ? 16 : 12);
            _hintChance.horizontalOverflow = HorizontalWrapMode.Wrap;
            _hintChance.verticalOverflow = VerticalWrapMode.Overflow;
            _hintRect.sizeDelta = detailed
                ? new Vector2(330f, label.Contains("\n") ? 64f : 48f)
                : new Vector2(label.EndsWith("%") ? 80f : 154f, 44f);
            Vector2 mouse = Input.mousePosition;
            const float pad = 14f;
            float x = Mathf.Min(Screen.width - _hintRect.sizeDelta.x - 8f,
                Mathf.Max(8f, mouse.x + pad));
            float y = Mathf.Max(52f, Mathf.Min(Screen.height - 8f, mouse.y - pad));
            _hintRect.anchoredPosition = new Vector2(x, y);
        }
        private void LateUpdate()
        {
            using (RoaFrameWorkTrace.Measure(RoaFrameWorkTrace.Stage.Nameplates))
            using (NameplateMarker.Auto()) RefreshPlates();
        }

        private void RefreshPlates()
        {
            if (!CanvasDriven) return;
            EnsureCanvas();
            float scale=Mathf.Abs(_canvas.transform.lossyScale.y);
            if(!Mathf.Approximately(scale,_textScale)){_textScale=scale;_glyphRevision++;}
            _graphics.Begin();
            _createdThisFrame = 0;
            _textRebuilds=0;_textStarted=Time.realtimeSinceStartupAsDouble;
            _creationStarted = Time.realtimeSinceStartupAsDouble;
            int frame = Time.frameCount;
            bool show = !RoaGameBootstrap.BlocksWorldHud && Player != null && Player.gameObject.activeInHierarchy
                && !(RoaGameBootstrap.Active != null && RoaGameBootstrap.Active.FrontendVisible);
            Camera camera = WorldCamera != null ? WorldCamera : Camera.main;
            if (show && camera != null)
            {
                _nameHudRects.Clear();
                _batchPlates.Clear();
                var bootstrap = RoaGameBootstrap.Active;
                if (bootstrap != null)
                {
                    bootstrap.HudCanvas?.CollectOccupiedScreenRects(_nameHudRects);
                    bootstrap.ShiftAndDetector?.CollectOccupiedScreenRects(_nameHudRects);
                    bootstrap.WorldActivityCanvas?.CollectOccupiedScreenRects(_nameHudRects);
                    bootstrap.Combat?.FeedbackCanvas?.CollectNoticeScreenRects(_nameHudRects);
                }
                _entries.Clear();
                bool mobile = RoaGameBootstrap.Active?.MobileControls?.ControlsEnabled == true;
                float maxDistance = Mathf.Min(MaxDistance, mobile ? 14f : 20f);
                Enemies?.CollectNameplates(_entries, Player.transform.position, maxDistance);
                RemotePlayers?.CollectNameplates(_entries, Player.transform.position, maxDistance);
                // Свой персонаж: ник и здоровье над головой, как у остальных игроков.
                if (Hud != null && Hud.HasState && (bootstrap?.HudCanvas?.DesktopField != true && (!mobile || bootstrap?.HudCanvas?.DetailsVisible == true)))
                    _entries.Add(new Entry
                    {
                        Key = "self",
                        Name = string.IsNullOrEmpty(Hud.Name) ? "Странник" : Hud.Name,
                        Hp = Hud.Hp,
                        MaxHp = Hud.MaxHp,
                        Level = Hud.Level,
                        World = Player.transform.position + Vector3.up * 2.05f,
                        IsPlayer = true,
                        IsSelf = true
                    });
                Vector3 origin = Player.transform.position;
                bool awareness = Socket?.Session?.Self?["talentRanks"]?["awareness"]?.ToObject<int>() > 0;
                _liveKeys.Clear();
                foreach (Entry entry in _entries) if (!string.IsNullOrEmpty(entry.Key)) _liveKeys.Add(entry.Key);
                _releasedKeys.Clear();
                foreach (var pair in _actors)
                    if (!_liveKeys.Contains(pair.Key)) { pair.Value.Key = null; _releasedKeys.Add(pair.Key); }
                foreach (string key in _releasedKeys) _actors.Remove(key);
                _crowdLayout.Begin(_entries,origin,Combat?.ArtifactAimTargetId,
                    mobile || QualitySettings.GetQualityLevel()<=1);
                if(_crowdLayout.ReducedCrowd)foreach(Entry entry in _entries)
                {
                    if(!_crowdLayout.IsFocus(entry))continue;
                    Vector3 focused=camera.WorldToScreenPoint(entry.World);
                    if(focused.z>0&&focused.x>=0&&focused.x<=Screen.width&&focused.y>=0&&focused.y<=Screen.height)
                        _crowdLayout.ReserveFocus(AnchorScreenRect(new Vector2(focused.x,Screen.height-focused.y)));
                }
                foreach (Entry entry in _entries)
                {
                    if (string.IsNullOrEmpty(entry.Key)) continue;
                    Vector3 screen = camera.WorldToScreenPoint(entry.World);
                    if (screen.z <= 0f || screen.x < 0f || screen.x > Screen.width || screen.y < 0f || screen.y > Screen.height) continue;
                    // Name and health share one root at the actor's screen position.
                    // Nearby actors may overlap, but neither label leaves its model.
                    Rect rect = AnchorScreenRect(
                        new Vector2(screen.x, Screen.height - screen.y));
                    if(!_crowdLayout.Place(entry,rect))continue;

                    Plate plate = ActorPlate(entry.Key);
                    if (plate == null) continue;
                    plate.VisibleFrame = frame;
                    if (plate.ApocalypseInfo==null && !plate.Root.activeSelf) plate.Root.SetActive(true);
                    float distance = Vector3.Distance(origin, entry.World);
                    bool contentChanged = !plate.HasContent || plate.Awareness != awareness || !SameContent(plate.Content, entry);
                    if (contentChanged)
                    {
                        plate.Presentation = ResolvePresentation(entry, awareness, distance, maxDistance);
                        plate.Content = entry; plate.Awareness = awareness; plate.HasContent = true;
                    }
                    Presentation presentation = plate.Presentation;
                    float currentAlpha = PresentationAlpha(entry.IsSelf, distance, maxDistance);
                    Vector2 position = new Vector2(rect.x + rect.width * .5f, Screen.height - rect.yMax);
                    if (plate.ApocalypseInfo != null)
                    {
                        bool textChanged=!plate.TextReady || plate.TextRevision!=_glyphRevision || !SameTextContent(plate.TextContent,entry);
                        if(textChanged && (_textRebuilds==0 || _textRebuilds<8 && Time.realtimeSinceStartupAsDouble-_textStarted<.0015))
                        {
                            UpdateSharedText(plate,entry);
                            _textRebuilds++;
                        }
                        _batchPlates.Add(new BatchPlate
                        {
                            Plate = plate, Position = position, NamePosition = position, Alpha = currentAlpha,
                            NameOnly = entry.NameOnly, Health = HealthFillFraction(entry.Hp, entry.MaxHp)
                        });
                        continue;

                    }
                    plate.Name.gameObject.SetActive(presentation.ShowName);
                    plate.Name.text = presentation.ShowName
                        ? DisplayActorName(entry.Name, "", !entry.IsPlayer) : string.Empty;
                    plate.Faction.gameObject.SetActive(presentation.ShowFaction);
                    plate.Faction.text = presentation.ShowFaction ? entry.Faction : string.Empty;
                    plate.Health.gameObject.SetActive(presentation.ShowHealthText && !entry.NameOnly);
                    plate.HealthTrack.gameObject.SetActive(!entry.NameOnly);
                    plate.Health.text = presentation.HealthText;
                    float width = presentation.Width;
                    RectTransform nameRect = plate.Name.rectTransform;
                    nameRect.sizeDelta = new Vector2(width, 14f);
                    plate.Rect.sizeDelta = new Vector2(width, presentation.Height);
                    plate.Rect.anchoredPosition = new Vector2(rect.x + rect.width * 0.5f, Screen.height - rect.yMax);
                    float alpha = currentAlpha;
                    Color nameColor = entry.IsPlayer ? NamePlayer : entry.Hostile ? NameHostile : NameInk;
                    plate.Name.color = new Color(nameColor.r, nameColor.g, nameColor.b, alpha);
                    Color factionColor = entry.Hostile ? NameHostile : HealthInk;
                    plate.Faction.color = new Color(factionColor.r, factionColor.g, factionColor.b, alpha);
                    float ratio = entry.Hp / (float)Mathf.Max(1, entry.MaxHp);
                    Color healthColor = ratio <= 0.34f ? HealthCritical : ratio <= 0.72f ? HealthHurt : HealthInk;
                    plate.HealthTrack.color = new Color(0.015f, 0.018f, 0.014f, alpha * 0.86f);
                    plate.HealthFill.color = new Color(healthColor.r, healthColor.g, healthColor.b, alpha);
                    plate.HealthFill.fillAmount = HealthFillFraction(entry.Hp, entry.MaxHp);
                    RectTransform trackRect = plate.HealthTrack.rectTransform;
                    trackRect.sizeDelta = new Vector2(width,
                        presentation.ShowHealthText ? 8f : 5f);
                    plate.Health.color = new Color(1f, 1f, 0.94f, alpha);
                    RectTransform healthRect = plate.Health.rectTransform;
                    healthRect.anchorMin = healthRect.anchorMax = new Vector2(0.5f, 0f);
                    healthRect.pivot = new Vector2(0.5f, 0f);
                    healthRect.sizeDelta = new Vector2(trackRect.sizeDelta.x, 12f);
                    healthRect.anchoredPosition = Vector2.zero;
                    float rowY = presentation.ShowHealthText ? 12f : 7f;
                    RectTransform factionRect = plate.Faction.rectTransform;
                    factionRect.anchorMin = factionRect.anchorMax = new Vector2(0.5f, 0f);
                    factionRect.pivot = new Vector2(0.5f, 0f);
                    factionRect.sizeDelta = new Vector2(width, 14f);
                    factionRect.anchoredPosition = new Vector2(0f, rowY);
                    nameRect.anchorMin = nameRect.anchorMax = new Vector2(0.5f, 0f);
                    nameRect.pivot = new Vector2(0f, 0f);
                    nameRect.sizeDelta = new Vector2(width, 14f);
                    nameRect.anchoredPosition = new Vector2(-width * 0.5f,
                        rowY + (presentation.ShowFaction ? 14f : 0f));
                }
                DrawBatchPlates();
            }
            foreach (Plate plate in _pool)
                if (plate.VisibleFrame != frame && plate.Root.activeSelf) plate.Root.SetActive(false);
            _graphics.End();
            RefreshHint(show);
        }

        // Bounds come from already captured glyph/template vertices, only when
        // text is rebuilt. Placement never regenerates TMP meshes or moves the actor.
        private static bool CachedShapeBounds(RoaNameplateGraphics.Shape[] shapes, out Rect bounds)
        {
            bounds = default;
            bool found = false;
            if (shapes == null) return false;
            foreach (var shape in shapes)
                if (shape?.Vertices != null)
                    foreach (UIVertex vertex in shape.Vertices)
                    {
                        Vector3 p = vertex.position;
                        if (!found) { bounds = new Rect(p.x, p.y, 0f, 0f); found = true; }
                        else bounds = Rect.MinMaxRect(Mathf.Min(bounds.xMin, p.x), Mathf.Min(bounds.yMin, p.y),
                            Mathf.Max(bounds.xMax, p.x), Mathf.Max(bounds.yMax, p.y));
                    }
            return found && bounds.width > 0f && bounds.height > 0f;
        }

        private static void IncludeCachedShapeBounds(RoaNameplateGraphics.Shape[] shapes,
            ref Rect bounds, ref bool found)
        {
            if (!CachedShapeBounds(shapes, out Rect other)) return;
            bounds = found ? Rect.MinMaxRect(Mathf.Min(bounds.xMin, other.xMin), Mathf.Min(bounds.yMin, other.yMin),
                Mathf.Max(bounds.xMax, other.xMax), Mathf.Max(bounds.yMax, other.yMax)) : other;
            found = true;
        }

        private static Rect NameScreenRect(Rect local, Vector2 position, float screenHeight) =>
            new Rect(position.x + local.xMin, screenHeight - position.y - local.yMax, local.width, local.height);

        // Exactly one adjacent alternative, directly below this actor's own badge.
        // No fit retains the original placement; never detach names across the screen.
        internal static float AdjacentNameOffset(Rect name, Rect body, Vector2 position,
            List<Rect> occupied, Rect safeArea, float screenHeight)
        {
            Rect normal = NameScreenRect(name, position, screenHeight);
            bool overlaps = false;
            for (int i = 0; i < occupied.Count; i++)
                if (normal.Overlaps(occupied[i])) { overlaps = true; break; }
            if (!overlaps) return 0f;
            float offset = body.yMin - 4f - name.yMax;
            if (offset >= 0f || offset < -64f) return 0f;
            Rect candidate = NameScreenRect(name, position + new Vector2(0f, offset), screenHeight);
            Rect safe = new Rect(safeArea.xMin, screenHeight - safeArea.yMax, safeArea.width, safeArea.height);
            if (candidate.xMin < safe.xMin || candidate.xMax > safe.xMax
                || candidate.yMin < safe.yMin || candidate.yMax > safe.yMax) return 0f;
            for (int i = 0; i < occupied.Count; i++)
                if (candidate.Overlaps(occupied[i])) return 0f;
            return offset;
        }

        public static Rect AnchorScreenRect(Vector2 point)
        {
            const float width = 190f;
            const float height = 88f;
            return new Rect(point.x - width * 0.5f, point.y - height - 8f,
                width, height);
        }

        private static string CompactHealthState(int hp, int maxHp)
        {
            if (hp <= 0) return "при смерти";
            float ratio = hp / (float)Mathf.Max(1, maxHp);
            if (ratio >= 0.995f) return string.Empty;
            if (ratio >= 0.8f) return "царапина";
            if (ratio >= 0.5f) return "ранен";
            if (ratio >= 0.3f) return "тяжело";
            if (ratio >= 0.1f) return "критично";
            return "при смерти";
        }

    }
}
