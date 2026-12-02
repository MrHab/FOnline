#if UNITY_EDITOR
using System;
using System.IO;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using RealmOfAshes.World;
using UnityEditor;
using UnityEngine;

namespace RealmOfAshes.EditorTools
{
    [InitializeOnLoad]
    public static class RoaMinimapProbe
    {
        private const string MenuPath = "Realm of Ashes/Проверить мини-карту";
        private const string RequestName = "RoaMinimapProbe.request";
        private static double _nextRequestCheck;

        static RoaMinimapProbe()
        {
            EditorApplication.update += PollRequest;
        }

        private static void PollRequest()
        {
            if (EditorApplication.timeSinceStartup < _nextRequestCheck) return;
            _nextRequestCheck = EditorApplication.timeSinceStartup + 0.5d;
            if (EditorApplication.isCompiling || EditorApplication.isUpdating) return;
            string root = Directory.GetParent(Application.dataPath)?.FullName;
            if (string.IsNullOrEmpty(root)) return;
            string request = Path.Combine(root, "Library", RequestName);
            if (!File.Exists(request)) return;
            File.Delete(request);
            Run();
        }

        [MenuItem(MenuPath)]
        private static void Run()
        {
            GameObject host = null;
            try
            {
                string path = Path.GetFullPath(Path.Combine(Application.dataPath,
                                                            "../../data/locations/settlement.json"));
                LocationDefinition location = JsonConvert.DeserializeObject<LocationDefinition>(
                    File.ReadAllText(path));
                host = new GameObject("MinimapProbe");
                RoaMinimap minimap = host.AddComponent<RoaMinimap>();
                minimap.SetLocation(location);

                // The independent oracle follows server.js locationTileDims(): 2m tiles,
                // positive half rounding, technical dimensions first, 38-tile fallback.
                string[] files = Directory.GetFiles(Path.GetDirectoryName(path), "*.json");
                Array.Sort(files, StringComparer.Ordinal);
                foreach (string file in files)
                {
                    LocationDefinition current = JsonConvert.DeserializeObject<LocationDefinition>(File.ReadAllText(file));
                    Require(current != null, "location did not deserialize: " + file);
                    CheckServerDimensions(current);
                    if (current.Id == "personalBase") CheckMap(minimap, current);
                }
                CheckMap(minimap, location);
                Require(minimap.StaticFeatureCount >= 20,
                        "на карту попало слишком мало авторских объектов: " + minimap.StaticFeatureCount);
                Vector2 normalized = minimap.WorldToMapNormalized(Vector3.zero);
                int settlementFeatures = minimap.StaticFeatureCount;
                CheckDimensionFixtures(minimap);
                CheckCollisionParts(minimap);
                CheckMap(minimap, location);

                Require(RoaEnemies.ClassifyMinimapActor(JObject.Parse("{\"hostileToPlayer\":true}"))
                        == RoaMinimap.MarkerKind.Enemy,
                        "враждебный актёр не получил красный маркер");
                Require(RoaEnemies.ClassifyMinimapActor(JObject.Parse("{\"hostileToPlayer\":null}"))
                        == RoaMinimap.MarkerKind.Enemy
                        && RoaEnemies.ClassifyMinimapActor(new JObject())
                        == RoaMinimap.MarkerKind.Enemy,
                        "неполный серверный снимок не применил безопасную враждебность по умолчанию");
                Require(RoaEnemies.ClassifyMinimapActor(JObject.Parse("{\"hostileToPlayer\":false,\"canDialogue\":true}"))
                        == RoaMinimap.MarkerKind.FriendlyNpc,
                        "мирный актёр помечен как враг или сервис");
                Require(RoaEnemies.ClassifyMinimapActor(JObject.Parse("{\"hostileToPlayer\":false,\"traderProfile\":\"old_klim\"}"))
                        == RoaMinimap.MarkerKind.ServiceNpc,
                        "торговец не получил сервисный маркер");

                long markerNow = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                var deathSelf = new JObject { ["deathMapMarker"] = new JObject {
                    ["locationId"] = location.Id, ["x"] = 8, ["z"] = -6,
                    ["expiresAt"] = markerNow + 300000
                } };
                Require(RoaDeathMapMarker.TryRead(deathSelf, out JObject activeDeath)
                    && activeDeath["locationId"]?.ToString() == location.Id
                    && RoaDeathMapMarker.Sprite != null && RoaDeathMapMarker.Sprite.rect.width == 48f,
                    "место смерти или белый череп не подготовлены");
                ((JObject)deathSelf["deathMapMarker"])["expiresAt"] = markerNow - 1;
                Require(!RoaDeathMapMarker.TryRead(deathSelf, out _), "просроченный череп остался на карте");

                Debug.Log("[МИНИ-КАРТА] готово: " + minimap.MapWidth + "×" + minimap.MapDepth
                    + ", локаций=" + files.Length + ", авторских объектов=" + settlementFeatures
                    + ", центр=" + normalized.x.ToString("0.000") + ":" + normalized.y.ToString("0.000")
                    + ", актёры=враг/мирный/сервис");
            }
            catch (Exception error)
            {
                Debug.LogError("[МИНИ-КАРТА] ошибка: " + error.Message);
            }
            finally
            {
                if (host != null) UnityEngine.Object.DestroyImmediate(host);
            }
        }

        private static int ServerTiles(int technical, int world)
        {
            int metres = technical > 0 ? technical : world;
            return metres > 0 ? Math.Max(1, (int)Math.Floor(metres / 2d + 0.5d)) : 38;
        }

        private static void CheckServerDimensions(LocationDefinition location)
        {
            int w = ServerTiles(location.Map?.TechnicalWidth ?? 0, location.Map?.Width ?? 0);
            int d = ServerTiles(location.Map?.TechnicalDepth ?? 0, location.Map?.Depth ?? 0);
            Require(location.TileWidth == w && location.TileDepth == d,
                location.Id + ": клиентская сетка " + location.TileWidth + "×" + location.TileDepth
                + " расходится с серверной " + w + "×" + d);
        }

        private static void CheckMap(RoaMinimap minimap, LocationDefinition location)
        {
            CheckServerDimensions(location);
            int w = ServerTiles(location.Map?.TechnicalWidth ?? 0, location.Map?.Width ?? 0);
            int d = ServerTiles(location.Map?.TechnicalDepth ?? 0, location.Map?.Depth ?? 0);
            minimap.SetLocation(location);
            Require(minimap.MapWidth == w && minimap.MapDepth == d, location.Id + ": minimap dimensions");
            Require(minimap.StaticTexture != null && minimap.StaticTexture.width == w
                && minimap.StaticTexture.height == d, location.Id + ": static texture dimensions");
            int[,] samples = { {0, 0}, {w - 1, 0}, {0, d - 1}, {w - 1, d - 1}, {w / 2, d / 2} };
            for (int i = 0; i < samples.GetLength(0); i++)
            {
                int tx = samples[i, 0], tz = samples[i, 1];
                // This construction does not use the client's tile conversion as its oracle.
                Vector3 world = new Vector3((tx - w / 2f + 0.5f) * 2f, 0f, (tz - d / 2f + 0.5f) * 2f);
                RoaCoords.WorldToTile(world, w, d, out int actualX, out int actualZ);
                Require(actualX == tx && actualZ == tz, location.Id + ": server tile round trip");
                Vector2 uv = minimap.WorldToMapNormalized(world);
                Require(Mathf.Abs(uv.x - (tx + 0.5f) / w) < 0.0001f
                    && Mathf.Abs(uv.y - (tz + 0.5f) / d) < 0.0001f,
                    location.Id + ": north +Z/up or edge half-cell lost");
            }
            foreach (float heading in new[] {0f, 90f, 180f, 270f})
            {
                float rotation = RoaMinimap.PlayerIconRotation(heading) * Mathf.Deg2Rad;
                Vector2 icon = new Vector2(-Mathf.Sin(rotation), Mathf.Cos(rotation));
                float yaw = heading * Mathf.Deg2Rad;
                Vector2 direction = new Vector2(Mathf.Sin(yaw), Mathf.Cos(yaw));
                Require(Vector2.Dot(icon, direction) > 0.9999f, "player icon lost cardinal direction " + heading);
            }
        }

        private static void CheckDimensionFixtures(RoaMinimap minimap)
        {
            var odd = new LocationDefinition { Id = "odd-server-rounding",
                Map = new MapDefinition { Width = 9, Depth = 13, Origin = "center" },
                Grid = new GridDefinition { Step = 0.25f } };
            CheckMap(minimap, odd); // 4.5 -> 5 and 6.5 -> 7, never banker's rounding.
            Require(odd.Grid.Step == 0.25f && odd.TileStep == 2f, "author snap and gameplay tile size were conflated");
            odd.Map.TechnicalWidth = 11;
            odd.Map.TechnicalDepth = 17;
            CheckMap(minimap, odd);
            Require(odd.WorldWidth == 11f && odd.WorldDepth == 17f, "technical world dimensions lost");
            var fallback = new LocationDefinition { Id = "server-dimension-fallback", Grid = new GridDefinition { Step = 1f } };
            CheckMap(minimap, fallback);
            Require(fallback.WorldWidth == 76f && fallback.WorldDepth == 76f, "fallback world extent uses author snap");
        }

        private static void CheckCollisionParts(RoaMinimap minimap)
        {
            // Keep the open-courtyard regression independently of the retired settlement ring ID.
            var ring = new LocationObject { Id = "split-wall-fixture", Model = "wallMetalBlock",
                Position = new Vec3(), Collision = "wall", Vision = JObject.Parse("{\"blocks\":true}"),
                CollisionParts = JArray.Parse("[{\"center\":{\"x\":-12,\"z\":0},\"size\":{\"x\":2,\"z\":26}},"
                    + "{\"center\":{\"x\":12,\"z\":0},\"size\":{\"x\":2,\"z\":26}},"
                    + "{\"center\":{\"x\":0,\"z\":-12},\"size\":{\"x\":22,\"z\":2}},"
                    + "{\"center\":{\"x\":0,\"z\":12},\"size\":{\"x\":22,\"z\":2}}]") };
            var location = new LocationDefinition { Id = "split-wall-fixture", Map = new MapDefinition { Width = 76, Depth = 76 },
                Objects = new System.Collections.Generic.List<LocationObject> { ring } };
            CheckMap(minimap, location);
            var tiles = new System.Collections.Generic.HashSet<int>();
            Require(RoaCollisionParts.ForEachTile(ring, 38, 38, (tx, tz) => tiles.Add(tz * 38 + tx)), "split walls missing");
            Require(tiles.Count >= 40 && !tiles.Contains(19 * 38 + 19), "open courtyard filled by footprint");
            Color32 ground = RoaMinimap.GroundColor(null);
            Color32 center = minimap.StaticTexture.GetPixel(19, 19);
            Require(center.Equals(ground), "static minimap painted courtyard interior");
            foreach (int tile in tiles)
            {
                Color32 wall = minimap.StaticTexture.GetPixel(tile % 38, tile / 38);
                Require(!wall.Equals(ground), "collision wall is missing from static minimap");
            }
        }

        public static void RunBatch()
        {
            Run();
        }

        private static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }
}
#endif
