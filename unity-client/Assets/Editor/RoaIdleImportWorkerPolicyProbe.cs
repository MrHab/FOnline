// OUTPUT-ONLY DRAFT. Async executeMethod: no -quit; owned controller required.
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace RealmOfAshes.EditorTools
{
    public static class RoaIdleImportWorkerPolicyProbe
    {
        const string Env = "ROA_IDLE_IMPORT_WORKER_POLICY_REQUEST";
        const string Source = "Assets/Editor/RoaIdleImportWorkerPolicyProbe.cs";
        const string Feasibility = "57266425be7cd9bb49c7be6cc2b894ea8ed69e2cae2a082b00cf679a795e67bb";
        static JObject request, original, applied, restored;
        static string output, requestSHA;
        static bool started, captured, touched, finished;
        static ulong sceneHandle;
        static int sequence;
        static double nextSample;
        static readonly Stopwatch clock = new Stopwatch();
        static readonly JArray errors = new JArray();
        [StructLayout(LayoutKind.Sequential)]
        struct Memory { public uint length, load; public ulong totalPhysical, availablePhysical, totalPagefile, availablePagefile, totalVirtual, availableVirtual, extended; }
        [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool GlobalMemoryStatusEx(ref Memory value);
        static void Need(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
        static string Hash(byte[] bytes) { using (var h = SHA256.Create()) return BitConverter.ToString(h.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant(); }
        static string Text(JObject j, string key) { Need(j[key]?.Type == JTokenType.String, "String: " + key); return (string)j[key]; }
        static void ExactInt(string key, int value) { Need(request[key]?.Type == JTokenType.Integer && (long)request[key] == value, "Fixed value: " + key); }
        static JObject Settings() => new JObject {
            ["storedDesired"] = EditorUserSettings.desiredImportWorkerCount,
            ["storedStandby"] = EditorUserSettings.standbyImportWorkerCount,
            ["storedIdleDelayMilliseconds"] = EditorUserSettings.idleImportWorkerShutdownDelayMilliseconds,
            ["assetDatabaseDesired"] = AssetDatabase.DesiredWorkerCount
        };
        static void Idle()
        {
            Need(Application.isBatchMode && !EditorApplication.isPlayingOrWillChangePlaymode && !BuildPipeline.isBuildingPlayer && !EditorApplication.isCompiling && !EditorApplication.isUpdating, "Editor not idle batch");
            Need(SceneManager.sceneCount == 1, "One empty scene required");
            var s = SceneManager.GetSceneAt(0);
            Need(s.IsValid() && s.isLoaded && !s.isDirty && s.rootCount == 0 && s.path == "", "Scene not clean empty unsaved");
            if (captured) Need(s.handle.GetRawData() == sceneHandle, "Scene identity changed");
        }
        static JObject Snapshot(string phase)
        {
            var m = new Memory { length = (uint)Marshal.SizeOf<Memory>() };
            Need(GlobalMemoryStatusEx(ref m), "GlobalMemoryStatusEx failed");
            bool safe = m.availablePhysical >= 262144UL * 1024 && m.availablePagefile >= 524288UL * 1024;
            return new JObject {
                ["schema"] = "roa.idleImportWorkerPolicySample.v1", ["status"] = "RUNNING_NOT_ACCEPTED",
                ["requestSHA256"] = requestSHA, ["nonce"] = request["nonce"], ["utc"] = DateTime.UtcNow.ToString("O"),
                ["phase"] = phase, ["elapsedSeconds"] = clock.Elapsed.TotalSeconds,
                ["settings"] = Settings(), ["safe"] = safe,
                ["os"] = new JObject { ["availablePhysicalBytes"] = m.availablePhysical, ["availableCommitPagefileBytes"] = m.availablePagefile },
                ["managedLiveBytes"] = GC.GetTotalMemory(false)
            };
        }
        static void Write(string name, JObject value)
        {
            byte[] bytes = new UTF8Encoding(false).GetBytes(value.ToString(Formatting.Indented) + "\n");
            using (var f = new FileStream(Path.Combine(output, name), FileMode.CreateNew, FileAccess.Write, FileShare.Read)) { f.Write(bytes, 0, bytes.Length); f.Flush(true); }
        }
        static JObject Record(string phase)
        {
            var sample = Snapshot(phase);
            Write((sequence++).ToString("D3") + "-" + phase + ".json", sample);
            Need((bool)sample["safe"], "Raw memory floor: " + phase);
            return sample;
        }
        static void SameDesired(JObject state)
        {
            Need((int)state["storedDesired"] == (int)original["storedDesired"] && (int)state["assetDatabaseDesired"] == 1, "Desired target changed");
        }
        static void Requested(JObject state)
        {
            SameDesired(state);
            Need((int)state["storedStandby"] == 0 && (int)state["storedIdleDelayMilliseconds"] == 1000, "Requested settings readback failed");
        }
        public static void Run()
        {
            if (started) throw new InvalidOperationException("Already started");
            started = true;
            try
            {
                var args = Environment.GetCommandLineArgs();
                Need(!args.Any(a => a.Equals("-quit", StringComparison.OrdinalIgnoreCase) || a.Equals("-standbyWorkerCount", StringComparison.OrdinalIgnoreCase) || a.Equals("-idleWorkerShutdownDelay", StringComparison.OrdinalIgnoreCase)), "No quit or standby/idle-delay CLI override allowed");
                Need(Path.GetFullPath(Application.dataPath).Equals(@"D:\FOnline\unity-client\Assets", StringComparison.OrdinalIgnoreCase), "Project mismatch");
                string path = Environment.GetEnvironmentVariable(Env), expected = Environment.GetEnvironmentVariable(Env + "_SHA256");
                Need(!string.IsNullOrEmpty(path) && Path.IsPathRooted(path) && new FileInfo(path).Length <= 16384, "Request path/size");
                byte[] raw = File.ReadAllBytes(path); requestSHA = Hash(raw);
                Need(requestSHA == expected, "Request SHA mismatch");
                request = JObject.Parse(new UTF8Encoding(false, true).GetString(raw), new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
                string[] keys = { "schema", "nonce", "outputDirectory", "probeSHA256", "probeMetaSHA256", "feasibilitySHA256", "observationSeconds", "samplePeriodMilliseconds", "standbyWorkerCount", "idleShutdownDelayMilliseconds", "requiredDesiredWorkerCount", "minimumPhysicalKiB", "minimumCommitPagefileKiB" };
                Need(request.Properties().Select(p => p.Name).OrderBy(x => x).SequenceEqual(keys.OrderBy(x => x)), "Request keys");
                Need(Text(request, "schema") == "roa.idleImportWorkerPolicyRequest.v1", "Request schema");
                Need(System.Text.RegularExpressions.Regex.IsMatch(Text(request, "nonce"), "^[0-9a-f]{32}$") && Text(request, "feasibilitySHA256") == Feasibility, "Request binding");
                ExactInt("observationSeconds", 60); ExactInt("samplePeriodMilliseconds", 1000); ExactInt("standbyWorkerCount", 0); ExactInt("idleShutdownDelayMilliseconds", 1000);
                ExactInt("requiredDesiredWorkerCount", 1); ExactInt("minimumPhysicalKiB", 262144); ExactInt("minimumCommitPagefileKiB", 524288);
                string source = Path.Combine(Path.GetDirectoryName(Application.dataPath), Source);
                Need(Hash(File.ReadAllBytes(source)) == Text(request, "probeSHA256") && Hash(File.ReadAllBytes(source + ".meta")) == Text(request, "probeMetaSHA256"), "Probe pair SHA mismatch");
                string candidateOutput = Path.GetFullPath(Text(request, "outputDirectory"));
                Need(Path.IsPathRooted(Text(request, "outputDirectory")) && candidateOutput.StartsWith(@"D:\FOnline\output\acceptance\", StringComparison.OrdinalIgnoreCase) && Directory.Exists(candidateOutput) && !Directory.EnumerateFileSystemEntries(candidateOutput).Any(), "Fresh output directory required");
                Need(!Path.GetFullPath(path).StartsWith(candidateOutput.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase), "Request inside output");
                output = candidateOutput;
                Idle(); sceneHandle = SceneManager.GetSceneAt(0).handle.GetRawData();
                original = Settings(); captured = true;
                Need((int)original["assetDatabaseDesired"] == 1 && (int)original["storedDesired"] >= 1 && (int)original["storedStandby"] >= 0 && (int)original["storedIdleDelayMilliseconds"] >= 0, "Unsupported initial settings");
                Record("before");
                touched = true;
                EditorUserSettings.standbyImportWorkerCount = 0;
                EditorUserSettings.idleImportWorkerShutdownDelayMilliseconds = 1000;
                AssetDatabase.RefreshSettings();
                applied = Settings(); Requested(applied);
                Record("applied"); clock.Start(); nextSample = 1;
                EditorApplication.update += Update;
                AssemblyReloadEvents.beforeAssemblyReload += Reload;
                EditorApplication.quitting += Quitting;
            }
            catch (Exception e) { Finish(e.GetType().Name + ": " + e.Message, true); }
        }
        static void Update()
        {
            if (finished || clock.Elapsed.TotalSeconds < nextSample) return;
            try
            {
                Idle(); Requested((JObject)Record("observing")["settings"]);
                nextSample = clock.Elapsed.TotalSeconds + 1;
                if (clock.Elapsed.TotalSeconds >= 60) Finish(null, true);
            }
            catch (Exception e) { Finish(e.GetType().Name + ": " + e.Message, true); }
        }
        static void Reload() => Finish("Unexpected assembly reload", true);
        static void Quitting() => Finish("Unexpected Editor quitting", false);
        static void Cleanup(string label, Action action)
        {
            try { action(); } catch (Exception e) { errors.Add(label + ": " + e.Message); }
        }
        static void Finish(string failure, bool exit)
        {
            if (finished) return; finished = true;
            EditorApplication.update -= Update;
            AssemblyReloadEvents.beforeAssemblyReload -= Reload;
            EditorApplication.quitting -= Quitting;
            if (failure != null) errors.Add(failure);
            bool settingsRestored = false;
            if (captured)
            {
                // A breached raw floor remains FAIL; restoration is mandatory cleanup, never rescue.
                try { Record("restore-before"); } catch (Exception e) { errors.Add("Restore-before: " + e.Message); }
                if (touched)
                {
                    Cleanup("Restore standby", () => { if (EditorUserSettings.standbyImportWorkerCount != (int)original["storedStandby"]) EditorUserSettings.standbyImportWorkerCount = (int)original["storedStandby"]; });
                    Cleanup("Restore delay", () => { if (EditorUserSettings.idleImportWorkerShutdownDelayMilliseconds != (int)original["storedIdleDelayMilliseconds"]) EditorUserSettings.idleImportWorkerShutdownDelayMilliseconds = (int)original["storedIdleDelayMilliseconds"]; });
                    Cleanup("Restore refresh", () => AssetDatabase.RefreshSettings());
                }
                try
                {
                    restored = Settings(); settingsRestored = JToken.DeepEquals(original, restored);
                    Need(settingsRestored, "Exact settings restoration failed");
                }
                catch (Exception e) { errors.Add("Restore: " + e.Message); }
                try { Idle(); Record("restored"); } catch (Exception e) { errors.Add("Restored sample: " + e.Message); }
            }
            int code = errors.Count == 0 && settingsRestored ? 0 : 1;
            try
            {
                if (output != null) Write("terminal.json", new JObject {
                    ["schema"] = "roa.idleImportWorkerPolicyTerminal.v1",
                    ["status"] = code == 0 ? "OBSERVED_SETTINGS_WINDOW_AND_RESTORED_NOT_WORKER_EFFECT_PROOF" : "FAIL",
                    ["requestSHA256"] = requestSHA, ["nonce"] = request?["nonce"], ["utc"] = DateTime.UtcNow.ToString("O"),
                    ["elapsedSeconds"] = clock.Elapsed.TotalSeconds, ["sampleFiles"] = sequence, ["settingsRestored"] = settingsRestored,
                    ["original"] = original, ["applied"] = applied, ["restored"] = restored, ["errors"] = errors,
                    ["workerRetirementProven"] = false, ["respawnProven"] = false, ["fullBuildProven"] = false
                });
            }
            catch (Exception e) { code = 1; UnityEngine.Debug.LogError("Idle policy terminal write failed: " + e.GetType().Name); }
            if (code != 0) UnityEngine.Debug.LogError("Idle policy observation FAIL; preserve evidence and verify external context closure.");
            if (exit) EditorApplication.Exit(code);
        }
    }
}
