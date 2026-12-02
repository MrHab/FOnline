using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using UnityEngine;

namespace RealmOfAshes.World
{
    /// <summary>Server site activity drives damp tracks and breathing, never fire.</summary>
    public sealed class RoaMournerLairState : MonoBehaviour
    {
        static readonly HashSet<RoaMournerLairState> Instances = new HashSet<RoaMournerLairState>();
        string _siteId;
        Material _mud;
        readonly List<Material> _materials = new List<Material>();
        readonly List<Mesh> _meshes = new List<Mesh>();
        Vector2[] _outline;
        float _datum;
        public Mesh WaterMesh { get; private set; }
        public float GroundRange { get; private set; }
        public float WaterLevel => _datum + Layout["pond"]["waterHeight"].Value<float>();
        float _nextBreath;
        public bool Active { get; private set; } = true;
        static JObject _layout;
        public static JObject Layout => _layout ?? (_layout = JObject.Parse(
            Resources.Load<TextAsset>("RealmOfAshes/MournerLair").text));

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void Reset() => Instances.Clear();
        void OnEnable() => Instances.Add(this);
        void OnDisable() => Instances.Remove(this);

        public void Initialize(string siteId)
        {
            Instances.Add(this);
            _siteId = siteId;
            _mud = MakeMaterial("Mourner damp tracks", new Color(.16f,.17f,.12f), .25f);
            BuildPond();
            BuildBurrow();
            foreach (Transform prop in transform)
            {
                if (!prop.name.StartsWith("LairProp_")) continue;
                Vector3 p = prop.localPosition;
                float radius = OutlineRadius(p.x, p.z);
                if (radius < .87f) {
                    p.y = prop.name.Contains("SM_Prop_Log_01") ? WaterLevel-.13f : Mathf.Max(p.y, _datum + .41f);
                    prop.localPosition = p;
                }
            }
            foreach (JObject part in Layout["collisionParts"]) {
                var wall = new GameObject("MournerBankBlocker"); wall.transform.SetParent(transform, false);
                wall.transform.localPosition = new Vector3(part["x"].Value<float>(), 0, part["z"].Value<float>());
                var collider = wall.AddComponent<BoxCollider>();
                collider.center = new Vector3(0, _datum + .6f, 0);
                collider.size = new Vector3(part["halfX"].Value<float>() * 2, 3f, part["halfZ"].Value<float>() * 2);
            }
            SetActive(true);
            ApplySites(FindFirstObjectByType<RoaWorldEventsPresentation>()?.CurrentAlifeSites);
        }

        Material MakeMaterial(string label, Color color, float smoothness = .05f)
        {
            var m = new Material(Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard")) { name = label };
            if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", color);
            if (m.HasProperty("_Color")) m.SetColor("_Color", color);
            if (m.HasProperty("_Smoothness")) m.SetFloat("_Smoothness", smoothness);
            _materials.Add(m); return m;
        }

        float Ground(float x, float z)
        {
            Vector3 world = transform.TransformPoint(new Vector3(x, 0, z));
            return RoaZoneReliefProjection.GroundHeightAt(world.x, world.z) - transform.position.y;
        }

        Vector2 PondCenter => new Vector2(Layout["pond"]["centerX"].Value<float>(), Layout["pond"]["centerZ"].Value<float>());
        Vector3 RingPoint(int i, float scale, float height)
        {
            Vector2 p = PondCenter + _outline[i] * scale;
            return new Vector3(p.x, height, p.y);
        }

        // A supported sediment basin: its entire bed is above the old ground,
        // its horizontal water is below a continuous raised rim. Only the
        // outer toe follows the terrain; no world surface is flattened.
        void BuildPond()
        {
            var outline = (JArray)Layout["pond"]["outline"];
            _outline = new Vector2[outline.Count];
            for (int i = 0; i < outline.Count; i++) _outline[i] = new Vector2(outline[i][0].Value<float>(), outline[i][1].Value<float>());
            float low = float.PositiveInfinity; _datum = float.NegativeInfinity;
            for (int z = 0; z <= 16; z++) for (int x = 0; x <= 20; x++)
            {
                float h = Ground(-2.8f + x * 5.6f / 20, -4f + z * 4.6f / 16);
                low = Mathf.Min(low, h); _datum = Mathf.Max(_datum, h);
            }
            GroundRange = _datum - low;
            Material bank = MakeMaterial("Mourner sediment bank", new Color(.27f,.245f,.16f));
            Material wet = MakeMaterial("Mourner wet inner bank", new Color(.14f,.19f,.16f), .3f);
            Material water = MakeMaterial("Mourner sheltered pond water", new Color(.10f,.26f,.25f), .86f);
            if (water.HasProperty("_Metallic")) water.SetFloat("_Metallic", .16f);
            int n = _outline.Length;
            float bed = _datum + Layout["pond"]["bedClearance"].Value<float>();
            float crest = _datum + Layout["pond"]["crestHeight"].Value<float>();
            var bedVertices = new List<Vector3> { new Vector3(PondCenter.x, bed, PondCenter.y) };
            for (int i = 0; i < n; i++) bedVertices.Add(RingPoint(i, .45f, bed));
            var fan = new List<int>();
            for (int i = 0; i < n; i++) { fan.Add(0); fan.Add(1+(i+1)%n); fan.Add(1+i); }
            AddMesh("Pond sediment floor", bedVertices, fan, wet);
            AddRing("Pond submerged bank", .45f, .72f, _ => bed, _ => WaterLevel, wet);
            AddRing("Pond damp shoreline", .72f, .86f, _ => WaterLevel, i => crest + Mathf.Sin(i * 1.9f)*.025f, wet);
            AddRing("Pond earthen outer bank", .86f, 1f, i => crest + Mathf.Sin(i * 1.9f)*.025f,
                i => Ground(RingPoint(i,1,0).x,RingPoint(i,1,0).z)-.035f, bank);
            var surface = new List<Vector3> { new Vector3(PondCenter.x, WaterLevel, PondCenter.y) };
            for (int i = 0; i < n; i++) surface.Add(RingPoint(i,.72f,WaterLevel));
            WaterMesh = AddMesh("Pond horizontal water", surface, fan, water);
            Material ripple = MakeMaterial("Pond small sheltered ripples", new Color(.27f,.40f,.34f), .6f);
            for (int j = 0; j < 3; j++)
            {
                var v = new List<Vector3>(); var t = new List<int>();
                for (int i = 0; i <= 9; i++)
                {
                    float angle = -.4f + i * .13f + j * 1.9f, r = .65f + j*.25f;
                    foreach (float d in new[] { r, r+.018f }) v.Add(new Vector3(PondCenter.x+Mathf.Cos(angle)*d,WaterLevel+.003f,PondCenter.y+Mathf.Sin(angle)*d*.7f));
                    if (i == 0) continue;
                    int a=(i-1)*2; t.AddRange(new[] {a,a+3,a+1,a,a+2,a+3});
                }
                AddMesh("Pond ripple " + j,v,t,ripple);
            }
        }

        void AddRing(string label, float inner, float outer, System.Func<int,float> yInner, System.Func<int,float> yOuter, Material material)
        {
            var v=new List<Vector3>(); var t=new List<int>(); int n=_outline.Length;
            for(int i=0;i<n;i++) { v.Add(RingPoint(i,inner,yInner(i))); v.Add(RingPoint(i,outer,yOuter(i))); }
            for(int i=0;i<n;i++) { int a=i*2,b=((i+1)%n)*2; t.AddRange(new[] {a,b+1,a+1,a,b,b+1}); }
            AddMesh(label,v,t,material);
        }

        float OutlineRadius(float x,float z)
        {
            // Only used for vegetation/timber support, never movement or water collision.
            Vector2 p=new Vector2(x,z)-PondCenter;
            return Mathf.Sqrt(p.x*p.x/(2.8f*2.8f)+p.y*p.y/(2.3f*2.3f));
        }

        void BuildBurrow()
        {
            var v=new List<Vector3>(); var t=new List<int>(); const int segments=10;
            for(int i=0;i<=segments;i++)
            {
                float a=i*Mathf.PI/segments;
                float x=Mathf.Cos(a), y=Mathf.Sin(a);
                // Four vertices per arch spoke: mouth lip, outer soil, rear lip and soil.
                v.Add(new Vector3(x*1.02f,Ground(x*1.02f,1.45f)+y*1.02f,1.45f));
                float moundX=x*(1.55f+.16f*Mathf.Sin(i*2.4f));
                v.Add(new Vector3(moundX,Ground(moundX,.65f)+y*(1.45f+.15f*Mathf.Sin(i*1.7f)),.65f+.12f*Mathf.Sin(i*1.3f)));
                v.Add(new Vector3(x*1.02f,Ground(x*1.02f,.4f)+y*.85f,.4f));
                v.Add(new Vector3(x*1.65f,Mathf.Max(Ground(x*1.65f,-.55f),_datum+.3f)+y*.65f,-.55f));
                if(i==0)continue;
                int p=(i-1)*4,q=i*4;
                foreach(var edge in new[] {new[]{0,1},new[]{1,3},new[]{2,0}})
                    t.AddRange(new[]{p+edge[0],q+edge[0],q+edge[1],p+edge[0],q+edge[1],p+edge[1]});
            }
            Material earth=MakeMaterial("Mourner root bound den soil",new Color(.23f,.20f,.13f));
            if(earth.HasProperty("_Cull"))earth.SetInt("_Cull",0);
            AddMesh("Mourner earthen bank burrow",v,t,earth);
            var tracks=new List<Vector3> {new Vector3(-.62f,Ground(-.62f,1.1f)+.015f,1.1f),new Vector3(.62f,Ground(.62f,1.1f)+.015f,1.1f),
                new Vector3(.55f,Ground(.55f,2.8f)+.015f,2.8f),new Vector3(-.7f,Ground(-.7f,2.8f)+.015f,2.8f)};
            AddMesh("Mourner damp exit tracks",tracks,new List<int>{0,2,1,0,3,2},_mud);
        }

        Mesh AddMesh(string label,List<Vector3> vertices,List<int> triangles,Material material)
        {
            var mesh=new Mesh {name=label}; mesh.SetVertices(vertices);mesh.SetTriangles(triangles,0);mesh.RecalculateNormals();mesh.RecalculateBounds();
            _meshes.Add(mesh);
            var child=new GameObject(label);child.transform.SetParent(transform,false);
            child.AddComponent<MeshFilter>().sharedMesh=mesh;child.AddComponent<MeshRenderer>().sharedMaterial=material;
            return mesh;
        }

        public static void ApplySites(JArray sites)
        {
            if (sites == null) return;
            foreach (JObject site in sites)
                foreach (var instance in Instances)
                    if (instance != null && instance._siteId == site["id"]?.ToString())
                        instance.SetActive(site["active"]?.Value<bool>() == true);
        }

        public void SetActive(bool active)
        {
            Active = active;
            if (_mud == null) return;
            Color color = active ? new Color(.13f,.15f,.12f) : new Color(.28f,.25f,.20f);
            if (_mud.HasProperty("_BaseColor")) _mud.SetColor("_BaseColor", color);
            if (_mud.HasProperty("_Color")) _mud.SetColor("_Color", color);
            if (_mud.HasProperty("_Smoothness")) _mud.SetFloat("_Smoothness", active ? .38f : .02f);
        }

        void Update()
        {
            if (!Application.isPlaying || !Active || Time.time < _nextBreath) return;
            _nextBreath = Time.time + Random.Range(8f, 13f);
            var player = FindFirstObjectByType<RoaPlayerController>();
            if (player != null && (player.transform.position - transform.position).sqrMagnitude < 12f * 12f)
                RoaAudio.Active?.PlayMournerCue("idle", transform.position);
        }

        void OnDestroy()
        {
            Instances.Remove(this);
            foreach(var material in _materials) { if (Application.isPlaying) Destroy(material); else DestroyImmediate(material); }
            foreach(var mesh in _meshes) { if (Application.isPlaying) Destroy(mesh); else DestroyImmediate(mesh); }
        }
    }
}
