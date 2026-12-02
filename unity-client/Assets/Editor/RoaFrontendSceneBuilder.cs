using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using RealmOfAshes.Game;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Small, editable native PolygonApocalypse sets, isolated from gameplay.</summary>
    public static partial class RoaFrontendSceneBuilder
    {
        private const string Pack = "Assets/Synty/PolygonApocalypse/Prefabs/";
        private const float TruckX = 3.8f;
        private const float TruckZ = -14.5f;
        private const float TruckYaw = 20f;
        private const int Layer = RoaFrontendStage.PresentationLayer;
        private const int Mask = 1 << Layer;
        private static readonly Vector3 LoginOrigin = new Vector3(2000f, -2000f, 2000f);
        private static readonly Vector3 SelectionOrigin = new Vector3(2100f, -2000f, 2000f);

        [MenuItem("Realm of Ashes/Frontend/Build 3D account scenes")]
        public static void Build() => BuildScenes(true);

        [MenuItem("Realm of Ashes/Frontend/Build login scene")]
        public static void BuildLoginOnly() => BuildScenes(false);

        [MenuItem("Realm of Ashes/Frontend/Check login composition")]
        public static void CheckLoginComposition()
        {
            Scene scene = EditorSceneManager.OpenPreviewScene(RoaFrontendStage.LoginScenePath);
            var panel = new GameObject("Login projection probe", typeof(RectTransform));
            try
            {
                SceneManager.MoveGameObjectToScene(panel, scene);
                var stage = scene.GetRootGameObjects().Select(root => root.GetComponent<RoaFrontendStage>()).First(item => item != null);
                Camera camera = stage.StageCamera;
                Transform truck = stage.transform.Find("BlueHourCheckpoint/CaravanCargoTruck");
                Camera artwork = stage.ArtworkCamera;
                if (!stage.CinematicLogin || artwork == null || truck == null || stage.GetComponentsInChildren<MeshRenderer>().Length < 12
                    || stage.GetComponentInChildren<Canvas>() != null)
                    throw new InvalidOperationException("The login stage must be a native 3D set.");
                foreach (var viewport in new[] { (1920, 1080, 1f), (844, 390, 1f), (667, 375, 1f),
                    (1024, 768, 1f), (1688, 780, 2f), (390, 844, 1f), (780, 1688, 2f) })
                {
                    var target = new RenderTexture(viewport.Item1, viewport.Item2, 0);
                    try
                    {
                        float aspect = (float)viewport.Item1 / viewport.Item2;
                        camera.aspect = aspect;
                        RoaFrontendStage.SetArtworkViewport(artwork, aspect);
                        stage.Bind(target);
                        var form = (RectTransform)panel.transform;
                        stage.PlaceAccountPanel(form, viewport.Item3);
                        var corners = new Vector3[4];
                        form.GetWorldCorners(corners);
                        var low = camera.WorldToViewportPoint(corners[0]);
                        var high = camera.WorldToViewportPoint(corners[2]);
                        float cssWidth = (high.x - low.x) * viewport.Item1 / viewport.Item3;
                        if (low.x < 0f || low.y < 0f || high.x > 1f || high.y > 1f
                            || Mathf.Abs(cssWidth - form.rect.width) > .5f || (aspect >= 1.35f && low.x <= .40f))
                            throw new InvalidOperationException($"Login form projection at {viewport}: {low}–{high}, measured {cssWidth} CSS px, expected {form.rect.width}.");
                        Vector3 hero = VisualBounds(truck.gameObject).center;
                        Vector4 clip = artwork.projectionMatrix * artwork.worldToCameraMatrix * new Vector4(hero.x, hero.y, hero.z, 1f);
                        var picture = new Vector2(clip.x, clip.y) * (.5f / clip.w) + Vector2.one * .5f;
                        if (picture.x <= 0f || picture.x >= 1f || picture.y <= 0f || picture.y >= 1f
                            || (aspect >= 1.35f && picture.x >= low.x) || (aspect < 1f && picture.y <= high.y))
                            throw new InvalidOperationException($"Login truck projection at {viewport}: {picture}, form spans {low}–{high}.");
                    }
                    finally { stage.Bind(null, false); UnityEngine.Object.DestroyImmediate(target); }
                }
                Debug.Log("[FRONTEND] Login composition passed on desktop, phones, tablet, high density and portrait.");
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(panel);
                EditorSceneManager.ClosePreviewScene(scene);
            }
        }

        private static void BuildScenes(bool includeSelection)
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode)
                throw new InvalidOperationException("Stop Play Mode before building frontend scenes.");
            // Restoring a setup reopens its scenes. Refuse before touching anything
            // when that would discard an unsaved scene, including unrelated work.
            for (int i = 0; i < SceneManager.sceneCount; i++)
                if (SceneManager.GetSceneAt(i).isDirty)
                    throw new InvalidOperationException("Save open scenes before building frontend scenes; no scene was changed.");

            SceneSetup[] original = EditorSceneManager.GetSceneManagerSetup();
            bool restoreSetup = original.Any(s => s.isActive && s.isLoaded)
                && original.All(s => !string.IsNullOrEmpty(s.path));
            if (!restoreSetup && !Application.isBatchMode)
            {
                // Unity cannot reopen an untitled scene by path. Preserve any
                // user-authored objects before replacing the active scene.
                for (int i = 0; i < SceneManager.sceneCount; i++)
                    if (SceneManager.GetSceneAt(i).rootCount > 0)
                        throw new InvalidOperationException("Save the untitled scene before rebuilding the courtyard.");
            }
            try
            {
                EnsureAssetFolder(Path.GetDirectoryName(RoaFrontendStage.LoginScenePath).Replace('\\', '/'));
                BackupExistingScenes(includeSelection);
                BuildScene(RoaFrontendStage.LoginScenePath, false, LoginOrigin);
                if (includeSelection) BuildScene(RoaFrontendStage.SelectionScenePath, true, SelectionOrigin);
                var builds = EditorBuildSettings.scenes.ToList();
                AddBuildScene(builds, RoaFrontendStage.LoginScenePath);
                if (includeSelection) AddBuildScene(builds, RoaFrontendStage.SelectionScenePath);
                EditorBuildSettings.scenes = builds.ToArray();
                AssetDatabase.SaveAssets();
                Debug.Log(includeSelection ? "[FRONTEND] Built login and character selection." : "[FRONTEND] Built the cinematic login scene.");
            }
            finally
            {
                if (restoreSetup) EditorSceneManager.RestoreSceneManagerSetup(original);
            }
        }

        private static void BackupExistingScenes(bool includeSelection)
        {
            string stamp = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fffffff");
            var paths = includeSelection ? new[] { RoaFrontendStage.LoginScenePath, RoaFrontendStage.SelectionScenePath }
                : new[] { RoaFrontendStage.LoginScenePath };
            foreach (string path in paths)
            {
                string absolute = Path.GetFullPath(Path.Combine(Application.dataPath, "..", path));
                if (!File.Exists(absolute)) continue;
                string folder = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "Library", "FrontendSceneBackups", stamp));
                Directory.CreateDirectory(folder);
                File.Copy(absolute, Path.Combine(folder, Path.GetFileName(path)), false);
                if (File.Exists(absolute + ".meta"))
                    File.Copy(absolute + ".meta", Path.Combine(folder, Path.GetFileName(path) + ".meta"), false);
            }
        }

        private static void EnsureAssetFolder(string path)
        {
            if (AssetDatabase.IsValidFolder(path)) return;
            string parent = Path.GetDirectoryName(path).Replace('\\', '/');
            EnsureAssetFolder(parent);
            if (string.IsNullOrEmpty(AssetDatabase.CreateFolder(parent, Path.GetFileName(path))))
                throw new InvalidOperationException("Could not create frontend scene folder: " + path);
        }

        private static void AddBuildScene(List<EditorBuildSettingsScene> scenes, string path)
        {
            int index = scenes.FindIndex(row => row.path == path);
            if (index < 0) scenes.Add(new EditorBuildSettingsScene(path, true));
            else scenes[index] = new EditorBuildSettingsScene(path, true);
        }

        private static void BuildScene(string path, bool selection, Vector3 origin)
        {
            // A fresh batch editor has no saved scene to host an additive load.
            // Each generated scene is saved before the next one replaces it.
            Scene scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            var root = new GameObject(selection ? "CharacterSelection_CaravanCourtyard" : "Login_CaravanCheckpoint");
            SceneManager.MoveGameObjectToScene(root, scene);
            var stage = root.AddComponent<RoaFrontendStage>();
            stage.CharacterSelection = selection;
            int instances = 0;
            stage.StageCamera = CreateCamera(root.transform, selection);
            if (selection)
            {
                var set = new GameObject("NativeCourtyardSet");
                set.transform.SetParent(root.transform, false);
                BuildGround(set.transform);
                BuildDistance(set.transform);
                ComposeCourtyard(set.transform);
                stage.AccountPanelAnchor = BuildTerminal(root.transform);
                CreateLighting(root.transform, true);
                instances = set.GetComponentsInChildren<Transform>(true)
                    .Count(item => PrefabUtility.IsAnyPrefabInstanceRoot(item.gameObject));
            }
            else instances = BuildLoginStage(stage);

            var anchor = new GameObject("CharacterAnchor_NativeFloorContact");
            anchor.transform.SetParent(root.transform, false);
            anchor.transform.localPosition = new Vector3(-.10f, 0f, -.68f);
            // The body faces +Z. This yaw presents a three-quarter face to the
            // selection camera without an automatic turntable animation.
            anchor.transform.localRotation = Quaternion.Euler(0f, 12f, 0f);
            stage.CharacterAnchor = anchor.transform;
            SetLayer(root);
            if (stage.CinematicLogin) stage.StageCamera.transform.Find("CheckpointFrame").gameObject.layer = stage.AccountLayer;

            // Build at the origin so footing measurements retain precision,
            // then isolate the completed set from the world and creator.
            root.transform.position = origin;
            Validate(stage, instances);
            EditorSceneManager.MarkSceneDirty(scene);
            if (!EditorSceneManager.SaveScene(scene, path))
                throw new InvalidOperationException("Could not save frontend scene: " + path);
        }

        private const string ArtFolder = "Assets/Art/Kromka/Frontend";

        private static int BuildLoginStage(RoaFrontendStage stage)
        {
            var panel = new GameObject("LoginFormAnchor");
            panel.transform.SetParent(stage.StageCamera.transform, false);
            panel.transform.localPosition = Vector3.forward;
            stage.AccountPanelAnchor = panel.transform;
            var cameraHost = new GameObject("CheckpointArtworkCamera");
            cameraHost.transform.SetParent(stage.transform, false);
            cameraHost.transform.SetPositionAndRotation(stage.StageCamera.transform.position, stage.StageCamera.transform.rotation);
            var artwork = cameraHost.AddComponent<Camera>();
            artwork.CopyFrom(stage.StageCamera);
            artwork.aspect = RoaFrontendStage.ArtworkAspect;
            artwork.enabled = false;
            var frame = GameObject.CreatePrimitive(PrimitiveType.Quad);
            frame.name = "CheckpointFrame";
            frame.transform.SetParent(stage.StageCamera.transform, false);
            frame.transform.localPosition = Vector3.forward * 2f;
            UnityEngine.Object.DestroyImmediate(frame.GetComponent<Collider>());
            var renderer = frame.GetComponent<MeshRenderer>();
            renderer.sharedMaterial = CheckpointMaterial("Artwork frame", CheckpointShader("CheckpointFrame"));
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            stage.EnableLoginFraming(artwork, renderer);
            stage.StageCamera.cullingMask = 1 << stage.AccountLayer;
            var set = new GameObject("BlueHourCheckpoint");
            set.transform.SetParent(stage.transform, false);
            BuildCheckpoint(set.transform, artwork);
            return set.GetComponentsInChildren<Transform>(true)
                .Count(item => PrefabUtility.IsAnyPrefabInstanceRoot(item.gameObject));
        }

        private static void BuildGround(Transform parent)
        {
            // A continuous floor carries the markings through the checkpoint entrance.
            const string meshPath = ArtFolder + "/CourtyardGround.asset";
            EnsureAssetFolder(ArtFolder);
            Mesh mesh = AssetDatabase.LoadAssetAtPath<Mesh>(meshPath);
            if (mesh == null) { mesh = new Mesh { name = "Continuous caravan courtyard" }; AssetDatabase.CreateAsset(mesh, meshPath); }
            mesh.Clear();
            mesh.vertices = new[] { new Vector3(-24f, 0, -27f), new Vector3(-24f, 0, 21f), new Vector3(24f, 0, 21f), new Vector3(24f, 0, -27f) };
            mesh.triangles = new[] { 0, 1, 2, 0, 2, 3 };
            mesh.RecalculateNormals(); mesh.RecalculateBounds(); EditorUtility.SetDirty(mesh);
            mesh.uv = new[] { Vector2.zero, Vector2.up, Vector2.one, Vector2.right };
            var floor = new GameObject("ContinuousCourtyardFloor", typeof(MeshFilter), typeof(MeshRenderer));
            floor.transform.SetParent(parent, false);
            floor.GetComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = floor.GetComponent<MeshRenderer>();
            Material paving = TerminalMaterial("CourtyardPaving", Color.white, 0f);
            paving.SetTexture("_BaseMap", BuildPavingAtlas());
            paving.SetFloat("_Smoothness", .09f);
            renderer.sharedMaterial = paving;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
        }

        // Bake the approach lane, slab joints, worn paint and contact stains once.
        // World metres keep their width consistent all the way to the gate.
        private static Texture2D BuildPavingAtlas()
        {
            string path = ArtFolder + "/CourtyardPaving.png";
            const int size = 1024;
            var pixels = new Color32[size * size];
            Color earth = new Color(.39f, .35f, .30f);
            Color concrete = new Color(.54f, .53f, .49f);
            Color oldPaint = new Color(.76f, .63f, .39f);
            float truckYaw = TruckYaw * Mathf.Deg2Rad;
            Vector2 truckForward = new Vector2(Mathf.Sin(truckYaw), Mathf.Cos(truckYaw));
            Vector2 truckSide = new Vector2(truckForward.y, -truckForward.x);
            for (int row = 0; row < size; row++)
            {
                float z = -27f + (row + .5f) * 48f / size;
                for (int col = 0; col < size; col++)
                {
                    float x = -24f + (col + .5f) * 48f / size;
                    float dirt = Mathf.PerlinNoise(x * .36f + 12f, z * .24f + 20f);
                    float grit = Mathf.PerlinNoise(x * 7.3f + 30f, z * 6.7f + 42f);
                    float lane = 1f - Mathf.InverseLerp(3.9f, 4.45f, Mathf.Abs(x + .5f) + dirt * .28f);
                    Color baseColor = Color.Lerp(earth, concrete, lane);
                    float seamX = Mathf.Abs(Mathf.Repeat(x + .55f + dirt * .08f, 2.65f) - 1.325f);
                    float seamZ = Mathf.Abs(Mathf.Repeat(z + .65f + dirt * .10f, 3.3f) - 1.65f);
                    float joint = 1f - Mathf.InverseLerp(.012f, .064f, Mathf.Min(seamX, seamZ));
                    float wheelPath = 1f - Mathf.InverseLerp(.11f, .46f, Mathf.Abs(Mathf.Abs(x - .6f) - .88f));
                    float tone = .83f + dirt * .19f + grit * .08f - lane * (.18f * joint + .09f * wheelPath);
                    float edgeStripe = Mathf.Abs(Mathf.Abs(x + .5f) - 3.62f);
                    float stopLine = Mathf.Max(Mathf.Abs(z + 3.1f), Mathf.Max(0f, Mathf.Abs(x - .15f) - 2.8f));
                    float paint = 1f - Mathf.InverseLerp(.055f, .103f, Mathf.Min(edgeStripe, stopLine));
                    baseColor = Color.Lerp(baseColor, oldPaint, paint * Mathf.InverseLerp(.18f, .67f, grit) * .8f);
                    // Baked ambient contact remains visible on tiers with additional-light shadows disabled.
                    float footX = Mathf.Abs(Mathf.Abs(x + 2.2f) - .95f);
                    float footing = Mathf.Sqrt(footX * footX * 5f + (z + .08f) * (z + .08f) * 2.5f);
                    Vector2 offset = new Vector2(x - TruckX, z - TruckZ);
                    float underTruck = new Vector2(Vector2.Dot(offset, truckSide) / 1.8f,
                        Vector2.Dot(offset, truckForward) / 3.45f).magnitude;
                    tone *= 1f - .32f * (1f - Mathf.SmoothStep(0f, 1f, footing));
                    tone *= 1f - .34f * (1f - Mathf.SmoothStep(0f, 1f, underTruck));
                    pixels[row * size + col] = new Color(baseColor.r * tone, baseColor.g * tone, baseColor.b * tone, 1f);
                }
            }
            var bake = new Texture2D(size, size, TextureFormat.RGB24, false);
            try
            {
                bake.SetPixels32(pixels);
                bake.Apply(false);
                File.WriteAllBytes(Path.Combine(Application.dataPath, "..", path), bake.EncodeToPNG());
            }
            finally { UnityEngine.Object.DestroyImmediate(bake); }
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
            var importer = (TextureImporter)AssetImporter.GetAtPath(path);
            if (importer.wrapMode != TextureWrapMode.Clamp || importer.anisoLevel != 4)
            {
                importer.wrapMode = TextureWrapMode.Clamp;
                importer.anisoLevel = 4;
                importer.SaveAndReimport();
            }
            return AssetDatabase.LoadAssetAtPath<Texture2D>(path);
        }

        private static void BuildDistance(Transform parent)
        {
            // A single opaque strip mesh. Each row follows the same ridgeline on
            // both sides of a colour break so there are no transparent layers.
            const string meshPath = ArtFolder + "/CourtyardHorizon.asset";
            const string matPath = ArtFolder + "/CourtyardHorizon.mat";
            float[] farRidge = { 4f, 6f, 5.3f, 7f, 6.5f, 4.4f, 5.1f, 7.2f, 6.4f, 8.6f, 7.8f, 5.2f, 4.6f };
            float[] nearRidge = { 2.8f, 1.2f, 2.4f, 3.2f, 2.4f, .8f, 1.4f, 2.6f, 2f, 3.7f, 3f, 1.8f, 2.5f };
            var vertices = new List<Vector3>();
            var colors = new List<Color>();
            var indices = new List<int>();
            Color[] left = { new Color32(66, 77, 80, 255), new Color32(93, 104, 106, 255),
                new Color32(129, 132, 132, 255), new Color32(159, 151, 144, 255),
                new Color32(209, 183, 154, 255), new Color32(151, 163, 170, 255), new Color32(87, 111, 129, 255) };
            Color[] right = { new Color32(75, 81, 79, 255), new Color32(108, 112, 108, 255),
                new Color32(156, 148, 136, 255), new Color32(185, 161, 143, 255),
                new Color32(245, 202, 153, 255), new Color32(181, 181, 173, 255), new Color32(107, 135, 149, 255) };
            for (int i = 0; i < farRidge.Length; i++)
            {
                float t = i / (float)(farRidge.Length - 1);
                float[] heights = { -18f, nearRidge[i], nearRidge[i], farRidge[i], farRidge[i], 15f, 34f };
                for (int row = 0; row < heights.Length; row++)
                {
                    vertices.Add(new Vector3(Mathf.Lerp(-66f, 66f, t), heights[row], -65f));
                    colors.Add(Color.Lerp(left[row], right[row], t));
                    if (i == 0 || row == 0 || row == 2 || row == 4) continue;
                    int b = vertices.Count - 1;
                    indices.AddRange(new[] { b - 8, b - 1, b, b - 8, b, b - 7 });
                }
            }
            Mesh mesh = AssetDatabase.LoadAssetAtPath<Mesh>(meshPath);
            if (mesh == null) { mesh = new Mesh { name = "Caravan pass at first light" }; AssetDatabase.CreateAsset(mesh, meshPath); }
            mesh.Clear();
            mesh.SetVertices(vertices);
            mesh.SetColors(colors);
            mesh.SetTriangles(indices, 0);
            mesh.RecalculateBounds();
            EditorUtility.SetDirty(mesh);
            Material mat = AssetDatabase.LoadAssetAtPath<Material>(matPath);
            if (mat == null)
            {
                Shader shader = AssetDatabase.LoadAssetAtPath<Shader>(ArtFolder + "/CourtyardDistance.shader");
                if (shader == null) throw new InvalidOperationException("Missing courtyard distance shader.");
                mat = new Material(shader);
                AssetDatabase.CreateAsset(mat, matPath);
            }
            var horizon = new GameObject("DistantCaravanPass", typeof(MeshFilter), typeof(MeshRenderer));
            horizon.transform.SetParent(parent, false);
            horizon.GetComponent<MeshFilter>().sharedMesh = mesh;
            MeshRenderer renderer = horizon.GetComponent<MeshRenderer>();
            renderer.sharedMaterial = mat;
            renderer.receiveShadows = false;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
        }

        private static void ComposeCourtyard(Transform parent)
        {
            // One truck and its unloaded cargo establish the caravan. The centre
            // is intentionally clear for the selected character and their gear.
            Grounded("Vehicles/SM_Veh_Army_Truck_01.prefab", parent, "CaravanTruck", TruckX, TruckZ, TruckYaw);
            Grounded("Buildings/SM_Bld_WaterTower_01.prefab", parent, "WaterTowerBeyondGate", 20f, -60f, 19f);
            // The gate opening runs along local Z. Turn it across the approach lane.
            GameObject gate = Grounded("Props/SM_Prop_Wall_Quarantine_Gate_01.prefab", parent, "QuarantineGate", 3.6f, -21f, 90f);
            Bounds gateBounds = VisualBounds(gate);
            MountGateSign(parent, gate);
            GameObject leftFence = Grounded("Props/SM_Prop_Fence_01.prefab", parent, "Fence_Left", 0f, -21.4f, 0f);
            Bounds leftBounds = VisualBounds(leftFence);
            leftFence.transform.position += Vector3.right * (gateBounds.min.x - .08f - leftBounds.max.x);
            GameObject rightFence = Grounded("Props/SM_Prop_Fence_01.prefab", parent, "Fence_Right", 0f, -21.4f, 0f);
            Bounds rightBounds = VisualBounds(rightFence);
            rightFence.transform.position += Vector3.right * (gateBounds.max.x + .08f - rightBounds.min.x);
            PrefabUtility.RecordPrefabInstancePropertyModifications(leftFence.transform);
            PrefabUtility.RecordPrefabInstancePropertyModifications(rightFence.transform);

            Grounded("Props/SM_Prop_Barrier_Concrete_01.prefab", parent, "LaneBarrier_Left", -4.5f, -10.6f, -6f);
            Grounded("Props/SM_Prop_Barrier_Concrete_01.prefab", parent, "LaneBarrier_Right", 5.7f, -3.6f, -23f);
            Grounded("Props/SM_Prop_Barrier_Concrete_Broken_02.prefab", parent, "LaneBarrier_Weathered", 6.7f, -6.5f, -14f);
            Grounded("Props/SM_Prop_Sandbag_Wall_01.prefab", parent, "GateSandbags", 6.2f, -19.5f, 7f);

            GameObject leftPallet = Grounded("Props/SM_Prop_Pallet_01.prefab", parent, "CargoPallet_Left", -5f, -3f, 10f);
            GameObject leftCrate = Supported("Props/SM_Prop_Crate_01.prefab", parent, "CargoCrate_LeftLower", leftPallet, 10f);
            Supported("Props/SM_Prop_Crate_01.prefab", parent, "CargoCrate_LeftUpper", leftCrate, 17f);
            GameObject rightPallet = Grounded("Props/SM_Prop_Pallet_01.prefab", parent, "CargoPallet_Right", 4f, -1.8f, -9f);
            GameObject rightCrate = Supported("Props/SM_Prop_Crate_01.prefab", parent, "CargoCrate_RightLower", rightPallet, -9f);
            GameObject upperCrate = Supported("Props/SM_Prop_Crate_01.prefab", parent, "CargoCrate_RightUpper", rightCrate, -15f);
            Supported("Props/SM_Prop_Lamp_01.prefab", parent, "CargoLamp", upperCrate, -15f);
        }

        private static GameObject Supported(string source, Transform parent, string name, GameObject support, float yaw)
        {
            Bounds footing = VisualBounds(support);
            return Grounded(source, parent, name, footing.center.x, footing.center.z, yaw, footing.max.y);
        }

        private static void MountGateSign(Transform courtyard, GameObject gate)
        {
            // Use the gate's actual lintel. Its local negative-X face looks toward
            // the approaching caravan after the gate is turned across the road.
            BoxCollider lintel = gate.GetComponentsInChildren<BoxCollider>(true)
                .Single(box => box.size.z > 4f && box.center.y > 3f);
            var sign = new GameObject("CheckpointEnamelSign").transform;
            sign.SetParent(courtyard, false);
            sign.position = lintel.transform.TransformPoint(lintel.center + Vector3.left * (lintel.size.x * .5f + .025f));
            sign.rotation = Quaternion.LookRotation(lintel.transform.right, Vector3.up);
            const string signArt = "Assets/Art/Kromka/StvorSigns/";
            Material enamel = AssetDatabase.LoadAssetAtPath<Material>(signArt + "Uprava sign enamel.mat");
            Font font = AssetDatabase.LoadAssetAtPath<Font>(signArt + "SignFont.ttf");
            Material ink = AssetDatabase.LoadAssetAtPath<Material>(signArt + "Lettering.mat");
            if (enamel == null || font == null || ink == null) throw new InvalidOperationException("Missing municipal sign art.");
            TerminalBox(sign, "EnamelPlate", Vector3.zero, new Vector3(4.05f, .9f, .05f), enamel);
            var text = new GameObject("PaintedLettering").AddComponent<TextMesh>();
            text.transform.SetParent(sign, false);
            text.font = font;
            text.anchor = TextAnchor.MiddleCenter;
            text.alignment = TextAlignment.Center;
            text.fontSize = 0;
            text.characterSize = .1f;
            text.color = new Color(.95f, .89f, .72f);
            text.text = "ПРОХОДНАЯ";
            var lettering = text.GetComponent<MeshRenderer>();
            lettering.sharedMaterial = ink;
            lettering.shadowCastingMode = ShadowCastingMode.Off;
            Bounds bounds = lettering.localBounds;
            if (bounds.size.x <= 0f || bounds.size.y <= 0f) throw new InvalidOperationException("Empty checkpoint lettering.");
            text.characterSize *= Mathf.Min(3.66f / bounds.size.x, .61f / bounds.size.y);
            bounds = lettering.localBounds;
            text.transform.localPosition = new Vector3(-bounds.center.x, -bounds.center.y, -.034f);
        }

        private static GameObject Grounded(string source, Transform parent, string name, float x, float z, float yaw, float floor = 0f)
        {
            GameObject obj = Native(source, parent, name);
            obj.transform.localRotation = Quaternion.Euler(0f, yaw, 0f) * obj.transform.localRotation;
            Bounds bounds = VisualBounds(obj);
            obj.transform.position += new Vector3(x - bounds.center.x, floor - bounds.min.y, z - bounds.center.z);
            PrefabUtility.RecordPrefabInstancePropertyModifications(obj.transform);
            return obj;
        }

        private static GameObject Native(string source, Transform parent, string name)
        {
            string path = source.StartsWith("Assets/", StringComparison.Ordinal) ? source : Pack + source;
            GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            if (prefab == null) throw new InvalidOperationException("Missing imported native frontend prefab: " + path);
            GameObject obj = (GameObject)PrefabUtility.InstantiatePrefab(prefab, parent);
            obj.name = name;
            SetLayer(obj);
            foreach (Collider collider in obj.GetComponentsInChildren<Collider>(true))
            {
                collider.enabled = false;
                PrefabUtility.RecordPrefabInstancePropertyModifications(collider);
            }
            foreach (Rigidbody body in obj.GetComponentsInChildren<Rigidbody>(true))
            {
                body.isKinematic = true;
                body.useGravity = false;
                body.detectCollisions = false;
                PrefabUtility.RecordPrefabInstancePropertyModifications(body);
            }
            foreach (Light light in obj.GetComponentsInChildren<Light>(true))
            {
                light.enabled = false;
                PrefabUtility.RecordPrefabInstancePropertyModifications(light);
            }
            foreach (AudioSource audio in obj.GetComponentsInChildren<AudioSource>(true))
            {
                audio.enabled = false;
                PrefabUtility.RecordPrefabInstancePropertyModifications(audio);
            }
            foreach (AudioListener listener in obj.GetComponentsInChildren<AudioListener>(true))
                UnityEngine.Object.DestroyImmediate(listener);
            return obj;
        }

        private static Bounds VisualBounds(GameObject obj)
        {
            Renderer[] renderers = obj.GetComponentsInChildren<Renderer>(true)
                .Where(renderer => renderer.enabled && renderer.gameObject.activeInHierarchy).ToArray();
            if (renderers.Length == 0) throw new InvalidOperationException("Frontend prefab has no visible geometry: " + obj.name);
            Bounds bounds = renderers[0].bounds;
            for (int i = 1; i < renderers.Length; i++) bounds.Encapsulate(renderers[i].bounds);
            return bounds;
        }

        private static Camera CreateCamera(Transform parent, bool selection)
        {
            var obj = new GameObject("FrontendCamera");
            obj.transform.SetParent(parent, false);
            obj.transform.localPosition = new Vector3(-.25f, 2.05f, 5.2f);
            Vector3 target = new Vector3(-1.1f, 1.45f, 0f);
            obj.transform.LookAt(parent.TransformPoint(target));
            Camera camera = obj.AddComponent<Camera>();
            camera.enabled = false;
            camera.cullingMask = Mask;
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = new Color(.49f, .56f, .60f, 1f);
            camera.fieldOfView = 34f;
            camera.depth = 100f;
            camera.nearClipPlane = .05f;
            camera.farClipPlane = 100f;
            camera.allowHDR = false;
            camera.allowMSAA = true;
            camera.useOcclusionCulling = false;
            if (!selection)
            {
                obj.transform.localPosition = new Vector3(-.2f, 1.78f, 5.4f);
                obj.transform.LookAt(parent.TransformPoint(new Vector3(-.2f, 1.476f, -25f)));
                camera.fieldOfView = 40f;
                camera.backgroundColor = new Color(.12f, .20f, .30f, 1f);
            }
            return camera;
        }

        private static Transform BuildTerminal(Transform parent)
        {
            var terminal = new GameObject("CheckpointAccountTerminal");
            terminal.transform.SetParent(parent, false);
            terminal.transform.localPosition = new Vector3(-2.2f, 1.7f, 0f);
            Material steel = TerminalMaterial("TerminalSteel", new Color(.29f, .35f, .36f), .15f);
            Material trim = TerminalMaterial("TerminalTrim", new Color(.44f, .35f, .23f), .07f);
            TerminalBox(terminal.transform, "SteelHousing", Vector3.zero, new Vector3(2.9f, 2.45f, .2f), steel);
            TerminalBox(terminal.transform, "TopBezel", new Vector3(0f, 1.18f, .13f), new Vector3(2.9f, .12f, .1f), trim);
            TerminalBox(terminal.transform, "BottomBezel", new Vector3(0f, -1.18f, .13f), new Vector3(2.9f, .12f, .1f), trim);
            foreach (float side in new[] { -1f, 1f })
            {
                TerminalBox(terminal.transform, "SideBezel", new Vector3(side * 1.4f, 0f, .13f), new Vector3(.1f, 2.3f, .1f), trim);
                TerminalBox(terminal.transform, "SupportLeg", new Vector3(side * .95f, -1.45f, -.03f), new Vector3(.13f, .5f, .16f), steel);
                TerminalBox(terminal.transform, "GroundFoot", new Vector3(side * .95f, -1.66f, .03f), new Vector3(.5f, .08f, .65f), steel);
            }
            var face = new GameObject("InteractiveScreenFace");
            face.transform.SetParent(terminal.transform, false);
            face.transform.localPosition = new Vector3(0f, 0f, .107f);
            face.transform.localRotation = Quaternion.Euler(0f, 180f, 0f);
            return face.transform;
        }

        private static Material TerminalMaterial(string name, Color color, float metallic)
        {
            string path = "Assets/Art/Kromka/Frontend/" + name + ".mat";
            Material material = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (material == null)
            {
                material = new Material(Shader.Find("Universal Render Pipeline/Lit"));
                AssetDatabase.CreateAsset(material, path);
            }
            material.SetColor("_BaseColor", color);
            material.SetFloat("_Metallic", metallic);
            material.SetFloat("_Smoothness", .23f);
            EditorUtility.SetDirty(material);
            return material;
        }

        private static void TerminalBox(Transform parent, string name, Vector3 position, Vector3 size, Material material)
        {
            // Authored engineering geometry; imported courtyard assets retain native scale.
            GameObject part = GameObject.CreatePrimitive(PrimitiveType.Cube);
            part.name = name; part.transform.SetParent(parent, false);
            part.transform.localPosition = position; part.transform.localScale = size;
            UnityEngine.Object.DestroyImmediate(part.GetComponent<Collider>());
            part.GetComponent<MeshRenderer>().sharedMaterial = material;
        }

        private static void CreateLighting(Transform parent, bool selection)
        {
            Spot(parent, "SoftNeutralKey", new Vector3(4.2f, 6f, 3f), new Vector3(-.6f, .8f, -3.5f),
                new Color(1f, .84f, .65f), selection ? 40f : 46f, 27f, 96f, true);
            Spot(parent, "ColdFill", new Vector3(-4f, 3.8f, 2f), new Vector3(1f, 1f, -4f),
                new Color(.68f, .82f, 1f), 15f, 23f, 95f, false);
            Spot(parent, "SilhouetteRim", new Vector3(-1f, 4f, -6f), new Vector3(0f, 1f, 0f),
                new Color(1f, .78f, .52f), 14f, 14f, 64f, false);
            var lamp = new GameObject("CargoLamp_WarmAccent");
            lamp.transform.SetParent(parent, false);
            Transform lampProp = parent.Find("NativeCourtyardSet/CargoLamp");
            lamp.transform.localPosition = lampProp != null
                ? parent.InverseTransformPoint(VisualBounds(lampProp.gameObject).center) + Vector3.up * .08f
                : new Vector3(2.6f, 1.4f, -2.7f);
            Light glow = lamp.AddComponent<Light>();
            glow.type = LightType.Point;
            glow.color = new Color(1f, .68f, .34f);
            glow.intensity = .8f;
            glow.range = 3.5f;
            glow.cullingMask = Mask;
            glow.shadows = LightShadows.None;
            glow.lightmapBakeType = LightmapBakeType.Realtime;
        }

        private static void Spot(Transform parent, string name, Vector3 position, Vector3 target,
            Color color, float intensity, float range, float angle, bool shadows)
        {
            var obj = new GameObject(name);
            obj.transform.SetParent(parent, false);
            obj.transform.localPosition = position;
            obj.transform.LookAt(parent.TransformPoint(target));
            Light light = obj.AddComponent<Light>();
            light.type = LightType.Spot;
            light.color = color;
            light.intensity = intensity;
            light.range = range;
            light.spotAngle = angle;
            light.innerSpotAngle = angle * .55f;
            light.cullingMask = Mask;
            light.shadows = shadows ? LightShadows.Soft : LightShadows.None;
            light.shadowStrength = .7f;
            light.shadowBias = .035f;
            light.shadowNormalBias = .12f;
            light.lightmapBakeType = LightmapBakeType.Realtime;
        }

        private static void SetLayer(GameObject obj)
        {
            foreach (Transform child in obj.GetComponentsInChildren<Transform>(true))
            {
                child.gameObject.layer = Layer;
                if (PrefabUtility.IsPartOfPrefabInstance(child.gameObject))
                    PrefabUtility.RecordPrefabInstancePropertyModifications(child.gameObject);
            }
        }

        private static void Validate(RoaFrontendStage stage, int instanceCount)
        {
            if (stage.CharacterSelection && (instanceCount < 15 || instanceCount > 25))
                throw new InvalidOperationException("Frontend native instance budget exceeded: " + instanceCount);
            if (!stage.CharacterSelection && (!stage.CinematicLogin || instanceCount < 5 || instanceCount > 18))
                throw new InvalidOperationException("Login set is missing native props or exceeds the instance budget.");
            if (stage.StageCamera.enabled || stage.StageCamera.cullingMask != (1 << stage.AccountLayer) || stage.CharacterAnchor == null)
                throw new InvalidOperationException("Frontend camera/anchor contract invalid.");
            if (stage.CinematicLogin && (stage.ArtworkCamera == null || stage.ArtworkCamera.enabled || stage.ArtworkCamera.cullingMask != Mask))
                throw new InvalidOperationException("Checkpoint art camera must render only the isolated 3D set.");
            if (stage.GetComponentsInChildren<Collider>(true).Any(collider => collider.enabled))
                throw new InvalidOperationException("Frontend set contains active gameplay collision.");
            if (stage.GetComponentsInChildren<AudioListener>(true).Length != 0)
                throw new InvalidOperationException("Frontend set contains an AudioListener.");
            if (stage.GetComponentsInChildren<Light>(true).Any(light => light.enabled
                && (light.type == LightType.Directional || light.range > 30f || light.cullingMask != Mask)))
                throw new InvalidOperationException("Frontend lighting leaks outside its isolated set.");
        }
    }
}
