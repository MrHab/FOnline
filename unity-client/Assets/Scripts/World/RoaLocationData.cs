using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace RealmOfAshes.World
{
    // Модель авторской локации. Источник — data/locations/*.json на сервере,
    // отдаётся клиенту через GET /api/locations (server.js:1560).
    //
    // Формат уже декларативный: каждый объект несёт готовый URL на GLB, мировую
    // позицию, поворот, масштаб и режим коллизии. Портировать нечего — Unity читает
    // ровно тот же JSON, что и Three.js-клиент. Это главная причина, по которой
    // перенос клиента реалистичен: авторский контент не конвертируется вообще.

    public sealed class LocationDefinition
    {
        [JsonProperty("schema")] public string Schema;
        [JsonProperty("version")] public int Version;
        [JsonProperty("id")] public string Id;
        [JsonProperty("name")] public string Name;
        [JsonProperty("seed")] public long Seed;
        [JsonProperty("safe")] public bool Safe;
        [JsonProperty("pvpMode")] public string PvpMode;
        [JsonProperty("kind")] public string Kind;
        [JsonProperty("encounterOnly")] public bool EncounterOnly;
        [JsonProperty("randomTemplate")] public bool RandomTemplate;
        [JsonProperty("runtimeMode")] public string RuntimeMode;
        [JsonProperty("worldSiteInstance")] public bool WorldSiteInstance;
        [JsonProperty("templateLocationId")] public string TemplateLocationId;
        [JsonProperty("noRespawn")] public bool NoRespawn;
        /// <summary>false — край места закрыт сюжетом (поле данных сохранило старое имя).</summary>
        [JsonProperty("allowGlobalMapExit")] public bool? AllowEdgeExit;
        [JsonProperty("enemyCap")] public int EnemyCap;
        [JsonProperty("spawnCount")] public int SpawnCount;
        [JsonProperty("visualProfile")] public JObject VisualProfile;
        [JsonProperty("playableBounds")] public PlayableBoundsDefinition PlayableBounds;

        [JsonProperty("ground")] public GroundDefinition Ground;
        [JsonProperty("map")] public MapDefinition Map;
        [JsonProperty("grid")] public GridDefinition Grid;
        [JsonProperty("spawn")] public TileCoord Spawn;
        [JsonProperty("entryFromWorld")] public TileCoord EntryFromWorld;
        [JsonProperty("exit")] public LocationTransition Exit;
        [JsonProperty("transitions")] public List<LocationTransition> Transitions = new List<LocationTransition>();

        [JsonProperty("worldZones")] public List<WorldZone> WorldZones = new List<WorldZone>();
        [JsonProperty("objects")] public List<LocationObject> Objects = new List<LocationObject>();
        [JsonProperty("containers")] public JArray Containers;
        [JsonProperty("alifeLairs")] public JArray AlifeLairs;
        [JsonProperty("storage")] public JObject Storage;

        /// <summary>Зона мира, собранная конструктором: сцены Unity у неё нет, объекты — префабы набора.</summary>
        [JsonProperty("generated")] public bool Generated;
        [JsonProperty("revision")] public string Revision;
        /// <summary>Блок зоны мира: ворота, куски, граф троп nav {nodes, links}.</summary>
        [JsonProperty("zone")] public JObject Zone;
        /// <summary>
        /// Площадки мест, стоящих прямо в зоне (src/server/zone-sites.js): {id, name, kind,
        /// safe, x, z, halfX, halfZ, rotationY}. Безопасный островок — safe.
        /// </summary>
        [JsonProperty("sites")] public JArray Sites;

        /// <summary>Место внутри зоны мира: куда выводит его край.</summary>
        [JsonProperty("parentZone")] public ParentZoneInfo ParentZone;

        /// <summary>
        /// Зона комнаты точки мира (событие, бой, встреча в угодьях): её присылает
        /// состояние мира, потому что шаблон локации один на много точек.
        /// </summary>
        [JsonIgnore] public ParentZoneInfo RoomParentZone;

        /// <summary>Куда выводит край места: зона комнаты точки мира, иначе зона места.</summary>
        [JsonIgnore]
        public ParentZoneInfo ExitZone { get { return RoomParentZone ?? ParentZone; } }

        [JsonIgnore]
        public bool CanExitAtEdge { get { return AllowEdgeExit != false; } }

        /// <summary>Город занимает сектор целиком; выходят из него порталами у ворот.</summary>
        [JsonProperty("cityZone")] public bool CityZone;

        /// <summary>
        /// Полоса перехода зоны на стороне `side` («north» — старшие tz, +z; «west» —
        /// малые tx): ворота этой стороны ведут в соседнюю зону сплошным краем. null — нет.
        /// </summary>
        public LocationTransition EdgeStrip(string side)
        {
            if (Transitions == null) return null;
            foreach (LocationTransition row in Transitions)
                if (row != null && row.IsEdgeStrip && string.Equals(row.Direction, side, StringComparison.Ordinal)) return row;
            return null;
        }

        /// <summary>У зоны есть хоть одна полоса перехода в соседнюю зону.</summary>
        [JsonIgnore]
        public bool HasEdgeStrips
        {
            get
            {
                if (Transitions == null) return false;
                foreach (LocationTransition row in Transitions)
                    if (row != null && row.IsEdgeStrip) return true;
                return false;
            }
        }

        /// <summary>
        /// map.width/map.depth are authored in world metres (76 for the standard
        /// 38x38 map), while all server snapshots address tiles. Keep the conversion
        /// in one place so render, fog, minimap and interactions cannot drift apart.
        /// </summary>
        [JsonIgnore]
        public float TileStep
        {
            // grid.step controls authoring snap; server snapshots always use TILE=2.
            get { return RoaCoords.Tile; }
        }

        [JsonIgnore]
        public int TileWidth
        {
            get
            {
                float metres = Map != null && Map.TechnicalWidth > 0
                    ? Map.TechnicalWidth
                    : (Map != null && Map.Width > 0 ? Map.Width : 76f);
                return System.Math.Max(1, (int)System.Math.Floor(metres / RoaCoords.Tile + 0.5f));
            }
        }

        [JsonIgnore]
        public int TileDepth
        {
            get
            {
                float metres = Map != null && Map.TechnicalDepth > 0
                    ? Map.TechnicalDepth
                    : (Map != null && Map.Depth > 0 ? Map.Depth : 76f);
                return System.Math.Max(1, (int)System.Math.Floor(metres / RoaCoords.Tile + 0.5f));
            }
        }

        [JsonIgnore]
        public float WorldWidth
        {
            get
            {
                if (Map != null && Map.TechnicalWidth > 0) return Map.TechnicalWidth;
                return Map != null && Map.Width > 0 ? Map.Width : TileWidth * TileStep;
            }
        }

        [JsonIgnore]
        public float WorldDepth
        {
            get
            {
                if (Map != null && Map.TechnicalDepth > 0) return Map.TechnicalDepth;
                return Map != null && Map.Depth > 0 ? Map.Depth : TileDepth * TileStep;
            }
        }
    }

    public sealed class GroundDefinition
    {
        [JsonProperty("preset")] public string Preset;
        [JsonProperty("label")] public string Label;
        [JsonProperty("texture")] public string Texture;
    }

    public sealed class MapDefinition
    {
        [JsonProperty("width")] public int Width;
        [JsonProperty("depth")] public int Depth;
        [JsonProperty("technicalWidth")] public int TechnicalWidth;
        [JsonProperty("technicalDepth")] public int TechnicalDepth;

        /// <summary>Пока встречается только "center". Другое значение — повод остановиться, а не догадываться.</summary>
        [JsonProperty("origin")] public string Origin;
    }

    public sealed class PlayableBoundsDefinition
    {
        [JsonProperty("minX")] public int MinX;
        [JsonProperty("minZ")] public int MinZ;
        [JsonProperty("maxX")] public int MaxX;
        [JsonProperty("maxZ")] public int MaxZ;
        [JsonProperty("width")] public int Width;
        [JsonProperty("height")] public int Height;
    }

    public sealed class GridDefinition
    {
        [JsonProperty("snap")] public bool Snap;
        [JsonProperty("step")] public float Step;
    }

    public sealed class TileCoord
    {
        [JsonProperty("tx")] public int Tx;
        [JsonProperty("tz")] public int Tz;
    }

    public sealed class WorldZone
    {
        [JsonProperty("id")] public string Id;
        [JsonProperty("label")] public string Label;
        /// <summary>Тип зоны места, например factionPlatform (платформа фракции в Сердцевине).</summary>
        [JsonProperty("type")] public string Type;
        [JsonProperty("factionId")] public string FactionId;
        [JsonProperty("tx")] public int Tx;
        [JsonProperty("tz")] public int Tz;
        [JsonProperty("radius")] public float Radius;
    }

    /// <summary>Зона мира за краем места: её номер, название, цвет и точка входа.</summary>
    public sealed class ParentZoneInfo
    {
        [JsonProperty("id")] public string Id;
        [JsonProperty("n")] public int N;
        [JsonProperty("title")] public string Title;
        [JsonProperty("mode")] public string Mode;
        [JsonProperty("entryKey")] public string EntryKey;
        [JsonProperty("targetZoneRules")] public JObject TargetZoneRules;
    }

    public sealed class LocationTransition
    {
        [JsonProperty("id")] public string Id;
        [JsonProperty("type")] public string Type;
        /// <summary>Ворота зоны срабатывают, когда игрок входит в проём (type zoneGate).</summary>
        [JsonProperty("auto")] public bool Auto;
        [JsonProperty("direction")] public string Direction;
        [JsonProperty("label")] public string Label;
        [JsonProperty("sceneVisual")] public bool SceneVisual;
        [JsonProperty("to")] public string To;
        [JsonProperty("entryKey")] public string EntryKey;
        [JsonProperty("tx")] public int Tx;
        [JsonProperty("tz")] public int Tz;
        [JsonProperty("radius")] public float Radius;

        /// <summary>
        /// Как проходят ворота: «edge» — сплошной полосой по всей стороне зоны
        /// (переход в соседнюю зону), «portal» — светящимся порталом (город).
        /// </summary>
        [JsonProperty("crossing")] public string Crossing;
        [JsonProperty("activationBounds")] public LocationTransitionBounds ActivationBounds;

        [JsonIgnore] public bool IsEdgeStrip { get { return string.Equals(Crossing, "edge", StringComparison.Ordinal); } }

        /// <summary>Режим зоны за переходом: сервер присылает его вместе с переходом.</summary>
        [JsonProperty("targetPvpMode")] public string TargetPvpMode;

        /// <summary>Полные правила зоны за переходом (потери, PvP, доступ).</summary>
        [JsonProperty("targetZoneRules")] public JObject TargetZoneRules;
    }

    [Serializable]
    public sealed class LocationTransitionBounds
    {
        [JsonProperty("minX")] public float MinX;
        [JsonProperty("maxX")] public float MaxX;
        [JsonProperty("minZ")] public float MinZ;
        [JsonProperty("maxZ")] public float MaxZ;
        [JsonProperty("yawDegrees")] public float YawDegrees;
        [JsonIgnore] public bool IsValid => !float.IsNaN(MinX) && !float.IsNaN(MaxX) && !float.IsNaN(MinZ) && !float.IsNaN(MaxZ)
            && !float.IsInfinity(MinX) && !float.IsInfinity(MaxX) && !float.IsInfinity(MinZ) && !float.IsInfinity(MaxZ)
            && !float.IsNaN(YawDegrees) && !float.IsInfinity(YawDegrees) && MaxX > MinX && MaxZ > MinZ;
        private UnityEngine.Vector3 InBoundsAxes(UnityEngine.Vector3 p)
        {
            if (YawDegrees == 0f) return p;
            var center = new UnityEngine.Vector3((MinX + MaxX) * .5f, p.y, (MinZ + MaxZ) * .5f);
            return center + UnityEngine.Quaternion.AngleAxis(-YawDegrees, UnityEngine.Vector3.up) * (p - center);
        }
        public bool Contains(UnityEngine.Vector3 p)
        {
            p = InBoundsAxes(p);
            return IsValid && p.x >= MinX && p.x <= MaxX && p.z >= MinZ && p.z <= MaxZ;
        }
        public float Distance(UnityEngine.Vector3 p)
        {
            p = InBoundsAxes(p);
            return UnityEngine.Vector2.Distance(new UnityEngine.Vector2(p.x, p.z),
                new UnityEngine.Vector2(UnityEngine.Mathf.Clamp(p.x, MinX, MaxX), UnityEngine.Mathf.Clamp(p.z, MinZ, MaxZ)));
        }
        public UnityEngine.Vector3 Center => RoaCoords.ToUnity((MinX + MaxX) / 2, (MinZ + MaxZ) / 2);
    }

    public sealed class Vec3
    {
        [JsonProperty("x")] public float X;
        [JsonProperty("y")] public float Y;
        [JsonProperty("z")] public float Z;
    }

    public sealed class Vec2Xz
    {
        [JsonProperty("x")] public float X;
        [JsonProperty("z")] public float Z;
    }

    public sealed class LocationObject
    {
        [JsonProperty("id")] public string Id;
        [JsonProperty("model")] public string Model;
        /// <summary>Ключ префаба набора зон (data/zones/kit.json); только у объектов сгенерированных зон.</summary>
        [JsonProperty("prefab")] public string Prefab;
        [JsonProperty("name")] public string Name;
        [JsonProperty("kind")] public string Kind;

        /// <summary>Путь вида /assets/models/wasteland/trader_npc.glb — относительно origin сервера.</summary>
        [JsonProperty("url")] public string Url;

        [JsonProperty("position")] public Vec3 Position;
        [JsonProperty("rotation")] public Vec3 Rotation;
        [JsonProperty("scale")] public Vec3 Scale;

        /// <summary>"solid", "none" и прочие режимы. Определяет, ставить ли коллайдер.</summary>
        [JsonProperty("collision")] public string Collision;
        [JsonProperty("playerCollision")] public JToken PlayerCollision;
        [JsonProperty("movementCollision")] public JToken MovementCollision;

        /// <summary>Подсказка при наведении: что это и зачем оно в городе (конструктор городов).</summary>
        [JsonProperty("hover")] public JObject Hover;

        [JsonProperty("tags")] public List<string> Tags = new List<string>();
        [JsonProperty("footprint")] public Vec2Xz Footprint;
        [JsonProperty("placement")] public JObject Placement;
        [JsonProperty("interactive")] public JObject Interactive;
        [JsonProperty("resourceType")] public string ResourceType;
        [JsonProperty("resource")] public string Resource;
        [JsonProperty("craftingStations")] public List<string> CraftingStations = new List<string>();

        /// <summary>Заполнено только у NPC и врагов: фракция, диалог, торговый профиль и т.д.</summary>
        [JsonProperty("entity")] public JObject Entity;

        [JsonProperty("vision")] public JObject Vision;

        /// <summary>
        /// role: wall / window / roof / floor и флаг losBlocking. Ни одна из текущих
        /// локаций этого не задаёт, но сервер поле читает (server.js:12292), а разбор
        /// здания на роли — штатный способ не накрывать игрока его же крышей.
        /// </summary>
        [JsonProperty("occlusion")] public JObject Occlusion;

        /// <summary>
        /// Явный размер коллизии в метрах, приоритетнее footprint. Пишется двумя
        /// способами — width/depth и x/z, — поэтому разбирается вручную.
        /// </summary>
        [JsonProperty("collisionSize")] public JObject CollisionSize;
        [JsonProperty("collisionParts")] public JArray CollisionParts;

        public bool HasTag(string tag)
        {
            return Tags != null && Tags.Contains(tag);
        }

        /// <summary>
        /// NPC и враги приходят в objects вместе с декорациями, но их позиции авторитетно
        /// задаёт сервер через enemySnapshot. Статическую геометрию грузим из локации,
        /// живых существ — нет, иначе получим дубли.
        /// </summary>
        public bool IsLiveEntity()
        {
            string kind = Entity?["kind"]?.ToString().Trim().ToLowerInvariant() ?? string.Empty;
            if (kind == "npc" || kind == "enemy" || kind == "monster") return true;

            if (Tags != null)
            {
                foreach (string rawTag in Tags)
                {
                    string tag = (rawTag ?? string.Empty).ToLowerInvariant();
                    if (tag == "npc" || tag == "enemy" || tag == "monster" || tag == "living"
                        || tag == "friendly" || tag == "guard" || tag == "merchant" || tag == "trader")
                        return true;
                }
            }

            string model = (Model ?? string.Empty).ToLowerInvariant();
            return model.StartsWith("enemy") || model.StartsWith("npc") || model.StartsWith("tradernpc")
                || model.StartsWith("caravanmerchant") || model.StartsWith("caravanguard")
                || model.StartsWith("klimpatrolguard") || model.StartsWith("wastelandsettler");
        }
    }
}
