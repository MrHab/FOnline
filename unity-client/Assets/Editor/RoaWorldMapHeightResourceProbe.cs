#if UNITY_EDITOR
using System;
using System.Collections;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using UnityEditor;
using UnityEngine;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Measures actual published Resources loads separately from resident reader opening.</summary>
    public static class RoaWorldMapHeightResourceProbe
    {
        public const string MenuPath = "Realm of Ashes/Check published world map height resources (two saved meshes)";
        static IEnumerator _run;
        static JObject _report;
        static readonly string Output = "Logs/world-map-height-resources-probe.json";
        static void Need(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
        static long Now() => System.Diagnostics.Stopwatch.GetTimestamp();
        static double Elapsed(long started) => (Now() - started) * (1000.0 / System.Diagnostics.Stopwatch.Frequency);

        [MenuItem(MenuPath)]
        public static void Run()
        {
            Need(!EditorApplication.isPlayingOrWillChangePlaymode && _run == null, "Published height-resource probe requires idle Edit mode.");
            Need(File.Exists(RoaWorldMapHeightCatalog.CatalogAssetPath), "Publish the complete height catalog before resource measurements.");
            _report = new JObject { ["status"] = "RUNNING", ["startedUtc"] = DateTime.UtcNow.ToString("o"), ["meshes"] = new JArray(),
                ["scope"] = "Two saved mobile meshes and actual Resources assets; no scene loads or writes",
                ["coldDefinition"] = "Shared reader cache cleared and owned index asset unloaded. OS/filesystem/Unity build-data caches are not forcibly flushed.",
                ["timingScope"] = "Editor Resources CPU/disk path; browser/network/WebGL decompression remains separate acceptance" };
            Write(); _run = Measure(); EditorApplication.update += Tick;
        }
        static void Tick()
        {
            try { if (_run != null && _run.MoveNext()) return; Finish(); }
            catch (Exception error)
            {
                _report["status"] = "FAIL"; _report["error"] = error.ToString();
                (_run as IDisposable)?.Dispose(); Finish(); Debug.LogException(error);
            }
        }
        static void Write() { Directory.CreateDirectory("Logs"); File.WriteAllText(Output, _report.ToString()); }
        static void Finish()
        {
            EditorApplication.update -= Tick; _run = null; _report["finishedUtc"] = DateTime.UtcNow.ToString("o");
            Write(); Debug.Log("[WORLD MAP HEIGHT RESOURCES] " + _report.ToString(Newtonsoft.Json.Formatting.None));
        }
        static IEnumerator Measure()
        {
            int leases = RoaWorldMapMeshHeightIndex.LiveGeometryLeases;
            RoaWorldMapHeightCache.Clear(); RoaWorldMapHeightCatalog.Reload();
            try
            {
                var discovery = RoaWorldMapHeightCatalogAuthoring.DiscoverSources();
                foreach (string zone in new[] { "z_15_10", "z_10_07" })
                {
                    var source = discovery.Sources.Single(item => item.OwnerName == zone + "_LocalAppearance" && item.Role == RoaWorldMapHeightCatalog.MobileRole);
                    Mesh mesh = RoaWorldMapHeightCatalogAuthoring.LoadSourceMesh(source);
                    var binding = RoaWorldMapHeightCatalog.BindSavedForProbe(mesh, source.Context);
                    Vector2[] points = { new Vector2(mesh.bounds.center.x, mesh.bounds.center.z),
                        new Vector2(mesh.bounds.min.x, mesh.bounds.min.z), new Vector2(mesh.bounds.max.x, mesh.bounds.max.z),
                        new Vector2(mesh.bounds.min.x, mesh.bounds.max.z), new Vector2(mesh.bounds.max.x, mesh.bounds.min.z) };
                    var hits = new bool[points.Length]; var heights = new float[points.Length];
                    var reference = RoaWorldMapHeightCache.Get(mesh);
                    for (int i = 0; i < points.Length; i++) hits[i] = reference.TryHeight(points[i].x, points[i].y, out heights[i]);
                    reference = null; RoaWorldMapHeightCache.Clear();
                    long builds = RoaWorldMapHeightCache.SamplerBuildCount, loads = RoaWorldMapHeightCache.ResourceLoadCount;
                    int pressure = RoaWorldMapHeightCache.PressureCollectionCount;
                    double resourceBefore = RoaWorldMapHeightCache.ResourceLoadMilliseconds, openBefore = RoaWorldMapHeightCache.ReaderOpenMilliseconds;
                    long started = Now(); bool firstHit = RoaWorldMapHeightCache.TryHeight(mesh, binding, points[0].x, points[0].y, out float first);
                    double synchronousColdMs = Elapsed(started);
                    Need(firstHit == hits[0] && (!firstHit || Mathf.Abs(first - heights[0]) <= .00001f), "Published cold query height changed.");
                    float maximumError = firstHit ? Mathf.Abs(first - heights[0]) : 0;
                    Need(RoaWorldMapHeightCache.ResourceLoadCount == loads + 1 && RoaWorldMapHeightCache.IndexedCount == 1,
                        "Published cold query did not load its real index into the shared LRU.");
                    double synchronousLoadMs = RoaWorldMapHeightCache.ResourceLoadMilliseconds - resourceBefore;
                    double synchronousOpenMs = RoaWorldMapHeightCache.ReaderOpenMilliseconds - openBefore;
                    started = Now();
                    for (int i = 0; i < points.Length; i++)
                    {
                        bool hit = RoaWorldMapHeightCache.TryHeight(mesh, binding, points[i].x, points[i].y, out float actual);
                        Need(hit == hits[i] && (!hit || Mathf.Abs(actual - heights[i]) <= .00001f), "Published warm height changed.");
                        if (hit) maximumError = Mathf.Max(maximumError, Mathf.Abs(actual - heights[i]));
                    }
                    double warmMs = Elapsed(started); long retained = RoaWorldMapHeightCache.RetainedBytes;
                    Need(retained <= RoaWorldMapHeightCache.BudgetBytes && RoaWorldMapHeightCache.SamplerBuildCount == builds
                        && RoaWorldMapHeightCache.PressureCollectionCount == pressure, "Published indexed path rebuilt the old sampler or exceeded the cache.");
                    RoaWorldMapHeightCache.Clear();
                    Need(RoaWorldMapMeshHeightIndex.LiveGeometryLeases == leases, "Cold cache clear retained a source lease.");
                    long asyncLoads = RoaWorldMapHeightCache.AsyncResourceLoadCount;
                    double asyncBefore = RoaWorldMapHeightCache.AsyncResourceLoadMilliseconds;
                    openBefore = RoaWorldMapHeightCache.ReaderOpenMilliseconds; started = Now();
                    var prefetch = RoaWorldMapHeightCache.Prefetch(binding);
                    while (prefetch.MoveNext())
                    {
                        Need(RoaWorldMapHeightCache.RetainedBytes + RoaWorldMapHeightCache.ReservedPrefetchBytes <= RoaWorldMapHeightCache.BudgetBytes,
                            "Native prefetch reservation exceeded the shared limit.");
                        yield return null;
                    }
                    double asyncWallMs = Elapsed(started);
                    Need(RoaWorldMapHeightCache.AsyncResourceLoadCount == asyncLoads + 1 && RoaWorldMapHeightCache.IndexedCount == 1,
                        "Actual asynchronous Resources prefetch did not admit its reader.");
                    long loadsAfterPrefetch = RoaWorldMapHeightCache.ResourceLoadCount;
                    Need(RoaWorldMapHeightCache.TryHeight(mesh, binding, points[0].x, points[0].y, out float prefetched)
                        == hits[0] && (!hits[0] || Mathf.Abs(prefetched - heights[0]) <= .00001f)
                        && RoaWorldMapHeightCache.ResourceLoadCount == loadsAfterPrefetch, "First prefetched query performed synchronous resource IO or changed height.");
                    if (hits[0]) maximumError = Mathf.Max(maximumError, Mathf.Abs(prefetched - heights[0]));
                    var row = new JObject { ["zone"] = zone, ["context"] = source.Context,
                        ["resourceKey"] = binding.IndexResourceKey, ["samples"] = points.Length, ["maximumHeightError"] = maximumError,
                        ["synchronousColdQueryMilliseconds"] = synchronousColdMs, ["synchronousResourceLoadMilliseconds"] = synchronousLoadMs,
                        ["synchronousReaderOpenMilliseconds"] = synchronousOpenMs, ["warmFiveQueriesMilliseconds"] = warmMs,
                        ["asynchronousPrefetchWallMilliseconds"] = asyncWallMs,
                        ["asynchronousResourceCompletionMilliseconds"] = RoaWorldMapHeightCache.AsyncResourceLoadMilliseconds - asyncBefore,
                        ["asynchronousReaderOpenMilliseconds"] = RoaWorldMapHeightCache.ReaderOpenMilliseconds - openBefore,
                        ["estimatedRetainedBytes"] = retained, ["bakedPathLegacySamplerBuilds"] = 0, ["bakedPathPressureCollections"] = 0 };
                    RoaWorldMapHeightCache.Clear();
                    long cancelledBefore = RoaWorldMapHeightCache.CancelledPrefetchCount;
                    var cancelled = RoaWorldMapHeightCache.Prefetch(binding);
                    bool cancellationWasPending = cancelled.MoveNext();
                    RoaWorldMapHeightCache.Clear();
                    while (cancelled.MoveNext()) yield return null;
                    Need(RoaWorldMapHeightCache.Count == 0 && RoaWorldMapHeightCache.ReservedPrefetchBytes == 0
                        && RoaWorldMapMeshHeightIndex.LiveGeometryLeases == leases,
                        "Cleared prefetch admitted a late reader or retained native bytes.");
                    Need(!cancellationWasPending || RoaWorldMapHeightCache.CancelledPrefetchCount == cancelledBefore + 1,
                        "An in-flight prefetch ignored cache invalidation.");
                    row["cancellationRequestedBeforeCompletion"] = cancellationWasPending;
                    row["lateCompletionRetainedBytes"] = RoaWorldMapHeightCache.RetainedBytes;
                    ((JArray)_report["meshes"]).Add(row);
                    Write(); yield return null;
                }
                Need(RoaWorldMapMeshHeightIndex.LiveGeometryLeases == leases, "Published resource probe retained native leases.");
                _report["status"] = "PASS"; _report["nativeLeasesAfterDisposal"] = 0;
                _report["catalogLoadMilliseconds"] = RoaWorldMapHeightCatalog.CatalogLoadMilliseconds;
                _report["loadedCatalogBytes"] = RoaWorldMapHeightCatalog.LoadedCatalogBytes;
            }
            finally { RoaWorldMapHeightCache.Clear(); }
        }
    }
}
#endif
