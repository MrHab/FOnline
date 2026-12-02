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
    public static class RoaOilSavedPresenceProbe
    {
        private sealed class Part
        {
            public string material;
            public Vector3[] vertices;
        }
        private sealed class Zone
        {
            public string id;
            public int generated,existing;
            public readonly List<Part> parts=new List<Part>();
        }
        public static void Run()
        {
            try
            {
                string reference=Environment.GetEnvironmentVariable("ROA_OIL_SAVED_REFERENCE");
                string output=Environment.GetEnvironmentVariable("ROA_OIL_SAVED_REPORT");
                if(string.IsNullOrEmpty(reference)||string.IsNullOrEmpty(output))throw new InvalidOperationException("Set ROA_OIL_SAVED_REFERENCE and ROA_OIL_SAVED_REPORT");
                var proof=JObject.Parse(File.ReadAllText(reference));
                if(proof.Value<int>("failed")!=0)throw new InvalidOperationException("Saved acceptance requires a successful complete physical oil reference");
                var modes=((JArray)proof["reports"]).OfType<JObject>().ToDictionary(r=>r.Value<string>("zone")+"/"+r.Value<string>("id"));
                const string legacyKey="z_10_10/s61_p1";
                if(proof.Value<int>("total")!=193||modes.Count!=193||!modes.ContainsKey(legacyKey)
                    ||modes.Values.Count(r=>r.Value<bool>("legacy"))!=1||!modes[legacyKey].Value<bool>("legacy"))
                    throw new InvalidOperationException("Reference must contain exactly 192 nonlegacy pumps and allowlisted legacy z_10_10/s61_p1");
                string selected=Environment.GetEnvironmentVariable("ROA_OIL_SAVED_IDS");
                var ids=string.IsNullOrEmpty(selected)?null:new HashSet<string>(selected.Split(','),StringComparer.Ordinal);
                string repo=Path.GetFullPath(Path.Combine(Application.dataPath,"../.."));
                var zones=new List<Zone>();int total=0,legacyRuntimeDeferred=0;
                foreach(var profile in RoaSectorSurface.AllProfiles.OrderBy(p=>p.zoneId,StringComparer.Ordinal))
                {
                    if(ids!=null&&!ids.Contains(profile.zoneId))continue;
                    string relative=profile.locationId==profile.zoneId?"data/zones/authored/":"data/locations/";
                    var definition=JsonConvert.DeserializeObject<LocationDefinition>(File.ReadAllText(Path.Combine(repo,relative+profile.locationId+".json")));
                    var rows=definition.Objects.Where(r=>r.Model=="oilPumpJack"&&r.ResourceType=="oil").ToArray();
                    if(profile.legacyDam)
                    {
                        if(profile.zoneId!="z_10_10"||rows.Length!=1||rows[0].Id!="s61_p1")throw new InvalidOperationException("Unexpected oil excluded from saved-scene gate");
                        legacyRuntimeDeferred++;continue;
                    }
                    if(rows.Length==0)continue;
                    var scene=EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.ScenePath(profile.locationId));
                    var location=scene.GetRootGameObjects().SelectMany(g=>g.GetComponentsInChildren<RoaUnityLocationScene>(true)).Single();
                    var markers=location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true);
                    var equipment=location.GetComponentsInChildren<RoaOilExtraction>(true).Where(e=>e.gameObject.activeInHierarchy).ToArray();
                    var zone=new Zone{id=profile.zoneId};
                    foreach(var row in rows)
                    {
                        total++;string key=profile.zoneId+"/"+row.Id;
                        if(!modes.TryGetValue(key,out var mode))throw new InvalidOperationException("Missing physical reference "+key);
                        var marker=markers.Single(m=>m.StableObjectId==row.Id&&m.gameObject.activeInHierarchy);
                        var own=equipment.Where(e=>e.StableObjectId==row.Id).ToArray();
                        MeshRenderer[] visible;
                        if(mode.Value<bool>("existingWalkingBeam"))
                        {
                            if(own.Length!=0||!marker.GetComponentsInChildren<Transform>(true).Any(t=>t.name.Contains("Horsehead")||t.name.Contains("HorseHead")||t.name.Contains("WalkingBeam")))throw new InvalidOperationException("Existing approved pump replaced or duplicated "+key);
                            visible=marker.GetComponentsInChildren<MeshRenderer>(true).Where(SelectedOverviewRenderer).ToArray();zone.existing++;
                        }
                        else
                        {
                            if(!mode.Value<bool>("ownExtractionGeometry")||own.Length!=1)throw new InvalidOperationException("Missing or duplicated saved extraction "+key);
                            if(own[0].transform.IsChildOf(marker.transform)||own[0].GetComponentsInChildren<Collider>(true).Length!=0)throw new InvalidOperationException("Saved extraction changes authority or collision "+key);
                            visible=own[0].GetComponentsInChildren<MeshRenderer>(true).Where(SelectedOverviewRenderer).ToArray();zone.generated++;
                        }
                        if(visible.Length==0)throw new InvalidOperationException("Empty saved extraction "+key);
                        foreach(var renderer in visible)
                        {
                            var mesh=renderer.GetComponent<MeshFilter>()?.sharedMesh;
                            if(mesh==null||!AssetDatabase.Contains(mesh)||mesh.vertexCount==0)throw new InvalidOperationException("Unpersisted saved oil mesh "+key+"/"+renderer.name);
                            for(int sub=0;sub<mesh.subMeshCount;sub++)
                            {
                                var material=renderer.sharedMaterials[Mathf.Min(sub,renderer.sharedMaterials.Length-1)];
                                string asset=AssetDatabase.GetAssetPath(material);
                                if(material==null||string.IsNullOrEmpty(asset))throw new InvalidOperationException("Unpersisted saved oil material "+key);
                                var indices=mesh.GetIndices(sub).Distinct();var vertices=mesh.vertices;
                                zone.parts.Add(new Part{material=asset,vertices=indices.Select(i=>renderer.transform.TransformPoint(vertices[i])).ToArray()});
                            }
                        }
                    }
                    zones.Add(zone);Debug.Log("[OIL SAVED PRESENCE] Local "+zone.id+": "+rows.Length+" pumps, persisted geometry");
                }
                if(total==0||ids==null&&(total!=192||legacyRuntimeDeferred!=1||total+legacyRuntimeDeferred!=193))throw new InvalidOperationException("Saved source oil scope must be exactly192 + one explicit legacy runtime gate");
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
                        if(!actual.TryGetValue(material.Key,out var observed))throw new InvalidOperationException("Oil material missing from saved overview "+zone.id+"/"+material.Key);
                        var cells=new Dictionary<(int,int,int),List<Vector3>>();
                        foreach(var point in observed){var cell=Cell(point);if(!cells.TryGetValue(cell,out var list))cells.Add(cell,list=new List<Vector3>());list.Add(point);}
                        foreach(var point in material.SelectMany(p=>p.vertices))
                        {
                            expected++;var cell=Cell(point);bool found=false;
                            for(int x=-1;x<=1&&!found;x++)for(int y=-1;y<=1&&!found;y++)for(int z=-1;z<=1&&!found;z++)
                                if(cells.TryGetValue((cell.Item1+x,cell.Item2+y,cell.Item3+z),out var neighbors))found=neighbors.Any(v=>(v-point).sqrMagnitude<=.025f*.025f);
                            if(!found)throw new InvalidOperationException("Oil source vertex omitted from saved overview "+zone.id+": "+point+"/"+material.Key);
                            matched++;
                        }
                    }
                    report.Add(new{zone=zone.id,zone.generated,zone.existing,expectedVertices=expected,matchedVertices=matched});
                }
                Directory.CreateDirectory(Path.GetDirectoryName(output));
                File.WriteAllText(output,JsonConvert.SerializeObject(new{schema="roa.oilSavedPresence.v2",status=ids==null?"PASS":"SCOPED_PASS",savedCount=total,legacyRuntimeDeferred,legacyAllowlist=new[]{legacyKey},completePublicScope=ids==null,generated=zones.Sum(z=>z.generated),existing=zones.Sum(z=>z.existing),projectedDuringProbe=false,sourceAndOverviewPersisted=true,reports=report},Formatting.Indented)+"\n");
                Debug.Log("[OIL SAVED PRESENCE] PASS: "+total+" saved nonlegacy pumps; "+legacyRuntimeDeferred+" explicit legacy runtime gate deferred");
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
