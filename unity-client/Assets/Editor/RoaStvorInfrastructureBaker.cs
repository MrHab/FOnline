#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Kromka.Authoring;
using Kromka.EditorTools;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using Object=UnityEngine.Object;
namespace RealmOfAshes.EditorTools
{
    /// <summary>Reproducible Stvor infrastructure; saved terrain and protected gameplay are inputs.</summary>
    public static partial class RoaStvorInfrastructureBaker
    {
        const string ScenePath="Assets/Scenes/Kromka/Locations/sluiceCity.unity",Art="Assets/Art/Kromka/StvorInfrastructure",Work="D:/FOnline-work-runtime/stvor-infrastructure";
        static RoaUnityLocationScene location;static Transform infrastructure;static Mesh bundle;static int part;
        static JObject city,layout;static Dictionary<string,JObject> rows;static RoaMeshSurfaceHeight groundHeight;static Transform groundFrame;
        static RoaStvorInfrastructureGeometry.Materials materials;
        static readonly List<Light> lights=new List<Light>();static readonly List<Renderer> bulbs=new List<Renderer>();
        public static void RepairPavementsBatch()=>RepairPavementsBatch(false);
        public static void RepairNortheastPavementBatch()=>RepairPavementsBatch(true);
        static void RepairPavementsBatch(bool northeastOnly)
        {
            string folder=Work+(northeastOnly?"/ne-route-fix":"/pavement-fix");Directory.CreateDirectory(folder);
            try
            {
                if(EditorApplication.isPlayingOrWillChangePlaymode)throw new InvalidOperationException("Exit Play first");
                string repository=Path.GetFullPath(Path.Combine(Application.dataPath,"../..")),dataPath=repository+"/data/locations/sluiceCity.json",blueprintPath=repository+"/data/kromka/stvor-infrastructure-layout.json";
                city=JObject.Parse(File.ReadAllText(dataPath));layout=JObject.Parse(File.ReadAllText(blueprintPath));rows=((JArray)city["objects"]).OfType<JObject>().ToDictionary(r=>r.Value<string>("id"));
                JArray Functional()=>new JArray(rows.Values.OrderBy(r=>r.Value<string>("id"),StringComparer.Ordinal).Select(o=>new JObject(new[]{"id","position","rotation","scale","collision","collisionParts","entity","interactive"}.Where(k=>o[k]!=null).Select(k=>new JProperty(k,o[k].DeepClone())))));
                JArray Physical(JObject d)=>new JArray(((JArray)d["artifacts"]).OfType<JObject>().Where(a=>a.Value<bool?>("passable")==false).OrderBy(a=>a.Value<string>("id"),StringComparer.Ordinal).Select(a=>new JObject{{"id",a["id"]},{"bounds",a["colliderBounds"]},{"solids",a["solidFootprintsXZ"]}}));
                var functional=Functional();var physical=Physical(JObject.Parse(File.ReadAllText(Work+"/native-built.json")));
                File.Copy(ScenePath,folder+"/before.unity",true);File.Copy(dataPath,folder+"/before.json",true);File.Copy(Work+"/native-built.json",folder+"/before-native-built.json",true);
                var scene=EditorSceneManager.OpenScene(ScenePath);location=Object.FindFirstObjectByType<RoaUnityLocationScene>();infrastructure=location.transform.Find("StvorInfrastructure")??throw new InvalidOperationException("Saved infrastructure root absent");
                var ground=location.GroundRenderer.GetComponent<MeshFilter>();string terrainBefore=MeshHash(ground.sharedMesh);groundFrame=ground.transform;groundHeight=new RoaMeshSurfaceHeight(ground.sharedMesh);RoaStvorInfrastructureGeometry.SavedGround=new RoaStvorConformingPavement(ground.sharedMesh,groundFrame);
                string bundlePath=Art+"/InfrastructureGeometry.asset";bundle=AssetDatabase.LoadAssetAtPath<Mesh>(bundlePath);if(bundle==null)throw new InvalidOperationException("Saved infrastructure asset absent");part=AssetDatabase.LoadAllAssetsAtPath(bundlePath).Length;
                var first=Find(layout["pedestrianRoutes"].OfType<JObject>().First(r=>r.Value<string>("surface")!="existing-ground").Value<string>("id"));var existingMaterials=first.GetComponentsInChildren<MeshRenderer>(true).Select(r=>r.sharedMaterial).ToArray();
                materials=new RoaStvorInfrastructureGeometry.Materials{concrete=existingMaterials.First(m=>m.name.Contains("Stvor dry block concrete")),darkConcrete=existingMaterials.First(m=>m.name.Contains("Dark concrete joints"))};
                var selectedRoutes=layout["pedestrianRoutes"].OfType<JObject>().Where(r=>r.Value<string>("surface")!="existing-ground"&&(!northeastOnly||r.Value<string>("id")=="stvor_infra_walk_northeast")).ToArray();var selectedAprons=northeastOnly?new JObject[0]:layout["aprons"].OfType<JObject>().ToArray();
                var targetIds=new HashSet<string>(selectedRoutes.Concat(selectedAprons).Select(t=>t.Value<string>("id")));var oldMeshes=new HashSet<Mesh>();
                foreach(string id in targetIds)
                {
                    var marker=Find(id)??throw new InvalidOperationException("Missing saved paving "+id);
                    if(marker.BlocksMovement||marker.GetComponentsInChildren<Collider>(true).Any(c=>c.enabled&&!c.isTrigger))throw new InvalidOperationException("Repair may not modify a physical blocker "+id);
                    foreach(var filter in marker.GetComponentsInChildren<MeshFilter>(true))if(filter.sharedMesh!=null&&AssetDatabase.GetAssetPath(filter.sharedMesh)==bundlePath)oldMeshes.Add(filter.sharedMesh);
                    Object.DestroyImmediate(marker.gameObject);
                }
                foreach(var mesh in oldMeshes)Object.DestroyImmediate(mesh,true);
                foreach(JObject route in selectedRoutes)
                {
                    var holder=Holder(route.Value<string>("id"),Vector3.zero,0);if(!BuildRoadSeparatedRoute(holder,route))RoaStvorInfrastructureGeometry.Path(holder,route["points"].Select(P).ToArray(),route.Value<float>("width"),Height,materials,Save);Finish(holder,Existing(holder.name,"cargoStack"),"sidewalk");
                }
                foreach(JObject apron in selectedAprons)
                {
                    string id=apron.Value<string>("id");var holder=Holder(id,Vector3.zero,0);float x=apron.Value<float>("x"),z=apron.Value<float>("z"),hx=apron.Value<float>("width")/2,hz=apron.Value<float>("depth")/2,w=apron.Value<float>("apronWidth");
                    var corners=new[]{new Vector3(x-hx-w/2,0,z-hz-w/2),new Vector3(x+hx+w/2,0,z-hz-w/2),new Vector3(x+hx+w/2,0,z+hz+w/2),new Vector3(x-hx-w/2,0,z+hz+w/2),new Vector3(x-hx-w/2,0,z-hz-w/2)};
                    RoaStvorInfrastructureGeometry.Path(holder,corners,w,Height,materials,Save,false);Finish(holder,Existing(id,"cargoStack"),"apron");
                }
                if(!JToken.DeepEquals(functional,Functional()))throw new InvalidOperationException("Paving repair changed authoritative functional rows");
                if(MeshHash(ground.sharedMesh)!=terrainBefore)throw new InvalidOperationException("Paving repair changed saved terrain");
                city["objects"]=new JArray(rows.Values.OrderBy(r=>r.Value<string>("id"),StringComparer.Ordinal));location.RebuildIndex();File.WriteAllText(dataPath,city.ToString(Formatting.Indented)+"\n");AssetDatabase.SaveAssets();EditorSceneManager.MarkSceneDirty(scene);if(!EditorSceneManager.SaveScene(scene))throw new InvalidOperationException("Could not save pavement repair");
                EditorSceneManager.OpenScene(ScenePath);location=Object.FindFirstObjectByType<RoaUnityLocationScene>();RoaStvorInfrastructureEvidence.Write(ScenePath,dataPath,blueprintPath,location);
                var after=JObject.Parse(File.ReadAllText(Work+"/native-built.json"));if(!JToken.DeepEquals(physical,Physical(after)))throw new InvalidOperationException("Paving repair changed exact native physical blockers");
                File.WriteAllText(folder+"/result.json",new JObject{{"status","PASS"},{"replacedPavingRoots",targetIds.Count},{"savedTerrainUnchanged",true},{"functionalRowsUnchanged",true},{"nativeBlockingCollidersUnchanged",true},{"pavementContact",after["pavementContact"]}}.ToString());
                Debug.Log("[STVOR PAVEMENT REPAIR] PASS: exact saved triangle contact, unchanged terrain/functional rows/native blockers");EditorApplication.Exit(0);
            }
            catch(Exception e){File.WriteAllText(folder+"/result.json",new JObject{{"status","FAIL"},{"error",e.ToString()}}.ToString());Debug.LogException(e);EditorApplication.Exit(1);}
        }
        public static void RepairTowersBatch()=>RepairGuardStructures(true,false);
        public static void RepairGuardStructuresBatch()=>RepairGuardStructures(true,true);
        [MenuItem("Realm of Ashes/Stvor/Repair guard structures (keep editor open)")]
        public static void RepairGuardStructuresInEditor()=>RepairGuardStructures(false,true);
        static void RepairGuardStructures(bool batch,bool includeServiceStructures)
        {
            string folder=Work+"/guard-structure-fix";Directory.CreateDirectory(folder);
            try
            {
                if(EditorApplication.isPlayingOrWillChangePlaymode)throw new InvalidOperationException("Exit Play first");
                for(int i=0;i<UnityEngine.SceneManagement.SceneManager.sceneCount;i++)if(UnityEngine.SceneManagement.SceneManager.GetSceneAt(i).isDirty)throw new InvalidOperationException("Save open scenes first");
                string repository=Path.GetFullPath(Path.Combine(Application.dataPath,"../..")),dataPath=repository+"/data/locations/sluiceCity.json",blueprintPath=repository+"/data/kromka/stvor-infrastructure-layout.json";
                city=JObject.Parse(File.ReadAllText(dataPath));layout=JObject.Parse(File.ReadAllText(blueprintPath));rows=((JArray)city["objects"]).OfType<JObject>().ToDictionary(r=>r.Value<string>("id"));
                var towerIds=new HashSet<string>(layout["towers"].Select(t=>t.Value<string>("id")));
                var services=layout["artifacts"].OfType<JObject>().Where(t=>includeServiceStructures&&(new[]{"checkpoint","powerhouse","electrical-service"}.Contains(t.Value<string>("kind"))||t.Value<string>("id")=="stvor_infra_switchgear")).ToArray();
                var changed=new HashSet<string>(towerIds.Concat(services.Select(t=>t.Value<string>("id"))));
                string protectedBefore=ProtectedRows(changed.Contains);
                JArray UnchangedGeometry(JObject d)=>new JArray(((JArray)d["artifacts"]).OfType<JObject>().Where(a=>!changed.Contains(a.Value<string>("id"))).OrderBy(a=>a.Value<string>("id"),StringComparer.Ordinal).Select(a=>a.DeepClone()));
                var unchangedGeometry=UnchangedGeometry(JObject.Parse(File.ReadAllText(Work+"/native-built.json")));
                File.Copy(ScenePath,folder+"/before.unity",true);File.Copy(dataPath,folder+"/before.json",true);File.Copy(Work+"/native-built.json",folder+"/before-native-built.json",true);
                var scene=EditorSceneManager.OpenScene(ScenePath);location=Object.FindFirstObjectByType<RoaUnityLocationScene>();infrastructure=location.transform.Find("StvorInfrastructure")??throw new InvalidOperationException("Saved infrastructure root absent");
                var ground=location.GroundRenderer.GetComponent<MeshFilter>();string terrainBefore=MeshHash(ground.sharedMesh);groundFrame=ground.transform;groundHeight=new RoaMeshSurfaceHeight(ground.sharedMesh);
                string bundlePath=Art+"/InfrastructureGeometry.asset";bundle=AssetDatabase.LoadAssetAtPath<Mesh>(bundlePath);if(bundle==null)throw new InvalidOperationException("Saved infrastructure asset absent");part=AssetDatabase.LoadAllAssetsAtPath(bundlePath).Length;
                var savedMaterials=AssetDatabase.LoadAllAssetsAtPath(bundlePath).OfType<Material>().ToArray();
                Material Mat(string name)=>savedMaterials.Single(m=>m.name.Contains(name));
                materials=new RoaStvorInfrastructureGeometry.Materials{concrete=Mat("Stvor dry block concrete"),darkConcrete=Mat("Dark concrete joints"),metal=Mat("Uprava blue steel"),lightMetal=Mat("Galvanized steel"),amber=Mat("Warm lamp lens"),sign=Mat("Infrastructure sign text"),font=AssetDatabase.LoadAssetAtPath<Font>(Art+"/InfrastructureSignFont.ttf")};
                materials.glass=savedMaterials.FirstOrDefault(m=>m.name.Contains("Sealed infrastructure glass"));if(materials.glass==null){materials.glass=new Material(Shader.Find("Universal Render Pipeline/Lit")){name="Sealed infrastructure glass",color=new Color(.19f,.29f,.31f,1)};materials.glass.SetFloat("_Smoothness",.82f);materials.glass.SetFloat("_Metallic",.15f);Save(materials.glass);}
                var controller=infrastructure.GetComponent<RoaStvorInfrastructureLighting>()??throw new InvalidOperationException("Missing saved lighting circuit");
                var controllerState=new SerializedObject(controller);
                bool IsChanged(Component component)=>component!=null&&changed.Contains(component.GetComponentInParent<KromkaPlacedObjectAuthoring>()?.StableObjectId??"");
                lights.Clear();bulbs.Clear();
                var fixtureArray=controllerState.FindProperty("fixtures");for(int i=0;i<fixtureArray.arraySize;i++){var light=fixtureArray.GetArrayElementAtIndex(i).objectReferenceValue as Light;if(light!=null&&!IsChanged(light))lights.Add(light);}
                var bulbArray=controllerState.FindProperty("bulbs");for(int i=0;i<bulbArray.arraySize;i++){var bulb=bulbArray.GetArrayElementAtIndex(i).objectReferenceValue as Renderer;if(bulb!=null&&!IsChanged(bulb))bulbs.Add(bulb);}
                // Only generated mesh subassets belonging to selected roots are retired.
                var oldMeshes=new HashSet<Mesh>();
                foreach(string id in changed)
                {
                    var marker=Find(id)??throw new InvalidOperationException("Missing repair target "+id);
                    foreach(var filter in marker.GetComponentsInChildren<MeshFilter>(true))if(filter.sharedMesh!=null&&AssetDatabase.GetAssetPath(filter.sharedMesh)==bundlePath)oldMeshes.Add(filter.sharedMesh);
                }
                foreach(JObject tower in layout["towers"])BuildGuardTower(tower);
                foreach(var spec in services.OrderBy(t=>t.Value<string>("kind")=="electrical-service"?2:t.Value<string>("id")=="stvor_infra_switchgear"?1:0))
                {
                    string id=spec.Value<string>("id"),kind=spec.Value<string>("kind");var old=Find(id);Vector3 position=old.transform.position;Quaternion rotation=old.transform.rotation;
                    if(id=="stvor_infra_switchgear")
                    {
                        var houseSpec=layout["artifacts"].OfType<JObject>().Single(a=>a.Value<string>("id")=="stvor_infra_powerhouse");RoaStvorInfrastructureGeometry.MountElectricalCabinet(old.gameObject,Find("stvor_infra_powerhouse").transform,houseSpec,materials,Save);Finish(old.gameObject,Existing(id,"cargoStack"),kind);continue;
                    }
                    Object.DestroyImmediate(old.gameObject);var holder=Holder(id,position,rotation.eulerAngles.y);
                    if(kind=="checkpoint")RoaStvorInfrastructureGeometry.Checkpoint(holder,spec,Height,materials,Save);
                    else if(kind=="powerhouse")RoaStvorInfrastructureGeometry.Powerhouse(holder,spec,materials,Save);
                    else
                    {
                        var pole=Find("stvor_infra_powerpole_18").transform;var house=Find("stvor_infra_powerhouse").transform;Vector3 head=house.TransformPoint(new Vector3(-1.75f,4.7f,-1.25f));
                        RoaStvorInfrastructureGeometry.ElectricalService(holder,pole.position+Vector3.up*6.28f,head,Find("stvor_infra_switchgear").transform.position,Find("stvor_infra_backup_generator").transform.position,Find("stvor_infra_transformer").transform.position,Height,materials,Save,house);
                    }
                    if(kind=="checkpoint"||kind=="powerhouse")
                    {
                        RoaStvorInfrastructureGeometry.Footing(holder,spec.Value<float>("width")/2,spec.Value<float>("depth")/2,Height,materials,Save);
                        AddFixture(holder,new Vector3(0,spec.Value<float>("height")-.65f,spec.Value<float>("depth")/2+.32f),11,2.5f);
                    }
                    Finish(holder,Existing(id,"cargoStack"),kind);
                }
                foreach(var mesh in oldMeshes)Object.DestroyImmediate(mesh,true);
                controller.Configure(lights.ToArray(),bulbs.ToArray());
                if(lights.Count!=40)throw new InvalidOperationException("Repair changed municipal fixture count "+lights.Count);
                if(ProtectedRows(changed.Contains)!=protectedBefore)throw new InvalidOperationException("Repair changed unrelated authored rows");
                if(MeshHash(ground.sharedMesh)!=terrainBefore)throw new InvalidOperationException("Repair changed saved terrain");
                city["objects"]=new JArray(rows.Values.OrderBy(r=>r.Value<string>("id"),StringComparer.Ordinal));location.RebuildIndex();File.WriteAllText(dataPath,city.ToString(Formatting.Indented)+"\n");AssetDatabase.SaveAssets();EditorSceneManager.MarkSceneDirty(scene);if(!EditorSceneManager.SaveScene(scene))throw new InvalidOperationException("Could not save guard structures");
                EditorSceneManager.OpenScene(ScenePath);location=Object.FindFirstObjectByType<RoaUnityLocationScene>();ground=location.GroundRenderer.GetComponent<MeshFilter>();groundFrame=ground.transform;groundHeight=new RoaMeshSurfaceHeight(ground.sharedMesh);
                RoaStvorInfrastructureEvidence.Write(ScenePath,dataPath,blueprintPath,location);
                var after=JObject.Parse(File.ReadAllText(Work+"/native-built.json"));if(!JToken.DeepEquals(unchangedGeometry,UnchangedGeometry(after)))throw new InvalidOperationException("Repair changed unrelated saved geometry");
                var towerEvidence=InspectGuardTowers();
                File.WriteAllText(folder+"/result.json",new JObject{{"status","PASS"},{"replacedTowers",8},{"repairedServiceStructures",services.Length},{"savedTerrainUnchanged",true},{"unrelatedRowsAndGeometryUnchanged",true},{"fixtures",40},{"towers",towerEvidence}}.ToString());
                Debug.Log("[STVOR GUARD STRUCTURE REPAIR] PASS: standalone towers, inward ladders, independent grounded feet; unrelated content unchanged");if(batch)EditorApplication.Exit(0);
            }
            catch(Exception e){File.WriteAllText(folder+"/result.json",new JObject{{"status","FAIL"},{"error",e.ToString()}}.ToString());Debug.LogException(e);if(batch)EditorApplication.Exit(1);}
        }
        static void BuildGuardTower(JObject spec)
        {
            string id=spec.Value<string>("id");var old=Find(id);if(old!=null)Object.DestroyImmediate(old.gameObject);
            float x=spec.Value<float>("x"),z=spec.Value<float>("z");var holder=Holder(id,new Vector3(x,Height(x,z),z),spec.Value<float>("yaw"));
            RoaStvorInfrastructureTowerGeometry.Build(holder,materials.concrete,materials.metal,materials.lightMetal,Height,Save);
            AddFixture(holder,new Vector3(-.8f,6.25f,-.8f),12,2.4f);
            var row=Existing(id,"scrapWatchTower");row["name"]="Караульная вышка";row["authoredConstruction"]="stvor-guard-tower";
            if(row["urbanPlacement"] is JObject urban)urban["support"]="four-grounded-footings";
            Finish(holder,row,"tower");
        }
        static JArray InspectGuardTowers()
        {
            var result=new JArray();var wallRenderers=location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true).Where(m=>m.StableObjectId.StartsWith("wall_",StringComparison.Ordinal)&&m.gameObject.activeInHierarchy).SelectMany(m=>m.GetComponentsInChildren<MeshRenderer>(true)).Where(r=>r.enabled&&r.gameObject.activeInHierarchy).ToArray();var walls=location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true).Where(m=>m.StableObjectId.StartsWith("wall_",StringComparison.Ordinal)&&m.gameObject.activeInHierarchy).SelectMany(m=>m.GetComponentsInChildren<Collider>(true)).Where(c=>c.enabled&&!c.isTrigger).ToArray();
            foreach(JObject spec in layout["towers"])
            {
                var holder=Find(spec.Value<string>("id")).gameObject;Bounds envelope=BoundsOf(holder);var inward=spec.Value<string>("id").Contains("north")?Vector3.back:spec.Value<string>("id").Contains("south")?Vector3.forward:spec.Value<string>("id").Contains("west")?Vector3.right:Vector3.left;
                float inwardDot=Vector3.Dot(holder.transform.right,inward);if(inwardDot<.999f)throw new InvalidOperationException("Tower ladder faces outside city "+holder.name);
                float minimumWallClearance=float.PositiveInfinity;int wallIntersections=0;
                foreach(var wall in walls){var bounds=wall.bounds;float dx=Mathf.Max(0,Mathf.Max(envelope.min.x-bounds.max.x,bounds.min.x-envelope.max.x)),dz=Mathf.Max(0,Mathf.Max(envelope.min.z-bounds.max.z,bounds.min.z-envelope.max.z));minimumWallClearance=Mathf.Min(minimumWallClearance,Mathf.Sqrt(dx*dx+dz*dz));if(envelope.Intersects(bounds))wallIntersections++;}
                int renderedWallIntersections=0;float minimumRenderedWallClearance=float.PositiveInfinity;foreach(var wall in wallRenderers){var bounds=wall.bounds;float dx=Mathf.Max(0,Mathf.Max(envelope.min.x-bounds.max.x,bounds.min.x-envelope.max.x)),dz=Mathf.Max(0,Mathf.Max(envelope.min.z-bounds.max.z,bounds.min.z-envelope.max.z));minimumRenderedWallClearance=Mathf.Min(minimumRenderedWallClearance,Mathf.Sqrt(dx*dx+dz*dz));if(envelope.Intersects(bounds))renderedWallIntersections++;}
                if(wallIntersections!=0||renderedWallIntersections!=0)throw new InvalidOperationException("Tower intersects concrete wall/coping geometry "+holder.name);
                if(holder.GetComponentsInChildren<MeshFilter>(true).Any(f=>AssetDatabase.GetAssetPath(f.sharedMesh)!=Art+"/InfrastructureGeometry.asset"))throw new InvalidOperationException("Native mast remains "+holder.name);
                var deck=holder.transform.Find("CompleteGuardDeck").GetComponent<Renderer>().bounds;var roof=holder.transform.Find("GuardCanopy").GetComponent<Renderer>().bounds;float clearance=roof.min.y-deck.max.y;if(clearance<2.1f)throw new InvalidOperationException("Insufficient canopy clearance");
                var frameMesh=holder.transform.Find("IndependentGuardTowerFrame").GetComponent<MeshFilter>().sharedMesh;var railVertices=frameMesh.vertices.Where(v=>v.x>1.23f&&v.x<1.31f&&v.y>4.6f&&v.y<5.45f&&Mathf.Abs(v.z)<1).ToArray();float opening=railVertices.Where(v=>v.z>0).Min(v=>v.z)-railVertices.Where(v=>v.z<0).Max(v=>v.z);var ladderMesh=holder.transform.Find("InwardAccessLadder").GetComponent<MeshFilter>().sharedMesh;float ladderWidth=ladderMesh.bounds.size.z;if(opening<ladderWidth+.1f)throw new InvalidOperationException("Railing opening is narrower than ladder");
                int ladderBraceIntersections=0;var vertices=frameMesh.vertices;var indices=frameMesh.triangles;for(int i=0;i<indices.Length;i+=3){var a=vertices[indices[i]];var b=vertices[indices[i+1]];var c=vertices[indices[i+2]];if(Mathf.Min(a.y,Mathf.Min(b.y,c.y))<3.9f&&Mathf.Max(a.x,Mathf.Max(b.x,c.x))>1.27f&&Mathf.Min(a.z,Mathf.Min(b.z,c.z))<.45f&&Mathf.Max(a.z,Mathf.Max(b.z,c.z))>-.45f)ladderBraceIntersections++;}if(ladderBraceIntersections!=0)throw new InvalidOperationException("Frame crosses inward ladder access");
                var feet=new JArray();foreach(Transform child in holder.transform)if(child.name.StartsWith("TowerFoot_",StringComparison.Ordinal))
                {
                    var box=child.GetComponents<BoxCollider>()[0];var bounds=box.bounds;var center=bounds.center;float h=Height(center.x,center.z),low=float.PositiveInfinity,high=float.NegativeInfinity;foreach(float dx in new[]{-.23f,0,.23f})foreach(float dz in new[]{-.23f,0,.23f}){float sample=Height(center.x+dx,center.z+dz);low=Mathf.Min(low,sample);high=Mathf.Max(high,sample);}if(bounds.min.y>low-.1f||bounds.max.y<high)throw new InvalidOperationException("Tower foundation floats or is buried "+holder.name);
                    feet.Add(new JObject{{"center",V(center)},{"bottom",bounds.min.y},{"top",bounds.max.y},{"savedGroundAtCenter",h},{"savedGroundMinimum",low},{"savedGroundMaximum",high}});
                }
                if(feet.Count!=4)throw new InvalidOperationException("Tower does not have four separate footings");
                result.Add(new JObject{{"id",holder.name},{"position",V(holder.transform.position)},{"yaw",holder.transform.eulerAngles.y},{"ladderInwardDot",inwardDot},{"wallVolumeIntersections",wallIntersections},{"minimumWallClearanceXZ",minimumWallClearance},{"renderedWallVolumeIntersections",renderedWallIntersections},{"minimumRenderedWallClearanceXZ",minimumRenderedWallClearance},{"ladderWidth",ladderWidth},{"actualRailingOpening",opening},{"ladderBraceIntersections",ladderBraceIntersections},{"canopyClearance",clearance},{"nativeMastAbsent",true},{"feet",feet}});
            }
            return result;
        }
        public static void RunBatch(){try{Build();Debug.Log("[STVOR INFRASTRUCTURE] SAVED; independent gameplay/visual acceptance still required");EditorApplication.Exit(0);}catch(Exception e){File.WriteAllText(Work+"/bake-error.txt",e.ToString());Debug.LogException(e);EditorApplication.Exit(1);}}
        [MenuItem("Realm of Ashes/Stvor/Build city infrastructure")]
        public static void Build()
        {
            if(EditorApplication.isPlayingOrWillChangePlaymode)throw new InvalidOperationException("Exit Play first");
            for(int i=0;i<UnityEngine.SceneManagement.SceneManager.sceneCount;i++)if(UnityEngine.SceneManagement.SceneManager.GetSceneAt(i).isDirty)throw new InvalidOperationException("Save open scenes first");
            Directory.CreateDirectory(Work);string repository=Path.GetFullPath(Path.Combine(Application.dataPath,"../.."));string dataPath=repository+"/data/locations/sluiceCity.json",blueprintPath=repository+"/data/kromka/stvor-infrastructure-layout.json";
            city=JObject.Parse(File.ReadAllText(dataPath));layout=JObject.Parse(File.ReadAllText(blueprintPath));if(city.Value<string>("id")!="sluiceCity"||layout.Value<string>("schema")!="roa.stvorInfrastructure.v1")throw new InvalidOperationException("Wrong infrastructure source");
            rows=((JArray)city["objects"]).OfType<JObject>().ToDictionary(r=>r.Value<string>("id"));
            var changed=new HashSet<string>(layout["walls"].Concat(layout["towers"]).Concat(layout["guards"]).Select(r=>r.Value<string>("id")));
            bool Own(string id)=>id.StartsWith("stvor_infra_",StringComparison.Ordinal)||changed.Contains(id);
            string protectedBefore=ProtectedRows(Own);var scene=EditorSceneManager.OpenScene(ScenePath);location=Object.FindFirstObjectByType<RoaUnityLocationScene>();
            foreach(string oldId in rows.Keys.Where(id=>id.StartsWith("stvor_infra_",StringComparison.Ordinal)).ToArray())rows.Remove(oldId);
            var ground=location.GroundRenderer.GetComponent<MeshFilter>();string terrainBefore=MeshHash(ground.sharedMesh);groundFrame=ground.transform;groundHeight=new RoaMeshSurfaceHeight(ground.sharedMesh);
            RoaStvorInfrastructureGeometry.SavedGround=new RoaStvorConformingPavement(ground.sharedMesh,groundFrame);
            // Bind the actual saved mesh only. Do not call terrain projection,
            // a world generator, a preview catalog, or a road builder here.
            if(ground.GetComponent<RoaSectorSurface>()==null)throw new InvalidOperationException("Expected saved indexed Stvor surface");
            if(!AssetDatabase.IsValidFolder(Art))AssetDatabase.CreateFolder("Assets/Art/Kromka","StvorInfrastructure");
            string bundlePath=Art+"/InfrastructureGeometry.asset";bundle=AssetDatabase.LoadAssetAtPath<Mesh>(bundlePath);part=0;
            foreach(var marker in location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true).Where(m=>m.StableObjectId.StartsWith("stvor_infra_",StringComparison.Ordinal)).ToArray())Object.DestroyImmediate(marker.gameObject);
            foreach(var marker in location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true).Where(m=>layout["walls"].Any(w=>w.Value<string>("id")==m.StableObjectId)).ToArray())Object.DestroyImmediate(marker.gameObject);
            var previous=location.transform.Find("StvorInfrastructure");if(previous!=null)Object.DestroyImmediate(previous.gameObject);
            infrastructure=new GameObject("StvorInfrastructure").transform;infrastructure.SetParent(location.transform,false);
            if(bundle==null){bundle=new Mesh{name="StvorInfrastructure"};AssetDatabase.CreateAsset(bundle,bundlePath);}else foreach(var asset in AssetDatabase.LoadAllAssetsAtPath(bundlePath))if(asset!=bundle)Object.DestroyImmediate(asset,true);
            lights.Clear();bulbs.Clear();materials=MakeMaterials();
            foreach(JObject wall in layout["walls"])
            {
                string id=wall.Value<string>("id");if(!wall["spans"].Any()){Retire(id);continue;}
                Vector3 a=P(wall["from"]),b=P(wall["to"]),center=(a+b)/2;center.y=Height(center.x,center.z);
                var holder=Holder(id,center,0);RoaStvorInfrastructureGeometry.Wall(holder,wall,Height,materials,Save);
                Finish(holder,Existing(id,"scrapWallSegment"),"wall");
            }
            foreach(JObject tower in layout["towers"])BuildGuardTower(tower);
            foreach(JObject spec in layout["artifacts"])
            {
                string id=spec.Value<string>("id"),kind=spec.Value<string>("kind");float x=spec.Value<float>("x"),z=spec.Value<float>("z");
                float y=Height(x,z);float width=spec.Value<float?>("width")??.5f,depth=spec.Value<float?>("depth")??.5f;
                if(kind=="checkpoint"||kind=="powerhouse"||kind=="transformer")y=RangeMax(x,z,Mathf.Max(width,depth)/2+.12f,Mathf.Max(width,depth)/2+.12f)+.035f;
                if(kind=="transformer"&&spec.Value<string>("supportBuilding") is string supportBuilding)
                {
                    var house=Find(supportBuilding).transform;
                    var seated=house.TransformPoint(new Vector3(spec["supportLocal"].Value<float>("x"),.09f,spec["supportLocal"].Value<float>("z")));
                    x=seated.x;y=seated.y;z=seated.z;
                }
                var holder=Holder(id,new Vector3(x,y,z),spec.Value<float?>("yaw")??0);
                if(kind=="checkpoint")RoaStvorInfrastructureGeometry.Checkpoint(holder,spec,Height,materials,Save);
                else if(kind=="powerhouse")RoaStvorInfrastructureGeometry.Powerhouse(holder,spec,materials,Save);
                else if(kind=="transformer")RoaStvorInfrastructureGeometry.Transformer(holder,materials,Save);
                else if(kind=="electrical-service")
                {
                    var pole=Find("stvor_infra_powerpole_18").transform;var house=Find("stvor_infra_powerhouse").transform;
                    Vector3 head=house.TransformPoint(new Vector3(-1.75f,4.7f,-1.25f));
                    RoaStvorInfrastructureGeometry.ElectricalService(holder,pole.position+Vector3.up*6.28f,head,Find("stvor_infra_switchgear").transform.position,Find("stvor_infra_backup_generator").transform.position,Find("stvor_infra_transformer").transform.position,Height,materials,Save,house);
                }
                else Native(holder,spec.Value<string>("prefab"),kind);
                if(kind=="powerpole")RoaStvorInfrastructureGeometry.PoleHardware(holder,materials,Save);
                if(kind=="checkpoint"||kind=="powerhouse")
                {RoaStvorInfrastructureGeometry.Footing(holder,width/2,depth/2,Height,materials,Save);AddFixture(holder,new Vector3(0,spec.Value<float>("height")-.65f,depth/2+.32f),11,2.5f);}
                if(kind=="lamp"){AddFixture(holder,new Vector3(0,spec.Value<float>("lightHeight"),2.1f),spec.Value<float>("range"),spec.Value<float>("intensity"));RoaStvorInfrastructureGeometry.LampConnection(holder,materials,Save);}
                if(id=="stvor_infra_switchgear")RoaStvorInfrastructureGeometry.MountElectricalCabinet(holder,Find("stvor_infra_powerhouse").transform,layout["artifacts"].OfType<JObject>().Single(a=>a.Value<string>("id")=="stvor_infra_powerhouse"),materials,Save);
                var row=Existing(id,"cargoStack");if(spec["prefab"]!=null)row["nativePrefab"]=spec["prefab"].DeepClone();Finish(holder,row,kind);
            }
            foreach(JObject cable in layout["cables"])
            {
                string id="stvor_infra_cable_"+cable.Value<string>("id");var a=Find(cable.Value<string>("from"));var b=Find(cable.Value<string>("to"));if(a==null||b==null)throw new InvalidOperationException("Missing cable anchor");
                var holder=Holder(id,Vector3.zero,0);for(int line=0;line<3;line++){Vector3 from=a.transform.position+new Vector3((line-1)*.65f,6.28f,0),to=b.transform.position+new Vector3((line-1)*.65f,6.28f,0);RoaStvorInfrastructureGeometry.Cable(holder,from,to,materials.metal,Save);}Finish(holder,Existing(id,"cargoStack"),"cable");
            }
            foreach(JObject route in layout["pedestrianRoutes"])
            {
                if(route.Value<string>("surface")=="existing-ground"){RetireExistingGroundRoute(route);continue;}string id=route.Value<string>("id");var holder=Holder(id,Vector3.zero,0);
                if(!BuildRoadSeparatedRoute(holder,route))RoaStvorInfrastructureGeometry.Path(holder,route["points"].Select(P).ToArray(),route.Value<float>("width"),Height,materials,Save);Finish(holder,Existing(id,"cargoStack"),"sidewalk");
            }
            foreach(JObject apron in layout["aprons"])
            {
                string id=apron.Value<string>("id");var holder=Holder(id,Vector3.zero,0);float x=apron.Value<float>("x"),z=apron.Value<float>("z"),hx=apron.Value<float>("width")/2,hz=apron.Value<float>("depth")/2,w=apron.Value<float>("apronWidth");
                var corners=new[]{new Vector3(x-hx-w/2,0,z-hz-w/2),new Vector3(x+hx+w/2,0,z-hz-w/2),new Vector3(x+hx+w/2,0,z+hz+w/2),new Vector3(x-hx-w/2,0,z+hz+w/2),new Vector3(x-hx-w/2,0,z-hz-w/2)};
                RoaStvorInfrastructureGeometry.Path(holder,corners,w,Height,materials,Save,false);Finish(holder,Existing(id,"cargoStack"),"apron");
            }
            foreach(JObject guard in layout["guards"])
            {
                var row=rows[guard.Value<string>("id")];float x=guard.Value<float>("x"),z=guard.Value<float>("z");row["position"]=V(new Vector3(x,RoaAuthoredWalkFloor.HeightAt(x,z,Height(x,z)),z));row["surfaceSourcePosition"]=V(new Vector3(x,0,z));row["rotation"]=V(new Vector3(0,guard.Value<float>("yaw")*Mathf.Deg2Rad,0));
                if(row["entity"]?["guardPost"] is JObject post){post["x"]=x;post["z"]=z;}
            }
            var lighting=infrastructure.gameObject.AddComponent<RoaStvorInfrastructureLighting>();lighting.Configure(lights.ToArray(),bulbs.ToArray());
            city["infrastructureArchitecture"]=new JObject{{"schema","roa.stvorInfrastructure.v1"},{"layout","data/kromka/stvor-infrastructure-layout.json"}};
            city["objects"]=new JArray(rows.Values.OrderBy(r=>r.Value<string>("id"),StringComparer.Ordinal));KromkaNpcSceneSync.SyncScene(scene,city,true);location.RebuildIndex();Physics.SyncTransforms();
            if(ProtectedRows(Own)!=protectedBefore)throw new InvalidOperationException("Infrastructure modified a protected plot/building/NPC/service row");
            if(MeshHash(ground.sharedMesh)!=terrainBefore)throw new InvalidOperationException("Infrastructure modified terrain");
            File.WriteAllText(dataPath,city.ToString(Formatting.Indented)+"\n");AssetDatabase.SaveAssets();EditorSceneManager.MarkSceneDirty(scene);if(!EditorSceneManager.SaveScene(scene))throw new InvalidOperationException("Could not save infrastructure");
            EditorSceneManager.OpenScene(ScenePath);location=Object.FindFirstObjectByType<RoaUnityLocationScene>();if(MeshHash(location.GroundRenderer.GetComponent<MeshFilter>().sharedMesh)!=terrainBefore)throw new InvalidOperationException("Saved terrain changed");
            RoaStvorInfrastructureEvidence.Write(ScenePath,dataPath,blueprintPath,location);
            File.WriteAllText(Work+"/saved.json",new JObject{{"status","SAVED"},{"terrainUnchanged",true},{"protectedRowsUnchanged",true},{"nativeAccepted",false},{"lightingFixtures",lights.Count},{"plots",32},{"towers",8}}.ToString());
        }
        static GameObject Holder(string id,Vector3 p,float yaw){var go=new GameObject(id);go.transform.SetParent(infrastructure,false);go.transform.SetPositionAndRotation(p,Quaternion.Euler(0,yaw,0));return go;}
        static KromkaPlacedObjectAuthoring Find(string id)=>location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true).FirstOrDefault(m=>m.StableObjectId==id);
        static JObject Existing(string id,string model)=>rows.TryGetValue(id,out var old)?(JObject)old.DeepClone():new JObject{{"id",id},{"name",id},{"model",model}};
        static string ProtectedRows(Func<string,bool> own)=>new JArray(rows.Values.Where(r=>!own(r.Value<string>("id"))).OrderBy(r=>r.Value<string>("id"),StringComparer.Ordinal)).ToString(Formatting.None);
        static float Height(float x,float z){var local=groundFrame.InverseTransformPoint(new Vector3(x,0,z));if(!groundHeight.TryHeight(local.x,local.z,out float y))throw new InvalidOperationException("No saved ground at "+x+","+z);return groundFrame.TransformPoint(new Vector3(local.x,y,local.z)).y;}
        static float RangeMax(float x,float z,float halfX,float halfZ){float highest=float.NegativeInfinity;for(float dx=-halfX;dx<=halfX+.01f;dx+=Mathf.Min(.5f,halfX))for(float dz=-halfZ;dz<=halfZ+.01f;dz+=Mathf.Min(.5f,halfZ))highest=Mathf.Max(highest,Height(x+dx,z+dz));return highest;}
        static void Save(Object asset){asset.name="Infrastructure_"+part++ +"_"+asset.name;AssetDatabase.AddObjectToAsset(asset,bundle);}
        static JObject V(Vector3 v)=>new JObject{{"x",Math.Round(v.x,3)},{"y",Math.Round(v.y,3)},{"z",Math.Round(v.z,3)}};
        static Vector3 P(JToken p)=>new Vector3(p.Value<float>("x"),0,p.Value<float>("z"));
        static Bounds BoundsOf(GameObject go){var rs=go.GetComponentsInChildren<Renderer>(true).Where(r=>r.enabled&&r.gameObject.activeSelf&&!(r is ParticleSystemRenderer)).ToArray();if(rs.Length==0)throw new InvalidOperationException("No rendered geometry "+go.name);Bounds b=rs[0].bounds;foreach(var r in rs.Skip(1))b.Encapsulate(r.bounds);return b;}
        static void Finish(GameObject holder,JObject row,string kind)
        {
            string id=row.Value<string>("id");var placement=holder.GetComponent<RoaTerrainPlacement>()??holder.AddComponent<RoaTerrainPlacement>();placement.GroundOffset=holder.transform.position.y;
            bool blocks=KromkaWalkCollision.BlocksWalking(holder);var tags=(row["tags"]?.Values<string>()??Enumerable.Empty<string>()).Concat(new[]{"city-kit","municipal-detail","stvor-infrastructure"}).Where(t=>!t.StartsWith("urban-retired",StringComparison.Ordinal)).Distinct().ToArray();
            if(kind=="sidewalk"||kind=="apron")tags=tags.Concat(new[]{"keep-visible-surface"}).Distinct().ToArray();
            var marker=holder.GetComponent<KromkaPlacedObjectAuthoring>()??holder.AddComponent<KromkaPlacedObjectAuthoring>();marker.Configure(id,row.Value<string>("model"),"structure",tags,false,blocks,blocks);
            (holder.GetComponent<RoaUnityLocationObject>()??holder.AddComponent<RoaUnityLocationObject>()).Configure(id);row["position"]=V(holder.transform.position);row["surfaceSourcePosition"]=V(new Vector3(holder.transform.position.x,0,holder.transform.position.z));row["rotation"]=V(holder.transform.eulerAngles*Mathf.Deg2Rad);row["scale"]=V(holder.transform.localScale);row["tags"]=new JArray(tags);row["collision"]=blocks?"solid":"none";row["vision"]=new JObject{{"blocks",blocks}};row.Remove("collisionParts");row.Remove("footprint");
            foreach(var prop in KromkaWorldSceneExporter.ExportedCollision(marker,row).Properties())row[prop.Name]=prop.Value.DeepClone();row["infrastructureKind"]=kind;row["unityAuthored"]=true;
            if(row["urbanPlacement"] is JObject urban){urban["active"]=true;urban["tags"]=new JArray(tags.Where(t=>t.StartsWith("urban-",StringComparison.Ordinal)));}
            rows[id]=row;
        }
        static void Retire(string id)
        {
            var row=rows[id];row["collision"]="none";row.Remove("collisionParts");row["vision"]=new JObject{{"blocks",false}};row["tags"]=new JArray((row["tags"]?.Values<string>()??Enumerable.Empty<string>()).Concat(new[]{"urban-retired","stvor-infrastructure"}).Distinct());row["urbanPlacement"]=new JObject{{"active",false},{"kind","retired-municipal-detail"},{"reason","stvor-infrastructure-open-gate"},{"tags",new JArray("urban-retired")}};
            var holder=Holder(id,new Vector3(row["position"].Value<float>("x"),row["position"].Value<float>("y"),row["position"].Value<float>("z")),0);var marker=holder.AddComponent<KromkaPlacedObjectAuthoring>();marker.Configure(id,row.Value<string>("model"),"structure",row["tags"].Values<string>().ToArray(),false,false,false);holder.AddComponent<RoaUnityLocationObject>().Configure(id);holder.SetActive(false);
        }
        static void Native(GameObject holder,string name,string kind)
        {
            string path=AssetDatabase.FindAssets(name+" t:Prefab",new[]{"Assets/Synty/PolygonApocalypse/Prefabs"}).Select(AssetDatabase.GUIDToAssetPath).Single(p=>Path.GetFileNameWithoutExtension(p)==name);var prefab=AssetDatabase.LoadAssetAtPath<GameObject>(path);var visual=(GameObject)PrefabUtility.InstantiatePrefab(prefab,holder.scene);visual.transform.SetParent(holder.transform,false);
            if((visual.transform.localScale-prefab.transform.localScale).sqrMagnitude>1e-8f)throw new InvalidOperationException("Native scale changed");var bounds=BoundsOf(visual);float bottom=bounds.min.y-holder.transform.position.y;visual.transform.localPosition+=Vector3.up*-bottom;PrefabUtility.RecordPrefabInstancePropertyModifications(visual.transform);
            foreach(var collider in visual.GetComponentsInChildren<Collider>(true)){collider.enabled=false;PrefabUtility.RecordPrefabInstancePropertyModifications(collider);}
            if(kind=="lamp"||kind=="powerpole"){var capsule=holder.AddComponent<CapsuleCollider>();capsule.radius=.16f;capsule.height=kind=="lamp"?6.4f:6.3f;capsule.center=new Vector3(0,capsule.height/2,0);}
            else foreach(var shape in KromkaSiteBuilder.Slice(path,prefab,-bottom)){var box=holder.AddComponent<BoxCollider>();box.center=shape.Center+Vector3.up*-bottom;box.size=shape.Size;}
        }
        static void AddFixture(GameObject root,Vector3 local,float range,float intensity)
        {
            var bulb=RoaStvorInfrastructureGeometry.Bulb(root,local,materials.amber,Save);bulbs.Add(bulb.GetComponent<Renderer>());var lamp=new GameObject("Warm service light");lamp.transform.SetParent(root.transform,false);lamp.transform.localPosition=local+Vector3.down*.1f;var light=lamp.AddComponent<Light>();light.type=LightType.Point;light.color=new Color(1,.76f,.43f);light.intensity=intensity;light.range=range;light.shadows=LightShadows.None;lights.Add(light);
        }
        static RoaStvorInfrastructureGeometry.Materials MakeMaterials()
        {
            Material Lit(string name,Color color){var material=new Material(Shader.Find("Universal Render Pipeline/Lit")){name=name,color=color};material.SetFloat("_Smoothness",.12f);Save(material);return material;}
            var m=new RoaStvorInfrastructureGeometry.Materials();m.concrete=new Material(AssetDatabase.LoadAssetAtPath<Material>("Assets/Resources/RealmOfAshes/StvorFormworkConcreteBody.mat")){name="Stvor dry block concrete"};m.concrete.color=new Color(.76f,.76f,.7f);m.concrete.SetFloat("_Smoothness",.08f);Save(m.concrete);
            m.darkConcrete=Lit("Dark concrete joints",new Color(.28f,.3f,.29f));m.metal=Lit("Uprava blue steel",new Color(.12f,.25f,.3f));m.metal.SetFloat("_Metallic",.35f);m.lightMetal=Lit("Galvanized steel",new Color(.48f,.52f,.49f));m.lightMetal.SetFloat("_Metallic",.55f);m.glass=Lit("Sealed infrastructure glass",new Color(.19f,.29f,.31f,1));m.glass.SetFloat("_Smoothness",.82f);m.glass.SetFloat("_Metallic",.15f);m.amber=Lit("Warm lamp lens",new Color(1,.83f,.43f));m.amber.EnableKeyword("_EMISSION");m.amber.SetColor("_EmissionColor",new Color(1,.67f,.27f)*.3f);
            const string fontPath=Art+"/InfrastructureSignFont.ttf";if(AssetDatabase.LoadAssetAtPath<Font>(fontPath)==null&&!AssetDatabase.CopyAsset("Assets/Resources/RealmUi/Fonts/NotoSans.ttf",fontPath))throw new InvalidOperationException("Could not create persistent infrastructure sign font");
            var importer=(TrueTypeFontImporter)AssetImporter.GetAtPath(fontPath);string glyphs=new string(("СТВОР ГИДРОУЗЕЛ УПРАВА МАСТЕРСКИЕ СЕВЕР ЮГ ВОСТОК ЗАПАД СЛУЖЕБНЫЙ ЭНЕРГОУЗЕЛ • 0123456789").Distinct().OrderBy(c=>c).ToArray());
            if(importer.fontTextureCase!=FontTextureCase.CustomSet||importer.fontSize!=64||importer.customCharacters!=glyphs){importer.fontTextureCase=FontTextureCase.CustomSet;importer.fontSize=64;importer.customCharacters=glyphs;importer.includeFontData=false;importer.fontReferences=Array.Empty<Font>();importer.SaveAndReimport();}
            m.font=AssetDatabase.LoadAssetAtPath<Font>(fontPath);m.sign=new Material(Shader.Find("Realm of Ashes/Siege One Sided Text")){name="Infrastructure sign text"};m.sign.SetTexture("_MainTex",m.font.material.mainTexture);m.sign.SetColor("_Color",Color.white);Save(m.sign);return m;
        }
        static string MeshHash(Mesh mesh){using var stream=new MemoryStream();using var writer=new BinaryWriter(stream);foreach(var v in mesh.vertices){writer.Write(v.x);writer.Write(v.y);writer.Write(v.z);}foreach(int i in mesh.triangles)writer.Write(i);using var hash=SHA256.Create();return Convert.ToBase64String(hash.ComputeHash(stream.ToArray()));}
    }
}
#endif
