#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using UnityEditor;
using UnityEngine;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Exact saved-source parity and real Resources IO, one mesh at a time.</summary>
    public static class RoaWorldMapHeightAllSourcesProbe
    {
        public const string MenuPath = "Realm of Ashes/Check published world map heights (all saved sources)";
        static IEnumerator _run;
        static JObject _report;
        static string _output, _sceneHash;
        static readonly Func<long> AllocatedBytes = AllocationCounter();
        static bool _allocationCounterSupported;
        static Func<long> AllocationCounter()
        {
            var method = typeof(GC).GetMethod("GetAllocatedBytesForCurrentThread", Type.EmptyTypes);
            return method == null ? null : (Func<long>)Delegate.CreateDelegate(typeof(Func<long>), method);
        }
        static void Need(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
        static string Hash(string path)
        {
            using var sha = SHA256.Create(); using var input = File.OpenRead(path);
            return BitConverter.ToString(sha.ComputeHash(input)).Replace("-", "").ToLowerInvariant();
        }
        static long Now() => System.Diagnostics.Stopwatch.GetTimestamp();
        static double Elapsed(long started) => (Now() - started) * 1000d / System.Diagnostics.Stopwatch.Frequency;
        [MenuItem(MenuPath)]
        public static void Run()
        {
            Need(!EditorApplication.isPlayingOrWillChangePlaymode && _run == null, "All-source height probe requires idle Edit mode.");
            Need(RoaWorldMapHeightCache.Count == 0 && RoaWorldMapMeshHeightIndex.LiveGeometryLeases == 0,
                "Close the map and release existing height readers before this isolated audit.");
            Need(File.Exists(RoaWorldMapHeightCatalog.CatalogAssetPath), "Publish current indexes before all-source acceptance.");
            _output = "Library/WorldMapHeightAllSources/run_" + DateTime.UtcNow.ToString("yyyyMMdd_HHmmss_fffffff");
            Directory.CreateDirectory(_output);
            _sceneHash = Hash(Kromka.KromkaLocationSceneCatalog.WorldMapScenePath);
            long? positiveControl = null;
            _allocationCounterSupported = false;
            if (AllocatedBytes != null)
            {
                try
                {
                    long before = AllocatedBytes(); var allocation = new byte[8192];
                    positiveControl = AllocatedBytes() - before; GC.KeepAlive(allocation);
                    _allocationCounterSupported = positiveControl >= 8192;
                }
                catch (NotSupportedException) { }
            }
            _report = new JObject { ["status"] = "RUNNING", ["startedUtc"] = DateTime.UtcNow.ToString("o"),
                ["scope"] = "Every distinct saved desktop/mobile ground, cover and exterior source; exact hit and Float32 height parity against legacy triangles; actual Resources prefetch; no scene writes",
                ["coldDefinition"] = "Shared reader cleared and owned index asset unloaded; OS and Unity file caches are not flushed",
                ["allocationCounterAvailable"] = _allocationCounterSupported, ["meshes"] = new JArray(),
                ["allocationVerification"] = _allocationCounterSupported ? "positive control passed" : "UNVERIFIED: managed allocation counter absent or failed positive control",
                ["allocationCounterPositiveControlBytes"] = positiveControl.HasValue ? new JValue(positiveControl.Value) : JValue.CreateNull(),
                ["catalogSHA256"] = Hash(RoaWorldMapHeightCatalog.CatalogAssetPath), ["sourceSceneSHA256"] = _sceneHash };
            Write(); _run = Measure(); EditorApplication.update += Tick;
            AssemblyReloadEvents.beforeAssemblyReload += Cancel;
        }
        static void Tick()
        {
            try { Need(!EditorApplication.isPlayingOrWillChangePlaymode, "Play interrupted height acceptance."); if (_run.MoveNext()) return; Finish(); }
            catch (Exception error)
            {
                _report["status"] = "FAIL"; _report["error"] = error.ToString();
                (_run as IDisposable)?.Dispose(); Finish(); Debug.LogException(error);
            }
        }
        static void Cancel()
        {
            if (_run == null) return;
            _report["status"] = "CANCELLED"; (_run as IDisposable)?.Dispose(); Finish();
        }
        static void Write()
        {
            File.WriteAllText(Path.Combine(_output, "report.json"), _report.ToString());
            File.WriteAllText("Library/world-map-height-all-sources-latest.json", new JObject { ["output"] = _output, ["status"] = _report["status"] }.ToString());
        }
        static void Finish()
        {
            EditorApplication.update -= Tick; AssemblyReloadEvents.beforeAssemblyReload -= Cancel; _run = null;
            _report["finishedUtc"] = DateTime.UtcNow.ToString("o");
            _report["sourceSceneBytesUnchanged"] = Hash(Kromka.KromkaLocationSceneCatalog.WorldMapScenePath) == _sceneHash;
            _report["nativeLeasesAfterDisposal"] = RoaWorldMapMeshHeightIndex.LiveGeometryLeases;
            if (!(_report["sourceSceneBytesUnchanged"]?.Value<bool>() ?? false) || RoaWorldMapMeshHeightIndex.LiveGeometryLeases != 0)
                _report["status"] = "FAIL_RESTORATION";
            Write(); Debug.Log("[WORLD MAP HEIGHT ALL SOURCES] " + _report["status"] + " " + _output);
        }
        static Vector2[] Points(Mesh mesh)
        {
            var points = new List<Vector2>(); Bounds b = mesh.bounds;
            for (int z = 0; z <= 8; z++) for (int x = 0; x <= 8; x++)
                points.Add(new Vector2(Mathf.Lerp(b.min.x, b.max.x, x / 8f), Mathf.Lerp(b.min.z, b.max.z, z / 8f)));
            var layout = RoaWorldMapMeshHeightIndex.Describe(mesh);
            using (var lease = Mesh.AcquireReadOnlyMeshData(mesh))
            {
                var vertices = lease[0].GetVertexData<float>(layout.PositionStream);
                int count = Math.Min(48, layout.VertexCount);
                for (int i = 0; i < count; i++)
                {
                    int vertex = count < 2 ? 0 : (int)((long)i * (layout.VertexCount - 1) / (count - 1));
                    int at = (vertex * layout.PositionStride + layout.PositionOffset) / 4;
                    float x = vertices[at], z = vertices[at + 2];
                    points.Add(new Vector2(x, z)); points.Add(new Vector2(x + .00001f, z - .00001f));
                    points.Add(new Vector2(x - .00001f, z + .00001f));
                }
            }
            points.Add(new Vector2(b.min.x - .001f, b.center.z));
            points.Add(new Vector2(b.max.x + .001f, b.center.z));
            points.Add(new Vector2(b.center.x, b.min.z - .001f));
            points.Add(new Vector2(b.center.x, b.max.z + .001f));
            return points.ToArray();
        }
        static IEnumerator Measure()
        {
            RoaWorldMapHeightCatalog.Reload(); long samples = 0, peak = 0;
            var discovery = RoaWorldMapHeightCatalogAuthoring.DiscoverSources();
            var groups = discovery.Sources.GroupBy(s => s.Guid + ":" + s.LocalId).OrderBy(g => g.Key, StringComparer.Ordinal).ToArray();
            _report["contexts"] = discovery.Sources.Length; _report["uniqueMeshes"] = groups.Length; Write();
            try
            {
                foreach (var group in groups)
                {
                    var source = group.First(); Mesh mesh = RoaWorldMapHeightCatalogAuthoring.LoadSourceMesh(source);
                    var binding = RoaWorldMapHeightCatalog.BindSavedForProbe(mesh, source.Context);
                    Vector2[] points = Points(mesh); var hits = new bool[points.Length]; var expected = new float[points.Length];
                    long started = Now();
                    var reference = new RoaMeshSurfaceHeight(mesh);
                    for (int i = 0; i < points.Length; i++) hits[i] = reference.TryHeight(points[i].x, points[i].y, out expected[i]);
                    double referenceMs = Elapsed(started); reference = null;
                    // Offline audit cleanup only: exclude the reference arrays from the indexed memory measurement.
                    GC.Collect();
                    long builds = RoaWorldMapHeightCache.SamplerBuildCount, loads = RoaWorldMapHeightCache.AsyncResourceLoadCount;
                    int pressure = RoaWorldMapHeightCache.PressureCollectionCount;
                    double io = RoaWorldMapHeightCache.AsyncResourceLoadMilliseconds, open = RoaWorldMapHeightCache.ReaderOpenMilliseconds;
                    started = Now(); var prefetch = RoaWorldMapHeightCache.Prefetch(binding);
                    while (prefetch.MoveNext()) yield return null;
                    double prefetchMs = Elapsed(started);
                    Need(RoaWorldMapHeightCache.AsyncResourceLoadCount == loads + 1 && RoaWorldMapHeightCache.IndexedCount == 1,
                        "Saved source did not load a real published index: " + source.Context);
                    long synchronous = RoaWorldMapHeightCache.ResourceLoadCount;
                    long allocated = !_allocationCounterSupported ? 0 : AllocatedBytes(); int gen0 = GC.CollectionCount(0);
                    started = Now();
                    for (int i = 0; i < points.Length; i++)
                    {
                        bool hit = RoaWorldMapHeightCache.TryHeight(mesh, binding, points[i].x, points[i].y, out float actual);
                        if (hit != hits[i] || hit && BitConverter.SingleToInt32Bits(actual) != BitConverter.SingleToInt32Bits(expected[i]))
                            throw new InvalidOperationException("Exact height mismatch at " + source.Context + " sample " + i + " point " + points[i]
                                + " expected " + hits[i] + "/" + expected[i].ToString("R") + " actual " + hit + "/" + actual.ToString("R"));
                    }
                    double queryMs = Elapsed(started); long allocation = !_allocationCounterSupported ? 0 : AllocatedBytes() - allocated;
                    int queryCollections = GC.CollectionCount(0) - gen0;
                    Need(RoaWorldMapHeightCache.ResourceLoadCount == synchronous && RoaWorldMapHeightCache.SamplerBuildCount == builds
                        && RoaWorldMapHeightCache.PressureCollectionCount == pressure, "Prefetched queries used synchronous IO, legacy rebuilding or pressure GC.");
                    Need(!_allocationCounterSupported || allocation == 0, "Warm indexed query allocated managed bytes: " + allocation);
                    long retained = RoaWorldMapHeightCache.RetainedBytes; peak = Math.Max(peak, retained); samples += points.Length;
                    ((JArray)_report["meshes"]).Add(new JObject { ["context"] = source.Context, ["aliases"] = JArray.FromObject(group.Select(s => s.Context)),
                        ["sourceGuid"] = source.Guid, ["sourceLocalId"] = source.LocalId, ["sourcePath"] = source.Path,
                        ["geometryFingerprint"] = RoaWorldMapMeshHeightIndexBaker.GeometryFingerprint(mesh),
                        ["vertices"] = mesh.vertexCount, ["queries"] = points.Length, ["bitwiseHeightMismatches"] = 0,
                        ["referencePrepareAndQueriesMilliseconds"] = referenceMs, ["asyncPrefetchWallMilliseconds"] = prefetchMs,
                        ["asyncResourceMilliseconds"] = RoaWorldMapHeightCache.AsyncResourceLoadMilliseconds - io,
                        ["readerOpenMilliseconds"] = RoaWorldMapHeightCache.ReaderOpenMilliseconds - open, ["queriesMilliseconds"] = queryMs,
                        ["warmManagedBytes"] = !_allocationCounterSupported ? JValue.CreateNull() : new JValue(allocation),
                        ["warmGen0Collections"] = queryCollections, ["retainedBytes"] = retained,
                        ["legacySamplerBuilds"] = 0, ["pressureCollections"] = 0, ["synchronousLoadsAfterPrefetch"] = 0 });
                    RoaWorldMapHeightCache.Clear(); Need(RoaWorldMapMeshHeightIndex.LiveGeometryLeases == 0, "Source lease survived eviction.");
                    _report["samples"] = samples; _report["peakRetainedBytes"] = peak; Write();
                    mesh = null; GC.Collect(); EditorUtility.UnloadUnusedAssetsImmediate(); yield return null;
                }
                _report["status"] = "PASS_ALL_SAVED_MESHES_EXACT_HEIGHTS_AND_REAL_RESOURCES";
            }
            finally { RoaWorldMapHeightCache.Clear(); }
        }
    }
}
#endif
