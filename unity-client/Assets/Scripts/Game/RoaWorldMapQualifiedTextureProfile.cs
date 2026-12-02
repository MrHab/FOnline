using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace RealmOfAshes.Game
{
    /// <summary>Optional exact-payload reservation policy. No asset I/O; unsupported hardware retains the original policy.</summary>
    public static class RoaWorldMapQualifiedTextureProfile
    {
        public const long ObjectAllowanceBytes = 65536;
        public const string Formula = "2*fullMipStorage+65536+sameBundleBytes";
        [Serializable] public sealed class Entry
        {
            public string SharedKey, AssetName, BundleFile, BundleSHA256, TextureFormat, GraphicsFormat;
            public string SourcePath, SourceSHA256, SourceMetaSHA256, ImporterSettingsSHA256, PlatformSettingsSHA256;
            public uint Crc;
            public long BundleBytes, MipStorageBytes, NativeReservationBytes;
            public int Width, Height, MipCount;
        }
        [Serializable] public sealed class Document
        {
            public int Version = 1, QualityIndex, MipmapLimit;
            public float RenderScale = 1f, ResolutionScalingFactor = 1f;
            public string[] QualityNames;
            public string Engine, Target, QualityName, SourceCatalogSHA256, SourcePublicationId, SourceConsumerFingerprint;
            public string ActualReceiptSHA256, PayloadProfileSHA256, ConsumerFingerprint, ReservationFormula;
            public string ProjectSettingsSHA256, QualitySettingsSHA256, GroundImporterSHA256;
            public bool Streaming, LogicalEstimateOnly;
            public Entry[] Textures;
        }
        public sealed class Validated
        {
            internal readonly Document Profile;
            internal readonly RoaWorldMapPreparedRenderCatalog.Document Source;
            internal Validated(Document profile, RoaWorldMapPreparedRenderCatalog.Document source) { Profile = profile; Source = source; }
            public string SourceSHA256 => Profile.SourceCatalogSHA256;
            public string ConsumerFingerprint => Profile.ConsumerFingerprint;
        }
        static void Need(bool value, string message) { if (!value) throw new InvalidOperationException("Qualified map textures: " + message); }
        public static string SHA256(byte[] bytes)
        { using var hash = System.Security.Cryptography.SHA256.Create(); return BitConverter.ToString(hash.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant(); }
        static bool Hash(string value) => RoaWorldMapPreparedRenderCatalog.IsHash(value);
        public static long MipStorage(int width, int height, int count, string format)
        {
            Need(width > 0 && height > 0 && width <= 16384 && height <= 16384 && count > 0 && count <= 15
                && (format == "DXT1" || format == "DXT5"), "invalid observed compressed mip layout");
            int full = 1, w = width, h = height; while (w > 1 || h > 1) { w = Math.Max(1, w >> 1); h = Math.Max(1, h >> 1); full++; }
            Need(count == 1 || count == full, "partial mip chain is not qualified");
            long total = 0; w = width; h = height;
            for (int i = 0; i < count; i++)
            { total = checked(total + (long)((w + 3) / 4) * ((h + 3) / 4) * (format == "DXT1" ? 8 : 16)); w = Math.Max(1, w >> 1); h = Math.Max(1, h >> 1); }
            return total;
        }
        public static Validated Validate(byte[] profileBytes, string expectedProfileSHA256, byte[] sourceCatalogBytes)
        {
            Need(profileBytes != null && profileBytes.Length > 0 && profileBytes.Length <= 256 * 1024 && Hash(expectedProfileSHA256)
                && SHA256(profileBytes) == expectedProfileSHA256, "profile bytes differ from the independently bound SHA256");
            var profile = JsonUtility.FromJson<Document>(new UTF8Encoding(false, true).GetString(profileBytes));
            return ValidateDocument(profile, sourceCatalogBytes);
        }
        static Validated ValidateDocument(Document profile, byte[] sourceBytes)
        {
            Need(profile != null && profile.Version == 1 && profile.Engine == "6000.5.8f1" && profile.Target == "WebGL"
                && profile.QualityIndex >= 0 && !string.IsNullOrEmpty(profile.QualityName) && profile.MipmapLimit == 0 && !profile.Streaming
                && profile.RenderScale == 1f && profile.ResolutionScalingFactor == 1f && profile.QualityNames != null && profile.QualityNames.Length > profile.QualityIndex
                && profile.QualityNames.Length <= 32 && profile.QualityNames.All(n => !string.IsNullOrEmpty(n)) && profile.QualityNames.Distinct(StringComparer.Ordinal).Count() == profile.QualityNames.Length
                && profile.QualityNames[profile.QualityIndex] == profile.QualityName
                && profile.LogicalEstimateOnly && profile.ReservationFormula == Formula && Hash(profile.SourceCatalogSHA256)
                && Hash(profile.ActualReceiptSHA256) && Hash(profile.PayloadProfileSHA256) && Hash(profile.ConsumerFingerprint)
                && Hash(profile.ProjectSettingsSHA256) && Hash(profile.QualitySettingsSHA256) && Hash(profile.GroundImporterSHA256), "profile identity/policy is incomplete");
            Need(sourceBytes != null && sourceBytes.Length > 0 && sourceBytes.Length <= RoaWorldMapPreparedRenderCatalog.MaximumJsonCharacters
                && SHA256(sourceBytes) == profile.SourceCatalogSHA256, "source catalog bytes changed");
            var source = RoaWorldMapPreparedRenderCatalog.Parse(new UTF8Encoding(false, true).GetString(sourceBytes));
            Need(source.Target == "WebGL" && source.PublicationId == profile.SourcePublicationId && source.ProducerFingerprint == profile.SourceConsumerFingerprint,
                "profile is bound to a different source publication");
            Need(profile.Textures != null && profile.Textures.Length == 25, "exact25 qualified textures required");
            var shared = source.Shared.ToDictionary(value => value.Key, StringComparer.Ordinal); var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var entry in profile.Textures)
            {
                Need(entry != null && entry.SharedKey != null && seen.Add(entry.SharedKey) && shared.ContainsKey(entry.SharedKey), "missing or repeated texture/shared key");
                var original = shared[entry.SharedKey];
                Need(entry.SourcePath != null && entry.SourcePath.StartsWith("Assets/", StringComparison.Ordinal) && !entry.SourcePath.Contains("..")
                    && Hash(entry.SourceSHA256) && Hash(entry.SourceMetaSHA256) && Hash(entry.ImporterSettingsSHA256) && Hash(entry.PlatformSettingsSHA256), "source/importer proof is incomplete");
                Need(original.AssetNames.Length == 1 && original.AssetNames[0] == entry.AssetName && original.File == entry.BundleFile
                    && original.SHA256 == entry.BundleSHA256 && original.Crc == entry.Crc && original.Bytes == entry.BundleBytes, "exact texture bundle identity changed");
                Need(Enum.TryParse<UnityEngine.Experimental.Rendering.GraphicsFormat>(entry.GraphicsFormat, out var graphics) && graphics.ToString() == entry.GraphicsFormat
                    && (entry.TextureFormat == "DXT1" && (graphics == UnityEngine.Experimental.Rendering.GraphicsFormat.RGBA_DXT1_UNorm || graphics == UnityEngine.Experimental.Rendering.GraphicsFormat.RGBA_DXT1_SRGB)
                        || entry.TextureFormat == "DXT5" && (graphics == UnityEngine.Experimental.Rendering.GraphicsFormat.RGBA_DXT5_UNorm || graphics == UnityEngine.Experimental.Rendering.GraphicsFormat.RGBA_DXT5_SRGB)), "unsupported format pair");
                long storage = MipStorage(entry.Width, entry.Height, entry.MipCount, entry.TextureFormat);
                Need(entry.MipStorageBytes == storage && entry.NativeReservationBytes == checked(2 * storage + ObjectAllowanceBytes + entry.BundleBytes), "reservation formula or exact mip storage changed");
                Need(entry.NativeReservationBytes <= original.NativeReservationBytes, "optional profile must not enlarge or loosen an unobserved source entry");
            }
            // Freeze both inputs. A caller cannot mutate a validated token through its original parsed objects.
            return new Validated(JsonUtility.FromJson<Document>(JsonUtility.ToJson(profile)), RoaWorldMapPreparedRenderCatalog.Clone(source));
        }
        static RoaWorldMapPreparedRenderCatalog.Document Apply(Validated validated)
        {
            var result = RoaWorldMapPreparedRenderCatalog.Clone(validated.Source);
            var reservations = validated.Profile.Textures.ToDictionary(value => value.SharedKey, value => value.NativeReservationBytes, StringComparer.Ordinal);
            foreach (var bundle in result.Shared) if (reservations.TryGetValue(bundle.Key, out long amount)) bundle.NativeReservationBytes = amount;
            // Producer/publication identity belongs to the unchanged payloads. Consumer identity stays in the profile/session.
            RoaWorldMapPreparedRenderCatalog.Validate(result); return result;
        }
        static string Gate(Validated validated, string engine, RuntimePlatform platform, int qualityIndex, string qualityName,
            int mipLimit, bool streaming, float renderScale, float resolutionScale, string[] qualityNames,
            Func<TextureFormat, bool> textureSupported, Func<UnityEngine.Experimental.Rendering.GraphicsFormat, bool> graphicsSampleSupported,
            float dynamicWidth = 1f, float dynamicHeight = 1f)
        {
            var p = validated.Profile;
            if (engine != p.Engine || platform != RuntimePlatform.WebGLPlayer || qualityIndex != p.QualityIndex || qualityName != p.QualityName
                || mipLimit != 0 || streaming || renderScale != 1f || resolutionScale != 1f || dynamicWidth != 1f || dynamicHeight != 1f
                || qualityNames == null || !qualityNames.SequenceEqual(p.QualityNames))
                return "Runtime engine/platform/quality/full-mip/100-percent-render state is not qualified; keep the original conservative catalog.";
            foreach (var entry in p.Textures)
            {
                var texture = (TextureFormat)Enum.Parse(typeof(TextureFormat), entry.TextureFormat);
                var graphics = (UnityEngine.Experimental.Rendering.GraphicsFormat)Enum.Parse(typeof(UnityEngine.Experimental.Rendering.GraphicsFormat), entry.GraphicsFormat);
                if (!textureSupported(texture) || !graphicsSampleSupported(graphics)) return "Compressed texture/sample format unsupported before bundle I/O: " + entry.SharedKey;
            }
            return null;
        }
        static string CurrentGate(Validated validated)
        {
            int quality = QualitySettings.GetQualityLevel(); var names = QualitySettings.names;
            var pipeline = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
            return Gate(validated, Application.unityVersion, Application.platform, quality,
                quality >= 0 && quality < names.Length ? names[quality] : null, QualitySettings.globalTextureMipmapLimit, QualitySettings.streamingMipmapsActive,
                pipeline == null ? float.NaN : pipeline.renderScale, QualitySettings.resolutionScalingFixedDPIFactor, names,
                SystemInfo.SupportsTextureFormat, graphics => SystemInfo.IsFormatSupported(graphics, GraphicsFormatUsage.Sample),
                ScalableBufferManager.widthScaleFactor, ScalableBufferManager.heightScaleFactor);
        }
        /// <summary>The session owns its cache. Qualification is checked again before each caller operation that can admit I/O.
        /// A rejected session is permanently closed; its existing reservations drain through the cache's owned retirement pump.</summary>
        public sealed class Session : IDisposable
        {
            readonly Validated _validated;
            readonly RoaWorldMapPreparedRenderCache _cache;
            public string Issue { get; private set; }
            internal Session(Validated validated, RoaWorldMapPreparedRenderCache cache) { _validated = validated; _cache = cache; }
            public string ConsumerFingerprint => _validated.ConsumerFingerprint;
            public long AccountedBytes => _cache.AccountedBytes;
            public long PeakAccountedBytes => _cache.PeakAccountedBytes;
            public bool IsDrained => _cache.IsDrained;
            public bool HasPendingWork => _cache.HasPendingWork;
            public bool IsSelectionReady => Issue == null && _cache.IsSelectionReady;
            bool Check()
            {
                if (Issue != null || _cache.IsDisposed) return false;
                Issue = CurrentGate(_validated);
                if (Issue == null) return true;
                _cache.Dispose(); return false;
            }
            public bool SetSelection(IEnumerable<string> visibleOrdered, IEnumerable<string> retained)
            { if (!Check()) return false; _cache.SetSelection(visibleOrdered, retained); return true; }
            public bool Pump() { if (!Check()) return false; _cache.Pump(); return Check(); }
            public bool TryGetInstance(string key, out GameObject instance)
            { instance = null; return Check() && _cache.TryGetInstance(key, out instance); }
            public bool CommitVisibility(string key, long generation) => Check() && _cache.CommitVisibility(key, generation);
            public bool TryGetIssue(string key, out string issue) => _cache.TryGetIssue(key, out issue);
            public void Clear() => _cache.Clear();
            public void Dispose() => _cache.Dispose();
        }
        public static bool TryCreate(Transform parent, byte[] sourceCatalogBytes,
            byte[] profileBytes, string expectedProfileSHA256, out Session session, out string issue, string bundleRoot = null,
            RoaWorldMapPreparedRenderCache.IVisibilityOwner visibilityOwner = null)
        {
            issue = null; session = null; RoaWorldMapPreparedRenderCache cache = null;
            try
            {
                Need(parent != null, "parent required");
                var validated = Validate(profileBytes, expectedProfileSHA256, sourceCatalogBytes);
                issue = CurrentGate(validated);
                if (issue != null) return false; // No Configure, native load, fallback allocation or source mutation on refusal.
                cache = new RoaWorldMapPreparedRenderCache();
                cache.Configure(Apply(validated), parent, bundleRoot, RoaWorldMapPreparedRenderCache.DefaultBudgetBytes, visibilityOwner);
                session = new Session(validated, cache); return true;
            }
            catch (Exception error) when (!(error is OutOfMemoryException)) { cache?.Dispose(); issue = error.Message; return false; }
        }
#if UNITY_EDITOR
        public static Validated ValidateDocumentForEditor(Document profile, byte[] sourceBytes) => ValidateDocument(profile, sourceBytes);
        public static RoaWorldMapPreparedRenderCatalog.Document ApplyForEditor(Validated validated) => Apply(validated);
        public static string GateForEditor(Validated validated, string engine, RuntimePlatform platform, int quality, string qualityName, int mipLimit, bool streaming,
            float renderScale, float resolutionScale, string[] qualityNames,
            Func<TextureFormat, bool> texture, Func<UnityEngine.Experimental.Rendering.GraphicsFormat, bool> graphics, float dynamicWidth = 1f, float dynamicHeight = 1f)
            => Gate(validated, engine, platform, quality, qualityName, mipLimit, streaming, renderScale, resolutionScale, qualityNames, texture, graphics, dynamicWidth, dynamicHeight);
#endif
    }
}
