using System;
using System.Collections.Generic;
using UnityEngine;

namespace RealmOfAshes.World
{
    // Canonical shoreline coordinates are map XY/common world H. Local sector
    // copies convert lengths and offsets once when the catalogue is generated.
    public static class RoaNaturalBanks
    {
        public const string ResourceKey="RealmOfAshes/WorldNaturalBanks";
        [Serializable] public sealed class BankProfile
        {
            public string schema,mode,reason;
            public float blendReach,runA,runB,joinStartA,joinStartB,dryStartA,dryStartB,toeOffset,dryOffset,smoothMaximum;
        }
        [Serializable] public sealed class Point { public float x,y,h; }
        [Serializable] public sealed class Edge { public Point a,b; public BankProfile bankProfile; }
        [Serializable] public sealed class Triangle { public Point a,b,c; }
        [Serializable] public sealed class Diagnostics { public bool complete; }
        [Serializable] public sealed class Catalog
        {
            public string schema,coordinateSpace,sourceFieldSHA256,sourceWaterSHA256,canonicalWaterSHA256,contentSHA256;
            public Edge[] edges;
            public Triangle[] waterTriangles;
            public Diagnostics diagnostics;
            [NonSerialized] internal Dictionary<Vector2Int,List<Edge>> edgeCells;
            [NonSerialized] internal Dictionary<Vector2Int,List<Triangle>> waterCells;
        }
        public static Catalog LoadRequired()
        {
            string json;
#if UNITY_EDITOR
            string input=Environment.GetEnvironmentVariable("ROA_NATURAL_BANKS_INPUT");
            if(!string.IsNullOrWhiteSpace(input))json=System.IO.File.ReadAllText(input);
            else
#endif
            {
                TextAsset asset=Resources.Load<TextAsset>(ResourceKey);
                if(asset==null)throw new InvalidOperationException("Missing canonical natural-bank resource");
                json=asset.text;
            }
            Catalog catalog=JsonUtility.FromJson<Catalog>(json);
            Prepare(catalog);return catalog;
        }
        private static float Smooth(float a,float b,float value)
        {
            float t=Mathf.Clamp01((value-a)/(b-a));return t*t*(3-2*t);
        }
        public static float Evaluate(BankProfile profile,float t,float distance,float waterHeight,float rawHeight,bool inside=false)
        {
            if(inside||profile==null||profile.mode!="natural")return rawHeight;
            float run=Mathf.Lerp(profile.runA,profile.runB,t);
            if(distance>=run)return rawHeight;
            float join=Mathf.Lerp(profile.joinStartA,profile.joinStartB,t),dry=Mathf.Lerp(profile.dryStartA,profile.dryStartB,t);
            float toe=waterHeight+profile.toeOffset;
            if(distance<=0)return toe;
            float delta=waterHeight+profile.dryOffset-rawHeight,epsilon=profile.smoothMaximum;
            float raised=delta<=-epsilon?rawHeight:delta>=epsilon?waterHeight+profile.dryOffset:rawHeight+(delta+epsilon)*(delta+epsilon)/(4*epsilon);
            float bank=toe+(raised-toe)*Smooth(0,dry,distance);
            return rawHeight+(bank-rawHeight)*(1-Smooth(join,run,distance));
        }
        private struct Blend
        {
            private float minimum,weight,correction,exactHeight;
            private bool started,exact;
            public bool Add(BankProfile p,float t,float distance,float waterHeight,float raw)
            {
                if(p==null||p.blendReach<=0||distance>=p.blendReach)return false;
                float h=Evaluate(p,t,distance,waterHeight,raw);
                if(distance==0){exact=true;exactHeight=h;return true;}
                if(!started){minimum=distance;started=true;}
                if(distance<minimum){float ratio=distance/minimum,scale=ratio*ratio*ratio*ratio;weight*=scale;correction*=scale;minimum=distance;}
                float d=minimum/distance,fade=1-Smooth(0,p.blendReach,distance),w=fade*fade*d*d*d*d;
                weight+=w;correction+=w*(h-raw);return false;
            }
            public float? Result(float raw)=>exact?exactHeight:weight>0?raw+correction/weight:(float?)null;
            public float Minimum=>minimum;
            public bool Exact=>exact;
        }
        private static float FloorLift(BankProfile p,float t,float d,float water,float minimum,float mean)
        {
            if(p==null||p.mode!="natural"||p.blendReach<=0)return 0;
            float run=Mathf.Lerp(p.runA,p.runB,t);if(d>=run)return 0;
            float join=Mathf.Lerp(p.joinStartA,p.joinStartB,t),dry=Mathf.Lerp(p.dryStartA,p.dryStartB,t);
            float level=water+p.toeOffset+(p.dryOffset-p.toeOffset)*Smooth(0,dry,d),ratio=minimum/d;
            return (1-Smooth(join,run,d))*ratio*ratio*ratio*ratio*Mathf.Max(0,level-mean);
        }
        public static float? EvaluateLocal(List<RoaSectorSurface.Edge> edges,float x,float z,float raw)
        {
            if(edges==null)return null;var blend=new Blend();
            foreach(var e in edges)
            {
                float dx=e.b.x-e.a.x,dz=e.b.z-e.a.z;
                float t=Mathf.Clamp01(((x-e.a.x)*dx+(z-e.a.z)*dz)/Mathf.Max(1e-20f,dx*dx+dz*dz));
                float d=new Vector2(x-e.a.x-dx*t,z-e.a.z-dz*t).magnitude;
                if(blend.Add(e.bankProfile,t,d,Mathf.Lerp(e.a.h,e.b.h,t),raw))break;
            }
            float? result=blend.Result(raw);if(!result.HasValue||blend.Exact)return result;
            float lift=0;
            foreach(var e in edges)
            {
                float dx=e.b.x-e.a.x,dz=e.b.z-e.a.z;
                float t=Mathf.Clamp01(((x-e.a.x)*dx+(z-e.a.z)*dz)/Mathf.Max(1e-20f,dx*dx+dz*dz));
                float d=new Vector2(x-e.a.x-dx*t,z-e.a.z-dz*t).magnitude;
                lift=Mathf.Max(lift,FloorLift(e.bankProfile,t,d,Mathf.Lerp(e.a.h,e.b.h,t),blend.Minimum,result.Value));
            }
            return result.Value+lift;
        }
        public static void Prepare(Catalog catalog)
        {
            if(catalog==null||catalog.schema!="roa.naturalBanks.v1"||catalog.coordinateSpace!="canonical-map-XY-common-world-H"
                ||catalog.diagnostics==null||!catalog.diagnostics.complete||catalog.edges==null||catalog.waterTriangles==null
                ||catalog.sourceFieldSHA256==null||catalog.sourceFieldSHA256.Length!=64||catalog.contentSHA256==null||catalog.contentSHA256.Length!=64)
                throw new InvalidOperationException("Incomplete canonical natural-bank catalogue");
            if(catalog.edgeCells!=null)return;
            var edgeCells=new Dictionary<Vector2Int,List<Edge>>();var waterCells=new Dictionary<Vector2Int,List<Triangle>>();
            float maximumReach=0;
            foreach(Edge e in catalog.edges)if(e?.bankProfile!=null)maximumReach=Mathf.Max(maximumReach,e.bankProfile.blendReach,e.bankProfile.runA,e.bankProfile.runB);
            foreach(Edge e in catalog.edges)
            {
                Validate(e.a);Validate(e.b);
                BankProfile p=e.bankProfile;
                if(p==null||p.schema!="roa.naturalBankProfile.v1"||(p.mode!="natural"&&p.mode!="structural"&&p.mode!="retained"))
                    throw new InvalidOperationException("Invalid canonical bank profile");
                if(!Finite(p.blendReach)||p.blendReach<=0)throw new InvalidOperationException("Missing shared natural bank blend reach");
                if(p.mode=="natural"&&(!Finite(p.runA)||!Finite(p.runB)||!Finite(p.joinStartA)||!Finite(p.joinStartB)||!Finite(p.dryStartA)||!Finite(p.dryStartB)||p.runA<=p.joinStartA||p.runB<=p.joinStartB
                    ||p.joinStartA<p.dryStartA||p.joinStartB<p.dryStartB||p.dryStartA<=0||p.dryStartB<=0
                    ||!Finite(p.toeOffset)||!Finite(p.dryOffset)||!Finite(p.smoothMaximum)||p.smoothMaximum<=0))
                    throw new InvalidOperationException("Invalid natural bank dry join");
                // All nearby edges must participate in the nearest-edge query,
                // including a short or structural edge beside a longer bank.
                float reach=maximumReach;
                Add(edgeCells,e,Mathf.Min(e.a.x,e.b.x)-reach,Mathf.Max(e.a.x,e.b.x)+reach,Mathf.Min(e.a.y,e.b.y)-reach,Mathf.Max(e.a.y,e.b.y)+reach);
            }
            foreach(Triangle triangle in catalog.waterTriangles)
            {
                Validate(triangle.a);Validate(triangle.b);Validate(triangle.c);
                Add(waterCells,triangle,Mathf.Min(triangle.a.x,triangle.b.x,triangle.c.x),Mathf.Max(triangle.a.x,triangle.b.x,triangle.c.x),Mathf.Min(triangle.a.y,triangle.b.y,triangle.c.y),Mathf.Max(triangle.a.y,triangle.b.y,triangle.c.y));
            }
            catalog.edgeCells=edgeCells;catalog.waterCells=waterCells;
        }
        static bool Finite(float value)=>!float.IsNaN(value)&&!float.IsInfinity(value);
        static void Validate(Point p)
        {
            if(p==null||!Finite(p.x)||!Finite(p.y)||!Finite(p.h))throw new InvalidOperationException("Nonfinite canonical bank coordinate");
        }
        static void Add<T>(Dictionary<Vector2Int,List<T>> cells,T item,float minX,float maxX,float minY,float maxY)
        {
            for(int y=Mathf.FloorToInt(minY/4);y<=Mathf.FloorToInt(maxY/4);y++)
                for(int x=Mathf.FloorToInt(minX/4);x<=Mathf.FloorToInt(maxX/4);x++)
                {
                    var key=new Vector2Int(x,y);if(!cells.TryGetValue(key,out List<T> rows))cells.Add(key,rows=new List<T>());rows.Add(item);
                }
        }
        public static float HeightAt(Catalog catalog,Vector2 mapPoint,float rawHeight)
        {
            Prepare(catalog);var key=new Vector2Int(Mathf.FloorToInt(mapPoint.x/4),Mathf.FloorToInt(mapPoint.y/4));
            if(catalog.waterCells.TryGetValue(key,out List<Triangle> triangles))foreach(Triangle triangle in triangles)
            {
                Point a=triangle.a,b=triangle.b,c=triangle.c;
                double den=((double)b.x-a.x)*((double)c.y-a.y)-((double)b.y-a.y)*((double)c.x-a.x);
                if(Math.Abs(den)<1e-15)continue;
                double u=(((double)b.x-mapPoint.x)*((double)c.y-mapPoint.y)-((double)b.y-mapPoint.y)*((double)c.x-mapPoint.x))/den;
                double v=(((double)c.x-mapPoint.x)*((double)a.y-mapPoint.y)-((double)c.y-mapPoint.y)*((double)a.x-mapPoint.x))/den;
                if(u>=-1e-10&&v>=-1e-10&&1-u-v>=-1e-10)return rawHeight;
            }
            var blend=new Blend();
            if(catalog.edgeCells.TryGetValue(key,out List<Edge> edges))foreach(Edge e in edges)
            {
                float dx=e.b.x-e.a.x,dy=e.b.y-e.a.y;
                float t=Mathf.Clamp01(((mapPoint.x-e.a.x)*dx+(mapPoint.y-e.a.y)*dy)/Mathf.Max(1e-20f,dx*dx+dy*dy));
                float distance=new Vector2(mapPoint.x-e.a.x-dx*t,mapPoint.y-e.a.y-dy*t).magnitude;
                if(blend.Add(e.bankProfile,t,distance,Mathf.Lerp(e.a.h,e.b.h,t),rawHeight))break;
            }
            float? result=blend.Result(rawHeight);if(!result.HasValue||blend.Exact)return result??rawHeight;
            float lift=0;
            if(catalog.edgeCells.TryGetValue(key,out edges))foreach(Edge e in edges)
            {
                float dx=e.b.x-e.a.x,dy=e.b.y-e.a.y;
                float t=Mathf.Clamp01(((mapPoint.x-e.a.x)*dx+(mapPoint.y-e.a.y)*dy)/Mathf.Max(1e-20f,dx*dx+dy*dy));
                float distance=new Vector2(mapPoint.x-e.a.x-dx*t,mapPoint.y-e.a.y-dy*t).magnitude;
                lift=Mathf.Max(lift,FloorLift(e.bankProfile,t,distance,Mathf.Lerp(e.a.h,e.b.h,t),blend.Minimum,result.Value));
            }
            return result.Value+lift;
        }
    }
}
