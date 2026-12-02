using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using UnityEngine;
using UnityEngine.Rendering;

namespace RealmOfAshes.Game
{
    public sealed partial class RoaCombatFx
    {
        private sealed class ArtifactLayer
        {
            public Transform Transform;
            public Material Material;
            public Vector3 StartScale, EndScale, StartPosition;
            public float Delay, Duration, Spin, Rise;
            public bool Billboard, Sustain;
        }
        private sealed class ArtifactRibbon
        {
            public LineRenderer Line;
            public float Radius, Height, Turns, Phase, Speed;
            public bool Inward;
        }
        private sealed class ArtifactBolt
        {
            public LineRenderer Core, Corona;
            public readonly List<LineRenderer> Branches = new List<LineRenderer>();
            public Vector3 From, To;
            public float Delay;
            public int Seed;
            public bool Smooth;
        }
        private sealed class ArtifactVisual
        {
            public GameObject Root;
            public readonly List<Material> Materials = new List<Material>();
            public readonly List<ArtifactLayer> Layers = new List<ArtifactLayer>();
            public readonly List<ParticleSystem> Particles = new List<ParticleSystem>();
            public readonly List<ArtifactRibbon> Ribbons = new List<ArtifactRibbon>();
            public readonly List<ArtifactBolt> Bolts = new List<ArtifactBolt>();
            public Light Light;
            public float Started, Life, Hold, LightPeak;
            public string FollowId;
        }
        private readonly List<ArtifactVisual> _artifactVisuals = new List<ArtifactVisual>();
        private Shader _artifactShader;
        public int ActiveArtifactVisualCount { get { return _artifactVisuals.Count; } }
        public bool ForceArtifactLowQuality { get; set; }
        private bool ArtifactLowQuality { get { return ForceArtifactLowQuality || Application.isMobilePlatform || QualitySettings.GetQualityLevel() < 2; } }

        public void PlayArtifactAbility(JObject payload)
        {
            string kind = payload?["typeId"]?.ToString() ?? string.Empty;
            if (string.IsNullOrEmpty(kind)) return;
            if (_artifactShader == null) _artifactShader = Resources.Load<Shader>("RealmOfAshes/ArtifactVfx");
            if (_artifactShader == null) return;
            float x = payload["x"]?.Value<float>() ?? 0f, z = payload["z"]?.Value<float>() ?? 0f;
            Vector3 center = new Vector3(x, RoaZoneReliefProjection.GroundHeightAt(x, z, 0f) + 0.06f, z);
            Audio?.PlayArtifactAbility(kind, center);
            if (Fog != null && _socket?.Session?.Id != payload["playerId"]?.ToString() && !Fog.IsVisible(center)) return;
            float duration = Mathf.Clamp(payload["durationSeconds"]?.Value<float>() ?? 5f, .5f, 15f);
            float radius = Mathf.Clamp(payload["radius"]?.Value<float>() ?? 3f, 1f, 12f);
            var fx = new ArtifactVisual { Root = new GameObject("ArtifactAbility_" + kind),
                Started = Time.unscaledTime, Hold = duration, Life = duration + 1.6f };
            fx.Root.transform.SetParent(transform, false); fx.Root.transform.position = center;
            Color cyan = new Color(.12f,.65f,1f), gold = new Color(1f,.56f,.12f), violet = new Color(.45f,.12f,1f);
            Vector3 cast = new Vector3((payload["castX"]?.Value<float>() ?? x) - x, 0,
                (payload["castZ"]?.Value<float>() ?? z) - z);
            switch (kind)
            {
                case "spring":
                    fx.Hold=.7f; fx.Life=2.2f;
                    PortalLayer(fx,"Arrival vortex",Vector3.zero,cyan,1.25f);
                    PortalLayer(fx,"Departure tear",cast,cyan,.95f);
                    for(int j=0;j<4;j++) Bolt(fx,"Displacement filament"+j,cast+Vector3.up*(.6f+j*.22f),
                        Vector3.up*(.6f+j*.22f),cyan,j*.025f,j+11,true);
                    Particles(fx,"Ionized arrival spray",8,cyan,64,.075f,2f,.8f,.55f,.12f,1.2f,true);
                    Particles(fx,"Cold vapor",1,new Color(.15f,.31f,.42f),12,.95f,.5f,1.3f,.8f,.15f,.35f);
                    Spill(fx,cyan,3f); break;
                case "vein":
                    fx.Hold=.5f; fx.Life=2.7f;
                    Wave(fx,"Seismic pressure front",new Color(.46f,.35f,.23f),radius*1.2f,.08f,.65f);
                    Ground(fx,"Molten ground fractures",5,new Color(.9f,.23f,.055f)*2f,radius,.12f,1.8f);
                    MovementWake(fx,cast);
                    Debris(fx,"Fractured rock ejecta",24,.17f,4.3f,.35f);
                    Particles(fx,"Ejected earth",9,new Color(.30f,.23f,.17f),18,1.1f,1.7f,1.8f,radius*.65f,.12f,1.25f);
                    Particles(fx,"Ballistic hot grit",8,gold,100,.055f,4.5f,1.1f,.5f,.1f,2.5f,true);
                    Flash(fx,"Impact flash",gold,2.1f,.10f,.25f);
                    Ribbons(fx,"Residual compression",gold,2,radius*.8f,.3f,.2f,false);
                    Spill(fx,gold,4.5f); break;
                case "node":
                    Ground(fx,"Negative gravity pool",7,violet*.65f,radius,0,duration,true);
                    Ground(fx,"Field boundary",3,violet*.55f,radius,0,duration,true);
                    Ribbons(fx,"Suspended gravity streams",violet,4,radius*.85f,1.4f,1.2f,true);
                    ParticleSystem suspended=Particles(fx,"Slow suspended dust",8,new Color(.55f,.3f,1f),85,.045f,.15f,2f,radius*.8f,duration,.12f);
                    Flow(suspended,-.16f,-.72f,.13f);
                    ParticleSystem stones=Particles(fx,"Levitating gravity fragments",10,new Color(.21f,.16f,.29f),18,.085f,.03f,3f,radius*.72f,duration,.16f);
                    var floating=stones.main; floating.gravityModifier=0;
                    Flow(stones,-.05f,-.44f,.13f);
                    Particles(fx,"Viscous ground haze",9,new Color(.16f,.10f,.25f),14,1.7f,.12f,2.2f,radius*.65f,duration,.1f);
                    Spill(fx,violet,1.5f); break;
                case "drop":
                    fx.FollowId=payload["playerId"]?.ToString();
                    Color healing=new Color(.11f,.9f,.58f);
                    Ribbons(fx,"Regenerative helix",healing,1,.65f,2.1f,.8f,false);
                    ParticleSystem droplets=Particles(fx,"Condensing healing droplets",8,healing,75,.075f,.1f,1.7f,1.0f,duration,1.1f,true);
                    Flow(droplets,-.52f,.48f,1.05f);
                    for(int j=0;j<4;j++)Wave(fx,"Regenerative heartbeat "+j,healing*.55f,1.1f,.2f+j*1.05f,.8f);
                    Particles(fx,"Cool healing mist",1,new Color(.12f,.42f,.3f),18,.7f,.1f,1.5f,.7f,duration,.6f);
                    Ground(fx,"Healing water ripples",7,healing,.95f,0,duration,true);
                    Spill(fx,healing,1.1f); break;
                case "bloodkin":
                    fx.Hold=.65f; fx.Life=2.2f;
                    Color blood=new Color(.9f,.015f,.055f);
                    Wave(fx,"Blood pressure shock",blood*.55f,radius,.03f,.6f);
                    ParticleSystem bloodSpray=Particles(fx,"Blood spray",8,blood,110,.095f,.05f,1.25f,.5f,.1f,.2f,true);
                    var bloodMotion=bloodSpray.velocityOverLifetime;
                    bloodMotion.radial=new ParticleSystem.MinMaxCurve(1,new AnimationCurve(new Keyframe(0,4.8f),
                        new Keyframe(.3f,2.4f),new Keyframe(.7f,-4.2f),new Keyframe(1,-6f)));
                    bloodMotion.orbitalY=.45f;
                    Particles(fx,"Crimson aerosol",1,new Color(.36f,.025f,.04f),24,.8f,1f,1.5f,1.2f,.15f,.5f);
                    Ribbons(fx,"Returning blood tendrils",blood,5,radius*.8f,1.3f,.7f,true);
                    Flash(fx,"Vital surge",blood,1.6f,.03f,.28f); Spill(fx,blood,2f); break;
                case "shell":
                    fx.FollowId=payload["playerId"]?.ToString();
                    Shell(fx,"Layered hex barrier",gold,1.3f,2.65f,duration);
                    Shell(fx,"Inner spectral membrane",new Color(.2f,.55f,1f),1.16f,2.4f,duration,.16f);
                    Ribbons(fx,"Shield assembly filaments",gold,3,1.15f,2.4f,.55f,false);
                    ParticleSystem shieldMotes=Particles(fx,"Shield surface sparks",8,gold,55,.045f,.03f,1.2f,1.15f,duration,0);
                    shieldMotes.transform.localPosition=Vector3.up*1.3f;
                    var shieldShape=shieldMotes.shape; shieldShape.radiusThickness=0; shieldShape.scale=new Vector3(1,1.1f,1);
                    Flow(shieldMotes,0,.55f,0);
                    Wave(fx,"Shield deployment",gold,1.65f,0,.65f); Spill(fx,gold,1.6f); break;
                case "warmer":
                    fx.Root.transform.rotation=Quaternion.Euler(0,(payload["angle"]?.Value<float>() ?? 0)*Mathf.Rad2Deg,0);
                    fx.Hold=.7f; fx.Life=2.1f;
                    FlameCone(fx,gold);
                    Particles(fx,"Hot ember fallout",8,new Color(1f,.25f,.025f),100,.06f,2f,1.4f,.6f,.35f,1.6f,true);
                    Ground(fx,"Thermal scorch",1,new Color(.12f,.075f,.04f),2.2f,.15f,1.7f);
                    Flash(fx,"Ignition core",new Color(1f,.65f,.18f),1.8f,.0f,.3f);
                    Spill(fx,new Color(1f,.28f,.03f),4f); break;
                case "sieve":
                    fx.FollowId=payload["playerId"]?.ToString();
                    Color filter=new Color(.48f,.95f,.18f);
                    for(int j=0;j<3;j++) {
                        float size=1.65f-j*.15f;
                        Plane(fx,"Filtration membrane "+j,7,filter*.28f,new Vector3(0,.35f+j*.55f,0),
                            Vector3.one*size,Vector3.one*size,.1f+j*.12f,duration-.4f,true,true);
                    }
                    Ribbons(fx,"Filtration currents",filter,1,.8f,2f,1.3f,false);
                    ParticleSystem clean=Particles(fx,"Purified particles",8,new Color(.32f,.9f,.64f),65,.045f,.05f,1.7f,.8f,duration,1.1f);
                    Flow(clean,-.24f,1.8f,1.1f);
                    ParticleSystem dirty=Particles(fx,"Expelled contamination",1,new Color(.3f,.27f,.11f),22,.42f,.05f,1.2f,1.3f,duration,.2f);
                    Flow(dirty,-.65f,-.9f,.15f);
                    Spill(fx,filter,1f); break;
                case "thunderer":
                    fx.Hold=.7f; fx.Life=1.5f;
                    Vector3 previous=Vector3.up*1.3f;
                    JArray hits=payload["hitPoints"] as JArray;
                    if(hits==null || hits.Count==0) {
                        float angle=payload["angle"]?.Value<float>()??0f;
                        hits=new JArray(new JObject { ["x"]=payload["targetX"]?.Value<float>()??x+Mathf.Sin(angle)*3f,
                            ["z"]=payload["targetZ"]?.Value<float>()??z+Mathf.Cos(angle)*3f });
                    }
                    for(int j=0;j<Mathf.Min(4,hits.Count);j++) {
                        Vector3 end=new Vector3((hits[j]?["x"]?.Value<float>()??x)-x,1.15f,(hits[j]?["z"]?.Value<float>()??z)-z);
                        Bolt(fx,"Chain discharge "+j,previous,end,cyan,j*.07f,71+j*13);
                        ParticleSystem sparks=Particles(fx,"Contact sparks "+j,8,cyan,32,.055f,3f,.55f,.15f,.1f,1f,true);
                        sparks.transform.localPosition=end;
                        var contact=sparks.main; contact.startDelay=j*.07f;
                        Flash(fx,"Arc contact "+j,cyan,.48f,j*.07f,.28f,end);
                        Plane(fx,"Ionized contact scar "+j,5,cyan*.6f,new Vector3(end.x,.045f,end.z),
                            Vector3.one*.35f,Vector3.one*.95f,j*.07f,.7f,true);
                        previous=end;
                    }
                    Spill(fx,cyan,4f); break;
                case "husher":
                    fx.Hold=.7f; fx.Life=2f;
                    Color dusk=new Color(.23f,.28f,.52f);
                    ParticleSystem vanishing=Particles(fx,"Collapsing smoke silhouette",9,new Color(.12f,.14f,.20f),24,1.05f,.02f,1.4f,1.1f,.2f,.3f);
                    Flow(vanishing,-1.2f,1.1f,.18f);
                    Ribbons(fx,"Imploding veil",dusk,3,1.35f,2.3f,1.6f,true);
                    PhaseHusk(fx,dusk);
                    Particles(fx,"Dissolving silhouette motes",8,dusk,70,.035f,.8f,1.1f,.8f,.1f,.8f);
                    Ground(fx,"Negative pressure ripple",7,dusk,1.7f,0,1.0f); break;
                case "anchor":
                    fx.FollowId=payload["playerId"]?.ToString();
                    Color steel=new Color(.17f,.42f,.85f);
                    Ground(fx,"Ground binding fractures",5,steel*2f,1.7f,0,duration,true);
                    Ribbons(fx,"Anchor tension bands",steel,2,1.05f,.45f,.3f,false);
                    for(int j=0;j<4;j++) {
                        float a=j*Mathf.PI*.5f+.78f;
                        Vector3 p=new Vector3(Mathf.Cos(a)*1.1f,.15f,Mathf.Sin(a)*1.1f);
                        StoneShard(fx,"Anchored mineral spike "+j,p,duration,j);
                        Flash(fx,"Mineral binding flash "+j,steel,.4f,j*.035f,.3f,p);
                        AnchorTether(fx,p,steel,j);
                    }
                    Particles(fx,"Compressed mineral dust",1,new Color(.2f,.23f,.27f),20,.55f,.2f,1.3f,1.2f,duration,.12f);
                    ParticleSystem mineralMotes=Particles(fx,"Anchor metallic motes",8,steel,35,.04f,.02f,1f,1f,duration,.0f);
                    Flow(mineralMotes,-.55f,.12f,-.18f);
                    Wave(fx,"Anchor impact pressure",steel,2f,0,.7f); Spill(fx,steel,1.2f); break;
                case "dew":
                    Color acid=new Color(.25f,.8f,.075f);
                    Ground(fx,"Corrosive wet pool",7,acid*.5f,radius,0,duration,true);
                    Particles(fx,"Dense corrosive cloud",9,new Color(.15f,.30f,.065f),16,2.1f,.18f,2.4f,radius*.70f,duration,.18f);
                    Particles(fx,"Luminous acid vapor",9,new Color(.16f,.50f,.075f),9,1.45f,.12f,1.8f,radius*.65f,duration,.5f);
                    Particles(fx,"Condensed acid droplets",8,acid,90,.04f,.08f,1.5f,radius*.8f,duration,-.35f,true);
                    Particles(fx,"Torn cloud wisps",1,new Color(.16f,.32f,.06f),12,1.0f,.18f,1.8f,radius*.75f,duration,.42f);
                    Ribbons(fx,"Vapor curl",acid*.5f,2,radius*.7f,.7f,.5f,false);
                    Spill(fx,acid,1.2f); break;
                case "memory":
                    fx.Hold=1.2f; fx.Life=2.4f;
                    Color echo=new Color(.55f,.22f,1f);
                    Wave(fx,"Echo scan wavefront",echo,radius,0,1.6f);
                    Wave(fx,"Echo secondary wavefront",echo*.6f,radius*.8f,.18f,1.7f);
                    Plane(fx,"Sweeping spectral scan",14,echo*.45f,new Vector3(0,.06f,0),Vector3.one*radius*2,
                        Vector3.one*radius*2,0,2.1f,true);
                    Ribbons(fx,"Spectral scan wisps",echo,3,1.25f,2.2f,1.8f,false);
                    Particles(fx,"Spectral memory fragments",8,echo,90,.045f,.55f,1.5f,1f,.7f,.7f);
                    Flash(fx,"Sonar impulse",echo,.9f,0,.55f); Spill(fx,echo,1.5f); break;
                default: ReleaseArtifactObject(fx.Root); return;
            }
            if(_artifactVisuals.Count>= (ArtifactLowQuality ? 12 : 24)) {
                DestroyArtifactVisual(_artifactVisuals[0]); _artifactVisuals.RemoveAt(0);
            }
            _artifactVisuals.Add(fx);
            if(Polish?.CameraRig?.Target!=null) {
                float distance=Vector3.Distance(Polish.CameraRig.Target.position,center);
                float impulse=kind=="vein"?.13f:kind=="warmer"||kind=="bloodkin"?.055f:kind=="spring"?.025f:0;
                if(distance<8)Polish.CameraRig.AddImpulse(impulse*(1-distance/8));
            }
            SampleArtifactVisual(fx,0);
        }

        private Material ArtifactMaterial(ArtifactVisual fx,int mode,Color tint,bool alpha=false,bool particles=false)
        {
            tint.a=Mathf.Clamp01(tint.a);
            var material=new Material(_artifactShader) { name="Artifact layer "+mode };
            if(mode==9)material.SetTexture("_NoiseVolume",ArtifactDensityNoise());
            material.SetColor("_Tint",tint); material.SetFloat("_Mode",mode);
            material.SetFloat("_VertexColor",particles?1:0); material.SetFloat("_Seed",fx.Materials.Count*3.71f);
            material.SetFloat("_SrcBlend",(float)BlendMode.SrcAlpha);
            material.SetFloat("_DstBlend",(float)(alpha?BlendMode.OneMinusSrcAlpha:BlendMode.One));
            material.SetFloat("_GroundY",fx.Root.transform.position.y-.07f);
            material.SetFloat("_Opacity",1f); fx.Materials.Add(material); return material;
        }
        private ArtifactLayer Plane(ArtifactVisual fx,string name,int mode,Color color,Vector3 position,
            Vector3 start,Vector3 end,float delay,float duration,bool ground=false,bool sustain=false)
        {
            GameObject go=GameObject.CreatePrimitive(PrimitiveType.Quad); go.name=name;
            go.transform.SetParent(fx.Root.transform,false); go.transform.localPosition=position;
            ReleaseArtifactObject(go.GetComponent<Collider>());
            go.transform.localRotation=ground?Quaternion.Euler(90,0,0):Quaternion.identity;
            var renderer=go.GetComponent<Renderer>(); renderer.shadowCastingMode=ShadowCastingMode.Off; renderer.receiveShadows=false;
            Material material=ArtifactMaterial(fx,mode,color,mode==1);
            renderer.sharedMaterial=material;
            var layer=new ArtifactLayer { Transform=go.transform,Material=material,StartScale=start,EndScale=end,
                StartPosition=position,Delay=delay,Duration=Mathf.Max(.05f,duration),Billboard=!ground,Sustain=sustain };
            fx.Layers.Add(layer); return layer;
        }
        private void Ground(ArtifactVisual fx,string name,int mode,Color color,float radius,float delay,float duration,bool sustain=false)
        {
            float diameter=radius*(mode==3?2.6f:mode==7?2.86f:2.05f);
            Plane(fx,name,mode,color,new Vector3(0,.045f,0),Vector3.one*diameter*.96f,Vector3.one*diameter,delay,duration,true,sustain);
        }
        private void Wave(ArtifactVisual fx,string name,Color color,float radius,float delay,float duration)
        {
            Plane(fx,name,3,color*2f,new Vector3(0,.09f,0),Vector3.one*.25f,Vector3.one*(radius*2.4f),delay,duration,true);
        }
        private void Flash(ArtifactVisual fx,string name,Color color,float size,float delay,float duration,Vector3? position=null)
        {
            Plane(fx,name,0,color*1.7f,position??Vector3.up*.9f,Vector3.one*size,Vector3.one*size*2.1f,delay,duration);
        }
        private void PortalLayer(ArtifactVisual fx,string name,Vector3 at,Color color,float size)
        {
            at+=Vector3.up*1.2f;
            var portal=Plane(fx,name,7,color*3f,at,new Vector3(size*1.1f,size*2.2f,1),new Vector3(size*1.8f,size*2.8f,1),0,1.1f);
            portal.Billboard=false; portal.Spin=12;
            Plane(fx,name+" corona",0,color*.35f,at,Vector3.one*size*2.6f,Vector3.one*size*3.2f,0,.75f);
        }
        private void Shell(ArtifactVisual fx,string name,Color color,float radius,float height,float duration,float opacity=.55f,Vector3? at=null)
        {
            GameObject go=GameObject.CreatePrimitive(PrimitiveType.Sphere); go.name=name;
            go.transform.SetParent(fx.Root.transform,false); Vector3 position=(at??Vector3.zero)+Vector3.up*(height*.48f);
            go.transform.localPosition=position; ReleaseArtifactObject(go.GetComponent<Collider>());
            Renderer renderer=go.GetComponent<Renderer>(); renderer.shadowCastingMode=ShadowCastingMode.Off; renderer.receiveShadows=false;
            Color tint=color*1.7f; tint.a=opacity;
            Material material=ArtifactMaterial(fx,4,tint); renderer.sharedMaterial=material;
            Vector3 scale=new Vector3(radius*2,height,radius*2);
            fx.Layers.Add(new ArtifactLayer { Transform=go.transform,Material=material,StartPosition=position,
                StartScale=scale*.85f,EndScale=scale,Duration=duration,Sustain=true,Spin=5 });
        }
        private void Ribbons(ArtifactVisual fx,string name,Color color,int count,float radius,float height,float turns,bool inward)
        {
            if(ArtifactLowQuality) count=Mathf.Max(1,count-1);
            for(int j=0;j<count;j++) {
                var line=EnergyLine(fx,name+j,color*1.4f,.09f,64,12);
                fx.Ribbons.Add(new ArtifactRibbon { Line=line,Radius=radius,Height=height,Turns=turns,
                    Phase=j*Mathf.PI*2/count,Speed=(j%2==0?1:-1)*1.1f,Inward=inward });
            }
        }
        private LineRenderer EnergyLine(ArtifactVisual fx,string name,Color color,float width,int points,int mode=6)
        {
            var go=new GameObject(name); go.transform.SetParent(fx.Root.transform,false);
            var line=go.AddComponent<LineRenderer>(); line.useWorldSpace=false; line.positionCount=points;
            line.widthMultiplier=width; line.numCapVertices=2; line.numCornerVertices=2;
            line.shadowCastingMode=ShadowCastingMode.Off; line.receiveShadows=false;
            line.sharedMaterial=ArtifactMaterial(fx,mode,color); line.textureMode=LineTextureMode.Stretch;
            line.widthCurve=new AnimationCurve(new Keyframe(0,0),new Keyframe(.12f,1),new Keyframe(.8f,.65f),new Keyframe(1,0));
            return line;
        }
        private void Bolt(ArtifactVisual fx,string name,Vector3 from,Vector3 to,Color color,float delay,int seed,bool smooth=false)
        {
            var bolt=new ArtifactBolt { From=from,To=to,Delay=delay,Seed=seed,Smooth=smooth,
                Core=EnergyLine(fx,name+" white hot core",Color.Lerp(color,Color.white,.7f)*4f,.045f,24),
                Corona=EnergyLine(fx,name+" ion corona",color*2.5f,.22f,24) };
            int count=smooth?0:ArtifactLowQuality?2:4;
            for(int j=0;j<count;j++) bolt.Branches.Add(EnergyLine(fx,name+" branch "+j,color*2.5f,.028f,9));
            fx.Bolts.Add(bolt);
        }
        private ParticleSystem Particles(ArtifactVisual fx,string name,int mode,Color tint,int count,float size,
            float speed,float lifetime,float radius,float hold,float up,bool stretch=false)
        {
            bool volume=mode==9;
            if(volume && ArtifactLowQuality)mode=1;
            var go=new GameObject(name); go.transform.SetParent(fx.Root.transform,false);
            go.transform.localPosition=Vector3.up*(volume?.5f:.35f);
            var ps=go.AddComponent<ParticleSystem>(); ps.Stop(true,ParticleSystemStopBehavior.StopEmittingAndClear);
            ps.useAutoRandomSeed=false; ps.randomSeed=(uint)(17+fx.Particles.Count*71);
            var main=ps.main; main.playOnAwake=false; main.loop=false; main.duration=Mathf.Max(.1f,hold);
            main.startLifetime=new ParticleSystem.MinMaxCurve(lifetime*.65f,lifetime);
            main.startSize=new ParticleSystem.MinMaxCurve(size*.55f,size*1.2f);
            main.startSpeed=new ParticleSystem.MinMaxCurve(speed*.3f,speed);
            main.startRotation=mode==2?new ParticleSystem.MinMaxCurve(-.15f,.15f):new ParticleSystem.MinMaxCurve(0,Mathf.PI*2);
            main.simulationSpace=ParticleSystemSimulationSpace.Local;
            int budget=Mathf.Max(4,Mathf.RoundToInt(count*(ArtifactLowQuality?.45f:1f)));
            main.maxParticles=Mathf.Clamp(budget*3,16,360);
            var emission=ps.emission; emission.enabled=true;
            emission.SetBursts(new[] { new ParticleSystem.Burst(0,(short)Mathf.Max(4,hold>1?budget/3:budget)) });
            emission.rateOverTime=hold>1?budget/Mathf.Max(.5f,lifetime):0;
            var shape=ps.shape; shape.enabled=true; shape.shapeType=ParticleSystemShapeType.Sphere;
            shape.radius=Mathf.Max(.01f,radius); shape.radiusThickness=1;
            shape.scale=new Vector3(1,mode==1||mode==9?.18f:.5f,1);
            var velocity=ps.velocityOverLifetime; velocity.enabled=true; velocity.space=ParticleSystemSimulationSpace.Local;
            velocity.x=new ParticleSystem.MinMaxCurve(-.12f,.12f); velocity.z=new ParticleSystem.MinMaxCurve(-.12f,.12f);
            velocity.y=new ParticleSystem.MinMaxCurve(up*.6f,up);
            var noise=ps.noise; noise.enabled=true; noise.strength=mode==1||mode==9?.28f:.12f;
            noise.frequency=.65f; noise.scrollSpeed=.35f; noise.quality=ParticleSystemNoiseQuality.Low;
            var color=ps.colorOverLifetime; color.enabled=true;
            var gradient=new Gradient(); gradient.SetKeys(new[] { new GradientColorKey(Color.white,0),new GradientColorKey(new Color(.6f,.7f,.8f),1) },
                new[] { new GradientAlphaKey(0,0),new GradientAlphaKey(mode==1||mode==9?.5f:.9f,.08f),new GradientAlphaKey(.5f,.55f),new GradientAlphaKey(0,1) });
            color.color=gradient;
            var sizes=ps.sizeOverLifetime; sizes.enabled=true;
            sizes.size=new ParticleSystem.MinMaxCurve(1f,mode==1||mode==9?new AnimationCurve(new Keyframe(0,.45f),new Keyframe(1,1.8f)):
                new AnimationCurve(new Keyframe(0,.4f),new Keyframe(.2f,1),new Keyframe(1,.15f)));
            var renderer=ps.GetComponent<ParticleSystemRenderer>(); renderer.sharedMaterial=ArtifactMaterial(fx,mode,tint*(mode==1||mode==9||mode==10?1f:mode==2?1.1f:2.7f),mode==1||mode==2||mode==9||mode==10,true);
            renderer.renderMode=stretch?ParticleSystemRenderMode.Stretch:ParticleSystemRenderMode.Billboard;
            renderer.lengthScale=1.8f; renderer.velocityScale=.08f; renderer.sortMode=ParticleSystemSortMode.Distance;
            renderer.shadowCastingMode=ShadowCastingMode.Off; renderer.receiveShadows=false;
            if(mode==10) {
                renderer.renderMode=ParticleSystemRenderMode.Mesh; renderer.mesh=ArtifactShardMesh();
                main.gravityModifier=.85f; main.startRotation3D=true;
                main.startRotationX=new ParticleSystem.MinMaxCurve(0,Mathf.PI*2);
                main.startRotationY=new ParticleSystem.MinMaxCurve(0,Mathf.PI*2);
                main.startRotationZ=new ParticleSystem.MinMaxCurve(0,Mathf.PI*2);
                var rotation=ps.rotationOverLifetime; rotation.enabled=true; rotation.separateAxes=true;
                rotation.x=2.7f; rotation.y=3.1f; rotation.z=1.5f;
                noise.enabled=false;
            }
            fx.Particles.Add(ps); ps.Play(); return ps;
        }
        private static void Flow(ParticleSystem particles,float radial,float orbit,float up)
        {
            var velocity=particles.velocityOverLifetime;
            velocity.radial=radial; velocity.orbitalY=orbit;
            velocity.y=new ParticleSystem.MinMaxCurve(up*.7f,up);
        }
        private void PhaseHusk(ArtifactVisual fx,Color color)
        {
            var husk=new GameObject("Dissolving phase afterimage"); husk.transform.SetParent(fx.Root.transform,false);
            Material material=ArtifactMaterial(fx,13,color*1.4f,true);
            EchoPart(husk.transform,material,PrimitiveType.Capsule,new Vector3(0,1.1f,0),new Vector3(.42f,.37f,.25f));
            EchoPart(husk.transform,material,PrimitiveType.Sphere,new Vector3(0,1.74f,0),Vector3.one*.28f);
            for(int side=-1;side<=1;side+=2) {
                EchoPart(husk.transform,material,PrimitiveType.Capsule,new Vector3(side*.13f,.45f,0),new Vector3(.16f,.36f,.18f));
                EchoPart(husk.transform,material,PrimitiveType.Capsule,new Vector3(side*.31f,1.05f,0),new Vector3(.13f,.32f,.14f));
            }
        }
        private void AnchorTether(ArtifactVisual fx,Vector3 from,Color color,int seed)
        {
            var line=EnergyLine(fx,"Ground tension tether "+seed,color*1.1f,.07f,24,12);
            for(int j=0;j<24;j++) {
                float t=j/23f;
                line.SetPosition(j,Vector3.Lerp(from,new Vector3(0,.8f,0),t)+Vector3.up*Mathf.Sin(t*Mathf.PI)*.18f);
            }
        }

        private void Debris(ArtifactVisual fx,string name,int count,float size,float speed,float radius)
        {
            Particles(fx,name,10,new Color(.23f,.19f,.15f),count,size,speed,1.4f,radius,.12f,2.1f);
        }
        private void MovementWake(ArtifactVisual fx,Vector3 cast)
        {
            if(cast.sqrMagnitude<.2f)return;
            ParticleSystem wake=Particles(fx,"Dash ground wake",9,new Color(.26f,.22f,.18f),18,.7f,.2f,1.1f,.1f,.1f,.35f);
            wake.transform.localPosition=cast*.5f+Vector3.up*.18f;
            wake.transform.localRotation=Quaternion.LookRotation(cast.normalized);
            var shape=wake.shape; shape.shapeType=ParticleSystemShapeType.Box;
            shape.scale=new Vector3(.55f,.12f,cast.magnitude);
        }
        private void StoneShard(ArtifactVisual fx,string name,Vector3 position,float duration,int seed)
        {
            var go=new GameObject(name,typeof(MeshFilter),typeof(MeshRenderer));
            go.transform.SetParent(fx.Root.transform,false); go.GetComponent<MeshFilter>().sharedMesh=ArtifactShardMesh();
            go.transform.localRotation=Quaternion.Euler(seed*11,seed*73,seed*7);
            var renderer=go.GetComponent<MeshRenderer>(); renderer.shadowCastingMode=ShadowCastingMode.Off;
            Material material=ArtifactMaterial(fx,10,new Color(.26f,.29f,.35f),true);
            renderer.sharedMaterial=material;
            Vector3 scale=new Vector3(.42f,1.05f+seed*.08f,.42f);
            fx.Layers.Add(new ArtifactLayer { Transform=go.transform,Material=material,StartPosition=position-Vector3.up*.25f,
                StartScale=scale*.3f,EndScale=scale,Duration=duration,Sustain=true,Rise=.65f });
        }
        private void FlameCone(ArtifactVisual fx,Color color)
        {
            ParticleSystem flame=Particles(fx,"Turbulent fire jet",2,new Color(.9f,.9f,.9f),50,.9f,.3f,.8f,.25f,.65f,1.0f);
            var jetEmission=flame.emission; jetEmission.rateOverTime=ArtifactLowQuality?36:70;
            jetEmission.SetBursts(new[] { new ParticleSystem.Burst(0,(short)8) });
            var velocity=flame.velocityOverLifetime; velocity.x=new ParticleSystem.MinMaxCurve(-1.25f,1.25f);
            velocity.z=new ParticleSystem.MinMaxCurve(3.5f,6.5f); velocity.y=new ParticleSystem.MinMaxCurve(.4f,1.4f);
            ParticleSystem smoke=Particles(fx,"Rolling combustion smoke",9,new Color(.17f,.12f,.09f),16,1.25f,.15f,1.4f,.3f,.6f,.9f);
            var drift=smoke.velocityOverLifetime; drift.z=new ParticleSystem.MinMaxCurve(1.8f,3.2f);
        }
        private void Spill(ArtifactVisual fx,Color color,float intensity)
        {
            if(ArtifactLowQuality || _artifactVisuals.Count>=3) return;
            var lamp=new GameObject("Transient spill light"); lamp.transform.SetParent(fx.Root.transform,false);
            fx.Light=lamp.AddComponent<Light>(); fx.Light.color=color; fx.Light.range=7;
            fx.LightPeak=intensity;
            fx.Light.intensity=intensity; fx.Light.shadows=LightShadows.None;
            fx.Light.transform.localPosition=Vector3.up*1.2f;
        }
        private void SampleArtifactVisual(ArtifactVisual fx,float age)
        {
            float fade=Mathf.Clamp01((fx.Life-age)/.7f);
            foreach(Material material in fx.Materials) { material.SetFloat("_FxTime",age); material.SetFloat("_Opacity",fade);
                material.SetFloat("_GroundY",fx.Root.transform.position.y-.07f); }
            foreach(ArtifactLayer layer in fx.Layers) {
                float t=(age-layer.Delay)/layer.Duration;
                layer.Transform.gameObject.SetActive(t>=0 && t<=1);
                if(t<0 || t>1) continue;
                float eased=layer.Sustain?Mathf.SmoothStep(0,1,(age-layer.Delay)/.24f):1-Mathf.Pow(1-t,3);
                layer.Transform.localScale=Vector3.Lerp(layer.StartScale,layer.EndScale,eased);
                float alpha=layer.Sustain?Mathf.Min(1,t*12)*Mathf.Clamp01((1-t)*8):Mathf.Sin(Mathf.Pow(t,.6f)*Mathf.PI);
                layer.Material.SetFloat("_Opacity",alpha*fade);
                layer.Transform.localPosition=layer.StartPosition+Vector3.up*(layer.Rise*eased);
                if(layer.Billboard && Camera.main!=null) layer.Transform.rotation=Camera.main.transform.rotation;
                else if(layer.Spin!=0) layer.Transform.localRotation=Quaternion.Euler(0,age*layer.Spin,0);
            }
            foreach(ArtifactRibbon ribbon in fx.Ribbons) {
                float collapse=ribbon.Inward?Mathf.Clamp01(1-age/Mathf.Max(.65f,fx.Hold)):.85f+.15f*Mathf.Sin(age*2);
                for(int j=0;j<ribbon.Line.positionCount;j++) {
                    float t=j/(float)(ribbon.Line.positionCount-1), angle=t*ribbon.Turns*Mathf.PI*2+ribbon.Phase+age*ribbon.Speed;
                    float r=ribbon.Radius*(.65f+.35f*Mathf.Sin(t*Mathf.PI))*collapse;
                    ribbon.Line.SetPosition(j,new Vector3(Mathf.Cos(angle)*r,t*ribbon.Height+.15f,Mathf.Sin(angle)*r));
                }
            }
            foreach(ArtifactBolt bolt in fx.Bolts) {
                float t=age-bolt.Delay; bool visible=t>=0 && t<.65f;
                bolt.Core.gameObject.SetActive(visible); bolt.Corona.gameObject.SetActive(visible);
                foreach(var branch in bolt.Branches) branch.gameObject.SetActive(visible);
                if(!visible) continue;
                Vector3 axis=bolt.To-bolt.From, side=Vector3.Cross(axis,Vector3.up).normalized;
                if(side.sqrMagnitude<.01f)side=Vector3.right;
                float tick=Mathf.Floor(t*22), flicker=bolt.Smooth?.85f:
                    Mathf.Clamp01(Mathf.Exp(-t*18)+.65f*Mathf.Exp(-Mathf.Abs(t-.23f)*35)+.3f*Mathf.Exp(-Mathf.Abs(t-.43f)*40));
                bolt.Core.widthMultiplier=.035f*flicker; bolt.Corona.widthMultiplier=.22f*flicker;
                for(int j=0;j<24;j++) {
                    float u=j/23f, envelope=Mathf.Sin(u*Mathf.PI);
                    float n=Mathf.PerlinNoise(j*1.71f+bolt.Seed,tick*.71f)*2-1;
                    Vector3 p=bolt.Smooth
                        ?Vector3.Lerp(bolt.From,bolt.To,u)+Vector3.up*Mathf.Sin(u*Mathf.PI)*(.15f+Mathf.Sin(age*8+bolt.Seed)*.12f)
                            +side*Mathf.Sin(u*Mathf.PI*2+age*3+bolt.Seed)*.12f*envelope
                        :Vector3.Lerp(bolt.From,bolt.To,u)+side*n*.42f*envelope+Vector3.up*Mathf.Sin(j*8.7f+tick)*.22f*envelope;
                    bolt.Core.SetPosition(j,p); bolt.Corona.SetPosition(j,p);
                }
                for(int k=0;k<bolt.Branches.Count;k++) {
                    int start=5+k*4; Vector3 a=bolt.Core.GetPosition(start);
                    Vector3 b=a+side*((k%2==0?1:-1)*(.45f+k*.12f))+axis.normalized*.65f+Vector3.up*.35f;
                    LineRenderer branch=bolt.Branches[k];
                    for(int j=0;j<branch.positionCount;j++) {
                        float u=j/(float)(branch.positionCount-1);
                        branch.SetPosition(j,Vector3.Lerp(a,b,u)+side*Mathf.Sin(j*7.3f+tick)*.1f*Mathf.Sin(u*Mathf.PI));
                    }
                }
            }
            if(fx.Light!=null) {
                float sustain=fx.Hold>2?.18f:0;
                fx.Light.intensity=(sustain+fx.LightPeak*Mathf.Min(1,age/.035f)*Mathf.Exp(-age*4.5f))*fade;
            }
        }
        private void UpdateArtifactVisuals(float now)
        {
            for(int i=_artifactVisuals.Count-1;i>=0;i--) {
                ArtifactVisual fx=_artifactVisuals[i]; float age=now-fx.Started;
                if(age>=fx.Life || fx.Root==null) { DestroyArtifactVisual(fx); _artifactVisuals.RemoveAt(i); continue; }
                if(!string.IsNullOrEmpty(fx.FollowId)) {
                    Vector3 position=Vector3.zero; bool found=false;
                    if(_socket?.Session?.Id==fx.FollowId && RoaGameBootstrap.Active?.PlayerView!=null) {
                        position=RoaGameBootstrap.Active.PlayerView.transform.position; found=true;
                    } else found=RemotePlayers!=null && RemotePlayers.TryGetPosition(fx.FollowId,out position);
                    if(found) fx.Root.transform.position=position+Vector3.up*.06f;
                }
                SampleArtifactVisual(fx,age);
            }
        }
#if UNITY_EDITOR
        public void PreviewArtifactEffects(float seconds)
        {
            foreach(var fx in _artifactVisuals) {
                SampleArtifactVisual(fx,seconds);
                foreach(var ps in fx.Particles) ps.Simulate(seconds,true,true,false);
            }
            foreach(var marker in _echoMarkers) SampleArtifactEcho(marker,marker.Started+seconds);
        }
#endif
        private void ClearArtifactVisuals()
        {
            foreach(var fx in _artifactVisuals) DestroyArtifactVisual(fx);
            _artifactVisuals.Clear();
        }
        private void DestroyArtifactVisual(ArtifactVisual fx)
        {
            ReleaseArtifactObject(fx.Root); foreach(var material in fx.Materials)ReleaseArtifactObject(material);
        }
        private static void ReleaseArtifactObject(UnityEngine.Object value)
        {
            if(value==null)return; if(Application.isPlaying)Destroy(value); else DestroyImmediate(value);
        }
    }
}
