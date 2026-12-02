#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Kromka;
using Kromka.EditorTools;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object=UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Actual saved physics eligibility and real player-capsule road walks.</summary>
    public static class RoaRoadCleanupMovementProbe
    {
        static bool _combinedAudit;
        const string Work="D:/FOnline-work-runtime/world-road-cleanup";
        const float SampleStep=.75f,LongGradeLimit=.25f,CrossfallLimit=.18f;
        static string Repository=>Path.GetFullPath(Path.Combine(Application.dataPath,"../.."));
        static JArray V(Vector3 v)=>new JArray(v.x,v.y,v.z);
        static string Hierarchy(Transform t)=>t.parent==null?t.name:Hierarchy(t.parent)+"/"+t.name;
        static void Need(bool ok,string why){if(!ok)throw new InvalidOperationException("Road movement: "+why);}
        static string SHA(string file){using(var stream=File.OpenRead(file))using(var sha=SHA256.Create())return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-","").ToLowerInvariant();}
        static JObject Layout()
        {
            string file=Environment.GetEnvironmentVariable("ROA_ROAD_PRESENTATION_DRAFT");
            if(!string.IsNullOrEmpty(file))return JObject.Parse(File.ReadAllText(file));
            var asset=Resources.Load<TextAsset>("RealmOfAshes/RoadPresentationLayouts");
            Need(asset!=null,"road presentation layout absent");
            try{return JObject.Parse(asset.text);}finally{Resources.UnloadAsset(asset);}
        }
        static string NavigationDraft()
        {
            string file=Environment.GetEnvironmentVariable("ROA_ROAD_NAVIGATION_DRAFT");
            if(string.IsNullOrEmpty(file)&&Application.isBatchMode&&Environment.GetEnvironmentVariable("ROA_ROAD_CLEANUP_CANDIDATE")=="1")file=Work+"/road-presentation-navigation.draft.json";
            return file;
        }
        static JObject Navigation(JObject layout)
        {
            string file=NavigationDraft();JObject navigation=null;
            if(!string.IsNullOrEmpty(file))navigation=JObject.Parse(File.ReadAllText(file));
            else
            {
                var asset=Resources.Load<TextAsset>("RealmOfAshes/RoadPresentationNavigation");
                if(asset!=null)try{navigation=JObject.Parse(asset.text);}finally{Resources.UnloadAsset(asset);}
            }
            Need(navigation!=null,"native anchor connector navigation absent");
            Need(navigation.Value<string>("schema")=="roa.roadPresentationNavigation.v1"&&navigation.Value<string>("roadPresentationSHA")==layout.Value<string>("roadPresentationSHA"),"navigation/layout revision mismatch");
            return navigation;
        }
        static JObject Dependencies()
        {
            var result=new JObject();
            foreach(string relative in new[]{"data/kromka/sector-surfaces.json","src/server/sector-surface.js","src/server/sector-ground-lattice.js",
                "unity-client/Assets/Scripts/World/RoaRoadPresentation.cs","unity-client/Assets/Scripts/Game/RoaPlayerController.cs",
                "unity-client/Assets/Editor/RoaRoadCleanupMovementProbe.cs"})
            {string path=Path.Combine(Repository,relative);if(File.Exists(path))result[relative]=SHA(path);}
            string draft=Environment.GetEnvironmentVariable("ROA_ROAD_PRESENTATION_DRAFT");
            if(!string.IsNullOrEmpty(draft))result["actualLayoutSHA256"]=SHA(draft);
            string navigation=NavigationDraft();if(!string.IsNullOrEmpty(navigation))result["actualNavigationSHA256"]=SHA(navigation);
            return result;
        }
        sealed class Station {public Vector2 at,normal;public float distance;}
        static string BaselineCoverage(RoaSectorSurface.Profile profile,Vector2 a,Vector2 b)
        {
            var spans=new List<(double lo,double hi,string owner)>();double dx=b.x-a.x,dz=b.y-a.y;
            void Disc(Vector2 center,double radius,string owner)
            {
                double x=a.x-center.x,z=a.y-center.y,A=dx*dx+dz*dz,B=2*(x*dx+z*dz),C=x*x+z*z-radius*radius;
                if(A<1e-20){if(C<=1e-10)spans.Add((0,1,owner));return;}
                double discriminant=B*B-4*A*C;if(discriminant<0)return;double root=Math.Sqrt(Math.Max(0,discriminant));
                double lo=Math.Max(0,(-B-root)/(2*A)),hi=Math.Min(1,(-B+root)/(2*A));if(hi>=lo)spans.Add((lo,hi,owner));
            }
            foreach(var road in profile.roads.Where(r=>!r.blocked&&(r.type=="road"||r.type=="track")))
            {
                var points=Points(road);
                for(int i=1;i<points.Length;i++)
                {
                    var u=new Vector2(points[i-1].x,points[i-1].z);var v=new Vector2(points[i].x,points[i].z);double ex=v.x-u.x,ez=v.y-u.y,length=Math.Sqrt(ex*ex+ez*ez),radius=road.halfWidth;
                    if(length<1e-10)continue;ex/=length;ez/=length;
                    double along=(a.x-u.x)*ex+(a.y-u.y)*ez,alongD=dx*ex+dz*ez,across=-(a.x-u.x)*ez+(a.y-u.y)*ex,acrossD=-dx*ez+dz*ex,lo=0,hi=1;
                    bool Limit(double value,double velocity,double min,double max)
                    {if(Math.Abs(velocity)<1e-14)return value>=min-1e-10&&value<=max+1e-10;double s=(min-value)/velocity,t=(max-value)/velocity;lo=Math.Max(lo,Math.Min(s,t));hi=Math.Min(hi,Math.Max(s,t));return hi>=lo;}
                    if(Limit(along,alongD,0,length)&&Limit(across,acrossD,-radius,radius))spans.Add((lo,hi,road.id));
                    Disc(u,radius,road.id);Disc(v,radius,road.id);
                }
            }
            double end=0;var owners=new HashSet<string>();
            foreach(var span in spans.OrderBy(s=>s.lo))
            {if(span.lo>end+1e-7)break;if(span.hi<end)continue;owners.Add(span.owner);end=Math.Max(end,span.hi);if(end>=1-1e-7)return string.Join("|",owners.OrderBy(s=>s,StringComparer.Ordinal));}
            return null;
        }
        static RoaSectorSurface.Point[] Points(RoaSectorSurface.Route road)=>road.points?.Length>1?road.points:new[]{road.a,road.b};
        static List<Station> Stations(RoaSectorSurface.Route road)
        {
            var points=Points(road);var lengths=new float[points.Length];
            for(int i=1;i<points.Length;i++)lengths[i]=lengths[i-1]+Vector2.Distance(new Vector2(points[i-1].x,points[i-1].z),new Vector2(points[i].x,points[i].z));
            Need(lengths.Length>=2&&lengths[lengths.Length-1]>.001f,"empty route "+road.id);
            var distances=new SortedSet<float>(lengths);float total=lengths[lengths.Length-1];
            for(float at=SampleStep;at<total;at+=SampleStep)distances.Add(at);
            var output=new List<Station>();int segment=1;
            foreach(float distance in distances)
            {
                while(segment+1<points.Length&&lengths[segment]<distance)segment++;
                var a=new Vector2(points[segment-1].x,points[segment-1].z);var b=new Vector2(points[segment].x,points[segment].z);
                var direction=(b-a).normalized;float span=lengths[segment]-lengths[segment-1];if(span<=.000001f)continue;
                if(Mathf.Abs(distance-lengths[segment])<.00001f&&segment+1<points.Length)
                {
                    var next=new Vector2(points[segment+1].x,points[segment+1].z)-b;
                    var averaged=direction+next.normalized;if(averaged.sqrMagnitude>.000001f)direction=averaged.normalized;
                }
                output.Add(new Station{at=Vector2.Lerp(a,b,(distance-lengths[segment-1])/span),normal=new Vector2(-direction.y,direction.x),distance=distance});
            }
            return output;
        }
        sealed class ActualSurfaces
        {
            public readonly Transform frame;
            public readonly Scene scene;
            public readonly HashSet<Collider> floors=new HashSet<Collider>();
            public readonly List<RoaMeshSurfaceHeight> water=new List<RoaMeshSurfaceHeight>();
            public readonly JArray bindings=new JArray();
            readonly Dictionary<Collider,HashSet<int>> retainedGroundTriangles=new Dictionary<Collider,HashSet<int>>();
            int retainedGroundRayHits,rejectedRemovedGroundRayHits;
            public bool HasVisualGroundCut=>retainedGroundTriangles.Count>0;
            public JObject GroundCutFootprintValidation()=>new JObject{["acceptedGroundCutOwners"]=retainedGroundTriangles.Count,["retainedGroundRayHits"]=retainedGroundRayHits,
                ["rejectedRemovedGroundRayHits"]=rejectedRemovedGroundRayHits,["removedVisualFacesNeverAcceptedAsSupport"]=true,["scope"]="Native support rays, including every real capsule move when a producer-bound visual ground cut is present."};
            readonly float rayTop,rayLength;
            static bool ExactGeometry(Mesh visual,Mesh collision)
            {
                if(visual==null||collision==null||!visual.isReadable||!collision.isReadable||visual.vertexCount!=collision.vertexCount||visual.subMeshCount!=collision.subMeshCount)return false;
                // Runtime terrain binding may copy normals for lighting. Never
                // approximate positions, indices or topology for physics proof.
                var a=visual.vertices;var b=collision.vertices;
                for(int i=0;i<a.Length;i++)if(!a[i].Equals(b[i]))return false;
                for(int i=0;i<visual.subMeshCount;i++)if(visual.GetTopology(i)!=collision.GetTopology(i)||!visual.GetIndices(i).SequenceEqual(collision.GetIndices(i)))return false;
                return true;
            }
            static bool ProducerGroundCut(MeshFilter filter,MeshCollider collider,out HashSet<int> retained,out JObject proof)
            {
                retained=null;proof=null;var cut=filter.GetComponent<RoaLairGroundCut>();if(cut==null||cut.RemovedTriangles<=0)return false;
                var flags=System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic;var type=typeof(RoaLairGroundCut);
                var original=type.GetField("_original",flags)?.GetValue(cut) as Mesh;var owned=type.GetField("_owned",flags)?.GetValue(cut) as Mesh;
                var boundFilter=type.GetField("_filter",flags)?.GetValue(cut) as MeshFilter;
                var holes=type.GetField("_holes",flags)?.GetValue(cut) as System.Collections.IDictionary;
                var visual=filter.sharedMesh;
                if(boundFilter!=filter||owned!=visual||holes==null||holes.Count==0||!ExactGeometry(original,collider.sharedMesh)
                    ||visual==null||!visual.isReadable||visual.subMeshCount!=original.subMeshCount)return false;
                var a=visual.vertices;var b=original.vertices;if(a.Length!=b.Length)return false;
                for(int i=0;i<a.Length;i++)if(!a[i].Equals(b[i]))return false;
                var kept=new HashSet<int>();var unique=new HashSet<(int,int,int)>();int offset=0,removed=0;
                for(int sub=0;sub<original.subMeshCount;sub++)
                {
                    if(original.GetTopology(sub)!=UnityEngine.MeshTopology.Triangles||visual.GetTopology(sub)!=UnityEngine.MeshTopology.Triangles)return false;
                    var before=original.GetTriangles(sub);var after=visual.GetTriangles(sub);int next=0;
                    if(before.Length%3!=0||after.Length%3!=0)return false;
                    for(int i=0;i<before.Length;i+=3)
                    {
                        if(!unique.Add((before[i],before[i+1],before[i+2])))return false;
                        if(next<after.Length&&before[i]==after[next]&&before[i+1]==after[next+1]&&before[i+2]==after[next+2]){kept.Add(offset+i/3);next+=3;}else removed++;
                    }
                    if(next!=after.Length)return false;offset+=before.Length/3;
                }
                if(removed!=cut.RemovedTriangles||removed<=0||kept.Count==0)return false;
                retained=kept;proof=new JObject{["producer"]="RoaLairGroundCut",["producerSHA256"]=SHA(Path.Combine(Repository,"unity-client/Assets/Scripts/World/RoaLairGroundCut.cs")),
                    ["sameBoundFilter"]=true,["sameOwnedVisualMesh"]=true,["originalExactColliderGeometry"]=true,["sameExactVertexArray"]=true,["visualOrderedTriangleSubset"]=true,
                    ["holes"]=holes.Count,["removedTriangles"]=removed,["producerRemovedTriangles"]=cut.RemovedTriangles,["retainedColliderTriangleIndices"]=new JArray(kept.OrderBy(i=>i)),
                    ["originalMeshAsset"]=AssetDatabase.GetAssetPath(original),["originalMeshName"]=original.name,["supportExcludesRemovedVisualTriangles"]=true};return true;
            }
            public ActualSurfaces(RoaUnityLocationScene location,RoaSectorSurface.Profile profile,bool allowVisualNormalCopy=false)
            {
                frame=location.transform;scene=location.gameObject.scene;
                Need((frame.lossyScale-Vector3.one).sqrMagnitude<.000001f,"native player frame must be unscaled");
                var ground=location.GroundRenderer;Need(ground!=null,"saved ground absent");
                var names=new HashSet<string>((profile.bridges??Array.Empty<RoaSectorSurface.Route>()).Where(b=>b.style!="railViaduct").Select(b=>"SectorBridge_"+b.id));
                foreach(var filter in location.GetComponentsInChildren<MeshFilter>(true))
                {
                    bool isGround=filter.gameObject==ground.gameObject;
                    bool isDeck=names.Contains(filter.name)||filter.name=="StvorDamCrestWalkSurface";
                    if(isGround||isDeck)
                    {
                        var collider=filter.GetComponent<MeshCollider>();
                        bool sameReference=collider!=null&&collider.sharedMesh==filter.sharedMesh;
                        bool exactGeometry=sameReference||(allowVisualNormalCopy&&Application.isPlaying&&isGround&&collider!=null&&collider.transform==filter.transform&&ExactGeometry(filter.sharedMesh,collider.sharedMesh));
                        HashSet<int> retained=null;JObject cutProof=null;
                        bool producerCut=!exactGeometry&&allowVisualNormalCopy&&Application.isPlaying&&isGround&&collider!=null&&collider.transform==filter.transform&&ProducerGroundCut(filter,collider,out retained,out cutProof);
                        Need(filter.sharedMesh!=null&&filter.sharedMesh.isReadable&&collider!=null&&collider.enabled&&!collider.isTrigger&&collider.sharedMesh!=null&&collider.sharedMesh.isReadable&&(exactGeometry||producerCut),
                            "actual renderer/collider mismatch "+Hierarchy(filter.transform));
                        if(filter.gameObject.activeInHierarchy)
                        {
                            string colliderAsset=AssetDatabase.GetAssetPath(collider.sharedMesh);
                            if(producerCut)retainedGroundTriangles.Add(collider,retained);
                            floors.Add(collider);bindings.Add(new JObject{["hierarchy"]=Hierarchy(filter.transform),["meshAsset"]=AssetDatabase.GetAssetPath(filter.sharedMesh),
                                ["meshName"]=filter.sharedMesh.name,["vertices"]=filter.sharedMesh.vertexCount,["triangles"]=filter.sharedMesh.triangles.Length/3,
                                ["sameRendererColliderMesh"]=sameReference,["exactRendererColliderGeometry"]=exactGeometry,["runtimeVisualNormalCopyAccepted"]=!sameReference&&exactGeometry,
                                ["producerBoundVisualGroundCut"]=cutProof,
                                ["sameRendererColliderFrame"]=collider.transform==filter.transform,["colliderMeshAsset"]=colliderAsset,["colliderMeshName"]=collider.sharedMesh.name,
                                ["colliderVertices"]=collider.sharedMesh.vertexCount,["colliderTriangles"]=collider.sharedMesh.triangles.Length/3,
                                ["assetDependencyHash"]=string.IsNullOrEmpty(colliderAsset)?JValue.CreateNull():(JToken)AssetDatabase.GetAssetDependencyHash(colliderAsset).ToString()});
                        }
                    }
                    if((filter.name=="SectorWater"||filter.name=="SectorWater_DamFaceJoin")&&filter.gameObject.activeInHierarchy
                        &&filter.GetComponent<Renderer>()?.enabled==true&&filter.sharedMesh!=null&&filter.sharedMesh.vertexCount>0)
                    {
                        Need(filter.sharedMesh.isReadable,"native water unreadable");
                        var vertices=filter.sharedMesh.vertices.Select(v=>frame.InverseTransformPoint(filter.transform.TransformPoint(v))).ToArray();
                        water.Add(new RoaMeshSurfaceHeight(vertices,filter.sharedMesh.triangles));
                    }
                }
                Need(floors.Count>0,"actual native floors missing");
                float high=floors.Max(c=>c.bounds.max.y),low=floors.Min(c=>c.bounds.min.y);
                rayTop=high+20;rayLength=Mathf.Max(50,high-low+40);
            }
            public bool Floor(Vector2 at,out float height,out Collider owner)
            {
                var point=frame.TransformPoint(new Vector3(at.x,0,at.y));var ray=new Ray(new Vector3(point.x,rayTop,point.z),Vector3.down);
                height=float.NegativeInfinity;owner=null;
                // Query only each actual support collider, never a topmost
                // Physics ray that can hit a prop, NPC or bridge handrail.
                foreach(var collider in floors)if(collider.Raycast(ray,out RaycastHit hit,rayLength))
                {
                    if(retainedGroundTriangles.TryGetValue(collider,out var retained))
                    {if(!retained.Contains(hit.triangleIndex)){rejectedRemovedGroundRayHits++;continue;}retainedGroundRayHits++;}
                    float y=frame.InverseTransformPoint(hit.point).y;if(y>height){height=y;owner=collider;}
                }
                return owner!=null;
            }
            public float Water(Vector2 at){float high=float.NegativeInfinity;foreach(var source in water)if(source.TryHeight(at.x,at.y,out float y))high=Mathf.Max(high,y);return high;}
            public Collider[] Obstructions(Vector2 at,float feet,float radius,float height)
            {
                // Bottom lifted 3 cm avoids contact epsilon; floor meshes and
                // trigger volumes are explicitly excluded from the prop test.
                var a=frame.TransformPoint(new Vector3(at.x,feet+radius+.03f,at.y));
                var b=frame.TransformPoint(new Vector3(at.x,feet+height-radius,at.y));
                return Physics.OverlapCapsule(a,b,radius,~0,QueryTriggerInteraction.Ignore)
                    .Where(c=>c!=null&&c.enabled&&c.gameObject.activeInHierarchy&&c.gameObject.scene==scene&&!floors.Contains(c)
                        &&!(c is CharacterController)&&c.GetComponentInParent<RoaPlayerController>()==null
                        &&(c.attachedRigidbody==null||c.attachedRigidbody.isKinematic)).ToArray();
            }
        }
        static JObject RouteContract(RoaSectorSurface.Profile profile,RoaSectorSurface.Route road)
        {
            var original=profile.roads.Single(r=>r.id==road.id);var a=Points(original);var b=Points(road);
            bool first=Vector2.Distance(new Vector2(a[0].x,a[0].z),new Vector2(b[0].x,b[0].z))<=.0001f;
            bool last=Vector2.Distance(new Vector2(a[a.Length-1].x,a[a.Length-1].z),new Vector2(b[b.Length-1].x,b[b.Length-1].z))<=.0001f;
            return new JObject{["roadId"]=road.id,["type"]=road.type,["halfWidth"]=road.halfWidth,["idRetained"]=true,
                ["functionalFirstEndpointUnchanged"]=first,["functionalLastEndpointUnchanged"]=last,
                ["hubAtFirstEndpoint"]=profile.hub!=null&&Vector2.Distance(new Vector2(profile.hub.x,profile.hub.z),new Vector2(b[0].x,b[0].z))<.05f};
        }
        static string DefinitionPath(RoaSectorSurface.Profile p)=>Path.Combine(Repository,"data",p.locationId==p.zoneId?"zones/authored":"locations",p.locationId+".json");
        static string Opposite(string side)=>side=="north"?"south":side=="south"?"north":side=="east"?"west":"east";
        static Vector2 InProfile(RoaSectorSurface.Profile from,RoaSectorSurface.Profile to,Vector2 at)
        {var map=RoaSectorSurface.MapPoint(from,at.x,at.y);return new Vector2(((map.x-to.mapMinX)/to.mapSpan-.5f)*to.width,(.5f-(map.y-to.mapMinY)/to.mapSpan)*to.depth);}
        static JObject DerivedCityReciprocal(RoaSectorSurface.Profile from,RoaSectorSurface.Profile city,JObject definition,string side,JObject proof)
        {
            // The authoritative server appends city portals from cityGates and
            // cityPlan; they are deliberately absent from literal transitions.
            if(!definition.Value<bool>("cityZone")||city.locationId==city.zoneId)return null;
            string graphPath=Path.Combine(Repository,"data/kromka/zone-graph.json");var graph=JObject.Parse(File.ReadAllText(graphPath));
            var source=((JArray)graph["zones"]).OfType<JObject>().SingleOrDefault(z=>z.Value<string>("id")==from.zoneId);
            var owner=((JArray)graph["zones"]).OfType<JObject>().SingleOrDefault(z=>z.Value<string>("id")==city.zoneId);
            var edge=owner?["edges"]?[side];var forward=source?["edges"]?[Opposite(side)];
            if(owner?.Value<string>("city")!=city.locationId||edge?.Value<bool>("open")!=true||edge.Value<string>("to")!=from.zoneId
                ||forward?.Value<bool>("open")!=true||forward.Value<string>("to")!=city.zoneId)return null;
            var gate=(definition["cityPlan"]?["gates"] as JArray??new JArray()).OfType<JObject>().SingleOrDefault(g=>g.Value<string>("dir")==side&&g.Value<string>("to")==from.locationId);
            var bounds=gate?["activationBounds"] as JObject;
            if(bounds==null||new[]{"minX","maxX","minZ","maxZ"}.Any(k=>bounds[k]==null||float.IsNaN(bounds.Value<float>(k))||float.IsInfinity(bounds.Value<float>(k))))
                return null;
            if(bounds.Value<float>("maxX")<=bounds.Value<float>("minX")||bounds.Value<float>("maxZ")<=bounds.Value<float>("minZ"))return null;
            string entrySide=Opposite(side),entryKey="entryFrom"+char.ToUpperInvariant(entrySide[0])+entrySide.Substring(1);
            var bindings=new JObject{["graphSHA256"]=SHA(graphPath),["graphCityOwner"]=owner["id"],["graphCityEdge"]=edge.DeepClone(),["graphSourceEdge"]=forward.DeepClone(),
                ["authoredCityGate"]=gate.DeepClone(),["producer"]="ZONE_RUNTIME.cityGates + serverCityGatePortal",
                ["zoneRuntimeSHA256"]=SHA(Path.Combine(Repository,"src/server/zone-runtime.js")),["serverSHA256"]=SHA(Path.Combine(Repository,"server.js"))};
            proof["derivedCityReciprocalBindings"]=bindings;
            return new JObject{["id"]="gate_"+side,["type"]="zoneGate",["auto"]=true,["crossing"]="portal",["direction"]=side,["to"]=from.locationId,["entryKey"]=entryKey,
                ["tx"]=(bounds.Value<float>("minX")+bounds.Value<float>("maxX"))/4+city.width/4-.5f,
                ["tz"]=(bounds.Value<float>("minZ")+bounds.Value<float>("maxZ"))/4+city.depth/4-.5f,["radius"]=5,["activationBounds"]=bounds.DeepClone()};
        }
        static JObject BoundaryProof(RoaSectorSurface.Profile p,ActualSurfaces own,Vector2 at,Dictionary<string,ActualSurfaces> peers)
        {
            string side=at.x>p.width*.5f?"east":at.x< -p.width*.5f?"west":at.y>p.depth*.5f?"north":at.y< -p.depth*.5f?"south":null;
            var proof=new JObject{["x"]=at.x,["z"]=at.y,["side"]=side,["status"]="FAIL",["notAClaimOfCurrentOwnerFloor"]=true};
            if(side==null){proof["reason"]="inside current cell; actual missing floor cannot be reclassified";return proof;}
            var definition=JObject.Parse(File.ReadAllText(DefinitionPath(p)));var transition=((JArray)definition["transitions"]).OfType<JObject>().SingleOrDefault(t=>t.Value<string>("type")=="zoneGate"&&t.Value<string>("direction")==side);
            if(transition==null){proof["reason"]="no actual source zone transition on side";return proof;}
            string to=transition.Value<string>("to");var q=RoaSectorSurface.AllProfiles.SingleOrDefault(v=>v.locationId==to||v.zoneId==to);
            if(q==null){proof["reason"]="paired authored profile absent";return proof;}
            var paired=JObject.Parse(File.ReadAllText(DefinitionPath(q)));string opposite=Opposite(side);
            var back=((JArray)paired["transitions"]).OfType<JObject>().FirstOrDefault(t=>t.Value<string>("type")=="zoneGate"&&t.Value<string>("direction")==opposite&&(t.Value<string>("to")==p.locationId||t.Value<string>("to")==p.zoneId));
            if(back==null)back=DerivedCityReciprocal(p,q,paired,opposite,proof);
            if(back==null){proof["reason"]="no reciprocal actual authored transition";return proof;}
            bool entries=paired.Property(transition.Value<string>("entryKey"))!=null&&definition.Property(back.Value<string>("entryKey"))!=null;
            var gate=p.gates.SingleOrDefault(g=>g.side==side);var other=q.gates.SingleOrDefault(g=>g.side==opposite);
            bool sameBoundary=gate!=null&&other!=null&&Vector2.Distance(RoaSectorSurface.MapPoint(p,gate.boundary.x,gate.boundary.z),RoaSectorSurface.MapPoint(q,other.boundary.x,other.boundary.z))<.0001f;
            proof["pairedZoneId"]=q.zoneId;proof["pairedLocationId"]=q.locationId;proof["sourceDefinitionSHA256"]=SHA(DefinitionPath(p));proof["pairedDefinitionSHA256"]=SHA(DefinitionPath(q));
            proof["sourceTransition"]=transition.DeepClone();proof["pairedTransition"]=back.DeepClone();proof["pairedEntryKeysExist"]=entries;proof["sharedGateBoundaryUnchanged"]=sameBoundary;
            proof["declaredSourceGateWidthTiles"]=transition["halfWidthTiles"];proof["declaredPairedGateWidthTiles"]=back["halfWidthTiles"];
            if(!peers.TryGetValue(q.zoneId,out var peer))
            {
                string path=KromkaLocationSceneCatalog.ScenePath(q.locationId);var scene=EditorSceneManager.OpenScene(path,OpenSceneMode.Additive);
                var location=scene.GetRootGameObjects().SelectMany(g=>g.GetComponentsInChildren<RoaUnityLocationScene>(true)).Single(l=>l.LocationId==q.locationId);
                Physics.SyncTransforms();peer=new ActualSurfaces(location,q);peers.Add(q.zoneId,peer);
            }
            Vector2 sample=InProfile(p,q,at);bool supported=peer.Floor(sample,out float floor,out _);float water=peer.Water(sample);
            proof["pairedNativePoint"]=new JArray(sample.x,sample.y);proof["pairedActualFloorFound"]=supported;proof["pairedNativeFloor"]=supported?(JToken)floor:JValue.CreateNull();proof["pairedNativeWater"]=float.IsNegativeInfinity(water)?JValue.CreateNull():(JToken)water;
            proof["pairedSupportBindings"]=peer.bindings.DeepClone();
            // Actual edge transition spawns nine metres inside the paired
            // sector (server's 4 + .5 two-metre tiles), preserving along value.
            var arrival=sample;float inset=9;
            if(opposite=="north")arrival.y=q.depth*.5f-inset;else if(opposite=="south")arrival.y=-q.depth*.5f+inset;
            else if(opposite=="east")arrival.x=q.width*.5f-inset;else arrival.x=-q.width*.5f+inset;
            arrival.x=Mathf.Clamp(arrival.x,-q.width*.5f+inset,q.width*.5f-inset);arrival.y=Mathf.Clamp(arrival.y,-q.depth*.5f+inset,q.depth*.5f-inset);
            if(q.locationId!=q.zoneId)
            {var authoredArrival=paired[transition.Value<string>("entryKey")];arrival=new Vector2(authoredArrival.Value<float>("x"),authoredArrival.Value<float>("z"));}
            bool arrivalSupported=peer.Floor(arrival,out float arrivalY,out _);float arrivalWater=peer.Water(arrival);
            var blockers=arrivalSupported?peer.Obstructions(arrival,arrivalY,RoaPlayerController.AuthoritativeCollisionRadius,RoaGameBootstrap.PlayerHeight):Array.Empty<Collider>();
            proof["pairedArrivalNativePoint"]=new JArray(arrival.x,arrival.y);proof["pairedArrivalFloorFound"]=arrivalSupported;proof["pairedArrivalObstructions"]=new JArray(blockers.Select(c=>Hierarchy(c.transform)));
            proof["transitionMode"]=q.locationId==q.zoneId?"edge-strip":"city-portal";
            proof["status"]=entries&&sameBoundary&&supported&&water<=floor+.02f&&arrivalSupported&&arrivalWater<=arrivalY+.02f&&blockers.Length==0?"PASS":"FAIL";
            return proof;
        }
        /// <summary>Focused paired-scene physics proof of previously outside-owner samples.</summary>
        public static void AuditBoundaryCandidates()
        {
            var output=new JObject{["schema"]="roa.actualPairedRoadBoundaryProof.v1",["dependencies"]=Dependencies(),["profiles"]=new JArray()};
            var setup=EditorSceneManager.GetSceneManagerSetup();bool passed=false;
            try
            {
                Need(!EditorApplication.isPlayingOrWillChangePlaymode,"boundary proof requires edit mode");for(int i=0;i<SceneManager.sceneCount;i++)Need(!SceneManager.GetSceneAt(i).isDirty,"unsaved scene");
                var audit=JObject.Parse(File.ReadAllText(Work+"/candidate-native-movement.json"));output["inputAuditSHA256"]=SHA(Work+"/candidate-native-movement.json");RoaSectorSurface.ReloadAuthoredCatalog();
                foreach(var row in ((JArray)audit["profiles"]).OfType<JObject>())
                {
                    var p=RoaSectorSurface.Find(row.Value<string>("locationId"));
                    var missing=((JArray)row["routes"]??new JArray()).Concat((JArray)row["connectors"]??new JArray()).OfType<JObject>().SelectMany(r=>((JArray)r["failures"]??new JArray()).OfType<JObject>().Where(f=>f.Value<string>("kind")=="missing-actual-floor").Select(f=>new{road=r.Value<string>("roadId"),at=new Vector2(f.Value<float>("x"),f.Value<float>("z"))})).ToArray();
                    if(missing.Length==0)continue;
                    EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.ScenePath(p.locationId));Physics.SyncTransforms();var location=Object.FindObjectsByType<RoaUnityLocationScene>(FindObjectsSortMode.None).Single(l=>l.LocationId==p.locationId);var own=new ActualSurfaces(location,p);var peers=new Dictionary<string,ActualSurfaces>();
                    var result=new JObject{["zoneId"]=p.zoneId,["samples"]=new JArray()};((JArray)output["profiles"]).Add(result);
                    foreach(var point in missing)
                    {
                        JObject proof;try{proof=BoundaryProof(p,own,point.at,peers);}catch(Exception error){proof=new JObject{["x"]=point.at.x,["z"]=point.at.y,["status"]="ERROR",["error"]=error.ToString()};}
                        proof["roadId"]=point.road;((JArray)result["samples"]).Add(proof);
                    }
                }
                passed=((JArray)output["profiles"]).SelectMany(p=>(JArray)p["samples"]).All(s=>s.Value<string>("status")=="PASS");output["status"]=passed?"PASS":"FAIL";
            }
            catch(Exception error){output["status"]="ERROR";output["error"]=error.ToString();}
            finally
            {
                File.WriteAllText(Work+"/candidate-boundary-native.json",output.ToString());
                if(setup.Any(s=>s.isLoaded)&&setup.Count(s=>s.isActive)==1)EditorSceneManager.RestoreSceneManagerSetup(setup);else EditorSceneManager.NewScene(NewSceneSetup.EmptyScene,NewSceneMode.Single);
                if(Application.isBatchMode&&!_combinedAudit)EditorApplication.Exit(passed?0:1);
            }
        }
        sealed class ProbeRoute {public RoaSectorSurface.Route route;public JObject contract;public bool connector;}
        static List<ProbeRoute> ProbeRoutes(RoaSectorSurface.Profile profile,JObject definition,JObject navigation)
        {
            var selected=new HashSet<string>(((JArray)definition["routes"]).OfType<JObject>().Select(r=>r.Value<string>("roadId")));
            var roads=RoaRoadPresentation.Routes(profile);var output=roads.Where(r=>selected.Contains(r.id)).Select(r=>new ProbeRoute{route=r,contract=RouteContract(profile,r)}).ToList();
            Need(output.Count==selected.Count,"candidate route coverage differs "+profile.zoneId);
            var navProfile=((JArray)navigation["profiles"]).OfType<JObject>().SingleOrDefault(r=>r.Value<string>("zoneId")==profile.zoneId);
            Need(navProfile!=null&&navProfile.Value<string>("locationId")==profile.locationId,"navigation native owner mismatch");
            foreach(var connector in (navProfile["pendingConnectors"] as JArray??new JArray()).OfType<JObject>())
            {
                string roadId=connector.Value<string>("roadId"),anchor=connector.Value<string>("anchorId");var parent=roads.Single(r=>r.id==roadId);
                var from=connector["from"];var to=connector["to"];var a=new Vector2(from.Value<float>("x"),from.Value<float>("z"));var b=new Vector2(to.Value<float>("x"),to.Value<float>("z"));
                var node=((JArray)navProfile["nav"]["nodes"]).OfType<JObject>().Single(n=>n.Value<string>("id")==anchor);
                bool retained=Vector2.Distance(a,new Vector2(node.Value<float>("x"),node.Value<float>("z")))<=.0001f;
                float nearest=float.PositiveInfinity;var points=Points(parent);
                for(int i=1;i<points.Length;i++){var p=new Vector2(points[i-1].x,points[i-1].z);var d=new Vector2(points[i].x,points[i].z)-p;float t=Mathf.Clamp01(Vector2.Dot(b-p,d)/Mathf.Max(.0000001f,d.sqrMagnitude));nearest=Mathf.Min(nearest,Vector2.Distance(b,p+d*t));}
                Need(connector["body"]?.Value<float>("radius")==RoaPlayerController.AuthoritativeCollisionRadius&&connector["body"]?.Value<float>("height")==RoaGameBootstrap.PlayerHeight,"connector body differs from actual player");
                float connectorWidth=connector.Value<float>("halfWidth");Need(connectorWidth>0,"explicit connector width absent");
                var explicitPoints=connector["points"]?.ToObject<RoaSectorSurface.Point[]>();
                Need(explicitPoints!=null&&explicitPoints.Length>=2,"explicit connector polyline absent");
                Need(Vector2.Distance(a,new Vector2(explicitPoints[0].x,explicitPoints[0].z))<=.0001f&&Vector2.Distance(b,new Vector2(explicitPoints[explicitPoints.Length-1].x,explicitPoints[explicitPoints.Length-1].z))<=.0001f,"connector polyline endpoint invariants differ");
                var route=new RoaSectorSurface.Route{id="navigation_connector:"+roadId+":"+anchor,type="track",halfWidth=connectorWidth,points=explicitPoints};route.a=route.points[0];route.b=route.points[route.points.Length-1];
                var contract=new JObject{["roadId"]=route.id,["parentRoadId"]=roadId,["anchorId"]=anchor,["proofRole"]="separate-navigation-anchor-connector",
                    ["halfWidth"]=route.halfWidth,["parentRoadHalfWidth"]=parent.halfWidth,["widthSource"]="explicit authored navigation-only existing foot access; actual player body retained",["kind"]=connector["kind"],["semanticAnchorRetained"]=retained,
                    ["presentationRoadJoinDistance"]=nearest,["functionalFirstEndpointUnchanged"]=retained,["functionalLastEndpointUnchanged"]=nearest<=.0001f,
                    ["from"]=new JArray(a.x,a.y),["to"]=new JArray(b.x,b.y),["explicitPoints"]=connector["points"].DeepClone(),["sourceGeometry"]=connector["sourceGeometry"]?.DeepClone(),["lengthMetres"]=connector["lengthMetres"],["nativeAcceptanceNotInferredFromDraft"]=true};
                output.Add(new ProbeRoute{route=route,contract=contract,connector=true});
            }
            return output;
        }
        static JObject AuditRoute(ActualSurfaces surfaces,RoaSectorSurface.Profile profile,RoaSectorSurface.Route route,JObject contract=null)
        {
            var row=contract??RouteContract(profile,route);var failures=new JArray();row["failures"]=failures;
            int count=0,missing=0,wet=0,blocked=0,longFailures=0,crossFailures=0,newFailures=0,baselineFlags=0;float maximumLong=0,maximumCross=0;
            bool connector=row.Value<string>("proofRole")=="separate-navigation-anchor-connector";
            var stations=Stations(route);float edge=Mathf.Max(0,route.halfWidth-.15f);float[] offsets={-edge,0,edge};
            float[] previousY=new float[3];Vector2[] previousXZ=new Vector2[3];bool[] previousValid=new bool[3];

            string currentBaselineOwners=null;
            bool Retained(Vector2 a,Vector2 b){currentBaselineOwners=BaselineCoverage(profile,a,b);return !string.IsNullOrEmpty(currentBaselineOwners);}
            void Failure(string kind,Vector2 at,float? value=null,string[] owners=null,bool retained=false)
            {count++;if(retained)baselineFlags++;else newFailures++;if(failures.Count<1000)failures.Add(new JObject{["kind"]=kind,["x"]=at.x,["z"]=at.y,["value"]=value.HasValue?(JToken)value.Value:JValue.CreateNull(),["owners"]=owners==null?null:new JArray(owners),
                ["footprintClass"]=retained?"retained-literal-baseline":"changed-operating-footprint",["baselineRoadOwners"]=currentBaselineOwners});}
            int samples=0;
            foreach(var station in stations)
            {

                var heights=new float[3];var valid=new bool[3];
                for(int lane=0;lane<3;lane++)
                {
                    var at=station.at+station.normal*offsets[lane];samples++;
                    if(!surfaces.Floor(at,out float y,out _)){missing++;previousValid[lane]=false;Failure("missing-actual-floor",at,null,null,Retained(at,at));continue;}
                    heights[lane]=y;valid[lane]=true;
                    float w=surfaces.Water(at);if(w>y+.02f){wet++;Failure("actual-water-above-road-floor",at,w-y,null,Retained(at,at));}
                    var obstacles=surfaces.Obstructions(at,y,RoaPlayerController.AuthoritativeCollisionRadius,RoaGameBootstrap.PlayerHeight);
                    if(obstacles.Length>0){blocked++;Failure("static-capsule-overlap",at,null,obstacles.Select(o=>Hierarchy(o.transform)).Distinct().ToArray(),Retained(at,at));}
                    if(previousValid[lane])
                    {
                        float run=Vector2.Distance(at,previousXZ[lane]);if(run>.0001f)
                        {float grade=Mathf.Abs(y-previousY[lane])/run;maximumLong=Mathf.Max(maximumLong,grade);if(grade>LongGradeLimit){longFailures++;Failure("longitudinal-grade",at,grade,null,Retained(previousXZ[lane],at));}}
                    }
                    previousY[lane]=y;previousXZ[lane]=at;previousValid[lane]=true;
                }
                if(edge>.0001f&&valid[0]&&valid[2])
                {float cross=Mathf.Abs(heights[2]-heights[0])/(edge*2);maximumCross=Mathf.Max(maximumCross,cross);if(cross>CrossfallLimit){crossFailures++;Failure("crossfall",station.at,cross,null,Retained(station.at-station.normal*edge,station.at+station.normal*edge));}}
            }
            bool width=route.halfWidth*2>=RoaPlayerController.AuthoritativeCollisionRadius*2;
            row["status"]=count==0&&width&&row.Value<bool>("functionalFirstEndpointUnchanged")&&row.Value<bool>("functionalLastEndpointUnchanged")?"PASS":"FAIL";
            row["samples"]=samples;row["stationCount"]=stations.Count;row["laneOffsets"]=new JArray(offsets);row["minimumPlayerWidthFits"]=width;
            row["missingFloorSamples"]=missing;row["wetSamples"]=wet;row["staticOverlapSamples"]=blocked;
            row["longGradeFailures"]=longFailures;row["crossfallFailures"]=crossFailures;row["maximumLongGrade"]=maximumLong;row["maximumCrossfall"]=maximumCross;
            row["failureCount"]=count;row["newFailureCount"]=newFailures;row["existingDesignFlagCount"]=baselineFlags;
            row["newFootprintStatus"]=newFailures==0?"PASS":"FAIL";
            row["retainedGeometryMethod"]="Exact continuous measurement-segment coverage by the union of all literal baseline road/track physical-width capsules: axial rectangle and endpoint-disc interval intersections. Owner IDs recorded. Existing engineering flags remain FAIL, never accepted as a new pass.";
            row["failureDetailsTruncated"]=count>failures.Count;return row;
        }
        public static void AuditCandidates()
        {
            var report=new JObject{["schema"]="roa.actualNativeRoadCandidateEligibility.v1",["readOnly"]=true,["thresholds"]=new JObject{
                ["sampleStepMetres"]=SampleStep,["maximumLongGrade"]=LongGradeLimit,["maximumCrossfall"]=CrossfallLimit,
                ["playerHeight"]=RoaGameBootstrap.PlayerHeight,["playerRadius"]=RoaPlayerController.AuthoritativeCollisionRadius},["profiles"]=new JArray()};
            var setup=EditorSceneManager.GetSceneManagerSetup();bool pass=false;
            try
            {
                Need(!EditorApplication.isPlayingOrWillChangePlaymode,"eligibility requires edit mode");
                for(int i=0;i<SceneManager.sceneCount;i++)Need(!SceneManager.GetSceneAt(i).isDirty,"open scene has unsaved changes");
                Directory.CreateDirectory(Work);var plan=JObject.Parse(File.ReadAllText(Work+"/candidate-plan.json"));var layout=Layout();var navigation=Navigation(layout);
                report["candidatePlanSHA256"]=SHA(Work+"/candidate-plan.json");report["layoutRevision"]=layout["roadPresentationSHA"];report["sourceCatalogHash"]=layout["sourceCatalogHash"];
                report["dependencies"]=Dependencies();report["candidateCount"]=((JArray)plan["candidates"]).Count;
                report["navigationRevision"]=navigation["navigationPresentationSHA"];
                RoaRoadPresentation.Reload();RoaSectorSurface.ReloadAuthoredCatalog();
                foreach(var definition in ((JArray)layout["profiles"]).OfType<JObject>())
                {
                    string id=definition.Value<string>("locationId");var row=new JObject{["locationId"]=id,["zoneId"]=definition["zoneId"]};
                    ((JArray)report["profiles"]).Add(row);
                    try
                    {
                        string path=KromkaLocationSceneCatalog.ScenePath(id);EditorSceneManager.OpenScene(path);Physics.SyncTransforms();
                        var location=Object.FindObjectsByType<RoaUnityLocationScene>(FindObjectsSortMode.None).Single(l=>l.LocationId==id);
                        var profile=RoaSectorSurface.Find(id);Need(profile!=null,"profile missing "+id);var actual=new ActualSurfaces(location,profile);
                        row["scenePath"]=path;row["sceneSHA256"]=SHA(Path.GetFullPath(path));row["sceneDependencyHash"]=AssetDatabase.GetAssetDependencyHash(path).ToString();row["supportBindings"]=actual.bindings;
                        var routes=new JArray();var connectors=new JArray();row["routes"]=routes;row["connectors"]=connectors;
                        foreach(var probe in ProbeRoutes(profile,definition,navigation))
                        {
                            JObject facts;
                            try{facts=AuditRoute(actual,profile,probe.route,probe.contract);}
                            catch(Exception error){facts=probe.contract;facts["status"]="ERROR";facts["error"]=error.ToString();}
                            (probe.connector?connectors:routes).Add(facts);
                        }
                        row["status"]=routes.Concat(connectors).All(r=>r.Value<string>("status")=="PASS")?"PASS":"FAIL";
                        Debug.Log("[ROAD NATIVE ELIGIBILITY] "+id+" "+row["status"]);
                    }
                    catch(Exception error){row["status"]="ERROR";row["error"]=error.ToString();}
                }
                pass=((JArray)report["profiles"]).All(r=>r.Value<string>("status")=="PASS");report["status"]=pass?"PASS":"FAIL";
                report["interpretation"]="Eligibility facts, not a visual acceptance. Source/scene/native assets were not saved or changed. Functional endpoint invariance is distinct from a runtime spawn-to-transition traversal.";
            }
            catch(Exception error){report["status"]="ERROR";report["error"]=error.ToString();Debug.LogException(error);}
            finally
            {
                Directory.CreateDirectory(Work);File.WriteAllText(Work+"/candidate-native-movement.json",report.ToString());
                if(setup.Any(s=>s.isLoaded)&&setup.Count(s=>s.isActive)==1)EditorSceneManager.RestoreSceneManagerSetup(setup);else EditorSceneManager.NewScene(NewSceneSetup.EmptyScene,NewSceneMode.Single);
                if(Application.isBatchMode&&!_combinedAudit)EditorApplication.Exit(pass?0:1);
            }
        }
        /// <summary>One batch: all native candidates, paired boundaries, scoped report.</summary>
        public static void AuditAllCandidates()
        {
            bool eligible=false;_combinedAudit=true;
            try
            {
                AuditCandidates();AuditBoundaryCandidates();
                var native=JObject.Parse(File.ReadAllText(Work+"/candidate-native-movement.json"));
                var boundary=JObject.Parse(File.ReadAllText(Work+"/candidate-boundary-native.json"));
                var output=new JObject{["schema"]="roa.scopedRoadNativeEligibility.v1",["roadPresentationSHA"]=native["layoutRevision"],["navigationPresentationSHA"]=native["navigationRevision"],
                    ["nativeReportSHA256"]=SHA(Work+"/candidate-native-movement.json"),["boundaryReportSHA256"]=SHA(Work+"/candidate-boundary-native.json"),["sourceCatalogHash"]=native["sourceCatalogHash"],
                    ["dependencies"]=native["dependencies"]?.DeepClone(),["profiles"]=new JArray()};
                var unresolved=new JArray();int routeCount=0,connectorCount=0,legacyCount=0;
                foreach(var profile in (native["profiles"] as JArray??new JArray()).OfType<JObject>())
                {
                    string zone=profile.Value<string>("zoneId");var p=RoaSectorSurface.Find(profile.Value<string>("locationId"));
                    var peer=(boundary["profiles"] as JArray)?.OfType<JObject>().SingleOrDefault(r=>r.Value<string>("zoneId")==zone);
                    var scoped=new JObject{["zoneId"]=zone,["routes"]=new JArray(),["connectors"]=new JArray()};((JArray)output["profiles"]).Add(scoped);
                    if(profile.Value<string>("status")=="ERROR"){unresolved.Add(new JObject{["zoneId"]=zone,["kind"]="profile-error",["details"]=profile["error"]});continue;}
                    foreach(string category in new[]{"routes","connectors"})foreach(var route in (profile[category] as JArray??new JArray()).OfType<JObject>())
                    {
                        if(category=="routes")routeCount++;else connectorCount++;
                        var blockers=new JArray();var legacy=new JArray();var resolved=new JArray();
                        foreach(var failure in (route["failures"] as JArray??new JArray()).OfType<JObject>())
                        {
                            string kind=failure.Value<string>("kind");bool retained=failure.Value<string>("footprintClass")=="retained-literal-baseline";
                            if(kind=="missing-actual-floor"&&p!=null&&(Mathf.Abs(failure.Value<float>("x"))>p.width*.5f||Mathf.Abs(failure.Value<float>("z"))>p.depth*.5f))
                            {
                                var witness=(peer?["samples"] as JArray)?.OfType<JObject>().FirstOrDefault(s=>s.Value<string>("roadId")==route.Value<string>("roadId")&&Mathf.Abs(s.Value<float>("x")-failure.Value<float>("x"))<.0001f&&Mathf.Abs(s.Value<float>("z")-failure.Value<float>("z"))<.0001f);
                                if(witness?.Value<string>("status")=="PASS"){resolved.Add(failure.DeepClone());continue;}
                            }
                            if(retained&&(kind=="longitudinal-grade"||kind=="crossfall"))legacy.Add(failure.DeepClone());else blockers.Add(failure.DeepClone());
                        }
                        if(route.Value<string>("status")=="ERROR"||!route.Value<bool>("functionalFirstEndpointUnchanged")||!route.Value<bool>("functionalLastEndpointUnchanged")||!route.Value<bool>("minimumPlayerWidthFits"))
                            blockers.Add(new JObject{["kind"]="route-contract-or-width",["error"]=route["error"]});
                        legacyCount+=legacy.Count;
                        var result=new JObject{["roadId"]=route["roadId"],["status"]=blockers.Count==0?"PASS":"FAIL",["blockers"]=blockers,["retainedDesignFlags"]=legacy,
                            ["actualPairedBoundaryResolved"]=resolved,["vehicleEngineeringAccepted"]=route.Value<string>("status")=="PASS",["runtimeWalkingAccepted"]=false};
                        ((JArray)scoped[category]).Add(result);if(blockers.Count>0)unresolved.Add(new JObject{["zoneId"]=zone,["roadId"]=route["roadId"],["blockers"]=blockers.DeepClone()});
                    }
                }
                bool coverage=routeCount>0&&((JArray)output["profiles"]).Count==((JArray)native["profiles"]).Count;
                eligible=coverage&&unresolved.Count==0&&boundary.Value<string>("status")=="PASS"&&native.Value<string>("status")!="ERROR";
                output["coverage"]=new JObject{["profiles"]=((JArray)output["profiles"]).Count,["routes"]=routeCount,["navigationConnectors"]=connectorCount};
                output["newFootprint"]=new JObject{["status"]=eligible?"PASS":"FAIL",["blockers"]=unresolved};
                output["retainedDesignLimitations"]=new JObject{["count"]=legacyCount,["vehicleEngineeringAcceptanceClaimed"]=false};
                output["pairedBoundaries"]=new JObject{["status"]=boundary["status"],["report"]="candidate-boundary-native.json"};
                output["runtimeWalking"]=new JObject{["status"]="PENDING",["acceptanceClaimed"]=false};
                output["status"]=eligible?"ELIGIBLE_FOR_RUNTIME":"FAIL";
                File.WriteAllText(Work+"/scoped-native-eligibility.json",output.ToString());
                File.WriteAllText(Work+"/numeric-native-findings.json",output.ToString());
            }
            catch(Exception error){File.WriteAllText(Work+"/scoped-native-eligibility-error.txt",error.ToString());Debug.LogException(error);}
            finally{_combinedAudit=false;if(Application.isBatchMode)EditorApplication.Exit(eligible?0:1);}
        }
        public static void CaptureRuntime(RoaLocationLoader loader,string id,string directory)
        {
            var layout=Layout();var definition=((JArray)layout["profiles"]).OfType<JObject>().SingleOrDefault(p=>p.Value<string>("locationId")==id);if(definition==null)return;var navigation=Navigation(layout);
            Need(Application.isPlaying&&!loader.IsLoading&&loader.Current?.Id==id&&loader.CurrentTerrain.UsesPreparedSurface,"actual prepared runtime load required");
            var location=loader.CurrentGroundRenderer.GetComponentInParent<RoaUnityLocationScene>();var profile=RoaSectorSurface.Find(id);var actual=new ActualSurfaces(location,profile,true);
            var report=new JObject{["schema"]="roa.actualRuntimeRoadCapsuleWalk.v1",["locationId"]=id,["preparedRuntimeLoaded"]=true,["layoutRevision"]=RoaRoadPresentation.Revision,
                ["dependencies"]=Dependencies(),["supportBindings"]=actual.bindings,["routes"]=new JArray(),["connectors"]=new JArray(),["navigationRevision"]=navigation["navigationPresentationSHA"],["playerHeight"]=RoaGameBootstrap.PlayerHeight,["playerRadius"]=RoaPlayerController.AuthoritativeCollisionRadius,
                ["spawnToTransitionTraversalClaimed"]=false,["scope"]="Affected route lanes walked with real CharacterController; unchanged functional endpoints are checked separately. No teleportation or movement of the real player."};
            Physics.SyncTransforms();
            foreach(var probe in ProbeRoutes(profile,definition,navigation))
            {
                var route=probe.route;var row=probe.contract;var walks=new JArray();row["walks"]=walks;((JArray)report[probe.connector?"connectors":"routes"]).Add(row);
                var stations=Stations(route);float edge=Mathf.Max(0,route.halfWidth-.15f);
                foreach(float offset in new[]{-edge,0,edge})foreach(bool reverse in new[]{false,true})
                {
                    var walk=new JObject{["offset"]=offset,["reverse"]=reverse,["complete"]=false};walks.Add(walk);
                    GameObject go=null;
                    try
                    {
                        var lane=stations.Select(s=>s.at+s.normal*offset).ToList();var stops=TrimRuntimeLane(loader,profile,route,lane);walk["actualTransitionStops"]=stops;if(reverse)lane.Reverse();
                        Need(actual.Floor(lane[0],out float start,out _),"start has no actual native floor");
                        go=new GameObject("Road actual player capsule probe");go.transform.position=actual.frame.TransformPoint(new Vector3(lane[0].x,start+RoaGameBootstrap.PlayerHeight*.5f+.1f,lane[0].y));
                        var cc=go.AddComponent<CharacterController>();cc.height=RoaGameBootstrap.PlayerHeight;cc.center=Vector3.zero;RoaPlayerController.ConfigureAuthoritativeCollision(cc);
                        // The player's own existing controller must not block
                        // its diagnostic twin. Static props remain collidable.
                        foreach(var other in Object.FindObjectsByType<CharacterController>(FindObjectsSortMode.None))if(other!=cc)Physics.IgnoreCollision(cc,other,true);
                        Physics.SyncTransforms();int moves=0;float maximumSupportError=0;
                        foreach(var target in lane.Skip(1))
                        {
                            var native=actual.frame.InverseTransformPoint(go.transform.position);int budget=Mathf.CeilToInt(Vector2.Distance(new Vector2(native.x,native.z),target)/.12f)*3+80;
                            while(true)
                            {
                                native=actual.frame.InverseTransformPoint(go.transform.position);var at=new Vector2(native.x,native.z);if(Vector2.Distance(at,target)<=.15f)break;
                                Need(budget-->0,"capsule blocked at "+native.ToString("R"));
                                var move=Vector2.ClampMagnitude(target-at,.12f);cc.Move(actual.frame.TransformVector(new Vector3(move.x,-.12f,move.y)));moves++;
                                if(actual.HasVisualGroundCut){var step=actual.frame.InverseTransformPoint(go.transform.position);Need(actual.Floor(new Vector2(step.x,step.z),out _,out _),"capsule stepped onto removed visual ground face at "+step.ToString("R"));}
                            }
                            native=actual.frame.InverseTransformPoint(go.transform.position);var reached=new Vector2(native.x,native.z);
                            Need(Vector2.Distance(reached,target)<.35f,"capsule did not reach target");Need(actual.Floor(reached,out float floor,out _),"capsule left actual support");
                            float supportError=Mathf.Abs(native.y-cc.height*.5f-floor);maximumSupportError=Mathf.Max(maximumSupportError,supportError);
                            Need(supportError<.3f,"capsule floor mismatch at "+native.ToString("R"));Need(actual.Water(reached)<=floor+.02f,"capsule entered actual water");
                        }
                        walk["moves"]=moves;walk["complete"]=true;walk["maximumFeetFloorError"]=maximumSupportError;walk["finalNativePosition"]=V(actual.frame.InverseTransformPoint(go.transform.position));
                    }
                    catch(Exception error){walk["error"]=error.Message;if(go!=null)walk["failureNativePosition"]=V(actual.frame.InverseTransformPoint(go.transform.position));}
                    finally{if(go!=null)Object.DestroyImmediate(go);}
                }
                row["status"]=walks.All(w=>w.Value<bool>("complete"))&&row.Value<bool>("functionalFirstEndpointUnchanged")&&row.Value<bool>("functionalLastEndpointUnchanged")?"PASS":"FAIL";
            }
            report["status"]=((JArray)report["routes"]).Concat((JArray)report["connectors"]).All(r=>r.Value<string>("status")=="PASS")?"PASS":"FAIL";
            report["groundCutFootprintValidation"]=actual.GroundCutFootprintValidation();
            Directory.CreateDirectory(directory);File.WriteAllText(Path.Combine(directory,id+".road-movement.json"),report.ToString());
        }
        static JArray TrimRuntimeLane(RoaLocationLoader loader,RoaSectorSurface.Profile profile,RoaSectorSurface.Route road,List<Vector2> lane)
        {
            var stops=new JArray();
            foreach(bool head in new[]{false,true})
            {
                if(head)lane.Reverse();
                try
                {
                    var end=lane[lane.Count-1];string side=Mathf.Abs(end.x)>=profile.width*.5f-road.halfWidth-.001f?(end.x>=0?"east":"west"):
                        Mathf.Abs(end.y)>=profile.depth*.5f-road.halfWidth-.001f?(end.y>=0?"north":"south"):null;
                    if(side==null)continue;
                    var transition=loader.Current.Transitions.SingleOrDefault(t=>t.Type=="zoneGate"&&t.Direction==side);if(transition==null)continue;
                    var paired=loader.GetDefinition(transition.To);Need(paired!=null,"paired runtime transition definition absent "+transition.To);
                    bool back=paired.Transitions.Any(t=>t.Type=="zoneGate"&&t.Direction==Opposite(side)&&(t.To==profile.locationId||t.To==profile.zoneId));
                    Need(back,"runtime transition has no reciprocal paired definition");
                    bool Inside(Vector2 at)
                    {
                        var position=new Vector3(at.x,0,at.y);
                        if(transition.IsEdgeStrip)return RoaWorldExitBoundary.IsInSideBand(position,loader.Current.TileWidth,loader.Current.TileDepth,side);
                        if(transition.ActivationBounds?.IsValid==true)return transition.ActivationBounds.Contains(position);
                        var centre=RoaCoords.TileToWorld(transition.Tx,transition.Tz,loader.Current.TileWidth,loader.Current.TileDepth);
                        return Vector2.Distance(at,new Vector2(centre.x,centre.z))<=Mathf.Max(1.5f,transition.Radius>0?transition.Radius:2.4f);
                    }
                    // Stop at the actual first client activation sample before
                    // the source road's virtual cross-sector tail. No native
                    // missing floor inside the owner is skipped by this rule.
                    int index=lane.Count-1;float searched=0;
                    while(index>0&&!Inside(lane[index])&&searched<40){searched+=Vector2.Distance(lane[index],lane[index-1]);index--;}
                    Need(Inside(lane[index]),"road does not reach actual transition activation region on "+side);
                    while(index>0&&Inside(lane[index-1]))index--;
                    Need(index>0,"entire road lane lies in transition region");
                    var atStop=lane[index];Need(Mathf.Abs(atStop.x)<=profile.width*.5f&&Mathf.Abs(atStop.y)<=profile.depth*.5f,"activation stop is outside actual owner");
                    int removed=lane.Count-index-1;lane.RemoveRange(index+1,removed);
                    stops.Add(new JObject{["head"]=head,["side"]=side,["transitionId"]=transition.Id,["to"]=transition.To,["pairedDefinitionLoaded"]=true,["reciprocalTransition"]=back,
                        ["mode"]=transition.IsEdgeStrip?"actual-client-edge-band":transition.ActivationBounds?.IsValid==true?"actual-client-activation-bounds":"actual-client-portal-radius",
                        ["stopNativePoint"]=new JArray(atStop.x,atStop.y),["actualActivationPredicate"]=Inside(atStop),["virtualTailStationsExcluded"]=removed});
                }
                finally{if(head)lane.Reverse();}
            }
            return stops;
        }
        /// <summary>Finite two-owner grounded crossing physical walks, independent of edited route rows.</summary>
        public static void CaptureGroundedBridgesRuntime(RoaLocationLoader loader,string id,string directory)
        {
            var profile=RoaSectorSurface.Find(id);if(profile==null)return;
            var bridges=(profile.bridges??Array.Empty<RoaSectorSurface.Route>()).Where(b=>RoaRoadPresentation.GroundedBridge(profile.zoneId,b.id)).ToArray();if(bridges.Length==0)return;
            Need(Application.isPlaying&&!loader.IsLoading&&loader.Current?.Id==id&&loader.CurrentTerrain.UsesPreparedSurface,"actual grounded-road runtime load required");
            var location=loader.CurrentGroundRenderer.GetComponentInParent<RoaUnityLocationScene>();var actual=new ActualSurfaces(location,profile,true);
            var report=new JObject{["schema"]="roa.actualGroundedRoadCapsuleWalk.v1",["locationId"]=id,["sourceProfileIdsAndPhysicsRetained"]=true,["layoutRevision"]=RoaRoadPresentation.Revision,
                ["supportBindings"]=actual.bindings,["dependencies"]=Dependencies(),["bridges"]=new JArray()};
            foreach(var bridge in bridges)
            {
                var row=new JObject{["bridgeId"]=bridge.id,["walks"]=new JArray()};((JArray)report["bridges"]).Add(row);
                var stations=Stations(bridge);float edge=Mathf.Max(0,bridge.halfWidth-.15f),reserve=RoaPlayerController.AuthoritativeCollisionRadius+.1f;
                foreach(float offset in new[]{-edge,0,edge})foreach(bool reverse in new[]{false,true})
                {
                    var walk=new JObject{["offset"]=offset,["reverse"]=reverse,["complete"]=false};((JArray)row["walks"]).Add(walk);GameObject go=null;
                    try
                    {
                        // A real player's body must fit inside this owner. The
                        // actual paired-boundary proof covers the shared edge;
                        // this walk covers its road floor up to one body inset.
                        var lane=stations.Select(s=>s.at+s.normal*offset).Where(q=>Mathf.Abs(q.x)<=profile.width*.5f-reserve&&Mathf.Abs(q.y)<=profile.depth*.5f-reserve).ToList();
                        Need(lane.Count>=2,"no finite native grounded road lane");if(reverse)lane.Reverse();Need(actual.Floor(lane[0],out float start,out _),"grounded road start has no actual floor");
                        go=new GameObject("Grounded road actual player capsule probe");go.transform.position=actual.frame.TransformPoint(new Vector3(lane[0].x,start+RoaGameBootstrap.PlayerHeight*.5f+.1f,lane[0].y));
                        var cc=go.AddComponent<CharacterController>();cc.height=RoaGameBootstrap.PlayerHeight;cc.center=Vector3.zero;RoaPlayerController.ConfigureAuthoritativeCollision(cc);
                        foreach(var other in Object.FindObjectsByType<CharacterController>(FindObjectsSortMode.None))if(other!=cc)Physics.IgnoreCollision(cc,other,true);Physics.SyncTransforms();int moves=0;float maxError=0;
                        foreach(var target in lane.Skip(1))
                        {
                            var native=actual.frame.InverseTransformPoint(go.transform.position);int budget=Mathf.CeilToInt(Vector2.Distance(new Vector2(native.x,native.z),target)/.12f)*3+80;
                            while(true)
                            {
                                native=actual.frame.InverseTransformPoint(go.transform.position);var at=new Vector2(native.x,native.z);if(Vector2.Distance(at,target)<=.15f)break;
                                Need(budget-->0,"grounded road capsule blocked "+native.ToString("R"));var move=Vector2.ClampMagnitude(target-at,.12f);cc.Move(actual.frame.TransformVector(new Vector3(move.x,-.12f,move.y)));moves++;
                                if(actual.HasVisualGroundCut){var step=actual.frame.InverseTransformPoint(go.transform.position);Need(actual.Floor(new Vector2(step.x,step.z),out _,out _),"grounded capsule stepped onto removed visual ground face at "+step.ToString("R"));}
                            }
                            native=actual.frame.InverseTransformPoint(go.transform.position);var reached=new Vector2(native.x,native.z);Need(actual.Floor(reached,out float floor,out _),"grounded road lost actual support");
                            float error=Mathf.Abs(native.y-cc.height*.5f-floor);maxError=Mathf.Max(maxError,error);Need(error<.3f,"grounded road feet floor mismatch");Need(actual.Water(reached)<=floor+.02f,"grounded road crossed actual water");
                        }
                        walk["complete"]=true;walk["moves"]=moves;walk["maximumFeetFloorError"]=maxError;walk["finalNativePosition"]=V(actual.frame.InverseTransformPoint(go.transform.position));walk["boundaryBodyInset"]=reserve;
                    }
                    catch(Exception error){walk["error"]=error.Message;if(go!=null)walk["failureNativePosition"]=V(actual.frame.InverseTransformPoint(go.transform.position));}
                    finally{if(go!=null)Object.DestroyImmediate(go);}
                }
                row["status"]=((JArray)row["walks"]).All(w=>w.Value<bool>("complete"))?"PASS":"FAIL";
            }
            report["status"]=((JArray)report["bridges"]).All(b=>b.Value<string>("status")=="PASS")?"PASS":"FAIL";
            report["groundCutFootprintValidation"]=actual.GroundCutFootprintValidation();
            Directory.CreateDirectory(directory);File.WriteAllText(Path.Combine(directory,id+".grounded-road-movement.json"),report.ToString());
        }
    }
}
#endif
