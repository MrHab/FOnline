#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using UnityEditor;
using UnityEditor.Profiling;
using UnityEditorInternal;
using Unity.Profiling;
using Unity.Profiling.LowLevel.Unsafe;
using UnityEngine;
using UnityEngine.Profiling;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Opt-in capture for an owned connected journey, begun after entering Play mode.</summary>
    [InitializeOnLoad]
    public static class RoaConnectedLoadStallCapture
    {
        const int Capacity = 1024, MaximumMarkerRows = 4096;
        const int MaximumNativeRecorders = 16, NativeRecorderCapacity = 8, MaximumNativeCandidates = 128;
        sealed class NativeRecorder
        {
            public string Name, Category, Group;
            public ProfilerRecorder Recorder;
            public long Observations, MaximumNanoseconds, MaximumCalls;
            public int MaximumObservedFrame, LastObservedFrame = -1;
            public double MaximumObservedWallMilliseconds;
            public string Error;
        }
        sealed class NativeBeat
        {
            public int Frame;
            public double WallMilliseconds;
            public long[] Nanoseconds, Calls;
        }
        const string FullProfilerPermissionKey = "Roa.ConnectedLoadStallCapture.AllowFullProfiler";
        const string JourneyKey = "Roa.ConnectedEconomyJourney";
        sealed class State
        {
            public bool Enabled, DriverEnabled, Binary, Editor, CpuArea;
            public string LogFile;
            public JObject Json() => new JObject { ["enabled"] = Enabled, ["driverEnabled"] = DriverEnabled,
                ["binary"] = Binary, ["profileEditor"] = Editor, ["cpuArea"] = CpuArea, ["logFile"] = LogFile };
        }
        struct Frame
        {
            public int Index, Connection, GameFrame;
            public double WallMs;
        }
        struct Beat
        {
            public long Update;
            public int Frame, LastProfilerFrame;
            public double WallMs, DeltaMs, CpuMs;
            public bool Focused, Background, EditorActive, Paused, CpuAvailable;
            public string FocusWindow, Phase, SocketPhase;
            public bool InGame;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct WinTime { public uint Low, High; public long Ticks => ((long)High << 32) | Low; }
        [DllImport("kernel32.dll")] static extern IntPtr GetCurrentThread();
        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool GetThreadTimes(IntPtr thread, out WinTime creation, out WinTime exit, out WinTime kernel, out WinTime user);

        static State _before;
        static string _output, _raw, _startedUtc;
        static bool _active, _historyReplaced, _finishing, _cpuUnavailable, _fullProfiler;
        static long _start, _updates;
        static double _previousWall, _previousCpu, _lastCheckpointWall;
        static string _checkpointError;
        static readonly List<Frame> Frames = new List<Frame>(Capacity);
        static readonly List<Beat> Beats = new List<Beat>(Capacity);
        static JObject _last, _startWindows;
        static int _droppedFrames, _droppedBeats;
        static readonly List<NativeRecorder> NativeRecorders = new List<NativeRecorder>(MaximumNativeRecorders);
        static readonly List<NativeBeat> NativeBeats = new List<NativeBeat>(Capacity);
        static readonly JArray NativeSelection = new JArray();
        static int _lastNativeFrame = -1, _droppedNativeBeats, _droppedNativeCandidates;
        static string _nativeSelectionError;

        static RoaConnectedLoadStallCapture()
        {
            if (AssetDatabase.IsAssetImportWorkerProcess()) return;
            EditorApplication.playModeStateChanged += state => { if (state == PlayModeStateChange.ExitingPlayMode && _active) Finish(); };
            AssemblyReloadEvents.beforeAssemblyReload += () => { if (_active) Finish(); };
            EditorApplication.quitting += () => { if (_active) Finish(); };
        }
        static long Now() => System.Diagnostics.Stopwatch.GetTimestamp();
        static double Wall() => (Now() - _start) * (1000.0 / System.Diagnostics.Stopwatch.Frequency);
        static State ReadState() => new State { Enabled = Profiler.enabled, DriverEnabled = ProfilerDriver.enabled,
            Binary = Profiler.enableBinaryLog, Editor = ProfilerDriver.profileEditor, CpuArea = ProfilerDriver.IsAreaEnabled(ProfilerArea.CPU), LogFile = Profiler.logFile };

        [MenuItem("Realm of Ashes/Checks/Available loading marker names")]
        public static void DumpAvailableLoadingMarkerNames()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode || _active)
                throw new InvalidOperationException("Use an idle Edit-mode Editor for the read-only marker inventory.");
            var handles = new List<ProfilerRecorderHandle>(); ProfilerRecorderHandle.GetAvailable(handles);
            var names = new JArray();
            foreach (var handle in handles)
            {
                var description = ProfilerRecorderHandle.GetDescription(handle);
                if (description.UnitType != ProfilerMarkerDataUnit.TimeNanoseconds) continue;
                names.Add(new JObject { ["name"] = description.Name, ["category"] = description.Category.Name });
            }
            string output = Path.GetFullPath(Path.Combine(Application.dataPath, "../Logs/game-quality-goal/loading-marker-inventory.json"));
            Directory.CreateDirectory(Path.GetDirectoryName(output));
            File.WriteAllText(output, new JObject { ["atUtc"] = DateTime.UtcNow.ToString("o"),
                ["scope"] = "Read-only available marker names after failed Play capture; no recording, elapsed samples or causal attribution.",
                ["count"] = names.Count, ["markers"] = names }.ToString());
        }

        /// <summary>Passive, bounded Editor/main-thread heartbeat. Never enables profiling.</summary>
        public static void Begin(string output) => BeginCapture(output, false);

        /// <summary>Unsafe diagnostic retained for explicit future approval; never used by the journey.</summary>
        public static void BeginFullProfiler(string output)
        {
            if (!SessionState.GetBool(FullProfilerPermissionKey, false))
                throw new InvalidOperationException("Full Editor profiling is disabled after the native profiler OOM. Explicit separate approval is required.");
            SessionState.EraseBool(FullProfilerPermissionKey);
            BeginCapture(output, true);
        }

        static void BeginCapture(string output, bool fullProfiler)
        {
            if (_active || _finishing) throw new InvalidOperationException("A connected load capture is already active.");
            if (!EditorApplication.isPlaying || !SessionState.GetBool(JourneyKey, false))
                throw new InvalidOperationException("Load capture is restricted to the owned connected journey after entering Play mode.");
            string allowed = Path.GetFullPath(Path.Combine(Application.dataPath, "../Library/ConnectedEconomyJourney")) + Path.DirectorySeparatorChar;
            string full = Path.GetFullPath(output ?? "");
            if (!full.StartsWith(allowed, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Load capture output must belong to this project's connected journey.");
            State before = ReadState();
            if (before.Enabled || before.DriverEnabled || before.Binary || ProfilerDriver.deepProfiling)
                throw new InvalidOperationException("User profiler/binary recording or deep profiling is active; refusing to change it.");
            string raw = Path.Combine(full, "loading-profiler.raw");
            if (File.Exists(raw) || File.Exists(Path.Combine(full, "loading-profiler.json")) || File.Exists(Path.Combine(full, "loading-profiler-prestate.json")))
                throw new InvalidOperationException("Refusing to overwrite an earlier load capture; use a new journey output.");
            Directory.CreateDirectory(full);
            _before = before; _output = full; _raw = raw; _last = null; _historyReplaced = false; _fullProfiler = fullProfiler;
            _droppedFrames = _droppedBeats = 0; Frames.Clear(); Beats.Clear(); _updates = 0; _cpuUnavailable = false;
            NativeBeats.Clear(); NativeSelection.Clear(); _lastNativeFrame = -1; _droppedNativeBeats = _droppedNativeCandidates = 0; _nativeSelectionError = null;
            _lastCheckpointWall = -1000; _checkpointError = null;
            _start = Now(); _startedUtc = DateTime.UtcNow.ToString("o"); _previousWall = 0; _previousCpu = Cpu(out _); _startWindows = Windows();
            // Persist before any subscriptions or diagnostic mutations; useful even if the Editor later crashes.
            File.WriteAllText(Path.Combine(full, "loading-profiler-prestate.json"), new JObject {
                ["status"] = "STARTING", ["mode"] = fullProfiler ? "FULL_PROFILER_EXPLICIT" : "HEARTBEAT_ONLY",
                ["startedUtc"] = _startedUtc, ["profilerBefore"] = before.Json(), ["startWindows"] = _startWindows,
                ["heartbeatCapacity"] = Capacity, ["minimumHeartbeatIntervalMilliseconds"] = 100,
                ["fullProfilerEnabledByHelper"] = fullProfiler }.ToString());
            _active = true;
            try
            {
                // Recorder counters use bounded native buffers without enabling
                // global profiling, Editor profiling, binary logs or raw frames.
                RoaStartupCoroutineObserver.Attach(full);
                if (!_fullProfiler) StartNativeRecorders();
                if (_fullProfiler)
                {
                    Profiler.logFile = raw; Profiler.enableBinaryLog = true; ProfilerDriver.profileEditor = true;
                    if (!before.CpuArea) ProfilerDriver.SetAreaEnabled(ProfilerArea.CPU, true);
                    Profiler.enabled = true; ProfilerDriver.enabled = true;
                    ProfilerDriver.NewProfilerFrameRecorded += Recorded;
                    ProfilerDriver.profileLoaded += Replaced;
                    ProfilerDriver.profileCleared += Replaced;
                }
                EditorApplication.update += Observe;
                Observe();
            }
            catch
            {
                RoaStartupCoroutineObserver.StopAndExport("load-capture-begin-failed");
                _active = false; Unsubscribe(); DisposeNativeRecorders(); Restore(); throw;
            }
        }
        static bool NativeMarkerMatches(string group, string name)
        {
            switch (group)
            {
                case "delayedTasks": return name.IndexOf("ScriptRunDelayedTasks", StringComparison.Ordinal) >= 0;
                case "behaviourUpdate": return name == "BehaviourUpdate" || name.IndexOf("ScriptRunBehaviourUpdate", StringComparison.Ordinal) >= 0;
                case "coroutines": return name == "DelayedCallManager" || name.IndexOf("ScriptRunDelayedDynamicFrameRate", StringComparison.Ordinal) >= 0;
                case "webRequests": return name == "UnityWebRequestUpdate" || name.EndsWith(".UnityWebRequestUpdate", StringComparison.Ordinal);
                case "gcCollect": return name == "GC.Collect";
                case "gcIncremental": return name == "GarbageCollector.CollectIncremental" || name == "GC.Incremental.Collect";
                case "canvasBatches": return name == "Canvas.BuildBatch" || name == "UGUI.Rendering.UpdateBatches";
                case "canvasCallbacks": return name == "Canvas.SendWillRenderCanvases" || name == "CanvasUpdate.Layout" || name == "UI.Layout";
                case "playerLoop": return name == "PlayerLoop";
                case "syncContext": return name == "UnitySynchronization.ExecuteTasks";
                case "coroutineCalls": return name == "CoroutinesDelayedCalls";
                case "physicsCook": return name == "Physics.BakePhysXCollisionMeshData";
                case "shaderCompile": return name == "Shader.CompileGPUProgram";
                case "assetLoading": return name == "Loading.UpdatePreloading";
                default: return false;
            }
        }
        static void StartNativeRecorders()
        {
            // No KeepAliveDuringDomainReload: every recorder belongs to this
            // capture and is stopped/disposed on every termination path.
            var available = new List<ProfilerRecorderHandle>();
            var selected = new HashSet<string>(StringComparer.Ordinal);
            string[] groups = { "playerLoop", "syncContext", "coroutineCalls", "delayedTasks", "behaviourUpdate", "coroutines", "webRequests",
                "physicsCook", "shaderCompile", "assetLoading",
                "gcCollect", "gcIncremental", "canvasBatches", "canvasCallbacks" };
            try
            {
                ProfilerRecorderHandle.GetAvailable(available);
                // Enumerate native descriptions once. Keep only a bounded set
                // of relevant candidates, not the full profiler inventory.
                var candidates = new List<ProfilerRecorderDescription>(MaximumNativeCandidates);
                foreach (var handle in available)
                {
                    var description = ProfilerRecorderHandle.GetDescription(handle);
                    if (description.UnitType != ProfilerMarkerDataUnit.TimeNanoseconds) continue;
                    bool wanted = false;
                    foreach (string group in groups) if (NativeMarkerMatches(group, description.Name)) { wanted = true; break; }
                    if (!wanted) continue;
                    if (candidates.Count == MaximumNativeCandidates) { _droppedNativeCandidates++; continue; }
                    candidates.Add(description);
                }
                foreach (string group in groups)
                {
                    int groupSelected = 0, groupAvailable = 0;
                    foreach (var description in candidates)
                    {
                        if (!NativeMarkerMatches(group, description.Name)) continue;
                        groupAvailable++;
                        string key = description.Category.Name + ":" + description.Name;
                        if (NativeRecorders.Count == MaximumNativeRecorders || groupSelected == 1 || !selected.Add(key)) continue;
                        var record = new NativeRecorder { Name = description.Name, Category = description.Category.Name, Group = group };
                        try
                        {
                            record.Recorder = ProfilerRecorder.StartNew(description.Category, description.Name, NativeRecorderCapacity,
                                ProfilerRecorderOptions.Default | ProfilerRecorderOptions.CollectOnlyOnCurrentThread);
                            if (!record.Recorder.Valid || !record.Recorder.IsRunning)
                                throw new InvalidOperationException("The available recorder did not become valid/running.");
                            NativeRecorders.Add(record); groupSelected++;
                        }
                        catch (Exception error)
                        {
                            try { record.Recorder.Dispose(); } catch { }
                            NativeSelection.Add(new JObject { ["group"] = group, ["name"] = record.Name, ["category"] = record.Category,
                                ["status"] = "UNAVAILABLE", ["error"] = error.Message });
                        }
                    }
                    NativeSelection.Add(new JObject { ["group"] = group, ["availableTimeMarkers"] = groupAvailable,
                        ["selected"] = groupSelected, ["status"] = groupSelected > 0 ? "SELECTED" : "UNAVAILABLE" });
                }
            }
            catch (Exception error) { _nativeSelectionError = error.ToString(); }
        }
        static void ObserveNativeRecorders(double wall, int frame)
        {
            if (_fullProfiler || NativeRecorders.Count == 0 || frame == _lastNativeFrame) return;
            _lastNativeFrame = frame;
            var beat = new NativeBeat { Frame = frame, WallMilliseconds = wall,
                Nanoseconds = new long[NativeRecorders.Count], Calls = new long[NativeRecorders.Count] };
            for (int index = 0; index < NativeRecorders.Count; index++)
            {
                NativeRecorder record = NativeRecorders[index];
                if (record.Error != null) continue;
                try
                {
                    var recorder = record.Recorder;
                    if (!recorder.Valid || recorder.Count == 0) continue;
                    var sample = recorder.GetSample(recorder.Count - 1);
                    beat.Nanoseconds[index] = sample.Value; beat.Calls[index] = sample.Count; record.Observations++;
                    if (sample.Value > record.MaximumNanoseconds)
                    {
                        record.MaximumNanoseconds = sample.Value; record.MaximumCalls = sample.Count;
                        record.MaximumObservedFrame = frame; record.MaximumObservedWallMilliseconds = wall;
                    }
                }
                catch (Exception error) { record.Error = error.ToString(); }
            }
            if (NativeBeats.Count == Capacity) { NativeBeats.RemoveAt(0); _droppedNativeBeats++; }
            NativeBeats.Add(beat);
        }
        static JObject StopAndExportNativeRecorders()
        {
            var rows = new JArray();
            foreach (NativeRecorder record in NativeRecorders)
            {
                var samples = new JArray(); string cleanupError = null; bool wrapped = false, disposed = false;
                var recorder = record.Recorder;
                try
                {
                    if (recorder.Valid)
                    {
                        recorder.Stop(); wrapped = recorder.WrappedAround;
                        for (int sampleIndex = 0; sampleIndex < Math.Min(NativeRecorderCapacity, recorder.Count); sampleIndex++)
                        {
                            var sample = recorder.GetSample(sampleIndex);
                            samples.Add(new JObject { ["nanoseconds"] = sample.Value, ["calls"] = sample.Count });
                        }
                    }
                }
                catch (Exception error) { cleanupError = error.ToString(); }
                finally
                {
                    try { recorder.Dispose(); disposed = true; }
                    catch (Exception error) { cleanupError = (cleanupError ?? "") + " Dispose: " + error; }
                }
                rows.Add(new JObject { ["name"] = record.Name, ["category"] = record.Category, ["group"] = record.Group,
                    ["unit"] = "TimeNanoseconds", ["capacity"] = NativeRecorderCapacity, ["observations"] = record.Observations,
                    ["maximumObservedNanoseconds"] = record.MaximumNanoseconds, ["maximumObservedCalls"] = record.MaximumCalls,
                    ["maximumObservedAtFrame"] = record.MaximumObservedFrame, ["maximumObservedAtWallMilliseconds"] = record.MaximumObservedWallMilliseconds,
                    ["wrappedAround"] = wrapped, ["finalRetainedSamples"] = samples, ["observationError"] = record.Error,
                    ["cleanupError"] = cleanupError, ["disposed"] = disposed });
            }
            NativeRecorders.Clear();
            return new JObject { ["mode"] = "BOUNDED_NATIVE_COUNTERS", ["maximumRecorders"] = MaximumNativeRecorders,
                ["recorderCapacity"] = NativeRecorderCapacity, ["recordedThread"] = "capture main thread only",
                ["globalProfilerEnabledByHelper"] = false, ["rawProfilerFrameSamplesRead"] = false,
                ["selection"] = NativeSelection.DeepClone(), ["selectionError"] = _nativeSelectionError, ["recorders"] = rows,
                ["maximumCandidateDescriptions"] = MaximumNativeCandidates, ["droppedCandidateDescriptions"] = _droppedNativeCandidates,
                ["maximumObservationRows"] = Capacity, ["droppedObservationRows"] = _droppedNativeBeats,
                ["observations"] = new JArray(NativeBeats.Select(beat => new JObject { ["observedAtFrame"] = beat.Frame,
                    ["observedAtWallMilliseconds"] = beat.WallMilliseconds,
                    ["nanosecondsByRecorder"] = new JArray(beat.Nanoseconds), ["callsByRecorder"] = new JArray(beat.Calls) })),
                ["limitations"] = "Only available TimeNanoseconds markers are selected, at most one per named group and sixteen total. Samples are sums per completed native frame and may lag the observation frame; no exact sample-frame attribution or method stacks are claimed. Ring buffers retain eight samples and observations occur at bounded Editor heartbeats, so brief unobserved peaks can be overwritten. Zero/missing samples are unavailable evidence, not zero work." };
        }
        static void DisposeNativeRecorders()
        {
            foreach (NativeRecorder record in NativeRecorders)
            {
                try { if (record.Recorder.Valid) record.Recorder.Stop(); } catch { }
                try { record.Recorder.Dispose(); } catch { }
            }
            NativeRecorders.Clear();
        }
        static void Replaced() { if (_active && Frames.Count > 0) _historyReplaced = true; }
        static void Recorded(int connection, int frame)
        {
            if (!_active) return;
            if (Frames.Count == Capacity) { Frames.RemoveAt(0); _droppedFrames++; }
            Frames.Add(new Frame { Index = frame, Connection = connection, GameFrame = Time.frameCount, WallMs = Wall() });
        }
        static double Cpu(out bool available)
        {
            available = false;
            if (_cpuUnavailable || Application.platform != RuntimePlatform.WindowsEditor) return 0;
            try
            {
                if (!GetThreadTimes(GetCurrentThread(), out _, out _, out WinTime kernel, out WinTime user)) { _cpuUnavailable = true; return 0; }
                available = true; return (kernel.Ticks + user.Ticks) / 10000.0;
            }
            catch (Exception) { _cpuUnavailable = true; return 0; }
        }
        static void Observe() => ObserveCore(false);
        static void ObserveCore(bool force)
        {
            if (!_active) return;
            _updates++; double wall = Wall();
            if (!force && Beats.Count > 0 && wall - _previousWall < 100) return;
            double cpu = Cpu(out bool available);
            EditorWindow focused = EditorWindow.focusedWindow;
            if (Beats.Count == Capacity) { Beats.RemoveAt(0); _droppedBeats++; }
            Beats.Add(new Beat { Update = _updates, Frame = Time.frameCount, LastProfilerFrame = _fullProfiler ? ProfilerDriver.lastFrameIndex : -1,
                WallMs = wall, DeltaMs = wall - _previousWall, CpuMs = available ? Math.Max(0, cpu - _previousCpu) : 0,
                CpuAvailable = available, Focused = Application.isFocused, Background = Application.runInBackground,
                EditorActive = InternalEditorUtility.isApplicationActive, Paused = EditorApplication.isPaused,
                FocusWindow = focused == null ? null : focused.GetType().FullName,
                Phase = RoaGameBootstrap.Active == null ? null : RoaGameBootstrap.Active.StageName,
                SocketPhase = RoaGameBootstrap.Active?.Socket?.Phase.ToString(), InGame = RoaGameBootstrap.Active != null && RoaGameBootstrap.Active.InGame });
            _previousWall = wall; _previousCpu = cpu;
            ObserveNativeRecorders(wall, Time.frameCount);
            // A tiny latest-row checkpoint avoids losing all heartbeat evidence on a native crash.
            // It overwrites one small file at most once per second; the full bounded history is written at Finish.
            if (wall - _lastCheckpointWall >= 1000)
            {
                _lastCheckpointWall = wall;
                RoaStartupCoroutineObserver.Checkpoint();
                try { File.WriteAllText(Path.Combine(_output, "loading-heartbeat-current.json"), new JObject {
                    ["status"] = "ACTIVE", ["mode"] = _fullProfiler ? "FULL_PROFILER_EXPLICIT" : "HEARTBEAT_ONLY",
                    ["startedUtc"] = _startedUtc, ["atUtc"] = DateTime.UtcNow.ToString("o"),
                    ["editorUpdateCount"] = _updates, ["retainedHeartbeats"] = Beats.Count,
                    ["droppedHeartbeats"] = _droppedBeats, ["heartbeat"] = BeatJson(Beats[Beats.Count - 1]) }.ToString()); }
                catch (Exception error) { _checkpointError = error.ToString(); }
            }
        }
        static object Read(object owner, string name)
        {
            if (owner == null) return null;
            for (Type type = owner.GetType(); type != null; type = type.BaseType)
            {
                var field = type.GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
                if (field != null) return field.GetValue(owner);
                var property = type.GetProperty(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
                if (property != null && property.GetIndexParameters().Length == 0) return property.GetValue(owner);
            }
            return null;
        }
        static JObject Windows()
        {
            var views = new JArray();
            foreach (EditorWindow window in Resources.FindObjectsOfTypeAll<EditorWindow>())
            {
                if (window.GetType().FullName != "UnityEditor.GameView") continue;
                object parent = Read(window, "m_Parent");
                views.Add(new JObject { ["type"] = window.GetType().FullName, ["focused"] = window == EditorWindow.focusedWindow,
                    ["maximized"] = window.maximized, ["width"] = window.position.width, ["height"] = window.position.height,
                    ["selectedDockView"] = parent == null ? JValue.CreateNull() : (JToken)ReferenceEquals(Read(parent, "actualView"), window),
                    ["enterPlayModeBehavior"] = Read(window, "m_EnterPlayModeBehavior")?.ToString(),
                    ["vSyncEnabled"] = Read(window, "m_VSyncEnabled")?.ToString() });
            }
            return new JObject { ["focusedWindow"] = EditorWindow.focusedWindow == null ? null : EditorWindow.focusedWindow.GetType().FullName,
                ["mouseOverWindow"] = EditorWindow.mouseOverWindow == null ? null : EditorWindow.mouseOverWindow.GetType().FullName,
                ["gameViews"] = views };
        }
        static void Unsubscribe()
        {
            EditorApplication.update -= Observe;
            if (_fullProfiler)
            {
                ProfilerDriver.NewProfilerFrameRecorded -= Recorded;
                ProfilerDriver.profileLoaded -= Replaced; ProfilerDriver.profileCleared -= Replaced;
            }
        }
        static void Restore()
        {
            if (_before == null || !_fullProfiler) return;
            ProfilerDriver.enabled = false; Profiler.enabled = false; Profiler.enableBinaryLog = false;
            Profiler.logFile = _before.LogFile; ProfilerDriver.profileEditor = _before.Editor;
            ProfilerDriver.SetAreaEnabled(ProfilerArea.CPU, _before.CpuArea);
            Profiler.enableBinaryLog = _before.Binary; Profiler.enabled = _before.Enabled; ProfilerDriver.enabled = _before.DriverEnabled;
        }

        public static JObject Finish()
        {
            // Also covers the pre-scene observer when Begin was never reached.
            JObject startup = RoaStartupCoroutineObserver.StopAndExport("load-capture-finished");
            if (!_active || _finishing) return _last;
            _finishing = true;
            var report = new JObject { ["status"] = _fullProfiler ? "CAPTURED" : "CAPTURED_HEARTBEAT",
                ["mode"] = _fullProfiler ? "FULL_PROFILER_EXPLICIT" : "HEARTBEAT_ONLY",
                ["scope"] = _fullProfiler ? "Owned Editor connected journey; standard CPU markers, no Deep Profile" : "Passive bounded EditorUpdate/game-frame/main-thread CPU heartbeat; profiler unchanged",
                ["startedUtc"] = _startedUtc, ["finishedUtc"] = DateTime.UtcNow.ToString("o"),
                ["binaryLog"] = _fullProfiler ? (JToken)_raw : JValue.CreateNull(), ["before"] = _before.Json(),
                ["markerThresholdMilliseconds"] = _fullProfiler ? (JToken)1 : JValue.CreateNull(),
                ["heartbeatCapacity"] = Capacity, ["minimumHeartbeatIntervalMilliseconds"] = 100,
                ["historyClearedOrLoadedByHelper"] = false, ["historyReplacedDuringCapture"] = _historyReplaced,
                ["startWindows"] = _startWindows, ["startupCoroutines"] = startup };
            try
            {
                ObserveCore(true); if (_fullProfiler) { ProfilerDriver.enabled = false; Profiler.enabled = false; }
                _active = false; Unsubscribe();
                report["elapsedWallMilliseconds"] = Wall(); report["editorUpdateCount"] = _updates;
                report["droppedFrameNotifications"] = _droppedFrames; report["droppedHeartbeats"] = _droppedBeats;
                report["endWindows"] = Windows();
            }
            catch (Exception error) { report["status"] = "FAIL_CAPTURE"; report["error"] = error.ToString(); }
            finally
            {
                _active = false; Unsubscribe();
                try { report["nativeCounters"] = StopAndExportNativeRecorders(); }
                catch (Exception error) { report["nativeCounterExportError"] = error.ToString(); }
                finally { DisposeNativeRecorders(); }
                try { Restore(); report["after"] = ReadState().Json(); report["profilerStateRestored"] = JToken.DeepEquals(report["before"], report["after"]); }
                catch (Exception error) { report["status"] = "FAIL_RESTORE"; report["restoreError"] = error.ToString(); }
            }
            try
            {
                report["heartbeats"] = new JArray(Beats.Select(BeatJson));
                report["frames"] = _fullProfiler && !_historyReplaced ? ExtractFrames() : new JArray();
                report["checkpointError"] = _checkpointError;
                report["profilerStateUnchanged"] = !_fullProfiler && JToken.DeepEquals(report["before"], report["after"]);
                report["limitations"] = _fullProfiler
                    ? "Marker elapsed time includes waits; completed retained frames only. Full profiling can exhaust native memory in a single frame."
                    : "No profiler was enabled, no raw frames were read, and no method stacks were captured. GetThreadTimes measures observing main-thread CPU between heartbeat endpoints; high CPU distinguishes active work from waiting but does not identify a method. An unfinished gap is observed only when EditorUpdate resumes. Focus snapshots do not prove continuous OS visibility. Latest-row checkpoint writes occur at most once per second.";
            }
            catch (Exception error) { report["status"] = "FAIL_EXPORT"; report["exportError"] = error.ToString(); }
            finally
            {
                report["binaryBytes"] = _fullProfiler && File.Exists(_raw) ? new FileInfo(_raw).Length : 0;
                _last = report; _finishing = false;
                File.WriteAllText(Path.Combine(_output, "loading-profiler.json"), report.ToString());
            }
            return report;
        }

        static JObject BeatJson(Beat beat) => new JObject { ["editorUpdate"] = beat.Update,
            ["gameFrame"] = beat.Frame, ["lastProfilerFrame"] = beat.LastProfilerFrame,
            ["wallMilliseconds"] = beat.WallMs, ["intervalWallMilliseconds"] = beat.DeltaMs,
            ["mainThreadCpuMilliseconds"] = beat.CpuAvailable ? (JToken)beat.CpuMs : JValue.CreateNull(),
            ["applicationFocused"] = beat.Focused, ["runInBackground"] = beat.Background,
            ["editorApplicationActive"] = beat.EditorActive, ["editorPaused"] = beat.Paused,
            ["focusedWindow"] = beat.FocusWindow, ["phase"] = beat.Phase,
            ["socketPhase"] = beat.SocketPhase, ["inGame"] = beat.InGame };

        static int MainThread(int frame)
        {
            for (int thread = 0; thread < 256; thread++)
            {
                using var data = ProfilerDriver.GetRawFrameDataView(frame, thread);
                if (!data.valid) return -1;
                if (data.threadName == "Main Thread") return thread;
            }
            return -1;
        }
        static JArray ExtractFrames()
        {
            var owned = Frames.GroupBy(frame => frame.Index).ToDictionary(group => group.Key, group => group.Last());
            var times = new List<(int frame, int thread, float ms)>();
            foreach (int frame in owned.Keys)
            {
                int thread = MainThread(frame); if (thread < 0) continue;
                using var data = ProfilerDriver.GetRawFrameDataView(frame, thread);
                if (data.valid) times.Add((frame, thread, data.frameTimeMs));
            }
            var selected = new HashSet<int>();
            void AddWithNeighbors(int frame)
            {
                if (!owned.ContainsKey(frame)) return;
                selected.Add(frame);
                int previous = ProfilerDriver.GetPreviousFrameIndex(frame), next = ProfilerDriver.GetNextFrameIndex(frame);
                if (owned.ContainsKey(previous)) selected.Add(previous);
                if (owned.ContainsKey(next)) selected.Add(next);
            }
            foreach (var worst in times.OrderByDescending(value => value.ms).Take(5))
                AddWithNeighbors(worst.frame);
            // A long wait outside sampled work can produce a large update gap
            // without a large CPU sample. Retain both sides of those gaps too.
            foreach (int index in Enumerable.Range(0, Beats.Count).OrderByDescending(index => Beats[index].DeltaMs).Take(3))
            {
                AddWithNeighbors(Beats[index].LastProfilerFrame);
                if (index > 0) AddWithNeighbors(Beats[index - 1].LastProfilerFrame);
            }
            var rows = new JArray();
            foreach (var frame in times.Where(value => selected.Contains(value.frame)).OrderBy(value => value.frame))
            {
                using var data = ProfilerDriver.GetRawFrameDataView(frame.frame, frame.thread);
                if (!data.valid) continue;
                Frame notification = owned[frame.frame]; var samples = new JArray(); var stack = new List<(int sample, int end)>();
                var callstack = new List<ulong>();
                for (int sample = 0; sample < data.sampleCount; sample++)
                {
                    while (stack.Count > 0 && sample >= stack[stack.Count - 1].end) stack.RemoveAt(stack.Count - 1);
                    float ms = data.GetSampleTimeMs(sample); int descendants = data.GetSampleChildrenCountRecursive(sample);
                    if (ms >= 1 && samples.Count < MaximumMarkerRows)
                    {
                        var path = new JArray(); foreach (var parent in stack) path.Add(data.GetSampleName(parent.sample)); path.Add(data.GetSampleName(sample));
                        callstack.Clear(); data.GetSampleCallstack(sample, callstack);
                        samples.Add(new JObject { ["rawSampleIndex"] = sample, ["parentRawSampleIndex"] = stack.Count == 0 ? -1 : stack[stack.Count - 1].sample,
                            ["name"] = data.GetSampleName(sample), ["markerPath"] = path, ["elapsedMilliseconds"] = ms,
                            ["startMillisecondsFromFrame"] = data.GetSampleStartTimeMs(sample) - data.frameStartTimeMs,
                            ["recordedCallstackAddresses"] = callstack.Count == 0 ? JValue.CreateNull() : (JToken)new JArray(callstack.Select(address => address.ToString("x"))) });
                    }
                    if (descendants > 0) stack.Add((sample, sample + descendants + 1));
                }
                rows.Add(new JObject { ["profilerFrame"] = frame.frame, ["threadIndex"] = frame.thread, ["threadName"] = data.threadName,
                    ["frameElapsedMilliseconds"] = data.frameTimeMs, ["frameStartNanoseconds"] = data.frameStartTimeNs,
                    ["gameFrameAtNotification"] = notification.GameFrame, ["wallMillisecondsAtNotification"] = notification.WallMs,
                    ["connectionId"] = notification.Connection, ["rawSampleCount"] = data.sampleCount,
                    ["markerRowsCapped"] = samples.Count == MaximumMarkerRows, ["markersAtLeastOneMillisecond"] = samples });
            }
            return rows;
        }
    }
}
#endif
