using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace RealmOfAshes.World
{
    /// <summary>
    /// A snapshot of the actual prepared dam's walking concrete, in the caller's
    /// native sector frame. Road decoration must not cover these surfaces. This
    /// deliberately reads saved geometry instead of reconstructing the dam from
    /// a source contour, an asset name or a bounding box.
    /// </summary>
    public sealed class RoaPreparedConcreteRoadExclusion
    {
        public Vector2[][] Triangles { get; }
        public Vector2[][] PreparedWaterTriangles { get; }
        public int TriangleCount => Triangles.Length;
        private readonly Vector3[] _vertices;
        private readonly Rect[] _bounds;

        private RoaPreparedConcreteRoadExclusion(List<Vector3> vertices,List<Vector2[]> water=null)
        {
            PreparedWaterTriangles=water!=null?water.ToArray():Array.Empty<Vector2[]>();
            _vertices=vertices.ToArray();
            Triangles=new Vector2[_vertices.Length/3][];
            _bounds=new Rect[Triangles.Length];
            for(int i=0;i<Triangles.Length;i++)
            {
                var a=_vertices[i*3];var b=_vertices[i*3+1];var c=_vertices[i*3+2];
                var pa=new Vector2(a.x,a.z);var pb=new Vector2(b.x,b.z);var pc=new Vector2(c.x,c.z);
                // SubtractWater's half-plane clipper takes counter-clockwise
                // XZ footprints (the upward-facing mesh itself winds oppositely).
                Triangles[i]=Cross(pb-pa,pc-pa)>0?new[]{pa,pb,pc}:new[]{pa,pc,pb};
                _bounds[i]=Rect.MinMaxRect(Mathf.Min(a.x,b.x,c.x),Mathf.Min(a.z,b.z,c.z),
                    Mathf.Max(a.x,b.x,c.x),Mathf.Max(a.z,b.z,c.z));
            }
        }

        public static RoaPreparedConcreteRoadExclusion Collect(Transform owner,Transform frame)
        {
            var vertices=new List<Vector3>();
            var root=owner!=null?owner.Find(RoaStvorHydraulicInfrastructure.RootName):null;
            if(root==null||frame==null)return new RoaPreparedConcreteRoadExclusion(vertices);
            foreach(var filter in root.GetComponentsInChildren<MeshFilter>(true))
            {
                bool cap=filter.name=="StvorDamCrestWalkSurface";
                bool arrivalFacing=filter.name=="StvorArrivalEarthworkFacing";
                const string prefix="StvorAbutment_";
                bool abutment=filter.name.StartsWith(prefix,StringComparison.Ordinal)
                    && int.TryParse(filter.name.Substring(prefix.Length),out _);
                var renderer=filter.GetComponent<MeshRenderer>();var mesh=filter.sharedMesh;
                if((!cap&&!abutment&&!arrivalFacing)||renderer==null||!renderer.enabled||!filter.gameObject.activeInHierarchy||mesh==null)continue;
                if(!mesh.isReadable)throw new InvalidOperationException("Prepared dam road exclusion needs readable native concrete: "+filter.name);
                var source=mesh.vertices;var transformed=new Vector3[source.Length];float top=float.NegativeInfinity;
                var matrix=frame.worldToLocalMatrix*filter.transform.localToWorldMatrix;
                for(int i=0;i<source.Length;i++){transformed[i]=matrix.MultiplyPoint3x4(source[i]);top=Mathf.Max(top,transformed[i].y);}
                var indices=mesh.triangles;
                for(int i=0;i<indices.Length;i+=3)
                {
                    var a=transformed[indices[i]];var b=transformed[indices[i+1]];var c=transformed[indices[i+2]];
                    // Only the upper horizontal plane: vertical faces, footing
                    // undersides and the low rock-contact dressing are not cuts.
                    if(!arrivalFacing&&(Mathf.Abs(a.y-top)>.001f||Mathf.Abs(b.y-top)>.001f||Mathf.Abs(c.y-top)>.001f))continue;
                    float area=Cross(new Vector2(b.x-a.x,b.z-a.z),new Vector2(c.x-a.x,c.z-a.z));
                    if(Mathf.Abs(area)<.000001f)continue;
                    vertices.Add(a);vertices.Add(b);vertices.Add(c);
                }
            }
            var water=new List<Vector2[]>();
            var location=owner.GetComponent<RoaUnityLocationScene>();
            var stamp=location!=null&&location.GroundRenderer!=null
                ?location.GroundRenderer.GetComponent<RoaDamExcavationSource>():null;
            // This removes only decoration over the final, prepared reservoir
            // and wet face join. Other sectors can have legitimate bridges over
            // water and deliberately receive no additional water exclusion.
            if(location!=null&&(location.LocationId=="z_09_13"||location.LocationId=="z_10_13")
                &&stamp!=null&&stamp.Revision==RoaDamGroundExcavation.Revision)
            {
                foreach(var filter in owner.GetComponentsInChildren<MeshFilter>(true))
                {
                    if(filter.name!="SectorWater"&&filter.name!="SectorWater_DamFaceJoin")continue;
                    var renderer=filter.GetComponent<MeshRenderer>();var mesh=filter.sharedMesh;
                    if(renderer==null||!renderer.enabled||!filter.gameObject.activeInHierarchy||mesh==null)continue;
                    if(!mesh.isReadable)throw new InvalidOperationException("Prepared dam road exclusion needs readable native water: "+filter.name);
                    var source=mesh.vertices;var transformed=new Vector2[source.Length];
                    var matrix=frame.worldToLocalMatrix*filter.transform.localToWorldMatrix;
                    for(int i=0;i<source.Length;i++){var v=matrix.MultiplyPoint3x4(source[i]);transformed[i]=new Vector2(v.x,v.z);}
                    var indices=mesh.triangles;
                    for(int i=0;i<indices.Length;i+=3)
                    {
                        var a=transformed[indices[i]];var b=transformed[indices[i+1]];var c=transformed[indices[i+2]];
                        float cross=Cross(b-a,c-a);if(Mathf.Abs(cross)<1e-10f)continue;
                        water.Add(cross>0?new[]{a,b,c}:new[]{a,c,b});
                    }
                }
            }
            return new RoaPreparedConcreteRoadExclusion(vertices,water);
        }

        public bool Contains(float x,float z)
        {
            var point=new Vector2(x,z);
            for(int i=0;i<Triangles.Length;i++)
            {
                var bounds=_bounds[i];
                if(x<bounds.xMin||x>bounds.xMax||z<bounds.yMin||z>bounds.yMax)continue;
                var t=Triangles[i];float a=Cross(t[1]-t[0],point-t[0]),b=Cross(t[2]-t[1],point-t[1]),c=Cross(t[0]-t[2],point-t[2]);
                if((a>=0&&b>=0&&c>=0)||(a<=0&&b<=0&&c<=0))return true;
            }
            return false;
        }

        /// <summary>
        /// Decorative ribbons need a small clearance from concrete, rather than
        /// sharing its exact Float32 clipping edge. A sub-millimetre horizontal
        /// remnant can still drape several metres down a dam face. Local ground
        /// paint and physical support deliberately keep the exact footprints.
        /// </summary>
        public Vector2[][] RoadCutTriangles(float guardMetres=.01f)
        {
            if(float.IsNaN(guardMetres)||float.IsInfinity(guardMetres)||guardMetres<0)
                throw new ArgumentOutOfRangeException(nameof(guardMetres));
            if(guardMetres==0)return Triangles;
            var cuts=new Vector2[Triangles.Length][];
            // Circumscribing the circle guarantees at least the requested
            // clearance in every direction (maximum radius is only 1.020x).
            // Minkowski hulls avoid the long miter spikes of skinny cap faces.
            const int sides=16;float radius=guardMetres/Mathf.Cos(Mathf.PI/sides);
            for(int i=0;i<Triangles.Length;i++)
            {
                var points=new List<Vector2>(sides*3);
                foreach(var vertex in Triangles[i])for(int j=0;j<sides;j++)
                {
                    float angle=j*(2*Mathf.PI/sides);
                    points.Add(vertex+new Vector2(Mathf.Cos(angle),Mathf.Sin(angle))*radius);
                }
                points.Sort((a,b)=>{int order=a.x.CompareTo(b.x);return order!=0?order:a.y.CompareTo(b.y);});
                var hull=new List<Vector2>();
                foreach(var point in points)
                {
                    while(hull.Count>=2&&Cross(hull[hull.Count-1]-hull[hull.Count-2],point-hull[hull.Count-1])<=0)hull.RemoveAt(hull.Count-1);
                    hull.Add(point);
                }
                int lower=hull.Count;
                for(int j=points.Count-2;j>=0;j--)
                {
                    var point=points[j];
                    while(hull.Count>lower&&Cross(hull[hull.Count-1]-hull[hull.Count-2],point-hull[hull.Count-1])<=0)hull.RemoveAt(hull.Count-1);
                    hull.Add(point);
                }
                hull.RemoveAt(hull.Count-1);cuts[i]=hull.ToArray();
            }
            return cuts;
        }

        /// <summary>Temporary road-projector support only; never a collider or saved mesh.</summary>
        public Mesh CreateSupportMesh()
        {
            var indices=new int[_vertices.Length];for(int i=0;i<indices.Length;i++)indices[i]=i;
            var mesh=new Mesh{name="PreparedDamConcreteRoadSupport",indexFormat=IndexFormat.UInt32};
            mesh.vertices=_vertices;mesh.triangles=indices;mesh.RecalculateBounds();return mesh;
        }

        private static float Cross(Vector2 a,Vector2 b)=>a.x*b.y-a.y*b.x;
    }
}
