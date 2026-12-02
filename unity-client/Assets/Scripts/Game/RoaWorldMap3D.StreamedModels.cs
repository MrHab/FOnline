using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;
using UnityEngine.Networking;

namespace RealmOfAshes.Game
{
    public sealed partial class RoaWorldMap3D
    {
        private const string ModelTilePrefix = "MapTile_";
        private readonly Dictionary<string, GameObject> _loadedModelTiles =
            new Dictionary<string, GameObject>(StringComparer.Ordinal);
        private readonly HashSet<string> _failedModelTiles = new HashSet<string>(StringComparer.Ordinal);
        private ModelTile[] _modelTiles;
        private Transform _modelTileParent;
        private bool _modelTileLoopStarted;
        private int _evictedModelTiles;

        public int LoadedModelTileCount => _loadedModelTiles.Count;

        [Serializable] private sealed class ModelTileIndex { public ModelTile[] tiles; }
        [Serializable] private sealed class ModelTile
        {
            public int x;
            public int z;
            public string bundle;
            public string editorPath;
            public string Key => x + "_" + z;
        }

        // The current complete local-sector bake owns its architecture. Legacy
        // decorative tiles contain an older, separately scaled model pass.
        private bool UseBakedSectorArchitecture()
        {
            if (_root == null) return false;
            var authored = _root.GetComponent<RealmOfAshes.World.RoaUnityGlobalMapScene>();
            var appearances = authored != null ? authored.SectorAppearances : null;
            if (appearances == null || appearances.Length != 197) return false;
            var cells = new HashSet<Vector2>();
            foreach (var appearance in appearances)
            {
                if (appearance == null
                    || (_mobile ? appearance.MobileDetail == null || appearance.MobileGround == null && appearance.PackedMetadata == null
                        : appearance.DesktopDetail == null || appearance.DesktopGround == null)
                    || appearance.MapMax != appearance.MapMin + Vector2.one * 20f
                    || !cells.Add(appearance.MapMin)) return false;
                if (_mobile && appearance.PackedMetadata != null)
                    appearance.PackedMetadata.Resolve(appearance, true, out _, out _);
            }
            if (_modelTileParent != null) _modelTileParent.gameObject.SetActive(false);
            return true;
        }

        private void StartStreamedModels()
        {
            if (_modelTileLoopStarted || _root == null) return;
            _modelTileParent = _root.GetComponentsInChildren<Transform>(true)
                .FirstOrDefault(node => node.name == "EnvironmentModels_ModelPass_EDITABLE");
            if (UseBakedSectorArchitecture()) return;
            if (_modelTileParent == null || _modelTileParent.Find("WorldMapStaticCombines_BAKED") != null)
                return; // An older authored scene still contains its local decorative models.
            _modelTileLoopStarted = true;
            StartCoroutine(StreamModelTiles());
        }

        private IEnumerator StreamModelTiles()
        {
#if UNITY_EDITOR
            string[] paths = UnityEditor.AssetDatabase.FindAssets("t:Prefab",
                    new[] { "Assets/Scenes/Kromka/WorldMapTiles" })
                .Select(UnityEditor.AssetDatabase.GUIDToAssetPath)
                .Where(path => Path.GetFileName(path).StartsWith(ModelTilePrefix,
                    StringComparison.Ordinal)).OrderBy(path => path, StringComparer.Ordinal).ToArray();
            var list = new List<ModelTile>();
            foreach (string path in paths)
            {
                string[] parts = Path.GetFileNameWithoutExtension(path).Substring(8).Split('_');
                if (parts.Length == 2 && int.TryParse(parts[0], out int x)
                    && int.TryParse(parts[1], out int z))
                    list.Add(new ModelTile { x = x, z = z, editorPath = path });
            }
            _modelTiles = list.ToArray();
#else
            string origin = RoaGameBootstrap.Active != null
                ? RoaGameBootstrap.Active.BaseUrl.TrimEnd('/') : string.Empty;
            using (UnityWebRequest request = UnityWebRequest.Get(
                origin + "/assets/world-map/manifest.json"))
            {
                request.timeout = 15;
                yield return request.SendWebRequest();
                if (request.result != UnityWebRequest.Result.Success)
                {
                    Debug.LogWarning("[ROA MAP STREAM] Tile index unavailable: " + request.error);
                    yield break;
                }
                ModelTileIndex index = JsonUtility.FromJson<ModelTileIndex>(request.downloadHandler.text);
                _modelTiles = index?.tiles ?? Array.Empty<ModelTile>();
            }
#endif
            if (_modelTiles == null || _modelTiles.Length == 0)
            {
                Debug.LogWarning("[ROA MAP STREAM] No decorative model tiles were published.");
                yield break;
            }
            while (_root != null)
            {
                if (!IsOpen) { yield return new WaitForSecondsRealtime(0.5f); continue; }
                foreach (ModelTile tile in _modelTiles)
                {
                    bool loaded = _loadedModelTiles.ContainsKey(tile.Key);
                    bool wanted = TileNearCamera(tile, loaded);
                    if (wanted && !loaded && !_failedModelTiles.Contains(tile.Key))
                    {
                        yield return LoadModelTile(tile);
                        yield return null; // Never instantiate more than one tile in a frame.
                    }
                    else if (!wanted && loaded)
                    {
                        Destroy(_loadedModelTiles[tile.Key]);
                        _loadedModelTiles.Remove(tile.Key);
                        _evictedModelTiles++;
                    }
                }
                if (_evictedModelTiles >= 5)
                {
                    _evictedModelTiles = 0;
                    yield return Resources.UnloadUnusedAssets();
                }
                yield return new WaitForSecondsRealtime(0.35f);
            }
        }

        private bool TileNearCamera(ModelTile tile, bool alreadyLoaded)
        {
            if (_distance > (alreadyLoaded ? 23f : 19f)) return false;
            float radius = Mathf.Clamp(_distance * 0.55f, 4f, 11f)
                + (alreadyLoaded ? 3f : 0f);
            float centreX = -19f + (tile.x + 0.5f) * 8f;
            float centreZ = 15f - (tile.z + 0.5f) * 8f;
            float dx = Mathf.Max(0f, Mathf.Abs(_anchor.x - centreX) - 4f);
            float dz = Mathf.Max(0f, Mathf.Abs(_anchor.z - centreZ) - 4f);
            return dx * dx + dz * dz <= radius * radius;
        }

        private IEnumerator LoadModelTile(ModelTile tile)
        {
            GameObject prefab = null;
#if UNITY_EDITOR
            prefab = UnityEditor.AssetDatabase.LoadAssetAtPath<GameObject>(tile.editorPath);
            if (prefab != null) AddModelTile(tile, prefab);
            else _failedModelTiles.Add(tile.Key);
            yield break;
#else
            if (string.IsNullOrEmpty(tile.bundle)
                || !System.Text.RegularExpressions.Regex.IsMatch(tile.bundle,
                    @"^map-[0-9]+-[0-9]+-[a-f0-9]{32}\.bundle$"))
            {
                _failedModelTiles.Add(tile.Key);
                yield break;
            }
            string origin = RoaGameBootstrap.Active != null
                ? RoaGameBootstrap.Active.BaseUrl.TrimEnd('/') : string.Empty;
            using (UnityWebRequest request = UnityWebRequestAssetBundle.GetAssetBundle(
                origin + "/assets/world-map/" + tile.bundle))
            {
                request.timeout = 30;
                yield return request.SendWebRequest();
                if (request.result != UnityWebRequest.Result.Success)
                {
                    Debug.LogWarning("[ROA MAP STREAM] Tile " + tile.Key + ": " + request.error);
                    _failedModelTiles.Add(tile.Key);
                    yield break;
                }
                AssetBundle bundle = DownloadHandlerAssetBundle.GetContent(request);
                if (bundle != null)
                {
                    GameObject[] assets = bundle.LoadAllAssets<GameObject>();
                    if (assets.Length > 0) prefab = assets[0];
                    if (prefab != null) AddModelTile(tile, prefab);
                    bundle.Unload(false);
                }
            }
            yield break;
#endif
        }

        private void AddModelTile(ModelTile tile, GameObject prefab)
        {
            if (_modelTileParent == null || _loadedModelTiles.ContainsKey(tile.Key)) return;
            GameObject instance = Instantiate(prefab, _modelTileParent, false);
            instance.name = "WorldMapStreamedTile_" + tile.Key;
            foreach (Transform node in instance.GetComponentsInChildren<Transform>(true))
                node.gameObject.layer = MapLayer;
            foreach (Collider collider in instance.GetComponentsInChildren<Collider>(true))
                collider.enabled = false;
            _loadedModelTiles.Add(tile.Key, instance);
        }

        private void ReleaseStreamedModels()
        {
            foreach (GameObject instance in _loadedModelTiles.Values)
                if (instance != null)
                {
                    if (Application.isPlaying) Destroy(instance);
                    else DestroyImmediate(instance);
                }
            _loadedModelTiles.Clear();
        }

#if UNITY_EDITOR
        private void LoadEditorTilesForProbe()
        {
            _modelTileParent = _root.GetComponentsInChildren<Transform>(true)
                .FirstOrDefault(node => node.name == "EnvironmentModels_ModelPass_EDITABLE");
            if (UseBakedSectorArchitecture()) return;
            if (_modelTileParent == null || _modelTileParent.Find("WorldMapStaticCombines_BAKED") != null)
                return;
            foreach (string guid in UnityEditor.AssetDatabase.FindAssets("t:Prefab",
                new[] { "Assets/Scenes/Kromka/WorldMapTiles" }))
            {
                string path = UnityEditor.AssetDatabase.GUIDToAssetPath(guid);
                if (!Path.GetFileName(path).StartsWith(ModelTilePrefix, StringComparison.Ordinal))
                    continue;
                GameObject prefab = UnityEditor.AssetDatabase.LoadAssetAtPath<GameObject>(path);
                if (prefab == null) continue;
                string[] parts = Path.GetFileNameWithoutExtension(path).Substring(8).Split('_');
                if (parts.Length != 2 || !int.TryParse(parts[0], out int x)
                    || !int.TryParse(parts[1], out int z)) continue;
                AddModelTile(new ModelTile { x = x, z = z }, prefab);
            }
        }
#endif
    }
}
