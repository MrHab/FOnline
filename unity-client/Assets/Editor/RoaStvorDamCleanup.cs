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
using UnityEngine.SceneManagement;
using Object=UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Bounded rebuild and saved-scene acceptance for the reservoir cleanup.</summary>
    public static class RoaStvorDamCleanup
    {
        static readonly string[] Zones={"z_09_13","z_10_13","z_10_14"};
        static readonly string[] Removed={"shandor_service_bridge","cascade_inspection_bridge","stvor_shandor_crest_service_deck"};
        static string Output=>Path.GetFullPath(Path.Combine(Application.dataPath,"../Library/StvorDamCleanup"));

        [MenuItem("Realm of Ashes/Stvor/Export reservoir ground lattices")]
        public static void ExportGround()
        {
            if(EditorApplication.isPlaying)throw new InvalidOperationException("Exit Play before ground export");
            RoaFiniteRoadFormationFixture.VerifyCatalogReader();
            string directory="D:/FOnline-work-runtime/dam-cleanup-oct24";
            string[] names={"ROA_GROUND_LATTICE_INPUT","ROA_GROUND_LATTICE_OUT","ROA_SURFACE_PREVIEW_INPUT"};
            string[] old=names.Select(Environment.GetEnvironmentVariable).ToArray();
            try
            {
                Environment.SetEnvironmentVariable(names[0],directory+"/ground-request.json");
                Environment.SetEnvironmentVariable(names[1],directory+"/ground-export.json");
                Environment.SetEnvironmentVariable(names[2],directory+"/ground-request.json");
                RoaSectorSurface.ReloadAuthoredCatalog();
                RoaSectorGroundLatticeExport.Run();
            }
            finally
            {
                for(int i=0;i<names.Length;i++)Environment.SetEnvironmentVariable(names[i],old[i]);
                RoaSectorSurface.ReloadAuthoredCatalog();
            }
        }

        [MenuItem("Realm of Ashes/Stvor/Rebuild reservoir cleanup")]
        public static void Rebuild()
        {
            if(EditorApplication.isPlaying)throw new InvalidOperationException("Exit Play before rebuilding the reservoir");
            for(int i=0;i<SceneManager.sceneCount;i++)if(SceneManager.GetSceneAt(i).isDirty)
                throw new InvalidOperationException("Save user scene changes before rebuilding the reservoir");
            var setup=EditorSceneManager.GetSceneManagerSetup();
            string local=Environment.GetEnvironmentVariable("ROA_SECTOR_IDS"),world=Environment.GetEnvironmentVariable("ROA_WORLD_SECTOR_IDS");
            try
            {
                Directory.CreateDirectory(Output);
                RoaSectorSurface.ReloadAuthoredCatalog();
                string selected=Environment.GetEnvironmentVariable("ROA_STVOR_REMAINING_IDS");
                string[] remaining=string.IsNullOrEmpty(selected)?Zones:selected.Split(',');
                Require(remaining.Length>0&&remaining.All(Zones.Contains),"Invalid reservoir resume selection");
                RoaStvorResourceContactPrep.Apply(remaining);
                Environment.SetEnvironmentVariable("ROA_SECTOR_IDS",string.Join(",",remaining));
                Environment.SetEnvironmentVariable("ROA_WORLD_SECTOR_IDS",string.Join(",",Zones));
                RoaSectorSurfaceBaker.Run(false);
                RoaWorldSurfaceBaker.Run(false);
                Verify();
                if(Application.isBatchMode)EditorApplication.Exit(0);
            }
            catch(Exception error){Debug.LogException(error);if(Application.isBatchMode)EditorApplication.Exit(1);else throw;}
            finally
            {
                Environment.SetEnvironmentVariable("ROA_SECTOR_IDS",local);
                Environment.SetEnvironmentVariable("ROA_WORLD_SECTOR_IDS",world);
                EditorSceneManager.RestoreSceneManagerSetup(setup);
            }
        }

        [MenuItem("Realm of Ashes/Stvor/Finalize reservoir visual cleanup")]
        public static void FinalizeVisual()
        {
            if(EditorApplication.isPlaying)throw new InvalidOperationException("Exit Play before saving reservoir scenes");
            for(int i=0;i<SceneManager.sceneCount;i++)if(SceneManager.GetSceneAt(i).isDirty)throw new InvalidOperationException("Save user changes first");
            string local=Environment.GetEnvironmentVariable("ROA_SECTOR_IDS"),world=Environment.GetEnvironmentVariable("ROA_WORLD_SECTOR_IDS");
            Environment.SetEnvironmentVariable("ROA_SECTOR_IDS","z_10_13");
            Environment.SetEnvironmentVariable("ROA_WORLD_SECTOR_IDS","z_10_13");
            try{RoaSectorSurface.ReloadAuthoredCatalog();RoaSectorSurfaceBaker.Run(false);RoaWorldSurfaceBaker.Run(false);Verify();if(Application.isBatchMode)EditorApplication.Exit(0);}
            catch(Exception error){Debug.LogException(error);if(Application.isBatchMode)EditorApplication.Exit(1);else throw;}
            finally{Environment.SetEnvironmentVariable("ROA_SECTOR_IDS",local);Environment.SetEnvironmentVariable("ROA_WORLD_SECTOR_IDS",world);}
        }

        [MenuItem("Realm of Ashes/Checks/Reservoir cleanup saved scenes")]
        public static void FinishMapRoads()
        {
            try
            {
                Require(!EditorApplication.isPlaying,"Exit Play before map cleanup");
                var scene=EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.WorldMapScenePath);
                var map=Object.FindFirstObjectByType<RoaUnityGlobalMapScene>();
                var appearances=map.GetComponentsInChildren<RoaWorldMapSectorAppearance>(true);
                var owner=appearances.Single(a=>a.OriginalRenderers?.Length>0);
                var cells=Zones.Select(id=>{var parts=id.Split('_');int x=int.Parse(parts[1]),y=int.Parse(parts[2]);
                    var cell=Rect.MinMaxRect((x*20-190)*.1f,(150-(y+1)*20)*.1f,((x+1)*20-190)*.1f,(150-y*20)*.1f);
                    var appearance=appearances.Single(a=>a.name==id+"_LocalAppearance");Vector3 center=map.transform.InverseTransformPoint(appearance.transform.position);
                    Require(Mathf.Abs(center.x-cell.center.x)<.0001f&&Mathf.Abs(center.z-cell.center.y)<.0001f,"Unexpected sector frame "+id);return cell;}).ToArray();
                var renderer=map.GetComponentsInChildren<MeshRenderer>(true).Single(r=>r.name=="RoadCores_SURFACE_MEP");
                var filter=renderer.GetComponent<MeshFilter>();Mesh old=filter.sharedMesh;
                Require(old!=null&&old.isReadable,"Missing readable legacy road source");
                if(!owner.OriginalRenderers.Contains(renderer))
                {
                    owner.OriginalRenderers=owner.OriginalRenderers.Concat(new[]{renderer}).ToArray();
                    owner.OriginalMeshes=owner.OriginalMeshes.Concat(new[]{old}).ToArray();
                    owner.OriginalEnabled=owner.OriginalEnabled.Concat(new[]{renderer.enabled}).ToArray();
                }
                Mesh clipped=RoaWorldSurfaceMeshClip.Subtract(old,renderer.transform,map.transform,cells);
                const string path="Assets/Art/Kromka/StvorLegacyRoadCores.asset";Mesh saved=AssetDatabase.LoadAssetAtPath<Mesh>(path);
                if(saved==null){clipped.name="StvorLegacyRoadCores";AssetDatabase.CreateAsset(clipped,path);saved=clipped;}
                else {EditorUtility.CopySerialized(clipped,saved);Object.DestroyImmediate(clipped);}
                filter.sharedMesh=saved;renderer.enabled=saved.triangles.Length>0;
                foreach(var appearance in appearances.Where(a=>Zones.Contains(a.name.Replace("_LocalAppearance",""))))
                {
                    string id=appearance.name.Replace("_LocalAppearance","");
                    var cap=AssetDatabase.LoadAllAssetsAtPath("Assets/Art/Kromka/SectorSurfaces/"+id+".asset").OfType<Mesh>()
                        .SingleOrDefault(m=>m.name.StartsWith("StvorDamCrestWalkSurface_",StringComparison.Ordinal));
                    if(cap==null)continue;
                    var footprint=RoaWorldSurfaceMeshClip.WaterFootprints(new[]{(cap,appearance.transform)},appearance.transform);
                    foreach(var mesh in appearance.GetComponentsInChildren<MeshFilter>(true).Select(f=>f.sharedMesh)
                        .Where(m=>m!=null&&m.name.StartsWith("WorldSectorRoads_",StringComparison.Ordinal)).Distinct())
                    {
                        Require(AssetDatabase.GetAssetPath(mesh)=="Assets/Art/Kromka/WorldSectorSurfaces/"+id+".asset","Unexpected road asset owner");
                        Mesh bare=RoaWorldSurfaceMeshClip.SubtractWater(mesh,appearance.transform,appearance.transform,footprint);
                        string name=mesh.name;EditorUtility.CopySerialized(bare,mesh);mesh.name=name;Object.DestroyImmediate(bare);
                    }
                }
                AssetDatabase.SaveAssets();EditorSceneManager.MarkSceneDirty(scene);EditorSceneManager.SaveScene(scene);
                scene=EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.WorldMapScenePath);map=Object.FindFirstObjectByType<RoaUnityGlobalMapScene>();
                renderer=map.GetComponentsInChildren<MeshRenderer>(true).Single(r=>r.name=="RoadCores_SURFACE_MEP");
                saved=renderer.GetComponent<MeshFilter>().sharedMesh;
                Vector3[] vertices=saved.vertices.Select(v=>map.transform.InverseTransformPoint(renderer.transform.TransformPoint(v))).ToArray();int[] indices=saved.triangles;
                for(int i=0;i<indices.Length;i+=3){var center=(vertices[indices[i]]+vertices[indices[i+1]]+vertices[indices[i+2]])/3;
                    Require(!cells.Any(c=>center.x>c.xMin+.00001f&&center.x<c.xMax-.00001f&&center.z>c.yMin+.00001f&&center.z<c.yMax-.00001f),"Legacy road survives inside reservoir cell");}
                appearances=map.GetComponentsInChildren<RoaWorldMapSectorAppearance>(true);
                foreach(bool mobile in new[]{false,true})
                {
                    foreach(var a in appearances)a.SetMobile(mobile);
                    var renderers=appearances.Where(a=>Zones.Contains(a.name.Replace("_LocalAppearance",""))).SelectMany(a=>(mobile?a.MobileDetail:a.DesktopDetail).GetComponentsInChildren<MeshRenderer>(false)).ToArray();
                    Bounds bounds=renderers[0].bounds;foreach(var r in renderers.Skip(1))bounds.Encapsulate(r.bounds);
                    float size=Mathf.Max(bounds.size.z,bounds.size.x*.65f)*.65f;Vector3 focus=bounds.center;
                    Capture(scene,focus+new Vector3(0,size*2,-size*1.5f),focus,size,mobile?"reservoir-mobile.png":"reservoir-desktop.png",mobile?896:1600,mobile?414:900);
                }
                File.WriteAllText(Path.Combine(Output,"legacy-road-result.json"),new JObject{["passed"]=true,["savedReloaded"]=true,["outsideSelectedCellsRetained"]=true,["at"]=DateTime.UtcNow.ToString("O")}.ToString());
                Debug.Log("[STVOR LEGACY ROAD] PASS: selected reservoir cells cut from saved source road; other sectors retained; desktop/mobile renders.");
                if(Application.isBatchMode)EditorApplication.Exit(0);
            }
            catch(Exception error){Debug.LogException(error);if(Application.isBatchMode)EditorApplication.Exit(1);else throw;}
        }

        public static void Verify()
        {
            if(EditorApplication.isPlaying)throw new InvalidOperationException("Exit Play before saved-scene acceptance");
            if(!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("ROA_SURFACE_PREVIEW_INPUT")))
                throw new InvalidOperationException("Saved-scene acceptance requires the published catalogue");
            RoaSectorSurface.ReloadAuthoredCatalog();
            Directory.CreateDirectory(Output);
            var setup=EditorSceneManager.GetSceneManagerSetup();
            try
            {
                foreach(string id in Zones)
                {
                    var p=RoaSectorSurface.Find(id);
                    Require(!p.bridges.Any(b=>Removed.Contains(b.id)),"Retired crossing still in authoritative profile "+id);
                    Require(!p.roads.Any(r=>r.id.StartsWith("stvor_dam_crest_",StringComparison.Ordinal)),"Crest paving remains "+id);
                    var scene=EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.ScenePath(id));
                    var location=Object.FindFirstObjectByType<RoaUnityLocationScene>();
                    Require(location!=null&&location.GroundRenderer!=null,"Missing saved ground "+id);
                    foreach(var transform in location.GetComponentsInChildren<Transform>(true))
                        Require(!Removed.Any(x=>transform.name.Contains(x)),"Retired crossing survived in scene "+transform.name);
                    var ground=location.GroundRenderer.sharedMaterial;
                    Require(AssetDatabase.GetAssetPath(ground.GetTexture("_GroundAlbedo")).EndsWith("/dirt_albedo.jpg",StringComparison.Ordinal),"Shore is not natural earth "+id);
                    var damParts=location.GetComponentsInChildren<MeshRenderer>(true)
                        .Where(r=>r.name=="StvorDamConcreteBody"||r.name=="StvorDamCrestWalkSurface").ToArray();
                    if(id!="z_10_14")Require(damParts.Length==2,"Missing concrete body or cap "+id);
                    foreach(var concrete in damParts)
                    {
                        Require(concrete.GetComponent<MeshCollider>()?.sharedMesh!=null,"Dam lost physical support");
                        Require(AssetDatabase.GetAssetPath(concrete.sharedMaterial.GetTexture("_BaseMap")).EndsWith("/concrete_wall_009_diff_2k.jpg",StringComparison.Ordinal),"Old dam atlas survives");
                    }
                    if(id=="z_10_14")
                    {
                        string repository=Path.GetFullPath(Path.Combine(Application.dataPath,"../.."));
                        var lair=((JArray)JObject.Parse(File.ReadAllText(Path.Combine(repository,"data/kromka/open-world-alife.json")))["lairAnchors"])
                            .OfType<JObject>().Single(a=>a.Value<string>("id")=="lair_z_10_14_0");
                        float x=lair.Value<float>("x"),z=lair.Value<float>("z");
                        var mesh=new RoaMeshSurfaceHeight(location.GroundRenderer.GetComponent<MeshFilter>().sharedMesh);
                        // Lantern-herd authored GLB envelope (also checked by the
                        // placement tool); sample an extra metre outside it.
                        const float radius=8f;
                        for(float dx=-radius;dx<=radius;dx+=2)for(float dz=-radius;dz<=radius;dz+=2)
                        {
                            if(dx*dx+dz*dz>radius*radius)continue;
                            Require(mesh.TryHeight(x+dx,z+dz,out float height),"Lair footprint lacks saved ground");
                            var water=RoaSectorSurface.WaterAt(p,x+dx,z+dz);
                            Require(!water.Inside||height>water.Height+.15f,"Lair footprint intersects water");
                        }
                    }
                    if(id=="z_10_13")
                    {
                        var concrete=location.GetComponentsInChildren<MeshRenderer>(true).Where(r=>r.name=="StvorDamCrestWalkSurface").ToArray();
                        Require(concrete.Length==1,"Missing or duplicate dam cap");
                        var focus=concrete[0].bounds.center;
                        Capture(scene,focus+new Vector3(65,90,-100),focus,72,"dam-desktop.png",1600,900);
                        Capture(scene,focus+new Vector3(65,90,-100),focus,72,"dam-mobile.png",896,414);
                        Capture(scene,focus+new Vector3(0,20,-25),focus,15,"dam-finish-close.png",1600,900);
                    }
                }
                var global=EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.WorldMapScenePath);
                var appearances=Object.FindObjectsByType<RoaWorldMapSectorAppearance>(FindObjectsInactive.Include,FindObjectsSortMode.None);
                foreach(string id in Zones)
                {
                    var appearance=appearances.Single(a=>a.name==id+"_LocalAppearance");
                    Require(appearance.DesktopGround!=null&&appearance.MobileGround!=null,"Missing overview LOD "+id);
                    foreach(var renderer in new[]{appearance.DesktopDetail,appearance.MobileDetail}.SelectMany(g=>g.GetComponentsInChildren<MeshRenderer>(true))
                        .Where(r=>r.GetComponent<MeshFilter>()?.sharedMesh==appearance.DesktopGround||r.GetComponent<MeshFilter>()?.sharedMesh==appearance.MobileGround))
                        Require(AssetDatabase.GetAssetPath(renderer.sharedMaterial.GetTexture("_BaseMap")).EndsWith("/dirt_albedo.jpg",StringComparison.Ordinal),"Overview shore uses old world atlas");
                    foreach(var t in appearance.GetComponentsInChildren<Transform>(true))Require(!Removed.Any(x=>t.name.Contains(x)),"Retired bridge survives overview");
                }
                foreach(bool mobile in new[]{false,true})
                {
                    foreach(var a in appearances)a.SetMobile(mobile);
                    var groundRenderers=appearances.Where(a=>Zones.Contains(a.name.Replace("_LocalAppearance","")))
                        .SelectMany(a=>(mobile?a.MobileDetail:a.DesktopDetail).GetComponentsInChildren<MeshRenderer>(false)).ToArray();
                    Require(groundRenderers.Length>0,"No visible reservoir geometry for capture");
                    Bounds bounds=groundRenderers[0].bounds;foreach(var renderer in groundRenderers.Skip(1))bounds.Encapsulate(renderer.bounds);
                    Vector3 focus=bounds.center;float size=Mathf.Max(bounds.size.z,bounds.size.x*.65f)*.65f;
                    Capture(global,focus+new Vector3(0,size*2,-size*1.5f),focus,size,mobile?"reservoir-mobile.png":"reservoir-desktop.png",mobile?896:1600,mobile?414:900);
                }
                File.WriteAllText(Path.Combine(Output,"result.json"),new JObject{["passed"]=true,["savedLocalScenes"]=new JArray(Zones),["globalMap"]=true,["nativeGpuRenders"]=5,["at"]=DateTime.UtcNow.ToString("O")}.ToString());
                Debug.Log("[STVOR DAM CLEANUP] PASS: saved local/global scenes, no retired bridge support, natural shore and concrete finish; desktop/mobile native GPU renders.");
            }
            finally{EditorSceneManager.RestoreSceneManagerSetup(setup);}
        }
        static void Require(bool value,string message){if(!value)throw new InvalidOperationException(message);}
        static void Capture(Scene scene,Vector3 position,Vector3 focus,float size,string name,int width,int height)
        {
            var go=new GameObject("Reservoir acceptance camera");SceneManager.MoveGameObjectToScene(go,scene);
            var camera=go.AddComponent<Camera>();camera.enabled=false;camera.transform.position=position;camera.transform.LookAt(focus);
            camera.orthographic=true;camera.orthographicSize=size;camera.nearClipPlane=.01f;camera.farClipPlane=2000;camera.cullingMask=~0;
            camera.clearFlags=CameraClearFlags.SolidColor;camera.backgroundColor=new Color(.12f,.16f,.18f);
            var rt=RenderTexture.GetTemporary(width,height,24);var active=RenderTexture.active;
            var image=new Texture2D(width,height,TextureFormat.RGB24,false);
            bool fog=RenderSettings.fog;
            try
            {
                RenderSettings.fog=false;camera.targetTexture=rt;camera.Render();RenderTexture.active=rt;
                image.ReadPixels(new Rect(0,0,width,height),0,0);image.Apply();File.WriteAllBytes(Path.Combine(Output,name),image.EncodeToPNG());
            }
            finally{RenderSettings.fog=fog;RenderTexture.active=active;camera.targetTexture=null;RenderTexture.ReleaseTemporary(rt);Object.DestroyImmediate(image);Object.DestroyImmediate(go);}
        }
    }
}
#endif
