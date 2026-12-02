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
    public static class RoaNativeSoilCoreCompositionFixture
    {
        private static void Need(bool condition,string text){if(!condition)throw new InvalidOperationException(text);}
        private static RoaSectorSurface.Point P(float x,float z)=>new RoaSectorSurface.Point{x=x,z=z};
        private static RoaSectorSurface.Foundation F(string id,float x,float z,float height,bool typed)
        {
            return new RoaSectorSurface.Foundation{id=id,x=x,z=z,halfX=1.5f,halfZ=5,height=height,blend=16,shape="polygon",points=new[]{P(x-1.5f,z-5),P(x+1.5f,z-5),P(x+1.5f,z+5),P(x-1.5f,z+5)},afterHydro=true,afterRoads=true,nativePadSupport=true,roadCutCompatibleSoil=typed,roadCutGuardBand=.1f};
        }
        private static RoaSectorSurface.Profile Profile(bool typed)
        {
            var a=F("left",-7.5f,0,0,typed);var b=F("right",7.5f,0,4,typed);
            return new RoaSectorSurface.Profile{zoneId="explicit_neighbor_native_core_fixture",locationId="explicit_neighbor_native_core_fixture",width=320,depth=320,mapMinX=100,mapMinY=100,mapSpan=20,gain=160,terrainSegments=128,foundations=new[]{a,b},roads=Array.Empty<RoaSectorSurface.Route>(),corridors=Array.Empty<RoaSectorSurface.Corridor>(),bridges=Array.Empty<RoaSectorSurface.Route>(),waterVertices=Array.Empty<RoaSectorSurface.Point>(),waterIndices=Array.Empty<int>(),waterEdges=Array.Empty<RoaSectorSurface.Edge>()};
        }
        public static void Run()
        {
            Mesh oldMesh=null,newMesh=null,reverseMesh=null;RoaGlobalMapRelief relief=null;
            try
            {
                string output=Environment.GetEnvironmentVariable("ROA_NATIVE_SOIL_CORE_FIXTURE_OUT");Need(!string.IsNullOrEmpty(output)&&!File.Exists(output),"Fresh external native core composition output required");
                relief=ScriptableObject.CreateInstance<RoaGlobalMapRelief>();relief.Heights=new float[4];
                var old=Profile(false);var next=Profile(true);oldMesh=RoaSolvedDryRoadRetainingNativeStage.BuildActualGround(old,relief);newMesh=RoaSolvedDryRoadRetainingNativeStage.BuildActualGround(next,relief);var oldGround=new RoaMeshSurfaceHeight(oldMesh);var ground=new RoaMeshSurfaceHeight(newMesh);
                Need(oldGround.TryHeight(-7.5f,0,out float oldLeft)&&oldLeft>.1f,"Counterexample must actually move the old native core");Need(ground.TryHeight(-7.5f,0,out float left)&&Mathf.Abs(left)<.00001f,"Other typed soil shoulder overwrites left actual native core");Need(ground.TryHeight(7.5f,0,out float right)&&Mathf.Abs(right-4)<.00001f,"Right actual native core moved");
                var reverse=Profile(true);Array.Reverse(reverse.foundations);reverseMesh=RoaSolvedDryRoadRetainingNativeStage.BuildActualGround(reverse,relief);var va=newMesh.vertices;var vb=reverseMesh.vertices;Need(va.Length==vb.Length,"Order changes native topology");float permutation=0;for(int i=0;i<va.Length;i++)permutation=Mathf.Max(permutation,Mathf.Abs(va[i].y-vb[i].y));Need(permutation<.00001f,"Typed geological terrain depends on source foundation order");
                var legacy=Profile(true);var seat=F("existing_unflagged_native_pad",0,17.5f,1.75f,false);seat.blend=2;legacy.foundations=legacy.foundations.Concat(new[]{seat}).ToArray();float legacyHeight=RoaSectorSurface.Height(legacy,relief,0,17.5f);Need(Mathf.Abs(legacyHeight-1.75f)<.00001f,"Typed halo moves existing unflagged native core");
                var native=Profile(true);var root=F("existing_actual_native_root",0,17.5f,2.5f,false);root.blend=2;root.nativePadSupport=false;root.nativeRoot=true;root.afterRoads=false;native.foundations=native.foundations.Concat(new[]{root}).ToArray();float nativeHeight=RoaSectorSurface.Height(native,relief,0,17.5f);Need(Mathf.Abs(nativeHeight-2.5f)<.00001f,"Typed halo moves existing canonical native root");
                var incompatible=Profile(true);var conflict=F("incompatible_native_core",-7.5f,0,2,false);conflict.nativeRoot=true;incompatible.foundations=incompatible.foundations.Concat(new[]{conflict}).ToArray();bool rejected=false;try{RoaSectorSurface.Height(incompatible,relief,-7.5f,0);}catch(InvalidOperationException e){rejected=e.Message.Contains("Incompatible typed native soil cores");}Need(rejected,"Incompatible actual native core planes silently averaged");
                var boundary=Profile(true);var existing=F("untyped_existing_core",0,0,0,false);existing.halfX=1;existing.points=new[]{P(-1,-5),P(1,-5),P(1,5),P(-1,5)};existing.blend=2;existing.nativeRoot=true;existing.nativePadSupport=false;existing.afterRoads=false;var foreign=F("foreign_typed_soil",4,0,2,true);foreign.halfX=1;foreign.points=new[]{P(3,-5),P(5,-5),P(5,5),P(3,5)};foreign.blend=4;boundary.foundations=new[]{existing,foreign};float boundaryError=0;foreach(float step in new[]{.0001f,.00001f,.000001f}){float inside=RoaSectorSurface.Height(boundary,relief,1-step,0),edge=RoaSectorSurface.Height(boundary,relief,1,0),outside=RoaSectorSurface.Height(boundary,relief,1+step,0);Need(Mathf.Abs(inside)<.00001f&&Mathf.Abs(edge)<.00001f,"Existing actual core moved");boundaryError=Mathf.Max(boundaryError,Mathf.Abs(outside-edge));}Need(boundaryError<.00001f,"Other typed halo creates actual native core boundary cliff");float outerError=Mathf.Abs(RoaSectorSurface.Height(boundary,relief,9-.0001f,0)-RoaSectorSurface.Height(boundary,relief,9+.0001f,0));Need(outerError<.00001f,"Virtual existing core creates a new outer halo boundary");
                var report=new JObject{{"schema","roa.actualNativeSoilCoreCompositionFixture.v1"},{"status","PASS"},{"actualIndexedGround",true},{"oldWrongCoreHeight",oldLeft},{"newCorrectCoreHeight",left},{"otherCoreHeight",right},{"maximumOrderPermutationVertexError",permutation},{"actualVertices",va.Length},{"maximumKnownCoreBoundaryError",boundaryError},{"maximumTypedActivationBoundaryError",outerError},{"existingUnflaggedNativePadHeight",legacyHeight},{"existingCanonicalNativeRootHeight",nativeHeight},{"incompatibleCoreRejected",rejected},{"explicitSyntheticSource",true},{"actualProducerCompositionStillRequired",true},{"worldAccepted",false}};using(var stream=new FileStream(output,FileMode.CreateNew,FileAccess.Write))using(var writer=new StreamWriter(stream))writer.Write(report.ToString());Debug.Log("[NATIVE SOIL CORE COMPOSITION] PASS actual indexed neighbor cores/order/known native roots/conflict");
            }
            catch(Exception e){Debug.LogException(e);EditorApplication.Exit(1);return;}
            finally{if(oldMesh!=null)Object.DestroyImmediate(oldMesh);if(newMesh!=null)Object.DestroyImmediate(newMesh);if(reverseMesh!=null)Object.DestroyImmediate(reverseMesh);if(relief!=null)Object.DestroyImmediate(relief);}
            // The kernel changed, so exercise its existing road/P/continuity
            // contracts once in the same bound actual Unity invocation.
            RoaNativeSoilRoadCutFixture.Run();
        }
    }
}
#endif
