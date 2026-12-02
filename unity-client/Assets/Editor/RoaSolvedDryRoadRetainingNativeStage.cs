#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using RealmOfAshes.Editor;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using static RealmOfAshes.World.RoaSolvedDryRoadRetaining;
using Object=UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    // Separate Unity invocations bind the real full-catalogue BEFORE and AFTER
    // profile contexts. No source profile is edited or silently re-evaluated.
    public static class RoaSolvedDryRoadRetainingNativeStage
    {
        private const string RequestSchema="roa.dryRoadRetainingNativeStageRequest.v1";
        private static string FileHash(string path){using(var stream=File.OpenRead(path))using(var sha=System.Security.Cryptography.SHA256.Create())return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-","").ToLowerInvariant();}
        private static void Bindings(JObject request)
        {
            Require(request["bindings"] is JArray rows&&rows.Count>0,"native input/dependency bindings missing");var paths=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach(JObject row in (JArray)request["bindings"]){string file=Path.GetFullPath(row.Value<string>("file"));Require(paths.Add(file)&&FileHash(file)==row.Value<string>("sha256"),"changed/duplicate native input "+file);}
        }
        private static string BoundFile(JObject request,JObject binding)
        {
            Require(binding!=null,"missing required native file binding");string path=Path.GetFullPath(binding.Value<string>("file")),hash=binding.Value<string>("sha256");
            Require(((JArray)request["bindings"]).OfType<JObject>().Count(r=>Path.GetFullPath(r.Value<string>("file"))==path&&r.Value<string>("sha256")==hash)==1&&FileHash(path)==hash,"native file not in immutable dependency manifest");return path;
        }
        private static void MatchField(JObject field,RoaGlobalMapRelief relief)
        {
            Require(relief!=null&&relief.Ready&&field!=null,"missing native relief");Require(field.Value<int>("samplesX")==relief.SamplesX&&field.Value<int>("samplesY")==relief.SamplesY&&(float)field.Value<double>("width")==relief.WidthPoints&&(float)field.Value<double>("depth")==relief.HeightPoints,"native relief frame mismatch");
            var h=field["heights"] as JArray;Require(h?.Count==relief.Heights.Length,"native relief size mismatch");for(int i=0;i<h.Count;i++)Require(BitConverter.SingleToInt32Bits((float)h[i].Value<double>())==BitConverter.SingleToInt32Bits(relief.Heights[i]),"native relief sample differs");
        }
        public static void AssertActualRelief(JObject field,RoaGlobalMapRelief relief){MatchField(field,relief);}
        public static Mesh BuildActualGround(RoaSectorSurface.Profile p,RoaGlobalMapRelief relief)
        {
            int n=p.terrainSegments==256?256:128,side=n+1,next=0;var v=new Vector3[side*side];var uv=new Vector2[v.Length];var ids=new int[n*n*6];
            for(int z=0;z<=n;z++)for(int x=0;x<=n;x++){int i=z*side+x;v[i]=RoaSectorSurface.GridVertex(p,relief,x,z,n);uv[i]=new Vector2(v[i].x/p.width+.5f,z/(float)n);if(x==n||z==n)continue;int a=i,b=a+1,c=a+side,d=c+1;ids[next++]=a;ids[next++]=c;ids[next++]=b;ids[next++]=b;ids[next++]=c;ids[next++]=d;}
            var regular=new Mesh{name="DryRoadActualSoil_"+p.zoneId,indexFormat=IndexFormat.UInt32,vertices=v,triangles=ids,uv=uv};regular.RecalculateBounds();
            if(p.surfacePatches==null||p.surfacePatches.Length==0)return regular;try{return RoaSurfaceCellPatches.Apply(p,regular,null,p.surfacePatches,(x,z)=>new Vector2(x/p.width+.5f,z/p.depth+.5f));}finally{Object.DestroyImmediate(regular);}
        }
        private static JObject Export(Mesh mesh)
        {
            var bits=new JArray();foreach(var p in mesh.vertices)foreach(float f in new[]{p.x,p.y,p.z}){Require(Finite(f),"nonfinite exported native vertex");bits.Add((long)unchecked((uint)BitConverter.SingleToInt32Bits(f)));}
            return new JObject{["vertexBits"]=bits,["indices"]=JArray.FromObject(mesh.triangles),["meshSHA256"]=MeshHash(mesh.vertices,mesh.triangles)};
        }
        private static Mesh Import(JObject row)
        {
            var bits=row["vertexBits"] as JArray;var rows=row["indices"] as JArray;Require(bits?.Count>0&&bits.Count%3==0&&rows?.Count>0&&rows.Count%3==0,"incomplete immutable BEFORE indexed mesh");var v=new Vector3[bits.Count/3];
            float Read(int at){long value=bits[at].Value<long>();Require(value>=0&&value<=uint.MaxValue,"invalid native Float32 bits");float f=BitConverter.Int32BitsToSingle(unchecked((int)value));Require(Finite(f),"nonfinite BEFORE vertex");return f;}
            for(int i=0;i<v.Length;i++)v[i]=new Vector3(Read(i*3),Read(i*3+1),Read(i*3+2));int[] ids=rows.Values<int>().ToArray();Require(ids.All(i=>i>=0&&i<v.Length),"invalid BEFORE triangle index");Require(MeshHash(v,ids)==row.Value<string>("meshSHA256"),"immutable BEFORE geometry changed");return new Mesh{name="DryRoadImmutableBefore",indexFormat=IndexFormat.UInt32,vertices=v,triangles=ids};
        }
        private static void WriteNewExternal(string path,JObject result)
        {
            path=Path.GetFullPath(path);string repo=Path.GetFullPath(Path.Combine(Application.dataPath,"../.."));Require(!path.StartsWith(repo+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)&&!File.Exists(path),"native output must be new and external");Directory.CreateDirectory(Path.GetDirectoryName(path));using(var stream=new FileStream(path,FileMode.CreateNew,FileAccess.Write))using(var writer=new StreamWriter(stream,new UTF8Encoding(false))){using(var json=new JsonTextWriter(writer){Formatting=Formatting.None,CloseOutput=false}){result.WriteTo(json);json.Flush();}writer.Write("\n");}
        }
        private static NativeCollisionPart ResolveNativeCollisionPart(JObject row,JObject part,int partCount)
        {
            Require(part.Value<string>("schema")=="roa.actualNativeCollisionMeshReference.v1"&&part.Value<string>("objectId")==row.Value<string>("id")&&part.Value<string>("model")==row.Value<string>("model")&&part.Value<string>("sourceRefHash")==RoaDryRoadNativePhysicalCapture.NativeCollisionReferenceHash(part),"actual native collision reference identity differs");
            string asset=part.Value<string>("asset"),guid=part.Value<string>("guid");long localId=part.Value<long>("localFileId");var proof=part["assetProof"] as JObject;
            Require(proof!=null&&asset==proof.Value<string>("asset")&&BytesHash(Encoding.UTF8.GetBytes(proof.ToString(Formatting.None)))==part.Value<string>("assetProofSHA256")&&JToken.DeepEquals(RoaDryRoadNativePhysicalCapture.AssetProof(asset),proof),"actual native collision asset/dependencies changed");
            // FBX files contain multiple Mesh subassets: the main asset is not a Mesh identity.
            var matches=AssetDatabase.LoadAllAssetsAtPath(asset).OfType<Mesh>().Where(candidate=>AssetDatabase.TryGetGUIDAndLocalFileIdentifier(candidate,out string g,out long id)&&g==guid&&id==localId).ToArray();
            Require(matches.Length==1&&matches[0].name==part.Value<string>("meshName")&&AssetDatabase.GUIDToAssetPath(guid)==asset,"actual native collision subasset GUID/local-file-ID differs");var mesh=matches[0];
            var raw=RoaDryRoadNativePhysicalCapture.Positions(mesh);var indices=RoaDryRoadNativePhysicalCapture.NativeCollisionIndices(mesh);var values=(JArray)part["localToWorld"];var matrix=new Matrix4x4();for(int cell=0;cell<16;cell++)matrix[cell]=values[cell].Value<float>();
            Require(matrix[3]==0&&matrix[7]==0&&matrix[11]==0&&matrix[15]==1,"native collision frame is not an affine transform");var world=raw.Select(matrix.MultiplyPoint3x4).ToArray();
            Require(world.Length==part.Value<int>("vertexCount")&&indices.Length==part.Value<int>("indexCount")&&world.All(v=>Finite(v.x)&&Finite(v.y)&&Finite(v.z))&&MeshHash(world,indices)==part.Value<string>("worldIndexedMeshHash"),"actual native collision world indexed mesh changed");
            bool surfaceOnly=part.Value<bool>("surfaceOnly");if(surfaceOnly)Require(partCount==1&&row.Value<int>("nativeVertices")==4&&row.Value<string>("model")=="roadTile"&&part.Value<bool>("isRootMeshFilter")&&asset.StartsWith("Assets/Art/Kromka/CityAppearances/",StringComparison.Ordinal)&&asset.EndsWith("_Paving.asset",StringComparison.Ordinal)&&RoaDryRoadNativePhysicalCapture.NativeCollisionFinishQuad(raw,indices)&&world.All(v=>v.y==world[0].y),"only the actual complete municipal finish quad may be surface-only");
            Require(JToken.DeepEquals(RoaDryRoadNativePhysicalCapture.AssetProof(asset),proof),"native collision source changed while resolving geometry");
            return new NativeCollisionPart{vertices=world,indices=indices,meshHash=part.Value<string>("worldIndexedMeshHash"),sourceRefHash=part.Value<string>("sourceRefHash"),surfaceOnly=surfaceOnly};
        }
        private static void ResolveNativeCollisionParts(JObject document,ConvexVolume[] volumes)
        {
            // Never trust pre-populated runtime geometry in a convex-volume JSON row.
            foreach(var volume in volumes)volume.actualNativeParts=null;
            Require(document["inventory"] is JArray,"actual native collision inventory absent");var seen=new HashSet<string>(StringComparer.Ordinal);
            foreach(JObject row in (JArray)document["inventory"])
            {
                string id=row.Value<string>("id");Require(!string.IsNullOrEmpty(id)&&seen.Add(id),"duplicate native collision inventory root");if(row["actualNativeMeshRefs"]==null)continue;
                var references=row["actualNativeMeshRefs"] as JArray;Require(row.Value<bool>("actualNativeMeshRefsComplete")&&references?.Count>0&&row.Value<bool>("completeNativeGeometryProtected"),"incomplete actual native collision references");
                var targets=volumes.Where(v=>v.id==id+"/complete-native-geometry").ToArray();Require(targets.Length==1,"native collision references have no exact complete-geometry protected volume");var parts=references.OfType<JObject>().Select(part=>ResolveNativeCollisionPart(row,part,references.Count)).ToArray();Require(parts.Length==references.Count&&parts.Sum(part=>part.vertices.Length)==row.Value<int>("nativeVertices"),"native collision enabled-part inventory differs");
                string geometryHash=MeshHash(parts.SelectMany(part=>part.vertices).ToArray(),Array.Empty<int>());Require(geometryHash==row.Value<string>("nativeContactScopeInputGeometryHash"),"native collision world geometry differs from actual protected inventory");targets[0].actualNativeParts=parts;
            }
        }
        private sealed class AuditPointWriter:JsonConverter
        {
            public override bool CanConvert(Type type)=>type==typeof(RoaSectorSurface.Point);
            public override void WriteJson(JsonWriter writer,object value,JsonSerializer serializer){var p=(RoaSectorSurface.Point)value;writer.WriteStartObject();writer.WritePropertyName("x");writer.WriteValue(p.x);writer.WritePropertyName("z");writer.WriteValue(p.z);writer.WritePropertyName("h");writer.WriteValue(p.h);writer.WritePropertyName("g");writer.WriteValue(p.g);writer.WriteEndObject();}
            public override object ReadJson(JsonReader reader,Type type,object value,JsonSerializer serializer)=>throw new NotSupportedException("editor audit writer only");
        }
        private static JObject WriteAuditExternal(string output,string owner,MeshData data)
        {
            string path=Path.GetFullPath(Path.Combine(Path.GetDirectoryName(output),"native-retaining-audit-"+owner+".json")),repo=Path.GetFullPath(Path.Combine(Application.dataPath,"../.."));Require(!path.StartsWith(repo+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)&&!File.Exists(path),"audit must be new and outside all player Resources");
            Directory.CreateDirectory(Path.GetDirectoryName(path));using(var stream=new FileStream(path,FileMode.CreateNew,FileAccess.Write))using(var writer=new StreamWriter(stream,new UTF8Encoding(false)))using(var json=new JsonTextWriter(writer)){var serializer=JsonSerializer.CreateDefault();serializer.Converters.Add(new AuditPointWriter());serializer.Serialize(json,data);}
            string auditHash;using(var stream=File.OpenRead(path))using(var sha=System.Security.Cryptography.SHA256.Create())auditHash=BitConverter.ToString(sha.ComputeHash(stream)).Replace("-","").ToLowerInvariant();return new JObject{["file"]=path,["sha256"]=auditHash,["geometryHash"]=data.geometryHash,["pieceCount"]=data.pieces.Length,["editorAuditOnly"]=true};
        }
        private static ConvexVolume[] PhysicalInput(JObject request,JObject owner,string key,string schema,RoaSectorSurface.Profile p,string afterHash)
        {
            string file=BoundFile(request,owner[key] as JObject);var document=JObject.Parse(File.ReadAllText(file));Require(document.Value<string>("schema")==schema&&document.Value<string>("zoneId")==p.zoneId&&document.Value<string>("coordinateFrame")=="owner-native"&&document.Value<bool>("actualNativeGeometry")&&document.Value<string>("afterMeshSHA256")==afterHash&&document.Value<string>("sourceGroundHash")==p.groundLattice.geometryHash&&document.Value<string>("sourceProfileHash")==p.groundLattice.profileGeometryHash,"physical native input has wrong phase/frame/source");
            if(key=="traffic")
            {
                Require(document["vehicleFamilyIds"] is JArray families&&families.Count==4&&families.Values<string>().Distinct().Count()==4,"four native vehicle families required");
                string vehicleFile=BoundFile(request,request["vehicleCatalog"] as JObject);var fleet=JObject.Parse(File.ReadAllText(vehicleFile));
                Require(((JArray)fleet["vehicles"]).OfType<JObject>().Select(v=>v.Value<string>("itemId")).OrderBy(x=>x,StringComparer.Ordinal).SequenceEqual(document["vehicleFamilyIds"].Values<string>().OrderBy(x=>x,StringComparer.Ordinal))&&document.Value<string>("vehicleCatalogSHA256")==FileHash(vehicleFile),"traffic is not the actual bound four-family fleet");
                Require(document["sourceRouteIds"] is JArray routes&&routes.Values<string>().OrderBy(x=>x,StringComparer.Ordinal).SequenceEqual(p.dryRoadCutRetaining.sourceRouteIds),"traffic source roads differ");
            }
            Require(document["volumes"] is JArray,"missing actual native convex volume array");var volumes=document["volumes"].ToObject<ConvexVolume[]>();foreach(var volume in volumes)volume.actualNativeParts=null;if(key=="bearings")ResolveNativeCollisionParts(document,volumes);return volumes;
        }
        private static JObject ReadDeriveProfileMetadata(JsonTextReader reader)
        {
            var profile=new JObject();
            while(reader.Read())
            {
                if(reader.TokenType==JsonToken.EndObject)return profile;
                if(reader.TokenType==JsonToken.Comment)continue;
                Require(reader.TokenType==JsonToken.PropertyName,"invalid streamed native profile metadata");string name=(string)reader.Value;Require(reader.Read(),"truncated streamed native profile metadata");
                if(name=="zoneId"||name=="dryRoadCutRetaining")profile[name]=JToken.ReadFrom(reader);else reader.Skip();
            }
            throw new InvalidOperationException("Truncated streamed native profile");
        }
        private static JObject ReadDeriveCatalogMetadata(string file)
        {
            using(var stream=File.OpenText(file))using(var reader=new JsonTextReader(stream))
            {
                Require(reader.Read()&&reader.TokenType==JsonToken.StartObject,"invalid streamed native catalogue");var result=new JObject();
                while(reader.Read())
                {
                    if(reader.TokenType==JsonToken.EndObject){while(reader.Read())Require(reader.TokenType==JsonToken.Comment,"additional streamed catalogue content");return result;}
                    if(reader.TokenType==JsonToken.Comment)continue;
                    Require(reader.TokenType==JsonToken.PropertyName,"invalid streamed native catalogue property");string name=(string)reader.Value;Require(reader.Read(),"truncated streamed native catalogue property");
                    if(name=="relief")result[name]=JToken.ReadFrom(reader);
                    else if(name=="profiles"&&reader.TokenType==JsonToken.StartArray)
                    {
                        var profiles=new JArray();bool ended=false;
                        while(reader.Read()){if(reader.TokenType==JsonToken.EndArray){ended=true;break;}if(reader.TokenType==JsonToken.Comment)continue;profiles.Add(reader.TokenType==JsonToken.StartObject?ReadDeriveProfileMetadata(reader):JToken.ReadFrom(reader));}
                        Require(ended,"truncated streamed native profile array");result[name]=profiles;
                    }
                    else if(name=="profiles")result[name]=JToken.ReadFrom(reader);
                    else reader.Skip();
                }
                throw new InvalidOperationException("Truncated streamed native catalogue");
            }
        }
        private static void LogDeriveMemory(string phase)
        {
            using(var process=System.Diagnostics.Process.GetCurrentProcess())Debug.Log("[DRY ROAD NATIVE MEMORY] "+phase+" managedBytes="+GC.GetTotalMemory(false)+" privateBytes="+process.PrivateMemorySize64);
        }
        private static void CollectDeriveGarbage(){GC.Collect();GC.WaitForPendingFinalizers();GC.Collect();}
        private static JObject DeriveOwner(JObject request,JObject owner,RoaSectorSurface.Profile p,Mesh after,Mesh water,JObject prior,string beforeHash,string afterHash,string output)
        {
            string id=owner.Value<string>("zoneId");
            Require(prior.Value<string>("locationId")==p.locationId,"BEFORE native owner frame changed");
            Mesh before=Import(prior["ground"] as JObject);
            prior.Remove("ground");CollectDeriveGarbage();
                    try
                    {
                        string afterMeshHash=MeshHash(after.vertices,after.triangles);var physicalProfile=PhysicalAuthorityProfile(request,owner,p,afterMeshHash);var traffic=PhysicalInput(request,owner,"traffic","roa.nativeConvexTrafficVolumes.v1",physicalProfile,afterMeshHash);var bearings=PhysicalInput(request,owner,"bearings","roa.nativeProtectedBearingVolumes.v1",physicalProfile,afterMeshHash);physicalProfile=null;
                CollectDeriveGarbage();
                        var binding=new NativeBinding{ownerZoneId=id,sourceGroundHash=p.groundLattice.geometryHash,sourceProfileHash=p.groundLattice.profileGeometryHash,beforeMeshHash=MeshHash(before.vertices,before.triangles),afterMeshHash=afterMeshHash,actualWaterMeshHash=MeshHash(water.vertices,water.triangles),beforeCaptureSHA256=beforeHash,afterCaptureSHA256=afterHash,trafficCaptureSHA256=owner["traffic"].Value<string>("sha256"),bearingsCaptureSHA256=owner["bearings"].Value<string>("sha256")};
                        var phaseTimer=System.Diagnostics.Stopwatch.StartNew();Debug.Log("[DRY ROAD NATIVE PHASE] "+id+" producer-build-start");
                        var produced=RoaSolvedDryRoadRetainingProducer.ProducedGeometryReceipt.Build(p,p.dryRoadCutRetaining,before,after,water,traffic,bearings,binding,afterHash);var data=produced.Data;Bindings(request);
                        Debug.Log("[DRY ROAD NATIVE PHASE] "+id+" producer-build-accepted seconds="+phaseTimer.Elapsed.TotalSeconds);
                        var audit=WriteAuditExternal(output,id,data);Debug.Log("[DRY ROAD NATIVE PHASE] "+id+" audit-serialized seconds="+phaseTimer.Elapsed.TotalSeconds);
                        // AFTER capture has no derived bytes: its hash cannot cycle through acceptance.
                        var resources=produced.Publish(p,p.dryRoadCutRetaining,data,before,after,water,traffic,bearings,binding,afterHash,audit.Value<string>("file"),audit.Value<string>("sha256"));
                        Debug.Log("[DRY ROAD NATIVE PHASE] "+id+" serialized-runtime-and-publication-accepted seconds="+phaseTimer.Elapsed.TotalSeconds);
                        var header=RoaSolvedDryRoadRetainingProducer.CompactDeliveryHeader(data,resources.renderMeshHash);var compact=JObject.Parse(JsonUtility.ToJson(header));compact.Remove("pieces");compact.Remove("surfaceDressing");compact.Remove("toeBeams");
                return new JObject{["zoneId"]=id,["sourceGroundHash"]=p.groundLattice.geometryHash,["sourceProfileHash"]=p.groundLattice.profileGeometryHash,["mesh"]=compact,["resources"]=JObject.Parse(JsonUtility.ToJson(resources)),["editorAudit"]=audit};
                    }
                    finally{Object.DestroyImmediate(before);}
        }
        public static void Run()
        {
            try{Execute();if(Application.isBatchMode)EditorApplication.Exit(0);}catch(Exception e){Debug.LogException(e);if(Application.isBatchMode)EditorApplication.Exit(1);else throw;}
        }
        // Finite continuation of the two actually published V11 owners; never a generator cache.
        private sealed class RetainedInputFields : Newtonsoft.Json.Serialization.DefaultContractResolver
        {
            protected override IList<Newtonsoft.Json.Serialization.JsonProperty> CreateProperties(Type type,Newtonsoft.Json.MemberSerialization mode)
            {
                return base.CreateProperties(type,Newtonsoft.Json.MemberSerialization.Fields).Where(property=>
                {
                    var field=type.GetField(property.UnderlyingName,System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.Public);
                    return field!=null&&!field.IsNotSerialized&&!(type==typeof(RoaSectorSurface.Profile)&&field.Name=="solvedDryRoadRetainingMeshes")&&!(type==typeof(RoaSectorSurface.GroundLattice)&&field.Name=="codeHash");
                }).ToList();
            }
        }
        private static string RetainedInputHash(RoaSectorSurface.Profile p)
        {
            using(var digest=System.Security.Cryptography.SHA256.Create())
            {
                using(var hashing=new System.Security.Cryptography.CryptoStream(Stream.Null,digest,System.Security.Cryptography.CryptoStreamMode.Write))
                using(var text=new StreamWriter(hashing,new UTF8Encoding(false),65536))using(var json=new JsonTextWriter(text))
                {var serializer=JsonSerializer.CreateDefault();serializer.ContractResolver=new RetainedInputFields();serializer.Serialize(json,p);}
                return BitConverter.ToString(digest.Hash).Replace("-","").ToLowerInvariant();
            }
        }
        private static JObject RetainV11Owner(JObject request,JObject owner,RoaSectorSurface.Profile p,Mesh after,Mesh water,JObject prior,string output)
        {
            string id=p.zoneId;Require(id=="z_14_10"||id=="z_10_07","only the two actual V11 accepted owners may be retained");
            string productSHA=id=="z_14_10"?"4be633f88f09a7c78fd61d645d0c0cc4d5910856f850e79aa1235bdc02450569":"04fa2a679f49f82202d9e98cb0c4bcf5ffd188b4ae6aa95ff1aa29f228e0edf7";
            string profileSHA=id=="z_14_10"?"a4bd2f9a57edf597bfa162bdcf39a7afd68e9417e7c265e1f368a14f8e3466b5":"f2d1a2009307b48e21df4d4520507396e2460970993b4e9815c839d67d23d6a6";
            Require(owner["retainedNativeProduct"].Value<string>("sha256")==productSHA&&owner["retainedNativeProfile"].Value<string>("sha256")==profileSHA,"retained V11 product/profile identity differs");
            var product=JObject.Parse(File.ReadAllText(BoundFile(request,owner["retainedNativeProduct"] as JObject)));var originalProfile=RoaFiniteRoadFormation.DecodeProfile(File.ReadAllText(BoundFile(request,owner["retainedNativeProfile"] as JObject)));
            if(request["nativeAuthorityMetadataSuccessor"]!=null)AuthorityProfileEquivalent(request,p,originalProfile);else Require(RetainedInputHash(p)==RetainedInputHash(originalProfile),"retained owner operative profile changed beyond code/derived delivery");
            var origin=product["origin"] as JObject;Require(product.Value<string>("zoneId")==id&&origin?.Value<string>("kind")=="ACTUAL_V11_OWNER_ACCEPTED_BEFORE_OWNER15_HOLD","retained owner provenance missing");
            Require(origin["originalRequest"].Value<string>("sha256")=="19df1e4217a6b15c12158b66fa82a006315130a1e8901e1bea23da4411f3e15d","retained original request differs");
            var oldRequest=JObject.Parse(File.ReadAllText(BoundFile(request,origin["originalRequest"] as JObject)));BoundFile(request,origin["originalOwnedRequest"] as JObject);BoundFile(request,origin["originalTerminalStatus"] as JObject);
            string log=File.ReadAllText(BoundFile(request,origin["acceptedPhaseLog"] as JObject));Require(log.Contains("[DRY ROAD NATIVE PHASE] "+id+" serialized-runtime-and-publication-accepted seconds="),"retained owner never completed its actual publication");
            // The generator and all behavioral predicates used for the retained products remain literal.
            foreach(string asset in new[]{"Assets/Editor/RoaSolvedDryRoadRetainingProducer.cs","Assets/Scripts/World/RoaSolvedDryRoadRetaining.cs"})
            {
                string file=Path.GetFullPath(Path.Combine(Application.dataPath,"..",asset));var old=((JArray)oldRequest["bindings"]).OfType<JObject>().Single(r=>Path.GetFullPath(r.Value<string>("file"))==file);RetainedSourceCompatible(file,old.Value<string>("sha256"));
            }
            var oldOwner=((JArray)oldRequest["owners"]).OfType<JObject>().Single(r=>r.Value<string>("zoneId")==id);foreach(string key in new[]{"traffic","bearings"})Require(JToken.DeepEquals(owner[key],oldOwner[key]),"retained physical document changed");
            var data=product["mesh"].ToObject<MeshData>();var index=product["resources"].ToObject<ResourceBinding>();Require(data.ownerZoneId==id&&data.afterCaptureSHA256=="a62adb87845c64ac6babc823a8584fee9978830b884280da3860654c11a84708"&&data.afterCaptureSHA256==origin.Value<string>("originalAfterCaptureSHA256"),"retained capture was retagged");
            Require(data.afterMeshHash==MeshHash(after.vertices,after.triangles)&&data.actualWaterMeshHash==MeshHash(water.vertices,water.triangles),"retained actual ground/water changed");
            // Resolve and validate every current native dependency through the original physical reader.
            var traffic=PhysicalInput(request,owner,"traffic","roa.nativeConvexTrafficVolumes.v1",originalProfile,data.afterMeshHash);var bearings=PhysicalInput(request,owner,"bearings","roa.nativeProtectedBearingVolumes.v1",originalProfile,data.afterMeshHash);
            var normalize=typeof(RoaSolvedDryRoadRetainingProducer).GetMethod("Volumes",System.Reflection.BindingFlags.Static|System.Reflection.BindingFlags.NonPublic);Require(normalize!=null,"retained original volume validator absent");normalize.Invoke(null,new object[]{traffic});normalize.Invoke(null,new object[]{bearings});
            Require(VolumesHash(traffic)==data.trafficHash&&VolumesHash(bearings)==data.bearingsHash,"retained normalized native physical context changed");
            BoundFile(request,product["editorAudit"] as JObject);string indexFile=BoundFile(request,origin["bindingIndex"] as JObject);Require(JToken.DeepEquals(JObject.Parse(File.ReadAllText(indexFile)),product["resources"]),"retained resource index differs from original product");
            string acceptanceFile=BoundFile(request,origin["acceptance"] as JObject);BoundFile(request,origin["beforeMesh"] as JObject);BoundFile(request,origin["renderMesh"] as JObject);
            Require(acceptanceFile==Path.GetFullPath(Path.Combine(Application.dataPath,"Resources",index.acceptanceResourceKey+".json"))&&FileHash(acceptanceFile)==index.acceptanceSHA256,"retained acceptance resource path/hash differs");
            var acceptance=Resources.Load<TextAsset>(index.acceptanceResourceKey);Require(acceptance!=null,"retained acceptance resource missing");var manifest=JsonUtility.FromJson<AcceptanceManifest>(acceptance.text);var render=Resources.Load<Mesh>(index.renderResourceKey);var savedBefore=Resources.Load<Mesh>(index.beforeResourceKey);
            Require(acceptance!=null&&BytesHash(acceptance.bytes)==index.acceptanceSHA256&&manifest.nativeCaptureManifestSHA256==index.nativeCaptureManifestSHA256&&savedBefore!=null&&render!=null,"retained actual persisted resources missing/changed");
            Require(prior.Value<string>("locationId")==p.locationId,"retained BEFORE location differs");Mesh before=Import(prior["ground"] as JObject);prior.Remove("ground");
            try
            {
                Require(MeshHash(before.vertices,before.triangles)==data.beforeMeshHash&&MeshHash(savedBefore.vertices,savedBefore.triangles)==data.beforeMeshHash,"retained genuine BEFORE mesh differs");
                ValidateBaked(originalProfile,originalProfile.dryRoadCutRetaining,data,before.vertices,before.triangles,after.vertices,after.triangles,manifest,render);
                Require(index.schema==ResourceBindingSchema&&index.ownerZoneId==id&&index.recipeId==p.dryRoadCutRetaining.id&&index.sourceGroundHash==originalProfile.groundLattice.geometryHash&&index.sourceProfileHash==originalProfile.groundLattice.profileGeometryHash&&index.sourceCodeHash==originalProfile.groundLattice.codeHash&&index.acceptedGeometryHash==data.geometryHash&&index.renderMeshHash==data.renderMeshHash&&index.bakedPieceCount==data.bakedPieceCount,"retained resource index/header context differs");
                if(request["nativeAuthorityMetadataSuccessor"]!=null)data=AdoptRetainedAuthority(request,product,p,data,ref index,ref manifest,before,after,render,output);index.sourceCodeHash=p.groundLattice.codeHash;string path="Assets/Resources/"+BindingResourceKey(p)+".json",json=JsonUtility.ToJson(index,true);var previous=AssetDatabase.LoadAssetAtPath<TextAsset>(path);
                if(previous!=null)Require(previous.text==json,"retained current code index already exists with different evidence");else{Require(!File.Exists(path),"retained current code index exists unimported");Directory.CreateDirectory(Path.GetDirectoryName(path));using(var stream=new FileStream(path,FileMode.CreateNew,FileAccess.Write))using(var writer=new StreamWriter(stream))writer.Write(json);AssetDatabase.ImportAsset(path,ImportAssetOptions.ForceSynchronousImport);}
                var reloaded=AssetDatabase.LoadAssetAtPath<TextAsset>(path);Require(reloaded!=null&&reloaded.text==json,"retained current code index did not persist");
                product["resources"]=JObject.Parse(json);product["sourceGroundHash"]=p.groundLattice.geometryHash;product["sourceProfileHash"]=p.groundLattice.profileGeometryHash;product["editorAudit"]["geometryHash"]=data.geometryHash;product["editorAudit"]["pieceCount"]=data.bakedPieceCount;product["editorAudit"]["editorAuditOnly"]=true;product["retainedNativeOrigin"]=origin.DeepClone();product["retainedNativeOrigin"]["validatedCurrentBakedResources"]=true;product["retainedNativeOrigin"]["newGeneratorExecuted"]=false;product["retainedNativeOrigin"]["newAfterCaptureSHA256Applied"]=false;product.Remove("origin");
                Debug.Log("[DRY ROAD NATIVE PHASE] "+id+" prior-V11-native-result-retained-current-baked-resources-accepted");return product;
            }
            finally{Object.DestroyImmediate(before);}
        }

        // One finite authority-only continuation of actual139: no geometry regeneration.
        private static JObject AuthorityReference(JToken value)
            =>new JObject{["file"]=value.Value<string>("file"),["sha256"]=value.Value<string>("sha256")??value.Value<string>("SHA256")};
        private static JObject AuthorityProfileEquivalent(JObject request,RoaSectorSurface.Profile current,RoaSectorSurface.Profile previous)
        {
            var reference=request["nativeAuthorityMetadataSuccessor"] as JObject;Require(reference!=null,"explicit native authority metadata successor required");
            var proof=JObject.Parse(File.ReadAllText(BoundFile(request,reference)));
            Require(proof.Value<string>("schema")=="roa.actualRetainingOwnershipAuthorityCatalogSuccessor.v1"&&proof.Value<string>("status")=="AUTHORITY_AND_METADATA_ONLY_NO_NUMERIC_REGENERATION"&&proof.Value<bool>("wholeCatalogInverseToActualPreviousExact")&&proof.Value<bool>("allIndexedBuffersRefinedCellsPlacementsGeometryAndTRSLiteral")&&proof.Value<int>("sourceHeightQueries")==0,"unproved native authority-only continuation");
            var previousCatalog=AuthorityReference(proof["previousCatalog"]);Require(previousCatalog.Value<string>("sha256")=="5b13616689953ba2a1616d7971222e202f63cfedfc0619adfe22e8b704f7f1aa","foreign native authority numeric base");BoundFile(request,previousCatalog);
            var currentCatalog=AuthorityReference(proof["currentCatalog"]);Require(Path.GetFullPath(currentCatalog.Value<string>("file"))==Path.GetFullPath(request["catalog"].Value<string>("file"))&&currentCatalog.Value<string>("sha256")==request["catalog"].Value<string>("sha256"),"native authority current catalog differs");BoundFile(request,AuthorityReference(proof["currentCatalog"]));
            var transitions=proof["groundMetadataTransitions"] as JArray;Require(transitions?.Count==3,"native authority ground union differs");var row=transitions.OfType<JObject>().Single(x=>x.Value<string>("zoneId")==current.zoneId);var old=row["before"];var now=row["after"];
            Require(previous.zoneId==current.zoneId&&previous.groundLattice.geometryHash==old.Value<string>("geometryHash")&&previous.groundLattice.profileGeometryHash==old.Value<string>("profileGeometryHash")&&current.groundLattice.geometryHash==now.Value<string>("geometryHash")&&current.groundLattice.profileGeometryHash==now.Value<string>("profileGeometryHash")&&current.groundLattice.codeHash==now.Value<string>("codeHash"),"native authority ground transition differs");
            var recipes=proof["recipes"] as JArray;Require(recipes?.Count==1&&recipes[0].Value<string>("zoneId")=="z_15_10","native authority recipe scope differs");var oldRecipe=recipes[0]["old"].ToObject<Recipe>();var newRecipe=recipes[0]["current"].ToObject<Recipe>();
            var additions=new[]{"urban_support_plot_0_ground","urban_support_plot_14_ground","urban_support_plot_15_ground","urban_support_plot_16_ground","urban_support_plot_19_ground","urban_support_plot_20_ground","urban_support_plot_21_ground","urban_support_plot_24_ground","urban_support_plot_25_ground","urban_support_plot_28_ground","urban_support_plot_30_ground","urban_support_plot_31_ground","urban_support_plot_3_ground"};
            Require(oldRecipe.sourceNativeFootingIds?.Length==29&&newRecipe.sourceNativeFootingIds?.Length==42&&newRecipe.sourceNativeFootingIds.SequenceEqual(oldRecipe.sourceNativeFootingIds.Concat(additions).Distinct().OrderBy(x=>x,StringComparer.Ordinal)),"native authority must add only thirteen actual selected pads");
            var oldRecipeObject=JObject.FromObject(oldRecipe);var newRecipeObject=JObject.FromObject(newRecipe);oldRecipeObject.Remove("sourceNativeFootingIds");newRecipeObject.Remove("sourceNativeFootingIds");Require(JToken.DeepEquals(oldRecipeObject,newRecipeObject),"native authority changed recipe geometry or reach");
            string ground=current.groundLattice.geometryHash,profile=current.groundLattice.profileGeometryHash,parent=current.soilGrading?.parentSHA256,soilGeometry=current.soilGrading?.geometrySHA256;var selected=current.dryRoadCutRetaining.sourceNativeFootingIds;
            try
            {
                current.groundLattice.geometryHash=previous.groundLattice.geometryHash;current.groundLattice.profileGeometryHash=previous.groundLattice.profileGeometryHash;
                var soil=proof["soilProvenanceTransitions"] as JArray;Require(soil?.Count==13,"native authority soil provenance union differs");var soilRow=soil.OfType<JObject>().SingleOrDefault(x=>x.Value<string>("zoneId")==current.zoneId);
                Require((current.soilGrading==null)==(previous.soilGrading==null),"native authority added/removed soil field");
                if(soilRow!=null){Require(current.soilGrading!=null&&parent==soilRow.Value<string>("newParentSHA256")&&soilGeometry==soilRow.Value<string>("newGeometrySHA256")&&previous.soilGrading.parentSHA256==soilRow.Value<string>("oldParentSHA256")&&previous.soilGrading.geometrySHA256==soilRow.Value<string>("oldGeometrySHA256"),"native authority soil header transition differs");current.soilGrading.parentSHA256=previous.soilGrading.parentSHA256;current.soilGrading.geometrySHA256=previous.soilGrading.geometrySHA256;}
                if(current.zoneId=="z_15_10"){Require(RecipeHash(previous.dryRoadCutRetaining)==RecipeHash(oldRecipe)&&RecipeHash(current.dryRoadCutRetaining)==RecipeHash(newRecipe),"native authority actual recipe transition differs");current.dryRoadCutRetaining.sourceNativeFootingIds=previous.dryRoadCutRetaining.sourceNativeFootingIds;}
                Require(RetainedInputHash(current)==RetainedInputHash(previous),"native authority changed an operative typed profile input");
            }
            finally{current.groundLattice.geometryHash=ground;current.groundLattice.profileGeometryHash=profile;if(current.soilGrading!=null){current.soilGrading.parentSHA256=parent;current.soilGrading.geometrySHA256=soilGeometry;}current.dryRoadCutRetaining.sourceNativeFootingIds=selected;}
            return reference;
        }
        private static void ValidatePhysicalCodeSuccessor(JObject request,JObject captured,JObject captureRequest,string captureRequestFile,RoaSectorSurface.Profile current)
        {
            var proof=JObject.Parse(File.ReadAllText(BoundFile(request,request["actualOwner15PhysicalCaptureCodeSuccessor"] as JObject)));
            Require(proof.Value<string>("schema")=="roa.actualThreeOwnerGroundCodeMetadataSuccessor.v1"&&proof.Value<string>("status")=="CODE_ONLY_METADATA_NO_NUMERIC_REGENERATION"&&proof.Value<bool>("wholeDirectCodeInverseToActual144Exact")&&proof.Value<bool>("wholeByteInverseToPhysicalCatalogExact")&&proof.Value<bool>("nativeFactoryAndSemanticsAndAssetsLiteral"),"unproved actual144 physical code-only continuation");
            var previous=AuthorityReference(proof["previousCatalog"]);var now=AuthorityReference(proof["currentCatalog"]);
            Require(previous.Value<string>("sha256")=="b86e31ad431e8924a02900abba662c0f7989ee91b062af2216d97cec0102f0c0"&&captured.Value<string>("catalogSHA256")==previous.Value<string>("sha256")&&Path.GetFullPath(BoundFile(request,captureRequest["catalog"] as JObject))==Path.GetFullPath(BoundFile(request,previous)),"physical code continuation is not the genuine144 catalog");
            Require(Path.GetFullPath(BoundFile(request,now))==Path.GetFullPath(BoundFile(request,request["catalog"] as JObject))&&now.Value<string>("sha256")==request["catalog"].Value<string>("sha256"),"physical code continuation current catalog differs");
            var rows=proof["rows"] as JArray;Require(rows?.Count==3&&rows.OfType<JObject>().Select(r=>r.Value<string>("zoneId")).OrderBy(x=>x,StringComparer.Ordinal).SequenceEqual(new[]{"z_10_07","z_14_10","z_15_10"})&&rows.OfType<JObject>().All(r=>r.Value<string>("beforeCodeHash")=="00dfd2cdb75f32b39f3f325f13770e5ce2d723284261a676b6e6e0e1f309fed0"&&r.Value<string>("afterCodeHash")==current.groundLattice.codeHash),"physical code continuation three-code scope differs");
            var applications=proof["applications"] as JArray;Require(applications?.Count==1,"physical code continuation must have one actual source application");var application=JObject.Parse(File.ReadAllText(BoundFile(request,AuthorityReference(applications[0]["application"]))));
            var changes=application["rows"] as JArray;string assetRoot=Application.dataPath;var allowed=new[]{Path.GetFullPath(Path.Combine(assetRoot,"Editor/RoaSolvedDryRoadRetainingProducer.cs")),Path.GetFullPath(Path.Combine(assetRoot,"Scripts/World/RoaSolvedDryRoadRetaining.cs")),Path.GetFullPath(Path.Combine(assetRoot,"Editor/RoaSolvedDryRoadRetainingNativeStage.cs")),Path.GetFullPath(Path.Combine(assetRoot,"../../data/kromka/surveyed-soil-publications.json"))};
            Require(application.Value<string>("status")=="APPLIED_SOURCE_ONLY"&&changes?.Count==4&&changes.OfType<JObject>().Select(r=>Path.GetFullPath(r.Value<string>("target"))).OrderBy(x=>x,StringComparer.Ordinal).SequenceEqual(allowed.OrderBy(x=>x,StringComparer.Ordinal)),"physical code continuation changed a native factory, semantics, asset or data operand");
            var owned=JObject.Parse(File.ReadAllText(BoundFile(request,AuthorityReference(proof["physicalOwnedRequest"]))));Require(owned.Value<string>("method")=="RealmOfAshes.EditorTools.RoaDryRoadNativePhysicalCapture.Run"&&Path.GetFullPath(owned["environment"].Value<string>("ROA_DRY_ROAD_PHYSICAL_REQUEST"))==Path.GetFullPath(captureRequestFile),"physical code continuation original execution differs");
            var seen=new HashSet<string>(StringComparer.Ordinal);
            foreach(JObject old in (JArray)owned["inputBindings"])
            {
                string file=Path.GetFullPath(old.Value<string>("file"));var change=changes.OfType<JObject>().SingleOrDefault(r=>Path.GetFullPath(r.Value<string>("target"))==file);
                if(change==null){BoundFile(request,AuthorityReference(old));continue;}
                Require(seen.Add(file)&&old.Value<string>("SHA256")==change.Value<string>("beforeSHA256"),"physical code continuation source before differs");BoundFile(request,new JObject{{"file",change.Value<string>("backup")},{"sha256",change.Value<string>("beforeSHA256")}});BoundFile(request,new JObject{{"file",file},{"sha256",change.Value<string>("afterSHA256")}});
            }
            Require(seen.Count==4,"physical code continuation source transition omitted");
        }
        private static RoaSectorSurface.Profile PhysicalAuthorityProfile(JObject request,JObject owner,RoaSectorSurface.Profile current,string afterMeshHash)
        {
            if(owner["currentPhysicalCapture"] is JObject currentCapture)
            {
                Require(current.zoneId=="z_15_10"&&owner.Value<string>("zoneId")==current.zoneId&&owner["retainedNativeProduct"]==null&&owner["physicalMetadataProfile"]==null,"fresh current physical scope must be only the regenerated owner15");
                var captured=JObject.Parse(File.ReadAllText(BoundFile(request,currentCapture)));
                Require(captured.Value<string>("schema")=="roa.dryRoadNativePhysicalCaptureResult.v1"&&captured.Value<string>("status")=="CAPTURED"&&captured.Value<bool>("actualNativeGeometry")&&captured.Value<string>("captureMode")=="native-after-terrain-props-only-recorded-runtime-motion","physical result must authenticate an actual captured native context");
                string captureRequestFile=BoundFile(request,owner["currentPhysicalCaptureRequest"] as JObject);var captureRequest=JObject.Parse(File.ReadAllText(captureRequestFile));
                Require(captured.Value<string>("requestSHA256")==FileHash(captureRequestFile),"actual physical request identity differs");
                if(request["actualOwner15PhysicalCaptureCodeSuccessor"]!=null)ValidatePhysicalCodeSuccessor(request,captured,captureRequest,captureRequestFile,current);
                else Require(captured.Value<string>("catalogSHA256")==request["catalog"].Value<string>("sha256")&&Path.GetFullPath(BoundFile(request,captureRequest["catalog"] as JObject))==Path.GetFullPath(BoundFile(request,request["catalog"] as JObject)),"fresh physical request/current catalog differs");
                var physicalOwner=((JArray)captured["owners"]).OfType<JObject>().Single(x=>x.Value<string>("zoneId")==current.zoneId);
                Require(physicalOwner.Value<string>("requestSHA256")==captured.Value<string>("requestSHA256")&&physicalOwner.Value<string>("catalogSHA256")==captured.Value<string>("catalogSHA256")&&physicalOwner.Value<string>("captureMode")==captured.Value<string>("captureMode")&&physicalOwner.Value<string>("afterMeshSHA256")==afterMeshHash&&physicalOwner.Value<string>("sourceGroundHash")==current.groundLattice.geometryHash&&physicalOwner.Value<string>("sourceProfileHash")==current.groundLattice.profileGeometryHash,"fresh owner15 physical phase/frame/source differs");
                foreach(string key in new[]{"traffic","bearings"})Require(Path.GetFullPath(BoundFile(request,physicalOwner[key] as JObject))==Path.GetFullPath(BoundFile(request,owner[key] as JObject))&&physicalOwner[key].Value<string>("sha256")==owner[key].Value<string>("sha256"),"fresh owner15 physical document differs: "+key);
                return current;
            }
            if(request["nativeAuthorityMetadataSuccessor"]==null)return current;
            var previous=RoaFiniteRoadFormation.DecodeProfile(File.ReadAllText(BoundFile(request,owner["physicalMetadataProfile"] as JObject)));AuthorityProfileEquivalent(request,current,previous);return previous;
        }
        private static void RetainedSourceCompatible(string file,string previousHash)
        {
            if(FileHash(file)==previousHash)return;
            if(file.EndsWith("RoaSolvedDryRoadRetaining.cs",StringComparison.Ordinal)&&FileHash(file)=="d22e19a87d93c3fa420a7db76b2d92ddba639bbf8c14e32f27d35c6e65d131ad")
            {
                string runtimeBeamText=Encoding.UTF8.GetString(File.ReadAllBytes(file));
                const string beamRuntime0After="Require(quad.SequenceEqual(expected)||quad.SequenceEqual(EdgePerpendicularWholeBeamQuad(edge[0],edge[1],parent.face.Select(q=>q.Vector).ToArray(),r,scale)),\"whole beam width/edge differs from source\");";const string beamRuntime0Before="Require(quad.SequenceEqual(expected),\"whole beam width/edge differs from source\");";
                Require(runtimeBeamText.Split(new[]{beamRuntime0After},StringSplitOptions.None).Length-1==1,"retained Runtime beam inverse occurrence differs");runtimeBeamText=runtimeBeamText.Replace(beamRuntime0After,beamRuntime0Before);
                const string beamRuntime1After="        public static Vector3[] EdgePerpendicularWholeBeamQuad(Vector3 a,Vector3 b,Vector3[] parentFace,Recipe r,float scale)\n        {\n            Require(parentFace?.Length==3,\"missing actual footing parent face\");\n            double dx=(double)b.x-a.x,dz=(double)b.z-a.z,length=Math.Sqrt(dx*dx+dz*dz);\n            Require(!double.IsNaN(length)&&!double.IsInfinity(length)&&length>0,\"zero/nonfinite projected footing edge\");\n            var into=new Vector3((float)(-dz/length),0,(float)(dx/length));\n            double side=parentFace.Sum(q=>((double)q.x-a.x)*into.x+((double)q.z-a.z)*into.z);\n            Require(!double.IsNaN(side)&&!double.IsInfinity(side)&&side!=0,\"parent has no retained side of footing edge\");\n            if(side<0)into=-into;\n            return new[]{a-into*(2*r.faceFrontCoverFullMetres*scale),b-into*(2*r.faceFrontCoverFullMetres*scale),b+into*r.toeWidthIntoRetainedGroundFullMetres*scale,a+into*r.toeWidthIntoRetainedGroundFullMetres*scale};\n        }\n\n        public static Vector3[][] WholeBeamPrisms";const string beamRuntime1Before="        public static Vector3[][] WholeBeamPrisms";
                Require(runtimeBeamText.Split(new[]{beamRuntime1After},StringSplitOptions.None).Length-1==1,"retained Runtime beam inverse occurrence differs");runtimeBeamText=runtimeBeamText.Replace(beamRuntime1After,beamRuntime1Before);
                Require(BytesHash(Encoding.UTF8.GetBytes(runtimeBeamText))=="8f94afa911c28e74195f494db20e593a10851214428e8700d54904d28f70b28b"&&previousHash=="8f94afa911c28e74195f494db20e593a10851214428e8700d54904d28f70b28b","retained runtime canonical beam whole inverse differs");return;
            }
            Require(file.EndsWith("RoaSolvedDryRoadRetainingProducer.cs",StringComparison.Ordinal),"retained runtime source changed");
            const string old="&&!original.Message.Contains(\"detached from actual retained ground\"))throw;";
            const string changed="&&!original.Message.Contains(\"detached from actual retained ground\")&&!original.Message.Contains(\"degenerate buried footprint\"))throw;";
            string text=Encoding.UTF8.GetString(File.ReadAllBytes(file));
            if(BytesHash(Encoding.UTF8.GetBytes(text))=="6c762fce2c3e0943d2852031614d4ce18be1d2fcfe8420e22a5dee8f4186ec6a")
            {
                const string beamProducer0After="        private sealed class PerpendicularBeamAlternative\n        {\n            public Vector3[] quad;public Vector3[][] prisms;public FootprintTerrainRange before,after;public float top,bottom;public PanelShape shape;\n        }\n        private static PerpendicularBeamAlternative ChoosePerpendicularBeam(Piece parent,Vector3 a,Vector3 b,Recipe recipe,float scale,\n            IndexedMesh before,IndexedMesh after,IndexedMesh water,IndexedMesh sourceWater,RoaSectorSurface.Route[] roads,\n            RoaSectorSurface.Foundation[] nativeFootings,RoaSectorSurface.Foundation[] civilFootings,float civilAllowance,ProtectedVolumeIndex protectedVolumes,\n            Vector3[][][] previousBeams,Func<Vector3[],bool> preserveContacts)\n        {\n            var face=parent.face.Select(q=>q.Vector).ToArray();var normal=SourceAfterUnitNormal(parent.sourceAfter.Select(q=>q.Vector).ToArray());\n            var quad=EdgePerpendicularWholeBeamQuad(a,b,face,recipe,scale);var br=TerrainRange(before,quad);var ar=TerrainRange(after,quad);float cover=recipe.toeTopCoverFullMetres*scale;\n            float top=BuriedBeamTop(after,quad,ar.minimum,protectedVolumes.MinimumProtectedHeight(quad),cover),bottom=(float)(Math.Min(Math.Min(br.minimum,ar.minimum),top)-recipe.toeEmbedFullMetres*scale);\n            Require(br.maximum-bottom<=recipe.sourceEarthworkNativeMetres+1e-4,\"whole beam excavation exceeds native budget\");\n            ActuallyDry(quad,before,water,scale);ActuallyDry(quad,after,water,scale);ActuallyDry(quad,before,sourceWater,scale);ActuallyDry(quad,after,sourceWater,scale);\n            var front=parent.vertices.Take(3).Select(q=>q.Vector).ToArray();var rear=face.Select(q=>q-normal*recipe.closedPrismEmbedFullMetres*scale).ToArray();\n            float extra=Mathf.Max(0,rear.Max(q=>q.y)-top+cover),depth=Mathf.Max(MinimumColumnDepth(recipe,scale,normal.y,true,(recipe.closedPrismEmbedFullMetres+recipe.faceFrontCoverFullMetres)*scale/normal.y),front.Max(q=>q.y)-top+cover);\n            float sourceDepth=Mathf.Max(MinimumColumnDepth(recipe,scale,normal.y,false,recipe.closedPrismEmbedFullMetres*scale/normal.y),face.Max(q=>q.y)-top+cover);\n            if(parent.backMode==\"normalDownColumn\")extra=Mathf.Max(extra,parent.backDepth);if(parent.backMode==\"frontVerticalColumn\")depth=Mathf.Max(depth,parent.backDepth);if(parent.backMode==\"sourceVerticalColumn\")sourceDepth=Mathf.Max(sourceDepth,parent.backDepth);\n            var prisms=WholeBeamPrisms(quad,top,bottom);\n            var options=new[]{new PanelShape{vertices=parent.vertices.Select(q=>q.Vector).ToArray(),mode=parent.backMode,depth=parent.backDepth},new PanelShape{vertices=front.Concat(rear.Select(q=>q-Vector3.up*extra)).ToArray(),mode=\"normalDownColumn\",depth=extra},new PanelShape{vertices=front.Concat(front.Select(q=>q-Vector3.up*depth)).ToArray(),mode=\"frontVerticalColumn\",depth=depth},new PanelShape{vertices=front.Concat(face.Select(q=>q-Vector3.up*sourceDepth)).ToArray(),mode=\"sourceVerticalColumn\",depth=sourceDepth}};\n            PanelShape chosen=null;string failure=null;\n            foreach(var option in options)try\n            {\n                ConcreteGuards(option.vertices,recipe,scale,roads,nativeFootings,civilFootings,civilAllowance,before,after,water,sourceWater,protectedVolumes,.005f*scale);\n                Require(previousBeams.All(group=>group.Any(v=>PositivePrismIntersection(v,option.vertices)))&&prisms.Any(v=>PositivePrismIntersection(v,option.vertices)),\"whole beam lacks positive-volume contact with its parent\");\n                if(preserveContacts!=null)Require(preserveContacts(option.vertices),\"new parent would lose an existing wall contact\");chosen=option;break;\n            }catch(InvalidOperationException error){failure=error.Message;}\n            Require(chosen!=null,\"no minimum-thickness perpendicular parent/beam geometry passes original guards: \"+failure);\n            foreach(var v in prisms){after.CoveredBelow(v.Take(3).ToArray(),cover);ConcreteGuards(v,recipe,scale,roads,nativeFootings,civilFootings,civilAllowance,before,after,water,sourceWater,protectedVolumes,.05f*scale,true);}\n            return new PerpendicularBeamAlternative{quad=quad,prisms=prisms,before=br,after=ar,top=top,bottom=bottom,shape=chosen};\n        }\n\n        private sealed class FoundationContactIndex";const string beamProducer0Before="        private sealed class FoundationContactIndex";
                Require(text.Split(new[]{beamProducer0After},StringSplitOptions.None).Length-1==1,"retained Producer beam inverse occurrence differs");text=text.Replace(beamProducer0After,beamProducer0Before);
                const string beamProducer1After="                        if(chosen==null)try\n                        {\n                            var alternative=ChoosePerpendicularBeam(parent,edge.a,edge.b,recipe,scale,before,after,water,sourceWater,roads,nativeFootings,civilFootings,civilAllowance,protectedVolumes,connectedBeams.Take(connectedBeams.Length-1).ToArray(),candidate=>preserve==0||neighbors.All(k=>Intersects(candidate,Faces,contacts.Original(k),Faces)&&Intersects(candidate,Faces,pieces[k].vertices.Select(q=>q.Vector).ToArray(),Faces)));\n                            quad=alternative.quad;br=alternative.before;ar=alternative.after;top=alternative.top;bottom=alternative.bottom;beamPrisms=alternative.prisms;chosen=alternative.shape;\n                        }catch(InvalidOperationException error){failure=error.Message;}\n                        Require(chosen!=null,\"no minimum-thickness parent/beam geometry passes original guards: \"+failure);\n                        foreach(var v in beamPrisms)";const string beamProducer1Before="                        Require(chosen!=null,\"no minimum-thickness parent/beam geometry passes original guards: \"+failure);\n                        foreach(var v in beamPrisms)";
                Require(text.Split(new[]{beamProducer1After},StringSplitOptions.None).Length-1==1,"retained Producer beam inverse occurrence differs");text=text.Replace(beamProducer1After,beamProducer1Before);
                const string beamProducer2After="                if(chosen==null)try\n                {\n                    var alternative=ChoosePerpendicularBeam(parent,edge.a,edge.b,recipe,scale,before,after,water,sourceWater,roads,nativeFootings,civilFootings,civilAllowance,protectedVolumes,connectedBeams.Take(connectedBeams.Length-1).ToArray(),null);\n                    quad=alternative.quad;br=alternative.before;ar=alternative.after;top=alternative.top;bottom=alternative.bottom;beamPrisms=alternative.prisms;chosen=alternative.shape;\n                }catch(InvalidOperationException error){failure=error.Message;}\n                Require(chosen!=null,\"no minimum-thickness parent/beam geometry passes original guards: \"+failure);requiredToe+=ProjectedCoverageArea(quad);var column=chosen.vertices;";const string beamProducer2Before="                Require(chosen!=null,\"no minimum-thickness parent/beam geometry passes original guards: \"+failure);var column=chosen.vertices;";
                Require(text.Split(new[]{beamProducer2After},StringSplitOptions.None).Length-1==1,"retained Producer beam inverse occurrence differs");text=text.Replace(beamProducer2After,beamProducer2Before);
                const string beamProducer3After="\n                Require(br.maximum-bottom<=recipe.sourceEarthworkNativeMetres+1e-4,\"whole beam excavation exceeds native budget\");ActuallyDry(quad,before,water,scale);";const string beamProducer3Before="\n                Require(br.maximum-bottom<=recipe.sourceEarthworkNativeMetres+1e-4,\"whole beam excavation exceeds native budget\");requiredToe+=ProjectedCoverageArea(quad);ActuallyDry(quad,before,water,scale);";
                Require(text.Split(new[]{beamProducer3After},StringSplitOptions.None).Length-1==1,"retained Producer beam inverse occurrence differs");text=text.Replace(beamProducer3After,beamProducer3Before);
                const string beamProducer4After="new PanelShape{vertices=front.Concat(front.Select(q=>q-Vector3.up*depth)).ToArray(),mode=\"frontVerticalColumn\",depth=depth},new PanelShape{vertices=front.Concat(parent.face.Select(q=>q.Vector-Vector3.up*sourceDepth)).ToArray(),mode=\"sourceVerticalColumn\",depth=sourceDepth}};PanelShape chosen=null;";const string beamProducer4Before="new PanelShape{vertices=front.Concat(front.Select(q=>q-Vector3.up*depth)).ToArray(),mode=\"frontVerticalColumn\",depth=depth}};PanelShape chosen=null;";
                Require(text.Split(new[]{beamProducer4After},StringSplitOptions.None).Length-1==2,"retained Producer beam inverse occurrence differs");text=text.Replace(beamProducer4After,beamProducer4Before);
                const string beamProducer5After="if(parent.backMode==\"frontVerticalColumn\")depth=Mathf.Max(depth,parent.backDepth);float sourceDepth=Mathf.Max(MinimumColumnDepth(recipe,scale,normal.y,false,recipe.closedPrismEmbedFullMetres*scale/normal.y),parent.face.Max(q=>q.Vector.y)-top+cover);if(parent.backMode==\"sourceVerticalColumn\")sourceDepth=Mathf.Max(sourceDepth,parent.backDepth);";const string beamProducer5Before="if(parent.backMode==\"frontVerticalColumn\")depth=Mathf.Max(depth,parent.backDepth);";
                Require(text.Split(new[]{beamProducer5After},StringSplitOptions.None).Length-1==2,"retained Producer beam inverse occurrence differs");text=text.Replace(beamProducer5After,beamProducer5Before);
                Require(BytesHash(Encoding.UTF8.GetBytes(text))=="13f36516619913fbc12f0fd9c15be284d0e15716be5040b95128abc196834383","retained producer canonical beam whole inverse differs");
            }
            if(BytesHash(Encoding.UTF8.GetBytes(text))=="13f36516619913fbc12f0fd9c15be284d0e15716be5040b95128abc196834383")
            {
                const string adjacencyAfter0="            int cutCount=pieces.Count;\n            // Keep exactly the geometric edge keys queried by the cut panels below.\n            var adjacency=new Dictionary<string,List<int>>();\n            for(int i=0;i<cutCount;i++)\n            {\n                if(pieces[i].kind==\"fill\")continue;var t=after.Face(pieces[i].afterTriangleId);\n                for(int j=0;j<3;j++){string key=EdgeKey(t[j],t[(j+1)%3]);if(!adjacency.ContainsKey(key))adjacency[key]=new List<int>();}\n            }\n            // Preserve the full original triangle order and coordinate-bit welding.\n            for(int id=0;id<after.indices.Length/3;id++){var t=after.Face(id);for(int j=0;j<3;j++){string key=EdgeKey(t[j],t[(j+1)%3]);if(adjacency.TryGetValue(key,out var list))list.Add(id);}}";const string adjacencyBefore0="            int cutCount=pieces.Count;";
                Require(text.IndexOf(adjacencyAfter0,StringComparison.Ordinal)>=0&&text.IndexOf(adjacencyAfter0,StringComparison.Ordinal)==text.LastIndexOf(adjacencyAfter0,StringComparison.Ordinal),"retained adjacency inverse occurrence differs");text=text.Replace(adjacencyAfter0,adjacencyBefore0);
                const string adjacencyAfter1="            // Adjacency is built below after the actual cut-panel set is known.\n";const string adjacencyBefore1="            var adjacency=new Dictionary<string,List<int>>();\n            for(int id=0;id<after.indices.Length/3;id++){var t=after.Face(id);for(int j=0;j<3;j++){string key=EdgeKey(t[j],t[(j+1)%3]);if(!adjacency.TryGetValue(key,out var list))adjacency[key]=list=new List<int>();list.Add(id);}}\n";
                Require(text.IndexOf(adjacencyAfter1,StringComparison.Ordinal)>=0&&text.IndexOf(adjacencyAfter1,StringComparison.Ordinal)==text.LastIndexOf(adjacencyAfter1,StringComparison.Ordinal),"retained adjacency inverse occurrence differs");text=text.Replace(adjacencyAfter1,adjacencyBefore1);
                Require(BytesHash(Encoding.UTF8.GetBytes(text))=="a4406ec8bc0aec703dc383c8f35e57f052dd0122c203744fc9f7825c302da09f","retained adjacency whole inverse differs");
            }
            if(BytesHash(Encoding.UTF8.GetBytes(text))=="a4406ec8bc0aec703dc383c8f35e57f052dd0122c203744fc9f7825c302da09f")
            {
                const string componentAfter2="                if(!part.surfaceOnly&&shape.openRanges.Any(range=>range.Overlaps(bounds)))return false;";
                const string componentBefore2="                if(!part.surfaceOnly&&!shape.closed)return false;";
                Require(text.IndexOf(componentAfter2,StringComparison.Ordinal)>=0&&text.IndexOf(componentAfter2,StringComparison.Ordinal)==text.LastIndexOf(componentAfter2,StringComparison.Ordinal),"retained component guard inverse occurrence differs");text=text.Replace(componentAfter2,componentBefore2);
                const string componentAfter1="                foreach(var pair in edges.Values)for(int i=1;i<pair.Count;i++)roots[Root(pair[0].triangle)]=Root(pair[i].triangle);\n                var unresolved=new HashSet<int>(edges.Values.Where(e=>e.Count!=2||e[0].direction!=-e[1].direction).SelectMany(e=>e.Select(t=>Root(t.triangle))));\n                var components=active.GroupBy(Root).Select(g=>g.ToArray()).ToArray();\n                shells=components.Where(g=>!unresolved.Contains(Root(g[0]))).ToArray();\n                openRanges=components.Where(g=>unresolved.Contains(Root(g[0]))).Select(g=>new NativeRange(g.SelectMany(Triangle))).ToArray();";
                const string componentBefore1="                if(closed)foreach(var pair in edges.Values)roots[Root(pair[0].triangle)]=Root(pair[1].triangle);\n                shells=closed?active.GroupBy(Root).Select(g=>g.ToArray()).ToArray():Array.Empty<int[]>();";
                Require(text.IndexOf(componentAfter1,StringComparison.Ordinal)>=0&&text.IndexOf(componentAfter1,StringComparison.Ordinal)==text.LastIndexOf(componentAfter1,StringComparison.Ordinal),"retained component guard inverse occurrence differs");text=text.Replace(componentAfter1,componentBefore1);
                const string componentAfter0="            internal readonly int[][] shells;\r\n            internal readonly NativeRange[] openRanges;";
                const string componentBefore0="            internal readonly int[][] shells;";
                Require(text.IndexOf(componentAfter0,StringComparison.Ordinal)>=0&&text.IndexOf(componentAfter0,StringComparison.Ordinal)==text.LastIndexOf(componentAfter0,StringComparison.Ordinal),"retained component guard inverse occurrence differs");text=text.Replace(componentAfter0,componentBefore0);
                Require(BytesHash(Encoding.UTF8.GetBytes(text))=="e0fcf81e7f766f6a81da54474da8d9ea39c74af0379baf1af0c1250622abb654","retained component guard changed unrelated producer source");
            }
            Require(text.IndexOf(changed,StringComparison.Ordinal)>=0&&text.IndexOf(changed,StringComparison.Ordinal)==text.LastIndexOf(changed,StringComparison.Ordinal)&&BytesHash(Encoding.UTF8.GetBytes(text.Replace(changed,old)))==previousHash,"retained generator changed beyond guarded degenerate-normal fallback");
        }
        private static MeshData AdoptRetainedAuthority(JObject request,JObject product,RoaSectorSurface.Profile p,MeshData original,ref ResourceBinding index,ref AcceptanceManifest manifest,Mesh before,Mesh after,Mesh render,string output)
        {
            MeshData full;using(var stream=File.OpenText(BoundFile(request,product["editorAudit"] as JObject)))using(var reader=new JsonTextReader(stream))full=JsonSerializer.CreateDefault().Deserialize<MeshData>(reader);
            Require(full!=null&&full.geometryHash==original.geometryHash&&GeometryHash(full)==original.geometryHash,"original accepted full audit graph changed");
            var oldCompact=RoaSolvedDryRoadRetainingProducer.CompactDeliveryHeader(full,original.renderMeshHash);Require(oldCompact.compactHeaderHash==original.compactHeaderHash&&oldCompact.bakedPieceCount==original.bakedPieceCount,"original audit-to-compact identity differs");
            string oldGround=full.sourceGroundHash,oldProfile=full.sourceProfileHash,oldGeometry=full.geometryHash;full.sourceGroundHash=p.groundLattice.geometryHash;full.sourceProfileHash=p.groundLattice.profileGeometryHash;full.geometryHash=GeometryHash(full);
            var current=RoaSolvedDryRoadRetainingProducer.CompactDeliveryHeader(full,original.renderMeshHash);var originalAudit=product["editorAudit"].DeepClone();var currentAudit=WriteAuditExternal(output,p.zoneId,full);MeshData roundtrip;using(var stream=File.OpenText(currentAudit.Value<string>("file")))using(var reader=new JsonTextReader(stream))roundtrip=JsonSerializer.CreateDefault().Deserialize<MeshData>(reader);Require(roundtrip.geometryHash==current.geometryHash&&GeometryHash(roundtrip)==current.geometryHash&&RoaSolvedDryRoadRetainingProducer.CompactDeliveryHeader(roundtrip,original.renderMeshHash).compactHeaderHash==current.compactHeaderHash,"metadata-only current audit failed original serialization hash roundtrip");roundtrip=null;full.sourceGroundHash=oldGround;full.sourceProfileHash=oldProfile;full.geometryHash=oldGeometry;Require(GeometryHash(full)==oldGeometry,"metadata adoption altered the original numeric graph");full=null;
            var accepted=JsonUtility.FromJson<AcceptedGeometry>(JsonUtility.ToJson(manifest.entries.Single(x=>x.ownerZoneId==p.zoneId&&x.id==p.dryRoadCutRetaining.id)));accepted.sourceGroundHash=current.sourceGroundHash;accepted.sourceProfileHash=current.sourceProfileHash;accepted.acceptedGeometryHash=current.geometryHash;accepted.acceptedCompactHeaderHash=current.compactHeaderHash;accepted.acceptanceHash=AcceptanceHash(accepted);
            string acceptanceKey=AcceptanceResourceKey(p,current.compactHeaderHash),path="Assets/Resources/"+acceptanceKey+".json";var existing=AssetDatabase.LoadAssetAtPath<TextAsset>(path);
            if(existing==null){var save=typeof(RoaSolvedDryRoadRetainingProducer).GetMethod("SaveAccepted",System.Reflection.BindingFlags.Static|System.Reflection.BindingFlags.NonPublic);Require(save!=null,"original immutable acceptance publisher absent");manifest=(AcceptanceManifest)save.Invoke(null,new object[]{accepted,index.nativeCaptureManifestSHA256,path});}
            else{manifest=JsonUtility.FromJson<AcceptanceManifest>(existing.text);Require(manifest!=null&&manifest.nativeCaptureManifestSHA256==index.nativeCaptureManifestSHA256&&manifest.entries?.Length==1&&manifest.entries[0].acceptanceHash==accepted.acceptanceHash,"existing metadata successor acceptance differs");}
            var persisted=AssetDatabase.LoadAssetAtPath<TextAsset>(path);Require(persisted!=null&&manifest.nativeCaptureManifestSHA256==original.afterCaptureSHA256,"metadata successor capture was retagged");
            index.sourceGroundHash=current.sourceGroundHash;index.sourceProfileHash=current.sourceProfileHash;index.acceptedGeometryHash=current.geometryHash;index.acceptanceResourceKey=acceptanceKey;index.acceptanceSHA256=BytesHash(persisted.bytes);
            ValidateBaked(p,p.dryRoadCutRetaining,current,before.vertices,before.triangles,after.vertices,after.triangles,manifest,render);
            var evidence=new JObject{["schema"]="roa.actualRetainedNativeAuthorityMetadataAdoption.v1",["kind"]="AUTHORITY_HEADERS_ONLY_ORIGINAL_V11_ACCEPTED_NUMERIC_GRAPH",["ownerZoneId"]=p.zoneId,["authorityProof"]=request["nativeAuthorityMetadataSuccessor"].DeepClone(),["originalEditorAudit"]=originalAudit,["currentEditorAudit"]=currentAudit.DeepClone(),["originalGeometryHash"]=original.geometryHash,["currentGeometryHash"]=current.geometryHash,["originalCompactHeaderHash"]=original.compactHeaderHash,["currentCompactHeaderHash"]=current.compactHeaderHash,["originalSourceGroundHash"]=original.sourceGroundHash,["currentSourceGroundHash"]=current.sourceGroundHash,["originalSourceProfileHash"]=original.sourceProfileHash,["currentSourceProfileHash"]=current.sourceProfileHash,["originalAfterCaptureSHA256"]=original.afterCaptureSHA256,["numericGraphAndAllPhysicalOperandsLiteral"]=true,["originalFullGraphHashVerified"]=true,["currentFullGraphHashComputed"]=true,["originalRuntimeValidationRetained"]=true,["currentOriginalValidateBakedPassed"]=true,["newGeneratorExecuted"]=false,["newFullRuntimeExecuted"]=false};
            string evidenceFile=Path.Combine(Path.GetDirectoryName(output),"native-retaining-authority-adoption-"+p.zoneId+".json");WriteNewExternal(evidenceFile,evidence);product["retainedMetadataAuthorityAdoption"]=new JObject{["file"]=evidenceFile,["sha256"]=FileHash(evidenceFile)};var compact=JObject.Parse(JsonUtility.ToJson(current));compact.Remove("pieces");compact.Remove("surfaceDressing");compact.Remove("toeBeams");product["mesh"]=compact;product["editorAudit"]=currentAudit;CollectDeriveGarbage();return current;
        }

        private static void Execute()
        {
            string requestFile=Environment.GetEnvironmentVariable("ROA_DRY_ROAD_STAGE_REQUEST"),output=Environment.GetEnvironmentVariable("ROA_DRY_ROAD_STAGE_OUT"),preview=Environment.GetEnvironmentVariable("ROA_SURFACE_PREVIEW_INPUT");Require(!string.IsNullOrEmpty(requestFile)&&!string.IsNullOrEmpty(output)&&!string.IsNullOrEmpty(preview),"explicit request, output and preview required");
            string requestHash=FileHash(requestFile);var request=JObject.Parse(File.ReadAllText(requestFile));Require(request.Value<string>("schema")==RequestSchema,"unknown native dry-road request");Bindings(request);
            Require(Path.GetFullPath(request.Value<string>("projectPath"))==Path.GetFullPath(Path.Combine(Application.dataPath,"..")),"native stage project differs from approved request");string phase=request.Value<string>("phase");Require(phase=="before"||phase=="derive","unknown native dry-road phase");Require(BoundFile(request,request["catalog"] as JObject)==Path.GetFullPath(preview),"native profile cache differs from bound preview");
            if(phase=="derive")LogDeriveMemory("entry");
            var catalog=phase=="derive"?ReadDeriveCatalogMetadata(preview):JObject.Parse(File.ReadAllText(preview));Require((catalog["profiles"] as JArray)?.Count==197,"full197 profile context required");var all=RoaSectorSurface.AllProfiles.ToDictionary(p=>p.zoneId,StringComparer.Ordinal);Require(all.Count==197,"native full-catalogue profile cache absent");var relief=Resources.Load<RoaGlobalMapRelief>(RoaGlobalMapRelief.ResourceKey);MatchField(catalog["relief"] as JObject,relief);
            if(phase=="derive"){CollectDeriveGarbage();LogDeriveMemory("typed-profiles-ready");}
            JObject beforeExport=null;string beforeFile=null;
            if(phase=="derive")
            {
                beforeFile=BoundFile(request,request["beforeNative"] as JObject);beforeExport=JObject.Parse(File.ReadAllText(beforeFile));Require(beforeExport.Value<string>("schema")=="roa.dryRoadNativeBefore.v1"&&beforeExport.Value<bool>("actualNativeMeshGenerated")&&beforeExport.Value<string>("requestSHA256")==request.Value<string>("beforeRequestSHA256"),"BEFORE is not the bound actual native phase");
                LogDeriveMemory("before-document-validated");
            }
            var owners=request["owners"] as JArray;Require(owners?.Count>0,"no native dry-road owners");
            JObject plannedAfter=phase=="before"?JObject.Parse(File.ReadAllText(BoundFile(request,request["plannedAfterCatalog"] as JObject))):catalog;
            Require((plannedAfter["profiles"] as JArray)?.Count==197,"full197 planned AFTER owner context required");MatchField(plannedAfter["relief"] as JObject,relief);
            var required=((JArray)plannedAfter["profiles"]).OfType<JObject>().Where(q=>!string.IsNullOrEmpty(q["dryRoadCutRetaining"]?.Value<string>("id"))).Select(q=>q.Value<string>("zoneId")).OrderBy(x=>x,StringComparer.Ordinal).ToArray();
            Require(owners.OfType<JObject>().Select(o=>o.Value<string>("zoneId")).OrderBy(x=>x,StringComparer.Ordinal).SequenceEqual(required),"native dry-road required owner union differs");
            bool retainedPrior=owners.OfType<JObject>().Any(o=>o["retainedNativeProduct"]!=null);
            if(retainedPrior)Require(phase=="derive"&&owners.Count==3&&owners.OfType<JObject>().Where(o=>o["retainedNativeProduct"]!=null).Select(o=>o.Value<string>("zoneId")).OrderBy(x=>x,StringComparer.Ordinal).SequenceEqual(new[]{"z_10_07","z_14_10"})&&owners.OfType<JObject>().Single(o=>o.Value<string>("zoneId")=="z_15_10")["retainedNativeProduct"]==null,"finite V11 retained owner union differs");
            if(phase=="derive"){catalog.RemoveAll();catalog=null;plannedAfter=null;CollectDeriveGarbage();LogDeriveMemory("metadata-released");}
            var seen=new HashSet<string>();var meshes=new Dictionary<string,Mesh>();var waters=new Dictionary<string,Mesh>();var captured=new JArray();
            try
            {
                foreach(JObject owner in owners)
                {
                    string id=owner.Value<string>("zoneId");all.TryGetValue(id,out var p);Require(seen.Add(id)&&p!=null&&!p.legacyDam&&p.locationId==owner.Value<string>("locationId"),"missing/duplicate/legacy native owner");
                    if(phase=="before")Require(!HasRecipe(p)&&!(p.corridors??Array.Empty<RoaSectorSurface.Corridor>()).Any(c=>c.id==owner.Value<string>("excludedCorridorId")),"BEFORE still contains the target closed-street treatment");
                    else Require(HasRecipe(p)&&p.hasGroundLattice&&p.groundLattice!=null&&p.dryRoadCutRetaining.id==owner.Value<string>("recipeId"),"actual final cached owner/recipe missing");
                    var mesh=BuildActualGround(p,relief);meshes.Add(id,mesh);captured.Add(new JObject{["zoneId"]=id,["locationId"]=p.locationId,["ground"]=Export(mesh)});
                    if(phase=="derive")waters.Add(id,p.waterIndices?.Length>0?RoaSectorWaterMesh.Build(p,mesh.vertices,p.terrainSegments==256?256:128,p.surfacePatches?.Length>0?mesh.triangles:null):new Mesh{name="DryRoadExplicitEmptyWater_"+id});
                    if(phase=="derive")CollectDeriveGarbage();
                }
                var capture=new JObject{["schema"]=phase=="before"?"roa.dryRoadNativeBefore.v1":"roa.dryRoadNativeAfter.v1",["requestSHA256"]=requestHash,["actualNativeMeshGenerated"]=true,["sourceCatalogSHA256"]=FileHash(preview),["bindings"]=request["bindings"].DeepClone(),["owners"]=captured};
                if(phase=="before"){Bindings(request);WriteNewExternal(output,capture);Debug.Log("[DRY ROAD NATIVE] BEFORE exported "+owners.Count+" real indexed owner meshes");return;}
                string afterOutput=request.Value<string>("afterNativeOutput");Require(!string.IsNullOrEmpty(afterOutput),"separate immutable AFTER capture output required");Bindings(request);CollectDeriveGarbage();WriteNewExternal(afterOutput,capture);string afterHash=FileHash(afterOutput),beforeHash=FileHash(beforeFile);
                capture.RemoveAll();captured.Clear();capture=null;captured=null;CollectDeriveGarbage();
                var derived=new JArray();
                foreach(JObject owner in owners)
                {
                    string id=owner.Value<string>("zoneId");var prior=((JArray)beforeExport["owners"]).OfType<JObject>().Single(r=>r.Value<string>("zoneId")==id);
                    if(owner["retainedNativeProduct"]!=null)derived.Add(RetainV11Owner(request,owner,all[id],meshes[id],waters[id],prior,output));
                    else{var row=DeriveOwner(request,owner,all[id],meshes[id],waters[id],prior,beforeHash,afterHash,output);if(retainedPrior)row["retainedNativeOrigin"]=new JObject{["kind"]="FRESH_CURRENT_INVOCATION",["newGeneratorExecuted"]=true,["sameInvocationValidatedResultReused"]=true,["afterCaptureSHA256"]=afterHash};derived.Add(row);}
                    CollectDeriveGarbage();
                }
                Bindings(request);Require(FileHash(requestFile)==requestHash,"native request changed during derivation");WriteNewExternal(output,new JObject{["schema"]="roa.dryRoadNativeDerived.v1",["requestSHA256"]=requestHash,["beforeNativeSHA256"]=beforeHash,["afterNativeSHA256"]=afterHash,["actualNativeMeshGenerated"]=true,["independentReplayAccepted"]=true,["independentReplayKind"]=retainedPrior?"prior-accepted-baked-resources-plus-fresh-serialized-runtime":"serialized-data-runtime-behavior",["secondGeneratorReplayExecuted"]=false,["sameInvocationValidatedResultReused"]=!retainedPrior,["allOwnersGeneratedThisInvocation"]=!retainedPrior,["retainedPriorNativeOwners"]=retainedPrior?new JArray("z_14_10","z_10_07"):new JArray(),["resourcesPublished"]=true,["savedWorldScenesAccepted"]=false,["owners"]=derived});Debug.Log("[DRY ROAD NATIVE] derived and independently accepted "+owners.Count+" actual dry-road native owners; scene proof pending");
            }
            finally{foreach(var m in meshes.Values.Concat(waters.Values))if(m!=null)Object.DestroyImmediate(m);}
        }
    }
}
#endif
