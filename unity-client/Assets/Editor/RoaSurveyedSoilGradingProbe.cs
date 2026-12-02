#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using RealmOfAshes.World;
using Object=UnityEngine.Object;
namespace RealmOfAshes.EditorTools
{
    // Focused capability fixture. Its synthetic cut/fill is not a world proposal.
    public static class RoaSurveyedSoilGradingProbe
    {
        private static void Require(bool v,string m){if(!v)throw new InvalidOperationException("Survey source fixture: "+m);}
        private static void Seal(RoaSurveyedSoilGrading.Data d){RoaSurveyedSoilGrading.ComputeDigests(d,out d.xzSHA256,out d.boundarySHA256,out d.geometrySHA256);}
        private static RoaSurveyedSoilGrading.Data Zero(RoaSectorSurface.Profile p,Vector3[] actualXY)
        {
            int n=p.terrainSegments,side=n+1;var d=new RoaSurveyedSoilGrading.Data{schema=RoaSurveyedSoilGrading.Schema,id="fixture_survey",ownerZoneId=p.zoneId,segments=n,frame=new RoaSurveyedSoilGrading.Frame{width=p.width,depth=p.depth,gain=p.gain,datum=p.datum,mapMinX=p.mapMinX,mapMinY=p.mapMinY},parentSHA256=new string('1',64),profileSHA256=new string('2',64),fieldSHA256=new string('3',64),constraintsSHA256=new string('4',64),xs=actualXY.Select(v=>v.x).ToArray(),zs=Enumerable.Range(0,side).Select(j=>actualXY[j*side].z).ToArray(),cutFillDepths=new double[side*side],boundaryDepths=new double[4*n]};Seal(d);return d;
        }
        public static JObject Validate()
        {
            string input=Environment.GetEnvironmentVariable("ROA_SURVEY_SOIL_FIXTURE_INPUT");Require(!string.IsNullOrEmpty(input)&&File.Exists(input),"missing Node numeric fixture");var packet=JObject.Parse(File.ReadAllText(input));Require(packet.Value<string>("schema")=="roa.surveyedSoilGradingNumericsFixture.v457","numeric fixture schema");int numeric=0,negative=0,exactVertices=0,nativeMeshes=0;double maxError=0;float maxRayError=0;
            var profiles=((JArray)packet["profiles"]).Select(t=>RoaFiniteRoadFormation.DecodeProfile(t.ToString(Newtonsoft.Json.Formatting.None))).ToArray();
            foreach(var token in (JArray)packet["queries"]){int i=token.Value<int>("profile");var p=profiles[i];float x=token.Value<float>("x"),z=token.Value<float>("z"),previous=token.Value<float>("previous");Require(RoaSurveyedSoilGrading.TryStencil(p,x,z,out var s),"missing source stencil");maxError=Math.Max(maxError,Math.Abs(s.depth-token.Value<double>("expectedDepth")));Require(Math.Abs(s.depth-token.Value<double>("expectedDepth"))<1e-10,"Node/C# b-c sample mismatch");float actual=RoaSurveyedSoilGrading.Apply(p,x,z,previous),expected=token.Value<float>("expectedNativeHeight");Require(BitConverter.SingleToInt32Bits(actual)==BitConverter.SingleToInt32Bits(expected),"native rounding mismatch");numeric++;}
            foreach(var p in profiles){RoaSurveyedSoilGrading.TryStencil(p,0,0,out _);string legacyOwner=p.zoneId;int legacySegments=p.terrainSegments;void CacheReject(Action edit,Action restore){bool held=false;try{edit();RoaSurveyedSoilGrading.TryStencil(p,0,0,out _);}catch{held=true;}finally{restore();}Require(held,"postcompile identity rebind accepted");negative++;}CacheReject(()=>p.zoneId="wrong_owner",()=>p.zoneId=legacyOwner);CacheReject(()=>p.terrainSegments=legacySegments==128?256:128,()=>p.terrainSegments=legacySegments);string originalId=p.soilGrading.id;CacheReject(()=>p.soilGrading.id="wrong_id",()=>p.soilGrading.id=originalId);string encoded=RoaFiniteRoadFormation.EncodeProfile(p);var q=RoaFiniteRoadFormation.DecodeProfile(encoded);Require(q.soilGrading.geometrySHA256==p.soilGrading.geometrySHA256,"source roundtrip digest changed");var raw=JObject.Parse(encoded);void Reject(Action<JObject> edit){var copy=(JObject)raw.DeepClone();edit(copy);bool held=false;try{RoaFiniteRoadFormation.DecodeProfile(copy.ToString(Newtonsoft.Json.Formatting.None));}catch{held=true;}Require(held,"malformed source accepted");negative++;}
                Reject(r=>r["soilGrading"]=JValue.CreateNull());Reject(r=>r["soilGrading"]["unknown"]=true);Reject(r=>r["soilGrading"]["cutFillDepths"][0]=1);Reject(r=>r["soilGrading"]["xs"][2]="0");Reject(r=>r["soilGrading"]["ownerZoneId"]="z_00_00");Reject(r=>r["soilGrading"]["segments"]=129);Reject(r=>r["soilGrading"]["parentSHA256"]=new string('9',64));
            }
            var relief=Resources.Load<RoaGlobalMapRelief>(RoaGlobalMapRelief.ResourceKey);Require(relief!=null,"missing actual relief resource");var original=RoaSectorSurface.Find("scrapTown")??RoaSectorSurface.Find("z_03_08");Require(original!=null,"missing actual regular source profile");
            foreach(int n in new[]{128,256})
            {
                var p=RoaFiniteRoadFormation.DecodeProfile(RoaFiniteRoadFormation.EncodeProfile(original));p.terrainSegments=n;p.hasGroundLattice=false;p.groundLattice=null;p.surfacePatches=null;p.soilGrading=null;Require(p.railInfrastructure==null||p.railInfrastructure.Length==0,"actual fixture city has rail; select another rail-free template");Mesh before=null,zero=null,changed=null;GameObject go=null;
                try{before=RoaSolvedDryRoadRetainingNativeStage.BuildActualGround(p,relief);var old=before.vertices;var source=Zero(p,old);p.soilGrading=source;zero=RoaSolvedDryRoadRetainingNativeStage.BuildActualGround(p,relief);var values=zero.vertices;Require(values.Length==old.Length,"zero source native coverage");for(int i=0;i<old.Length;i++){Require(BitConverter.SingleToInt32Bits(values[i].x)==BitConverter.SingleToInt32Bits(old[i].x)&&BitConverter.SingleToInt32Bits(values[i].y)==BitConverter.SingleToInt32Bits(old[i].y)&&BitConverter.SingleToInt32Bits(values[i].z)==BitConverter.SingleToInt32Bits(old[i].z),"zero source changed actual native vertex");exactVertices++;}
                    int centre=(n/2)*(n+1)+n/2;var next=JsonUtility.FromJson<RoaSurveyedSoilGrading.Data>(JsonUtility.ToJson(source));next.cutFillDepths[centre]=.125;Seal(next);p.soilGrading=next;changed=RoaSolvedDryRoadRetainingNativeStage.BuildActualGround(p,relief);var current=changed.vertices;Require(current[centre].y==(float)(old[centre].y+.125),"real native interior source correction not applied");go=new GameObject("TransientSurveyedSoilFixture",typeof(MeshCollider)){hideFlags=HideFlags.HideAndDontSave};var collider=go.GetComponent<MeshCollider>();collider.sharedMesh=changed;Physics.SyncTransforms();var point=current[centre];Require(collider.Raycast(new Ray(point+Vector3.up*20,Vector3.down),out var hit,40),"actual native collider ray missed");maxRayError=Mathf.Max(maxRayError,Mathf.Abs(hit.point.y-point.y));Require(Mathf.Abs(hit.point.y-point.y)<.00002f,"actual collider/source mismatch");nativeMeshes++;
                    string encoded=RoaFiniteRoadFormation.EncodeProfile(p);var round=RoaFiniteRoadFormation.DecodeProfile(encoded);RoaSurveyedSoilGrading.Validate(round,round.soilGrading);var noSource=JObject.Parse(encoded);noSource.Property("soilGrading").Remove();Require(RoaFiniteRoadFormation.DecodeProfile(noSource.ToString(Newtonsoft.Json.Formatting.None)).soilGrading==null,"absent JSON placeholder not normalized");
                }finally{if(go!=null)Object.DestroyImmediate(go);if(before!=null)Object.DestroyImmediate(before);if(zero!=null)Object.DestroyImmediate(zero);if(changed!=null)Object.DestroyImmediate(changed);}
            }
            return new JObject{{"schema","roa.actualSurveyedSoilGradingCapabilityFixture.v457"},{"status","PASS"},{"numericSamples",numeric},{"maximumNodeNativeDoubleStencilError",maxError},{"negativeCases",negative},{"actualNativeZeroExactVertices",exactVertices},{"actualNonzeroNativeMeshes",nativeMeshes},{"maximumColliderRayError",maxRayError},{"defaultAbsentRoundtripChecked",true},{"syntheticSourceOnly",true},{"worldAccepted",false}};
        }
        public static void Run(){try{var result=Validate();string output=Environment.GetEnvironmentVariable("ROA_SURVEY_SOIL_FIXTURE_OUT");if(string.IsNullOrEmpty(output)||File.Exists(output))throw new InvalidOperationException("Fresh fixture output required");File.WriteAllText(output,result.ToString(Newtonsoft.Json.Formatting.Indented));EditorApplication.Exit(0);}catch(Exception error){Debug.LogException(error);EditorApplication.Exit(1);}}
    }
}
#endif
