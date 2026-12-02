#if UNITY_EDITOR
using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace RealmOfAshes.EditorTools
{
    public static class RoaRuntimeSectorWaterProbe
    {
        private static void Need(bool value, string message) { if (!value) throw new InvalidOperationException(message); }

        [MenuItem("Realm of Ashes/Check streaming runtime sector water")]
        public static void Run()
        {
            string output = Environment.GetEnvironmentVariable("ROA_RUNTIME_WATER_PROBE_OUT");
            if (string.IsNullOrEmpty(output)) output = Path.GetFullPath("Logs/runtime-sector-water-probe.json");
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output)));
            var report = new JObject { ["status"] = "RUNNING" };
            try {
                Check(report);
                report["status"] = "PASS";
                File.WriteAllText(output, report.ToString());
                Debug.Log("[RUNTIME WATER] PASS: " + report.ToString(Newtonsoft.Json.Formatting.None));
                if (Application.isBatchMode) EditorApplication.Exit(0);
            }
            catch (Exception error) {
                report["status"] = "FAIL"; report["error"] = error.ToString();
                File.WriteAllText(output, report.ToString()); Debug.LogException(error);
                if (Application.isBatchMode) EditorApplication.Exit(1); else throw;
            }
        }

        private static void Check(JObject report)
        {
            var catalog = new RoaRuntimeSectorCatalog();
            var water = new RoaRuntimeSectorWater(catalog);
            Need(catalog.LoadedCount == 0, "Water header construction loaded full profiles");
            long samples = 0, triangles = 0, shoreSamples = 0;
            int documents = 0;
            foreach (var header in catalog.Headers.OrderBy(p => p.locationId, StringComparer.Ordinal)) {
                var projected = water.Find(header.locationId);
                Need(ReferenceEquals(projected, water.Find(header.zoneId)), "Zone/location aliases diverged");
                Need(catalog.LoadedCount == 0 && water.FullProfileCount == 0, "Water lookup invoked full profile loader");
                try {
                    // The full player decoder is the independent numerical oracle.
                    // One document is retained at a time; its WaterAt index is cleared below.
                    var full = catalog.Find(header.locationId);
                    Need(catalog.LoadedCount == 1, "Full oracle retained multiple runtime documents");
                    foreach (string field in new[] { "zoneId", "locationId", "width", "depth", "mapMinX", "mapMinY", "mapSpan", "gain", "datum", "waterVertices", "waterIndices", "waterEdges", "hydroCuts" }) {
                        var f = typeof(RoaSectorSurface.Profile).GetField(field);
                        EqualFields(f.GetValue(full), f.GetValue(projected), header.locationId + "/" + field);
                    }
                    Need(projected.roads == null && projected.groundLattice == null && projected.surfacePatches == null
                        && projected.solvedDryRoadRetainingMeshes == null && projected.railInfrastructure == null,
                        "Water projection retained non-water geometry");
                    void Compare(float x, float z) {
                        var a = RoaSectorSurface.WaterAt(full, x, z);
                        var b = RoaSectorSurface.WaterAt(projected, x, z);
                        Need(a.Inside == b.Inside && a.Height.Equals(b.Height) && a.Distance.Equals(b.Distance)
                            && a.BankHeight.Equals(b.BankHeight) && a.BankX.Equals(b.BankX) && a.BankZ.Equals(b.BankZ)
                            && a.BankT.Equals(b.BankT)
                            && (a.BankProfile == null ? b.BankProfile == null : b.BankProfile != null && JsonUtility.ToJson(a.BankProfile) == JsonUtility.ToJson(b.BankProfile)),
                            "WaterAt changed " + header.locationId + " at " + x + "," + z);
                        samples++;
                    }
                    for (int i = 0; i < full.waterIndices.Length; i += 3) {
                        var a = full.waterVertices[full.waterIndices[i]];
                        var b = full.waterVertices[full.waterIndices[i + 1]];
                        var c = full.waterVertices[full.waterIndices[i + 2]];
                        Compare((a.x + b.x + c.x) / 3, (a.z + b.z + c.z) / 3); triangles++;
                    }
                    foreach (var edge in full.waterEdges) {
                        var normal = new Vector2(-(edge.b.z - edge.a.z), edge.b.x - edge.a.x).normalized;
                        foreach (float t in new[] { 0f, .5f, 1f }) foreach (float offset in new[] { -2f, -.01f, 0f, .01f, 2f }) {
                            Compare(Mathf.Lerp(edge.a.x, edge.b.x, t) + normal.x * offset,
                                Mathf.Lerp(edge.a.z, edge.b.z, t) + normal.y * offset); shoreSamples++;
                        }
                    }
                    foreach (float x in new[] { -full.width / 2, 0f, full.width / 2 })
                        foreach (float z in new[] { -full.depth / 2, 0f, full.depth / 2 }) Compare(x, z);
                    documents++;
                }
                finally {
                    catalog.ReleaseProfiles();
                    // WaterAt intentionally caches by Profile. The editor-only oracle
                    // must not retain 197 full profiles while testing a water-only reader.
                    var indexes = (IDictionary)typeof(RoaSectorSurface).GetField("WaterIndexes", BindingFlags.Static | BindingFlags.NonPublic).GetValue(null);
                    indexes.Clear();
                }
                GC.Collect();
            }
            Need(documents == 197 && water.LoadedCount == documents && catalog.LoadedCount == 0, "Runtime water coverage/full-loader count mismatch");
            CheckMalformed();
            report["documents"] = documents; report["samples"] = samples; report["triangleCentroids"] = triangles;
            report["shoreSamples"] = shoreSamples; report["sourceBytesRead"] = water.ReadBytes;
            report["projectedCharacters"] = water.ProjectedCharacters; report["fullProfileLoadedCount"] = catalog.LoadedCount;

            var scene = EditorSceneManager.OpenScene(Kromka.KromkaLocationSceneCatalog.WorldMapScenePath, OpenSceneMode.Single);
            var wall = scene.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<RoaWorldPerimeterWall>(true))
                .Single(w => string.IsNullOrEmpty(w.LocationId));
            var storm = RoaBoundaryStorm.Ensure(wall);
            storm.Rebuild();
            Need(storm.GlobalWaterLoadedCount > 0 && storm.GlobalWaterFullProfileCount == 0,
                "Actual global storm did not use the water-only provider");
            Need(storm.DesktopVertices > 0 && storm.MobileVertices > 0, "Global storm fog missing");
            report["globalStormWaterProfiles"] = storm.GlobalWaterLoadedCount;
            report["globalStormFullProfiles"] = storm.GlobalWaterFullProfileCount;
            report["globalStormDesktopVertices"] = storm.DesktopVertices;
            report["globalStormMobileVertices"] = storm.MobileVertices;
        }

        private static void EqualFields(object a, object b, string path)
        {
            Need((a == null) == (b == null), "Water field presence changed " + path);
            if (a == null) return;
            Need(a.GetType() == b.GetType(), "Water field type changed " + path);
            if (a is float x && b is float y) {
                Need(BitConverter.ToInt32(BitConverter.GetBytes(x), 0) == BitConverter.ToInt32(BitConverter.GetBytes(y), 0),
                    "Water Float32 bits changed " + path); return;
            }
            if (a.GetType().IsPrimitive || a is string) { Need(a.Equals(b), "Water value changed " + path); return; }
            if (a is Array aa && b is Array bb) {
                Need(aa.Length == bb.Length, "Water array length changed " + path);
                for (int i = 0; i < aa.Length; i++) EqualFields(aa.GetValue(i), bb.GetValue(i), path + "/" + i);
                return;
            }
            foreach (var field in a.GetType().GetFields(BindingFlags.Public | BindingFlags.Instance))
                EqualFields(field.GetValue(a), field.GetValue(b), path + "/" + field.Name);
        }

        private static void CheckMalformed()
        {
            const string midpoint = "{\"zoneId\":\"test\",\"locationId\":\"test\",\"width\":320,\"depth\":320,\"mapSpan\":20,\"gain\":160,\"waterVertices\":[{\"x\":0,\"z\":-94.995510101318360000000000000000000000,\"h\":0}],\"waterIndices\":[],\"waterEdges\":[],\"hydroCuts\":[],\"ignored\":{\"escaped\":\"brackets } ] and quote \\\"\",\"nested\":[true,false,null,1.23e-14]}}";
            using (var stream = new MemoryStream(Encoding.UTF8.GetBytes(midpoint))) {
                var minimal = RoaRuntimeSectorWater.Decode(stream);
                var full = JsonUtility.FromJson<RoaSectorSurface.Profile>(midpoint);
                EqualFields(full.waterVertices, minimal.waterVertices, "verbatim Float32 midpoint regression");
            }
            foreach (string text in new[] { "{", "{}", "{\"zoneId\":\"a\",\"zoneId\":\"b\"}", "{} {}", "{\"ignored\":{\"x\":}}", "{\"ignored\":[1,]}", "{\"ignored\":01}" }) {
                bool threw = false;
                try { using (var stream = new MemoryStream(Encoding.UTF8.GetBytes(text))) RoaRuntimeSectorWater.Decode(stream); }
                catch (Exception) { threw = true; }
                Need(threw, "Malformed water input was accepted");
            }
        }
    }
}
#endif
