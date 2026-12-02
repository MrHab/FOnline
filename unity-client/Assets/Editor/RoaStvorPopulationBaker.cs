using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Reflection;
using System.Security.Cryptography;
using Kromka.Authoring;
using Kromka.EditorTools;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Changes only Stvor NPC anchors and six small native props; retains saved terrain.</summary>
    public static class RoaStvorPopulationBaker
    {
        [MenuItem("Realm of Ashes/Stvor/Apply NPC population plan")]
        public static void Run()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode) throw new InvalidOperationException("Exit Play before editing the city");
            for (int i = 0; i < UnityEngine.SceneManagement.SceneManager.sceneCount; i++)
                if (UnityEngine.SceneManagement.SceneManager.GetSceneAt(i).isDirty) throw new InvalidOperationException("Save open scenes before this baker");
            string file = Path.GetFullPath(Path.Combine(Application.dataPath, "../../data/locations/sluiceCity.json"));
            var city = JObject.Parse(File.ReadAllText(file));
            if (city["civicArchitecture"] != null)
            {
                RoaStvorCivicBaker.Run();
                return;
            }
            if (city["npcPopulation"]?.Value<string>("plan") != "stvor-existing-mechanics-v1") throw new InvalidOperationException("Build authored population first");
            var scene = EditorSceneManager.OpenScene("Assets/Scenes/Kromka/Locations/sluiceCity.unity");
            var location = UnityEngine.Object.FindFirstObjectByType<RoaUnityLocationScene>();
            var mesh = location.GroundRenderer.GetComponent<MeshFilter>().sharedMesh;
            string before = GroundHash(mesh);
            // This baker needs one unchanged profile, not the entire authoring world.
            var profile = new RoaRuntimeSectorCatalog().Find("sluiceCity");
            typeof(RoaSectorSurface).GetField("_profiles", BindingFlags.Static | BindingFlags.NonPublic)
                .SetValue(null, new Dictionary<string, RoaSectorSurface.Profile> { ["sluiceCity"] = profile });
            if (!RoaSectorSurface.Project("sluiceCity", location.GroundRenderer)) throw new InvalidOperationException("Cannot bind saved city ground");
            foreach (var npc in location.GetComponentsInChildren<KromkaNpcAuthoring>(true).Where(n => n.NpcId == "city_artifact_outfitter"))
                UnityEngine.Object.DestroyImmediate(npc.gameObject);
            foreach (var spawn in location.GetComponentsInChildren<KromkaSpawnAuthoring>(true).Where(n => n.SpawnId == "city_artifact_outfitter"))
                UnityEngine.Object.DestroyImmediate(spawn.gameObject);
            var rows = ((JArray)city["objects"]).OfType<JObject>().ToList();
            foreach (var row in rows.Where(r => (r["tags"] as JArray)?.Values<string>().Contains("stvor-population") == true && r["entity"] == null))
            {
                string id = row.Value<string>("id");
                foreach (var old in location.GetComponentsInChildren<RoaUnityLocationObject>(true).Where(m => m.ObjectId == id)) UnityEngine.Object.DestroyImmediate(old.gameObject);
                float x = row["position"].Value<float>("x"), z = row["position"].Value<float>("z");
                float floor = Floor(x, z);
                var holder = new GameObject(row.Value<string>("name"));
                holder.transform.SetParent(location.transform.Find("StaticContent_EDITABLE") ?? location.transform, false);
                holder.transform.SetPositionAndRotation(new Vector3(x, floor, z), Quaternion.Euler(0, row["rotation"].Value<float>("y") * Mathf.Rad2Deg, 0));
                RoaCityAppearanceBaker.Native(holder, row.Value<string>("nativePrefab"));
                holder.AddComponent<RoaUnityLocationObject>().Configure(id);
                var marker = holder.AddComponent<KromkaPlacedObjectAuthoring>();
                marker.Configure(id, "cargoStack", "scenery", row["tags"].ToObject<string[]>(), false, KromkaWalkCollision.BlocksWalking(holder), false);
                row["position"]["y"] = floor;
                row["collision"] = marker.BlocksMovement ? "solid" : "none";
                row.Remove("collisionParts");
                foreach (var field in KromkaWorldSceneExporter.ExportedCollision(marker, row).Properties()) row[field.Name] = field.Value.DeepClone();
            }
            Physics.SyncTransforms();
            foreach (var row in rows.Where(r => r["entity"]?.Value<string>("kind") == "npc"))
                row["position"]["y"] = Floor(row["position"].Value<float>("x"), row["position"].Value<float>("z"));
            if (rows.Count(r => r["entity"]?.Value<string>("kind") == "npc") != 15) throw new InvalidOperationException("Expected 15 authored NPCs");
            KromkaNpcSceneSync.SyncScene(scene, city, true);
            location.RebuildIndex();
            if (GroundHash(mesh) != before) throw new InvalidOperationException("Population baker modified terrain");
            File.WriteAllText(file, city.ToString(Formatting.Indented) + "\n");
            EditorSceneManager.MarkSceneDirty(scene);
            if (!EditorSceneManager.SaveScene(scene)) throw new InvalidOperationException("City save failed");
            Debug.Log("[STVOR POPULATION] Saved 15 authored NPCs and six props; ground unchanged; runtime conductor retained");
            RoaSectorSurface.ReloadAuthoredCatalog();
        }
        static float Floor(float x, float z)
        {
            float ground = RoaSectorSurface.GroundHeightAt(x, z);
            var floor = Physics.RaycastAll(new Vector3(x, ground + .65f, z), Vector3.down, .85f, ~0, QueryTriggerInteraction.Ignore)
                .Where(h => h.normal.y > .65f && h.collider.GetComponentInParent<KromkaNpcAuthoring>() == null)
                .OrderBy(h => h.distance).FirstOrDefault();
            return floor.collider != null ? floor.point.y : ground;
        }
        static string GroundHash(Mesh mesh)
        {
            using var stream = new MemoryStream(); using var writer = new BinaryWriter(stream);
            foreach (var v in mesh.vertices) { writer.Write(v.x); writer.Write(v.y); writer.Write(v.z); }
            foreach (int index in mesh.triangles) writer.Write(index);
            writer.Flush(); using var hash = SHA256.Create(); return Convert.ToBase64String(hash.ComputeHash(stream.ToArray()));
        }
    }
}
