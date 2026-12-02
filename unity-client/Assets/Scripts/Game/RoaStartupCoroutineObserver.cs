#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using Stopwatch = System.Diagnostics.Stopwatch;

namespace RealmOfAshes.Game
{
    /// <summary>Bounded, opt-in observations of an owned Editor startup; absent from every Player build.</summary>
    [InitializeOnLoad]
    public static class RoaStartupCoroutineObserver
    {
        const string JourneyKey = "Roa.ConnectedEconomyJourney";
        const string ArmKey = JourneyKey + ".startupCoroutines";
        const int MaximumTypes = 256, MaximumLongSpans = 64;
        const double LongMilliseconds = 8;
        static readonly string[] Operations = { "MoveNext", "Current", "Dispose", "Reset", "SynchronousPhase" };
        internal sealed class Row
        {
            public string Owner, Iterator, PhaseOwnerId;
            public readonly long[] Calls = new long[5], Ticks = new long[5], Maximum = new long[5], Faults = new long[5];
            public long Completed, ResumeCalls, MaximumGapTicks;
            public string MaximumGapYield;
            public int MaximumStartFrame, MaximumEndFrame;
            public long MaximumStart, MaximumEnd;
            public int PhaseStartFrame, PhaseEndFrame;
            public long PhaseStart, PhaseEnd;
        }
        sealed class Span
        {
            public Row Row;
            public string OwnerId, CallIdentity;
            public int Operation, Depth, StartFrame, EndFrame;
            public long Start, End;
        }
        static readonly Dictionary<string, Row> Rows = new Dictionary<string, Row>(StringComparer.Ordinal);
        static readonly List<Span> LongSpans = new List<Span>(MaximumLongSpans);
        sealed class PhaseOwner
        {
            public MonoBehaviour Owner;
            public string Type, Id;
            public readonly Dictionary<string, Row> Labels = new Dictionary<string, Row>(StringComparer.Ordinal);
        }
        static readonly PhaseOwner[] PhaseOwners = new PhaseOwner[4];
        static bool _active;
        static int _generation, _callDepth;
        static long _origin, _droppedTypes, _longCandidates, _droppedLongSpans, _bookkeepingErrors, _wrapped;
        static string _output, _runId, _startedUtc;
        static JObject _last, _attachment, _provenance;

        static RoaStartupCoroutineObserver()
        {
            if (AssetDatabase.IsAssetImportWorkerProcess()) return;
            AssemblyReloadEvents.beforeAssemblyReload += () => { if (!ExpectedEntryReload()) StopAndExport("assembly-reload"); };
            EditorApplication.quitting += () => StopAndExport("editor-quit");
            EditorApplication.playModeStateChanged += state => {
                if (state == PlayModeStateChange.ExitingPlayMode || state == PlayModeStateChange.EnteredEditMode)
                    StopAndExport(state.ToString());
            };
        }
        static long Now() => Stopwatch.GetTimestamp();
        static double Ms(long ticks) => ticks * (1000.0 / Stopwatch.Frequency);
        static bool ExpectedEntryReload()
        {
            // The normal Enter Play domain reload must carry the fresh owned
            // arm to BeforeSceneLoad; later recompilation must retire it.
            if (_active || !EditorApplication.isPlayingOrWillChangePlaymode || !SessionState.GetBool(JourneyKey, false)) return false;
            try {
                string armed = SessionState.GetString(ArmKey, string.Empty);
                return !string.IsNullOrEmpty(armed) && JObject.Parse(armed)["pendingFirstScene"]?.Value<bool>() == true;
            }
            catch { return false; }
        }
        static string ValidOutput(string output)
        {
            string allowed = Path.GetFullPath(Path.Combine(Application.dataPath, "../Library/ConnectedEconomyJourney")) + Path.DirectorySeparatorChar;
            string full = Path.GetFullPath(output ?? string.Empty);
            if (!full.StartsWith(allowed, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(full, Path.GetFullPath(SessionState.GetString(JourneyKey + ".output", string.Empty)), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Startup observation requires the validated owned journey output.");
            return full;
        }
        /// <summary>Called only after the journey has persisted its restoration snapshot, before entering Play.</summary>
        public static void Arm(string output, string runId)
        {
            if (!SessionState.GetBool(JourneyKey, false) || EditorApplication.isPlayingOrWillChangePlaymode || _active)
                throw new InvalidOperationException("Startup observation can only be armed by an owned idle journey.");
            string full = ValidOutput(output);
            if (File.Exists(Path.Combine(full, "startup-coroutines.json")) || File.Exists(Path.Combine(full, "startup-coroutines-prestate.json")))
                throw new InvalidOperationException("Refusing to overwrite earlier startup observations.");
            if (!File.Exists(Path.Combine(full, "restore-snapshot.json")))
                throw new InvalidOperationException("The restoration snapshot must precede startup observation.");
            _last = _attachment = _provenance = null; _output = full; _runId = runId ?? string.Empty;
            Rows.Clear(); LongSpans.Clear(); _origin = 0; _startedUtc = null;
            Array.Clear(PhaseOwners, 0, PhaseOwners.Length);
            _droppedTypes = _longCandidates = _droppedLongSpans = _bookkeepingErrors = _wrapped = 0;
            SessionState.SetString(ArmKey, new JObject { ["output"] = full, ["runId"] = _runId, ["pendingFirstScene"] = true }.ToString());
        }
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        public static void BeginOwnedStartup()
        {
            string armed = SessionState.GetString(ArmKey, string.Empty);
            if (string.IsNullOrEmpty(armed) || !SessionState.GetBool(JourneyKey, false)) return;
            try
            {
                JObject arm = JObject.Parse(armed);
                _output = ValidOutput(arm["output"]?.ToString()); _runId = arm["runId"]?.ToString() ?? string.Empty;
                if (_runId != SessionState.GetString(JourneyKey + ".runId", string.Empty)) throw new InvalidOperationException("Startup observation run identity changed.");
                arm["pendingFirstScene"] = false; SessionState.SetString(ArmKey, arm.ToString());
                _generation++; _origin = Now(); _startedUtc = DateTime.UtcNow.ToString("O"); _callDepth = 0;
                Rows.Clear(); LongSpans.Clear(); _droppedTypes = _longCandidates = _droppedLongSpans = _bookkeepingErrors = _wrapped = 0;
                Array.Clear(PhaseOwners, 0, PhaseOwners.Length);
                _last = _attachment = null; _provenance = Provenance(); _active = true;
                File.WriteAllText(Path.Combine(_output, "startup-coroutines-prestate.json"), Snapshot("ARMED_BEFORE_SCENE", false).ToString());
            }
            catch { StopAndExport("startup-observer-initialization-failed"); }
        }
        public static JObject Attach(string output)
        {
            if (!_active) return new JObject { ["status"] = "NOT_ARMED_BEFORE_SCENE", ["active"] = false };
            if (!string.Equals(ValidOutput(output), _output, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Startup capture ownership changed.");
            if (_attachment == null) _attachment = new JObject { ["utc"] = DateTime.UtcNow.ToString("O"), ["frame"] = Time.frameCount,
                ["observerWallMilliseconds"] = Ms(Now() - _origin), ["wrappedBeforeAttach"] = _wrapped };
            return Snapshot("ATTACHED", false);
        }
        public static void Checkpoint()
        {
            if (!_active) return;
            try { File.WriteAllText(Path.Combine(_output, "startup-coroutines-current.json"), Snapshot("ACTIVE", false).ToString()); }
            catch { _bookkeepingErrors++; }
        }
        public static JObject StopAndExport(string reason)
        {
            // Retire before any JSON/file IO: failures cannot leave ordinary Play observed.
            bool wasActive = _active; _active = false;
            Array.Clear(PhaseOwners, 0, PhaseOwners.Length);
            string armed = string.Empty;
            try { armed = SessionState.GetString(ArmKey, string.Empty); }
            catch { _bookkeepingErrors++; }
            finally { try { SessionState.EraseString(ArmKey); } catch { _bookkeepingErrors++; } }
            if (!wasActive && _last != null) {
                try {
                    // Disabled-domain-reload Play can retain the previous run's
                    // cache. Idempotence is restricted to the same owned run.
                    return SessionState.GetBool(JourneyKey, false)
                        && _runId == SessionState.GetString(JourneyKey + ".runId", string.Empty)
                        && string.Equals(_output, SessionState.GetString(JourneyKey + ".output", string.Empty), StringComparison.OrdinalIgnoreCase)
                        ? _last : null;
                }
                catch { _bookkeepingErrors++; return null; }
            }
            if (!wasActive && string.IsNullOrEmpty(armed)) return null;
            JObject report;
            try
            {
                if (string.IsNullOrEmpty(_output) && !string.IsNullOrEmpty(armed)) {
                    JObject arm = JObject.Parse(armed); _output = ValidOutput(arm["output"]?.ToString()); _runId = arm["runId"]?.ToString();
                }
                report = Snapshot(wasActive ? "CAPTURED" : "ARMED_NOT_STARTED", true);
                report["finishedUtc"] = DateTime.UtcNow.ToString("O"); report["termination"] = reason;
            }
            catch (Exception error) { report = new JObject { ["status"] = "FAIL_OBSERVER_EXPORT", ["active"] = false, ["termination"] = reason, ["error"] = error.Message }; }
            _last = report;
            try { if (!string.IsNullOrEmpty(_output)) File.WriteAllText(Path.Combine(_output, "startup-coroutines.json"), report.ToString()); }
            catch (Exception error) { report["fileExportError"] = error.Message; }
            return report;
        }
        static bool Owned(MonoBehaviour owner)
        {
            RoaGameBootstrap bootstrap = RoaGameBootstrap.Active;
            return bootstrap != null && owner != null && (owner == bootstrap || owner == bootstrap.Loader
                || owner == bootstrap.Interaction || owner == bootstrap.WorldOverview);
        }
        public static IEnumerator WrapIfOwned(MonoBehaviour owner, IEnumerator routine)
        {
            if (!_active || routine == null) return routine;
            try
            {
                if (!Owned(owner)) return routine;
                if (routine is Observed existing && existing.Generation == _generation) return routine;
                return Wrap(owner, routine, 0);
            }
            catch { _bookkeepingErrors++; return routine; }
        }
        /// <summary>Use only around a synchronous call/block, never across yield or await. Warm calls allocate no metadata.</summary>
        public static SynchronousPhaseScope PhaseIfOwned(MonoBehaviour owner, string label, string callIdentity = null)
        {
            if (!_active) return default;
            try {
                if (!Owned(owner) || string.IsNullOrEmpty(label)) return default;
                RoaGameBootstrap bootstrap = RoaGameBootstrap.Active;
                int slot = owner == bootstrap ? 0 : owner == bootstrap.Loader ? 1 : owner == bootstrap.Interaction ? 2 : 3;
                PhaseOwner metadata = PhaseOwners[slot];
                if (metadata == null || !ReferenceEquals(metadata.Owner, owner))
                    PhaseOwners[slot] = metadata = new PhaseOwner { Owner = owner, Type = owner.GetType().FullName, Id = owner.GetEntityId().ToString() };
                if (!metadata.Labels.TryGetValue(label, out Row row)) {
                    if (Rows.Count == MaximumTypes) { _droppedTypes++; return default; }
                    string key = metadata.Type + "#" + metadata.Id + "|SynchronousPhase:" + label;
                    if (!Rows.TryGetValue(key, out row)) Rows.Add(key, row = new Row { Owner = metadata.Type, Iterator = "SynchronousPhase:" + label, PhaseOwnerId = metadata.Id });
                    metadata.Labels.Add(label, row);
                }
                return new SynchronousPhaseScope(row, metadata.Id, callIdentity, _generation, _callDepth, Time.frameCount, Now());
            }
            catch { _bookkeepingErrors++; return default; }
        }
        public readonly struct SynchronousPhaseScope : IDisposable
        {
            readonly Row _row;
            readonly string _owner, _identity;
            readonly int _generation, _depth, _frame;
            readonly long _start;
            internal SynchronousPhaseScope(Row row, string owner, string identity, int generation, int depth, int frame, long start)
            { _row = row; _owner = owner; _identity = identity; _generation = generation; _depth = depth; _frame = frame; _start = start; }
            public void Dispose()
            {
                if (_row == null || !_active || _generation != RoaStartupCoroutineObserver._generation) return;
                try { Record(_row, _owner, 4, _start, Now(), _frame, Time.frameCount, _depth, false, false, _identity); }
                catch { _bookkeepingErrors++; }
            }
        }
        static IEnumerator Wrap(MonoBehaviour owner, IEnumerator routine, int depth)
        {
            string ownerType = owner.GetType().FullName, iteratorType = routine.GetType().FullName;
            string key = ownerType + "|" + iteratorType;
            if (!Rows.TryGetValue(key, out Row row)) {
                if (Rows.Count < MaximumTypes) Rows.Add(key, row = new Row { Owner = ownerType, Iterator = iteratorType });
                else _droppedTypes++;
            }
            _wrapped++; return new Observed(owner, routine, row, owner.GetEntityId().ToString(), _generation, depth);
        }
        sealed class Observed : IEnumerator, IDisposable
        {
            readonly MonoBehaviour _owner;
            readonly IEnumerator _inner;
            readonly Row _row;
            readonly string _ownerId;
            readonly int _depth;
            public readonly int Generation;
            IEnumerator _child;
            IEnumerator _childProxy;
            long _yieldAt;
            string _yieldType;
            bool Live => _active && Generation == _generation;
            public Observed(MonoBehaviour owner, IEnumerator inner, Row row, string ownerId, int generation, int depth)
            { _owner = owner; _inner = inner; _row = row; _ownerId = ownerId; Generation = generation; _depth = depth; }
            public bool MoveNext()
            {
                if (!Live) return _inner.MoveNext();
                long start = Now(); int frame = Time.frameCount, depth = Math.Max(_depth, _callDepth); bool fault = true, more = false;
                if (_yieldAt != 0 && _row != null) {
                    _row.ResumeCalls++; long gap = start - _yieldAt;
                    if (gap > _row.MaximumGapTicks) { _row.MaximumGapTicks = gap; _row.MaximumGapYield = _yieldType; }
                }
                _child = _childProxy = null; _callDepth++;
                try { more = _inner.MoveNext(); fault = false; return more; }
                finally {
                    _callDepth--; long end = Now();
                    SafeRecord(0, start, end, frame, depth, fault, !fault && !more);
                    _yieldAt = !fault && more ? end : 0; _yieldType = null;
                }
            }
            public object Current
            {
                get {
                    if (!Live) return _inner.Current;
                    long start = Now(); int frame = Time.frameCount; bool fault = true; object value;
                    try { value = _inner.Current; fault = false; }
                    finally { SafeRecord(1, start, Now(), frame, _depth, fault, false); }
                    if (!Live) return value;
                    try {
                        _yieldType = value?.GetType().FullName;
                        if (value is IEnumerator nested && !(value is CustomYieldInstruction) && !(value is YieldInstruction) && !(value is AsyncOperation) && !(value is Coroutine)) {
                            if (ReferenceEquals(_child, nested)) return _childProxy;
                            _child = nested;
                            _childProxy = nested is Observed observed && observed.Generation == Generation ? nested : Wrap(_owner, nested, _depth + 1);
                            return _childProxy;
                        }
                    }
                    catch { _bookkeepingErrors++; }
                    return value;
                }
            }
            public void Reset()
            {
                if (!Live) { _inner.Reset(); return; }
                long start = Now(); int frame = Time.frameCount; bool fault = true;
                try { _inner.Reset(); fault = false; }
                finally { SafeRecord(3, start, Now(), frame, _depth, fault, false); }
            }
            public void Dispose()
            {
                if (!(_inner is IDisposable disposable)) return;
                if (!Live) { disposable.Dispose(); return; }
                long start = Now(); int frame = Time.frameCount; bool fault = true;
                try { disposable.Dispose(); fault = false; }
                finally { SafeRecord(2, start, Now(), frame, _depth, fault, false); }
            }
            void SafeRecord(int operation, long start, long end, int frame, int depth, bool fault, bool completed)
            {
                if (!Live) return;
                try { Record(_row, _ownerId, operation, start, end, frame, Time.frameCount, depth, fault, completed); }
                catch { _bookkeepingErrors++; }
            }
        }
        static void Record(Row row, string owner, int operation, long start, long end, int frame, int endFrame, int depth, bool fault, bool completed, string callIdentity = null)
        {
            long ticks = end - start;
            if (row != null) {
                row.Calls[operation]++; row.Ticks[operation] += ticks; if (fault) row.Faults[operation]++;
                if (completed) row.Completed++;
                if (ticks > row.Maximum[operation]) {
                    row.Maximum[operation] = ticks;
                    if (operation == 0) { row.MaximumStart = start; row.MaximumEnd = end; row.MaximumStartFrame = frame; row.MaximumEndFrame = endFrame; }
                    if (operation == 4) { row.PhaseStart = start; row.PhaseEnd = end; row.PhaseStartFrame = frame; row.PhaseEndFrame = endFrame; }
                }
            }
            if (Ms(ticks) <= LongMilliseconds) return;
            _longCandidates++; int replace = -1;
            if (LongSpans.Count == MaximumLongSpans) {
                _droppedLongSpans++; int smallest = 0;
                for (int i = 1; i < LongSpans.Count; i++) if (LongSpans[i].End - LongSpans[i].Start < LongSpans[smallest].End - LongSpans[smallest].Start) smallest = i;
                if (ticks <= LongSpans[smallest].End - LongSpans[smallest].Start) return;
                replace = smallest;
            }
            var span = new Span { Row = row, OwnerId = owner, CallIdentity = callIdentity, Operation = operation, Depth = depth, Start = start, End = end, StartFrame = frame, EndFrame = endFrame };
            if (replace < 0) LongSpans.Add(span); else LongSpans[replace] = span;
        }
        static JObject Snapshot(string status, bool full)
        {
            var report = new JObject { ["schema"] = "roa.startupCoroutineObservation.v1", ["status"] = status, ["active"] = _active,
                ["runId"] = _runId, ["generation"] = _generation, ["startedUtcBeforeScene"] = _startedUtc,
                ["elapsedWallMilliseconds"] = _origin == 0 ? 0 : Ms(Now() - _origin), ["attachment"] = _attachment?.DeepClone(),
                ["maximumTypes"] = MaximumTypes, ["retainedTypes"] = Rows.Count, ["droppedTypeRegistrations"] = _droppedTypes,
                ["maximumLongSpans"] = MaximumLongSpans, ["longSpanThresholdMilliseconds"] = LongMilliseconds,
                ["retainedLongSpans"] = LongSpans.Count, ["longSpanCandidates"] = _longCandidates,
                ["droppedOrEvictedLongSpans"] = _droppedLongSpans, ["wrappedEnumerators"] = _wrapped, ["bookkeepingErrors"] = _bookkeepingErrors,
                ["provenanceBeforeStartup"] = _provenance?.DeepClone(),
                ["limitations"] = "Elapsed inclusive synchronous calls, not CPU; parent/child/phase totals overlap and must not be added. SynchronousPhase uses single using-scope disposal and does not observe whether the original call threw; original exceptions propagate. At most 256 iterator/phase labels share the aggregate cap, and 64 largest steps share the span cap. Yield-resume gaps include intentional waits and external/native work without causal attribution. Manual inner MoveNext loops are included in their observed parent unless explicitly phase-scoped. Four owned StartCoroutine(IEnumerator) entries and selected owned synchronous phases are covered; automatic IEnumerator Start, Task continuations and native callbacks outside these calls are not. Original wait objects and scheduling are retained; no profiler or timeout change." };
            if (!full) return report;
            report["types"] = new JArray(Rows.Values.OrderByDescending(row => Math.Max(row.Maximum[0], row.Maximum[4])).Select(row => {
                var operations = new JObject();
                for (int i = 0; i < Operations.Length; i++) {
                    var operation = new JObject { ["calls"] = row.Calls[i], ["totalElapsedMilliseconds"] = Ms(row.Ticks[i]), ["maximumElapsedMilliseconds"] = Ms(row.Maximum[i]) };
                    if (i < 4) operation["faults"] = row.Faults[i];
                    else operation["faultObservation"] = "Not inferred by IDisposable; original exceptions propagate.";
                    operations[Operations[i]] = operation;
                }
                return new JObject { ["owner"] = row.Owner, ["iterator"] = row.Iterator, ["operations"] = operations, ["completedMoveNext"] = row.Completed,
                    ["maximumMoveNextStartFrame"] = row.MaximumStartFrame, ["maximumMoveNextEndFrame"] = row.MaximumEndFrame,
                    ["maximumMoveNextStartWallMilliseconds"] = row.MaximumStart == 0 ? JValue.CreateNull() : (JToken)Ms(row.MaximumStart - _origin),
                    ["maximumMoveNextEndWallMilliseconds"] = row.MaximumEnd == 0 ? JValue.CreateNull() : (JToken)Ms(row.MaximumEnd - _origin),
                    ["phaseOwnerEntityId"] = row.PhaseOwnerId, ["maximumSynchronousPhaseStartFrame"] = row.PhaseStartFrame, ["maximumSynchronousPhaseEndFrame"] = row.PhaseEndFrame,
                    ["maximumSynchronousPhaseStartWallMilliseconds"] = row.PhaseStart == 0 ? JValue.CreateNull() : (JToken)Ms(row.PhaseStart - _origin),
                    ["maximumSynchronousPhaseEndWallMilliseconds"] = row.PhaseEnd == 0 ? JValue.CreateNull() : (JToken)Ms(row.PhaseEnd - _origin),
                    ["resumeCalls"] = row.ResumeCalls, ["maximumYieldResumeGapMilliseconds"] = Ms(row.MaximumGapTicks), ["maximumGapYieldType"] = row.MaximumGapYield };
            }));
            report["longSpans"] = new JArray(LongSpans.OrderByDescending(span => span.End - span.Start).Select(span => new JObject {
                ["owner"] = span.Row?.Owner, ["iterator"] = span.Row?.Iterator, ["ownerEntityId"] = span.OwnerId, ["callIdentity"] = span.CallIdentity, ["operation"] = Operations[span.Operation],
                ["depth"] = span.Depth, ["startFrame"] = span.StartFrame, ["endFrame"] = span.EndFrame,
                ["startWallMilliseconds"] = Ms(span.Start - _origin), ["endWallMilliseconds"] = Ms(span.End - _origin), ["elapsedMilliseconds"] = Ms(span.End - span.Start) }));
            return report;
        }
        static JObject Provenance()
        {
            string[] files = { "Assets/Scripts/Game/RoaStartupCoroutineObserver.cs", "Assets/Scripts/Game/RoaGameBootstrap.cs", "Assets/Scripts/World/RoaLocationLoader.cs",
                "Assets/Scripts/Game/RoaWorldOverviewCanvas.cs", "Assets/Scripts/Game/RoaInteraction.cs", "Assets/Scripts/World/RoaLocationLoader.Preload.cs", "Assets/Editor/RoaConnectedLoadStallCapture.cs", "Assets/Editor/RoaConnectedEconomyJourney.cs" };
            string project = Path.GetFullPath(Path.Combine(Application.dataPath, "..")); var sources = new JObject();
            foreach (string relative in files) { string path = Path.Combine(project, relative); sources[relative] = File.Exists(path) ? Hash(path) : "MISSING"; }
            var assemblies = new JArray();
            foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies().Where(assembly => assembly.GetName().Name == "Assembly-CSharp" || assembly.GetName().Name == "Assembly-CSharp-Editor")) {
                string path = assembly.Location; assemblies.Add(new JObject { ["name"] = assembly.FullName, ["loadedModuleVersionId"] = assembly.ManifestModule.ModuleVersionId.ToString(), ["path"] = path, ["diskSha256"] = File.Exists(path) ? Hash(path) : "MISSING" });
            }
            return new JObject { ["atUtcBeforeFirstObservedStep"] = DateTime.UtcNow.ToString("O"), ["sourceSha256"] = sources, ["loadedAssemblies"] = assemblies };
        }
        static string Hash(string path)
        { using (var hash = SHA256.Create()) return BitConverter.ToString(hash.ComputeHash(File.ReadAllBytes(path))).Replace("-", string.Empty).ToLowerInvariant(); }
    }
}
#endif
