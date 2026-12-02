using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;

namespace RealmOfAshes.World
{
    /// <summary>Visible/physical portal excavation only; full terrain sampling remains untouched.</summary>
    public static class RoaRailTunnelMouthAccess
    {
        public const string Revision="roa.railTunnelMouthAccess.v3";
        public const float Length=12;
        public const string MeshName="FreightTunnelApproachRetaining";
        struct Double3
        {
            public double x,y,z;
            public Double3(double x,double y,double z){this.x=x;this.y=y;this.z=z;}
            public static implicit operator Double3(Vector3 p)=>new Double3(p.x,p.y,p.z);
            public Vector3 Float32()=>new Vector3((float)x,(float)y,(float)z);
        }
        struct Double2
        {
            public double x,y;public Double2(double x,double y){this.x=x;this.y=y;}
            public static implicit operator Double2(Vector2 p)=>new Double2(p.x,p.y);
            public Vector2 Float32()=>new Vector2((float)x,(float)y);
        }
        struct Vertex {public Vector3 stored;public Double3 world;public Double2 uv;public int original;}
        struct Plane {public Vector3 point,normal;}
        sealed class Section {public Vector3 centre,left,right;public float station;}
        sealed class CutPiece {public Plane[] planes;public float minX,maxX,minZ,maxZ;}
        sealed class Corridor {public readonly List<Section> sections=new List<Section>();public readonly List<CutPiece> pieces=new List<CutPiece>();}

        static Vector3 At(RoaSectorSurface.RailInfrastructure route,float station)
        {
            var p=route.points;
            if(station<p[0].alongMetres-.001f||station>p[p.Length-1].alongMetres+.001f)throw new InvalidOperationException("Portal approach leaves its actual railway source");
            int a=0,b=p.Length-1;while(b-a>1){int m=(a+b)/2;if(station<=p[m].alongMetres)b=m;else a=m;}
            return Vector3.Lerp(p[a].Vector,p[b].Vector,Mathf.InverseLerp(p[a].alongMetres,p[b].alongMetres,station));
        }
        static List<Corridor> Corridors(RoaSectorSurface.Profile profile)
        {
            var result=new List<Corridor>();var seen=new HashSet<string>(StringComparer.Ordinal);
            foreach(var route in profile.railInfrastructure??Array.Empty<RoaSectorSurface.RailInfrastructure>())
            foreach(var span in route.spans??Array.Empty<RoaSectorSurface.RailSpan>())
            {
                if(span.kind!="tunnel")continue;
                if(span.portalStart)Add(span.fromIndex,1);
                if(span.portalEnd)Add(span.toIndex,-1);
                void Add(int index,int into)
                {
                    var mouth=route.points[index];string key=Mathf.RoundToInt(mouth.x*1000)+"/"+Mathf.RoundToInt(mouth.z*1000);if(!seen.Add(key))return;
                    if(Mathf.Abs(mouth.x)>profile.width*.5f+Length+6||Mathf.Abs(mouth.z)>profile.depth*.5f+Length+6)return;
                    var corridor=new Corridor();
                    for(int i=0;i<=12;i++)
                    {
                        float outside=Length-i,station=mouth.alongMetres-into*outside;Vector3 centre=At(route,station);
                        float lo=Mathf.Max(route.points[0].alongMetres,station-.25f),hi=Mathf.Min(route.points.Last().alongMetres,station+.25f);
                        Vector3 direction=i==12?(profile.legacyDam?(route.points[index+into].Vector-mouth.Vector)*into:route.points[Mathf.Min(route.points.Length-1,index+1)].Vector-route.points[Mathf.Max(0,index-1)].Vector):At(route,hi)-At(route,lo);direction.y=0;direction.Normalize();var side=new Vector3(-direction.z,0,direction.x);
                        float half=route.halfWidth+.85f+1.5f*(outside/Length);
                        corridor.sections.Add(new Section{centre=centre,left=centre-side*half,right=centre+side*half,station=station});
                    }
                    for(int i=1;i<corridor.sections.Count;i++)
                    {
                        var a=corridor.sections[i-1];var b=corridor.sections[i];Vector3[] points={a.left,a.right,b.right,b.left};Vector3 centre=(a.centre+b.centre)*.5f;
                        var planes=new Plane[4];for(int edge=0;edge<4;edge++)
                        {
                            Vector3 direction=points[(edge+1)%4]-points[edge];var normal=new Vector3(-direction.z,0,direction.x).normalized;
                            if(Vector3.Dot(centre-points[edge],normal)<0)normal=-normal;planes[edge]=new Plane{point=points[edge],normal=normal};
                        }
                        if(profile.legacyDam&&i==corridor.sections.Count-1)
                        {
                            // Share the exact existing Golden portal plane,
                            // including its one-sided into direction. Deriving
                            // this plane from rounded corners creates a wedge.
                            var neighbour=route.points[index+into];var intoDirection=new Vector3(neighbour.x-mouth.x,0,neighbour.z-mouth.z).normalized;
                            planes[2]=new Plane{point=mouth.Vector,normal=-intoDirection};
                        }
                        corridor.pieces.Add(new CutPiece{planes=planes,minX=points.Min(p=>p.x),maxX=points.Max(p=>p.x),minZ=points.Min(p=>p.z),maxZ=points.Max(p=>p.z)});
                    }
                    result.Add(corridor);
                }
            }
            return result;
        }
        static double Distance(Double3 p,Plane plane)=>(p.x-plane.point.x)*plane.normal.x+(p.z-plane.point.z)*plane.normal.z;
        static Vertex Intersect(Vertex a,Vertex b,Plane plane,Transform frame)
        {
            if(a.world.x>b.world.x||a.world.x==b.world.x&&(a.world.z>b.world.z||a.world.z==b.world.z&&a.world.y>b.world.y)){var t=a;a=b;b=t;}
            double da=Distance(a.world,plane),db=Distance(b.world,plane),t0=da/(da-db);
            var world=new Double3(a.world.x+(b.world.x-a.world.x)*t0,a.world.y+(b.world.y-a.world.y)*t0,a.world.z+(b.world.z-a.world.z)*t0);
            return new Vertex{world=world,uv=new Double2(a.uv.x+(b.uv.x-a.uv.x)*t0,a.uv.y+(b.uv.y-a.uv.y)*t0),original=-1};
        }
        static bool Equal(Double3 a,Double3 b)=>a.x==b.x&&a.y==b.y&&a.z==b.z;
        static Double3 Cross(Double3 a,Double3 b,Double3 c)
        {
            double ux=b.x-a.x,uy=b.y-a.y,uz=b.z-a.z,vx=c.x-a.x,vy=c.y-a.y,vz=c.z-a.z;return new Double3(uy*vz-uz*vy,uz*vx-ux*vz,ux*vy-uy*vx);
        }
        static bool HasArea(List<Vertex> polygon)
        {
            for(int i=1;i<polygon.Count-1;i++){var cross=Cross(polygon[0].world,polygon[i].world,polygon[i+1].world);if(cross.x!=0||cross.y!=0||cross.z!=0)return true;}return false;
        }
        static List<Vertex> Clean(List<Vertex> polygon)
        {
            var result=new List<Vertex>();foreach(var point in polygon)if(result.Count==0||!Equal(result[result.Count-1].world,point.world))result.Add(point);
            if(result.Count>1&&Equal(result[0].world,result[result.Count-1].world))result.RemoveAt(result.Count-1);
            bool changed=true;while(changed&&result.Count>=3)
            {
                changed=false;for(int i=0;i<result.Count;i++){var cross=Cross(result[(i+result.Count-1)%result.Count].world,result[i].world,result[(i+1)%result.Count].world);if(cross.x!=0||cross.y!=0||cross.z!=0)continue;result.RemoveAt(i);changed=true;break;}
            }
            return HasArea(result)?result:new List<Vertex>();
        }
        static List<Vertex> Clip(List<Vertex> polygon,Plane plane,bool inside,Transform frame)
        {
            var result=new List<Vertex>();for(int i=0;i<polygon.Count;i++)
            {
                var a=polygon[i];var b=polygon[(i+1)%polygon.Count];double da=Distance(a.world,plane),db=Distance(b.world,plane);bool ia=inside?da>=0:da<0,ib=inside?db>=0:db<0;
                if(ia)result.Add(a);if(ia!=ib)result.Add(Intersect(a,b,plane,frame));
            }
            return Clean(result);
        }
        static List<List<Vertex>> Subtract(List<Vertex> polygon,Plane[] planes,Transform frame)
        {
            var outside=new List<List<Vertex>>();var remaining=polygon;
            foreach(var plane in planes)
            {
                var part=Clip(remaining,plane,false,frame);if(part.Count>=3)outside.Add(part);remaining=Clip(remaining,plane,true,frame);if(remaining.Count<3)break;
            }
            return outside;
        }
        static bool Broad(Vector3 a,Vector3 b,Vector3 c,CutPiece piece)=>
            (a.x>=piece.minX||b.x>=piece.minX||c.x>=piece.minX)
            && (a.x<=piece.maxX||b.x<=piece.maxX||c.x<=piece.maxX)
            && (a.z>=piece.minZ||b.z>=piece.minZ||c.z>=piece.minZ)
            && (a.z<=piece.maxZ||b.z<=piece.maxZ||c.z<=piece.maxZ);
        static bool AnyBroad(Vector3 a,Vector3 b,Vector3 c,CutPiece[] pieces)
        {
            foreach(var piece in pieces)if(Broad(a,b,c,piece))return true;
            return false;
        }
        static bool Near(IEnumerable<Vertex> polygon,CutPiece piece)
        {
            // An AABB rejection avoids clipping unrelated native triangles.
            var points=polygon.Select(v=>v.world).ToArray();
            foreach(var plane in piece.planes)if(points.All(p=>Distance(p,plane)<0))return false;return true;
        }
        static bool SegmentTouches(Double3 a,Double3 b,CutPiece piece)
        {
            double from=0,to=1;foreach(var plane in piece.planes)
            {
                double da=Distance(a,plane),db=Distance(b,plane);if(da<0&&db<0)return false;if(da>=0&&db>=0)continue;double t=da/(da-db);if(da<0)from=Math.Max(from,t);else to=Math.Min(to,t);if(from>to)return false;
            }
            return true;
        }
        public static Func<Vector3,Vector3,Vector3,bool> TriangleTouchesApproach(RoaSectorSurface.Profile profile)
        {
            var pieces=Corridors(profile).SelectMany(c=>c.pieces).ToArray();
            return (a,b,c)=>
            {
                foreach(var piece in pieces)
                {
                    if(!Broad(a,b,c,piece))continue;
                    if(SegmentTouches(a,b,piece)||SegmentTouches(b,c,piece)||SegmentTouches(c,a,piece))return true;
                    var polygon=new List<Vertex>{new Vertex{world=a},new Vertex{world=b},new Vertex{world=c}};
                    if(!Near(polygon,piece))continue;foreach(var plane in piece.planes){polygon=Clip(polygon,plane,true,null);if(polygon.Count<3)break;}
                    if(HasArea(polygon))return true;
                }
                return false;
            };
        }
        static Vector3 Stored(Vertex point,Transform frame)
        {
            if(point.original>=0)return point.stored;if(frame==null)return point.world.Float32();var m=frame.worldToLocalMatrix;var p=point.world;
            return new Vector3((float)(m.m00*p.x+m.m01*p.y+m.m02*p.z+m.m03),(float)(m.m10*p.x+m.m11*p.y+m.m12*p.z+m.m13),(float)(m.m20*p.x+m.m21*p.y+m.m22*p.z+m.m23));
        }
        static double Ulp(float value)
        {
            value=Math.Abs(value);int bits=BitConverter.SingleToInt32Bits(value);return (double)BitConverter.Int32BitsToSingle(bits+1)-value;
        }
        static bool StableFloatTriangle(Vector3 a,Vector3 b,Vector3 c)
        {
            if(a.Equals(b)||a.Equals(c)||b.Equals(c))return false;var normal=Cross(a,b,c);
            double[] u={(double)b.x-a.x,(double)b.y-a.y,(double)b.z-a.z},v={(double)c.x-a.x,(double)c.y-a.y,(double)c.z-a.z};
            double[] eu={.5*(Ulp(a.x)+Ulp(b.x)),.5*(Ulp(a.y)+Ulp(b.y)),.5*(Ulp(a.z)+Ulp(b.z))},ev={.5*(Ulp(a.x)+Ulp(c.x)),.5*(Ulp(a.y)+Ulp(c.y)),.5*(Ulp(a.z)+Ulp(c.z))};
            double[] cross={normal.x,normal.y,normal.z};
            // A new collision triangle must have an orientation distinguishable
            // from zero within the rounding intervals of its Float32 vertices.
            // This removes quantization slivers, without a metre-based epsilon.
            for(int k=0;k<3;k++)
            {
                int i=(k+1)%3,j=(k+2)%3;double error=Math.Abs(u[i])*ev[j]+Math.Abs(v[j])*eu[i]+eu[i]*ev[j]+Math.Abs(u[j])*ev[i]+Math.Abs(v[i])*eu[j]+eu[j]*ev[i];
                if(Math.Abs(cross[k])>error)return true;
            }
            return false;
        }
        static bool EqualUv(Vector2 a,Vector2 b)=>a.x==b.x&&a.y==b.y;
        static bool DuplicateUv(Vector2 a,Vector2 b,Vector2 c)=>EqualUv(a,b)||EqualUv(a,c)||EqualUv(b,c);
        static bool HeightfieldQuantizationFace(Vector3 a,Vector3 b,Vector3 c,Vector2 u,Vector2 v,Vector2 w,CutPiece[] pieces)
        {
            // A ground/roof heightfield has one physical point for each UV.
            // Earlier Float32 portal clipping produced copies with identical UV
            // but micron-separated XYZ and an unnormalizable Unity face normal.
            // These are not retaining walls (which use a separate mesh path).
            return DuplicateUv(u,v,w)&&Vector3.Cross(b-a,c-a).normalized.sqrMagnitude==0&&pieces.Any(piece=>Broad(a,b,c,piece));
        }
        public static Func<Vector3,Vector3,Vector3,Vector2,Vector2,Vector2,bool> QuantizationHeightfieldFaces(RoaSectorSurface.Profile profile)
        {
            var pieces=Corridors(profile).SelectMany(c=>c.pieces).ToArray();return (a,b,c,u,v,w)=>HeightfieldQuantizationFace(a,b,c,u,v,w,pieces);
        }
        public static Mesh ClipVisible(Mesh source,RoaSectorSurface.Profile profile,Transform frame)
        {
            var pieces=Corridors(profile).SelectMany(c=>c.pieces).ToArray();if(pieces.Length==0)return source;
            return ClipVisible(source,frame,pieces);
        }

        internal static Mesh ClipRectangularOpening(Mesh source,Transform ground,Transform opening,Rect area)
        {
            var left=opening.TransformPoint(new Vector3(area.xMin,0,area.yMin));
            var right=opening.TransformPoint(new Vector3(area.xMax,0,area.yMax));
            var corners=new[]{left,opening.TransformPoint(new Vector3(area.xMin,0,area.yMax)),right,
                opening.TransformPoint(new Vector3(area.xMax,0,area.yMin))};
            var planes=new[]{new Plane{point=left,normal=opening.right},new Plane{point=right,normal=-opening.right},
                new Plane{point=left,normal=opening.forward},new Plane{point=right,normal=-opening.forward}};
            var cut=new CutPiece{planes=planes,minX=corners.Min(p=>p.x),maxX=corners.Max(p=>p.x),
                minZ=corners.Min(p=>p.z),maxZ=corners.Max(p=>p.z)};
            return ClipVisible(source,ground,new[]{cut});
        }

        static Mesh ClipVisible(Mesh source,Transform frame,CutPiece[] pieces)
        {
            var vertices=source.vertices;var sourceUv=source.uv;if(sourceUv.Length!=vertices.Length)throw new InvalidOperationException("Portal source UV inventory differs");var world=frame==null?vertices:vertices.Select(frame.TransformPoint).ToArray();
            var output=new List<Vector3>(vertices);var uv=new List<Vector2>(sourceUv);var indices=new List<int>();bool changed=false;
            var triangles=source.triangles;
            for(int i=0;i<triangles.Length;i+=3)
            {
                Vector3 a=world[triangles[i]],b=world[triangles[i+1]],c=world[triangles[i+2]];
                if(!AnyBroad(a,b,c,pieces)){indices.Add(triangles[i]);indices.Add(triangles[i+1]);indices.Add(triangles[i+2]);continue;}
                if(HeightfieldQuantizationFace(a,b,c,sourceUv[triangles[i]],sourceUv[triangles[i+1]],sourceUv[triangles[i+2]],pieces)){changed=true;continue;}
                var triangle=new List<Vertex>();for(int j=0;j<3;j++){int index=triangles[i+j];triangle.Add(new Vertex{stored=vertices[index],world=world[index],uv=sourceUv[index],original=index});}
                var fragments=new List<List<Vertex>>{triangle};bool touched=false;
                foreach(var piece in pieces)
                {
                    var next=new List<List<Vertex>>();foreach(var fragment in fragments)
                    {
                        if(!Near(fragment,piece)){next.Add(fragment);continue;}
                        var intersection=fragment;foreach(var plane in piece.planes){intersection=Clip(intersection,plane,true,frame);if(intersection.Count<3)break;}
                        if(!HasArea(intersection))
                        {
                            if(!HasArea(fragment)&&Enumerable.Range(0,fragment.Count).Any(j=>SegmentTouches(fragment[j].world,fragment[(j+1)%fragment.Count].world,piece))){touched=true;continue;}
                            next.Add(fragment);continue;
                        }
                        touched=true;next.AddRange(Subtract(fragment,piece.planes,frame));
                    }
                    fragments=next;if(fragments.Count==0)break;
                }
                if(!touched){indices.Add(triangles[i]);indices.Add(triangles[i+1]);indices.Add(triangles[i+2]);continue;}
                changed=true;foreach(var polygon in fragments)for(int j=1;j<polygon.Count-1;j++)
                {
                    var points=new[]{polygon[0],polygon[j],polygon[j+1]};var storedPoints=points.Select(point=>Stored(point,frame)).ToArray();var physical=frame==null?storedPoints:storedPoints.Select(frame.TransformPoint).ToArray();if(!StableFloatTriangle(physical[0],physical[1],physical[2])||DuplicateUv(points[0].uv.Float32(),points[1].uv.Float32(),points[2].uv.Float32()))continue;
                    for(int k=0;k<3;k++){var point=points[k];if(point.original>=0)indices.Add(point.original);else{indices.Add(output.Count);output.Add(storedPoints[k]);uv.Add(point.uv.Float32());}}
                }
            }
            if(!changed)return source;
            var mesh=UnityEngine.Object.Instantiate(source);mesh.name=source.name+"_PortalApproach";mesh.indexFormat=IndexFormat.UInt32;mesh.SetVertices(output);mesh.SetUVs(0,uv);mesh.SetTriangles(indices,0);mesh.RecalculateNormals();mesh.RecalculateBounds();return mesh;
        }
        public static Mesh BuildRetaining(RoaSectorSurface.Profile profile,Mesh source,Transform frame)
        {
            var corridors=Corridors(profile);if(corridors.Count==0)return null;
            if(source==null||frame==null)throw new InvalidOperationException("Portal retaining requires its actual full native terrain source/frame");
            var stored=source.vertices;var triangles=source.triangles;var world=stored.Select(frame.TransformPoint).ToArray();var sampler=new RoaMeshSurfaceHeight(world,triangles);
            var vertices=new List<Vector3>();var uv=new List<Vector2>();var indices=new List<int>();
            void Triangle(Vector3 a,Vector3 b,Vector3 c)
            {
                var polygon=new List<Vertex>{new Vertex{world=a},new Vertex{world=b},new Vertex{world=c}};
                foreach(var plane in new[]{new Plane{point=new Vector3(-profile.width*.5f,0,0),normal=Vector3.right},new Plane{point=new Vector3(profile.width*.5f,0,0),normal=Vector3.left},new Plane{point=new Vector3(0,0,-profile.depth*.5f),normal=Vector3.forward},new Plane{point=new Vector3(0,0,profile.depth*.5f),normal=Vector3.back}})polygon=Clip(polygon,plane,true,null);
                for(int i=1;i<polygon.Count-1;i++)
                {
                    var points=new[]{polygon[0].world.Float32(),polygon[i].world.Float32(),polygon[i+1].world.Float32()};if(!StableFloatTriangle(points[0],points[1],points[2]))continue;
                    foreach(var p in points){indices.Add(vertices.Count);vertices.Add(p);uv.Add(new Vector2(p.x/profile.width+.5f,p.z/profile.depth+.5f));}
                }
            }
            void Quad(Vector3 a,Vector3 b,Vector3 c,Vector3 d){Triangle(a,b,c);Triangle(a,c,d);}
            void Wall(Vector3 a,Vector3 b,float floorA,float floorB)
            {
                var direction=b-a;direction.y=0;float squared=direction.sqrMagnitude;var plane=new Plane{point=a,normal=new Vector3(-direction.z,0,direction.x).normalized};var cuts=new SortedDictionary<double,Vector3>();
                void Add(Vector3 p){double t=((double)(p.x-a.x)*direction.x+(double)(p.z-a.z)*direction.z)/squared;if(t>=-1e-6&&t<=1+1e-6)cuts[Math.Max(0,Math.Min(1,t))]=p;}
                if(sampler.TryHeight(a.x,a.z,out float ah))Add(new Vector3(a.x,ah,a.z));if(sampler.TryHeight(b.x,b.z,out float bh))Add(new Vector3(b.x,bh,b.z));
                for(int i=0;i<triangles.Length;i+=3)for(int j=0;j<3;j++)
                {
                    var x=world[triangles[i+j]];var y=world[triangles[i+(j+1)%3]];double da=Distance(x,plane),db=Distance(y,plane);if(da==0)Add(x);if((da>0&&db<0)||(da<0&&db>0))Add(Intersect(new Vertex{world=x},new Vertex{world=y},plane,null).world.Float32());
                }
                var points=cuts.ToArray();for(int i=1;i<points.Length;i++)
                {
                    var x=points[i-1];var y=points[i];Vector3 bottomA=x.Value,bottomB=y.Value;bottomA.y=Mathf.Lerp(floorA,floorB,(float)x.Key)-.35f;bottomB.y=Mathf.Lerp(floorA,floorB,(float)y.Key)-.35f;
                    Vector3 topA=x.Value,topB=y.Value;topA.y=Mathf.Max(topA.y+.035f,bottomA.y+.4f);topB.y=Mathf.Max(topB.y+.035f,bottomB.y+.4f);
                    Quad(bottomA,bottomB,topB,topA);Quad(bottomB,bottomA,topA,topB);
                }
            }
            foreach(var corridor in corridors)for(int i=1;i<corridor.sections.Count;i++)
            {
                var a=corridor.sections[i-1];var b=corridor.sections[i];
                foreach(bool left in new[]{true,false})
                {
                    Vector3 edgeA=left?a.left:a.right,edgeB=left?b.left:b.right;Vector3 towardA=(edgeA-a.centre).normalized,towardB=(edgeB-b.centre).normalized;
                    Vector3 innerA=a.centre+towardA*2.4f,innerB=b.centre+towardB*2.4f;
                    Wall(edgeA,edgeB,a.centre.y,b.centre.y);
                    // Ballast/formation remains above the overlapping ledge.
                    innerA.y-=.03f;innerB.y-=.03f;edgeA.y-=.03f;edgeB.y-=.03f;Quad(innerA,innerB,edgeB,edgeA);Quad(edgeA,edgeB,innerB,innerA);
                }
            }
            var mesh=new Mesh{name=MeshName,indexFormat=IndexFormat.UInt32};mesh.SetVertices(vertices);mesh.SetUVs(0,uv);mesh.SetTriangles(indices,0);mesh.RecalculateNormals();mesh.RecalculateBounds();return mesh;
        }
    }
}
