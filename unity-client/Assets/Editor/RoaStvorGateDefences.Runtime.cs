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
    public static partial class RoaStvorGateDefences
    {
        static readonly string[] EnvKeys={"ROA_UNITY_AUTOMATION","ROA_UNITY_BASE_URL","ROA_UNITY_LOGIN","ROA_UNITY_PASSWORD"};
        static string[] oldEnv; static bool oldOptions; static EnterPlayModeOptions oldMode; static SceneAsset oldStart; static JArray copies;
        static bool westPhotosOnly;
        static string Hash(string file) { using var sha=SHA256.Create();return BitConverter.ToString(sha.ComputeHash(File.ReadAllBytes(file))).Replace("-",""); }
        [MenuItem("Realm of Ashes/Stvor/Check gate defences in game (preserve scene)")]
        public static void StartRuntime() => StartCore(false);
        [MenuItem("Realm of Ashes/Stvor/Retake west gate photos only")]
        public static void RetakeWest() => StartCore(true);
        static void StartCore(bool westOnly)
        {
            Need(!EditorApplication.isPlayingOrWillChangePlaymode,"Exit Play first"); Directory.CreateDirectory(Work);
            westPhotosOnly=westOnly;
            if(westOnly){var prior=JObject.Parse(File.ReadAllText(Work+"/runtime.json"));Need(prior["walks"]?.Count()==4&&prior["error"]==null,"Passing gate walks required");Need(Hash(ScenePath)==prior["copies"][0].Value<string>("savedHash"),"Gate geometry changed since passing walks");File.WriteAllText(Work+"/walk-evidence.json",prior.ToString());}
            var fixture=JObject.Parse(File.ReadAllText("Library/StvorPopulationProbe/server.json")); copies=new JArray();
            string folder=Work+"/before-play-"+DateTime.UtcNow.ToString("yyyyMMdd-HHmmss"); Directory.CreateDirectory(folder);
            for(int i=0;i<SceneManager.sceneCount;i++){
                var scene=SceneManager.GetSceneAt(i);Need(!string.IsNullOrEmpty(scene.path),"Untitled scene cannot be restored");string copy=folder+"/scene-"+i+".unity";
                Need(EditorSceneManager.SaveScene(scene,copy,true),"Cannot preserve editor scene");copies.Add(new JObject{["path"]=scene.path,["copy"]=copy,["dirty"]=scene.isDirty,["copyHash"]=Hash(copy),["savedHash"]=Hash(scene.path)});
            }
            oldEnv=EnvKeys.Select(Environment.GetEnvironmentVariable).ToArray();var values=new[]{"1",fixture.Value<string>("baseUrl"),fixture.Value<string>("login"),fixture.Value<string>("password")}; for(int i=0;i<EnvKeys.Length;i++)Environment.SetEnvironmentVariable(EnvKeys[i],values[i]);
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
            if(westPhotosOnly){var prior=JObject.Parse(File.ReadAllText(Work+"/walk-evidence.json"));report["walks"]=prior["walks"].DeepClone();report["photos"]=prior["photos"].DeepClone();report["walkEvidence"]=Work+"/walk-evidence.json";}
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
        [MenuItem("Realm of Ashes/Stvor/Verify gate test scene restoration (copy only)")]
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
            var body=game.PlayerView.GetComponentInParent<RoaPlayerController>();var controller=body.GetComponent<CharacterController>();bool active=body.enabled,colliding=controller.enabled;
            var walks=westPhotosOnly?(JArray)report["walks"]:new JArray();report["walks"]=walks;
            try{
                body.enabled=false;controller.enabled=false;var profile=RoaSectorSurface.Find("sluiceCity");
                if(!westPhotosOnly){
                    var location=Object.FindObjectsByType<RoaUnityLocationScene>(FindObjectsInactive.Exclude,FindObjectsSortMode.None).Single(l=>l.LocationId=="sluiceCity");var filter=location.GroundRenderer.GetComponent<MeshFilter>();var surface=new RoaMeshSurfaceHeight(filter.sharedMesh.vertices.Select(filter.transform.TransformPoint).ToArray(),filter.sharedMesh.triangles);var barriers=new JArray();Physics.SyncTransforms();
                    foreach(var savedGate in JObject.Parse(File.ReadAllText(Work+"/saved.json"))["gates"].OfType<JObject>())foreach(var leaf in savedGate["leaves"].OfType<JObject>())foreach(float t in new[]{.2f,.5f,.8f}){
                        var a=leaf["leafStart"];var b=leaf["leafEnd"];float x=Mathf.Lerp(a.Value<float>("x"),b.Value<float>("x"),t),z=Mathf.Lerp(a.Value<float>("z"),b.Value<float>("z"),t);Need(surface.TryHeight(x,z,out float floor),"Gate foot has no actual saved ground");string id=Prefix+savedGate.Value<string>("direction")+"_gate";var feet=new Vector3(x,floor,z);
                        var hits=Physics.OverlapCapsule(feet+Vector3.up*.45f,feet+Vector3.up*1.35f,.4f,~0,QueryTriggerInteraction.Ignore);Need(hits.Any(c=>c.GetComponentInParent<Kromka.Authoring.KromkaPlacedObjectAuthoring>()?.StableObjectId==id),"Walking capsule passes below leaf: "+id+"/"+t);barriers.Add(new JObject{["gate"]=id,["side"]=leaf.Value<float>("side"),["t"]=t,["groundY"]=floor,["standingCapsuleBlocked"]=true});
                    }report["leafBodyBarriers"]=barriers;
                }
                foreach(var gate in Layout()["gates"].OfType<JObject>().Where(g=>!westPhotosOnly)){
                    string direction=gate.Value<string>("direction");var c=Center(gate);var inward=Inward(direction);
                    // Cities have a pre-existing closed boundary at the edge;
                    // players use the authored gate portals. Walk the playable
                    // approach, rather than spawning beyond that boundary.
                    var a=c+inward*1.5f;var b=c+inward*12;
                    var path=new[]{new Vector2(a.x,a.z),new Vector2(b.x,b.z)}.ToList();var result=await RoaCityInteractionProbe.WalkRoundTripAsync(profile,direction+"-gate",path);
                    walks.Add(new JObject{["direction"]=direction,["outward"]=V(result.outward),["returned"]=V(result.returned),["outwardSteps"]=result.outwardSteps,["returnSteps"]=result.returnSteps,["maximumFootGap"]=result.maximumFootGap,["maximumUpwardStep"]=result.maximumUpwardStep});
                    File.WriteAllText(Work+"/runtime-progress.json",report.ToString());
                }
            }finally{body.enabled=active;controller.enabled=colliding;}
            var photos=westPhotosOnly?(JArray)report["photos"]:new JArray();report["photos"]=photos;
            foreach(var gate in Layout()["gates"].OfType<JObject>().Where(g=>!westPhotosOnly||g.Value<string>("direction")=="west")){
                string direction=gate.Value<string>("direction");var c=Center(gate);var inward=Inward(direction);var p=c+inward*12;
                var ack=await RoaStvorPopulationProbe.Ack(game,"qaTravel",("to","sluiceCity"),("x",p.x),("z",p.z));RoaStvorPopulationProbe.Ok(ack,"Gate viewpoint");await RoaStvorPopulationProbe.Wait(()=>game.InGame&&!game.LoadingVisible&&game.Loader.Current?.Id=="sluiceCity","Gate view failed",60);
                var rig=game.CameraRig;var previous=rig.Target;float distance=rig.Distance,yaw=rig.YawDeg,pitch=rig.PitchDeg;var focus=new GameObject("Gate review camera focus");
                try{
                    focus.transform.position=new Vector3(c.x,RoaZoneReliefProjection.GroundHeightAt(c.x,c.z)+1.7f,c.z);rig.Target=focus.transform;rig.PitchDeg=55;rig.SetDistance(37,false);
                    foreach(bool inside in new[]{false,true}){
                        rig.YawDeg=Mathf.Atan2(inward.x,inward.z)*Mathf.Rad2Deg+22+(inside?180:0);rig.SnapToTarget();await Task.Delay(250);
                        foreach(bool mobile in new[]{false,true}){Need(game.Loader.Current?.Id=="sluiceCity"&&!game.LoadingVisible,"Photo location changed");string name=direction+(inside?"-inside":"")+(mobile?"-mobile.png":"-desktop.png");await RoaStvorPopulationProbe.Capture(game,mobile?1280:1920,mobile?720:1080,name,mobile,Work);if(!photos.Any(p=>p.ToString()==name))photos.Add(name);}
                    }
                }finally{rig.Target=previous;rig.YawDeg=yaw;rig.PitchDeg=pitch;rig.SetDistance(distance,false);rig.SnapToTarget();Object.Destroy(focus);}
            }
        }
    }
}
#endif
