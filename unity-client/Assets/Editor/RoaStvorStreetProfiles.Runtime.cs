#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    public static partial class RoaStvorStreetProfiles
    {
        static readonly string[] EnvKeys={"ROA_UNITY_AUTOMATION","ROA_UNITY_BASE_URL","ROA_UNITY_LOGIN","ROA_UNITY_PASSWORD"};
        static string[] oldEnv; static bool oldOptions; static EnterPlayModeOptions oldMode; static SceneAsset oldStart; static JArray copies;
        static string Hash(string file) { using var sha=SHA256.Create();return BitConverter.ToString(sha.ComputeHash(File.ReadAllBytes(file))).Replace("-",""); }
        [MenuItem("Realm of Ashes/Stvor/Check street profiles in game")]
        public static void StartRuntime()
        {
            Need(!EditorApplication.isPlayingOrWillChangePlaymode,"Exit Play first");Directory.CreateDirectory(Work);
            var fixture=JObject.Parse(File.ReadAllText("Library/StvorPopulationProbe/server.json"));copies=new JArray();
            string folder=Work+"/before-play-"+DateTime.UtcNow.ToString("yyyyMMdd-HHmmss");Directory.CreateDirectory(folder);
            for(int i=0;i<SceneManager.sceneCount;i++){var scene=SceneManager.GetSceneAt(i);Need(!scene.isDirty,"Save editor changes first");string copy=folder+"/scene-"+i+".unity";Need(EditorSceneManager.SaveScene(scene,copy,true),"Cannot preserve editor scene");copies.Add(new JObject{["path"]=scene.path,["copy"]=copy,["dirty"]=false,["copyHash"]=Hash(copy),["savedHash"]=Hash(scene.path)});}
            oldEnv=EnvKeys.Select(Environment.GetEnvironmentVariable).ToArray();var values=new[]{"1",fixture.Value<string>("baseUrl"),fixture.Value<string>("login"),fixture.Value<string>("password")};for(int i=0;i<EnvKeys.Length;i++)Environment.SetEnvironmentVariable(EnvKeys[i],values[i]);
            oldOptions=EditorSettings.enterPlayModeOptionsEnabled;oldMode=EditorSettings.enterPlayModeOptions;oldStart=EditorSceneManager.playModeStartScene;
            EditorSettings.enterPlayModeOptionsEnabled=true;EditorSettings.enterPlayModeOptions=EnterPlayModeOptions.DisableDomainReload;EditorSceneManager.playModeStartScene=AssetDatabase.LoadAssetAtPath<SceneAsset>("Assets/Scenes/Wasteland.unity");
            File.WriteAllText(Work+"/runtime.json",new JObject{["status"]="STARTING"}.ToString());EditorApplication.playModeStateChanged+=RuntimeChanged;EditorApplication.EnterPlaymode();
        }
        static async void RuntimeChanged(PlayModeStateChange state)
        {
            if(state==PlayModeStateChange.EnteredEditMode){
                EditorApplication.playModeStateChanged-=RuntimeChanged; EditorSettings.enterPlayModeOptionsEnabled=oldOptions;EditorSettings.enterPlayModeOptions=oldMode;EditorSceneManager.playModeStartScene=oldStart;
                EditorApplication.delayCall+=VerifyEditorAfterReturn;return;
            }
            if(state!=PlayModeStateChange.EnteredPlayMode)return;
            var report=new JObject{["status"]="RUNNING",["copies"]=copies.DeepClone()};
            try{
                await RoaStvorPopulationProbe.Wait(()=>RoaGameBootstrap.Active?.InGame==true&&!RoaGameBootstrap.Active.LoadingVisible,"Fixture login timed out",180);
                await CheckRuntime(RoaGameBootstrap.Active,report); report["status"]="PASS_RUNTIME_RESTORE_PENDING";
            }catch(Exception e){report["status"]="FAIL";report["error"]=e.ToString();Debug.LogException(e);}
            finally{
                File.WriteAllText(Work+"/runtime.json",report.ToString());for(int i=0;i<EnvKeys.Length;i++)Environment.SetEnvironmentVariable(EnvKeys[i],oldEnv[i]);
                EditorSettings.enterPlayModeOptionsEnabled=oldOptions;EditorSettings.enterPlayModeOptions=oldMode;EditorSceneManager.playModeStartScene=oldStart;EditorApplication.isPlaying=false;
            }
        }
        static async void VerifyEditorAfterReturn()
        {
            var report=JObject.Parse(File.ReadAllText(Work+"/runtime.json"));
            try{
                // Unity restores the user's scenes after the EnteredEditMode callback.
                await RoaStvorPopulationProbe.Wait(()=>copies.OfType<JObject>().All(c=>SceneManager.GetSceneByPath(c.Value<string>("path")).isLoaded),"Editor scenes did not return",30); await Task.Delay(500);
                foreach(var c in copies.OfType<JObject>()){
                    var scene=SceneManager.GetSceneByPath(c.Value<string>("path"));string after=c.Value<string>("copy")+".after.unity";
                    Need(scene.isDirty==c.Value<bool>("dirty"),"Editor dirty state changed"); Need(EditorSceneManager.SaveScene(scene,after,true),"Cannot verify editor scene");
                    Need(Hash(after)==c.Value<string>("copyHash")&&Hash(scene.path)==c.Value<string>("savedHash"),"Editor scene content changed");
                }
                report["editorStatePreserved"]=true;if(report.Value<string>("status")=="PASS_RUNTIME_RESTORE_PENDING")report["status"]="PASS";
            }catch(Exception e){report["restorationError"]=e.ToString();Debug.LogException(e);}
            File.WriteAllText(Work+"/runtime.json",report.ToString());
        }
        [MenuItem("Realm of Ashes/Stvor/Verify street test scene restoration (copy only)")]
        public static void VerifySavedEditor()
        {
            Need(!EditorApplication.isPlayingOrWillChangePlaymode,"Wait for editor restoration");var report=JObject.Parse(File.ReadAllText(Work+"/runtime.json"));
            foreach(var c in report["copies"].OfType<JObject>()){
                var scene=SceneManager.GetSceneByPath(c.Value<string>("path"));Need(scene.isLoaded&&scene.isDirty==c.Value<bool>("dirty"),"Editor state has not returned");
                string after=c.Value<string>("copy")+".verified.unity";Need(EditorSceneManager.SaveScene(scene,after,true),"Cannot verify editor copy");Need(Hash(after)==c.Value<string>("copyHash")&&Hash(scene.path)==c.Value<string>("savedHash"),"Editor contents changed");
            }
            report.Remove("restorationError");report["editorStatePreserved"]=true;if(report.Value<string>("status")=="PASS_RUNTIME_RESTORE_PENDING")report["status"]="PASS";File.WriteAllText(Work+"/runtime.json",report.ToString());
        }
        static async Task CheckRuntime(RoaGameBootstrap game,JObject report)
        {
            game.WorldOverview?.StopAllCoroutines();game.MenuOpenTutorial(false);game.MenuOpenGameMenu(false);
            var ack=await RoaStvorPopulationProbe.Ack(game,"qaTravel",("to","sluiceCity"),("x",-6f),("z",-7f));RoaStvorPopulationProbe.Ok(ack,"Street test travel");
            await RoaStvorPopulationProbe.Wait(()=>game.InGame&&!game.LoadingVisible&&game.Loader.Current?.Id=="sluiceCity","Street location failed",90);
            var body=game.PlayerView.GetComponentInParent<RoaPlayerController>();var controller=body.GetComponent<CharacterController>();bool active=body.enabled,colliding=controller.enabled;
            var walks=new JArray();report["walks"]=walks;report["westGateApproach"]="Sidewalk to x=-64, then central carriageway z=0; saved partly closed west leaf blocks the straight sidewalk continuation (independent-blocked-west.json).";
            try{
                body.enabled=false;controller.enabled=false;Physics.SyncTransforms();var profile=RoaSectorSurface.Find("sluiceCity");
                var paths=new System.Collections.Generic.List<System.Collections.Generic.List<Vector2>>();
                var layout=JObject.Parse(File.ReadAllText("../data/kromka/stvor-infrastructure-layout.json"));
                foreach(var route in layout["pedestrianRoutes"].OfType<JObject>().Where(r=>TargetIds.Contains(r.Value<string>("id")))){
                    var segments=route["segments"] as JArray??new JArray(new JObject{["points"]=route["points"].DeepClone()});
                    foreach(var segment in segments){var points=segment["points"].Select(p=>new Vector2(p.Value<float>("x"),p.Value<float>("z"))).ToList();float total=0;for(int j=1;j<points.Count;j++)total+=Vector2.Distance(points[j-1],points[j]);float at=0;var path=new System.Collections.Generic.List<Vector2>();
                        for(int j=1;j<points.Count;j++){float d=Vector2.Distance(points[j-1],points[j]);int n=Mathf.Max(1,Mathf.CeilToInt(d/.4f));for(int k=0;k<n;k++){float s=at+d*k/n;if(s<2||s>total-2)continue;var point=Vector2.Lerp(points[j-1],points[j],k/(float)n);if(Mathf.Abs(point.x)<73&&Mathf.Abs(point.y)<73&&(route.Value<string>("id")!="stvor_infra_walk_west"||point.x>=-64))path.Add(point);}at+=d;}if(route.Value<string>("id")=="stvor_infra_walk_west"){path.Add(new Vector2(-64,0));path.Add(new Vector2(-73,0));}if(path.Count>1)paths.Add(path);
                    }
                }
                for(int i=0;i<paths.Count;i++){
                    try{
                        var result=await RoaCityInteractionProbe.WalkRoundTripAsync(profile,"street-"+i,paths[i].ToList());
                        walks.Add(new JObject{["id"]=i,["status"]="PASS",["outward"]=V(result.outward),["returned"]=V(result.returned),["outwardSteps"]=result.outwardSteps,["returnSteps"]=result.returnSteps,["maximumFootGap"]=result.maximumFootGap,["maximumUpwardStep"]=result.maximumUpwardStep});
                    }catch(Exception e){walks.Add(new JObject{["id"]=i,["status"]="FAIL",["error"]=e.ToString()});}
                    File.WriteAllText(Work+"/runtime-progress.json",report.ToString());
                }
            }finally{body.enabled=active;controller.enabled=colliding;}
            var photos=new JArray();report["photos"]=photos;
            foreach(var view in new[]{new Vector2(-13,-51),new Vector2(-1,21),new Vector2(23,45),new Vector2(-4,-7)}){
                var rig=game.CameraRig;var previous=rig.Target;float distance=rig.Distance,yaw=rig.YawDeg,pitch=rig.PitchDeg;var focus=new GameObject("Street review camera focus");
                try{focus.transform.position=new Vector3(view.x,RoaZoneReliefProjection.GroundHeightAt(view.x,view.y),view.y);rig.Target=focus.transform;rig.PitchDeg=55;rig.YawDeg=30;rig.SetDistance(25,false);rig.SnapToTarget();await Task.Delay(250);
                    foreach(bool mobile in new[]{false,true}){string name="street-"+view.x+"-"+view.y+(mobile?"-mobile.png":"-desktop.png");await RoaStvorPopulationProbe.Capture(game,mobile?1280:1920,mobile?720:1080,name,mobile,Work);photos.Add(name);}
                }finally{rig.Target=previous;rig.YawDeg=yaw;rig.PitchDeg=pitch;rig.SetDistance(distance,false);rig.SnapToTarget();Object.Destroy(focus);}
            }
            Need(walks.All(w=>w.Value<string>("status")=="PASS"),"A street walk failed; see individual walk evidence");
        }
    }
}
#endif
