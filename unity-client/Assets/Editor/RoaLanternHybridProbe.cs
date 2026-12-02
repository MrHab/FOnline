#if UNITY_EDITOR
using System;
using System.IO;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    // Exercises the ordinary snapshot/loader/death route, without configuring
    // RoaCorpseGrounding or attaching a physical profile from the probe.
    [InitializeOnLoad]
    public static class RoaLanternHybridProbe
    {
        const string Key="Roa.LanternHybridProbe";
        static string Output=>Path.GetFullPath(Path.Combine(Application.dataPath,"../../art/reviews/creature-ragdoll/lantern/live-actor"));
        static RoaLanternHybridProbe()
        {
            EditorApplication.playModeStateChanged+=state=>
            {
                if(state==PlayModeStateChange.EnteredPlayMode && SessionState.GetBool(Key,false))RunPlay();
                if(state==PlayModeStateChange.EnteredEditMode && SessionState.GetBool(Key+".Done",false))
                {
                    SessionState.SetBool(Key+".Done",false);
                    var scenes=JsonConvert.DeserializeObject<SceneSetup[]>(SessionState.GetString(Key+".Scenes","[]"));
                    if(scenes.Length>0)EditorSceneManager.RestoreSceneManagerSetup(scenes);
                    EditorSceneManager.playModeStartScene=AssetDatabase.LoadAssetAtPath<SceneAsset>(SessionState.GetString(Key+".Start",""));
                    if(Application.isBatchMode)EditorApplication.Exit(SessionState.GetInt(Key+".Code",1));
                }
            };
        }
        [MenuItem("Realm of Ashes/Checks/Lantern live hybrid death")]
        public static void RunBatch()
        {
            if(EditorApplication.isPlayingOrWillChangePlaymode)throw new InvalidOperationException("Exit Play Mode first");
            foreach(var scene in EditorSceneManager.GetSceneManagerSetup())
                if(scene.isLoaded && !string.IsNullOrEmpty(scene.path) && SceneManager.GetSceneByPath(scene.path).isDirty)
                    throw new InvalidOperationException("Save open scenes first");
            SessionState.SetString(Key+".Scenes",JsonConvert.SerializeObject(EditorSceneManager.GetSceneManagerSetup()));
            SessionState.SetString(Key+".Start",AssetDatabase.GetAssetPath(EditorSceneManager.playModeStartScene));
            SessionState.SetBool(Key,true);SessionState.SetBool(Key+".Done",false);
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene,NewSceneMode.Single);
            EditorSceneManager.playModeStartScene=null;EditorApplication.EnterPlaymode();
        }
        static void Require(bool ok,string message){if(!ok)throw new InvalidOperationException(message);}
        static async Task Until(Func<bool> condition,int seconds=45)
        {
            DateTime limit=DateTime.UtcNow.AddSeconds(seconds);
            while(!condition())
            {if(DateTime.UtcNow>limit)throw new TimeoutException("Lantern live actor did not reach expected state");await Task.Delay(10);}
        }
        static void Capture(Camera camera,string file,int width,int height)
        {
            var rt=new RenderTexture(width,height,24);var image=new Texture2D(width,height,TextureFormat.RGB24,false);
            var active=RenderTexture.active;var previous=camera.targetTexture;
            try{camera.targetTexture=rt;camera.Render();RenderTexture.active=rt;image.ReadPixels(new Rect(0,0,width,height),0,0);image.Apply();File.WriteAllBytes(Path.Combine(Output,file),image.EncodeToPNG());}
            finally{camera.targetTexture=previous;RenderTexture.active=active;rt.Release();Object.Destroy(image);Object.Destroy(rt);}
        }
        static async void RunPlay()
        {
            SessionState.SetBool(Key,false);Directory.CreateDirectory(Output);
            var report=new JObject{["status"]="RUNNING",["route"]="RoaEnemies.ApplyPublicEnemy; ordinary model loading and death",
                ["candidateSkinAllowed"]=false};
            bool lite=RoaModelUrl.UseLite,candidate=RoaHybridRagdoll.AllowCandidateSkin;float step=Time.captureDeltaTime;
            try
            {
                RoaModelUrl.UseLite=false;RoaHybridRagdoll.AllowCandidateSkin=false;Time.captureDeltaTime=1f/60;
                var floor=GameObject.CreatePrimitive(PrimitiveType.Cube);floor.name="Ground";
                floor.transform.position=new Vector3(10,-.1f,10);floor.transform.localScale=new Vector3(30,.2f,30);
                var material=new Material(Shader.Find("Universal Render Pipeline/Lit"));material.color=new Color(.48f,.47f,.39f);floor.GetComponent<Renderer>().material=material;
                var sun=new GameObject("Sun").AddComponent<Light>();sun.type=LightType.Directional;sun.intensity=1.2f;sun.transform.rotation=Quaternion.Euler(48,-35,0);
                RenderSettings.ambientLight=new Color(.65f,.65f,.65f);
                var camera=new GameObject("Camera").AddComponent<Camera>();camera.tag="MainCamera";camera.transform.position=new Vector3(14,3.3f,5);
                camera.transform.LookAt(new Vector3(10,.65f,10));camera.nearClipPlane=.05f;camera.fieldOfView=36;
                var actors=new GameObject("Actors").AddComponent<RoaEnemies>();
                actors.BaseUrl=new Uri(Path.GetFullPath(Path.Combine(Application.dataPath,"../../public"))+Path.DirectorySeparatorChar).AbsoluteUri.TrimEnd('/');
                actors.ConfigureMovementFx(null,camera);
                var row=new JObject{["id"]="lantern-live-probe",["name"]="Фонарник",["modelKey"]="kromkaLantern",["creatureTypeId"]="lantern",
                    ["visual"]="lantern",["role"]="animal",["x"]=10,["z"]=10,["hp"]=200,["maxHp"]=200,["dead"]=false,["moving"]=false,["hostileToPlayer"]=false};
                actors.ApplyPublicEnemy(row);
                RoaCorpseGrounding grounding=null;
                await Until(()=>{grounding=actors.GetComponentInChildren<RoaCorpseGrounding>();return grounding!=null && grounding.GetComponentInChildren<Animation>()!=null;});
                Transform actor=grounding.transform.parent;var source=grounding.GetComponentInChildren<SkinnedMeshRenderer>().sharedMesh;
                Vector3 authority=actor.position;await Task.Delay(200);Capture(camera,"alive-desktop.png",1600,900);
                row["dead"]=true;row["hp"]=0;actors.ApplyPublicEnemy(row);
                await Until(()=>grounding.Hybrid!=null && grounding.Hybrid.Started);
                Require(grounding.Hybrid.BodyCount==18,"Lantern did not select its 18-part profile");
                await Until(()=>grounding.Hybrid.Settled);
                Require(Vector3.Distance(actor.position,authority)<.001f,"Physical corpse moved server actor root");
                report["bodies"]=grounding.Hybrid.BodyCount;report["seconds"]=grounding.Hybrid.SimulatedSeconds;
                report["jointError"]=grounding.Hybrid.MaximumJointError;report["angularExcess"]=grounding.Hybrid.MaximumAngularExcess;
                Capture(camera,"dead-desktop.png",1600,900);Capture(camera,"dead-mobile.png",844,390);
                row["dead"]=false;row["hp"]=200;actors.ApplyPublicEnemy(row);
                // NPC death is monotonic for an ID: a stale alive packet must
                // not resurrect it. A real NPC respawn has a fresh server ID.
                await Task.Delay(100);
                Require(grounding.Hybrid!=null && grounding.Hybrid.Settled,"Stale alive snapshot reset corpse pose");
                report["staleAliveIgnored"]=true;
                row["id"]="lantern-live-respawn";actors.ApplyPublicEnemy(row);
                RoaCorpseGrounding replacement=null;
                await Until(()=>{foreach(var item in actors.GetComponentsInChildren<RoaCorpseGrounding>())if(item!=grounding && item.GetComponentInChildren<Animation>()!=null){replacement=item;return true;}return false;});
                Require(replacement.Hybrid==null && replacement.GetComponentInChildren<SkinnedMeshRenderer>().sharedMesh==source,
                    "Respawn did not use the original living skin");
                report["respawnUsesOriginalSkin"]=true;report["status"]="PASS";
            }
            catch(Exception error){report["status"]="FAIL";report["error"]=error.ToString();Debug.LogException(error);}
            finally
            {
                RoaModelUrl.UseLite=lite;RoaHybridRagdoll.AllowCandidateSkin=candidate;Time.captureDeltaTime=step;
                report["at"]=DateTime.UtcNow.ToString("o");File.WriteAllText(Path.Combine(Output,"report.json"),report.ToString());
                SessionState.SetInt(Key+".Code",(string)report["status"]=="PASS"?0:1);SessionState.SetBool(Key+".Done",true);EditorApplication.ExitPlaymode();
            }
        }
    }
}
#endif
