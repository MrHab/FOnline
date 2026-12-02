#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using Kromka;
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
    /// <summary>Read-only native evidence. Uses a bounded, exact profile export, never the full catalogue.</summary>
    public static class RoaRoadNetworkMovementProbe
    {
        private static readonly BindingFlags PrivateStatic = BindingFlags.Static | BindingFlags.NonPublic;
        private static readonly string[] Fleet = { "moped", "motorcycle", "pickup", "armyTruck" };
        private static string Folder => Environment.GetEnvironmentVariable("ROA_ROAD_NETWORK_PROBE_DIR") ?? "D:/FOnline-work-runtime/road-network-oct25";
        private static void Need(bool ok, string why) { if (!ok) throw new InvalidOperationException(why); }
        private static Vector2 XZ(JToken p) => new Vector2(p.Value<float>("x"), p.Value<float>("z"));
        private static string Sha(byte[] bytes) { using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant(); }
        private static List<Vector2> Controls(RoaSectorSurface.Route r) => (r.points?.Length > 1 ? r.points : new[] { r.a, r.b }).Select(p => new Vector2(p.x, p.z)).ToList();
        private static bool IsDeck(Transform t) { for(var at=t;at!=null;at=at.parent) if(at.name.StartsWith("roadOutpost_bridge_deck_",StringComparison.Ordinal)||at.name.StartsWith("BridgeDeck_",StringComparison.Ordinal)||at.name=="OutpostBridgeWalkSurface"||at.name==RoaSectorRailInfrastructure.CoverName)return true; return false; }
        private static bool IsRoadMetadata(Transform t) { for(var at=t;at!=null;at=at.parent){string n=at.name;if(n.StartsWith("roadOutpost_",StringComparison.Ordinal)){if(n.Contains("bridge_deck")||n.Contains("approach")||n.Contains("ground_wear"))return true;}else if(n.IndexOf("road",StringComparison.OrdinalIgnoreCase)>=0||n.IndexOf("deck",StringComparison.OrdinalIgnoreCase)>=0||n.IndexOf("path",StringComparison.OrdinalIgnoreCase)>=0)return true;}return false; }
        private static string Hierarchy(Transform t) {var parts=new List<string>();for(var at=t;at!=null;at=at.parent)parts.Add(at.name);parts.Reverse();return string.Join("/",parts);}

        public static void Run() => RunCore(false);
        public static void RunFleetGrounded() => RunCore(true);
        internal static void CaptureGoldenRuntime()
        {
            var field=typeof(RoaSectorSurface).GetField("_profiles",PrivateStatic);object original=field.GetValue(null);
            var reports=new JArray();GameObject painter=null;
            try
            {
                var input=JObject.Parse(File.ReadAllText(Path.Combine(Folder,"movement-profiles.json")));
                var profiles=((JArray)input["profiles"]).OfType<JObject>().Select(p=>RoaFiniteRoadFormation.DecodeProfile(p.ToString(Formatting.None))).ToDictionary(p=>p.locationId,StringComparer.Ordinal);
                field.SetValue(null,profiles);var p=profiles.Values.Single(v=>v.zoneId=="z_10_10");
                string repo=Path.GetFullPath(Path.Combine(Application.dataPath,"../..")),scenePath=KromkaLocationSceneCatalog.ScenePath(p.locationId);
                string before=AssetDatabase.GetAssetDependencyHash(scenePath).ToString();EditorSceneManager.OpenScene(scenePath);
                var location=Object.FindFirstObjectByType<RoaUnityLocationScene>();
                var text=JObject.Parse(File.ReadAllText(Path.Combine(repo,"data/zones/authored/z_10_10.json")));
                Need(text.Value<string>("sectorSurfaceVersion")==input.Value<string>("sourceHash")&&text["surfaceSource"]?["goldenRoadNavigation"]?.Value<bool>("nativeAccepted")==true,"Golden road publication is not accepted");
                painter=new GameObject("GoldenRuntimeRoadPainter");painter.AddComponent<RoaLocalTerrain>().InitializeAuthoredSurface(text.ToObject<LocationDefinition>(),null,location.GroundRenderer);
                Need(location.GroundRenderer.GetComponent<RoaZoneReliefProjection>()!=null,"Missing normal Golden runtime relief");
                var route=p.roads.Single(r=>r.id.StartsWith("golden_aux_poi_s22__",StringComparison.Ordinal));
                Capture(location,Controls(route),p,repo,reports,true);
                Need(before==AssetDatabase.GetAssetDependencyHash(scenePath).ToString(),"Runtime capture changed Golden authoring scene");
                File.WriteAllText(Path.Combine(Folder,"golden-runtime-captures.json"),reports.ToString(Formatting.Indented));
                Debug.Log("[GOLDEN ROAD VISUAL] PASS normal runtime projection and road paint; desktop and mobile ground shader");
            }
            finally{if(painter!=null)Object.DestroyImmediate(painter);field.SetValue(null,original);}
        }
        public static void RunGoldenCandidates()
        {
            var results=new JArray();var adjacent=new JArray();var auxiliary=new JArray();string error=null;bool prepared=false;var field=typeof(RoaSectorSurface).GetField("_profiles",PrivateStatic);object original=field?.GetValue(null);
            string candidatePath=Path.Combine(Folder,"golden-road-candidates.json"),definitionPath=Path.GetFullPath(Path.Combine(Application.dataPath,"../../data/zones/authored/z_10_10.json"));
            string candidateDefinition=Path.Combine(Folder,"candidate-golden-definition.json"),reliefPath=Path.Combine(Application.dataPath,"Resources/RealmOfAshes/GlobalMapRelief.asset");
            string candidateSHA=null,candidateDefinitionSHA=null,sourceSHA=null,reliefSHA=null,currentSceneSHA=null,previousReportSHA=null;int reusedRoutes=0,replayedRoutes=0;
            try
            {
                Need(!EditorApplication.isPlaying&&field!=null,"Exit Play before Golden candidates replay");
                candidateSHA=Sha(File.ReadAllBytes(candidatePath));candidateDefinitionSHA=Sha(File.ReadAllBytes(candidateDefinition));sourceSHA=Sha(File.ReadAllBytes(definitionPath));
                reliefSHA=Sha(File.ReadAllBytes(reliefPath));var candidates=JObject.Parse(File.ReadAllText(candidatePath));
                Need(candidates.Value<string>("schema")=="roa.goldenRoadAdapterCandidates.v1","Unknown candidate schema");
                var input=JObject.Parse(File.ReadAllText(Path.Combine(Folder,"movement-profiles.json")));
                var profiles=((JArray)input["profiles"]).OfType<JObject>().Select(p=>RoaFiniteRoadFormation.DecodeProfile(p.ToString(Formatting.None))).ToDictionary(p=>p.locationId,StringComparer.Ordinal);
                field.SetValue(null,profiles);var p=profiles.Values.Single(v=>v.zoneId=="z_10_10");
                string scenePath=KromkaLocationSceneCatalog.ScenePath(p.locationId),sceneSHA=AssetDatabase.GetAssetDependencyHash(scenePath).ToString();
                currentSceneSHA=sceneSHA;
                string previousPath=Path.Combine(Folder,"golden-candidates-native-report.json"),packetPath=Path.Combine(Folder,"golden-native-ground.json");
                JObject previous=null,packet=null;
                if(File.Exists(previousPath)){previousReportSHA=Sha(File.ReadAllBytes(previousPath));previous=JObject.Parse(File.ReadAllText(previousPath));}
                if(File.Exists(packetPath))packet=ReadGroundProvenance(packetPath);
                bool reusableSource=previous!=null&&packet!=null&&previous.Value<string>("schema")=="roa.goldenRoadCandidatesNative.v1"&&previous.Value<bool>("nativeRuntimePrepared")&&packet.Value<bool>("nativeRuntimePrepared")
                    &&(previous["failure"]==null||previous["failure"].Type==JTokenType.Null)&&previous.Value<string>("oldDefinitionFileSHA256")==sourceSHA&&packet.Value<string>("oldDefinitionFileSHA256")==sourceSHA
                    &&previous.Value<string>("canonicalReliefAssetSHA256")==reliefSHA&&packet.Value<string>("canonicalReliefAssetSHA256")==reliefSHA&&packet.Value<string>("sourceSceneDependencyHash")==sceneSHA
                    &&(previous["sourceSceneDependencyHash"]==null||previous.Value<string>("sourceSceneDependencyHash")==sceneSHA);
                var priorRows=previous==null?Array.Empty<JObject>():new[]{"routes","auxiliaryRoutes","changedAdjacentLinks"}.SelectMany(key=>(previous[key] as JArray??new JArray()).OfType<JObject>()).ToArray();
                EditorSceneManager.OpenScene(scenePath);var location=Object.FindFirstObjectByType<RoaUnityLocationScene>();Need(location?.GroundRenderer!=null,"Missing saved Golden ground");
                RoaZoneReliefProjection.Project(location.GroundRenderer,p.width,p.depth);prepared=location.GroundRenderer.GetComponent<RoaZoneReliefProjection>()!=null&&RoaZoneReliefProjection.LegacyActive;
                Need(prepared,"Normal Golden runtime projection failed");var native=new NativeGround(location,true);
                ExportGoldenGround(location,sceneSHA,reliefSHA,sourceSHA,candidates.Value<string>("definitionSHA256"));
                var routes=((JArray)candidates["routes"]).OfType<JObject>().Where(r=>r.Value<string>("transport")=="pedestrian"&&r["points"] is JArray).ToArray();
                Need(routes.Length==4&&routes.Select(r=>r.Value<string>("side")).Distinct().Count()==4,"Four exact pedestrian candidates required");
                JObject Replay(List<Vector2> path,string id,float radius)
                {
                    if(reusableSource)
                    {
                        var matches=priorRows.Where(r=>r.Value<string>("id")==id&&r.Value<bool>("nativeAccepted")&&r.Value<bool>("nativeRuntimePrepared")&&r.Value<float?>("radius")==radius&&r["points"] is JArray oldPoints&&oldPoints.Count==path.Count
                            &&oldPoints.Select(XZ).Select((point,i)=>point.x==path[i].x&&point.y==path[i].y).All(equal=>equal)
                            &&r["wholeWidthSurvey"]?.Value<bool>("centerAndBothFullWidthEdgesDry")==true&&r["movement"] is JArray movement&&movement.Count==2&&movement.OfType<JObject>().All(m=>m.Value<bool>("completed")&&m.Value<bool>("nativeSpawn"))&&movement.OfType<JObject>().Select(m=>m.Value<bool>("reverse")).Distinct().Count()==2).ToArray();
                        Need(matches.Length<=1,"Ambiguous prior route evidence "+id);
                        if(matches.Length==1)
                        {
                            var reused=(JObject)matches[0].DeepClone();reused["reusedEvidence"]=true;reused["oldCandidateFileSHA256"]=previous.Value<string>("candidateFileSHA256");reused["candidateFileSHA256"]=candidateSHA;
                            reused["previousEvidenceFileSHA256"]=previousReportSHA;reused["sourceSceneDependencyHash"]=sceneSHA;reused["oldDefinitionFileSHA256"]=sourceSHA;reused["canonicalReliefAssetSHA256"]=reliefSHA;reusedRoutes++;
                            return reused;
                        }
                    }
                    replayedRoutes++;
                    var row=new JObject{["id"]=id,["points"]=Points(path),["radius"]=radius,["nativeRuntimePrepared"]=true,["reusedEvidence"]=false,["candidateFileSHA256"]=candidateSHA,["sourceSceneDependencyHash"]=sceneSHA,["oldDefinitionFileSHA256"]=sourceSHA,["canonicalReliefAssetSHA256"]=reliefSHA};
                    try
                    {
                        var road=new RoaSectorSurface.Route{id=id,type="track",halfWidth=radius,a=new RoaSectorSurface.Point{x=path[0].x,z=path[0].y},b=new RoaSectorSurface.Point{x=path[path.Count-1].x,z=path[path.Count-1].y},points=path.Select(v=>new RoaSectorSurface.Point{x=v.x,z=v.y}).ToArray()};
                        row["wholeWidthSurvey"]=Survey(native,road,p.zoneId);
                        var movements=new JArray();foreach(bool reverse in new[]{false,true})
                        {
                            var way=reverse?path.AsEnumerable().Reverse().ToList():path;
                            try{var run=WalkCandidate(way,native);run["reverse"]=reverse;movements.Add(run);}catch(Exception failure){movements.Add(new JObject{["reverse"]=reverse,["completed"]=false,["message"]=failure.ToString()});}
                        }
                        row["movement"]=movements;row["nativeAccepted"]=movements.Count==2&&movements.OfType<JObject>().All(r=>r.Value<bool>("completed"));
                    }
                    catch(Exception failure){row["nativeAccepted"]=false;row["message"]=failure.ToString();}
                    return row;
                }
                foreach(var route in routes){string side=route.Value<string>("side");results.Add(Replay(((JArray)route["points"]).Select(XZ).ToList(),"golden_network_"+side,route.Value<float>("radius")));}
                foreach(JObject route in candidates["auxiliaryRoutes"] as JArray??new JArray())
                {
                    string from=route.Value<string>("from"),to=route.Value<string>("to"),id=route.Value<string>("id")??"golden_aux_"+from+"__"+to;
                    JObject row=route["points"] is JArray points?Replay(points.Select(XZ).ToList(),id,route.Value<float?>("radius")??.48f):new JObject{["id"]=id,["nativeAccepted"]=false,["message"]="No candidate polyline: "+route.Value<string>("failure")};
                    row["from"]=from;row["to"]=to;auxiliary.Add(row);
                }
                var oldDefinition=JObject.Parse(File.ReadAllText(definitionPath));var updatedDefinition=JObject.Parse(File.ReadAllText(candidateDefinition));
                var oldNodes=((JArray)oldDefinition["zone"]["nav"]["nodes"]).OfType<JObject>().ToDictionary(n=>n.Value<string>("id"));
                var newNodes=((JArray)updatedDefinition["zone"]["nav"]["nodes"]).OfType<JObject>().ToDictionary(n=>n.Value<string>("id"));
                Vector2 Coordinate(JObject n)=>n["x"]!=null&&n["z"]!=null?new Vector2(n.Value<float>("x"),n.Value<float>("z")):new Vector2(2*(n.Value<float>("tx")+.5f)-p.width*.5f,2*(n.Value<float>("tz")+.5f)-p.depth*.5f);
                var changed=new HashSet<string>(oldNodes.Keys.Where(id=>newNodes.ContainsKey(id)&&Vector2.Distance(Coordinate(oldNodes[id]),Coordinate(newNodes[id]))>.001f));
                string Key(JArray l)=>string.CompareOrdinal(l[0].Value<string>(),l[1].Value<string>())<0?l[0]+"|"+l[1]:l[1]+"|"+l[0];
                var retained=new HashSet<string>(((JArray)updatedDefinition["zone"]["nav"]["links"]).OfType<JArray>().Select(Key));
                foreach(JArray link in (JArray)oldDefinition["zone"]["nav"]["links"])
                {
                    string a=link[0].Value<string>(),b=link[1].Value<string>();if(!retained.Contains(Key(link)))continue;
                    var row=Replay(new List<Vector2>{Coordinate(newNodes[a]),Coordinate(newNodes[b])},"retained_"+a+"__"+b,.48f);row["navIds"]=link.DeepClone();adjacent.Add(row);
                }
                Need(sceneSHA==AssetDatabase.GetAssetDependencyHash(scenePath).ToString(),"Source Golden scene changed during candidate replay");
                Need(candidateSHA==Sha(File.ReadAllBytes(candidatePath))&&candidateDefinitionSHA==Sha(File.ReadAllBytes(candidateDefinition))&&sourceSHA==Sha(File.ReadAllBytes(definitionPath))&&reliefSHA==Sha(File.ReadAllBytes(reliefPath)),"Candidate inputs changed during replay");
            }
            catch(Exception e){error=e.ToString();Debug.LogException(e);}
            finally
            {
                field?.SetValue(null,original);bool accepted=error==null&&results.Count==4&&results.OfType<JObject>().All(r=>r.Value<bool>("nativeAccepted"))&&adjacent.OfType<JObject>().All(r=>r.Value<bool>("nativeAccepted"))&&auxiliary.OfType<JObject>().All(r=>r.Value<bool>("nativeAccepted"));
                File.WriteAllText(Path.Combine(Folder,"golden-candidates-native-report.json"),new JObject{["schema"]="roa.goldenRoadCandidatesNative.v1",["nativeAccepted"]=accepted,["failure"]=error,["candidateFileSHA256"]=candidateSHA,["candidateDefinitionFileSHA256"]=candidateDefinitionSHA,["oldDefinitionFileSHA256"]=sourceSHA,["canonicalReliefAssetSHA256"]=reliefSHA,["sourceSceneDependencyHash"]=currentSceneSHA,["nativeGroundFileSHA256"]=File.Exists(Path.Combine(Folder,"golden-native-ground.json"))?Sha(File.ReadAllBytes(Path.Combine(Folder,"golden-native-ground.json"))):null,["previousEvidenceFileSHA256"]=previousReportSHA,["reusedRoutes"]=reusedRoutes,["replayedRoutes"]=replayedRoutes,["routes"]=results,["auxiliaryRoutes"]=auxiliary,["changedAdjacentLinks"]=adjacent,["nativeRuntimePrepared"]=prepared,["authoringTerrainRegenerated"]=false,["scenesSaved"]=false,["physicsOverrides"]=false,["vehicleAcceptanceClaimed"]=false}.ToString(Formatting.Indented)+"\n");
                Debug.Log("[GOLDEN ROAD CANDIDATES] "+(accepted?"PASS":"FAIL")+" roads="+results.Count+" adjacent="+adjacent.Count+" reused="+reusedRoutes+" replayed="+replayedRoutes);
                if(Application.isBatchMode)EditorApplication.Exit(accepted?0:1);
            }
        }
        private static JObject ReadGroundProvenance(string path)
        {
            var header=new JObject();var fields=new HashSet<string>{"schema","nativeRuntimePrepared","sourceSceneDependencyHash","canonicalReliefAssetSHA256","oldDefinitionFileSHA256"};
            using(var text=File.OpenText(path))using(var reader=new JsonTextReader(text))
                while(reader.Read())if(reader.TokenType==JsonToken.PropertyName&&reader.Depth==1)
                {
                    string name=(string)reader.Value;if(name=="vertices")break;Need(reader.Read(),"Truncated native ground provenance");
                    if(fields.Contains(name))header[name]=JToken.ReadFrom(reader);else reader.Skip();
                }
            Need(header.Value<string>("schema")=="roa.goldenNativeRuntimeGround.v1","Unexpected native ground provenance schema");return header;
        }
        private static void ExportGoldenGround(RoaUnityLocationScene location,string sceneSHA,string reliefSHA,string definitionSHA,string definitionCanonicalSHA)
        {
            var vertices=new List<Vector3>();var indices=new List<int>();var surfaces=new JArray();
            var ground=location.GroundRenderer.GetComponent<MeshCollider>();Need(ground!=null&&ground.enabled&&ground.sharedMesh!=null,"Runtime Golden ground collider missing");
            var colliders=new[]{ground}.Concat(location.GetComponentsInChildren<MeshCollider>(true).Where(c=>c!=ground&&c.enabled&&!c.isTrigger&&c.gameObject.activeInHierarchy&&c.sharedMesh!=null&&IsDeck(c.transform))).Distinct().ToArray();
            foreach(var collider in colliders)
            {
                Mesh mesh=collider.sharedMesh;Need(mesh.isReadable,"Unreadable runtime support "+collider.name);int offset=vertices.Count,first=indices.Count;
                vertices.AddRange(mesh.vertices.Select(v=>location.transform.InverseTransformPoint(collider.transform.TransformPoint(v))));indices.AddRange(mesh.triangles.Select(i=>i+offset));
                surfaces.Add(new JObject{["name"]=collider.name,["path"]=Hierarchy(collider.transform),["vertexStart"]=offset,["vertexCount"]=mesh.vertexCount,["indexStart"]=first,["indexCount"]=mesh.triangles.Length});
            }
            File.WriteAllText(Path.Combine(Folder,"golden-native-ground.json"),new JObject{["schema"]="roa.goldenNativeRuntimeGround.v1",["zoneId"]="z_10_10",["nativeRuntimePrepared"]=true,["sourceSceneDependencyHash"]=sceneSHA,["canonicalReliefAssetSHA256"]=reliefSHA,["oldDefinitionFileSHA256"]=definitionSHA,["oldDefinitionCanonicalSHA256"]=definitionCanonicalSHA,["surfaces"]=surfaces,["vertices"]=new JArray(vertices.Select(v=>new JArray(v.x,v.y,v.z))),["indices"]=new JArray(indices),["scenesSaved"]=false}.ToString(Formatting.None)+"\n");
        }
        private static JObject WalkCandidate(List<Vector2> path,NativeGround native)
        {
            var walker=new GameObject("GroundedGoldenRoadCandidate");int frames=0,groundedFrames=0;float minFeet=float.PositiveInfinity,maxFeet=float.NegativeInfinity;
            try
            {
                var controller=walker.AddComponent<CharacterController>();controller.height=RoaGameBootstrap.PlayerHeight;controller.center=Vector3.zero;RoaPlayerController.ConfigureAuthoritativeCollision(controller);
                walker.transform.position=native.Location.transform.TransformPoint(new Vector3(path[0].x,native.Height(path[0])+controller.height*.5f+.1f,path[0].y));Physics.SyncTransforms();
                float Gravity()=>controller.isGrounded?-.05f:-9.81f/60f;
                for(int settle=0;settle<20;settle++)controller.Move(Vector3.up*Gravity());
                void Support()
                {
                    Vector3 local=native.Location.transform.InverseTransformPoint(walker.transform.position);float h=native.Height(new Vector2(local.x,local.z));
                    float surface=native.Location.transform.TransformPoint(new Vector3(local.x,h,local.z)).y,feet=walker.transform.position.y-controller.height*.5f,delta=feet-surface;
                    minFeet=Mathf.Min(minFeet,delta);maxFeet=Mathf.Max(maxFeet,delta);frames++;if(controller.isGrounded)groundedFrames++;
                    Need(Mathf.Abs(delta)<=.25f,"Candidate capsule lost native support: position="+walker.transform.position+" feetDelta="+delta);
                    Need(!native.Wet(new Vector2(local.x,local.z),h),"Candidate walking capsule entered water");
                }
                Support();
                foreach(var station in Dense(path,.1f))
                {
                    Vector3 target=native.Location.transform.TransformPoint(new Vector3(station.point.x,native.Height(station.point)+controller.height*.5f,station.point.y));
                    for(int attempt=0;attempt<8;attempt++)
                    {Vector3 delta=target-walker.transform.position;delta.y=0;if(delta.magnitude<=.06f)break;controller.Move(Vector3.ClampMagnitude(delta,.1f)+Vector3.up*Gravity());Support();}
                    Vector3 remainder=target-walker.transform.position;remainder.y=0;
                    string Contacts()=>string.Join("; ",Physics.OverlapCapsule(walker.transform.position+Vector3.up*(controller.height*.5f-controller.radius),walker.transform.position-Vector3.up*(controller.height*.5f-controller.radius),controller.radius+.12f,Physics.DefaultRaycastLayers,QueryTriggerInteraction.Ignore).Where(c=>c!=controller).Select(c=>Hierarchy(c.transform)));
                    Need(remainder.magnitude<=.2f,"Candidate capsule blocked at requested="+station.point+" actual="+walker.transform.position+" contacts="+Contacts());
                }
                return new JObject{["completed"]=true,["frames"]=frames,["groundedFrames"]=groundedFrames,["minFeetMinusNativeSupport"]=minFeet,["maxFeetMinusNativeSupport"]=maxFeet,["nativeSpawn"]=true,["gravity"]="same ReadInputAndMove grounded/60Hz air displacement",["physicsOverrides"]=false};
            }
            finally{Object.DestroyImmediate(walker);}
        }
        public static void RunGoldenRuntime()
        {
            var reports=new JArray();string error=null;var field=typeof(RoaSectorSurface).GetField("_profiles",PrivateStatic);object original=field?.GetValue(null);
            try
            {
                Need(!EditorApplication.isPlaying&&field!=null,"Exit Play before the runtime Golden road replay");
                var input=JObject.Parse(File.ReadAllText(Path.Combine(Folder,"movement-profiles.json")));
                var profiles=((JArray)input["profiles"]).OfType<JObject>().Select(p=>RoaFiniteRoadFormation.DecodeProfile(p.ToString(Formatting.None))).ToDictionary(p=>p.locationId,StringComparer.Ordinal);
                field.SetValue(null,profiles);AuditGolden(profiles,Path.GetFullPath(Path.Combine(Application.dataPath,"../..")),reports,true);
            }
            catch(Exception e){error=e.ToString();Debug.LogException(e);}
            finally
            {
                field?.SetValue(null,original);File.WriteAllText(Path.Combine(Folder,"golden-runtime-report.json"),new JObject{["schema"]="roa.goldenRoadRuntimeEvidence.v1",["completed"]=error==null,["failure"]=error,["legacyAdapterDiagnostics"]=reports,["nativeRuntimePrepared"]=true,["authoringTerrainRegenerated"]=false,["scenesSaved"]=false,["physicsOverrides"]=false}.ToString(Formatting.Indented)+"\n");
            }
            if(Application.isBatchMode)EditorApplication.Exit(error==null?0:1);
        }
        private static void RunCore(bool fleetOnly)
        {
            var completed = new JArray(); var failures = new JArray(); var surveys = new JArray(); var captures = new JArray(); var legacy = new JArray();
            string output = Path.Combine(Folder, fleetOnly ? "fleet-grounded-report.json" : "movement-report.json"), sourceHash = null;
            var cache = typeof(RoaSectorSurface).GetField("_profiles", PrivateStatic);
            object original = cache?.GetValue(null);
            bool passed = false;
            try
            {
                Need(!EditorApplication.isPlaying, "Exit Play before native road replay");
                Need(cache != null, "Editor catalogue cache unavailable");
                string inputPath = Path.Combine(Folder, "movement-profiles.json");
                JObject input = JObject.Parse(File.ReadAllText(inputPath));
                sourceHash = input.Value<string>("sourceHash"); Need(!string.IsNullOrEmpty(sourceHash), "Missing source epoch");
                var rawProfiles = ((JArray)input["profiles"]).OfType<JObject>().ToDictionary(p => p.Value<string>("zoneId"));
                var profiles = rawProfiles.Values.Select(p => RoaFiniteRoadFormation.DecodeProfile(p.ToString(Formatting.None))).ToDictionary(p => p.locationId, StringComparer.Ordinal);
                // Suppress only the unrelated global JSON decode in OnEnable. All physics and geometry remain original.
                cache.SetValue(null, profiles);
                string repo = Path.GetFullPath(Path.Combine(Application.dataPath, "../.."));
                var plan = JObject.Parse(File.ReadAllText(Path.Combine(repo, "data/kromka/world-road-network-plan.json")));
                var vehicles = ((JArray)JObject.Parse(File.ReadAllText(Path.Combine(repo, "data/kromka/vehicles.json")))["vehicles"]).OfType<JObject>().ToArray();
                foreach (JObject link in (JArray)plan["connect"])
                {
                    string zone = link.Value<string>("zoneId"), routeId = link["route"].Value<string>("id");
                    var p = profiles.Values.Single(v => v.zoneId == zone);
                    string definitionPath = Path.Combine(repo, p.locationId == p.zoneId ? "data/zones/authored/" + p.zoneId + ".json" : "data/locations/" + p.locationId + ".json");
                    Need(JObject.Parse(File.ReadAllText(definitionPath)).Value<string>("sectorSurfaceVersion") == sourceHash, "Movement input is not the installed definition epoch " + zone);
                    var route = p.roads.Single(r => r.id == routeId);
                    Need(JToken.DeepEquals(JToken.FromObject(Controls(route).Select(v => new { x = v.x, z = v.y })),
                        JToken.FromObject(((JArray)link["route"]["points"]).Select(v => new { x = v.Value<float>("x"), z = v.Value<float>("z") }))), "Published connection differs " + routeId);
                    string scenePath = KromkaLocationSceneCatalog.ScenePath(p.locationId);
                    string before = AssetDatabase.GetAssetDependencyHash(scenePath).ToString();
                    EditorSceneManager.OpenScene(scenePath);
                    var location = Object.FindFirstObjectByType<RoaUnityLocationScene>(); Need(location?.GroundRenderer != null, "Missing saved ground " + zone);
                    var supportCollider = location.GroundRenderer.GetComponent<MeshCollider>();
                    Need(supportCollider != null && supportCollider.enabled && !supportCollider.isTrigger && supportCollider.sharedMesh != null && AssetDatabase.Contains(supportCollider.sharedMesh), "Missing enabled saved collision ground " + zone);
                    var native = new NativeGround(location);
                    if(!fleetOnly){var survey = Survey(native, route, zone); survey["sourceDependencyHash"] = before; surveys.Add(survey);}
                    var anchors = ((JArray)link["anchors"]).OfType<JObject>().Select(a => p.roads.Single(r => r.id == a.Value<string>("roadId"))).ToArray();
                    var paths = JunctionPaths(Controls(anchors[0]), Controls(route), Controls(anchors[1]));
                    if (link.Value<string>("transport") == "vehicle") Need(paths.Count == 4, "Both approach directions at both vehicle junctions are mandatory");
                    int branch = 0;
                    foreach (var joined in paths)
                    {
                        if(fleetOnly&&link.Value<string>("transport")!="vehicle")break;
                        foreach (bool reverse in new[] { false, true })
                        {
                            var path = reverse ? joined.AsEnumerable().Reverse().ToList() : joined;
                            if (link.Value<string>("transport") == "vehicle")
                            {
                                foreach (string item in Fleet)
                                {
                                    string context = zone + "/" + routeId + "/branch" + branch + "/" + item + (reverse ? "/reverse" : "/forward");
                                    try
                                    {
                                        Physics.SyncTransforms();
                                        var vehicle = vehicles.Single(v => v.Value<string>("itemId") == item);
                                        var evidence=DriveGrounded(p,routeId,path,vehicle,native);
                                        completed.Add(new JObject { ["context"] = context, ["nativeGroundedReplay"] = evidence, ["originalHullResolver"] = true, ["originalGuardHullTurn"] = true, ["requestedParentScopeMetres"] = 20, ["points"] = Points(path) });
                                    }
                                    catch (Exception e) { failures.Add(new JObject { ["context"] = context, ["message"] = (e is TargetInvocationException ? e.InnerException : e).ToString() }); }
                                }
                            }
                            else
                            {
                                string context = zone + "/" + routeId + "/branch" + branch + (reverse ? "/reverse" : "/forward");
                                try { Walk(path, native); completed.Add(new JObject { ["context"] = context, ["actualCharacterController"] = true, ["points"] = Points(path) }); }
                                catch (Exception e) { failures.Add(new JObject { ["context"] = context, ["message"] = e.ToString() }); }
                            }
                        }
                        branch++;
                    }
                    Capture(location, Controls(route), p, repo, captures);
                    Need(before == AssetDatabase.GetAssetDependencyHash(scenePath).ToString(), "Scene changed during read-only replay " + zone);
                    EditorUtility.UnloadUnusedAssetsImmediate(); GC.Collect();
                }
                if(!fleetOnly)AuditGolden(profiles, repo, legacy);
                Need(failures.Count == 0, "Native movement failures: " + failures.Count);
                if(fleetOnly)Need(completed.Count==32,"Exactly32 grounded fleet replays required");else Need(surveys.Count == 2, "Both authored connection strips required");
                passed = true;
            }
            catch (Exception e) { failures.Add(new JObject { ["context"] = "probe", ["message"] = e.ToString() }); Debug.LogException(e); }
            finally
            {
                cache?.SetValue(null, original);
                Directory.CreateDirectory(Folder);
                File.WriteAllText(output, new JObject { ["schema"] = "roa.roadNetworkNativeMovement.v1", ["passed"] = passed, ["sourceHash"] = sourceHash,
                    ["completed"] = completed, ["failures"] = failures, ["stripSurveys"] = surveys, ["legacyAdapterDiagnostics"] = legacy, ["captures"] = captures,
                    ["physicsOverrides"] = false, ["scenesSaved"] = false, ["terrainRegenerated"] = false,
                    ["previousAirborneFleetReplaysRejected"]=true,["passingFootReplaysRepeated"]=!fleetOnly,
                    ["wholeWorldVehicleAcceptanceClaimed"] = false }.ToString(Formatting.Indented) + "\n");
            }
            Debug.Log("[ROAD NETWORK NATIVE] " + (passed ? "PASS" : "FAIL") + " completed=" + completed.Count + " failures=" + failures.Count + " report=" + output);
            if (Application.isBatchMode) EditorApplication.Exit(passed ? 0 : 1);
        }

        // Same original resolver and guarded turn as Drive, but with a native spawn and
        // support assertions on every displacement. No controller parameters/colliders are overridden.
        private static JObject DriveGrounded(RoaSectorSurface.Profile p,string id,List<Vector2> points,JObject vehicle,NativeGround native)
        {
            const BindingFlags instance=BindingFlags.Instance|BindingFlags.NonPublic;
            var type=typeof(RoaPlayerController);var awake=type.GetMethod("Awake",instance);var resolve=type.GetMethod("ResolveHullMotion",instance);var penetration=type.GetMethod("HullPenetration",instance);
            var turn=typeof(RoaSectorVehicleProbe).GetMethod("ApplyOriginalGuardedTurn",PrivateStatic);
            Need(awake!=null&&resolve!=null&&penetration!=null&&turn!=null,"Original grounded movement methods unavailable");
            var walker=new GameObject("ActualGroundedRoadFleetReplay");int frames=0,turns=0;float minFeet=float.PositiveInfinity,maxFeet=float.NegativeInfinity,maxPenetration=0;
            try
            {
                var hull=RoaVehicleCatalog.Hull.Parse((JObject)vehicle["hull"]);Vector2 direction=(points[1]-points[0]).normalized;
                Vector2 first=points[0]+new Vector2(-direction.y,direction.x)*hull.OffsetX;
                walker.transform.position=native.Location.transform.TransformPoint(new Vector3(first.x,native.Height(first)+RoaGameBootstrap.PlayerHeight*.5f+.1f,first.y));
                walker.transform.rotation=Quaternion.LookRotation(new Vector3(direction.x,0,direction.y));
                var body=walker.AddComponent<CharacterController>();body.height=RoaGameBootstrap.PlayerHeight;body.center=Vector3.zero;
                var player=walker.AddComponent<RoaPlayerController>();awake.Invoke(player,null);
                player.ApplyVehicleState(new JObject{["itemId"]=vehicle["itemId"],["speed"]=vehicle["tiers"][0]["speed"],["hull"]=vehicle["hull"].DeepClone(),["turnStillDeg"]=vehicle["turnStillDeg"]?.DeepClone(),["turnFullDeg"]=vehicle["turnFullDeg"]?.DeepClone()});
                void AssertSupport(string phase)
                {
                    Physics.SyncTransforms();Vector3 local=native.Location.transform.InverseTransformPoint(walker.transform.position);
                    float saved=native.Height(new Vector2(local.x,local.z));float feet=walker.transform.position.y-body.height*.5f;
                    float actual=native.Location.transform.TransformPoint(new Vector3(local.x,saved,local.z)).y;float delta=feet-actual;
                    minFeet=Mathf.Min(minFeet,delta);maxFeet=Mathf.Max(maxFeet,delta);
                    Need(Mathf.Abs(delta)<=.25f,"Fleet is not on native ground "+phase+" at "+walker.transform.position+" feetDelta="+delta);
                    Need(body.isGrounded,"Fleet capsule has no grounded contact "+phase+" at "+walker.transform.position+" feetDelta="+delta);
                    bool support=Physics.RaycastAll(new Vector3(walker.transform.position.x,feet+.25f,walker.transform.position.z),Vector3.down,.5f,Physics.DefaultRaycastLayers,QueryTriggerInteraction.Ignore)
                        .Any(h=>h.collider!=body&&h.collider.transform!=walker.transform&&!h.collider.transform.IsChildOf(walker.transform)&&h.normal.y>=.6f&&Mathf.Abs(h.point.y-feet)<=.25f);
                    Need(support,"No actual collision support under fleet "+phase);
                    var args=new object[]{walker.transform.position,walker.transform.rotation,Vector3.zero};float depth=(float)penetration.Invoke(player,args);maxPenetration=Mathf.Max(maxPenetration,depth);
                    Need(depth<=.08f,"Actual grounded hull penetration "+phase+": "+depth);
                    frames++;
                }
                for(int settle=0;settle<20;settle++){var motion=(Vector3)resolve.Invoke(player,new object[]{Vector3.zero,Vector3.zero});motion.y=body.isGrounded?-.05f:-9.81f/60f;body.Move(motion);}
                AssertSupport("spawn-settled");
                for(int i=1;i<points.Count;i++)
                {
                    direction=(points[i]-points[i-1]).normalized;Vector2 target=points[i]+new Vector2(-direction.y,direction.x)*hull.OffsetX;
                    Need((bool)turn.Invoke(null,new object[]{p,id,player,walker,body,direction,false}),"Original turn did not finish");turns++;AssertSupport("after-original-guarded-turn");
                    int attempts=Mathf.CeilToInt(Vector2.Distance(new Vector2(walker.transform.position.x,walker.transform.position.z),target)/.12f)*3+30;
                    for(int j=0;j<attempts;j++)
                    {
                        Vector2 delta=target-new Vector2(walker.transform.position.x,walker.transform.position.z);if(delta.magnitude<.08f)break;
                        delta=delta.normalized*Mathf.Min(.12f,delta.magnitude);var motion=(Vector3)resolve.Invoke(player,new object[]{new Vector3(delta.x,0,delta.y),Vector3.zero});motion.y=body.isGrounded?-.05f:-9.81f/60f;body.Move(motion);AssertSupport("motion-frame");
                    }
                    Need(Vector2.Distance(new Vector2(walker.transform.position.x,walker.transform.position.z),target)<=.55f,"Actual grounded fleet blocked: "+walker.transform.position+" target="+target);
                }
                return new JObject{["framesWithActualGroundContact"]=frames,["turns"]=turns,["minFeetMinusSavedGround"]=minFeet,["maxFeetMinusSavedGround"]=maxFeet,["maximumHullPenetration"]=maxPenetration,["spawn"]="actual saved native ground plus original capsule halfheight +0.1m",["originalResolverAndGuard"]=true,["airborneFramesAccepted"]=0};
            }
            finally{Object.DestroyImmediate(walker);}
        }

        private sealed class NativeGround
        {
            public readonly RoaUnityLocationScene Location;
            private readonly RoaMeshSurfaceHeight ground;
            private readonly RoaMeshSurfaceHeight[] waters;
            private readonly Collider[] roadDecks;
            public NativeGround(RoaUnityLocationScene location,bool runtimePrepared=false)
            {
                Location = location;
                RoaMeshSurfaceHeight Sampler(Mesh mesh, Transform t) => new RoaMeshSurfaceHeight(mesh.vertices.Select(v => location.transform.InverseTransformPoint(t.TransformPoint(v))).ToArray(), mesh.triangles);
                var renderer = location.GroundRenderer; var collider = renderer.GetComponent<MeshCollider>();
                var mesh = collider != null && collider.sharedMesh != null ? collider.sharedMesh : renderer.GetComponent<MeshFilter>()?.sharedMesh;
                Need(mesh != null && mesh.isReadable && (AssetDatabase.Contains(mesh)||runtimePrepared&&renderer.GetComponent<RoaZoneReliefProjection>()!=null), "Unpersisted native support"); ground = Sampler(mesh, renderer.transform);
                Physics.SyncTransforms();
                roadDecks = location.GetComponentsInChildren<Collider>(true).Where(c => c.enabled && c.gameObject.activeInHierarchy && !c.isTrigger && IsDeck(c.transform)).ToArray();
                waters = location.GetComponentsInChildren<MeshFilter>(true).Where(f => f.sharedMesh != null && f.sharedMesh.isReadable && f.sharedMesh.vertexCount > 0 && f.sharedMesh.triangles.Length >= 3
                    && (f.name.StartsWith("SectorWater", StringComparison.Ordinal) || f.name.StartsWith("TesmaRiver", StringComparison.Ordinal))).Select(f => Sampler(f.sharedMesh, f.transform)).ToArray();
            }
            public float Height(Vector2 at) { bool found=ground.TryHeight(at.x, at.y,out float h);var ray=new Ray(Location.transform.TransformPoint(new Vector3(at.x,(found?h:0)+500,at.y)),Location.transform.TransformDirection(Vector3.down));foreach(var deck in roadDecks)if(deck.Raycast(ray,out RaycastHit hit,1000)&&hit.normal.y>.5f){float level=Location.transform.InverseTransformPoint(hit.point).y;h=found?Mathf.Max(h,level):level;found=true;}Need(found,"No native ground or deck at "+at);return h; }
            public bool Wet(Vector2 at, float h) => waters.Any(w => w.TryHeight(at.x, at.y, out float level) && level > h + .15f);
        }
        private static JObject Survey(NativeGround native, RoaSectorSurface.Route road, string zone)
        {
            var points = Controls(road); int samples = 0; float maxGrade = 0, maxCrossfall = 0; float? last = null; Vector2 prev = default;
            foreach (var at in Dense(points, .25f))
            {
                float h = native.Height(at.point), lh = native.Height(at.point - at.side * road.halfWidth), rh = native.Height(at.point + at.side * road.halfWidth);
                Need(!native.Wet(at.point, h) && !native.Wet(at.point - at.side * road.halfWidth, lh) && !native.Wet(at.point + at.side * road.halfWidth, rh), "Wet connection width " + zone + "/" + road.id+" at="+at.point+" nativeCenterHeight="+h+" left="+lh+" right="+rh);
                if (last.HasValue && Vector2.Distance(prev, at.point) > .0001f) maxGrade = Mathf.Max(maxGrade, Mathf.Abs(h - last.Value) / Vector2.Distance(prev, at.point));
                maxCrossfall = Mathf.Max(maxCrossfall, Mathf.Abs(lh - rh) / (2 * road.halfWidth)); last = h; prev = at.point; samples++;
            }
            return new JObject { ["zoneId"] = zone, ["roadId"] = road.id, ["stepMetres"] = .25, ["samples"] = samples, ["centerAndBothFullWidthEdgesDry"] = true, ["maxGrade"] = maxGrade, ["maxCrossfall"] = maxCrossfall };
        }
        private static IEnumerable<(Vector2 point, Vector2 side)> Dense(List<Vector2> path, float step)
        {
            for (int i = 1; i < path.Count; i++)
            {
                Vector2 d = (path[i] - path[i - 1]).normalized, side = new Vector2(-d.y, d.x);
                int count = Mathf.Max(1, Mathf.CeilToInt(Vector2.Distance(path[i], path[i - 1]) / step));
                for (int j = i == 1 ? 0 : 1; j <= count; j++) yield return (Vector2.Lerp(path[i - 1], path[i], j / (float)count), side);
            }
        }
        // Split the real parent polylines at each exact new junction. Test every available branch, never a synthetic hub shortcut.
        private static List<List<Vector2>> JunctionPaths(List<Vector2> first, List<Vector2> link, List<Vector2> last)
        {
            var result = new List<List<Vector2>>();
            foreach (var a in Branches(first, link[0])) foreach (var b in Branches(last, link[link.Count - 1]))
            { var path = a.AsEnumerable().Reverse().ToList(); path.AddRange(link.Skip(1)); path.AddRange(b.Skip(1)); result.Add(path); }
            Need(result.Count > 0, "No native junction branches"); return result;
        }
        private static IEnumerable<List<Vector2>> Branches(List<Vector2> parent, Vector2 anchor)
        {
            int segment = -1; float nearest = float.PositiveInfinity;
            for (int i = 1; i < parent.Count; i++)
            { Vector2 d = parent[i] - parent[i - 1]; float t = d.sqrMagnitude > 0 ? Mathf.Clamp01(Vector2.Dot(anchor - parent[i - 1], d) / d.sqrMagnitude) : 0; float distance = Vector2.Distance(anchor, parent[i - 1] + d * t); if (distance < nearest) { nearest = distance; segment = i; } }
            Need(nearest <= .002f, "Authored junction anchor is not on its parent road: " + nearest);
            foreach (bool reverse in new[] { false, true })
            {
                var controls = reverse ? parent.Take(segment).Reverse().ToList() : parent.Skip(segment).ToList();
                var result = new List<Vector2> { anchor }; float remaining = 20;
                foreach (Vector2 target in controls)
                {
                    Vector2 current = result[result.Count - 1]; float distance = Vector2.Distance(current, target); if (distance < .00001f) continue;
                    if (distance >= remaining) { result.Add(Vector2.Lerp(current, target, remaining / distance)); remaining = 0; break; }
                    result.Add(target); remaining -= distance;
                }
                if (result.Count > 1 && 20 - remaining >= 2) yield return result;
            }
        }
        private static JArray Points(IEnumerable<Vector2> points) => new JArray(points.Select(p => new JObject { ["x"] = p.x, ["z"] = p.y }));
        private static void Walk(List<Vector2> path, NativeGround native)
        {
            var walker = new GameObject("ReadOnlyRoadCharacterReplay");
            try
            {
                var controller = walker.AddComponent<CharacterController>(); controller.height = RoaGameBootstrap.PlayerHeight; controller.center = Vector3.zero;
                RoaPlayerController.ConfigureAuthoritativeCollision(controller);
                walker.transform.position = native.Location.transform.TransformPoint(new Vector3(path[0].x, native.Height(path[0]) + controller.height * .5f + .1f, path[0].y));
                Physics.SyncTransforms(); for (int settle = 0; settle < 20; settle++) controller.Move(Vector3.down * .04f);
                foreach (var point in Dense(path, .1f))
                {
                    Vector3 target = native.Location.transform.TransformPoint(new Vector3(point.point.x, native.Height(point.point) + controller.height * .5f, point.point.y));
                    for (int attempt = 0; attempt < 8; attempt++)
                    {
                        Vector3 delta = target - walker.transform.position; delta.y = 0;
                        if (delta.magnitude <= .06f) break;
                        controller.Move(Vector3.ClampMagnitude(delta, .1f) + Vector3.down * .04f);
                    }
                    Vector3 remainder = target - walker.transform.position; remainder.y = 0;
                    string Contacts() => string.Join("; ", Physics.OverlapCapsule(walker.transform.position + Vector3.up * (controller.height * .5f - controller.radius), walker.transform.position - Vector3.up * (controller.height * .5f - controller.radius), controller.radius + .12f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore).Where(c => c != controller).Select(c => c.name + " " + c.bounds));
                    Need(remainder.magnitude <= .35f, "Actual walking capsule blocked near " + point.point + ": " + walker.transform.position + "; contacts=" + Contacts());
                    Need(walker.transform.position.y - controller.height * .5f >= target.y - controller.height * .5f - .25f, "Walking capsule fell below native support");
                }
            }
            finally { Object.DestroyImmediate(walker); }
        }
        private static void AuditGolden(Dictionary<string, RoaSectorSurface.Profile> profiles, string repo, JArray reports,bool runtimePrepared=false)
        {
            var p = profiles.Values.Single(v => v.zoneId == "z_10_10"); string scene = KromkaLocationSceneCatalog.ScenePath(p.locationId), before = AssetDatabase.GetAssetDependencyHash(scene).ToString();
            EditorSceneManager.OpenScene(scene); var location = Object.FindFirstObjectByType<RoaUnityLocationScene>();
            if(runtimePrepared){RoaZoneReliefProjection.Project(location.GroundRenderer,p.width,p.depth);Need(RoaZoneReliefProjection.LegacyActive&&location.GroundRenderer.GetComponent<RoaZoneReliefProjection>()!=null,"Golden normal runtime projection did not prepare");}
            var native = new NativeGround(location,runtimePrepared);
            var definition = JObject.Parse(File.ReadAllText(Path.Combine(repo, "data/zones/authored/z_10_10.json")));
            var nav = (JObject)definition["zone"]["nav"];
            var nodes = ((JArray)nav["nodes"]).OfType<JObject>().ToDictionary(n => n.Value<string>("id"));
            var links = ((JArray)nav["links"]).OfType<JArray>().Select(a => (a[0].Value<string>(), a[1].Value<string>())).ToArray();
            Vector2 Coordinate(string id) { var n = nodes[id]; return n["x"] != null && n["z"] != null ? new Vector2(n.Value<float>("x"),n.Value<float>("z")) : new Vector2(2*(n.Value<float>("tx")+.5f)-p.width*.5f,2*(n.Value<float>("tz")+.5f)-p.depth*.5f); }
            var inventory = new JArray(location.GetComponentsInChildren<MeshFilter>(true).Where(f => f.sharedMesh != null && IsRoadMetadata(f.transform))
                .Select(f => { var r=f.GetComponent<Renderer>(); var b=r!=null?r.bounds:new Bounds(f.transform.position,Vector3.zero); return new JObject{["name"]=f.name,["path"]=Hierarchy(f.transform),["mesh"]=AssetDatabase.GetAssetPath(f.sharedMesh),["vertices"]=f.sharedMesh.vertexCount,["boundsMin"]=new JArray(b.min.x,b.min.y,b.min.z),["boundsMax"]=new JArray(b.max.x,b.max.y,b.max.z),["enabledCollision"]=f.GetComponentsInParent<Collider>(true).Any(c=>c.enabled&&!c.isTrigger)}; }));
            reports.Add(new JObject{["kind"]="nativeRoadMeshInventory",["zoneId"]=p.zoneId,["nativeRuntimePrepared"]=runtimePrepared,["meshes"]=inventory,["authoredDefinitionSHA256"]=Sha(File.ReadAllBytes(Path.Combine(repo,"data/zones/authored/z_10_10.json")))});
            var seamOrigins = new List<(string side,Vector2 at,float height,bool supported,Vector2 authoredEntry)>();
            foreach (var gate in p.gates)
            {
                var entry = new Vector2(gate.entry.x, gate.entry.z); var boundary = new Vector2(gate.boundary.x, gate.boundary.z); var inward = (entry - boundary).normalized;
                var path = new List<Vector2> { boundary + inward * 1, entry + inward * 20 }; string error = null;
                try { Walk(path, native); Walk(path.AsEnumerable().Reverse().ToList(), native); } catch (Exception e) { error = e.ToString(); }
                string start="gate_"+gate.side; var ids=Shortest(nodes.Keys,links,Coordinate,start,"hub");
                var authoredPath=ids.Select(Coordinate).ToList();string routeError=null;int supported=0,wet=0;
                try
                {
                    foreach(var point in Dense(authoredPath,.25f)){float h=native.Height(point.point);supported++;if(native.Wet(point.point,h))wet++;}
                    Need(wet==0,"Authored Golden gate-to-hub route crosses water at "+wet+" stations");
                    Walk(authoredPath,native);Walk(authoredPath.AsEnumerable().Reverse().ToList(),native);
                }
                catch(Exception e){routeError=e.ToString();}
                Vector2 navEntry=Coordinate(start);float offset=Vector2.Distance(navEntry,entry);
                string seamError=null;float seamHeight=0;try{seamHeight=native.Height(boundary);}catch(Exception e){seamError=e.Message;}
                seamOrigins.Add((gate.side,boundary,seamHeight,seamError==null,navEntry));
                reports.Add(new JObject { ["kind"]="authoredGateToHub",["zoneId"] = p.zoneId, ["side"] = gate.side, ["actualGroundAndCapsuleApproach"] = error == null,
                    ["approachMessage"] = error, ["approachPoints"] = Points(path),["navIds"]=new JArray(ids),["authoredPoints"]=Points(authoredPath),["routeSamples"]=supported,["wetStations"]=wet,
                    ["actualBidirectionalAuthoredGateToHubWalk"]=routeError==null,["routeMessage"]=routeError,["profileEntryToAuthoredNavEntryMetres"]=offset,["seamSupportMessage"]=seamError,
                    ["networkAdapterAccepted"] = routeError==null&&offset<=1.5f&&seamError==null,
                    ["scope"] = "Exact authored nav links to hub and original collision capsule; profile seam binding reported separately. No invented local shortcut." });
            }
            Need(before == AssetDatabase.GetAssetDependencyHash(scene).ToString(), "Golden scene changed during replay");
            var neighbours=new Dictionary<string,(string zone,string opposite)>{{"north",("z_10_09","south")},{"south",("z_10_11","north")},{"west",("z_09_10","east")},{"east",("z_11_10","west")}};
            foreach(var origin in seamOrigins)
            {
                var owner=neighbours[origin.side];var next=profiles.Values.Single(v=>v.zoneId==owner.zone);var gate=next.gates.Single(g=>g.side==owner.opposite);var at=new Vector2(gate.boundary.x,gate.boundary.z);
                string nextScene=KromkaLocationSceneCatalog.ScenePath(next.locationId);string hash=AssetDatabase.GetAssetDependencyHash(nextScene).ToString();string error=null;float? difference=null;
                EditorSceneManager.OpenScene(nextScene);var nextLocation=Object.FindFirstObjectByType<RoaUnityLocationScene>();
                float? neighbourHeight=null;
                try{Need(origin.supported,"Golden boundary support missing");var other=new NativeGround(nextLocation);neighbourHeight=other.Height(at);difference=Mathf.Abs(p.datum+origin.height/p.gain-next.datum-neighbourHeight.Value/next.gain)*Mathf.Max(p.gain,next.gain);}catch(Exception e){error=e.ToString();}
                Vector2 mapped=p.zoneId==next.zoneId?at:(origin.side=="north"||origin.side=="south"?new Vector2(at.x,origin.at.y):new Vector2(origin.at.x,at.y));
                reports.Add(new JObject{["kind"]="nativeBoundarySeam",["side"]=origin.side,["neighbour"]=owner.zone,["goldenLocalHeight"]=origin.supported?(JToken)origin.height:JValue.CreateNull(),["neighbourLocalHeight"]=neighbourHeight.HasValue?(JToken)neighbourHeight.Value:JValue.CreateNull(),["actualSavedHeightGap"]=difference.HasValue?(JToken)difference.Value:JValue.CreateNull(),["heightFrame"]="compare datum+localHeight/gain, report metres",["mappedBoundaryPlanarGap"]=Vector2.Distance(mapped,origin.at),["message"]=error,["nativeSeamAccepted"]=error==null&&difference.HasValue&&difference.Value<=.2f&&Vector2.Distance(mapped,origin.at)<=.005f});
                Need(hash==AssetDatabase.GetAssetDependencyHash(nextScene).ToString(),"Neighbour scene changed during seam check "+owner.zone);
            }
        }
        private static List<string> Shortest(IEnumerable<string> ids,(string a,string b)[] links,Func<string,Vector2> coordinate,string start,string end)
        {
            var distance=ids.ToDictionary(id=>id,id=>float.PositiveInfinity);var previous=new Dictionary<string,string>();var open=new HashSet<string>(ids);Need(open.Contains(start)&&open.Contains(end),"Missing Golden navigation endpoint");distance[start]=0;
            while(open.Count>0){string at=open.OrderBy(id=>distance[id]).First();open.Remove(at);if(at==end)break;if(float.IsInfinity(distance[at]))break;
                foreach(var link in links){string target=link.a==at?link.b:link.b==at?link.a:null;if(target==null||!open.Contains(target))continue;float candidate=distance[at]+Vector2.Distance(coordinate(at),coordinate(target));if(candidate<distance[target]){distance[target]=candidate;previous[target]=at;}}}
            Need(!float.IsInfinity(distance[end]),"Disconnected authored Golden navigation "+start+" to "+end);var result=new List<string>{end};while(result[result.Count-1]!=start)result.Add(previous[result[result.Count-1]]);result.Reverse();return result;
        }
        private static void Capture(RoaUnityLocationScene location, List<Vector2> path, RoaSectorSurface.Profile p, string repo, JArray reports,bool runtimePrepared=false)
        {
            var cameraHost = new GameObject("ReadOnlyRoadEvidenceCamera"); var lightHost = new GameObject("ReadOnlyRoadRuntimeLighting");
            try
            {
                var lighting = lightHost.AddComponent<RoaWorldLighting>(); lighting.FollowServerWorldHour = false; lighting.FixedWorldHour = RoaWorldLighting.WebFixedWorldHour;
                string definition = Path.Combine(repo, p.locationId == p.zoneId ? "data/zones/authored/" + p.zoneId + ".json" : "data/locations/" + p.locationId + ".json");
                lighting.SetLocation(JsonConvert.DeserializeObject<LocationDefinition>(File.ReadAllText(definition)), location.GroundRenderer); lighting.SetLocalWorldActive(true);
                Camera camera = cameraHost.AddComponent<Camera>(); camera.orthographic = true; camera.nearClipPlane = .1f; camera.farClipPlane = 2000;
                Vector2 midpoint = (path[0] + path[path.Count - 1]) * .5f; var native = new NativeGround(location,runtimePrepared);
                float linkSize=Mathf.Max(18,Vector2.Distance(path[0],path[path.Count-1])*.62f);
                float linkHalfX=linkSize*16f/9f;
                Vector2 linkFocus=new Vector2(Mathf.Clamp(midpoint.x,-p.width*.5f+linkHalfX,p.width*.5f-linkHalfX),midpoint.y);
                var views=new[]{(id:"junction-a-close",point:path[0],size:14f,tilt:55f),(id:"junction-b-close",point:path[path.Count-1],size:14f,tilt:55f),
                    (id:"link-top",point:linkFocus,size:linkSize,tilt:90f),(id:"sector-top",point:Vector2.zero,size:Mathf.Max(p.depth,p.width*9f/16f)*.56f,tilt:90f)};
                var materials = location.GetComponentsInChildren<MeshRenderer>(true).SelectMany(r => r.sharedMaterials).Where(m => m != null && m.shader != null && m.shader.name == RoaGroundTextures.ShaderName).Distinct().ToArray();
                foreach(var view in views)foreach (bool mobile in new[] { false, true })
                {
                    Vector3 focus=location.transform.TransformPoint(new Vector3(view.point.x,native.Height(view.point),view.point.y));
                    camera.orthographicSize=view.size;camera.transform.rotation=Quaternion.Euler(view.tilt,0,0);camera.transform.position=focus-camera.transform.forward*100;
                    var keywords = materials.ToDictionary(m => m, m => m.IsKeywordEnabled(RoaGroundTextures.LiteKeyword));
                    int width = mobile ? 1280 : 1920, height = mobile ? 720 : 1080; var rt = new RenderTexture(width, height, 24); var texture = new Texture2D(width, height, TextureFormat.RGB24, false); var previous = RenderTexture.active;
                    try
                    {
                        foreach (var m in materials) if (mobile) m.EnableKeyword(RoaGroundTextures.LiteKeyword); else m.DisableKeyword(RoaGroundTextures.LiteKeyword);
                        camera.aspect = width / (float)height; camera.targetTexture = rt; rt.Create(); camera.Render(); camera.Render(); RenderTexture.active = rt;
                        texture.ReadPixels(new Rect(0, 0, width, height), 0, 0); texture.Apply(); string file = Path.Combine(Folder, p.zoneId + "-"+view.id+"-" + (mobile ? "mobile" : "desktop") + ".png"); File.WriteAllBytes(file, texture.EncodeToPNG());
                        reports.Add(new JObject { ["path"] = file, ["sha256"] = Sha(File.ReadAllBytes(file)), ["width"] = width, ["height"] = height, ["mobileGroundShader"] = mobile,
                            ["lighting"] = "original RoaWorldLighting at shipped fixed16.2hour",["view"]=view.id,["cameraDistance"]=100,["orthographicSize"]=view.size, ["scene"] = location.gameObject.scene.path, ["actualSavedGeometry"] = true });
                    }
                    finally
                    {
                        foreach (var pair in keywords) if (pair.Value) pair.Key.EnableKeyword(RoaGroundTextures.LiteKeyword); else pair.Key.DisableKeyword(RoaGroundTextures.LiteKeyword);
                        camera.targetTexture = null; RenderTexture.active = previous; Object.DestroyImmediate(texture); rt.Release(); Object.DestroyImmediate(rt);
                    }
                }
            }
            finally { Object.DestroyImmediate(lightHost); Object.DestroyImmediate(cameraHost); }
        }
    }
}
#endif
