#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Metadata, arithmetic and actual native pre-I/O refusal only; no bundle load or browser acceptance.</summary>
    public static class RoaQualifiedTextureProfileProbe
    {
        public static string CurrentReportPath { get; private set; }
        static void Need(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
        static byte[] Bytes(RoaWorldMapQualifiedTextureProfile.Document value) => Encoding.UTF8.GetBytes(JsonUtility.ToJson(value));
        static RoaWorldMapQualifiedTextureProfile.Document Copy(RoaWorldMapQualifiedTextureProfile.Document value)
            => JsonUtility.FromJson<RoaWorldMapQualifiedTextureProfile.Document>(JsonUtility.ToJson(value));
        static void Refused(Action action)
        { bool refused = false; try { action(); } catch (InvalidOperationException) { refused = true; } Need(refused, "invalid profile was accepted"); }
        public static JObject Verify()
        {
            var report = new JObject { ["schema"] = "roa.qualifiedNear25ProfileProbe.v1", ["status"] = "RUNNING", ["cases"] = new JArray(),
                ["nativeBundleLoads"] = 0, ["webglOrGpuAcceptance"] = false };
            string folder = "Logs/game-quality-goal/qualified-near25-profile-probe-" + Guid.NewGuid().ToString("N");
            Directory.CreateDirectory(folder); CurrentReportPath = folder + "/report.json";
            int failed = 0;
            void Case(string name, Action action)
            {
                try { action(); ((JArray)report["cases"]).Add(new JObject { ["name"] = name, ["status"] = "PASS" }); }
                catch (Exception error) when (!(error is OutOfMemoryException))
                { failed++; ((JArray)report["cases"]).Add(new JObject { ["name"] = name, ["status"] = "FAIL", ["error"] = error.ToString() }); }
            }
            try
            {
                var profile = RoaQualifiedNearTexturePublication.CreateProfile();
                byte[] sourceBytes = File.ReadAllBytes(RoaQualifiedNearTexturePublication.SourcePath), bytes = Bytes(profile);
                string sha = RoaWorldMapQualifiedTextureProfile.SHA256(bytes);
                var token = RoaWorldMapQualifiedTextureProfile.Validate(bytes, sha, sourceBytes);
                var source = RoaWorldMapPreparedRenderCatalog.Parse(Encoding.UTF8.GetString(sourceBytes));
                var derived = RoaWorldMapQualifiedTextureProfile.ApplyForEditor(token);
                Case("clone-exactly25-reservations-preserves-all-payload-and-producer-fields", () =>
                {
                    Need(source.Shared.Length == 56 && source.Chunks.Length == 721, "wrong exact near source publication");
                    int changed = 0; var restored = RoaWorldMapPreparedRenderCatalog.Clone(derived);
                    foreach (var bundle in restored.Shared)
                    {
                        var prior = source.Shared.Single(s => s.Key == bundle.Key);
                        if (bundle.NativeReservationBytes != prior.NativeReservationBytes) changed++;
                        bundle.NativeReservationBytes = prior.NativeReservationBytes;
                    }
                    Need(changed == 25 && JsonUtility.ToJson(restored) == JsonUtility.ToJson(source), "fields outside exact25 reservations changed");
                    Need(RoaWorldMapQualifiedTextureProfile.SHA256(File.ReadAllBytes(RoaQualifiedNearTexturePublication.SourcePath)) == RoaQualifiedNearTexturePublication.SourceSHA, "original catalog changed");
                });
                Case("exact-mip-copy-factor-and-96MiB-accounting", () =>
                {
                    Need(profile.Textures.Sum(t => t.MipStorageBytes) == 51992360, "observed exact25 storage differs");
                    foreach (var e in profile.Textures) Need(e.NativeReservationBytes == 2 * e.MipStorageBytes + 65536 + e.BundleBytes, "copy/allowance/bundle cost differs");
                    long cap = RoaWorldMapPreparedRenderCache.DefaultBudgetBytes;
                    var oldCosts = source.Chunks.Select(c => c.NativeReservationBytes + c.SharedKeys.Sum(k => source.Shared.Single(s => s.Key == k).NativeReservationBytes)).ToArray();
                    var costs = derived.Chunks.Select(c => c.NativeReservationBytes + c.SharedKeys.Sum(k => derived.Shared.Single(s => s.Key == k).NativeReservationBytes)).ToArray();
                    Need(cap == 100663296 && oldCosts.Count(c => c > cap) == 55 && costs.All(c => c <= cap), "per-chunk policy finding differs");
                    Need(derived.Shared.Sum(s => s.NativeReservationBytes) > cap, "all-shared residency was incorrectly admitted");
                    report["sharedAggregateReservationBytes"] = derived.Shared.Sum(s => s.NativeReservationBytes);
                    report["individualFitChunks"] = costs.Length; report["maximumIndividualReservationBytes"] = costs.Max();
                    report["globalCapBytes"] = cap; report["allSharedWithinCap"] = false;
                });
                Case("changed-profile-bytes-refused", () =>
                { byte[] bad = bytes.Concat(new byte[] { 32 }).ToArray(); Refused(() => RoaWorldMapQualifiedTextureProfile.Validate(bad, sha, sourceBytes)); });
                Case("changed-source-catalog-bytes-refused", () =>
                { byte[] bad = sourceBytes.Concat(new byte[] { 32 }).ToArray(); Refused(() => RoaWorldMapQualifiedTextureProfile.Validate(bytes, sha, bad)); });
                void Invalid(string name, Action<RoaWorldMapQualifiedTextureProfile.Document> change) => Case(name, () =>
                { var bad = Copy(profile); change(bad); byte[] altered = Bytes(bad); Refused(() => RoaWorldMapQualifiedTextureProfile.Validate(altered, RoaWorldMapQualifiedTextureProfile.SHA256(altered), sourceBytes)); });
                Invalid("duplicate-shared-texture-key-refused", p => p.Textures[1].SharedKey = p.Textures[0].SharedKey);
                Invalid("one-copy-reservation-refused", p => p.Textures[0].NativeReservationBytes -= p.Textures[0].MipStorageBytes);
                Invalid("changed-bundle-identity-refused", p => p.Textures[0].BundleSHA256 = new string('a', 64));
                Invalid("partial-mipchain-refused", p => { var t = p.Textures.First(e => e.MipCount > 2); t.MipCount--; });
                Invalid("missing-source-importer-binding-refused", p => p.Textures[0].ImporterSettingsSHA256 = null);
                string Gate(string engine, int quality, int mip, bool streaming, bool texture, bool graphics)
                    => RoaWorldMapQualifiedTextureProfile.GateForEditor(token, engine, RuntimePlatform.WebGLPlayer, quality, "Medium", mip, streaming, 1f, 1f, profile.QualityNames, _ => texture, _ => graphics);
                Case("supported-metadata-state-qualifies-without-configure-or-IO", () => Need(Gate("6000.5.8f1", 2, 0, false, true, true) == null, "qualified predicate refused"));
                Case("unsupported-DXT-or-sample-refused", () => Need(Gate("6000.5.8f1", 2, 0, false, false, true) != null && Gate("6000.5.8f1", 2, 0, false, true, false) != null, "unsupported format accepted"));
                Case("engine-quality-mip-streaming-changes-refused", () => Need(Gate("6000.5.8f2", 2, 0, false, true, true) != null
                    && Gate("6000.5.8f1", 1, 0, false, true, true) != null && Gate("6000.5.8f1", 2, 1, false, true, true) != null
                    && Gate("6000.5.8f1", 2, 0, true, true, true) != null, "runtime mismatch accepted"));
                Case("render-scale-resolution-and-full-quality-table-refused", () =>
                {
                    string Check(float render, float resolution, string[] names, float width = 1f, float height = 1f) => RoaWorldMapQualifiedTextureProfile.GateForEditor(token, "6000.5.8f1", RuntimePlatform.WebGLPlayer, 2, "Medium", 0, false, render, resolution, names, _ => true, _ => true, width, height);
                    Need(Check(.5f, 1f, profile.QualityNames) != null && Check(1f, .5f, profile.QualityNames) != null
                        && Check(1f, 1f, new[] { "Medium" }) != null && Check(1f, 1f, profile.QualityNames, .5f, 1f) != null
                        && Check(1f, 1f, profile.QualityNames, 1f, .5f) != null, "unqualified render/profile state accepted");
                });
                Case("actual-native-Editor-platform-refuses-before-cache-IO", () =>
                {
                    Need(Application.platform != RuntimePlatform.WebGLPlayer, "this actual refusal fixture requires native Editor");
                    long accounted = RoaWorldMapPreparedRenderCache.GlobalAccountedBytes;
                    int native = RoaWorldMapPreparedRenderCache.GlobalNativeOperations;
                    var active = SceneManager.GetActiveScene(); var setup = EditorSceneManager.GetSceneManagerSetup();
                    var scenes = Enumerable.Range(0, SceneManager.sceneCount).Select(SceneManager.GetSceneAt).ToArray();
                    var dirty = scenes.Select(s => s.isDirty).ToArray(); var loaded = scenes.Select(s => s.isLoaded).ToArray();
                    var preview = EditorSceneManager.NewPreviewScene(); GameObject root = null;
                    RoaWorldMapQualifiedTextureProfile.Session session = null;
                    try
                    {
                        root = new GameObject("Qualified texture refusal fixture"); SceneManager.MoveGameObjectToScene(root, preview);
                        bool admitted = RoaWorldMapQualifiedTextureProfile.TryCreate(root.transform, sourceBytes, bytes, sha, out session, out string issue);
                        Need(!admitted && session == null && issue != null && issue.Contains("platform"), "actual native runtime did not refuse WebGL profile");
                        Need(RoaWorldMapPreparedRenderCache.GlobalAccountedBytes == accounted && RoaWorldMapPreparedRenderCache.GlobalNativeOperations == native, "refusal changed native ownership");
                    }
                    finally
                    {
                        try { session?.Dispose(); if (root != null) Object.DestroyImmediate(root); }
                        finally { Need(EditorSceneManager.ClosePreviewScene(preview), "owned preview did not close"); }
                    }
                    var after = EditorSceneManager.GetSceneManagerSetup();
                    Need(SceneManager.GetActiveScene() == active && after.Length == setup.Length, "original scene setup changed");
                    for (int i = 0; i < setup.Length; i++) Need(after[i].path == setup[i].path && after[i].isLoaded == setup[i].isLoaded && after[i].isActive == setup[i].isActive
                        , "original scene setup changed");
                    Need(SceneManager.sceneCount == scenes.Length, "original native scene count changed");
                    for (int i = 0; i < scenes.Length; i++) Need(SceneManager.GetSceneAt(i) == scenes[i] && scenes[i].isDirty == dirty[i] && scenes[i].isLoaded == loaded[i], "original scene dirty/load state changed");
                });
                Need(failed == 0, "focused cases failed"); report["cleanupVerified"] = true;
                report["status"] = "PASS_QUALIFIED_TEXTURE_PROFILE_METADATA_AND_NATIVE_REFUSAL_ONLY";
            }
            catch (Exception error) { report["status"] = "FAIL"; report["error"] = error.ToString(); throw; }
            finally { File.WriteAllText(CurrentReportPath, report.ToString() + "\n", new UTF8Encoding(false)); }
            return report;
        }
        public static void Run()
        {
            Need(Application.isBatchMode, "batch mode required");
            try
            {
                var report = Verify();
                string publication = RoaQualifiedNearTexturePublication.Publish();
                report["publicationReportPath"] = publication;
                report["publicationReportSHA256"] = RoaWorldMapQualifiedTextureProfile.SHA256(File.ReadAllBytes(publication));
                report["status"] = "PASS_QUALIFIED_TEXTURE_PROFILE_OFFLINE_PUBLICATION_AND_NATIVE_REFUSAL_ONLY";
                File.WriteAllText(CurrentReportPath, report.ToString() + "\n", new UTF8Encoding(false));
                EditorApplication.Exit(0);
            }
            catch (Exception error)
            {
                if (CurrentReportPath != null && File.Exists(CurrentReportPath))
                {
                    var report = JObject.Parse(File.ReadAllText(CurrentReportPath)); report["status"] = "FAIL"; report["error"] = error.ToString();
                    File.WriteAllText(CurrentReportPath, report.ToString() + "\n", new UTF8Encoding(false));
                }
                Debug.LogException(error); EditorApplication.Exit(2);
            }
        }
    }
}
#endif
