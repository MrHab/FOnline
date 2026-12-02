using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Kromka;
using Kromka.Authoring;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    // Measures gameplay reservations. These records are deliberately not visual bounds.
    public static class RoaEcologicalFunctionalInputProbe
    {
        static readonly HashSet<string> Humanoids = new HashSet<string>(StringComparer.Ordinal)
            { "traderNpc", "wastelandSettler", "caravanMerchant" };
        static string Hash(byte[] bytes) { using (var h = SHA256.Create()) return BitConverter.ToString(h.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant(); }
        // JSON has one number domain. Node's JSON.stringify emits 14 for an
        // authored 14.0; Newtonsoft distinguishes Integer/Float token kinds.
        // Compare numeric values without weakening property or value guards.
        static bool Equivalent(JToken a, JToken b)
        {
            if (a == null || b == null) return a == b;
            bool an = a.Type == JTokenType.Integer || a.Type == JTokenType.Float;
            bool bn = b.Type == JTokenType.Integer || b.Type == JTokenType.Float;
            if (an && bn) return a.Value<double>().Equals(b.Value<double>());
            if (a is JObject ao && b is JObject bo)
                return ao.Count == bo.Count && ao.Properties().All(p => bo.TryGetValue(p.Name, out JToken v) && Equivalent(p.Value, v));
            if (a is JArray aa && b is JArray ba)
                return aa.Count == ba.Count && aa.Select((v, i) => Equivalent(v, ba[i])).All(v => v);
            return JToken.DeepEquals(a, b);
        }
        static string Project(string repo, string relative)
        {
            if (Path.IsPathRooted(relative)) throw new InvalidOperationException("Absolute dependency path");
            var file = Path.GetFullPath(Path.Combine(repo, relative));
            if (!file.StartsWith(repo.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Dependency escaped checkout");
            return file;
        }
        static void Verify(string repo, JArray bindings)
        {
            foreach (JObject b in bindings)
                if (Hash(File.ReadAllBytes(Project(repo, b.Value<string>("file")))) != b.Value<string>("sha256"))
                    throw new InvalidOperationException("Functional input changed: " + b.Value<string>("file"));
        }
        public static void Run()
        {
            try
            {
                string input = Environment.GetEnvironmentVariable("ROA_ECOLOGICAL_FUNCTIONAL_REQUEST");
                string output = Environment.GetEnvironmentVariable("ROA_ECOLOGICAL_FUNCTIONAL_OUT");
                if (string.IsNullOrWhiteSpace(input) || string.IsNullOrWhiteSpace(output)) throw new InvalidOperationException("Functional request/output required");
                byte[] requestBytes = File.ReadAllBytes(input); var request = JObject.Parse(System.Text.Encoding.UTF8.GetString(requestBytes));
                if (request.Value<string>("schema") != "roa.ecologicalFunctionalInputRequest.v1" || request.Value<string>("frame") != "world-metres-unit-runtime-root")
                    throw new InvalidOperationException("Invalid functional input request/frame");
                string repo = Path.GetFullPath(Path.Combine(Application.dataPath, "../.."));
                var bindings = (JArray)request["bindings"]; Verify(repo, bindings);
                var bodies = new List<object>(); var hazards = new List<object>(); var ids = new HashSet<string>(StringComparer.Ordinal);
                foreach (JObject row in (JArray)request["rows"])
                {
                    string zone = row.Value<string>("zoneId"), id = row.Value<string>("id"), kind = row.Value<string>("classification");
                    if (!ids.Add(zone + "/" + id)) throw new InvalidOperationException("Duplicate functional row");
                    JObject definition = JObject.Parse(File.ReadAllText(Project(repo, row.Value<string>("sourceFile"))));
                    JObject source = ((JArray)definition["objects"]).OfType<JObject>().Single(o => o.Value<string>("id") == id);
                    if (!Equivalent(source, row["sourceRow"])) throw new InvalidOperationException("Canonical row changed: " + id);
                    if (kind == "runtime-actor-body")
                    {
                        string model = source.Value<string>("model");
                        if (source["entity"]?.Value<string>("kind") != "npc" || !Humanoids.Contains(model)
                            || !RoaEnemyModels.IsUnifiedHumanoid(model, "", "")) throw new InvalidOperationException("Unknown runtime body: " + id);
                        GameObject root = new GameObject("EcologyBodyMeasurement_" + id);
                        try
                        {
                            root.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity); root.transform.localScale = Vector3.one;
                            var profile = RoaEnemies.PresentationBodyProfile(model, true);
                            CapsuleCollider body = RoaEnemies.InstallPresentationBody(root, profile, out Rigidbody rigidbody);
                            Physics.SyncTransforms(); Bounds b = body.bounds;
                            if (body.direction != 1 || !body.enabled || body.isTrigger || rigidbody == null || !rigidbody.isKinematic || b.size.x <= 0 || b.size.z <= 0)
                                throw new InvalidOperationException("Invalid actual runtime capsule: " + id);
                            bodies.Add(new { zoneId = zone, id, classification = kind, model, sourceFile = row.Value<string>("sourceFile"),
                                sourceObjectsFingerprint = row.Value<string>("sourceObjectsFingerprint"), frame = "world-metres-unit-runtime-root",
                                runtimeScaleApplied = 1f, runtimeScaleProof = "unit-body-only-live-snapshot-scale-not-measured", visualBoundsMeasured = false,
                                radius = body.radius, height = body.height, centerY = body.center.y,
                                centerX = b.center.x, centerZ = b.center.z, halfX = b.extents.x, halfZ = b.extents.z, minY = b.min.y, maxY = b.max.y });
                        }
                        finally { Object.DestroyImmediate(root); }
                    }
                    else if (kind == "nonrendered-anomaly-anchor")
                    {
                        string location = row.Value<string>("locationId"), scenePath = KromkaLocationSceneCatalog.ScenePath(location);
                        if (scenePath != row.Value<string>("scenePath")) throw new InvalidOperationException("Anomaly scene frame changed");
                        EditorSceneManager.OpenScene(scenePath);
                        var marker = Object.FindObjectsByType<KromkaPlacedObjectAuthoring>(FindObjectsInactive.Include, FindObjectsSortMode.None).Single(m => m.StableObjectId == id);
                        var anomaly = marker.GetComponent<KromkaAnomalyAuthoring>();
                        JObject field = (JObject)row["anomalyField"];
                        JObject locationCatalogue = JObject.Parse(File.ReadAllText(Project(repo, "data/kromka/locations.json")));
                        JObject actualLocation = ((JArray)locationCatalogue["locations"]).OfType<JObject>().Single(l => l.Value<string>("id") == location);
                        JObject actualField = ((JArray)actualLocation["anomalyFields"]).OfType<JObject>().Single(f => f.Value<string>("id") == id);
                        if (!Equivalent(actualField, field)) throw new InvalidOperationException("Authored hazard field changed");
                        if (source.Value<string>("role") != "anomaly" || anomaly == null || anomaly.StableAnomalyId != id || anomaly.AnomalyTypeId != source.Value<string>("model")
                            || marker.GetComponentsInChildren<Renderer>(true).Length != 0 || anomaly.Radius <= 0
                            || (marker.transform.lossyScale - Vector3.one).sqrMagnitude > 1e-8f
                            || Math.Abs(anomaly.Radius - field.Value<float>("radius")) > 1e-5
                            || Math.Abs(marker.transform.position.x - field.Value<float>("x")) > 1e-4
                            || Math.Abs(marker.transform.position.z - field.Value<float>("z")) > 1e-4)
                            throw new InvalidOperationException("Unresolved nonrendered hazard: " + id);
                        hazards.Add(new { zoneId = zone, locationId = location, id, classification = kind, model = anomaly.AnomalyTypeId,
                            sourceFile = row.Value<string>("sourceFile"), sourceObjectsFingerprint = row.Value<string>("sourceObjectsFingerprint"),
                            frame = "local-scene-world-XZ-metres", x = marker.transform.position.x, z = marker.transform.position.z, radius = anomaly.Radius,
                            rendererCount = 0, visualBoundsMeasured = false, heightExtentMeasured = false });
                    }
                    else throw new InvalidOperationException("Unsupported functional class: " + kind);
                }
                Verify(repo, bindings);
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output)));
                File.WriteAllText(output, JsonConvert.SerializeObject(new { schema = "roa.ecologicalFunctionalInputs.v1", requestSHA256 = Hash(requestBytes),
                    frame = "world-metres-unit-runtime-root", bindings, bodies, hazards, wholeWorldAccepted = false, sceneSavePerformed = false }, Formatting.Indented));
                Debug.Log("[ECOLOGY FUNCTIONAL INPUTS] Measured " + bodies.Count + " actual capsules and " + hazards.Count + " explicit hazard anchors; scenes not saved.");
                if (Application.isBatchMode) EditorApplication.Exit(0);
            }
            catch (Exception error) { Debug.LogException(error); if (Application.isBatchMode) EditorApplication.Exit(1); else throw; }
        }
    }
}
