#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using Kromka.Authoring;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using static RealmOfAshes.World.RoaSolvedDryRoadRetaining;
using Object=UnityEngine.Object;
namespace RealmOfAshes.EditorTools
{
    public static partial class RoaDryRoadNativePhysicalCapture
    {
        private static string FacilityPartKey(Transform child,Transform root)
        {var names=new List<string>();for(var t=child;t!=root;t=t.parent){Require(t!=null,"facility native part outside root");names.Add(t.name);}names.Reverse();return string.Join("/",names);}
        private static MeshFilter[] FacilityParts(Transform root)=>root.GetComponentsInChildren<MeshFilter>(true).Where(f=>f.sharedMesh!=null&&f.GetComponent<MeshRenderer>()?.enabled==true&&f.gameObject.activeInHierarchy).ToArray();
        private static void FacilityPartGeometry(Transform actual,Transform reference)
        {
            Require(!actual.GetComponentsInChildren<SkinnedMeshRenderer>(true).Any(r=>r.enabled&&r.gameObject.activeInHierarchy),"unknown skinned facility source geometry");
            var a=FacilityParts(actual).ToDictionary(f=>FacilityPartKey(f.transform,actual),StringComparer.Ordinal);var b=FacilityParts(reference).ToDictionary(f=>FacilityPartKey(f.transform,reference),StringComparer.Ordinal);
            Require(a.Count>0&&a.Keys.OrderBy(k=>k,StringComparer.Ordinal).SequenceEqual(b.Keys.OrderBy(k=>k,StringComparer.Ordinal)),"facility reference complete native inventory differs");
            foreach(string key in a.Keys)
            {
                Require(a[key].sharedMesh==b[key].sharedMesh,"facility exact resolved native sharedmesh differs "+key);
                Matrix4x4 am=RealmOfAshes.Game.RoaApocalypseVisuals.ImportedPartMatrix(a[key].transform,actual),bm=RealmOfAshes.Game.RoaApocalypseVisuals.ImportedPartMatrix(b[key].transform,reference);
                for(int i=0;i<16;i++)Require(Mathf.Abs(am[i]-bm[i])<=.00002f,"facility native relative child matrix differs "+key);
                var av=Positions(a[key].sharedMesh).Select(v=>am.MultiplyPoint3x4(v)).ToArray();var bv=Positions(b[key].sharedMesh).Select(v=>bm.MultiplyPoint3x4(v)).ToArray();Require(av.Length==bv.Length&&av.Zip(bv,(x,y)=>(x-y).sqrMagnitude<=1e-8f).All(v=>v),"facility native reference vertices differ "+key);
            }
        }
        private static void FacilityCableGeometry(Mesh actual,JObject layout)
        {
            var vertices=new List<Vector3>();var triangles=new List<int>();var cables=layout["cables"] as JArray;Require(cables!=null&&cables.Count>0,"known facility cable layout absent");
            float Number(JToken t,float fallback=0)=>t==null?fallback:t.Value<float>();
            foreach(JObject cable in cables.OfType<JObject>())
            {
                var points=((JArray)cable["points"]).OfType<JObject>().Select(v=>new Vector3(Number(v["x"]),Number(v["y"],.06f),Number(v["z"]))).ToArray();float radius=Number(cable["radius"],.06f);
                Require(radius>0&&Finite(radius)&&points.Length>1,"invalid known facility cable source");
                for(int i=1;i<points.Length;i++)
                {
                    Vector3 a=points[i-1],b=points[i],direction=(b-a).normalized;if(Vector3.Distance(a,b)<.001f)continue;
                    Vector3 side=Vector3.Cross(direction,Mathf.Abs(direction.y)>.9f?Vector3.right:Vector3.up).normalized,up=Vector3.Cross(side,direction).normalized;int start=vertices.Count;
                    for(int end=0;end<2;end++)for(int j=0;j<8;j++){float angle=j*Mathf.PI/4;vertices.Add((end==0?a:b)+radius*(side*Mathf.Cos(angle)+up*Mathf.Sin(angle)));}
                    for(int j=0;j<8;j++){int next=(j+1)%8;triangles.AddRange(new[]{start+j,start+next,start+8+j,start+next,start+8+next,start+8+j});}
                }
            }
            var native=Positions(actual);Require(native.Length==vertices.Count&&native.Zip(vertices,(x,y)=>(x-y).sqrMagnitude<=1e-12f).All(v=>v),"known facility cable producer vertices differ");Require(actual.isReadable&&actual.subMeshCount==1&&actual.GetTopology(0)==MeshTopology.Triangles&&actual.GetIndices(0).SequenceEqual(triangles),"known facility cable producer topology differs");
        }
        private static JObject HydraulicSourceIdentity(RoaSectorSurface.Profile p,KromkaPlacedObjectAuthoring marker,JObject row,JObject request,JObject owner)
        {
            string id=row.Value<string>("id"),model=row.Value<string>("model");Require(marker.StableObjectId==id,"actual native/source ID differs");
            if(!string.IsNullOrEmpty(model)){Require(marker.ServerArchetypeId==model,"actual native model/source identity mismatch "+id);return new JObject{["id"]=id,["sourceKind"]="generic-model",["model"]=model};}
            Require(string.IsNullOrEmpty(marker.ServerArchetypeId),"known facility source unexpectedly has generic model");var context=owner["facilitySourceIdentity"] as JObject;Require(context!=null,"unknown blank-model source kind "+id);string layoutFile=Bound(request,context["layout"] as JObject);var layout=JObject.Parse(File.ReadAllText(layoutFile));Require(layout.Value<string>("schema")=="roa.facilityExterior.v1"&&layout.Value<string>("zone")==p.zoneId,"facility source layout frame differs");
            foreach(var pair in new[]{("exteriorProducer","RoaFacilityExteriorBaker.cs"),("nativeProducer","RoaCityAppearanceBaker.cs"),("cableProducer","KromkaSiteBuilder.cs")}){string file=Bound(request,context[pair.Item1] as JObject);Require(Path.GetFullPath(file)==Path.GetFullPath(Path.Combine(Application.dataPath,"Editor/"+pair.Item2)),"known facility producer binding differs");}
            Require(marker.Role==row.Value<string>("role")&&(row["tags"] as JArray)?.Values<string>().Contains("facility-kit")==true,"facility source role/tags differ");string facility=layout.Value<string>("id");var additions=((JArray)layout["additions"]).OfType<JObject>().Where(r=>r.Value<string>("id")==id).ToArray();var report=new JObject{["id"]=id,["layout"] =context["layout"].DeepClone(),["fullGeometryStillProtected"]=true,["bearingContactExempted"]=false};
            if(additions.Length==1)
            {
                string prefab=additions[0].Value<string>("prefab");Require(!string.IsNullOrEmpty(prefab)&&row.Value<string>("nativePrefab")==prefab&&id.StartsWith("facility_"+facility+"_",StringComparison.Ordinal),"known facility native prefab/source differs");
                var reference=new GameObject("HydraulicFacilityNativeReference");try{reference.transform.SetPositionAndRotation(marker.transform.position,marker.transform.rotation);reference.transform.localScale=marker.transform.lossyScale;RoaCityAppearanceBaker.Native(reference,prefab);Transform av=FacilityParts(marker.transform).First().transform,bv=FacilityParts(reference.transform).First().transform;while(av.parent!=marker.transform)av=av.parent;while(bv.parent!=reference.transform)bv=bv.parent;string actualAsset=PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(av.gameObject),expectedAsset=PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(bv.gameObject);Require(!string.IsNullOrEmpty(expectedAsset)&&actualAsset==expectedAsset,"facility actual resolved prefab identity differs");FacilityPartGeometry(marker.transform,reference.transform);report["sourceKind"]="exact-facility-native-prefab";report["nativePrefab"]=prefab;report["actualResolvedPrefab"]=AssetProof(actualAsset);report["parts"]=FacilityParts(marker.transform).Length;}finally{Object.DestroyImmediate(reference);}
            }
            else
            {
                Require(additions.Length==0&&id==facility+"_exterior_cable_channel"&&row["nativePrefab"]==null&&marker.Role=="dressing","unknown blank-model facility source "+id);var parts=FacilityParts(marker.transform);string asset="Assets/Art/Kromka/SiteInfrastructure/"+facility+"_exterior.asset";Require(parts.Length==1&&parts[0].transform==marker.transform&&parts[0].sharedMesh==AssetDatabase.LoadAssetAtPath<Mesh>(asset),"known facility cable actual asset/inventory differs");FacilityCableGeometry(parts[0].sharedMesh,layout);report["sourceKind"]="exact-facility-cable-producer";report["nativeAsset"]=AssetProof(asset);report["vertices"]=parts[0].sharedMesh.vertexCount;
            }
            return report;
        }
        // Selected full-body export reuses the actual existing facility identity producer.
        // It grants no terrain, contact, motion, or saved-world acceptance.
        public static JObject BoundFacilitySourceIdentityForGeometry(string zone,KromkaPlacedObjectAuthoring marker,JObject row,JObject request,JObject owner)
        {
            var context=owner["facilitySourceIdentity"] as JObject;
            Require(context!=null&&context.Value<string>("schema")=="roa.selectedFacilityNativeIdentity.v1","explicit selected facility identity required");
            var ids=(context["objectIds"] as JArray)?.Values<string>().ToArray();
            Require(zone==owner.Value<string>("zoneId")&&ids!=null&&ids.Length>0&&ids.Distinct(StringComparer.Ordinal).Count()==ids.Length&&ids.Contains(row.Value<string>("id"),StringComparer.Ordinal),"selected facility identity scope differs");
            Require(string.IsNullOrEmpty(row.Value<string>("model"))&&row.Value<bool?>("nativeSupport")!=true&&row.Value<string>("role")!="roof","facility full-body source must use its exact saved ordinary producer");
            return HydraulicSourceIdentity(new RoaSectorSurface.Profile{zoneId=zone},marker,row,request,owner);
        }
        private static void ValidateHydraulicFacilityIdentityFixture(JObject request,string output)
        {
            CheckBindings(request);RequireHydraulicCodeBindings(request);var owner=((JArray)request["owners"]).OfType<JObject>().Single(o=>o.Value<string>("zoneId")=="z_10_02");string file=Bound(request,owner["definition"] as JObject);var definition=JObject.Parse(File.ReadAllText(file));var p=RoaSectorSurface.AllProfiles.Single(q=>q.zoneId=="z_10_02");EditorSceneManager.OpenScene(Kromka.KromkaLocationSceneCatalog.ScenePath(p.locationId));var location=Object.FindFirstObjectByType<RoaUnityLocationScene>();RoaCanonicalSourceTransforms.Apply(location,definition);var marker=location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true).Single(m=>m.StableObjectId=="facility_clanFortZero_drainage_pump");var row=((JArray)definition["objects"]).OfType<JObject>().Single(r=>r.Value<string>("id")==marker.StableObjectId);var positive=HydraulicSourceIdentity(p,marker,row,request,owner);var negatives=new JArray();
            void Reject(string name,Action mutation,Action restore){bool rejected=false;try{mutation();HydraulicSourceIdentity(p,marker,row,request,owner);}catch(InvalidOperationException){rejected=true;}finally{restore();}Require(rejected,"facility identity negative accepted "+name);negatives.Add(name);}
            Transform visual=FacilityParts(marker.transform)[0].transform;while(visual.parent!=marker.transform)visual=visual.parent;Vector3 pos=visual.localPosition,scale=visual.localScale;Reject("actual-visual-translated",()=>visual.localPosition+=Vector3.right*.1f,()=>visual.localPosition=pos);Reject("actual-visual-resized",()=>visual.localScale*=1.01f,()=>visual.localScale=scale);string prefab=row.Value<string>("nativePrefab");Reject("canonical-prefab-changed",()=>row["nativePrefab"]="Assets/Art/Kromka/SiteInfrastructure/Kromka_ServiceGateFrame.prefab",()=>row["nativePrefab"]=prefab);Reject("unknown-blank-source-kind",()=>row.Remove("nativePrefab"),()=>row["nativePrefab"]=prefab);
            var cable=location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true).Single(m=>m.StableObjectId=="clanFortZero_exterior_cable_channel");var cableRow=((JArray)definition["objects"]).OfType<JObject>().Single(r=>r.Value<string>("id")==cable.StableObjectId);var cablePositive=HydraulicSourceIdentity(p,cable,cableRow,request,owner);var context=(JObject)owner["facilitySourceIdentity"];var layout=JObject.Parse(File.ReadAllText(Bound(request,context["layout"] as JObject)));var mesh=Object.Instantiate(FacilityParts(cable.transform).Single().sharedMesh);bool cableRejected=false;try{var values=mesh.vertices;values[0]+=Vector3.up*.01f;mesh.vertices=values;try{FacilityCableGeometry(mesh,layout);}catch(InvalidOperationException){cableRejected=true;}}finally{Object.DestroyImmediate(mesh);}Require(cableRejected,"changed actual cable vertex accepted");negatives.Add("actual-cable-vertex-changed");CheckBindings(request);WriteNew(output,new JObject{["schema"]="roa.actualHydraulicFacilitySourceIdentityFixture.v443",["status"]="PASS",["requestSHA256"]=FileHash(Environment.GetEnvironmentVariable("ROA_HYDRAULIC_PHYSICAL_REQUEST")),["actualSavedPump"]=positive,["actualSavedCable"]=cablePositive,["negativeCases"]=negatives,["geometryOrContactGateChanged"]=false,["sourceAccepted"]=false,["worldAccepted"]=false});
        }
        public static void RunHydraulicFacilityFixtureThenPhysical()
        {
            string output=Environment.GetEnvironmentVariable("ROA_HYDRAULIC_PHYSICAL_OUT");try{string file=Environment.GetEnvironmentVariable("ROA_HYDRAULIC_PHYSICAL_REQUEST");var request=JObject.Parse(File.ReadAllText(file));ValidateHydraulicFacilityIdentityFixture(request,request.Value<string>("sourceIdentityFixtureOutput"));ExecuteMaintainedHydraulic(output);EditorApplication.Exit(0);}catch(Exception error){Debug.LogException(error);if(!string.IsNullOrEmpty(output)&&!File.Exists(output))WriteNew(output,new JObject{["schema"]="roa.maintainedHydraulicPhysicalCaptureResult.v1",["status"]="HOLD",["message"]=error.ToString(),["worldAccepted"]=false});EditorApplication.Exit(1);}
        }
    }
}
#endif
