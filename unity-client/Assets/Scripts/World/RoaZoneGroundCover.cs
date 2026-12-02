using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.Rendering;

namespace RealmOfAshes.World
{
    /// <summary>
    /// Disabled render-only augmentation. Authored plants/rocks retain their
    /// native size, source IDs and authoritative collision/visibility contracts.
    /// </summary>
    public sealed class RoaZoneGroundCover : MonoBehaviour
    {
        public const float SlotMetres = 40f;
        public const int DesktopPerSlot = 220;
        public const int MobilePerSlot = 120;
        public const int WindowRadiusSlots = 1;
        private const float TrailClearMetres = 1.7f;
        private const float NodeClearMetres = 3.5f;
        private const float CellMetres = 10f;

        private struct Kind
        {
            public string Prefab;
            public float Weight;
            public float MinRadius;
            public float MaxRadius;
        }

        // Радиус — половина ширины экземпляра в метрах: размер задаётся по мешу, а не по масштабу префаба.
        private static readonly Kind[] Kinds =
        {
            new Kind { Prefab = "dry_bush", Weight = 0.65f, MinRadius = 0.4f, MaxRadius = 1.05f },
            new Kind { Prefab = "rubble_rock", Weight = 0.35f, MinRadius = 0.15f, MaxRadius = 0.4f }
        };

        private sealed class Part
        {
            public Mesh Mesh;
            public Material[] Materials;
            public Matrix4x4 Local;
            public readonly Stack<GameObject> Pool = new Stack<GameObject>();
        }

        private sealed class Blocker
        {
            public Vector2 Point;
            public float Radius;
        }

        private struct Piece
        {
            public int Part;
            public Matrix4x4 Matrix;
        }

        private readonly List<Part> _parts = new List<Part>();
        private readonly Dictionary<int, List<KeyValuePair<int, GameObject>>> _shown = new Dictionary<int, List<KeyValuePair<int, GameObject>>>();
        private readonly List<int> _leaving = new List<int>();
        private List<Piece>[] _slots = Array.Empty<List<Piece>>();
        private int _slotsX;
        private int _slotsZ;
        private float _halfWidth;
        private float _halfDepth;
        private int _centerX = int.MinValue;
        private int _centerZ = int.MinValue;
        private int _radius = -1;

#if UNITY_EDITOR
        public readonly List<Matrix4x4> EditorRootMatrices = new List<Matrix4x4>();
#endif
        public int InstanceCount { get; private set; }
        public int ActivePieces { get; private set; }
        public int CreatedPieces { get; private set; }
        public int ShownSlots { get { return _shown.Count; } }

        // The measured kit bush/rock are 2.58m/2.45m high. Render-only instances
        // would create opaque walk-through objects absent from server collision/LoS.
        // Keep the authored native source objects and offline ecology; add no cover.
        public const bool RenderOnlyAugmentationEnabled = false;
        public void Build(LocationDefinition zone, bool mobile, IReadOnlyDictionary<string, GameObject> nativeRoots = null)
        {
            Clear();
            enabled = false;
        }

        private void LateUpdate()
        {
            Camera view = Camera.main;
            if (view != null) ShowAround(Focus(view), WindowRadiusSlots);
        }

        /// <summary>Точка земли, куда смотрит камера.</summary>
        public Vector3 Focus(Camera view)
        {
            Vector3 focus = view.transform.position;
            Vector3 forward = view.transform.forward;
            if (forward.y < -0.05f)
            {
                float groundY = transform.position.y;
                for (int attempt = 0; attempt < 2; attempt++)
                {
                    focus = view.transform.position + forward *
                        ((groundY - view.transform.position.y) / forward.y);
                    groundY = RoaZoneReliefProjection.GroundHeightAt(focus.x, focus.z);
                }
            }
            return focus;
        }

        /// <summary>Поставить слоты в квадрате radius вокруг точки мира и убрать остальные.</summary>
        public void ShowAround(Vector3 focus, int radius)
        {
            if (_slots.Length == 0) return;
            Vector3 local = transform.InverseTransformPoint(focus);
            int cx = Mathf.FloorToInt((local.x + _halfWidth) / SlotMetres);
            int cz = Mathf.FloorToInt((local.z + _halfDepth) / SlotMetres);
            if (cx == _centerX && cz == _centerZ && radius == _radius) return;
            _centerX = cx;
            _centerZ = cz;
            _radius = radius;

            _leaving.Clear();
            foreach (int slot in _shown.Keys)
            {
                int sx = slot % _slotsX, sz = slot / _slotsX;
                if (Mathf.Abs(sx - cx) > radius || Mathf.Abs(sz - cz) > radius) _leaving.Add(slot);
            }
            foreach (int slot in _leaving) Hide(slot);

            for (int sz = Mathf.Max(0, cz - radius); sz <= Mathf.Min(_slotsZ - 1, cz + radius); sz++)
            {
                for (int sx = Mathf.Max(0, cx - radius); sx <= Mathf.Min(_slotsX - 1, cx + radius); sx++)
                {
                    int slot = sz * _slotsX + sx;
                    if (!_shown.ContainsKey(slot)) Show(slot);
                }
            }
        }

        private void Show(int slot)
        {
            var list = new List<KeyValuePair<int, GameObject>>(_slots[slot].Count);
            foreach (Piece piece in _slots[slot])
            {
                Part part = _parts[piece.Part];
                GameObject instance = null;
                while (part.Pool.Count > 0 && instance == null) instance = part.Pool.Pop();
                if (instance == null)
                {
                    instance = new GameObject(part.Mesh.name);
                    instance.transform.SetParent(transform, false);
                    instance.AddComponent<MeshFilter>().sharedMesh = part.Mesh;
                    var renderer = instance.AddComponent<MeshRenderer>();
                    renderer.sharedMaterials = part.Materials;
                    renderer.shadowCastingMode = ShadowCastingMode.Off;
                    renderer.receiveShadows = true;
                    renderer.lightProbeUsage = LightProbeUsage.Off;
                    renderer.reflectionProbeUsage = ReflectionProbeUsage.Off;
                    CreatedPieces++;
                }
                instance.transform.localPosition = piece.Matrix.GetColumn(3);
                instance.transform.localRotation = piece.Matrix.rotation;
                instance.transform.localScale = piece.Matrix.lossyScale;
                instance.SetActive(true);
                list.Add(new KeyValuePair<int, GameObject>(piece.Part, instance));
            }
            _shown[slot] = list;
            ActivePieces += list.Count;
        }

        private void Hide(int slot)
        {
            if (!_shown.TryGetValue(slot, out List<KeyValuePair<int, GameObject>> list)) return;
            foreach (KeyValuePair<int, GameObject> pair in list)
            {
                if (pair.Value == null) continue;
                pair.Value.SetActive(false);
                _parts[pair.Key].Pool.Push(pair.Value);
            }
            ActivePieces -= list.Count;
            _shown.Remove(slot);
        }

        private void Clear()
        {
            for (int i = transform.childCount - 1; i >= 0; i--)
            {
                GameObject child = transform.GetChild(i).gameObject;
                if (Application.isPlaying) Destroy(child);
                else DestroyImmediate(child);
            }
#if UNITY_EDITOR
            EditorRootMatrices.Clear();
#endif
            _parts.Clear();
            _shown.Clear();
            _slots = Array.Empty<List<Piece>>();
            InstanceCount = 0;
            ActivePieces = 0;
            CreatedPieces = 0;
            _centerX = _centerZ = int.MinValue;
            _radius = -1;
        }

        private List<int> ExtractParts(GameObject prefab, out Bounds bounds)
        {
            var indices = new List<int>();
            bounds = new Bounds();
            if (prefab == null) return indices;
            Matrix4x4 toRoot = prefab.transform.worldToLocalMatrix;
            bool any = false;
            foreach (MeshFilter filter in prefab.GetComponentsInChildren<MeshFilter>(true))
            {
                Mesh mesh = filter.sharedMesh;
                MeshRenderer renderer = filter.GetComponent<MeshRenderer>();
                if (mesh == null || renderer == null || !renderer.enabled
                    || !ActiveWithin(filter.transform, prefab.transform)) continue;
                Matrix4x4 local = toRoot * filter.transform.localToWorldMatrix;
                indices.Add(_parts.Count);
                _parts.Add(new Part { Mesh = mesh, Materials = renderer.sharedMaterials, Local = local });
                Bounds meshBounds = mesh.bounds;
                for (int corner = 0; corner < 8; corner++)
                {
                    Vector3 p = meshBounds.center + Vector3.Scale(meshBounds.extents, new Vector3(
                        (corner & 1) == 0 ? -1f : 1f, (corner & 2) == 0 ? -1f : 1f, (corner & 4) == 0 ? -1f : 1f));
                    p = local.MultiplyPoint3x4(p);
                    if (!any) { bounds = new Bounds(p, Vector3.zero); any = true; }
                    else bounds.Encapsulate(p);
                }
            }
            return indices;
        }

        private static bool ActiveWithin(Transform node, Transform root)
        {
            for (Transform current = node; current != null; current = current.parent)
            {
                if (!current.gameObject.activeSelf) return false;
                if (current == root) return true;
            }
            return false;
        }

        // Объекты зоны в ячейках по 10 м: покров проверяет только соседние ячейки.
        private static Dictionary<long, List<Blocker>> CollectBlockers(LocationDefinition zone)
        {
            var cells = new Dictionary<long, List<Blocker>>();
            int w = zone.TileWidth, d = zone.TileDepth;
            void Add(Vector2 point, float radius)
            {
                long key = Pack(Mathf.FloorToInt(point.x / CellMetres), Mathf.FloorToInt(point.y / CellMetres));
                if (!cells.TryGetValue(key, out List<Blocker> list)) cells[key] = list = new List<Blocker>();
                list.Add(new Blocker { Point = point, Radius = radius });
            }
            if (zone.Objects != null)
            {
                foreach (LocationObject entry in zone.Objects)
                {
                    if (entry?.Position == null) continue;
                    Vector3 world = RoaCoords.ToUnity(entry.Position.X, entry.Position.Z);
                    float fx = entry.Footprint != null ? entry.Footprint.X : 1f;
                    float fz = entry.Footprint != null ? entry.Footprint.Z : 1f;
                    Add(new Vector2(world.x, world.z), Mathf.Min(4.8f, Mathf.Max(fx, fz) * 0.5f + 0.25f));
                }
            }
            if (zone.Transitions != null)
            {
                foreach (LocationTransition row in zone.Transitions)
                {
                    if (row == null) continue;
                    Vector3 world = RoaCoords.TileToWorld(row.Tx, row.Tz, w, d);
                    Add(new Vector2(world.x, world.z), Mathf.Min(4.8f, Mathf.Max(2.5f, row.Radius + 1.5f)));
                }
            }
            if (zone.Spawn != null)
            {
                Vector3 hub = RoaCoords.TileToWorld(zone.Spawn.Tx, zone.Spawn.Tz, w, d);
                Add(new Vector2(hub.x, hub.z), 4.5f);
            }
            // Якоря событий: здесь встают порталы к точкам мира — куст не должен
            // закрывать их кольцо.
            if (zone.Zone?["eventAnchors"] is JArray anchors)
            {
                foreach (JToken anchor in anchors)
                {
                    if (anchor?["tx"] == null || anchor["tz"] == null) continue;
                    Vector3 world = RoaCoords.TileToWorld(anchor["tx"].ToObject<int>(), anchor["tz"].ToObject<int>(), w, d);
                    Add(new Vector2(world.x, world.z), 4.5f);
                }
            }
            return cells;
        }

        private static bool Blocked(Dictionary<long, List<Blocker>> cells, Vector2 point, float radius = 0, float maxPeerRadius = 5f)
        {
            int cx = Mathf.FloorToInt(point.x / CellMetres), cz = Mathf.FloorToInt(point.y / CellMetres);
            int reach = Mathf.CeilToInt((radius + maxPeerRadius) / CellMetres);
            for (int dz = -reach; dz <= reach; dz++)
            {
                for (int dx = -reach; dx <= reach; dx++)
                {
                    if (!cells.TryGetValue(Pack(cx + dx, cz + dz), out List<Blocker> list)) continue;
                    foreach (Blocker row in list)
                        if ((row.Point - point).sqrMagnitude < (row.Radius + radius) * (row.Radius + radius)) return true;
                }
            }
            return false;
        }

        // Тропы зоны — рёбра графа nav: покров их не закрывает, тропа читается на земле.
        private static void CollectTrails(LocationDefinition zone, List<Vector2> nodes, List<KeyValuePair<Vector2, Vector2>> trails)
        {
            if (!(zone.Zone?["nav"] is JObject nav)) return;
            int w = zone.TileWidth, d = zone.TileDepth;
            var byId = new Dictionary<string, Vector2>(StringComparer.Ordinal);
            if (nav["nodes"] is JArray list)
            {
                foreach (JToken node in list)
                {
                    string id = (string)node["id"];
                    if (string.IsNullOrEmpty(id)) continue;
                    Vector3 world = RoaCoords.TileToWorld((int)(node["tx"] ?? 0), (int)(node["tz"] ?? 0), w, d);
                    var point = new Vector2(world.x, world.z);
                    byId[id] = point;
                    nodes.Add(point);
                }
            }
            if (nav["links"] is JArray links)
            {
                foreach (JToken link in links)
                {
                    if (!(link is JArray pair) || pair.Count < 2) continue;
                    if (byId.TryGetValue((string)pair[0] ?? string.Empty, out Vector2 a)
                        && byId.TryGetValue((string)pair[1] ?? string.Empty, out Vector2 b))
                        trails.Add(new KeyValuePair<Vector2, Vector2>(a, b));
                }
            }
        }

        private static bool NearTrail(Vector2 point, List<Vector2> nodes, List<KeyValuePair<Vector2, Vector2>> trails)
        {
            foreach (Vector2 node in nodes)
                if ((node - point).sqrMagnitude < NodeClearMetres * NodeClearMetres) return true;
            foreach (KeyValuePair<Vector2, Vector2> trail in trails)
            {
                Vector2 ab = trail.Value - trail.Key;
                float t = ab.sqrMagnitude > 0.0001f ? Mathf.Clamp01(Vector2.Dot(point - trail.Key, ab) / ab.sqrMagnitude) : 0f;
                if ((trail.Key + ab * t - point).sqrMagnitude < TrailClearMetres * TrailClearMetres) return true;
            }
            return false;
        }

        private static long Pack(int x, int z)
        {
            return ((long)x << 32) ^ (uint)z;
        }

        private static float Next(ref uint state)
        {
            state ^= state << 13;
            state ^= state >> 17;
            state ^= state << 5;
            return (state & 0xFFFFFF) / 16777216f;
        }
    }
}
