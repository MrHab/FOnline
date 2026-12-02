#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using UnityEditor;
using UnityEngine;
using Object=UnityEngine.Object;
using static RealmOfAshes.World.RoaSolvedDryRoadRetaining;
namespace RealmOfAshes.EditorTools
{
    public static class RoaImportedAppearanceBearingFixture
    {
        static void Need(bool value,string text){if(!value)throw new InvalidOperationException(text);}
        static string Hash(string path){using(var s=SHA256.Create())return BitConverter.ToString(s.ComputeHash(File.ReadAllBytes(path))).Replace("-","").ToLowerInvariant();}
        static Vector3[] P(Mesh mesh)=>RoaDryRoadNativePhysicalCapture.NativePositionsForSemanticFixture(mesh);
        static void Bind(JObject request){foreach(JObject row in (JArray)request["bindings"]){string file=row.Value<string>("file");Need(Path.IsPathFullyQualified(file)&&Hash(file)==row.Value<string>("sha256"),"changed explicit imported reference input "+file);}}
        public static void Run()
        {
            Mesh ground=null;var cases=new JArray();
            try
            {
                string requestPath=Environment.GetEnvironmentVariable("ROA_NATIVE_IMPORTED_APPEARANCE_REQUEST"),output=Environment.GetEnvironmentVariable("ROA_NATIVE_IMPORTED_APPEARANCE_OUT");Need(!string.IsNullOrEmpty(requestPath)&&!string.IsNullOrEmpty(output)&&!File.Exists(output),"fresh bound request/output required");string requestSHA=Hash(requestPath);var request=JObject.Parse(File.ReadAllText(requestPath));Need(request.Value<string>("schema")=="roa.importedAppearanceBearingFixtureRequest.v1"&&((JArray)request["bindings"])?.Count>0,"unknown imported reference fixture request");Bind(request);
                string repo=Path.GetFullPath(Path.Combine(Application.dataPath,"../.."));Need(!Path.GetFullPath(output).StartsWith(repo+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase),"external fixture output required");var appearance=JObject.Parse(File.ReadAllText(Path.Combine(repo,"data/kromka/city-appearance-layouts/sluiceCity.json")));var recipes=new[]{appearance["additions"] as JArray,appearance["replacements"] as JArray}.Where(a=>a!=null).SelectMany(a=>a.OfType<JObject>()).ToArray();
                ground=new Mesh{name="ExplicitImportedReferenceFlatSoil",vertices=new[]{new Vector3(-100,0,-100),new Vector3(100,0,-100),new Vector3(100,0,100),new Vector3(-100,0,100)},triangles=new[]{0,2,1,0,3,2}};var height=new RoaMeshSurfaceHeight(ground);
                foreach(string id in new[]{"home_0","city_detail_bank_archive_a","city_detail_control_post"})
                {
                    JObject recipe=recipes.Single(r=>r.Value<string>("id")==id);
                    using(var actual=RoaCityAppearanceBaker.CaptureBearingReference("authoredImportedPrefab",recipe))
                    {
                        actual.Root.transform.rotation=Quaternion.Euler(0,37,0);var feet=RoaNativeBearingSemantics.ImportedAppearanceFeet(actual.Root.transform,recipe,P);actual.Root.transform.position-=Vector3.up*feet.Min(v=>v.y);feet=RoaNativeBearingSemantics.ImportedAppearanceFeet(actual.Root.transform,recipe,P);RoaNativeBearingSemantics.Contact(feet,height,id);
                        var filters=actual.Root.GetComponentsInChildren<MeshFilter>().Where(f=>f.sharedMesh!=null&&f.GetComponent<MeshRenderer>()?.enabled==true).ToArray();string prefab=recipe.Value<string>("prefab");MeshFilter main=filters.Single(f=>f.name==prefab),child=filters.First(f=>f!=main);Need(filters.Length>=2,"real carried imported child absent");
                        // Complete imported child geometry still enters the same
                        // protected native body volume used by production capture.
                        var all=filters.SelectMany(f=>P(f.sharedMesh).Select(f.transform.TransformPoint)).ToArray();var volume=RoaDryRoadNativePhysicalCapture.ProtectedGeometryForSemanticFixture(all);var childPoints=P(child.sharedMesh).Select(child.transform.TransformPoint).ToArray();var center=childPoints.Aggregate(Vector3.zero,(sum,v)=>sum+v)/childPoints.Length;var obstacle=GameObject.CreatePrimitive(PrimitiveType.Cube);bool carriedProtected;
                        try{obstacle.transform.position=center;obstacle.transform.localScale=Vector3.one*.1f;var mesh=obstacle.GetComponent<MeshFilter>();carriedProtected=Intersects(volume.vertices,volume.indices,P(mesh.sharedMesh).Select(mesh.transform.TransformPoint).ToArray(),mesh.sharedMesh.triangles);Need(carriedProtected,"carried child removed from full native body protection");}finally{Object.DestroyImmediate(obstacle);}
                        Vector3 old=child.transform.localPosition;child.transform.localPosition+=Vector3.up*.1f;bool movedChild=false;try{RoaNativeBearingSemantics.ImportedAppearanceFeet(actual.Root.transform,recipe,P);}catch(InvalidOperationException){movedChild=true;}finally{child.transform.localPosition=old;}Need(movedChild,"moved carried child accepted");
                        child.gameObject.SetActive(false);bool missingChild=false;try{RoaNativeBearingSemantics.ImportedAppearanceFeet(actual.Root.transform,recipe,P);}catch(InvalidOperationException){missingChild=true;}finally{child.gameObject.SetActive(true);}Need(missingChild,"missing carried child accepted");
                        var extra=GameObject.CreatePrimitive(PrimitiveType.Cube);extra.name="UnknownImportedBodyPart";extra.transform.SetParent(actual.Root.transform,false);bool unknown=false;try{RoaNativeBearingSemantics.ImportedAppearanceFeet(actual.Root.transform,recipe,P);}catch(InvalidOperationException){unknown=true;}finally{Object.DestroyImmediate(extra);}Need(unknown,"unknown extra imported native part accepted");
                        var wrong=(JObject)recipe.DeepClone();wrong["prefab"]=prefab=="SM_Bld_House_03"?"SM_Prop_Shelf_01_Combined":"SM_Bld_House_03";bool wrongSource=false;try{RoaNativeBearingSemantics.ImportedAppearanceFeet(actual.Root.transform,wrong,P);}catch(InvalidOperationException){wrongSource=true;}Need(wrongSource,"different source prefab accepted");
                        var frame=JObject.FromObject(new{sourceTRS=new{position=new{x=0f,y=0f,z=0f},rotation=new{x=0f,y=37*Mathf.Deg2Rad,z=0f},scale=new{x=1f,y=1f,z=1f}}});float expectedY=actual.Root.transform.position.y;RoaNativeBearingSemantics.Frame(actual.Root.transform,frame,expectedY);actual.Root.transform.position+=Vector3.right*.2f;RoaNativeBearingSemantics.Contact(RoaNativeBearingSemantics.ImportedAppearanceFeet(actual.Root.transform,recipe,P),height,"valid-geometry-but-wrong-source-XZ");bool wrongFrame=false;try{RoaNativeBearingSemantics.Frame(actual.Root.transform,frame,expectedY);}catch(InvalidOperationException){wrongFrame=true;}finally{actual.Root.transform.position-=Vector3.right*.2f;}Need(wrongFrame,"source XZ shift accepted because imported geometry still matched");
                        actual.Root.transform.position+=Vector3.up*.1f;bool floating=false;try{RoaNativeBearingSemantics.Contact(RoaNativeBearingSemantics.ImportedAppearanceFeet(actual.Root.transform,recipe,P),height,id);}catch(InvalidOperationException){floating=true;}finally{actual.Root.transform.position-=Vector3.up*.1f;}Need(floating,"floating real structural main accepted");
                        cases.Add(new JObject{{"id",id},{"exactPrefab",prefab},{"actualNativePartCount",filters.Length},{"completeActualReferenceVerticesAndTopologyChecked",true},{"actualStructuralBaseVertices",feet.Length},{"actualNativeRootScale",actual.Root.transform.localScale.ToString()},{"allCarriedGeometryStillInNativeBodySAT",carriedProtected},{"movedChildRejected",movedChild},{"missingChildRejected",missingChild},{"unknownPartRejected",unknown},{"wrongSourcePrefabRejected",wrongSource},{"wrongSourceFrameRejected",wrongFrame},{"floatingStructuralBaseRejected",floating}});
                    }
                }
                var bad=JObject.FromObject(new{prefab="SM_Bld_House_02"});Need(!RoaNativeBearingSemantics.KnownImportedAppearanceRecipe(bad),"unknown prefab gained imported bearing semantics");Bind(request);Need(Hash(requestPath)==requestSHA,"fixture request changed");
                var result=new JObject{{"schema","roa.actualImportedAppearanceBearingFixture.v1"},{"requestSHA256",requestSHA},{"status","PASS"},{"cases",cases},{"unknownPrefabRejected",true},{"physicalContactTolerance",.04f},{"actualCurrentAppearanceNativeProducer",true},{"explicitSyntheticSourceFrameAndSoil",true},{"worldAccepted",false},{"savedSceneAccepted",false},{"productionTableParentSourceMeasurementStillMandatory",true}};Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output)));using(var stream=new FileStream(output,FileMode.CreateNew,FileAccess.Write))using(var writer=new StreamWriter(stream))writer.Write(result.ToString());Debug.Log("[IMPORTED APPEARANCE BEARING] PASS three exact native reference assets/all carried geometry/real main feet/negative source and hierarchy cases");EditorApplication.Exit(0);
            }
            catch(Exception error){Debug.LogException(error);EditorApplication.Exit(1);}
            finally{if(ground!=null)Object.DestroyImmediate(ground);}
        }
    }
}
#endif
