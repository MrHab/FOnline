#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using UnityEngine;
namespace RealmOfAshes.EditorTools
{
    /// <summary>Clips pavement to the exact saved terrain triangles, never a sampled chord.</summary>
    public sealed class RoaStvorConformingPavement
    {
        const int Side=64;
        readonly Vector3[] vertices;readonly int[] triangles;
        readonly Dictionary<int,List<int>> buckets=new Dictionary<int,List<int>>();
        readonly double minX,minZ,spanX,spanZ;
        readonly struct Point
        {
            public readonly double x,y,z;
            public Point(double x,double y,double z){this.x=x;this.y=y;this.z=z;}
            public Point(Vector3 v):this(v.x,v.y,v.z){}
        }
        public RoaStvorConformingPavement(Mesh mesh,Transform frame)
        {
            var source=mesh.vertices;vertices=new Vector3[source.Length];
            double lx=double.PositiveInfinity,lz=double.PositiveInfinity,hx=double.NegativeInfinity,hz=double.NegativeInfinity;
            for(int i=0;i<source.Length;i++){var p=frame.TransformPoint(source[i]);vertices[i]=p;lx=Math.Min(lx,p.x);lz=Math.Min(lz,p.z);hx=Math.Max(hx,p.x);hz=Math.Max(hz,p.z);}
            minX=lx;minZ=lz;spanX=hx-lx;spanZ=hz-lz;triangles=mesh.triangles;
            for(int i=0;i<triangles.Length;i+=3)
            {
                var a=vertices[triangles[i]];var b=vertices[triangles[i+1]];var c=vertices[triangles[i+2]];
                if(Math.Abs(Cross(a.x,a.z,b.x,b.z,c.x,c.z))<1e-10)continue;
                for(int z=Z(Math.Min(a.z,Math.Min(b.z,c.z)));z<=Z(Math.Max(a.z,Math.Max(b.z,c.z)));z++)
                    for(int x=X(Math.Min(a.x,Math.Min(b.x,c.x)));x<=X(Math.Max(a.x,Math.Max(b.x,c.x)));x++)
                    {int key=z*Side+x;if(!buckets.TryGetValue(key,out var list))buckets[key]=list=new List<int>();list.Add(i);}
            }
        }
        int X(double x)=>Mathf.Clamp((int)Math.Floor((x-minX)/spanX*Side),0,Side-1);
        int Z(double z)=>Mathf.Clamp((int)Math.Floor((z-minZ)/spanZ*Side),0,Side-1);
        static double Cross(double ax,double az,double bx,double bz,double cx,double cz)=>(bx-ax)*(cz-az)-(bz-az)*(cx-ax);
        public void Clip(IReadOnlyList<Vector2> boundary,float lift,Action<Vector3,Vector3,Vector3> emit)
        {
            if(boundary.Count<3)return;double area=0,lx=double.PositiveInfinity,lz=double.PositiveInfinity,hx=double.NegativeInfinity,hz=double.NegativeInfinity;
            for(int i=0;i<boundary.Count;i++){var a=boundary[i];var b=boundary[(i+1)%boundary.Count];area+=(double)a.x*b.y-(double)b.x*a.y;lx=Math.Min(lx,a.x);lz=Math.Min(lz,a.y);hx=Math.Max(hx,a.x);hz=Math.Max(hz,a.y);}
            if(Math.Abs(area)<1e-10)return;double sign=Math.Sign(area);var seen=new HashSet<int>();
            for(int bz=Z(lz);bz<=Z(hz);bz++)for(int bx=X(lx);bx<=X(hx);bx++)
            {
                if(!buckets.TryGetValue(bz*Side+bx,out var candidates))continue;
                foreach(int index in candidates)
                {
                    if(!seen.Add(index))continue;var a=vertices[triangles[index]];var b=vertices[triangles[index+1]];var c=vertices[triangles[index+2]];
                    if(Math.Max(a.x,Math.Max(b.x,c.x))<lx||Math.Min(a.x,Math.Min(b.x,c.x))>hx||Math.Max(a.z,Math.Max(b.z,c.z))<lz||Math.Min(a.z,Math.Min(b.z,c.z))>hz)continue;
                    var polygon=new List<Point>(8){new Point(a),new Point(b),new Point(c)};
                    for(int edge=0;edge<boundary.Count&&polygon.Count>0;edge++)
                    {
                        Vector2 u=boundary[edge],v=boundary[(edge+1)%boundary.Count];
                        polygon=Cut(polygon,p=>sign*Cross(u.x,u.y,v.x,v.y,p.x,p.z));
                    }
                    // City portals are in the inner wall plane. Keep the actual
                    // paving as well as its route centres inside that plane.
                    for(int edge=0;edge<4&&polygon.Count>0;edge++)
                    {int current=edge;polygon=Cut(polygon,p=>current==0?p.x+76:current==1?76-p.x:current==2?p.z+76:76-p.z);}
                    if(polygon.Count<3)continue;
                    Vector3 first=Lift(polygon[0],lift);
                    for(int i=1;i<polygon.Count-1;i++)
                    {var q=polygon[i];var r=polygon[i+1];if(Math.Abs(Cross(polygon[0].x,polygon[0].z,q.x,q.z,r.x,r.z))>1e-10)emit(first,Lift(q,lift),Lift(r,lift));}
                }
            }
        }
        static Vector3 Lift(Point p,float lift)=>new Vector3((float)p.x,(float)p.y+lift,(float)p.z);
        static List<Point> Cut(List<Point> input,Func<Point,double> distance)
        {
            var output=new List<Point>(input.Count+2);if(input.Count==0)return output;
            Point previous=input[input.Count-1];double pd=distance(previous);
            foreach(Point current in input)
            {
                double cd=distance(current);if((pd>=0)!=(cd>=0)){double t=pd/(pd-cd);output.Add(new Point(previous.x+(current.x-previous.x)*t,previous.y+(current.y-previous.y)*t,previous.z+(current.z-previous.z)*t));}
                if(cd>=0)output.Add(current);previous=current;pd=cd;
            }
            return output;
        }
        public static List<Vector2> Clean(IReadOnlyList<Vector3> points)
        {
            var result=new List<Vector2>();foreach(var p in points){var q=new Vector2(p.x,p.z);if(result.Count==0||(q-result[result.Count-1]).sqrMagnitude>1e-10f)result.Add(q);}return result;
        }
        public static Vector2[] Offset(IReadOnlyList<Vector2> points,float distance)
        {
            int n=points.Count;var result=new Vector2[n];bool closed=n>2&&(points[0]-points[n-1]).sqrMagnitude<1e-10f;int unique=closed?n-1:n;
            for(int i=0;i<unique;i++)
            {
                Vector2 incoming=i>0?(points[i]-points[i-1]).normalized:closed?(points[0]-points[unique-1]).normalized:(points[1]-points[0]).normalized;
                Vector2 outgoing=i<unique-1?(points[i+1]-points[i]).normalized:closed?(points[0]-points[i]).normalized:incoming;
                var a=new Vector2(-incoming.y,incoming.x);var b=new Vector2(-outgoing.y,outgoing.x);Vector2 miter=(a+b).normalized;float denominator=Vector2.Dot(miter,b);
                if(denominator<.5f){miter=b;denominator=1;}result[i]=points[i]+miter*(distance/denominator);
            }
            if(closed)result[n-1]=result[0];return result;
        }
    }
}
#endif
