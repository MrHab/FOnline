using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using RenderPipeline = UnityEngine.Rendering.RenderPipeline;

namespace RealmOfAshes.EditorTools
{
    /// <summary>
    /// Седок на каждом транспорте (мопед, мотоцикл, пикап, грузовик) для обоих
    /// тел: таз в седле, кисти на рукоятях или руле, стопы на подножках или
    /// педалях, колёса крутятся по пути, руль поворачивается, двухколёсные в
    /// вираже ложатся внутрь поворота, машины — нет, а спешивание возвращает
    /// стойку. Снимки — в Temp/RiderPoseReview (или ROA_RIDER_CAPTURE_DIR):
    /// сбоку, игровой камерой сверху и в вираже; у машин ещё «рентген» без кузова.
    ///
    /// Модель мотоцикла берётся из импортированного GLB пакета моделей, остальной
    /// транспорт — из префабов палитры RoaApocalypseModels, тело — из каталога
    /// префабов, поэтому сервер для пробы не нужен.
    /// Пакетный запуск: -executeMethod RealmOfAshes.EditorTools.RoaRiderPoseProbe.RunBatch (без -quit).
    /// </summary>
    public static class RoaRiderPoseProbe
    {
        private const string BaseUrl = "http://127.0.0.1:3000";
        private const string VehicleAsset = "Packages/com.realmofashes.models/vehicles/vehicle_motorcycle.glb";
        private const int Layer = 30;
        private const float MaxLimbError = 0.06f;

        // Телосложения больше нет: у каждого пола одна базовая модель.
        private static readonly string[] Bodies = { "male_medium", "female_medium" };

        // Предмет каждого вида транспорта: мотоцикл — GLB, остальные — префабы пакета.
        private static readonly string[] Vehicles = { "motorcycle", "moped", "pickup", "armyTruck" };

        private static bool _batchOptionsCaptured;
        private static bool _previousEnterPlayModeOptionsEnabled;
        private static EnterPlayModeOptions _previousEnterPlayModeOptions;
        private static bool _interactivePending;

        [MenuItem("Realm of Ashes/Диагностика колёс транспорта")]
        public static void DumpWheelRigs()
        {
            var report = new JObject();
            foreach (string itemId in new[] { "motorcycle", "motorcyclePack", "moped", "pickup", "armyTruck" })
            {
                GameObject prefab = itemId == "motorcycle"
                    ? AssetDatabase.LoadAssetAtPath<GameObject>(VehicleAsset)
                    : RoaApocalypseModels.Vehicle(itemId == "motorcyclePack" ? "motorcycle" : itemId);
                if (prefab == null) continue;
                var parts = new JArray();
                foreach (Transform node in prefab.GetComponentsInChildren<Transform>(true))
                {
                    string name = node.name.ToLowerInvariant();
                    if (itemId != "motorcyclePack" && !name.Contains("wheel") && !name.Contains("tire")
                        && !name.Contains("tyre") && !name.Contains("seat") && !name.Contains("handle")) continue;
                    Renderer renderer = node.GetComponent<Renderer>();
                    parts.Add(new JObject
                    {
                        ["name"] = node.name,
                        ["parent"] = node.parent != null ? node.parent.name : "",
                        ["position"] = node.position.ToString("F3"),
                        ["localPosition"] = node.localPosition.ToString("F3"),
                        ["rendererCenter"] = renderer != null ? renderer.bounds.center.ToString("F3") : "",
                        ["rendererExtents"] = renderer != null ? renderer.bounds.extents.ToString("F3") : ""
                    });
                }
                report[itemId] = parts;
            }
            string path = Path.GetFullPath("Temp/vehicle-rig-audit.json");
            File.WriteAllText(path, report.ToString(Formatting.Indented));
            Debug.Log("[ROA RIDER] Wheel rig audit: " + path);
        }

        [MenuItem("Realm of Ashes/Проверить транспорт и посадку")]
        public static void RunInteractive()
        {
            if (EditorApplication.isPlaying)
            {
                Run();
                return;
            }
            _interactivePending = true;
            EditorApplication.playModeStateChanged += OnInteractivePlayModeStateChanged;
            EditorApplication.EnterPlaymode();
        }

        private static void OnInteractivePlayModeStateChanged(PlayModeStateChange state)
        {
            if (state != PlayModeStateChange.EnteredPlayMode) return;
            EditorApplication.playModeStateChanged -= OnInteractivePlayModeStateChanged;
            if (!_interactivePending) return;
            _interactivePending = false;
            RunInteractiveAsync();
        }

        private static async void RunInteractiveAsync()
        {
            try { await RunAsync(); }
            catch (Exception error)
            {
                string directory = Path.GetFullPath("Temp/RiderPoseReview");
                Directory.CreateDirectory(directory);
                File.WriteAllText(Path.Combine(directory, "failure.txt"), error.ToString());
                Debug.LogError("[ROA RIDER] FAIL: " + error);
            }
            finally { EditorApplication.ExitPlaymode(); }
        }

        [MenuItem("Realm of Ashes/Проверить позу седока")]
        public static async void Run()
        {
            if (!EditorApplication.isPlaying)
            {
                Debug.LogError("[ROA RIDER] Запустите пробу в Play Mode или через RunBatch.");
                return;
            }
            try { await RunAsync(); }
            catch (Exception error) { Debug.LogError("[ROA RIDER] FAIL: " + error); }
        }

        public static void RunBatch()
        {
            try
            {
                _previousEnterPlayModeOptionsEnabled = EditorSettings.enterPlayModeOptionsEnabled;
                _previousEnterPlayModeOptions = EditorSettings.enterPlayModeOptions;
                _batchOptionsCaptured = true;
                EditorSettings.enterPlayModeOptionsEnabled = true;
                EditorSettings.enterPlayModeOptions = EnterPlayModeOptions.DisableDomainReload;
                EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
                EditorApplication.playModeStateChanged += OnBatchPlayModeStateChanged;
                EditorApplication.EnterPlaymode();
            }
            catch (Exception error)
            {
                Debug.LogError("[ROA RIDER] BATCH FAIL: " + error);
                FinishBatch(1);
            }
        }

        private static void OnBatchPlayModeStateChanged(PlayModeStateChange state)
        {
            if (state != PlayModeStateChange.EnteredPlayMode) return;
            EditorApplication.playModeStateChanged -= OnBatchPlayModeStateChanged;
            RunBatchAsync();
        }

        private static async void RunBatchAsync()
        {
            float previousCaptureStep=Time.captureDeltaTime;
            Time.captureDeltaTime=1f/30f;
            try
            {
                await RunAsync();
                Debug.Log("[ROA RIDER] BATCH PASS");
                FinishBatch(0);
            }
            catch (Exception error)
            {
                Debug.LogError("[ROA RIDER] BATCH FAIL: " + error);
                FinishBatch(1);
            }
            finally { Time.captureDeltaTime=previousCaptureStep; }
        }

        private static void FinishBatch(int exitCode)
        {
            if (_batchOptionsCaptured)
            {
                EditorSettings.enterPlayModeOptions = _previousEnterPlayModeOptions;
                EditorSettings.enterPlayModeOptionsEnabled = _previousEnterPlayModeOptionsEnabled;
                _batchOptionsCaptured = false;
            }
            EditorApplication.Exit(exitCode);
        }

        public static async Task RunAsync()
        {
            // The visual chassis follows wheel contacts on both uphill and
            // crosswise slopes before the rider pose is solved.
            var twoWheels = new[] { new Vector3(0f, 0.32f, -1f), new Vector3(0f, 0.32f, 1f) };
            Quaternion uphill = RoaVehicleView.FitGroundPlane(twoWheels, new[] { 0f, 0.8f });
            Check((uphill * Vector3.forward).y > 0.25f, "two-wheel chassis does not pitch uphill");
            Quaternion steep = RoaVehicleView.FitGroundPlane(twoWheels, new[] { 0f, 1.8f });
            Check((steep * Vector3.forward).y > 0.6f, "wheel chassis cannot follow a passable steep slope");
            var fourWheels = new[]
            {
                new Vector3(-0.8f, 0.4f, -1f), new Vector3(0.8f, 0.4f, -1f),
                new Vector3(-0.8f, 0.4f, 1f), new Vector3(0.8f, 0.4f, 1f)
            };
            Quaternion crossSlope = RoaVehicleView.FitGroundPlane(fourWheels, new[] { 0f, 0.64f, 0f, 0.64f });
            Check((crossSlope * Vector3.right).y > 0.25f, "four-wheel chassis does not follow cross slope");
            var vehicleAsset = AssetDatabase.LoadAssetAtPath<GameObject>(VehicleAsset);
            Check(vehicleAsset != null, "motorcycle GLB is not imported: " + VehicleAsset);
            string captureDirectory = Environment.GetEnvironmentVariable("ROA_RIDER_CAPTURE_DIR");
            if (string.IsNullOrWhiteSpace(captureDirectory)) captureDirectory = Path.GetFullPath("Temp/RiderPoseReview");
            Directory.CreateDirectory(captureDirectory);

            AmbientMode savedMode = RenderSettings.ambientMode;
            Color savedAmbient = RenderSettings.ambientLight;
            var rig = new GameObject("RoaRiderPoseProbeRig");
            var results = new JArray();
            try
            {
                RenderSettings.ambientMode = AmbientMode.Flat;
                RenderSettings.ambientLight = new Color(0.42f, 0.43f, 0.46f, 1f);
                Camera camera = BuildRig(rig);
                foreach (string itemId in Vehicles)
                    foreach (string body in Bodies)
                        results.Add(await ProbeBody(body, itemId, vehicleAsset, camera, captureDirectory, true));
            }
            finally
            {
                RenderSettings.ambientMode = savedMode;
                RenderSettings.ambientLight = savedAmbient;
                UnityEngine.Object.Destroy(rig);
            }

            var report = new JObject
            {
                ["schema"] = "realm.rider-pose.v2",
                ["vehicles"] = new JArray(Vehicles),
                ["rides"] = results
            };
            File.WriteAllText(Path.Combine(captureDirectory, "rider-report.json"), report.ToString(Formatting.Indented));
            Debug.Log("[ROA RIDER] PASS " + Vehicles.Length + " vehicles x " + Bodies.Length + " bodies; captures: " + captureDirectory);
        }

        private static async Task<JObject> ProbeBody(string body, string itemId, GameObject vehicleAsset, Camera camera,
                                                     string captureDirectory, bool capture)
        {
            string[] parts = body.Split('_');
            string shot = itemId + "-" + body;
            var root = new GameObject("RiderProbe:" + shot);
            try
            {
                var viewObject = new GameObject("View");
                viewObject.transform.SetParent(root.transform, false);
                RoaCharacterView character = viewObject.AddComponent<RoaCharacterView>();
                body = itemId + ":" + body;
                await character.Load(BaseUrl, new JObject { ["sex"] = parts[0] });
                character.SetOffscreenPresentation(true);
                Check(character.Ready, body + ": character did not load");

                RoaVehicleView vehicle;
                GameObject prefab = RoaApocalypseModels.Vehicle(itemId);
                if (prefab != null)
                {
                    vehicle = RoaVehicleView.CreateFromPack(character.transform, itemId, prefab);
                }
                else
                {
                    Check(vehicleAsset != null, body + ": the palette has no pack model or GLB for " + itemId);
                    vehicle = RoaVehicleView.CreateFromModel(character.transform, itemId,
                        UnityEngine.Object.Instantiate(vehicleAsset));
                }
                Check(vehicle.Ready, body + ": vehicle nodes are missing");
                character.AttachVehicle(vehicle);
                Check(character.Riding, body + ": character is not riding");
                SetLayer(root, Layer);

                FieldInfo weightField = typeof(RoaCharacterView).GetField("_riderWeight", BindingFlags.Instance | BindingFlags.NonPublic);
                MethodInfo lateUpdate = typeof(RoaCharacterView).GetMethod("LateUpdate", BindingFlags.Instance | BindingFlags.NonPublic);
                Check(weightField != null && lateUpdate != null, "rider diagnostics are unavailable");
                weightField.SetValue(character, 1f);

                Animation animation = character.AnimationComponent;
                Check(animation != null && animation["idle"] != null, body + ": idle clip is unavailable");
                List<Transform> wheelMeshes = VisibleWheels(vehicle);
                int expectedWheels = itemId == "armyTruck" ? 6 : itemId == "pickup" ? 4 : 2;
                Check(wheelMeshes.Count == expectedWheels, body + ": visible wheel meshes " + wheelMeshes.Count
                    + ", expected " + expectedWheels);
                var wheelRotations = new Quaternion[wheelMeshes.Count];
                var wheelSpin = new float[wheelMeshes.Count];
                for (int i = 0; i < wheelMeshes.Count; i++) wheelRotations[i] = wheelMeshes[i].localRotation;

                // Ровный ход: 8 м/с прямо, без поворота. Кадры идут настоящие, иначе
                // Time.deltaTime не растёт и колёсам не на что крутиться.
                float spun = 0f;
                for (int frame = 0; frame < 8; frame++)
                {
                    float before = vehicle.WheelAngleDeg;
                    Pose(character, animation, lateUpdate, new Vector3(0f, 0f, 8f), 1);
                    spun += Mathf.Abs(Mathf.DeltaAngle(before, vehicle.WheelAngleDeg));
                    for (int i = 0; i < wheelMeshes.Count; i++)
                    {
                        wheelSpin[i] += Quaternion.Angle(wheelRotations[i], wheelMeshes[i].localRotation);
                        wheelRotations[i] = wheelMeshes[i].localRotation;
                    }
                    await Task.Yield();
                }
                Check(spun > 1f, body + ": wheels do not spin while riding");
                float slowestVisibleWheel = float.PositiveInfinity;
                foreach (float angle in wheelSpin) slowestVisibleWheel = Mathf.Min(slowestVisibleWheel, angle);
                Check(slowestVisibleWheel > 1f, body + ": a visible wheel mesh does not rotate");

                // Задний ход: мотоцикл смотрит на курсор, а игрок жмёт S — колёса
                // крутятся назад, а не вперёд по модулю скорости.
                float reversed = 0f;
                for (int frame = 0; frame < 8; frame++)
                {
                    float before = vehicle.WheelAngleDeg;
                    Pose(character, animation, lateUpdate, new Vector3(0f, 0f, -4f), 1);
                    reversed += Mathf.DeltaAngle(before, vehicle.WheelAngleDeg);
                    await Task.Yield();
                }
                Check(reversed < -0.5f, body + ": wheels do not roll backward in reverse: " + reversed.ToString("0.00"));
                Pose(character, animation, lateUpdate, new Vector3(0f, 0f, 8f), 1);

                Check(vehicle.TryGetAnchors(out RoaVehicleView.Anchors anchors), body + ": no rider anchors");
                Transform pelvis = Bone(character, "pelvis");
                Transform handL = Bone(character, "hand_l");
                Transform handR = Bone(character, "hand_r");
                Transform footL = Bone(character, "foot_l");
                Transform footR = Bone(character, "foot_r");
                Transform head = Bone(character, "head");
                Check(pelvis != null && handL != null && handR != null && footL != null && footR != null && head != null,
                    body + ": rider bones are missing");
                float seatError = Vector3.Distance(pelvis.position,
                    anchors.Seat + anchors.Up * RoaRiderPose.PelvisAboveSeat - anchors.Forward * 0.03f);
                float gripLeft = Vector3.Distance(handL.position, anchors.GripLeft);
                float gripRight = Vector3.Distance(handR.position, anchors.GripRight);
                float pegLeft = Vector3.Distance(footL.position, anchors.PegLeft);
                float pegRight = Vector3.Distance(footR.position, anchors.PegRight);
                float reach = character.RiderPose.LastReachError;
                Debug.Log("[ROA RIDER] " + body + " grips " + gripLeft.ToString("0.000") + " / " + gripRight.ToString("0.000")
                    + ", pegs " + pegLeft.ToString("0.000") + " / " + pegRight.ToString("0.000")
                    + ", shoulder→grip " + Vector3.Distance(Bone(character, "upperarm_l").position, anchors.GripLeft).ToString("0.000")
                    + ", hip→peg " + Vector3.Distance(Bone(character, "thigh_l").position, anchors.PegLeft).ToString("0.000"));
                Check(seatError < 0.01f, body + ": pelvis misses the saddle by " + seatError.ToString("0.000"));
                Check(reach < MaxLimbError, body + ": a limb misses its grip or peg by " + reach.ToString("0.000")
                    + " (grips " + gripLeft.ToString("0.000") + "/" + gripRight.ToString("0.000")
                    + ", pegs " + pegLeft.ToString("0.000") + "/" + pegRight.ToString("0.000") + ")");
                Check(gripLeft < 0.16f && gripRight < 0.16f, body + ": hands are off the grips: "
                    + gripLeft.ToString("0.00") + " / " + gripRight.ToString("0.00"));
                Check(pegLeft < 0.2f && pegRight < 0.2f, body + ": feet are off the pegs: "
                    + pegLeft.ToString("0.00") + " / " + pegRight.ToString("0.00"));
                Check(handL.position.x < handR.position.x, body + ": the rider crossed the arms");
                Check(head.position.y > anchors.Seat.y + 0.55f, body + ": the rider slumps below the bars");
                RoaApocalypseCharacterSkin skin = character.GetComponent<RoaApocalypseCharacterSkin>();
                Check(skin != null && skin.ActivePrefab != null, body + ": visible rider skin is unavailable");
                skin.SyncPose();
                Transform visibleLeftHand = VisibleBone(skin, "Hand_L");
                Transform visibleRightHand = VisibleBone(skin, "Hand_R");
                Transform visibleLeftFoot = VisibleBone(skin, "Ankle_L");
                Transform visibleRightFoot = VisibleBone(skin, "Ankle_R");
                Check(visibleLeftHand != null && visibleRightHand != null && visibleLeftFoot != null && visibleRightFoot != null,
                    body + ": visible rider limbs are missing");
                float visibleGripError = Mathf.Max(Vector3.Distance(visibleLeftHand.position, anchors.GripLeft),
                    Vector3.Distance(visibleRightHand.position, anchors.GripRight));
                float visiblePegError = Mathf.Max(Vector3.Distance(visibleLeftFoot.position, anchors.PegLeft),
                    Vector3.Distance(visibleRightFoot.position, anchors.PegRight));
                Check(visibleGripError < 0.18f, body + ": visible hands miss the handlebar by " + visibleGripError.ToString("0.000"));
                Check(visiblePegError < 0.18f, body + ": visible feet miss the pegs by " + visiblePegError.ToString("0.000"));
                float seatedPelvisY = pelvis.position.y;
                int skinned = 0;
                foreach (SkinnedMeshRenderer renderer in character.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                {
                    // Снимок идёт посреди кадра: без пересчёта на каждый рендер камера
                    // увидела бы скиннинг прошлого кадра.
                    renderer.forceMatrixRecalculationPerRender = true;
                    renderer.updateWhenOffscreen = true;
                    if (Array.IndexOf(renderer.bones, pelvis) >= 0) skinned++;
                }
                Check(skinned > 0, body + ": no skinned mesh follows the posed pelvis");
                float lowest = BakedLowestY(character);
                Check(lowest > 0.06f, body + ": the rider's feet still touch the ground (lowest skinned point "
                    + lowest.ToString("0.000") + " m)");
                if (itemId == "motorcycle")
                    Check(lowest > 0.28f && lowest < 0.37f,
                        body + ": boot sole misses the raised foot peg (lowest point "
                        + lowest.ToString("0.000") + " m)");
                if (capture)
                {
                    // Дальше позу держит обычный LateUpdate каждого кадра, снимки — с включённой камерой.
                    Debug.Log("[ROA RIDER] " + body + " pelvis " + pelvis.position.ToString("F3")
                        + " seat " + anchors.Seat.ToString("F3") + ", lowest skinned point " + lowest.ToString("0.000"));
                    float far = vehicle.Cab ? 2.2f : 1f;
                    await Shoot(camera, anchors, new Vector3(-3.4f, 1.0f, 0.1f) * far, 30f, Path.Combine(captureDirectory, shot + "-side.png"));
                    await Shoot(camera, anchors, new Vector3(7.5f, 9.5f, -7.5f), 24f * far, Path.Combine(captureDirectory, shot + "-game.png"));
                    if (parts[0] == "male")
                    {
                        await Shoot(camera, anchors, new Vector3(7.5f, 9.5f, -7.5f), 24f * far,
                            Path.Combine(captureDirectory, shot + "-desktop-landscape.png"), 1280, 720);
                        await Shoot(camera, anchors, new Vector3(7.5f, 9.5f, -7.5f), 24f * far,
                            Path.Combine(captureDirectory, shot + "-mobile-landscape.png"), 960, 540);
                    }
                    await Shoot(camera, anchors, new Vector3(2.4f, 1.7f, 3.0f) * far, 30f, Path.Combine(captureDirectory, shot + "-front.png"));
                    if (vehicle.Cab)
                    {
                        // Салона пакет не моделирует: снимок без кузова показывает водителя.
                        var hidden = new List<Renderer>();
                        foreach (Renderer renderer in vehicle.GetComponentsInChildren<Renderer>())
                        {
                            if (renderer.name.Contains("Wheel") || renderer.name.Contains("Steering")) continue;
                            renderer.enabled = false;
                            hidden.Add(renderer);
                        }
                        await Shoot(camera, anchors, new Vector3(-2.6f, 0.5f, 0.4f), 30f, Path.Combine(captureDirectory, shot + "-xray-side.png"));
                        await Shoot(camera, anchors, new Vector3(-1.2f, 1.1f, 1.9f), 34f, Path.Combine(captureDirectory, shot + "-xray-front.png"));
                        foreach (Renderer renderer in hidden) renderer.enabled = true;
                    }
                }

                // Real presentation path on a reproducible inclined ground:
                // wheels must clear the plane while the rider keeps the grips.
                float slopeMinClearance = 0f, slopeMaxClearance = 0f;
                GameObject slopePlane = GameObject.CreatePrimitive(PrimitiveType.Plane);
                slopePlane.name = "VehicleSlopeProbeGround";
                slopePlane.layer = Layer;
                slopePlane.transform.localScale = new Vector3(2f, 1f, 2f);
                slopePlane.transform.rotation = Quaternion.FromToRotation(Vector3.up,
                    new Vector3(-0.1f, 1f, -0.22f).normalized);
                Material slopeMaterial = new Material(Shader.Find("Universal Render Pipeline/Lit")
                    ?? Shader.Find("Standard"));
                slopeMaterial.color = new Color(0.44f, 0.34f, 0.23f);
                slopePlane.GetComponent<Renderer>().sharedMaterial = slopeMaterial;
                try
                {
                    RoaVehicleView.EditorGroundHeight = (x, z, reference) => 0.1f * x + 0.22f * z;
                    float settleUntil = Time.realtimeSinceStartup + 0.7f;
                    do
                    {
                        Pose(character, animation, lateUpdate, new Vector3(0f, 0f, 5f), 1);
                        await Task.Yield();
                    }
                    while (Time.realtimeSinceStartup < settleUntil);
                    Vector2 clearance = vehicle.EditorWheelClearanceRange();
                    slopeMinClearance = clearance.x;
                    slopeMaxClearance = clearance.y;
                    Debug.Log("[ROA RIDER] " + body + " slope wheel clearance "
                        + clearance.x.ToString("0.000") + ".." + clearance.y.ToString("0.000") + " m");
                    Check(clearance.x >= -0.015f, body + ": wheel enters sloped ground by "
                        + (-clearance.x).ToString("0.000") + " m");
                    Check(clearance.y < 0.08f, body + ": wheel floats above sloped ground by "
                        + clearance.y.ToString("0.000") + " m");
                    Check(Quaternion.Angle(character.transform.localRotation, Quaternion.identity) > 5f,
                        body + ": chassis stays horizontal on sloped ground");
                    if (capture && parts[0] == "male" && vehicle.TryGetAnchors(out RoaVehicleView.Anchors sloped))
                    {
                        await Shoot(camera, sloped, new Vector3(-5.4f, 1.8f, 0.1f) * (vehicle.Cab ? 1.6f : 1f),
                            38f, Path.Combine(captureDirectory, shot + "-slope-desktop-landscape.png"), 1280, 720);
                        await Shoot(camera, sloped, new Vector3(-5.4f, 1.8f, 0.1f) * (vehicle.Cab ? 1.6f : 1f),
                            38f, Path.Combine(captureDirectory, shot + "-slope-mobile-landscape.png"), 960, 540);
                    }
                }
                finally
                {
                    RoaVehicleView.EditorGroundHeight = null;
                    UnityEngine.Object.Destroy(slopePlane);
                    UnityEngine.Object.Destroy(slopeMaterial);
                }
                for (int frame = 0; frame < 20; frame++)
                {
                    Pose(character, animation, lateUpdate, new Vector3(0f, 0f, 5f), 1);
                    await Task.Yield();
                }

                // Вираж: поворот направо 90°/с на 9 м/с — крен вправо (отрицательный угол).
                for (int frame = 0; frame < 30; frame++)
                {
                    root.transform.rotation = Quaternion.Euler(0f, frame * 3f, 0f);
                    Pose(character, animation, lateUpdate, root.transform.forward * 9f, 1);
                    await Task.Yield();
                }
                float lean = vehicle.LeanDeg;
                if (vehicle.Cab) Check(Mathf.Abs(lean) < 0.01f, body + ": a car must not lean into turns: " + lean.ToString("0.0"));
                else Check(lean < -3f, body + ": no lean into a right turn: " + lean.ToString("0.0"));
                Check(Mathf.Abs(vehicle.SteerDeg) > 0.5f, body + ": the handlebar does not steer");
                if (capture && vehicle.TryGetAnchors(out RoaVehicleView.Anchors turning))
                    await Shoot(camera, turning, -turning.Forward * 3.6f + Vector3.up * 1.4f, 30f,
                        Path.Combine(captureDirectory, shot + "-turn.png"));

                // Спешивание: транспорт уезжает, вес позы уходит, стойка возвращается.
                character.SetVehicle(BaseUrl, string.Empty);
                Check(!character.Riding, body + ": dismount ignored");
                // Уходящий транспорт исчезает раньше, чем снимается поза седока:
                // спешивание всё равно должно вернуть оружие в руки и снять крен.
                UnityEngine.Object.Destroy(vehicle.gameObject);
                await Task.Yield();
                // Пакетный режим крутит кадры по миллисекунде: ждём по реальному времени.
                float releaseDeadline = Time.realtimeSinceStartup + 5f;
                while (character.RiderWeight > 0f && Time.realtimeSinceStartup < releaseDeadline)
                {
                    Pose(character, animation, lateUpdate, Vector3.zero, 1);
                    await Task.Yield();
                }
                Check(character.RiderWeight <= 0f, body + ": the rider pose never released");
                FieldInfo pendingField = typeof(RoaCharacterView).GetField("_dismountPending", BindingFlags.Instance | BindingFlags.NonPublic);
                Check(pendingField != null && !(bool)pendingField.GetValue(character),
                    body + ": the dismount never finished, the held weapon stays stowed");
                float leftLean = Quaternion.Angle(character.transform.localRotation, Quaternion.identity);
                Check(leftLean < 0.1f, body + ": the rider keeps the turn lean after dismounting: " + leftLean.ToString("0.0") + "°");
                float standingLowest = BakedLowestY(character);
                Check(standingLowest < 0.05f, body + ": after dismounting the feet do not reach the ground (lowest "
                    + standingLowest.ToString("0.000") + " m, pelvis " + pelvis.position.y.ToString("0.000")
                    + " vs seated " + seatedPelvisY.ToString("0.000") + ")");

                Debug.Log("[ROA RIDER] PASS " + body + ": seat " + seatError.ToString("0.000")
                    + " m, reach " + reach.ToString("0.000") + " m, lean " + lean.ToString("0.0") + "°");
                return new JObject
                {
                    ["ride"] = body,
                    ["cab"] = vehicle.Cab,
                    ["seatErrorMetres"] = Math.Round(seatError, 4),
                    ["limbReachErrorMetres"] = Math.Round(reach, 4),
                    ["handToGripMetres"] = new JArray(Math.Round(gripLeft, 3), Math.Round(gripRight, 3)),
                    ["footToPegMetres"] = new JArray(Math.Round(pegLeft, 3), Math.Round(pegRight, 3)),
                    ["leanDegrees"] = Math.Round(lean, 2),
                    ["wheelSpinDegrees"] = Math.Round(spun, 2),
                    ["slowestVisibleWheelDegrees"] = Math.Round(slowestVisibleWheel, 2),
                    ["visibleGripErrorMetres"] = Math.Round(visibleGripError, 4),
                    ["visiblePegErrorMetres"] = Math.Round(visiblePegError, 4),
                    ["slopeWheelClearanceMetres"] = new JArray(Math.Round(slopeMinClearance, 4),
                        Math.Round(slopeMaxClearance, 4))
                };
            }
            finally
            {
                UnityEngine.Object.Destroy(root);
            }
        }

        private static void Pose(RoaCharacterView character, Animation animation, MethodInfo lateUpdate,
                                 Vector3 velocity, int frames)
        {
            for (int i = 0; i < frames; i++)
            {
                AnimationState idle = animation["idle"];
                animation.Play("idle");
                idle.enabled = true;
                idle.weight = 1f;
                idle.time = Mathf.Min(0.35f, idle.length * 0.35f);
                animation.Sample();
                float yaw = character.transform.parent != null ? character.transform.parent.eulerAngles.y : 0f;
                character.UpdateLocomotion(velocity, yaw, velocity.sqrMagnitude > 0.01f, false);
                lateUpdate.Invoke(character, null);
            }
        }


        private static Transform Bone(RoaCharacterView character, string name)
        {
            var skin=character.GetComponent<RoaApocalypseCharacterSkin>();
            if(skin!=null && skin.NativeAnimation)return skin.PhysicalBone(name);
            foreach (Transform node in character.GetComponentsInChildren<Transform>(true))
            {
                if (node.name != name) continue;
                if (character.Vehicle != null && node.IsChildOf(character.Vehicle.transform)) continue;
                return node;
            }
            return null;
        }

        private static Transform VisibleBone(RoaApocalypseCharacterSkin skin, string name)
        {
            foreach (Transform node in skin.GetComponentsInChildren<Transform>(true))
                if (node.name == name) return node;
            return null;
        }

        private static List<Transform> VisibleWheels(RoaVehicleView vehicle)
        {
            var nodes = new List<Transform>();
            foreach (Transform node in vehicle.GetComponentsInChildren<Transform>(true))
            {
                string name = node.name;
                if (name.IndexOf("Wheel", StringComparison.OrdinalIgnoreCase) < 0 || name.Contains("Cover")
                    || name.Contains("Armour") || name.Contains("Spike") || name.Contains("Steering")) continue;
                Renderer renderer = node.GetComponent<Renderer>();
                if (renderer != null && renderer.enabled && node.gameObject.activeInHierarchy) nodes.Add(node);
            }
            return nodes;
        }

        private static Camera BuildRig(GameObject rig)
        {
            var cameraObject = new GameObject("RiderProbeCamera");
            cameraObject.transform.SetParent(rig.transform, false);
            Camera camera = cameraObject.AddComponent<Camera>();
            camera.enabled = false;
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = new Color(0.52f, 0.47f, 0.38f, 1f);
            camera.cullingMask = 1 << Layer;
            camera.nearClipPlane = 0.05f;
            camera.farClipPlane = 60f;
            camera.allowHDR = false;
            camera.allowMSAA = false;
            AddLight(rig, new Vector3(48f, -35f, 0f), new Color(1f, 0.93f, 0.82f), 1.5f);
            AddLight(rig, new Vector3(22f, 150f, 0f), new Color(0.7f, 0.78f, 0.9f), 0.55f);
            var ground = GameObject.CreatePrimitive(PrimitiveType.Plane);
            ground.name = "RiderProbeGround";
            ground.transform.SetParent(rig.transform, false);
            ground.transform.localScale = new Vector3(3f, 1f, 3f);
            ground.layer = Layer;
            return camera;
        }

        private static void AddLight(GameObject rig, Vector3 euler, Color color, float intensity)
        {
            var lightObject = new GameObject("RiderProbeLight");
            lightObject.transform.SetParent(rig.transform, false);
            lightObject.transform.rotation = Quaternion.Euler(euler);
            Light light = lightObject.AddComponent<Light>();
            light.type = LightType.Directional;
            light.color = color;
            light.intensity = intensity;
            light.cullingMask = 1 << Layer;
            light.shadows = LightShadows.None;
        }

        /// <summary>
        /// Снимок обычным кадром: камера включена и рисует после LateUpdate и
        /// скиннинга. Рендер по запросу посреди кадра показал бы скиннинг прошлого
        /// кадра — стоящего, а не сидящего седока.
        /// </summary>
        private static async Task Shoot(Camera camera, RoaVehicleView.Anchors anchors, Vector3 offset, float fov,
                                        string path, int width = 960, int height = 720)
        {
            Vector3 focus = anchors.Seat + anchors.Up * 0.05f;
            camera.fieldOfView = fov;
            camera.transform.position = focus + offset;
            camera.transform.LookAt(focus);
            RenderTexture target = RenderTexture.GetTemporary(width, height, 24);
            RenderTexture previous = RenderTexture.active;
            var pixels = new Texture2D(width, height, TextureFormat.RGBA32, false);
            try
            {
                camera.targetTexture = target;
                camera.enabled = true;
                for (int frame = 0; frame < 3; frame++) await Task.Yield();
                RenderTexture.active = target;
                pixels.ReadPixels(new Rect(0, 0, width, height), 0, 0);
                pixels.Apply(false, false);
                File.WriteAllBytes(path, pixels.EncodeToPNG());
            }
            finally
            {
                camera.enabled = false;
                camera.targetTexture = null;
                RenderTexture.active = previous;
                UnityEngine.Object.DestroyImmediate(pixels);
                RenderTexture.ReleaseTemporary(target);
            }
        }

        /// <summary>Нижняя точка скиннированного тела по текущим костям: стопы на подножках, а не на земле.</summary>
        private static float BakedLowestY(RoaCharacterView character)
        {
            float lowest = float.PositiveInfinity;
            var mesh = new Mesh();
            try
            {
                foreach (SkinnedMeshRenderer renderer in character.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                {
                    if (!renderer.enabled || !renderer.gameObject.activeInHierarchy) continue;
                    renderer.BakeMesh(mesh, true);
                    Matrix4x4 world = renderer.transform.localToWorldMatrix;
                    foreach (Vector3 vertex in mesh.vertices) lowest = Mathf.Min(lowest, world.MultiplyPoint3x4(vertex).y);
                }
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(mesh);
            }
            return lowest;
        }

        private static void SetLayer(GameObject root, int layer)
        {
            root.layer = layer;
            foreach (Transform child in root.transform) SetLayer(child.gameObject, layer);
        }

        // ROA_RIDER_SOFT=1: провал пишется в лог, а проба идёт дальше к снимкам — для подгонки разметки.
        private static readonly bool Soft = Environment.GetEnvironmentVariable("ROA_RIDER_SOFT") == "1";

        private static void Check(bool condition, string message)
        {
            if (condition) return;
            if (Soft) Debug.LogWarning("[ROA RIDER] SOFT FAIL: " + message);
            else throw new InvalidOperationException(message);
        }
    }
}
