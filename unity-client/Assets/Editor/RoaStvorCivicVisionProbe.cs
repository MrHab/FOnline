#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Kromka.Authoring;
using Kromka.EditorTools;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Reads saved civic markers in a preview; repairs only six absent vision fields.</summary>
    public static class RoaStvorCivicVisionProbe
    {
        private const string ScenePath = "Assets/Scenes/Kromka/Locations/sluiceCity.unity";
        private static readonly string[] Ids = {
            "stvor_clinic", "stvor_townhall", "stvor_warehouse",
            "stvor_warehouse_cargo_east", "stvor_warehouse_cargo_south", "stvor_warehouse_rack_east"
        };

        [MenuItem("Realm of Ashes/Stvor/Checks/Saved civic vision (read only preview)")]
        public static void Verify() => Inspect(false);

        [MenuItem("Realm of Ashes/Stvor/Repair only six missing civic vision fields")]
        public static void RepairMissing() => Inspect(true);

        private static void Inspect(bool repair)
        {
            Need(!EditorApplication.isPlayingOrWillChangePlaymode, "Saved civic vision needs Edit mode.");
            string repo = Path.GetFullPath(Path.Combine(Application.dataPath, "../.."));
            string dataPath = Path.Combine(repo, "data/locations/sluiceCity.json");
            string layoutPath = Path.Combine(repo, "data/kromka/stvor-civic-layout.json");
            byte[] beforeBytes = File.ReadAllBytes(dataPath);
            string before = File.ReadAllText(dataPath), sceneHash = Hash(ScenePath), layoutHash = Hash(layoutPath);
            var city = JObject.Parse(before);
            var layout = JObject.Parse(File.ReadAllText(layoutPath));
            Need(city.Value<string>("id") == "sluiceCity" && layout.Value<string>("locationId") == "sluiceCity", "Wrong city/layout.");
            JObject protectedBefore = WithoutScopedVision(city);
            string output = Environment.GetEnvironmentVariable("ROA_STVOR_VISION_PROBE_OUT");
            if (string.IsNullOrEmpty(output)) output = Path.GetFullPath("Logs/stvor-civic-vision-probe.json");
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output)));
            var report = new JObject { ["status"] = "RUNNING", ["mode"] = repair ? "repair-missing-only" : "verify", ["objects"] = new JArray(), ["repairedIds"] = new JArray() };
            try
            {
                Scene preview = EditorSceneManager.OpenPreviewScene(ScenePath);
                string after = before;
                try
                {
                    var location = preview.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<RoaUnityLocationScene>(true)).Single();
                    Need(location.LocationId == "sluiceCity", "Preview contains another location.");
                    var markers = location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true);
                    var rows = ((JArray)city["objects"]).OfType<JObject>().ToArray();
                    var specs = ((JArray)layout["buildings"]).Concat((JArray)layout["props"]).OfType<JObject>().ToArray();
                    foreach (string id in Ids)
                    {
                        var row = rows.Single(value => value.Value<string>("id") == id);
                        var marker = markers.Single(value => value.StableObjectId == id);
                        var spec = specs.Single(value => value.Value<string>("id") == id);
                        ValidateSavedLayout(marker, row, spec, layout);
                        JObject expected = RoaStvorCivicBaker.ExportedVision(marker);
                        if (row["vision"] == null && repair)
                        {
                            after = InsertMissingVision(after, id, expected);
                            ((JArray)report["repairedIds"]).Add(id);
                        }
                        else Need(JToken.DeepEquals(row["vision"], expected), "Explicit vision differs from saved marker: " + id);
                        ((JArray)report["objects"]).Add(new JObject {
                            ["id"] = id, ["blocksMovement"] = marker.BlocksMovement, ["blocksVision"] = marker.BlocksVision,
                            ["lowCover"] = marker.ProvidesLowCover, ["vision"] = expected,
                            ["layoutAndTransformMatch"] = true, ["collisionPartCount"] = (row["collisionParts"] as JArray)?.Count ?? 0
                        });
                    }
                    VerifyProducerExports(preview);
                    report["producerCases"] = 4;
                    report["canonicalVisionCases"] = 3;
                }
                finally { EditorSceneManager.ClosePreviewScene(preview); }

                var result = JObject.Parse(after);
                Need(JToken.DeepEquals(protectedBefore, WithoutScopedVision(result)), "Vision correction changed unrelated data.");
                Need(Hash(ScenePath) == sceneHash && Hash(layoutPath) == layoutHash, "Inspection changed the saved scene or civic layout.");
                Need(File.ReadAllText(dataPath) == before, "City changed concurrently; refusing to overwrite it.");
                if (after != before)
                {
                    bool bom = beforeBytes.Length >= 3 && beforeBytes[0] == 0xef && beforeBytes[1] == 0xbb && beforeBytes[2] == 0xbf;
                    File.WriteAllText(dataPath, after, new UTF8Encoding(bom));
                }
                Need(JToken.DeepEquals(protectedBefore, WithoutScopedVision(JObject.Parse(File.ReadAllText(dataPath)))), "Saved correction changed protected data.");
                if (!repair) Need(beforeBytes.SequenceEqual(File.ReadAllBytes(dataPath)), "Read-only probe wrote city data.");
                report["status"] = "PASS"; report["sceneUnchanged"] = true; report["layoutUnchanged"] = true;
                report["unrelatedDataUnchanged"] = true; report["sceneSHA256"] = sceneHash;
                File.WriteAllText(output, report.ToString(Formatting.Indented));
                Debug.Log("[STVOR CIVIC VISION] PASS: six saved markers/layouts, producer sight contracts, exact scoped data preservation.");
            }
            catch (Exception error)
            {
                report["status"] = "FAIL"; report["error"] = error.ToString();
                File.WriteAllText(output, report.ToString(Formatting.Indented));
                throw;
            }
        }

        private static void ValidateSavedLayout(KromkaPlacedObjectAuthoring marker, JObject row, JObject spec, JObject layout)
        {
            string id = marker.StableObjectId;
            Need(marker.gameObject.activeInHierarchy && marker.Role == "structure" && marker.GameplayTags.Contains("stvor-civic"), "Wrong or inactive civic marker: " + id);
            Need(marker.ServerArchetypeId == row.Value<string>("model"), "Saved marker model differs: " + id);
            Need(marker.BlocksMovement == KromkaWorldSceneExporter.CollisionBlocksMovement(row.Value<string>("collision")), "Saved movement flag differs: " + id);
            Need(Vector3.Distance(marker.transform.position, V(row["position"])) <= .0011f, "Saved position differs: " + id);
            Need(Vector3.Distance(marker.transform.lossyScale, V(row["scale"])) <= .0011f, "Saved authored scale differs: " + id);
            Need(Quaternion.Angle(marker.transform.rotation, Quaternion.Euler(V(row["rotation"]) * Mathf.Rad2Deg)) <= .12f, "Saved rotation differs: " + id);
            float floor = spec.Value<float?>("floor") ?? ((JArray)layout["buildings"]).OfType<JObject>().Single(value => value.Value<string>("id") == spec.Value<string>("building")).Value<float>("floor");
            Need(Mathf.Abs(marker.transform.position.x - spec.Value<float>("x")) <= .0011f
                && Mathf.Abs(marker.transform.position.z - spec.Value<float>("z")) <= .0011f
                && Mathf.Abs(marker.transform.position.y - floor) <= .0011f, "Saved marker differs from the authored civic layout: " + id);
            Need(Quaternion.Angle(marker.transform.rotation, Quaternion.Euler(0, spec.Value<float?>("yaw") ?? 0, 0)) <= .12f, "Layout rotation differs: " + id);
            if (spec["prefab"] != null) Need(row.Value<string>("nativePrefab") == spec.Value<string>("prefab"), "Saved native prefab differs: " + id);
            Need((row["collisionParts"] as JArray)?.Count > 0, "Civic solid lost its authored collision parts: " + id);
        }

        private static void VerifyProducerExports(Scene preview)
        {
            foreach (Type producer in new[] { typeof(RoaStvorCivicBaker), typeof(RoaStvorWarehouseContents) })
            foreach (bool solid in new[] { false, true })
            {
                var host = new GameObject("CivicVisionProducerFixture");
                SceneManager.MoveGameObjectToScene(host, preview);
                try
                {
                    if (solid) host.AddComponent<BoxCollider>().size = new Vector3(2, 2, 2);
                    var row = new JObject { ["id"] = "vision-probe", ["model"] = "cargoStack", ["tags"] = new JArray("stvor-civic"), ["vision"] = new JObject { ["blocks"] = !solid }, ["preserved"] = new JObject { ["value"] = 7 } };
                    producer.GetMethod("Finish", BindingFlags.Static | BindingFlags.NonPublic).Invoke(null, new object[] { host, row, 0f });
                    Need(JToken.DeepEquals(row["vision"], new JObject { ["blocks"] = solid }), producer.Name + " omitted or retained stale vision.");
                    Need(row["preserved"]?.Value<int>("value") == 7, "Producer vision update lost unrelated row metadata.");
                }
                finally { Object.DestroyImmediate(host); }
            }

            var fixture = new GameObject("CivicVisionCanonicalFixture");
            SceneManager.MoveGameObjectToScene(fixture, preview);
            try
            {
                var marker = fixture.AddComponent<KromkaPlacedObjectAuthoring>();
                var box = fixture.AddComponent<BoxCollider>(); box.size = new Vector3(2, 2, 2);
                var export = typeof(KromkaWorldSceneExporter).GetMethod("ExportObject", BindingFlags.Static | BindingFlags.NonPublic);
                foreach (string mode in new[] { "blocked", "open", "cover" })
                {
                    bool movement = mode != "open", blocks = mode == "blocked";
                    box.enabled = movement;
                    marker.Configure("vision-probe", "cargoStack", "structure", Array.Empty<string>(), false, movement, blocks, mode == "cover");
                    var canonical = (JObject)export.Invoke(null, new object[] { marker, null });
                    Need(JToken.DeepEquals(canonical["vision"], RoaStvorCivicBaker.ExportedVision(marker)), "Civic vision differs from canonical " + mode + " export.");
                }
            }
            finally { Object.DestroyImmediate(fixture); }
        }

        private static string InsertMissingVision(string source, string id, JObject vision)
        {
            string needle = "      \"id\": \"" + id + "\",";
            int start = source.IndexOf(needle, StringComparison.Ordinal);
            Need(start >= 0 && source.IndexOf(needle, start + needle.Length, StringComparison.Ordinal) < 0, "Ambiguous city row for scoped repair: " + id);
            int end = source.IndexOf('\n', start);
            Need(end >= 0, "Missing city row newline: " + id);
            string newline = end > 0 && source[end - 1] == '\r' ? "\r\n" : "\n";
            string[] lines = vision.ToString(Formatting.Indented).Replace("\r\n", "\n").Split('\n');
            string inserted = "      \"vision\": " + lines[0] + newline
                + string.Join(newline, lines.Skip(1).Select(line => "      " + line)) + "," + newline;
            return source.Insert(end + 1, inserted);
        }

        private static JObject WithoutScopedVision(JObject source)
        {
            var clone = (JObject)source.DeepClone();
            foreach (JObject row in ((JArray)clone["objects"]).OfType<JObject>())
                if (Ids.Contains(row.Value<string>("id"), StringComparer.Ordinal)) row.Remove("vision");
            return clone;
        }
        private static Vector3 V(JToken value) => new Vector3(value.Value<float>("x"), value.Value<float>("y"), value.Value<float>("z"));
        private static string Hash(string path) { using var hash = SHA256.Create(); return BitConverter.ToString(hash.ComputeHash(File.ReadAllBytes(path))).Replace("-", "").ToLowerInvariant(); }
        private static void Need(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
    }
}
#endif
