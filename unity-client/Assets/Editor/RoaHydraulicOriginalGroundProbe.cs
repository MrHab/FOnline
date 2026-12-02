#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using UnityEngine;
using UnityEditor;
using static RealmOfAshes.World.RoaSolvedDryRoadRetaining;
using Object=UnityEngine.Object;
namespace RealmOfAshes.EditorTools
{
    // Projects an immutable ORIGINAL source stage with the CURRENT native
    // producer. It does not manufacture BEFORE by removing AFTER treatments.
    public static class RoaHydraulicOriginalGroundProbe
    {
        private static string Hash(string file)=>BytesHash(File.ReadAllBytes(file));
        private static string Full(string file)=>Path.GetFullPath(file);
        private static void NewOutput(string file)
        {
            string target=Full(file),repo=Full(Path.Combine(Application.dataPath,"../.."));
            Require(!target.StartsWith(repo+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)&&!File.Exists(target),"new external original ground output required");
            Directory.CreateDirectory(Path.GetDirectoryName(target));
        }
        private static void CheckBindings(JObject r)
        {
            Require(r["bindings"] is JArray,"missing immutable original source closure");
            var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach(JObject b in (JArray)r["bindings"]){string f=Full(b.Value<string>("file"));Require(seen.Add(f)&&Hash(f)==b.Value<string>("sha256"),"original input changed "+f);}
        }
        private static void WriteMesh(JsonWriter w,Mesh mesh)
        {
            var v=mesh.vertices;var ids=mesh.triangles;w.WriteStartObject();w.WritePropertyName("meshSHA256");w.WriteValue(MeshHash(v,ids));
            w.WritePropertyName("vertexBits");w.WriteStartArray();foreach(var p in v)foreach(float f in new[]{p.x,p.y,p.z}){Require(Finite(f),"nonfinite original native vertex");w.WriteValue((long)unchecked((uint)BitConverter.SingleToInt32Bits(f)));}w.WriteEndArray();
            w.WritePropertyName("indices");w.WriteStartArray();foreach(int i in ids){Require(i>=0&&i<v.Length,"invalid original indexed face");w.WriteValue(i);}w.WriteEndArray();w.WriteEndObject();
        }
        private static void Execute()
        {
            string requestFile=Environment.GetEnvironmentVariable("ROA_HYDRAULIC_ORIGINAL_REQUEST"),preview=Environment.GetEnvironmentVariable("ROA_SURFACE_PREVIEW_INPUT"),output=Environment.GetEnvironmentVariable("ROA_HYDRAULIC_ORIGINAL_OUT");
            Require(!string.IsNullOrEmpty(requestFile)&&!string.IsNullOrEmpty(preview)&&!string.IsNullOrEmpty(output),"explicit original request/context/output required");
            string requestHash=Hash(requestFile);var r=JObject.Parse(File.ReadAllText(requestFile));Require(r.Value<string>("schema")=="roa.hydraulicOriginalGroundRequest.v1"&&r.Value<string>("mode")=="current-native-projection-of-immutable-original-A7","unknown original capture mode");CheckBindings(r);
            var b=r["originalStage"] as JObject;Require(b!=null&&Full(b.Value<string>("file"))==Full(preview)&&Hash(preview)==b.Value<string>("sha256"),"original stage identity mismatch");
            Require(((JArray)r["bindings"]).OfType<JObject>().Count(v=>Full(v.Value<string>("file"))==Full(preview)&&v.Value<string>("sha256")==b.Value<string>("sha256"))==1,"unbound original stage");
            Require(Full(r.Value<string>("projectPath"))==Full(Path.Combine(Application.dataPath,"..")),"original native project mismatch");
            JObject field=null;string stageSchema=null,snapshot=null;int count=0;
            using(var stream=File.OpenText(preview))using(var reader=new JsonTextReader(stream))
            {
                Require(reader.Read()&&reader.TokenType==JsonToken.StartObject,"invalid original stage");
                while(reader.Read()&&reader.TokenType!=JsonToken.EndObject){Require(reader.TokenType==JsonToken.PropertyName,"invalid stage field");string key=(string)reader.Value;Require(reader.Read(),"truncated stage");if(key=="schema")stageSchema=(string)reader.Value;else if(key=="sourceSnapshot")snapshot=(string)reader.Value;else if(key=="relief")field=JObject.Load(reader);else if(key=="profiles"){Require(reader.TokenType==JsonToken.StartArray,"original profiles absent");while(reader.Read()&&reader.TokenType!=JsonToken.EndArray){var p=JObject.Load(reader);Require(p["sharedHydraulicBoundary"]==null&&!((p["foundations"] as JArray)?.OfType<JObject>().Any(f=>f.Value<string>("worldKey")=="world_zero_collector_connected")??false),"original stage contains AFTER collector source");count++;}}else reader.Skip();}
            }
            Require(stageSchema=="roa.sectorSurfaceStage.v1"&&snapshot==r.Value<string>("originalSourceSnapshot")&&count==197,"wrong immutable original stage");
            var all=RoaSectorSurface.AllProfiles.ToDictionary(p=>p.zoneId,StringComparer.Ordinal);Require(all.Count==197,"original full197 native context missing");var relief=Resources.Load<RoaGlobalMapRelief>(RoaGlobalMapRelief.ResourceKey);RoaSolvedDryRoadRetainingNativeStage.AssertActualRelief(field,relief);
            var owners=r["owners"] as JArray;Require(owners?.Count==2&&owners.OfType<JObject>().Select(o=>o.Value<string>("zoneId")).OrderBy(x=>x).SequenceEqual(new[]{"z_10_02","z_10_03"}),"original owner union differs");NewOutput(output);var destinations=new HashSet<string>(StringComparer.OrdinalIgnoreCase){Full(output)};foreach(JObject o in owners){NewOutput(o.Value<string>("output"));Require(destinations.Add(Full(o.Value<string>("output"))),"duplicate original output");}
            var liningFixture=RoaMaintainedHydraulicLiningFixture.Validate();var rows=new JArray();foreach(JObject o in owners)
            {
                string id=o.Value<string>("zoneId");Require(all.TryGetValue(id,out var p)&&p.locationId==o.Value<string>("locationId")&&!p.legacyDam&&!p.hasGroundLattice&&(p.surfacePatches==null||p.surfacePatches.Length==0),"original source is not regular uncached actual source");Mesh ground=null,water=null;
                try
                {
                    ground=RoaSolvedDryRoadRetainingNativeStage.BuildActualGround(p,relief);water=p.waterIndices?.Length>0?RoaSectorWaterMesh.Build(p,ground.vertices,p.terrainSegments==256?256:128,ground.triangles):new Mesh();string file=o.Value<string>("output");
                    using(var stream=new FileStream(file,FileMode.CreateNew,FileAccess.Write))using(var text=new StreamWriter(stream,new UTF8Encoding(false)))using(var w=new JsonTextWriter(text))
                    {w.WriteStartObject();foreach(var prop in new[]{new JProperty("schema","roa.actualOriginalHydraulicOwnerGround.v1"),new JProperty("mode",r.Value<string>("mode")),new JProperty("requestSHA256",requestHash),new JProperty("sourceStageSHA256",b.Value<string>("sha256")),new JProperty("originalSourceSnapshot",snapshot),new JProperty("sourceGroundHash",r.Value<string>("originalSourceGroundHash")),new JProperty("currentNativeCodeHash",r.Value<string>("currentNativeCodeHash")),new JProperty("zoneId",id),new JProperty("locationId",p.locationId),new JProperty("coordinateFrame","owner-native")})prop.WriteTo(w);w.WritePropertyName("ground");WriteMesh(w,ground);w.WritePropertyName("actualWater");WriteMesh(w,water);w.WritePropertyName("actualNativeMeshGenerated");w.WriteValue(true);w.WritePropertyName("worldAccepted");w.WriteValue(false);w.WriteEndObject();}
                    rows.Add(new JObject{["zoneId"]=id,["file"]=Full(file),["sha256"]=Hash(file),["meshSHA256"]=MeshHash(ground.vertices,ground.triangles),["vertices"]=ground.vertexCount,["triangles"]=ground.triangles.Length/3});
                }
                finally{if(ground!=null)Object.DestroyImmediate(ground);if(water!=null)Object.DestroyImmediate(water);}
            }
            CheckBindings(r);Require(Hash(requestFile)==requestHash,"original request changed");var result=new JObject{["schema"]="roa.actualOriginalHydraulicGroundCapture.v1",["requestSHA256"]=requestHash,["sourceStageSHA256"]=b.Value<string>("sha256"),["originalSourceSnapshot"]=snapshot,["currentNativeCodeHash"]=r.Value<string>("currentNativeCodeHash"),["owners"]=rows,["liningCapabilityFixture"]=liningFixture,["actualNativeMeshGenerated"]=true,["worldAccepted"]=false};using(var stream=new FileStream(output,FileMode.CreateNew,FileAccess.Write))using(var w=new StreamWriter(stream,new UTF8Encoding(false)))w.Write(result.ToString());
        }
        // Optional geometry-only companion for the missing genuine p09 A7
        // reference. Default path returns before touching terrain or context.
        public static JObject CaptureEmbeddedOriginalA7(JObject parent)
        {
            var option=parent["originalA7Ground"] as JObject;
            if(parent["originalA7Ground"]==null)return null;
            Require(option!=null,"original A7 option must be an object");
            string preview=Environment.GetEnvironmentVariable("ROA_SURFACE_PREVIEW_INPUT");
            Action<JObject,string> validate=(o,p)=>
            {
                Require(o.Properties().Select(v=>v.Name).OrderBy(v=>v,StringComparer.Ordinal).SequenceEqual(new[]{"currentNativeCodeHash","originalSourceGroundHash","originalSourceSnapshot","originalStage","owners","schema"}),"unknown original A7 option keys");
                Require(o.Value<string>("schema")=="roa.embeddedOriginalA7GroundRequest.v1","unknown embedded original mode");
                Require(o.Value<string>("originalSourceSnapshot")=="8dc6fcdd1ee9ff0fb0dd27145c4645617c6f7a34866a7178390286966fdce9d7"&&o.Value<string>("originalSourceGroundHash")=="bf3b047d06ac7e75839acea373c77bdf460332e345aabb5bc9f14bbfb6e4c195","wrong immutable A7 epoch");
                var b=o["originalStage"] as JObject;Require(b!=null&&b.Properties().Select(v=>v.Name).OrderBy(v=>v,StringComparer.Ordinal).SequenceEqual(new[]{"file","sha256"}),"invalid original A7 stage binding");
                Require(b.Value<string>("sha256")=="525aa10c91e7f37b61e500de8a6015d9253f517f1468ed38e27c93ca2dd2be83","not the genuine immutable A7 stage");
                Require(!string.IsNullOrEmpty(p)&&Full(p)==Full(b.Value<string>("file")),"original A7 preview differs");
                Require(Hash(p)==b.Value<string>("sha256")&&((JArray)parent["bindings"]).OfType<JObject>().Count(v=>Full(v.Value<string>("file"))==Full(p)&&v.Value<string>("sha256")==b.Value<string>("sha256"))==1,"unbound or changed original A7 stage");
                string native=o.Value<string>("currentNativeCodeHash");Require(native!=null&&native.Length==64&&native.All(c=>"0123456789abcdef".Contains(c)),"missing current native producer binding");
                var owners=o["owners"] as JArray;Require(owners?.Count==1&&owners[0] is JObject own&&own.Properties().Select(v=>v.Name).OrderBy(v=>v,StringComparer.Ordinal).SequenceEqual(new[]{"locationId","zoneId"})&&own.Value<string>("zoneId")=="z_09_03"&&own.Value<string>("locationId")=="z_09_03","original A7 embedded owner union differs");
            };
            CheckBindings(parent);validate(option,preview);
            var negative=new JArray();Action<Action,string> reject=(fn,name)=>{bool held=false;try{fn();}catch(InvalidOperationException){held=true;}Require(held,"embedded original negative accepted "+name);negative.Add(name);};
            var bad=(JObject)option.DeepClone();bad["originalStage"]["sha256"]=new string('0',64);reject(()=>validate(bad,preview),"wrong-original-A7-stage-hash");
            reject(()=>validate(option,preview+".not-original"),"wrong-original-preview");
            bad=(JObject)option.DeepClone();bad["owners"][0]["zoneId"]="z_10_03";reject(()=>validate(bad,preview),"wrong-original-owner");
            bad=(JObject)option.DeepClone();bad["allowAfterSource"]=true;reject(()=>validate(bad,preview),"unknown-original-option");
            JObject field=null;string schema=null,snapshot=null;int count=0;
            using(var stream=File.OpenText(preview))using(var reader=new JsonTextReader(stream))
            {
                Require(reader.Read()&&reader.TokenType==JsonToken.StartObject,"invalid original stage");
                while(reader.Read()&&reader.TokenType!=JsonToken.EndObject){Require(reader.TokenType==JsonToken.PropertyName,"invalid stage field");string key=(string)reader.Value;Require(reader.Read(),"truncated stage");if(key=="schema")schema=(string)reader.Value;else if(key=="sourceSnapshot")snapshot=(string)reader.Value;else if(key=="relief")field=JObject.Load(reader);else if(key=="profiles"){Require(reader.TokenType==JsonToken.StartArray,"original profiles absent");while(reader.Read()&&reader.TokenType!=JsonToken.EndArray){var row=JObject.Load(reader);Require(row["sharedHydraulicBoundary"]==null&&!((row["foundations"] as JArray)?.OfType<JObject>().Any(f=>f.Value<string>("worldKey")=="world_zero_collector_connected")??false),"original stage contains AFTER collector source");count++;}}else reader.Skip();}
            }
            Require(schema=="roa.sectorSurfaceStage.v1"&&snapshot==option.Value<string>("originalSourceSnapshot")&&count==197,"wrong immutable original stage");
            var all=RoaSectorSurface.AllProfiles.ToDictionary(p=>p.zoneId,StringComparer.Ordinal);Require(all.Count==197,"original full197 native context missing");
            var expected=RoaFiniteRoadFormation.DecodeCatalog(File.ReadAllText(preview)).ToDictionary(p=>p.zoneId,StringComparer.Ordinal);
            Require(expected.Count==197&&all.Keys.OrderBy(v=>v,StringComparer.Ordinal).SequenceEqual(expected.Keys.OrderBy(v=>v,StringComparer.Ordinal)),"cached original owner union differs");
            // Compare persisted fields only. Json.NET also traverses Point.Vector.normalized,
            // a computed Unity property that is absent from the authored catalog.
            Func<RoaSectorSurface.Profile,JObject> persisted=p=>JObject.Parse(RoaFiniteRoadFormation.EncodeProfile(p));
            foreach(var pair in expected)Require(JToken.DeepEquals(persisted(all[pair.Key]),persisted(pair.Value)),"cached actual context is not genuine A7 "+pair.Key);
            var sourceSample=expected.Values.First(p=>p.roads?.Any(r=>r?.a!=null)==true);
            var changedRoad=RoaFiniteRoadFormation.DecodeProfile(RoaFiniteRoadFormation.EncodeProfile(sourceSample));
            changedRoad.roads.First(r=>r?.a!=null).a.x+=.125f;
            Require(!JToken.DeepEquals(persisted(sourceSample),persisted(changedRoad)),"cached actual context ignored authored road control");
            var changedTerrain=RoaFiniteRoadFormation.DecodeProfile(RoaFiniteRoadFormation.EncodeProfile(sourceSample));
            changedTerrain.datum+=.125f;
            Require(!JToken.DeepEquals(persisted(sourceSample),persisted(changedTerrain)),"cached actual context ignored authored terrain datum");
            negative.Add("changed-authored-road-control");
            negative.Add("changed-authored-terrain-datum");
            var relief=Resources.Load<RoaGlobalMapRelief>(RoaGlobalMapRelief.ResourceKey);RoaSolvedDryRoadRetainingNativeStage.AssertActualRelief(field,relief);
            Require(all.TryGetValue("z_09_03",out var profile)&&profile.locationId=="z_09_03"&&!profile.legacyDam&&!profile.hasGroundLattice&&(profile.surfacePatches==null||profile.surfacePatches.Length==0),"original p09 is not regular uncached actual source");
            Mesh ground=null,water=null;JObject result;
            try
            {
                ground=RoaSolvedDryRoadRetainingNativeStage.BuildActualGround(profile,relief);
                water=profile.waterIndices?.Length>0?RoaSectorWaterMesh.Build(profile,ground.vertices,profile.terrainSegments==256?256:128,ground.triangles):new Mesh();
                JObject g,w;using(var writer=new JTokenWriter()){WriteMesh(writer,ground);g=(JObject)writer.Token;}using(var writer=new JTokenWriter()){WriteMesh(writer,water);w=(JObject)writer.Token;}
                result=new JObject{{"schema","roa.embeddedActualOriginalA7Ground.v1"},{"sourceStageSHA256",Hash(preview)},{"originalSourceSnapshot",snapshot},{"sourceGroundHash",option.Value<string>("originalSourceGroundHash")},{"currentNativeCodeHash",option.Value<string>("currentNativeCodeHash")},{"zoneId",profile.zoneId},{"locationId",profile.locationId},{"coordinateFrame","owner-native"},{"ground",g},{"actualWater",w},{"negativeFixtures",negative},{"actualNativeMeshGenerated",true},{"originalA7SourceUsed",true},{"actualAll197ProfilesMatchOriginalDecode",true},{"terrainAccepted",false},{"contactAccepted",false},{"worldAccepted",false}};
            }
            finally{if(ground!=null)Object.DestroyImmediate(ground);if(water!=null)Object.DestroyImmediate(water);}
            CheckBindings(parent);validate(option,preview);return result;
        }
        public static void Run(){try{Execute();EditorApplication.Exit(0);}catch(Exception error){Debug.LogException(error);EditorApplication.Exit(1);}}
    }
}
#endif
