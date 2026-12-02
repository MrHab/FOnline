#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Reflection;
using System.Threading.Tasks;
using Kromka.Authoring;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Native geometry evidence for a separately reviewed residential migration.</summary>
    [InitializeOnLoad]
    public static class RoaCityHousingRelocation
    {
        const string Work="D:/FOnline-work-runtime/city-housing-relocation";
        static readonly string[] Cities={"settlement","caravanCamp","scrapTown","relayStation","sluiceCity","secondHaven"};
        static JObject V(Vector3 v)=>new JObject{{"x",v.x},{"y",v.y},{"z",v.z}};
        const string BearingKey="Roa.CityHousingBearingMetadata";
        static RoaCityHousingRelocation(){EditorApplication.playModeStateChanged+=BearingPlayState;}
        /// <summary>Repairs only the displacement from each original flat authored pose.</summary>
        public static void RepairBearingMetadataBatch()
        {
            string folder=Work+"/bearing-metadata";Directory.CreateDirectory(folder);
            try
            {
                if(!Application.isBatchMode||EditorApplication.isPlayingOrWillChangePlaymode)throw new InvalidOperationException("Separate stopped batch editor required");
                var request=JObject.Parse(File.ReadAllText(folder+"/request.json"));var changed=new JArray();
                foreach(JObject city in request["cities"])
                {
                    string id=city.Value<string>("id"),path="Assets/Scenes/Kromka/Locations/"+id+".unity";
                    var scene=EditorSceneManager.OpenScene(path);var location=Object.FindFirstObjectByType<RoaUnityLocationScene>();
                    var markers=location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true).ToDictionary(m=>m.StableObjectId);
                    foreach(JObject row in city["entries"])
                    {
                        string objectId=row.Value<string>("id");var marker=markers[objectId];var bearing=marker.GetComponent<RoaTerrainPlacement>();
                        if(bearing==null)throw new InvalidOperationException("Expected existing bearing metadata: "+id+"/"+objectId);
                        var expected=row["currentPose"]["position"];var p=marker.transform.position;
                        if(Vector3.Distance(p,new Vector3(expected.Value<float>("x"),expected.Value<float>("y"),expected.Value<float>("z")))>.0001f)throw new InvalidOperationException("Pose changed since metadata evidence: "+id+"/"+objectId);
                        float previous=bearing.GroundOffset;bearing.GroundOffset=p.y-row.Value<float>("baselineY");EditorUtility.SetDirty(bearing);
                        changed.Add(new JObject{{"city",id},{"id",objectId},{"position",V(p)},{"baselineY",row["baselineY"]},{"oldGroundOffset",previous},{"newGroundOffset",bearing.GroundOffset}});
                    }
                    EditorSceneManager.MarkSceneDirty(scene);if(!EditorSceneManager.SaveScene(scene))throw new InvalidOperationException("Could not save metadata "+id);
                }
                File.WriteAllText(folder+"/native-save.json",new JObject{{"status","PASS"},{"entries",changed},{"geometryChanged",false}}.ToString());
                EditorSceneManager.NewScene(NewSceneSetup.EmptyScene,NewSceneMode.Single);
                SessionState.SetString(BearingKey+".start",AssetDatabase.GetAssetPath(EditorSceneManager.playModeStartScene));
                EditorSceneManager.playModeStartScene=null;SessionState.SetBool(BearingKey,true);SessionState.SetInt(BearingKey+".exit",1);EditorApplication.isPlaying=true;
            }
            catch(Exception e){File.WriteAllText(folder+"/native-save.json",new JObject{{"status","FAIL"},{"error",e.ToString()}}.ToString());Debug.LogException(e);EditorApplication.Exit(1);}
        }
        static async void BearingPlayState(PlayModeStateChange state)
        {
            if(!SessionState.GetBool(BearingKey,false))return;
            if(state==PlayModeStateChange.EnteredEditMode)
            {
                SessionState.SetBool(BearingKey,false);EditorSceneManager.playModeStartScene=AssetDatabase.LoadAssetAtPath<SceneAsset>(SessionState.GetString(BearingKey+".start",""));
                EditorApplication.Exit(SessionState.GetInt(BearingKey+".exit",1));return;
            }
            if(state!=PlayModeStateChange.EnteredPlayMode)return;
            var result=new JObject();int code=1;
            try
            {
                var request=JObject.Parse(File.ReadAllText(Work+"/bearing-metadata/request.json"));
                string repository=Path.GetFullPath(Path.Combine(Application.dataPath,"../.."));
                var definitions=Cities.ToDictionary(id=>id,id=>JsonConvert.DeserializeObject<LocationDefinition>(File.ReadAllText(Path.Combine(repository,"data/locations/"+id+".json"))));
                var host=new GameObject("HousingBearingRuntimeProbe");var loader=host.AddComponent<RoaLocationLoader>();
                typeof(RoaLocationLoader).GetField("_locations",BindingFlags.Instance|BindingFlags.NonPublic).SetValue(loader,definitions);
                var cases=new JArray();
                foreach(JObject city in request["cities"])
                {
                    string id=city.Value<string>("id");bool done=false;string failure=null;
                    loader.StartCoroutine(loader.LoadLocation(id,(ok,message)=>{done=true;if(!ok)failure=message;}));float deadline=Time.realtimeSinceStartup+120;
                    while(!done){if(Time.realtimeSinceStartup>deadline)throw new InvalidOperationException("Runtime scene load timeout "+id);await Task.Delay(20);}
                    if(failure!=null)throw new InvalidOperationException(failure);
                    var location=Object.FindObjectsByType<RoaUnityLocationScene>(FindObjectsInactive.Include,FindObjectsSortMode.None).Single(l=>l.LocationId==id);
                    var markers=location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true).ToDictionary(m=>m.StableObjectId);
                    foreach(JObject row in city["entries"])
                    {
                        var marker=markers[row.Value<string>("id")];var expected=row["currentPose"]["position"];
                        if(Vector3.Distance(marker.transform.position,new Vector3(expected.Value<float>("x"),expected.Value<float>("y"),expected.Value<float>("z")))>.0001f)throw new InvalidOperationException("Actual loader moved metadata-repaired object "+id+"/"+row.Value<string>("id"));
                        var rotation=row["currentPose"]["rotation"];var scale=row["currentPose"]["scale"];
                        if(Quaternion.Angle(marker.transform.rotation,new Quaternion(rotation.Value<float>("x"),rotation.Value<float>("y"),rotation.Value<float>("z"),rotation.Value<float>("w")))>.02f||Vector3.Distance(marker.transform.lossyScale,new Vector3(scale.Value<float>("x"),scale.Value<float>("y"),scale.Value<float>("z")))>.0001f)throw new InvalidOperationException("Actual loader changed native rotation/scale "+id+"/"+row.Value<string>("id"));
                        var bearing=marker.GetComponent<RoaTerrainPlacement>();if(Mathf.Abs(bearing.GroundOffset-row.Value<float>("desiredGroundOffset"))>.0001f)throw new InvalidOperationException("Runtime lost repaired bearing "+id+"/"+row.Value<string>("id"));
                    }
                    cases.Add(new JObject{{"city",id},{"objects",((JArray)city["entries"]).Count},{"actualRoaLocationLoader",true},{"savedWorldTRSUnchanged",true},{"groundOffsetPreserved",true}});
                }
                result["status"]="PASS";result["cities"]=cases;code=0;Debug.Log("[CITY HOUSING BEARING] PASS: 72 saved objects retain world pose through actual runtime loader");
            }
            catch(Exception e){result["status"]="FAIL";result["error"]=e.ToString();Debug.LogException(e);}
            finally{File.WriteAllText(Work+"/bearing-metadata/runtime-pose.json",result.ToString());SessionState.SetInt(BearingKey+".exit",code);EditorApplication.isPlaying=false;}
        }
        public static void InventoryBatch()
        {
            Directory.CreateDirectory(Work);
            try { Inventory(); File.WriteAllText(Work+"/inventory-result.txt","PASS: read-only native scene geometry inventory");EditorApplication.Exit(0); }
            catch(Exception e){File.WriteAllText(Work+"/inventory-result.txt",e.ToString());Debug.LogException(e);EditorApplication.Exit(1);}
        }
        public static void ApplyAllBatch()
        {
            Directory.CreateDirectory(Work);var results=new JArray();
            try
            {
                string repository=Path.GetFullPath(Path.Combine(Application.dataPath,"../.."));
                var blueprint=JObject.Parse(File.ReadAllText(Path.Combine(repository,"data/kromka/city-residential-layouts.json")));
                var guards=JObject.Parse(File.ReadAllText(Work+"/staged/source-guards.json"));
                string art="Assets/Art/Kromka/CityResidential";if(!AssetDatabase.IsValidFolder(art))AssetDatabase.CreateFolder("Assets/Art/Kromka","CityResidential");
                string backup=Work+"/before-publication";Directory.CreateDirectory(backup);
                foreach(JObject plan in blueprint["cities"])
                {
                    string id=plan.Value<string>("id"),scenePath="Assets/Scenes/Kromka/Locations/"+id+".unity",dataPath=Path.Combine(repository,"data/locations/"+id+".json");
                    using(var sha=SHA256.Create())if(BitConverter.ToString(sha.ComputeHash(File.ReadAllBytes(dataPath))).Replace("-","").ToLowerInvariant()!=guards.Value<string>(id))throw new InvalidOperationException("Authored city changed after staging; preserve parallel changes and stage again: "+id);
                    if(!File.Exists(backup+"/"+id+".unity"))File.Copy(scenePath,backup+"/"+id+".unity");
                    if(!File.Exists(backup+"/"+id+".json"))File.Copy(dataPath,backup+"/"+id+".json");
                    var staged=JObject.Parse(File.ReadAllText(Work+"/staged/"+id+".json"));
                    var scene=EditorSceneManager.OpenScene(scenePath);var location=Object.FindFirstObjectByType<RoaUnityLocationScene>();
                    var result=ApplyReviewedPlan(location,plan,staged,mesh=>
                    {
                        string path=art+"/"+mesh.name+".asset";AssetDatabase.CreateAsset(mesh,path);
                    });
                    var all=location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true).ToDictionary(m=>m.StableObjectId);
                    var boardTemplate=all.Values.First(m=>m.GameplayTags.Contains("plot-board"));
                    float boardBaselineY=boardTemplate.transform.position.y-(boardTemplate.GetComponent<RoaTerrainPlacement>()?.GroundOffset??0);
                    foreach(JObject row in staged["objects"].OfType<JObject>().Where(o=>o.Value<string>("id").StartsWith("plot_",StringComparison.Ordinal)))
                    {
                        string rowId=row.Value<string>("id");
                        if(!all.TryGetValue(rowId,out var marker))
                        {
                            if(row["interactive"]?.Value<string>("kind")!="plotBoard")throw new InvalidOperationException("Unexpected new plot object");
                            var instance=Object.Instantiate(boardTemplate.gameObject,boardTemplate.transform.parent);instance.name=rowId;marker=instance.GetComponent<KromkaPlacedObjectAuthoring>();
                            var entry=marker.GetComponent<RoaUnityLocationObject>()??marker.gameObject.AddComponent<RoaUnityLocationObject>();entry.Configure(rowId);var p=row["position"];marker.transform.position=new Vector3(p.Value<float>("x"),p.Value<float>("y"),p.Value<float>("z"));marker.transform.rotation=Quaternion.identity;
                            var ground=location.GroundRenderer.GetComponent<MeshFilter>();var heights=new RoaMeshSurfaceHeight(ground.sharedMesh);Vector3 q=ground.transform.InverseTransformPoint(marker.transform.position);
                            if(!heights.TryHeight(q.x,q.z,out float y))throw new InvalidOperationException("Plot board has no native ground");
                            var position=marker.transform.position;position.y=ground.transform.TransformPoint(new Vector3(q.x,y,q.z)).y;marker.transform.position=position;row["position"]=V(position);
                            var bearing=marker.GetComponent<RoaTerrainPlacement>()??marker.gameObject.AddComponent<RoaTerrainPlacement>();bearing.GroundOffset=position.y-boardBaselineY;
                        }
                        marker.Configure(rowId,marker.ServerArchetypeId,marker.Role,row["tags"].Values<string>().ToArray(),marker.ServerAuthoritative,marker.BlocksMovement,marker.BlocksVision,marker.ProvidesLowCover);
                    }
                    ValidateClear(location,staged);
                    EditorSceneManager.MarkSceneDirty(scene);if(!EditorSceneManager.SaveScene(scene))throw new InvalidOperationException("Could not save city relocation "+id);
                    File.WriteAllText(dataPath,staged.ToString()+Environment.NewLine);AssetDatabase.SaveAssets();
                    EditorSceneManager.OpenScene(scenePath);ValidateClear(Object.FindFirstObjectByType<RoaUnityLocationScene>(),staged);
                    result["saved"]=true;results.Add(result);
                }
                File.WriteAllText(Work+"/native-publication.json",new JObject{{"status","PASS"},{"cities",results},{"gameplayAcceptance",false}}.ToString());
                EditorSceneManager.NewScene(NewSceneSetup.EmptyScene,NewSceneMode.Single);EditorApplication.Exit(0);
            }
            catch(Exception e){File.WriteAllText(Work+"/native-publication.json",new JObject{{"status","FAIL"},{"completed",results},{"error",e.ToString()}}.ToString());Debug.LogException(e);EditorApplication.Exit(1);}
        }
        static void ValidateClear(RoaUnityLocationScene location,JObject data)
        {
            var markers=location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true);
            var floors=data["objects"].OfType<JObject>().Where(o=>System.Text.RegularExpressions.Regex.IsMatch(o.Value<string>("id"),"^plot_[0-9]+_ground$")).ToArray();
            if(floors.Length!=32||markers.Count(m=>m.GameplayTags.Contains("plot-board"))!=32)throw new InvalidOperationException("Every plot needs an accessible native board");
            foreach(var marker in markers.Where(m=>!m.StableObjectId.StartsWith("plot_",StringComparison.Ordinal)&&m.ServerArchetypeId!="ground"&&m.ServerArchetypeId!="roadTile"&&m.gameObject.activeInHierarchy))
            {
                var renderers=marker.GetComponentsInChildren<Renderer>(true).Where(r=>r.enabled&&r.gameObject.activeInHierarchy&&!(r is ParticleSystemRenderer)).ToArray();if(renderers.Length==0)continue;
                Bounds b=renderers[0].bounds;foreach(var r in renderers.Skip(1))b.Encapsulate(r.bounds);
                foreach(var floor in floors){float x=floor["position"].Value<float>("x"),z=floor["position"].Value<float>("z"),hx=((float?)(floor["footprint"]?["x"])??14)/2,hz=((float?)(floor["footprint"]?["z"])??14)/2;
                    if(b.min.x<x+hx-.02f&&b.max.x>x-hx+.02f&&b.min.z<z+hz-.02f&&b.max.z>z-hz+.02f)throw new InvalidOperationException("Visible native object still crosses plot "+marker.StableObjectId+"/"+floor.Value<string>("id"));}
            }
        }
        [MenuItem("Realm of Ashes/Cities/Inventory residential relocation")]
        public static void Inventory()
        {
            if(EditorApplication.isPlayingOrWillChangePlaymode)throw new InvalidOperationException("Exit Play first");
            for(int i=0;i<UnityEngine.SceneManagement.SceneManager.sceneCount;i++)if(UnityEngine.SceneManagement.SceneManager.GetSceneAt(i).isDirty)throw new InvalidOperationException("Save open scenes first");
            Directory.CreateDirectory(Work);var output=new JArray();
            var catalog=new RoaRuntimeSectorCatalog();
            foreach(string id in Cities)
            {
                EditorSceneManager.OpenScene("Assets/Scenes/Kromka/Locations/"+id+".unity");
                var location=Object.FindFirstObjectByType<RoaUnityLocationScene>();
                if(location==null||location.LocationId!=id)throw new InvalidOperationException("Wrong city scene "+id);
                var ground=location.GroundRenderer.GetComponent<MeshFilter>();
                if(ground==null||ground.sharedMesh==null)throw new InvalidOperationException("Missing saved ground "+id);
                var height=new RoaMeshSurfaceHeight(ground.sharedMesh);var profile=catalog.Find(id);
                var grid=new JArray();
                for(int z=-72;z<=72;z+=2)for(int x=-72;x<=72;x+=2)
                {
                    Vector3 local=ground.transform.InverseTransformPoint(new Vector3(x,0,z));
                    if(!height.TryHeight(local.x,local.z,out float y))continue;
                    Vector3 p=ground.transform.TransformPoint(new Vector3(local.x,y,local.z));
                    var water=RoaSectorSurface.WaterAt(profile,x,z);
                    grid.Add(new JArray(x,z,p.y,water.Inside&&water.Height>p.y-.15f));
                }
                var objects=new JArray();
                foreach(var marker in location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true))
                {
                    var renderers=marker.GetComponentsInChildren<Renderer>(true).Where(r=>r.enabled&&r.gameObject.activeInHierarchy&&r.gameObject.name!="ResidentialFoundation"&&!(r is ParticleSystemRenderer)).ToArray();
                    var bounds=new Bounds(marker.transform.position,Vector3.zero);bool any=false;
                    foreach(var r in renderers){if(!any){bounds=r.bounds;any=true;}else bounds.Encapsulate(r.bounds);}
                    objects.Add(new JObject{{"id",marker.StableObjectId},{"model",marker.ServerArchetypeId},{"position",V(marker.transform.position)},
                        {"rotationY",marker.transform.eulerAngles.y*Mathf.Deg2Rad},{"scale",V(marker.transform.localScale)},
                        {"visible",any},{"min",V(bounds.min)},{"max",V(bounds.max)},
                        {"tags",new JArray(marker.GameplayTags)},{"renderers",renderers.Length}});
                }
                output.Add(new JObject{{"id",id},{"objects",objects},{"terrainGridStep",2},{"terrainGrid",grid}});
                catalog.ReleaseProfiles();
            }
            File.WriteAllText(Work+"/inventory.json",new JObject{{"schema","roa.cityHousingNativeInventory.v1"},{"cities",output}}.ToString());
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene,NewSceneMode.Single);
        }
        /// <summary>Explicit integration API. Caller owns approval, scene save and authored JSON publication.</summary>
        public static JObject ApplyReviewedPlan(RoaUnityLocationScene location,JObject plan,JObject stagedDefinition,Action<Object> saveMesh)
        {
            if(EditorApplication.isPlayingOrWillChangePlaymode)throw new InvalidOperationException("Exit Play first");
            if(location==null||plan.Value<string>("id")!=location.LocationId||stagedDefinition.Value<string>("id")!=location.LocationId)throw new InvalidOperationException("Wrong residential integration location");
            var markers=location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true).ToDictionary(m=>m.StableObjectId);
            var plots=markers.Values.Where(m=>System.Text.RegularExpressions.Regex.IsMatch(m.StableObjectId,"^plot_[0-9]+_ground$")).ToArray();
            if(plots.Length!=32)throw new InvalidOperationException("Preserve all 32 native plot descriptors");
            var ground=location.GroundRenderer.GetComponent<MeshFilter>();var heights=new RoaMeshSurfaceHeight(ground.sharedMesh);
            var result=new JArray();
            foreach(JObject move in plan["moves"])
            {
                string id=move.Value<string>("id");var marker=markers[id];
                var row=stagedDefinition["objects"].OfType<JObject>().Single(o=>o.Value<string>("id")==id);
                Vector3 nativeScale=marker.transform.localScale,rotation=marker.transform.eulerAngles;
                float baselineY=marker.transform.position.y-(marker.GetComponent<RoaTerrainPlacement>()?.GroundOffset??0);
                var target=move["to"];var p=new Vector3(target.Value<float>("x"),target.Value<float>("y"),target.Value<float>("z"));
                var from=move["from"];var previous=new Vector3(from.Value<float>("x"),from.Value<float>("y"),from.Value<float>("z"));
                var scale=move["nativeScale"];var expectedScale=new Vector3(scale.Value<float>("x"),scale.Value<float>("y"),scale.Value<float>("z"));
                if(Vector3.Distance(nativeScale,expectedScale)>.0001f||Quaternion.Angle(marker.transform.rotation,Quaternion.Euler(move["rotation"].Value<float>("x")*Mathf.Rad2Deg,move["rotation"].Value<float>("y")*Mathf.Rad2Deg,move["rotation"].Value<float>("z")*Mathf.Rad2Deg))>.05f)throw new InvalidOperationException("Native source scale or rotation changed: "+id);
                if(Vector2.Distance(new Vector2(marker.transform.position.x,marker.transform.position.z),new Vector2(previous.x,previous.z))>.02f&&Vector2.Distance(new Vector2(marker.transform.position.x,marker.transform.position.z),new Vector2(p.x,p.z))>.02f)throw new InvalidOperationException("Native source house moved after inventory: "+id);
                var bounds=move["bounds"];Vector3 lower=ground.transform.InverseTransformPoint(new Vector3(bounds.Value<float>("minX"),0,bounds.Value<float>("minZ"))),upper=ground.transform.InverseTransformPoint(new Vector3(bounds.Value<float>("maxX"),0,bounds.Value<float>("maxZ")));
                if(!heights.TryHeightRange(lower.x,upper.x,lower.z,upper.z,out float minimum,out float maximum))throw new InvalidOperationException("Missing exact native foundation terrain");
                if(maximum-minimum>move["ground"].Value<float>("maximumRelief")+.1f)throw new InvalidOperationException("Exact native ground relief exceeds planned foundation: "+id);
                p.y=ground.transform.TransformPoint(new Vector3(0,maximum,0)).y-move.Value<float>("nativeBottomOffset")+.015f;row["position"]=V(p);
                marker.transform.position=p;
                if(marker.transform.localScale!=nativeScale||marker.transform.eulerAngles!=rotation)throw new InvalidOperationException("Native house size/rotation changed");
                Bounds b=BoundsOf(marker);
                foreach(var plot in plots)
                {
                    var floor=stagedDefinition["objects"].OfType<JObject>().Single(o=>o.Value<string>("id")==plot.StableObjectId);
                    float x=floor["position"].Value<float>("x"),z=floor["position"].Value<float>("z");
                    float hx=((float?)(floor["footprint"]?["x"])??14f)/2,hz=((float?)(floor["footprint"]?["z"])??14f)/2;
                    if(Mathf.Abs(plot.transform.position.x-x)>.02f||Mathf.Abs(plot.transform.position.z-z)>.02f)throw new InvalidOperationException("Native plot anchor changed after reviewed plan");
                    if(b.min.x<x+hx+.99f&&b.max.x>x-hx-.99f&&b.min.z<z+hz+.99f&&b.max.z>z-hz-.99f)throw new InvalidOperationException("Measured house overlaps plot "+id+"/"+plot.StableObjectId);
                }
                Vector3 local=ground.transform.InverseTransformPoint(p);if(!heights.TryHeight(local.x,local.z,out float y))throw new InvalidOperationException("House has no saved ground");
                var placement=marker.GetComponent<RoaTerrainPlacement>()??marker.gameObject.AddComponent<RoaTerrainPlacement>();
                placement.GroundOffset=p.y-baselineY;
                marker.Configure(id,marker.ServerArchetypeId,marker.Role,row["tags"].Values<string>().ToArray(),marker.ServerAuthoritative,marker.BlocksMovement,marker.BlocksVision,marker.ProvidesLowCover);
                Foundation(marker,move,ground,heights,saveMesh);
                result.Add(new JObject{{"id",id},{"position",V(p)},{"nativeScalePreserved",true},{"allPlotsClear",true}});
            }
            foreach(JObject retire in plan["retire"])
            {
                var marker=markers[retire.Value<string>("id")];
                var row=stagedDefinition["objects"].OfType<JObject>().Single(o=>o.Value<string>("id")==marker.StableObjectId);
                if(row["entity"]!=null||row["interactive"]!=null||row["resource"]!=null||row["resourceType"]!=null||marker.ServerArchetypeId=="wastelandSettler")throw new InvalidOperationException("Cannot retire gameplay city actor");
                marker.Configure(marker.StableObjectId,marker.ServerArchetypeId,marker.Role,row["tags"].Values<string>().ToArray(),false,false,false);
                marker.gameObject.SetActive(false);
            }
            return new JObject{{"locationId",location.LocationId},{"moved",result},{"preservedPlots",plots.Length},{"saved",false},{"nativeGameplayAcceptance",false}};
        }
        static Bounds BoundsOf(KromkaPlacedObjectAuthoring marker)
        {
            var renderers=marker.GetComponentsInChildren<Renderer>(true).Where(r=>r.enabled&&r.gameObject.activeInHierarchy&&r.gameObject.name!="ResidentialFoundation").ToArray();
            if(renderers.Length==0)throw new InvalidOperationException("Native house has no renderers");
            Bounds b=renderers[0].bounds;foreach(var renderer in renderers.Skip(1))b.Encapsulate(renderer.bounds);return b;
        }
        static void Foundation(KromkaPlacedObjectAuthoring marker,JObject move,MeshFilter ground,RoaMeshSurfaceHeight heights,Action<Object> saveMesh)
        {
            if(saveMesh==null)throw new InvalidOperationException("Persist generated residential foundation meshes through the integration callback");
            var old=marker.transform.Find("ResidentialFoundation");if(old!=null)Object.DestroyImmediate(old.gameObject);
            var r=move["bounds"];float minX=r.Value<float>("minX"),maxX=r.Value<float>("maxX"),minZ=r.Value<float>("minZ"),maxZ=r.Value<float>("maxZ");
            float top=marker.transform.position.y+move.Value<float>("nativeBottomOffset")-.005f;
            Vector3[] world={new Vector3(minX,top,minZ),new Vector3(maxX,top,minZ),new Vector3(maxX,top,maxZ),new Vector3(minX,top,maxZ)};
            var bottom=new Vector3[4];
            for(int i=0;i<4;i++){Vector3 local=ground.transform.InverseTransformPoint(world[i]);if(!heights.TryHeight(local.x,local.z,out float y))throw new InvalidOperationException("Missing native foundation corner ground");bottom[i]=new Vector3(world[i].x,ground.transform.TransformPoint(new Vector3(local.x,y,local.z)).y-.16f,world[i].z);if(bottom[i].y>top+.03f)throw new InvalidOperationException("Ground exceeds planned foundation; refresh measured proposal");}
            var vertices=new List<Vector3>();var uv=new List<Vector2>();var indices=new List<int>();
            void Quad(Vector3 a,Vector3 b,Vector3 c,Vector3 d){int n=vertices.Count;vertices.Add(marker.transform.InverseTransformPoint(a));vertices.Add(marker.transform.InverseTransformPoint(b));vertices.Add(marker.transform.InverseTransformPoint(c));vertices.Add(marker.transform.InverseTransformPoint(d));float w=Vector3.Distance(a,d),h=Vector3.Distance(a,b);uv.Add(Vector2.zero);uv.Add(new Vector2(0,h));uv.Add(new Vector2(w,h));uv.Add(new Vector2(w,0));indices.AddRange(new[]{n,n+1,n+2,n,n+2,n+3});}
            Quad(world[0],world[3],world[2],world[1]);for(int i=0;i<4;i++){int j=(i+1)%4;Quad(world[i],world[j],bottom[j],bottom[i]);}
            var mesh=new Mesh{name=locationSafe(marker)+"_ResidentialFoundation"};mesh.SetVertices(vertices);mesh.SetUVs(0,uv);mesh.SetTriangles(indices,0);mesh.RecalculateNormals();mesh.RecalculateBounds();saveMesh(mesh);
            var go=new GameObject("ResidentialFoundation");go.transform.SetParent(marker.transform,false);go.AddComponent<MeshFilter>().sharedMesh=mesh;
            go.AddComponent<MeshRenderer>().sharedMaterial=AssetDatabase.LoadAssetAtPath<Material>("Assets/Art/Kromka/BunkerInteriors/BunkerWarmConcrete.mat")??throw new InvalidOperationException("Missing persisted foundation material");
            // Houses retain their already exported physical collision. This
            // ground-contact skirt is visual and never adds unsupported blockers.
        }
        static string locationSafe(KromkaPlacedObjectAuthoring marker)=>marker.GetComponentInParent<RoaUnityLocationScene>().LocationId+"_"+marker.StableObjectId;
    }
}
#endif
