#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Linq;
using Kromka.Authoring;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using UnityEngine;

namespace RealmOfAshes.EditorTools
{
    public static partial class RoaStvorFixtureMountAudit
    {
        internal static readonly Dictionary<MeshFilter,Vector3[]> worldCache=new Dictionary<MeshFilter,Vector3[]>();
        internal static Vector3[] World(MeshFilter filter)
        {
            if(!worldCache.TryGetValue(filter,out var vertices)){vertices=Read(filter.sharedMesh).vertices.Select(filter.transform.TransformPoint).ToArray();worldCache[filter]=vertices;}return vertices;
        }
        static Bounds TriangleBounds(Vector3 a,Vector3 b,Vector3 c){var bounds=new Bounds(a,Vector3.zero);bounds.Encapsulate(b);bounds.Encapsulate(c);return bounds;}
        static bool Separated(Vector3 axis,Vector3[] a,Vector3[] b)
        {
            if(axis.sqrMagnitude<1e-12f)return false;axis.Normalize();float amin=float.PositiveInfinity,amax=float.NegativeInfinity,bmin=float.PositiveInfinity,bmax=float.NegativeInfinity;
            foreach(var p in a){float v=Vector3.Dot(p,axis);amin=Mathf.Min(amin,v);amax=Mathf.Max(amax,v);}foreach(var p in b){float v=Vector3.Dot(p,axis);bmin=Mathf.Min(bmin,v);bmax=Mathf.Max(bmax,v);}return amax<bmin-.0001f||bmax<amin-.0001f;
        }
        static bool TriangleOverlap(Vector3[] a,Vector3[] b)
        {
            if(!TriangleBounds(a[0],a[1],a[2]).Intersects(TriangleBounds(b[0],b[1],b[2])))return false;
            var ae=new[]{a[1]-a[0],a[2]-a[1],a[0]-a[2]};var be=new[]{b[1]-b[0],b[2]-b[1],b[0]-b[2]};var an=Vector3.Cross(ae[0],ae[1]);var bn=Vector3.Cross(be[0],be[1]);
            if(Separated(an,a,b)||Separated(bn,a,b))return false;foreach(var edge in ae){if(Separated(Vector3.Cross(an,edge),a,b))return false;foreach(var other in be)if(Separated(Vector3.Cross(edge,other),a,b))return false;}foreach(var edge in be)if(Separated(Vector3.Cross(bn,edge),a,b))return false;return true;
        }
        static bool TriangleBox(Vector3[] world,BoxCollider box)
        {
            var a=world.Select(p=>box.transform.InverseTransformPoint(p)-box.center).ToArray();var half=box.size/2;
            var corners=new Vector3[8];for(int i=0;i<8;i++)corners[i]=Vector3.Scale(half,new Vector3((i&1)==0?-1:1,(i&2)==0?-1:1,(i&4)==0?-1:1));
            var edges=new[]{a[1]-a[0],a[2]-a[1],a[0]-a[2]};var axes=new[]{Vector3.right,Vector3.up,Vector3.forward};foreach(var axis in axes)if(Separated(axis,a,corners))return false;if(Separated(Vector3.Cross(edges[0],edges[1]),a,corners))return false;foreach(var edge in edges)foreach(var axis in axes)if(Separated(Vector3.Cross(edge,axis),a,corners))return false;return true;
        }
        internal static JObject PoleVolumes(RoaUnityLocationScene location,KromkaPlacedObjectAuthoring marker,MeshFilter[] native,Vector3 delta)
        {
            var groundMarker=location.GroundRenderer.GetComponentInParent<KromkaPlacedObjectAuthoring>();
            var sources=native.Select(f=>new{filter=f,indices=Read(f.sharedMesh).indices,vertices=World(f).Select(p=>p+delta).ToArray(),bounds=new Bounds(f.GetComponent<Renderer>().bounds.center+delta,f.GetComponent<Renderer>().bounds.size)}).ToArray();
            var boxes=location.GetComponentsInChildren<BoxCollider>(true).Where(b=>b.enabled&&!b.isTrigger&&b.gameObject.activeInHierarchy&&b.GetComponentInParent<KromkaPlacedObjectAuthoring>() is KromkaPlacedObjectAuthoring m&&m!=marker&&m!=groundMarker).ToArray();
            var meshes=location.GetComponentsInChildren<MeshFilter>(true).Where(f=>f!=null&&f.sharedMesh!=null&&f.gameObject.activeInHierarchy&&f.GetComponent<Renderer>() is Renderer r&&r.enabled&&f.GetComponentInParent<KromkaPlacedObjectAuthoring>() is KromkaPlacedObjectAuthoring m&&m!=marker&&m!=groundMarker&&r.name!="Bulb"&&!m.StableObjectId.Contains("_walk_")&&!m.StableObjectId.Contains("_apron_")&&!m.StableObjectId.EndsWith("_ground",StringComparison.Ordinal)).ToArray();
            var solids=new JArray();var surfaces=new JArray();
            foreach(var source in sources)
            {
                foreach(var box in boxes.Where(b=>b.bounds.Intersects(source.bounds)))
                {
                    int hits=0;Vector3[] first=null;for(int i=0;i<source.indices.Length;i+=3){var tri=new[]{source.vertices[source.indices[i]],source.vertices[source.indices[i+1]],source.vertices[source.indices[i+2]]};if(!TriangleBounds(tri[0],tri[1],tri[2]).Intersects(box.bounds)||!TriangleBox(tri,box))continue;hits++;if(first==null)first=tri;}
                    if(hits>0)solids.Add(new JObject{{"id",box.GetComponentInParent<KromkaPlacedObjectAuthoring>().StableObjectId},{"collider",box.name},{"triangleIntersections",hits},{"examplePoleTriangle",new JArray(first.Select(V))}});
                }
                foreach(var other in meshes.Where(f=>f.GetComponent<Renderer>().bounds.Intersects(source.bounds)))
                {
                    var shape=Read(other.sharedMesh);var world=World(other);int hits=0;Vector3[] firstA=null,firstB=null;
                    for(int i=0;i<source.indices.Length;i+=3)
                    {
                        var a=new[]{source.vertices[source.indices[i]],source.vertices[source.indices[i+1]],source.vertices[source.indices[i+2]]};var bounds=TriangleBounds(a[0],a[1],a[2]);if(!bounds.Intersects(other.GetComponent<Renderer>().bounds))continue;
                        for(int j=0;j<shape.indices.Length;j+=3){var b=new[]{world[shape.indices[j]],world[shape.indices[j+1]],world[shape.indices[j+2]]};if(!TriangleOverlap(a,b))continue;hits++;if(firstA==null){firstA=a;firstB=b;}}
                    }
                    if(hits>0)surfaces.Add(new JObject{{"id",other.GetComponentInParent<KromkaPlacedObjectAuthoring>().StableObjectId},{"mesh",other.sharedMesh.name},{"triangleIntersections",hits},{"examplePoleTriangle",new JArray(firstA.Select(V))},{"exampleOtherTriangle",new JArray(firstB.Select(V))}});
                }
            }
            return new JObject{{"translation",V(delta)},{"solidIntersections",solids},{"renderedTriangleIntersections",surfaces},{"clear",solids.Count==0&&surfaces.Count==0}};
        }
    }
}
#endif