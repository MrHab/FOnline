#if UNITY_EDITOR
using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object=UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    /// <summary>NPC-only live observer. Uses the real bootstrap and ordinary fog; accepted observations resume by fingerprint.</summary>
    public static class RoaNpcVisiblePresentationProbe
    {
        const string Folder="D:/FOnline-work-runtime/stvor-npc-presentation/visible";
        static readonly string[] Env={"ROA_UNITY_AUTOMATION","ROA_UNITY_BASE_URL","ROA_UNITY_LOGIN","ROA_UNITY_PASSWORD"};
        static string[] previousEnv;static bool previousOptions;static EnterPlayModeOptions previousMode;static SceneAsset previousStart;
        static object Field(object actor,string name)=>actor.GetType().GetField(name).GetValue(actor);
        static object Actor(RoaGameBootstrap game,string name)=>((IDictionary)typeof(RoaEnemies).GetField("_enemies",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(game.Enemies)).Values.Cast<object>().SingleOrDefault(a=>((JObject)Field(a,"Snapshot")).Value<string>("name")==name);
        static RoaVisibilityGate Gate(object actor)=>actor==null?null:Field(actor,"Gate") as RoaVisibilityGate;
        static void Need(bool value,string message){if(!value)throw new InvalidOperationException(message);}
        static string Hash(string file){using var sha=SHA256.Create();return BitConverter.ToString(sha.ComputeHash(File.ReadAllBytes(file))).Replace("-","").ToLowerInvariant();}
        static JObject Accepted()
        {
            var fingerprint=JObject.Parse(File.ReadAllText(Folder+"/accepted-first-six-fingerprint.json"));foreach(var property in ((JObject)fingerprint["files"]).Properties())Need(File.Exists(property.Name)&&Hash(property.Name)==property.Value.ToString(),"Accepted NPC evidence invalidated by changed source: "+property.Name);
            var accepted=JObject.Parse(File.ReadAllText(fingerprint.Value<string>("acceptedReport")));Need(accepted["visibleActors"] is JArray actors&&actors.Count==6&&actors.All(a=>a.Value<bool?>("fogVisible")==true)&&accepted["photos"] is JArray images&&images.Count==4,"Incomplete accepted NPC observations");return accepted;
        }
        [MenuItem("Realm of Ashes/Stvor/Check visible NPC equipment (keep editor open)")]
        public static void RunMenu()
        {
            Need(!EditorApplication.isPlayingOrWillChangePlaymode,"Exit Play first");for(int i=0;i<UnityEngine.SceneManagement.SceneManager.sceneCount;i++)Need(!UnityEngine.SceneManagement.SceneManager.GetSceneAt(i).isDirty,"Save open scene before NPC-only check");
            Directory.CreateDirectory(Folder);Accepted();File.WriteAllText(Folder+"/report.json",new JObject{{"status","STARTING_REMAINING_NINE"}}.ToString());var fixture=JObject.Parse(File.ReadAllText("Library/StvorPopulationProbe/server.json"));previousEnv=Env.Select(Environment.GetEnvironmentVariable).ToArray();var next=new[]{"1",fixture.Value<string>("baseUrl"),fixture.Value<string>("login"),fixture.Value<string>("password")};for(int i=0;i<Env.Length;i++)Environment.SetEnvironmentVariable(Env[i],next[i]);
            previousOptions=EditorSettings.enterPlayModeOptionsEnabled;previousMode=EditorSettings.enterPlayModeOptions;previousStart=EditorSceneManager.playModeStartScene;EditorSettings.enterPlayModeOptionsEnabled=true;EditorSettings.enterPlayModeOptions=EnterPlayModeOptions.DisableDomainReload;EditorSceneManager.playModeStartScene=AssetDatabase.LoadAssetAtPath<SceneAsset>("Assets/Scenes/Wasteland.unity");EditorApplication.playModeStateChanged+=OnPlay;EditorApplication.EnterPlaymode();
        }
        static async void OnPlay(PlayModeStateChange state)
        {
            if(state!=PlayModeStateChange.EnteredPlayMode)return;EditorApplication.playModeStateChanged-=OnPlay;var report=new JObject{{"status","RUNNING"},{"scope","Nine remaining real visible NPCs; six accepted observations retained by source/evidence fingerprint; no movement or services repeated"}};
            try{await Audit(report);report["status"]="PASS";Debug.Log("[NPC VISIBLE PRESENTATION] PASS: 15 visible NPCs; six retained and nine newly verified");}
            catch(Exception error){report["status"]="FAIL";report["error"]=error.ToString();Debug.LogException(error);}
            finally{File.WriteAllText(Folder+"/report.json",report.ToString());for(int i=0;i<Env.Length;i++)Environment.SetEnvironmentVariable(Env[i],previousEnv[i]);EditorSettings.enterPlayModeOptionsEnabled=previousOptions;EditorSettings.enterPlayModeOptions=previousMode;EditorSceneManager.playModeStartScene=previousStart;EditorApplication.isPlaying=false;}
        }
        static async Task Travel(RoaGameBootstrap game,Vector2 point)
        {
            var ack=await RoaStvorPopulationProbe.Ack(game,"qaTravel",("to","sluiceCity"),("x",point.x),("z",point.y));RoaStvorPopulationProbe.Ok(ack,"NPC presentation staging");await RoaStvorPopulationProbe.Wait(()=>game.InGame&&!game.LoadingVisible&&game.Loader.Current?.Id=="sluiceCity","NPC staging did not return to Stvor",90);await Task.Delay(450);
        }
        static Vector2 Position(JObject row)=>new Vector2(row["position"].Value<float>("x"),row["position"].Value<float>("z"));
        internal static async Task<Vector2> Show(RoaGameBootstrap game,JObject row)
        {
            var center=Position(row);var inward=center.sqrMagnitude>.01f?-center.normalized:Vector2.down;
            foreach(float angle in new[]{0f,90f,-90f,180f,45f,-45f,135f,-135f})
            {
                var direction=(Vector2)(Quaternion.Euler(0,0,angle)*(Vector3)inward);await Travel(game,center+direction*3);
                var actor=Actor(game,row.Value<string>("name"));if(actor==null)continue;var player=game.PlayerView.GetComponentInParent<RoaPlayerController>().transform;float distance=Vector2.Distance(new Vector2(player.position.x,player.position.z),center);
                if(distance>4.2f||Gate(actor)?.IsVisible!=true)continue;
                await RoaStvorPopulationProbe.Wait(()=>Gate(Actor(game,row.Value<string>("name")))?.IsVisible==true,"NPC remained hidden at native staging point",10);return new Vector2(player.position.x,player.position.z);
            }
            throw new InvalidOperationException("No normal visible point near "+row["id"]);
        }
        static async Task<JObject> Record(RoaGameBootstrap game,string id)
        {
            var proof=new JObject();await RoaNpcPresentationProbe.MeasureRuntime(game,proof,new[]{id},true);return (JObject)proof["npcPresentation"]["actors"][0].DeepClone();
        }
        static async Task Photos(RoaGameBootstrap game,JObject row,JArray images)
        {
            var actor=Actor(game,row.Value<string>("name"));var target=((GameObject)Field(actor,"Root")).transform;var rig=game.CameraRig;var oldTarget=rig.Target;float oldDistance=rig.Distance,oldMinimum=rig.MinDistance,oldYaw=rig.YawDeg,oldPitch=rig.PitchDeg;var focus=new GameObject("NPC photo focus");
            try
            {
                focus.transform.position=target.position+Vector3.up*.9f;rig.Target=focus.transform;rig.MinDistance=5;rig.PitchDeg=35;rig.SetDistance(6.5f,false);game.MenuOpenTutorial(false);game.MenuOpenGameMenu(false);
                foreach(float yaw in new[]{45f,225f}){rig.YawDeg=yaw;rig.SnapToTarget();await Task.Delay(150);foreach(bool mobile in new[]{false,true}){string file=row.Value<string>("id")+"-"+yaw+(mobile?"-mobile.png":"-desktop.png");await RoaStvorPopulationProbe.Capture(game,mobile?1280:1920,mobile?720:1080,file,mobile,Folder);images.Add(new JObject{{"file",file},{"npcId",row["id"]},{"normalFogVisible",Gate(actor)?.IsVisible},{"distance",6.5},{"yaw",yaw},{"mobile",mobile}});}}
            }
            finally{rig.Target=oldTarget;rig.MinDistance=oldMinimum;rig.YawDeg=oldYaw;rig.PitchDeg=oldPitch;rig.SetDistance(oldDistance,false);rig.SnapToTarget();Object.Destroy(focus);}
        }
        static async Task Audit(JObject report)
        {
            await RoaStvorPopulationProbe.Wait(()=>RoaGameBootstrap.Active?.InGame==true&&!RoaGameBootstrap.Active.LoadingVisible,"NPC-only native login failed",180);var game=RoaGameBootstrap.Active;game.MenuOpenTutorial(false);game.MenuOpenGameMenu(false);game.WorldOverview?.StopAllCoroutines();
            var accepted=Accepted();var visible=(JArray)accepted["visibleActors"].DeepClone();var photos=(JArray)accepted["photos"].DeepClone();var retained=visible.OfType<JObject>().Select(a=>a.Value<string>("id")).ToHashSet();report["retainedAcceptedIds"]=new JArray(retained.OrderBy(id=>id,StringComparer.Ordinal));report["reuseFingerprintSHA256"]=Hash(Folder+"/accepted-first-six-fingerprint.json");report["visibleActors"]=visible;report["photos"]=photos;
            var city=JObject.Parse(File.ReadAllText(Path.GetFullPath(Path.Combine(Application.dataPath,"../../data/locations/sluiceCity.json"))));var rows=city["objects"].OfType<JObject>().Where(r=>r["entity"]?.Value<string>("kind")=="npc"&&!retained.Contains(r.Value<string>("id"))).ToArray();Need(rows.Length==9,"Unexpected remaining NPC composition");
            foreach(var row in rows)
            {
                var near=await Show(game,row);string id=row.Value<string>("id");var record=await Record(game,id);record["playerPoint"]=new JObject{{"x",near.x},{"z",near.y}};visible.Add(record);
                if(id=="stvor_guard_north")await Photos(game,row,photos);
                File.WriteAllText(Folder+"/report.json",report.ToString());
            }
            Accepted();Need(visible.Count==15&&photos.Count==8,"Incomplete NPC-only evidence");Need(visible.OfType<JObject>().Count(a=>a["appearance"]?.Value<string>("sex")=="female"&&a.Value<string>("nativeBody")=="SM_Chr_Scout_Female_01")==2,"Female native identity mismatch");
        }
    }
}
#endif
