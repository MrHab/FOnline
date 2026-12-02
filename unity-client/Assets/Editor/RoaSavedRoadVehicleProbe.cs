using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Kromka;
using Kromka.EditorTools;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object=UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    // Only saved, current-version scenes. No terrain projection or source writes.
    public static partial class RoaSavedRoadVehicleProbe
    {
        private static readonly string[] Items={"motorcycle","moped","pickup","armyTruck"};
        public static void Run()
        {
            string output=Environment.GetEnvironmentVariable("ROA_SAVED_ROAD_VEHICLE_OUT");
            var completed=new JArray();var failures=new JArray();
            try
            {
                if(string.IsNullOrWhiteSpace(output))throw new Exception("Missing probe output");
                string requestFile=Environment.GetEnvironmentVariable("ROA_SAVED_ROAD_VEHICLE_INPUT");
                var request=JObject.Parse(File.ReadAllText(requestFile));
                Need(request.Value<string>("schema")=="roa.savedRoadVehicleRequest.v1","Wrong request schema");
                string repository=Path.GetFullPath(Path.Combine(Application.dataPath,"../.."));
                string version=RoaSectorSurfaceBaker.ReadSourceHash(Path.Combine(repository,"data/kromka/sector-surfaces.json"));
                Need(!string.IsNullOrWhiteSpace(version)&&version==request.Value<string>("sourceHash"),"Published source epoch differs");
                var vehicles=JObject.Parse(File.ReadAllText(Path.Combine(repository,"data/kromka/vehicles.json")))["vehicles"].OfType<JObject>().ToArray();
                Need(vehicles.Length==4&&Items.All(id=>vehicles.Count(v=>v.Value<string>("itemId")==id)==1),"Actual four-vehicle inventory differs");
                MethodInfo drive=typeof(RoaSectorVehicleProbe).GetMethod("Drive",BindingFlags.NonPublic|BindingFlags.Static);
                Need(drive!=null,"Real vehicle controller replay unavailable");
                var routes=((JArray)request["routes"]).OfType<JObject>().ToArray();
                Need(routes.Length>0,"No actual saved routes requested");
                Need(routes.Select(r=>r.Value<string>("zoneId")+"/"+r.Value<string>("sourceKind")+"/"+r.Value<string>("sourceId")).Distinct().Count()==routes.Length,"Duplicate route request");
                var headers=new RoaRuntimeSectorCatalog().Headers.ToDictionary(p=>p.zoneId,StringComparer.Ordinal);
                var owners=routes.Select(route=>headers[route.Value<string>("zoneId")].locationId)
                    .Distinct(StringComparer.Ordinal).ToArray();
                RoaCivicWorldOverviewRefresh.WithSavedSectorProfiles(owners,()=>
                {
                foreach(var route in routes)
                {
                    string zone=route.Value<string>("zoneId"),id=route.Value<string>("sourceId"),kind=route.Value<string>("sourceKind");
                    var p=RoaSectorSurface.AllProfiles.Single(x=>x.zoneId==zone);
                    Need(!p.legacyDam,"Legacy golden scene uses its own native probe");
                    string relative=p.locationId==p.zoneId?"data/zones/authored/"+p.zoneId+".json":"data/locations/"+p.locationId+".json";
                    var definition=JObject.Parse(File.ReadAllText(Path.Combine(repository,relative)));
                    Need(definition.Value<string>("sectorSurfaceVersion")==version,"Authored saved version differs: "+zone);
                    EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.ScenePath(p.locationId));
                    var location=Object.FindFirstObjectByType<RoaUnityLocationScene>();
                    Need(location!=null&&location.GroundRenderer!=null,"Missing saved ground "+zone);
                    var ground=location.GroundRenderer.GetComponent<MeshFilter>()?.sharedMesh;
                    Need(ground!=null&&AssetDatabase.Contains(ground),"Ground is not persisted "+zone);
                    var groundCollider=location.GroundRenderer.GetComponent<MeshCollider>();
                    Need(groundCollider!=null&&groundCollider.sharedMesh!=null&&AssetDatabase.Contains(groundCollider.sharedMesh),"Ground collider is not persisted "+zone);
                    var prepared=location.GroundRenderer.GetComponent<RoaSectorSurface>();
                    var bind=typeof(RoaSectorSurface).GetMethod("Bind",BindingFlags.NonPublic|BindingFlags.Instance);
                    Need(prepared!=null&&bind!=null&&groundCollider.enabled,"Saved native surface cannot be bound "+zone);
                    bind.Invoke(prepared,new object[]{p.locationId});
                    Need(RoaSectorSurface.Active&&ReferenceEquals(prepared.Sector,p),"Saved surface binding differs "+zone);
                    var source=(kind=="road"?p.roads:kind=="bridge"?p.bridges:throw new Exception("Unknown source kind")).Single(r=>r.id==id);
                    Need(!source.blocked&&source.type!="pipeline"&&source.type!="railway"&&source.style!="railViaduct","Not an automobile route "+zone+"/"+id);
                    Need(!(zone=="z_12_13"&&id=="ore_bank_service_walkway"),"Pedestrian ledge uses its explicit guarded native probe");
                    string requestedScope=route.Value<string>("scope");JObject scopeEvidence;List<Vector2> points;
                    var rawProfile=JObject.Parse(File.ReadAllText("Assets/Resources/RealmOfAshes/RuntimeSectors/"+p.locationId+".json"));
                    var rawSource=rawProfile[kind=="road"?"roads":"bridges"].OfType<JObject>().Single(v=>v.Value<string>("id")==id);
                    if(string.IsNullOrEmpty(requestedScope)){points=RoaSectorWalkProbe.Trim(source.points?.Length>1?source.points:new[]{source.a,source.b},p,8);scopeEvidence=new JObject{["mode"]="legacyOwnedTrim",["fullSourceSHA256"]=GoldenTokenSha(rawSource)};}
                    else{Need(kind=="road","Explicit joined scope is a road only");if(requestedScope=="interactiveGatePrefix")points=InteractiveGatePrefix(rawProfile,rawSource,p,source,out scopeEvidence);else if(requestedScope=="ownedContiguousRoad")points=OwnedContiguousRoad(rawSource,p,source,out scopeEvidence);else throw new Exception("Unknown actual saved route scope");}
                    Need(points.Count>=2,"No finite owned route "+zone+"/"+id);
                    Physics.SyncTransforms();
                    foreach(string item in Items)foreach(bool reverse in new[]{false,true})
                    {
                        var path=reverse?points.AsEnumerable().Reverse().ToList():points;
                        var vehicle=vehicles.Single(v=>v.Value<string>("itemId")==item);
                        try
                        {
                            Need((bool)drive.Invoke(null,new object[]{p,id,path,vehicle,false}),"Controller did not complete");
                            var wheels=ProbeWheels(path,item,vehicle);
                            completed.Add(new JObject{["zoneId"]=zone,["sourceId"]=id,["sourceKind"]=kind,["itemId"]=item,["reverse"]=reverse,["actualControllerCompleted"]=true,["actualSourceScope"]=scopeEvidence.DeepClone(),["nativeWheels"]=wheels});
                        }
                        catch(Exception e){failures.Add(new JObject{["zoneId"]=zone,["sourceId"]=id,["itemId"]=item,["reverse"]=reverse,["actualSourceScope"]=scopeEvidence.DeepClone(),["message"]=(e is TargetInvocationException?e.InnerException:e).ToString()});}
                    }
                }
                });
                Need(failures.Count==0,"Saved road vehicle failures: "+failures.Count);
                Need(completed.Count==routes.Length*8,"Actual four-vehicle bidirectional coverage incomplete");
                Write(output,new JObject{["schema"]="roa.savedRoadVehicleResult.v1",["status"]="PASS",["sourceHash"]=version,["routeCount"]=routes.Length,["completed"]=completed,["failures"]=failures,["terrainRegenerated"]=false,["scenesSaved"]=false});
                if(Application.isBatchMode)EditorApplication.Exit(0);
            }
            catch(Exception e)
            {
                if(!string.IsNullOrWhiteSpace(output))Write(output,new JObject{["schema"]="roa.savedRoadVehicleResult.v1",["status"]="FAIL",["message"]=e.ToString(),["completed"]=completed,["failures"]=failures,["terrainRegenerated"]=false,["scenesSaved"]=false});
                Debug.LogException(e);if(Application.isBatchMode)EditorApplication.Exit(1);else throw;
            }
        }
        private static double ScopeInward(string side,double x,double z,double width,double depth)
        {
            return side=="north"?depth/2-z:side=="south"?z+depth/2:side=="east"?width/2-x:side=="west"?x+width/2:throw new Exception("Unknown actual gate side");
        }
        private static List<Vector2> InteractiveGatePrefix(JObject rawProfile,JObject rawSource,RoaSectorSurface.Profile p,RoaSectorSurface.Route source,out JObject evidence)
        {
            Need(p.zoneId=="z_09_10","Interactive source scope is explicit joined owner only");
            var rawPoints=(rawSource["points"] as JArray)?.OfType<JObject>().ToArray();
            Need(rawPoints!=null&&rawPoints.Length>1&&source.points!=null&&source.points.Length==rawPoints.Length,"Actual complete source points required");
            foreach(var pair in rawPoints.Select((v,i)=>new{v,i}))Need(pair.v.Value<float>("x")==source.points[pair.i].x&&pair.v.Value<float>("z")==source.points[pair.i].z,"Raw and actual runtime control points differ");
            var candidates=(rawProfile["gates"] as JArray).OfType<JObject>().Where(g=>{
                string side=g.Value<string>("side");var road=rawProfile["roads"].OfType<JObject>().Single(r=>r.Value<string>("id")=="gate_"+side);
                return source.id=="gate_"+side||JToken.DeepEquals(road["points"],rawSource["points"]);
            }).ToArray();
            Need(candidates.Length==1,"Route must identify exactly one actual source gate or identical gate centerline");
            var rawGate=candidates[0];string gateSide=rawGate.Value<string>("side");var gate=p.gates.Single(g=>g.side==gateSide);
            Need(gate.gate!=null&&gate.entry!=null&&gate.boundary!=null,"Actual interactive gate metadata required");
            double width=rawProfile.Value<double>("width"),depth=rawProfile.Value<double>("depth");Need((float)width==p.width&&(float)depth==p.depth,"Actual owner frame differs");
            int segment=-1;double fraction=double.NaN,x=double.NaN,z=double.NaN;
            for(int i=1;i<rawPoints.Length;i++){
                var a=rawPoints[i-1];var b=rawPoints[i];double ax=a.Value<double>("x"),az=a.Value<double>("z"),bx=b.Value<double>("x"),bz=b.Value<double>("z");
                double da=ScopeInward(gateSide,ax,az,width,depth),db=ScopeInward(gateSide,bx,bz,width,depth);
                if(db<=9&&da>9){fraction=(9-da)/(db-da);x=ax+(bx-ax)*fraction;z=az+(bz-az)*fraction;segment=i-1;break;}
                if(db==9){fraction=1;x=bx;z=bz;segment=i-1;break;}
            }
            Need(segment>=0,"Source lacks FIRST9m inward gate crossing");
            var expected=rawGate["gate"] as JObject;Need(expected!=null&&expected.Value<double>("x")==x&&expected.Value<double>("z")==z,"Actual raw gate is not first source crossing");
            Need((float)x==gate.gate.x&&(float)z==gate.gate.z,"Serialized runtime gate differs from actual source gate");
            var result=new List<Vector2>();for(int i=0;i<=segment;i++)result.Add(new Vector2(source.points[i].x,source.points[i].z));
            var last=new Vector2(gate.gate.x,gate.gate.z);if(result.Count==0||result[result.Count-1].x!=last.x||result[result.Count-1].y!=last.y)result.Add(last);
            Need(result.Count>1,"No finite interactive source prefix");foreach(var v in result)Need(Math.Abs(v.x)<p.width/2&&Math.Abs(v.y)<p.depth/2,"Interactive prefix leaves actual owned terrain before gate");
            evidence=new JObject{["mode"]="interactiveGatePrefix",["gateSide"]=gateSide,["firstInwardDistance"]=9,["sourceSegment"]=segment,["sourceSegmentFraction"]=fraction,["sourceOrientation"]="unchanged",["fullSourceSHA256"]=GoldenTokenSha(rawSource),["fullSourcePointsSHA256"]=GoldenTokenSha(rawSource["points"]),["fullSourceControls"]=rawPoints.Length,["includedControlPrefix"]=segment+1,["scopeStart"]=new JObject{["x"]=result[0].x,["z"]=result[0].y},["scopeEnd"]=new JObject{["x"]=last.x,["z"]=last.y},["actualGate"]=rawGate.DeepClone(),["actualGateMetadataMatched"]=true,["worldTransitionAcceptanceClaimed"]=false,["rawFullRouteStatisticsRemainRequired"]=true};return result;
        }
        private static List<Vector2> OwnedContiguousRoad(JObject rawSource,RoaSectorSurface.Profile p,RoaSectorSurface.Route source,out JObject evidence)
        {
            Need(p.zoneId=="z_09_10"&&new[]{"tesma_service_road_3","tract_main_3","tract_main_4"}.Contains(source.id),"Explicit nongate joined road scope required");
            Need(source.points!=null&&source.points.Length>1,"Actual nongate source controls required");
            var rawPoints=(rawSource["points"] as JArray)?.OfType<JObject>().ToArray();Need(rawPoints!=null&&rawPoints.Length==source.points.Length,"Complete raw nongate controls required");foreach(var pair in rawPoints.Select((v,i)=>new{v,i}))Need(pair.v.Value<float>("x")==source.points[pair.i].x&&pair.v.Value<float>("z")==source.points[pair.i].z,"Raw and runtime nongate controls differ");
            var result=new List<Vector2>();float halfX=p.width/2-9,halfZ=p.depth/2-9;int first=-1,last=-1;float firstT=0,lastT=0;
            for(int i=1;i<source.points.Length;i++){
                var a=new Vector2(source.points[i-1].x,source.points[i-1].z);var b=new Vector2(source.points[i].x,source.points[i].z);float low=0,high=1;
                for(int axis=0;axis<2;axis++){
                    float d=b[axis]-a[axis],half=axis==0?halfX:halfZ;
                    if(d==0){if(Mathf.Abs(a[axis])>half){low=1;high=0;}continue;}
                    float u=(-half-a[axis])/d,v=(half-a[axis])/d;low=Mathf.Max(low,Mathf.Min(u,v));high=Mathf.Min(high,Mathf.Max(u,v));
                }
                if(low>high){if(first>=0)break;continue;}
                if(low==high)continue;var begin=low==0?a:low==1?b:Vector2.Lerp(a,b,low);var end=high==1?b:high==0?a:Vector2.Lerp(a,b,high);
                if(first<0){first=i-1;firstT=low;result.Add(begin);}
                else Need(result[result.Count-1].x==begin.x&&result[result.Count-1].y==begin.y,"A disconnected source component cannot be concatenated");
                if(result[result.Count-1].x!=end.x||result[result.Count-1].y!=end.y)result.Add(end);last=i-1;lastT=high;if(high<1)break;
            }
            Need(result.Count>1&&first>=0,"No first contiguous owned source component");
            evidence=new JObject{["mode"]="ownedContiguousRoad",["inwardClipDistance"]=9,["sourceOrientation"]="unchanged",["firstSourceSegment"]=first,["firstSourceSegmentFraction"]=firstT,["lastSourceSegment"]=last,["lastSourceSegmentFraction"]=lastT,["fullSourceSHA256"]=GoldenTokenSha(rawSource),["fullSourcePointsSHA256"]=GoldenTokenSha(rawSource["points"]),["fullSourceControls"]=source.points.Length,["scopeStart"]=new JObject{["x"]=result[0].x,["z"]=result[0].y},["scopeEnd"]=new JObject{["x"]=result[result.Count-1].x,["z"]=result[result.Count-1].y},["laterDisconnectedComponentsNotConcatenated"]=true,["gateOrTransitionAcceptanceClaimed"]=false,["rawFullRouteStatisticsRemainRequired"]=true};return result;
        }
        private static JObject ProbeWheels(List<Vector2> path,string item,JObject vehicle)
        {
            var root=new GameObject("ActualSavedRoadWheelRig");
            try
            {
                var pose=new GameObject("GroundPose");pose.transform.SetParent(root.transform,false);
                var prefab=RoaApocalypseModels.Vehicle(item);
                RoaVehicleView view;
                string asset;
                if(prefab!=null){asset=AssetDatabase.GetAssetPath(prefab);view=RoaVehicleView.CreateFromPack(pose.transform,item,prefab);}
                else
                {
                    asset="Packages/com.realmofashes.models/vehicles/vehicle_motorcycle.glb";
                    Need(item=="motorcycle","Missing actual native vehicle prefab "+item);
                    var model=AssetDatabase.LoadAssetAtPath<GameObject>(asset);Need(model!=null,"Missing actual imported motorcycle");
                    view=RoaVehicleView.CreateFromModel(pose.transform,item,Object.Instantiate(model));
                }
                Need(view.Ready,"Native wheel rig did not initialize "+item);
                view.SetSolidHull(RoaVehicleCatalog.Hull.Parse((JObject)vehicle["hull"]));
                Quaternion slope=Quaternion.identity;float min=float.PositiveInfinity,max=float.NegativeInfinity,pitchDelta=0,lift=0;int samples=0;
                float speed=vehicle["tiers"].OfType<JObject>().Max(t=>t.Value<float>("speed"));
                Need(speed>0&&!float.IsInfinity(speed),"Invalid authored maximum speed "+item);
                // The center support uses the actual game surface path. Each tyre
                // is sampled by TryGroundPose and EditorWheelClearanceRange.
                float previousFeet=RoaZoneReliefProjection.GroundHeightAt(path[0].x,path[0].y);
                for(int segment=1;segment<path.Count;segment++)
                {
                    Vector2 a=path[segment-1],b=path[segment],direction=(b-a).normalized;
                    float run=Vector2.Distance(a,b);if(run<.000001f)continue;
                    int count=Mathf.Max(1,Mathf.CeilToInt(run/Mathf.Min(.5f,speed*.02f)));
                    Quaternion yaw=Quaternion.LookRotation(new Vector3(direction.x,0,direction.y));
                    for(int j=segment==1?0:1;j<=count;j++)
                    {
                        Vector2 at=Vector2.Lerp(a,b,j/(float)count);
                        float feet=RoaZoneReliefProjection.GroundHeightAt(at.x,at.y,previousFeet);previousFeet=feet;
                        Vector3 basePosition=new Vector3(at.x,feet,at.y);Quaternion previousSlope=slope;
                        root.transform.SetPositionAndRotation(basePosition,yaw);
                        int settle=samples==0?35:1;
                        for(int n=0;n<settle;n++)
                            Need(view.ApplyRiderGroundPose(pose.transform,Vector3.zero,basePosition,yaw,Quaternion.identity,.02f,ref slope,ref lift),"Actual ground pose unavailable "+item);
                        Need(!float.IsNaN(lift)&&!float.IsInfinity(lift),"Nonfinite actual ground pose");
                        if(samples>0)pitchDelta=Mathf.Max(pitchDelta,Quaternion.Angle(previousSlope,slope));
                        Vector2 clearance=view.EditorWheelClearanceRange();
                        Need(!float.IsNaN(clearance.x)&&!float.IsInfinity(clearance.x)&&!float.IsNaN(clearance.y)&&!float.IsInfinity(clearance.y),"Invalid tyre contacts");
                        min=Mathf.Min(min,clearance.x);max=Mathf.Max(max,clearance.y);samples++;
                        Need(clearance.x>=-.015f,"Actual tyre penetrates saved support: "+item+" "+clearance.x+" at "+at);
                        Need(clearance.y<=.08f,"Actual tyre loses saved road contact: "+item+" "+clearance.y+" at "+at);
                    }
                }
                Need(samples>1,"No measured tyre poses");
                return new JObject{["actualNativeModel"]=asset,["samples"]=samples,["authoredMaximumSpeed"]=speed,["poseDt"]=.02f,["minimumTyreClearance"]=min,["maximumTyreClearance"]=max,["maximumAdjacentPoseAngleDegrees"]=pitchDelta,["support"]="actual runtime ground path with imported wheel centers; no hull-grid wheel surrogate"};
            }
            finally{Object.DestroyImmediate(root);}
        }
        private static void Need(bool ok,string message){if(!ok)throw new InvalidOperationException(message);}
        private static void Write(string file,JObject value){Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file)));File.WriteAllText(file,value.ToString(Formatting.Indented)+"\n");}
    }
}
