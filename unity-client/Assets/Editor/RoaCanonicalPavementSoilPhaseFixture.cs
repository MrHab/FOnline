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
    public static class RoaCanonicalPavementSoilPhaseFixture
    {
        private static void Need(bool condition,string message){if(!condition)throw new InvalidOperationException(message);}
        private static RoaSectorSurface.Foundation Core(bool typed)
        {
            return new RoaSectorSurface.Foundation{id="actual_protected_core",x=0,z=0,halfX=2,halfZ=2,height=4,blend=1,afterRoads=true,nativePadSupport=true,roadCutCompatibleSoil=typed,roadCutGuardBand=.1f,shape="polygon",points=new[]{P(-2,-2),P(2,-2),P(2,2),P(-2,2)}};
        }
        private static RoaSectorSurface.Point P(float x,float z)=>new RoaSectorSurface.Point{x=x,z=z};
        public static JObject Validate()
        {
            string input=Environment.GetEnvironmentVariable("ROA_CANONICAL_P_SOIL_FIXTURE_INPUT");Need(!string.IsNullOrEmpty(input),"Explicit bound pavement fixture input required");
            string json=File.ReadAllText(input);var p=RoaFiniteRoadFormation.DecodeProfile(json);Need(p.zoneId=="explicit_canonical_p_soil_fixture"&&p.bridges.Length==1&&p.foundations.Length==2,"Fixture source identity changed");
            RoaGlobalMapRelief relief=null;Mesh mesh=null,oldMesh=null,reverseMesh=null;
            try
            {
                relief=ScriptableObject.CreateInstance<RoaGlobalMapRelief>();relief.Heights=new float[4];
                mesh=RoaSolvedDryRoadRetainingNativeStage.BuildActualGround(p,relief);var ground=new RoaMeshSurfaceHeight(mesh);var closed=RoaDryApproachPavement.BuildData(p,p.bridges[0]);
                Need(closed.vertices.Length>0&&closed.indices.Length>0,"Actual closed native pavement missing");
                int topCount=closed.vertices.Length/2;float gap=0,maximumGap=0;int undersideSamples=0;
                for(int i=topCount;i<closed.vertices.Length;i++)
                {
                    var v=closed.vertices[i];Need(ground.TryHeight(v.x,v.z,out float soil),"Actual indexed native pavement support domain absent");gap=v.y-soil;maximumGap=Mathf.Max(maximumGap,Mathf.Abs(gap));Need(gap>=-.00001f&&gap<=.025001f,"Canonical cut overwrites actual pavement underside support");undersideSamples++;
                }
                var old=RoaFiniteRoadFormation.DecodeProfile(json);old.foundations.First(f=>f.dryApproachPavementSubbase).dryApproachPavementSubbase=false;oldMesh=RoaSolvedDryRoadRetainingNativeStage.BuildActualGround(old,relief);var oldGround=new RoaMeshSurfaceHeight(oldMesh);Need(oldGround.TryHeight(0,0,out float oldH)&&oldH<-.269f,"Negative fixture does not reproduce canonical ordinary-cut overwrite");
                var reverse=RoaFiniteRoadFormation.DecodeProfile(json);Array.Reverse(reverse.foundations);reverseMesh=RoaSolvedDryRoadRetainingNativeStage.BuildActualGround(reverse,relief);var a=mesh.vertices;var b=reverseMesh.vertices;Need(a.Length==b.Length,"Phase permutation changes native topology");for(int i=0;i<a.Length;i++)Need(BitConverter.SingleToInt32Bits(a[i].y)==BitConverter.SingleToInt32Bits(b[i].y),"Typed P priority depends on canonical source key ordering");
                float[] coreHeights=new float[2];for(int i=0;i<2;i++){var protect=RoaFiniteRoadFormation.DecodeProfile(json);protect.foundations=protect.foundations.Concat(new[]{Core(i==1)}).ToArray();coreHeights[i]=RoaSectorSurface.Height(protect,relief,0,0);Need(Mathf.Abs(coreHeights[i]-4)<.00001f,"Pavement subbase overwrites actual native core");Need(coreHeights[i]>p.bridges[0].height+.04f,"Required overlap negative no longer protrudes through slab; source producer must reject");}
                var noP=RoaFiniteRoadFormation.DecodeProfile(json);noP.foundations=noP.foundations.Where(f=>!f.dryApproachPavementSubbase).ToArray();Need(Mathf.Abs(RoaSectorSurface.Height(noP,relief,0,0)+.27f)<.00001f,"No-P ordinary excavation changed");Need(Mathf.Abs(RoaSectorSurface.Height(p,relief,0,0,true)-.14f)<.00001f,"Traffic deck walking datum changed");
                return new JObject{{"schema","roa.actualCanonicalPSoilNativeFixture.v1"},{"status","PASS"},{"explicitSyntheticSource",true},{"actualNativeIndexedVertices",a.Length},{"actualClosedPVertices",closed.vertices.Length},{"actualUndersideSamples",undersideSamples},{"maximumActualUndersideGap",maximumGap},{"oldCanonicalCutGround",oldH},{"permutationVerticesExact",a.Length},{"knownNativeCoreHeights",new JArray(coreHeights)},{"nativeCoreOverlapRequiresSourceReject",true},{"worldAccepted",false}};
            }
            finally{if(mesh!=null)Object.DestroyImmediate(mesh);if(oldMesh!=null)Object.DestroyImmediate(oldMesh);if(reverseMesh!=null)Object.DestroyImmediate(reverseMesh);if(relief!=null)Object.DestroyImmediate(relief);}
        }
        public static void Run()
        {
            try{string output=Environment.GetEnvironmentVariable("ROA_CANONICAL_P_SOIL_FIXTURE_OUT");Need(!string.IsNullOrEmpty(output)&&!File.Exists(output),"Fresh fixture output required");var result=Validate();using(var stream=new FileStream(output,FileMode.CreateNew,FileAccess.Write))using(var writer=new StreamWriter(stream))writer.Write(result.ToString());Debug.Log("[CANONICAL P SOIL] PASS actual indexed closed-P/cut/core/order");EditorApplication.Exit(0);}
            catch(Exception e){Debug.LogException(e);EditorApplication.Exit(1);}
        }
    }
}
#endif
