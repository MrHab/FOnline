#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Threading.Tasks;
using Kromka.Authoring;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object=UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    public static class RoaStvorQuarantineWallProbe
    {
        const string Folder="D:/FOnline-work-runtime/stvor-quarantine-walls/runtime";
        const BindingFlags Private=BindingFlags.NonPublic|BindingFlags.Static;
        static readonly string[] Env={"ROA_UNITY_AUTOMATION","ROA_UNITY_BASE_URL","ROA_UNITY_LOGIN","ROA_UNITY_PASSWORD"};
        static string[] oldEnv;static bool oldOptions;static EnterPlayModeOptions oldMode;static SceneAsset oldStart;static bool gatesOnly;
        static string Sha(string path){using var hash=SHA256.Create();return BitConverter.ToString(hash.ComputeHash(File.ReadAllBytes(path))).Replace("-","").ToLowerInvariant();}
        static JObject Retained(){var hashes=JObject.Parse(File.ReadAllText(Folder+"/retained-hashes.json"));foreach(var file in hashes.Properties())Need(Sha(file.Name)==file.Value.ToString(),"Retained wall evidence changed: "+file.Name);return JObject.Parse(File.ReadAllText(Folder+"/accepted-geometry-and-photos.json"));}
        [MenuItem("Realm of Ashes/Stvor/Resume native quarantine gate checks only (keep editor open)")]
        public static void ResumeGatesMenu(){gatesOnly=true;Retained();RunMenu();}
        static void Need(bool value,string message){if(!value)throw new InvalidOperationException(message);}
        [MenuItem("Realm of Ashes/Stvor/Check native quarantine walls in game (keep editor open)")]
        public static void RunMenu()
        {
            Need(!EditorApplication.isPlayingOrWillChangePlaymode,"Exit Play first");
            for(int i=0;i<UnityEngine.SceneManagement.SceneManager.sceneCount;i++)Need(!UnityEngine.SceneManagement.SceneManager.GetSceneAt(i).isDirty,"Save open scenes first");
            Directory.CreateDirectory(Folder);File.WriteAllText(Folder+"/report.json",new JObject{{"status","STARTING"}}.ToString());
            var fixture=JObject.Parse(File.ReadAllText("Library/StvorPopulationProbe/server.json"));oldEnv=Env.Select(Environment.GetEnvironmentVariable).ToArray();var values=new[]{"1",fixture.Value<string>("baseUrl"),fixture.Value<string>("login"),fixture.Value<string>("password")};for(int i=0;i<Env.Length;i++)Environment.SetEnvironmentVariable(Env[i],values[i]);
            oldOptions=EditorSettings.enterPlayModeOptionsEnabled;oldMode=EditorSettings.enterPlayModeOptions;oldStart=EditorSceneManager.playModeStartScene;EditorSettings.enterPlayModeOptionsEnabled=true;EditorSettings.enterPlayModeOptions=EnterPlayModeOptions.DisableDomainReload;EditorSceneManager.playModeStartScene=AssetDatabase.LoadAssetAtPath<SceneAsset>("Assets/Scenes/Wasteland.unity");EditorApplication.playModeStateChanged+=OnPlay;EditorApplication.EnterPlaymode();
        }
        static async void OnPlay(PlayModeStateChange state)
        {
            if(state!=PlayModeStateChange.EnteredPlayMode)return;EditorApplication.playModeStateChanged-=OnPlay;var report=gatesOnly?Retained():new JObject();report.Remove("error");report["status"]="RUNNING";
            try{await Audit(report);report["status"]="PASS";}
            catch(Exception error){report["status"]="FAIL";report["error"]=error.ToString();Debug.LogException(error);}
            finally{File.WriteAllText(Folder+"/report.json",report.ToString());gatesOnly=false;for(int i=0;i<Env.Length;i++)Environment.SetEnvironmentVariable(Env[i],oldEnv[i]);EditorSettings.enterPlayModeOptionsEnabled=oldOptions;EditorSettings.enterPlayModeOptions=oldMode;EditorSceneManager.playModeStartScene=oldStart;EditorApplication.isPlaying=false;}
        }
        static async Task Stage(RoaGameBootstrap game,float x,float z)
        {
            RoaStvorPopulationProbe.Ok(await RoaStvorPopulationProbe.Ack(game,"qaTravel",("to","sluiceCity"),("x",x),("z",z)),"Quarantine wall staging");await RoaStvorPopulationProbe.Wait(()=>game.InGame&&!game.LoadingVisible&&game.Loader.Current?.Id=="sluiceCity","Stvor did not load",90);await Task.Delay(250);
        }
        static Vector2 GatePoint(LocationDefinition location,LocationTransition gate)
        {var p=RoaCoords.TileToWorld(gate.Tx,gate.Tz,location.TileWidth,location.TileDepth);return new Vector2(p.x,p.z);}
        static async Task Cross(RoaGameBootstrap game,LocationTransition gate)
        {await (Task)typeof(RoaStvorInfrastructureProbe).GetMethod("Cross",Private).Invoke(null,new object[]{game,gate});}
        static void ClearNewWallPlane(JObject gate,RoaGameBootstrap game,JArray evidence)
        {
            var body=game.PlayerView.GetComponentInParent<RoaPlayerController>().GetComponent<CharacterController>();var c=(JObject)gate["corridor"];bool vertical=gate.Value<string>("direction")=="east"||gate.Value<string>("direction")=="west";float axis=gate["center"].Value<float>(vertical?"z":"x");float sign=gate.Value<string>("direction")=="north"||gate.Value<string>("direction")=="east"?1:-1;int samples=0;
            // This explicitly checks the NEW wall plane beyond the portal threshold.
            // Portal stop meshes are not wall geometry; only actual quarantine solids are counted.
            for(float across=-.8f;across<=.801f;across+=.8f)for(float along=74;along<=79.001f;along+=.2f)
            {
                float x=vertical?sign*along:axis+across,z=vertical?axis+across:sign*along;float y=RoaZoneReliefProjection.GroundHeightAt(x,z);
                var hits=Physics.OverlapCapsule(new Vector3(x,y+body.radius+.03f,z),new Vector3(x,y+body.height-body.radius+.03f,z),body.radius,~0,QueryTriggerInteraction.Ignore);
                Need(!hits.Any(h=>h.GetComponentInParent<KromkaPlacedObjectAuthoring>()?.StableObjectId.StartsWith("wall_quarantine_",StringComparison.Ordinal)==true),"Native wall blocks protected outer plane: "+gate["direction"]+" "+x+","+z);samples++;
            }
            evidence.Add(new JObject{{"direction",gate["direction"]},{"actualWallCapsuleSamples",samples},{"throughNewPlaneAt77_5",true},{"portalBoundaryExcludedFromWallOnlyMeasurement",true}});
        }
        static async Task Photo(RoaGameBootstrap game,string name,Vector3 target,float distance,float yaw,float pitch,JArray evidence)
        {
            var rig=game.CameraRig;var oldTarget=rig.Target;float oldDistance=rig.Distance,oldMin=rig.MinDistance,oldMax=rig.MaxDistance,oldYaw=rig.YawDeg,oldPitch=rig.PitchDeg;var focus=new GameObject("Native quarantine wall photograph");var canvases=Object.FindObjectsByType<Canvas>(FindObjectsInactive.Include,FindObjectsSortMode.None).Where(c=>c.isRootCanvas).Select(c=>(canvas:c,enabled:c.enabled)).ToArray();
            try
            {
                foreach(var canvas in canvases)canvas.canvas.enabled=false;focus.transform.position=target;rig.Target=focus.transform;rig.MinDistance=4;rig.MaxDistance=220;rig.YawDeg=yaw;rig.PitchDeg=pitch;rig.SetDistance(distance,false);rig.SnapToTarget();await Task.Delay(150);
                foreach(bool mobile in new[]{false,true}){string file=name+(mobile?"-mobile.png":"-desktop.png");await RoaStvorPopulationProbe.Capture(game,mobile?1280:1920,mobile?720:1080,file,mobile,Folder);evidence.Add(new JObject{{"file",file},{"mobileLandscape",mobile},{"cameraYaw",yaw},{"distance",distance},{"UIHiddenForPhoto",true}});}
            }
            finally{foreach(var canvas in canvases)if(canvas.canvas!=null)canvas.canvas.enabled=canvas.enabled;rig.Target=oldTarget;rig.MinDistance=oldMin;rig.MaxDistance=oldMax;rig.YawDeg=oldYaw;rig.PitchDeg=oldPitch;rig.SetDistance(oldDistance,false);rig.SnapToTarget();Object.Destroy(focus);}
        }
        static async Task Audit(JObject report)
        {
            await RoaStvorPopulationProbe.Wait(()=>RoaGameBootstrap.Active?.InGame==true&&!RoaGameBootstrap.Active.LoadingVisible,"Native wall login failed",180);var game=RoaGameBootstrap.Active;game.MenuOpenTutorial(false);game.MenuOpenGameMenu(false);game.WorldOverview?.StopAllCoroutines();if(game.Loader.Current?.Id!="sluiceCity")await Stage(game,0,0);
            var layout=JObject.Parse(File.ReadAllText(Path.GetFullPath(Path.Combine(Application.dataPath,"../../data/kromka/stvor-infrastructure-layout.json"))));var rows=JObject.Parse(File.ReadAllText(Path.GetFullPath(Path.Combine(Application.dataPath,"../../data/locations/sluiceCity.json"))));var city=game.Loader.Current;Need(city.Id=="sluiceCity","Probe needs Stvor");
            if(!gatesOnly){
            int count=0;foreach(var row in rows["objects"].OfType<JObject>().Where(r=>r.Value<string>("id").StartsWith("wall_quarantine_",StringComparison.Ordinal))){Need(game.Loader.TryGetObjectRoot(row.Value<string>("id"),out var root),"Runtime native wall missing: "+row["id"]);var p=row["position"];Need(Vector3.Distance(root.transform.position,new Vector3(p.Value<float>("x"),p.Value<float>("y"),p.Value<float>("z")))<.002f,"Runtime moved saved wall: "+row["id"]);count++;}Need(count==220,"Expected 220 runtime wall modules");report["unchangedRuntimeNativeModulePoses"]=count;
            var corridors=new JArray();report["newPlaneCorridors"]=corridors;foreach(JObject gate in layout["gates"])ClearNewWallPlane(gate,game,corridors);
            var images=new JArray();report["photos"]=images;
            await Stage(game,0,0);await Photo(game,"city-overview",new Vector3(0,2,0),180,25,65,images);
            foreach(var photo in new[]{("north-gate",6f,77.5f,0f),("east-gate",77.5f,2f,90f),("south-gate",4f,-77.5f,180f),("west-gate",-77.5f,0f,270f)}){await Stage(game,photo.Item2*.82f,photo.Item3*.82f);float h=RoaZoneReliefProjection.GroundHeightAt(photo.Item2,photo.Item3);await Photo(game,photo.Item1,new Vector3(photo.Item2,h+2.5f,photo.Item3),30,photo.Item4,35,images);}
            await Stage(game,64,28);float east=RoaZoneReliefProjection.GroundHeightAt(77.5f,27.5f);await Photo(game,"east-slope-overview",new Vector3(77.5f,east+3,28),50,90,35,images);await Photo(game,"east-stepped-joint",new Vector3(77.5f,east+2.5f,27.5f),17,75,25,images);
            await Stage(game,-65,-65);float corner=RoaZoneReliefProjection.GroundHeightAt(-77.5f,-77.5f);await Photo(game,"southwest-corner",new Vector3(-77.5f,corner+2.5f,-77.5f),20,225,35,images);
            }else report["retainedGeometryAndPhotosHashValidated"]=true;
            var gates=new JArray();report["bidirectionalGates"]=gates;
            bool autoInteraction=game.Interaction.enabled;game.Interaction.enabled=false;
            try{
            foreach(JObject spec in layout["gates"])
            {
                await Stage(game,spec["center"].Value<float>("x")*.88f,spec["center"].Value<float>("z")*.88f);city=game.Loader.Current;var gate=city.Transitions.Single(t=>t.To==spec.Value<string>("to"));var at=GatePoint(city,gate);var endpoint=new Vector2(Mathf.Clamp(at.x,-74.8f,74.8f),Mathf.Clamp(at.y,-74.8f,74.8f));await RoaStvorPopulationProbe.Approach(game,endpoint);await Cross(game,gate);var destination=game.Loader.Current;var reverse=destination.Transitions.First(t=>t.To=="sluiceCity");var back=GatePoint(destination,reverse);await RoaStvorPopulationProbe.Approach(game,back-back.normalized*1.2f);await Cross(game,reverse);gates.Add(new JObject{{"direction",spec["direction"]},{"to",spec["to"]},{"nativeApproachAndTransitionBothDirections",true}});File.WriteAllText(Folder+"/report.json",report.ToString());
            }
            }finally{game.Interaction.enabled=autoInteraction;}
            if(gatesOnly)Retained();report["automaticInteractionUpdateSuppressedDuringExplicitCrossProbe"]=true;
            Need(gates.Count==4&&((JArray)report["newPlaneCorridors"]).Count==4&&((JArray)report["photos"]).Count==16,"Incomplete native perimeter acceptance");
        }
    }
}
#endif
