#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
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
        [MenuItem("Realm of Ashes/Stvor/Snapshot unsaved city for comparison (copy only)")]
        public static void SnapshotUnsavedCity()
        {
            if(EditorApplication.isPlayingOrWillChangePlaymode)throw new InvalidOperationException("Exit Play first");
            var scene=UnityEngine.SceneManagement.SceneManager.GetActiveScene();
            if(scene.path!=ScenePath)throw new InvalidOperationException("Only Stvor scene is supported");
            string copy="Library/StvorSemanticUnsaved.unity";
            if(!EditorSceneManager.SaveScene(scene,copy,true))throw new InvalidOperationException("Cannot preserve unsaved scene snapshot");
            File.WriteAllText("D:/FOnline-work-runtime/stvor-city-dressing/unsaved-snapshot.json",new JObject{{"source",scene.path},{"copy",Path.GetFullPath(copy)},{"sourceStillDirty",scene.isDirty}}.ToString());
        }
        [MenuItem("Realm of Ashes/Stvor/Repair functional infrastructure placement")]
        public static void RepairFunctionalPlacement()
        {
            if(EditorApplication.isPlayingOrWillChangePlaymode)throw new InvalidOperationException("Exit Play first");
            for(int i=0;i<UnityEngine.SceneManagement.SceneManager.sceneCount;i++)
                if(UnityEngine.SceneManagement.SceneManager.GetSceneAt(i).isDirty)throw new InvalidOperationException("Save open scenes first");
            string repo=Path.GetFullPath(Path.Combine(Application.dataPath,"../.."));
            string output="D:/FOnline-work-runtime/stvor-city-dressing/semantic-infrastructure.json";
            var report=new JObject { ["status"]="RUNNING" };
            try
            {
                city=JObject.Parse(File.ReadAllText(repo+"/data/locations/sluiceCity.json"));
                layout=JObject.Parse(File.ReadAllText(repo+"/data/kromka/stvor-infrastructure-layout.json"));
                rows=((JArray)city["objects"]).OfType<JObject>().ToDictionary(r=>r.Value<string>("id"));
                var scene=EditorSceneManager.OpenScene(ScenePath);
                location=Object.FindFirstObjectByType<RoaUnityLocationScene>();
                infrastructure=location.transform.Find("StvorInfrastructure");
                var ground=location.GroundRenderer.GetComponent<MeshFilter>();groundFrame=ground.transform;groundHeight=new RoaMeshSurfaceHeight(ground.sharedMesh);
                string terrainBefore=MeshHash(ground.sharedMesh);
                bundle=AssetDatabase.LoadAssetAtPath<Mesh>(Art+"/InfrastructureGeometry.asset");part=AssetDatabase.LoadAllAssetsAtPath(Art+"/InfrastructureGeometry.asset").Length;
                materials=MakeMaterials();
                foreach(string id in layout["semanticRetiredObjectIds"].Values<string>())
                {
                    var old=Find(id);if(old!=null)Object.DestroyImmediate(old.gameObject);rows.Remove(id);
                }
                var lamps=new JArray();
                foreach(var spec in layout["artifacts"].OfType<JObject>().Where(s=>s.Value<string>("kind")=="lamp"))
                {
                    string id=spec.Value<string>("id");var root=Find(id).gameObject;Vector3 before=root.transform.position;
                    root.transform.rotation=Quaternion.Euler(0,spec.Value<float>("yaw"),0);
                    if(spec["lightTarget"] is JObject target)
                    {
                        Vector3 aim=new Vector3(target.Value<float>("x"),before.y,target.Value<float>("z"))-before;
                        float dot=Vector3.Dot(root.transform.forward,aim.normalized);
                        if(dot<.999f)throw new InvalidOperationException("Lamp points away from its authored target: "+id);
                        var light=root.GetComponentInChildren<Light>(true);
                        if(light==null||Vector3.Dot(light.transform.position-before,aim.normalized)<1)
                            throw new InvalidOperationException("Lamp lens did not follow arm orientation: "+id);
                        lamps.Add(new JObject{{"id",id},{"targetDot",dot},{"polePositionUnchanged",root.transform.position==before}});
                    }
                    Finish(root,rows[id],"lamp");
                }
                var house=Find("stvor_infra_powerhouse").gameObject;var desk=house.transform.Find("Interior duty desk");if(desk!=null)Object.DestroyImmediate(desk.gameObject);
                Finish(house,rows[house.name],"powerhouse");
                var transformer=Find("stvor_infra_transformer").gameObject;
                foreach(var node in transformer.GetComponentsInChildren<Transform>(true).Where(t=>t.name=="Equipment continuous plinth"||t.name=="Ground seated equipment footing").ToArray())Object.DestroyImmediate(node.gameObject);
                transformer.transform.SetPositionAndRotation(house.transform.TransformPoint(new Vector3(0,.09f,-.3f)),house.transform.rotation);
                Finish(transformer,rows[transformer.name],"transformer");
                var floor=house.transform.Find("Service floor").GetComponent<MeshFilter>();
                var floorTop=floor.transform.TransformPoint(floor.sharedMesh.bounds.max).y;
                float minY=transformer.GetComponentsInChildren<MeshFilter>(true).SelectMany(f=>f.sharedMesh.vertices.Select(f.transform.TransformPoint)).Min(v=>v.y);
                if(Mathf.Abs(minY-floorTop)>.003f)throw new InvalidOperationException("Transformer is not seated on actual powerhouse floor");
                var houseSpec=layout["artifacts"].OfType<JObject>().Single(s=>s.Value<string>("id")==house.name);
                foreach(var f in transformer.GetComponentsInChildren<MeshFilter>(true))foreach(var v in f.sharedMesh.vertices)
                {
                    Vector3 p=house.transform.InverseTransformPoint(f.transform.TransformPoint(v));
                    if(Mathf.Abs(p.x)>houseSpec.Value<float>("width")/2-.1f||Mathf.Abs(p.z)>houseSpec.Value<float>("depth")/2-.1f)
                        throw new InvalidOperationException("Transformer intersects its room wall");
                }
                var service=Find("stvor_infra_electrical_service").gameObject;
                foreach(var child in service.transform.Cast<Transform>().ToArray())Object.DestroyImmediate(child.gameObject);
                var pole=Find("stvor_infra_powerpole_18").transform;
                RoaStvorInfrastructureGeometry.ElectricalService(service,pole.position+Vector3.up*6.28f,house.transform.TransformPoint(new Vector3(-1.75f,4.7f,-1.25f)),Find("stvor_infra_switchgear").transform.position,Find("stvor_infra_backup_generator").transform.position,transformer.transform.position,Height,materials,Save,house.transform);
                Finish(service,rows[service.name],"electrical-service");
                if(terrainBefore!=MeshHash(ground.sharedMesh))throw new InvalidOperationException("Semantic repair changed city terrain");
                city["objects"]=new JArray(rows.Values.OrderBy(r=>r.Value<string>("id"),StringComparer.Ordinal));
                File.WriteAllText(repo+"/data/locations/sluiceCity.json",city.ToString()+"\n");
                AssetDatabase.SaveAssets();EditorSceneManager.MarkSceneDirty(scene);EditorSceneManager.SaveScene(scene);
                EditorSceneManager.OpenScene(ScenePath);location=Object.FindFirstObjectByType<RoaUnityLocationScene>();
                if(Find("city_detail_fuel_valve")!=null||Find("stvor_infra_powerhouse").transform.Find("Interior duty desk")!=null)throw new InvalidOperationException("Retired orphan utility restored on reopen");
                report["status"]="PASS_SAVED_REOPENED";report["lamps"]=lamps;report["transformerFloorError"]=Mathf.Abs(minY-floorTop);report["transformerInsideRoom"]=true;report["terrainUnchanged"]=true;
                RoaStvorInfrastructureEvidence.Write(ScenePath,repo+"/data/locations/sluiceCity.json",repo+"/data/kromka/stvor-infrastructure-layout.json",location);
                Debug.Log("[STVOR SEMANTIC INFRASTRUCTURE] PASS: oriented lamps, indoor transformer, retired orphan utility");
            }
            catch(Exception error){report["status"]="FAIL";report["error"]=error.ToString();Debug.LogException(error);
                // This method admitted only clean saved scenes. Discard its own
                // incomplete in-memory repair so another attempt is safe.
                EditorSceneManager.OpenScene(ScenePath);}
            finally {File.WriteAllText(output,report.ToString());}
        }
    }
}
#endif
