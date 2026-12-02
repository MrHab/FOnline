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
using Object=UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Scoped warehouse furnishing survey and authoring, preserving the native shell and services.</summary>
    public static class RoaStvorWarehouseContents
    {
        const string Work="D:/FOnline-work-runtime/stvor-warehouse-contents";
        const string ScenePath="Assets/Scenes/Kromka/Locations/sluiceCity.unity";
        static readonly string[] Retired={"bank_counter","bank_vault"};
        static JObject V(Vector3 p)=>new JObject{{"x",p.x},{"y",p.y},{"z",p.z}};
        static JObject B(Bounds b)=>new JObject{{"min",V(b.min)},{"max",V(b.max)},{"size",V(b.size)}};
        static string PathOf(Transform t,Transform root){var names=new List<string>();while(t!=null&&t!=root){names.Add(t.name);t=t.parent;}names.Reverse();return string.Join("/",names);}
        static JObject Describe(GameObject root)
        {
            var parts=new JArray();foreach(var t in root.GetComponentsInChildren<Transform>(true))
            {
                var row=new JObject{{"path",PathOf(t,root.transform)},{"name",t.name},{"active",t.gameObject.activeInHierarchy},{"worldPosition",V(t.position)},{"localPosition",V(t.localPosition)},{"localScale",V(t.localScale)}};
                var filter=t.GetComponent<MeshFilter>();var renderer=t.GetComponent<MeshRenderer>();if(filter!=null&&filter.sharedMesh!=null&&renderer!=null)
                {
                    row["mesh"]=AssetDatabase.GetAssetPath(filter.sharedMesh);row["meshName"]=filter.sharedMesh.name;row["vertices"]=filter.sharedMesh.vertexCount;row["rendererEnabled"]=renderer.enabled;row["worldBounds"]=B(renderer.bounds);
                }
                var colliders=new JArray();foreach(var collider in t.GetComponents<Collider>())
                {
                    var c=new JObject{{"type",collider.GetType().Name},{"enabled",collider.enabled},{"trigger",collider.isTrigger},{"worldBounds",B(collider.bounds)}};if(collider is BoxCollider box){c["center"]=V(box.center);c["size"]=V(box.size);}colliders.Add(c);
                }
                if(colliders.Count>0)row["colliders"]=colliders;parts.Add(row);
            }
            var renderers=root.GetComponentsInChildren<MeshRenderer>(true).Where(r=>r.enabled&&r.GetComponent<MeshFilter>()!=null&&r.GetComponent<MeshFilter>().sharedMesh!=null).ToArray();JObject allBounds=null;if(renderers.Length>0){var bounds=renderers[0].bounds;foreach(var r in renderers.Skip(1))bounds.Encapsulate(r.bounds);allBounds=B(bounds);}
            return new JObject{{"name",root.name},{"scale",V(root.transform.localScale)},{"rotation",V(root.transform.eulerAngles)},{"bounds",allBounds},{"hierarchy",parts}};
        }

        static string Hash(byte[] bytes){using var sha=SHA256.Create();return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-","").ToLowerInvariant();}
        static string GroundHash(RoaUnityLocationScene location)
        {
            var mesh=location.GroundRenderer.GetComponent<MeshFilter>().sharedMesh;
            using var stream=new MemoryStream();using var writer=new BinaryWriter(stream);
            foreach(var p in mesh.vertices){writer.Write(p.x);writer.Write(p.y);writer.Write(p.z);}foreach(int t in mesh.triangles)writer.Write(t);
            return Hash(stream.ToArray());
        }
        static bool OverlapXZ(Bounds a,Bounds b,float epsilon=.001f)=>a.min.x<b.max.x-epsilon&&a.max.x>b.min.x+epsilon&&a.min.z<b.max.z-epsilon&&a.max.z>b.min.z+epsilon;
        static Bounds RenderBounds(GameObject root)
        {
            var renderers=root.GetComponentsInChildren<MeshRenderer>(true).Where(r=>r.enabled&&r.gameObject.activeInHierarchy).ToArray();
            if(renderers.Length==0)throw new InvalidOperationException("No native visual for "+root.name);
            var b=renderers[0].bounds;foreach(var r in renderers.Skip(1))b.Encapsulate(r.bounds);return b;
        }
        static Collider[] Solids(GameObject root)=>root.GetComponentsInChildren<Collider>(true).Where(c=>c.enabled&&!c.isTrigger&&c.gameObject.activeInHierarchy).ToArray();
        static KromkaPlacedObjectAuthoring Find(RoaUnityLocationScene location,string id)=>location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true).SingleOrDefault(m=>m.StableObjectId==id);
        static void Native(GameObject holder,string name,float floor)
        {
            string path=AssetDatabase.FindAssets(name+" t:Prefab",new[]{"Assets/Synty/PolygonApocalypse/Prefabs"}).Select(AssetDatabase.GUIDToAssetPath).Single(p=>Path.GetFileNameWithoutExtension(p)==name);
            var asset=AssetDatabase.LoadAssetAtPath<GameObject>(path);var visual=(GameObject)PrefabUtility.InstantiatePrefab(asset,holder.scene);visual.transform.SetParent(holder.transform,false);
            var b=RenderBounds(visual);visual.transform.position+=new Vector3(holder.transform.position.x-b.center.x,floor-b.min.y,holder.transform.position.z-b.center.z);
            PrefabUtility.RecordPrefabInstancePropertyModifications(visual.transform);
            if(visual.transform.localScale!=asset.transform.localScale)throw new InvalidOperationException("Native scale changed: "+name);
            foreach(var collider in visual.GetComponentsInChildren<Collider>(true)){collider.enabled=false;PrefabUtility.RecordPrefabInstancePropertyModifications(collider);}
            var collision=new GameObject("Collision");collision.transform.SetParent(holder.transform,false);
            Vector3 offset=visual.transform.localPosition;
            foreach(var shape in KromkaSiteBuilder.Slice(path,asset,offset.y)){var box=collision.AddComponent<BoxCollider>();box.center=shape.Center+offset;box.size=shape.Size;}
        }
        static void Finish(GameObject holder,JObject row,float floor)
        {
            holder.AddComponent<RoaTerrainPlacement>().GroundOffset=floor;bool blocks=KromkaWalkCollision.BlocksWalking(holder);
            var marker=holder.AddComponent<KromkaPlacedObjectAuthoring>();marker.Configure(row.Value<string>("id"),row.Value<string>("model"),"structure",row["tags"].Values<string>().ToArray(),false,blocks,blocks);
            holder.AddComponent<RoaUnityLocationObject>().Configure(row.Value<string>("id"));
            row["position"]=V(holder.transform.position);row["rotation"]=V(holder.transform.eulerAngles*Mathf.Deg2Rad);row["scale"]=V(Vector3.one);
            row["surfaceSourcePosition"]=V(new Vector3(holder.transform.position.x,0,holder.transform.position.z));row["collision"]=blocks?"solid":"none";row.Remove("collisionParts");row.Remove("footprint");
            foreach(var property in KromkaWorldSceneExporter.ExportedCollision(marker,row).Properties())row[property.Name]=property.Value.DeepClone();
            row["vision"]=RoaStvorCivicBaker.ExportedVision(marker);row["unityAuthored"]=true;
        }
        static JObject Validate(RoaUnityLocationScene location,JObject city,JObject layout,IEnumerable<string> ids,float floor)
        {
            Physics.SyncTransforms();var shell=Find(location,"stvor_warehouse")??throw new InvalidOperationException("Saved warehouse shell missing");var walls=Solids(shell.gameObject);
            var aisle=new Bounds(new Vector3(38,floor+1,45),new Vector3(22,2,2.4f));var contents=new JArray();var bounds=new List<(string id,Bounds bounds)>();
            foreach(string id in ids.Where(id=>!Retired.Contains(id)))
            {
                var marker=Find(location,id)??throw new InvalidOperationException("Missing furnished prop "+id);var b=RenderBounds(marker.gameObject);
                if(Mathf.Abs(b.min.y-floor)>.002f)throw new InvalidOperationException("Warehouse prop not seated on floor: "+id);
                foreach(var wall in walls)if(OverlapXZ(b,wall.bounds))throw new InvalidOperationException("Visual intersects native shell wall: "+id);
                foreach(var collider in Solids(marker.gameObject))
                {
                    if(OverlapXZ(collider.bounds,aisle))throw new InvalidOperationException("Furniture blocks 2.4m through aisle: "+id);
                    foreach(var wall in walls)if(OverlapXZ(collider.bounds,wall.bounds))throw new InvalidOperationException("Furniture collider intersects native shell wall: "+id);
                    foreach(string npc in new[]{"auctioneer","repairman"})
                    {
                        var p=city["objects"].OfType<JObject>().Single(r=>r.Value<string>("id")==npc)["position"];
                        var approach=new Bounds(new Vector3(p.Value<float>("x"),floor+1,46.5f),new Vector3(1.5f,2,3.5f));
                        if(OverlapXZ(collider.bounds,approach))throw new InvalidOperationException("Furniture blocks service approach: "+id+" / "+npc);
                    }
                }
                if(OverlapXZ(b,aisle))throw new InvalidOperationException("Visual intrudes into through aisle: "+id);
                foreach(var other in bounds)if(OverlapXZ(b,other.bounds))throw new InvalidOperationException("Overlapping warehouse cargo: "+id+" / "+other.id);
                bounds.Add((id,b));var record=Describe(marker.gameObject);record["id"]=id;
                var spec=layout["props"].OfType<JObject>().Single(r=>r.Value<string>("id")==id);record["nativePrefab"]=spec["prefab"].DeepClone();contents.Add(record);
            }
            foreach(string id in Retired){var marker=Find(location,id);if(marker!=null&&(marker.gameObject.activeSelf||Solids(marker.gameObject).Length!=0))throw new InvalidOperationException("Decorative service surrogate remains active: "+id);}
            // Both native door gaps must cover the same measured 2.4m path.
            foreach(var wall in walls)if(OverlapXZ(wall.bounds,aisle))throw new InvalidOperationException("Native warehouse door narrows the through aisle");
            return new JObject{{"contents",contents},{"throughAisle",new JObject{{"bounds",B(aisle)},{"clearWidth",2.4},{"concreteMechanicsAdded",false}}},{"nativeWallColliderCount",walls.Length},{"floorY",floor},{"floorContactTolerance",.002},{"retiredDecorations",new JArray(Retired)}};
        }
        [MenuItem("Realm of Ashes/Stvor/Repair warehouse contents")]
        public static void RepairMenu()
        {
            Directory.CreateDirectory(Work);try
            {
                if(EditorApplication.isPlayingOrWillChangePlaymode)throw new InvalidOperationException("Warehouse repair requires edit mode");
                for(int i=0;i<UnityEngine.SceneManagement.SceneManager.sceneCount;i++)if(UnityEngine.SceneManagement.SceneManager.GetSceneAt(i).isDirty)throw new InvalidOperationException("Save open scenes first");
                string repository=Path.GetFullPath(Path.Combine(Application.dataPath,"../..")),dataPath=repository+"/data/locations/sluiceCity.json",layoutPath=repository+"/data/kromka/stvor-civic-layout.json";
                var city=JObject.Parse(File.ReadAllText(dataPath));var layout=JObject.Parse(File.ReadAllText(layoutPath));
                if(city.Value<string>("id")!="sluiceCity"||layout.Value<string>("locationId")!="sluiceCity")throw new InvalidOperationException("Wrong warehouse location");
                var specs=layout["props"].OfType<JObject>().Where(r=>r.Value<string>("building")=="stvor_warehouse").ToArray();
                var owned=new HashSet<string>(specs.Select(r=>r.Value<string>("id")).Concat(Retired));var rows=city["objects"].OfType<JObject>().ToDictionary(r=>r.Value<string>("id"));
                var protectedCity=(JObject)city.DeepClone();protectedCity["objects"]=new JArray(rows.Values.Where(r=>!owned.Contains(r.Value<string>("id"))).Select(r=>r.DeepClone()));
                var scene=EditorSceneManager.OpenScene(ScenePath);var location=Object.FindFirstObjectByType<RoaUnityLocationScene>();string terrain=GroundHash(location);var shell=Describe(Find(location,"stvor_warehouse").gameObject);
                // Use the actual persisted building datum, including the native mesh seating precision.
                float floor=Find(location,"stvor_warehouse").transform.position.y;
                string backup=Work+"/before-"+DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff");Directory.CreateDirectory(backup);File.Copy(dataPath,backup+"/sluiceCity.json");File.Copy(ScenePath,backup+"/sluiceCity.unity");
                foreach(string id in Retired)
                {
                    if(!rows.TryGetValue(id,out var row))throw new InvalidOperationException("Missing old decorative ID "+id);
                    if(row["entity"]!=null||row["interactive"]!=null)throw new InvalidOperationException("Refusing to retire interactive service "+id);
                    row["collision"]="none";row.Remove("collisionParts");row["vision"]=new JObject{{"blocks",false}};
                    row["tags"]=new JArray((row["tags"]?.Values<string>()??Enumerable.Empty<string>()).Concat(new[]{"urban-retired","urban-retired-civic-replacement"}).Distinct());
                    row["urbanPlacement"]=new JObject{{"active",false},{"kind","retired-municipal-detail"},{"reason","warehouse-native-furnishing"},{"tags",new JArray("urban-retired")}};
                    var marker=Find(location,id);if(marker!=null){marker.Configure(id,marker.ServerArchetypeId,marker.Role,row["tags"].ToObject<string[]>(),false,false,false);marker.gameObject.SetActive(false);}
                }
                foreach(var spec in specs)
                {
                    string id=spec.Value<string>("id");var old=Find(location,id);if(old!=null)Object.DestroyImmediate(old.gameObject);
                    var holder=new GameObject(id);holder.transform.SetParent(location.transform.Find("StaticContent_EDITABLE")??location.transform,false);
                    holder.transform.SetPositionAndRotation(new Vector3(spec.Value<float>("x"),floor,spec.Value<float>("z")),Quaternion.Euler(0,spec.Value<float>("yaw"),0));Native(holder,spec.Value<string>("prefab"),floor);
                    var row=rows.TryGetValue(id,out var prior)?(JObject)prior.DeepClone():new JObject{{"id",id},{"name",spec.Value<string>("name")??"Складской груз"},{"model","cargoStack"}};
                    row["nativePrefab"]=spec["prefab"].DeepClone();row["civicBuilding"]="stvor_warehouse";
                    row["tags"]=new JArray((row["tags"]?.Values<string>()??Enumerable.Empty<string>()).Concat(new[]{"city-kit","municipal-detail","stvor-civic"}).Distinct());Finish(holder,row,floor);rows[id]=row;
                }
                city["objects"]=new JArray(rows.Values.OrderBy(r=>r.Value<string>("id"),StringComparer.Ordinal));location.RebuildIndex();Validate(location,city,layout,owned,floor);
                var after=(JObject)city.DeepClone();after["objects"]=new JArray(city["objects"].OfType<JObject>().Where(r=>!owned.Contains(r.Value<string>("id"))).Select(r=>r.DeepClone()));
                // Canonical row ordering may predate this repair; compare protected rows by stable ID.
                protectedCity["objects"]=new JArray(protectedCity["objects"].OfType<JObject>().OrderBy(r=>r.Value<string>("id"),StringComparer.Ordinal));
                if(!JToken.DeepEquals(protectedCity,after)||terrain!=GroundHash(location)||!JToken.DeepEquals(shell,Describe(Find(location,"stvor_warehouse").gameObject)))throw new InvalidOperationException("Warehouse repair changed unrelated rows, terrain, services or native shell");
                File.WriteAllText(dataPath,city.ToString(Formatting.Indented)+"\n");AssetDatabase.SaveAssets();EditorSceneManager.MarkSceneDirty(scene);if(!EditorSceneManager.SaveScene(scene))throw new InvalidOperationException("Warehouse scene save failed");
                EditorSceneManager.OpenScene(ScenePath);location=Object.FindFirstObjectByType<RoaUnityLocationScene>();var saved=JObject.Parse(File.ReadAllText(dataPath));var report=Validate(location,saved,layout,owned,floor);
                if(terrain!=GroundHash(location)||!JToken.DeepEquals(shell,Describe(Find(location,"stvor_warehouse").gameObject)))throw new InvalidOperationException("Saved warehouse repair changed terrain or shell");
                report["status"]="SAVED_NOT_GAMEPLAY_OR_CRITIC_ACCEPTED";report["sceneSHA256"]=Hash(File.ReadAllBytes(ScenePath));report["locationSHA256"]=Hash(File.ReadAllBytes(dataPath));report["layoutSHA256"]=Hash(File.ReadAllBytes(layoutPath));report["terrainUnchanged"]=true;report["unrelatedRowsUnchanged"]=true;report["shellUnchanged"]=true;report["cityPlanBank"]=saved["cityPlan"]["bank"].DeepClone();
                File.WriteAllText(Work+"/saved.json",report.ToString(Formatting.Indented));
                RoaStvorInfrastructureEvidence.Write(ScenePath,dataPath,repository+"/data/kromka/stvor-infrastructure-layout.json",location);
                Debug.Log("[STVOR WAREHOUSE] Native furnishings saved/reopened; 2.4m aisle and service approaches geometrically clear; gameplay and critic acceptance pending");
            }
            catch(Exception error){File.WriteAllText(Work+"/repair-error.json",new JObject{{"status","FAIL"},{"error",error.ToString()}}.ToString());Debug.LogException(error);}
        }
        [MenuItem("Realm of Ashes/Stvor/Survey warehouse contents (read only)")]
        public static void SurveyMenu()
        {
            Directory.CreateDirectory(Work);try
            {
                if(EditorApplication.isPlayingOrWillChangePlaymode)throw new InvalidOperationException("Survey requires edit mode");var location=Object.FindFirstObjectByType<RoaUnityLocationScene>();if(location==null||!location.gameObject.scene.path.EndsWith("/sluiceCity.unity",StringComparison.Ordinal)||location.gameObject.scene.isDirty)throw new InvalidOperationException("Open clean saved Stvor for survey");
                string repository=Path.GetFullPath(Path.Combine(Application.dataPath,"../.."));var city=JObject.Parse(File.ReadAllText(repository+"/data/locations/sluiceCity.json"));var objects=((JArray)city["objects"]).OfType<JObject>().ToArray();var byId=location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true).ToDictionary(m=>m.StableObjectId);
                var ids=objects.Where(r=>r.Value<string>("civicBuilding")=="stvor_warehouse"||r.Value<string>("id")=="stvor_warehouse"||new[]{"bank_ground","bank_counter","bank_vault","stvor_auction_desk","stvor_workshop_parts"}.Contains(r.Value<string>("id"))).Select(r=>r.Value<string>("id")).ToArray();var existing=new JArray();foreach(string id in ids){var row=objects.Single(r=>r.Value<string>("id")==id);existing.Add(new JObject{{"id",id},{"row",row.DeepClone()},{"saved",byId.TryGetValue(id,out var marker)?Describe(marker.gameObject):null}});}
                var furniture=new JArray();var preview=EditorSceneManager.NewPreviewScene();try
                {
                    foreach(string name in new[]{"SM_Prop_WorkShelf_01","SM_Prop_ShopShelf_Long_01","SM_Prop_ShopShelf_Wall_01","SM_Prop_ShopShelf_02","SM_Prop_Crate_Large_01","SM_Prop_Crate_Large_02","SM_Prop_Crate_01","SM_Prop_Crate_Open_01","SM_Prop_Pallet_01","SM_Prop_Shelf_01_Combined"})
                    {
                        string path=AssetDatabase.FindAssets(name+" t:Prefab",new[]{"Assets/Synty/PolygonApocalypse/Prefabs"}).Select(AssetDatabase.GUIDToAssetPath).Single(p=>Path.GetFileNameWithoutExtension(p)==name);var source=AssetDatabase.LoadAssetAtPath<GameObject>(path);var instance=(GameObject)PrefabUtility.InstantiatePrefab(source,preview);var record=Describe(instance);record["prefab"]=path;record["authoredScale"]=V(source.transform.localScale);furniture.Add(record);Object.DestroyImmediate(instance);
                    }
                }
                finally{EditorSceneManager.ClosePreviewScene(preview);}
                File.WriteAllText(Work+"/survey.json",new JObject{{"status","MEASURED_READ_ONLY"},{"scenePath",location.gameObject.scene.path},{"warehouse",existing},{"nativeFurniture",furniture},{"protectedNpcIds",new JArray("auctioneer","repairman")},{"cityPlanBank",city["cityPlan"]?["bank"]?.DeepClone()}}.ToString());Debug.Log("[STVOR WAREHOUSE] Read-only hierarchy and native furniture survey ready");
            }
            catch(Exception e){File.WriteAllText(Work+"/survey.json",new JObject{{"status","FAIL"},{"error",e.ToString()}}.ToString());Debug.LogException(e);}
        }
    }
}
#endif
