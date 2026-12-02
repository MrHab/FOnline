#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using RealmOfAshes.Game;
using RealmOfAshes.Editor;
using Kromka;
using Kromka.Authoring;
using Kromka.EditorTools;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using static RealmOfAshes.World.RoaSolvedDryRoadRetaining;
using Object=UnityEngine.Object;
namespace RealmOfAshes.EditorTools
{
    public static partial class RoaDryRoadNativePhysicalCapture
    {
        private static bool HydraulicContactScope(Vector3[] actual,RoaSectorSurface.Point[] axis,float radius)
        {
            Bounds box=BoundsOf(actual);Vector2 min=new Vector2(box.min.x,box.min.z),max=new Vector2(box.max.x,box.max.z);
            float PointBox(Vector2 p)=>new Vector2(Mathf.Max(min.x-p.x,0,p.x-max.x),Mathf.Max(min.y-p.y,0,p.y-max.y)).sqrMagnitude;
            float PointSegment(Vector2 q,Vector2 a,Vector2 b){Vector2 d=b-a;return(q-a-d*Mathf.Clamp01(Vector2.Dot(q-a,d)/d.sqrMagnitude)).sqrMagnitude;}
            for(int i=1;i<axis.Length;i++)
            {
                Vector2 a=new Vector2(axis[i-1].x,axis[i-1].z),b=new Vector2(axis[i].x,axis[i].z),d=b-a;float lo=0,hi=1;
                bool clipped=true;for(int k=0;k<2;k++){float av=k==0?a.x:a.y,dv=k==0?d.x:d.y,mn=k==0?min.x:min.y,mx=k==0?max.x:max.y;if(Mathf.Abs(dv)<1e-12f){if(av<mn||av>mx)clipped=false;continue;}float t0=(mn-av)/dv,t1=(mx-av)/dv;if(t0>t1){float save=t0;t0=t1;t1=save;}lo=Mathf.Max(lo,t0);hi=Mathf.Min(hi,t1);}if(clipped&&lo<=hi)return true;
                float distance=Mathf.Min(PointBox(a),PointBox(b));foreach(var q in new[]{min,max,new Vector2(min.x,max.y),new Vector2(max.x,min.y)})distance=Mathf.Min(distance,PointSegment(q,a,b));if(distance<=radius*radius)return true;
            }
            return false;
        }
        // Contact ownership follows whole indexed support faces, not only an
        // analytic mask at a body's centre. Remote inventory is never accepted
        // as grounded: all geometry remains in the exact concrete SAT input.
        private sealed class HydraulicIncidentContactScope
        {
            private readonly IndexedMesh mesh;private readonly HashSet<int> influenced=new HashSet<int>();
            private readonly RoaSectorSurface.Point[] axis;private readonly float concreteReach;
            private readonly Dictionary<string,JObject> decisions=new Dictionary<string,JObject>(StringComparer.Ordinal);
            public string meshHash=>mesh.hash;public int sourceTriangleCount=>influenced.Count;
            public readonly JArray pavementContactSources=new JArray();
            private static double SegmentDistanceSquared(Vector3 p,Vector3 a,Vector3 b)
            {double dx=(double)b.x-a.x,dz=(double)b.z-a.z,den=dx*dx+dz*dz,t=den==0?0:Math.Max(0,Math.Min(1,(((double)p.x-a.x)*dx+((double)p.z-a.z)*dz)/den));double x=p.x-a.x-t*dx,z=p.z-a.z-t*dz;return x*x+z*z;}
            private static bool Contains(Vector3 p,Vector3[] polygon)
            {bool inside=false;for(int i=0,j=polygon.Length-1;i<polygon.Length;j=i++){var a=polygon[i];var b=polygon[j];if(SegmentDistanceSquared(p,a,b)<=1e-10)return true;if((a.z>p.z)!=(b.z>p.z)&&p.x<(double)(b.x-a.x)*(p.z-a.z)/(b.z-a.z)+a.x)inside=!inside;}return inside;}
            private static bool Touches(Vector3[] a,Vector3[] b,float reach)
            {
                if(a.Any(q=>Contains(q,b))||b.Any(q=>Contains(q,a)))return true;double r2=((double)reach+1e-5)*(reach+1e-5);
                for(int i=0;i<a.Length;i++)for(int j=0;j<b.Length;j++)
                {
                    var aa=a[i];var ab=a[(i+1)%a.Length];var ba=b[j];var bb=b[(j+1)%b.Length];double u=CrossXZ(aa,ab,ba),v=CrossXZ(aa,ab,bb),w=CrossXZ(ba,bb,aa),z=CrossXZ(ba,bb,ab);
                    if(u*v<=0&&w*z<=0&&Math.Max(Math.Min(aa.x,ab.x),Math.Min(ba.x,bb.x))<=Math.Min(Math.Max(aa.x,ab.x),Math.Max(ba.x,bb.x))+1e-5&&Math.Max(Math.Min(aa.z,ab.z),Math.Min(ba.z,bb.z))<=Math.Min(Math.Max(aa.z,ab.z),Math.Max(ba.z,bb.z))+1e-5)return true;
                    if(Math.Min(Math.Min(SegmentDistanceSquared(aa,ba,bb),SegmentDistanceSquared(ab,ba,bb)),Math.Min(SegmentDistanceSquared(ba,aa,ab),SegmentDistanceSquared(bb,aa,ab)))<=r2)return true;
                }
                return false;
            }
            private static Vector3[] Rectangle(Bounds b,float pad)
            {return new[]{new Vector3(b.min.x-pad,0,b.min.z-pad),new Vector3(b.max.x+pad,0,b.min.z-pad),new Vector3(b.max.x+pad,0,b.max.z+pad),new Vector3(b.min.x-pad,0,b.max.z+pad)};}
            private static RoaSectorSurface.Point[] Simplify(RoaSectorSurface.Point[] points)
            {
                if(points.Length<=2)return points;double largest=0;int at=0;for(int i=1;i<points.Length-1;i++){double d=SegmentDistanceSquared(points[i].Vector,points[0].Vector,points[points.Length-1].Vector);if(d>largest){largest=d;at=i;}}
                if(largest<=9e-10)return new[]{points[0],points[points.Length-1]};var left=Simplify(points.Take(at+1).ToArray());return left.Take(left.Length-1).Concat(Simplify(points.Skip(at).ToArray())).ToArray();
            }
            public HydraulicIncidentContactScope(Mesh after,Vector3[] polygon,float blend,RoaSectorSurface.Point[] fullAxis,float reach)
            {
                Require(polygon?.Length>=3&&Finite(blend)&&blend>=0&&fullAxis?.Length>=2&&Finite(reach)&&reach>0,"invalid finite maintained contact source");mesh=new IndexedMesh(after.vertices,after.triangles);axis=Simplify(fullAxis);Require(axis.Length<=16,"finite maintained scope needs bounded exact source axis");concreteReach=reach+.0001f;
                foreach(int id in mesh.Near(Rectangle(BoundsOf(polygon),blend+1e-5f)))if(Touches(mesh.Face(id),polygon,blend))influenced.Add(id);
                Require(influenced.Count>0,"finite maintained source has no actual indexed support faces");
            }
            public void IncludePavements(RoaSectorSurface.Profile p)
            {
                foreach(var soil in HydraulicPContactSources(p))
                {
                    int before=influenced.Count;var polygon=soil.points.Select(q=>q.Vector).ToArray();int touched=0;foreach(int id in mesh.Near(Rectangle(BoundsOf(polygon),soil.blend+1e-5f)))if(Touches(mesh.Face(id),polygon,soil.blend)){influenced.Add(id);touched++;}Require(touched>0,"actual P soil has no incident indexed support triangles");
                    pavementContactSources.Add(new JObject{["pavementId"]=soil.pavementId,["ownerZoneId"]=soil.pavementOwnerZoneId,["pavementSourceSHA256"]=soil.pavementSourceSHA256,["pavementGeometryHash"]=soil.pavementGeometryHash,["actualSoilCore"]=new JArray(polygon.Select(V)),["actualSoilBlend"]=soil.blend,["actualIntersectedSupportTriangles"]=touched,["additionalUnionTriangles"]=influenced.Count-before,["completeIndexedIncidentHaloChecked"]=true});
                }
            }
            public readonly JArray authoredRoadContactSources=new JArray();
            public void IncludeAuthoredRoads(RoaSectorSurface.Profile p,HydraulicAuthoredRoadContacts plan)
            {
                if(plan==null)return;foreach(var row in plan.Corridors(p.zoneId))
                {
                    string id=row.Value<string>("corridorId");int before=influenced.Count;var actual=new HashSet<int>();int segments=0;foreach(var phase in new[]{"before","after"}){var source=JObject.Parse(row.Value<string>(phase=="before"?"beforeCorridorJSON":"canonicalCorridorJSON"));var c=source.ToObject<RoaSectorSurface.Corridor>();var axis=c.earthworkPoints??c.points;Require(axis?.Length>1&&Finite(c.halfWidth)&&c.halfWidth>0&&Finite(c.blend)&&c.blend>=0,"invalid authored road incident contact source");float radius=c.halfWidth+c.blend;foreach(int i in ((JArray)row[phase=="before"?"changedBeforeSegmentIndices":"changedAfterSegmentIndices"]).Values<int>()){Require(i>0&&i<axis.Length,"authored changed segment outside bound source");var line=new[]{axis[i-1].Vector,axis[i].Vector};Require((new Vector2(line[1].x-line[0].x,line[1].z-line[0].z)).sqrMagnitude>0,"zero authored road source segment");segments++;foreach(int face in mesh.Near(Rectangle(BoundsOf(line),radius+1e-5f)))if(Touches(mesh.Face(face),line,radius)){influenced.Add(face);actual.Add(face);}}}Require(actual.Count>0||p.zoneId=="z_10_02","authored changed road lacks actual native incident faces");authoredRoadContactSources.Add(new JObject{["corridorId"]=id,["canonicalCorridorSHA256"]=row["canonicalCorridorSHA256"].DeepClone(),["beforeCorridorSHA256"]=row["beforeCorridorSHA256"].DeepClone(),["actualChangedOldAndNewSegmentCount"]=segments,["actualTouchedAfterTriangleIds"]=new JArray(actual.OrderBy(q=>q)),["additionalUnionTriangles"]=influenced.Count-before,["completeOldAndNewIncidentNativeFaceUnion"]=true});
                }
            }
            public bool Requires(Vector3[] actual,bool optionalPlacementContact=false)
            {
                string geometry=MeshHash(actual,Array.Empty<int>());var bounds=BoundsOf(actual);var rect=Rectangle(bounds,.02f);var support=mesh.Near(rect).Where(id=>Touches(mesh.Face(id),rect,0)).ToArray();var affected=support.Where(influenced.Contains).ToArray();bool concrete=HydraulicContactScope(actual,axis,concreteReach),required=optionalPlacementContact||concrete||affected.Length>0;
                decisions[geometry]=new JObject{["schema"]="roa.maintainedHydraulicNativeContactOwnership.v1",["actualGeometrySHA256"]=geometry,["actualAfterMeshSHA256"]=mesh.hash,["actualFullGeometryBoundsMin"]=V(bounds.min),["actualFullGeometryBoundsMax"]=V(bounds.max),["guardSkinNativeMetres"]=.02f,["actualIntersectedAfterTriangleIds"]=new JArray(support),["actualSourceInfluencedAfterTriangleIds"]=new JArray(affected),["finiteConcreteOffsetFootprintOverlap"]=concrete,["contactRequired"]=required,["reviewedOptionalPlacementContactRequired"]=optionalPlacementContact,["outsideScopeContactAccepted"]=false,["completeGeometrySATRequired"]=true};return required;
            }
            public void Attach(JObject bearings)
            {
                var rows=(JArray)bearings["inventory"];var accounted=new HashSet<string>(StringComparer.Ordinal);int native=0,required=0;foreach(JObject row in rows){string key=row.Value<string>("nativeContactScopeInputGeometryHash");if(key==null)continue;Require(decisions.TryGetValue(key,out var evidence)&&evidence.Value<bool>("contactRequired")==row.Value<bool>("finiteConstructionContactRequired"),"native finite contact inventory lacks bound actual geometry decision");row["finiteConstructionContactEvidence"]=evidence.DeepClone();accounted.Add(key);native++;if(row.Value<bool>("finiteConstructionContactRequired"))required++;}
                Require(rows.Count==bearings.Value<int>("canonicalObjectCount")&&accounted.SetEquals(decisions.Keys),"finite contact inventory accounting incomplete");bearings["finiteContactAccounting"]=new JObject{["canonicalSourceObjects"]=rows.Count,["actualNativeStaticObjects"]=native,["contactRequiredObjects"]=required,["outsideFiniteContactObjects"]=native-required,["explicitOtherSourceRoles"]=rows.Count-native,["allNativeGeometryRetainedForSAT"]=true,["unknownInsideSkipped"]=false,["outsideContactIsNotWorldAcceptance"]=true};
            }
        }

        private static RoaSectorSurface.Foundation[] HydraulicPContactSources(RoaSectorSurface.Profile p)
        {
            var bridges=(p.bridges??Array.Empty<RoaSectorSurface.Route>()).Where(b=>b.dryApproachPavement).ToArray();var soils=(p.foundations??Array.Empty<RoaSectorSurface.Foundation>()).Where(f=>f.dryApproachPavementSubbase).ToArray();Require(bridges.Select(b=>b.id).Distinct().Count()==bridges.Length&&soils.Select(f=>f.pavementId).Distinct().Count()==soils.Length&&soils.Length==bridges.Length&&new HashSet<string>(soils.Select(f=>f.pavementId),StringComparer.Ordinal).SetEquals(bridges.Select(b=>b.id)),"actual P contact union has missing/duplicate soil or deck");
            foreach(var soil in soils)
            {
                Require(!soil.foreign&&soil.pavementOwnerZoneId==p.zoneId,"unknown foreign P contact projection requires explicit source frame validation");var bridge=bridges.SingleOrDefault(b=>b.id==soil.pavementId);Require(bridge!=null&&soil.afterRoads&&!soil.nativePadSupport&&!soil.nativeRoot&&!soil.fillWater&&!soil.cutOnly&&soil.points?.Length>=3&&Finite(soil.blend)&&soil.blend>0&&soil.levelPoints?.Length>=2,"actual P contact source kind/complete polygon differs");Require(!string.IsNullOrEmpty(soil.pavementSourceSHA256)&&soil.pavementSourceSHA256==bridge.pavementSourceSHA256&&soil.pavementGeometryHash==bridge.pavementGeometryHash&&!string.IsNullOrEmpty(soil.pavementRoadControlsSHA256),"actual P contact source/deck/controls binding differs");var data=RoaDryApproachPavement.BuildData(p,bridge);Require(data.vertices.Length>=8&&data.indices.Length>=24,"actual closed P producer geometry absent");
            }
            return soils;
        }
        private static JObject HydraulicPContactScopeFixture(RoaSectorSurface.Profile p,Mesh after)
        {
            var soil=HydraulicPContactSources(p).Single();var source=new HydraulicIncidentContactScope(after,soil.points.Select(q=>q.Vector).ToArray(),soil.blend,soil.levelPoints,soil.blend+1);source.IncludePavements(p);var negatives=new JArray();
            void Reject(string name,string expectedReason,Action<RoaSectorSurface.Profile> change){string encoded=RoaFiniteRoadFormation.EncodeProfile(p);var other=RoaFiniteRoadFormation.DecodeProfile(encoded);Require(JToken.DeepEquals(JObject.Parse(encoded),JObject.Parse(RoaFiniteRoadFormation.EncodeProfile(other))),"P scope canonical negative clone changed before mutation");HydraulicPContactSources(other);change(other);bool held=false;string actualReason=null;string exactExpectedReason="Dry road retaining: "+expectedReason;try{HydraulicPContactSources(other);}catch(InvalidOperationException error){actualReason=error.Message;held=actualReason==exactExpectedReason;}Require(held,"P contact scope negative missed exact predicate "+name+" actual="+actualReason);negatives.Add(new JObject{["case"]=name,["positiveCanonicalClonePassed"]=true,["expectedError"]=exactExpectedReason,["actualError"]=actualReason});}
            Reject("missing-P-subbase","actual P contact union has missing/duplicate soil or deck",q=>q.foundations=q.foundations.Where(f=>!f.dryApproachPavementSubbase).ToArray());Reject("wrong-P-source-hash","actual P contact source/deck/controls binding differs",q=>q.foundations.Single(f=>f.dryApproachPavementSubbase).pavementSourceSHA256=new string('0',64));Reject("wrong-P-owner","unknown foreign P contact projection requires explicit source frame validation",q=>q.foundations.Single(f=>f.dryApproachPavementSubbase).pavementOwnerZoneId="z_10_03");Reject("two-decks-duplicate-soil-omits-other-deck","actual P contact union has missing/duplicate soil or deck",q=>{var extraProfile=RoaFiniteRoadFormation.DecodeProfile(RoaFiniteRoadFormation.EncodeProfile(q));var extra=extraProfile.bridges.Single(b=>b.dryApproachPavement);extra.id+="_fixture_second";q.bridges=q.bridges.Concat(new[]{extra}).ToArray();var duplicate=extraProfile.foundations.Single(f=>f.dryApproachPavementSubbase);q.foundations=q.foundations.Concat(new[]{duplicate}).ToArray();});
            return new JObject{["actualSourceInfluencedTriangleCount"]=source.sourceTriangleCount,["pavementContactSources"]=source.pavementContactSources.DeepClone(),["negativeCases"]=negatives,["actualNativeContactAccepted"]=false};
        }

        // Invokes the real renderer/structure producer. No rectangle substitute
        // for Ribbon coverage, inferred slab thickness, or invented pier boxes.
        private sealed class HydraulicNativeBridges:IDisposable
        {
            private readonly RoaSectorSurface.Profile owner;private readonly GameObject root;
            private readonly Dictionary<string,RoaMeshSurfaceHeight> tops=new Dictionary<string,RoaMeshSurfaceHeight>();
            public readonly JArray evidence=new JArray();public readonly List<ConvexVolume> structures=new List<ConvexVolume>();
            public HydraulicNativeBridges(RoaSectorSurface.Profile p,RoaSectorSurface component,RoaGlobalMapRelief relief)
            {
                owner=p;Require(p.railInfrastructure==null||p.railInfrastructure.Length==0,"hydraulic native bridge stage needs separate actual rail/cover capture");root=new GameObject("HydraulicActualBridgeCapture");var generated=(Transform)typeof(RoaSectorSurface).GetField("_generatedRoot",BindingFlags.NonPublic|BindingFlags.Instance).GetValue(component);Require(generated!=null,"actual native source owner frame absent");root.transform.SetParent(generated,false);
                var flags=BindingFlags.NonPublic|BindingFlags.Instance;var material=(Material)typeof(RoaSectorSurface).GetMethod("ColorMaterial",flags).Invoke(component,new object[]{"HydraulicActualBridgeCapture",Color.gray});
                var meshes=(List<Mesh>)typeof(RoaSectorSurface).GetField("_meshes",flags).GetValue(component);
                foreach(var bridge in p.bridges??Array.Empty<RoaSectorSurface.Route>())
                {
                    if(bridge.dryApproachPavement)
                    {
                        Require(bridge.style=="metalService","unknown hydraulic P style");var data=RoaDryApproachPavement.BuildData(p,bridge);int half=data.vertices.Length/2;
                        Require(half>=6&&data.vertices.Length==half*2&&data.vertices.All(v=>Mathf.Abs(v.x)<p.width/2&&Mathf.Abs(v.z)<p.depth/2),"hydraulic P needs complete finite owner-bound source volume");
                        var raw=(Mesh)typeof(RoaSectorSurface).GetMethod("MakeMesh",flags).Invoke(component,new object[]{bridge.id,data.vertices,data.indices,data.uv});var clipped=(Mesh)typeof(RoaSectorSurface).GetMethod("ClipToSector",flags).Invoke(component,new object[]{raw});
                        typeof(RoaSectorSurface).GetMethod("RenderMesh",flags).Invoke(component,new object[]{root.transform,"SectorBridge_"+bridge.id,clipped,material,true});
                        var node=root.transform.Find("SectorBridge_"+bridge.id);var closed=node?.GetComponent<MeshFilter>()?.sharedMesh;Require(closed!=null&&node.GetComponent<MeshCollider>()?.sharedMesh==closed&&closed.triangles.Length==data.indices.Length&&Enumerable.Range(0,data.indices.Length).All(i=>closed.vertices[closed.triangles[i]].Equals(data.vertices[data.indices[i]])),"actual P renderer/collider volume differs from true producer");
                        var topIndices=new List<int>();int prisms=0;foreach(int at in Enumerable.Range(0,data.indices.Length/3).Select(i=>i*3))
                        {
                            int a=data.indices[at],b=data.indices[at+1],c=data.indices[at+2];if(a>=half||b>=half||c>=half)continue;topIndices.AddRange(new[]{a,b,c});
                            var vertices=new[]{data.vertices[a],data.vertices[b],data.vertices[c],data.vertices[a+half],data.vertices[b+half],data.vertices[c+half]};
                            Require(Enumerable.Range(0,3).All(i=>vertices[i].x==vertices[i+3].x&&vertices[i].z==vertices[i+3].z&&vertices[i].y>vertices[i+3].y),"actual P top/bottom vertex correspondence changed");
                            // Exact triangular partition of the real closed volume; no
                            // AABB/pier replacement and no volume outside the producer.
                            structures.Add(new ConvexVolume{id=p.zoneId+"/"+bridge.id+"/ActualPTopTriangle/"+prisms,vertices=vertices,indices=new[]{0,1,2,3,5,4,0,3,1,1,3,4,1,4,2,2,4,5,2,5,0,0,5,3}});prisms++;
                        }
                        Require(topIndices.Count>0&&prisms==topIndices.Count/3,"actual P top domain missing");var topMesh=new Mesh{name="HydraulicActualPTop_"+bridge.id,vertices=data.vertices.Take(half).ToArray(),triangles=topIndices.ToArray()};topMesh.RecalculateBounds();meshes.Add(topMesh);tops.Add(bridge.id,new RoaMeshSurfaceHeight(topMesh));
                        evidence.Add(new JObject{["zoneId"]=p.zoneId,["bridgeId"]=bridge.id,["actualProducer"]="RoaDryApproachPavement.BuildData+RoaSectorSurface.MakeMesh/ClipToSector/RenderMesh",["actualNamedMesh"]=node.name,["actualColliderSameMesh"]=true,["actualClosedMeshSHA256"]=MeshHash(closed.vertices,closed.triangles),["sourcePGeometryHash"]=bridge.pavementGeometryHash,["actualClippedTopMeshSHA256"]=MeshHash(topMesh.vertices,topMesh.triangles),["actualTopVertices"]=half,["actualTopTriangles"]=prisms,["actualTriangularClosedVolumePartitions"]=prisms,["genericBridgeStructureUsed"]=false,["savedSceneAccepted"]=false});continue;
                    }
                    Require(bridge.style=="metalService"&&!bridge.dryApproachPavement,"hydraulic native bridge capture only supports current real metalService products");int start=meshes.Count;
                    typeof(RoaSectorSurface).GetMethod("Ribbon",flags).Invoke(component,new object[]{root.transform,bridge,relief,material,true});
                    typeof(RoaSectorSurface).GetMethod("BridgeStructure",flags).Invoke(component,new object[]{root.transform,bridge,relief,material});
                    var top=root.transform.Find("SectorBridge_"+bridge.id)?.GetComponent<MeshFilter>()?.sharedMesh;Require(top!=null&&top.triangles.Length>0,"actual clipped native bridge top absent");tops.Add(bridge.id,new RoaMeshSurfaceHeight(top));
                    var parts=new JArray();foreach(var mesh in meshes.Skip(start).Where(m=>m!=null&&!m.name.EndsWith("_Cut",StringComparison.Ordinal)&&(m.name=="BridgeStructure_"+bridge.id||m.name=="BridgeHandrails_"+bridge.id||m.name=="BridgeAbutments_"+bridge.id||m.name=="BridgeWaterSideGuards_"+bridge.id)))
                    {
                        var v=mesh.vertices;var ix=mesh.triangles;Require(v.Length%8==0&&ix.Length==v.Length/8*36,"actual bridge producer box topology changed");Require(v.All(q=>Mathf.Abs(q.x)<=p.width/2&&Mathf.Abs(q.z)<=p.depth/2),"clipped/open bridge structure requires explicit native closed-volume capture");
                        for(int k=0;k<v.Length/8;k++){int[] indices=ix.Skip(k*36).Take(36).Select(id=>id-k*8).ToArray();Require(indices.All(id=>id>=0&&id<8),"actual source bridge primitive ownership changed");structures.Add(new ConvexVolume{id=p.zoneId+"/"+bridge.id+"/"+mesh.name+"/"+k,vertices=v.Skip(k*8).Take(8).ToArray(),indices=indices});}
                        parts.Add(new JObject{["name"]=mesh.name,["meshSHA256"]=MeshHash(v,ix),["vertices"]=v.Length,["triangles"]=ix.Length/3,["actualClosedSourceBoxes"]=v.Length/8});
                    }
                    Require(parts.Count>0,"actual load-carrying bridge structure absent");evidence.Add(new JObject{["zoneId"]=p.zoneId,["bridgeId"]=bridge.id,["actualProducer"]="RoaSectorSurface.Ribbon+BridgeStructure",["actualClippedTopMeshSHA256"]=MeshHash(top.vertices,top.triangles),["actualTopVertices"]=top.vertexCount,["actualTopTriangles"]=top.triangles.Length/3,["closedStructureParts"]=parts,["savedSceneAccepted"]=false});
                }
            }
            public float? Height(RoaSectorSurface.Profile p,float x,float z,float reference)
            {
                var selected=RoaSectorSurface.BridgeAt(p,x,z);if(p.zoneId!=owner.zoneId){Require(selected==null,"adjacent actual bridge layer requires its own native capture, never soil fallback");return null;}
                if(selected==null){foreach(var pair in tops)Require(!pair.Value.TryHeight(x,z,out _),"native rendered bridge exists where runtime source coverage is absent");return null;}
                Require(tops.TryGetValue(selected.id,out var top),"selected bridge has no actual native mesh");Require(top.TryHeight(x,z,out float h),"selected bridge has no actual native top triangle");return h;
            }
            public void Dispose(){if(root!=null)Object.DestroyImmediate(root);}
        }
        private static Dictionary<string,int> HydraulicSourceIndices(string catalog,JArray owners,out JObject field)
        {
            var result=new Dictionary<string,int>();field=null;int count=0;var wanted=new HashSet<string>(owners.OfType<JObject>().Select(o=>o.Value<string>("zoneId")));
            using(var stream=File.OpenText(catalog))using(var reader=new Newtonsoft.Json.JsonTextReader(stream))
            {
                Require(reader.Read()&&reader.TokenType==Newtonsoft.Json.JsonToken.StartObject,"invalid hydraulic full catalog");while(reader.Read()&&reader.TokenType!=Newtonsoft.Json.JsonToken.EndObject){Require(reader.TokenType==Newtonsoft.Json.JsonToken.PropertyName,"invalid hydraulic catalog field");string key=(string)reader.Value;Require(reader.Read(),"truncated hydraulic catalog");if(key=="relief")field=JObject.Load(reader);else if(key=="profiles"){while(reader.Read()&&reader.TokenType!=Newtonsoft.Json.JsonToken.EndArray){var p=JObject.Load(reader);count++;string id=p.Value<string>("zoneId");if(!wanted.Contains(id))continue;var f=(JArray)p["foundations"];var indices=f.Select((v,i)=>new{v,i}).Where(v=>v.v.Value<string>("worldKey")=="world_zero_collector_connected").Select(v=>v.i).ToArray();Require(indices.Length==1&&p["sharedHydraulicBoundary"]!=null,"typed actual maintained source absent");result.Add(id,indices[0]);}}else reader.Skip();}
            }
            Require(count==197&&result.Count==2,"hydraulic full197 source union mismatch");return result;
        }
        private static void RequireHydraulicCodeBindings(JObject request)
        {
            foreach(string relative in new[]{"Editor/RoaDryRoadNativePhysicalCapture.cs","Editor/RoaDryRoadNativePhysicalCapture.Hydraulic.cs","Editor/RoaDryRoadNativePhysicalCapture.HydraulicGroundContinuation.cs","Editor/RoaDryRoadNativePhysicalCapture.HydraulicTrafficScope.cs","Editor/RoaDryRoadNativePhysicalCapture.HydraulicSourceIdentity.cs","Editor/RoaFacilityExteriorBaker.cs","Editor/RoaCityAppearanceBaker.cs","Editor/KromkaSiteBuilder.cs","Editor/RoaMaintainedHydraulicLiningProducer.cs","Editor/RoaNativeBearingSemantics.cs","Editor/RoaSolvedDryRoadRetainingNativeStage.cs","Editor/RoaSectorSurfaceBaker.cs","Editor/RoaCanonicalSourceTransforms.cs","Scripts/World/RoaSectorSurface.cs"})
            {string file=Path.GetFullPath(Path.Combine(Application.dataPath,relative));var rows=((JArray)request["bindings"]).OfType<JObject>().Where(r=>string.Equals(Path.GetFullPath(r.Value<string>("file")),file,StringComparison.OrdinalIgnoreCase)).ToArray();Require(rows.Length==1,"missing explicit hydraulic producer/semantics code binding "+relative);Bound(request,rows[0]);}
        }
        private static JObject RestoreHydraulicSourceInventory(RoaUnityLocationScene location,RoaSectorSurface.Profile p,JObject definition,JObject owner,HydraulicAuthoredRoadContacts authoredContacts)
        {
            var rows=((JArray)definition["objects"]).OfType<JObject>().ToArray();var archive=(definition["surfaceSource"]?["removedObjects"] as JArray??new JArray()).OfType<JObject>().ToDictionary(q=>q.Value<string>("id"),StringComparer.Ordinal);var present=new HashSet<string>(location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true).Select(m=>m.StableObjectId),StringComparer.Ordinal);
            var missing=rows.Where(q=>!present.Contains(q.Value<string>("id"))&&archive.ContainsKey(q.Value<string>("id"))&&q["urbanPlacement"]?.Value<bool?>("active")!=false&&!(p.placements??Array.Empty<RoaSectorSurface.Placement>()).Any(c=>c.id==q.Value<string>("id")&&c.remove)).OrderBy(q=>q.Value<string>("id"),StringComparer.Ordinal).ToArray();
            foreach(var row in missing){var original=archive[row.Value<string>("id")];Require((RoaCanonicalSourceTransforms.SameCanonicalValue(row,original)||(authoredContacts?.RestoredSourceAllowed(p.zoneId,row,original)??false))&&row.Value<string>("model")==original.Value<string>("model")&&row.Value<string>("prefab")==original.Value<string>("prefab")&&(row["entity"]==null||row["entity"].Type==JTokenType.Null)&&row.Value<bool?>("interactive")!=true&&row.Value<bool?>("nativeSupport")!=true,"missing active source requires an unknown/functional constructor "+row.Value<string>("id"));}
            string scratch=null;if(missing.Length>0)
            {
                scratch=Path.GetFullPath(owner.Value<string>("sourceRestorationScratch")??throw new InvalidOperationException("explicit external source restoration scratch required"));string repo=Path.GetFullPath(Path.Combine(Application.dataPath,"../.."));Require(!scratch.StartsWith(repo+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)&&!File.Exists(scratch),"source restoration scratch must be new and external");Directory.CreateDirectory(Path.GetDirectoryName(scratch));var exact=definition.DeepClone();var selection=new RoaSectorSurface.Profile{placements=missing.Select(q=>new RoaSectorSurface.Placement{id=q.Value<string>("id"),remove=false}).ToArray()};RoaSectorSurfaceBaker.RestoreArchivedOptionalObjects(location,selection,definition,scratch);Require(JToken.DeepEquals(exact,definition)&&JToken.DeepEquals(JObject.Parse(File.ReadAllText(scratch)),definition),"real optional source constructor changed the active canonical document");RoaCanonicalSourceTransforms.Apply(location,definition);
                var actual=location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true);foreach(var row in missing){var matches=actual.Where(m=>m.StableObjectId==row.Value<string>("id")&&m.ServerArchetypeId==row.Value<string>("model")).ToArray();Require(matches.Length==1,"real optional source constructor omitted/duplicated canonical root");var expected=RoaZoneKitCatalog.Instance.Find(row.Value<string>("prefab")??row.Value<string>("model"));Require(expected!=null&&PrefabUtility.GetCorrespondingObjectFromSource(matches[0].gameObject)==expected,"actual restored prefab differs from canonical mapped source");}
            }
            return new JObject{["actualProducer"]="RoaSectorSurfaceBaker.RestoreArchivedOptionalObjects",["restoredActiveCanonicalIds"]=new JArray(missing.Select(q=>q.Value<string>("id"))),["activeCanonicalRowsUnchanged"]=true,["scratch"]=scratch==null?JValue.CreateNull():new JObject{["file"]=scratch,["sha256"]=FileHash(scratch)},["savedSceneChanged"]=false};
        }
        public static void RunMaintainedHydraulic()
        {
            string output=Environment.GetEnvironmentVariable("ROA_HYDRAULIC_PHYSICAL_OUT");try{ExecuteMaintainedHydraulic(output);EditorApplication.Exit(0);}catch(Exception error){Debug.LogException(error);if(!string.IsNullOrEmpty(output)&&!File.Exists(output))WriteNew(output,new JObject{["schema"]="roa.maintainedHydraulicPhysicalCaptureResult.v1",["status"]="HOLD",["message"]=error.ToString(),["worldAccepted"]=false});EditorApplication.Exit(1);}
        }
        private static void ExecuteMaintainedHydraulic(string output)
        {
            string requestFile=Environment.GetEnvironmentVariable("ROA_HYDRAULIC_PHYSICAL_REQUEST"),preview=Environment.GetEnvironmentVariable("ROA_SURFACE_PREVIEW_INPUT");Require(!string.IsNullOrEmpty(requestFile)&&!string.IsNullOrEmpty(preview)&&!string.IsNullOrEmpty(output),"explicit hydraulic physical request/preview/output required");var request=JObject.Parse(File.ReadAllText(requestFile));Require(request.Value<string>("schema")=="roa.maintainedHydraulicPhysicalCaptureRequest.v1"&&request.Value<string>("mode")=="private-maintained-hydraulic-prototype","unknown maintained capture schema/mode");CheckBindings(request);RequireHydraulicCodeBindings(request);string catalog=Bound(request,request["catalog"] as JObject),fleetFile=Bound(request,request["vehicleCatalog"] as JObject);Require(Path.GetFullPath(preview)==catalog&&Path.GetFullPath(request.Value<string>("projectPath"))==Path.GetFullPath(Path.Combine(Application.dataPath,"..")),"hydraulic physical source/frame mismatch");
            var owners=request["owners"] as JArray;Require(owners?.Count==2&&owners.OfType<JObject>().Select(o=>o.Value<string>("zoneId")).OrderBy(s=>s,StringComparer.Ordinal).SequenceEqual(new[]{"z_10_02","z_10_03"}),"maintained owner union differs");var source=HydraulicSourceIndices(catalog,owners,out var field);var fleet=JObject.Parse(File.ReadAllText(fleetFile));Require(((JArray)fleet["vehicles"]).OfType<JObject>().Select(v=>v.Value<string>("itemId")).OrderBy(s=>s,StringComparer.Ordinal).SequenceEqual(Items),"actual four-family fleet differs");var all=RoaSectorSurface.AllProfiles.ToArray();Require(all.Length==197,"actual full197 context missing");var relief=Resources.Load<RoaGlobalMapRelief>(RoaGlobalMapRelief.ResourceKey);RoaSolvedDryRoadRetainingNativeStage.AssertActualRelief(field,relief);string catalogSHA=FileHash(catalog),requestSHA=FileHash(requestFile);var completed=new JArray();var afterReceipt=JObject.Parse(File.ReadAllText(Bound(request,request["afterNativeCapture"] as JObject)));var groundEpoch=VerifiedHydraulicGroundEpoch.Prove(request,afterReceipt,catalog);var authoredContacts=HydraulicAuthoredRoadContacts.Load(request,catalog);
            foreach(JObject owner in owners)
            {
                string id=owner.Value<string>("zoneId");var p=all.Single(q=>q.zoneId==id);Require(p.hasGroundLattice&&p.groundLattice!=null&&p.locationId==owner.Value<string>("locationId")&&source[id]==owner.Value<int>("foundationIndex"),"hydraulic cached owner/source index mismatch");var f=p.foundations[source[id]];Require(f.id==owner.Value<string>("foundationId")&&f.foreign==owner.Value<bool>("foundationForeign")&&f.afterRoads&&!f.fillWater&&f.points?.Length>=3&&f.levelPoints?.Length>1,"actual maintained floor differs");
                string nativeFile=Bound(request,owner["afterNative"] as JObject);var native=JObject.Parse(File.ReadAllText(nativeFile));var nativeRow=((JArray)afterReceipt["owners"]).OfType<JObject>().Single(o=>o.Value<string>("zoneId")==id);Require(native.Value<string>("schema")=="roa.actualHydraulicRefinedOwnerGround.v1"&&native.Value<bool>("actualNativeMeshGenerated")&&native.Value<string>("zoneId")==id&&native.Value<string>("catalogSHA256")==groundEpoch.NativeCatalogSHA&&native.Value<string>("requestSHA256")==afterReceipt.Value<string>("requestSHA256")&&nativeRow.Value<string>("sha256")==FileHash(nativeFile)&&native["ground"].Value<string>("meshSHA256")==owner.Value<string>("afterMeshSHA256")&&native.Value<string>("sourceGroundHash")==p.groundLattice.geometryHash&&native.Value<string>("sourceProfileHash")==p.groundLattice.profileGeometryHash&&native.Value<string>("sourceCodeHash")==p.groundLattice.codeHash,"actual immutable AFTER native owner binding mismatch");native=null;
                var routes=(owner["sourceRouteIds"] as JArray)?.Values<string>().ToArray();string trafficPolicy=owner.Value<string>("trafficPolicy")??"actual-own-routes";Require(trafficPolicy=="actual-own-routes"||trafficPolicy=="proved-no-affected-source-domain","unknown hydraulic traffic policy");Require(routes!=null&&(trafficPolicy=="actual-own-routes"?routes.Length>0:routes.Length==0),"explicit actual route union or typed genuine absence required");string definitionFile=Bound(request,owner["definition"] as JObject);var definition=JObject.Parse(File.ReadAllText(definitionFile));Require(definition.Value<string>("id")==p.locationId,"hydraulic canonical definition differs");
                EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.ScenePath(p.locationId));var location=Object.FindFirstObjectByType<RoaUnityLocationScene>();Require(location?.GroundRenderer!=null,"hydraulic actual saved source scene absent");RoaSectorSurface.RestoreSource(location.GroundRenderer);RoaCanonicalSourceTransforms.Apply(location,definition);var sourceInventory=RestoreHydraulicSourceInventory(location,p,definition,owner,authoredContacts);Mesh after=null;var previousGround=RoaVehicleView.EditorGroundHeight;
                try
                {
                    after=RoaSolvedDryRoadRetainingNativeStage.BuildActualGround(p,relief);Require(MeshHash(after.vertices,after.triangles)==owner.Value<string>("afterMeshSHA256"),"hydraulic physical input is not exact captured AFTER geometry");Require(RoaSectorSurface.ProjectNativeTerrainAndPropsForCapture(p.locationId,location.GroundRenderer),"hydraulic native source terrain/props projection failed");var component=location.GroundRenderer.GetComponent<RoaSectorSurface>();var flags=BindingFlags.NonPublic|BindingFlags.Instance;var v=(Vector3[])typeof(RoaSectorSurface).GetField("_surfaceVertices",flags).GetValue(component);var ix=(int[])typeof(RoaSectorSurface).GetField("_surfaceIndices",flags).GetValue(component);Require(MeshHash(v,ix)==MeshHash(after.vertices,after.triangles),"hydraulic native projection differs from AFTER");
                    var canonical=((JArray)definition["objects"]).OfType<JObject>().ToDictionary(o=>o.Value<string>("id"),StringComparer.Ordinal);var nativeSourceIdentity=new JArray();foreach(var marker in location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true).Where(m=>m.gameObject.activeInHierarchy&&m.gameObject!=location.GroundRenderer.gameObject&&m.transform.parent?.GetComponentInParent<KromkaPlacedObjectAuthoring>()==null)){Require(canonical.TryGetValue(marker.StableObjectId,out var row),"actual native/source ID absent "+marker.StableObjectId);nativeSourceIdentity.Add(HydraulicSourceIdentity(p,marker,row,request,owner));}
                    RoaNativeBearingSemantics semantics=null;if(owner["bearingSemantics"]!=null)semantics=new RoaNativeBearingSemantics((JObject)owner["bearingSemantics"],b=>Bound(request,b),definitionFile,p.zoneId,p.locationId);var sources=new JArray();
                    float SegmentDistance(Vector3 q,RoaSectorSurface.Point a,RoaSectorSurface.Point b){Vector2 d=new Vector2(b.x-a.x,b.z-a.z),r=new Vector2(q.x-a.x,q.z-a.z);return(r-d*Mathf.Clamp01(Vector2.Dot(r,d)/d.sqrMagnitude)).magnitude;}
                    float core=f.points.Max(q=>Enumerable.Range(1,f.levelPoints.Length-1).Min(i=>SegmentDistance(q.Vector,f.levelPoints[i-1],f.levelPoints[i])));float reach=(core+f.blend)/Mathf.Cos(Mathf.PI/64)+.32f*p.gain/160;
                    var currentActions=groundEpoch.AssertCurrentActions(p,location);var finiteScope=new HydraulicIncidentContactScope(after,f.points.Select(q=>q.Vector).ToArray(),f.blend,f.levelPoints,reach);finiteScope.IncludePavements(p);finiteScope.IncludeAuthoredRoads(p,authoredContacts);var bearings=CaptureBearingsWithSourceScope(p,location,definition,after,sources,semantics,(sourceRow,geometry)=>finiteScope.Requires(geometry,groundEpoch.RequiresPlacementContact(p.zoneId,sourceRow.Value<string>("id"))||(authoredContacts?.Requires(p.zoneId,sourceRow.Value<string>("id"))??false)),owner["nativeContactDiagnosticOutput"]==null?(Action<JObject>)null:diagnostic=>WriteNew(owner.Value<string>("nativeContactDiagnosticOutput"),diagnostic));finiteScope.Attach(bearings);authoredContacts?.AssertContactInventory(p,bearings);if(currentActions!=null)bearings["actualCurrentOptionalActions"]=currentActions;
                    using(var bridges=new HydraulicNativeBridges(p,component,relief))using(var grounds=new NativeGroundSet(p,relief,all,bridges.Height))
                    {
                        RoaVehicleView.EditorGroundHeight=grounds.Height;JObject traffic;if(trafficPolicy=="actual-own-routes")traffic=CaptureTraffic(p,after,fleet,grounds.Height,sources,routes);else{var recipe=owner["liningRecipe"]?.ToObject<RoaMaintainedHydraulicLiningProducer.Recipe>();Require(recipe!=null,"typed no-traffic scope requires the actual finite lining recipe");var absence=VerifiedNoAffectedTraffic.Prove(p,recipe,all,catalog,fleetFile);absence.AssertCurrent(p,recipe);traffic=new JObject{["schema"]="roa.nativeConvexTrafficVolumes.v1",["zoneId"]=p.zoneId,["coordinateFrame"]="owner-native",["actualNativeGeometry"]=true,["captureMode"]="actual-four-factory-complete-source-domain-absence",["afterMeshSHA256"]=MeshHash(after.vertices,after.triangles),["sourceGroundHash"]=p.groundLattice.geometryHash,["sourceProfileHash"]=p.groundLattice.profileGeometryHash,["vehicleFamilyIds"]=JArray.FromObject(Items),["sourceRouteIds"]=new JArray(),["nativeModels"]=absence.Evidence["actualNativeFactories"].DeepClone(),["coverage"]=new JArray(),["volumes"]=new JArray(),["emptyInventoryProved"]=true,["actualCompleteSourceDomainAbsence"]=absence.Evidence,["gameplayTraversalAccepted"]=false,["fullAuthoredLeanEnvelopeAccepted"]=false,["worldAccepted"]=false};}traffic["vehicleCatalogSHA256"]=FileHash(fleetFile);traffic["catalogSHA256"]=catalogSHA;traffic["requestSHA256"]=requestSHA;traffic["actualBridgeLayers"]=bridges.evidence;traffic["adjacentNativeGround"]=grounds.adjacentEvidence;
                        foreach(var volume in bridges.structures)((JArray)bearings["volumes"]).Add(Volume(volume));bearings["emptyInventoryProved"]=((JArray)bearings["volumes"]).Count==0;bearings["dynamicActorGeometryAccepted"]=false;bearings["groundCatalogueEpoch"]=groundEpoch.Evidence.DeepClone();bearings["actualCanonicalSourceRestoration"]=sourceInventory;bearings["actualCanonicalSourceIdentity"]=nativeSourceIdentity;bearings["actualBridgeStructureVolumeCount"]=bridges.structures.Count;bearings["actualBridgeGeometry"]=bridges.evidence.DeepClone();bearings["canonicalDefinitionSHA256"]=FileHash(definitionFile);bearings["catalogSHA256"]=catalogSHA;bearings["requestSHA256"]=requestSHA;bearings["finiteContactScope"]=new JObject{["source"]="actual source polygon+blend; full incident AFTER indexed triangles; complete finite prism-offset bound",["nativeReach"]=reach,["actualAfterMeshSHA256"]=finiteScope.meshHash,["actualSourceInfluencedTriangleCount"]=finiteScope.sourceTriangleCount,["actualPavementCoreAndHaloSources"]=finiteScope.pavementContactSources.DeepClone(),["actualAuthoredRoadCoreAndHaloSources"]=finiteScope.authoredRoadContactSources.DeepClone(),["unknownGeometrySkipped"]=false,["outsideContactStatusIsNotAcceptance"]=true};CheckBindings(request);VerifyDiscovered(traffic);VerifyDiscovered(bearings);Require(FileHash(requestFile)==requestSHA&&FileHash(catalog)==catalogSHA,"hydraulic source changed during capture");WriteNew(owner.Value<string>("trafficOutput"),traffic);WriteNew(owner.Value<string>("bearingsOutput"),bearings);var row=Header(p,after,request,catalogSHA,requestSHA);row["traffic"]=new JObject{["file"]=Path.GetFullPath(owner.Value<string>("trafficOutput")),["sha256"]=FileHash(owner.Value<string>("trafficOutput"))};row["bearings"]=new JObject{["file"]=Path.GetFullPath(owner.Value<string>("bearingsOutput")),["sha256"]=FileHash(owner.Value<string>("bearingsOutput"))};completed.Add(row);
                    }
                }
                finally{RoaVehicleView.EditorGroundHeight=previousGround;if(after!=null)Object.DestroyImmediate(after);}
            }
            CheckBindings(request);WriteNew(output,new JObject{["schema"]="roa.maintainedHydraulicPhysicalCaptureResult.v1",["status"]="CAPTURED",["requestSHA256"]=requestSHA,["catalogSHA256"]=catalogSHA,["actualNativeGeometry"]=true,["owners"]=completed,["gameplayTraversalAccepted"]=false,["fullAuthoredLeanEnvelopeAccepted"]=false,["worldAccepted"]=false});
        }
    }
}
#endif
