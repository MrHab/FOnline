using System;
using System.IO;
using System.Linq;
using Kromka;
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
    // Rebuild only authored architecture. Room identity and server content are
    // independent of the outside entrance shown on the sector map.
    public static class RoaRoomAppearanceBaker
    {
        // Rebuild one entrance without applying the sector-wide removal/placement recipe.
        public static void BakeCircuitEntrance()
        {
            try
            {
                string repository=Path.GetFullPath(Path.Combine(Application.dataPath,"../.."));
                string path=Path.Combine(repository,"data/locations/coreZone.json");
                var definition=JObject.Parse(File.ReadAllText(path));
                var recipe=JObject.Parse(File.ReadAllText(Path.Combine(repository,"data/kromka/room-appearance-layouts/coreZone.json")));
                RoaCircuitEntranceArt.Build();
                RoaCircuitEntranceGroundBake.Apply();
                var scene=EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.ScenePath("coreZone"));
                var location=Object.FindFirstObjectByType<RoaUnityLocationScene>();
                var markers=location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true);
                var parts=recipe["replacements"].Concat(recipe["additions"]).OfType<JObject>();
                foreach(string id in new[]{"coreLabCircuit_door","coreLabCircuit_shell","room_coreZone_airlock_roof_Circuit","room_coreZone_lab_roof_Circuit"})
                {
                    var replacement=parts.Single(row=>row.Value<string>("id")==id);
                    var marker=markers.Single(m=>m.StableObjectId==id);
                    ReplaceCircuitVisual(marker,replacement,definition);
                }
                const string cableId="room_coreZone_utilities_cable_channel";
                var cableMarker=markers.Single(m=>m.StableObjectId==cableId);
                var cableParent=cableMarker.transform.parent;
                var cableTags=cableMarker.GameplayTags.ToArray();
                Object.DestroyImmediate(cableMarker.gameObject);
                KromkaSiteBuilder.BuildCableConduits(recipe,cableParent.gameObject,"room_coreZone_utilities",cableTags,true);
                var updatedCable=cableParent.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true).Single(m=>m.StableObjectId==cableId);
                var cableRow=definition["objects"].OfType<JObject>().Single(row=>row.Value<string>("id")==cableId);
                cableRow.Replace(KromkaWorldSceneExporter.ExportObject(updatedCable,cableRow));
                EditorSceneManager.MarkSceneDirty(scene);
                if(!EditorSceneManager.SaveScene(scene))throw new IOException("Could not save the Circuit entrance");
                File.WriteAllText(path,definition.ToString(Formatting.Indented)+"\n");
                Debug.Log("[CIRCUIT ENTRANCE] Saved the exterior door, service enclosure, roofs and their collision parts.");
                RoaRoomAppearanceProbe.CircuitEntrance();
            }
            catch(Exception error){Debug.LogException(error);if(Application.isBatchMode)EditorApplication.Exit(1);else throw;}
        }

        private static void ReplaceCircuitVisual(KromkaPlacedObjectAuthoring marker,JObject replacement,JObject definition)
        {
            var id=marker.StableObjectId;
            var prefab=replacement.Value<string>("prefab");
            var previous=definition["objects"].OfType<JObject>().Single(row=>row.Value<string>("id")==id);
            if(marker.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true).Length!=1)
                throw new InvalidOperationException("Nested authored object in "+id);
            RoaCityAppearanceBaker.ClearVisual(marker.gameObject);
            RoaCityAppearanceBaker.Native(marker.gameObject,prefab);
            var tags=marker.GameplayTags.Concat(replacement["tags"]?.ToObject<string[]>()??Array.Empty<string>()).Distinct().ToArray();
            marker.Configure(id,marker.ServerArchetypeId,marker.Role,tags,marker.ServerAuthoritative,marker.BlocksMovement,marker.BlocksVision,marker.ProvidesLowCover);
            PrefabUtility.RecordPrefabInstancePropertyModifications(marker);
            Physics.SyncTransforms();
            var result=KromkaWorldSceneExporter.ExportObject(marker,previous);
            result["nativePrefab"]=prefab;
            previous.Replace(result);
        }

        public static void BakeCircuitVent()
        {
            try
            {
                const string id="coreLabCircuit_vent";
                string repository=Path.GetFullPath(Path.Combine(Application.dataPath,"../.."));
                string path=Path.Combine(repository,"data/locations/coreZone.json");
                var definition=JObject.Parse(File.ReadAllText(path));
                var recipe=JObject.Parse(File.ReadAllText(Path.Combine(repository,"data/kromka/room-appearance-layouts/coreZone.json")));
                var replacement=recipe["replacements"].OfType<JObject>().Single(row=>row.Value<string>("id")==id);
                RoaCircuitEntranceArt.BuildVent();
                var scene=EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.ScenePath("coreZone"));
                var location=Object.FindFirstObjectByType<RoaUnityLocationScene>();
                var marker=location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true).Single(m=>m.StableObjectId==id);
                ReplaceCircuitVisual(marker,replacement,definition);
                EditorSceneManager.MarkSceneDirty(scene);
                if(!EditorSceneManager.SaveScene(scene))throw new IOException("Could not save the Circuit vent");
                File.WriteAllText(path,definition.ToString(Formatting.Indented)+"\n");
                Debug.Log("[CIRCUIT VENT] Saved the exterior shaft.");
                RoaRoomAppearanceProbe.CircuitVent();
            }
            catch(Exception error){Debug.LogException(error);if(Application.isBatchMode)EditorApplication.Exit(1);else throw;}
        }

        public static void Run()
        {
            try
            {
                if(Environment.GetEnvironmentVariable("ROA_ROOM_REBUILD_ASSETS")=="1")RoaSiteIndustryAssets.RunComplexes();
                string repository=Path.GetFullPath(Path.Combine(Application.dataPath,"../.."));
                string requested=Environment.GetEnvironmentVariable("ROA_ROOM_IDS");
                string[] ids=string.IsNullOrWhiteSpace(requested)?null:requested.Split(',');
                foreach(string file in Directory.GetFiles(Path.Combine(repository,"data/kromka/room-appearance-layouts"),"*.json").OrderBy(f=>f,StringComparer.Ordinal))
                {
                    JObject recipe=JObject.Parse(File.ReadAllText(file));
                    if(ids!=null && !ids.Contains(recipe.Value<string>("id")))continue;
                    Bake(repository,recipe);
                }
                Debug.Log("[ROOM APPEARANCE] PASS: native architecture saved, functional IDs and room rules retained.");
                if(Application.isBatchMode)EditorApplication.Exit(0);
            }
            catch(Exception error){Debug.LogException(error);if(Application.isBatchMode)EditorApplication.Exit(1);else throw;}
        }
        private static bool Functional(JObject row)=>row["entity"]!=null || row["interactive"]!=null || row["resourceType"]!=null
            || row.Value<string>("role")=="build_socket" || row.Value<string>("role")=="siege_objective" || row.Value<string>("role")=="anomaly"
            || (row["tags"] as JArray??new JArray()).Any(t=>new[]{"interactive","quest","npc","resource","container","storage","terminal","clan-storage","command-core","module-socket","siege-relay"}.Contains(t.ToString()));
        internal static void Bake(string repository,JObject recipe)
        {
            string id=recipe.Value<string>("id"),file=Path.Combine(repository,"data/locations",id+".json");
            JObject definition=JObject.Parse(File.ReadAllText(file));
            if(definition.Value<string>("runtimeMode")=="zone-site")throw new InvalidOperationException("Room recipe targets an integrated site: "+id);
            if(id=="coreLabCircuit")RoaCircuitEnvelope.Build();
            if(id=="coreZone")RoaCircuitEnvelope.BuildExteriorSill();
            var scene=EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.ScenePath(id));
            var location=Object.FindFirstObjectByType<RoaUnityLocationScene>();
            if(location==null)throw new InvalidOperationException("Missing authored room "+id);
            if(id=="personalBase")KromkaWorldSceneBuilder.BindPersonalBaseGround(location.GroundRenderer);
            var authoring=location.GetComponent<KromkaLocationAuthoring>();
            if(authoring==null)throw new InvalidOperationException("Missing room identity "+id);
            if(!Enum.TryParse((definition.Value<string>("macroRegion")??"").Replace("_",""),true,out KromkaMacroRegion region))throw new InvalidOperationException("Unknown authored region "+id);
            authoring.ConfigureIdentity(id,definition.Value<string>("name"),authoring.LocationKind,region);
            var spawnRows=(definition["unitySpawns"] as JArray??new JArray()).OfType<JObject>().ToDictionary(s=>s.Value<string>("id"),StringComparer.Ordinal);
            foreach(var spawn in location.GetComponentsInChildren<KromkaSpawnAuthoring>(true))
                if(spawnRows.TryGetValue(spawn.SpawnId,out JObject row))spawn.Configure(spawn.SpawnId,spawn.Kind,spawn.TargetLocationId,row.Value<float>("radius"));
            RoaSectorSurface.RestoreSource(location.GroundRenderer);
            RoaRoomSurface.RestoreSource(location.GroundRenderer);
            var rows=((JArray)definition["objects"]).OfType<JObject>().ToDictionary(r=>r.Value<string>("id"),StringComparer.Ordinal);
            // A failed previous export can leave duplicate decorative roots in a
            // saved scene. Apply the explicit removal recipe before indexing it.
            foreach(string remove in recipe["remove"]?.ToObject<string[]>()??Array.Empty<string>())
            {
                if(rows.TryGetValue(remove,out JObject row) && Functional(row))throw new InvalidOperationException("Cannot remove functional room object "+remove);
                foreach(var marker in location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true).Where(m=>m.StableObjectId==remove).ToArray())Object.DestroyImmediate(marker.gameObject);
            }
            var markers=location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true).ToDictionary(m=>m.StableObjectId,StringComparer.Ordinal);
            foreach(string remove in recipe["remove"]?.ToObject<string[]>()??Array.Empty<string>())
            {
                if(rows.TryGetValue(remove,out JObject row) && Functional(row))throw new InvalidOperationException("Cannot remove functional room object "+remove);
                if(markers.TryGetValue(remove,out var marker))Object.DestroyImmediate(marker.gameObject);
                markers.Remove(remove);
                rows.Remove(remove);
            }
            foreach(string objectId in recipe["markerOnly"]?.ToObject<string[]>()??Array.Empty<string>())
            {
                var marker=markers[objectId];
                if(marker.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true).Length!=1||marker.BlocksMovement)
                    throw new InvalidOperationException("Cannot clear a nested or solid room marker "+objectId);
                RoaCityAppearanceBaker.ClearVisual(marker.gameObject);
                rows[objectId].Remove("nativePrefab");
            }
            foreach(JObject placement in (recipe["placements"] as JArray??new JArray()).OfType<JObject>())
            {
                string objectId=placement.Value<string>("id");
                if(!markers.TryGetValue(objectId,out var marker)||!rows.TryGetValue(objectId,out JObject row))throw new InvalidOperationException("Missing retained room placement "+id+"/"+objectId);
                if(Functional(row))throw new InvalidOperationException("Decorative placement moves a functional room object "+id+"/"+objectId);
                Place(marker.transform,placement);
                Vector3 at=marker.transform.position;
                row["roomSourcePosition"]=new JObject{["x"]=at.x,["y"]=at.y,["z"]=at.z};
            }
            foreach(JObject replacement in (recipe["replacements"] as JArray??new JArray()).OfType<JObject>())
            {
                string objectId=replacement.Value<string>("id");
                if(!markers.TryGetValue(objectId,out var marker) || !rows.TryGetValue(objectId,out JObject row))throw new InvalidOperationException("Missing replacement root "+id+"/"+objectId);
                if(marker.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true).Length!=1)throw new InvalidOperationException("Replacement contains another authored root "+objectId);
                RoaCityAppearanceBaker.ClearVisual(marker.gameObject);marker.transform.localScale=Vector3.one;
                Place(marker.transform,replacement);
                // A roof-tagged gameplay row is deliberately pass-through. Its
                // visible and colliding bay frame lives in a separate authored
                // shell root, while this original ID retains the roof semantics.
                bool splitShell=replacement.Value<bool?>("splitShell")??false;
                if(!splitShell)
                {
                    RoaCityAppearanceBaker.Native(marker.gameObject,replacement.Value<string>("prefab"));
                    ShiftNative(marker.gameObject,replacement);
                }
                row["nativePrefab"]=replacement["prefab"].DeepClone();row.Remove("surfaceSourcePosition");
                bool solid=!splitShell && (replacement.Value<bool?>("blocksMovement")??KromkaWalkCollision.BlocksWalking(marker.gameObject));
                // Movement and sight are independent server rules. These authored
                // interaction roots allow overlap while retaining their sight role.
                string[] replacementTags=marker.GameplayTags.Concat(replacement["tags"]?.ToObject<string[]>()??Array.Empty<string>()).Distinct().ToArray();
                marker.Configure(objectId,marker.ServerArchetypeId,marker.Role,replacementTags,
                    marker.ServerAuthoritative,solid,replacement.Value<bool?>("blocksVision")??marker.BlocksVision);
                if(!solid)foreach(Collider collider in marker.GetComponentsInChildren<Collider>(true))collider.enabled=false;
            }
            foreach(JObject addition in (recipe["additions"] as JArray??new JArray()).OfType<JObject>())
            {
                string objectId=addition.Value<string>("id");
                if(rows.TryGetValue(objectId,out JObject row) && Functional(row))throw new InvalidOperationException("Addition replaces functional root "+objectId);
                if(markers.TryGetValue(objectId,out var previous))Object.DestroyImmediate(previous.gameObject);
                var holder=new GameObject(objectId);holder.transform.SetParent(location.transform.Find("StaticContent_EDITABLE")??location.transform,false);
                Place(holder.transform,addition);RoaCityAppearanceBaker.Native(holder,addition.Value<string>("prefab"));
                ShiftNative(holder,addition);
                string materialPath=addition.Value<string>("material");
                if(!string.IsNullOrEmpty(materialPath))
                {
                    Material material=AssetDatabase.LoadAssetAtPath<Material>(materialPath);
                    if(material==null)throw new InvalidOperationException("Missing room finish material "+materialPath);
                    foreach(Renderer renderer in holder.GetComponentsInChildren<Renderer>(true))
                        renderer.sharedMaterials=renderer.sharedMaterials.Select(_=>material).ToArray();
                }
                bool solid=addition.Value<bool?>("blocksMovement")??KromkaWalkCollision.BlocksWalking(holder);
                string[] tags=(addition["tags"]?.ToObject<string[]>()??Array.Empty<string>()).Concat(new[]{"room-kit"}).Distinct().ToArray();
                holder.AddComponent<KromkaPlacedObjectAuthoring>().Configure(objectId,string.Empty,addition.Value<string>("role")??"structure",tags,false,solid,solid);
                holder.AddComponent<RoaUnityLocationObject>().Configure(objectId);
                if(!solid)foreach(Collider collider in holder.GetComponentsInChildren<Collider>(true))collider.enabled=false;
                rows[objectId]=new JObject { ["id"]=objectId,["model"]=addition.Value<string>("model")??"cargoStack",["nativePrefab"]=addition["prefab"].DeepClone(),["name"]=addition.Value<string>("name")??objectId };
            }
            string utilityId="room_"+id+"_utilities_cable_channel";
            if(markers.TryGetValue(utilityId,out var previousUtility))Object.DestroyImmediate(previousUtility.gameObject);
            rows.Remove(utilityId);
            KromkaSiteBuilder.BuildCableConduits(recipe,location.gameObject,"room_"+id+"_utilities",new[]{"room-kit","utility","industrial"},true);
            definition["objects"]=new JArray(rows.Values.OrderBy(r=>r.Value<string>("id"),StringComparer.Ordinal));
            definition["roomAppearanceTheme"]=recipe["theme"].DeepClone();
            File.WriteAllText(file,definition.ToString(Formatting.Indented)+"\n");
            if (id == "personalBase") RoaShelterServiceFinish.Apply(location);
            AssetDatabase.SaveAssets();EditorSceneManager.MarkSceneDirty(scene);EditorSceneManager.SaveScene(scene);
            KromkaWorldSceneExporter.ExportLocationScene(scene);
            Debug.Log("[ROOM APPEARANCE] Saved "+id);
        }
        private static void Place(Transform transform,JObject row)
        {
            Vector3 position=transform.position;
            position.x=row.Value<float?>("x")??position.x;position.y=row.Value<float?>("y")??position.y;position.z=row.Value<float?>("z")??position.z;
            transform.position=position;transform.rotation=Quaternion.Euler(0,row.Value<float?>("rotY")??transform.eulerAngles.y,0);
        }
        private static void ShiftNative(GameObject holder,JObject row)
        {
            if(!(row["visualOffset"] is JObject offset))return;
            Vector3 shift=new Vector3(offset.Value<float?>("x")??0,offset.Value<float?>("y")??0,offset.Value<float?>("z")??0);
            foreach(Transform child in holder.transform)if(child.name!="Collision"){child.localPosition+=shift;PrefabUtility.RecordPrefabInstancePropertyModifications(child);}
            foreach(BoxCollider box in holder.GetComponentsInChildren<BoxCollider>(true))box.center+=shift;
        }
    }
}
