#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace RealmOfAshes.Editor
{
    public static class RoaArtifactAbilityFxProbe
    {
        private static readonly string[] Types={ "spring","vein","node","drop","bloodkin","shell","warmer",
            "sieve","thunderer","husher","anchor","dew","memory" };
        private const int StageLayer=30;

        private static JObject Payload(string type)
        {
            float radius=type=="memory"?12:type=="vein"?2.5f:type=="node"||type=="bloodkin"||type=="dew"?3:0;
            return new JObject { ["typeId"]=type,["x"]=0,["z"]=0,["castX"]=-4,["castZ"]=0,
                ["radius"]=radius,["durationSeconds"]=5,
                ["hitPoints"]=new JArray(new JObject { ["x"]=3,["z"]=1 },
                    new JObject { ["x"]=5,["z"]=3 },new JObject { ["x"]=2,["z"]=4 }) };
        }
        [MenuItem("Realm of Ashes/Probe/Artifact Ability Effects")]
        public static void Run()
        {
            Shader shader=Resources.Load<Shader>("RealmOfAshes/ArtifactVfx");
            Require(shader!=null && shader.isSupported,"Bundled artifact shader must be supported");
            Require(!ShaderUtil.GetShaderMessages(shader).Any(m=>m.severity.ToString()=="Error"),"Artifact shader compilation failed");
            var host=new GameObject("Artifact VFX contracts");
            int quality=QualitySettings.GetQualityLevel();
            try {
                QualitySettings.SetQualityLevel(Mathf.Min(2,QualitySettings.names.Length-1),false);
                var fx=host.AddComponent<RoaCombatFx>();
                var audio=host.AddComponent<RoaAudio>(); fx.Audio=audio;
                foreach(bool mobile in new[]{false,true}) {
                    fx.ForceArtifactLowQuality=mobile;
                    foreach(string type in Types) {
                        fx.PlayArtifactAbility(Payload(type)); fx.PreviewArtifactEffects(.35f);
                        var root=host.transform.Find("ArtifactAbility_"+type);
                        Require(root!=null,"Missing effect: "+type);
                        var particles=root.GetComponentsInChildren<ParticleSystem>(true);
                        Require(particles.Length>=1,"Missing particle layers: "+type);
                        Require(particles.Sum(p=>p.main.maxParticles)<(mobile?1100:2200),"Particle budget exceeded: "+type);
                        Require(particles.Sum(p=>p.particleCount)>0,"Particles did not simulate: "+type);
                        Require(root.GetComponentsInChildren<Renderer>(true).All(r=>r.sharedMaterial!=null
                            && r.sharedMaterial.shader==shader),"Unexpected placeholder material: "+type);
                        Require(root.GetComponentsInChildren<Collider>(true).Length==0,"VFX added gameplay collision: "+type);
                        if(type=="thunderer") Require(root.GetComponentsInChildren<LineRenderer>(true).Length>=12,"Lightning needs branched core/corona layers");
                        var materials=root.GetComponentsInChildren<Renderer>(true).Select(r=>r.sharedMaterial).ToArray();
                        if(mobile) {
                            Require(materials.All(m=>m.GetFloat("_Mode")!=9),"Mobile must use the cloud fallback");
                            Require(root.GetComponentsInChildren<Light>(true).Length==0,"Mobile must omit spill lights");
                        } else if(type=="dew") {
                            var volume=materials.FirstOrDefault(m=>m.GetFloat("_Mode")==9);
                            Require(volume!=null && volume.GetTexture("_NoiseVolume") is Texture3D,"Desktop cloud requires real density samples");
                        }
                        if(type=="anchor"||type=="vein") Require(root.GetComponentsInChildren<MeshFilter>(true)
                            .Any(m=>m.sharedMesh!=null && m.sharedMesh.name=="Artifact fractured stone")
                            || root.GetComponentsInChildren<ParticleSystemRenderer>(true).Any(r=>r.renderMode==ParticleSystemRenderMode.Mesh),
                            "Impact and anchor must include solid fragments");
                        if(type=="thunderer") {
                            var line=root.GetComponentsInChildren<LineRenderer>(true).First();
                            Vector3 before=line.GetPosition(12); fx.PreviewArtifactEffects(.47f);
                            Require((line.GetPosition(12)-before).sqrMagnitude>.00001f,"Lightning shape must change over time");
                        }
                        fx.Clear(); Require(fx.ActiveArtifactVisualCount==0,"Clear retained active VFX");
                    }
                }
                fx.ShowArtifactEcho(new JArray(new JObject { ["x"]=1,["z"]=2 }),1);
                fx.PreviewArtifactEffects(.25f);
                Require(host.GetComponentsInChildren<Renderer>().Any(r=>r.transform.parent.name=="ArtifactEchoSilhouette"),
                    "Echo silhouette did not appear");
                fx.PreviewArtifactEffects(1.5f);
                Require(!host.GetComponentsInChildren<Renderer>().Any(r=>r.transform.parent.name=="ArtifactEchoSilhouette"),
                    "Echo silhouette outlived its reveal timer");
                fx.Clear();
                Require(audio.ArtifactCueCount==13,"All abilities retain their audio cues");
                Require(!ShaderUtil.GetShaderMessages(shader).Any(m=>m.severity.ToString()=="Error"),"Shader error after all material variants");
                Debug.Log("[ROA VFX] PASS: 13 layered effects, live particles, desktop/mobile budgets, shader, audio and cleanup.");
            } finally { UnityEngine.Object.DestroyImmediate(host); QualitySettings.SetQualityLevel(quality,false); }
        }
        [MenuItem("Realm of Ashes/Probe/Capture Each Artifact Effect")]
        public static void CaptureEach()
        {
            Run();
            string directory=Path.Combine(Path.GetTempPath(),"roa-artifact-vfx-all"); Directory.CreateDirectory(directory);
            var host=new GameObject("Artifact VFX review stage");
            int quality=QualitySettings.GetQualityLevel();
            var owned=new List<UnityEngine.Object>();
            try {
                QualitySettings.SetQualityLevel(Mathf.Min(2,QualitySettings.names.Length-1),false);
                BuildStage(host,owned);
                var fx=host.AddComponent<RoaCombatFx>();
                string[] filter=(Environment.GetEnvironmentVariable("ROA_VFX_CAPTURE_TYPES")??string.Empty).Split(',');
                bool filtered=filter.Any(v=>!string.IsNullOrWhiteSpace(v));
                for(int i=0;i<Types.Length;i++) {
                    string type=Types[i]; if(filtered && !filter.Contains(type))continue;
                    fx.PlayArtifactAbility(Payload(type));
                    if(type=="memory")fx.ShowArtifactEcho(new JArray(new JObject { ["x"]=-4,["z"]=2 },new JObject { ["x"]=5,["z"]=-2 }),3);
                    Capture(host,fx,type,960,640,false,Path.Combine(directory,(i+1).ToString("00")+"-"+type+".png"));
                    float[] phases=type=="node"||type=="drop"||type=="shell"||type=="sieve"||type=="anchor"||type=="dew"
                        ?new[]{.12f,1.2f,5.3f}:new[]{.09f,.38f,1.25f};
                    for(int phase=0;phase<phases.Length;phase++)
                        Capture(host,fx,type,768,512,false,Path.Combine(directory,type+"-phase-"+phase+".png"),phases[phase]);
                    string frames=Path.Combine(directory,type+"-motion"); Directory.CreateDirectory(frames);
                    bool sustained=type=="node"||type=="drop"||type=="shell"||type=="sieve"||type=="anchor"||type=="dew";
                    for(int frame=0;frame<48;frame++) Capture(host,fx,type,768,512,false,
                        Path.Combine(frames,frame.ToString("000")+".png"),.035f+frame/12f*(sustained?1.75f:1));
                    fx.Clear();
                }
                foreach(string type in Types) {
                    if(filtered && !filter.Contains(type))continue;
                    fx.ForceArtifactLowQuality=true; fx.PlayArtifactAbility(Payload(type));
                    Capture(host,fx,type,896,414,true,Path.Combine(directory,"mobile-"+type+".png")); fx.Clear();
                }
                Shader renderedShader=Resources.Load<Shader>("RealmOfAshes/ArtifactVfx");
                Require(!ShaderUtil.GetShaderMessages(renderedShader).Any(m=>m.severity.ToString()=="Error"),
                    "GPU shader compilation failed during review captures");
                Debug.Log("[ROA CAPTURE] GPU PASS; VFX review frames: "+directory);
            } finally {
                UnityEngine.Object.DestroyImmediate(host); foreach(var item in owned)if(item!=null)UnityEngine.Object.DestroyImmediate(item);
                QualitySettings.SetQualityLevel(quality,false);
            }
        }
        public static void CaptureWithCombatRegression()
        {
            CaptureEach();
            Require(EditorApplication.ExecuteMenuItem("Realm of Ashes/Проверить боевые эффекты"),
                "Existing combat presentation probe menu could not be executed");
        }

        private static void BuildStage(GameObject host,List<UnityEngine.Object> owned)
        {
            var ground=GameObject.CreatePrimitive(PrimitiveType.Plane); ground.name="Review concrete floor";
            ground.transform.SetParent(host.transform,false); ground.transform.localScale=Vector3.one*4;
            var material=new Material(Shader.Find("Universal Render Pipeline/Lit")); owned.Add(material);
            material.SetColor("_BaseColor",new Color(.19f,.20f,.21f)); material.SetFloat("_Smoothness",.16f);
            var texture=new Texture2D(128,128,TextureFormat.RGB24,false); owned.Add(texture);
            var pixels=new Color[128*128];
            for(int y=0;y<128;y++)for(int x=0;x<128;x++) {
                float n=Mathf.PerlinNoise(x*.15f,y*.15f)*.18f+Mathf.PerlinNoise(x*.65f,y*.65f)*.12f;
                pixels[y*128+x]=new Color(.55f+n,.56f+n,.58f+n);
            }
            texture.SetPixels(pixels); texture.Apply(); texture.wrapMode=TextureWrapMode.Repeat;
            material.SetTexture("_BaseMap",texture); material.SetTextureScale("_BaseMap",Vector2.one*14);
            ground.GetComponent<Renderer>().sharedMaterial=material;
            var figureMaterial=new Material(Shader.Find("Universal Render Pipeline/Lit")); owned.Add(figureMaterial);
            figureMaterial.SetColor("_BaseColor",new Color(.28f,.30f,.33f)); figureMaterial.SetFloat("_Smoothness",.3f);
            MakeFigure(host.transform,figureMaterial,Vector3.zero);
            MakeFigure(host.transform,figureMaterial,new Vector3(3,0,1));
            var sun=new GameObject("Review key light"); sun.transform.SetParent(host.transform,false);
            Light light=sun.AddComponent<Light>(); light.type=LightType.Directional; light.intensity=1.3f;
            light.color=new Color(.72f,.81f,1f); light.cullingMask=1<<StageLayer;
            sun.transform.rotation=Quaternion.Euler(42,-25,0);
        }
        private static void MakeFigure(Transform parent,Material material,Vector3 position)
        {
            var root=new GameObject("Human scale reference"); root.transform.SetParent(parent,false); root.transform.localPosition=position;
            var body=GameObject.CreatePrimitive(PrimitiveType.Capsule); body.transform.SetParent(root.transform,false);
            body.transform.localPosition=Vector3.up*.95f; body.transform.localScale=new Vector3(.42f,.65f,.32f);
            body.GetComponent<Renderer>().sharedMaterial=material;
            var head=GameObject.CreatePrimitive(PrimitiveType.Sphere); head.transform.SetParent(root.transform,false);
            head.transform.localPosition=Vector3.up*1.74f; head.transform.localScale=Vector3.one*.28f;
            head.GetComponent<Renderer>().sharedMaterial=material;
        }
        private static void Capture(GameObject host,RoaCombatFx fx,string type,int width,int height,bool mobile,string path,float sampleOverride=-1)
        {
            var cameraObject=new GameObject("VFX review camera"); cameraObject.transform.SetParent(host.transform,false); cameraObject.tag="MainCamera";
            var volumeObject=new GameObject("VFX review exposure"); volumeObject.transform.SetParent(host.transform,false); volumeObject.layer=StageLayer;
            var profile=ScriptableObject.CreateInstance<VolumeProfile>();
            var target=new RenderTexture(width,height,24,RenderTextureFormat.ARGBHalf);
            var image=new Texture2D(width,height,TextureFormat.RGB24,false);
            RenderTexture previous=RenderTexture.active;
            try {
                Camera camera=cameraObject.AddComponent<Camera>(); camera.orthographic=true;
                camera.orthographicSize=type=="memory"?9:type=="thunderer"?4.8f:3.8f;
                Vector3 focus=new Vector3(type=="spring"?-1.4f:type=="thunderer"?2.0f:0,.65f,type=="thunderer"?1.6f:0);
                camera.transform.position=focus+new Vector3(0,8,-10); camera.transform.LookAt(focus);
                camera.clearFlags=CameraClearFlags.SolidColor; camera.backgroundColor=new Color(.025f,.035f,.05f);
                camera.cullingMask=1<<StageLayer; camera.allowHDR=true; camera.allowMSAA=false;
                var data=camera.GetUniversalAdditionalCameraData(); data.renderPostProcessing=!mobile; data.volumeLayerMask=1<<StageLayer;
                var volume=volumeObject.AddComponent<Volume>(); volume.isGlobal=true; volume.priority=100; volume.sharedProfile=profile;
                var bloom=profile.Add<Bloom>(true); bloom.intensity.Override(.45f); bloom.threshold.Override(.9f); bloom.scatter.Override(.65f);
                var tone=profile.Add<Tonemapping>(true); tone.mode.Override(TonemappingMode.Neutral);
                foreach(var tr in host.GetComponentsInChildren<Transform>(true))tr.gameObject.layer=StageLayer;
                float sample=type=="thunderer"?.23f:type=="dew"||type=="node"||type=="drop"||type=="sieve"||type=="shell"?1.15f:.32f;
                fx.PreviewArtifactEffects(sampleOverride>=0?sampleOverride:sample);
                camera.targetTexture=target; VolumeManager.instance.Update(camera.transform,1<<StageLayer);
                camera.Render(); camera.Render(); RenderTexture.active=target;
                image.ReadPixels(new Rect(0,0,width,height),0,0); image.Apply(); File.WriteAllBytes(path,image.EncodeToPNG());
                camera.targetTexture=null;
            } finally {
                RenderTexture.active=previous; UnityEngine.Object.DestroyImmediate(cameraObject);
                UnityEngine.Object.DestroyImmediate(volumeObject); UnityEngine.Object.DestroyImmediate(profile);
                UnityEngine.Object.DestroyImmediate(target); UnityEngine.Object.DestroyImmediate(image);
            }
        }
        private static void Require(bool value,string message) { if(!value)throw new InvalidOperationException(message); }
    }
}
#endif
