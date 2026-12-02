#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using RealmOfAshes.Net;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace RealmOfAshes.EditorTools
{
    [InitializeOnLoad]
    public static class RoaArtifactDirectionProbe
    {
        const string Pending="RoaArtifactDirectionProbe.Pending";
        static RoaArtifactDirectionProbe()
        {
            EditorApplication.playModeStateChanged+=state=>
            {if(state==PlayModeStateChange.EnteredPlayMode && SessionState.GetBool(Pending,false)){SessionState.SetBool(Pending,false);RunAsync();}};
        }
        [MenuItem("Realm of Ashes/Checks/Artifact cursor direction against isolated server")]
        public static void Run()
        {
            if(EditorApplication.isPlayingOrWillChangePlaymode)throw new InvalidOperationException("Stop Play first");
            if(Application.isBatchMode)EditorSceneManager.NewScene(NewSceneSetup.EmptyScene,NewSceneMode.Single);
            SessionState.SetBool(Pending,true);EditorApplication.isPlaying=true;
        }
        static void Need(bool value,string message){if(!value)throw new InvalidOperationException(message);}
        static async Task Wait(Func<bool> ready,string message,float seconds=20)
        {float end=Time.realtimeSinceStartup+seconds;while(!ready()){if(Time.realtimeSinceStartup>end)throw new TimeoutException(message);await Awaitable.NextFrameAsync();}}
        static async void RunAsync()
        {
            string work=Environment.GetEnvironmentVariable("ROA_ARTIFACT_DIRECTION_WORK")??"D:/tmp/kromka-artifact-direction";
            string output=Path.GetFullPath(Path.Combine(Application.dataPath,"../Library/ArtifactDirectionProbe"));Directory.CreateDirectory(output);
            var report=new JObject {["status"]="RUNNING",["startedUtc"]=DateTime.UtcNow.ToString("o"),["casts"]=new JArray()};File.WriteAllText(Path.Combine(output,"report.json"),report.ToString());
            var stage=new GameObject("Artifact direction probe");RenderTexture target=null;Material material=null;
            try
            {
                JObject fixture=JObject.Parse(File.ReadAllText(Path.Combine(work,"unity-fixture.json")));
                var network=new GameObject("Isolated socket");network.transform.SetParent(stage.transform,false);network.SetActive(false);
                var socket=network.AddComponent<RoaSocketClient>();var inventory=network.AddComponent<RoaInventory>();inventory.Socket=socket;inventory.CanvasDriven=true;
                var fx=network.AddComponent<RoaCombatFx>();fx.Configure(socket,null);
                network.SetActive(true);
                var auth=new RoaAuthClient(fixture["baseUrl"].ToString());
                foreach(string key in new[]{"Token","DeviceId","ClientInstanceId"})
                {string field=char.ToLowerInvariant(key[0])+key.Substring(1);typeof(RoaAuthClient).GetProperty(key).SetValue(auth,fixture[field].ToString());}
                socket.Connect(fixture["baseUrl"].ToString(),auth,fixture["characterId"].ToString());
                await Wait(()=>socket.Phase==RoaSocketClient.ConnectionPhase.Joined,"Unity Socket.IO join timed out");
                Need(inventory.ArtifactRecords().Count==4,"Real joined artifact records missing");
                JObject relay=null;socket.OnArtifactAbilityUsed+=payload=>relay=(JObject)payload.DeepClone();
                var cameraObject=new GameObject("Camera");cameraObject.transform.SetParent(stage.transform,false);cameraObject.tag="MainCamera";
                Camera camera=cameraObject.AddComponent<Camera>();camera.orthographic=true;camera.orthographicSize=9;camera.farClipPlane=100;camera.nearClipPlane=.01f;
                camera.clearFlags=CameraClearFlags.SolidColor;camera.backgroundColor=new Color(.1f,.13f,.17f);
                var ground=GameObject.CreatePrimitive(PrimitiveType.Plane);ground.transform.SetParent(stage.transform,false);ground.transform.localScale=Vector3.one*10;
                material=new Material(Shader.Find("Universal Render Pipeline/Lit"));material.SetColor("_BaseColor",new Color(.2f,.21f,.22f));ground.GetComponent<Renderer>().sharedMaterial=material;
                var lightObject=new GameObject("Light");lightObject.transform.SetParent(stage.transform,false);var light=lightObject.AddComponent<Light>();light.type=LightType.Directional;light.intensity=1.3f;light.transform.rotation=Quaternion.Euler(50,-25,0);
                var caster=UnityEngine.Object.Instantiate(RoaApocalypseModels.CharacterOutfit(false,"soldier"),stage.transform,false);
                var sizes=new[]{new Vector2Int(1280,720),new Vector2Int(844,390)};
                string[] types={"spring","vein","warmer","thunderer"};
                for(int index=0;index<types.Length;index++)
                {
                    string type=types[index];Need(RoaInventory.ArtifactUsesDirection(type),"Direction route missing: "+type);
                    await Wait(()=>inventory.ArtifactCooldownSeconds(type)<=0,"Shared cooldown did not expire",8);
                    JObject self=socket.Session.Self;Vector3 from=new Vector3(self["x"].Value<float>(),0,self["z"].Value<float>());
                    Vector3 point=from+new Vector3(index%2==0?9:-9,0,5);Vector3 focus=from+new Vector3(0,.7f,1);
                    caster.transform.position=from;ground.transform.position=from;
                    camera.transform.position=focus+new Vector3(0,14,-12);camera.transform.LookAt(focus);
                    var screens=new JArray();
                    foreach(Vector2Int size in sizes)
                    {
                        if(target!=null){camera.targetTexture=null;target.Release();UnityEngine.Object.Destroy(target);}
                        target=new RenderTexture(size.x,size.y,24);camera.targetTexture=target;camera.aspect=(float)size.x/size.y;
                        Vector2 pixel=camera.WorldToScreenPoint(point);
                        Need(pixel.x>0 && pixel.x<size.x && pixel.y>0 && pixel.y<size.y,"Aim point outside viewport");
                        Need(RoaInventory.TryArtifactGroundPoint(camera.ScreenPointToRay(pixel),camera.farClipPlane,out Vector3 selected),"Ground aim failed");
                        Need(Vector3.Distance(point,selected)<.02f,"Cursor selected different world point");
                        screens.Add(new JObject {["width"]=size.x,["height"]=size.y,["groundError"]=Vector3.Distance(point,selected)});
                    }
                    // A UI click must leave aim active and must not submit a cast.
                    Need(inventory.BeginArtifactAbility(inventory.ArtifactRecord(type)),"Cannot start directional skill: "+inventory.ActionStatus);
                    var ui=new GameObject("UI",typeof(EventSystem));ui.transform.SetParent(stage.transform,false);
                    var canvas=new GameObject("Canvas",typeof(Canvas),typeof(GraphicRaycaster));canvas.transform.SetParent(ui.transform,false);canvas.GetComponent<Canvas>().renderMode=RenderMode.ScreenSpaceOverlay;
                    var button=new GameObject("Button",typeof(RectTransform),typeof(Image),typeof(Button));button.transform.SetParent(canvas.transform,false);var rect=button.GetComponent<RectTransform>();rect.anchorMin=Vector2.zero;rect.anchorMax=Vector2.one;rect.offsetMin=rect.offsetMax=Vector2.zero;
                    await Awaitable.NextFrameAsync();Canvas.ForceUpdateCanvases();Vector2 cursor=camera.WorldToScreenPoint(point);
                    Need(!inventory.TryArtifactAimAtScreen(cursor)&&inventory.IsArtifactAiming&&!inventory.ActionPending,"UI click submitted skill");
                    UnityEngine.Object.Destroy(ui);await Awaitable.NextFrameAsync();
                    Vector2Int inputSize=sizes[index%2];camera.targetTexture=null;target.Release();UnityEngine.Object.Destroy(target);target=new RenderTexture(inputSize.x,inputSize.y,24);camera.targetTexture=target;camera.aspect=(float)inputSize.x/inputSize.y;
                    cursor=camera.WorldToScreenPoint(point);JObject receipt=null;relay=null;
                    typeof(RoaInventory).GetField("_artifactAimCompleted",BindingFlags.NonPublic|BindingFlags.Instance).SetValue(inventory,(Action<JObject>)(ack=>receipt=ack));
                    Need(inventory.TryArtifactAimAtScreen(cursor),"Empty-world click was not submitted: "+type);
                    Need(!inventory.IsArtifactAiming && RoaCombat.ArtifactAimBlocksAttack(false,inventory.ArtifactAimConsumedFrame,Time.frameCount),"Cast click leaked to weapon input");
                    await Wait(()=>receipt!=null&&relay!=null,"Artifact ack/relay timed out");Need(receipt["ok"]?.Value<bool>()==true,"Server refused direction: "+receipt);
                    float expected=Mathf.Atan2(point.x-from.x,point.z-from.z),actual=relay["angle"].Value<float>();
                    Need(Mathf.Abs(Mathf.DeltaAngle(expected*Mathf.Rad2Deg,actual*Mathf.Rad2Deg))<.05f,"Server used facing/target rather than cursor");
                    if(type=="thunderer")Need(((JArray)receipt["hitIds"]).Count==0 && ((JArray)relay["hitPoints"]).Count==0,"Empty fixture acquired an actor");
                    Need(inventory.ArtifactCooldownSeconds(type)>10,"Successful empty cast did not start cooldown");
                    Need(fx.ActiveArtifactVisualCount>0,"Accepted ability has no actual VFX");
                    var row=new JObject {["type"]=type,["status"]="PASS",["inputWidth"]=inputSize.x,["inputHeight"]=inputSize.y,["screens"]=screens,["angle"]=actual,["noTargetRequired"]=true,["uiClickBlocked"]=true};
                    foreach(Vector2Int size in sizes)
                    {
                        camera.targetTexture=null;target.Release();UnityEngine.Object.Destroy(target);target=new RenderTexture(size.x,size.y,24);camera.targetTexture=target;camera.aspect=(float)size.x/size.y;
                        fx.ForceArtifactLowQuality=size.x==844;fx.Clear();fx.PlayArtifactAbility(relay);await Awaitable.NextFrameAsync();
                        // Shader warmup can make this player frame longer than
                        // the bolt's lifetime. Sample after the frame boundary.
                        fx.PreviewArtifactEffects(.23f);
                        if(type=="thunderer")
                        {
                            var bolt=stage.GetComponentsInChildren<LineRenderer>(true).First(l=>l.name.IndexOf("core",StringComparison.OrdinalIgnoreCase)>=0);
                            Vector3 start=bolt.transform.TransformPoint(bolt.GetPosition(0)),end=bolt.transform.TransformPoint(bolt.GetPosition(bolt.positionCount-1));Vector3 delta=end-start;delta.y=0;
                            Need(Vector3.Dot(delta.normalized,new Vector3(point.x-from.x,0,point.z-from.z).normalized)>.99f,"Empty bolt points away from cursor");
                        }
                        Capture(camera,target,Path.Combine(output,type+"-"+size.x+"x"+size.y+".png"));
                    }
                    fx.Clear();((JArray)report["casts"]).Add(row);File.WriteAllText(Path.Combine(output,"report.json"),report.ToString());
                }
                report["status"]="PASS";Debug.Log("[ARTIFACT DIRECTION] PASS: real Unity inventory + Socket.IO, all four directional skills in empty space, desktop/mobile, FX, cooldown and UI guard");
                socket.DisconnectForRetry();
            }
            catch(Exception e){report["status"]="FAIL";report["error"]=e.ToString();Debug.LogException(e);}
            finally
            {
                File.WriteAllText(Path.Combine(output,"report.json"),report.ToString());if(target!=null){target.Release();UnityEngine.Object.Destroy(target);}UnityEngine.Object.Destroy(stage);if(material!=null)UnityEngine.Object.Destroy(material);
                EditorApplication.isPlaying=false;if(Application.isBatchMode)EditorApplication.Exit(report["status"].ToString()=="PASS"?0:1);
            }
        }
        static void Capture(Camera camera,RenderTexture target,string path)
        {
            camera.Render();RenderTexture old=RenderTexture.active;RenderTexture.active=target;var image=new Texture2D(target.width,target.height,TextureFormat.RGB24,false);
            try{image.ReadPixels(new Rect(0,0,target.width,target.height),0,0);image.Apply();File.WriteAllBytes(path,image.EncodeToPNG());}finally{RenderTexture.active=old;UnityEngine.Object.Destroy(image);}
        }
    }
}
#endif
