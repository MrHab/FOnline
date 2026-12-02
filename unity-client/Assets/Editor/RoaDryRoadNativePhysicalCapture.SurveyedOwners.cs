#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Collections.Generic;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using UnityEditor;
using UnityEngine;
using static RealmOfAshes.World.RoaSolvedDryRoadRetaining;
using Object=UnityEngine.Object;
namespace RealmOfAshes.EditorTools
{
    // General actual constructor export. No private two-owner hydraulic recipe
    // or dry-road-retaining presence is required. No source/native PASS minted.
    public static partial class RoaDryRoadNativePhysicalCapture
    {
        private static uint SurveyBits(float v)=>BitConverter.ToUInt32(BitConverter.GetBytes(v),0);
        private static void SurveyMesh(JsonWriter w,Mesh m)
        {
            var v=m.vertices;var ix=m.triangles;w.WriteStartObject();w.WritePropertyName("meshSHA256");w.WriteValue(MeshHash(v,ix));
            w.WritePropertyName("vertexBits");w.WriteStartArray();foreach(var p in v){Require(Finite(p.x)&&Finite(p.y)&&Finite(p.z),"Nonfinite actual native ground");w.WriteValue(SurveyBits(p.x));w.WriteValue(SurveyBits(p.y));w.WriteValue(SurveyBits(p.z));}w.WriteEndArray();
            w.WritePropertyName("indices");w.WriteStartArray();foreach(int i in ix){Require(i>=0&&i<v.Length,"Invalid actual native index");w.WriteValue(i);}w.WriteEndArray();w.WriteEndObject();
        }
        private static string SurveyOutput(string file)
        {
            var full=Path.GetFullPath(file);var repo=Path.GetFullPath(Path.Combine(Application.dataPath,"../.."));Require(!full.StartsWith(repo+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)&&!File.Exists(full),"New external surveyed-ground output required");return full;
        }
        private static JObject SurveyRelief(string catalog)
        {
            using(var stream=File.OpenText(catalog))using(var r=new JsonTextReader(stream))
            {Require(r.Read()&&r.TokenType==JsonToken.StartObject,"Invalid actual full source catalog");while(r.Read()&&r.TokenType!=JsonToken.EndObject){Require(r.TokenType==JsonToken.PropertyName,"Invalid catalog source field");string key=(string)r.Value;Require(r.Read(),"Truncated source catalog");if(key=="relief")return JObject.Load(r);r.Skip();}}throw new InvalidOperationException("Full source relief absent");
        }
        // Stream only G.baseProfile's bound authoritative fields. Derived
        // refined/cache arrays remain in the actual constructor input, but do
        // not make every unchanged owner appear to have a new source.
        private static Dictionary<string,JObject> SurveySourceProfiles(string file,HashSet<string> fields)
        {
            var rows=new Dictionary<string,JObject>(StringComparer.Ordinal);bool found=false;
            using(var stream=File.OpenText(file))using(var r=new JsonTextReader(stream))
            {
                Require(r.Read()&&r.TokenType==JsonToken.StartObject,"Invalid source comparison catalog");
                while(r.Read()&&r.TokenType!=JsonToken.EndObject)
                {
                    Require(r.TokenType==JsonToken.PropertyName,"Malformed comparison catalog");string key=(string)r.Value;Require(r.Read(),"Truncated comparison catalog");
                    if(key!="profiles"){r.Skip();continue;}Require(!found&&r.TokenType==JsonToken.StartArray,"Duplicate/malformed profiles");found=true;
                    while(r.Read()&&r.TokenType!=JsonToken.EndArray)
                    {
                        Require(r.TokenType==JsonToken.StartObject,"Malformed source profile");var p=new JObject();
                        while(r.Read()&&r.TokenType!=JsonToken.EndObject){Require(r.TokenType==JsonToken.PropertyName,"Malformed source profile field");string name=(string)r.Value;Require(r.Read(),"Truncated source profile");if(fields.Contains(name)){Require(p[name]==null,"Duplicate source field");p[name]=JToken.ReadFrom(r);}else r.Skip();}
                        string id=p.Value<string>("zoneId");Require(id!=null&&!rows.ContainsKey(id),"Duplicate/unknown source owner");rows.Add(id,p);
                    }
                }
            }
            Require(found&&rows.Count==197,"Full197 source projections required");return rows;
        }
        private static JObject SurveyExactLegacyProfile(string file,string wanted)
        {
            using(var f=File.OpenText(file))using(var r=new JsonTextReader(f)){Require(r.Read()&&r.TokenType==JsonToken.StartObject,"Invalid full source catalog");while(r.Read()&&r.TokenType!=JsonToken.EndObject){string field=(string)r.Value;Require(r.Read(),"Truncated full source");if(field!="profiles"){r.Skip();continue;}Require(r.TokenType==JsonToken.StartArray,"Invalid profiles");while(r.Read()&&r.TokenType!=JsonToken.EndArray){Require(r.TokenType==JsonToken.StartObject,"Invalid source profile");JObject selected=null;while(r.Read()&&r.TokenType!=JsonToken.EndObject){Require(r.TokenType==JsonToken.PropertyName,"Invalid profile source field");string key=(string)r.Value;Require(r.Read(),"Truncated source profile");if(key=="zoneId"){if((string)r.Value==wanted)selected=new JObject{["zoneId"]=wanted};}else if(selected!=null)selected[key]=JToken.ReadFrom(r);else r.Skip();}if(selected!=null)return selected;}}}throw new InvalidOperationException("Dedicated GOLDEN source profile missing");
        }
        private static string[] SurveyChangedOwners(JObject request,JObject scope)
        {
            string source=File.ReadAllText(Bound(request,scope["sourceProjection"] as JObject));var declaration=System.Text.RegularExpressions.Regex.Match(source,@"const BASE_FIELDS=\[([\s\S]*?)\];");Require(declaration.Success,"G.baseProfile declaration changed");var fields=System.Text.RegularExpressions.Regex.Matches(declaration.Groups[1].Value,"'([^']+)'").Cast<System.Text.RegularExpressions.Match>().Select(m=>m.Groups[1].Value).ToArray();Require(fields.Length>20&&fields.Distinct().Count()==fields.Length&&fields.SequenceEqual(((JArray)scope["sourceProjection"]["fields"]).Values<string>()),"Authoritative G.baseProfile fields differ");
            Require(request["originalCatalog"]?.Value<string>("sha256")=="525aa10c91e7f37b61e500de8a6015d9253f517f1468ed38e27c93ca2dd2be83","Genuine original A7 source comparison required; later beforeCatalog is insufficient");
            var keys=new HashSet<string>(fields,StringComparer.Ordinal);string currentFile=Bound(request,request["catalog"] as JObject);var after=SurveySourceProfiles(currentFile,keys);var currentRelief=SurveyRelief(currentFile);
            string[] Changed(string key){string referenceFile=Bound(request,request[key] as JObject);var prior=SurveySourceProfiles(referenceFile,keys);Require(prior.Keys.OrderBy(x=>x,StringComparer.Ordinal).SequenceEqual(after.Keys.OrderBy(x=>x,StringComparer.Ordinal)),"Actual source owner inventory changed");bool reliefChanged=!RoaCanonicalSourceTransforms.SameCanonicalValue(currentRelief,SurveyRelief(referenceFile));return after.Where(p=>reliefChanged||!RoaCanonicalSourceTransforms.SameCanonicalValue(prior[p.Key],p.Value)).Select(p=>p.Key).OrderBy(x=>x,StringComparer.Ordinal).ToArray();}
            var before=Changed("beforeCatalog");var original=Changed("originalCatalog");
            void Check(string field,string[] expected){var actual=scope[field] as JArray;Require(actual!=null&&actual.Count==expected.Length&&actual.Values<string>().SequenceEqual(expected),"Actual bound source comparison set differs "+field);}
            Check("changedAgainstBeforeOwnerZoneIds",before);Check("changedAgainstOriginalA7OwnerZoneIds",original);
            return before.Concat(original).Distinct(StringComparer.Ordinal).OrderBy(x=>x,StringComparer.Ordinal).ToArray();
        }
        private static HashSet<string> SurveyScope(JObject request,RoaSectorSurface.Profile[] all)
        {
            var scope=request["scope"] as JObject;Require(scope?.Value<string>("schema")=="roa.actualNativeGroundOwnerStencilClosure.v1","Missing actual owner/stencil scope");var actualSurvey=all.Where(p=>p.soilGrading!=null).Select(p=>p.zoneId).OrderBy(x=>x,StringComparer.Ordinal);Require(actualSurvey.SequenceEqual(((JArray)scope["surveyedOwnerZoneIds"]).Values<string>().OrderBy(x=>x,StringComparer.Ordinal)),"Actual surveyed owner union differs");var required=new HashSet<string>(StringComparer.Ordinal);var present=all.ToDictionary(p=>p.zoneId,StringComparer.Ordinal);var engineering=JObject.Parse(File.ReadAllText(Bound(request,request["engineering"] as JObject)));
            foreach(JObject r in engineering["surfaceRefinements"] as JArray??new JArray())if(r.Value<bool?>("nativeWetContour")==true&&present.ContainsKey(r.Value<string>("zone")))required.Add(r.Value<string>("zone"));
            foreach(JObject crossing in engineering["crossings"] as JArray??new JArray())if(crossing["deckProfile"]?.Value<string>("schema")=="roa.solvedCrossingPolyline.v1"&&crossing["deckProfile"]["drySupport"]!=null){Require(crossing["deckProfile"]["drySupport"].Value<string>("schema")=="roa.solvedCrossingDrySupport.v1","Malformed actual dry support");foreach(string key in new[]{"a","b"}){string id=crossing.Value<string>(key);Require(id!=null&&System.Text.RegularExpressions.Regex.IsMatch(id,@"^z_\d{2}_\d{2}$"),"Invalid actual support owner");if(present.TryGetValue(id,out var owner)){Require(!owner.legacyDam,"Preserved legacy geometry in structural scope");required.Add(id);}}}
            foreach(var p in all)if(p.dryRoadCutRetaining!=null){Require(p.dryRoadCutRetaining.schema=="roa.dryRoadCutRetaining.v1"&&p.dryRoadCutRetaining.sourceRouteIds?.Length>0&&!p.legacyDam,"Malformed actual dry road scope");foreach(string id in p.dryRoadCutRetaining.sourceRouteIds)Require((p.roads??Array.Empty<RoaSectorSurface.Route>()).Count(r=>r.id==id&&(r.type=="road"||r.type=="track"))==1,"Missing actual structural road");required.Add(p.zoneId);}
            Require(required.SetEquals(((JArray)scope["requiredLatticeZoneIds"]).Values<string>()),"Exact requiredLatticeZones differs from current engineering/source");var changed=((JArray)scope["changedSourceOwnerZoneIds"]).Values<string>().ToArray();Require(changed.Distinct().Count()==changed.Length&&changed.All(present.ContainsKey)&&changed.OrderBy(x=>x,StringComparer.Ordinal).SequenceEqual(SurveyChangedOwners(request,scope)),"Actual bound G.baseProfile changed-owner union differs");var roots=new HashSet<string>(actualSurvey.Concat(required).Concat(changed),StringComparer.Ordinal);
            var legacy=roots.Where(id=>present[id].legacyDam).OrderBy(id=>id,StringComparer.Ordinal).ToArray();Require(legacy.SequenceEqual(((JArray)scope["separateLegacyOwnerZoneIds"]).Values<string>()),"Exact separate legacy source scope differs");
            Require(scope["legacyCoverage"] is JArray legacyCases&&legacyCases.Count==legacy.Length,"Separate legacy coverage cardinality differs");if(legacy.Length>0){Require(legacy.Length==1&&legacy[0]=="z_10_10"&&present[legacy[0]].locationId=="z_10_10"&&!actualSurvey.Contains(legacy[0])&&!required.Contains(legacy[0]),"Unknown legacy producer cannot be dropped from ordinary native scope");var p=present[legacy[0]];Require((p.bridges??Array.Empty<RoaSectorSurface.Route>()).Count(b=>b.id=="outpost17_authored_rail_bridge"&&b.style=="legacyDam"&&!b.blocked)==1,"Dedicated GOLDEN bridge differs");var golden=JObject.Parse(File.ReadAllText(Bound(request,request["legacyRuntimeRequest"] as JObject)));Require(golden.Value<string>("schema")=="roa.goldenRuntimeRoadVehicleRequest.v1","Existing dedicated GOLDEN runtime request required");string catalogFile=Bound(request,request["catalog"] as JObject);string sourceHash=null;using(var f=File.OpenText(catalogFile))using(var reader=new JsonTextReader(f)){Require(reader.Read(),"Actual catalog absent");while(reader.Read()&&reader.TokenType!=JsonToken.EndObject){Require(reader.TokenType==JsonToken.PropertyName,"Malformed current source");string key=(string)reader.Value;Require(reader.Read(),"Truncated current source");if(key=="sourceHash")sourceHash=(string)reader.Value;else reader.Skip();}}Require(!string.IsNullOrEmpty(sourceHash)&&golden.Value<string>("sourceHash")==sourceHash,"Dedicated GOLDEN published source epoch differs");var raw=SurveyExactLegacyProfile(catalogFile,legacy[0]);Require(RoaCanonicalSourceTransforms.SameCanonicalValue(raw,golden["profile"]),"Dedicated GOLDEN exact full profile differs");
                foreach(string relative in new[]{"data/zones/authored/z_10_10.json","data/kromka/dam-road-river-profile.json","data/kromka/dam-road-rail.json","tools/build-dam-road-river-profile.js","unity-client/Assets/Editor/RoaSavedRoadVehicleProbe.cs","unity-client/Assets/Editor/RoaSavedRoadVehicleProbe.GoldenDam.cs","unity-client/Assets/Scripts/World/RoaLocalTerrain.cs","unity-client/Assets/Scripts/World/RoaZoneReliefProjection.cs","unity-client/Assets/Scripts/World/RoaDamRoadWaterProjection.cs","unity-client/Assets/Scripts/World/RoaDamRoadRailProjection.cs"}){string file=Path.GetFullPath(Path.Combine(Application.dataPath,"../..",relative));var binding=(golden["bindings"] as JArray)?.OfType<JObject>().SingleOrDefault(r=>Path.GetFullPath(r.Value<string>("file"))==file);Require(binding!=null,"Dedicated GOLDEN actual source binding missing "+relative);Bound(request,new JObject{["file"]=file,["sha256"]=binding.Value<string>("SHA256")});}var coverage=((JArray)scope["legacyCoverage"]).OfType<JObject>().Single();Require(coverage.Value<string>("kind")=="dedicated-golden-runtime"&&coverage.Value<string>("zoneId")==legacy[0]&&coverage.Value<bool>("totalOriginalA7Earth8Required")&&!coverage.Value<bool>("totalOriginalA7Earth8Accepted")&&!coverage.Value<bool>("runtimeNativeAccepted")&&!coverage.Value<bool>("runtimeToOrdinarySeamAccepted"),"Separate GOLDEN coverage cannot imply Earth8/runtime acceptance");roots.Remove(legacy[0]);}
            var union=new HashSet<string>(roots,StringComparer.Ordinal);var links=new HashSet<string>(StringComparer.Ordinal);
            foreach(JObject link in (JArray)scope["actualBoundaryStencilHalo"]){string from=link.Value<string>("sourceOwnerZoneId"),to=link.Value<string>("zoneId");Require(roots.Contains(from)&&from!=to&&present.ContainsKey(to)&&links.Add(from+"/"+to),"Unknown/duplicate actual boundary-stencil halo");var p=present[from];var q=present[to];var sample=(JObject)link["sourceBoundarySample"];int n=sample.Value<int>("segments"),ix=sample["sourceCell"].Value<int>("ix"),iz=sample["sourceCell"].Value<int>("iz");Require((sample.Value<string>("phase")=="before"||sample.Value<string>("phase")=="after")&&(n==128||n==256)&&ix>=0&&ix<n&&iz>=0&&iz<n&&(ix==0||ix==n-1||iz==0||iz==n-1),"Halo is not from an actual old/new boundary-incident production cell");float x=sample.Value<float>("x"),z=sample.Value<float>("z");Require(Finite(x)&&Finite(z)&&Mathf.Abs(x)<=p.width/2+.001f&&Mathf.Abs(z)<=p.depth/2+.001f,"Invalid actual refined/stitch boundary-incident XY");var queried=(JObject)link["queriedNativeSourcePoint"];float tx=queried.Value<float>("x"),tz=queried.Value<float>("z");Require(Finite(tx)&&Finite(tz)&&Mathf.Abs(tx)<=q.width/2+.001f&&Mathf.Abs(tz)<=q.depth/2+.001f,"Invalid actual foreign source term");Require(link.Value<double>("weight")>0,"Zero-influence halo cannot replace source coverage");if(!legacy.Contains(to))union.Add(to);}
            Require(union.Count>0,"Empty current native owner closure");return union;
        }
        // Does not exit: a bound grouped harness may call another actual probe.
        public static void CaptureSurveyedOwnerGrounds()
        {
            string requestFile=Environment.GetEnvironmentVariable("ROA_SURVEYED_NATIVE_GROUND_REQUEST"),output=Environment.GetEnvironmentVariable("ROA_SURVEYED_NATIVE_GROUND_OUT"),preview=Environment.GetEnvironmentVariable("ROA_SURFACE_PREVIEW_INPUT");
            Require(!string.IsNullOrWhiteSpace(requestFile)&&!string.IsNullOrWhiteSpace(output),"Explicit surveyed native request/output required");var request=JObject.Parse(File.ReadAllText(requestFile));Require(request.Value<string>("schema")=="roa.surveyedOwnerNativeGroundRequest.v1","Unknown surveyed native request");CheckBindings(request);
            var catalog=Bound(request,request["catalog"] as JObject);Require(Path.GetFullPath(preview)==catalog,"Native preview is not the bound current catalog");var requestSHA=FileHash(requestFile);var catalogSHA=FileHash(catalog);var all=RoaSectorSurface.AllProfiles.ToArray();Require(all.Length==197,"Full197 current native context required");
            var required=SurveyScope(request,all);var owners=(request["owners"] as JArray)?.OfType<JObject>().ToArray();Require(owners!=null&&owners.Select(o=>o.Value<string>("zoneId")).Distinct().Count()==owners.Length&&required.SetEquals(owners.Select(o=>o.Value<string>("zoneId"))),"Exact surveyed/required/actual-stencil owner union differs");
            var relief=Resources.Load<RoaGlobalMapRelief>(RoaGlobalMapRelief.ResourceKey);Require(relief!=null&&relief.Ready,"Actual native relief absent");RoaSolvedDryRoadRetainingNativeStage.AssertActualRelief(SurveyRelief(catalog),relief);
            var outputs=new HashSet<string>(StringComparer.OrdinalIgnoreCase){SurveyOutput(output)};foreach(var o in owners)Require(outputs.Add(SurveyOutput(o.Value<string>("output"))),"Duplicate native ground output");var completed=new JArray();
            foreach(var owner in owners)
            {
                string id=owner.Value<string>("zoneId");var p=all.Single(q=>q.zoneId==id);Require(!p.legacyDam&&p.locationId==owner.Value<string>("locationId"),"Unknown/preserved legacy owner");if(p.soilGrading!=null){RoaSurveyedSoilGrading.Validate(p,p.soilGrading);Require(p.soilGrading.geometrySHA256==owner.Value<string>("surveyGeometrySHA256"),"Authored source field binding differs");}else Require(owner["surveyGeometrySHA256"]?.Type==JTokenType.Null,"Non-survey halo falsely declares a survey source");if(p.hasGroundLattice){Require(owner.Value<string>("nativeSourceMode")=="actual-bound-cache"&&p.groundLattice!=null&&p.groundLattice.geometryHash==owner.Value<string>("sourceGroundHash")&&p.groundLattice.profileGeometryHash==owner.Value<string>("sourceProfileHash")&&p.groundLattice.codeHash==owner.Value<string>("sourceCodeHash"),"Actual native cache source differs");}else{Require(p.soilGrading==null&&((owner.Value<string>("nativeSourceMode")=="actual-uncached-stencil-halo"&&((JArray)request["scope"]["actualBoundaryStencilHalo"]).OfType<JObject>().Any(r=>r.Value<string>("zoneId")==id))||(owner.Value<string>("nativeSourceMode")=="actual-uncached-source-change"&&((JArray)request["scope"]["changedSourceOwnerZoneIds"]).Values<string>().Contains(id)))&&!((JArray)request["scope"]["requiredLatticeZoneIds"]).Values<string>().Contains(id),"Uncached owner lacks explicit actual stencil halo proof");Require(new[]{"sourceGroundHash","sourceProfileHash","sourceCodeHash"}.All(k=>owner[k]?.Type==JTokenType.Null),"Uncached halo falsely declares native cache proof");}Mesh ground=null,water=null;
                try
                {
                    ground=RoaSolvedDryRoadRetainingNativeStage.BuildActualGround(p,relief);var vertices=ground.vertices;var indices=ground.triangles;Require(vertices.Length>0&&indices.Length>0,"Actual native geometry absent");water=p.waterIndices?.Length>0?RoaSectorWaterMesh.Build(p,vertices,p.terrainSegments==256?256:128,indices):new Mesh();string file=SurveyOutput(owner.Value<string>("output"));Directory.CreateDirectory(Path.GetDirectoryName(file));
                    using(var f=new FileStream(file,FileMode.CreateNew,FileAccess.Write))using(var writer=new StreamWriter(f,new UTF8Encoding(false)))using(var w=new JsonTextWriter(writer))
                    {w.WriteStartObject();foreach(var row in new[]{new[]{"schema","roa.actualSurveyedOwnerNativeGround.v1"},new[]{"zoneId",id},new[]{"locationId",p.locationId},new[]{"requestSHA256",requestSHA},new[]{"catalogSHA256",catalogSHA},new[]{"surveyGeometrySHA256",p.soilGrading?.geometrySHA256},new[]{"sourceGroundHash",p.groundLattice?.geometryHash},new[]{"sourceProfileHash",p.groundLattice?.profileGeometryHash},new[]{"sourceCodeHash",p.groundLattice?.codeHash},new[]{"constructorPhase","actual-ground-and-water-before-runtime-lair-render-cuts"}}){w.WritePropertyName(row[0]);w.WriteValue(row[1]);}w.WritePropertyName("ground");SurveyMesh(w,ground);w.WritePropertyName("water");SurveyMesh(w,water);foreach(string flag in new[]{"nativeContactAccepted","trafficAccepted","staticSATPassed","runtimeLairAccepted","worldAccepted"}){w.WritePropertyName(flag);w.WriteValue(false);}w.WriteEndObject();}
                    completed.Add(new JObject{["zoneId"]=id,["file"]=file,["sha256"]=FileHash(file),["meshSHA256"]=MeshHash(vertices,indices),["vertices"]=vertices.Length,["triangles"]=indices.Length/3,["waterTriangles"]=water.triangles.Length/3});
                }
                finally{if(ground!=null)Object.DestroyImmediate(ground);if(water!=null)Object.DestroyImmediate(water);}
            }
            CheckBindings(request);Require(FileHash(requestFile)==requestSHA&&FileHash(catalog)==catalogSHA,"Native surveyed input changed");WriteNew(output,new JObject{["schema"]="roa.actualSurveyedOwnerNativeGroundCapture.v1",["status"]="CAPTURED",["unityVersion"]=Application.unityVersion,["requestSHA256"]=requestSHA,["catalogSHA256"]=catalogSHA,["owners"]=completed,["sceneSaved"]=false,["nativeContactAccepted"]=false,["trafficAccepted"]=false,["staticSATPassed"]=false,["worldAccepted"]=false});
        }
        public static void RunSurveyedOwnerGrounds(){try{CaptureSurveyedOwnerGrounds();if(Application.isBatchMode)EditorApplication.Exit(0);}catch(Exception e){Debug.LogException(e);if(Application.isBatchMode)EditorApplication.Exit(1);else throw;}}
    }
}
#endif
