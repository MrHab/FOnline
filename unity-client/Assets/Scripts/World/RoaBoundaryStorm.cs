using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.Rendering;

namespace RealmOfAshes.World
{
    /// <summary>Bounded atmospheric warning outside the authored playable contour, independent of weather.</summary>
    [ExecuteAlways,DisallowMultipleComponent]
    public sealed class RoaBoundaryStorm : MonoBehaviour
    {
        public string LocationId;
        public int LightningCount {get;private set;}
        public int DesktopVertices=>_desktopMesh!=null?_desktopMesh.vertexCount:0;
        public int MobileVertices=>_mobileMesh!=null?_mobileMesh.vertexCount:0;
        public bool Mobile=>_mobile;
        sealed class Edge {public Vector2 a,b,outward;}
        sealed class Bolt {public LineRenderer core,glow;public double next,start=-100;public int seed;public Vector2 anchor;}
        static JObject _plan;static Edge[] _all;static Vector2[] _polygon;
        readonly List<UnityEngine.Object> _owned=new List<UnityEngine.Object>();
        readonly List<Bolt> _bolts=new List<Bolt>();readonly Dictionary<Vector2,float> _heights=new Dictionary<Vector2,float>();
        RoaRuntimeSectorWater _runtimeWater;
        public int GlobalWaterLoadedCount=>_runtimeWater?.LoadedCount??0;
        public int GlobalWaterFullProfileCount=>_runtimeWater?.FullProfileCount??0;
        Edge[] _edges;RoaSectorSurface.Profile _profile;RoaMeshSurfaceHeight _localGround;RoaWorldMapSectorAppearance[] _sectors;RoaWorldExteriorSurface[] _exterior;
        Mesh _desktopMesh,_mobileMesh;GameObject _generated,_desktop,_mobileNode;Material _fog,_arc;bool _pending,_mobile,_configured;float _units;
        const HideFlags Transient=HideFlags.DontSaveInEditor|HideFlags.DontSaveInBuild;
        public static RoaBoundaryStorm Ensure(RoaWorldPerimeterWall wall)
        {
            var present=wall.GetComponentInChildren<RoaBoundaryStorm>(true);if(present!=null)return present;
            var node=new GameObject("Outside boundary storm"){layer=wall.gameObject.layer};node.SetActive(false);node.transform.SetParent(wall.transform,false);var storm=node.AddComponent<RoaBoundaryStorm>();storm.LocationId=wall.LocationId;node.SetActive(true);return storm;
        }
        static void Source()
        {
            if(_plan!=null)return;var text=Resources.Load<TextAsset>("RealmOfAshes/WorldPerimeterWall");if(text==null)throw new InvalidOperationException("Boundary storm contour source absent");_plan=JObject.Parse(text.text);
            _all=_plan["lines"].Select(row=>
            {
                Vector2 P(JToken p)=>new Vector2(p[0].Value<float>(),p[1].Value<float>());var a=P(row["originalA"]);var b=P(row["originalB"]);var d=(b-a).normalized;
                return new Edge{a=a,b=b,outward=new Vector2(d.y,-d.x)};
            }).ToArray();_polygon=_all.Select(e=>e.a).ToArray();
        }
        public static bool InsidePlayable(Vector2 point)
        {
            Source();bool inside=false;for(int i=0,j=_polygon.Length-1;i<_polygon.Length;j=i++){var a=_polygon[i];var b=_polygon[j];if((a.y>point.y)!=(b.y>point.y)&&point.x<(b.x-a.x)*(point.y-a.y)/(b.y-a.y)+a.x)inside=!inside;}return inside;
        }
        void OnEnable(){_pending=true;_exterior=null;
#if UNITY_EDITOR
            UnityEditor.EditorApplication.update+=EditorTick;
#endif
        }
#if UNITY_EDITOR
        void EditorTick()
        {
            // The current Editor update can still contain this delegate after
            // an earlier callback destroyed the preview scene and unsubscribed.
            if(this==null){UnityEditor.EditorApplication.update-=EditorTick;return;}
            if(!Application.isPlaying&&isActiveAndEnabled)Advance(UnityEditor.EditorApplication.timeSinceStartup);
        }
#endif
        void Update(){if(Application.isPlaying)Advance(Time.unscaledTimeAsDouble);}
        void OnDisable(){
#if UNITY_EDITOR
            UnityEditor.EditorApplication.update-=EditorTick;
#endif
            Clear();
        }
        T Own<T>(T value)where T:UnityEngine.Object{value.hideFlags=Transient;_owned.Add(value);return value;}
        void Clear()
        {
            if (_generated != null)
            {
                if (Application.isPlaying) Destroy(_generated);
                else DestroyImmediate(_generated);
            }
            foreach (var value in _owned)
                if (value != null)
                {
                    if (Application.isPlaying) Destroy(value);
                    else DestroyImmediate(value);
                }
            _owned.Clear();
            _bolts.Clear();
            _heights.Clear();
            _generated = _desktop = _mobileNode = null;
            _desktopMesh = _mobileMesh = null;
        }
        bool Global=>string.IsNullOrEmpty(LocationId);
        bool CanSampleGround()
        {
            if (!Global) return true;
            _exterior ??= transform.root.GetComponentsInChildren<RoaWorldExteriorSurface>(true);
            foreach (var surface in _exterior)
                if (surface != null && surface.PackedHeights && !RoaWorldMapPackedHeightCache.IsPublicationReady)
                    return false;
            return true;
        }
        public void Rebuild()
        {
            // The additive scene starts updating before the map finishes loading its height bundles.
            _exterior = null;
            if (!CanSampleGround()) { _pending = true; return; }
            Clear();Source();_pending=false;_profile=Global?null:RoaSectorSurface.Find(LocationId);if(!Global&&_profile==null)throw new InvalidOperationException("Boundary storm native frame absent "+LocationId);
            _units=Global?1f/160:_profile.gain/160;_edges=_all.Where(e=>Global||Mathf.Min(e.a.x,e.b.x)<=_profile.mapMinX+_profile.mapSpan+5&&Mathf.Max(e.a.x,e.b.x)>=_profile.mapMinX-5&&Mathf.Min(e.a.y,e.b.y)<=_profile.mapMinY+_profile.mapSpan+5&&Mathf.Max(e.a.y,e.b.y)>=_profile.mapMinY-5).ToArray();
            _sectors=Global?transform.root.GetComponentsInChildren<RoaWorldMapSectorAppearance>(true):Array.Empty<RoaWorldMapSectorAppearance>();
            if(!Global){var location=GetComponentInParent<RoaUnityLocationScene>();var filter=location?.GroundRenderer?.GetComponent<MeshFilter>();if(filter!=null)_localGround=new RoaMeshSurfaceHeight(filter.sharedMesh.vertices.Select(filter.transform.TransformPoint).ToArray(),filter.sharedMesh.triangles);}
            _generated=new GameObject("Generated atmospheric warning (transient)"){hideFlags=Transient,layer=gameObject.layer};_generated.transform.SetParent(transform,false);
            _fog=Own(new Material(Resources.Load<Shader>("RealmOfAshes/BoundaryStormFog")){name="Outside contour mist"});_fog.SetFloat("_UnitsPerMetre",_units);_arc=Own(new Material(Resources.Load<Shader>("RealmOfAshes/BoundaryStormArc")){name="Outside contour lightning"});
            _desktopMesh=BuildFog(false);_mobileMesh=BuildFog(true);_desktop=MeshNode("Desktop mist",_desktopMesh);_mobileNode=MeshNode("Mobile mist",_mobileMesh);
            // Overview strokes stay readable after the map's 1:160 reduction.
            for(int i=0;i<(Global?6:3);i++){var bolt=new Bolt{seed=193+i*977,next=i*.83};bolt.core=Line("Lightning core "+i,Global?8f:.45f);bolt.glow=Line("Lightning glow "+i,Global?18f:1.6f);_bolts.Add(bolt);}
            if(!_configured)_mobile=Application.isMobilePlatform||Screen.height<=500;ApplyQuality();
        }
        GameObject MeshNode(string name,Mesh mesh){var node=new GameObject(name){hideFlags=Transient,layer=gameObject.layer};node.transform.SetParent(_generated.transform,false);node.AddComponent<MeshFilter>().sharedMesh=mesh;var r=node.AddComponent<MeshRenderer>();r.sharedMaterial=_fog;r.shadowCastingMode=ShadowCastingMode.Off;r.receiveShadows=false;return node;}
        LineRenderer Line(string name,float width){var node=new GameObject(name){hideFlags=Transient,layer=gameObject.layer};node.transform.SetParent(_generated.transform,false);var r=node.AddComponent<LineRenderer>();r.sharedMaterial=_arc;r.useWorldSpace=false;r.widthMultiplier=width*_units;r.positionCount=15;r.numCornerVertices=2;r.numCapVertices=2;r.shadowCastingMode=ShadowCastingMode.Off;r.receiveShadows=false;r.enabled=false;return r;}
        Vector3 Local(Vector2 point,float height)=>Global?new Vector3((point.x-190)*.1f,height,(150-point.y)*.1f):new Vector3(((point.x-_profile.mapMinX)/_profile.mapSpan-.5f)*_profile.width,height,(.5f-(point.y-_profile.mapMinY)/_profile.mapSpan)*_profile.depth);
        public Vector2 MapPoint(Vector3 point)=>Global?new Vector2(point.x/.1f+190,150-point.z/.1f):new Vector2(_profile.mapMinX+(point.x/_profile.width+.5f)*_profile.mapSpan,_profile.mapMinY+(.5f-point.z/_profile.depth)*_profile.mapSpan);
        float Height(Vector2 point)
        {
            if(_heights.TryGetValue(point,out float height))return height;height=float.NegativeInfinity;
            if(Global){foreach(var s in _sectors)if(s.TryHeight(point,out float h))height=Mathf.Max(height,h);foreach(var s in _exterior)if(s.TryHeight(point,out float h))height=Mathf.Max(height,h);}
            else if(_localGround!=null){var p=Local(point,0);_localGround.TryHeight(Mathf.Clamp(p.x,-_profile.width/2+.001f,_profile.width/2-.001f),Mathf.Clamp(p.z,-_profile.depth/2+.001f,_profile.depth/2-.001f),out height);}
            if(float.IsInfinity(height)||float.IsNaN(height))height=Global?.32f:0;
            // Mist sits above the visible surface, including water. Sampling only
            // the submerged bed leaves hard rectangular intersections with water.
            if(Global)
            {
                foreach(var s in _sectors)
                {
                    var edgePoint=new Vector2(Mathf.Clamp(point.x,s.MapMin.x,s.MapMax.x),Mathf.Clamp(point.y,s.MapMin.y,s.MapMax.y));if((point-edgePoint).sqrMagnitude>25)continue;
                    string id=s.name.Replace("_LocalAppearance","");if(_runtimeWater==null)_runtimeWater=new RoaRuntimeSectorWater();var p=_runtimeWater.Find(id);if(p==null)continue;
                    float x=((edgePoint.x-p.mapMinX)/p.mapSpan-.5f)*p.width,z=(.5f-(edgePoint.y-p.mapMinY)/p.mapSpan)*p.depth;var water=RoaSectorSurface.WaterAt(p,x,z);
                    if(water.Inside)height=Mathf.Max(height,s.transform.localPosition.y+water.Height*s.transform.localScale.y);
                }
            }
            else
            {
                var q=Local(point,0);var water=RoaSectorSurface.WaterAt(_profile,Mathf.Clamp(q.x,-_profile.width/2+.001f,_profile.width/2-.001f),Mathf.Clamp(q.z,-_profile.depth/2+.001f,_profile.depth/2-.001f));if(water.Inside)height=Mathf.Max(height,water.Height);
            }
            _heights[point]=height;return height;
        }
        Mesh BuildFog(bool mobile)
        {
            var vertices=new List<Vector3>();var uv=new List<Vector2>();var band=new List<Vector2>();var colors=new List<Color>();var indices=new List<int>();int across=mobile?2:3,layers=mobile?1:3;
            var contourDistances = new Dictionary<Vector2, float>();
            float DistanceToContour(Vector2 point)
            {
                if (contourDistances.TryGetValue(point, out float nearest)) return nearest;
                nearest = float.PositiveInfinity;
                foreach (var edge in _all)
                {
                    var segment = edge.b - edge.a;
                    float t = Mathf.Clamp01(Vector2.Dot(point - edge.a, segment) / segment.sqrMagnitude);
                    nearest = Mathf.Min(nearest, (point - edge.a - segment * t).magnitude);
                }
                contourDistances.Add(point, nearest);
                return nearest;
            }
            void AddVertex(Vector2 point, float elevation, float bandPosition, float alpha, float along)
            {
                vertices.Add(Local(point, Height(point) + elevation * _units));
                uv.Add(point * 16 / 15);
                band.Add(new Vector2(bandPosition, along));
                // Feather re-entrant corners where a quad crossing the contour is rejected.
                float distance = DistanceToContour(point);
                colors.Add(new Color(1, 1, 1, alpha * Mathf.SmoothStep(0, 1, Mathf.Clamp01(distance * 16 / 13))));
            }
            void Quad(Vector2 a,Vector2 b,Vector2 c,Vector2 d,float za,float zb,float zc,float zd,float ba,float bb,float bc,float bd,float aa,float ab,float ac,float ad,float alongA,float alongB)
            {
                if (InsidePlayable(a) || InsidePlayable(b) || InsidePlayable(c) || InsidePlayable(d)
                    || InsidePlayable((a + b + c + d) * .25f)) return;
                int start = vertices.Count;
                AddVertex(a, za, ba, aa, alongA);
                AddVertex(b, zb, bb, ab, alongB);
                AddVertex(c, zc, bc, ac, alongB);
                AddVertex(d, zd, bd, ad, alongA);
                indices.Add(start);
                indices.Add(start + 1);
                indices.Add(start + 2);
                indices.Add(start);
                indices.Add(start + 2);
                indices.Add(start + 3);
            }
            foreach(var edge in _edges)
            {
                int count=Mathf.CeilToInt(Vector2.Distance(edge.a,edge.b)*16/(mobile?20:10));
                for(int i=0;i<count;i++)for(int j=0;j<across;j++)
                {
                    float step=Vector2.Distance(edge.a,edge.b)*16/count;
                    float alongA=Mathf.Min(i,count-i)*step/12,alongB=Mathf.Min(i+1,count-i-1)*step/12;
                    float lo=Mathf.Lerp(2,72,j/(float)across),hi=Mathf.Lerp(2,72,(j+1)/(float)across);Vector2 a=Vector2.Lerp(edge.a,edge.b,i/(float)count),b=Vector2.Lerp(edge.a,edge.b,(i+1)/(float)count),al=a+edge.outward*lo/16,bl=b+edge.outward*lo/16,bh=b+edge.outward*hi/16,ah=a+edge.outward*hi/16;
                    for(int l=0;l<layers;l++){float h=3+l*4,alpha=mobile?.9f:.55f;Quad(al,bl,bh,ah,h,h,h,h,j/(float)across,j/(float)across,(j+1)/(float)across,(j+1)/(float)across,alpha,alpha,alpha,alpha,alongA,alongB);}
                    float depth=(lo+hi)*.5f/16;var x=a+edge.outward*depth;var y=b+edge.outward*depth;float w=(j+.5f)/across;
                    Quad(x,y,y,x,-1,-1,11,11,w,w,w,w,0,0,.65f,.65f,alongA,alongB);Quad(x,y,y,x,11,11,24,24,w,w,w,w,.65f,.65f,0,0,alongA,alongB);
                }
            }
            var mesh=Own(new Mesh{name=mobile?"Outside mobile mist":"Outside desktop mist",indexFormat=IndexFormat.UInt32});mesh.SetVertices(vertices);mesh.SetUVs(0,uv);mesh.SetUVs(1,band);mesh.SetColors(colors);mesh.SetTriangles(indices,0);mesh.RecalculateBounds();mesh.bounds=new Bounds(mesh.bounds.center,mesh.bounds.size+Vector3.up*4*_units);return mesh;
        }
        public void SetMobile(bool mobile){_configured=true;_mobile=mobile;if(_desktop!=null && _mobileNode!=null)ApplyQuality();}
        void ApplyQuality(){_desktop.SetActive(!_mobile);_mobileNode.SetActive(_mobile);}
        void StartBolt(Bolt bolt,Vector2 point,double now){bolt.anchor=point;bolt.start=now;bolt.next=now+3.3+(bolt.seed%13)*.23;bolt.seed+=43;LightningCount++;}
        public void PreviewStrikeNear(Vector2 point,double now)
        {
            if (!CanSampleGround()) return;
            if(_pending||_generated==null)Rebuild();var edge=_edges.OrderBy(e=>Vector2.Distance((e.a+e.b)*.5f,point)).First();var d=edge.b-edge.a;float t=Mathf.Clamp01(Vector2.Dot(point-edge.a,d)/d.sqrMagnitude);var anchor=edge.a+d*t+edge.outward*28/16;StartBolt(_bolts[0],anchor,now);Advance(now+.04);
        }
        public void Advance(double now)
        {
            if (!CanSampleGround()) return;
            if(_pending||_generated==null)Rebuild();if(_edges.Length==0)return;
            int count=_mobile?(Global?3:2):_bolts.Count;
            for(int i=0;i<_bolts.Count;i++)
            {
                var bolt=_bolts[i];if(i>=count){bolt.core.enabled=bolt.glow.enabled=false;continue;}
                if(now>=bolt.next){var e=_edges[(bolt.seed*31+i)%_edges.Length];float t=.08f+(bolt.seed%83)/100f;var point=Vector2.Lerp(e.a,e.b,t)+e.outward*(18+bolt.seed%43)/16;if(!InsidePlayable(point))StartBolt(bolt,point,now);else bolt.next=now+1;}
                float age=(float)(now-bolt.start);bool active=age>=0&&age<.38f;bolt.core.enabled=bolt.glow.enabled=active;if(!active)continue;
                float alpha=Mathf.Clamp01(1-age/.38f)*(age<.1f||age>.16f?1:.28f);var color=new Color(.66f,.89f,1,alpha);bolt.core.startColor=bolt.core.endColor=color;bolt.glow.startColor=bolt.glow.endColor=new Color(.25f,.46f,.55f,alpha*.18f);
                float floor=Height(bolt.anchor);var positions=new Vector3[15];for(int k=0;k<15;k++){float t=k/14f;var jitter=new Vector2(Mathf.PerlinNoise(bolt.seed+k*.63f,(float)now*27)-.5f,Mathf.PerlinNoise(k*.41f+59,bolt.seed+(float)now*31)-.5f)*(k==0?0:6)/16;positions[k]=Local(bolt.anchor+jitter,floor+(2+t*(100+bolt.seed%51))*_units);}bolt.core.SetPositions(positions);bolt.glow.SetPositions(positions);
            }
        }
    }
}
