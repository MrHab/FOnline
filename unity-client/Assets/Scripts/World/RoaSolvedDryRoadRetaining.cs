using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using UnityEngine;
using UnityEngine.Rendering;

namespace RealmOfAshes.World
{
    public static class RoaSolvedDryRoadRetaining
    {
        public const string RecipeSchema="roa.dryRoadCutRetaining.v1", Schema="roa.solvedDryRoadCutRetainingMesh.v1";
        [Serializable] public sealed class Recipe
        {
            public string schema,id;
            public bool retainRaisedFill;
            public string[] sourceRouteIds,sourceNativeFootingIds,sourceCivilFormationIds;
            public bool allowExistingFaceDressing;
            public bool nativeFootingUseSourceSoilFeather;
            public float stableSlope,minNewCutFullMetres,faceFrontCoverFullMetres,closedPrismEmbedFullMetres;
            public float toeEmbedFullMetres,toeWidthIntoRetainedGroundFullMetres,toeTopCoverFullMetres,sourceEarthworkNativeMetres,ownershipReachFullMetres;
            // Zero is the JsonUtility default for an absent optional authored field.
            public float nativeFootingConstructionReachFullMetres;
        }
        [Serializable] public sealed class Piece
        {
            public string id,component,kind;
            public string backMode;public float backDepth;public int toeBeamIndex=-1;
            public int beforeTriangleId,afterTriangleId,toeParentPanel=-1;
            public RoaSectorSurface.Point[] sourceBefore,sourceAfter,face,vertices;
        }
        [Serializable] public sealed class WholeToeBeamCertificate
        {public int parentPanel;public bool fill;public RoaSectorSurface.Point[] edge,quad;public float top,bottom;public double beforeMinimum,beforeMaximum,afterMinimum,afterMaximum;}
        [Serializable] public sealed class SurfaceDressingCertificate
        {
            public int beforeTriangleId,afterTriangleId;
            public RoaSectorSurface.Point[] sourceBefore,sourceAfter,overlap;
            public double area;
        }
        [Serializable] public sealed class MeshData
        {
            public string schema,id,ownerZoneId,sourceGroundHash,sourceProfileHash,recipeHash;
            public string beforeMeshHash,afterMeshHash,trafficHash,bearingsHash,geometryHash;
            public string beforeCaptureSHA256,afterCaptureSHA256,trafficCaptureSHA256,bearingsCaptureSHA256;
            public string sourceWaterMeshHash,actualWaterMeshHash;
            // The player receives the independently accepted Mesh resource, not the editor audit graph.
            public string deliverySchema,renderMeshHash,compactHeaderHash;
            public int bakedPieceCount;
            public string[] sourceRouteIds;
            public Piece[] pieces;
            public double requiredCutArea,coveredCutArea,requiredToeArea,coveredToeArea;
            public double requiredFillArea,coveredFillArea;
            public SurfaceDressingCertificate[] surfaceDressing;
            public WholeToeBeamCertificate[] toeBeams;
            public double surfaceDressingArea;
        }
        [Serializable] public sealed class NativeCollisionPart
        {
            public string meshHash,sourceRefHash;
            public bool surfaceOnly;
            public Vector3[] vertices;
            public int[] indices;
        }
        [Serializable] public sealed class ConvexVolume
        {
            public string id;
            public NativeCollisionPart[] actualNativeParts;
            public Vector3[] vertices;
            public int[] indices;
        }
        public static readonly int[] Faces={0,1,2,3,5,4,0,3,4,0,4,1,1,4,5,1,5,2,2,5,3,2,3,0};
        public static void Require(bool value,string message){if(!value)throw new InvalidOperationException("Dry road retaining: "+message);}
        public static bool Finite(float f)=>!float.IsNaN(f)&&!float.IsInfinity(f);
        public static RoaSectorSurface.Point Point(Vector3 v)=>new RoaSectorSurface.Point{x=v.x,z=v.z,h=v.y};
        public static void Text(BinaryWriter w,string s){byte[] b=System.Text.Encoding.UTF8.GetBytes(s??"");w.Write(b.Length);w.Write(b);}
        public static void Vectors(BinaryWriter w,IEnumerable<Vector3> rows){var a=rows.ToArray();w.Write(a.Length);foreach(var v in a){w.Write(v.x);w.Write(v.y);w.Write(v.z);}}
        public static string Hash(Action<BinaryWriter> write)
        {
            using(var h=SHA256.Create())using(var stream=new CryptoStream(Stream.Null,h,CryptoStreamMode.Write))using(var w=new BinaryWriter(stream))
            {write(w);w.Flush();stream.FlushFinalBlock();return BitConverter.ToString(h.Hash).Replace("-","").ToLowerInvariant();}
        }
        public static string MeshHash(Vector3[] v,int[] indices)=>Hash(w=>{Text(w,"roa.nativeIndexedMesh.v1");Vectors(w,v);w.Write(indices.Length);foreach(int i in indices)w.Write(i);});
        public static string RecipeHash(Recipe r)=>Hash(w=>{Text(w,r.schema);Text(w,r.id);w.Write(r.sourceRouteIds?.Length??0);foreach(string s in r.sourceRouteIds??Array.Empty<string>())Text(w,s);foreach(float f in new[]{r.stableSlope,r.minNewCutFullMetres,r.faceFrontCoverFullMetres,r.closedPrismEmbedFullMetres,r.toeEmbedFullMetres,r.toeWidthIntoRetainedGroundFullMetres,r.toeTopCoverFullMetres,r.sourceEarthworkNativeMetres,r.ownershipReachFullMetres})w.Write(f);if(r.retainRaisedFill)Text(w,"retainRaisedFill.v1");if(r.sourceNativeFootingIds?.Length>0){Text(w,"nativeFootingOwnership.v1");w.Write(r.sourceNativeFootingIds.Length);foreach(string id in r.sourceNativeFootingIds)Text(w,id);}if(r.nativeFootingConstructionReachFullMetres!=0){Text(w,"nativeFootingConstructionReach.v1");w.Write(r.nativeFootingConstructionReachFullMetres);}if(r.sourceCivilFormationIds?.Length>0){Text(w,"civilFormationOwnership.v1");w.Write(r.sourceCivilFormationIds.Length);foreach(string id in r.sourceCivilFormationIds)Text(w,id);}if(r.allowExistingFaceDressing)Text(w,"existingFaceMaterialDressing.v1");if(r.nativeFootingUseSourceSoilFeather)Text(w,"nativeFootingSourceSoilFeather.v1");});
        public static string VolumesHash(ConvexVolume[] rows)=>Hash(w=>{foreach(var r in rows??Array.Empty<ConvexVolume>()){Text(w,r.id);Vectors(w,r.vertices);w.Write(r.indices.Length);foreach(int i in r.indices)w.Write(i);if(r.actualNativeParts!=null){Text(w,"actualNativeCollisionParts.v1");w.Write(r.actualNativeParts.Length);foreach(var p in r.actualNativeParts){Require(p!=null&&IsDigest(p.meshHash)&&IsDigest(p.sourceRefHash)&&p.meshHash==MeshHash(p.vertices,p.indices),"changed actual native collision hash");Text(w,p.meshHash);Text(w,p.sourceRefHash);w.Write(p.surfaceOnly);}}}});
        public static string GeometryHash(MeshData m)=>Hash(w=>
        {
            foreach(string s in new[]{m.schema,m.id,m.ownerZoneId,m.sourceGroundHash,m.sourceProfileHash,m.recipeHash,m.beforeMeshHash,m.afterMeshHash,m.trafficHash,m.bearingsHash,m.beforeCaptureSHA256,m.afterCaptureSHA256,m.trafficCaptureSHA256,m.bearingsCaptureSHA256,m.sourceWaterMeshHash,m.actualWaterMeshHash})Text(w,s);
            w.Write(m.sourceRouteIds?.Length??0);foreach(string s in m.sourceRouteIds??Array.Empty<string>())Text(w,s);
            w.Write(m.requiredCutArea);w.Write(m.coveredCutArea);w.Write(m.requiredToeArea);w.Write(m.coveredToeArea);
            w.Write(m.pieces?.Length??0);foreach(var p in m.pieces??Array.Empty<Piece>())
            {Text(w,p.id);Text(w,p.component);Text(w,p.kind);w.Write(p.beforeTriangleId);w.Write(p.afterTriangleId);w.Write(p.toeParentPanel);foreach(var a in new[]{p.sourceBefore,p.sourceAfter,p.face,p.vertices})Vectors(w,(a??Array.Empty<RoaSectorSurface.Point>()).Select(v=>v.Vector));if(!string.IsNullOrEmpty(p.backMode)){Text(w,"panelBackMode.v1");Text(w,p.backMode);w.Write(p.backDepth);}if(p.kind=="toeBeam"||p.kind=="fillToeBeam"){Text(w,"wholeBeamPiece.v1");w.Write(p.toeBeamIndex);}}
            if(m.requiredFillArea!=0||m.coveredFillArea!=0||m.pieces?.Any(p=>p.kind=="fill"||p.kind=="fillToe")==true){Text(w,"raisedFillCoverage.v1");w.Write(m.requiredFillArea);w.Write(m.coveredFillArea);}
            if(m.toeBeams?.Length>0){Text(w,"buriedWholeToeBeams.v1");w.Write(m.toeBeams.Length);foreach(var c in m.toeBeams){w.Write(c.parentPanel);w.Write(c.fill);Vectors(w,c.edge.Select(q=>q.Vector));Vectors(w,c.quad.Select(q=>q.Vector));w.Write(c.top);w.Write(c.bottom);w.Write(c.beforeMinimum);w.Write(c.beforeMaximum);w.Write(c.afterMinimum);w.Write(c.afterMaximum);}}
            if(m.surfaceDressing?.Length>0||m.surfaceDressingArea!=0){Text(w,"existingFaceMaterialDressing.v1");w.Write(m.surfaceDressingArea);w.Write(m.surfaceDressing?.Length??0);foreach(var c in m.surfaceDressing??Array.Empty<SurfaceDressingCertificate>()){w.Write(c.beforeTriangleId);w.Write(c.afterTriangleId);foreach(var a in new[]{c.sourceBefore,c.sourceAfter,c.overlap})Vectors(w,a.Select(q=>q.Vector));w.Write(c.area);}}
        });
        // Each heel fragment is clipped to one genuine BEFORE triangle. Its
        // horizontal base lies below both the beam top and every original-soil
        // vertex of that footprint, rather than hanging inside newly added fill.
        public static float FillHeelBase(Vector3[] original,Vector3[] face,float embed)
            =>Mathf.Min(face.Min(q=>q.y),face.Min(q=>(float)Height(original,q)))-embed;
        public static Vector3[] Triangle(Vector3[] v,int[] ids,int triangle)
        {Require(triangle>=0&&triangle<ids.Length/3,"missing original triangle");return new[]{v[ids[triangle*3]],v[ids[triangle*3+1]],v[ids[triangle*3+2]]};}
        public static void Original(RoaSectorSurface.Point[] source,Vector3[] v,int[] ids,int triangle)
        {
            Require(source?.Length==3,"missing indexed source triple");var actual=Triangle(v,ids,triangle);var used=new bool[3];
            foreach(var q in source){int k=Array.FindIndex(actual,a=>a.Equals(q.Vector));Require(k>=0&&!used[k],"forged or repeated original indexed source vertex");used[k]=true;}
        }
        public static double CrossXZ(Vector3 a,Vector3 b,Vector3 c)=>((double)b.x-a.x)*(c.z-a.z)-((double)b.z-a.z)*(c.x-a.x);
        public static Vector3 SourceAfterUnitNormal(Vector3[] source)
        {
            Require(source?.Length==3,"missing actual source AFTER plane");
            Vector3 cross=Vector3.Cross(source[1]-source[0],source[2]-source[0]);float magnitude=cross.magnitude;
            Require(Finite(cross.x)&&Finite(cross.y)&&Finite(cross.z)&&Finite(magnitude)&&magnitude>0&&cross.y!=0,"degenerate actual source AFTER plane");
            if(cross.y<0)cross=-cross;return cross/magnitude;
        }
        public static double Height(Vector3[] t,Vector3 p)
        {
            double den=CrossXZ(t[0],t[1],t[2]);Require(Math.Abs(den)>1e-14,"vertical/degenerate ground triangle");
            double u=CrossXZ(t[0],p,t[2])/den,v=CrossXZ(t[0],t[1],p)/den;return t[0].y+u*(t[1].y-t[0].y)+v*(t[2].y-t[0].y);
        }
        public static List<Vector3> Clip(List<Vector3> p,Func<Vector3,double> distance)
        {
            var result=new List<Vector3>();if(p.Count==0)return result;var a=p[p.Count-1];double da=distance(a);
            foreach(var b in p){double db=distance(b);if((da>=0)!=(db>=0))result.Add(Vector3.LerpUnclamped(a,b,(float)(da/(da-db))));if(db>=0)result.Add(b);a=b;da=db;}return result;
        }
        public static List<Vector3> OverlapXZ(IEnumerable<Vector3> subject,Vector3[] triangle)
        {
            var p=subject.ToList();double sign=Math.Sign(CrossXZ(triangle[0],triangle[1],triangle[2]));
            for(int i=0;i<3;i++){var a=triangle[i];var b=triangle[(i+1)%3];p=Clip(p,q=>sign*CrossXZ(a,b,q));}return p;
        }
        public static double AreaXZ(IList<Vector3> p){double a=0;for(int i=1;i+1<p.Count;i++)a+=Math.Abs(CrossXZ(p[0],p[i],p[i+1]))*.5;return a;}
        // Coverage is a planar partition proof on the genuine Float32 inputs.
        // Keep the actual wet-intersection geometry below on its original path.
        public static double ProjectedCoverageArea(Vector3[] polygon,Vector3[] triangle=null)
        {
            if(polygon.Length<3)return 0;Vector3 origin=polygon[0];
            (double x,double z) P(Vector3 q)=>((double)q.x-origin.x,(double)q.z-origin.z);
            double Cross((double x,double z) a,(double x,double z) b,(double x,double z) c)=>(b.x-a.x)*(c.z-a.z)-(b.z-a.z)*(c.x-a.x);
            var points=polygon.Select(P).ToList();
            if(triangle!=null)
            {
                var t=triangle.Select(P).ToArray();double sign=Math.Sign(Cross(t[0],t[1],t[2]));if(sign==0)return 0;
                for(int edge=0;edge<3;edge++)
                {
                    if(points.Count==0)return 0;var a=t[edge];var b=t[(edge+1)%3];var clipped=new List<(double x,double z)>();var previous=points[points.Count-1];double previousDistance=sign*Cross(a,b,previous);
                    foreach(var current in points)
                    {
                        double distance=sign*Cross(a,b,current);
                        if((previousDistance>=0)!=(distance>=0)){double fraction=previousDistance/(previousDistance-distance);clipped.Add((previous.x+(current.x-previous.x)*fraction,previous.z+(current.z-previous.z)*fraction));}
                        if(distance>=0)clipped.Add(current);previous=current;previousDistance=distance;
                    }
                    points=clipped;
                }
            }
            double area=0;for(int i=1;i+1<points.Count;i++)area+=Math.Abs(Cross(points[0],points[i],points[i+1]))*.5;return area;
        }
        public sealed class FootprintTerrainRange
        {public double minimum=double.PositiveInfinity,maximum=double.NegativeInfinity,required,covered;}
        // All extrema of each genuine affine facet occur on its clipped polygon vertices.
        // Coverage and clipping use the same local double frame on original Float32 coordinates.
        public static FootprintTerrainRange TerrainRange(IndexedMesh mesh,Vector3[] polygon)
        {
            var range=new FootprintTerrainRange{required=ProjectedCoverageArea(polygon)};Require(range.required>1e-12,"degenerate whole beam footprint");Vector3 origin=polygon[0];
            (double x,double z) P(Vector3 q)=>((double)q.x-origin.x,(double)q.z-origin.z);
            double Cross((double x,double z) a,(double x,double z) b,(double x,double z) c)=>(b.x-a.x)*(c.z-a.z)-(b.z-a.z)*(c.x-a.x);
            foreach(int id in mesh.Near(polygon))
            {
                var triangle=mesh.Face(id);var t=triangle.Select(P).ToArray();double denominator=Cross(t[0],t[1],t[2]);if(denominator==0)continue;double sign=Math.Sign(denominator);var points=polygon.Select(P).ToList();
                for(int edge=0;edge<3&&points.Count>0;edge++)
                {
                    var a=t[edge];var b=t[(edge+1)%3];var clipped=new List<(double x,double z)>();var previous=points[points.Count-1];double pd=sign*Cross(a,b,previous);
                    foreach(var current in points){double d=sign*Cross(a,b,current);if((pd>=0)!=(d>=0)){double f=pd/(pd-d);clipped.Add((previous.x+(current.x-previous.x)*f,previous.z+(current.z-previous.z)*f));}if(d>=0)clipped.Add(current);previous=current;pd=d;}points=clipped;
                }
                double area=0;for(int i=1;i+1<points.Count;i++)area+=Math.Abs(Cross(points[0],points[i],points[i+1]))*.5;range.covered+=area;if(area==0)continue;
                foreach(var q in points){double a=Cross(t[1],t[2],q)/denominator,b=Cross(t[2],t[0],q)/denominator,c=1-a-b,h=a*triangle[0].y+b*triangle[1].y+c*triangle[2].y;range.minimum=Math.Min(range.minimum,h);range.maximum=Math.Max(range.maximum,h);}
            }
            Require(!double.IsNaN(range.minimum)&&!double.IsInfinity(range.minimum)&&!double.IsNaN(range.maximum)&&!double.IsInfinity(range.maximum)&&Math.Abs(range.covered-range.required)<=Math.Max(1e-6,range.required*1e-5),"whole beam leaves genuine indexed soil domain");return range;
        }
        // A strictly positive interval on every genuine separating axis proves
        // positive volume. This has no contact padding and no Unity normalization clamp.
        public static bool PositivePrismIntersection(Vector3[] first,Vector3[] second)
        {
            (double x,double y,double z) V(Vector3 p)=>(p.x,p.y,p.z);
            (double x,double y,double z) Sub((double x,double y,double z) a,(double x,double y,double z) b)=>(a.x-b.x,a.y-b.y,a.z-b.z);
            (double x,double y,double z) Cross((double x,double y,double z) a,(double x,double y,double z) b)=>(a.y*b.z-a.z*b.y,a.z*b.x-a.x*b.z,a.x*b.y-a.y*b.x);
            double Dot((double x,double y,double z) a,(double x,double y,double z) b)=>a.x*b.x+a.y*b.y+a.z*b.z;
            var a=first.Select(V).ToArray();var b=second.Select(V).ToArray();var axes=new List<(double x,double y,double z)>();var ae=new List<(double x,double y,double z)>();var be=new List<(double x,double y,double z)>();
            void Features((double x,double y,double z)[] points,List<(double x,double y,double z)> edges){for(int i=0;i<Faces.Length;i+=3){var x=points[Faces[i]];var y=points[Faces[i+1]];var z=points[Faces[i+2]];axes.Add(Cross(Sub(y,x),Sub(z,x)));edges.Add(Sub(y,x));edges.Add(Sub(z,y));edges.Add(Sub(x,z));}}
            Features(a,ae);Features(b,be);foreach(var x in ae)foreach(var y in be)axes.Add(Cross(x,y));
            foreach(var axis in axes){if(axis.x==0&&axis.y==0&&axis.z==0)continue;double alo=double.PositiveInfinity,ahi=double.NegativeInfinity,blo=double.PositiveInfinity,bhi=double.NegativeInfinity;foreach(var p in a){double n=Dot(p,axis);alo=Math.Min(alo,n);ahi=Math.Max(ahi,n);}foreach(var p in b){double n=Dot(p,axis);blo=Math.Min(blo,n);bhi=Math.Max(bhi,n);}if(Math.Min(ahi,bhi)<=Math.Max(alo,blo))return false;}return true;
        }
        private static bool BeamKind(Piece piece)=>piece.kind=="toeBeam"||piece.kind=="fillToeBeam";
        private static bool OnActualEdge(Vector3 p,Vector3 a,Vector3 b){var d=b-a;float t=Vector3.Dot(p-a,d)/d.sqrMagnitude;return t>=-1e-5&&t<=1+1e-5&&Vector3.Distance(p,a+d*t)<=2e-5;}
        public static Vector3[] WholeBeamQuad(Vector3 a,Vector3 b,Vector3 normal,Recipe r,float scale)
        {
            var into=new Vector3(-normal.x,0,-normal.z).normalized;Require(into.sqrMagnitude>.9f,"missing whole beam retained side");return new[]{a-into*(2*r.faceFrontCoverFullMetres*scale),b-into*(2*r.faceFrontCoverFullMetres*scale),b+into*r.toeWidthIntoRetainedGroundFullMetres*scale,a+into*r.toeWidthIntoRetainedGroundFullMetres*scale};
        }
        public static Vector3[] EdgePerpendicularWholeBeamQuad(Vector3 a,Vector3 b,Vector3[] parentFace,Recipe r,float scale)
        {
            Require(parentFace?.Length==3,"missing actual footing parent face");
            double dx=(double)b.x-a.x,dz=(double)b.z-a.z,length=Math.Sqrt(dx*dx+dz*dz);
            Require(!double.IsNaN(length)&&!double.IsInfinity(length)&&length>0,"zero/nonfinite projected footing edge");
            var into=new Vector3((float)(-dz/length),0,(float)(dx/length));
            double side=parentFace.Sum(q=>((double)q.x-a.x)*into.x+((double)q.z-a.z)*into.z);
            Require(!double.IsNaN(side)&&!double.IsInfinity(side)&&side!=0,"parent has no retained side of footing edge");
            if(side<0)into=-into;
            return new[]{a-into*(2*r.faceFrontCoverFullMetres*scale),b-into*(2*r.faceFrontCoverFullMetres*scale),b+into*r.toeWidthIntoRetainedGroundFullMetres*scale,a+into*r.toeWidthIntoRetainedGroundFullMetres*scale};
        }

        public static Vector3[][] WholeBeamPrisms(Vector3[] quad,float top,float bottom)
        {
            var q=quad.Select(v=>new Vector3(v.x,top,v.z)).ToArray();return new[]{new[]{q[0],q[1],q[2]},new[]{q[0],q[2],q[3]}}.Select(t=>{if(Vector3.Cross(t[1]-t[0],t[2]-t[0]).y<0)Array.Reverse(t);return t.Concat(t.Select(v=>new Vector3(v.x,bottom,v.z))).ToArray();}).ToArray();
        }
        private static void ValidateWholeBeams(RoaSectorSurface.Profile p,Recipe r,MeshData m,IndexedMesh before,IndexedMesh after,RoaSectorSurface.Foundation[] nativeFootings,RoaSectorSurface.Foundation[] civilFootings)
        {
            var certificates=m.toeBeams??Array.Empty<WholeToeBeamCertificate>();float scale=p.gain/160;double total=0;var used=new HashSet<int>();var partsByIndex=m.pieces.Select((piece,i)=>new{piece,i}).Where(row=>BeamKind(row.piece)).GroupBy(row=>row.piece.toeBeamIndex).ToDictionary(group=>group.Key,group=>group.ToArray());
            for(int index=0;index<certificates.Length;index++)
            {
                var c=certificates[index];Require(c!=null&&c.parentPanel>=0&&c.parentPanel<m.pieces.Length&&c.quad?.Length==4&&c.edge?.Length==2&&Finite(c.top)&&Finite(c.bottom)&&c.bottom<c.top,"invalid whole beam certificate");var parent=m.pieces[c.parentPanel];Require(parent.kind==(c.fill?"fill":"cut"),"whole beam foreign parent");
                var edge=c.edge.Select(q=>q.Vector).ToArray();var face=parent.face.Select(q=>q.Vector).ToArray();Require(Enumerable.Range(0,3).Any(i=>OnActualEdge(edge[0],face[i],face[(i+1)%3])&&OnActualEdge(edge[1],face[i],face[(i+1)%3]))&&Vector3.Distance(edge[0],edge[1])>=1e-5f,"whole beam edge is not actual parent boundary");
                var quad=c.quad.Select(q=>q.Vector).ToArray();var expected=WholeBeamQuad(edge[0],edge[1],SourceAfterUnitNormal(parent.sourceAfter.Select(q=>q.Vector).ToArray()),r,scale);Require(quad.SequenceEqual(expected)||quad.SequenceEqual(EdgePerpendicularWholeBeamQuad(edge[0],edge[1],parent.face.Select(q=>q.Vector).ToArray(),r,scale)),"whole beam width/edge differs from source");
                var br=TerrainRange(before,quad);var ar=TerrainRange(after,quad);Require(c.beforeMinimum==br.minimum&&c.beforeMaximum==br.maximum&&c.afterMinimum==ar.minimum&&c.afterMaximum==ar.maximum,"whole beam terrain extrema changed");
                Require(c.top<=ar.minimum-r.toeTopCoverFullMetres*scale+1e-5&&c.bottom<=Math.Min(Math.Min(br.minimum,ar.minimum),c.top)-r.toeEmbedFullMetres*scale+1e-5&&br.maximum-c.bottom<=r.sourceEarthworkNativeMetres+1e-4,"whole beam top/base lacks soil cover or exceeds excavation budget");
                var prisms=WholeBeamPrisms(quad,c.top,c.bottom);Require(partsByIndex.TryGetValue(index,out var parts)&&parts.Length==2,"whole beam is not exactly two closed prisms");
                for(int j=0;j<2;j++)
                {
                    var row=parts[j];var piece=row.piece;Require(used.Add(row.i)&&piece.toeParentPanel==c.parentPanel&&piece.component==parent.component&&piece.kind==(c.fill?"fillToeBeam":"toeBeam")&&piece.beforeTriangleId==-1&&piece.afterTriangleId==-1&&(piece.sourceBefore==null||piece.sourceBefore.Length==0)&&(piece.sourceAfter==null||piece.sourceAfter.Length==0),"whole beam falsely claims single soil facet");
                    var vertices=piece.vertices?.Select(v=>v.Vector).ToArray();Require(vertices!=null&&vertices.SequenceEqual(prisms[j])&&piece.face?.Length==3&&piece.face.Select(v=>v.Vector).SequenceEqual(vertices.Take(3)),"whole beam prism differs from complete quad");Require(vertices.All(v=>Finite(v.x)&&Finite(v.y)&&Finite(v.z)&&Mathf.Abs(v.x)<=p.width/2+1e-4f&&Mathf.Abs(v.z)<=p.depth/2+1e-4f)&&WithinDeclaredConstructionOwnership(p,r,vertices,nativeFootings,civilFootings),"whole beam leaves native owner/declared construction");
                    after.CoveredBelow(vertices.Take(3).ToArray(),r.toeTopCoverFullMetres*scale);after.CoveredBelow(vertices.Skip(3).ToArray(),.05f*scale);before.CoveredBelow(vertices.Skip(3).ToArray(),.05f*scale);before.WithinExcavationBudget(vertices.Skip(3).ToArray(),r.sourceEarthworkNativeMetres);

                }Require(prisms.Any(v=>PositivePrismIntersection(v,parent.vertices.Select(q=>q.Vector).ToArray())),"whole beam has no positive-volume parent contact");total+=ProjectedCoverageArea(quad);
            }
            Require(m.pieces.Count(BeamKind)==used.Count,"unbound whole beam piece");if(certificates.Length>0)Require(Math.Abs(total-m.requiredToeArea)<=Math.Max(1e-7,total*1e-5),"whole beam authored coverage differs");
        }
        public sealed class IndexedMesh
        {
            public readonly Vector3[] vertices;public readonly int[] indices;public readonly string hash;
            private readonly Dictionary<Vector2Int,List<int>> cells=new Dictionary<Vector2Int,List<int>>();
            private const float Cell=8;
            // Broad phase only. Original clipping and all acceptance rules remain unchanged.
            private const double FloatUnit=1.1920928955078125e-7;
            private const double FineCell=.5;
            private readonly Dictionary<Vector2Int,List<int>> fineCells;
            private readonly List<int> fineFallback;
            private readonly int[] oldMinX,oldMaxX,oldMinZ,oldMaxZ;
            // A rejection certificate only. The original two clipping paths still decide every retained candidate.
            private struct EmptyInterval
            {
                public double lo,hi;
                public EmptyInterval(double a,double b){lo=a;hi=b;}
            }
            private static bool EmptyFinite(double v)=>!double.IsNaN(v)&&!double.IsInfinity(v);
            private static double EmptyDown(double v)
            {
                if(!EmptyFinite(v))return v;if(v==0)return -BitConverter.Int64BitsToDouble(1);
                long b=BitConverter.DoubleToInt64Bits(v);return BitConverter.Int64BitsToDouble(v>0?b-1:b+1);
            }
            private static double EmptyUp(double v)
            {
                if(!EmptyFinite(v))return v;if(v==0)return BitConverter.Int64BitsToDouble(1);
                long b=BitConverter.DoubleToInt64Bits(v);return BitConverter.Int64BitsToDouble(v>0?b+1:b-1);
            }
            private static float EmptyDown32(float v)
            {
                if(float.IsNaN(v)||float.IsInfinity(v))return v;if(v==0)return -BitConverter.Int32BitsToSingle(1);
                int b=BitConverter.SingleToInt32Bits(v);return BitConverter.Int32BitsToSingle(v>0?b-1:b+1);
            }
            private static float EmptyUp32(float v)
            {
                if(float.IsNaN(v)||float.IsInfinity(v))return v;if(v==0)return BitConverter.Int32BitsToSingle(1);
                int b=BitConverter.SingleToInt32Bits(v);return BitConverter.Int32BitsToSingle(v>0?b+1:b-1);
            }
            private static EmptyInterval EmptyPoint(double a)=>new EmptyInterval(a,a);
            private static EmptyInterval EmptySubtract(EmptyInterval a,EmptyInterval b)=>new EmptyInterval(EmptyDown(a.lo-b.hi),EmptyUp(a.hi-b.lo));
            private static EmptyInterval EmptyMultiply(EmptyInterval a,EmptyInterval b)
            {
                double aa=a.lo*b.lo,ab=a.lo*b.hi,ba=a.hi*b.lo,bb=a.hi*b.hi;
                return new EmptyInterval(EmptyDown(Math.Min(Math.Min(aa,ab),Math.Min(ba,bb))),EmptyUp(Math.Max(Math.Max(aa,ab),Math.Max(ba,bb))));
            }
            private static EmptyInterval EmptyFloatSubtract(EmptyInterval a,float b)
            {
                var d=EmptySubtract(a,EmptyPoint(b));
                return new EmptyInterval(EmptyDown32((float)d.lo),EmptyUp32((float)d.hi));
            }
            private static bool EmptyNegative(EmptyInterval d,int sign)
            {
                if(!EmptyFinite(d.lo)||!EmptyFinite(d.hi)||d.lo>d.hi)return false;
                return sign>0?d.hi<0:sign<0&&d.lo>0;
            }
            private static bool EmptyLegacyEdge(Vector3 a,Vector3 b,int sign,EmptyInterval x,EmptyInterval z)
            {
                var dx=EmptySubtract(EmptyPoint(b.x),EmptyPoint(a.x));
                var dz=EmptySubtract(EmptyPoint(b.z),EmptyPoint(a.z));
                // CrossXZ deliberately has Float32 subtraction for the query operand, unlike the local-double path.
                return EmptyNegative(EmptySubtract(EmptyMultiply(dx,EmptyFloatSubtract(z,a.z)),EmptyMultiply(dz,EmptyFloatSubtract(x,a.x))),sign);
            }
            private static bool EmptyProjectedEdge(double ax,double az,double bx,double bz,int sign,EmptyInterval x,EmptyInterval z)
            {
                var dx=EmptySubtract(EmptyPoint(bx),EmptyPoint(ax));var dz=EmptySubtract(EmptyPoint(bz),EmptyPoint(az));
                return EmptyNegative(EmptySubtract(EmptyMultiply(dx,EmptySubtract(z,EmptyPoint(az))),EmptyMultiply(dz,EmptySubtract(x,EmptyPoint(ax)))),sign);
            }
            private bool FallbackProvablyEmpty(int id,Vector3[] polygon,double minX,double maxX,double minZ,double maxZ)
            {
                // Called only for supported finite query bounds after original bucket/soft-box membership.
                if(polygon==null||polygon.Length==0||!EmptyFinite(minX)||!EmptyFinite(maxX)||!EmptyFinite(minZ)||!EmptyFinite(maxZ)||minX>maxX||minZ>maxZ)return false;
                int at=id*3;var a=vertices[indices[at]];var b=vertices[indices[at+1]];var c=vertices[indices[at+2]];
                double originalSign=CrossXZ(a,b,c);if(!EmptyFinite(originalSign)||originalSign==0)return false;
                int legacySign=Math.Sign(originalSign);var x=new EmptyInterval(minX,maxX);var z=new EmptyInterval(minZ,maxZ);
                bool legacyEmpty=EmptyLegacyEdge(a,b,legacySign,x,z)||EmptyLegacyEdge(b,c,legacySign,x,z)||EmptyLegacyEdge(c,a,legacySign,x,z);
                if(!legacyEmpty)return false;
                if(polygon.Length<3)return true; // ProjectedCoverageArea's original early return is zero.
                var origin=polygon[0];
                double ax=(double)a.x-origin.x,az=(double)a.z-origin.z,bx=(double)b.x-origin.x,bz=(double)b.z-origin.z,cx=(double)c.x-origin.x,cz=(double)c.z-origin.z;
                // Preserve the local origin, expression order and independent sign of ProjectedCoverageArea/TerrainRange.
                double determinant=(bx-ax)*(cz-az)-(bz-az)*(cx-ax);
                if(!EmptyFinite(determinant))return false;if(determinant==0)return true;
                int projectedSign=Math.Sign(determinant);var localX=EmptySubtract(x,EmptyPoint(origin.x));var localZ=EmptySubtract(z,EmptyPoint(origin.z));
                return EmptyProjectedEdge(ax,az,bx,bz,projectedSign,localX,localZ)||EmptyProjectedEdge(bx,bz,cx,cz,projectedSign,localX,localZ)||EmptyProjectedEdge(cx,cz,ax,az,projectedSign,localX,localZ);
            }
            private void RecordFineBounds(int id,Bounds original)
            {
                oldMinX[id]=Mathf.FloorToInt(original.min.x/Cell);oldMaxX[id]=Mathf.FloorToInt(original.max.x/Cell);oldMinZ[id]=Mathf.FloorToInt(original.min.z/Cell);oldMaxZ[id]=Mathf.FloorToInt(original.max.z/Cell);
                if(fineCells==null)return;
                double a=softMinX[id],b=softMaxX[id],c=softMinZ[id],d=softMaxZ[id];
                if(double.IsInfinity(a)||double.IsInfinity(b)||double.IsInfinity(c)||double.IsInfinity(d)||double.IsNaN(a)||double.IsNaN(b)||double.IsNaN(c)||double.IsNaN(d)||Math.Max(Math.Max(Math.Abs(a),Math.Abs(b)),Math.Max(Math.Abs(c),Math.Abs(d)))>2000000){fineFallback.Add(id);return;}
                int x0=(int)Math.Floor(a/FineCell),x1=(int)Math.Floor(b/FineCell),z0=(int)Math.Floor(c/FineCell),z1=(int)Math.Floor(d/FineCell);
                if(((long)x1-x0+1)*((long)z1-z0+1)>4096){fineFallback.Add(id);return;}
                for(int x=x0;x<=x1;x++)for(int z=z0;z<=z1;z++){var key=new Vector2Int(x,z);if(!fineCells.TryGetValue(key,out var rows))fineCells[key]=rows=new List<int>();rows.Add(id);}
            }
            private void AddFineCandidate(HashSet<int> ids,int i,int x0,int x1,int z0,int z1,double a,double b,double c,double d,Vector3[] exactEmptyQuery=null)
            {
                // Exact membership in the original eight-metre bucket union.
                if(oldMinX[i]>x1||oldMaxX[i]<x0||oldMinZ[i]>z1||oldMaxZ[i]<z0)return;
                if(!(softMinX[i]>b||softMaxX[i]<a||softMinZ[i]>d||softMaxZ[i]<c))
                {
                    if(exactEmptyQuery!=null&&FallbackProvablyEmpty(i,exactEmptyQuery,a,b,c,d))return;
                    ids.Add(i);
                }
            }
            private readonly double[] softMinX,softMaxX,softMinZ,softMaxZ;
            private readonly double coordinateLimit,roundingPad;
            private readonly bool filterSupported;
            private void RecordSoftBounds(int id,Vector3[] t)
            {
                double minX=t.Min(q=>(double)q.x),maxX=t.Max(q=>(double)q.x),minZ=t.Min(q=>(double)q.z),maxZ=t.Max(q=>(double)q.z);
                double sx=maxX-minX,sz=maxZ-minZ;
                double signedArea=((double)t[1].x-t[0].x)*((double)t[2].z-t[0].z)-((double)t[1].z-t[0].z)*((double)t[2].x-t[0].x),area=Math.Abs(signedArea),oldArea=CrossXZ(t[0],t[1],t[2]);
                if(!filterSupported||area<=1e-14||double.IsNaN(oldArea)||double.IsInfinity(oldArea)||oldArea==0||Math.Sign(oldArea)!=Math.Sign(signedArea)){softMinX[id]=softMinZ[id]=double.NegativeInfinity;softMaxX[id]=softMaxZ[id]=double.PositiveInfinity;return;}
                // Clip uses >=0. CrossXZ nevertheless contains Float32 coordinate
                // subtractions. Bound those plus the double arithmetic explicitly.
                double delta=2*(coordinateLimit+roundingPad);
                double epsilon=(4*FloatUnit+8*2.2204460492503131e-16)*(sx+sz)*delta;
                if(area<=epsilon){softMinX[id]=softMinZ[id]=double.NegativeInfinity;softMaxX[id]=softMaxZ[id]=double.PositiveInfinity;return;}
                double e=epsilon/area,padX=3*e*sx+roundingPad,padZ=3*e*sz+roundingPad;
                softMinX[id]=minX-padX;softMaxX[id]=maxX+padX;softMinZ[id]=minZ-padZ;softMaxZ[id]=maxZ+padZ;
            }
            public IndexedMesh(Vector3[] v,int[] ix)
            {
                Require(v?.Length>0&&ix!=null&&ix.Length%3==0&&ix.All(i=>i>=0&&i<v.Length),"invalid native indexed mesh");
                Require(v.All(p=>Finite(p.x)&&Finite(p.y)&&Finite(p.z)),"nonfinite native mesh");vertices=v;indices=ix;hash=MeshHash(v,ix);
                int count=ix.Length/3;softMinX=new double[count];softMaxX=new double[count];softMinZ=new double[count];softMaxZ=new double[count];
                oldMinX=new int[count];oldMaxX=new int[count];oldMinZ=new int[count];oldMaxZ=new int[count];
                if(count>100000){fineCells=new Dictionary<Vector2Int,List<int>>();fineFallback=new List<int>();}
                double scale=Math.Max(1,v.Max(q=>Math.Max(Math.Abs((double)q.x),Math.Abs((double)q.z))));
                roundingPad=64*FloatUnit*scale;coordinateLimit=scale+roundingPad;filterSupported=scale<=1000000;
                for(int i=0;i<ix.Length/3;i++){var t=Triangle(v,ix,i);RecordSoftBounds(i,t);Bounds b=BoundsOf(t);RecordFineBounds(i,b);for(int x=Mathf.FloorToInt(b.min.x/Cell);x<=Mathf.FloorToInt(b.max.x/Cell);x++)for(int z=Mathf.FloorToInt(b.min.z/Cell);z<=Mathf.FloorToInt(b.max.z/Cell);z++){var key=new Vector2Int(x,z);if(!cells.TryGetValue(key,out var rows))cells[key]=rows=new List<int>();rows.Add(i);}}
            }
            public IEnumerable<int> Near(Vector3[] polygon)
            {
                bool filtered=filterSupported&&polygon.All(q=>Finite(q.x)&&Finite(q.z)&&Math.Abs((double)q.x)<=coordinateLimit&&Math.Abs((double)q.z)<=coordinateLimit);
                double qMinX=filtered?polygon.Min(q=>(double)q.x)-roundingPad:double.NegativeInfinity,qMaxX=filtered?polygon.Max(q=>(double)q.x)+roundingPad:double.PositiveInfinity;
                double qMinZ=filtered?polygon.Min(q=>(double)q.z)-roundingPad:double.NegativeInfinity,qMaxZ=filtered?polygon.Max(q=>(double)q.z)+roundingPad:double.PositiveInfinity;
                var ids=new HashSet<int>();Bounds b=BoundsOf(polygon);
                if(filtered&&fineCells!=null)
                {
                    int ox0=Mathf.FloorToInt(b.min.x/Cell),ox1=Mathf.FloorToInt(b.max.x/Cell),oz0=Mathf.FloorToInt(b.min.z/Cell),oz1=Mathf.FloorToInt(b.max.z/Cell);
                    int fx0=(int)Math.Floor(qMinX/FineCell),fx1=(int)Math.Floor(qMaxX/FineCell),fz0=(int)Math.Floor(qMinZ/FineCell),fz1=(int)Math.Floor(qMaxZ/FineCell);
                    for(int x=fx0;x<=fx1;x++)for(int z=fz0;z<=fz1;z++)if(fineCells.TryGetValue(new Vector2Int(x,z),out var fineRows))foreach(int i in fineRows)AddFineCandidate(ids,i,ox0,ox1,oz0,oz1,qMinX,qMaxX,qMinZ,qMaxZ);
                    foreach(int i in fineFallback)AddFineCandidate(ids,i,ox0,ox1,oz0,oz1,qMinX,qMaxX,qMinZ,qMaxZ,polygon);
                    return ids.OrderBy(i=>i);
                }
                // Outside coordinateLimit still uses the ORIGINAL coarse buckets.
                // A finite expanded-query certificate can reject only two-path empty candidates.
                bool coarseCertificate=filterSupported&&polygon.All(q=>Finite(q.x)&&Finite(q.z)&&Math.Abs((double)q.x)<=1000000&&Math.Abs((double)q.z)<=1000000);
                double coarsePad=coarseCertificate?64*FloatUnit*Math.Max(coordinateLimit,polygon.Max(q=>Math.Max(Math.Abs((double)q.x),Math.Abs((double)q.z)))):0;
                double coarseMinX=coarseCertificate?polygon.Min(q=>(double)q.x)-coarsePad:0,coarseMaxX=coarseCertificate?polygon.Max(q=>(double)q.x)+coarsePad:0;
                double coarseMinZ=coarseCertificate?polygon.Min(q=>(double)q.z)-coarsePad:0,coarseMaxZ=coarseCertificate?polygon.Max(q=>(double)q.z)+coarsePad:0;
                for(int x=Mathf.FloorToInt(b.min.x/Cell);x<=Mathf.FloorToInt(b.max.x/Cell);x++)for(int z=Mathf.FloorToInt(b.min.z/Cell);z<=Mathf.FloorToInt(b.max.z/Cell);z++)if(cells.TryGetValue(new Vector2Int(x,z),out var rows))foreach(int i in rows)
                    if(!filtered||!(softMinX[i]>qMaxX||softMaxX[i]<qMinX||softMinZ[i]>qMaxZ||softMaxZ[i]<qMinZ))
                    {
                        if(coarseCertificate&&FallbackProvablyEmpty(i,polygon,coarseMinX,coarseMaxX,coarseMinZ,coarseMaxZ))continue;
                        ids.Add(i);
                    }
                return ids.OrderBy(i=>i);
            }
            public Vector3[] Face(int id)=>Triangle(vertices,indices,id);
            public void CoveredBelow(Vector3[] face,float embed)
            {
                double covered=0,required=ProjectedCoverageArea(face);Require(required>1e-12,"degenerate buried footprint");
                foreach(int i in Near(face)){var t=Face(i);covered+=ProjectedCoverageArea(face,t);var clipped=OverlapXZ(face,t);if(AreaXZ(clipped)<1e-12)continue;foreach(var p in clipped)Require(p.y<=Height(t,p)-embed+1e-5,"concrete back/base detached from actual retained ground");}
                Require(Math.Abs(covered-required)<=Math.Max(1e-6,required*1e-5),"buried face leaves actual indexed ground domain");
            }
            public void WithinExcavationBudget(Vector3[] face,float budget)
            {
                double covered=0,required=ProjectedCoverageArea(face);foreach(int i in Near(face)){var t=Face(i);covered+=ProjectedCoverageArea(face,t);var clipped=OverlapXZ(face,t);if(AreaXZ(clipped)<1e-12)continue;foreach(var q in clipped)Require(Height(t,q)-q.y<=budget+1e-4,"concrete base/back excavation exceeds native budget");}
                Require(Math.Abs(covered-required)<=Math.Max(1e-6,required*1e-5),"BEFORE excavation domain is incomplete");
            }
        }
        public static Bounds BoundsOf(Vector3[] v){Require(v.Length>0,"empty volume");var b=new Bounds(v[0],Vector3.zero);foreach(var p in v)b.Encapsulate(p);return b;}
        public static bool Intersects(Vector3[] a,int[] ai,Vector3[] b,int[] bi)
        {
            if(!BoundsOf(a).Intersects(BoundsOf(b)))return false;
            var axes=new List<Vector3>();var ae=new List<Vector3>();var be=new List<Vector3>();
            void Features(Vector3[] v,int[] ix,List<Vector3> edges){for(int i=0;i<ix.Length;i+=3){Vector3 x=v[ix[i]],y=v[ix[i+1]],z=v[ix[i+2]];axes.Add(Vector3.Cross(y-x,z-x));edges.Add(y-x);edges.Add(z-y);edges.Add(x-z);}}
            Features(a,ai,ae);Features(b,bi,be);foreach(var x in ae)foreach(var y in be)axes.Add(Vector3.Cross(x,y));
            foreach(var axis in axes){if(axis.sqrMagnitude<1e-16f)continue;Vector3 n=axis.normalized;float alo=float.PositiveInfinity,ahi=float.NegativeInfinity,blo=alo,bhi=ahi;foreach(var v in a){float x=Vector3.Dot(v,n);alo=Mathf.Min(alo,x);ahi=Mathf.Max(ahi,x);}foreach(var v in b){float x=Vector3.Dot(v,n);blo=Mathf.Min(blo,x);bhi=Mathf.Max(bhi,x);}if(ahi<blo-1e-6f||bhi<alo-1e-6f)return false;}return true;
        }
        public static int[] ConnectedPrisms(Piece[] pieces)
        {
            var roots=Enumerable.Range(0,pieces.Length).ToArray();int Root(int k){while(roots[k]!=k){roots[k]=roots[roots[k]];k=roots[k];}return k;}
            var cells=new Dictionary<Vector3Int,List<int>>();var vertices=pieces.Select(p=>p.vertices.Select(q=>q.Vector).ToArray()).ToArray();var rawBounds=new Bounds[pieces.Length];
            for(int i=0;i<pieces.Length;i++)
            {
                rawBounds[i]=BoundsOf(vertices[i]);Bounds b=rawBounds[i];b.Expand(.00001f);var candidates=new HashSet<int>();var keys=new List<Vector3Int>();
                for(int x=Mathf.FloorToInt(b.min.x/4);x<=Mathf.FloorToInt(b.max.x/4);x++)for(int y=Mathf.FloorToInt(b.min.y/4);y<=Mathf.FloorToInt(b.max.y/4);y++)for(int z=Mathf.FloorToInt(b.min.z/4);z<=Mathf.FloorToInt(b.max.z/4);z++){var key=new Vector3Int(x,y,z);keys.Add(key);if(cells.TryGetValue(key,out var rows))foreach(int id in rows)candidates.Add(id);}
                foreach(int j in candidates)if(Root(i)!=Root(j)&&rawBounds[i].Intersects(rawBounds[j])&&Intersects(vertices[i],Faces,vertices[j],Faces))roots[Root(i)]=Root(j);
                foreach(var key in keys){if(!cells.TryGetValue(key,out var rows))cells[key]=rows=new List<int>();rows.Add(i);}
            }
            for(int i=0;i<roots.Length;i++)roots[i]=Root(i);return roots;
        }
        public static RoaSectorSurface.Foundation[] NativeOwnershipFootings(RoaSectorSurface.Profile p,Recipe r)
        {
            var ids=r.sourceNativeFootingIds??Array.Empty<string>();float work=r.nativeFootingConstructionReachFullMetres*(p.gain/160);Require(Finite(r.nativeFootingConstructionReachFullMetres)&&(r.nativeFootingConstructionReachFullMetres==0||(r.nativeFootingConstructionReachFullMetres>0&&r.nativeFootingConstructionReachFullMetres<=r.ownershipReachFullMetres&&Finite(work)&&work>0&&ids.Length>0)),"invalid authored parcel construction reach");Require(!r.nativeFootingUseSourceSoilFeather||(work>0&&ids.Length>0),"source soil feather requires explicit selected parcel work");if(ids.Length==0)return Array.Empty<RoaSectorSurface.Foundation>();
            Require(ids.All(id=>!string.IsNullOrEmpty(id))&&ids.SequenceEqual(ids.Distinct().OrderBy(id=>id,StringComparer.Ordinal)),"unordered/duplicate measured parcel ownership");var result=new List<RoaSectorSurface.Foundation>();
            foreach(string id in ids)
            {
                var rows=(p.foundations??Array.Empty<RoaSectorSurface.Foundation>()).Where(f=>!f.foreign&&f.id==id).ToArray();Require(rows.Length==1,"missing/foreign measured parcel ownership "+id);var f=rows[0];
                Require(f.nativeRoot&&f.urbanSupport&&f.afterHydro&&(work>0||f.afterRoads)&&!f.fillWater&&!f.cutOnly&&f.shape=="polygon"&&f.points?.Length>=3&&Finite(f.height)&&Finite(f.blend)&&f.blend>=0&&(work>0||f.blend<=r.ownershipReachFullMetres*(p.gain/160)),"invalid bounded measured parcel ownership "+id);
                Require(f.points.All(q=>q!=null&&Finite(q.x)&&Finite(q.z)),"nonfinite measured parcel polygon");Require(f.points.Select(q=>new Vector2(q.x,q.z)).Distinct().Count()==f.points.Length,"repeated measured parcel corner");double area=0;
                for(int i=0;i<f.points.Length;i++){var a=f.points[i];var b=f.points[(i+1)%f.points.Length];Require(a.x!=b.x||a.z!=b.z,"duplicate measured parcel corner");area+=(double)a.x*b.z-(double)a.z*b.x;bool positive=false,negative=false;foreach(var c in f.points){double cross=((double)b.x-a.x)*((double)c.z-a.z)-((double)b.z-a.z)*((double)c.x-a.x);positive|=cross>1e-9;negative|=cross< -1e-9;}Require(!(positive&&negative),"nonconvex measured parcel ownership");}
                Require(Math.Abs(area)>1e-8,"degenerate measured parcel ownership");result.Add(f);
            }
            return result.ToArray();
        }
        private static double NativeParcelDistance(RoaSectorSurface.Foundation f,Vector3 q)
        {
            double minimum=double.PositiveInfinity;bool positive=false,negative=false;
            for(int i=0;i<f.points.Length;i++)
            {
                var a=f.points[i];var b=f.points[(i+1)%f.points.Length];double dx=(double)b.x-a.x,dz=(double)b.z-a.z,px=(double)q.x-a.x,pz=(double)q.z-a.z,cross=dx*pz-dz*px;positive|=cross>0;negative|=cross<0;double n=dx*dx+dz*dz,t=n>0?Math.Max(0,Math.Min(1,(px*dx+pz*dz)/n)):0,x=px-dx*t,z=pz-dz*t;minimum=Math.Min(minimum,x*x+z*z);
            }
            return positive&&negative?Math.Sqrt(minimum):0;
        }
        // A convex measured core Minkowski-summed with its authored finite
        // feather is convex. ALL prism vertices in ONE parcel prove the whole
        // closed prism; vertices in separate parcels cannot bridge a gap.
        public static bool OwnedBySourceNativeFooting(RoaSectorSurface.Foundation[] footings,Vector3[] polygon,float constructionReach=0,bool useSourceSoilFeather=false)
        {
            if(footings==null||footings.Length==0)return false;
            Require(polygon?.Length>=3&&polygon.All(v=>Finite(v.x)&&Finite(v.y)&&Finite(v.z)),"invalid measured parcel prism");
            foreach(var f in footings){float reach=constructionReach>0?constructionReach:f.blend;if(useSourceSoilFeather)reach=Mathf.Max(reach,f.blend);if(polygon.All(q=>NativeParcelDistance(f,q)<=reach+1e-5))return true;}return false;
        }
        // Each accepted civil subdomain is convex: one certified actual convex
        // core, one real circle or one edge capsule. No concave hull is filled.
        public static float CivilConstructionAllowance(RoaSectorSurface.Profile p,Recipe r)
            =>(r.toeWidthIntoRetainedGroundFullMetres+r.closedPrismEmbedFullMetres+r.faceFrontCoverFullMetres)*(p.gain/160);
        public static RoaSectorSurface.Foundation[] CivilOwnershipFootings(RoaSectorSurface.Profile p,Recipe r)
        {
            var ids=r.sourceCivilFormationIds??Array.Empty<string>();Require(ids.SequenceEqual(ids.Distinct().OrderBy(id=>id,StringComparer.Ordinal))&&ids.All(id=>!string.IsNullOrEmpty(id)),"unordered/duplicate civil formation ownership");
            float allowance=CivilConstructionAllowance(p,r);Require(Finite(allowance)&&allowance>0,"invalid civil working dimensions");
            return ids.Select(id=>{var rows=(p.foundations??Array.Empty<RoaSectorSurface.Foundation>()).Where(f=>!f.foreign&&f.id==id).ToArray();Require(rows.Length==1,"missing/foreign civil formation "+id);var f=rows[0];
                Require(!f.nativeRoot&&!f.urbanSupport&&f.afterRoads&&!f.cutOnly&&Finite(f.height)&&Finite(f.blend)&&f.blend>=0&&Finite(f.blend+allowance),"invalid authored civil formation "+id);
                if(f.shape=="ellipse")Require(Finite(f.x)&&Finite(f.z)&&Finite(f.halfX)&&f.halfX>0&&f.halfX==f.halfZ&&Finite(f.halfX+f.blend+allowance),"unsupported noncircular civil formation "+id);
                else{Require(f.shape=="polygon"&&f.points?.Length>=3&&f.points.All(q=>q!=null&&Finite(q.x)&&Finite(q.z)),"invalid actual civil polygon "+id);double area=0;for(int i=0;i<f.points.Length;i++){var a=f.points[i];var b=f.points[(i+1)%f.points.Length];Require(a.x!=b.x||a.z!=b.z,"duplicate civil edge "+id);area+=(double)a.x*b.z-(double)a.z*b.x;}Require(Math.Abs(area)>1e-8,"degenerate actual civil polygon "+id);}
                return f;}).ToArray();
        }
        private static bool ConvexCivilCoreContains(RoaSectorSurface.Foundation f,Vector3[] polygon)
        {
            // A positive certificate on the actual polygon, never its convex hull.
            if(f.points.Select(q=>new Vector2(q.x,q.z)).Distinct().Count()!=f.points.Length)return false;
            double area=0;for(int i=0;i<f.points.Length;i++){var a=f.points[i];var b=f.points[(i+1)%f.points.Length];area+=(double)a.x*b.z-(double)a.z*b.x;}
            if(area==0)return false;double sign=Math.Sign(area);
            for(int i=0;i<f.points.Length;i++)
            {
                var a=f.points[i];var b=f.points[(i+1)%f.points.Length];double dx=(double)b.x-a.x,dz=(double)b.z-a.z;
                if(f.points.Any(q=>sign*(dx*((double)q.z-a.z)-dz*((double)q.x-a.x))<0))return false;
                if(polygon.Any(q=>sign*(dx*((double)q.z-a.z)-dz*((double)q.x-a.x))<0))return false;
            }return true;
        }
        public static bool OwnedBySourceCivilFormation(RoaSectorSurface.Foundation[] footings,Vector3[] polygon,float allowance)
        {
            if(footings==null||footings.Length==0)return false;Require(polygon?.Length>=3&&polygon.All(q=>Finite(q.x)&&Finite(q.y)&&Finite(q.z)),"invalid civil construction prism");
            foreach(var f in footings)
            {
                float radius=f.blend+allowance;
                if(f.shape=="ellipse"){double limit=(double)(f.halfX+radius)+1e-5;if(polygon.All(q=>{double x=(double)q.x-f.x,z=(double)q.z-f.z;return x*x+z*z<=limit*limit;}))return true;}
                else if(ConvexCivilCoreContains(f,polygon))return true;
                else for(int i=0;i<f.points.Length;i++){var a=f.points[i];var b=f.points[(i+1)%f.points.Length];double dx=(double)b.x-a.x,dz=(double)b.z-a.z,n=dx*dx+dz*dz,limit=(double)radius+1e-5;if(polygon.All(q=>{double x=(double)q.x-a.x,z=(double)q.z-a.z,t=Math.Max(0,Math.Min(1,(x*dx+z*dz)/n));x-=dx*t;z-=dz*t;return x*x+z*z<=limit*limit;}))return true;}
            }return false;
        }
        private static float SourceSlope(Vector3[] t){var n=Vector3.Cross(t[1]-t[0],t[2]-t[0]);return Mathf.Sqrt(n.x*n.x+n.z*n.z)/Mathf.Abs(n.y);}
        public static bool IsExistingFaceDressing(Recipe r,float scale,Vector3[] after,Vector3[] before,List<Vector3> overlap)
        {
            if(!r.allowExistingFaceDressing||!(SourceSlope(before)>r.stableSlope)||AreaXZ(overlap)<1e-10)return false;
            float threshold=r.minNewCutFullMetres*scale;
            bool changed=AreaXZ(Clip(overlap,q=>Height(before,q)-Height(after,q)-threshold))>=1e-10||(r.retainRaisedFill&&AreaXZ(Clip(overlap,q=>Height(after,q)-Height(before,q)-threshold))>=1e-10);
            return changed&&overlap.All(q=>Math.Abs(Height(after,q)-Height(before,q))<=r.faceFrontCoverFullMetres*scale);
        }
        private static void ValidateSurfaceDressing(Recipe r,float scale,MeshData m,Vector3[] before,int[] bi,Vector3[] after,int[] ai)
        {
            var certificates=m.surfaceDressing??Array.Empty<SurfaceDressingCertificate>();Require(r.allowExistingFaceDressing||certificates.Length==0,"unrequested existing-face dressing");var ids=new HashSet<string>();double total=0;var structuralOverlaps=new HashSet<(int after,int before)>(m.pieces.Where(q=>q.kind=="cut"||q.kind=="fill").Select(q=>(q.afterTriangleId,q.beforeTriangleId)));
            foreach(var c in certificates)
            {
                Require(c!=null&&ids.Add(c.afterTriangleId+":"+c.beforeTriangleId),"duplicate existing-face certificate");Original(c.sourceBefore,before,bi,c.beforeTriangleId);Original(c.sourceAfter,after,ai,c.afterTriangleId);
                var at=c.sourceAfter.Select(q=>q.Vector).ToArray();if(Vector3.Cross(at[1]-at[0],at[2]-at[0]).y<0)Array.Reverse(at);var bt=c.sourceBefore.Select(q=>q.Vector).ToArray();var overlap=OverlapXZ(at,bt);
                Require(SourceSlope(at)>r.stableSlope&&IsExistingFaceDressing(r,scale,at,bt,overlap),"invalid whole-overlap existing-face dressing");Require(c.overlap?.Length==overlap.Count&&c.overlap.Select(q=>q.Vector).SequenceEqual(overlap)&&c.area==AreaXZ(overlap),"forged full existing-face overlap");
                Require(!structuralOverlaps.Contains((c.afterTriangleId,c.beforeTriangleId)),"dressed overlap also structural");total+=c.area;
            }
            Require(!double.IsNaN(m.surfaceDressingArea)&&!double.IsInfinity(m.surfaceDressingArea)&&m.surfaceDressingArea>=0&&m.surfaceDressingArea==total,"invalid existing-face coverage");
        }
        private static bool WithinDeclaredConstructionOwnership(RoaSectorSurface.Profile p,Recipe r,Vector3[] polygon,RoaSectorSurface.Foundation[] footings,RoaSectorSurface.Foundation[] civilFootings)
        {
            foreach(var road in (p.roads??Array.Empty<RoaSectorSurface.Route>()).Where(q=>r.sourceRouteIds.Contains(q.id)))
            {var points=road.points??new[]{road.a,road.b};for(int i=1;i<points.Length;i++){var a=points[i-1].Vector;var b=points[i].Vector;var d=new Vector2(b.x-a.x,b.z-a.z);if(polygon.All(q=>{var x=new Vector2(q.x-a.x,q.z-a.z);float t=d.sqrMagnitude>0?Mathf.Clamp01(Vector2.Dot(x,d)/d.sqrMagnitude):0;return(x-d*t).magnitude<=r.ownershipReachFullMetres*(p.gain/160)+1e-5f;}))return true;}}
            return OwnedBySourceNativeFooting(footings,polygon,r.nativeFootingConstructionReachFullMetres*(p.gain/160),r.nativeFootingUseSourceSoilFeather)||OwnedBySourceCivilFormation(civilFootings,polygon,CivilConstructionAllowance(p,r));
        }

        public static void ValidateRecipe(RoaSectorSurface.Profile p,Recipe r)
        {
            Require(p!=null&&r!=null&&r.schema==RecipeSchema&&!string.IsNullOrEmpty(r.id),"invalid source recipe");
            Require(r.sourceRouteIds?.Length>0&&r.sourceRouteIds.SequenceEqual(r.sourceRouteIds.Distinct().OrderBy(s=>s,StringComparer.Ordinal)),"unordered/duplicate road identities");
            foreach(string id in r.sourceRouteIds)Require((p.roads??Array.Empty<RoaSectorSurface.Route>()).Count(q=>q.id==id&&(q.type=="road"||q.type=="track"))==1,"missing/foreign road "+id);
            Require(new[]{r.stableSlope,r.minNewCutFullMetres,r.faceFrontCoverFullMetres,r.closedPrismEmbedFullMetres,r.toeEmbedFullMetres,r.toeWidthIntoRetainedGroundFullMetres,r.toeTopCoverFullMetres,r.sourceEarthworkNativeMetres}.All(Finite),"nonfinite source dimensions");
            Require(r.stableSlope>=.4f&&r.stableSlope<=1&&r.minNewCutFullMetres>0&&r.minNewCutFullMetres<=.001f&&r.faceFrontCoverFullMetres>=0&&r.faceFrontCoverFullMetres<=.02f&&r.closedPrismEmbedFullMetres>=.1f&&r.closedPrismEmbedFullMetres<=1&&r.toeEmbedFullMetres>=.5f&&r.toeWidthIntoRetainedGroundFullMetres>=1&&r.toeTopCoverFullMetres>=0&&r.toeTopCoverFullMetres<=.05f&&r.sourceEarthworkNativeMetres==8,"invalid bounded construction controls");
            Require(Finite(r.ownershipReachFullMetres)&&r.ownershipReachFullMetres>=8&&r.ownershipReachFullMetres<=12,"missing finite road ownership reach");
            Require(p.gain>0&&p.width>0&&Math.Abs(p.width/320-p.gain/160)<1e-6&&Math.Abs(p.depth-p.width)<1e-5,"unsupported anisotropic native owner");
            if(r.sourceNativeFootingIds?.Length>0||r.nativeFootingConstructionReachFullMetres!=0||r.nativeFootingUseSourceSoilFeather)NativeOwnershipFootings(p,r);if(r.sourceCivilFormationIds?.Length>0)CivilOwnershipFootings(p,r);
        }
        private static float NextUpFiniteFloat32(float value)
        {
            Require(Finite(value),"nonfinite source-footprint front height");
            float next=value==0?float.Epsilon:BitConverter.Int32BitsToSingle(BitConverter.SingleToInt32Bits(value)+(value>0?1:-1));
            Require(Finite(next)&&next>value,"unrepresentable source-footprint front height");return next;
        }
        public static Vector3 SourceFootprintVerticalFront(Vector3 source,Vector3 normal,float cover)
        {
            Require(Finite(source.x)&&Finite(source.y)&&Finite(source.z)&&Finite(normal.y)&&normal.y>0&&Finite(cover)&&cover>=0,"invalid source-footprint front arguments");
            double required=(double)source.y+(double)cover/normal.y;Require(!double.IsNaN(required)&&!double.IsInfinity(required),"nonfinite source-footprint front plane");float height=(float)required;
            Require(Finite(height),"unrepresentable source-footprint front plane");if((double)height<required)height=NextUpFiniteFloat32(height);
            while((double)normal.y*((double)height-source.y)<(double)cover)height=NextUpFiniteFloat32(height);
            return new Vector3(source.x,height,source.z);
        }
        public static void ValidateSourceFootprintVerticalColumnVertex(Vector3 face,Vector3 normal,float cover,double minimumDepth,float depth,Vector3 front,Vector3 rear)
        {
            Require(Finite(depth)&&depth>0&&(double)depth>=minimumDepth,"invalid minimum-thickness source-footprint column");
            Require(front.Equals(SourceFootprintVerticalFront(face,normal,cover)),"source-footprint front differs from exact source plane cover");
            Require(rear.Equals(face-Vector3.up*depth),"source-footprint rear differs from original source vertical column");
            Require(front.x==face.x&&front.z==face.z&&rear.x==face.x&&rear.z==face.z,"source-footprint column changes source XZ");
            Require((double)normal.y*((double)front.y-face.y)>=(double)cover,"source-footprint front has insufficient normal cover");
        }
        public static void ValidateProduced(RoaSectorSurface.Profile p,Recipe r,MeshData m,Vector3[] actualBefore,int[] actualBeforeIndices,Vector3[] actualAfter,int[] actualAfterIndices,string independentlyBoundBeforeHash)
        {
            ValidateRecipe(p,r);Require(m!=null&&m.schema==Schema&&m.ownerZoneId==p.zoneId&&m.id==r.id,"wrong generic road owner");
            Require(p.hasGroundLattice&&p.groundLattice!=null&&m.sourceGroundHash==p.groundLattice.geometryHash&&m.sourceProfileHash==p.groundLattice.profileGeometryHash,"stale native owner binding");
            Require(!string.IsNullOrEmpty(independentlyBoundBeforeHash)&&m.beforeMeshHash==independentlyBoundBeforeHash&&m.beforeMeshHash==MeshHash(actualBefore,actualBeforeIndices),"missing genuine BEFORE mesh binding");
            Require(m.recipeHash==RecipeHash(r)&&m.afterMeshHash==MeshHash(actualAfter,actualAfterIndices)&&m.geometryHash==GeometryHash(m),"stale recipe/physical geometry");
            Require(m.sourceWaterMeshHash==MeshHash((p.waterVertices??Array.Empty<RoaSectorSurface.Point>()).Select(q=>q.Vector).ToArray(),p.waterIndices??Array.Empty<int>()),"stale source water topology");
            Require(m.sourceRouteIds!=null&&m.sourceRouteIds.SequenceEqual(r.sourceRouteIds)&&m.pieces!=null,"missing exact road identity");
            Require(Math.Abs(m.requiredCutArea-m.coveredCutArea)<=Math.Max(1e-7,m.requiredCutArea*1e-5)&&Math.Abs(m.requiredToeArea-m.coveredToeArea)<=Math.Max(1e-7,m.requiredToeArea*1e-5),"incomplete cut/toe coverage");
            Require(Math.Abs(m.requiredFillArea-m.coveredFillArea)<=Math.Max(1e-7,m.requiredFillArea*1e-5)&&(!r.retainRaisedFill?m.requiredFillArea==0&&m.coveredFillArea==0:true),"incomplete or unrequested fill coverage");
            Require(new[]{m.requiredCutArea,m.coveredCutArea,m.requiredToeArea,m.coveredToeArea,m.requiredFillArea,m.coveredFillArea}.All(a=>!double.IsNaN(a)&&!double.IsInfinity(a)&&a>=0),"invalid measured coverage");
            Require(m.pieces.Select(q=>q.id).Distinct().Count()==m.pieces.Length&&m.pieces.All(q=>!string.IsNullOrEmpty(q.id)&&!string.IsNullOrEmpty(q.component)),"missing/duplicate physical identity");
            float scale=p.gain/160;var actual=new IndexedMesh(actualAfter,actualAfterIndices);var original=new IndexedMesh(actualBefore,actualBeforeIndices);
            var nativeFootings=r.sourceNativeFootingIds?.Length>0?NativeOwnershipFootings(p,r):null;var civilFootings=r.sourceCivilFormationIds?.Length>0?CivilOwnershipFootings(p,r):null;ValidateSurfaceDressing(r,scale,m,actualBefore,actualBeforeIndices,actualAfter,actualAfterIndices);
            ValidateWholeBeams(p,r,m,original,actual,nativeFootings,civilFootings);
            foreach(var piece in m.pieces)
            {
                if(BeamKind(piece))continue;
                Original(piece.sourceBefore,actualBefore,actualBeforeIndices,piece.beforeTriangleId);Original(piece.sourceAfter,actualAfter,actualAfterIndices,piece.afterTriangleId);Require(piece.face?.Length==3&&piece.vertices?.Length==6,"incomplete closed prism");
                var source=piece.sourceAfter.Select(v=>v.Vector).ToArray();var face=piece.face.Select(v=>v.Vector).ToArray();var vertices=piece.vertices.Select(v=>v.Vector).ToArray();
                if(nativeFootings!=null||civilFootings!=null)Require(WithinDeclaredConstructionOwnership(p,r,vertices,nativeFootings,civilFootings),"concrete leaves declared road/convex measured parcel ownership");
                Require(vertices.All(v=>Finite(v.x)&&Finite(v.y)&&Finite(v.z)&&Mathf.Abs(v.x)<=p.width/2+1e-4f&&Mathf.Abs(v.z)<=p.depth/2+1e-4f),"prism leaves actual native owner");
                Require(AreaXZ(OverlapXZ(face,source))>=AreaXZ(face)-1e-6,"panel leaves its actual source triangle");
                var before=piece.sourceBefore.Select(q=>q.Vector).ToArray();Require(AreaXZ(OverlapXZ(face,before))>=AreaXZ(face)-1e-6,"panel leaves actual BEFORE source triangle");
                Vector3 cross=Vector3.Cross(face[1]-face[0],face[2]-face[0]);Require(cross.sqrMagnitude>1e-14f&&cross.y>0,"degenerate or downward prism");
                if(piece.kind=="cut"||piece.kind=="fill")
                {
                    bool fill=piece.kind=="fill";Require(!fill||r.retainRaisedFill,"unrequested raised fill panel");
                    Vector3 normal=SourceAfterUnitNormal(source);Require(Mathf.Sqrt(normal.x*normal.x+normal.z*normal.z)/normal.y>r.stableSlope,"unchanged stable roadbed selected as wall");
                    for(int i=0;i<3;i++){double depth=(Height(before,face[i])-face[i].y)*(fill?-1:1);Require(depth>=r.minNewCutFullMetres*scale-1e-5f&&depth<=r.sourceEarthworkNativeMetres+1e-4f,"source cut/fill depth absent or over budget");Require(Math.Abs(face[i].y-Height(source,face[i]))<.001f*scale,"fitted cut face not in actual AFTER plane");if(piece.backMode=="sourceFootprintVerticalColumn")ValidateSourceFootprintVerticalColumnVertex(face[i],normal,r.faceFrontCoverFullMetres*scale,(double)r.closedPrismEmbedFullMetres*scale/normal.y,piece.backDepth,vertices[i],vertices[i+3]);else{Require(Vector3.Distance(vertices[i],face[i]+normal*r.faceFrontCoverFullMetres*scale)<.001f*scale,"cut front differs from genuine source face");if(string.IsNullOrEmpty(piece.backMode))Require(Vector3.Distance(vertices[i+3],face[i]-normal*r.closedPrismEmbedFullMetres*scale)<.001f*scale,"cut prism not embedded in retained ground");else{Require(Finite(piece.backDepth)&&((piece.backMode=="normalDownColumn"&&piece.backDepth>=0)||((piece.backMode=="frontVerticalColumn"||piece.backMode=="sourceVerticalColumn")&&piece.backDepth>0&&piece.backDepth>=(r.closedPrismEmbedFullMetres+(piece.backMode=="frontVerticalColumn"?r.faceFrontCoverFullMetres:0))*scale/normal.y)),"invalid minimum-thickness panel column");Vector3 rear=piece.backMode=="normalDownColumn"?face[i]-normal*r.closedPrismEmbedFullMetres*scale-Vector3.up*piece.backDepth:(piece.backMode=="frontVerticalColumn"?vertices[i]:face[i])-Vector3.up*piece.backDepth;Require(Vector3.Distance(vertices[i+3],rear)<.001f*scale,"panel column back differs");}}}
                    actual.CoveredBelow(new[]{vertices[3],vertices[4],vertices[5]},.005f*scale);
                }
                else
                {
                    bool fill=piece.kind=="fillToe";Require((piece.kind=="toe"||fill)&&(!fill||r.retainRaisedFill)&&piece.toeParentPanel>=0&&piece.toeParentPanel<m.pieces.Length&&m.pieces[piece.toeParentPanel].kind==(fill?"fill":"cut"),"unbound base beam");
                    float baseY=fill?FillHeelBase(before,face,r.toeEmbedFullMetres*scale):0;
                    for(int i=0;i<3;i++){Vector3 expected=fill?new Vector3(face[i].x,baseY,face[i].z):face[i]-Vector3.up*r.toeEmbedFullMetres*scale;Require(Vector3.Distance(vertices[i],face[i])<1e-6f&&Vector3.Distance(vertices[i+3],expected)<.001f*scale&&vertices[i+3].y<=Height(source,vertices[i+3])-.05f*scale,"unsupported toe prism base");}
                    if(fill){original.CoveredBelow(vertices.Skip(3).ToArray(),.05f*scale);actual.CoveredBelow(vertices.Skip(3).ToArray(),.05f*scale);}
                    Require(piece.component==m.pieces[piece.toeParentPanel].component,"base beam foreign cut component");
                }
                Require(Math.Abs(Vector3.Dot(cross,vertices[3]-vertices[0]))*.5>1e-10,"zero-volume retaining prism");
                original.WithinExcavationBudget(vertices.Skip(3).ToArray(),r.sourceEarthworkNativeMetres);
            }
            var cutFooted=new HashSet<string>(m.pieces.Where(q=>q.kind=="toe"||q.kind=="toeBeam").Select(q=>q.component),StringComparer.Ordinal);var fillFooted=new HashSet<string>(m.pieces.Where(q=>q.kind=="fillToe"||q.kind=="fillToeBeam").Select(q=>q.component),StringComparer.Ordinal);
            foreach(string c in m.pieces.Where(q=>q.kind=="cut").Select(q=>q.component).Distinct())Require(cutFooted.Contains(c),"cut component has no real base bearing");
            foreach(string c in m.pieces.Where(q=>q.kind=="fill").Select(q=>q.component).Distinct())Require(fillFooted.Contains(c),"fill component has no original-soil heel bearing");
            var connected=ConnectedPrisms(m.pieces);foreach(var group in m.pieces.Select((q,i)=>new{q,i}).GroupBy(row=>row.q.component))Require(group.Select(row=>connected[row.i]).Distinct().Count()==1,"disconnected wall/base component");
        }
        public static Mesh Build(Transform parent,RoaSectorSurface.Profile profile,Recipe recipe,MeshData data,Material concrete,Vector3[] actualBefore,int[] actualBeforeIndices,Vector3[] actualAfter,int[] actualAfterIndices,AcceptanceManifest acceptedManifest)
        {
            Require(parent!=null&&concrete!=null,"missing render owner/material");Validate(profile,recipe,data,actualBefore,actualBeforeIndices,actualAfter,actualAfterIndices,acceptedManifest);if(data.pieces.Length==0)return null;var vertices=new List<Vector3>();var indices=new List<int>();foreach(var p in data.pieces){int start=vertices.Count;vertices.AddRange(p.vertices.Select(v=>v.Vector));foreach(int i in Faces)indices.Add(start+i);}var mesh=new Mesh{name="SolvedDryRoadRetaining_"+data.id,indexFormat=IndexFormat.UInt32};mesh.SetVertices(vertices);mesh.SetTriangles(indices,0);mesh.RecalculateNormals();mesh.RecalculateBounds();var go=new GameObject(mesh.name);go.transform.SetParent(parent,false);go.AddComponent<MeshFilter>().sharedMesh=mesh;go.AddComponent<MeshRenderer>().sharedMaterial=concrete;go.AddComponent<MeshCollider>().sharedMesh=mesh;return mesh;
        }
        [Serializable] public sealed class NativeBinding
        {
            public string ownerZoneId,sourceGroundHash,sourceProfileHash,beforeMeshHash,afterMeshHash;
            public string beforeCaptureSHA256,afterCaptureSHA256,trafficCaptureSHA256,bearingsCaptureSHA256;
            public string actualWaterMeshHash;
        }

        public const string AcceptanceSchema="roa.dryRoadCutRetainingAcceptance.v1";
        public const string ResourceBindingSchema="roa.dryRoadCutRetainingResources.v1";
        public const string BakedDeliverySchema="roa.dryRoadRetainingBakedMesh.v1";
        public static string CompactHeaderHash(MeshData m)=>Hash(w=>
        {
            foreach(string s in new[]{m.schema,m.id,m.ownerZoneId,m.sourceGroundHash,m.sourceProfileHash,m.recipeHash,m.beforeMeshHash,m.afterMeshHash,m.trafficHash,m.bearingsHash,m.geometryHash,m.beforeCaptureSHA256,m.afterCaptureSHA256,m.trafficCaptureSHA256,m.bearingsCaptureSHA256,m.sourceWaterMeshHash,m.actualWaterMeshHash,m.deliverySchema,m.renderMeshHash})Text(w,s);
            w.Write(m.sourceRouteIds?.Length??0);foreach(string id in m.sourceRouteIds??Array.Empty<string>())Text(w,id);
            foreach(double n in new[]{m.requiredCutArea,m.coveredCutArea,m.requiredToeArea,m.coveredToeArea,m.requiredFillArea,m.coveredFillArea,m.surfaceDressingArea})w.Write(n);w.Write(m.bakedPieceCount);
        });
        public static string RenderMeshHash(Mesh mesh)
        {
            Require(mesh!=null&&mesh.subMeshCount==1&&mesh.GetTopology(0)==MeshTopology.Triangles,"invalid accepted retaining mesh topology");
            return Hash(w=>{Text(w,BakedDeliverySchema);Vectors(w,mesh.vertices);Vectors(w,mesh.normals);var indices=mesh.triangles;w.Write(indices.Length);foreach(int i in indices)w.Write(i);var b=mesh.bounds;Vectors(w,new[]{b.center,b.extents});});
        }
        [Serializable] public sealed class ResourceBinding
        {
            public string schema,ownerZoneId,recipeId,sourceGroundHash,sourceProfileHash,sourceCodeHash;
            public string acceptedGeometryHash,beforeMeshHash,beforeResourceKey,acceptanceResourceKey,acceptanceSHA256,nativeCaptureManifestSHA256;
            public string renderMeshHash,renderResourceKey;
            public int bakedPieceCount;
        }
        private const string ResourceFolder="RealmOfAshes/";
        public static bool HasRecipe(RoaSectorSurface.Profile p)
        {
            var r=p?.dryRoadCutRetaining;return r!=null&&(!string.IsNullOrEmpty(r.id)||!string.IsNullOrEmpty(r.schema)||r.sourceRouteIds?.Length>0||r.sourceNativeFootingIds?.Length>0||r.ownershipReachFullMetres!=0||r.nativeFootingConstructionReachFullMetres!=0||r.sourceCivilFormationIds?.Length>0||r.allowExistingFaceDressing||r.nativeFootingUseSourceSoilFeather);
        }
        private static string SafeOwner(RoaSectorSurface.Profile p)
        {
            Require(p!=null&&!string.IsNullOrEmpty(p.zoneId)&&p.zoneId.All(c=>c>='a'&&c<='z'||c>='0'&&c<='9'||c=='_'),"invalid native resource owner");return p.zoneId;
        }
        public static string BindingResourceKey(RoaSectorSurface.Profile p)
        {
            Require(p?.groundLattice!=null&&IsDigest(p.groundLattice.profileGeometryHash)&&IsDigest(p.groundLattice.geometryHash)&&IsDigest(p.groundLattice.codeHash),"missing resource profile binding");
            string epoch=Hash(w=>{Text(w,"roa.dryRoadNativeResourceEpoch.v1");Text(w,p.groundLattice.profileGeometryHash);Text(w,p.groundLattice.geometryHash);Text(w,p.groundLattice.codeHash);});
            return ResourceFolder+"DryRoadCutBindings/"+SafeOwner(p)+"_"+epoch;
        }
        public static string BeforeResourceKey(RoaSectorSurface.Profile p,string hash)
        {Require(IsDigest(hash),"invalid BEFORE resource hash");return ResourceFolder+"DryRoadCutBefore/"+SafeOwner(p)+"_"+hash;}
        public static string AcceptanceResourceKey(RoaSectorSurface.Profile p,string hash)
        {Require(IsDigest(hash),"invalid accepted resource hash");return ResourceFolder+"DryRoadCutAcceptance/"+SafeOwner(p)+"_"+hash;}
        public static string RenderResourceKey(RoaSectorSurface.Profile p,string hash)
        {Require(IsDigest(hash),"invalid accepted retaining render hash");return ResourceFolder+"DryRoadCutMeshes/"+SafeOwner(p)+"_"+hash;}
        public static string BytesHash(byte[] bytes)
        {using(var sha=SHA256.Create())return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-","").ToLowerInvariant();}
        public static Mesh BuildFromResources(Transform parent,RoaSectorSurface.Profile p,Material concrete,Vector3[] after,int[] afterIndices)
        {
            var rows=p?.solvedDryRoadRetainingMeshes??Array.Empty<MeshData>();
            if(!HasRecipe(p)){Require(rows.Length==0,"derived retaining without source road recipe");return null;}
            ValidateRecipe(p,p.dryRoadCutRetaining);Require(rows.Length==1,"one exact source road retaining product required");var data=rows[0];
            Require(data!=null&&data.id==p.dryRoadCutRetaining.id&&data.ownerZoneId==p.zoneId,"foreign derived resource owner");
            var bindingText=Resources.Load<TextAsset>(BindingResourceKey(p));Require(bindingText!=null,"missing immutable native resource index "+p.zoneId);
            var b=JsonUtility.FromJson<ResourceBinding>(bindingText.text);Require(b!=null&&b.schema==ResourceBindingSchema&&b.ownerZoneId==p.zoneId&&b.recipeId==p.dryRoadCutRetaining.id&&b.sourceGroundHash==p.groundLattice.geometryHash&&b.sourceProfileHash==p.groundLattice.profileGeometryHash&&b.sourceCodeHash==p.groundLattice.codeHash,"stale native resource index");
            Require(b.acceptedGeometryHash==data.geometryHash&&b.beforeMeshHash==data.beforeMeshHash&&b.beforeResourceKey==BeforeResourceKey(p,b.beforeMeshHash)&&b.acceptanceResourceKey==AcceptanceResourceKey(p,string.IsNullOrEmpty(data.deliverySchema)?b.acceptedGeometryHash:data.compactHeaderHash),"native resource identity differs");
            var acceptance=Resources.Load<TextAsset>(b.acceptanceResourceKey);Require(acceptance!=null&&BytesHash(acceptance.bytes)==b.acceptanceSHA256,"changed independent acceptance resource");
            var manifest=JsonUtility.FromJson<AcceptanceManifest>(acceptance.text);Require(manifest!=null&&manifest.nativeCaptureManifestSHA256==b.nativeCaptureManifestSHA256,"native capture manifest differs");
            var before=Resources.Load<Mesh>(b.beforeResourceKey);Require(before!=null,"missing immutable BEFORE native mesh");
            if(!string.IsNullOrEmpty(data.deliverySchema))
            {
                Require(data.deliverySchema==BakedDeliverySchema&&(data.pieces==null||data.pieces.Length==0)&&(data.surfaceDressing==null||data.surfaceDressing.Length==0)&&(data.toeBeams==null||data.toeBeams.Length==0),"baked delivery must not embed the editor audit graph");
                Require(b.renderResourceKey==RenderResourceKey(p,data.renderMeshHash)&&b.renderMeshHash==data.renderMeshHash&&b.bakedPieceCount==data.bakedPieceCount,"baked resource identity differs");
                var mesh=Resources.Load<Mesh>(b.renderResourceKey);Require(mesh!=null,"missing immutable accepted retaining mesh");
                ValidateBaked(p,p.dryRoadCutRetaining,data,before.vertices,before.triangles,after,afterIndices,manifest,mesh);
                if(data.bakedPieceCount==0)return null;
                Require(parent!=null&&concrete!=null,"missing render owner/material");var go=new GameObject(mesh.name);go.transform.SetParent(parent,false);go.AddComponent<MeshFilter>().sharedMesh=mesh;go.AddComponent<MeshRenderer>().sharedMaterial=concrete;go.AddComponent<MeshCollider>().sharedMesh=mesh;return mesh;
            }
            return Build(parent,p,p.dryRoadCutRetaining,data,concrete,before.vertices,before.triangles,after,afterIndices,manifest);
        }
        [Serializable] public sealed class AcceptedGeometry
        {
            public string schema,id,ownerZoneId,acceptedGeometryHash,sourceGroundHash,sourceProfileHash,recipeHash;
            public string beforeMeshHash,afterMeshHash,actualWaterMeshHash,sourceWaterMeshHash,trafficHash,bearingsHash;
            public string beforeCaptureSHA256,afterCaptureSHA256,trafficCaptureSHA256,bearingsCaptureSHA256,acceptanceHash;
            public string acceptedRenderMeshHash,acceptedCompactHeaderHash;
            public int acceptedPieceCount;
        }
        [Serializable] public sealed class AcceptanceManifest
        {
            public string nativeCaptureManifestSHA256;
            public AcceptedGeometry[] entries;
        }
        public static string AcceptanceHash(AcceptedGeometry a)=>Hash(w=>
        {
            foreach(string s in new[]{a.schema,a.id,a.ownerZoneId,a.acceptedGeometryHash,a.sourceGroundHash,a.sourceProfileHash,a.recipeHash,a.beforeMeshHash,a.afterMeshHash,a.actualWaterMeshHash,a.sourceWaterMeshHash,a.trafficHash,a.bearingsHash,a.beforeCaptureSHA256,a.afterCaptureSHA256,a.trafficCaptureSHA256,a.bearingsCaptureSHA256})Text(w,s);
            if(!string.IsNullOrEmpty(a.acceptedRenderMeshHash)){Text(w,BakedDeliverySchema);Text(w,a.acceptedRenderMeshHash);w.Write(a.acceptedPieceCount);Text(w,a.acceptedCompactHeaderHash);}
        });
        public static void ValidateBaked(RoaSectorSurface.Profile p,Recipe r,MeshData m,Vector3[] before,int[] beforeIds,Vector3[] after,int[] afterIds,AcceptanceManifest manifest,Mesh mesh)
        {
            ValidateRecipe(p,r);Require(m!=null&&m.schema==Schema&&m.deliverySchema==BakedDeliverySchema&&m.id==r.id&&m.ownerZoneId==p.zoneId&&(m.pieces==null||m.pieces.Length==0)&&(m.surfaceDressing==null||m.surfaceDressing.Length==0)&&(m.toeBeams==null||m.toeBeams.Length==0),"invalid compact retaining header");
            Require(manifest?.entries!=null&&IsDigest(manifest.nativeCaptureManifestSHA256),"missing independently persisted baked acceptance");
            var rows=manifest.entries.Where(a=>a!=null&&a.ownerZoneId==p.zoneId&&a.id==r.id).ToArray();Require(rows.Length==1,"missing/duplicate baked owner acceptance");var a=rows[0];
            Require(a.schema==AcceptanceSchema&&a.acceptanceHash==AcceptanceHash(a)&&IsDigest(a.acceptedGeometryHash)&&a.acceptedGeometryHash==m.geometryHash,"changed independently accepted audit identity");
            Require(IsDigest(a.acceptedCompactHeaderHash)&&a.acceptedCompactHeaderHash==m.compactHeaderHash&&m.compactHeaderHash==CompactHeaderHash(m),"compact retaining header changed since independent acceptance");
            Require(IsDigest(a.acceptedRenderMeshHash)&&a.acceptedRenderMeshHash==m.renderMeshHash&&m.renderMeshHash==RenderMeshHash(mesh)&&a.acceptedPieceCount==m.bakedPieceCount&&m.bakedPieceCount>=0,"accepted render geometry differs");
            Require(mesh.vertexCount==(long)m.bakedPieceCount*6&&mesh.GetIndexCount(0)==(long)m.bakedPieceCount*Faces.Length,"baked retaining mesh count differs");
            string beforeHash=MeshHash(before,beforeIds),afterHash=MeshHash(after,afterIds),waterHash=MeshHash((p.waterVertices??Array.Empty<RoaSectorSurface.Point>()).Select(q=>q.Vector).ToArray(),p.waterIndices??Array.Empty<int>());
            Require(p.hasGroundLattice&&p.groundLattice!=null&&a.sourceGroundHash==p.groundLattice.geometryHash&&a.sourceProfileHash==p.groundLattice.profileGeometryHash&&a.recipeHash==RecipeHash(r)&&a.beforeMeshHash==beforeHash&&a.afterMeshHash==afterHash&&a.sourceWaterMeshHash==waterHash,"stale baked source/recipe/input meshes");
            Require(m.sourceGroundHash==a.sourceGroundHash&&m.sourceProfileHash==a.sourceProfileHash&&m.recipeHash==a.recipeHash&&m.beforeMeshHash==a.beforeMeshHash&&m.afterMeshHash==a.afterMeshHash&&m.sourceWaterMeshHash==a.sourceWaterMeshHash&&m.actualWaterMeshHash==a.actualWaterMeshHash&&m.trafficHash==a.trafficHash&&m.bearingsHash==a.bearingsHash&&m.beforeCaptureSHA256==a.beforeCaptureSHA256&&m.afterCaptureSHA256==a.afterCaptureSHA256&&m.trafficCaptureSHA256==a.trafficCaptureSHA256&&m.bearingsCaptureSHA256==a.bearingsCaptureSHA256,"baked header differs from independent acceptance");
            Require(m.sourceRouteIds!=null&&m.sourceRouteIds.SequenceEqual(r.sourceRouteIds),"baked source roads differ");
        }
        public static Vector3[] PrismFootprint(Vector3[] vertices)
        {
            var pts=new List<Vector3>();foreach(var p in vertices.OrderBy(v=>v.x).ThenBy(v=>v.z))if(pts.Count==0||p.x!=pts[pts.Count-1].x||p.z!=pts[pts.Count-1].z)pts.Add(new Vector3(p.x,0,p.z));
            Require(pts.Count>=3,"degenerate concrete XZ footprint");var lower=new List<Vector3>();var upper=new List<Vector3>();
            foreach(var p in pts){while(lower.Count>=2&&CrossXZ(lower[lower.Count-2],lower[lower.Count-1],p)<=0)lower.RemoveAt(lower.Count-1);lower.Add(p);}
            for(int i=pts.Count-1;i>=0;i--){var p=pts[i];while(upper.Count>=2&&CrossXZ(upper[upper.Count-2],upper[upper.Count-1],p)<=0)upper.RemoveAt(upper.Count-1);upper.Add(p);}
            lower.RemoveAt(lower.Count-1);upper.RemoveAt(upper.Count-1);lower.AddRange(upper);Require(AreaXZ(lower)>1e-12,"zero concrete footprint");return lower.ToArray();
        }
        private static readonly HashSet<string> ValidatedPhysical=new HashSet<string>();
        private static bool IsDigest(string s)=>s!=null&&s.Length==64&&s.All(c=>c>='0'&&c<='9'||c>='a'&&c<='f');
        public static void Validate(RoaSectorSurface.Profile p,Recipe r,MeshData m,Vector3[] before,int[] beforeIds,Vector3[] after,int[] afterIds,AcceptanceManifest manifest)
        {
            ValidateRecipe(p,r);Require(manifest!=null&&manifest.entries!=null&&IsDigest(manifest.nativeCaptureManifestSHA256),"missing independently persisted native acceptance manifest");
            var rows=manifest.entries.Where(a=>a!=null&&a.ownerZoneId==p.zoneId&&a.id==r.id).ToArray();Require(rows.Length==1,"missing/duplicate independent owner acceptance");var a=rows[0];
            Require(m!=null&&a.schema==AcceptanceSchema&&a.acceptanceHash==AcceptanceHash(a)&&a.acceptedGeometryHash==GeometryHash(m)&&m.geometryHash==a.acceptedGeometryHash,"independent accepted geometry differs from derived bytes");
            string beforeHash=MeshHash(before,beforeIds),afterHash=MeshHash(after,afterIds),waterHash=MeshHash((p.waterVertices??Array.Empty<RoaSectorSurface.Point>()).Select(q=>q.Vector).ToArray(),p.waterIndices??Array.Empty<int>());
            Require(p.hasGroundLattice&&p.groundLattice!=null&&a.sourceGroundHash==p.groundLattice.geometryHash&&a.sourceProfileHash==p.groundLattice.profileGeometryHash&&a.recipeHash==RecipeHash(r)&&a.beforeMeshHash==beforeHash&&a.afterMeshHash==afterHash&&a.sourceWaterMeshHash==waterHash,"stale accepted native source/recipe/input meshes");
            Require(a.actualWaterMeshHash==m.actualWaterMeshHash&&a.trafficHash==m.trafficHash&&a.bearingsHash==m.bearingsHash&&a.beforeCaptureSHA256==m.beforeCaptureSHA256&&a.afterCaptureSHA256==m.afterCaptureSHA256&&a.trafficCaptureSHA256==m.trafficCaptureSHA256&&a.bearingsCaptureSHA256==m.bearingsCaptureSHA256,"accepted native capture evidence differs");
            string key=manifest.nativeCaptureManifestSHA256+":"+a.acceptanceHash+":"+beforeHash+":"+afterHash+":"+waterHash;
            if(ValidatedPhysical.Contains(key))return;
            ValidateProduced(p,r,m,before,beforeIds,after,afterIds,beforeHash);ValidatedPhysical.Add(key);
        }
    }
}
