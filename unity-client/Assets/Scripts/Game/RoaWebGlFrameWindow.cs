using System;

namespace RealmOfAshes.Game
{
    /// <summary>Unity Update intervals measured with an unclamped monotonic clock, not browser RAF or GPU timings.</summary>
    public sealed class RoaWebGlFrameWindow
    {
        public const int HistogramBinCount = 2001;
        public const int HistogramTailBin = 2000;
        public const double HistogramBinMilliseconds = .5;
        public const string HistogramSchema = "linear-0p5ms-1000ms-tail-v1";

        public enum WindowFault { None, CounterOverflow, SequenceOverflow }

        public readonly struct Snapshot
        {
            public readonly int Frames, Over33, Over50, Over100;
            public readonly double Seconds, MaximumFrameMilliseconds;
            public double Fps => Frames / Seconds;
            public readonly double StartSeconds, EndSeconds;
            public readonly long Sequence;
            public readonly bool DistributionValid;
            public readonly int DistributionCount, TailCount;
            public readonly double P95LowerMs, P95UpperMs, P99LowerMs, P99UpperMs;
            internal readonly RoaWebGlFrameWindow Owner;

            // Preserve existing callers. An aggregate-only Snapshot has no exportable histogram.
            public Snapshot(int frames, double seconds, double maximum, int over33, int over50, int over100)
                : this(frames, seconds, maximum, over33, over50, over100, null, 0,
                    double.NaN, double.NaN, 0, double.NaN, double.NaN, double.NaN, double.NaN) { }

            internal Snapshot(int frames, double seconds, double maximum, int over33, int over50, int over100,
                RoaWebGlFrameWindow owner, long sequence, double start, double end, int tail,
                double p95Lower, double p95Upper, double p99Lower, double p99Upper)
            {
                Frames = frames; Seconds = seconds; MaximumFrameMilliseconds = maximum * 1000;
                Over33 = over33; Over50 = over50; Over100 = over100;
                Owner = owner; Sequence = sequence; StartSeconds = start; EndSeconds = end;
                DistributionValid = owner != null; DistributionCount = owner != null ? frames : 0; TailCount = tail;
                P95LowerMs = p95Lower; P95UpperMs = p95Upper; P99LowerMs = p99Lower; P99UpperMs = p99Upper;
            }
        }

        // Two arrays for the entire instance lifetime; a completed export never aliases active counts.
        int[] _activeHistogram = new int[HistogramBinCount];
        int[] _completedHistogram = new int[HistogramBinCount];
        readonly int _counterLimit;
        bool _started, _hasCompleted;
        double _start, _previous, _maximum;
        int _frames, _over33, _over50, _over100;
        long _sequence, _completedSequence;
        public WindowFault LastFault { get; private set; }

        public RoaWebGlFrameWindow() : this(int.MaxValue) { }

        // Reduced limit makes the real overflow branch behavior-testable without billions of calls.
        internal RoaWebGlFrameWindow(int counterLimit)
        {
            if (counterLimit < 1) throw new ArgumentOutOfRangeException(nameof(counterLimit));
            _counterLimit = counterLimit;
        }

        public void Reset()
        {
            // InputProbe calls Reset on EVERY inactive/disabled Update. Only clear dirty buffers;
            // repeated idle resets are O(1), while still invalidating every completed export token.
            if (_frames != 0) Array.Clear(_activeHistogram, 0, HistogramBinCount);
            if (_hasCompleted) Array.Clear(_completedHistogram, 0, HistogramBinCount);
            _started = false; _start = _previous = _maximum = 0;
            _frames = _over33 = _over50 = _over100 = 0;
            _hasCompleted = false; _completedSequence = 0; LastFault = WindowFault.None;
            // Sequence is deliberately not reused after reset.
        }

        bool Fail(WindowFault fault)
        {
            Reset(); LastFault = fault;
            return false;
        }

        public bool Sample(double now, out Snapshot sample)
        {
            sample = default;
            if (double.IsNaN(now) || double.IsInfinity(now) || now < 0) { Reset(); return false; }
            if (!_started || now <= _previous)
            { Reset(); _started = true; _start = _previous = now; return false; }
            double delta = now - _previous;
            // Branch before conversion: even a huge finite delta cannot overflow an integer bin index.
            int bin = delta >= 1 ? HistogramTailBin : Math.Min(HistogramTailBin - 1, (int)(delta * 2000));
            if (_frames >= _counterLimit || _activeHistogram[bin] >= _counterLimit)
                return Fail(WindowFault.CounterOverflow);
            _previous = now; _frames++; _maximum = Math.Max(_maximum, delta); _activeHistogram[bin]++;
            if (delta > 1d / 30d) _over33++;
            if (delta > .05) _over50++;
            if (delta > .1) _over100++;
            double elapsed = now - _start;
            if (elapsed < 2) return false;
            if (_sequence == long.MaxValue) return Fail(WindowFault.SequenceOverflow);

            WindowBounds(_activeHistogram, _frames, _maximum * 1000, 95, out double p95Lower, out double p95Upper);
            WindowBounds(_activeHistogram, _frames, _maximum * 1000, 99, out double p99Lower, out double p99Upper);
            long sequence = ++_sequence;
            sample = new Snapshot(_frames, elapsed, _maximum, _over33, _over50, _over100, this, sequence,
                _start, now, _activeHistogram[HistogramTailBin], p95Lower, p95Upper, p99Lower, p99Upper);
            var recycle = _completedHistogram; _completedHistogram = _activeHistogram; _activeHistogram = recycle;
            Array.Clear(_activeHistogram, 0, HistogramBinCount);
            _completedSequence = sequence; _hasCompleted = true; LastFault = WindowFault.None;
            _start = now; _frames = _over33 = _over50 = _over100 = 0; _maximum = 0;
            return true;
        }

        /// <summary>
        /// Copy synchronously after emission. Valid until the next emission or Reset/invalid clock/overflow.
        /// An expired or foreign token returns false WITHOUT touching destination. Scalars remain immutable.
        /// Callers own the copied counts and may merge counts from matching schemas/scenario segments.
        /// </summary>
        public bool TryCopyHistogram(in Snapshot snapshot, int[] destination)
        {
            if (destination == null) throw new ArgumentNullException(nameof(destination));
            if (destination.Length != HistogramBinCount) throw new ArgumentException("Histogram size mismatch.", nameof(destination));
            if (!snapshot.DistributionValid || snapshot.Owner != this || !_hasCompleted || snapshot.Sequence != _completedSequence)
                return false;
            Array.Copy(_completedHistogram, destination, HistogramBinCount);
            return true;
        }

        static void WindowBounds(int[] counts, int total, double maximumMs, int percentile, out double lower, out double upper)
        {
            long rank = ((long)total * percentile + 99) / 100;
            long seen = 0;
            for (int i = 0; i < HistogramBinCount; i++)
            {
                seen += counts[i];
                if (seen < rank) continue;
                lower = i * HistogramBinMilliseconds;
                upper = i == HistogramTailBin ? maximumMs : (i + 1) * HistogramBinMilliseconds;
                return;
            }
            throw new InvalidOperationException("Histogram does not contain its expected rank.");
        }

        /// <summary>
        /// For a collector's MERGED counts, never a mean of window percentiles. Normal bin upper bound
        /// is exclusive; tail upper bound is the actual pooled maximum (inclusive, possibly +Infinity
        /// if converting an extreme finite seconds value to milliseconds overflowed). No exact quantile claim.
        /// Caller must keep schema/render/scenario metadata compatible and include only covered intervals.
        /// </summary>
        public static bool TryGetPercentileBounds(long[] mergedCounts, long expectedCount, double maximumMs,
            int percentile, out double lowerMs, out double upperMs)
        {
            lowerMs = upperMs = double.NaN;
            if (mergedCounts == null || mergedCounts.Length != HistogramBinCount || expectedCount <= 0
                || percentile < 1 || percentile > 100 || double.IsNaN(maximumMs) || maximumMs < 0) return false;
            long total = 0;
            for (int i = 0; i < HistogramBinCount; i++)
            {
                long count = mergedCounts[i];
                if (count < 0 || count > long.MaxValue - total || (count > 0 && i * HistogramBinMilliseconds > maximumMs)) return false;
                total += count;
            }
            if (total != expectedCount) return false;
            // Exact integer ceil(expectedCount * percentile / 100), without product overflow.
            long rank = expectedCount / 100 * percentile + ((expectedCount % 100) * percentile + 99) / 100;
            long seen = 0;
            for (int i = 0; i < HistogramBinCount; i++)
            {
                seen += mergedCounts[i];
                if (seen < rank) continue;
                lowerMs = i * HistogramBinMilliseconds;
                upperMs = i == HistogramTailBin ? maximumMs : (i + 1) * HistogramBinMilliseconds;
                return true;
            }
            return false;
        }
    }
}
