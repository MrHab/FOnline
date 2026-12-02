#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using UnityEditor;
using UnityEngine;
using Object=UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    // Focused actual Float32 construction and physics ray diagnostic. This
    // never saves scenes, exports a world cache or accepts a source recipe.
    public static class RoaBridgeRibbonActualProbe
    {
        private static string Hash(string file){using(var sha=SHA256.Create())return BitConverter.ToString(sha.ComputeHash(File.ReadAllBytes(file))).Replace("-","").ToLowerInvariant();}
        private static void Need(bool yes,string message){if(!yes)throw new InvalidOperationException(message);}
        private static int Bits(float value)=>BitConverter.ToInt32(BitConverter.GetBytes(value),0);
        public static void Run()
        {
            string output=Environment.GetEnvironmentVariable("ROA_RIBBON_ACTUAL_OUT");
            var result=new JObject{["schema"]="roa.actualRibbonQueryNativeDiagnostic.v1",["status"]="HOLD",["productionAccepted"]=false,["savedScenesChanged"]=false};
            var hosts=new List<GameObject>();var meshes=new List<Mesh>();int exit=1;
            try
            {
                string input=Environment.GetEnvironmentVariable("ROA_RIBBON_ACTUAL_REQUEST");Need(!string.IsNullOrEmpty(input)&&!string.IsNullOrEmpty(output)&&!File.Exists(output),"New explicit ribbon request/output required");
                var request=JObject.Parse(File.ReadAllText(input));Need(request.Value<string>("schema")=="roa.actualRibbonQueryRequest.v1","Unknown ribbon request");
                var bindings=(JArray)request["bindings"];var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach(JObject row in bindings){string file=Path.GetFullPath(row.Value<string>("file"));Need(names.Add(file)&&Hash(file)==row.Value<string>("sha256"),"Changed/duplicate ribbon dependency "+file);}
                string fixtureFile=request.Value<string>("fixtureFile");Need(names.Contains(Path.GetFullPath(fixtureFile)),"Unbound fixture");
                var fixtures=JObject.Parse(File.ReadAllText(fixtureFile));var reports=new JArray();var failures=new JArray();int vertices=0,queries=0;
                foreach(JObject f in (JArray)fixtures["fixtures"])
                {
                    var route=JsonUtility.FromJson<RoaSectorSurface.Route>(f["route"].ToString());var g=RoaBridgeRibbon.For(route);Need(g!=null,"Invalid actual Ribbon fixture");
                    var expected=(JArray)f["vertices"];Need(expected.Count==g.vertices.Length,"Actual Ribbon vertex count");
                    int mismatch=0;var mismatchExamples=new JArray();
                    for(int i=0;i<g.vertices.Length;i++)
                    {
                        var v=g.vertices[i];var e=(JObject)expected[i];vertices++;
                        foreach(var axis in new[]{"x","y","z"})
                        {
                            float actual=axis=="x"?v.x:axis=="y"?v.y:v.z,planned=e.Value<float>(axis);
                            if(Bits(actual)!=Bits(planned)){mismatch++;if(mismatchExamples.Count<12)mismatchExamples.Add(new JObject{["vertex"]=i,["axis"]=axis,["actual"]=actual,["expected"]=planned,["actualBits"]=Bits(actual),["expectedBits"]=Bits(planned)});}
                        }
                    }
                    Need(((JArray)f["indices"]).Values<int>().SequenceEqual(g.indices),"Actual Ribbon triangle order");
                    var mesh=new Mesh{name="ActualRibbonQuery_"+route.id};mesh.indexFormat=UnityEngine.Rendering.IndexFormat.UInt32;mesh.vertices=g.vertices;mesh.triangles=g.indices;mesh.RecalculateBounds();meshes.Add(mesh);
                    var host=new GameObject(mesh.name);hosts.Add(host);var collider=host.AddComponent<MeshCollider>();collider.sharedMesh=mesh;
                    var queryReports=new JArray();var p=new RoaSectorSurface.Profile{bridges=new[]{route}};
                    foreach(JObject q in (JArray)f["queries"])
                    {
                        float x=q.Value<float>("x"),z=q.Value<float>("z"),radius=q.Value<float>("radius");bool covered=q.Value<bool>("covered"),hit=RoaBridgeRibbon.TrySample(route,x,z,radius,out float h);queries++;
                        bool surfaceHit=RoaSectorSurface.BridgeAt(p,x,z,radius)==route;
                        bool ray=collider.Raycast(new Ray(new Vector3(x,mesh.bounds.max.y+10,z),Vector3.down),out RaycastHit native,mesh.bounds.size.y+20);
                        float heightError=hit?Mathf.Abs(h-q.Value<float>("height")):0,rayError=hit&&ray?Mathf.Abs(h-native.point.y):0;
                        // Ray checks apply to radius-zero point queries. Circle
                        // rejection can correctly keep its covered center.
                        bool pass=hit==covered&&surfaceHit==covered&&heightError<=.000002f&&(!covered||radius>0||ray&&rayError<=.00001f);
                        queryReports.Add(new JObject{["id"]=q.Value<string>("id"),["covered"]=hit,["expectedCovered"]=covered,["surfaceCovered"]=surfaceHit,["height"]=h,["heightError"]=heightError,["actualColliderRayHit"]=ray,["actualColliderHeight"]=ray?native.point.y:0,["rayHeightError"]=rayError,["pass"]=pass});
                        if(!pass)failures.Add(f.Value<string>("id")+"/"+q.Value<string>("id"));
                    }
                    if(mismatch>0)failures.Add(f.Value<string>("id")+"/Float32Vertices");
                    reports.Add(new JObject{["id"]=f.Value<string>("id"),["vertices"]=g.vertices.Length,["triangleIndices"]=g.indices.Length,["vertexComponentMismatches"]=mismatch,["mismatchExamples"]=mismatchExamples,["queries"]=queryReports});
                }
                // Preserve legacy special height and endpoint-only contracts.
                var straight=new RoaSectorSurface.Route{a=new RoaSectorSurface.Point{x=0,z=0},b=new RoaSectorSurface.Point{x=10,z=0},halfWidth=2,height=7};
                Need(RoaSectorSurface.BridgeAt(new RoaSectorSurface.Profile{bridges=new[]{straight}},5,0)==straight&&RoaSectorSurface.BridgeHeight(straight,5,0)==7,"Legacy endpoint-only bridge changed");
                var legacy=new RoaSectorSurface.Route{style="legacyDam",points=new[]{new RoaSectorSurface.Point{x=-110,z=-106},new RoaSectorSurface.Point{x=-100,z=-106}},halfWidth=2};
                Need(RoaSectorSurface.BridgeHeight(legacy,-105,-106)==RoaDamRoadWaterProjection.BridgeWalkHeightAt(-105,-106),"Legacy dam height changed");
                result["reports"]=reports;result["failures"]=failures;result["verticesChecked"]=vertices;result["queriesChecked"]=queries;result["bindings"]=bindings;result["requestSHA256"]=Hash(input);
                foreach(JObject row in bindings)Need(Hash(row.Value<string>("file"))==row.Value<string>("sha256"),"Ribbon dependency changed during probe");
                Need(failures.Count==0,"Actual Ribbon parity/coverage failed");result["status"]="PASS";exit=0;
            }
            catch(Exception error){result["error"]=error.ToString();Debug.LogException(error);}
            finally
            {
                foreach(var host in hosts)if(host!=null)Object.DestroyImmediate(host);foreach(var mesh in meshes)if(mesh!=null)Object.DestroyImmediate(mesh);
                if(!string.IsNullOrEmpty(output)){Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output)));File.WriteAllText(output,result.ToString());}
                if(Application.isBatchMode)EditorApplication.Exit(exit);
            }
        }
    }
}
#endif
