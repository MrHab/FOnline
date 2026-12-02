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
    public static class RoaPreparedGroundLodVisualTrial
    {
        const string RecipePath = "Assets/Art/Kromka/PreparedArchitecture/6352d71dbe124b348b73ab6fac965820/near-foundation.json";
        const string RecipeSha = "468863fa5899318f108880d27b7368f6be4678345462d96a4e30c613e8c8d73e";
        static readonly string[] Zones = { "z_10_07", "z_15_10" };
        const long ContextRawCap = 128L * 1024 * 1024;
        const int Layer = 30;
        public static string CurrentReportPath { get; private set; }
        static bool _awaitingGround;
        public static void RunImportAndCapture()
        {
            Need(Application.isBatchMode && !_awaitingGround, "RunImportAndCapture requires an owned idle batch");
            _awaitingGround = true;
            EditorApplication.update += GroundUpdate; EditorApplication.quitting += GroundInterrupted;
            AssemblyReloadEvents.beforeAssemblyReload += GroundInterrupted;
            try { RoaPreparedGroundIndexLodNativeProbe.Begin(RoaPreparedGroundIndexLodNativeProbe.DefaultRecipe, RoaPreparedGroundIndexLodNativeProbe.DefaultRecipeSHA256, false); }
            catch (Exception error) { DetachGround(); Debug.LogException(error); EditorApplication.Exit(2); }
        }
        static void DetachGround()
        {
            _awaitingGround = false;
            EditorApplication.update -= GroundUpdate; EditorApplication.quitting -= GroundInterrupted;
            AssemblyReloadEvents.beforeAssemblyReload -= GroundInterrupted;
        }
        static void GroundInterrupted()
        { if (_awaitingGround) { DetachGround(); Debug.LogError("Owned bulk capture continuation interrupted before completion"); } }
        static void GroundUpdate()
        {
            if (!_awaitingGround || RoaPreparedGroundIndexLodNativeProbe.IsRunning) return;
            DetachGround();
            try
            {
                Need(RoaPreparedGroundIndexLodNativeProbe.LastSucceeded, "Bulk derivation failed; capture cannot start");
                string path = RoaPreparedGroundIndexLodNativeProbe.CurrentReportPath;
                Execute(Environment.GetEnvironmentVariable("ROA_BULK_FRONT_REPORT"), Environment.GetEnvironmentVariable("ROA_BULK_FRONT_REPORT_SHA256"), path, Sha(path)); EditorApplication.Exit(0);
            }
            catch (Exception error) { Debug.LogException(error); EditorApplication.Exit(2); }
        }
        public static void Run()
        {
            Need(Application.isBatchMode, "Run requires an owned batch");
            try
            {
                Execute(Environment.GetEnvironmentVariable("ROA_BULK_FRONT_REPORT"), Environment.GetEnvironmentVariable("ROA_BULK_FRONT_REPORT_SHA256"), Environment.GetEnvironmentVariable("ROA_GROUND_INDEX_NATIVE_REPORT"), Environment.GetEnvironmentVariable("ROA_GROUND_INDEX_NATIVE_REPORT_SHA256"));
                EditorApplication.Exit(0);
            }
            catch (Exception error) { Debug.LogException(error); EditorApplication.Exit(2); }
        }
        public static string Execute(string bulkReportPath, string bulkReportSHA256, string groundReportPath, string groundReportSHA256)
        {
            Need(!Application.isPlaying && !BuildPipeline.isBuildingPlayer, "Edit-mode only, no build");
            Need(SystemInfo.graphicsDeviceType == GraphicsDeviceType.Direct3D11, "Actual native D3D11 graphics required; no headless or WebGL claim");
            var pipeline = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
            Need(pipeline != null && Bits(pipeline.renderScale) == Bits(1f), "Existing URP renderScale must already equal1; the probe does not change it");
            string id = Guid.NewGuid().ToString("N");
            string folder = "Logs/game-quality-goal/ground-lod-visual-trial-" + id;
            Directory.CreateDirectory(folder); CurrentReportPath = folder + "/report.json";
            var report = new JObject { ["schema"] = "roa.groundLodVisualTrial.v1", ["status"] = "RUNNING", ["expectedRetainingParts"] = 311,
                ["startedUtc"] = DateTime.UtcNow.ToString("O"), ["renderScale"] = pipeline.renderScale,
                ["graphicsDeviceType"] = SystemInfo.graphicsDeviceType.ToString(), ["graphicsDeviceName"] = SystemInfo.graphicsDeviceName,
                ["images"] = new JArray(), ["geometryCertificateAcceptedByThisProbe"] = false,
                ["gameCameraOrFullSceneOrWebGlOrFpsAccepted"] = false, ["sourceModelsResized"] = false,
                ["lighting"] = "Controlled map-flat ambient (.5,.49,.45) plus one recorded directional light; not full source-scene/weather lighting",
                ["scope"] = "Original311 retaining plus315 exact base parts versus packed-normal retaining311 and294 index-only ground candidates with21 roads exact. Two zones separately, same100percent104-pose rig/materials/TRS; other27 architecture sources excluded. This combined comparison does not attribute all pixel deltas solely to ground." };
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
                        physical = Path.Combine(package.resolvedPath, dependency.Substring(package.assetPath.Length).TrimStart('/', (char)92));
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
                Need(Application.unityVersion == "6000.5.8f1" && EditorUserBuildSettings.activeBuildTarget == BuildTarget.StandaloneWindows64,
                    "Accepted Win64 source/import profile and engine required");
                Need(bulkReportPath != null && bulkReportPath.StartsWith("Logs/game-quality-goal/", StringComparison.Ordinal)
                    && bulkReportPath.IndexOfAny(new[] { (char)92, (char)58, (char)0, (char)13, (char)10 }) < 0 && !bulkReportPath.Contains(".."), "Explicit local bulk provenance required");
                Pin(bulkReportPath, bulkReportSHA256); var bulk = JObject.Parse(File.ReadAllText(bulkReportPath));
                Need(bulk.Value<string>("schema") == "roa.packedNormalRetainingBulk.v1"
                    && bulk.Value<string>("status") == "PASS_311_PACKED_NORMAL_RETAINING_FRONTSKIN_OFFLINE_ONLY"
                    && bulk.Value<int>("completedParts") == 311 && bulk.Value<int>("expectedParts") == 311
                    && bulk.Value<long>("packedRawBytes") == 17186472 && bulk.Value<bool>("cleanupVerified")
                    && bulk.Value<bool>("sourceAndNearInputsUnchanged") && bulk.Value<int>("ownedImportPauseDepth") == 0
                    && !bulk.Value<bool>("stopFailed") && !bulk.Value<bool>("farReady") && !bulk.Value<bool>("runtime96MiBBudgetAccepted"),
                    "Only complete source-bound bulk311 trial authority is supported");
                Need(bulk.Value<string>("nearRecipePath") == RecipePath && bulk.Value<string>("nearRecipeSHA256") == RecipeSha, "Bulk near authority differs");
                Pin(RecipePath, RecipeSha); var recipe = JObject.Parse(File.ReadAllText(RecipePath));
                Need(recipe.Value<string>("status") == "EXACT_NEAR_OFFLINE_PROOF_ONLY_NOT_RUNTIME_CATALOG"
                    && recipe.Value<string>("producerFingerprint") == bulk.Value<string>("producerFingerprint")
                    && recipe.Value<bool>("allExpandedRecordsAndFreshGuidDiskImportsVerified")
                    && recipe.Value<bool>("nativeRelativeTrsBoundsAndProbeContextVerified"), "Near geometry authority differs");
                materialSpecifications = ((JArray)recipe["sharedMaterialDerivatives"]).OfType<JObject>()
                    .ToDictionary(row => row.Value<string>("path"), StringComparer.Ordinal);
                sourcePins = ((JArray)recipe["sourceInputs"]).OfType<JObject>()
                    .ToDictionary(row => Path.GetFullPath(row.Value<string>("path")), row => row.Value<string>("sha256"), StringComparer.OrdinalIgnoreCase);
                foreach (var pin in sourcePins.Where(pair => pair.Key.EndsWith(".cs", StringComparison.Ordinal) || pair.Key.EndsWith(".cs.meta", StringComparison.Ordinal))) Pin(pin.Key, pin.Value);
                const string self = "Assets/Editor/RoaPreparedGroundLodVisualTrial.cs"; Asset(self);
                Asset(AssetDatabase.GetAssetPath(pipeline));
                var rows = ((JArray)recipe["near"]).OfType<JObject>().ToArray();
                Need(rows.Length == 721 && rows.Select(row => row.Value<string>("key")).Distinct(StringComparer.Ordinal).Count() == 721, "Near recipe721 changed");
                var byKey = rows.ToDictionary(row => row.Value<string>("key"), StringComparer.Ordinal);
                var parts = ((JArray)bulk["parts"]).OfType<JObject>().OrderBy(row => row.Value<string>("nearKey"), StringComparer.Ordinal).ToArray();
                Need(parts.Length == 311 && parts.Select(row => row.Value<string>("nearKey")).Distinct(StringComparer.Ordinal).Count() == 311, "Bulk parts duplicate/incomplete");
                string[] sourceGuids = { "cf29aaf903138884e9b02756d2f82f4a", "acf4fe1be6ebd234ba989ae2dacc9339" };
                string[] sourceIds = { "4525227063053564894", "5639995187936872970" }; int[] sourceCounts = { 141, 170 };
                var requiredKeys = new HashSet<string>(StringComparer.Ordinal);
                for (int i = 0; i < Zones.Length; i++)
                {
                    var required = rows.Where(row => (string)row["specificationWithoutTargetBundle"]["SourceGuid"] == sourceGuids[i]
                        && (string)row["specificationWithoutTargetBundle"]["SourceLocalId"] == sourceIds[i]
                        && (string)row["specificationWithoutTargetBundle"]["ZoneId"] == Zones[i]).ToArray();
                    Need(required.Length == sourceCounts[i], "Exact two retaining tuple extent changed");
                    foreach (var row in required) Need(requiredKeys.Add(row.Value<string>("key")), "Duplicate required retaining key");
                }
                Need(requiredKeys.SetEquals(parts.Select(row => row.Value<string>("nearKey"))), "Bulk manifest does not cover exact311 source parts");
                string candidateRoot = bulk.Value<string>("assetsRoot");
                Need(candidateRoot != null && candidateRoot.StartsWith("Assets/Art/Kromka/PreparedPackedNormalRetainingBulk/", StringComparison.Ordinal)
                    && !candidateRoot.Contains("..") && AssetDatabase.AssetPathToGUID(candidateRoot) == bulk.Value<string>("assetsRootGuid"), "Bulk output owner changed");
                foreach (var part in parts)
                {
                    var near = byKey[part.Value<string>("nearKey")];
                    Need(JToken.DeepEquals(part["specificationWithoutTargetBundle"], near["specificationWithoutTargetBundle"])
                        && part.Value<string>("nearMeshPath") == near.Value<string>("meshPath") && part.Value<string>("nearMeshSHA256") == near.Value<string>("meshSHA256")
                        && part.Value<string>("nearPrefabPath") == near.Value<string>("prefabPath") && part.Value<string>("materialPath") == near.Value<string>("materialPath"), "Bulk near linkage changed");
                    string candidate = part.Value<string>("candidatePath");
                    Need(candidate != null && candidate.StartsWith(candidateRoot + "/Meshes/", StringComparison.Ordinal) && !candidate.Contains(".."), "Foreign bulk candidate");
                    Pin(candidate, part.Value<string>("candidateSHA256")); Pin(candidate + ".meta", part.Value<string>("candidateMetaSHA256")); Asset(candidate);
                    Need(imports[candidate] == part.Value<string>("candidateImportHash"), "Bulk candidate native import changed");
                    Pin(part.Value<string>("mappingPath"), part.Value<string>("mappingSHA256"));
                }
                var baseTuples = new HashSet<string>(((JArray)recipe["sourceRows"]).OfType<JObject>().Where(row => row.Value<string>("kind") == "base")
                    .Select(row => row.Value<string>("sourceGuid") + "/" + row.Value<string>("sourceLocalId")), StringComparer.Ordinal);
                var contextRows = rows.Where(row => { var s = row["specificationWithoutTargetBundle"]; return baseTuples.Contains((string)s["SourceGuid"] + "/" + (string)s["SourceLocalId"]); }).ToArray();
                long contextRaw = contextRows.Sum(row => row["specificationWithoutTargetBundle"].Value<long>("RawGeometryBytes"));
                Need(contextRows.Length == 315 && contextRaw == 64342258 && contextRaw <= ContextRawCap, "Complete saved base context315 or128MiB cap changed");
                Need(groundReportPath != null && groundReportPath.StartsWith("Logs/game-quality-goal/", StringComparison.Ordinal)
                    && !groundReportPath.Contains("..") && groundReportPath.IndexOfAny(new[] { (char)92, (char)58, (char)0, (char)13, (char)10 }) < 0, "Explicit local native ground authority required");
                Pin(groundReportPath, groundReportSHA256); var groundProof = JObject.Parse(File.ReadAllText(groundReportPath));
                Need(groundProof.Value<string>("schema") == "roa.groundIndexLodNative.v1" && groundProof.Value<string>("status") == "PASS_294_GROUND_INDEX_LOD_SAVED_NATIVE_BYTES_ONLY"
                    && groundProof.Value<int>("completedParts") == 294 && groundProof.Value<int>("expectedParts") == 294 && groundProof.Value<long>("rawBytes") == 14745250
                    && groundProof.Value<bool>("cleanupVerified") && groundProof.Value<bool>("sourceInputsUnchanged") && groundProof.Value<int>("ownedImportPauseDepth") == 0
                    && !groundProof.Value<bool>("stopFailed") && groundProof.Value<string>("nearRecipePath") == RecipePath && groundProof.Value<string>("nearRecipeSHA256") == RecipeSha
                    && groundProof.Value<string>("producerFingerprint") == recipe.Value<string>("producerFingerprint"), "Complete native ground294 authority required");
                var requiredGround = contextRows.Where(row => ((string)row["specificationWithoutTargetBundle"]["SourceMeshName"]).StartsWith("WorldSectorGround_", StringComparison.Ordinal)).ToArray();
                var groundByKey = ((JArray)groundProof["parts"]).OfType<JObject>().ToDictionary(row => row.Value<string>("nearKey"), StringComparer.Ordinal);
                Need(requiredGround.Length == 294 && groundByKey.Count == 294 && groundByKey.Keys.OrderBy(k => k, StringComparer.Ordinal).SequenceEqual(requiredGround.Select(row => row.Value<string>("key")).OrderBy(k => k, StringComparer.Ordinal)), "Exact ground294 source coverage differs");
                string groundRoot = groundProof.Value<string>("assetsRoot");
                Need(groundRoot != null && groundRoot.StartsWith("Assets/Art/Kromka/PreparedGroundIndexLodTrials/", StringComparison.Ordinal) && !groundRoot.Contains("..")
                    && AssetDatabase.AssetPathToGUID(groundRoot) == groundProof.Value<string>("assetsRootGuid"), "Ground output ownership changed");
                foreach (var part in groundByKey.Values)
                {
                    var near = byKey[part.Value<string>("nearKey")];
                    Need(JToken.DeepEquals(part["specificationWithoutTargetBundle"], near["specificationWithoutTargetBundle"]) && part.Value<string>("nearMeshPath") == near.Value<string>("meshPath")
                        && part.Value<string>("nearMeshSHA256") == near.Value<string>("meshSHA256") && part.Value<string>("nearPrefabPath") == near.Value<string>("prefabPath")
                        && part.Value<string>("materialPath") == near.Value<string>("materialPath") && part.Value<bool>("nativeOriginalFull32ByteRecordsAndOutputIndicesExact")
                        && part.Value<bool>("sourceWholeAndSubmeshBoundsBitsExact"), "Native ground linkage/readback changed");
                    string candidate = part.Value<string>("candidatePath"); Need(candidate == groundRoot + "/Meshes/" + part.Value<string>("nearKey") + ".asset", "Foreign ground candidate");
                    Pin(candidate, part.Value<string>("candidateSHA256")); Pin(candidate + ".meta", part.Value<string>("candidateMetaSHA256")); Asset(candidate);
                    Need(imports[candidate] == part.Value<string>("candidateImportHash"), "Ground native import changed");
                }
                report["groundAuthority"] = new JObject { ["path"] = groundReportPath, ["sha256"] = groundReportSHA256, ["candidateRoot"] = groundRoot,
                    ["candidateGroundRawBytes"] = 14745250, ["originalGroundNearRawBytes"] = 54395806, ["groundParts"] = 294, ["roadPartsRemainExact"] = 21,
                    ["continuousOrPixelErrorCertificateAccepted"] = false, ["combinedRetainingAndGroundTrial"] = true };
                var renderedGround = new HashSet<string>(StringComparer.Ordinal);
                report["bulkAuthority"] = new JObject { ["path"] = bulkReportPath, ["sha256"] = bulkReportSHA256,
                    ["candidateRoot"] = candidateRoot, ["packedRawBytes"] = bulk["packedRawBytes"].DeepClone(), ["geometrySemanticAcceptanceDelegatedToRoot"] = true };
                report["nearRecipe"] = new JObject { ["path"] = RecipePath, ["sha256"] = RecipeSha };
                report["context"] = new JObject { ["partCount"] = contextRows.Length, ["rawBytes"] = contextRaw, ["rawCapBytes"] = ContextRawCap,
                    ["partKeys"] = new JArray(contextRows.Select(row => row.Value<string>("key"))), ["allOtherArchitectureExcluded"] = true };
                var zoneReports = new JArray(); report["zones"] = zoneReports; var rendered = new HashSet<string>(StringComparer.Ordinal); Save();
                preview = EditorSceneManager.NewPreviewScene(); Need(preview.IsValid() && preview.isLoaded, "Preview scene unavailable");
                lightingOverride = Unsupported.SetOverrideLightingSettings(preview); Need(lightingOverride, "Could not isolate owned preview lighting");
                GameObject Root(string name) { var go = new GameObject(name); SceneManager.MoveGameObjectToScene(go, preview); return go; }
                var cameraGo = Root("Controlled two-zone camera"); var camera = cameraGo.AddComponent<Camera>();
                camera.enabled = false; camera.scene = preview; camera.cullingMask = 1 << Layer; camera.fieldOfView = 40f;
                camera.clearFlags = CameraClearFlags.SolidColor; camera.backgroundColor = new Color(.035f, .04f, .035f, 1);
                camera.allowDynamicResolution = false; camera.allowMSAA = false; camera.allowHDR = false;
                var lightGo = Root("Controlled directional light"); var light = lightGo.AddComponent<Light>(); light.type = LightType.Directional;
                light.intensity = 1.15f; light.color = Color.white; light.cullingMask = 1 << Layer; light.shadows = LightShadows.None;
                lightGo.transform.rotation = Quaternion.Euler(50f, -30f, 0f);
                RenderSettings.fog = false; RenderSettings.ambientMode = AmbientMode.Flat; RenderSettings.ambientLight = new Color(.5f, .49f, .45f, 1f);
                ShaderUtil.allowAsyncCompilation = false;
                foreach (string zone in Zones)
                {
                    var zoneRoot = Root("Owned " + zone); var exactRoot = Root("Exact " + zone); exactRoot.transform.SetParent(zoneRoot.transform, false); exactRoot.SetActive(false);
                    var trialRoot = Root("Candidate " + zone); trialRoot.transform.SetParent(zoneRoot.transform, false); trialRoot.SetActive(false);
                    var exactContext = Root("Exact base " + zone); exactContext.transform.SetParent(exactRoot.transform, false);
                    var trialContext = Root("Trial base " + zone); trialContext.transform.SetParent(trialRoot.transform, false);
                    try
                    {
                        var selected = parts.Where(part => (string)part["specificationWithoutTargetBundle"]["ZoneId"] == zone).ToArray();
                        var ground = contextRows.Where(row => (string)row["specificationWithoutTargetBundle"]["ZoneId"] == zone).ToArray();
                        Bounds target = ReadBounds((JObject)selected[0]["specificationWithoutTargetBundle"]);
                        var witnesses = new JArray();
                        foreach (var part in selected)
                        {
                            var near = byKey[part.Value<string>("nearKey")]; Bounds bounds = ReadBounds((JObject)near["specificationWithoutTargetBundle"]); target.Encapsulate(bounds);
                            var exact = InstantiateRow(near, exactRoot.transform); var trial = InstantiateRow(near, trialRoot.transform);
                            var exactRenderer = exact.GetComponentInChildren<MeshRenderer>(true); var trialRenderer = trial.GetComponentInChildren<MeshRenderer>(true);
                            var candidate = AssetDatabase.LoadAssetAtPath<Mesh>(part.Value<string>("candidatePath"));
                            Need(candidate != null && !EditorUtility.IsDirty(candidate) && candidate.subMeshCount == 1 && candidate.GetTopology(0) == MeshTopology.Triangles
                                && candidate.GetIndexCount(0) == (uint)part["savedNativeCertificate"].Value<int>("triangles") * 3, "Candidate native topology changed");
                            trial.GetComponentInChildren<MeshFilter>(true).sharedMesh = candidate;
                            exactRoot.SetActive(true); trialRoot.SetActive(true);
                            Need(exactRenderer.sharedMaterial == trialRenderer.sharedMaterial && Matrix(exactRenderer.localToWorldMatrix).SequenceEqual(Matrix(trialRenderer.localToWorldMatrix))
                                && Matrix(exactRenderer.localToWorldMatrix).SequenceEqual(part["localToMapColumnMajorBits"].Values<int>()), "A/B world frame or material differs");
                            Need(BoundsBits(exactRenderer.bounds).SequenceEqual(BoundsBits(trialRenderer.bounds)), "Candidate changed whole-source native probe bounds");
                            witnesses.Add(new JObject { ["nearKey"] = part["nearKey"].DeepClone(), ["candidatePath"] = part["candidatePath"].DeepClone(),
                                ["worldMatrixBits"] = new JArray(Matrix(exactRenderer.localToWorldMatrix)), ["nativeBoundsBits"] = new JArray(BoundsBits(exactRenderer.bounds)) });
                            Need(rendered.Add(part.Value<string>("nearKey")), "Part rendered twice");
                        }
                        var groundWitnesses = new JArray(); int exactRoadParts = 0;
                        foreach (var row in ground)
                        {
                            var exact = InstantiateRow(row, exactContext.transform); var trial = InstantiateRow(row, trialContext.transform);
                            var exactRenderer = exact.GetComponentInChildren<MeshRenderer>(true); var trialRenderer = trial.GetComponentInChildren<MeshRenderer>(true);
                            if (groundByKey.TryGetValue(row.Value<string>("key"), out var part))
                            {
                                var candidate = AssetDatabase.LoadAssetAtPath<Mesh>(part.Value<string>("candidatePath"));
                                Need(candidate != null && !candidate.isReadable && !EditorUtility.IsDirty(candidate) && candidate.vertexCount == part.Value<int>("vertices")
                                    && candidate.subMeshCount == 1 && candidate.GetTopology(0) == MeshTopology.Triangles && candidate.GetIndexCount(0) == (uint)part.Value<int>("triangles") * 3, "Native ground candidate changed");
                                trial.GetComponentInChildren<MeshFilter>(true).sharedMesh = candidate;
                                Need(renderedGround.Add(row.Value<string>("key")), "Ground part rendered twice");
                                groundWitnesses.Add(new JObject { ["nearKey"] = part["nearKey"].DeepClone(), ["candidatePath"] = part["candidatePath"].DeepClone(),
                                    ["worldMatrixBits"] = new JArray(Matrix(exactRenderer.localToWorldMatrix)), ["nativeBoundsBits"] = new JArray(BoundsBits(exactRenderer.bounds)) });
                            }
                            else { Need(((string)row["specificationWithoutTargetBundle"]["SourceMeshName"]).StartsWith("WorldSectorRoads_", StringComparison.Ordinal), "Unexpected non-ground context source"); exactRoadParts++; }
                            Need(exactRenderer.sharedMaterial == trialRenderer.sharedMaterial && Matrix(exactRenderer.localToWorldMatrix).SequenceEqual(Matrix(trialRenderer.localToWorldMatrix))
                                && BoundsBits(exactRenderer.bounds).SequenceEqual(BoundsBits(trialRenderer.bounds)), "Base candidate changed source material/TRS/probe bounds");
                            target.Encapsulate(ReadBounds((JObject)row["specificationWithoutTargetBundle"]));
                        }
                        var zoneReport = new JObject { ["id"] = zone, ["retainingParts"] = selected.Length, ["baseParts"] = ground.Length,
                            ["allZonePartBounds"] = BoundsJson(target), ["nativeLeafWitnesses"] = witnesses, ["groundNativeLeafWitnesses"] = groundWitnesses, ["roadPartsRemainExact"] = exactRoadParts, ["poses"] = new JArray() }; zoneReports.Add(zoneReport); Save();
                        foreach (var size in new[] { new Vector2Int(1920, 1080), new Vector2Int(1280, 720) })
                        {
                            camera.aspect = (float)size.x / size.y;
                            float half = Mathf.Min(20f * Mathf.Deg2Rad, Mathf.Atan(Mathf.Tan(20f * Mathf.Deg2Rad) * camera.aspect));
                            float fitted = target.extents.magnitude / Mathf.Sin(half) * 1.2f;
                            var poses = new List<(string key, Vector3 focus, float pitch, float yaw, float distance)> { ("whole-zone-top", target.center, 90f, 0f, fitted) };
                            bool centerCoversWholeZone = true;
                            foreach (float pitch in new[] { 30f, 56f }) foreach (float yaw in new[] { 0f, 90f, 180f, 270f })
                            {
                                SetPose(camera, target.center, pitch, yaw, 2.5f, target);
                                centerCoversWholeZone &= InFrustum(camera, target);
                                poses.Add(("center-pitch" + pitch + "-yaw" + yaw, target.center, pitch, yaw, 2.5f));
                            }
                            if (!centerCoversWholeZone)
                            {
                                int corner = 0;
                                foreach (float x in new[] { target.min.x, target.max.x }) foreach (float z in new[] { target.min.z, target.max.z })
                                {
                                    var focus = new Vector3(x, target.center.y, z); var inward = target.center - focus;
                                    float yaw = Mathf.Atan2(inward.x, inward.z) * Mathf.Rad2Deg;
                                    poses.Add(("corner" + corner++ + "-inward-pitch30", focus, 30f, yaw, 2.5f));
                                }
                            }
                            foreach (var pose in poses)
                            {
                                SetPose(camera, pose.focus, pose.pitch, pose.yaw, pose.distance, target);
                                bool wholeBoundsInFrame = InFrustum(camera, target);
                                if (pose.key == "whole-zone-top") Need(wholeBoundsInFrame, "Top camera did not enclose all saved zone bounds");
                                string name = zone + "-" + size.x + "x" + size.y + "-" + pose.key;
                                foreach (bool candidate in new[] { false, true })
                                {
                                    exactRoot.SetActive(!candidate); trialRoot.SetActive(candidate);
                                    string file = folder + "/" + name + (candidate ? "-candidate.png" : "-exact.png"); Capture(camera, file, size.x, size.y);
                                    ((JArray)report["images"]).Add(new JObject { ["path"] = file, ["sha256"] = Sha(file), ["zone"] = zone, ["pose"] = pose.key,
                                        ["candidate"] = candidate, ["width"] = size.x, ["height"] = size.y, ["pitch"] = pose.pitch, ["yaw"] = pose.yaw,
                                        ["focus"] = new JArray(pose.focus.x, pose.focus.y, pose.focus.z), ["distance"] = pose.distance,
                                        ["cameraPosition"] = new JArray(camera.transform.position.x, camera.transform.position.y, camera.transform.position.z),
                                        ["allSavedZoneBoundsInFrame"] = wholeBoundsInFrame, ["fullGameFrustumOrLightingAccepted"] = false,
                                        ["exactTopIsDiagnosticOutsideMaxPitch86"] = pose.pitch == 90f });
                                }
                                ((JArray)zoneReport["poses"]).Add(new JObject { ["size"] = size.x + "x" + size.y, ["key"] = pose.key, ["wholeBoundsInFrame"] = wholeBoundsInFrame }); Save();
                            }
                        }
                    }
                    finally { Object.DestroyImmediate(zoneRoot); }
                }
                Need(rendered.SetEquals(requiredKeys) && ((JArray)report["images"]).Count >= 72 && ((JArray)report["images"]).Count <= 104, "Capture coverage/count changed");
                Need(renderedGround.SetEquals(groundByKey.Keys), "All294 ground candidates must be rendered");
                report["renderedRetainingParts"] = rendered.Count; report["renderedGroundParts"] = renderedGround.Count; report["status"] = "CAPTURED_GROUND294_AND_RETAINING311_AB_NOT_VISUALLY_ACCEPTED";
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
            if (failure != null) throw new InvalidOperationException("Two-zone visual trial failed; see " + CurrentReportPath, failure);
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
        static int[] BoundsBits(Bounds b) => new[] { Bits(b.center.x), Bits(b.center.y), Bits(b.center.z), Bits(b.extents.x), Bits(b.extents.y), Bits(b.extents.z) };
        static void SetPose(Camera camera, Vector3 focus, float pitch, float yaw, float distance, Bounds target)
        {
            var rotation = Quaternion.Euler(pitch, yaw, 0f); camera.nearClipPlane = .05f;
            camera.farClipPlane = Mathf.Max(400f, distance + target.extents.magnitude * 4f);
            camera.transform.SetPositionAndRotation(focus - rotation * Vector3.forward * distance, rotation);
        }
        static bool InFrustum(Camera camera, Bounds bounds)
        {
            foreach (float x in new[] { bounds.min.x, bounds.max.x }) foreach (float y in new[] { bounds.min.y, bounds.max.y }) foreach (float z in new[] { bounds.min.z, bounds.max.z })
            { var p = camera.WorldToViewportPoint(new Vector3(x, y, z)); if (!(p.z >= camera.nearClipPlane && p.z <= camera.farClipPlane && p.x >= 0 && p.x <= 1 && p.y >= 0 && p.y <= 1)) return false; }
            return true; // Diagnostic framing observation; no mathematical camera-admission certificate.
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
        static void Need(bool value, string text) { if (!value) throw new InvalidOperationException("Two-zone visual trial: " + text); }
    }
}
#endif
