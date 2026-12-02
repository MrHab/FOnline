#if UNITY_EDITOR
using System;
using System.IO;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using UnityEditor;
using UnityEngine;
using Object=UnityEngine.Object;
namespace RealmOfAshes.EditorTools {
 public static class RoaSolvedCrossingFormationFixture {
  static void Need(bool v,string s){if(!v)throw new InvalidOperationException(s);}
  static RoaSectorSurface.Point P(float x,float z)=>new RoaSectorSurface.Point{x=x,z=z};
  static RoaSectorSurface.Profile Fixture(bool formation,bool cut){
   var core=new[]{P(5,-4),P(7,-4),P(7,4),P(5,4)};
   return new RoaSectorSurface.Profile{zoneId="explicit_solved_dry_formation",locationId="explicit_solved_dry_formation",width=320,depth=320,mapMinX=100,mapMinY=100,mapSpan=20,gain=160,terrainSegments=128,waterVertices=Array.Empty<RoaSectorSurface.Point>(),waterIndices=Array.Empty<int>(),waterEdges=Array.Empty<RoaSectorSurface.Edge>(),roads=Array.Empty<RoaSectorSurface.Route>(),bridges=Array.Empty<RoaSectorSurface.Route>(),corridors=Array.Empty<RoaSectorSurface.Corridor>(),foundations=new[]{
    new RoaSectorSurface.Foundation{id="known_geological_native_core",x=6,z=0,halfX=1,halfZ=4,shape="polygon",points=core,height=4,blend=12,urbanSupport=true,afterHydro=true,nativeRoot=true},
    new RoaSectorSurface.Foundation{id="actual_producer_formation_fixture",x=0,z=0,halfX=2,halfZ=20,shape="polygon",points=new[]{P(-2,-20),P(2,-20),P(2,20),P(-2,20)},height=-1,blend=.25f,afterRoads=true,fillWater=!cut,cutOnly=cut,solvedCrossingDryFormation=formation,crossingFormationRole=cut?"dry-span-cut":"bearing-seat"},
    new RoaSectorSurface.Foundation{id="known_late_native_soil",x=6,z=0,halfX=1,halfZ=4,shape="polygon",points=core,height=4,blend=12,afterHydro=true,afterRoads=true,nativePadSupport=true,roadCutCompatibleSoil=true,roadCutGuardBand=.1f}
   }};
  }
  public static void Run(){RoaGlobalMapRelief relief=null;Mesh oldMesh=null,newMesh=null;try{
   string output=Environment.GetEnvironmentVariable("ROA_SOLVED_FORMATION_FIXTURE_OUT");Need(!string.IsNullOrEmpty(output)&&!File.Exists(output),"Fresh external actual formation fixture output required");
   relief=ScriptableObject.CreateInstance<RoaGlobalMapRelief>();relief.Heights=new float[4];var rows=new JArray();int comparisons=0;
   foreach(bool cut in new[]{false,true}){
    var old=Fixture(false,cut);var next=Fixture(true,cut);oldMesh=RoaSolvedDryRoadRetainingNativeStage.BuildActualGround(old,relief);newMesh=RoaSolvedDryRoadRetainingNativeStage.BuildActualGround(next,relief);var oldSoil=new RoaMeshSurfaceHeight(oldMesh);var soil=new RoaMeshSurfaceHeight(newMesh);
    Need(oldSoil.TryHeight(0,0,out float bad)&&bad>-.9f,"Real old indexed shoulder does not reproduce formation backfill");Need(soil.TryHeight(0,0,out float good)&&Mathf.Abs(good+1)<.00001f,"Actual indexed dry seat/cut remains backfilled");
    float maxParity=0,maxCore=0;for(int i=0;i<=80;i++){float z=-10+i*.25f;Need(soil.TryHeight(0,z,out float h),"Missing actual indexed formation height");maxParity=Mathf.Max(maxParity,Mathf.Abs(h+1));comparisons++;}
    for(int i=0;i<=32;i++){float z=-4+i*.25f;float h=RoaSectorSurface.Height(next,relief,6,z);maxCore=Mathf.Max(maxCore,Mathf.Abs(h-4));}Need(maxCore<.00001f,"Dry formation suppresses actual native core");
    // The finite formation is absent at this point. Its flag must not create a broad mask.
    float outsideOld=RoaSectorSurface.Height(old,relief,3,0),outsideNew=RoaSectorSurface.Height(next,relief,3,0);Need(BitConverter.SingleToInt32Bits(outsideOld)==BitConverter.SingleToInt32Bits(outsideNew),"Dry formation creates an outside influence");
    var overlap=Fixture(true,cut);overlap.foundations[0].x=0;overlap.foundations[0].points=new[]{P(-1,-4),P(1,-4),P(1,4),P(-1,4)};overlap.foundations[2].x=0;overlap.foundations[2].points=overlap.foundations[0].points;Need(Mathf.Abs(RoaSectorSurface.Height(overlap,relief,0,0)-4)<.00001f,"Mask weakens mandatory true native core");
    Need(maxParity<.00001f,"Actual indexed native seat/cut differs from nominal source -1 plane");rows.Add(new JObject{{"role",cut?"dry-span-cut":"bearing-seat"},{"oldBackfilledHeight",bad},{"newActualIndexedHeight",good},{"maximumPlaneParityError",maxParity},{"maximumNativeCoreError",maxCore},{"finiteOutsideExact",true},{"coreOverlapNotWaived",true}});Object.DestroyImmediate(oldMesh);Object.DestroyImmediate(newMesh);oldMesh=null;newMesh=null;
   }
   var report=new JObject{{"schema","roa.actualSolvedCrossingFormationFixture.v1"},{"status","PASS"},{"actualIndexedGround",true},{"rows",rows},{"actualIndexedSamples",comparisons},{"sourceProducerForgeryAndOverlapGateSeparatelyRequired",true},{"explicitSyntheticSource",true},{"nativeWorldAccepted",false}};using(var stream=new FileStream(output,FileMode.CreateNew,FileAccess.Write))using(var writer=new StreamWriter(stream))writer.Write(report.ToString());Debug.Log("[SOLVED CROSSING FORMATION] PASS actual indexed seat/cut, finite mask and mandatory native cores");EditorApplication.Exit(0);
  }catch(Exception e){Debug.LogException(e);EditorApplication.Exit(1);}finally{if(oldMesh!=null)Object.DestroyImmediate(oldMesh);if(newMesh!=null)Object.DestroyImmediate(newMesh);if(relief!=null)Object.DestroyImmediate(relief);}}
 }
}
#endif
