#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using Kromka;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Real native leases at lifecycle handler seams; no scene or source asset writes.</summary>
    public static class RoaWorldMapHeightEditorLifecycleProbe
    {
        public static string CurrentReportPath { get; private set; }
        public static string CurrentQuitReceiptPath { get; private set; }
        static Fixture _quitCanary;
        static int _canaryBaseline;
        static void Need(bool condition, string message)
        { if (!condition) throw new InvalidOperationException(message); }
        static void Write(string path, JObject report)
        { Directory.CreateDirectory(Path.GetDirectoryName(path)); File.WriteAllText(path, report + "\n"); }

        sealed class Fixture : IDisposable
        {
            readonly List<Object> _owned = new List<Object>();
            IDisposable _scope;
            public readonly Mesh[] Meshes = new Mesh[2];
            public readonly TextAsset[] Assets = new TextAsset[2];
            public readonly string[] Fingerprints = new string[2];
            public readonly RoaWorldMapHeightCatalog.Binding[] Bindings = new RoaWorldMapHeightCatalog.Binding[2];
            public Fixture()
            {
                try
                {
                    var entries = new RoaWorldMapHeightCatalog.Entry[2];
                    var assets = new Dictionary<string, TextAsset>(StringComparer.Ordinal);
                    for (int i = 0; i < 2; i++)
                    {
                        var mesh = new Mesh { name = "Owned Editor height lifecycle " + i, hideFlags = HideFlags.HideAndDontSave };
                        Meshes[i] = mesh; _owned.Add(mesh);
                        mesh.vertices = new[] { new Vector3(0, i + 1, 0), new Vector3(2, i + 2, 0),
                            new Vector3(0, i + 1.5f, 2), new Vector3(2, i + 2.5f, 2) };
                        mesh.triangles = new[] { 0, 1, 2, 1, 3, 2 }; mesh.RecalculateBounds();
                        var bake = RoaWorldMapMeshHeightIndexBaker.Bake(mesh);
                        Fingerprints[i] = bake.GeometryFingerprint;
                        var asset = new TextAsset(new ReadOnlySpan<byte>(bake.Bytes))
                            { name = "Owned lifecycle height bytes " + i, hideFlags = HideFlags.HideAndDontSave };
                        Assets[i] = asset; _owned.Add(asset);
                        string guid = (i + 901).ToString("x32");
                        string key = RoaWorldMapHeightCatalog.IndexResourceKey(guid, i + 1);
                        entries[i] = RoaWorldMapHeightCatalog.DescribeEntry(mesh, "editor-lifecycle/" + i,
                            guid, i + 1, "Assets/UnsavedEditorLifecycleFixture.asset", bake.GeometryFingerprint, key, bake.Bytes.Length);
                        assets.Add(key, asset);
                    }
                    _scope = RoaWorldMapHeightCatalog.InstallForProbe(new RoaWorldMapHeightCatalog.Document {
                        ScenePath = KromkaLocationSceneCatalog.WorldMapScenePath,
                        SourceSceneFingerprint = new string('a', 64), ProducerFingerprint = new string('b', 64), Entries = entries }, assets);
                    for (int i = 0; i < 2; i++)
                    {
                        Bindings[i] = RoaWorldMapHeightCatalog.BindForProbe(Meshes[i], entries[i].Context);
                        Need(Bindings[i] != null, "Owned lifecycle index did not bind.");
                    }
                }
                catch { Dispose(); throw; }
            }
            public float Query(int i)
            {
                Need(RoaWorldMapHeightCache.TryHeight(Meshes[i], Bindings[i], .5f, .5f, out float height)
                    && Mathf.Abs(height - (i + 1.375f)) < .000001f, "Lifecycle reopen changed exact planar height.");
                Need(RoaWorldMapHeightCache.IndexedCount >= 1, "Fixture query did not open a native indexed reader.");
                return height;
            }
            public void Dispose()
            {
                // Release the actual LRU owners before destroying this fixture's
                // unsaved meshes and index bytes; never destroy source assets.
                if (_scope != null) { _scope.Dispose(); _scope = null; }
                for (int i = _owned.Count - 1; i >= 0; i--)
                    if (_owned[i] != null) Object.DestroyImmediate(_owned[i]);
                _owned.Clear();
            }
        }

        [MenuItem("Realm of Ashes/Checks/Height cache Editor lifecycle and native quit")]
        public static void Run()
        {
            try { Execute(); if (Application.isBatchMode) EditorApplication.Exit(0); }
            catch (Exception error) { Debug.LogException(error); if (Application.isBatchMode) EditorApplication.Exit(1); else throw; }
        }

        /// <summary>
        /// Synchronous real-lease fixture. In batch mode one owned cache reader
        /// remains armed until actual Editor.quitting, with a separate receipt.
        /// The parent completes its batch using normal EditorApplication.Exit.
        /// </summary>
        public static JObject Execute()
        {
            Need(!EditorApplication.isPlayingOrWillChangePlaymode && _quitCanary == null,
                "Lifecycle fixture requires idle Edit mode and no armed quit canary.");
            string id = Guid.NewGuid().ToString("N");
            CurrentReportPath = "Logs/game-quality-goal/height-cache-editor-lifecycle-" + id + ".json";
            CurrentQuitReceiptPath = "Logs/game-quality-goal/height-cache-editor-quit-" + id + ".json";
            var report = new JObject { ["status"] = "RUNNING", ["startedUtc"] = DateTime.UtcNow.ToString("o"),
                ["scope"] = "Real synthetic native leases at production lifecycle handler seams; actual quit recorded separately",
                ["actualPlayModeTransitionExecuted"] = false, ["actualAssemblyReloadExecuted"] = false,
                ["sourceAssetsOrScenesWritten"] = false, ["checks"] = new JArray() };
            Write(CurrentReportPath, report);
            RoaWorldMapHeightEditorLifecycle.EnsureSubscribed();
            RoaWorldMapHeightEditorLifecycle.EnsureSubscribed();
            RoaWorldMapHeightCache.Clear();
            Need(RoaWorldMapHeightCache.ReservedPrefetchBytes == 0, "Finish pending height IO before the fixture.");
            int baseline = RoaWorldMapMeshHeightIndex.LiveGeometryLeases;
            try
            {
                using (var fixture = new Fixture())
                using (var independent = RoaWorldMapMeshHeightIndex.Open(fixture.Meshes[0], fixture.Assets[0], fixture.Fingerprints[0]))
                {
                    foreach (PlayModeStateChange boundary in new[] { PlayModeStateChange.ExitingEditMode,
                        PlayModeStateChange.EnteredPlayMode, PlayModeStateChange.ExitingPlayMode, PlayModeStateChange.EnteredEditMode })
                    {
                        fixture.Query(0); fixture.Query(1);
                        Need(RoaWorldMapHeightCache.IndexedCount == 2
                            && RoaWorldMapMeshHeightIndex.LiveGeometryLeases == baseline + 3,
                            "Fixture did not acquire two cache leases plus its independent reader.");
                        RoaWorldMapHeightEditorLifecycle.PlayBoundary(boundary);
                        Empty(baseline + 1);
                        Need(!independent.IsDisposed && independent.TryHeight(.5f, .5f, out float own)
                            && Mathf.Abs(own - 1.375f) < .000001f, "Boundary disposed a reader outside the LRU.");
                        // A consumer already captured by the old Editor update
                        // can refill after immediate cleanup. Open a real reader
                        // again, then execute the production scheduled drain.
                        fixture.Query(0);
                        Need(RoaWorldMapMeshHeightIndex.LiveGeometryLeases == baseline + 2,
                            "Late consumer did not reopen a real native lease.");
                        RoaWorldMapHeightEditorLifecycle.DrainTransition(); Empty(baseline + 1);
                        RoaWorldMapHeightEditorLifecycle.StopDrain();
                        fixture.Query(0); RoaWorldMapHeightCache.Clear(); Empty(baseline + 1);
                        ((JArray)report["checks"]).Add(new JObject { ["boundaryHandler"] = boundary.ToString(),
                            ["twoIndexedReadersReleased"] = true, ["lateRefillDrained"] = true,
                            ["reopenHeightUnchanged"] = true, ["independentReaderPreserved"] = true });
                    }
                    fixture.Query(0); fixture.Query(1);
                    RoaWorldMapHeightEditorLifecycle.BeforeAssemblyReload(); Empty(baseline + 1);
                    RoaWorldMapHeightEditorLifecycle.BeforeAssemblyReload(); Empty(baseline + 1);
                    fixture.Query(0); RoaWorldMapHeightCache.Clear(); Empty(baseline + 1);
                    ((JArray)report["checks"]).Add(new JObject { ["boundaryHandler"] = "beforeAssemblyReload (seam)",
                        ["twoIndexedReadersReleased"] = true, ["repeatCleanupIdempotent"] = true,
                        ["reopenHeightUnchanged"] = true });
                }
                Empty(baseline);
                report["status"] = "PASS";
                report["acceptedScope"] = "NATIVE_LEASE_LIFECYCLE_HANDLER_SEAMS_ONLY";
                report["nativeLeasesAfterFixture"] = RoaWorldMapMeshHeightIndex.LiveGeometryLeases;
                if (Application.isBatchMode)
                {
                    _canaryBaseline = baseline; _quitCanary = new Fixture(); _quitCanary.Query(0);
                    Need(RoaWorldMapHeightCache.IndexedCount == 1
                        && RoaWorldMapMeshHeightIndex.LiveGeometryLeases == baseline + 1,
                        "Actual quit canary has no live native cache reader.");
                    // The production hook is subscribed first. Never update the
                    // synchronous report at shutdown: the parent hashes it now.
                    EditorApplication.quitting += ObserveActualQuit;
                    AssemblyReloadEvents.beforeAssemblyReload += AbortCanary;
                    report["actualQuitCanaryArmed"] = true;
                    report["actualQuitReceiptPath"] = CurrentQuitReceiptPath;
                    Write(CurrentQuitReceiptPath, new JObject { ["status"] = "ARMED_NATIVE_CACHE_READER", ["cacheReaders"] = 1,
                        ["liveGeometryLeases"] = baseline + 1, ["baselineExternalLeases"] = baseline,
                        ["actualQuittingObserved"] = false });
                }
                else report["actualQuitCanaryArmed"] = false;
                report["finishedUtc"] = DateTime.UtcNow.ToString("o");
                Write(CurrentReportPath, report); return report;
            }
            catch (Exception error)
            {
                CleanupCanary(); RoaWorldMapHeightEditorLifecycle.StopDrain(); RoaWorldMapHeightCache.Clear();
                report["status"] = "FAIL"; report["error"] = error.ToString(); Write(CurrentReportPath, report); throw;
            }
        }

        static void Empty(int expectedLeases)
        {
            Need(RoaWorldMapHeightCache.Count == 0 && RoaWorldMapHeightCache.IndexedCount == 0
                && RoaWorldMapHeightCache.RetainedBytes == 0
                && RoaWorldMapMeshHeightIndex.LiveGeometryLeases == expectedLeases,
                "Boundary retained an owned native lease or removed another owner's lease.");
        }
        static void ObserveActualQuit()
        {
            var receipt = new JObject { ["status"] = "FAIL", ["actualQuittingObserved"] = true,
                ["utc"] = DateTime.UtcNow.ToString("o"), ["lifecycleReason"] = RoaWorldMapHeightEditorLifecycle.LastReason,
                ["hookCacheReadersBefore"] = RoaWorldMapHeightEditorLifecycle.LastCacheReadersBefore,
                ["hookCacheReadersAfter"] = RoaWorldMapHeightEditorLifecycle.LastCacheReadersAfter,
                ["liveGeometryLeasesAfterHook"] = RoaWorldMapMeshHeightIndex.LiveGeometryLeases,
                ["baselineExternalLeases"] = _canaryBaseline };
            try
            {
                Need(_quitCanary != null && RoaWorldMapHeightEditorLifecycle.LastReason == "editor-quitting"
                    && RoaWorldMapHeightEditorLifecycle.LastCacheReadersBefore >= 1,
                    "Actual quitting did not release the armed native cache reader.");
                Empty(_canaryBaseline); receipt["status"] = "PASS_ACTUAL_EDITOR_QUIT_RELEASE";
            }
            catch (Exception error) { receipt["error"] = error.ToString(); Debug.LogException(error); }
            finally { CleanupCanary(); Write(CurrentQuitReceiptPath, receipt); }
        }
        static void AbortCanary()
        {
            CleanupCanary();
            Write(CurrentQuitReceiptPath, new JObject { ["status"] = "FAIL_INTERRUPTED_BY_ASSEMBLY_RELOAD",
                ["actualQuittingObserved"] = false, ["utc"] = DateTime.UtcNow.ToString("o") });
        }
        static void CleanupCanary()
        {
            EditorApplication.quitting -= ObserveActualQuit;
            AssemblyReloadEvents.beforeAssemblyReload -= AbortCanary;
            if (_quitCanary != null) { _quitCanary.Dispose(); _quitCanary = null; }
        }
    }
}
#endif
