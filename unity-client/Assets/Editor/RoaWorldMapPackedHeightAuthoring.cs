#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;
using UnityEngine.Rendering;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Explicit, lossless publication of all compact map picking sources. Never saves a scene or changes a source mesh.</summary>
    public sealed class RoaWorldMapPackedHeightAuthoring : IPreprocessBuildWithReport
    {
        public const string AssetsRoot = "Assets/Art/Kromka/PackedMapHeights";
        const string ReceiptPath = AssetsRoot + "/publication.json";
        const string ReportPath = "Logs/game-quality-goal/packed-map-height-publication.json";
        const string RevalidationReportPath = "Logs/game-quality-goal/packed-map-height-revalidation.json";
        const int MaximumManifestBytes = 64 * 1024;
        const int MaximumBootstrapStages = 32;
        static bool _running;
        public int callbackOrder => 95;
        static void Need(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
        static string Hex(byte[] bytes) => BitConverter.ToString(bytes).Replace("-", "").ToLowerInvariant();
        static string Hash(byte[] bytes) { using var sha = SHA256.Create(); return Hex(sha.ComputeHash(bytes)); }
        static string FileHash(string path) { using var sha = SHA256.Create(); using var input = File.OpenRead(RoaWorldMapBuildSceneProjection.AuthorityPath(path)); return Hex(sha.ComputeHash(input)); }
        static bool Included(RoaWorldMapHeightCatalog.Entry entry) => entry.Context.EndsWith("/" + RoaWorldMapHeightCatalog.MobileRole, StringComparison.Ordinal)
            || entry.Context.Substring(entry.Context.LastIndexOf('/') + 1).StartsWith("cover:", StringComparison.Ordinal);
        static string Identity(RoaWorldMapHeightCatalog.Entry entry) => entry.SourceGuid + "_" + entry.SourceLocalId.ToString(CultureInfo.InvariantCulture);
        static string Output(BuildTarget target) => "Assets/StreamingAssets/" + RoaWorldMapPackedHeightCatalog.BundleFolder + "/" + target;
        public static string ProducerFingerprint()
        {
            string[] paths = { "Assets/Scripts/Game/RoaWorldMapPackedHeightIndex.cs", "Assets/Editor/RoaWorldMapPackedHeightIndexBaker.cs",
                "Assets/Scripts/World/RoaWorldMapPackedHeightCatalog.cs", "Assets/Editor/RoaWorldMapPackedHeightAuthoring.cs",
                "Assets/Scripts/Game/RoaWorldMapCompactHeightStorage.cs", "Assets/Editor/RoaWorldMapCompactHeightIndexBaker.cs" };
            return Hash(Encoding.UTF8.GetBytes(string.Join("\n", paths.Select(path => path + ":" + FileHash(path)))));
        }
        static void Folder(string path)
        {
            string parent = "Assets";
            foreach (string part in path.Split('/').Skip(1))
            {
                string child = parent + "/" + part;
                if (!AssetDatabase.IsValidFolder(child))
                {
                    if (Directory.Exists(child)) AssetDatabase.ImportAsset(child, ImportAssetOptions.ForceSynchronousImport);
                    else Need(!string.IsNullOrEmpty(AssetDatabase.CreateFolder(parent, part)), "Could not create packed output folder: " + child);
                }
                parent = child;
            }
        }
        static void WriteChanged(string path, byte[] bytes, bool import)
        {
            if (File.Exists(path) && new FileInfo(path).Length == bytes.LongLength && FileHash(path) == Hash(bytes)) return;
            if (path.StartsWith("Assets/", StringComparison.Ordinal)) Folder(Path.GetDirectoryName(path).Replace('\\', '/'));
            else Directory.CreateDirectory(Path.GetDirectoryName(path));
            string temporary = path + ".packed-height-stage";
            Need(!File.Exists(temporary), "An unfinished packed publication exists: " + temporary);
            bool retainFailedStage = false;
            try
            {
                File.WriteAllBytes(temporary, bytes);
                if (File.Exists(path)) File.Replace(temporary, path, null); else File.Move(temporary, path);
            }
            catch (IOException error)
            {
                int nativeError = System.Runtime.InteropServices.Marshal.GetLastWin32Error();
                retainFailedStage = true;
                try
                {
                    PreserveFailedPublication(path, temporary, bytes, error, nativeError);
                    // Only discard an exact stage once its intended payload and diagnostic are durable.
                    if (File.Exists(temporary) && FileHash(temporary) == Hash(bytes)) File.Delete(temporary);
                }
                catch (Exception diagnosticError) { Debug.LogWarning("Packed height failure preservation failed: " + diagnosticError); }
                throw;
            }
            finally { if (!retainFailedStage && File.Exists(temporary)) File.Delete(temporary); }
            if (import) AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
        }
        static JObject PublicationFileState(string path)
        {
            var row = new JObject { ["path"] = Path.GetFullPath(path), ["exists"] = File.Exists(path) };
            try
            {
                if (File.Exists(path)) { row["bytes"] = new FileInfo(path).Length; row["sha256"] = FileHash(path); row["attributes"] = File.GetAttributes(path).ToString(); }
            }
            catch (Exception error) { row["inspectionError"] = error.ToString(); }
            return row;
        }
        [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFileW(string path, uint access, uint share,
            IntPtr security, uint creation, uint flags, IntPtr template);
        static void PreserveFailedPublication(string path, string temporary, byte[] bytes, IOException error, int nativeError)
        {
            string folder = "Library/PackedMapHeightPublicationFailures/" + Guid.NewGuid().ToString("N");
            Directory.CreateDirectory(folder);
            string candidate = folder + "/candidate.bin";
            using (var file = new FileStream(candidate, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            { file.Write(bytes, 0, bytes.Length); file.Flush(true); }
            Need(FileHash(candidate) == Hash(bytes), "Preserved packed candidate bytes differ");
            var access = new JObject { ["attempted"] = false, ["mutationPerformed"] = false };
            if (Application.platform == RuntimePlatform.WindowsEditor)
            {
                try
                {
                    using var handle = CreateFileW(Path.GetFullPath(path), 0x00010000, 0x00000007, IntPtr.Zero, 3, 0, IntPtr.Zero);
                    int code = System.Runtime.InteropServices.Marshal.GetLastWin32Error();
                    access["attempted"] = true; access["granted"] = !handle.IsInvalid; access["win32Error"] = handle.IsInvalid ? code : 0;
                }
                catch (Exception queryError) { access["queryError"] = queryError.ToString(); }
            }
            var report = new JObject { ["schema"] = "roa.packedHeightPublicationFailure.v1", ["utc"] = DateTime.UtcNow.ToString("o"),
                ["error"] = error.ToString(), ["hresult"] = error.HResult, ["hresultHex"] = "0x" + error.HResult.ToString("X8"),
                ["lastNativeErrorSnapshotUnverified"] = nativeError, ["deleteAccess"] = access,
                ["target"] = PublicationFileState(path), ["stage"] = PublicationFileState(temporary), ["retainedCandidate"] = PublicationFileState(candidate),
                ["intendedBytes"] = bytes.LongLength, ["intendedSHA256"] = Hash(bytes),
                ["candidateIsNotPublishedOrReusableWithoutNormalGates"] = true, ["atomicReplacementRetried"] = false };
            byte[] encoded = Encoding.UTF8.GetBytes(report.ToString() + "\n");
            using (var file = new FileStream(folder + "/failure.json", FileMode.CreateNew, FileAccess.Write, FileShare.None))
            { file.Write(encoded, 0, encoded.Length); file.Flush(true); }
            Debug.LogError("Packed height publication failed; preserved payload and diagnostic: " + folder);
        }
        sealed class ManifestBootstrap
        {
            public string Bundle, StageBundle, StageManifest, Destination, Hash, PreviousHash;
            public long BundleBytes, PreviousBytes;
            public string BundleHash;
            public byte[] Bytes;
        }
        static byte[] ManifestBytes(string path)
        {
            Need(File.Exists(path) && new FileInfo(path).Length > 0 && new FileInfo(path).Length <= MaximumManifestBytes,
                "Missing or oversized packed bundle manifest: " + path);
            return File.ReadAllBytes(path);
        }
        static uint ManifestCrc(string bundlePath)
        {
            // This Unity API reads the adjacent .manifest; it does not compute
            // a checksum from the bundle. Bundle bytes have a separate SHA gate.
            Need(BuildPipeline.GetCRCForAssetBundle(bundlePath, out uint crc), "Packed bundle manifest CRC unavailable: " + bundlePath);
            return crc;
        }
        static void PublishedManifest(string bundlePath, RoaWorldMapPackedHeightCatalog.Entry entry, JObject output)
        {
            Need(output["manifestSHA256"]?.Type == JTokenType.String && output["manifestBytes"]?.Type == JTokenType.Integer,
                "Packed manifest receipt missing; use explicit output revalidation or a normal bake.");
            string path = bundlePath + ".manifest"; byte[] bytes = ManifestBytes(path);
            Need(bytes.LongLength == (long)output["manifestBytes"] && Hash(bytes) == (string)output["manifestSHA256"],
                "Published packed manifest bytes changed: " + path);
            uint crc = ManifestCrc(bundlePath);
            Need(crc == entry.Crc && crc == (uint)output["crc"], "Packed manifest CRC differs from catalog or receipt: " + path);
        }
        static ManifestBootstrap PrepareManifestBootstrap(BuildTarget target, string publishedBundle,
            RoaWorldMapPackedHeightCatalog.Entry entry, JObject output)
        {
            Need(output["manifestSHA256"] == null && output["manifestBytes"] == null,
                "Partially recorded packed manifest cannot use legacy bootstrap.");
            string root = Path.GetFullPath("Library/PackedMapHeightBundles/" + target);
            Need(Directory.Exists(root) && (File.GetAttributes(root) & FileAttributes.ReparsePoint) == 0,
                "Legacy manifest bootstrap requires the original bounded Library target stages.");
            var stages = Directory.EnumerateDirectories(root).Take(MaximumBootstrapStages + 1).OrderBy(path => path, StringComparer.Ordinal).ToArray();
            Need(stages.Length <= MaximumBootstrapStages, "Too many packed stages for bounded manifest bootstrap.");
            foreach (string stage in stages)
            {
                Need(Guid.TryParseExact(Path.GetFileName(stage), "N", out _) && (File.GetAttributes(stage) & FileAttributes.ReparsePoint) == 0,
                    "Unexpected directory in packed manifest bootstrap stages.");
                string staged = Path.Combine(stage, entry.BundleFile), manifest = staged + ".manifest";
                if (!File.Exists(staged) || !File.Exists(manifest)) continue;
                Need((File.GetAttributes(staged) & FileAttributes.ReparsePoint) == 0 && (File.GetAttributes(manifest) & FileAttributes.ReparsePoint) == 0,
                    "Refusing redirected packed bootstrap files.");
                if (new FileInfo(staged).Length != (long)output["bundleBytes"] || FileHash(staged) != (string)output["bundleSHA256"]) continue;
                byte[] bytes = ManifestBytes(manifest); string hash = Hash(bytes); uint crc = ManifestCrc(staged);
                Need(crc == entry.Crc && crc == (uint)output["crc"] && FileHash(manifest) == hash,
                    "Matching staged bundle has inconsistent manifest metadata.");
                string destination = publishedBundle + ".manifest";
                string previous = File.Exists(destination) ? FileHash(destination) : null;
                Need(previous == null || previous == hash, "Unrecorded published manifest differs from verified stage.");
                return new ManifestBootstrap { Bundle = entry.BundleFile, StageBundle = staged, StageManifest = manifest,
                    Destination = destination, Hash = hash, Bytes = bytes, PreviousHash = previous,
                    PreviousBytes = previous == null ? 0 : new FileInfo(destination).Length,
                    BundleBytes = (long)output["bundleBytes"], BundleHash = (string)output["bundleSHA256"] };
            }
            throw new InvalidOperationException("No byte-identical staged bundle with matching manifest remains; run a normal bake: " + entry.BundleFile);
        }
        static void RecheckBootstrap(ManifestBootstrap plan)
        {
            Need(new FileInfo(plan.StageBundle).Length == plan.BundleBytes && FileHash(plan.StageBundle) == plan.BundleHash
                && FileHash(plan.StageManifest) == plan.Hash && Hash(plan.Bytes) == plan.Hash,
                "Prepared manifest bootstrap source changed before publication.");
            Need(plan.PreviousHash == null ? !File.Exists(plan.Destination)
                : File.Exists(plan.Destination) && new FileInfo(plan.Destination).Length == plan.PreviousBytes && FileHash(plan.Destination) == plan.PreviousHash,
                "Published manifest changed while preparing legacy bootstrap.");
        }
        static void OnlyManifestMetadataAdded(JArray before, JArray after)
        {
            Need(before.Count == after.Count, "Revalidation changed output receipt coverage.");
            for (int i = 0; i < before.Count; i++)
            {
                var original = (JObject)before[i]; var current = (JObject)after[i].DeepClone();
                if (original["manifestSHA256"] == null && original["manifestBytes"] == null)
                { current.Remove("manifestSHA256"); current.Remove("manifestBytes"); }
                Need(JToken.DeepEquals(original, current), "Revalidation changed existing output receipt fields.");
            }
        }
        static Mesh Source(RoaWorldMapHeightCatalog.Entry entry)
        {
            Need(AssetDatabase.GUIDToAssetPath(entry.SourceGuid) == entry.SourcePath
                && AssetDatabase.GetAssetDependencyHash(entry.SourcePath).ToString() == entry.SourceDependencyHash, "Saved packed source identity changed: " + entry.Context);
            Mesh[] found = AssetDatabase.LoadAllAssetsAtPath(entry.SourcePath).OfType<Mesh>().Where(mesh =>
                AssetDatabase.TryGetGUIDAndLocalFileIdentifier(mesh, out string guid, out long id) && guid == entry.SourceGuid && id == entry.SourceLocalId).ToArray();
            Need(found.Length == 1 && !EditorUtility.IsDirty(found[0]), "Missing, ambiguous or dirty saved packed source: " + entry.Context);
            return found[0];
        }
        static void SameBounds(Bounds actual, float[] expected)
        {
            float[] values = { actual.center.x, actual.center.y, actual.center.z, actual.extents.x, actual.extents.y, actual.extents.z };
            Need(expected != null && expected.Length == values.Length, "Missing packed source bounds.");
            for (int i = 0; i < values.Length; i++) Need(BitConverter.SingleToInt32Bits(values[i]) == BitConverter.SingleToInt32Bits(expected[i]), "Packed source bounds changed.");
        }
        static List<Vector2> Samples(Mesh source)
        {
            Bounds bounds = source.bounds; var points = new List<Vector2>();
            for (int z = 0; z <= 8; z++) for (int x = 0; x <= 8; x++)
                points.Add(new Vector2(Mathf.Lerp(bounds.min.x, bounds.max.x, x / 8f), Mathf.Lerp(bounds.min.z, bounds.max.z, z / 8f)));
            // Include real triangle interiors, so narrow covers are not tested only by a coarse grid of misses.
            var layout = RoaWorldMapMeshHeightIndex.Describe(source);
            using (var lease = Mesh.AcquireReadOnlyMeshData(source))
            {
                var vertices = lease[0].GetVertexData<float>(layout.PositionStream);
                var i16 = layout.IndexFormat == IndexFormat.UInt16 ? lease[0].GetIndexData<ushort>() : default;
                var i32 = layout.IndexFormat == IndexFormat.UInt32 ? lease[0].GetIndexData<uint>() : default;
                Vector3 Vertex(int index) { int at = checked((index * layout.PositionStride + layout.PositionOffset) / 4); return new Vector3(vertices[at], vertices[at + 1], vertices[at + 2]); }
                foreach (var sub in layout.SubMeshes)
                {
                    int count = Math.Min(32, sub.IndexCount / 3);
                    for (int i = 0; i < count; i++)
                    {
                        int triangle = count > 1 ? (int)((long)i * (sub.IndexCount / 3 - 1) / (count - 1)) : 0, at = sub.IndexStart + triangle * 3;
                        int Index(int offset) => checked((int)(layout.IndexFormat == IndexFormat.UInt16 ? i16[offset] : i32[offset]) + sub.BaseVertex);
                        Vector3 a = Vertex(Index(at)), b = Vertex(Index(at + 1)), c = Vertex(Index(at + 2)), centre = (a + b + c) / 3;
                        points.Add(new Vector2(centre.x, centre.z)); points.Add(new Vector2(a.x, a.z));
                    }
                }
            }
            points.Add(new Vector2(bounds.min.x - 1, bounds.center.z)); points.Add(new Vector2(bounds.max.x + 1, bounds.center.z));
            points.Add(new Vector2(bounds.center.x, bounds.min.z - 1)); points.Add(new Vector2(bounds.center.x, bounds.max.z + 1));
            return points;
        }
        static int VerifyQueries(Mesh source, TextAsset v4, TextAsset packed, RoaWorldMapHeightCatalog.Entry entry)
        {
            var points = Samples(source);
            using var expected = RoaWorldMapMeshHeightIndex.Open(source, v4, entry.GeometryFingerprint);
            using var actual = RoaWorldMapPackedHeightIndex.Open(packed, entry.GeometryFingerprint);
            SameBounds(actual.Bounds, entry.Bounds);
            Need(actual.VertexCount == entry.VertexCount && actual.TriangleCount == entry.IndexCount / 3, "Packed source counts differ.");
            foreach (var point in points)
            {
                bool ef = expected.TryHeight(point.x, point.y, out float eh), af = actual.TryHeight(point.x, point.y, out float ah);
                Need(ef == af && BitConverter.SingleToInt32Bits(eh) == BitConverter.SingleToInt32Bits(ah), "Packed exact query differs: " + entry.Context + " at " + point);
            }
            return points.Count;
        }
        static RoaWorldMapHeightCatalog.Document Input()
        {
            var input = RoaWorldMapHeightCatalog.Parse(File.ReadAllText(RoaWorldMapHeightCatalog.CatalogAssetPath));
            Need(FileHash(input.ScenePath) == input.SourceSceneFingerprint, "Packed publication source scene changed.");
            return input;
        }
        static int PackedPayloadVersion(string path)
        {
            using var stream = File.OpenRead(path); var header = new byte[8];
            Need(stream.Read(header, 0, header.Length) == header.Length, "Packed payload header is truncated.");
            Need(BitConverter.IsLittleEndian && BitConverter.ToInt32(header, 0) == RoaWorldMapPackedHeightIndex.PackedMagic, "Unsupported packed payload endian/magic.");
            int version = BitConverter.ToInt32(header, 4); Need(version == 1 || version == 2, "Unsupported packed payload version."); return version;
        }
        static void ValidatePackedPayload(byte[] bytes)
        {
            Need(bytes != null && bytes.Length >= 8, "Packed payload is truncated.");
            int version = BitConverter.ToInt32(bytes, 4);
            if (version == 1) RoaWorldMapPackedHeightIndexBaker.ValidatePayload(bytes);
            else if (version == 2) RoaWorldMapCompactHeightIndexBaker.ValidatePayload(bytes);
            else throw new InvalidOperationException("Unsupported packed payload checksum version.");
        }
        static RoaWorldMapPackedHeightIndexBaker.Result BuildPacked(Mesh source, TextAsset v4, string geometry, bool compact)
        {
            var legacy = RoaWorldMapPackedHeightIndexBaker.Bake(source, v4, geometry);
            if (!compact) return legacy;
            TextAsset asset = null;
            try
            {
                asset = new TextAsset(new ReadOnlySpan<byte>(legacy.Bytes)) { hideFlags = HideFlags.DontSave };
                var result = RoaWorldMapCompactHeightIndexBaker.Transcode(asset, geometry);
                return new RoaWorldMapPackedHeightIndexBaker.Result { Bytes = result.Bytes, GeometryFingerprint = result.GeometryFingerprint, PayloadFingerprint = result.PayloadFingerprint };
            }
            finally { if (asset != null) UnityEngine.Object.DestroyImmediate(asset); legacy.Bytes = null; }
        }
        public static string LastCompactRepackReportPath { get; private set; }
        // Explicit representation upgrade. This never invokes Source(), reads
        // source MeshData, regenerates original V4, paints ground or saves a scene.
        // The caller supplies immutable pre-run SHA values, not "whatever is current".
        public static string RepackExistingLosslessV2(BuildTarget target, string expectedCatalogSHA256, string expectedReceiptSHA256)
        {
            Need(!_running && !AssetDatabase.IsAssetImportWorkerProcess() && !EditorApplication.isPlayingOrWillChangePlaymode
                && !BuildPipeline.isBuildingPlayer, "Compact repack requires idle primary Edit mode outside a build.");
            Need(target == BuildTarget.WebGL || target == BuildTarget.StandaloneWindows64 || target == BuildTarget.StandaloneOSX || target == BuildTarget.StandaloneLinux64,
                "Compact repack target is unsupported.");
            Need(expectedCatalogSHA256 != null && expectedCatalogSHA256.Length == 64 && expectedReceiptSHA256 != null && expectedReceiptSHA256.Length == 64,
                "Compact repack requires explicit prior catalog/receipt SHA-256.");
            string publication = Guid.NewGuid().ToString("N"), evidence = "Logs/game-quality-goal/packed-height-v2-publication/" + publication;
            Directory.CreateDirectory(evidence); string reportPath = evidence + "/report.json"; LastCompactRepackReportPath = reportPath; _running = true;
            var report = new JObject { ["status"] = "RUNNING", ["publicationId"] = publication, ["target"] = target.ToString(),
                ["startedUtc"] = DateTime.UtcNow.ToString("o"), ["mode"] = "lossless-V1-to-V2-representation-upgrade",
                ["sourceMeshLoads"] = 0, ["fullSourceMeshGeometryRecomputed"] = false, ["sourceSceneSaves"] = 0,
                ["terrainPaintRuns"] = 0, ["originalV4Bakes"] = 0, ["architectureHeightBindingsUpdated"] = false,
                ["nativeBundleOrBrowserAcceptance"] = false, ["rows"] = new JArray() };
            void Progress(string phase) { report["phase"] = phase; File.WriteAllText(reportPath, report.ToString() + "\n"); }
            var snapshots = new Dictionary<string, string>(StringComparer.Ordinal);
            var importSnapshots = new Dictionary<string, (string guid, string dependency)>(StringComparer.Ordinal);
            void Bind(string path)
            {
                Need(File.Exists(path), "Compact repack input missing: " + path);
                if (!snapshots.ContainsKey(path)) snapshots.Add(path, FileHash(path));
            }
            void Stable()
            {
                foreach (var pair in snapshots) Need(FileHash(pair.Key) == pair.Value, "Compact repack input changed: " + pair.Key);
                foreach (var pair in importSnapshots)
                    Need(AssetDatabase.GUIDToAssetPath(pair.Value.guid) == pair.Key
                        && AssetDatabase.GetAssetDependencyHash(pair.Key).ToString() == pair.Value.dependency,
                        "Compact repack source import changed: " + pair.Key);
                RoaWorldMapHeightCatalogAuthoring.ValidatePlayInputs();
            }
            try
            {
                Need(FileHash(RoaWorldMapPackedHeightCatalog.CatalogAssetPath) == expectedCatalogSHA256 && FileHash(ReceiptPath) == expectedReceiptSHA256,
                    "Prior compact publication differs from the caller's frozen input.");
                byte[] priorCatalogBytes = File.ReadAllBytes(RoaWorldMapPackedHeightCatalog.CatalogAssetPath), priorReceiptBytes = File.ReadAllBytes(ReceiptPath);
                Need(Hash(priorCatalogBytes) == expectedCatalogSHA256 && Hash(priorReceiptBytes) == expectedReceiptSHA256,
                    "Captured prior metadata differs from caller's frozen bytes.");
                Bind(RoaWorldMapPackedHeightCatalog.CatalogAssetPath); Bind(ReceiptPath);
                Need(snapshots[RoaWorldMapPackedHeightCatalog.CatalogAssetPath] == expectedCatalogSHA256 && snapshots[ReceiptPath] == expectedReceiptSHA256,
                    "Prior metadata changed before initial immutable binding.");
                File.WriteAllBytes(evidence + "/prior-catalog.json", priorCatalogBytes); File.WriteAllBytes(evidence + "/prior-receipt.json", priorReceiptBytes);
                // This defers ONLY current packed-producer equality. It keeps
                // current saved-source/import coverage and every old payload,
                // bundle SHA/size plus sidecar SHA/size/CRC guard.
                Progress("validating-prior-publication"); ValidatePublishedCore(target, false);
                var prior = RoaWorldMapPackedHeightCatalog.Parse(Encoding.UTF8.GetString(priorCatalogBytes));
                var oldReceipt = JObject.Parse(Encoding.UTF8.GetString(priorReceiptBytes));
                Need(FileHash(RoaWorldMapPackedHeightCatalog.CatalogAssetPath) == expectedCatalogSHA256 && FileHash(ReceiptPath) == expectedReceiptSHA256,
                    "Prior metadata changed during validation.");
                var input = Input(); var geometry = input.Entries.Where(Included).ToDictionary(e => e.Context, StringComparer.Ordinal);
                Need(prior.HeightCatalogSHA256 == FileHash(RoaWorldMapHeightCatalog.CatalogAssetPath) && prior.SourceSceneFingerprint == input.SourceSceneFingerprint
                    && FileHash(input.ScenePath) == prior.SourceSceneFingerprint && prior.Target == target.ToString(),
                    "Captured prior metadata no longer binds the current geometry catalog/scene/target.");
                Need(prior.Entries.Length == 214 && geometry.Count == 214, "Expected complete current 214-source coverage; no subset upgrade is permitted.");
                string producer = ProducerFingerprint(); Bind(input.ScenePath); Bind(input.ScenePath + ".meta");
                Bind(RoaWorldMapHeightCatalog.CatalogAssetPath); Bind(RoaWorldMapHeightCatalog.CatalogAssetPath + ".meta");
                Bind(RoaWorldMapPackedHeightCatalog.CatalogAssetPath); Bind(RoaWorldMapPackedHeightCatalog.CatalogAssetPath + ".meta"); Bind(ReceiptPath); Bind(ReceiptPath + ".meta");
                var oldOutputs = ((JArray)oldReceipt["outputs"]).OfType<JObject>().ToDictionary(o => (string)o["bundle"], StringComparer.Ordinal);
                var document = RoaWorldMapPackedHeightCatalog.Parse(Encoding.UTF8.GetString(priorCatalogBytes));
                document.ProducerFingerprint = producer;
                var outputs = new JArray(); var builds = new List<AssetBundleBuild>();
                string stage = "Library/PackedMapHeightBundles/" + target + "/" + publication, assetFolder = AssetsRoot + "/v2_" + publication;
                Directory.CreateDirectory(stage + "/payloads");
                // Freeze the entire saved source closure BEFORE transcoding the
                // first payload. Hash source files only at phase boundaries.
                foreach (var source in geometry.Values)
                {
                    Bind(source.SourcePath); Bind(source.SourcePath + ".meta");
                    if (!importSnapshots.ContainsKey(source.SourcePath)) importSnapshots.Add(source.SourcePath, (source.SourceGuid, source.SourceDependencyHash));
                    string v4Path = "Assets/Resources/" + source.ResourceKey + ".bytes"; Bind(v4Path); Bind(v4Path + ".meta");
                }
                foreach (var entry in prior.Entries)
                {
                    var originalOutput = oldOutputs[entry.BundleFile]; string originalAsset = (string)originalOutput["asset"];
                    Bind(originalAsset); Bind(originalAsset + ".meta"); Bind(Output(target) + "/" + entry.BundleFile); Bind(Output(target) + "/" + entry.BundleFile + ".manifest");
                }
                Need(snapshots[RoaWorldMapPackedHeightCatalog.CatalogAssetPath] == expectedCatalogSHA256 && snapshots[ReceiptPath] == expectedReceiptSHA256,
                    "Entire frozen source closure no longer belongs to caller's prior publication.");
                Stable();
                long priorBytes = 0, nextBytes = 0; int roundTrips = 0;
                foreach (var group in document.Entries.GroupBy(e => e.BundleFile).OrderBy(g => g.Key, StringComparer.Ordinal))
                {
                    string priorBundleName = group.Key; var first = group.First(); var source = geometry[first.Context]; var recorded = oldOutputs[priorBundleName];
                    Need((string)recorded["sourcePath"] == source.SourcePath && (string)recorded["sourceGUID"] == source.SourceGuid
                        && (long)recorded["sourceLocalID"] == source.SourceLocalId && (string)recorded["sourceDependencyHash"] == source.SourceDependencyHash,
                        "Prior source identity differs from current saved geometry binding: " + first.Context);
                    string priorAsset = (string)recorded["asset"];
                    byte[] oldBytes = File.ReadAllBytes(priorAsset); TextAsset oldAsset = null, compactAsset = null;
                    try
                    {
                        Need(Hash(oldBytes) == (string)recorded["assetSHA256"] && oldBytes.LongLength == first.IndexBytes,
                            "Prior immutable payload changed during compact repack.");
                        oldAsset = new TextAsset(new ReadOnlySpan<byte>(oldBytes)) { hideFlags = HideFlags.DontSave };
                        var compact = RoaWorldMapCompactHeightIndexBaker.Transcode(oldAsset, first.GeometryFingerprint);
                        compactAsset = new TextAsset(new ReadOnlySpan<byte>(compact.Bytes)) { hideFlags = HideFlags.DontSave };
                        byte[] restored = RoaWorldMapCompactHeightIndexBaker.ExpandV1ForProof(compactAsset, first.GeometryFingerprint);
                        Need(restored.AsSpan().SequenceEqual(oldBytes), "Entire prior V1 stream does not reverse-byte-match: " + first.Context); restored = null;
                        // Tiny entries may grow by one offset table; the entire
                        // publication, rather than an easier subset, must shrink.
                        string name = Identity(source) + "_" + compact.PayloadFingerprint.Substring(0, 16), assetPath = assetFolder + "/" + name + ".bytes";
                        string bundle = "h2_" + publication.Substring(0, 8) + "_" + name + ".bundle";
                        string stagedPayload = stage + "/payloads/" + name + ".bytes";
                        Need(!File.Exists(assetPath) && !File.Exists(stagedPayload) && !File.Exists(Output(target) + "/" + bundle), "New compact output unexpectedly exists.");
                        File.WriteAllBytes(stagedPayload, compact.Bytes);
                        using (var reader = RoaWorldMapPackedHeightIndex.Open(compactAsset, first.GeometryFingerprint))
                        {
                            SameBounds(reader.Bounds, first.Bounds);
                            Need(reader.VertexCount == first.VertexCount && reader.TriangleCount == first.TriangleCount
                                && reader.PayloadFingerprint == compact.PayloadFingerprint, "Compact runtime metadata differs from preserved geometry.");
                        }
                        foreach (var entry in group)
                        {
                            Need(geometry.TryGetValue(entry.Context, out var binding) && binding.SourceGuid == source.SourceGuid
                                && binding.SourceLocalId == source.SourceLocalId && binding.GeometryFingerprint == entry.GeometryFingerprint
                                && entry.GeometryFingerprint == first.GeometryFingerprint, "Ambiguous compact source contexts.");
                            entry.PayloadFingerprint = compact.PayloadFingerprint; entry.AssetName = assetPath.ToLowerInvariant(); entry.BundleFile = bundle; entry.IndexBytes = compact.Bytes.LongLength;
                        }
                        var output = (JObject)recorded.DeepClone();
                        output["asset"] = assetPath; output["assetSHA256"] = Hash(compact.Bytes); output["bytes"] = compact.Bytes.LongLength; output["bundle"] = bundle;
                        output.Remove("bundleSHA256"); output.Remove("bundleBytes"); output.Remove("crc"); output.Remove("manifestSHA256"); output.Remove("manifestBytes");
                        output["priorAssetSHA256"] = (string)recorded["assetSHA256"]; output["priorBundle"] = priorBundleName;
                        outputs.Add(output); builds.Add(new AssetBundleBuild { assetBundleName = bundle, assetNames = new[] { assetPath } });
                        ((JArray)report["rows"]).Add(new JObject { ["context"] = source.Context, ["geometryFingerprint"] = source.GeometryFingerprint,
                            ["priorPayloadSHA256"] = (string)recorded["assetSHA256"], ["priorBytes"] = oldBytes.LongLength,
                            ["newAsset"] = assetPath, ["stagedPayload"] = stagedPayload, ["newSHA256"] = Hash(compact.Bytes), ["newBytes"] = compact.Bytes.LongLength,
                            ["entireV1ReverseByteEqual"] = true });
                        priorBytes += oldBytes.LongLength; nextBytes += compact.Bytes.LongLength; roundTrips++;
                    }
                    finally { if (oldAsset != null) UnityEngine.Object.DestroyImmediate(oldAsset); if (compactAsset != null) UnityEngine.Object.DestroyImmediate(compactAsset); }
                    Progress("verified-sequential-format-roundtrips");
                }
                Need(roundTrips == 214 && outputs.Count == 214 && builds.Count == 214 && nextBytes < priorBytes, "Compact repack did not verify all 214 unique payloads.");
                Stable(); Need(ProducerFingerprint() == producer, "Compact producer changed during proof.");
                // No Assets output is published until ALL reverse proofs pass.
                Progress("publishing-new-owned-payload-assets");
                foreach (JObject output in outputs)
                {
                    string asset = (string)output["asset"], staged = stage + "/payloads/" + Path.GetFileName(asset);
                    Need(FileHash(staged) == (string)output["assetSHA256"] && new FileInfo(staged).Length == (long)output["bytes"], "Owned staged compact payload changed.");
                    WriteChanged(asset, File.ReadAllBytes(staged), true);
                }
                Progress("building-new-independent-target-bundles");
                for (int at = 0; at < builds.Count; at += 16)
                {
                    var batch = builds.Skip(at).Take(16).ToArray();
                    var manifest = BuildPipeline.BuildAssetBundles(stage, batch, BuildAssetBundleOptions.ChunkBasedCompression | BuildAssetBundleOptions.StrictMode, target);
                    Need(manifest != null, "Compact bundle build failed.");
                    foreach (var build in batch) Need(manifest.GetAllDependencies(build.assetBundleName).Length == 0, "Compact height bundle has unexpected dependencies.");
                }
                foreach (JObject output in outputs)
                {
                    string bundle = (string)output["bundle"], built = stage + "/" + bundle, destination = Output(target) + "/" + bundle;
                    byte[] sidecar = ManifestBytes(built + ".manifest"); uint crc = ManifestCrc(built);
                    WriteChanged(destination, File.ReadAllBytes(built), false); WriteChanged(destination + ".manifest", sidecar, false);
                    output["bundleSHA256"] = FileHash(destination); output["bundleBytes"] = new FileInfo(destination).Length; output["crc"] = crc;
                    output["manifestSHA256"] = Hash(sidecar); output["manifestBytes"] = sidecar.LongLength;
                    foreach (var entry in document.Entries.Where(e => e.BundleFile == bundle)) entry.Crc = crc;
                }
                Stable(); Need(ProducerFingerprint() == producer, "Compact producer changed during bundle publication.");
                RoaWorldMapPackedHeightCatalog.Validate(document);
                // Contexts, original geometry identities, Float32 bounds and all
                // source counts must remain unchanged. Only representation fields
                // and the packed producer may differ.
                var expectedDocument = JObject.Parse(Encoding.UTF8.GetString(priorCatalogBytes)); expectedDocument["ProducerFingerprint"] = producer;
                var nextDocument = JObject.Parse(JsonUtility.ToJson(document, true));
                foreach (var pair in ((JArray)expectedDocument["Entries"]).OfType<JObject>().Zip(((JArray)nextDocument["Entries"]).OfType<JObject>(), (a,b) => (a,b)))
                    foreach (string key in new[] { "PayloadFingerprint", "BundleFile", "AssetName", "IndexBytes", "Crc" }) pair.a[key] = pair.b[key].DeepClone();
                Need(JToken.DeepEquals(expectedDocument, nextDocument), "Compact upgrade changed original geometry/source metadata.");
                var sourceProof = new JArray(snapshots.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => new JObject { ["path"] = p.Key, ["sha256"] = p.Value }));
                report["immutableInputs"] = sourceProof; report["priorCatalogSHA256"] = expectedCatalogSHA256; report["priorReceiptSHA256"] = expectedReceiptSHA256;
                report["priorProducerFingerprint"] = prior.ProducerFingerprint; report["producerFingerprint"] = producer;
                report["roundTripPayloads"] = roundTrips; report["priorBytes"] = priorBytes; report["payloadBytes"] = nextBytes; report["savingBytes"] = priorBytes - nextBytes;
                Progress("committing-separate-catalog-and-receipt");
                WriteChanged(RoaWorldMapPackedHeightCatalog.CatalogAssetPath, Encoding.UTF8.GetBytes(JsonUtility.ToJson(document, true) + "\n"), true);
                var receipt = new JObject { ["schema"] = "roa.packedMapHeightPublication.v1", ["publicationId"] = publication,
                    ["catalogSHA256"] = FileHash(RoaWorldMapPackedHeightCatalog.CatalogAssetPath), ["heightCatalogSHA256"] = document.HeightCatalogSHA256,
                    ["producerFingerprint"] = producer, ["target"] = target.ToString(), ["outputs"] = outputs,
                    ["priorCatalogSHA256"] = expectedCatalogSHA256, ["priorReceiptSHA256"] = expectedReceiptSHA256, ["priorProducerFingerprint"] = prior.ProducerFingerprint };
                WriteChanged(ReceiptPath, Encoding.UTF8.GetBytes(receipt.ToString() + "\n"), true); ValidatePublished(target);
                report["status"] = "PASS_OFFLINE_V2_PUBLICATION_NOT_NATIVE_OR_BROWSER_ACCEPTANCE";
                report["catalogSHA256"] = FileHash(RoaWorldMapPackedHeightCatalog.CatalogAssetPath); report["receiptSHA256"] = FileHash(ReceiptPath);
                report["sourceGeometryProvenance"] = "Prior accepted geometry fingerprint and saved mesh/import bindings, current stable source hashes, complete reverse V1 bytes; Mesh geometry was not recomputed.";
                report["publicationCommit"] = "Fresh uniquely named outputs; catalog/receipt replaced separately. Interruption fails the strict gate. Old files and prior raw metadata remain preserved.";
                return reportPath;
            }
            catch (Exception error) { report["status"] = "FAIL"; report["error"] = error.ToString(); throw; }
            finally { _running = false; report["finishedUtc"] = DateTime.UtcNow.ToString("o"); File.WriteAllText(reportPath, report.ToString() + "\n"); }
        }

        [MenuItem("Realm of Ashes/World map packed picking/Bake WebGL bundles")]
        public static void BakeWebGl() => Bake(BuildTarget.WebGL);
        [MenuItem("Realm of Ashes/World map packed picking/Bake Windows bundles")]
        public static void BakeWindows() => Bake(BuildTarget.StandaloneWindows64);
        public static void BakeActiveTarget() => Bake(EditorUserBuildSettings.activeBuildTarget);
        public static void Bake(BuildTarget target)
        {
            Need(!_running && !EditorApplication.isPlayingOrWillChangePlaymode && !BuildPipeline.isBuildingPlayer, "Packed publication requires idle Edit mode outside a player build.");
            Need(target == BuildTarget.WebGL || target == BuildTarget.StandaloneWindows64 || target == BuildTarget.StandaloneOSX || target == BuildTarget.StandaloneLinux64,
                "Packed publication target is not supported by the runtime catalog.");
            _running = true;
            var report = new JObject { ["status"] = "RUNNING", ["target"] = target.ToString(), ["sourceScenesSaved"] = false,
                ["sourceMeshesModified"] = false, ["nativePlayerMemoryOrVisualAcceptance"] = false };
            try
            {
                RoaWorldMapHeightCatalogAuthoring.ValidatePublished();
                var input = Input(); string inputHash = FileHash(RoaWorldMapHeightCatalog.CatalogAssetPath), producer = ProducerFingerprint();
                var sources = input.Entries.Where(Included).OrderBy(entry => entry.Context, StringComparer.Ordinal).ToArray();
                Need(sources.Length > 0, "No compact ground/cover/exterior sources were discovered.");
                var entries = new List<RoaWorldMapPackedHeightCatalog.Entry>(); var outputs = new JArray(); var builds = new List<AssetBundleBuild>();
                int sampleCount = 0;
                foreach (var group in sources.GroupBy(Identity).OrderBy(group => group.Key, StringComparer.Ordinal))
                {
                    var entry = group.First(); Mesh source = Source(entry);
                    string v4Path = "Assets/Resources/" + entry.ResourceKey + ".bytes";
                    var v4 = AssetDatabase.LoadAssetAtPath<TextAsset>(v4Path); Need(v4 != null, "Missing verified V4 index: " + v4Path);
                    var result = BuildPacked(source, v4, entry.GeometryFingerprint, true);
                    string assetPath = AssetsRoot + "/" + group.Key + "_" + result.PayloadFingerprint.Substring(0, 16) + ".bytes";
                    WriteChanged(assetPath, result.Bytes, true);
                    var packed = AssetDatabase.LoadAssetAtPath<TextAsset>(assetPath); Need(packed != null, "Packed source did not import: " + assetPath);
                    sampleCount += VerifyQueries(source, v4, packed, entry);
                    long length = result.Bytes.LongLength; string sha = Hash(result.Bytes);
                    string bundle = "h_" + group.Key + "_" + result.PayloadFingerprint.Substring(0, 16) + ".bundle";
                    foreach (var context in group)
                    {
                        Need(context.GeometryFingerprint == entry.GeometryFingerprint && context.VertexCount == entry.VertexCount && context.IndexCount == entry.IndexCount,
                            "One packed source has inconsistent context metadata.");
                        entries.Add(new RoaWorldMapPackedHeightCatalog.Entry { Context = context.Context, GeometryFingerprint = entry.GeometryFingerprint,
                            PayloadFingerprint = result.PayloadFingerprint, BundleFile = bundle, AssetName = assetPath.ToLowerInvariant(), IndexBytes = length,
                            Bounds = (float[])context.Bounds.Clone(), VertexCount = entry.VertexCount, TriangleCount = entry.IndexCount / 3,
                            SubMeshCount = entry.SubMeshes.Length / RoaWorldMapMeshHeightIndex.SubMeshWords });
                    }
                    outputs.Add(new JObject { ["asset"] = assetPath, ["assetSHA256"] = sha, ["bytes"] = length,
                        ["sourcePath"] = entry.SourcePath, ["sourceGUID"] = entry.SourceGuid, ["sourceLocalID"] = entry.SourceLocalId,
                        ["sourceDependencyHash"] = entry.SourceDependencyHash, ["bundle"] = bundle });
                    builds.Add(new AssetBundleBuild { assetBundleName = bundle, assetNames = new[] { assetPath } });
                    // Only generated packed assets are explicitly released; shared authored meshes remain untouched.
                    Resources.UnloadAsset(packed); result.Bytes = null; source = null; v4 = null; packed = null;
                    GC.Collect(); EditorUtility.UnloadUnusedAssetsImmediate();
                }
                string stage = "Library/PackedMapHeightBundles/" + target + "/" + Guid.NewGuid().ToString("N"); Directory.CreateDirectory(stage);
                for (int at = 0; at < builds.Count; at += 16)
                {
                    var batch = builds.Skip(at).Take(16).ToArray();
                    var manifest = BuildPipeline.BuildAssetBundles(stage, batch, BuildAssetBundleOptions.ChunkBasedCompression | BuildAssetBundleOptions.StrictMode, target);
                    Need(manifest != null, "Packed height bundle build failed.");
                    foreach (var build in batch) Need(manifest.GetAllDependencies(build.assetBundleName).Length == 0, "Packed height bundle unexpectedly has dependencies.");
                    GC.Collect(); EditorUtility.UnloadUnusedAssetsImmediate();
                }
                foreach (JObject output in outputs)
                {
                    string bundle = (string)output["bundle"], staged = stage + "/" + bundle;
                    uint crc = 0;
                    Need(File.Exists(staged) && BuildPipeline.GetCRCForAssetBundle(staged, out crc), "Packed height bundle CRC unavailable: " + bundle);
                    byte[] manifestBytes = ManifestBytes(staged + ".manifest");
                    foreach (var entry in entries.Where(entry => entry.BundleFile == bundle)) entry.Crc = crc;
                    string destination = Output(target) + "/" + bundle;
                    WriteChanged(destination, File.ReadAllBytes(staged), false);
                    WriteChanged(destination + ".manifest", manifestBytes, false);
                    output["bundleSHA256"] = FileHash(destination); output["bundleBytes"] = new FileInfo(destination).Length; output["crc"] = crc;
                    output["manifestSHA256"] = Hash(manifestBytes); output["manifestBytes"] = manifestBytes.LongLength;
                }
                Need(FileHash(RoaWorldMapHeightCatalog.CatalogAssetPath) == inputHash && FileHash(input.ScenePath) == input.SourceSceneFingerprint
                    && ProducerFingerprint() == producer, "Packed publication inputs changed while exporting.");
                RoaWorldMapHeightCatalogAuthoring.ValidatePlayInputs();
                var document = new RoaWorldMapPackedHeightCatalog.Document { Target = target.ToString(), SourceSceneFingerprint = input.SourceSceneFingerprint,
                    HeightCatalogSHA256 = inputHash, ProducerFingerprint = producer, Entries = entries.OrderBy(entry => entry.Context, StringComparer.Ordinal).ToArray() };
                RoaWorldMapPackedHeightCatalog.Validate(document);
                // Bundle/payload filenames are content addressed. Catalog and receipt
                // are replaced separately; interruption between them is fail closed
                // at ValidatePublished, never a claim of a transactional publication.
                WriteChanged(RoaWorldMapPackedHeightCatalog.CatalogAssetPath, Encoding.UTF8.GetBytes(JsonUtility.ToJson(document, true) + "\n"), true);
                var receipt = new JObject { ["schema"] = "roa.packedMapHeightPublication.v1", ["catalogSHA256"] = FileHash(RoaWorldMapPackedHeightCatalog.CatalogAssetPath),
                    ["heightCatalogSHA256"] = inputHash, ["producerFingerprint"] = producer, ["target"] = target.ToString(), ["outputs"] = outputs };
                WriteChanged(ReceiptPath, Encoding.UTF8.GetBytes(receipt.ToString() + "\n"), true);
                ValidatePublished(target);
                report["status"] = "PASS_OFFLINE_PUBLICATION"; report["contexts"] = entries.Count; report["uniquePayloads"] = builds.Count;
                report["payloadBytes"] = entries.GroupBy(entry => entry.BundleFile).Sum(group => group.First().IndexBytes); report["exactHeightSamples"] = sampleCount;
                report["catalogSHA256"] = FileHash(RoaWorldMapPackedHeightCatalog.CatalogAssetPath); report["producerFingerprint"] = producer;
                report["publicationCommit"] = "Content-addressed outputs; separate catalog/receipt replacement, interrupted commit rejected by freshness gate.";
                Debug.Log("[PACKED MAP HEIGHT] Published " + entries.Count + " contexts in " + builds.Count + " independent " + target + " bundles; native player acceptance is still required.");
            }
            catch (Exception error) { report["status"] = "FAIL"; report["error"] = error.ToString(); throw; }
            finally { _running = false; Directory.CreateDirectory(Path.GetDirectoryName(ReportPath)); File.WriteAllText(ReportPath, report.ToString() + "\n"); }
        }
        [MenuItem("Realm of Ashes/World map packed picking/Revalidate existing WebGL outputs")]
        public static void RevalidateWebGlOutputs() => RevalidateExistingOutputs(BuildTarget.WebGL);
        public static void RevalidateExistingOutputs(BuildTarget target)
        {
            Need(!_running && !EditorApplication.isPlayingOrWillChangePlaymode && !BuildPipeline.isBuildingPlayer,
                "Packed output revalidation requires idle Edit mode outside a build.");
            Need(target == BuildTarget.WebGL || target == BuildTarget.StandaloneWindows64 || target == BuildTarget.StandaloneOSX || target == BuildTarget.StandaloneLinux64,
                "Packed revalidation target is not supported.");
            _running = true;
            var report = new JObject { ["status"] = "RUNNING", ["startedUtc"] = DateTime.UtcNow.ToString("o"), ["target"] = target.ToString(),
                ["payloadFilesWritten"] = 0, ["bundleFilesWritten"] = 0, ["bundleBuilds"] = 0, ["sourceScenesSaved"] = false,
                ["sourceMeshesModified"] = false, ["nativePlayerMemoryOrVisualAcceptance"] = false,
                ["crcRationale"] = "Unity reads CRC from an adjacent manifest; bundle SHA is verified separately. Legacy manifests require a byte-identical bounded Library stage and are published only after complete regeneration equality.",
                ["regenerated"] = new JArray() };
            try
            {
                string catalogHash = FileHash(RoaWorldMapPackedHeightCatalog.CatalogAssetPath), receiptHash = FileHash(ReceiptPath);
                // Ordinary source/receipt/payload/bundle gates still apply.
                // Legacy manifest proof is prepared from byte-identical stages
                // without publishing; current producer equality is deferred
                // until every output has been regenerated byte-identically.
                var bootstrap = new List<ManifestBootstrap>();
                ValidatePublishedCore(target, false, bootstrap);
                RoaWorldMapHeightCatalogAuthoring.ValidatePublished();
                var input = Input(); string inputHash = FileHash(RoaWorldMapHeightCatalog.CatalogAssetPath), producer = ProducerFingerprint();
                string catalogJson = File.ReadAllText(RoaWorldMapPackedHeightCatalog.CatalogAssetPath);
                var document = RoaWorldMapPackedHeightCatalog.Parse(catalogJson); string priorProducer = document.ProducerFingerprint;
                var receipt = JObject.Parse(File.ReadAllText(ReceiptPath)); var outputs = (JArray)receipt["outputs"];
                var originalOutputs = (JArray)outputs.DeepClone();
                var entries = document.Entries.ToDictionary(entry => entry.Context, StringComparer.Ordinal);
                var byBundle = outputs.Cast<JObject>().ToDictionary(output => (string)output["bundle"], StringComparer.Ordinal);
                var groups = input.Entries.Where(Included).GroupBy(Identity).OrderBy(group => group.Key, StringComparer.Ordinal).ToArray();
                Need(groups.Length == byBundle.Count, "Packed unique-source coverage changed; run a normal bake.");
                int equal = 0; long regeneratedBytes = 0;
                report["priorProducerFingerprint"] = priorProducer; report["currentProducerFingerprint"] = producer;
                report["priorCatalogSHA256"] = catalogHash; report["priorReceiptSHA256"] = receiptHash;
                report["sourceSceneSHA256"] = input.SourceSceneFingerprint; report["heightCatalogSHA256"] = inputHash;
                foreach (var group in groups)
                {
                    var original = group.First(); Mesh source = Source(original); TextAsset v4 = null;
                    RoaWorldMapPackedHeightIndexBaker.Result regenerated = null;
                    try
                    {
                        v4 = AssetDatabase.LoadAssetAtPath<TextAsset>("Assets/Resources/" + original.ResourceKey + ".bytes");
                        Need(v4 != null, "Verified V4 source missing during packed revalidation: " + original.Context);
                        bool compact = PackedPayloadVersion((string)byBundle[entries[original.Context].BundleFile]["asset"]) == 2;
                        regenerated = BuildPacked(source, v4, original.GeometryFingerprint, compact);
                        string hash = Hash(regenerated.Bytes); long length = regenerated.Bytes.LongLength;
                        foreach (var context in group)
                        {
                            Need(entries.TryGetValue(context.Context, out var entry) && byBundle.TryGetValue(entry.BundleFile, out var output)
                                && regenerated.GeometryFingerprint == entry.GeometryFingerprint && regenerated.PayloadFingerprint == entry.PayloadFingerprint
                                && length == entry.IndexBytes && length == (long)output["bytes"] && hash == (string)output["assetSHA256"]
                                && FileHash((string)output["asset"]) == hash,
                                "Current packed producer changes published bytes; run a normal bake: " + context.Context);
                        }
                        var published = byBundle[entries[original.Context].BundleFile];
                        ((JArray)report["regenerated"]).Add(new JObject { ["source"] = Identity(original), ["contexts"] = group.Count(),
                            ["bundle"] = (string)published["bundle"], ["bytes"] = length, ["sha256"] = hash,
                            ["payloadFingerprint"] = regenerated.PayloadFingerprint, ["equal"] = true });
                        equal++; regeneratedBytes = checked(regeneratedBytes + length);
                    }
                    finally
                    {
                        if (regenerated != null) regenerated.Bytes = null;
                        if (v4 != null) Resources.UnloadAsset(v4);
                        source = null; v4 = null; GC.Collect(); EditorUtility.UnloadUnusedAssetsImmediate();
                    }
                }
                // Recheck immutable inputs and published files after all source
                // work, before either small metadata file can be replaced.
                RoaWorldMapHeightCatalogAuthoring.ValidatePlayInputs();
                Need(FileHash(input.ScenePath) == input.SourceSceneFingerprint && FileHash(RoaWorldMapHeightCatalog.CatalogAssetPath) == inputHash
                    && ProducerFingerprint() == producer && FileHash(RoaWorldMapPackedHeightCatalog.CatalogAssetPath) == catalogHash
                    && FileHash(ReceiptPath) == receiptHash, "Packed revalidation inputs changed before publication.");
                foreach (JObject output in outputs)
                {
                    string asset = (string)output["asset"], bundle = Output(target) + "/" + (string)output["bundle"];
                    Need(new FileInfo(asset).Length == (long)output["bytes"] && FileHash(asset) == (string)output["assetSHA256"]
                        && new FileInfo(bundle).Length == (long)output["bundleBytes"] && FileHash(bundle) == (string)output["bundleSHA256"],
                        "Published output changed during revalidation; run a normal bake.");
                    if (output["manifestSHA256"] != null || output["manifestBytes"] != null)
                        PublishedManifest(bundle, entries.Values.First(entry => entry.BundleFile == (string)output["bundle"]), output);
                }
                foreach (var plan in bootstrap) RecheckBootstrap(plan);
                document.ProducerFingerprint = producer;
                string renewedJson = JsonUtility.ToJson(document, true) + "\n";
                var expectedMetadata = JObject.Parse(catalogJson); expectedMetadata["ProducerFingerprint"] = producer;
                Need(JToken.DeepEquals(expectedMetadata, JObject.Parse(renewedJson)), "Revalidation would change unrelated packed catalog metadata.");
                byte[] renewedBytes = Encoding.UTF8.GetBytes(renewedJson);
                receipt["producerFingerprint"] = producer; receipt["catalogSHA256"] = Hash(renewedBytes);
                foreach (var plan in bootstrap)
                {
                    var output = byBundle[plan.Bundle]; output["manifestSHA256"] = plan.Hash; output["manifestBytes"] = plan.Bytes.LongLength;
                }
                OnlyManifestMetadataAdded(originalOutputs, outputs);
                // No payload or bundle bytes are replaced. Missing legacy
                // sidecars are committed only after all immutable checks above.
                foreach (var plan in bootstrap) WriteChanged(plan.Destination, plan.Bytes, false);
                WriteChanged(RoaWorldMapPackedHeightCatalog.CatalogAssetPath, renewedBytes, true);
                WriteChanged(ReceiptPath, Encoding.UTF8.GetBytes(receipt.ToString() + "\n"), true);
                ValidatePublished(target);
                report["status"] = "PASS_REVALIDATED_EXISTING_OUTPUTS"; report["contexts"] = document.Entries.Length;
                report["regeneratedEqual"] = equal; report["regeneratedBytes"] = regeneratedBytes; report["sourceSceneUntouched"] = true;
                report["payloadAndBundleBytesUnchanged"] = true; report["existingOutputReceiptFieldsUnchanged"] = true;
                report["manifestSidecarsBootstrapped"] = bootstrap.Count; report["maximumBootstrapStageDirectories"] = MaximumBootstrapStages;
                report["maximumManifestBytes"] = MaximumManifestBytes;
                report["manifestBootstrap"] = new JArray(bootstrap.Select(plan => new JObject { ["bundle"] = plan.Bundle,
                    ["stageManifest"] = plan.StageManifest, ["publishedManifest"] = plan.Destination,
                    ["sha256"] = plan.Hash, ["bytes"] = plan.Bytes.LongLength, ["matchingBundleSHA256"] = plan.BundleHash }));
                report["catalogSHA256"] = FileHash(RoaWorldMapPackedHeightCatalog.CatalogAssetPath);
                report["publicationCommit"] = "Only missing verified manifest sidecars, their two new receipt fields and producer metadata are published after full equality; separate file replacement remains fail closed if interrupted.";
            }
            catch (Exception error) { report["status"] = "FAIL"; report["error"] = error.ToString(); throw; }
            finally
            {
                _running = false; report["finishedUtc"] = DateTime.UtcNow.ToString("o");
                Directory.CreateDirectory(Path.GetDirectoryName(RevalidationReportPath)); File.WriteAllText(RevalidationReportPath, report.ToString() + "\n");
            }
        }
        public static void ValidatePublished(BuildTarget target) => ValidatePublishedCore(target, true);
        static void ValidatePublishedCore(BuildTarget target, bool requireCurrentProducer, List<ManifestBootstrap> bootstrap = null)
        {
            RoaWorldMapHeightCatalogAuthoring.ValidatePlayInputs();
            var input = Input(); var document = RoaWorldMapPackedHeightCatalog.Parse(File.ReadAllText(RoaWorldMapPackedHeightCatalog.CatalogAssetPath));
            Need(document.Target == target.ToString() && document.SourceSceneFingerprint == input.SourceSceneFingerprint
                && document.HeightCatalogSHA256 == FileHash(RoaWorldMapHeightCatalog.CatalogAssetPath)
                && (!requireCurrentProducer || document.ProducerFingerprint == ProducerFingerprint()),
                "Packed map height publication is stale or belongs to a different build target.");
            var expected = input.Entries.Where(Included).ToDictionary(entry => entry.Context, StringComparer.Ordinal);
            Need(document.Entries.Length == expected.Count, "Packed picking coverage differs from all saved compact/cover/exterior sources.");
            foreach (var entry in document.Entries)
            {
                Need(expected.TryGetValue(entry.Context, out var original) && entry.GeometryFingerprint == original.GeometryFingerprint
                    && entry.VertexCount == original.VertexCount && entry.TriangleCount == original.IndexCount / 3
                    && entry.SubMeshCount == original.SubMeshes.Length / RoaWorldMapMeshHeightIndex.SubMeshWords, "Packed source binding changed: " + entry.Context);
                for (int i = 0; i < 6; i++) Need(BitConverter.SingleToInt32Bits(entry.Bounds[i]) == BitConverter.SingleToInt32Bits(original.Bounds[i]), "Packed binding bounds changed.");
            }
            var receipt = JObject.Parse(File.ReadAllText(ReceiptPath));
            Need((string)receipt["schema"] == "roa.packedMapHeightPublication.v1" && (string)receipt["catalogSHA256"] == FileHash(RoaWorldMapPackedHeightCatalog.CatalogAssetPath)
                && (string)receipt["heightCatalogSHA256"] == document.HeightCatalogSHA256 && (string)receipt["producerFingerprint"] == document.ProducerFingerprint
                && (string)receipt["target"] == document.Target, "Packed output receipt differs from the published catalog.");
            var outputs = (JArray)receipt["outputs"];
            Need(outputs != null && outputs.Count == document.Entries.Select(entry => entry.BundleFile).Distinct().Count(), "Packed output receipt coverage changed.");
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (JObject output in outputs)
            {
                string bundle = (string)output["bundle"];
                Need(seen.Add(bundle), "Duplicate packed bundle receipt.");
                var entry = document.Entries.FirstOrDefault(value => value.BundleFile == bundle); Need(entry != null, "Unexpected packed output receipt.");
                string asset = (string)output["asset"], bundled = Output(target) + "/" + bundle;
                Need(asset.StartsWith(AssetsRoot + "/", StringComparison.Ordinal) && asset.ToLowerInvariant() == entry.AssetName
                    && new FileInfo(asset).Length == entry.IndexBytes && (long)output["bytes"] == entry.IndexBytes && FileHash(asset) == (string)output["assetSHA256"], "Packed payload changed after publication.");
                var bytes = File.ReadAllBytes(asset); ValidatePackedPayload(bytes); bytes = null;
                var text = AssetDatabase.LoadAssetAtPath<TextAsset>(asset); Need(text != null, "Packed payload import missing.");
                try
                {
                    using var reader = RoaWorldMapPackedHeightIndex.Open(text, entry.GeometryFingerprint);
                    Need(reader.PayloadFingerprint == entry.PayloadFingerprint && reader.VertexCount == entry.VertexCount && reader.TriangleCount == entry.TriangleCount, "Packed payload metadata changed.");
                    SameBounds(reader.Bounds, entry.Bounds);
                }
                finally { Resources.UnloadAsset(text); }
                long bundleBytes = (long)output["bundleBytes"]; string bundleHash = (string)output["bundleSHA256"];
                Need(new FileInfo(bundled).Length == bundleBytes, "Published packed bundle length changed: " + bundle);
                Need(FileHash(bundled) == bundleHash, "Published packed bundle hash changed: " + bundle);
                if (bootstrap != null && output["manifestSHA256"] == null && output["manifestBytes"] == null)
                    bootstrap.Add(PrepareManifestBootstrap(target, bundled, entry, output));
                else PublishedManifest(bundled, entry, output);
                GC.Collect(); EditorUtility.UnloadUnusedAssetsImmediate();
            }
        }
        public void OnPreprocessBuild(BuildReport report)
        {
            // While staged but not activated, the existing map policy remains usable.
            // The activated scene budget also calls ValidatePublished explicitly,
            // and therefore rejects a missing publication rather than taking this branch.
            if (report == null || report.summary.platform != BuildTarget.WebGL || !File.Exists(RoaWorldMapPackedHeightCatalog.CatalogAssetPath)) return;
            try { ValidatePublished(report.summary.platform); }
            catch (Exception error) { throw new BuildFailedException("Packed map picking publication gate: " + error.Message); }
        }
    }
}
#endif
