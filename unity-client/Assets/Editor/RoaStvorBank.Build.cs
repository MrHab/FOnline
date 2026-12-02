#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using Kromka.Authoring;
using Kromka.EditorTools;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using Object=UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    public static partial class RoaStvorBank
    {
        const string Art="Assets/Art/Kromka/StvorBank";
        static Mesh bundle;static int serial;static JArray bankRows;
        static Material steel,dark,concrete,amber,white;
        static void Save(Object asset){asset.name="StvorBank_"+(serial++)+"_"+asset.name;AssetDatabase.AddObjectToAsset(asset,bundle);}
        static Material Material(string name,Color color,float metal=0){var m=new Material(Shader.Find("Universal Render Pipeline/Lit")){name=name,color=color};m.SetFloat("_Metallic",metal);m.SetFloat("_Smoothness",.23f);Save(m);return m;}
        static GameObject Root(Transform parent,string id,Vector3 at){var o=new GameObject(id);o.transform.SetParent(parent,false);o.transform.position=at;return o;}
        static GameObject Native(Transform parent,string name,Vector3 bottom,float yaw=0,Quaternion? tilt=null)
        {
            string path=AssetDatabase.FindAssets(name+" t:Prefab",new[]{NativeRoot}).Select(AssetDatabase.GUIDToAssetPath).Single(p=>Path.GetFileNameWithoutExtension(p)==name);
            var asset=AssetDatabase.LoadAssetAtPath<GameObject>(path);var o=(GameObject)PrefabUtility.InstantiatePrefab(asset,parent.gameObject.scene);o.transform.SetParent(parent,false);o.transform.rotation=tilt??Quaternion.Euler(0,yaw,0);
            Need((o.transform.localScale-Vector3.one).sqrMagnitude<.00001f,"Native asset is not unit scale "+name);var b=BoundsOf(o);o.transform.position+=bottom-new Vector3(b.center.x,b.min.y,b.center.z);
            foreach(var c in o.GetComponentsInChildren<Collider>(true))c.enabled=false;PrefabUtility.RecordPrefabInstancePropertyModifications(o.transform);return o;
        }
        static void ColliderBounds(GameObject holder,GameObject visual){var points=visual.GetComponentsInChildren<MeshFilter>(true).Where(f=>f.sharedMesh!=null).SelectMany(f=>f.sharedMesh.vertices.Select(v=>holder.transform.InverseTransformPoint(f.transform.TransformPoint(v)))).ToArray();var b=new Bounds(points[0],Vector3.zero);foreach(var p in points)b.Encapsulate(p);var box=holder.AddComponent<BoxCollider>();box.center=b.center;box.size=b.size;}
        static JObject Row(GameObject root,string name,bool solid,string[] tags=null,JObject interactive=null)
        {
            string[] all=new[]{"city-kit","stvor-bank"}.Concat(tags??Array.Empty<string>()).ToArray();
            var marker=root.AddComponent<KromkaPlacedObjectAuthoring>();marker.Configure(root.name,"cargoStack",interactive==null?"structure":"container",all,false,solid,solid);
            root.AddComponent<RoaUnityLocationObject>().Configure(root.name);
            var row=new JObject{["id"]=root.name,["name"]=name,["model"]="cargoStack",["unityAuthored"]=true,["position"]=V(root.transform.position),["rotation"]=V(root.transform.eulerAngles*Mathf.Deg2Rad),["scale"]=V(root.transform.localScale),["tags"]=new JArray(all),["collision"]=solid?"solid":"none",["vision"]=new JObject{["blocks"]=solid}};
            if(interactive!=null)row["interactive"]=interactive;
            if(solid)foreach(var p in KromkaWorldSceneExporter.ExportedCollision(marker,row).Properties())row[p.Name]=p.Value.DeepClone();return row;
        }
        static JObject Point(float x,float y,float z,float width,float depth)=>new JObject{["x"]=x,["y"]=y,["z"]=z,["tx"]=(x+width/2)/2-.5f,["tz"]=(z+depth/2)/2-.5f};
        static JObject Transition(string id,string name,string to,string entry,float x,float y,float z,float width,float depth){var p=Point(x,y,z,width,depth);p["id"]=id;p["type"]="location";p["label"]=name;p["to"]=to;p["entryKey"]=entry;p["radius"]=1.5f;p["auto"]=false;return p;}
        [MenuItem("Realm of Ashes/Stvor/Build underground bank (save)")]
        public static void BuildBank()=>BuildBankCore(false);
        [MenuItem("Realm of Ashes/Stvor/Resume interrupted bank build (preserve live copy)")]
        public static void ResumeBank()=>BuildBankCore(true);
        static void BuildBankCore(bool retry)
        {
            Need(!EditorApplication.isPlayingOrWillChangePlaymode,"Exit Play first");var cityScene=SceneManager.GetActiveScene();Need(cityScene.path==CityScene,"Open Stvor first");Need(!cityScene.isDirty||retry,"Unsaved city edits must be preserved first");Directory.CreateDirectory(Work);
            string backup=Work+"/before-"+DateTime.UtcNow.ToString("yyyyMMdd-HHmmss");Directory.CreateDirectory(backup);File.Copy(CityScene,backup+"/city.unity");var cityFile=Repository+"/data/locations/sluiceCity.json";File.Copy(cityFile,backup+"/city.json");if(File.Exists(BankScene))File.Copy(BankScene,backup+"/bank.unity");
            Need(EditorSceneManager.SaveScene(cityScene,backup+"/live.unity",true),"Cannot preserve current city");var city=JObject.Parse(File.ReadAllText(cityFile));
            var location=cityScene.GetRootGameObjects().SelectMany(r=>r.GetComponentsInChildren<RoaUnityLocationScene>(true)).Single();var filter=location.GroundRenderer.GetComponent<MeshFilter>();var terrain=filter.sharedMesh;var soil=new RoaMeshSurfaceHeight(terrain.vertices.Select(filter.transform.TransformPoint).ToArray(),terrain.triangles);
            float Height(float x,float z){Need(soil.TryHeight(x,z,out float h),"No entrance soil");return h;}
            Need(soil.TryHeightRange(-31.4f,-26.1f,32.35f,35.15f,out float low,out float high),"No entrance ground range");float top=high+.025f;
            if(!AssetDatabase.IsValidFolder(Art))AssetDatabase.CreateFolder("Assets/Art/Kromka","StvorBank");bundle=AssetDatabase.LoadAssetAtPath<Mesh>(Art+"/Geometry.asset");serial=0;
            if(bundle==null){bundle=new Mesh{name="StvorBank"};AssetDatabase.CreateAsset(bundle,Art+"/Geometry.asset");}else foreach(var a in AssetDatabase.LoadAllAssetsAtPath(Art+"/Geometry.asset").Where(a=>a!=bundle))Object.DestroyImmediate(a,true);
            steel=Material("Vault enamel steel",new Color(.21f,.31f,.32f),.65f);dark=Material("Vault graphite",new Color(.085f,.11f,.12f),.55f);concrete=Material("Bank concrete",new Color(.54f,.55f,.49f));amber=Material("Bank caution brass",new Color(.78f,.52f,.18f),.55f);white=Material("Bank sign enamel",new Color(.92f,.92f,.82f));
            string Protected(JObject d)=>new JArray(d["objects"].OfType<JObject>().Where(r=>!RemovedStorage(r)&&!r.Value<string>("id").StartsWith("stvor_bank_",StringComparison.Ordinal)).OrderBy(r=>r.Value<string>("id"),StringComparer.Ordinal)).ToString();string before=Protected(city);
            foreach(var m in location.GetComponentsInChildren<RoaUnityLocationObject>(true).Where(m=>m.ObjectId=="bank_vault"||m.ObjectId=="capital_storage_uprava"||m.ObjectId.StartsWith("stvor_bank_",StringComparison.Ordinal)).ToArray())Object.DestroyImmediate(m.gameObject);
            var exterior=Root(location.transform,"stvor_bank_entrance",new Vector3(-28.75f,top,33.75f));var b=new RoaStvorInfrastructureGeometry.Builder(exterior,Save);
            // Compact entrance to the municipal bunker, clear of the civic apron.
            var approach=Root(location.transform,"stvor_bank_approach",exterior.transform.position);var paving=new RoaStvorInfrastructureGeometry.Builder(approach,Save);
            paving.Box("Grounded concrete entrance foundation",new Vector3(0,-(top-low)/2,0),new Vector3(5.25f,top-low+.08f,2.75f),concrete,false,.025f);
            Native(exterior.transform,"SM_Bld_Bunker_Wall_Concrete_x2_01",new Vector3(-28.75f,top,35));
            foreach(float x in new[]{-31.25f,-26.25f})Native(exterior.transform,"SM_Bld_Bunker_Wall_Concrete_x1_01",new Vector3(x,top,33.75f),90);
            Native(exterior.transform,"SM_Bld_Bunker_Wall_Concrete_Door_01",new Vector3(-28.75f,top,32.5f));
            foreach(var n in exterior.GetComponentsInChildren<MeshFilter>(true).Select(f=>f.gameObject).ToArray())ColliderBounds(n,n);
            foreach(float x in new[]{-30f,-27.5f})Native(exterior.transform,"SM_Bld_Bunker_Ceiling_Concrete_01",new Vector3(x,top+3,33.75f));
            var rampA=new Vector3(-29.6f,Height(-29.6f,29.5f)+.018f,29.5f);var rampB=new Vector3(-27.9f,Height(-27.9f,29.5f)+.018f,29.5f);
            var originalRamp=new[]{rampA,new Vector3(-29.6f,top,32.55f),new Vector3(-27.9f,top,32.55f),rampA,new Vector3(-27.9f,top,32.55f),rampB};
            var conformedRamp=ConformingApproachTriangles(terrain,filter.transform,originalRamp,out _);for(int i=0;i<conformedRamp.Length;i+=3)paving.WorldTriangle(conformedRamp[i],conformedRamp[i+1],conformedRamp[i+2],concrete);
            b.Box("Bank enamel sign backing",new Vector3(0,2.62f,-1.41f),new Vector3(2.55f,.48f,.06f),steel,false,.025f);b.Flush();foreach(var piece in paving.Flush()){piece.AddComponent<RoaAuthoredWalkFloor>();piece.AddComponent<MeshCollider>().sharedMesh=piece.GetComponent<MeshFilter>().sharedMesh;}
            // Walk height and the MeshCollider share the conformed visual triangles.
            // Keep the foundation box; retain the old averaged ramp box disabled.
            var footing=approach.AddComponent<BoxCollider>();footing.center=new Vector3(0,-(top-low)/2,0);footing.size=new Vector3(5.25f,top-low+.08f,2.75f);
            var ramp=Root(approach.transform,"Bank access ramp collision",(rampA+rampB+new Vector3(-29.6f,top,32.55f)+new Vector3(-27.9f,top,32.55f))/4-Vector3.up*.03f);var along=new Vector3(0,top-(rampA.y+rampB.y)/2,3.05f);ramp.transform.rotation=Quaternion.LookRotation(along,Vector3.up);var legacyRampBox=ramp.AddComponent<BoxCollider>();legacyRampBox.size=new Vector3(1.7f,.06f,along.magnitude);legacyRampBox.enabled=false; // exact visual MeshCollider above replaces the averaged plane
            approach.AddComponent<RoaTerrainPlacement>().GroundOffset=top;
            exterior.AddComponent<RoaTerrainPlacement>().GroundOffset=top;
            Sign(exterior.transform,"БАНК",new Vector3(0,2.62f,-1.455f),.12f);
            var facadeLight=Native(exterior.transform,"SM_Prop_Light_Industrial_Wall_01",new Vector3(-28.75f,top+2.88f,32.27f));AddLight(facadeLight.transform,new Vector3(0,0,0),new Color(1,.84f,.55f),.08f,2.5f);
            RoaStvorBankEntranceClosure.CompleteShell(exterior.transform);
            var rows=city["objects"].OfType<JObject>().Where(r=>!RemovedStorage(r)&&!r.Value<string>("id").StartsWith("stvor_bank_",StringComparison.Ordinal)).ToList();rows.Add(Row(exterior,"Банк Управы — вход в бункер",true));rows.Add(Row(approach,"Пологий подход к банку",false,new[]{"keep-visible-surface"}));city["objects"]=new JArray(rows.OrderBy(r=>r.Value<string>("id"),StringComparer.Ordinal));Need(Protected(city)==before,"Unrelated city rows changed");
            city["cityPlan"]["bank"]["interiorLocationId"]="stvorBank";city["entryFromBank"]=Point(-29,Height(-29,29)+.1f,29,160,160);var transitions=city["transitions"] as JArray??new JArray();foreach(var t in transitions.OfType<JObject>().Where(t=>t.Value<string>("to")=="stvorBank").ToArray())t.Remove();transitions.Add(Transition("stvor_bank_entry","Банк Управы: подземное хранилище","stvorBank","entryFromStvor",-29,top,31,160,160));city["transitions"]=transitions;
            location.RebuildIndex();Need(filter.sharedMesh==terrain,"City terrain changed");AssetDatabase.SaveAssets();File.WriteAllText(cityFile,city.ToString()+"\n");EditorSceneManager.MarkSceneDirty(cityScene);Need(EditorSceneManager.SaveScene(cityScene),"Cannot save city");
            var bankScene=EditorSceneManager.NewScene(NewSceneSetup.EmptyScene,NewSceneMode.Additive);SceneManager.SetActiveScene(bankScene);
            try{BuildInterior(bankScene);}
            finally{SceneManager.SetActiveScene(cityScene);EditorSceneManager.CloseScene(bankScene,true);}
            var settings=EditorBuildSettings.scenes.ToList();if(!settings.Any(s=>s.path==BankScene))settings.Add(new EditorBuildSettingsScene(BankScene,true));else settings.Find(s=>s.path==BankScene).enabled=true;EditorBuildSettings.scenes=settings.ToArray();
            AssetDatabase.SaveAssets();File.WriteAllText(Work+"/saved.json",new JObject{["status"]="SAVED_REQUIRES_RUNTIME_ACCEPTANCE",["backup"]=backup,["cityTerrainPreserved"]=true,["unrelatedCityRowsPreserved"]=true,["entranceFloor"]=top,["entranceSoilRange"]=new JArray(low,high),["oldStreetStorageRemoved"]=true,["bankScene"]=BankScene,["storageLedger"]="uprava"}.ToString());Debug.Log("[STVOR BANK] Saved city entrance and native bunker, old street chest removed");
        }
        static bool RemovedStorage(JObject r)=>new[]{"bank_vault","capital_storage_uprava"}.Contains(r.Value<string>("id"));
        static void Sign(Transform parent,string caption,Vector3 at,float size,float yaw=0)
        {
            bool vault=caption=="ЛИЧНОЕ ХРАНИЛИЩЕ";
            if(vault)at=new Vector3(-4,3.8f,1.25f);
            float width=caption=="БАНК"?2.55f:vault?2.2f:caption.StartsWith("ПОДЪЁМ",StringComparison.Ordinal)?2.35f:3.2f;
            var hosts=parent.parent.GetComponentsInChildren<MeshFilter>(true).Where(f=>f.sharedMesh!=null&&f.GetComponent<Renderer>()!=null&&f.GetComponent<Renderer>().enabled&&!f.GetComponentsInParent<Transform>().Any(t=>t.name==RoaMountedSign.RootName)).ToArray();
            RoaMountedSign.Create(parent,caption,at,yaw,width,vault?.45f:caption=="БАНК"?.48f:.38f,Save,hosts);
        }
        static void AddLight(Transform parent,Vector3 local,Color color,float intensity,float range){var go=new GameObject("Powered bank light");go.transform.SetParent(parent,false);go.transform.localPosition=local;var l=go.AddComponent<Light>();l.type=LightType.Point;l.color=color;l.intensity=intensity;l.range=range;l.shadows=LightShadows.None;}
        static void BuildInterior(Scene scene)
        {
            const float roomWidth = 15f;
            const float roomDepth = 20f;
            var root=Root(null,"KromkaLocation_stvorBank",Vector3.zero);var location=root.AddComponent<RoaUnityLocationScene>();var author=root.AddComponent<KromkaLocationAuthoring>();var content=Root(root.transform,"StaticContent_EDITABLE",Vector3.zero);var dynamic=Root(root.transform,"DynamicAnchors_EDITABLE",Vector3.zero);var arrival=Root(dynamic.transform,"PlayerArrival",new Vector3(0,.1f,-6));arrival.AddComponent<KromkaSpawnAuthoring>().Configure("stvorBank-arrival",KromkaSpawnKind.PlayerArrival,"",1);
            author.ConfigureIdentity("stvorBank","Банк Створа",KromkaLocationKind.StoryComplex,KromkaMacroRegion.NorthernSluices);author.ConfigurePresentation("underground_municipal_bank","bunker",0,new[]{"bank","bunker","safe"});author.ConfigureRoots(content.transform,dynamic.transform,arrival.transform,arrival.transform);bankRows=new JArray();
            var floor=Root(content.transform,"stvor_bank_floor",Vector3.zero);
            for(int x=0;x<6;x++)for(int z=0;z<8;z++)Native(floor.transform,"SM_Bld_Bunker_Concrete_Floor_01",new Vector3(-6.25f+x*2.5f,-.25f,-8.75f+z*2.5f));
            // Imported GPU meshes remain untouched and need no CPU read access.
            // The persisted readable foundation supplies exact walking heights.
            var subfloor=Root(content.transform,"Ground_EDITABLE",new Vector3(0,-.255f,0));var floorBuilder=new RoaStvorInfrastructureGeometry.Builder(subfloor,Save);var ground=floorBuilder.Box("Service floor",Vector3.zero,new Vector3(roomWidth,.5f,roomDepth),concrete,true,0);ground.AddComponent<RoaAuthoredWalkFloor>();floorBuilder.Flush();location.Configure("stvorBank",null,ground.GetComponent<Renderer>(),true);bankRows.Add(Row(floor,"Бетонный пол банка",false,new[]{"keep-visible-surface"}));
            var walls=Root(content.transform,"stvor_bank_shell",Vector3.zero);
            for(int y=0;y<2;y++){
                for(int z=0;z<8;z++)foreach(float x in new[]{-7.5f,7.5f})Native(walls.transform,"SM_Bld_Bunker_Wall_Concrete_x1_01",new Vector3(x,y*3,-8.75f+z*2.5f),90);
                for(int x=0;x<6;x++)foreach(float z in new[]{-10f,10f})Native(walls.transform,"SM_Bld_Bunker_Wall_Concrete_x1_01",new Vector3(-6.25f+x*2.5f,y*3,z),z<0?180:0);
            }
            foreach(var mf in walls.GetComponentsInChildren<MeshFilter>(true))ColliderBounds(mf.gameObject,mf.gameObject);bankRows.Add(Row(walls,"Двойные бетонные стены бункера",true,new[]{"camera-cutaway","camera-cutaway-renderer:SM_Bld_Bunker_Wall_Concrete_x1_01"}));
            var roof=Root(content.transform,"stvor_bank_roof",Vector3.zero);
            for(int x=0;x<6;x++)for(int z=0;z<8;z++)Native(roof.transform,"SM_Bld_Bunker_Ceiling_Concrete_01",new Vector3(-6.25f+x*2.5f,6,-8.75f+z*2.5f));bankRows.Add(Row(roof,"Перекрытие подземного банка",false,new[]{"roof","roof-cutaway","interior-ceiling"}));
            var vault=Root(content.transform,"stvor_bank_vault",new Vector3(0,0,7.8f));var ring=Native(vault.transform,"SM_Bld_Bunker_Hatch_Round_01",new Vector3(0,.34f,9.65f),0,Quaternion.Euler(90,0,0));
            // The imported item is a frame. A real closed toothed steel leaf fills it.
            var vb=new RoaStvorInfrastructureGeometry.Builder(vault,Save);vb.WorldCollider("Vault door collision",new Vector3(0,3,9.37f),new Vector3(5.32f,5.32f,.65f),Vector3.right);
            Gear(vault.transform,new Vector3(0,3,9.24f),1.53f,1.73f,.28f,steel,16);Gear(vault.transform,new Vector3(0,3,9.06f),1.23f,1.23f,.08f,dark,32);Gear(vault.transform,new Vector3(0,3,9.0f),1.1f,1.1f,.07f,steel,32);
            foreach(int i in Enumerable.Range(0,12)){float a=i*Mathf.PI/6;var at=new Vector3(Mathf.Cos(a),3+Mathf.Sin(a),8.94f);vb.WorldBox("Vault face bolt",at,new Vector3(.1f,.1f,.07f),Vector3.right,amber,false,.02f);}
            foreach(float x in new[]{-1.68f,1.68f})foreach(float y in new[]{2.1f,3.9f})vb.WorldBox("Vault radial locking bolt",new Vector3(x,y,9.24f),new Vector3(.5f,.14f,.19f),Vector3.right,amber,false,.025f);
            vb.WorldBox("Vault central wheel hub",new Vector3(0,3,8.74f),new Vector3(.24f,.24f,.37f),Vector3.right,amber,false,.035f);
            foreach(int i in Enumerable.Range(0,6)){float a=i*Mathf.PI/3;vb.WorldBeam(new Vector3(0,3,8.58f),new Vector3(.52f*Mathf.Cos(a),3+.52f*Mathf.Sin(a),8.58f),.055f,amber);}Gear(vault.transform,new Vector3(0,3,8.58f),.57f,.57f,.045f,amber,32,.47f);vb.Flush();Sign(vault.transform,"ЛИЧНОЕ ХРАНИЛИЩЕ",new Vector3(0,5.7f,1.25f),.072f);
            var vaultRow=Row(vault,"Личное хранилище Управы",true,new[]{"interactive","personal-storage","vault"},new JObject{["kind"]="container",["role"]="storage",["containerType"]="storage",["storageFaction"]="uprava"});
            vaultRow["playerCollision"] = "solid";
            bankRows.Add(vaultRow);
            var exit=Root(content.transform,"stvor_bank_exit_door",Vector3.zero);Native(exit.transform,"SM_Bld_Bunker_Wall_Concrete_Door_01",new Vector3(0,0,-9.84f),180);Sign(exit.transform,"ПОДЪЁМ В СТВОР",new Vector3(0,3.5f,-9.56f),.085f,180);Sign(exit.transform,"БАНК · УРОВЕНЬ −1",new Vector3(0,4.5f,-9.52f),.1f,180);bankRows.Add(Row(exit,"Дверь банковского подъёмника",false));
            // Administrative furnishings at the sides; the central axis stays open.
            Prop(content.transform,"bank_registry","SM_Prop_Desk_02",new Vector3(-4.5f,0,-.5f),90,"Стол учёта банковских ячеек");Prop(content.transform,"bank_registry_chair","SM_Prop_Chair_Metal_01",new Vector3(-5.7f,0,-.5f),90,"Стул служащего");
            foreach(var shelf in new[]{(id:"bank_archive_-1",z:1f),(id:"bank_archive_2",z:3.5f),(id:"bank_archive_5",z:6f)})Prop(content.transform,shelf.id,"SM_Prop_WorkShelf_01",new Vector3(-6.75f,0,shelf.z),90,"Архив банковских документов");
            foreach(var chair in new[]{(id:"bank_waiting_-4",z:-1f),(id:"bank_waiting_-2",z:1f)})Prop(content.transform,chair.id,"SM_Prop_Chair_Metal_01",new Vector3(5.9f,0,chair.z),270,"Место ожидания");
            var engineering=Root(content.transform,"stvor_bank_engineering",Vector3.zero);
            foreach(float z in new[]{-7.5f,-2.5f,2.5f,7.5f}){
                foreach(float x in new[]{-3.75f,3.75f}){var lamp=Native(engineering.transform,"SM_Prop_Light_Flurecent_01",new Vector3(x,5.4f,z));lamp.transform.position+=Vector3.up*(6-BoundsOf(lamp).max.y);AddLight(lamp.transform,lamp.transform.InverseTransformPoint(BoundsOf(lamp).center-Vector3.up*.12f),new Color(.8f,.9f,1),2.2f,11);PrefabUtility.RecordPrefabInstancePropertyModifications(lamp.transform);}
                for(int x=0;x<6;x++){var wire=Native(engineering.transform,"SM_Prop_Bunker_RoofWire_01",new Vector3(-6.25f+x*2.5f,5.3f,z));wire.transform.position+=Vector3.up*(6-BoundsOf(wire).max.y);PrefabUtility.RecordPrefabInstancePropertyModifications(wire.transform);}
            }
            for(int z=0;z<8;z++)Native(engineering.transform,"SM_Prop_Bunker_WallPipe_01",new Vector3(6.927f,3.8f,-8.75f+z*2.5f),90);
            bankRows.Add(Row(engineering,"Освещение и инженерные линии банка",false));
            HideInteriorOverhead(content.transform);
            RenderSettings.ambientMode=AmbientMode.Flat;RenderSettings.ambientLight=new Color(.34f,.39f,.42f);RenderSettings.ambientIntensity=1;RenderSettings.fog=false;RenderSettings.skybox=null;RenderSettings.reflectionIntensity=.25f;
            location.RebuildIndex();var definition=new JObject{["schema"]="realm.location.v1",["version"]=1,["id"]="stvorBank",["name"]="Банк Створа",["seed"]=327317814,["kind"]="interior",["safe"]=true,["pvpMode"]="peaceful",["enemyCap"]=0,["spawnCount"]=0,["allowGlobalMapExit"]=false,["runtimeMode"]="unity-authored",["macroRegion"]="northern_sluices",["ground"]=new JObject{["preset"]="wet_concrete"},["map"]=new JObject{["width"]=roomWidth,["depth"]=roomDepth,["origin"]="center"},["grid"]=new JObject{["step"]=2},["spawn"]=Point(0,.1f,-6,roomWidth,roomDepth),["entryFromStvor"]=Point(0,.1f,-6,roomWidth,roomDepth),["entryFromWorld"]=Point(0,.1f,-6,roomWidth,roomDepth),["transitions"]=new JArray(Transition("stvor_bank_exit","Выход в Створ","sluiceCity","entryFromBank",0,.1f,-8,roomWidth,roomDepth)),["objects"]=new JArray(bankRows.OrderBy(r=>r.Value<string>("id"),StringComparer.Ordinal)),["containers"]=new JArray(),["unityScene"]=BankScene,["worldRevision"]="kromka-1"};
            definition["indoor"]=true;definition["underground"]=true;definition["ambientProfile"]="automated-command-bunker";
            definition["visualProfile"]=new JObject{["id"]="stvor-bank-interior",["sunIntensityScale"]=.2f,["fillIntensityScale"]=.4f,["hemiIntensityScale"]=.45f,["skyDay"]="#17232b",["skyNight"]="#17232b",["fogDensityDay"]=0,["fogDensityNight"]=0,["groundDay"]="#a0a7a1",["groundDayMix"]=0,["groundNight"]="#a0a7a1",["postTint"]="#edf2f1",["postContrast"]=6,["postSaturation"]=-6};
            AssetDatabase.SaveAssets();Need(EditorSceneManager.SaveScene(scene,BankScene),"Could not save bank scene");File.WriteAllText(Repository+"/data/locations/stvorBank.json",definition.ToString()+"\n");
        }
        static void Prop(Transform parent,string id,string prefab,Vector3 at,float yaw,string name){var o=Root(parent,id,at);var n=Native(o.transform,prefab,at,yaw);ColliderBounds(o,n);bankRows.Add(Row(o,name,true));}
        static void Gear(Transform parent,Vector3 center,float rootRadius,float toothRadius,float depth,Material material,int teeth,float inner=0)
        {
            int count=teeth*4;var v=new List<Vector3>();var t=new List<int>();
            for(int i=0;i<count;i++){float a=i*2*Mathf.PI/count,r=i%4==1||i%4==2?toothRadius:rootRadius;foreach(float z in new[]{-depth/2,depth/2}){v.Add(new Vector3(Mathf.Cos(a)*r,Mathf.Sin(a)*r,z));v.Add(new Vector3(Mathf.Cos(a)*inner,Mathf.Sin(a)*inner,z));}}
            for(int i=0;i<count;i++){int a=i*4,b=((i+1)%count)*4;int[] indices={a,b,a+2,b,b+2,a+2,a+1,a+3,b+1,b+1,a+3,b+3,a,a+1,b,b,a+1,b+1,a+2,b+2,a+3,b+2,b+3,a+3};t.AddRange(indices);}
            var mesh=new Mesh{name="Vault gear leaf"};mesh.SetVertices(v);mesh.SetTriangles(t,0);mesh.RecalculateNormals();mesh.RecalculateBounds();Save(mesh);var go=new GameObject("Toothed vault steel");go.transform.SetParent(parent,false);go.transform.position=center;go.AddComponent<MeshFilter>().sharedMesh=mesh;go.AddComponent<MeshRenderer>().sharedMaterial=material;
        }
    }
}
#endif
