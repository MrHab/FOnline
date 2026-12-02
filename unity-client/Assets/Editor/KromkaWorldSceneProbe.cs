#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Kromka.Authoring;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Kromka.EditorTools
{
    /// <summary>Editor gate proving that the generated world is editable Unity content.</summary>
    public static class KromkaWorldSceneProbe
    {
        [MenuItem("Кромка/Проверки/Авторские сцены")]
        public static void Run()
        {
            JObject catalog = ReadProjectJson("data/kromka/locations.json");
            JArray locations = (JArray)catalog["locations"];
            JObject graph = ReadProjectJson("data/kromka/zone-graph.json");
            var zones = ((JArray)graph["zones"]).OfType<JObject>().ToArray();
            Require(locations.Count == 53 && zones.Length == 197,
                "неполный каталог мест/секторов: " + locations.Count + "/" + zones.Length);
            var locationIds = locations.OfType<JObject>().Select(row => row.Value<string>("id")).ToArray();
            Require(locationIds.Distinct(StringComparer.Ordinal).Count() == locationIds.Length,
                "повторяющиеся ID в каталоге мест");
            var buildPaths = new HashSet<string>(EditorBuildSettings.scenes
                .Where(scene => scene.enabled).Select(scene => scene.path), StringComparer.Ordinal);
            Require(buildPaths.Contains("Assets/Scenes/Wasteland.unity"), "нет bootstrap-сцены Wasteland");
            var expectedScenes = new HashSet<string>(StringComparer.Ordinal);
            foreach (string id in locationIds.Concat(zones.Select(zone => zone.Value<string>("id")))
                         .Concat(new[] { "clanSiege" }))
            {
                string path = KromkaLocationSceneCatalog.ScenePath(id);
                Require(!string.IsNullOrWhiteSpace(path) && AssetDatabase.LoadAssetAtPath<SceneAsset>(path) != null,
                    "нет сохранённой сцены " + id);
                Require(buildPaths.Contains(path), "сцена " + id + " отсутствует в сборке");
                expectedScenes.Add(path);
            }
            string[] orphanScenes = AssetDatabase.FindAssets("t:Scene", new[] { "Assets/Scenes/Kromka/Locations" })
                .Select(AssetDatabase.GUIDToAssetPath)
                .Where(path => buildPaths.Contains(path) && !expectedScenes.Contains(path)).ToArray();
            Require(orphanScenes.Length == 0,
                "в сборке есть сцены без авторского места/сектора: " + string.Join(", ", orphanScenes));

            var integrated = new Dictionary<string,string>(StringComparer.Ordinal);
            foreach (JObject zone in zones)
                foreach (JObject place in (zone["places"] as JArray ?? new JArray()).OfType<JObject>())
                    if (place.Value<bool?>("site") == true)
                        integrated.Add(place.Value<string>("locationId"), zone.Value<string>("id"));
            Require(integrated.Count == 16, "неверное число встроенных площадок: " + integrated.Count);
            foreach (JObject row in locations.OfType<JObject>())
            {
                string id = row.Value<string>("id");
                if (integrated.TryGetValue(id, out string host)) ValidateIntegratedSite(id, host, buildPaths);
                else ValidateLocation(row, buildPaths);
            }
            ValidatePrivateArena(buildPaths);

            Debug.Log("[KROMKA SCENE AUDIT] PASS: " + locations.Count + " мест (" + integrated.Count
                + " встроенных), " + zones.Length + " секторов, приватная арена;"
                + " сохранённые коллизии, метки и авторский состав проверены.");
            if (Application.isBatchMode && !RealmOfAshes.EditorTools.RoaClientAuditRunner.IsRunning)
                EditorApplication.Exit(0);
        }

        private static void ValidateLocation(JObject row, HashSet<string> buildPaths)
        {
            string id = row["id"]?.Value<string>() ?? string.Empty;
            string type = row["locationType"]?.Value<string>() ?? string.Empty;
            string path = KromkaLocationSceneCatalog.ScenePath(id);
            Require(AssetDatabase.LoadAssetAtPath<SceneAsset>(path) != null, "не создана сцена " + id);
            Require(buildPaths.Contains(path), "сцена " + id + " не добавлена в Build Settings");

            Scene scene = EditorSceneManager.OpenScene(path, OpenSceneMode.Single);
            KromkaLocationAuthoring location = Components<KromkaLocationAuthoring>(scene).SingleOrDefault();
            Require(location != null, id + ": нет KromkaLocationAuthoring");
            Require(location.Validate(out string error), id + ": " + error);
            Require(location.StableLocationId == id, id + ": ID корневого компонента не совпадает");
            Require(location.VisualProfileId == row["visualProfile"]?.Value<string>(),
                id + ": неверный визуальный профиль");
            Require(location.AmbientProfileId == row["ambientProfile"]?.Value<string>(),
                id + ": неверный профиль окружения");
            // Saved rooms and city scenes now have their own native appearance
            // recipes. Their actual markers, assets and size are checked below.
            bool practicalYard = path == RealmOfAshes.EditorTools.RoaTutorialYardAuthoring.ScenePath;

            RoaUnityLocationScene runtime = Components<RoaUnityLocationScene>(scene).SingleOrDefault();
            Require(runtime != null && runtime.LocationId == id, id + ": нет runtime-моста Unity-сцены");
            Require(runtime.ReplaceServerStaticGeometry, id + ": старая JSON-геометрия не отключена");
            Require(runtime.GroundRenderer != null, id + ": не назначен редактируемый ground renderer");

            KromkaPlacedObjectAuthoring[] objects = Components<KromkaPlacedObjectAuthoring>(scene);
            Require(objects.Length >= MinimumObjects(type), id + ": слишком мало авторских объектов");
            Require(objects.Select(marker => marker.StableObjectId)
                    .Where(value => !string.IsNullOrWhiteSpace(value))
                    .Distinct(StringComparer.Ordinal).Count() == objects.Length,
                id + ": повторяются стабильные ID объектов");
            // Движение: флаг маркера, коллайдеры сцены и collision в data обязаны говорить
            // одно. Экспортёр выводит collision из флага, клиент останавливает игрока
            // только коллайдером, сервер — только строкой data. 319 строк прежнего
            // набора окружения расходились здесь с переноса в Кромку, и полный экспорт
            // любой из 42 сцен молча превратил бы их в преграды на сервере.
            JObject definition = ReadProjectJson("data/locations/" + id + ".json");
            var rows = (definition["objects"] as JArray ?? new JArray())
                .OfType<JObject>()
                .GroupBy(entry => entry["id"]?.Value<string>() ?? string.Empty, StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
            ValidateAppearance(id, definition, objects, rows);
            // Состав строк: экспорт оставляет статическую строку только при маркере в сцене, а
            // клиент без объекта сцены её не показывает. 18 сюжетных целей и шлюзов лабораторий
            // жили так с 15.09: нажималось «использовать» на пустом месте.
            var markerIds = new HashSet<string>(objects.Select(marker => marker.StableObjectId), StringComparer.Ordinal);
            string[] unmarked = rows.Where(pair => !string.IsNullOrEmpty(pair.Key) && !IsLiveRow(pair.Value)
                                                   && !markerIds.Contains(pair.Key))
                .Select(pair => pair.Key).ToArray();
            Require(unmarked.Length == 0, id + ": статические строки data без объекта сцены: "
                + string.Join(", ", unmarked) + " («Кромка/Авторинг/Дополнить сцены маркерами строк data»)");
            foreach (KromkaPlacedObjectAuthoring marker in objects.Where(marker => marker.Role != "terrain"))
            {
                RoaUnityLocationObject bridge = marker.GetComponent<RoaUnityLocationObject>();
                Require(bridge != null && bridge.ObjectId == marker.StableObjectId,
                    id + ": объект " + marker.StableObjectId + " не связан с сервером");
                Require(marker.BlocksMovement == KromkaWorldSceneExporter.HasPhysicalCollider(marker.gameObject),
                    id + ": у объекта " + marker.StableObjectId + " флаг движения ("
                    + marker.BlocksMovement + ") расходится с коллайдерами сцены");
                Require(rows.TryGetValue(marker.StableObjectId, out JObject data),
                    id + ": объект " + marker.StableObjectId + " не экспортирован в data");
                string collision = data["collision"]?.Value<string>() ?? string.Empty;
                Require(KromkaWorldSceneExporter.CollisionFor(marker.BlocksMovement, collision) == collision,
                    id + ": экспорт сцены сменил бы collision объекта " + marker.StableObjectId
                    + " с \"" + collision + "\"");
                // Теги экспорт берёт с маркера: расхождение молча сняло бы quest-object с антенны
                // заставы и вернуло бы койке учебного двора теги сна.
                string[] dataTags = data["tags"] is JArray tagRows ? tagRows.Values<string>().ToArray() : Array.Empty<string>();
                Require(dataTags.SequenceEqual(marker.GameplayTags, StringComparer.Ordinal),
                    id + ": теги объекта " + marker.StableObjectId + " в data [" + string.Join(", ", dataTags)
                    + "] расходятся с маркером [" + string.Join(", ", marker.GameplayTags) + "]");
                // Преграды и размах: data обязана хранить ровно то, что напишет экспорт, иначе
                // сервер останавливает игрока не там, где клиент.
                JObject expected = KromkaWorldSceneExporter.ExportedCollision(marker, data);
                foreach (string field in new[] { "footprint", "collisionParts" })
                    Require(SameNumbers(expected[field], data[field]),
                        id + ": экспорт сцены сменил бы " + field + " объекта " + marker.StableObjectId
                        + ": в data " + (data[field]?.ToString(Newtonsoft.Json.Formatting.None) ?? "нет")
                        + ", в сцене " + (expected[field]?.ToString(Newtonsoft.Json.Formatting.None) ?? "нет"));
            }

            int expectedAnomalies = row["anomalyFields"] is JArray fields ? fields.Count : 0;
            KromkaAnomalyAuthoring[] anomalies = Components<KromkaAnomalyAuthoring>(scene);
            Require(anomalies.Length == expectedAnomalies, id + ": неверное число аномалий");
            foreach (KromkaAnomalyAuthoring anomaly in anomalies)
            {
                float arrivalDistance = Vector3.Distance(anomaly.transform.position,
                    location.PlayerArrival.position);
                float migrationDistance = Vector3.Distance(anomaly.transform.position,
                    location.MigrationArrival.position);
                Require(arrivalDistance > anomaly.Radius + 2f, id + ": вход игрока находится в аномалии");
                Require(migrationDistance > anomaly.Radius + 2f, id + ": точка миграции находится в аномалии");
            }

            if (type == "clan_base")
            {
                // The old decorative "-approach-" roots were removed by the
                // native room rebuild. The three authoritative relay objectives
                // are the distinct assault destinations; the room movement probe
                // walks an actual capsule from arrival to each one.
                foreach (int lane in new[] { 1, 2, 3 })
                {
                    string relayId = id + "-relay-" + lane;
                    Require(rows.TryGetValue(relayId, out JObject relay)
                        && relay.Value<string>("role") == "siege_objective"
                        && objects.Count(marker => marker.StableObjectId == relayId) == 1,
                        id + ": нет авторитетной цели линии штурма " + relayId);
                    Require(Math.Abs(relay["position"].Value<double>("x") - (lane - 2) * 18) < .001
                        && Math.Abs(relay["position"].Value<double>("z") + 3) < .001,
                        id + ": сдвинута линия штурма " + relayId);
                }
                Require(CountNames(scene, "-module-socket-") == 6, id + ": нужно шесть модульных позиций");
            }
            if (type == "personal_base")
            {
                var sockets = objects.Where(marker => marker.GameplayTags.Contains("personal-build-socket")).ToArray();
                Require(sockets.Length == 12, id + ": нужно 12 строительных ячеек");
                foreach (var socket in sockets)
                    Require(socket.Role == "build_socket" && socket.transform.childCount == 0
                        && socket.GetComponent<Renderer>() == null && socket.GetComponent<Collider>() == null,
                        id + ": у строительной ячейки есть постоянная геометрия " + socket.StableObjectId);
            }
            if (practicalYard)
            {
                // Всё, что собирает RoaTutorialYardAuthoring.ComposeGameplay.
                foreach (string required in new[]
                         { "yard_cover_a", "yard_repair_bench", "yard_ore", "yard_wood", "yard_caravan_truck",
                           "yard_gate_left", "yard_gate_right", "yard_casualty_cot" })
                    Require(objects.Any(marker => marker.StableObjectId == required),
                        id + ": в учебном дворе нет " + required);
            }
            else if (type == "tutorial")
            {
                Require(CountNames(scene, "-tower-12") == 1, id + ": нет башни №12");
                Require(CountNames(scene, "-training-range") == 1, id + ": нет учебного стрельбища");
                Require(CountNames(scene, "-caravan-loading") == 1, id + ": нет каравана к отправке");
            }
        }

        private static void ValidateIntegratedSite(string id, string host, HashSet<string> buildPaths)
        {
            string path = KromkaLocationSceneCatalog.ScenePath(id);
            Require(path == KromkaLocationSceneCatalog.ScenePath(host) && buildPaths.Contains(path),
                id + ": неверная сцена встроенной площадки");
            Scene scene = EditorSceneManager.OpenScene(path, OpenSceneMode.Single);
            RoaUnityLocationScene runtime = Components<RoaUnityLocationScene>(scene).SingleOrDefault();
            Require(runtime != null && runtime.LocationId == host,
                id + ": загружена не сцена принимающего сектора " + host);
            KromkaSiteAuthoring[] matches = Components<KromkaSiteAuthoring>(scene)
                .Where(site => site.SiteId == id).ToArray();
            Require(matches.Length == 1, id + ": нет единственной авторской площадки в секторе");
            JObject authored = (ReadProjectJson("data/zones/authored/" + host + ".json")["sites"]
                as JArray ?? new JArray()).OfType<JObject>()
                .SingleOrDefault(site => site.Value<string>("id") == id);
            Require(authored != null, id + ": серверный сектор не хранит площадку");
            KromkaSiteAuthoring actual = matches[0];
            Require(actual.DisplayName == authored.Value<string>("name")
                    && actual.Kind == authored.Value<string>("kind")
                    && actual.Safe == authored.Value<bool>("safe")
                    && Near(actual.transform.position.x, authored.Value<float>("x"))
                    && Near(actual.transform.position.z, authored.Value<float>("z"))
                    && Near(actual.Size.x, 2f * authored.Value<float>("halfX"))
                    && Near(actual.Size.y, 2f * authored.Value<float>("halfZ"))
                    // Authored yaw is exported to three decimals in radians.
                    && Mathf.Abs(Mathf.DeltaAngle(actual.transform.eulerAngles.y,
                        authored.Value<float>("rotationY") * Mathf.Rad2Deg)) <= .03f,
                id + ": положение, размер, режим безопасности или назначение площадки расходится с сервером");
        }

        private static void ValidatePrivateArena(HashSet<string> buildPaths)
        {
            const string id = "clanSiege";
            JObject definition = ReadProjectJson("data/locations/clanSiege.json");
            Require(definition.Value<bool>("privateInstance") && definition.Value<bool>("noGlobalMap")
                    && definition.Value<string>("pvpMode") == "pvp"
                    && !definition.Value<bool>("respawnAllowed"),
                "приватная арена потеряла серверные правила");
            string path = KromkaLocationSceneCatalog.ScenePath(id);
            Require(buildPaths.Contains(path), "приватная арена не включена в сборку");
            Scene scene = EditorSceneManager.OpenScene(path, OpenSceneMode.Single);
            KromkaLocationAuthoring authoring = Components<KromkaLocationAuthoring>(scene).SingleOrDefault();
            RoaUnityLocationScene runtime = Components<RoaUnityLocationScene>(scene).SingleOrDefault();
            Require(authoring != null && authoring.StableLocationId == id
                    && runtime != null && runtime.LocationId == id,
                "сохранённая приватная арена не соответствует своему ID");
            var sourceIds = (definition["objects"] as JArray ?? new JArray()).OfType<JObject>()
                .Select(row => row.Value<string>("id")).OrderBy(value => value, StringComparer.Ordinal).ToArray();
            var sceneIds = Components<KromkaPlacedObjectAuthoring>(scene)
                .Where(marker => marker.Role != "terrain").Select(marker => marker.StableObjectId)
                .OrderBy(value => value, StringComparer.Ordinal).ToArray();
            Require(sourceIds.Length == 10 && sourceIds.SequenceEqual(sceneIds, StringComparer.Ordinal),
                "приватная арена потеряла один из десяти игровых объектов");
            KromkaSpawnAuthoring[] spawns = Components<KromkaSpawnAuthoring>(scene);
            Require(spawns.Count(spawn => spawn.Kind == KromkaSpawnKind.ClanAttacker) == 7
                    && spawns.Count(spawn => spawn.Kind == KromkaSpawnKind.ClanDefender) == 7,
                "приватная арена потеряла одну из 14 полос штурма");
        }

        private static void ValidateAppearance(string id, JObject definition,
            KromkaPlacedObjectAuthoring[] markers, Dictionary<string,JObject> rows)
        {
            bool room = definition["roomAppearanceTheme"] != null;
            bool city = definition["cityAppearanceTheme"] != null;
            Require(room != city, id + ": нужен ровно один авторский рецепт комнаты или города");
            string recipeFile = "data/kromka/" + (room ? "room" : "city")
                + "-appearance-layouts/" + id + ".json";
            JObject recipe = ReadProjectJson(recipeFile);
            Require(recipe.Value<string>("id") == id
                    && definition.Value<string>(room ? "roomAppearanceTheme" : "cityAppearanceTheme")
                    == recipe.Value<string>("theme"),
                id + ": сохранённый облик не соответствует лоровому рецепту");
            var expected = new Dictionary<string,JObject>(StringComparer.Ordinal);
            foreach (JObject entry in (recipe["replacements"] as JArray ?? new JArray()).OfType<JObject>()
                         .Concat((recipe["additions"] as JArray ?? new JArray()).OfType<JObject>()))
                expected[entry.Value<string>("id")] = entry;
            var byId = markers.ToDictionary(marker => marker.StableObjectId, StringComparer.Ordinal);
            foreach (var pair in expected)
            {
                Require(rows.TryGetValue(pair.Key, out JObject row),
                    id + ": сохранённая строка объекта отсутствует: " + pair.Key);
                Require(byId.TryGetValue(pair.Key, out KromkaPlacedObjectAuthoring marker),
                    id + ": сохранённый маркер объекта отсутствует: " + pair.Key);
                JObject entry = pair.Value;
                Require(PrefabName(row.Value<string>("nativePrefab")) == PrefabName(entry.Value<string>("prefab")),
                    id + ": неверная нативная модель " + pair.Key);
                Require(Near(marker.transform.lossyScale.x, 1f)
                        && Near(marker.transform.lossyScale.y, 1f)
                        && Near(marker.transform.lossyScale.z, 1f),
                    id + ": модель растянута " + pair.Key);
                if (entry["x"] != null) Require(Near(row["position"].Value<float>("x"), entry.Value<float>("x")),
                    id + ": смещена авторская X-позиция " + pair.Key);
                if (entry["z"] != null) Require(Near(row["position"].Value<float>("z"), entry.Value<float>("z")),
                    id + ": смещена авторская Z-позиция " + pair.Key);
                if (entry.Value<bool?>("blocksMovement") == false)
                    Require(row.Value<string>("collision") == "none" && !marker.BlocksMovement,
                        id + ": проходной объект физически блокирует игрока " + pair.Key);
                if (entry.Value<bool?>("splitShell") != true)
                    Require(marker.GetComponentsInChildren<Renderer>(true).Any(),
                        id + ": у авторской модели нет видимой геометрии " + pair.Key);
            }
        }

        private static string PrefabName(string value)
        {
            return Path.GetFileNameWithoutExtension((value ?? string.Empty).Replace('\\', '/'));
        }

        private static bool Near(float a, float b) => Mathf.Abs(a - b) <= .002f;

        // Правило клиента RoaLocationData.IsLiveEntity в объёме экспортёра: живых сцена не описывает.
        private static bool IsLiveRow(JObject row)
        {
            string kind = row?["entity"]?["kind"]?.Value<string>() ?? string.Empty;
            if (kind == "npc" || kind == "enemy" || kind == "creature" || kind == "player") return true;
            return row?["tags"] is JArray tags && tags.Values<string>()
                .Any(tag => tag == "npc" || tag == "living" || tag == "hostile" || tag == "mutant");
        }

        // Числа сравниваются с допуском в полмиллиметра: 8 и 8.0 после чтения JSON — разные токены.
        private static bool SameNumbers(JToken expected, JToken actual)
        {
            if (expected == null || actual == null) return expected == null && actual == null;
            if (expected is JValue a && actual is JValue b)
            {
                bool numeric = (a.Type == JTokenType.Float || a.Type == JTokenType.Integer)
                               && (b.Type == JTokenType.Float || b.Type == JTokenType.Integer);
                return numeric ? Math.Abs(a.Value<double>() - b.Value<double>()) <= 0.0005 : JToken.DeepEquals(a, b);
            }
            if (expected is JArray left && actual is JArray right)
                return left.Count == right.Count && left.Zip(right, SameNumbers).All(same => same);
            if (expected is JObject first && actual is JObject second)
                return first.Count == second.Count && first.Properties()
                    .All(property => second[property.Name] != null && SameNumbers(property.Value, second[property.Name]));
            return false;
        }

        private static int MinimumObjects(string type)
        {
            switch (type)
            {
                case "clan_base": return 15;
                case "personal_base": return 15;
                case "tutorial": return 8;
                case "faction_capital": return 7;
                default: return 6;
            }
        }

        private static int CountNames(Scene scene, string fragment)
        {
            return scene.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<Transform>(true))
                .Count(item => item.name.IndexOf(fragment, StringComparison.Ordinal) >= 0);
        }

        private static GameObject Find(Scene scene, string exactName)
        {
            return scene.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<Transform>(true))
                .Where(item => item.name == exactName).Select(item => item.gameObject).FirstOrDefault();
        }

        private static T[] Components<T>(Scene scene) where T : Component
        {
            return scene.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<T>(true)).ToArray();
        }

        private static JObject ReadProjectJson(string relativePath)
        {
            string root = Path.GetFullPath(Path.Combine(Application.dataPath, "../.."));
            return JObject.Parse(File.ReadAllText(Path.Combine(root,
                relativePath.Replace('/', Path.DirectorySeparatorChar))));
        }

        private static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException("[KROMKA SCENE AUDIT] " + message);
        }
    }
}
#endif
