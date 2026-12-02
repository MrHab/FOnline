using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Kromka;
using Kromka.Authoring;
using Kromka.EditorTools;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using RealmOfAshes.Game;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Persists the projected playable geometry and exports its native collision.</summary>
    public static class RoaSectorSurfaceBaker
    {
        private const string Folder="Assets/Art/Kromka/SectorSurfaces";
        private static readonly Dictionary<Object,Object> Saved=new Dictionary<Object,Object>();
        private static Mesh _bundle;
        private static string _id;
        private static int _part;
        [MenuItem("Realm of Ashes/Zones/Bake world sector surfaces")]
        public static void Run()
        { Run(true); }
        internal static void Run(bool exitBatch)
        {
            try
            {
                string repository=Path.GetFullPath(Path.Combine(Application.dataPath,"../.."));
                string preview=Environment.GetEnvironmentVariable("ROA_SURFACE_PREVIEW_INPUT");
                string catalogPath=string.IsNullOrEmpty(preview)
                    ?Path.Combine(repository,"data/kromka/sector-surfaces.json"):preview;
                string version=ReadSourceHash(catalogPath);
                string requested=Environment.GetEnvironmentVariable("ROA_SECTOR_IDS");
                var selection=string.IsNullOrWhiteSpace(requested)?null:new HashSet<string>(requested.Split(','),StringComparer.Ordinal);
                foreach(var profile in RoaSectorSurface.AllProfiles.OrderBy(p=>p.zoneId,StringComparer.Ordinal))
                    if(!profile.legacyDam && (selection==null || selection.Contains(profile.locationId)))Bake(profile,repository,version);
                AssetDatabase.SaveAssets();
                Debug.Log("[SECTOR SURFACE BAKE] PASS: saved scenes, meshes, materials, collision and source poses.");
                if(exitBatch&&Application.isBatchMode)EditorApplication.Exit(0);
            }
            catch(Exception error){Debug.LogException(error);if(exitBatch&&Application.isBatchMode)EditorApplication.Exit(1);else throw;}
        }
        internal static string ReadSourceHash(string file)
        {
            using var input=File.OpenText(file);
            using var reader=new JsonTextReader(input);
            while(reader.Read())
            {
                if(reader.Depth!=1||reader.TokenType!=JsonToken.PropertyName||(string)reader.Value!="sourceHash")continue;
                if(reader.Read()&&reader.TokenType==JsonToken.String)return (string)reader.Value;
                break;
            }
            throw new InvalidOperationException("Missing authored surface catalog source hash");
        }
        private static void Bake(RoaSectorSurface.Profile profile,string repository,string version)
        {
            _id=profile.locationId;Saved.Clear();_part=0;
            string definitionPath=Path.Combine(repository,profile.locationId==profile.zoneId
                ? "data/zones/authored/"+profile.zoneId+".json":"data/locations/"+profile.locationId+".json");
            JObject definition=JObject.Parse(File.ReadAllText(definitionPath));
            Scene scene=EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.ScenePath(_id));
            var location=Object.FindFirstObjectByType<RoaUnityLocationScene>();
            if(location?.GroundRenderer==null)throw new InvalidOperationException("Missing ground "+_id);
            RestoreArchivedOptionalObjects(location,profile,definition,definitionPath);
            SynchronizeNativeFittedBoundary(location,definition);
            RoaAuthoredIdentity.Configure(location,definition);
            var authoredRows=(definition["objects"] as JArray??new JArray()).OfType<JObject>()
                .ToDictionary(row=>row.Value<string>("id"),StringComparer.Ordinal);
            foreach(var marker in location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true))
                if(authoredRows.TryGetValue(marker.StableObjectId,out JObject authored))
                {
                    bool scatter=(authored["tags"] as JArray??new JArray()).Any(tag=>tag.ToString()=="scatter");
                    if(scatter==marker.GameplayTags.Contains("scatter"))continue;
                    string[] tags=marker.GameplayTags.Where(tag=>tag!="scatter")
                        .Concat(scatter?new[]{"scatter"}:Array.Empty<string>()).ToArray();
                    marker.Configure(marker.StableObjectId,marker.ServerArchetypeId,marker.Role,tags,
                        marker.ServerAuthoritative,marker.BlocksMovement,marker.BlocksVision,marker.ProvidesLowCover);
                }
            RoaStvorWarehouseParking.RestoreBeforeSurfaceProjection(location);
            RoaSectorSurface.RestoreSource(location.GroundRenderer);
            RoaCanonicalSourceTransforms.Apply(location,definition);
            var sourceRows=new Dictionary<string,JToken>(StringComparer.Ordinal);
            foreach(JObject row in (definition["objects"] as JArray ?? new JArray()).OfType<JObject>())
                if(row["position"]!=null)sourceRows[row.Value<string>("id")]=row["surfaceSourcePosition"]?.DeepClone()??row["position"].DeepClone();
            // Scene-native markers absent from the definition are exported below too.
            // Capture their actual canonical poses before projection, so a later bake
            // cannot treat the first exported terrain offset as a second source datum.
            foreach(var marker in location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true))
                if(!sourceRows.ContainsKey(marker.StableObjectId)
                    && marker.transform.parent?.GetComponentInParent<KromkaPlacedObjectAuthoring>()==null)
                {
                    Vector3 canonical=marker.transform.position;
                    sourceRows.Add(marker.StableObjectId,new JObject {
                        ["x"]=canonical.x,["y"]=canonical.y,["z"]=canonical.z});
                }
            JObject source=definition["surfaceSource"] as JObject ?? new JObject();
            if(source["spawn"]==null)source["spawn"]=definition["spawn"]?.DeepClone();
            if(source["objectOrder"]==null)source["objectOrder"]=new JArray((definition["objects"] as JArray??new JArray()).OfType<JObject>().Select(row=>row.Value<string>("id")));
            if(!RoaSectorSurface.Project(_id,location.GroundRenderer))throw new InvalidOperationException("Projection failed "+_id);
            RoaStvorWarehouseParking.ApplyProjectedGround(location);
            var deleted=new HashSet<string>((profile.placements??Array.Empty<RoaSectorSurface.Placement>()).Where(p=>p.remove).Select(p=>p.id),StringComparer.Ordinal);
            var archived=(source["removedObjects"] as JArray??new JArray()).OfType<JObject>().ToDictionary(row=>row.Value<string>("id"),row=>row.DeepClone(),StringComparer.Ordinal);
            foreach(JObject row in (definition["objects"] as JArray??new JArray()).OfType<JObject>())
                if(deleted.Contains(row.Value<string>("id")))archived[row.Value<string>("id")]=row.DeepClone();
            source["removedObjects"]=new JArray(archived.OrderBy(row=>row.Key,StringComparer.Ordinal).Select(row=>row.Value));
            foreach(var marker in location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true))
                if(deleted.Contains(marker.StableObjectId))Object.DestroyImmediate(marker.gameObject);
            var painterObject=new GameObject("SectorBakePainter");SceneManager.MoveGameObjectToScene(painterObject,scene);
            var painter=painterObject.AddComponent<RoaLocalTerrain>();
            painter.InitializeAuthoredSurface(JsonConvert.DeserializeObject<LocationDefinition>(definition.ToString()),null,location.GroundRenderer);
            // Runtime Ensure reuses saved hydraulic meshes. This editor bake
            // replaces their asset bundle below, so regenerate them first;
            // otherwise a second bake deletes geometry still used by the dam.
            RoaStvorHydraulicInfrastructure.Build(location.transform,profile,
                RoaSectorSurface.ReliefFor(profile,Resources.Load<RoaGlobalMapRelief>(RoaGlobalMapRelief.ResourceKey)));
            if(RoaDamGroundExcavation.Active(profile)){RoaDamGroundExposureBaker.ApplyToLocation(location);RoaDamSafetyBaker.Apply(location);}
            RoaEasternRailTerminalBaker.Apply(location,profile);
            Directory.CreateDirectory(Path.Combine(Application.dataPath,"Art/Kromka/SectorSurfaces"));
            AssetDatabase.Refresh();
            string bundlePath=Folder+"/"+_id+".asset";
            _bundle=AssetDatabase.LoadAssetAtPath<Mesh>(bundlePath);
            if(_bundle==null){_bundle=new Mesh {name="SectorSurfaceAssets_"+_id};AssetDatabase.CreateAsset(_bundle,bundlePath);}
            else foreach(Object part in AssetDatabase.LoadAllAssetsAtPath(bundlePath))if(part!=_bundle)Object.DestroyImmediate(part,true);
            foreach(var filter in location.GetComponentsInChildren<MeshFilter>(true))
                if(filter.sharedMesh!=null && !AssetDatabase.Contains(filter.sharedMesh))filter.sharedMesh=SaveMesh(filter.sharedMesh);
            foreach(var collider in location.GetComponentsInChildren<MeshCollider>(true))
                if(collider.sharedMesh!=null && !AssetDatabase.Contains(collider.sharedMesh))collider.sharedMesh=SaveMesh(collider.sharedMesh);
            RoaStvorConcreteFinish.Apply(location.transform);
            foreach(var renderer in location.GetComponentsInChildren<Renderer>(true))
                renderer.sharedMaterials=renderer.sharedMaterials.Select(SaveMaterial).ToArray();
            Object.DestroyImmediate(painterObject);
            RestoreGeologicalCollisionMasks(location,authoredRows);
            RestoreGeckoEndCapCollisionMasks(location,authoredRows);
            PreserveCanonicalRelayQuestPassThrough(location,authoredRows);
            AssetDatabase.SaveAssets();
            RoaBuriedCascadeBaker.RestorePersisted(location,profile);
            EditorSceneManager.MarkSceneDirty(scene);EditorSceneManager.SaveScene(scene);
            KromkaWorldSceneExporter.ExportLocationScene(scene);
            definition=JObject.Parse(File.ReadAllText(definitionPath));
            definition["surfaceSource"]=source;
            definition["sectorSurfaceVersion"]=version;
            foreach(JObject row in (definition["objects"] as JArray ?? new JArray()).OfType<JObject>())
                if(sourceRows.TryGetValue(row.Value<string>("id"),out JToken original))row["surfaceSourcePosition"]=original.DeepClone();
            File.WriteAllText(definitionPath,definition.ToString(Formatting.Indented)+"\n",new UTF8Encoding(false));
            string scenePath=scene.path;
            EditorSceneManager.OpenScene(scenePath);
            location=Object.FindFirstObjectByType<RoaUnityLocationScene>();
            if(location.GroundRenderer.GetComponent<RoaSectorSurface>()==null || location.GroundRenderer.GetComponent<MeshCollider>()?.sharedMesh==null)
                throw new InvalidOperationException("Surface persistence failed "+_id);
            foreach(var filter in location.GetComponentsInChildren<MeshFilter>(true))
                if(filter.sharedMesh!=null && !AssetDatabase.Contains(filter.sharedMesh))throw new InvalidOperationException("Unsaved mesh "+filter.name);
            foreach(var renderer in location.GetComponentsInChildren<MeshRenderer>(true).Where(r=>r.enabled&&r.gameObject.activeInHierarchy))
            {
                if(renderer.GetComponent<TextMesh>()!=null||renderer.GetComponentInParent<TMPro.TMP_Text>()!=null)continue;
                Mesh mesh=renderer.GetComponent<MeshFilter>()?.sharedMesh;
                if(mesh==null||!AssetDatabase.Contains(mesh)||renderer.sharedMaterials.Any(m=>m==null||!AssetDatabase.Contains(m)))
                    throw new InvalidOperationException("Missing or unsaved visible mesh/material after reload "+_id+"/"+renderer.name);
            }
            var currentRetired=RoaCanonicalSourceTransforms.AuthoredRetiredObjects(JObject.Parse(File.ReadAllText(definitionPath)));
            if(location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true).Any(m=>currentRetired.ContainsKey(m.StableObjectId)))throw new InvalidOperationException("Retired source prop survived saved scene reload "+_id);
            Debug.Log("[SECTOR SURFACE BAKE] Saved and reloaded "+_id+"; removed "+deleted.Count+" submerged/obstructing decoration.");
        }
        internal static void RestoreArchivedOptionalObjects(RoaUnityLocationScene location,
            RoaSectorSurface.Profile profile,JObject definition,string definitionPath)
        {
            var archive=(definition["surfaceSource"]?["removedObjects"] as JArray??new JArray())
                .OfType<JObject>().ToDictionary(row=>row.Value<string>("id"),StringComparer.Ordinal);
            var present=new HashSet<string>(location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true)
                .Select(marker=>marker.StableObjectId),StringComparer.Ordinal);
            // Reassigning a parented JArray clones it in Newtonsoft. Keep the
            // document's actual array so restored source rows survive export.
            var rows=definition["objects"] as JArray;
            if(rows==null){definition["objects"]=new JArray();rows=(JArray)definition["objects"];}
            var rowIds=new HashSet<string>(rows.OfType<JObject>().Select(row=>row.Value<string>("id")),StringComparer.Ordinal);
            var retired=RoaCanonicalSourceTransforms.AuthoredRetiredObjects(definition);
            if((profile.placements??Array.Empty<RoaSectorSurface.Placement>()).Any(p=>!p.remove&&retired.ContainsKey(p.id)))throw new InvalidOperationException("Stale placement attempts to resurrect an explicitly retired source prop");
            int restored=0;
            foreach(var placement in profile.placements??Array.Empty<RoaSectorSurface.Placement>())
            {
                if(placement.remove||present.Contains(placement.id)||!archive.TryGetValue(placement.id,out var source))continue;
                InstantiateAuthoredNativeObject(location,source,placement.id);
                if(rowIds.Add(placement.id))rows.Add(source.DeepClone());present.Add(placement.id);restored++;
            }
            if(restored>0)File.WriteAllText(definitionPath,definition.ToString(Formatting.Indented)+"\n",new UTF8Encoding(false));
        }
        // Uses the same native prefab construction as archived authored objects.
        // Call only during explicit preparation/baking, never saved-scene validation.
        internal static void SynchronizeNativeFittedBoundary(RoaUnityLocationScene location,JObject definition)
        {
            var rows=(definition["objects"] as JArray??new JArray()).OfType<JObject>()
                .Where(row=>(row["tags"] as JArray??new JArray()).Any(tag=>tag.ToString()=="urban-native-fitted-boundary")).ToArray();
            if(rows.Length==0)return;
            if(definition.Value<string>("id")!="relayStation"||rows.Length!=11)
                throw new InvalidOperationException("Unexpected fitted native boundary owner/count");
            var sourceIds=new HashSet<string>(StringComparer.Ordinal);
            var retired=RoaCanonicalSourceTransforms.AuthoredRetiredObjects(definition);
            foreach(var row in rows)
            {
                string id=row.Value<string>("id");
                var scale=row["scale"];var rotation=row["rotation"];
                if(string.IsNullOrEmpty(id)||!sourceIds.Add(id)||retired.ContainsKey(id)
                    ||row.Value<string>("model")!="scrapWallSegment"||row.Value<string>("collision")!="solid"
                    ||row["urbanPlacement"]?.Value<string>("kind")!="dry-boundary-wall"
                    ||row["urbanPlacement"]?.Value<string>("support")!="individual-terrain-contact"
                    ||!(row["collisionParts"] is JArray parts)||parts.Count==0
                    ||scale?.Value<float>("x")!=1f||scale?.Value<float>("y")!=1f||scale?.Value<float>("z")!=1f
                    ||(rotation?.Value<float>("x")??0)!=0f||(rotation?.Value<float>("z")??0)!=0f)
                    throw new InvalidOperationException("Invalid authored fitted native boundary "+id);
                var matches=location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true)
                    .Where(marker=>marker.StableObjectId==id).ToArray();
                if(matches.Length>1)throw new InvalidOperationException("Duplicate native fitted boundary "+id);
                if(matches.Length==0)InstantiateAuthoredNativeObject(location,row,id);
                else
                {
                    if(matches[0].ServerArchetypeId!="scrapWallSegment")throw new InvalidOperationException("Fitted native boundary archetype differs "+id);
                    var instance=matches[0].gameObject;
                    foreach(var collider in instance.GetComponentsInChildren<Collider>(true))if(!collider.isTrigger)collider.enabled=false;
                    RoaZoneAssembler.ConfigureCollision(instance,row.ToObject<LocationObject>());
                }
            }
        }
        private static GameObject InstantiateAuthoredNativeObject(RoaUnityLocationScene location,JObject source,string id)
        {
            string model=source.Value<string>("model");
            // Restoring a previously submerged optional object must use its
            // authored native prefab, never a proxy or a new gameplay identity.
            GameObject prefab=RoaZoneKitCatalog.Instance?.Find(source.Value<string>("prefab")??model);
            if(prefab==null)throw new InvalidOperationException("Missing archived native prefab "+_id+"/"+id+"/"+model);
            Transform parent=location.transform.Find("StaticContent_EDITABLE/GameplayObjects_EDITABLE")??location.transform;
            if((parent.lossyScale-Vector3.one).sqrMagnitude>1e-8f)
                throw new InvalidOperationException("Archived object parent must preserve authored world scale "+_id+"/"+id);
            var instance=(GameObject)PrefabUtility.InstantiatePrefab(prefab,parent);
            instance.name="Gameplay_"+id;
            var position=source["surfaceSourcePosition"]??source["position"];
            instance.transform.position=new Vector3(position?.Value<float>("x")??0,position?.Value<float>("y")??0,position?.Value<float>("z")??0);
            var rotation=source["rotation"];
            instance.transform.rotation=Quaternion.Euler((rotation?.Value<float>("x")??0)*Mathf.Rad2Deg,(rotation?.Value<float>("y")??0)*Mathf.Rad2Deg,(rotation?.Value<float>("z")??0)*Mathf.Rad2Deg);
            var scale=source["scale"];
            if(scale!=null)instance.transform.localScale=new Vector3(scale.Value<float>("x"),scale.Value<float>("y"),scale.Value<float>("z"));
            RealmOfAshes.Game.RoaApocalypseVisuals.EnsureRecoveredMappedNativePose(instance.transform,model,source.Value<string>("prefab"),model=="waterTank"?source.ToObject<RealmOfAshes.World.LocationObject>():null);
            bool movement=KromkaWorldSceneExporter.CollisionBlocksMovement(source.Value<string>("collision"));
            // Restored solid props use the same authored primitive mask as ordinary zone instances.
            // Imported physical colliders must not duplicate the server-owned CollisionParts; keep hover triggers.
            if(movement && string.Equals(source.Value<string>("collision"),"solid",StringComparison.OrdinalIgnoreCase)
                && source["collisionParts"] is JArray authoredParts && authoredParts.Count>0)
            {
                foreach(var collider in instance.GetComponentsInChildren<Collider>(true))if(!collider.isTrigger)collider.enabled=false;
                RoaZoneAssembler.ConfigureCollision(instance,source.ToObject<LocationObject>());
            }
            if(!movement)foreach(var collider in instance.GetComponentsInChildren<Collider>(true))collider.enabled=false;
            var vision=RoaAuthoredVision.FromConfig(source["vision"] as JObject);
            string[] tags=source["tags"]?.ToObject<string[]>()??Array.Empty<string>();
            var marker=instance.GetComponent<KromkaPlacedObjectAuthoring>()??instance.AddComponent<KromkaPlacedObjectAuthoring>();
            marker.Configure(id,model,source.Value<string>("role")??string.Empty,tags,true,movement,
                vision==RoaAuthoredVision.Kind.Block,vision==RoaAuthoredVision.Kind.Cover);
            var bridge=instance.GetComponent<RoaUnityLocationObject>()??instance.AddComponent<RoaUnityLocationObject>();bridge.Configure(id);
            return instance;
        }
        private static void PreserveCanonicalRelayQuestPassThrough(RoaUnityLocationScene location,
            Dictionary<string,JObject> authoredRows)
        {
            if(_id!="z_13_10")return;
            const string id="relay_outpost_antenna";
            if(!authoredRows.TryGetValue(id,out JObject row)
                || row.Value<string>("model")!="relayAntenna"
                || row["interactive"]?.Value<string>("kind")!="questObject"
                || row["interactive"]?.Value<string>("questObjective")!="recover_measurement_block"
                || row["vision"]?.Value<bool>("blocks")!=true)
                throw new InvalidOperationException("Canonical quest antenna guard failed "+_id+"/"+id);
            var tags=(row["tags"] as JArray??new JArray()).Select(t=>t.ToString()).ToArray();
            if(!tags.Contains("interactive") || !tags.Contains("quest-object"))
                throw new InvalidOperationException("Quest antenna pass-through tags missing "+id);
            var matches=location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true)
                .Where(m=>m.StableObjectId==id).ToArray();
            if(matches.Length!=1)throw new InvalidOperationException("Quest antenna marker count "+matches.Length);
            var marker=matches[0];
            if(marker.ServerArchetypeId!=string.Empty || marker.ServerAuthoritative || !marker.BlocksVision
                || !marker.GameplayTags.SequenceEqual(tags))
                throw new InvalidOperationException("Quest antenna native/metadata guard failed "+id);
            // Server PASS_THROUGH_TAGS already makes this exact interactive quest row nonblocking.
            // Match that authority without editing tags, native geometry, TRS or sight semantics.
            foreach(var collider in marker.GetComponentsInChildren<Collider>(true))collider.enabled=false;
            marker.Configure(marker.StableObjectId,marker.ServerArchetypeId,marker.Role,marker.GameplayTags.ToArray(),
                marker.ServerAuthoritative,false,marker.BlocksVision,marker.ProvidesLowCover);
        }
        private static void RestoreGeologicalCollisionMasks(RoaUnityLocationScene location,
            Dictionary<string,JObject> authoredRows)
        {
            foreach(var marker in location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true))
            {
                if(!authoredRows.TryGetValue(marker.StableObjectId,out JObject row)
                    || row.Value<string>("model")!="quarry_face"
                    || !marker.StableObjectId.EndsWith("-cut-face",StringComparison.Ordinal))continue;
                if(!marker.BlocksMovement || row["collisionParts"] is not JArray expected || expected.Count!=27)
                    throw new InvalidOperationException("Missing authored geological collision mask "+marker.StableObjectId);
                foreach(var mesh in marker.GetComponentsInChildren<MeshCollider>(true))
                {
                    if(!mesh.name.StartsWith("Geological",StringComparison.Ordinal))
                        throw new InvalidOperationException("Unexpected geological MeshCollider "+marker.StableObjectId+"/"+mesh.name);
                    // A cut face already has primitive BoxColliders under its Collision child.
                    // New visual strata must not introduce extra client-only blocking geometry.
                    mesh.enabled=false;
                }
                AssertPrimitiveCollisionMask(marker,expected,"Geological");
            }
        }
        private static void RestoreGeckoEndCapCollisionMasks(RoaUnityLocationScene location,
            Dictionary<string,JObject> authoredRows)
        {
            if(_id!="z_16_04")return;
            var ids=new HashSet<string>(StringComparer.Ordinal) {
                "facility_geckoCanyon_fallen_strata_-15", "facility_geckoCanyon_fallen_strata_15",
                "facility_geckoCanyon_stratified_rear_-15", "facility_geckoCanyon_stratified_rear_15",
                "facility_geckoCanyon_stratified_wall_-15", "facility_geckoCanyon_stratified_wall_15"
            };
            int found=0;
            foreach(var marker in location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true))
            {
                if(!ids.Contains(marker.StableObjectId))continue;
                found++;
                int count=marker.StableObjectId.Contains("fallen_strata")?15:28;
                if(!authoredRows.TryGetValue(marker.StableObjectId,out JObject row)
                    || !marker.BlocksMovement || row["collisionParts"] is not JArray expected || expected.Count!=count)
                    throw new InvalidOperationException("Missing authored Gecko collision mask "+marker.StableObjectId);
                int endCaps=0;
                foreach(var mesh in marker.GetComponentsInChildren<MeshCollider>(true))
                {
                    if(mesh.name=="SedimentaryEndCaps") { mesh.enabled=false;endCaps++; }
                    else if(mesh.enabled && mesh.gameObject.activeInHierarchy)
                        throw new InvalidOperationException("Unexpected Gecko MeshCollider "+marker.StableObjectId+"/"+mesh.name);
                }
                if(endCaps!=1)throw new InvalidOperationException("Gecko end-cap count "+marker.StableObjectId+": "+endCaps);
                AssertPrimitiveCollisionMask(marker,expected,"Gecko");
            }
            if(found!=ids.Count)throw new InvalidOperationException("Gecko outcrop markers found "+found+"/"+ids.Count);
        }
        private static bool CloseMaskNumber(JToken a,JToken b)
        {
            double x=a?.Value<double>()??double.NaN,y=b?.Value<double>()??double.NaN;
            return !double.IsNaN(x)&&!double.IsNaN(y)&&Math.Abs(x-y)<=0.0015;
        }
        private static bool SameMaskPart(JToken actual,JToken expected)
        {
            if(actual is not JObject || expected is not JObject)return false;
            if(!CloseMaskNumber(actual["center"]?["x"],expected["center"]?["x"])
                || !CloseMaskNumber(actual["center"]?["z"],expected["center"]?["z"]))return false;
            if(actual["radius"]!=null)
                return expected["size"]==null && CloseMaskNumber(actual["radius"],expected["radius"]);
            return expected["radius"]==null
                && CloseMaskNumber(actual["size"]?["x"],expected["size"]?["x"])
                && CloseMaskNumber(actual["size"]?["z"],expected["size"]?["z"])
                && Math.Abs((actual["rotationY"]?.Value<double>()??0)-(expected["rotationY"]?.Value<double>()??0))<=0.0015;
        }
        private static double MaskPartMaxDelta(JToken a,JToken b)
        {
            var differences=new List<double> {
                Math.Abs(a["center"]["x"].Value<double>()-b["center"]["x"].Value<double>()),
                Math.Abs(a["center"]["z"].Value<double>()-b["center"]["z"].Value<double>())
            };
            if(a["radius"]!=null)differences.Add(Math.Abs(a["radius"].Value<double>()-b["radius"].Value<double>()));
            else {
                differences.Add(Math.Abs(a["size"]["x"].Value<double>()-b["size"]["x"].Value<double>()));
                differences.Add(Math.Abs(a["size"]["z"].Value<double>()-b["size"]["z"].Value<double>()));
                differences.Add(Math.Abs((a["rotationY"]?.Value<double>()??0)-(b["rotationY"]?.Value<double>()??0)));
            }
            return differences.Max();
        }
        private static void AssertPrimitiveCollisionMask(KromkaPlacedObjectAuthoring marker,JArray expected,string kind)
        {
            var transform=marker.transform;
            Vector3 euler=transform.eulerAngles*Mathf.Deg2Rad;
            var actual=KromkaWalkCollision.Parts(KromkaWalkCollision.Shapes(marker.gameObject),
                new Vector3((float)KromkaWalkCollision.Round(transform.position.x),0f,
                    (float)KromkaWalkCollision.Round(transform.position.z)),
                KromkaWalkCollision.Round(euler.y),
                new Vector3((float)KromkaWalkCollision.Round(transform.lossyScale.x),1f,
                    (float)KromkaWalkCollision.Round(transform.lossyScale.z)));
            if(actual.Count!=expected.Count)
                throw new InvalidOperationException(kind+" primitive collision mask changed "+marker.StableObjectId
                    +": expected "+expected.Count+" parts, found "+actual.Count);
            var used=new bool[expected.Count];
            double maxDelta=0;
            string firstDifference=null;
            foreach(JToken part in actual)
            {
                int match=-1;
                for(int i=0;i<expected.Count;i++)if(!used[i]&&SameMaskPart(part,expected[i])){match=i;break;}
                if(match>=0)
                {
                    used[match]=true;
                    double delta=MaskPartMaxDelta(part,expected[match]);
                    maxDelta=Math.Max(maxDelta,delta);
                    if(delta>0 && firstDifference==null)
                        firstDifference="actual "+part.ToString(Formatting.None)+", authored "+expected[match].ToString(Formatting.None);
                    continue;
                }
                var nearest=expected.OfType<JObject>()
                    .OrderBy(candidate=>Math.Abs((part["center"]?["x"]?.Value<double>()??0)-(candidate["center"]?["x"]?.Value<double>()??0))
                        +Math.Abs((part["center"]?["z"]?.Value<double>()??0)-(candidate["center"]?["z"]?.Value<double>()??0)))
                    .FirstOrDefault();
                throw new InvalidOperationException(kind+" primitive collision mask mismatch "+marker.StableObjectId
                    +": actual "+part.ToString(Formatting.None)+", nearest authored "+nearest?.ToString(Formatting.None)
                    +", maxDelta="+(nearest==null?"unavailable":MaskPartMaxDelta(part,nearest)
                        .ToString("F6",System.Globalization.CultureInfo.InvariantCulture)));
            }
            Debug.Log("[SECTOR COLLISION MASK] "+kind+" "+marker.StableObjectId+" "
                +actual.Count+" parts, maxDelta="+maxDelta.ToString("F6",System.Globalization.CultureInfo.InvariantCulture)
                +(firstDifference==null?" exact":"; first "+firstDifference));
        }
        private static Mesh SaveMesh(Mesh mesh)
        {
            if(Saved.TryGetValue(mesh,out Object prior))return (Mesh)prior;
            Mesh copy=Object.Instantiate(mesh);copy.name=mesh.name+"_"+(++_part);
            AssetDatabase.AddObjectToAsset(copy,_bundle);Saved.Add(mesh,copy);return copy;
        }
        private static Material SaveMaterial(Material material)
        {
            if(material==null || AssetDatabase.Contains(material))return material;
            if(Saved.TryGetValue(material,out Object prior))return (Material)prior;
            Material copy=Object.Instantiate(material);copy.name=material.name+"_"+(++_part);
            foreach(string property in copy.GetTexturePropertyNames())
                if(copy.GetTexture(property) is Texture2D texture && !AssetDatabase.Contains(texture))copy.SetTexture(property,SaveTexture(texture));
            AssetDatabase.AddObjectToAsset(copy,_bundle);Saved.Add(material,copy);return copy;
        }
        private static Texture2D SaveTexture(Texture2D texture)
        {
            if(Saved.TryGetValue(texture,out Object prior))return (Texture2D)prior;
            string path=Folder+"/"+_id+"_"+(++_part)+".png";
            File.WriteAllBytes(path,texture.EncodeToPNG());AssetDatabase.ImportAsset(path);
            var importer=(TextureImporter)AssetImporter.GetAtPath(path);
            importer.sRGBTexture=texture.isDataSRGB;importer.mipmapEnabled=true;
            importer.wrapMode=texture.wrapMode;importer.textureCompression=TextureImporterCompression.Compressed;
            importer.maxTextureSize=Mathf.Max(texture.width,texture.height);importer.SaveAndReimport();
            Texture2D result=AssetDatabase.LoadAssetAtPath<Texture2D>(path);Saved.Add(texture,result);return result;
        }
    }
}

