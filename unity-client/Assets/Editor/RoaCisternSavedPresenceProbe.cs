using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Kromka;
using Kromka.Authoring;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object=UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Reads saved local scenes and the saved overview without projecting or rebaking them.</summary>
    public static class RoaCisternSavedPresenceProbe
    {
        private sealed class Part
        {
            public string material;
            public Vector3[] vertices;
        }
        private sealed class Zone
        {
            public string id;
            public int generated,removed;
            public readonly List<Part> parts=new List<Part>();
        }
        public static void Run()
        {
            try
            {
                string reference=Environment.GetEnvironmentVariable("ROA_CISTERN_SAVED_REFERENCE");
                string output=Environment.GetEnvironmentVariable("ROA_CISTERN_SAVED_REPORT");
                if(string.IsNullOrEmpty(reference)||string.IsNullOrEmpty(output))throw new InvalidOperationException("Set ROA_CISTERN_SAVED_REFERENCE and ROA_CISTERN_SAVED_REPORT");
                var proof=JObject.Parse(File.ReadAllText(reference));
                if(proof.Value<int>("failed")!=0)throw new InvalidOperationException("Saved acceptance requires a successful complete physical cistern reference");
                var modes=((JArray)proof["reports"]).OfType<JObject>().ToDictionary(r=>r.Value<string>("zone")+"/"+r.Value<string>("id"));
                var removedModes=new HashSet<string>(((JArray)proof["removed"]).OfType<JObject>().Select(r=>r.Value<string>("zone")+"/"+r.Value<string>("id")));
                string selected=Environment.GetEnvironmentVariable("ROA_CISTERN_SAVED_IDS");
                var ids=string.IsNullOrEmpty(selected)?null:new HashSet<string>(selected.Split(','),StringComparer.Ordinal);
                string repo=Path.GetFullPath(Path.Combine(Application.dataPath,"../.."));
                var zones=new List<Zone>();int total=0,removedCount=0;bool legacyPreserved=false;
                foreach(var profile in RoaSectorSurface.AllProfiles.OrderBy(p=>p.zoneId,StringComparer.Ordinal))
                {
                    if(ids!=null&&!ids.Contains(profile.zoneId))continue;
                    string relative=profile.locationId==profile.zoneId?"data/zones/authored/":"data/locations/";
                    string definitionText=File.ReadAllText(Path.Combine(repo,relative+profile.locationId+".json"));
                    var definition=JsonConvert.DeserializeObject<LocationDefinition>(definitionText);
                    var archived=(JObject.Parse(definitionText)["surfaceSource"]?["removedObjects"] as JArray??new JArray())
                        .OfType<JObject>().Select(r=>r.ToObject<LocationObject>());
                    // Current rows win; archived rows only prove removal and never restore a scene.
                    var rows=definition.Objects.Concat(archived).GroupBy(r=>r.Id,StringComparer.Ordinal)
                        .Select(g=>g.First()).Where(RoaWaterCistern.Supports).ToArray();
                    if(profile.legacyDam)
                    {
                        var legacy=EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.ScenePath(profile.locationId));
                        if(legacy.GetRootGameObjects().SelectMany(g=>g.GetComponentsInChildren<RoaWaterCistern>(true)).Any())throw new InvalidOperationException("Legacy Dam cistern visuals replaced");
                        legacyPreserved=true;continue;
                    }
                    if(rows.Length==0)continue;
                    var scene=EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.ScenePath(profile.locationId));
                    var location=scene.GetRootGameObjects().SelectMany(g=>g.GetComponentsInChildren<RoaUnityLocationScene>(true)).Single();
                    var markers=location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true);
                    var equipment=location.GetComponentsInChildren<RoaWaterCistern>(true).Where(e=>e.gameObject.activeInHierarchy).ToArray();
                    var zone=new Zone{id=profile.zoneId};
                    var acceptedIds=new HashSet<string>();
                    var ground=location.GroundRenderer.GetComponents<Collider>().Where(c=>c.enabled).ToArray();
                    float Soil(Vector3 at)
                    {
                        var hits=new List<float>();foreach(var collider in ground)if(collider.Raycast(new Ray(at+Vector3.up*1000,Vector3.down),out var hit,2500))hits.Add(hit.point.y);
                        if(hits.Count==0)throw new InvalidOperationException("No saved cistern ground "+profile.zoneId+"/"+at);
                        return hits.Max();
                    }
                    foreach(var row in rows)
                    {
                        string key=profile.zoneId+"/"+row.Id;
                        var marker=markers.SingleOrDefault(m=>m.StableObjectId==row.Id&&m.gameObject.activeInHierarchy);
                        var own=equipment.Where(e=>e.StableObjectId==row.Id).ToArray();
                        if(removedModes.Contains(key))
                        {
                            if(marker!=null||own.Length!=0)throw new InvalidOperationException("Removed optional cistern restored unexpectedly "+key);
                            if(!(profile.placements??Array.Empty<RoaSectorSurface.Placement>()).Any(p=>p.id==row.Id&&p.remove))throw new InvalidOperationException("Removed reference absent from current clearance "+key);
                            removedCount++;zone.removed++;continue;
                        }
                        if(!modes.ContainsKey(key)||marker==null||own.Length!=1)throw new InvalidOperationException("Missing or duplicated saved cistern "+key);
                        acceptedIds.Add(row.Id);total++;zone.generated++;
                        var tank=own[0];
                        if(!tank.transform.IsChildOf(marker.transform)||tank.GetComponentsInChildren<Collider>(true).Length!=0)throw new InvalidOperationException("Saved cistern changes authority or collision "+key);
                        if((tank.transform.lossyScale-Vector3.one).sqrMagnitude>1e-8f)throw new InvalidOperationException("Saved cistern world scale differs from one "+key);
                        if(marker.GetComponentsInChildren<MeshRenderer>(true).Any(r=>r.GetComponentInParent<RoaWaterCistern>()==null&&r.enabled&&r.gameObject.activeInHierarchy))throw new InvalidOperationException("Old giant tank visual re-enabled "+key);
                        if(tank.SoilContacts==null||tank.SoilContacts.Length!=8||tank.SoilContacts.Any(v=>Mathf.Abs(Soil(v)-v.y)>.01f))throw new InvalidOperationException("Saved cistern soil contacts differ from collider "+key);
                        var saddles=tank.GetComponentsInChildren<MeshFilter>(true).Where(f=>f.name.StartsWith("GroundedConcreteSaddle_",StringComparison.Ordinal)).ToArray();
                        if(saddles.Length!=2)throw new InvalidOperationException("Missing saved saddle meshes "+key);
                        foreach(var saddle in saddles)
                        {
                            if(saddle.sharedMesh==null)throw new InvalidOperationException("Empty saved saddle mesh "+key);
                            var bottoms=saddle.sharedMesh.vertices.Where(v=>v.y<.439f).Distinct().Select(v=>saddle.transform.TransformPoint(v)).ToArray();
                            if(bottoms.Length!=4||bottoms.Any(v=>Mathf.Abs(Soil(v)-.035f-v.y)>.015f))throw new InvalidOperationException("Saved saddle mesh does not meet actual soil "+key);
                        }
                        MeshRenderer[] visible=tank.GetComponentsInChildren<MeshRenderer>(true).Where(SelectedOverviewRenderer).ToArray();
                        if(visible.Length==0)throw new InvalidOperationException("Empty saved extraction "+key);
                        foreach(var renderer in visible)
                        {
                            var mesh=renderer.GetComponent<MeshFilter>()?.sharedMesh;
                            if(mesh==null||!AssetDatabase.Contains(mesh)||mesh.vertexCount==0)throw new InvalidOperationException("Unpersisted saved cistern mesh "+key+"/"+renderer.name);
                            for(int sub=0;sub<mesh.subMeshCount;sub++)
                            {
                                var material=renderer.sharedMaterials[Mathf.Min(sub,renderer.sharedMaterials.Length-1)];
                                string asset=AssetDatabase.GetAssetPath(material);
                                if(material==null||string.IsNullOrEmpty(asset))throw new InvalidOperationException("Unpersisted saved cistern material "+key);
                                var indices=mesh.GetIndices(sub).Distinct();var vertices=mesh.vertices;
                                zone.parts.Add(new Part{material=asset,vertices=indices.Select(i=>renderer.transform.TransformPoint(vertices[i])).ToArray()});
                            }
                        }
                    }
                    if(equipment.Any(e=>!acceptedIds.Contains(e.StableObjectId)))throw new InvalidOperationException("Orphan saved cistern in "+profile.zoneId);
                    zones.Add(zone);Debug.Log("[CISTERN SAVED PRESENCE] Local "+zone.id+": "+zone.generated+" cisterns, "+zone.removed+" removed, actual persisted supports");
                }
                if(total==0||ids==null&&(total!=proof.Value<int>("count")||removedCount!=removedModes.Count||!legacyPreserved))throw new InvalidOperationException("Saved source cistern counts differ from complete physical reference");
                var world=EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.WorldMapScenePath);
                var transforms=world.GetRootGameObjects().SelectMany(g=>g.GetComponentsInChildren<Transform>(true)).ToArray();
                var report=new List<object>();
                foreach(var zone in zones)
                {
                    var root=transforms.Single(t=>t.name==zone.id+"_LocalAppearance");
                    var actual=new Dictionary<string,List<Vector3>>(StringComparer.Ordinal);
                    foreach(var renderer in root.GetComponentsInChildren<MeshRenderer>(true))
                    {
                        var mesh=renderer.GetComponent<MeshFilter>()?.sharedMesh;if(mesh==null)continue;
                        if(!AssetDatabase.Contains(mesh))throw new InvalidOperationException("Unsaved overview mesh "+zone.id+"/"+renderer.name);
                        for(int sub=0;sub<mesh.subMeshCount;sub++)
                        {
                            var material=renderer.sharedMaterials[Mathf.Min(sub,renderer.sharedMaterials.Length-1)];string asset=AssetDatabase.GetAssetPath(material);
                            if(!zone.parts.Any(p=>p.material==asset))continue;
                            if(!actual.TryGetValue(asset,out var list))actual.Add(asset,list=new List<Vector3>());
                            var vertices=mesh.vertices;
                            list.AddRange(mesh.GetIndices(sub).Distinct().Select(i=>root.InverseTransformPoint(renderer.transform.TransformPoint(vertices[i]))));
                        }
                    }
                    int expected=0,matched=0;
                    foreach(var material in zone.parts.GroupBy(p=>p.material))
                    {
                        if(!actual.TryGetValue(material.Key,out var observed))throw new InvalidOperationException("Cistern material missing from saved overview "+zone.id+"/"+material.Key);
                        var cells=new Dictionary<(int,int,int),List<Vector3>>();
                        foreach(var point in observed){var cell=Cell(point);if(!cells.TryGetValue(cell,out var list))cells.Add(cell,list=new List<Vector3>());list.Add(point);}
                        foreach(var point in material.SelectMany(p=>p.vertices))
                        {
                            expected++;var cell=Cell(point);bool found=false;
                            for(int x=-1;x<=1&&!found;x++)for(int y=-1;y<=1&&!found;y++)for(int z=-1;z<=1&&!found;z++)
                                if(cells.TryGetValue((cell.Item1+x,cell.Item2+y,cell.Item3+z),out var neighbors))found=neighbors.Any(v=>(v-point).sqrMagnitude<=.025f*.025f);
                            if(!found)throw new InvalidOperationException("Cistern source vertex omitted from saved overview "+zone.id+": "+point+"/"+material.Key);
                            matched++;
                        }
                    }
                    report.Add(new{zone=zone.id,zone.generated,zone.removed,expectedVertices=expected,matchedVertices=matched});
                }
                Directory.CreateDirectory(Path.GetDirectoryName(output));
                File.WriteAllText(output,JsonConvert.SerializeObject(new{schema="roa.cisternSavedPresence.v1",status="PASS",total,generated=zones.Sum(z=>z.generated),removed=removedCount,legacyDamPreserved=legacyPreserved,projectedDuringProbe=false,sourceAndOverviewPersisted=true,reports=report},Formatting.Indented)+"\n");
                Debug.Log("[CISTERN SAVED PRESENCE] PASS: "+total+" cisterns, saved native geometry, eight contacts and overview vertex coverage");
                if(Application.isBatchMode)EditorApplication.Exit(0);
            }
            catch(Exception error){Debug.LogException(error);if(Application.isBatchMode)EditorApplication.Exit(1);else throw;}
        }
        private static (int,int,int) Cell(Vector3 point)=>(Mathf.FloorToInt(point.x/.025f),Mathf.FloorToInt(point.y/.025f),Mathf.FloorToInt(point.z/.025f));
        private static bool SelectedOverviewRenderer(MeshRenderer renderer)
        {
            if(!renderer.enabled||!renderer.gameObject.activeInHierarchy||renderer.GetComponent<MeshFilter>()?.sharedMesh==null)return false;
            var lod=renderer.GetComponentInParent<LODGroup>();return lod==null||lod.GetLODs().Length==0||lod.GetLODs().Last().renderers.Contains(renderer);
        }
    }
}
