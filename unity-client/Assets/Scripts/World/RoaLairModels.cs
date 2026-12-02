using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using UnityEngine;
using RealmOfAshes.Game;

namespace RealmOfAshes.World
{
    /// <summary>The same authored metre-space contract is read by the server.</summary>
    public static class RoaLairModels
    {
        static JObject _source;
        public static JObject Source => _source ?? (_source = JObject.Parse(Resources.Load<TextAsset>("RealmOfAshes/LairPresentation").text));
        public static JObject Find(string species)
        {
            foreach (JObject row in Source["lairs"]) if (row["speciesId"]?.ToString() == species) return row;
            return null;
        }
        public static string CreatureUrl(string key)
        {
            foreach (JObject row in Source["creatures"]) if (row["modelKey"]?.ToString() == key) return row["url"].Value<string>();
            return null;
        }
        public static float Yaw(string id)
        {
            uint hash=2166136261;
            foreach(char c in id ?? string.Empty) hash=unchecked((hash^c)*16777619);
            return hash%4*90f;
        }
        public static bool Build(string species, string siteId, Transform parent)
        {
            JObject row=Find(species); if(row==null)return false;
            var prefab=Resources.Load<GameObject>(row["resource"].Value<string>());
            if(prefab==null) throw new InvalidOperationException("Missing imported lair: "+species);
            var model=UnityEngine.Object.Instantiate(prefab,parent,false);model.name="NativeLair_"+row["id"];
            if(model.transform.localScale!=Vector3.one)throw new InvalidOperationException("Lair scale must be baked: "+species);
            foreach(Collider c in model.GetComponentsInChildren<Collider>(true)) UnityEngine.Object.Destroy(c);
            var lod=parent.gameObject.AddComponent<LODGroup>();
            lod.SetLODs(new[]{new LOD(.012f,model.GetComponentsInChildren<Renderer>(true))});lod.RecalculateBounds();
            parent.gameObject.AddComponent<RoaLairModelState>().Initialize(siteId,species,row,model);
            return true;
        }
    }

    public sealed class RoaLairModelState : MonoBehaviour
    {
        static readonly HashSet<RoaLairModelState> Instances=new HashSet<RoaLairModelState>();
        readonly List<Mesh> _owned=new List<Mesh>();
        string _siteId,_species; float _nextBreath;
        RoaLairGroundCut _groundCut;
        public bool Active {get;private set;}=true;
        public JObject Definition {get;private set;}
        public int ContactVertices {get;private set;}
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)] static void Reset()=>Instances.Clear();
        void OnEnable()=>Instances.Add(this);
        void OnDisable(){Instances.Remove(this);if(_groundCut!=null){_groundCut.Remove(_siteId);_groundCut=null;}}
        public void Initialize(string id,string species,JObject row,GameObject model)
        {
            _siteId=id;_species=species;Definition=row;Instances.Add(this);
            foreach(JObject part in row["collisionParts"])
            {
                var wall=new GameObject("LairBlocker");wall.transform.SetParent(transform,false);
                float height=part["height"].Value<float>();
                wall.transform.localPosition=new Vector3(part["x"].Value<float>(),height/2,part["z"].Value<float>());
                wall.AddComponent<BoxCollider>().size=new Vector3(part["halfX"].Value<float>()*2,height,part["halfZ"].Value<float>()*2);
            }
            // Adjust only the low earth contact, never the rigid upper sculpture
            // or horizontal pond water. Original imported meshes stay immutable.
            foreach(var filter in model.GetComponentsInChildren<MeshFilter>(true))
            {
                if(filter.sharedMesh==null||!filter.sharedMesh.isReadable||filter.name.Contains("Water"))continue;
                Mesh mesh=filter.sharedMesh;Vector3[] vertices=mesh.vertices;bool changed=false;
                for(int i=0;i<vertices.Length;i++)
                {
                    Vector3 world=filter.transform.TransformPoint(vertices[i]);
                    Vector3 p=transform.InverseTransformPoint(world);
                    float weight=1-Mathf.SmoothStep(0,1,Mathf.Clamp01((p.y-.05f)/.65f));
                    if(weight<=0)continue;
                    float difference=RoaZoneReliefProjection.GroundHeightAt(world.x,world.z)-transform.position.y;
                    if(Mathf.Abs(difference)<.002f)continue;
                    // Avoid turning a bank into a tall spike on unsuitable relief.
                    world.y+=Mathf.Clamp(difference,-.8f,.8f)*weight;
                    vertices[i]=filter.transform.InverseTransformPoint(world);changed=true;ContactVertices++;
                }
                if(changed){var clone=Instantiate(mesh);clone.name=mesh.name+" terrain contact";clone.vertices=vertices;clone.RecalculateBounds();filter.sharedMesh=clone;_owned.Add(clone);}
            }
            if(row["terrainCut"] is JObject cut)
            {
                var loader=FindFirstObjectByType<RoaLocationLoader>();
                Renderer renderer=loader?.CurrentGroundRenderer??FindFirstObjectByType<RoaUnityLocationScene>()?.GroundRenderer;
                MeshFilter ground=renderer?.GetComponent<MeshFilter>();
                if(ground!=null){_groundCut=ground.GetComponent<RoaLairGroundCut>()??ground.gameObject.AddComponent<RoaLairGroundCut>();_groundCut.Add(id,transform,cut);}
            }
            RoaLairTerrainBlend.Apply(id, species, model, transform);
            ApplySites(FindFirstObjectByType<RoaWorldEventsPresentation>()?.CurrentAlifeSites,false);
        }
        public static void ApplySites(JArray sites,bool reconcile=true)
        {
            if(reconcile)RoaLairSiteState.ApplySites(sites);
            if(sites==null)return;
            foreach(JObject site in sites)foreach(var instance in Instances)
                if(instance!=null&&instance._siteId==site["id"]?.ToString())instance.Active=site["active"]?.Value<bool>()==true;
        }
        void Update()
        {
            if(!Application.isPlaying||!Active||_species!="mourner_flock"||Time.time<_nextBreath)return;
            _nextBreath=Time.time+UnityEngine.Random.Range(8,13);
            var player=FindFirstObjectByType<RoaPlayerController>();
            if(player!=null&&(player.transform.position-transform.position).sqrMagnitude<144)RoaAudio.Active?.PlayMournerCue("idle",transform.position);
        }
        void OnDestroy(){Instances.Remove(this);if(_groundCut!=null)_groundCut.Remove(_siteId);foreach(var mesh in _owned)if(Application.isPlaying)Destroy(mesh);else DestroyImmediate(mesh);}
    }
}
