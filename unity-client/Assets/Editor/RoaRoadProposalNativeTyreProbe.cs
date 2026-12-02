#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using Kromka;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object=UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    // Design diagnostic only. Never emits a ground cache, native bearing proof,
    // swept collision certificate, saved scene or production acceptance.
    public static class RoaRoadProposalNativeTyreProbe
    {
        static readonly string[] Items={"armyTruck","moped","motorcycle","pickup"};
        static string Hash(string file){using(var sha=SHA256.Create())return BitConverter.ToString(sha.ComputeHash(File.ReadAllBytes(file))).Replace("-","").ToLowerInvariant();}
        static void Need(bool yes,string message){if(!yes)throw new InvalidOperationException(message);}
        static JObject Vector(Vector3 v)=>new JObject{["x"]=v.x,["y"]=v.y,["z"]=v.z};
        static readonly BindingFlags Static=BindingFlags.NonPublic|BindingFlags.Static;
        static object Call(string method,params object[] args)=>typeof(RoaDryRoadNativePhysicalCapture).GetMethod(method,Static).Invoke(null,args);
        static T Field<T>(object value,string name)=>(T)value.GetType().GetField(name,BindingFlags.Public|BindingFlags.Instance).GetValue(value);
        static JObject SuspensionSnapshot(RoaVehicleView view)
        {
            var wheels=(System.Collections.IEnumerable)typeof(RoaVehicleView).GetField("_wheels",BindingFlags.NonPublic|BindingFlags.Instance).GetValue(view);var rows=new JArray();
            foreach(object wheel in wheels)
            {
                var node=Field<Transform>(wheel,"Node");var follower=Field<Transform>(wheel,"SuspensionFollower");Vector3 rest=node.parent.TransformPoint(Field<Vector3>(wheel,"RestLocalPosition")),delta=node.position-rest;
                var row=new JObject{["node"]=node.name,["worldCenter"]=Vector(node.position),["authoredRestWorldCenter"]=Vector(rest),["worldDisplacement"]=Vector(delta),["localScale"]=Vector(node.localScale)};
                if(follower!=null){Vector3 followerDelta=follower.position-follower.parent.TransformPoint(Field<Vector3>(wheel,"FollowerRestLocalPosition"));Need((followerDelta-delta).magnitude<.0001f,"Actual suspension follower lost wheel displacement");row["follower"]=new JObject{["node"]=follower.name,["worldPosition"]=Vector(follower.position),["worldDisplacement"]=Vector(followerDelta),["localScale"]=Vector(follower.localScale)};}rows.Add(row);
            }
            return new JObject{["wheels"]=rows,["maximumTravel"]=view.MaximumWheelSuspensionTravel,["maximumRequestedTravel"]=view.MaximumRequestedWheelSuspensionTravel,["saturatedWheelCount"]=view.SaturatedWheelSuspensionCount};
        }
        static JObject VisualInvariants(RoaVehicleView view)
        {
            var flags=BindingFlags.NonPublic|BindingFlags.Instance;var model=(Transform)typeof(RoaVehicleView).GetField("_model",flags).GetValue(view);var anchors=new JArray();
            foreach(string name in new[]{"_seat","_gripLeft","_gripRight","_pegLeft","_pegRight"}){var t=(Transform)typeof(RoaVehicleView).GetField(name,flags).GetValue(view);anchors.Add(new JObject{["role"]=name,["localPosition"]=Vector(t.localPosition)});}
            return new JObject{["anchors"]=anchors,["scales"]=new JArray(model.GetComponentsInChildren<Transform>(true).Select(t=>new JObject{["name"]=t.name,["scale"]=Vector(t.localScale)}))};
        }
        static void Check(JObject request)
        {
            var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach(JObject row in (JArray)request["bindings"]){string file=Path.GetFullPath(row.Value<string>("file"));Need(names.Add(file)&&Hash(file)==row.Value<string>("sha256"),"Changed/duplicate proposal dependency "+file);}
        }
        static string Bound(JObject request,string key)
        {
            var row=(JObject)request[key];string file=Path.GetFullPath(row.Value<string>("file"));
            Need(((JArray)request["bindings"]).OfType<JObject>().Count(r=>Path.GetFullPath(r.Value<string>("file"))==file&&r.Value<string>("sha256")==row.Value<string>("sha256"))==1,"Unbound proposal file "+key);return file;
        }
        static Mesh SavedCollider(JObject request,RoaSectorSurface.Profile profile)
        {
            string sceneFile=Bound(request,"savedScene"),meshFile=Bound(request,"savedMesh");
            string scenePath=KromkaLocationSceneCatalog.ScenePath(profile.locationId);
            Need(Path.GetFullPath(scenePath)==sceneFile,"Saved ground scene owner differs");
            var scene=EditorSceneManager.OpenPreviewScene(scenePath);
            try
            {
                var location=scene.GetRootGameObjects().SelectMany(root=>root.GetComponentsInChildren<RoaUnityLocationScene>(true)).Single();
                Need(location.LocationId==profile.locationId,"Published location identity differs");
                var collider=location.GroundRenderer.GetComponent<MeshCollider>();
                Need(collider!=null&&collider.enabled&&collider.sharedMesh!=null,"Missing enabled saved ground collider");
                Need(Path.GetFullPath(AssetDatabase.GetAssetPath(collider.sharedMesh))==meshFile,"Saved collider source differs");
                var mesh=Object.Instantiate(collider.sharedMesh);
                var vertices=mesh.vertices;
                Matrix4x4 toNative=location.transform.worldToLocalMatrix*collider.transform.localToWorldMatrix;
                for(int i=0;i<vertices.Length;i++)vertices[i]=toNative.MultiplyPoint3x4(vertices[i]);
                mesh.vertices=vertices;
                return mesh;
            }
            finally{EditorSceneManager.ClosePreviewScene(scene);}
        }
        public static void Run()
        {
            string output=Environment.GetEnvironmentVariable("ROA_ROAD_PROPOSAL_TYRE_OUT");var result=new JObject{["schema"]="roa.roadProposalNativeTyreDiagnostic.v1",["status"]="HOLD",["productionAccepted"]=false,["savedScenesChanged"]=false,["nativeBearingAccepted"]=false,["fullSweepCollisionAccepted"]=false};
            var meshes=new Dictionary<string,Mesh>();var heights=new Dictionary<string,RoaMeshSurfaceHeight>();var railHosts=new Dictionary<string,GameObject>();var covers=new Dictionary<string,RoaMeshSurfaceHeight>();var previous=RoaVehicleView.EditorGroundHeight;int exit=1;
            try
            {
                string requestFile=Environment.GetEnvironmentVariable("ROA_ROAD_PROPOSAL_TYRE_REQUEST");Need(!string.IsNullOrEmpty(requestFile)&&!string.IsNullOrEmpty(output)&&!File.Exists(output),"New explicit proposal request/output required");
                var request=JObject.Parse(File.ReadAllText(requestFile));string schema=request.Value<string>("schema");
                bool saved=schema=="roa.savedRoadProposalNativeTyreRequest.v1";
                Need(saved||schema=="roa.roadProposalNativeTyreRequest.v1","Unknown proposal schema");Check(request);string requestHash=Hash(requestFile);
                string catalogFile=Bound(request,"catalog"),fleetFile=Bound(request,"vehicleCatalog");
                var relief=Resources.Load<RoaGlobalMapRelief>(RoaGlobalMapRelief.ResourceKey);
                RoaSectorSurface.Profile[] profiles;
                JObject routeSample=null;
                if(saved)
                {
                    Need(string.IsNullOrEmpty(Environment.GetEnvironmentVariable("ROA_SURFACE_PREVIEW_INPUT")),"Saved sample may not override native terrain");
                    var profile=RoaFiniteRoadFormation.DecodeProfile(File.ReadAllText(catalogFile));
                    string runtimePath="Assets/Resources/RealmOfAshes/RuntimeSectors/"+profile.locationId+".json";
                    Need(Path.GetFullPath(runtimePath)==catalogFile&&((JArray)request["owners"]).Count==1,"Exact single saved runtime profile required");
                    routeSample=JObject.Parse(File.ReadAllText(Bound(request,"routeSample")));
                    Need(routeSample.Value<string>("locationId")==profile.locationId,"Saved sample location differs");
                    profiles=new[]{profile};
                    Mesh mesh=SavedCollider(request,profile);meshes.Add(profile.zoneId,mesh);
                    heights.Add(profile.zoneId,new RoaMeshSurfaceHeight(mesh));
                }
                else
                {
                    Need(Path.GetFullPath(Environment.GetEnvironmentVariable("ROA_SURFACE_PREVIEW_INPUT"))==catalogFile,"Wrong actual preview input");
                    var document=JObject.Parse(File.ReadAllText(catalogFile));profiles=RoaSectorSurface.AllProfiles.ToArray();
                    Need(profiles.Length==197&&profiles.Select(p=>p.zoneId).Distinct().Count()==197,"Full197 genuine candidate context required");
                    Need(profiles.All(p=>!p.hasGroundLattice&&string.IsNullOrEmpty(p.groundLattice?.geometryHash)),"Proposal must not import stale/production ground caches");
                    RoaSolvedDryRoadRetainingNativeStage.AssertActualRelief((JObject)document["relief"],relief);
                }
                var fleet=JObject.Parse(File.ReadAllText(fleetFile));Need(((JArray)fleet["vehicles"]).OfType<JObject>().Select(r=>r.Value<string>("itemId")).OrderBy(s=>s,StringComparer.Ordinal).SequenceEqual(Items),"Four actual native vehicle families required");
                var proof=new JArray();var coverage=new JArray();var failures=new JArray();
                foreach(JObject owner in (JArray)request["owners"])
                {
                    var p=profiles.Single(v=>v.zoneId==owner.Value<string>("zoneId"));Need(!p.legacyDam,"Golden legacy owner requires its dedicated actual constructor");
                    var routes=owner["routeIds"].Values<string>().ToArray();Need(routes.Length>0&&routes.Distinct().Count()==routes.Length&&routes.All(id=>p.roads.Count(r=>r.id==id)==1),"Unknown/duplicate actual proposal road");
                    if(saved)Need(routes.Length==1&&routeSample.Value<string>("roadId")==routes[0],"Saved road sample identity differs");
                    float Ground(float x,float z,float reference)
                    {
                        var q=p;float lx=x,lz=z;
                        if(Mathf.Abs(x)>p.width/2||Mathf.Abs(z)>p.depth/2)
                        {
                            double wx=p.mapMinX+(x/p.width+.5)*p.mapSpan,wy=p.mapMinY+(.5-z/p.depth)*p.mapSpan;
                            q=profiles.Where(v=>wx>=v.mapMinX-1e-8&&wx<=v.mapMinX+v.mapSpan+1e-8&&wy>=v.mapMinY-1e-8&&wy<=v.mapMinY+v.mapSpan+1e-8).OrderBy(v=>v.zoneId,StringComparer.Ordinal).FirstOrDefault();Need(q!=null&&!q.legacyDam,"Missing/legacy neighbouring wheel support");
                            lx=(float)((wx-q.mapMinX-q.mapSpan/2)/q.mapSpan*q.width);lz=(float)((q.mapMinY+q.mapSpan/2-wy)/q.mapSpan*q.depth);reference=float.IsNaN(reference)?reference:(reference/p.gain+p.datum-q.datum)*q.gain;
                        }
                        float h;
                        // Runtime prioritises the real tunnel cover triangles
                        // over rail/natural ground when the rider is on top.
                        if(q.railInfrastructure?.Length>0&&!railHosts.ContainsKey(q.zoneId))
                        {
                            var host=new GameObject("ProposalNativeRail_"+q.zoneId);railHosts.Add(q.zoneId,host);RoaSectorRailInfrastructure.Build(host.transform,q,relief);
                            var cover=host.GetComponentsInChildren<MeshFilter>(true).FirstOrDefault(f=>f.name==RoaSectorRailInfrastructure.CoverName);
                            if(cover!=null)covers.Add(q.zoneId,new RoaMeshSurfaceHeight(cover.sharedMesh));
                        }
                        if(covers.TryGetValue(q.zoneId,out var roofMesh)&&roofMesh.TryHeight(lx,lz,out float roof)&&(float.IsNaN(reference)||reference>=roof-2))
                        {h=roof;return ReferenceEquals(q,p)?h:(h/q.gain+q.datum-p.datum)*p.gain;}
                        if(!RoaSectorSurface.TryRailLayer(q,relief,lx,lz,reference,out h))
                        {
                            var bridge=RoaSectorSurface.BridgeAt(q,lx,lz);
                            if(bridge!=null)h=RoaSectorSurface.BridgeHeight(bridge,lx,lz);
                            else
                            {
                                if(!meshes.ContainsKey(q.zoneId)){var mesh=RoaSolvedDryRoadRetainingNativeStage.BuildActualGround(q,relief);meshes.Add(q.zoneId,mesh);heights.Add(q.zoneId,new RoaMeshSurfaceHeight(mesh));}
                                Need(heights[q.zoneId].TryHeight(lx,lz,out h),"Wheel outside actual indexed proposal soil");
                            }
                        }
                        return ReferenceEquals(q,p)?h:(h/q.gain+q.datum-p.datum)*p.gain;
                    }
                    RoaVehicleView.EditorGroundHeight=Ground;
                    foreach(string item in Items)
                    {
                        var row=((JArray)fleet["vehicles"]).OfType<JObject>().Single(r=>r.Value<string>("itemId")==item);object rig=Call("CreateRig",item,row);var root=Field<GameObject>(rig,"root");var pose=Field<GameObject>(rig,"pose");var view=Field<RoaVehicleView>(rig,"view");var hull=Field<RoaVehicleCatalog.Hull>(rig,"hull");var model=Field<JObject>(rig,"proof");proof.Add(model);var immutableVisualInvariants=VisualInvariants(view);
                        try
                        {
                            float speed=row["tiers"].OfType<JObject>().Max(r=>r.Value<float>("speed"));Need(speed>0&&!float.IsNaN(speed)&&!float.IsInfinity(speed),"Invalid native authored maximum speed");
                            foreach(string id in routes)foreach(bool reverse in new[]{false,true})
                            {
                                var route=p.roads.Single(r=>r.id==id);
                                var baseline=route.points?.Length>1?route.points:new[]{route.a,route.b};
                                var points=(saved?routeSample["points"].ToObject<RoaSectorSurface.Point[]>():baseline).Select(v=>v.Vector).ToArray();
                                if(saved)Need(points.Length>1&&points[0]==baseline[0].Vector&&baseline.Any(v=>v.Vector==points[^1])
                                    &&points.All(v=>Mathf.Abs(v.x)<p.width/2-5&&Mathf.Abs(v.z)<p.depth/2-5),"Saved sample must connect original interior route anchors");
                                if(reverse)Array.Reverse(points);
                                Quaternion slope=Quaternion.identity;float liftNow=0,yawRate=0,lastYaw=0,station=0,min=float.PositiveInfinity,max=float.NegativeInfinity,maxLean=0;int count=0,bad=0,saturatedSuspensionPoses=0;float maximumSuspensionTravel=0,maximumRequestedSuspensionTravel=0;
                                Vector3 worstAt=Vector3.zero;Quaternion worstYaw=Quaternion.identity,worstSlope=Quaternion.identity;float worstLean=0,worstStation=0,worstLift=0;JObject worstSuspension=null;
                                for(int segment=1;segment<points.Length;segment++)
                                {
                                    Vector3 delta=points[segment]-points[segment-1];delta.y=0;float length=delta.magnitude;Need(length>1e-6f,"Degenerate real proposal route");int n=Mathf.Max(1,Mathf.CeilToInt(length/.0625f));Quaternion yaw=Quaternion.LookRotation(delta.normalized);float angle=yaw.eulerAngles.y;
                                    for(int j=segment==1?0:1;j<=n;j++)
                                    {
                                        float dt=Mathf.Min(.02f,length/n/speed),rate=count==0?0:Mathf.DeltaAngle(lastYaw,angle)/dt;lastYaw=angle;yawRate=Mathf.Lerp(yawRate,Mathf.Clamp(rate,-400,400),1-Mathf.Exp(-8*dt));float lean=view.Step(speed,yawRate,dt);maxLean=Mathf.Max(maxLean,Mathf.Abs(lean));Quaternion leanRotation=Quaternion.Euler(0,0,lean);
                                        Vector3 at=Vector3.Lerp(points[segment-1],points[segment],j/(float)n);
                                        // Saved route controls are the rider coordinates used by
                                        // the server's state ACK. Proposal geometry uses the axle.
                                        if(!saved)at-=yaw*hull.LocalPivot;
                                        at.y=Ground(at.x,at.z,float.NaN);float lift=0;int settle=count==0?40:1;
                                        root.transform.SetPositionAndRotation(at,yaw);
                                        if(saved)
                                        {
                                            for(int k=0;k<settle;k++)
                                                Need(view.ApplyRiderGroundPose(pose.transform,Vector3.zero,at,yaw,leanRotation,count==0?.02f:dt,ref slope,ref liftNow),"Saved runtime suspension unavailable");
                                        }
                                        else
                                        {
                                            for(int k=0;k<settle;k++)Need(view.TryGroundPose(at,yaw,slope,leanRotation,count==0?.02f:dt,out slope,out lift),"Actual native suspension unavailable");
                                            liftNow=lift>liftNow?lift:Mathf.Lerp(liftNow,lift,1-Mathf.Exp(-10*dt));
                                            pose.transform.localPosition=Vector3.up*liftNow;pose.transform.localRotation=slope*leanRotation;
                                            view.ApplyWheelSuspension();
                                        }
                                        maximumSuspensionTravel=Mathf.Max(maximumSuspensionTravel,view.MaximumWheelSuspensionTravel);maximumRequestedSuspensionTravel=Mathf.Max(maximumRequestedSuspensionTravel,view.MaximumRequestedWheelSuspensionTravel);if(view.SaturatedWheelSuspensionCount>0)saturatedSuspensionPoses++;
                                        Vector2 contact=view.EditorWheelClearanceRange();Need(!float.IsNaN(contact.x)&&!float.IsInfinity(contact.x)&&!float.IsNaN(contact.y)&&!float.IsInfinity(contact.y),"Nonfinite real native tyre clearance");
                                        if(contact.y>max){worstAt=at;worstYaw=yaw;worstSlope=slope;worstLean=lean;worstStation=station+j*length/n;worstLift=liftNow;worstSuspension=SuspensionSnapshot(view);}
                                        min=Mathf.Min(min,contact.x);max=Mathf.Max(max,contact.y);count++;
                                        if(contact.x<-.015f||contact.y>.08f){bad++;if(bad<=8)failures.Add(new JObject{["zoneId"]=p.zoneId,["routeId"]=id,["itemId"]=item,["reverse"]=reverse,["station"]=station+j*length/n,["min"]=contact.x,["max"]=contact.y});}
                                    }
                                    station+=length;
                                }
                                // Attribute the worst recorded pose without
                                // changing the real moving-pose verdict above.
                                Quaternion settled=worstSlope;float settledLift=0;var worstLeanRotation=Quaternion.Euler(0,0,worstLean);
                                for(int k=0;k<160;k++)Need(view.TryGroundPose(worstAt,worstYaw,settled,worstLeanRotation,.02f,out settled,out settledLift),"Actual settled native suspension unavailable");
                                root.transform.SetPositionAndRotation(worstAt,worstYaw);pose.transform.localPosition=Vector3.up*settledLift;pose.transform.localRotation=settled*worstLeanRotation;view.ApplyWheelSuspension();var settledContact=view.EditorWheelClearanceRange();
                                Need(JToken.DeepEquals(immutableVisualInvariants,VisualInvariants(view)),"Authored scales or rider anchors changed during suspension");
                                var attribution=new JObject{["station"]=worstStation,["feet"]=Vector(worstAt),["yawDegrees"]=worstYaw.eulerAngles.y,["recordedSlopeDegrees"]=Vector(worstSlope.eulerAngles),["recordedLift"]=worstLift,["recordedLeanDegrees"]=worstLean,["settledSamePoseSlopeDegrees"]=Vector(settled.eulerAngles),["settledSamePoseLift"]=settledLift,["settledSamePoseMinimumTyreClearance"]=settledContact.x,["settledSamePoseMaximumTyreClearance"]=settledContact.y,["actualMovingSuspension"]=worstSuspension,["actualSettledSuspension"]=SuspensionSnapshot(view),["authoredScalesAndAnchorLocalPosesPreserved"]=true,["settledMaximumWheelSuspensionTravel"]=view.MaximumWheelSuspensionTravel,["settledSaturatedWheelSuspensionCount"]=view.SaturatedWheelSuspensionCount,["movingVerdictUnchanged"]=true};
                                coverage.Add(new JObject{["zoneId"]=p.zoneId,["routeId"]=id,["itemId"]=item,["reverse"]=reverse,["poses"]=count,["unsupportedPoses"]=bad,["minimumTyreClearance"]=min,["maximumTyreClearance"]=max,["maximumRecordedAbsoluteLeanDeg"]=maxLean,["speed"]=speed,["maximumWheelSuspensionTravel"]=maximumSuspensionTravel,["maximumRequestedWheelSuspensionTravel"]=maximumRequestedSuspensionTravel,["saturatedSuspensionPoses"]=saturatedSuspensionPoses,["worstPoseAttribution"]=attribution});
                            }
                        }
                        finally{Object.DestroyImmediate(root);}
                        Call("VerifyDiscovered",model);
                    }
                }
                Check(request);Need(Hash(requestFile)==requestHash,"Proposal request changed");result["requestSHA256"]=requestHash;result["catalogSHA256"]=Hash(catalogFile);result["vehicleCatalogSHA256"]=Hash(fleetFile);result["nativeModels"]=proof;result["coverage"]=coverage;result["failures"]=failures;result["indexedGroundOwners"]=new JArray(meshes.Keys.OrderBy(s=>s,StringComparer.Ordinal));result["designMeshOnly"]=!saved;result["runtimeSuspensionUsed"]=saved;result["routeCoordinateFrame"]=saved?"riderWorld":"rearAxleWorld";result["status"]=failures.Count==0
                    ?saved?"PASS_RECORDED_SAVED_RUNTIME_TYRE_SUPPORT":"PASS_RECORDED_NATIVE_TYRE_DESIGN_DIAGNOSTIC"
                    :"HOLD_RECORDED_NATIVE_TYRE_SUPPORT";exit=failures.Count==0?0:1;
            }
            catch(Exception error){result["error"]=error.ToString();Debug.LogException(error);}
            finally
            {
                // Preserve the actual buffers already used above, including on
                // contact HOLD. No mesh/height rebuild or acceptance is minted.
                var actualGround=new JArray();
                foreach(var pair in meshes.OrderBy(p=>p.Key,StringComparer.Ordinal))
                {
                    Vector3[] vertices=pair.Value.vertices;int[] indices=pair.Value.triangles;
                    actualGround.Add(new JObject{["zoneId"]=pair.Key,["coordinateFrame"]="owner-native",["unityVersion"]=Application.unityVersion,["meshSHA256"]=RoaSolvedDryRoadRetaining.MeshHash(vertices,indices),["vertexCount"]=vertices.Length,["triangleCount"]=indices.Length/3,["vertexFloat32BitsXYZ"]=new JArray(vertices.SelectMany(v=>new[]{BitConverter.ToUInt32(BitConverter.GetBytes(v.x),0),BitConverter.ToUInt32(BitConverter.GetBytes(v.y),0),BitConverter.ToUInt32(BitConverter.GetBytes(v.z),0)})),["triangleIndices"]=JArray.FromObject(indices)});
                }
                result["actualIndexedGroundMeshes"]=actualGround;
                RoaVehicleView.EditorGroundHeight=previous;foreach(var host in railHosts.Values)Object.DestroyImmediate(host);foreach(var mesh in meshes.Values)Object.DestroyImmediate(mesh);
                if(!string.IsNullOrEmpty(output)&&!File.Exists(output)){string target=Path.GetFullPath(output),repo=Path.GetFullPath(Path.Combine(Application.dataPath,"../.."));Need(!target.StartsWith(repo+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase),"External output only");File.WriteAllText(target,result.ToString(Newtonsoft.Json.Formatting.None)+"\n");}
                if(Application.isBatchMode)EditorApplication.Exit(exit);
            }
        }
    }
}
#endif
