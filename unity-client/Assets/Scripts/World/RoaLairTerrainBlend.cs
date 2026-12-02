using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace RealmOfAshes.World
{
    /// <summary>Soil profiles preserve imported geometry and non-earth materials.</summary>
    public sealed class RoaLairTerrainBlend : MonoBehaviour
    {
        const string Keyword="_KROMKA_LAIR_BLEND";
        static JObject _settings;
        readonly List<Object> _owned=new List<Object>();
        readonly List<(Renderer renderer,int slot)> _bindings=new List<(Renderer,int)>();
        MaterialPropertyBlock _weather;Renderer _ground;
        public int BlendedMaterials=>_bindings.Count;
        public int ContactVertexCount {get;private set;}
        public int NativeVertexCount {get;private set;}
        public int ProtectedMaterials {get;private set;}
        public static bool CaptureWithoutBlend {get;set;}
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void Reset(){_settings=null;CaptureWithoutBlend=false;}
        void Awake()=>_weather=new MaterialPropertyBlock();
        public static JObject SettingsFor(string id,string species)
        {
            if(_settings==null){var asset=Resources.Load<TextAsset>("RealmOfAshes/LairTerrainBlend");_settings=asset!=null?JObject.Parse(asset.text):new JObject();}
            if(!(_settings["profiles"]?[species] is JObject profile))return null;
            var settings=(JObject)profile.DeepClone();
            if(_settings["sites"]?[id] is JObject site)settings.Merge(site,new JsonMergeSettings{MergeArrayHandling=MergeArrayHandling.Replace});
            settings["speciesId"]=species;return settings;
        }
        public static void Apply(string id,string species,GameObject model,Transform pose)
        {
            if(CaptureWithoutBlend)return;
            JObject settings=SettingsFor(id,species);if(settings==null)return;
            var loader=FindFirstObjectByType<RoaLocationLoader>();
            Renderer ground=loader?.CurrentGroundRenderer??FindFirstObjectByType<RoaUnityLocationScene>()?.GroundRenderer;
            var terrain=FindObjectsByType<RoaLocalTerrain>(FindObjectsSortMode.None).FirstOrDefault(t=>t.GroundRenderer==ground);
            if(ground==null||terrain==null||ground.sharedMaterial?.shader.name!=RoaGroundTextures.ShaderName){Debug.LogWarning("[ROA] Lair soil blend has no prepared ground: "+id);return;}
            model.AddComponent<RoaLairTerrainBlend>().Initialize(ground,terrain,pose,settings);
        }
        void Initialize(Renderer ground,RoaLocalTerrain terrain,Transform pose,JObject settings)
        {
            _ground=ground;
            JObject contract=RoaLairModels.Find(settings["speciesId"].Value<string>());
            JArray min=(JArray)contract["bounds"]["min"],max=(JArray)contract["bounds"]["max"];
            Vector2 center=new Vector2((min[0].Value<float>()+max[0].Value<float>())*.5f,(min[2].Value<float>()+max[2].Value<float>())*.5f);
            Vector2 half=new Vector2((max[0].Value<float>()-min[0].Value<float>())*.5f,(max[2].Value<float>()-min[2].Value<float>())*.5f);
            string[] included=((JArray)settings["materials"]).Values<string>().ToArray();
            foreach(var filter in GetComponentsInChildren<MeshFilter>(true))
            {
                Mesh source=filter.sharedMesh;var renderer=filter.GetComponent<Renderer>();
                if(source==null||!source.isReadable||renderer==null||source.uv.Length!=source.vertexCount)continue;
                Material[] materials=renderer.sharedMaterials;var slots=new Profile[materials.Length];
                for(int slot=0;slot<materials.Length;slot++)
                {
                    Material original=materials[slot];
                    if(original==null||!included.Any(n=>original.name.IndexOf(n,System.StringComparison.OrdinalIgnoreCase)>=0)){ProtectedMaterials++;continue;}
                    var row=(JObject)settings.DeepClone();
                    if(settings["materialOverrides"] is JObject overrides)foreach(var rule in overrides.Properties())
                        if(original.name.IndexOf(rule.Name,System.StringComparison.OrdinalIgnoreCase)>=0)row.Merge(rule.Value,new JsonMergeSettings{MergeArrayHandling=MergeArrayHandling.Replace});
                    slots[slot]=new Profile(row);
                }
                if(!slots.Any(p=>p!=null))continue;
                Vector3[] vertices=source.vertices,normals=source.normals;
                var vertexProfiles=new Profile[vertices.Length];var protectedVertices=new bool[vertices.Length];
                for(int sub=0;sub<source.subMeshCount;sub++)
                {
                    Profile profile=slots[Mathf.Min(sub,slots.Length-1)];
                    foreach(int index in source.GetIndices(sub))if(profile==null)protectedVertices[index]=true;else vertexProfiles[index]=profile;
                }
                var mapped=new Vector2[vertices.Length];var weights=new List<Vector3>(vertices.Length);var soilNormals=new List<Vector3>(vertices.Length);
                for(int i=0;i<vertices.Length;i++)
                {
                    Vector3 world=filter.transform.TransformPoint(vertices[i]),local=pose.InverseTransformPoint(world);
                    Profile p=protectedVertices[i]?null:vertexProfiles[i];float native=1,materialNative=1;Vector3 soilWorldNormal=Vector3.up;
                    if(p!=null)
                    {
                        float radius=new Vector2((local.x-center.x)/half.x,(local.z-center.y)/half.y).magnitude;
                        float height=Mathf.Max(0,world.y-RoaZoneReliefProjection.GroundHeightAt(world.x,world.z));
                        float noise=(Mathf.PerlinNoise(world.x*p.noiseScale+37,world.z*p.noiseScale+19)-.5f)*p.noiseStrength;
                        float rim=Smooth(p.rimInner,p.rimOuter,radius+noise)*(1-Smooth(p.rimHeightStart,p.rimHeightEnd,height));
                        float contact=(1-Smooth(p.contactStart,p.contactEnd,height+noise*.5f))*p.contactStrength;
                        native=1-Mathf.Max(rim,contact);
                        if(p.protectCoreRadius>0)native=Mathf.Max(native,(1-Smooth(p.protectCoreRadius,p.protectCoreRadius+.18f,radius))*Smooth(.05f,p.protectCoreHeight,height));
                        if(normals.Length==vertices.Length)
                        {
                            const float step=.2f;
                            float dx=RoaZoneReliefProjection.GroundHeightAt(world.x+step,world.z)-RoaZoneReliefProjection.GroundHeightAt(world.x-step,world.z);
                            float dz=RoaZoneReliefProjection.GroundHeightAt(world.x,world.z+step)-RoaZoneReliefProjection.GroundHeightAt(world.x,world.z-step);
                            soilWorldNormal=new Vector3(-dx,2*step,-dz).normalized;
                        }
                        materialNative=native;
                        if(p.materialContactEnd>0)
                        {
                            float materialRim=Smooth(p.materialRimInner,p.materialRimOuter,radius+noise)*(1-Smooth(p.materialRimHeightStart,p.materialRimHeightEnd,height));
                            float materialContact=(1-Smooth(p.contactStart,p.materialContactEnd,height+noise*.5f))*p.contactStrength;
                            materialNative=1-Mathf.Max(materialRim,materialContact);
                            if(p.protectCoreRadius>0)materialNative=Mathf.Max(materialNative,(1-Smooth(p.protectCoreRadius,p.protectCoreRadius+.18f,radius))*Smooth(.05f,p.protectCoreHeight,height));
                        }
                        if(native<.02f)ContactVertexCount++;if(native>.98f)NativeVertexCount++;
                    }
                    mapped[i]=terrain.SurfaceUv(world);weights.Add(new Vector3(materialNative,native,p!=null&&p.shadowContactFade?materialNative:1));soilNormals.Add(soilWorldNormal);
                }
                Mesh mesh=Instantiate(source);mesh.name=source.name+" soil contact";
                mesh.uv2=mapped;mesh.SetUVs(2,weights);mesh.SetUVs(3,soilNormals);
                // The blend owns UV2/UV3, never the source's vertex colours or UV0.
                filter.sharedMesh=mesh;_owned.Add(mesh);
                for(int slot=0;slot<materials.Length;slot++)
                {
                    Profile p=slots[slot];if(p==null)continue;Material original=materials[slot];
                    var material=new Material(ground.sharedMaterial){name="Lair soil blend: "+original.name};material.EnableKeyword(Keyword);material.SetFloat("_Cull",p.doubleSided?0:2);
                    material.SetTexture("_LairAlbedo",Texture(original,"baseColorTexture","_BaseMap")??original.mainTexture??Texture2D.whiteTexture);
                    Color tint=original.HasProperty("baseColorFactor")?original.GetColor("baseColorFactor"):original.HasProperty("_BaseColor")?original.GetColor("_BaseColor"):Color.white;
                    material.SetColor("_LairTint",tint);material.SetColor("_LairToneTint",p.tint);
                    material.SetVector("_LairToneHeights",new Vector4(p.toneStart,p.toneEnd,0,0));
                    material.SetFloat("_LairSaturation",p.saturation);material.SetFloat("_LairPatchStrength",p.patchStrength);material.SetFloat("_LairGrainStrength",p.grainStrength);
                    material.SetMatrix("_LairWorldToLocal",pose.worldToLocalMatrix);material.SetVector("_LairMouth",new Vector4(p.mouth.x,p.mouth.y,p.mouth.z,p.trailLength));
                    material.SetFloat("_LairTrailOffset",p.trailOffset);material.SetFloat("_LairTrailEnd",p.trailEnd);
                    material.SetFloat("_LairWearStrength",p.wearStrength);material.SetFloat("_LairTrackStrength",p.trackStrength);material.SetFloat("_LairTrackStyle",p.trackStyle);material.SetFloat("_LairTrailDirection",p.trailDirection);
                    Texture normal=Texture(original,"normalTexture","_BumpMap");if(normal!=null)material.SetTexture("_LairNormal",normal);
                    Texture roughness=Texture(original,"metallicRoughnessTexture","_MetallicGlossMap");if(roughness!=null)material.SetTexture("_LairRoughnessMap",roughness);
                    material.SetFloat("_LairNormalScale",original.HasProperty("normalScale")?original.GetFloat("normalScale"):1);
                    material.SetFloat("_LairRoughness",Mathf.Max(p.roughness,original.HasProperty("roughnessFactor")?original.GetFloat("roughnessFactor"):.91f));
                    materials[slot]=material;_owned.Add(material);_bindings.Add((renderer,slot));
                }
                renderer.sharedMaterials=materials;
            }
        }
        sealed class Profile
        {
            public float rimInner,rimOuter,rimHeightStart,rimHeightEnd,contactStart,contactEnd,contactStrength,noiseScale,noiseStrength,protectCoreRadius,protectCoreHeight;
            public bool shadowContactFade;
            public float materialContactEnd,materialRimInner,materialRimOuter,materialRimHeightStart,materialRimHeightEnd;
            public float saturation,patchStrength,grainStrength,roughness,toneStart,toneEnd,wearStrength,trackStrength,trackStyle,trailDirection,trailOffset,trailLength,trailEnd;
            public Color tint;public Vector3 mouth;public bool doubleSided;
            public Profile(JObject s)
            {
                doubleSided=s["doubleSided"]?.Value<bool>()??false;
                shadowContactFade=s["shadowContactFade"]?.Value<bool>()??false;
                materialContactEnd=F(s,"materialContactEnd");materialRimInner=F(s,"materialRimInner");materialRimOuter=F(s,"materialRimOuter");materialRimHeightStart=F(s,"materialRimHeightStart");materialRimHeightEnd=F(s,"materialRimHeightEnd");
                rimInner=F(s,"rimInner");rimOuter=F(s,"rimOuter");rimHeightStart=F(s,"rimHeightStart");rimHeightEnd=F(s,"rimHeightEnd");contactStart=F(s,"contactStart");contactEnd=F(s,"contactEnd");contactStrength=F(s,"contactStrength",1);
                noiseScale=F(s,"noiseScale");noiseStrength=F(s,"noiseStrength");protectCoreRadius=F(s,"protectCoreRadius");protectCoreHeight=F(s,"protectCoreHeight");
                saturation=F(s,"saturation",1);patchStrength=F(s,"patchStrength");grainStrength=F(s,"grainStrength");roughness=F(s,"roughness",.95f);toneStart=F(s,"nativeToneStart",1000);toneEnd=F(s,"nativeToneEnd",1001);
                wearStrength=F(s,"wearStrength",1);trackStrength=F(s,"trackStrength",1);trackStyle=F(s,"trackStyle");trailDirection=F(s,"trailDirection",1);trailOffset=F(s,"trailOffset",1.9f);trailLength=F(s,"trailLength",2.2f);trailEnd=F(s,"trailEnd",3.8f);
                var c=(JArray)s["tint"];tint=new Color(c[0].Value<float>(),c[1].Value<float>(),c[2].Value<float>());
                var m=(JObject)s["mouth"];mouth=new Vector3(F(m,"x"),F(m,"z"),F(m,"halfWidth",1));
            }
        }
        static float F(JObject s,string key,float fallback=0)=>s[key]?.Value<float>()??fallback;
        static Texture Texture(Material m,string a,string b)=>m.HasProperty(a)?m.GetTexture(a):m.HasProperty(b)?m.GetTexture(b):null;
        static float Smooth(float a,float b,float v)=>Mathf.SmoothStep(0,1,Mathf.InverseLerp(a,b,v));
        void LateUpdate(){if(_ground==null)return;_ground.GetPropertyBlock(_weather,0);foreach(var b in _bindings)if(b.renderer!=null)b.renderer.SetPropertyBlock(_weather,b.slot);}
        void OnDestroy(){foreach(var asset in _owned)if(asset!=null){if(Application.isPlaying)Destroy(asset);else DestroyImmediate(asset);}}
    }
}
