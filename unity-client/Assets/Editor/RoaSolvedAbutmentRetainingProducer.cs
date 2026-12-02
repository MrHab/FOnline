using System;
using System.Collections.Generic;
using System.Linq;
using RealmOfAshes.World;
using UnityEngine;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Produces concrete only after the actual native ground mesh exists.</summary>
    public static class RoaSolvedAbutmentRetainingProducer
    {
        private static readonly int[] Faces={0,1,2,3,5,4,0,3,4,0,4,1,1,4,5,1,5,2,2,5,3,2,3,0};
        public static RoaSolvedAbutmentRetaining.MeshData[] BuildData(RoaSectorSurface.Profile profile,
            RoaSectorSurface.Route bridge,Mesh finalNativeGround,Func<float,float,float> beforeGround)
        {
            if(profile==null||bridge==null||finalNativeGround==null||beforeGround==null||!profile.hasGroundLattice||profile.groundLattice==null)
                throw new InvalidOperationException("Dry retaining producer needs final indexed native ground and its before surface");
            var foundation=(profile.foundations??Array.Empty<RoaSectorSurface.Foundation>()).SingleOrDefault(f=>!f.foreign&&f.id==bridge.id+"_abutment");
            if(foundation==null)throw new InvalidOperationException("Dry retaining producer has no actual owner footing "+bridge.id);
            var cut=(profile.foundations??Array.Empty<RoaSectorSurface.Foundation>()).SingleOrDefault(f=>!f.foreign&&f.id==bridge.id+"_drycut");
            var route=bridge.points?.Length>1?bridge.points:new[]{bridge.a,bridge.b};
            string end=Vector2.Distance(new Vector2(foundation.x,foundation.z),new Vector2(route[0].x,route[0].z))<.01f?"a":"b";
            if(Vector2.Distance(new Vector2(foundation.x,foundation.z),new Vector2(route[end=="a"?0:route.Length-1].x,route[end=="a"?0:route.Length-1].z))>.01f)
                throw new InvalidOperationException("Dry retaining owner footing is not a true bridge end");
            float scale=profile.gain/160,cell=profile.width/(profile.terrainSegments==256?256:128);
            var seats=new List<RoaSectorSurface.Point>();var walls=new List<RoaSectorSurface.Point>();var seatIds=new List<int>();var wallIds=new List<int>();
            Vector3[] vertices=finalNativeGround.vertices;int[] indices=finalNativeGround.triangles;
            var ground=new RoaMeshSurfaceHeight(finalNativeGround);
            for(int i=0;i<indices.Length;i+=3)
            {
                Vector3 a=vertices[indices[i]],b=vertices[indices[i+1]],c=vertices[indices[i+2]];
                Vector3 cross=Vector3.Cross(b-a,c-a);if(cross.sqrMagnitude<1e-12f)continue;
                if(cross.y<0){Vector3 swap=b;b=c;c=swap;cross=-cross;}
                if(cross.y<=0)continue;Vector3 centre=(a+b+c)/3;Vector3[] triangle={a,b,c};
                bool core=triangle.All(q=>Distance(foundation,q.x,q.z)<=.00001f);
                if(core)
                {
                    if(!ActuallyDry(triangle,profile,beforeGround))throw new InvalidOperationException("Concrete bearing seat touches actual source water");
                    foreach(Vector3 q in triangle)seats.Add(Point(q));seatIds.Add(i/3);continue;
                }
                if(cross.normalized.y>=.85f)continue;
                bool near=triangle.Any(q=>Distance(foundation,q.x,q.z)<=foundation.blend+2*cell)
                    ||cut!=null&&triangle.Any(q=>Distance(cut,q.x,q.z)<=cut.blend+2*cell);
                if(!near)continue;
                bool changed=triangle.Concat(new[]{centre}).Any(q=>Mathf.Abs(beforeGround(q.x,q.z)-q.y)>.06f*scale);
                if(!changed)continue;
                if(!ActuallyDry(triangle,profile,beforeGround))throw new InvalidOperationException("Dry retaining face touches actual source water");
                foreach(Vector3 q in triangle)walls.Add(Point(q));wallIds.Add(i/3);
            }
            if(seats.Count==0)throw new InvalidOperationException("No complete indexed native bearing seat "+profile.zoneId+"/"+bridge.id);
            var result=new List<RoaSolvedAbutmentRetaining.MeshData>();
            Add(seats,seatIds,true);if(walls.Count>0)Add(walls,wallIds,false);
            return result.ToArray();
            void Add(List<RoaSectorSurface.Point> source,List<int> sourceIds,bool seat)
            {
                var data=new RoaSolvedAbutmentRetaining.MeshData{schema=RoaSolvedAbutmentRetaining.Schema,
                    id=bridge.id+"_"+end+(seat?"_bearing_seat":"_dry_retaining_faces"),bridge=bridge.id,end=end,bearingSeat=seat,
                    sourceGroundHash=profile.groundLattice.geometryHash,sourceProfileHash=profile.groundLattice.profileGeometryHash,
                    thickness=.2f*scale,cover=.01f*scale,sourceVertices=source.ToArray(),sourceTriangleIds=sourceIds.ToArray(),ownerZoneId=profile.zoneId};
                var concreteVertices=new List<RoaSectorSurface.Point>();var concreteIndices=new List<int>();
                for(int at=0;at<source.Count;at+=3)
                {
                    Vector3 normal=Vector3.Cross(source[at+1].Vector-source[at].Vector,source[at+2].Vector-source[at].Vector).normalized;
                    int offset=concreteVertices.Count;
                    for(int k=0;k<3;k++)concreteVertices.Add(Point(source[at+k].Vector+normal*data.cover));
                    for(int k=0;k<3;k++)concreteVertices.Add(Point(source[at+k].Vector-normal*data.thickness));
                    foreach(int k in Faces)concreteIndices.Add(offset+k);
                }
                data.vertices=concreteVertices.ToArray();data.indices=concreteIndices.ToArray();
                data.geometryHash=RoaSolvedAbutmentRetaining.GeometryHash(data);
                RoaSolvedAbutmentRetaining.RibbonGeometry(bridge,out Vector3[] deckVertices,out int[] deckIndices);
                RoaSolvedAbutmentRetaining.Validate(profile,bridge,data,vertices,indices,deckVertices,deckIndices);
                result.Add(data);
            }
        }
        private static bool ActuallyDry(Vector3[] triangle,RoaSectorSurface.Profile profile,Func<float,float,float> beforeGround)
        {
            var waterVertices=profile.waterVertices??Array.Empty<RoaSectorSurface.Point>();
            var waterIndices=profile.waterIndices??Array.Empty<int>();
            for(int i=0;i<waterIndices.Length;i+=3)
            {
                Vector3 a=waterVertices[waterIndices[i]].Vector,b=waterVertices[waterIndices[i+1]].Vector,c=waterVertices[waterIndices[i+2]].Vector;
                float area=(b.x-a.x)*(c.z-a.z)-(b.z-a.z)*(c.x-a.x);if(Mathf.Abs(area)<1e-12f)continue;
                float sign=Mathf.Sign(area);var polygon=triangle.ToList();var wet=new[]{a,b,c};
                for(int edge=0;edge<3;edge++)
                {
                    Vector3 l=wet[edge],r=wet[(edge+1)%3];
                    polygon=Clip(polygon,q=>sign*((r.x-l.x)*(q.z-l.z)-(r.z-l.z)*(q.x-l.x)));
                }
                if(polygon.Count==0)continue;
                Vector3 centre=Vector3.zero;foreach(Vector3 q in polygon)centre+=q;centre/=polygon.Count;
                foreach(Vector3 q in polygon.Concat(new[]{centre}))
                {
                    double den=((double)b.x-a.x)*(c.z-a.z)-((double)b.z-a.z)*(c.x-a.x);
                    double s=(((double)q.x-a.x)*(c.z-a.z)-((double)q.z-a.z)*(c.x-a.x))/den;
                    double t=(((double)b.x-a.x)*(q.z-a.z)-((double)b.z-a.z)*(q.x-a.x))/den;
                    double water=a.y+s*(b.y-a.y)+t*(c.y-a.y);
                    if(beforeGround(q.x,q.z)<water+.02f*profile.gain/160)return false;
                }
            }
            return true;
        }
        private static List<Vector3> Clip(List<Vector3> polygon,Func<Vector3,float> distance)
        {
            var result=new List<Vector3>();if(polygon.Count==0)return result;Vector3 a=polygon[polygon.Count-1];float da=distance(a);
            foreach(Vector3 b in polygon){float db=distance(b);if((da>=0)!=(db>=0))result.Add(Vector3.LerpUnclamped(a,b,da/(da-db)));if(db>=0)result.Add(b);a=b;da=db;}return result;
        }
        private static RoaSectorSurface.Point Point(Vector3 q)=>new RoaSectorSurface.Point{x=q.x,z=q.z,h=q.y};
        private static float Distance(RoaSectorSurface.Foundation f,float x,float z)
        {
            if(f.shape=="polygon")
            {
                bool inside=false;float nearest=float.PositiveInfinity;
                for(int i=0,j=f.points.Length-1;i<f.points.Length;j=i++)
                {
                    var a=f.points[j];var b=f.points[i];Vector2 v=new Vector2(b.x-a.x,b.z-a.z);
                    float t=Mathf.Clamp01(Vector2.Dot(new Vector2(x-a.x,z-a.z),v)/(v.sqrMagnitude+1e-12f));
                    nearest=Mathf.Min(nearest,Vector2.Distance(new Vector2(x,z),new Vector2(a.x,a.z)+v*t));
                    if((a.z>z)!=(b.z>z)&&x<(b.x-a.x)*(z-a.z)/(b.z-a.z)+a.x)inside=!inside;
                }
                return inside?0:nearest;
            }
            return f.shape=="ellipse"?Mathf.Max(0,(new Vector2((x-f.x)/f.halfX,(z-f.z)/f.halfZ).magnitude-1)*Mathf.Min(f.halfX,f.halfZ))
                :new Vector2(Mathf.Max(0,Mathf.Abs(x-f.x)-f.halfX),Mathf.Max(0,Mathf.Abs(z-f.z)-f.halfZ)).magnitude;
        }
    }
}
