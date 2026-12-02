#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Kromka.Authoring;
using Kromka.EditorTools;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object=UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    public static partial class RoaStvorSceneryClearance
    {
        const string RaisedNortheast="stvor_infra_walk_northeast";
        static JArray ExistingRoadPoints()
        {
            var road=new RoaRuntimeSectorCatalog().Find("sluiceCity").roads.Single(r=>r.id=="tesma_service_road_1");var result=new List<Vector2>();
            for(int i=1;i<road.points.Length;i++)
            {
                var a=new Vector2(road.points[i-1].x,road.points[i-1].z);var c=new Vector2(road.points[i].x,road.points[i].z);var d=c-a;float lo=0,hi=1;bool valid=true;
                foreach(var pq in new[]{new Vector2(-d.x,a.x+76),new Vector2(d.x,76-a.x),new Vector2(-d.y,a.y+76),new Vector2(d.y,76-a.y)})
                {if(Mathf.Abs(pq.x)<1e-10f){if(pq.y<0)valid=false;continue;}if(pq.x<0)lo=Mathf.Max(lo,pq.y/pq.x);else hi=Mathf.Min(hi,pq.y/pq.x);}
                if(!valid||lo>hi)continue;foreach(float t in new[]{lo,hi}){var p=a+d*t;if(result.Count==0||Vector2.Distance(result[result.Count-1],p)>1e-5f)result.Add(p);}
            }
            if(result.Count<2)throw new InvalidOperationException("No current real E/N road centreline");return new JArray(result.Select(p=>new JObject{{"x",p.x},{"z",p.y}}));
        }
        [MenuItem("Realm of Ashes/Stvor/Restore public access (NE retirement and bench)")]
        public static void RestorePublicAccessMenu()
        {
            string folder="D:/FOnline-work-runtime/stvor-infrastructure/access-connectivity";Directory.CreateDirectory(folder);try
            {
                if(EditorApplication.isPlayingOrWillChangePlaymode)throw new InvalidOperationException("Exit Play before the two-root public access repair");for(int i=0;i<UnityEngine.SceneManagement.SceneManager.sceneCount;i++)if(UnityEngine.SceneManagement.SceneManager.GetSceneAt(i).isDirty)throw new InvalidOperationException("Save open scenes first");
                string repository=Path.GetFullPath(Path.Combine(Application.dataPath,"../..")),dataPath=repository+"/data/locations/sluiceCity.json",civicPath=repository+"/data/kromka/stvor-civic-layout.json",blueprintPath=repository+"/data/kromka/stvor-infrastructure-layout.json";
                var city=JObject.Parse(File.ReadAllText(dataPath));var civic=JObject.Parse(File.ReadAllText(civicPath));var blueprint=JObject.Parse(File.ReadAllText(blueprintPath));var owned=new HashSet<string>{RaisedNortheast,"stvor_townhall_bench"};var preserved=ProtectedCity(city,owned);
                var scene=EditorSceneManager.OpenScene(ScenePath);var location=Object.FindFirstObjectByType<RoaUnityLocationScene>();string terrain=MeshDigest(location.GroundRenderer.GetComponent<MeshFilter>().sharedMesh),others=ProtectedNative(location,owned);
                string backup=folder+"/before-"+DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff");Directory.CreateDirectory(backup);File.Copy(ScenePath,backup+"/sluiceCity.unity");File.Copy(dataPath,backup+"/sluiceCity.json");File.Copy(civicPath,backup+"/civic.json");File.Copy(blueprintPath,backup+"/blueprint.json");
                var marker=Marker(location,RaisedNortheast);var row=city["objects"].OfType<JObject>().Single(r=>r.Value<string>("id")==RaisedNortheast);
                row["collision"]="none";row.Remove("collisionParts");row["vision"]=new JObject{{"blocks",false}};row["tags"]=new JArray((row["tags"]?.Values<string>()??Enumerable.Empty<string>()).Concat(new[]{"urban-retired","stvor-infrastructure"}).Distinct());
                row["urbanPlacement"]=new JObject{{"active",false},{"kind","retired-municipal-detail"},{"reason","existing-road-public-access-without-raised-pavement"},{"tags",new JArray("urban-retired")}};
                marker.Configure(RaisedNortheast,marker.ServerArchetypeId,marker.Role,row["tags"].ToObject<string[]>(),false,false,false);marker.gameObject.SetActive(false);
                var route=blueprint["pedestrianRoutes"].OfType<JObject>().Single(r=>r.Value<string>("id")==RaisedNortheast);var points=ExistingRoadPoints();route["surface"]="existing-ground";route["concrete"]=false;route["nativeMarkerRetired"]=true;route["sourceRoad"]="tesma_service_road_1";route["points"]=points.DeepClone();route["width"]=2.4;route["segments"]=new JArray(new JObject{{"id",RaisedNortheast+"_existing_road"},{"mode","existing-ground"},{"width",2.4},{"points",points.DeepClone()}});route.Remove("engineering");route.Remove("roadSeparation");
                var bench=Marker(location,"stvor_townhall_bench");var position=bench.transform.position;position.x=-21.5f;position.z=38.5f;bench.transform.position=position;
                var benchRow=city["objects"].OfType<JObject>().Single(r=>r.Value<string>("id")=="stvor_townhall_bench");benchRow["position"]=V(position);benchRow["surfaceSourcePosition"]=new JObject{{"x",-21.5},{"y",0},{"z",38.5}};foreach(var property in KromkaWorldSceneExporter.ExportedCollision(bench,benchRow).Properties())benchRow[property.Name]=property.Value.DeepClone();
                var spec=civic["props"].OfType<JObject>().Single(r=>r.Value<string>("id")=="stvor_townhall_bench");spec["x"]=-21.5;spec["z"]=38.5;
                Physics.SyncTransforms();location.RebuildIndex();VerifySavedSupport(location,"stvor_townhall_bench");VerifyClearance(location,blueprint,new[]{"stvor_townhall_bench"});
                if(!JToken.DeepEquals(preserved,ProtectedCity(city,owned))||terrain!=MeshDigest(location.GroundRenderer.GetComponent<MeshFilter>().sharedMesh)||others!=ProtectedNative(location,owned))throw new InvalidOperationException("Two-root repair changed unrelated city/native content or terrain");
                File.WriteAllText(dataPath,city.ToString(Formatting.Indented)+"\n");File.WriteAllText(civicPath,civic.ToString(Formatting.Indented)+"\n");File.WriteAllText(blueprintPath,blueprint.ToString(Formatting.Indented)+"\n");AssetDatabase.SaveAssets();EditorSceneManager.MarkSceneDirty(scene);if(!EditorSceneManager.SaveScene(scene))throw new InvalidOperationException("Could not save public access repair");
                EditorSceneManager.OpenScene(ScenePath);location=Object.FindFirstObjectByType<RoaUnityLocationScene>();marker=Marker(location,RaisedNortheast);
                if(marker.gameObject.activeInHierarchy||marker.GetComponentsInChildren<RoaAuthoredWalkFloor>(true).Any(f=>f.isActiveAndEnabled)||terrain!=MeshDigest(location.GroundRenderer.GetComponent<MeshFilter>().sharedMesh)||others!=ProtectedNative(location,owned))throw new InvalidOperationException("Saved access repair has active retired geometry or changed unrelated content");
                var report=new JObject{{"status","SAVED_REAL_MOVEMENT_REQUIRED"},{"retiredStableObjectId",RaisedNortheast},{"retiredNativeGeometryActive",false},{"existingRoadRoute",route.DeepClone()},{"benchPosition",V(Marker(location,"stvor_townhall_bench").transform.position)},{"benchSavedSupport",VerifySavedSupport(location,"stvor_townhall_bench")},{"terrainUnchanged",true},{"allOtherNativeAndCityRowsUnchanged",true},{"sceneSHA256",Sha(ScenePath)},{"locationSHA256",Sha(dataPath)}};
                File.WriteAllText(folder+"/access-repair.json",report.ToString());RoaStvorInfrastructureEvidence.Write(ScenePath,dataPath,blueprintPath,location);SurveyMenu();Debug.Log("[STVOR ACCESS REPAIR] Only raised NE root retired and bench shifted west; real access recheck required");
            }
            catch(Exception error){File.WriteAllText(folder+"/access-repair-error.json",new JObject{{"status","FAIL"},{"error",error.ToString()}}.ToString());Debug.LogException(error);}
        }
    }
}
#endif
