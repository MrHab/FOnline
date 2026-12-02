#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using Kromka;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object=UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    // Rebuilds only inexpensive road ribbons against the saved overview LODs.
    // Buildings, earth, water, picking meshes and existing shore clips survive.
    public static class RoaWorldRoadNetworkRenderBaker
    {
        const string Work="D:/FOnline-work-runtime/road-network-oct25",Asset="Assets/Art/Kromka/WorldRoadNetwork.asset";
        static void Need(bool ok,string why){if(!ok)throw new InvalidOperationException(why);}
        public static void InspectSavedAdminSeam()=>InspectSavedAdminSeam(true);
        static void InspectSavedAdminSeam(bool exitBatch)
        {
            try
            {
                EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.WorldMapScenePath);
                var appearances=Object.FindFirstObjectByType<RoaUnityGlobalMapScene>().GetComponentsInChildren<RoaWorldMapSectorAppearance>(true);
                var owner=appearances.Single(a=>a.name=="z_15_02_LocalAppearance");var neighbour=appearances.Single(a=>a.name=="z_14_02_LocalAppearance");
                var input=JObject.Parse(File.ReadAllText(Work+"/overview-road-profiles.json"));
                var p=JsonUtility.FromJson<RoaSectorSurface.Profile>(((JArray)input["profiles"]).OfType<JObject>().Single(v=>v.Value<string>("zoneId")=="z_15_02").ToString());
                var route=p.roads.Single(r=>r.id=="zero_admin_access_1");var start=new Vector2(route.b.x,route.b.z);var end=new Vector2(route.a.x,route.a.z);var direction=(end-start).normalized;var normal=new Vector2(-direction.y,direction.x);var report=new JArray();
                RoaMeshSurfaceHeight Sampler(MeshFilter f,Transform root)=>new RoaMeshSurfaceHeight(f.sharedMesh.vertices.Select(v=>root.InverseTransformPoint(f.transform.TransformPoint(v))).ToArray(),f.sharedMesh.triangles);
                foreach(bool mobile in new[]{false,true})
                {
                    var detail=mobile?owner.MobileDetail:owner.DesktopDetail;var other=mobile?neighbour.MobileDetail:neighbour.DesktopDetail;
                    var ground=Sampler(detail.GetComponentsInChildren<MeshFilter>(true).Single(f=>f.name.StartsWith("WorldSectorGround_",StringComparison.Ordinal)),owner.transform);
                    var roads=detail.GetComponentsInChildren<MeshFilter>(true).Where(f=>f.name.StartsWith("WorldSectorRoads_",StringComparison.Ordinal)).Select(f=>Sampler(f,owner.transform)).ToArray();
                    var otherGround=Sampler(other.GetComponentsInChildren<MeshFilter>(true).Single(f=>f.name.StartsWith("WorldSectorGround_",StringComparison.Ordinal)),neighbour.transform);
                    var otherRoad=other.GetComponentsInChildren<MeshFilter>(true).Where(f=>f.name.StartsWith("WorldSectorRoads_",StringComparison.Ordinal)).Select(f=>Sampler(f,neighbour.transform)).ToArray();
                    int samples=0,missing=0,buried=0;float min=float.PositiveInfinity,max=float.NegativeInfinity;var failures=new JArray();
                    for(float distance=0;distance<=Vector2.Distance(start,end);distance+=distance<12?.1f:.5f)for(float across=-route.halfWidth+.025f;across<=route.halfWidth-.025f;across+=.1f)
                    {
                        Vector2 at=start+direction*distance+normal*across;if(at.x< -p.width/2||at.x>p.width/2||at.y< -p.depth/2||at.y>p.depth/2)continue;samples++;
                        Need(ground.TryHeight(at.x,at.y,out float gh),"Missing saved overview ground");var hits=roads.Select(s=>s.TryHeight(at.x,at.y,out float h)?h:float.NegativeInfinity).ToArray();float rh=hits.Max();
                        if(float.IsNegativeInfinity(rh)){missing++;if(failures.Count<20)failures.Add(new JObject{["x"]=at.x,["z"]=at.y,["missingRoad"]=true});continue;}
                        float delta=rh-gh;min=Mathf.Min(min,delta);max=Mathf.Max(max,delta);if(delta<0){buried++;if(failures.Count<20)failures.Add(new JObject{["x"]=at.x,["z"]=at.y,["roadMinusGround"]=delta});}
                    }
                    var seams=new JArray();foreach(float across in new[]{-3f,0,3f})
                    {
                        var at=new Vector2(-160,start.y)+Vector2.up*across;Need(ground.TryHeight(at.x,at.y,out float h),"Missing admin boundary ground");
                        var world=owner.transform.TransformPoint(new Vector3(at.x,h,at.y));var local=neighbour.transform.InverseTransformPoint(world);
                        bool supported=otherGround.TryHeight(local.x,local.z,out float oh);var roadHeights=otherRoad.Select(s=>s.TryHeight(local.x,local.z,out float height)?(float?)height:null).Where(v=>v.HasValue).Select(v=>v.Value).ToArray();
                        seams.Add(new JObject{["at"]=new JArray(at.x,at.y),["neighbourAt"]=new JArray(local.x,local.z),["neighbourSupported"]=supported,["groundGapMetres"]=supported?(JToken)((neighbour.transform.TransformPoint(new Vector3(local.x,oh,local.z)).y-world.y)*160):JValue.CreateNull(),["neighbourRoadPresent"]=roadHeights.Length>0});
                    }
                    report.Add(new JObject{["mobile"]=mobile,["samples"]=samples,["missingRoadSamples"]=missing,["buriedRoadSamples"]=buried,["minimumRoadAboveGround"]=min,["maximumRoadAboveGround"]=max,["examples"]=failures,["boundary"]=seams});
                }
                File.WriteAllText(Work+"/admin-saved-road-coverage.json",report.ToString(Newtonsoft.Json.Formatting.Indented));Debug.Log("[ADMIN SAVED ROAD] "+report.ToString(Newtonsoft.Json.Formatting.None));if(exitBatch&&Application.isBatchMode)EditorApplication.Exit(0);
            }
            catch(Exception e){Debug.LogException(e);if(exitBatch&&Application.isBatchMode)EditorApplication.Exit(1);else throw;}
        }
        static void BoundaryFixture()
        {
            var ground=new Mesh{vertices=new[]{new Vector3(-10,0,-10),new Vector3(-10,0,10),new Vector3(10,0,-10),new Vector3(10,0,10)},triangles=new[]{0,1,2,2,1,3}};
            foreach(bool reverse in new[]{false,true})foreach(float side in new[]{-1f,1f})
            {
                var end=new RoaSectorSurface.Point{x=side*10,z=0};var inside=new RoaSectorSurface.Point{x=-side*8,z=6};
                var p=new RoaSectorSurface.Profile{zoneId="seamFixture",width=20,depth=20,gain=160,roads=new[]{new RoaSectorSurface.Route{id="seam",type="track",halfWidth=2,a=reverse?end:inside,b=reverse?inside:end}}};
                var mesh=RoaWorldSurfaceRoads.Build(p,ground);var sample=new RoaMeshSurfaceHeight(mesh);
                foreach(float across in new[]{-1.9f,0,1.9f})Need(sample.TryHeight(side*10,across,out float h)&&Mathf.Abs(h-.035f)<.0001f,"Oblique paired/reversed cap has a boundary gap");
                Need(!sample.TryHeight(side*10.1f,0,out _),"Boundary cap escaped saved earth");Object.DestroyImmediate(mesh);
            }
            foreach(var e in new[]{new Vector2(-10,0),new Vector2(-10,-10)})
            {
                var at=e.y==0?new Vector2(-9.9f,-8):new Vector2(-2,-1);var d=(e-at).normalized;
                var p=new RoaSectorSurface.Profile{zoneId="grazingFixture",width=20,depth=20,gain=160,roads=new[]{new RoaSectorSurface.Route{type="track",halfWidth=2,a=new RoaSectorSurface.Point{x=at.x,z=at.y},b=new RoaSectorSurface.Point{x=e.x,z=e.y}}}};
                var mesh=RoaWorldSurfaceRoads.BuildBoundaryCaps(p,ground);if(e.y==0)Need(mesh.vertexCount>0,"Empty grazing cap");
                foreach(var v in mesh.vertices)Need(v.x>=-10.00001f&&v.x<=10.00001f&&v.z>=-10.00001f&&v.z<=10.00001f&&Vector2.Dot(new Vector2(v.x,v.z)-e,d)<=2.00001f,"Grazing/corner cap has an excessive extension");Object.DestroyImmediate(mesh);
            }
            Object.DestroyImmediate(ground);
        }
        public static void RunBoundaryCaps()
        {
            try
            {
                Need(!EditorApplication.isPlaying,"Exit Play before road end caps");BoundaryFixture();
                var input=JObject.Parse(File.ReadAllText(Work+"/overview-road-profiles.json"));var profiles=((JArray)input["profiles"]).OfType<JObject>().Select(p=>JsonUtility.FromJson<RoaSectorSurface.Profile>(p.ToString())).ToDictionary(p=>p.zoneId);
                var scene=EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.WorldMapScenePath);var map=Object.FindFirstObjectByType<RoaUnityGlobalMapScene>();var appearances=map.GetComponentsInChildren<RoaWorldMapSectorAppearance>(true);Need(appearances.Length==197,"Incomplete saved world");
                const string asset="Assets/Art/Kromka/WorldRoadBoundaryCaps.asset";var bundle=AssetDatabase.LoadAssetAtPath<Mesh>(asset);if(bundle==null){bundle=new Mesh{name="WorldRoadBoundaryCaps"};AssetDatabase.CreateAsset(bundle,asset);}int part=AssetDatabase.LoadAllAssetsAtPath(asset).Length,sectors=0,triangles=0;
                var material=AssetDatabase.LoadAllAssetsAtPath("Assets/Art/Kromka/WorldSectorSurfaces.asset").OfType<Material>().Single(m=>m.name.StartsWith("WorldSectorDirtRoad_",StringComparison.Ordinal));
                foreach(var appearance in appearances)
                {
                    string id=appearance.name.Replace("_LocalAppearance",string.Empty);if(new[]{"z_09_13","z_10_13","z_10_14"}.Contains(id))continue;var p=profiles[id];
                    foreach(var old in appearance.GetComponentsInChildren<MeshFilter>(true).Where(f=>f.name.StartsWith("WorldSectorRoads_BoundaryCaps_",StringComparison.Ordinal)).ToArray())Object.DestroyImmediate(old.gameObject);
                    foreach(var detail in new[]{appearance.DesktopDetail,appearance.MobileDetail})Add(detail.transform,detail.GetComponentsInChildren<MeshFilter>(true).Single(f=>f.name.StartsWith("WorldSectorGround_",StringComparison.Ordinal)).sharedMesh);
                    foreach(var cover in appearance.SurfaceCovers??Array.Empty<Mesh>())Add(appearance.transform,cover);sectors++;
                    void Add(Transform parent,Mesh ground)
                    {
                        var mesh=RoaWorldSurfaceRoads.BuildBoundaryCaps(p,ground);if(mesh.triangles.Length==0){Object.DestroyImmediate(mesh);return;}triangles+=mesh.triangles.Length/3;mesh.name="WorldSectorRoads_BoundaryCaps_"+id+"_"+(++part);AssetDatabase.AddObjectToAsset(mesh,bundle);
                        var go=new GameObject(mesh.name);go.layer=RoaWorldMap3D.MapLayer;go.transform.SetParent(parent,false);go.AddComponent<MeshFilter>().sharedMesh=mesh;var renderer=go.AddComponent<MeshRenderer>();renderer.sharedMaterial=material;renderer.shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.Off;
                    }
                }
                AssetDatabase.SaveAssets();EditorSceneManager.MarkSceneDirty(scene);EditorSceneManager.SaveScene(scene);EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.WorldMapScenePath);RoaWorldMapSceneSplitBaker.BakeSavedScenes();
                File.WriteAllText(Work+"/road-boundary-caps-report.json",new JObject{["fixturePassed"]=true,["sectors"]=sectors,["addedTriangles"]=triangles,["nativeEarthAndExistingRoadsRetained"]=true,["savedAndReloaded"]=true}.ToString());
                InspectSavedAdminSeam(false);Debug.Log("[ROAD BOUNDARY CAPS] PASS "+sectors+" cells");RoaWorldSurfaceVisualProbe.Run();
            }
            catch(Exception e){Debug.LogException(e);if(Application.isBatchMode)EditorApplication.Exit(1);else throw;}
        }
        static void Fixture()
        {
            var ground=new Mesh{vertices=new[]{new Vector3(-10,0,-10),new Vector3(-10,0,10),new Vector3(10,0,-10),new Vector3(10,0,10)},triangles=new[]{0,1,2,2,1,3}};
            var points=new[]{new RoaSectorSurface.Point{x=-8,z=0},new RoaSectorSurface.Point{x=0,z=0},new RoaSectorSurface.Point{x=0,z=8}};
            var route=new RoaSectorSurface.Route{id="bend",type="track",halfWidth=2,points=points,a=points[0],b=points[2]};
            var p=new RoaSectorSurface.Profile{zoneId="fixture",width=20,depth=20,gain=160,roads=new[]{route}};
            Mesh first=RoaWorldSurfaceRoads.Build(p,ground);p.roads=new[]{route,route};Mesh duplicate=RoaWorldSurfaceRoads.Build(p,ground);
            Need(first.triangles.Length==duplicate.triangles.Length,"Duplicate routes still emit duplicate road triangles");
            Need(new RoaMeshSurfaceHeight(first).TryHeight(.8f,-.8f,out _),"Outside of a road bend contains a wedge gap");
            Need(!new RoaMeshSurfaceHeight(first).TryHeight(3,-3,out _),"Road bevel escapes its corner");
            Object.DestroyImmediate(first);Object.DestroyImmediate(duplicate);Object.DestroyImmediate(ground);
        }
        public static void Run()
        {
            try
            {
                Need(!EditorApplication.isPlaying,"Exit Play before road ribbon publication");Fixture();
                var input=JObject.Parse(File.ReadAllText(Work+"/overview-road-profiles.json"));
                var profiles=((JArray)input["profiles"]).OfType<JObject>().Select(p=>JsonUtility.FromJson<RoaSectorSurface.Profile>(p.ToString(Newtonsoft.Json.Formatting.None))).ToDictionary(p=>p.zoneId);
                Need(profiles.Count==197,"Incomplete overview road input");
                var scene=EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.WorldMapScenePath);var map=Object.FindFirstObjectByType<RoaUnityGlobalMapScene>();
                var appearances=map.GetComponentsInChildren<RoaWorldMapSectorAppearance>(true);Need(appearances.Length==197,"Incomplete saved overview");
                var material=AssetDatabase.LoadAllAssetsAtPath("Assets/Art/Kromka/WorldSectorSurfaces.asset").OfType<Material>().Single(m=>m.name.StartsWith("WorldSectorDirtRoad_",StringComparison.Ordinal));
                var bundle=AssetDatabase.LoadAssetAtPath<Mesh>(Asset);if(bundle==null){bundle=new Mesh{name="WorldRoadNetworkAssets"};AssetDatabase.CreateAsset(bundle,Asset);}int part=AssetDatabase.LoadAllAssetsAtPath(Asset).Length,count=0;var rows=new JArray();
                foreach(var appearance in appearances.OrderBy(a=>a.name,StringComparer.Ordinal))
                {
                    string id=appearance.name.Replace("_LocalAppearance",string.Empty);var p=profiles[id];
                    // These three already carry the verified exact dam-cap cut.
                    if(new[]{"z_09_13","z_10_13","z_10_14"}.Contains(id)||(id=="z_10_10"&&Environment.GetEnvironmentVariable("ROA_WORLD_ROAD_SKIP_GOLDEN")=="1"))continue;
                    int triangles=0;
                    foreach(var detail in new[]{appearance.DesktopDetail,appearance.MobileDetail})
                    {
                        var ground=detail.GetComponentsInChildren<MeshFilter>(true).Single(f=>f.name.StartsWith("WorldSectorGround_",StringComparison.Ordinal));
                        foreach(var old in detail.GetComponentsInChildren<MeshFilter>(true).Where(f=>f.name.StartsWith("WorldSectorRoads_",StringComparison.Ordinal)).ToArray())Object.DestroyImmediate(old.gameObject);
                        Add(detail.transform,ground.sharedMesh);
                    }
                    foreach(var old in appearance.GetComponentsInChildren<MeshRenderer>(true).Where(r=>r.transform.parent==appearance.transform&&r.sharedMaterial==material).ToArray())Object.DestroyImmediate(old.gameObject);
                    foreach(var cover in appearance.SurfaceCovers??Array.Empty<Mesh>())Add(appearance.transform,cover);
                    rows.Add(new JObject{["zoneId"]=id,["roadTriangles"]=triangles,["groundAndArchitectureRetained"]=true});count++;
                    void Add(Transform parent,Mesh ground)
                    {
                        Mesh mesh=RoaWorldSurfaceRoads.Build(p,ground);triangles+=mesh.triangles.Length/3;if(mesh.triangles.Length==0){Object.DestroyImmediate(mesh);return;}
                        mesh.name+="_"+(++part);AssetDatabase.AddObjectToAsset(mesh,bundle);var go=new GameObject(mesh.name);go.layer=RoaWorldMap3D.MapLayer;go.transform.SetParent(parent,false);go.AddComponent<MeshFilter>().sharedMesh=mesh;var renderer=go.AddComponent<MeshRenderer>();renderer.sharedMaterial=material;renderer.shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.Off;
                    }
                }
                AssetDatabase.SaveAssets();EditorSceneManager.MarkSceneDirty(scene);EditorSceneManager.SaveScene(scene);EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.WorldMapScenePath);
                Need(Object.FindFirstObjectByType<RoaUnityGlobalMapScene>().GetComponentsInChildren<RoaWorldMapSectorAppearance>(true).Length==197,"Saved appearance roots lost");
                RoaWorldMapSceneSplitBaker.BakeSavedScenes();
                File.WriteAllText(Work+"/overview-road-render-report.json",new JObject{["rebuiltSectors"]=count,["preservedDamClippedSectors"]=3,["bevelAndDuplicateFixturePassed"]=true,["savedAndReloaded"]=true,["rows"]=rows}.ToString(Newtonsoft.Json.Formatting.Indented));
                Debug.Log("[WORLD ROAD RIBBONS] PASS "+count+" saved road-only sectors; earth and buildings retained");if(Application.isBatchMode)EditorApplication.Exit(0);
            }
            catch(Exception e){Debug.LogException(e);if(Application.isBatchMode)EditorApplication.Exit(1);else throw;}
        }
    }
}
#endif
