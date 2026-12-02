using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Kromka;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object=UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Replays public bridge crossings with the game's real vehicle hull resolver.</summary>
    public static class RoaSectorVehicleProbe
    {
        private static readonly MethodInfo Awake=typeof(RoaPlayerController).GetMethod("Awake",BindingFlags.Instance|BindingFlags.NonPublic);
        private static readonly MethodInfo Resolve=typeof(RoaPlayerController).GetMethod("ResolveHullMotion",BindingFlags.Instance|BindingFlags.NonPublic);
        private static readonly MethodInfo Penetration=typeof(RoaPlayerController).GetMethod("HullPenetration",BindingFlags.Instance|BindingFlags.NonPublic);
        public static void Run() => RunCore(true);
        public static void RunForAcceptance() => RunCore(false);
        // One Editor startup: Saved crossings and then the existing real
        // Play Mode wall/sidewall/pickup/ramp fixture. Launch without -quit.
        public static void RunFinalBatch()
        {
            try
            {
                string previous=Environment.GetEnvironmentVariable("ROA_VEHICLE_FLOOR_CONTROLS");
                try{Environment.SetEnvironmentVariable("ROA_VEHICLE_FLOOR_CONTROLS","1");RunCore(false);}
                finally{Environment.SetEnvironmentVariable("ROA_VEHICLE_FLOOR_CONTROLS",previous);}
                RoaVehicleHullProbe.RunBatch();
            }
            catch(Exception error){Debug.LogException(error);if(Application.isBatchMode)EditorApplication.Exit(1);else throw;}
        }
        private static void RunCore(bool exitEditor)
        {
            try
            {
                if(Awake==null||Resolve==null||Penetration==null)throw new InvalidOperationException("Vehicle movement methods unavailable");
                CheckEntryBarrierJsonUtility();
                string repository=Path.GetFullPath(Path.Combine(Application.dataPath,"../.."));
                var vehicles=JObject.Parse(File.ReadAllText(Path.Combine(repository,"data/kromka/vehicles.json")))["vehicles"].OfType<JObject>()
                    .Where(v=>v.Value<string>("itemId")=="motorcycle"||v.Value<string>("itemId")=="armyTruck").ToArray();
                if(vehicles.Length!=2)throw new InvalidOperationException("Missing authored vehicle bodies");
                if(Environment.GetEnvironmentVariable("ROA_VEHICLE_FLOOR_CONTROLS")=="1")CheckHullFloorControls(vehicles.Single(v=>v.Value<string>("itemId")=="armyTruck"));
                var pedestrianRecipes=JObject.Parse(File.ReadAllText(Path.Combine(repository,"data/kromka/sector-engineering.json")))["serviceWalkways"].OfType<JObject>()
                    .ToDictionary(row=>row.Value<string>("zone")+"/"+row.Value<string>("id"),StringComparer.Ordinal);
                var serviceWalkways=pedestrianRecipes.Values.Where(row=>row.Value<string>("zone")=="z_12_13"&&row.Value<string>("id")=="ore_bank_service_walkway").ToArray();
                var savedWalkway=ReadPublishedBridge(Path.Combine(repository,"data/kromka/sector-surfaces.json"),"z_12_13","ore_bank_service_walkway");
                if(serviceWalkways.Length!=1
                    || serviceWalkways[0].Value<string>("zone")!="z_12_13"
                    || serviceWalkways[0].Value<string>("id")!="ore_bank_service_walkway"
                    || serviceWalkways[0].Value<string>("road")!="gate_east"
                    || serviceWalkways[0].Value<string>("track")!="resource_ore_walkway"
                    || Math.Abs(serviceWalkways[0].Value<float>("halfWidth")-1.6f)>.0001f
                    || !serviceWalkways[0].Value<string>("purpose").StartsWith("Пешеходный",StringComparison.Ordinal))
                    throw new InvalidOperationException("Pedestrian ore walkway engineering recipe drifted");
                if(savedWalkway.Value<string>("purpose")!=serviceWalkways[0].Value<string>("purpose"))
                    throw new InvalidOperationException("Pedestrian ore walkway purpose drifted in the published profile");
                string requested=Environment.GetEnvironmentVariable("ROA_SECTOR_IDS");
                var selected=string.IsNullOrWhiteSpace(requested)?null:new HashSet<string>(requested.Split(','),StringComparer.Ordinal);
                int crossings=0,roadBridges=0,pedestrianBridges=0,expectedTruckStops=0;
                var completed=new List<string>();var failures=new List<object>();
                bool waterGuards=Environment.GetEnvironmentVariable("ROA_VEHICLE_WATER_GUARDS")=="1";
                var waterGuardCases=new List<object>();var waterGuardExcluded=new List<object>();
                foreach(var p in RoaSectorSurface.AllProfiles.OrderBy(p=>p.zoneId,StringComparer.Ordinal))
                {
                    if(p.legacyDam||selected!=null&&!selected.Contains(p.locationId)||!p.bridges.Any(b=>b.style!="railViaduct"))continue;
                    try
                    {
                        EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.ScenePath(p.locationId));
                        var location=Object.FindFirstObjectByType<RoaUnityLocationScene>();
                        string file=p.locationId==p.zoneId?"data/zones/authored/"+p.zoneId+".json":"data/locations/"+p.locationId+".json";
                        var painter=new GameObject("VehicleProbeTerrain").AddComponent<RoaLocalTerrain>();
                        painter.InitializeAuthoredSurface(JsonConvert.DeserializeObject<LocationDefinition>(File.ReadAllText(Path.Combine(repository,file))),null,location.GroundRenderer);
                        Physics.SyncTransforms();
                        foreach(var bridge in p.bridges.Where(b=>b.style!="railViaduct"))
                        {
                            var points=RoaSectorSurface.HasEntryBarrier(p,bridge)?RoaSectorSurface.EntryBarrierApproach(p,bridge).Select(q=>new Vector2(q.x,q.z)).ToList():RoaSectorWalkProbe.Trim(bridge.points?.Length>1?bridge.points:new[]{bridge.a,bridge.b},p,8);
                            if(points.Count<2)throw new InvalidOperationException("Bridge has fewer than two physical route points: "+p.zoneId+"/"+bridge.id);
                            bool pedestrian=pedestrianRecipes.TryGetValue(p.zoneId+"/"+bridge.id,out JObject pedestrianRecipe);
                            if(pedestrian)
                            {
                                if(bridge.style!="metalService"
                                    || Math.Abs(bridge.halfWidth-pedestrianRecipe.Value<float>("halfWidth"))>.0001f)
                                    throw new InvalidOperationException("Pedestrian walkway profile differs from its engineering recipe: "+p.zoneId+"/"+bridge.id);
                                pedestrianBridges++;
                            }
                            else roadBridges++;
                            foreach(var vehicle in vehicles)
                            {
                                bool truck=vehicle.Value<string>("itemId")=="armyTruck";
                                if(pedestrian&&truck)
                                {
                                    // The ore shelf landing is a foot-only ledge. A truck cannot be
                                    // spawned there for a reverse test; prove the valid gate-side
                                    // approach meets the authored physical side guard instead.
                                    if(Drive(p,bridge.id,points,vehicle,true))
                                        throw new InvalidOperationException("Army truck crossed the narrow pedestrian ore walkway");
                                    expectedTruckStops++;
                                    continue;
                                }
                                foreach(var route in new[]{points,points.AsEnumerable().Reverse().ToList()})
                                {
                                    if(!Drive(p,bridge.id,route,vehicle,false))
                                        throw new InvalidOperationException("Unexpected vehicle stop at "+p.zoneId+"/"+bridge.id);
                                    crossings++;
                                }
                            }
                        }
                        if(waterGuards&&p.locationId=="sluiceCity")
                        {
                            // The ordinary vehicle terrain painter may project a
                            // preview into transient meshes. Guard acceptance uses
                            // the independently reopened, persisted Native scene.
                            Object.DestroyImmediate(painter.gameObject);
                            EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.ScenePath(p.locationId));
                            location=Object.FindFirstObjectByType<RoaUnityLocationScene>();
                            if(location==null||location.GroundRenderer==null)
                                throw new InvalidOperationException("Saved City guard scene/ground unavailable");
                            Physics.SyncTransforms();
                            foreach(var bridge in p.bridges.Where(b=>b.style!="railViaduct"))
                                waterGuardCases.AddRange(RoaSectorVehicleWaterGuardProbe.Check(p,bridge,vehicles,location.GroundRenderer,waterGuardExcluded));
                        }
                        completed.Add(p.locationId);Debug.Log("[SECTOR VEHICLE] Completed "+p.locationId);
                    }
                    catch(Exception error)
                    {
                        if(Environment.GetEnvironmentVariable("ROA_VEHICLE_COLLECT_FAILURES")!="1")throw;
                        failures.Add(new{zone=p.zoneId,locationId=p.locationId,message=error.Message});
                        Debug.LogError("[SECTOR VEHICLE] Failed "+p.locationId+": "+error.Message);
                    }
                }
                string report=Environment.GetEnvironmentVariable("ROA_VEHICLE_REPORT");
                if(!string.IsNullOrWhiteSpace(report))File.WriteAllText(report,JsonConvert.SerializeObject(new{completed,failures,crossings,roadBridges,pedestrianBridges,expectedTruckStops,reversePedestrianTruckExcluded=true,waterGuards,waterGuardCases,waterGuardExcluded},Formatting.Indented)+"\n");
                if(failures.Count>0)throw new InvalidOperationException("Vehicle bridges failed in "+failures.Count+" zones");
                if(crossings==0)throw new InvalidOperationException("No vehicle crossings selected");
                if(waterGuards&&waterGuardCases.Count==0)throw new InvalidOperationException("No actual City vehicle water guards checked");
                if(selected==null)
                {
                    var expected=RoaSectorSurface.AllProfiles.Where(p=>!p.legacyDam).SelectMany(p=>p.bridges.Where(b=>b.style!="railViaduct").Select(b=>new {p.zoneId,b.id})).ToArray();
                    int foot=expected.Count(b=>pedestrianRecipes.ContainsKey(b.zoneId+"/"+b.id)),road=expected.Length-foot;
                    if(roadBridges!=road||pedestrianBridges!=foot||crossings!=road*4+foot*2||expectedTruckStops!=foot)
                        throw new InvalidOperationException($"Vehicle bridge coverage drifted: roads={roadBridges}/{road}, pedestrian={pedestrianBridges}/{foot}, crossings={crossings}, expectedTruckStops={expectedTruckStops}");
                }
                Debug.Log($"[SECTOR VEHICLE] PASS: {crossings} real hull crossings and {expectedTruckStops} physically guarded gate-side truck stop on the pedestrian walkway; reverse truck spawn excluded.");
                if(exitEditor && Application.isBatchMode)EditorApplication.Exit(0);
            }
            catch(Exception error){Debug.LogException(error);if(exitEditor && Application.isBatchMode)EditorApplication.Exit(1);else throw;}
        }
        // Inspect only profile identity and bridge metadata. Loading a full JObject
        // here retains every terrain sample merely to check one walkway purpose.
        private static JObject ReadPublishedBridge(string file,string zone,string bridge)
        {
            JObject found=null;
            using(var stream=File.OpenText(file))using(var reader=new JsonTextReader(stream))
            {
                if(!reader.Read()||reader.TokenType!=JsonToken.StartObject)throw new InvalidOperationException("Invalid surface catalogue");
                while(reader.Read()&&reader.TokenType!=JsonToken.EndObject)
                {
                    string field=(string)reader.Value;if(!reader.Read())throw new InvalidOperationException("Truncated surface catalogue");
                    if(field!="profiles"){reader.Skip();continue;}
                    if(reader.TokenType!=JsonToken.StartArray)throw new InvalidOperationException("Invalid profile array");
                    while(reader.Read()&&reader.TokenType!=JsonToken.EndArray)
                    {
                        if(reader.TokenType!=JsonToken.StartObject)throw new InvalidOperationException("Invalid surface profile");
                        string id=null;JArray bridges=null;
                        while(reader.Read()&&reader.TokenType!=JsonToken.EndObject)
                        {
                            string key=(string)reader.Value;if(!reader.Read())throw new InvalidOperationException("Truncated surface profile");
                            if(key=="zoneId")id=(string)reader.Value;
                            else if(key=="bridges")bridges=JArray.Load(reader);
                            else reader.Skip();
                        }
                        if(id!=zone)continue;
                        if(found!=null)throw new InvalidOperationException("Duplicate walkway profile");
                        found=(bridges??throw new InvalidOperationException("Missing bridge array")).OfType<JObject>().Single(row=>row.Value<string>("id")==bridge);
                    }
                }
            }
            return found??throw new InvalidOperationException("Missing walkway profile");
        }
        // True means the full crossing completed. False is allowed only when the
        // exact pedestrian ore guard physically stops the authored truck hull.
        // Run within this already necessary Unity probe, using the real engine
        // JsonUtility and the production presence/validation helper. No physics.
        // Focused controls run in the same requested vehicle probe, not a
        // second Unity job. Temporary meshes are destroyed before city cases.
        private static void CheckHullFloorControls(JObject vehicle)
        {
            var cases=new[]{new{kind="floor-seam",blocked=false},new{kind="uphill-floor",blocked=false},new{kind="wall-with-floor",blocked=true},new{kind="curb-30mm",blocked=true},new{kind="downhill-corner-wall",blocked=true}};
            var method=typeof(RoaPlayerController).GetMethod("CastHull",BindingFlags.Instance|BindingFlags.NonPublic);
            foreach(var test in cases)
            {
                var host=new GameObject("VehicleFloorContactControl_"+test.kind);host.transform.position=new Vector3(1000,1000,1000);Mesh mesh=null;
                try
                {
                    var vertices=new List<Vector3>();var indices=new List<int>();
                    float Floor(float z)=>test.kind=="uphill-floor"?-.004f+.15f*z:test.kind=="downhill-corner-wall"?-.004f-.15f*z:-.004f;
                    void Quad(Vector3 a,Vector3 b,Vector3 c,Vector3 d,Vector3 normal)
                    {int start=vertices.Count;vertices.AddRange(new[]{a,b,c,d});if(Vector3.Dot(Vector3.Cross(b-a,c-a),normal)>0)indices.AddRange(new[]{start,start+1,start+2,start,start+2,start+3});else indices.AddRange(new[]{start,start+2,start+1,start,start+3,start+2});}
                    foreach(var range in new[]{new Vector2(-10,0),new Vector2(0,10)})Quad(new Vector3(-5,Floor(range.x),range.x),new Vector3(5,Floor(range.x),range.x),new Vector3(5,Floor(range.y),range.y),new Vector3(-5,Floor(range.y),range.y),Vector3.up);
                    void Box(float minX,float maxX,float minY,float maxY,float minZ,float maxZ)
                    {
                        Quad(new Vector3(minX,minY,minZ),new Vector3(maxX,minY,minZ),new Vector3(maxX,maxY,minZ),new Vector3(minX,maxY,minZ),Vector3.back);
                        Quad(new Vector3(maxX,minY,maxZ),new Vector3(minX,minY,maxZ),new Vector3(minX,maxY,maxZ),new Vector3(maxX,maxY,maxZ),Vector3.forward);
                        Quad(new Vector3(minX,minY,maxZ),new Vector3(minX,minY,minZ),new Vector3(minX,maxY,minZ),new Vector3(minX,maxY,maxZ),Vector3.left);
                        Quad(new Vector3(maxX,minY,minZ),new Vector3(maxX,minY,maxZ),new Vector3(maxX,maxY,maxZ),new Vector3(maxX,maxY,minZ),Vector3.right);
                        Quad(new Vector3(minX,maxY,minZ),new Vector3(maxX,maxY,minZ),new Vector3(maxX,maxY,maxZ),new Vector3(minX,maxY,maxZ),Vector3.up);
                        Quad(new Vector3(minX,minY,maxZ),new Vector3(maxX,minY,maxZ),new Vector3(maxX,minY,minZ),new Vector3(minX,minY,minZ),Vector3.down);
                    }
                    if(test.kind=="wall-with-floor")Box(-5,5,-1,3,2,2.3f);
                    if(test.kind=="curb-30mm")Box(-5,5,-1,.03f,2,2.3f);
                    if(test.kind=="downhill-corner-wall")Box(.8f,3,-2,3,2,2.3f);
                    mesh=new Mesh{name="VehicleFloorContactControlMesh",vertices=vertices.ToArray(),triangles=indices.ToArray()};mesh.RecalculateNormals();mesh.RecalculateBounds();
                    var surface=new GameObject("ControlFloorAndObstacleSameCollider");surface.transform.SetParent(host.transform,false);surface.AddComponent<MeshFilter>().sharedMesh=mesh;surface.AddComponent<MeshCollider>().sharedMesh=mesh;
                    var actor=new GameObject("ControlActualVehicleHull");actor.transform.SetParent(host.transform,false);var body=actor.AddComponent<CharacterController>();body.height=RoaGameBootstrap.PlayerHeight;body.center=Vector3.zero;var player=actor.AddComponent<RoaPlayerController>();Awake.Invoke(player,null);player.ApplyVehicleState(new JObject{["itemId"]=vehicle["itemId"],["speed"]=vehicle["tiers"][0]["speed"],["hull"]=vehicle["hull"].DeepClone()});
                    var hull=RoaVehicleCatalog.Hull.Parse((JObject)vehicle["hull"]);Vector3 center=host.transform.position+new Vector3(0,hull.HalfExtents.y,-3),position=center+Vector3.up*(body.height*.5f)-hull.LocalCenter;actor.transform.position=position;actor.transform.rotation=Quaternion.identity;Physics.SyncTransforms();
                    var args=new object[]{position,Quaternion.identity,Vector3.forward,6.04f,default(RaycastHit)};bool blocked=(bool)method.Invoke(player,args);RaycastHit hit=(RaycastHit)args[4];
                    Debug.Log("[VEHICLE FLOOR CONTROL] "+test.kind+"; actualBlocked="+blocked+"; expectedBlocked="+test.blocked+"; collider="+hit.collider?.name+"; point="+hit.point.ToString("R")+"; normal="+hit.normal.ToString("R")+"; distance="+hit.distance.ToString("R")+"; sameColliderFloorAndObstacle=true");
                    if(blocked!=test.blocked)throw new InvalidOperationException("Actual CastHull floor/wall control failed: "+test.kind);
                    // Same real mesh includes the floor AND the obstacle: a
                    // wall/curb cannot be excused by a nearby floor triangle.
                    var floorMethod=typeof(RoaPlayerController).GetMethod("IsHullMeshFloorPenetration",BindingFlags.Instance|BindingFlags.NonPublic);
                    Vector3 overlapCenter=host.transform.position+new Vector3(0,hull.HalfExtents.y-.02f,0);
                    bool floorOnly=(bool)floorMethod.Invoke(player,new object[]{overlapCenter,Quaternion.identity,surface.GetComponent<MeshCollider>()});
                    if(floorOnly==test.blocked)throw new InvalidOperationException("Actual mesh floor/wall MTD classification failed: "+test.kind);
                    Vector3 overlapPosition=overlapCenter+Vector3.up*(body.height*.5f)-hull.LocalCenter;
                    var penetrationArgs=new object[]{overlapPosition,Quaternion.identity,Vector3.zero};
                    float actualDepth=(float)Penetration.Invoke(player,penetrationArgs);
                    if(!test.blocked&&actualDepth!=0f)throw new InvalidOperationException("Walkable mesh floor produced lateral MTD: "+test.kind);
                    Debug.Log("[VEHICLE MESH MTD CONTROL] "+test.kind+"; allCandidateFacesWalkable="+floorOnly+"; actualHullPenetration="+actualDepth.ToString("R")+"; sameColliderFloorAndObstacle=true");
                }
                finally{Object.DestroyImmediate(host);if(mesh!=null)Object.DestroyImmediate(mesh);Physics.SyncTransforms();}
            }
            CheckActualSavedCityFloorMtd(vehicle);
            Debug.Log("[VEHICLE FLOOR CONTROLS] PASS 5 actual original CastHull cases plus real mesh MTD controls and exact forty-face City floor fixture; wall/curb/downhill-corner remain blocked");
        }
        // Exact forty saved City faces intersecting the failed full hull AABB.
        // Diagnostic preimage: actual-city-saved-ground-hull-triangles-v1175.json
        // SHA256: c9df3f2c50e0abbb15d87a664f4ec05dd364180937dd8059708e64e7dfe5e507
        private static void CheckActualSavedCityFloorMtd(JObject vehicle)
        {
            var host=new GameObject("VehicleActualSavedCityFloorMtd");host.transform.position=new Vector3(1000,1000,1000);Mesh mesh=null;
            try
            {
                Vector3[] vertices=new[]{
                    new Vector3(2.5f,10.0241318f,-70.625f),
                    new Vector3(2.5f,9.95553017f,-70f),
                    new Vector3(3.125f,10.0241318f,-70.625f),
                    new Vector3(3.125f,10.0241318f,-70.625f),
                    new Vector3(2.5f,9.95553017f,-70f),
                    new Vector3(3.125f,9.95553017f,-70f),
                    new Vector3(3.125f,10.0241318f,-70.625f),
                    new Vector3(3.125f,9.95553017f,-70f),
                    new Vector3(3.75f,10.0241318f,-70.625f),
                    new Vector3(3.75f,10.0241318f,-70.625f),
                    new Vector3(3.125f,9.95553017f,-70f),
                    new Vector3(3.75f,9.95553017f,-70f),
                    new Vector3(3.75f,10.0241318f,-70.625f),
                    new Vector3(3.75f,9.95553017f,-70f),
                    new Vector3(4.375f,10.0241318f,-70.625f),
                    new Vector3(4.375f,10.0241318f,-70.625f),
                    new Vector3(3.75f,9.95553017f,-70f),
                    new Vector3(4.375f,9.95553017f,-70f),
                    new Vector3(4.375f,10.0241318f,-70.625f),
                    new Vector3(4.375f,9.95553017f,-70f),
                    new Vector3(5f,10.0241318f,-70.625f),
                    new Vector3(5f,10.0241318f,-70.625f),
                    new Vector3(4.375f,9.95553017f,-70f),
                    new Vector3(5f,9.95553017f,-70f),
                    new Vector3(5f,10.0241318f,-70.625f),
                    new Vector3(5f,9.95553017f,-70f),
                    new Vector3(5.625f,10.0241318f,-70.625f),
                    new Vector3(5.625f,10.0241318f,-70.625f),
                    new Vector3(5f,9.95553017f,-70f),
                    new Vector3(5.625f,9.95553017f,-70f),
                    new Vector3(2.5f,9.95553017f,-70f),
                    new Vector3(2.5f,9.88001537f,-69.375f),
                    new Vector3(3.125f,9.95553017f,-70f),
                    new Vector3(3.125f,9.95553017f,-70f),
                    new Vector3(2.5f,9.88001537f,-69.375f),
                    new Vector3(3.125f,9.88001537f,-69.375f),
                    new Vector3(3.125f,9.95553017f,-70f),
                    new Vector3(3.125f,9.88001537f,-69.375f),
                    new Vector3(3.75f,9.95553017f,-70f),
                    new Vector3(3.75f,9.95553017f,-70f),
                    new Vector3(3.125f,9.88001537f,-69.375f),
                    new Vector3(3.75f,9.88001537f,-69.375f),
                    new Vector3(3.75f,9.95553017f,-70f),
                    new Vector3(3.75f,9.88001537f,-69.375f),
                    new Vector3(4.375f,9.95553017f,-70f),
                    new Vector3(4.375f,9.95553017f,-70f),
                    new Vector3(3.75f,9.88001537f,-69.375f),
                    new Vector3(4.375f,9.88001537f,-69.375f),
                    new Vector3(4.375f,9.95553017f,-70f),
                    new Vector3(4.375f,9.88001537f,-69.375f),
                    new Vector3(5f,9.95553017f,-70f),
                    new Vector3(5f,9.95553017f,-70f),
                    new Vector3(4.375f,9.88001537f,-69.375f),
                    new Vector3(5f,9.88001537f,-69.375f),
                    new Vector3(5f,9.95553017f,-70f),
                    new Vector3(5f,9.88001537f,-69.375f),
                    new Vector3(5.625f,9.95553017f,-70f),
                    new Vector3(5.625f,9.95553017f,-70f),
                    new Vector3(5f,9.88001537f,-69.375f),
                    new Vector3(5.625f,9.88001537f,-69.375f),
                    new Vector3(2.5f,9.88001537f,-69.375f),
                    new Vector3(2.5f,9.79749966f,-68.75f),
                    new Vector3(3.125f,9.88001537f,-69.375f),
                    new Vector3(3.125f,9.88001537f,-69.375f),
                    new Vector3(2.5f,9.79749966f,-68.75f),
                    new Vector3(3.125f,9.79749966f,-68.75f),
                    new Vector3(3.125f,9.88001537f,-69.375f),
                    new Vector3(3.125f,9.79749966f,-68.75f),
                    new Vector3(3.75f,9.88001537f,-69.375f),
                    new Vector3(3.75f,9.88001537f,-69.375f),
                    new Vector3(3.125f,9.79749966f,-68.75f),
                    new Vector3(3.75f,9.79749966f,-68.75f),
                    new Vector3(3.75f,9.88001537f,-69.375f),
                    new Vector3(3.75f,9.79749966f,-68.75f),
                    new Vector3(4.375f,9.88001537f,-69.375f),
                    new Vector3(4.375f,9.88001537f,-69.375f),
                    new Vector3(3.75f,9.79749966f,-68.75f),
                    new Vector3(4.375f,9.79749966f,-68.75f),
                    new Vector3(4.375f,9.88001537f,-69.375f),
                    new Vector3(4.375f,9.79749966f,-68.75f),
                    new Vector3(5f,9.88001537f,-69.375f),
                    new Vector3(5f,9.88001537f,-69.375f),
                    new Vector3(4.375f,9.79749966f,-68.75f),
                    new Vector3(5f,9.79749966f,-68.75f),
                    new Vector3(5f,9.88001537f,-69.375f),
                    new Vector3(5f,9.79749966f,-68.75f),
                    new Vector3(5.625f,9.88001537f,-69.375f),
                    new Vector3(5.625f,9.88001537f,-69.375f),
                    new Vector3(5f,9.79749966f,-68.75f),
                    new Vector3(5.625f,9.79749966f,-68.75f),
                    new Vector3(2.5f,9.79749966f,-68.75f),
                    new Vector3(2.5f,9.70722961f,-68.125f),
                    new Vector3(3.125f,9.79749966f,-68.75f),
                    new Vector3(3.125f,9.79749966f,-68.75f),
                    new Vector3(2.5f,9.70722961f,-68.125f),
                    new Vector3(3.125f,9.70722961f,-68.125f),
                    new Vector3(3.125f,9.79749966f,-68.75f),
                    new Vector3(3.125f,9.70722961f,-68.125f),
                    new Vector3(3.75f,9.79749966f,-68.75f),
                    new Vector3(3.75f,9.79749966f,-68.75f),
                    new Vector3(3.125f,9.70722961f,-68.125f),
                    new Vector3(3.75f,9.70722961f,-68.125f),
                    new Vector3(3.75f,9.79749966f,-68.75f),
                    new Vector3(3.75f,9.70722961f,-68.125f),
                    new Vector3(4.375f,9.79749966f,-68.75f),
                    new Vector3(4.375f,9.79749966f,-68.75f),
                    new Vector3(3.75f,9.70722961f,-68.125f),
                    new Vector3(4.375f,9.70722961f,-68.125f),
                    new Vector3(4.375f,9.79749966f,-68.75f),
                    new Vector3(4.375f,9.70722961f,-68.125f),
                    new Vector3(5f,9.79749966f,-68.75f),
                    new Vector3(5f,9.79749966f,-68.75f),
                    new Vector3(4.375f,9.70722961f,-68.125f),
                    new Vector3(5f,9.70722961f,-68.125f),
                    new Vector3(5f,9.79749966f,-68.75f),
                    new Vector3(5f,9.70722961f,-68.125f),
                    new Vector3(5.625f,9.79749966f,-68.75f),
                    new Vector3(5.625f,9.79749966f,-68.75f),
                    new Vector3(5f,9.70722961f,-68.125f),
                    new Vector3(5.625f,9.70722961f,-68.125f)
                };
                Vector3 sourceOrigin=new Vector3(4f,9.7379877f,-66.16488f);
                int[] triangles=new int[vertices.Length];for(int i=0;i<vertices.Length;i++){vertices[i]-=sourceOrigin;triangles[i]=i;}
                mesh=new Mesh{name="ActualSavedCityFortyFloorFaces",vertices=vertices,triangles=triangles};mesh.RecalculateNormals();mesh.RecalculateBounds();
                var surface=new GameObject("ActualSavedCityFloor");surface.transform.SetParent(host.transform,false);var collider=surface.AddComponent<MeshCollider>();collider.sharedMesh=mesh;
                var actor=new GameObject("ActualVehicleHull");actor.transform.SetParent(host.transform,false);var body=actor.AddComponent<CharacterController>();body.height=RoaGameBootstrap.PlayerHeight;body.center=Vector3.zero;
                var player=actor.AddComponent<RoaPlayerController>();Awake.Invoke(player,null);player.ApplyVehicleState(new JObject{["itemId"]=vehicle["itemId"],["speed"]=vehicle["tiers"][0]["speed"],["hull"]=vehicle["hull"].DeepClone()});
                var hull=RoaVehicleCatalog.Hull.Parse((JObject)vehicle["hull"]);Vector3 center=host.transform.position+Vector3.up*hull.HalfExtents.y,position=center+Vector3.up*(body.height*.5f)-hull.LocalCenter;
                actor.transform.position=position;actor.transform.rotation=Quaternion.identity;Physics.SyncTransforms();
                var floorMethod=typeof(RoaPlayerController).GetMethod("IsHullMeshFloorPenetration",BindingFlags.Instance|BindingFlags.NonPublic);
                bool floorOnly=(bool)floorMethod.Invoke(player,new object[]{center,Quaternion.identity,collider});
                var args=new object[]{position,Quaternion.identity,Vector3.zero};float depth=(float)Penetration.Invoke(player,args);
                if(!floorOnly||depth!=0f)throw new InvalidOperationException("Actual saved City floor MTD control failed");
                Debug.Log("[VEHICLE ACTUAL SAVED CITY MTD] PASS; sourceFaces=40; allGeometricNormalsYAbove=.989; allCandidateFacesWalkable="+floorOnly+"; actualHullPenetration="+depth.ToString("R")+"; actualSourceTriangleSubset=true; fullCurrentCityCrossingStillRequired=true");
            }
            finally{Object.DestroyImmediate(host);if(mesh!=null)Object.DestroyImmediate(mesh);Physics.SyncTransforms();}
        }
        private static void CheckEntryBarrierJsonUtility()
        {
            var ore=new RoaSectorSurface.Profile{zoneId="z_12_13",width=320,depth=320,gain=160};
            const string valid="{\"id\":\"ore_bank_service_walkway\",\"style\":\"metalService\",\"halfWidth\":1.6,\"entryBarrier\":{\"schema\":\"roa.oreWalkwayEntryBarrier.v1\",\"track\":\"resource_ore_walkway\",\"station\":3,\"clearWidth\":1.4,\"depth\":0.3,\"height\":1.1}}";
            int absent=0,rejected=0;
            foreach(string json in new[]{"{}","{\"entryBarrier\":null}","{\"entryBarrier\":{}}","{\"entryBarrier\":{\"schema\":\"\",\"track\":\"\",\"station\":0,\"clearWidth\":0,\"depth\":0,\"height\":0}}"})
            {var b=JsonUtility.FromJson<RoaSectorSurface.Route>(json);if(RoaSectorSurface.HasEntryBarrier(ore,b))throw new InvalidOperationException("Default JsonUtility entry barrier became present");absent++;}
            if(!RoaSectorSurface.HasEntryBarrier(ore,JsonUtility.FromJson<RoaSectorSurface.Route>(valid)))throw new InvalidOperationException("Valid JsonUtility entry barrier absent");
            foreach(string json in new[]{"{\"entryBarrier\":{\"station\":3}}",valid.Replace("1.4","1.5"),valid.Replace("roa.oreWalkwayEntryBarrier.v1","wrong"),valid.Replace("ore_bank_service_walkway","ordinary_city_bridge")})
            {bool failed=false;try{RoaSectorSurface.HasEntryBarrier(ore,JsonUtility.FromJson<RoaSectorSurface.Route>(json));}catch(InvalidOperationException){failed=true;}if(!failed)throw new InvalidOperationException("Malformed JsonUtility entry barrier accepted");rejected++;}
            bool wrongOwner=false;try{RoaSectorSurface.HasEntryBarrier(new RoaSectorSurface.Profile{zoneId="z_10_07",width=320,depth=320,gain=160},JsonUtility.FromJson<RoaSectorSurface.Route>(valid));}catch(InvalidOperationException){wrongOwner=true;}if(!wrongOwner)throw new InvalidOperationException("Foreign JsonUtility entry barrier accepted");
            Debug.Log("[ENTRY BARRIER JSONUTILITY] PASS absent="+absent+" valid=1 malformed="+rejected+" wrongOwner=1; actual original Unity JsonUtility; no physics");
        }
        private static bool Drive(RoaSectorSurface.Profile p,string id,List<Vector2> points,JObject vehicle,bool expectTruckStop)
        {
            var walker=new GameObject("SectorVehicleHull");
            var relief=Resources.Load<RoaGlobalMapRelief>(RoaGlobalMapRelief.ResourceKey);
            var hull=RoaVehicleCatalog.Hull.Parse((JObject)vehicle["hull"]);
            Vector2 direction=(points[1]-points[0]).normalized;
            // Centre the authored hull on the carriageway; the cab's driver is off centre.
            Vector2 first=points[0]+new Vector2(-direction.y,direction.x)*hull.OffsetX;
            walker.transform.position=new Vector3(first.x,RoaSectorSurface.Height(p,relief,first.x,first.y,true)+1.05f,first.y);
            walker.transform.rotation=Quaternion.LookRotation(new Vector3(direction.x,0,direction.y));
            var body=walker.AddComponent<CharacterController>();body.height=RoaGameBootstrap.PlayerHeight;body.center=Vector3.zero;
            var player=walker.AddComponent<RoaPlayerController>();Awake.Invoke(player,null);
            player.ApplyVehicleState(new JObject{["itemId"]=vehicle["itemId"],["speed"]=vehicle["tiers"][0]["speed"],["hull"]=vehicle["hull"].DeepClone(),["turnStillDeg"]=vehicle["turnStillDeg"]?.DeepClone(),["turnFullDeg"]=vehicle["turnFullDeg"]?.DeepClone()});
            try
            {
                // Mounted no-input frames resolve the full hull before the
                // controller moves, exactly as ReadInputAndMove does at runtime.
                // Keep the original 20 frames and downward displacement.
                for(int settle=0;settle<20;settle++)
                {
                    var settleMotion=(Vector3)Resolve.Invoke(player,new object[]{Vector3.zero,Vector3.zero});
                    settleMotion.y=-.04f;body.Move(settleMotion);
                }
                for(int i=1;i<points.Count;i++)
                {
                    direction=(points[i]-points[i-1]).normalized;
                    Vector2 target=points[i]+new Vector2(-direction.y,direction.x)*hull.OffsetX;
                    if(!ApplyOriginalGuardedTurn(p,id,player,walker,body,direction,expectTruckStop))return false;
                    Physics.SyncTransforms();
                    var args=new object[]{walker.transform.position,walker.transform.rotation,Vector3.zero};
                    float overlap=(float)Penetration.Invoke(player,args);
                    if(overlap>.08f)
                    {
                        if(expectTruckStop&&SideGuardPenetration(player,walker,body,hull,id)>.08f)return false;
                        FailureDiagnostic(p,id,vehicle,player,walker,body,hull,walker.transform.position,new Vector3(direction.x,0,direction.y)*.12f,"turn-overlap-before-resolve");
                        var hullProbe=(BoxCollider)typeof(RoaPlayerController).GetField("_hullProbe",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(player);
                        Vector3 centre=walker.transform.position-Vector3.up*body.height*.5f+walker.transform.rotation*hull.LocalCenter;
                        var contacts=new List<string>();
                        foreach(var contact in Physics.OverlapBox(centre,hull.HalfExtents,walker.transform.rotation,Physics.DefaultRaycastLayers,QueryTriggerInteraction.Ignore).Where(c=>c!=body))
                            if(Physics.ComputePenetration(hullProbe,centre,walker.transform.rotation,contact,contact.transform.position,contact.transform.rotation,out Vector3 push,out float depth))
                                contacts.Add(contact.name+" push "+push+" depth "+depth+" "+contact.bounds);
                        throw new InvalidOperationException($"Vehicle hull intersects bridge at turn {p.zoneId}/{id}/{vehicle["itemId"]}: {walker.transform.position}, overlap {overlap}; contacts "+string.Join("; ",contacts));
                    }
                    Vector3 lastResolvePosition=walker.transform.position,lastResolvePlanar=Vector3.zero;
                    int attempts=Mathf.CeilToInt(Vector2.Distance(new Vector2(walker.transform.position.x,walker.transform.position.z),target)/.12f)*3+30;
                    for(int j=0;j<attempts;j++)
                    {
                        Vector2 delta=target-new Vector2(walker.transform.position.x,walker.transform.position.z);
                        if(delta.magnitude<.08f)break;
                        delta=delta.normalized*Mathf.Min(.12f,delta.magnitude);
                        lastResolvePosition=walker.transform.position;lastResolvePlanar=new Vector3(delta.x,0,delta.y);
                        var motion=(Vector3)Resolve.Invoke(player,new object[]{lastResolvePlanar,Vector3.zero});
                        motion.y=-.04f;body.Move(motion);
                    }
                    Vector2 reached=new Vector2(walker.transform.position.x,walker.transform.position.z);
                    if(Vector2.Distance(reached,target)>.55f)
                    {
                        FailureDiagnostic(p,id,vehicle,player,walker,body,hull,lastResolvePosition,lastResolvePlanar,"blocked-after-last-original-resolve");
                        if(expectTruckStop&&(SideGuardPenetration(player,walker,body,hull,id)>.08f
                            || ExpectedTypedEntryGuardCastStop(p,id,player,walker,lastResolvePosition,lastResolvePlanar)))return false;
                        Vector3 centre=walker.transform.position-Vector3.up*body.height*.5f+walker.transform.rotation*hull.LocalCenter;
                        string contacts=string.Join("; ",Physics.OverlapBox(centre,hull.HalfExtents+Vector3.one*.1f,walker.transform.rotation,Physics.DefaultRaycastLayers,QueryTriggerInteraction.Ignore).Where(c=>c!=body).Select(c=>c.name+" "+c.bounds));
                        throw new InvalidOperationException($"Vehicle blocked {p.zoneId}/{id}/{vehicle["itemId"]}: reached {walker.transform.position}, target {target}; contacts {contacts}");
                    }
                }
                if(expectTruckStop&&Environment.GetEnvironmentVariable("ROA_VEHICLE_DIAGNOSTIC_ON_FAILURE")=="1")
                {
                    var entryBridge=p.bridges.Single(b=>b.id==id);var wings=RoaSectorSurface.BridgeEntryWings(p,entryBridge);Vector3 barrier=(wings[0].center+wings[1].center)*.5f;
                    Vector3 hullCenter=walker.transform.position-Vector3.up*body.height*.5f+walker.transform.rotation*hull.LocalCenter;
                    float along=Vector3.Dot(hullCenter-barrier,wings[0].direction),across=Vector3.Dot(hullCenter-barrier,wings[0].side);
                    float alongRadius=Mathf.Abs(Vector3.Dot(walker.transform.right,wings[0].direction))*hull.HalfExtents.x+Mathf.Abs(Vector3.Dot(walker.transform.forward,wings[0].direction))*hull.HalfExtents.z;
                    float acrossRadius=Mathf.Abs(Vector3.Dot(walker.transform.right,wings[0].side))*hull.HalfExtents.x+Mathf.Abs(Vector3.Dot(walker.transform.forward,wings[0].side))*hull.HalfExtents.z;
                    object V(Vector3 q)=>new{x=q.x,y=q.y,z=q.z};
                    Debug.Log("[UNEXPECTED ORE CROSSING POSE] "+JsonConvert.SerializeObject(new{zone=p.zoneId,route=id,bodyPosition=V(walker.transform.position),bodyHeight=body.height,actualYaw=walker.transform.eulerAngles.y,hullCenter=V(hullCenter),hullHalfExtents=V(hull.HalfExtents),barrierCenter=V(barrier),barrierDirection=V(wings[0].direction),barrierFront=-wings[0].halfDepth,barrierBack=wings[0].halfDepth,barrierBottom=barrier.y,barrierTop=barrier.y+wings[0].height,hullAlongMin=along-alongRadius,hullAlongMax=along+alongRadius,hullAcrossMin=across-acrossRadius,hullAcrossMax=across+acrossRadius,hullBottom=hullCenter.y-hull.HalfExtents.y,hullTop=hullCenter.y+hull.HalfExtents.y,runtimePhysicsChanged=false,acceptanceChanged=false}));
                    FailureDiagnostic(p,id,vehicle,player,walker,body,hull,walker.transform.position,new Vector3(direction.x,0,direction.y)*.12f,"unexpected-ore-completed-current-pose-cast");
                }
                return true;
            }
            finally{Object.DestroyImmediate(walker);}
        }
        // Optional evidence only. Query the exact original first CastHull inputs
        // (including its penetration push), without changing runtime decisions.
        private static void FailureDiagnostic(RoaSectorSurface.Profile p,string id,JObject vehicle,
            RoaPlayerController player,GameObject walker,CharacterController body,RoaVehicleCatalog.Hull hull,
            Vector3 position,Vector3 planar,string phase)
        {
            if(Environment.GetEnvironmentVariable("ROA_VEHICLE_DIAGNOSTIC_ON_FAILURE")!="1")return;
            try
            {
                const BindingFlags instance=BindingFlags.Instance|BindingFlags.NonPublic,stat=BindingFlags.Static|BindingFlags.NonPublic;
                var type=typeof(RoaPlayerController);Quaternion rotation=walker.transform.rotation;
                var centerMethod=type.GetMethod("HullCenter",instance);var ownMethod=type.GetMethod("IsOwnHullContact",instance);
                int mask=(int)type.GetProperty("HullMask",stat).GetValue(null);
                float skin=(float)type.GetField("HullSkin",stat).GetRawConstantValue(),walkable=(float)type.GetField("HullWalkableNormalY",stat).GetRawConstantValue();
                float contact=(float)type.GetField("HullContactDepth",stat).GetRawConstantValue(),maxPush=(float)type.GetField("HullMaxPushPerFrame",stat).GetRawConstantValue();
                var penetrationArgs=new object[]{position,rotation,Vector3.zero};float depth=(float)Penetration.Invoke(player,penetrationArgs);Vector3 push=(Vector3)penetrationArgs[2];
                push=depth>contact*2?Vector3.ClampMagnitude(push,maxPush):Vector3.zero;
                Vector3 queryPosition=position+push,center=(Vector3)centerMethod.Invoke(player,new object[]{queryPosition,rotation});
                float run=planar.magnitude;Vector3 direction=run>0?planar/run:walker.transform.forward;float distance=run+skin;
                bool Own(Collider c)=>(bool)ownMethod.Invoke(player,new object[]{c});
                object V(Vector3 v)=>new {x=v.x,y=v.y,z=v.z};
                string PathOf(Transform t){var names=new List<string>();for(var at=t;at!=null;at=at.parent)names.Add(at.name);names.Reverse();return string.Join("/",names);}
                object Hit(RaycastHit h){bool own=Own(h.collider),zero=h.distance<=0&&h.point==Vector3.zero;float dot=Vector3.Dot(h.normal,direction);return new{collider=h.collider!=null?h.collider.name:null,path=h.collider!=null?PathOf(h.collider.transform):null,distance=h.distance,point=V(h.point),normal=V(h.normal),triangleIndex=h.triangleIndex,ownContact=own,zeroDistanceAndPoint=zero,walkableNormal=h.normal.y>walkable,dotMotion=dot,legacyNormalFilterEligible=!own&&!zero&&h.normal.y<=walkable&&dot<0};}
                var casts=Physics.BoxCastAll(center,hull.HalfExtents,direction,rotation,distance,mask,QueryTriggerInteraction.Ignore).OrderBy(h=>h.distance).Select(Hit).ToArray();
                var selectedArgs=new object[]{queryPosition,rotation,direction,distance,default(RaycastHit)};
                bool selected=(bool)type.GetMethod("CastHull",instance).Invoke(player,selectedArgs);
                var probe=(BoxCollider)type.GetField("_hullProbe",instance).GetValue(player);var overlaps=new List<object>();
                foreach(var other in Physics.OverlapBox(center,hull.HalfExtents,rotation,mask,QueryTriggerInteraction.Ignore))
                {if(Own(other))continue;if(Physics.ComputePenetration(probe,center,rotation,other,other.transform.position,other.transform.rotation,out Vector3 normal,out float amount))overlaps.Add(new{collider=other.name,path=PathOf(other.transform),normal=V(normal),distance=amount,originalPenetrationSkipped=Mathf.Abs(normal.y)>walkable});}
                var ground=new List<object>();foreach(float x in new[]{-hull.HalfExtents.x,0,hull.HalfExtents.x})foreach(float z in new[]{-hull.HalfExtents.z,0,hull.HalfExtents.z})
                {Vector3 at=center+rotation*new Vector3(x,0,z),origin=new Vector3(at.x,center.y+10,at.z);var hits=Physics.RaycastAll(origin,Vector3.down,30,mask,QueryTriggerInteraction.Ignore).Where(h=>!Own(h.collider)).OrderBy(h=>h.distance).Select(h=>new{collider=h.collider.name,path=PathOf(h.collider.transform),point=V(h.point),normal=V(h.normal),distance=h.distance,triangleIndex=h.triangleIndex}).ToArray();ground.Add(new{origin=V(origin),hits});}
                Debug.Log("[VEHICLE FAILURE DIAGNOSTIC] "+JsonConvert.SerializeObject(new{schema="roa.actualVehicleFailureCastDiagnostic.v1",zone=p.zoneId,route=id,vehicle=vehicle.Value<string>("itemId"),phase,originalResolvePosition=V(position),currentBodyPosition=V(walker.transform.position),originalPlanar=V(planar),penetrationDepth=depth,originalAppliedPush=V(push),queryCenter=V(center),halfExtents=V(hull.HalfExtents),rotation=new{x=rotation.x,y=rotation.y,z=rotation.z,w=rotation.w},direction=V(direction),distance,mask,skin,walkableNormalY=walkable,boxCastAll=casts,originalCastHullSelected=selected,selectedHit=selected?Hit((RaycastHit)selectedArgs[4]):null,overlaps,groundRays=ground,runtimeDecisionChanged=false}));
            }
            catch(Exception error){Debug.LogWarning("[VEHICLE FAILURE DIAGNOSTIC ERROR] "+error);}
        }
        // Apply the actual mounted runtime turn and its rear-axle displacement.
        // Full headings stay mandatory except for the explicitly expected, physically proven ore truck stop.
        private static bool ApplyOriginalGuardedTurn(RoaSectorSurface.Profile p,string id,RoaPlayerController player,GameObject walker,CharacterController body,Vector2 direction,bool expectTruckStop)
        {
            const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
            var type=typeof(RoaPlayerController);var setYaw=type.GetMethod("SetYaw",flags);var guard=type.GetMethod("GuardHullTurn",flags);var yawField=type.GetField("_yawDeg",flags);var pivotField=type.GetField("_hullPivotShift",flags);
            float targetYaw=Mathf.Atan2(direction.x,direction.y)*Mathf.Rad2Deg;
            bool blockedTurnObserved=false;
            for(int attempt=0;attempt<8*60;attempt++)
            {
                float previousYaw=(float)yawField.GetValue(player);Quaternion previousRotation=walker.transform.rotation;Vector3 previousPosition=walker.transform.position;
                if(Mathf.Abs(Mathf.DeltaAngle(previousYaw,targetYaw))<=.00001f)return true;
                // The probe is stationary between route segments: apply the
                // same maximum still-steering increment as RideVehicle at 60Hz.
                // GuardHullTurn checks endpoint poses, so an entire bend must
                // never be submitted as a single synthetic frame.
                float nextYaw=Mathf.MoveTowardsAngle(previousYaw,targetYaw,player.VehicleTurnStillDeg/60f);
                setYaw.Invoke(player,new object[]{nextYaw});pivotField.SetValue(player,Vector3.zero);bool turnLimited=(bool)guard.Invoke(player,new object[]{previousYaw,previousRotation});
                Vector3 pivot=(Vector3)pivotField.GetValue(player);var motion=(Vector3)Resolve.Invoke(player,new object[]{Vector3.zero,pivot});motion.y=-.04f;body.Move(motion);Physics.SyncTransforms();pivotField.SetValue(player,Vector3.zero);
                if(turnLimited&&expectTruckStop&&ExpectedTypedEntryGuardTurnStop(p,id,player,walker,previousPosition,previousRotation,previousYaw,nextYaw,pivot))return false;
                if(turnLimited&&!blockedTurnObserved)
                {
                    ObserveOriginalBlockedOreTurn(p,id,player,walker,previousPosition,previousRotation,previousYaw,nextYaw,pivot);
                    blockedTurnObserved=true;
                }
                if(Mathf.Abs(Mathf.DeltaAngle((float)yawField.GetValue(player),targetYaw))<=.00001f)return true;
                if(Mathf.Abs(Mathf.DeltaAngle(previousYaw,(float)yawField.GetValue(player)))<=.00001f&&(walker.transform.position-previousPosition).sqrMagnitude<.00000001f)break;
            }
            throw new InvalidOperationException("Original runtime guarded turn cannot reach route heading "+p.zoneId+"/"+id+" at "+walker.transform.position);
        }
        // Accept only the physically expected truck stop at this typed entrance.
        // Original GuardHullTurn must have rejected a finite candidate pose; its
        // sole eligible contact must be the uniquely owned saved collider whose
        // complete geometry is the two exact authored entry wings.
        private static bool ExpectedTypedEntryGuardTurnStop(RoaSectorSurface.Profile p,string id,RoaPlayerController player,GameObject walker,Vector3 previousPosition,Quaternion previousRotation,float previousYaw,float requestedYaw,Vector3 acceptedPivot)
        {
            if(p.zoneId!="z_12_13"||id!="ore_bank_service_walkway"||player.VehicleItemId!="armyTruck")return false;
            var bridge=(p.bridges??Array.Empty<RoaSectorSurface.Route>()).SingleOrDefault(b=>b.id==id);
            if(bridge==null||!RoaSectorSurface.HasEntryBarrier(p,bridge))return false;
            const BindingFlags instance=BindingFlags.Instance|BindingFlags.NonPublic,stat=BindingFlags.Static|BindingFlags.NonPublic;
            var type=typeof(RoaPlayerController);float contact=(float)type.GetField("HullContactDepth",stat).GetRawConstantValue();
            if(Mathf.Abs(Mathf.DeltaAngle(previousYaw,requestedYaw))>player.VehicleTurnStillDeg/60f+.00001f)return false;
            Quaternion proposedRotation=Quaternion.Euler(0,requestedYaw,0);
            Vector3 proposedPivot=(Vector3)type.GetMethod("HullPivotShift",instance).Invoke(player,new object[]{previousRotation,proposedRotation}),proposedPosition=previousPosition+proposedPivot;
            var beforeArgs=new object[]{previousPosition,previousRotation,Vector3.zero};float before=(float)Penetration.Invoke(player,beforeArgs);
            var proposedArgs=new object[]{proposedPosition,proposedRotation,Vector3.zero};float proposed=(float)Penetration.Invoke(player,proposedArgs);
            var achievedArgs=new object[]{walker.transform.position,walker.transform.rotation,Vector3.zero};float achieved=(float)Penetration.Invoke(player,achievedArgs);
            if(before>contact||achieved>contact||proposed<=contact||(bool)type.GetMethod("HullDepthAllowed",stat).Invoke(null,new object[]{before,proposed}))return false;
            var location=Object.FindFirstObjectByType<RoaUnityLocationScene>();if(location==null||location.LocationId!=p.locationId)return false;
            Vector3 center=(Vector3)type.GetMethod("HullCenter",instance).Invoke(player,new object[]{proposedPosition,proposedRotation});
            var hull=(RoaVehicleCatalog.Hull)type.GetField("_hull",instance).GetValue(player);var probe=(BoxCollider)type.GetField("_hullProbe",instance).GetValue(player);
            int mask=(int)type.GetProperty("HullMask",stat).GetValue(null);float walkable=(float)type.GetField("HullWalkableNormalY",stat).GetRawConstantValue();
            MeshCollider onlyGuard=null;float guardDepth=0;int eligible=0;
            foreach(var other in Physics.OverlapBox(center,hull.HalfExtents,proposedRotation,mask,QueryTriggerInteraction.Ignore))
            {
                if((bool)type.GetMethod("IsOwnHullContact",instance).Invoke(player,new object[]{other}))continue;
                if(!Physics.ComputePenetration(probe,center,proposedRotation,other,other.transform.position,other.transform.rotation,out Vector3 normal,out float depth))continue;
                if(Mathf.Abs(normal.y)>walkable||new Vector2(normal.x,normal.z).sqrMagnitude<.000001f)continue;
                var mesh=other as MeshCollider;
                if(mesh==null||!mesh.enabled||mesh.isTrigger||!mesh.gameObject.activeInHierarchy||mesh.sharedMesh==null||!mesh.sharedMesh.isReadable||!AssetDatabase.Contains(mesh.sharedMesh)||!mesh.transform.IsChildOf(location.transform)||mesh.name!="BridgeWaterSideGuards_"+id||mesh.transform.parent?.name!="SectorSurface_AUTHORED")return false;
                onlyGuard=mesh;guardDepth=depth;eligible++;
            }
            if(eligible!=1||onlyGuard==null||guardDepth<=contact||location.GetComponentsInChildren<MeshCollider>(true).Count(c=>c.name==onlyGuard.name&&c.enabled&&c.gameObject.activeInHierarchy)!=1)return false;
            if(!SavedGuardIsOnlyExactEntryWings(p,bridge,onlyGuard,out int[] counts))return false;
            object V(Vector3 q)=>new{x=q.x,y=q.y,z=q.z};
            Debug.Log("[EXPECTED TYPED ORE ENTRY TURN STOP] "+JsonConvert.SerializeObject(new{zone=p.zoneId,bridge=id,previousYaw,requestedYaw,achievedYaw=walker.transform.eulerAngles.y,previousPosition=V(previousPosition),proposedPosition=V(proposedPosition),proposedPivot=V(proposedPivot),acceptedPivot=V(acceptedPivot),originalDepthBefore=before,originalDepthProposed=proposed,originalDepthAchieved=achieved,guardDepth,onlyEligibleOwnedCollider=true,exactSavedWingTriangleCounts=counts,actualOriginalGuardRefused=true,ordinaryHeadingsRequired=true,runtimePhysicsChanged=false}));
            return true;
        }
        private static bool SavedGuardIsOnlyExactEntryWings(RoaSectorSurface.Profile p,RoaSectorSurface.Route bridge,MeshCollider guard,out int[] counts)
        {
            counts=new int[2];var wings=RoaSectorSurface.BridgeEntryWings(p,bridge);if(wings.Length!=2)return false;
            int[] indices=guard.sharedMesh.triangles;Vector3[] vertices=guard.sharedMesh.vertices;if(indices.Length!=24*3)return false;
            var route=bridge.points!=null&&bridge.points.Length>1?bridge.points:new[]{bridge.a,bridge.b};float[] slopes=new float[2];
            for(int w=0;w<2;w++)
            {
                int nearest=0;float best=float.PositiveInfinity;
                for(int k=1;k<route.Length;k++)
                {
                    var a=route[k-1];var b=route[k];float dx=b.x-a.x,dz=b.z-a.z,t=Mathf.Clamp01(((wings[w].center.x-a.x)*dx+(wings[w].center.z-a.z)*dz)/Mathf.Max(.00001f,dx*dx+dz*dz));
                    float distance=new Vector2(wings[w].center.x-a.x-dx*t,wings[w].center.z-a.z-dz*t).magnitude;if(distance<best){best=distance;nearest=k;}
                }
                if(nearest>0){var a=route[nearest-1];var b=route[nearest];var tangent=new Vector2(b.x-a.x,b.z-a.z);float run=tangent.magnitude;if(run>.001f)slopes[w]=Vector2.Dot(new Vector2(wings[w].direction.x,wings[w].direction.z),tangent/run)*(b.h-a.h)/run;}
            }
            const float epsilon=.0001f;
            for(int t=0;t<indices.Length;t+=3)
            {
                bool classified=false;
                for(int w=0;w<2;w++)
                {
                    var wing=wings[w];Vector3[] q=new Vector3[3];
                    for(int i=0;i<3;i++){Vector3 local=guard.transform.TransformPoint(vertices[indices[t+i]])-wing.center;float along=Vector3.Dot(local,wing.direction);q[i]=new Vector3(along,Vector3.Dot(local,wing.side),local.y-along*slopes[w]);}
                    if(q.Any(v=>Mathf.Abs(v.x)>wing.halfDepth+epsilon||Mathf.Abs(v.y)>wing.halfWidth+epsilon||v.z < -epsilon||v.z>wing.height+epsilon))continue;
                    bool face=q.All(v=>Mathf.Abs(v.x+wing.halfDepth)<=epsilon)||q.All(v=>Mathf.Abs(v.x-wing.halfDepth)<=epsilon)||q.All(v=>Mathf.Abs(v.y+wing.halfWidth)<=epsilon)||q.All(v=>Mathf.Abs(v.y-wing.halfWidth)<=epsilon)||q.All(v=>Mathf.Abs(v.z)<=epsilon)||q.All(v=>Mathf.Abs(v.z-wing.height)<=epsilon);
                    if(!face)continue;counts[w]++;classified=true;break;
                }
                if(!classified)return false;
            }
            return counts[0]==12&&counts[1]==12;
        }
        // A refused finite turn is NOT an accepted stop unless the exact entry
        // wing is proven. This readonly witness keeps the original FAIL intact:
        // the saved guard mesh also contains side rails, so name alone is insufficient.
        private static void ObserveOriginalBlockedOreTurn(RoaSectorSurface.Profile p,string id,RoaPlayerController player,GameObject walker,Vector3 previousPosition,Quaternion previousRotation,float previousYaw,float requestedYaw,Vector3 acceptedPivot)
        {
            if(Environment.GetEnvironmentVariable("ROA_VEHICLE_DIAGNOSTIC_ON_FAILURE")!="1"||p.zoneId!="z_12_13"||id!="ore_bank_service_walkway")return;
            const BindingFlags instance=BindingFlags.Instance|BindingFlags.NonPublic,stat=BindingFlags.Static|BindingFlags.NonPublic;
            var type=typeof(RoaPlayerController);Quaternion proposedRotation=Quaternion.Euler(0,requestedYaw,0);
            Vector3 proposedPivot=(Vector3)type.GetMethod("HullPivotShift",instance).Invoke(player,new object[]{previousRotation,proposedRotation}),proposedPosition=previousPosition+proposedPivot;
            var beforeArgs=new object[]{previousPosition,previousRotation,Vector3.zero};float before=(float)Penetration.Invoke(player,beforeArgs);
            var proposedArgs=new object[]{proposedPosition,proposedRotation,Vector3.zero};float proposed=(float)Penetration.Invoke(player,proposedArgs);
            var achievedArgs=new object[]{walker.transform.position,walker.transform.rotation,Vector3.zero};float achieved=(float)Penetration.Invoke(player,achievedArgs);
            bool originalDepthAllowed=(bool)type.GetMethod("HullDepthAllowed",stat).Invoke(null,new object[]{before,proposed});
            Vector3 center=(Vector3)type.GetMethod("HullCenter",instance).Invoke(player,new object[]{proposedPosition,proposedRotation});
            var hull=(RoaVehicleCatalog.Hull)type.GetField("_hull",instance).GetValue(player);var probe=(BoxCollider)type.GetField("_hullProbe",instance).GetValue(player);
            int mask=(int)type.GetProperty("HullMask",stat).GetValue(null);float walkable=(float)type.GetField("HullWalkableNormalY",stat).GetRawConstantValue();
            var location=Object.FindFirstObjectByType<RoaUnityLocationScene>();var contacts=new List<object>();
            object V(Vector3 q)=>new{x=q.x,y=q.y,z=q.z};
            foreach(var other in Physics.OverlapBox(center,hull.HalfExtents,proposedRotation,mask,QueryTriggerInteraction.Ignore))
            {
                if((bool)type.GetMethod("IsOwnHullContact",instance).Invoke(player,new object[]{other}))continue;
                if(!Physics.ComputePenetration(probe,center,proposedRotation,other,other.transform.position,other.transform.rotation,out Vector3 normal,out float depth))continue;
                bool counts=Mathf.Abs(normal.y)<=walkable&&new Vector2(normal.x,normal.z).sqrMagnitude>=.000001f;
                var mesh=other as MeshCollider;bool ownedTypedGuard=location!=null&&location.LocationId==p.locationId&&mesh!=null&&mesh.enabled&&!mesh.isTrigger&&mesh.gameObject.activeInHierarchy&&mesh.sharedMesh!=null&&mesh.sharedMesh.isReadable&&AssetDatabase.Contains(mesh.sharedMesh)&&mesh.transform.IsChildOf(location.transform)&&mesh.name=="BridgeWaterSideGuards_"+id&&mesh.transform.parent?.name=="SectorSurface_AUTHORED";
                int ownedCount=ownedTypedGuard?location.GetComponentsInChildren<MeshCollider>(true).Count(c=>c.name==mesh.name&&c.enabled&&c.gameObject.activeInHierarchy):0;
                contacts.Add(new{collider=other.name,depth,normal=V(normal),countsInOriginalHullPenetration=counts,ownedTypedGuard,ownedCount,exactEntryWingIndependentlyProven=false});
            }
            var bridge=p.bridges.Single(b=>b.id==id);var wings=RoaSectorSurface.BridgeEntryWings(p,bridge);
            Debug.Log("[BLOCKED FINITE ORE TURN WITNESS] "+JsonConvert.SerializeObject(new{schema="roa.actualBlockedFiniteOreTurn.v1",zone=p.zoneId,route=id,previousPosition=V(previousPosition),previousYaw,requestedYaw,actualAchievedYaw=walker.transform.eulerAngles.y,actualAchievedPosition=V(walker.transform.position),proposedPivot=V(proposedPivot),proposedPosition=V(proposedPosition),actualAcceptedPivot=V(acceptedPivot),originalDepthBefore=before,originalDepthProposed=proposed,originalDepthAchieved=achieved,originalDepthAllowed,proposedPush=V((Vector3)proposedArgs[2]),proposedHullCenter=V(center),hullHalfExtents=V(hull.HalfExtents),wings=wings.Select(w=>new{center=V(w.center),direction=V(w.direction),side=V(w.side),w.halfDepth,w.halfWidth,w.height}).ToArray(),contacts,expectedStopAccepted=false,originalFullHeadingRequirementRetained=true,runtimePhysicsChanged=false}));
        }
        private static bool ExpectedTypedEntryGuardCastStop(RoaSectorSurface.Profile p,string id,RoaPlayerController player,GameObject walker,Vector3 originalPosition,Vector3 originalPlanar)
        {
            var bridge=(p.bridges??Array.Empty<RoaSectorSurface.Route>()).SingleOrDefault(b=>b.id==id);
            if(bridge==null||!RoaSectorSurface.HasEntryBarrier(p,bridge)||originalPlanar.sqrMagnitude==0)return false;
            const BindingFlags instance=BindingFlags.Instance|BindingFlags.NonPublic,stat=BindingFlags.Static|BindingFlags.NonPublic;
            var type=typeof(RoaPlayerController);Quaternion rotation=walker.transform.rotation;float skin=(float)type.GetField("HullSkin",stat).GetRawConstantValue(),contact=(float)type.GetField("HullContactDepth",stat).GetRawConstantValue(),maxPush=(float)type.GetField("HullMaxPushPerFrame",stat).GetRawConstantValue();
            var penetration=new object[]{originalPosition,rotation,Vector3.zero};float depth=(float)Penetration.Invoke(player,penetration);Vector3 push=(Vector3)penetration[2];push=depth>contact*2?Vector3.ClampMagnitude(push,maxPush):Vector3.zero;
            Vector3 direction=originalPlanar.normalized;var args=new object[]{originalPosition+push,rotation,direction,originalPlanar.magnitude+skin,default(RaycastHit)};
            if(!(bool)type.GetMethod("CastHull",instance).Invoke(player,args))return false;var hit=(RaycastHit)args[4];var collider=hit.collider as MeshCollider;
            var location=Object.FindFirstObjectByType<RoaUnityLocationScene>();
            if(location==null||location.LocationId!=p.locationId||collider==null||!collider.enabled||collider.isTrigger||!collider.gameObject.activeInHierarchy||collider.sharedMesh==null||!collider.sharedMesh.isReadable||!AssetDatabase.Contains(collider.sharedMesh)||!collider.transform.IsChildOf(location.transform)||collider.name!="BridgeWaterSideGuards_"+id||collider.transform.parent?.name!="SectorSurface_AUTHORED"||hit.triangleIndex<0||Vector3.Dot(hit.normal,direction)>=0)return false;
            var owned=location.GetComponentsInChildren<MeshCollider>(true).Where(c=>c.name==collider.name&&c.enabled&&c.gameObject.activeInHierarchy).ToArray();if(owned.Length!=1||owned[0]!=collider)return false;
            int[] indices=collider.sharedMesh.triangles;Vector3[] vertices=collider.sharedMesh.vertices;int start=hit.triangleIndex*3;if(start+2>=indices.Length)return false;
            var triangle=new[]{0,1,2}.Select(i=>collider.transform.TransformPoint(vertices[indices[start+i]])).ToArray();
            foreach(var wing in RoaSectorSurface.BridgeEntryWings(p,bridge))
            {
                // Only the real gate-side face of an exact authored wing qualifies.
                const float floatStorageEpsilon=.0001f;
                // Mirror BridgeStructure.Box exactly: nearest route segment at
                // wing.center, tangent projection, then remove its vertical shear.
                var wingRoute=bridge.points!=null&&bridge.points.Length>1?bridge.points:new[]{bridge.a,bridge.b};
                int wingNearest=0;float wingBest=float.PositiveInfinity,wingSlopeY=0;
                for(int k=1;k<wingRoute.Length;k++)
                {
                    var a=wingRoute[k-1];var b=wingRoute[k];float dx=b.x-a.x,dz=b.z-a.z;
                    float t=Mathf.Clamp01(((wing.center.x-a.x)*dx+(wing.center.z-a.z)*dz)/Mathf.Max(.00001f,dx*dx+dz*dz));
                    float distance=new Vector2(wing.center.x-a.x-dx*t,wing.center.z-a.z-dz*t).magnitude;
                    if(distance<wingBest){wingBest=distance;wingNearest=k;}
                }
                if(wingNearest>0)
                {
                    var a=wingRoute[wingNearest-1];var b=wingRoute[wingNearest];var tangent=new Vector2(b.x-a.x,b.z-a.z);float run=tangent.magnitude;
                    if(run>.001f)wingSlopeY=Vector2.Dot(new Vector2(wing.direction.x,wing.direction.z),tangent/run)*(b.h-a.h)/run;
                }
                bool OnEntryFace(Vector3 point){Vector3 local=point-wing.center;float along=Vector3.Dot(local,wing.direction),height=local.y-along*wingSlopeY;return Mathf.Abs(along+wing.halfDepth)<=floatStorageEpsilon&&Mathf.Abs(Vector3.Dot(local,wing.side))<=wing.halfWidth+floatStorageEpsilon&&height>=-floatStorageEpsilon&&height<=wing.height+floatStorageEpsilon;}
                if(!OnEntryFace(hit.point)||!triangle.All(OnEntryFace)||Vector3.Dot(hit.normal,-wing.direction)<.999f)continue;
                Debug.Log("[EXPECTED TYPED ORE ENTRY GUARD STOP] "+JsonConvert.SerializeObject(new{zone=p.zoneId,bridge=id,hit.distance,point=new[]{hit.point.x,hit.point.y,hit.point.z},normal=new[]{hit.normal.x,hit.normal.y,hit.normal.z},hit.triangleIndex,penetrationDepth=depth,originalCastHullSelected=true,sameOwnedSavedGuard=true,exactAuthoredEntryWingFace=true}));return true;
            }
            return false;
        }
        private static float SideGuardPenetration(RoaPlayerController player,GameObject walker,CharacterController body,RoaVehicleCatalog.Hull hull,string bridgeId)
        {
            var hullProbe=(BoxCollider)typeof(RoaPlayerController).GetField("_hullProbe",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(player);
            Vector3 centre=walker.transform.position-Vector3.up*body.height*.5f+walker.transform.rotation*hull.LocalCenter;
            float depth=0;
            foreach(var contact in Physics.OverlapBox(centre,hull.HalfExtents,walker.transform.rotation,Physics.DefaultRaycastLayers,QueryTriggerInteraction.Ignore))
            {
                if(contact.name!="BridgeWaterSideGuards_"+bridgeId)continue;
                if(Physics.ComputePenetration(hullProbe,centre,walker.transform.rotation,contact,contact.transform.position,contact.transform.rotation,out _,out float hitDepth))
                    depth=Mathf.Max(depth,hitDepth);
            }
            return depth;
        }
    }
}
