using System;
using System.Collections.Generic;
using System.Linq;
using RealmOfAshes.World;
using UnityEngine;
using UnityEngine.Rendering;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Drapes road ribbons onto the exact triangles of each overview LOD.</summary>
    internal static class RoaWorldSurfaceRoads
    {
        internal static int LastQuantizedVertices {get;private set;}
        internal static float LastMaximumQuantizationMetres {get;private set;}
        public static Mesh Build(RoaSectorSurface.Profile p,Mesh ground)=>Build(p,ground,false,p.physicalEarthworkRoads!=null);
        public static Mesh BuildBoundaryCaps(RoaSectorSurface.Profile p,Mesh ground)=>Build(p,ground,true);
        public static Mesh BuildConnected(RoaSectorSurface.Profile p,Mesh ground)=>Build(p,ground,false,true);
        // Prepared dam supports overlap in XZ: native soil can lie underneath
        // concrete. Keep each clipped patch on its actual parent face, rather
        // than lifting a soil vertex onto another overlapping concrete face.
        public static Mesh BuildPreparedFaces(RoaSectorSurface.Profile p,Mesh ground,bool connected)
            =>Build(p,ground,false,connected||p.physicalEarthworkRoads!=null,true);
        private static Mesh Build(RoaSectorSurface.Profile p,Mesh ground,bool boundaryOnly,bool connected=false,bool parentFaceHeights=false)
        {
            LastQuantizedVertices=0;LastMaximumQuantizationMetres=0;
            var roads=RoaRoadPresentation.Routes(p);
            connected|=!ReferenceEquals(roads,p.roads)&&!roads.Any(RoaRoadPresentation.HasVariableWidth);
            var output=new List<Vector3>();var indices=new List<int>();
            var vertexIds=new Dictionary<Vector3,int>();var triangles=new HashSet<(int,int,int)>();
            const float step=16;
            int columns=Mathf.CeilToInt(p.width/step),rows=Mathf.CeilToInt(p.depth/step);
            Vector3[] surface=ground.vertices;int[] groundIndices=ground.triangles;
            var heightSampler=new RoaMeshSurfaceHeight(ground);
            var buckets=new Dictionary<int,List<int>>();
            int X(float x)=>Mathf.Clamp(Mathf.FloorToInt((x+p.width/2)/step),0,columns-1);
            int Z(float z)=>Mathf.Clamp(Mathf.FloorToInt((z+p.depth/2)/step),0,rows-1);
            for(int i=0;i<groundIndices.Length;i+=3)
            {
                Vector3 a=surface[groundIndices[i]],b=surface[groundIndices[i+1]],c=surface[groundIndices[i+2]];
                for(int z=Z(Mathf.Min(a.z,b.z,c.z));z<=Z(Mathf.Max(a.z,b.z,c.z));z++)
                for(int x=X(Mathf.Min(a.x,b.x,c.x));x<=X(Mathf.Max(a.x,b.x,c.x));x++)
                {
                    int key=z*columns+x;if(!buckets.TryGetValue(key,out var list))buckets[key]=list=new List<int>();list.Add(i);
                }
            }
            foreach(var road in roads.Where(r=>!r.blocked && r.type!="pipeline" && r.type!="railway"))
            {
                var points=road.points?.Length>1?road.points:new[]{road.a,road.b};
                if(!boundaryOnly){
                for(int i=1;i<points.Length;i++)
                {
                    Vector2 a=new Vector2(points[i-1].x,points[i-1].z),b=new Vector2(points[i].x,points[i].z);
                    if(Vector2.Distance(a,b)<.001f)continue;
                    if(connected&&CoveredByWider(road,a,b))continue;
                    Vector2 direction=(b-a).normalized,normal=new Vector2(-direction.y,direction.x);
                    Vector2 n0=normal*RoaRoadPresentation.HalfWidthAt(road,i-1),n1=normal*RoaRoadPresentation.HalfWidthAt(road,i);
                    var ribbon=new List<Vector2>{a-n0,a+n0,b+n1,b-n1};
                    Clip(ribbon);
                }
                // Butt-ended strips leave an uncovered outside wedge at bends.
                // A bevel fills only that wedge, without a disk at every dense
                // control point or any change to the walkable terrain.
                for(int i=1;i+1<points.Length;i++)
                {
                    var a=new Vector2(points[i-1].x,points[i-1].z);var b=new Vector2(points[i].x,points[i].z);var c=new Vector2(points[i+1].x,points[i+1].z);
                    Vector2 before=(b-a).normalized,after=(c-b).normalized;float bend=Cross(before,after);
                    if(Mathf.Abs(bend)<.000001f)continue;
                    float side=bend>0?-1:1;
                    float width=RoaRoadPresentation.HalfWidthAt(road,i);
                    var n0=new Vector2(-before.y,before.x)*width*side;var n1=new Vector2(-after.y,after.x)*width*side;
                    Clip(new List<Vector2>{b,b+n0,b+n1});
                }
                }
                if(points.Length>1)
                {
                    EndCap(points[0],points[1],RoaRoadPresentation.HalfWidthAt(road,0));
                    EndCap(points[points.Length-1],points[points.Length-2],RoaRoadPresentation.HalfWidthAt(road,points.Length-1));
                }
                void EndCap(RoaSectorSurface.Point at,RoaSectorSurface.Point previous,float width)
                {
                    var e=new Vector2(at.x,at.z);var d=(e-new Vector2(previous.x,previous.z)).normalized;
                    var n=new Vector2(-d.y,d.x)*width;
                    foreach(bool xAxis in new[]{true,false})foreach(float sign in new[]{-1f,1f})
                    {
                        float edge=sign*(xAxis?p.width:p.depth)*.5f,coordinate=xAxis?e.x:e.y,along=xAxis?d.x:d.y;
                        if(Mathf.Abs(coordinate-edge)>.0001f||along*sign<=.00001f)continue;
                        float across=xAxis?n.x:n.y;if(Mathf.Abs(across)<.00001f)continue;
                        var q=e+n*(across*sign>0?-1:1);float t=(edge-(xAxis?q.x:q.y))/along;
                        if(float.IsNaN(t)||float.IsInfinity(t)||t<=0||(xAxis?q.x:q.y)*sign>edge*sign)continue;
                        if(t>width)
                        {
                            // A grazing tangent may intersect the boundary
                            // hundreds of metres away. Use a conventional
                            // square cap, at most one half-width beyond the end.
                            Clip(new List<Vector2>{e+n,e-n,e-n+d*width,e+n+d*width});continue;
                        }
                        var end=q+d*t;if(xAxis)end.x=edge;else end.y=edge;
                        // Only the missing inside half of an oblique butt cap.
                        // Ground clipping keeps the patch within this sector.
                        Clip(new List<Vector2>{e,q,end});
                    }
                }
            }
            if(connected&&!boundaryOnly)
            {
                var ends=new Dictionary<Vector2,Dictionary<Vector2,float>>();
                foreach(var r in roads.Where(r=>!r.blocked&&(r.type=="road"||r.type=="track")))
                {
                    var ps=r.points?.Length>1?r.points:new[]{r.a,r.b};
                    foreach(bool reverse in new[]{false,true})
                    {
                        var q=reverse?ps[ps.Length-1]:ps[0];var next=reverse?ps[ps.Length-2]:ps[1];var at=new Vector2(q.x,q.z);var d=(new Vector2(next.x,next.z)-at).normalized;if(d.sqrMagnitude==0)continue;
                        float endpointWidth=RoaRoadPresentation.HalfWidthAt(r,reverse?ps.Length-1:0);
                        if(!ends.TryGetValue(at,out var branches))ends[at]=branches=new Dictionary<Vector2,float>();
                        if(!branches.TryGetValue(d,out float width)||width<endpointWidth)branches[d]=endpointWidth;
                    }
                }
                foreach(var pair in ends.Where(e=>e.Value.Count>=2))
                {
                    // Coincident operating/service routes share one physical mouth.
                    // Collapse the narrower branch before making its float hull.
                    var sorted=pair.Value.SelectMany(b=>{var n=new Vector2(-b.Key.y,b.Key.x)*b.Value;return new[]{pair.Key+n,pair.Key-n};}).Distinct().OrderBy(v=>v.x).ThenBy(v=>v.y).ToArray();if(sorted.Length<3)continue;var hull=new List<Vector2>();
                    foreach(var v in sorted){while(hull.Count>=2&&Cross(hull[hull.Count-1]-hull[hull.Count-2],v-hull[hull.Count-1])<=0)hull.RemoveAt(hull.Count-1);hull.Add(v);}int lower=hull.Count;
                    foreach(var v in sorted.Reverse().Skip(1)){while(hull.Count>lower&&Cross(hull[hull.Count-1]-hull[hull.Count-2],v-hull[hull.Count-1])<=0)hull.RemoveAt(hull.Count-1);hull.Add(v);}if(hull.Count>0)hull.RemoveAt(hull.Count-1);if(hull.Count>=3)Clip(hull);
                }
            }
            var mesh=new Mesh {name="WorldSectorRoads_"+p.zoneId,indexFormat=IndexFormat.UInt32};
            mesh.vertices=output.ToArray();mesh.triangles=indices.ToArray();mesh.RecalculateNormals();mesh.RecalculateBounds();return mesh;
            bool CoveredByWider(RoaSectorSurface.Route current,Vector2 a,Vector2 b)
            {
                if(RoaRoadPresentation.HasVariableWidth(current))return false;
                var direction=b-a;float length=direction.magnitude;direction/=length;var intervals=new List<Vector2>();
                foreach(var other in roads.Where(r=>r!=current&&!r.blocked&&(r.type=="road"||r.type=="track")&&r.halfWidth>current.halfWidth))
                {
                    if(RoaRoadPresentation.HasVariableWidth(other))continue;
                    var ps=other.points?.Length>1?other.points:new[]{other.a,other.b};
                    for(int i=1;i<ps.Length;i++)
                    {
                        var x=new Vector2(ps[i-1].x,ps[i-1].z);var y=new Vector2(ps[i].x,ps[i].z);var d=y-x;if(d.sqrMagnitude<.000001f||Mathf.Abs(Cross(direction,d.normalized))>.00001f)continue;
                        if(Mathf.Abs(Cross(x-a,direction))>other.halfWidth-current.halfWidth-.001f)continue;float u=Vector2.Dot(x-a,direction),v=Vector2.Dot(y-a,direction);intervals.Add(new Vector2(Mathf.Min(u,v),Mathf.Max(u,v)));
                    }
                }
                float end=0;foreach(var span in intervals.OrderBy(v=>v.x)){if(span.x>end+.0001f)break;end=Mathf.Max(end,span.y);if(end>=length-.0001f)return true;}return false;
            }
            void Clip(List<Vector2> ribbon)
            {
                int minX=X(ribbon.Min(v=>v.x)),maxX=X(ribbon.Max(v=>v.x)),minZ=Z(ribbon.Min(v=>v.y)),maxZ=Z(ribbon.Max(v=>v.y));
                var candidates=new HashSet<int>();
                for(int z=minZ;z<=maxZ;z++)for(int x=minX;x<=maxX;x++)
                    if(buckets.TryGetValue(z*columns+x,out var list))foreach(int index in list)candidates.Add(index);
                foreach(int index in candidates.OrderBy(k=>k))AddTriangle(ribbon,surface[groundIndices[index]],surface[groundIndices[index+1]],surface[groundIndices[index+2]]);
            }
            void AddTriangle(List<Vector2> ribbon,Vector3 a,Vector3 b,Vector3 c)
            {
                var polygon=new List<Vector2>(ribbon);Vector2[] triangle={new Vector2(a.x,a.z),new Vector2(b.x,b.z),new Vector2(c.x,c.z)};
                double orientation=Turn(triangle[0],triangle[1],triangle[2]);
                if(orientation==0)return;
                // Finite concrete cuts can leave Float32 slivers narrower than
                // a tenth of a millimetre. They cannot carry a visible ribbon;
                // clipping onto them rounds its vertices outside both faces.
                double longest=Math.Sqrt(Math.Max((triangle[1]-triangle[0]).sqrMagnitude,
                    Math.Max((triangle[2]-triangle[1]).sqrMagnitude,(triangle[0]-triangle[2]).sqrMagnitude)));
                if(longest>0&&Math.Abs(orientation)/longest<.0001)return;
                for(int edge=0;edge<3 && polygon.Count>0;edge++)
                {
                    var result=new List<Vector2>();Vector2 start=triangle[edge],end=triangle[(edge+1)%3];
                    double Distance(Vector2 point)=>Turn(start,end,point)*Math.Sign(orientation);
                    for(int k=0;k<polygon.Count;k++)
                    {
                        Vector2 first=polygon[k],second=polygon[(k+1)%polygon.Count];double df=Distance(first),ds=Distance(second);
                        if(df>=0)result.Add(first);
                        if((df<0)!=(ds<0))
                        {
                            double t=df/(df-ds);
                            result.Add(new Vector2((float)((double)first.x+((double)second.x-first.x)*t),
                                (float)((double)first.y+((double)second.y-first.y)*t)));
                        }
                    }
                    polygon=result;
                }
                if(polygon.Count<3)return;
                var face=new List<int>();
                foreach(Vector2 point in polygon)
                {
                    // Clipping stores Float32 XZ; a rounded point can cross a
                    // thin face edge. Drape onto the face containing that final point.
                    var stored=point;bool supported=heightSampler.TryHeight(stored.x,stored.y,out float groundHeight);
                    if(!supported&&connected)
                    {
                        // The double clip proves parent-face provenance. Float32
                        // storage can round out of an open cut by one coordinate ULP.
                        // Quantize inward on that SAME face, at most 0.075 mm;
                        // never extend the height sampler across a concrete cut.
                        bool onParent=true;for(int edge=0;edge<3;edge++){var u=triangle[edge];var v=triangle[(edge+1)%3];double length=Vector2.Distance(u,v);if(length>0&&Turn(u,v,point)*Math.Sign(orientation)/length<-.00002)onParent=false;}
                        if(onParent)for(int attempt=1;attempt<=3&&!supported;attempt++)
                        {
                            var candidate=Vector2.MoveTowards(point,(triangle[0]+triangle[1]+triangle[2])/3,.000025f*attempt);
                            supported=heightSampler.TryHeight(candidate.x,candidate.y,out groundHeight);
                            if(supported){stored=candidate;LastQuantizedVertices++;LastMaximumQuantizationMetres=Mathf.Max(LastMaximumQuantizationMetres,Vector2.Distance(point,stored));}
                        }
                    }
                    if(!supported)
                        throw new InvalidOperationException("Overview road outside saved ground "+p.zoneId+" point="+point.ToString("R")+" triangle="+a.ToString("R")+"/"+b.ToString("R")+"/"+c.ToString("R")+" orientation="+orientation.ToString("R"));
                    if(parentFaceHeights)
                    {
                        double u=Turn(triangle[1],triangle[2],stored)/orientation;
                        double v=Turn(triangle[2],triangle[0],stored)/orientation;
                        groundHeight=(float)(u*a.y+v*b.y+(1-u-v)*c.y);
                    }
                    float height=groundHeight+.035f*p.gain/160;
                    var vertex=new Vector3(stored.x,height,stored.y);
                    if(!vertexIds.TryGetValue(vertex,out int index)){index=output.Count;output.Add(vertex);vertexIds.Add(vertex,index);}face.Add(index);
                }
                for(int k=1;k+1<polygon.Count;k++)
                {
                    float area=Cross(polygon[k]-polygon[0],polygon[k+1]-polygon[0]);if(area==0)continue;
                    int aId=face[0],bId=face[area>0?k+1:k],cId=face[area>0?k:k+1];
                    var sorted=new[]{aId,bId,cId};Array.Sort(sorted);
                    if(triangles.Add((sorted[0],sorted[1],sorted[2]))){indices.Add(aId);indices.Add(bId);indices.Add(cId);}
                }
            }
        }
        private static float Cross(Vector2 a,Vector2 b)=>a.x*b.y-a.y*b.x;
        private static double Turn(Vector2 a,Vector2 b,Vector2 c)=>
            ((double)b.x-a.x)*((double)c.y-a.y)-((double)b.y-a.y)*((double)c.x-a.x);
    }
}
