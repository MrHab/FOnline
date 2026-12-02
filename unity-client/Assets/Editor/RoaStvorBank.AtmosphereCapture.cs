#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using Object=UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    public static partial class RoaStvorBank
    {
        static async Task StreetAirDetails(RoaGameBootstrap game)
        {
            const string folder="Logs/StvorAtmosphere";
            var l=game.Lighting;var a=l.GetComponent<RoaStvorStreetAtmosphere>();
            var weather=game.GetComponent<RoaWeather>();var radiation=game.GetComponent<RoaRadiationStorm>();
            bool oldWeather=weather.enabled,oldRadiation=radiation.enabled,oldClock=l.FollowServerWorldHour;
            float oldHour=l.FixedWorldHour;var rig=game.CameraRig;var camera=rig.GetComponent<Camera>();
            bool oldRig=rig.enabled;var oldPosition=rig.transform.position;var oldRotation=rig.transform.rotation;float oldFov=camera.fieldOfView;
            var canvases=Object.FindObjectsByType<Canvas>(FindObjectsSortMode.None).Where(c=>c.enabled&&c.isRootCanvas).ToArray();
            var rows=new JArray();
            try
            {
                weather.enabled=false;radiation.enabled=false;rig.enabled=false;foreach(var c in canvases)c.enabled=false;
                l.FollowServerWorldHour=false;l.FixedWorldHour=16.2f;l.SetRain(0,0,0);l.SetWeather(0,0);l.RefreshStreetPresentation();a.Refresh();
                var rays=a.GetComponentsInChildren<MeshRenderer>().Where(r=>r.enabled&&r.name.StartsWith("Sunlight air")).ToArray();
                Need(rays.Length>0,"No active ray for detail review");
                for(int i=0;i<rays.Length;i++)
                {
                    Vector3 aim=rays[i].bounds.center;
                    Vector3 outward=rays[i].transform.position-new Vector3(-25,rays[i].transform.position.y,40);
                    outward.Normalize();camera.transform.position=aim+outward*9+Vector3.up*1.5f;camera.transform.LookAt(aim);camera.fieldOfView=45;
                    a.Refresh();await Task.Delay(300);
                    await RoaStvorPopulationProbe.Capture(game,1280,720,"ray-detail-"+i+".png",false,folder);
                    var properties=new MaterialPropertyBlock();rays[i].GetPropertyBlock(properties);
                    rows.Add(new JObject{["name"]=rays[i].name,["start"]=V(rays[i].transform.position),["length"]=rays[i].transform.localScale.y,["width"]=rays[i].transform.localScale.x,
                        ["visible"]=rays[i].isVisible,["forcedOff"]=rays[i].forceRenderingOff,["layer"]=rays[i].gameObject.layer,["cameraMask"]=camera.cullingMask,
                        ["shader"]=rays[i].sharedMaterial.shader.name,["alpha"]=properties.GetColor("_BaseColor").a,["sunDirection"]=V(l.Sun.transform.forward)});
                    // Same-camera exclusion proves that the recorded renderer contributes pixels.
                    await RoaStvorPopulationProbe.Capture(game,1280,720,"ray-detail-"+i+"-off.png",false,folder,()=>{foreach(var ray in rays)ray.enabled=false;});
                    a.Refresh();
                }
                await RoaStvorPopulationProbe.Approach(game,new Vector2(-38,25));a.Refresh();await Task.Delay(2500);
                var patch=game.Interaction.Player.transform.position+new Vector3(-3,2.4f,2);
                camera.transform.rotation=Quaternion.Euler(15,-32,0);camera.transform.position=patch-camera.transform.forward*8;a.Refresh();
                Need(a.ParticleCount>0,"No outdoor dust for detail review");
                foreach(bool phone in new[]{false,true})await RoaStvorPopulationProbe.Capture(game,phone?1280:1920,phone?720:1080,"dust-detail-"+(phone?"mobile":"desktop")+".png",phone,folder);
                File.WriteAllText(folder+"/details.json",new JObject{["status"]="PASS_NATIVE_DETAIL_CAPTURE",["rays"]=rows,["particles"]=a.ParticleCount}.ToString());
            }
            finally
            {
                l.FollowServerWorldHour=oldClock;l.FixedWorldHour=oldHour;weather.enabled=oldWeather;radiation.enabled=oldRadiation;l.RefreshStreetPresentation();
                rig.transform.SetPositionAndRotation(oldPosition,oldRotation);camera.fieldOfView=oldFov;rig.enabled=oldRig;
                foreach(var c in canvases)if(c!=null)c.enabled=true;
            }
        }
        static async Task AtmospherePhotos(RoaGameBootstrap game)
        {
            const string folder="Logs/StvorAtmosphere";Directory.CreateDirectory(folder);
            foreach(string name in new[]{"Kromka/Street Air","Kromka/StvorExteriorPanels","Kromka/CivicBrickFinish","Realm of Ashes/Kromka Ground"})
                Need(Shader.Find(name)!=null&&!ShaderUtil.ShaderHasError(Shader.Find(name)),"Shader failed: "+name);
            var l=game.Lighting;var a=l.GetComponent<RoaStvorStreetAtmosphere>();Need(a!=null,"Street air component absent");
            var weather=game.GetComponent<RoaWeather>();bool weatherEnabled=weather.enabled;
            var radiation=game.GetComponent<RoaRadiationStorm>();bool radiationEnabled=radiation!=null&&radiation.enabled;
            var rig=game.CameraRig;var camera=rig.GetComponent<Camera>();bool rigEnabled=rig.enabled;
            Vector3 pos=camera.transform.position;Quaternion rot=camera.transform.rotation;float fov=camera.fieldOfView;
            float hour=l.FixedWorldHour;bool clock=l.FollowServerWorldHour;
            float cloud=l.WeatherCloud,rain=l.WeatherRain,wet=l.GroundWetness,puddle=l.GroundPuddles,mud=l.GroundMud,storm=l.WeatherStorm;
            int quality=QualitySettings.GetQualityLevel();bool mobile=game.MobileControls.ForceVisible;
            var canvases=Object.FindObjectsByType<Canvas>(FindObjectsSortMode.None).Where(c=>c.enabled&&c.isRootCanvas).ToArray();
            var report=new JObject{["status"]="RUNNING",["scope"]="Native Editor paired rendered scene at 100% scale; not WebGL or low-end hardware proof",["variants"]=new JArray()};
            try
            {
                weather.enabled=false;if(radiation!=null)radiation.enabled=false;rig.enabled=false;foreach(var c in canvases)c.enabled=false;
                l.FollowServerWorldHour=false;l.FixedWorldHour=16.2f;l.SetWeather(0,0);l.SetRain(0,0,0);
                camera.transform.rotation=Quaternion.Euler(32,-32,0);camera.transform.position=new Vector3(-28.75f,1.9f,33.25f)-camera.transform.forward*17;camera.fieldOfView=45;
                foreach(bool phone in new[]{false,true})
                {
                    QualitySettings.SetQualityLevel(phone?0:2,true);a.ForceMobileBudget=phone;
                    var pipeline=GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
                    Need(pipeline!=null&&Mathf.Abs(pipeline.renderScale-1)<.001f,"Render scale must stay100%");
                    foreach(bool after in new[]{false,true})
                    {
                        l.StreetPresentationEnabled=after;Shader.SetGlobalFloat("_RoaStreetAuditBaseline",after?0:1);l.RefreshStreetPresentation();a.Refresh();
                        await Task.Delay(1500);
                        string label=(phone?"mobile":"desktop")+(after?"-after":"-before");
                        await RoaStvorPopulationProbe.Capture(game,phone?1280:1920,phone?720:1080,label+".png",phone,folder);
                        var sample=await AtmosphereTiming(camera,phone?1280:1920,phone?720:1080);
                        sample["label"]=label;sample["renderScale"]=pipeline.renderScale;sample["quality"]=QualitySettings.GetQualityLevel();sample["beams"]=a.VisibleBeams;sample["particles"]=a.ParticleCount;
                        ((JArray)report["variants"]).Add(sample);File.WriteAllText(folder+"/runtime.json",report.ToString());
                    }
                }
                QualitySettings.SetQualityLevel(quality,true);a.ForceMobileBudget=false;l.StreetPresentationEnabled=true;
                // State gates use actual live renderers and particles, not source-string assertions.
                var gates=new JArray();report["weatherGates"]=gates;
                foreach(var state in new[]{("night",0f,0f,0f,0f),("overcast",12f,1f,0f,0f),("rain",12f,1f,1f,0f),("storm",12f,0f,0f,1f)})
                {
                    l.FixedWorldHour=state.Item2;l.SetRain(state.Item3,state.Item4,0);l.SetWeather(state.Item5,0);l.RefreshStreetPresentation();a.Refresh();await Task.Delay(400);a.Refresh();
                    Need(a.VisibleBeams==0&&a.ParticleCount==0,"Sun rays/dust survived "+state.Item1);
                    gates.Add(new JObject{["state"]=state.Item1,["beams"]=a.VisibleBeams,["particles"]=a.ParticleCount});
                    await RoaStvorPopulationProbe.Capture(game,1280,720,state.Item1+".png",true,folder);
                }
                l.FixedWorldHour=16.2f;l.SetWeather(0,0);l.SetRain(0,0,0);l.RefreshStreetPresentation();a.Refresh();await Task.Delay(300);
                report["sunnyBeams"]=a.VisibleBeams;
                Need(a.VisibleBeams>0,"No sunlight shaft demonstrated near the real eaves");
                // Straight-on and wide city views expose dirt repetition and fog disagreements.
                foreach(var view in new[]{("civic",new Vector3(-24,2,35),30f,0f,38f),("warehouse",new Vector3(38,4,45),32f,-35f,38f),("housing",new Vector3(-49,1,-17),28f,20f,42f)})
                {
                    camera.transform.rotation=Quaternion.Euler(view.Item5,view.Item4,0);camera.transform.position=view.Item2-camera.transform.forward*view.Item3;
                    await Task.Delay(350);
                    foreach(bool phone in new[]{false,true})await RoaStvorPopulationProbe.Capture(game,phone?1280:1920,phone?720:1080,view.Item1+(phone?"-mobile":"-desktop")+".png",phone,folder);
                }
                await RoaStvorPopulationProbe.Approach(game,new Vector2(-38,25));
                a.Refresh();await Task.Delay(2000);a.Refresh();
                Need(a.ParticleCount>0&&a.ParticleCount<=20,"Outdoor dust not demonstrated within budget");
                report["openPatchParticles"]=a.ParticleCount;
                await RoaStvorPopulationProbe.Approach(game,new Vector2(-29,31));
                l.SetLocalWorldActive(false);a.Refresh();Need(a.VisibleBeams==0&&Shader.GetGlobalVector("_RoaStreetAtmosphere")==Vector4.zero,"Air leaked outside local world");l.SetLocalWorldActive(true);
                report["inactiveWorldCleared"]=true;report["status"]="PASS_NATIVE_VISUAL_AND_WEATHER_GATES";
            }
            catch(Exception error){report["status"]="FAIL";report["error"]=error.ToString();throw;}
            finally
            {
                QualitySettings.SetQualityLevel(quality,true);a.ForceMobileBudget=false;l.StreetPresentationEnabled=true;Shader.SetGlobalFloat("_RoaStreetAuditBaseline",0);
                l.FixedWorldHour=hour;l.FollowServerWorldHour=clock;l.SetWeather(storm,0);l.SetRain(cloud,rain,wet,puddle,mud);l.RefreshStreetPresentation();weather.enabled=weatherEnabled;if(radiation!=null)radiation.enabled=radiationEnabled;
                camera.transform.SetPositionAndRotation(pos,rot);camera.fieldOfView=fov;rig.enabled=rigEnabled;game.MobileControls.ForceVisible=mobile;
                foreach(var c in canvases)if(c!=null)c.enabled=true;
                File.WriteAllText(folder+"/runtime.json",report.ToString());
            }
        }
        static async Task<JObject> AtmosphereTiming(Camera camera,int width,int height)
        {
            var target=new RenderTexture(width,height,24,RenderTextureFormat.ARGB32);var old=camera.targetTexture;bool enabled=camera.enabled;
            var frame=new List<double>();var render=new List<double>();var gpu=new List<double>();var data=new FrameTiming[1];
            try
            {
                camera.enabled=false;camera.targetTexture=target;
                for(int i=0;i<155;i++)
                {
                    int now=Time.frameCount;while(now==Time.frameCount)await Task.Yield();
                    long start=System.Diagnostics.Stopwatch.GetTimestamp();camera.Render();
                    double ms=(System.Diagnostics.Stopwatch.GetTimestamp()-start)*1000d/System.Diagnostics.Stopwatch.Frequency;
                    FrameTimingManager.CaptureFrameTimings();
                    if(i<35)continue;
                    frame.Add(Time.unscaledDeltaTime*1000);render.Add(ms);
                    if(FrameTimingManager.GetLatestTimings(1,data)>0&&data[0].gpuFrameTime>0)gpu.Add(data[0].gpuFrameTime);
                }
                JObject Stats(List<double> xs){xs.Sort();return new JObject{["samples"]=xs.Count,["p50Ms"]=xs[(xs.Count-1)/2],["p95Ms"]=xs[(int)((xs.Count-1)*.95)],["p99Ms"]=xs[(int)((xs.Count-1)*.99)]};}
                return new JObject{["width"]=width,["height"]=height,["editorFrame"]=Stats(frame),["cameraSubmission"]=Stats(render),["gpu"]=gpu.Count>0?Stats(gpu):new JObject{["available"]=false},["drawCalls"]=UnityStats.drawCalls,["triangles"]=UnityStats.triangles};
            }
            finally{camera.enabled=enabled;camera.targetTexture=old;target.Release();Object.DestroyImmediate(target);}
        }
    }
}
#endif
