using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace RealmOfAshes.Game
{
    // A small local effect budget. No fullscreen pass, depth texture, scene-wide
    // particle simulation, allocations per tick, or work in underground rooms.
    public sealed class RoaStvorStreetAtmosphere : MonoBehaviour
    {
        static readonly int Atmosphere = Shader.PropertyToID("_RoaStreetAtmosphere");
        static readonly int ColorId = Shader.PropertyToID("_BaseColor");
        RoaWorldLighting lighting;
        GameObject owned, source;
        Material air, dustMaterial;
        Mesh ribbon;
        readonly List<Vector3> anchors = new List<Vector3>();
        readonly List<Bounds> buildings = new List<Bounds>();
        readonly List<Bounds> dustCovers = new List<Bounds>();
        readonly MeshRenderer[] beams = new MeshRenderer[4];
        MaterialPropertyBlock block;
        ParticleSystem dust;
        float nextTick;
        public int VisibleBeams { get; private set; }
        public int ParticleCount => dust == null ? 0 : dust.particleCount;
        public bool ForceMobileBudget; // Probe exercises the actual reduced effect budget.
        public static float SunVisibility(float daylight,float cloud,float rain,float storm)
            => Mathf.SmoothStep(0,1,Mathf.InverseLerp(.18f,.65f,daylight))*(1-Mathf.SmoothStep(0,1,cloud))*
               (1-Mathf.Clamp01(rain*2))*(1-Mathf.Clamp01(storm*2));
        void Awake() { lighting=GetComponent<RoaWorldLighting>();block=new MaterialPropertyBlock(); }
        void Update()
        {
            if(Time.unscaledTime<nextTick)return;
            nextTick=Time.unscaledTime+.25f;
            Refresh();
        }
        public void Refresh()
        {
            var game=RoaGameBootstrap.Active;
            bool active=lighting!=null&&lighting.isActiveAndEnabled&&lighting.StvorStreetActive&&game!=null&&game.Loader.Current?.Id=="sluiceCity";
            if(!active){Hide();return;}
            if(!game.Loader.TryGetObjectRoot("stvor_bank_entrance",out var current)){Hide();return;}
            if(owned==null||current!=source){Clear();source=current;Build(game);}
            if(owned==null)return;
            owned.SetActive(true);
            float visibility=SunVisibility(lighting.CurrentSample.Daylight,lighting.WeatherCloud,lighting.WeatherRain,lighting.WeatherStorm);
            float clouds=lighting.CurrentSample.Daylight*(1-lighting.WeatherRain)*(.14f+lighting.WeatherCloud*.5f);
            Shader.SetGlobalVector(Atmosphere,new Vector4(clouds,Time.time,0,1));
            bool mobile=Application.isMobilePlatform||ForceMobileBudget;
            int limit=mobile?2:4;
            Vector3 player=game.Interaction.Player.transform.position;
            Vector3 down=lighting.Sun.transform.forward;
            VisibleBeams=0;
            for(int i=0;i<beams.Length;i++)beams[i].enabled=false;
            // Test both the source and the segment against actual physics. No beam
            // is allowed to continue through a wall or run under an opaque canopy.
            if(visibility>.03f&&down.y<-.1f)
                for(int i=0;i<anchors.Count&&VisibleBeams<limit;i++)
                {
                    Vector3 start=anchors[i];
                    if((start-player).sqrMagnitude>32*32)continue;
                    Vector3 axis=Vector3.Cross(down,game.CameraRig.transform.forward).normalized;
                    if(axis.sqrMagnitude<.1f)axis=Vector3.right;
                    float length=5;
                    // Sweep the full ribbon width; a centre ray misses eaves and pillars.
                    if(Physics.CheckSphere(start,.4f,~0,QueryTriggerInteraction.Ignore)||
                       Physics.SphereCast(start,.4f,-down,out _,40,~0,QueryTriggerInteraction.Ignore))continue;
                    // Some authored roof meshes deliberately have no gameplay collider.
                    // Their bounds still occlude air: cutaway must not invent sunlight.
                    bool shaded=false;
                    foreach(var building in buildings)
                    {
                        Bounds solid=building;solid.Expand(.8f);
                        if(solid.Contains(start)||solid.IntersectRay(new Ray(start,-down),out float sunHit)&&sunHit<40){shaded=true;break;}
                        if(solid.IntersectRay(new Ray(start,down),out float wallHit))length=Mathf.Min(length,wallHit-.08f);
                    }
                    if(shaded)continue;
                    if(Physics.SphereCast(start,.4f,down,out var hit,length,~0,QueryTriggerInteraction.Ignore))length=hit.distance-.08f;
                    if(length<.8f)continue;
                    Vector3 middle=start+down*length*.5f;
                    if(Physics.Raycast(middle,-down,length*.5f-.05f,~0,QueryTriggerInteraction.Ignore))continue;
                    var r=beams[VisibleBeams++];r.enabled=true;
                    r.transform.SetPositionAndRotation(start,Quaternion.LookRotation(Vector3.Cross(axis,down),down));
                    r.transform.localScale=new Vector3(.75f,length,1);
                    block.SetColor(ColorId,new Color(1,.95f,.83f,.18f*visibility));r.SetPropertyBlock(block);
                }
            // Small air motes in a verified open patch; no large smoke sprites.
            Vector3 patch=player+new Vector3(-3,2.4f,2);
            // Includes the lifetime drift envelope (5 s) around the smaller emitter.
            var airBounds=new Vector3(2.4f,1.15f,2.2f);
            bool dry=visibility>.1f&&DustOpticallyClear(patch,airBounds,12)&&!Physics.CheckBox(patch,airBounds,Quaternion.identity,~0,QueryTriggerInteraction.Ignore)&&
                !Physics.BoxCast(patch,airBounds,Vector3.up,Quaternion.identity,12,~0,QueryTriggerInteraction.Ignore);
            if((dust.transform.position-patch).sqrMagnitude>.25f)dust.Clear();
            dust.transform.position=patch;
            var emission=dust.emission;emission.rateOverTime=dry?(mobile?1.2f:2.5f):0;
            if(!dry)dust.Clear();
        }
        bool DustOpticallyClear(Vector3 patch,Vector3 halfExtents,float upwardDistance)
        {
            var sweep=new Bounds(patch+Vector3.up*(upwardDistance*.5f),halfExtents*2+Vector3.up*upwardDistance);
            foreach(var building in buildings)if(building.Intersects(sweep))return false;
            foreach(var cover in dustCovers)if(cover.Intersects(sweep))return false;
            return true;
        }
        void CacheDustCover(RoaGameBootstrap game,string id,bool checkpoint)
        {
            if(!game.Loader.TryGetObjectRoot(id,out var root))return;
            bool found=false;Bounds cover=default;
            foreach(var r in root.GetComponentsInChildren<MeshRenderer>())
            {
                if(r.bounds.size.x<1||r.bounds.size.z<1)continue;
                if(checkpoint)
                {
                    // Cabin roofs are merged by material; Service roof is only a marker.
                    // Exclude the separately merged outdoor approach from the cover volume.
                    if(!r.name.StartsWith("Infrastructure ",System.StringComparison.Ordinal)||
                       r.GetComponent<RealmOfAshes.World.RoaAuthoredWalkFloor>()!=null)continue;
                }
                else if(r.name!="GuardCanopy")continue;
                if(!found){cover=r.bounds;found=true;}else cover.Encapsulate(r.bounds);
            }
            if(found)dustCovers.Add(cover);
        }
        void Build(RoaGameBootstrap game)
        {
            Shader shader=Shader.Find("Kromka/Street Air");if(shader==null)return;
            owned=new GameObject("Stvor street air");owned.transform.SetParent(transform,false);
            air=new Material(shader){name="Street sunlight (runtime)"};
            dustMaterial=new Material(shader){name="Street dust (runtime)"};dustMaterial.SetFloat("_ParticleMode",1);dustMaterial.SetColor(ColorId,new Color(.92f,.85f,.7f,.18f));
            ribbon=new Mesh{name="Air ribbon"};ribbon.vertices=new[]{new Vector3(-.5f,0,0),new Vector3(.5f,0,0),new Vector3(.5f,1,0),new Vector3(-.5f,1,0)};
            ribbon.uv=new[]{Vector2.zero,Vector2.right,Vector2.one,Vector2.up};ribbon.colors=new[]{Color.white,Color.white,Color.white,Color.white};ribbon.triangles=new[]{0,1,2,0,2,3};ribbon.RecalculateBounds();
            for(int i=0;i<beams.Length;i++)
            {
                var go=new GameObject("Sunlight air "+i);go.transform.SetParent(owned.transform,false);go.AddComponent<MeshFilter>().sharedMesh=ribbon;
                var r=go.AddComponent<MeshRenderer>();r.sharedMaterial=air;r.shadowCastingMode=ShadowCastingMode.Off;r.receiveShadows=false;beams[i]=r;
            }
            foreach(string id in new[]{"stvor_bank_entrance","stvor_townhall","stvor_clinic","stvor_warehouse","stvor_infra_powerhouse"})
            {
                if(!game.Loader.TryGetObjectRoot(id,out var building))continue;
                bool bodyFound=false;Bounds body=default;
                foreach(var r in building.GetComponentsInChildren<MeshRenderer>())
                {
                    if(r.bounds.size.x<1||r.bounds.size.z<1)continue;
                    if(!bodyFound){body=r.bounds;bodyFound=true;}else body.Encapsulate(r.bounds);
                }
                if(bodyFound)buildings.Add(body);
                // Actual roofs/canopies only. Side-wall bounds would invent an opening.
                bool found=false;Bounds bounds=default;var edgeVertices=new List<Vector3>();
                foreach(var r in building.GetComponentsInChildren<MeshRenderer>())
                {
                    string name=r.name.ToLowerInvariant();
                    if(!(name.Contains("roof")||name.Contains("ceiling")||name.Contains("canopy"))||r.bounds.size.x<1)continue;
                    if(!found){bounds=r.bounds;found=true;}else bounds.Encapsulate(r.bounds);
                    var mesh=r.GetComponent<MeshFilter>()?.sharedMesh;
                    if(mesh!=null&&mesh.isReadable)foreach(var vertex in mesh.vertices)edgeVertices.Add(r.transform.TransformPoint(vertex));
                }
                if(!found)continue;
                float EdgeHeight(int axis,float edge)
                {
                    float height=float.NegativeInfinity;
                    foreach(var vertex in edgeVertices)if(Mathf.Abs(vertex[axis]-edge)<.08f)height=Mathf.Max(height,vertex.y);
                    return (float.IsNegativeInfinity(height)?bounds.min.y:height)-.04f;
                }
                // Just beyond each real eave. Sun occlusion rejects the shaded sides.
                anchors.Add(new Vector3(bounds.min.x-.48f,EdgeHeight(0,bounds.min.x),bounds.center.z));
                anchors.Add(new Vector3(bounds.max.x+.48f,EdgeHeight(0,bounds.max.x),bounds.center.z));
                anchors.Add(new Vector3(bounds.center.x,EdgeHeight(2,bounds.min.z),bounds.min.z-.48f));
                anchors.Add(new Vector3(bounds.center.x,EdgeHeight(2,bounds.max.z),bounds.max.z+.48f));
            }
            foreach(string side in new[]{"north","south","east","west"})
            {
                CacheDustCover(game,"stvor_infra_checkpoint_"+side,true);
                CacheDustCover(game,"gate_tower_"+side+"_a",false);
                CacheDustCover(game,"gate_tower_"+side+"_b",false);
            }
            var d=new GameObject("Sparse outdoor dust");d.transform.SetParent(owned.transform,false);dust=d.AddComponent<ParticleSystem>();dust.Stop(true,ParticleSystemStopBehavior.StopEmittingAndClear);
            var main=dust.main;main.maxParticles=20;main.startLifetime=5;main.startSpeed=0;main.startSize=new ParticleSystem.MinMaxCurve(.025f,.07f);main.startColor=new Color(1,1,1,.6f);main.simulationSpace=ParticleSystemSimulationSpace.World;
            var shape=dust.shape;shape.shapeType=ParticleSystemShapeType.Box;shape.scale=new Vector3(3,2,3);
            var emission=dust.emission;emission.rateOverTime=0;
            var velocity=dust.velocityOverLifetime;velocity.enabled=true;velocity.space=ParticleSystemSimulationSpace.World;velocity.x=.16f;velocity.z=.09f;
            var color=dust.colorOverLifetime;color.enabled=true;var gradient=new Gradient();gradient.SetKeys(new[]{new GradientColorKey(Color.white,0),new GradientColorKey(Color.white,1)},new[]{new GradientAlphaKey(0,0),new GradientAlphaKey(.55f,.3f),new GradientAlphaKey(0,1)});color.color=gradient;
            var renderer=d.GetComponent<ParticleSystemRenderer>();renderer.sharedMaterial=dustMaterial;renderer.shadowCastingMode=ShadowCastingMode.Off;dust.Play();
        }
        void Hide(){Shader.SetGlobalVector(Atmosphere,Vector4.zero);VisibleBeams=0;if(dust!=null)dust.Clear();if(owned!=null)owned.SetActive(false);}
        void OnDisable(){Hide();}
        void OnDestroy(){Clear();Shader.SetGlobalVector(Atmosphere,Vector4.zero);}
        void Clear(){if(owned!=null)Destroy(owned);if(air!=null)Destroy(air);if(dustMaterial!=null)Destroy(dustMaterial);if(ribbon!=null)Destroy(ribbon);owned=null;source=null;anchors.Clear();buildings.Clear();dustCovers.Clear();}
    }
}
