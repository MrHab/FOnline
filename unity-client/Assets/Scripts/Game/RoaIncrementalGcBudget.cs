using System;
using UnityEngine;
using UnityEngine.Scripting;

namespace RealmOfAshes.Game
{
    /// <summary>Keep automatic incremental collection in shorter foreground slices.</summary>
    public sealed class RoaIncrementalGcBudget : MonoBehaviour
    {
        static RoaIncrementalGcBudget instance;
        RoaIncrementalGcLease lease;
        public static void Ensure()
        {
            if (!Application.isPlaying || instance != null || !GarbageCollector.isIncremental) return;
            var host = new GameObject("Incremental GC frame budget");
            DontDestroyOnLoad(host); instance = host.AddComponent<RoaIncrementalGcBudget>();
        }
        void OnEnable()
        {
            if (!Application.isPlaying) return;
            lease = new RoaIncrementalGcLease(); lease.SetActive(Application.isFocused);
        }
        void OnApplicationFocus(bool focused) => lease?.SetActive(focused);
        void OnApplicationPause(bool paused) => lease?.SetActive(!paused && Application.isFocused);
        void OnDisable() { lease?.Dispose(); lease = null; }
        void OnDestroy() { if (instance == this) instance = null; }
    }

    /// <summary>Restores the original slice without overwriting a later setting from another owner.</summary>
    public sealed class RoaIncrementalGcLease : IDisposable
    {
        public const ulong ForegroundSliceNs = 500000;
        readonly Func<ulong> read;
        readonly Action<ulong> write;
        readonly Func<bool> supported;
        ulong saved, applied;
        bool changed;
        public RoaIncrementalGcLease(Func<ulong> read = null, Action<ulong> write = null, Func<bool> supported = null)
        {
            this.read = read ?? (() => GarbageCollector.incrementalTimeSliceNanoseconds);
            this.write = write ?? (value => GarbageCollector.incrementalTimeSliceNanoseconds = value);
            this.supported = supported ?? (() => GarbageCollector.isIncremental);
        }
        public void SetActive(bool active)
        {
            if (active)
            {
                if (changed || !supported()) return;
                saved = read();
                if (saved <= ForegroundSliceNs) return;
                applied = ForegroundSliceNs; write(applied); changed = true;
            }
            else if (changed)
            {
                if (read() == applied) write(saved);
                changed = false;
            }
        }
        public void Dispose() => SetActive(false);
    }
}
