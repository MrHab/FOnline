using System;
using System.Collections;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using UnityEngine;
using UnityEngine.Networking;

namespace RealmOfAshes.Game
{
    /// <summary>
    /// Local HUD minimap ported from 13_minimap_hud_loop.js. Static authored
    /// features are baked once per location; only visible live markers refresh.
    /// </summary>
    public sealed class RoaMinimap : MonoBehaviour
    {
        public enum MarkerKind
        {
            Enemy,
            FriendlyNpc,
            ServiceNpc,
            RemotePlayer,
            GroundItem,
            Container,
            Resource,
            Objective,
            Threat,
            Extraction,
            Lair,
            HuntingGround,
            Outpost,
            Caravan,
            Patrol,
            RaiderBase,
            AnomalyCluster,
            Death
        }

        public struct Marker
        {
            public MarkerKind Kind;
            public Vector3 Position;
            /// <summary>Тир узла добычи (0 — не узел): метка рисуется цветом тира.</summary>
            public int Tier;
            public bool Tracked;
            public string SpeciesId;
            public string FactionId;

            public Marker(MarkerKind kind, Vector3 position, int tier = 0, string speciesId = null, string factionId = null, bool tracked = false)
            {
                Tracked = tracked;
                Kind = kind;
                Position = position;
                Tier = tier;
                SpeciesId = speciesId;
                FactionId = factionId;
            }
        }

        public RoaPlayerController Player;
        public RoaEnemies Enemies;
        public RoaRemotePlayers RemotePlayers;
        public RoaGroundItems GroundItems;
        public RoaInteraction Interaction;
        public RoaWorldActivityCanvas WorldActivity;
        public RoaWorldEventsPresentation WorldEvents;

        [Range(140f, 280f)] public float Size = 190f;
        [Min(0.05f)] public float RefreshSeconds = 0.12f;
        /// <summary>Время выдержки сцены при запекании карты в редакторе.</summary>
        public const float SnapshotDelaySeconds = 1.2f;

        /// <summary>
        /// Приближение миникарты. 1 — исходный масштаб; дальше окно
        /// показывает кусок карты крупнее и ведёт за игроком. Шаг целый: колесо
        /// мыши над миникартой и кнопки «+»/«−» переключают ярусы, выбранный
        /// ярус переживает перезапуск.
        /// </summary>
        public const float MinZoom = 1f;
        public const float MaxZoom = 4f;
        private const string ZoomPrefsKey = "roa.minimap.zoom";
        public float Zoom { get; private set; } = 1f;

        public void SetZoom(float value)
        {
            float clamped = Mathf.Clamp(Mathf.Round(value), MinZoom, MaxZoom);
            if (Mathf.Approximately(clamped, Zoom)) return;
            Zoom = clamped;
            PlayerPrefs.SetFloat(ZoomPrefsKey, clamped);
            PlayerPrefs.Save();
        }

        /// <summary>Сдвинуть приближение на ярус: +1 ближе, −1 дальше.</summary>
        public void ZoomBy(int steps)
        {
            SetZoom(Zoom + steps);
        }

        /// <summary>
        /// Окно карты на ярусе приближения: во сколько раз растянут слой карты и
        /// куда он сдвинут в пикселях рамки. Сдвиг ведёт за точкой focus (0..1 по карте)
        /// и упирается в края карты — за рамкой не открывается пустота. Пока карта
        /// мельче окна (ярус 1), сдвигать некуда и она стоит по центру.
        /// Сверяет RoaMinimapZoomProbe.
        /// </summary>
        public static void Viewport(float zoom, Vector2 focus, float framePixels,
                                    out float scale, out Vector2 offset)
        {
            Viewport(zoom, focus, framePixels, true, out scale, out offset);
        }

        /// <summary>При false HUD удерживает игрока в центре, включая край карты.</summary>
        public static void Viewport(float zoom, Vector2 focus, float framePixels,
                                    bool keepMapInsideFrame, out float scale, out Vector2 offset)
        {
            scale = CameraAlignScale * Mathf.Clamp(zoom, MinZoom, MaxZoom);
            Vector2 fromCentre = (focus - new Vector2(0.5f, 0.5f)) * framePixels * scale;
            // Половина карты в пикселях рамки против половины её диагонали: рамка
            // повёрнута к карте на 45°, поэтому в углы она заглядывает дальше всего.
            float limit = Mathf.Max(0f, framePixels * 0.5f * scale - framePixels * 0.70710678f);
            var shift = keepMapInsideFrame
                ? new Vector2(Mathf.Clamp(-fromCentre.x, -limit, limit),
                              Mathf.Clamp(-fromCentre.y, -limit, limit))
                : -fromCentre;
            float radians = CameraAlignDeg * Mathf.Deg2Rad;
            float sin = Mathf.Sin(radians);
            float cos = Mathf.Cos(radians);
            offset = new Vector2(shift.x * cos - shift.y * sin, shift.x * sin + shift.y * cos);
        }

        public int MapWidth { get; private set; }
        public int MapDepth { get; private set; }
        public int StaticFeatureCount { get; private set; }
        public int MarkerCount { get { return _markers.Count; } }
        public string LocationName { get; private set; } = string.Empty;
        public string LocationId => _location?.Id ?? string.Empty;
        /// <summary>Тир локации из worldState: ресурсы и враги здесь этого тира (0 — неизвестен).</summary>
        public int LocationTier { get; set; }
        /// <summary>Заголовок карты: имя локации и значок её тира.</summary>
        public string TitleWithTier(string name)
        {
            string badge = RoaTierData.Badge(LocationTier);
            return string.IsNullOrEmpty(badge) ? name : name + "  " + badge;
        }
        public Texture2D StaticTexture { get { return _staticTexture; } }

        /// <summary>Запечённый снимок зоны; схема служит фоном, пока он загружается.</summary>
        public Texture MapTexture => _bakedMap != null ? (Texture)_bakedMap : _staticTexture;

        public bool HasSnapshot => _bakedMap != null;
        public bool CanvasDriven { get; set; }
        public IReadOnlyList<Marker> Markers { get { return _markers; } }
        public bool IsReady { get { return _location != null && _staticTexture != null; } }
        public bool HasPlayer { get { return Player != null && Player.gameObject.activeInHierarchy; } }
        public Vector2 PlayerMapNormalized { get { return Player == null ? Vector2.zero : WorldToMapContinuousNormalized(Player.transform.position); } }
        public float PlayerHeading { get { return Player == null ? 0f : Player.transform.eulerAngles.y; } }
        public string CellLabel
        {
            get
            {
                if (!IsReady || !HasPlayer || MapWidth <= 0 || MapDepth <= 0) return string.Empty;
                Vector2 p = PlayerMapNormalized;
                int tx = Mathf.Clamp(Mathf.FloorToInt(p.x * MapWidth), 0, MapWidth - 1);
                int tz = Mathf.Clamp(Mathf.FloorToInt(p.y * MapDepth), 0, MapDepth - 1);
                return "\u043a\u043b\u0435\u0442\u043a\u0430 " + tx + ":" + tz;
            }
        }

        private readonly List<Marker> _markers = new List<Marker>(96);
        private LocationDefinition _location;
        private JArray _worldMap;
        private Texture2D _staticTexture;
        private bool _edgeExitAllowed = true;
        private float _nextRefresh;
        // Older deployments marked the unqualified manifest URL immutable for 30 days.
        internal const string BakedMapManifestPath = "manifest.json?cache=2";
        private const int BakedMapCacheSize = 4;
        private Texture2D _bakedMap;
        private JObject _bakedMapHashes;
        private bool _manifestLoading;
        private bool _manifestFailed;
        private readonly Dictionary<string, Texture2D> _bakedMaps = new Dictionary<string, Texture2D>(StringComparer.Ordinal);
        private readonly List<string> _bakedMapOrder = new List<string>();
        private readonly HashSet<string> _bakedMapLoading = new HashSet<string>(StringComparer.Ordinal);
        private readonly HashSet<string> _missingBakedMaps = new HashSet<string>(StringComparer.Ordinal);

        public void Configure(RoaEnemies enemies, RoaRemotePlayers remotePlayers,
                              RoaGroundItems groundItems, RoaInteraction interaction)
        {
            Enemies = enemies;
            RemotePlayers = remotePlayers;
            GroundItems = groundItems;
            Interaction = interaction;
        }

        public void SetPlayer(RoaPlayerController player)
        {
            Player = player;
        }

        public void SetLocation(LocationDefinition location)
        {
            SetLocation(location, null);
        }

        public void SetLocation(LocationDefinition location, JArray worldMap)
        {
            _location = location;
            _worldMap = worldMap != null ? (JArray)worldMap.DeepClone() : null;
            _markers.Clear();
            StaticFeatureCount = 0;
            LocationName = location?.Name ?? location?.Id ?? string.Empty;
            LocationTier = 0;
            MapWidth = location?.TileWidth ?? 0;
            MapDepth = location?.TileDepth ?? 0;
            DestroyRuntime(_staticTexture);
            _staticTexture = null;
            if (location != null && MapWidth > 0 && MapDepth > 0) BuildStaticTexture(location);
            _nextRefresh = 0f;
            _bakedMap = null;
            if (location != null && _bakedMaps.TryGetValue(location.Id ?? string.Empty, out Texture2D cached))
            {
                _bakedMap = cached;
                _bakedMapOrder.Remove(location.Id);
                _bakedMapOrder.Add(location.Id);
            }
            RequestBakedMap();
        }

#if UNITY_EDITOR
        public void SetBakedMapForProbe(string id, Texture2D texture)
        {
            StoreBakedMap(id, texture);
        }
#endif

        private void OnEnable()
        {
            RequestBakedMap();
        }

        /// <summary>Карты HUD и M используют один авторский снимок без съёмки живой сцены.</summary>
        public void RequestBakedMap()
        {
            string id = _location?.Id;
            if (!Application.isPlaying || !isActiveAndEnabled || string.IsNullOrEmpty(id)
                || _bakedMap != null || _bakedMapLoading.Contains(id)
                || _missingBakedMaps.Contains(id) || _manifestFailed) return;
            StartCoroutine(LoadBakedMap(id));
        }

        public void SetWorldMap(JArray worldMap)
        {
            _worldMap = worldMap != null ? (JArray)worldMap.DeepClone() : null;
            if (_location == null || MapWidth <= 0 || MapDepth <= 0) return;
            DestroyRuntime(_staticTexture);
            _staticTexture = null;
            BuildStaticTexture(_location);
        }

        public void SetEdgeExitAllowed(bool allowed)
        {
            if (_edgeExitAllowed == allowed) return;
            _edgeExitAllowed = allowed;
            if (_location == null || MapWidth <= 0 || MapDepth <= 0) return;
            DestroyRuntime(_staticTexture);
            _staticTexture = null;
            BuildStaticTexture(_location);
        }

        /// <summary>
        /// Разворот карты под камеру: камера стоит под ямом 45°, поэтому квадратная
        /// локация видна ромбом. Карта, повёрнутая на те же 45°, совпадает с экраном:
        /// север уходит влево-вверх, как и в самом мире. Масштаб 1/√2 вписывает
        /// повёрнутый квадрат в окно карты.
        /// </summary>
        public const float CameraAlignDeg = 45f;
        public const float CameraAlignScale = 0.70710678f;

        /// <summary>
        /// Поворот значка игрока на миникарте (градусы, ось Z канвы).
        ///
        /// Миникарта смотрит на мир сверху, север вверху: вправо — +X Unity (восток),
        /// вверх — +Z Unity (север, большие tz). Игрок с yaw θ смотрит в (sin θ, cos θ) —
        /// на карте это тот же вектор. Значок нарисован остриём вверх, поворот φ уводит
        /// остриё в (−sin φ, cos φ), поэтому φ = −θ. Сверяет RoaMinimapSnapshotProbe.
        /// </summary>
        public static float PlayerIconRotation(float headingDeg)
        {
            return -headingDeg;
        }

        public Vector2 WorldToMapNormalized(Vector3 world)
        {
            if (MapWidth <= 0 || MapDepth <= 0) return Vector2.zero;
            RoaCoords.WorldToTile(world, MapWidth, MapDepth, out int tx, out int tz);
            // Север вверху: координаты клиента тождественны серверным, север — +Z, а
            // тайл tz растёт вместе с +Z, то есть на СЕВЕР. Значит ось v ложится на tz
            // как есть — так же, как снимок камеры сверху (верх кадра — +Z) и схема
            // подложки (строка пикселей tz). Прежний переворот зеркалил значок игрока
            // и маркеры относительно картинки. Сверяет RoaMinimapSnapshotProbe.
            return new Vector2((tx + 0.5f) / MapWidth, (tz + 0.5f) / MapDepth);
        }

        /// <summary>Точное положение игрока между тайлами для плавного слежения карты.</summary>
        public Vector2 WorldToMapContinuousNormalized(Vector3 world)
        {
            if (MapWidth <= 0 || MapDepth <= 0) return Vector2.zero;
            RoaCoords.ToServer(world, out float x, out float z);
            return new Vector2(0.5f + x / (MapWidth * RoaCoords.Tile),
                0.5f + z / (MapDepth * RoaCoords.Tile));
        }

        private void Awake()
        {
            Zoom = Mathf.Clamp(Mathf.Round(PlayerPrefs.GetFloat(ZoomPrefsKey, MinZoom)), MinZoom, MaxZoom);
        }

        private void OnDestroy()
        {
            DestroyRuntime(_staticTexture);
            foreach (Texture2D texture in _bakedMaps.Values) DestroyRuntime(texture);
            _bakedMaps.Clear();
        }

        private void Update()
        {
            if (_location == null || Player == null) return;
            if (Time.unscaledTime < _nextRefresh) return;
            _nextRefresh = Time.unscaledTime + Mathf.Max(0.05f, RefreshSeconds);
            RefreshMarkers();
        }

        private IEnumerator LoadBakedMap(string id)
        {
            _bakedMapLoading.Add(id);
            string root = (RoaGameBootstrap.ActiveBaseUrl ?? "http://127.0.0.1:3000").TrimEnd('/')
                + "/assets/zone-maps/";
            try
            {
                while (_manifestLoading) yield return null;
                if (_bakedMapHashes == null && !_manifestFailed)
                {
                    _manifestLoading = true;
                    using (UnityWebRequest request = UnityWebRequest.Get(root + BakedMapManifestPath))
                    {
                        yield return request.SendWebRequest();
                        if (request.result == UnityWebRequest.Result.Success)
                        {
                            try { _bakedMapHashes = JObject.Parse(request.downloadHandler.text)["zones"] as JObject; }
                            catch (Exception) { _bakedMapHashes = null; }
                        }
                        if (_bakedMapHashes == null) _manifestFailed = true;
                    }
                    _manifestLoading = false;
                }
                string hash = _bakedMapHashes?[id]?.ToString();
                if (string.IsNullOrEmpty(hash))
                {
                    _missingBakedMaps.Add(id);
                    yield break;
                }
                using (UnityWebRequest request = UnityWebRequestTexture.GetTexture(
                    root + Uri.EscapeDataString(id) + ".jpg?v=" + hash, true))
                {
                    yield return request.SendWebRequest();
                    if (request.result != UnityWebRequest.Result.Success)
                    {
                        _missingBakedMaps.Add(id);
                        yield break;
                    }
                    Texture2D texture = DownloadHandlerTexture.GetContent(request);
                    if (texture == null) yield break;
                    texture.name = "LocalMap:" + id;
                    texture.wrapMode = TextureWrapMode.Clamp;
                    StoreBakedMap(id, texture);
                }
            }
            finally { _bakedMapLoading.Remove(id); }
        }

        private void StoreBakedMap(string id, Texture2D texture)
        {
            if (string.IsNullOrEmpty(id) || texture == null) return;
            if (_bakedMaps.TryGetValue(id, out Texture2D previous) && previous != texture)
                DestroyRuntime(previous);
            _bakedMaps[id] = texture;
            _bakedMapOrder.Remove(id);
            _bakedMapOrder.Add(id);
            if (_location?.Id == id) _bakedMap = texture;
            while (_bakedMapOrder.Count > BakedMapCacheSize)
            {
                string oldest = _bakedMapOrder[0];
                _bakedMapOrder.RemoveAt(0);
                if (_bakedMaps.TryGetValue(oldest, out Texture2D stale)) DestroyRuntime(stale);
                _bakedMaps.Remove(oldest);
            }
        }

        private void RefreshMarkers()
        {
            _markers.Clear();
            JObject self = Player?.Socket?.Session?.Self;
            if (RoaDeathMapMarker.TryRead(self, out JObject death)
                && death["locationId"]?.ToString() == LocationId)
            {
                float x = death["x"]?.Value<float>() ?? 0f;
                float z = death["z"]?.Value<float>() ?? 0f;
                _markers.Add(new Marker(MarkerKind.Death, RoaCoords.ToUnity(x, z)));
            }
            Enemies?.CollectMinimapMarkers(_markers);
            RemotePlayers?.CollectMinimapMarkers(_markers);
            GroundItems?.CollectMinimapMarkers(_markers);
            Interaction?.CollectMinimapMarkers(_markers);
            WorldActivity?.CollectMinimapMarkers(_markers);
            WorldEvents?.CollectMinimapMarkers(_markers);
        }

        private void BuildStaticTexture(LocationDefinition location)
        {
            _staticTexture = new Texture2D(MapWidth, MapDepth, TextureFormat.RGBA32, false)
            {
                name = "Minimap:" + location.Id,
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp
            };

            Color32 ground = GroundColor(location.Ground?.Preset);
            var pixels = new Color32[MapWidth * MapDepth];
            for (int i = 0; i < pixels.Length; i++) pixels[i] = ground;

            PaintAuthoritativeMap(pixels);

            if (location.Objects != null)
            {
                foreach (LocationObject entry in location.Objects)
                {
                    if (entry == null || entry.Position == null || entry.IsLiveEntity()) continue;
                    Color32 color;
                    if (!TryFeatureColor(entry, out color)) continue;
                    StaticFeatureCount++;
                    // Здание сцены Кромки рисуется своими стенами, а не заливкой размаха.
                    Color32 partColor = color;
                    if (RoaCollisionParts.ForEachTile(entry, MapWidth, MapDepth,
                            (x, z) => pixels[z * MapWidth + x] = partColor))
                        continue;
                    Vector3 world = RoaCoords.ToUnity(entry.Position.X, entry.Position.Y, entry.Position.Z);
                    RoaCoords.WorldToTile(world, MapWidth, MapDepth, out int tx, out int tz);
                    int width = FootprintTiles(entry, true);
                    int depth = FootprintTiles(entry, false);
                    PaintFeature(pixels, tx, tz, width, depth, color);
                }
            }

            if (_location != null && _location.Zone != null)
                PaintEdgeExitBand(pixels, _location.EdgeStrip("north") != null, _location.EdgeStrip("east") != null,
                    _location.EdgeStrip("south") != null, _location.EdgeStrip("west") != null);
            else if (_location != null && _location.ExitZone != null && _location.CanExitAtEdge && _edgeExitAllowed)
                PaintEdgeExitBand(pixels, true, true, true, true);

            _staticTexture.SetPixels32(pixels);
            _staticTexture.Apply(false, false);
        }

        /// <summary>Золотая полоса по краю: у места — вся, у зоны — стороны, открытые в соседа.</summary>
        private void PaintEdgeExitBand(Color32[] pixels, bool north, bool east, bool south, bool west)
        {
            int band = Mathf.Min(RoaWorldExitBoundary.ExitBandTileCount,
                Mathf.Max(1, Mathf.Min(MapWidth, MapDepth) / 2));
            var gold = new Color32(246, 177, 47, 255);
            const int closed = int.MaxValue;
            for (int tz = 0; tz < MapDepth; tz++)
            for (int tx = 0; tx < MapWidth; tx++)
            {
                // Север — старшие tz (+z), как у компаса.
                int edge = Mathf.Min(Mathf.Min(west ? tx : closed, east ? MapWidth - 1 - tx : closed),
                    Mathf.Min(south ? tz : closed, north ? MapDepth - 1 - tz : closed));
                if (edge >= band) continue;
                int index = tz * MapWidth + tx;
                float strength = edge == 0 ? 0.82f : 0.48f;
                pixels[index] = Color32.Lerp(pixels[index], gold, strength);
            }
        }

        private void PaintAuthoritativeMap(Color32[] pixels)
        {
            if (_worldMap == null) return;
            int rows = Mathf.Min(MapDepth, _worldMap.Count);
            for (int tz = 0; tz < rows; tz++)
            {
                JArray row = _worldMap[tz] as JArray;
                if (row == null) continue;
                int columns = Mathf.Min(MapWidth, row.Count);
                for (int tx = 0; tx < columns; tx++)
                {
                    int type = row[tx]?.ToObject<int>() ?? 0;
                    Color32 color;
                    switch (type)
                    {
                        case 3: color = new Color32(16, 57, 73, 255); break;
                        case 4: color = new Color32(91, 67, 44, 255); break;
                        case 5: color = new Color32(188, 151, 95, 255); break;
                        case 1: color = new Color32(76, 79, 48, 255); break;
                        case 2:
                        case 6: color = new Color32(123, 116, 103, 255); break;
                        case 7: color = new Color32(112, 78, 43, 255); break;
                        case 8: color = new Color32(98, 79, 61, 255); break;
                        case 9: color = new Color32(72, 55, 39, 255); break;
                        default: continue;
                    }
                    pixels[tz * MapWidth + tx] = color;
                }
            }
        }

        private void PaintFeature(Color32[] pixels, int tx, int tz, int width, int depth, Color32 color)
        {
            int minX = tx - width / 2;
            int minZ = tz - depth / 2;
            for (int z = 0; z < depth; z++)
            {
                int tileZ = minZ + z;
                if (tileZ < 0 || tileZ >= MapDepth) continue;
                int pixelY = tileZ;
                for (int x = 0; x < width; x++)
                {
                    int tileX = minX + x;
                    if (tileX < 0 || tileX >= MapWidth) continue;
                    pixels[pixelY * MapWidth + tileX] = color;
                }
            }
        }

        private static bool TryFeatureColor(LocationObject entry, out Color32 color)
        {
            string resource = (entry.ResourceType ?? entry.Resource ?? string.Empty).ToLowerInvariant();
            string model = (entry.Model ?? string.Empty).ToLowerInvariant();
            if (!string.IsNullOrEmpty(resource) || entry.HasTag("resource"))
            {
                color = new Color32(181, 147, 89, 255);
                return true;
            }
            if (entry.HasTag("water") || model.Contains("water"))
            {
                color = new Color32(45, 91, 114, 255);
                return true;
            }
            if (entry.HasTag("path") || entry.HasTag("road") || model.Contains("road"))
            {
                color = new Color32(155, 143, 115, 255);
                return true;
            }
            if (entry.HasTag("tree") || model.Contains("tree") || model.Contains("bush"))
            {
                color = new Color32(56, 88, 71, 255);
                return true;
            }
            if (RoaAuthoredVision.Resolve(entry) != RoaAuthoredVision.Kind.Clear
                || entry.HasTag("wall") || entry.HasTag("roof") || entry.HasTag("structure"))
            {
                color = new Color32(108, 129, 132, 255);
                return true;
            }
            color = default;
            return false;
        }

        private static int FootprintTiles(LocationObject entry, bool horizontal)
        {
            float metres = 0f;
            if (entry.Footprint != null) metres = horizontal ? entry.Footprint.X : entry.Footprint.Z;
            if (entry.Placement?["cells"] != null)
            {
                float cells = entry.Placement["cells"][horizontal ? "x" : "z"]?.ToObject<float>() ?? 0f;
                if (cells > 0f) return Mathf.Clamp(Mathf.RoundToInt(cells), 1, 32);
            }
            return Mathf.Clamp(Mathf.CeilToInt(Mathf.Max(RoaCoords.Tile, metres) / RoaCoords.Tile), 1, 32);
        }

        public static Color32 GroundColor(string preset)
        {
            switch (preset)
            {
                case "ashForest": return new Color32(39, 55, 47, 255);
                case "scrapDust": return new Color32(58, 53, 45, 255);
                case "relayConcrete": return new Color32(53, 59, 61, 255);
                case "dryBasin": return new Color32(64, 57, 45, 255);
                case "ruinedRoad": return new Color32(50, 54, 55, 255);
                default: return new Color32(44, 53, 54, 255);
            }
        }

        private static void DestroyRuntime(UnityEngine.Object target)
        {
            if (target == null) return;
            if (Application.isPlaying) Destroy(target);
            else DestroyImmediate(target);
        }
    }
}
