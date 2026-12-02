#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using UnityEngine;
using UnityEditor;
using UnityEditor.SceneManagement;
using Kromka;
using Kromka.EditorTools;
using Object=UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    public static class RoaRailTunnelDelivery
    {
        const string Work="D:/FOnline-work-runtime/rail-tunnel-access";
        public static void SyncWorld()
        {
            try
            {
                if(EditorApplication.isPlayingOrWillChangePlaymode)throw new InvalidOperationException("Exit Play before rail overview save");
                var saved=JObject.Parse(File.ReadAllText(Work+"/saved.json"));
                if(saved.Value<string>("status")!="PASS")throw new InvalidOperationException("Save local rail scenes before overview");
                var plan=JObject.Parse(File.ReadAllText(Work+"/native-plan.json"));
                var ids=((JArray)plan["zones"]).Select(r=>(string)r["zoneId"]).ToArray();
                var publication=JObject.Parse(File.ReadAllText(Work+(File.Exists(Work+"/mouth-publication.json")?"/mouth-publication.json":"/curves-publication.json")));
                string version=publication.Value<string>("sourceHash");
                if(publication.Value<string>("status")!="PASS"||string.IsNullOrEmpty(version))throw new InvalidOperationException("Native rail source publication absent");
                if(File.Exists(Work+"/mouth-publication.json"))
                {
                    var mouths=JObject.Parse(File.ReadAllText(Work+"/mouth-saved.json"));
                    if(mouths.Value<string>("status")!="PASS")throw new InvalidOperationException("Saved portal approach proof absent");
                    foreach(var row in ((JArray)mouths["zones"]).OfType<JObject>())
                    {
                        string path=KromkaLocationSceneCatalog.ScenePath(row.Value<string>("zoneId"));
                        using(var digest=System.Security.Cryptography.SHA256.Create())
                        {
                            string hash=BitConverter.ToString(digest.ComputeHash(File.ReadAllBytes(path))).Replace("-","").ToLowerInvariant();
                            if(hash!=row.Value<string>("sceneSHA256"))throw new InvalidOperationException("Saved portal scene changed after reload proof");
                        }
                    }
                }
                string repository=Path.GetFullPath(Application.dataPath+"/../..");
                RoaSectorSurface.ReloadAuthoredCatalog();
                var profiles=ids.Select(RoaSectorSurface.Find).ToArray();
                if(profiles.Any(p=>p==null))throw new InvalidOperationException("Rail overview profile missing");
                Directory.CreateDirectory(Work+"/before-definitions");
                foreach(var p in profiles.Where(p=>!p.legacyDam))
                {
                    if(!((JArray)saved["zones"]).Any(r=>(string)r["zoneId"]==p.zoneId&&(bool?)r["savedReloaded"]==true))throw new InvalidOperationException("Local reload proof absent "+p.zoneId);
                    string file=Path.Combine(repository,"data/zones/authored/"+p.zoneId+".json"),backup=Work+"/before-definitions/"+p.zoneId+".json";
                    if(!File.Exists(backup))File.Copy(file,backup);
                    var original=JObject.Parse(File.ReadAllText(file));var updated=(JObject)original.DeepClone();updated["sectorSurfaceVersion"]=version;
                    var check=(JObject)updated.DeepClone();if(original["sectorSurfaceVersion"]==null)check.Remove("sectorSurfaceVersion");else check["sectorSurfaceVersion"]=original["sectorSurfaceVersion"].DeepClone();
                    if(!JToken.DeepEquals(original,check))throw new InvalidOperationException("Definition changed outside prepared-scene version");
                    File.WriteAllText(file,updated.ToString()+"\n");
                }
                string requested=Environment.GetEnvironmentVariable("ROA_RAIL_DELIVERY_ONLY");
                if(!string.IsNullOrEmpty(requested))
                {
                    var selected=requested.Split(',');if(selected.Any(id=>!ids.Contains(id)))throw new InvalidOperationException("Overview selection outside rail delivery");
                    profiles=profiles.Where(p=>selected.Contains(p.locationId)).ToArray();ids=profiles.Select(p=>p.locationId).ToArray();
                }
                string oldIds=Environment.GetEnvironmentVariable("ROA_WORLD_SECTOR_IDS"),oldSaved=Environment.GetEnvironmentVariable("ROA_REQUIRE_SAVED_SURFACES");
                try
                {
                    // Ordinary sectors use their saved, verified meshes. The
                    // legacy outpost remains a source scene built by its real
                    // gameplay terrain producer, never a saved live component.
                    var ordinary=profiles.Where(p=>!p.legacyDam).Select(p=>p.locationId).ToArray();
                    if(ordinary.Length>0){Environment.SetEnvironmentVariable("ROA_WORLD_SECTOR_IDS",string.Join(",",ordinary));Environment.SetEnvironmentVariable("ROA_REQUIRE_SAVED_SURFACES","1");RoaWorldSurfaceBaker.Run(false);}
                    var legacy=profiles.Where(p=>p.legacyDam).Select(p=>p.locationId).ToArray();
                    if(legacy.Length>0){Environment.SetEnvironmentVariable("ROA_WORLD_SECTOR_IDS",string.Join(",",legacy));Environment.SetEnvironmentVariable("ROA_REQUIRE_SAVED_SURFACES",null);RoaWorldSurfaceBaker.Run(false);}
                }
                finally{Environment.SetEnvironmentVariable("ROA_WORLD_SECTOR_IDS",oldIds);Environment.SetEnvironmentVariable("ROA_REQUIRE_SAVED_SURFACES",oldSaved);}
                var shots=CaptureWorldViews(profiles);
                File.WriteAllText(Work+(string.IsNullOrEmpty(requested)?"/world.json":"/world-mouth.json"),new JObject{["status"]="PASS",["sourceHash"]=version,["zones"]=new JArray(ids),["ordinarySavedGeometryRequired"]=true,["legacyRealRuntimeProducer"]=true,["savedSceneReloaded"]=true,["cameraGroundChecks"]=shots}.ToString());
                if(Application.isBatchMode)EditorApplication.Exit(0);
            }
            catch(Exception e){File.WriteAllText(Work+"/world-error.txt",e.ToString());Debug.LogException(e);if(Application.isBatchMode)EditorApplication.Exit(1);else throw;}
        }
        static JArray CaptureWorldViews(RoaSectorSurface.Profile[] profiles)
        {
                EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.WorldMapScenePath);
                var map=Object.FindAnyObjectByType<RoaUnityGlobalMapScene>();if(map==null)throw new InvalidOperationException("Saved world root absent");
                var shots=new JArray();
                foreach(var p in profiles)
                foreach(var gate in (p.railBarriers??Array.Empty<RoaSectorSurface.RailStructure>()).Where(g=>g.kind=="tunnel"))
                {
                    float mx=p.mapMinX+(gate.x/p.width+.5f)*p.mapSpan,my=p.mapMinY+(.5f-gate.z/p.depth)*p.mapSpan;
                    Vector3 focus=map.transform.TransformPoint(new Vector3((mx-190)*.1f,p.datum+(gate.h+2)/p.gain,(150-my)*.1f));float scale=map.transform.lossyScale.x;
                    var into=PortalDirection(p,gate);var side=new Vector3(-into.z,0,into.x);float planScale=p.mapSpan/p.width*.1f;
                    foreach(bool mobile in new[]{false,true})
                    {
                        foreach(var appearance in map.GetComponentsInChildren<RoaWorldMapSectorAppearance>(true))appearance.SetMobile(mobile);
                        foreach(var exterior in map.GetComponentsInChildren<RoaWorldExteriorSurface>(true))exterior.SetMobile(mobile);
                        var go=new GameObject("Temporary rail overview inspection camera");var camera=go.AddComponent<Camera>();camera.enabled=false;camera.orthographic=true;camera.orthographicSize=.22f*scale;camera.nearClipPlane=.001f;camera.farClipPlane=4000;
                        var cameraLocal=map.transform.InverseTransformPoint(focus)+(-into*48+side*15)*planScale+Vector3.up*.24f;
                        var query=new Vector2(190+cameraLocal.x/.1f,150-cameraLocal.z/.1f);float ground=float.NegativeInfinity;
                        foreach(var appearance in map.GetComponentsInChildren<RoaWorldMapSectorAppearance>(true))if(appearance.TryHeight(query,out float h))ground=Mathf.Max(ground,h);
                        foreach(var exterior in map.GetComponentsInChildren<RoaWorldExteriorSurface>(true))if(exterior.TryHeight(query,out float h))ground=Mathf.Max(ground,h);
                        float old=cameraLocal.y;if(!float.IsNegativeInfinity(ground))cameraLocal.y=Mathf.Max(cameraLocal.y,ground+.12f);
                        camera.transform.position=map.transform.TransformPoint(cameraLocal);camera.transform.LookAt(focus);
                        try{KromkaSceneShot.Capture(camera,Work+"/world-"+p.zoneId+"-portal"+(mobile?"-mobile":"-desktop")+".png",mobile?844:1280,mobile?390:720);shots.Add(new JObject{["zoneId"]=p.zoneId,["mobile"]=mobile,["oldCameraLocalY"]=old,["nativeGroundLocalY"]=float.IsNegativeInfinity(ground)?JValue.CreateNull():new JValue(ground),["finalCameraLocalY"]=cameraLocal.y,["outsidePortalView"]=true});}finally{Object.DestroyImmediate(go);}
                    }
                }
                EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.WorldMapScenePath);
                return shots;
        }
        static Vector3 PortalDirection(RoaSectorSurface.Profile p,RoaSectorSurface.RailStructure gate)
        {
            Vector3 into=Vector3.zero;float best=float.PositiveInfinity;
            foreach(var route in p.railInfrastructure)foreach(var span in route.spans)if(span.kind=="tunnel")
            {
                if(span.portalStart)Check(span.fromIndex,1);if(span.portalEnd)Check(span.toIndex,-1);
                void Check(int index,int direction){var point=route.points[index];float distance=new Vector2(point.x-gate.x,point.z-gate.z).sqrMagnitude;if(distance>=best)return;best=distance;var next=route.points[Mathf.Clamp(index+direction,0,route.points.Length-1)];into=new Vector3(next.x-point.x,0,next.z-point.z).normalized;}
            }
            if(best>.02f||into.sqrMagnitude<.9f)throw new InvalidOperationException("Actual portal view direction absent");return into;
        }
    }
}
#endif
