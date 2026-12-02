using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using Kromka;
using Kromka.EditorTools;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.Compilation;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object=UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    public static partial class RoaSavedRoadVehicleProbe
    {
        // Separate GOLDEN runtime contract. Run() remains saved-only and rejects legacyDam.
        public static void RunGoldenDam()
        {
            string output=Environment.GetEnvironmentVariable("ROA_GOLDEN_ROAD_VEHICLE_OUT");
            var completed=new JArray();var failures=new JArray();var runtime=new JArray();
            var result=new JObject{["schema"]="roa.goldenRuntimeRoadVehicleResult.v1",["status"]="FAIL",
                ["completed"]=completed,["failures"]=failures,["runtimeGeometry"]=runtime,
                ["terrainRegenerated"]=true,["scenesSaved"]=false,["savedTerrainAcceptance"]=false};
            Dictionary<string,string> bindings=null;
            try
            {
                Need(!string.IsNullOrWhiteSpace(output),"Missing GOLDEN output");
                string requestFile=Environment.GetEnvironmentVariable("ROA_GOLDEN_ROAD_VEHICLE_INPUT");
                var request=JObject.Parse(File.ReadAllText(requestFile));
                result["requestSHA256"]=GoldenSha(requestFile);
                Need(request.Value<string>("schema")=="roa.goldenRuntimeRoadVehicleRequest.v1","Wrong GOLDEN request schema");
                Need(Application.unityVersion==request.Value<string>("unityVersion"),"GOLDEN Unity version differs");
                string repo=Path.GetFullPath(Path.Combine(Application.dataPath,"../.."));
                bindings=GoldenBindings(request);GoldenCheck(bindings);
                foreach(string relative in new[]{"tools/build-sector-surfaces.js","tools/build-dam-road-river-profile.js","unity-client/ProjectSettings/ProjectVersion.txt"})GoldenBound(bindings,Path.Combine(repo,relative));
                GoldenBound(bindings,Path.Combine(repo,"data/kromka/sector-surfaces.json"));
                string resourceCatalog=Path.Combine(repo,"unity-client/Assets/Resources/RealmOfAshes/SectorSurfaces.json");GoldenBound(bindings,resourceCatalog);
                Need(GoldenSha(resourceCatalog)==GoldenSha(Path.Combine(repo,"data/kromka/sector-surfaces.json")),"Actual runtime and published catalogs differ");
                var catalog=JObject.Parse(File.ReadAllText(Path.Combine(repo,"data/kromka/sector-surfaces.json")));
                string version=catalog.Value<string>("sourceHash");
                Need(!string.IsNullOrEmpty(version)&&version==request.Value<string>("sourceHash"),"Published GOLDEN source epoch differs");
                var raw=catalog["profiles"].OfType<JObject>().Single(p=>p.Value<string>("zoneId")=="z_10_10");
                Need(JToken.DeepEquals(raw,request["profile"]),"Actual GOLDEN profile differs");
                var p=RoaSectorSurface.AllProfiles.Single(x=>x.zoneId=="z_10_10");
                Need(p.legacyDam&&p.locationId=="z_10_10","Dedicated GOLDEN owner/producer differs");
                var bridge=p.bridges.Single(b=>b.id=="outpost17_authored_rail_bridge");
                Need(bridge.style=="legacyDam"&&!bridge.blocked,"Actual GOLDEN bridge unavailable");
                string definitionFile=Path.Combine(repo,"data/zones/authored/z_10_10.json");GoldenBound(bindings,definitionFile);
                var definition=JsonConvert.DeserializeObject<LocationDefinition>(File.ReadAllText(definitionFile));
                var vehiclesFile=Path.Combine(repo,"data/kromka/vehicles.json");GoldenBound(bindings,vehiclesFile);
                var vehicles=JObject.Parse(File.ReadAllText(vehiclesFile))["vehicles"].OfType<JObject>().ToArray();
                Need(vehicles.Length==4&&Items.All(id=>vehicles.Count(v=>v.Value<string>("itemId")==id)==1),"Actual native fleet differs");
                string riverFile=Path.Combine(repo,"data/kromka/dam-road-river-profile.json");GoldenBound(bindings,riverFile);
                string railFile=Path.Combine(repo,"data/kromka/dam-road-rail.json");GoldenBound(bindings,railFile);
                var river=JObject.Parse(File.ReadAllText(riverFile));var rail=JObject.Parse(File.ReadAllText(railFile));
                var points=GoldenPath(p,bridge,river,rail,vehicles);
                Need(JToken.DeepEquals(JArray.FromObject(points.Select(v=>new{x=v.x,z=v.y})),request["points"]),"Actual full bridge/approach path differs");
                Need(JToken.DeepEquals(request["pedestrianOffsets"],new JArray(-1.5f,0f,1.5f)),"GOLDEN pedestrian lane coverage differs");
                GoldenCompilation(bindings);
                MethodInfo drive=typeof(RoaSectorVehicleProbe).GetMethod("Drive",BindingFlags.NonPublic|BindingFlags.Static);
                Need(drive!=null,"Actual controller Drive unavailable");
                Need(RoaVehicleView.EditorGroundHeight==null,"Unexpected wheel height override");
                result["sourceHash"]=version;result["profileSHA256"]=GoldenTokenSha(raw);
                result["fullBridgeAndApproaches"]=JArray.FromObject(points.Select(v=>new{x=v.x,z=v.y}));
                foreach(string item in Items)foreach(bool reverse in new[]{false,true})
                {
                    string key=item+"/"+reverse;
                    try
                    {
                        GoldenOpenRuntime(p,definition,bindings,runtime,key);
                        var path=reverse?points.AsEnumerable().Reverse().ToList():points;
                        var vehicle=vehicles.Single(v=>v.Value<string>("itemId")==item);
                        Need((bool)drive.Invoke(null,new object[]{p,bridge.id,path,vehicle,false}),"Actual GOLDEN controller did not complete");
                        var wheels=ProbeWheels(path,item,vehicle);
                        completed.Add(new JObject{["role"]="vehicle-centerline",["zoneId"]=p.zoneId,["sourceId"]=bridge.id,
                            ["itemId"]=item,["reverse"]=reverse,["actualControllerCompleted"]=true,["nativeWheels"]=wheels});
                    }
                    catch(Exception error){failures.Add(new JObject{["case"]=key,["message"]=(error is TargetInvocationException?error.InnerException:error).ToString()});}
                    finally{EditorSceneManager.NewScene(NewSceneSetup.EmptyScene,NewSceneMode.Single);}
                }
                // Existing three GOLDEN foot lanes are not truck lanes.
                foreach(float offset in new[]{-1.5f,0f,1.5f})foreach(bool reverse in new[]{false,true})
                {
                    string key="pedestrian/"+offset+"/"+reverse;
                    try
                    {
                        Need(Mathf.Abs(offset)+RoaPlayerController.AuthoritativeCollisionRadius+.15f<bridge.halfWidth,"Actual deck cannot contain GOLDEN foot lane");
                        GoldenOpenRuntime(p,definition,bindings,runtime,key);
                        var path=reverse?points.AsEnumerable().Reverse().ToList():points;
                        Vector2 reached=RoaSectorWalkProbe.Walk(p,bridge.id,path,offset);
                        completed.Add(new JObject{["role"]="pedestrian-lane",["offset"]=offset,["reverse"]=reverse,["reached"]=new JObject{["x"]=reached.x,["z"]=reached.y}});
                    }
                    catch(Exception error){failures.Add(new JObject{["case"]=key,["message"]=error.ToString()});}
                    finally{EditorSceneManager.NewScene(NewSceneSetup.EmptyScene,NewSceneMode.Single);}
                }
                Need(failures.Count==0,"GOLDEN runtime crossing failures: "+failures.Count);
                Need(completed.Count(x=>x.Value<string>("role")=="vehicle-centerline")==8,"Four native vehicles/both directions incomplete");
                Need(completed.Count(x=>x.Value<string>("role")=="pedestrian-lane")==6,"Three foot lanes/both directions incomplete");
                result["status"]="PASS";
            }
            catch(Exception error){result["message"]=error.ToString();Debug.LogException(error);}
            finally
            {
                try{if(bindings!=null){GoldenCheck(bindings);result["allBindingsUnchanged"]=true;}}
                catch(Exception error){result["status"]="FAIL";result["bindingsError"]=error.ToString();}
                if(!string.IsNullOrWhiteSpace(output))Write(output,result);
                if(Application.isBatchMode)EditorApplication.Exit(result.Value<string>("status")=="PASS"?0:1);
            }
        }
        private static List<Vector2> GoldenPath(RoaSectorSurface.Profile p,RoaSectorSurface.Route bridge,JObject river,JObject rail,JObject[] vehicles)
        {
            Need(river.Value<string>("schema")=="roa.damRoadRiverProfile.v1"&&river.Value<string>("locationId")==p.zoneId,"Actual river source differs");
            float cx=river["bridge"].Value<float>("x"),cz=river["bridge"].Value<float>("z"),half=river["bridge"].Value<float>("halfWidth");
            Need(bridge.a.x==cx-half&&bridge.b.x==cx+half&&bridge.a.z==cz&&bridge.b.z==cz&&bridge.halfWidth==river["bridge"].Value<float>("halfDepth"),"Bridge literal and real legacy producer disagree");
            Need(rail.Value<float>("bridgeZ")==cz&&rail.Value<float>("straightFromX")<=bridge.a.x&&rail.Value<float>("straightToX")>=bridge.b.x,"Current railway does not span actual bridge");
            var source=p.roads.Single(r=>r.id=="ore_freight_rail_authored");
            Need(source.type=="railway"&&source.points!=null&&source.points.Length>1,"Actual GOLDEN centerline missing");
            var rp=rail["points"].OfType<JObject>().ToArray();
            Need(rp.Length==source.points.Length&&rp.Select((q,i)=>q.Value<float>("x")==source.points[i].x&&q.Value<float>("z")==source.points[i].z).All(x=>x),"Current rail literal/source centerline differs");
            // Source-derived full hull clearance past BOTH actual bridge ends; not the old fixed x range.
            float margin=vehicles.Max(v=>v["hull"].Value<float>("length")*.5f+Mathf.Abs(v["hull"].Value<float>("offsetZ")))+1f;
            float lo=bridge.a.x-margin,hi=bridge.b.x+margin;
            Need(lo>-p.width*.5f&&hi<p.width*.5f,"Full native hull approaches leave actual owner");
            var path=new List<Vector2>();
            for(int i=1;i<source.points.Length;i++)
            {
                var a=source.points[i-1];var b=source.points[i];Need(b.x>a.x,"Actual legacy centerline not ordered through crossing");
                float left=Mathf.Max(a.x,lo),right=Mathf.Min(b.x,hi);if(left>right)continue;
                foreach(float x in new[]{left,right})
                {
                    var v=new Vector2(x,Mathf.Lerp(a.z,b.z,(x-a.x)/(b.x-a.x)));
                    if(path.Count==0||path[path.Count-1]!=v)path.Add(v);
                }
            }
            Need(path.Count>1&&path[0].x==lo&&path[path.Count-1].x==hi,"Actual source lacks complete approach path");
            foreach(var v in path.Where(v=>v.x>=bridge.a.x&&v.x<=bridge.b.x))Need(v.y==cz,"Current source misses real bridge centerline");
            return path;
        }
        private static void GoldenOpenRuntime(RoaSectorSurface.Profile p,LocationDefinition definition,Dictionary<string,string> bindings,JArray runtime,string key)
        {
            string scene=KromkaLocationSceneCatalog.ScenePath(p.locationId);GoldenAsset(bindings,scene);
            EditorSceneManager.OpenScene(scene);
            var location=Object.FindFirstObjectByType<RoaUnityLocationScene>();Need(location!=null&&location.GroundRenderer!=null,"Actual GOLDEN scene ground missing");
            Need(!RoaSectorSurface.Active&&!RoaZoneReliefProjection.LegacyActive,"Unrelated active surface survived scene reload");
            var painter=new GameObject("ActualGoldenRuntimeEntry").AddComponent<RoaLocalTerrain>();
            painter.InitializeAuthoredSurface(definition,null,location.GroundRenderer);
            Need(RoaZoneReliefProjection.LegacyActive,"Real GOLDEN production height path did not activate");
            Need(RoaVehicleView.EditorGroundHeight==null,"GOLDEN cannot use a substitute wheel-height oracle");
            var filter=location.GroundRenderer.GetComponent<MeshFilter>();var ground=location.GroundRenderer.GetComponent<MeshCollider>();
            Need(filter!=null&&filter.sharedMesh!=null&&ground!=null&&ground.sharedMesh!=null&&ground.enabled,"Actual runtime terrain/collider missing");
            Need(location.GetComponentsInChildren<RoaDamRoadWaterProjection>(true).Length==1,"Actual GOLDEN water producer missing/duplicate");
            var colliders=location.GetComponentsInChildren<Collider>(true);
            Need(colliders.Any(c=>c.name=="OutpostBridgeWalkSurface"&&c is MeshCollider&&c.enabled),"Actual runtime bridge contact mesh missing");
            Need(colliders.Any(c=>c.name=="TesmaBarrierNorth"&&c.enabled)&&colliders.Any(c=>c.name=="TesmaBarrierSouth"&&c.enabled),"Actual runtime water barriers missing");
            foreach(var item in Items)
            {
                var prefab=RoaApocalypseModels.Vehicle(item);
                string asset=prefab!=null?AssetDatabase.GetAssetPath(prefab):"Packages/com.realmofashes.models/vehicles/vehicle_motorcycle.glb";
                Need(prefab!=null||item=="motorcycle","Native vehicle prefab missing "+item);GoldenAsset(bindings,asset);
            }
            GoldenAsset(bindings,AssetDatabase.GetAssetPath(Resources.Load<RoaGlobalMapRelief>(RoaGlobalMapRelief.ResourceKey)));
            GoldenAsset(bindings,AssetDatabase.GetAssetPath(Resources.Load<RoaApocalypseModels>(RoaApocalypseModels.ResourcePath)));
            GoldenAsset(bindings,AssetDatabase.GetAssetPath(Resources.Load<Mesh>("RealmOfAshes/DamRoadRiverSource")));
            GoldenAsset(bindings,AssetDatabase.GetAssetPath(Resources.Load<TextAsset>(RoaDamRoadRailProjection.ResourceKey)));
            GoldenAsset(bindings,AssetDatabase.GetAssetPath(Resources.Load<TextAsset>(RoaGroundTextures.ResourceFolder+"ground-textures")));
            foreach(string name in new[]{"DamRoadRiver","DamRoadRailBallast","DamRoadRailTimber","DamRoadRailRust","DamRoadRailSteel"})GoldenAsset(bindings,AssetDatabase.GetAssetPath(Resources.Load<Material>("RealmOfAshes/"+name)));
            // Runtime materials can be clones; bind their actual imported shader/texture inputs too.
            foreach(var renderer in location.GetComponentsInChildren<Renderer>(true))foreach(var material in renderer.sharedMaterials.Where(m=>m!=null))
            {
                string asset=AssetDatabase.GetAssetPath(material);if(!string.IsNullOrEmpty(asset))GoldenAsset(bindings,asset);
                if(material.shader!=null){string shader=AssetDatabase.GetAssetPath(material.shader);if(!string.IsNullOrEmpty(shader))GoldenAsset(bindings,shader);}
                foreach(string property in material.GetTexturePropertyNames()){var texture=material.GetTexture(property);if(texture==null)continue;string tex=AssetDatabase.GetAssetPath(texture);if(!string.IsNullOrEmpty(tex))GoldenAsset(bindings,tex);}
            }
            var meshes=new JArray();
            foreach(var f in location.GetComponentsInChildren<MeshFilter>(true))if(f.sharedMesh!=null)
            {
                string asset=AssetDatabase.GetAssetPath(f.sharedMesh);if(!string.IsNullOrEmpty(asset)){GoldenAsset(bindings,asset);continue;}
                meshes.Add(new JObject{["name"]=f.name,["vertices"]=f.sharedMesh.vertexCount,["triangles"]=GoldenTriangleCount(f.sharedMesh),["geometrySHA256"]=GoldenMeshSha(f.sharedMesh),["localToWorld"]=JArray.FromObject(Enumerable.Range(0,16).Select(i=>f.transform.localToWorldMatrix[i]))});
            }
            Need(meshes.Count>0,"No actual runtime geometry recorded");
            Physics.SyncTransforms();
            var collision=new JArray();
            foreach(var c in colliders.Where(c=>c.enabled&&c.gameObject.activeInHierarchy))
            {
                var row=new JObject{["name"]=c.name,["type"]=c.GetType().FullName,["trigger"]=c.isTrigger,["layer"]=c.gameObject.layer,["localToWorld"]=JArray.FromObject(Enumerable.Range(0,16).Select(i=>c.transform.localToWorldMatrix[i]))};
                if(c is MeshCollider mc)
                {
                    Need(mc.sharedMesh!=null,"Empty actual collider mesh "+c.name);string asset=AssetDatabase.GetAssetPath(mc.sharedMesh);
                    if(!string.IsNullOrEmpty(asset))GoldenAsset(bindings,asset);
                    row["meshAsset"]=asset;row["geometrySHA256"]=GoldenMeshSha(mc.sharedMesh);row["vertices"]=mc.sharedMesh.vertexCount;row["triangles"]=GoldenTriangleCount(mc.sharedMesh);row["convex"]=mc.convex;
                }
                else if(c is BoxCollider bc){row["center"]=JArray.FromObject(new[]{bc.center.x,bc.center.y,bc.center.z});row["size"]=JArray.FromObject(new[]{bc.size.x,bc.size.y,bc.size.z});}
                else if(c is CapsuleCollider cc){row["center"]=JArray.FromObject(new[]{cc.center.x,cc.center.y,cc.center.z});row["radius"]=cc.radius;row["height"]=cc.height;row["direction"]=cc.direction;}
                else if(c is SphereCollider sc){row["center"]=JArray.FromObject(new[]{sc.center.x,sc.center.y,sc.center.z});row["radius"]=sc.radius;}
                collision.Add(row);
            }
            runtime.Add(new JObject{["case"]=key,["producer"]="RoaLocalTerrain.InitializeAuthoredSurface -> RoaZoneReliefProjection.Project",["generatedMeshes"]=meshes,["actualColliders"]=collision,["colliderCount"]=collision.Count,["legacyActive"]=true});
        }
        private static Dictionary<string,string> GoldenBindings(JObject request)
        {
            var result=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);var rows=request["bindings"] as JArray;Need(rows!=null&&rows.Count>0,"GOLDEN bound inputs missing");
            foreach(var row in rows.OfType<JObject>()){string f=Path.GetFullPath(row.Value<string>("file")),h=row.Value<string>("SHA256");Need(h!=null&&h.Length==64&&h.All(Uri.IsHexDigit),"Invalid binding SHA");Need(!result.ContainsKey(f),"Duplicate GOLDEN input");result.Add(f,h.ToLowerInvariant());}
            Need(result.Count==rows.Count,"Malformed GOLDEN binding row");return result;
        }
        private static void GoldenCompilation(Dictionary<string,string> bindings)
        {
            foreach(var assembly in CompilationPipeline.GetAssemblies())foreach(string file in assembly.sourceFiles){GoldenBound(bindings,Path.GetFullPath(file));if(File.Exists(file+".meta"))GoldenBound(bindings,Path.GetFullPath(file+".meta"));}
        }
        private static void GoldenAsset(Dictionary<string,string> bindings,string asset)
        {
            Need(!string.IsNullOrEmpty(asset),"Actual asset has no imported path");
            if(asset=="Resources/unity_builtin_extra"||asset=="Library/unity default resources")return;
            foreach(string dep in AssetDatabase.GetDependencies(asset,true))
            {
                if(dep=="Resources/unity_builtin_extra"||dep=="Library/unity default resources")continue;
                GoldenBound(bindings,Path.GetFullPath(dep));if(File.Exists(dep+".meta"))GoldenBound(bindings,Path.GetFullPath(dep+".meta"));
            }
        }
        private static void GoldenBound(Dictionary<string,string> bindings,string file){Need(bindings.ContainsKey(Path.GetFullPath(file)),"Missing actual GOLDEN dependency: "+file);}
        private static void GoldenCheck(Dictionary<string,string> bindings){foreach(var row in bindings)Need(File.Exists(row.Key)&&GoldenSha(row.Key)==row.Value,"Changed GOLDEN input: "+row.Key);}
        private static string GoldenSha(string file){using(var stream=File.OpenRead(file))using(var sha=SHA256.Create())return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-","").ToLowerInvariant();}
        private static string GoldenTokenSha(JToken token){using(var sha=SHA256.Create())return BitConverter.ToString(sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(token.ToString(Formatting.None)))).Replace("-","").ToLowerInvariant();}
        private static int GoldenTriangleCount(Mesh mesh)
        {
            int count=0;for(int i=0;i<mesh.subMeshCount;i++){Need(mesh.GetTopology(i)==MeshTopology.Triangles,"Actual GOLDEN mesh topology differs");count=checked(count+(int)mesh.GetIndexCount(i));}
            Need(count%3==0,"Actual GOLDEN mesh triangle indices incomplete");return count/3;
        }
        private static string GoldenMeshSha(Mesh mesh)
        {
            // Same native Float32/index semantics as the existing physical capture.
            // Imported Read/Write=false is not an exemption and no importer is edited.
            using(var data=Mesh.AcquireReadOnlyMeshData(mesh))using(var bytes=new MemoryStream())using(var writer=new BinaryWriter(bytes))using(var sha=SHA256.Create())
            {
                var m=data[0];
                Need(m.GetVertexAttributeFormat(UnityEngine.Rendering.VertexAttribute.Position)==UnityEngine.Rendering.VertexAttributeFormat.Float32&&m.GetVertexAttributeDimension(UnityEngine.Rendering.VertexAttribute.Position)==3,"Unsupported actual native position format");
                int stream=m.GetVertexAttributeStream(UnityEngine.Rendering.VertexAttribute.Position),offset=m.GetVertexAttributeOffset(UnityEngine.Rendering.VertexAttribute.Position),stride=m.GetVertexBufferStride(stream);var raw=m.GetVertexData<byte>(stream);
                for(int i=0;i<m.vertexCount;i++)for(int axis=0;axis<3;axis++){int at=i*stride+offset+axis*4;int bits=raw[at]|raw[at+1]<<8|raw[at+2]<<16|raw[at+3]<<24;writer.Write(BitConverter.Int32BitsToSingle(bits));}
                for(int i=0;i<mesh.subMeshCount;i++)
                {
                    var sub=m.GetSubMesh(i);Need(sub.topology==MeshTopology.Triangles&&sub.indexCount%3==0,"Actual native collider requires triangle topology");
                    for(int j=0;j<sub.indexCount;j++){int at=sub.indexStart+j,index=mesh.indexFormat==UnityEngine.Rendering.IndexFormat.UInt16?m.GetIndexData<ushort>()[at]:(int)m.GetIndexData<uint>()[at];index+=sub.baseVertex;Need(index>=0&&index<m.vertexCount,"Native collider index outside actual vertices");writer.Write(index);}
                }
                writer.Flush();return BitConverter.ToString(sha.ComputeHash(bytes.ToArray())).Replace("-","").ToLowerInvariant();
            }
        }
    }
}
