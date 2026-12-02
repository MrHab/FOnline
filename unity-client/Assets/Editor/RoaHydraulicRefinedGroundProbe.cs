#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using UnityEditor;
using UnityEngine;
using static RealmOfAshes.World.RoaSolvedDryRoadRetaining;
using Object=UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    // Terrain-only capture. No fabricated dry-road recipe, BEFORE phase or saved scene.
    public static class RoaHydraulicRefinedGroundProbe
    {
        private const string RequestSchema="roa.hydraulicRefinedGroundRequest.v1";
        private static string FileHash(string p)=>BytesHash(File.ReadAllBytes(p));
        private static string Full(string p)=>Path.GetFullPath(p);
        private static void Bindings(JObject request)
        {
            var rows=request["bindings"] as JArray;Require(rows!=null&&rows.Count>0,"missing hydraulic capture inputs");
            var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach(JObject row in rows){string p=Full(row.Value<string>("file"));Require(seen.Add(p)&&FileHash(p)==row.Value<string>("sha256"),"changed/duplicate hydraulic input "+p);}
        }
        private static string Bound(JObject request,JObject binding)
        {
            Require(binding!=null,"missing hydraulic file reference");string p=Full(binding.Value<string>("file")),h=binding.Value<string>("sha256");
            Require(((JArray)request["bindings"]).OfType<JObject>().Count(r=>string.Equals(Full(r.Value<string>("file")),p,StringComparison.OrdinalIgnoreCase)&&r.Value<string>("sha256")==h)==1&&FileHash(p)==h,"unbound hydraulic file "+p);return p;
        }
        private static string ExternalNew(string file)
        {
            string p=Full(file),repo=Full(Path.Combine(Application.dataPath,"../.."));
            Require(!p.StartsWith(repo+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)&&!File.Exists(p),"hydraulic output must be new and external");Directory.CreateDirectory(Path.GetDirectoryName(p));return p;
        }
        private static void WriteNew(string file,Action<JsonTextWriter> write)
        {
            using(var stream=new FileStream(ExternalNew(file),FileMode.CreateNew,FileAccess.Write))
            using(var text=new StreamWriter(stream,new UTF8Encoding(false)))using(var writer=new JsonTextWriter(text)){write(writer);writer.Flush();text.Write('\n');}
        }
        private static void Property(JsonTextWriter w,string key,string value){w.WritePropertyName(key);w.WriteValue(value);}
        private static void Mesh(JsonTextWriter w,Vector3[] v,int[] ix)
        {
            w.WriteStartObject();Property(w,"meshSHA256",MeshHash(v,ix));w.WritePropertyName("vertexBits");w.WriteStartArray();
            foreach(var p in v)foreach(float f in new[]{p.x,p.y,p.z}){Require(Finite(f),"nonfinite actual hydraulic mesh");w.WriteValue((long)unchecked((uint)BitConverter.SingleToInt32Bits(f)));}
            w.WriteEndArray();w.WritePropertyName("indices");w.WriteStartArray();foreach(int i in ix){Require(i>=0&&i<v.Length,"invalid actual hydraulic triangle");w.WriteValue(i);}w.WriteEndArray();w.WriteEndObject();
        }
        private static JObject Floor(RoaSectorSurface.Profile p,RoaSectorSurface.Foundation f,Vector3[] v,int[] ix,RoaGlobalMapRelief relief)
        {
            var surface=new RoaMeshSurfaceHeight(v,ix);var points=new JArray();double max=0;int inside=0;
            foreach(var q in f.levelPoints)
            {
                if(q.x<-.5f*p.width||q.x>.5f*p.width||q.z<-.5f*p.depth||q.z>.5f*p.depth)continue;
                Require(surface.TryHeight(q.x,q.z,out float h),"actual refined collector floor has a hole");inside++;max=Math.Max(max,Math.Abs((double)h-q.h));
                points.Add(new JObject{["x"]=q.x,["z"]=q.z,["targetH"]=q.h,["actualMeshH"]=h,["difference"]=(double)h-q.h,["actualAnalyticH"]=RoaSectorSurface.Height(p,relief,q.x,q.z),["meshMinusAnalytic"]=(double)h-RoaSectorSurface.Height(p,relief,q.x,q.z)});
            }
            Require(inside>1,"no actual owner collector floor stations");return new JObject{["schema"]="roa.actualHydraulicIndexedFloorDiagnostic.v1",["points"]=points,["maximumAbsoluteTargetError"]=max,["meaning"]="Actual indexed terrain centreline samples only; lining, whole-face support, flow capacity and traffic/native bearings remain unaccepted."};
        }
        private static void Execute()
        {
            string requestFile=Environment.GetEnvironmentVariable("ROA_HYDRAULIC_GROUND_REQUEST"),preview=Environment.GetEnvironmentVariable("ROA_SURFACE_PREVIEW_INPUT"),output=Environment.GetEnvironmentVariable("ROA_HYDRAULIC_GROUND_OUT");
            Require(!string.IsNullOrEmpty(requestFile)&&!string.IsNullOrEmpty(preview)&&!string.IsNullOrEmpty(output),"explicit hydraulic request/preview/output required");
            string requestSHA=FileHash(requestFile);var request=JObject.Parse(File.ReadAllText(requestFile));Require(request.Value<string>("schema")==RequestSchema&&request.Value<string>("mode")=="private-hydraulic-prototype-refined-ground","unknown hydraulic diagnostic mode");Bindings(request);
            Require(Full(request.Value<string>("projectPath"))==Full(Path.Combine(Application.dataPath,".."))&&Bound(request,request["catalog"] as JObject)==Full(preview),"wrong project or full-catalogue context");
            // Streaming selects metadata only; avoid a second 70MB catalogue object tree.
            JObject field=null;int count=0;var sourceOwners=new HashSet<string>(StringComparer.Ordinal);var sourceIndices=new Dictionary<string,int>(StringComparer.Ordinal);
            using(var stream=File.OpenText(preview))using(var reader=new JsonTextReader(stream))
            {
                Require(reader.Read()&&reader.TokenType==JsonToken.StartObject,"invalid hydraulic catalogue");
                while(reader.Read()&&reader.TokenType!=JsonToken.EndObject)
                {
                    Require(reader.TokenType==JsonToken.PropertyName,"invalid hydraulic catalogue property");string key=(string)reader.Value;Require(reader.Read(),"truncated hydraulic catalogue");
                    if(key=="relief")field=JObject.Load(reader);
                    else if(key=="profiles")
                    {
                        Require(reader.TokenType==JsonToken.StartArray,"missing hydraulic profile array");
                        while(reader.Read()&&reader.TokenType!=JsonToken.EndArray)
                        {
                            // One profile at a time; native decoder remains the ordinary JsonUtility path.
                            var row=JObject.Load(reader);count++;
                            if((row["foundations"] as JArray)?.OfType<JObject>().Any(f=>f.Value<string>("worldKey")==request.Value<string>("foundationWorldKey"))==true){string id=row.Value<string>("zoneId");sourceOwners.Add(id);var foundations=(JArray)row["foundations"];var indices=foundations.Select((f,i)=>new{f,i}).Where(v=>v.f.Value<string>("worldKey")==request.Value<string>("foundationWorldKey")).Select(v=>v.i).ToArray();Require(indices.Length==1,"ambiguous actual source hydraulic foundation");sourceIndices.Add(id,indices[0]);}
                        }
                    }
                    else reader.Skip();
                }
            }
            var owners=request["owners"] as JArray;Require(count==197&&owners?.Count==2&&sourceOwners.SetEquals(owners.OfType<JObject>().Select(o=>o.Value<string>("zoneId"))),"full197 actual hydraulic owner union differs");
            var all=RoaSectorSurface.AllProfiles.ToDictionary(p=>p.zoneId,StringComparer.Ordinal);Require(all.Count==197,"native hydraulic profile context absent");var relief=Resources.Load<RoaGlobalMapRelief>(RoaGlobalMapRelief.ResourceKey);RoaSolvedDryRoadRetainingNativeStage.AssertActualRelief(field,relief);
            var captured=new JArray();var destinations=new HashSet<string>(StringComparer.OrdinalIgnoreCase){ExternalNew(output)};
            foreach(JObject owner in owners){Require(destinations.Add(ExternalNew(owner.Value<string>("output"))),"duplicate hydraulic output");}
            foreach(JObject owner in owners)
            {
                string id=owner.Value<string>("zoneId");Require(all.TryGetValue(id,out var p)&&!p.legacyDam&&p.locationId==owner.Value<string>("locationId"),"unknown/legacy hydraulic owner");
                Require(p.hasGroundLattice&&p.groundLattice!=null&&p.groundLattice.geometryHash==owner.Value<string>("sourceGroundHash")&&p.groundLattice.profileGeometryHash==owner.Value<string>("sourceProfileHash")&&p.groundLattice.codeHash==owner.Value<string>("sourceCodeHash"),"hydraulic actual base cache binding mismatch");
                Require(p.surfacePatches?.Length==owner.Value<int>("surfacePatchCells")&&p.surfacePatches.Length>0,"hydraulic refined cells absent");
                Require(owner["foundationIndex"]?.Type==JTokenType.Integer&&owner.Value<int>("foundationIndex")==sourceIndices[id],"actual source foundation index mismatch");int foundationIndex=sourceIndices[id];Require(p.foundations!=null&&foundationIndex>=0&&foundationIndex<p.foundations.Length,"native foundation index absent");var floor=p.foundations[foundationIndex];Require(floor!=null&&floor.id==owner.Value<string>("foundationId")&&floor.foreign==owner.Value<bool>("foundationForeign")&&floor.afterRoads&&!floor.fillWater&&floor.levelPoints?.Length>1,"actual indexed late collector foundation differs");
                UnityEngine.Mesh ground=null,water=null;
                try
                {
                    ground=RoaSolvedDryRoadRetainingNativeStage.BuildActualGround(p,relief);var vertices=ground.vertices;var indices=ground.triangles;
                    Require(indices.Length/3>32768,"actual refined geometry was not applied");
                    water=p.waterIndices?.Length>0?RoaSectorWaterMesh.Build(p,vertices,p.terrainSegments==256?256:128,indices):new UnityEngine.Mesh();
                    var floorDiagnostic=Floor(p,floor,vertices,indices,relief);string file=owner.Value<string>("output");
                    WriteNew(file,w=>{w.WriteStartObject();Property(w,"schema","roa.actualHydraulicRefinedOwnerGround.v1");Property(w,"mode","private-hydraulic-prototype-refined-ground");Property(w,"requestSHA256",requestSHA);Property(w,"catalogSHA256",FileHash(preview));Property(w,"zoneId",id);Property(w,"locationId",p.locationId);Property(w,"coordinateFrame","owner-native");Property(w,"sourceGroundHash",p.groundLattice.geometryHash);Property(w,"sourceProfileHash",p.groundLattice.profileGeometryHash);Property(w,"sourceCodeHash",p.groundLattice.codeHash);w.WritePropertyName("ground");Mesh(w,vertices,indices);w.WritePropertyName("actualWater");Mesh(w,water.vertices,water.triangles);w.WritePropertyName("floorDiagnostic");floorDiagnostic.WriteTo(w);w.WritePropertyName("actualNativeMeshGenerated");w.WriteValue(true);w.WritePropertyName("constructionAccepted");w.WriteValue(false);w.WritePropertyName("worldAccepted");w.WriteValue(false);w.WriteEndObject();});
                    captured.Add(new JObject{["zoneId"]=id,["file"]=Full(file),["sha256"]=FileHash(file),["meshSHA256"]=MeshHash(vertices,indices),["vertices"]=vertices.Length,["triangles"]=indices.Length/3,["floorDiagnostic"]=floorDiagnostic});
                }
                finally{if(ground!=null)Object.DestroyImmediate(ground);if(water!=null)Object.DestroyImmediate(water);}
            }
            Bindings(request);Require(FileHash(requestFile)==requestSHA,"hydraulic request changed during capture");
            var result=new JObject{["schema"]="roa.actualHydraulicRefinedGroundCapture.v1",["requestSHA256"]=requestSHA,["catalogSHA256"]=FileHash(preview),["actualNativeMeshGenerated"]=true,["constructionAccepted"]=false,["worldAccepted"]=false,["owners"]=captured};WriteNew(output,w=>result.WriteTo(w));Debug.Log("[HYDRAULIC REFINED GROUND] actual owner meshes captured; construction/traffic/native contact unaccepted");
        }
        public static void Run(){try{Execute();if(Application.isBatchMode)EditorApplication.Exit(0);}catch(Exception e){Debug.LogException(e);if(Application.isBatchMode)EditorApplication.Exit(1);else throw;}}
    }
}
#endif
