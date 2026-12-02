using System;
using System.IO;
using System.Linq;
using Kromka;
using Kromka.Authoring;
using Kromka.EditorTools;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object=UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    public static class RoaPreservedResourcesBaker
    {
        public static void Run()
        {
            try
            {
                string repository=Path.GetFullPath(Path.Combine(Application.dataPath,"../.."));int count=0;
                foreach(string id in (Environment.GetEnvironmentVariable("ROA_RESOURCE_ZONE_IDS")??"z_02_09,z_02_11,z_05_12,z_06_10,z_07_12,z_08_01").Split(','))
                {
                    string file=Path.Combine(repository,"data/zones/authored/"+id+".json");JObject definition=JObject.Parse(File.ReadAllText(file));
                    var scene=EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.ScenePath(id));var location=Object.FindFirstObjectByType<RoaUnityLocationScene>();
                    RoaAuthoredIdentity.Configure(location,definition);RoaSectorSurface.RestoreSource(location.GroundRenderer);
                    var marked=location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true).Select(m=>m.StableObjectId).ToHashSet(StringComparer.Ordinal);
                    foreach(JObject row in ((JArray)definition["objects"]).OfType<JObject>().Where(r=>r["resourceType"]!=null && !marked.Contains(r.Value<string>("id"))))
                    {
                        string assetPath="Assets/Prefabs/Models/wasteland/"+row.Value<string>("prefab")+".prefab";
                        var asset=AssetDatabase.LoadAssetAtPath<GameObject>(assetPath)??AssetDatabase.LoadAssetAtPath<GameObject>(KromkaLocalPrefabRecovery.PrefabRoot+row.Value<string>("prefab")+".prefab");if(asset==null)throw new InvalidOperationException("Preserved resource prefab missing "+assetPath);
                        var holder=(GameObject)PrefabUtility.InstantiatePrefab(asset,scene);holder.name="PreservedResource_"+row.Value<string>("id");holder.transform.SetParent(location.transform.Find("StaticContent_EDITABLE")??location.transform,false);
                        JObject position=(JObject)row["position"],rotation=(JObject)row["rotation"],scale=(JObject)row["scale"];
                        holder.transform.position=new Vector3(position.Value<float>("x"),position.Value<float>("y"),position.Value<float>("z"));
                        holder.transform.rotation=Quaternion.Euler(rotation.Value<float>("x")*Mathf.Rad2Deg,rotation.Value<float>("y")*Mathf.Rad2Deg,rotation.Value<float>("z")*Mathf.Rad2Deg);
                        holder.transform.localScale=new Vector3(scale.Value<float>("x"),scale.Value<float>("y"),scale.Value<float>("z"));
                        bool solid=KromkaWorldSceneExporter.CollisionBlocksMovement(row.Value<string>("collision"));if(!solid)foreach(Collider c in holder.GetComponentsInChildren<Collider>(true)){c.enabled=false;PrefabUtility.RecordPrefabInstancePropertyModifications(c);}
                        var marker=holder.GetComponent<KromkaPlacedObjectAuthoring>()??holder.AddComponent<KromkaPlacedObjectAuthoring>();marker.Configure(row.Value<string>("id"),row.Value<string>("model"),row.Value<string>("role"),row["tags"].ToObject<string[]>(),true,solid,row["vision"].Value<bool?>("blocks")??false);
                        (holder.GetComponent<RoaUnityLocationObject>()??holder.AddComponent<RoaUnityLocationObject>()).Configure(row.Value<string>("id"));count++;
                    }
                    EditorSceneManager.MarkSceneDirty(scene);EditorSceneManager.SaveScene(scene);
                }
                Debug.Log("[PRESERVED RESOURCES] PASS: restored "+count+" original scene roots and authored sizes.");if(Application.isBatchMode)EditorApplication.Exit(0);
            }
            catch(Exception error){Debug.LogException(error);if(Application.isBatchMode)EditorApplication.Exit(1);else throw;}
        }
    }
}
