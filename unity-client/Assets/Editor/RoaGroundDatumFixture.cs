#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using UnityEditor;
using UnityEngine;
using Object=UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    // Cross-contract regression for the former rendered-soil/gameplay offset.
    // Uses production indexed terrain, imported feet and closed pavement;
    // the flat relief is explicit fixture data, not a world acceptance.
    public static class RoaGroundDatumFixture
    {
        private static void Need(bool ok,string message){if(!ok)throw new InvalidOperationException(message);}
        private static void Field(object owner,string name,object value)=>typeof(RoaSectorSurface).GetField(name,BindingFlags.NonPublic|BindingFlags.Instance|BindingFlags.Static).SetValue(owner,value);
        public static void Run()
        {
            var cases=new JArray();
            try
            {
                string output=Environment.GetEnvironmentVariable("ROA_GROUND_DATUM_FIXTURE_OUT");
                Need(!string.IsNullOrEmpty(output)&&!File.Exists(output),"new external ground datum output required");
                foreach(float gain in new[]{80f,160f})foreach(int segments in new[]{128,256})
                {
                    Mesh mesh=null,oldMesh=null;GameObject owner=null,tower=null;RoaGlobalMapRelief relief=null;
                    try
                    {
                        const float datum=3.25f;
                        relief=ScriptableObject.CreateInstance<RoaGlobalMapRelief>();relief.Heights=Enumerable.Repeat(datum/gain,4).ToArray();
                        var p=new RoaSectorSurface.Profile{zoneId="explicit_ground_datum_fixture",width=gain*2,depth=gain*2,gain=gain,mapMinX=100,mapMinY=100,mapSpan=10,terrainSegments=segments,foundations=Array.Empty<RoaSectorSurface.Foundation>(),waterVertices=Array.Empty<RoaSectorSurface.Point>(),waterIndices=Array.Empty<int>(),waterEdges=Array.Empty<RoaSectorSurface.Edge>(),roads=Array.Empty<RoaSectorSurface.Route>(),bridges=Array.Empty<RoaSectorSurface.Route>(),corridors=Array.Empty<RoaSectorSurface.Corridor>()};
                        mesh=RoaSolvedDryRoadRetainingNativeStage.BuildActualGround(p,relief);var height=new RoaMeshSurfaceHeight(mesh);
                        Need(mesh.vertices.All(v=>Mathf.Abs(v.y-datum)<.000002f),"rendered soil does not share canonical fixture datum");
                        owner=new GameObject("ExplicitActualGroundDatum");owner.AddComponent<MeshFilter>().sharedMesh=mesh;
                        var surface=owner.AddComponent<RoaSectorSurface>();typeof(RoaSectorSurface).GetProperty("Sector").SetValue(surface,p);
                        Field(surface,"_surfaceSegments",segments);Field(surface,"_relief",relief);
                        typeof(RoaSectorSurface).GetMethod("CacheSurface",BindingFlags.NonPublic|BindingFlags.Instance).Invoke(surface,new object[]{false});Field(null,"_active",surface);
                        Need(surface.SurfaceOwnedManagedGeometryBytes==0,"datum fixture did not use the borrowed saved-surface path");
                        oldMesh=new Mesh{indexFormat=mesh.indexFormat,vertices=mesh.vertices.Select(v=>new Vector3(v.x,v.y-.05f*gain/160,v.z)).ToArray(),triangles=mesh.triangles};var oldHeight=new RoaMeshSurfaceHeight(oldMesh);float maxGameplayDelta=0;
                        for(int i=0;i<31;i++)
                        {
                            float x=(i-15)*gain/40,z=(i%7-3)*gain/30;Need(height.TryHeight(x,z,out float actual),"fixture indexed contact absent");Need(oldHeight.TryHeight(x,z,out float old),"legacy fixture indexed contact absent");float gameplay=RoaSectorSurface.GroundHeightAt(x,z);Need(Mathf.Abs(gameplay-actual)<.000002f,"gameplay is offset from actual soil");maxGameplayDelta=Mathf.Max(maxGameplayDelta,Mathf.Abs(gameplay-(old+.05f*gain/160)));
                        }
                        Need(maxGameplayDelta<.00001f,"removing paired offsets changed gameplay beyond Float32 rounding");
                        var prefab=RealmOfAshes.Game.RoaApocalypseModels.Environment("scrapWatchTower");Need(prefab!=null,"actual tower prefab missing");tower=new GameObject("ActualImportedStaticBearing");RealmOfAshes.Game.RoaApocalypseVisuals.CreateGrounded(tower.transform,prefab);
                        Func<Mesh,Vector3[]> positions=RoaDryRoadNativePhysicalCapture.NativePositionsForSemanticFixture;var initial=RoaNativeBearingSemantics.ImportedTowerFeet(tower.transform,positions);float nativeBottom=initial.Min(v=>v.y);
                        var footing=new RoaSectorSurface.Foundation{height=datum,nativeBottom=nativeBottom};tower.transform.position=Vector3.up*RoaSectorSurface.NativeUrbanRootHeight(p,footing);RoaNativeBearingSemantics.Contact(RoaNativeBearingSemantics.ImportedTowerFeet(tower.transform,positions),height,"canonical-static-root");
                        tower.transform.position+=Vector3.up*.1f;bool raisedRejected=false;try{RoaNativeBearingSemantics.Contact(RoaNativeBearingSemantics.ImportedTowerFeet(tower.transform,positions),height,"raised-static-root");}catch(InvalidOperationException){raisedRejected=true;}Need(raisedRejected,"raised native feet accepted");
                        var route=new RoaSectorSurface.Route{id="explicit_closed_pavement",type="road",style="metalService",dryApproachPavement=true,halfWidth=1,pavementSourceSHA256=new string('a',64),pavementGeometryHash=new string('0',64),points=Enumerable.Range(0,9).Select(i=>new RoaSectorSurface.Point{x=0,z=-1+i*.25f,h=datum+.14f*gain/160}).ToArray()};
                        try{RoaDryApproachPavement.BuildData(p,route);throw new InvalidOperationException("stale pavement hash accepted");}catch(InvalidOperationException e){Need(e.Data["actualGeometryHash"] is string,"unexpected pavement producer failure");route.pavementGeometryHash=(string)e.Data["actualGeometryHash"];}
                        var pavement=RoaDryApproachPavement.BuildData(p,route);float maxSlabError=0;foreach(var v in pavement.vertices.Skip(pavement.vertices.Length/2)){Need(height.TryHeight(v.x,v.z,out float soil),"slab outside indexed soil");maxSlabError=Mathf.Max(maxSlabError,Mathf.Abs((v.y-soil)-.02f*gain/160));}Need(maxSlabError<.000002f,"closed pavement underside has the former extra soil offset");
                        cases.Add(new JObject{{"gain",gain},{"segments",segments},{"actualTerrainVertices",mesh.vertexCount},{"maxGameplayHeightDelta",maxGameplayDelta},{"actualImportedStaticFootContact",true},{"raisedFeetRejected",raisedRejected},{"actualClosedPavementUndersideError",maxSlabError}});
                    }
                    finally{if(tower!=null)Object.DestroyImmediate(tower);if(owner!=null)Object.DestroyImmediate(owner);if(mesh!=null)Object.DestroyImmediate(mesh);if(oldMesh!=null)Object.DestroyImmediate(oldMesh);if(relief!=null)Object.DestroyImmediate(relief);}
                }
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output)));using(var stream=new FileStream(output,FileMode.CreateNew,FileAccess.Write))using(var writer=new StreamWriter(stream))writer.Write(new JObject{{"schema","roa.actualGroundDatumFixture.v1"},{"status","PASS"},{"explicitSyntheticRelief",true},{"actualNativeTerrainAndImportedFeet",true},{"worldAccepted",false},{"cases",cases}}.ToString());Debug.Log("[GROUND DATUM] PASS indexed terrain / gameplay / imported feet / closed pavement");EditorApplication.Exit(0);
            }
            catch(Exception error){Debug.LogException(error);EditorApplication.Exit(1);}
        }
    }
}
#endif
