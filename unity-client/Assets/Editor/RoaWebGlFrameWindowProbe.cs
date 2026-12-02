#if UNITY_EDITOR || FRAME_DISTRIBUTION_DRAFT_RUNNER
using System;
using RealmOfAshes.Game;
#if UNITY_EDITOR
using System.IO;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
#endif

namespace RealmOfAshes.EditorTools
{
    public static class RoaWebGlFrameWindowProbe
    {
        public readonly struct BehaviorResult
        {
            public readonly int Cases;
            public readonly bool AllocationCounterAvailable;
            public readonly long AllocatedBytes;
            public readonly string[] CaseNames;
            public BehaviorResult(bool allocationCounterAvailable, long allocatedBytes)
            {
                Cases = 8; AllocationCounterAvailable = allocationCounterAvailable; AllocatedBytes = allocatedBytes;
                CaseNames = new[] { "legacy-aggregate-and-constructor", "known-rank-mixture", "pooled-count-ranks",
                    "strict-thresholds-and-bin-edges", "reset-invalid-clock-and-export-lifetime", "unclamped-tail-and-big-lag",
                    "counter-and-merged-sum-overflow", "bounded-hot-loop-zero-allocation" };
            }
        }

        static void Need(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }

        static RoaWebGlFrameWindow.Snapshot Steady(RoaWebGlFrameWindow window, double start)
        {
            Need(!window.Sample(start, out _), "First sample included time before the measurement.");
            RoaWebGlFrameWindow.Snapshot sample = default;
            for (int i = 1; i <= 128; i++)
                Need(window.Sample(start + i / 64d, out sample) == (i == 128), "Steady window boundary changed.");
            return sample;
        }

        static RoaWebGlFrameWindow.Snapshot Mixed(RoaWebGlFrameWindow window)
        {
            Need(!window.Sample(0, out _), "Mixed sequence anchor emitted.");
            double now = 0;
            RoaWebGlFrameWindow.Snapshot sample = default;
            for (int i = 0; i < 100; i++)
            {
                now += i < 92 ? 1d / 64 : i < 98 ? 1d / 32 : i == 98 ? 1d / 8 : 1d / 4;
                Need(window.Sample(now, out sample) == (i == 99), "Mixed sequence boundary changed.");
            }
            return sample;
        }

        static void CopyAndCount(RoaWebGlFrameWindow window, in RoaWebGlFrameWindow.Snapshot sample, int[] counts)
        {
            Need(window.TryCopyHistogram(sample, counts), "Current histogram export unavailable.");
            int sum = 0;
            for (int i = 0; i < counts.Length; i++) { Need(counts[i] >= 0, "Negative histogram count."); sum += counts[i]; }
            Need(sum == sample.Frames && sample.DistributionCount == sample.Frames && sample.TailCount == counts[2000],
                "Histogram count did not match covered intervals.");
        }

        static void Legacy()
        {
            var window = new RoaWebGlFrameWindow();
            var sample = Steady(window, 10);
            Need(sample.Frames == 128 && sample.Seconds == 2 && sample.Fps == 64 && sample.MaximumFrameMilliseconds == 15.625
                && sample.Over33 == 0 && sample.Over50 == 0 && sample.Over100 == 0, "Known 64FPS frame sequence was measured incorrectly.");
            Need(sample.StartSeconds == 10 && sample.EndSeconds == 12 && sample.P95LowerMs == 15.5 && sample.P95UpperMs == 16
                && sample.P99LowerMs == 15.5 && sample.P99UpperMs == 16, "Steady percentile bounds or clock coverage wrong.");
            var counts = new int[2001]; CopyAndCount(window, sample, counts);
            Need(counts[31] == 128, "Steady sequence occupied wrong bin.");
            Need(window.Sample(14, out sample) && sample.Frames == 1 && sample.Seconds == 2 && sample.MaximumFrameMilliseconds == 2000
                && sample.Over33 == 1 && sample.Over50 == 1 && sample.Over100 == 1, "Long frame was clamped or excluded.");
            window.Reset(); Need(!window.Sample(100, out _), "Reset included the inactive gap.");
            Need(!window.Sample(99, out _) && !window.Sample(double.NaN, out _) && !window.Sample(double.PositiveInfinity, out _), "Invalid clock emitted a sample.");
            Need(!window.Sample(200, out _) && window.Sample(202, out sample) && sample.Frames == 1 && sample.Fps == .5,
                "Invalid clock did not restart the measurement cleanly.");
            var legacy = new RoaWebGlFrameWindow.Snapshot(128, 2, .015625, 0, 0, 0);
            Need(legacy.Fps == 64 && legacy.MaximumFrameMilliseconds == 15.625 && !legacy.DistributionValid
                && !window.TryCopyHistogram(legacy, counts), "Existing aggregate-only constructor contract changed.");
        }

        static void KnownRanks()
        {
            var window = new RoaWebGlFrameWindow(); var sample = Mixed(window);
            Need(sample.Frames == 100 && sample.Seconds == 2 && sample.Fps == 50 && sample.MaximumFrameMilliseconds == 250
                && sample.Over33 == 2 && sample.Over50 == 2 && sample.Over100 == 2, "Independent mixed aggregate oracle failed.");
            Need(sample.P95LowerMs == 31 && sample.P95UpperMs == 31.5 && sample.P99LowerMs == 125 && sample.P99UpperMs == 125.5,
                "Independent mixed nearest-rank oracle failed (ranks95=31.25ms,99=125ms).");
            var counts = new int[2001]; CopyAndCount(window, sample, counts);
            Need(counts[31] == 92 && counts[62] == 6 && counts[250] == 1 && counts[500] == 1 && sample.TailCount == 0,
                "Mixed histogram counts incorrect.");
        }

        static void PooledCounts()
        {
            var window = new RoaWebGlFrameWindow(); var counts = new int[2001]; var pooled = new long[2001];
            var mixed = Mixed(window); CopyAndCount(window, mixed, counts);
            for (int i = 0; i < counts.Length; i++) pooled[i] = counts[i];
            window.Reset(); var steady = Steady(window, 100); CopyAndCount(window, steady, counts);
            for (int i = 0; i < counts.Length; i++) pooled[i] += counts[i];
            Need(RoaWebGlFrameWindow.TryGetPercentileBounds(pooled, 228, 250, 95, out var lo95, out var hi95)
                && lo95 == 15.5 && hi95 == 16, "Pooled p95 must contain independently sorted rank217=15.625ms.");
            Need(RoaWebGlFrameWindow.TryGetPercentileBounds(pooled, 228, 250, 99, out var lo99, out var hi99)
                && lo99 == 31 && hi99 == 31.5, "Pooled p99 must contain independently sorted rank226=31.25ms.");
            Need((mixed.P95LowerMs + steady.P95LowerMs) / 2 != lo95 && (mixed.P99LowerMs + steady.P99LowerMs) / 2 != lo99,
                "Fixture failed to distinguish pooled ranks from averaging window percentiles.");
            Need((mixed.Frames + steady.Frames) / (mixed.Seconds + steady.Seconds) == 57,
                "Pooled weighted FPS oracle incorrect.");
        }

        static void Thresholds()
        {
            double[] firstDeltas = { 1d / 30, .05, .1, 1d / 30 + 1e-9, .05 + 1e-9, .1 + 1e-9 };
            int[] over33 = { 1, 2, 2, 2, 2, 2 }, over50 = { 1, 1, 2, 1, 2, 2 }, over100 = { 1, 1, 1, 1, 1, 2 };
            var window = new RoaWebGlFrameWindow();
            for (int i = 0; i < firstDeltas.Length; i++)
            {
                window.Reset(); Need(!window.Sample(0, out _) && !window.Sample(firstDeltas[i], out _), "Threshold fixture emitted too early.");
                Need(window.Sample(2, out var sample) && sample.Frames == 2 && sample.Over33 == over33[i]
                    && sample.Over50 == over50[i] && sample.Over100 == over100[i], "Strict threshold equality/just-above behavior changed.");
            }
            double[] binDeltas = { .0005 - 1e-9, .0005, .0005 + 1e-9, 1 - 1e-9, 1 };
            int[] bins = { 0, 1, 1, 1999, 2000 }; var counts = new int[2001];
            for (int i = 0; i < binDeltas.Length; i++)
            {
                window.Reset(); window.Sample(0, out _); window.Sample(binDeltas[i], out _);
                Need(window.Sample(2, out var sample), "Bin edge fixture did not emit."); CopyAndCount(window, sample, counts);
                Need(counts[bins[i]] == (bins[i] == 2000 ? 2 : 1), "Histogram half-open bin edge or tail boundary changed.");
            }
        }

        static void ResetAndLifetime()
        {
            var window = new RoaWebGlFrameWindow(); var counts = new int[2001]; var old = Steady(window, 0);
            Need(!window.Sample(2 + 1d / 64, out _), "Partial next window emitted."); CopyAndCount(window, old, counts);
            Need(counts[31] == 128, "Active writes contaminated completed histogram.");
            RoaWebGlFrameWindow.Snapshot next = default;
            for (int i = 2; i <= 128; i++) Need(window.Sample(2 + i / 64d, out next) == (i == 128), "Second window boundary changed.");
            counts[0] = 12345;
            Need(!window.TryCopyHistogram(old, counts) && counts[0] == 12345 && old.Frames == 128 && old.P95LowerMs == 15.5,
                "Expired export silently replaced counts or changed immutable scalars.");
            CopyAndCount(window, next, counts);
            var other = new RoaWebGlFrameWindow(); var foreign = Steady(other, 0);
            Need(!window.TryCopyHistogram(foreign, counts), "Foreign owner token was accepted.");
            window.Reset(); Need(!window.TryCopyHistogram(next, counts), "Reset left old counts exportable.");
            var afterReset = Steady(window, 100);
            Need(afterReset.Sequence > next.Sequence && !window.TryCopyHistogram(next, counts), "Reset reused old token identity.");
            double[] invalid = { double.NaN, double.PositiveInfinity, double.NegativeInfinity, -1 };
            foreach (double bad in invalid)
            {
                Need(!window.Sample(bad, out _) && !window.TryCopyHistogram(afterReset, counts), "Invalid time emitted/preserved old export.");
                Need(!window.Sample(200, out _) && window.Sample(202, out var recovered) && recovered.Frames == 1 && recovered.TailCount == 1,
                    "Invalid time failed to restart without fake zero frames.");
            }
            foreach (double restart in new[] { 10 + 1d / 64, 9d })
            {
                window.Reset(); window.Sample(10, out _); window.Sample(10 + 1d / 64, out _);
                Need(!window.Sample(restart, out _) && window.Sample(restart + 2, out var recovered)
                    && recovered.Frames == 1 && recovered.Seconds == 2, "Equal/backward time did not become a clean anchor.");
            }
            window.Reset(); var clean = Steady(window, 300); CopyAndCount(window, clean, counts);
            Need(clean.TailCount == 0 && counts[31] == 128 && counts[2000] == 0, "Reset retained stale tail counts.");
        }

        static void BigLag()
        {
            var window = new RoaWebGlFrameWindow(); var counts = new int[2001];
            foreach (double elapsed in new[] { 2d, 12345d, double.MaxValue })
            {
                window.Reset(); window.Sample(0, out _);
                Need(window.Sample(elapsed, out var sample) && sample.Frames == 1 && sample.Seconds == elapsed
                    && sample.Over33 == 1 && sample.Over50 == 1 && sample.Over100 == 1 && sample.TailCount == 1,
                    "Big lag was clamped/excluded or overflowed bin indexing.");
                CopyAndCount(window, sample, counts);
                Need(counts[2000] == 1 && sample.P95LowerMs == 1000 && sample.P99LowerMs == 1000
                    && sample.P95UpperMs == elapsed * 1000 && sample.P99UpperMs == sample.MaximumFrameMilliseconds,
                    "Tail uncertainty was hidden or maximum was clamped.");
                if (elapsed == double.MaxValue) Need(double.IsPositiveInfinity(sample.P99UpperMs), "Extreme conversion must stay honestly unbounded.");
            }
        }

        static void Overflow()
        {
            // Editor probes compile into a separate assembly. Keep the reduced-limit
            // constructor internal; reflection is used only in this setup, outside HotLoop.
            var constructor = typeof(RoaWebGlFrameWindow).GetConstructor(
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic,
                null, new[] { typeof(int) }, null);
            Need(constructor != null, "Reduced-limit constructor is unavailable for the overflow fixture.");
            var window = (RoaWebGlFrameWindow)constructor.Invoke(new object[] { 2 }); var counts = new int[2001];
            window.Sample(0, out _); Need(window.Sample(2, out var old), "Overflow fixture baseline missing.");
            CopyAndCount(window, old, counts);
            Need(!window.Sample(2.01, out _) && !window.Sample(2.02, out _) && !window.Sample(2.03, out _)
                && window.LastFault == RoaWebGlFrameWindow.WindowFault.CounterOverflow, "Counter overflow was not explicit/fail-closed.");
            counts[0] = 987;
            Need(!window.TryCopyHistogram(old, counts) && counts[0] == 987, "Overflow preserved a stale export.");
            Need(!window.Sample(10, out _) && window.Sample(12, out var recovered) && recovered.Frames == 1
                && recovered.Sequence > old.Sequence && window.LastFault == RoaWebGlFrameWindow.WindowFault.None,
                "Overflow did not recover cleanly.");
            var merged = new long[2001]; merged[31] = long.MaxValue;
            Need(RoaWebGlFrameWindow.TryGetPercentileBounds(merged, long.MaxValue, 16, 99, out var lo, out var hi) && lo == 15.5 && hi == 16,
                "Nearest-rank arithmetic overflowed at long.MaxValue.");
            merged[32] = 1;
            Need(!RoaWebGlFrameWindow.TryGetPercentileBounds(merged, long.MaxValue, 17, 95, out _, out _), "Merged count sum wrapped silently.");
            Array.Clear(merged, 0, merged.Length); merged[31] = -1;
            Need(!RoaWebGlFrameWindow.TryGetPercentileBounds(merged, 1, 16, 95, out _, out _), "Negative merged counts accepted.");
            merged[31] = 2;
            Need(!RoaWebGlFrameWindow.TryGetPercentileBounds(merged, 1, 16, 95, out _, out _)
                && !RoaWebGlFrameWindow.TryGetPercentileBounds(merged, 2, 1, 95, out _, out _), "Mismatched count or impossible maximum accepted.");
        }

        static void HotLoop(RoaWebGlFrameWindow window, int[] counts, int windows)
        {
            window.Reset();
            for (int i = 0; i < 10000; i++) window.Reset(); // Mirrors repeatedly disabled/unfocused InputProbe.
            window.Sample(0, out _);
            double now = 0;
            for (int w = 0; w < windows; w++)
            {
                RoaWebGlFrameWindow.Snapshot sample = default;
                for (int i = 1; i <= 128; i++) { now += 1d / 64; Need(window.Sample(now, out sample) == (i == 128), "Hot-loop window boundary changed."); }
                CopyAndCount(window, sample, counts);
                Need(counts[31] == 128 && sample.TailCount == 0, "Long-run histogram accumulated across windows.");
                if ((w & 15) == 15)
                {
                    window.Reset(); Need(!window.TryCopyHistogram(sample, counts), "Hot-loop reset export still live.");
                    Need(!window.Sample(now, out _), "Hot-loop reset included excluded interval.");
                }
            }
        }

        static void Allocations(out bool available, out long allocated)
        {
            available = false; allocated = -1;
            var window = new RoaWebGlFrameWindow(); var counts = new int[2001];
            HotLoop(window, counts, 64); // Warm JIT and all branches used in the measured loop.
            try
            {
                long beforeDetection = GC.GetAllocatedBytesForCurrentThread(); var detection = new byte[1024];
                long afterDetection = GC.GetAllocatedBytesForCurrentThread(); GC.KeepAlive(detection);
                available = afterDetection > beforeDetection;
                if (!available) return;
                long before = GC.GetAllocatedBytesForCurrentThread();
                HotLoop(window, counts, 1024);
                allocated = GC.GetAllocatedBytesForCurrentThread() - before;
                Need(allocated == 0, "Sample/reset/copy loop allocated managed memory after warmup.");
            }
            catch (NotSupportedException) { available = false; allocated = -1; }
        }

        // Same behavior code is used by the draft pure.NET runner and the eventual Editor entrypoint.
        public static BehaviorResult VerifyBehavior()
        {
            Legacy(); KnownRanks(); PooledCounts(); Thresholds(); ResetAndLifetime(); BigLag(); Overflow();
            Allocations(out bool available, out long allocated);
            return new BehaviorResult(available, allocated);
        }

#if UNITY_EDITOR
        public static JObject Verify()
        {
            var result = VerifyBehavior();
            return new JObject { ["status"] = "PASS_FRAME_WINDOW_BEHAVIOUR", ["cases"] = result.Cases,
                ["caseNames"] = new JArray(result.CaseNames), ["allocationCounterAvailable"] = result.AllocationCounterAvailable,
                ["sampleResetCopyAllocatedBytesAfterWarmup"] = result.AllocatedBytes,
                ["actualBrowserFPSMeasured"] = false, ["GPUFrameTimingMeasured"] = false };
        }
        [MenuItem("Realm of Ashes/Check WebGL frame diagnostics")]
        public static void Run()
        {
            try
            {
                var report = Verify(); Directory.CreateDirectory("Logs/game-quality-goal");
                File.WriteAllText("Logs/game-quality-goal/webgl-frame-window-probe.json", report.ToString());
                Debug.Log("[ROA] " + report.ToString()); if (Application.isBatchMode) EditorApplication.Exit(0);
            }
            catch (Exception error) { Debug.LogException(error); if (Application.isBatchMode) EditorApplication.Exit(1); else throw; }
        }
#endif
    }
}
#endif
