using System;
using System.Collections.Concurrent;
using System.Diagnostics;

namespace RealmOfAshes.Net
{
    /// <summary>FIFO work carried between frames, with no dropped reliable actions.</summary>
    public static class RoaFrameActionQueue
    {
        public static int Drain(ConcurrentQueue<Action> queue, Action<Action> execute,
            double budgetMs = 2, int maxActions = 256, Func<double> clock = null)
        {
            double now = clock != null ? clock() : Stopwatch.GetTimestamp() * 1000.0 / Stopwatch.Frequency;
            double end = now + budgetMs;
            int count = 0;
            while (count < maxActions && queue.TryDequeue(out Action action))
            {
                execute(action);
                count++;
                now = clock != null ? clock() : Stopwatch.GetTimestamp() * 1000.0 / Stopwatch.Frequency;
                if (now >= end) break;
            }
            return count;
        }
    }
}
