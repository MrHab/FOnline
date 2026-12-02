#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Unity.Collections;
using UnityEditor;
using UnityEngine;
using UnityEngine.Profiling;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    // Synchronous A/C observation only. No conversion, save, writable mesh data or settings mutation.
    public static class RoaOneAssetGeometryFingerprintProbe
    {
        const string Asset = "Assets/Art/Kromka/WorldSectorSurfaces/z_15_10.asset";
        const string Guid = "acf4fe1be6ebd234ba989ae2dacc9339";
        const string OriginalSHA = "a2ada65e7a647d77cf6db6e9b898c5e609be1ab21179e40e1cd2db9ddbc6d6a2";
        const string MetaSHA = "d9846c8b9622afc55ca8792a0ef160173c69b03ecfe11522ba0229e76c9677c1";
        const string IdentitySHA = "6d69b80d46555369227398b3a67f8be7fbe6d732bad55abde982955764e680d1";
        const string PlanSHA = "9c7730086a3041447e784c06333b819c9cbca599ad0b84f7d52a0aad42f0501c";
        const string Source = "Assets/Editor/RoaOneAssetGeometryFingerprintProbe.cs";
        const string Env = "ROA_ONE_ASSET_GEOMETRY_REQUEST";
        const int ScratchBytes = 65536;
        static readonly Stopwatch Clock = new Stopwatch();
        [StructLayout(LayoutKind.Sequential)]
        struct Memory { public uint length, load; public ulong totalPhysical, availablePhysical, totalPagefile, availablePagefile, totalVirtual, availableVirtual, extended; }
        [StructLayout(LayoutKind.Explicit)]
        struct FloatBits { [FieldOffset(0)] public float value; [FieldOffset(0)] public int bits; }
        [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool GlobalMemoryStatusEx(ref Memory value);
        static void Need(bool ok, string message) { if (!ok) throw new InvalidOperationException(message); }
        static int Bits(float value) => new FloatBits { value = value }.bits;
        static string Hex(byte[] hash) => BitConverter.ToString(hash).Replace("-", "").ToLowerInvariant();
        static bool IsSHA(string value) => value != null && System.Text.RegularExpressions.Regex.IsMatch(value, "^[0-9a-f]{64}$");
        static bool IsDep(string value) => value != null && System.Text.RegularExpressions.Regex.IsMatch(value, "^[0-9a-f]{32}$");
        static string HashFile(string path) { using (var h = SHA256.Create()) using (var s = File.OpenRead(path)) return Hex(h.ComputeHash(s)); }
        static string HashJson(JObject value) { using (var h = SHA256.Create()) return Hex(h.ComputeHash(Encoding.UTF8.GetBytes(value.ToString(Formatting.None)))); }
        static string Text(JObject value, string key) { Need(value[key]?.Type == JTokenType.String, "String: " + key); return (string)value[key]; }
        static long Integer(JObject value, string key) { Need(value[key]?.Type == JTokenType.Integer, "Integer: " + key); return (long)value[key]; }
        static string ProjectFile(string path) => Path.Combine(Path.GetDirectoryName(Application.dataPath), path);
        static void NoReparse(string path)
        {
            for (var p = new DirectoryInfo(Path.GetFullPath(path)); p != null; p = p.Parent)
                Need((p.Attributes & FileAttributes.ReparsePoint) == 0, "Reparse path");
        }
        static JObject ReadSmall(string path, string sha)
        {
            Need(Path.IsPathRooted(path) && File.Exists(path) && new FileInfo(path).Length <= 1048576 && IsSHA(sha), "Witness path/size/hash");
            NoReparse(Path.GetDirectoryName(path)); Need((File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0, "Witness reparse");
            Need(HashFile(path) == sha, "Witness SHA");
            return JObject.Parse(File.ReadAllText(path), new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
        }
        static void Write(string dir, string name, JObject value)
        {
            byte[] bytes = new UTF8Encoding(false).GetBytes(value.ToString(Formatting.Indented) + "\n");
            Need(bytes.Length <= 1048576, "Report too large");
            using (var s = new FileStream(Path.Combine(dir, name), FileMode.CreateNew, FileAccess.Write, FileShare.Read)) { s.Write(bytes, 0, bytes.Length); s.Flush(true); }
        }
        static JObject OS()
        {
            var m = new Memory { length = (uint)Marshal.SizeOf<Memory>() };
            Need(GlobalMemoryStatusEx(ref m), "GlobalMemoryStatusEx");
            return new JObject { ["availablePhysicalBytes"] = m.availablePhysical, ["availableCommitPagefileBytes"] = m.availablePagefile };
        }
        static bool Safe(JObject os) => (ulong)os["availablePhysicalBytes"] >= 262144UL * 1024 && (ulong)os["availableCommitPagefileBytes"] >= 524288UL * 1024;
        static void Gate() { Need(Clock.Elapsed.TotalSeconds <= 120, "Probe supervised window exceeded"); Need(Safe(OS()), "Raw memory floor"); }
        static void Phase(string dir, string name, JObject t)
        {
            var os = OS(); bool safe = Safe(os);
            Write(dir, name + ".json", new JObject {
                ["schema"] = "roa.oneAssetGeometryPhase.v1", ["status"] = "RUNNING_NOT_ACCEPTED",
                ["requestSHA256"] = t["requestSHA256"], ["nonce"] = t["nonce"], ["stage"] = t["stage"],
                ["utc"] = DateTime.UtcNow.ToString("O"), ["phase"] = name,
                ["managedLiveBytes"] = GC.GetTotalMemory(false), ["unityAllocatedBytes"] = Profiler.GetTotalAllocatedMemoryLong(),
                ["unityReservedBytes"] = Profiler.GetTotalReservedMemoryLong(), ["unityUnusedReservedBytes"] = Profiler.GetTotalUnusedReservedMemoryLong(),
                ["os"] = os, ["safe"] = safe
            });
            UnityEngine.Debug.Log("[ROA ONE ASSET GEOMETRY] " + name + " " + DateTime.UtcNow.ToString("O"));
            Need(safe, "Raw memory floor: " + name);
        }
        static void Idle()
        {
            Need(Application.isBatchMode && !EditorApplication.isPlayingOrWillChangePlaymode && !BuildPipeline.isBuildingPlayer && !EditorApplication.isCompiling && !EditorApplication.isUpdating, "Idle batch Edit required");
            Need(SceneManager.sceneCount == 1, "One scene required");
            var s = SceneManager.GetSceneAt(0);
            Need(s.IsValid() && s.isLoaded && !s.isDirty && s.rootCount == 0 && s.path == "", "Empty clean unsaved scene required");
        }
        [MethodImpl(MethodImplOptions.NoInlining)]
        static int Inventory(JArray rows = null)
        {
            var ids = new HashSet<string>(); if (rows != null) foreach (var r in rows) ids.Add((string)r["entityId"]);
            int count = 0;
            foreach (var o in Resources.FindObjectsOfTypeAll<Object>())
                if (o != null && (AssetDatabase.GetAssetPath(o) == Asset || ids.Contains(o.GetEntityId().ToString()))) count++;
            return count;
        }
        static JArray BoundsBits(Bounds b) => new JArray(Bits(b.center.x), Bits(b.center.y), Bits(b.center.z), Bits(b.extents.x), Bits(b.extents.y), Bits(b.extents.z));
        static string HashView(NativeArray<byte> view, byte[] scratch)
        {
            using (var sha = SHA256.Create())
            {
                for (int offset = 0; offset < view.Length;)
                {
                    if (offset % (8 * 1024 * 1024) == 0) Gate();
                    int count = Math.Min(scratch.Length, view.Length - offset);
                    NativeArray<byte>.Copy(view, offset, scratch, 0, count);
                    sha.TransformBlock(scratch, 0, count, scratch, 0); offset += count;
                }
                sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0); return Hex(sha.Hash);
            }
        }
        static JObject Fingerprint(Mesh mesh, byte[] scratch)
        {
            Gate();
            int bones = mesh.GetBonesPerVertex().Length, weights = mesh.GetAllBoneWeights().Length;
            Need(mesh.blendShapeCount == 0 && mesh.bindposeCount == 0 && bones == 0 && weights == 0 && mesh.lodCount == 1, "Unsupported static/LOD qualification");
            var curve = mesh.lodSelectionCurve;
            var attributes = new JArray();
            foreach (var a in mesh.GetVertexAttributes()) attributes.Add(new JObject {
                ["attribute"] = (int)a.attribute, ["format"] = (int)a.format, ["dimension"] = a.dimension, ["stream"] = a.stream, ["offset"] = mesh.GetVertexAttributeOffset(a.attribute)
            });
            var subs = new JArray();
            for (int i = 0; i < mesh.subMeshCount; i++)
            {
                var s = mesh.GetSubMesh(i); var lod0 = mesh.GetLod(i, 0); subs.Add(new JObject {
                    ["indexStart"] = s.indexStart, ["indexCount"] = s.indexCount, ["topology"] = (int)s.topology,
                    ["baseVertex"] = s.baseVertex, ["firstVertex"] = s.firstVertex, ["vertexCount"] = s.vertexCount, ["boundsBits"] = BoundsBits(s.bounds),
                    ["lod0"] = new JObject { ["indexStart"] = lod0.indexStart, ["indexCount"] = lod0.indexCount }
                });
            }
            var streams = new JArray(); JObject indices;
            using (var lease = MeshUtility.AcquireReadOnlyMeshData(mesh))
            {
                var data = lease[0];
                Need(data.vertexCount == mesh.vertexCount && data.subMeshCount == mesh.subMeshCount && data.indexFormat == mesh.indexFormat, "Borrowed metadata mismatch");
                long total = 0;
                for (int i = 0; i < mesh.vertexBufferCount; i++)
                {
                    var bytes = data.GetVertexData<byte>(i); total = checked(total + bytes.Length);
                    Need(total <= 1073741824L, "Raw footprint cap");
                    streams.Add(new JObject { ["stream"] = i, ["stride"] = mesh.GetVertexBufferStride(i), ["byteLength"] = bytes.Length, ["sha256"] = HashView(bytes, scratch) });
                }
                var index = data.GetIndexData<byte>(); total = checked(total + index.Length); Need(total <= 1073741824L, "Raw footprint cap");
                indices = new JObject { ["byteLength"] = index.Length, ["sha256"] = HashView(index, scratch) };
            }
            return new JObject {
                ["formatVersion"] = "roa.rawMeshFingerprint.v1", ["name"] = mesh.name, ["vertexCount"] = mesh.vertexCount,
                ["subMeshCount"] = mesh.subMeshCount, ["indexFormat"] = (int)mesh.indexFormat, ["isReadable"] = mesh.isReadable,
                ["vertexBufferTarget"] = (int)mesh.vertexBufferTarget, ["indexBufferTarget"] = (int)mesh.indexBufferTarget,
                ["blendShapeCount"] = mesh.blendShapeCount, ["bindposeCount"] = mesh.bindposeCount,
                ["bonesPerVertexLength"] = bones, ["allBoneWeightsLength"] = weights,
                ["lodCount"] = mesh.lodCount, ["lodSlopeBits"] = Bits(curve.lodSlope), ["lodBiasBits"] = Bits(curve.lodBias),
                ["boundsBits"] = BoundsBits(mesh.bounds), ["attributes"] = attributes, ["streams"] = streams, ["indices"] = indices, ["subMeshes"] = subs
            };
        }
        static void Bind(JObject r)
        {
            Need(new FileInfo(ProjectFile(Asset)).Length == Integer(r, "assetBytes") && new FileInfo(ProjectFile(Asset + ".meta")).Length == 188, "Asset metadata lengths");
            Need(HashFile(ProjectFile(Asset + ".meta")) == MetaSHA && AssetDatabase.AssetPathToGUID(Asset) == Guid, "Meta/GUID");
            Need(HashFile(ProjectFile(Source)) == Text(r, "probeSHA256") && HashFile(ProjectFile(Source + ".meta")) == Text(r, "probeMetaSHA256"), "Probe pair pins");
        }
        static JObject Historical(JObject r)
        {
            Need(Text(r, "identityWitnessSHA256") == IdentitySHA, "Historical witness pin");
            var h = ReadSmall(Text(r, "identityWitnessPath"), IdentitySHA);
            Need((string)h["schema"] == "roa.oneAssetNativeMemoryTerminal.v1" && (string)h["status"] == "OBSERVED_ONE_ASSET_NATIVE_LOAD_AND_RELEASE", "Historical witness status");
            Need(h["objects"] is JArray rows && rows.Count == 13, "Historical rows"); return h;
        }
        static void CompareIdentity(JArray actual, JArray expected)
        {
            Need(actual.Count == 13 && expected.Count == 13, "Thirteen meshes required");
            var ids = new HashSet<string>(); var entities = new HashSet<string>();
            foreach (var row in actual)
            {
                string id = (string)row["localId"]; Need(long.TryParse(id, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out _) && ids.Add(id) && entities.Add((string)row["entityId"]), "Unique identities");
                var old = expected.Single(x => (string)x["localId"] == id);
                Need((string)row["guid"] == Guid && (string)row["type"] == "UnityEngine.Mesh" && (string)old["guid"] == Guid && (string)old["type"] == "UnityEngine.Mesh" && (string)row["name"] == (string)old["name"], "Historical identity mismatch");
            }
            Need(ids.Contains("4300000"), "Main localID");
        }
        [MethodImpl(MethodImplOptions.NoInlining)]
        static void LoadHashRelease(string dir, JObject t, JObject historical, JObject baseline)
        {
            Object[] held = null;
            try
            {
                Phase(dir, "01-load-before", t); Gate(); t["assetLoadCalls"] = 1;
                held = AssetDatabase.LoadAllAssetsAtPath(Asset);
                Phase(dir, "02-load-returned", t); // BEFORE identity/Profiler rows, scratch or MeshData acquisition.
                Need(held != null && held.Length == 13 && held.All(o => o is Mesh && AssetDatabase.GetAssetPath(o) == Asset), "Exact thirteen Mesh load");
                var pairs = new List<Tuple<long, Mesh, JObject>>(); var rows = new JArray(); long known = 0; int unknown = 0;
                foreach (Mesh m in held)
                {
                    Need(AssetDatabase.TryGetGUIDAndLocalFileIdentifier(m, out string guid, out long id) && guid == Guid, "Mesh identity");
                    long bytes = Profiler.GetRuntimeMemorySizeLong(m); Need(bytes >= 0, "Native size"); if (bytes > 0) known = checked(known + bytes); else unknown++;
                    var row = new JObject { ["entityId"] = m.GetEntityId().ToString(), ["localId"] = id.ToString(CultureInfo.InvariantCulture), ["guid"] = guid,
                        ["name"] = m.name, ["type"] = m.GetType().FullName, ["nativeMemoryBytes"] = bytes, ["nativeMemorySizeAvailable"] = bytes > 0 };
                    pairs.Add(Tuple.Create(id, m, row));
                }
                foreach (var p in pairs.OrderBy(x => x.Item1)) rows.Add(p.Item3);
                t["objects"] = rows; t["knownNativeMemoryBytes"] = known; t["unknownNativeMemoryCount"] = unknown;
                CompareIdentity(rows, (JArray)historical["objects"]); Need(known > 0, "No native-size observation");
                Phase(dir, "03-fingerprint-before", t);
                var scratch = new byte[ScratchBytes];
                foreach (var p in pairs.OrderBy(x => x.Item1)) { var fp = Fingerprint(p.Item2, scratch); p.Item3["fingerprint"] = fp; p.Item3["fingerprintSHA256"] = HashJson(fp); }
                Need(rows.Count(x => (int)x["fingerprint"]["vertexCount"] > 0) == 12, "Twelve nonempty Mesh required");
                if (baseline != null)
                {
                    CompareIdentity(rows, (JArray)baseline["objects"]);
                    foreach (var row in rows)
                    {
                        var old = ((JArray)baseline["objects"]).Single(x => (string)x["localId"] == (string)row["localId"]);
                        Need(JToken.DeepEquals(old["fingerprint"], row["fingerprint"]) && (string)old["fingerprintSHA256"] == (string)row["fingerprintSHA256"], "Persisted fingerprint differs");
                    }
                }
                t["baselineComparisonPassed"] = baseline != null; Phase(dir, "04-fingerprint-after", t);
            }
            finally
            {
                // Failed raw floor is preserved. Always attempt task-owned release, never rescue acceptance.
                if (held != null)
                {
                    try
                    {
                        Cleanup(t, "release phase", () => Phase(dir, "05-release-before", t));
                        foreach (var o in held) if (o is Mesh && AssetDatabase.GetAssetPath(o) == Asset)
                            Cleanup(t, "UnloadAsset", () => { Gate(); Resources.UnloadAsset(o); t["unloadedCount"] = (int)t["unloadedCount"] + 1; });
                    }
                    finally { Array.Clear(held, 0, held.Length); held = null; }
                }
            }
        }
        static void Cleanup(JObject t, string label, Action action) { try { action(); } catch (Exception e) { ((JArray)t["errors"]).Add(label + ": " + e.Message); } }
        public static void Run()
        {
            Need(!Clock.IsRunning, "Single invocation"); Clock.Start();
            string dir = null; JObject t = null, r = null; bool entered = false;
            try
            {
                Need(Path.GetFullPath(Application.dataPath).Equals(@"D:\FOnline\unity-client\Assets", StringComparison.OrdinalIgnoreCase), "Project path");
                string requestPath = Environment.GetEnvironmentVariable(Env), requestSHA = Environment.GetEnvironmentVariable(Env + "_SHA256");
                r = ReadSmall(requestPath, requestSHA);
                string[] keys = { "schema", "nonce", "stage", "outputDirectory", "assetPath", "assetBytes", "assetSHA256", "assetMetaBytes", "assetMetaSHA256", "assetGuid", "probeSHA256", "probeMetaSHA256", "expectedDependencyHash", "baselineWitnessPath", "baselineWitnessSHA256", "minimumPhysicalKiB", "minimumCommitPagefileKiB", "planSHA256", "identityWitnessPath", "identityWitnessSHA256" };
                Need(r.Properties().Select(p => p.Name).OrderBy(x => x).SequenceEqual(keys.OrderBy(x => x)), "Exact request keys");
                Need(Text(r, "schema") == "roa.oneAssetGeometryRequest.v1" && Text(r, "planSHA256") == PlanSHA, "Request schema/plan");
                string stage = Text(r, "stage"), nonce = Text(r, "nonce");
                Need((stage == "original" || stage == "binary") && System.Text.RegularExpressions.Regex.IsMatch(nonce, "^[0-9a-f]{32}$"), "Stage/nonce");
                Need(Text(r, "assetPath") == Asset && Text(r, "assetGuid") == Guid && Text(r, "assetMetaSHA256") == MetaSHA && Integer(r, "assetMetaBytes") == 188, "Target pins");
                Need(IsSHA(Text(r, "assetSHA256")) && IsSHA(Text(r, "probeSHA256")) && IsSHA(Text(r, "probeMetaSHA256")), "SHA fields");
                Need(Integer(r, "minimumPhysicalKiB") == 262144 && Integer(r, "minimumCommitPagefileKiB") == 524288 && Integer(r, "assetBytes") > 0 && Integer(r, "assetBytes") <= 601240332, "Fixed guard/size cap");
                JObject baseline = null;
                if (stage == "original") Need(Integer(r, "assetBytes") == 300620166 && Text(r, "assetSHA256") == OriginalSHA && r["baselineWitnessPath"].Type == JTokenType.Null && r["baselineWitnessSHA256"].Type == JTokenType.Null, "Original input");
                else
                {
                    Need(Text(r, "assetSHA256") != OriginalSHA && IsDep(Text(r, "expectedDependencyHash")), "Binary input");
                    baseline = ReadSmall(Text(r, "baselineWitnessPath"), Text(r, "baselineWitnessSHA256"));
                    Need((string)baseline["schema"] == "roa.oneAssetGeometryTerminal.v1" && (string)baseline["status"] == "OBSERVED_FULL13_READONLY_GEOMETRY_AND_RELEASE" && (string)baseline["stage"] == "original" && (string)baseline["assetSHA256"] == OriginalSHA && (string)baseline["planSHA256"] == PlanSHA, "Accepted original witness required");
                }
                var historical = Historical(r);
                string candidate = Path.GetFullPath(Text(r, "outputDirectory"));
                Need(Path.IsPathRooted(Text(r, "outputDirectory")) && candidate.StartsWith(@"D:\FOnline\output\acceptance\", StringComparison.OrdinalIgnoreCase) && Directory.Exists(candidate) && !Directory.EnumerateFileSystemEntries(candidate).Any(), "Fresh output directory");
                NoReparse(candidate); Need(!Path.GetFullPath(requestPath).StartsWith(candidate.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase), "Request inside output");
                dir = candidate;
                t = new JObject { ["schema"] = "roa.oneAssetGeometryTerminal.v1", ["status"] = "FAIL", ["stage"] = stage, ["requestSHA256"] = requestSHA, ["nonce"] = nonce,
                    ["assetPath"] = Asset, ["assetBytes"] = r["assetBytes"], ["assetSHA256"] = r["assetSHA256"], ["assetGuid"] = Guid, ["planSHA256"] = PlanSHA,
                    ["assetLoadCalls"] = 0, ["unloadedCount"] = 0, ["baselineComparisonPassed"] = false, ["errors"] = new JArray() };
                Idle(); Bind(r); t["initialNativeCount"] = Inventory(); t["initialMainAssetLoaded"] = AssetDatabase.IsMainAssetAtPathLoaded(Asset);
                Need((int)t["initialNativeCount"] == 0 && !(bool)t["initialMainAssetLoaded"], "Cold native target required");
                string dep = AssetDatabase.GetAssetDependencyHash(Asset).ToString(); Need(IsDep(dep), "Native dependency hash"); t["dependencyHashBefore"] = dep;
                Need(r["expectedDependencyHash"].Type == JTokenType.Null || Text(r, "expectedDependencyHash") == dep, "Expected dependency");
                Phase(dir, "00-empty-baseline", t); entered = true; LoadHashRelease(dir, t, historical, baseline);
            }
            catch (Exception e) { if (t == null) throw; ((JArray)t["errors"]).Add(e.GetType().Name + ": " + e.Message); }
            finally
            {
                if (t != null)
                {
                    if (entered)
                    {
                        Cleanup(t, "reclaim phase", () => Phase(dir, "06-reclaim-before", t));
                        Cleanup(t, "reclaim", () => { Gate(); GC.Collect(); Gate(); GC.WaitForPendingFinalizers(); Gate(); EditorUtility.UnloadUnusedAssetsImmediate(true); Gate(); GC.Collect(); });
                        Cleanup(t, "closure", () => {
                            Idle(); t["afterReleaseNativeCount"] = Inventory(t["objects"] as JArray); t["afterReleaseMainAssetLoaded"] = AssetDatabase.IsMainAssetAtPathLoaded(Asset);
                            t["dependencyHashAfter"] = AssetDatabase.GetAssetDependencyHash(Asset).ToString(); t["dependencyStable"] = (string)t["dependencyHashBefore"] == (string)t["dependencyHashAfter"];
                            Bind(r); Need((int)t["afterReleaseNativeCount"] == 0 && !(bool)t["afterReleaseMainAssetLoaded"] && (bool)t["dependencyStable"] && (int)t["unloadedCount"] == 13, "Release/dependency closure");
                        });
                        Cleanup(t, "release-after phase", () => Phase(dir, "07-release-after", t));
                        Cleanup(t, "source after", () => { Gate(); t["assetSHA256After"] = HashFile(ProjectFile(Asset)); Need((string)t["assetSHA256After"] == Text(r, "assetSHA256"), "Persisted source SHA after observation"); Bind(r); Phase(dir, "08-source-after", t); });
                    }
                    if (((JArray)t["errors"]).Count == 0 && entered) t["status"] = "OBSERVED_FULL13_READONLY_GEOMETRY_AND_RELEASE";
                    t["utc"] = DateTime.UtcNow.ToString("O"); t["elapsedSeconds"] = Clock.Elapsed.TotalSeconds;
                    Write(dir, "terminal.json", t);
                }
            }
            if (t == null || (string)t["status"] != "OBSERVED_FULL13_READONLY_GEOMETRY_AND_RELEASE") throw new InvalidOperationException("One-asset geometry observation FAIL; preserve evidence");
        }
    }
}
#endif
