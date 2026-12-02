#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using UnityEditor;
using UnityEngine;
using Object=UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    public static class RoaNativeSoilRoadCutFixture
    {
        private static void Need(bool ok,string text){if(!ok)throw new InvalidOperationException(text);}
        private static RoaSectorSurface.Point P(float x,float z,float h=0)=>new RoaSectorSurface.Point{x=x,z=z,h=h};
        private static RoaSectorSurface.Profile Fixture(bool compatible)
        {
            var core=new[]{P(5,-4),P(7,-4),P(7,4),P(5,4)};
            return new RoaSectorSurface.Profile{zoneId="explicit_soil_road_fixture",locationId="explicit_soil_road_fixture",width=320,depth=320,mapMinX=100,mapMinY=100,mapSpan=20,gain=160,terrainSegments=128,
                waterVertices=Array.Empty<RoaSectorSurface.Point>(),waterIndices=Array.Empty<int>(),waterEdges=Array.Empty<RoaSectorSurface.Edge>(),roads=Array.Empty<RoaSectorSurface.Route>(),bridges=Array.Empty<RoaSectorSurface.Route>(),
                corridors=new[]{new RoaSectorSurface.Corridor{id="explicit_road",halfWidth=2,blend=3,points=new[]{P(0,-20,-2),P(0,20,2)}}},
                foundations=new[]{new RoaSectorSurface.Foundation{id="explicit_geological_bench",x=6,z=0,halfX=1,halfZ=4,shape="polygon",points=core,height=4,blend=12,urbanSupport=true,afterHydro=true},new RoaSectorSurface.Foundation{id="explicit_late_bearing",x=6,z=0,halfX=1,halfZ=4,shape="polygon",points=core,height=4,blend=12,afterHydro=true,afterRoads=true,nativePadSupport=true,roadCutCompatibleSoil=compatible,roadCutGuardBand=.1f}}};
        }
        public static void Run()
        {
            RoaGlobalMapRelief relief=null;Mesh oldMesh=null,newMesh=null;
            try
            {
                string output=Environment.GetEnvironmentVariable("ROA_NATIVE_SOIL_ROAD_FIXTURE_OUT");Need(!string.IsNullOrEmpty(output)&&!File.Exists(output),"new external native soil/road fixture output required");
                relief=ScriptableObject.CreateInstance<RoaGlobalMapRelief>();relief.Heights=new float[4];
                var old=Fixture(false);var next=Fixture(true);oldMesh=RoaSolvedDryRoadRetainingNativeStage.BuildActualGround(old,relief);newMesh=RoaSolvedDryRoadRetainingNativeStage.BuildActualGround(next,relief);var oldGround=new RoaMeshSurfaceHeight(oldMesh);var ground=new RoaMeshSurfaceHeight(newMesh);float oldGrade=0,newGrade=0,error=0;float priorOld=0,priorNew=0;
                for(int i=0;i<=160;i++){float z=-20+i*.25f;Need(oldGround.TryHeight(0,z,out float a),"old actual indexed road sample absent");Need(ground.TryHeight(0,z,out float b),"actual indexed road sample absent");error=Mathf.Max(error,Mathf.Abs(b-.1f*z));if(i>0){oldGrade=Mathf.Max(oldGrade,Mathf.Abs(a-priorOld)/.25f);newGrade=Mathf.Max(newGrade,Mathf.Abs(b-priorNew)/.25f);}priorOld=a;priorNew=b;}
                Need(oldGrade>.15f&&newGrade<.1001f&&error<.00001f,"wide geological shoulder still backfills actual road grade");Need(ground.TryHeight(6,0,out float bearing)&&Mathf.Abs(bearing-4)<.04f,"actual indexed native core moved");
                Object.DestroyImmediate(oldMesh);Object.DestroyImmediate(newMesh);oldMesh=null;newMesh=null;old.corridors=Array.Empty<RoaSectorSurface.Corridor>();next.corridors=Array.Empty<RoaSectorSurface.Corridor>();oldMesh=RoaSolvedDryRoadRetainingNativeStage.BuildActualGround(old,relief);newMesh=RoaSolvedDryRoadRetainingNativeStage.BuildActualGround(next,relief);var va=oldMesh.vertices;var vb=newMesh.vertices;Need(va.Length==vb.Length,"no-road topology changed");for(int i=0;i<va.Length;i++)Need(BitConverter.SingleToInt32Bits(va[i].y)==BitConverter.SingleToInt32Bits(vb[i].y),"no-road geological slope changed");int unchanged=va.Length;
                next=Fixture(true);next.corridors[0].earthworkPoints=new[]{P(0,0,0),P(0,20,2)};next.foundations=next.foundations.Concat(new[]{new RoaSectorSurface.Foundation{id="explicit_typed_p_subbase",x=0,z=-12.5f,halfX=2,halfZ=7.5f,shape="polygon",points=new[]{P(-2,-20),P(2,-20),P(2,-5),P(-2,-5)},levelPoints=new[]{P(0,-20,-2),P(0,-5,-.5f)},height=-2,blend=.25f,afterRoads=true,dryApproachPavementSubbase=true}}).ToArray();float pavement=RoaSectorSurface.Height(next,relief,0,-10);Need(Mathf.Abs(pavement+1)<.00001f,"typed pavement source outside clipped road lost its actual subbase");next.foundations.Last().dryApproachPavementSubbase=false;Need(Mathf.Abs(RoaSectorSurface.Height(next,relief,0,-10)+1)>.1f,"P counterexample does not exercise actual clipped road/source formation");
                next=Fixture(true);next.corridors[0].halfWidth=6;float inside=RoaSectorSurface.Height(next,relief,5,0),adjacent=RoaSectorSurface.Height(next,relief,4.99999f,0);Need(Mathf.Abs(inside-4)<.00001f&&Mathf.Abs(adjacent-inside)<.00001f,"typed core guard has a discontinuous boundary");next.foundations[1].roadCutGuardBand=0;bool invalid=false;try{RoaSectorSurface.Height(next,relief,0,0);}catch(InvalidOperationException){invalid=true;}Need(invalid,"unknown zero guard band accepted");
                var report=new JObject{{"schema","roa.actualNativeSoilRoadCutFixture.v1"},{"status","PASS"},{"actualIndexedGround",true},{"oldBackfilledMaximumGrade",oldGrade},{"newMaximumGrade",newGrade},{"maximumTargetRoadError",error},{"actualNativeCoreHeight",bearing},{"noRoadExactFloatVertices",unchanged},{"typedPSourceOutsideClippedEarthworkChecked",true},{"continuousCoreGuardChecked",true},{"invalidGuardRejected",true},{"explicitSyntheticSource",true},{"actualProducerCoreOverlapGateStillRequired",true},{"worldAccepted",false}};using(var stream=new FileStream(output,FileMode.CreateNew,FileAccess.Write))using(var writer=new StreamWriter(stream))writer.Write(report.ToString());Debug.Log("[NATIVE SOIL/ROAD CUT] PASS actual indexed road/core/geological slope/Psource/continuous guard");EditorApplication.Exit(0);
            }
            catch(Exception e){Debug.LogException(e);EditorApplication.Exit(1);}
            finally{if(oldMesh!=null)Object.DestroyImmediate(oldMesh);if(newMesh!=null)Object.DestroyImmediate(newMesh);if(relief!=null)Object.DestroyImmediate(relief);}
        }
    }
}
#endif
