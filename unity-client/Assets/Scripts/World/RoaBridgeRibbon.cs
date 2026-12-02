using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using UnityEngine;

namespace RealmOfAshes.World
{
    // One top geometry for rendered Ribbon and runtime coverage/height. The
    // closed dry pavement keeps its existing explicit Float32 construction.
    public static class RoaBridgeRibbon
    {
        public sealed class Geometry
        {
            public Vector3[] vertices;
            public Vector2[] uv;
            public int[] indices;
            internal RoaSectorSurface.Point[] source;
            internal float[] values;
            internal float width;
            internal bool stored;
            internal bool radiusSafe=true;
            internal readonly Dictionary<long,List<int>> cells=new Dictionary<long,List<int>>();
        }
        private static readonly ConditionalWeakTable<RoaSectorSurface.Route,Geometry> Cache=new ConditionalWeakTable<RoaSectorSurface.Route,Geometry>();
        private static bool Finite(float v)=>!float.IsNaN(v)&&!float.IsInfinity(v);
        [MethodImpl(MethodImplOptions.NoInlining)] private static float F(float v)=>BitConverter.ToSingle(BitConverter.GetBytes(v),0);
        private static float Add(float a,float b)=>F(F(a)+F(b));
        private static float Sub(float a,float b)=>F(F(a)-F(b));
        private static float Mul(float a,float b)=>F(F(a)*F(b));
        private static float Div(float a,float b)=>F(F(a)/F(b));
        private static float StoredLength(float x,float z)=>F((float)Math.Sqrt(Add(Mul(x,x),Mul(z,z))));
        private static Vector3 StoredLerp(Vector3 a,Vector3 b,float t)=>new Vector3(Add(a.x,Mul(Sub(b.x,a.x),t)),Add(a.y,Mul(Sub(b.y,a.y),t)),Add(a.z,Mul(Sub(b.z,a.z),t)));
        private static long Key(int x,int z)=>((long)x<<32)|(uint)z;
        private static bool Same(Geometry g,RoaSectorSurface.Route route)
        {
            if(g.source!=route.points||g.width!=route.halfWidth||!g.stored||g.values.Length!=route.points.Length*3)return false;
            for(int i=0;i<route.points.Length;i++)
            {
                var p=route.points[i];if(p==null||g.values[i*3]!=p.x||g.values[i*3+1]!=p.z||g.values[i*3+2]!=p.h)return false;
            }
            return true;
        }
        public static Geometry For(RoaSectorSurface.Route route)
        {
            if(route==null||route.points==null||route.points.Length<2||route.points.Length>250000||!Finite(route.halfWidth)||route.halfWidth<=0)return null;
            if(Cache.TryGetValue(route,out Geometry ready)&&Same(ready,route))return ready;
            Cache.Remove(route);
            var centers=new List<Vector3>();const bool stored=true;
            for(int j=1;j<route.points.Length;j++)
            {
                var pa=route.points[j-1];var pb=route.points[j];
                if(pa==null||pb==null||!Finite(pa.x)||!Finite(pa.z)||!Finite(pa.h)||!Finite(pb.x)||!Finite(pb.z)||!Finite(pb.h))return null;
                Vector3 a=pa.Vector,b=pb.Vector;
                float run=StoredLength(Sub(b.x,a.x),Sub(b.z,a.z));
                if(!Finite(run)||run>2000000)return null;
                int steps=Mathf.Max(1,Mathf.CeilToInt(Div(run,2)));
                if(centers.Count+steps>1000000)return null;
                for(int k=j==1?0:1;k<=steps;k++)centers.Add(StoredLerp(a,b,Div(k,steps)));
            }
            var g=new Geometry{source=route.points,width=route.halfWidth,stored=stored,values=new float[route.points.Length*3],vertices=new Vector3[centers.Count*2],uv=new Vector2[centers.Count*2]};
            var ids=new List<int>();float along=0;
            for(int i=0;i<centers.Count;i++)
            {
                Vector3 center=centers[i],direction=centers[Mathf.Min(i+1,centers.Count-1)]-centers[Mathf.Max(0,i-1)];direction.y=0;
                float dx=direction.x,dz=direction.z,length=StoredLength(dx,dz);if(length<=1e-5f)return null;
                Vector3 normal=new Vector3(Mul(-Div(dz,length),route.halfWidth),0,Mul(Div(dx,length),route.halfWidth));
                if(i>0)along+=new Vector2(center.x-centers[i-1].x,center.z-centers[i-1].z).magnitude;
                for(int side=0;side<2;side++)
                {
                    float sign=side==0?-1:1;
                    g.vertices[i*2+side]=new Vector3(Add(center.x,Mul(normal.x,sign)),center.y,Add(center.z,Mul(normal.z,sign)));
                    g.uv[i*2+side]=new Vector2(side,along*.5f);
                }
                if(i<centers.Count-1)ids.AddRange(new[]{i*2,i*2+1,i*2+2,i*2+1,i*2+3,i*2+2});
            }
            g.indices=ids.ToArray();
            for(int i=0;i<route.points.Length;i++){g.values[i*3]=route.points[i].x;g.values[i*3+1]=route.points[i].z;g.values[i*3+2]=route.points[i].h;}
            for(int i=0;i<g.indices.Length;i+=3)
            {
                Vector3 a=g.vertices[g.indices[i]],b=g.vertices[g.indices[i+1]],c=g.vertices[g.indices[i+2]];
                double winding=((double)b.z-c.z)*((double)a.x-c.x)+((double)c.x-b.x)*((double)a.z-c.z);
                if(winding>=-1e-14)g.radiusSafe=false;
                int x0=Mathf.FloorToInt(Mathf.Min(a.x,b.x,c.x)/16),x1=Mathf.FloorToInt(Mathf.Max(a.x,b.x,c.x)/16),z0=Mathf.FloorToInt(Mathf.Min(a.z,b.z,c.z)/16),z1=Mathf.FloorToInt(Mathf.Max(a.z,b.z,c.z)/16);
                if((long)(x1-x0+1)*(z1-z0+1)>1000000)return null;
                for(int x=x0;x<=x1;x++)for(int z=z0;z<=z1;z++)
                {long key=Key(x,z);if(!g.cells.TryGetValue(key,out List<int> rows))g.cells.Add(key,rows=new List<int>());rows.Add(i);}
            }
            Cache.Add(route,g);return g;
        }
        private static double DistanceSquared(double x,double z,Vector3 a,Vector3 b)
        {
            double dx=(double)b.x-a.x,dz=(double)b.z-a.z,den=dx*dx+dz*dz,t=den==0?0:Math.Max(0,Math.Min(1,((x-a.x)*dx+(z-a.z)*dz)/den));
            double ex=x-a.x-dx*t,ez=z-a.z-dz*t;return ex*ex+ez*ez;
        }
        public static bool TrySample(RoaSectorSurface.Route route,float x,float z,float radius,out float height)
        {
            height=0;if(!Finite(x)||!Finite(z)||!Finite(radius)||radius<0)return false;
            Geometry g=For(route);if(g==null||radius>0&&!g.radiusSafe||!g.cells.TryGetValue(Key(Mathf.FloorToInt(x/16),Mathf.FloorToInt(z/16)),out List<int> rows))return false;
            foreach(int i in rows)
            {
                Vector3 a=g.vertices[g.indices[i]],b=g.vertices[g.indices[i+1]],c=g.vertices[g.indices[i+2]];
                if(x<Math.Min(a.x,Math.Min(b.x,c.x))||x>Math.Max(a.x,Math.Max(b.x,c.x))||z<Math.Min(a.z,Math.Min(b.z,c.z))||z>Math.Max(a.z,Math.Max(b.z,c.z)))continue;
                double den=((double)b.z-c.z)*((double)a.x-c.x)+((double)c.x-b.x)*((double)a.z-c.z);if(Math.Abs(den)<=1e-14)continue;
                double u=(((double)b.z-c.z)*(x-(double)c.x)+((double)c.x-b.x)*(z-(double)c.z))/den;
                double v=(((double)c.z-a.z)*(x-(double)c.x)+((double)a.x-c.x)*(z-(double)c.z))/den,w=1-u-v;
                double eps=32*2.2204460492503131e-16*(1+Math.Abs(u)+Math.Abs(v));if(u < -eps||v < -eps||w < -eps)continue;
                if(radius>0)
                {
                    double rr=(double)radius*radius;int n=g.vertices.Length;
                    if(DistanceSquared(x,z,g.vertices[0],g.vertices[1])<rr||DistanceSquared(x,z,g.vertices[n-2],g.vertices[n-1])<rr)return false;
                    for(int j=0;j<n-2;j+=2)if(DistanceSquared(x,z,g.vertices[j],g.vertices[j+2])<rr||DistanceSquared(x,z,g.vertices[j+1],g.vertices[j+3])<rr)return false;
                }
                height=(float)(u*a.y+v*b.y+w*c.y);return true;
            }
            return false;
        }
    }
}
