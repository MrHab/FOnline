#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using UnityEngine;
using UnityEngine.Rendering;

namespace RealmOfAshes.EditorTools
{
    public static partial class RoaVredefortBackdropBaker
    {
        sealed class Edge
        {
            public Vector2 a,b;public RoaWorldMapSectorAppearance owner;
        }
        sealed class BoundaryGround
        {
            public RoaWorldMapSectorAppearance owner;public Mesh mesh;public RoaMeshSurfaceHeight heights;
            public BoundaryGround(RoaWorldMapSectorAppearance p,bool mobile){owner=p;mesh=mobile?p.MobileGround:p.DesktopGround;heights=new RoaMeshSurfaceHeight(mesh);}
            public float Height(Vector2 p)
            {
                var b=mesh.bounds;
                float x=Mathf.Lerp(b.min.x,b.max.x,(p.x-owner.MapMin.x)/20),z=Mathf.Lerp(b.max.z,b.min.z,(p.y-owner.MapMin.y)/20);
                if(!heights.TryHeight(x,z,out float h))throw new InvalidOperationException("Missing saved boundary ground: "+owner.name+" "+p);
                return owner.transform.localPosition.y+h*owner.transform.localScale.y;
            }
            public IEnumerable<Vector2> Points(Edge e)
            {
                var b=mesh.bounds;
                foreach(var v in mesh.vertices)
                {
                    Vector2 p=new Vector2(owner.MapMin.x+(v.x-b.min.x)/b.size.x*20,owner.MapMin.y+(b.max.z-v.z)/b.size.z*20);
                    if(Segment(p,e.a,e.b,out _) < .0002f)yield return p;
                }
            }
        }
        sealed class Landscape
        {
            public JObject source;public Edge[] edges;public HashSet<(int,int)> cells;
            public Dictionary<RoaWorldMapSectorAppearance,BoundaryGround> boundaries;
            public bool mobile;
            readonly Dictionary<JToken,Vector2[]> riverPolygons=new Dictionary<JToken,Vector2[]>();
            readonly KeyValuePair<Vector2[],float>[] junctions;
            public Landscape(JObject config,RoaWorldMapSectorAppearance[] owners,bool lower)
            {
                source=config;mobile=lower;boundaries=new Dictionary<RoaWorldMapSectorAppearance,BoundaryGround>();
                junctions=(source["waterJunctions"]??new JArray()).Select(j=>new KeyValuePair<Vector2[],float>(((JArray)j["points"]).Select(P).ToArray(),(float)j["level"])).ToArray();
                foreach(var river in source["rivers"])
                {
                    var points=(JArray)river["points"];var left=new List<Vector2>();var right=new List<Vector2>();
                    for(int i=0;i<points.Count;i++){CrossSection(points,i,true,0,out var a,out var b);left.Add(a);right.Add(b);}right.Reverse();left.AddRange(right);riverPolygons.Add(river,left.ToArray());
                }
                cells=owners.Select(o=>((int)(o.MapMin.x/20),(int)(o.MapMin.y/20))).ToHashSet();var list=new List<Edge>();
                foreach(var o in owners)
                {
                    int x=(int)o.MapMin.x/20,y=(int)o.MapMin.y/20;Vector2 a=o.MapMin,b=o.MapMax;
                    void Add(int dx,int dy,Vector2 p,Vector2 q){if(!cells.Contains((x+dx,y+dy)))list.Add(new Edge{a=p,b=q,owner=o});}
                    Add(-1,0,a,new Vector2(a.x,b.y));Add(1,0,new Vector2(b.x,a.y),b);
                    Add(0,-1,a,new Vector2(b.x,a.y));Add(0,1,new Vector2(a.x,b.y),b);
                }
                edges=list.ToArray();foreach(var o in edges.Select(e=>e.owner).Distinct())boundaries.Add(o,new BoundaryGround(o,lower));
            }
            public bool Inside(Vector2 p)=>cells.Contains((Mathf.FloorToInt(p.x/20),Mathf.FloorToInt(p.y/20)));
            public float Boundary(Vector2 p,out Vector2 nearest,out Edge edge)
            {
                float best=float.PositiveInfinity;nearest=default;edge=null;
                foreach(var e in edges){float d=Segment(p,e.a,e.b,out Vector2 q);if(d<best){best=d;nearest=q;edge=e;}}return best;
            }
            public float RoadDistance(Vector2 p)
            {
                float best=float.PositiveInfinity;
                foreach(var road in source["roads"]) {var points=(JArray)road["points"];for(int i=1;i<points.Count;i++)best=Mathf.Min(best,Segment(p,P(points[i-1]),P(points[i]),out _));}return best;
            }
            public float RiverDistance(Vector2 p,out float level,out float halfWidth)
            {
                foreach(var junction in junctions)
                    if(Contains(p,junction.Key))
                    {level=junction.Value;halfWidth=6;return 0;}
                float best=float.PositiveInfinity;level=0;halfWidth=1;JToken selected=null;
                foreach(var river in source["rivers"])
                {
                    var points=(JArray)river["points"];
                    for(int i=1;i<points.Count;i++)
                    {
                        var a=points[i-1];var b=points[i];Vector2 u=P(a),v=P(b);float d=Segment(p,u,v,out var q);
                        if(d>=best)continue;best=d;selected=river;float t=Vector2.Distance(u,v)<.001f?0:Vector2.Dot(q-u,v-u)/(v-u).sqrMagnitude;
                        level=Mathf.Lerp((float)a[2],(float)b[2],t);halfWidth=Mathf.Lerp((float)a[3],(float)b[3],t);
                    }
                }
                if(selected==null)return best;
                var polygon=riverPolygons[selected];bool inside=false;float shore=float.PositiveInfinity;
                for(int i=0,j=polygon.Length-1;i<polygon.Length;j=i++)
                {
                    var a=polygon[j];var b=polygon[i];if((a.y>p.y)!=(b.y>p.y)&&p.x<(b.x-a.x)*(p.y-a.y)/(b.y-a.y)+a.x)inside=!inside;
                    shore=Mathf.Min(shore,Segment(p,a,b,out _));
                }
                return inside?Mathf.Max(0,halfWidth-shore):halfWidth+shore;
            }
            public float Natural(Vector2 p,out float ridge)
            {
                var frame=source["frame"];float angle=(float)frame["rotationDegrees"]*Mathf.Deg2Rad;
                float dx=p.x-(float)frame["centreX"],dy=p.y-(float)frame["centreY"];
                float x=Mathf.Cos(angle)*dx-Mathf.Sin(angle)*dy,y=Mathf.Sin(angle)*dx+Mathf.Cos(angle)*dy;
                float theta=Mathf.Atan2(y/139,x/178),northwest=(-Mathf.Cos(theta)-Mathf.Sin(theta))*.7071068f;
                float preserved=.30f+.70f*Smooth(-.3f,.7f,northwest);
                float broken=.65f+.2f*Mathf.Sin(theta*5+.7f)+.15f*Mathf.Cos(theta*9-1.3f);
                float road=RoadDistance(p);ridge=0;
                int layer=0;
                foreach(var ring in source["rings"])
                {
                    float r=Mathf.Sqrt(x*x/Mathf.Pow((float)ring["radiusX"],2)+y*y/Mathf.Pow((float)ring["radiusY"],2));
                    float warp=.018f*Mathf.Sin(theta*3)+.011f*Mathf.Cos(theta*7)+.008f*Mathf.Sin(p.x*.041f+p.y*.062f);
                    float d=(r-1+warp)/(float)ring["width"];
                    // Different breaches in each resistant layer, plus common radial drainage.
                    float drainage=1-.96f*Mathf.Pow(.5f+.5f*Mathf.Sin(theta*7+.22f*Mathf.Sin(theta*3)),5);
                    float breach=1-.85f*Mathf.Pow(.5f+.5f*Mathf.Sin(theta*(11+layer*2)+layer*1.7f),10);
                    float crag=.78f+.44f*Mathf.PerlinNoise(p.x*.19f+layer*13,p.y*.19f+31);
                    ridge+=Mathf.Exp(-Mathf.Abs(d)*(d<0?1.6f:1.05f))*(float)ring["height"]*preserved*broken*drainage*breach*crag;
                    layer++;
                }
                ridge*=Mathf.Lerp(.08f,1,Smooth(4,17,road));
                float rolling=.13f+.07f*Mathf.Sin(p.x*.017f)*Mathf.Cos(p.y*.021f)+.13f*(Mathf.PerlinNoise(p.x*.016f+27,p.y*.016f+11)-.5f)
                    +.055f*(Mathf.PerlinNoise(p.x*.067f+53,p.y*.067f+37)-.5f);
                float h=rolling+ridge;
                float river=RiverDistance(p,out float water,out float width),rnorm=river/Mathf.Max(.1f,width);
                if(rnorm<2.8f){float channel=water-.075f+.04f*(rnorm*rnorm-1);h=Mathf.Lerp(channel,h,Smooth(1.4f,2.8f,rnorm));}
                return h;
            }
            public float Height(Vector2 p)
            {
                float h=Natural(p,out _);float d=Boundary(p,out Vector2 q,out Edge e),blend=(float)source["seamBlendPoints"];
                if(d>=blend)return h;
                float edge=boundaries[e.owner].Height(q);Vector2 normal=(p-q).normalized;
                float derivative=0;
                if(d>.0001f)
                {
                    Vector2 inner=q-normal*.25f;
                    if(inner.x>=e.owner.MapMin.x&&inner.x<=e.owner.MapMax.x&&inner.y>=e.owner.MapMin.y&&inner.y<=e.owner.MapMax.y)
                        derivative=Mathf.Clamp((edge-boundaries[e.owner].Height(inner))/.25f,-.06f,.06f);
                }
                h=Mathf.Lerp(edge+derivative*d*Mathf.Exp(-d/6),h,Smooth(0,blend,d));
                float river=RiverDistance(p,out float water,out float width);
                if(river<width*1.25f)h=Mathf.Lerp(h,Mathf.Min(h,water-.045f),Smooth(0,.8f,d));
                return h;
            }
            public Color Colour(Vector2 p)
            {
                Natural(p,out float ridge);float river=RiverDistance(p,out _,out float width),road=RoadDistance(p);
                float noise=Mathf.PerlinNoise(p.x*.043f+21,p.y*.043f+65);
                Color dry=Color.Lerp(new Color(.34f,.33f,.24f),new Color(.43f,.39f,.28f),noise);
                Color c=Color.Lerp(dry,new Color(.49f,.47f,.39f),Smooth(.15f,.65f,ridge));
                c=Color.Lerp(new Color(.27f,.32f,.23f),c,Smooth(width*1.5f,width*6+4,river));
                c=Color.Lerp(new Color(.33f,.30f,.23f),c,Smooth(1,7,road));
                float d=Boundary(p,out _,out _);c=Color.Lerp(new Color(.27f,.26f,.21f),c,Smooth(0,16,d));c.a=Smooth(.1f,.6f,ridge);return c;
            }
            public int Spacing(Vector2 p)
            {
                float r=Vector2.Distance(p,new Vector2(188,158));
                if(RiverDistance(p,out _,out _)<12)return mobile?2:1;
                return r<360?(mobile?4:2):10;
            }
            public Mesh BuildGround()
            {
                var vertices=new List<Vector3>();var colors=new List<Color>();var uv=new List<Vector2>();var indices=new List<int>();
                var nodes=new Dictionary<(int,int),int>();
                int Add(Vector2 p)
                {
                    var key=(Mathf.RoundToInt(p.x*10000),Mathf.RoundToInt(p.y*10000));if(nodes.TryGetValue(key,out int at))return at;
                    int id=vertices.Count;nodes.Add(key,id);vertices.Add(V(p,Height(p)));colors.Add(Colour(p));uv.Add(new Vector2(p.x/380,p.y/300));return id;
                }
                var edgePoints=edges.ToDictionary(e=>e,e=>boundaries[e.owner].Points(e).ToArray());
                IEnumerable<Vector2> Along(Vector2 a,Vector2 b,int step,int bx,int by)
                {
                    var points=new List<Vector2>{a,b};Vector2 d=b-a;bool vertical=Mathf.Abs(d.x)<.0001f;
                    bool blockEdge=vertical?Mathf.Abs(a.x-bx)<.0001f||Mathf.Abs(a.x-(bx+20))<.0001f:Mathf.Abs(a.y-by)<.0001f||Mathf.Abs(a.y-(by+20))<.0001f;
                    if(blockEdge)
                    {
                        Vector2 other=(a+b)*.5f+(vertical?new Vector2(a.x==bx?-1:1,0):new Vector2(0,a.y==by?-1:1));
                        int adjacent=Spacing(new Vector2(Mathf.Floor(other.x/20)*20+10,Mathf.Floor(other.y/20)*20+10));
                        int spacing=Gcd(step,adjacent);float lo=vertical?Mathf.Min(a.y,b.y):Mathf.Min(a.x,b.x),hi=vertical?Mathf.Max(a.y,b.y):Mathf.Max(a.x,b.x);
                        for(float t=Mathf.Ceil(lo/spacing)*spacing;t<hi;t+=spacing)if(t>lo+.0001f)points.Add(vertical?new Vector2(a.x,t):new Vector2(t,a.y));
                        foreach(var e in edges)
                        {
                            if(Segment((a+b)*.5f,e.a,e.b,out _)>.0003f)continue;
                            foreach(var p in edgePoints[e])if(Segment(p,a,b,out _) < .0003f&&Vector2.Dot(p-a,d)>.000001f&&Vector2.Dot(b-p,d)>.000001f)points.Add(vertical?new Vector2(a.x,p.y):new Vector2(p.x,a.y));
                        }
                    }
                    return points.OrderBy(p=>Vector2.Dot(p-a,d)).Distinct();
                }
                var extent=source["extent"];
                for(int by=(int)extent["minY"];by<(int)extent["maxY"];by+=20)for(int bx=(int)extent["minX"];bx<(int)extent["maxX"];bx+=20)
                {
                    if(cells.Contains((bx/20,by/20)))continue;int step=Spacing(new Vector2(bx+10,by+10));
                    for(int iy=by;iy<by+20;iy+=step)for(int ix=bx;ix<bx+20;ix+=step)
                    {
                        Vector2[] q={new Vector2(ix,iy),new Vector2(ix+step,iy),new Vector2(ix+step,iy+step),new Vector2(ix,iy+step)};
                        int centre=Add(new Vector2(ix+step*.5f,iy+step*.5f));
                        for(int k=0;k<4;k++){var side=Along(q[k],q[(k+1)%4],step,bx,by).ToArray();for(int j=1;j<side.Length;j++){int a=Add(side[j-1]),b=Add(side[j]);if(a==b)continue;indices.Add(centre);indices.Add(a);indices.Add(b);}}
                    }
                }
                var mesh=new Mesh{name=mobile?"Vredefort exterior mobile":"Vredefort exterior desktop",indexFormat=IndexFormat.UInt32};
                mesh.SetVertices(vertices);mesh.SetTriangles(indices,0);mesh.SetColors(colors);mesh.SetUVs(0,uv);mesh.RecalculateNormals();mesh.RecalculateBounds();mesh.RecalculateTangents();return mesh;
            }
        }
        static Vector2 P(JToken token)=>new Vector2((float)token[0],(float)token[1]);
        static bool Contains(Vector2 p,Vector2[] polygon)
        {
            bool inside=false;
            for(int i=0,j=polygon.Length-1;i<polygon.Length;j=i++)
            {
                var a=polygon[j];var b=polygon[i];
                if((a.y>p.y)!=(b.y>p.y)&&p.x<(b.x-a.x)*(p.y-a.y)/(b.y-a.y)+a.x)inside=!inside;
            }
            return inside;
        }
        static void CrossSection(JArray points,int i,bool water,float fixedWidth,out Vector2 left,out Vector2 right)
        {
            Vector2 at=P(points[i]),incoming=i>0?(at-P(points[i-1])).normalized:(P(points[i+1])-at).normalized;
            Vector2 outgoing=i+1<points.Count?(P(points[i+1])-at).normalized:incoming;
            Vector2 n1=new Vector2(-incoming.y,incoming.x),n2=new Vector2(-outgoing.y,outgoing.x),normal=(n1+n2).normalized;
            float half=water?(float)points[i][3]:fixedWidth;
            Vector2 offset=normal*(half/Mathf.Max(.5f,Vector2.Dot(normal,n2)));left=at-offset;right=at+offset;
        }
        static Vector3 V(Vector2 p,float h)=>new Vector3((p.x-190)*.1f,h,(150-p.y)*.1f);
        static float Smooth(float a,float b,float t){t=Mathf.Clamp01((t-a)/(b-a));return t*t*(3-2*t);}
        static int Gcd(int a,int b){while(b!=0){int q=a%b;a=b;b=q;}return a;}
        static float Segment(Vector2 p,Vector2 a,Vector2 b,out Vector2 q){float t=(b-a).sqrMagnitude<1e-8f?0:Mathf.Clamp01(Vector2.Dot(p-a,b-a)/(b-a).sqrMagnitude);q=Vector2.Lerp(a,b,t);return Vector2.Distance(p,q);}
    }
}
#endif
