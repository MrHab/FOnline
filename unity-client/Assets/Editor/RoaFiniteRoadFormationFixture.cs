#if UNITY_EDITOR
using System;
using System.IO;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using UnityEditor;
using UnityEngine;
using Object=UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    public static class RoaFiniteRoadFormationFixture
    {
        private static void Need(bool value,string reason){if(!value)throw new InvalidOperationException(reason);}
        private static RoaSectorSurface.Point P(float x,float z,float h=0)=>new RoaSectorSurface.Point{x=x,z=z,h=h};
        private static RoaSectorSurface.Profile Profile(float scale,bool finite)
        {
            return new RoaSectorSurface.Profile{zoneId="explicit_finite_formation_fixture",locationId="explicit_finite_formation_fixture",width=320*scale,depth=320*scale,mapMinX=100,mapMinY=100,mapSpan=20,gain=320*scale,terrainSegments=128,
                waterVertices=Array.Empty<RoaSectorSurface.Point>(),waterIndices=Array.Empty<int>(),waterEdges=Array.Empty<RoaSectorSurface.Edge>(),roads=Array.Empty<RoaSectorSurface.Route>(),bridges=Array.Empty<RoaSectorSurface.Route>(),
                foundations=new[]{new RoaSectorSurface.Foundation{id="explicit_flat_substrate",x=0,z=0,halfX=100*scale,halfZ=100*scale,shape="rectangle",height=0,blend=scale,afterHydro=true}},
                corridors=new[]{new RoaSectorSurface.Corridor{id="explicit_finite_bed",halfWidth=3*scale,blend=4*scale,points=new[]{P(0,-32*scale,2*scale),P(0,32*scale,2*scale)},formationEndBlend=finite?new RoaFiniteRoadFormation.EndBlend{schema=RoaFiniteRoadFormation.Schema,run=16*scale}:null}}};
        }
        private static int JsonRoundTrip(out RoaSectorSurface.Profile old,out RoaSectorSurface.Profile active)
        {
            string folderName="RoaFiniteFormationFixture_"+Guid.NewGuid().ToString("N"),folder="Assets/Resources/"+folderName;
            old=null;active=null;int cases=0;
            var legacy=Profile(1,false);legacy.locationId="finite_legacy_fixture";var next=Profile(1,true);next.locationId="finite_active_fixture";
            string oldJson=RoaFiniteRoadFormation.EncodeProfile(legacy),activeJson=RoaFiniteRoadFormation.EncodeProfile(next);
            Need(((JObject)JObject.Parse(oldJson)["corridors"][0]).Property("formationEndBlend")==null,"Absent field was serialized as an explicit malformed object");
            var decoded=RoaFiniteRoadFormation.DecodeProfile(oldJson);Need(decoded.corridors[0].formationEndBlend==null,"Actual JsonUtility missing-field reference was not normalized");cases++;
            decoded=RoaFiniteRoadFormation.DecodeProfile(activeJson);Need(decoded.corridors[0].formationEndBlend?.schema==RoaFiniteRoadFormation.Schema&&decoded.corridors[0].formationEndBlend.run==16,"Actual active JSON roundtrip lost descriptor");cases++;
            Need(((JObject)JObject.Parse(oldJson)["corridors"][0]).Property("earthworkPoints")==null,"Absent earthwork alias serialized as explicit empty array");
            Need(RoaFiniteRoadFormation.DecodeProfile(oldJson).corridors[0].earthworkPoints==null&&decoded.corridors[0].earthworkPoints==null,"Actual missing alias did not preserve null-coalescing source semantics");
            var explicitAlias=JObject.Parse(activeJson);explicitAlias["corridors"][0]["earthworkPoints"]=explicitAlias["corridors"][0]["points"].DeepClone();
            Need(RoaFiniteRoadFormation.DecodeProfile(explicitAlias.ToString()).corridors[0].earthworkPoints.Length==2,"Valid real earthwork alias changed");cases++;
            var emptyAlias=JObject.Parse(activeJson);emptyAlias["corridors"][0]["earthworkPoints"]=new JArray();bool emptyAliasRejected=false;
            try{RoaFiniteRoadFormation.DecodeProfile(emptyAlias.ToString());}catch(Exception){emptyAliasRejected=true;}Need(emptyAliasRejected,"Explicit empty earthwork alias silently fell back to full points");cases++;
            emptyAliasRejected=false;try{RoaFiniteRoadFormation.DecodeCatalog(new JObject{{"profiles",new JArray{emptyAlias}}}.ToString());}catch(Exception){emptyAliasRejected=true;}Need(emptyAliasRejected,"Catalog explicit empty earthwork alias accepted");cases++;
            var profiles=RoaFiniteRoadFormation.DecodeCatalog(new JObject{{"profiles",new JArray{JObject.Parse(oldJson),JObject.Parse(activeJson)}}}.ToString());
            Need(profiles.Length==2&&profiles[0].corridors[0].formationEndBlend==null&&profiles[1].corridors[0].formationEndBlend.run==16,"Streamed actual catalog missing/active presence changed");cases++;
            var badValues=new JToken[]{JValue.CreateNull(),new JObject(),new JObject{{"schema",RoaFiniteRoadFormation.Schema},{"run",0}},new JObject{{"schema",RoaFiniteRoadFormation.Schema},{"run",-1}},new JObject{{"schema",RoaFiniteRoadFormation.Schema},{"run",65}},new JObject{{"schema","unknown"},{"run",16}},new JObject{{"schema",RoaFiniteRoadFormation.Schema},{"run",16},{"extra",true}},new JObject{{"schema",RoaFiniteRoadFormation.Schema},{"run","16"}},new JObject{{"schema",RoaFiniteRoadFormation.Schema}}};
            foreach(var value in badValues)
            {
                var raw=JObject.Parse(activeJson);raw["corridors"][0]["formationEndBlend"]=value.DeepClone();bool rejected=false;
                try{RoaFiniteRoadFormation.DecodeProfile(raw.ToString());}catch(Exception){rejected=true;}
                Need(rejected,"Explicit malformed descriptor was treated as absence");cases++;
                rejected=false;try{RoaFiniteRoadFormation.DecodeCatalog(new JObject{{"profiles",new JArray{raw}}}.ToString());}catch(Exception){rejected=true;}
                Need(rejected,"Catalog accepted explicit malformed descriptor");cases++;
            }
            try
            {
                Directory.CreateDirectory(folder);
                var oldRaw=JObject.Parse(oldJson);var activeRaw=JObject.Parse(activeJson);var badRaw=JObject.Parse(activeJson);badRaw["locationId"]="finite_bad_fixture";badRaw["corridors"][0]["formationEndBlend"]["run"]=0;
                File.WriteAllText(folder+"/index.json",new JObject{{"profiles",new JArray{oldRaw.DeepClone(),activeRaw.DeepClone(),badRaw.DeepClone()}}}.ToString(),new System.Text.UTF8Encoding(false));
                File.WriteAllText(folder+"/finite_legacy_fixture.json",oldJson,new System.Text.UTF8Encoding(false));
                File.WriteAllText(folder+"/finite_active_fixture.json",activeJson,new System.Text.UTF8Encoding(false));
                File.WriteAllText(folder+"/finite_bad_fixture.json",badRaw.ToString(),new System.Text.UTF8Encoding(false));
                AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
                var runtime=new RoaRuntimeSectorCatalog(folderName);old=runtime.Find("finite_legacy_fixture");active=runtime.Find("finite_active_fixture");
                Need(old!=null&&old.corridors[0].formationEndBlend==null&&active?.corridors[0].formationEndBlend?.run==16,"Actual Resources runtime loader changed absent/active descriptors");cases+=2;
                bool rejected=false;try{runtime.Find("finite_bad_fixture");}catch(Exception){rejected=true;}Need(rejected,"Actual Resources runtime loader accepted explicit run0");cases++;
                runtime.ReleaseProfiles();
            }
            finally{if(AssetDatabase.IsValidFolder(folder))AssetDatabase.DeleteAsset(folder);}
            return cases;
        }

        public static void VerifyCatalogReader()
        {
            int cases=JsonRoundTrip(out _,out _);
            Debug.Log("[FINITE CATALOG READER] PASS: "+cases+" legacy/active/invalid JSON and runtime resource cases");
        }
        public static void Run()
        {
            RoaGlobalMapRelief relief=null;Mesh legacy=null,after=null,again=null,half=null;GameObject colliderRoot=null;
            try
            {
                string output=Environment.GetEnvironmentVariable("ROA_FINITE_FORMATION_FIXTURE_OUT");Need(!string.IsNullOrEmpty(output)&&!File.Exists(output),"New explicit external fixture output required");
                relief=ScriptableObject.CreateInstance<RoaGlobalMapRelief>();relief.Heights=new float[4];int jsonCases=JsonRoundTrip(out RoaSectorSurface.Profile old,out RoaSectorSurface.Profile next);
                legacy=RoaSolvedDryRoadRetainingNativeStage.BuildActualGround(old,relief);after=RoaSolvedDryRoadRetainingNativeStage.BuildActualGround(next,relief);
                var oldSurface=new RoaMeshSurfaceHeight(legacy);var surface=new RoaMeshSurfaceHeight(after);Need(oldSurface.TryHeight(0,35,out float oldCap),"Actual old indexed cap sample missing");Need(surface.TryHeight(0,35,out float newCap),"Actual finite indexed cap sample missing");Need(oldCap>1.9f&&Mathf.Abs(newCap)<1e-6f,"Finite source still creates a rounded soil end cap");
                colliderRoot=new GameObject("ExplicitFiniteFormationCollider");var collider=colliderRoot.AddComponent<MeshCollider>();collider.sharedMesh=after;Physics.SyncTransforms();Need(collider.Raycast(new Ray(new Vector3(0,10,35),Vector3.down),out RaycastHit hit,20)&&Mathf.Abs(hit.point.y-newCap)<1e-5f,"Actual native collider disagrees with finite field");
                next.corridors[0].formationEndBlend=null;again=RoaSolvedDryRoadRetainingNativeStage.BuildActualGround(next,relief);var a=legacy.vertices;var b=again.vertices;Need(a.Length==b.Length,"Inactive topology changed");for(int i=0;i<a.Length;i++)Need(BitConverter.SingleToInt32Bits(a[i].y)==BitConverter.SingleToInt32Bits(b[i].y),"Inactive native vertex changed");
                var city=Profile(.5f,true);half=RoaSolvedDryRoadRetainingNativeStage.BuildActualGround(city,relief);a=after.vertices;b=half.vertices;Need(a.Length==b.Length,"Scaled owner topology mismatch");float scaleError=0;for(int i=0;i<a.Length;i++)scaleError=Mathf.Max(scaleError,Mathf.Abs(a[i].y-2*b[i].y));Need(scaleError<2e-6f,"Foreign native run scaling changed common geometry");
                var c=Profile(1,true).corridors[0];float initial=RoaFiniteRoadFormation.Fade(c,c.points,1,.875f);c.points[1].z=96;float changed=RoaFiniteRoadFormation.Fade(c,c.points,1,.875f);Need(Mathf.Abs(initial-.5f)<1e-6f&&changed==1,"Station cache ignored an actual XY mutation");
                int invalid=0;foreach(float bad in new[]{0f,-1f,float.NaN,float.PositiveInfinity,65f}){var q=Profile(1,true);q.corridors[0].formationEndBlend.run=bad;try{RoaSectorSurface.Height(q,relief,0,0);}catch(InvalidOperationException){invalid++;}}Need(invalid==5,"Invalid native finite blend accepted");
                var unknown=Profile(1,true);unknown.corridors[0].formationEndBlend.schema="unknown";bool rejected=false;try{RoaSectorSurface.Height(unknown,relief,0,0);}catch(InvalidOperationException){rejected=true;}Need(rejected,"Unknown native formation schema accepted");
                var report=new JObject{{"schema","roa.actualNativeFiniteFormationFixture.v1"},{"status","PASS"},{"explicitSyntheticSource",true},{"jsonPresenceRoundTripCases",jsonCases},{"actualRuntimeResourcesRoundTrip",true},{"actualIndexedMesh",true},{"actualColliderRay",true},{"oldRoundedCapHeight",oldCap},{"newRoundedCapHeight",newCap},{"inactiveExactNativeVertices",a.Length},{"foreignOwnerMaximumCommonHeightError",scaleError},{"xyMutationCacheChecked",true},{"invalidBlendsRejected",invalid},{"unknownSchemaRejected",true},{"worldAccepted",false}};
                using(var stream=new FileStream(output,FileMode.CreateNew,FileAccess.Write))using(var writer=new StreamWriter(stream))writer.Write(report.ToString());Debug.Log("[FINITE FORMATION] PASS actual indexed soil/collider/inactive/scaled owner/mutation/invalid");EditorApplication.Exit(0);
            }
            catch(Exception e){Debug.LogException(e);EditorApplication.Exit(1);}
            finally{if(colliderRoot!=null)Object.DestroyImmediate(colliderRoot);foreach(var mesh in new[]{legacy,after,again,half})if(mesh!=null)Object.DestroyImmediate(mesh);if(relief!=null)Object.DestroyImmediate(relief);}
        }
    }
}
#endif
