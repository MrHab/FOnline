#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Kromka.Authoring;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    public static partial class RoaPreparedSettlementGroundBaker
    {
        const string MathTool = "Assets/Editor/RoaPreparedSettlementGroundBaker.SurfaceMathRequalification.cs";
        const string MathPriorReceipt = "9c1e86a9f3c3e0b93963a22c552c5349530a4a346fe7d8ee93a79f0aa489987b";
        // Exact reviewed two-source transition; no environment/hash override is admitted.
        static readonly string[,] MathSources = {
            { "Assets/Scripts/World/RoaMeshSurfaceHeight.cs", "0ae82dba1acb07972ebf444838a1de7bf5f07ec77019377f06f184f72c8b53f8", "25e9673fbe17016f5bc7b47aea3feda55bd5ac97ca4c61802af45299ca2574eb" },
            { "Assets/Scripts/World/RoaSurfaceOverlaySampler.cs", "1c7096f99d0283f5a6b93a31d07bdf9d8c2b78e5eabcd43fd371f12be9d43187", "c4a50ab5bef278b897a31639ce5c3e408f9029abbfc1551dfd3d4308ab77a780" }
        };
        static JObject MathTransitions()
        {
            var transitions = new JObject();
            for (int i = 0; i < MathSources.GetLength(0); i++)
                transitions.Add(MathSources[i, 0], new JObject { ["oldSHA256"] = MathSources[i, 1], ["newSHA256"] = MathSources[i, 2] });
            return transitions;
        }
        static void NeedReviewedMathSources()
        {
            for (int i = 0; i < MathSources.GetLength(0); i++)
                Need(LiteralSha(new JValue(MathSources[i, 1])) && LiteralSha(new JValue(MathSources[i, 2]))
                    && MathSources[i, 1] != MathSources[i, 2] && FileSha(MathSources[i, 0]) == MathSources[i, 2],
                    "Exact reviewed math source required: " + MathSources[i, 0]);
        }
        public static string LastSurfaceMathRequalificationReportPath { get; private set; }

        // Explicit retry of a completed proof only; it never renews or repaints anything.
        internal static JObject ValidateSurfaceMathRequalificationReport(string path, string expectedSHA)
        {
            string root = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
            string full = Path.GetFullPath(path);
            Need(full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase), "Retry proof escaped project.");
            string relative = Path.GetRelativePath(root, full).Replace('\\', '/');
            Need(relative.StartsWith("Library/PreparedGroundSurfaceMathRequalification/", StringComparison.Ordinal)
                && relative.EndsWith("/report.json", StringComparison.Ordinal) && LiteralSha(new JValue(expectedSHA))
                && FileSha(relative) == expectedSHA, "Explicit prior requalification proof SHA/path changed.");
            byte[] proofBytes = File.ReadAllBytes(ProofFullPath(relative));
            Need(Digest(proofBytes) == expectedSHA, "Captured retry proof changed.");
            var proof = JObject.Parse(System.Text.Encoding.UTF8.GetString(proofBytes), new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
            Need((string)proof["schema"] == "roa.preparedGroundSurfaceMathRequalification.v1"
                && (string)proof["status"] == "PASS_SURFACE_MATH63_MIPS_EQUAL_METADATA_ONLY_REQUALIFICATION"
                && proof.Value<bool>("metadataCommitted") && proof.Value<bool>("sceneAndStaticScopesRestored")
                && proof.Value<bool>("savedSceneAndAll16OutputFilesUnchanged") && proof.Value<int>("comparedMipCount") == 63
                && proof.Value<long>("comparedRGBABytes") == 20971512 && (string)proof["priorReceiptSHA256"] == MathPriorReceipt
                && JToken.DeepEquals(proof["sourceTransitions"], MathTransitions())
                && (string)proof["toolSHA256"] == FileSha(MathTool),
                "Retry must retain the exact completed producer/source/tool proof.");
            Need(LiteralSha(proof["renewedReceiptSHA256"]) && FileSha(ReceiptPath) == (string)proof["renewedReceiptSHA256"], "Renewed receipt changed.");
            NeedReviewedMathSources();
            ValidateFresh(); // Complete current generator/native dependency closure, saved scene and all16 output files.
            byte[] receiptBytes = File.ReadAllBytes(ProofFullPath(ReceiptPath));
            Need(Digest(receiptBytes) == (string)proof["renewedReceiptSHA256"], "Captured renewed receipt changed.");
            var receipt = JObject.Parse(System.Text.Encoding.UTF8.GetString(receiptBytes), new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
            var binding = receipt["surfaceMathRequalification"] as JObject;
            Need(binding != null && Path.GetFullPath((string)binding["reportPath"]) == full
                && (string)binding["toolSHA256"] == (string)proof["toolSHA256"]
                && JToken.DeepEquals(binding["sourceTransitions"], MathTransitions())
                && (string)binding["priorReceiptSHA256"] == MathPriorReceipt && binding.Value<bool>("outputsAndSceneBytesUnchanged")
                && binding.Value<int>("comparedMipCount") == 63 && binding.Value<long>("comparedRGBABytes") == 20971512,
                "Renewed receipt does not bind this completed proof.");
            Need(FileSha(relative) == expectedSHA && FileSha(ReceiptPath) == (string)proof["renewedReceiptSHA256"], "Proof/receipt changed while captured.");
            return proof;
        }

        // Exactly two reviewed source transitions, not a general stale-receipt override.
        // The ordinary build gate and its complete World/*.cs closure remain unchanged.
        public static void RequalifySurfaceMath()
        {
            Need(Application.isBatchMode, "Surface math requalification requires an owned batch.");
            Need(!EditorApplication.isPlayingOrWillChangePlaymode && !EditorApplication.isCompiling && !EditorApplication.isUpdating,
                "Use an idle Edit-mode batch after compilation/import.");
            Need(!RoaGroundTextures.ForceLegacy, "Legacy diagnostic ground is enabled.");
            Need(!SceneManager.GetSceneByPath(ScenePath).isLoaded, "Klyuchi must not already be open.");
            var previous = Enumerable.Range(0, SceneManager.sceneCount).Select(SceneManager.GetSceneAt).ToArray();
            Need(previous.All(s => !s.isDirty), "An existing scene is dirty.");
            foreach (string key in new[] { "ROA_SURFACE_PREVIEW_INPUT", "ROA_NATURAL_BANKS_INPUT", "ROA_ROAD_PRESENTATION_DRAFT" })
                Need(string.IsNullOrEmpty(Environment.GetEnvironmentVariable(key)), "Diagnostic source override: " + key);
            Need(FileSha(ReceiptPath) == MathPriorReceipt, "Not the explicitly accepted prior paint receipt.");
            byte[] originalReceipt = File.ReadAllBytes(ProofFullPath(ReceiptPath));
            Need(Digest(originalReceipt) == MathPriorReceipt, "Captured prior receipt bytes changed.");
            var receipt = JObject.Parse(System.Text.Encoding.UTF8.GetString(originalReceipt),
                new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
            Need((string)receipt["schema"] == ReceiptSchema && (string)receipt["status"] == "SAVED_RELOADED_EQUIVALENT", "Prior receipt identity.");
            var priorInputs = (JObject)receipt["inputs"]; var currentInputs = InputHashes();
            NeedReviewedMathSources();
            var otherInputs = (JObject)priorInputs.DeepClone();
            for (int i = 0; i < MathSources.GetLength(0); i++)
            {
                string source = MathSources[i, 0];
                Need((string)priorInputs[source] == MathSources[i, 1] && (string)currentInputs[source] == MathSources[i, 2],
                    "Exact reviewed math source transition required: " + source);
                otherInputs[source] = MathSources[i, 2];
            }
            Need(JToken.DeepEquals(otherInputs, currentInputs), "Another source/data/native-import dependency changed; normal investigation/bake required.");
            var outputs = (JObject)receipt["outputs"]; var variants = (JArray)receipt["variants"];
            Need(outputs.Count == 16 && variants.Count == 2 && variants.All(v => v is JObject), "Prior exact two-variant publication required.");
            Need((string)receipt["sceneSHA"] == FileSha(ScenePath), "Saved Klyuchi scene changed.");
            Need(JToken.DeepEquals(outputs, FileHashes(outputs.Properties().Select(p => p.Name))), "Existing saved output changed.");
            string sceneSHA = FileSha(ScenePath), receiptMetaSHA = FileSha(ReceiptPath + ".meta"), toolSHA = FileSha(MathTool);
            string evidence = ProofFullPath("Library/PreparedGroundSurfaceMathRequalification/" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(evidence); File.WriteAllBytes(Path.Combine(evidence, "receipt.before.json"), originalReceipt);
            LastSurfaceMathRequalificationReportPath = Path.Combine(evidence, "report.json");
            var report = new JObject { ["schema"] = "roa.preparedGroundSurfaceMathRequalification.v1", ["status"] = "RUNNING",
                ["priorReceiptSHA256"] = MathPriorReceipt, ["sourceTransitions"] = MathTransitions(),
                ["toolSHA256"] = toolSHA, ["generatorDependencyClosureRetained"] = true, ["onlyReviewedSourceHashesChanged"] = true, ["variants"] = new JArray(),
                ["geometryOrPaintAssetsRewritten"] = false, ["sceneSaved"] = false, ["metadataCommitted"] = false };
            void SaveReport()
            {
                string temporary = LastSurfaceMathRequalificationReportPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
                File.WriteAllText(temporary, report.ToString(Formatting.Indented) + "\n");
                if (File.Exists(LastSurfaceMathRequalificationReportPath)) File.Replace(temporary, LastSurfaceMathRequalificationReportPath, null);
                else File.Move(temporary, LastSurfaceMathRequalificationReportPath);
                // Preserve completed temporary evidence if atomic publication fails.
            }
            SaveReport(); var timer = System.Diagnostics.Stopwatch.StartNew(); var active = SceneManager.GetActiveScene();
            Scene ownedScene = default; RoaRuntimeSectorCatalog catalog = null; Exception failure = null; bool sceneRestored = false, staticRestored = false;
            using var previews = KromkaNpcPreview.SuspendForAudit();
            try
            {
                using (var state = new StaticScope())
                {
                    // Consume existing split files only. Unlike Bake(), never regenerates/stages the sector catalog.
                    RoaRoadPresentation.Reload();
                    typeof(RoaGroundTextures).GetField("_catalog", StaticPrivate).SetValue(null, null);
                    typeof(RoaGroundTextures).GetField("_catalogLoaded", StaticPrivate).SetValue(null, false);
                    ((IDictionary)typeof(RoaGroundTextures).GetField("Textures", StaticPrivate).GetValue(null)).Clear();
                    typeof(RoaRoomSurface).GetField("_profiles", StaticPrivate).SetValue(null, null);
                    typeof(RoaStvorShoreSand).GetField("_shore", StaticPrivate).SetValue(null, null);
                    try
                    {
                        catalog = new RoaRuntimeSectorCatalog(); var profile = catalog.Find("settlement");
                        Need(profile != null && !profile.legacyDam, "Current existing settlement runtime profile missing.");
                        typeof(RoaSectorSurface).GetField("_profiles", StaticPrivate).SetValue(null,
                            new Dictionary<string, RoaSectorSurface.Profile> { { "settlement", profile } });
                        ownedScene = EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Additive);
                        var location = Location(ownedScene); var ground = location.GroundRenderer;
                        Need(ground != null, "Saved native ground missing.");
                        typeof(RoaSectorSurface).GetProperty("Sector").SetValue(ground.GetComponent<RoaSectorSurface>(), profile);
                        string physical = Physical(location);
                        Need(physical == (string)receipt["physicalSHA256"], "Native saved scene differs from accepted ground physical proof.");
                        var definition = JsonConvert.DeserializeObject<LocationDefinition>(File.ReadAllText(ProofFullPath("../data/locations/settlement.json")));
                        int mips = 0; long rgbaBytes = 0;
                        foreach (string label in new[] { "desktop", "mobile" })
                        {
                            Need(timer.Elapsed.TotalSeconds < 180, "Requalification computation deadline.");
                            var rows = variants.OfType<JObject>().Where(v => (string)v["label"] == label).ToArray();
                            Need(rows.Length == 1 && rows[0].Value<bool>("mobile") == (label == "mobile"), "Exact variant mapping required.");
                            var row = rows[0]; var saved = AssetDatabase.LoadAssetAtPath<Material>((string)row["paths"]["material"]);
                            Need(saved != null && !EditorUtility.IsDirty(saved), "Saved material missing/dirty.");
                            Need(Properties(saved) == (string)row["materialPropertiesSHA256"], "Saved material properties differ.");
                            Material original = ground.sharedMaterial; var host = new GameObject("Owned current paint equivalence " + label) { hideFlags = HideFlags.HideAndDontSave };
                            SceneManager.MoveGameObjectToScene(host, ownedScene);
                            try
                            {
                                var painter = host.AddComponent<RoaLocalTerrain>(); var paintTimer = System.Diagnostics.Stopwatch.StartNew();
                                painter.RepaintAuthoredGroundForBake(definition, ground, label == "mobile"); paintTimer.Stop();
                                var painted = ground.sharedMaterial;
                                Need(!painter.UsesPreparedSurface && painted != null && painted.shader.name == RoaGroundTextures.ShaderName,
                                    "Must execute actual current producer, not select prepared surface.");
                                Need(painted.IsKeywordEnabled(RoaGroundTextures.LiteKeyword) == (label == "mobile"), "Current producer variant changed.");
                                foreach (string property in Maps)
                                {
                                    var a = saved.GetTexture(property) as Texture2D; var b = painted.GetTexture(property) as Texture2D;
                                    Need(a != null && b != null && a.isReadable && b.isReadable, "Exact CPU map evidence unavailable.");
                                    Need(JToken.DeepEquals(TextureMetadata(a), row["textureMetadata"][property])
                                        && JToken.DeepEquals(TextureMetadata(a), TextureMetadata(b)), "Texture metadata changed: " + property);
                                    for (int mip = 0; mip < a.mipmapCount; mip++)
                                    {
                                        byte[] accepted = Bytes(a.GetPixels32(mip)), actual = Bytes(b.GetPixels32(mip));
                                        Need(Digest(accepted) == (string)row["mipSHA256"][property][mip], "Saved mip differs from accepted receipt.");
                                        Equal(accepted, actual, "Current producer " + label + property + " mip" + mip);
                                        mips++; rgbaBytes += accepted.Length;
                                    }
                                }
                                Need(Properties(painted) == Properties(saved) && Properties(painted) == (string)row["materialPropertiesSHA256"], "Current material properties changed.");
                                Need(painter.PathConnectionCount == row.Value<int>("pathConnections"), "Current path connection count changed.");
                                ((JArray)report["variants"]).Add(new JObject { ["label"] = label, ["producerMs"] = paintTimer.Elapsed.TotalMilliseconds,
                                    ["allMipBytesEqual"] = true, ["materialPropertiesEqual"] = true, ["pathConnections"] = painter.PathConnectionCount }); SaveReport();
                            }
                            finally { ground.sharedMaterial = original; Object.DestroyImmediate(host); }
                            Need(!EditorUtility.IsDirty(saved), "Saved output material became dirty.");
                            Need(Physical(location) == physical, "Read-only comparison changed native geometry/colliders/TRS.");
                        }
                        Need(mips == 63 && rgbaBytes == 20971512 && timer.Elapsed.TotalSeconds < 180, "Complete bounded two-variant equivalence required.");
                        report["comparedMipCount"] = mips; report["comparedRGBABytes"] = rgbaBytes;
                    }
                    finally { catalog?.ReleaseProfiles(); }
                }
                staticRestored = true;
            }
            catch (Exception error) { failure = error; }
            finally
            {
                try
                {
                    if (ownedScene.IsValid() && ownedScene.isLoaded) Need(EditorSceneManager.CloseScene(ownedScene, true), "Owned source scene did not close.");
                    if (active.IsValid() && active.isLoaded && SceneManager.GetActiveScene() != active) SceneManager.SetActiveScene(active);
                    sceneRestored = SceneManager.sceneCount == previous.Length && previous.All(s => s.IsValid() && s.isLoaded && !s.isDirty)
                        && SceneManager.GetActiveScene() == active;
                    Need(sceneRestored, "Original scene loaded/dirty/active state changed.");
                }
                catch (Exception error) { failure = failure ?? error; }
                report["sceneAndStaticScopesRestored"] = sceneRestored && staticRestored; report["elapsedSeconds"] = timer.Elapsed.TotalSeconds;
            }
            try
            {
                if (failure != null) throw failure;
                Need(JToken.DeepEquals(currentInputs, InputHashes()) && FileSha(MathTool) == toolSHA, "Inputs/tool changed during equivalence proof.");
                Need(FileSha(ScenePath) == sceneSHA && FileSha(ReceiptPath + ".meta") == receiptMetaSHA
                    && JToken.DeepEquals(outputs, FileHashes(outputs.Properties().Select(p => p.Name))) && FileSha(ReceiptPath) == MathPriorReceipt,
                    "Existing scene/outputs/receipt changed during proof.");
                var renewed = (JObject)receipt.DeepClone(); renewed["inputs"] = currentInputs;
                renewed["surfaceMathRequalification"] = new JObject { ["schema"] = "roa.sameOutputInputRequalification.v1", ["priorReceiptSHA256"] = MathPriorReceipt,
                    ["sourceTransitions"] = MathTransitions(), ["toolSHA256"] = toolSHA,
                    ["reportPath"] = LastSurfaceMathRequalificationReportPath, ["comparedMipCount"] = 63, ["comparedRGBABytes"] = 20971512,
                    ["outputsAndSceneBytesUnchanged"] = true, ["basis"] = "current producer full-byte equality after exact nonalloc math transition against accepted saved outputs; full dependency closure retained" };
                byte[] renewedBytes = System.Text.Encoding.UTF8.GetBytes(renewed.ToString(Formatting.Indented) + "\n");
                string renewedSHA = Digest(renewedBytes), temporary = ProofFullPath(ReceiptPath) + ".surface-math-" + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    File.WriteAllBytes(temporary, renewedBytes);
                    Need(FileSha(ReceiptPath) == MathPriorReceipt, "Prior receipt changed before atomic commit.");
                    File.Replace(temporary, ProofFullPath(ReceiptPath), null);
                    try
                    {
                        ValidateFresh(); AssetDatabase.ImportAsset(ReceiptPath, ImportAssetOptions.ForceSynchronousImport); ValidateFresh();
                        Need(FileSha(ReceiptPath) == renewedSHA && FileSha(ReceiptPath + ".meta") == receiptMetaSHA
                            && FileSha(ScenePath) == sceneSHA && JToken.DeepEquals(outputs, FileHashes(outputs.Properties().Select(p => p.Name))), "Only receipt metadata may change.");
                    }
                    catch
                    {
                        // Restore only our exact own metadata bytes; never overwrite an unknown concurrent receipt.
                        Need(FileSha(ReceiptPath) == renewedSHA, "Unknown receipt change prevents rollback.");
                        File.WriteAllBytes(ProofFullPath(ReceiptPath), originalReceipt);
                        AssetDatabase.ImportAsset(ReceiptPath, ImportAssetOptions.ForceSynchronousImport); throw;
                    }
                }
                finally { if (File.Exists(temporary)) File.Delete(temporary); }
                report["metadataCommitted"] = true; report["renewedReceiptSHA256"] = renewedSHA;
                report["savedSceneAndAll16OutputFilesUnchanged"] = true;
                report["status"] = "PASS_SURFACE_MATH63_MIPS_EQUAL_METADATA_ONLY_REQUALIFICATION";
            }
            catch (Exception error) { report["status"] = "FAIL"; report["error"] = error.ToString(); SaveReport(); throw; }
            finally { SaveReport(); }
            Debug.Log("[ROA] Surface math ground equivalence/requalification: " + LastSurfaceMathRequalificationReportPath);
        }
    }
}
#endif
