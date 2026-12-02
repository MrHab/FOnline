using System;
using System.Collections;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace RealmOfAshes.World
{
    /// <summary>
    /// Собирает сцену сгенерированной зоны из префабов набора. Экземпляры берутся
    /// из пулов и возвращаются в них при уходе из зоны, поэтому переход из зоны в
    /// зону не создаёт и не уничтожает сотни объектов заново.
    ///
    /// Коллизия ставится по данным, а не по мешу: у преграды тот же бокс, что сервер
    /// строит из collisionParts, поэтому клиент упирается ровно там, где сервер.
    /// Коллайдеры самих префабов выключаются.
    /// </summary>
    public sealed class RoaZoneAssembler : MonoBehaviour
    {
        [Tooltip("Сколько объектов ставить за кадр: сборка не должна подвешивать кадр.")]
        public int ObjectsPerFrame = 40;

        private readonly Dictionary<string, Stack<GameObject>> _pool = new Dictionary<string, Stack<GameObject>>(StringComparer.Ordinal);
        private readonly List<KeyValuePair<string, GameObject>> _active = new List<KeyValuePair<string, GameObject>>();
        private Transform _poolRoot;

        public int ActiveCount { get { return _active.Count; } }
        public int CreatedCount { get; private set; }
        public int MissingPrefabs { get; private set; }

        public IEnumerator Build(LocationDefinition definition, Transform parent,
                                 Dictionary<string, GameObject> roots, Dictionary<string, LocationObject> entries,
                                 Action<float> progress)
        {
            RoaZoneKitCatalog kit = RoaZoneKitCatalog.Instance;
            MissingPrefabs = 0;
            if (definition?.Objects == null || kit == null) yield break;
            int total = definition.Objects.Count;
            int done = 0;
            foreach (LocationObject entry in definition.Objects)
            {
                done++;
                if (entry == null || string.IsNullOrEmpty(entry.Prefab)) continue;
                GameObject instance = Place(kit, entry, parent);
                if (instance == null) { MissingPrefabs++; continue; }
                if (!string.IsNullOrEmpty(entry.Id))
                {
                    roots[entry.Id] = instance;
                    entries[entry.Id] = entry;
                }
                if (done % Mathf.Max(1, ObjectsPerFrame) == 0)
                {
                    progress?.Invoke(total > 0 ? done / (float)total : 1f);
                    yield return null;
                }
            }
            progress?.Invoke(1f);
            if (MissingPrefabs > 0)
                Debug.LogWarning("[ROA] Зона " + definition.Id + ": нет префаба у " + MissingPrefabs + " объектов.");
        }

        /// <summary>
        /// Поставить одну строку набора: так собирается зона, а в городе со своей
        /// сценой — постройки игроков на участках, которых в сцене нет.
        /// </summary>
        public GameObject Place(RoaZoneKitCatalog kit, LocationObject entry, Transform parent)
        {
            if (kit == null || entry == null || string.IsNullOrEmpty(entry.Prefab)) return null;
            GameObject instance = Take(kit, entry.Prefab, parent);
            if (instance == null) return null;
            instance.name = string.IsNullOrEmpty(entry.Id) ? entry.Prefab : entry.Id;
            RoaLocationLoader.ApplyTransform(instance.transform, entry);
            RealmOfAshes.Game.RoaApocalypseVisuals.EnsureRecoveredMappedNativePose(instance.transform, entry.Model, entry.Prefab, entry);
            ConfigureCollision(instance, entry);
            // Объект с подсказкой помечаем: по метке её находит наведение курсора.
            var tag = instance.GetComponent<RealmOfAshes.Game.RoaWorldObjectTag>();
            if (entry.Hover != null)
            {
                if (tag == null) tag = instance.AddComponent<RealmOfAshes.Game.RoaWorldObjectTag>();
                tag.ObjectId = entry.Id;
                ConfigureHoverProbe(instance, entry);
            }
            else
            {
                if (tag != null) tag.ObjectId = string.Empty;
                // Экземпляр из пула мог носить зону наведения от прошлой вещи.
                foreach (BoxCollider box in instance.GetComponents<BoxCollider>())
                    if (box.isTrigger) box.enabled = false;
            }
            instance.SetActive(true);
            return instance;
        }

        /// <summary>Вернуть в пул один объект: снесённую постройку на участке.</summary>
        public void Release(GameObject instance)
        {
            if (instance == null) return;
            int index = _active.FindIndex(pair => pair.Value == instance);
            if (index < 0) return;
            string key = _active[index].Key;
            _active.RemoveAt(index);
            instance.SetActive(false);
            instance.transform.SetParent(PoolRoot(), false);
            if (!_pool.TryGetValue(key, out Stack<GameObject> stack))
            {
                stack = new Stack<GameObject>();
                _pool[key] = stack;
            }
            stack.Push(instance);
        }

        /// <summary>Вернуть все объекты зоны в пулы.</summary>
        public void ReleaseAll()
        {
            Transform poolRoot = PoolRoot();
            foreach (KeyValuePair<string, GameObject> pair in _active)
            {
                if (pair.Value == null) continue;
                pair.Value.SetActive(false);
                pair.Value.transform.SetParent(poolRoot, false);
                if (!_pool.TryGetValue(pair.Key, out Stack<GameObject> stack))
                {
                    stack = new Stack<GameObject>();
                    _pool[pair.Key] = stack;
                }
                stack.Push(pair.Value);
            }
            _active.Clear();
        }

        private GameObject Take(RoaZoneKitCatalog kit, string key, Transform parent)
        {
            GameObject instance = null;
            if (_pool.TryGetValue(key, out Stack<GameObject> stack))
            {
                while (stack.Count > 0 && instance == null) instance = stack.Pop();
            }
            if (instance == null)
            {
                GameObject prefab = kit.Find(key);
                if (prefab == null) return null;
                instance = Instantiate(prefab);
                instance.SetActive(false);
                foreach (Collider collider in instance.GetComponentsInChildren<Collider>(true)) collider.enabled = false;
                CreatedCount++;
            }
            instance.transform.SetParent(parent, false);
            _active.Add(new KeyValuePair<string, GameObject>(key, instance));
            return instance;
        }

        /// <summary>
        /// Зона наведения вещи с подсказкой: отдельный триггер поверх её коллизии.
        /// Настоящая коробка бывает тонкой, как вывеска в палец толщиной, — в такую
        /// курсором не попасть; триггер шире, а ходьбе он не мешает.
        /// </summary>
        private static void ConfigureHoverProbe(GameObject instance, LocationObject entry)
        {
            BoxCollider probe = null;
            foreach (BoxCollider box in instance.GetComponents<BoxCollider>())
            {
                if (box.isTrigger) { probe = box; break; }
            }
            if (probe == null)
            {
                probe = instance.AddComponent<BoxCollider>();
                probe.isTrigger = true;
            }
            float width = Mathf.Max(1.6f, entry.Footprint != null ? entry.Footprint.X : 1f);
            float depth = Mathf.Max(1.6f, entry.Footprint != null ? entry.Footprint.Z : 1f);
            probe.size = new Vector3(width, 2.2f, depth);
            probe.center = new Vector3(0f, 1.1f, 0f);
            probe.enabled = true;
        }

        public static void ConfigureCollision(GameObject instance, LocationObject entry)
        {
            // Берём именно сплошные короба: у вещи с подсказкой рядом живёт триггер
            // наведения, и перепутать их — значит снять с объекта коллизию.
            List<BoxCollider> boxes = new List<BoxCollider>();
            foreach (BoxCollider candidate in instance.GetComponents<BoxCollider>())
                if (!candidate.isTrigger) boxes.Add(candidate);
            bool solid = string.Equals(entry.Collision, "solid", StringComparison.OrdinalIgnoreCase)
                && entry.CollisionParts != null && entry.CollisionParts.Count > 0;
            int used = 0;
            if (solid)
            {
                // Короб на каждую часть: у мастерской участка это постройка и
                // штабели двора, как их считает сервер.
                foreach (JToken token in entry.CollisionParts)
                {
                    if (!(token is JObject part)) continue;
                    BoxCollider box = used < boxes.Count ? boxes[used] : instance.AddComponent<BoxCollider>();
                    if (used >= boxes.Count) boxes.Add(box);
                    used++;
                    float sizeX = Number(part["size"]?["x"], 1f);
                    float sizeZ = Number(part["size"]?["z"], 1f);
                    float height = Mathf.Max(0.3f, Number(part["height"], 1.5f));
                    float centerX = Number(part["center"]?["x"], 0f);
                    float centerZ = Number(part["center"]?["z"], 0f);
                    // Часть задана в осях объекта, как её поворачивает сервер
                    // (model-colliders.transformedBounds): оси сервера и Unity совпадают
                    // (RoaCoords.ToUnity), масштаб и поворот даёт сам объект.
                    box.size = new Vector3(Mathf.Max(0.05f, sizeX), height, Mathf.Max(0.05f, sizeZ));
                    box.center = new Vector3(centerX, height * 0.5f, centerZ);
                    box.enabled = true;
                }
            }
            // Экземпляр из пула мог носить лишние короба от прошлой вещи.
            for (int i = used; i < boxes.Count; i++) boxes[i].enabled = false;
        }

        private static float Number(JToken token, float fallback)
        {
            if (token == null) return fallback;
            if (token.Type == JTokenType.Float || token.Type == JTokenType.Integer) return token.Value<float>();
            return fallback;
        }

        private Transform PoolRoot()
        {
            if (_poolRoot == null)
            {
                var root = new GameObject("ZoneKitPool");
                root.SetActive(false);
                root.transform.SetParent(transform, false);
                _poolRoot = root.transform;
            }
            return _poolRoot;
        }
    }
}
