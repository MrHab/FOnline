using System;
using System.Linq;
using RealmOfAshes.Game;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace RealmOfAshes.EditorTools
{
    /// <summary>
    /// Keeps selection geometry, roads and sector height data in the first map
    /// scene. Decorative models are delivered as a cached bundle; atmosphere
    /// arrives after the first map frame.
    /// Re-run after rebaking the authored global map.
    /// </summary>
    public static class RoaWorldMapSceneSplitBaker
    {
        public const string BasePath = "Assets/Scenes/Kromka/KromkaGlobalMap.unity";
        public const string DetailPath = "Assets/Scenes/Kromka/KromkaGlobalMapDetails.unity";
        private const int MapLayer = RoaWorldMap3D.MapLayer;

        [MenuItem("Realm of Ashes/World Map/Open Base and Deferred Effects")]
        public static void OpenFullAuthoringMap()
        {
            if (!Application.isBatchMode && !EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
            Scene baseScene = EditorSceneManager.OpenScene(BasePath, OpenSceneMode.Single);
            var authored = baseScene.GetRootGameObjects()
                .SelectMany(root => root.GetComponentsInChildren<RoaUnityGlobalMapScene>(true)).Single();
            bool exterior = authored.GetComponentInChildren<RoaWorldExteriorSurface>(true) != null;
            bool hasDetail = AssetDatabase.LoadAssetAtPath<SceneAsset>(DetailPath) != null;
            if (!hasDetail && !exterior)
                throw new InvalidOperationException("Deferred world map detail scene is missing: " + DetailPath);
            Scene detailScene = hasDetail
                ? EditorSceneManager.OpenScene(DetailPath, OpenSceneMode.Additive) : default;
            SceneManager.SetActiveScene(baseScene);
            if (exterior)
            {
                RetireLegacyExteriorPresentation(baseScene, authored);
                if (hasDetail) RetireLegacyExteriorPresentation(detailScene, authored);
                return; // Old MapTile prefabs must never become exterior previews.
            }
            Transform models = baseScene.GetRootGameObjects()
                .SelectMany(top => top.GetComponentsInChildren<Transform>(true))
                .FirstOrDefault(node => node.name == RoaWorldMapStreamedModelsBaker.ModelRootName);
            if (models == null) throw new InvalidOperationException("Global map model root is missing.");
            foreach (string path in RoaWorldMapStreamedModelsBaker.TilePrefabPaths())
            {
                GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                if (prefab == null) continue;
                GameObject preview = UnityEngine.Object.Instantiate(prefab, models, false);
                preview.name = "EditorPreview_" + prefab.name;
                preview.hideFlags = HideFlags.DontSaveInEditor;
            }
        }

        [MenuItem("Realm of Ashes/World Map/Split Deferred Effects and Bake Isolation")]
        public static void Bake()
        {
            if (!Application.isBatchMode && !EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
            BakeSavedScenes();
        }

        /// <summary>Refresh the split and isolation after rebuilding global map sectors.</summary>
        public static void BakeSavedScenes()
        {
            Scene baseScene = EditorSceneManager.OpenScene(BasePath, OpenSceneMode.Single);
            bool existingDetail = AssetDatabase.LoadAssetAtPath<SceneAsset>(DetailPath) != null;
            Scene detailScene = existingDetail
                ? EditorSceneManager.OpenScene(DetailPath, OpenSceneMode.Additive)
                : EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive);

            RoaUnityGlobalMapScene authored = baseScene.GetRootGameObjects()
                .SelectMany(root => root.GetComponentsInChildren<RoaUnityGlobalMapScene>(true))
                .Single();
            int moved = 0;
            if (authored.GetComponentInChildren<RoaWorldExteriorSurface>(true) != null)
            {
                // Prepared sectors and the separate exterior already own their
                // renderers. The old model source and tiles cannot be replayed.
                RetireLegacyExteriorPresentation(baseScene, authored);
                RetireLegacyExteriorPresentation(detailScene, authored);
            }
            else
            {
            Transform lore = FindChild(authored.transform, "LORE_TERRAIN_LANGUAGE_EDITABLE");
            if (lore == null) throw new InvalidOperationException("Missing authored lore terrain root");
            moved += MoveModelRootToBase(lore, baseScene, detailScene,
                "EnvironmentModels_ModelPass_EDITABLE");
            moved += MoveVisualRoot(lore, detailScene, "Effects_EffectPass_EDITABLE");
            Transform models = FindChild(lore, "EnvironmentModels_ModelPass_EDITABLE");
            if (models == null) throw new InvalidOperationException("Missing authored environment models");
            RoaWorldMapStaticModelBaker.Bake(models);
            RoaWorldMapStreamedModelsBaker.Extract(models);
            if (detailScene.GetRootGameObjects().Length == 0)
                throw new InvalidOperationException("Deferred map detail scene would be empty");
            }

            int clearedHeightGrids = 0;
            foreach (RoaWorldMapSectorAppearance appearance in authored.GetComponentsInChildren<RoaWorldMapSectorAppearance>(true))
            {
                // TryHeight uses the authored ground mesh first. The old 65x65 float
                // fallback is redundant when both desktop and mobile meshes exist.
                if (appearance.DesktopGround == null || appearance.MobileGround == null
                    || !AssetDatabase.Contains(appearance.DesktopGround)
                    || !AssetDatabase.Contains(appearance.MobileGround)) continue;
                if (appearance.HeightSide == 0 && (appearance.Heights == null || appearance.Heights.Length == 0)) continue;
                appearance.HeightSide = 0;
                appearance.Heights = Array.Empty<float>();
                EditorUtility.SetDirty(appearance);
                clearedHeightGrids++;
            }
            BakeIsolation(baseScene);
            BakeIsolation(detailScene);
            authored.SetRuntimeIsolationBaked(true);
            authored.SetSectorAppearances(authored.GetComponentsInChildren<RoaWorldMapSectorAppearance>(true));
            EditorUtility.SetDirty(authored);
            EditorSceneManager.MarkSceneDirty(baseScene);
            EditorSceneManager.MarkSceneDirty(detailScene);
            if (!EditorSceneManager.SaveScene(baseScene, BasePath))
                throw new InvalidOperationException("Could not save global map base scene");
            if (!EditorSceneManager.SaveScene(detailScene, DetailPath))
                throw new InvalidOperationException("Could not save global map detail scene");
            RegisterDetailScene();
            AssetDatabase.SaveAssets();
            Debug.Log("[ROA] Global map scene split saved: moved " + moved
                      + " roots, cleared " + clearedHeightGrids
                      + " redundant height grids; base and detail isolation baked.");
        }

        private static void RetireLegacyExteriorPresentation(Scene scene, RoaUnityGlobalMapScene authored)
        {
            var cells = authored.GetComponentsInChildren<RoaWorldMapSectorAppearance>(true)
                .Select(a => Rect.MinMaxRect((a.MapMin.x - 190f) * .1f,
                    (150f - a.MapMax.y) * .1f, (a.MapMax.x - 190f) * .1f,
                    (150f - a.MapMin.y) * .1f)).ToArray();
            if (cells.Length == 0)
                throw new InvalidOperationException("Prepared cells are required before retiring legacy exterior presentation");
            // Limit cleanup to the superseded global presentation roots. Modern
            // runtime objects and effects belonging to prepared cells survive.
            foreach (Transform node in scene.GetRootGameObjects()
                .SelectMany(root => root.GetComponentsInChildren<Transform>(true)))
            {
                if (node.GetComponentInParent<RoaWorldExteriorSurface>() != null
                    || node.GetComponentInParent<RoaWorldMapSectorAppearance>() != null) continue;
                if (node.name == RoaWorldMapStreamedModelsBaker.ModelRootName)
                {
                    node.gameObject.SetActive(false);
                    EditorUtility.SetDirty(node.gameObject);
                    PrefabUtility.RecordPrefabInstancePropertyModifications(node.gameObject);
                    continue;
                }
                if (node.name != "Effects_EffectPass_EDITABLE") continue;
                foreach (var renderer in node.GetComponentsInChildren<MeshRenderer>(true))
                {
                    Bounds bounds = renderer.bounds;
                    float minX = float.PositiveInfinity, minZ = float.PositiveInfinity;
                    float maxX = float.NegativeInfinity, maxZ = float.NegativeInfinity;
                    for (int corner = 0; corner < 8; corner++)
                    {
                        Vector3 point = authored.transform.InverseTransformPoint(bounds.center +
                            Vector3.Scale(bounds.extents, new Vector3((corner & 1) == 0 ? -1 : 1,
                                (corner & 2) == 0 ? -1 : 1, (corner & 4) == 0 ? -1 : 1)));
                        minX = Mathf.Min(minX, point.x); maxX = Mathf.Max(maxX, point.x);
                        minZ = Mathf.Min(minZ, point.z); maxZ = Mathf.Max(maxZ, point.z);
                    }
                    // Preserve any effect intersecting a cell; a centre-only
                    // test could remove a fog bank covering a real location.
                    if (cells.Any(cell => minX <= cell.xMax && maxX >= cell.xMin
                        && minZ <= cell.yMax && maxZ >= cell.yMin)) continue;
                    renderer.enabled = false;
                    EditorUtility.SetDirty(renderer);
                    PrefabUtility.RecordPrefabInstancePropertyModifications(renderer);
                }
            }
        }

        private static int MoveModelRootToBase(Transform lore, Scene baseScene,
                                               Scene detailScene, string name)
        {
            Transform baseRoot = FindChild(lore, name);
            GameObject[] deferredRoots = detailScene.GetRootGameObjects()
                .Where(root => root.name == name).ToArray();
            if (baseRoot != null)
            {
                // A world rebuild may have authored a fresh model root. Keep that
                // version and discard the old deferred copy before saving.
                foreach (GameObject old in deferredRoots) UnityEngine.Object.DestroyImmediate(old);
                return deferredRoots.Length;
            }
            if (deferredRoots.Length != 1)
                throw new InvalidOperationException("Expected one authored model root " + name
                    + ", found " + deferredRoots.Length);
            Transform visual = deferredRoots[0].transform;
            SceneManager.MoveGameObjectToScene(visual.gameObject, baseScene);
            visual.SetParent(lore, true);
            return 1;
        }

        private static int MoveVisualRoot(Transform lore, Scene detailScene, string name)
        {
            Transform visual = FindChild(lore, name);
            if (visual == null)
            {
                if (!detailScene.GetRootGameObjects().Any(root => root.name == name))
                    throw new InvalidOperationException("Missing deferred detail root " + name);
                return 0;
            }
            foreach (GameObject old in detailScene.GetRootGameObjects().Where(root => root.name == name))
                UnityEngine.Object.DestroyImmediate(old);
            visual.SetParent(null, true);
            SceneManager.MoveGameObjectToScene(visual.gameObject, detailScene);
            return 1;
        }

        private static Transform FindChild(Transform root, string name)
        {
            foreach (Transform child in root.GetComponentsInChildren<Transform>(true))
                if (child.name == name) return child;
            return null;
        }

        internal static void BakeIsolation(Scene scene)
        {
            foreach (GameObject root in scene.GetRootGameObjects())
            {
                foreach (Transform node in root.GetComponentsInChildren<Transform>(true))
                    if (node.gameObject.layer != MapLayer) { node.gameObject.layer = MapLayer; RecordIsolation(node.gameObject); }
                foreach (Collider collider in root.GetComponentsInChildren<Collider>(true))
                    if (collider.enabled) { collider.enabled = false; RecordIsolation(collider); }
                foreach (Camera camera in root.GetComponentsInChildren<Camera>(true))
                    if (camera.enabled) { camera.enabled = false; RecordIsolation(camera); }
                foreach (AudioListener listener in root.GetComponentsInChildren<AudioListener>(true))
                    if (listener.enabled) { listener.enabled = false; RecordIsolation(listener); }
                foreach (Light light in root.GetComponentsInChildren<Light>(true))
                    if (light.cullingMask != (1 << MapLayer)) { light.cullingMask = 1 << MapLayer; RecordIsolation(light); }
            }
        }

        static void RecordIsolation(UnityEngine.Object instance)
        {
            // These are OVERVIEW scene instances. A plain assignment does not
            // reliably survive saving a nested Synty prefab instance. Never
            // modify the source prefab shared with playable local locations.
            if (EditorUtility.IsPersistent(instance)) throw new InvalidOperationException("Isolation must not mutate source assets");
            EditorUtility.SetDirty(instance);
            if (PrefabUtility.IsPartOfPrefabInstance(instance)) PrefabUtility.RecordPrefabInstancePropertyModifications(instance);
        }

        private static void RegisterDetailScene()
        {
            EditorBuildSettingsScene[] scenes = EditorBuildSettings.scenes;
            if (scenes.Any(scene => scene.path == DetailPath && scene.enabled)) return;
            var list = scenes.Where(scene => scene.path != DetailPath).ToList();
            int baseIndex = list.FindIndex(scene => scene.path == BasePath);
            list.Insert(Math.Max(0, baseIndex + 1), new EditorBuildSettingsScene(DetailPath, true));
            EditorBuildSettings.scenes = list.ToArray();
        }
    }
}
