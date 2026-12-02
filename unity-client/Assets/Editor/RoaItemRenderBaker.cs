#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    /// <summary>
    /// Печёт иконки предметов из их собственных 3D-моделей: вместо плоского
    /// рисунка с запечённой плиткой в ячейке лежит настоящий рендер на прозрачном фоне.
    ///
    /// Геометрию берём из префабов Assets/Prefabs/Models/** — все GLB уже импортированы
    /// как локальный UPM-пакет, поэтому ни сети, ни GLTFast, ни Play-режима не нужно:
    /// всё синхронно в edit mode. Соответствие «предмет -> модель» НЕ дублируется, а
    /// вызывается из RoaGroundItems.ModelPath рефлексией — иначе печка и игра
    /// разъехались бы при первой же правке каталога.
    ///
    /// Четыре ловушки прозрачности, каждая даёт чёрный квадрат или грязную кромку:
    ///   * cam.allowHDR = false — HDR-буфер URP это B10G11R11_UFloat, в нём НЕТ альфы;
    ///   * renderPostProcessing = false — пост-обработка URP затирает альфу единицей;
    ///   * рендер через RenderPipeline.SubmitRenderRequest, а не camera.Render();
    ///   * даунсемпл усредняет ПРЕМУЛЬТИПЛИЦИРОВАННЫЕ пиксели, иначе по краю
    ///     появляется тёмный ореол от прозрачного чёрного.
    /// </summary>
    public static class RoaItemRenderBaker
    {
        private const int Size = 256;
        private const int Super = 4;
        private const int Layer = 31;              // RoaCharacterPreview.PreviewLayer
        private const string OutDir = "Assets/Resources/RealmUi/items";
        private const string CatalogPath = "../data/kromka/items.json";
        private const int Thumb = 64;
        private const string SheetPath = "Library/PipboyScreen/item-contact-sheet.png";

        // Три четверти сверху-слева: предмет читается объёмным и не «валится набок».
        private const float Pitch = 27f;
        private const float Yaw = -35f;
        private const float Pad = 1.10f;

        /// <summary>Кандидаты наклона кадра; ноль обязан быть первым — при равенстве побеждает он.</summary>
        private static readonly float[] RollCandidates = { 0f, -15f, -30f, -45f, 15f, 30f, 45f };

        private static bool _readabilityPreviewRunning;
        private static bool _readabilityPublicationRunning;

        /// <summary>
        /// Seven diagnostic candidates, never an asset bake. The source prefabs,
        /// authored materials and every local scale remain unchanged. Only the
        /// owned camera, lights and the placement of two herb sprigs vary.
        /// </summary>
        [MenuItem("Realm of Ashes/Проверки/Кандидаты читаемости еды и трофеев")]
        public static void RunFoodTrophyReadabilityPreview() { GenerateFoodTrophyReadabilityPreview(); }

        private static string GenerateFoodTrophyReadabilityPreview()
        {
            PreviewNeed(!_readabilityPreviewRunning && !EditorApplication.isPlayingOrWillChangePlaymode
                && !EditorApplication.isCompiling && !EditorApplication.isUpdating,
                "Run only once in idle Edit mode.");
            string project = Directory.GetParent(Application.dataPath).FullName;
            string output = Path.Combine(project, "Library", "ItemIconReadability",
                "run_" + DateTime.UtcNow.ToString("yyyyMMdd_HHmmss_fffffff"));
            PreviewNeed(!Directory.Exists(output), "Preview output already exists.");
            Directory.CreateDirectory(output);
            var report = new JObject
            {
                ["status"] = "STARTED", ["evidenceLevel"] = "Editor preview candidates, not live WebGL or gameplay acceptance",
                ["startedUtc"] = DateTime.UtcNow.ToString("O"), ["outputDirectory"] = output,
                ["assetWrites"] = false, ["modelRemapping"] = false, ["modelScaling"] = false,
                ["materialOverrides"] = false, ["candidates"] = new JArray()
            };
            var state = new ReadabilityPreviewState();
            report["stateBefore"] = state.Before.DeepClone();
            WritePreviewJson(output, report);
            _readabilityPreviewRunning = true;
            Scene preview = default;
            GameObject rig = null;
            bool lightingOverride = false;
            Exception failure = null;
            var paths = new[]
            {
                "Assets/Synty/PolygonApocalypse/Prefabs/Item/SM_Item_Can_01.prefab",
                "Assets/Synty/PolygonApocalypse/Prefabs/Props/SM_Prop_Skull_01.prefab",
                "Assets/Synty/PolygonApocalypse/Prefabs/Environment/SM_Env_Grass_Tuft_01.prefab"
            };
            JObject hashesBefore = null;
            try
            {
                EditorApplication.LockReloadAssemblies();
                state.ReloadLocked = true;
                hashesBefore = ReadabilitySourceHashes(project, paths);
                report["sourceHashesBefore"] = hashesBefore.DeepClone();
                preview = EditorSceneManager.NewPreviewScene();
                Camera camera = BuildRig(out rig, preview);
                camera.scene = preview;
                // A preview scene cannot be made active. Use the same scoped
                // lighting override as Unity's PreviewRenderUtility instead;
                // RenderSettings writes now belong to our disposable scene.
                lightingOverride = Unsupported.SetOverrideLightingSettings(preview);
                PreviewNeed(lightingOverride, "Could not isolate preview lighting settings.");
                RenderSettings.ambientMode = AmbientMode.Flat;
                RenderSettings.ambientLight = new Color(.20f, .21f, .23f, 1f);
                RenderSettings.ambientIntensity = 1f;
                RenderSettings.skybox = null;
                RenderSettings.fog = false;
                var thumbs = new List<Color[]>();
                for (int sourceIndex = 0; sourceIndex < 3; sourceIndex++)
                {
                    GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(paths[sourceIndex]);
                    PreviewNeed(prefab != null, "Missing source prefab: " + paths[sourceIndex]);
                    PreviewNeed(prefab.GetComponentsInChildren<MonoBehaviour>(true).Length == 0,
                        "Preview does not execute source scripts: " + paths[sourceIndex]);
                    GameObject instance = null;
                    try
                    {
                        instance = (GameObject)PrefabUtility.InstantiatePrefab(prefab, preview);
                        instance.hideFlags = HideFlags.HideAndDontSave;
                        instance.transform.SetParent(rig.transform, false);
                        SetLayerRecursively(instance, Layer);
                        JObject authored = PreviewAuthoredState(prefab);
                        PreviewNeed(JToken.DeepEquals(authored, PreviewAuthoredState(instance)),
                            "Clone did not preserve source scale/mesh/material bindings.");
                        GameObject secondSprig = null;
                        if (sourceIndex == 2)
                        {
                            // A small gathered bundle made from the existing green
                            // sprig. Reposition/rotate only; both source scales stay.
                            var rs = instance.GetComponentsInChildren<Renderer>(false);
                            PreviewNeed(rs.Length > 0, "Herb sprig has no renderers.");
                            Bounds b = rs[0].bounds;
                            foreach (Renderer renderer in rs.Skip(1)) b.Encapsulate(renderer.bounds);
                            secondSprig = (GameObject)PrefabUtility.InstantiatePrefab(prefab, preview);
                            secondSprig.hideFlags = HideFlags.HideAndDontSave;
                            secondSprig.transform.SetParent(instance.transform, false);
                            secondSprig.transform.localPosition = new Vector3(b.size.x * .20f, 0f, b.size.z * .10f);
                            secondSprig.transform.localRotation = Quaternion.Euler(0f, 42f, 0f) * prefab.transform.localRotation;
                            SetLayerRecursively(secondSprig, Layer);
                            PreviewNeed(JToken.DeepEquals(authored, PreviewAuthoredState(secondSprig)),
                                "Second herb sprig changed source scale/mesh/material bindings.");
                        }
                        int candidateCount = sourceIndex == 2 ? 1 : 3;
                        for (int profile = 0; profile < candidateCount; profile++)
                        {
                            string family = sourceIndex == 0 ? "food" : sourceIndex == 1 ? "trophy" : "culinaryHerbs";
                            string label = sourceIndex == 2 ? "bundle" : profile == 0 ? "baseline-own-lights" : profile == 1 ? "front-left" : "front-right";
                            float pitch = sourceIndex == 2 ? 25f : profile == 0 ? Pitch : 12f;
                            float yaw = sourceIndex == 2 ? -25f : profile == 0 ? Yaw : profile == 1 ? 145f : 215f;
                            float lightFactor = profile == 0 && sourceIndex != 2 ? 1f : .35f;
                            Light[] lights = rig.GetComponentsInChildren<Light>();
                            float[] intensities = { 1.65f, .60f, .85f, .30f };
                            PreviewNeed(lights.Length == intensities.Length, "Unexpected owned light rig.");
                            for (int l = 0; l < lights.Length; l++) lights[l].intensity = intensities[l] * lightFactor;
                            PreviewNeed(Frame(camera, instance, "item", pitch, yaw,
                                profile == 0 && sourceIndex != 2 ? RollCandidates : new[] { 0f }), "Empty candidate bounds.");
                            Capture(camera, out _); // Discard the initial shader warm-up readback.
                            byte[] png = Capture(camera, out Color[] thumb);
                            string pngPath = Path.Combine(output, family + "-" + label + ".png");
                            using (var stream = new FileStream(pngPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                                stream.Write(png, 0, png.Length);
                            thumbs.Add(thumb);
                            int visible = thumb.Count(p => p.a > .02f);
                            PreviewNeed(visible > 8 && thumb.Any(p => p.a < .01f), "Empty or opaque candidate GPU readback.");
                            var row = new JObject
                            {
                                ["id"] = family + "/" + label, ["sourcePrefab"] = paths[sourceIndex],
                                ["sourceGuid"] = AssetDatabase.AssetPathToGUID(paths[sourceIndex]),
                                ["png"] = pngPath, ["pngSha256"] = PreviewHash(pngPath),
                                ["width"] = Size, ["height"] = Size, ["gpuVisibleThumbPixels"] = visible,
                                ["cameraEuler"] = PreviewVector(camera.transform.eulerAngles),
                                ["cameraPosition"] = PreviewVector(camera.transform.position),
                                ["orthographicSize"] = camera.orthographicSize,
                                ["rendererBounds"] = new JArray(instance.GetComponentsInChildren<Renderer>(false).Select(r =>
                                    new JObject { ["center"] = PreviewVector(r.bounds.center), ["size"] = PreviewVector(r.bounds.size) })),
                                ["ownedLights"] = new JArray(lights.Select(l => new JObject
                                { ["euler"] = PreviewVector(l.transform.eulerAngles), ["intensity"] = l.intensity,
                                  ["color"] = new JArray(l.color.r, l.color.g, l.color.b), ["scene"] = l.gameObject.scene.handle.ToString() })),
                                ["authoredScaleMeshMaterials"] = authored,
                                ["sourceCopies"] = sourceIndex == 2 ? 2 : 1,
                                ["secondSprigPosition"] = secondSprig == null ? JValue.CreateNull() : PreviewVector(secondSprig.transform.localPosition),
                                ["secondSprigRotation"] = secondSprig == null ? JValue.CreateNull() : PreviewVector(secondSprig.transform.localEulerAngles),
                                ["previewSceneOnly"] = camera.scene == preview && instance.scene == preview
                                    && lights.All(l => l.gameObject.scene == preview),
                                ["authoredScalePreserved"] = true, ["authoredMaterialsPreserved"] = true,
                                ["visualDecision"] = "Await independent image critique"
                            };
                            ((JArray)report["candidates"]).Add(row);
                            WritePreviewJson(output, report);
                        }
                        if (secondSprig != null) Object.DestroyImmediate(secondSprig);
                        PreviewNeed(JToken.DeepEquals(authored, PreviewAuthoredState(instance)),
                            "Rendering changed source scale/mesh/material bindings.");
                    }
                    finally { if (instance != null) Object.DestroyImmediate(instance); }
                }
                WriteReadabilitySheet(thumbs, Path.Combine(output, "contact-sheet.png"));
                report["contactSheetSha256"] = PreviewHash(Path.Combine(output, "contact-sheet.png"));
                report["status"] = "PREVIEW_CANDIDATES_READY";
            }
            catch (Exception error) { failure = error; report["status"] = "FAIL"; report["error"] = error.ToString(); }
            finally
            {
                var cleanupErrors = new JArray();
                void Clean(Action action)
                {
                    try { action(); }
                    catch (Exception error) { cleanupErrors.Add(error.ToString()); failure = failure ?? error; }
                }
                try
                {
                    Clean(() => { if (lightingOverride) Unsupported.RestoreOverrideLightingSettings(); });
                    Clean(() => { if (rig != null) Object.DestroyImmediate(rig); });
                    Clean(() => { if (preview.IsValid()) EditorSceneManager.ClosePreviewScene(preview); });
                    Clean(() =>
                    {
                        report["restoration"] = state.RestoreAndVerify();
                        PreviewNeed((bool)report["restoration"]["restored"], "User scene/settings restoration failed.");
                    });
                    Clean(() =>
                    {
                        if (hashesBefore == null) return;
                        JObject after = ReadabilitySourceHashes(project, paths);
                        report["sourceHashesAfter"] = after;
                        report["sourceFilesUnchanged"] = JToken.DeepEquals(hashesBefore, after);
                        PreviewNeed((bool)report["sourceFilesUnchanged"], "Source assets or production PNGs changed during preview.");
                    });
                }
                finally
                {
                    Clean(state.Unlock);
                    _readabilityPreviewRunning = false;
                    if (cleanupErrors.Count > 0) { report["cleanupErrors"] = cleanupErrors; report["status"] = "FAIL"; }
                    report["finishedUtc"] = DateTime.UtcNow.ToString("O");
                    WritePreviewJson(output, report);
                }
            }
            if (failure != null) throw new InvalidOperationException("[ITEM ICON PREVIEW] See " + output, failure);
            Debug.Log("[ITEM ICON PREVIEW] Seven diagnostic candidates ready, no production PNGs written: " + output);
            return output;
        }

        private sealed class ReadabilityIconTarget
        {
            public string Id, CandidateId, AssetPath, FullPath, GuidBefore;
            public byte[] OriginalPng, OriginalMeta, GeneratedPng;
            public string CandidateSha256;
        }

        /// <summary>
        /// Focused publication of the three independently selected profiles.
        /// Generate through the preview's exact camera/light/capture path first;
        /// only fully restored candidates can reach the three production files.
        /// All other bake routes below retain their existing behavior.
        /// </summary>
        [MenuItem("Realm of Ashes/Напечь выбранные иконки еды, трофея и трав")]
        public static void BakeSelectedFoodTrophyReadabilityIcons()
        {
            PreviewNeed(!_readabilityPublicationRunning && !_readabilityPreviewRunning
                && !EditorApplication.isPlayingOrWillChangePlaymode && !EditorApplication.isCompiling && !EditorApplication.isUpdating,
                "Focused publication requires one idle Edit-mode Editor.");
            string project = Directory.GetParent(Application.dataPath).FullName;
            string output = Path.Combine(project, "Library", "ItemIconReadability", "publication_" + DateTime.UtcNow.ToString("yyyyMMdd_HHmmss_fffffff"));
            Directory.CreateDirectory(output);
            var targets = new[] {
                new ReadabilityIconTarget { Id = "food", CandidateId = "food/baseline-own-lights" },
                new ReadabilityIconTarget { Id = "trophy", CandidateId = "trophy/front-left" },
                new ReadabilityIconTarget { Id = "culinaryHerbs", CandidateId = "culinaryHerbs/bundle" }
            };
            var report = new JObject { ["schema"] = "roa.selectedItemIconPublication.v1", ["status"] = "STARTING",
                ["startedUtc"] = DateTime.UtcNow.ToString("O"), ["outputDirectory"] = output,
                ["scope"] = "Only food, trophy and culinaryHerbs icon PNGs and their own TextureImporter metadata; no model/catalog/scene changes",
                ["assetWritesStarted"] = false, ["runtimeIconCachesInvalidated"] = false, ["targets"] = new JArray() };
            var state = new ReadabilityPreviewState();
            report["stateBefore"] = state.Before.DeepClone();
            Exception failure = null; bool writesStarted = false, reloadLocked = false;
            _readabilityPublicationRunning = true;
            try
            {
                string allowedDirectory = Path.GetFullPath(Path.Combine(project, "Assets/Resources/RealmUi/items"));
                foreach (ReadabilityIconTarget target in targets)
                {
                    target.AssetPath = OutDir + "/item_" + target.Id + ".png";
                    target.FullPath = Path.GetFullPath(Path.Combine(project, target.AssetPath));
                    PreviewNeed(string.Equals(Path.GetDirectoryName(target.FullPath), allowedDirectory, StringComparison.OrdinalIgnoreCase)
                        && new[] { "item_food.png", "item_trophy.png", "item_culinaryHerbs.png" }.Contains(Path.GetFileName(target.FullPath)), "Unexpected publication destination.");
                    bool hasPng = File.Exists(target.FullPath), hasMeta = File.Exists(target.FullPath + ".meta");
                    PreviewNeed(hasPng == hasMeta, "Incomplete existing PNG/meta pair: " + target.AssetPath);
                    PreviewNeed(target.Id == "culinaryHerbs" || hasPng, "Missing existing approved base icon: " + target.Id);
                    target.OriginalPng = hasPng ? File.ReadAllBytes(target.FullPath) : null;
                    target.OriginalMeta = hasMeta ? File.ReadAllBytes(target.FullPath + ".meta") : null;
                    target.GuidBefore = hasPng ? AssetDatabase.AssetPathToGUID(target.AssetPath) : null;
                    PreviewNeed(!hasPng || !string.IsNullOrEmpty(target.GuidBefore), "Existing icon has no imported GUID: " + target.Id);
                    if (hasPng) { File.WriteAllBytes(Path.Combine(output, "before-item_" + target.Id + ".png"), target.OriginalPng);
                        File.WriteAllBytes(Path.Combine(output, "before-item_" + target.Id + ".png.meta"), target.OriginalMeta); }
                }
                // This is the same renderer used by the independent candidate
                // critique, including shader warm-up, supersampling and alpha.
                string previewOutput = GenerateFoodTrophyReadabilityPreview();
                JObject previewReport = JObject.Parse(File.ReadAllText(Path.Combine(previewOutput, "report.json")));
                PreviewNeed((string)previewReport["status"] == "PREVIEW_CANDIDATES_READY"
                    && (bool)previewReport["restoration"]["restored"] && (bool)previewReport["sourceFilesUnchanged"], "Candidate render/restoration did not pass.");
                report["previewOutput"] = previewOutput; report["previewReportSha256"] = PreviewHash(Path.Combine(previewOutput, "report.json"));
                foreach (ReadabilityIconTarget target in targets)
                {
                    JObject candidate = ((JArray)previewReport["candidates"]).Cast<JObject>().Single(row => (string)row["id"] == target.CandidateId);
                    string candidatePath = Path.GetFullPath((string)candidate["png"]);
                    PreviewNeed(candidatePath.StartsWith(Path.GetFullPath(previewOutput) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase), "Candidate PNG escaped its owned output.");
                    target.CandidateSha256 = (string)candidate["pngSha256"];
                    PreviewNeed(PreviewHash(candidatePath) == target.CandidateSha256 && (bool)candidate["authoredScalePreserved"]
                        && (bool)candidate["authoredMaterialsPreserved"] && (bool)candidate["previewSceneOnly"], "Selected candidate changed or failed authored-state checks.");
                    target.GeneratedPng = File.ReadAllBytes(candidatePath);
                    PreviewNeed(SameFileBytes(target.FullPath, target.OriginalPng) && SameFileBytes(target.FullPath + ".meta", target.OriginalMeta),
                        "Production icon changed during candidate rendering: " + target.Id);
                }
                // Everything is rendered and checked before the first write.
                report["beforeTargets"] = new JArray(targets.Select(target => new JObject {
                    ["assetPath"] = target.AssetPath, ["pngSha256"] = PreviewHash(target.FullPath),
                    ["metadataSha256"] = PreviewHash(target.FullPath + ".meta"), ["guid"] = target.GuidBefore,
                    ["candidateId"] = target.CandidateId, ["candidateSha256"] = target.CandidateSha256,
                    ["backupExists"] = target.OriginalPng != null }));
                report["status"] = "READY_TO_PUBLISH_THREE";
                report["interruptionNotice"] = "This checkpoint precedes production writes. A native interruption after it can leave a partial publication; use the preserved before files and compare actual target hashes.";
                File.WriteAllText(Path.Combine(output, "publication.json"), report.ToString(Newtonsoft.Json.Formatting.Indented));
                EditorApplication.LockReloadAssemblies(); reloadLocked = true;
                foreach (ReadabilityIconTarget target in targets)
                {
                    writesStarted = true; report["assetWritesStarted"] = true;
                    File.WriteAllBytes(target.FullPath, target.GeneratedPng);
                }
                foreach (ReadabilityIconTarget target in targets)
                {
                    AssetDatabase.ImportAsset(target.AssetPath, ImportAssetOptions.ForceSynchronousImport | ImportAssetOptions.ForceUpdate);
                    ApplyImportSettings(target.AssetPath);
                    var imported = AssetDatabase.LoadAssetAtPath<Texture2D>(target.AssetPath);
                    string guid = AssetDatabase.AssetPathToGUID(target.AssetPath);
                    PreviewNeed(imported != null && imported.width == Size && imported.height == Size, "Focused icon import failed: " + target.Id);
                    PreviewNeed(PreviewHash(target.FullPath) == target.CandidateSha256, "Published PNG differs from the rendered candidate: " + target.Id);
                    PreviewNeed(string.IsNullOrEmpty(target.GuidBefore) || guid == target.GuidBefore, "Existing icon GUID changed: " + target.Id);
                    ((JArray)report["targets"]).Add(new JObject { ["id"] = target.Id, ["candidateId"] = target.CandidateId,
                        ["assetPath"] = target.AssetPath, ["sourcePrefab"] = ((JArray)previewReport["candidates"]).Cast<JObject>().Single(row => (string)row["id"] == target.CandidateId)["sourcePrefab"],
                        ["pngSha256"] = PreviewHash(target.FullPath), ["candidateSha256"] = target.CandidateSha256,
                        ["metadataSha256"] = PreviewHash(target.FullPath + ".meta"), ["guidBefore"] = target.GuidBefore,
                        ["guidAfter"] = guid, ["importedWidth"] = imported.width, ["importedHeight"] = imported.height,
                        ["originalPngBackup"] = target.OriginalPng == null ? null : Path.Combine(output, "before-item_" + target.Id + ".png") });
                }
                // Candidate provenance includes all source dependencies, the
                // producer and fiber icon. Only these three PNGs may differ.
                foreach (JProperty source in ((JObject)previewReport["sourceHashesAfter"]).Properties())
                    if (!targets.Any(target => target.AssetPath == source.Name))
                        PreviewNeed(PreviewHash(Path.Combine(project, source.Name)) == source.Value.Value<string>(), "Publication changed another source: " + source.Name);
                report["restoration"] = state.RestoreAndVerify();
                PreviewNeed((bool)report["restoration"]["restored"], "Focused publication changed user scenes/settings.");
                report["status"] = "PUBLISHED_THREE_SELECTED_ICONS";
                report["unrelatedDependenciesUnchanged"] = true;
                report["nextAcceptance"] = "Actual affected-family icon API/GPU/tier/mapping check and independent critique; no live UI/WebGL acceptance is implied.";
            }
            catch (Exception error)
            {
                failure = error; report["status"] = "FAIL"; report["error"] = error.ToString();
                if (writesStarted)
                {
                    var rollbackErrors = new JArray();
                    foreach (ReadabilityIconTarget target in targets)
                        try
                        {
                            if (target.OriginalPng != null) { File.WriteAllBytes(target.FullPath, target.OriginalPng); File.WriteAllBytes(target.FullPath + ".meta", target.OriginalMeta);
                                AssetDatabase.ImportAsset(target.AssetPath, ImportAssetOptions.ForceSynchronousImport | ImportAssetOptions.ForceUpdate); }
                            else { AssetDatabase.DeleteAsset(target.AssetPath);
                                if (File.Exists(target.FullPath)) File.Delete(target.FullPath); if (File.Exists(target.FullPath + ".meta")) File.Delete(target.FullPath + ".meta"); }
                            PreviewNeed(SameFileBytes(target.FullPath, target.OriginalPng) && SameFileBytes(target.FullPath + ".meta", target.OriginalMeta), "Rollback hash differs: " + target.Id);
                        }
                        catch (Exception rollbackError) { rollbackErrors.Add(rollbackError.ToString()); }
                    report["rollbackRestoredOriginalFiles"] = rollbackErrors.Count == 0; report["rollbackErrors"] = rollbackErrors;
                }
            }
            finally
            {
                try { report["restoration"] = state.RestoreAndVerify();
                    PreviewNeed((bool)report["restoration"]["restored"], "Focused publication changed user scenes/settings."); }
                catch (Exception restoreError) { failure = failure ?? restoreError; report["status"] = "FAIL"; report["restorationError"] = restoreError.ToString(); }
                finally { if (reloadLocked) EditorApplication.UnlockReloadAssemblies(); _readabilityPublicationRunning = false;
                    report["finishedUtc"] = DateTime.UtcNow.ToString("O");
                    File.WriteAllText(Path.Combine(output, "publication.json"), report.ToString(Newtonsoft.Json.Formatting.Indented)); }
            }
            if (failure != null) throw new InvalidOperationException("[ITEM ICON PUBLICATION] See " + output, failure);
            Debug.Log("[ITEM ICON PUBLICATION] Three selected icons published: " + output);
        }

        private static bool SameFileBytes(string path, byte[] expected) => expected == null ? !File.Exists(path)
            : File.Exists(path) && File.ReadAllBytes(path).SequenceEqual(expected);

        private static void PreviewNeed(bool condition, string message)
        { if (!condition) throw new InvalidOperationException("[ITEM ICON PREVIEW] " + message); }

        private static JArray PreviewVector(Vector3 value) => new JArray(value.x, value.y, value.z);

        private static string PreviewHash(string path)
        {
            if (!File.Exists(path)) return null;
            using (var stream = File.OpenRead(path))
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
        }

        private static void WritePreviewJson(string output, JObject report)
        { File.WriteAllText(Path.Combine(output, "report.json"), report.ToString(Newtonsoft.Json.Formatting.Indented)); }

        private static JObject PreviewAuthoredState(GameObject source)
        {
            string Binding(Object asset)
            {
                if (asset == null) return null;
                PreviewNeed(AssetDatabase.TryGetGUIDAndLocalFileIdentifier(asset, out string guid, out long id), "Source binding is not a persistent asset.");
                return guid + ":" + id;
            }
            return new JObject
            {
                ["scales"] = new JArray(source.GetComponentsInChildren<Transform>(true).Select(t => PreviewVector(t.localScale))),
                ["meshes"] = new JArray(source.GetComponentsInChildren<MeshFilter>(true).Select(f => Binding(f.sharedMesh))),
                ["rendererMaterials"] = new JArray(source.GetComponentsInChildren<Renderer>(true).Select(r => new JArray(r.sharedMaterials.Select(Binding))))
            };
        }

        private static JObject ReadabilitySourceHashes(string project, string[] prefabs)
        {
            var paths = new SortedSet<string>(StringComparer.Ordinal);
            foreach (string path in AssetDatabase.GetDependencies(prefabs, true))
                if (path.StartsWith("Assets/", StringComparison.Ordinal)) { paths.Add(path); if (File.Exists(Path.Combine(project, path + ".meta"))) paths.Add(path + ".meta"); }
            foreach (string path in new[] { "Assets/Editor/RoaItemRenderBaker.cs", "Assets/Editor/RoaItemRenderBaker.cs.meta",
                "Assets/Resources/RealmUi/items/item_food.png", "Assets/Resources/RealmUi/items/item_trophy.png",
                "Assets/Resources/RealmUi/items/item_fiber.png", "Assets/Resources/RealmUi/items/item_culinaryHerbs.png",
                "Library/ScriptAssemblies/Assembly-CSharp.dll", "Library/ScriptAssemblies/Assembly-CSharp-Editor.dll" }) paths.Add(path);
            return new JObject(paths.Select(path => new JProperty(path, PreviewHash(Path.Combine(project, path)))));
        }

        private static void WriteReadabilitySheet(List<Color[]> thumbs, string path)
        {
            const int columns = 4, cell = 128;
            int rows = (thumbs.Count + columns - 1) / columns;
            var sheet = new Texture2D(columns * cell, rows * cell, TextureFormat.RGBA32, false);
            try
            {
                var pixels = new Color[sheet.width * sheet.height];
                for (int y = 0; y < sheet.height; y++)
                for (int x = 0; x < sheet.width; x++)
                    pixels[y * sheet.width + x] = ((x / 8 + y / 8) & 1) == 0 ? new Color(.12f, .13f, .14f, 1f) : new Color(.19f, .20f, .21f, 1f);
                for (int i = 0; i < thumbs.Count; i++)
                for (int y = 0; y < cell; y++)
                for (int x = 0; x < cell; x++)
                {
                    int destination = ((rows - 1 - i / columns) * cell + y) * sheet.width + i % columns * cell + x;
                    Color p = thumbs[i][y * Thumb / cell * Thumb + x * Thumb / cell];
                    pixels[destination] = Color.Lerp(pixels[destination], p, p.a);
                }
                sheet.SetPixels(pixels); sheet.Apply(false, false);
                byte[] bytes = sheet.EncodeToPNG();
                using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None)) stream.Write(bytes, 0, bytes.Length);
            }
            finally { Object.DestroyImmediate(sheet); }
        }

        private sealed class ReadabilityPreviewState
        {
            private readonly RenderTexture _target = RenderTexture.active;
            private readonly bool _srgb = GL.sRGBWrite;
            private readonly JObject _scenes = PreviewScenes();
            private readonly JObject _settings = PreviewSettings();
            private readonly string _renderSettings = EditorJsonUtility.ToJson(Unsupported.GetRenderSettings());
            public bool ReloadLocked;
            public readonly JObject Before;
            public ReadabilityPreviewState()
            { Before = new JObject { ["scenes"] = _scenes.DeepClone(), ["settings"] = _settings.DeepClone(), ["renderSettings"] = _renderSettings }; }
            public JObject RestoreAndVerify()
            {
                RenderTexture.active = _target; GL.sRGBWrite = _srgb;
                JObject scenes = PreviewScenes(), settings = PreviewSettings();
                bool renderSettingsMatch = _renderSettings == EditorJsonUtility.ToJson(Unsupported.GetRenderSettings());
                return new JObject { ["restored"] = JToken.DeepEquals(_scenes, scenes) && JToken.DeepEquals(_settings, settings) && renderSettingsMatch,
                    ["sceneSetupUnchanged"] = JToken.DeepEquals(_scenes, scenes), ["settingsUnchanged"] = JToken.DeepEquals(_settings, settings),
                    ["renderSettingsUnchanged"] = renderSettingsMatch, ["afterScenes"] = scenes, ["afterSettings"] = settings };
            }
            public void Unlock() { if (ReloadLocked) { EditorApplication.UnlockReloadAssemblies(); ReloadLocked = false; } }
            private static JObject PreviewScenes() => new JObject
            {
                ["setup"] = new JArray(EditorSceneManager.GetSceneManagerSetup().Select(s => new JObject { ["path"] = s.path, ["active"] = s.isActive, ["loaded"] = s.isLoaded })),
                ["scenes"] = new JArray(Enumerable.Range(0, SceneManager.sceneCount).Select(i => { Scene s = SceneManager.GetSceneAt(i);
                    return new JObject { ["handle"] = s.handle.ToString(), ["path"] = s.path, ["dirty"] = s.isDirty, ["roots"] = s.rootCount }; }))
            };
            private static JObject PreviewSettings()
            {
                var urp = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
                var prefs = new JObject();
                foreach (string key in new[] { "roa.graphicsQuality", "roa.deviceId", "roa.cameraDistance.v4", "roa.firstRunCoach.v1", "roa.craft.useFocus" })
                    prefs[key] = new JObject { ["present"] = PlayerPrefs.HasKey(key), ["string"] = PlayerPrefs.GetString(key, ""), ["int"] = PlayerPrefs.GetInt(key, int.MinValue), ["float"] = PlayerPrefs.GetFloat(key, float.MinValue) };
                return new JObject { ["qualityLevel"] = QualitySettings.GetQualityLevel(), ["vSync"] = QualitySettings.vSyncCount,
                    ["targetFrameRate"] = Application.targetFrameRate, ["pipeline"] = GraphicsSettings.currentRenderPipeline != null ? GraphicsSettings.currentRenderPipeline.GetEntityId().ToString() : null,
                    ["urpScale"] = urp == null ? JValue.CreateNull() : (JToken)urp.renderScale, ["preferences"] = prefs };
            }
        }

        [MenuItem("Realm of Ashes/Напечь рендеры предметов")]
        public static void Run() { Bake(ReadCatalogIds()); }

        /// <summary>
        /// Только перечисленные предметы (ROA_ITEM_BAKE_IDS=moped,pickup), чтобы новый
        /// предмет не перепекал весь каталог. Пакетный запуск: -executeMethod … RunSelected -quit.
        /// </summary>
        public static void RunSelected()
        {
            var ids = new List<string>();
            foreach (string id in (System.Environment.GetEnvironmentVariable("ROA_ITEM_BAKE_IDS") ?? string.Empty).Split(','))
                if (!string.IsNullOrWhiteSpace(id)) ids.Add(id.Trim());
            Bake(ids);
        }

        /// <summary>Только материалы тиров (data/kromka/tiers.json): сырьё и полуфабрикаты T1–T5.</summary>
        [MenuItem("Realm of Ashes/Напечь рендеры материалов тиров")]
        public static void RunTierMaterials()
        {
            // Метка тира зависит от каталога сервера (тир, облик): берём его, как сервер.
            RoaTierCraftCaptureProbe.LoadServerCatalogs();
            Bake(ReadTierMaterialIds());
        }

        private static void Bake(List<string> ids)
        {
            if (ids.Count == 0)
            {
                Debug.LogError("[ITEM BAKE] каталог предметов не прочитан: " + Path.GetFullPath(CatalogPath));
                return;
            }

            Directory.CreateDirectory(OutDir);
            GameObject rig = null;
            var baked = new List<string>();
            var skipped = new List<string>();
            var thumbs = new List<Color[]>();
            var thumbNames = new List<string>();

            // Освещение сцены — часть кадра, а ambient у открытых сцен разный
            // (0.38 у карты против 0.78 у каравана). Без фиксации партия зависела бы
            // от того, что сейчас открыто в редакторе, и перепечка меняла бы яркость
            // случайным образом. Возвращаем всё как было в finally.
            AmbientMode savedMode = RenderSettings.ambientMode;
            Color savedAmbient = RenderSettings.ambientLight;
            float savedIntensity = RenderSettings.ambientIntensity;
            Material savedSkybox = RenderSettings.skybox;
            bool savedFog = RenderSettings.fog;
            try
            {
                RenderSettings.ambientMode = AmbientMode.Flat;
                RenderSettings.ambientLight = new Color(0.34f, 0.35f, 0.38f, 1f);
                RenderSettings.ambientIntensity = 1f;
                RenderSettings.skybox = null;
                RenderSettings.fog = false;

                Camera camera = BuildRig(out rig);
                // Прогрев: в пакетном режиме первый кадр с впервые встреченными
                // вариантами шейдеров выходит белым силуэтом — снимаем его и выбрасываем.
                GameObject warm = Instantiate(ids[0], out GameObject warmFocus, out string warmKind);
                if (warm != null)
                {
                    try
                    {
                        warm.transform.SetParent(rig.transform, false);
                        SetLayerRecursively(warm, Layer);
                        if (warmFocus != warm) HideOutside(warm, warmFocus);
                        if (Frame(camera, warmFocus, warmKind)) Capture(camera, out _);
                    }
                    finally { Object.DestroyImmediate(warm); }
                }
                foreach (string id in ids)
                {
                    byte[] png = ReadInventoryIllustration(id, out Color[] thumb);
                    if (png == null)
                    {
                        GameObject instance = Instantiate(id, out GameObject focus, out string kind);
                        if (instance == null) { skipped.Add(id); continue; }
                        try
                        {
                            instance.transform.SetParent(rig.transform, false);
                            SetLayerRecursively(instance, Layer);
                            if (focus != instance) HideOutside(instance, focus);
                            if (!Frame(camera, focus, kind)) { skipped.Add(id); continue; }
                            png = Capture(camera, out thumb);
                        }
                        finally { Object.DestroyImmediate(instance); }
                    }
                    thumbs.Add(thumb); thumbNames.Add(id);
                    File.WriteAllBytes(Path.Combine(OutDir, "item_" + id + ".png"), png);
                    baked.Add(id);
                }
            }
            finally
            {
                if (rig != null) Object.DestroyImmediate(rig);
                RenderSettings.ambientMode = savedMode;
                RenderSettings.ambientLight = savedAmbient;
                RenderSettings.ambientIntensity = savedIntensity;
                RenderSettings.skybox = savedSkybox;
                RenderSettings.fog = savedFog;
            }

            AssetDatabase.Refresh();
            foreach (string id in baked) ApplyImportSettings(Path.Combine(OutDir, "item_" + id + ".png"));
            AssetDatabase.Refresh();

            WriteContactSheet(thumbs);

            Debug.Log("[ITEM BAKE] напечено " + baked.Count + " из " + ids.Count
                      + "; без модели: " + (skipped.Count == 0 ? "нет" : string.Join(", ", skipped))
                      + "; контрольный лист: " + SheetPath);
        }

        private static byte[] ReadInventoryIllustration(string itemId, out Color[] thumb)
        {
            thumb = null;
            const string resourceIcons = "Assets/Synty/InterfaceApocalypseHUD/Sprites/Icons_Resources/";
            string path;
            switch (itemId)
            {
                case "alloyPlate": path = resourceIcons + "ICON_SM_Prop_MetalSheet_01.png"; break;
                case "silver": path = resourceIcons + "ICON_SM_Prop_Money_Strapped_04.png"; break;
                case "leather": path = "../source-assets/items/leather-dust-inventory.png"; break;
                default: return null;
            }
            var original = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            Texture2D icon = null;
            try
            {
                if (!original.LoadImage(File.ReadAllBytes(path)) || original.width != original.height
                    || original.width < Size || original.width % Size != 0)
                    throw new InvalidDataException("Invalid inventory illustration: " + path);
                Color[] pixels = BoxSample(original.GetPixels(), original.width, Size);
                icon = new Texture2D(Size, Size, TextureFormat.RGBA32, false);
                icon.SetPixels(pixels);
                icon.Apply(false, false);
                thumb = BoxSample(icon.GetPixels(), Size, Thumb);
                return icon.EncodeToPNG();
            }
            finally
            {
                if (icon != null) Object.DestroyImmediate(icon);
                Object.DestroyImmediate(original);
            }
        }

        private static List<string> ReadCatalogIds()
        {
            var ids = new List<string>();
            if (!File.Exists(CatalogPath)) return ids;
            var catalog = JObject.Parse(File.ReadAllText(CatalogPath));
            foreach (JToken row in catalog["items"] as JArray ?? new JArray())
            {
                string id = row["id"]?.ToString();
                if (!string.IsNullOrEmpty(id)) ids.Add(id);
            }
            foreach (string id in ReadTierMaterialIds())
                if (!ids.Contains(id)) ids.Add(id);
            return ids;
        }

        /// <summary>Материалы тиров не лежат в items.json: сервер разворачивает их из tiers.json.</summary>
        private static List<string> ReadTierMaterialIds()
        {
            var ids = new List<string>();
            string path = Path.Combine(Path.GetDirectoryName(CatalogPath), "tiers.json");
            if (!File.Exists(path)) return ids;
            foreach (JToken family in JObject.Parse(File.ReadAllText(path))["families"] as JArray ?? new JArray())
                foreach (string kind in new[] { "raw", "refined" })
                    foreach (JToken id in family[kind]?["ids"] as JArray ?? new JArray())
                        ids.Add(id.ToString());
            return ids;
        }

        /// <summary>
        /// Путь модели спрашиваем у самой игры: RoaGroundItems.ModelPath приватен,
        /// но он единственный держит порядок разрешения (каталог Кромки, библиотека,
        /// оружие, снаряжение). Собственная копия таблиц устарела бы молча.
        /// </summary>
        private static string ModelUrl(string itemId, out string kind)
        {
            MethodInfo method = typeof(RoaGroundItems).GetMethod(
                "ModelPath", BindingFlags.NonPublic | BindingFlags.Static);
            if (method == null)
            {
                // Переименовали резолвер — печка обязана упасть с внятной причиной,
                // а не тихо пропустить все 84 предмета как «без модели».
                throw new System.MissingMethodException(
                    "RoaGroundItems.ModelPath не найден: печка иконок потеряла источник путей к моделям.");
            }
            object[] args = { itemId, null };
            string url = (string)method.Invoke(null, args);
            kind = args[1] as string ?? string.Empty;
            return url ?? string.Empty;
        }

        /// <summary>
        /// Возвращает экземпляр модели и ветку, которую надо снять. Для библиотеки
        /// это разные объекты: вынуть узел наружу нельзя — Unity запрещает
        /// перестраивать иерархию префаб-экземпляра, и попытка молча ничего не даёт.
        /// Поэтому соседей не отрываем, а гасим.
        /// </summary>
        private static GameObject Instantiate(string itemId, out GameObject focus, out string kind)
        {
            focus = null;
            if (itemId == "repairKit")
            {
                kind = "repairKit";
                focus = CreateRepairKitDisplay();
                return focus;
            }
            GameObject apocalypse = PackPrefab(itemId, out kind);
            if (apocalypse != null)
            {
                var packInstance = (GameObject)PrefabUtility.InstantiatePrefab(apocalypse);
                if (packInstance != null)
                {
                    packInstance.hideFlags = HideFlags.HideAndDontSave;
                    RoaApocalypseModels.MarkItem(packInstance, itemId);
                    // «Лом» on the icon wears the same metal plates as on the player.
                    if (itemId == "metalArmor") RoaApocalypseCharacterSkin.DressMetalArmorAtRest(packInstance);
                    foreach (Animator animator in packInstance.GetComponentsInChildren<Animator>(true))
                        animator.enabled = false;
                    focus = packInstance;
                    return packInstance;
                }
            }
            string url = ModelUrl(itemId, out kind);
            if (string.IsNullOrEmpty(url)) return null;

            // /assets/models/X.glb?v=... -> Assets/Prefabs/Models/X.prefab
            // Версию в запросе обязательно срезать явно: каталоги предметов и
            // снаряжения отдают путь с "?v=...", и стоит версии однажды получить
            // точку, как расширение срежется не там и треть путей уедет в никуда.
            int query = url.IndexOf('?');
            if (query >= 0) url = url.Substring(0, query);
            string relative = url.StartsWith("/assets/models/") ? url.Substring("/assets/models/".Length) : url;
            string prefabPath = "Assets/Prefabs/Models/" + Path.ChangeExtension(relative, ".prefab").Replace('\\', '/');
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath);
            if (prefab == null) return null;

            var instance = (GameObject)PrefabUtility.InstantiatePrefab(prefab);
            if (instance == null) return null;
            instance.hideFlags = HideFlags.HideAndDontSave;
            focus = instance;
            if (itemId == "blue") kind = "blueCassette";
            if (kind != "library") return instance;

            // Библиотека держит два десятка предметов в одной сцене — снимаем одну ветку.
            string libraryId = LibraryAlias(itemId);
            Transform wanted = FindDeep(instance.transform, "ground_item_" + libraryId);
            if (wanted == null) { Object.DestroyImmediate(instance); return null; }
            focus = wanted.gameObject;
            return instance;
        }

        // The inventory photograph groups two full-size tools. Neither prefab is resized.
        private static GameObject CreateRepairKitDisplay()
        {
            const string source = "Assets/Synty/PolygonApocalypse/Prefabs/";
            var drill = AssetDatabase.LoadAssetAtPath<GameObject>(source + "Props/SM_Prop_Drill_01.prefab");
            var tape = AssetDatabase.LoadAssetAtPath<GameObject>(source + "Item/SM_Item_Tape_01.prefab");
            if (drill == null || tape == null) throw new FileNotFoundException("Missing repair kit inventory props.");
            var display = new GameObject("Repair kit photograph") { hideFlags = HideFlags.HideAndDontSave };
            try
            {
                var drillInstance = Object.Instantiate(drill, display.transform, false);
                // Aim the protruding bit along +Z independent of the FBX import axis.
                if (drillInstance.GetComponentInChildren<Renderer>().bounds.center.z < drillInstance.transform.position.z)
                    drillInstance.transform.Rotate(0f, 180f, 0f);
                var tapeInstance = Object.Instantiate(tape, display.transform, false);
                var tapeBounds = tapeInstance.GetComponentInChildren<Renderer>().bounds;
                tapeInstance.transform.localPosition += new Vector3(.2f, -tapeBounds.min.y, .04f);
                return display;
            }
            catch
            {
                Object.DestroyImmediate(display);
                throw;
            }
        }

        private static GameObject PackPrefab(string itemId, out string kind)
        {
            kind = "item";
            // Render the locally imported canonical cartridge via ModelUrl.
            if (itemId == "blue") return null;
            GameObject weapon = RoaApocalypseModels.Weapon(itemId);
            if (weapon != null) { kind = "weapon"; return weapon; }
            switch (itemId)
            {
                case "leather": case "metalArmor": case "ballisticVest":
                case "combatArmor": case "heavyArmor": case "hazmatSuit":
                case "energySuit":
                    kind = "equipment";
                    return RoaApocalypseModels.CharacterOutfit(false, itemId);
                case "backpack": kind = "equipment"; return RoaApocalypseModels.BackpackAttachment;
                case "weldedHelmet": case "helmet": case "tacticalHelmet":
                case "assaultHelmet": case "preWarHelmet": kind = "equipment";
                    return RoaApocalypseModels.Item(itemId);
                case "boots": kind = "footwear";
                    return RoaApocalypseModels.CharacterOutfit(false, "default");
                case "scoutBoots": kind = "footwear";
                    return RoaApocalypseModels.CharacterOutfit(true, "default");
                case "reinforcedBoots": kind = "footwear";
                    return RoaApocalypseModels.CharacterOutfit(false, "soldier");
                case "assaultBoots": kind = "footwear";
                    return RoaApocalypseModels.CharacterOutfit(false, "riot");
            }
            GameObject item = RoaApocalypseModels.Item(itemId);
            if (item != null) return item;
            GameObject vehicle = RoaApocalypseModels.Vehicle(itemId);
            if (vehicle != null) { kind = "vehicle"; return vehicle; }
            return null;
        }

        /// <summary>Гасит всё, что не входит в снимаемую ветку.</summary>
        private static void HideOutside(GameObject instance, GameObject focus)
        {
            foreach (Renderer renderer in instance.GetComponentsInChildren<Renderer>(true))
            {
                bool inside = renderer.transform == focus.transform
                              || renderer.transform.IsChildOf(focus.transform);
                renderer.enabled = inside;
            }
        }

        private static string LibraryAlias(string itemId)
        {
            FieldInfo field = typeof(RoaGroundItems).GetField(
                "LibraryAliases", BindingFlags.NonPublic | BindingFlags.Static);
            var aliases = field?.GetValue(null) as Dictionary<string, string>;
            return aliases != null && aliases.TryGetValue(itemId, out string alias) ? alias : itemId;
        }

        private static Transform FindDeep(Transform root, string name)
        {
            if (root.name == name) return root;
            foreach (Transform child in root)
            {
                Transform found = FindDeep(child, name);
                if (found != null) return found;
            }
            return null;
        }

        private static Camera BuildRig(out GameObject rig, Scene previewScene = default)
        {
            // Далеко под миром, но не настолько, чтобы терять точность float:
            // превью персонажа стоит на -10000, арт оружия на -10500.
            rig = new GameObject("RoaItemRenderRig") { hideFlags = HideFlags.HideAndDontSave };
            if (previewScene.IsValid()) SceneManager.MoveGameObjectToScene(rig, previewScene);
            rig.transform.position = previewScene.IsValid() ? Vector3.zero : new Vector3(0f, -12000f, 0f);

            var cameraGo = new GameObject("BakeCamera") { hideFlags = HideFlags.HideAndDontSave };
            cameraGo.transform.SetParent(rig.transform, false);
            Camera camera = cameraGo.AddComponent<Camera>();
            camera.enabled = false;
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = new Color(0f, 0f, 0f, 0f);
            camera.orthographic = true;
            camera.cullingMask = 1 << Layer;
            camera.nearClipPlane = 0.01f;
            camera.farClipPlane = 50f;
            camera.allowHDR = false;   // в HDR-буфере URP нет альфы — иначе чёрный квадрат
            camera.allowMSAA = false;
            UniversalAdditionalCameraData data = camera.GetUniversalAdditionalCameraData();
            data.renderPostProcessing = false;  // пост-обработка затёрла бы альфу единицей
            data.antialiasing = AntialiasingMode.None;
            data.renderShadows = false;

            // Альбедо у здешних материалов тёмное (у оружия средняя яркость 35/255),
            // а плитка карточки и того темнее — поэтому rim поднят выше fill: он
            // единственный отделяет силуэт от фона. Четвёртый свет снизу — вместо
            // отражения от пола, которого у висящего в пустоте предмета нет, иначе
            // низ силуэта проваливается в черноту.
            AddLight(rig, new Vector3(38f, -28f, 0f), new Color(1f, 0.96f, 0.89f), 1.65f);
            AddLight(rig, new Vector3(16f, 142f, 0f), new Color(0.72f, 0.82f, 1f), 0.60f);
            AddLight(rig, new Vector3(-24f, 214f, 0f), new Color(1f, 0.78f, 0.55f), 0.85f);
            AddLight(rig, new Vector3(-58f, 24f, 0f), new Color(0.78f, 0.82f, 0.88f), 0.30f);
            return camera;
        }

        private static void AddLight(GameObject rig, Vector3 euler, Color color, float intensity)
        {
            var go = new GameObject("BakeLight") { hideFlags = HideFlags.HideAndDontSave };
            go.transform.SetParent(rig.transform, false);
            go.transform.localRotation = Quaternion.Euler(euler);
            Light light = go.AddComponent<Light>();
            light.type = LightType.Directional;
            light.color = color;
            light.intensity = intensity;
            light.shadows = LightShadows.None;
            light.cullingMask = 1 << Layer;
        }

        /// <summary>
        /// Ставит камеру так, чтобы предмет занял кадр целиком. Поворачиваем камеру,
        /// а не модель: иначе лежачие предметы встают под случайным углом.
        /// Возвращает false, если рендерить нечего.
        /// </summary>
        private static bool Frame(Camera camera, GameObject instance, string kind,
            float? overridePitch = null, float? overrideYaw = null, float[] overrideRolls = null)
        {
            var renderers = instance.GetComponentsInChildren<Renderer>(false);
            if (renderers.Length == 0) return false;
            foreach (Renderer renderer in renderers)
            {
                // У скинов границы в edit mode бывают устаревшие, пока их не пересчитают.
                if (renderer is SkinnedMeshRenderer skinned) skinned.updateWhenOffscreen = true;
            }

            Bounds bounds = renderers[0].bounds;
            for (int i = 1; i < renderers.Length; i++) bounds.Encapsulate(renderers[i].bounds);
            if (bounds.extents.sqrMagnitude <= 0f) return false;
            if (kind == "footwear")
            {
                float height = bounds.size.y;
                bounds.center = new Vector3(bounds.center.x,
                    bounds.min.y + height * 0.16f, bounds.center.z);
                bounds.size = new Vector3(height * 0.30f, height * 0.30f,
                    height * 0.30f);
            }

            // Наклон кадра подбираем, а не задаём таблицей по семействам: длинные
            // предметы (ствол при соотношении 5.5:1 занимает пятую часть квадрата)
            // укладываются по диагонали ячейки и вырастают вдвое, а компактным
            // подбор сам вернёт ноль. Критерий — минимальная сторона квадрата,
            // в который предмет вписывается.
            // Снаряжение — это одежда, сшитая по телу: у неё нет лежачей позы, и
            // взгляд сверху-сбоку показывает пустую изнанку. Почти фронтальный
            // ракурс читается как вещь на витрине, а не как оболочка.
            bool worn = kind == "equipment" || kind == "equipment-catalog"
                || kind == "footwear";
            float pitch = overridePitch ?? (worn ? 6f : Pitch);
            float yaw = overrideYaw ?? (worn ? -16f : Yaw);

            if (kind == "blueCassette" || kind == "repairKit")
            {
                // Photograph the cassette's blue front insert or the drill beside its tape.
                bool cassette = kind == "blueCassette";
                pitch = overridePitch ?? (cassette ? 13f : 48f);
                yaw = overrideYaw ?? (cassette ? 168f : -109f);
                if (overrideRolls == null) overrideRolls = new[] { 0f };
            }

            Quaternion rotation = Quaternion.identity;
            float ex = 0f, ey = 0f, ez = 0f, best = float.MaxValue;
            foreach (float roll in overrideRolls ?? (kind == "footwear" ? new[] { 0f } : RollCandidates))
            {
                Quaternion candidate = Quaternion.Euler(pitch, yaw, roll);
                Vector3 r = candidate * Vector3.right;
                Vector3 u = candidate * Vector3.up;
                Vector3 f = candidate * Vector3.forward;
                float cx = 0f, cy = 0f, cz = 0f;
                for (int i = 0; i < 8; i++)
                {
                    var corner = new Vector3(
                        (i & 1) == 0 ? -bounds.extents.x : bounds.extents.x,
                        (i & 2) == 0 ? -bounds.extents.y : bounds.extents.y,
                        (i & 4) == 0 ? -bounds.extents.z : bounds.extents.z);
                    cx = Mathf.Max(cx, Mathf.Abs(Vector3.Dot(corner, r)));
                    cy = Mathf.Max(cy, Mathf.Abs(Vector3.Dot(corner, u)));
                    cz = Mathf.Max(cz, Mathf.Abs(Vector3.Dot(corner, f)));
                }
                float side = Mathf.Max(cx, cy);
                if (side >= best) continue;
                best = side; rotation = candidate; ex = cx; ey = cy; ez = cz;
            }

            Vector3 right = rotation * Vector3.right;
            Vector3 up = rotation * Vector3.up;
            Vector3 forward = rotation * Vector3.forward;

            camera.aspect = 1f;
            camera.orthographicSize = Mathf.Max(0.005f, Mathf.Max(ey, ex) * Pad);
            float distance = ez + bounds.extents.magnitude + 1f;
            camera.transform.SetPositionAndRotation(bounds.center - forward * distance, rotation);
            camera.farClipPlane = distance + ez * 2f + 2f;
            return true;
        }

        private static byte[] Capture(Camera camera, out Color[] thumb)
        {
            int side = Size * Super;
            RenderTexture previous = RenderTexture.active;
            var target = new RenderTexture(side, side, 24, RenderTextureFormat.ARGB32)
            {
                name = "ItemBake",
                antiAliasing = 1,
                useMipMap = false,
                autoGenerateMips = false
            };
            Texture2D shot = null;
            Texture2D small = null;
            try
            {
                target.Create();
                camera.targetTexture = target;
                if (GraphicsSettings.currentRenderPipeline != null)
                    RenderPipeline.SubmitRenderRequest(camera, new RenderPipeline.StandardRequest { destination = target });
                else camera.Render();

                RenderTexture.active = target;
                shot = new Texture2D(side, side, TextureFormat.RGBA32, false);
                shot.ReadPixels(new Rect(0f, 0f, side, side), 0, 0);
                shot.Apply(false, false);
                small = Downsample(shot);
                thumb = BoxSample(small.GetPixels(), Size, Thumb);
                return small.EncodeToPNG();
            }
            finally
            {
                RenderTexture.active = previous;
                camera.targetTexture = null;
                target.Release();
                Object.DestroyImmediate(target);
                if (shot != null) Object.DestroyImmediate(shot);
                if (small != null) Object.DestroyImmediate(small);
            }
        }

        /// <summary>
        /// Усреднение блока Super×Super в премультиплицированном виде. Обычное
        /// билинейное уменьшение притягивает к кромке прозрачный чёрный и оставляет
        /// вокруг предмета тёмный ореол, который особенно виден на светлой плитке.
        /// </summary>
        private static Texture2D Downsample(Texture2D source)
        {
            Color[] src = source.GetPixels();
            int side = source.width;
            var result = new Texture2D(Size, Size, TextureFormat.RGBA32, false);
            var pixels = new Color[Size * Size];
            float block = Super * Super;
            for (int y = 0; y < Size; y++)
            {
                for (int x = 0; x < Size; x++)
                {
                    float a = 0f, r = 0f, g = 0f, b = 0f;
                    for (int oy = 0; oy < Super; oy++)
                    {
                        int row = (y * Super + oy) * side;
                        for (int ox = 0; ox < Super; ox++)
                        {
                            Color p = src[row + x * Super + ox];
                            a += p.a; r += p.r * p.a; g += p.g * p.a; b += p.b * p.a;
                        }
                    }
                    pixels[y * Size + x] = a > 0f
                        ? new Color(r / a, g / a, b / a, a / block)
                        : new Color(0f, 0f, 0f, 0f);
                }
            }
            result.SetPixels(pixels);
            result.Apply(false, false);
            return result;
        }

        private static void ApplyImportSettings(string path)
        {
            var importer = AssetImporter.GetAtPath(path.Replace('\\', '/')) as TextureImporter;
            if (importer == null) return;
            importer.textureType = TextureImporterType.Default;
            // Без alphaIsTransparency Unity не размывает цвет под прозрачными пикселями,
            // и при билинейной фильтрации по кромке вылезает грязь.
            importer.alphaIsTransparency = true;
            importer.alphaSource = TextureImporterAlphaSource.FromInput;
            importer.mipmapEnabled = false;
            importer.wrapMode = TextureWrapMode.Clamp;
            importer.filterMode = FilterMode.Bilinear;
            importer.maxTextureSize = Size;
            importer.textureCompression = TextureImporterCompression.CompressedHQ;
            importer.SaveAndReimport();
        }


        /// <summary>
        /// Контрольный лист: вся партия одной картинкой. Судить о 83 рендерах,
        /// открывая их по одному, нельзя — разъехавшийся ракурс или провалившийся
        /// в темноту силуэт виден только рядом с соседями.
        /// </summary>
        private static void WriteContactSheet(List<Color[]> thumbs)
        {
            if (thumbs.Count == 0) return;
            int columns = 12;
            int rows = Mathf.CeilToInt(thumbs.Count / (float)columns);
            int width = columns * Thumb, height = rows * Thumb;
            var sheet = new Texture2D(width, height, TextureFormat.RGBA32, false);
            var pixels = new Color[width * height];
            // Шахматная подложка: на ней сразу видно, где альфа не получилась.
            for (int y = 0; y < height; y++)
                for (int x = 0; x < width; x++)
                    pixels[y * width + x] = ((x / 8 + y / 8) % 2 == 0)
                        ? new Color(0.16f, 0.16f, 0.16f, 1f)
                        : new Color(0.22f, 0.22f, 0.22f, 1f);

            for (int i = 0; i < thumbs.Count; i++)
            {
                int col = i % columns;
                int row = rows - 1 - i / columns;   // первая строка сверху
                Color[] cell = thumbs[i];
                for (int y = 0; y < Thumb; y++)
                {
                    for (int x = 0; x < Thumb; x++)
                    {
                        Color over = cell[y * Thumb + x];
                        int index = (row * Thumb + y) * width + col * Thumb + x;
                        Color under = pixels[index];
                        pixels[index] = Color.Lerp(under, over, over.a);
                    }
                }
            }
            sheet.SetPixels(pixels);
            sheet.Apply(false, false);
            Directory.CreateDirectory(Path.GetDirectoryName(SheetPath));
            File.WriteAllBytes(SheetPath, sheet.EncodeToPNG());
            Object.DestroyImmediate(sheet);
        }

        /// <summary>Усреднение блоками до стороны target; альфа честная, цвет премультиплицирован.</summary>
        private static Color[] BoxSample(Color[] source, int sourceSide, int target)
        {
            int factor = Mathf.Max(1, sourceSide / target);
            var result = new Color[target * target];
            float block = factor * factor;
            for (int y = 0; y < target; y++)
            {
                for (int x = 0; x < target; x++)
                {
                    float a = 0f, r = 0f, g = 0f, b = 0f;
                    for (int oy = 0; oy < factor; oy++)
                    {
                        int line = (y * factor + oy) * sourceSide;
                        for (int ox = 0; ox < factor; ox++)
                        {
                            Color p = source[line + x * factor + ox];
                            a += p.a; r += p.r * p.a; g += p.g * p.a; b += p.b * p.a;
                        }
                    }
                    result[y * target + x] = a > 0f
                        ? new Color(r / a, g / a, b / a, a / block)
                        : new Color(0f, 0f, 0f, 0f);
                }
            }
            return result;
        }

        private static void SetLayerRecursively(GameObject go, int layer)
        {
            go.layer = layer;
            foreach (Transform child in go.transform) SetLayerRecursively(child.gameObject, layer);
        }
    }
}
#endif
