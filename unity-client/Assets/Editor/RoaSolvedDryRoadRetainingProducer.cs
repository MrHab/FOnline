#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEditor;
using RealmOfAshes.World;
using static RealmOfAshes.World.RoaSolvedDryRoadRetaining;

namespace RealmOfAshes.Editor
{
    // Consumes two genuine owner-local indexed exports. Never modifies either terrain mesh.
    public static class RoaSolvedDryRoadRetainingProducer
    {
        private static bool Digest(string s)=>s!=null&&s.Length==64&&s.All(c=>c>='0'&&c<='9'||c>='a'&&c<='f');
        private static float Slope(Vector3[] t){var n=Vector3.Cross(t[1]-t[0],t[2]-t[0]);return Mathf.Sqrt(n.x*n.x+n.z*n.z)/Mathf.Abs(n.y);}
        private static Vector3[] Up(Vector3[] t){if(Vector3.Cross(t[1]-t[0],t[2]-t[0]).y<0)Array.Reverse(t);return t;}
        private static RoaSectorSurface.Point[] Points(IEnumerable<Vector3> p)=>p.Select(Point).ToArray();
        private static IEnumerable<Vector3[]> Fans(List<Vector3> polygon)
        {
            for(int k=1;k+1<polygon.Count;k++){var t=Up(new[]{polygon[0],polygon[k],polygon[k+1]});var cross=Vector3.Cross(t[1]-t[0],t[2]-t[0]);if(AreaXZ(t)>1e-10&&cross.sqrMagnitude>1e-14f&&cross.y>0)yield return t;}
        }
        // Float32 rotation can warp a captured Box quad by one coordinate ULP.
        // Its outward diagonal preserves every genuine corner and the existing gate.
        private static int[] ConvexCapturedBoxFaces(ConvexVolume v)
        {
            int[] original={0,2,1,0,3,2,4,5,6,4,6,7,0,1,5,0,5,4,1,2,6,1,6,5,2,3,7,2,7,6,3,0,4,3,4,7};
            int[] alternate={0,3,1,3,2,1,4,5,7,5,6,7,0,1,4,1,5,4,1,2,5,2,6,5,2,3,6,3,7,6,3,0,7,0,4,7};
            Require(v.vertices.Length==8&&v.indices.SequenceEqual(original)&&(v.id.EndsWith("/native-visual",StringComparison.Ordinal)||v.id.EndsWith("/runtime-hull",StringComparison.Ordinal)),"nonconvex supplied physical volume is not a captured traffic Box");
            bool Supports(int[] faces,int at)
            {
                Vector3 a=v.vertices[faces[at]],n=Vector3.Cross(v.vertices[faces[at+1]]-a,v.vertices[faces[at+2]]-a);if(n.sqrMagnitude<=1e-14f)return false;n=n.normalized;
                var distances=v.vertices.Select(q=>Vector3.Dot(n,q-a)).ToArray();return distances.All(q=>q<=1e-5f)||distances.All(q=>q>=-1e-5f);
            }
            var result=(int[])original.Clone();for(int at=0;at<original.Length;at+=6)
            {
                if(Supports(original,at)&&Supports(original,at+3))continue;
                Require(Supports(alternate,at)&&Supports(alternate,at+3),"captured traffic Box has no convex quad diagonal");Array.Copy(alternate,at,result,at,6);
            }
            return result;
        }
        private static void Volumes(ConvexVolume[] rows)
        {
            Require(rows!=null,"missing independently exported physical volumes");var ids=new HashSet<string>();
            foreach(var v in rows)
            {
                Require(v!=null&&!string.IsNullOrEmpty(v.id)&&ids.Add(v.id)&&v.vertices?.Length>=4&&v.indices?.Length>=12&&v.indices.Length%3==0,"invalid physical volume");Require(v.vertices.All(p=>Finite(p.x)&&Finite(p.y)&&Finite(p.z))&&v.indices.All(i=>i>=0&&i<v.vertices.Length),"invalid physical buffer");
                var edges=new Dictionary<string,int>();double volume=0;bool repairedCapturedBox=false;
                for(int k=0;k<v.indices.Length;k+=3)
                {
                    int a=v.indices[k],b=v.indices[k+1],c=v.indices[k+2];var n=Vector3.Cross(v.vertices[b]-v.vertices[a],v.vertices[c]-v.vertices[a]);Require(n.sqrMagnitude>1e-14f,"degenerate physical volume face");n=n.normalized;
                    var distances=v.vertices.Select(q=>Vector3.Dot(n,q-v.vertices[a])).ToArray();bool convex=distances.All(q=>q<=1e-5f)||distances.All(q=>q>=-1e-5f);
                    if(!convex&&!repairedCapturedBox){v.indices=ConvexCapturedBoxFaces(v);repairedCapturedBox=true;edges.Clear();volume=0;k=-3;continue;}
                    Require(convex,"nonconvex supplied physical volume");
                    volume+=Vector3.Dot(v.vertices[a],Vector3.Cross(v.vertices[b],v.vertices[c]))/6.0;
                    foreach(var pair in new[]{new[]{a,b},new[]{b,c},new[]{c,a}}){string key=Math.Min(pair[0],pair[1])+":"+Math.Max(pair[0],pair[1]);edges[key]=edges.TryGetValue(key,out int count)?count+1:1;}
                }
                Require(edges.Values.All(q=>q==2)&&Math.Abs(volume)>1e-10,"open/zero physical volume");PrepareNativeParts(v);
            }
        }
        // A bearing Box is a broad phase. Only a complete, bound native mesh may refine it.
        // Unknown/open imported solids retain the original conservative Box exclusion.
        private readonly struct NativeD3
        {
            internal readonly double x,y,z;
            internal NativeD3(double a,double b,double c){x=a;y=b;z=c;}
            internal NativeD3(Vector3 v){x=v.x;y=v.y;z=v.z;}
            public static NativeD3 operator -(NativeD3 a,NativeD3 b)=>new NativeD3(a.x-b.x,a.y-b.y,a.z-b.z);
            internal static NativeD3 Cross(NativeD3 a,NativeD3 b)=>new NativeD3(a.y*b.z-a.z*b.y,a.z*b.x-a.x*b.z,a.x*b.y-a.y*b.x);
            internal static double Dot(NativeD3 a,NativeD3 b)=>a.x*b.x+a.y*b.y+a.z*b.z;
            internal double Length=>Math.Sqrt(x*x+y*y+z*z);
        }
        private sealed class NativeRange
        {
            internal readonly double x0,x1,y0,y1,z0,z1;
            internal NativeRange(IEnumerable<Vector3> points)
            {var a=points.ToArray();Require(a.Length>0,"empty protected native range");x0=a.Min(p=>(double)p.x);x1=a.Max(p=>(double)p.x);y0=a.Min(p=>(double)p.y);y1=a.Max(p=>(double)p.y);z0=a.Min(p=>(double)p.z);z1=a.Max(p=>(double)p.z);}
            internal bool Overlaps(NativeRange b)=>x0<=b.x1+1e-6&&x1>=b.x0-1e-6&&y0<=b.y1+1e-6&&y1>=b.y0-1e-6&&z0<=b.z1+1e-6&&z1>=b.z0-1e-6;
        }
        private sealed class NativePartGeometry
        {
            internal readonly NativeCollisionPart part;
            internal readonly string hash;
            internal readonly NativeRange range;
            internal readonly bool closed;
            internal readonly int[][] shells;
            internal readonly NativeRange[] openRanges;
            private readonly Dictionary<Vector3Int,List<int>> cells=new Dictionary<Vector3Int,List<int>>();
            private readonly List<int> large=new List<int>();
            private readonly NativeRange[] triangleRanges;
            internal NativePartGeometry(NativeCollisionPart p)
            {
                part=p;hash=p.meshHash;range=new NativeRange(p.vertices);int count=p.indices.Length/3;triangleRanges=new NativeRange[count];
                var welded=new Dictionary<Vector3,int>();var ids=new int[p.vertices.Length];for(int i=0;i<ids.Length;i++){if(!welded.TryGetValue(p.vertices[i],out int id)){id=welded.Count;welded.Add(p.vertices[i],id);}ids[i]=id;}
                var roots=Enumerable.Range(0,count).ToArray();int Root(int i){while(roots[i]!=i){roots[i]=roots[roots[i]];i=roots[i];}return i;}
                var edges=new Dictionary<(int,int),List<(int triangle,int direction)>>();var active=new List<int>();
                for(int t=0;t<count;t++)
                {
                    var v=Triangle(t);var d=v.Select(q=>new NativeD3(q)).ToArray();var cross=NativeD3.Cross(d[1]-d[0],d[2]-d[0]);if(cross.Length==0)continue;
                    active.Add(t);var b=triangleRanges[t]=new NativeRange(v);int x0=(int)Math.Floor((b.x0-1e-6)/4),x1=(int)Math.Floor((b.x1+1e-6)/4),y0=(int)Math.Floor((b.y0-1e-6)/4),y1=(int)Math.Floor((b.y1+1e-6)/4),z0=(int)Math.Floor((b.z0-1e-6)/4),z1=(int)Math.Floor((b.z1+1e-6)/4);
                    if(((long)x1-x0+1)*((long)y1-y0+1)*((long)z1-z0+1)>4096)large.Add(t);
                    else for(int x=x0;x<=x1;x++)for(int y=y0;y<=y1;y++)for(int z=z0;z<=z1;z++){var key=new Vector3Int(x,y,z);if(!cells.TryGetValue(key,out var rows))cells[key]=rows=new List<int>();rows.Add(t);}
                    for(int e=0;e<3;e++){int a=ids[p.indices[t*3+e]],c=ids[p.indices[t*3+(e+1)%3]];var key=(Math.Min(a,c),Math.Max(a,c));if(!edges.TryGetValue(key,out var rows))edges[key]=rows=new List<(int,int)>();rows.Add((t,a<c?1:-1));}
                }
                Require(active.Count>0,"protected native part has no actual surface");closed=edges.Values.All(e=>e.Count==2&&e[0].direction==-e[1].direction);
                foreach(var pair in edges.Values)for(int i=1;i<pair.Count;i++)roots[Root(pair[0].triangle)]=Root(pair[i].triangle);
                var unresolved=new HashSet<int>(edges.Values.Where(e=>e.Count!=2||e[0].direction!=-e[1].direction).SelectMany(e=>e.Select(t=>Root(t.triangle))));
                var components=active.GroupBy(Root).Select(g=>g.ToArray()).ToArray();
                shells=components.Where(g=>!unresolved.Contains(Root(g[0]))).ToArray();
                openRanges=components.Where(g=>unresolved.Contains(Root(g[0]))).Select(g=>new NativeRange(g.SelectMany(Triangle))).ToArray();
            }
            internal Vector3[] Triangle(int t)=>new[]{part.vertices[part.indices[t*3]],part.vertices[part.indices[t*3+1]],part.vertices[part.indices[t*3+2]]};
            internal IEnumerable<int> Near(NativeRange b)
            {
                var found=new HashSet<int>(large);for(int x=(int)Math.Floor((b.x0-1e-6)/4);x<=(int)Math.Floor((b.x1+1e-6)/4);x++)for(int y=(int)Math.Floor((b.y0-1e-6)/4);y<=(int)Math.Floor((b.y1+1e-6)/4);y++)for(int z=(int)Math.Floor((b.z0-1e-6)/4);z<=(int)Math.Floor((b.z1+1e-6)/4);z++)if(cells.TryGetValue(new Vector3Int(x,y,z),out var rows))foreach(int t in rows)found.Add(t);
                return found.Where(t=>triangleRanges[t].Overlaps(b)).OrderBy(t=>t);
            }
        }
        private static readonly Dictionary<NativeCollisionPart,NativePartGeometry> NativeParts=new Dictionary<NativeCollisionPart,NativePartGeometry>();
        private static void PrepareNativeParts(ConvexVolume volume)
        {
            if(volume.actualNativeParts==null)return;
            Require(volume.id.EndsWith("/complete-native-geometry",StringComparison.Ordinal)&&volume.actualNativeParts.Length>0,"native refinement attached to a non-native reservation");
            foreach(var p in volume.actualNativeParts)
            {
                Require(p!=null&&Digest(p.meshHash)&&Digest(p.sourceRefHash)&&p.vertices?.Length>=3&&p.indices?.Length>=3&&p.indices.Length%3==0&&p.vertices.All(v=>Finite(v.x)&&Finite(v.y)&&Finite(v.z))&&p.indices.All(i=>i>=0&&i<p.vertices.Length)&&MeshHash(p.vertices,p.indices)==p.meshHash,"changed/incomplete actual native collision mesh");
                if(p.surfaceOnly)Require(p.vertices.Length==4&&p.indices.SequenceEqual(new[]{0,2,1,1,2,3})&&p.vertices.All(v=>v.y==p.vertices[0].y),"open native surface is not the declared complete horizontal finish mesh");
                if(!NativeParts.TryGetValue(p,out var cached)||cached.hash!=p.meshHash)NativeParts[p]=new NativePartGeometry(p);
            }
        }
        private static bool NativeTriangleIntersectsPrism(Vector3[] prism,Vector3[] triangle)
        {
            var a=prism.Select(v=>new NativeD3(v)).ToArray();var b=triangle.Select(v=>new NativeD3(v)).ToArray();var axes=new List<NativeD3>();var edges=new List<NativeD3>();
            for(int k=0;k<Faces.Length;k+=3){NativeD3 x=a[Faces[k]],y=a[Faces[k+1]],z=a[Faces[k+2]];axes.Add(NativeD3.Cross(y-x,z-x));edges.Add(y-x);edges.Add(z-y);edges.Add(x-z);}
            var te=new[]{b[1]-b[0],b[2]-b[1],b[0]-b[2]};axes.Add(NativeD3.Cross(te[0],te[1]));foreach(var e in edges)foreach(var f in te)axes.Add(NativeD3.Cross(e,f));
            foreach(var axis in axes)
            {
                double length=axis.Length;if(length==0)continue;var n=new NativeD3(axis.x/length,axis.y/length,axis.z/length);double alo=a.Min(v=>NativeD3.Dot(v,n)),ahi=a.Max(v=>NativeD3.Dot(v,n)),blo=b.Min(v=>NativeD3.Dot(v,n)),bhi=b.Max(v=>NativeD3.Dot(v,n));
                if(ahi<blo-1e-6||bhi<alo-1e-6)return false;
            }
            return true;
        }
        private static bool ActualNativeMeshClear(Vector3[] prism,ConvexVolume volume)
        {
            if(volume.actualNativeParts==null||volume.actualNativeParts.Length==0)return false;
            var bounds=new NativeRange(prism);var point=new NativeD3(prism[0]);
            foreach(var part in volume.actualNativeParts)
            {
                Require(NativeParts.TryGetValue(part,out var shape),"native mesh refinement was not independently prepared");if(!shape.range.Overlaps(bounds))continue;
                if(!part.surfaceOnly&&shape.openRanges.Any(range=>range.Overlaps(bounds)))return false;
                foreach(int t in shape.Near(bounds))if(NativeTriangleIntersectsPrism(prism,shape.Triangle(t)))return false;
                if(part.surfaceOnly)continue;
                // No surface crossing remains. A connected prism can still lie wholly inside
                // an imported closed solid; test EACH consistently oriented geometric shell.
                foreach(var shell in shape.shells)
                {
                    double angle=0;foreach(int t in shell)
                    {
                        var v=shape.Triangle(t).Select(q=>new NativeD3(q)-point).ToArray();double a=v[0].Length,b=v[1].Length,c=v[2].Length;if(a==0||b==0||c==0)return false;
                        double numerator=NativeD3.Dot(v[0],NativeD3.Cross(v[1],v[2])),denominator=a*b*c+NativeD3.Dot(v[0],v[1])*c+NativeD3.Dot(v[1],v[2])*a+NativeD3.Dot(v[2],v[0])*b;angle+=2*Math.Atan2(numerator,denominator);
                    }
                    if(double.IsNaN(angle)||double.IsInfinity(angle)||Math.Abs(angle)>1e-5)return false;
                }
            }
            return true;
        }

        // Owner-local broad phase only. Every retained candidate still uses the
        // original closed-volume SAT, in original traffic-then-bearing order.
        private sealed class ProtectedVolumeIndex
        {
            private const float Cell=4f;
            private readonly ConvexVolume[] rows;
            private readonly int trafficCount;
            private readonly Bounds[] bounds;
            private readonly Dictionary<Vector2Int,List<int>> cells=new Dictionary<Vector2Int,List<int>>();
            private readonly List<int> fallback=new List<int>();
            public ProtectedVolumeIndex(ConvexVolume[] traffic,ConvexVolume[] bearings)
            {
                trafficCount=traffic.Length;rows=traffic.Concat(bearings).ToArray();bounds=rows.Select(row=>BoundsOf(row.vertices)).ToArray();
                for(int i=0;i<rows.Length;i++)
                {
                    var b=bounds[i];int x0=Mathf.FloorToInt(b.min.x/Cell),x1=Mathf.FloorToInt(b.max.x/Cell),z0=Mathf.FloorToInt(b.min.z/Cell),z1=Mathf.FloorToInt(b.max.z/Cell);
                    if(((long)x1-x0+1)*((long)z1-z0+1)>4096){fallback.Add(i);continue;}
                    for(int x=x0;x<=x1;x++)for(int z=z0;z<=z1;z++){var key=new Vector2Int(x,z);if(!cells.TryGetValue(key,out var list))cells[key]=list=new List<int>();list.Add(i);}
                }
            }
            // AABB projection is a conservative superset of every genuine protected footprint.
            public float MinimumProtectedHeight(Vector3[] quad)
            {
                var query=BoundsOf(quad);float min=float.PositiveInfinity;var candidates=new SortedSet<int>(fallback);
                int x0=Mathf.FloorToInt(query.min.x/Cell),x1=Mathf.FloorToInt(query.max.x/Cell),z0=Mathf.FloorToInt(query.min.z/Cell),z1=Mathf.FloorToInt(query.max.z/Cell);
                for(int x=x0;x<=x1;x++)for(int z=z0;z<=z1;z++)if(cells.TryGetValue(new Vector2Int(x,z),out var list))foreach(int i in list)candidates.Add(i);
                foreach(int i in candidates){var b=bounds[i];if(query.min.x<=b.max.x&&query.max.x>=b.min.x&&query.min.z<=b.max.z&&query.max.z>=b.min.z)min=Mathf.Min(min,b.min.y);}return min;
            }
            public bool TryConflict(Vector3[] vertices,out string id)
            {
                var query=BoundsOf(vertices);var candidates=new SortedSet<int>(fallback);
                int x0=Mathf.FloorToInt(query.min.x/Cell),x1=Mathf.FloorToInt(query.max.x/Cell),z0=Mathf.FloorToInt(query.min.z/Cell),z1=Mathf.FloorToInt(query.max.z/Cell);
                for(int x=x0;x<=x1;x++)for(int z=z0;z<=z1;z++)if(cells.TryGetValue(new Vector2Int(x,z),out var list))foreach(int i in list)candidates.Add(i);
                foreach(int i in candidates)if(query.Intersects(bounds[i])&&Intersects(vertices,Faces,rows[i].vertices,rows[i].indices)&&!(i>=trafficCount&&ActualNativeMeshClear(vertices,rows[i]))){id=rows[i].id;return true;}
                id=null;return false;
            }
        }
        private static void Clear(Vector3[] v,ProtectedVolumeIndex protectedVolumes)
        {
            Require(!protectedVolumes.TryConflict(v,out string id),"required concrete intersects actual 3D volume "+id);
        }
        // Affine clipping covers even a tiny water triangle wholly inside a large ground face.
        public static void ActuallyDry(Vector3[] polygon,IndexedMesh before,IndexedMesh water,float scale)
        {
            if(water==null)return;double covered=0,required=ProjectedCoverageArea(polygon);
            foreach(int b in before.Near(polygon))
            {
                var bt=before.Face(b);covered+=ProjectedCoverageArea(polygon,bt);var patch=OverlapXZ(polygon,bt);if(AreaXZ(patch)<1e-10)continue;
                foreach(int w in water.Near(patch.ToArray()))
                {
                    var wt=water.Face(w);var wet=OverlapXZ(patch,wt);wet=Clip(wet,p=>Height(wt,p)+.02f*scale-Height(bt,p));
                    Require(AreaXZ(wet)<=1e-10,"actual source wet triangle overlaps concrete footprint");
                }
            }
            Require(Math.Abs(covered-required)<=Math.Max(1e-6,required*1e-5),"missing BEFORE water/contact domain");
        }
        private static bool Owned(Vector3[] polygon,RoaSectorSurface.Route[] roads,float reach,RoaSectorSurface.Foundation[] nativeFootings,float constructionReach,RoaSectorSurface.Foundation[] civilFootings,float civilAllowance,bool useSourceSoilFeather=false)
        {
            // A segment capsule is convex: containment of every vertex proves the
            // complete polygon/closed prism, unlike nearest-road corner probes.
            foreach(var r in roads){var pts=r.points??new[]{r.a,r.b};for(int k=1;k<pts.Length;k++)
            {
                var a=pts[k-1].Vector;var b=pts[k].Vector;var d=new Vector2(b.x-a.x,b.z-a.z);
                if(polygon.All(p=>{var q=new Vector2(p.x-a.x,p.z-a.z);float t=d.sqrMagnitude>0?Mathf.Clamp01(Vector2.Dot(q,d)/d.sqrMagnitude):0;return(q-d*t).magnitude<=reach+1e-5f;}))return true;
            }}return OwnedBySourceNativeFooting(nativeFootings,polygon,constructionReach,useSourceSoilFeather)||OwnedBySourceCivilFormation(civilFootings,polygon,civilAllowance);
        }
        private static string EdgeKey(Vector3 a,Vector3 b)
        {
            string Key(Vector3 p)=>BitConverter.SingleToInt32Bits(p.x).ToString("x8")+BitConverter.SingleToInt32Bits(p.y).ToString("x8")+BitConverter.SingleToInt32Bits(p.z).ToString("x8");
            string x=Key(a),y=Key(b);return string.CompareOrdinal(x,y)<0?x+":"+y:y+":"+x;
        }
        private static bool OnEdge(Vector3 p,Vector3 a,Vector3 b)
        {var d=b-a;float t=Vector3.Dot(p-a,d)/d.sqrMagnitude;return t>=-1e-5&&t<=1+1e-5&&Vector3.Distance(p,a+d*t)<=2e-5;}
        private static float MinimumColumnDepth(Recipe recipe,float scale,float normalY,bool frontColumn,float current)
        {
            // The persisted depth is F32; Mono may compare it to an unrounded
            // intermediate in the unchanged Runtime minimum-thickness guard.
            float stored=BitConverter.Int32BitsToSingle(BitConverter.SingleToInt32Bits(current));
            float literal=BitConverter.Int32BitsToSingle(BitConverter.SingleToInt32Bits((recipe.closedPrismEmbedFullMetres+(frontColumn?recipe.faceFrontCoverFullMetres:0))*scale/normalY));
            double required=((double)recipe.closedPrismEmbedFullMetres+(frontColumn?(double)recipe.faceFrontCoverFullMetres:0))*scale/normalY;
            required=Math.Max(required,(double)literal);
            Require(!double.IsNaN(required)&&!double.IsInfinity(required)&&required>0,"nonfinite minimum column depth");
            if(Finite(stored)&&stored>0&&(double)stored>=required)return stored;
            int bits=BitConverter.SingleToInt32Bits((float)required);float depth=BitConverter.Int32BitsToSingle(bits);
            if((double)depth<required)depth=BitConverter.Int32BitsToSingle(bits+1);
            Require(Finite(depth)&&depth>0&&(double)depth>=required,"unrepresentable minimum column depth");return depth;
        }
        private sealed class PanelShape{public Vector3[] vertices;public string mode;public float depth;}
        private static PanelShape ChoosePanel(Vector3[] face,Vector3[] source,Recipe recipe,float scale,IndexedMesh after,float burial,Action<Vector3[]> guard)
        {
            var n=SourceAfterUnitNormal(source);float cover=recipe.faceFrontCoverFullMetres*scale,embed=recipe.closedPrismEmbedFullMetres*scale;var front=face.Select(q=>q+n*cover).ToArray();var normal=front.Concat(face.Select(q=>q-n*embed)).ToArray();
            try{guard(normal);return new PanelShape{vertices=normal};}catch(InvalidOperationException original)
            {
                float sourceDepth=MinimumColumnDepth(recipe,scale,n.y,false,embed/n.y);var sourceColumn=front.Concat(face.Select(q=>q-Vector3.up*sourceDepth)).ToArray();try{guard(sourceColumn);return new PanelShape{vertices=sourceColumn,mode="sourceVerticalColumn",depth=sourceDepth};}catch(InvalidOperationException){}
                float frontDepth=MinimumColumnDepth(recipe,scale,n.y,true,(embed+cover)/n.y);var frontColumn=front.Concat(front.Select(q=>q-Vector3.up*frontDepth)).ToArray();try{guard(frontColumn);return new PanelShape{vertices=frontColumn,mode="frontVerticalColumn",depth=frontDepth};}catch(InvalidOperationException)
                {
                    // Keep the front and original normal rear XZ. Continue the rear
                    // downward only by the whole actual retained-soil burial deficit.
                    var rear=normal.Skip(3).ToArray();double required=0;
                    foreach(int id in after.Near(rear))
                    {
                        var soil=after.Face(id);var clipped=OverlapXZ(rear,soil);if(AreaXZ(clipped)<1e-12)continue;
                        foreach(var q in clipped)required=Math.Max(required,q.y-Height(soil,q)+burial);
                    }
                    float depth=(float)required;if((double)depth<required)depth=BitConverter.Int32BitsToSingle(BitConverter.SingleToInt32Bits(depth)+1);
                    Require(Finite(depth)&&depth>=0,"nonfinite normal-down burial depth");
                    var down=front.Concat(rear.Select(q=>q-Vector3.up*depth)).ToArray();
                    try{guard(down);return new PanelShape{vertices=down,mode="normalDownColumn",depth=depth};}
                    catch(InvalidOperationException)
                    {
                        // Keep the complete original source footprint when a normal front
                        // cannot remain inside the finite actual ground/contact domain.
                        float verticalDepth=MinimumColumnDepth(recipe,scale,n.y,false,embed/n.y);
                        var verticalFront=face.Select(q=>SourceFootprintVerticalFront(q,n,cover)).ToArray();
                        var vertical=verticalFront.Concat(face.Select(q=>q-Vector3.up*verticalDepth)).ToArray();
                        try{guard(vertical);return new PanelShape{vertices=vertical,mode="sourceFootprintVerticalColumn",depth=verticalDepth};}
                        catch(InvalidOperationException){throw new InvalidOperationException(original.Message+"; minimum-thickness vertical, normal-down and source-footprint vertical candidates fail original guards",original);}
                    }
                }
            }
        }
        private static void ConcreteGuards(Vector3[] vertices,Recipe recipe,float scale,RoaSectorSurface.Route[] roads,RoaSectorSurface.Foundation[] nativeFootings,RoaSectorSurface.Foundation[] civilFootings,float civilAllowance,IndexedMesh before,IndexedMesh after,IndexedMesh water,IndexedMesh sourceWater,ProtectedVolumeIndex protectedVolumes,float burial,bool originalSoil=false)
        {
            Require(Owned(vertices,roads,recipe.ownershipReachFullMetres*scale,nativeFootings,recipe.nativeFootingConstructionReachFullMetres*scale,civilFootings,civilAllowance,recipe.nativeFootingUseSourceSoilFeather),"concrete leaves finite authored road ownership");var back=vertices.Skip(3).ToArray();after.CoveredBelow(back,burial);if(originalSoil)before.CoveredBelow(back,burial);before.WithinExcavationBudget(back,recipe.sourceEarthworkNativeMetres);Clear(vertices,protectedVolumes);var footprint=PrismFootprint(vertices);ActuallyDry(footprint,before,water,scale);ActuallyDry(footprint,after,water,scale);ActuallyDry(footprint,before,sourceWater,scale);ActuallyDry(footprint,after,sourceWater,scale);
        }
        private sealed class ToeEdge {public Vector3 a,b,into;public int parent;public bool fill;}
        private static List<Vector3> ConditionSourceDepth(List<Vector3> region,Vector3[] after,Vector3[] before,Recipe recipe,float scale,bool fill)
        {
            float threshold=recipe.minNewCutFullMetres*scale,lower=threshold-1e-5f,upper=recipe.sourceEarthworkNativeMetres+1e-4f;var result=new List<Vector3>(region);
            double Depth(Vector3 q)=>(Height(before,q)-q.y)*(fill?-1:1);
            bool needsDomain=Fans(region).Any(face=>AreaXZ(OverlapXZ(face,after))<AreaXZ(face)-1e-6||AreaXZ(OverlapXZ(face,before))<AreaXZ(face)-1e-6);
            bool SourceInside(Vector3 q){foreach(var t in new[]{after,before}){double sign=Math.Sign(CrossXZ(t[0],t[1],t[2]));for(int e=0;e<3;e++)if(sign*CrossXZ(t[e],t[(e+1)%3],q)<0)return false;}return true;}
            bool Valid(Vector3 q)=>Depth(q)>=lower&&Depth(q)<=upper&&(!needsDomain||SourceInside(q));
            Vector3 Project(Vector3 q)=>new Vector3(q.x,(float)Height(after,q),q.z);
            double Cross(Vector3 a,Vector3 b,Vector3 c)=>((double)b.x-a.x)*((double)c.z-a.z)-((double)b.z-a.z)*((double)c.x-a.x);
            double orientation=0;for(int k=1;k+1<region.Count;k++)orientation+=Cross(region[0],region[k],region[k+1]);
            bool Inside(Vector3 q){for(int k=0;k<region.Count;k++)if(Cross(region[k],region[(k+1)%region.Count],q)*orientation<0)return false;return true;}
            float Next(float value,int direction){if(direction==0)return value;if(value==0)return BitConverter.Int32BitsToSingle(direction>0?1:unchecked((int)0x80000001));return BitConverter.Int32BitsToSingle(BitConverter.SingleToInt32Bits(value)+((value>0)==(direction>0)?1:-1));}
            var anchors=new List<Vector3>(region);anchors.Add(new Vector3((float)region.Average(q=>(double)q.x),0,(float)region.Average(q=>(double)q.z)));
            for(int i=0;i<region.Count;i++)
            {
                var original=region[i];if(Valid(original))continue;var projected=Project(original);if(Valid(projected)){result[i]=projected;continue;}
                bool found=false;Vector3 best=original;double distance=double.PositiveInfinity;
                for(int dx=-1;dx<=1;dx++)for(int dz=-1;dz<=1;dz++)
                {
                    if(dx==0&&dz==0)continue;var q=Project(new Vector3(Next(original.x,dx),0,Next(original.z,dz)));if(!Inside(q)||!Valid(q))continue;
                    double x=(double)q.x-original.x,z=(double)q.z-original.z,d=x*x+z*z;if(d<distance){best=q;distance=d;found=true;}
                }
                if(!found)foreach(var vertex in anchors)
                {
                    var anchor=Project(vertex);if(!Valid(anchor)||!Inside(anchor))continue;double low=0,high=1;var candidate=anchor;
                    for(int bit=0;bit<64;bit++)
                    {
                        double t=(low+high)*.5;var q=Project(new Vector3((float)(original.x+((double)anchor.x-original.x)*t),0,(float)(original.z+((double)anchor.z-original.z)*t)));
                        if(Inside(q)&&Valid(q)){high=t;candidate=q;}else low=t;
                    }
                    double dx=(double)candidate.x-original.x,dz=(double)candidate.z-original.z,d=dx*dx+dz*dz;if(d<distance){best=candidate;distance=d;found=true;}
                }
                Require(found,"no inward Float32 source-depth crossing satisfies original guards");result[i]=best;
            }
            return result;
        }
        private static bool FillContourEdge(Vector3 a,Vector3 b,List<Vector3> overlap,List<Vector3> original,List<Vector3> conditioned,Vector3[] after,Vector3[] before,float threshold)
        {
            bool Near(Vector3 q)=>Math.Abs(Height(after,q)-Height(before,q)-threshold)<=1e-5;
            if(original.SequenceEqual(conditioned))return Near(a)&&Near(b);
            int ia=conditioned.FindIndex(q=>q.Equals(a)),ib=conditioned.FindIndex(q=>q.Equals(b));Require(ia>=0&&ib>=0,"conditioned heel is not a source polygon edge");
            var oa=original[ia];var ob=original[ib];if(Near(oa)&&Near(ob))return true;
            bool adjacent=Enumerable.Range(0,original.Count).Any(i=>(original[i].Equals(oa)&&original[(i+1)%original.Count].Equals(ob))||(original[i].Equals(ob)&&original[(i+1)%original.Count].Equals(oa)));if(!adjacent)return false;
            var crossings=new HashSet<Vector3>();var previous=overlap[overlap.Count-1];double pd=Height(after,previous)-Height(before,previous)-threshold;
            foreach(var current in overlap)
            {
                double d=Height(after,current)-Height(before,current)-threshold;if((pd>=0)!=(d>=0))crossings.Add(Vector3.LerpUnclamped(previous,current,(float)(pd/(pd-d))));if(d==0)crossings.Add(current);previous=current;pd=d;
            }
            return crossings.Contains(oa)&&crossings.Contains(ob);
        }

        private static void RaisedFill(Recipe recipe,Vector3[] at,Vector3[] bt,List<Vector3> overlap,int aid,int bid,float scale,
            RoaSectorSurface.Route[] roads,RoaSectorSurface.Foundation[] nativeFootings,RoaSectorSurface.Foundation[] civilFootings,float civilAllowance,IndexedMesh before,IndexedMesh after,IndexedMesh water,IndexedMesh sourceWater,
            ProtectedVolumeIndex protectedVolumes,List<Piece> pieces,List<ToeEdge> heels,ref double required,ref double covered)
        {
            float threshold=recipe.minNewCutFullMetres*scale;
            var fill=Clip(overlap,q=>Height(at,q)-Height(bt,q)-threshold);if(AreaXZ(fill)<1e-10)return;
            foreach(var q in fill)Require(Height(at,q)-Height(bt,q)<=recipe.sourceEarthworkNativeMetres+1e-4,"native fill budget exceeded");
            Require(Owned(fill.ToArray(),roads,recipe.ownershipReachFullMetres*scale,nativeFootings,recipe.nativeFootingConstructionReachFullMetres*scale,civilFootings,civilAllowance,recipe.nativeFootingUseSourceSoilFeather),"new steep fill leaves finite authored road ownership");
            ActuallyDry(fill.ToArray(),before,water,scale);ActuallyDry(fill.ToArray(),after,water,scale);ActuallyDry(fill.ToArray(),before,sourceWater,scale);ActuallyDry(fill.ToArray(),after,sourceWater,scale);required+=AreaXZ(fill);
            var conditioned=ConditionSourceDepth(fill,at,bt,recipe,scale,true);foreach(var face in Fans(conditioned))
            {
                Vector3 n=SourceAfterUnitNormal(at);
                var shape=ChoosePanel(face,at,recipe,scale,after,.005f*scale,candidate=>ConcreteGuards(candidate,recipe,scale,roads,nativeFootings,civilFootings,civilAllowance,before,after,water,sourceWater,protectedVolumes,.005f*scale));var v=shape.vertices;
                Require(Owned(v,roads,recipe.ownershipReachFullMetres*scale,nativeFootings,recipe.nativeFootingConstructionReachFullMetres*scale,civilFootings,civilAllowance,recipe.nativeFootingUseSourceSoilFeather),"fill concrete leaves finite authored road ownership");after.CoveredBelow(v.Skip(3).ToArray(),.005f*scale);Clear(v,protectedVolumes);
                var footprint=PrismFootprint(v);ActuallyDry(footprint,before,water,scale);ActuallyDry(footprint,after,water,scale);ActuallyDry(footprint,before,sourceWater,scale);ActuallyDry(footprint,after,sourceWater,scale);
                int parent=pieces.Count;pieces.Add(new Piece{id=recipe.id+"_fill_"+parent,kind="fill",beforeTriangleId=bid,afterTriangleId=aid,sourceBefore=Points(bt),sourceAfter=Points(at),face=Points(face),vertices=Points(v),backMode=shape.mode,backDepth=shape.depth});covered+=AreaXZ(face);
                // The zero-fill contour can cross the interior of an actual
                // AFTER triangle. Use the signed BEFORE/AFTER intersection,
                // never infer a footing from an arbitrary stable mesh edge.
                for(int e=0;e<3;e++)
                {
                    Vector3 a=face[e],b=face[(e+1)%3];if(Vector3.Distance(a,b)<1e-5f)continue;
                    if(!FillContourEdge(a,b,overlap,fill,conditioned,at,bt,threshold))continue;
                    string key=EdgeKey(a,b);if(heels.Any(h=>EdgeKey(h.a,h.b)==key))continue;
                    Vector3 into=new Vector3(-n.x,0,-n.z).normalized;Require(into.sqrMagnitude>.9f,"missing raised-fill retained side");
                    heels.Add(new ToeEdge{a=a,b=b,into=into,parent=parent,fill=true});
                }
            }
        }

        private static float BuriedBeamTop(IndexedMesh after,Vector3[] quad,double soilMinimum,float protectedMinimum,float cover)
        {
            float top=(float)(Math.Min(soilMinimum,protectedMinimum)-cover);double minimum=soilMinimum;
            // The unchanged burial guard evaluates Float32-clipped half triangles.
            // Include those exact samples before choosing a conservatively buried level.
            foreach(var prism in WholeBeamPrisms(quad,0,0))
            {
                var face=prism.Take(3).ToArray();
                foreach(int id in after.Near(face))
                {
                    var soil=after.Face(id);var clipped=OverlapXZ(face,soil);if(AreaXZ(clipped)<1e-12)continue;
                    foreach(var q in clipped)minimum=Math.Min(minimum,Height(soil,q));
                }
            }
            // Preserve every previously valid level literally.
            if(top<=minimum-cover+1e-5)return top;
            double bound=Math.Min(minimum,protectedMinimum)-cover;top=(float)bound;
            if((double)top>bound)top=BitConverter.Int32BitsToSingle(BitConverter.SingleToInt32Bits(top)+(top>0?-1:1));
            return top;
        }

        private sealed class PerpendicularBeamAlternative
        {
            public Vector3[] quad;public Vector3[][] prisms;public FootprintTerrainRange before,after;public float top,bottom;public PanelShape shape;
        }
        private static PerpendicularBeamAlternative ChoosePerpendicularBeam(Piece parent,Vector3 a,Vector3 b,Recipe recipe,float scale,
            IndexedMesh before,IndexedMesh after,IndexedMesh water,IndexedMesh sourceWater,RoaSectorSurface.Route[] roads,
            RoaSectorSurface.Foundation[] nativeFootings,RoaSectorSurface.Foundation[] civilFootings,float civilAllowance,ProtectedVolumeIndex protectedVolumes,
            Vector3[][][] previousBeams,Func<Vector3[],bool> preserveContacts)
        {
            var face=parent.face.Select(q=>q.Vector).ToArray();var normal=SourceAfterUnitNormal(parent.sourceAfter.Select(q=>q.Vector).ToArray());
            var quad=EdgePerpendicularWholeBeamQuad(a,b,face,recipe,scale);var br=TerrainRange(before,quad);var ar=TerrainRange(after,quad);float cover=recipe.toeTopCoverFullMetres*scale;
            float top=BuriedBeamTop(after,quad,ar.minimum,protectedVolumes.MinimumProtectedHeight(quad),cover),bottom=(float)(Math.Min(Math.Min(br.minimum,ar.minimum),top)-recipe.toeEmbedFullMetres*scale);
            Require(br.maximum-bottom<=recipe.sourceEarthworkNativeMetres+1e-4,"whole beam excavation exceeds native budget");
            ActuallyDry(quad,before,water,scale);ActuallyDry(quad,after,water,scale);ActuallyDry(quad,before,sourceWater,scale);ActuallyDry(quad,after,sourceWater,scale);
            var front=parent.vertices.Take(3).Select(q=>q.Vector).ToArray();var rear=face.Select(q=>q-normal*recipe.closedPrismEmbedFullMetres*scale).ToArray();
            float extra=Mathf.Max(0,rear.Max(q=>q.y)-top+cover),depth=Mathf.Max(MinimumColumnDepth(recipe,scale,normal.y,true,(recipe.closedPrismEmbedFullMetres+recipe.faceFrontCoverFullMetres)*scale/normal.y),front.Max(q=>q.y)-top+cover);
            float sourceDepth=Mathf.Max(MinimumColumnDepth(recipe,scale,normal.y,false,recipe.closedPrismEmbedFullMetres*scale/normal.y),face.Max(q=>q.y)-top+cover);
            if(parent.backMode=="normalDownColumn")extra=Mathf.Max(extra,parent.backDepth);if(parent.backMode=="frontVerticalColumn")depth=Mathf.Max(depth,parent.backDepth);if(parent.backMode=="sourceVerticalColumn")sourceDepth=Mathf.Max(sourceDepth,parent.backDepth);
            var prisms=WholeBeamPrisms(quad,top,bottom);
            var options=new[]{new PanelShape{vertices=parent.vertices.Select(q=>q.Vector).ToArray(),mode=parent.backMode,depth=parent.backDepth},new PanelShape{vertices=front.Concat(rear.Select(q=>q-Vector3.up*extra)).ToArray(),mode="normalDownColumn",depth=extra},new PanelShape{vertices=front.Concat(front.Select(q=>q-Vector3.up*depth)).ToArray(),mode="frontVerticalColumn",depth=depth},new PanelShape{vertices=front.Concat(face.Select(q=>q-Vector3.up*sourceDepth)).ToArray(),mode="sourceVerticalColumn",depth=sourceDepth}};
            PanelShape chosen=null;string failure=null;
            foreach(var option in options)try
            {
                ConcreteGuards(option.vertices,recipe,scale,roads,nativeFootings,civilFootings,civilAllowance,before,after,water,sourceWater,protectedVolumes,.005f*scale);
                Require(previousBeams.All(group=>group.Any(v=>PositivePrismIntersection(v,option.vertices)))&&prisms.Any(v=>PositivePrismIntersection(v,option.vertices)),"whole beam lacks positive-volume contact with its parent");
                if(preserveContacts!=null)Require(preserveContacts(option.vertices),"new parent would lose an existing wall contact");chosen=option;break;
            }catch(InvalidOperationException error){failure=error.Message;}
            Require(chosen!=null,"no minimum-thickness perpendicular parent/beam geometry passes original guards: "+failure);
            foreach(var v in prisms){after.CoveredBelow(v.Take(3).ToArray(),cover);ConcreteGuards(v,recipe,scale,roads,nativeFootings,civilFootings,civilAllowance,before,after,water,sourceWater,protectedVolumes,.05f*scale,true);}
            return new PerpendicularBeamAlternative{quad=quad,prisms=prisms,before=br,after=ar,top=top,bottom=bottom,shape=chosen};
        }

        private sealed class FoundationContactIndex
        {
            private readonly Vector3[][] vertices;private readonly Dictionary<Vector3Int,List<int>> cells=new Dictionary<Vector3Int,List<int>>();private readonly Dictionary<int,int[]> cache=new Dictionary<int,int[]>();
            public FoundationContactIndex(Piece[] pieces)
            {vertices=pieces.Select(p=>p.vertices.Select(q=>q.Vector).ToArray()).ToArray();for(int i=0;i<vertices.Length;i++){var b=BoundsOf(vertices[i]);b.Expand(.00001f);for(int x=Mathf.FloorToInt(b.min.x/4);x<=Mathf.FloorToInt(b.max.x/4);x++)for(int y=Mathf.FloorToInt(b.min.y/4);y<=Mathf.FloorToInt(b.max.y/4);y++)for(int z=Mathf.FloorToInt(b.min.z/4);z<=Mathf.FloorToInt(b.max.z/4);z++){var key=new Vector3Int(x,y,z);if(!cells.TryGetValue(key,out var rows))cells[key]=rows=new List<int>();rows.Add(i);}}}
            public Vector3[] Original(int i)=>vertices[i];
            public int[] Neighbors(int parent)
            {if(cache.TryGetValue(parent,out var known))return known;var b=BoundsOf(vertices[parent]);b.Expand(.00001f);var candidates=new HashSet<int>();for(int x=Mathf.FloorToInt(b.min.x/4);x<=Mathf.FloorToInt(b.max.x/4);x++)for(int y=Mathf.FloorToInt(b.min.y/4);y<=Mathf.FloorToInt(b.max.y/4);y++)for(int z=Mathf.FloorToInt(b.min.z/4);z<=Mathf.FloorToInt(b.max.z/4);z++)if(cells.TryGetValue(new Vector3Int(x,y,z),out var rows))foreach(int i in rows)candidates.Add(i);known=candidates.Where(i=>i!=parent&&Intersects(vertices[parent],Faces,vertices[i],Faces)).OrderBy(i=>i).ToArray();cache[parent]=known;return known;}
        }

        private static void CompleteBearingComponents(Recipe recipe,float scale,MeshData data,IndexedMesh before,IndexedMesh after,IndexedMesh water,IndexedMesh sourceWater,RoaSectorSurface.Route[] roads,RoaSectorSurface.Foundation[] nativeFootings,RoaSectorSurface.Foundation[] civilFootings,float civilAllowance,ProtectedVolumeIndex protectedVolumes)
        {
            var pieces=data.pieces.ToList();var beams=(data.toeBeams??Array.Empty<WholeToeBeamCertificate>()).ToList();
            var used=new HashSet<string>(beams.Select(b=>EdgeKey(b.edge[0].Vector,b.edge[1].Vector)));int completed=0,edgeBound=3*pieces.Count(q=>q.kind=="cut"||q.kind=="fill");
            while(completed<edgeBound)
            {
            var demands=pieces.Select((piece,index)=>new{piece,index}).GroupBy(q=>q.piece.component).SelectMany(g=>new[]{false,true}.Where(fill=>g.Any(q=>q.piece.kind==(fill?"fill":"cut"))&&!g.Any(q=>q.piece.kind==(fill?"fillToe":"toe")||q.piece.kind==(fill?"fillToeBeam":"toeBeam"))).Select(fill=>new{component=g.Key,fill,parents=g.Where(q=>q.piece.kind==(fill?"fill":"cut")).Select(q=>q.index).ToArray()})).OrderBy(q=>q.component,StringComparer.Ordinal).ThenBy(q=>q.fill).ToArray();
            if(demands.Length==0)break;int completedBefore=completed;var contacts=new FoundationContactIndex(pieces.ToArray());
            foreach(var demand in demands)
            {
                var candidates=demand.parents.SelectMany(parent=>Enumerable.Range(0,3).Select(edge=>new{parent,edge,a=pieces[parent].face[edge].Vector,b=pieces[parent].face[(edge+1)%3].Vector})).OrderBy(q=>Math.Max(q.a.y,q.b.y)).ThenBy(q=>(double)q.a.y+q.b.y).ThenBy(q=>q.parent).ThenBy(q=>q.edge);
                bool added=false;
                for(int preserve=1;preserve>=0&&!added;preserve--)foreach(var edge in candidates)
                {
                    if(used.Contains(EdgeKey(edge.a,edge.b))||Vector3.Distance(edge.a,edge.b)<1e-5f)continue;
                    try
                    {
                        var parent=pieces[edge.parent];var normal=SourceAfterUnitNormal(parent.sourceAfter.Select(q=>q.Vector).ToArray());var quad=WholeBeamQuad(edge.a,edge.b,normal,recipe,scale);var br=TerrainRange(before,quad);var ar=TerrainRange(after,quad);float cover=recipe.toeTopCoverFullMetres*scale;
                        float top=BuriedBeamTop(after,quad,ar.minimum,protectedVolumes.MinimumProtectedHeight(quad),cover),bottom=(float)(Math.Min(Math.Min(br.minimum,ar.minimum),top)-recipe.toeEmbedFullMetres*scale);
                        Require(br.maximum-bottom<=recipe.sourceEarthworkNativeMetres+1e-4,"whole beam excavation exceeds native budget");ActuallyDry(quad,before,water,scale);ActuallyDry(quad,after,water,scale);ActuallyDry(quad,before,sourceWater,scale);ActuallyDry(quad,after,sourceWater,scale);
                        var front=parent.vertices.Take(3).Select(q=>q.Vector).ToArray();var originalRear=parent.face.Select(q=>q.Vector-normal*recipe.closedPrismEmbedFullMetres*scale).ToArray();float extra=Mathf.Max(0,originalRear.Max(q=>q.y)-top+cover),depth=Mathf.Max(MinimumColumnDepth(recipe,scale,normal.y,true,(recipe.closedPrismEmbedFullMetres+recipe.faceFrontCoverFullMetres)*scale/normal.y),front.Max(q=>q.y)-top+cover);if(parent.backMode=="normalDownColumn")extra=Mathf.Max(extra,parent.backDepth);if(parent.backMode=="frontVerticalColumn")depth=Mathf.Max(depth,parent.backDepth);float sourceDepth=Mathf.Max(MinimumColumnDepth(recipe,scale,normal.y,false,recipe.closedPrismEmbedFullMetres*scale/normal.y),parent.face.Max(q=>q.Vector.y)-top+cover);if(parent.backMode=="sourceVerticalColumn")sourceDepth=Mathf.Max(sourceDepth,parent.backDepth);
                        var beamPrisms=WholeBeamPrisms(quad,top,bottom);var connectedBeams=beams.Where(c=>c.parentPanel==edge.parent).Select(c=>WholeBeamPrisms(c.quad.Select(q=>q.Vector).ToArray(),c.top,c.bottom)).Concat(new[]{beamPrisms}).ToArray();
                        var neighbors=contacts.Neighbors(edge.parent);var options=new[]{new PanelShape{vertices=parent.vertices.Select(q=>q.Vector).ToArray(),mode=parent.backMode,depth=parent.backDepth},new PanelShape{vertices=front.Concat(originalRear.Select(q=>q-Vector3.up*extra)).ToArray(),mode="normalDownColumn",depth=extra},new PanelShape{vertices=front.Concat(front.Select(q=>q-Vector3.up*depth)).ToArray(),mode="frontVerticalColumn",depth=depth},new PanelShape{vertices=front.Concat(parent.face.Select(q=>q.Vector-Vector3.up*sourceDepth)).ToArray(),mode="sourceVerticalColumn",depth=sourceDepth}};PanelShape chosen=null;string failure=null;
                        foreach(var option in options)try{ConcreteGuards(option.vertices,recipe,scale,roads,nativeFootings,civilFootings,civilAllowance,before,after,water,sourceWater,protectedVolumes,.005f*scale);Require(connectedBeams.All(group=>group.Any(v=>PositivePrismIntersection(v,option.vertices))),"whole beam lacks positive-volume contact with its parent");if(preserve==1)Require(neighbors.All(i=>Intersects(option.vertices,Faces,contacts.Original(i),Faces)&&Intersects(option.vertices,Faces,pieces[i].vertices.Select(q=>q.Vector).ToArray(),Faces)),"new parent would lose an existing wall contact");chosen=option;break;}catch(InvalidOperationException error){failure=error.Message;}
                        if(chosen==null)try
                        {
                            var alternative=ChoosePerpendicularBeam(parent,edge.a,edge.b,recipe,scale,before,after,water,sourceWater,roads,nativeFootings,civilFootings,civilAllowance,protectedVolumes,connectedBeams.Take(connectedBeams.Length-1).ToArray(),candidate=>preserve==0||neighbors.All(k=>Intersects(candidate,Faces,contacts.Original(k),Faces)&&Intersects(candidate,Faces,pieces[k].vertices.Select(q=>q.Vector).ToArray(),Faces)));
                            quad=alternative.quad;br=alternative.before;ar=alternative.after;top=alternative.top;bottom=alternative.bottom;beamPrisms=alternative.prisms;chosen=alternative.shape;
                        }catch(InvalidOperationException error){failure=error.Message;}
                        Require(chosen!=null,"no minimum-thickness parent/beam geometry passes original guards: "+failure);
                        foreach(var v in beamPrisms){after.CoveredBelow(v.Take(3).ToArray(),cover);ConcreteGuards(v,recipe,scale,roads,nativeFootings,civilFootings,civilAllowance,before,after,water,sourceWater,protectedVolumes,.05f*scale,true);}
                        int beamIndex=beams.Count;beams.Add(new WholeToeBeamCertificate{parentPanel=edge.parent,fill=demand.fill,edge=Points(new[]{edge.a,edge.b}),quad=Points(quad),top=top,bottom=bottom,beforeMinimum=br.minimum,beforeMaximum=br.maximum,afterMinimum=ar.minimum,afterMaximum=ar.maximum});
                        parent.vertices=Points(chosen.vertices);parent.backMode=chosen.mode;parent.backDepth=chosen.depth;
                        foreach(var v in beamPrisms){pieces.Add(new Piece{id=recipe.id+"_completion_beam_"+pieces.Count,kind=demand.fill?"fillToeBeam":"toeBeam",component=parent.component,toeParentPanel=edge.parent,toeBeamIndex=beamIndex,beforeTriangleId=-1,afterTriangleId=-1,face=Points(v.Take(3)),vertices=Points(v)});data.coveredToeArea+=ProjectedCoverageArea(v.Take(3).ToArray());}
                        data.requiredToeArea+=ProjectedCoverageArea(quad);used.Add(EdgeKey(edge.a,edge.b));completed++;added=true;
                        break;
                    }
                    catch(InvalidOperationException){}
                }
            }
            data.pieces=pieces.ToArray();data.toeBeams=beams.ToArray();var roots=ConnectedPrisms(data.pieces);for(int i=0;i<data.pieces.Length;i++)data.pieces[i].component=recipe.id+"_component_"+roots[i];if(completed==completedBefore)break;
            }
        }

        public static MeshData BuildData(RoaSectorSurface.Profile p,Recipe recipe,Mesh beforeNativeGround,Mesh afterNativeGround,Mesh actualWater,ConvexVolume[] actualFourVehicleSweeps,ConvexVolume[] actualNativeBearings,NativeBinding binding)
        {
            ValidateRecipe(p,recipe);Require(beforeNativeGround!=null&&afterNativeGround!=null&&binding!=null,"missing genuine indexed native exports");
            var before=new IndexedMesh(beforeNativeGround.vertices,beforeNativeGround.triangles);var after=new IndexedMesh(afterNativeGround.vertices,afterNativeGround.triangles);
            IndexedMesh water=actualWater!=null&&actualWater.triangles.Length>0?new IndexedMesh(actualWater.vertices,actualWater.triangles):null;
            var sourceWaterVertices=(p.waterVertices??Array.Empty<RoaSectorSurface.Point>()).Select(q=>q.Vector).ToArray();var sourceWaterIndices=p.waterIndices??Array.Empty<int>();
            IndexedMesh sourceWater=sourceWaterIndices.Length>0?new IndexedMesh(sourceWaterVertices,sourceWaterIndices):null;
            Require(actualWater!=null,"missing actual water export; empty mesh is explicit dry topology");Volumes(actualFourVehicleSweeps);Volumes(actualNativeBearings);Require(actualFourVehicleSweeps.Length>0,"missing actual traffic sweep volumes");var protectedVolumes=new ProtectedVolumeIndex(actualFourVehicleSweeps,actualNativeBearings);
            Require(binding.actualWaterMeshHash==MeshHash(actualWater.vertices,actualWater.triangles),"stale actual water capture binding");
            Require(p.hasGroundLattice&&p.groundLattice!=null&&binding.ownerZoneId==p.zoneId&&binding.sourceGroundHash==p.groundLattice.geometryHash&&binding.sourceProfileHash==p.groundLattice.profileGeometryHash,"foreign/stale native export owner");
            Require(binding.beforeMeshHash==before.hash&&binding.afterMeshHash==after.hash&&new[]{binding.beforeCaptureSHA256,binding.afterCaptureSHA256,binding.trafficCaptureSHA256,binding.bearingsCaptureSHA256}.All(Digest),"missing independent capture receipts");
            float scale=p.gain/160;var roads=(p.roads??Array.Empty<RoaSectorSurface.Route>()).Where(r=>recipe.sourceRouteIds.Contains(r.id)).ToArray();var nativeFootings=recipe.sourceNativeFootingIds?.Length>0?NativeOwnershipFootings(p,recipe):null;
            var civilFootings=recipe.sourceCivilFormationIds?.Length>0?CivilOwnershipFootings(p,recipe):null;float civilAllowance=CivilConstructionAllowance(p,recipe);
            var dressing=new List<SurfaceDressingCertificate>();double dressingArea=0;var pieces=new List<Piece>();var fillHeels=new List<ToeEdge>();double requiredCut=0,coveredCut=0,requiredFill=0,coveredFill=0,requiredToe=0,coveredToe=0;
            // Adjacency is built below after the actual cut-panel set is known.
            // No road-distance mask here: every newly steep cut must be explained by the finite owner.
            for(int a=0;a<after.indices.Length/3;a++)
            {
                var at=Up(after.Face(a));if(AreaXZ(at)<1e-10||Slope(at)<=recipe.stableSlope)continue;double beforeCoverage=0;
                foreach(int b in before.Near(at))
                {
                    var bt=before.Face(b);var overlap=OverlapXZ(at,bt);double area=AreaXZ(overlap);if(area<1e-10)continue;beforeCoverage+=area;
                    if(IsExistingFaceDressing(recipe,scale,at,bt,overlap)){dressing.Add(new SurfaceDressingCertificate{beforeTriangleId=b,afterTriangleId=a,sourceBefore=Points(bt),sourceAfter=Points(at),overlap=Points(overlap),area=area});dressingArea+=area;continue;}
                    if(recipe.retainRaisedFill)RaisedFill(recipe,at,bt,overlap,a,b,scale,roads,nativeFootings,civilFootings,civilAllowance,before,after,water,sourceWater,protectedVolumes,pieces,fillHeels,ref requiredFill,ref coveredFill);
                    var cut=Clip(overlap,q=>Height(bt,q)-Height(at,q)-recipe.minNewCutFullMetres*scale);if(AreaXZ(cut)<1e-10)continue;
                    foreach(var q in cut)Require(Height(bt,q)-Height(at,q)<=recipe.sourceEarthworkNativeMetres+1e-4,"native cut budget exceeded");Require(Owned(cut.ToArray(),roads,recipe.ownershipReachFullMetres*scale,nativeFootings,recipe.nativeFootingConstructionReachFullMetres*scale,civilFootings,civilAllowance,recipe.nativeFootingUseSourceSoilFeather),"new steep cut leaves finite authored road ownership");
                    ActuallyDry(cut.ToArray(),before,water,scale);ActuallyDry(cut.ToArray(),after,water,scale);ActuallyDry(cut.ToArray(),before,sourceWater,scale);ActuallyDry(cut.ToArray(),after,sourceWater,scale);requiredCut+=AreaXZ(cut);
                    foreach(var face in Fans(ConditionSourceDepth(cut,at,bt,recipe,scale,false)))
                    {
                        Vector3 n=SourceAfterUnitNormal(at);
                        var shape=ChoosePanel(face,at,recipe,scale,after,.005f*scale,candidate=>ConcreteGuards(candidate,recipe,scale,roads,nativeFootings,civilFootings,civilAllowance,before,after,water,sourceWater,protectedVolumes,.005f*scale));var v=shape.vertices;
                        Require(Owned(v,roads,recipe.ownershipReachFullMetres*scale,nativeFootings,recipe.nativeFootingConstructionReachFullMetres*scale,civilFootings,civilAllowance,recipe.nativeFootingUseSourceSoilFeather),"cut concrete leaves finite authored road ownership");after.CoveredBelow(v.Skip(3).ToArray(),.005f*scale);Clear(v,protectedVolumes);var footprint=PrismFootprint(v);ActuallyDry(footprint,before,water,scale);ActuallyDry(footprint,after,water,scale);ActuallyDry(footprint,before,sourceWater,scale);ActuallyDry(footprint,after,sourceWater,scale);
                        pieces.Add(new Piece{id=recipe.id+"_cut_"+pieces.Count,kind="cut",beforeTriangleId=b,afterTriangleId=a,sourceBefore=Points(bt),sourceAfter=Points(at),face=Points(face),vertices=Points(v),backMode=shape.mode,backDepth=shape.depth});coveredCut+=AreaXZ(face);
                    }
                }
                Require(Math.Abs(beforeCoverage-AreaXZ(at))<=Math.Max(1e-6,AreaXZ(at)*1e-5),"BEFORE export does not cover actual steep AFTER triangle");
            }
            int cutCount=pieces.Count;
            // Keep exactly the geometric edge keys queried by the cut panels below.
            var adjacency=new Dictionary<string,List<int>>();
            for(int i=0;i<cutCount;i++)
            {
                if(pieces[i].kind=="fill")continue;var t=after.Face(pieces[i].afterTriangleId);
                for(int j=0;j<3;j++){string key=EdgeKey(t[j],t[(j+1)%3]);if(!adjacency.ContainsKey(key))adjacency[key]=new List<int>();}
            }
            // Preserve the full original triangle order and coordinate-bit welding.
            for(int id=0;id<after.indices.Length/3;id++){var t=after.Face(id);for(int j=0;j<3;j++){string key=EdgeKey(t[j],t[(j+1)%3]);if(adjacency.TryGetValue(key,out var list))list.Add(id);}}
            for(int i=0;i<cutCount;i++)pieces[i].component=recipe.id+"_pending_"+i;
            var toeEdges=fillHeels;var usedEdges=new HashSet<string>(fillHeels.Select(h=>EdgeKey(h.a,h.b)));
            for(int i=0;i<cutCount;i++)
            {
                var panel=pieces[i];if(panel.kind=="fill")continue;var at=after.Face(panel.afterTriangleId);var face=panel.face.Select(q=>q.Vector).ToArray();var normal=SourceAfterUnitNormal(at);
                for(int e=0;e<3;e++)
                {
                    Vector3 x=at[e],y=at[(e+1)%3];var neighbours=adjacency[EdgeKey(x,y)];
                    bool lowerStable=neighbours.Any(id=>id!=panel.afterTriangleId&&Slope(after.Face(id))<=recipe.stableSlope&&after.Face(id).Average(q=>q.y)<at.Average(q=>q.y)-1e-5);
                    if(!lowerStable)continue;var on=face.Where(q=>OnEdge(q,x,y)).ToArray();if(on.Length<2)continue;
                    Array.Sort(on,(u,v)=>Vector3.Dot(u-x,y-x).CompareTo(Vector3.Dot(v-x,y-x)));Vector3 a=on[0],b=on[on.Length-1];if(Vector3.Distance(a,b)<1e-5)continue;
                    string key=EdgeKey(a,b);if(!usedEdges.Add(key))continue;Vector3 into=new Vector3(-normal.x,0,-normal.z).normalized;
                    Require(into.sqrMagnitude>.9f,"missing retained side for base beam");toeEdges.Add(new ToeEdge{a=a,b=b,into=into,parent=i});
                }
            }
            var beams=new List<WholeToeBeamCertificate>();
            foreach(var edge in toeEdges)
            {
                var parent=pieces[edge.parent];var normal=SourceAfterUnitNormal(parent.sourceAfter.Select(q=>q.Vector).ToArray());var quad=WholeBeamQuad(edge.a,edge.b,normal,recipe,scale);var br=TerrainRange(before,quad);var ar=TerrainRange(after,quad);float cover=recipe.toeTopCoverFullMetres*scale;
                float top=BuriedBeamTop(after,quad,ar.minimum,protectedVolumes.MinimumProtectedHeight(quad),cover),bottom=(float)(Math.Min(Math.Min(br.minimum,ar.minimum),top)-recipe.toeEmbedFullMetres*scale);
                Require(br.maximum-bottom<=recipe.sourceEarthworkNativeMetres+1e-4,"whole beam excavation exceeds native budget");ActuallyDry(quad,before,water,scale);ActuallyDry(quad,after,water,scale);ActuallyDry(quad,before,sourceWater,scale);ActuallyDry(quad,after,sourceWater,scale);
                // Keep every genuine face/front and any already connected valid parent.
                // A skew-down normal back preserves normal embed without forcing e/normal.y
                // excavation on a near-vertical source cliff.
                var front=parent.vertices.Take(3).Select(q=>q.Vector).ToArray();var originalRear=parent.face.Select(q=>q.Vector-normal*recipe.closedPrismEmbedFullMetres*scale).ToArray();float extra=Mathf.Max(0,originalRear.Max(q=>q.y)-top+cover),depth=Mathf.Max(MinimumColumnDepth(recipe,scale,normal.y,true,(recipe.closedPrismEmbedFullMetres+recipe.faceFrontCoverFullMetres)*scale/normal.y),front.Max(q=>q.y)-top+cover);if(parent.backMode=="normalDownColumn")extra=Mathf.Max(extra,parent.backDepth);if(parent.backMode=="frontVerticalColumn")depth=Mathf.Max(depth,parent.backDepth);float sourceDepth=Mathf.Max(MinimumColumnDepth(recipe,scale,normal.y,false,recipe.closedPrismEmbedFullMetres*scale/normal.y),parent.face.Max(q=>q.Vector.y)-top+cover);if(parent.backMode=="sourceVerticalColumn")sourceDepth=Mathf.Max(sourceDepth,parent.backDepth);
                var beamPrisms=WholeBeamPrisms(quad,top,bottom);var connectedBeams=beams.Where(c=>c.parentPanel==edge.parent).Select(c=>WholeBeamPrisms(c.quad.Select(q=>q.Vector).ToArray(),c.top,c.bottom)).Concat(new[]{beamPrisms}).ToArray();
                var options=new[]{new PanelShape{vertices=parent.vertices.Select(q=>q.Vector).ToArray(),mode=parent.backMode,depth=parent.backDepth},new PanelShape{vertices=front.Concat(originalRear.Select(q=>q-Vector3.up*extra)).ToArray(),mode="normalDownColumn",depth=extra},new PanelShape{vertices=front.Concat(front.Select(q=>q-Vector3.up*depth)).ToArray(),mode="frontVerticalColumn",depth=depth},new PanelShape{vertices=front.Concat(parent.face.Select(q=>q.Vector-Vector3.up*sourceDepth)).ToArray(),mode="sourceVerticalColumn",depth=sourceDepth}};PanelShape chosen=null;string failure=null;
                foreach(var option in options)try{ConcreteGuards(option.vertices,recipe,scale,roads,nativeFootings,civilFootings,civilAllowance,before,after,water,sourceWater,protectedVolumes,.005f*scale);Require(connectedBeams.All(group=>group.Any(v=>PositivePrismIntersection(v,option.vertices))),"whole beam lacks positive-volume contact with its parent");chosen=option;break;}catch(InvalidOperationException error){failure=error.Message;}
                if(chosen==null)try
                {
                    var alternative=ChoosePerpendicularBeam(parent,edge.a,edge.b,recipe,scale,before,after,water,sourceWater,roads,nativeFootings,civilFootings,civilAllowance,protectedVolumes,connectedBeams.Take(connectedBeams.Length-1).ToArray(),null);
                    quad=alternative.quad;br=alternative.before;ar=alternative.after;top=alternative.top;bottom=alternative.bottom;beamPrisms=alternative.prisms;chosen=alternative.shape;
                }catch(InvalidOperationException error){failure=error.Message;}
                Require(chosen!=null,"no minimum-thickness parent/beam geometry passes original guards: "+failure);requiredToe+=ProjectedCoverageArea(quad);var column=chosen.vertices;parent.vertices=Points(column);parent.backMode=chosen.mode;parent.backDepth=chosen.depth;
                int beamIndex=beams.Count;beams.Add(new WholeToeBeamCertificate{parentPanel=edge.parent,fill=edge.fill,edge=Points(new[]{edge.a,edge.b}),quad=Points(quad),top=top,bottom=bottom,beforeMinimum=br.minimum,beforeMaximum=br.maximum,afterMinimum=ar.minimum,afterMaximum=ar.maximum});
                Require(beamPrisms.Any(v=>PositivePrismIntersection(v,column)),"whole beam has no positive-volume parent connection");
                foreach(var v in beamPrisms)
                {
                    after.CoveredBelow(v.Take(3).ToArray(),cover);ConcreteGuards(v,recipe,scale,roads,nativeFootings,civilFootings,civilAllowance,before,after,water,sourceWater,protectedVolumes,.05f*scale,true);
                    pieces.Add(new Piece{id=recipe.id+"_beam_"+pieces.Count,kind=edge.fill?"fillToeBeam":"toeBeam",component=parent.component,toeParentPanel=edge.parent,toeBeamIndex=beamIndex,beforeTriangleId=-1,afterTriangleId=-1,face=Points(v.Take(3)),vertices=Points(v)});coveredToe+=ProjectedCoverageArea(v.Take(3).ToArray());
                }
            }
            // Recompute after deepening: component labels describe actual final solids.
            var finalRoots=ConnectedPrisms(pieces.ToArray());for(int i=0;i<pieces.Count;i++)pieces[i].component=recipe.id+"_component_"+finalRoots[i];
            var result=new MeshData{schema=Schema,id=recipe.id,ownerZoneId=p.zoneId,sourceGroundHash=binding.sourceGroundHash,sourceProfileHash=binding.sourceProfileHash,beforeMeshHash=before.hash,afterMeshHash=after.hash,recipeHash=RecipeHash(recipe),sourceRouteIds=recipe.sourceRouteIds.ToArray(),trafficHash=VolumesHash(actualFourVehicleSweeps),bearingsHash=VolumesHash(actualNativeBearings),beforeCaptureSHA256=binding.beforeCaptureSHA256,afterCaptureSHA256=binding.afterCaptureSHA256,trafficCaptureSHA256=binding.trafficCaptureSHA256,bearingsCaptureSHA256=binding.bearingsCaptureSHA256,pieces=pieces.ToArray(),toeBeams=beams.Count>0?beams.ToArray():null,surfaceDressing=dressing.Count>0?dressing.ToArray():null,surfaceDressingArea=dressingArea,requiredCutArea=requiredCut,coveredCutArea=coveredCut,requiredToeArea=requiredToe,coveredToeArea=coveredToe,requiredFillArea=requiredFill,coveredFillArea=coveredFill};
            result.actualWaterMeshHash=binding.actualWaterMeshHash;result.sourceWaterMeshHash=MeshHash(sourceWaterVertices,sourceWaterIndices);CompleteBearingComponents(recipe,scale,result,before,after,water,sourceWater,roads,nativeFootings,civilFootings,civilAllowance,protectedVolumes);result.geometryHash=GeometryHash(result);foreach(var piece in result.pieces)if(piece.kind!="toeBeam"&&piece.kind!="fillToeBeam")Original(piece.sourceBefore,before.vertices,before.indices,piece.beforeTriangleId);
            ValidateProduced(p,recipe,result,before.vertices,before.indices,after.vertices,after.indices,before.hash);return result;
        }

        // Copies only authenticated delivery fields; never clones the large editor audit graph.
        public static MeshData CompactDeliveryHeader(MeshData data,string renderMeshHash)
        {
            Require(data!=null&&data.pieces!=null&&Digest(renderMeshHash),"missing trusted audit/render identity");
            var m=new MeshData{schema=data.schema,id=data.id,ownerZoneId=data.ownerZoneId,sourceGroundHash=data.sourceGroundHash,sourceProfileHash=data.sourceProfileHash,recipeHash=data.recipeHash,beforeMeshHash=data.beforeMeshHash,afterMeshHash=data.afterMeshHash,trafficHash=data.trafficHash,bearingsHash=data.bearingsHash,geometryHash=data.geometryHash,beforeCaptureSHA256=data.beforeCaptureSHA256,afterCaptureSHA256=data.afterCaptureSHA256,trafficCaptureSHA256=data.trafficCaptureSHA256,bearingsCaptureSHA256=data.bearingsCaptureSHA256,sourceWaterMeshHash=data.sourceWaterMeshHash,actualWaterMeshHash=data.actualWaterMeshHash,sourceRouteIds=data.sourceRouteIds?.ToArray(),requiredCutArea=data.requiredCutArea,coveredCutArea=data.coveredCutArea,requiredToeArea=data.requiredToeArea,coveredToeArea=data.coveredToeArea,requiredFillArea=data.requiredFillArea,coveredFillArea=data.coveredFillArea,surfaceDressingArea=data.surfaceDressingArea,deliverySchema=BakedDeliverySchema,renderMeshHash=renderMeshHash,bakedPieceCount=data.pieces.Length,pieces=null,surfaceDressing=null};
            m.compactHeaderHash=CompactHeaderHash(m);return m;
        }
        private static Mesh AuditRenderMesh(MeshData data)
        {
            Require(data?.pieces!=null,"missing complete independently checked audit");
            var vertices=new List<Vector3>();var indices=new List<int>();foreach(var p in data.pieces){int start=vertices.Count;vertices.AddRange(p.vertices.Select(v=>v.Vector));foreach(int i in Faces)indices.Add(start+i);}
            var mesh=new Mesh{name="SolvedDryRoadRetaining_"+data.id,indexFormat=UnityEngine.Rendering.IndexFormat.UInt32};mesh.SetVertices(vertices);mesh.SetTriangles(indices,0);mesh.RecalculateNormals();mesh.RecalculateBounds();return mesh;
        }

        // Receipt authority exists only inside one successful producer invocation.
        private sealed class ProducedInputFields : Newtonsoft.Json.Serialization.DefaultContractResolver
        {
            protected override IList<Newtonsoft.Json.Serialization.JsonProperty> CreateProperties(Type type,Newtonsoft.Json.MemberSerialization mode)
            {
                return base.CreateProperties(type,Newtonsoft.Json.MemberSerialization.Fields).Where(property=>
                {
                    var field=type.GetField(property.UnderlyingName,System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.Public);
                    return field!=null&&!field.IsNotSerialized&&!(type==typeof(RoaSectorSurface.Profile)&&field.Name=="solvedDryRoadRetainingMeshes");
                }).ToList();
            }
        }
        private static string ProducedInputHash(object value)
        {
            using(var digest=System.Security.Cryptography.SHA256.Create())
            {
                using(var hashing=new System.Security.Cryptography.CryptoStream(System.IO.Stream.Null,digest,System.Security.Cryptography.CryptoStreamMode.Write))
                using(var text=new System.IO.StreamWriter(hashing,new System.Text.UTF8Encoding(false),65536))
                using(var json=new Newtonsoft.Json.JsonTextWriter(text))
                {
                    var serializer=Newtonsoft.Json.JsonSerializer.CreateDefault();serializer.ContractResolver=new ProducedInputFields();serializer.Serialize(json,value);
                }
                return BitConverter.ToString(digest.Hash).Replace("-","").ToLowerInvariant();
            }
        }
        private static string ProducedContextHash(RoaSectorSurface.Profile p,Recipe recipe,Mesh before,Mesh after,Mesh water,ConvexVolume[] traffic,ConvexVolume[] bearings,NativeBinding binding,string capture)
        {
            return Hash(writer=>
            {
                Text(writer,"sameInvocationProducedGeometry.v1");Text(writer,ProducedInputHash(p));Text(writer,ProducedInputHash(recipe));Text(writer,RecipeHash(recipe));
                Text(writer,MeshHash(before.vertices,before.triangles));Text(writer,MeshHash(after.vertices,after.triangles));Text(writer,MeshHash(water.vertices,water.triangles));
                Text(writer,MeshHash((p.waterVertices??Array.Empty<RoaSectorSurface.Point>()).Select(q=>q.Vector).ToArray(),p.waterIndices??Array.Empty<int>()));
                Text(writer,VolumesHash(traffic));Text(writer,VolumesHash(bearings));Text(writer,ProducedInputHash(binding));Text(writer,capture);
            });
        }
        public sealed class ProducedGeometryReceipt
        {
            private readonly MeshData data;private readonly string geometryHash,contextHash;private bool consumed;
            private ProducedGeometryReceipt(MeshData value,string context){data=value;geometryHash=value.geometryHash;contextHash=context;}
            public MeshData Data=>data;
            public static ProducedGeometryReceipt Build(RoaSectorSurface.Profile p,Recipe recipe,Mesh before,Mesh after,Mesh water,ConvexVolume[] traffic,ConvexVolume[] bearings,NativeBinding binding,string capture)
            {
                Require(Digest(capture),"missing same-invocation capture identity");Volumes(traffic);Volumes(bearings);string context=ProducedContextHash(p,recipe,before,after,water,traffic,bearings,binding,capture);
                var built=BuildData(p,recipe,before,after,water,traffic,bearings,binding);
                Require(context==ProducedContextHash(p,recipe,before,after,water,traffic,bearings,binding,capture),"producer inputs changed during construction");
                return new ProducedGeometryReceipt(built,context);
            }
            public ResourceBinding Publish(RoaSectorSurface.Profile p,Recipe recipe,MeshData candidate,Mesh before,Mesh after,Mesh water,ConvexVolume[] traffic,ConvexVolume[] bearings,NativeBinding binding,string capture,string auditFile,string auditSHA256)
            {
                Require(!consumed&&ReferenceEquals(candidate,data)&&candidate.geometryHash==geometryHash&&GeometryHash(candidate)==geometryHash,"same-invocation receipt does not authorize this candidate");
                Require(contextHash==ProducedContextHash(p,recipe,before,after,water,traffic,bearings,binding,capture),"same-invocation producer context changed");consumed=true;
                MeshData roundtrip;
                using(var stream=new System.IO.FileStream(auditFile,System.IO.FileMode.Open,System.IO.FileAccess.Read,System.IO.FileShare.Read))
                {
                    using(var digest=System.Security.Cryptography.SHA256.Create())Require(Digest(auditSHA256)&&BitConverter.ToString(digest.ComputeHash(stream)).Replace("-","").ToLowerInvariant()==auditSHA256,"serialized producer audit changed");
                    stream.Position=0;using(var text=new System.IO.StreamReader(stream,new System.Text.UTF8Encoding(false),true,65536,true))using(var json=new Newtonsoft.Json.JsonTextReader(text))
                    {roundtrip=Newtonsoft.Json.JsonSerializer.CreateDefault().Deserialize<MeshData>(json);Require(!json.Read(),"trailing serialized producer audit data");}
                }
                Require(roundtrip!=null&&roundtrip.geometryHash==geometryHash&&GeometryHash(roundtrip)==geometryHash,"producer serialization roundtrip changed full geometry");
                // The unchanged publication path independently validates the read-back graph
                // through Runtime.Validate, then persisted Before/render/index/compact assets.
                return PublishAcceptedResources(p,recipe,roundtrip,before,after,water,traffic,bearings,binding,capture,AcceptExpected(roundtrip));
            }
        }

        public static AcceptedGeometry Verify(RoaSectorSurface.Profile p,Recipe recipe,MeshData candidate,Mesh before,Mesh after,Mesh water,ConvexVolume[] traffic,ConvexVolume[] bearings,NativeBinding binding)
        {
            var expected=BuildData(p,recipe,before,after,water,traffic,bearings,binding);
            Require(candidate!=null&&candidate.geometryHash==GeometryHash(candidate)&&candidate.geometryHash==expected.geometryHash,"independent exact producer replay rejected derived bytes/coverage");
            return AcceptExpected(expected);
        }
        private static AcceptedGeometry AcceptExpected(MeshData expected)
        {
            var a=new AcceptedGeometry{schema=AcceptanceSchema,id=expected.id,ownerZoneId=expected.ownerZoneId,acceptedGeometryHash=expected.geometryHash,sourceGroundHash=expected.sourceGroundHash,sourceProfileHash=expected.sourceProfileHash,recipeHash=expected.recipeHash,beforeMeshHash=expected.beforeMeshHash,afterMeshHash=expected.afterMeshHash,actualWaterMeshHash=expected.actualWaterMeshHash,sourceWaterMeshHash=expected.sourceWaterMeshHash,trafficHash=expected.trafficHash,bearingsHash=expected.bearingsHash,beforeCaptureSHA256=expected.beforeCaptureSHA256,afterCaptureSHA256=expected.afterCaptureSHA256,trafficCaptureSHA256=expected.trafficCaptureSHA256,bearingsCaptureSHA256=expected.bearingsCaptureSHA256};
            // Reconstruct the accepted render asset from the independent EXPECTED audit.
            var render=AuditRenderMesh(expected);try{a.acceptedRenderMeshHash=RenderMeshHash(render);a.acceptedPieceCount=expected.pieces.Length;a.acceptedCompactHeaderHash=CompactDeliveryHeader(expected,a.acceptedRenderMeshHash).compactHeaderHash;}finally{UnityEngine.Object.DestroyImmediate(render);}
            a.acceptanceHash=AcceptanceHash(a);return a;
        }
        public static AcceptanceManifest VerifyAndSave(RoaSectorSurface.Profile p,Recipe recipe,MeshData candidate,Mesh before,Mesh after,Mesh water,ConvexVolume[] traffic,ConvexVolume[] bearings,NativeBinding binding,string immutableNativeCaptureManifestSHA256,string newAssetPath)
        {
            var accepted=Verify(p,recipe,candidate,before,after,water,traffic,bearings,binding);return SaveAccepted(accepted,immutableNativeCaptureManifestSHA256,newAssetPath);
        }
        private static AcceptanceManifest SaveAccepted(AcceptedGeometry accepted,string immutableNativeCaptureManifestSHA256,string newAssetPath)
        {
            Require(accepted!=null&&accepted.acceptanceHash==AcceptanceHash(accepted),"missing independently checked acceptance");
            Require(Digest(immutableNativeCaptureManifestSHA256)&&newAssetPath!=null&&newAssetPath.StartsWith("Assets/Resources/RealmOfAshes/DryRoadCutAcceptance/",StringComparison.Ordinal)&&newAssetPath.EndsWith(".json",StringComparison.Ordinal)&&!newAssetPath.Contains("..")&&!newAssetPath.Contains('\\'),"invalid independent native acceptance destination");
            Require(AssetDatabase.LoadMainAssetAtPath(newAssetPath)==null&&!System.IO.File.Exists(newAssetPath),"acceptance asset already exists; old evidence must remain immutable");
            var manifest=new AcceptanceManifest{nativeCaptureManifestSHA256=immutableNativeCaptureManifestSHA256,entries=new[]{accepted}};
            System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(newAssetPath));
            // CreateNew rejects races and preserves every earlier accepted receipt.
            using(var stream=new System.IO.FileStream(newAssetPath,System.IO.FileMode.CreateNew,System.IO.FileAccess.Write))using(var writer=new System.IO.StreamWriter(stream))writer.Write(JsonUtility.ToJson(manifest,true));
            AssetDatabase.ImportAsset(newAssetPath,ImportAssetOptions.ForceSynchronousImport);var asset=AssetDatabase.LoadAssetAtPath<TextAsset>(newAssetPath);Require(asset!=null,"native acceptance text did not import");var saved=JsonUtility.FromJson<AcceptanceManifest>(asset.text);Require(saved?.entries?.Length==1&&saved.entries[0].acceptanceHash==accepted.acceptanceHash,"native acceptance asset did not persist");return saved;
        }
        public static ResourceBinding PublishVerifiedResources(RoaSectorSurface.Profile p,Recipe recipe,MeshData data,Mesh before,Mesh after,Mesh water,ConvexVolume[] traffic,ConvexVolume[] bearings,NativeBinding binding,string nativeCaptureManifestSHA256)
        {
            Require(Digest(nativeCaptureManifestSHA256),"missing immutable native capture manifest");
            // Arbitrary candidates retain the original full producer replay.
            var accepted=Verify(p,recipe,data,before,after,water,traffic,bearings,binding);
            return PublishAcceptedResources(p,recipe,data,before,after,water,traffic,bearings,binding,nativeCaptureManifestSHA256,accepted);
        }
        private static ResourceBinding PublishAcceptedResources(RoaSectorSurface.Profile p,Recipe recipe,MeshData data,Mesh before,Mesh after,Mesh water,ConvexVolume[] traffic,ConvexVolume[] bearings,NativeBinding binding,string nativeCaptureManifestSHA256,AcceptedGeometry accepted)
        {
            Require(Digest(nativeCaptureManifestSHA256)&&accepted!=null&&accepted.acceptanceHash==AcceptanceHash(accepted),"missing verified publication context");
            string beforeKey=BeforeResourceKey(p,data.beforeMeshHash),acceptanceKey=AcceptanceResourceKey(p,accepted.acceptedCompactHeaderHash),indexKey=BindingResourceKey(p),renderKey=RenderResourceKey(p,accepted.acceptedRenderMeshHash);
            string renderPath="Assets/Resources/"+renderKey+".asset";var savedRender=AssetDatabase.LoadAssetAtPath<Mesh>(renderPath);var render=AuditRenderMesh(data);
            try
            {
                Require(RenderMeshHash(render)==accepted.acceptedRenderMeshHash,"candidate render differs from independent EXPECTED replay");
                if(savedRender==null){Require(!System.IO.File.Exists(renderPath),"unimported render asset already exists");System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(renderPath));AssetDatabase.CreateAsset(render,renderPath);AssetDatabase.SaveAssets();savedRender=AssetDatabase.LoadAssetAtPath<Mesh>(renderPath);}
                Require(savedRender!=null&&RenderMeshHash(savedRender)==accepted.acceptedRenderMeshHash,"persisted render asset differs from independent acceptance");
            }
            finally{if(render!=null&&!AssetDatabase.Contains(render))UnityEngine.Object.DestroyImmediate(render);}
            string beforePath="Assets/Resources/"+beforeKey+".asset",acceptancePath="Assets/Resources/"+acceptanceKey+".json",indexPath="Assets/Resources/"+indexKey+".json";
            var savedBefore=AssetDatabase.LoadAssetAtPath<Mesh>(beforePath);
            if(savedBefore==null)
            {
                Require(!System.IO.File.Exists(beforePath),"unimported BEFORE asset already exists");System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(beforePath));
                var copy=UnityEngine.Object.Instantiate(before);copy.name="DryRoadImmutableBefore_"+p.zoneId;AssetDatabase.CreateAsset(copy,beforePath);AssetDatabase.SaveAssets();savedBefore=AssetDatabase.LoadAssetAtPath<Mesh>(beforePath);
            }
            Require(savedBefore!=null&&MeshHash(savedBefore.vertices,savedBefore.triangles)==data.beforeMeshHash,"saved BEFORE asset differs from native export");
            AcceptanceManifest manifest;var existing=AssetDatabase.LoadAssetAtPath<TextAsset>(acceptancePath);
            if(existing==null)manifest=SaveAccepted(accepted,nativeCaptureManifestSHA256,acceptancePath);
            else
            {
                manifest=JsonUtility.FromJson<AcceptanceManifest>(existing.text);Require(manifest!=null&&manifest.nativeCaptureManifestSHA256==nativeCaptureManifestSHA256&&manifest.entries?.Length==1&&manifest.entries[0].acceptanceHash==accepted.acceptanceHash,"existing accepted receipt belongs to a different native epoch");
            }
            var text=AssetDatabase.LoadAssetAtPath<TextAsset>(acceptancePath);Require(text!=null,"acceptance resource missing after publish");
            var index=new ResourceBinding{schema=ResourceBindingSchema,ownerZoneId=p.zoneId,recipeId=recipe.id,sourceGroundHash=p.groundLattice.geometryHash,sourceProfileHash=p.groundLattice.profileGeometryHash,sourceCodeHash=p.groundLattice.codeHash,acceptedGeometryHash=data.geometryHash,beforeMeshHash=data.beforeMeshHash,beforeResourceKey=beforeKey,acceptanceResourceKey=acceptanceKey,acceptanceSHA256=BytesHash(text.bytes),nativeCaptureManifestSHA256=nativeCaptureManifestSHA256,renderMeshHash=accepted.acceptedRenderMeshHash,renderResourceKey=renderKey,bakedPieceCount=accepted.acceptedPieceCount};
            string json=JsonUtility.ToJson(index,true);var previous=AssetDatabase.LoadAssetAtPath<TextAsset>(indexPath);
            if(previous!=null)Require(previous.text==json,"native resource index already exists with different evidence");
            else
            {
                Require(!System.IO.File.Exists(indexPath),"unimported native resource index already exists");System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(indexPath));using(var stream=new System.IO.FileStream(indexPath,System.IO.FileMode.CreateNew,System.IO.FileAccess.Write))using(var writer=new System.IO.StreamWriter(stream))writer.Write(json);AssetDatabase.ImportAsset(indexPath,ImportAssetOptions.ForceSynchronousImport);
            }
            var reloaded=AssetDatabase.LoadAssetAtPath<TextAsset>(indexPath);Require(reloaded!=null&&reloaded.text==json,"native resource index did not persist");
            Validate(p,recipe,data,before.vertices,before.triangles,after.vertices,after.triangles,manifest);ValidateBaked(p,recipe,CompactDeliveryHeader(data,accepted.acceptedRenderMeshHash),before.vertices,before.triangles,after.vertices,after.triangles,manifest,savedRender);return index;
        }
    }
}
#endif
