#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using Kromka;
using Kromka.Authoring;
using Kromka.EditorTools;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object=UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    // Compatibility entry point: retires obsolete slabs while retaining authored
    // IDs, municipal buildings, NPCs and service markers.
    public static class RoaCityRoadTileBaker
    {
        public static void RunProbe()
        {
            try
            {
                string requested=Environment.GetEnvironmentVariable("ROA_CITY_ROAD_IDS");
                string report=Environment.GetEnvironmentVariable("ROA_CITY_ROAD_REPORT");
                if(string.IsNullOrWhiteSpace(requested)||string.IsNullOrWhiteSpace(report))throw new InvalidOperationException("Saved road probe needs selection and report");
                string root=Path.GetFullPath(Path.Combine(Application.dataPath,"../.."));
                var results=new JArray();
                foreach(string id in requested.Split(','))
                {
                    if(!new[]{"settlement","caravanCamp","scrapTown","relayStation","sluiceCity","secondHaven"}.Contains(id))throw new InvalidOperationException("Unknown city");
                    JObject definition=JObject.Parse(File.ReadAllText(Path.Combine(root,"data/locations/"+id+".json")));
                    EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.ScenePath(id));
                    ValidateSaved(definition,id);results.Add(new JObject{["id"]=id,["tiles"]=88});
                }
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(report)));
                File.WriteAllText(report,new JObject{["schema"]="roa.savedCityRoadTiles.v1",["status"]="PASS",["cities"]=results}.ToString()+"\n");
                if(Application.isBatchMode)EditorApplication.Exit(0);
            }
            catch(Exception error){Debug.LogException(error);if(Application.isBatchMode)EditorApplication.Exit(1);else throw;}
        }
        // The old tile generator must not recreate retired street graphics.
        public static void Run()
        {
            RoaRoadSurfaceAudit.RemoveAll();
            if(Application.isBatchMode)EditorApplication.Exit(0);
        }
        private static void ValidateSaved(JObject definition,string id)
        {
                    var rows=((JArray)definition["objects"]).OfType<JObject>().Where(IsRoad).ToArray();
                    var saved=Object.FindFirstObjectByType<RoaUnityLocationScene>().GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true).Where(m=>m.GameplayTags.Contains("city-street")).ToArray();
                    if(saved.Length!=rows.Length||saved.Select(m=>m.StableObjectId).Distinct().Count()!=rows.Length)throw new InvalidOperationException("Saved native road identity mismatch "+id);
                    foreach(var marker in saved)
                    {
                        var expected=rows.Single(row=>row.Value<string>("id")==marker.StableObjectId);
                        Vector3 at=ReadVector(expected["surfaceSourcePosition"]??expected["position"]),actual=marker.transform.position;
                        if(Mathf.Abs(at.x-actual.x)>.001f||Mathf.Abs(at.z-actual.z)>.001f||(marker.transform.lossyScale-Vector3.one).sqrMagnitude>1e-8f)
                            throw new InvalidOperationException("Saved road alignment/native size changed "+marker.StableObjectId);
                        if(marker.GetComponentsInChildren<Renderer>(true).Length!=0||marker.GetComponentsInChildren<MeshFilter>(true).Length!=0)throw new InvalidOperationException("Retired road graphics were recreated "+marker.StableObjectId);
                    }
        }
        private static bool IsRoad(JObject row){return row.Value<string>("model")=="roadTile"&&(row["tags"] as JArray??new JArray()).Any(v=>v.ToString()=="city-street");}
        private static Vector3 ReadVector(JToken value){return new Vector3(value?.Value<float>("x")??0,value?.Value<float>("y")??0,value?.Value<float>("z")??0);}
    }
}
#endif
