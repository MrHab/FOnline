#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using UnityEngine;
using UnityEditor;
using static RealmOfAshes.World.RoaSolvedDryRoadRetaining;
using Object=UnityEngine.Object;
namespace RealmOfAshes.EditorTools
{
    public static partial class RoaDryRoadNativePhysicalCapture
    {
        private sealed class NativeRoadDomain
        { public float radius;public JArray models; }
        private static NativeRoadDomain ActualNativeRoadDomain(string fleetFile)
        {
            var fleet=JObject.Parse(File.ReadAllText(fleetFile));Require(((JArray)fleet["vehicles"]).OfType<JObject>().Select(v=>v.Value<string>("itemId")).OrderBy(s=>s,StringComparer.Ordinal).SequenceEqual(Items),"no-traffic proof requires the actual four-family fleet");var models=new JArray();float radius=0;
            foreach(string item in Items)
            {
                var rig=CreateRig(item,((JArray)fleet["vehicles"]).OfType<JObject>().Single(v=>v.Value<string>("itemId")==item));
                try{float hull=Corners(new Bounds(rig.hull.LocalCenter,rig.hull.Size)).Max(v=>new Vector2(v.x,v.z).magnitude),pivot=new Vector2(rig.hull.LocalPivot.x,rig.hull.LocalPivot.z).magnitude;float reach=Mathf.Max(rig.radius,hull)+pivot+.041f;Require(Finite(reach)&&reach>0,"nonfinite native road domain");var proof=(JObject)rig.proof.DeepClone();proof["actualHullYawRadiusNative"]=hull;proof["actualPivotXZRadiusNative"]=pivot;proof["completeNativeRoadCenterReach"]=reach;models.Add(proof);radius=Mathf.Max(radius,reach);}
                finally{Object.DestroyImmediate(rig.root);}
            }
            VerifyDiscovered(new JObject{["models"]=models});return new NativeRoadDomain{radius=radius,models=models};
        }
        private struct XY
        {
            public double x,z;public XY(double xx,double zz){x=xx;z=zz;}
        }
        private static double ScopeCross(XY a,XY b,XY c)=>(b.x-a.x)*(c.z-a.z)-(b.z-a.z)*(c.x-a.x);
        private static double ScopeDistance(XY p,XY a,XY b)
        {double x=b.x-a.x,z=b.z-a.z,d=x*x+z*z,t=d>0?Math.Max(0,Math.Min(1,((p.x-a.x)*x+(p.z-a.z)*z)/d)):0;return Math.Sqrt(Math.Pow(p.x-a.x-t*x,2)+Math.Pow(p.z-a.z-t*z,2));}
        private static double ScopeDistance(XY a,XY b,XY c,XY d)
        {
            if(ScopeCross(a,b,c)*ScopeCross(a,b,d)<=0&&ScopeCross(c,d,a)*ScopeCross(c,d,b)<=0&&Math.Max(Math.Min(a.x,b.x),Math.Min(c.x,d.x))<=Math.Min(Math.Max(a.x,b.x),Math.Max(c.x,d.x))&&Math.Max(Math.Min(a.z,b.z),Math.Min(c.z,d.z))<=Math.Min(Math.Max(a.z,b.z),Math.Max(c.z,d.z)))return 0;
            return Math.Min(Math.Min(ScopeDistance(a,c,d),ScopeDistance(b,c,d)),Math.Min(ScopeDistance(c,a,b),ScopeDistance(d,a,b)));
        }
        private static XY[] ClipScopeAxis(XY a,XY b,double halfX,double halfZ,double expansion)
        {
            double lo=0,hi=1;for(int k=0;k<2;k++){double av=k==0?a.x:a.z,dv=k==0?b.x-a.x:b.z-a.z,limit=(k==0?halfX:halfZ)+expansion;if(Math.Abs(dv)<1e-12){if(Math.Abs(av)>limit)return null;continue;}double t0=(-limit-av)/dv,t1=(limit-av)/dv;if(t0>t1){double save=t0;t0=t1;t1=save;}lo=Math.Max(lo,t0);hi=Math.Min(hi,t1);if(lo>hi)return null;}return new[]{new XY(a.x+(b.x-a.x)*lo,a.z+(b.z-a.z)*lo),new XY(a.x+(b.x-a.x)*hi,a.z+(b.z-a.z)*hi)};
        }
        private static string ScopeSourceHash(IEnumerable<RoaSectorSurface.Profile> profiles)
        {
            return Hash(w=>{foreach(var p in profiles.OrderBy(p=>p.zoneId,StringComparer.Ordinal)){Text(w,p.zoneId);Text(w,p.locationId);foreach(float value in new[]{p.width,p.depth,p.mapSpan,p.mapMinX,p.mapMinY,p.gain,p.datum})w.Write(value);foreach(var routes in new[]{p.roads,p.bridges}){w.Write(routes?.Length??0);foreach(var r in routes??Array.Empty<RoaSectorSurface.Route>()){Require(r!=null,"unknown null source route");Text(w,r.id);Text(w,r.type);w.Write(r.halfWidth);Vectors(w,(r.points?.Length>1?r.points:new[]{r.a,r.b}).Select(q=>{Require(q!=null&&Finite(q.x)&&Finite(q.z),"unknown source route geometry");return q.Vector;}));}}}});
        }
        private static string RawScopeSourceHash(string file)
        {
            var rows=new List<RoaSectorSurface.Profile>();using(var stream=File.OpenText(file))using(var reader=new JsonTextReader(stream)){Require(reader.Read()&&reader.TokenType==JsonToken.StartObject,"invalid no-traffic source catalog");while(reader.Read()&&reader.TokenType!=JsonToken.EndObject){Require(reader.TokenType==JsonToken.PropertyName,"invalid no-traffic source member");string key=(string)reader.Value;Require(reader.Read(),"truncated source catalog");if(key!="profiles"){reader.Skip();continue;}while(reader.Read()&&reader.TokenType!=JsonToken.EndArray){var p=JObject.Load(reader);rows.Add(new RoaSectorSurface.Profile{zoneId=p.Value<string>("zoneId"),locationId=p.Value<string>("locationId"),width=p.Value<float>("width"),depth=p.Value<float>("depth"),mapSpan=p.Value<float>("mapSpan"),mapMinX=p.Value<float>("mapMinX"),mapMinY=p.Value<float>("mapMinY"),gain=p.Value<float>("gain"),datum=p.Value<float>("datum"),roads=p["roads"]?.ToObject<RoaSectorSurface.Route[]>(),bridges=p["bridges"]?.ToObject<RoaSectorSurface.Route[]>()});}}}Require(rows.Count==197&&rows.Select(p=>p.zoneId).Distinct().Count()==197,"complete real source route inventory missing");return ScopeSourceHash(rows);
        }
        private static string ScopeRecipeHash(RoaSectorSurface.Profile p,RoaMaintainedHydraulicLiningProducer.Recipe r)
        {return Hash(w=>{Text(w,p.zoneId);Text(w,p.locationId);Text(w,p.groundLattice.geometryHash);Text(w,p.groundLattice.profileGeometryHash);foreach(float value in new[]{p.width,p.depth,p.mapSpan,p.mapMinX,p.mapMinY,p.gain,p.datum})w.Write(value);Vectors(w,r.axis.Select(q=>q.Vector));w.Write(r.halfReachNative);w.Write(r.frontCoverFullMetres);w.Write(r.backEmbedFullMetres);});}
        private static JObject NoTrafficInventory(RoaSectorSurface.Profile owner,RoaMaintainedHydraulicLiningProducer.Recipe recipe,RoaSectorSurface.Profile[] all,float nativeReach)
        {
            Require(all?.Length==197&&all.Select(p=>p.zoneId).Distinct().Count()==197&&all.Any(p=>ReferenceEquals(p,owner)),"no-traffic proof requires the complete actual197 owner context");Require(Finite(nativeReach)&&nativeReach>0,"actual native factory domain absent");double reach=recipe.halfReachNative/Math.Cos(Math.PI/64)+Math.Max(recipe.frontCoverFullMetres,recipe.backEmbedFullMetres)*owner.gain/160+.0001;var segments=new List<XY[]>();for(int i=1;i<recipe.axis.Length;i++){var a=recipe.axis[i-1];var b=recipe.axis[i];var clipped=ClipScopeAxis(new XY(a.x,a.z),new XY(b.x,b.z),owner.width/2,owner.depth/2,reach);if(clipped!=null)segments.Add(clipped);}Require(segments.Count>0,"no actual maintained construction domain in owner tile");
            var rows=new JArray();var ignored=new JArray();double min=double.PositiveInfinity;
            foreach(var p in all.OrderBy(p=>p.zoneId,StringComparer.Ordinal))
            {
                Require(p!=null&&!string.IsNullOrEmpty(p.zoneId)&&!string.IsNullOrEmpty(p.locationId)&&p.mapSpan==20&&p.width>0&&p.depth>0&&p.gain>0&&new[]{p.width,p.depth,p.mapMinX,p.mapMinY,p.gain,p.datum}.All(Finite),"unknown actual source frame");
                for(int family=0;family<2;family++)foreach(var r in (family==0?p.roads:p.bridges)??Array.Empty<RoaSectorSurface.Route>())
                {
                    Require(r!=null&&!string.IsNullOrEmpty(r.id),"unknown source route identity");if(family==0&&r.type!="road"&&r.type!="track"){Require(r.type=="railway"||r.type=="pipeline","unknown source traffic function "+p.zoneId+"/"+r.id);ignored.Add(new JObject{["sourceZoneId"]=p.zoneId,["id"]=r.id,["type"]=r.type,["function"]="separate freight-rail or buried utility; automotive absence does not accept its native support"});continue;}
                    var source=r.points?.Length>1?r.points:new[]{r.a,r.b};Require(source.Length>1&&source.All(q=>q!=null&&Finite(q.x)&&Finite(q.z))&&Finite(r.halfWidth)&&r.halfWidth>0,"unknown complete source road geometry");double sx=(double)owner.width/p.width,sz=(double)owner.depth/p.depth,scale=Math.Max(sx,sz);var points=source.Select(q=>new XY(((double)p.mapMinX-owner.mapMinX+(double)q.x/p.width*20)*owner.width/20,((double)owner.mapMinY-p.mapMinY+(double)q.z/p.depth*20)*owner.depth/20)).ToArray();double nearest=double.PositiveInfinity;for(int i=1;i<points.Length;i++)foreach(var s in segments)nearest=Math.Min(nearest,ScopeDistance(points[i-1],points[i],s[0],s[1]));double maxLocal=source.Max(q=>Math.Max(Math.Abs((double)q.x),Math.Abs((double)q.z))),mapMagnitude=Math.Abs((double)p.mapMinX)+Math.Abs((double)p.mapMinY)+Math.Abs((double)owner.mapMinX)+Math.Abs((double)owner.mapMinY)+20+maxLocal/Math.Min(p.width,p.depth)*20;double arithmeticGuard=64*Math.Pow(2,-24)*mapMagnitude*Math.Max(owner.width,owner.depth)/20+32*Math.Pow(2,-24)*maxLocal*scale+.002;Require(points.All(q=>!double.IsNaN(q.x)&&!double.IsNaN(q.z)&&Math.Abs(q.x)<float.MaxValue&&Math.Abs(q.z)<float.MaxValue)&&!double.IsInfinity(arithmeticGuard),"nonfinite common-world native traffic frame");double laneHalfWidth=Math.Max(.5,r.halfWidth),required=reach+(nativeReach+laneHalfWidth)*scale+arithmeticGuard,separation=nearest-required;Require(separation>0,"actual source traffic domain intersects maintained construction "+p.zoneId+"/"+r.id);min=Math.Min(min,separation);rows.Add(new JObject{["sourceZoneId"]=p.zoneId,["id"]=r.id,["family"]=family==0?"road-or-track":"bridge",["sourcePoints"]=source.Length,["sourceFrameScaleX"]=sx,["sourceFrameScaleZ"]=sz,["sourceHalfWidth"]=r.halfWidth,["actualNativeRibbonHalfWidth"]=laneHalfWidth,["conservativeFloat32FrameGuardNative"]=arithmeticGuard,["distanceTargetNative"]=nearest,["fullNativeDomainAndFiniteConcreteReach"]=required,["strictSeparationTargetNative"]=separation});
                }
            }
            Require(rows.Count>0&&!double.IsInfinity(min)&&!double.IsNaN(min),"empty unknown traffic inventory");return new JObject{["schema"]="roa.actualNoAffectedHydraulicSourceTraffic.v1",["targetZoneId"]=owner.zoneId,["completeSourceOwners"]=all.Length,["actualRoadTrackBridgeInventory"]=rows,["otherExplicitFunctions"]=ignored,["sourceGeometrySHA256"]=ScopeSourceHash(all),["constructionFootprintSHA256"]=ScopeRecipeHash(owner,recipe),["minimumSeparationTargetNative"]=min,["nativeRoadCenterReach"]=nativeReach,["concreteReachTargetNative"]=reach,["gameplayOffroadAccepted"]=false,["fullAuthoredLeanGameplayAccepted"]=false,["worldAccepted"]=false};
        }
        private static void RequireScopeHold(Action test,string name,string contains=null)
        {bool held=false;try{test();}catch(InvalidOperationException error){held=contains==null||error.Message.Contains(contains);}Require(held,"actual no-traffic fixture accepted "+name);}
        public static void RunHydraulicTrafficAbsenceFixture()
        {
            string output=Environment.GetEnvironmentVariable("ROA_HYDRAULIC_ABSENCE_FIXTURE_OUT");Mesh before=null,after=null,water=null,closed=null;GameObject concrete=null;
            try
            {
                string input=Environment.GetEnvironmentVariable("ROA_HYDRAULIC_ABSENCE_FIXTURE_REQUEST");Require(!string.IsNullOrEmpty(input)&&!string.IsNullOrEmpty(output),"explicit absence fixture request/output required");var request=JObject.Parse(File.ReadAllText(input));Require(request.Value<string>("schema")=="roa.hydraulicTrafficAbsenceFixtureRequest.v1","unknown absence fixture schema");CheckBindings(request);RequireHydraulicCodeBindings(request);string catalog=Bound(request,request["catalog"] as JObject),fleet=Bound(request,request["vehicleCatalog"] as JObject);Require(Path.GetFullPath(catalog)==Path.GetFullPath(Environment.GetEnvironmentVariable("ROA_SURFACE_PREVIEW_INPUT")??""),"absence fixture requires actual full197 current preview");var all=RoaSectorSurface.AllProfiles.ToArray();var owner=all.Single(p=>p.zoneId=="z_10_03");var recipe=request["liningRecipe"].ToObject<RoaMaintainedHydraulicLiningProducer.Recipe>();var real=VerifiedNoAffectedTraffic.Prove(owner,recipe,all,catalog,fleet);real.AssertCurrent(owner,recipe);var evidence=real.Evidence;Require(((JArray)evidence["actualRoadTrackBridgeInventory"]).Count==898&&((JArray)evidence["otherExplicitFunctions"]).Count==45,"actual943 source inventory changed; new review required");
                var native=ActualNativeRoadDomain(fleet);var road=owner.roads.First(r=>r.type=="track");var oldPoints=road.points;try{var point=recipe.axis.First(q=>Math.Abs(q.x)<=owner.width/2&&Math.Abs(q.z)<=owner.depth/2);road.points=new[]{new RoaSectorSurface.Point{x=point.x,z=point.z},new RoaSectorSurface.Point{x=point.x+.1f,z=point.z+.1f}};RequireScopeHold(()=>NoTrafficInventory(owner,recipe,all,native.radius),"actual source route moved inside finite construction","intersects");}finally{road.points=oldPoints;}
                float oldMin=owner.mapMinX;try{owner.mapMinX+=20;RequireScopeHold(()=>real.AssertCurrent(owner,recipe),"changed actual source frame","changed");}finally{owner.mapMinX=oldMin;}
                RequireScopeHold(()=>VerifiedNoAffectedTraffic.Prove(owner,recipe,Array.Empty<RoaSectorSurface.Profile>(),catalog,fleet),"missing full source inventory","197");
                string changedSource=output+".changed-source.json";Require(!File.Exists(changedSource),"preserve absence negative source");using(var stream=new FileStream(changedSource,FileMode.CreateNew,FileAccess.Write)){var bytes=File.ReadAllBytes(catalog);stream.Write(bytes,0,bytes.Length);stream.WriteByte(10);}RequireScopeHold(()=>VerifiedNoAffectedTraffic.Prove(owner,recipe,all,changedSource,fleet),"actual source bytes changed with same parsed geometry","source bytes");
                var enlarged=JObject.Parse(File.ReadAllText(fleet));foreach(JObject row in (JArray)enlarged["vehicles"]){row["hull"]["width"]=4;row["hull"]["length"]=12;row["hull"]["offsetX"]=6;row["hull"]["offsetZ"]=6;row["hull"]["pivotX"]=6;row["hull"]["pivotZ"]=6;}string enlargedFile=output+".oversized-authoritative-hull-fleet.json";WriteNew(enlargedFile,enlarged);
                // A separate explicitly synthetic197 map exercises the actual
                // producer/replay empty path without inventing world bearings.
                var synthetic=Enumerable.Range(0,197).Select(i=>new RoaSectorSurface.Profile{zoneId="explicit_absence_"+i,locationId="explicit_absence_"+i,width=i==0?20:320,depth=i==0?20:320,gain=160,mapSpan=20,mapMinX=i==0?0:10000+i*20,mapMinY=i==0?0:10000}).ToArray();var p=synthetic[0];p.hasGroundLattice=true;p.groundLattice=new RoaSectorSurface.GroundLattice{geometryHash=new string('a',64),profileGeometryHash=new string('b',64)};p.foundations=new[]{new RoaSectorSurface.Foundation{id="explicit_absence_source",afterRoads=true,blend=.5f,points=new[]{new RoaSectorSurface.Point{x=-5,z=-.5f},new RoaSectorSurface.Point{x=5,z=-.5f},new RoaSectorSurface.Point{x=5,z=.5f},new RoaSectorSurface.Point{x=-5,z=.5f}},levelPoints=new[]{new RoaSectorSurface.Point{x=-5},new RoaSectorSurface.Point{x=5}}}};synthetic[1].width=20;synthetic[1].depth=20;synthetic[1].mapMinX=0;synthetic[1].mapMinY=-20;synthetic[1].roads=new[]{new RoaSectorSurface.Route{id="explicit_remote_automotive",type="road",halfWidth=2.5f,points=new[]{new RoaSectorSurface.Point{x=-1,z=-5},new RoaSectorSurface.Point{x=1,z=-5}}}};
                string syntheticFile=output+".synthetic-source197.json";WriteNew(syntheticFile,new JObject{["schema"]="explicitSyntheticHydraulicAbsenceFixture",["profiles"]=new JArray(synthetic.Select(q=>JObject.Parse(JsonUtility.ToJson(q))))});var r=new RoaMaintainedHydraulicLiningProducer.Recipe{schema=RoaMaintainedHydraulicLiningProducer.RecipeSchema,id="explicit_empty_traffic_fixture",hydraulicOwnerId="zero_controlled_collector",foundationId="explicit_absence_source",sourceFoundationIndex=0,beforeCatalogSHA256=new string('1',64),afterCatalogSHA256=FileHash(syntheticFile),axis=new[]{new RoaSectorSurface.Point{x=-5},new RoaSectorSurface.Point{x=5}},halfReachNative=1,frontCoverFullMetres=.01f,backEmbedFullMetres=.2f};
                Mesh Flat(float y)=>new Mesh{vertices=new[]{new Vector3(-10,y,-10),new Vector3(10,y,-10),new Vector3(-10,y,10),new Vector3(10,y,10)},triangles=new[]{0,2,1,1,2,3}};before=Flat(1);after=Flat(0);water=new Mesh();var binding=new NativeBinding{ownerZoneId=p.zoneId,sourceGroundHash=p.groundLattice.geometryHash,sourceProfileHash=p.groundLattice.profileGeometryHash,beforeMeshHash=MeshHash(before.vertices,before.triangles),afterMeshHash=MeshHash(after.vertices,after.triangles),actualWaterMeshHash=MeshHash(water.vertices,water.triangles),beforeCaptureSHA256=new string('3',64),afterCaptureSHA256=new string('4',64),trafficCaptureSHA256=new string('5',64),bearingsCaptureSHA256=new string('6',64)};var empty=Array.Empty<ConvexVolume>();RequireScopeHold(()=>RoaMaintainedHydraulicLiningProducer.BuildData(p,r,before,after,water,empty,empty,binding),"default empty actual traffic without verified context","traffic capture missing");var proven=VerifiedNoAffectedTraffic.Prove(p,r,synthetic,syntheticFile,fleet);RequireScopeHold(()=>VerifiedNoAffectedTraffic.Prove(p,r,synthetic,syntheticFile,enlargedFile),"actual factories with maximum allowed authoritative source hull","intersects");var data=RoaMaintainedHydraulicLiningProducer.BuildData(p,r,before,after,water,empty,empty,binding,proven);var replay=RoaMaintainedHydraulicLiningProducer.Verify(p,r,data,before,after,water,empty,empty,binding,proven);closed=RoaMaintainedHydraulicLiningProducer.BuildClosedMesh(replay);concrete=new GameObject("ExplicitNoTrafficConcrete");var collider=concrete.AddComponent<MeshCollider>();collider.sharedMesh=closed;Physics.SyncTransforms();Require(collider.Raycast(new Ray(new Vector3(0,4,0),Vector3.down),out var hit,10)&&Math.Abs(hit.point.y-.01f)<1e-5,"verified empty traffic actual concrete collider missing");
                CheckBindings(request);WriteNew(output,new JObject{["schema"]="roa.actualHydraulicTrafficAbsenceFixture.v433",["status"]="PASS",["requestSHA256"]=FileHash(input),["actualFullSourceDomainEvidence"]=evidence,["actualFactoryModels"]=native.models,["nativeModelsResized"]=false,["negativeCases"]=new JArray("route-moved-inside","changed-frame","missing197inventory","actual-source-byte-change","actual-authoritative-hull-enlarged","default-empty-unverified"),["actualSyntheticEmptyProducerReplay"]=new JObject{["panels"]=data.panels.Length,["coveredArea"]=data.coveredFaceArea,["requiredArea"]=data.requiredFaceArea,["meshVertices"]=closed.vertexCount,["meshTriangles"]=closed.triangles.Length/3,["actualColliderHitY"]=hit.point.y,["allBearingsExplicitSyntheticNone"]=true},["syntheticSource"]=new JObject{["file"]=syntheticFile,["sha256"]=FileHash(syntheticFile)},["changedSourceNegative"]=new JObject{["file"]=changedSource,["sha256"]=FileHash(changedSource)},["oversizedSourceHullNegative"]=new JObject{["file"]=enlargedFile,["sha256"]=FileHash(enlargedFile)},["worldAccepted"]=false,["nativeContactAccepted"]=false,["sourceAccepted"]=false});EditorApplication.Exit(0);
            }
            catch(Exception error){Debug.LogException(error);EditorApplication.Exit(1);}
            finally{if(concrete!=null)Object.DestroyImmediate(concrete);foreach(var mesh in new[]{before,after,water,closed})if(mesh!=null)Object.DestroyImmediate(mesh);}
        }

        // No public constructor or caller-supplied radii. This capability always
        // instantiates the real four factories and replays the whole source map.
        public sealed class VerifiedNoAffectedTraffic
        {
            private readonly RoaSectorSurface.Profile owner;private readonly RoaSectorSurface.Profile[] all;private readonly string catalog,fleet,catalogSHA,fleetSHA,sourceHash,footprintHash;
            private readonly JObject evidence;public JObject Evidence=>(JObject)evidence.DeepClone();
            private VerifiedNoAffectedTraffic(RoaSectorSurface.Profile p,RoaMaintainedHydraulicLiningProducer.Recipe r,RoaSectorSurface.Profile[] profiles,string source,string vehicles,JObject report)
            {owner=p;all=profiles;catalog=source;fleet=vehicles;catalogSHA=FileHash(source);fleetSHA=FileHash(vehicles);sourceHash=ScopeSourceHash(profiles);footprintHash=ScopeRecipeHash(p,r);evidence=report;}
            public static VerifiedNoAffectedTraffic Prove(RoaSectorSurface.Profile p,RoaMaintainedHydraulicLiningProducer.Recipe recipe,RoaSectorSurface.Profile[] all,string catalogFile,string fleetFile)
            {
                Require(all?.Length==197&&all.All(v=>v!=null)&&all.Select(v=>v.zoneId).Distinct().Count()==197,"complete current197 source inventory required");RoaMaintainedHydraulicLiningProducer.ValidateTrafficScopeRecipe(p,recipe);Require(recipe.afterCatalogSHA256==FileHash(catalogFile),"actual no-traffic source bytes differ from the declared finite recipe");Require(RawScopeSourceHash(catalogFile)==ScopeSourceHash(all),"actual source bytes differ from runtime197 route geometry/frame");var native=ActualNativeRoadDomain(fleetFile);var result=NoTrafficInventory(p,recipe,all,native.radius);result["catalogSHA256"]=FileHash(catalogFile);result["vehicleCatalogSHA256"]=FileHash(fleetFile);result["actualNativeFactories"]=native.models;result["physicalMeaning"]="No authored automotive/track/bridge domain can intersect this finite construction; all4 real factory geometry, actual hull/pivot, full road width, native frame and numerical guards considered. No offroad/controller/world acceptance.";return new VerifiedNoAffectedTraffic(p,recipe,all,catalogFile,fleetFile,result);
            }
            public void AssertCurrent(RoaSectorSurface.Profile p,RoaMaintainedHydraulicLiningProducer.Recipe recipe)
            {
                Require(ReferenceEquals(p,owner)&&FileHash(catalog)==catalogSHA&&recipe.afterCatalogSHA256==catalogSHA&&FileHash(fleet)==fleetSHA&&ScopeSourceHash(all)==sourceHash&&RawScopeSourceHash(catalog)==sourceHash&&ScopeRecipeHash(p,recipe)==footprintHash,"no-traffic source bytes/frame/footprint changed");var native=ActualNativeRoadDomain(fleet);var replay=NoTrafficInventory(p,recipe,all,native.radius);Require(replay.Value<string>("sourceGeometrySHA256")==sourceHash&&JToken.DeepEquals(replay["actualRoadTrackBridgeInventory"],evidence["actualRoadTrackBridgeInventory"])&&JToken.DeepEquals(native.models,evidence["actualNativeFactories"]),"independent actual no-traffic inventory/factory replay changed");
            }
        }
    }
}
#endif
