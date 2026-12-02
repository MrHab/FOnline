using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Kromka;
using Newtonsoft.Json;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    public static class RoaRaidRoomGeometryProbe
    {
        public static void Run()
        {
            try
            {
                string repo = Path.GetFullPath(Path.Combine(Application.dataPath, "../.."));
                string output = Environment.GetEnvironmentVariable("ROA_RAID_GEOMETRY_REPORT") ?? Path.Combine(repo, "Build/RaidRoomGeometry.json");
                var reports = new List<object>();
                foreach (string id in new[] { "antHive", "geckoCanyon", "radscorpionNest", "mutantCrater" })
                foreach(bool currentRuntime in new[]{false,true})
                {
                    EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.ScenePath(id));
                    var location = Object.FindFirstObjectByType<RoaUnityLocationScene>();
                    var definition = JsonConvert.DeserializeObject<LocationDefinition>(File.ReadAllText(Path.Combine(repo, "data/locations/" + id + ".json")));
                    if(currentRuntime){
                        var painter = new GameObject("RaidGeometryCurrentRuntime").AddComponent<RoaLocalTerrain>();
                        painter.InitializeAuthoredSurface(definition, null, location.GroundRenderer);
                    }
                    Physics.SyncTransforms();
                    int vertices = 0, feet = 0; float maximumSkinError = 0, maximumFootError = 0;
                    var shapes = location.GetComponentsInChildren<RoaRoomEarthworkShape>(true);
                    if (shapes.Length != 2) throw new InvalidOperationException("Raid room lost a den " + id);
                    foreach (var shape in shapes)
                        foreach (var filter in shape.GetComponentsInChildren<MeshFilter>(true).Where(f => f.name == "RoomEarthworkSoil" || f.name == "RoomEarthworkDarkEntrance"))
                        {
                            foreach (Vector3 local in filter.sharedMesh.vertices)
                            {
                                Vector3 point = filter.transform.TransformPoint(local);
                                float gap = point.y - Ground(location.GroundRenderer, point.x, point.z);
                                float error = Mathf.Abs(gap - .014f); maximumSkinError = Mathf.Max(maximumSkinError, error); vertices++;
                                if (error > .0004f) throw new InvalidOperationException("Raid soil skin floats " + id + "/" + filter.name + " gap=" + gap);
                            }
                        }
                    foreach (var footing in location.GetComponentsInChildren<RoaRoomMasonryFooting>(true))
                    {
                        var filter = footing.GetComponent<MeshFilter>(); var collider = footing.GetComponent<BoxCollider>();
                        if(collider==null || (collider.center-filter.sharedMesh.bounds.center).magnitude>.0001f || (collider.size-filter.sharedMesh.bounds.size).magnitude>.0001f)
                            throw new InvalidOperationException("Ruin visible wall and collision envelopes differ "+id+"/"+footing.name);
                        foreach (Vector3 local in filter.sharedMesh.vertices.Take(4))
                        {
                            Vector3 point = filter.transform.TransformPoint(local);
                            float error = Mathf.Abs(point.y - Ground(location.GroundRenderer, point.x, point.z) + .06f);
                            maximumFootError = Mathf.Max(maximumFootError, error); feet++;
                            if (error > .0004f) throw new InvalidOperationException("Ruin footing does not reach soil " + id + "/" + footing.name);
                        }
                    }
                    if (vertices < 100) throw new InvalidOperationException("Raid skin geometry is missing " + id);
                    reports.Add(new { id, dens = shapes.Length, vertices, feet, maximumSkinError, maximumFootError, savedSceneOpened = true, currentRuntimeApplied = currentRuntime });
                }
                Directory.CreateDirectory(Path.GetDirectoryName(output));
                File.WriteAllText(output, JsonConvert.SerializeObject(new { pass = true, rooms = reports }, Formatting.Indented) + "\n");
                Debug.Log("[RAID ROOM GEOMETRY] PASS: exact ground triangles, eight dens and native ruin collision contacts.");
                if (Application.isBatchMode) EditorApplication.Exit(0);
            }
            catch (Exception error) { Debug.LogException(error); if (Application.isBatchMode) EditorApplication.Exit(1); else throw; }
        }
        private static float Ground(Renderer renderer, float x, float z)
        {
            foreach (Collider collider in renderer.GetComponents<Collider>())
                if (collider.enabled && collider.Raycast(new Ray(new Vector3(x, 1000, z), Vector3.down), out var hit, 2000)) return hit.point.y;
            throw new InvalidOperationException("Saved raid ground collision missing");
        }
    }
}
