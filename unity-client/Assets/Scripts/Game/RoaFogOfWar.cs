using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using UnityEngine;
using RealmOfAshes.World;

namespace RealmOfAshes.Game
{
    /// <summary>
    /// Единый источник игровой видимости: туман войны и линия видимости.
    ///
    /// Портирует rebuildRtsFogOfWar(), markVisibilityRay()
    /// и perceptionTileVisionRadius() из 09_update_fog_movement_ai.js:483–612.
    ///
    /// Камера и туман решают РАЗНЫЕ задачи: камера определяет, что попало
    /// на экран, а туман — какую игровую информацию персонаж имеет право
    /// видеть. Экранное открытие стены не может показать сущность, которую
    /// закрыл gameplay LOS (docs/wiki/CAMERA_AND_VISION.md).
    ///
    /// Скрываются только динамические сущности: NPC, враги, другие игроки,
    /// трупы, предметы на земле, контейнеры. Статика не исчезает.
    /// </summary>
    public sealed class RoaFogOfWar : MonoBehaviour
    {
        public RoaLocationLoader Loader;
        private int _mapWidth = 64;
        private int _mapDepth = 64;

        private readonly HashSet<int> _blockTiles = new HashSet<int>();
        private readonly HashSet<int> _coverTiles = new HashSet<int>();
        private readonly HashSet<int> _authoredBlockTiles = new HashSet<int>();
        private readonly HashSet<int> _authoredCoverTiles = new HashSet<int>();
        private readonly HashSet<int> _visible = new HashSet<int>();
        private readonly HashSet<int> _explored = new HashSet<int>();

        // Один динамический меш вместо сотен GameObject: два submesh для
        // невидимых клеток и видимых препятствий.
        private GameObject _overlayRoot;
        private Mesh _overlayMesh;
        private Material _fogMaterial;
        private Material _blockMaterial;

        // Local visibility presentation only. This texture never participates in gameplay LOS.
        private bool _smoothVisualFog;
        private bool _shelterGround;
        private Texture2D _smoothFogMask;
        private Color32[] _smoothMaskPixels, _smoothMaskPrevious;
        private bool _smoothMaskUploaded;
        public int VisualMaskUploads { get; private set; }

        private readonly List<Vector3> _overlayVertices = new List<Vector3>(2400);
        private readonly List<int> _fogTriangles = new List<int>(3600);
        private readonly List<int> _blockTriangles = new List<int>(1200);

        private RoaSurfaceOverlaySampler _overlaySurface;
        private float _overlayReferenceFeet = float.NaN;
        private int _lastFeetLayer = int.MinValue;
        private readonly Dictionary<Vector2, float> _overlayHeights = new Dictionary<Vector2, float>();
        private sealed class OverlayTile
        {
            public Vector3[] Vertices;
            public int[] Triangles;
            public bool Block, ReferenceDependent;
            public int FeetLayer;
        }
        private readonly Dictionary<int, OverlayTile> _tileGeometry = new Dictionary<int, OverlayTile>();
        private readonly List<OverlayTile> _shownTiles = new List<OverlayTile>();
        private readonly List<OverlayTile> _nextTiles = new List<OverlayTile>();
        private readonly List<int> _expiredTiles = new List<int>();
        private readonly List<Vector3> _tileVertices = new List<Vector3>();
        private readonly List<int> _tileTriangles = new List<int>();
        private readonly List<Vector3> _surfaceTriangles = new List<Vector3>();
        private readonly Dictionary<Vector3Int, int> _tileVertexIndices = new Dictionary<Vector3Int, int>();
        private bool _buildingReferenceDependent;

        private const float OverlayY = 0.16f;
        private const float OverlayScale = 0.985f;

        private int _lastTx = int.MinValue;
        private int _lastTz = int.MinValue;
        private bool _lastCrouching;
        private int _lastRadius;
        private int _lastSubTileX = int.MinValue;
        private int _lastSubTileZ = int.MinValue;
        private float _nextSubTileRefreshAt;
        private float _nextSafetyRefreshAt;

        private const float SubTileRefreshSeconds = 0.14f;
        private const float SafetyRefreshSeconds = 2.4f;

        /// <summary>Растёт при каждом пересчёте набора видимых тайлов — для кэшей.</summary>
        public int Version { get; private set; }

        /// <summary>Текущий радиус обзора в тайлах. Для диагностики.</summary>
        public int Radius { get; private set; }

        /// <summary>Сколько тайлов видно сейчас. Для диагностики.</summary>
        public int VisibleCount { get { return _visible.Count; } }

        /// <summary>Число затемнённых тайлов вокруг наблюдателя. Для диагностики.</summary>
        public int VisualFogCount { get; private set; }

        /// <summary>Число подсвеченных тайлов-препятствий. Для диагностики.</summary>
        public int VisualBlockCount { get; private set; }
        public int VisualMeshUpdates { get; private set; }
        public int VisualTileBuilds { get; private set; }

        [Tooltip("Показывать мягкое затенение невидимых тайлов на уровне земли.")]
        public bool ShowVisualFog = true;

        /// <summary>Восприятие персонажа: приходит из авторитетного SPECIAL.</summary>
        public int Perception { get; set; } = 5;
        public float FoodPerception { get; set; }

        /// <summary>Ранг перка «Бдительность».</summary>
        public int Vigilance { get; set; }

        public bool Ready { get; private set; }

        /// <summary>
        /// Наблюдатель. Пока он назначен, туман сам держится в актуальном
        /// состоянии, и порядок Update у компонентов перестаёт что-либо значить.
        /// </summary>
        public RoaPlayerController Observer;

        private int _observerFrame = -1;

        private void OnEnable()
        {
            // При смене локации компонент включается раньше, чем
            // загружена новая локальная сцена. Старый меш в этот промежуток
            // показывать нельзя — Rebuild включит уже пересчитанный слой.
            if (_overlayRoot != null) _overlayRoot.SetActive(false);
        }

        private void OnDisable()
        {
            if (_overlayRoot != null) _overlayRoot.SetActive(false);
        }

        private void OnDestroy()
        {
            DestroyRuntime(_overlayMesh);
            DestroyRuntime(_fogMaterial);
            DestroyRuntime(_blockMaterial);
            DestroyRuntime(_smoothFogMask);
        }

        private void Update()
        {
            EnsureCurrent();
        }

        /// <summary>
        /// Пересчитать туман, если в этом кадре он ещё не считался.
        ///
        /// Вызывается и из Update, и из каждого запроса видимости. Без этого
        /// ответ зависел бы от того, чей Update Unity выполнил раньше, — а такой
        /// порядок не задан и меняется от сборки к сборке.
        /// </summary>
        private void EnsureCurrent()
        {
            if (Observer == null) return;
            if (_observerFrame == Time.frameCount) return;

            _observerFrame = Time.frameCount;

            Perception = Observer.Perception;
            FoodPerception = Observer.FoodPerception;
            Vigilance = Observer.Vigilance;

            Rebuild(Observer.transform.position, Observer.Crouching,
                Observer.HasConcussion, Observer.HasInfection);
        }

        /// <summary>
        /// Собрать карту препятствий из авторской локации. Объект перекрывает
        /// обзор, если у него vision.mode = "block" (или blocks = true);
        /// "cover" перекрывает только для присевших.
        /// </summary>
        public void Build(LocationDefinition location)
        {
            Build(location, null);
        }

        public void Build(LocationDefinition location, JArray authoritativeMap)
        {
            _blockTiles.Clear();
            _coverTiles.Clear();
            _authoredBlockTiles.Clear();
            _authoredCoverTiles.Clear();
            _visible.Clear();
            _explored.Clear();
            _lastTx = int.MinValue;
            _overlaySurface = null;
            _lastFeetLayer = int.MinValue;
            _overlayHeights.Clear();
            _tileGeometry.Clear();
            _shownTiles.Clear();
            VisualMeshUpdates = VisualTileBuilds = 0;
            _lastSubTileX = int.MinValue;
            _lastSubTileZ = int.MinValue;
            _nextSubTileRefreshAt = 0f;
            _nextSafetyRefreshAt = 0f;
            Ready = false;
            ClearVisualOverlay();

            // Every loaded local location uses the same continuous presentation.
            // Visibility/exploration and entity LOS still use the exact tile sets below.
            bool smooth = location != null;
            _shelterGround = location != null && location.Safe && location.Kind == "personalBase";
            if (_smoothVisualFog != smooth)
            {
                // A location switch must not retain another presentation's shader.
                DestroyRuntime(_overlayRoot); DestroyRuntime(_overlayMesh);
                DestroyRuntime(_fogMaterial); DestroyRuntime(_blockMaterial);
                DestroyRuntime(_smoothFogMask);
                _overlayRoot = null; _overlayMesh = null; _fogMaterial = null; _blockMaterial = null;
                _smoothFogMask = null; _smoothMaskPixels = _smoothMaskPrevious = null;
                _smoothVisualFog = smooth;
            }
            _smoothMaskUploaded = false; VisualMaskUploads = 0;
            if (location == null) return;

            _mapWidth = location.TileWidth;
            _mapDepth = location.TileDepth;

            foreach (LocationObject entry in location.Objects)
            {
                // Живых сущностей в разметке нет: их позиции авторитетно
                // задаёт сервер, и обзор они не перекрывают.
                if (entry == null || entry.IsLiveEntity()) continue;

                RoaAuthoredVision.Kind kind = RoaAuthoredVision.Resolve(entry);

                if (kind == RoaAuthoredVision.Kind.Block || kind == RoaAuthoredVision.Kind.Cover)
                {
                    if (kind == RoaAuthoredVision.Kind.Block) MarkFootprint(entry, _authoredBlockTiles);
                    else MarkFootprint(entry, _authoredCoverTiles);
                }
            }

            RebuildTerrainVision(authoritativeMap);

            Ready = true;
            EnsureVisualOverlay();
            Debug.Log("[ROA] Видимость: карта " + _mapWidth + "x" + _mapDepth
                + ", перекрывают обзор " + _blockTiles.Count + " тайлов, укрытий "
                + _coverTiles.Count);
        }

        /// <summary>
        /// Applies tree/full-cover and rock/resource/ruin low-cover flags from the
        /// same authoritative map used by the server and browser. Water deliberately
        /// remains transparent to sight, matching isFullVisionBlockingTile().
        /// </summary>
        public void ApplyWorldMap(JArray authoritativeMap)
        {
            if (!Ready || authoritativeMap == null) return;
            RebuildTerrainVision(authoritativeMap);
            _lastTx = int.MinValue;
        }

        private void RebuildTerrainVision(JArray authoritativeMap)
        {
            _blockTiles.Clear();
            _coverTiles.Clear();
            _blockTiles.UnionWith(_authoredBlockTiles);
            _coverTiles.UnionWith(_authoredCoverTiles);
            if (authoritativeMap == null) return;

            int rows = Mathf.Min(_mapDepth, authoritativeMap.Count);
            for (int tz = 0; tz < rows; tz++)
            {
                JArray row = authoritativeMap[tz] as JArray;
                if (row == null) continue;
                int columns = Mathf.Min(_mapWidth, row.Count);
                for (int tx = 0; tx < columns; tx++)
                {
                    int type = row[tx]?.ToObject<int>() ?? 0;
                    int key = Key(tx, tz);
                    if (type == 1) _blockTiles.Add(key);
                    else if (type == 2 || type == 6 || type == 7 || type == 8 || type == 9)
                        _coverTiles.Add(key);
                }
            }
        }

        /// <summary>
        /// Отметить тайлы, которые занимает объект.
        /// markAuthoredLocationObjectOnClientMap(), 02c:1620.
        ///
        /// Раскладка вокруг центра НЕСИММЕТРИЧНА: при чётном числе клеток лишняя
        /// уходит в плюс (floor вниз, ceil вверх). Симметричное деление съело бы
        /// у каждой стены 10×8 по ряду и оставило в ней щели.
        /// </summary>
        private void MarkFootprint(LocationObject entry, HashSet<int> target)
        {
            // Стены и корпуса сцен Кромки: те же фигуры, что останавливают на сервере.
            // Прямоугольник footprint — размах объекта целиком; у двора это закрыло бы
            // обзор внутри ограды, у кольца — всё, что внутри кольца.
            if (RoaCollisionParts.ForEachTile(entry, _mapWidth, _mapDepth,
                    (x, z) => { if (InBounds(x, z)) target.Add(Key(x, z)); }))
                return;

            Vector3 position = entry.Position != null
                ? RoaCoords.ToUnity(entry.Position.X, entry.Position.Y, entry.Position.Z)
                : Vector3.zero;

            int tx;
            int tz;
            RoaCoords.WorldToTile(position, _mapWidth, _mapDepth, out tx, out tz);

            float width;
            float depth;
            CollisionSize(entry, out width, out depth);

            int cellsX = Mathf.Max(1, Mathf.RoundToInt(width / RoaCoords.Tile));
            int cellsZ = Mathf.Max(1, Mathf.RoundToInt(depth / RoaCoords.Tile));

            int fromX = -Mathf.FloorToInt((cellsX - 1) / 2f);
            int toX = Mathf.CeilToInt((cellsX - 1) / 2f);
            int fromZ = -Mathf.FloorToInt((cellsZ - 1) / 2f);
            int toZ = Mathf.CeilToInt((cellsZ - 1) / 2f);

            for (int dz = fromZ; dz <= toZ; dz++)
            {
                for (int dx = fromX; dx <= toX; dx++)
                {
                    int x = tx + dx;
                    int z = tz + dz;
                    if (InBounds(x, z)) target.Add(Key(x, z));
                }
            }
        }

        /// <summary>
        /// Размер объекта в метрах. authoredObjectCollisionSize(), 02a:1666.
        ///
        /// Приоритет: явный collisionSize → placement.cells (в тайлах) →
        /// footprint (в метрах) → масштаб объекта, где 1.0 значит один тайл.
        /// Габаритов из самих GLB тут нет: они появляются только после загрузки
        /// модели, а туман нужен раньше.
        /// </summary>
        private static void CollisionSize(LocationObject entry, out float width, out float depth)
        {
            if (entry.CollisionSize != null)
            {
                float exactWidth = Number(entry.CollisionSize["width"] ?? entry.CollisionSize["x"]);
                float exactDepth = Number(entry.CollisionSize["depth"] ?? entry.CollisionSize["z"]);

                if (exactWidth > 0f && exactDepth > 0f)
                {
                    width = Mathf.Max(0.4f, exactWidth);
                    depth = Mathf.Max(0.4f, exactDepth);
                    return;
                }
            }

            JToken cells = entry.Placement != null ? entry.Placement["cells"] : null;
            float cellWidth = Number(cells?["x"]) * RoaCoords.Tile;
            float cellDepth = Number(cells?["z"]) * RoaCoords.Tile;

            float scaleX = entry.Scale != null ? Mathf.Abs(entry.Scale.X) : 1f;
            float scaleZ = entry.Scale != null ? Mathf.Abs(entry.Scale.Z) : 1f;

            float footWidth = entry.Footprint != null ? entry.Footprint.X : 0f;
            float footDepth = entry.Footprint != null ? entry.Footprint.Z : 0f;

            width = Mathf.Max(0.45f, cellWidth > 0f ? cellWidth
                : footWidth > 0f ? footWidth
                : Mathf.Max(1f, scaleX) * RoaCoords.Tile);

            depth = Mathf.Max(0.45f, cellDepth > 0f ? cellDepth
                : footDepth > 0f ? footDepth
                : Mathf.Max(1f, scaleZ) * RoaCoords.Tile);
        }

        private static float Number(JToken token)
        {
            if (token == null) return 0f;
            // JValue.ToString() форматирует double текущей культурой (ru-RU даёт "173,3"),
            // и инвариантный разбор такой строки молча возвращал fallback. Числовые токены
            // читаем напрямую, строки разбираем инвариантно.
            if (token.Type == JTokenType.Integer || token.Type == JTokenType.Float) return token.Value<float>();

            float value;
            return float.TryParse(token.ToString(), System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out value) ? value : 0f;
        }

        /// <summary>
        /// Радиус обзора в тайлах. perceptionTileVisionRadius(), 09:483.
        /// Времени суток в игре нет, поэтому ночного штрафа тоже нет.
        /// </summary>
        public int ComputeRadius(bool crouching, bool concussion, bool infection)
        {
            float per = Mathf.Clamp(Perception + FoodPerception, 1, 15);
            float radius = 5.5f + per * 0.7f + Vigilance;

            if (crouching) radius -= 1f;
            if (concussion) radius -= 2f;
            if (infection) radius -= 0.5f;

            // Радиус вдвое меньше «сырого»: камера подведена к модели близко,
            // и полный радиус открывал бы карту далеко за краем экрана.
            // JavaScript Math.round() округляет положительную половину вверх,
            // а Mathf.RoundToInt() — к ближайшему чётному. При PER=5 это было
            // 4 вместо авторских 5 тайлов (4.5 → 4). Все значения здесь
            // положительны, поэтому floor(x + 0.5) точно повторяет web.
            return Mathf.Clamp(Mathf.FloorToInt(radius / 2f + 0.5f), 3, 9);
        }

        /// <summary>
        /// Пересобрать туман от позиции игрока. Смена тайла, стойки и радиуса
        /// применяется сразу; движение внутри тайла квантуется по 0.1 м и
        /// ограничено тем же бюджетом 0.14 с, что у web-клиента.
        /// </summary>
        public void Rebuild(Vector3 playerWorld, bool crouching)
        {
            Rebuild(playerWorld, crouching, false, false);
        }

        /// <summary>Пересобрать туман с авторитетными штрафами травм.</summary>
        public void Rebuild(Vector3 playerWorld, bool crouching, bool concussion, bool infection)
        {
            if (!Ready) return;

            int radius = ComputeRadius(crouching, concussion, infection);

            int tx;
            int tz;
            RoaCoords.WorldToTile(playerWorld, _mapWidth, _mapDepth, out tx, out tz);

            tx = Mathf.Clamp(tx, 0, _mapWidth - 1);
            tz = Mathf.Clamp(tz, 0, _mapDepth - 1);

            Vector3 tileCenter = RoaCoords.TileToWorld(tx, tz, _mapWidth, _mapDepth);
            int subTileX = JsRound((playerWorld.x - tileCenter.x) * 10f);
            int subTileZ = JsRound((playerWorld.z - tileCenter.z) * 10f);
            float feet = playerWorld.y;
            if (Observer != null)
            {
                var controller = Observer.GetComponent<CharacterController>();
                if (controller != null) feet -= controller.height * 0.5f;
            }
            var surface = Loader != null ? Loader.SurfaceOverlay : null;
            int feetLayer = Mathf.RoundToInt(feet * 4f);
            bool visualChanged = surface != _overlaySurface || feetLayer != _lastFeetLayer;
            if (visualChanged)
            {
                if (surface != _overlaySurface) _tileGeometry.Clear();
                _overlaySurface = surface;
                _lastFeetLayer = feetLayer;
                _overlayReferenceFeet = feet;
                _overlayHeights.Clear();
            }
            float now = Time.realtimeSinceStartup;
            bool hardChanged = tx != _lastTx || tz != _lastTz
                || crouching != _lastCrouching || radius != _lastRadius;
            bool subTileChanged = subTileX != _lastSubTileX || subTileZ != _lastSubTileZ;
            bool safetyRefresh = now >= _nextSafetyRefreshAt;

            // Exact OBB doorways depend on the observer's position inside a tile.
            // Do not pay for a full fog pass every frame while running, though.
            if (!hardChanged && !safetyRefresh
                && (!subTileChanged || now < _nextSubTileRefreshAt))
            {
                if (visualChanged) RebuildVisualOverlay(tx, tz, crouching);
                return;
            }

            _lastTx = tx;
            _lastTz = tz;
            _lastSubTileX = subTileX;
            _lastSubTileZ = subTileZ;
            _lastCrouching = crouching;
            _lastRadius = radius;
            _nextSubTileRefreshAt = now + SubTileRefreshSeconds;
            _nextSafetyRefreshAt = now + SafetyRefreshSeconds;
            Radius = radius;

            // Версия растёт на каждый фактический пересчёт. Сравнивать размеры
            // наборов нельзя: разные наборы бывают одинаковой мощности, и кэш,
            // построенный на такой «версии», отдавал бы устаревший ответ.
            Version++;
            _visible.Clear();

            for (int dz = -radius; dz <= radius; dz++)
            {
                for (int dx = -radius; dx <= radius; dx++)
                {
                    int x = tx + dx;
                    int z = tz + dz;

                    if (!InBounds(x, z)) continue;
                    if (dx * dx + dz * dz > radius * radius) continue;

                    MarkRay(tx, tz, x, z, crouching);
                }
            }

            RebuildVisualOverlay(tx, tz, crouching);
        }

        private static int JsRound(float value)
        {
            return Mathf.FloorToInt(value + 0.5f);
        }

        /// <summary>
        /// Визуальный слой updateVisibilityGridVisual(), 09:666. Браузер рисует
        /// только круг radius+4: невидимые клетки затемняются, а видимые стены
        /// получают слабый коричневый тон. Разведанная, но сейчас невидимая
        /// клетка выглядит так же, как неизвестная — fogSeenOpacity в пресетах 0.
        /// </summary>
        private void RebuildVisualOverlay(int observerTx, int observerTz, bool crouching)
        {
            if (!ShowVisualFog || !EnsureVisualOverlay())
            {
                ClearVisualOverlay();
                return;
            }

            if (_smoothVisualFog)
            {
                RebuildSmoothVisualOverlay(observerTx, observerTz, crouching);
                return;
            }

            _nextTiles.Clear();
            VisualFogCount = 0;
            VisualBlockCount = 0;

            int cullRadius = Radius + 4;
            int cullRadiusSq = cullRadius * cullRadius;
            for (int dz = -cullRadius; dz <= cullRadius; dz++)
            {
                for (int dx = -cullRadius; dx <= cullRadius; dx++)
                {
                    if (dx * dx + dz * dz > cullRadiusSq) continue;
                    int tx = observerTx + dx;
                    int tz = observerTz + dz;
                    if (!InBounds(tx, tz)) continue;

                    int key = Key(tx, tz);
                    if (!_visible.Contains(key))
                    {
                        _nextTiles.Add(OverlayGeometry(tx, tz, false));
                        VisualFogCount++;
                    }
                    else if (Blocks(key, crouching))
                    {
                        _nextTiles.Add(OverlayGeometry(tx, tz, true));
                        VisualBlockCount++;
                    }
                }
            }

            bool changed = _shownTiles.Count != _nextTiles.Count;
            if (!changed)
                for (int i = 0; i < _nextTiles.Count; i++)
                    if (_shownTiles[i] != _nextTiles[i]) { changed = true; break; }
            if (!changed) { _overlayRoot.SetActive(true); return; }

            _overlayVertices.Clear(); _fogTriangles.Clear(); _blockTriangles.Clear();
            _shownTiles.Clear(); _shownTiles.AddRange(_nextTiles);
            foreach (var tile in _shownTiles)
            {
                int first = _overlayVertices.Count;
                _overlayVertices.AddRange(tile.Vertices);
                var indices = tile.Block ? _blockTriangles : _fogTriangles;
                foreach (int index in tile.Triangles) indices.Add(first + index);
            }
            // Keep a bounded neighbourhood, rather than the entire visited map.
            if (_tileGeometry.Count > 1400)
            {
                _expiredTiles.Clear(); int keep = cullRadius + 6;
                foreach (int key in _tileGeometry.Keys)
                    if (Mathf.Abs(key / 2 % 4096 - observerTx) > keep
                        || Mathf.Abs(key / 2 / 4096 - observerTz) > keep) _expiredTiles.Add(key);
                foreach (int key in _expiredTiles) _tileGeometry.Remove(key);
            }
            _overlayMesh.Clear(false);
            _overlayMesh.indexFormat = _overlayVertices.Count > 65535
                ? UnityEngine.Rendering.IndexFormat.UInt32 : UnityEngine.Rendering.IndexFormat.UInt16;
            _overlayMesh.SetVertices(_overlayVertices);
            _overlayMesh.subMeshCount = 2;
            _overlayMesh.SetTriangles(_fogTriangles, 0, false);
            _overlayMesh.SetTriangles(_blockTriangles, 1, false);
            _overlayMesh.RecalculateBounds();
            VisualMeshUpdates++;
            _overlayRoot.SetActive(true);
        }

        private void RebuildSmoothVisualOverlay(int observerTx, int observerTz, bool crouching)
        {
            // The known, peaceful yard shows shadows behind obstructions. The extra
            // unexplored fringe used in field locations would darken open ground twice.
            int radius = _shelterGround ? Radius : Radius + 4;
            int extent = radius + 2, size = extent * 2 + 1;
            if (_smoothFogMask == null || _smoothFogMask.width != size)
            {
                DestroyRuntime(_smoothFogMask);
                _smoothFogMask = new Texture2D(size, size, TextureFormat.RGBA32, false, true)
                {
                    name = "Local visibility presentation mask", filterMode = FilterMode.Bilinear,
                    wrapMode = TextureWrapMode.Clamp, anisoLevel = 0
                };
                _smoothMaskPixels = new Color32[size * size];
                _smoothMaskPrevious = new Color32[size * size];
                _smoothMaskUploaded = false;
                _fogMaterial.SetTexture("_VisibilityMask", _smoothFogMask);
            }
            System.Array.Clear(_smoothMaskPixels, 0, _smoothMaskPixels.Length);
            VisualFogCount = VisualBlockCount = 0;
            int radiusSquared = radius * radius;
            for (int dz = -radius; dz <= radius; dz++)
            for (int dx = -radius; dx <= radius; dx++)
            {
                int tx = observerTx + dx, tz = observerTz + dz;
                if (dx * dx + dz * dz > radiusSquared || !InBounds(tx, tz)) continue;
                int key = Key(tx, tz), at = (dz + extent) * size + dx + extent;
                if (!_visible.Contains(key))
                { _smoothMaskPixels[at] = new Color32(255, 0, 0, 0); VisualFogCount++; }
                else if (Blocks(key, crouching))
                { _smoothMaskPixels[at] = new Color32(0, 255, 0, 0); VisualBlockCount++; }
            }
            bool upload = !_smoothMaskUploaded;
            if (!upload)
                for (int i = 0; i < _smoothMaskPixels.Length; i++)
                    if (_smoothMaskPixels[i].r != _smoothMaskPrevious[i].r
                        || _smoothMaskPixels[i].g != _smoothMaskPrevious[i].g) { upload = true; break; }
            if (upload)
            {
                _smoothFogMask.SetPixels32(_smoothMaskPixels);
                _smoothFogMask.Apply(false, false);
                System.Array.Copy(_smoothMaskPixels, _smoothMaskPrevious, _smoothMaskPixels.Length);
                _smoothMaskUploaded = true; VisualMaskUploads++;
            }
            Vector3 first = RoaCoords.TileToWorld(observerTx - extent, observerTz - extent, _mapWidth, _mapDepth);
            float span = size * RoaCoords.Tile;
            _fogMaterial.SetVector("_MaskWorld", new Vector4(first.x - RoaCoords.Tile * .5f,
                first.z - RoaCoords.Tile * .5f, 1f / span, 1f / span));

            // Include the visible neighbour strip sampled by bilinear filtering.
            // Empty interiors do not need transparent geometry. Each tile retains
            // its saved native floor triangles; no terrain/physics rebuilding.
            _nextTiles.Clear();
            for (int dz = -radius - 1; dz <= radius + 1; dz++)
            for (int dx = -radius - 1; dx <= radius + 1; dx++)
            {
                int tx = observerTx + dx, tz = observerTz + dz;
                if (!InBounds(tx, tz)) continue;
                bool covered = false;
                for (int z = -1; z <= 1 && !covered; z++)
                for (int x = -1; x <= 1; x++)
                {
                    Color32 sample = _smoothMaskPixels[(dz + z + extent) * size + dx + x + extent];
                    if (sample.r != 0 || sample.g != 0) { covered = true; break; }
                }
                if (covered) _nextTiles.Add(OverlayGeometry(tx, tz, false));
            }
            bool changed = _shownTiles.Count != _nextTiles.Count;
            if (!changed)
                for (int i = 0; i < _nextTiles.Count; i++)
                    if (_shownTiles[i] != _nextTiles[i]) { changed = true; break; }
            if (!changed) { _overlayRoot.SetActive(true); return; }
            _overlayVertices.Clear(); _fogTriangles.Clear(); _blockTriangles.Clear();
            _shownTiles.Clear(); _shownTiles.AddRange(_nextTiles);
            foreach (var tile in _shownTiles)
            {
                int firstVertex = _overlayVertices.Count;
                _overlayVertices.AddRange(tile.Vertices);
                foreach (int index in tile.Triangles) _fogTriangles.Add(firstVertex + index);
            }
            if (_tileGeometry.Count > 1400)
            {
                _expiredTiles.Clear(); int keep = radius + 6;
                foreach (int key in _tileGeometry.Keys)
                    if (Mathf.Abs(key / 2 % 4096 - observerTx) > keep || Mathf.Abs(key / 2 / 4096 - observerTz) > keep)
                        _expiredTiles.Add(key);
                foreach (int key in _expiredTiles) _tileGeometry.Remove(key);
            }
            _overlayMesh.Clear(false);
            _overlayMesh.indexFormat = _overlayVertices.Count > 65535
                ? UnityEngine.Rendering.IndexFormat.UInt32 : UnityEngine.Rendering.IndexFormat.UInt16;
            _overlayMesh.SetVertices(_overlayVertices); _overlayMesh.subMeshCount = 1;
            _overlayMesh.SetTriangles(_fogTriangles, 0, false); _overlayMesh.RecalculateBounds();
            VisualMeshUpdates++; _overlayRoot.SetActive(true);
        }

        private OverlayTile OverlayGeometry(int tx, int tz, bool block)
        {
            int key = Key(tx, tz) * 2 + (block ? 1 : 0);
            if (_tileGeometry.TryGetValue(key, out var tile)
                && (!tile.ReferenceDependent || tile.FeetLayer == _lastFeetLayer)) return tile;
            _tileVertices.Clear(); _tileTriangles.Clear(); _tileVertexIndices.Clear(); _overlayHeights.Clear();
            _surfaceTriangles.Clear();
            Vector3 center = RoaCoords.TileToWorld(tx, tz, _mapWidth, _mapDepth);
            float half = RoaCoords.Tile * .5f * (_smoothVisualFog ? 1f : OverlayScale * (block ? .94f : 1f));
            if (_overlaySurface != null && _overlaySurface.AppendOverlayTriangles(
                Rect.MinMaxRect(center.x - half, center.z - half, center.x + half, center.z + half), _surfaceTriangles))
            {
                foreach (Vector3 point in _surfaceTriangles) _tileTriangles.Add(OverlayVertex(point + Vector3.up * OverlayY));
                tile = new OverlayTile { Vertices = _tileVertices.ToArray(), Triangles = _tileTriangles.ToArray(), Block = block };
                _tileGeometry[key] = tile; VisualTileBuilds++;
                return tile;
            }
            // Without a bound saved mesh the legacy provider may have layers.
            _buildingReferenceDependent = _overlaySurface == null;
            AddOverlayQuad(tx, tz, _tileTriangles, block ? .94f : 1f);
            tile = new OverlayTile { Vertices = _tileVertices.ToArray(), Triangles = _tileTriangles.ToArray(),
                Block = block, ReferenceDependent = _buildingReferenceDependent, FeetLayer = _lastFeetLayer };
            _tileGeometry[key] = tile; VisualTileBuilds++;
            return tile;
        }

        private Vector3 OverlayPoint(float x, float z)
        {
            var key = new Vector2(x, z);
            if (!_overlayHeights.TryGetValue(key, out float height))
            {
                if (_overlaySurface != null && _overlaySurface.ReferenceDependentAt(x, z))
                    _buildingReferenceDependent = true;
                height = _overlaySurface != null ? _overlaySurface.HeightAt(x, z, _overlayReferenceFeet)
                    : RoaZoneReliefProjection.GroundHeightAt(x, z, _overlayReferenceFeet);
                _overlayHeights.Add(key, height);
            }
            return new Vector3(x, height + OverlayY, z);
        }

        private void AddOverlayTriangle(Vector3 a, Vector3 b, Vector3 c, List<int> triangles, int depth)
        {
            Vector3 ab = OverlayPoint((a.x + b.x) * 0.5f, (a.z + b.z) * 0.5f);
            Vector3 bc = OverlayPoint((b.x + c.x) * 0.5f, (b.z + c.z) * 0.5f);
            Vector3 ca = OverlayPoint((c.x + a.x) * 0.5f, (c.z + a.z) * 0.5f);
            Vector3 center = OverlayPoint((a.x + b.x + c.x) / 3f, (a.z + b.z + c.z) / 3f);
            float error = Mathf.Max(Mathf.Abs(ab.y - (a.y + b.y) * 0.5f),
                Mathf.Abs(bc.y - (b.y + c.y) * 0.5f), Mathf.Abs(ca.y - (c.y + a.y) * 0.5f),
                Mathf.Abs(center.y - (a.y + b.y + c.y) / 3f));
            if (depth < 4 && error > 0.025f)
            {
                AddOverlayTriangle(a, ab, ca, triangles, depth + 1);
                AddOverlayTriangle(ab, b, bc, triangles, depth + 1);
                AddOverlayTriangle(ca, bc, c, triangles, depth + 1);
                AddOverlayTriangle(ab, bc, ca, triangles, depth + 1);
                return;
            }
            if (error > .045f) return;
            triangles.Add(OverlayVertex(a)); triangles.Add(OverlayVertex(b)); triangles.Add(OverlayVertex(c));
        }

        private int OverlayVertex(Vector3 world)
        {
            // Clipping neighbouring saved triangles can differ by a float ULP.
            // Weld those shared edges without rounding the rendered position.
            Vector3Int key = Vector3Int.RoundToInt(world * 1024f);
            if (_tileVertexIndices.TryGetValue(key, out int index)) return index;
            index = _tileVertices.Count;
            _tileVertexIndices.Add(key, index); _tileVertices.Add(transform.InverseTransformPoint(world));
            return index;
        }

        private void AddOverlayQuad(int tx, int tz, List<int> triangles, float scale)
        {
            Vector3 center = RoaCoords.TileToWorld(tx, tz, _mapWidth, _mapDepth);
            float half = RoaCoords.Tile * 0.5f * (_smoothVisualFog ? 1f : OverlayScale * scale);
            const int divisions = 2;
            for (int z = 0; z < divisions; z++)
            for (int x = 0; x < divisions; x++)
            {
                float x0 = center.x - half + 2f * half * x / divisions;
                float x1 = center.x - half + 2f * half * (x + 1) / divisions;
                float z0 = center.z - half + 2f * half * z / divisions;
                float z1 = center.z - half + 2f * half * (z + 1) / divisions;
                Vector3 a = OverlayPoint(x0, z0), b = OverlayPoint(x0, z1);
                Vector3 c = OverlayPoint(x1, z1), d = OverlayPoint(x1, z0);
                AddOverlayTriangle(a, b, c, triangles, 0);
                AddOverlayTriangle(a, c, d, triangles, 0);
            }
        }

        private bool EnsureVisualOverlay()
        {
            if (!Application.isPlaying) return false;
            if (_overlayRoot != null && _overlayMesh != null) return true;

            _overlayRoot = new GameObject("VisibilityTileShading");
            _overlayRoot.transform.SetParent(transform, false);
            var filter = _overlayRoot.AddComponent<MeshFilter>();
            var renderer = _overlayRoot.AddComponent<MeshRenderer>();
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            renderer.receiveShadows = false;

            _overlayMesh = new Mesh { name = "VisibilityTileShadingMesh" };
            _overlayMesh.MarkDynamic();
            filter.sharedMesh = _overlayMesh;

            if (_smoothVisualFog)
            {
                var shader = Resources.Load<Shader>("RealmOfAshes/VisibilityGroundFog");
                if (shader == null || !shader.isSupported)
                {
                    Debug.LogError("[ROA] Local continuous visibility shader is unavailable.");
                    DestroyRuntime(_overlayRoot); DestroyRuntime(_overlayMesh);
                    _overlayRoot = null; _overlayMesh = null;
                    return false;
                }
                _fogMaterial = new Material(shader) { name = "Local continuous visibility", renderQueue = 3000 };
                _fogMaterial.SetColor("_FogColor", new Color(0.01f, 0.02f, 0.025f, 0.22f));
                _fogMaterial.SetColor("_BlockColor", new Color(0.478f, 0.29f, 0.18f, 0.045f));
                renderer.sharedMaterial = _fogMaterial;
                return true;
            }

            _fogMaterial = CreateOverlayMaterial(new Color(0.01f, 0.02f, 0.025f, 0.22f));
            _blockMaterial = CreateOverlayMaterial(new Color(0.478f, 0.29f, 0.18f, 0.045f));
            if (_fogMaterial == null || _blockMaterial == null)
            {
                Debug.LogError("[ROA] Визуальный туман отключён: в player build нет подходящего shader.");
                if (_fogMaterial != null) Destroy(_fogMaterial);
                if (_blockMaterial != null) Destroy(_blockMaterial);
                _fogMaterial = null;
                _blockMaterial = null;
                Destroy(_overlayMesh);
                _overlayMesh = null;
                Destroy(_overlayRoot);
                _overlayRoot = null;
                return false;
            }
            renderer.sharedMaterials = new[] { _fogMaterial, _blockMaterial };
            return true;
        }

        private static Material CreateOverlayMaterial(Color color)
        {
            Shader shader = Shader.Find("Universal Render Pipeline/Unlit")
                ?? Shader.Find("Unlit/Color")
                ?? Shader.Find("Standard");
            if (shader == null) return null;
            var material = new Material(shader) { color = color, renderQueue = 3000 };
            if (material.HasProperty("_BaseColor")) material.SetColor("_BaseColor", color);
            if (material.HasProperty("_Surface")) material.SetFloat("_Surface", 1f);
            if (material.HasProperty("_SrcBlend"))
                material.SetFloat("_SrcBlend", (float)UnityEngine.Rendering.BlendMode.SrcAlpha);
            if (material.HasProperty("_DstBlend"))
                material.SetFloat("_DstBlend", (float)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
            if (material.HasProperty("_ZWrite")) material.SetFloat("_ZWrite", 0f);
            material.SetOverrideTag("RenderType", "Transparent");
            material.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            material.DisableKeyword("_ALPHATEST_ON");
            return material;
        }

        private void ClearVisualOverlay()
        {
            _shownTiles.Clear();
            VisualFogCount = 0;
            VisualBlockCount = 0;
            if (_overlayMesh != null) _overlayMesh.Clear(false);
            if (_overlayRoot != null) _overlayRoot.SetActive(false);
        }

        private static void DestroyRuntime(UnityEngine.Object value)
        {
            if (value == null) return;
            if (Application.isPlaying) Destroy(value);
            else DestroyImmediate(value);
        }

        /// <summary>
        /// Луч Брезенхэма от игрока к тайлу. Ключевая деталь: препятствие
        /// останавливает луч ПОСЛЕ того, как его собственный тайл уже отмечен
        /// видимым — иначе стены были бы невидимы.
        /// </summary>
        private void MarkRay(int startTx, int startTz, int endTx, int endTz, bool crouching)
        {
            int x = startTx;
            int z = startTz;

            int dx = Mathf.Abs(endTx - x);
            int dz = Mathf.Abs(endTz - z);
            int sx = x < endTx ? 1 : -1;
            int sz = z < endTz ? 1 : -1;
            int err = dx - dz;

            while (true)
            {
                if (!InBounds(x, z)) return;

                int key = Key(x, z);
                _visible.Add(key);
                _explored.Add(key);

                if (x == endTx && z == endTz) return;

                bool isStart = x == startTx && z == startTz;
                if (!isStart && Blocks(key, crouching)) return;

                int e2 = err * 2;
                if (e2 > -dz) { err -= dz; x += sx; }
                if (e2 < dx) { err += dx; z += sz; }
            }
        }

        /// <summary>
        /// Низкое укрытие перекрывает обзор только присевшему наблюдателю:
        /// стоя человек смотрит поверх ящика.
        /// </summary>
        private bool Blocks(int key, bool crouching)
        {
            if (_blockTiles.Contains(key)) return true;
            return crouching && _coverTiles.Contains(key);
        }

        /// <summary>
        /// Mirrors roomBlockingDistanceOnRay(): trees block the complete technical
        /// tile, while rock/resource/ruin/oil tiles do so only for a crouched
        /// shooter. Exact GLB blockers remain a separate Physics raycast.
        /// </summary>
        public bool TerrainBlocksBallisticLine(Vector3 startWorld, Vector3 endWorld,
            bool shooterCrouching, float endPadding)
        {
            if (!Ready) return false;

            Vector3 delta = endWorld - startWorld;
            delta.y = 0f;
            float distance = delta.magnitude;
            if (distance < 0.15f) return false;

            const float step = 0.45f;
            float checkDistance = Mathf.Max(0.15f, distance - Mathf.Max(0f, endPadding));
            Vector3 direction = delta / distance;
            for (float d = step; d <= checkDistance; d += step)
            {
                Vector3 sample = startWorld + direction * d;
                RoaCoords.WorldToTile(sample, _mapWidth, _mapDepth, out int tx, out int tz);
                bool blocked = !InBounds(tx, tz) || Blocks(Key(tx, tz), shooterCrouching);
                if (!blocked) continue;

                float clearDistance = Mathf.Max(0.1f, d - step * 0.5f);
                return clearDistance + 0.35f < checkDistance;
            }
            return false;
        }

        /// <summary>
        /// Видна ли точка мира для геймплея.
        /// Портирует isPointVisibleForGameplay(), 09:760.
        ///
        /// Одной проверки набора видимых тайлов мало. Луч, проложенный к дальней
        /// цели, попутно метит промежуточные тайлы, и из-за округления Брезенхэма
        /// туда может попасть тайл, к которому прямого луча нет. Поэтому набор
        /// даёт быстрый отказ, а решение принимает строгая линия видимости.
        ///
        /// targetCrouching — стойка ЦЕЛИ, не наблюдателя: присевший за ящиком
        /// не виден и стоящему.
        /// </summary>
        public bool IsVisible(Vector3 world, bool targetCrouching = false)
        {
            // Пока туман ни разу не пересчитан, наблюдателя ещё нет: прятать
            // сущности не от кого, и «всё невидимо» было бы просто чёрным экраном.
            if (!Ready) return true;

            EnsureCurrent();
            if (_lastTx == int.MinValue) return true;

            int tx;
            int tz;
            RoaCoords.WorldToTile(world, _mapWidth, _mapDepth, out tx, out tz);

            if (!InBounds(tx, tz)) return false;

            int dx = tx - _lastTx;
            int dz = tz - _lastTz;
            if (dx * dx + dz * dz > Radius * Radius) return false;

            if (!_visible.Contains(Key(tx, tz))) return false;
            if (!HasStrictLineOfSightInternal(_lastTx, _lastTz, tx, tz, _lastCrouching, world)) return false;

            if (targetCrouching && HiddenByLowCover(_lastTx, _lastTz, tx, tz, world)) return false;

            return true;
        }

        /// <summary>Continuous floor triangles for the currently visible cells.
        /// Presentation only: never expands visibility or uses explored cells.</summary>
        public void CopyVisibleGroundTriangles(List<Vector3> destination)
        {
            destination.Clear();
            EnsureCurrent();
            if (!Ready || _lastTx == int.MinValue) return;
            float feet = Observer != null ? Observer.transform.position.y : 0f;
            foreach (int key in _visible)
            {
                Vector3 c = RoaCoords.TileToWorld(key % 4096, key / 4096, _mapWidth, _mapDepth);
                if (!IsVisible(c)) continue;
                float half = RoaCoords.Tile * 0.5f;
                var cell = new Rect(c.x - half, c.z - half, RoaCoords.Tile, RoaCoords.Tile);
                if (Loader?.SurfaceOverlay != null && Loader.SurfaceOverlay.AppendOverlayTriangles(cell, destination))
                    continue;
                Vector3 a = new Vector3(c.x-half, 0, c.z-half), b = new Vector3(c.x-half, 0, c.z+half);
                Vector3 d = new Vector3(c.x+half, 0, c.z-half), e = new Vector3(c.x+half, 0, c.z+half);
                a.y = Loader?.SurfaceOverlay?.HeightAt(a.x,a.z,feet) ?? feet;
                b.y = Loader?.SurfaceOverlay?.HeightAt(b.x,b.z,feet) ?? feet;
                d.y = Loader?.SurfaceOverlay?.HeightAt(d.x,d.z,feet) ?? feet;
                e.y = Loader?.SurfaceOverlay?.HeightAt(e.x,e.z,feet) ?? feet;
                destination.Add(a); destination.Add(b); destination.Add(d);
                destination.Add(d); destination.Add(b); destination.Add(e);
            }
        }

        /// <summary>
        /// Строгая линия видимости между тайлами. hasStrictTileLineOfSight(), 09:496.
        ///
        /// Отличие от разметочного луча: проверяется СЛЕДУЮЩИЙ тайл после шага.
        /// Тайл самой цели препятствием не считается — иначе стена никогда бы
        /// не была видна, а существо у стены пропадало бы.
        /// </summary>
        public bool HasStrictLineOfSight(int startTx, int startTz, int endTx, int endTz, bool observerCrouching)
        {
            return HasStrictLineOfSightInternal(startTx, startTz, endTx, endTz, observerCrouching, null);
        }

        private bool HasStrictLineOfSightInternal(int startTx, int startTz, int endTx, int endTz,
            bool observerCrouching, Vector3? targetWorld)
        {
            int x = startTx;
            int z = startTz;

            int dx = Mathf.Abs(endTx - x);
            int dz = Mathf.Abs(endTz - z);
            int sx = x < endTx ? 1 : -1;
            int sz = z < endTz ? 1 : -1;
            int err = dx - dz;

            while (true)
            {
                if (!InBounds(x, z)) return false;
                if (x == endTx && z == endTz) return true;

                int e2 = err * 2;
                if (e2 > -dz) { err -= dz; x += sx; }
                if (e2 < dx) { err += dx; z += sz; }

                if (!InBounds(x, z)) return false;
                if (x == endTx && z == endTz) return true;
                if (Blocks(Key(x, z), observerCrouching)) return false;
            }
        }

        /// <summary>
        /// Скрыт ли присевший за низким укрытием.
        /// isCrouchedTargetHiddenByLowCover(), 09:141.
        ///
        /// Низкое укрытие не режет обзор и не прячет карту. Оно скрывает
        /// присевшего — и только если тот стоит в ПЕРВОЙ клетке сразу за
        /// укрытием от наблюдателя. Дальше по линии эффект пропадает: там
        /// человек уже не «за ящиком», а просто дальше него.
        /// </summary>
        private bool HiddenByLowCover(int startTx, int startTz, int targetTx, int targetTz,
            Vector3? targetWorld = null)
        {
            if (startTx == targetTx && startTz == targetTz) return false;

            int x = startTx;
            int z = startTz;

            int dx = Mathf.Abs(targetTx - x);
            int dz = Mathf.Abs(targetTz - z);
            int sx = x < targetTx ? 1 : -1;
            int sz = z < targetTz ? 1 : -1;
            int err = dx - dz;

            // Тайл самого наблюдателя в линию не входит (lineTilesBetween, 09:107
            // добавляет тайлы только ПОСЛЕ шага). Иначе игрок, стоящий на укрытии,
            // прятал бы от себя же присевшего соседа.
            bool previousIsObserver = true;
            int previousKey = 0;

            while (true)
            {
                int e2 = err * 2;
                if (e2 > -dz) { err -= dz; x += sx; }
                if (e2 < dx) { err += dx; z += sz; }

                if (!InBounds(x, z)) return false;

                // Дошли до цели: прячет только укрытие вплотную перед ней.
                if (x == targetTx && z == targetTz)
                    return !previousIsObserver && _coverTiles.Contains(previousKey);

                previousKey = Key(x, z);
                previousIsObserver = false;
            }
        }

        /// <summary>
        /// Был ли тайл когда-либо разведан. История разведки используется
        /// мини-картой и двухслойным затемнением земли.
        /// </summary>
        public bool IsExplored(Vector3 world)
        {
            int tx;
            int tz;
            RoaCoords.WorldToTile(world, _mapWidth, _mapDepth, out tx, out tz);

            return _explored.Contains(Key(tx, tz));
        }

        private bool InBounds(int tx, int tz)
        {
            return tx >= 0 && tz >= 0 && tx < _mapWidth && tz < _mapDepth;
        }

        private int Key(int tx, int tz)
        {
            return tz * 4096 + tx;
        }
    }
}
