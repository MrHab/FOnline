using System;
using System.Diagnostics;
using UnityEngine;

namespace RealmOfAshes.Game
{
    /// <summary>Opt-in release-player timings; fixed storage, no file I/O in the frame loop.</summary>
    public static class RoaFrameWorkTrace
    {
        public enum Stage { Network, Remotes, Ground, Locomotion, Presentation, Pose, Nameplates, Hud, Count }
        public static bool Enabled;
        public static bool AllocationCounterAvailable { get; private set; }
        static readonly int[] Frames = { -1, -1, -1 };
        static readonly long[,] Ticks = new long[3, (int)Stage.Count];
        static readonly long[,] Bytes = new long[3, (int)Stage.Count];
        static readonly long[,] Calls = new long[3, (int)Stage.Count];
        public static Scope Measure(Stage stage) => Enabled ? new Scope(stage) : default;
        public static void Enable()
        {
            long before=GC.GetAllocatedBytesForCurrentThread();
            var sample=new byte[1024];
            AllocationCounterAvailable=GC.GetAllocatedBytesForCurrentThread()>before;
            GC.KeepAlive(sample);Enabled=true;
        }
        public readonly struct Scope : IDisposable
        {
            readonly int frame, stage;
            readonly long started, allocated;
            readonly bool active;
            public Scope(Stage value)
            {
                frame = Time.frameCount; stage = (int)value; active = true;
                allocated = AllocationCounterAvailable ? GC.GetAllocatedBytesForCurrentThread() : 0; started = Stopwatch.GetTimestamp();
            }
            public void Dispose()
            {
                if (!active) return;
                long elapsed = Stopwatch.GetTimestamp() - started;
                long bytes = AllocationCounterAvailable ? GC.GetAllocatedBytesForCurrentThread() - allocated : 0;
                int slot = frame % 3;
                if (Frames[slot] != frame)
                {
                    Frames[slot] = frame;
                    for (int i = 0; i < (int)Stage.Count; i++) Ticks[slot, i] = Bytes[slot, i] = Calls[slot, i] = 0;
                }
                Ticks[slot, stage] += elapsed; Bytes[slot, stage] += bytes; Calls[slot, stage]++;
            }
        }
        public static long Read(int frame, Stage stage, int field)
        {
            int slot = frame % 3;
            if (field == 1 && !AllocationCounterAvailable) return -1;
            if (Frames[slot] != frame) return 0;
            int index = (int)stage;
            return field == 0 ? (long)(Ticks[slot, index] * (1000000000.0 / Stopwatch.Frequency))
                : field == 1 ? Bytes[slot, index] : Calls[slot, index];
        }
    }
}
