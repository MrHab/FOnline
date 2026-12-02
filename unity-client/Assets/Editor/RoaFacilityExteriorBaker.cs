using System;
using System.IO;
using System.Linq;
using Kromka;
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
    // An exterior is static sector architecture. It does not replace a clan,
    // raid or contract room, and never creates a new server location ID.
    public static class RoaFacilityExteriorBaker
    {
        public static void RunAppearances()
        {
            try
            {
                string repository=Path.GetFullPath(Path.Combine(Application.dataPath,"../.."));
                string requested=Environment.GetEnvironmentVariable("ROA_FACILITY_IDS");
                if(string.IsNullOrWhiteSpace(requested))throw new InvalidOperationException("Select facilities for appearance refresh");
                foreach(string id in requested.Split(','))
                {
                    JObject recipe=JObject.Parse(File.ReadAllText(Path.Combine(repository,"data/kromka/facility-layouts/"+id+".json")));
                    string zone=recipe.Value<string>("zone");
                    var scene=EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.ScenePath(zone));
                    var location=Object.FindFirstObjectByType<RoaUnityLocationScene>();
                    int count=0;
                    foreach(JObject row in ((JArray)recipe["additions"]).OfType<JObject>())
                    {
                        string appearance=row.Value<string>("appearancePrefab");
                        if(string.IsNullOrEmpty(appearance))continue;
                        var marker=location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true)
                            .Single(m=>m.StableObjectId==row.Value<string>("id"));
                        Transform old=marker.transform.Find("FacilityAppearance_AUTHORED");
                        if(old!=null)Object.DestroyImmediate(old.gameObject);
                        foreach(Renderer renderer in marker.GetComponentsInChildren<Renderer>(true))
                        {renderer.enabled=false;PrefabUtility.RecordPrefabInstancePropertyModifications(renderer);}
                        var prefab=AssetDatabase.LoadAssetAtPath<GameObject>(appearance);
                        if(prefab==null||prefab.GetComponentsInChildren<Collider>(true).Length!=0)
                            throw new InvalidOperationException("Appearance must exist without collision: "+appearance);
                        var visual=(GameObject)PrefabUtility.InstantiatePrefab(prefab,marker.transform);
                        visual.name="FacilityAppearance_AUTHORED";
                        visual.transform.localPosition=Vector3.zero;visual.transform.localRotation=Quaternion.identity;
                        visual.transform.localScale=Vector3.one;count++;
                    }
                    if(count==0)throw new InvalidOperationException("No facility appearance overrides: "+id);
                    EditorSceneManager.MarkSceneDirty(scene);EditorSceneManager.SaveScene(scene);
                    Debug.Log("[FACILITY APPEARANCE] "+id+": "+count+" visuals; placed transforms and colliders unchanged");
                }
                AssetDatabase.SaveAssets();
                if(Application.isBatchMode)EditorApplication.Exit(0);
            }
            catch(Exception error){Debug.LogException(error);if(Application.isBatchMode)EditorApplication.Exit(1);else throw;}
        }
        public static void Run()
        {
            try
            {
                string repository=Path.GetFullPath(Path.Combine(Application.dataPath,"../.."));
                string requested=Environment.GetEnvironmentVariable("ROA_FACILITY_IDS");
                string[] ids=string.IsNullOrWhiteSpace(requested)?null:requested.Split(',');
                foreach(string file in Directory.GetFiles(Path.Combine(repository,"data/kromka/facility-layouts"),"*.json").OrderBy(f=>f,StringComparer.Ordinal))
                {
                    JObject recipe=JObject.Parse(File.ReadAllText(file));
                    if(ids!=null&&!ids.Contains(recipe.Value<string>("id")))continue;
                    Bake(repository,recipe);
                }
                Debug.Log("[FACILITY EXTERIOR] PASS: native sector entrances saved; separate room rules retained.");
                if(Application.isBatchMode)EditorApplication.Exit(0);
            }
            catch(Exception error){Debug.LogException(error);if(Application.isBatchMode)EditorApplication.Exit(1);else throw;}
        }
        private static void Bake(string repository,JObject recipe)
        {
            string id=recipe.Value<string>("id"),zone=recipe.Value<string>("zone"),file=Path.Combine(repository,"data/zones/authored/"+zone+".json");
            JObject definition=JObject.Parse(File.ReadAllText(file));
            JObject facility=(definition["facilities"] as JArray)?.OfType<JObject>().Single(f=>f.Value<string>("id")==id)
                ??throw new InvalidOperationException("Missing sector facility identity "+id);
            var scene=EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.ScenePath(zone));
            var location=Object.FindFirstObjectByType<RoaUnityLocationScene>();
            RoaAuthoredIdentity.Configure(location,definition);
            RoaSectorSurface.RestoreSource(location.GroundRenderer);
            string groupName="Facility_"+id+"_EDITABLE",prefix="facility_"+id+"_";
            Transform previous=location.transform.Find(groupName);if(previous!=null)Object.DestroyImmediate(previous.gameObject);
            foreach(var marker in location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true).Where(m=>m.StableObjectId.StartsWith(prefix,StringComparison.Ordinal)).ToArray())Object.DestroyImmediate(marker.gameObject);
            var group=new GameObject(groupName);group.transform.SetParent(location.transform,false);
            group.transform.position=new Vector3(facility.Value<float>("x"),0,facility.Value<float>("z"));
            foreach(JObject row in ((JArray)recipe["additions"]).OfType<JObject>())
            {
                var holder=new GameObject(row.Value<string>("id"));holder.transform.SetParent(group.transform,false);
                holder.transform.localPosition=new Vector3(row.Value<float>("x"),row.Value<float?>("y")??0,row.Value<float>("z"));
                holder.transform.localRotation=Quaternion.Euler(0,row.Value<float?>("rotY")??0,0);
                RoaCityAppearanceBaker.Native(holder,row.Value<string>("prefab"));
                bool solid=row.Value<bool?>("blocksMovement")??KromkaWalkCollision.BlocksWalking(holder);
                string[] tags=(row["tags"]?.ToObject<string[]>()??Array.Empty<string>()).Concat(new[]{"facility-kit","facility-"+id}).Distinct().ToArray();
                holder.AddComponent<KromkaPlacedObjectAuthoring>().Configure(holder.name,string.Empty,row.Value<string>("role")??"structure",tags,false,solid,solid);
                holder.AddComponent<RoaUnityLocationObject>().Configure(holder.name);
                if(!solid)foreach(Collider collider in holder.GetComponentsInChildren<Collider>(true))collider.enabled=false;
            }
            KromkaSiteBuilder.BuildCableConduits(recipe,group,id+"_exterior",new[]{"facility-kit","facility-"+id,"utility"},true);
            var rows=(definition["objects"] as JArray??new JArray()).OfType<JObject>().Where(r=>!r.Value<string>("id").StartsWith(prefix,StringComparison.Ordinal)&&r.Value<string>("id")!=id+"_exterior_cable_channel").ToArray();
            definition["objects"]=new JArray(rows);
            File.WriteAllText(file,definition.ToString(Formatting.Indented)+"\n");
            AssetDatabase.SaveAssets();EditorSceneManager.MarkSceneDirty(scene);EditorSceneManager.SaveScene(scene);
            KromkaWorldSceneExporter.ExportLocationScene(scene);
            definition=JObject.Parse(File.ReadAllText(file));
            foreach(JObject row in (definition["objects"] as JArray??new JArray()).OfType<JObject>())
            {
                var added=((JArray)recipe["additions"]).OfType<JObject>().FirstOrDefault(r=>r.Value<string>("id")==row.Value<string>("id"));
                if(added!=null)row["nativePrefab"]=added["prefab"].DeepClone();
            }
            File.WriteAllText(file,definition.ToString(Formatting.Indented)+"\n");
            Debug.Log("[FACILITY EXTERIOR] Saved "+id+" in "+zone+" with existing transition "+facility["transitionId"]);
        }
    }
}
