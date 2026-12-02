#if UNITY_EDITOR
using System;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using UnityEditor;
using UnityEngine;
using Stopwatch = System.Diagnostics.Stopwatch;

namespace RealmOfAshes.Game
{
    /// <summary>Small, explicitly owned transition-probe trace. Absent from Player builds.</summary>
    [InitializeOnLoad]
    public static class RoaTransitionPhaseTrace
    {
        const int Capacity = 128;
        struct Entry
        {
            public string Owner, Label, Location;
            public long Start, End;
            public int StartFrame, EndFrame;
        }
        static Entry[] entries;
        static RoaGameBootstrap bootstrap;
        static RoaLocationLoader loader;
        static int count, dropped, generation;
        static long origin;
        static bool active;
        static Func<float, float, object> beforeDefaultGround;
        static Action<object, long, long> afterDefaultGround;
        static bool roofEnabled;
        static RoaRoofCutaway roofOwner;
        static RoofObservation[] roofRows;
        static RoofObservation roofCurrent, roofPendingUpdate;
        static int roofBuildCount, roofDropped;
        public enum RoofMetric { Clear, GroundRegistration, AuthoredEnumeration, MaterialPreparation,
            EnvironmentCollection, EnvironmentClassification, OpacityUpdate, BuildLog, RoofRegistration, Count }
        public enum RoofCounter { AuthoredRows, AuthoredRootsScanned, AuthoredRendererVisits,
            GroundRootsScanned, GroundRendererVisits, RoofGroupsCleared, RoofGroupsRegistered,
            MaterialSlots, OpaqueMaterialsCreated, FallbackMaterialsCreated,
            EnvironmentCollected, EnvironmentVisited, NewlyExamined, EnvironmentAccepted,
            UnfocusedUpdates, Refreshes, RoofBoundsTests, EnvironmentBoundsCandidates, Activated, Count }
        internal sealed class RoofObservation
        {
            public string Location, Pass;
            public bool Started, Completed;
            public int StartFrame, EndFrame;
            public long TotalTicks;
            public readonly long[] Ticks = new long[(int)RoofMetric.Count];
            public readonly int[] Calls = new int[(int)RoofMetric.Count];
            public readonly int[] Counters = new int[(int)RoofCounter.Count];
        }

        static RoaTransitionPhaseTrace()
        {
            AssemblyReloadEvents.beforeAssemblyReload += Stop;
            EditorApplication.quitting += Stop;
            EditorApplication.playModeStateChanged += state =>
            {
                if (state == PlayModeStateChange.ExitingPlayMode || state == PlayModeStateChange.EnteredEditMode) Stop();
            };
        }

        public static void Begin(RoaGameBootstrap ownedBootstrap, RoaLocationLoader ownedLoader)
        {
            if (!Application.isPlaying || !SessionState.GetBool("Roa.SeamlessTransitionProbe", false)
                || ownedBootstrap == null || ownedLoader == null || !ReferenceEquals(ownedBootstrap.Loader, ownedLoader) || active)
                throw new InvalidOperationException("Transition trace requires an idle trace and the current owned Play probe facade/loader.");
            bootstrap = ownedBootstrap; loader = ownedLoader;
            entries = new Entry[Capacity]; count = dropped = 0;
            roofEnabled = Environment.GetEnvironmentVariable("ROA_SEAMLESS_ROOF_ATTRIBUTION") == "1";
            roofOwner = roofEnabled ? ownedBootstrap.RoofCutaway : null;
            roofBuildCount = roofDropped = 0; roofCurrent = roofPendingUpdate = null;
            // Two transitions, each with a Build and its first real LateUpdate.
            // Allocate reporting storage before any measured Build. No scene refs in rows.
            roofRows = roofEnabled ? new[] {
                new RoofObservation { Pass = "Build" }, new RoofObservation { Pass = "FirstLateUpdate" },
                new RoofObservation { Pass = "Build" }, new RoofObservation { Pass = "FirstLateUpdate" }
            } : null;
            generation++; origin = Stopwatch.GetTimestamp(); active = true;
        }

        public static void Stop()
        {
            active = false; beforeDefaultGround = null; afterDefaultGround = null;
            bootstrap = null; loader = null;
            roofOwner = null; roofCurrent = roofPendingUpdate = null;
            // Keep only numeric/string rows for the existing post-Stop Snapshot.
        }

        // Passive editor observation only: no callback can replace the height query.
        public static void ObserveDefaultGround(RoaGameBootstrap owner,
            Func<float, float, object> before, Action<object, long, long> after)
        {
            if (!active || !ReferenceEquals(owner, bootstrap) || before == null || after == null
                || beforeDefaultGround != null || afterDefaultGround != null)
                throw new InvalidOperationException("Default-ground observation requires the current owned trace.");
            beforeDefaultGround = before; afterDefaultGround = after;
        }
        public static object BeforeDefaultGround(RoaGameBootstrap owner, float x, float z)
            => active && ReferenceEquals(owner, bootstrap) ? beforeDefaultGround?.Invoke(x, z) : null;
        public static void AfterDefaultGround(RoaGameBootstrap owner, object observation, long start, long end)
        {
            if (observation != null && active && ReferenceEquals(owner, bootstrap))
                afterDefaultGround?.Invoke(observation, start, end);
        }

        static bool OwnsRoof(RoaRoofCutaway owner) => active && roofEnabled && ReferenceEquals(owner, roofOwner);
        public static RoofPassScope BeginRoofBuild(RoaRoofCutaway owner, string location)
        {
            if (!OwnsRoof(owner)) return default;
            if (roofBuildCount == 2 || roofCurrent != null) { roofDropped++; return default; }
            int index = roofBuildCount++ * 2;
            roofCurrent = roofRows[index]; roofPendingUpdate = roofRows[index + 1];
            roofCurrent.Location = roofPendingUpdate.Location = location;
            return new RoofPassScope(roofCurrent, generation);
        }
        public static RoofPassScope BeginRoofUpdate(RoaRoofCutaway owner)
        {
            if (!OwnsRoof(owner) || roofPendingUpdate == null || roofCurrent != null) return default;
            roofCurrent = roofPendingUpdate; roofPendingUpdate = null;
            return new RoofPassScope(roofCurrent, generation);
        }
        public static void CompleteRoofPass(RoaRoofCutaway owner)
        { if (OwnsRoof(owner) && roofCurrent != null) roofCurrent.Completed = true; }
        public static RoofMetricScope MeasureRoof(RoaRoofCutaway owner, RoofMetric metric)
            => OwnsRoof(owner) && roofCurrent != null ? new RoofMetricScope(roofCurrent, metric, generation) : default;
        public static void CountRoof(RoaRoofCutaway owner, RoofCounter counter, int amount = 1)
        { if (OwnsRoof(owner) && roofCurrent != null) roofCurrent.Counters[(int)counter] += amount; }

        public readonly struct RoofPassScope : IDisposable
        {
            readonly RoofObservation row;
            readonly long start;
            readonly int run;
            internal RoofPassScope(RoofObservation row, int run)
            {
                this.row = row; this.run = run;
                row.Started = true; row.StartFrame = Time.frameCount;
                start = Stopwatch.GetTimestamp();
            }
            public void Dispose()
            {
                if (row == null || !active || run != generation || !ReferenceEquals(roofCurrent, row)) return;
                long end = Stopwatch.GetTimestamp();
                row.TotalTicks = end - start; row.EndFrame = Time.frameCount; roofCurrent = null;
            }
        }
        public readonly struct RoofMetricScope : IDisposable
        {
            readonly RoofObservation row;
            readonly RoofMetric metric;
            readonly long start;
            readonly int run;
            internal RoofMetricScope(RoofObservation row, RoofMetric metric, int run)
            { this.row = row; this.metric = metric; this.run = run; start = Stopwatch.GetTimestamp(); }
            public void Dispose()
            {
                if (row == null || !active || run != generation) return;
                long end = Stopwatch.GetTimestamp();
                row.Ticks[(int)metric] += end - start; row.Calls[(int)metric]++;
            }
        }
        static JObject RoofSnapshot()
        {
            var rows = new JArray(); double scale = 1000d / Stopwatch.Frequency;
            for (int i = 0; roofRows != null && i < roofBuildCount * 2; i++)
            {
                var row = roofRows[i]; var phases = new JArray(); var counters = new JObject();
                for (int m = 0; m < (int)RoofMetric.Count; m++)
                    if (row.Calls[m] > 0) phases.Add(new JObject { ["phase"] = ((RoofMetric)m).ToString(),
                        ["calls"] = row.Calls[m], ["inclusiveElapsedMs"] = row.Ticks[m] * scale });
                for (int c = 0; c < (int)RoofCounter.Count; c++) counters[((RoofCounter)c).ToString()] = row.Counters[c];
                rows.Add(new JObject { ["transition"] = i / 2, ["location"] = row.Location, ["pass"] = row.Pass,
                    ["started"] = row.Started, ["completed"] = row.Completed,
                    ["startFrame"] = row.StartFrame, ["endFrame"] = row.EndFrame,
                    ["inclusiveElapsedMs"] = row.Started ? (JToken)(row.TotalTicks * scale) : JValue.CreateNull(),
                    ["phases"] = phases, ["counters"] = counters });
            }
            return new JObject { ["enabled"] = roofEnabled, ["builds"] = roofBuildCount,
                ["droppedBuilds"] = roofDropped, ["rows"] = rows,
                ["limitations"] = "Editor wall time with instrumentation overhead; not CPU/GPU/FPS. Phases nest: AuthoredEnumeration includes RoofRegistration; OpacityUpdate includes first-use MaterialPreparation. RoofRegistration stores original renderer/material references and bounds without copies. MaterialPreparation now measures actual first-fade owned copies/fallback preparation, not the former eager AddRoof span; do not compare these as identical boundaries. Totals include nested phases/counters. No extra queries, hierarchy walks, material reads/copies or manual updates. Counter reads are from already visited objects/lists. FirstLateUpdate is the first real invocation, even if unfocused or before a refresh; missing rows are not zero-cost results. The baseline inactive-camera scenario does not configure RoofCutaway's camera: its UnfocusedUpdates=1 does not measure active-refresh cost. The separate configured-camera scenario must prove a natural completed FirstLateUpdate with UnfocusedUpdates=0 and Refreshes=1. Opaque/Fallback counts are successful constructors/preparations, not allocated native bytes. No overhead subtraction or artificial benchmark." };
        }

        // Synchronous scopes only: never span a yield/await. No warm-call allocation.
        public static Phase Measure(MonoBehaviour owner, string label, string location = null)
        {
            if (!active) return default;
            string kind = ReferenceEquals(owner, bootstrap) ? "bootstrap" : ReferenceEquals(owner, loader) ? "loader" : null;
            return kind == null ? default : new Phase(kind, label, location, generation, Time.frameCount, Stopwatch.GetTimestamp());
        }

        public readonly struct Phase : IDisposable
        {
            readonly string owner, label, location;
            readonly int run, frame;
            readonly long start;
            internal Phase(string owner, string label, string location, int run, int frame, long start)
            { this.owner = owner; this.label = label; this.location = location; this.run = run; this.frame = frame; this.start = start; }
            public void Dispose()
            {
                if (owner == null || !active || run != generation) return;
                long end = Stopwatch.GetTimestamp();
                if (count == Capacity) { dropped++; return; }
                entries[count++] = new Entry { Owner = owner, Label = label, Location = location,
                    Start = start, End = end, StartFrame = frame, EndFrame = Time.frameCount };
            }
        }

        public static JObject Snapshot()
        {
            var rows = new JArray(); double milliseconds = 1000d / Stopwatch.Frequency;
            for (int i = 0; i < count; i++)
            {
                Entry entry = entries[i];
                rows.Add(new JObject { ["owner"] = entry.Owner, ["phase"] = entry.Label, ["location"] = entry.Location,
                    ["startFrame"] = entry.StartFrame, ["endFrame"] = entry.EndFrame,
                    ["startWallMs"] = (entry.Start - origin) * milliseconds, ["endWallMs"] = (entry.End - origin) * milliseconds,
                    ["elapsedWallMs"] = (entry.End - entry.Start) * milliseconds });
            }
            return new JObject { ["schema"] = "roa.ownedTransitionPhaseTrace.v1", ["active"] = active,
                ["generation"] = generation, ["capacity"] = Capacity, ["droppedSpans"] = dropped, ["spans"] = rows,
                ["roofAttribution"] = RoofSnapshot(),
                ["limitations"] = "Inclusive synchronous elapsed wall time, not CPU/GPU/FPS. Nested spans overlap; do not sum parent and child. Scope disposal also runs on exceptions and does not imply successful completion. Only the explicitly registered synthetic probe facade and loader are observed; null gameplay systems remain absent. Snapshot JSON allocation occurs outside measured adoption." };
        }
    }
}
#endif
