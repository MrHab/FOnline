#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Reflection;
using Kromka;
using Kromka.EditorTools;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using RealmOfAshes.Game;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object=UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    [InitializeOnLoad]
    public static class RoaCascadeBurialRunner
    {
        const string Work="D:/FOnline-work-runtime/cascade-burial";
        static RoaCascadeBurialRunner(){if(!AssetDatabase.IsAssetImportWorkerProcess())EditorApplication.update+=Poll;}
        static void Poll()
        {
            const string request="Library/CascadeBurial.request";
            if(EditorApplication.isCompiling||EditorApplication.isUpdating||!File.Exists(request))return;
            string action=File.ReadAllText(request).Trim();File.Delete(request);
            var setup=EditorSceneManager.GetSceneManagerSetup();
            try
            {
                if(EditorApplication.isPlayingOrWillChangePlaymode)throw new InvalidOperationException("Exit Play before Cascade production");
                for(int i=0;i<UnityEngine.SceneManagement.SceneManager.sceneCount;i++)if(UnityEngine.SceneManagement.SceneManager.GetSceneAt(i).isDirty)throw new InvalidOperationException("Unsaved scene");
                Directory.CreateDirectory(Work);Load();
                if(action=="main")
                {
                    string report=Work+"/main-"+DateTime.UtcNow.Ticks+".json",old=Environment.GetEnvironmentVariable("ROA_BURIED_CASCADE_REPORT");
                    try{Environment.SetEnvironmentVariable("ROA_BURIED_CASCADE_REPORT",report);RoaBuriedCascadeBaker.Run();File.WriteAllText(Work+"/main-latest.txt",report);}
                    finally{Environment.SetEnvironmentVariable("ROA_BURIED_CASCADE_REPORT",old);}
                }
                else if(action=="trunks")
                {
                    string catalogHash;using(var sha=System.Security.Cryptography.SHA256.Create())using(var stream=File.OpenRead(Path.GetFullPath(Application.dataPath+"/../../data/kromka/sector-surfaces.json")))catalogHash=BitConverter.ToString(sha.ComputeHash(stream)).Replace("-","").ToLowerInvariant();
                    string[] owners={"z_10_02","z_10_03","z_11_10","z_11_11","z_11_12","z_11_13"};
                    RoaCascadeTrunkBurial.Reset();
                    foreach(string id in owners){var p=RoaSectorSurface.AllProfiles.Single(p=>p.zoneId==id);EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.ScenePath(p.locationId));RoaCascadeTrunkBurial.CaptureLocation(Object.FindFirstObjectByType<RoaUnityLocationScene>(),p);}
                    var rows=new JArray();
                    foreach(string id in owners){var p=RoaSectorSurface.AllProfiles.Single(p=>p.zoneId==id);EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.ScenePath(p.locationId));rows.Add(JObject.FromObject(RoaCascadeTrunkBurial.ApplyToLocation(Object.FindFirstObjectByType<RoaUnityLocationScene>(),p)));}
                    File.WriteAllText(Work+"/trunks.json",new JObject{["status"]="PASS",["catalogSHA256"]=catalogHash,["results"]=rows}.ToString());RoaCascadeTrunkBurial.Reset();
                }
                else if(action=="review")Review();
                else if(action=="photos")
                {
                    foreach(string id in new[]{"z_10_02","z_11_13"}){var p=RoaSectorSurface.AllProfiles.Single(p=>p.zoneId==id);EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.ScenePath(p.locationId));CaptureLocal(Object.FindFirstObjectByType<RoaUnityLocationScene>(),p);}
                    EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.WorldMapScenePath);var map=Object.FindFirstObjectByType<RoaUnityGlobalMapScene>();
                    string[] ids={"z_10_12","z_10_13","z_11_12","z_11_13"};var views=map.GetComponentsInChildren<RoaWorldMapSectorAppearance>(true).Where(a=>ids.Contains(a.name.Replace("_LocalAppearance",""))).ToArray();var grounds=views.SelectMany(a=>a.GetComponentsInChildren<Renderer>(true)).Where(r=>r.name.StartsWith("WorldSectorGround_")).ToArray();Bounds bounds=grounds.First().bounds;foreach(var r in grounds)bounds.Encapsulate(r.bounds);
                    foreach(bool mobile in new[]{false,true}){foreach(var a in views)a.SetMobile(mobile);Capture(bounds.center,Mathf.Max(bounds.size.z*.65f,bounds.size.x*.35f),"after-lake",mobile,true);}
                    File.WriteAllText(Work+"/photos.json","{\"status\":\"PASS\"}");
                }
                else if(action=="world")
                {
                    string old=Environment.GetEnvironmentVariable("ROA_WORLD_SECTOR_IDS"),saved=Environment.GetEnvironmentVariable("ROA_REQUIRE_SAVED_SURFACES");
                    try{Environment.SetEnvironmentVariable("ROA_WORLD_SECTOR_IDS",string.Join(",",Selected()));Environment.SetEnvironmentVariable("ROA_REQUIRE_SAVED_SURFACES","1");RoaWorldSurfaceBaker.Run(false);}
                    finally{Environment.SetEnvironmentVariable("ROA_WORLD_SECTOR_IDS",old);Environment.SetEnvironmentVariable("ROA_REQUIRE_SAVED_SURFACES",saved);}
                    File.WriteAllText(Work+"/world.json","{\"status\":\"PASS\"}");
                }
                else throw new InvalidOperationException("Unknown Cascade action "+action);
            }
            catch(Exception error){File.WriteAllText(Work+"/error.txt",error.ToString());Debug.LogException(error);}
            finally{EditorSceneManager.RestoreSceneManagerSetup(setup);}
        }
        internal static string[] Selected()=>new[]{"z_10_02","z_10_03","z_10_04","z_11_04","z_11_05","z_11_06","z_10_07","z_11_07","z_10_08","z_10_09","z_10_11","z_10_12","z_10_13","z_10_14","z_11_10","z_11_11","z_11_12","z_11_13"};
        internal static void Load()
        {
            RoaSectorSurface.ReloadAuthoredCatalog();foreach(string name in new[]{"WaterIndexes","RailIndexes","BoundaryNeighbours"})(typeof(RoaSectorSurface).GetField(name,BindingFlags.Static|BindingFlags.NonPublic)?.GetValue(null)as System.Collections.IDictionary)?.Clear();
            EditorUtility.UnloadUnusedAssetsImmediate();GC.Collect();GC.WaitForPendingFinalizers();GC.Collect();
            RoaRuntimeSectorCatalogBuild.PreparePlayCatalog();var catalog=new RoaRuntimeSectorCatalog();var ids=new HashSet<string>(Selected());var targets=catalog.Headers.Where(p=>ids.Contains(p.zoneId)).ToArray();
            var closure=new HashSet<string>(catalog.Headers.Where(p=>targets.Any(t=>Math.Abs(t.mapMinX-p.mapMinX)<=t.mapSpan&&Math.Abs(t.mapMinY-p.mapMinY)<=t.mapSpan)).Select(p=>p.locationId));
            typeof(RoaSectorSurface).GetField("_profiles",BindingFlags.Static|BindingFlags.NonPublic).SetValue(null,catalog.Headers.ToDictionary(p=>p.locationId,p=>closure.Contains(p.locationId)?catalog.Find(p.locationId):p));
        }
        static void Need(bool ok,string message){if(!ok)throw new InvalidOperationException(message);}
        sealed class Cut{public string id,side;public Vector3[] segments;}
        static void Review()
        {
            var cuts=new List<Cut>();var audits=new JArray();int risers=0;
            string[] owners={"z_10_02","z_10_03","z_11_10","z_11_11","z_11_12","z_11_13"};
            foreach(string id in owners)
            {
                var p=RoaSectorSurface.AllProfiles.Single(p=>p.zoneId==id);EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.ScenePath(p.locationId));var local=Object.FindFirstObjectByType<RoaUnityLocationScene>();
                var host=local.GetComponentsInChildren<Transform>(true).Single(t=>t.name=="CascadeTrunks_AUTHORED");var filter=host.Find("BuriedProcessTrunks").GetComponent<MeshFilter>();Need(AssetDatabase.Contains(filter.sharedMesh),"Missing saved trunk "+id);
                var ground=local.GroundRenderer.GetComponent<MeshCollider>();var vertices=filter.sharedMesh.vertices.Select(filter.transform.TransformPoint).ToArray();float min=float.PositiveInfinity;
                foreach(var v in vertices){var b=ground.bounds;float x=Mathf.Clamp(v.x,b.min.x+.001f,b.max.x-.001f),z=Mathf.Clamp(v.z,b.min.z+.001f,b.max.z-.001f);Need(ground.Raycast(new Ray(new Vector3(x,b.max.y+5,z),Vector3.down),out var hit,b.size.y+15),"Saved floor ray miss "+id);min=Mathf.Min(min,hit.point.y-v.y);}
                Need(min>=1.1999f,"Saved pipe uncovered "+id);var audit=(JObject)((JArray)JObject.Parse(File.ReadAllText(Work+"/trunks.json"))["results"]).Single(r=>(string)r["zoneId"]==id);
                foreach(string name in audit["disabledOriginals"].Values<string>())
                {
                    var original=local.GetComponentsInChildren<MeshRenderer>(true).Single(r=>r.name==name&&r.transform.parent?.name=="SectorSurface_AUTHORED");Need(!original.enabled&&!original.GetComponents<Collider>().Any(c=>c.enabled),"Old trunk survives "+id+"/"+name);
                    foreach(var stand in local.GetComponentsInChildren<Transform>(true).Where(t=>t.name=="PipeSupport_"+name.Substring("Pipeline_".Length)))Need(!stand.GetComponents<Renderer>().Any(r=>r.enabled)&&!stand.GetComponents<Collider>().Any(c=>c.enabled),"Old support survives "+id);
                }
                foreach(JObject terminal in audit["terminalRisers"])
                {
                    var stub=host.Find("CascadeTerminalRiser_"+((string)terminal["id"]).Replace('/','_'));Need(stub!=null&&stub.GetComponent<Collider>().enabled,"Terminal missing "+id);
                    var lower=terminal["lower"].Values<float>().ToArray();var upper=terminal["upper"].Values<float>().ToArray();var b=stub.GetComponent<Renderer>().bounds;
                    Need(Vector3.Distance(b.center,new Vector3((lower[0]+upper[0])/2,(lower[1]+upper[1])/2,(lower[2]+upper[2])/2))<.001f&&Mathf.Abs(b.min.y-lower[1])<.001f&&Mathf.Abs(b.max.y-upper[1])<.001f,"Terminal disconnected "+id);risers++;
                }
                Vector3 Common(Vector3 v)=>new Vector3((p.mapMinX+(v.x/p.width+.5f)*p.mapSpan)*.1f,p.datum+v.y/p.gain,-(p.mapMinY+(.5f-v.z/p.depth)*p.mapSpan)*.1f);
                var triangles=filter.sharedMesh.triangles;
                foreach(var side in new[]{("west",0,-160f),("east",0,160f),("south",2,-160f),("north",2,160f)})
                {
                    var points=new List<Vector3>();for(int i=0;i<triangles.Length;i+=3){var at=new[]{vertices[triangles[i]],vertices[triangles[i+1]],vertices[triangles[i+2]]}.Where(v=>Mathf.Abs(v[side.Item2]-side.Item3)<.00015f).ToArray();if(at.Length==2&&Vector3.Distance(at[0],at[1])>1e-7f){points.Add(Common(at[0]));points.Add(Common(at[1]));}}
                    if(points.Count>0)cuts.Add(new Cut{id=id,side=side.Item1,segments=points.ToArray()});
                }
                audits.Add(new JObject{["zoneId"]=id,["reloadedSavedMesh"]=true,["minimumCoverMetres"]=min,["nativeRays"]=vertices.Length});
                if(id=="z_11_11"||id=="z_10_02")CaptureLocal(local,p);
            }
            Need(risers==4,"Expected four actual terminal risers");
            var pairs=new[]{new[]{"z_10_02","south","z_10_03","north"},new[]{"z_11_10","south","z_11_11","north"},new[]{"z_11_11","south","z_11_12","north"},new[]{"z_11_12","south","z_11_13","north"}};var seams=new JArray();
            double Gap(Cut a,Cut b)=>a.segments.Max(q=>Enumerable.Range(0,b.segments.Length/2).Min(i=>{var x=b.segments[i*2];var d=b.segments[i*2+1]-x;return(double)Vector3.Distance(q,x+d*Mathf.Clamp01(Vector3.Dot(q-x,d)/Mathf.Max(d.sqrMagnitude,1e-20f)));}));
            foreach(var pair in pairs){var a=cuts.Single(c=>c.id==pair[0]&&c.side==pair[1]);var b=cuts.Single(c=>c.id==pair[2]&&c.side==pair[3]);double gap=Math.Max(Gap(a,b),Gap(b,a))*160;Need(gap<=.0015,"Saved trunk cut mismatch "+pair[0]+"/"+pair[2]+": "+gap);seams.Add(new JObject{["a"]=pair[0],["b"]=pair[2],["gapMetres"]=gap});}
            EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.WorldMapScenePath);var map=Object.FindFirstObjectByType<RoaUnityGlobalMapScene>();
            var appearances=map.GetComponentsInChildren<RoaWorldMapSectorAppearance>(true).Where(a=>Selected().Contains(a.name.Replace("_LocalAppearance",""))).ToArray();
            var targets=appearances.SelectMany(a=>a.GetComponentsInChildren<Renderer>(true)).Where(r=>r.name.StartsWith("WorldSectorGround_")).ToArray();Bounds bounds=targets.First().bounds;foreach(var r in targets)bounds.Encapsulate(r.bounds);
            foreach(bool mobile in new[]{false,true}){foreach(var a in appearances)a.SetMobile(mobile);Capture(bounds.center,Mathf.Max(bounds.size.z*.65f,bounds.size.x*.35f),"after-world",mobile,true);}
            File.WriteAllText(Work+"/review.json",new JObject{["status"]="PASS",["reloadedOwners"]=audits,["terminalRisers"]=risers,["actualSavedSeams"]=seams,["desktopAndMobile"]=true}.ToString());
        }
        static void CaptureLocal(RoaUnityLocationScene local,RoaSectorSurface.Profile p)
        {
            var existingLights=Object.FindObjectsByType<Light>(FindObjectsInactive.Include,FindObjectsSortMode.None).Select(l=>(light:l,enabled:l.enabled)).ToArray();foreach(var entry in existingLights)entry.light.enabled=false;
            var light=new GameObject("Cascade review daylight").AddComponent<Light>();light.type=LightType.Directional;light.intensity=.85f;light.transform.rotation=Quaternion.Euler(48,-35,0);
            bool fog=RenderSettings.fog;var mode=RenderSettings.ambientMode;var ambient=RenderSettings.ambientLight;var probe=RenderSettings.ambientProbe;
            try
            {
                RenderSettings.fog=false;RenderSettings.ambientMode=UnityEngine.Rendering.AmbientMode.Flat;RenderSettings.ambientLight=new Color(.22f,.24f,.26f);var sh=new UnityEngine.Rendering.SphericalHarmonicsL2();sh.AddAmbientLight(RenderSettings.ambientLight);RenderSettings.ambientProbe=sh;
                var painter=new GameObject("Native gameplay terrain").AddComponent<RoaLocalTerrain>();painter.InitializeAuthoredSurface(Newtonsoft.Json.JsonConvert.DeserializeObject<LocationDefinition>(File.ReadAllText(Path.GetFullPath(Application.dataPath+"/../../data/zones/authored/"+p.zoneId+".json"))),null,local.GroundRenderer);
                var center=local.GroundRenderer.bounds.center;foreach(bool mobile in new[]{false,true})Capture(center,150,"after-local-"+p.zoneId,mobile,false);
                var riser=local.GetComponentsInChildren<Transform>(true).FirstOrDefault(t=>t.name.StartsWith("CascadeTerminalRiser_",StringComparison.Ordinal));
                if(riser!=null)foreach(bool mobile in new[]{false,true})Capture(riser.position+Vector3.up*2,18,"after-terminal-"+p.zoneId,mobile,false);
            }
            finally{Object.DestroyImmediate(light.gameObject);foreach(var entry in existingLights)if(entry.light!=null)entry.light.enabled=entry.enabled;RenderSettings.fog=fog;RenderSettings.ambientMode=mode;RenderSettings.ambientLight=ambient;RenderSettings.ambientProbe=probe;}
        }
        static void Capture(Vector3 focus,float size,string name,bool mobile,bool map)
        {
            var owner=new GameObject("Cascade native review camera");var camera=owner.AddComponent<Camera>();camera.enabled=false;camera.orthographic=true;camera.orthographicSize=size;camera.nearClipPlane=.001f;camera.farClipPlane=3000;camera.transform.position=focus+new Vector3(size*.25f,size*2.5f,-size*.8f);camera.transform.LookAt(focus);if(map)camera.cullingMask=1<<RoaWorldMap3D.MapLayer;
            try{KromkaSceneShot.Capture(camera,Work+"/"+name+"-"+(mobile?"mobile":"desktop")+".png",mobile?844:1280,mobile?390:720);}finally{Object.DestroyImmediate(owner);}
        }
    }
}
#endif
