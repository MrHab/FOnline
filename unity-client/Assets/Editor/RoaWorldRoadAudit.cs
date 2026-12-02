#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Kromka;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object=UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    // Reads the installed scene meshes. No terrain generator, catalogue decode,
    // scene save or runtime state is involved in this survey.
    public static class RoaWorldRoadAudit
    {
        public static void Run()
        {
            const string folder="D:/FOnline-work-runtime/road-network-oct25";
            try
            {
                if(EditorApplication.isPlaying)throw new InvalidOperationException("Exit Play before the road survey");
                var input=JObject.Parse(File.ReadAllText(folder+"/native-input.json"));int count=0;
                var completed=File.Exists(folder+"/native-survey.jsonl")?File.ReadLines(folder+"/native-survey.jsonl").Where(l=>!string.IsNullOrWhiteSpace(l)).Select(JObject.Parse).ToDictionary(z=>z.Value<string>("zoneId")):new Dictionary<string,JObject>();
                using(var output=new StreamWriter(folder+"/native-survey-next.jsonl",false))
                foreach(JObject zone in (JArray)input["zones"])
                {
                    string id=zone.Value<string>("zoneId"),locationId=zone.Value<string>("locationId");
                    string path=KromkaLocationSceneCatalog.ScenePath(locationId);
                    string source=AssetDatabase.GetAssetDependencyHash(path).ToString();
                    if(completed.TryGetValue(id,out var previousZone)&&!((JArray)previousZone["roads"]).OfType<JObject>().Any(r=>r.Value<int>("missingSamples")>0))
                    {
                        if(previousZone.Value<string>("sourceDependencyHash")!=source)throw new InvalidOperationException("Previously surveyed scene changed "+id);
                        var before=(JArray)previousZone["roads"];var requested=(JArray)zone["roads"];
                        if(before.Count!=requested.Count)throw new InvalidOperationException("Previously surveyed road set changed "+id);
                        foreach(JObject route in requested)
                        {
                            var old=before.OfType<JObject>().Single(r=>r.Value<string>("id")==route.Value<string>("id"));
                            if(old.Value<float>("halfWidth")!=route.Value<float>("halfWidth"))throw new InvalidOperationException("Surveyed width changed "+id);
                            foreach(int end in new[]{0,1}){var p=(JObject)((JArray)route["points"])[end==0?0:((JArray)route["points"]).Count-1];var sample=(JArray)((JArray)old["samples"])[end==0?0:((JArray)old["samples"]).Count-1];
                                if(Mathf.Abs(p.Value<float>("x")-sample[0].Value<float>())>.0001f||Mathf.Abs(p.Value<float>("z")-sample[1].Value<float>())>.0001f)throw new InvalidOperationException("Surveyed route endpoints changed "+id);}
                        }
                        output.WriteLine(previousZone.ToString(Newtonsoft.Json.Formatting.None));output.Flush();count++;continue;
                    }
                    EditorSceneManager.OpenScene(path);
                    var location=Object.FindFirstObjectByType<RoaUnityLocationScene>();
                    if(location?.GroundRenderer==null)throw new InvalidOperationException("Missing installed ground "+id);
                    var groundRenderer=location.GroundRenderer;
                    var groundCollider=groundRenderer.GetComponent<MeshCollider>();
                    var groundFilter=groundRenderer.GetComponent<MeshFilter>();
                    var groundMesh=groundCollider!=null&&groundCollider.sharedMesh!=null?groundCollider.sharedMesh:groundFilter!=null?groundFilter.sharedMesh:null;
                    if(groundMesh==null||!groundMesh.isReadable)throw new InvalidOperationException("Unreadable native ground "+id);
                    RoaMeshSurfaceHeight Sampler(Mesh mesh,Transform owner)=>new RoaMeshSurfaceHeight(mesh.vertices.Select(v=>location.transform.InverseTransformPoint(owner.TransformPoint(v))).ToArray(),mesh.triangles);
                    var ground=Sampler(groundMesh,groundRenderer.transform);
                    var water=location.GetComponentsInChildren<MeshFilter>(true)
                        .Where(f=>f.sharedMesh!=null&&f.sharedMesh.isReadable&&f.sharedMesh.vertexCount>0&&f.sharedMesh.triangles.Length>=3&&(f.name.StartsWith("SectorWater",StringComparison.Ordinal)||f.name.StartsWith("TesmaRiver",StringComparison.Ordinal)))
                        .Select(f=>Sampler(f.sharedMesh,f.transform)).ToArray();
                    var bridgeIds=((JArray)zone["bridges"]).OfType<JObject>().Where(b=>b.Value<string>("style")!="railViaduct").Select(b=>b.Value<string>("id")).ToArray();
                    var decks=location.GetComponentsInChildren<MeshCollider>(true)
                        .Where(c=>c.enabled&&c.sharedMesh!=null&&c.sharedMesh.isReadable&&c.sharedMesh.vertexCount>0&&c.sharedMesh.triangles.Length>=3&&(c.name==RoaSectorRailInfrastructure.CoverName||bridgeIds.Any(b=>c.name.Contains(b))))
                        .Select(c=>Sampler(c.sharedMesh,c.transform)).ToArray();
                    bool Height(float x,float z,out float h)
                    {
                        bool found=ground.TryHeight(x,z,out h);
                        foreach(var deck in decks)if(deck.TryHeight(x,z,out float d)){h=found?Mathf.Max(h,d):d;found=true;}
                        return found;
                    }
                    bool Wet(float x,float z,float h)=>water.Any(w=>w.TryHeight(x,z,out float level)&&level>h+.15f);
                    var roads=new JArray();
                    foreach(JObject route in (JArray)zone["roads"])
                    {
                        var points=((JArray)route["points"]).OfType<JObject>().Select(p=>new Vector2(p.Value<float>("x"),p.Value<float>("z"))).ToArray();
                        var samples=new JArray();float station=0,maxGrade=0;int missing=0,wet=0;float? previous=null;Vector2 previousXZ=default;
                        float halfWidth=route.Value<float>("halfWidth");
                        for(int i=1;i<points.Length;i++)
                        {
                            Vector2 a=points[i-1],b=points[i],direction=(b-a).normalized,normal=new Vector2(-direction.y,direction.x);
                            float length=Vector2.Distance(a,b);int steps=Mathf.Max(1,Mathf.CeilToInt(length/2));
                            for(int j=i==1?0:1;j<=steps;j++)
                            {
                                Vector2 point=Vector2.Lerp(a,b,j/(float)steps);
                                if(previous.HasValue)station+=Vector2.Distance(previousXZ,point);
                                bool found=Height(point.x,point.y,out float h);bool centerWet=found&&Wet(point.x,point.y,h);
                                float width=Mathf.Max(0,halfWidth-.15f);var left=point-normal*width;var right=point+normal*width;
                                bool hasLeft=Height(left.x,left.y,out float lh),hasRight=Height(right.x,right.y,out float rh);
                                if(!found)missing++;if(centerWet)wet++;
                                if(found&&previous.HasValue&&Vector2.Distance(previousXZ,point)>.01f)maxGrade=Mathf.Max(maxGrade,Mathf.Abs(h-previous.Value)/Vector2.Distance(previousXZ,point));
                                samples.Add(new JArray(point.x,point.y,found?(object)h:null,hasLeft?(object)lh:null,hasRight?(object)rh:null,centerWet,hasLeft&&Wet(left.x,left.y,lh),hasRight&&Wet(right.x,right.y,rh)));
                                previous=found?h:(float?)null;previousXZ=point;
                            }
                        }
                        roads.Add(new JObject{["id"]=route.Value<string>("id"),["halfWidth"]=halfWidth,["length"]=station,["maxGrade"]=maxGrade,["missingSamples"]=missing,["wetSamples"]=wet,["samples"]=samples});
                    }
                    var gates=new JArray();
                    foreach(JObject gate in (JArray)zone["gates"]){var p=(JObject)gate["boundary"];float x=p.Value<float>("x"),z=p.Value<float>("z");bool found=Height(x,z,out float h);gates.Add(new JObject{["side"]=gate.Value<string>("side"),["x"]=x,["z"]=z,["height"]=found?(JToken)h:JValue.CreateNull()});}
                    if(source!=AssetDatabase.GetAssetDependencyHash(path).ToString())throw new InvalidOperationException("Scene changed during road survey "+id);
                    output.WriteLine(new JObject{["zoneId"]=id,["locationId"]=locationId,["sourceDependencyHash"]=source,["groundVertices"]=groundMesh.vertexCount,["waterMeshes"]=water.Length,["deckMeshes"]=decks.Length,["roads"]=roads,["gates"]=gates}.ToString(Newtonsoft.Json.Formatting.None));output.Flush();
                    count++;Debug.Log("[WORLD ROAD SURVEY] "+count+"/"+((JArray)input["zones"]).Count+" "+id);
                    if(count%8==0){EditorUtility.UnloadUnusedAssetsImmediate();GC.Collect();}
                }
                File.Copy(folder+"/native-survey-next.jsonl",folder+"/native-survey.jsonl",true);
                Debug.Log("[WORLD ROAD SURVEY] PASS: installed road samples exported without saving scenes.");
                if(Environment.GetEnvironmentVariable("ROA_ROAD_SURVEY_EXPORT_GROUND")=="1"){ExportConnectionGround();return;}
                if(Application.isBatchMode)EditorApplication.Exit(0);
            }
            catch(Exception error){Debug.LogException(error);if(Application.isBatchMode)EditorApplication.Exit(1);else throw;}
        }

        public static void ExportConnectionGround()
        {
            const string folder="D:/FOnline-work-runtime/road-network-oct25";
            try
            {
                using(var output=new StreamWriter(folder+"/connection-ground.jsonl",false))
                foreach(string id in new[]{"z_15_02","z_08_08","z_09_11","z_04_12"})
                {
                    string path=KromkaLocationSceneCatalog.ScenePath(id);string hash=AssetDatabase.GetAssetDependencyHash(path).ToString();
                    EditorSceneManager.OpenScene(path);var location=Object.FindFirstObjectByType<RoaUnityLocationScene>();var renderer=location.GroundRenderer;
                    var collider=renderer.GetComponent<MeshCollider>();var mesh=collider!=null&&collider.sharedMesh!=null?collider.sharedMesh:renderer.GetComponent<MeshFilter>().sharedMesh;
                    var vertices=mesh.vertices.Select(v=>location.transform.InverseTransformPoint(renderer.transform.TransformPoint(v))).ToArray();
                    output.WriteLine(new JObject{["zoneId"]=id,["sourceDependencyHash"]=hash,["vertices"]=new JArray(vertices.Select(v=>new JArray(v.x,v.y,v.z))),["indices"]=new JArray(mesh.triangles)}.ToString(Newtonsoft.Json.Formatting.None));output.Flush();
                }
                Debug.Log("[ROAD CONNECTION GROUND] PASS: four actual saved ground meshes exported without scene changes.");
                if(Application.isBatchMode)EditorApplication.Exit(0);
            }
            catch(Exception error){Debug.LogException(error);if(Application.isBatchMode)EditorApplication.Exit(1);else throw;}
        }

        public static void CompleteSurvey()
        {
            // Run does not exit early when completing the small ground packet.
            Environment.SetEnvironmentVariable("ROA_ROAD_SURVEY_EXPORT_GROUND","1");Run();
        }
    }
}
#endif
