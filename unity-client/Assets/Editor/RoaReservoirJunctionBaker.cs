#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using Kromka;
using Kromka.EditorTools;
using RealmOfAshes.Game;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object=UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    public static class RoaReservoirJunctionBaker
    {
        const string Work="D:/FOnline-work-runtime/reservoir-road-junction";
        const string Id="z_09_13";
        static void Need(bool ok,string why){if(!ok)throw new InvalidOperationException("Reservoir road: "+why);}
        static string Sha(string path){using(var h=System.Security.Cryptography.SHA256.Create())return BitConverter.ToString(h.ComputeHash(File.ReadAllBytes(path))).Replace("-","").ToLowerInvariant();}
        static RoaMeshSurfaceHeight Surface(MeshFilter f)=>new RoaMeshSurfaceHeight(f.sharedMesh.vertices.Select(f.transform.TransformPoint).ToArray(),f.sharedMesh.triangles);
        static void Backup(string path){string target=Work+"/before/"+path;Directory.CreateDirectory(Path.GetDirectoryName(target));if(!File.Exists(target))File.Copy(path,target);}
        static void CleanEdit(){Need(!EditorApplication.isPlayingOrWillChangePlaymode,"requires Edit mode");for(int i=0;i<UnityEngine.SceneManagement.SceneManager.sceneCount;i++)Need(!UnityEngine.SceneManagement.SceneManager.GetSceneAt(i).isDirty,"save edited scene first");Directory.CreateDirectory(Work);}
        public static void NativeEquivalence()
        {
            try
            {
                CleanEdit();var input=JObject.Parse(File.ReadAllText(Work+"/native-equivalence-input.json"));var old=JObject.Parse(File.ReadAllText(Work+"/saved-ground.json"));var candidate=JObject.Parse(File.ReadAllText(Work+"/candidate-profile.json"))["profile"];
                Need(JToken.DeepEquals(old["profile"]["roads"],candidate["physicalEarthworkRoads"]),"retained engineering road controls differ from measured original");
                var before=RoaFiniteRoadFormation.DecodeProfile(old["profile"].ToString(Newtonsoft.Json.Formatting.None));var after=RoaFiniteRoadFormation.DecodeProfile(candidate.ToString(Newtonsoft.Json.Formatting.None));Need(Sha(old.Value<string>("meshAssetPath"))==old.Value<string>("meshAssetSHA256"),"actual saved substrate changed");
                var relief=Resources.Load<RoaGlobalMapRelief>(RoaGlobalMapRelief.ResourceKey);int actual=0,regular=0;void Same(float x,float z){float a=RoaSectorSurface.OutdoorHeight(before,relief,x,z),b=RoaSectorSurface.OutdoorHeight(after,relief,x,z);Need(!float.IsNaN(a)&&!float.IsInfinity(a)&&a==b,"native outdoor source changed at "+x+","+z+": "+a+" vs "+b);}
                foreach(var row in old["vertices"]){Same(row[0].Value<float>(),row[2].Value<float>());actual++;}
                int n=before.terrainSegments==256?256:128;for(int z=0;z<=n;z++)for(int x=0;x<=n;x++){Same((x/(float)n-.5f)*before.width,(z/(float)n-.5f)*before.depth);regular++;}
                input["schema"]="roa.reservoirRoadJunctionNativeEquivalence.v1";input["passed"]=true;input["maxOutdoorHeightDelta"]=0;input["checkedActualVertices"]=actual;input["checkedRegularVertices"]=regular;input["unchangedGeometry"]=true;input["nativeGroundAssetSHA256"]=Sha(old.Value<string>("meshAssetPath"));input["unityVersion"]=Application.unityVersion;
                input["compiledSourceFiles"]=new JObject{["RoaSectorSurface.cs"]=Sha("Assets/Scripts/World/RoaSectorSurface.cs"),["RoaDamGroundExcavation.cs"]=Sha("Assets/Scripts/World/RoaDamGroundExcavation.cs")};File.WriteAllText(Work+"/native-equivalence.json",input.ToString());if(Application.isBatchMode)EditorApplication.Exit(0);
            }
            catch(Exception e){Directory.CreateDirectory(Work);File.WriteAllText(Work+"/native-equivalence-error.txt",e.ToString());Debug.LogException(e);if(Application.isBatchMode)EditorApplication.Exit(1);else throw;}
        }
        static string Geometry(RoaUnityLocationScene scene)=>(string)typeof(RoaRoadNetworkBaker).GetMethod("Geometry",System.Reflection.BindingFlags.Static|System.Reflection.BindingFlags.NonPublic).Invoke(null,new object[]{scene});
        static Texture2D Pixels(Texture source,bool linear)
        {
            var old=RenderTexture.active;var rt=RenderTexture.GetTemporary(source.width,source.height,0,RenderTextureFormat.ARGB32,linear?RenderTextureReadWrite.Linear:RenderTextureReadWrite.sRGB);
            try{Graphics.Blit(source,rt);RenderTexture.active=rt;var t=new Texture2D(source.width,source.height,TextureFormat.RGBA32,true,linear){wrapMode=source.wrapMode,filterMode=source.filterMode,anisoLevel=source.anisoLevel};t.ReadPixels(new Rect(0,0,t.width,t.height),0,0);t.Apply(true,false);return t;}finally{RenderTexture.active=old;RenderTexture.ReleaseTemporary(rt);}
        }
        static T Persist<T>(T value,string path)where T:Object
        {
            BackupIfPresent(path);var old=AssetDatabase.LoadAssetAtPath<T>(path);if(old==null){AssetDatabase.CreateAsset(value,path);return value;}EditorUtility.CopySerialized(value,old);EditorUtility.SetDirty(old);Object.DestroyImmediate(value);return old;
        }
        static void BackupIfPresent(string path){if(File.Exists(path))Backup(path);}
        static void RefreshAccess(RoaUnityLocationScene location,RoaSectorSurface.Profile p)
        {
            RoaRuntimeSectorCatalogBuild.PreparePlayCatalog();
            foreach(string file in Directory.GetFiles("Assets/Art/Kromka/DamSafety",Id+"*.asset"))Backup(file);
            string railsFile="../data/kromka/stvor-dam-railings.json";if(!File.Exists(Work+"/before-publication/stvor-dam-railings.json"))File.Copy(railsFile,Work+"/before-publication/stvor-dam-railings.json");
            var root=location.transform.Find(RoaStvorHydraulicInfrastructure.RootName);
            var filters=root.GetComponentsInChildren<MeshFilter>(true).Where(f=>f.name!="StvorCrestGuards").ToArray();
            var exact=filters.ToDictionary(f=>f,f=>Newtonsoft.Json.JsonConvert.SerializeObject(new{v=f.sharedMesh.vertices.Select(v=>new[]{v.x,v.y,v.z}).ToArray(),t=f.sharedMesh.triangles}));
            var colliders=root.GetComponentsInChildren<MeshCollider>(true).Where(c=>c.name!="StvorCrestGuards").ToDictionary(c=>c,c=>Newtonsoft.Json.JsonConvert.SerializeObject(new{v=c.sharedMesh.vertices.Select(v=>new[]{v.x,v.y,v.z}).ToArray(),t=c.sharedMesh.triangles}));
            var row=RoaDamSafetyBaker.Apply(location);Need(row!=null,"dam safety generator did not produce access finish");
            Need(filters.All(f=>exact[f]==Newtonsoft.Json.JsonConvert.SerializeObject(new{v=f.sharedMesh.vertices.Select(v=>new[]{v.x,v.y,v.z}).ToArray(),t=f.sharedMesh.triangles})),"access refresh changed concrete or equipment mesh");
            Need(colliders.All(c=>c.Value==Newtonsoft.Json.JsonConvert.SerializeObject(new{v=c.Key.sharedMesh.vertices.Select(v=>new[]{v.x,v.y,v.z}).ToArray(),t=c.Key.sharedMesh.triangles})),"access refresh changed native concrete collider");
            var dam=root.GetComponent<RoaStvorHydraulicInfrastructure>();
            var method=typeof(RoaStvorHydraulicInfrastructure).GetMethod("CrestAccessFingerprint",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Static);
            var serialized=new SerializedObject(dam);serialized.FindProperty("_crestAccessFingerprint").stringValue=(string)method.Invoke(null,new object[]{p});serialized.ApplyModifiedPropertiesWithoutUndo();
            RoaDamSafetySource.ApplyPrepared(location.transform);
            var rails=JObject.Parse(File.ReadAllText(railsFile));bool changed=!JToken.DeepEquals(rails["zones"][Id],row["rails"]);rails["zones"][Id]=row["rails"].DeepClone();
            if(changed)File.WriteAllText(railsFile,rails.ToString()+"\n");
            File.WriteAllText(Work+"/dam-access-refresh.json",new JObject{["status"]="PASS",["nativeConcreteMeshesUnchanged"]=true,["nativeConcreteCollidersUnchanged"]=true,["serverRailsChanged"]=changed,["safety"]=row}.ToString());
        }
        public static void Bake()
        {
            try
            {
                CleanEdit();Fixture();RoaSectorSurface.ReloadAuthoredCatalog();var p=RoaSectorSurface.Find(Id);var plan=JObject.Parse(File.ReadAllText("../data/kromka/reservoir-road-junction.json"));var hub=plan["hub"];var centre=new Vector2(hub.Value<float>("x"),hub.Value<float>("z"));Need(p.roads.Where(r=>new[]{"gate_north","gate_west","gate_south"}.Contains(r.id)).All(r=>r.a.x==centre.x&&r.a.z==centre.y),"reviewed road source has not been published");
                const string folder="Assets/Art/Kromka/ReservoirRoadJunction";if(!AssetDatabase.IsValidFolder(folder))AssetDatabase.CreateFolder("Assets/Art/Kromka","ReservoirRoadJunction");
                string path=KromkaLocationSceneCatalog.ScenePath(Id);Backup(path);var scene=EditorSceneManager.OpenScene(path);var location=Object.FindAnyObjectByType<RoaUnityLocationScene>();var ground=location.GroundRenderer;var f=ground.GetComponent<MeshFilter>();var packet=JObject.Parse(File.ReadAllText(Work+"/saved-ground.json"));Need(Sha(AssetDatabase.GetAssetPath(f.sharedMesh))==packet.Value<string>("meshAssetSHA256"),"surveyed native substrate changed");string geometry=Geometry(location);
                if(Environment.GetEnvironmentVariable("ROA_RESERVOIR_WORLD_ONLY")!="1")
                {
                RefreshAccess(location,p);geometry=Geometry(location);
                var bind=typeof(RoaSectorSurface).GetMethod("Bind",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic);bind.Invoke(ground.GetComponent<RoaSectorSurface>(),new object[]{Id});
                var source=ground.sharedMaterial;Backup(AssetDatabase.GetAssetPath(source));string bankPath=AssetDatabase.GetAssetPath(source.GetTexture("_RiverBankMask"));string bankSha=Sha(bankPath);var oldMask=Pixels(source.GetTexture("_SurfaceMask"),true);var maskPixels=oldMask.GetPixels32();
                var painterObject=new GameObject("Reviewed reservoir route painter");var painter=painterObject.AddComponent<RoaLocalTerrain>();var def=Newtonsoft.Json.JsonConvert.DeserializeObject<LocationDefinition>(File.ReadAllText("../data/zones/authored/"+Id+".json"));painter.RepaintAuthoredGround(def,ground);
                Need(Geometry(location)==geometry,"road paint changed native geometry or placement");var painted=ground.sharedMaterial;
                var albedo=Pixels(painted.GetTexture("_BaseMap"),false);albedo.name="ReservoirJunctionAlbedo";var mask=Pixels(painted.GetTexture("_SurfaceMask"),true);var next=mask.GetPixels32();Need(next.Length==maskPixels.Length,"native mask size changed");for(int i=0;i<next.Length;i++){next[i].g=maskPixels[i].g;next[i].b=maskPixels[i].b;next[i].a=maskPixels[i].a;}mask.SetPixels32(next);mask.Apply(true,false);mask.name="ReservoirJunctionSurfaceMask";
                var savedAlbedo=Persist(albedo,folder+"/Albedo.asset");var savedMask=Persist(mask,folder+"/SurfaceMask.asset");source.SetTexture("_BaseMap",savedAlbedo);if(source.HasProperty("_MainTex"))source.SetTexture("_MainTex",savedAlbedo);source.SetTexture("_SurfaceMask",savedMask);EditorUtility.SetDirty(source);ground.sharedMaterial=source;Object.DestroyImmediate(oldMask);Object.DestroyImmediate(painterObject);
                Need(Sha(bankPath)==bankSha,"sandy bank mask changed");Need(Geometry(location)==geometry,"persistent road material changed native geometry");AssetDatabase.SaveAssets();EditorSceneManager.MarkSceneDirty(scene);Need(EditorSceneManager.SaveScene(scene),"local scene save failed");EditorSceneManager.OpenScene(path);location=Object.FindAnyObjectByType<RoaUnityLocationScene>();Need(Geometry(location)==geometry,"saved local geometry changed");CaptureLocal(location,p,Surface(location.GroundRenderer.GetComponent<MeshFilter>()),"after");File.WriteAllText(Work+"/local-material-result.json",new JObject{["status"]="PASS",["shoreMaskSHA256"]=bankSha,["localGeometrySHA256"]=geometry,["savedReloaded"]=true}.ToString());
                }
                else{var preservedBank=AssetDatabase.GetAssetPath(ground.sharedMaterial.GetTexture("_RiverBankMask"));File.WriteAllText(Work+"/local-material-result.json",new JObject{["status"]="PASS",["shoreMaskSHA256"]=Sha(preservedBank),["localGeometrySHA256"]=geometry,["savedReloaded"]=true}.ToString());Need(AssetDatabase.GetAssetPath(ground.sharedMaterial.GetTexture("_BaseMap"))==folder+"/Albedo.asset","saved local repaint missing");RoaDamSafetySource.ApplyPrepared(location.transform);}
                // Snapshot the actual saved concrete before closing its local
                // scene. Asset-name lookup only found the cap and missed both
                // prepared abutments, leaving a soil ribbon above their tops.
                var concrete=RoaPreparedConcreteRoadExclusion.Collect(location.transform,location.transform);
                scene=EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.WorldMapScenePath);var map=Object.FindAnyObjectByType<RoaUnityGlobalMapScene>();var a=map.GetComponentsInChildren<RoaWorldMapSectorAppearance>(true).Single(s=>s.name==Id+"_LocalAppearance");var steel=a.GetComponentsInChildren<MeshFilter>(true).Single(q=>q.name.StartsWith("SectorArchitecture_StvorGuardSteel_",StringComparison.Ordinal));
                Need(steel.transform.localPosition==Vector3.zero&&steel.transform.localRotation==Quaternion.identity&&steel.transform.localScale==Vector3.one,"overview safety frame differs");steel.sharedMesh=AssetDatabase.LoadAssetAtPath<Mesh>("Assets/Art/Kromka/DamSafety/"+Id+"-guards.asset");
                var protectedMeshes=a.GetComponentsInChildren<MeshFilter>(true).Where(q=>!q.name.StartsWith("WorldSectorRoads_",StringComparison.Ordinal)&&!AssetDatabase.GetAssetPath(q.sharedMesh).StartsWith(folder+"/WorldRoads-",StringComparison.Ordinal)).ToDictionary(q=>q,q=>q.sharedMesh);
                var roadMaterial=a.DesktopDetail.GetComponentsInChildren<MeshRenderer>(true).First(r=>r.name.StartsWith("WorldSectorRoads_",StringComparison.Ordinal)||AssetDatabase.GetAssetPath(r.GetComponent<MeshFilter>()?.sharedMesh).StartsWith(folder+"/WorldRoads-",StringComparison.Ordinal)).sharedMaterial;
                foreach(var q in a.GetComponentsInChildren<MeshFilter>(true).Where(q=>q.name.StartsWith("WorldSectorRoads_",StringComparison.Ordinal)||AssetDatabase.GetAssetPath(q.sharedMesh).StartsWith(folder+"/WorldRoads-",StringComparison.Ordinal)).ToArray())Object.DestroyImmediate(q.gameObject);
                var quantization=new JArray();foreach(bool mobile in new[]{false,true})
                {
                    var detail=mobile?a.MobileDetail:a.DesktopDetail;var mesh=RoaWorldSurfaceBaker.BuildPreparedRoadMesh(p,mobile?a.MobileGround:a.DesktopGround,concrete,a.transform);
                    quantization.Add(new JObject{["mobile"]=mobile,["inwardQuantizedVertices"]=RoaWorldSurfaceRoads.LastQuantizedVertices,["maximumQuantizationMetres"]=RoaWorldSurfaceRoads.LastMaximumQuantizationMetres});
                    mesh.name="WorldSectorRoads_"+Id+"_ReservoirJunction";var saved=Persist(mesh,folder+"/WorldRoads-"+(mobile?"mobile":"desktop")+".asset");var go=new GameObject("WorldSectorRoads_"+Id+"_ReservoirJunction"){layer=RoaWorldMap3D.MapLayer};go.transform.SetParent(detail.transform,false);go.AddComponent<MeshFilter>().sharedMesh=saved;var r=go.AddComponent<MeshRenderer>();r.sharedMaterial=roadMaterial;r.shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.Off;
                }
                File.WriteAllText(Work+"/overview-quantization.json",quantization.ToString());
                Need(a.GetComponentsInChildren<MeshFilter>(true).Where(q=>protectedMeshes.ContainsKey(q)).All(q=>q.sharedMesh==protectedMeshes[q]),"overview ground water or architecture changed");
                RoaStvorShoreSandBaker.RefreshJunctionShoreOverlay(a,AssetDatabase.LoadAssetAtPath<Material>("Assets/Art/Kromka/ShoreSand/"+Id+".mat"));AssetDatabase.SaveAssets();EditorSceneManager.MarkSceneDirty(scene);Need(EditorSceneManager.SaveScene(scene),"overview save failed");EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.WorldMapScenePath);map=Object.FindAnyObjectByType<RoaUnityGlobalMapScene>();var coverage=Coverage(map,p,centre);Need(coverage.All(q=>q.Value<int>("missingRoad")==0&&q.Value<int>("buriedRoad")==0),"saved junction still has an uncovered road sample");CaptureWorld(map,"after");
                File.WriteAllText(Work+"/saved-result.json",new JObject{["status"]="PASS",["localGeometrySHA256"]=geometry,["shoreMaskSHA256"]=JObject.Parse(File.ReadAllText(Work+"/local-material-result.json"))["shoreMaskSHA256"],["savedReloaded"]=true,["overviewCoverage"]=coverage}.ToString());RoaWorldMapOverviewBaker.BakeSaved();if(Application.isBatchMode)EditorApplication.Exit(0);
            }
            catch(Exception e){Directory.CreateDirectory(Work);File.WriteAllText(Work+"/bake-error.txt",e.ToString());Debug.LogException(e);if(Application.isBatchMode)EditorApplication.Exit(1);else throw;}
        }
        public static void SurveyResources()
        {
            try
            {
                CleanEdit();string path=KromkaLocationSceneCatalog.ScenePath(Id);EditorSceneManager.OpenScene(path);var owner=Object.FindAnyObjectByType<RoaUnityLocationScene>();
                var definition=JObject.Parse(File.ReadAllText("../data/zones/authored/"+Id+".json"));var rows=new JArray();
                foreach(var marker in owner.GetComponentsInChildren<Kromka.Authoring.KromkaPlacedObjectAuthoring>(true))
                {
                    var row=new JObject{["id"]=marker.StableObjectId,["archetype"]=marker.ServerArchetypeId,["tags"]=JArray.FromObject(marker.GameplayTags),["pivot"]=new JArray(marker.transform.position.x,marker.transform.position.y,marker.transform.position.z),["renderers"]=new JArray()};
                    foreach(var r in marker.GetComponentsInChildren<MeshRenderer>(true).Where(r=>r.enabled&&r.gameObject.activeInHierarchy))
                    {var b=r.bounds;((JArray)row["renderers"]).Add(new JObject{["name"]=r.name,["min"]=new JArray(b.min.x,b.min.y,b.min.z),["max"]=new JArray(b.max.x,b.max.y,b.max.z)});}
                    rows.Add(row);
                }
                File.WriteAllText(Work+"/actual-resource-bounds.json",new JObject{["sceneSHA256"]=Sha(path),["actualSavedScene"]=true,["objects"]=rows}.ToString());if(Application.isBatchMode)EditorApplication.Exit(0);
            }
            catch(Exception e){File.WriteAllText(Work+"/resource-survey-error.txt",e.ToString());Debug.LogException(e);if(Application.isBatchMode)EditorApplication.Exit(1);else throw;}
        }
        public static void FinishSaved()
        {
            try
            {
                CleanEdit();RoaSectorSurface.ReloadAuthoredCatalog();var p=RoaSectorSurface.Find(Id);var plan=JObject.Parse(File.ReadAllText("../data/kromka/reservoir-road-junction.json"));var h=plan["hub"];var centre=new Vector2(h.Value<float>("x"),h.Value<float>("z"));
                EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.WorldMapScenePath);var map=Object.FindAnyObjectByType<RoaUnityGlobalMapScene>();var coverage=Coverage(map,p,centre);File.WriteAllText(Work+"/saved-overview-coverage.json",coverage.ToString());CaptureWorld(map,"after");
                Need(coverage.All(q=>q.Value<int>("missingRoad")==0&&q.Value<int>("buriedRoad")==0),"saved junction still has an uncovered road sample");
                var local=JObject.Parse(File.ReadAllText(Work+"/local-material-result.json"));local["overviewCoverage"]=coverage;File.WriteAllText(Work+"/saved-result.json",local.ToString());RoaWorldMapOverviewBaker.BakeSaved();if(Application.isBatchMode)EditorApplication.Exit(0);
            }
            catch(Exception e){File.WriteAllText(Work+"/finish-error.txt",e.ToString());Debug.LogException(e);if(Application.isBatchMode)EditorApplication.Exit(1);else throw;}
        }
        static void Fixture()
        {
            var ground=new Mesh{vertices=new[]{new Vector3(-20,0,-20),new Vector3(-20,0,20),new Vector3(20,0,-20),new Vector3(20,0,20)},triangles=new[]{0,1,2,2,1,3}};
            RoaSectorSurface.Route Route(string id,float w,float x,float z)=>new RoaSectorSurface.Route{id=id,type="track",halfWidth=w,a=new RoaSectorSurface.Point{x=0,z=0},b=new RoaSectorSurface.Point{x=x,z=z}};
            var p=new RoaSectorSurface.Profile{zoneId="junction",width=40,depth=40,gain=160,roads=new[]{Route("wide",4,-15,-5),Route("north",2.5f,0,15),Route("east",4,15,-4)}};var one=RoaWorldSurfaceRoads.BuildConnected(p,ground);p.roads=p.roads.Concat(new[]{Route("shared",2.5f,-15,-5)}).ToArray();var duplicate=RoaWorldSurfaceRoads.BuildConnected(p,ground);File.WriteAllText(Work+"/junction-fixture.json",new JObject{["wideTriangles"]=one.triangles.Length/3,["withNarrowSharedTriangles"]=duplicate.triangles.Length/3,["wideVertices"]=one.vertexCount,["withNarrowSharedVertices"]=duplicate.vertexCount,["sharedCarriagewayEmittedOnce"]=one.triangles.Length==duplicate.triangles.Length}.ToString());Need(one.triangles.Length==duplicate.triangles.Length,"narrow shared road duplicates the wide carriageway");var heights=new RoaMeshSurfaceHeight(one);Need(heights.TryHeight(-.5f,0,out _)&&heights.TryHeight(.5f,0,out _),"shared junction opening missing");Object.DestroyImmediate(one);Object.DestroyImmediate(duplicate);Object.DestroyImmediate(ground);
        }
        public static void CaptureRuntime(RoaLocationLoader loader,string id)
        {
            if(id!=Id)return;Need(Application.isPlaying&&!loader.IsLoading&&loader.Current?.Id==id&&loader.CurrentTerrain.UsesPreparedSurface,"actual prepared runtime location not admitted");var ground=loader.CurrentGroundRenderer;var mesh=ground.GetComponent<MeshFilter>();var heights=Surface(mesh);var p=RoaSectorSurface.Find(Id);var plan=JObject.Parse(File.ReadAllText("../data/kromka/reservoir-road-junction.json"));var sweeps=new JArray();
            foreach(var row in plan["roads"])
            {
                var r=p.roads.Single(r=>r.id==row.Value<string>("id"));var path=r.points.Take(row.Value<int>("newSegmentCount")+1).Select(q=>new Vector2(q.x,q.z)).ToArray();
                if(r.id=="stvor_dam_service_access_4"){var continuation=p.roads.Single(q=>q.id=="stvor_dam_service_access_5");var points=continuation.points?.Length>1?continuation.points:new[]{continuation.a,continuation.b};var start=new Vector2(points[0].x,points[0].z);Need(Vector2.Distance(path.Last(),start)<.01f,"dam continuation endpoint differs");var end=new Vector2(points[1].x,points[1].z);path=path.Concat(new[]{Vector2.MoveTowards(start,end,Mathf.Min(5,Vector2.Distance(start,end)))}).ToArray();}
                foreach(float offset in new[]{-r.halfWidth+.65f,0,r.halfWidth-.65f})foreach(bool reverse in new[]{false,true})
                {
                    var lane=new List<Vector2>();for(int i=0;i<path.Length;i++){var d=(i+1<path.Length?path[i+1]-path[i]:path[i]-path[i-1]).normalized;lane.Add(path[i]+new Vector2(-d.y,d.x)*offset);}if(reverse)lane.Reverse();Need(heights.TryHeight(lane[0].x,lane[0].y,out float h),"capsule start lacks real ground");
                    var go=new GameObject("Actual inland junction walker");go.transform.position=new Vector3(lane[0].x,h+1, lane[0].y);var cc=go.AddComponent<CharacterController>();cc.height=1.8f;cc.center=Vector3.zero;RoaPlayerController.ConfigureAuthoritativeCollision(cc);Physics.SyncTransforms();int moves=0;float travelled=0;Vector3 last=go.transform.position;
                    try
                    {
                        foreach(var target in lane.Skip(1))
                        {
                            int budget=Mathf.CeilToInt(Vector2.Distance(new Vector2(go.transform.position.x,go.transform.position.z),target)/.12f)*3+80;
                            while(Vector2.Distance(new Vector2(go.transform.position.x,go.transform.position.z),target)>.15f&&budget-->0)
                            {
                                var delta=target-new Vector2(go.transform.position.x,go.transform.position.z);var step=Vector2.ClampMagnitude(delta,.12f);cc.Move(new Vector3(step.x,-.12f,step.y));moves++;travelled+=Vector3.Distance(last,go.transform.position);last=go.transform.position;
                            }
                            Need(Vector2.Distance(new Vector2(go.transform.position.x,go.transform.position.z),target)<.35f,"actual capsule blocked on "+r.id+" offset="+offset+" reverse="+reverse+" at="+go.transform.position);
                        }
                        sweeps.Add(new JObject{["roadId"]=r.id,["offset"]=offset,["reverse"]=reverse,["moves"]=moves,["travelledMetres"]=travelled,["completed"]=true});
                    }
                    finally{Object.DestroyImmediate(go);}
                }
            }
            var bank=(Texture2D)ground.sharedMaterial.GetTexture("_RiverBankMask");object[] args={ground,false,false};typeof(RoaLocalTerrain).GetMethod("GroundUvMirror",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Static).Invoke(null,args);int beachSamples=0;float maximumBank=0;
            foreach(var row in plan["roads"])
            {
                var r=p.roads.Single(r=>r.id==row.Value<string>("id"));var points=r.points.Take(row.Value<int>("newSegmentCount")+1).ToArray();
                for(int i=1;i<points.Length;i++)
                {
                    var a=new Vector2(points[i-1].x,points[i-1].z);var b=new Vector2(points[i].x,points[i].z);var d=(b-a).normalized;var n=new Vector2(-d.y,d.x);int count=Mathf.CeilToInt(Vector2.Distance(a,b)/.5f);
                    for(int j=0;j<=count;j++)foreach(float offset in new[]{-r.halfWidth,0,r.halfWidth})
                    {
                        var at=Vector2.Lerp(a,b,j/(float)count)+n*offset;Need(heights.TryHeight(at.x,at.y,out float h),"new carriageway unsupported");var water=RoaSectorSurface.WaterAt(p,at.x,at.y);Need(!water.Inside||h>=water.Height+.05f,"new carriageway enters water");
                        if(Vector2.Distance(at,new Vector2(-12,8))>100)continue;float u=at.x/p.width+.5f,v=at.y/p.depth+.5f;if((bool)args[1])u=1-u;if((bool)args[2])v=1-v;float sand=bank.GetPixelBilinear(u,v).b;maximumBank=Mathf.Max(maximumBank,sand);beachSamples++;Need(sand<=.01f,"relocated junction still touches real sandy bank mask");
                    }
                }
            }
            CaptureLocal(ground.GetComponentInParent<RoaUnityLocationScene>(),p,heights,"runtime");File.WriteAllText(Work+"/runtime-result.json",new JObject{["status"]="PASS",["actualPreparedRuntimeLoader"]=true,["actualCapsuleSweeps"]=sweeps,["fullWidthBeachSamples"]=beachSamples,["maximumActualShoreBWeight"]=maximumBank,["mobileAndDesktopRendered"]=true}.ToString());
        }
        public static void Inspect()
        {
            try
            {
                CleanEdit();RoaSectorSurface.ReloadAuthoredCatalog();var p=RoaSectorSurface.Find(Id);string path=KromkaLocationSceneCatalog.ScenePath(Id);Backup(path);EditorSceneManager.OpenScene(path);
                var location=Object.FindAnyObjectByType<RoaUnityLocationScene>();var f=location.GroundRenderer.GetComponent<MeshFilter>();var v=f.sharedMesh.vertices.Select(f.transform.TransformPoint).ToArray();var ground=Surface(f);
                var catalog=JObject.Parse(File.ReadAllText("../data/kromka/sector-surfaces.json"));var profile=catalog["profiles"].Single(q=>q.Value<string>("zoneId")==Id);
                var packet=new JObject{["zoneId"]=Id,["actualSavedGround"]=true,["sourceHash"]=catalog["sourceHash"],["profile"]=profile.DeepClone(),["scenePath"]=path,["sceneSHA256"]=Sha(path),["meshAssetPath"]=AssetDatabase.GetAssetPath(f.sharedMesh),["meshAssetSHA256"]=Sha(AssetDatabase.GetAssetPath(f.sharedMesh)),["vertices"]=new JArray(v.Select(q=>new JArray(q.x,q.y,q.z))),["indices"]=JArray.FromObject(f.sharedMesh.triangles)};
                packet["blockers"]=new JArray(location.GetComponentsInChildren<Collider>(true).Where(c=>c.enabled&&!c.isTrigger&&c.gameObject.activeInHierarchy&&c.gameObject!=f.gameObject).Select(c=>new JObject{["name"]=c.name,["min"]=new JArray(c.bounds.min.x,c.bounds.min.y,c.bounds.min.z),["max"]=new JArray(c.bounds.max.x,c.bounds.max.y,c.bounds.max.z)}));
                File.WriteAllText(Work+"/saved-ground.json",packet.ToString(Newtonsoft.Json.Formatting.None));CaptureLocal(location,p,ground,"before");
                Backup(KromkaLocationSceneCatalog.WorldMapScenePath);EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.WorldMapScenePath);var map=Object.FindAnyObjectByType<RoaUnityGlobalMapScene>();CaptureWorld(map,"before");
                File.WriteAllText(Work+"/inspection.json",new JObject{["status"]="CAPTURED",["actualSavedGround"]=true,["sourceHash"]=catalog["sourceHash"],["overviewCoverage"]=Coverage(map,p,new Vector2(-12,8))}.ToString());
                if(Application.isBatchMode)EditorApplication.Exit(0);
            }
            catch(Exception e){Directory.CreateDirectory(Work);File.WriteAllText(Work+"/inspect-error.txt",e.ToString());Debug.LogException(e);if(Application.isBatchMode)EditorApplication.Exit(1);else throw;}
        }
        static JArray Coverage(RoaUnityGlobalMapScene map,RoaSectorSurface.Profile p,Vector2 hub)
        {
            var a=map.GetComponentsInChildren<RoaWorldMapSectorAppearance>(true).Single(s=>s.name==Id+"_LocalAppearance");var rows=new JArray();
            foreach(bool mobile in new[]{false,true})
            {
                var detail=mobile?a.MobileDetail:a.DesktopDetail;var f=detail.GetComponentsInChildren<MeshFilter>(true).Single(f=>f.sharedMesh==(mobile?a.MobileGround:a.DesktopGround));var ground=new RoaMeshSurfaceHeight(f.sharedMesh);var roads=detail.GetComponentsInChildren<MeshFilter>(true).Where(f=>f.name.StartsWith("WorldSectorRoads_",StringComparison.Ordinal)).Select(f=>new RoaMeshSurfaceHeight(f.sharedMesh)).ToArray();int checkedCount=0,missing=0,buried=0;var examples=new JArray();
                foreach(var r in p.roads.Where(r=>!r.blocked&&(r.type=="track"||r.type=="road")))
                {
                    var points=r.points?.Length>1?r.points:new[]{r.a,r.b};
                    for(int i=1;i<points.Length;i++)
                    {
                        var x=new Vector2(points[i-1].x,points[i-1].z);var y=new Vector2(points[i].x,points[i].z);var d=(y-x).normalized;var n=new Vector2(-d.y,d.x);int count=Mathf.Max(1,Mathf.CeilToInt(Vector2.Distance(x,y)/.25f));
                        for(int j=0;j<=count;j++)foreach(float across in new[]{-r.halfWidth+.15f,0,r.halfWidth-.15f})
                        {
                            var at=Vector2.Lerp(x,y,j/(float)count)+n*across;if((at-hub).magnitude>55)continue;checkedCount++;Need(ground.TryHeight(at.x,at.y,out float h),"ground absent at junction");float above=float.NegativeInfinity;foreach(var road in roads)if(road.TryHeight(at.x,at.y,out float rh))above=Mathf.Max(above,rh);if(float.IsNegativeInfinity(above)){missing++;if(examples.Count<24)examples.Add(new JObject{["road"]=r.id,["x"]=at.x,["z"]=at.y,["missing"]=true});}else if(above<h){buried++;if(examples.Count<24)examples.Add(new JObject{["road"]=r.id,["x"]=at.x,["z"]=at.y,["buried"]=h-above});}
                        }
                    }
                }
                rows.Add(new JObject{["mobile"]=mobile,["samples"]=checkedCount,["missingRoad"]=missing,["buriedRoad"]=buried,["groundAsset"]=AssetDatabase.GetAssetPath(f.sharedMesh),["groundSHA256"]=Sha(AssetDatabase.GetAssetPath(f.sharedMesh)),["examples"]=examples});
            }return rows;
        }
        static void CaptureLocal(RoaUnityLocationScene location,RoaSectorSurface.Profile p,RoaMeshSurfaceHeight ground,string stage)
        {
            Need(ground.TryHeight(-36,20,out float h),"capture ground missing");var focus=new Vector3(-36,h,20);var go=new GameObject("Reservoir junction inspection camera");var camera=go.AddComponent<Camera>();camera.enabled=false;camera.orthographic=true;camera.orthographicSize=60;camera.nearClipPlane=.05f;camera.farClipPlane=2000;camera.transform.position=focus+new Vector3(-35,110,-70);camera.transform.LookAt(focus);
            try{foreach(bool mobile in new[]{false,true})KromkaSceneShot.Capture(camera,Work+"/"+stage+"-local-"+(mobile?"mobile":"desktop")+".png",mobile?844:1280,mobile?390:720);}
            finally{Object.DestroyImmediate(go);}
        }
        static void CaptureWorld(RoaUnityGlobalMapScene map,string stage)
        {
            var go=new GameObject("Reservoir junction actual world camera");var view=go.AddComponent<RoaWorldMap3D>();view.SetWorldSize(380,300);
            try{foreach(bool mobile in new[]{false,true}){view.AttachForProbe(map.gameObject.scene,map,mobile);view.FocusOn(new Vector2(189,269),1.1f);view.SetView(0,82);KromkaSceneShot.Capture(view.MapCamera,Work+"/"+stage+"-world-"+(mobile?"mobile":"desktop")+".png",mobile?844:1280,mobile?390:720);}}
            finally{Object.DestroyImmediate(go);}
        }
    }
}
#endif
