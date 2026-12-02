#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Real player frames, never PreviewArtifactEffects or a synthetic lifetime tick.</summary>
    [InitializeOnLoad]
    public static class RoaArtifactLifetimeProbe
    {
        const string Pending="RoaArtifactLifetimeProbe.Pending";
        static readonly string[] Types={"spring","vein","node","drop","bloodkin","shell","warmer","sieve","thunderer","husher","anchor","dew","memory"};
        static RoaArtifactLifetimeProbe()
        {
            EditorApplication.playModeStateChanged+=state=>
            {if(state==PlayModeStateChange.EnteredPlayMode && SessionState.GetBool(Pending,false)){SessionState.SetBool(Pending,false);RunAsync();}};
        }
        [MenuItem("Realm of Ashes/Checks/Artifact natural lifetime in Play Mode")]
        public static void Run()
        {
            if(EditorApplication.isPlayingOrWillChangePlaymode)throw new InvalidOperationException("Start outside Play Mode");
            if(Application.isBatchMode)EditorSceneManager.NewScene(NewSceneSetup.EmptyScene,NewSceneMode.Single);
            SessionState.SetBool(Pending,true);EditorApplication.isPlaying=true;
        }
        static void Need(bool value,string message){if(!value)throw new InvalidOperationException(message);}
        static async Task Wait(float seconds)
        {float end=Time.unscaledTime+seconds;while(Time.unscaledTime<end)await Awaitable.NextFrameAsync();}
        static JObject Payload(string type,int index)=>new JObject {
            ["typeId"]=type,["x"]=(index%4-1.5f)*6,["z"]=(index/4-1.5f)*6,
            ["castX"]=(index%4-1.5f)*6-2,["castZ"]=(index/4-1.5f)*6,
            ["targetX"]=(index%4-1.5f)*6+3,["targetZ"]=(index/4-1.5f)*6,
            ["radius"]=2,["durationSeconds"]=1.5f,["playerId"]="lifetime-fixture" };
        static async void RunAsync()
        {
            string output=Path.GetFullPath(Path.Combine(Application.dataPath,"../Library/ArtifactLifetimeProbe"));Directory.CreateDirectory(output);
            var report=new JObject {["status"]="RUNNING",["startedUtc"]=DateTime.UtcNow.ToString("o"),["modes"]=new JArray()};
            File.WriteAllText(Path.Combine(output,"report.json"),report.ToString());
            var stage=new GameObject("Artifact lifetime probe");var owned=new List<UnityEngine.Object>();float beforeTimeScale=Time.timeScale;
            try
            {
                var cameraObject=new GameObject("Camera");cameraObject.transform.SetParent(stage.transform,false);cameraObject.tag="MainCamera";
                Camera camera=cameraObject.AddComponent<Camera>();camera.orthographic=true;camera.orthographicSize=17;camera.farClipPlane=120;
                camera.transform.position=new Vector3(0,30,-28);camera.transform.LookAt(new Vector3(0,1,0));
                camera.clearFlags=CameraClearFlags.SolidColor;camera.backgroundColor=new Color(.09f,.11f,.14f);
                var ground=GameObject.CreatePrimitive(PrimitiveType.Plane);ground.transform.SetParent(stage.transform,false);ground.transform.localScale=Vector3.one*10;
                var material=new Material(Shader.Find("Universal Render Pipeline/Lit"));owned.Add(material);material.SetColor("_BaseColor",new Color(.19f,.2f,.21f));ground.GetComponent<Renderer>().sharedMaterial=material;
                var lightObject=new GameObject("Light");lightObject.transform.SetParent(stage.transform,false);var light=lightObject.AddComponent<Light>();light.type=LightType.Directional;light.intensity=1.5f;light.transform.rotation=Quaternion.Euler(50,-25,0);
                foreach(bool mobile in new[]{false,true})
                {
                    var host=new GameObject(mobile?"Mobile FX":"Desktop FX");host.transform.SetParent(stage.transform,false);
                    var fx=host.AddComponent<RoaCombatFx>();fx.ForceArtifactLowQuality=mobile;
                    var materials=new HashSet<Material>();var roots=new List<GameObject>();
                    // Two batches stay below the actual mobile budget of 12.
                    for(int batch=0;batch<2;batch++)
                    {
                        string[] types=batch==0?Types.Take(7).ToArray():Types.Skip(7).ToArray();
                        foreach(string type in types)
                        {
                            fx.PlayArtifactAbility(Payload(type,Array.IndexOf(Types,type)));
                            var root=host.transform.Find("ArtifactAbility_"+type)?.gameObject;Need(root!=null,"Missing real effect: "+type);roots.Add(root);
                            foreach(var renderer in root.GetComponentsInChildren<Renderer>(true))foreach(var m in renderer.sharedMaterials)materials.Add(m);
                        }
                        Need(fx.ActiveArtifactVisualCount==types.Length,"Incorrect initial count");
                        var layer=host.GetComponentsInChildren<Renderer>(true).First(r=>r.sharedMaterial!=null && r.sharedMaterial.HasProperty("_FxTime"));
                        Material animated=layer.sharedMaterial;float start=animated.GetFloat("_FxTime");
                        await Wait(.12f);
                        Need(animated!=null && animated.GetFloat("_FxTime")>start+.05f,"Actual Update never advances artifact time");
                        if(batch==0)
                        {
                            var shield=host.transform.Find("ArtifactAbility_shell");Need(shield!=null,"Shield absent before its lifetime ends");
                            Capture(camera,mobile?844:1280,mobile?390:720,Path.Combine(output,(mobile?"mobile":"desktop")+"-during.png"));
                        }
                        // Pause gameplay: these cosmetics use unscaled lifetime.
                        Time.timeScale=0f;await Wait(3.6f);await Awaitable.NextFrameAsync();
                        Need(fx.ActiveArtifactVisualCount==0,"Effect never expires on the live Update loop");
                        Need(!host.GetComponentsInChildren<Transform>(true).Any(t=>t.name.StartsWith("ArtifactAbility_",StringComparison.Ordinal)),"Expired effect root remains in scene");
                        Need(roots.All(r=>r==null),"Expired effect object was not destroyed");
                        Need(materials.All(m=>m==null),"Per-cast artifact materials leaked");
                        Time.timeScale=beforeTimeScale;
                    }
                    Capture(camera,mobile?844:1280,mobile?390:720,Path.Combine(output,(mobile?"mobile":"desktop")+"-expired.png"));
                    // Repeated casts and budget eviction must still clean up.
                    for(int i=0;i<30;i++)fx.PlayArtifactAbility(Payload("thunderer",i%13));
                    Need(fx.ActiveArtifactVisualCount<=(mobile?12:24),"Repeated casts exceeded budget");
                    await Wait(1.9f);await Awaitable.NextFrameAsync();Need(fx.ActiveArtifactVisualCount==0,"Repeated bolts left a frozen effect");
                    fx.PlayArtifactAbility(Payload("shell",0));fx.enabled=false;await Awaitable.NextFrameAsync();
                    Need(fx.ActiveArtifactVisualCount==0 && host.transform.Find("ArtifactAbility_shell")==null,"Disabling the renderer retained effects");
                    ((JArray)report["modes"]).Add(new JObject {["mode"]=mobile?"mobile":"desktop",["types"]=new JArray(Types),["naturalExpiry"]="PASS",["materialsDestroyed"]="PASS",["repeatedCasts"]="PASS",["unscaledTime"]="PASS",["disableCleanup"]="PASS"});
                    UnityEngine.Object.Destroy(host);await Awaitable.NextFrameAsync();
                    File.WriteAllText(Path.Combine(output,"report.json"),report.ToString());
                }
                report["status"]="PASS";Debug.Log("[ARTIFACT LIFETIME] PASS: all 13 actual effects, real Update, desktop/mobile, natural expiry, pause, repeat casts, material release and disable cleanup");
            }
            catch(Exception e){report["status"]="FAIL";report["error"]=e.ToString();Debug.LogException(e);}
            finally
            {
                Time.timeScale=beforeTimeScale;File.WriteAllText(Path.Combine(output,"report.json"),report.ToString());UnityEngine.Object.Destroy(stage);foreach(var item in owned)if(item!=null)UnityEngine.Object.Destroy(item);
                EditorApplication.isPlaying=false;if(Application.isBatchMode)EditorApplication.Exit(report["status"].ToString()=="PASS"?0:1);
            }
        }
        static void Capture(Camera camera,int width,int height,string path)
        {
            var target=new RenderTexture(width,height,24);var image=new Texture2D(width,height,TextureFormat.RGB24,false);RenderTexture old=RenderTexture.active;
            try{camera.targetTexture=target;camera.Render();RenderTexture.active=target;image.ReadPixels(new Rect(0,0,width,height),0,0);image.Apply();File.WriteAllBytes(path,image.EncodeToPNG());}
            finally{camera.targetTexture=null;RenderTexture.active=old;UnityEngine.Object.Destroy(target);UnityEngine.Object.Destroy(image);}
        }
    }
}
#endif
