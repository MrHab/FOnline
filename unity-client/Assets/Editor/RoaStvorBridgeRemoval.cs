#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Reflection;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Kromka;
using RealmOfAshes.World;
using RealmOfAshes.Game;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object=UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    public static class RoaStvorBridgeRemoval
    {
        static readonly string[] Locations={"sluiceCity","z_07_13","z_09_13","z_08_14"};
        static readonly string[] Bridges={"stvor_command_dam_approach","stvor_south_service_approach","stvor_east_service_approach"};
        static readonly string[] PlayEnv={"ROA_UNITY_AUTOMATION","ROA_UNITY_BASE_URL","ROA_UNITY_LOGIN","ROA_UNITY_PASSWORD"};
        static string[] oldPlayEnv;static bool oldPlayOptions;static EnterPlayModeOptions oldPlayMode;static SceneAsset oldPlayStart;
        static string Folder=>Path.GetFullPath("Library/StvorBridgeRemoval");
        static bool Retired(Transform t)=>Bridges.Any(id=>t.name.EndsWith("_"+id,StringComparison.Ordinal));
        static string Hash(Mesh mesh,Transform from,Transform owner)
        {
            using(var memory=new MemoryStream())using(var writer=new BinaryWriter(memory))
            using(var sha=SHA256.Create())
            {
                foreach(var v in mesh.vertices){Vector3 p=owner.InverseTransformPoint(from.TransformPoint(v));writer.Write(p.x);writer.Write(p.y);writer.Write(p.z);}
                foreach(int i in mesh.triangles)writer.Write(i);writer.Flush();
                return BitConverter.ToString(sha.ComputeHash(memory.ToArray())).Replace("-","").ToLowerInvariant();
            }
        }
        static void Need(bool ok,string message){if(!ok)throw new InvalidOperationException(message);}
        static void Restore(SceneSetup[] setup)
        {if(setup.Any(s=>s.isLoaded)&&setup.Count(s=>s.isActive)==1)EditorSceneManager.RestoreSceneManagerSetup(setup);else EditorSceneManager.NewScene(NewSceneSetup.EmptyScene,NewSceneMode.Single);}
        static void Idle()
        {
            Need(!EditorApplication.isPlayingOrWillChangePlaymode,"Exit Play before bridge authoring");
            for(int i=0;i<SceneManager.sceneCount;i++)Need(!SceneManager.GetSceneAt(i).isDirty,"Save open scene changes first");
            Directory.CreateDirectory(Folder);
        }
        static string SourceHash()
        {
            using(var file=File.OpenText(Path.GetFullPath("../data/kromka/sector-surfaces.json")))using(var reader=new JsonTextReader(file))
            {while(reader.Read())if(reader.TokenType==JsonToken.PropertyName&&(string)reader.Value=="sourceHash"){reader.Read();return (string)reader.Value;}}
            throw new InvalidOperationException("Missing current catalogue epoch");
        }
        public static void Survey()
        {
            var report=new JObject();var setup=EditorSceneManager.GetSceneManagerSetup();
            try
            {
                Idle();string epoch=SourceHash();var rows=new JArray();
                foreach(string id in Locations)
                {
                    EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.ScenePath(id));
                    var location=Object.FindFirstObjectByType<RoaUnityLocationScene>();
                    Need(location!=null&&location.GroundRenderer!=null,"Missing saved scene ground "+id);
                    var filter=location.GroundRenderer.GetComponent<MeshFilter>();var mesh=filter.sharedMesh;
                    Need(mesh!=null&&mesh.isReadable,"Unreadable saved ground "+id);
                    var packet=new JObject{["schema"]="roa.stvorBridgeRemovalGroundPacket.v1",["zoneId"]=id=="sluiceCity"?"z_08_13":id,["locationId"]=id,["sourceHash"]=epoch,
                        ["groundSHA256"]=Hash(mesh,filter.transform,location.transform),["meshes"]=new JArray(new JObject{["name"]=filter.name,
                            ["vertices"]=new JArray(mesh.vertices.Select(v=>{var p=location.transform.InverseTransformPoint(filter.transform.TransformPoint(v));return new JArray(p.x,p.y,p.z);})),["indices"]=new JArray(mesh.triangles)})};
                    File.WriteAllText(Folder+"/"+id+".json",packet.ToString(Formatting.None));
                    rows.Add(new JObject{["locationId"]=id,["groundSHA256"]=packet["groundSHA256"],["bridgeObjects"]=new JArray(location.GetComponentsInChildren<Transform>(true).Where(Retired).Select(t=>t.name))});
                    if(id=="sluiceCity")Capture(location.transform,new Vector3(0,0,0),"before",false,100);
                }
                report["passed"]=true;report["scenes"]=rows;
            }
            catch(Exception e){report["passed"]=false;report["error"]=e.ToString();Debug.LogException(e);}
            finally{File.WriteAllText(Folder+"/survey-result.json",report.ToString());Restore(setup);if(Application.isBatchMode)EditorApplication.Exit(report.Value<bool>("passed")?0:1);}
        }
        public static void Apply()
        {
            var report=new JObject();var setup=EditorSceneManager.GetSceneManagerSetup();
            string world=Environment.GetEnvironmentVariable("ROA_WORLD_SECTOR_IDS");
            string sectors=Environment.GetEnvironmentVariable("ROA_SECTOR_IDS");
            try
            {
                Idle();RoaSectorSurface.ReloadAuthoredCatalog();var rows=new JArray();
                var originalCounts=new Dictionary<string,int>();
                foreach(string id in Locations)
                {
                    EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.ScenePath(id));
                    var saved=Object.FindFirstObjectByType<RoaUnityLocationScene>();
                    var ground=saved.GroundRenderer.GetComponent<MeshFilter>();
                    var packet=JObject.Parse(File.ReadAllText(Folder+"/"+id+".json"));
                    Need(Hash(ground.sharedMesh,ground.transform,saved.transform)==packet.Value<string>("groundSHA256"),"Saved ground changed after survey "+id);
                    originalCounts[id]=saved.GetComponentsInChildren<Transform>(true).Count(Retired);
                }
                // Removing a deck also changes its native soil contribution.
                // These three owners have new real native lattices and patches;
                // use the normal projection/export path rather than relabel old meshes.
                Environment.SetEnvironmentVariable("ROA_SECTOR_IDS","sluiceCity,z_07_13,z_08_14");
                RoaSectorSurfaceBaker.Run(false);
                foreach(string id in Locations)
                {
                    var p=RoaSectorSurface.Find(id);Need(p!=null&&!p.bridges.Any(b=>Bridges.Contains(b.id)),"Publish bridge retirement before native edit "+id);
                    var scene=EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.ScenePath(id));
                    var location=Object.FindFirstObjectByType<RoaUnityLocationScene>();
                    var filter=location.GroundRenderer.GetComponent<MeshFilter>();var prior=JObject.Parse(File.ReadAllText(Folder+"/"+id+".json"));
                    var targets=location.GetComponentsInChildren<Transform>(true).Where(Retired).ToArray();
                    Need(id=="z_09_13"||targets.Length==0,"Normal bake retained a removed bridge "+id);
                    foreach(var target in targets)if(target!=null)Object.DestroyImmediate(target.gameObject);
                    Need(!location.GetComponentsInChildren<Transform>(true).Any(Retired),"Retired bridge remains "+id);
                    EditorSceneManager.MarkSceneDirty(scene);EditorSceneManager.SaveScene(scene);
                    EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.ScenePath(id));
                    location=Object.FindFirstObjectByType<RoaUnityLocationScene>();filter=location.GroundRenderer.GetComponent<MeshFilter>();
                    string current=Hash(filter.sharedMesh,filter.transform,location.transform);
                    if(id=="z_09_13")Need(current==prior.Value<string>("groundSHA256"),"Valley ground changed despite exact invariance proof");
                    rows.Add(new JObject{["locationId"]=id,["removedObjects"]=originalCounts[id],["groundSHA256"]=current,["groundUnchanged"]=current==prior.Value<string>("groundSHA256")});
                    if(id=="sluiceCity")foreach(bool mobile in new[]{false,true})Capture(location.transform,new Vector3(0,0,0),"after",mobile,100);
                }
                Environment.SetEnvironmentVariable("ROA_WORLD_SECTOR_IDS",string.Join(",",Locations));RoaWorldSurfaceBaker.Run(false);
                report["passed"]=true;report["scenes"]=rows;report["worldUpdated"]=true;
            }
            catch(Exception e){report["passed"]=false;report["error"]=e.ToString();Debug.LogException(e);}
            finally{Environment.SetEnvironmentVariable("ROA_WORLD_SECTOR_IDS",world);Environment.SetEnvironmentVariable("ROA_SECTOR_IDS",sectors);File.WriteAllText(Folder+"/apply-result.json",report.ToString());RoaSectorSurface.ReloadAuthoredCatalog();Restore(setup);if(Application.isBatchMode)EditorApplication.Exit(report.Value<bool>("passed")?0:1);}
        }
        public static void Verify()
        {
            var report=new JObject();var setup=EditorSceneManager.GetSceneManagerSetup();
            try
            {
                Idle();RoaSectorSurface.ReloadAuthoredCatalog();var rows=new JArray();var failures=new JArray();
                foreach(string id in Locations)
                {
                    var p=RoaSectorSurface.Find(id);EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.ScenePath(id));
                    var location=Object.FindFirstObjectByType<RoaUnityLocationScene>();
                    Need(!location.GetComponentsInChildren<Transform>(true).Any(Retired),"Retired bridge remains "+id);
                    Physics.SyncTransforms();var routes=new JArray();
                    foreach(var route in p.roads.Where(r=>r.id.StartsWith("gate_",StringComparison.Ordinal)))
                    {
                        var points=(route.points??Array.Empty<RoaSectorSurface.Point>()).Select(v=>new Vector2(v.x,v.z)).ToList();
                        if(points.Count<2)points=new List<Vector2>{new Vector2(route.a.x,route.a.z),new Vector2(route.b.x,route.b.z)};
                        points=RoaSectorWalkProbe.Trim(points.Select(v=>new RoaSectorSurface.Point{x=v.x,z=v.y}).ToArray(),p,2f);
                        foreach(bool reverse in new[]{false,true})
                        {
                            string name=route.id+(reverse?"/in":"/out");
                            try{RoaSectorWalkProbe.Walk(p,name,reverse?points.AsEnumerable().Reverse().ToList():points,0);routes.Add(name);}
                            catch(Exception e){failures.Add(new JObject{["locationId"]=id,["route"]=name,["error"]=e.Message});}
                        }
                    }
                    rows.Add(new JObject{["locationId"]=id,["walks"]=routes});
                }
                EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.WorldMapScenePath);
                Need(!Object.FindObjectsByType<Transform>(FindObjectsInactive.Include,FindObjectsSortMode.None).Any(Retired),"Retired bridge remains on the global map");
                report["worldBridgeObjectsAbsent"]=true;
                var city=Object.FindObjectsByType<Transform>(FindObjectsInactive.Include,FindObjectsSortMode.None).Single(t=>t.name=="z_08_13_LocalAppearance");
                var visible=city.GetComponentsInChildren<Renderer>(true);Need(visible.Length>0,"Missing city overview meshes");
                var bounds=visible[0].bounds;foreach(var renderer in visible.Skip(1))bounds.Encapsulate(renderer.bounds);
                Capture(city,bounds.center,"world-after",false,Mathf.Max(2,bounds.extents.magnitude*1.3f));
                report["scenes"]=rows;report["failures"]=failures;Need(failures.Count==0,"Physical route failures: "+failures.Count);
                report["passed"]=true;
            }
            catch(Exception e){report["passed"]=false;report["error"]=e.ToString();Debug.LogException(e);}
            finally{File.WriteAllText(Folder+"/verify-result.json",report.ToString());Restore(setup);if(Application.isBatchMode)EditorApplication.Exit(report.Value<bool>("passed")?0:1);}
        }
        public static void RunPlay()
        {
            Idle();Need(Application.isBatchMode,"Use a separate batch editor for this probe");
            var fixture=JObject.Parse(File.ReadAllText("Library/StvorPopulationProbe/server.json"));
            oldPlayEnv=PlayEnv.Select(Environment.GetEnvironmentVariable).ToArray();
            var values=new[]{"1",fixture.Value<string>("baseUrl"),fixture.Value<string>("login"),fixture.Value<string>("password")};
            for(int i=0;i<PlayEnv.Length;i++)Environment.SetEnvironmentVariable(PlayEnv[i],values[i]);
            oldPlayOptions=EditorSettings.enterPlayModeOptionsEnabled;oldPlayMode=EditorSettings.enterPlayModeOptions;oldPlayStart=EditorSceneManager.playModeStartScene;
            EditorSettings.enterPlayModeOptionsEnabled=true;EditorSettings.enterPlayModeOptions=EnterPlayModeOptions.DisableDomainReload;
            EditorSceneManager.playModeStartScene=AssetDatabase.LoadAssetAtPath<SceneAsset>("Assets/Scenes/Wasteland.unity");
            EditorApplication.playModeStateChanged+=PlayState;EditorApplication.EnterPlaymode();
        }
        static async Task Until(Func<bool> ready,string error)
        {float end=Time.realtimeSinceStartup+180;while(!ready()){Need(Time.realtimeSinceStartup<end,error);await Task.Delay(100);}}
        static async void PlayState(PlayModeStateChange state)
        {
            if(state!=PlayModeStateChange.EnteredPlayMode)return;EditorApplication.playModeStateChanged-=PlayState;
            var report=new JObject();int code=1;
            try
            {
                await Until(()=>{RoaGameBootstrap.Active?.WorldOverview?.StopAllCoroutines();return RoaGameBootstrap.Active?.InGame==true&&!RoaGameBootstrap.Active.LoadingVisible;},"Native city login did not complete");
                var game=RoaGameBootstrap.Active;game.MenuOpenTutorial(false);game.MenuOpenGameMenu(false);
                Need(!Object.FindObjectsByType<Transform>(FindObjectsInactive.Include,FindObjectsSortMode.None).Any(Retired),"Removed bridge returned at runtime");
                var methods=typeof(RoaStvorPopulationProbe);const BindingFlags flags=BindingFlags.Static|BindingFlags.NonPublic;
                var capture=methods.GetMethod("Capture",flags);var approach=methods.GetMethod("Approach",flags);var shots=new JArray();report["views"]=shots;
                foreach(var gate in RoaSectorSurface.Find("sluiceCity").gates)
                {
                    if(gate.side=="north")continue;
                    var response=new TaskCompletionSource<JObject>();
                    game.Socket.EmitWithAck("qaTravel",new Dictionary<string,object>{{"to","sluiceCity"},{"x",gate.entry.x},{"z",gate.entry.z}},ack=>response.TrySetResult(ack));
                    Need(await Task.WhenAny(response.Task,Task.Delay(20000))==response.Task,"Gate positioning timeout");
                    var ack=await response.Task;Need(ack.Value<bool?>("ok")==true,"Gate positioning failed: "+ack.Value<string>("error"));
                    var start=new Vector2(ack.Value<float>("x"),ack.Value<float>("z"));
                    await Until(()=>game.InGame&&!game.LoadingVisible&&Vector2.Distance(new Vector2(game.Interaction.Player.transform.position.x,game.Interaction.Player.transform.position.z),start)<2,"Gate viewpoint not loaded");
                    await Task.Delay(350);
                    var end=start-start.normalized*2;
                    await (Task)approach.Invoke(null,new object[]{game,end});await (Task)approach.Invoke(null,new object[]{game,start});
                    game.CameraRig.SnapToTarget();
                    foreach(bool mobile in new[]{false,true})
                    {
                        string name="bridges-removed-"+gate.side+(mobile?"-mobile.png":"-desktop.png");
                        await (Task)capture.Invoke(null,new object[]{game,mobile?1280:1920,mobile?720:1080,name,mobile});
                        File.Copy("Library/StvorPopulationProbe/"+name,Folder+"/"+name,true);
                    }
                    shots.Add(new JObject{["gate"]=gate.side,["nativeRoundTrip"]=true,["mobileControlsTested"]=true});
                }
                Need(shots.Count==3,"Expected all three city bridge approaches");report["passed"]=true;code=0;
            }
            catch(Exception e){report["passed"]=false;report["error"]=e.ToString();Debug.LogException(e);}
            finally
            {
                File.WriteAllText(Folder+"/play-result.json",report.ToString());
                for(int i=0;i<PlayEnv.Length;i++)Environment.SetEnvironmentVariable(PlayEnv[i],oldPlayEnv[i]);
                EditorSettings.enterPlayModeOptionsEnabled=oldPlayOptions;EditorSettings.enterPlayModeOptions=oldPlayMode;EditorSceneManager.playModeStartScene=oldPlayStart;EditorApplication.Exit(code);
            }
        }
        static void Capture(Transform root,Vector3 focus,string stage,bool mobile,float size)
        {
            var go=new GameObject("Stvor bridge review camera");var camera=go.AddComponent<Camera>();camera.enabled=false;
            camera.transform.position=focus+new Vector3(85,120,-105)*(size/100f);camera.transform.LookAt(focus);camera.orthographic=true;camera.orthographicSize=size;camera.nearClipPlane=.01f;camera.farClipPlane=1500;
            int width=mobile?1280:1920,height=mobile?720:1080;var target=RenderTexture.GetTemporary(width,height,24);var active=RenderTexture.active;var pixels=new Texture2D(width,height,TextureFormat.RGB24,false);
            try{camera.targetTexture=target;for(int i=0;i<3;i++)camera.Render();RenderTexture.active=target;pixels.ReadPixels(new Rect(0,0,width,height),0,0);pixels.Apply();File.WriteAllBytes(Folder+"/"+stage+(mobile?"-mobile":"-desktop")+".png",pixels.EncodeToPNG());}
            finally{camera.targetTexture=null;RenderTexture.active=active;RenderTexture.ReleaseTemporary(target);Object.DestroyImmediate(pixels);Object.DestroyImmediate(go);}
        }
    }
}
#endif
