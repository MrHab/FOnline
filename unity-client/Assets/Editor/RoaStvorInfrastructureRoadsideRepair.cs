#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Kromka.Authoring;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object=UnityEngine.Object;
namespace RealmOfAshes.EditorTools
{
    public static partial class RoaStvorInfrastructureBaker
    {
        static void RetireExistingGroundRoute(JObject route)
        {
            string id=route.Value<string>("id");
            if(!rows.ContainsKey(id))rows[id]=(JObject)((city["objects"] as JArray)?.OfType<JObject>().SingleOrDefault(r=>r.Value<string>("id")==id)?.DeepClone()??new JObject{{"id",id},{"name",id},{"model","cargoStack"},{"position",V(Vector3.zero)},{"rotation",V(Vector3.zero)},{"scale",V(Vector3.one)}});
            Retire(id);rows[id]["urbanPlacement"]["reason"]="existing-road-public-access-without-raised-pavement";
        }
        static bool BuildRoadSeparatedRoute(GameObject holder,JObject route)
        {
            string surface=route.Value<string>("surface");if(surface!="road-separated-ground-pavement"&&surface!="engineered-roadside-stairwalk")return false;
            if(materials.metal==null)materials.metal=Find("stvor_infra_powerhouse").GetComponentsInChildren<MeshRenderer>(true).Select(r=>r.sharedMaterial).First(m=>m.name.Contains("Uprava blue steel"));
            var producer=new RoaStvorRoadsidePavement(location.GroundRenderer,Height,.25f,(JArray)layout["protected"]["plots"],(JArray)layout["gates"],(JObject)layout["protected"]["truckTurningCandidate"]);
            if(surface=="engineered-roadside-stairwalk")
            {
                producer.Stairwalk(holder,route,materials,Save);string id=route.Value<string>("id");var row=Existing(id,"cargoStack");var tags=(row["tags"]?.Values<string>()??Enumerable.Empty<string>()).Concat(new[]{"stvor-engineered-roadside-walkway"}).Distinct();row["tags"]=new JArray(tags);rows[id]=row;
            }
            else producer.GroundRoute(holder,route,materials,Save);
            return true;
        }
        [MenuItem("Realm of Ashes/Stvor/Repair roadside pavements")]
        public static void RepairRoadsidePavementsMenu()
        {
            string folder=Work+"/sidewalk-road-separation";Directory.CreateDirectory(folder);
            try
            {
                if(EditorApplication.isPlayingOrWillChangePlaymode)throw new InvalidOperationException("Exit Play before the road-only repair");
                string repository=Path.GetFullPath(Path.Combine(Application.dataPath,"../..")),dataPath=repository+"/data/locations/sluiceCity.json",blueprintPath=repository+"/data/kromka/stvor-infrastructure-layout.json";
                city=JObject.Parse(File.ReadAllText(dataPath));layout=JObject.Parse(File.ReadAllText(blueprintPath));rows=((JArray)city["objects"]).OfType<JObject>().ToDictionary(r=>r.Value<string>("id"));
                var targetIds=new HashSet<string>(new[]{"stvor_infra_walk_northeast","stvor_infra_walk_south","stvor_infra_walk_west","stvor_infra_walk_warehouse","stvor_infra_walk_factory_cross"});
                targetIds.ExceptWith(layout["pedestrianRoutes"].OfType<JObject>().Where(r=>r.Value<string>("surface")=="existing-ground").Select(r=>r.Value<string>("id")));
                string preserved=ProtectedRows(targetIds.Contains);
                File.Copy(ScenePath,folder+"/before.unity",true);File.Copy(dataPath,folder+"/before.json",true);File.Copy(Work+"/native-built.json",folder+"/before-native-built.json",true);
                var scene=EditorSceneManager.OpenScene(ScenePath);location=Object.FindFirstObjectByType<RoaUnityLocationScene>();infrastructure=location.transform.Find("StvorInfrastructure")??throw new InvalidOperationException("Saved infrastructure root absent");
                var renderer=location.GroundRenderer;var ground=renderer.GetComponent<MeshFilter>();string terrainBefore=MeshHash(ground.sharedMesh);groundFrame=ground.transform;groundHeight=new RoaMeshSurfaceHeight(ground.sharedMesh);
                string bundlePath=Art+"/InfrastructureGeometry.asset";bundle=AssetDatabase.LoadAssetAtPath<Mesh>(bundlePath)??throw new InvalidOperationException("Saved infrastructure bundle missing");part=AssetDatabase.LoadAllAssetsAtPath(bundlePath).Length;
                var currentMaterials=Find("stvor_infra_walk_west").GetComponentsInChildren<MeshRenderer>(true).Select(r=>r.sharedMaterial).ToArray();
                var houseMaterials=Find("stvor_infra_powerhouse").GetComponentsInChildren<MeshRenderer>(true).Select(r=>r.sharedMaterial).ToArray();
                materials=new RoaStvorInfrastructureGeometry.Materials{concrete=currentMaterials.First(m=>m.name.Contains("Stvor dry block concrete")),darkConcrete=currentMaterials.First(m=>m.name.Contains("Dark concrete joints")),metal=houseMaterials.First(m=>m.name.Contains("Uprava blue steel"))};
                var producer=new RoaStvorRoadsidePavement(renderer,Height,.25f,(JArray)layout["protected"]["plots"],(JArray)layout["gates"],(JObject)layout["protected"]["truckTurningCandidate"]);var oldMeshes=new HashSet<Mesh>();
                foreach(string id in targetIds)
                {
                    var marker=Find(id)??throw new InvalidOperationException("Missing saved route "+id);
                    foreach(var filter in marker.GetComponentsInChildren<MeshFilter>(true))if(filter.sharedMesh!=null&&AssetDatabase.GetAssetPath(filter.sharedMesh)==bundlePath)oldMeshes.Add(filter.sharedMesh);
                    Object.DestroyImmediate(marker.gameObject);
                }
                foreach(var mesh in oldMeshes)Object.DestroyImmediate(mesh,true);
                JObject engineering=null;
                foreach(var route in layout["pedestrianRoutes"].OfType<JObject>().Where(r=>targetIds.Contains(r.Value<string>("id"))))
                {
                    string id=route.Value<string>("id");var holder=Holder(id,Vector3.zero,0);
                    if(route.Value<string>("surface")=="engineered-roadside-stairwalk")engineering=producer.Stairwalk(holder,route,materials,Save);
                    else producer.GroundRoute(holder,route,materials,Save);
                    var row=Existing(id,"cargoStack");
                    var tags=(row["tags"]?.Values<string>()??Enumerable.Empty<string>()).Where(t=>t!="stvor-engineered-roadside-walkway").ToList();
                    if(route.Value<string>("surface")=="engineered-roadside-stairwalk")tags.Add("stvor-engineered-roadside-walkway");row["tags"]=new JArray(tags);
                    Finish(holder,row,"sidewalk");
                }
                if(preserved!=ProtectedRows(targetIds.Contains))throw new InvalidOperationException("Road repair changed unrelated rows, guards, services or plots");
                if(terrainBefore!=MeshHash(ground.sharedMesh))throw new InvalidOperationException("Road repair changed the saved terrain");
                city["objects"]=new JArray(rows.Values.OrderBy(r=>r.Value<string>("id"),StringComparer.Ordinal));location.RebuildIndex();File.WriteAllText(dataPath,city.ToString(Formatting.Indented)+"\n");AssetDatabase.SaveAssets();EditorSceneManager.MarkSceneDirty(scene);if(!EditorSceneManager.SaveScene(scene))throw new InvalidOperationException("Could not save separated pavements");
                EditorSceneManager.OpenScene(ScenePath);location=Object.FindFirstObjectByType<RoaUnityLocationScene>();ground=location.GroundRenderer.GetComponent<MeshFilter>();groundFrame=ground.transform;groundHeight=new RoaMeshSurfaceHeight(ground.sharedMesh);RoaStvorInfrastructureEvidence.Write(ScenePath,dataPath,blueprintPath,location);
                var actual=producer.VerifySaved(targetIds.Select(id=>Find(id).gameObject),engineering);var native=JObject.Parse(File.ReadAllText(Work+"/native-built.json"));foreach(string key in new[]{"sceneSHA256","blueprintSHA256","locationSHA256"})actual[key]=native[key]?.DeepClone();File.WriteAllText(folder+"/actual-road-separation.json",actual.ToString(Formatting.Indented));
                File.WriteAllText(folder+"/native-construction.json",new JObject{{"status","SAVED_NOT_MOVEMENT_ACCEPTED"},{"maskPath",producer.MaskPath},{"maskSHA256",producer.MaskSHA256},{"minimumRoadMaskClearance",producer.Clearance},{"changedRoots",new JArray(targetIds.OrderBy(id=>id))},{"terrainUnchanged",true},{"unrelatedRowsUnchanged",true},{"engineering",engineering}}.ToString(Formatting.Indented));
                Debug.Log("[STVOR ROADSIDE REPAIR] SAVED: five roots, actual mask separation, supported stairwalk; movement and critic gates remain");
            }
            catch(Exception error){File.WriteAllText(folder+"/repair-error.json",new JObject{{"status","FAIL"},{"error",error.ToString()}}.ToString());Debug.LogException(error);}
        }
    }
}
#endif
