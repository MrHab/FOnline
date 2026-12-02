#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Kromka.Authoring;
using Kromka.EditorTools;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Removes disabled retired art only; keeps the already installed native props and gameplay roots.</summary>
    public static class RoaRetiredArmoryVisualRepair
    {
        private const string RackSource = "Assets/Synty/PolygonApocalypse/Prefabs/Props/SM_Prop_Workbench_01.prefab";
        private const string StationSource = "Assets/Synty/PolygonApocalypse/Prefabs/Props/SM_Prop_ShootingRange_01.prefab";
        private const string RifleOutput = "Assets/Prefabs/Models/weapons/weapon_rifle.prefab";
        private const string NativeName = "PolygonApocalypse_Visual";
        private const string RifleGuid = "5c45799458fbb6c4a8cd9162025c78ca";
        private const string RetiredRifleGuid = "0a57a27790afbd443854e9f3b653fcca";
        private static readonly (string name, string id)[] LegacyRifleMeshIds = {
            ("catalog_rifle_cc0", "-5294682829658695699"), ("bolt_knob", "-248540442051923607"),
            ("rear_sight", "1886820233608824184"), ("muzzle", "-6145683337337129500"),
            ("cartridge_clip", "560936725051103092"), ("bolt", "-1586486189597507909")
        };
        private static readonly (string scene, string id)[] Targets = {
            ("z_05_11", "s43_r1"), ("z_06_09", "s43_r1"), ("z_09_14", "s43_r1"),
            ("z_10_00", "s34_r1"), ("z_10_14", "s35_r1")
        };
        private static readonly (string key, string source)[] Prefabs = {
            ("armory_rack", RackSource), ("craft_station_weapon", StationSource)
        };
        private static string Folder => Path.GetFullPath("Logs/game-quality-goal/retired-armory");
        private static string ScenePath(string id) => "Assets/Scenes/Kromka/Locations/" + id + ".unity";
        private static string PrefabPath(string key) => KromkaLocalPrefabRecovery.PrefabRoot + key + ".prefab";
        private static void Need(bool ok, string message) { if (!ok) throw new InvalidOperationException(message); }

        [MenuItem("Realm of Ashes/Checks/Retired rifle source resolution (read only)")]
        public static void InspectRetiredRifleSource()
        {
            Need(!EditorApplication.isPlayingOrWillChangePlaymode, "Source resolution probe needs Edit mode");
            Directory.CreateDirectory(Folder);
            JObject resolution = RetiredSourceResolution();
            WriteResolution(resolution);
            Debug.Log("[RETIRED ARMORY] Source resolution recorded: " + resolution.Value<string>("classification"));
        }

        [MenuItem("Realm of Ashes/Checks/Retired armory native producer")]
        public static void CheckNativeProducer()
        {
            Need(!EditorApplication.isPlayingOrWillChangePlaymode, "Native producer probe needs Edit mode");
            Directory.CreateDirectory(Folder);
            var manifest = JObject.Parse(File.ReadAllText(Path.GetFullPath("../tools/data/local-prefab-recovery.json")));
            Scene preview = EditorSceneManager.NewPreviewScene();
            var cases = new JArray();
            string fixtureName = "__RoaArmoryProbe_" + Guid.NewGuid().ToString("N");
            string fixtureFolder = "Assets/" + fixtureName;
            string fixtureFolderGuid = null;
            try
            {
                Need(!Directory.Exists(fixtureFolder), "Unique probe folder already exists");
                fixtureFolderGuid = AssetDatabase.CreateFolder("Assets", fixtureName);
                Need(!string.IsNullOrEmpty(fixtureFolderGuid), "Could not create owned probe folder");
                foreach (var target in Prefabs)
                {
                    var spec = ((JArray)manifest["prefabs"]).OfType<JObject>().Single(r => r.Value<string>("key") == target.key);
                    Need(((JArray)spec["parts"]).Count == 1, "Native recovery must have one canonical source: " + target.key);
                    var part = (JObject)spec["parts"][0];
                    Need(part.Value<string>("asset") == target.source && part.Value<string>("fit") == "native", "Wrong native recovery source: " + target.key);
                    var source = AssetDatabase.LoadAssetAtPath<GameObject>(target.source);
                    Need(source != null, "Missing canonical source: " + target.source);
                    var parent = new GameObject("NativeProducer:" + target.key);
                    SceneManager.MoveGameObjectToScene(parent, preview);
                    try
                    {
                        parent.transform.SetPositionAndRotation(new Vector3(17, 4, -29), Quaternion.Euler(0, 37, 0));
                        var art = KromkaLocalPrefabRecovery.BuildNativePart(parent.transform, spec, part, source);
                        Need(Vector3.Distance(art.transform.lossyScale, source.transform.localScale) < .000002f, "Native producer resized art");
                        Need(ImportedGeometry(art.transform).ToString(Formatting.None) == ImportedGeometry(source.transform).ToString(Formatting.None), "Native producer changed mesh, materials or child transforms");
                        Need(art.GetComponentsInChildren<Collider>(true).All(c => !c.enabled), "Native source collider became a gameplay blocker");
                        var local = BoundsIn(parent.transform, art.GetComponentsInChildren<MeshRenderer>(true));
                        var center = spec["center"]; var min = spec["min"];
                        Need(Mathf.Abs(local.center.x - center.Value<float>("x")) < .00002f
                            && Mathf.Abs(local.center.z - center.Value<float>("z")) < .00002f
                            && Mathf.Abs(local.min.y - min.Value<float>("y")) < .00002f, "Native producer lost authored ground/center anchor");
                        bool rejected = false;
                        try { KromkaLocalPrefabRecovery.BuildNativePart(parent.transform, spec, part, source); }
                        catch (InvalidOperationException) { rejected = true; }
                        Need(rejected, "Duplicate native visual was silently added");
                        string fixture = fixtureFolder + "/" + target.key + ".prefab";
                        string stateBefore = NativeState(art.transform).ToString(Formatting.None);
                        Need(PrefabUtility.SaveAsPrefabAsset(parent, fixture) != null, "Failed to save owned native producer fixture");
                        var saved = PrefabUtility.LoadPrefabContents(fixture);
                        try
                        {
                            Transform savedArt = saved.transform.Find(NativeName);
                            Need(savedArt != null, "Saved native producer lost imported child");
                            Need(NativeState(savedArt).ToString(Formatting.None) == stateBefore,
                                "Saved native producer changed TRS, renderer, collider or animator overrides");
                            Need(savedArt.GetComponentsInChildren<Collider>(true).All(c => !c.enabled),
                                "Reloaded producer resurrected native colliders");
                            Need(savedArt.GetComponentsInChildren<Animator>(true).All(a => !a.enabled),
                                "Reloaded producer resurrected native animators");
                        }
                        finally { PrefabUtility.UnloadPrefabContents(saved); }
                        cases.Add(new JObject { ["key"] = target.key, ["source"] = target.source, ["nativeSize"] = true,
                            ["geometryUnchanged"] = true, ["groundAnchor"] = true, ["duplicateRejected"] = true,
                            ["savedReloadVerified"] = true, ["savedFixtureSHA256"] = Hash(fixture),
                            ["savedNativeState"] = JObject.Parse(stateBefore) });
                    }
                    finally { Object.DestroyImmediate(parent); }
                }
                var result = new JObject { ["status"] = "PASS", ["scope"] = "Two native producers saved and reloaded in a unique owned temporary asset folder; production assets and scenes untouched", ["cases"] = cases };
                File.WriteAllText(Path.Combine(Folder, "producer.json"), result.ToString(Formatting.Indented));
                Debug.Log("[RETIRED ARMORY] Native recovery producer PASS");
            }
            finally
            {
                EditorSceneManager.ClosePreviewScene(preview);
                if (!string.IsNullOrEmpty(fixtureFolderGuid))
                {
                    Need(fixtureFolder == "Assets/" + fixtureName && fixtureName.StartsWith("__RoaArmoryProbe_", StringComparison.Ordinal)
                        && AssetDatabase.AssetPathToGUID(fixtureFolder) == fixtureFolderGuid,
                        "Owned probe folder identity changed; refusing cleanup");
                    Need(AssetDatabase.DeleteAsset(fixtureFolder), "Could not remove owned probe fixture folder: " + fixtureFolder);
                }
            }
        }

        [MenuItem("Realm of Ashes/Checks/Retired armory preflight and before images")]
        public static void Preflight() => Run(false);

        [MenuItem("Realm of Ashes/Checks/Save retired armory cleanup and after images")]
        public static void Repair() => Run(true);

        private static void Run(bool apply)
        {
            Need(!EditorApplication.isPlayingOrWillChangePlaymode, "Retired art repair needs Edit mode");
            foreach (var target in Targets)
            {
                var loaded = SceneManager.GetSceneByPath(ScenePath(target.scene));
                Need(!loaded.IsValid() || !loaded.isLoaded || !loaded.isDirty, "Target scene has unsaved changes: " + target.scene);
            }
            Directory.CreateDirectory(Folder);
            string currentReport = Path.Combine(Folder, apply ? "repair.json" : "preflight.json");
            if (File.Exists(currentReport))
            {
                string retained = Path.Combine(Folder, (apply ? "repair" : "preflight") + "-prior-" + Hash(currentReport).Substring(0, 16) + ".json");
                if (!File.Exists(retained)) File.Copy(currentReport, retained);
            }
            Scene userActive = SceneManager.GetActiveScene();
            var report = new JObject { ["schema"] = "roa.retiredArmoryRepair.v1", ["status"] = "RUNNING", ["applied"] = apply,
                ["captureCodeSHA256"] = Hash("Assets/Editor/RoaRetiredArmoryVisualRepair.cs"),
                ["producerCodeSHA256"] = Hash("Assets/Editor/KromkaLocalPrefabRecovery.cs"),
                ["recoveryManifestSHA256"] = Hash(Path.GetFullPath("../tools/data/local-prefab-recovery.json")),
                ["visualAcceptance"] = "pending independent critic; diagnostic saved-scene renders are not gameplay interaction evidence",
                ["scenes"] = new JArray(), ["prefabs"] = new JArray() };
            try
            {
                // The orphan wrapper and its canonical source are checked before any scene/prefab write.
                JObject riflePreflight = PreflightRifle(report);
                CheckNativeProducer();
                // Preflight every target before the first production write.
                foreach (var target in Targets)
                {
                    var scene = EditorSceneManager.OpenPreviewScene(ScenePath(target.scene));
                    try
                    {
                        var marker = Marker(scene, target.id);
                        Validate(marker.transform, RackSource);
                        ValidateRetiredBranches(marker.transform);
                    }
                    finally { EditorSceneManager.ClosePreviewScene(scene); }
                }
                foreach (var prefab in Prefabs)
                {
                    var root = PrefabUtility.LoadPrefabContents(PrefabPath(prefab.key));
                    try { Validate(root.transform, prefab.source); ValidateRetiredBranches(root.transform); }
                    finally { PrefabUtility.UnloadPrefabContents(root); }
                }
                Need(AssetDatabase.AssetPathToGUID(RifleOutput) == RifleGuid
                    && Hash(RifleOutput) == riflePreflight.Value<string>("beforeSHA256")
                    && Hash(RifleOutput + ".meta") == riflePreflight.Value<string>("beforeMetaSHA256"),
                    "Preserved rifle wrapper changed during complete preflight; no target writes allowed");
                foreach (var target in Targets)
                {
                    string path = ScenePath(target.scene);
                    Scene loaded = SceneManager.GetSceneByPath(path);
                    bool owned = apply && (!loaded.IsValid() || !loaded.isLoaded);
                    Scene scene = apply ? (owned ? EditorSceneManager.OpenScene(path, OpenSceneMode.Additive) : loaded) : EditorSceneManager.OpenPreviewScene(path);
                    try
                    {
                        var root = Marker(scene, target.id).transform;
                        Validate(root, RackSource);
                        string protectedBefore = Protected(root).ToString(Formatting.None), fileBefore = Hash(path);
                        string persistentId = GlobalObjectId.GetGlobalObjectIdSlow(root.gameObject).targetObjectId.ToString();
                        int retired = ValidateRetiredBranches(root);
                        string beforePrefix = target.scene + "-" + fileBefore.Substring(0, 12) + "-before";
                        var beforeCaptures = Capture(scene, root, beforePrefix);
                        var row = new JObject { ["scene"] = path, ["id"] = target.id, ["rootFileId"] = persistentId,
                            ["beforeSHA256"] = fileBefore, ["beforeDependencyHash"] = AssetDatabase.GetAssetDependencyHash(path).ToString(),
                            ["runtimeDefinitionSHA256"] = Hash(Path.GetFullPath("../data/zones/authored/" + target.scene + ".json")),
                            ["beforeCaptures"] = beforeCaptures, ["retiredBranches"] = retired, ["protectedSnapshot"] = JObject.Parse(protectedBefore) };
                        ((JArray)report["scenes"]).Add(row);
                        if (!apply) continue;
                        Backup(path);
                        RemoveRetired(root);
                        Need(Protected(root).ToString(Formatting.None) == protectedBefore, "Cleanup changed root, collisions or native art: " + target.scene);
                        Need(GlobalObjectId.GetGlobalObjectIdSlow(root.gameObject).targetObjectId.ToString() == persistentId, "Cleanup changed root fileID");
                        Need(ValidateRetiredBranches(root) == 0, "Retired branches remain after cleanup");
                        if (retired > 0)
                        {
                            EditorSceneManager.MarkSceneDirty(scene);
                            Need(EditorSceneManager.SaveScene(scene), "Failed to save " + path);
                        }
                        row["afterSHA256"] = Hash(path);
                        row["afterDependencyHash"] = AssetDatabase.GetAssetDependencyHash(path).ToString();
                        // Re-read the saved file independently, while preserving any user-loaded scene.
                        var saved = EditorSceneManager.OpenPreviewScene(path);
                        try
                        {
                            var savedRoot = Marker(saved, target.id).transform;
                            Validate(savedRoot, RackSource);
                            Need(ValidateRetiredBranches(savedRoot) == 0, "Retired art returned after reload");
                            Need(Protected(savedRoot).ToString(Formatting.None) == protectedBefore, "Saved reload changed protected data: " + target.scene);
                            row["afterCaptures"] = Capture(saved, savedRoot, target.scene + "-" + Hash(path).Substring(0, 12) + "-after");
                            row["savedReloadVerified"] = true;
                        }
                        finally { EditorSceneManager.ClosePreviewScene(saved); }
                        row["protectedUnchanged"] = true;
                    }
                    finally
                    {
                        if (apply) { if (owned) EditorSceneManager.CloseScene(scene, true); }
                        else EditorSceneManager.ClosePreviewScene(scene);
                    }
                }
                foreach (var target in Prefabs)
                {
                    string path = PrefabPath(target.key), guid = AssetDatabase.AssetPathToGUID(path), fileBefore = Hash(path);
                    var root = PrefabUtility.LoadPrefabContents(path);
                    string before;
                    int retired;
                    try
                    {
                        Validate(root.transform, target.source);
                        before = Protected(root.transform).ToString(Formatting.None);
                        retired = ValidateRetiredBranches(root.transform);
                        if (apply)
                        {
                            Backup(path); RemoveRetired(root.transform);
                            Need(Protected(root.transform).ToString(Formatting.None) == before, "Prefab native/collision data changed: " + target.key);
                            if (retired > 0) Need(PrefabUtility.SaveAsPrefabAsset(root, path) != null, "Failed to save prefab " + path);
                        }
                    }
                    finally { PrefabUtility.UnloadPrefabContents(root); }
                    if (apply)
                    {
                        Need(AssetDatabase.AssetPathToGUID(path) == guid, "Recovered prefab GUID changed");
                        root = PrefabUtility.LoadPrefabContents(path);
                        try { Need(ValidateRetiredBranches(root.transform) == 0 && Protected(root.transform).ToString(Formatting.None) == before, "Saved prefab did not preserve native art"); }
                        finally { PrefabUtility.UnloadPrefabContents(root); }
                    }
                    ((JArray)report["prefabs"]).Add(new JObject { ["path"] = path, ["guid"] = guid, ["beforeSHA256"] = fileBefore, ["afterSHA256"] = Hash(path), ["retiredBranches"] = retired, ["protectedUnchanged"] = true });
                }
                Need(AssetDatabase.AssetPathToGUID(RifleOutput) == RifleGuid
                    && Hash(RifleOutput) == riflePreflight.Value<string>("beforeSHA256")
                    && Hash(RifleOutput + ".meta") == riflePreflight.Value<string>("beforeMetaSHA256"),
                    "Cleanup changed the out-of-scope preserved rifle wrapper");
                report["rifleWrapper"] = new JObject { ["path"] = RifleOutput, ["written"] = false,
                    ["guid"] = RifleGuid, ["sha256"] = Hash(RifleOutput), ["metaSHA256"] = Hash(RifleOutput + ".meta"),
                    ["byteForBytePreserved"] = true, ["localIdentifiersPreserved"] = true };
                report["status"] = apply ? "PASS_SAVED_RELOADED_PENDING_CRITIC" : "PASS_PREFLIGHT_ONLY";
                Debug.Log("[RETIRED ARMORY] " + report.Value<string>("status"));
            }
            catch (Exception error) { report["status"] = "FAIL"; report["error"] = error.ToString(); Debug.LogException(error); }
            finally
            {
                if (userActive.IsValid() && userActive.isLoaded) SceneManager.SetActiveScene(userActive);
                File.WriteAllText(currentReport, report.ToString(Formatting.Indented));
            }
        }

        private static KromkaPlacedObjectAuthoring Marker(Scene scene, string id) => scene.GetRootGameObjects()
            .SelectMany(g => g.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true)).Single(m => m.StableObjectId == id);

        private static void Validate(Transform root, string sourcePath)
        {
            Transform native = root.Find(NativeName);
            Need(native != null && native.gameObject.activeInHierarchy, "Current native replacement is absent: " + root.name);
            var expected = AssetDatabase.LoadAssetAtPath<GameObject>(sourcePath);
            Need(expected != null, "Canonical native replacement is absent: " + sourcePath);
            Need(Vector3.Distance(native.lossyScale, expected.transform.localScale) < .00001f, "Current native replacement has non-native size");
            Need(ImportedGeometry(native).ToString(Formatting.None) == ImportedGeometry(expected.transform).ToString(Formatting.None), "Current native replacement geometry/material inventory differs");
            Need(native.GetComponentsInChildren<MeshRenderer>(true).Any(r => r.enabled && r.gameObject.activeInHierarchy), "Native replacement has no visible renderer");
        }

        private static int ValidateRetiredBranches(Transform root)
        {
            var branches = new[] { root.Find("Part_00"), root.Find("Part_01") }.Where(t => t != null).ToArray();
            Need(branches.Length == 0 || branches.Length == 2, "Partial retired assembly: " + root.name);
            foreach (Transform branch in branches)
            {
                Need(branch.GetComponentsInChildren<Collider>(true).Length == 0, "Retired branch contains collision; refuse deletion");
                Need(branch.GetComponentsInChildren<MonoBehaviour>(true).Length == 0, "Retired branch contains scripts; refuse deletion");
                Need(branch.GetComponentsInChildren<Renderer>(true).All(r => !r.enabled), "Retired branch is visible; refuse deletion");
            }
            if (branches.Length > 0)
            {
                ValidateLegacyRifleMeshes(root.Find("Part_01").GetComponentsInChildren<MeshFilter>(true));
                Need(root.Find("Part_00").GetComponentsInChildren<MeshFilter>(true).Length == 1, "Retired table inventory differs; refuse deletion");
            }
            return branches.Length;
        }

        private static void ValidateLegacyRifleMeshes(MeshFilter[] filters)
        {
            Need(filters.Length == 6, "Retired rifle mesh inventory differs; refuse deletion");
            foreach (var expected in LegacyRifleMeshIds)
            {
                var filter = filters.Single(f => f.name == expected.name);
                Need(filter.sharedMesh != null && filter.sharedMesh.vertexCount > 0, "Retired source mesh is missing: " + expected.name);
                Need(AssetDatabase.TryGetGUIDAndLocalFileIdentifier(filter.sharedMesh, out string guid, out long localId)
                    && guid == RetiredRifleGuid && localId.ToString() == expected.id,
                    "Retired source mesh GUID/localID differs: " + expected.name);
            }
        }

        private static void RemoveRetired(Transform root)
        {
            ValidateRetiredBranches(root);
            foreach (string name in new[] { "Part_00", "Part_01" })
            { var branch = root.Find(name); if (branch != null) Object.DestroyImmediate(branch.gameObject); }
        }

        private static JArray ImportedGeometry(Transform root)
        {
            return new JArray(root.GetComponentsInChildren<MeshFilter>(true).OrderBy(f => Relative(f.transform, root), StringComparer.Ordinal).Select(f => {
                var renderer = f.GetComponent<MeshRenderer>();
                return new JObject { ["part"] = Relative(f.transform, root), ["mesh"] = Ref(f.sharedMesh),
                    ["pose"] = PoseChain(f.transform, root), ["materials"] = new JArray(renderer != null ? renderer.sharedMaterials.Select(Ref) : Array.Empty<string>()) };
            }));
        }

        private static JObject Protected(Transform root)
        {
            Transform native = root.Find(NativeName);
            return new JObject { ["name"] = root.name, ["pose"] = Pose(root),
                ["markerId"] = root.GetComponent<KromkaPlacedObjectAuthoring>()?.StableObjectId,
                ["nativePose"] = Pose(native), ["nativeGeometry"] = ImportedGeometry(native),
                ["nativeRenderers"] = new JArray(native.GetComponentsInChildren<MeshRenderer>(true)
                    .OrderBy(r => Relative(r.transform, native), StringComparer.Ordinal).Select(r => new JObject {
                        ["part"] = Relative(r.transform, native), ["enabled"] = r.enabled, ["active"] = r.gameObject.activeSelf,
                        ["shadows"] = r.shadowCastingMode.ToString(), ["receiveShadows"] = r.receiveShadows,
                        ["sortingOrder"] = r.sortingOrder, ["layer"] = r.gameObject.layer })),
                ["colliders"] = new JArray(root.GetComponentsInChildren<Collider>(true).OrderBy(c => Relative(c.transform, root) + c.GetType().Name, StringComparer.Ordinal).Select(c => new JObject {
                    ["path"] = Relative(c.transform, root), ["pose"] = PoseChain(c.transform, root), ["type"] = c.GetType().Name,
                    ["enabled"] = c.enabled, ["trigger"] = c.isTrigger, ["material"] = Ref(c.sharedMaterial),
                    ["shape"] = c is BoxCollider box ? new JObject { ["center"] = V(box.center), ["size"] = V(box.size) }
                        : c is MeshCollider mesh ? new JObject { ["mesh"] = Ref(mesh.sharedMesh), ["convex"] = mesh.convex }
                        : JObject.Parse(EditorJsonUtility.ToJson(c))
                })) };
        }

        private static JObject PreflightRifle(JObject report)
        {
            var result = new JObject { ["status"] = "RUNNING", ["disposition"] = "read-only-preserve-existing-wrapper" };
            report["riflePreflight"] = result;
            Need(AssetDatabase.AssetPathToGUID(RifleOutput) == RifleGuid, "Existing rifle wrapper GUID differs");
            JObject resolution = RetiredSourceResolution();
            result["retiredSourceResolution"] = resolution;
            WriteResolution(resolution);
            Need(resolution.Value<bool>("allRenderedMeshLocalIdsResolved"), "Existing rifle source mesh identities do not all resolve; preserve wrapper and investigate");
            Need(resolution.Value<bool>("sourceFileExists") && resolution.Value<bool>("metaFileExists")
                && resolution.Value<string>("metaGuid") == RetiredRifleGuid, "Existing rifle package source file/meta identity differs");
            string before = Hash(RifleOutput), metaBefore = Hash(RifleOutput + ".meta");
            var wrapper = PrefabUtility.LoadPrefabContents(RifleOutput);
            try
            {
                ValidateLegacyRifleMeshes(wrapper.GetComponentsInChildren<MeshFilter>(true));
                Need(wrapper.GetComponentsInChildren<MeshRenderer>(true).All(r => r.sharedMaterials.All(m => m != null)), "Existing rifle wrapper has a missing material");
                result["wrapperLoaded"] = true;
                result["resolvedMeshCount"] = 6;
                result["wrapperNativeState"] = NativeState(wrapper.transform);
            }
            finally { PrefabUtility.UnloadPrefabContents(wrapper); }
            Need(Hash(RifleOutput) == before && Hash(RifleOutput + ".meta") == metaBefore, "Read-only rifle inspection changed its asset");
            result["path"] = RifleOutput; result["guid"] = RifleGuid;
            result["beforeSHA256"] = before; result["beforeMetaSHA256"] = metaBefore;
            result["localIdentifiersPreserved"] = true;
            result["serializedConsumerScanRequired"] = false;
            result["reason"] = "The live local-UPM source and six mesh IDs resolve. The existing wrapper is loaded and retained byte-for-byte; no replacement or local-ID change is attempted.";
            result["status"] = "PASS";
            return result;
        }

        private static JObject RetiredSourceResolution()
        {
            string assetPath = AssetDatabase.GUIDToAssetPath(RetiredRifleGuid);
            string physicalPath = null;
            if (!string.IsNullOrEmpty(assetPath))
            {
                if (assetPath.StartsWith("Packages/", StringComparison.Ordinal))
                {
                    var package = UnityEditor.PackageManager.PackageInfo.FindForAssetPath(assetPath);
                    Need(package != null, "Cannot resolve actual local-package source: " + assetPath);
                    string prefix = "Packages/" + package.name + "/";
                    Need(assetPath.StartsWith(prefix, StringComparison.Ordinal), "Package path ownership differs");
                    physicalPath = Path.GetFullPath(Path.Combine(package.resolvedPath, assetPath.Substring(prefix.Length)));
                }
                else physicalPath = Path.GetFullPath(assetPath);
            }
            bool fileExists = physicalPath != null && File.Exists(physicalPath);
            bool metaExists = physicalPath != null && File.Exists(physicalPath + ".meta");
            string metaGuid = metaExists ? Regex.Match(File.ReadAllText(physicalPath + ".meta"), @"(?:^|\n)guid:\s*([a-f0-9]{32})").Groups[1].Value : null;
            var loaded = new JArray(); string loadError = null;
            if (!string.IsNullOrEmpty(assetPath))
            {
                try
                {
                    foreach (Object asset in AssetDatabase.LoadAllAssetsAtPath(assetPath).Where(a => a != null))
                    {
                        bool identified = AssetDatabase.TryGetGUIDAndLocalFileIdentifier(asset, out string guid, out long localId);
                        loaded.Add(new JObject { ["name"] = asset.name, ["type"] = asset.GetType().FullName,
                            ["identityResolved"] = identified, ["guid"] = identified ? guid : null,
                            ["localId"] = identified ? localId.ToString() : null,
                            ["assetPath"] = AssetDatabase.GetAssetPath(asset),
                            ["meshVertexCount"] = asset is Mesh mesh ? (JToken)mesh.vertexCount : JValue.CreateNull() });
                    }
                }
                catch (Exception error) { loadError = error.ToString(); }
            }
            var expected = new[] {
                ("catalog_rifle_cc0", "-5294682829658695699"), ("bolt_knob", "-248540442051923607"),
                ("rear_sight", "1886820233608824184"), ("muzzle", "-6145683337337129500"),
                ("cartridge_clip", "560936725051103092"), ("bolt", "-1586486189597507909"),
                ("sourcePrefab", "-4161369568681901532"), ("sourceRootGameObject", "8771091787928289351"),
                ("sourceRootTransform", "-3910990755373119420")
            };
            var resolution = new JArray(expected.Select(e => new JObject { ["expectedName"] = e.Item1, ["localId"] = e.Item2,
                ["resolvedAssets"] = new JArray(loaded.OfType<JObject>().Where(a => a.Value<string>("guid") == RetiredRifleGuid && a.Value<string>("localId") == e.Item2).Select(a => a.DeepClone())) }));
            bool allMeshesResolved = LegacyRifleMeshIds.All(e => loaded.OfType<JObject>().Any(a => a.Value<string>("guid") == RetiredRifleGuid
                && a.Value<string>("localId") == e.id && a.Value<string>("type") == typeof(Mesh).FullName && a.Value<int?>("meshVertexCount").GetValueOrDefault() > 0));
            bool unavailable = !fileExists && !metaExists && loaded.Count == 0 && loadError == null;
            string classification = unavailable ? (string.IsNullOrEmpty(assetPath) ? "no-source-path-or-assets" : "stale-guid-path-no-source-files-or-loaded-assets")
                : fileExists && metaExists && metaGuid == RetiredRifleGuid && allMeshesResolved ? "live-local-package-source-all-six-rendered-mesh-ids-resolve"
                : fileExists && metaExists && metaGuid == RetiredRifleGuid ? "source-files-present-needs-reassessment"
                : loaded.Count > 0 ? "cached-or-live-subassets-needs-reassessment" : "inconsistent-source-resolution-needs-reassessment";
            return new JObject { ["schema"] = "roa.retiredRifleSourceResolution.v1", ["guid"] = RetiredRifleGuid,
                ["guidToAssetPath"] = assetPath, ["sourceFileExists"] = fileExists, ["metaFileExists"] = metaExists,
                ["physicalSourcePath"] = physicalPath, ["sourceSHA256"] = fileExists ? Hash(physicalPath) : null,
                ["sourceMetaSHA256"] = metaExists ? Hash(physicalPath + ".meta") : null,
                ["metaGuid"] = metaGuid, ["assetDatabaseGuidAtPath"] = string.IsNullOrEmpty(assetPath) ? null : AssetDatabase.AssetPathToGUID(assetPath),
                ["loadedAssets"] = loaded, ["loadAllAssetsError"] = loadError, ["expectedLocalIdResolution"] = resolution,
                ["allRenderedMeshLocalIdsResolved"] = allMeshesResolved,
                ["sourceUnavailableWithoutCachedSubassets"] = unavailable, ["classification"] = classification };
        }

        private static void WriteResolution(JObject resolution)
        {
            string output = Path.Combine(Folder, "rifle-source-resolution.json");
            if (File.Exists(output))
            {
                string retained = Path.Combine(Folder, "rifle-source-resolution-prior-" + Hash(output).Substring(0, 16) + ".json");
                if (!File.Exists(retained)) File.Copy(output, retained);
            }
            File.WriteAllText(output, resolution.ToString(Formatting.Indented));
        }

        private static JObject NativeState(Transform root) => new JObject {
            ["rootPose"] = Pose(root), ["geometry"] = ImportedGeometry(root),
            ["transforms"] = new JArray(root.GetComponentsInChildren<Transform>(true).OrderBy(t => Relative(t, root), StringComparer.Ordinal)
                .Select(t => new JObject { ["path"] = Relative(t, root), ["pose"] = Pose(t), ["active"] = t.gameObject.activeSelf, ["layer"] = t.gameObject.layer })),
            ["renderers"] = new JArray(root.GetComponentsInChildren<MeshRenderer>(true).OrderBy(r => Relative(r.transform, root), StringComparer.Ordinal)
                .Select(r => new JObject { ["path"] = Relative(r.transform, root), ["enabled"] = r.enabled,
                    ["shadows"] = r.shadowCastingMode.ToString(), ["receiveShadows"] = r.receiveShadows,
                    ["sortingLayer"] = r.sortingLayerID, ["sortingOrder"] = r.sortingOrder,
                    ["materials"] = new JArray(r.sharedMaterials.Select(Ref)) })),
            ["colliders"] = new JArray(root.GetComponentsInChildren<Collider>(true).OrderBy(c => Relative(c.transform, root) + c.GetType().Name, StringComparer.Ordinal)
                .Select(c => new JObject { ["path"] = Relative(c.transform, root), ["type"] = c.GetType().Name,
                    ["enabled"] = c.enabled, ["trigger"] = c.isTrigger, ["material"] = Ref(c.sharedMaterial),
                    ["contactOffset"] = c.contactOffset, ["shape"] = ColliderShape(c) })),
            ["animators"] = new JArray(root.GetComponentsInChildren<Animator>(true).OrderBy(a => Relative(a.transform, root), StringComparer.Ordinal)
                .Select(a => new JObject { ["path"] = Relative(a.transform, root), ["enabled"] = a.enabled,
                    ["avatar"] = Ref(a.avatar), ["controller"] = Ref(a.runtimeAnimatorController), ["rootMotion"] = a.applyRootMotion,
                    ["cullingMode"] = a.cullingMode.ToString(), ["updateMode"] = a.updateMode.ToString() }))
        };

        private static JObject ColliderShape(Collider c)
        {
            if (c is BoxCollider box) return new JObject { ["center"] = V(box.center), ["size"] = V(box.size) };
            if (c is MeshCollider mesh) return new JObject { ["mesh"] = Ref(mesh.sharedMesh), ["convex"] = mesh.convex, ["cookingOptions"] = mesh.cookingOptions.ToString() };
            if (c is SphereCollider sphere) return new JObject { ["center"] = V(sphere.center), ["radius"] = sphere.radius };
            if (c is CapsuleCollider capsule) return new JObject { ["center"] = V(capsule.center), ["radius"] = capsule.radius, ["height"] = capsule.height, ["direction"] = capsule.direction };
            throw new InvalidOperationException("Unsupported native collider state: " + c.GetType().Name);
        }

        private static JArray Capture(Scene scene, Transform root, string prefix)
        {
            var captures = new JArray();
            var host = new GameObject("RetiredArmoryDiagnosticCamera"); SceneManager.MoveGameObjectToScene(host, scene);
            var camera = host.AddComponent<Camera>(); camera.enabled = false; camera.scene = scene;
            camera.orthographic = true; camera.nearClipPlane = .05f; camera.farClipPlane = 600;
            camera.clearFlags = CameraClearFlags.SolidColor; camera.backgroundColor = new Color(.17f, .2f, .18f);
            Vector3 focus = root.position + Vector3.up * .7f;
            try
            {
                foreach (bool mobile in new[] { false, true }) foreach (string view in new[] { "top", "angled", "context" })
                {
                    camera.orthographicSize = view == "context" ? 12 : view == "top" ? 5 : 3.8f;
                    Quaternion orbit = view == "top" ? Quaternion.Euler(90, 0, 0) : Quaternion.Euler(55, 45, 0);
                    camera.transform.SetPositionAndRotation(focus - orbit * Vector3.forward * 35, orbit);
                    string file = Path.Combine(Folder, prefix + "-" + view + "-" + (mobile ? "mobile" : "desktop") + ".png");
                    KromkaSceneShot.Capture(camera, file, mobile ? 844 : 1280, mobile ? 390 : 720);
                    captures.Add(new JObject { ["file"] = file, ["sha256"] = Hash(file), ["view"] = view,
                        ["width"] = mobile ? 844 : 1280, ["height"] = mobile ? 390 : 720,
                        ["cameraPosition"] = V(camera.transform.position), ["cameraRotation"] = new JArray(camera.transform.rotation.x, camera.transform.rotation.y, camera.transform.rotation.z, camera.transform.rotation.w),
                        ["orthographicSize"] = camera.orthographicSize, ["mode"] = "Saved scene Unity render; no gameplay or controller acceptance" });
                }
            }
            finally { Object.DestroyImmediate(host); }
            return captures;
        }

        private static Bounds BoundsIn(Transform parent, IEnumerable<MeshRenderer> renderers)
        {
            bool any = false; Bounds result = default;
            foreach (var renderer in renderers.Where(r => r.enabled && r.gameObject.activeInHierarchy))
            {
                Mesh mesh = renderer.GetComponent<MeshFilter>()?.sharedMesh; Need(mesh != null, "Missing native bounds mesh");
                var matrix = parent.worldToLocalMatrix * renderer.transform.localToWorldMatrix;
                Vector3 min = mesh.bounds.min, max = mesh.bounds.max;
                for (int x = 0; x < 2; x++) for (int y = 0; y < 2; y++) for (int z = 0; z < 2; z++)
                {
                    Vector3 point = matrix.MultiplyPoint3x4(new Vector3(x == 0 ? min.x : max.x, y == 0 ? min.y : max.y, z == 0 ? min.z : max.z));
                    if (!any) { result = new Bounds(point, Vector3.zero); any = true; } else result.Encapsulate(point);
                }
            }
            Need(any, "No native bounds"); return result;
        }
        private static JObject Pose(Transform t) => new JObject { ["position"] = V(t.localPosition), ["rotation"] = new JArray(t.localRotation.x, t.localRotation.y, t.localRotation.z, t.localRotation.w), ["scale"] = V(t.localScale) };
        private static JArray PoseChain(Transform t, Transform root)
        { var values = new List<JObject>(); for (; t != root; t = t.parent) { Need(t != null, "Part outside root"); values.Add(Pose(t)); } values.Reverse(); return new JArray(values); }
        private static string Relative(Transform t, Transform root)
        { var parts = new List<string>(); for (; t != root; t = t.parent) { Need(t != null, "Part outside root"); parts.Add(t.name); } parts.Reverse(); return string.Join("/", parts); }
        private static JArray V(Vector3 p) => new JArray(p.x, p.y, p.z);
        private static string Ref(Object value)
        { if (value == null) return "null"; Need(AssetDatabase.TryGetGUIDAndLocalFileIdentifier(value, out string guid, out long id), "Nonpersistent protected asset: " + value.name); return guid + ":" + id; }
        private static string Hash(string path)
        { using var sha = SHA256.Create(); return BitConverter.ToString(sha.ComputeHash(File.ReadAllBytes(path))).Replace("-", "").ToLowerInvariant(); }
        private static void Backup(string path)
        { string destination = Path.Combine(Folder, "before-assets", path.Replace('/', '_')); if (!File.Exists(destination)) { Directory.CreateDirectory(Path.GetDirectoryName(destination)); File.Copy(path, destination); } }
    }
}
#endif
