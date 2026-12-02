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
    /// <summary>Exercises shared-cache routing with unsaved meshes; no scenes or published assets are changed.</summary>
    public static class RoaWorldMapHeightIntegrationProbe
    {
        public const string MenuPath = "Realm of Ashes/Check world map height integration (synthetic)";
        static void Need(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
        static Mesh Plane(string name, float height)
        {
            var mesh = new Mesh { name = name, hideFlags = HideFlags.DontSave };
            mesh.vertices = new[] { new Vector3(0, height, 0), new Vector3(2, height, 0), new Vector3(0, height, 2), new Vector3(2, height, 2) };
            mesh.triangles = new[] { 0, 1, 2, 1, 3, 2 }; mesh.RecalculateBounds(); return mesh;
        }
        static TextAsset Asset(byte[] bytes) => new TextAsset(new ReadOnlySpan<byte>(bytes)) { hideFlags = HideFlags.DontSave };
        static void Reject(Action action, string message)
        {
            bool rejected = false; try { action(); } catch (InvalidOperationException) { rejected = true; }
            Need(rejected, message);
        }

        [MenuItem(MenuPath)]
        public static void Run()
        {
            Need(!EditorApplication.isPlayingOrWillChangePlaymode, "Height integration probe requires Edit mode.");
            var report = new JObject { ["status"] = "RUNNING", ["formatVersion"] = RoaWorldMapMeshHeightIndex.FormatVersion,
                ["scope"] = "Unsaved source meshes and catalog override; no scene load or published asset writes; IO timing is not measured here" };
            var owned = new List<Object>(); int leases = RoaWorldMapMeshHeightIndex.LiveGeometryLeases;
            IDisposable scope = null;
            RoaWorldMapHeightCache.Clear();
            try
            {
                var meshes = new Mesh[10]; var entries = new RoaWorldMapHeightCatalog.Entry[10];
                var assets = new Dictionary<string, TextAsset>(StringComparer.Ordinal);
                for (int i = 0; i < meshes.Length; i++)
                {
                    meshes[i] = Plane("UnsavedSharedHeight_" + i, i + 1); owned.Add(meshes[i]);
                    var bake = RoaWorldMapMeshHeightIndexBaker.Bake(meshes[i]); var asset = Asset(bake.Bytes); owned.Add(asset);
                    string guid = (i + 1).ToString("x32"), context = RoaWorldMapHeightCatalog.ExteriorContext("Probe_" + i, RoaWorldMapHeightCatalog.MobileRole);
                    string key = RoaWorldMapHeightCatalog.IndexResourceKey(guid, i + 1);
                    entries[i] = RoaWorldMapHeightCatalog.DescribeEntry(meshes[i], context, guid, i + 1, "Assets/UnsavedHeightProbe.asset",
                        bake.GeometryFingerprint, key, bake.Bytes.Length); assets.Add(key, asset);
                }
                var document = new RoaWorldMapHeightCatalog.Document { ScenePath = KromkaLocationSceneCatalog.WorldMapScenePath,
                    SourceSceneFingerprint = new string('a', 64), ProducerFingerprint = new string('b', 64), Entries = entries };
                string json = RoaWorldMapHeightCatalog.Serialize(document);
                Need(RoaWorldMapHeightCatalog.Serialize(RoaWorldMapHeightCatalog.Parse(json)) == json, "String-only catalog round trip changed its deterministic representation.");
                var duplicate = RoaWorldMapHeightCatalog.Parse(json); duplicate.Entries[1].Context = duplicate.Entries[0].Context;
                Reject(() => RoaWorldMapHeightCatalog.Validate(duplicate), "Ambiguous source context was accepted.");
                scope = RoaWorldMapHeightCatalog.InstallForProbe(document, assets);
                var bindings = new RoaWorldMapHeightCatalog.Binding[meshes.Length];
                for (int i = 0; i < meshes.Length; i++)
                { bindings[i] = RoaWorldMapHeightCatalog.BindForProbe(meshes[i], entries[i].Context); Need(bindings[i] != null, "Probe catalog did not bind its original source."); }
                long builds = RoaWorldMapHeightCache.SamplerBuildCount, opens = RoaWorldMapHeightCache.IndexedOpenCount;
                long resourceLoads = RoaWorldMapHeightCache.ResourceLoadCount;
                var prefetch = RoaWorldMapHeightCache.Prefetch(bindings[0]); while (prefetch.MoveNext()) { }
                Need(RoaWorldMapHeightCache.IndexedOpenCount == opens + 1 && RoaWorldMapHeightCache.SamplerBuildCount == builds,
                    "Prefetch did not admit an indexed reader directly into the shared cache.");
                Need(RoaWorldMapHeightCache.TryHeight(meshes[0], bindings[0], .5f, .5f, out float first) && first == 1,
                    "Indexed query through the shared cache changed the original height.");
                Need(RoaWorldMapHeightCache.IndexedOpenCount == opens + 1, "Warm indexed query reopened its lease.");

                // A same-name, same-layout mesh has a different height. The
                // captured original reference must never authorize its index.
                Mesh replacement = Plane(meshes[0].name, 101); owned.Add(replacement);
                replacement.bounds = meshes[0].bounds;
                Need(!bindings[0].Matches(replacement), "Mesh name/layout was treated as original-source identity.");
                Need(RoaWorldMapHeightCache.TryHeight(replacement, bindings[0], .5f, .5f, out float dynamicHeight) && dynamicHeight == 101,
                    "Replacement source reused original baked geometry instead of the protected fallback.");
                Need(RoaWorldMapHeightCache.SamplerBuildCount == builds + 1 && RoaWorldMapHeightCache.IndexedCount == 1,
                    "Legacy and indexed sources did not share one cache.");
                RoaWorldMapHeightCache.Get(meshes[0]);
                Need(RoaWorldMapHeightCache.IndexedCount == 0 && RoaWorldMapMeshHeightIndex.LiveGeometryLeases == leases,
                    "Compatibility Get API retained a displaced indexed lease.");

                long peak = 0; int peakEntries = 0;
                for (int i = 0; i < meshes.Length; i++)
                {
                    Need(RoaWorldMapHeightCache.TryHeight(meshes[i], bindings[i], .5f, .5f, out float height) && height == i + 1,
                        "LRU indexed query changed a height.");
                    peak = Math.Max(peak, RoaWorldMapHeightCache.RetainedBytes); peakEntries = Math.Max(peakEntries, RoaWorldMapHeightCache.Count);
                    Need(RoaWorldMapHeightCache.Count <= RoaWorldMapHeightCache.MaximumEntries
                        && RoaWorldMapHeightCache.RetainedBytes + RoaWorldMapHeightCache.ReservedPrefetchBytes <= RoaWorldMapHeightCache.BudgetBytes,
                        "Mixed shared cache exceeded its entry/byte limit.");
                    Need(RoaWorldMapMeshHeightIndex.LiveGeometryLeases - leases == RoaWorldMapHeightCache.IndexedCount,
                        "LRU eviction retained a displaced geometry lease.");
                }
                RoaWorldMapHeightCache.Clear();
                Need(RoaWorldMapMeshHeightIndex.LiveGeometryLeases == leases && RoaWorldMapHeightCache.Count == 0
                    && RoaWorldMapHeightCache.RetainedBytes == 0, "Shared clear retained native or legacy entries.");

                assets.Remove(entries[0].ResourceKey);
                var missing = RoaWorldMapHeightCatalog.BindForProbe(meshes[0], entries[0].Context);
                Need(RoaWorldMapHeightCache.TryHeight(meshes[0], missing, .5f, .5f, out float fallback) && fallback == 1
                    && !missing.Matches(meshes[0]) && !string.IsNullOrEmpty(missing.FailureReason), "Missing index did not fail closed into protected sampling.");
                RoaWorldMapHeightCache.Clear();
                byte[] corruptBytes = assets[entries[1].ResourceKey].bytes; corruptBytes[0] ^= 1;
                TextAsset corrupt = Asset(corruptBytes); owned.Add(corrupt); assets[entries[1].ResourceKey] = corrupt;
                var malformed = RoaWorldMapHeightCatalog.BindForProbe(meshes[1], entries[1].Context);
                Need(RoaWorldMapHeightCache.TryHeight(meshes[1], malformed, .5f, .5f, out fallback) && fallback == 2
                    && RoaWorldMapMeshHeightIndex.LiveGeometryLeases == leases, "Rejected index leaked a lease or changed fallback height.");
                Need(RoaWorldMapHeightCache.ResourceLoadCount == resourceLoads, "Synthetic override performed real Resources IO.");
                RoaWorldMapHeightCache.Clear();

                // Component callers must use the same shared fallback budget,
                // including exterior holes and maximum-height covers.
                var host = new GameObject("UnsavedHeightRoutingProbe") { hideFlags = HideFlags.DontSave }; owned.Add(host);
                var sector = host.AddComponent<RoaWorldMapSectorAppearance>();
                sector.MapMin = Vector2.zero; sector.MapMax = new Vector2(2, 2); sector.DesktopGround = meshes[0]; sector.SurfaceCovers = new[] { meshes[1] };
                Need(sector.TryHeight(new Vector2(.5f, .5f), out float covered) && covered == 2, "Sector cover routing changed its highest surface.");
                var exteriorHost = new GameObject("UnsavedExteriorRoutingProbe") { hideFlags = HideFlags.DontSave }; owned.Add(exteriorHost);
                var exterior = exteriorHost.AddComponent<RoaWorldExteriorSurface>(); exterior.DesktopMesh = meshes[2];
                Need(exterior.TryHeight(new Vector2(195, 145), out float exteriorHeight) && exteriorHeight == 3,
                    "Exterior coordinate mapping changed when entering the shared cache.");
                Need(!exterior.TryHeight(new Vector2(250, 250), out _), "Exterior fallback filled an actual mesh hole/outside area.");
                Need(RoaWorldMapHeightCache.Count == 3 && RoaWorldMapHeightCache.IndexedCount == 0,
                    "Component routing retained an exterior-owned sampler outside the shared cache.");
                RoaWorldMapHeightCache.Clear();
                Need(RoaWorldMapMeshHeightIndex.LiveGeometryLeases == leases, "Integration probe leaked source geometry leases.");
                report["status"] = "PASS"; report["sources"] = meshes.Length; report["peakRetainedBytes"] = peak; report["peakEntries"] = peakEntries;
                report["referenceReplacementFallsBack"] = true; report["sharedLegacyAndIndexedLru"] = true; report["compatibilityGetReleasesIndex"] = true;
                report["prefetchUsesSharedAdmission"] = true; report["missingAndMalformedFallback"] = true;
                report["sectorCoversAndExteriorShareBudget"] = true; report["realResourceLoads"] = RoaWorldMapHeightCache.ResourceLoadCount - resourceLoads;
                report["nativeLeasesAfterDisposal"] = RoaWorldMapMeshHeightIndex.LiveGeometryLeases - leases;
            }
            catch (Exception error) { report["status"] = "FAIL"; report["error"] = error.ToString(); throw; }
            finally
            {
                RoaWorldMapHeightCache.Clear(); scope?.Dispose();
                foreach (Object value in owned) if (value != null) Object.DestroyImmediate(value);
                Directory.CreateDirectory("Logs"); File.WriteAllText("Logs/world-map-height-integration-probe.json", report.ToString());
                Debug.Log("[WORLD MAP HEIGHT INTEGRATION] " + report.ToString(Newtonsoft.Json.Formatting.None));
            }
        }
    }
}
#endif
