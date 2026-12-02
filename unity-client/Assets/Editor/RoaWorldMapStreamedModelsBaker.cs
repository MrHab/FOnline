using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Extract decorative meshes into 3D tiles distributed independently of the base scene.</summary>
    public static class RoaWorldMapStreamedModelsBaker
    {
        public const string TileDirectory = "Assets/Scenes/Kromka/WorldMapTiles";
        public const string ModelRootName = "EnvironmentModels_ModelPass_EDITABLE";
        public const string CombinedName = "WorldMapStaticCombines_BAKED";
        public const float TileWidth = 8f;

        [MenuItem("Realm of Ashes/World Map/Extract and bundle streamed models")]
        public static void ExtractAndBundle()
        {
            if (!Application.isBatchMode && !EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
            SceneSetup[] setup = EditorSceneManager.GetSceneManagerSetup();
            try
            {
                Scene scene = EditorSceneManager.OpenScene(RoaWorldMapSceneSplitBaker.BasePath, OpenSceneMode.Single);
                Transform root = scene.GetRootGameObjects()
                    .SelectMany(top => top.GetComponentsInChildren<Transform>(true))
                    .FirstOrDefault(node => node.name == ModelRootName);
                if (root == null) throw new InvalidOperationException("Global map model root is missing.");
                Extract(root);
                EditorSceneManager.MarkSceneDirty(scene);
                EditorSceneManager.SaveScene(scene);
                AssetDatabase.SaveAssets();
                BuildWebBundles();
            }
            finally { if (setup.Length > 0) EditorSceneManager.RestoreSceneManagerSetup(setup); }
        }

        public static void Extract(Transform models)
        {
            Transform combined = models.Find(CombinedName);
            if (combined == null)
            {
                if (TilePrefabPaths().Length == 0)
                    throw new InvalidOperationException("Streamed map model tiles are missing.");
                return;
            }
            if (!AssetDatabase.IsValidFolder(TileDirectory))
                AssetDatabase.CreateFolder("Assets/Scenes/Kromka", "WorldMapTiles");

            var groups = new SortedDictionary<string, List<Transform>>(StringComparer.Ordinal);
            foreach (Transform child in combined)
            {
                Renderer renderer = child.GetComponentInChildren<Renderer>(true);
                if (renderer == null) continue;
                Vector3 centre = models.InverseTransformPoint(renderer.bounds.center);
                int x = Mathf.Clamp(Mathf.FloorToInt((centre.x + 19f) / TileWidth), 0, 4);
                int z = Mathf.Clamp(Mathf.FloorToInt((15f - centre.z) / TileWidth), 0, 3);
                string key = x + "_" + z;
                if (!groups.TryGetValue(key, out List<Transform> list))
                    groups[key] = list = new List<Transform>();
                list.Add(child);
            }
            if (groups.Count == 0) throw new InvalidOperationException("No decorative map meshes to stream.");
            foreach (string stale in TilePrefabPaths()) AssetDatabase.DeleteAsset(stale);
            foreach (var group in groups)
            {
                var tile = new GameObject("WorldMapTile_" + group.Key);
                try
                {
                    foreach (Transform child in group.Value)
                        UnityEngine.Object.Instantiate(child.gameObject, tile.transform, false);
                    string path = TileDirectory + "/MapTile_" + group.Key + ".prefab";
                    if (PrefabUtility.SaveAsPrefabAsset(tile, path, out bool saved) == null || !saved)
                        throw new InvalidOperationException("Could not save " + path);
                }
                finally { UnityEngine.Object.DestroyImmediate(tile); }
            }
            UnityEngine.Object.DestroyImmediate(combined.gameObject);
            EditorUtility.SetDirty(models.gameObject);
            Debug.Log("[ROA MAP STREAM] Extracted " + groups.Count + " decorative 3D tiles.");
        }

        public static string[] TilePrefabPaths()
        {
            if (!AssetDatabase.IsValidFolder(TileDirectory)) return Array.Empty<string>();
            return AssetDatabase.FindAssets("t:Prefab", new[] { TileDirectory })
                .Select(AssetDatabase.GUIDToAssetPath)
                .Where(path => Path.GetFileName(path).StartsWith("MapTile_", StringComparison.Ordinal))
                .OrderBy(path => path, StringComparer.Ordinal).ToArray();
        }

        public static string BuildWebBundles() => PrepareWebBundles().Publish();

        internal sealed class TilePublication
        {
            readonly string directory, indexJson;
            readonly (string Source, string Name, string Digest)[] tiles;

            internal TilePublication(string directory, string indexJson, (string, string, string)[] tiles)
            {
                this.directory = directory;
                this.indexJson = indexJson;
                this.tiles = tiles;
            }

            internal static string Digest(string file)
            {
                using var input = File.OpenRead(file);
                using var sha = SHA256.Create();
                return BitConverter.ToString(sha.ComputeHash(input));
            }

            internal string Publish()
            {
                Directory.CreateDirectory(directory);
                foreach (var tile in tiles)
                {
                    string destination = Path.Combine(directory, tile.Name);
                    if (File.Exists(destination))
                    {
                        if (Digest(destination) != tile.Digest)
                            throw new IOException("Different bytes already published for map tile " + tile.Name);
                        continue;
                    }
                    string temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
                    try
                    {
                        File.Copy(tile.Source, temporary);
                        if (Digest(temporary) != tile.Digest)
                            throw new IOException("Map tile changed during the player build: " + tile.Name);
                        File.Move(temporary, destination);
                    }
                    finally { if (File.Exists(temporary)) File.Delete(temporary); }
                }
                // Readers switch to the new set only after every referenced file is complete.
                string manifest = Path.Combine(directory, "manifest.json");
                string pending = manifest + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    File.WriteAllText(pending, indexJson);
                    if (File.Exists(manifest)) File.Replace(pending, manifest, null);
                    else File.Move(pending, manifest);
                }
                finally { if (File.Exists(pending)) File.Delete(pending); }
                Debug.Log("[ROA MAP STREAM] Published " + tiles.Length + " WebGL 3D bundles.");
                return directory;
            }
        }

        internal static TilePublication PrepareWebBundles()
        {
            string[] paths = TilePrefabPaths();
            if (paths.Length == 0)
                throw new InvalidOperationException("Bake the streamed map tiles before building WebGL.");
            string project = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
            string temporary = Path.Combine(project, "Library", "WorldMapWebBundles");
            string published = Path.GetFullPath(Path.Combine(project, "..", "public", "assets", "world-map"));
            Directory.CreateDirectory(temporary);
            AssetBundleBuild[] builds = paths.Select(path => new AssetBundleBuild {
                assetBundleName = "map-" + Path.GetFileNameWithoutExtension(path).Substring(8).Replace('_', '-'),
                assetNames = new[] { path }
            }).ToArray();
            AssetBundleManifest manifest = BuildPipeline.BuildAssetBundles(temporary, builds,
                BuildAssetBundleOptions.ChunkBasedCompression, BuildTarget.WebGL);
            if (manifest == null) throw new InvalidOperationException("WebGL map tile bundle build failed.");
            var index = new TileIndex { tiles = new TileEntry[paths.Length] };
            var tiles = new (string, string, string)[paths.Length];
            for (int i = 0; i < paths.Length; i++)
            {
                string[] coordinates = Path.GetFileNameWithoutExtension(paths[i]).Substring(8).Split('_');
                string hash = manifest.GetAssetBundleHash(builds[i].assetBundleName)
                    .ToString().ToLowerInvariant();
                string file = builds[i].assetBundleName + "-" + hash + ".bundle";
                string source = Path.Combine(temporary, builds[i].assetBundleName);
                tiles[i] = (source, file, TilePublication.Digest(source));
                index.tiles[i] = new TileEntry { x = int.Parse(coordinates[0]),
                    z = int.Parse(coordinates[1]), bundle = file };
            }
            return new TilePublication(published, JsonUtility.ToJson(index), tiles);
        }

        [Serializable] private sealed class TileIndex { public TileEntry[] tiles; }
        [Serializable] private sealed class TileEntry { public int x; public int z; public string bundle; }
    }
}
