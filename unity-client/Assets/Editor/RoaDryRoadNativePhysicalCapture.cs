#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using Kromka;
using Kromka.Authoring;
using Kromka.EditorTools;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using static RealmOfAshes.World.RoaSolvedDryRoadRetaining;
using Object=UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    // Native construction input, not controller/whole-world acceptance. Every
    // scene is transient; the pending retainer renderer is never invoked.
    public static partial class RoaDryRoadNativePhysicalCapture
    {
        private static readonly string[] Items={"armyTruck","moped","motorcycle","pickup"};
        private static readonly int[] BoxFaces={0,2,1,0,3,2,4,5,6,4,6,7,0,1,5,0,5,4,1,2,6,1,6,5,2,3,7,2,7,6,3,0,4,3,4,7};
        private const string Mode="native-after-terrain-props-only-recorded-runtime-motion";
        private static string FileHash(string f)=>BytesHash(File.ReadAllBytes(f));
        private static JObject V(Vector3 v)=>new JObject{["x"]=v.x,["y"]=v.y,["z"]=v.z};
        private static JObject Q(Quaternion q)=>new JObject{["x"]=q.x,["y"]=q.y,["z"]=q.z,["w"]=q.w};
        private static JObject Volume(ConvexVolume v)=>new JObject{["id"]=v.id,["vertices"]=new JArray(v.vertices.Select(V)),["indices"]=JArray.FromObject(v.indices)};
        private static string Bound(JObject request,JObject row)
        {
            Require(row!=null,"missing physical capture binding");string f=Path.GetFullPath(row.Value<string>("file")),h=row.Value<string>("sha256");
            Require((request["bindings"] as JArray)?.OfType<JObject>().Count(b=>Path.GetFullPath(b.Value<string>("file"))==f&&b.Value<string>("sha256")==h)==1&&FileHash(f)==h,"unbound/changed physical input "+f);return f;
        }
        private static void CheckBindings(JObject request)
        {
            Require(request["bindings"] is JArray rows&&rows.Count>0,"physical capture dependencies missing");var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach(JObject r in (JArray)request["bindings"]){string f=Path.GetFullPath(r.Value<string>("file"));Require(seen.Add(f)&&FileHash(f)==r.Value<string>("sha256"),"changed/duplicate physical dependency");}
        }
        private static void WriteNew(string file,JObject value)
        {
            file=Path.GetFullPath(file);string repo=Path.GetFullPath(Path.Combine(Application.dataPath,"../.."));Require(!file.StartsWith(repo+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)&&!File.Exists(file),"physical outputs must be new and external");Directory.CreateDirectory(Path.GetDirectoryName(file));using(var s=new FileStream(file,FileMode.CreateNew,FileAccess.Write))using(var w=new StreamWriter(s,new UTF8Encoding(false)))w.Write(value.ToString(Newtonsoft.Json.Formatting.None)+"\n");
        }
        private static string PhysicalPath(string asset)
        {
            if(asset.StartsWith("Packages/",StringComparison.Ordinal)){var package=UnityEditor.PackageManager.PackageInfo.FindForAssetPath(asset);Require(package!=null,"unknown imported package "+asset);return Path.Combine(package.resolvedPath,asset.Substring(("Packages/"+package.name+"/").Length));}
            return Path.GetFullPath(asset);
        }
        internal static JObject AssetProof(string asset)
        {
            Require(!string.IsNullOrEmpty(asset),"native mesh has no imported asset identity");var rows=new JArray();
            foreach(string name in AssetDatabase.GetDependencies(asset,true).OrderBy(x=>x,StringComparer.Ordinal))
            {
                if(name.StartsWith("Resources/unity_builtin_extra",StringComparison.Ordinal)||name.StartsWith("Library/unity default resources",StringComparison.Ordinal)){rows.Add(new JObject{["asset"]=name,["builtinUnityVersion"]=Application.unityVersion});continue;}
                string file=PhysicalPath(name);Require(File.Exists(file),"unresolved native imported dependency "+name);rows.Add(new JObject{["asset"]=name,["file"]=file,["sha256"]=FileHash(file),["metaSHA256"]=File.Exists(file+".meta")?FileHash(file+".meta"):null});
            }
            return new JObject{["asset"]=asset,["importDependencyHash"]=AssetDatabase.GetAssetDependencyHash(asset).ToString(),["dependencies"]=rows};
        }
        private static void VerifyDiscovered(JObject root)
        {
            foreach(var row in root.DescendantsAndSelf().OfType<JObject>())
            {
                if(row["file"]!=null&&row["sha256"]!=null){string f=row.Value<string>("file");Require(FileHash(f)==row.Value<string>("sha256")&&((string)row["metaSHA256"]==null||FileHash(f+".meta")==row.Value<string>("metaSHA256")),"native imported source changed during capture "+f);}
                if(row["asset"]!=null&&row["importDependencyHash"]!=null)Require(AssetDatabase.GetAssetDependencyHash(row.Value<string>("asset")).ToString()==row.Value<string>("importDependencyHash"),"native importer dependency epoch changed");
            }
        }
        // Read original native Float32 positions even when imported meshes have
        // Read/Write disabled. No importer flag or original asset is changed.
        internal static Vector3[] Positions(Mesh mesh)
        {
            Require(mesh!=null,"missing native mesh");if(mesh.isReadable)return mesh.vertices;
            using(var data=Mesh.AcquireReadOnlyMeshData(mesh))
            {
                var m=data[0];Require(m.GetVertexAttributeFormat(VertexAttribute.Position)==VertexAttributeFormat.Float32&&m.GetVertexAttributeDimension(VertexAttribute.Position)==3,"unsupported native vertex format");int stream=m.GetVertexAttributeStream(VertexAttribute.Position),offset=m.GetVertexAttributeOffset(VertexAttribute.Position),stride=m.GetVertexBufferStride(stream);var bytes=m.GetVertexData<byte>(stream);var result=new Vector3[m.vertexCount];
                float Read(int at){int bits=bytes[at]|bytes[at+1]<<8|bytes[at+2]<<16|bytes[at+3]<<24;return BitConverter.Int32BitsToSingle(bits);}
                for(int i=0;i<result.Length;i++){int at=i*stride+offset;result[i]=new Vector3(Read(at),Read(at+4),Read(at+8));}return result;
            }
        }
        internal static int[] NativeCollisionIndices(Mesh mesh)
        {
            Require(mesh!=null,"native collision mesh absent");var result=new List<int>();
            using(var data=Mesh.AcquireReadOnlyMeshData(mesh))for(int si=0;si<mesh.subMeshCount;si++)
            {
                var sub=data[0].GetSubMesh(si);Require(sub.topology==MeshTopology.Triangles&&sub.indexCount%3==0,"native collision part is not complete triangles");
                for(int i=0;i<sub.indexCount;i++){int at=sub.indexStart+i;result.Add((mesh.indexFormat==IndexFormat.UInt16?data[0].GetIndexData<ushort>()[at]:(int)data[0].GetIndexData<uint>()[at])+sub.baseVertex);}
            }
            Require(result.Count>0&&result.All(i=>i>=0&&i<mesh.vertexCount),"native collision indices invalid");return result.ToArray();
        }
        internal static bool NativeCollisionFinishQuad(Vector3[] raw,int[] indices)
        {
            return raw.Length==4&&indices.SequenceEqual(new[]{0,2,1,1,2,3})&&raw.All(v=>v.y==RoaUrbanGroundPresentation.SurfaceLift)&&
                raw[0].x==raw[2].x&&raw[1].x==raw[3].x&&raw[0].z==raw[1].z&&raw[2].z==raw[3].z&&raw[1].x>raw[0].x&&raw[2].z>raw[0].z;
        }
        internal static string NativeCollisionReferenceHash(JObject row)
        {
            var matrix=row["localToWorld"] as JArray;Require(matrix?.Count==16,"native collision matrix incomplete");
            return Hash(w=>{foreach(string key in new[]{"schema","objectId","model","asset","guid","meshName","assetProofSHA256","worldIndexedMeshHash"})Text(w,row.Value<string>(key));w.Write(row.Value<long>("localFileId"));w.Write(row.Value<int>("vertexCount"));w.Write(row.Value<int>("indexCount"));w.Write(row.Value<bool>("isRootMeshFilter"));w.Write(row.Value<bool>("surfaceOnly"));foreach(var value in matrix){float f=value.Value<float>();Require(Finite(f),"nonfinite native collision frame");w.Write(f);}});
        }
        private static JObject NativeCollisionReference(string id,string model,MeshFilter filter,JObject assetProof,Vector3[] raw,Vector3[] world,int[] indices,Matrix4x4 matrix,bool rootFilter,bool surfaceOnly)
        {
            string asset=AssetDatabase.GetAssetPath(filter.sharedMesh);Require(AssetDatabase.TryGetGUIDAndLocalFileIdentifier(filter.sharedMesh,out string guid,out long localId)&&!string.IsNullOrEmpty(guid),"native collision mesh has no exact persistent subasset identity");
            Require(asset==assetProof.Value<string>("asset")&&world.Length==raw.Length&&indices.Length>0,"native collision reference differs from actual part");var cells=new JArray();for(int cell=0;cell<16;cell++)cells.Add(matrix[cell]);
            var result=new JObject{["schema"]="roa.actualNativeCollisionMeshReference.v1",["objectId"]=id,["model"]=model,["asset"]=asset,["guid"]=guid,["localFileId"]=localId,["meshName"]=filter.sharedMesh.name,["assetProof"]=assetProof.DeepClone(),["assetProofSHA256"]=BytesHash(Encoding.UTF8.GetBytes(assetProof.ToString(Newtonsoft.Json.Formatting.None))),["localToWorld"]=cells,["worldIndexedMeshHash"]=MeshHash(world,indices),["vertexCount"]=world.Length,["indexCount"]=indices.Length,["isRootMeshFilter"]=rootFilter,["surfaceOnly"]=surfaceOnly};
            result["sourceRefHash"]=NativeCollisionReferenceHash(result);return result;
        }
        private static Vector3[] Corners(Bounds b)
        {return new[]{new Vector3(b.min.x,b.min.y,b.min.z),new Vector3(b.max.x,b.min.y,b.min.z),new Vector3(b.max.x,b.min.y,b.max.z),new Vector3(b.min.x,b.min.y,b.max.z),new Vector3(b.min.x,b.max.y,b.min.z),new Vector3(b.max.x,b.max.y,b.min.z),new Vector3(b.max.x,b.max.y,b.max.z),new Vector3(b.min.x,b.max.y,b.max.z)};}
        private static ConvexVolume Box(string id,Vector3[] points,Quaternion frame,float expansion)
        {
            Require(points.Length>0&&Finite(expansion)&&expansion>=0,"invalid swept bound");var inverse=Quaternion.Inverse(frame);var b=new Bounds(inverse*points[0],Vector3.zero);foreach(var p in points)b.Encapsulate(inverse*p);b.Expand(2*expansion+0.00002f);return new ConvexVolume{id=id,vertices=Corners(b).Select(p=>frame*p).ToArray(),indices=BoxFaces};
        }
        // For nested shortest quaternion paths, ||p''|| <= R*(sum angles)^2.
        // Linear endpoint-chord deviation on t in[0,1] is <= ||p''||/8.
        // This bounds the WHOLE recorded interpolated interval, not 9 probes.
        public static float RotationChordBound(float radius,float angularPathRadians)
        {Require(Finite(radius)&&Finite(angularPathRadians)&&radius>=0&&angularPathRadians>=0,"invalid rotational sweep");return radius*angularPathRadians*angularPathRadians/8;}
        private sealed class Rig
        {
            public GameObject root,pose;public RoaVehicleView view;public RoaVehicleCatalog.Hull hull;public MeshFilter[] filters;public Transform[] joints;public float radius;public JObject proof;
        }
        private static Rig CreateRig(string item,JObject row)
        {
            var r=new Rig{root=new GameObject("NativeCapture_"+item),hull=RoaVehicleCatalog.Hull.Parse(row["hull"] as JObject)};r.pose=new GameObject("ActualRidePose");r.pose.transform.SetParent(r.root.transform,false);var prefab=RoaApocalypseModels.Vehicle(item);string asset;
            if(prefab!=null){asset=AssetDatabase.GetAssetPath(prefab);r.view=RoaVehicleView.CreateFromPack(r.pose.transform,item,prefab);}
            else{Require(item=="motorcycle","missing runtime native vehicle factory "+item);asset="Packages/com.realmofashes.models/vehicles/vehicle_motorcycle.glb";var model=AssetDatabase.LoadAssetAtPath<GameObject>(asset);Require(model!=null,"missing actual imported motorcycle");r.view=RoaVehicleView.CreateFromModel(r.pose.transform,item,Object.Instantiate(model));}
            Require(r.view.Ready&&r.hull.Valid,"native vehicle rig not ready "+item);r.view.SetSolidHull(r.hull);r.filters=r.view.GetComponentsInChildren<MeshFilter>(true).Where(f=>f.sharedMesh!=null&&f.GetComponent<MeshRenderer>()?.enabled==true&&f.gameObject.activeInHierarchy).ToArray();Require(r.filters.Length>0,"native vehicle has no visible mesh");Require(!r.view.GetComponentsInChildren<SkinnedMeshRenderer>(true).Any(s=>s.enabled&&s.gameObject.activeInHierarchy),"unaccounted deforming vehicle skin");r.joints=r.view.GetComponentsInChildren<Transform>(true);
            var meshes=new JArray();foreach(var f in r.filters)
            {
                meshes.Add(AssetProof(AssetDatabase.GetAssetPath(f.sharedMesh)));float bound=Corners(f.sharedMesh.bounds).Max(p=>p.magnitude);Transform t=f.transform;
                while(t!=r.root.transform){Vector3 s=t.localScale;Require(s.x>0&&s.y>0&&s.z>0,"invalid native vehicle scale");bound=bound*Mathf.Max(s.x,s.y,s.z)+t.localPosition.magnitude;t=t.parent;Require(t!=null,"native model leaves rig frame");}r.radius=Mathf.Max(r.radius,bound);
            }
            var wheelRows=new JArray();var wheels=typeof(RoaVehicleView).GetField("_wheels",BindingFlags.NonPublic|BindingFlags.Instance)?.GetValue(r.view) as IEnumerable;Require(wheels!=null,"actual runtime wheel inventory unavailable");
            foreach(var wheel in wheels){var type=wheel.GetType();var node=type.GetField("Node").GetValue(wheel) as Transform;var centre=(Vector3)type.GetField("Center").GetValue(wheel);float radius=(float)type.GetField("Radius").GetValue(wheel);Require(node!=null&&radius>0,"invalid actual wheel");wheelRows.Add(new JObject{["node"]=node.name,["center"]=V(centre),["radius"]=radius});}
            Require(wheelRows.Count>=2,"native wheel coverage incomplete");r.proof=new JObject{["itemId"]=item,["runtimeKind"]=r.view.Kind,["model"]=AssetProof(asset),["nativeMeshAssets"]=meshes,["actualWheels"]=wheelRows,["nativeScalePreserved"]=true,["radiusUpperBound"]=r.radius};return r;
        }
        private static Vector3[] Visual(Rig r)=>r.filters.SelectMany(f=>Corners(f.sharedMesh.bounds).Select(p=>f.transform.TransformPoint(p))).ToArray();
        private static Vector3[] Hull(Rig r,Vector3 feet,Quaternion yaw)=>Corners(new Bounds(r.hull.LocalCenter,r.hull.Size)).Select(v=>feet+yaw*v).ToArray();
        private sealed class Pose
        {public Vector3 feet;public Quaternion yaw,rotation;public Quaternion[] joints;public Vector3[] visual,hull;public float station,lift;}
        private static float JointPath(Rig rig,Pose a,Pose b)
        {
            float maximum=0;for(int i=0;i<rig.joints.Length;i++){float sum=0;Transform t=rig.joints[i];while(t!=rig.root.transform){if(t==rig.pose.transform)sum+=Quaternion.Angle(a.rotation,b.rotation)*Mathf.Deg2Rad;else{int at=Array.IndexOf(rig.joints,t);if(at>=0)sum+=Quaternion.Angle(a.joints[at],b.joints[at])*Mathf.Deg2Rad;}t=t.parent;}maximum=Mathf.Max(maximum,sum);}return maximum+Quaternion.Angle(a.yaw,b.yaw)*Mathf.Deg2Rad;
        }
        private static JObject CaptureTraffic(RoaSectorSurface.Profile p,Mesh after,JObject fleet,Func<float,float,float,float> ground,JArray sourceProof,Action<Rig,Pose,Pose,ConvexVolume,ConvexVolume> intervalObserver=null)
        { return CaptureTraffic(p,after,fleet,ground,sourceProof,p.dryRoadCutRetaining.sourceRouteIds,intervalObserver); }
        private static JObject CaptureTraffic(RoaSectorSurface.Profile p,Mesh after,JObject fleet,Func<float,float,float,float> ground,JArray sourceProof,IReadOnlyList<string> sourceRouteIds,Action<Rig,Pose,Pose,ConvexVolume,ConvexVolume> intervalObserver=null)
        {
            Require(sourceRouteIds!=null&&sourceRouteIds.Count>0&&sourceRouteIds.SequenceEqual(sourceRouteIds.Distinct().OrderBy(s=>s,StringComparer.Ordinal)),"explicit physical traffic route IDs must be sorted, unique and nonempty");
            foreach(string id in sourceRouteIds)Require((p.roads??Array.Empty<RoaSectorSurface.Route>()).Count(r=>r.id==id&&(r.type=="road"||r.type=="track"))==1,"unknown physical traffic route "+id);
            var volumes=new JArray();var modelProof=new JArray();var coverage=new JArray();float step=.0625f;int poses=0;
            foreach(string item in Items)
            {
                var row=((JArray)fleet["vehicles"]).OfType<JObject>().Single(v=>v.Value<string>("itemId")==item);Rig rig=CreateRig(item,row);modelProof.Add(rig.proof);
                try
                {
                    float speed=row["tiers"].OfType<JObject>().Max(t=>t.Value<float>("speed"));Require(speed>0&&Finite(speed),"invalid actual maximum vehicle speed");
                    foreach(string id in sourceRouteIds)foreach(bool reverse in new[]{false,true})
                    {
                        var route=p.roads.Single(r=>r.id==id);var points=(route.points?.Length>1?route.points:new[]{route.a,route.b}).Select(v=>v.Vector).ToArray();if(reverse)Array.Reverse(points);Require(points.Length>=2,"empty actual road");
                        Quaternion slope=Quaternion.identity;float rideLift=0,yawRate=0,lastYaw=0,station=0,maxLean=0;Pose previous=null;int start=poses,intervals=0;float minWheel=float.PositiveInfinity,maxWheel=float.NegativeInfinity;
                        for(int segment=1;segment<points.Length;segment++)
                        {
                            Vector3 delta=points[segment]-points[segment-1];delta.y=0;float length=delta.magnitude;Require(length>1e-6f,"degenerate native route source segment");int n=Mathf.Max(1,Mathf.CeilToInt(length/step));Quaternion yaw=Quaternion.LookRotation(delta.normalized);float angle=yaw.eulerAngles.y;
                            for(int j=segment==1?0:1;j<=n;j++)
                            {
                                float dt=Mathf.Min(.02f,length/n/speed),rate=previous==null?0:Mathf.DeltaAngle(lastYaw,angle)/dt;lastYaw=angle;yawRate=Mathf.Lerp(yawRate,Mathf.Clamp(rate,-400,400),1-Mathf.Exp(-8*dt));float lean=rig.view.Step(speed,yawRate,dt);maxLean=Mathf.Max(maxLean,Mathf.Abs(lean));Quaternion leanRotation=Quaternion.Euler(0,0,lean);
                                Vector3 at=Vector3.Lerp(points[segment-1],points[segment],j/(float)n)-yaw*rig.hull.LocalPivot;at.y=ground(at.x,at.z,float.NaN);
                                float lift=0;int settle=previous==null?40:1;for(int k=0;k<settle;k++)Require(rig.view.TryGroundPose(at,yaw,slope,leanRotation,previous==null?.02f:dt,out slope,out lift),"runtime native suspension unavailable");rideLift=lift>rideLift?lift:Mathf.Lerp(rideLift,lift,1-Mathf.Exp(-10*dt));
                                rig.root.transform.SetPositionAndRotation(at,yaw);rig.pose.transform.localPosition=Vector3.up*rideLift;rig.pose.transform.localRotation=slope*leanRotation;
                                rig.view.ApplyWheelSuspension();
                                if(rig.view.SaturatedWheelSuspensionCount>0&&rideLift>lift)
                                {
                                    rideLift=lift;rig.pose.transform.localPosition=Vector3.up*rideLift;rig.view.ApplyWheelSuspension();
                                }
                                if(rig.view.SaturatedWheelSuspensionCount>0)
                                {
                                    Quaternion smoothedSlope=slope;float smoothedLift=rideLift,smoothedRequiredLift=lift,smoothedDemand=rig.view.MaximumRequestedWheelSuspensionTravel;
                                    Require(rig.view.TryGroundPose(at,yaw,smoothedSlope,leanRotation,dt,out Quaternion contactSlope,out float contactLift,true),"runtime native contact plane unavailable");
                                    slope=contactSlope;rideLift=contactLift;lift=contactLift;rig.pose.transform.localPosition=Vector3.up*rideLift;rig.pose.transform.localRotation=slope*leanRotation;rig.view.ApplyWheelSuspension();
                                    if(!(rig.view.MaximumRequestedWheelSuspensionTravel<smoothedDemand))
                                    {
                                        slope=smoothedSlope;rideLift=smoothedLift;lift=smoothedRequiredLift;rig.pose.transform.localPosition=Vector3.up*rideLift;rig.pose.transform.localRotation=slope*leanRotation;rig.view.ApplyWheelSuspension();
                                    }
                                }
                                Vector2 contact=rig.view.EditorWheelClearanceRange();Require(Finite(contact.x)&&Finite(contact.y),"nonfinite native tyre contact");minWheel=Mathf.Min(minWheel,contact.x);maxWheel=Mathf.Max(maxWheel,contact.y);if(!(contact.x>=-.015f&&contact.y<=.08f))
                                {
                                    var actualWheelRows=new JArray();var actualWheels=typeof(RoaVehicleView).GetField("_wheels",BindingFlags.NonPublic|BindingFlags.Instance).GetValue(rig.view) as IEnumerable;
                                    float cosTilt=Mathf.Max(.64f,Mathf.Cos(Quaternion.Angle(Quaternion.identity,rig.view.transform.parent.localRotation)*Mathf.Deg2Rad));
                                    foreach(var wheel in actualWheels)
                                    {
                                        var wheelType=wheel.GetType();var node=(Transform)wheelType.GetField("Node").GetValue(wheel);float radius=(float)wheelType.GetField("Radius").GetValue(wheel);Vector3 center=node.position;float sampledGround=ground(center.x,center.z,center.y);var restField=wheelType.GetField("RestLocalPosition");
                                        actualWheelRows.Add(new JObject{{"node",node.name},{"actualPosition",V(center)},{"radius",radius},{"sampledGround",sampledGround},{"actualClearance",center.y-radius/cosTilt-sampledGround},{"actualLocalPosition",V(node.localPosition)},{"authoredRestLocalPosition",restField==null?null:V((Vector3)restField.GetValue(wheel))},{"authoredRestWorldPosition",restField==null?null:V(node.parent.TransformPoint((Vector3)restField.GetValue(wheel)))}});
                                    }
                                    var tyreHold=new JObject{{"owner",p.zoneId},{"item",item},{"route",id},{"reverse",reverse},{"segment",segment},{"j",j},{"n",n},{"station",station+j*length/n},{"at",V(at)},{"yaw",Q(yaw)},{"slope",Q(slope)},{"lean",lean},{"dt",dt},{"speed",speed},{"rideLift",rideLift},{"requiredLift",lift},{"minimumActualTyreClearance",contact.x},{"maximumActualTyreClearance",contact.y},{"maximumRequestedWheelSuspensionTravel",rig.view.MaximumRequestedWheelSuspensionTravel},{"maximumWheelSuspensionTravel",rig.view.MaximumWheelSuspensionTravel},{"saturatedWheelSuspensionCount",rig.view.SaturatedWheelSuspensionCount},{"wheelAxis",V(rig.view.transform.up.normalized)},{"cosTilt",cosTilt},{"actualWheels",actualWheelRows}};
                                    Require(false,"actual native tyre support HOLD "+tyreHold.ToString(Newtonsoft.Json.Formatting.None));
                                }
                                var now=new Pose{feet=at,yaw=yaw,rotation=rig.pose.transform.localRotation,joints=rig.joints.Select(t=>t.localRotation).ToArray(),visual=Visual(rig),hull=Hull(rig,at,yaw),station=station+j*length/n,lift=rideLift};poses++;
                                if(previous!=null)
                                {
                                    float alpha=JointPath(rig,previous,now),radius=rig.radius+Mathf.Max(Mathf.Abs(rideLift),Mathf.Abs(previous.lift));Quaternion frame=Quaternion.Slerp(previous.yaw*previous.rotation,now.yaw*now.rotation,.5f);string key=item+"/"+id+"/"+(reverse?"reverse":"forward")+"/"+intervals++;
                                    var visualVolume=Box(key+"/native-visual",previous.visual.Concat(now.visual).ToArray(),frame,RotationChordBound(radius,alpha)+.002f);
                                    float hullRadius=HullRadius(rig);var hullVolume=Box(key+"/runtime-hull",previous.hull.Concat(now.hull).ToArray(),Quaternion.Slerp(previous.yaw,now.yaw,.5f),RotationChordBound(hullRadius,Quaternion.Angle(previous.yaw,now.yaw)*Mathf.Deg2Rad)+.04f);
                                    volumes.Add(Volume(visualVolume));volumes.Add(Volume(hullVolume));intervalObserver?.Invoke(rig,previous,now,visualVolume,hullVolume);
                                }
                                previous=now;
                            }
                            station+=length;
                        }
                        Require(intervals>0,"no full native sweep intervals");coverage.Add(new JObject{["routeId"]=id,["itemId"]=item,["reverse"]=reverse,["poses"]=poses-start,["intervals"]=intervals,["maxStepNativeMetres"]=step,["authoredMaximumSpeed"]=speed,["maximumRecordedAbsoluteLeanDeg"]=maxLean,["minimumActualTyreClearance"]=minWheel,["maximumActualTyreClearance"]=maxWheel});
                    }
                }
                finally{Object.DestroyImmediate(rig.root);}
            }
            return new JObject{["schema"]="roa.nativeConvexTrafficVolumes.v1",["zoneId"]=p.zoneId,["coordinateFrame"]="owner-native",["actualNativeGeometry"]=true,["captureMode"]=Mode,["afterMeshSHA256"]=MeshHash(after.vertices,after.triangles),["sourceGroundHash"]=p.groundLattice.geometryHash,["sourceProfileHash"]=p.groundLattice.profileGeometryHash,["vehicleFamilyIds"]=JArray.FromObject(Items),["sourceRouteIds"]=JArray.FromObject(sourceRouteIds),["nativeModels"]=modelProof,["coverage"]=coverage,["fullSweepContract"]="Exact enclosing convex boxes for every continuous linear root translation / nested shortest quaternion interpolation interval between recorded runtime native poses. R*(sum joint angles)^2/8 bounds the whole interval. Source pivot follows its route; driver feet subtract actual Hull.LocalPivot. Actual tyre samples are imported wheel centers/radii. Unseen controller paths and variable frame schedules are not certified.",["recordedRuntimeTurnLeanIncluded"]=true,["fullAuthoredLeanEnvelopeAccepted"]=false,["remainingNativeGameplayGate"]="Other controller trajectories/frame schedules and the full authored turn-lean range require native gameplay review; these volumes cover the explicitly recorded runtime poses and their stated interpolation only.",["gameplayTraversalAccepted"]=false,["volumes"]=volumes};
        }
        private static float HullRadius(Rig rig)=>Corners(new Bounds(rig.hull.LocalCenter,rig.hull.Size)).Max(v=>v.magnitude);
        // This is the finite retaining-construction contact domain. Every static
        // native volume is still exported and excluded from concrete everywhere.
        private sealed class ConstructionContactScope
        {
            private readonly RoaSectorSurface.Route[] roads;private readonly RoaSectorSurface.Foundation[] parcels,civilParcels;private readonly float reach;private readonly HashSet<string> explicitIds=new HashSet<string>(StringComparer.Ordinal);private readonly RoaSectorSurface.Profile profile;
            internal ConstructionContactScope(RoaSectorSurface.Profile p,JObject definition)
            {
                ValidateRecipe(p,p.dryRoadCutRetaining);profile=p;reach=p.dryRoadCutRetaining.ownershipReachFullMetres*p.gain/160;
                roads=p.dryRoadCutRetaining.sourceRouteIds.Select(id=>p.roads.Single(r=>r.id==id)).ToArray();parcels=NativeOwnershipFootings(p,p.dryRoadCutRetaining);civilParcels=CivilOwnershipFootings(p,p.dryRoadCutRetaining);
                foreach(var r in roads){var ps=r.points??new[]{r.a,r.b};Require(ps.Length>=2&&ps.All(q=>q!=null&&Finite(q.x)&&Finite(q.z)),"invalid finite contact route geometry");}
                var rows=((JArray)definition["objects"]).OfType<JObject>().ToDictionary(r=>r.Value<string>("id"),StringComparer.Ordinal);
                foreach(var f in p.boundaryWallFootings??Array.Empty<RoaSectorSurface.BoundaryWallFooting>()){Require(f.ownerZoneId==p.zoneId&&rows.ContainsKey(f.objectId),"foreign/unbound planned native wall support");explicitIds.Add(f.objectId);}
                // A late measured footing is explicit civil work even when its
                // native body lies outside the road ownership capsules.
                foreach(var f in p.foundations??Array.Empty<RoaSectorSurface.Foundation>())if(!f.foreign&&f.nativeRoot&&f.afterRoads)
                {Require(f.id.StartsWith("urban_support_",StringComparison.Ordinal),"unknown late measured native support");string id=f.id.Substring("urban_support_".Length);Require(rows.ContainsKey(id),"late measured support source absent");explicitIds.Add(id);}
                foreach(var move in p.placements??Array.Empty<RoaSectorSurface.Placement>())if(!move.remove&&rows.TryGetValue(move.id,out var row))
                {var at=row["surfaceSourcePosition"]??row["position"];Require(at!=null&&Finite(move.x)&&Finite(move.z),"invalid moved native source");if(Math.Abs(move.x-at.Value<float>("x"))>1e-6f||Math.Abs(move.z-at.Value<float>("z"))>1e-6f)explicitIds.Add(move.id);}
                // The measured native cargo-floor correction moves these roots in Y.
                if(rows.ContainsKey("bank_crates")){Require(rows.ContainsKey("bank_ground"),"native cargo parent absent");explicitIds.Add("bank_crates");explicitIds.Add("bank_ground");}
                bool added;do{added=false;foreach(var f in p.foundations??Array.Empty<RoaSectorSurface.Foundation>())if(!f.foreign&&f.nativeRoot&&f.assemblyRoots?.Any(a=>explicitIds.Contains(a.id))==true)
                {Require(f.id.StartsWith("urban_support_",StringComparison.Ordinal),"unrecognized measured native parent identity");string id=f.id.Substring("urban_support_".Length);Require(rows.ContainsKey(id),"measured native parent source absent");added|=explicitIds.Add(id);}}while(added);
            }
            internal bool Required(string id,Vector3[] vertices)
            {Require(vertices?.Length>0&&vertices.All(v=>Finite(v.x)&&Finite(v.y)&&Finite(v.z)),"invalid native contact envelope");return explicitIds.Contains(id)||civilParcels.Any(f=>EnvelopeTouchesCivilFormation(vertices,f,CivilConstructionAllowance(profile,profile.dryRoadCutRetaining)))||parcels.Any(f=>EnvelopeTouchesMeasuredParcel(vertices,f,profile.dryRoadCutRetaining.nativeFootingConstructionReachFullMetres*(profile.gain/160)))||roads.Any(r=>{var ps=r.points??new[]{r.a,r.b};for(int i=1;i<ps.Length;i++)if(EnvelopeTouchesCapsule(vertices,ps[i-1].Vector,ps[i].Vector,reach))return true;return false;});}
            internal JObject Proof(){var result=new JObject{{"schema","roa.finiteRetainingConstructionContactScope.v1"},{"recipeSHA256",RecipeHash(profile.dryRoadCutRetaining)},{"sourceRouteIds",JArray.FromObject(profile.dryRoadCutRetaining.sourceRouteIds)},{"sourceNativeFootingIds",JArray.FromObject(profile.dryRoadCutRetaining.sourceNativeFootingIds??Array.Empty<string>())},{"ownershipReachNativeMetres",reach},{"nativeFootingConstructionReachFullMetres",profile.dryRoadCutRetaining.nativeFootingConstructionReachFullMetres},{"explicitMovedOrPlannedSourceIds",JArray.FromObject(explicitIds.OrderBy(s=>s,StringComparer.Ordinal))},{"geometry","complete enabled native world-XZ conservative rectangle versus every full segment capsule; includes segment/edge and capsule-inside-envelope intersections"},{"allStaticGeometryStillProtectedEverywhere",true},{"wholeWorldStandingAcceptance",false}};if(civilParcels.Length>0){result["sourceCivilFormationIds"]=JArray.FromObject(profile.dryRoadCutRetaining.sourceCivilFormationIds);result["civilConstructionAllowanceNativeMetres"]=CivilConstructionAllowance(profile,profile.dryRoadCutRetaining);}return result;}
        }
        private static double PointSegmentDistanceSquared(Vector2 p,Vector2 a,Vector2 b)
        {double dx=(double)b.x-a.x,dz=(double)b.y-a.y,n=dx*dx+dz*dz,t=n>0?Math.Max(0,Math.Min(1,(((double)p.x-a.x)*dx+((double)p.y-a.y)*dz)/n)):0;double x=(double)p.x-a.x-dx*t,z=(double)p.y-a.y-dz*t;return x*x+z*z;}
        private static bool SegmentsTouch(Vector2 a,Vector2 b,Vector2 c,Vector2 d)
        {
            double Cross(Vector2 x,Vector2 y,Vector2 z)=>((double)y.x-x.x)*((double)z.y-x.y)-((double)y.y-x.y)*((double)z.x-x.x);
            return Math.Max(Math.Min(a.x,b.x),Math.Min(c.x,d.x))<=Math.Min(Math.Max(a.x,b.x),Math.Max(c.x,d.x))+1e-7&&Math.Max(Math.Min(a.y,b.y),Math.Min(c.y,d.y))<=Math.Min(Math.Max(a.y,b.y),Math.Max(c.y,d.y))+1e-7&&Cross(a,b,c)*Cross(a,b,d)<=1e-12&&Cross(c,d,a)*Cross(c,d,b)<=1e-12;
        }
        private static bool EnvelopeTouchesCapsule(Vector3[] vertices,Vector3 start,Vector3 end,float radius)
        {
            Require(vertices?.Length>0&&Finite(radius)&&radius>=0,"invalid source ownership capsule");float minX=vertices.Min(v=>v.x),maxX=vertices.Max(v=>v.x),minZ=vertices.Min(v=>v.z),maxZ=vertices.Max(v=>v.z);var a=new Vector2(start.x,start.z);var b=new Vector2(end.x,end.z);
            bool Inside(Vector2 q)=>q.x>=minX&&q.x<=maxX&&q.y>=minZ&&q.y<=maxZ;
            if(Inside(a)||Inside(b))return true;var box=new[]{new Vector2(minX,minZ),new Vector2(maxX,minZ),new Vector2(maxX,maxZ),new Vector2(minX,maxZ)};
            // A strict contact-only superset of the producer's Float32 capsule
            // arithmetic; all native envelope and route operands enter the bound.
            double coordinate=Math.Max(1,new[]{Math.Abs((double)minX),Math.Abs((double)maxX),Math.Abs((double)minZ),Math.Abs((double)maxZ),Math.Abs((double)start.x),Math.Abs((double)start.z),Math.Abs((double)end.x),Math.Abs((double)end.z)}.Max());double r=(double)radius+32*1.1920928955078125e-7*coordinate+1e-5;r*=r;
            for(int i=0;i<4;i++){var c=box[i];var d=box[(i+1)%4];if(SegmentsTouch(a,b,c,d)||PointSegmentDistanceSquared(c,a,b)<=r||PointSegmentDistanceSquared(a,c,d)<=r||PointSegmentDistanceSquared(b,c,d)<=r)return true;}return false;
        }
        private static bool EnvelopeTouchesCivilFormation(Vector3[] actual,RoaSectorSurface.Foundation f,float allowance)
        {
            float radius=f.blend+allowance;if(f.shape=="ellipse")return EnvelopeTouchesCapsule(actual,new Vector3(f.x,0,f.z),new Vector3(f.x,0,f.z),f.halfX+radius);
            for(int i=0;i<f.points.Length;i++)if(EnvelopeTouchesCapsule(actual,f.points[i].Vector,f.points[(i+1)%f.points.Length].Vector,radius))return true;return false;
        }
        private static bool EnvelopeTouchesMeasuredParcel(Vector3[] actual,RoaSectorSurface.Foundation f,float constructionReach=0)
        {
            for(int i=0;i<f.points.Length;i++)if(EnvelopeTouchesCapsule(actual,f.points[i].Vector,f.points[(i+1)%f.points.Length].Vector,constructionReach>0?constructionReach:f.blend))return true;
            // Edge capsules include every boundary-touch/parcel-inside-envelope
            // case. The only remaining overlap is an envelope corner inside
            // the actual validated convex core. All subtraction is double.
            double minX=actual.Min(v=>(double)v.x),maxX=actual.Max(v=>(double)v.x),minZ=actual.Min(v=>(double)v.z),maxZ=actual.Max(v=>(double)v.z);
            foreach(var q in new[]{new[]{minX,minZ},new[]{maxX,minZ},new[]{maxX,maxZ},new[]{minX,maxZ}})
            {bool positive=false,negative=false;for(int i=0;i<f.points.Length;i++){var a=f.points[i];var b=f.points[(i+1)%f.points.Length];double c=((double)b.x-a.x)*(q[1]-a.z)-((double)b.z-a.z)*(q[0]-a.x);positive|=c>0;negative|=c<0;}if(!(positive&&negative))return true;}return false;
        }
        private static JObject CaptureAuthoredHazardReservation(RoaSectorSurface.Profile p,JObject row,KromkaPlacedObjectAuthoring marker,Mesh after,JArray volumes)
        {
            string id=row.Value<string>("id");var field=marker.GetComponent<KromkaAnomalyAuthoring>();Require(row.Value<string>("role")=="anomaly"&&row.Value<string>("collision")=="none"&&row["urbanPlacement"]?.Value<string>("kind")=="nonrendered-hazard"&&field!=null&&field.StableAnomalyId==id&&field.AnomalyTypeId==row.Value<string>("model")&&Finite(field.Radius)&&field.Radius>0&&marker.GetComponentsInChildren<Renderer>(true).Length==0,"invalid authored nonrendered hazard identity");
            // Every accepted prism is within the AFTER range plus the signed
            // earthwork budget and the real toe/closed-prism embedding dimensions.
            var recipe=p.dryRoadCutRetaining;bool construction=HasRecipe(p);if(construction)ValidateRecipe(p,recipe);float scale=p.gain/160,embed=construction?Mathf.Max(recipe.toeEmbedFullMetres,recipe.closedPrismEmbedFullMetres)*scale:0,budget=construction?recipe.sourceEarthworkNativeMetres:0,cover=construction?(recipe.faceFrontCoverFullMetres+recipe.toeTopCoverFullMetres)*scale:0,lower=after.bounds.min.y-budget-embed-.05f*scale,upper=after.bounds.max.y+budget+cover+.05f*scale;var at=marker.transform.position;float r=field.Radius;
            var corners=new[]{new Vector3(at.x-r,lower,at.z-r),new Vector3(at.x+r,upper,at.z+r)};var reservation=Box(id+"/server-authoritative-anomaly-reservation",corners,Quaternion.identity,0);var volume=Volume(reservation);volume["geometryKind"]="AUTHORED_GAMEPLAY_RESERVATION_NOT_STATIC_NATIVE_BODY";volumes.Add(volume);
            return new JObject{{"id",id},{"model",row["model"]?.DeepClone()},{"status","AUTHORED_NONRENDERED_ANOMALY_RESERVATION_PROTECTED"},{"actualAnomalyId",field.StableAnomalyId},{"actualAnomalyType",field.AnomalyTypeId},{"actualXZ",new JObject{{"x",at.x},{"z",at.z}}},{"actualServerRadius",r},{"nativeRendererCount",0},{"reservedXZContainsCompleteGameplayCircle",true},{"reservationVolume",volume.DeepClone()},{"verticalBoundsDerivedFromActualAfterAndBoundedRecipe",construction},{"retainingRecipePresent",construction},{"wholeWorldHazardOrStandingAcceptance",false}};
        }

        // Construction does not certify the later ecological planting pass.
        // No imported plant vertex or functional resource disappears from Clear.
        private static JObject DeferValidatedRootedPlant(RoaSectorSurface.Profile p,JObject source,KromkaPlacedObjectAuthoring marker,MeshFilter[] actualParts)
        {
            string model=source.Value<string>("model"),name=model=="dryBush"?"SM_Env_Bushes_01":model=="deadTreeA"?"SM_Env_Tree_Dead_01":model=="deadTreeB"?"SM_Env_Tree_Dead_02":model=="deadTreeC"?"SM_Env_Tree_Dead_03":null;
            if(name==null)return null;string sourcePrefab=model=="dryBush"?"dry_bush":model=="deadTreeA"?"dead_tree_a":model=="deadTreeB"?"dead_tree_b":"dead_tree_c";Require(source.Value<string>("prefab")==sourcePrefab,"rooted source prefab mapping changed");var tags=(source["tags"] as JArray??new JArray()).Values<string>().ToArray();bool resource=source.Value<string>("resourceType")=="wood";
            if(source.Value<string>("role")!="scenery"||source.Value<string>("collision")!="none"||source.Value<bool?>("nativeSupport")==true||source["entity"]!=null||source.Value<bool?>("interactive")==true||!tags.Contains("zone-kit"))return null;
            if(!resource&&(!tags.Contains("scatter")||source["resourceType"]!=null))return null;
            Require(marker.StableObjectId==source.Value<string>("id")&&marker.ServerArchetypeId==model&&marker.Role=="scenery"&&marker.ServerAuthoritative&&!marker.BlocksMovement&&marker.GetComponent<RoaUnityLocationObject>()?.ObjectId==marker.StableObjectId,"rooted source gameplay identity changed");
            if(resource)Require(tags.Contains("resource")&&tags.Contains("wood")&&marker.GameplayTags.Contains("resource")&&marker.GameplayTags.Contains("wood")&&source.Value<int?>("hp")>0&&source.Value<int?>("maxHp")>=source.Value<int?>("hp"),"functional native wood source identity/HP absent");
            var at=source["surfaceSourcePosition"]??source["position"];Require(at!=null&&source["rotation"]!=null&&source["scale"]!=null,"rooted source TRS absent");var move=(p.placements??Array.Empty<RoaSectorSurface.Placement>()).SingleOrDefault(q=>q.id==marker.StableObjectId&&!q.remove);Vector3 read(JToken token)=>new Vector3(token.Value<float>("x"),token.Value<float>("y"),token.Value<float>("z"));Vector3 authored=read(at),rotation=read(source["rotation"]),scale=read(source["scale"]);float x=move?.x??authored.x,z=move?.z??authored.z;
            Require(Mathf.Abs(marker.transform.position.x-x)<.0001f&&Mathf.Abs(marker.transform.position.z-z)<.0001f&&Quaternion.Angle(marker.transform.rotation,Quaternion.Euler(rotation*Mathf.Rad2Deg))<.001f&&(marker.transform.localScale-scale).sqrMagnitude<1e-8f,"rooted native authored/pending placement frame changed");
            var prefab=RoaApocalypseModels.Environment(model);Require(prefab!=null&&prefab.name==name&&AssetDatabase.GetAssetPath(prefab).EndsWith("/Environment/"+name+".prefab",StringComparison.Ordinal),"unknown rooted native prefab");var visual=marker.transform.Find(RoaApocalypseVisuals.ChildName);Require(visual!=null,"rooted native mapped visual absent");bool ReferenceActive(Transform part){for(var t=part;t!=null;t=t.parent){if(!t.gameObject.activeSelf)return false;if(t==prefab.transform)return true;}return false;}var reference=prefab.GetComponentsInChildren<MeshFilter>(true).Where(f=>f.sharedMesh!=null&&f.GetComponent<MeshRenderer>()?.enabled==true&&ReferenceActive(f.transform)).ToArray();
            Require(actualParts.Length==1&&reference.Length==1&&actualParts[0].sharedMesh==reference[0].sharedMesh&&AssetDatabase.GetAssetPath(actualParts[0].sharedMesh).EndsWith("/Models/"+name+".fbx",StringComparison.Ordinal),"rooted actual complete native mesh reference differs");var a=RealmOfAshes.Game.RoaApocalypseVisuals.ImportedPartMatrix(actualParts[0].transform,visual);var b=RealmOfAshes.Game.RoaApocalypseVisuals.ImportedPartMatrix(reference[0].transform,prefab.transform);for(int i=0;i<16;i++)Require(Mathf.Abs(a[i]-b[i])<.00002f,"rooted actual native part frame changed");Require((actualParts[0].transform.lossyScale-reference[0].transform.lossyScale).sqrMagnitude<1e-8f,"rooted imported native size changed");
            return new JObject{{"schema","roa.retainingConstructionDeferredRootedContact.v1"},{"classification",resource?"FUNCTIONAL_WOOD_RESOURCE":"AUTHORED_SCATTER_PLANT"},{"actualStableObjectId",marker.StableObjectId},{"authoredResourceType",resource?"wood":null},{"authoredResourceFootprint",resource?source["footprint"]?.DeepClone():null},{"sourceAuthoringObjectSHA256",BytesHash(Encoding.UTF8.GetBytes(source.ToString(Newtonsoft.Json.Formatting.None)))},{"authoredHp",resource?source["hp"]?.DeepClone():null},{"authoredMaxHp",resource?source["maxHp"]?.DeepClone():null},{"actualNativePrefab",AssetDatabase.GetAssetPath(prefab)},{"actualNativeMesh",AssetDatabase.GetAssetPath(actualParts[0].sharedMesh)},{"nativeRootStemSoilContactAccepted",false},{"allActualNativeGeometryProtected",true},{"resourceIdentityAndAuthoredHpPreserved",resource},{"remainingGate","Actual final ecological root/stem seating and resource interaction; a source-pivot sample alone is not plant contact."}};
        }

        // Full saved-contact entry: no source restoration, projection, terrain
        // regeneration, scene save or source Height query is permitted here.
        internal static JObject CaptureSavedContact(RoaSectorSurface.Profile p,RoaUnityLocationScene location,JObject canonicalDefinition,JObject request,JObject owner)
        {
            CheckBindings(request);string definitionFile=Bound(request,(JObject)owner["definition"]);Require(JToken.DeepEquals(JObject.Parse(File.ReadAllText(definitionFile)),canonicalDefinition),"saved-contact canonical definition differs from its bound original source");
            Require(location?.GroundRenderer!=null,"saved-contact ground renderer absent");string sceneFile=Bound(request,(JObject)owner["scene"]);Require(Path.GetFullPath(location.gameObject.scene.path)==sceneFile,"saved-contact actual scene differs from bound saved scene");
            var filter=location.GroundRenderer.GetComponent<MeshFilter>();Require(filter?.sharedMesh!=null&&AssetDatabase.Contains(filter.sharedMesh),"saved-contact ground is not an actual persisted mesh");var mesh=filter.sharedMesh;var colliders=location.GroundRenderer.GetComponents<MeshCollider>().Where(c=>c.enabled&&c.gameObject.activeInHierarchy&&!c.isTrigger&&c.sharedMesh==mesh).ToArray();Require(colliders.Length==1,"saved-contact requires exactly one enabled actual saved ground MeshCollider");var proof=new JArray{AssetProof(AssetDatabase.GetAssetPath(mesh))};var vertices=Positions(mesh).Select(filter.transform.TransformPoint).ToArray();var indices=new List<int>();
            using(var data=Mesh.AcquireReadOnlyMeshData(mesh))for(int si=0;si<mesh.subMeshCount;si++)
            {var sub=data[0].GetSubMesh(si);Require(sub.topology==MeshTopology.Triangles,"saved ground submesh is not triangles");for(int i=0;i<sub.indexCount;i++){int at=sub.indexStart+i;indices.Add((mesh.indexFormat==IndexFormat.UInt16?data[0].GetIndexData<ushort>()[at]:(int)data[0].GetIndexData<uint>()[at])+sub.baseVertex);}}
            Require(vertices.Length>0&&vertices.All(v=>Finite(v.x)&&Finite(v.y)&&Finite(v.z))&&indices.Count>0&&indices.All(i=>i>=0&&i<vertices.Length),"invalid actual saved world ground buffers");Mesh world=null;
            try
            {
                world=new Mesh{name="ReadOnlyActualSavedGroundContactProxy",indexFormat=vertices.Length>65535?IndexFormat.UInt32:IndexFormat.UInt16};world.vertices=vertices;world.triangles=indices.ToArray();world.RecalculateBounds();
                RoaNativeBearingSemantics semantics=null;if(owner["bearingSemantics"]!=null)semantics=new RoaNativeBearingSemantics((JObject)owner["bearingSemantics"],r=>Bound(request,r),definitionFile,p.zoneId,p.locationId);
                var result=CaptureBearings(p,location,canonicalDefinition,world,proof,semantics,null);result["fullSavedContactEvaluated"]=true;result["finiteConstructionScopeApplied"]=false;result["actualSavedGroundAsset"]=AssetDatabase.GetAssetPath(mesh);result["actualSavedGroundEnabledMatchingMeshColliderVerified"]=true;result["actualSavedGroundWorldMeshSHA256"]=MeshHash(vertices,indices.ToArray());var matrix=new JArray();for(int i=0;i<16;i++)matrix.Add(filter.transform.localToWorldMatrix[i]);result["actualSavedGroundLocalToWorld"]=matrix;result["savedGroundNativeParts"]=proof;VerifyDiscovered(result);CheckBindings(request);return result;
            }
            finally{if(world!=null)Object.DestroyImmediate(world);}
        }

        private static JObject CaptureBearings(RoaSectorSurface.Profile p,RoaUnityLocationScene location,JObject definition,Mesh after,JArray sourceProof,RoaNativeBearingSemantics semantics=null)
        { return CaptureBearings(p,location,definition,after,sourceProof,semantics,null); }
        private static JObject CaptureBearings(RoaSectorSurface.Profile p,RoaUnityLocationScene location,JObject definition,Mesh after,JArray sourceProof,RoaNativeBearingSemantics semantics,Func<Vector3[],bool> requiresContact)
        {return CaptureBearingsInScope(p,location,definition,after,sourceProof,semantics,requiresContact==null?null:(Func<string,Vector3[],bool>)((id,vertices)=>requiresContact(vertices)));}
        private static JObject CaptureBearingsInScope(RoaSectorSurface.Profile p,RoaUnityLocationScene location,JObject definition,Mesh after,JArray sourceProof,RoaNativeBearingSemantics semantics,Func<string,Vector3[],bool> requiresContact,bool deferRootedConstructionContact=false)
        {
            var rows=(definition["objects"] as JArray??throw new InvalidOperationException("source object inventory absent")).OfType<JObject>().ToArray();Require(rows.Select(r=>r.Value<string>("id")).Distinct().Count()==rows.Length,"duplicate canonical source object");
            var markers=location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true).Where(m=>m.gameObject!=location.GroundRenderer.gameObject&&m.transform.parent?.GetComponentInParent<KromkaPlacedObjectAuthoring>()==null).ToArray();Require(markers.Select(m=>m.StableObjectId).Distinct().Count()==markers.Length,"duplicate native source marker");var byId=markers.ToDictionary(m=>m.StableObjectId,StringComparer.Ordinal);var inventory=new JArray();var volumes=new JArray();var terrain=new RoaMeshSurfaceHeight(after);var sourceIds=new HashSet<string>(rows.Select(r=>r.Value<string>("id")),StringComparer.Ordinal);
            Require(markers.All(m=>sourceIds.Contains(m.StableObjectId)),"unaccounted native source root in scene");
            foreach(var row in rows.OrderBy(r=>r.Value<string>("id"),StringComparer.Ordinal))
            {
                string id=row.Value<string>("id"),reason=null;
                if(row["urbanPlacement"]?.Value<bool?>("active")==false)reason="AUTHORED_URBAN_RETIRED";
                else if((p.placements??Array.Empty<RoaSectorSurface.Placement>()).Any(c=>c.id==id&&c.remove))reason="CURRENT_PREFIX_PLACEMENT_REMOVE";
                else if(row["urbanPlacement"]?.Value<bool?>("skipImportedVisual")==true)reason="AUTHORED_PROCEDURAL_VISUAL";
                else if(row["urbanPlacement"]?.Value<string>("heightPolicy")=="runtime-body-origin-on-final-support")reason="AUTHORED_RUNTIME_BODY_NOT_STATIC_BEARING";
                if(reason!=null){inventory.Add(new JObject{["id"]=id,["model"]=row["model"]?.DeepClone(),["status"]=reason});continue;}
                Require(byId.TryGetValue(id,out var marker)&&marker.gameObject.activeInHierarchy,"unknown/missing retained native source model "+id);
                if(row["urbanPlacement"]?.Value<string>("kind")=="nonrendered-hazard"){inventory.Add(CaptureAuthoredHazardReservation(p,row,marker,after,volumes));continue;}
                var filters=marker.GetComponentsInChildren<MeshFilter>(true).Where(f=>f.sharedMesh!=null&&f.GetComponent<MeshRenderer>()?.enabled==true&&f.gameObject.activeInHierarchy).ToArray();Require(filters.Length>0&&!marker.GetComponentsInChildren<SkinnedMeshRenderer>(true).Any(s=>s.enabled&&s.gameObject.activeInHierarchy),"unknown/unaccounted native static geometry "+id);
                var actual=new List<Vector3>();var baseCandidates=new List<Vector3>();var parts=new JArray();var meshReferences=new JArray();foreach(var f in filters)
                {
                    var proof=AssetProof(AssetDatabase.GetAssetPath(f.sharedMesh));parts.Add(proof);sourceProof.Add(proof);
                    var raw=Positions(f.sharedMesh);var matrix=f.transform.localToWorldMatrix;var world=raw.Select(matrix.MultiplyPoint3x4).ToArray();Require(world.Length>0,"empty actual native mesh part "+id);actual.AddRange(world);
                    var nativeIndices=NativeCollisionIndices(f.sharedMesh);bool rootFilter=f.transform==marker.transform;string asset=proof.Value<string>("asset");bool surfaceOnly=filters.Length==1&&row.Value<string>("model")=="roadTile"&&row.Value<bool?>("nativeSupport")==true&&rootFilter&&asset.StartsWith("Assets/Art/Kromka/CityAppearances/",StringComparison.Ordinal)&&asset.EndsWith("_Paving.asset",StringComparison.Ordinal)&&NativeCollisionFinishQuad(raw,nativeIndices)&&world.All(v=>v.y==world[0].y);
                    meshReferences.Add(NativeCollisionReference(id,row.Value<string>("model"),f,proof,raw,world,nativeIndices,matrix,rootFilter,surfaceOnly));
                    // Select the part's authored base BEFORE the root's world
                    // rotation. A pitched wall/two-foot object can have genuine
                    // base contacts well above its globally lowest world vertex.
                    var authored=world.Select(v=>marker.transform.InverseTransformPoint(v)).ToArray();float nativeBottom=authored.Min(v=>v.y);
                    for(int i=0;i<world.Length;i++)if(authored[i].y<=nativeBottom+.001f)baseCandidates.Add(world[i]);
                }
                Require(actual.Count>0&&actual.All(v=>Finite(v.x)&&Finite(v.y)&&Finite(v.z)),"invalid native support vertex inventory");float bottom=actual.Min(v=>v.y);bool contactRequired=requiresContact==null||requiresContact(id,actual.ToArray());JObject deferredRootedContact=null;if(contactRequired&&deferRootedConstructionContact){Require(requiresContact!=null,"rooted construction deferral cannot be used by a full-contact capture");deferredRootedContact=DeferValidatedRootedPlant(p,row,marker,filters);if(deferredRootedContact!=null)contactRequired=false;}JObject semanticProof=null;Vector3[] band;
                if(contactRequired&&semantics!=null&&semantics.TryFeet(p,row,marker,byId,terrain,Positions,out var typedFeet,out semanticProof))band=typedFeet;
                else if(contactRequired&&RoaNativeBearingSemantics.TryImportedRigidBaseFeet(row,marker,terrain,Positions,out var importedBaseFeet,out semanticProof))band=importedBaseFeet;
                else if(contactRequired&&RoaNativeBearingSemantics.TryRootedBushFeet(p,row,marker,terrain,Positions,out var bushFeet,out semanticProof))band=bushFeet;
                else if(contactRequired&&RoaNativeBearingSemantics.TryRootedTreeFeet(p,row,marker,terrain,Positions,out var rootedFeet,out var rootedProof)){band=rootedFeet;semanticProof=rootedProof;}
                else if(contactRequired&&(row.Value<string>("model")=="scrapWatchTower"||row.Value<string>("model")=="relayAntenna"||row.Value<string>("model")=="watchPost"))
                {
                    if(row.Value<string>("model")=="watchPost"){Require(row.Value<string>("prefab")=="watch_post"&&string.IsNullOrEmpty(row.Value<string>("nativePrefab"))&&marker.StableObjectId==id&&marker.ServerArchetypeId=="watchPost","known watch-post source identity differs");var reference=RealmOfAshes.Game.RoaApocalypseModels.EnvironmentForSource("watch_post","watchPost");Require(reference!=null&&AssetDatabase.GetAssetPath(reference)=="Assets/Synty/PolygonApocalypse/Prefabs/Buildings/SM_Bld_RadioTower_01.prefab"&&AssetDatabase.GetAssetPath(reference)==AssetDatabase.GetAssetPath(RealmOfAshes.Game.RoaApocalypseModels.Environment("scrapWatchTower")),"known watch-post exact radio reference differs");}
                    band=RoaNativeBearingSemantics.ImportedTowerFeet(marker.transform,Positions);
                    semanticProof=new JObject{{"kind","importedRadioTower"},{"actualReferencePrefab",AssetDatabase.GetAssetPath(RealmOfAshes.Game.RoaApocalypseModels.Environment("scrapWatchTower"))},{"allUpperBaseVerticesSeatedOnActualMainTriangles",true},{"allNativeGeometryStillProtected",true},{"blanketAssemblyExemption",false}};
                }
                else if(contactRequired&&row.Value<string>("model")=="fenceSegment")band=RoaNativeBearingSemantics.ImportedFenceFeet(marker.transform,terrain,Positions,out semanticProof);
                else band=baseCandidates.Concat(actual.Where(v=>v.y<=bottom+.04f)).Distinct().ToArray();
                Require(band.Length>0||semanticProof?.Value<string>("kind")=="bankRoof","native base band absent");float maxGap=float.NegativeInfinity,minGap=float.PositiveInfinity;
                bool concreteSupportedBoundary=semanticProof?.Value<string>("kind")=="urbanBoundaryWallConcreteFooting"&&semanticProof.Value<bool>("allActualNativeFeetSeatedOnVerifiedConcrete")&&semanticProof.Value<bool>("actualSupportColliderAndMaterialVerified");
                foreach(var v in band)if(contactRequired&&!concreteSupportedBoundary){Require(terrain.TryHeight(v.x,v.z,out float h),"native bearing leaves actual AFTER indexed ground "+id);maxGap=Mathf.Max(maxGap,v.y-h);minGap=Mathf.Min(minGap,v.y-h);}
                if(concreteSupportedBoundary){minGap=semanticProof.Value<float>("nativeFootMinimumGapToCap");maxGap=semanticProof.Value<float>("nativeFootMaximumGapToCap");Require(minGap>=-.04f&&maxGap<=.04f,"actual native feet do not contact verified concrete cap");}
                bool minimumSeatedBoundary=semanticProof?.Value<string>("kind")=="urbanBoundaryWall"&&semanticProof.Value<bool>("minimumSoilSeatChecked");
                if(band.Length==0){maxGap=0;minGap=0;}Require(!contactRequired||(maxGap<=.04f&&(minimumSeatedBoundary||minGap>=-.04f)),"actual native bearing contact HOLD "+id+" gap["+minGap+","+maxGap+"]");
                // Guard ALL actual native geometry. Higher authored feet and
                // ambiguous bearing patches cannot escape concrete collision
                // exclusion merely because a lower foot contacts the ground.
                // Contact semantics stay conservative: each imported part's
                // authored base must contact soil, otherwise this owner HOLDs.
                var volume=Box(id+"/complete-native-geometry",actual.ToArray(),marker.transform.rotation,.02f);volumes.Add(Volume(volume));
                if(concreteSupportedBoundary){var support=((JArray)semanticProof["actualSupportVertices"]).OfType<JObject>().Select(v=>new Vector3(v.Value<float>("x"),v.Value<float>("y"),v.Value<float>("z"))).ToArray();Require(support.Length==8&&((JArray)semanticProof["actualSupportIndices"]).Values<int>().SequenceEqual(RoaSectorSurface.BoundaryWallFootingIndices()),"actual concrete closed-volume proof missing");volumes.Add(Volume(Box(id+"/actual-planned-concrete-footing",support,marker.transform.rotation,.02f)));}
                var inventoryRow=new JObject{["id"]=id,["model"]=row["model"]?.DeepClone(),["status"]="ACTUAL_NATIVE_GEOMETRY_PROTECTED_BASE_CANDIDATES_CONTACT_CHECKED",["position"]=V(marker.transform.position),["rotation"]=Q(marker.transform.rotation),["authoredScale"]=V(marker.transform.localScale),["sourceTRS"]=new JObject{["position"]=(row["surfaceSourcePosition"]??row["position"])?.DeepClone(),["rotation"]=row["rotation"]?.DeepClone(),["scale"]=row["scale"]?.DeepClone()},["nativeParts"]=parts,["actualNativeMeshRefs"]=meshReferences,["actualNativeMeshRefsComplete"]=meshReferences.Count==filters.Length,["knownProducerBearing"]=semanticProof,["nativeVertices"]=actual.Count,["nativeContactScopeInputGeometryHash"]=MeshHash(actual.ToArray(),Array.Empty<int>()),["actualBaseVertices"]=new JArray(band.Select(V)),["completeNativeGeometryProtected"]=true,["minimumGap"]=minGap,["maximumGap"]=maxGap};if(requiresContact!=null){inventoryRow["nativeContactScopeInputGeometryHash"]=MeshHash(actual.ToArray(),Array.Empty<int>());inventoryRow["finiteConstructionContactRequired"]=contactRequired;if(!contactRequired){inventoryRow["status"]=deferredRootedContact!=null?"CONTACT_DEFERRED_TO_FINAL_ECOLOGY":"ACTUAL_COMPLETE_GEOMETRY_OUTSIDE_FINITE_CONTACT_SCOPE";if(deferredRootedContact!=null)inventoryRow["deferredRootedContact"]=deferredRootedContact;inventoryRow["minimumGap"]=JValue.CreateNull();inventoryRow["maximumGap"]=JValue.CreateNull();inventoryRow["bearingContactAccepted"]=false;}}inventory.Add(inventoryRow);
            }
            Require(inventory.Count==rows.Length,"canonical native inventory closure incomplete");return new JObject{["schema"]="roa.nativeProtectedBearingVolumes.v1",["zoneId"]=p.zoneId,["coordinateFrame"]="owner-native",["actualNativeGeometry"]=true,["captureMode"]=Mode,["afterMeshSHA256"]=MeshHash(after.vertices,after.triangles),["sourceGroundHash"]=p.groundLattice?.geometryHash,["sourceProfileHash"]=p.groundLattice?.profileGeometryHash,["inventory"]=inventory,["canonicalObjectCount"]=rows.Length,["accountedObjectCount"]=inventory.Count,["emptyInventoryProved"]=volumes.Count==0,["completeNativeGeometryProtected"]=true,["intendedBearingPatchSemanticsAccepted"]=false,["guardSemantics"]="Conservative oriented envelope of ALL actual enabled imported geometry with2cm guard skin. Known current producer multipart assemblies require exact geometry/reference topology, measured source/frame binding and all real posts or parent floor contacts; all other models check every part's authored root-frame bottom vertices plus global low band; noncontact/ambiguous bases HOLD. Intended bearing semantics of arbitrary disconnected or unequal authored feet are not inferred; their complete native geometry remains protected from concrete. Not collider-box-bottom inference or engineering certification.",["volumes"]=volumes};
        }
        private sealed class NativeGroundSet:IDisposable
        {
            private readonly RoaSectorSurface.Profile owner;private readonly RoaGlobalMapRelief relief;private readonly RoaSectorSurface.Profile[] all;private readonly Dictionary<string,Mesh> meshes=new Dictionary<string,Mesh>();private readonly Dictionary<string,RoaMeshSurfaceHeight> heights=new Dictionary<string,RoaMeshSurfaceHeight>();
            public readonly JArray adjacentEvidence=new JArray();
            private readonly Func<RoaSectorSurface.Profile,float,float,float,float?> explicitBridge;
            public NativeGroundSet(RoaSectorSurface.Profile p,RoaGlobalMapRelief r,RoaSectorSurface.Profile[] profiles):this(p,r,profiles,null){}
            public NativeGroundSet(RoaSectorSurface.Profile p,RoaGlobalMapRelief r,RoaSectorSurface.Profile[] profiles,Func<RoaSectorSurface.Profile,float,float,float,float?> bridge){owner=p;relief=r;all=profiles;explicitBridge=bridge;}
            private readonly Dictionary<string,GameObject> bridgeRoots=new Dictionary<string,GameObject>();
            private readonly Dictionary<string,RoaMeshSurfaceHeight> bridgeTops=new Dictionary<string,RoaMeshSurfaceHeight>();
            private float ActualAdjacentBridgeHeight(RoaSectorSurface.Profile p,RoaSectorSurface.Route bridge,float x,float z)
            {
                bool known=(p.zoneId=="z_10_06"&&bridge.id=="klyuchi_north_service_approach")||(p.zoneId=="z_09_07"&&bridge.id=="klyuchi_west_causeway")||(p.zoneId=="z_10_08"&&bridge.id=="klyuchi_south_service_approach");
                Require(known&&bridge.style=="metalService"&&!bridge.dryApproachPavement,"adjacent bridge needs its exact actual producer capture");
                string key=p.zoneId+"/"+bridge.id;
                if(!bridgeTops.ContainsKey(key))
                {
                    var root=new GameObject("ActualAdjacentBridge_"+p.zoneId+"_"+bridge.id);bridgeRoots.Add(key,root);
                    // A private identity frame selects THIS neighbour's real
                    // clipping dimensions. Bind/Project are never called, so
                    // the active source owner and its rail/tunnel layers stay.
                    var component=root.AddComponent<RoaSectorSurface>();var flags=BindingFlags.NonPublic|BindingFlags.Instance;
                    typeof(RoaSectorSurface).GetProperty("Sector").GetSetMethod(true).Invoke(component,new object[]{p});
                    var material=(Material)typeof(RoaSectorSurface).GetMethod("ColorMaterial",flags).Invoke(component,new object[]{"SectorServiceWalkwayDeck",new Color(.43f,.39f,.32f)});material.SetFloat("_Metallic",.08f);material.SetFloat("_Smoothness",.08f);
                    typeof(RoaSectorSurface).GetMethod("Ribbon",flags).Invoke(component,new object[]{root.transform,bridge,relief,material,true});
                    var node=root.transform.Find("SectorBridge_"+bridge.id);var filter=node?.GetComponent<MeshFilter>();var collider=node?.GetComponent<MeshCollider>();var mesh=filter?.sharedMesh;
                    Require(mesh!=null&&collider!=null&&collider.enabled&&!collider.isTrigger&&collider.sharedMesh==mesh,"actual adjacent bridge renderer/collider mesh differs");
                    Require(root.transform.position==Vector3.zero&&root.transform.rotation==Quaternion.identity&&root.transform.lossyScale==Vector3.one&&node.localPosition==Vector3.zero&&node.localRotation==Quaternion.identity&&node.localScale==Vector3.one,"actual adjacent bridge native frame differs");
                    var vertices=mesh.vertices;var indices=mesh.triangles;Require(vertices.Length>=3&&indices.Length>=3&&indices.Length%3==0&&vertices.All(v=>Finite(v.x)&&Finite(v.y)&&Finite(v.z)&&Mathf.Abs(v.x)<=p.width/2+.0001f&&Mathf.Abs(v.z)<=p.depth/2+.0001f)&&indices.All(i=>i>=0&&i<vertices.Length),"actual adjacent clipped bridge top invalid");
                    var top=new RoaMeshSurfaceHeight(mesh);Require(top.TryHeight(x,z,out float firstHeight),"selected adjacent bridge has no actual clipped top triangle");Physics.SyncTransforms();
                    Require(collider.Raycast(new Ray(new Vector3(x,firstHeight+1,z),Vector3.down),out RaycastHit hit,2)&&Mathf.Abs(hit.point.y-firstHeight)<.0001f,"actual adjacent bridge collider/query mismatch");
                    bridgeTops.Add(key,top);var groundEvidence=adjacentEvidence.OfType<JObject>().Single(r=>r.Value<string>("zoneId")==p.zoneId);var layers=groundEvidence["actualNonRailBridgeLayers"] as JArray;if(layers==null){layers=new JArray();groundEvidence["actualNonRailBridgeLayers"]=layers;}
                    layers.Add(new JObject{["bridgeId"]=bridge.id,["style"]=bridge.style,["dryApproachPavement"]=false,["actualProducer"]="RoaSectorSurface.Ribbon+MakeMesh+ClipToSector+RenderMesh",["actualClippedTopMeshSHA256"]=MeshHash(vertices,indices),["actualTopVertices"]=vertices.Length,["actualTopTriangles"]=indices.Length/3,["actualSameMeshCollider"]=true,["actualColliderRayVerified"]=true,["profileWidth"]=p.width,["profileDepth"]=p.depth,["profileGain"]=p.gain,["profileDatum"]=p.datum,["supportOnlyCaptureNotFullBridgeStructureAcceptance"]=true});
                }
                Require(bridgeTops[key].TryHeight(x,z,out float height),"selected adjacent bridge has no actual native top coverage");return height;
            }

            public float Height(float x,float z,float reference)
            {
                if(Mathf.Abs(x)<=owner.width/2&&Mathf.Abs(z)<=owner.depth/2){if(explicitBridge!=null){Require(owner.railInfrastructure==null||owner.railInfrastructure.Length==0,"maintained capture requires explicit native rail/cover context");float? top=explicitBridge(owner,x,z,reference);if(top.HasValue)return top.Value;}return RoaSectorSurface.GroundHeightAt(x,z,reference);}
                double wx=owner.mapMinX+(x/owner.width+.5)*20,wy=owner.mapMinY+(.5-z/owner.depth)*20;var candidates=all.Where(q=>wx>=q.mapMinX-1e-8&&wx<=q.mapMinX+20+1e-8&&wy>=q.mapMinY-1e-8&&wy<=q.mapMinY+20+1e-8).ToArray();Require(candidates.Length>0,"real vehicle wheel leaves available native owner domain");var p=candidates.OrderBy(q=>q.zoneId,StringComparer.Ordinal).First();Require(!p.legacyDam,"adjacent legacy native layer needs explicit capture");
                if(!meshes.ContainsKey(p.zoneId)){var m=RoaSolvedDryRoadRetainingNativeStage.BuildActualGround(p,relief);meshes.Add(p.zoneId,m);heights.Add(p.zoneId,new RoaMeshSurfaceHeight(m));adjacentEvidence.Add(new JObject{["zoneId"]=p.zoneId,["meshSHA256"]=MeshHash(m.vertices,m.triangles),["actualNativeGridBuilt"]=true});}
                float lx=(float)((wx-p.mapMinX-10)/20*p.width),lz=(float)((p.mapMinY+10-wy)/20*p.depth),rf=float.IsNaN(reference)?reference:(reference/owner.gain+owner.datum-p.datum)*p.gain;
                float distance(RoaSectorSurface.Route route){var pts=route.points?.Length>1?route.points:new[]{route.a,route.b};float best=float.PositiveInfinity;for(int i=1;i<pts.Length;i++){Vector2 a=new Vector2(pts[i-1].x,pts[i-1].z),d=new Vector2(pts[i].x,pts[i].z)-a,q=new Vector2(lx,lz)-a;float t=d.sqrMagnitude>0?Mathf.Clamp01(Vector2.Dot(q,d)/d.sqrMagnitude):0;best=Mathf.Min(best,(q-d*t).magnitude);}return best;}
                if(explicitBridge!=null){Require(p.railInfrastructure==null||p.railInfrastructure.Length==0,"maintained adjacent capture requires explicit native rail/cover context");float? top=explicitBridge(p,lx,lz,rf);if(top.HasValue)return(top.Value/p.gain+p.datum-owner.datum)*owner.gain;}
                float h;if(RoaSectorSurface.TryRailLayer(p,relief,lx,lz,rf,out h))return(h/p.gain+p.datum-owner.datum)*owner.gain;
                var selectedBridge=RoaSectorSurface.BridgeAt(p,lx,lz);if(selectedBridge!=null&&selectedBridge.style!="railViaduct"){h=ActualAdjacentBridgeHeight(p,selectedBridge,lx,lz);return(h/p.gain+p.datum-owner.datum)*owner.gain;}
                Require(heights[p.zoneId].TryHeight(lx,lz,out h),"adjacent native wheel support missing");return(h/p.gain+p.datum-owner.datum)*owner.gain;
            }
            public void Dispose(){foreach(var root in bridgeRoots.Values)if(root!=null)Object.DestroyImmediate(root);foreach(var m in meshes.Values)Object.DestroyImmediate(m);}
        }
        private static JObject Header(RoaSectorSurface.Profile p,Mesh after,JObject request,string catalogSHA,string requestSHA)
        {return new JObject{["zoneId"]=p.zoneId,["catalogSHA256"]=catalogSHA,["requestSHA256"]=requestSHA,["captureMode"]=Mode,["afterMeshSHA256"]=MeshHash(after.vertices,after.triangles),["sourceGroundHash"]=p.groundLattice.geometryHash,["sourceProfileHash"]=p.groundLattice.profileGeometryHash,["bindings"]=request["bindings"].DeepClone(),["productionWorldAccepted"]=false};}
        public static void Run()
        {
            string output=Environment.GetEnvironmentVariable("ROA_DRY_ROAD_PHYSICAL_OUT");try{Execute(output);if(Application.isBatchMode)EditorApplication.Exit(0);}catch(Exception error){Debug.LogException(error);if(!string.IsNullOrEmpty(output)&&!File.Exists(output))WriteNew(output,new JObject{["schema"]="roa.dryRoadNativePhysicalCaptureResult.v1",["status"]="HOLD",["message"]=error.ToString(),["captureMode"]=Mode,["productionWorldAccepted"]=false});if(Application.isBatchMode)EditorApplication.Exit(1);else throw;}
        }
        private static JArray SnapshotOriginalMunicipalRadios(JObject request,RoaUnityLocationScene loadedSource)
        {
            JObject Source(string file){string full=Path.GetFullPath(file);var binding=((JArray)request["bindings"]).OfType<JObject>().Single(r=>string.Equals(Path.GetFullPath(r.Value<string>("file")),full,StringComparison.OrdinalIgnoreCase));Bound(request,binding);return (JObject)binding.DeepClone();}
            var result=new JArray();
            foreach(string id in new[]{"relayStation","caravanCamp"})
            {
                string scenePath=KromkaLocationSceneCatalog.ScenePath(id);var sceneRef=Source(Path.Combine(Application.dataPath,"..",scenePath));var definitionRef=Source(Path.Combine(Application.dataPath,"../../data/locations/"+id+".json"));var recipeRef=Source(Path.Combine(Application.dataPath,"../../data/kromka/city-appearance-layouts/"+id+".json"));
                var definition=JObject.Parse(File.ReadAllText(definitionRef.Value<string>("file")));var appearance=JObject.Parse(File.ReadAllText(recipeRef.Value<string>("file")));Require(definition.Value<string>("id")==id&&appearance.Value<string>("id")==id,"original municipal source owner differs");
                bool preview=loadedSource.gameObject.scene.path!=scenePath;var scene=preview?EditorSceneManager.OpenPreviewScene(scenePath):loadedSource.gameObject.scene;
                try
                {
                    var location=preview?scene.GetRootGameObjects().SelectMany(g=>g.GetComponentsInChildren<RoaUnityLocationScene>(true)).Single():loadedSource;
                    var source=((JArray)definition["objects"]).OfType<JObject>().Single(r=>r.Value<string>("id")=="plaza_landmark");var recipe=((JArray)appearance["replacements"]).OfType<JObject>().Single(r=>r.Value<string>("id")=="plaza_landmark");
                    result.Add(RoaNativeBearingSemantics.SnapshotOriginalMunicipalRadio(location,source,recipe,sceneRef,definitionRef,recipeRef));
                }
                finally{if(preview)EditorSceneManager.ClosePreviewScene(scene);}
                Require(FileHash(sceneRef.Value<string>("file"))==sceneRef.Value<string>("sha256"),"original municipal source scene changed while snapshotting");
            }
            return result;
        }
        private static void Execute(string output)
        {
            string requestFile=Environment.GetEnvironmentVariable("ROA_DRY_ROAD_PHYSICAL_REQUEST"),preview=Environment.GetEnvironmentVariable("ROA_SURFACE_PREVIEW_INPUT");Require(!string.IsNullOrEmpty(requestFile)&&!string.IsNullOrEmpty(preview)&&!string.IsNullOrEmpty(output),"explicit physical request/preview/output required");var request=JObject.Parse(File.ReadAllText(requestFile));Require(request.Value<string>("schema")=="roa.dryRoadNativePhysicalCaptureRequest.v1","unknown physical capture schema");CheckBindings(request);string catalogFile=Bound(request,request["catalog"] as JObject),vehicleFile=Bound(request,request["vehicleCatalog"] as JObject);Require(Path.GetFullPath(preview)==catalogFile,"physical capture profile cache differs from actual catalog");Require(Path.GetFullPath(request.Value<string>("projectPath"))==Path.GetFullPath(Path.Combine(Application.dataPath,"..")),"physical project frame differs");
            var fleet=JObject.Parse(File.ReadAllText(vehicleFile));Require(((JArray)fleet["vehicles"]).OfType<JObject>().Select(v=>v.Value<string>("itemId")).OrderBy(x=>x,StringComparer.Ordinal).SequenceEqual(Items),"actual4-family vehicle catalog differs");var profiles=RoaSectorSurface.AllProfiles.ToArray();Require(profiles.Length==197,"full197 native AFTER profile context required");var required=profiles.Where(HasRecipe).Select(p=>p.zoneId).OrderBy(x=>x,StringComparer.Ordinal).ToArray();var owners=request["owners"] as JArray;Require(owners!=null&&owners.OfType<JObject>().Select(o=>o.Value<string>("zoneId")).OrderBy(x=>x,StringComparer.Ordinal).SequenceEqual(required),"physical required owner union differs");string catalogSHA=FileHash(catalogFile),requestSHA=FileHash(requestFile);var completed=new JArray();var relief=Resources.Load<RoaGlobalMapRelief>(RoaGlobalMapRelief.ResourceKey);Require(relief!=null&&relief.Ready,"native relief unavailable");RoaSolvedDryRoadRetainingNativeStage.AssertActualRelief(JObject.Parse(File.ReadAllText(catalogFile))["relief"] as JObject,relief);
            JArray originalMunicipalRadios=null;
            foreach(JObject owner in owners)
            {
                var p=profiles.Single(q=>q.zoneId==owner.Value<string>("zoneId"));Require(p.hasGroundLattice&&p.groundLattice!=null,"actual cached AFTER owner required");ValidateRecipe(p,p.dryRoadCutRetaining);string definitionFile=Bound(request,owner["definition"] as JObject);var definition=JObject.Parse(File.ReadAllText(definitionFile));Require(definition.Value<string>("id")==p.locationId,"canonical native definition owner differs");
                EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.ScenePath(p.locationId));var location=Object.FindFirstObjectByType<RoaUnityLocationScene>();Require(location?.GroundRenderer!=null,"native location source scene missing");if(originalMunicipalRadios==null)originalMunicipalRadios=SnapshotOriginalMunicipalRadios(request,location);RoaSectorSurfaceBaker.SynchronizeNativeFittedBoundary(location,definition);RoaSectorSurface.RestoreSource(location.GroundRenderer);RoaCanonicalSourceTransforms.Apply(location,definition);
                Mesh after=RoaSolvedDryRoadRetainingNativeStage.BuildActualGround(p,relief);var sources=new JArray();var previousGround=RoaVehicleView.EditorGroundHeight;
                try
                {
                    Require(RoaSectorSurface.ProjectNativeTerrainAndPropsForCapture(p.locationId,location.GroundRenderer),"actual terrain/props capture projection failed");
                    var component=location.GroundRenderer.GetComponent<RoaSectorSurface>();var flags=BindingFlags.NonPublic|BindingFlags.Instance;var actualVertices=typeof(RoaSectorSurface).GetField("_surfaceVertices",flags).GetValue(component) as Vector3[];var actualIndices=typeof(RoaSectorSurface).GetField("_surfaceIndices",flags).GetValue(component) as int[];Require(actualVertices!=null&&actualIndices!=null&&MeshHash(actualVertices,actualIndices)==MeshHash(after.vertices,after.triangles),"projected native source mesh differs from exact AFTER export");
                    RoaNativeBearingSemantics semantics=null;
                    if(owner["bearingSemantics"]!=null)semantics=new RoaNativeBearingSemantics((JObject)owner["bearingSemantics"],r=>Bound(request,r),definitionFile,p.zoneId,p.locationId,originalMunicipalRadios.OfType<JObject>().SingleOrDefault(r=>r.Value<string>("locationId")==p.locationId));
                    var contactScope=new ConstructionContactScope(p,definition);
                    var bearings=CaptureBearingsInScope(p,location,definition,after,sources,semantics,contactScope.Required,true);bearings["finiteConstructionContactScope"]=contactScope.Proof();bearings["originalMunicipalRadioVisualSnapshots"]=originalMunicipalRadios.DeepClone();
                    using(var grounds=new NativeGroundSet(p,relief,profiles))
                    {
                        RoaVehicleView.EditorGroundHeight=grounds.Height;var traffic=CaptureTraffic(p,after,fleet,grounds.Height,sources);traffic["vehicleCatalogSHA256"]=FileHash(vehicleFile);traffic["catalogSHA256"]=catalogSHA;traffic["requestSHA256"]=requestSHA;traffic["adjacentNativeGround"]=grounds.adjacentEvidence;
                        bearings["canonicalDefinitionSHA256"]=FileHash(definitionFile);bearings["catalogSHA256"]=catalogSHA;bearings["requestSHA256"]=requestSHA;CheckBindings(request);VerifyDiscovered(traffic);VerifyDiscovered(bearings);Require(FileHash(requestFile)==requestSHA&&FileHash(catalogFile)==catalogSHA,"capture source changed during native measurement");
                        WriteNew(owner.Value<string>("trafficOutput"),traffic);WriteNew(owner.Value<string>("bearingsOutput"),bearings);var row=Header(p,after,request,catalogSHA,requestSHA);row["traffic"]=new JObject{["file"]=Path.GetFullPath(owner.Value<string>("trafficOutput")),["sha256"]=FileHash(owner.Value<string>("trafficOutput"))};row["bearings"]=new JObject{["file"]=Path.GetFullPath(owner.Value<string>("bearingsOutput")),["sha256"]=FileHash(owner.Value<string>("bearingsOutput"))};completed.Add(row);
                    }
                }
                finally{RoaVehicleView.EditorGroundHeight=previousGround;Object.DestroyImmediate(after);}
            }
            CheckBindings(request);WriteNew(output,new JObject{["schema"]="roa.dryRoadNativePhysicalCaptureResult.v1",["status"]="CAPTURED",["captureMode"]=Mode,["actualNativeGeometry"]=true,["requestSHA256"]=requestSHA,["catalogSHA256"]=catalogSHA,["unityVersion"]=Application.unityVersion,["owners"]=completed,["savedScenesChanged"]=false,["productionWorldAccepted"]=false});Debug.Log("[DRY ROAD NATIVE PHYSICAL] actual4-family recorded sweeps and complete native bearing inventories captured; production traversal/scene acceptance pending");
        }
        internal static Vector3[] NativePositionsForSemanticFixture(Mesh mesh)=>Positions(mesh);
        internal static ConvexVolume ProtectedGeometryForSemanticFixture(Vector3[] vertices)=>Box("semantic-fixture-all-native-geometry",vertices,Quaternion.identity,.02f);
        public static void RunFocusedFixture()
        {
            string output=Environment.GetEnvironmentVariable("ROA_DRY_ROAD_PHYSICAL_FIXTURE_OUT");GameObject fixture=null;Mesh after=null;var previousGround=RoaVehicleView.EditorGroundHeight;
            try
            {
                Require(!string.IsNullOrEmpty(output),"new external native fixture output required");
                var a=new[]{new Vector3(-1,0,-2),new Vector3(1,1,2)};float radius=3,angle=.9f,margin=RotationChordBound(radius,angle);var start=a;var end=a.Select(v=>Quaternion.AngleAxis(angle*Mathf.Rad2Deg,Vector3.up)*v+new Vector3(2,.3f,1)).ToArray();var volume=Box("analytic-sweep-fixture",start.Concat(end).ToArray(),Quaternion.identity,margin);var bounds=BoundsOf(volume.vertices);
                for(int n=0;n<=1000;n++)foreach(var v in a){float t=n/1000f;var q=Quaternion.AngleAxis(t*angle*Mathf.Rad2Deg,Vector3.up)*v+new Vector3(2,.3f,1)*t;Require(bounds.Contains(q),"analytic whole-interval swept enclosure missed a real intermediate point");}
                Require(Items.SequenceEqual(new[]{"armyTruck","moped","motorcycle","pickup"}),"public4-family identity changed");
                var crossing=new[]{new Vector3(-10,0,-10),new Vector3(10,0,10)};
                Require(EnvelopeTouchesCapsule(crossing,new Vector3(-20,0,0),new Vector3(20,0,0),.1f),"full geometry edge crossing escaped contact scope");
                Require(EnvelopeTouchesCapsule(crossing,new Vector3(-1,0,0),new Vector3(1,0,0),.1f),"capsule wholly inside native envelope escaped scope");
                Require(EnvelopeTouchesCapsule(new[]{new Vector3(1.01f,0,-2),new Vector3(2,0,2)},new Vector3(0,0,-1),new Vector3(0,0,1),1.02f),"near edge capsule intersection escaped scope");
                Require(!EnvelopeTouchesCapsule(new[]{new Vector3(3,0,-2),new Vector3(4,0,2)},new Vector3(0,0,-1),new Vector3(0,0,1),2),"disjoint full envelope entered contact scope");
                var hazardFixture=new GameObject("AuthoredNonrenderedHazardContractFixture");
                try
                {
                    var hazardMarker=hazardFixture.AddComponent<KromkaPlacedObjectAuthoring>();hazardMarker.Configure("hazard_fixture","mute","anomaly",new[]{"urban-hazard"},true,false,false,false);var field=hazardFixture.AddComponent<KromkaAnomalyAuthoring>();field.Configure("hazard_fixture","mute",2.8f,5000,false);
                    var hazardRow=new JObject{{"id","hazard_fixture"},{"model","mute"},{"role","anomaly"},{"collision","none"},{"urbanPlacement",new JObject{{"kind","nonrendered-hazard"}}}};RoaCanonicalSourceTransforms.ValidateNonrenderedHazard(hazardMarker,hazardRow);
                    void MustReject(JObject bad){bool rejected=false;try{RoaCanonicalSourceTransforms.ValidateNonrenderedHazard(hazardMarker,bad);}catch(InvalidOperationException){rejected=true;}Require(rejected,"invalid nonrendered hazard source/component was accepted");}
                    var badRole=(JObject)hazardRow.DeepClone();badRole["role"]="cover";MustReject(badRole);var badCollision=(JObject)hazardRow.DeepClone();badCollision["collision"]="box";MustReject(badCollision);var badType=(JObject)hazardRow.DeepClone();badType["model"]="other";MustReject(badType);
                    typeof(KromkaAnomalyAuthoring).GetField("_radius",BindingFlags.NonPublic|BindingFlags.Instance).SetValue(field,float.NaN);MustReject(hazardRow);field.Configure("hazard_fixture","mute",2.8f,5000,false);
                    var unexpectedRenderer=hazardFixture.AddComponent<MeshRenderer>();MustReject(hazardRow);Object.DestroyImmediate(unexpectedRenderer);Object.DestroyImmediate(field);MustReject(hazardRow);
                }
                finally{Object.DestroyImmediate(hazardFixture);}
                Require(EnvelopeTouchesCapsule(new[]{new Vector3(5,0,0)},Vector3.zero,Vector3.forward,8)&&!EnvelopeTouchesCapsule(new[]{new Vector3(5,0,0)},Vector3.zero,Vector3.forward,4),"native ownership gain scale fixture failed");
                after=new Mesh{name="DryPhysicalFixture_IndexedGround"};after.vertices=new[]{new Vector3(-40,0,-40),new Vector3(40,0,-40),new Vector3(40,0,40),new Vector3(-40,0,40)};after.triangles=new[]{0,2,1,0,3,2};after.RecalculateBounds();after.RecalculateNormals();var height=new RoaMeshSurfaceHeight(after);
                float Ground(float x,float z,float reference){Require(height.TryHeight(x,z,out float h),"actual fixture wheel leaves indexed ground");return h;}
                RoaVehicleView.EditorGroundHeight=Ground;
                var p=new RoaSectorSurface.Profile{zoneId="dry_physical_native_fixture",locationId="dry_physical_native_fixture",width=80,depth=80,gain=160,groundLattice=new RoaSectorSurface.GroundLattice{geometryHash=MeshHash(after.vertices,after.triangles),profileGeometryHash=BytesHash(Encoding.UTF8.GetBytes("synthetic-native-physical-fixture-v1"))},dryRoadCutRetaining=new Recipe{sourceRouteIds=new[]{"fixture_straight"}},roads=new[]{new RoaSectorSurface.Route{id="fixture_straight",type="road",points=new[]{new RoaSectorSurface.Point{x=0,z=-1,h=0},new RoaSectorSurface.Point{x=0,z=1,h=0}}}}};
                string fleetPath=Path.GetFullPath(Path.Combine(Application.dataPath,"../../data/kromka/vehicles.json"));var fleet=JObject.Parse(File.ReadAllText(fleetPath));var sources=new JArray();int intermediatePoints=0,observedIntervals=0;
                bool Inside(ConvexVolume box,Vector3 point)
                {
                    Vector3 d=point-box.vertices[0];foreach(int index in new[]{1,3,4}){Vector3 axis=box.vertices[index]-box.vertices[0];Require(axis.sqrMagnitude>0,"degenerate native fixture enclosure");float t=Vector3.Dot(d,axis)/axis.sqrMagnitude;if(t<-.0001f||t>1.0001f)return false;}return true;
                }
                void Observe(Rig rig,Pose first,Pose last,ConvexVolume visual,ConvexVolume hull)
                {
                    try
                    {
                        foreach(float t in new[]{.25f,.5f,.75f})
                        {
                            Vector3 feet=Vector3.Lerp(first.feet,last.feet,t);Quaternion yaw=Quaternion.Slerp(first.yaw,last.yaw,t);rig.root.transform.SetPositionAndRotation(feet,yaw);rig.pose.transform.localPosition=Vector3.up*Mathf.Lerp(first.lift,last.lift,t);rig.pose.transform.localRotation=Quaternion.Slerp(first.rotation,last.rotation,t);for(int i=0;i<rig.joints.Length;i++)rig.joints[i].localRotation=Quaternion.Slerp(first.joints[i],last.joints[i],t);
                            rig.view.ApplyWheelSuspension();
                            foreach(Vector3 point in Visual(rig)){Require(Inside(visual,point),"real native interpolated model leaves its continuous sweep envelope");intermediatePoints++;}
                            foreach(Vector3 point in Hull(rig,feet,yaw)){Require(Inside(hull,point),"real runtime collision hull leaves its continuous sweep envelope");intermediatePoints++;}
                        }
                        observedIntervals++;
                    }
                    finally{rig.root.transform.SetPositionAndRotation(last.feet,last.yaw);rig.pose.transform.localPosition=Vector3.up*last.lift;rig.pose.transform.localRotation=last.rotation;for(int i=0;i<rig.joints.Length;i++)rig.joints[i].localRotation=last.joints[i];rig.view.ApplyWheelSuspension();}
                }
                JObject traffic=CaptureTraffic(p,after,fleet,Ground,sources,Observe);var coverage=(JArray)traffic["coverage"];Require(coverage.Count==8&&coverage.OfType<JObject>().All(c=>c.Value<int>("intervals")>=32),"both route directions/four real native factories were not measured");Require(((JArray)traffic["nativeModels"]).Count==4&&observedIntervals==coverage.OfType<JObject>().Sum(c=>c.Value<int>("intervals"))&&intermediatePoints>0,"native interval observation incomplete");
                foreach(JObject model in (JArray)traffic["nativeModels"])Require(((JArray)model["actualWheels"]).Count>=2,"fixture omitted actual imported tyres");
                fixture=new GameObject("DryPhysicalFixture_Transient");var ground=new GameObject("ActualFixtureGround");ground.transform.SetParent(fixture.transform,false);ground.AddComponent<MeshFilter>().sharedMesh=after;var renderer=ground.AddComponent<MeshRenderer>();var location=fixture.AddComponent<RoaUnityLocationScene>();location.Configure(p.locationId,null,renderer,true);
                var prefab=RoaZoneKitCatalog.Instance?.Find("concrete_wall");Require(prefab!=null,"real imported concrete wall fixture model unavailable");var support=new GameObject("RotatedNativeWall");support.transform.SetParent(fixture.transform,false);support.transform.SetPositionAndRotation(new Vector3(8,0,5),Quaternion.Euler(0,31,0));var clone=Object.Instantiate(prefab,support.transform,false);Vector3 originalScale=clone.transform.localScale;
                var marker=support.AddComponent<KromkaPlacedObjectAuthoring>();marker.Configure("fixture_native_wall","concrete_wall","scenery",Array.Empty<string>(),false,true,true);
                var filters=clone.GetComponentsInChildren<MeshFilter>(true).Where(f=>f.sharedMesh!=null&&f.GetComponent<MeshRenderer>()?.enabled==true&&f.gameObject.activeInHierarchy).ToArray();Require(filters.Length>0,"real native bearing fixture has no enabled imported meshes");var native=filters.SelectMany(f=>Positions(f.sharedMesh).Select(v=>f.transform.TransformPoint(v))).ToArray();support.transform.position+=Vector3.down*native.Min(v=>v.y);
                var definition=new JObject{["id"]=p.locationId,["objects"]=new JArray(new JObject{["id"]=marker.StableObjectId,["model"]="concrete_wall",["position"]=V(support.transform.position),["rotation"]=V(support.transform.eulerAngles),["scale"]=V(support.transform.localScale)})};var bearings=CaptureBearings(p,location,definition,after,sources);
                Require(bearings.Value<int>("canonicalObjectCount")==1&&bearings.Value<int>("accountedObjectCount")==1&&((JArray)bearings["volumes"]).Count==1,"real imported bearing inventory not closed");var band=(JArray)bearings["inventory"][0]["actualBaseVertices"];var protectedVolume=bearings["volumes"][0];var pv=new ConvexVolume{vertices=((JArray)protectedVolume["vertices"]).OfType<JObject>().Select(v=>new Vector3(v.Value<float>("x"),v.Value<float>("y"),v.Value<float>("z"))).ToArray()};foreach(JObject vertex in band)Require(Inside(pv,new Vector3(vertex.Value<float>("x"),vertex.Value<float>("y"),vertex.Value<float>("z"))),"rotated native base vertex outside protected volume");Require(clone.transform.localScale==originalScale,"native fixture model scale changed");
                bool contactHold=false;support.transform.position+=Vector3.up*.1f;try{CaptureBearings(p,location,definition,after,sources);}catch(InvalidOperationException error){contactHold=error.Message.Contains("actual native bearing contact HOLD");}finally{support.transform.position-=Vector3.up*.1f;}Require(contactHold,"a real native wall lifted10cm above indexed ground was accepted");
                // Critic counterexample: two unchanged imported wall parts are
                // an explicit transient native assembly. A single imported
                // part may have only one authored lowest vertex, so assuming a
                // rectangular base or choosing an arbitrary mesh axis is unsound.
                // Separating two genuine native bases along root-local X and
                // rotating about root-local Z gives a measured high/low pair.
                Quaternion savedRotation=support.transform.rotation;Vector3 savedPosition=support.transform.position;bool higherBaseHold=false;float unequalBaseHeightSpan=0,nativeBaseSeparation=0;GameObject secondNativePart=null;
                try
                {
                    var sourceLocal=filters.SelectMany(f=>Positions(f.sharedMesh).Select(v=>support.transform.InverseTransformPoint(f.transform.TransformPoint(v)))).ToArray();nativeBaseSeparation=Mathf.Max(2,sourceLocal.Max(v=>v.x)-sourceLocal.Min(v=>v.x)+1);
                    secondNativePart=Object.Instantiate(prefab,support.transform,false);secondNativePart.name="ActualImportedSecondBearingPart";secondNativePart.transform.localPosition+=Vector3.right*nativeBaseSeparation;Require(secondNativePart.transform.localScale==originalScale,"second native bearing part was resized");
                    var tiltedFilters=support.GetComponentsInChildren<MeshFilter>(true).Where(f=>f.sharedMesh!=null&&f.GetComponent<MeshRenderer>()?.enabled==true&&f.gameObject.activeInHierarchy).ToArray();Require(tiltedFilters.Length==filters.Length*2,"two-part native bearing assembly is incomplete");
                    support.transform.rotation=savedRotation*Quaternion.AngleAxis(8,Vector3.forward);var tilted=tiltedFilters.SelectMany(f=>Positions(f.sharedMesh).Select(v=>f.transform.TransformPoint(v))).ToArray();support.transform.position+=Vector3.down*(tilted.Min(v=>v.y)+.00001f);
                    tilted=tiltedFilters.SelectMany(f=>Positions(f.sharedMesh).Select(v=>f.transform.TransformPoint(v))).ToArray();float minimum=tilted.Min(v=>v.y);var oldBand=tilted.Where(v=>v.y<=minimum+.04f).ToArray();Require(oldBand.All(v=>v.y>=-.04f&&v.y<=.04f),"unequal-foot fixture does not reproduce old accepted global band");
                    var authoredBase=new List<Vector3>();foreach(var f in tiltedFilters){var world=Positions(f.sharedMesh).Select(v=>f.transform.TransformPoint(v)).ToArray();var local=world.Select(v=>support.transform.InverseTransformPoint(v)).ToArray();float nativeBottom=local.Min(v=>v.y);for(int i=0;i<world.Length;i++)if(local[i].y<=nativeBottom+.001f)authoredBase.Add(world[i]);}
                    unequalBaseHeightSpan=authoredBase.Max(v=>v.y)-authoredBase.Min(v=>v.y);Require(unequalBaseHeightSpan>.08f,"real tilted native wall did not create unequal bearing levels");
                    try{CaptureBearings(p,location,definition,after,sources);}catch(InvalidOperationException error){higherBaseHold=error.Message.Contains("actual native bearing contact HOLD");}Require(higherBaseHold,"higher unsupported native wall base escaped the original global low band");
                }
                finally{if(secondNativePart!=null)Object.DestroyImmediate(secondNativePart);support.transform.SetPositionAndRotation(savedPosition,savedRotation);}
                foreach(var f in filters)foreach(Vector3 vertex in Positions(f.sharedMesh).Select(v=>f.transform.TransformPoint(v)))Require(Inside(pv,vertex),"full native geometry escaped protected concrete exclusion");
                VerifyDiscovered(traffic);VerifyDiscovered(bearings);var report=new JObject{["schema"]="roa.dryRoadNativePhysicalFixture.v1",["status"]="PASS",["syntheticNativeGroundFixture"]=true,["unityVersion"]=Application.unityVersion,["afterMeshSHA256"]=MeshHash(after.vertices,after.triangles),["vehicleCatalogSHA256"]=FileHash(fleetPath),["nativeModels"]=traffic["nativeModels"].DeepClone(),["coverage"]=coverage.DeepClone(),["observedNativeIntervals"]=observedIntervals,["actualIntermediateMeshAndHullPoints"]=intermediatePoints,["trafficConvexVolumes"]=((JArray)traffic["volumes"]).Count,["analyticIntervalSamples"]=1001,["nativeBearing"]=bearings,["raisedNativeBearingRejected"]=contactHold,["higherUnsupportedAuthoredBaseRejected"]=higherBaseHold,["unequalNativeBaseHeightSpan"]=unequalBaseHeightSpan,["unequalBearingFixture"]=new JObject{["transientAssemblyOfActualImportedParts"]=true,["nativePartInstances"]=2,["rootLocalBaseSeparation"]=nativeBaseSeparation,["rootLocalTiltAxis"]=V(Vector3.forward),["tiltDegrees"]=8,["nativePartsResized"]=false},["completeActualNativeGeometryProtected"]=true,["intendedBearingPatchSemanticsAccepted"]=false,["nativePrefabScalePreserved"]=clone.transform.localScale==originalScale,["productionWorldAccepted"]=false,["gameplayTraversalAccepted"]=false};WriteNew(output,report);
                Debug.Log("[DRY ROAD PHYSICAL FIXTURE] PASS actual4 native factories/tyres, both recorded directions, "+observedIntervals+" continuous enclosures / "+intermediatePoints+" intermediate native points, rotated imported wall contact/volume and10cm negative contact; production traversal pending");if(Application.isBatchMode)EditorApplication.Exit(0);
            }
            catch(Exception e){Debug.LogException(e);if(!string.IsNullOrEmpty(output)&&!File.Exists(output))WriteNew(output,new JObject{["schema"]="roa.dryRoadNativePhysicalFixture.v1",["status"]="HOLD",["message"]=e.ToString(),["productionWorldAccepted"]=false});if(Application.isBatchMode)EditorApplication.Exit(1);else throw;}
            finally{RoaVehicleView.EditorGroundHeight=previousGround;if(fixture!=null)Object.DestroyImmediate(fixture);if(after!=null)Object.DestroyImmediate(after);}
        }
    }
}
#endif
