#if UNITY_EDITOR
using System;
using System.Collections.Generic;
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
    /// <summary>Read-only inventory and true Unity renders for the whole-world road review.</summary>
    public static class RoaRoadCleanupSurvey
    {
        const string Work="D:/FOnline-work-runtime/world-road-cleanup";
        static JArray V(Vector3 v)=>new JArray(v.x,v.y,v.z);
        static string Hierarchy(Transform t)=>t.parent==null?t.name:Hierarchy(t.parent)+"/"+t.name;
        static bool RoadPart(Renderer r)
        {
            string label=(r.name+" "+string.Join(" ",r.sharedMaterials.Where(m=>m!=null).Select(m=>m.name))).ToLowerInvariant();
            var marker=r.GetComponentInParent<KromkaPlacedObjectAuthoring>();
            return label.Contains("road")||label.Contains("bridge")||label.Contains("deck")||label.Contains("asphalt")
                ||marker!=null&&(marker.ServerArchetypeId??"").ToLowerInvariant().Contains("bridge");
        }
        static JObject Describe(Renderer r)
        {
            var filter=r.GetComponent<MeshFilter>();var marker=r.GetComponentInParent<KromkaPlacedObjectAuthoring>();
            return new JObject{["hierarchy"]=Hierarchy(r.transform),["enabled"]=r.enabled&&r.gameObject.activeInHierarchy,
                ["position"]=V(r.transform.position),["boundsMin"]=V(r.bounds.min),["boundsMax"]=V(r.bounds.max),
                ["mesh"]=filter?.sharedMesh==null?null:AssetDatabase.GetAssetPath(filter.sharedMesh),["meshName"]=filter?.sharedMesh?.name,
                ["vertices"]=filter?.sharedMesh?.vertexCount??0,["archetype"]=marker?.ServerArchetypeId,
                ["materials"]=new JArray(r.sharedMaterials.Where(m=>m!=null).Select(m=>m.name))};
        }
        public static void CaptureRuntime(RoaLocationLoader loader,string id,string directory)
        {
            var renderers=new List<Renderer>();loader.CollectEnvironmentRenderers(renderers);
            File.WriteAllText(Path.Combine(directory,id+".roads.json"),new JObject{["locationId"]=id,
                ["loadedThroughGameLoader"]=true,["loadMilliseconds"]=loader.LastLoadMilliseconds,
                ["ground"]=loader.CurrentGroundRenderer==null?null:Describe(loader.CurrentGroundRenderer),
                ["parts"]=new JArray(renderers.Where(r=>r!=null&&RoadPart(r)).Select(Describe))}.ToString());
            if(Environment.GetEnvironmentVariable("ROA_ROAD_CLEANUP_BRIDGE_NATIVE")=="1")RoaBridgeCleanupNativeCapture.CaptureRuntime(loader,id,directory);
            if(Environment.GetEnvironmentVariable("ROA_ROAD_CLEANUP_MOVEMENT")=="1")
            {
                RoaRoadCleanupMovementProbe.CaptureRuntime(loader,id,directory);
                RoaRoadCleanupMovementProbe.CaptureGroundedBridgesRuntime(loader,id,directory);
            }
            if(Environment.GetEnvironmentVariable("ROA_ROAD_CLEANUP_GAME_VIEWS")=="1")CapturePlayViews(loader,id,directory,renderers);
            if(Environment.GetEnvironmentVariable("ROA_BRIDGE_GROUND_VERIFY")=="1")RoaBridgeGroundCutBaker.VerifyRuntime(loader,id,directory);
        }
        static void CapturePlayViews(RoaLocationLoader loader,string id,string directory,List<Renderer> renderers)
        {
            var selected=(Environment.GetEnvironmentVariable("ROA_ROAD_CLEANUP_VIEW_IDS")??"").Split(',');
            if(!selected.Contains(id)||loader.CurrentGroundRenderer==null)return;
            var bounds=loader.CurrentGroundRenderer.bounds;var focus=bounds.center;
            float span=Mathf.Max(bounds.size.x,bounds.size.z);
            var host=new GameObject("Road review running client camera");var camera=host.AddComponent<Camera>();camera.enabled=false;
            camera.orthographic=true;camera.orthographicSize=span*.44f;camera.nearClipPlane=.05f;camera.farClipPlane=span*5;
            camera.transform.position=focus+new Vector3(0,span*1.1f,-span*.65f);camera.transform.LookAt(focus);
            try
            {
                KromkaSceneShot.Capture(camera,Path.Combine(directory,id+"-desktop.png"),1280,720);
                KromkaSceneShot.Capture(camera,Path.Combine(directory,id+"-mobile.png"),844,390);
            }
            finally{Object.DestroyImmediate(host);}
        }
        public static void CaptureWorld()
        {
            try
            {
                string phase=Environment.GetEnvironmentVariable("ROA_ROAD_CLEANUP_PHASE")??"before";
                string output=Work+"/"+phase+"-global";Directory.CreateDirectory(output);
                EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.WorldMapScenePath);
                var map=Object.FindAnyObjectByType<RoaUnityGlobalMapScene>();
                var rows=new JArray();RoaSectorSurface.ReloadAuthoredCatalog();
                var selected=(Environment.GetEnvironmentVariable("ROA_ROAD_CLEANUP_WORLD_ONLY")??"").Split(new[]{','},StringSplitOptions.RemoveEmptyEntries);
                var retainedRows=selected.Length==0?null:JArray.Parse(File.ReadAllText(output+"/inventory.json"));
                if(retainedRows!=null&&(retainedRows.Count!=197||selected.Distinct().Count()!=selected.Length||selected.Any(id=>!retainedRows.OfType<JObject>().Any(r=>r.Value<string>("zoneId")==id))))throw new InvalidOperationException("Bounded world recapture requires complete existing inventory and known unique IDs");
                var headers=new RoaRuntimeSectorCatalog().Headers.ToDictionary(h=>h.zoneId,StringComparer.Ordinal);
                File.WriteAllText(output+"/external-renderers.json",new JArray(Object.FindObjectsByType<MeshRenderer>(FindObjectsInactive.Include)
                    .Where(r=>r.GetComponentInParent<RoaWorldMapSectorAppearance>()==null).Select(Describe)).ToString());
                foreach(var appearance in map.GetComponentsInChildren<RoaWorldMapSectorAppearance>(true).OrderBy(a=>a.name,StringComparer.Ordinal))
                {
                    string id=appearance.name.Replace("_LocalAppearance","");var p=headers.TryGetValue(id,out var header)?RoaSectorSurface.Find(header.locationId):null;
                    if(selected.Length>0&&!selected.Contains(id))continue;
                    if(p==null)throw new InvalidOperationException("Unknown world appearance "+id);
                    appearance.SetMobile(false);float unit=appearance.transform.lossyScale.x;
                    var renderers=appearance.GetComponentsInChildren<Renderer>(true);
                    var focus=appearance.transform.TransformPoint(Vector3.zero);
                    float top=renderers.Where(r=>r.enabled&&r.gameObject.activeInHierarchy).Select(r=>r.bounds.max.y).DefaultIfEmpty(focus.y).Max();
                    var go=new GameObject("RoadSurveyCamera");var camera=go.AddComponent<Camera>();camera.enabled=false;
                    camera.orthographic=true;camera.orthographicSize=Mathf.Max(p.width,p.depth)*unit*.51f;
                    camera.transform.SetPositionAndRotation(new Vector3(focus.x,top+Mathf.Max(p.width,p.depth)*unit*2,focus.z),Quaternion.Euler(90,0,0));
                    camera.nearClipPlane=.001f;camera.farClipPlane=Mathf.Max(100,Mathf.Max(p.width,p.depth)*unit*6);
                    try
                    {
                        KromkaSceneShot.Capture(camera,output+"/"+id+".png",1024,1024);
                        if(Environment.GetEnvironmentVariable("ROA_ROAD_CLEANUP_GAME_VIEWS")=="1")
                        {
                            KromkaSceneShot.Capture(camera,output+"/"+id+"-desktop.png",1280,720);
                            appearance.SetMobile(true);
                            KromkaSceneShot.Capture(camera,output+"/"+id+"-mobile.png",844,390);
                            appearance.SetMobile(false);
                        }
                    }
                    finally{Object.DestroyImmediate(go);}
                    rows.Add(new JObject{["zoneId"]=id,["locationId"]=p.locationId,["parts"]=new JArray(renderers.Where(RoadPart).Select(Describe))});
                    Debug.Log("[ROAD CLEANUP WORLD] "+rows.Count+" "+id);
                }
                if(retainedRows!=null){foreach(JObject row in rows){var previous=retainedRows.OfType<JObject>().Single(r=>r.Value<string>("zoneId")==row.Value<string>("zoneId"));previous.Replace(row.DeepClone());}if(rows.Count!=selected.Length)throw new InvalidOperationException("Incomplete bounded world recapture");}
                File.WriteAllText(output+"/inventory.json",(retainedRows??rows).ToString());
                Debug.Log("[ROAD CLEANUP WORLD] captured "+rows.Count+" saved sector views without saving scenes");
                if(Application.isBatchMode)EditorApplication.Exit(0);
            }
            catch(Exception e){Debug.LogException(e);if(Application.isBatchMode)EditorApplication.Exit(1);else throw;}
        }
    }
}
#endif
