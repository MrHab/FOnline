#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    // DRAFT ONLY. Source-bound GPU screenshots, not geometry/certificate/production acceptance.
    // Root activates/compiles only after candidate source review; this file never creates assets or bundles.
    public static class RoaPreparedOnePartVisualTrial
    {
        const string RecipePath = "Assets/Art/Kromka/PreparedArchitecture/6352d71dbe124b348b73ab6fac965820/near-foundation.json";
        const string RecipeSha = "468863fa5899318f108880d27b7368f6be4678345462d96a4e30c613e8c8d73e";
        const string PartKey = "c_000044";
        const long ContextRawCap = 32L * 1024 * 1024;
        const int Layer = 30;
        public static string CurrentReportPath { get; private set; }
        public static void Run()
        {
            Need(Application.isBatchMode, "Run requires batch mode; Execute does not exit an interactive Editor");
            try
            {
                Execute(Environment.GetEnvironmentVariable("ROA_VISUAL_CANDIDATE_MESH"),
                    Environment.GetEnvironmentVariable("ROA_VISUAL_CANDIDATE_SHA256"),
                    Environment.GetEnvironmentVariable("ROA_VISUAL_CANDIDATE_REPORT"),
                    Environment.GetEnvironmentVariable("ROA_VISUAL_CANDIDATE_REPORT_SHA256"));
                EditorApplication.Exit(0);
            }
            catch (Exception error) { Debug.LogException(error); EditorApplication.Exit(2); }
        }
        public static void RunFrontSkin()
        {
            Need(Application.isBatchMode, "RunFrontSkin requires batch mode");
            try
            {
                JObject geometry = RoaPreparedRetainingFrontSkinTrialProbe.Build();
                string provenance = RoaPreparedRetainingFrontSkinTrialProbe.CurrentReportPath;
                Execute(geometry.Value<string>("candidatePath"), geometry.Value<string>("candidateSHA256"), provenance, Sha(provenance));
                EditorApplication.Exit(0);
            }
            catch (Exception error) { Debug.LogException(error); EditorApplication.Exit(2); }
        }
        public static string Execute(string candidatePath, string candidateSha, string candidateReportPath, string candidateReportSha)
        {
            Need(!Application.isPlaying && !BuildPipeline.isBuildingPlayer, "Edit-mode only, no build");
            Need(SystemInfo.graphicsDeviceType != GraphicsDeviceType.Null, "An actual graphics device is required; no -nographics");
            var pipeline = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
            Need(pipeline != null && Bits(pipeline.renderScale) == Bits(1f), "Existing URP renderScale must already equal1; the probe does not change it");
            string id = Guid.NewGuid().ToString("N");
            string folder = "Logs/game-quality-goal/one-part-retaining-visual-trial-" + id;
            Directory.CreateDirectory(folder); CurrentReportPath = folder + "/report.json";
            var report = new JObject { ["schema"] = "roa.onePartRetainingVisualTrial.v1", ["status"] = "RUNNING", ["partKey"] = PartKey,
                ["startedUtc"] = DateTime.UtcNow.ToString("O"), ["renderScale"] = pipeline.renderScale,
                ["graphicsDeviceType"] = SystemInfo.graphicsDeviceType.ToString(), ["graphicsDeviceName"] = SystemInfo.graphicsDeviceName,
                ["images"] = new JArray(), ["geometryCertificateAcceptedByThisProbe"] = false,
                ["gameCameraOrFullSceneOrWebGlOrFpsAccepted"] = false, ["sourceModelsResized"] = false,
                ["lighting"] = "Controlled map-flat ambient (.5,.49,.45) plus one recorded directional light; not full source-scene/weather lighting",
                ["scope"] = "Exact accepted part versus explicit candidate; real overlapping saved ground/road chunks, same borrowed saved material and prefab TRS. All other architecture excluded." };
            Scene preview = default;
            var pins = new Dictionary<string, string>(StringComparer.Ordinal);
            var imports = new Dictionary<string, string>(StringComparer.Ordinal);
            var materials = new Dictionary<Material, string>();
            Dictionary<string, JObject> materialSpecifications = null;
            Dictionary<string, string> sourcePins = null;
            var boundMaterials = new HashSet<string>(StringComparer.Ordinal);
            Scene originalActive = SceneManager.GetActiveScene();
            var originalScenes = Enumerable.Range(0, SceneManager.sceneCount).Select(SceneManager.GetSceneAt)
                .Select(scene => (scene, loaded: scene.isLoaded, dirty: scene.isDirty)).ToArray();
            var selection = Selection.objects;
            AmbientMode ambientMode = RenderSettings.ambientMode; Color ambient = RenderSettings.ambientLight;
            bool fog = RenderSettings.fog; bool asyncShaders = ShaderUtil.allowAsyncCompilation;
            bool lightingOverride = false;
            Exception failure = null;
            void Save() => File.WriteAllText(CurrentReportPath, report.ToString() + "\n");
            void Pin(string path, string expected = null)
            {
                Need(File.Exists(path), "Missing pinned file: " + path); string actual = Sha(path);
                if (expected != null) Need(Hash(expected) && actual == expected, "Pinned SHA differs: " + path);
                if (pins.TryGetValue(path, out string prior)) Need(prior == actual, "Input changed between uses: " + path);
                else pins.Add(path, actual);
            }
            void Asset(string path)
            {
                Need(path != null && path.StartsWith("Assets/", StringComparison.Ordinal) && !path.Contains(".."), "Expected a saved asset path");
                Pin(path); Pin(path + ".meta");
                string value = AssetDatabase.GetAssetDependencyHash(path).ToString();
                if (imports.TryGetValue(path, out string prior)) Need(prior == value, "Import changed between uses: " + path);
                else imports.Add(path, value);
            }
            void MaterialDependencies(string materialPath)
            {
                if (!boundMaterials.Add(materialPath)) return;
                foreach (string dependency in AssetDatabase.GetDependencies(materialPath, true))
                {
                    if (dependency == materialPath) continue;
                    string physical = dependency;
                    if (dependency.StartsWith("Packages/", StringComparison.Ordinal))
                    {
                        var package = UnityEditor.PackageManager.PackageInfo.FindForAssetPath(dependency);
                        Need(package != null, "Cannot resolve saved shader package dependency: " + dependency);
                        physical = Path.Combine(package.resolvedPath, dependency.Substring(package.assetPath.Length).TrimStart('/', '\\'));
                    }
                    else if (!dependency.StartsWith("Assets/", StringComparison.Ordinal))
                    {
                        Need(dependency == "Resources/unity_builtin_extra" || dependency == "Library/unity default resources",
                            "Unsupported non-file material dependency: " + dependency);
                        continue; // Engine built-ins are not project asset files; no project-object origin claim.
                    }
                    foreach (string file in new[] { physical, physical + ".meta" })
                    {
                        Need(sourcePins.TryGetValue(Path.GetFullPath(file), out string expected), "Material dependency absent from accepted source pins: " + dependency);
                        Pin(file, expected);
                    }
                }
            }
            GameObject InstantiateRow(JObject row, Transform parent)
            {
                string meshPath = row.Value<string>("meshPath"), prefabPath = row.Value<string>("prefabPath");
                Pin(meshPath, row.Value<string>("meshSHA256")); Pin(meshPath + ".meta", row.Value<string>("meshMetaSHA256"));
                Pin(prefabPath, row.Value<string>("prefabSHA256")); Pin(prefabPath + ".meta", row.Value<string>("prefabMetaSHA256"));
                string materialPath = row.Value<string>("materialPath");
                Need(materialSpecifications != null && materialSpecifications.TryGetValue(materialPath, out _), "Material is absent from accepted recipe");
                JObject materialSpec = materialSpecifications[materialPath];
                Pin(materialPath, materialSpec.Value<string>("sha256")); Pin(materialPath + ".meta", materialSpec.Value<string>("metaSHA256"));
                Asset(meshPath); Asset(prefabPath); Asset(materialPath);
                Need(imports[meshPath] == row.Value<string>("meshImportHash") && imports[prefabPath] == row.Value<string>("prefabImportHash"), "Accepted import identity changed");
                Need(imports[materialPath] == materialSpec.Value<string>("importHash"), "Accepted material dependency/import identity changed");
                MaterialDependencies(materialPath);
                var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath); Need(prefab != null, "Missing accepted prefab");
                Need(prefab.GetComponentsInChildren<Component>(true).All(c => c is Transform || c is MeshFilter || c is MeshRenderer), "Unexpected prefab behavior");
                var instance = (GameObject)PrefabUtility.InstantiatePrefab(prefab, preview); instance.transform.SetParent(parent, false);
                var filters = instance.GetComponentsInChildren<MeshFilter>(true); var renderers = instance.GetComponentsInChildren<MeshRenderer>(true);
                Need(filters.Length == 1 && renderers.Length == 1 && filters[0].gameObject == renderers[0].gameObject
                    && filters[0].sharedMesh == AssetDatabase.LoadAssetAtPath<Mesh>(meshPath), "Accepted render leaf identity changed");
                Need(renderers[0].sharedMaterials.Length == 1 && renderers[0].sharedMaterial == AssetDatabase.LoadAssetAtPath<Material>(row.Value<string>("materialPath")), "Accepted material differs");
                foreach (var node in instance.GetComponentsInChildren<Transform>(true)) node.gameObject.layer = Layer;
                foreach (var material in renderers[0].sharedMaterials)
                {
                    Need(material != null && !EditorUtility.IsDirty(material), "Missing or dirty source material");
                    if (!materials.ContainsKey(material)) materials.Add(material, EditorJsonUtility.ToJson(material));
                }
                return instance;
            }
            try
            {
                Pin(RecipePath, RecipeSha); var recipe = JObject.Parse(File.ReadAllText(RecipePath));
                Need(recipe.Value<string>("status") == "EXACT_NEAR_OFFLINE_PROOF_ONLY_NOT_RUNTIME_CATALOG", "Unexpected near recipe");
                materialSpecifications = ((JArray)recipe["sharedMaterialDerivatives"]).OfType<JObject>()
                    .ToDictionary(row => row.Value<string>("path"), StringComparer.Ordinal);
                sourcePins = ((JArray)recipe["sourceInputs"]).OfType<JObject>()
                    .ToDictionary(row => Path.GetFullPath(row.Value<string>("path")), row => row.Value<string>("sha256"), StringComparer.OrdinalIgnoreCase);
                Need(Application.unityVersion == "6000.5.8f1", "Accepted engine/built-in shader version differs");
                Asset(AssetDatabase.GetAssetPath(pipeline));
                var rows = ((JArray)recipe["near"]).OfType<JObject>().ToArray();
                var near = rows.Single(row => row.Value<string>("key") == PartKey); var spec = (JObject)near["specificationWithoutTargetBundle"];
                Need(spec.Value<string>("ZoneId") == "z_10_07" && spec.Value<int>("FirstTriangle") == 0 && spec.Value<int>("TriangleCount") == 8192,
                    "Source part scope changed");
                Need(candidatePath != null && candidatePath.StartsWith("Assets/Art/Kromka/", StringComparison.Ordinal) && !candidatePath.Contains(".."), "Explicit candidate asset required");
                Need(!string.IsNullOrEmpty(candidateReportPath), "Explicit candidate provenance report required");
                Pin(candidatePath, candidateSha); Asset(candidatePath); Pin(candidateReportPath, candidateReportSha);
                report["nearRecipe"] = new JObject { ["path"] = RecipePath, ["sha256"] = RecipeSha };
                report["candidate"] = new JObject { ["path"] = candidatePath, ["sha256"] = candidateSha,
                    ["provenanceReport"] = candidateReportPath, ["provenanceReportSHA256"] = candidateReportSha,
                    ["provenanceSemanticAcceptanceDelegatedToRoot"] = true };
                report["sourcePart"] = near.DeepClone(); Save();
                var mesh = AssetDatabase.LoadAssetAtPath<Mesh>(candidatePath);
                Need(mesh != null && mesh.subMeshCount == 1 && mesh.GetTopology(0) == MeshTopology.Triangles && mesh.vertexCount > 0, "Invalid static candidate mesh");
                preview = EditorSceneManager.NewPreviewScene(); Need(preview.IsValid() && preview.isLoaded, "Preview scene unavailable");
                lightingOverride = Unsupported.SetOverrideLightingSettings(preview); Need(lightingOverride, "Could not isolate owned preview lighting settings");
                GameObject Root(string name) { var go = new GameObject(name); SceneManager.MoveGameObjectToScene(go, preview); return go; }
                var context = Root("Actual accepted ground context");
                var exactRoot = Root("Exact part variant"); exactRoot.SetActive(false);
                var trialRoot = Root("Candidate part variant"); trialRoot.SetActive(false);
                var exact = InstantiateRow(near, exactRoot.transform); var trial = InstantiateRow(near, trialRoot.transform);
                MeshRenderer exactRenderer = exact.GetComponentInChildren<MeshRenderer>(true), trialRenderer = trial.GetComponentInChildren<MeshRenderer>(true);
                Need(exactRenderer.sharedMaterial == trialRenderer.sharedMaterial, "A/B must use the exact same shared material object");
                trial.GetComponentInChildren<MeshFilter>(true).sharedMesh = mesh;
                exactRoot.SetActive(true); trialRoot.SetActive(true);
                // Saved Mesh.bounds intentionally preserves the WHOLE original source for probe context.
                // Camera/ground selection instead uses the accepted source-part extrema in the identity map frame.
                Bounds target = ReadBounds(spec); Need(target.size.sqrMagnitude > 0, "Empty source-part bounds");
                float radius = target.extents.magnitude;
                var region = new Bounds(target.center, target.size); region.Expand(Vector3.one * radius * 24f);
                var baseNames = new HashSet<string>(((JArray)recipe["sourceRows"]).OfType<JObject>()
                    .Where(row => row.Value<string>("zoneId") == "z_10_07" && row.Value<string>("kind") == "base").Select(row => row.Value<string>("mesh")), StringComparer.Ordinal);
                var contextRows = rows.Where(row => { var item = (JObject)row["specificationWithoutTargetBundle"];
                    return item.Value<string>("ZoneId") == "z_10_07" && baseNames.Contains(item.Value<string>("SourceMeshName")) && OverlapXZ(region, ReadBounds(item)); }).ToArray();
                long raw = contextRows.Sum(row => row["specificationWithoutTargetBundle"].Value<long>("RawGeometryBytes"));
                Need(contextRows.Length > 0 && raw <= ContextRawCap, "Ground context exceeds explicit32MiB raw cap or is absent");
                foreach (var row in contextRows) InstantiateRow(row, context.transform);
                report["context"] = new JObject { ["partKeys"] = new JArray(contextRows.Select(row => row.Value<string>("key"))),
                    ["rawBytes"] = raw, ["rawCapBytes"] = ContextRawCap, ["selection"] = "All same-zone saved base chunks whose conservative XZ bounds intersect source-part bounds expanded24r; outside-region terrain/other architecture not claimed" };
                report["meshFingerprintExact"] = RoaWorldMapWebGlSceneBudget.ExactGeometryFingerprint(exact.GetComponentInChildren<MeshFilter>(true).sharedMesh);
                report["meshFingerprintCandidate"] = RoaWorldMapWebGlSceneBudget.ExactGeometryFingerprint(mesh);
                report["acceptedSourcePartMapBounds"] = BoundsJson(target);
                report["exactNativeRendererBounds"] = BoundsJson(exactRenderer.bounds); report["candidateNativeRendererBounds"] = BoundsJson(trialRenderer.bounds);
                report["exactNativeMatrix"] = new JArray(Matrix(exactRenderer.localToWorldMatrix));
                report["candidateNativeMatrix"] = new JArray(Matrix(trialRenderer.localToWorldMatrix));
                Need(Matrix(exactRenderer.localToWorldMatrix).SequenceEqual(Matrix(trialRenderer.localToWorldMatrix)), "A/B transform differs");
                report["probeContext"] = new JObject { ["lightProbeUsage"] = exactRenderer.lightProbeUsage.ToString(),
                    ["reflectionProbeUsage"] = exactRenderer.reflectionProbeUsage.ToString(), ["nullProbeAnchor"] = exactRenderer.probeAnchor == null,
                    ["boundsMayChangeProbeSample"] = true, ["automaticSHOrReflectionEquivalenceClaimed"] = false };
                var cameraGo = Root("Diagnostic part camera"); var camera = cameraGo.AddComponent<Camera>();
                camera.enabled = false; camera.scene = preview; camera.cullingMask = 1 << Layer; camera.fieldOfView = 40f;
                camera.clearFlags = CameraClearFlags.SolidColor; camera.backgroundColor = new Color(.035f, .04f, .035f, 1);
                camera.allowDynamicResolution = false; camera.allowMSAA = false; camera.allowHDR = false;
                var lightGo = Root("Controlled directional light"); var light = lightGo.AddComponent<Light>(); light.type = LightType.Directional;
                light.intensity = 1.15f; light.color = Color.white; light.cullingMask = 1 << Layer; light.shadows = LightShadows.None;
                lightGo.transform.rotation = Quaternion.Euler(50f, -30f, 0f);
                RenderSettings.fog = false; RenderSettings.ambientMode = AmbientMode.Flat; RenderSettings.ambientLight = new Color(.5f, .49f, .45f, 1f);
                ShaderUtil.allowAsyncCompilation = false; Save();
                foreach (var size in new[] { new Vector2Int(1920, 1080), new Vector2Int(1280, 720) })
                foreach (float pitch in new[] { 90f, 56f, 30f }) foreach (float yaw in new[] { 0f, 90f, 180f, 270f })
                {
                    float half = Mathf.Min(20f * Mathf.Deg2Rad, Mathf.Atan(Mathf.Tan(20f * Mathf.Deg2Rad) * size.x / size.y));
                    float fitted = radius / Mathf.Sin(half) * 1.2f;
                    foreach (float distance in new[] { fitted, Mathf.Max(2.5f, fitted) }.Distinct())
                    {
                    bool detailFit = Bits(distance) == Bits(fitted);
                    var rotation = Quaternion.Euler(pitch, yaw, 0f); camera.aspect = (float)size.x / size.y;
                    camera.nearClipPlane = detailFit ? Mathf.Max(.00001f, Mathf.Min(.05f, distance - radius) * .1f) : .05f;
                    camera.farClipPlane = detailFit ? distance + radius * 30f : 400f;
                    camera.transform.SetPositionAndRotation(target.center - rotation * Vector3.forward * distance, rotation);
                    string pose = size.x + "x" + size.y + "-pitch" + pitch + "-yaw" + yaw + (detailFit ? "-detail" : "-closest-game-distance");
                    foreach (bool candidate in new[] { false, true })
                    {
                        exactRoot.SetActive(!candidate); trialRoot.SetActive(candidate);
                        string file = folder + "/" + pose + (candidate ? "-candidate.png" : "-exact.png");
                        Capture(camera, file, size.x, size.y);
                        ((JArray)report["images"]).Add(new JObject { ["path"] = file, ["sha256"] = Sha(file), ["candidate"] = candidate,
                            ["width"] = size.x, ["height"] = size.y, ["pitch"] = pitch, ["yaw"] = yaw, ["distance"] = distance,
                            ["cameraFitToActualPart"] = detailFit, ["productionMinDistanceRespected"] = distance >= 2.5f,
                            ["fullGameFrustumGroundContextClaimed"] = false,
                            ["exactTopIsDiagnosticOutsideMaxPitch86"] = pitch == 90f });
                    }
                    Save();
                    }
                }
                report["status"] = "CAPTURED_NOT_VISUALLY_ACCEPTED";
            }
            catch (Exception error) { failure = error; report["status"] = "FAIL"; report["error"] = error.ToString(); }
            finally
            {
                try
                {
                    try { if (lightingOverride) { Unsupported.RestoreOverrideLightingSettings(); lightingOverride = false; } }
                    finally
                    {
                        try { if (preview.IsValid()) EditorSceneManager.ClosePreviewScene(preview); }
                        finally { ShaderUtil.allowAsyncCompilation = asyncShaders; Selection.objects = selection; }
                    }
                    Need(RenderSettings.ambientMode == ambientMode && ColorBits(RenderSettings.ambientLight).SequenceEqual(ColorBits(ambient)) && RenderSettings.fog == fog, "Original lighting state changed");
                    Need(Selection.objects.SequenceEqual(selection), "Original selection changed");
                    Need(originalScenes.Length == SceneManager.sceneCount && originalScenes.All(s => s.scene.IsValid() && s.scene.isLoaded == s.loaded && s.scene.isDirty == s.dirty), "Original scene state changed");
                    Need(!originalActive.IsValid() || SceneManager.GetActiveScene() == originalActive, "Original active scene changed");
                    foreach (var pair in pins) Need(File.Exists(pair.Key) && Sha(pair.Key) == pair.Value, "Pinned bytes changed: " + pair.Key);
                    foreach (var pair in imports) Need(AssetDatabase.GetAssetDependencyHash(pair.Key).ToString() == pair.Value, "Pinned import changed: " + pair.Key);
                    report["materialLiveSerializationChanges"] = new JArray(materials.Where(pair => pair.Key == null || EditorJsonUtility.ToJson(pair.Key) != pair.Value)
                        .Select(pair => new JObject { ["path"] = pair.Key != null ? AssetDatabase.GetAssetPath(pair.Key) : null, ["unityNull"] = pair.Key == null }));
                    report["savedInputBytesAndImportsUnchanged"] = true; report["ownedPreviewClosed"] = !preview.IsValid() || !preview.isLoaded;
                    report["cleanup"] = true;
                }
                catch (Exception cleanup) { report["cleanup"] = false; report["cleanupError"] = cleanup.ToString(); report["status"] = "FAIL"; failure = failure == null ? cleanup : new AggregateException(failure, cleanup); }
                report["pins"] = new JArray(pins.Select(pair => new JObject { ["path"] = pair.Key, ["sha256"] = pair.Value }));
                report["completedUtc"] = DateTime.UtcNow.ToString("O"); Save();
            }
            if (failure != null) throw new InvalidOperationException("One-part visual trial failed; see " + CurrentReportPath, failure);
            return CurrentReportPath;
        }
        static void Capture(Camera camera, string path, int width, int height)
        {
            RenderTexture old = RenderTexture.active; var target = new RenderTexture(width, height, 24, RenderTextureFormat.ARGB32) { useDynamicScale = false, antiAliasing = 1 };
            Texture2D pixels = null;
            try
            {
                Need(target.Create(), "Cannot create native render target"); camera.targetTexture = target;
                var request = new UniversalRenderPipeline.SingleCameraRequest { destination = target };
                Need(RenderPipeline.SupportsRenderRequest(camera, request), "Actual URP single-camera render request unavailable");
                RenderPipeline.SubmitRenderRequest(camera, request);
                Need(camera.pixelWidth == width && camera.pixelHeight == height && camera.scaledPixelWidth == width && camera.scaledPixelHeight == height, "Capture is not100percent native pixel size");
                RenderTexture.active = target; pixels = new Texture2D(width, height, TextureFormat.RGB24, false);
                pixels.ReadPixels(new Rect(0, 0, width, height), 0, 0); pixels.Apply(false, false); File.WriteAllBytes(path, pixels.EncodeToPNG());
            }
            finally { camera.targetTexture = null; RenderTexture.active = old; if (pixels != null) Object.DestroyImmediate(pixels); target.Release(); Object.DestroyImmediate(target); }
        }
        static Bounds ReadBounds(JObject specification)
        { var b = specification["MapBounds"].Values<float>().ToArray(); Need(b.Length == 6, "Invalid saved bounds"); return new Bounds(new Vector3(b[0], b[1], b[2]), new Vector3(b[3], b[4], b[5]) * 2f); }
        static bool OverlapXZ(Bounds a, Bounds b) => a.min.x <= b.max.x && a.max.x >= b.min.x && a.min.z <= b.max.z && a.max.z >= b.min.z;
        static JObject BoundsJson(Bounds b) => new JObject { ["center"] = new JArray(b.center.x, b.center.y, b.center.z), ["extents"] = new JArray(b.extents.x, b.extents.y, b.extents.z) };
        static int[] Matrix(Matrix4x4 m) => Enumerable.Range(0, 16).Select(i => Bits(m[i])).ToArray();
        static int[] ColorBits(Color value) => new[] { Bits(value.r), Bits(value.g), Bits(value.b), Bits(value.a) };
        static int Bits(float value) => BitConverter.SingleToInt32Bits(value);
        static bool Hash(string value) => value != null && value.Length == 64 && value.All(c => c >= '0' && c <= '9' || c >= 'a' && c <= 'f');
        static string Sha(string path) { using var stream = File.OpenRead(path); using var sha = SHA256.Create(); return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "").ToLowerInvariant(); }
        static void Need(bool value, string text) { if (!value) throw new InvalidOperationException("One-part visual trial: " + text); }
    }
}
#endif
