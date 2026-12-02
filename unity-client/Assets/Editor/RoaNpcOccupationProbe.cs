#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object=UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    public static class RoaNpcOccupationProbe
    {
        const string Folder="D:/FOnline-work-runtime/stvor-npc-presentation/occupations";
        const BindingFlags Private=BindingFlags.Instance|BindingFlags.NonPublic;
        static readonly string[] Env={"ROA_UNITY_AUTOMATION","ROA_UNITY_BASE_URL","ROA_UNITY_LOGIN","ROA_UNITY_PASSWORD"};
        static string[] oldEnv;static bool oldOptions;static EnterPlayModeOptions oldMode;static SceneAsset oldStart;
        static void Need(bool value,string message){if(!value)throw new InvalidOperationException(message);}
        static void RestoreEditor(){for(int i=0;i<Env.Length;i++)Environment.SetEnvironmentVariable(Env[i],oldEnv[i]);EditorSettings.enterPlayModeOptionsEnabled=oldOptions;EditorSettings.enterPlayModeOptions=oldMode;EditorSceneManager.playModeStartScene=oldStart;EditorApplication.isPlaying=false;}
        static object Field(object target,string name)=>target.GetType().GetField(name,BindingFlags.Public|Private).GetValue(target);
        static object[] Actors(RoaGameBootstrap game)=>((IDictionary)Field(game.Enemies,"_enemies")).Values.Cast<object>().ToArray();
        static JObject Snapshot(object actor)=>(JObject)Field(actor,"Snapshot");
        static object Actor(RoaGameBootstrap game,string name)=>Actors(game).Single(a=>Snapshot(a).Value<string>("name")==name);
        static string Hash(string file){using var sha=SHA256.Create();return BitConverter.ToString(sha.ComputeHash(File.ReadAllBytes(file))).Replace("-","").ToLowerInvariant();}
        static JObject Accepted()
        {
            var manifest=JObject.Parse(File.ReadAllText(Folder+"/accepted-first-three/fingerprint.json"));foreach(var file in ((JObject)manifest["files"]).Properties())Need(File.Exists(file.Name)&&Hash(file.Name)==file.Value.ToString(),"Accepted occupational evidence invalidated: "+file.Name);
            var accepted=JObject.Parse(File.ReadAllText(Folder+"/accepted-first-three/report.json"));var profiles=accepted["profiles"] as JArray;Need(profiles?.Count==3&&profiles.Select(p=>p.Value<string>("occupation")).OrderBy(p=>p).SequenceEqual(new[]{"clerk","inspect","repair"}),"Incomplete accepted occupational profiles");Need((accepted["photos"] as JArray)?.Count==6&&accepted["adjacentContinuousActions"]?.Value<bool>("gatherPhasePreserved")==true,"Incomplete accepted occupational adjacent checks");return accepted;
        }
        [MenuItem("Realm of Ashes/Stvor/Check occupational NPC animations (keep editor open)")]
        public static void RunMenu()
        {
            Need(!EditorApplication.isPlayingOrWillChangePlaymode,"Exit Play first");for(int i=0;i<UnityEngine.SceneManagement.SceneManager.sceneCount;i++)Need(!UnityEngine.SceneManagement.SceneManager.GetSceneAt(i).isDirty,"Save the current scene first");Directory.CreateDirectory(Folder);Accepted();File.WriteAllText(Folder+"/report.json",new JObject{{"status","RESUMING_SENTRY_CONVERSE_AND_REMAINING_ACTORS"}}.ToString());
            Enter(OnPlay);
        }
        static void Enter(Action<PlayModeStateChange> handler)
        {
            var fixture=JObject.Parse(File.ReadAllText("Library/StvorPopulationProbe/server.json"));oldEnv=Env.Select(Environment.GetEnvironmentVariable).ToArray();var values=new[]{"1",fixture.Value<string>("baseUrl"),fixture.Value<string>("login"),fixture.Value<string>("password")};for(int i=0;i<Env.Length;i++)Environment.SetEnvironmentVariable(Env[i],values[i]);oldOptions=EditorSettings.enterPlayModeOptionsEnabled;oldMode=EditorSettings.enterPlayModeOptions;oldStart=EditorSceneManager.playModeStartScene;EditorSettings.enterPlayModeOptionsEnabled=true;EditorSettings.enterPlayModeOptions=EnterPlayModeOptions.DisableDomainReload;EditorSceneManager.playModeStartScene=AssetDatabase.LoadAssetAtPath<SceneAsset>("Assets/Scenes/Wasteland.unity");EditorApplication.playModeStateChanged+=handler;EditorApplication.EnterPlaymode();
        }
        [MenuItem("Realm of Ashes/Stvor/Retake sentry occupation photos only (keep editor open)")]
        public static void RunSentryPhotosMenu()
        {
            Need(!EditorApplication.isPlayingOrWillChangePlaymode,"Exit Play first");for(int i=0;i<UnityEngine.SceneManagement.SceneManager.sceneCount;i++)Need(!UnityEngine.SceneManagement.SceneManager.GetSceneAt(i).isDirty,"Save the current scene first");var report=JObject.Parse(File.ReadAllText(Folder+"/report.json"));Need(report.Value<string>("status")=="PASS"&&((JArray)report["actors"]).Count==22&&((JArray)report["profiles"]).Count==5,"Expected accepted 22-actor/five-profile report");string backup=Folder+"/sentry-before-yaw225-"+DateTime.UtcNow.ToString("yyyyMMddTHHmmssfff");Directory.CreateDirectory(backup);File.Copy(Folder+"/report.json",backup+"/report.json");foreach(var photo in report["photos"].Where(p=>p.Value<string>("occupation")=="sentry"))File.Copy(Folder+"/"+photo.Value<string>("file"),backup+"/"+photo.Value<string>("file"));Enter(OnSentryPhotosPlay);
        }
        static async void OnSentryPhotosPlay(PlayModeStateChange state)
        {
            if(state!=PlayModeStateChange.EnteredPlayMode)return;EditorApplication.playModeStateChanged-=OnSentryPhotosPlay;var result=new JObject{{"status","RUNNING"},{"scope","Two sentry photos only; no actor/profile/priority measurements repeated"}};
            try
            {
                string originalHash=Hash(Folder+"/report.json");var report=JObject.Parse(File.ReadAllText(Folder+"/report.json"));var originalCore=(JObject)report.DeepClone();originalCore.Remove("photos");Need(report.Value<string>("status")=="PASS","Accepted report lost PASS");await RoaStvorPopulationProbe.Wait(()=>RoaGameBootstrap.Active?.InGame==true&&!RoaGameBootstrap.Active.LoadingVisible,"Sentry photo login failed",180);var game=RoaGameBootstrap.Active;game.MenuOpenTutorial(false);game.MenuOpenGameMenu(false);game.WorldOverview?.StopAllCoroutines();var city=JObject.Parse(File.ReadAllText(Path.GetFullPath(Path.Combine(Application.dataPath,"../../data/locations/sluiceCity.json"))));var row=city["objects"].OfType<JObject>().Single(r=>r.Value<string>("id")=="stvor_guard_north");await RoaNpcVisiblePresentationProbe.Show(game,row);var actor=Actor(game,row.Value<string>("name"));var view=(RoaCharacterView)Field(actor,"CharacterView");await RoaStvorPopulationProbe.Wait(()=>view.Ready&&!view.PendingEquipmentVisuals&&view.ActivityPresentation=="sentry"&&view.ActivityPresentationWeight>.95f,"Visible sentry photo actor not ready",60);var photos=new JArray();await Photo(game,actor,"sentry",photos,225);Need(photos.Count==2&&photos.All(p=>p.Value<bool>("normalFogVisible")),"Incomplete ordinary-visible sentry photos");var saved=(JArray)report["photos"];foreach(var photo in photos){int index=saved.ToList().FindIndex(p=>p.Value<string>("file")==photo.Value<string>("file"));Need(index>=0,"Missing accepted sentry photo entry");saved[index]=photo.DeepClone();}var resultingCore=(JObject)report.DeepClone();resultingCore.Remove("photos");Need(JToken.DeepEquals(originalCore,resultingCore)&&report.Value<string>("status")=="PASS"&&Hash(Folder+"/report.json")==originalHash,"Photo capture changed accepted metrics or report concurrently");File.WriteAllText(Folder+"/report.json",report.ToString());result["status"]="PASS";result["photos"]=photos;result["acceptedActorAndProfileMetricsUnchanged"]=true;Debug.Log("[NPC OCCUPATIONS PHOTOS] PASS: two sentry frames at yaw 225; all metrics retained");
            }
            catch(Exception error){result["status"]="FAIL";result["error"]=error.ToString();Debug.LogException(error);}
            finally{File.WriteAllText(Folder+"/sentry-photos-result.json",result.ToString());RestoreEditor();}
        }
        static async void OnPlay(PlayModeStateChange state)
        {
            if(state!=PlayModeStateChange.EnteredPlayMode)return;EditorApplication.playModeStateChanged-=OnPlay;var report=new JObject{{"status","RUNNING"},{"scope","22 actual server NPC occupations; five native two-cycle seam/priority observations; no route or service repeats"}};
            try{await Audit(report);report["status"]="PASS";Debug.Log("[NPC OCCUPATIONS] PASS: 22 actors, five native periodic profiles, player gathering/combat priority retained");}
            catch(Exception error){report["status"]="FAIL";report["error"]=error.ToString();Debug.LogException(error);}
            finally{RoaCharacterView.OccupationalClockForDiagnostics=null;File.WriteAllText(Folder+"/report.json",report.ToString());RestoreEditor();}
        }
        struct Bone {public Vector3 p;public Quaternion q;}
        static Dictionary<string,Bone> Bones(RoaCharacterView view)
        {
            var skin=view.GetComponent<RoaApocalypseCharacterSkin>();Need(skin?.PhysicalRigRoot!=null,"Visible native rig missing");var result=new Dictionary<string,Bone>();foreach(string name in new[]{"Hips","Spine_02","Head","Hand_L","Hand_R","Ankle_L","Ankle_R"})
            {
                var bone=skin.PhysicalRigRoot.GetComponentsInChildren<Transform>(true).FirstOrDefault(t=>t.name==name);Need(bone!=null,"Native bone missing: "+name);result[name]=new Bone{p=view.transform.InverseTransformPoint(bone.position),q=Quaternion.Inverse(view.transform.rotation)*bone.rotation};
            }
            return result;
        }
        static (float p,float q) Difference(Dictionary<string,Bone> a,Dictionary<string,Bone> b)=> (a.Keys.Max(k=>Vector3.Distance(a[k].p,b[k].p)),a.Keys.Max(k=>Quaternion.Angle(a[k].q,b[k].q)));
        static Dictionary<string,Bone> PoseAt(RoaCharacterView view,float time,ref float clock)
        {
            clock=time;var animation=(Animation)Field(view,"_animation");var state=animation[view.CurrentClip];Need(state!=null,"Active animation state missing");state.time=Mathf.Repeat(time,state.length);animation.Sample();typeof(RoaCharacterView).GetMethod("LateUpdate",Private).Invoke(view,null);view.GetComponent<RoaApocalypseCharacterSkin>().SyncPose();return Bones(view);
        }
        static async Task<JObject> CyclesAndPriority(RoaGameBootstrap game,RoaCharacterView view,string occupation)
        {
            Need(view.CurrentClip=="idle"&&!view.ActionActive,"Occupation owns an unrelated full-body clip: "+occupation+" / "+view.CurrentClip);float period=RoaNpcOccupationalPose.Period(occupation),clock=Time.time;var priorClock=RoaCharacterView.OccupationalClockForDiagnostics;var seam=new JArray();bool manager=game.Enemies.enabled;game.Enemies.enabled=false;
            try
            {
                RoaCharacterView.OccupationalClockForDiagnostics=()=>clock;float phase=(float)Field(view,"_activityPhaseOffset");float boundary=(Mathf.Floor(clock/period+phase)+3-phase)*period;
                float maximumStep=0,maximumAngle=0,excursion=0,angularExcursion=0;Dictionary<string,Bone> reference=null;
                for(int cycle=0;cycle<2;cycle++)
                {
                    Dictionary<string,Bone> previous=null;for(int i=0;i<=120;i++){float t=boundary+(cycle-1)*period+i*period/120;var bones=PoseAt(view,t,ref clock);if(reference==null)reference=bones;var movement=Difference(reference,bones);excursion=Mathf.Max(excursion,movement.p);angularExcursion=Mathf.Max(angularExcursion,movement.q);if(previous!=null){var delta=Difference(previous,bones);maximumStep=Mathf.Max(maximumStep,delta.p);maximumAngle=Mathf.Max(maximumAngle,delta.q);}previous=bones;}
                    float at=boundary+cycle*period;var before=PoseAt(view,at-.001f,ref clock);var after=PoseAt(view,at+.001f,ref clock);var difference=Difference(before,after);Need(difference.p<.025f&&difference.q<4,"Native occupational seam discontinuity: "+occupation+" "+difference);seam.Add(new JObject{{"cycle",cycle+1},{"maximumBonePositionGap",difference.p},{"maximumBoneAngleGap",difference.q}});
                }
                Need(maximumStep<.12f&&maximumAngle<20,"Native occupational motion contains a jump: "+occupation);Need(excursion>.002f||angularExcursion>.5f,"Occupational native motion is static: "+occupation);Need(view.CurrentClip=="idle"&&!view.ActionActive,"Occupational cycle restarted a full-body action");
                var stable=PoseAt(view,clock,ref clock);float originalPhase=view.OccupationalPhase;view.SetActivityPresentation(occupation,phase);var renewed=PoseAt(view,clock,ref clock);var renewal=Difference(stable,renewed);Need(renewal.p<.001f&&renewal.q<.1f&&Mathf.Abs(originalPhase-view.OccupationalPhase)<.00001f,"Occupation renewal reset its phase or pose: "+occupation);view.SetActivityPresentation("",phase);var exit=PoseAt(view,clock,ref clock);var fade=Difference(renewed,exit);Need(fade.p<.025f&&fade.q<4,"Occupation exit snapped native bones: "+occupation);clock+=.4f;var resting=PoseAt(view,clock,ref clock);view.SetActivityPresentation(occupation,phase);var entered=PoseAt(view,clock,ref clock);var entry=Difference(resting,entered);Need(entry.p<.025f&&entry.q<4,"Occupation entry snapped native bones: "+occupation);clock+=.4f;PoseAt(view,clock,ref clock);
                RoaCharacterView.OccupationalClockForDiagnostics=null;view.SetActivityPresentation("",phase);view.SetActivityPresentation(occupation,phase);view.UpdateLocomotion(view.transform.forward*1.2f,view.transform.eulerAngles.y,true,false);view.SetActivityPresentation(occupation,phase);Need(!view.ActivityPresentationCanGesture&&view.CurrentClip=="walk","Occupation overrode locomotion");view.UpdateLocomotion(Vector3.zero,view.transform.eulerAngles.y,false,false);view.PlayAttack();view.SetActivityPresentation(occupation,phase);Need(!view.ActivityPresentationCanGesture,"Occupation overrode combat attack");await Task.Delay(800);view.PlayHit();view.SetActivityPresentation(occupation,phase);Need(!view.ActivityPresentationCanGesture,"Occupation overrode hit reaction");await Task.Delay(850);
                view.UpdateLocomotion(Vector3.zero,view.transform.eulerAngles.y,false,false);view.SetActivityPresentation(occupation,phase);
                return new JObject{{"occupation",occupation},{"period",period},{"cycles",2},{"actualNativeBoneSeams",seam},{"maximumSampleStep",maximumStep},{"maximumSampleAngle",maximumAngle},{"nativeMotionExcursion",excursion},{"nativeAngularExcursion",angularExcursion},{"renewalPositionGap",renewal.p},{"renewalAngleGap",renewal.q},{"renewalPhasePreserved",true},{"entryPositionGap",entry.p},{"entryAngleGap",entry.q},{"exitPositionGap",fade.p},{"exitAngleGap",fade.q},{"locomotionAttackHitPriority",true},{"fullBodyActionRestart",false}};
            }
            finally{RoaCharacterView.OccupationalClockForDiagnostics=priorClock;float phase=(float)Field(view,"_activityPhaseOffset");view.SetActivityPresentation("",phase);view.SetActivityPresentation(occupation,phase);game.Enemies.enabled=manager;}
        }
        static async Task<JObject> LegacyRenewal(RoaGameBootstrap game,RoaCharacterView view)
        {
            bool enabled=game.Enemies.enabled;game.Enemies.enabled=false;string original=view.ActivityPresentation;float phase=(float)Field(view,"_activityPhaseOffset");
            try
            {
                view.SetActivityPresentation("work",phase);view.UpdateLocomotion(Vector3.zero,view.transform.eulerAngles.y,false,false);var animation=(Animation)Field(view,"_animation");float start=Time.time;while(Time.time-start<2.25f){view.SetActivityPresentation("work",phase);await Task.Delay(50);}float progressed=animation["kneel_work"].time;Need(progressed>1.8f,"Continuous legacy work restarted at two seconds");
                view.SetActivityPresentation(original,phase);Need(view.CurrentClip=="idle"&&!view.ActionActive,"Legacy work did not release its full-body clip on occupational entry");view.SetActivityPresentation("",phase);view.UpdateLocomotion(Vector3.zero,view.transform.eulerAngles.y,false,false);Need(view.PlayGatherAction("harvest",3),"Player gathering API refused the idle rig");await Task.Delay(250);float before=animation["harvest"].time;Need(view.PlayGatherAction("harvest",3),"Gather renewal refused");float after=animation["harvest"].time;Need(after>=before-.01f,"Player gathering renewal reset clip time");view.StopGatherAction();return new JObject{{"legacyWorkProgressAfter2Seconds",progressed},{"legacyToOccupationReleasedClip",true},{"gatherTimeBeforeRenewal",before},{"gatherTimeAfterRenewal",after},{"gatherPhasePreserved",true}};
            }
            finally{view.SetActivityPresentation(original,phase);view.UpdateLocomotion(Vector3.zero,view.transform.eulerAngles.y,false,false);game.Enemies.enabled=enabled;}
        }
        static async Task Photo(RoaGameBootstrap game,object actor,string occupation,JArray photos,float cameraYaw=45)
        {
            var rig=game.CameraRig;var oldTarget=rig.Target;float distance=rig.Distance,minimum=rig.MinDistance,yaw=rig.YawDeg,pitch=rig.PitchDeg;var focus=new GameObject("Occupation photo focus");var canvases=Object.FindObjectsByType<Canvas>(FindObjectsInactive.Include,FindObjectsSortMode.None).Where(c=>c.isRootCanvas).Select(c=>(canvas:c,enabled:c.enabled)).ToArray();
            try
            {
                game.MenuOpenTutorial(false);game.MenuOpenGameMenu(false);foreach(var canvas in canvases)canvas.canvas.enabled=false;focus.transform.position=((GameObject)Field(actor,"Root")).transform.position+Vector3.up*.9f;rig.Target=focus.transform;rig.MinDistance=5;rig.PitchDeg=35;rig.YawDeg=cameraYaw;rig.SetDistance(6.5f,false);rig.SnapToTarget();await Task.Delay(150);
                foreach(bool mobile in new[]{false,true}){string name=occupation+(mobile?"-mobile.png":"-desktop.png");await RoaStvorPopulationProbe.Capture(game,mobile?1280:1920,mobile?720:1080,name,mobile,Folder);photos.Add(new JObject{{"file",name},{"occupation",occupation},{"mobileLandscape",mobile},{"UIhiddenForPhotos",true},{"cameraYaw",cameraYaw},{"normalFogVisible",((RoaVisibilityGate)Field(actor,"Gate")).IsVisible}});}
            }
            finally{foreach(var canvas in canvases)if(canvas.canvas!=null)canvas.canvas.enabled=canvas.enabled;rig.Target=oldTarget;rig.MinDistance=minimum;rig.YawDeg=yaw;rig.PitchDeg=pitch;rig.SetDistance(distance,false);rig.SnapToTarget();Object.Destroy(focus);}
        }
        static async Task Audit(JObject report)
        {
            await RoaStvorPopulationProbe.Wait(()=>RoaGameBootstrap.Active?.InGame==true&&!RoaGameBootstrap.Active.LoadingVisible,"Occupational native login failed",180);var game=RoaGameBootstrap.Active;game.MenuOpenTutorial(false);game.MenuOpenGameMenu(false);game.WorldOverview?.StopAllCoroutines();var city=JObject.Parse(File.ReadAllText(Path.GetFullPath(Path.Combine(Application.dataPath,"../../data/locations/sluiceCity.json"))));var names=city["objects"].OfType<JObject>().Where(r=>r["entity"]?.Value<string>("kind")=="npc").Select(r=>r.Value<string>("name")).ToHashSet();
            var accepted=Accepted();var profiles=(JArray)accepted["profiles"].DeepClone();var measured=profiles.Select(p=>p.Value<string>("occupation")).ToHashSet();var observed=new JArray(accepted["actors"].OfType<JObject>().Where(a=>measured.Contains(a.Value<string>("occupation"))).Select(a=>a.DeepClone()));var retainedNames=observed.Select(a=>a.Value<string>("name")).ToHashSet();Need(retainedNames.Count==4,"Expected four accepted actor observations");var photos=(JArray)accepted["photos"].DeepClone();report["retainedAcceptedNames"]=new JArray(retainedNames);report["acceptedEvidenceFingerprint"]=Hash(Folder+"/accepted-first-three/fingerprint.json");report["adjacentContinuousActions"]=accepted["adjacentContinuousActions"].DeepClone();report["actors"]=observed;report["profiles"]=profiles;report["photos"]=photos;
            bool Municipal(JObject row)=>names.Contains(row.Value<string>("name"))||row.Value<string>("service")=="fastTravel"||!string.IsNullOrEmpty(row.Value<string>("stationObjectId"));await RoaStvorPopulationProbe.Wait(()=>Actors(game).Count(a=>Municipal(Snapshot(a)))==22,"Expected 22 real municipal human actors");var wanted=Actors(game).Select(Snapshot).Where(r=>Municipal(r)&&!retainedNames.Contains(r.Value<string>("name"))).Select(r=>(JObject)r.DeepClone()).ToArray();
            foreach(var initial in wanted)
            {
                string name=initial.Value<string>("name");var row=new JObject{{"id",initial["id"]},{"name",name},{"position",new JObject{{"x",initial["x"]},{"z",initial["z"]}}}};await RoaNpcVisiblePresentationProbe.Show(game,row);var actor=Actor(game,name);var snapshot=Snapshot(actor);var view=(RoaCharacterView)Field(actor,"CharacterView");await RoaStvorPopulationProbe.Wait(()=>view.Ready&&!view.PendingEquipmentVisuals&&view.ActivityPresentationWeight>.95f,"Occupation presentation did not settle: "+name,60);
                string expected=RoaEnemies.ResolveNpcActivityVisual(snapshot.Value<string>("activityType"),snapshot.Value<string>("activityPhase"),snapshot.Value<string>("visualAction"),snapshot.Value<string>("aiState"),false,false,false);Need(RoaNpcOccupationalPose.Contains(expected)&&view.ActivityPresentation==expected,"Missing or mismatched municipal occupation: "+name+" / "+expected+" / "+view.ActivityPresentation);Need(view.CurrentClip=="idle"&&!view.ActionActive,"Municipal job started collection or kneeling: "+name);Need(((RoaVisibilityGate)Field(actor,"Gate")).IsVisible,"Occupation actor is hidden");
                observed.Add(new JObject{{"name",name},{"serverId",snapshot["id"]},{"occupation",expected},{"clip",view.CurrentClip},{"phase",view.OccupationalPhase},{"normalFogVisible",true},{"serverSnapshot",snapshot.DeepClone()}});
                if(measured.Add(expected)){profiles.Add(await CyclesAndPriority(game,view,expected));await Task.Delay(450);await Photo(game,actor,expected,photos);if(expected=="clerk")report["adjacentContinuousActions"]=await LegacyRenewal(game,view);}
                File.WriteAllText(Folder+"/report.json",report.ToString());
            }
            Need(observed.Count==22&&profiles.Count==5&&photos.Count==10,"Incomplete occupational evidence");
        }
    }
}
#endif
