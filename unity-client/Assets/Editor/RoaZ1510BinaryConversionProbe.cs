#if UNITY_EDITOR
// OUTPUT-ONLY CANDIDATE. Requires a reviewed owned controller and accepted A/rollback seals.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Profiling;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    public static class RoaZ1510BinaryConversionProbe
    {
        const string Env = "ROA_Z1510_BINARY_CONVERSION_REQUEST";
        const string Asset = "Assets/Art/Kromka/WorldSectorSurfaces/z_15_10.asset";
        const string Guid = "acf4fe1be6ebd234ba989ae2dacc9339";
        const string Source = "Assets/Editor/RoaZ1510BinaryConversionProbe.cs";
        const string SettingsFile = "ProjectSettings/EditorSettings.asset";
        const string OriginalSHA = "a2ada65e7a647d77cf6db6e9b898c5e609be1ab21179e40e1cd2db9ddbc6d6a2";
        const string MetaSHA = "d9846c8b9622afc55ca8792a0ef160173c69b03ecfe11522ba0229e76c9677c1";
        const string PlanSHA = "9c7730086a3041447e784c06333b819c9cbca599ad0b84f7d52a0aad42f0501c";
        const string OfflineModeProtocolSHA = "a0213fdc90a68878ba862b6b45d578d3cddbac4abc870699cdf7c99bfbf9e7e1";
        static readonly Dictionary<string, string> Names = new Dictionary<string, string>(StringComparer.Ordinal) {
            ["4300000"] = "z_15_10", ["-476885750253454599"] = "SectorArchitecture_BunkerWarmConcrete_12",
            ["-8113553239040445252"] = "SectorArchitecture_CivicCharcoalLetter_89_9", ["-7139881664477122664"] = "SectorArchitecture_CivicIvorySign_88_8",
            ["-416573645331146903"] = "SectorArchitecture_Fence_01_6", ["-3032332377470190826"] = "SectorArchitecture_PolygonApocalypse_01_A_5",
            ["-6146859261103630999"] = "SectorArchitecture_PolygonApocalypse_01_Glass_11", ["8601147580185538122"] = "SectorArchitecture_relayStation_MunicipalFacade_87_7",
            ["5639995187936872970"] = "SectorArchitecture_SectorBridge_5_10", ["-8754953453678835060"] = "WorldSectorGround_z_15_10_16_3",
            ["-9119252209117277934"] = "WorldSectorGround_z_15_10_32_1", ["-2297302237086662677"] = "WorldSectorRoads_z_15_10_2",
            ["2793694184320785093"] = "WorldSectorRoads_z_15_10_4"
        };
        [StructLayout(LayoutKind.Sequential)]
        struct Memory { public uint length, load; public ulong totalPhysical, availablePhysical, totalPagefile, availablePagefile, totalVirtual, availableVirtual, extended; }
        [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)] static extern bool GlobalMemoryStatusEx(ref Memory value);
        static string output, requestSHA; static JObject request, terminal; static ulong sceneHandle; static bool captured;
        static readonly Stopwatch Clock = new Stopwatch();
        static void Need(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
        static string Text(JObject j, string key) { Need(j[key]?.Type == JTokenType.String, "String: " + key); return (string)j[key]; }
        static long Integer(JObject j, string key) { Need(j[key]?.Type == JTokenType.Integer, "Integer: " + key); return (long)j[key]; }
        static bool True(JObject j, string key) => j[key]?.Type == JTokenType.Boolean && (bool)j[key];
        static bool False(JObject j, string key) => j[key]?.Type == JTokenType.Boolean && !(bool)j[key];
        static bool IsSHA(string text) => text != null && System.Text.RegularExpressions.Regex.IsMatch(text, "^[0-9a-f]{64}$");
        static bool IsDep(string text) => text != null && System.Text.RegularExpressions.Regex.IsMatch(text, "^[0-9a-f]{32}$");
        static string Hex(byte[] bytes) => BitConverter.ToString(bytes).Replace("-", "").ToLowerInvariant();
        static string HashBytes(byte[] bytes) { using (var h = SHA256.Create()) return Hex(h.ComputeHash(bytes)); }
        static string FilePath(string relative) => Path.Combine(Path.GetDirectoryName(Application.dataPath), relative);
        static void NoReparse(string path)
        {
            for (var p = new DirectoryInfo(Directory.Exists(path) ? path : Path.GetDirectoryName(path)); p != null; p = p.Parent)
                Need(p.Exists && (p.Attributes & FileAttributes.ReparsePoint) == 0, "Reparse/missing ancestor");
            if (File.Exists(path)) Need((File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0, "Reparse leaf");
        }
        static string AcceptanceFile(string path)
        {
            Need(Path.IsPathRooted(path), "Absolute evidence path required"); path = Path.GetFullPath(path);
            string root = Path.GetFullPath(FilePath("../output/acceptance")) + Path.DirectorySeparatorChar;
            Need(path.StartsWith(root, StringComparison.OrdinalIgnoreCase), "Evidence outside acceptance"); NoReparse(path); return path;
        }
        static string HashFile(string path, long exactBytes = -1)
        {
            NoReparse(path); var before = new FileInfo(path); Need(before.Exists && (exactBytes < 0 || before.Length == exactBytes), "File length");
            long length = before.Length, ticks = before.LastWriteTimeUtc.Ticks;
            string result; using (var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.SequentialScan))
            using (var h = SHA256.Create()) { Need(f.Length == length, "Opened length"); result = Hex(h.ComputeHash(f)); Need(f.Length == length, "Length changed"); }
            var after = new FileInfo(path); Need(after.Length == length && after.LastWriteTimeUtc.Ticks == ticks, "File changed while hashing"); return result;
        }
        static JObject ReadSmall(string path, string expected)
        {
            path = AcceptanceFile(path); Need(IsSHA(expected), "Evidence SHA");
            byte[] bytes; using (var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read)) {
                Need(f.Length > 0 && f.Length <= 524288, "Evidence bound"); bytes = new byte[(int)f.Length]; int n = 0;
                while (n < bytes.Length) { int got = f.Read(bytes, n, bytes.Length - n); Need(got > 0, "Short evidence"); n += got; }
            }
            Need(HashBytes(bytes) == expected, "Evidence SHA changed");
            return JObject.Parse(new UTF8Encoding(false, true).GetString(bytes), new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
        }
        static JObject PublicSettings() => new JObject { ["serializationMode"] = (int)EditorSettings.serializationMode };
        static string SettingsHash(JObject settings) => HashBytes(Encoding.UTF8.GetBytes(settings.ToString(Formatting.None)));
        static void Idle()
        {
            Need(Application.isBatchMode && !EditorApplication.isPlayingOrWillChangePlaymode && !BuildPipeline.isBuildingPlayer && !EditorApplication.isCompiling && !EditorApplication.isUpdating, "Idle batch Editor required");
            Need(SceneManager.sceneCount == 1, "Single scene required"); var s = SceneManager.GetSceneAt(0);
            Need(s.IsValid() && s.isLoaded && !s.isDirty && s.rootCount == 0 && s.path == "", "Clean empty unsaved scene required");
            if (captured) Need(s.handle.GetRawData() == sceneHandle, "Scene changed");
        }
        static void Write(string name, JObject value)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(value.ToString(Formatting.Indented) + "\n");
            using (var f = new FileStream(Path.Combine(output, name), FileMode.CreateNew, FileAccess.Write, FileShare.Read)) { f.Write(bytes, 0, bytes.Length); f.Flush(true); }
        }
        static Memory RawMemory()
        {
            var m = new Memory { length = (uint)Marshal.SizeOf<Memory>() }; Need(GlobalMemoryStatusEx(ref m), "Memory status unavailable"); return m;
        }
        static bool Safe(Memory m) => m.availablePhysical >= 262144UL * 1024 && m.availablePagefile >= 524288UL * 1024;
        static void Gate() { Need(Safe(RawMemory()), "Raw memory action floor"); Need(Clock.Elapsed.TotalSeconds <= 900, "Cooperative probe budget"); }
        static void Phase(string name)
        {
            var m = RawMemory(); bool safe = Safe(m); var active = PublicSettings();
            Need((int)EditorSettings.serializationMode == 1 && EditorSettings.serializationMode == SerializationMode.ForceBinary, "Active ForceBinary1 must remain unchanged");
            var row = new JObject { ["schema"] = "roa.z1510OfflineBinaryConversionPhase.v1", ["status"] = "RUNNING_NOT_ACCEPTED", ["requestSHA256"] = requestSHA,
                ["nonce"] = request["nonce"], ["phase"] = name, ["utc"] = DateTime.UtcNow.ToString("O"), ["elapsedSeconds"] = Clock.Elapsed.TotalSeconds,
                ["publicSettings"] = active, ["managedLiveBytes"] = GC.GetTotalMemory(false), ["unityAllocatedBytes"] = Profiler.GetTotalAllocatedMemoryLong(),
                ["unityReservedBytes"] = Profiler.GetTotalReservedMemoryLong(), ["availablePhysicalBytes"] = m.availablePhysical,
                ["availableCommitPagefileBytes"] = m.availablePagefile, ["safe"] = safe };
            Write(name + ".json", row); Need(safe, "Raw memory floor: " + name); Need(Clock.Elapsed.TotalSeconds <= 900, "Cooperative probe budget");
        }
        static void ProbeAndMeta()
        {
            Need(HashFile(FilePath(Source)) == Text(request, "probeSHA256") && HashFile(FilePath(Source + ".meta")) == Text(request, "probeMetaSHA256"), "Probe pair drift");
            Need(HashFile(FilePath(Asset + ".meta"), 188) == MetaSHA && AssetDatabase.AssetPathToGUID(Asset) == Guid, "Target meta/GUID drift");
        }
        static void Identity(JArray rows)
        {
            Need(rows != null && rows.Count == 13, "Exact13 identities"); var ids = new HashSet<string>(StringComparer.Ordinal); var entities = new HashSet<string>(StringComparer.Ordinal);
            foreach (JObject row in rows) {
                string id = Text(row, "localId"); Need(long.TryParse(id, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long parsed) && parsed.ToString(CultureInfo.InvariantCulture) == id && ids.Add(id), "Exact signed localID");
                Need(Names.TryGetValue(id, out string name) && Text(row, "guid") == Guid && Text(row, "type") == "UnityEngine.Mesh" && Text(row, "name") == name, "Historical identity differs");
                Need(entities.Add(Text(row, "entityId")), "Duplicate entity ID");
            }
        }
        static void AcceptedAAndRollback()
        {
            var accepted = ReadSmall(Text(request, "acceptedARecordPath"), Text(request, "acceptedARecordSHA256"));
            Need(Text(accepted, "schema") == "roa.z1510StageAAcceptanceRootRecord.v1" && Text(accepted, "status") == "ACCEPTED_CLOSED_ORIGINAL_FULL13_GEOMETRY_AND_SCOPED_CLOSURE", "Accepted A root record");
            foreach (string field in new[] { "execClosed", "projectMissing", "contextRestored", "scopedSourceExact", "full13GeometryQualified", "all13StaticAndLod1Qualified" }) Need(True(accepted, field), "A closure: " + field);
            Need(Integer(accepted, "exitCode") == 0 && Text(accepted, "planSHA256") == PlanSHA, "A closed exit/plan");
            ReadSmall(Text(accepted, "independentReviewPath"), Text(accepted, "independentReviewSHA256"));
            var a = ReadSmall(Text(accepted, "nativeTerminalPath"), Text(accepted, "nativeTerminalSHA256"));
            Need(Text(a, "schema") == "roa.oneAssetGeometryTerminal.v1" && Text(a, "status") == "OBSERVED_FULL13_READONLY_GEOMETRY_AND_RELEASE" && Text(a, "stage") == "original", "A native status");
            Need(Text(a, "planSHA256") == PlanSHA && Text(a, "assetPath") == Asset && Integer(a, "assetBytes") == 300620166 && Text(a, "assetSHA256") == OriginalSHA && Text(a, "assetSHA256After") == OriginalSHA && Text(a, "assetGuid") == Guid, "A target binding");
            Need(a["errors"] is JArray errors && errors.Count == 0 && Integer(a, "unloadedCount") == 13 && Integer(a, "afterReleaseNativeCount") == 0 && False(a, "afterReleaseMainAssetLoaded") && True(a, "dependencyStable"), "A release/errors");
            Need(Text(a, "dependencyHashBefore") == Text(request, "expectedDependencyHash") && Text(a, "dependencyHashAfter") == Text(request, "expectedDependencyHash"), "A dependency");
            var rows = a["objects"] as JArray; Identity(rows);
            foreach (JObject row in rows) {
                var fp = row["fingerprint"] as JObject; Need(fp != null && Text(fp, "formatVersion") == "roa.rawMeshFingerprint.v1" && IsSHA(Text(row, "fingerprintSHA256")), "A full fingerprint");
                Need(HashBytes(Encoding.UTF8.GetBytes(fp.ToString(Formatting.None))) == Text(row, "fingerprintSHA256"), "A fingerprint binding");
                foreach (string zero in new[] { "blendShapeCount", "bindposeCount", "bonesPerVertexLength", "allBoneWeightsLength" }) Need(Integer(fp, zero) == 0, "Unsupported A static field");
                Need(Integer(fp, "lodCount") == 1 && fp["lodSlopeBits"]?.Type == JTokenType.Integer && fp["lodBiasBits"]?.Type == JTokenType.Integer && fp["streams"] is JArray && fp["indices"] is JObject && fp["subMeshes"] is JArray, "A LOD/full payload fields");
                foreach (JObject sub in (JArray)fp["subMeshes"]) {
                    var lod = sub["lod0"] as JObject; Need(lod != null && Integer(lod, "indexStart") >= 0 && Integer(lod, "indexStart") <= uint.MaxValue && Integer(lod, "indexCount") >= 0 && Integer(lod, "indexCount") <= uint.MaxValue, "A explicit LOD0 ranges required");
                }
            }
            var seal = ReadSmall(Text(request, "originalRollbackSealPath"), Text(request, "originalRollbackSealSHA256"));
            Need(Text(seal, "schema") == "roa.z1510OriginalRollbackSeal.v1" && Text(seal, "status") == "SEALED_VERIFIED_ORIGINALS_BEFORE_B", "Original rollback seal");
            foreach (string field in new[] { "allOwnedProcessesClosed", "originalAssetBackupVerified", "originalMetaBackupVerified", "all29SettingsBackupsVerified", "contextBackupsVerified", "diskGuardPassed", "rootRollbackAfterEveryOutcome" }) Need(True(seal, field), "Rollback seal: " + field);
            Need(Text(seal, "assetPath") == Asset && Integer(seal, "assetBytes") == 300620166 && Text(seal, "assetSHA256") == OriginalSHA && Integer(seal, "assetMetaBytes") == 188 && Text(seal, "assetMetaSHA256") == MetaSHA && Text(seal, "assetGuid") == Guid, "Rollback original target");
            Need(Text(seal, "editorSettingsSHA256") == Text(request, "originalEditorSettingsSHA256") && Text(seal, "acceptedARecordSHA256") == Text(request, "acceptedARecordSHA256") && Text(seal, "planSHA256") == PlanSHA, "Rollback predecessor/settings");
            terminal["acceptedANativeTerminalSHA256"] = accepted["nativeTerminalSHA256"];
        }
        static int Inventory() { int count = 0; foreach (var o in Resources.FindObjectsOfTypeAll<Object>()) if (o != null && AssetDatabase.GetAssetPath(o) == Asset) count++; return count; }
        static Object[] LoadIdentities()
        {
            Gate(); terminal["assetLoadCalls"] = 1; var held = AssetDatabase.LoadAllAssetsAtPath(Asset); Need(held != null && held.Length == 13, "Exact13 returned objects"); var rows = new JArray();
            foreach (var o in held) {
                Need(o is Mesh && AssetDatabase.GetAssetPath(o) == Asset, "Returned Mesh/path");
                Need(AssetDatabase.TryGetGUIDAndLocalFileIdentifier(o, out string guid, out long local), "Returned Mesh identity");
                rows.Add(new JObject { ["guid"] = guid, ["localId"] = local.ToString(CultureInfo.InvariantCulture), ["name"] = o.name, ["type"] = o.GetType().FullName, ["entityId"] = o.GetEntityId().ToString() });
            }
            Identity(rows); terminal["objectsBefore"] = rows; return held;
        }
        public static void Run()
        {
            bool returned = false; Object[] held = null; Clock.Restart();
            try {
                string requestPath = Environment.GetEnvironmentVariable(Env); requestSHA = Environment.GetEnvironmentVariable(Env + "_SHA256"); request = ReadSmall(requestPath, requestSHA);
                string[] keys = { "schema", "nonce", "outputDirectory", "assetPath", "assetBytes", "assetSHA256", "assetMetaBytes", "assetMetaSHA256", "assetGuid", "probeSHA256", "probeMetaSHA256", "planSHA256", "expectedDependencyHash", "editorSettingsSHA256", "publicSettingsSnapshotSHA256", "acceptedARecordPath", "acceptedARecordSHA256", "originalRollbackSealPath", "originalRollbackSealSHA256", "minimumPhysicalKiB", "minimumCommitPagefileKiB", "originalEditorSettingsSHA256", "offlineModeProtocolSHA256" };
                Need(request.Properties().Count() == keys.Length && keys.All(k => request.Property(k) != null), "Exact request keys");
                Need(Text(request, "schema") == "roa.z1510OfflineBinaryConversionRequest.v1" && Text(request, "planSHA256") == PlanSHA && Text(request, "offlineModeProtocolSHA256") == OfflineModeProtocolSHA && System.Text.RegularExpressions.Regex.IsMatch(Text(request, "nonce"), "^[0-9a-f]{32}$"), "Request schema/geometry plan/offline protocol/nonce");
                Need(Path.GetFullPath(Application.dataPath).Equals(Path.GetFullPath("D:/FOnline/unity-client/Assets"), StringComparison.OrdinalIgnoreCase), "Exact project required");
                Need(Text(request, "assetPath") == Asset && Integer(request, "assetBytes") == 300620166 && Text(request, "assetSHA256") == OriginalSHA && Integer(request, "assetMetaBytes") == 188 && Text(request, "assetMetaSHA256") == MetaSHA && Text(request, "assetGuid") == Guid, "Fixed target");
                foreach (string key in new[] { "probeSHA256", "probeMetaSHA256", "editorSettingsSHA256", "publicSettingsSnapshotSHA256", "originalEditorSettingsSHA256" }) Need(IsSHA(Text(request, key)), "Request SHA: " + key);
                Need(Text(request, "originalEditorSettingsSHA256") != Text(request, "editorSettingsSHA256"), "Original2 and active1 byte hashes must differ");
                Need(IsDep(Text(request, "expectedDependencyHash")) && Integer(request, "minimumPhysicalKiB") == 262144 && Integer(request, "minimumCommitPagefileKiB") == 524288, "Fixed dependency/floors");
                output = AcceptanceFile(Text(request, "outputDirectory")); Need(Directory.Exists(output) && Directory.GetFileSystemEntries(output).Length == 0, "Existing fresh empty output required");
                Need(!Path.GetFullPath(requestPath).StartsWith(output.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase), "Request inside output");
                terminal = new JObject { ["schema"] = "roa.z1510OfflineBinaryConversionTerminal.v1", ["status"] = "FAIL", ["requestSHA256"] = requestSHA, ["nonce"] = request["nonce"], ["planSHA256"] = PlanSHA,
                    ["offlineModeProtocolSHA256"] = OfflineModeProtocolSHA, ["originalEditorSettingsSHA256"] = request["originalEditorSettingsSHA256"], ["activeEditorSettingsSHA256"] = request["editorSettingsSHA256"],
                    ["assetPath"] = Asset, ["assetGuid"] = Guid, ["probeSHA256"] = request["probeSHA256"], ["probeMetaSHA256"] = request["probeMetaSHA256"], ["acceptedARecordSHA256"] = request["acceptedARecordSHA256"], ["originalRollbackSealSHA256"] = request["originalRollbackSealSHA256"],
                    ["assetLoadCalls"] = 0, ["singletonReserializeCalls"] = 0, ["serializationModeSetterCalls"] = 0, ["originalModeRestored"] = false, ["hostModeRestorationRequired"] = true,
                    ["binaryFormatVerified"] = false, ["rootRollbackRequiredAfterEveryOutcome"] = true, ["originalAssetRestoredByProbe"] = false,
                    ["nativeFinallyCoversForcedKill"] = false, ["persistedGeometryProvedByB"] = false, ["productFormatAdoption"] = false, ["errors"] = new JArray() };
                Idle(); sceneHandle = SceneManager.GetSceneAt(0).handle.GetRawData(); captured = true; ProbeAndMeta(); AcceptedAAndRollback();
                var settings = PublicSettings(); Need(EditorSettings.serializationMode == SerializationMode.ForceBinary && (int)SerializationMode.ForceText == 2 && (int)SerializationMode.ForceBinary == 1, "Active ForceBinary1/typed enum values");
                Need(SettingsHash(settings) == Text(request, "publicSettingsSnapshotSHA256") && HashFile(FilePath(SettingsFile)) == Text(request, "editorSettingsSHA256"), "Active1 settings snapshot"); terminal["publicSettingsBefore"] = settings; terminal["publicSettingsBeforeSHA256"] = SettingsHash(settings);
                Phase("00-before-original-hash"); terminal["assetSHA256Before"] = HashFile(FilePath(Asset), 300620166); Need((string)terminal["assetSHA256Before"] == OriginalSHA, "Original asset SHA");
                terminal["initialNativeCount"] = Inventory(); Need((int)terminal["initialNativeCount"] == 0 && !AssetDatabase.IsMainAssetAtPathLoaded(Asset), "Cold native target required");
                string dep = AssetDatabase.GetAssetDependencyHash(Asset).ToString(); Need(dep == Text(request, "expectedDependencyHash") && Inventory() == 0 && !AssetDatabase.IsMainAssetAtPathLoaded(Asset), "Cold/dependency binding"); terminal["dependencyHashBefore"] = dep;
                Phase("01-load-before"); held = LoadIdentities(); Idle(); ProbeAndMeta(); Phase("02-identities-qualified");
                terminal["activeSerializationMode"] = 1; Phase("03-reserialize-before"); terminal["singletonReserializeCalls"] = 1;
                Gate(); AssetDatabase.ForceReserializeAssets(new[] { Asset }, ForceReserializeAssetsOptions.ReserializeAssets); returned = true; terminal["reserializeReturned"] = true; Phase("04-reserialize-returned");
            }
            catch (Exception e) { if (terminal == null) throw; ((JArray)terminal["errors"]).Add(e.GetType().Name + ": " + e.Message); }
            finally {
                if (terminal != null) {
                    // Native never changes/restores the global mode or raw settings. Closed-process host inverse is mandatory on every outcome.
                    try {
                        Idle(); ProbeAndMeta(); var afterSettings = PublicSettings(); terminal["publicSettingsAfter"] = afterSettings; terminal["publicSettingsAfterSHA256"] = SettingsHash(afterSettings);
                        Need(EditorSettings.serializationMode == SerializationMode.ForceBinary && SettingsHash(afterSettings) == Text(request, "publicSettingsSnapshotSHA256") && HashFile(FilePath(SettingsFile)) == Text(request, "editorSettingsSHA256"), "Active1 settings must remain byte-exact");
                        terminal["activeModePreserved"] = true; terminal["activeSettingsBytesExact"] = true; Phase("05-active-mode-preserved");
                        if (returned) {
                            long bytes = new FileInfo(FilePath(Asset)).Length; Need(bytes > 0 && bytes <= 601240332, "Candidate size bound");
                            string sha = HashFile(FilePath(Asset), bytes); Need(sha != OriginalSHA, "No persisted source change");
                            string dep = AssetDatabase.GetAssetDependencyHash(Asset).ToString(); Need(IsDep(dep), "Candidate dependency");
                            terminal["candidate"] = new JObject { ["path"] = Asset, ["bytes"] = bytes, ["sha256"] = sha, ["metaBytes"] = 188, ["metaSHA256"] = MetaSHA, ["guid"] = Guid, ["dependencyHash"] = dep };
                            Phase("06-candidate-observed");
                        }
                    } catch (Exception e) { ((JArray)terminal["errors"]).Add("After evidence: " + e.Message); }
                    if (held != null) { Array.Clear(held, 0, held.Length); held = null; } // No unload/GC claim; fresh C process is mandatory.
                    if (returned && True(terminal, "activeModePreserved") && True(terminal, "activeSettingsBytesExact") && terminal["candidate"] is JObject && ((JArray)terminal["errors"]).Count == 0)
                        terminal["status"] = "OBSERVED_SINGLETON_RESERIALIZATION_ACTIVE_MODE_REQUIRES_HOST_RESTORE_AND_C";
                    terminal["utc"] = DateTime.UtcNow.ToString("O"); terminal["elapsedSeconds"] = Clock.Elapsed.TotalSeconds; Write("terminal.json", terminal);
                }
            }
            if (terminal == null || (string)terminal["status"] != "OBSERVED_SINGLETON_RESERIALIZATION_ACTIVE_MODE_REQUIRES_HOST_RESTORE_AND_C") throw new InvalidOperationException("B2 conversion failed; preserve after evidence; closed-process host original-mode/source restoration required");
        }
    }
}
#endif
