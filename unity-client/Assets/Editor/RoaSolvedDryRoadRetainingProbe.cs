#if UNITY_EDITOR
using System;using System.Collections.Generic;using System.Linq;using UnityEditor;using UnityEngine;using RealmOfAshes.World;using RealmOfAshes.Editor;using static RealmOfAshes.World.RoaSolvedDryRoadRetaining;
public static class RoaSolvedDryRoadRetainingProbe{
static int checks;static bool Toe(Piece p,bool fill=false)=>p.kind==(fill?"fillToe":"toe")||p.kind==(fill?"fillToeBeam":"toeBeam");static void Good(bool value,string reason){if(!value)throw new Exception(reason);checks++;}static void Reject(Action a,string reason){try{a();}catch(InvalidOperationException e){if(e.Message.Contains(reason)){checks++;return;}throw;}throw new Exception("accepted "+reason);}
static Mesh Ground(float lift){float[] xs={-10,-2,0,2,4,10},zs={-4,0,4};var v=new List<Vector3>();foreach(float z in zs)foreach(float x in xs)v.Add(new Vector3(x,(x<=0?0:x>=2?4:x*2)+lift,z));var ix=new List<int>();for(int j=0;j<2;j++)for(int i=0;i<5;i++){int a=j*6+i,b=a+1,c=a+6,d=c+1;ix.AddRange(new[]{a,c,b,b,c,d});}return new Mesh{vertices=v.ToArray(),triangles=ix.ToArray()};}
static ConvexVolume Box(string id,float x,float y,float z,float h){Vector3[] v={new Vector3(x-h,y-h,z-h),new Vector3(x+h,y-h,z-h),new Vector3(x+h,y-h,z+h),new Vector3(x-h,y-h,z+h),new Vector3(x-h,y+h,z-h),new Vector3(x+h,y+h,z-h),new Vector3(x+h,y+h,z+h),new Vector3(x-h,y+h,z+h)};return new ConvexVolume{id=id,vertices=v,indices=new[]{0,2,1,0,3,2,4,5,6,4,6,7,0,1,5,0,5,4,1,2,6,1,6,5,2,3,7,2,7,6,3,0,4,3,4,7}};}
[MenuItem("Realm of Ashes/Probes/Dry road cut retaining volumes")] public static void Run(){checks=0;var after=Ground(0);var before=Ground(1);var emptyWater=new Mesh();var p=new RoaSectorSurface.Profile{zoneId="fixture",width=320,depth=320,gain=160,hasGroundLattice=true,groundLattice=new RoaSectorSurface.GroundLattice{geometryHash=new string('a',64),profileGeometryHash=new string('b',64)},roads=new[]{new RoaSectorSurface.Route{id="actual-road",type="road",points=new[]{Point(new Vector3(-2,0,-4)),Point(new Vector3(-2,0,4))}}}};
var recipe=new Recipe{schema=RecipeSchema,id="dry-road",sourceRouteIds=new[]{"actual-road"},stableSlope=.5f,minNewCutFullMetres=.0001f,faceFrontCoverFullMetres=.02f,closedPrismEmbedFullMetres=.6f,toeEmbedFullMetres=1.2f,toeWidthIntoRetainedGroundFullMetres=1.6f,toeTopCoverFullMetres=.05f,sourceEarthworkNativeMetres=8,ownershipReachFullMetres=10};
var binding=new NativeBinding{ownerZoneId=p.zoneId,sourceGroundHash=p.groundLattice.geometryHash,sourceProfileHash=p.groundLattice.profileGeometryHash,beforeMeshHash=MeshHash(before.vertices,before.triangles),afterMeshHash=MeshHash(after.vertices,after.triangles),beforeCaptureSHA256=new string('c',64),afterCaptureSHA256=new string('d',64),trafficCaptureSHA256=new string('e',64),bearingsCaptureSHA256=new string('f',64)};
var traffic=new[]{Box("traffic-elsewhere",-7,1,0,.5f)};var bearings=Array.Empty<ConvexVolume>();
MeshData Build(Mesh water=null,ConvexVolume[] hulls=null){var actual=water??emptyWater;binding.actualWaterMeshHash=MeshHash(actual.vertices,actual.triangles);return RoaSolvedDryRoadRetainingProducer.BuildData(p,recipe,before,after,actual,hulls??traffic,bearings,binding);}
var result=Build();Good(result.pieces.Any(q=>q.kind=="cut")&&result.pieces.Any(q=>Toe(q)),"real cut and toe absent");Good(Math.Abs(result.requiredCutArea-result.coveredCutArea)<1e-5&&Math.Abs(result.requiredToeArea-result.coveredToeArea)<1e-5,"area coverage");
var unchangedBinding=binding.beforeMeshHash;binding.beforeMeshHash=binding.afterMeshHash;var unchanged=RoaSolvedDryRoadRetainingProducer.BuildData(p,recipe,after,after,emptyWater,traffic,bearings,binding);Good(unchanged.pieces.Length==0,"unchanged cliff included");binding.beforeMeshHash=unchangedBinding;
var wet=new Mesh{vertices=new[]{new Vector3(.5f,10,-1.1f),new Vector3(.52f,10,-1.1f),new Vector3(.5f,10,-1.08f)},triangles=new[]{0,2,1}};Reject(()=>Build(wet),"actual source wet triangle");p.waterVertices=wet.vertices.Select(Point).ToArray();p.waterIndices=wet.triangles;Reject(()=>Build(),"actual source wet triangle");p.waterVertices=null;p.waterIndices=null;
Reject(()=>Build(null,new[]{Box("truck-on-cut",1,2,-1,.4f)}),"actual 3D volume");
var face=result.pieces.First(q=>q.kind=="cut");int oldId=face.afterTriangleId;face.afterTriangleId=0;result.geometryHash=GeometryHash(result);Reject(()=>ValidateProduced(p,recipe,result,before.vertices,before.triangles,after.vertices,after.triangles,binding.beforeMeshHash),"original indexed source vertex");face.afterTriangleId=oldId;result.geometryHash=GeometryHash(result);
Reject(()=>ValidateProduced(p,recipe,result,before.vertices,before.triangles,after.vertices,after.triangles,new string('0',64)),"genuine BEFORE");
int oldBefore=face.beforeTriangleId;face.beforeTriangleId=0;result.geometryHash=GeometryHash(result);Reject(()=>ValidateProduced(p,recipe,result,before.vertices,before.triangles,after.vertices,after.triangles,binding.beforeMeshHash),"original indexed source vertex");face.beforeTriangleId=oldBefore;result.geometryHash=GeometryHash(result);
var toe=result.pieces.First(q=>Toe(q));float oldToeH=toe.vertices[3].h;toe.vertices[3].h+=2;result.geometryHash=GeometryHash(result);Reject(()=>ValidateProduced(p,recipe,result,before.vertices,before.triangles,after.vertices,after.triangles,binding.beforeMeshHash),toe.kind=="toeBeam"?"whole beam prism differs":"unsupported toe prism base");toe.vertices[3].h=oldToeH;result.geometryHash=GeometryHash(result);
var roadName=p.roads[0].id;p.roads[0].id="foreign-road";Reject(()=>Build(),"missing/foreign road");p.roads[0].id=roadName;
float old=recipe.ownershipReachFullMetres;recipe.ownershipReachFullMetres=0;Reject(()=>Build(),"finite road ownership");recipe.ownershipReachFullMetres=old;

binding.actualWaterMeshHash=MeshHash(emptyWater.vertices,emptyWater.triangles);
var accepted=RoaSolvedDryRoadRetainingProducer.Verify(p,recipe,result,before,after,emptyWater,traffic,bearings,binding);
var acceptanceManifest=new AcceptanceManifest{nativeCaptureManifestSHA256=new string('a',64),entries=new[]{accepted}};
Validate(p,recipe,result,before.vertices,before.triangles,after.vertices,after.triangles,acceptanceManifest);checks++;
// Pond lies beyond x=2 source cut face, inside the embedded back prism, and
// beyond the x=1.6 toe beam: only the whole-prism footprint can see it.
var offsetPond=new Mesh{vertices=new[]{new Vector3(2.1f,10,-1.1f),new Vector3(2.12f,10,-1.1f),new Vector3(2.1f,10,-1.08f)},triangles=new[]{0,2,1}};
var waterTriangle=offsetPond.vertices;
Good(!result.pieces.Where(q=>q.kind=="cut").Any(q=>AreaXZ(OverlapXZ(q.face.Select(x=>x.Vector),waterTriangle))>1e-10)&&result.pieces.Any(q=>AreaXZ(OverlapXZ(PrismFootprint(q.vertices.Select(x=>x.Vector).ToArray()),waterTriangle))>1e-10),"offset-only pond fixture is not outside face and inside prism");
Reject(()=>Build(offsetPond),"actual source wet triangle");binding.actualWaterMeshHash=MeshHash(emptyWater.vertices,emptyWater.triangles);
var savedPieces=result.pieces;double[] savedAreas={result.requiredCutArea,result.coveredCutArea,result.requiredToeArea,result.coveredToeArea};
result.pieces=Array.Empty<Piece>();result.requiredCutArea=result.coveredCutArea=result.requiredToeArea=result.coveredToeArea=0;result.geometryHash=GeometryHash(result);
Reject(()=>RoaSolvedDryRoadRetainingProducer.Verify(p,recipe,result,before,after,emptyWater,traffic,bearings,binding),"independent exact producer replay");
Reject(()=>Validate(p,recipe,result,before.vertices,before.triangles,after.vertices,after.triangles,acceptanceManifest),"independent accepted geometry");
result.pieces=savedPieces;result.requiredCutArea=savedAreas[0];result.coveredCutArea=savedAreas[1];result.requiredToeArea=savedAreas[2];result.coveredToeArea=savedAreas[3];result.geometryHash=GeometryHash(result);
result.requiredCutArea=result.coveredCutArea=0;result.geometryHash=GeometryHash(result);
Reject(()=>RoaSolvedDryRoadRetainingProducer.Verify(p,recipe,result,before,after,emptyWater,traffic,bearings,binding),"independent exact producer replay");
result.requiredCutArea=savedAreas[0];result.coveredCutArea=savedAreas[1];result.geometryHash=GeometryHash(result);
result.pieces=savedPieces.Where(q=>!Toe(q)).ToArray();result.requiredToeArea=result.coveredToeArea=0;result.geometryHash=GeometryHash(result);
Reject(()=>RoaSolvedDryRoadRetainingProducer.Verify(p,recipe,result,before,after,emptyWater,traffic,bearings,binding),"independent exact producer replay");
Reject(()=>Validate(p,recipe,result,before.vertices,before.triangles,after.vertices,after.triangles,acceptanceManifest),"independent accepted geometry");
result.pieces=savedPieces;result.requiredToeArea=savedAreas[2];result.coveredToeArea=savedAreas[3];result.geometryHash=GeometryHash(result);
Validate(p,recipe,result,before.vertices,before.triangles,after.vertices,after.triangles,acceptanceManifest);checks++;
var changedBeforeVertices=before.vertices;float savedBeforeH=changedBeforeVertices[0].y;
changedBeforeVertices[0].y+=.1f;before.vertices=changedBeforeVertices;
try{Reject(()=>Validate(p,recipe,result,before.vertices,before.triangles,after.vertices,after.triangles,acceptanceManifest),"stale accepted native source");}
finally{changedBeforeVertices[0].y=savedBeforeH;before.vertices=changedBeforeVertices;}
Reject(()=>Validate(p,recipe,result,before.vertices,before.triangles,after.vertices,after.triangles,null),"persisted native acceptance");
GameObject root=null;Material material=null;Mesh rendered=null;
try{
root=new GameObject("DryRoadCutNativeFixture");var shader=Shader.Find("Universal Render Pipeline/Lit")??Shader.Find("Standard");Require(shader!=null,"fixture shader absent");material=new Material(shader);
rendered=RoaSolvedDryRoadRetaining.Build(root.transform,p,recipe,result,material,before.vertices,before.triangles,after.vertices,after.triangles,acceptanceManifest);
Physics.SyncTransforms();var panel=result.pieces.First(q=>q.kind=="cut");var f=panel.face.Select(q=>q.Vector).ToArray();var normal=Vector3.Cross(f[1]-f[0],f[2]-f[0]).normalized;var centre=(f[0]+f[1]+f[2])/3;
var collider=root.GetComponentInChildren<MeshCollider>();Good(collider!=null&&collider.Raycast(new Ray(centre+normal*2,-normal),out RaycastHit hit,3)&&Mathf.Abs(hit.distance-(2-recipe.faceFrontCoverFullMetres))<.005f,"actual closed collider ray contact absent");
Debug.Log("[DRY ROAD CUT RETAINING] PASS "+checks+" focused geometry/guard/physical-ray fixtures; production native mesh inputs and world scene acceptance remain pending.");
}finally{if(root!=null)UnityEngine.Object.DestroyImmediate(root);if(rendered!=null)UnityEngine.Object.DestroyImmediate(rendered);if(material!=null)UnityEngine.Object.DestroyImmediate(material);foreach(var m in new[]{after,before,emptyWater,wet,offsetPond})if(m!=null)UnityEngine.Object.DestroyImmediate(m);}
}
[MenuItem("Realm of Ashes/Probes/Dry road raised fill and original soil bearing")]
public static void RunRaisedFill()=>RunRaisedFillFixtures(true);
private static void RunRaisedFillFixtures(bool exitWhenDone)
{
try
{
 Run(); // Existing cut/water/collider/forgery cases must keep passing.
 string output=Environment.GetEnvironmentVariable("ROA_DRY_ROAD_FILL_FIXTURE_OUT");Require(!string.IsNullOrEmpty(output)&&!System.IO.File.Exists(output),"new external fill fixture output required");
 string repo=System.IO.Path.GetFullPath(System.IO.Path.Combine(Application.dataPath,"../.."));output=System.IO.Path.GetFullPath(output);Require(!output.StartsWith(repo+System.IO.Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase),"external fill fixture only");
 var after=Ground(0);var before=new Mesh{vertices=after.vertices.Select(v=>new Vector3(v.x,0,v.z)).ToArray(),triangles=after.triangles};var water=new Mesh();GameObject root=null;Mesh rendered=null;Material material=null;
 try
 {
  var p=new RoaSectorSurface.Profile{zoneId="fill_fixture",width=320,depth=320,gain=160,hasGroundLattice=true,groundLattice=new RoaSectorSurface.GroundLattice{geometryHash=new string('a',64),profileGeometryHash=new string('b',64)},roads=new[]{new RoaSectorSurface.Route{id="actual-road",type="road",points=new[]{Point(new Vector3(-2,0,-4)),Point(new Vector3(-2,0,4))}}}};
  var r=new Recipe{schema=RecipeSchema,id="fill-road",retainRaisedFill=true,sourceRouteIds=new[]{"actual-road"},stableSlope=.5f,minNewCutFullMetres=.0001f,faceFrontCoverFullMetres=.02f,closedPrismEmbedFullMetres=.6f,toeEmbedFullMetres=1.2f,toeWidthIntoRetainedGroundFullMetres=1.6f,toeTopCoverFullMetres=.05f,sourceEarthworkNativeMetres=8,ownershipReachFullMetres=10};p.dryRoadCutRetaining=r;
  var b=new NativeBinding{ownerZoneId=p.zoneId,sourceGroundHash=p.groundLattice.geometryHash,sourceProfileHash=p.groundLattice.profileGeometryHash,beforeMeshHash=MeshHash(before.vertices,before.triangles),afterMeshHash=MeshHash(after.vertices,after.triangles),beforeCaptureSHA256=new string('c',64),afterCaptureSHA256=new string('d',64),trafficCaptureSHA256=new string('e',64),bearingsCaptureSHA256=new string('f',64),actualWaterMeshHash=MeshHash(water.vertices,water.triangles)};
  var traffic=new[]{Box("traffic-elsewhere",-7,1,0,.5f)};var empty=Array.Empty<ConvexVolume>();
  MeshData Build(ConvexVolume[] t=null)=>RoaSolvedDryRoadRetainingProducer.BuildData(p,r,before,after,water,t??traffic,empty,b);
  var data=Build();Good(data.requiredCutArea==0&&data.requiredFillArea>0&&Math.Abs(data.requiredFillArea-data.coveredFillArea)<1e-5,"real signed fill coverage absent");Good(data.pieces.Any(q=>q.kind=="fill")&&data.pieces.Any(q=>Toe(q,true)),"real original-soil heel absent");
  var panel=data.pieces.First(q=>q.kind=="fill");var heel=data.pieces.First(q=>Toe(q,true));var original=new IndexedMesh(before.vertices,before.triangles);foreach(var h in data.pieces.Where(q=>Toe(q,true)))original.CoveredBelow(h.vertices.Skip(3).Select(q=>q.Vector).ToArray(),.05f);
  var saved=data.pieces;data.pieces=saved.Where(q=>!Toe(q,true)).ToArray();data.requiredToeArea=data.coveredToeArea=0;data.geometryHash=GeometryHash(data);Reject(()=>ValidateProduced(p,r,data,before.vertices,before.triangles,after.vertices,after.triangles,b.beforeMeshHash),(data.toeBeams?.Length??0)>0?"whole beam":"original-soil heel bearing");data=Build();
  var centre=panel.face.Select(q=>q.Vector).Aggregate(Vector3.zero,(a,v)=>a+v)/3;Reject(()=>Build(new[]{Box("vehicle-on-fill-wall",centre.x,centre.y,centre.z,.2f)}),"actual 3D volume");
  heel=data.pieces.First(q=>Toe(q,true));float y=heel.vertices[3].h;heel.vertices[3].h+=3;data.geometryHash=GeometryHash(data);Reject(()=>ValidateProduced(p,r,data,before.vertices,before.triangles,after.vertices,after.triangles,b.beforeMeshHash),heel.kind=="fillToeBeam"?"whole beam prism differs":"unsupported toe prism base");heel.vertices[3].h=y;data.geometryHash=GeometryHash(data);
  double area=data.requiredFillArea;data.requiredFillArea=data.coveredFillArea=0;data.geometryHash=GeometryHash(data);Reject(()=>RoaSolvedDryRoadRetainingProducer.Verify(p,r,data,before,after,water,traffic,empty,b),"independent exact producer replay");data.requiredFillArea=data.coveredFillArea=area;data.geometryHash=GeometryHash(data);
  var accepted=RoaSolvedDryRoadRetainingProducer.Verify(p,r,data,before,after,water,traffic,empty,b);var manifest=new AcceptanceManifest{nativeCaptureManifestSHA256=new string('1',64),entries=new[]{accepted}};Validate(p,r,data,before.vertices,before.triangles,after.vertices,after.triangles,manifest);
  root=new GameObject("ActualRaisedFillColliderFixture");material=new Material(Shader.Find("Universal Render Pipeline/Lit")??Shader.Find("Standard"));rendered=RoaSolvedDryRoadRetaining.Build(root.transform,p,r,data,material,before.vertices,before.triangles,after.vertices,after.triangles,manifest);var collider=root.GetComponentInChildren<MeshCollider>();Require(collider!=null&&collider.sharedMesh==rendered,"actual raised-fill collider absent");Physics.SyncTransforms();var face=panel.face.Select(q=>q.Vector).ToArray();var normal=Vector3.Cross(face[1]-face[0],face[2]-face[0]).normalized;Require(collider.Raycast(new Ray(centre+normal*2,-normal),out RaycastHit hit,3)&&Mathf.Abs(hit.distance-(2-r.faceFrontCoverFullMetres))<.005f,"actual raised-fill physical ray failed");
  System.IO.File.WriteAllText(output,JsonUtility.ToJson(new FillFixtureResult{status="PASS_ACTUAL_CUT_AND_RAISED_FILL_GEOMETRY",checks=checks,recipe=r,mesh=data},true));
 }
 finally{if(root!=null)UnityEngine.Object.DestroyImmediate(root);if(rendered!=null)UnityEngine.Object.DestroyImmediate(rendered);if(material!=null)UnityEngine.Object.DestroyImmediate(material);foreach(var m in new[]{after,before,water})if(m!=null)UnityEngine.Object.DestroyImmediate(m);}
 if(exitWhenDone&&Application.isBatchMode)EditorApplication.Exit(0);
}
catch(Exception e){if(!exitWhenDone)throw;Debug.LogException(e);if(Application.isBatchMode)EditorApplication.Exit(1);else throw;}
}
[Serializable] private sealed class FillFixtureResult{public string status;public int checks;public Recipe recipe;public MeshData mesh;}
[MenuItem("Realm of Ashes/Probes/Dry road retaining save reload")]
 public static void RunPersistence()
{
try{checks=0;string persistenceOut=Environment.GetEnvironmentVariable("ROA_DRY_ROAD_PERSISTENCE_OUT");Require(!string.IsNullOrEmpty(persistenceOut),"explicit persistence output required");Environment.SetEnvironmentVariable("ROA_DRY_ROAD_FILL_FIXTURE_OUT",System.IO.Path.Combine(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(persistenceOut)),"actual-cut-fill-fixture.json"));RunRaisedFillFixtures(false);NativeMeshRefinementFixture();PositiveConnectionFixture();Persistence();if(Application.isBatchMode)EditorApplication.Exit(0);}catch(Exception e){Debug.LogException(e);if(Application.isBatchMode)EditorApplication.Exit(1);else throw;}
}
static void NativeMeshRefinementFixture()
{
var type=typeof(RoaSolvedDryRoadRetainingProducer);var flags=System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Static;var prepare=type.GetMethod("PrepareNativeParts",flags);var clear=type.GetMethod("ActualNativeMeshClear",flags);Require(prepare!=null&&clear!=null,"native refinement fixture API absent");
object Call(System.Reflection.MethodInfo method,params object[] args){try{return method.Invoke(null,args);}catch(System.Reflection.TargetInvocationException e){throw e.InnerException??e;}}
var prism=new[]{new Vector3(-.5f,.5f,-.5f),new Vector3(.5f,.5f,-.5f),new Vector3(0,.5f,.5f),new Vector3(-.5f,-.5f,-.5f),new Vector3(.5f,-.5f,-.5f),new Vector3(0,-.5f,.5f)};
NativeCollisionPart Part(Vector3[] v,int[] ix,bool surface=false)=>new NativeCollisionPart{vertices=v,indices=ix,meshHash=MeshHash(v,ix),sourceRefHash=new string('a',64),surfaceOnly=surface};
ConvexVolume Bound(NativeCollisionPart part){var box=Box("native-fixture/complete-native-geometry",0,0,0,3);box.actualNativeParts=new[]{part};return box;}
bool IsClear(NativeCollisionPart part){var box=Bound(part);Call(prepare,box);return(bool)Call(clear,prism,box);}
NativeCollisionPart Plane(float y,bool surface=true)=>Part(new[]{new Vector3(-2,y,-2),new Vector3(2,y,-2),new Vector3(-2,y,2),new Vector3(2,y,2)},new[]{0,2,1,1,2,3},surface);
Good(IsClear(Plane(.6f)),"complete native finish separated from prism was blocked by padded Box");Good(!IsClear(Plane(.3f)),"actual native finish crossing was accepted");Good(!IsClear(Plane(.5f)),"coplanar native finish contact was accepted");
var outer=Box("closed-native",0,0,0,2);Good(!IsClear(Part(outer.vertices,outer.indices)),"prism contained entirely inside a native solid was accepted");
var inner=Box("inside-prism",0,0,0,.05f);Good(!IsClear(Part(inner.vertices,inner.indices)),"native solid contained entirely inside prism was accepted");
var far=Box("actual-far-native",1.5f,0,0,.1f);Good(IsClear(Part(far.vertices,far.indices)),"actual separated native solid was blocked by root Box");
var seamVertices=outer.indices.Select(i=>outer.vertices[i]).ToArray();Good(!IsClear(Part(seamVertices,Enumerable.Range(0,seamVertices.Length).ToArray())),"exact native seam welding lost closed-solid containment");
var open=Part(outer.vertices,outer.indices.Skip(3).ToArray());Good(!IsClear(open),"unknown open native topology escaped conservative exclusion");
NativeCollisionPart Joined(params NativeCollisionPart[] parts){var vertices=new List<Vector3>();var indices=new List<int>();foreach(var part in parts){int start=vertices.Count;vertices.AddRange(part.vertices);indices.AddRange(part.indices.Select(i=>i+start));}return Part(vertices.ToArray(),indices.ToArray());}
var otherFar=Box("other-far-native",-1.5f,0,0,.1f);var farOpen=Part(otherFar.vertices,otherFar.indices.Skip(3).ToArray());
Good(IsClear(Joined(Part(far.vertices,far.indices),farOpen)),"disconnected open native component reserved the complete empty part gap");
Good(!IsClear(Joined(Part(outer.vertices,outer.indices),farOpen)),"closed component containment was lost beside an open component");
Good(!IsClear(Joined(Part(far.vertices,far.indices),open)),"unknown open component bounds escaped beside a closed component");
var forged=Plane(.6f);forged.meshHash=new string('b',64);Reject(()=>Call(prepare,Bound(forged)),"changed/incomplete actual native collision mesh");
var fakeSurface=Part(outer.vertices,outer.indices,true);Reject(()=>Call(prepare,Bound(fakeSurface)),"declared complete horizontal finish mesh");
Debug.Log("[NATIVE MESH REFINEMENT] PASS complete-surface contact, closed-solid containment, exact seam welding, unknown topology and changed geometry fixtures.");
}
static void PositiveConnectionFixture()
{
var p=new[]{new Vector3(-.5f,.5f,-.5f),new Vector3(.5f,.5f,-.5f),new Vector3(0,.5f,.5f),new Vector3(-.5f,-.5f,-.5f),new Vector3(.5f,-.5f,-.5f),new Vector3(0,-.5f,.5f)};
Good(PositivePrismIntersection(p,p),"actual overlapping parent/beam connection rejected");Good(!PositivePrismIntersection(p,p.Select(v=>v+Vector3.up).ToArray()),"mere shared face claimed positive-volume parent contact");Good(!PositivePrismIntersection(p,p.Select(v=>v+Vector3.right*2).ToArray()),"disconnected parent/beam accepted");
}
static void Persistence()
{
Require(Application.isBatchMode,"persistence fixture requires an isolated batch editor");string output=Environment.GetEnvironmentVariable("ROA_DRY_ROAD_PERSISTENCE_OUT");Require(!string.IsNullOrEmpty(output),"explicit external persistence result path required");
string repo=System.IO.Path.GetFullPath(System.IO.Path.Combine(Application.dataPath,"../.."));output=System.IO.Path.GetFullPath(output);Require(!output.StartsWith(repo+System.IO.Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)&&!System.IO.File.Exists(output),"fixture output must be new and external");
string token=Guid.NewGuid().ToString("N"),zone="dry_fixture_"+token,folder="Assets/Editor/DryRoadRetainingFixture/"+token;System.IO.Directory.CreateDirectory(folder);AssetDatabase.Refresh();
var p=new RoaSectorSurface.Profile{zoneId=zone,locationId=zone,width=320,depth=320,gain=160,hasGroundLattice=true,groundLattice=new RoaSectorSurface.GroundLattice{geometryHash=new string('a',64),profileGeometryHash=new string('b',64),codeHash=new string('c',64)},waterVertices=Array.Empty<RoaSectorSurface.Point>(),waterIndices=Array.Empty<int>(),roads=new[]{new RoaSectorSurface.Route{id="actual-road",type="road",points=new[]{Point(new Vector3(-2,0,-4)),Point(new Vector3(-2,0,4))}}}};
var recipe=new Recipe{schema=RecipeSchema,id="dry-road",sourceRouteIds=new[]{"actual-road"},stableSlope=.5f,minNewCutFullMetres=.0001f,faceFrontCoverFullMetres=.02f,closedPrismEmbedFullMetres=.6f,toeEmbedFullMetres=1.2f,toeWidthIntoRetainedGroundFullMetres=1.6f,toeTopCoverFullMetres=.05f,sourceEarthworkNativeMetres=8,ownershipReachFullMetres=10};p.dryRoadCutRetaining=recipe;
Mesh before=Ground(1),after=Ground(0),water=new Mesh{name="ExplicitEmptyNativeWater"};Mesh rebuilt=null;Material concrete=null;
try
{
var traffic=new[]{Box("native-fixture-traffic",-7,1,0,.5f)};var bearings=Array.Empty<ConvexVolume>();string nativeCapture=Hash(w=>{Text(w,"roa.syntheticUnityDryRoadCapture.v1");Text(w,zone);Text(w,MeshHash(before.vertices,before.triangles));Text(w,MeshHash(after.vertices,after.triangles));});
var binding=new NativeBinding{ownerZoneId=zone,sourceGroundHash=p.groundLattice.geometryHash,sourceProfileHash=p.groundLattice.profileGeometryHash,beforeMeshHash=MeshHash(before.vertices,before.triangles),afterMeshHash=MeshHash(after.vertices,after.triangles),actualWaterMeshHash=MeshHash(water.vertices,water.triangles),beforeCaptureSHA256=nativeCapture,afterCaptureSHA256=nativeCapture,trafficCaptureSHA256=VolumesHash(traffic),bearingsCaptureSHA256=VolumesHash(bearings)};
var data=RoaSolvedDryRoadRetainingProducer.BuildData(p,recipe,before,after,water,traffic,bearings,binding);var index=RoaSolvedDryRoadRetainingProducer.PublishVerifiedResources(p,recipe,data,before,after,water,traffic,bearings,binding,nativeCapture);
var compact=RoaSolvedDryRoadRetainingProducer.CompactDeliveryHeader(data,index.renderMeshHash);p.solvedDryRoadRetainingMeshes=new[]{compact};
Require(compact.bakedPieceCount==data.pieces.Length&&compact.compactHeaderHash==CompactHeaderHash(compact),"fixture compact header differs from actual accepted construction");
var compactManifest=JsonUtility.FromJson<AcceptanceManifest>(Resources.Load<TextAsset>(index.acceptanceResourceKey).text);var acceptedMesh=Resources.Load<Mesh>(index.renderResourceKey);Require(acceptedMesh!=null,"fixture accepted Mesh resource missing");
ValidateBaked(p,recipe,compact,before.vertices,before.triangles,after.vertices,after.triangles,compactManifest,acceptedMesh);
string savedHeaderHash=compact.compactHeaderHash;double savedRequired=compact.requiredCutArea,savedCovered=compact.coveredCutArea;compact.requiredCutArea+=1;compact.coveredCutArea+=1;compact.compactHeaderHash=CompactHeaderHash(compact);
try{Reject(()=>ValidateBaked(p,recipe,compact,before.vertices,before.triangles,after.vertices,after.triangles,compactManifest,acceptedMesh),"compact retaining header changed");}finally{compact.requiredCutArea=savedRequired;compact.coveredCutArea=savedCovered;compact.compactHeaderHash=savedHeaderHash;}
var forgedMesh=UnityEngine.Object.Instantiate(acceptedMesh);try{var normals=forgedMesh.normals;Require(normals.Length>0,"fixture real mesh normals absent");normals[0]=-normals[0];forgedMesh.normals=normals;Reject(()=>ValidateBaked(p,recipe,compact,before.vertices,before.triangles,after.vertices,after.triangles,compactManifest,forgedMesh),"accepted render geometry differs");}finally{UnityEngine.Object.DestroyImmediate(forgedMesh);}
Reject(()=>ValidateBaked(p,recipe,compact,before.vertices,before.triangles,after.vertices,after.triangles,null,acceptedMesh),"persisted baked acceptance");
var normalized=JsonUtility.FromJson<MeshData>(JsonUtility.ToJson(compact));ValidateBaked(p,recipe,normalized,before.vertices,before.triangles,after.vertices,after.triangles,compactManifest,acceptedMesh);
Require(System.Text.Encoding.UTF8.GetByteCount(JsonUtility.ToJson(compact))<10000,"fixture player profile retained editor audit data");
// NewScene unloads transient meshes even when a managed local still refers to
// them. Persist the exact AFTER input before testing a real scene transition.
AssetDatabase.CreateAsset(after,folder+"/after.asset");AssetDatabase.SaveAssets();
var scene=UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene,UnityEditor.SceneManagement.NewSceneMode.Single);var root=new GameObject("DryRoadPersistedFixture");
var shader=Shader.Find("Universal Render Pipeline/Lit")??Shader.Find("Standard");Require(shader!=null,"persistence fixture shader absent");concrete=new Material(shader);string materialPath=folder+"/concrete.mat";AssetDatabase.CreateAsset(concrete,materialPath);
var rendered=BuildFromResources(root.transform,p,concrete,after.vertices,after.triangles);Require(rendered!=null,"resource caller omitted real concrete");string renderedHash=MeshHash(rendered.vertices,rendered.triangles);if(!AssetDatabase.Contains(rendered))AssetDatabase.CreateAsset(rendered,folder+"/retaining.asset");
string profilePath=folder+"/profile.json";System.IO.File.WriteAllText(profilePath,RoaFiniteRoadFormation.EncodeProfile(p),new System.Text.UTF8Encoding(false));AssetDatabase.ImportAsset(profilePath,ImportAssetOptions.ForceSynchronousImport);AssetDatabase.SaveAssets();string scenePath=folder+"/fixture.unity";Require(UnityEditor.SceneManagement.EditorSceneManager.SaveScene(scene,scenePath),"fixture scene did not save");
UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene,UnityEditor.SceneManagement.NewSceneMode.Single);
foreach(string key in new[]{index.acceptanceResourceKey,BindingResourceKey(p)}){var asset=Resources.Load<TextAsset>(key);Require(asset!=null,"missing saved native resource");Resources.UnloadAsset(asset);}var savedBefore=Resources.Load<Mesh>(index.beforeResourceKey);Require(savedBefore!=null,"saved BEFORE resource missing");Resources.UnloadAsset(savedBefore);
UnityEditor.SceneManagement.EditorSceneManager.OpenScene(scenePath,UnityEditor.SceneManagement.OpenSceneMode.Single);root=GameObject.Find("DryRoadPersistedFixture");Require(root!=null,"saved retaining scene did not reload");var collider=root.GetComponentInChildren<MeshCollider>();Require(collider!=null&&AssetDatabase.Contains(collider.sharedMesh)&&MeshHash(collider.sharedMesh.vertices,collider.sharedMesh.triangles)==renderedHash,"saved native collider bytes changed");
var profileText=AssetDatabase.LoadAssetAtPath<TextAsset>(profilePath);var reloadedProfile=RoaFiniteRoadFormation.DecodeProfile(profileText.text);var reloadRoot=new GameObject("DryRoadResourceReloadFixture");rebuilt=BuildFromResources(reloadRoot.transform,reloadedProfile,concrete,after.vertices,after.triangles);Require(rebuilt!=null&&MeshHash(rebuilt.vertices,rebuilt.triangles)==renderedHash,"immutable source/acceptance resources did not reconstruct exact mesh after reload");
var panel=data.pieces.First(q=>q.kind=="cut");var f=panel.face.Select(q=>q.Vector).ToArray();var normal=Vector3.Cross(f[1]-f[0],f[2]-f[0]).normalized;var centre=(f[0]+f[1]+f[2])/3;Physics.SyncTransforms();Require(collider.Raycast(new Ray(centre+normal*2,-normal),out RaycastHit hit,3)&&Mathf.Abs(hit.distance-(2-recipe.faceFrontCoverFullMetres))<.005f,"saved/reloaded actual MeshCollider ray failed");
var report=new Newtonsoft.Json.Linq.JObject{["schema"]="roa.dryRoadRetainingUnityPersistenceFixture.v1",["status"]="PASS",["unityVersion"]=Application.unityVersion,["syntheticNativeFixture"]=true,["sceneSavedReloaded"]=true,["acceptanceTextImportedReloaded"]=true,["beforeMeshAssetReloaded"]=true,["immutableResourceCallerExact"]=true,["compactProfileDelivery"]=true,["compactCoverageTamperRejected"]=true,["acceptedMeshNormalTamperRejected"]=true,["compactProfileJsonNormalized"]=true,["nativeColliderRay"]=true,["worldNativeAccepted"]=false,["scenePath"]=scenePath,["renderedMeshSHA256"]=renderedHash,["nativeCaptureSHA256"]=nativeCapture,["resourceBinding"]=Newtonsoft.Json.Linq.JObject.Parse(JsonUtility.ToJson(index))};
System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(output));using(var stream=new System.IO.FileStream(output,System.IO.FileMode.CreateNew,System.IO.FileAccess.Write))using(var writer=new System.IO.StreamWriter(stream,new System.Text.UTF8Encoding(false)))writer.Write(report.ToString(Newtonsoft.Json.Formatting.None)+"\n");Debug.Log("[DRY ROAD RETAINING PERSISTENCE] PASS actual Unity mesh/assets/acceptance import, saved scene reload and physical ray; synthetic fixture, production world acceptance pending.");
}
finally{if(before!=null&&!AssetDatabase.Contains(before))UnityEngine.Object.DestroyImmediate(before);if(after!=null&&!AssetDatabase.Contains(after))UnityEngine.Object.DestroyImmediate(after);if(water!=null&&!AssetDatabase.Contains(water))UnityEngine.Object.DestroyImmediate(water);if(rebuilt!=null&&!AssetDatabase.Contains(rebuilt))UnityEngine.Object.DestroyImmediate(rebuilt);}
}
}
#endif
