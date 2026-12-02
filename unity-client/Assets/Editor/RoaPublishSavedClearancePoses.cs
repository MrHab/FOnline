using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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
    public static class RoaPublishSavedClearancePoses
    {
        public static void Run()
        {
            try
            {
                string input = Environment.GetEnvironmentVariable("ROA_CLEARANCE_POSE_PLAN");
                string expectedHash = Environment.GetEnvironmentVariable("ROA_CLEARANCE_POSE_PLAN_SHA256");
                string project = Environment.GetEnvironmentVariable("ROA_CLEARANCE_EXPECTED_PROJECT");
                string output = Environment.GetEnvironmentVariable("ROA_CLEARANCE_POSE_OUT");
                Need(!string.IsNullOrEmpty(input) && !string.IsNullOrEmpty(output) && !string.IsNullOrEmpty(project), "Explicit staged project, plan, and receipt required");
                string actualProject = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
                Need(string.Equals(actualProject, Path.GetFullPath(project), StringComparison.OrdinalIgnoreCase), "Wrong staged project for publication");
                Need(!EditorApplication.isPlayingOrWillChangePlaymode, "Exit Play before publishing poses");
                Need(RoaSectorGroundLatticeExport.Digest(input) == expectedHash, "Clearance plan binding differs");
                var plan = JObject.Parse(File.ReadAllText(input));
                Need(plan.Value<string>("schema") == "roa.savedClearanceQualifiedPlan.v1", "Unknown clearance plan");
                var moves = ((JArray)plan["rows"]).OfType<JObject>().Where(row => row.Value<string>("decision") == "move").ToArray();
                Need(moves.Length > 0 && moves.Select(row => row.Value<string>("zoneId") + "/" + row.Value<string>("id")).Distinct().Count() == moves.Length, "Missing or duplicate moves");
                var scopes = moves.GroupBy(row => row.Value<string>("scenePath")).Select(scope => scope.ToArray()).ToArray();
                foreach (var rows in scopes) Apply(rows, actualProject, false);
                Need(RoaSectorGroundLatticeExport.Digest(input) == expectedHash, "Clearance plan changed during preflight");
                var receipts = scopes.Select(rows => Apply(rows, actualProject, true)).ToArray();
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output)));
                File.WriteAllText(output, JsonConvert.SerializeObject(new { status = "SAVED_AND_REOPENED", planSHA256 = expectedHash, receipts }, Formatting.Indented));
                if (Application.isBatchMode) EditorApplication.Exit(0);
            }
            catch (Exception error)
            {
                Debug.LogException(error);
                if (Application.isBatchMode) EditorApplication.Exit(1);
                else throw;
            }
        }

        static object Apply(JObject[] rows, string project, bool save)
        {
            string locationId = rows[0].Value<string>("locationId"), zoneId = rows[0].Value<string>("zoneId");
            string scenePath = rows[0].Value<string>("scenePath"), definitionPath = rows[0].Value<string>("definitionPath");
            string sceneAbsolute = Path.GetFullPath(Path.Combine(project, scenePath));
            string definitionAbsolute = Path.GetFullPath(Path.Combine(project, "..", definitionPath));
            string sceneHash = RoaSectorGroundLatticeExport.Digest(sceneAbsolute);
            string definitionHash = RoaSectorGroundLatticeExport.Digest(definitionAbsolute);
            Need(scenePath == Kromka.KromkaLocationSceneCatalog.ScenePath(locationId), "Clearance scene location differs");
            Need(definitionPath == (locationId == zoneId ? "data/zones/authored/" : "data/locations/") + locationId + ".json", "Clearance definition location differs");
            Need(rows.All(row => row.Value<string>("zoneId") == zoneId && row.Value<string>("locationId") == locationId
                && row.Value<string>("sceneSHA256") == sceneHash && row.Value<string>("definitionSHA256") == definitionHash), "Saved source changed after clearance qualification " + scenePath);
            var scene = EditorSceneManager.OpenScene(scenePath);
            var location = Object.FindFirstObjectByType<RoaUnityLocationScene>();
            Need(location != null && location.LocationId == locationId, "Loaded clearance scene has different owner");
            var data = JObject.Parse(File.ReadAllText(definitionAbsolute));
            var objects = ((JArray)data["objects"]).OfType<JObject>().ToDictionary(row => row.Value<string>("id"));
            var moved = new HashSet<string>(rows.Select(row => row.Value<string>("id")), StringComparer.Ordinal);
            string unchanged = SceneState(scene, moved);
            var collisions = new Dictionary<string, JObject>(StringComparer.Ordinal);
            var results = new List<object>();
            foreach (var move in rows)
            {
                string id = move.Value<string>("id");
                var row = objects[id];
                Need(move.Value<bool>("optional") && ((JArray)move["protectedReferences"]).Count == 0
                    && row.Value<string>("model") == move.Value<string>("model") && row["interactive"] == null
                    && row["entity"] == null && row["resourceType"] == null && row.Value<bool?>("nativeSupport") != true,
                    "Protected clearance object " + id);
                foreach (var token in ((JObject)move["sourceAssets"]).Properties())
                {
                    string asset = token.Name;
                    string raw = token.Value.Value<string>("sha256"), meta = token.Value.Value<string>("metaSHA256");
                    Need(AssetDatabase.GetAssetDependencyHash(asset).ToString() == token.Value.Value<string>("assetDatabaseHash"), "Clearance model binding changed " + asset);
                    if (raw != null) Need(RoaSectorGroundLatticeExport.Digest(Path.Combine(project, asset)) == raw, "Clearance model bytes changed " + asset);
                    if (meta != null) Need(RoaSectorGroundLatticeExport.Digest(Path.Combine(project, asset + ".meta")) == meta, "Clearance model importer changed " + asset);
                }
                var marker = Marker(location, id);
                var pose = marker.GetComponent<RoaTerrainPlacement>();
                Vector3 before = Point(move["before"]["position"]), after = Point(move["after"]["position"]);
                float afterOffset = move["after"].Value<float>("groundOffset"), canonicalY = move["after"].Value<float>("sourceY");
                Need(pose != null && (marker.transform.position - before).sqrMagnitude <= 1e-10f
                    && Mathf.Abs(before.y - pose.GroundOffset - canonicalY) <= .001f, "Clearance BEFORE pose changed " + id);
                var beforeCollision = KromkaWorldSceneExporter.ExportedCollision(marker, row);
                collisions.Add(id, beforeCollision);
                marker.transform.position = after;
                pose.GroundOffset = afterOffset;
                Physics.SyncTransforms();
                Need((marker.transform.position - after).sqrMagnitude <= 1e-10f
                    && Equivalent(beforeCollision, KromkaWorldSceneExporter.ExportedCollision(marker, row)), "Clearance collision inventory changed " + id);
                if (PrefabUtility.IsPartOfPrefabInstance(marker.transform)) PrefabUtility.RecordPrefabInstancePropertyModifications(marker.transform);
                if (PrefabUtility.IsPartOfPrefabInstance(pose)) PrefabUtility.RecordPrefabInstancePropertyModifications(pose);
                row["position"] = new JObject { ["x"] = Round(after.x), ["y"] = Round(after.y), ["z"] = Round(after.z) };
                row["surfacePlacement"] = new JObject { ["x"] = after.x, ["z"] = after.z };
                results.Add(new { id, before = move["before"]["position"], after = move["after"]["position"], canonicalSource = row["surfaceSourcePosition"], collisionInventory = beforeCollision });
            }
            Need(SceneState(scene, moved) == unchanged, "Clearance movement changed an unrelated scene object or local collision binding " + scenePath);
            if (!save)
            {
                EditorSceneManager.OpenScene(scenePath);
                return null;
            }
            EditorSceneManager.MarkSceneDirty(scene);
            Need(EditorSceneManager.SaveScene(scene), "Unable to save staged clearance poses " + scenePath);
            scene = EditorSceneManager.OpenScene(scenePath);
            location = Object.FindFirstObjectByType<RoaUnityLocationScene>();
            Need(SceneState(scene, moved) == unchanged, "Unrelated scene state differs after saved reopen " + scenePath);
            foreach (var move in rows)
            {
                string id = move.Value<string>("id");
                var marker = Marker(location, id);
                Need((marker.transform.position - Point(move["after"]["position"])).sqrMagnitude <= 1e-10f
                    && marker.GetComponent<RoaTerrainPlacement>().GroundOffset == move["after"].Value<float>("groundOffset")
                    && Equivalent(collisions[id], KromkaWorldSceneExporter.ExportedCollision(marker, objects[id])), "Saved clearance pose or collider inventory differs " + id);
            }
            string temporary = definitionAbsolute + ".clearance.tmp";
            File.WriteAllText(temporary, data.ToString(Formatting.Indented) + "\n");
            File.Replace(temporary, definitionAbsolute, null);
            return new { zoneId, locationId, scenePath, beforeSceneSHA256 = sceneHash, afterSceneSHA256 = RoaSectorGroundLatticeExport.Digest(sceneAbsolute),
                definitionPath, beforeDefinitionSHA256 = definitionHash, afterDefinitionSHA256 = RoaSectorGroundLatticeExport.Digest(definitionAbsolute), results };
        }

        static KromkaPlacedObjectAuthoring Marker(RoaUnityLocationScene location, string id) =>
            location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true).Single(marker => marker.StableObjectId == id && marker.gameObject.activeInHierarchy);

        static string SceneState(Scene scene, HashSet<string> moved)
        {
            var state = scene.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<Transform>(true)).Select(node =>
            {
                var placed = node.GetComponent<KromkaPlacedObjectAuthoring>();
                bool selected = placed != null && moved.Contains(placed.StableObjectId);
                var renderer = node.GetComponent<Renderer>();
                var filter = node.GetComponent<MeshFilter>();
                var mesh = filter == null ? null : filter.sharedMesh;
                var placement = node.GetComponent<RoaTerrainPlacement>();
                var rotation = node.localRotation;
                var materials = renderer == null ? null : renderer.sharedMaterials
                    .Select(material => material == null ? null : AssetDatabase.GetAssetPath(material) + "/" + material.name).ToArray();
                return new { node.name, active = node.gameObject.activeSelf, position = selected ? null : Coordinates(node.localPosition),
                    rotation = new[] { rotation.x, rotation.y, rotation.z, rotation.w }, localScale = Coordinates(node.localScale),
                    groundOffset = selected || placement == null ? (float?)null : placement.GroundOffset,
                    mesh = mesh == null ? null : AssetDatabase.GetAssetPath(mesh) + "/" + mesh.name,
                    renderEnabled = renderer == null ? (bool?)null : renderer.enabled, materials,
                    colliders = node.GetComponents<Collider>().Select(collider => new { type = collider.GetType().FullName, collider.enabled, collider.isTrigger,
                        boxCenter = collider is BoxCollider box ? Coordinates(box.center) : null, boxSize = collider is BoxCollider shape ? Coordinates(shape.size) : null,
                        mesh = collider is MeshCollider bound && bound.sharedMesh != null ? AssetDatabase.GetAssetPath(bound.sharedMesh) + "/" + bound.sharedMesh.name : null }).ToArray() };
            }).ToArray();
            return JsonConvert.SerializeObject(state, Formatting.None);
        }

        static float[] Coordinates(Vector3 point) => new[] { point.x, point.y, point.z };
        static bool Equivalent(JToken a, JToken b)
        {
            if (a == null || b == null) return a == b;
            if ((a.Type == JTokenType.Float || a.Type == JTokenType.Integer) && (b.Type == JTokenType.Float || b.Type == JTokenType.Integer))
                return Math.Abs(a.Value<double>() - b.Value<double>()) <= 1e-4;
            if (a.Type != b.Type) return false;
            var left = a.Children().ToArray();
            var right = b.Children().ToArray();
            if (left.Length == 0) return JToken.DeepEquals(a, b);
            if (a is JProperty qa && b is JProperty qb && qa.Name != qb.Name) return false;
            return left.Length == right.Length && left.Zip(right, Equivalent).All(equal => equal);
        }
        static Vector3 Point(JToken values) => new Vector3(values[0].Value<float>(), values[1].Value<float>(), values[2].Value<float>());
        static double Round(float value) => Math.Round(value, 3);
        static void Need(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
    }
}
