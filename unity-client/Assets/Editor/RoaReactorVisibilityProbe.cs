using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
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
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    // Independent saved-scene check for the Object Zero machine hall. The
    // ordinary room probe proves reachability; this proves that an actual
    // standing shooter can see and aim at every required gameplay target.
    public static class RoaReactorVisibilityProbe
    {
        private static readonly string[] TargetIds = {
            "zero_custodian", "custodian_escort_1", "custodian_escort_2", "custodian_escort_3",
            "shield_node_ne", "shield_node_nw", "shield_node_se", "shield_node_sw",
            "coreLabCenterReactor-chime-1", "coreLabCenterReactor-glass-1"
        };

        public static void Run()
        {
            try
            {
                string repository = Path.GetFullPath(Path.Combine(Application.dataPath, "../.."));
                string output = Environment.GetEnvironmentVariable("ROA_REACTOR_LOS_REPORT") ??
                    Path.Combine(repository, "Build/RoomAppearance/reactor-visibility.json");
                Directory.CreateDirectory(Path.GetDirectoryName(output));
                string sourcePath=Path.Combine(repository,"data/locations/coreLabCenterReactor.json");
                byte[] sourceBytes=File.ReadAllBytes(sourcePath);
                string sourceSHA256;
                using(var sha=SHA256.Create())sourceSHA256=BitConverter.ToString(sha.ComputeHash(sourceBytes)).Replace("-","").ToLowerInvariant();
                string sourceText = System.Text.Encoding.UTF8.GetString(sourceBytes).TrimStart('\uFEFF');
                JObject source = JObject.Parse(sourceText);
                var definition = JsonConvert.DeserializeObject<LocationDefinition>(sourceText);
                EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.ScenePath("coreLabCenterReactor"));
                var location = Object.FindFirstObjectByType<RoaUnityLocationScene>();
                if (location == null || location.GroundRenderer == null)
                    throw new InvalidOperationException("Saved reactor ground is missing");
                var terrain = new GameObject("ReactorVisibilityTerrain").AddComponent<RoaLocalTerrain>();
                terrain.InitializeAuthoredSurface(definition, null, location.GroundRenderer);
                var fog = new GameObject("ReactorVisibilityFog").AddComponent<RoaFogOfWar>();
                fog.ShowVisualFog = false;
                fog.Build(definition);
                Physics.SyncTransforms();
                var access = new AccessGrid(location, source);

                var markers = location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true)
                    .ToDictionary(marker => marker.StableObjectId, StringComparer.Ordinal);
                var sourceRows = ((JArray)source["objects"]).OfType<JObject>()
                    .ToDictionary(row => row.Value<string>("id"), StringComparer.Ordinal);
                var standing = new List<Vector3>();
                foreach (float z in new[] {-28f,-21f,-14f,-7f,0f,7f,15f,22f,28f})
                foreach (float x in new[] {-26f,-19f,-12f,-6f,0f,6f,12f,19f,26f})
                {
                    if (TryStand(location, x, z, out Vector3 point) && access.Reachable(point)) standing.Add(point);
                }
                if (standing.Count < 24)
                    throw new InvalidOperationException("Reactor hall lacks safe standing sightline samples: " + standing.Count);

                var reports = new List<object>();
                var failures = new List<string>();
                var combatObject=new GameObject("ReactorActualCombatProbe");
                var shooter=combatObject.AddComponent<RoaPlayerController>();shooter.enabled=false;
                shooter.GetComponent<CharacterController>().enabled=false;
                var combat=combatObject.AddComponent<RoaCombat>();combat.enabled=false;combat.Player=shooter;combat.Fog=fog;
                var attackLine=typeof(RoaCombat).GetMethod("AttackLineBlocked",BindingFlags.Instance|BindingFlags.NonPublic);
                if(attackLine==null)throw new InvalidOperationException("Actual combat line method missing");
                foreach (string targetId in TargetIds)
                {
                    if (!sourceRows.TryGetValue(targetId, out JObject row) ||
                        (row["entity"]==null && !markers.ContainsKey(targetId)))
                        throw new InvalidOperationException("Missing preserved reactor target " + targetId);
                    // NPCs are spawned by the authoritative server; saved scenes
                    // contain their canonical definition, not static actor meshes.
                    if(row["entity"] is JObject entity &&
                        (entity.Value<string>("kind")!="npc" || !entity.Value<bool>("hostileToPlayer") ||
                        targetId=="zero_custodian" && entity.Value<string>("bossId")!="zeroCustodian"))
                        throw new InvalidOperationException("Reactor actor rules changed "+targetId);
                    Vector3 target = new Vector3(row["position"].Value<float>("x"),
                        row["position"].Value<float>("y") + 1.12f,
                        row["position"].Value<float>("z"));
                    var visible = new List<Vector3>();
                    int tileClear = 0, physicalClear = 0, actualCombatClear=0;
                    foreach (Vector3 shot in standing)
                    {
                        if (visible.Count >= 3) break;
                        float range = Vector2.Distance(new Vector2(shot.x,shot.z),new Vector2(target.x,target.z));
                        if (range < 3f || range > 24f) continue;
                        bool tiles = TileLine(fog, definition, shot, target);
                        if (tiles) tileClear++;
                        string blocker = PhysicalBlocker(shot, target, targetId, location);
                        if (blocker == null) physicalClear++;
                        shooter.transform.position=shot-Vector3.up*1.12f;
                        bool combatClear=!(bool)attackLine.Invoke(combat,new object[]{target-Vector3.up*1.12f,1f});
                        if(combatClear)actualCombatClear++;
                        // A free capsule in an isolated service pocket cannot
                        // count as a firing position. Walk the saved physical
                        // scene from the authored spawn before accepting it.
                        if (tiles && blocker == null && combatClear && access.WalkFromSpawn(shot)) visible.Add(shot);
                    }
                    reports.Add(new { id=targetId, target=new {target.x,target.y,target.z},
                        tileClear, physicalClear,actualCombatClear,sightlines=visible.Count,
                        examples=visible.Take(5).Select(point=>new {x=point.x,y=point.y,z=point.z}).ToArray() });
                    if (visible.Count == 0) failures.Add("No safe authoritative sightline: " + targetId);
                    if (targetId == "zero_custodian" && !visible.Any(point => point.z <= 0f))
                        failures.Add("Boss invisible from reactor approach");
                }

                Object.DestroyImmediate(combatObject);
                File.WriteAllText(output, JsonConvert.SerializeObject(new {
                    scene="coreLabCenterReactor",sourceSHA256,sourceVersion=source.Value<string>("surfaceVersion") ?? source.Value<string>("roomAppearanceTheme"),
                    safeStanding=standing.Count, reachableGrid=access.ReachableCount,
                    actualWalkAttempts=access.WalkAttempts, targets=reports, failures
                }, Formatting.Indented));
                if (failures.Count != 0) throw new InvalidOperationException(string.Join("; ",failures));
                Debug.Log("[REACTOR VISIBILITY] PASS: saved collider and authored-tile lines to boss, escorts, shield nodes and anomalies");
                if (Application.isBatchMode) EditorApplication.Exit(0);
            }
            catch (Exception error)
            {
                Debug.LogException(error);
                if (Application.isBatchMode) EditorApplication.Exit(1);
                else throw;
            }
        }

        private static bool TryStand(RoaUnityLocationScene location, float x, float z, out Vector3 eye)
        {
            eye = default(Vector3);
            foreach (Collider ground in location.GroundRenderer.GetComponents<Collider>())
            {
                if (!ground.enabled || !ground.Raycast(new Ray(new Vector3(x,1000f,z),Vector3.down),out RaycastHit hit,2000f))
                    continue;
                float radius=RoaPlayerController.AuthoritativeCollisionRadius;
                float top=RoaGameBootstrap.PlayerHeight-radius;
                if (Physics.CheckCapsule(new Vector3(x,hit.point.y+radius+.08f,z),
                        new Vector3(x,hit.point.y+top,z),radius,~0,QueryTriggerInteraction.Ignore))
                    return false;
                eye=new Vector3(x,hit.point.y+1.12f,z);
                return true;
            }
            return false;
        }

        private static bool TileLine(RoaFogOfWar fog, LocationDefinition definition, Vector3 from, Vector3 to)
        {
            RoaCoords.WorldToTile(from,definition.TileWidth,definition.TileDepth,out int ax,out int az);
            RoaCoords.WorldToTile(to,definition.TileWidth,definition.TileDepth,out int bx,out int bz);
            return fog.HasStrictLineOfSight(ax,az,bx,bz,false) &&
                !fog.TerrainBlocksBallisticLine(from,to,false,.65f);
        }

        private static string PhysicalBlocker(Vector3 from, Vector3 to, string targetId, RoaUnityLocationScene location)
        {
            Vector3 delta=to-from;
            float length=delta.magnitude;
            if (length < 1f) return null;
            foreach (RaycastHit hit in Physics.RaycastAll(from,delta/length,length-.65f,~0,QueryTriggerInteraction.Ignore)
                .OrderBy(hit=>hit.distance))
            {
                if (hit.collider == null || hit.collider.transform.IsChildOf(location.GroundRenderer.transform)) continue;
                var marker=hit.collider.GetComponentInParent<KromkaPlacedObjectAuthoring>();
                if (marker != null)
                {
                    if (marker.StableObjectId == targetId) continue;
                    // Actors are never part of the server's static shot blockers.
                    if (marker.GameplayTags.Contains("npc") || marker.GameplayTags.Contains("enemy")) continue;
                    if (!marker.BlocksMovement && !marker.BlocksVision) continue;
                    return marker.StableObjectId;
                }
                return hit.collider.name;
            }
            return null;
        }

        private sealed class AccessGrid
        {
            private readonly RoaUnityLocationScene location;
            private readonly int nx,nz,start;
            private readonly bool[] open;
            private readonly float[] height;
            private readonly int[] parent;
            private readonly Dictionary<int,bool> physical = new Dictionary<int,bool>();
            public int ReachableCount { get; private set; }
            public int WalkAttempts { get; private set; }

            public AccessGrid(RoaUnityLocationScene location,JObject source)
            {
                this.location=location;
                float halfX=source["map"].Value<float>("width")/2-1;
                float halfZ=source["map"].Value<float>("depth")/2-1;
                nx=Mathf.RoundToInt(halfX*4)+1;
                nz=Mathf.RoundToInt(halfZ*4)+1;
                open=new bool[nx*nz];height=new float[open.Length];parent=new int[open.Length];
                for(int i=0;i<parent.Length;i++)parent[i]=-1;
                for(int i=0;i<open.Length;i++)
                {
                    Vector2 p=At(i);
                    if(TryStand(location,p.x,p.y,out Vector3 eye))
                    {
                        open[i]=true;
                        height[i]=eye.y-1.12f;
                    }
                }
                Vector2 spawn=new Vector2(source["spawn"].Value<float>("x"),source["spawn"].Value<float>("z"));
                start=Enumerable.Range(0,open.Length).Where(i=>open[i])
                    .OrderBy(i=>(At(i)-spawn).sqrMagnitude).First();
                if(Vector2.Distance(At(start),spawn)>.8f)
                    throw new InvalidOperationException("Reactor authored spawn is blocked");
                parent[start]=start;
                var queue=new Queue<int>();queue.Enqueue(start);
                while(queue.Count>0)
                {
                    int i=queue.Dequeue(),x=i%nx,z=i/nx;
                    for(int dz=-1;dz<=1;dz++)for(int dx=-1;dx<=1;dx++)
                    {
                        int xx=x+dx,zz=z+dz;
                        if(dx==0 && dz==0 || xx<0 || zz<0 || xx>=nx || zz>=nz)continue;
                        int next=zz*nx+xx;
                        if(!open[next] || parent[next]>=0)continue;
                        if(dx!=0 && dz!=0 && (!open[z*nx+xx] || !open[zz*nx+x]))continue;
                        if(Mathf.Abs(height[next]-height[i])>.35f*Mathf.Sqrt(dx*dx+dz*dz))continue;
                        parent[next]=i;queue.Enqueue(next);
                    }
                }
                ReachableCount=parent.Count(i=>i>=0);
            }

            private Vector2 At(int i)
            {
                // Map is 76×76, and RoomAppearanceProbe samples the same
                // half-metre lattice with a one-metre edge inset.
                return new Vector2(-37f+i%nx*.5f,-37f+i/nx*.5f);
            }

            private int Index(Vector3 point)
            {
                int x=Mathf.RoundToInt((point.x+37f)*2f),z=Mathf.RoundToInt((point.z+37f)*2f);
                return x>=0 && z>=0 && x<nx && z<nz ? z*nx+x : -1;
            }

            public bool Reachable(Vector3 point)
            {
                int i=Index(point);
                return i>=0 && parent[i]>=0;
            }

            public bool WalkFromSpawn(Vector3 point)
            {
                int end=Index(point);
                if(end<0 || parent[end]<0)return false;
                if(physical.TryGetValue(end,out bool previous))return previous;
                WalkAttempts++;
                var path=new List<int>();
                for(int i=end;;i=parent[i]){path.Add(i);if(i==start)break;}
                path.Reverse();
                var walker=new GameObject("ReactorActualShooter");
                Vector2 origin=At(start);
                walker.transform.position=new Vector3(origin.x,height[start]+RoaGameBootstrap.PlayerHeight/2,origin.y);
                var body=walker.AddComponent<CharacterController>();
                body.height=RoaGameBootstrap.PlayerHeight;body.center=Vector3.zero;
                RoaPlayerController.ConfigureAuthoritativeCollision(body);
                bool okay=true;
                try
                {
                    foreach(int i in path.Skip(1))
                    {
                        Vector2 step=At(i);
                        for(int n=0;n<20;n++)
                        {
                            Vector2 delta=step-new Vector2(walker.transform.position.x,walker.transform.position.z);
                            if(delta.magnitude<.08f)break;
                            delta=delta.normalized*Mathf.Min(.08f,delta.magnitude);
                            body.Move(new Vector3(delta.x,-.04f,delta.y));
                        }
                        if(Vector2.Distance(new Vector2(walker.transform.position.x,walker.transform.position.z),step)>.3f)
                        {
                            okay=false;break;
                        }
                    }
                }
                finally{Object.DestroyImmediate(walker);}
                physical[end]=okay;
                return okay;
            }
        }
    }
}
