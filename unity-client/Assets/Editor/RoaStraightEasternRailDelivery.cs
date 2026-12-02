#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Reflection;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using RealmOfAshes.World;
using Kromka;
using Kromka.Authoring;
using Kromka.EditorTools;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object=UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Bounded native export, persisted delivery and physical review of the eastern rail replacement.</summary>
    public static class RoaStraightEasternRailDelivery
    {
        static string Work=>Environment.GetEnvironmentVariable("ROA_EAST_RAIL_WORK")??"D:/tmp/kromka-rail-direct/prepared-v2";
        static void Need(bool value,string message){if(!value)throw new InvalidOperationException(message);}
        static MeshCollider ActualGround(RoaUnityLocationScene location)=>location.GroundRenderer.GetComponents<MeshCollider>().Single(c=>c.enabled&&c.gameObject.activeInHierarchy&&!c.isTrigger);
        static float ActualRoadHeight(RoaUnityLocationScene location,float x,float z)
        {
            var collider=ActualGround(location);var origin=location.transform.TransformPoint(new Vector3(x,0,z));origin.y=collider.bounds.max.y+10;
            Need(collider.Raycast(new Ray(origin,Vector3.down),out var hit,collider.bounds.size.y+20),"Actual road route collider missing");
            return location.transform.InverseTransformPoint(hit.point).y;
        }
        static string[] Ids()=>((JArray)JObject.Parse(File.ReadAllText(Work+"/selection.json"))["zoneIds"]).Values<string>().ToArray();
        static RoaSectorSurface.Profile Header(string zone)=>new RoaRuntimeSectorCatalog().Headers.Single(p=>p.zoneId==zone);
        static string LocationId(string zone)=>Header(zone).locationId;
        static string DefinitionPath(string zone)=>"../data/"+(LocationId(zone)==zone?"zones/authored/"+zone:"locations/"+LocationId(zone))+".json";
        static void Guard()
        {
            Need(!EditorApplication.isPlayingOrWillChangePlaymode,"Rail delivery requires Edit mode");
            for(int i=0;i<UnityEngine.SceneManagement.SceneManager.sceneCount;i++)Need(!UnityEngine.SceneManagement.SceneManager.GetSceneAt(i).isDirty,"Preserve unsaved scene before rail delivery");
        }
        static void Clear()
        {
            RoaSectorSurface.ReloadAuthoredCatalog();
            foreach(string name in new[]{"WaterIndexes","RailIndexes","BoundaryNeighbours"})
                (typeof(RoaSectorSurface).GetField(name,BindingFlags.NonPublic|BindingFlags.Static)?.GetValue(null) as System.Collections.IDictionary)?.Clear();
            EditorUtility.UnloadUnusedAssetsImmediate();GC.Collect();GC.WaitForPendingFinalizers();GC.Collect();
        }
        static void Bind(Dictionary<string,RoaSectorSurface.Profile> values)=>typeof(RoaSectorSurface).GetField("_profiles",BindingFlags.NonPublic|BindingFlags.Static).SetValue(null,values);
        static HashSet<string> Closure(IEnumerable<RoaSectorSurface.Profile> headers)
        {
            var all=headers.ToArray();var ids=Ids().ToHashSet(StringComparer.Ordinal);var selected=all.Where(p=>ids.Contains(p.zoneId)).ToArray();
            return all.Where(p=>selected.Any(q=>Mathf.Abs(p.mapMinX-q.mapMinX)<=q.mapSpan&&Mathf.Abs(p.mapMinY-q.mapMinY)<=q.mapSpan)).Select(p=>p.locationId).ToHashSet(StringComparer.Ordinal);
        }
        static void LoadSaved()
        {
            Clear();RoaRuntimeSectorCatalogBuild.PreparePlayCatalog();var catalog=new RoaRuntimeSectorCatalog();var closure=Closure(catalog.Headers);
            Bind(catalog.Headers.ToDictionary(p=>p.locationId,p=>closure.Contains(p.locationId)?catalog.Find(p.locationId):p));RoaRoadPresentation.Reload();
        }
        static void Backup(string file)
        {
            string target=Work+"/backup/"+file;Directory.CreateDirectory(Path.GetDirectoryName(target));if(!File.Exists(target))File.Copy(file,target);
        }
        static void Fail(Exception error,string phase){File.WriteAllText(Work+"/"+phase+"-error.txt",error.ToString());Debug.LogException(error);if(Application.isBatchMode)EditorApplication.Exit(1);}
        public static void Export()
        {
            try
            {
                Guard();
                if(Environment.GetEnvironmentVariable("ROA_EAST_RAIL_CAPTURE_BEFORE")=="1")
                {LoadSaved();CaptureWorld(true);EditorSceneManager.NewScene(NewSceneSetup.EmptyScene);}
                Clear();string input=Work+"/lattice-request.json";string source=File.ReadAllText(input);
                var headers=RoaSectorProfileSplit.Documents(source).Select(d=>JsonUtility.FromJson<RoaSectorSurface.Profile>(RoaSectorProfileSplit.Header(d).ToString(Newtonsoft.Json.Formatting.None))).ToArray();
                var closure=Closure(headers);var profiles=new Dictionary<string,RoaSectorSurface.Profile>();
                foreach(string document in RoaSectorProfileSplit.Documents(source))
                    if(closure.Contains(RoaSectorProfileSplit.Header(document).Value<string>("locationId")))
                    {var p=RoaFiniteRoadFormation.DecodeCatalog("{\"profiles\":["+document+"]}").Single();profiles.Add(p.locationId,p);}
                Bind(profiles);source=null;GC.Collect();
                Environment.SetEnvironmentVariable("ROA_GROUND_LATTICE_INPUT",input);Environment.SetEnvironmentVariable("ROA_SURFACE_PREVIEW_INPUT",input);
                Environment.SetEnvironmentVariable("ROA_GROUND_LATTICE_OUT",Work+"/lattice-export.json");RoaSectorGroundLatticeExport.Run();
            }
            catch(Exception error){Fail(error,"export");}
        }
        public static void CaptureBefore()
        {
            try{Guard();LoadSaved();CaptureWorld(true);if(Application.isBatchMode)EditorApplication.Exit(0);}
            catch(Exception error){Fail(error,"before");}
        }
        public static void Bake()
        {
            try
            {
                Guard();foreach(string id in Ids()){Backup(KromkaLocationSceneCatalog.ScenePath(LocationId(id)));Backup("Assets/Art/Kromka/SectorSurfaces/"+LocationId(id)+".asset");Backup(DefinitionPath(id));}
                Backup(KromkaLocationSceneCatalog.WorldMapScenePath);Backup("Assets/Art/Kromka/WorldSectorSurfaces.asset");
                // Keep the original collider baseline if a later save/export
                // failed after some owners were already persisted.
                LoadSaved();string baselinePath=Work+"/native-road-before.json";
                var beforeRoads=File.Exists(baselinePath)?JArray.Parse(File.ReadAllText(baselinePath)):SampleCrossingColliders(null);
                if(!File.Exists(baselinePath))File.WriteAllText(baselinePath,beforeRoads.ToString());
                Environment.SetEnvironmentVariable("ROA_SECTOR_IDS",string.Join(",",Ids().Select(LocationId)));Environment.SetEnvironmentVariable("ROA_WORLD_SECTOR_IDS",string.Join(",",Ids()));
                Environment.SetEnvironmentVariable("ROA_REQUIRE_SAVED_SURFACES","1");RoaSectorSurfaceBaker.Run(false);
                FinishSaved(beforeRoads);
            }
            catch(Exception error){Fail(error,"bake");}
        }
        public static void FinalizeSaved()
        {
            try{Guard();LoadSaved();FinishSaved(JArray.Parse(File.ReadAllText(Work+"/native-road-before.json")));}
            catch(Exception error){Fail(error,"finalize");}
        }
        static void FinishSaved(JArray beforeRoads)
        {
            var roadGrades=SampleCrossingColliders(beforeRoads);File.WriteAllText(Work+"/native-road-after.json",roadGrades.ToString());
            var physical=VerifyAndCaptureLocal();var seam=VerifyBoundary();var sourceJoin=VerifySourceJoin();var terminalAccess=VerifyTerminalAccess();var cityBoundary=VerifyPreservedCityBoundary();
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene);EditorUtility.UnloadUnusedAssetsImmediate();GC.Collect();
            Environment.SetEnvironmentVariable("ROA_WORLD_SECTOR_IDS",string.Join(",",Ids()));RoaWorldSurfaceBaker.Run(false);CaptureWorld();
            File.WriteAllText(Work+"/delivery.json",new JObject{["status"]="SAVED_RELOADED",["zoneIds"]=new JArray(Ids()),["localPhysicalChecks"]=physical,["actualBoundaryWalks"]=seam,["actualPreservedSourceJoin"]=sourceJoin,["terminalAccessWalks"]=terminalAccess,["preservedCityBoundary"]=cityBoundary,["desktopAndActualMobileLodCaptured"]=true}.ToString());
            if(Application.isBatchMode)EditorApplication.Exit(0);
        }
        public static void InspectSaved()
        {
            try
            {
                Guard();LoadSaved();
                File.WriteAllText(Work+"/native-road-diagnostic.json",SampleCrossingColliders(null).ToString());
                var local=VerifyAndCaptureLocal();var seam=VerifyBoundary();var terminal=VerifyTerminalAccess();var city=VerifyPreservedCityBoundary();
                File.WriteAllText(Work+"/saved-inspection.json",new JObject{["status"]="DIAGNOSTIC_ONLY_ROAD_GRADE_NOT_ACCEPTED",["local"]=local,["seam"]=seam,["terminal"]=terminal,["city"]=city}.ToString());
                if(Application.isBatchMode)EditorApplication.Exit(0);
            }
            catch(Exception error){Fail(error,"inspection");}
        }
        public static void BakeWorldSaved()
        {
            try
            {
                Guard();LoadSaved();Environment.SetEnvironmentVariable("ROA_WORLD_SECTOR_IDS",string.Join(",",Ids()));
                RoaWorldSurfaceBaker.Run(false);CaptureWorld();
                File.WriteAllText(Work+"/world-saved-review.json",new JObject{["status"]="SAVED_RELOADED_ROAD_GRADE_ACCEPTANCE_PENDING",["zoneIds"]=new JArray(Ids())}.ToString());
                if(Application.isBatchMode)EditorApplication.Exit(0);
            }
            catch(Exception error){Fail(error,"world-review");}
        }
        static JArray VerifyAndCaptureLocal()
        {
            var rows=new JArray();Directory.CreateDirectory(Work+"/after-local");
            foreach(string id in Ids())
            {
                EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.ScenePath(LocationId(id)));var location=Object.FindFirstObjectByType<RoaUnityLocationScene>();var p=RoaSectorSurface.Find(LocationId(id));
                Need(location?.GroundRenderer!=null&&p!=null,"Missing saved rail location "+id);
                Need(RoaWorldSurfaceBaker.SavedLocalSurfaceProblem(p,location,File.ReadAllText(DefinitionPath(id)),JObject.Parse(File.ReadAllText(Work+"/publication.json")).Value<string>("sourceHash"))==null,"Rail native scene not current "+id);
                RoaEasternRailRetainingCarry.VerifySaved(location,p);
                var root=location.GetComponentsInChildren<RoaSectorRailInfrastructure>(true);
                Need(root.Length>0||p.railInfrastructure.Length==0,"Saved rail infrastructure missing "+id);
                var row=new JObject{["zoneId"]=id,["savedReloaded"]=true,["walks"]=new JArray()};rows.Add(row);
                var props=new JArray();var removed=((JArray)JObject.Parse(File.ReadAllText(Work+"/plan.json"))["placementOverrides"]).OfType<JObject>().Where(q=>q.Value<string>("zoneId")==id).Select(q=>q.Value<string>("id")).ToHashSet(StringComparer.Ordinal);
                foreach(var marker in location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true))
                {
                    Need(!removed.Contains(marker.StableObjectId),"Retired rail clutter survived saved reload "+marker.StableObjectId);
                    var renderers=marker.GetComponentsInChildren<Renderer>(true).Where(r=>r.enabled&&r.gameObject.activeInHierarchy&&r.GetComponent<TextMesh>()==null&&r.GetComponent<TMPro.TMP_Text>()==null).ToArray();if(renderers.Length==0)continue;
                    var propBounds=renderers[0].bounds;foreach(var renderer in renderers.Skip(1))propBounds.Encapsulate(renderer.bounds);
                    var minimum=new Vector3(float.PositiveInfinity,float.PositiveInfinity,float.PositiveInfinity);var maximum=new Vector3(float.NegativeInfinity,float.NegativeInfinity,float.NegativeInfinity);
                    for(int k=0;k<8;k++){var q=location.transform.InverseTransformPoint(new Vector3((k&1)==0?propBounds.min.x:propBounds.max.x,(k&2)==0?propBounds.min.y:propBounds.max.y,(k&4)==0?propBounds.min.z:propBounds.max.z));minimum=Vector3.Min(minimum,q);maximum=Vector3.Max(maximum,q);}
                    props.Add(new JObject{["id"]=marker.StableObjectId,["archetype"]=marker.ServerArchetypeId,["minimum"]=new JArray(minimum.x,minimum.y,minimum.z),["maximum"]=new JArray(maximum.x,maximum.y,maximum.z)});
                }
                File.WriteAllText(Work+"/after-local/"+id+".actual-prop-bounds.json",props.ToString());row["actualSavedProps"]=props.Count;row["retiredDecorAbsent"]=removed.Count;
                Physics.SyncTransforms();
                foreach(var route in p.railInfrastructure.Where(r=>!r.foreign&&r.id.Contains("grounded_east")))
                    foreach(float offset in new[]{-1.5f,0,1.5f})foreach(bool reverse in new[]{false,true})
                        ((JArray)row["walks"]).Add(Walk(location,route,offset,reverse));
                row["roadCrossings"]=VerifyRoadCrossings(location,p);
                var bounds=location.GroundRenderer.bounds;var focus=bounds.center;float span=Mathf.Max(bounds.size.x,bounds.size.z);
                Capture(Work+"/after-local/"+id+"-top.png",focus+Vector3.up*span*2,focus,span*.52f,1024,1024,true);
                Capture(Work+"/after-local/"+id+"-desktop.png",focus+new Vector3(0,span*1.1f,-span*.65f),focus,span*.44f,1280,720,true);
                Capture(Work+"/after-local/"+id+"-mobile.png",focus+new Vector3(0,span*1.1f,-span*.65f),focus,span*.44f,844,390,true);
                row["overviewDistanceFogSuppressed"]=true;
                row["status"]="PASS";File.WriteAllText(Work+"/after-local/"+id+".json",row.ToString());
                EditorSceneManager.NewScene(NewSceneSetup.EmptyScene);EditorUtility.UnloadUnusedAssetsImmediate();GC.Collect();
            }
            return rows;
        }
        static JArray SampleCrossingColliders(JArray baseline)
        {
            var rows=new JArray();
            foreach(var pair in new[]{("z_14_10","gate_west"),("z_14_09","gate_south"),("z_14_09","gate_east")})
            {
                EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.ScenePath(pair.Item1));var location=Object.FindFirstObjectByType<RoaUnityLocationScene>();var collider=ActualGround(location);Need(collider?.sharedMesh!=null,"Actual saved road collider absent");Physics.SyncTransforms();
                var p=RoaSectorSurface.Find(pair.Item1);var road=p.roads.Single(r=>r.id==pair.Item2);var points=road.points?.Length>1?road.points:new[]{road.a,road.b};var samples=new JArray();float maximumGrade=0;
                foreach(float lane in new[]{-2.5f,0,2.5f})for(int i=1;i<points.Length;i++)
                {
                    var a=new Vector2(points[i-1].x,points[i-1].z);var b=new Vector2(points[i].x,points[i].z);float run=Vector2.Distance(a,b);if(run<1e-6f)continue;var direction=(b-a)/run;int n=Mathf.CeilToInt(run/.25f);float? last=null;
                    for(int k=0;k<=n;k++)
                    {
                        var q=Vector2.Lerp(a,b,k/(float)n)+new Vector2(-direction.y,direction.x)*lane;if(Mathf.Abs(q.x)>p.width/2-.02f||Mathf.Abs(q.y)>p.depth/2-.02f){last=null;continue;}
                        var world=location.transform.TransformPoint(new Vector3(q.x,0,q.y));world.y=collider.bounds.max.y+10;
                        Need(collider.Raycast(new Ray(world,Vector3.down),out var hit,collider.bounds.size.y+20),"Saved road native collider ray missed "+pair+" "+q);
                        float h=location.transform.InverseTransformPoint(hit.point).y;if(last.HasValue)maximumGrade=Mathf.Max(maximumGrade,Mathf.Abs(h-last.Value)/(run/n));last=h;samples.Add(new JArray(q.x,q.y,h));
                    }
                }
                var row=new JObject{["zoneId"]=pair.Item1,["roadId"]=pair.Item2,["maximumActualColliderGrade"]=maximumGrade,["actualColliderSamples"]=samples,["colliderAsset"]=AssetDatabase.GetAssetPath(collider.sharedMesh)};
                if(baseline!=null){var old=baseline.OfType<JObject>().Single(r=>r.Value<string>("zoneId")==pair.Item1&&r.Value<string>("roadId")==pair.Item2);float previous=old.Value<float>("maximumActualColliderGrade");row["previousActualColliderGrade"]=previous;Need(maximumGrade<=previous+.002f,"Native road crossing became steeper "+pair+" "+maximumGrade+" > "+previous);}
                rows.Add(row);
            }
            return rows;
        }
        static JArray VerifyRoadCrossings(RoaUnityLocationScene location,RoaSectorSurface.Profile p)
        {
            var rows=new JArray();var seen=new List<Vector2>();var relief=Resources.Load<RoaGlobalMapRelief>(RoaGlobalMapRelief.ResourceKey);
            float Cross(Vector2 a,Vector2 b)=>a.x*b.y-a.y*b.x;
            foreach(var road in p.roads.Where(r=>r.type!="railway"))
            {
                var points=road.points?.Length>1?road.points:new[]{road.a,road.b};float previous=0;
                for(int i=1;i<points.Length;i++)
                {
                    var a=new Vector2(points[i-1].x,points[i-1].z);var b=new Vector2(points[i].x,points[i].z);float run=Vector2.Distance(a,b);
                    foreach(var rail in p.railInfrastructure.Where(r=>!r.foreign&&r.id.Contains("grounded_east")))for(int j=1;j<rail.points.Length;j++)
                    {
                        var c=new Vector2(rail.points[j-1].x,rail.points[j-1].z);var d=new Vector2(rail.points[j].x,rail.points[j].z);float den=Cross(b-a,d-c);if(Mathf.Abs(den)<1e-7f)continue;
                        float t=Cross(c-a,d-c)/den,u=Cross(c-a,b-a)/den;if(t<0||t>1||u<0||u>1)continue;var at=Vector2.Lerp(a,b,t);
                        if(seen.Any(v=>Vector2.Distance(v,at)<1))continue;seen.Add(at);float station=previous+run*t;
                        var lane=new List<RoaSectorSurface.RailPoint>();float start=0;
                        for(int k=1;k<points.Length;k++)
                        {
                            var x=new Vector2(points[k-1].x,points[k-1].z);var y=new Vector2(points[k].x,points[k].z);float length=Vector2.Distance(x,y);int n=Mathf.Max(1,Mathf.CeilToInt(length/2));
                            for(int m=0;m<=n;m++){float s=start+length*m/n;if(Mathf.Abs(s-station)>35)continue;var pos=Vector2.Lerp(x,y,m/(float)n);if(lane.Count>0&&Vector2.Distance(pos,new Vector2(lane.Last().x,lane.Last().z))<.01f)continue;
                                lane.Add(new RoaSectorSurface.RailPoint{x=pos.x,z=pos.y,h=ActualRoadHeight(location,pos.x,pos.y)});}
                            start+=length;
                        }
                        var route=new RoaSectorSurface.RailInfrastructure{id=road.id+"_actual_level_crossing",points=lane.ToArray()};var checks=new JArray();
                        foreach(float offset in new[]{-1.5f,0,1.5f})foreach(bool reverse in new[]{false,true})checks.Add(Walk(location,route,offset,reverse));
                        rows.Add(new JObject{["roadId"]=road.id,["x"]=at.x,["z"]=at.y,["actualWalks"]=checks,["status"]="PASS"});
                    }
                    previous+=run;
                }
            }
            return rows;
        }
        static JArray VerifyBoundary()
        {
            var a=RoaSectorSurface.Find("z_14_09");var b=RoaSectorSurface.Find("z_14_10");
            EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.ScenePath(a.locationId));
            EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.ScenePath(b.locationId),OpenSceneMode.Additive);
            var locations=Object.FindObjectsByType<RoaUnityLocationScene>(FindObjectsSortMode.None);var first=locations.Single(l=>l.LocationId==a.locationId);var second=locations.Single(l=>l.LocationId==b.locationId);
            var group=new GameObject("Actual adjacent rail sectors");first.transform.SetParent(group.transform,true);second.transform.SetParent(group.transform,true);
            second.transform.position=first.transform.position+new Vector3((b.mapMinX-a.mapMinX)/a.mapSpan*a.width,(b.datum-a.datum)*a.gain,(a.mapMinY-b.mapMinY)/a.mapSpan*a.depth);
            var plan=JObject.Parse(File.ReadAllText(Work+"/plan.json"));
            var points=((JArray)plan["line"]).OfType<JObject>().Where(q=>Math.Abs(q.Value<double>("y")-200)<1.25).Select(q=>new RoaSectorSurface.RailPoint{x=(q.Value<float>("x")-a.mapMinX-10)*16,z=(a.mapMinY+10-q.Value<float>("y"))*16,h=(q.Value<float>("H160")/160-a.datum)*a.gain}).ToArray();
            Need(points.Length>4,"Adjacent rail seam samples absent");var route=new RoaSectorSurface.RailInfrastructure{id="grounded_east_actual_shared_boundary",points=points};var rows=new JArray();Physics.SyncTransforms();
            foreach(float offset in new[]{-1.5f,0,1.5f})foreach(bool reverse in new[]{false,true})rows.Add(Walk(first,route,offset,reverse,group.transform,false));
            File.WriteAllText(Work+"/actual-boundary-walks.json",rows.ToString());EditorSceneManager.NewScene(NewSceneSetup.EmptyScene);return rows;
        }
        static JObject VerifyTerminalAccess()
        {
            var a=RoaSectorSurface.Find("z_14_09");var b=RoaSectorSurface.Find("z_15_09");
            EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.ScenePath(a.locationId));EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.ScenePath(b.locationId),OpenSceneMode.Additive);
            var locations=Object.FindObjectsByType<RoaUnityLocationScene>(FindObjectsSortMode.None);var first=locations.Single(l=>l.LocationId==a.locationId);var second=locations.Single(l=>l.LocationId==b.locationId);
            var group=new GameObject("Actual paired terminal access sectors");first.transform.SetParent(group.transform,true);second.transform.SetParent(group.transform,true);second.transform.position=first.transform.position+new Vector3((b.mapMinX-a.mapMinX)/a.mapSpan*a.width,(b.datum-a.datum)*a.gain,(a.mapMinY-b.mapMinY)/a.mapSpan*a.depth);
            var source=a.roads.Single(r=>r.id=="relay_freight_terminal_access");var relief=Resources.Load<RoaGlobalMapRelief>(RoaGlobalMapRelief.ResourceKey);
            var route=new RoaSectorSurface.RailInfrastructure{id="actual_freight_terminal_access",points=source.points.Select(q=>new RoaSectorSurface.RailPoint{x=q.x,z=q.z,h=RoaSectorSurface.Height(a,relief,q.x,q.z,false,true)}).ToArray()};var walks=new JArray();Physics.SyncTransforms();
            foreach(float offset in new[]{-1.5f,0,1.5f})foreach(bool reverse in new[]{false,true})walks.Add(Walk(first,route,offset,reverse,group.transform,false));
            var terminal=(JObject)JObject.Parse(File.ReadAllText(Work+"/plan.json"))["terminal"];var q=terminal["buffer"];var forward=terminal["forwardUnitNativeXZ"];var f=new Vector3(forward.Value<float>("x"),0,forward.Value<float>("z")).normalized;
            var stop=new Vector3((q.Value<float>("x")-a.mapMinX-10)*16,(q.Value<float>("H160")/160-a.datum)*a.gain,(a.mapMinY+10-q.Value<float>("y"))*16);
            var actor=new GameObject("Actual terminal stop capsule");actor.transform.position=stop-f*3+Vector3.up*(RoaGameBootstrap.PlayerHeight*.5f+.1f);var cc=actor.AddComponent<CharacterController>();cc.height=RoaGameBootstrap.PlayerHeight;cc.center=Vector3.zero;RoaPlayerController.ConfigureAuthoritativeCollision(cc);Physics.SyncTransforms();
            for(int i=0;i<100;i++)cc.Move(f*.12f-Vector3.up*.12f);float endDistance=Vector3.Dot(actor.transform.position-stop,f);Object.DestroyImmediate(actor);Need(endDistance<-.35f&&endDistance>-2,"Freight buffer does not stop actual capsule at its expected native boundary "+endDistance);
            var result=new JObject{["status"]="PASS",["pairedSectors"]=new JArray(a.zoneId,b.zoneId),["walks"]=walks,["actualBufferStopDistance"]=endDistance};File.WriteAllText(Work+"/actual-terminal-access.json",result.ToString());EditorSceneManager.NewScene(NewSceneSetup.EmptyScene);return result;
        }
        static JObject VerifySourceJoin()
        {
            var p=RoaSectorSurface.Find("z_14_10");EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.ScenePath(p.locationId));
            var location=Object.FindFirstObjectByType<RoaUnityLocationScene>();double station=JObject.Parse(File.ReadAllText(Work+"/plan.json"))["cutoff"].Value<double>("stationMetres");
            var before=p.railInfrastructure.Where(r=>!r.foreign&&r.id.StartsWith(p.zoneId+"_ore_freight_rail_14_",StringComparison.Ordinal)).SelectMany(r=>r.points).Where(q=>q.alongMetres>=station-20.1&&q.alongMetres<=station+.01).OrderBy(q=>q.alongMetres).ToArray();
            var after=p.railInfrastructure.Where(r=>!r.foreign&&r.id.StartsWith(p.zoneId+"_ore_grounded_east_",StringComparison.Ordinal)).SelectMany(r=>r.points).Where(q=>q.alongMetres>station+.01&&q.alongMetres<=station+20.1).OrderBy(q=>q.alongMetres).ToArray();
            Need(before.Length>1&&after.Length>1,"Preserved railway source join absent");
            var route=new RoaSectorSurface.RailInfrastructure{id="actual_preserved_source_join",points=before.Concat(after).ToArray()};var walks=new JArray();Physics.SyncTransforms();
            foreach(float offset in new[]{-1.5f,0,1.5f})foreach(bool reverse in new[]{false,true})walks.Add(Walk(location,route,offset,reverse));
            var result=new JObject{["status"]="PASS",["actualWalks"]=walks};File.WriteAllText(Work+"/actual-preserved-source-join.json",result.ToString());EditorSceneManager.NewScene(NewSceneSetup.EmptyScene);return result;
        }
        static JObject Walk(RoaUnityLocationScene location,RoaSectorSurface.RailInfrastructure route,float offset,bool reverse,Transform combinedFrame=null,bool clipToSector=true)
        {
            var lane=new List<Vector3>();
            float terminalLimit=float.PositiveInfinity;
            if(route.id.Contains("grounded_east")&&!route.id.Contains("actual_shared"))
            {var plan=JObject.Parse(File.ReadAllText(Work+"/plan.json"));if(plan["terminal"]!=null)terminalLimit=((JArray)plan["line"]).Last.Value<float>("s")-4.5f;}
            for(int i=0;i<route.points.Length;i++)
            {
                var q=route.points[i];if(clipToSector&&(Mathf.Abs(q.x)>158||Mathf.Abs(q.z)>158))continue;
                if(q.alongMetres>terminalLimit)continue;
                var a=route.points[Mathf.Max(0,i-1)];var b=route.points[Mathf.Min(route.points.Length-1,i+1)];var along=new Vector3(b.x-a.x,0,b.z-a.z).normalized;
                lane.Add(new Vector3(q.x,q.h,q.z)+new Vector3(-along.z,0,along.x)*offset);
            }
            Need(lane.Count>1,"Empty native rail lane "+route.id);if(reverse)lane.Reverse();
            Transform frame=combinedFrame??location.transform;float Floor(Vector3 q)
            {
                var hits=Physics.RaycastAll(frame.TransformPoint(q+Vector3.up*2),-frame.up,4,~0,QueryTriggerInteraction.Ignore)
                    .Where(h=>!(h.collider is CharacterController)&&h.collider.transform.IsChildOf(frame)&&h.normal.y>.5f).OrderBy(h=>h.distance).ToArray();
                Need(hits.Length>0,"Actual rail support missing "+route.id+" "+q.ToString("R"));return frame.InverseTransformPoint(hits[0].point).y;
            }
            float first=Floor(lane[0]);var go=new GameObject("Rail real movement capsule");go.transform.position=frame.TransformPoint(new Vector3(lane[0].x,first+RoaGameBootstrap.PlayerHeight*.5f+.1f,lane[0].z));
            var cc=go.AddComponent<CharacterController>();cc.height=RoaGameBootstrap.PlayerHeight;cc.center=Vector3.zero;RoaPlayerController.ConfigureAuthoritativeCollision(cc);int moves=0;float maximumError=0;
            try
            {
                foreach(var other in Object.FindObjectsByType<CharacterController>(FindObjectsSortMode.None))if(other!=cc)Physics.IgnoreCollision(cc,other,true);Physics.SyncTransforms();
                foreach(var q in lane.Skip(1))
                {
                    var at=frame.InverseTransformPoint(go.transform.position);int budget=Mathf.CeilToInt(Vector2.Distance(new Vector2(at.x,at.z),new Vector2(q.x,q.z))/.12f)*3+80;
                    while(true)
                    {
                        at=frame.InverseTransformPoint(go.transform.position);var delta=new Vector2(q.x-at.x,q.z-at.z);if(delta.magnitude<.15f)break;
                        Need(budget-->0,"Rail capsule blocked "+route.id+" "+at.ToString("R"));delta=Vector2.ClampMagnitude(delta,.12f);cc.Move(frame.TransformVector(new Vector3(delta.x,-.12f,delta.y)));moves++;
                    }
                    at=frame.InverseTransformPoint(go.transform.position);float floor=Floor(new Vector3(at.x,q.y,at.z));float error=Mathf.Abs(at.y-cc.height*.5f-floor);maximumError=Mathf.Max(maximumError,error);Need(error<.3f,"Rail support gap "+error);
                }
                return new JObject{["route"]=route.id,["offset"]=offset,["reverse"]=reverse,["actualMoves"]=moves,["maximumFeetFloorError"]=maximumError,["status"]="PASS"};
            }
            finally{Object.DestroyImmediate(go);}
        }
        static JObject VerifyPreservedCityBoundary()
        {
            var a=RoaSectorSurface.Find("z_14_10");var b=RoaSectorSurface.Find("relayStation");
            EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.ScenePath(a.locationId));EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.ScenePath(b.locationId),OpenSceneMode.Additive);
            var locations=Object.FindObjectsByType<RoaUnityLocationScene>(FindObjectsSortMode.None);var first=locations.Single(l=>l.LocationId==a.locationId);var city=locations.Single(l=>l.LocationId==b.locationId);
            var ground=ActualGround(first);var cityGround=ActualGround(city);
            Need(ground?.sharedMesh!=null&&cityGround?.sharedMesh!=null,"Preserved boundary saved colliders absent");Physics.SyncTransforms();
            float Floor(RoaUnityLocationScene location,MeshCollider collider,float x,float z)
            {
                var start=location.transform.TransformPoint(new Vector3(x,0,z));start.y=collider.bounds.max.y+10;
                Need(collider.Raycast(new Ray(start,Vector3.down),out var hit,collider.bounds.size.y+20),"Preserved city boundary native ray missed");return location.transform.InverseTransformPoint(hit.point).y;
            }
            double maximum=0;int samples=0;for(int i=0;i<=2560;i++)
            {
                float z=-160+i*.125f;double x=(a.datum+Floor(first,ground,160,z)/a.gain)*160,y=(b.datum+Floor(city,cityGround,-80,z*.5f)/b.gain)*160;
                maximum=Math.Max(maximum,Math.Abs(x-y));samples++;
            }
            Need(maximum<.0001,"Preserved city boundary has an actual MC step "+maximum);
            var expected=RoaSolvedDryRoadRetainingNativeStage.BuildActualGround(a,Resources.Load<RoaGlobalMapRelief>(RoaGlobalMapRelief.ResourceKey));
            // ProjectCore persists the tunnel-mouth cut in both MF and MC.
            // Compare the complete production result, rather than its uncut
            // lattice/patch input (which deliberately still covers portals).
            var visibleExpected=RoaSectorRailInfrastructure.VisibleTerrain(expected,a,first.GroundRenderer.transform);
            try
            {
                string hash=RoaSolvedDryRoadRetaining.MeshHash(visibleExpected.vertices,visibleExpected.triangles);
                Need(hash==RoaSolvedDryRoadRetaining.MeshHash(ground.sharedMesh.vertices,ground.sharedMesh.triangles),"Composed native input was not saved to the actual MC");
                var visible=first.GroundRenderer.GetComponent<MeshFilter>().sharedMesh;Need(hash==RoaSolvedDryRoadRetaining.MeshHash(visible.vertices,visible.triangles),"Composed native input was not saved to the actual MF");
            }
            finally{if(visibleExpected!=expected)Object.DestroyImmediate(visibleExpected);Object.DestroyImmediate(expected);}
            var walks=new JArray();foreach(float x in new[]{123.75f,126.25f})
            {
                var points=Enumerable.Range(0,37).Select(i=>new RoaSectorSurface.RailPoint{x=x,z=78.75f+i*1.6666667f,h=Floor(first,ground,x,78.75f+i*1.6666667f)}).ToArray();
                var route=new RoaSectorSurface.RailInfrastructure{id="actual_retained_city_soil_interface",points=points};foreach(bool reverse in new[]{false,true})walks.Add(Walk(first,route,0,reverse));
            }
            var result=new JObject{["status"]="PASS",["actualMFAndMCMatchComposedInput"]=true,["actualFullBoundarySamples"]=samples,["maximumFullMetreDifference"]=maximum,["actualInterfaceWalks"]=walks};
            File.WriteAllText(Work+"/actual-preserved-city-boundary.json",result.ToString());EditorSceneManager.NewScene(NewSceneSetup.EmptyScene);return result;
        }
        static void Capture(string file,Vector3 position,Vector3 focus,float size,int width,int height,bool overview=false)
        {
            var go=new GameObject("Rail review camera");var camera=go.AddComponent<Camera>();camera.enabled=false;camera.orthographic=true;camera.orthographicSize=size;camera.nearClipPlane=.001f;camera.farClipPlane=Mathf.Max(1000,(position-focus).magnitude*5);
            camera.transform.position=position;camera.transform.LookAt(focus);bool fog=RenderSettings.fog;
            try{if(overview)RenderSettings.fog=false;KromkaSceneShot.Capture(camera,file,width,height);}finally{RenderSettings.fog=fog;Object.DestroyImmediate(go);}
        }
        public static void CaptureRuntime(RoaLocationLoader loader,string id)
        {
            Need(Application.isPlaying,"Rail runtime review requires actual Play mode");
            var location=loader.CurrentGroundRenderer.GetComponentInParent<RoaUnityLocationScene>();var p=RoaSectorSurface.Find(id);
            Need(location!=null&&p!=null,"Missing loaded native rail owner "+id);string output=Work+"/runtime";Directory.CreateDirectory(output);
            if(Environment.GetEnvironmentVariable("ROA_CAPTURE_EASTERN_RAIL_CROSSINGS_ONLY")=="1")
            {
                Need(p.zoneId=="z_14_09","Crossing close capture requires the selected road owner");
                var crossings=JObject.Parse(File.ReadAllText(Work+"/after-local/"+p.zoneId+".json"))["roadCrossings"].OfType<JObject>().ToArray();
                var views=new JArray();Physics.SyncTransforms();
                foreach(string roadId in new[]{"gate_south","gate_east"})
                {
                    var crossing=crossings.Single(r=>r.Value<string>("roadId")==roadId);
                    float x=crossing.Value<float>("x"),z=crossing.Value<float>("z");
                    var crossingFocus=location.transform.TransformPoint(new Vector3(x,ActualRoadHeight(location,x,z),z));
                    foreach(bool mobile in new[]{false,true})
                    {
                        string mode=mobile?"mobile":"desktop",name="crossing-"+roadId+"-"+mode+".png";
                        Capture(output+"/"+name,crossingFocus+new Vector3(25,28,-25),crossingFocus,18,mobile?844:1280,mobile?390:720);
                        views.Add(new JObject{["file"]=name,["roadId"]=roadId,["x"]=x,["z"]=z,["fogPreserved"]=true});
                    }
                }
                File.WriteAllText(output+"/crossings-close.json",new JObject{["status"]="CAPTURED",["actualPlayMode"]=true,["loadedLocationId"]=id,["views"]=views}.ToString());
                return;
            }

            var walks=new JArray();Physics.SyncTransforms();
            foreach(var route in p.railInfrastructure.Where(r=>!r.foreign&&r.id.Contains("grounded_east")))
                foreach(float lane in new[]{-1.5f,0,1.5f})foreach(bool reverse in new[]{false,true})walks.Add(Walk(location,route,lane,reverse));
            var bounds=loader.CurrentGroundRenderer.bounds;var focus=bounds.center;float span=Mathf.Max(bounds.size.x,bounds.size.z);
            foreach(bool mobile in new[]{false,true})
            {
                string mode=mobile?"mobile":"desktop";
                Capture(output+"/"+p.zoneId+"-overview-"+mode+".png",focus+new Vector3(0,span*1.1f,-span*.65f),focus,span*.44f,mobile?844:1280,mobile?390:720,true);
                var owned=p.railInfrastructure.FirstOrDefault(r=>!r.foreign&&r.id.Contains("grounded_east"));
                var view=owned!=null?owned.points[owned.points.Length/2]:null;
                var close=location.transform.TransformPoint(view!=null?new Vector3(view.x,view.h,view.z):new Vector3(0,ActualRoadHeight(location,0,0),0));
                Capture(output+"/"+p.zoneId+"-"+mode+".png",close+new Vector3(0,22,-16),close,12,mobile?844:1280,mobile?390:720);
                if(p.zoneId=="z_14_10")
                {
                    var join=JObject.Parse(File.ReadAllText(Work+"/plan.json"))["cutoff"];
                    var at=location.transform.TransformPoint(new Vector3((join.Value<float>("x")-p.mapMinX-10)*16,(join.Value<float>("H160")/160-p.datum)*p.gain,(p.mapMinY+10-join.Value<float>("y"))*16));
                    Capture(output+"/preserved-join-"+mode+".png",at+new Vector3(24,28,-24),at,24,mobile?844:1280,mobile?390:720);
                }
                if(p.zoneId!="z_14_09")continue;
                var q=JObject.Parse(File.ReadAllText(Work+"/plan.json"))["terminal"]["flatDeckCentre"];
                var terminal=location.transform.TransformPoint(new Vector3((q.Value<float>("x")-p.mapMinX-10)*16,(q.Value<float>("H160")/160-p.datum)*p.gain,(p.mapMinY+10-q.Value<float>("y"))*16));
                Capture(output+"/terminal-"+mode+".png",terminal+new Vector3(23,25,-23),terminal,15,mobile?844:1280,mobile?390:720);
            }
            File.WriteAllText(output+"/"+p.zoneId+".json",new JObject{["status"]="PASS",["actualPlayMode"]=true,["loadedLocationId"]=id,["walks"]=walks,["desktopAndMobileCaptured"]=true}.ToString());
        }
        static void CaptureWorld(bool before=false)
        {
            EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.WorldMapScenePath);var map=Object.FindFirstObjectByType<RoaUnityGlobalMapScene>();Need(map!=null,"Saved global map absent");
            string output=Work+(before?"/before-global":"/after-global");Directory.CreateDirectory(output);var appearances=map.GetComponentsInChildren<RoaWorldMapSectorAppearance>(true);var selected=appearances.Where(a=>Ids().Any(id=>a.name==id+"_LocalAppearance")).ToArray();
            Need(selected.Length==Ids().Length,"Global rail owner count differs");
            var anchor=selected.Single(a=>a.name=="z_14_09_LocalAppearance");float unit=anchor.transform.lossyScale.x;
            // Use the saved native-sector frame, not an assumed map display scale.
            var focus=anchor.transform.TransformPoint(new Vector3(0,0,-112));float span=640*unit;
            foreach(bool mobile in new[]{false,true})
            {
                foreach(var a in appearances)a.SetMobile(mobile);string mode=mobile?"mobile":"desktop";float top=selected.SelectMany(a=>a.GetComponentsInChildren<Renderer>(true)).Where(r=>r.enabled&&r.gameObject.activeInHierarchy).Max(r=>r.bounds.max.y);focus.y=top;
                Capture(output+"/rail-"+mode+"-top.png",focus+Vector3.up*span*2,focus,span*.55f,mobile?844:1280,mobile?390:720);
                Capture(output+"/rail-"+mode+"-angle.png",focus+new Vector3(span*.7f,span,-span*.7f),focus,span*.55f,mobile?844:1280,mobile?390:720);
                foreach(var a in selected)
                {
                    var f=a.transform.TransformPoint(Vector3.zero);f.y=top;float size=320*a.transform.lossyScale.x;Capture(output+"/"+a.name.Replace("_LocalAppearance","")+"-"+mode+".png",f+Vector3.up*size*2,f,size*.52f,mobile?844:1280,mobile?390:720);
                }
            }
        }
    }
}
#endif
