#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using Kromka;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object=UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    [InitializeOnLoad]
    public static class RoaLairPlacementProbe
    {
        const string Pending="RoaLairPlacementProbe.Pending";
        static RoaLairPlacementProbe(){EditorApplication.playModeStateChanged+=s=>{if(s==PlayModeStateChange.EnteredPlayMode&&SessionState.GetBool(Pending,false)){SessionState.SetBool(Pending,false);Capture();}};}
        public static void CheckGroundCover()
        {
            try
            {
                var flags=System.Reflection.BindingFlags.Static|System.Reflection.BindingFlags.NonPublic;
                var collect=typeof(RoaZoneGroundCover).GetMethod("CollectBlockers",flags);
                var blocked=typeof(RoaZoneGroundCover).GetMethod("Blocked",flags);
                var definition=JObject.Parse("{\"map\":{\"width\":320,\"depth\":320},\"grid\":{\"step\":2},\"alifeLairs\":[{\"speciesId\":\"dustling_brood\",\"x\":9.9,\"z\":9.9}]}").ToObject<LocationDefinition>();
                object cells=collect.Invoke(null,new object[]{definition});
                var row=RoaLairModels.Find("dustling_brood");var min=(JArray)row["bounds"]["min"];var max=(JArray)row["bounds"]["max"];
                float radius=Mathf.Sqrt(Mathf.Pow(Mathf.Max(Mathf.Abs(min[0].Value<float>()),Mathf.Abs(max[0].Value<float>())),2)+Mathf.Pow(Mathf.Max(Mathf.Abs(min[2].Value<float>()),Mathf.Abs(max[2].Value<float>())),2))+1;
                foreach(var direction in new[]{Vector2.right,Vector2.left,Vector2.up,Vector2.down})
                {
                    if(!(bool)blocked.Invoke(null,new object[]{cells,new Vector2(9.9f,9.9f)+direction*(radius-.1f)}))throw new InvalidOperationException("Ground cover crossed the far edge of a native lair");
                    if((bool)blocked.Invoke(null,new object[]{cells,new Vector2(9.9f,9.9f)+direction*(radius+.1f)}))throw new InvalidOperationException("Ground cover reservation exceeds the authored footprint");
                }
                Debug.Log("[LAIR COVER] PASS four far edges across spatial buckets and outside boundary");EditorApplication.Exit(0);
            }
            catch(Exception error){Debug.LogException(error);EditorApplication.Exit(1);}
        }
        public static void Run()
        {
            if(!string.IsNullOrEmpty(Environment.GetEnvironmentVariable(RoaLairPlacementIsolatedCapture.RequestEnvironment))){RoaLairPlacementIsolatedCapture.Run();return;}
            if(!Application.isBatchMode)throw new InvalidOperationException("Use an owned batch editor");
            string repo=Path.GetFullPath(Path.Combine(Application.dataPath,"../.."));
            foreach(string id in new[]{"geckoCanyon","radscorpionNest"})
                if(((JArray)JObject.Parse(File.ReadAllText(Path.Combine(repo,"data/locations/"+id+".json")))["objects"]).OfType<JObject>().Any(o=>o["id"]?.ToString()==id+"-main-nest"))
                    RoaRoomAppearanceBaker.Bake(repo,JObject.Parse(File.ReadAllText(Path.Combine(repo,"data/kromka/room-appearance-layouts/"+id+".json"))));
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene,NewSceneMode.Single);
            SessionState.SetBool(Pending,true);EditorApplication.isPlaying=true;
        }
        static async void Capture()
        {
            string repo=Path.GetFullPath(Path.Combine(Application.dataPath,"../..")),output=Path.Combine(repo,"art/models/lair-review/placement");
            Directory.CreateDirectory(output);var result=new JObject{["status"]="RUNNING",["mode"]="Unity Play Mode, saved scenes and authored terrain",["cases"]=new JArray()};
            try
            {
                var anchors=(JArray)JObject.Parse(File.ReadAllText(Path.Combine(repo,"data/kromka/open-world-alife.json")))["lairAnchors"];
                var selected=JArray.Parse(File.ReadAllText(Path.Combine(output,"selection.json"))).Values<string>().ToArray();
                foreach(string siteId in selected)
                {
                    JObject site=anchors.OfType<JObject>().Single(a=>a["id"]?.ToString()==siteId);string zone=site["locationId"].Value<string>();
                    var scene=EditorSceneManager.LoadSceneInPlayMode(KromkaLocationSceneCatalog.ScenePath(zone),new LoadSceneParameters(LoadSceneMode.Single));
                    await Awaitable.NextFrameAsync();
                    var location=Object.FindFirstObjectByType<RoaUnityLocationScene>();if(location?.GroundRenderer==null)throw new InvalidOperationException("Missing terrain "+zone);
                    string file=Path.Combine(repo,zone.StartsWith("z_")?"data/zones/authored/"+zone+".json":"data/locations/"+zone+".json");
                    JObject json=JObject.Parse(File.ReadAllText(file));
                    json["alifeLairs"]=new JArray(anchors.OfType<JObject>().Where(a=>a["locationId"]?.ToString()==zone&&a["enabled"]?.Value<bool>()!=false).Select(a=>a.DeepClone()));
                    if(json["zone"]!=null)json["zone"]["lairs"]=json["alifeLairs"].DeepClone();
                    var definition=json.ToObject<LocationDefinition>();
                    var painter=new GameObject("Placement terrain").AddComponent<RoaLocalTerrain>();painter.InitializeAuthoredSurface(definition,null,location.GroundRenderer);
                    if(RoaZoneLairDressing.Build(definition,location.transform)<1)throw new InvalidOperationException("No lairs built "+zone);
                    await Awaitable.NextFrameAsync();Physics.SyncTransforms();
                    var root=location.transform.GetComponentsInChildren<RoaLairSiteState>().Single(s=>s.name.EndsWith(siteId,StringComparison.Ordinal));
                    float x=site["x"].Value<float>(),z=site["z"].Value<float>();
                    if((root.transform.position-RoaCoords.ToUnity(x,z)).sqrMagnitude>.001f)throw new InvalidOperationException("Ground support mismatch "+siteId);
                    foreach(var c in Object.FindObjectsByType<Camera>(FindObjectsSortMode.None))c.enabled=false;
                    var cameraObject=new GameObject("Placement camera");var camera=cameraObject.AddComponent<Camera>();camera.orthographic=true;camera.nearClipPlane=.05f;camera.farClipPlane=1500;
                    camera.clearFlags=CameraClearFlags.SolidColor;camera.backgroundColor=new Color(.24f,.28f,.29f);
                    var light=new GameObject("Placement sunlight").AddComponent<Light>();light.type=LightType.Directional;light.intensity=1.25f;light.transform.rotation=Quaternion.Euler(48,-35,0);
                    Vector3 center=root.transform.position+Vector3.up;
                    foreach(var view in new[]{"context","close"})foreach(var size in new[]{new Vector2Int(1280,720),new Vector2Int(896,414)})
                    {
                        camera.orthographicSize=view=="context"?43:15;camera.transform.position=center+new Vector3(35,42,-50);camera.transform.LookAt(center);
                        Render(camera,size,Path.Combine(output,siteId+"-"+view+"-"+size.x+"x"+size.y+".png"));
                    }
                    // Exercise the same update used when a pending authoring change refills.
                    var snapshot=new JArray(((JArray)json["alifeLairs"]).OfType<JObject>().Select(a=>new JObject{["id"]=a["id"],["speciesId"]=a["speciesId"],["x"]=a["x"],["z"]=a["z"],["yawDegrees"]=a["yawDegrees"]??new JValue(RoaLairModels.Yaw(a["id"].ToString())),["active"]=true}));
                    RoaLairModelState.ApplySites(snapshot);await Awaitable.NextFrameAsync();
                    if(location.GetComponentsInChildren<RoaLairSiteState>().Count()!=snapshot.Count)throw new InvalidOperationException("Duplicate or missing lairs after snapshot "+zone);
                    int cleared=root.ClearedDecorations;
                    if(new[]{"lair_z_13_03_0","lair_z_08_14_0","lair_z_11_13_0","lair_z_10_04_0"}.Contains(siteId)&&cleared<1)throw new InvalidOperationException("Overlapping decorative scatter was not cleared "+siteId);
                    var moving=(JObject)snapshot.OfType<JObject>().Single(a=>a["id"]?.ToString()==siteId);moving["x"]=x+2;moving["speciesId"]=site["speciesId"]?.ToString()=="gari_pack"?"lantern_herd":"gari_pack";moving["yawDegrees"]=90;
                    RoaLairModelState.ApplySites(snapshot);await Awaitable.NextFrameAsync();
                    var replacement=location.GetComponentsInChildren<RoaLairSiteState>().Single(s=>s.name.EndsWith(siteId,StringComparison.Ordinal));
                    if(Mathf.Abs(replacement.transform.position.x-x-2)>.001f||Mathf.Abs(Mathf.DeltaAngle(replacement.transform.eulerAngles.y,90))>.001f||!replacement.name.Contains(moving["speciesId"].ToString()))throw new InvalidOperationException("Atomic placement update failed "+siteId);
                    ((JArray)result["cases"]).Add(new JObject{["id"]=siteId,["locationId"]=zone,["speciesId"]=site["speciesId"],["x"]=x,["z"]=z,["clearedDecorations"]=cleared,["relocationSnapshot"]=true,["status"]="PASS"});
                }
                result["status"]="PASS";Debug.Log("[LAIR PLACEMENT] PASS saved terrain, supported lairs, authoritative snapshot and desktop/mobile landscape");
            }
            catch(Exception error){result["status"]="FAIL";result["error"]=error.ToString();Debug.LogException(error);}
            finally{File.WriteAllText(Path.Combine(output,"unity.json"),result.ToString());EditorApplication.isPlaying=false;EditorApplication.delayCall+=()=>EditorApplication.Exit(result["status"].ToString()=="PASS"?0:1);}
        }
        static void Render(Camera camera,Vector2Int size,string file)
        {
            var target=new RenderTexture(size.x,size.y,24);var image=new Texture2D(size.x,size.y,TextureFormat.RGB24,false);var previous=RenderTexture.active;
            try{camera.targetTexture=target;camera.Render();RenderTexture.active=target;image.ReadPixels(new Rect(0,0,size.x,size.y),0,0);image.Apply();File.WriteAllBytes(file,image.EncodeToPNG());}
            finally{camera.targetTexture=null;RenderTexture.active=previous;Object.Destroy(target);Object.Destroy(image);}
        }
    }
}
#endif
