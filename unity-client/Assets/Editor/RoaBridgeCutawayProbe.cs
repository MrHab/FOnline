using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json;
using RealmOfAshes.Game;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    public static class RoaBridgeCutawayProbe
    {
        [MenuItem("Realm of Ashes/Checks/Bridge cutaway")]
        public static void Run()
        {
            var fill = typeof(RoaRoofCutaway).GetMethod("FillBodyVolume", BindingFlags.Static | BindingFlags.NonPublic);
            var covers = typeof(RoaRoofCutaway).GetMethod("CoversFocus", BindingFlags.Instance | BindingFlags.NonPublic);
            var poses = new List<object>();
            var profiles = new RoaRuntimeSectorCatalog();
            int authoredBridges = 0;
            foreach (string id in new[] { "z_09_08", "z_09_11", "z_09_12", "z_10_04", "z_10_05",
                "z_10_09", "z_11_04", "z_12_02", "z_12_03", "z_13_02" })
            {
                var scene = EditorSceneManager.OpenScene($"Assets/Scenes/Kromka/Locations/{id}.unity");
                var owner = scene.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<RoaUnityLocationScene>(true)).Single();
                var parts = owner.GetComponentsInChildren<MeshRenderer>();
                var host = new GameObject("BridgeCutawayProbe");
                try
                {
                    var cutaway = host.AddComponent<RoaRoofCutaway>();
                    var volume = new Plane[5];
                    var parapets = parts.Where(r => r.enabled && r.name.StartsWith(RoaBridgeParapetVisuals.Prefix,
                        StringComparison.Ordinal)).ToArray();
                    if (parapets.Length == 0) throw new InvalidOperationException(id + ": authored parapet is missing.");
                    foreach (var parapet in parapets)
                    {
                        string routeId = parapet.name.Substring(RoaBridgeParapetVisuals.Prefix.Length);
                        var deck = parts.SingleOrDefault(r => r.enabled && r.name == "BridgeStructure_" + routeId);
                        if (deck == null || !deck.TryGetComponent(out MeshFilter filter) || !filter.sharedMesh.isReadable)
                            throw new InvalidOperationException(id + ": missing readable deck for " + parapet.name);
                        using var walkable = new RoaBorrowedSurfaceHeight(filter.sharedMesh, deck.localToWorldMatrix);
                        var route = profiles.Find(id)?.bridges.SingleOrDefault(entry => entry.id == routeId);
                        Mesh original = parapet.GetComponent<MeshFilter>().sharedMesh;
                        var collider = parapet.GetComponent<MeshCollider>();
                        if (collider == null) throw new InvalidOperationException("Missing authored collision: " + parapet.name);
                        Mesh originalCollision = collider.sharedMesh;
                        bool originallyEnabled = collider.enabled;
                        if (!RoaBridgeParapetVisuals.TrySplit(parapet, route))
                            throw new InvalidOperationException("Unable to separate the sides: " + parapet.name);
                        var sides = parapet.GetComponentsInChildren<MeshRenderer>().Where(renderer => renderer.enabled).ToArray();
                        if (sides.Length != 2 || sides.Any(renderer => !RoaRoofCutaway.IsEnvironmentCandidate(renderer, owner.GroundRenderer)))
                            throw new InvalidOperationException(parapet.name + ": expected two cutaway sides.");
                        if (collider.sharedMesh != originalCollision || collider.enabled != originallyEnabled
                            || sides.Sum(renderer => (long)renderer.GetComponent<MeshFilter>().sharedMesh.GetIndexCount(0)) != original.GetIndexCount(0))
                            throw new InvalidOperationException(parapet.name + ": the visual split changed geometry coverage or collision.");
                        authoredBridges++;
                        var bounds = parapet.bounds;
                        bool located = false;
                        for (float x = bounds.min.x + .05f; x <= bounds.max.x && !located; x += .13f)
                        for (float z = bounds.min.z + .05f; z <= bounds.max.z && !located; z += .13f)
                        {
                            if (!walkable.TryHeight(x, z, out float y)) continue;
                            var feet = new Vector3(x, y, z);
                            var clear = new List<int>();
                            var blocked = new List<int>();
                            for (int angle = 0; angle < 360; angle += 45)
                            {
                                var camera = feet + Vector3.up * .9f - Quaternion.Euler(55, angle, 0) * Vector3.forward * 11.5f;
                                if (!(bool)fill.Invoke(null, new object[] { volume, feet, camera, 1.7f })) continue;
                                int count = sides.Count(renderer => (bool)covers.Invoke(cutaway, new object[] {
                                    renderer, renderer.bounds, feet, volume, camera, null, null }));
                                if (count == 1) blocked.Add(angle);
                                else if (count == 0) clear.Add(angle);
                            }
                            if (blocked.Count == 0 || clear.Count == 0) continue;
                            poses.Add(new { id, route = routeId, parapet = parapet.name, x, y, z, blocked, clear });
                            located = true;
                        }
                    }
                    foreach (var material in parts.Where(r => r.name == "SectorWater" && r.enabled))
                        if (RoaRoofCutaway.IsEnvironmentCandidate(material, owner.GroundRenderer))
                            throw new InvalidOperationException(id + ": the river entered cutaway.");
                }
                finally { Object.DestroyImmediate(host); }
            }
            if (poses.Count == 0) throw new InvalidOperationException("No bridge camera-to-player overlap on the authored deck.");
            string report = Environment.GetEnvironmentVariable("ROA_BRIDGE_CUTAWAY_REPORT")
                ?? Path.GetFullPath(Path.Combine(Application.dataPath, "../../output/acceptance/world-cutaway/bridge-poses.json"));
            File.WriteAllText(report, JsonConvert.SerializeObject(poses, Formatting.Indented));
            Debug.Log($"[BRIDGE CUTAWAY] PASS: {authoredBridges} authored bridges, {poses.Count} with one occluding side and clear views. Colliders and river materials preserved.");
        }
    }
}
