#if UNITY_EDITOR
using RealmOfAshes.World;
using UnityEditor;

namespace RealmOfAshes.EditorTools
{
    /// <summary>
    /// Edit-mode consumers (including ExecuteAlways storm previews) can own the
    /// shared height LRU without a runtime map controller. Release those owned
    /// MeshDataArray leases before the Editor discards the managed domain.
    /// </summary>
    [InitializeOnLoad]
    public static class RoaWorldMapHeightEditorLifecycle
    {
        static bool _drainingTransition;
        static bool _finishAfterDrain;
        public static long ReleaseCount { get; private set; }
        public static string LastReason { get; private set; }
        public static int LastCacheReadersBefore { get; private set; }
        public static int LastCacheReadersAfter { get; private set; }

        static RoaWorldMapHeightEditorLifecycle() => EnsureSubscribed();

        internal static void EnsureSubscribed()
        {
            // Idempotent also when Enter Play Mode skips domain reload.
            EditorApplication.quitting -= BeforeQuitting;
            EditorApplication.quitting += BeforeQuitting;
            AssemblyReloadEvents.beforeAssemblyReload -= BeforeAssemblyReload;
            AssemblyReloadEvents.beforeAssemblyReload += BeforeAssemblyReload;
            EditorApplication.playModeStateChanged -= PlayBoundary;
            EditorApplication.playModeStateChanged += PlayBoundary;
        }

        static void Release(string reason)
        {
            LastReason = reason;
            LastCacheReadersBefore = RoaWorldMapHeightCache.IndexedCount;
            // Clear owns exactly the LRU readers. Its generation also rejects
            // native asynchronous completions started before this boundary.
            RoaWorldMapHeightCache.Clear();
            LastCacheReadersAfter = RoaWorldMapHeightCache.IndexedCount;
            ReleaseCount++;
        }

        internal static void BeforeQuitting()
        {
            StopDrain();
            Release("editor-quitting");
        }

        internal static void BeforeAssemblyReload()
        {
            StopDrain();
            Release("before-assembly-reload");
        }

        internal static void PlayBoundary(PlayModeStateChange state)
        {
            Release("play-boundary/" + state);
            _drainingTransition = true;
            _finishAfterDrain = state == PlayModeStateChange.EnteredEditMode
                || state == PlayModeStateChange.EnteredPlayMode;
            // A callback already captured by the current Editor update can run
            // after the boundary callback and refill the cache. Drain after that
            // update as well; do not clear the cache on ordinary gameplay frames.
            EditorApplication.update -= DrainTransition;
            EditorApplication.update += DrainTransition;
            EditorApplication.delayCall -= DrainTransition;
            EditorApplication.delayCall += DrainTransition;
        }

        internal static void DrainTransition()
        {
            if (!_drainingTransition) return;
            Release("play-boundary-drain");
            if (_finishAfterDrain) StopDrain();
        }

        internal static void StopDrain()
        {
            _drainingTransition = _finishAfterDrain = false;
            EditorApplication.update -= DrainTransition;
            EditorApplication.delayCall -= DrainTransition;
        }
    }
}
#endif
