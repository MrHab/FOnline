#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Security.Cryptography;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using RealmOfAshes.World;
using Object=UnityEngine.Object;
namespace RealmOfAshes.EditorTools
{
    // Measurement of the existing public runtime composition. No saved scene or source writes.
    public static class RoaLayeredRailGroundCapture
    {
        static void Need(bool ok,string message){if(!ok)throw new InvalidOperationException(message);}
        static string Full(string f)=>Path.GetFullPath(f);
        static string Hash(string f){using(var input=File.OpenRead(f))using(var h=SHA256.Create())return BitConverter.ToString(h.ComputeHash(input)).Replace("-","").ToLowerInvariant();}
        static bool Finite(float f)=>!float.IsNaN(f)&&!float.IsInfinity(f);
        static JArray Bits(IEnumerable<float> values){var a=new JArray();foreach(float f in values){Need(Finite(f),"nonfinite actual geometry");a.Add((long)unchecked((uint)BitConverter.SingleToInt32Bits(f)));}return a;}
        static JObject MeshData(Mesh mesh){Need(mesh!=null&&mesh.isReadable,"actual readable mesh required");var v=mesh.vertices;var ids=mesh.triangles;Need(ids.Length%3==0&&ids.All(i=>i>=0&&i<v.Length),"invalid actual topology");return new JObject{["name"]=mesh.name,["vertexBits"]=Bits(v.SelectMany(p=>new[]{p.x,p.y,p.z})),["indices"]=JArray.FromObject(ids),["submeshIndices"]=new JArray(Enumerable.Range(0,mesh.subMeshCount).Select(s=>JArray.FromObject(mesh.GetIndices(s)))),["vertices"]=v.Length,["triangles"]=ids.Length/3};}
        static RoaGlobalMapRelief nativePacketReliefAnchor;
        static void UnloadUnusedNativePacketAssets(RoaGlobalMapRelief relief)
        {
            Need(relief!=null&&nativePacketReliefAnchor==null,"native packet relief lifetime scope differs");nativePacketReliefAnchor=relief;
            try{EditorUtility.UnloadUnusedAssetsImmediate(true);GC.Collect();GC.WaitForPendingFinalizers();GC.Collect();Need(nativePacketReliefAnchor==relief&&relief!=null,"actual native relief unloaded");}
            finally{nativePacketReliefAnchor=null;}
        }
        static JObject MeshPacketReference(Mesh mesh,Dictionary<string,Mesh> meshes)
        {
            Need(mesh!=null&&mesh.isReadable,"actual readable mesh required");string id=mesh.GetEntityId().ToString();if(meshes.TryGetValue(id,out Mesh known))Need(known==mesh,"native packet mesh handle changed");else meshes.Add(id,mesh);return new JObject{["_roaNativeMeshPacketHandle"]=id};
        }
        static void WriteActualMeshPacketData(JsonTextWriter writer,Mesh mesh)
        {
            Need(mesh!=null&&mesh.isReadable,"actual readable mesh required");var vertices=mesh.vertices;var indices=mesh.triangles;Need(indices.Length%3==0&&indices.All(i=>i>=0&&i<vertices.Length),"invalid actual topology");
            writer.WriteStartObject();writer.WritePropertyName("name");writer.WriteValue(mesh.name);writer.WritePropertyName("vertexBits");writer.WriteStartArray();foreach(var point in vertices){foreach(float value in new[]{point.x,point.y,point.z}){Need(Finite(value),"nonfinite actual geometry");writer.WriteValue((long)unchecked((uint)BitConverter.SingleToInt32Bits(value)));}}writer.WriteEndArray();
            writer.WritePropertyName("indices");writer.WriteStartArray();foreach(int index in indices)writer.WriteValue(index);writer.WriteEndArray();writer.WritePropertyName("submeshIndices");writer.WriteStartArray();for(int s=0;s<mesh.subMeshCount;s++){writer.WriteStartArray();foreach(int index in mesh.GetIndices(s))writer.WriteValue(index);writer.WriteEndArray();}writer.WriteEndArray();writer.WritePropertyName("vertices");writer.WriteValue(vertices.Length);writer.WritePropertyName("triangles");writer.WriteValue(indices.Length/3);writer.WriteEndObject();
        }
        static void WriteNativePacketToken(JsonTextWriter writer,JToken token,Dictionary<string,Mesh> meshes)
        {
            if(token is JObject obj){if(obj.Count==1&&obj.TryGetValue("_roaNativeMeshPacketHandle",out JToken id)){Need(id.Type==JTokenType.String&&meshes.TryGetValue(id.Value<string>(),out Mesh actual),"native packet mesh handle absent");WriteActualMeshPacketData(writer,meshes[id.Value<string>()]);return;}writer.WriteStartObject();foreach(var property in obj.Properties()){writer.WritePropertyName(property.Name);WriteNativePacketToken(writer,property.Value,meshes);}writer.WriteEndObject();}
            else if(token is JArray array){writer.WriteStartArray();foreach(var value in array)WriteNativePacketToken(writer,value,meshes);writer.WriteEndArray();}else token.WriteTo(writer);
        }
        static JArray Frame(Transform t){var m=t.localToWorldMatrix;return Bits(Enumerable.Range(0,16).Select(i=>m[i/4,i%4]));}
        static string Relative(Transform t,Transform root){if(t==root)return ".";var parts=new List<string>();for(var p=t;p!=root;p=p.parent){Need(p!=null,"object outside transient capture root");parts.Add(p.GetSiblingIndex()+":"+p.name);}parts.Reverse();return string.Join("/",parts);}
        static JObject Pose(Transform t)=>new JObject{["localToOwnerMatrixBits"]=Frame(t),["coordinateFrame"]="owner-native"};
        static void Check(JObject request){foreach(JObject b in (JArray)request["bindings"])Need(Hash(b.Value<string>("file"))==b.Value<string>("sha256"),"bound native input changed "+b.Value<string>("file"));}
        // Outdoor capture authenticates every input in full at entry and completion.
        // Between owners only immutable invocation-local file epochs are compared;
        // actual used renderer resources and the request itself retain their fresh hashes.
        static string InputEpoch(string file)
        {
            var info=new FileInfo(Full(file));Need(info.Exists,"missing bound native input "+file);
            return info.Length.ToString(System.Globalization.CultureInfo.InvariantCulture)+":"+info.LastWriteTimeUtc.Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        static Dictionary<string,string> CheckAndFreezeInputs(JObject request)
        {
            var frozen=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            foreach(JObject binding in (JArray)request["bindings"])
            {
                string file=Full(binding.Value<string>("file")),before=InputEpoch(file);
                Need(!frozen.ContainsKey(file),"duplicate bound native input "+file);
                Need(Hash(file)==binding.Value<string>("sha256"),"bound native input changed "+file);
                Need(InputEpoch(file)==before,"bound native input changed while hashing "+file);frozen.Add(file,before);
            }
            return frozen;
        }
        static void CheckFrozenInputs(JObject request,Dictionary<string,string> frozen)
        {
            Need(frozen!=null&&frozen.Count==((JArray)request["bindings"]).Count,"incomplete frozen native input epochs");
            foreach(JObject binding in (JArray)request["bindings"])
            {
                string file=Full(binding.Value<string>("file"));Need(frozen.TryGetValue(file,out string expected)&&InputEpoch(file)==expected,"bound native input epoch changed "+file);
            }
        }
        // Presence follows the unchanged runtime generator's clipped XZ footprints.
        // Y and all Height calls affect vertices, not whether Geometry.Triangle emits indices.
        static JObject SourceRailLayerRequirements(RoaSectorSurface.Profile p)
        {
            bool formation=false,lining=false,portals=false,gates=false;
            var segments=new HashSet<string>();var stations=new HashSet<int>();
            bool Triangle(Vector3 a,Vector3 b,Vector3 c)
            {
                var polygon=new List<Vector3>{a,b,c};
                foreach(var plane in new[]{(axis:0,value:-p.width/2,less:false),(axis:0,value:p.width/2,less:true),(axis:2,value:-p.depth/2,less:false),(axis:2,value:p.depth/2,less:true)})
                {
                    var clipped=new List<Vector3>();for(int i=0;i<polygon.Count;i++)
                    {
                        Vector3 u=polygon[i],v=polygon[(i+1)%polygon.Count];bool first=plane.less?u[plane.axis]<=plane.value:u[plane.axis]>=plane.value,second=plane.less?v[plane.axis]<=plane.value:v[plane.axis]>=plane.value;
                        if(first)clipped.Add(u);if(first!=second)clipped.Add(Vector3.Lerp(u,v,(plane.value-u[plane.axis])/(v[plane.axis]-u[plane.axis])));
                    }
                    polygon=clipped;
                }
                return polygon.Count>=3; // Closed tangencies/degenerate vertices match Geometry.Triangle exactly.
            }
            bool Quad(Vector3 a,Vector3 b,Vector3 c,Vector3 d)=>Triangle(a,b,c)||Triangle(a,c,d);
            bool Slab(Vector3 a,Vector3 b,Vector3 sideA,Vector3 sideB,float half)
            {
                Vector3 al=a-sideA*half,ar=a+sideA*half,bl=b-sideB*half,br=b+sideB*half;
                return Quad(ar,br,bl,al)||Quad(al,bl,br,ar)||Quad(al,bl,bl,al)||Quad(br,ar,ar,br);
            }
            bool Box(Vector3 centre,Vector3 side,float halfLength,float halfWidth)
            {
                Vector3 along=new Vector3(side.z,0,-side.x),a=centre-along*halfLength,b=centre+along*halfLength;
                Vector3 al=a-side*halfWidth,ar=a+side*halfWidth,bl=b-side*halfWidth,br=b+side*halfWidth;
                return Slab(a,b,side,side,halfWidth)||Quad(al,ar,ar,al)||Quad(bl,br,br,bl);
            }
            Vector3 Side(RoaSectorSurface.RailPoint[] points,int i)
            {var a=points[Mathf.Max(0,i-1)];var b=points[Mathf.Min(points.Length-1,i+1)];return new Vector3(-(b.z-a.z),0,b.x-a.x).normalized;}
            float ArchX(float t,float half)=>-(half+.85f)*Mathf.Cos(t*Mathf.PI);
            bool Portal(RoaSectorSurface.RailInfrastructure route,int index)
            {
                var point=route.points[index];Vector3 side=Side(route.points,index);
                for(int j=0;j<16;j++)
                {
                    Vector3 a=point.Vector+side*ArchX(j/(float)16,route.halfWidth),b=point.Vector+side*ArchX((j+1)/(float)16,route.halfWidth);
                    if(Quad(a,b,b,a)||Quad(b,a,a,b))return true;
                }
                foreach(float sign in new[]{-1f,1f})
                {
                    float width=Mathf.Max(route.halfWidth+5,point.earthworkHalfWidth+point.earthworkBlend+Mathf.Sqrt(2)*p.width/(p.terrainSegments==256?256:128)+2);
                    int sections=Mathf.CeilToInt(width-route.halfWidth-.85f);
                    for(int j=0;j<sections;j++)
                    {
                        float u=Mathf.Lerp(route.halfWidth+.85f,width,j/(float)sections),v=Mathf.Lerp(route.halfWidth+.85f,width,(j+1)/(float)sections);
                        Vector3 a=point.Vector+side*(sign*u),b=point.Vector+side*(sign*v);if(Quad(a,b,b,a)||Quad(b,a,a,b))return true;
                    }
                }
                return false;
            }
            foreach(var route in (p.railInfrastructure??Array.Empty<RoaSectorSurface.RailInfrastructure>()).OrderBy(r=>r.foreign).ThenBy(r=>r.id,StringComparer.Ordinal))
            {
                if(route.points==null||route.points.Length<2)continue;
                for(int i=1;i<route.points.Length;i++)
                {
                    var a=route.points[i-1];var b=route.points[i];string Key(RoaSectorSurface.RailPoint v)=>Mathf.RoundToInt(v.x*10000)+","+Mathf.RoundToInt(v.z*10000)+","+Mathf.RoundToInt(v.h*10000);
                    string ka=Key(a),kb=Key(b),key=StringComparer.Ordinal.Compare(ka,kb)<0?ka+"/"+kb:kb+"/"+ka;if(!segments.Add(key))continue;
                    Vector3 sa=Side(route.points,i-1),sb=Side(route.points,i);bool tunnel=a.kind=="tunnel"||b.kind=="tunnel";
                    formation|=Slab(a.Vector,b.Vector,sa,sb,route.halfWidth+(tunnel?.85f:0));
                    if(tunnel)
                    {
                        for(int j=0;j<16;j++){float u=ArchX(j/(float)16,route.halfWidth),v=ArchX((j+1)/(float)16,route.halfWidth);lining|=Quad(a.Vector+sa*u,b.Vector+sb*u,b.Vector+sb*v,a.Vector+sa*v);}
                        foreach(float sign in new[]{-1f,1f}){Vector3 pa=a.Vector+sa*((route.halfWidth+.85f)*sign),pb=b.Vector+sb*((route.halfWidth+.85f)*sign);lining|=sign<0?Quad(pa,pb,pb,pa):Quad(pb,pa,pa,pb);}
                    }
                }
                foreach(var span in route.spans??Array.Empty<RoaSectorSurface.RailSpan>())
                {
                    if(span.kind!="tunnel")continue;
                    if(span.portalStart&&stations.Add(Mathf.RoundToInt(route.points[span.fromIndex].alongMetres*100)))portals|=Portal(route,span.fromIndex);
                    if(span.portalEnd&&stations.Add(Mathf.RoundToInt(route.points[span.toIndex].alongMetres*100)))portals|=Portal(route,span.toIndex);
                }
            }
            foreach(var gate in (p.railInfrastructure!=null&&p.railInfrastructure.Length>0?p.railBarriers:null)??Array.Empty<RoaSectorSurface.RailStructure>())
            {
                Vector3 side=new Vector3(-Mathf.Sin(gate.rotationY),0,Mathf.Cos(gate.rotationY)),centre=new Vector3(gate.x,0,gate.z);float half=gate.halfWidth-.12f;int count=Mathf.CeilToInt(half*2/.28f);Need(count>0,"invalid source rail gate width");
                for(int i=0;i<=count;i++)
                {
                    float u=Mathf.Lerp(-half,half,i/(float)count);gates|=Box(centre+side*u,side,gate.halfLength,i==0||i==count?.12f:.045f);
                    if(i==count)continue;float v=Mathf.Lerp(-half,half,(i+1)/(float)count);Vector3 along=new Vector3(side.z,0,-side.x);gates|=Slab(centre+side*u,centre+side*v,along,along,gate.halfLength);
                }
            }
            return new JObject{{"schema","roa.sourceDerivedClippedRailLayerRequirements.v1"},{"width",p.width},{"depth",p.depth},{"FreightFormationCollider",formation},{"FreightTunnelLining",lining},{"FreightTunnelPortals",portals},{"FreightLockedServiceGates",gates}};
        }
        // Keep only the relief token. The full197-profile source is still decoded by the public operator.
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        static void AssertSourceRelief(string file,RoaGlobalMapRelief relief)
        {
            JObject token=null;bool found=false;
            using(var text=File.OpenText(file))using(var reader=new JsonTextReader(text))
            {
                Need(reader.Read()&&reader.TokenType==JsonToken.StartObject,"actual source catalog object required");
                while(reader.Read())
                {
                    if(reader.TokenType==JsonToken.EndObject&&reader.Depth==0)break;
                    Need(reader.TokenType==JsonToken.PropertyName&&reader.Depth==1,"malformed source catalog property");
                    string key=(string)reader.Value;Need(reader.Read(),"missing source catalog value");
                    if(key=="relief")
                    {
                        Need(!found&&reader.TokenType==JsonToken.StartObject,"unique actual relief object required");
                        found=true;token=JObject.Load(reader,new JsonLoadSettings{DuplicatePropertyNameHandling=DuplicatePropertyNameHandling.Error});
                    }
                    else reader.Skip();
                }
                Need(found&&reader.TokenType==JsonToken.EndObject&&reader.Depth==0&&!reader.Read(),"complete source catalog/relief required");
            }
            RoaSolvedDryRoadRetainingNativeStage.AssertActualRelief(token,relief);
        }
        static JObject BoundDocument(JObject request,JObject binding)
        {
            Need(binding!=null,"bound prior document required");string file=Full(binding.Value<string>("file")),sha=binding.Value<string>("sha256");Need(((JArray)request["bindings"]).OfType<JObject>().Count(r=>Full(r.Value<string>("file"))==file&&r.Value<string>("sha256")==sha)==1&&Hash(file)==sha,"prior document not bound");return JObject.Parse(File.ReadAllText(file));
        }
        static JObject CaptureIdentity(string file)
        {
            var result=new JObject();var keys=new HashSet<string>{"schema","requestSHA256","sourceCatalog","zoneId","locationId","frame","actualPublicProjection","groundRenderColliderSameActualMesh","sceneSaved","projectWrites","earthAccepted","gradeAccepted","contactAccepted","worldAccepted"};var seen=new HashSet<string>();
            using(var text=File.OpenText(file))using(var reader=new JsonTextReader(text)){Need(reader.Read()&&reader.TokenType==JsonToken.StartObject,"prior capture object required");while(reader.Read()){if(reader.TokenType==JsonToken.EndObject&&reader.Depth==0)break;Need(reader.TokenType==JsonToken.PropertyName&&reader.Depth==1,"prior capture property required");string key=(string)reader.Value;Need(seen.Add(key)&&reader.Read(),"duplicate/missing prior capture field");if(keys.Contains(key))result[key]=JToken.ReadFrom(reader);else reader.Skip();}Need(reader.TokenType==JsonToken.EndObject&&!reader.Read(),"prior capture incomplete");}Need(keys.All(k=>result[k]!=null),"prior identity incomplete");return result;
        }
        static bool RoaApocalypseVisualsRelative(Transform a,Transform aRoot,Transform b,Transform bRoot){var x=RealmOfAshes.Game.RoaApocalypseVisuals.ImportedPartMatrix(a,aRoot);var y=RealmOfAshes.Game.RoaApocalypseVisuals.ImportedPartMatrix(b,bRoot);for(int i=0;i<16;i++)if(x[i]!=y[i])return false;return true;}
        static bool HasNativeBankSource(RoaSectorSurface.Profile p)=>p.foundations.Any(f=>!f.foreign&&f.nativeRoot&&f.id=="urban_support_bank_ground");
        static GameObject NativeBankSourceContext(JObject request,RoaSectorSurface.Profile p,GameObject captureRoot,Renderer ground,out JObject proof,out string[] assets)
        {
            proof=null;assets=Array.Empty<string>();if(!HasNativeBankSource(p))return null;
            var inventory=BoundDocument(request,request["nativeBankContextInventory"] as JObject);
            Need(inventory.Value<string>("schema")=="roa.readOnlyNative66BankSourceContextInventory.v1"&&inventory.Value<int>("ownerCount")==6,"exact source-native bank inventory required");Need(JToken.DeepEquals(inventory["sourceCatalog"],request["sourceCatalog"]),"source-native bank catalogue differs");
            var entry=((JArray)inventory["owners"]).OfType<JObject>().Single(r=>r.Value<string>("zoneId")==p.zoneId&&r.Value<string>("locationId")==p.locationId);
            var sourceRequest=((JArray)request["nativeBankSourceContexts"]).OfType<JObject>().Single(r=>r.Value<string>("zoneId")==p.zoneId&&r.Value<string>("locationId")==p.locationId);
            var defRef=(JObject)sourceRequest["definition"];Need(Full(defRef.Value<string>("file"))==Full(entry["definition"].Value<string>("file"))&&defRef.Value<string>("sha256")==entry["definition"].Value<string>("SHA256"),"actual source-native bank definition differs");
            var definition=BoundDocument(request,defRef);Need(definition.Value<string>("id")==p.locationId,"source-native bank definition identity differs");var source=((JArray)definition["objects"]).OfType<JObject>().Single(r=>r.Value<string>("id")=="bank_ground");Need(JToken.DeepEquals(source,entry["sourceBankObject"])&&source.Value<string>("model")=="roadTile"&&source.Value<string>("collision")=="none"&&source.Value<bool>("nativeSupport"),"genuine authored native bank object required");
            string scenePath=Kromka.KromkaLocationSceneCatalog.ScenePath(p.locationId),sceneFile=Full(Path.Combine(Application.dataPath,"..",scenePath));var sceneRef=(JObject)sourceRequest["scene"];Need(Full(sceneRef.Value<string>("file"))==sceneFile&&sceneRef.Value<string>("sha256")==entry["scene"].Value<string>("SHA256"),"actual native bank scene differs");
            var bound=((JArray)request["bindings"]).OfType<JObject>().ToDictionary(r=>Full(r.Value<string>("file")),r=>r.Value<string>("sha256"),StringComparer.OrdinalIgnoreCase);foreach(string f in new[]{sceneFile,sceneFile+".meta"})Need(bound.TryGetValue(f,out string h)&&Hash(f)==h,"unbound actual native bank scene "+f);
            var captureScene=captureRoot.scene;GameObject context=null;var scene=UnityEditor.SceneManagement.EditorSceneManager.OpenScene(scenePath,UnityEditor.SceneManagement.OpenSceneMode.Additive);
            try
            {
                var locations=scene.GetRootGameObjects().SelectMany(r=>r.GetComponentsInChildren<RoaUnityLocationScene>(true)).ToArray();Need(locations.Length==1&&locations[0].LocationId==p.locationId,"actual native bank source scene identity differs");
                var banks=locations[0].GetComponentsInChildren<Kromka.Authoring.KromkaPlacedObjectAuthoring>(true).Where(m=>m.StableObjectId=="bank_ground"&&m.gameObject.activeInHierarchy).ToArray();Need(banks.Length==1&&banks[0].ServerArchetypeId=="roadTile"&&banks[0].GameplayTags.Contains("urban-bank"),"genuine saved native bank root absent");
                var sourceBank=banks[0];var parts=sourceBank.GetComponentsInChildren<MeshFilter>(true).Where(f=>f.sharedMesh!=null&&f.GetComponent<MeshRenderer>()?.enabled==true&&f.gameObject.activeInHierarchy).ToArray();Need(parts.Length==1&&AssetDatabase.Contains(parts[0].sharedMesh),"persistent actual native bank paving required");string meshAsset=AssetDatabase.GetAssetPath(parts[0].sharedMesh);Need(meshAsset.StartsWith("Assets/Art/Kromka/CityAppearances/",StringComparison.Ordinal)&&meshAsset.EndsWith("_Paving.asset",StringComparison.Ordinal),"actual native municipal paving source required");
                var sourceAssets=parts.Select(f=>AssetDatabase.GetAssetPath(f.sharedMesh)).Concat(sourceBank.GetComponentsInChildren<Renderer>(true).SelectMany(r=>r.sharedMaterials.Where(m=>m!=null).Select(AssetDatabase.GetAssetPath))).Where(f=>!string.IsNullOrEmpty(f)).Distinct().ToArray();assets=AssetDatabase.GetDependencies(sourceAssets,true).Concat(new[]{meshAsset}).Where(f=>f.StartsWith("Assets/",StringComparison.Ordinal)).Distinct().OrderBy(f=>f,StringComparer.Ordinal).ToArray();foreach(string asset in assets)foreach(string f in new[]{Full(Path.Combine(Application.dataPath,"..",asset)),Full(Path.Combine(Application.dataPath,"..",asset))+".meta"})Need(bound.TryGetValue(f,out string h)&&Hash(f)==h,"unbound actual native bank source dependency "+f);
                context=new GameObject("NativeBankSourceContext_"+p.zoneId);UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(context,captureScene);var location=context.AddComponent<RoaUnityLocationScene>();location.Configure(p.locationId,null,ground,true);
                var bank=Object.Instantiate(sourceBank.gameObject,context.transform,true);Need(JToken.DeepEquals(Frame(bank.transform),Frame(sourceBank.transform)),"native source bank clone frame differs");var sourcePose=Pose(bank.transform);location.RebuildIndex();RoaCanonicalSourceTransforms.Apply(location,definition);var cloned=bank.GetComponentsInChildren<MeshFilter>(true).Where(f=>f.sharedMesh!=null&&f.GetComponent<MeshRenderer>()?.enabled==true&&f.gameObject.activeInHierarchy).ToArray();Need(cloned.Length==1&&cloned[0].sharedMesh==parts[0].sharedMesh&&RoaApocalypseVisualsRelative(cloned[0].transform,bank.transform,parts[0].transform,sourceBank.transform),"actual saved bank mesh or relative native frame changed");
                Need(context.transform.position==Vector3.zero&&context.transform.rotation==Quaternion.identity&&context.transform.lossyScale==Vector3.one&&captureRoot.transform.position==Vector3.zero&&captureRoot.transform.rotation==Quaternion.identity&&captureRoot.transform.lossyScale==Vector3.one,"source/capture identity frames required");captureRoot.transform.SetParent(context.transform,false);Need(!bank.transform.IsChildOf(captureRoot.transform)&&ground.transform.root==context.transform,"native source context must remain outside terrain/rail packet scope");
                proof=new JObject{["schema"]="roa.originalNativeBankSourceCaptureContext.v1",["zoneId"]=p.zoneId,["locationId"]=p.locationId,["inventory"]=request["nativeBankContextInventory"].DeepClone(),["definition"]=defRef.DeepClone(),["scene"]=sceneRef.DeepClone(),["sourceObject"]=source.DeepClone(),["sourceConstructor"]="Object.Instantiate(actual saved native bank root)",["sourceCanonicalRestoration"]="RoaCanonicalSourceTransforms.Apply",["sourceSceneNativePose"]=sourcePose,["nativeSourceObjectPoseBeforeProjection"]=Pose(bank.transform),["sourceContextFrame"]=Pose(context.transform),["captureFrame"]=Pose(captureRoot.transform),["nativePavingAsset"]=meshAsset,["sourceContextScope"]="single-authored-bank-root-only",["canonicalModelOutsideTerrainRailInventory"]=true,["originalNativeBankSeatGuardRetained"]=true,["nativeMeshReconstructed"]=false,["sourceScaleChanged"]=false,["sceneSaved"]=false,["nativeAccepted"]=false};return context;
            }
            catch{if(context!=null)Object.DestroyImmediate(context);throw;}
            finally{Need(UnityEditor.SceneManagement.EditorSceneManager.CloseScene(scene,true),"close read-only native bank source scene failed");if(proof!=null)proof["sourceSceneClosedWithoutSave"]=true;}
        }
        static string RefSHA(JObject r)=>r.Value<string>("SHA256")??r.Value<string>("sha256");
        static JObject BoundRecordedDocument(JObject request,JObject reference)
        {Need(reference!=null,"recorded document reference absent");return BoundDocument(request,new JObject{["file"]=reference["file"],["sha256"]=RefSHA(reference)});}
        static JObject CompletedOriginalPrefix(JObject request,RoaSectorSurface.Profile[] profiles)
        {
            var binding=request["completedOriginalNative66Prefix"] as JObject;if(binding==null)return null;Need(RefSHA(binding)=="b94862f605728a22aa88c8f7be4200bf95446493ec56738ea84ab56cd97c27a6","exact completed nineteen-owner prefix required");var proof=BoundRecordedDocument(request,binding);
            Need(proof.Value<string>("schema")=="roa.completedOriginalNative66NineteenOwnerPrefix.v1"&&proof.Value<string>("status")=="ORIGINAL_NATIVE66_NINETEEN_PREFIX_COMPLETED_BANK_CONTEXT_PENDING"&&!proof.Value<bool>("wholeOriginalInvocationPassed")&&!proof.Value<bool>("native66Accepted")&&proof.Value<bool>("freshFullOriginalInputReadsetVerified")&&proof.Value<bool>("allCompletedOwnersHaveNoNativeBankGroundFooting")&&proof.Value<bool>("noPacketHeadersOrGeometryRewritten"),"genuine partial prefix role required");
            Need(Full(proof["currentCatalog"].Value<string>("file"))==Full(request["sourceCatalog"].Value<string>("file"))&&RefSHA((JObject)proof["currentCatalog"])==RefSHA((JObject)request["sourceCatalog"]),"completed prefix catalogue changed");Need(Hash(typeof(RoaSectorSurface).Assembly.Location)==proof["currentRuntimeAssembly"].Value<string>("SHA256"),"completed prefix runtime assembly changed");
            var prior=BoundRecordedDocument(request,(JObject)proof["previousRequest"]);var priorStatus=BoundRecordedDocument(request,(JObject)proof["previousStatus"]);var priorOwned=BoundRecordedDocument(request,(JObject)proof["previousOwnedRequest"]);var cleanup=BoundRecordedDocument(request,(JObject)proof["previousCleanup"]);Need(priorStatus.Value<string>("status")=="FAIL"&&priorStatus.Value<int>("exitCode")==1&&!priorStatus.Value<bool>("userProcessesStopped")&&JToken.DeepEquals(priorStatus["inputs"],priorOwned["inputBindings"]),"completed prefix failed aggregate custody differs");Need(cleanup.Value<bool>("allDeclaredToolFilesRemoved")&&cleanup.Value<bool>("original647SourcesLiteral")&&cleanup.Value<int>("original854ExitCode")==1&&cleanup["hostFailure"].Type==JTokenType.Null,"completed prefix cleanup differs");
            var owners=((JArray)proof["completedOwners"]).Values<string>().ToArray();var remaining=((JArray)proof["remainingOwners"]).Values<string>().ToArray();var scopes=((JArray)request["scopes"]).OfType<JObject>().ToArray();Need(owners.Length==19&&remaining.Length==47&&scopes.Select(s=>s.Value<string>("zoneId")).SequenceEqual(owners.Concat(remaining))&&((JArray)prior["scopes"]).OfType<JObject>().Select(s=>s.Value<string>("zoneId")).SequenceEqual(owners.Concat(remaining)),"exact original nineteen-owner prefix/order required");foreach(string id in owners)Need(!HasNativeBankSource(profiles.Single(p=>p.zoneId==id)),"completed prefix acquired native bank context");
            var app=BoundRecordedDocument(request,request["nativeBankSourceContextApplication"] as JObject);Need(app.Value<string>("schema")=="roa.actualNative66BankSourceContextApplication.v1"&&app.Value<string>("status")=="APPLIED_SOURCE_ONLY"&&app.Value<bool>("onlyEditorCaptureChanged")&&app.Value<bool>("runtimeGeometryProducerUnchanged")&&((JArray)app["rows"]).Count==1,"exact original-context Editor application required");var row=(JObject)app["rows"][0];Need(Full(row.Value<string>("target"))==Full(proof["capturedCaptureSource"].Value<string>("file"))&&row.Value<string>("beforeSHA256")==proof["capturedCaptureSource"].Value<string>("SHA256")&&Hash(row.Value<string>("backup"))==row.Value<string>("beforeSHA256")&&Hash(row.Value<string>("target"))==row.Value<string>("afterSHA256"),"completed prefix exact Editor source custody differs");
            var current=((JArray)request["bindings"]).OfType<JObject>().ToDictionary(r=>Full(r.Value<string>("file")),RefSHA,StringComparer.OrdinalIgnoreCase);foreach(JObject b in (JArray)proof["originalInputReadset"]){string file=Full(b.Value<string>("file")),sha=RefSHA(b);if(file==Full(row.Value<string>("target"))){Need(sha==row.Value<string>("beforeSHA256")&&current.TryGetValue(file,out string after)&&after==row.Value<string>("afterSHA256")&&current.TryGetValue(Full(row.Value<string>("backup")),out string before)&&before==sha,"completed prefix Editor before/after binding absent");}else Need(current.TryGetValue(file,out string actual)&&actual==sha,"completed prefix input changed "+file);}
            return proof;
        }
        static JObject ReuseCompletedOriginalPrefix(JObject request,JObject scope,RoaSectorSurface.Profile p,JObject proof)
        {
            Need(proof!=null&&!HasNativeBankSource(p),"source-native context cannot be inherited from empty prefix");var row=((JArray)proof["completedScopes"]).OfType<JObject>().Single(r=>r.Value<string>("zoneId")==p.zoneId&&r.Value<string>("locationId")==p.locationId);Need(!row.Value<bool>("hasNativeBankGroundFooting")&&!row.Value<bool>("rawPacketRewritten"),"completed source-free prefix row differs");var packet=(JObject)row["capture"];string file=Full(packet.Value<string>("file")),sha=RefSHA(packet);Need(Full(scope.Value<string>("output"))==file&&Hash(file)==sha,"completed prefix raw packet differs");var binding=((JArray)request["bindings"]).OfType<JObject>().Single(r=>Full(r.Value<string>("file"))==file);Need(RefSHA(binding)==sha,"completed packet not currently bound");var capture=CaptureIdentity(file);Need(capture.Value<string>("schema")=="roa.actualLayeredRailGroundCapture.v1"&&capture.Value<string>("zoneId")==p.zoneId&&capture.Value<string>("locationId")==p.locationId&&capture.Value<string>("requestSHA256")==proof["previousRequest"].Value<string>("SHA256")&&JToken.DeepEquals(capture["sourceCatalog"],request["sourceCatalog"])&&capture.Value<bool>("actualPublicProjection")&&capture.Value<bool>("groundRenderColliderSameActualMesh"),"completed prefix actual packet identity differs");foreach(string key in new[]{"sceneSaved","projectWrites","earthAccepted","gradeAccepted","contactAccepted","worldAccepted"})Need(!capture.Value<bool>(key),"completed prefix packet acceptance retagged");var frame=(JObject)capture["frame"];Need(frame.Properties().Select(x=>x.Name).OrderBy(x=>x,StringComparer.Ordinal).SequenceEqual(new[]{"width","depth","mapMinX","mapMinY","mapSpan","datum","gain"}.OrderBy(x=>x,StringComparer.Ordinal))&&((JObject)row["frame"]).Properties().Select(x=>x.Name).OrderBy(x=>x,StringComparer.Ordinal).SequenceEqual(frame.Properties().Select(x=>x.Name).OrderBy(x=>x,StringComparer.Ordinal))&&frame.Properties().All(x=>(x.Value.Type==JTokenType.Float||x.Value.Type==JTokenType.Integer)&&(row["frame"][x.Name].Type==JTokenType.Float||row["frame"][x.Name].Type==JTokenType.Integer)&&x.Value.Value<double>()==row["frame"].Value<double>(x.Name))&&(float)frame.Value<double>("width")==p.width&&(float)frame.Value<double>("depth")==p.depth&&(float)frame.Value<double>("mapMinX")==p.mapMinX&&(float)frame.Value<double>("mapMinY")==p.mapMinY&&(float)frame.Value<double>("mapSpan")==p.mapSpan&&(float)frame.Value<double>("datum")==p.datum&&(float)frame.Value<double>("gain")==p.gain,"completed prefix owner frame changed");
            return new JObject{["zoneId"]=p.zoneId,["locationId"]=p.locationId,["file"]=file,["sha256"]=sha,["request"]=new JObject{["file"]=proof["previousRequest"]["file"],["sha256"]=proof["previousRequest"]["SHA256"]},["retainedFromRawResourceStoppedInvocation"]=false,["retainedFromCompletedOriginalPrefix"]=true,["nativeAccepted"]=false};
        }
        static JObject ReuseCompletedOwner(JObject request,JObject scope,RoaSectorSurface.Profile p)
        {
            Need(request.Value<bool>("resumeCompletedNativeOwners")&&(p.zoneId=="z_05_10"||p.zoneId=="z_09_10"),"only actual completed05/09 may be retained");var binding=scope["priorCapture"] as JObject;Need(binding!=null,"exact prior capture ref required");string file=Full(binding.Value<string>("file")),sha=binding.Value<string>("sha256"),expected=p.zoneId=="z_05_10"?"27059710ac5f4aca32b748c8c05a614f955b77be73a7cd761fe3e19f66309b3a":"9d830e591297972e0227d2c76c0d0839da953ac5ac05d8ded0877b84df3278d6";Need(sha==expected&&Hash(file)==sha,"unknown completed packet");
            var prior=BoundDocument(request,request["priorRequest"] as JObject);var descriptor=BoundDocument(request,request["priorDescriptor"] as JObject);var stage=BoundDocument(request,request["priorOwnedUnityRequest"] as JObject);var status=BoundDocument(request,request["priorOwnedStatus"] as JObject);Need(descriptor["request"].Value<string>("SHA256")==request["priorRequest"].Value<string>("sha256")&&Full(descriptor["request"].Value<string>("file"))==Full(request["priorRequest"].Value<string>("file")),"prior request lineage mismatch");Need(status.Value<string>("schema")=="roa.finalOwnedUnityStageExecution.v1"&&status.Value<string>("status")=="FAIL"&&status.Value<string>("error")=="OWNED_UNITY_RESOURCE_STOP"&&!status.Value<bool>("userProcessesStopped"),"only raw owned-resource-stop continuation supported");Need(Full(status["request"].Value<string>("file"))==Full(descriptor["ownedUnityRequest"].Value<string>("file"))&&status["request"].Value<string>("SHA256")==descriptor["ownedUnityRequest"].Value<string>("SHA256")&&JToken.DeepEquals(status["inputs"],stage["inputBindings"]),"prior recorded closure differs");Need(Full(stage["environment"].Value<string>("ROA_LAYERED_RAIL_GROUND_REQUEST"))==Full(request["priorRequest"].Value<string>("file")),"prior stage differs");
            var app=BoundDocument(request,request["resumeApplication"] as JObject);Need(app.Value<string>("status")=="APPLIED_SOURCE_ONLY"&&app["rows"] is JArray&&((JArray)app["rows"]).Count==1,"actual resume Editor application required");var role=(JObject)app["rows"][0].DeepClone();string source=Full(role.Value<string>("target"));Need(source.EndsWith(Path.DirectorySeparatorChar+"RoaLayeredRailGroundCapture.cs",StringComparison.OrdinalIgnoreCase)&&role.Value<string>("beforeSHA256")=="52956a21f2d0bd5d70ade88862ab105c0752272f80fecb77cc968ed7178a56cc"&&Hash(role.Value<string>("backup"))==role.Value<string>("beforeSHA256") ,"exact capture-only Editor role required");var normalization=BoundDocument(request,request["resumeNormalizationApplication"] as JObject);Need(normalization.Value<string>("status")=="APPLIED_SOURCE_ONLY"&&normalization["rows"] is JArray&&((JArray)normalization["rows"]).Count==1,"actual resume normalization application required");var normalizedRole=(JObject)normalization["rows"][0];Need(Full(normalizedRole.Value<string>("target"))==source&&normalizedRole.Value<string>("beforeSHA256")==role.Value<string>("afterSHA256")&&Hash(normalizedRole.Value<string>("backup"))==normalizedRole.Value<string>("beforeSHA256")&&Hash(source)==normalizedRole.Value<string>("afterSHA256"),"exact chained resume normalization role required");role["afterSHA256"]=normalizedRole["afterSHA256"];
            var current=((JArray)request["bindings"]).OfType<JObject>().ToDictionary(r=>Full(r.Value<string>("file")),r=>r.Value<string>("sha256"),StringComparer.OrdinalIgnoreCase);foreach(JObject b in (JArray)prior["bindings"]){string f=Full(b.Value<string>("file")),h=b.Value<string>("sha256");Need(current.TryGetValue(f,out string actual)&&actual==(f==source?role.Value<string>("afterSHA256"):h),"prior input role changed "+f);if(f==source)Need(h==role.Value<string>("beforeSHA256"),"prior Editor epoch mismatch");}
            var captured=CaptureIdentity(file);Need(captured.Value<string>("schema")=="roa.actualLayeredRailGroundCapture.v1"&&captured.Value<string>("requestSHA256")==request["priorRequest"].Value<string>("sha256")&&captured.Value<string>("zoneId")==p.zoneId&&captured.Value<string>("locationId")==p.locationId,"retained capture identity mismatch");Need(JToken.DeepEquals(captured["sourceCatalog"],request["sourceCatalog"]),"retained source context changed");Need(captured.Value<bool>("actualPublicProjection")&&captured.Value<bool>("groundRenderColliderSameActualMesh"),"retained actual producer missing");foreach(string key in new[]{"sceneSaved","projectWrites","earthAccepted","gradeAccepted","contactAccepted","worldAccepted"})Need(!captured.Value<bool>(key),"retained acceptance flag changed");var frame=(JObject)captured["frame"];Need((float)frame.Value<double>("width")==p.width&&(float)frame.Value<double>("depth")==p.depth&&(float)frame.Value<double>("mapMinX")==p.mapMinX&&(float)frame.Value<double>("mapMinY")==p.mapMinY&&(float)frame.Value<double>("mapSpan")==p.mapSpan&&(float)frame.Value<double>("datum")==p.datum&&(float)frame.Value<double>("gain")==p.gain,"retained owner frame changed");
            return new JObject{["zoneId"]=p.zoneId,["locationId"]=p.locationId,["file"]=file,["sha256"]=sha,["request"]=request["priorRequest"].DeepClone(),["retainedFromRawResourceStoppedInvocation"]=true,["nativeAccepted"]=false};
        }
        public static void Run(){try{Execute();if(Application.isBatchMode)EditorApplication.Exit(0);}catch(Exception e){Debug.LogException(e);if(Application.isBatchMode)EditorApplication.Exit(1);else throw;}}
        public static void RunPortalSet(){try{Execute(true);if(Application.isBatchMode)EditorApplication.Exit(0);}catch(Exception e){Debug.LogException(e);if(Application.isBatchMode)EditorApplication.Exit(1);else throw;}}
        public static void RunAffectedPortalApronSet(){try{Execute(true,true);if(Application.isBatchMode)EditorApplication.Exit(0);}catch(Exception e){Debug.LogException(e);if(Application.isBatchMode)EditorApplication.Exit(1);else throw;}}
        public static void RunOutdoorTunnelSet(){try{Execute(true,false,true);if(Application.isBatchMode)EditorApplication.Exit(0);}catch(Exception e){Debug.LogException(e);if(Application.isBatchMode)EditorApplication.Exit(1);else throw;}}
        static void Execute(bool portalSet=false,bool affectedSet=false,bool outdoorSet=false)
        {
            string rf=Environment.GetEnvironmentVariable("ROA_LAYERED_RAIL_GROUND_REQUEST"),preview=Environment.GetEnvironmentVariable("ROA_SURFACE_PREVIEW_INPUT");Need(!string.IsNullOrEmpty(rf)&&!string.IsNullOrEmpty(preview),"explicit request and full source preview required");var request=JObject.Parse(File.ReadAllText(rf));string requestHash=Hash(rf);Need(outdoorSet?request.Value<string>("schema")=="roa.outdoorTunnelAffectedCaptureRequest.v1":affectedSet?request.Value<string>("schema")=="roa.affectedLayeredPortalApronCaptureRequest.v1":portalSet?request.Value<string>("schema")=="roa.layeredRailPortalSetCaptureRequest.v1":request.Value<string>("schema")=="roa.layeredRailGroundCaptureRequest.v1"&&request.Value<string>("zoneId")=="z_05_10","exact layered source scope required");Need(Full(request.Value<string>("projectPath"))==Full(Path.Combine(Application.dataPath,"..")),"isolated project mismatch");Need(Full(request["sourceCatalog"].Value<string>("file"))==Full(preview)&&Hash(preview)==request["sourceCatalog"].Value<string>("sha256"),"source catalog mismatch");Need(request["bindings"] is JArray&&((JArray)request["bindings"]).Count>1000,"actual complete dependency closure required");var frozenInputEpochs=outdoorSet?CheckAndFreezeInputs(request):null;if(!outdoorSet)Check(request);
            string output=Full(request.Value<string>("output")),repo=Full(Path.Combine(Application.dataPath,"../.."));Need(!output.StartsWith(repo+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)&&!File.Exists(output),"new external output required");
            Debug.Log("LAYERED05_CONTEXT_BEGIN");var relief=Resources.Load<RoaGlobalMapRelief>(RoaGlobalMapRelief.ResourceKey);AssertSourceRelief(preview,relief);var profiles=RoaSectorSurface.AllProfiles.ToArray();Need(profiles.Length==197,"full native source context required");var completedPrefix=outdoorSet?CompletedOriginalPrefix(request,profiles):null;var scopes=portalSet?(JArray)request["scopes"]:new JArray(new JObject{["zoneId"]="z_05_10",["locationId"]="z_05_10",["output"]=output});
            if(outdoorSet)
            {
                var allowed=new HashSet<string>{"z_07_09","z_08_09","z_12_09","z_13_09","z_05_10","z_06_10","z_07_10","z_08_10","z_09_10","z_10_10","z_11_10","z_12_10","z_13_10","z_14_10","z_13_11","z_14_11","z_09_09","z_09_11","z_10_11","z_15_10","z_10_09","z_08_11","z_12_02","z_14_03","z_02_04","z_02_08","z_02_09","z_02_11","z_04_02","z_04_04","z_05_02","z_05_04","z_05_12","z_06_05","z_07_13","z_09_02","z_09_07","z_10_02","z_10_07","z_11_11","z_12_13","z_13_02","z_13_13","z_14_01","z_15_07","z_16_04","z_16_09","z_07_02","z_08_02","z_08_12","z_08_13","z_08_14","z_09_13","z_10_04","z_10_06","z_10_08","z_10_13","z_10_14","z_11_07","z_11_13","z_12_01","z_14_06","z_15_09","z_15_11","z_16_10","z_03_08"};
                Need(scopes!=null&&scopes.Count>0&&scopes.Count<=allowed.Count&&scopes.OfType<JObject>().Count()==scopes.Count,"explicit outdoor affected cohort required");
                var ids=scopes.OfType<JObject>().Select(s=>s.Value<string>("zoneId")).ToArray();Need(ids.Distinct().Count()==ids.Length&&ids.All(allowed.Contains),"unknown/duplicate outdoor affected owner");
                Need(JToken.DeepEquals(request["affectedOwners"],JArray.FromObject(ids)),"outdoor cohort differs from bound requested owner inventory");
                Need(scopes.OfType<JObject>().Select(s=>Full(s.Value<string>("output"))).Distinct(StringComparer.OrdinalIgnoreCase).Count()==scopes.Count,"unique outdoor packet outputs required");
                Need(!request.Value<bool>("resumeCompletedNativeOwners")&&scopes.OfType<JObject>().All(s=>s["priorCapture"]==null),"this outdoor cohort measures only fresh owners");
            }
            else if(affectedSet){Need(scopes!=null&&scopes.Count==7&&scopes.OfType<JObject>().Select(s=>s.Value<string>("zoneId")).SequenceEqual(new[]{"z_09_10","z_10_10","z_14_10","z_09_11","z_10_11","z_15_10","z_09_09"}),"exact seven affected portal/apron owners required");Need(!request.Value<bool>("resumeCompletedNativeOwners")&&scopes.OfType<JObject>().All(s=>s["priorCapture"]==null),"affected scope contains only new captures; passing05 stays separate");Need(scopes.OfType<JObject>().Select(s=>Full(s.Value<string>("output"))).Distinct(StringComparer.OrdinalIgnoreCase).Count()==7,"unique affected packet outputs required");}
            else if(portalSet){Need(scopes!=null&&scopes.Count==4&&scopes.OfType<JObject>().Select(s=>s.Value<string>("zoneId")).SequenceEqual(new[]{"z_05_10","z_09_10","z_10_10","z_14_10"}),"exact four local portal owners required");Need(scopes.OfType<JObject>().Select(s=>Full(s.Value<string>("output"))).Distinct(StringComparer.OrdinalIgnoreCase).Count()==4,"unique portal packet outputs required");}
            var captures=new JArray();foreach(JObject scope in scopes){var p=profiles.Single(x=>x.zoneId==scope.Value<string>("zoneId"));Need(p.locationId==scope.Value<string>("locationId")&&(outdoorSet||affectedSet&&(p.zoneId=="z_09_11"||p.zoneId=="z_10_11"||p.zoneId=="z_15_10"||p.zoneId=="z_09_09")||p.railInfrastructure.Any(r=>r.points.Any(v=>v.kind=="tunnel"))),"actual requested tunnel/apron source/location missing");string captureOutput=Full(scope.Value<string>("output"));if(completedPrefix!=null&&((JArray)completedPrefix["completedOwners"]).Values<string>().Contains(p.zoneId)){captures.Add(ReuseCompletedOriginalPrefix(request,scope,p,completedPrefix));Debug.Log("LAYERED_RETAINED_COMPLETED_ORIGINAL_PREFIX "+p.zoneId);continue;}if(portalSet&&scope["priorCapture"]!=null){captures.Add(ReuseCompletedOwner(request,scope,p));Debug.Log("LAYERED_RETAINED_COMPLETED_OWNER "+p.zoneId);continue;}if(portalSet&&request.Value<bool>("resumeCompletedNativeOwners"))Need(p.zoneId=="z_10_10"||p.zoneId=="z_14_10","missing exact retained first-two packets");Need(!captureOutput.StartsWith(repo+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)&&!File.Exists(captureOutput)&&(!portalSet||!string.Equals(captureOutput,output,StringComparison.OrdinalIgnoreCase)),"new external per-owner output required");GC.Collect();GC.WaitForPendingFinalizers();GC.Collect();Debug.Log("LAYERED05_CONTEXT_READY");
            var root=new GameObject("LayeredRailGroundTransient_"+p.zoneId);Mesh sourceMesh=null,unclipped=null;GameObject nativeSourceContext=null;JObject nativeSourceContextProof=null;string[] nativeSourceContextAssets=Array.Empty<string>();var packetMeshes=new Dictionary<string,Mesh>();try
            {
                Need(root.transform.position==Vector3.zero&&root.transform.rotation==Quaternion.identity&&root.transform.lossyScale==Vector3.one,"nonidentity capture frame");var ground=new GameObject("NativeGround");ground.transform.SetParent(root.transform,false);sourceMesh=new Mesh{name="EmptyTransientSourcePlane"};ground.AddComponent<MeshFilter>().sharedMesh=sourceMesh;var renderer=ground.AddComponent<MeshRenderer>();if(outdoorSet)nativeSourceContext=NativeBankSourceContext(request,p,root,renderer,out nativeSourceContextProof,out nativeSourceContextAssets);if(nativeSourceContext!=null)UnloadUnusedNativePacketAssets(relief);
                Debug.Log("LAYERED05_PROJECTION_BEGIN");if(p.legacyDam)
                {
                    Need(portalSet&&p.zoneId=="z_10_10"&&RoaZoneReliefProjection.Supports(p.locationId)&&p.width==320&&p.depth==320,"unknown legacy portal producer");
                    var gb=request["goldenGroundFrame"] as JObject;Need(gb!=null&&gb.Value<string>("sha256")=="487aef6d2ac66ee707791e83af7768a1da3c19e12de9fedcd16bac332722d831"&&Hash(gb.Value<string>("file"))==gb.Value<string>("sha256"),"actual Golden authored frame receipt required");
                    var gd=JObject.Parse(File.ReadAllText(gb.Value<string>("file")));Need(gd.Value<string>("schema")=="roa.actualGoldenAuthoredGroundFrame.v1"&&gd.Value<bool>("parentChainIdentity"),"invalid Golden authored frame proof");var gs=(JObject)gd["scene"];Need(((JArray)request["bindings"]).OfType<JObject>().Count(r=>Full(r.Value<string>("file"))==Full(gs.Value<string>("file"))&&r.Value<string>("sha256")==gs.Value<string>("SHA256"))==1&&Hash(gs.Value<string>("file"))==gs.Value<string>("SHA256"),"Golden authored scene not bound");
                    ground.transform.localPosition=new Vector3(0,-.3f,0);ground.transform.localScale=new Vector3(p.width,.5f,p.depth);ground.transform.localRotation=Quaternion.identity;
                    RoaZoneReliefProjection.Project(renderer,p.width,p.depth);Need(ground.GetComponent<RoaZoneReliefProjection>()!=null,"actual Golden public projection missing");
                    var field=typeof(RoaZoneReliefProjection).GetField("_mesh",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance);Need(field!=null,"actual Golden preclip mesh field missing");var actual=field.GetValue(ground.GetComponent<RoaZoneReliefProjection>()) as Mesh;Need(actual!=null&&actual.isReadable,"actual Golden preclip mesh missing");unclipped=Object.Instantiate(actual);
                }
                else{Need(RoaSectorSurface.ProjectNativeTerrainAndPropsForCapture(p.locationId,renderer),"real public terrain projection failed");RoaSectorRailInfrastructure.Build(root.transform,p,relief);unclipped=RoaSolvedDryRoadRetainingNativeStage.BuildActualGround(p,relief);}
                if(nativeSourceContextProof!=null){nativeSourceContextProof["originalNativeBankSeatCompleted"]=true;nativeSourceContextProof["nativeSourceObjectPoseAfterProjection"]=Pose(nativeSourceContext.GetComponentsInChildren<Kromka.Authoring.KromkaPlacedObjectAuthoring>(true).Single(m=>m.StableObjectId=="bank_ground").transform);}
                Debug.Log("LAYERED05_PROJECTION_READY");Debug.Log("LAYERED05_RAIL_READY");Debug.Log("LAYERED05_REFERENCE_READY");
                var gf=ground.GetComponent<MeshFilter>();var gc=ground.GetComponents<MeshCollider>().Single(c=>c.enabled&&c.gameObject.activeInHierarchy&&!c.isTrigger);Need(gf.sharedMesh==gc.sharedMesh,"actual clipped ground renderer/collider diverged");
                var filters=root.GetComponentsInChildren<MeshFilter>(true);var meshes=new JArray();foreach(var f in filters){var r=f.GetComponent<Renderer>();meshes.Add(new JObject{["path"]=Relative(f.transform,root.transform),["role"]=f.gameObject==ground?"visible-clipped-ground":f.name,["active"]=f.gameObject.activeInHierarchy,["rendererEnabled"]=r!=null&&r.enabled,["frame"]=Pose(f.transform),["geometry"]=outdoorSet?MeshPacketReference(f.sharedMesh,packetMeshes):MeshData(f.sharedMesh)});}
                var colliders=new JArray();foreach(var c in root.GetComponentsInChildren<Collider>(true)){var row=new JObject{["path"]=Relative(c.transform,root.transform),["type"]=c.GetType().Name,["active"]=c.gameObject.activeInHierarchy,["enabled"]=c.enabled,["isTrigger"]=c.isTrigger,["frame"]=Pose(c.transform)};if(c is MeshCollider mc){row["convex"]=mc.convex;row["geometry"]=outdoorSet?MeshPacketReference(mc.sharedMesh,packetMeshes):MeshData(mc.sharedMesh);}else if(c is BoxCollider box){row["centerBits"]=Bits(new[]{box.center.x,box.center.y,box.center.z});row["sizeBits"]=Bits(new[]{box.size.x,box.size.y,box.size.z});}else throw new InvalidOperationException("unhandled actual rail collider "+c.GetType().Name);colliders.Add(row);}
                bool plainApron=(outdoorSet||affectedSet&&(p.zoneId=="z_09_11"||p.zoneId=="z_10_11"||p.zoneId=="z_15_10"||p.zoneId=="z_09_09"))&&RoaSectorRailInfrastructure.TerrainCoverCells(p).Count==0;
                var sourceRailRequirements=outdoorSet?SourceRailLayerRequirements(p):null;
                if(outdoorSet){Need(filters.Count(f=>f.name==RoaSectorRailInfrastructure.CoverName&&f.GetComponent<MeshCollider>()?.enabled==true)==(plainApron?0:1),"actual source tunnel cover presence differs");foreach(string role in new[]{"FreightFormationCollider","FreightTunnelLining","FreightTunnelPortals","FreightLockedServiceGates"})Need(filters.Count(f=>f.name==role&&f.GetComponent<MeshCollider>()?.enabled==true)==(sourceRailRequirements.Value<bool>(role)?1:0),"actual clipped source rail layer presence differs "+role);}
                else if(!plainApron){Need(meshes.OfType<JObject>().Any(m=>m.Value<string>("role")==RoaSectorRailInfrastructure.CoverName),"physical native tunnel cover missing");foreach(var role in new[]{RoaSectorRailInfrastructure.CoverName,"FreightFormationCollider","FreightTunnelLining","FreightTunnelPortals"})Need(filters.Any(f=>f.name==role&&f.GetComponent<MeshCollider>()?.enabled==true),"actual enabled rail layer missing "+role);}
                else Need(!p.legacyDam&&RoaSectorRailInfrastructure.TerrainCoverCells(p).Count==0,"plain apron scope acquired actual local tunnel cover cells");
                var used=new SortedSet<string>(nativeSourceContextAssets,StringComparer.Ordinal);foreach(var r in root.GetComponentsInChildren<Renderer>(true))foreach(var m in r.sharedMaterials.Where(x=>x!=null))foreach(var name in m.GetTexturePropertyNames()){var t=m.GetTexture(name);if(t!=null){string a=AssetDatabase.GetAssetPath(t);if(!string.IsNullOrEmpty(a))used.Add(a);}}string reliefPath=AssetDatabase.GetAssetPath(relief);Need(!string.IsNullOrEmpty(reliefPath),"persistent native relief required");used.Add(reliefPath);var assets=AssetDatabase.GetDependencies(used.ToArray(),true).Where(a=>a.StartsWith("Assets/",StringComparison.Ordinal)).Distinct().OrderBy(a=>a,StringComparer.Ordinal).ToArray();var bm=((JArray)request["bindings"]).OfType<JObject>().ToDictionary(b=>Full(b.Value<string>("file")),b=>b.Value<string>("sha256"),StringComparer.OrdinalIgnoreCase);var dependencyRows=new JArray();foreach(var a in assets){string file=Full(Path.Combine(Application.dataPath,"..",a));Need(bm.TryGetValue(file,out string h)&&Hash(file)==h,"unbound actual rail resource "+a);Need(bm.TryGetValue(file+".meta",out string mh)&&Hash(file+".meta")==mh,"unbound actual rail resource meta "+a);dependencyRows.Add(new JObject{["asset"]=a,["file"]=file,["sha256"]=h,["metaSHA256"]=mh});}
                if(outdoorSet)CheckFrozenInputs(request,frozenInputEpochs);else Check(request);Need(Hash(rf)==requestHash,"request changed during capture");var result=new JObject{["schema"]="roa.actualLayeredRailGroundCapture.v1",["requestSHA256"]=requestHash,["sourceCatalog"]=request["sourceCatalog"].DeepClone(),["zoneId"]=p.zoneId,["locationId"]=p.locationId,["frame"]=new JObject{["width"]=p.width,["depth"]=p.depth,["mapMinX"]=p.mapMinX,["mapMinY"]=p.mapMinY,["mapSpan"]=p.mapSpan,["datum"]=p.datum,["gain"]=p.gain},["actualUnityVersion"]=Application.unityVersion,["unclippedConstructionReference"]=outdoorSet?MeshPacketReference(unclipped,packetMeshes):MeshData(unclipped),["unclippedConstructionReferenceFrame"]=p.legacyDam?Pose(ground.transform):Pose(root.transform),["actualGroundProducer"]=p.legacyDam?"RoaZoneReliefProjection.Project":"RoaSectorSurface.ProjectNativeTerrainAndPropsForCapture",["coverCells"]=new JArray(RoaSectorRailInfrastructure.TerrainCoverCells(p).OrderBy(v=>v.y).ThenBy(v=>v.x).Select(v=>new JArray(v.x,v.y))),["nativeSourceContext"]=nativeSourceContextProof,["railInfrastructure"]=JObject.Parse(RoaFiniteRoadFormation.EncodeProfile(p))["railInfrastructure"].DeepClone(),["railBarriers"]=JObject.Parse(RoaFiniteRoadFormation.EncodeProfile(p))["railBarriers"].DeepClone(),["sourceDerivedRailLayerRequirements"]=sourceRailRequirements,["inputVerification"]=outdoorSet?new JObject{{"entryFullInputHashesVerified",true},{"perOwnerInputLengthAndLastWriteEpochVerified",true},{"perOwnerAllInputContentHashesRepeated",false},{"actualResourceDependencyHashesFresh",true},{"terminalFullInputHashesStillRequired",true},{"bindingCount",frozenInputEpochs.Count}}:null,["meshes"]=meshes,["colliders"]=colliders,["resourceDependencies"]=dependencyRows,["actualPublicProjection"]=true,["groundRenderColliderSameActualMesh"]=true,["sceneSaved"]=false,["projectWrites"]=false,["earthAccepted"]=false,["gradeAccepted"]=false,["contactAccepted"]=false,["worldAccepted"]=false};Directory.CreateDirectory(Path.GetDirectoryName(captureOutput));using(var f=new FileStream(captureOutput,FileMode.CreateNew,FileAccess.Write))using(var text=new StreamWriter(f))using(var writer=new JsonTextWriter(text)){if(outdoorSet)WriteNativePacketToken(writer,result,packetMeshes);else result.WriteTo(writer);}
            }
            finally{Object.DestroyImmediate(root);if(nativeSourceContext!=null)Object.DestroyImmediate(nativeSourceContext);if(unclipped!=null)Object.DestroyImmediate(unclipped);if(sourceMesh!=null)Object.DestroyImmediate(sourceMesh);}
            captures.Add(new JObject{["zoneId"]=p.zoneId,["locationId"]=p.locationId,["file"]=captureOutput,["sha256"]=Hash(captureOutput),["request"]=new JObject{["file"]=rf,["sha256"]=requestHash},["retainedFromRawResourceStoppedInvocation"]=false,["retainedFromCompletedOriginalPrefix"]=false});GC.Collect();GC.WaitForPendingFinalizers();GC.Collect();}
            if(portalSet){Check(request);Need(Hash(rf)==requestHash,"portal-set request changed");var manifest=new JObject{["schema"]=outdoorSet?"roa.actualOutdoorTunnelAffectedCapture.v1":affectedSet?"roa.actualAffectedLayeredPortalApronCapture.v1":"roa.actualLayeredRailPortalSetCapture.v1",["requestSHA256"]=requestHash,["sourceCatalog"]=request["sourceCatalog"].DeepClone(),["captures"]=captures,["inputVerification"]=outdoorSet?new JObject{{"entryFullInputHashesVerified",true},{"perOwnerInputLengthAndLastWriteEpochVerified",true},{"perOwnerAllInputContentHashesRepeated",false},{"terminalFullInputHashesVerified",true},{"actualResourceDependencyHashesFresh",true},{"bindingCount",frozenInputEpochs.Count}}:null,["actualPublicProjection"]=true,["sceneSaved"]=false,["projectWrites"]=false,["earthAccepted"]=false,["gradeAccepted"]=false,["contactAccepted"]=false,["worldAccepted"]=false};Directory.CreateDirectory(Path.GetDirectoryName(output));using(var f=new FileStream(output,FileMode.CreateNew,FileAccess.Write))using(var stream=new StreamWriter(f))using(var writer=new JsonTextWriter(stream))manifest.WriteTo(writer);}
        }
    }
}
#endif
