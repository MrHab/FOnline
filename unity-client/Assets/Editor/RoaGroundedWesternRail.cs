#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Reflection;
using Kromka;
using Kromka.EditorTools;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using RealmOfAshes.Game;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    [InitializeOnLoad]
    public static class RoaGroundedWesternRail
    {
        const string Work = "D:/FOnline-work-runtime/grounded-rail";
        static RoaGroundedWesternRail() { if (!AssetDatabase.IsAssetImportWorkerProcess()) EditorApplication.update += Poll; }
        static void Poll()
        {
            string file = "Library/GroundedWesternRail.request";
            if (EditorApplication.isCompiling || EditorApplication.isUpdating || !File.Exists(file)) return;
            string action = File.ReadAllText(file).Trim(); File.Delete(file);
            try { if (action == "export") Export(); else if (action == "bake") Bake(); else if (action == "review") Review(); else if(action=="props") Props(); else if(action=="photos") Photos(); else throw new InvalidOperationException("Unknown rail action"); }
            catch (Exception error) { File.WriteAllText(Work + "/error.txt", error.ToString()); Debug.LogException(error); }
        }
        static string[] Ids() => ((JArray)JObject.Parse(File.ReadAllText(Work + "/selection.json"))["zoneIds"]).Values<string>().ToArray();
        static void Idle()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode) throw new InvalidOperationException("Exit Play first");
            for (int i=0;i<UnityEngine.SceneManagement.SceneManager.sceneCount;i++)
                if (UnityEngine.SceneManagement.SceneManager.GetSceneAt(i).isDirty) throw new InvalidOperationException("Unsaved open scene");
        }
        static void Clear()
        {
            RoaSectorSurface.ReloadAuthoredCatalog();
            foreach (string name in new[] {"WaterIndexes","RailIndexes","BoundaryNeighbours"})
                (typeof(RoaSectorSurface).GetField(name,BindingFlags.Static|BindingFlags.NonPublic)?.GetValue(null) as System.Collections.IDictionary)?.Clear();
            EditorUtility.UnloadUnusedAssetsImmediate(); GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
        }
        static void Bind(Dictionary<string,RoaSectorSurface.Profile> profiles) => typeof(RoaSectorSurface).GetField("_profiles",BindingFlags.NonPublic|BindingFlags.Static).SetValue(null,profiles);
        static HashSet<string> Closure(IEnumerable<RoaSectorSurface.Profile> headers)
        {
            var selected = new HashSet<string>(Ids()); var targets=headers.Where(p=>selected.Contains(p.zoneId)).ToArray();
            return new HashSet<string>(headers.Where(p=>targets.Any(t=>Mathf.Abs(t.mapMinX-p.mapMinX)<=t.mapSpan&&Mathf.Abs(t.mapMinY-p.mapMinY)<=t.mapSpan)).Select(p=>p.locationId));
        }
        static void LoadSaved()
        {
            Clear(); RoaRuntimeSectorCatalogBuild.PreparePlayCatalog();
            var catalog=new RoaRuntimeSectorCatalog(); var closure=Closure(catalog.Headers);
            Bind(catalog.Headers.ToDictionary(p=>p.locationId,p=>closure.Contains(p.locationId)?catalog.Find(p.locationId):p));
        }
        static void Export()
        {
            Idle(); Clear();
            string[] names={"ROA_GROUND_LATTICE_INPUT","ROA_SURFACE_PREVIEW_INPUT","ROA_GROUND_LATTICE_OUT"}; var old=names.Select(Environment.GetEnvironmentVariable).ToArray();
            try
            {
                string source=File.ReadAllText(Work+"/lattice-request.json");
                var headers=RoaSectorProfileSplit.Documents(source).Select(d=>JsonUtility.FromJson<RoaSectorSurface.Profile>(RoaSectorProfileSplit.Header(d).ToString(Newtonsoft.Json.Formatting.None))).ToArray();
                var closure=Closure(headers); var profiles=new Dictionary<string,RoaSectorSurface.Profile>();
                foreach(string document in RoaSectorProfileSplit.Documents(source))
                {
                    string id=RoaSectorProfileSplit.Header(document).Value<string>("locationId");
                    if(closure.Contains(id))profiles.Add(id,RoaFiniteRoadFormation.DecodeCatalog("{\"profiles\":["+document+"]}").Single());
                }
                Bind(profiles); source=null; GC.Collect();
                Environment.SetEnvironmentVariable(names[0],Work+"/lattice-request.json"); Environment.SetEnvironmentVariable(names[1],Work+"/lattice-request.json"); Environment.SetEnvironmentVariable(names[2],Work+"/lattice-export.json");
                RoaSectorGroundLatticeExport.Run();
            }
            finally {for(int i=0;i<names.Length;i++)Environment.SetEnvironmentVariable(names[i],old[i]); Clear();}
        }
        static void Backup(string relative)
        {
            string target=Work+"/backup/"+relative; Directory.CreateDirectory(Path.GetDirectoryName(target));
            if(!File.Exists(target))File.Copy(relative,target);
        }
        static void Bake()
        {
            Idle(); var setup=EditorSceneManager.GetSceneManagerSetup();
            string[] names={"ROA_SECTOR_IDS","ROA_WORLD_SECTOR_IDS","ROA_REQUIRE_SAVED_SURFACES"};var old=names.Select(Environment.GetEnvironmentVariable).ToArray();
            try
            {
                foreach(string id in Ids()) {Backup(KromkaLocationSceneCatalog.ScenePath(id));Backup("Assets/Art/Kromka/SectorSurfaces/"+id+".asset");}
                Backup(KromkaLocationSceneCatalog.WorldMapScenePath);Backup("Assets/Art/Kromka/WorldSectorSurfaces.asset");
                LoadSaved();Environment.SetEnvironmentVariable(names[0],string.Join(",",Ids()));Environment.SetEnvironmentVariable(names[1],string.Join(",",Ids()));Environment.SetEnvironmentVariable(names[2],"1");
                RoaSectorSurfaceBaker.Run(false);VerifySavedRailGeometry();GC.Collect();GC.WaitForPendingFinalizers();GC.Collect();RoaWorldSurfaceBaker.Run(false);
                File.WriteAllText(Work+"/bake.json",new JObject{["status"]="PASS",["zones"]=new JArray(Ids())}.ToString());
            }
            finally {for(int i=0;i<names.Length;i++)Environment.SetEnvironmentVariable(names[i],old[i]);EditorSceneManager.RestoreSceneManagerSetup(setup);}
        }
        static void VerifySavedRailGeometry()
        {
            foreach(string id in Ids())
            {
                var p=RoaSectorSurface.AllProfiles.Single(p=>p.zoneId==id);EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.ScenePath(p.locationId));var local=Object.FindFirstObjectByType<RoaUnityLocationScene>();
                bool current=(bool)typeof(RoaWorldSurfaceBaker).GetMethod("SavedGeometryMatchesCurrent",BindingFlags.NonPublic|BindingFlags.Static).Invoke(null,new object[]{p,local.GroundRenderer});
                if(!current)throw new InvalidOperationException("Saved ground differs from current native railway profile: "+id);
                var roots=local.GetComponentsInChildren<RoaDamRoadRailProjection>(true).Select(r=>r.name).ToArray();
                foreach(var r in p.railInfrastructure.Where(r=>!r.foreign&&r.id.Contains("_ore_grounded_west_")))
                    if(!roots.Any(name=>name.StartsWith("SectorFreightRail_"+r.id+"_part_",StringComparison.Ordinal)))throw new InvalidOperationException("Saved railway geometry missing: "+r.id);
                if(roots.Any(name=>System.Text.RegularExpressions.Regex.IsMatch(name,"_ore_freight_rail_[1-5]_part_")))throw new InvalidOperationException("Old western viaduct remains: "+id);
            }
        }
        static void Review()
        {
            Idle();var setup=EditorSceneManager.GetSceneManagerSetup();
            string[] names={"ROA_SECTOR_IDS","ROA_WALK_REPORT","ROA_WALK_RAIL_ONLY","ROA_INTERACTION_PATHS","ROA_INTERACTION_REPORT"};var old=names.Select(Environment.GetEnvironmentVariable).ToArray();
            try
            {
                LoadSaved();Environment.SetEnvironmentVariable(names[0],string.Join(",",Ids()));Environment.SetEnvironmentVariable(names[1],Work+"/walk-roads.json");Environment.SetEnvironmentVariable(names[2],null);
                RoaSectorWalkProbe.RunForAcceptance(); Environment.SetEnvironmentVariable(names[1],Work+"/walk-rail.json");Environment.SetEnvironmentVariable(names[2],"1");RoaSectorWalkProbe.RunForAcceptance();
                string catalog=Path.GetFullPath(Application.dataPath+"/../../data/kromka/sector-surfaces.json");
                var version=(string)typeof(RoaSectorInteractionProbe).GetMethod("ReadCatalogueSourceHash",BindingFlags.NonPublic|BindingFlags.Static).Invoke(null,new object[]{catalog});
                var paths=new JObject{["sourceHash"]=version,["rows"]=JObject.Parse(File.ReadAllText(Work+"/prop-repair-proof.json"))["interactionPaths"]};File.WriteAllText(Work+"/interaction-paths.json",paths.ToString());
                Environment.SetEnvironmentVariable(names[3],Work+"/interaction-paths.json");Environment.SetEnvironmentVariable(names[4],Work+"/interaction.json");RoaSectorInteractionProbe.RunForAcceptance();
                File.WriteAllText(Work+"/review.json","{\"status\":\"PASS\",\"roadAndRailWalking\":true,\"resourceRoundTrip\":true}");
            }
            finally {for(int i=0;i<names.Length;i++)Environment.SetEnvironmentVariable(names[i],old[i]);EditorSceneManager.RestoreSceneManagerSetup(setup);}
        }
        static void Props()
        {
            Idle();var setup=EditorSceneManager.GetSceneManagerSetup();
            string[] names={"ROA_SECTOR_IDS","ROA_WORLD_SECTOR_IDS","ROA_REQUIRE_SAVED_SURFACES"};var old=names.Select(Environment.GetEnvironmentVariable).ToArray();
            try
            {
                LoadSaved();var rows=(JArray)JObject.Parse(File.ReadAllText(Work+"/plan.json"))["propRepair"]["rows"];
                string selected=string.Join(",",rows.Select(r=>(string)r["zoneId"]));
                Environment.SetEnvironmentVariable(names[0],selected);Environment.SetEnvironmentVariable(names[1],selected);Environment.SetEnvironmentVariable(names[2],"1");
                RoaSectorSurfaceBaker.Run(false);RoaWorldSurfaceBaker.Run(false);File.WriteAllText(Work+"/props.json","{\"status\":\"PASS\"}");
            }
            finally{for(int i=0;i<names.Length;i++)Environment.SetEnvironmentVariable(names[i],old[i]);EditorSceneManager.RestoreSceneManagerSetup(setup);}
        }
        static void Photos()
        {
            Idle();var setup=EditorSceneManager.GetSceneManagerSetup();
            try
            {
                LoadSaved();
                foreach(string id in new[]{"z_02_11","z_04_11","z_04_12"})
                {
                    var p=RoaSectorSurface.AllProfiles.Single(p=>p.zoneId==id);EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.ScenePath(id));var local=Object.FindFirstObjectByType<RoaUnityLocationScene>();
                    var painter=new GameObject("Gameplay terrain review").AddComponent<RoaLocalTerrain>();
                    painter.InitializeAuthoredSurface(Newtonsoft.Json.JsonConvert.DeserializeObject<LocationDefinition>(File.ReadAllText(Path.GetFullPath(Application.dataPath+"/../../data/zones/authored/"+id+".json"))),null,local.GroundRenderer);
                    var lights=Object.FindObjectsByType<Light>(FindObjectsInactive.Include,FindObjectsSortMode.None).Select(l=>(light:l,enabled:l.enabled)).ToArray();foreach(var entry in lights)entry.light.enabled=false;
                    var daylight=new GameObject("Rail review daylight").AddComponent<Light>();daylight.type=LightType.Directional;daylight.intensity=.85f;daylight.transform.rotation=Quaternion.Euler(48,-35,0);
                    var mode=RenderSettings.ambientMode;var ambient=RenderSettings.ambientLight;var probe=RenderSettings.ambientProbe;bool fog=RenderSettings.fog;
                    try
                    {
                        RenderSettings.fog=false;RenderSettings.ambientMode=UnityEngine.Rendering.AmbientMode.Flat;RenderSettings.ambientLight=new Color(.22f,.24f,.26f);var sh=new UnityEngine.Rendering.SphericalHarmonicsL2();sh.AddAmbientLight(RenderSettings.ambientLight);RenderSettings.ambientProbe=sh;
                        var route=p.railInfrastructure.First(r=>!r.foreign&&r.id.Contains("_ore_grounded_west_"));
                        var track=local.GetComponentsInChildren<RoaDamRoadRailProjection>(true).First(r=>r.name.StartsWith("SectorFreightRail_"+route.id+"_part_",StringComparison.Ordinal));var renderers=track.GetComponentsInChildren<MeshRenderer>(true);Bounds bounds=renderers.First().bounds;foreach(var r in renderers)bounds.Encapsulate(r.bounds);var focus=bounds.center;float size=Mathf.Clamp(Mathf.Max(bounds.size.x,bounds.size.z)*.55f,25,75);
                        var owner=new GameObject("Rail native review camera");var camera=owner.AddComponent<Camera>();camera.enabled=false;camera.orthographic=true;camera.orthographicSize=size;camera.nearClipPlane=.01f;camera.farClipPlane=1500;camera.transform.position=focus+new Vector3(size,size*1.85f,-size*1.6f);camera.transform.LookAt(focus);
                        foreach(bool mobile in new[]{false,true})KromkaSceneShot.Capture(camera,Work+"/after-local-"+id+"-"+(mobile?"mobile":"desktop")+".png",mobile?844:1280,mobile?390:720);
                        Object.DestroyImmediate(owner);
                    }
                    finally{foreach(var entry in lights)if(entry.light!=null)entry.light.enabled=entry.enabled;RenderSettings.fog=fog;RenderSettings.ambientMode=mode;RenderSettings.ambientLight=ambient;RenderSettings.ambientProbe=probe;}
                }
                CaptureGlobal();File.WriteAllText(Work+"/photos.json","{\"status\":\"PASS\"}");
            }
            finally{EditorSceneManager.RestoreSceneManagerSetup(setup);}
        }
        static void CaptureGlobal()
        {
            EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.WorldMapScenePath);
            var selected=new HashSet<string>(Ids());var appearances=Object.FindFirstObjectByType<RoaUnityGlobalMapScene>().GetComponentsInChildren<RoaWorldMapSectorAppearance>(true).Where(a=>selected.Contains(a.name.Replace("_LocalAppearance",""))).ToArray();
            var renderers=appearances.SelectMany(a=>a.GetComponentsInChildren<MeshRenderer>(true)).Where(r=>r.name.StartsWith("WorldSectorGround_")).ToArray();Bounds bounds=renderers.First().bounds;foreach(var renderer in renderers)bounds.Encapsulate(renderer.bounds);
            var owner=new GameObject("Grounded rail review camera");var camera=owner.AddComponent<Camera>();camera.enabled=false;camera.orthographic=true;camera.orthographicSize=Mathf.Max(bounds.size.z*.62f,bounds.size.x*.36f);camera.nearClipPlane=.001f;camera.farClipPlane=3000;camera.cullingMask=1<<RealmOfAshes.Game.RoaWorldMap3D.MapLayer;
            camera.transform.position=bounds.center+new Vector3(0,50,-15);camera.transform.LookAt(bounds.center);
            try {foreach(bool mobile in new[]{false,true}){foreach(var a in appearances)a.SetMobile(mobile);KromkaSceneShot.Capture(camera,Work+"/after-world-"+(mobile?"mobile":"desktop")+".png",mobile?844:1280,mobile?390:720);}}
            finally {Object.DestroyImmediate(owner);}
        }
    }
}
#endif
