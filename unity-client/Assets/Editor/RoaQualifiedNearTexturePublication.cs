#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using UnityEngine;

namespace RealmOfAshes.EditorTools
{
    public static class RoaQualifiedNearTexturePublication
    {
        public const string SourcePath = "Assets/Art/Kromka/PreparedArchitecture/4f3a6717845d4079a498113dce67a143/manifest.json";
        public const string SourceSHA = "6707dbe826657c861b327f2ffc4a9f9465cd12ff3bb54abfd7a6e8df380471ec";
        const string Receipt = "Logs/game-quality-goal/current-near25-texture-draft/browser-receipt-89091a85-e365-4167-9189-1bebe0eb2c27.json";
        const string ReceiptSHA = "ab4eedc62d19e66655d3fca5e4cd4ad73825a3cceca4c372fc806ea1684ff5e0";
        const string Payload = "Logs/game-quality-goal/current-near25-texture-draft/profile-1c9c95db1c0b4dc0930e49d48b18d03e/profile.json";
        const string PayloadSHA = "952e83f162c38dd3c2f6448a59a9c6289666e117d2fb695b959a726756a33fce";
        static void Need(bool value, string text) { if (!value) throw new InvalidOperationException("Qualified near publication: " + text); }
        static string SHA(string path)
        { using var hash = System.Security.Cryptography.SHA256.Create(); using var file = File.OpenRead(path); return BitConverter.ToString(hash.ComputeHash(file)).Replace("-", "").ToLowerInvariant(); }
        static string TextSHA(string text) => RoaWorldMapQualifiedTextureProfile.SHA256(Encoding.UTF8.GetBytes(text));
        static void CheckInputs(JObject payload)
        {
            Need(((JArray)payload["inputs"]).Count == 125, "exact125 immutable source/settings/payload pins required");
            foreach (var pin in (JArray)payload["inputs"]) Need(SHA(pin.Value<string>("path")) == pin.Value<string>("sha256"), "original/source/current bundle input changed: " + pin.Value<string>("path"));
        }
        public static RoaWorldMapQualifiedTextureProfile.Document CreateProfile()
        {
            Need(SHA(SourcePath) == SourceSHA && SHA(Receipt) == ReceiptSHA && SHA(Payload) == PayloadSHA, "fixed actual proof changed");
            var payload = JObject.Parse(File.ReadAllText(Payload)); var receipt = JObject.Parse(File.ReadAllText(Receipt));
            Need(receipt.Value<string>("status") == "PASS_WEBGL25_TEXTURE_OBSERVATION_ONLY" && receipt.Value<string>("engine") == "6000.5.8f1"
                && receipt.Value<string>("platform") == "WebGLPlayer" && receipt.Value<string>("profileSHA256") == PayloadSHA
                && receipt.Value<bool>("cleanupVerified") && receipt.Value<bool>("expectedAll25Observed") && receipt.Value<bool>("all25AliveTogether")
                && receipt.Value<bool>("fullMipCoverage") && receipt.Value<bool>("browserSupportRequiredForCompressedCost")
                && receipt.Value<int>("qualityIndex") == 2 && receipt.Value<string>("qualityName") == "Medium" && receipt.Value<int>("mipmapLimit") == 0
                && receipt.Value<bool>("renderScale100") && receipt.Value<int>("actualUnloadCallbacks") == 50 && receipt.Value<int>("nativePending") == 0
                && receipt.Value<int>("maximumNativeOperations") == 1 && ((JArray)receipt["unreleasedObjects"]).Count == 0, "actual current-payload observation is incomplete");
            var scalar = (JObject)payload["scalarProfile"];
            Need(scalar.Value<int>("webGLSubtarget") == 0 && scalar.Value<int>("mipmapLimit") == 0 && !scalar.Value<bool>("streaming")
                && scalar.Value<int>("sourceQualityIndex") == 2 && scalar.Value<string>("sourceQualityName") == "Medium"
                && scalar.Value<bool>("editorOverridesObserved") && scalar.Value<int>("editorMaxTextureSizeOverride") == 0
                && scalar.Value<int>("editorTextureCompressionOverride") == 0, "qualified source import/quality controls changed");
            CheckInputs(payload);
            var source = RoaWorldMapPreparedRenderCatalog.Parse(File.ReadAllText(SourcePath));
            var rows = ((JArray)receipt["rows"]).OfType<JObject>().ToArray();
            Need(rows.Length == 50 && rows.Select(r => r.Value<string>("textureId")).Distinct().Count() == 50 && rows.Select(r => r.Value<string>("bundleId")).Distinct().Count() == 50, "actual50 generations changed");
            var textures = ((JArray)payload["textures"]).OfType<JObject>().ToArray(); Need(textures.Length == 25, "exact25 profile required");
            var entries = textures.Select(texture =>
            {
                string key = texture.Value<string>("key"); var observed = rows.Where(r => r.Value<string>("key") == key).ToArray();
                Need(observed.Length == 2 && observed.Select(r => r.Value<string>("stage")).OrderBy(x => x).SequenceEqual(new[] { "combined", "sequential" }), "both actual generations required");
                foreach (var row in observed)
                {
                    Need(row.Value<string>("format") == texture.Value<string>("importedEditorFormat") && row.Value<string>("graphicsFormat") == texture.Value<string>("importedGraphicsFormat")
                        && row.Value<int>("width") == texture.Value<int>("width") && row.Value<int>("height") == texture.Value<int>("height")
                        && row.Value<int>("mipCount") == texture.Value<int>("mipCount") && row.Value<int>("loadedMipmapLevel") == 0
                        && !row.Value<bool>("readable") && !row.Value<bool>("streaming") && row.Value<bool>("formatSupported")
                        && row.Value<bool>("actualShaderDrawAndReadbackCompleted") && row.Value<int>("drawnMipCount") == row.Value<int>("mipCount")
                        && row.Value<bool>("actualUnloadCompleted") && row.Value<bool>("destroyedAfterUnload"), "actual format/mips/draw/lifecycle differs");
                    foreach (string field in new[] { "drawBrowserBefore", "drawBrowserAfter" })
                    { var gl = JObject.Parse(row.Value<string>(field)); Need(gl.Value<bool>("graphicsContextAvailable") && gl.Value<int?>("glErrorObservation") == 0, "draw context/error was not accepted"); }
                }
                Need(observed[0]["mipDrawReadbackSHA256"].Values<string>().SequenceEqual(observed[1]["mipDrawReadbackSHA256"].Values<string>()), "two native mip readbacks differ");
                var bundle = source.Shared.Single(b => b.File == texture.Value<string>("file") && b.AssetNames.Length == 1 && b.AssetNames[0] == texture.Value<string>("assetName"));
                Need(bundle.SHA256 == texture.Value<string>("bundleSHA256") && bundle.Crc == texture.Value<uint>("crc") && bundle.Bytes == texture.Value<long>("bundleBytes"), "exact current catalog texture identity changed");
                long bytes = RoaWorldMapQualifiedTextureProfile.MipStorage(texture.Value<int>("width"), texture.Value<int>("height"), texture.Value<int>("mipCount"), observed[0].Value<string>("format"));
                Need(observed.All(row => row.Value<long>("formatMipStorageBytes") == bytes), "recorded full mip arithmetic differs");
                return new RoaWorldMapQualifiedTextureProfile.Entry { SharedKey = bundle.Key, AssetName = bundle.AssetNames[0], BundleFile = bundle.File,
                    SourcePath = texture.Value<string>("sourcePath"), SourceSHA256 = texture.Value<string>("sourceSHA256"), SourceMetaSHA256 = texture.Value<string>("metaSHA256"),
                    ImporterSettingsSHA256 = TextSHA(texture.Value<string>("originalImporterSettingsJson")), PlatformSettingsSHA256 = TextSHA(texture.Value<string>("effectivePlatformSettingsJson")),
                    BundleSHA256 = bundle.SHA256, BundleBytes = bundle.Bytes, Crc = bundle.Crc, TextureFormat = observed[0].Value<string>("format"), GraphicsFormat = observed[0].Value<string>("graphicsFormat"),
                    Width = texture.Value<int>("width"), Height = texture.Value<int>("height"), MipCount = texture.Value<int>("mipCount"), MipStorageBytes = bytes,
                    NativeReservationBytes = checked(2 * bytes + RoaWorldMapQualifiedTextureProfile.ObjectAllowanceBytes + bundle.Bytes) };
            }).OrderBy(e => e.SharedKey, StringComparer.Ordinal).ToArray();
            const string runtime = "Assets/Scripts/Game/RoaWorldMapQualifiedTextureProfile.cs", editor = "Assets/Editor/RoaQualifiedNearTexturePublication.cs";
            string consumer = RoaWorldMapQualifiedTextureProfile.SHA256(Encoding.UTF8.GetBytes(SourceSHA + "\n" + ReceiptSHA + "\n" + PayloadSHA
                + "\n" + runtime + "=" + SHA(runtime) + "\nmeta=" + SHA(runtime + ".meta") + "\n" + editor + "=" + SHA(editor) + "\nmeta=" + SHA(editor + ".meta") + "\n" + RoaWorldMapQualifiedTextureProfile.Formula));
            CheckInputs(payload);
            return new RoaWorldMapQualifiedTextureProfile.Document { Engine = "6000.5.8f1", Target = "WebGL", QualityIndex = receipt.Value<int>("qualityIndex"), QualityName = receipt.Value<string>("qualityName"),
                QualityNames = scalar["sourceQualityNames"].Values<string>().ToArray(), RenderScale = 1f, ResolutionScalingFactor = 1f,
                MipmapLimit = 0, Streaming = false, LogicalEstimateOnly = true, ReservationFormula = RoaWorldMapQualifiedTextureProfile.Formula,
                SourceCatalogSHA256 = SourceSHA, SourcePublicationId = source.PublicationId, SourceConsumerFingerprint = source.ProducerFingerprint,
                ProjectSettingsSHA256 = payload.Value<string>("sourceSettingsSHA256"), QualitySettingsSHA256 = payload.Value<string>("sourceQualitySHA256"),
                GroundImporterSHA256 = ((JArray)payload["inputs"]).Single(pin => pin.Value<string>("path").Replace('\\', '/').EndsWith("/Assets/Editor/RoaGroundTextureImport.cs", StringComparison.Ordinal)).Value<string>("sha256"),
                ActualReceiptSHA256 = ReceiptSHA, PayloadProfileSHA256 = PayloadSHA, ConsumerFingerprint = consumer, Textures = entries };
        }
        public static string Publish()
        {
            var profile = CreateProfile(); byte[] source = File.ReadAllBytes(SourcePath);
            var validated = RoaWorldMapQualifiedTextureProfile.ValidateDocumentForEditor(profile, source);
            var catalog = RoaWorldMapQualifiedTextureProfile.ApplyForEditor(validated);
            CheckInputs(JObject.Parse(File.ReadAllText(Payload)));
            Need(SHA(SourcePath) == SourceSHA && SHA(Receipt) == ReceiptSHA && SHA(Payload) == PayloadSHA, "source identity changed before derivative commit");
            string folder = "Logs/game-quality-goal/qualified-near25-textures-" + Guid.NewGuid().ToString("N"); Directory.CreateDirectory(folder);
            File.WriteAllText(folder + "/texture-profile.json", JsonUtility.ToJson(profile, true) + "\n", new UTF8Encoding(false));
            File.WriteAllText(folder + "/catalog.json", JsonUtility.ToJson(catalog, true) + "\n", new UTF8Encoding(false));
            var totals = catalog.Chunks.Select(c => checked(c.NativeReservationBytes + c.SharedKeys.Sum(k => catalog.Shared.Single(s => s.Key == k).NativeReservationBytes))).ToArray();
            CheckInputs(JObject.Parse(File.ReadAllText(Payload)));
            Need(SHA(SourcePath) == SourceSHA && SHA(Receipt) == ReceiptSHA && SHA(Payload) == PayloadSHA, "source identity changed before derivative commit");
            var report = new JObject { ["schema"] = "roa.qualifiedNear25Publication.v1", ["status"] = "PASS_OFFLINE_OPTIONAL_LOGICAL_POLICY_ONLY",
                ["sourceCatalogSHA256"] = SourceSHA, ["actualReceiptSHA256"] = ReceiptSHA, ["payloadProfileSHA256"] = PayloadSHA,
                ["profilePath"] = folder + "/texture-profile.json", ["catalogPath"] = folder + "/catalog.json",
                ["profileSHA256"] = SHA(folder + "/texture-profile.json"), ["catalogSHA256"] = SHA(folder + "/catalog.json"),
                ["consumerFingerprint"] = profile.ConsumerFingerprint, ["sharedBundles"] = catalog.Shared.Length, ["qualifiedTextureCopies"] = 25,
                ["payloadFilesWritten"] = 0, ["all777PayloadsRehashedByThisConsumer"] = false, ["geometryOrBundleRebuild"] = false, ["oldCatalogChanged"] = false,
                ["sharedAggregateReservationBytes"] = catalog.Shared.Sum(b => b.NativeReservationBytes), ["sharedAggregateWithin96MiB"] = catalog.Shared.Sum(b => b.NativeReservationBytes) <= RoaWorldMapPreparedRenderCache.DefaultBudgetBytes,
                ["individualChunksWithin96MiB"] = totals.Count(b => b <= RoaWorldMapPreparedRenderCache.DefaultBudgetBytes), ["individualChunksBlockedBy96MiB"] = totals.Count(b => b > RoaWorldMapPreparedRenderCache.DefaultBudgetBytes),
                ["globalCapBytes"] = RoaWorldMapPreparedRenderCache.DefaultBudgetBytes, ["logicalEstimateNotGPUAllocatorMeasurement"] = true,
                ["sourcePayloadPins"] = JObject.Parse(File.ReadAllText(Payload))["inputs"].DeepClone(),
                ["runtimePostLoadFormatValidationAdded"] = false,
                ["limits"] = "Exact-payload observed formats plus runtime support gates; estimate is not a hard GPU/process allocation bound. Existing cache does not expose shared textures for an additional per-load format inspection.",
                ["runtimeAcceptance"] = false, ["farReady"] = false, ["sceneStripAccepted"] = false, ["wholeMapOrFpsAccepted"] = false };
            File.WriteAllText(folder + "/report.json", report.ToString() + "\n", new UTF8Encoding(false)); return folder + "/report.json";
        }
    }
}
#endif
