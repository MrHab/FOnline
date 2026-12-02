using System.Collections.Generic;
using UnityEngine;

namespace RealmOfAshes.World
{
    /// <summary>Height on saved surface triangles without gameplay colliders.</summary>
    public sealed class RoaMeshSurfaceHeight
    {
        private const int Side=32;

        private static float Min3(float a, float b, float c)
        {
            float value = a;
            if (b < value) value = b;
            if (c < value) value = c;
            return value;
        }
        private static float Max3(float a, float b, float c)
        {
            float value = a;
            if (b > value) value = b;
            if (c > value) value = c;
            return value;
        }
        private readonly Vector3[] _vertices;
        private readonly int[] _indices;
        private readonly QueryTriangle[] _queries;
        private readonly float _minX,_minZ,_sizeX,_sizeZ;
        private readonly struct QueryTriangle
        {
            public readonly float MinX,MaxX,MinZ,MaxZ;
            public readonly double InverseArea;
            public QueryTriangle(Vector3 a,Vector3 b,Vector3 c)
            {
                float minX=Min3(a.x,b.x,c.x),maxX=Max3(a.x,b.x,c.x);
                float minZ=Min3(a.z,b.z,c.z),maxZ=Max3(a.z,b.z,c.z);
                // Preserve the original barycentric edge fallback, including
                // extrapolation immediately outside a serialized triangle.
                float ex=(maxX-minX)*.00004f+.00001f,ez=(maxZ-minZ)*.00004f+.00001f;
                MinX=minX-ex;MaxX=maxX+ex;MinZ=minZ-ez;MaxZ=maxZ+ez;
                double area=((double)b.z-c.z)*((double)a.x-c.x)-((double)b.x-c.x)*((double)a.z-c.z);
                InverseArea=System.Math.Abs(area)<.0000001?0:1/area;
            }
        }
        private readonly Dictionary<int,List<int>> _buckets=new Dictionary<int,List<int>>();
        public readonly Bounds Bounds;
        // Includes the retained array capacities, not just occupied bucket slots.
        public long EstimatedStorageBytes
        {
            get
            {
                long bytes=12L*_vertices.Length+4L*_indices.Length+24L*_queries.Length+128L*_buckets.Count+272;
                foreach(var bucket in _buckets.Values)bytes+=4L*bucket.Capacity;
                return bytes;
            }
        }
        public RoaMeshSurfaceHeight(Mesh mesh):this(mesh.vertices,mesh.triangles,mesh.bounds){}
        public RoaMeshSurfaceHeight(Vector3[] vertices,int[] indices):this(vertices,indices,Extent(vertices)){}
        private static Bounds Extent(Vector3[] vertices)
        {
            if(vertices.Length==0)throw new System.ArgumentException("Empty terrain mesh");
            var bounds=new Bounds(vertices[0],Vector3.zero);
            for(int i=1;i<vertices.Length;i++)bounds.Encapsulate(vertices[i]);
            return bounds;
        }
        private RoaMeshSurfaceHeight(Vector3[] vertices,int[] indices,Bounds bounds)
        {
            _vertices=vertices;_indices=indices;Bounds=bounds;
            _minX=bounds.min.x;_minZ=bounds.min.z;_sizeX=bounds.size.x;_sizeZ=bounds.size.z;
            _queries=new QueryTriangle[indices.Length/3];
            for(int i=0;i<_indices.Length;i+=3)
            {
                Vector3 a=_vertices[_indices[i]],b=_vertices[_indices[i+1]],c=_vertices[_indices[i+2]];
                _queries[i/3]=new QueryTriangle(a,b,c);
                int minZ=Z(Min3(a.z,b.z,c.z)),maxZ=Z(Max3(a.z,b.z,c.z));
                int minX=X(Min3(a.x,b.x,c.x)),maxX=X(Max3(a.x,b.x,c.x));
                for(int z=minZ;z<=maxZ;z++)for(int x=minX;x<=maxX;x++)
                {int key=z*Side+x;if(!_buckets.TryGetValue(key,out var list))_buckets[key]=list=new List<int>();list.Add(i);}
            }
        }
        private int X(float x)=>Mathf.Clamp(Mathf.FloorToInt((x-_minX)/_sizeX*Side),0,Side-1);
        private int Z(float z)=>Mathf.Clamp(Mathf.FloorToInt((z-_minZ)/_sizeZ*Side),0,Side-1);
        private readonly struct ClipPoint
        {
            public readonly double x,y,z;
            public ClipPoint(double x,double y,double z){this.x=x;this.y=y;this.z=z;}
            public ClipPoint(Vector3 v):this(v.x,v.y,v.z){}
        }
        // Linear triangle extrema occur at the clipped polygon's vertices.
        // This covers narrow indexed ridges missed by regular point sampling;
        // it does not by itself assert that a rectangle has no mesh holes.
        public bool TryHeightRange(float minX,float maxX,float minZ,float maxZ,out float minimum,out float maximum)
        {
            minimum=float.PositiveInfinity;maximum=float.NegativeInfinity;
            if(minX>maxX||minZ>maxZ||minX<Bounds.min.x||maxX>Bounds.max.x||minZ<Bounds.min.z||maxZ>Bounds.max.z)return false;
            var seen=new HashSet<int>();bool found=false;
            for(int z=Z(minZ);z<=Z(maxZ);z++)for(int x=X(minX);x<=X(maxX);x++)
            {
                if(!_buckets.TryGetValue(z*Side+x,out var candidates))continue;
                foreach(int index in candidates)if(seen.Add(index))
                {
                    var a=_vertices[_indices[index]];var b=_vertices[_indices[index+1]];var c=_vertices[_indices[index+2]];
                    double area=((double)b.z-c.z)*((double)a.x-c.x)+((double)c.x-b.x)*((double)a.z-c.z);if(System.Math.Abs(area)<1e-7)continue;
                    var polygon=new List<ClipPoint>{new ClipPoint(a),new ClipPoint(b),new ClipPoint(c)};
                    for(int side=0;side<4&&polygon.Count>0;side++)
                    {
                        bool alongX=side<2,lower=side%2==0;double bound=side==0?minX:side==1?maxX:side==2?minZ:maxZ;
                        double Distance(ClipPoint p)=>(lower?1:-1)*((alongX?p.x:p.z)-bound);
                        var clipped=new List<ClipPoint>();var previous=polygon[polygon.Count-1];double pd=Distance(previous);
                        foreach(var current in polygon)
                        {
                            double cd=Distance(current);if((pd>=0)!=(cd>=0)){double t=pd/(pd-cd);clipped.Add(new ClipPoint(previous.x+(current.x-previous.x)*t,previous.y+(current.y-previous.y)*t,previous.z+(current.z-previous.z)*t));}
                            if(cd>=0)clipped.Add(current);previous=current;pd=cd;
                        }
                        polygon=clipped;
                    }
                    foreach(var q in polygon){minimum=Mathf.Min(minimum,(float)q.y);maximum=Mathf.Max(maximum,(float)q.y);found=true;}
                }
            }
            return found;
        }
        public bool TryHeight(float x,float z,out float height)
        {
            height=0;
            if(x<Bounds.min.x-.00001f||x>Bounds.max.x+.00001f||z<Bounds.min.z-.00001f||z>Bounds.max.z+.00001f)return false;
            if(!_buckets.TryGetValue(Z(z)*Side+X(x),out var candidates))return false;
            bool found=false,contained=false;
            foreach(int index in candidates)
            {
                QueryTriangle query=_queries[index/3];
                if(query.InverseArea==0||x<query.MinX||x>query.MaxX||z<query.MinZ||z>query.MaxZ)continue;
                Vector3 a=_vertices[_indices[index]],b=_vertices[_indices[index+1]],c=_vertices[_indices[index+2]];
                // Keep the saved float vertices, but evaluate their plane in
                // double precision. Thin bank triangles can lose centimetres
                // when the barycentric numerator cancels in float arithmetic.
                double az=(double)a.z-c.z,ax=(double)a.x-c.x,
                    bz=(double)b.z-c.z,bx=(double)b.x-c.x,
                    qx=(double)x-c.x,qz=(double)z-c.z;
                double u=(bz*qx-bx*qz)*query.InverseArea,w=(-az*qx+ax*qz)*query.InverseArea;
                if(u<-.00002f||w<-.00002f||u+w>1.00002f)continue;
                bool inside=u>=-1e-10&&w>=-1e-10&&u+w<=1+1e-10;
                float hit=(float)(u*a.y+w*b.y+(1-u-w)*c.y);
                // Prefer a containing triangle over extrapolation from a
                // neighbouring steep face. Keep edge fallback for a point
                // with no containing triangle after float serialization.
                if(contained&&!inside)continue;
                if(inside&&!contained){height=hit;found=true;contained=true;continue;}
                if(!found||hit>height)height=hit;found=true;
            }
            return found;
        }
    }
}
