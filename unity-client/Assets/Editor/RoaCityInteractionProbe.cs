using System;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Kromka;
using Kromka.Authoring;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Public access through saved city geometry, including real runtime NPC bodies.</summary>
    public static class RoaCityInteractionProbe
    {
        const float Radius = RoaPlayerController.AuthoritativeCollisionRadius;
        static string Hash(byte[] b) { using (var h = SHA256.Create()) return BitConverter.ToString(h.ComputeHash(b)).Replace("-", "").ToLowerInvariant(); }
        static Vector2 Point(JToken p) => new Vector2(p.Value<float>("x"), p.Value<float>("z"));
        static void Require(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
        public static void Run() => RunCore(true);
        public static void RunForAcceptance() => RunCore(false);
        static void Bindings(JObject manifest)
        {
            foreach (var b in ((JArray)manifest["bindings"]).Concat(manifest["generator"]==null?Enumerable.Empty<JToken>():new[] { manifest["generator"] }))
                Require(Hash(File.ReadAllBytes(b.Value<string>("file"))) == b.Value<string>("sha256"), "Public access dependency changed: " + b.Value<string>("file"));
        }
        static float[] V(Vector3 v)=>new[]{v.x,v.y,v.z};
        static string SavedGeometry(RoaUnityLocationScene location)
        {
            // Include all native meshes and all authored root poses; temporary test actors are outside this hierarchy.
            var meshes = location.GetComponentsInChildren<MeshFilter>(true).Select(f => new {
                id=f.GetEntityId().ToString(), mesh=f.sharedMesh?.GetEntityId().ToString(),
                vertices=f.sharedMesh?.vertices.Select(V).ToArray(), triangles=f.sharedMesh?.triangles, normals=f.sharedMesh?.normals.Select(V).ToArray(),
                matrix=Enumerable.Range(0,16).Select(i=>f.transform.localToWorldMatrix[i]).ToArray()
            }).ToArray();
            var colliders=location.GetComponentsInChildren<MeshCollider>(true).Select(c=>new {id=c.GetEntityId().ToString(),mesh=c.sharedMesh?.GetEntityId().ToString(),vertices=c.sharedMesh?.vertices.Select(V).ToArray(),triangles=c.sharedMesh?.triangles,matrix=Enumerable.Range(0,16).Select(i=>c.transform.localToWorldMatrix[i]).ToArray()}).ToArray();
            var poses=location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true).OrderBy(m=>m.StableObjectId,StringComparer.Ordinal).Select(m=>new {id=m.StableObjectId,p=V(m.transform.position),r=new[]{m.transform.rotation.x,m.transform.rotation.y,m.transform.rotation.z,m.transform.rotation.w},s=V(m.transform.lossyScale)}).ToArray();
            return Hash(System.Text.Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(new {meshes,colliders,poses})));
        }
        static void RunCore(bool exitEditor)
        {
            string report=Environment.GetEnvironmentVariable("ROA_CITY_PUBLIC_ACCESS_REPORT");
            var results=new List<object>(); var failures=new List<object>(); var completed=new List<string>();
            string request=Environment.GetEnvironmentVariable("ROA_CITY_PUBLIC_ACCESS_INPUT"), requestSHA=null;
            JObject manifest=null;
            try
            {
                Require(!string.IsNullOrWhiteSpace(request)&&!string.IsNullOrWhiteSpace(report),"Public access request/report required");
                Require(string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ROA_SURFACE_PREVIEW_INPUT")),"Saved-only public probe rejects ROA_SURFACE_PREVIEW_INPUT: Project would regenerate terrain");
                byte[] bytes=File.ReadAllBytes(request); requestSHA=Hash(bytes); manifest=JObject.Parse(System.Text.Encoding.UTF8.GetString(bytes));
                Require(manifest.Value<string>("schema")=="roa.cityPublicAccess.v1" && manifest.Value<string>("mode")=="saved-post-bake" && manifest.Value<bool>("nativeAcceptanceReady"),"A fresh saved-post-bake manifest is required");
                Bindings(manifest);
                Require(Mathf.Abs(manifest["player"].Value<float>("radius")-Radius)<1e-6f && Mathf.Abs(manifest["player"].Value<float>("height")-RoaGameBootstrap.PlayerHeight)<1e-6f,"Player body contract changed");
                var resource=Resources.Load<TextAsset>(RoaSectorSurface.ResourceKey);
                Require(resource!=null && JObject.Parse(resource.text).Value<string>("sourceHash")==manifest["catalog"].Value<string>("sourceHash"),"Installed Resources sourceHash differs from actual final catalog");
                var cities=(JArray)manifest["cities"]; Require(cities.Count==6 && cities.Select(c=>c.Value<string>("locationId")).Distinct().Count()==6,"Six distinct cities required");
                Require(cities.Sum(c=>((JArray)c["parcelSlots"]).Count)==192 && cities.Sum(c=>((JArray)c["targets"]).Count(t=>t.Value<string>("kind")=="plot-board"))==144 && cities.Sum(c=>((JArray)c["targets"]).Count(t=>t.Value<string>("kind")=="built-owner-frontage"))==48,"Incomplete parcel coverage");
                foreach(var expected in new[]{new {kind="npc",count=40},new {kind="bank-door",count=6},new {kind="physical-gate",count=24},new {kind="principal-terminal",count=24},new {kind="spawn-origin",count=6}})
                    Require(cities.Sum(c=>((JArray)c["targets"]).Count(t=>t.Value<string>("kind")==expected.kind))==expected.count,"Incomplete public target coverage: "+expected.kind);
                Require(cities.Sum(c=>((JArray)c["actors"]).Count)==40,"Forty actual runtime bodies required");
                Require(new HashSet<string>(cities.Select(c=>c.Value<string>("locationId")),StringComparer.Ordinal).SetEquals(new[]{"settlement","caravanCamp","scrapTown","relayStation","sluiceCity","secondHaven"}),"Unexpected six-city selection");
                foreach(JObject city in cities)
                {
                    string id=city.Value<string>("locationId"); var actors=new List<GameObject>(); RoaUnityLocationScene location=null; string before=null;
                    try
                    {
                        EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.ScenePath(id)); location=Object.FindFirstObjectByType<RoaUnityLocationScene>();
                        Require(location?.GroundRenderer!=null,"Missing saved ground "+id);
                        Require(location.GroundRenderer.GetComponent<RoaSectorSurface>()!=null,"Saved RoaSectorSurface missing; generation prohibited: "+id);
                        before=SavedGeometry(location); Require(RoaSectorSurface.Project(id,location.GroundRenderer),"Saved surface Bind failed "+id);
                        Require(before==SavedGeometry(location),"Binding changed saved geometry or source poses "+id);
                        var profile=RoaSectorSurface.Find(id); Require(profile!=null,"Missing saved profile "+id);
                        foreach(JObject actor in (JArray)city["actors"])
                        {
                            var at=Point(actor["point"]); var root=new GameObject("PublicProbeRuntimeBody_"+actor.Value<string>("id")); actors.Add(root);
                            root.transform.position=new Vector3(at.x,RoaSectorSurface.GroundHeightAt(at.x,at.y),at.y);
                            root.transform.localScale=Vector3.one*actor.Value<float>("runtimeScale");
                            string model=actor.Value<string>("authoritativeRuntimeModelKey");Require(!string.IsNullOrWhiteSpace(model),"Missing actual authoritative runtime model key");
                            var body=RoaEnemies.InstallPresentationBody(root,RoaEnemies.PresentationBodyProfile(model,RoaEnemyModels.IsUnifiedHumanoid(model,"","")),out Rigidbody rb);
                            Require(body!=null && body.enabled && !body.isTrigger && body.direction==1 && rb!=null && rb.isKinematic,"Invalid actual runtime body "+actor.Value<string>("id"));
                            float scale=root.transform.lossyScale.x;
                            Require(Mathf.Abs(body.radius*scale-actor.Value<float>("expectedRadius"))<1e-5f && Mathf.Abs(body.height*scale-actor.Value<float>("expectedHeight"))<1e-5f && Mathf.Abs(body.center.y*scale-actor.Value<float>("expectedCenterY"))<1e-5f,"Measured/runtime NPC body changed "+actor.Value<string>("id"));
                        }
                        Physics.SyncTransforms();
                        var grid=new AccessGrid(profile,city.Value<float>("width"),city.Value<float>("depth"),Point(city["spawn"]));
                        int failuresBefore=failures.Count;
                        foreach(JObject target in (JArray)city["targets"])
                        {
                            string targetId=target.Value<string>("id");
                            try
                            {
                                Vector2 at=Point(target["point"]); float min=target.Value<float>("minDistance"),max=target.Value<float>("maxDistance");
                                Require(max>0 && min>=0 && max>=min,"Invalid endpoint annulus "+targetId);
                                if(target.Value<string>("kind")=="npc")Require(min>=.935f-1e-5f && max<=1.5f,"NPC endpoint may enter runtime body "+targetId);
                                List<Vector2> path;
                                if(target["crossing"] is JObject crossing)
                                {
                                    path=grid.Path(Point(crossing["approach"]),0,.03f);
                                    path.Add(Point(crossing["via"])); path.Add(Point(crossing["end"]));
                                }
                                else path=grid.Path(at,min,max);
                                Vector2 first=path[0],last=path[path.Count-1];
                                var walk=WalkRoundTrip(profile,targetId,path);
                                Vector2 reached=new Vector2(walk.outward.x,walk.outward.z),returned=new Vector2(walk.returned.x,walk.returned.z);
                                float gap=Vector2.Distance(reached,at);
                                if(target["crossing"]==null)Require(gap>=min-1e-4f && gap<=max+1e-4f,"Actual endpoint outside interaction annulus "+targetId+" gap "+gap);
                                results.Add(new {locationId=id,id=targetId,kind=target.Value<string>("kind"),status="PASS",method="same-CharacterController-grounded-round-trip",points=path.Count,walk.outwardSteps,walk.returnSteps,actualWaterChecks=true,endpoint=new{x=walk.outward.x,y=walk.outward.y,z=walk.outward.z},returned=new{x=walk.returned.x,y=walk.returned.y,z=walk.returned.z},walk.maximumFootGap,walk.maximumVerticalFootGap,supportGapMetric="capsule-to-actual-support-plane normal clearance",walk.supportSamples,walk.maximumUpwardStep,interactionGap=gap,crossing=target["crossing"],requiresServerReplay=target.Value<bool?>("requiresServerLineOfSight")??false});
                            }
                            catch(Exception error) { failures.Add(new {locationId=id,id=targetId,message=error.Message}); }
                        }
                        if(failures.Count==failuresBefore)completed.Add(id);
                    }
                    catch(Exception error) { failures.Add(new {locationId=id,message=error.Message}); }
                    finally
                    {
                        foreach(var actor in actors)Object.DestroyImmediate(actor); Physics.SyncTransforms();
                        if(before!=null && location!=null && before!=SavedGeometry(location))failures.Add(new {locationId=id,message="Probe changed saved meshes or authored source poses"});
                    }
                }
                Bindings(manifest); Require(Hash(File.ReadAllBytes(request))==requestSHA,"Public manifest changed during probe");
                Require(results.Count==cities.Sum(c=>((JArray)c["targets"]).Count) && completed.Count==6 && failures.Count==0,"Incomplete actual city public access; see report");
                Debug.Log("[CITY PUBLIC ACCESS] PASS: "+results.Count+" targets across six saved cities; UI/network and visual acceptance remain separate.");
            }
            catch(Exception error) { failures.Add(new {message=error.Message}); Debug.LogException(error); }
            finally
            {
                if(!string.IsNullOrWhiteSpace(report))File.WriteAllText(report,JsonConvert.SerializeObject(new {schema="roa.cityPublicAccessNative.v1",passed=failures.Count==0,request,requestSHA256=requestSHA,coverage=manifest?["coverage"],completed,results,failures,geometryRegenerated=false,visualAcceptance=false,networkActionsAccepted=false},Formatting.Indented)+"\n");
            }
            if(failures.Count>0) { if(exitEditor && Application.isBatchMode)EditorApplication.Exit(1);else throw new InvalidOperationException("Saved city public access failed: "+failures.Count+" defects"); }
            else if(exitEditor && Application.isBatchMode)EditorApplication.Exit(0);
        }
        public static void RunTransfersForAcceptance()
        {
            string input=Environment.GetEnvironmentVariable("ROA_CITY_PUBLIC_ACCESS_INPUT"),output=Environment.GetEnvironmentVariable("ROA_CITY_PUBLIC_ACCESS_REPORT");
            Require(!string.IsNullOrWhiteSpace(input)&&!string.IsNullOrWhiteSpace(output),"Transfer native request/report required");
            byte[] bytes=File.ReadAllBytes(input);string requestSHA=Hash(bytes);var request=JObject.Parse(System.Text.Encoding.UTF8.GetString(bytes));
            var results=new List<object>();var failures=new List<object>();
            try
            {
                Require(string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ROA_SURFACE_PREVIEW_INPUT")),"Saved transfer probe rejects geometry preview");
                Require(request.Value<string>("schema")=="roa.cityPublicTransferNativeRequest.v1","Unexpected transfer request");Bindings(request);
                var resource=Resources.Load<TextAsset>(RoaSectorSurface.ResourceKey);
                Require(resource!=null&&JObject.Parse(resource.text).Value<string>("sourceHash")==request.Value<string>("sourceHash"),"Saved transfer Resources sourceHash mismatch");
                var groups=(JArray)request["groups"];Require(groups.Count==48 && groups.Select(g=>g.Value<string>("id")).Distinct().Count()==48,"24 actual runtime transfers require both saved local legs");
                foreach(JObject group in groups)
                {
                    string id=group.Value<string>("locationId"),leg=group.Value<string>("id");var actors=new List<GameObject>();RoaUnityLocationScene location=null;string before=null;
                    try
                    {
                        EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.ScenePath(id));location=Object.FindFirstObjectByType<RoaUnityLocationScene>();
                        Require(location?.GroundRenderer!=null && location.GroundRenderer.GetComponent<RoaSectorSurface>()!=null,"Missing saved transfer surface "+id);
                        before=SavedGeometry(location);Require(RoaSectorSurface.Project(id,location.GroundRenderer),"Saved transfer Bind failed");Require(before==SavedGeometry(location),"Transfer Bind changed native mesh/source poses");
                        foreach(JObject actor in (JArray)group["bodies"])
                        {
                            string model=actor.Value<string>("model");float scale=actor.Value<float>("runtimeScale");Require(!string.IsNullOrWhiteSpace(model)&&scale>0&&!float.IsInfinity(scale),"Unknown actual runtime transfer body");
                            Vector2 at=Point(actor["point"]);var root=new GameObject("PublicProbeRuntimeBody_"+actor.Value<string>("id"));actors.Add(root);root.transform.position=new Vector3(at.x,RoaSectorSurface.GroundHeightAt(at.x,at.y),at.y);root.transform.localScale=Vector3.one*scale;
                            var body=RoaEnemies.InstallPresentationBody(root,RoaEnemies.PresentationBodyProfile(model,RoaEnemyModels.IsUnifiedHumanoid(model,"","")),out Rigidbody rb);Require(body!=null&&!body.isTrigger&&rb!=null&&rb.isKinematic,"Invalid runtime transfer body");
                        }
                        Physics.SyncTransforms();var profile=RoaSectorSurface.Find(id);Require(profile!=null,"Missing transfer profile");var from=Point(group["from"]);var to=Point(group["to"]);
                        var grid=new AccessGrid(profile,profile.width,profile.depth,from);var path=grid.Path(to,0,.03f);var walk=WalkRoundTrip(profile,leg,path);
                        results.Add(new {locationId=id,id=leg,status="PASS",method="same-CharacterController-grounded-round-trip",endpoint=new{x=walk.outward.x,y=walk.outward.y,z=walk.outward.z},returned=new{x=walk.returned.x,y=walk.returned.y,z=walk.returned.z},walk.outwardSteps,walk.returnSteps,walk.supportSamples,walk.maximumFootGap,walk.maximumVerticalFootGap,supportGapMetric="capsule-to-actual-support-plane normal clearance",walk.maximumUpwardStep});
                    }
                    catch(Exception error){failures.Add(new {locationId=id,id=leg,message=error.Message});}
                    finally{foreach(var actor in actors)Object.DestroyImmediate(actor);Physics.SyncTransforms();if(before!=null&&location!=null&&before!=SavedGeometry(location))failures.Add(new {locationId=id,id=leg,message="Transfer probe changed saved native mesh/source poses"});}
                }
                Bindings(request);Require(Hash(File.ReadAllBytes(input))==requestSHA,"Transfer request changed");Require(results.Count==48&&failures.Count==0,"Incomplete actual native runtime transfer legs");
            }
            catch(Exception error){failures.Add(new {message=error.Message});}
            File.WriteAllText(output,JsonConvert.SerializeObject(new {schema="roa.cityPublicTransferNative.v1",passed=failures.Count==0,request=input,requestSHA256=requestSHA,sourceHash=request.Value<string>("sourceHash"),results,failures,geometryRegenerated=false,continuousAdditiveSceneClaim=false},Formatting.Indented)+"\n");
            Require(failures.Count==0,"Saved native transfer legs failed: "+failures.Count);
        }
        internal sealed class WalkEvidence
        {
            public Vector3 outward,returned;
            public int outwardSteps,returnSteps,supportSamples;
            public float maximumFootGap,maximumVerticalFootGap,maximumUpwardStep;
        }
        internal static WalkEvidence WalkRoundTrip(RoaSectorSurface.Profile profile,string id,List<Vector2> path)
        {
            Require(path.Count>0,"Empty public walk "+id);
            var result=new WalkEvidence(); var first=path[0]; var walker=new GameObject("CityPublicActualController");
            walker.transform.position=new Vector3(first.x,RoaSectorSurface.GroundHeightAt(first.x,first.y)+1.05f,first.y);
            var body=walker.AddComponent<CharacterController>();body.height=RoaGameBootstrap.PlayerHeight;body.center=Vector3.zero;
            RoaPlayerController.ConfigureAuthoritativeCollision(body);
            try
            {
                Physics.SyncTransforms(); Support(body,result,id,true);
                Vector3 actualStart=walker.transform.position;
                WalkLeg(profile,id,path,body,result,false);
                result.outward=walker.transform.position;
                var reverse=path.AsEnumerable().Reverse().ToList();reverse[0]=new Vector2(result.outward.x,result.outward.z);
                // The same controller and its reached XYZ survive this turn; no ideal-ground reinitialization.
                WalkLeg(profile,id+"/return",reverse,body,result,true);
                result.returned=walker.transform.position;
                Require(Vector2.Distance(new Vector2(result.returned.x,result.returned.z),first)<=.03f,"Actual return missed origin "+id);
                Require(Mathf.Abs(result.returned.y-actualStart.y)<=.12f,"Actual return occupies another height layer "+id);
                return result;
            }
            finally {Object.DestroyImmediate(walker);}
        }
        internal static async Task<WalkEvidence> WalkRoundTripAsync(RoaSectorSurface.Profile profile,string id,List<Vector2> path)
        {
            Require(path.Count>0,"Empty public walk "+id);
            var result=new WalkEvidence();var first=path[0];var walker=new GameObject("CityPublicActualController");
            walker.transform.position=new Vector3(first.x,RoaZoneReliefProjection.GroundHeightAt(first.x,first.y)+RoaGameBootstrap.PlayerHeight*.5f,first.y);
            var body=walker.AddComponent<CharacterController>();body.height=RoaGameBootstrap.PlayerHeight;body.center=Vector3.zero;
            RoaPlayerController.ConfigureAuthoritativeCollision(body);
            // Allow the real capsule to settle onto the inclined ground instead
            // of spawning its lower hemisphere inside the uphill surface.
            walker.transform.position+=Vector3.up*(body.radius*(1f/Mathf.Cos(body.slopeLimit*Mathf.Deg2Rad)-1f)+body.skinWidth);
            try
            {
                Physics.SyncTransforms();Support(body,result,id,true);Vector3 start=body.transform.position;
                await WalkLegAsync(profile,id,path,body,result,false);result.outward=body.transform.position;
                var reverse=path.ToList();reverse.Reverse();await WalkLegAsync(profile,id+"/return",reverse,body,result,true);
                result.returned=body.transform.position;
                Require(Vector2.Distance(new Vector2(result.returned.x,result.returned.z),first)<=.03f,"Actual return missed origin "+id);
                Require(Mathf.Abs(result.returned.y-start.y)<=.12f,"Actual return occupies another height layer "+id);
                return result;
            }
            finally {Object.DestroyImmediate(walker);}
        }
        static async Task WalkLegAsync(RoaSectorSurface.Profile profile,string id,List<Vector2> path,CharacterController body,WalkEvidence result,bool returning)
        {
            Support(body,result,id);int steps=0;
            foreach(var target in path.Skip(1))
            {
                int attempts=Mathf.CeilToInt(Vector2.Distance(new Vector2(body.transform.position.x,body.transform.position.z),target)/.12f)*3+30;
                for(int k=0;k<attempts;k++)
                {
                    var delta=target-new Vector2(body.transform.position.x,body.transform.position.z);if(delta.magnitude<=.02f)break;
                    Vector3 before=body.transform.position;delta=delta.normalized*Mathf.Min(.12f,delta.magnitude);
                    body.Move(new Vector3(delta.x,-.04f,delta.y));
                    Require(profile==null||!RoaSectorSurface.IsWaterAt(profile,body.transform.position.x,body.transform.position.z,Radius),"Actual controller entered water "+id);
                    Support(body,result,id);float up=body.transform.position.y-before.y;result.maximumUpwardStep=Mathf.Max(result.maximumUpwardStep,up);
                    Require(up<=body.stepOffset+Mathf.Tan(body.slopeLimit*Mathf.Deg2Rad)*delta.magnitude+.03f,"Actual controller exceeded step/ramp rise "+id);
                    if(returning)result.returnSteps++;else result.outwardSteps++;
                    if(++steps%32==0)await Task.Delay(1); // keep Socket.IO and the live scene responsive
                }
                Require(Vector2.Distance(new Vector2(body.transform.position.x,body.transform.position.z),target)<=.03f,"Actual controller blocked "+id+" at "+body.transform.position+" toward "+target);
            }
            Support(body,result,id);
        }
        static void Support(CharacterController body,WalkEvidence result,string id,bool initial=false)
        {
            // Never accept a falling or airborne corridor. A short downward settle is bounded by the actual step offset.
            float budget=initial ? .35f : body.stepOffset+body.skinWidth+.03f,used=0;
            float slopeClearance=body.radius*(1/Mathf.Cos(body.slopeLimit*Mathf.Deg2Rad)-1);
            for(int k=0;k<20;k++)
            {
                float feet=body.bounds.min.y;
                float supportRadius=body.radius-.01f;
                var hits=Physics.SphereCastAll(new Vector3(body.transform.position.x,feet+body.radius+.15f,body.transform.position.z),supportRadius,Vector3.down,budget+slopeClearance+.3f,~0,QueryTriggerInteraction.Ignore)
                    .Where(h=>h.collider!=body && !h.collider.transform.IsChildOf(body.transform) && !h.collider.name.StartsWith("PublicProbeRuntimeBody_",StringComparison.Ordinal)
                        && Vector3.Angle(h.normal,Vector3.up)<=body.slopeLimit+.5f).OrderBy(h=>h.distance).ToArray();
                Require(hits.Length>0,"No actual native floor below controller "+id+" at "+body.transform.position);
                float verticalGap=feet-hits[0].point.y;
                // Sweep the capsule's lower hemisphere, including ramp edges.
                // A centre-only ray misses legitimate off-centre floor contact.
                float normalY=hits[0].normal.y;float gap=(hits[0].distance-.15f)*normalY-(body.radius-supportRadius);
                Require(gap>=-.08f && gap<=budget+.03f,"Actual unsupported/drop/penetration "+id+" gap "+gap+" at "+body.transform.position
                    +" feet="+feet+" radius="+body.radius+" floor="+hits[0].collider.name+" owner="+hits[0].collider.transform.root.name+" hit="+hits[0].point+" distance="+hits[0].distance+" normal="+hits[0].normal);
                Require(Vector3.Angle(hits[0].normal,Vector3.up)<=body.slopeLimit+.5f,"Native floor exceeds controller slope "+id);
                if(body.isGrounded && gap<=body.skinWidth+.045f)
                {
                    result.maximumFootGap=Mathf.Max(result.maximumFootGap,gap);result.maximumVerticalFootGap=Mathf.Max(result.maximumVerticalFootGap,verticalGap);result.supportSamples++;return;
                }
                float down=Mathf.Min(.025f,budget-used);Require(down>0,"Controller failed to ground within actual step budget "+id+" at "+body.transform.position+" floor="+hits[0].collider.name+" hit="+hits[0].point+" gap="+gap+" grounded="+body.isGrounded);
                body.Move(Vector3.down*down);used+=down;
            }
            throw new InvalidOperationException("Controller remained airborne "+id);
        }
        static void WalkLeg(RoaSectorSurface.Profile profile,string id,List<Vector2> path,CharacterController body,WalkEvidence result,bool returning)
        {
            Support(body,result,id);
            foreach(var target in path.Skip(1))
            {
                int attempts=Mathf.CeilToInt(Vector2.Distance(new Vector2(body.transform.position.x,body.transform.position.z),target)/.12f)*3+30;
                for(int k=0;k<attempts;k++)
                {
                    var at=new Vector2(body.transform.position.x,body.transform.position.z);var delta=target-at;if(delta.magnitude<=.02f)break;
                    Vector3 before=body.transform.position;delta=delta.normalized*Mathf.Min(.12f,delta.magnitude);
                    body.Move(new Vector3(delta.x,-.04f,delta.y));
                    Require(profile==null||!RoaSectorSurface.IsWaterAt(profile,body.transform.position.x,body.transform.position.z,Radius),"Actual controller entered water "+id+" at "+body.transform.position);
                    Support(body,result,id);
                    float up=body.transform.position.y-before.y;result.maximumUpwardStep=Mathf.Max(result.maximumUpwardStep,up);
                    Require(up<=body.stepOffset+Mathf.Tan(body.slopeLimit*Mathf.Deg2Rad)*delta.magnitude+.03f,"Actual controller exceeded step/ramp rise "+id);
                    if(returning)result.returnSteps++;else result.outwardSteps++;
                }
                Require(Vector2.Distance(new Vector2(body.transform.position.x,body.transform.position.z),target)<=.03f,"Actual controller blocked "+id+" at "+body.transform.position+" toward "+target);
            }
            Support(body,result,id);
        }
        internal sealed class AccessGrid
        {
            readonly RoaSectorSurface.Profile profile; readonly int nx,nz; readonly float halfX,halfZ,clearance; readonly bool[] open; readonly float[] heights; readonly int[] parent; readonly int start; readonly Vector2 spawn;
            Vector2 At(int i)=>new Vector2(i%nx-halfX,i/nx-halfZ);
            public bool Open(Vector2 p)
            {
                if(Mathf.Abs(p.x)>halfX+.001f||Mathf.Abs(p.y)>halfZ+.001f||(profile!=null&&RoaSectorSurface.IsWaterAt(profile,p.x,p.y,Radius)))return false;
                float h=RoaZoneReliefProjection.GroundHeightAt(p.x,p.y);
                float radius=Radius+clearance;
                return !Physics.CheckCapsule(new Vector3(p.x,h+radius+.08f,p.y),new Vector3(p.x,h+RoaGameBootstrap.PlayerHeight-radius,p.y),radius,~0,QueryTriggerInteraction.Ignore);
            }
            bool Segment(Vector2 a,Vector2 b)
            {
                int n=Mathf.Max(1,Mathf.CeilToInt(Vector2.Distance(a,b)/.2f)); float last=RoaZoneReliefProjection.GroundHeightAt(a.x,a.y);
                for(int k=1;k<=n;k++) { Vector2 q=Vector2.Lerp(a,b,(float)k/n); if(!Open(q))return false; float h=RoaZoneReliefProjection.GroundHeightAt(q.x,q.y); if(Mathf.Abs(h-last)>Mathf.Tan(50*Mathf.Deg2Rad)*Vector2.Distance(a,b)/n+.02f)return false; last=h; } return true;
            }
            public AccessGrid(RoaSectorSurface.Profile p,float width,float depth,Vector2 sourceSpawn,float extraClearance=0)
            {
                clearance=extraClearance;
                profile=p;halfX=width/2;halfZ=depth/2;nx=Mathf.CeilToInt(width)+1;nz=Mathf.CeilToInt(depth)+1;spawn=sourceSpawn;
                open=new bool[nx*nz]; heights=new float[open.Length]; parent=Enumerable.Repeat(-1,open.Length).ToArray();
                Require(Open(spawn),"Actual saved spawn occupied or wet "+(p?.locationId??"authored interior"));
                for(int i=0;i<open.Length;i++) { Vector2 q=At(i); open[i]=Open(q); heights[i]=RoaZoneReliefProjection.GroundHeightAt(q.x,q.y); }
                start=Enumerable.Range(0,open.Length).Where(i=>open[i] && Vector2.Distance(At(i),spawn)<=2 && Segment(spawn,At(i))).OrderBy(i=>(At(i)-spawn).sqrMagnitude).DefaultIfEmpty(-1).First();
                Require(start>=0,"No actual spawn grid connector "+(p?.locationId??"authored interior")); parent[start]=start;var queue=new Queue<int>();queue.Enqueue(start);
                while(queue.Count>0) { int i=queue.Dequeue(),x=i%nx,z=i/nx;for(int dz=-1;dz<=1;dz++)for(int dx=-1;dx<=1;dx++) { int xx=x+dx,zz=z+dz;if(dx==0&&dz==0||xx<0||zz<0||xx>=nx||zz>=nz)continue;int next=zz*nx+xx;if(!open[next]||parent[next]>=0)continue;if(dx!=0&&dz!=0&&(!open[z*nx+xx]||!open[zz*nx+x]))continue;if(Mathf.Abs(heights[next]-heights[i])>Mathf.Tan(50*Mathf.Deg2Rad)*Mathf.Sqrt(dx*dx+dz*dz))continue;parent[next]=i;queue.Enqueue(next); } }
            }
            public List<Vector2> Path(Vector2 target,float min,float max)
            {
                var candidates=new List<Vector2>();
                if(min==0)candidates.Add(target);
                foreach(float radius in new[]{Mathf.Max(min+.04f,Mathf.Min(max-.04f,1.2f)),Mathf.Max(min+.02f,max-.04f)})
                    if(radius>0&&radius<=max&&radius>=min)for(int k=0;k<24;k++)candidates.Add(target+new Vector2(Mathf.Cos(k*Mathf.PI/12),Mathf.Sin(k*Mathf.PI/12))*radius);
                foreach(int i in Enumerable.Range(0,parent.Length).Where(i=>parent[i]>=0 && Vector2.Distance(At(i),target)>=min && Vector2.Distance(At(i),target)<=max).OrderBy(i=>(At(i)-target).sqrMagnitude))candidates.Add(At(i));
                foreach(Vector2 q in candidates.Where(Open).Distinct())
                {
                    int end=Enumerable.Range(0,parent.Length).Where(i=>parent[i]>=0&&Vector2.Distance(At(i),q)<=1.5f).OrderBy(i=>(At(i)-q).sqrMagnitude).Where(i=>Segment(At(i),q)).DefaultIfEmpty(-1).First(); if(end<0)continue;
                    var path=new List<Vector2>();for(int i=end;;i=parent[i]) {path.Add(At(i));if(i==start)break;}path.Reverse();
                    if(Vector2.Distance(spawn,path[0])>1e-5f)path.Insert(0,spawn); if(Vector2.Distance(path[path.Count-1],q)>1e-5f)path.Add(q);return path;
                }
                throw new InvalidOperationException("No reachable dry public endpoint within annulus "+min+".."+max+" at "+target);
            }
        }
    }
}
