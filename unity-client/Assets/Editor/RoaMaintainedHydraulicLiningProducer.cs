#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;
using RealmOfAshes.World;
using RealmOfAshes.Editor;
using static RealmOfAshes.World.RoaSolvedDryRoadRetaining;

namespace RealmOfAshes.EditorTools
{
    // An explicit maintained-channel producer, independent of road new-cut ownership.
    // It does not modify terrain, grant a grade exclusion or publish accepted resources.
    public static class RoaMaintainedHydraulicLiningProducer
    {
        public const string RecipeSchema="roa.maintainedHydraulicLining.v1",DataSchema="roa.actualMaintainedHydraulicLining.v1";
        [Serializable] public sealed class Recipe
        {
            public string schema,id,hydraulicOwnerId,foundationId,beforeCatalogSHA256,afterCatalogSHA256;
            public int sourceFoundationIndex;
            public RoaSectorSurface.Point[] axis;
            public float halfReachNative,frontCoverFullMetres,backEmbedFullMetres;
        }
        [Serializable] public sealed class Panel
        {
            public int afterTriangleId;
            public RoaSectorSurface.Point[] sourceAfter,face,vertices;
        }
        [Serializable] public sealed class Data
        {
            public string schema,id,hydraulicOwnerId,ownerZoneId,recipeHash,geometryHash,sourceGroundHash,sourceProfileHash;
            public string beforeCatalogSHA256,afterCatalogSHA256,beforeMeshHash,afterMeshHash,waterMeshHash,sourceWaterMeshHash;
            public string beforeCaptureSHA256,afterCaptureSHA256,trafficCaptureSHA256,bearingsCaptureSHA256,trafficHash,bearingsHash;
            public Panel[] panels;
            public double requiredFaceArea,coveredFaceArea;
            public float frontCoverFullMetres,backEmbedFullMetres;
        }
        public sealed class Verified
        {
            internal readonly Data data;internal readonly string acceptedHash;
            internal Verified(Data value){data=value;acceptedHash=value.geometryHash;}
        }
        private static bool Digest(string s)=>s!=null&&s.Length==64&&s.All(c=>c>='0'&&c<='9'||c>='a'&&c<='f');
        private static RoaSectorSurface.Point[] Points(IEnumerable<Vector3> v)=>v.Select(Point).ToArray();
        private static Vector3[] Up(Vector3[] v){if(Vector3.Cross(v[1]-v[0],v[2]-v[0]).y<0)Array.Reverse(v);return v;}
        private static string RecipeHash(Recipe r)=>Hash(w=>{foreach(string s in new[]{r.schema,r.id,r.hydraulicOwnerId,r.foundationId,r.beforeCatalogSHA256,r.afterCatalogSHA256})Text(w,s);w.Write(r.sourceFoundationIndex);Vectors(w,r.axis.Select(q=>q.Vector));w.Write(r.halfReachNative);w.Write(r.frontCoverFullMetres);w.Write(r.backEmbedFullMetres);});
        public static string GeometryHash(Data d)=>Hash(w=>
        {
            foreach(string s in new[]{d.schema,d.id,d.hydraulicOwnerId,d.ownerZoneId,d.recipeHash,d.sourceGroundHash,d.sourceProfileHash,d.beforeCatalogSHA256,d.afterCatalogSHA256,d.beforeMeshHash,d.afterMeshHash,d.waterMeshHash,d.sourceWaterMeshHash,d.beforeCaptureSHA256,d.afterCaptureSHA256,d.trafficCaptureSHA256,d.bearingsCaptureSHA256,d.trafficHash,d.bearingsHash})Text(w,s);
            w.Write(d.frontCoverFullMetres);w.Write(d.backEmbedFullMetres);w.Write(d.requiredFaceArea);w.Write(d.coveredFaceArea);w.Write(d.panels.Length);
            foreach(var p in d.panels){w.Write(p.afterTriangleId);Vectors(w,p.sourceAfter.Select(q=>q.Vector));Vectors(w,p.face.Select(q=>q.Vector));Vectors(w,p.vertices.Select(q=>q.Vector));}
        });
        // Convex footprint subtraction partitions a triangle exactly once across overlapping
        // channel segments and elbows. Selecting only corners would miss crossing faces.
        private static List<List<Vector3>> Outside(List<Vector3> subject,Vector3[] convex)
        {
            var result=new List<List<Vector3>>();var inside=subject;double sign=Math.Sign(CrossXZ(convex[0],convex[1],convex[2]));
            for(int e=0;e<convex.Length&&inside.Count>=3;e++)
            {
                var a=convex[e];var b=convex[(e+1)%convex.Length];Func<Vector3,double> side=q=>sign*CrossXZ(a,b,q);
                var outside=Clip(inside,q=>-side(q));if(AreaXZ(outside)>1e-9)result.Add(outside);inside=Clip(inside,side);
            }
            return result;
        }
        private static List<Vector3> Inside(IEnumerable<Vector3> subject,Vector3[] convex)
        {
            var p=subject.ToList();double sign=Math.Sign(CrossXZ(convex[0],convex[1],convex[2]));
            for(int e=0;e<convex.Length&&p.Count>=3;e++){var a=convex[e];var b=convex[(e+1)%convex.Length];p=Clip(p,q=>sign*CrossXZ(a,b,q));}return p;
        }
        private static List<Vector3[]> Footprints(Recipe recipe)
        {
            var result=new List<Vector3[]>();float radius=recipe.halfReachNative;
            for(int i=1;i<recipe.axis.Length;i++)
            {
                var a=recipe.axis[i-1].Vector;var b=recipe.axis[i].Vector;var normal=new Vector3(-(b.z-a.z),0,b.x-a.x).normalized*radius;
                result.Add(new[]{a+normal,a-normal,b-normal,b+normal});
            }
            // Circumscribed 64-gons cover the true finite round elbow, with explicit
            // maximum extra reach <0.00121*radius. The small apron is constructed too.
            float outer=radius/Mathf.Cos(Mathf.PI/64);
            foreach(var q in recipe.axis){var disk=new Vector3[64];for(int k=0;k<64;k++){float angle=2*Mathf.PI*k/64;disk[k]=q.Vector+new Vector3(Mathf.Cos(angle)*outer,0,Mathf.Sin(angle)*outer);}result.Add(disk);}
            return result;
        }
        private static void ValidateRecipe(RoaSectorSurface.Profile p,Recipe r)
        {
            Require(p!=null&&r!=null&&r.schema==RecipeSchema&&!string.IsNullOrEmpty(r.id)&&r.hydraulicOwnerId=="zero_controlled_collector","unknown maintained hydraulic source");
            Require(r.axis?.Length>=2&&r.axis.Length<=16&&r.axis.All(q=>q!=null&&Finite(q.x)&&Finite(q.z)&&Finite(q.h)),"invalid hydraulic centreline");
            Require(Finite(r.halfReachNative)&&r.halfReachNative>0&&r.halfReachNative<=3*p.gain/160&&r.frontCoverFullMetres>=0&&r.frontCoverFullMetres<=.02f&&r.backEmbedFullMetres>=.18f&&r.backEmbedFullMetres<=.3f,"unbounded channel lining dimensions");
            Require(Digest(r.beforeCatalogSHA256)&&Digest(r.afterCatalogSHA256)&&r.beforeCatalogSHA256!=r.afterCatalogSHA256,"distinct original and proposed full catalogues required");
            Require(p.foundations!=null&&r.sourceFoundationIndex>=0&&r.sourceFoundationIndex<p.foundations.Length,"actual maintained source foundation index absent");var foundation=p.foundations[r.sourceFoundationIndex];Require(foundation!=null&&foundation.id==r.foundationId&&foundation.afterRoads&&!foundation.fillWater&&foundation.levelPoints?.Length>1&&foundation.points?.Length>=3,"actual indexed maintained source foundation differs");
            Require(p.hasGroundLattice&&p.groundLattice!=null,"actual refined owner cache absent");
            for(int i=1;i<r.axis.Length;i++)Require(new Vector2(r.axis[i].x-r.axis[i-1].x,r.axis[i].z-r.axis[i-1].z).sqrMagnitude>1e-8,"zero hydraulic axis segment");
            float Distance(RoaSectorSurface.Point q){float nearest=float.PositiveInfinity;for(int i=1;i<r.axis.Length;i++){var a=r.axis[i-1];var b=r.axis[i];var d=new Vector2(b.x-a.x,b.z-a.z);var v=new Vector2(q.x-a.x,q.z-a.z);nearest=Mathf.Min(nearest,(v-d*Mathf.Clamp01(Vector2.Dot(v,d)/d.sqrMagnitude)).magnitude);}return nearest;}
            foreach(var q in foundation.levelPoints)
            {
                Require(Distance(q)<.0001f,"lining axis differs from actual maintained source floor");
            }
            Require(r.halfReachNative+1e-5f>=foundation.points.Max(Distance)+foundation.blend,"lining excludes part of the actual source core/shoulder");
        }
        internal static void ValidateTrafficScopeRecipe(RoaSectorSurface.Profile p,Recipe r)=>ValidateRecipe(p,r);
        private static void Physical(ConvexVolume[] volumes)
        {
            Require(volumes!=null,"missing actual physical volume capture");var names=new HashSet<string>();
            foreach(var v in volumes)
            {
                Require(v!=null&&!string.IsNullOrEmpty(v.id)&&names.Add(v.id)&&v.vertices?.Length>=4&&v.indices?.Length>=12&&v.indices.Length%3==0&&v.vertices.All(q=>Finite(q.x)&&Finite(q.y)&&Finite(q.z))&&v.indices.All(i=>i>=0&&i<v.vertices.Length),"malformed actual physical volume");
                var edges=new Dictionary<string,int>();double volume=0;
                for(int j=0;j<v.indices.Length;j+=3)
                {
                    int a=v.indices[j],b=v.indices[j+1],c=v.indices[j+2];var n=Vector3.Cross(v.vertices[b]-v.vertices[a],v.vertices[c]-v.vertices[a]);Require(n.sqrMagnitude>1e-14f,"degenerate actual volume face");n=n.normalized;var distances=v.vertices.Select(q=>Vector3.Dot(n,q-v.vertices[a])).ToArray();Require(distances.All(x=>x<=1e-5f)||distances.All(x=>x>=-1e-5f),"nonconvex actual physical volume");volume+=Vector3.Dot(v.vertices[a],Vector3.Cross(v.vertices[b],v.vertices[c]))/6.0;
                    foreach(var pair in new[]{new[]{a,b},new[]{b,c},new[]{c,a}}){string key=Math.Min(pair[0],pair[1])+":"+Math.Max(pair[0],pair[1]);edges[key]=edges.TryGetValue(key,out int count)?count+1:1;}
                }
                Require(edges.Values.All(n=>n==2)&&Math.Abs(volume)>1e-10,"open/zero actual physical volume");
            }
        }
        private sealed class PhysicalVolumeIndex
        {
            private readonly ConvexVolume[] volumes;private readonly Dictionary<Vector3Int,List<int>> bins=new Dictionary<Vector3Int,List<int>>();private readonly List<int> overflow=new List<int>();private const float Cell=4,Pad=.00001f;
            public PhysicalVolumeIndex(ConvexVolume[] source){volumes=source;for(int i=0;i<source.Length;i++){Bounds b=BoundsOf(source[i].vertices);b.Expand(2*Pad);Require(Finite(b.min.x)&&Finite(b.min.y)&&Finite(b.min.z)&&Finite(b.max.x)&&Finite(b.max.y)&&Finite(b.max.z),"nonfinite physical bounds");int x0=Mathf.FloorToInt(b.min.x/Cell),x1=Mathf.FloorToInt(b.max.x/Cell),y0=Mathf.FloorToInt(b.min.y/Cell),y1=Mathf.FloorToInt(b.max.y/Cell),z0=Mathf.FloorToInt(b.min.z/Cell),z1=Mathf.FloorToInt(b.max.z/Cell);double count=((double)x1-x0+1)*((double)y1-y0+1)*((double)z1-z0+1);if(count>100000){overflow.Add(i);continue;}for(long x=x0;x<=x1;x++)for(long y=y0;y<=y1;y++)for(long z=z0;z<=z1;z++){var key=new Vector3Int((int)x,(int)y,(int)z);if(!bins.TryGetValue(key,out var rows))bins.Add(key,rows=new List<int>());rows.Add(i);}}}
            public IEnumerable<int> Near(Vector3[] prism){Bounds b=BoundsOf(prism);b.Expand(2*Pad);Require(Finite(b.min.x)&&Finite(b.min.y)&&Finite(b.min.z)&&Finite(b.max.x)&&Finite(b.max.y)&&Finite(b.max.z),"nonfinite prism bounds");var found=new HashSet<int>(overflow);int x0=Mathf.FloorToInt(b.min.x/Cell),x1=Mathf.FloorToInt(b.max.x/Cell),y0=Mathf.FloorToInt(b.min.y/Cell),y1=Mathf.FloorToInt(b.max.y/Cell),z0=Mathf.FloorToInt(b.min.z/Cell),z1=Mathf.FloorToInt(b.max.z/Cell);double count=((double)x1-x0+1)*((double)y1-y0+1)*((double)z1-z0+1);if(count>100000)return Enumerable.Range(0,volumes.Length);for(long x=x0;x<=x1;x++)for(long y=y0;y<=y1;y++)for(long z=z0;z<=z1;z++)if(bins.TryGetValue(new Vector3Int((int)x,(int)y,(int)z),out var rows))foreach(int i in rows)found.Add(i);return found.OrderBy(i=>i);}
        }
        public static int[] PhysicalHitsForFixture(ConvexVolume[] volumes,Vector3[] prism,int[] faces,bool indexed)
        {Physical(volumes);var candidates=indexed?new PhysicalVolumeIndex(volumes).Near(prism):Enumerable.Range(0,volumes.Length);return candidates.Where(i=>Intersects(prism,faces,volumes[i].vertices,volumes[i].indices)).ToArray();}
        public static Data BuildData(RoaSectorSurface.Profile p,Recipe recipe,Mesh originalBefore,Mesh actualAfter,Mesh actualWater,ConvexVolume[] actualTraffic,ConvexVolume[] actualBearings,RoaSolvedDryRoadRetaining.NativeBinding binding,RoaDryRoadNativePhysicalCapture.VerifiedNoAffectedTraffic noAffectedTraffic=null)
        {
            ValidateRecipe(p,recipe);Require(originalBefore!=null&&actualAfter!=null&&actualWater!=null&&binding!=null,"genuine original/after/water inputs required");Physical(actualTraffic);Physical(actualBearings);Require(actualTraffic.Length>0||noAffectedTraffic!=null,"required actual crossing traffic capture missing");if(actualTraffic.Length==0)noAffectedTraffic.AssertCurrent(p,recipe);else Require(noAffectedTraffic==null,"nonempty actual traffic cannot masquerade as absent");
            var before=new IndexedMesh(originalBefore.vertices,originalBefore.triangles);var after=new IndexedMesh(actualAfter.vertices,actualAfter.triangles);var water=actualWater.triangles.Length>0?new IndexedMesh(actualWater.vertices,actualWater.triangles):null;
            var sourceWaterVertices=(p.waterVertices??Array.Empty<RoaSectorSurface.Point>()).Select(q=>q.Vector).ToArray();var sourceWaterIndices=p.waterIndices??Array.Empty<int>();var sourceWater=sourceWaterIndices.Length>0?new IndexedMesh(sourceWaterVertices,sourceWaterIndices):null;
            Require(binding.ownerZoneId==p.zoneId&&binding.sourceGroundHash==p.groundLattice.geometryHash&&binding.sourceProfileHash==p.groundLattice.profileGeometryHash&&binding.beforeMeshHash==before.hash&&binding.afterMeshHash==after.hash&&binding.actualWaterMeshHash==MeshHash(actualWater.vertices,actualWater.triangles)&&new[]{binding.beforeCaptureSHA256,binding.afterCaptureSHA256,binding.trafficCaptureSHA256,binding.bearingsCaptureSHA256}.All(Digest),"wrong phase/owner or missing real native receipts");
            var physical=actualTraffic.Concat(actualBearings).ToArray();var physicalIndex=new PhysicalVolumeIndex(physical);var footprints=Footprints(recipe);var candidateIds=new HashSet<int>();foreach(var footprint in footprints)foreach(int id in after.Near(footprint))candidateIds.Add(id);
            var panels=new List<Panel>();double required=0,covered=0;float scale=p.gain/160;
            foreach(int id in candidateIds.OrderBy(i=>i))
            {
                var at=Up(after.Face(id));if(AreaXZ(at)<1e-10)continue;
                // A genuine capture may include transformed neighbouring support faces.
                // Emit only this owner's finite tile; retain the whole contact mesh for
                // back-face bearing across a shared seam. No terrain is synthesized here.
                var owned=Clip(at.ToList(),q=>q.x+p.width/2);owned=Clip(owned,q=>p.width/2-q.x);owned=Clip(owned,q=>q.z+p.depth/2);owned=Clip(owned,q=>p.depth/2-q.z);if(AreaXZ(owned)<1e-10)continue;
                var pending=new List<List<Vector3>>{owned};
                foreach(var footprint in footprints)
                {
                    var next=new List<List<Vector3>>();
                    foreach(var remainder in pending)
                    {
                        var inside=Inside(remainder,footprint);if(AreaXZ(inside)<1e-9){next.Add(remainder);continue;}required+=AreaXZ(inside);next.AddRange(Outside(remainder,footprint));
                        for(int k=1;k+1<inside.Count;k++)
                        {
                            var face=Up(new[]{inside[0],inside[k],inside[k+1]});if(AreaXZ(face)<1e-10)continue;foreach(var q in face)Require(Math.Abs(q.y-Height(at,q))<.00005,"clipped concrete leaves actual native face");
                            var normal=Vector3.Cross(face[1]-face[0],face[2]-face[0]).normalized;var v=face.Select(q=>q+normal*recipe.frontCoverFullMetres*scale).Concat(face.Select(q=>q-normal*recipe.backEmbedFullMetres*scale)).ToArray();
                            after.CoveredBelow(v.Skip(3).ToArray(),.005f*scale);var hull=PrismFootprint(v);
                            RoaSolvedDryRoadRetainingProducer.ActuallyDry(hull,before,water,scale);RoaSolvedDryRoadRetainingProducer.ActuallyDry(hull,after,water,scale);RoaSolvedDryRoadRetainingProducer.ActuallyDry(hull,before,sourceWater,scale);RoaSolvedDryRoadRetainingProducer.ActuallyDry(hull,after,sourceWater,scale);
                            foreach(int physicalId in physicalIndex.Near(v)){var volume=physical[physicalId];Require(!Intersects(v,Faces,volume.vertices,volume.indices),"hydraulic concrete intersects actual 3D volume "+volume.id);}
                            panels.Add(new Panel{afterTriangleId=id,sourceAfter=Points(at),face=Points(face),vertices=Points(v)});covered+=AreaXZ(face);
                        }
                    }
                    pending=next;if(pending.Count==0)break;
                }
            }
            Require(panels.Count>0&&required>0&&Math.Abs(required-covered)<=Math.Max(1e-6,required*1e-5),"maintained channel face coverage incomplete");
            var data=new Data{schema=DataSchema,id=recipe.id,hydraulicOwnerId=recipe.hydraulicOwnerId,ownerZoneId=p.zoneId,recipeHash=RecipeHash(recipe),beforeCatalogSHA256=recipe.beforeCatalogSHA256,afterCatalogSHA256=recipe.afterCatalogSHA256,sourceGroundHash=binding.sourceGroundHash,sourceProfileHash=binding.sourceProfileHash,beforeMeshHash=before.hash,afterMeshHash=after.hash,waterMeshHash=binding.actualWaterMeshHash,sourceWaterMeshHash=MeshHash(sourceWaterVertices,sourceWaterIndices),beforeCaptureSHA256=binding.beforeCaptureSHA256,afterCaptureSHA256=binding.afterCaptureSHA256,trafficCaptureSHA256=binding.trafficCaptureSHA256,bearingsCaptureSHA256=binding.bearingsCaptureSHA256,trafficHash=VolumesHash(actualTraffic),bearingsHash=VolumesHash(actualBearings),frontCoverFullMetres=recipe.frontCoverFullMetres,backEmbedFullMetres=recipe.backEmbedFullMetres,panels=panels.ToArray(),requiredFaceArea=required,coveredFaceArea=covered};data.geometryHash=GeometryHash(data);return data;
        }
        public static Verified Verify(RoaSectorSurface.Profile p,Recipe recipe,Data candidate,Mesh before,Mesh after,Mesh water,ConvexVolume[] traffic,ConvexVolume[] bearings,NativeBinding binding,RoaDryRoadNativePhysicalCapture.VerifiedNoAffectedTraffic noAffectedTraffic=null)
        {
            Require(candidate!=null&&candidate.geometryHash==GeometryHash(candidate),"hydraulic candidate bytes altered");var replay=BuildData(p,recipe,before,after,water,traffic,bearings,binding,noAffectedTraffic);Require(candidate.geometryHash==replay.geometryHash,"independent hydraulic coverage replay rejected derived bytes");return new Verified(candidate);
        }
        // One mesh per owner, not thousands of GameObjects/colliders. No auto-publication.
        public static Mesh BuildClosedMesh(Verified verified)
        {
            Require(verified!=null,"independent exact hydraulic replay required before concrete mesh construction");var data=verified.data;Require(data!=null&&data.geometryHash==verified.acceptedHash&&data.geometryHash==GeometryHash(data)&&data.panels.Length>0,"unbound hydraulic concrete buffers");var v=new Vector3[data.panels.Length*6];var ix=new int[data.panels.Length*Faces.Length];
            for(int i=0;i<data.panels.Length;i++){var panel=data.panels[i];Require(panel.vertices?.Length==6,"invalid hydraulic prism");for(int j=0;j<6;j++)v[i*6+j]=panel.vertices[j].Vector;for(int j=0;j<Faces.Length;j++)ix[i*Faces.Length+j]=i*6+Faces[j];}
            var mesh=new Mesh{name="MaintainedHydraulicLining_"+data.ownerZoneId,indexFormat=IndexFormat.UInt32,vertices=v,triangles=ix};mesh.RecalculateBounds();mesh.RecalculateNormals();return mesh;
        }
    }
}
#endif
