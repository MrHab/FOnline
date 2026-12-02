using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace RealmOfAshes.Game
{
    /// <summary>String-only provenance and admission metadata. It holds no render asset references.</summary>
    public static class RoaWorldMapPreparedRenderCatalog
    {
        public const string BundleFolder = "KromkaPreparedArchitecture";
        public const string ProbePublication = "two-sector-probe";
        public const string FullPublication = "production-candidate";
        public const string StagingPublication = "staging-trial";
        public const long MaximumChunkRawBytes = 2L * 1024 * 1024;
        public const int MaximumChunks = 32768;
        // Catalog metadata only. Native dependencies are still admitted on demand
        // under the unchanged global memory budget in PreparedRenderCache.
        public const int MaximumSharedBundles = 4096;
        public const int MaximumFarLeaves = 1024;
        public const string NearRole = "Near", FarContainerRole = "FarContainer", SharedExactRole = "SharedExact";
        public const int MaximumJsonCharacters = 32 * 1024 * 1024;

        [Serializable] public sealed class Bundle
        {
            public string Key, File, SHA256;
            public string[] AssetNames;
            public uint Crc;
            public long Bytes, NativeReservationBytes;
            public SharedMeshResource[] MeshResources;
            public SharedMaterialResource[] MaterialResources;
        }
        [Serializable] public sealed class SharedMeshResource
        {
            public string Key, AssetName;
            public long RawGeometryBytes;
            public int VertexCount, IndexElementBytes, IndexStart, IndexCount, BaseVertex, FirstVertex, SubMeshVertexCount;
            public int[] VertexStrides, BoundsBits, SubMeshBoundsBits;
            public bool CpuReadable;
        }
        [Serializable] public sealed class SharedMaterialResource
        {
            public string Key, AssetName, ShaderName, NativeVariantAcceptanceSHA256;
            public int RenderQueue, ShaderPassCount;
            public SharedMaterialTargetProfile TargetProfile;
        }
        [Serializable] public sealed class SharedMaterialTargetProfile
        {
            public string Origin, BuildTarget, UnityVersion, GraphicsDeviceType, RenderPipelineType, RenderPipelineTag;
            public string PipelineAssetName, PipelineContractSHA256, PipelineSourceFileSHA256, ObservationSHA256, BundleSHA256;
            public string ShaderName, ColorSpaceContext;
            public string[] PassNames, PassLightModes;
            public int RenderQueue, QualityLevelContext;
            public bool EnableInstancing;
        }
        public static string CurrentMaterialPipelineContractSHA256()
        {
            var asset = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
            if (asset == null || !(RenderPipelineManager.currentPipeline is UniversalRenderPipeline)
                || !ReferenceEquals(UniversalRenderPipeline.asset, asset) || asset.scriptableRenderer == null)
                throw new InvalidOperationException("Actual configured URP is not initialized for target Material validation.");
            // Portable runtime identity only. Source file/meta SHA is separately
            // bound by the child receipt/build authority, never claimed rehashed in Player.
            string value = "roa.materialPipelineIdentity.v1\n" + asset.name + "\n" + RenderPipelineManager.currentPipeline.GetType().FullName
                + "\n" + asset.scriptableRenderer.GetType().FullName + "\n" + BitConverter.SingleToInt32Bits(asset.renderScale).ToString(CultureInfo.InvariantCulture);
            using var hash = SHA256.Create();return BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(value))).Replace("-", "").ToLowerInvariant();
        }
        // Captures native API state only. The Origin label is not evidence of
        // how a Material was loaded: the postbuild receipt's typed bundle load,
        // exact dependency/bundle SHA and observation binding prove provenance.
        public static SharedMaterialTargetProfile CaptureMaterialTargetProfile(Material material, string target)
        {
            if (material == null || material.shader == null || material.passCount <= 0 || material.passCount > 64)
                throw new InvalidOperationException("Missing/bounded actual target Material required.");
            var names = new string[material.passCount];var modes = new string[names.Length];var lightMode = new ShaderTagId("LightMode");
            for (int i = 0; i < names.Length; i++) { names[i] = material.GetPassName(i);modes[i] = material.shader.FindPassTagValue(i, lightMode).name; }
            return new SharedMaterialTargetProfile { Origin = "built-target-bundle", BuildTarget = target, UnityVersion = Application.unityVersion,
                GraphicsDeviceType = SystemInfo.graphicsDeviceType.ToString(), RenderPipelineType = RenderPipelineManager.currentPipeline?.GetType().FullName,
                RenderPipelineTag = material.GetTag("RenderPipeline", false, ""), PipelineAssetName = GraphicsSettings.currentRenderPipeline?.name,
                PipelineContractSHA256 = CurrentMaterialPipelineContractSHA256(), ShaderName = material.shader.name, RenderQueue = material.renderQueue,
                EnableInstancing = material.enableInstancing, PassNames = names, PassLightModes = modes,
                ColorSpaceContext = QualitySettings.activeColorSpace.ToString(), QualityLevelContext = QualitySettings.GetQualityLevel() };
        }
        static bool SameStrings(string[] a, string[] b)
        {
            if (a == null || b == null || a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++) if (!string.Equals(a[i], b[i], StringComparison.Ordinal)) return false;return true;
        }
        public static bool MatchesMaterialTargetProfile(SharedMaterialTargetProfile expected, SharedMaterialTargetProfile actual)
        {
            // Quality index/colorSpace are observation context, not rejection keys.
            return expected != null && actual != null && expected.Origin == "built-target-bundle" && actual.Origin == expected.Origin
                && actual.BuildTarget == expected.BuildTarget && actual.UnityVersion == expected.UnityVersion && actual.GraphicsDeviceType == expected.GraphicsDeviceType
                && actual.RenderPipelineType == expected.RenderPipelineType && actual.RenderPipelineTag == expected.RenderPipelineTag
                && actual.PipelineAssetName == expected.PipelineAssetName && actual.PipelineContractSHA256 == expected.PipelineContractSHA256
                && actual.ShaderName == expected.ShaderName && actual.RenderQueue == expected.RenderQueue && actual.EnableInstancing == expected.EnableInstancing
                && SameStrings(actual.PassNames, expected.PassNames) && SameStrings(actual.PassLightModes, expected.PassLightModes);
        }
        public static bool HasProductionMaterialTargetProfile(SharedMaterialResource resource)
            => resource != null && resource.TargetProfile != null && IsHash(resource.NativeVariantAcceptanceSHA256);
        public static void ValidateLoadedMaterialTargetProfile(SharedMaterialResource spec, Material material)
        {
            var profile = spec?.TargetProfile;if (profile == null) throw new InvalidOperationException("Qualified built-target Material profile absent.");
            bool platform = profile.BuildTarget == "StandaloneWindows64" && (Application.platform == RuntimePlatform.WindowsPlayer || Application.platform == RuntimePlatform.WindowsEditor)
                || profile.BuildTarget == "WebGL" && Application.platform == RuntimePlatform.WebGLPlayer;
            if (!platform || !MatchesMaterialTargetProfile(profile, CaptureMaterialTargetProfile(material, profile.BuildTarget)))
                throw new InvalidOperationException("Actual built-target Material profile/pipeline/API/pass order differs.");
        }
        [Serializable] public sealed class SharedDrawRecord
        {
            public string SourceKey, MeshSharedKey, MeshKey, MaterialSharedKey, MaterialKey;
            public int ContributorOrdinal, SourceSubmesh, OriginalSubmeshSlot;
            public int[] WorldMatrixBits, AnchorWorldPositionBits;
        }
        [Serializable] public sealed class Zone
        {
            public string Id, Context;
            public Vector2 MapMin, MapMax;
            public int SourceArchitectureMeshes;
            public long SourceRawGeometryBytes;
        }
        [Serializable] public sealed class ExteriorDomain
        {
            public string Id, Context;
            public int SourceMeshes;
            public long SourceRawGeometryBytes;
        }
        [Serializable] public sealed class FarLeaf
        {
            public string NearKey, ChildName;
            public long RawGeometryBytes;
        }
        [Serializable] public sealed class Chunk
        {
            public string Key, ZoneId, AssetName;
            public string ExteriorDomainId; // Version3 only; explicit outside domain, never a fabricated sector.
            // Version2 only. Each Far leaf is a direct, uniquely named transform group.
            public string Role;
            public FarLeaf[] FarLeaves;
            // Version4: a Transform-only marker, with all render buffers owned by Shared.
            public SharedDrawRecord[] SharedDrawRecords;
            public string SharedNativeGroupProofSHA256;
            public Bundle Bundle;
            public string[] SharedKeys;
            public long RawGeometryBytes;
            // TOTAL chunk ownership, including Bundle.NativeReservationBytes. Do not add it twice.
            // This conservative logical reservation is not a measurement of total process/GPU memory.
            public long NativeReservationBytes;
            public float[] MapBounds; // centre xyz, extents xyz in the canonical map root frame.
            public string SourceMeshName, SourcePath, SourceGuid, SourceLocalId, GeometryFingerprint;
            public int SubMesh, FirstTriangle, TriangleCount;
            public Bounds Bounds => new Bounds(new Vector3(MapBounds[0], MapBounds[1], MapBounds[2]),
                new Vector3(MapBounds[3], MapBounds[4], MapBounds[5]) * 2f);
        }
        [Serializable] public sealed class Document
        {
            public int Version = 1;
            public string Target, PublicationKind, PublicationId;
            public string SourceSceneSHA256, ProducerFingerprint, HeightPublicationSHA256;
            public int SourceZoneCount;
            public bool FarReady, BaseBudgetVerified;
            public string FarPublicationSHA256, BaseSceneSHA256;
            public long BaseRawGeometryBytes, BaseRawGeometryBudgetBytes;
            public Bundle[] Shared;
            public Zone[] Zones;
            public ExteriorDomain[] ExteriorDomains;
            public Chunk[] Chunks;
        }

        static void Need(bool value, string message)
        { if (!value) throw new InvalidOperationException("Prepared map render catalog: " + message); }
        static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
        public static bool IsHash(string value)
        {
            if (value == null || value.Length != 64) return false;
            foreach (char c in value) if (!(c >= '0' && c <= '9') && !(c >= 'a' && c <= 'f')) return false;
            return true;
        }
        static bool Hex32(string value)
        {
            if (value == null || value.Length != 32) return false;
            foreach (char c in value) if (!(c >= '0' && c <= '9') && !(c >= 'a' && c <= 'f')) return false;
            return true;
        }
        static bool Identifier(string value)
        {
            if (string.IsNullOrEmpty(value) || value.Length > 160) return false;
            foreach (char c in value)
                if (!(c >= 'a' && c <= 'z') && !(c >= '0' && c <= '9') && c != '_' && c != '-') return false;
            return true;
        }
        static bool AssetName(string value)
        {
            return !string.IsNullOrEmpty(value) && value.Length <= 1024 && value.StartsWith("assets/", StringComparison.Ordinal)
                && value == value.ToLowerInvariant() && !value.Contains("..") && value.IndexOfAny(new[] { '\\', ':', '\r', '\n', '\0' }) < 0;
        }
        static bool SourcePath(string value)
        {
            return !string.IsNullOrEmpty(value) && value.Length <= 1024 && value.StartsWith("Assets/", StringComparison.Ordinal)
                && !value.Contains("..") && value.IndexOfAny(new[] { '\\', ':', '\r', '\n', '\0' }) < 0;
        }
        public static bool IsFarContainer(Chunk chunk) => chunk != null && chunk.Role == FarContainerRole;
        public static bool IsSharedExact(Chunk chunk) => chunk != null && chunk.Role == SharedExactRole;
        public static long MinimumSharedMarkerReservationBytes(long bundleNative, int records)
        {
            if (bundleNative <= 0 || records <= 0 || records > 65536) throw new ArgumentOutOfRangeException("Shared marker reservation inputs");
            return checked(bundleNative + 16384L + records * RoaWorldMapPreparedSharedDraw.RecordReservationBytes);
        }
        public static long MinimumFarReservationBytes(long raw, long bundleNative, int leaves)
        {
            if (raw <= 0 || raw > MaximumChunkRawBytes || bundleNative <= 0 || leaves <= 0 || leaves > MaximumFarLeaves)
                throw new ArgumentOutOfRangeException("Far container reservation inputs");
            return checked(bundleNative + 2 * raw + 196608L + leaves * 16384L);
        }
        static void CheckBundle(Bundle value, HashSet<string> keys, HashSet<string> files)
        {
            Need(value != null && Identifier(value.Key) && keys.Add(value.Key), "duplicate or invalid bundle key");
            Need(value.File != null && value.File.EndsWith(".bundle", StringComparison.Ordinal)
                && Identifier(value.File.Substring(0, value.File.Length - 7)) && files.Add(value.File), "duplicate or unsafe bundle filename");
            Need(IsHash(value.SHA256) && value.Bytes > 0 && value.Bytes <= 1024L * 1024 * 1024
                && value.NativeReservationBytes >= value.Bytes && value.NativeReservationBytes <= 8L * 1024 * 1024 * 1024,
                "invalid bundle digest, size or reservation");
            Need(value.AssetNames != null && value.AssetNames.Length > 0 && value.AssetNames.Length <= 16384, "empty or oversized asset list");
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (string name in value.AssetNames) Need(AssetName(name) && names.Add(name), "invalid or duplicate asset name");
        }
        public static void Validate(Document value, bool requireProduction = false)
        {
            Need(value != null && (value.Version == 1 || value.Version == 2 || value.Version == 3 || value.Version == 4) && Hex32(value.PublicationId), "unsupported version/publication id");
            Need(value.Target == "WebGL" || value.Target == "StandaloneWindows64" || value.Target == "StandaloneLinux64"
                || value.Target == "StandaloneOSX" || value.Target == "Android" || value.Target == "iOS", "unsupported target");
            Need(value.PublicationKind == ProbePublication || value.PublicationKind == FullPublication || value.PublicationKind == StagingPublication, "unsupported publication kind");
            bool staging = value.PublicationKind == StagingPublication;
            Need(!staging || value.Version >= 3 && !value.FarReady && !value.BaseBudgetVerified, "staging cannot claim production Far/base acceptance");
            Need(IsHash(value.SourceSceneSHA256) && IsHash(value.ProducerFingerprint) && IsHash(value.HeightPublicationSHA256), "missing source provenance");
            int expected = staging ? value.SourceZoneCount : value.PublicationKind == ProbePublication ? 2 : 197;
            Need(!staging || expected >= 0 && expected <= 197, "invalid staging sector scope");
            Need(value.SourceZoneCount == expected && value.Zones != null && value.Zones.Length == expected, "incomplete source zone set");
            Need(value.Shared != null && value.Shared.Length > 0 && value.Shared.Length <= MaximumSharedBundles
                && value.Chunks != null && value.Chunks.Length > 0 && value.Chunks.Length <= MaximumChunks, "invalid bundle/chunk count");
            Need(value.BaseRawGeometryBytes >= 0 && value.BaseRawGeometryBudgetBytes >= 0
                && (value.BaseRawGeometryBudgetBytes == 0 || value.BaseRawGeometryBytes <= value.BaseRawGeometryBudgetBytes),
                "base geometry exceeds its explicit publication cap");
            if (requireProduction)
                Need(value.PublicationKind == FullPublication && value.SourceZoneCount == 197 && value.FarReady
                    && value.BaseBudgetVerified && value.BaseRawGeometryBudgetBytes > 0
                    && IsHash(value.FarPublicationSHA256) && IsHash(value.BaseSceneSHA256), "production requires complete independently verified far/base publications");
            if (value.FarReady) Need(IsHash(value.FarPublicationSHA256), "far readiness has no publication identity");
            var zones = new Dictionary<string, Zone>(StringComparer.Ordinal);
            var contexts = new HashSet<string>(StringComparer.Ordinal);
            foreach (var zone in value.Zones)
            {
                Need(zone != null && Identifier(zone.Id) && !zones.ContainsKey(zone.Id) && !string.IsNullOrEmpty(zone.Context)
                    && zone.Context.Length <= 1024 && contexts.Add(zone.Context), "duplicate or invalid zone/context");
                Need(Finite(zone.MapMin.x) && Finite(zone.MapMin.y) && Finite(zone.MapMax.x) && Finite(zone.MapMax.y)
                    && zone.MapMax.x == zone.MapMin.x + 20f && zone.MapMax.y == zone.MapMin.y + 20f
                    && zone.SourceArchitectureMeshes > 0 && zone.SourceRawGeometryBytes > 0, "invalid zone geometry/bounds");
                zones.Add(zone.Id, zone);
            }
            var exterior = new Dictionary<string, ExteriorDomain>(StringComparer.Ordinal);
            if (value.Version >= 3)
            {
                Need((value.PublicationKind == FullPublication || staging) && value.ExteriorDomains != null
                    && (staging ? value.ExteriorDomains.Length <= 2 : value.ExteriorDomains.Length == 2), "Version3 requires explicit outside domains");
                int sources = 0;
                foreach (var domain in value.ExteriorDomains)
                {
                    Need(domain != null && (domain.Id == "world-exterior" || domain.Id == "world-perimeter") && !exterior.ContainsKey(domain.Id)
                        && !string.IsNullOrEmpty(domain.Context) && contexts.Add(domain.Context) && domain.SourceMeshes > 0 && domain.SourceRawGeometryBytes > 0,
                        "invalid/repeated outside source domain");
                    exterior.Add(domain.Id, domain); sources = checked(sources + domain.SourceMeshes);
                }
                Need(staging ? sources <= 4 : sources == 4, "explicit outside source count differs");
            }
            else Need(value.ExteriorDomains == null || value.ExteriorDomains.Length == 0, "old catalog cannot invent exterior domains");
            if (value.PublicationKind == ProbePublication)
                Need(zones.ContainsKey("z_15_10") && zones.ContainsKey("z_10_07") && !value.FarReady,
                    "the two-heavy fixture must not claim production far readiness");
            var bundleKeys = new HashSet<string>(StringComparer.Ordinal);
            var files = new HashSet<string>(StringComparer.Ordinal);
            var sharedKeys = new HashSet<string>(StringComparer.Ordinal);
            var sharedBundles = new Dictionary<string, Bundle>(StringComparer.Ordinal);
            foreach (var bundle in value.Shared)
            {
                CheckBundle(bundle, bundleKeys, files); sharedKeys.Add(bundle.Key); sharedBundles.Add(bundle.Key, bundle);
                CheckResources(bundle, value.Version, requireProduction, value.Target);
            }
            var chunkKeys = new HashSet<string>(StringComparer.Ordinal);
            var assets = new HashSet<string>(StringComparer.Ordinal);
            var near = new Dictionary<string, Chunk>(StringComparer.Ordinal);
            var far = new List<Chunk>();
            var perZone = new Dictionary<string, int>(StringComparer.Ordinal);
            long allReservations = 0;
            foreach (var chunk in value.Chunks)
            {
                Need(chunk != null && Identifier(chunk.Key) && chunkKeys.Add(chunk.Key), "duplicate/invalid chunk key");
                bool outside = value.Version >= 3 && !string.IsNullOrEmpty(chunk.ExteriorDomainId);
                Need(outside ? string.IsNullOrEmpty(chunk.ZoneId) && exterior.ContainsKey(chunk.ExteriorDomainId)
                    : zones.ContainsKey(chunk.ZoneId ?? string.Empty) && string.IsNullOrEmpty(chunk.ExteriorDomainId), "missing/ambiguous chunk sector or exterior domain");
                Need(value.Version == 1 ? string.IsNullOrEmpty(chunk.Role) || chunk.Role == NearRole
                    : chunk.Role == NearRole || chunk.Role == FarContainerRole || value.Version >= 4 && IsSharedExact(chunk), "unsupported chunk role/version");
                bool container = value.Version >= 2 && IsFarContainer(chunk), sharedExact = value.Version >= 4 && IsSharedExact(chunk);
                CheckBundle(chunk.Bundle, bundleKeys, files);
                Need(AssetName(chunk.AssetName) && assets.Add(chunk.AssetName) && chunk.Bundle.AssetNames.Length == 1
                    && chunk.Bundle.AssetNames[0] == chunk.AssetName, "chunk prefab identity does not match bundle");
                Need((sharedExact ? chunk.RawGeometryBytes == 0 : chunk.RawGeometryBytes > 0 && chunk.RawGeometryBytes <= MaximumChunkRawBytes)
                    && chunk.NativeReservationBytes >= checked(chunk.RawGeometryBytes + chunk.Bundle.Bytes)
                    && chunk.NativeReservationBytes >= chunk.Bundle.NativeReservationBytes
                    && chunk.NativeReservationBytes <= 64L * 1024 * 1024, "invalid chunk reservation/raw geometry");
                Need(chunk.MapBounds != null && chunk.MapBounds.Length == 6, "missing chunk map bounds");
                for (int i = 0; i < 6; i++) Need(Finite(chunk.MapBounds[i]) && (i < 3 || chunk.MapBounds[i] >= 0), "invalid map-space bounds");
                if (sharedExact)
                {
                    Need(SourcePath(chunk.SourcePath) && Hex32(chunk.SourceGuid)
                        && long.TryParse(chunk.SourceLocalId, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long localId) && localId != 0
                        && IsHash(chunk.GeometryFingerprint) && IsHash(chunk.SharedNativeGroupProofSHA256)
                        && chunk.SubMesh == -1 && chunk.FirstTriangle == 0 && chunk.TriangleCount > 0
                        && (chunk.FarLeaves == null || chunk.FarLeaves.Length == 0)
                        && chunk.SharedDrawRecords != null && chunk.SharedDrawRecords.Length > 0 && chunk.SharedDrawRecords.Length <= 65536,
                        "shared source marker/proof is invalid");
                    Need(chunk.NativeReservationBytes >= MinimumSharedMarkerReservationBytes(chunk.Bundle.NativeReservationBytes,
                        chunk.SharedDrawRecords.Length), "shared marker record reservation is incomplete");
                }
                else if (!container)
                {
                Need(!string.IsNullOrEmpty(chunk.SourceMeshName) && chunk.SourceMeshName.Length <= 1024 && SourcePath(chunk.SourcePath)
                    && Hex32(chunk.SourceGuid) && long.TryParse(chunk.SourceLocalId, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long localId)
                    && localId != 0 && IsHash(chunk.GeometryFingerprint) && chunk.SubMesh >= 0 && chunk.FirstTriangle >= 0
                    && chunk.TriangleCount > 0 && chunk.TriangleCount <= 8192, "invalid source geometry identity");
                    Need(chunk.FarLeaves == null || chunk.FarLeaves.Length == 0, "near record has far leaves");
                    near.Add(chunk.Key, chunk);
                }
                else
                {
                    Need(chunk.FarLeaves != null && chunk.FarLeaves.Length > 0 && chunk.FarLeaves.Length <= MaximumFarLeaves,
                        "invalid far container leaf count");
                    long raw = 0; var children = new HashSet<string>(StringComparer.Ordinal);
                    foreach (var leaf in chunk.FarLeaves)
                    {
                        Need(leaf != null && Identifier(leaf.NearKey) && Identifier(leaf.ChildName) && children.Add(leaf.ChildName)
                            && leaf.RawGeometryBytes > 0 && leaf.RawGeometryBytes <= MaximumChunkRawBytes, "invalid far leaf");
                        raw = checked(raw + leaf.RawGeometryBytes);
                    }
                    Need(raw == chunk.RawGeometryBytes && chunk.NativeReservationBytes >= MinimumFarReservationBytes(raw,
                        chunk.Bundle.NativeReservationBytes, chunk.FarLeaves.Length), "far byte sum/reservation differs");
                    far.Add(chunk);
                }
                Need(sharedExact || chunk.SharedDrawRecords == null || chunk.SharedDrawRecords.Length == 0, "ordinary payload cannot carry shared draws");
                Need(chunk.SharedKeys != null && chunk.SharedKeys.Length > 0 && chunk.SharedKeys.Length <= value.Shared.Length, "missing shared ownership");
                var dependencies = new HashSet<string>(StringComparer.Ordinal);
                foreach (string key in chunk.SharedKeys) Need(key != null && sharedKeys.Contains(key) && dependencies.Add(key), "foreign or repeated shared dependency");
                if (sharedExact) CheckDraws(chunk, sharedBundles, dependencies);
                if (!outside) { perZone.TryGetValue(chunk.ZoneId, out int count); perZone[chunk.ZoneId] = count + 1; }
                allReservations = checked(allReservations + chunk.NativeReservationBytes);
            }
            var coveredNear = new HashSet<string>(StringComparer.Ordinal);
            foreach (var container in far)
                foreach (var leaf in container.FarLeaves)
                    Need(near.TryGetValue(leaf.NearKey, out var source) && source.ZoneId == container.ZoneId && source.ExteriorDomainId == container.ExteriorDomainId
                        && (value.Version >= 3 || coveredNear.Add(leaf.NearKey)), "far leaf is repeated or has no same-zone near record");
            // Version3 full-source ownership can partition a whole Far Mesh into
            // several leaves referring to the same original Near submesh. The
            // transition publication independently owns every Far leaf and complete Near partition.
            foreach (var zone in value.Zones) Need(perZone.ContainsKey(zone.Id), "zone has no exported architecture");
            Need(allReservations > 0, "empty publication reservation");
        }
        static void CheckBits(int[] bits, int length, string what)
        {
            Need(bits != null && bits.Length == length, what + " absent");
            foreach (int bit in bits) Need(Finite(BitConverter.Int32BitsToSingle(bit)), what + " nonfinite");
        }
        static void CheckResources(Bundle bundle, int version, bool production, string target)
        {
            int meshCount = bundle.MeshResources?.Length ?? 0, materialCount = bundle.MaterialResources?.Length ?? 0;
            Need(version >= 4 || meshCount + materialCount == 0, "old catalog cannot carry typed shared assets");
            Need(meshCount <= 1024 && materialCount <= 1024, "typed resource count is excessive");
            var names = new HashSet<string>(StringComparer.Ordinal); var keys = new HashSet<string>(StringComparer.Ordinal); long raw = 0;
            if (bundle.MeshResources != null) foreach (var resource in bundle.MeshResources)
            {
                Need(resource != null && Identifier(resource.Key) && keys.Add(resource.Key) && AssetName(resource.AssetName)
                    && names.Add(resource.AssetName) && Array.IndexOf(bundle.AssetNames, resource.AssetName) >= 0
                    && resource.VertexCount > 0 && resource.IndexStart == 0 && resource.IndexCount > 0 && resource.IndexCount % 3 == 0
                    && (resource.IndexElementBytes == 2 || resource.IndexElementBytes == 4)
                    && resource.FirstVertex >= 0 && resource.SubMeshVertexCount > 0
                    && (long)resource.FirstVertex + resource.SubMeshVertexCount <= resource.VertexCount
                    && resource.VertexStrides != null && resource.VertexStrides.Length > 0 && resource.VertexStrides.Length <= 16,
                    "invalid typed shared mesh descriptor");
                long bytes = checked((long)resource.IndexCount * resource.IndexElementBytes);
                foreach (int stride in resource.VertexStrides) { Need(stride > 0 && stride <= 2048, "invalid shared vertex stride"); bytes = checked(bytes + (long)stride * resource.VertexCount); }
                CheckBits(resource.BoundsBits, 6, "shared mesh bounds"); CheckBits(resource.SubMeshBoundsBits, 6, "shared submesh bounds");
                for (int i = 3; i < 6; i++) Need(BitConverter.Int32BitsToSingle(resource.BoundsBits[i]) >= 0
                    && BitConverter.Int32BitsToSingle(resource.SubMeshBoundsBits[i]) >= 0, "negative shared bounds");
                Need(bytes == resource.RawGeometryBytes, "shared mesh raw sum differs"); raw = checked(raw + bytes);
            }
            if (bundle.MaterialResources != null) foreach (var resource in bundle.MaterialResources)
            {
                Need(resource != null && Identifier(resource.Key) && keys.Add(resource.Key) && AssetName(resource.AssetName)
                    && names.Add(resource.AssetName) && Array.IndexOf(bundle.AssetNames, resource.AssetName) >= 0
                    && !string.IsNullOrEmpty(resource.ShaderName) && resource.ShaderName.Length <= 1024 && resource.ShaderPassCount > 0
                    && resource.ShaderPassCount <= 64 && (string.IsNullOrEmpty(resource.NativeVariantAcceptanceSHA256)
                        ? !production : IsHash(resource.NativeVariantAcceptanceSHA256)), "invalid/unaccepted typed material resource");
                Need(!production || HasProductionMaterialTargetProfile(resource), "production Material requires target profile and independent variant acceptance");
                var profile = resource.TargetProfile;
                if (profile != null)
                {
                    Need(profile.Origin == "built-target-bundle" && profile.BuildTarget == target && profile.UnityVersion != null && profile.UnityVersion.Length <= 64
                        && !string.IsNullOrEmpty(profile.GraphicsDeviceType) && profile.GraphicsDeviceType != "Null" && profile.GraphicsDeviceType.Length <= 64
                        && profile.RenderPipelineType == "UnityEngine.Rendering.Universal.UniversalRenderPipeline" && profile.RenderPipelineTag == "UniversalPipeline"
                        && !string.IsNullOrEmpty(profile.PipelineAssetName) && profile.PipelineAssetName.Length <= 1024
                        && IsHash(profile.PipelineContractSHA256) && IsHash(profile.PipelineSourceFileSHA256) && IsHash(profile.ObservationSHA256)
                        && profile.BundleSHA256 == bundle.SHA256 && profile.ShaderName == resource.ShaderName && profile.RenderQueue == resource.RenderQueue && profile.EnableInstancing
                        && profile.PassNames != null && profile.PassNames.Length == resource.ShaderPassCount && profile.PassLightModes != null && profile.PassLightModes.Length == profile.PassNames.Length,
                        "invalid built-target Material profile linkage");
                    foreach (string name in profile.PassNames) Need(!string.IsNullOrEmpty(name) && name.Length <= 256, "invalid target pass name");
                    foreach (string mode in profile.PassLightModes) Need(mode != null && mode.Length <= 256, "invalid target LightMode");
                }
            }
            if (meshCount + materialCount > 0) Need(bundle.NativeReservationBytes >= checked(bundle.Bytes + 2 * raw + materialCount * 4096L),
                "typed shared native/staging reservation is incomplete");
        }
        static void CheckDraws(Chunk chunk, Dictionary<string, Bundle> bundles, HashSet<string> dependencies)
        {
            var identities = new HashSet<string>(StringComparer.Ordinal); long triangles = 0;
            foreach (var record in chunk.SharedDrawRecords)
            {
                Need(record != null && Identifier(record.SourceKey) && record.ContributorOrdinal >= 0 && record.SourceSubmesh >= 0
                    && record.OriginalSubmeshSlot >= 0 && identities.Add(record.ContributorOrdinal + ":" + record.SourceSubmesh)
                    && record.MeshSharedKey != null && dependencies.Contains(record.MeshSharedKey)
                    && record.MaterialSharedKey != null && dependencies.Contains(record.MaterialSharedKey), "shared draw identity/dependency differs");
                var meshBundle = bundles[record.MeshSharedKey]; var materialBundle = bundles[record.MaterialSharedKey];
                SharedMeshResource mesh = null;
                if (meshBundle.MeshResources != null) foreach (var resource in meshBundle.MeshResources) if (resource.Key == record.MeshKey) mesh = resource;
                bool material = false;
                if (materialBundle.MaterialResources != null) foreach (var resource in materialBundle.MaterialResources) if (resource.Key == record.MaterialKey) material = true;
                Need(mesh != null && material, "shared draw has unknown mesh/material resource");
                CheckBits(record.WorldMatrixBits, 16, "shared native matrix"); CheckBits(record.AnchorWorldPositionBits, 3, "shared native anchor");
                triangles = checked(triangles + mesh.IndexCount / 3);
            }
            Need(triangles == chunk.TriangleCount, "shared draw triangle sum differs from source marker authority");
        }
        static JObject ReadCatalogWire(string json)
        {
            JObject wire;
            try { wire = JObject.Parse(json, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error }); }
            catch (JsonReaderException error) { throw new InvalidOperationException("Prepared map render catalog: duplicate or malformed catalog JSON", error); }
            Need(wire["Shared"] is JArray && wire["Chunks"] is JArray, "catalog wire collections must be arrays");
            void CheckBundleWire(JToken token)
            {
                Need(token is JObject && token["Key"]?.Type == JTokenType.String, "catalog wire bundle mapping is invalid");
                var resources = token["MaterialResources"];
                Need(resources == null || resources.Type == JTokenType.Null || resources is JArray, "catalog material resources must be an array or absent");
                if (!(resources is JArray array)) return;
                foreach (var resource in array)
                {
                    Need(resource is JObject && resource["Key"]?.Type == JTokenType.String
                        && resource["AssetName"]?.Type == JTokenType.String, "catalog wire material mapping is invalid");
                    var profile = resource["TargetProfile"];
                    // Guard BEFORE Unity's native deserializer can ignore/coerce a
                    // malformed token into a default object or logical absence.
                    Need(profile == null || profile.Type == JTokenType.Null || profile is JObject, "invalid target Material profile token");
                }
            }
            foreach (var bundle in (JArray)wire["Shared"]) CheckBundleWire(bundle);
            foreach (var chunk in (JArray)wire["Chunks"])
            { Need(chunk is JObject, "catalog wire chunk must be an object"); CheckBundleWire(chunk["Bundle"]); }
            return wire;
        }
        static void RestoreWireProfilePresence(Bundle typed, JObject wire)
        {
            Need(typed != null && typed.Key == (string)wire["Key"], "native bundle key differs from catalog wire");
            var resources = wire["MaterialResources"] as JArray; int count = resources?.Count ?? 0;
            Need((typed.MaterialResources?.Length ?? 0) == count, "native material count differs from catalog wire");
            for (int i = 0; i < count; i++)
            {
                var resource = typed.MaterialResources[i]; var raw = (JObject)resources[i];
                Need(resource != null && resource.Key == (string)raw["Key"] && resource.AssetName == (string)raw["AssetName"],
                    "native material identity differs from catalog wire");
                var profile = raw["TargetProfile"];
                // Presence comes ONLY from the strict original wire. Unity also
                // instantiates the inline class when this field is omitted.
                if (profile == null || profile.Type == JTokenType.Null) resource.TargetProfile = null;
                else Need(resource.TargetProfile != null, "present target Material profile disappeared in native deserialization");
            }
        }
        public static Document Parse(string json, bool requireProduction = false)
        {
            Need(!string.IsNullOrEmpty(json) && json.Length <= MaximumJsonCharacters, "manifest text is missing or too large");
            var wire = ReadCatalogWire(json);
            var document = JsonUtility.FromJson<Document>(json);
            var shared = (JArray)wire["Shared"]; var chunks = (JArray)wire["Chunks"];
            Need(document != null && document.Shared != null && document.Shared.Length == shared.Count
                && document.Chunks != null && document.Chunks.Length == chunks.Count, "native catalog wire collection mapping differs");
            for (int i = 0; i < shared.Count; i++) RestoreWireProfilePresence(document.Shared[i], (JObject)shared[i]);
            for (int i = 0; i < chunks.Count; i++) RestoreWireProfilePresence(document.Chunks[i].Bundle, (JObject)chunks[i]["Bundle"]);
            Validate(document, requireProduction); return document;
        }
        public static Document Parse(TextAsset asset, bool requireProduction = false)
        {
            Need(asset != null, "manifest TextAsset is missing"); return Parse(asset.text, requireProduction);
        }
        static void RemoveAbsentMaterialProfiles(Bundle source, JObject wire)
        {
            Need(source != null && wire != null && (string)wire["Key"] == source.Key, "serialized bundle mapping differs");
            var resources = wire["MaterialResources"] as JArray;
            int count = source.MaterialResources?.Length ?? 0;
            Need((resources?.Count ?? 0) == count, "serialized material resource count differs");
            for (int i = 0; i < count; i++)
            {
                var original = source.MaterialResources[i]; var serialized = resources[i] as JObject;
                Need(original != null && serialized != null && (string)serialized["Key"] == original.Key
                    && (string)serialized["AssetName"] == original.AssetName, "serialized material resource mapping differs");
                // Unity's inline-class serializer expands a null class to an empty
                // default-shaped object. Only the ORIGINAL typed absence authorizes
                // omission. A present malformed profile is never pruned or repaired.
                if (original.TargetProfile == null) serialized.Remove("TargetProfile");
            }
        }
        static void CheckProfilePresence(Bundle original, Bundle reloaded)
        {
            int count = original.MaterialResources?.Length ?? 0;
            Need((reloaded.MaterialResources?.Length ?? 0) == count, "reloaded material count differs");
            for (int i = 0; i < count; i++) Need((original.MaterialResources[i].TargetProfile == null)
                == (reloaded.MaterialResources[i].TargetProfile == null), "optional target profile presence changed in native JSON roundtrip");
        }
        public static string Serialize(Document document, bool prettyPrint = false)
        {
            // Preserve Unity's exact field model (including Vector2 and integer bit
            // arrays), rather than serializing CLR/computed properties broadly.
            Validate(document);
            string native = JsonUtility.ToJson(document);
            Need(native.Length <= MaximumJsonCharacters, "manifest text is too large before canonical serialization");
            var wire = JObject.Parse(native, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
            var shared = wire["Shared"] as JArray; var chunks = wire["Chunks"] as JArray;
            Need(shared != null && shared.Count == document.Shared.Length && chunks != null && chunks.Count == document.Chunks.Length,
                "serialized catalog collection mapping differs");
            for (int i = 0; i < document.Shared.Length; i++) RemoveAbsentMaterialProfiles(document.Shared[i], shared[i] as JObject);
            for (int i = 0; i < document.Chunks.Length; i++) RemoveAbsentMaterialProfiles(document.Chunks[i].Bundle, chunks[i]["Bundle"] as JObject);
            string json = wire.ToString(prettyPrint ? Formatting.Indented : Formatting.None);
            var reloaded = Parse(json);
            Need(JsonUtility.ToJson(reloaded) == native, "canonical catalog changed native typed fields");
            for (int i = 0; i < document.Shared.Length; i++) CheckProfilePresence(document.Shared[i], reloaded.Shared[i]);
            for (int i = 0; i < document.Chunks.Length; i++) CheckProfilePresence(document.Chunks[i].Bundle, reloaded.Chunks[i].Bundle);
            return json;
        }
        public static Document Clone(Document document) => Parse(Serialize(document));
    }
}
