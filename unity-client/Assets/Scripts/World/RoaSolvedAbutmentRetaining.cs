using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using UnityEngine;
using UnityEngine.Rendering;

namespace RealmOfAshes.World
{
    /// <summary>Closed concrete panels derived from saved dry-bank ground faces.</summary>
    public static class RoaSolvedAbutmentRetaining
    {
        public const string Schema = "roa.solvedAbutmentRetaining.v1";
        [Serializable] public sealed class MeshData
        {
            public string schema,id,bridge,end,ownerZoneId,sourceGroundHash,sourceProfileHash,geometryHash;
            public float thickness,cover;
            public bool bearingSeat;
            public RoaSectorSurface.Point[] sourceVertices,vertices;
            public int[] indices,sourceTriangleIds;
        }
        private static readonly int[] Faces={0,1,2,3,5,4,0,3,4,0,4,1,1,4,5,1,5,2,2,5,3,2,3,0};
        private static bool Finite(float v)=>!float.IsNaN(v)&&!float.IsInfinity(v);
        private static void Require(bool value,string message)
        {if(!value)throw new InvalidOperationException("Bounded dry abutment: "+message);}
        public static string GeometryHash(MeshData data)
        {
            using(var stream=new MemoryStream())
            using(var writer=new BinaryWriter(stream))
            {
                foreach(string value in new[]{data.schema,data.id,data.bridge,data.end,data.ownerZoneId,data.sourceGroundHash,data.sourceProfileHash})
                {
                    byte[] bytes=System.Text.Encoding.UTF8.GetBytes(value??"");writer.Write(bytes.Length);writer.Write(bytes);
                }
                writer.Write(data.thickness);writer.Write(data.cover);writer.Write(data.bearingSeat);
                foreach(var rows in new[]{data.sourceVertices,data.vertices})
                {
                    writer.Write(rows?.Length??0);
                    foreach(var v in rows??Array.Empty<RoaSectorSurface.Point>())
                    {writer.Write(v.x);writer.Write(v.z);writer.Write(v.h);}
                }
                writer.Write(data.sourceTriangleIds?.Length??0);
                foreach(int i in data.sourceTriangleIds??Array.Empty<int>())writer.Write(i);
                writer.Write(data.indices?.Length??0);
                foreach(int i in data.indices??Array.Empty<int>())writer.Write(i);
                writer.Flush();using(var hash=SHA256.Create())return BitConverter.ToString(hash.ComputeHash(stream.ToArray())).Replace("-","").ToLowerInvariant();
            }
        }
        public static void Validate(RoaSectorSurface.Profile profile,RoaSectorSurface.Route bridge,MeshData data,Vector3[] actualGroundVertices,int[] actualGroundIndices,Vector3[] actualDeckVertices,int[] actualDeckIndices)
        {
            Require(profile!=null&&bridge!=null&&data!=null&&actualGroundVertices?.Length>0&&actualGroundIndices?.Length>0&&actualDeckVertices?.Length>0&&actualDeckIndices?.Length>0,"missing owner or actual indexed ground/deck");
            var nativeHeights=new RoaMeshSurfaceHeight(actualGroundVertices,actualGroundIndices);
            Require(data.schema==Schema&&data.ownerZoneId==profile.zoneId&&!string.IsNullOrEmpty(data.id)&&data.bridge==bridge.id&&(data.end=="a"||data.end=="b"),"invalid identity");
            Require(bridge.style=="metalService","wrong bridge family");
            Require(profile.hasGroundLattice&&profile.groundLattice!=null&&data.sourceGroundHash==profile.groundLattice.geometryHash
                &&data.sourceProfileHash==profile.groundLattice.profileGeometryHash&&!string.IsNullOrEmpty(data.sourceGroundHash)
                &&!string.IsNullOrEmpty(data.sourceProfileHash),"stale indexed ground");
            Require(Finite(data.thickness)&&data.thickness>=.01f&&data.thickness<=.5f&&Finite(data.cover)&&data.cover>=0&&data.cover<=.02f,"invalid bounded panel thickness");
            Require(data.sourceVertices?.Length>0&&data.sourceVertices.Length%3==0&&data.vertices?.Length==data.sourceVertices.Length*2
                &&data.indices?.Length==data.sourceVertices.Length/3*Faces.Length&&data.sourceTriangleIds?.Length==data.sourceVertices.Length/3,"incomplete closed panels");
            Require(data.geometryHash==GeometryHash(data),"stale concrete geometry");
            Vector3[] vertices=data.vertices.Select(v=>v.Vector).ToArray();
            Require(vertices.All(v=>Finite(v.x)&&Finite(v.y)&&Finite(v.z)&&Mathf.Abs(v.x)<=profile.width/2+.0001f&&Mathf.Abs(v.z)<=profile.depth/2+.0001f),"vertex leaves its owner");
            var deck=bridge.points?.Length>1?bridge.points:new[]{bridge.a,bridge.b};
            Require(deck.Length>1&&deck.All(v=>v!=null),"missing physical deck");
            for(int panel=0;panel<data.sourceVertices.Length/3;panel++)
            {
                int a=panel*3,b=panel*6,k=panel*Faces.Length;
                Vector3 u=data.sourceVertices[a].Vector,v=data.sourceVertices[a+1].Vector,w=data.sourceVertices[a+2].Vector;
                Require(new[]{u,v,w}.All(q=>Finite(q.x)&&Finite(q.y)&&Finite(q.z)),"nonfinite source face");
                int sourceId=data.sourceTriangleIds[panel];Require(sourceId>=0&&sourceId<actualGroundIndices.Length/3,"source triangle is absent");
                var exact=new[]{actualGroundVertices[actualGroundIndices[sourceId*3]],actualGroundVertices[actualGroundIndices[sourceId*3+1]],actualGroundVertices[actualGroundIndices[sourceId*3+2]]};
                Require(new[]{u,v,w}.All(q=>exact.Any(e=>e.Equals(q))),"source face is not its exact saved indexed triangle");
                Vector3 cross=Vector3.Cross(v-u,w-u);Require(cross.sqrMagnitude>1e-12f,"degenerate source face");
                Vector3 normal=cross.normalized;Require(normal.y>0&&(data.bearingSeat||normal.y<.85f),"source is not an upward dry retaining face");
                if(data.bearingSeat)
                {
                    var footing=(profile.foundations??Array.Empty<RoaSectorSurface.Foundation>()).FirstOrDefault(f=>!f.foreign&&f.id==bridge.id+"_abutment");
                    Require(footing!=null,"bearing seat has no actual owner footing");
                    foreach(Vector3 q in new[]{u,v,w})Require(CoreDistance(footing,q.x,q.z)<=.001f,"bearing seat leaves its core");
                }
                foreach(Vector3 q in new[]{u,v,w,(u+v+w)/3,(u+v)/2,(v+w)/2,(w+u)/2})
                {
                    float? ground=nativeHeights.TryHeight(q.x,q.z,out float actualHeight)?(float?)actualHeight:null;
                    Require(ground.HasValue&&Finite(ground.Value)&&Mathf.Abs(ground.Value-q.y)<=.025f,"face detached from saved ground");
                }
                for(int j=0;j<3;j++)
                {
                    Vector3 q=data.sourceVertices[a+j].Vector;
                    Require(Vector3.Distance(vertices[b+j],q+normal*data.cover)<=.001f
                        &&Vector3.Distance(vertices[b+j+3],q-normal*data.thickness)<=.001f,"panel does not embed into its source face");
                }
                for(int j=0;j<Faces.Length;j++)Require(data.indices[k+j]==b+Faces[j],"open or reordered panel shell");
                float volume=Mathf.Abs(Vector3.Dot(cross,vertices[b+3]-vertices[b]))*.5f;
                Require(volume>1e-8f,"zero volume panel");
                // The rendered ribbon uses averaged Float32 tangents. Its
                // triangles can extend beyond both source segment rectangles.
                for(int face=0;face<Faces.Length;face+=3)
                for(int n=0;n<actualDeckIndices.Length;n+=3)
                {
                    Vector3 da=actualDeckVertices[actualDeckIndices[n]],db=actualDeckVertices[actualDeckIndices[n+1]],dc=actualDeckVertices[actualDeckIndices[n+2]];
                    Vector3 ca=vertices[b+Faces[face]],cb=vertices[b+Faces[face+1]],cc=vertices[b+Faces[face+2]];
                    if(Mathf.Max(ca.x,cb.x,cc.x)<Mathf.Min(da.x,db.x,dc.x)||Mathf.Min(ca.x,cb.x,cc.x)>Mathf.Max(da.x,db.x,dc.x)
                        ||Mathf.Max(ca.z,cb.z,cc.z)<Mathf.Min(da.z,db.z,dc.z)||Mathf.Min(ca.z,cb.z,cc.z)>Mathf.Max(da.z,db.z,dc.z))continue;
                    float sign=Mathf.Sign((db.x-da.x)*(dc.z-da.z)-(db.z-da.z)*(dc.x-da.x));
                    var polygon=new List<Vector3>{ca,cb,cc};var triangle=new[]{da,db,dc};
                    for(int edge=0;edge<3;edge++)
                    {
                        Vector3 l=triangle[edge],r=triangle[(edge+1)%3];
                        polygon=Clip(polygon,q=>sign*((r.x-l.x)*(q.z-l.z)-(r.z-l.z)*(q.x-l.x)));
                    }
                    double den=((double)db.x-da.x)*(dc.z-da.z)-((double)db.z-da.z)*(dc.x-da.x);
                    if(Math.Abs(den)<1e-12)continue;
                    foreach(Vector3 q in polygon)
                    {
                        double s=(((double)q.x-da.x)*(dc.z-da.z)-((double)q.z-da.z)*(dc.x-da.x))/den;
                        double t=(((double)db.x-da.x)*(q.z-da.z)-((double)db.z-da.z)*(q.x-da.x))/den;
                        double height=da.y+s*(db.y-da.y)+t*(dc.y-da.y);
                        Require(q.y<=height-(.12f+.005f)*profile.gain/160,"concrete lip intrudes into actual ribbon triangle");
                    }
                }
                // A concrete face may pass beneath the suspended deck. Every
                // part of that volume stays below the real structural soffit.
                for(int face=0;face<Faces.Length;face+=3)
                for(int n=1;n<deck.Length;n++)
                {
                    Vector3 l=deck[n-1].Vector,r=deck[n].Vector;
                    Vector2 direction=new Vector2(r.x-l.x,r.z-l.z);float length=direction.magnitude;
                    Require(length>.000001f,"repeated deck station");direction/=length;
                    Vector2 side=new Vector2(-direction.y,direction.x);
                    var polygon=new List<Vector3>{vertices[b+Faces[face]],vertices[b+Faces[face+1]],vertices[b+Faces[face+2]]};
                    polygon=Clip(polygon,q=>Vector2.Dot(new Vector2(q.x-l.x,q.z-l.z),direction));
                    polygon=Clip(polygon,q=>length-Vector2.Dot(new Vector2(q.x-l.x,q.z-l.z),direction));
                    polygon=Clip(polygon,q=>bridge.halfWidth-Vector2.Dot(new Vector2(q.x-l.x,q.z-l.z),side));
                    polygon=Clip(polygon,q=>bridge.halfWidth+Vector2.Dot(new Vector2(q.x-l.x,q.z-l.z),side));
                    foreach(Vector3 q in polygon)
                    {
                        float t=Vector2.Dot(new Vector2(q.x-l.x,q.z-l.z),direction)/length;
                        float level=Mathf.Lerp(l.y,r.y,t);
                        Require(q.y<=level-(.12f+.005f)*profile.gain/160,"concrete lip intrudes into deck or traffic");
                    }
                }
            }
        }
        private static float CoreDistance(RoaSectorSurface.Foundation f,float x,float z)=>f.shape=="ellipse"
            ?Mathf.Max(0,(new Vector2((x-f.x)/f.halfX,(z-f.z)/f.halfZ).magnitude-1)*Mathf.Min(f.halfX,f.halfZ))
            :new Vector2(Mathf.Max(0,Mathf.Abs(x-f.x)-f.halfX),Mathf.Max(0,Mathf.Abs(z-f.z)-f.halfZ)).magnitude;
        private static List<Vector3> Clip(List<Vector3> polygon,Func<Vector3,float> distance)
        {
            var result=new List<Vector3>();if(polygon.Count==0)return result;
            Vector3 a=polygon[polygon.Count-1];float da=distance(a);
            foreach(Vector3 b in polygon)
            {
                float db=distance(b);
                if((da>=0)!=(db>=0))result.Add(Vector3.LerpUnclamped(a,b,da/(da-db)));
                if(db>=0)result.Add(b);a=b;da=db;
            }
            return result;
        }
        public static void RibbonGeometry(RoaSectorSurface.Route route,out Vector3[] vertices,out int[] indices)
        {
            var source=route.points?.Length>1?route.points:new[]{route.a,route.b};var centres=new List<Vector3>();
            for(int j=1;j<source.Length;j++)
            {
                Vector3 a=source[j-1].Vector,b=source[j].Vector;
                int steps=Mathf.Max(1,Mathf.CeilToInt(new Vector2(b.x-a.x,b.z-a.z).magnitude/2));
                for(int k=j==1?0:1;k<=steps;k++)centres.Add(Vector3.Lerp(a,b,k/(float)steps));
            }
            vertices=new Vector3[centres.Count*2];var ids=new List<int>();
            for(int i=0;i<centres.Count;i++)
            {
                Vector3 centre=centres[i],direction=centres[Mathf.Min(i+1,centres.Count-1)]-centres[Mathf.Max(0,i-1)];direction.y=0;direction.Normalize();
                Vector3 normal=new Vector3(-direction.z,0,direction.x)*route.halfWidth;
                for(int side=0;side<2;side++){Vector3 point=centre+normal*(side==0?-1:1);point.y=centre.y;vertices[i*2+side]=point;}
                if(i<centres.Count-1)ids.AddRange(new[]{i*2,i*2+1,i*2+2,i*2+1,i*2+3,i*2+2});
            }
            indices=ids.ToArray();
        }
        public static Mesh[] Build(Transform parent,RoaSectorSurface.Profile profile,RoaSectorSurface.Route bridge,Material concrete,Vector3[] actualGroundVertices,int[] actualGroundIndices)
        {
            MeshData[] all=profile.solvedAbutmentRetainingMeshes;
            if(all!=null)Require(all.All(m=>m!=null&&(profile.bridges??Array.Empty<RoaSectorSurface.Route>()).Any(r=>r.id==m.bridge)),"mesh references an absent bridge");
            MeshData[] sources=all?.Where(m=>m.bridge==bridge.id).ToArray();
            if(sources==null||sources.Length==0)return Array.Empty<Mesh>();
            Require(parent!=null&&concrete!=null,"missing render owner or concrete material");
            Require(sources.Select(m=>m.id).Distinct().Count()==sources.Length,"duplicate panel owner");
            Mesh actualDeck=parent.Find("SectorBridge_"+bridge.id)?.GetComponent<MeshFilter>()?.sharedMesh;
            Require(actualDeck!=null,"missing actual rendered ribbon");
            foreach(var data in sources)Validate(profile,bridge,data,actualGroundVertices,actualGroundIndices,actualDeck.vertices,actualDeck.triangles);
            var meshes=new List<Mesh>();
            foreach(var data in sources)
            {
                string name="SolvedDryAbutment_"+data.id;
                var mesh=new Mesh{name=name,indexFormat=IndexFormat.UInt32};
                mesh.vertices=data.vertices.Select(v=>v.Vector).ToArray();mesh.triangles=data.indices;
                mesh.RecalculateNormals();mesh.RecalculateBounds();
                var go=new GameObject(name);go.transform.SetParent(parent,false);
                go.AddComponent<MeshFilter>().sharedMesh=mesh;
                go.AddComponent<MeshRenderer>().sharedMaterial=concrete;
                go.AddComponent<MeshCollider>().sharedMesh=mesh;meshes.Add(mesh);
            }
            return meshes.ToArray();
        }
    }
}
