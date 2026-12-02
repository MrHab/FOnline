using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Kromka;
using Kromka.Authoring;
using Kromka.EditorTools;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using Object=UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    public static class RoaRoomAppearanceProbe
    {
        public static void CircuitVent()
        {
            try
            {
                string repository=Path.GetFullPath(Path.Combine(Application.dataPath,"../.."));
                string output=Environment.GetEnvironmentVariable("ROA_ROOM_CAPTURE")??Path.Combine(repository,"Build/RoomAppearance");
                Directory.CreateDirectory(output);
                EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.ScenePath("coreZone"));
                var location=Object.FindFirstObjectByType<RoaUnityLocationScene>();
                var markers=location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>();
                var vent=markers.Single(m=>m.StableObjectId=="coreLabCircuit_vent").transform;
                var door=markers.Single(m=>m.StableObjectId=="coreLabCircuit_door").transform;
                Physics.SyncTransforms();
                foreach(var side in new[]{vent.right,-vent.right,vent.forward,-vent.forward})
                {
                    var origin=vent.position+side*2f+Vector3.up;
                    if(!Physics.Raycast(origin,-side,out var hit,2f,~0,QueryTriggerInteraction.Ignore)
                        || !hit.collider.transform.IsChildOf(vent) || Mathf.Abs(hit.distance-1.125f)>.02f)
                        throw new InvalidOperationException("Circuit vent side does not match its 1.75 m footprint: "+side);
                }
                var meshes=vent.GetComponentsInChildren<MeshFilter>();
                var bounds=vent.GetComponentsInChildren<MeshRenderer>().Select(r=>r.bounds).Aggregate((a,b)=>{a.Encapsulate(b);return a;});
                if(Mathf.Abs(bounds.min.y-vent.position.y)>.035f || bounds.size.y<=2.6f || bounds.size.y>=4f)
                    throw new InvalidOperationException("Circuit vent height or foundation is misplaced: "+bounds);
                RoaCoreZoneSceneFilter.HideRetired(location);
                foreach(var light in Object.FindObjectsByType<Light>(FindObjectsInactive.Exclude))light.enabled=false;
                RenderSettings.ambientMode=AmbientMode.Flat;
                RenderSettings.ambientLight=new Color(.43f,.43f,.41f);
                RenderSettings.fog=false;
                var sun=new GameObject("VentProbeSun").AddComponent<Light>();
                sun.type=LightType.Directional;sun.intensity=1.05f;sun.shadows=LightShadows.Soft;sun.transform.rotation=Quaternion.Euler(52,-35,0);
                var camera=new GameObject("VentProbeCamera").AddComponent<Camera>();
                camera.clearFlags=CameraClearFlags.SolidColor;camera.backgroundColor=new Color(.35f,.37f,.36f);
                camera.fieldOfView=30;
                var aim=bounds.center;
                camera.transform.position=aim+new Vector3(3.5f,2.9f,-6.9f);
                camera.transform.LookAt(aim);
                KromkaSceneShot.Capture(camera,Path.Combine(output,"shaft.png"),1080,1080);
                camera.fieldOfView=34;
                camera.transform.position=door.TransformPoint(new Vector3(1.1f,9.6f,-17f));
                camera.transform.LookAt(door.TransformPoint(new Vector3(2.4f,1f,4.3f)));
                KromkaSceneShot.Capture(camera,Path.Combine(output,"entrance-and-shaft.png"),1440,810);
                Debug.Log($"[CIRCUIT VENT] PASS: four solid sides, grounded foundation; {meshes.Length} meshes, {meshes.Sum(m=>m.sharedMesh.triangles.Length/3)} triangles, height {bounds.size.y:F2} m.");
                if(Application.isBatchMode)EditorApplication.Exit(0);
            }
            catch(Exception error){Debug.LogException(error);if(Application.isBatchMode)EditorApplication.Exit(1);else throw;}
        }

        public static void CircuitEntrance()
        {
            try
            {
                string repository=Path.GetFullPath(Path.Combine(Application.dataPath,"../.."));
                string output=Environment.GetEnvironmentVariable("ROA_ROOM_CAPTURE")??Path.Combine(repository,"Build/RoomAppearance");
                Directory.CreateDirectory(output);
                var definition=JsonConvert.DeserializeObject<LocationDefinition>(File.ReadAllText(Path.Combine(repository,"data/locations/coreZone.json")));
                EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.ScenePath("coreZone"));
                var location=Object.FindFirstObjectByType<RoaUnityLocationScene>();
                RoaCoreZoneSceneFilter.HideRetired(location);
                new GameObject("ProbeTerrain").AddComponent<RoaLocalTerrain>().InitializeAuthoredSurface(definition,null,location.GroundRenderer);
                foreach(Light light in Object.FindObjectsByType<Light>(FindObjectsInactive.Exclude))light.enabled=false;
                RenderSettings.ambientMode=AmbientMode.Flat;
                RenderSettings.ambientLight=new Color(.43f,.43f,.41f);RenderSettings.fog=false;
                var sun=new GameObject("ProbeSun").AddComponent<Light>();
                sun.type=LightType.Directional;sun.intensity=1.05f;sun.shadows=LightShadows.Soft;sun.transform.rotation=Quaternion.Euler(52,-35,0);
                var camera=new GameObject("ProbeCamera").AddComponent<Camera>();
                camera.clearFlags=CameraClearFlags.SolidColor;camera.backgroundColor=new Color(.35f,.37f,.36f);
                CheckEntranceWalk(location);
                CheckCircuitEntrance(location,definition,camera,output);
                CaptureCircuitEntranceViews(location,camera,output);
                Debug.Log("[CIRCUIT ENTRANCE] PASS: solid wings, open stairwell, return climb, threshold mesh and four activation edges.");
                if(Application.isBatchMode)EditorApplication.Exit(0);
            }
            catch(Exception error){Debug.LogException(error);if(Application.isBatchMode)EditorApplication.Exit(1);else throw;}
        }

        static void CheckEntranceWalk(RoaUnityLocationScene location)
        {
            var door=location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>().Single(m=>m.StableObjectId=="coreLabCircuit_door").transform;
            var shell=location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>().Single(m=>m.StableObjectId=="coreLabCircuit_shell").transform;
            Physics.SyncTransforms();
            foreach(Vector3 outward in new[]{Vector3.left,Vector3.right,Vector3.forward})
            {
                var origin=shell.TransformPoint(Vector3.up*1.3f+outward*4);
                if(!Physics.Raycast(origin,-shell.TransformDirection(outward),out var wall,3f,~0,QueryTriggerInteraction.Ignore)
                    || !wall.collider.transform.IsChildOf(shell))
                    throw new InvalidOperationException("Missing return wall on the Circuit service enclosure "+outward);
            }
            foreach(float x in new[]{-2.2f,2.2f})
            {
                var origin=door.TransformPoint(new Vector3(x,1f,-1.6f));
                if(!Physics.Raycast(origin,door.forward,out var hit,3.2f,~0,QueryTriggerInteraction.Ignore) || !hit.collider.transform.IsChildOf(door))
                    throw new InvalidOperationException("Missing solid facade beside Circuit doorway at local x="+x);
            }
            var stairSample=door.TransformPoint(new Vector3(0,.15f,3.15f));
            if(!Physics.Raycast(stairSample,Vector3.down,out var landing,2f,~0,QueryTriggerInteraction.Ignore)
                || door.InverseTransformPoint(landing.point).y>-.85f)
                throw new InvalidOperationException("Circuit stairwell is missing its lower landing or is covered by the sector ground");
            var walker=new GameObject("CircuitStairWalker");
            try
            {
                float halfHeight=RoaGameBootstrap.PlayerHeight*.5f;
                walker.transform.position=door.TransformPoint(new Vector3(0,halfHeight+.05f,-1.5f));
                var body=walker.AddComponent<CharacterController>();
                body.height=RoaGameBootstrap.PlayerHeight;
                RoaPlayerController.ConfigureAuthoritativeCollision(body);
                foreach(float goal in new[]{3.15f,-.65f})
                {
                    for(int i=0;i<240;i++)
                    {
                        float delta=goal-door.InverseTransformPoint(walker.transform.position).z;
                        body.Move(door.forward*Mathf.Clamp(delta,-.05f,.05f)+Vector3.down*.045f);
                    }
                    Vector3 local=door.InverseTransformPoint(walker.transform.position);
                    float expectedFloor=goal>0?door.InverseTransformPoint(landing.point).y:0;
                    if(Mathf.Abs(local.z-goal)>.12f || Mathf.Abs(local.y-halfHeight-expectedFloor)>.2f)
                        throw new InvalidOperationException("Circuit player blocked on stairs at "+local+" toward z="+goal);
                }
            }
            finally{Object.DestroyImmediate(walker);}
        }

        static void CheckCircuitEntrance(RoaUnityLocationScene location,LocationDefinition definition,Camera camera,string output)
        {
            var markers=location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>();
            var door=markers.Single(m=>m.StableObjectId=="coreLabCircuit_door").transform;
            var sill=markers.Single(m=>m.StableObjectId=="room_coreZone_circuit_entry_sill").GetComponentInChildren<MeshFilter>();
            var bounds=definition.Transitions.Single(t=>t.To=="coreLabCircuit").ActivationBounds;
            var local=sill.sharedMesh.bounds;
            var face=door.InverseTransformPoint(sill.transform.TransformPoint(local.center));
            if(Mathf.Abs(face.x)>.01f || Mathf.Abs(face.z+.65f)>.01f)
                throw new InvalidOperationException("Circuit entrance strip is not centred in front of the outside door: "+face);
            foreach(var axis in new[]{Vector3.right,Vector3.left,Vector3.forward,Vector3.back})
            {
                var edge=sill.transform.TransformPoint(local.center+Vector3.Scale(local.extents,axis));
                var outward=sill.transform.TransformDirection(axis);
                if(!bounds.Contains(edge-outward*.01f) || bounds.Contains(edge+outward*.01f))
                    throw new InvalidOperationException("Circuit entrance artwork and trigger disagree at "+edge);
            }
            camera.fieldOfView=32;
            camera.transform.position=door.TransformPoint(new Vector3(-4.25f,5.2f,-6.3f));
            camera.transform.LookAt(door.TransformPoint(new Vector3(.35f,1.15f,.5f)));
            KromkaSceneShot.Capture(camera,Path.Combine(output,"coreZone-circuit-exterior.png"),1440,810);
        }

        private static void CaptureCircuitEntranceViews(RoaUnityLocationScene location,Camera camera,string output)
        {
            var door=RoaCircuitStairwell.FindDoor(location.GroundRenderer);
            var folder=Path.Combine(output,"views");
            Directory.CreateDirectory(folder);
            var parts=new[]{"coreLabCircuit_door","coreLabCircuit_shell","room_coreZone_airlock_roof_Circuit","room_coreZone_lab_roof_Circuit"};
            var corners=new List<Vector3>();
            foreach(var marker in location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>().Where(m=>parts.Contains(m.StableObjectId)))
                foreach(var renderer in marker.GetComponentsInChildren<MeshRenderer>())
                {
                    Bounds box=renderer.localBounds;
                    for(int i=0;i<8;i++)
                    {
                        var extents=Vector3.Scale(box.extents,new Vector3((i&1)==0?-1:1,(i&2)==0?-1:1,(i&4)==0?-1:1));
                        corners.Add(door.InverseTransformPoint(renderer.transform.TransformPoint(box.center+extents)));
                    }
                }
            var envelope=new Bounds(corners[0],Vector3.zero);
            foreach(Vector3 pt in corners)envelope.Encapsulate(pt);
            var focus=envelope.center;
            camera.fieldOfView=40;
            camera.aspect=16f/9f;
            float verticalTangent=Mathf.Tan(camera.fieldOfView*.5f*Mathf.Deg2Rad)*.87f;
            string[] angles={"front","front-right","right","back-right","back","back-left","left","front-left"};
            for(int i=0;i<angles.Length;i++)
            {
                float angle=i*Mathf.PI/4;
                var outward=new Vector3(Mathf.Sin(angle),.51f,-Mathf.Cos(angle)).normalized;
                var rotation=Quaternion.LookRotation(-outward,Vector3.up);
                float distance=1;
                foreach(var point in corners)
                {
                    var q=Quaternion.Inverse(rotation)*(point-focus);
                    distance=Mathf.Max(distance,Mathf.Max(Mathf.Abs(q.y),Mathf.Abs(q.x)/camera.aspect)/verticalTangent-q.z);
                }
                camera.transform.position=door.TransformPoint(focus+outward*distance);
                camera.transform.rotation=door.rotation*rotation;
                KromkaSceneShot.Capture(camera,Path.Combine(folder,angles[i]+".png"),960,540);
            }
            camera.orthographic=true;
            camera.orthographicSize=Mathf.Max(envelope.extents.z,envelope.extents.x/camera.aspect)*1.16f;
            camera.transform.position=door.TransformPoint(focus+Vector3.up*18);
            camera.transform.rotation=Quaternion.LookRotation(Vector3.down,door.forward);
            KromkaSceneShot.Capture(camera,Path.Combine(folder,"top.png"),960,540);
            camera.orthographic=false;
            camera.fieldOfView=67;
            camera.transform.position=door.TransformPoint(new Vector3(-.12f,1.65f,-.95f));
            camera.transform.LookAt(door.TransformPoint(new Vector3(.23f,-.32f,2.5f)));
            KromkaSceneShot.Capture(camera,Path.Combine(folder,"stairs.png"),960,540);
            camera.transform.position=door.TransformPoint(new Vector3(.12f,.65f,3.05f));
            camera.transform.LookAt(door.TransformPoint(new Vector3(-.22f,.54f,-1.6f)));
            KromkaSceneShot.Capture(camera,Path.Combine(folder,"from-inside.png"),960,540);
        }

        public static void Run()
        {
            try
            {
                string repository=Path.GetFullPath(Path.Combine(Application.dataPath,"../.."));
                string output=Environment.GetEnvironmentVariable("ROA_ROOM_CAPTURE")??Path.Combine(repository,"Build/RoomAppearance");
                Directory.CreateDirectory(output);
                var reports=new List<object>();
                foreach(string id in (Environment.GetEnvironmentVariable("ROA_ROOM_IDS")??"coreZone,coreLabSprout,coreLabCircuit,coreLabAlloy").Split(','))
                {
                    string text=File.ReadAllText(Path.Combine(repository,"data/locations/"+id+".json"));
                    JObject source=JObject.Parse(text);var definition=JsonConvert.DeserializeObject<LocationDefinition>(text);
                    EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.ScenePath(id));
                    var location=Object.FindFirstObjectByType<RoaUnityLocationScene>();
                    string fingerprint=Fingerprint(location);
                    var terrain=new GameObject("RoomProbeTerrain").AddComponent<RoaLocalTerrain>();
                    if(id!="coreLabCircuit")terrain.InitializeAuthoredSurface(definition,null,location.GroundRenderer);
                    Physics.SyncTransforms();
                    float halfX=source["map"].Value<float>("width")/2-1,halfZ=source["map"].Value<float>("depth")/2-1;
                    int nx=Mathf.RoundToInt(halfX*4)+1,nz=Mathf.RoundToInt(halfZ*4)+1;
                    float radius=RoaPlayerController.AuthoritativeCollisionRadius;
                    Vector2 At(int i)=>new Vector2(-halfX+i%nx*.5f,-halfZ+i/nx*.5f);
                    var floors=location.GroundRenderer.GetComponents<Collider>().ToList();
                    if(id=="coreZone")
                    {
                        var door=RoaCircuitStairwell.FindDoor(location.GroundRenderer);
                        var treads=door.GetComponentsInChildren<Transform>().Single(t=>t.name=="WalkableTreads");
                        floors.AddRange(treads.GetComponentsInChildren<BoxCollider>());
                    }
                    float Ground(Vector2 at)
                    {
                        foreach(Collider collider in floors)
                            if(collider.enabled && collider.Raycast(new Ray(new Vector3(at.x,1000,at.y),Vector3.down),out var hit,2000))return hit.point.y;
                        throw new InvalidOperationException("Room ground collision missing "+id+" "+at);
                    }
                    var open=new bool[nx*nz];var heights=new float[open.Length];
                    for(int i=0;i<open.Length;i++)
                    {
                        Vector2 at=At(i);float h=Ground(at);heights[i]=h;
                        open[i]=!Physics.CheckCapsule(new Vector3(at.x,h+radius+.08f,at.y),new Vector3(at.x,h+RoaGameBootstrap.PlayerHeight-radius,at.y),radius,~0,QueryTriggerInteraction.Ignore);
                    }
                    Vector2 TilePoint(JObject row)
                    {
                        // grid.step is an editor snap (personalBase uses 1m).
                        // The multiplayer server always addresses 2m tiles.
                        int tileWidth=Mathf.Max(1,Mathf.FloorToInt(definition.WorldWidth/RoaCoords.Tile+.5f));
                        int tileDepth=Mathf.Max(1,Mathf.FloorToInt(definition.WorldDepth/RoaCoords.Tile+.5f));
                        int tx,tz;
                        if(row["tx"]!=null && row["tz"]!=null){tx=Mathf.FloorToInt(row.Value<float>("tx"));tz=Mathf.FloorToInt(row.Value<float>("tz"));}
                        else if(row["x"]!=null && row["z"]!=null)RoaCoords.WorldToTile(new Vector3(row.Value<float>("x"),0,row.Value<float>("z")),tileWidth,tileDepth,out tx,out tz);
                        else throw new InvalidOperationException("Room gameplay point has no coordinates "+id+"/"+row["id"]);
                        Vector3 at=RoaCoords.TileToWorld(Mathf.Clamp(tx,0,tileWidth-1),Mathf.Clamp(tz,0,tileDepth-1),tileWidth,tileDepth);
                        return new Vector2(at.x,at.z);
                    }
                    Vector2 spawn=TilePoint((JObject)source["spawn"]);
                    int start=Enumerable.Range(0,open.Length).Where(i=>open[i]).OrderBy(i=>(At(i)-spawn).sqrMagnitude).First();
                    if(Vector2.Distance(At(start),spawn)>.8f)throw new InvalidOperationException("Room spawn blocked "+id);
                    int[] Reachable(bool[] traversable)
                    {
                        var parents=Enumerable.Repeat(-1,traversable.Length).ToArray();parents[start]=start;var queue=new Queue<int>();queue.Enqueue(start);
                        while(queue.Count>0)
                        {
                            int i=queue.Dequeue(),x=i%nx,z=i/nx;
                            for(int dz=-1;dz<=1;dz++)for(int dx=-1;dx<=1;dx++)
                            {
                                int xx=x+dx,zz=z+dz;if(dx==0&&dz==0||xx<0||zz<0||xx>=nx||zz>=nz)continue;
                                int next=zz*nx+xx;if(!traversable[next]||parents[next]>=0)continue;
                                if(dx!=0&&dz!=0&&(!traversable[z*nx+xx]||!traversable[zz*nx+x]))continue;
                                if(Mathf.Abs(heights[next]-heights[i])>.35f*Mathf.Sqrt(dx*dx+dz*dz))continue;
                                parents[next]=i;queue.Enqueue(next);
                            }
                        }
                        return parents;
                    }
                    var parent=Reachable(open);
                    if(id=="coreLabCircuit")
                    {
                        var sealedDoor=(bool[])open.Clone();
                        for(int i=0;i<sealedDoor.Length;i++)
                        {
                            Vector2 at=At(i);
                            if(Mathf.Abs(at.x)<2.65f && Mathf.Abs(at.y+23.2f)<.55f)sealedDoor[i]=false;
                        }
                        var vestibule=Reachable(sealedDoor);
                        if(Enumerable.Range(0,vestibule.Length).Any(i=>vestibule[i]>=0 && (At(i).y>-22 || Mathf.Abs(At(i).x)>6.2f)))
                            throw new InvalidOperationException("Player can bypass the central airlock opening");
                    }
                    var targets=new List<(string id,Vector2 at,float range)>();
                    foreach(JObject row in ((JArray)source["objects"]).OfType<JObject>().Where(r=>r["interactive"]!=null||r["entity"]!=null||r["resourceType"]!=null))
                    {
                        // A metro carriage is the landmark for a canonical
                        // transition. The runtime uses that transition's anchor
                        // and authorised radius, rather than the carriage centre.
                        if(row["interactive"]?.Value<string>("kind")=="transition")
                        {
                            JObject transition=(source["transitions"] as JArray??new JArray()).OfType<JObject>().FirstOrDefault(t=>t.Value<string>("to")==row["interactive"].Value<string>("to"));
                            if(transition==null)throw new InvalidOperationException("Interactive transition has no authoritative anchor "+id+"/"+row["id"]);
                            targets.Add((row.Value<string>("id"),TilePoint(transition),Mathf.Clamp(transition.Value<float?>("radius")??2.4f,.5f,12f)));
                        }
                        else targets.Add((row.Value<string>("id"),new Vector2(row["position"].Value<float>("x"),row["position"].Value<float>("z")),1.5f));
                    }
                    foreach(JObject row in (source["containers"] as JArray??new JArray()).OfType<JObject>())
                        targets.Add((row.Value<string>("id"),row.Value<bool?>("sceneVisual")==true && row["x"]!=null && row["z"]!=null ? new Vector2(row.Value<float>("x"),row.Value<float>("z")) : TilePoint(row),1.5f));
                    foreach(JObject row in ((JArray)source["objects"]).OfType<JObject>().Where(r=>r.Value<string>("id").EndsWith("-elder-den",StringComparison.Ordinal)||r.Value<string>("id").EndsWith("-main-nest",StringComparison.Ordinal)))
                        targets.Add((row.Value<string>("id"),new Vector2(row["position"].Value<float>("x"),row["position"].Value<float>("z")),.8f));
                    foreach(JObject row in ((JArray)source["objects"]).OfType<JObject>().Where(r=>r.Value<string>("role")=="build_socket"||r.Value<string>("role")=="siege_objective"))
                        targets.Add((row.Value<string>("id"),new Vector2(row["position"].Value<float>("x"),row["position"].Value<float>("z")),3.2f));
                    foreach(JObject row in ((JArray)source["objects"]).OfType<JObject>().Where(r=>(r["tags"] as JArray??new JArray()).Any(t=>new[]{"clan-storage","command-core","module-socket","siege-relay"}.Contains(t.ToString()))))
                        targets.Add((row.Value<string>("id"),new Vector2(row["position"].Value<float>("x"),row["position"].Value<float>("z")),3.2f));
                    foreach(JObject row in (source["transitions"] as JArray??new JArray()).OfType<JObject>())
                    {
                        if(row["activationBounds"] is JObject bounds)
                        {
                            var min=new Vector2(bounds.Value<float>("minX"),bounds.Value<float>("minZ"));
                            var max=new Vector2(bounds.Value<float>("maxX"),bounds.Value<float>("maxZ"));
                            targets.Add((row.Value<string>("id"),(min+max)*.5f,Mathf.Min(1f,(max.x-min.x)*.5f,(max.y-min.y)*.5f)));
                        }
                        else targets.Add((row.Value<string>("id"),TilePoint(row),Mathf.Clamp(row.Value<float?>("radius")??2.4f,.5f,12f)));
                    }
                    if(source["exit"] is JObject exit)targets.Add(("canonical-exit",TilePoint(exit),1.5f));
                    foreach(JObject row in (source["worldZones"] as JArray??new JArray()).OfType<JObject>())
                        targets.Add((row.Value<string>("id"),TilePoint(row),Mathf.Clamp(row.Value<float?>("radius")??3f,.5f,18f)));
                    JObject recipe=JObject.Parse(File.ReadAllText(Path.Combine(repository,"data/kromka/room-appearance-layouts/"+id+".json")));
                    if(id=="randomEncounter" || id=="wasteland" || id=="randomDryBasin")
                        foreach(JObject view in (recipe["viewpoints"] as JArray??new JArray()).OfType<JObject>())
                            targets.Add(("viewpoint-"+view.Value<string>("label"),new Vector2(view.Value<float>("x"),view.Value<float>("z")),.8f));
                    var siegeRelayIds=new HashSet<string>(((JArray)source["objects"]).OfType<JObject>()
                        .Where(row=>row.Value<string>("role")=="siege_objective" && row.Value<string>("id").StartsWith(id+"-relay-",StringComparison.Ordinal))
                        .Select(row=>row.Value<string>("id")),StringComparer.Ordinal);
                    int siegeRelayPaths=0;
                    foreach(var target in targets)
                    {
                        int end=Enumerable.Range(0,parent.Length).Where(i=>parent[i]>=0).OrderBy(i=>(At(i)-target.at).sqrMagnitude).First();
                        if(Vector2.Distance(At(end),target.at)>target.range)throw new InvalidOperationException("Room target inaccessible "+id+"/"+target.id+" gap="+Vector2.Distance(At(end),target.at));
                        var path=new List<Vector2>();for(int i=end;;i=parent[i]){path.Add(At(i));if(i==start)break;}path.Reverse();
                        var walker=new GameObject("RoomWalkingProbe");walker.transform.position=new Vector3(path[0].x,Ground(path[0])+RoaGameBootstrap.PlayerHeight/2,path[0].y);
                        var body=walker.AddComponent<CharacterController>();body.height=RoaGameBootstrap.PlayerHeight;body.center=Vector3.zero;RoaPlayerController.ConfigureAuthoritativeCollision(body);
                        try
                        {
                            foreach(Vector2 step in path.Skip(1))
                            {
                                for(int n=0;n<20;n++){Vector2 delta=step-new Vector2(walker.transform.position.x,walker.transform.position.z);if(delta.magnitude<.08f)break;delta=delta.normalized*Mathf.Min(.08f,delta.magnitude);body.Move(new Vector3(delta.x,-.04f,delta.y));}
                                if(Vector2.Distance(new Vector2(walker.transform.position.x,walker.transform.position.z),step)>.3f)throw new InvalidOperationException("Actual room movement blocked "+id+"/"+target.id+" at "+walker.transform.position);
                            }
                        }
                        finally{Object.DestroyImmediate(walker);}
                        if(siegeRelayIds.Contains(target.id))siegeRelayPaths++;
                    }
                    if(source.Value<string>("kind")=="clanBase" && (siegeRelayIds.Count!=3 || siegeRelayPaths!=3))
                        throw new InvalidOperationException("Clan room has fewer than three physical relay approaches "+id+" "+siegeRelayPaths);
                    foreach(Light light in Object.FindObjectsByType<Light>(FindObjectsInactive.Exclude))light.enabled=false;
                    RenderSettings.ambientMode=AmbientMode.Flat;RenderSettings.ambientLight=new Color(.38f,.37f,.34f);RenderSettings.fog=false;
                    var ambient=new SphericalHarmonicsL2();ambient.AddAmbientLight(RenderSettings.ambientLight);RenderSettings.ambientProbe=ambient;
                    var sun=new GameObject("RoomSun").AddComponent<Light>();sun.type=LightType.Directional;sun.intensity=1.05f;sun.shadows=LightShadows.Soft;sun.transform.rotation=Quaternion.Euler(52,-35,0);
                    var camera=new GameObject("RoomCamera").AddComponent<Camera>();camera.farClipPlane=1000;camera.clearFlags=CameraClearFlags.SolidColor;camera.backgroundColor=new Color(.35f,.37f,.36f);
                    if(id=="coreZone")CheckCircuitEntrance(location,definition,camera,output);
                    if(id=="coreLabCircuit")
                    {
                        RoaCircuitEnvelope.VerifyEnclosure(location.transform);
                        camera.tag="MainCamera";
                        var lighting=new GameObject("CircuitProbeLighting").AddComponent<RoaWorldLighting>();
                        lighting.Sun=sun;
                        lighting.SetLocation(definition,location.GroundRenderer);
                        lighting.SetLocalWorldActive(true);
                        var map=lighting.gameObject.AddComponent<RoaMinimapSnapshot>();
                        var bitmap=new Texture2D(RoaZoneMapBaker.Pixels,RoaZoneMapBaker.Pixels,TextureFormat.RGB24,false);
                        try
                        {
                            var jpeg=RoaZoneMapBaker.CaptureJpeg(map,definition,RoaMinimap.GroundColor(definition.Ground?.Preset),bitmap);
                            if(jpeg==null)throw new InvalidOperationException("Missing underground minimap");
                            File.WriteAllBytes(Path.Combine(output,id+".jpg"),jpeg);
                        }
                        finally{Object.DestroyImmediate(bitmap);}
                        camera.backgroundColor=new Color(.063f,.086f,.098f);
                        camera.fieldOfView=64;
                        camera.transform.position=new Vector3(-2.7f,3.22f,10.88f);
                        camera.transform.LookAt(new Vector3(.35f,2.32f,23.2f));
                        KromkaSceneShot.Capture(camera,Path.Combine(output,"coreLabCircuit-interior.png"),1440,810);
                        string hallFile=Environment.GetEnvironmentVariable("ROA_ROOM_HALL_SNAPSHOT");
                        if(!string.IsNullOrEmpty(hallFile))
                        {
                            var hall=JObject.Parse(File.ReadAllText(hallFile));
                            if(hall.Value<string>("locationId")!=id)throw new InvalidDataException("Snapshot belongs to a different hall");
                            location.GetComponent<RoaCircuitHallLights>().SendMessage("Refresh",hall);
                            KromkaSceneShot.Capture(camera,Path.Combine(output,"coreLabCircuit-interior-powered.png"),1440,810);
                        }
                        camera.transform.position=new Vector3(0,2.15f,-32.7f);
                        camera.transform.LookAt(new Vector3(0,1.8f,-23.2f));
                        KromkaSceneShot.Capture(camera,Path.Combine(output,"coreLabCircuit-airlock.png"),1440,810);
                    }
                    bool CameraClear(Vector2 point,Vector3 cameraPosition)
                    {
                        Vector3 eye=new Vector3(point.x,Ground(point)+1.35f,point.y);
                        return !Physics.Linecast(cameraPosition,eye,~0,QueryTriggerInteraction.Ignore);
                    }
                    Vector2 SafePosition(Vector2 desired)=>At(Enumerable.Range(0,parent.Length).Where(i=>parent[i]>=0).OrderBy(i=>(At(i)-desired).sqrMagnitude).First(i=>CameraClear(At(i),camera.transform.position)));
                    bool hasRoofs=location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true).Any(m=>m.GameplayTags.Contains("roof-cutaway"));
                    camera.orthographic=true;camera.orthographicSize=Mathf.Max(halfX,halfZ)*1.18f;camera.transform.position=new Vector3(0,200,0);camera.transform.LookAt(Vector3.zero,Vector3.forward);
                    KromkaSceneShot.Capture(camera,Path.Combine(output,id+"-top.png"),1280,720);
                    if(hasRoofs)CaptureWithPlayerCutaway(location,definition,camera,At(start),()=>KromkaSceneShot.Capture(camera,Path.Combine(output,id+"-cutaway-top.png"),1280,720));
                    camera.transform.rotation=Quaternion.Euler(65,-32,0);camera.transform.position=-camera.transform.forward*200;
                    KromkaSceneShot.Capture(camera,Path.Combine(output,id+"-desktop.png"),1280,720);KromkaSceneShot.Capture(camera,Path.Combine(output,id+"-mobile.png"),844,390);
                    if(hasRoofs)CaptureWithPlayerCutaway(location,definition,camera,At(start),()=>{KromkaSceneShot.Capture(camera,Path.Combine(output,id+"-cutaway-desktop.png"),1280,720);KromkaSceneShot.Capture(camera,Path.Combine(output,id+"-cutaway-mobile.png"),844,390);});
                    foreach(JObject view in (recipe["viewpoints"] as JArray??new JArray()).OfType<JObject>())
                    {
                        Vector3 at=new Vector3(view.Value<float>("x"),1+RoaZoneReliefProjection.GroundHeightAt(view.Value<float>("x"),view.Value<float>("z")),view.Value<float>("z"));camera.orthographic=false;camera.fieldOfView=52;camera.transform.rotation=Quaternion.Euler(55,45,0);camera.transform.position=at-camera.transform.forward*22;
                        Action render=()=>{KromkaSceneShot.Capture(camera,Path.Combine(output,id+"-"+view.Value<string>("label")+"-game.png"),1280,720);KromkaSceneShot.Capture(camera,Path.Combine(output,id+"-"+view.Value<string>("label")+"-game-mobile.png"),844,390);};
                        if(hasRoofs)CaptureWithPlayerCutaway(location,definition,camera,SafePosition(new Vector2(at.x,at.z)),render);else render();
                    }
                    var roofPixels=new List<object>();
                    Vector2 RoofPosition(Bounds bounds)
                    {
                        Vector2 front=new Vector2(bounds.center.x-bounds.extents.x*.65f,bounds.center.z-bounds.extents.z*.65f);
                        camera.transform.rotation=Quaternion.Euler(55,45,0);
                        bool Inside(Vector2 p)=>p.x>bounds.min.x+.3f && p.x<bounds.max.x-.3f && p.y>bounds.min.z+.3f && p.y<bounds.max.z-.3f;
                        // Canopies over machinery have no walkable footprint. Test
                        // them from reachable ground where the real camera ray
                        // crosses the roof, using the runtime occlusion predicate.
                        var candidates=Enumerable.Range(0,parent.Length).Where(i=>parent[i]>=0).OrderBy(i=>Inside(At(i))?0:1).ThenBy(i=>(At(i)-front).sqrMagnitude);
                        foreach(int i in candidates)
                        {
                            Vector2 point=At(i);Vector3 body=new Vector3(point.x,.9f+RoaZoneReliefProjection.GroundHeightAt(point.x,point.y),point.y);
                            Vector3 view=body-camera.transform.forward*22;
                            float eyeHeight=(float)typeof(RoaRoofCutaway).GetField("PlayerEyeHeight",BindingFlags.NonPublic|BindingFlags.Static).GetRawConstantValue();
                            if(RoaRoofCutaway.OccludesPlayer(bounds,body+Vector3.up*eyeHeight,view) && CameraClear(point,view))return point;
                        }
                        // A separate carriage roof covers a non-walkable car.
                        // Test its real gameplay-visibility branch from reachable
                        // adjacent ground, rather than putting a player in the car.
                        var fogHost=new GameObject("RoomRoofWitnessFog");
                        try
                        {
                            var fog=fogHost.AddComponent<RoaFogOfWar>();fog.ShowVisualFog=false;fog.Build(definition);
                            if(!fog.Ready)throw new InvalidOperationException("Roof witness fog is not built "+id);
                            var lastTile=typeof(RoaFogOfWar).GetField("_lastTx",BindingFlags.NonPublic|BindingFlags.Instance);
                            foreach(int i in candidates)
                            {
                                Vector2 point=At(i);Vector3 body=new Vector3(point.x,.9f+RoaZoneReliefProjection.GroundHeightAt(point.x,point.y),point.y);
                                Vector3 view=body-camera.transform.forward*22;
                                if(!CameraClear(point,view))continue;
                                // Editor candidates share a frame. Invalidate only
                                // the refresh cache, then compute genuine LOS again.
                                lastTile.SetValue(fog,int.MinValue);fog.Rebuild(body,false);
                                float eyeHeight=(float)typeof(RoaRoofCutaway).GetField("PlayerEyeHeight",BindingFlags.NonPublic|BindingFlags.Static).GetRawConstantValue();
                                if(RoaRoofCutaway.ShouldCutaway(bounds,body+Vector3.up*eyeHeight,view,p=>fog.IsVisible(p)))return point;
                            }
                        }
                        finally{Object.DestroyImmediate(fogHost);}
                        throw new InvalidOperationException("Roof has no reachable, visible player witness "+id+" "+bounds);
                    }
                    int roofs=CheckRoofs(location,definition,camera,output,id,roofPixels,RoofPosition);
                    reports.Add(new{id,targets=targets.Count,targetPoints=targets.Select(t=>new{id=t.id,x=t.at.x,z=t.at.y,range=t.range}).ToArray(),authoritativeSpawn=new{x=spawn.x,z=spawn.y},siegeRelayPaths,roofs,roofPixels,reachable=parent.Count(i=>i>=0),fingerprint});
                    Debug.Log("[ROOM APPEARANCE PROBE] Completed "+id+" targets="+targets.Count);
                }
                File.WriteAllText(Path.Combine(output,"report.json"),JsonConvert.SerializeObject(reports,Formatting.Indented));
                Debug.Log("[ROOM APPEARANCE PROBE] PASS: saved native rooms, physical capsule paths to actors/interactions/transitions, actual roof fading and desktop/mobile renders.");
                if(Application.isBatchMode)EditorApplication.Exit(0);
            }
            catch(Exception error){Debug.LogException(error);if(Application.isBatchMode)EditorApplication.Exit(1);else throw;}
        }
        private static string Fingerprint(RoaUnityLocationScene location)
        {
            double R(float value)=>Math.Round(value,4,MidpointRounding.AwayFromZero);
            var values=location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true)
                .OrderBy(marker=>marker.StableObjectId,StringComparer.Ordinal)
                .Select(marker=>new
                {
                    id=marker.StableObjectId,
                    position=new[]{R(marker.transform.position.x),R(marker.transform.position.y),R(marker.transform.position.z)},
                    rotation=new[]{R(marker.transform.eulerAngles.x),R(marker.transform.eulerAngles.y),R(marker.transform.eulerAngles.z)},
                    scale=new[]{R(marker.transform.lossyScale.x),R(marker.transform.lossyScale.y),R(marker.transform.lossyScale.z)},
                    marker.BlocksMovement,marker.BlocksVision,
                    renderers=marker.GetComponentsInChildren<Renderer>(true)
                        .Select(renderer=>renderer.name+":"+string.Join(",",renderer.sharedMaterials.Select(material=>material==null?"":material.name)))
                        .OrderBy(value=>value,StringComparer.Ordinal).ToArray(),
                    colliders=marker.GetComponentsInChildren<Collider>(true)
                        .Select(collider=>new
                        {
                            name=collider.name,type=collider.GetType().Name,collider.enabled,collider.isTrigger,
                            center=new[]{R(collider.bounds.center.x),R(collider.bounds.center.y),R(collider.bounds.center.z)},
                            size=new[]{R(collider.bounds.size.x),R(collider.bounds.size.y),R(collider.bounds.size.z)}
                        }).OrderBy(value=>value.name,StringComparer.Ordinal).ThenBy(value=>value.type,StringComparer.Ordinal).ToArray()
                }).ToArray();
            byte[] bytes=Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(values,Formatting.None));
            using(var sha=SHA256.Create())return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-","").ToLowerInvariant();
        }
        private static void CaptureWithPlayerCutaway(RoaUnityLocationScene location,LocationDefinition definition,Camera camera,Vector2 point,Action capture)
        {
            var host=new GameObject("RoomViewCutaway");GameObject playerObject=null,rigObject=null;
            try
            {
            var loader=host.AddComponent<RoaLocationLoader>();
            var roots=(Dictionary<string,GameObject>)typeof(RoaLocationLoader).GetField("_objectRoots",BindingFlags.NonPublic|BindingFlags.Instance).GetValue(loader);
            foreach(var marker in location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true))roots.Add(marker.StableObjectId,marker.gameObject);
            playerObject=new GameObject("RoomViewPlayer");var player=playerObject.AddComponent<RoaPlayerController>();player.enabled=false;
            playerObject.transform.position=new Vector3(point.x,.9f+RoaZoneReliefProjection.GroundHeightAt(point.x,point.y),point.y);
            var visual=Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Prefabs/Models/characters/base/character_male_medium.prefab"),playerObject.transform,false);visual.transform.localPosition=Vector3.down*.9f;
            foreach(var collider in visual.GetComponentsInChildren<Collider>())collider.enabled=false;
            rigObject=new GameObject("RoomViewCameraRig");var rig=rigObject.AddComponent<RoaCameraRig>();rig.enabled=false;rigObject.transform.position=camera.transform.position;
            var fog=CreateProbeFog(host,definition,playerObject.transform.position);
            var cutaway=host.AddComponent<RoaRoofCutaway>();cutaway.Configure(fog,rig);cutaway.SetPlayer(player);
            try{cutaway.Build(definition,loader);typeof(RoaRoofCutaway).GetMethod("LateUpdate",BindingFlags.NonPublic|BindingFlags.Instance).Invoke(cutaway,null);capture();}
            finally{cutaway.Clear();}
            }
            finally{Object.DestroyImmediate(host);if(playerObject!=null)Object.DestroyImmediate(playerObject);if(rigObject!=null)Object.DestroyImmediate(rigObject);}
        }
        private static RoaFogOfWar CreateProbeFog(GameObject host,LocationDefinition definition,Vector3 point)
        {
            var fog=host.AddComponent<RoaFogOfWar>();fog.ShowVisualFog=false;fog.Build(definition);
            if(!fog.Ready)throw new InvalidOperationException("Room cutaway fog is not built "+definition.Id);
            fog.Rebuild(point,false);
            return fog;
        }
        private static int CheckRoofs(RoaUnityLocationScene location,LocationDefinition definition,Camera camera,string output,string id,List<object> roofPixels,Func<Bounds,Vector2> choosePosition)
        {
            var roots=location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true).ToDictionary(m=>m.StableObjectId,m=>m.gameObject,StringComparer.Ordinal);
            var allRoofs=roots.Values.Where(r=>r.GetComponent<KromkaPlacedObjectAuthoring>().GameplayTags.Contains("roof-cutaway")).ToArray();
            var definitions=definition.Objects.ToDictionary(o=>o.Id,StringComparer.Ordinal);
            var cameraParts=roots.Where(pair=>definitions.ContainsKey(pair.Key)).SelectMany(pair=>pair.Value.GetComponentsInChildren<Renderer>(true).Where(r=>RoaRoofCutaway.IsCameraCutawayRenderer(definitions[pair.Key],r))).ToArray();
            var cutawayRenderers=allRoofs.SelectMany(r=>r.GetComponentsInChildren<Renderer>(true)).Concat(cameraParts).Distinct().ToArray();
            var roofs=allRoofs;
            string roofSelection=Environment.GetEnvironmentVariable("ROA_ROOM_ROOF_IDS");
            if(!string.IsNullOrEmpty(roofSelection))
            {
                var selected=new HashSet<string>(roofSelection.Split(','),StringComparer.Ordinal);
                roofs=roofs.Where(r=>selected.Contains(r.GetComponent<KromkaPlacedObjectAuthoring>().StableObjectId)).ToArray();
                if(roofs.Length==0)throw new InvalidOperationException("No requested roof witnesses in "+id);
            }
            int count=0;
            foreach(GameObject roof in roofs)
            {
                var host=new GameObject("RoomRoofRuntime");GameObject playerObject=null,cameraObject=null;
                try
                {
                var loader=host.AddComponent<RoaLocationLoader>();
                var objectRoots=(Dictionary<string,GameObject>)typeof(RoaLocationLoader).GetField("_objectRoots",BindingFlags.NonPublic|BindingFlags.Instance).GetValue(loader);
                foreach(var row in roots)objectRoots[row.Key]=row.Value;
                playerObject=new GameObject("RoomRoofPlayer");var player=playerObject.AddComponent<RoaPlayerController>();player.enabled=false;
                var roofRenderers=roof.GetComponentsInChildren<Renderer>(true);Bounds roofBounds=roofRenderers[0].bounds;foreach(var renderer in roofRenderers.Skip(1))roofBounds.Encapsulate(renderer.bounds);
                Vector2 position=choosePosition(roofBounds);
                playerObject.transform.position=new Vector3(position.x,.9f+RoaZoneReliefProjection.GroundHeightAt(position.x,position.y),position.y);
                var visual=Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Prefabs/Models/characters/base/character_male_medium.prefab"),playerObject.transform,false);visual.transform.localPosition=Vector3.down*.9f;
                foreach(var collider in visual.GetComponentsInChildren<Collider>())collider.enabled=false;
                cameraObject=new GameObject("RoomRoofCameraRig");var rig=cameraObject.AddComponent<RoaCameraRig>();rig.enabled=false;cameraObject.transform.position=playerObject.transform.position-Quaternion.Euler(55,45,0)*Vector3.forward*22;
                var fog=CreateProbeFog(host,definition,playerObject.transform.position);
                var cutaway=host.AddComponent<RoaRoofCutaway>();cutaway.Configure(fog,rig);cutaway.SetPlayer(player);
                var permanent=roots.Values.SelectMany(r=>r.GetComponentsInChildren<Renderer>(true)).Distinct().Except(cutawayRenderers).ToArray();
                var alpha=permanent.ToDictionary(r=>r,r=>r.sharedMaterials.Select(m=>m!=null&&m.HasProperty("_BaseColor")?m.GetColor("_BaseColor").a:1f).ToArray());
                var shadow=permanent.ToDictionary(r=>r,r=>r.shadowCastingMode);
                var roofAssets=cutawayRenderers.ToDictionary(r=>r,r=>r.sharedMaterials);
                var cutawayShadows=cutawayRenderers.ToDictionary(r=>r,r=>r.shadowCastingMode);
                try
                {
                    var witness=BeginRoofPixelWitness(roof,camera);
                    Color opaque;
                    float opaqueDistance=0,fadedDistance=0;
                    try { opaque=ReadRoofPixel(camera); }
                    finally { EndRoofPixelWitness(witness,camera); }
                    cutaway.Build(definition,loader);
                    typeof(RoaRoofCutaway).GetMethod("LateUpdate",BindingFlags.NonPublic|BindingFlags.Instance).Invoke(cutaway,null);
                    if(cutaway.FadedCount<1 || roof.GetComponentsInChildren<Renderer>(true).Any(r=>r.sharedMaterials.Any(m=>m!=null && m.HasProperty("_BaseColor") && m.GetColor("_BaseColor").a>RoaRoofCutaway.CutawayOpacity+.01f)))throw new InvalidOperationException("Room roof hides player "+id+"/"+roof.name);
                    foreach(Renderer r in permanent)
                    {
                        if(r.shadowCastingMode!=shadow[r])throw new InvalidOperationException("Room cutaway changed permanent shadows "+id);
                        for(int i=0;i<r.sharedMaterials.Length;i++){Material m=r.sharedMaterials[i];if(m!=null&&m.HasProperty("_BaseColor")&&Mathf.Abs(m.GetColor("_BaseColor").a-alpha[r][i])>.001f)throw new InvalidOperationException("Room cutaway changed a wall/fitting "+id+"/"+r.name);}
                    }
                    witness=BeginRoofPixelWitness(roof,camera);
                    try
                    {
                        Color faded=ReadRoofPixel(camera);
                        var renderers=roof.GetComponentsInChildren<Renderer>(true);
                        bool[] enabled=renderers.Select(r=>r.enabled).ToArray();
                        Color hidden;
                        try { foreach(Renderer r in renderers)r.enabled=false;hidden=ReadRoofPixel(camera); }
                        finally { for(int i=0;i<renderers.Length;i++)renderers[i].enabled=enabled[i]; }
                        opaqueDistance=PixelDistance(opaque,hidden);fadedDistance=PixelDistance(faded,hidden);
                        if(opaqueDistance<.2f || fadedDistance>=opaqueDistance*.8f)
                            throw new InvalidOperationException("Room roof remains opaque in real render "+id+"/"+roof.name+
                                " opaque="+opaqueDistance+" faded="+fadedDistance);
                    }
                    finally { EndRoofPixelWitness(witness,camera); }
                    camera.orthographic=false;camera.fieldOfView=52;camera.transform.rotation=Quaternion.Euler(55,45,0);camera.transform.position=playerObject.transform.position-camera.transform.forward*22;
                    object playerVisibility=null;
                    if(Environment.GetEnvironmentVariable("ROA_ROOM_PLAYER_VISIBILITY")=="1")
                    {
                        var desktop=PlayerVisibility(camera,visual,Path.Combine(output,id+"-"+roof.name+"-visibility.png"),1280,720);
                        var mobile=PlayerVisibility(camera,visual,Path.Combine(output,id+"-"+roof.name+"-visibility-mobile.png"),844,390);
                        playerVisibility=new {desktop,mobile};
                        File.WriteAllText(Path.Combine(output,id+"-"+roof.name+"-visibility.json"),JsonConvert.SerializeObject(new {id,roof=roof.name,position=new{x=position.x,z=position.y},desktop,mobile},Formatting.Indented));
                    }
                    KromkaSceneShot.Capture(camera,Path.Combine(output,id+"-"+roof.name+"-player.png"),1280,720);
                    KromkaSceneShot.Capture(camera,Path.Combine(output,id+"-"+roof.name+"-player-mobile.png"),844,390);
                    cutaway.Clear();
                    witness=BeginRoofPixelWitness(roof,camera);
                    float restoredDistance;
                    try { restoredDistance=PixelDistance(opaque,ReadRoofPixel(camera)); }
                    finally { EndRoofPixelWitness(witness,camera); }
                    if(restoredDistance>.02f)throw new InvalidOperationException("Room roof opaque render was not restored "+id+"/"+roof.name+" error="+restoredDistance);
                    roofPixels.Add(new {roof=roof.name,opaqueDistance,fadedDistance,ratio=fadedDistance/Mathf.Max(.0001f,opaqueDistance),restoredDistance,reachablePlayerPosition=new{x=position.x,z=position.y},fogBasis="RoaFogOfWar.Build authored location vision, genuine Rebuild at reachable witness; visual overlay disabled",playerVisibility});
                    count++;
                }
                finally
                {
                    cutaway.Clear();
                    foreach(var pair in roofAssets)
                        if(!pair.Key.sharedMaterials.SequenceEqual(pair.Value) || pair.Key.sharedMaterials.Any(m=>m==null || !m.shader.isSupported))
                            throw new InvalidOperationException("Roof rebuild lost an authored material "+id+"/"+pair.Key.name);
                    foreach(var pair in cutawayShadows)if(pair.Key.shadowCastingMode!=pair.Value)throw new InvalidOperationException("Cutaway shadow was not restored "+id+"/"+pair.Key.name);
                }
                }
                finally{Object.DestroyImmediate(host);if(playerObject!=null)Object.DestroyImmediate(playerObject);if(cameraObject!=null)Object.DestroyImmediate(cameraObject);}
            }
            return count;
        }

        private static object PlayerVisibility(Camera camera,GameObject visual,string path,int width,int height)
        {
            var player=visual.GetComponentsInChildren<Renderer>(true);
            var materials=player.ToDictionary(r=>r,r=>r.sharedMaterials);
            var others=Object.FindObjectsByType<Renderer>(FindObjectsInactive.Include).Except(player).ToDictionary(r=>r,r=>r.enabled);
            var playerEnabled=player.ToDictionary(r=>r,r=>r.enabled);
            var groundMaterials=Object.FindObjectsByType<MeshRenderer>(FindObjectsInactive.Exclude).Where(r=>r.enabled).SelectMany(r=>r.sharedMaterials).Where(m=>m!=null && m.shader.name==RoaGroundTextures.ShaderName).Distinct().ToDictionary(m=>m,m=>m.IsKeywordEnabled(RoaGroundTextures.LiteKeyword));
            var marker=new Material(Shader.Find("Universal Render Pipeline/Unlit"));marker.SetColor("_BaseColor",new Color(1,0,1,1));
            var texture=new Texture2D(width,height,TextureFormat.RGBA32,false);
            var target=new RenderTexture(width,height,24,RenderTextureFormat.ARGB32);
            RenderTexture active=RenderTexture.active,original=camera.targetTexture;
            Color32[] Read()
            {
                camera.Render();camera.Render();RenderTexture.active=target;
                texture.ReadPixels(new Rect(0,0,width,height),0,0);texture.Apply();return texture.GetPixels32();
            }
            bool Pink(Color32 p)=>p.r>200 && p.b>200 && p.g<70;
            try
            {
                foreach(var r in player)r.sharedMaterials=Enumerable.Repeat(marker,r.sharedMaterials.Length).ToArray();
                foreach(var m in groundMaterials.Keys)if(width==844)m.EnableKeyword(RoaGroundTextures.LiteKeyword);else m.DisableKeyword(RoaGroundTextures.LiteKeyword);
                target.Create();camera.targetTexture=target;
                Color32[] reference;
                try { foreach(var r in others.Keys)r.enabled=false;reference=Read(); }
                finally { foreach(var pair in others)pair.Key.enabled=pair.Value; }
                // Every non-player renderer is restored for this full-scene
                // occlusion witness. Only the actor's diagnostic colour differs.
                Color32[] full=Read();File.WriteAllBytes(path,texture.EncodeToPNG());
                Color32[] hidden;
                try { foreach(var r in player)r.enabled=false;hidden=Read(); }
                finally { foreach(var pair in playerEnabled)pair.Key.enabled=pair.Value; }
                int referencePixels=0,visiblePixels=0;
                float transmissionSum=0;
                for(int i=0;i<reference.Length;i++)if(Pink(reference[i]))
                {
                    referencePixels++;
                    float Distance(Color32 a,Color32 b)=>new Vector3(a.r-b.r,a.g-b.g,a.b-b.b).magnitude;
                    float transmission=Mathf.Clamp01(Distance(full[i],hidden[i])/Mathf.Max(1,Distance(reference[i],hidden[i])));
                    transmissionSum+=transmission;if(transmission>=.35f)visiblePixels++;
                }
                float fraction=visiblePixels/(float)Mathf.Max(1,referencePixels);
                return new {referencePixels,visiblePixels,fraction,meanTransmission=transmissionSum/Mathf.Max(1,referencePixels),minimumCountedTransmission=.35f,allOtherRenderersRestored=true,diagnosticPlayerMaterial=true,mobileGroundLite=width==844};
            }
            finally
            {
                foreach(var pair in materials)pair.Key.sharedMaterials=pair.Value;
                foreach(var pair in others)pair.Key.enabled=pair.Value;
                foreach(var pair in playerEnabled)pair.Key.enabled=pair.Value;
                foreach(var pair in groundMaterials)if(pair.Value)pair.Key.EnableKeyword(RoaGroundTextures.LiteKeyword);else pair.Key.DisableKeyword(RoaGroundTextures.LiteKeyword);
                camera.targetTexture=original;RenderTexture.active=active;
                target.Release();Object.DestroyImmediate(target);Object.DestroyImmediate(texture);Object.DestroyImmediate(marker);
            }
        }

        private sealed class RoofPixelWitness
        {
            public GameObject plate;
            public Material material;
            public Vector3 position;
            public Quaternion rotation;
            public bool orthographic;
            public float size,fieldOfView;
            public RenderTexture target;
            public Dictionary<Renderer,bool> otherRenderers;
        }
        private static RoofPixelWitness BeginRoofPixelWitness(GameObject roof,Camera camera)
        {
            var renderers=roof.GetComponentsInChildren<Renderer>(true);
            // A ruined roof may have a genuine hole at the aggregate centre.
            // Sample an actual panel so opaque and faded renders are comparable.
            Renderer panel=renderers.OrderByDescending(r=>r.bounds.size.x*r.bounds.size.z).First();
            Bounds bounds=panel.bounds;
            Vector3 sample=new Vector3(bounds.center.x,bounds.max.y,bounds.center.z);
            var mesh=panel.GetComponent<MeshFilter>()?.sharedMesh;
            if(mesh!=null){
                var vertices=mesh.vertices;var indices=mesh.triangles;float area=0;
                for(int i=0;i<indices.Length;i+=3){
                    Vector3 a=panel.transform.TransformPoint(vertices[indices[i]]),b=panel.transform.TransformPoint(vertices[indices[i+1]]),c=panel.transform.TransformPoint(vertices[indices[i+2]]);
                    Vector3 cross=Vector3.Cross(b-a,c-a);
                    if(cross.y<=.000001f || cross.magnitude<=area)continue;
                    area=cross.magnitude;sample=(a+b+c)/3f;
                }
            }
            var state=new RoofPixelWitness {position=camera.transform.position,rotation=camera.transform.rotation,
                orthographic=camera.orthographic,size=camera.orthographicSize,fieldOfView=camera.fieldOfView,target=camera.targetTexture};
            // Other overlapping vaults must not become the occluder under test.
            // Their enable states are restored before every gameplay capture.
            state.otherRenderers=Object.FindObjectsByType<Renderer>(FindObjectsInactive.Include).Except(renderers).ToDictionary(r=>r,r=>r.enabled);
            foreach(var other in state.otherRenderers.Keys)other.enabled=false;
            state.plate=GameObject.CreatePrimitive(PrimitiveType.Cube);
            state.plate.name="TemporaryRoofPixelWitness";
            state.plate.transform.position=new Vector3(sample.x,bounds.min.y-.23f,sample.z);
            state.plate.transform.localScale=new Vector3(2f,.04f,2f);
            Object.DestroyImmediate(state.plate.GetComponent<Collider>());
            Shader shader=Shader.Find("Universal Render Pipeline/Unlit")??Shader.Find("Unlit/Color");
            if(shader==null)throw new InvalidOperationException("No unlit pixel witness shader");
            state.material=new Material(shader);
            if(state.material.HasProperty("_BaseColor"))state.material.SetColor("_BaseColor",new Color(1,0,1,1));
            else state.material.SetColor("_Color",new Color(1,0,1,1));
            state.plate.GetComponent<Renderer>().sharedMaterial=state.material;
            camera.targetTexture=null;camera.orthographic=true;camera.orthographicSize=1.2f;
            // Observe this roof from just above it. Large parent vault roofs
            // must not occlude the pixel witness for a smaller bay roof.
            camera.transform.position=new Vector3(sample.x,bounds.max.y+1f,sample.z);
            camera.transform.rotation=Quaternion.Euler(90,0,0);
            return state;
        }
        private static void EndRoofPixelWitness(RoofPixelWitness state,Camera camera)
        {
            camera.targetTexture=state.target;camera.orthographic=state.orthographic;
            camera.orthographicSize=state.size;camera.fieldOfView=state.fieldOfView;
            camera.transform.position=state.position;camera.transform.rotation=state.rotation;
            foreach(var pair in state.otherRenderers)if(pair.Key!=null)pair.Key.enabled=pair.Value;
            if(state.plate!=null)Object.DestroyImmediate(state.plate);
            if(state.material!=null)Object.DestroyImmediate(state.material);
        }
        private static Color ReadRoofPixel(Camera camera)
        {
            var target=new RenderTexture(32,32,24,RenderTextureFormat.ARGB32);
            var image=new Texture2D(1,1,TextureFormat.RGBA32,false);
            RenderTexture prior=RenderTexture.active,original=camera.targetTexture;
            try
            {
                camera.targetTexture=target;camera.Render();RenderTexture.active=target;
                image.ReadPixels(new Rect(16,16,1,1),0,0);image.Apply();return image.GetPixel(0,0);
            }
            finally {camera.targetTexture=original;RenderTexture.active=prior;Object.DestroyImmediate(image);Object.DestroyImmediate(target);}
        }
        private static float PixelDistance(Color a,Color b)
        {
            return new Vector3(a.r-b.r,a.g-b.g,a.b-b.b).magnitude;
        }
    }
}
