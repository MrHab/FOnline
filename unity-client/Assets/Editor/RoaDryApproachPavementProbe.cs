#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using RealmOfAshes.World;

namespace RealmOfAshes.EditorTools
{
    // A focused actual native construction test. World movement is verified
    // separately after the source-bound approaches are generated and saved.
    public static class RoaDryApproachPavementProbe
    {
        static void Require(bool ok,string message) { if(!ok)throw new InvalidOperationException(message); }
        static string SHA(byte[] bytes) { using(var h=SHA256.Create())return BitConverter.ToString(h.ComputeHash(bytes)).Replace("-","").ToLowerInvariant(); }
        static void Verify(string root,JArray rows) { foreach(JObject row in rows)Require(SHA(File.ReadAllBytes(Path.Combine(root,row.Value<string>("file"))))==row.Value<string>("sha256"),"Pavement source changed"); }
        public static void Run()
        {
            var allocated=new List<UnityEngine.Object>();
            try
            {
                string requestFile=Environment.GetEnvironmentVariable("ROA_DRY_PAVEMENT_PROBE_REQUEST"),output=Environment.GetEnvironmentVariable("ROA_DRY_PAVEMENT_PROBE_OUT");
                byte[] bytes=File.ReadAllBytes(requestFile);JObject request=JObject.Parse(System.Text.Encoding.UTF8.GetString(bytes));
                Require(request.Value<string>("schema")=="roa.dryPavementNativeProbeRequest.v1"&&!File.Exists(output),"New exact pavement probe request required");
                string root=Directory.GetParent(Directory.GetParent(Application.dataPath).FullName).FullName;var bindings=(JArray)request["bindings"];Verify(root,bindings);
                var p=RoaFiniteRoadFormation.DecodeProfile(request["profile"].ToString());var route=RoaDryApproachPavement.DecodeRoute(p,request["route"].ToString());
                var data=RoaDryApproachPavement.BuildData(p,route);JArray expectedVertices=(JArray)request["expectedVertices"],expectedIndices=(JArray)request["expectedIndices"];
                Require(data.vertices.Length==expectedVertices.Count&&data.indices.Length==expectedIndices.Count,"Native mesh topology differs from JS producer");
                for(int i=0;i<data.vertices.Length;i++) { Vector3 v=data.vertices[i];JToken e=expectedVertices[i];Require(v.x==e.Value<float>("x")&&v.y==e.Value<float>("h")&&v.z==e.Value<float>("z"),"Native pavement vertex differs at "+i); }
                for(int i=0;i<data.indices.Length;i++)Require(data.indices[i]==expectedIndices[i].Value<int>(),"Native pavement index differs");
                int additionalCases=0;
                if(request["additionalCases"] is JArray cases)foreach(JObject fixture in cases)
                {
                    var fp=RoaFiniteRoadFormation.DecodeProfile(fixture["profile"].ToString());var fr=RoaDryApproachPavement.DecodeRoute(fp,fixture["route"].ToString());var actual=RoaDryApproachPavement.BuildData(fp,fr);
                    var ev=(JArray)fixture["expectedVertices"];var ei=(JArray)fixture["expectedIndices"];Require(actual.vertices.Length==ev.Count&&actual.indices.Length==ei.Count,"Additional pavement topology mismatch");
                    for(int i=0;i<actual.vertices.Length;i++){Vector3 v=actual.vertices[i];Require(v.x==ev[i].Value<float>("x")&&v.y==ev[i].Value<float>("h")&&v.z==ev[i].Value<float>("z"),"Additional native pavement differs "+fixture.Value<string>("name")+" vertex "+i);}
                    for(int i=0;i<actual.indices.Length;i++)Require(actual.indices[i]==ei[i].Value<int>(),"Additional pavement index differs");additionalCases++;
                }
                string good=route.pavementGeometryHash;route.pavementGeometryHash=new string('0',64);bool rejected=false;try { RoaDryApproachPavement.BuildData(p,route); } catch(InvalidOperationException) { rejected=true; }finally { route.pavementGeometryHash=good; }Require(rejected,"Stale mesh hash accepted");
                var mesh=new Mesh { name="ActualDryPavementProbe",vertices=data.vertices,triangles=data.indices,uv=data.uv };mesh.RecalculateBounds();allocated.Add(mesh);
                var go=new GameObject("ActualDryPavementProbe");allocated.Add(go);var collider=go.AddComponent<MeshCollider>();collider.sharedMesh=mesh;
                Physics.SyncTransforms();int rayChecks=0;float maxRayError=0;
                foreach(var a in route.points) { Require(collider.Raycast(new Ray(new Vector3(a.x,a.h+2,a.z),Vector3.down),out RaycastHit hit,4),"Actual pavement collider has a hole");maxRayError=Mathf.Max(maxRayError,Mathf.Abs(hit.point.y-a.h));Require(Mathf.Abs(hit.point.y-a.h)<.001f,"Actual collider top does not match walking height");rayChecks++; }
                var ground=new GameObject("ActualDryPavementGround");allocated.Add(ground);ground.transform.position=new Vector3(6,.76f,0);var box=ground.AddComponent<BoxCollider>();box.size=new Vector3(40,.2f,16);
                var bridge=new GameObject("ActualDryPavementBridge");allocated.Add(bridge);bridge.transform.position=new Vector3(-1,.94f,0);var bridgeBox=bridge.AddComponent<BoxCollider>();bridgeBox.size=new Vector3(2,.12f,8);
                var actor=new GameObject("ActualDryPavementWalker");allocated.Add(actor);actor.transform.position=new Vector3(-1,1.02f,0);var controller=actor.AddComponent<CharacterController>();controller.radius=.38f;controller.height=1.82f;controller.center=new Vector3(0,.91f,0);controller.skinWidth=.02f;controller.stepOffset=.3f;controller.slopeLimit=45;
                Physics.SyncTransforms();for(int i=0;i<12;i++)controller.Move(Vector3.down*.06f);float lastY=actor.transform.position.y,maxStep=0;int steps=0;
                for(int i=0;i<250&&actor.transform.position.x<13;i++) { controller.Move(new Vector3(.06f,-.06f,0));float y=actor.transform.position.y;maxStep=Mathf.Max(maxStep,Mathf.Abs(y-lastY));lastY=y;steps++; }
                Require(actor.transform.position.x>12.8f&&Mathf.Abs(actor.transform.position.y-.88f)<.06f&&maxStep<.08f,"Native walker cannot cross both pavement interfaces smoothly");
                Verify(root,bindings);Require(SHA(File.ReadAllBytes(requestFile))==SHA(bytes),"Pavement request changed");
                File.WriteAllText(output,new JObject { ["schema"]="roa.dryPavementNativeProbe.v1",["status"]="PASS",["requestSHA256"]=SHA(bytes),["unityVersion"]=Application.unityVersion,["nativeVertices"]=data.vertices.Length,["nativeIndices"]=data.indices.Length,["additionalExactNativeCases"]=additionalCases,["nativeGeometrySHA256"]=RoaDryApproachPavement.GeometryHash(p,route,data),["rayChecks"]=rayChecks,["maxRayError"]=maxRayError,["staleGeometryRejected"]=rejected,["walkerSteps"]=steps,["walkerEndX"]=actor.transform.position.x,["maximumVerticalStep"]=maxStep,["bindings"]=bindings,["sceneSaved"]=false,["actualWorldAccepted"]=false }.ToString(Formatting.Indented));
                Debug.Log("[ROA] Dry pavement actual native mesh, hash, collider and walker PASS");if(Application.isBatchMode)EditorApplication.Exit(0);
            }
            catch(Exception e)
            {
                string output=Environment.GetEnvironmentVariable("ROA_DRY_PAVEMENT_PROBE_OUT");
                if(!string.IsNullOrEmpty(output)&&!File.Exists(output+".failure.json"))
                {
                    var failure=new JObject { ["status"]="FAIL",["error"]=e.ToString(),["actualGeometryHash"]=e.Data["actualGeometryHash"]?.ToString(),["expectedGeometryHash"]=e.Data["expectedGeometryHash"]?.ToString() };
                    if(e.Data["nativeVertices"] is Vector3[] vertices){var rows=new JArray();foreach(Vector3 v in vertices)rows.Add(new JObject{["x"]=v.x,["h"]=v.y,["z"]=v.z});failure["nativeVertices"]=rows;}
                    if(e.Data["nativeIndices"] is int[] indices)failure["nativeIndices"]=new JArray(indices);
                    foreach(string key in new[]{"nativeSource","nativeCenters"})if(e.Data[key] is Vector3[] samples){var rows=new JArray();foreach(Vector3 v in samples)rows.Add(new JObject{["x"]=v.x,["h"]=v.y,["z"]=v.z});failure[key]=rows;}
                    File.WriteAllText(output+".failure.json",failure.ToString(Formatting.Indented));
                }
                Debug.LogError(e);if(Application.isBatchMode)EditorApplication.Exit(1);else throw;
            }
            finally { for(int i=allocated.Count-1;i>=0;i--)if(allocated[i]!=null)UnityEngine.Object.DestroyImmediate(allocated[i]); }
        }
    }
}
#endif
