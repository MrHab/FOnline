using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Kromka;
using Kromka.Authoring;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using Object=UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    public static class RoaWorldSurfaceBaker
    {
        private const string AssetPath="Assets/Art/Kromka/WorldSectorSurfaces.asset";
        private const string RootName="PreparedWorldSectors_AUTHORED";
        private static Mesh _bundle;
        private static RoaWorldSurfacePendingAssets _pendingSector;
        private static readonly Dictionary<Object,Object> Saved=new Dictionary<Object,Object>();
        private static readonly Dictionary<string,Material> TransientMaterials=new Dictionary<string,Material>();
        private static int _part;
        private static Material _roadMaterial;
        [MenuItem("Realm of Ashes/World map/Bake all prepared sectors")]
        public static void Run()
        { Run(true); }
        public static void RunSavedSelection()
        {
            string requested=Environment.GetEnvironmentVariable("ROA_WORLD_SECTOR_IDS");
            if(string.IsNullOrWhiteSpace(requested))throw new InvalidOperationException("Specify saved overview sectors");
            var ids=requested.Split(',').Select(id=>id.Trim()).ToArray();
            RoaCivicWorldOverviewRefresh.WithSavedSectorProfiles(ids,()=>Run(false));
        }
        internal static void Run(bool exitBatch)
        {
            try{Bake();if(exitBatch&&Application.isBatchMode)EditorApplication.Exit(0);}
            catch(Exception error){Debug.LogException(error);if(exitBatch&&Application.isBatchMode)EditorApplication.Exit(1);else throw;}
        }
        private static bool IsGroundOverlay(MeshRenderer renderer)=>renderer.name.EndsWith("_SURFACE_MEP",StringComparison.Ordinal)
            &&renderer.sharedMaterials.Any(m=>m!=null&&m.shader!=null&&m.shader.name=="Realm of Ashes/Kromka Global Silent Ring");
        private static bool IsSourceWater(MeshRenderer renderer)=>renderer.name=="CleanWater_SURFACE_MEP"
            ||renderer.name=="ToxicWater_SURFACE_MEP"||renderer.name=="KarstWater_SURFACE_MEP";
        private static bool IsSourceRoad(MeshRenderer renderer)=>renderer.name=="RoadCores_SURFACE_MEP";
        private static bool IsTransientEditorPreview(Component component)=>Parents(component.transform)
            .Any(t=>(t.gameObject.hideFlags&HideFlags.DontSaveInEditor)!=0);
        private static RoaMeshSurfaceHeight GroundSampler(Mesh mesh,Transform source,Transform map)
        {
            Vector3[] positions=mesh.vertices.Select(v=>map.InverseTransformPoint(source.TransformPoint(v))).ToArray();
            string diagnostic=Environment.GetEnvironmentVariable("ROA_WORLD_GROUND_DIAGNOSTIC");
            if(!string.IsNullOrWhiteSpace(diagnostic))File.WriteAllText(diagnostic,JsonConvert.SerializeObject(new {
                mesh=mesh.name,path=AssetDatabase.GetAssetPath(mesh),vertices=positions.Select(v=>new[]{v.x,v.y,v.z}),indices=mesh.triangles
            },Formatting.None));
            return new RoaMeshSurfaceHeight(positions,mesh.triangles);
        }
        private static Rect[] PreparedCells()=>RoaSectorSurface.AllProfiles.OrderBy(p=>p.zoneId,StringComparer.Ordinal)
            .Select(p=>Rect.MinMaxRect((p.mapMinX-190)*.1f,(150-p.mapMinY-20)*.1f,(p.mapMinX+20-190)*.1f,(150-p.mapMinY)*.1f)).ToArray();

        /// <summary>Regenerates the saved decorative land cuts without rebuilding sector architecture.</summary>
        public static void RunLandOverlayWaterClip()
        {
            try
            {
                Scene scene=EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.WorldMapScenePath);
                var map=Object.FindFirstObjectByType<RoaUnityGlobalMapScene>();
                if(map.GetComponentInChildren<RoaWorldExteriorSurface>(true)!=null)
                    throw new InvalidOperationException("Legacy land-overlay clipping is obsolete for the authored world exterior; rebuild its exterior source instead");
                var originals=map.GetComponentsInChildren<RoaWorldMapSectorAppearance>(true)
                    .Single(a=>a.OriginalRenderers!=null&&a.OriginalRenderers.Length>0);
                var sources=new Dictionary<MeshRenderer,Mesh>();
                for(int i=0;i<originals.OriginalRenderers.Length;i++)sources.Add(originals.OriginalRenderers[i],originals.OriginalMeshes[i]);
                var renderers=scene.GetRootGameObjects().SelectMany(g=>g.GetComponentsInChildren<MeshRenderer>(true)).ToArray();
                var land=renderers.Single(r=>r.name=="KromkaLandmass_Relief_100pct");
                var banks=RoaNaturalBanks.LoadRequired();
                Mesh canonicalLand=RoaWorldReliefBackground.Project(sources.TryGetValue(land,out var landMesh)?landMesh:land.GetComponent<MeshFilter>().sharedMesh,
                    land.transform,map.transform,Resources.Load<RoaGlobalMapRelief>(RoaGlobalMapRelief.ResourceKey),banks:banks);
                if(!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ROA_WORLD_GROUND_DIAGNOSTIC")))GroundSampler(canonicalLand,land.transform,map.transform);
                var water=RoaWorldSurfaceMeshClip.WaterFootprints(renderers.Where(IsSourceWater)
                    .Select(r=>(sources.TryGetValue(r,out var mesh)?mesh:r.GetComponent<MeshFilter>().sharedMesh,r.transform)),map.transform);
                if(water.Length==0)throw new InvalidOperationException("Canonical authored water footprints are missing");
                _bundle=AssetDatabase.LoadAssetAtPath<Mesh>(AssetPath);_part=AssetDatabase.LoadAllAssetsAtPath(AssetPath).Length;
                Rect[] cells=PreparedCells();int count=0;
                var changed=originals.OriginalRenderers.ToList();var meshes=originals.OriginalMeshes.ToList();var enabled=originals.OriginalEnabled.ToList();
                foreach(var renderer in renderers.Where(IsGroundOverlay))
                {
                    var filter=renderer.GetComponent<MeshFilter>();
                    if(!sources.TryGetValue(renderer,out Mesh original))
                    {
                        original=filter.sharedMesh;changed.Add(renderer);meshes.Add(original);enabled.Add(renderer.enabled);
                    }
                    Mesh outside=RoaWorldSurfaceMeshClip.Subtract(original,renderer.transform,map.transform,cells);
                    Mesh clipped=RoaWorldSurfaceMeshClip.SubtractWater(outside,renderer.transform,map.transform,water);
                    Mesh projected=RoaWorldSurfaceMeshClip.ProjectGround(clipped,renderer.transform,map.transform,canonicalLand,land.transform);
                    Object.DestroyImmediate(clipped);clipped=RoaWorldReliefBackground.Project(projected,renderer.transform,map.transform,
                        Resources.Load<RoaGlobalMapRelief>(RoaGlobalMapRelief.ResourceKey),.002f,banks);Object.DestroyImmediate(projected);
                    Object.DestroyImmediate(outside);Mesh previous=filter.sharedMesh;
                    Save(clipped);filter.sharedMesh=clipped;renderer.enabled=clipped.triangles.Length>0;
                    if(previous!=original&&AssetDatabase.GetAssetPath(previous)==AssetPath)Object.DestroyImmediate(previous,true);
                    PrefabUtility.RecordPrefabInstancePropertyModifications(renderer);PrefabUtility.RecordPrefabInstancePropertyModifications(filter);
                    count++;Debug.Log("[WORLD LAND WATER CLIP] "+renderer.name+"; canonical vertices "+original.vertexCount+"; saved vertices "+clipped.vertexCount);
                }
                Object.DestroyImmediate(canonicalLand);
                originals.OriginalRenderers=changed.ToArray();originals.OriginalMeshes=meshes.ToArray();originals.OriginalEnabled=enabled.ToArray();
                AssetDatabase.SaveAssets();EditorSceneManager.MarkSceneDirty(scene);EditorSceneManager.SaveScene(scene);
                EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.WorldMapScenePath);
                var saved=Object.FindFirstObjectByType<RoaUnityGlobalMapScene>().GetComponentsInChildren<MeshRenderer>(true).Where(IsGroundOverlay).ToArray();
                if(count==0||saved.Length!=count||saved.Any(r=>!AssetDatabase.Contains(r.GetComponent<MeshFilter>().sharedMesh)))
                    throw new InvalidOperationException("Saved land overlay water cuts are incomplete");
                Debug.Log("[WORLD LAND WATER CLIP] PASS: "+count+" ground overlays rebuilt from canonical originals; "+water.Length+" authored water footprints; saved and reloaded.");
                if(Application.isBatchMode)EditorApplication.Exit(0);
            }
            catch(Exception error){Debug.LogException(error);if(Application.isBatchMode)EditorApplication.Exit(1);else throw;}
        }
        // The local baker has already projected, painted, persisted and reloaded
        // these scenes. World architecture consumes their renderers, not a new
        // RoaLocalTerrain instance or its private paint caches.
        private static string CurrentSavedSurfaceVersion(string repository)
        {
            using(var stream=File.OpenText(Path.Combine(repository,"data/kromka/sector-surfaces.json")))
            using(var reader=new JsonTextReader(stream))
            {
                if(!reader.Read()||reader.TokenType!=JsonToken.StartObject)return null;
                while(reader.Read()&&reader.TokenType!=JsonToken.EndObject)
                {
                    if(reader.TokenType!=JsonToken.PropertyName||reader.Depth!=1)return null;
                    string key=(string)reader.Value;
                    if(!reader.Read())return null;
                    if(key=="sourceHash")return reader.TokenType==JsonToken.String?(string)reader.Value:null;
                    reader.Skip();
                }
            }
            return null;
        }
        private static bool HasCurrentSavedLocalSurface(RoaSectorSurface.Profile profile,
            RoaUnityLocationScene location,string definitionText,string currentVersion)
            =>SavedLocalSurfaceProblem(profile,location,definitionText,currentVersion)==null;
        internal static string SavedLocalSurfaceProblem(RoaSectorSurface.Profile profile,
            RoaUnityLocationScene location,string definitionText,string currentVersion)
        {
            if(profile.legacyDam||string.IsNullOrEmpty(currentVersion)
                ||!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("ROA_SURFACE_PREVIEW_INPUT")))return "legacy/preview or missing surface version";
            bool oldStamp=JObject.Parse(definitionText).Value<string>("sectorSurfaceVersion")!=currentVersion;
            var ground=location.GroundRenderer;
            var surface=ground!=null?ground.GetComponent<RoaSectorSurface>():null;
            if(surface==null||ground.GetComponent<MeshFilter>()?.sharedMesh==null)return "missing saved surface owner/mesh";
            if(oldStamp)
            {
                if(Environment.GetEnvironmentVariable("ROA_REQUIRE_SAVED_SURFACES")!="1"||!SavedGeometryMatchesCurrent(profile,ground))return "saved surface version differs and current geometry is not proven identical";
                Debug.Log("[SAVED CITY GEOMETRY] "+profile.locationId+": every indexed triangle matches current profile; older whole-world stamp retained");
            }
            // Sector is a nonserialized auto-property; ordinary Editor scene
            // loading does not call the runtime Bind. Authenticate the actual
            // serialized owner/collider instead of requiring a new projection.
            var savedSurface=new SerializedObject(surface);
            var owner=savedSurface.FindProperty("_locationId");
            var savedCollider=savedSurface.FindProperty("_surfaceCollider")?.objectReferenceValue as MeshCollider;
            if(owner==null||owner.stringValue!=profile.locationId||savedCollider==null
                ||savedCollider.transform!=ground.transform||savedCollider.sharedMesh==null)return "serialized owner/collider differs";
            foreach(var filter in location.GetComponentsInChildren<MeshFilter>(true))
                if(!IsTransientEditorPreview(filter)&&filter.sharedMesh!=null&&!AssetDatabase.Contains(filter.sharedMesh))return "nonpersistent mesh: "+filter.name;
            foreach(var collider in location.GetComponentsInChildren<MeshCollider>(true))
                if(!IsTransientEditorPreview(collider)&&collider.sharedMesh!=null&&!AssetDatabase.Contains(collider.sharedMesh))return "nonpersistent collision mesh: "+collider.name;
            foreach(var renderer in location.GetComponentsInChildren<MeshRenderer>(true))
            {
                if(IsTransientEditorPreview(renderer)||renderer.GetComponent<TextMesh>()!=null||renderer.GetComponentInParent<TMPro.TMP_Text>()!=null)continue;
                var materials=renderer.sharedMaterials;
                if(materials.Length==0||materials.Any(m=>m==null||!AssetDatabase.Contains(m)||m.shader==null))return "nonpersistent/missing material: "+renderer.name;
                foreach(var material in materials)
                    foreach(string property in material.GetTexturePropertyNames())
                    {
                        Texture texture=material.GetTexture(property);
                        if(texture!=null&&!EditorUtility.IsPersistent(texture))return "nonpersistent texture: "+renderer.name+"/"+property;
                    }
            }
            return null;
        }
        private static bool SavedGeometryMatchesCurrent(RoaSectorSurface.Profile profile,Renderer ground)
        {
            Mesh reference=null,visible=null;
            try
            {
                reference=RoaWorldSurfaceGround.Build(profile,Resources.Load<RoaGlobalMapRelief>(RoaGlobalMapRelief.ResourceKey),RoaSectorRailInfrastructure.TerrainSegments(profile));
                visible=RoaSectorRailInfrastructure.VisibleTerrain(reference,profile);
                string Fingerprint(Mesh mesh,Matrix4x4 frame)
                {
                    var vertices=mesh.vertices.Select(v=>frame.MultiplyPoint3x4(v)).Select(v=>Mathf.RoundToInt(v.x*1000)+","+Mathf.RoundToInt(v.y*1000)+","+Mathf.RoundToInt(v.z*1000)).ToArray();
                    var indices=mesh.triangles;var faces=new string[indices.Length/3];
                    for(int i=0;i<indices.Length;i+=3){var face=new[]{vertices[indices[i]],vertices[indices[i+1]],vertices[indices[i+2]]};Array.Sort(face,StringComparer.Ordinal);faces[i/3]=string.Join(";",face);}
                    Array.Sort(faces,StringComparer.Ordinal);
                    using(var hash=System.Security.Cryptography.SHA256.Create())return Convert.ToBase64String(hash.ComputeHash(System.Text.Encoding.UTF8.GetBytes(string.Join("\n",faces))));
                }
                Mesh candidate=ground.GetComponent<MeshFilter>().sharedMesh;
                var excavation=ground.GetComponent<RoaDamExcavationSource>();
                if(RoaDamGroundExcavation.Active(profile)&&excavation!=null&&excavation.Revision==RoaDamGroundExcavation.Revision)
                {
                    if(excavation.OriginalGround==null||candidate!=excavation.PreparedGround
                        ||ground.GetComponent<MeshCollider>()?.sharedMesh!=candidate)return false;
                    // Authenticate the unchanged canonical input first. The
                    // saved wet-side finish intentionally has another topology
                    // after clipping the soil out from underneath concrete.
                    if(Fingerprint(excavation.OriginalGround,ground.transform.localToWorldMatrix)!=Fingerprint(visible,Matrix4x4.identity))return false;
                    var original=new RoaMeshSurfaceHeight(excavation.OriginalGround);
                    foreach(var v in candidate.vertices)
                        if(!original.TryHeight(v.x,v.z,out float height)
                            ||Mathf.Abs(v.y-RoaDamGroundExcavation.Apply(profile,v.x,v.z,height))>.005f)return false;
                    return true;
                }
                if(profile.locationId=="sluiceCity"&&profile.zoneId=="z_08_13")return RoaStvorSavedSurfaceChain.Matches(profile,ground,visible);
                return Fingerprint(candidate,ground.transform.localToWorldMatrix)==Fingerprint(visible,Matrix4x4.identity);
            }
            finally{if(visible!=null&&visible!=reference)Object.DestroyImmediate(visible);if(reference!=null)Object.DestroyImmediate(reference);}
        }
        private static void Bake()
        {
            Saved.Clear();TransientMaterials.Clear();_part=0;
            var profiles=RoaSectorSurface.AllProfiles.OrderBy(p=>p.zoneId,StringComparer.Ordinal).ToArray();
            string selectedText=Environment.GetEnvironmentVariable("ROA_WORLD_SECTOR_IDS");
            bool partial=!string.IsNullOrWhiteSpace(selectedText);
            var selectedIds=new HashSet<string>((selectedText??"").Split(new[]{',',';',' ','\t','\r','\n'},StringSplitOptions.RemoveEmptyEntries),StringComparer.Ordinal);
            var bakeProfiles=partial?profiles.Where(p=>selectedIds.Contains(p.zoneId)||selectedIds.Contains(p.locationId)).ToArray():profiles;
            if(partial&&(bakeProfiles.Length==0||selectedIds.Any(id=>!bakeProfiles.Any(p=>p.zoneId==id||p.locationId==id))))
                throw new InvalidOperationException("Unknown ROA_WORLD_SECTOR_IDS selection: "+selectedText);
            string repository=Path.GetFullPath(Path.Combine(Application.dataPath,"../.."));
            Scene global=EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.WorldMapScenePath);
            var map=Object.FindFirstObjectByType<RoaUnityGlobalMapScene>();
            var exterior=map.GetComponentInChildren<RoaWorldExteriorSurface>(true);
            var existing=map.GetComponentsInChildren<RoaWorldMapSectorAppearance>(true);
            Transform previous=map.GetComponentsInChildren<Transform>(true).FirstOrDefault(t=>t.name==RootName);
            var originalOwners=existing.Where(a=>a.OriginalRenderers!=null&&a.OriginalRenderers.Length>0).ToArray();
            MeshRenderer[] retainedRenderers=null;Mesh[] retainedMeshes=null;bool[] retainedEnabled=null;string retainedOwnerName=null;
            if(partial)
            {
                if(previous==null||existing.Length!=profiles.Length||(exterior==null&&originalOwners.Length!=1)
                    ||profiles.Any(p=>existing.Count(a=>a.name==p.zoneId+"_LocalAppearance")!=1))
                    throw new InvalidOperationException("Partial world bake requires the complete saved sector roots and, for legacy terrain, one canonical-original owner");
                if(exterior==null)
                {
                var owner=originalOwners[0];retainedRenderers=owner.OriginalRenderers;retainedMeshes=owner.OriginalMeshes;retainedEnabled=owner.OriginalEnabled;retainedOwnerName=owner.name;
                if(retainedMeshes==null||retainedEnabled==null||retainedRenderers.Length!=retainedMeshes.Length||retainedRenderers.Length!=retainedEnabled.Length
                    ||retainedRenderers.Any(r=>r==null)||retainedMeshes.Any(m=>m==null))
                    throw new InvalidOperationException("Incomplete canonical-original closure for partial world bake");
                }
                _bundle=AssetDatabase.LoadAssetAtPath<Mesh>(AssetPath);
                if(_bundle==null)throw new InvalidOperationException("Missing saved world clipping asset bundle");
                _roadMaterial=AssetDatabase.LoadAllAssetsAtPath(AssetPath).OfType<Material>().SingleOrDefault(m=>m.name.StartsWith("WorldSectorDirtRoad_",StringComparison.Ordinal));
                if(_roadMaterial==null)throw new InvalidOperationException("Missing saved world road material");
                foreach(var old in existing.Where(a=>bakeProfiles.Any(p=>a.name==p.zoneId+"_LocalAppearance")))Object.DestroyImmediate(old.gameObject);
            }
            else
            {
            foreach(var old in exterior==null?existing:Array.Empty<RoaWorldMapSectorAppearance>())
                if(old.OriginalRenderers!=null)for(int i=0;i<old.OriginalRenderers.Length;i++)
                {
                    var renderer=old.OriginalRenderers[i];if(renderer==null)continue;
                    renderer.enabled=old.OriginalEnabled[i];renderer.GetComponent<MeshFilter>().sharedMesh=old.OriginalMeshes[i];
                    PrefabUtility.RecordPrefabInstancePropertyModifications(renderer);
                    PrefabUtility.RecordPrefabInstancePropertyModifications(renderer.GetComponent<MeshFilter>());
                }
            if(previous!=null)Object.DestroyImmediate(previous.gameObject);
            foreach(var old in map.GetComponentsInChildren<RoaWorldMapSectorAppearance>(true))Object.DestroyImmediate(old.gameObject);
            }
            JObject authoredMap=JObject.Parse(File.ReadAllText(Path.Combine(repository,"data/global-map.json")));
            var banks=RoaNaturalBanks.LoadRequired();
            RemoveObsoleteNorthernDamPresentation(map.transform);
            foreach(var anchor in map.GetComponentsInChildren<RoaGlobalMapNodeAnchor>(true))
            {
                if(anchor.GetComponentInParent<RoaWorldExteriorSurface>()!=null)continue;
                JObject node=((JArray)authoredMap["nodes"]).OfType<JObject>().FirstOrDefault(n=>n.Value<string>("id")==anchor.NodeId);
                if(node==null)continue;
                float x=node.Value<float>("x"),y=node.Value<float>("y");
                var profile=RoaSectorSurface.AllProfiles.FirstOrDefault(p=>x>=p.mapMinX&&x<=p.mapMinX+20&&y>=p.mapMinY&&y<=p.mapMinY+20);
                if(profile==null)
                {
                    if(partial)continue;
                    if(exterior!=null)
                    {
                        if(exterior.TryHeight(new Vector2(x,y),out float exteriorHeight))
                        {
                            anchor.transform.position=map.transform.TransformPoint(new Vector3((x-190)*.1f,exteriorHeight,(150-y)*.1f));
                            PrefabUtility.RecordPrefabInstancePropertyModifications(anchor.transform);
                        }
                        continue;
                    }
                    var field=Resources.Load<RoaGlobalMapRelief>(RoaGlobalMapRelief.ResourceKey);
                    Vector2 source=RoaSectorSurface.SourcePoint(new Vector2(x,y));
                    anchor.transform.position=map.transform.TransformPoint(new Vector3((x-190)*.1f,RoaNaturalBanks.HeightAt(banks,new Vector2(x,y),field.HeightAt(source.x,source.y)),(150-y)*.1f));
                    PrefabUtility.RecordPrefabInstancePropertyModifications(anchor.transform);
                    continue;
                }
                if(partial&&!bakeProfiles.Contains(profile))continue;
                float px=(x-profile.mapMinX-10)/20*profile.width,pz=(profile.mapMinY+10-y)/20*profile.depth;
                float height=profile.datum+RoaSectorSurface.OutdoorHeight(profile,Resources.Load<RoaGlobalMapRelief>(RoaGlobalMapRelief.ResourceKey),px,pz)/profile.gain;
                anchor.transform.position=map.transform.TransformPoint(new Vector3((x-190)*.1f,height,(150-y)*.1f));
                PrefabUtility.RecordPrefabInstancePropertyModifications(anchor.transform);
            }
            var sourceRenderers=global.GetRootGameObjects().SelectMany(g=>g.GetComponentsInChildren<MeshRenderer>(true)).ToArray();
            // Sector presentation keeps its original materials independently of
            // the replaceable exterior geometry and its separate asset bundle.
            Material groundMaterial=exterior!=null
                ?AssetDatabase.LoadAssetAtPath<Material>("Assets/Art/Kromka/Materials/Kromka_GlobalTerrain_MEP.mat")
                :sourceRenderers.First(r=>r.name=="KromkaLandmass_Relief_100pct").sharedMaterial;
            Material waterMaterial=exterior!=null
                ?AssetDatabase.LoadAssetAtPath<Material>("Assets/Art/Kromka/Materials/Kromka_GlobalWater_Clean_MEP.mat")
                :sourceRenderers.First(r=>r.name=="CleanWater_SURFACE_MEP").sharedMaterial;
            if(groundMaterial==null||waterMaterial==null)throw new InvalidOperationException("Missing authored sector overview materials");
            var sourceLand=exterior==null?sourceRenderers.Single(r=>r.name=="KromkaLandmass_Relief_100pct"):null;
            var canonicalSources=new Dictionary<MeshRenderer,Mesh>();
            Mesh canonicalGround=null;
            _bundle=AssetDatabase.LoadAssetAtPath<Mesh>(AssetPath);
            if(!partial)
            {
            if(_bundle==null){_bundle=new Mesh {name="WorldSectorSurfaceAssets"};AssetDatabase.CreateAsset(_bundle,AssetPath);}
            else foreach(Object part in AssetDatabase.LoadAllAssetsAtPath(AssetPath))if(part!=_bundle)Object.DestroyImmediate(part,true);
            _roadMaterial=new Material(Shader.Find("Universal Render Pipeline/Lit")){name="WorldSectorDirtRoad",color=new Color(.27f,.235f,.16f)};
            _roadMaterial.SetFloat("_Smoothness",.05f);Save(_roadMaterial);
            }
            if(exterior==null)
            {
            if(partial)for(int i=0;i<retainedRenderers.Length;i++)canonicalSources.Add(retainedRenderers[i],retainedMeshes[i]);
            Mesh canonicalInput=canonicalSources.TryGetValue(sourceLand,out Mesh canonicalLand)?canonicalLand:sourceLand.GetComponent<MeshFilter>().sharedMesh;
            canonicalGround=RoaWorldReliefBackground.Project(canonicalInput,sourceLand.transform,map.transform,
                Resources.Load<RoaGlobalMapRelief>(RoaGlobalMapRelief.ResourceKey),banks:banks);
            if(!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ROA_WORLD_GROUND_DIAGNOSTIC")))
                GroundSampler(canonicalGround,sourceLand.transform,map.transform);
            }
            var group=partial?previous.gameObject:new GameObject(RootName);
            if(!partial){SceneManager.MoveGameObjectToScene(group,global);group.transform.SetParent(map.StaticContentRoot,false);}
            var integratedPlaces=new HashSet<string>(profiles.Where(p=>p.locationId!=p.zoneId).Select(p=>p.locationId),StringComparer.Ordinal);
            foreach(var profile in profiles)
            {
                string file=profile.locationId==profile.zoneId?"data/zones/authored/"+profile.zoneId+".json":"data/locations/"+profile.locationId+".json";
                JObject definition=JObject.Parse(File.ReadAllText(Path.Combine(repository,file)));
                foreach(JObject site in (definition["sites"] as JArray ?? new JArray()).OfType<JObject>())integratedPlaces.Add(site.Value<string>("id"));
                foreach(JObject facility in (definition["facilities"] as JArray ?? new JArray()).OfType<JObject>())integratedPlaces.Add(facility.Value<string>("id"));
            }
            var cells=profiles.Select(p=>Rect.MinMaxRect((p.mapMinX-190)*.1f,(150-p.mapMinY-20)*.1f,(p.mapMinX+20-190)*.1f,(150-p.mapMinY)*.1f)).ToArray();
            var changed=new List<MeshRenderer>();var originalMeshes=new List<Mesh>();var originalEnabled=new List<bool>();
            // A standalone exterior owns its own terrain, water, props and LOD.
            // Sector rebuilding must never recover or clip legacy background.
            if(exterior==null)
            {
            var waterFootprints=RoaWorldSurfaceMeshClip.WaterFootprints(sourceRenderers.Where(IsSourceWater)
                .Select(r=>(canonicalSources.TryGetValue(r,out Mesh canonicalWater)?canonicalWater:r.GetComponent<MeshFilter>().sharedMesh,r.transform)),map.transform);
            if(partial)
            {
                // Source water may change outside the selected cells. Always recut it
                // and its land overlays from the retained, unmodified author meshes.
                _part=AssetDatabase.LoadAllAssetsAtPath(AssetPath).Length;
                for(int i=0;i<retainedRenderers.Length;i++)
                {
                    var renderer=retainedRenderers[i];
                    if(renderer!=sourceLand&&!IsSourceWater(renderer)&&!IsGroundOverlay(renderer)&&!IsSourceRoad(renderer))continue;
                    Mesh clipped=RoaWorldSurfaceMeshClip.Subtract(retainedMeshes[i],renderer.transform,map.transform,cells);
                    if(IsGroundOverlay(renderer))
                    {
                        Mesh dry=RoaWorldSurfaceMeshClip.SubtractWater(clipped,renderer.transform,map.transform,waterFootprints);
                        Mesh projected=RoaWorldSurfaceMeshClip.ProjectGround(dry,renderer.transform,map.transform,canonicalGround,sourceLand.transform);
                        Object.DestroyImmediate(dry);Object.DestroyImmediate(clipped);clipped=projected;
                    }
                    if(renderer==sourceLand||IsGroundOverlay(renderer))
                    {
                        Mesh projected=RoaWorldReliefBackground.Project(clipped,renderer.transform,map.transform,
                            Resources.Load<RoaGlobalMapRelief>(RoaGlobalMapRelief.ResourceKey),renderer==sourceLand?0f:.002f,banks);
                        Object.DestroyImmediate(clipped);clipped=projected;
                    }
                    Save(clipped);renderer.GetComponent<MeshFilter>().sharedMesh=clipped;
                    renderer.enabled=retainedEnabled[i]&&clipped.triangles.Length>0;
                    PrefabUtility.RecordPrefabInstancePropertyModifications(renderer);
                    PrefabUtility.RecordPrefabInstancePropertyModifications(renderer.GetComponent<MeshFilter>());
                }
            }
            foreach(var renderer in partial?Array.Empty<MeshRenderer>():sourceRenderers)
            {
                if(renderer.GetComponent<TextMesh>()!=null)continue;
                var anchor=renderer.GetComponentInParent<RoaGlobalMapNodeAnchor>();
                if(anchor!=null && !integratedPlaces.Contains(anchor.NodeId))continue;
                MeshFilter filter=renderer.GetComponent<MeshFilter>();if(filter?.sharedMesh==null || !renderer.enabled)continue;
                Vector3 min=map.transform.InverseTransformPoint(renderer.bounds.min),max=map.transform.InverseTransformPoint(renderer.bounds.max);
                if(!IsGroundOverlay(renderer)&&!cells.Any(c=>c.xMin<max.x && c.xMax>min.x && c.yMin<max.z && c.yMax>min.z))continue;
                changed.Add(renderer);originalMeshes.Add(filter.sharedMesh);originalEnabled.Add(renderer.enabled);
                if(renderer.GetComponentInParent<RoaGlobalMapNodeAnchor>()!=null)
                {
                    // The sector already contains this place's real architecture.
                    // Keep its ID/anchor, replace the former generic miniature.
                    renderer.enabled=false;PrefabUtility.RecordPrefabInstancePropertyModifications(renderer);continue;
                }
                Mesh clipped=RoaWorldSurfaceMeshClip.Subtract(filter.sharedMesh,renderer.transform,map.transform,cells);
                if(IsGroundOverlay(renderer))
                {
                    Mesh dry=RoaWorldSurfaceMeshClip.SubtractWater(clipped,renderer.transform,map.transform,waterFootprints);
                    Mesh projected=RoaWorldSurfaceMeshClip.ProjectGround(dry,renderer.transform,map.transform,canonicalGround,sourceLand.transform);
                    Object.DestroyImmediate(dry);dry=projected;
                    Object.DestroyImmediate(clipped);clipped=dry;
                }
                if(renderer==sourceLand||IsGroundOverlay(renderer))
                {
                    Mesh projected=RoaWorldReliefBackground.Project(clipped,renderer.transform,map.transform,
                        Resources.Load<RoaGlobalMapRelief>(RoaGlobalMapRelief.ResourceKey),renderer==sourceLand?0f:.002f,banks);
                    Object.DestroyImmediate(clipped);clipped=projected;
                }
                if(clipped.triangles.Length==0){renderer.enabled=false;Object.DestroyImmediate(clipped);}
                else {Save(clipped);filter.sharedMesh=clipped;}
                PrefabUtility.RecordPrefabInstancePropertyModifications(renderer);PrefabUtility.RecordPrefabInstancePropertyModifications(filter);
            }
            }
            string currentSavedSurfaceVersion=CurrentSavedSurfaceVersion(repository);
            int reusedLocalScenes=0,repaintedLocalScenes=0;
            RoaWorldMapSectorAppearance first=null;
            foreach(var profile in bakeProfiles)
            {
                var appearance=BuildSavedSector(profile,global,group.transform,repository,currentSavedSurfaceVersion,
                    groundMaterial,waterMaterial,"Assets/Art/Kromka/WorldSectorSurfaces/"+profile.zoneId+".asset",out bool reused);
                first ??=appearance;if(reused)reusedLocalScenes++;else repaintedLocalScenes++;
            }
            Debug.Log("[WORLD SURFACE SOURCE] reused "+reusedLocalScenes+"; fallback repainted "+repaintedLocalScenes);
            if(canonicalGround!=null)Object.DestroyImmediate(canonicalGround);
            if(partial&&exterior==null)
            {
                var owner=map.GetComponentsInChildren<RoaWorldMapSectorAppearance>(true).Single(a=>a.name==retainedOwnerName);
                owner.OriginalRenderers=retainedRenderers;owner.OriginalMeshes=retainedMeshes;owner.OriginalEnabled=retainedEnabled;
            }
            else {first.OriginalRenderers=changed.ToArray();first.OriginalMeshes=originalMeshes.ToArray();first.OriginalEnabled=originalEnabled.ToArray();}
            // Place markers on the final visible mesh, including the public
            // terrain above a freight tunnel, rather than its buried floor.
            var prepared=map.GetComponentsInChildren<RoaWorldMapSectorAppearance>(true);
            foreach(var anchor in map.GetComponentsInChildren<RoaGlobalMapNodeAnchor>(true))
            {
                if(anchor.GetComponentInParent<RoaWorldExteriorSurface>()!=null)continue;
                JObject node=((JArray)authoredMap["nodes"]).OfType<JObject>().FirstOrDefault(n=>n.Value<string>("id")==anchor.NodeId);
                if(node==null)continue;
                var point=new Vector2(node.Value<float>("x"),node.Value<float>("y"));
                if(partial&&!bakeProfiles.Any(p=>point.x>=p.mapMinX&&point.x<=p.mapMinX+20&&point.y>=p.mapMinY&&point.y<=p.mapMinY+20))continue;
                foreach(var appearance in prepared)
                    if(appearance.TryHeight(point,out float height))
                    {
                        anchor.transform.position=map.transform.TransformPoint(new Vector3((point.x-190)*.1f,height,(150-point.y)*.1f));
                        PrefabUtility.RecordPrefabInstancePropertyModifications(anchor.transform);break;
                    }
            }
            // Canonical trace paint predates the installed per-sector road network.
            // Keep its source mesh for reversible rebuilds, but do not draw both.
            string networkPlan=Path.Combine(repository,"data/kromka/world-road-network-plan.json");
            if(File.Exists(networkPlan))
            {
                var retired=new HashSet<string>(((JArray)JObject.Parse(File.ReadAllText(networkPlan))["retiredOverviewRenderers"]).Values<string>(),StringComparer.Ordinal);
                foreach(var renderer in map.GetComponentsInChildren<MeshRenderer>(true).Where(r=>retired.Contains(r.name)&&r.GetComponentInParent<RoaWorldExteriorSurface>()==null)){renderer.enabled=false;PrefabUtility.RecordPrefabInstancePropertyModifications(renderer);}
            }
            AssetDatabase.SaveAssets();EditorSceneManager.MarkSceneDirty(global);EditorSceneManager.SaveScene(global);
            EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.WorldMapScenePath);
            map=Object.FindFirstObjectByType<RoaUnityGlobalMapScene>();
            var saved=map.GetComponentsInChildren<RoaWorldMapSectorAppearance>(true);
            if(saved.Length!=profiles.Length || saved.Any(a=>a.GetComponentsInChildren<Collider>(true).Length!=0))throw new InvalidOperationException("Incomplete or physical world overview");
            foreach(var appearance in saved)
                if(appearance.DesktopDetail==null || appearance.MobileDetail==null || !appearance.TryHeight((appearance.MapMin+appearance.MapMax)*.5f,out _))throw new InvalidOperationException("Missing saved overview detail or picking height: "+appearance.name);
            RoaWorldMapSceneSplitBaker.BakeSavedScenes();
            Debug.Log("[WORLD SURFACE BAKE] PASS: "+bakeProfiles.Length+" sector appearances rebuilt; "+(profiles.Length-bakeProfiles.Length)+" saved roots retained; independent mobile detail and picking heights; no local colliders.");
        }

        // Shared production builder. Output scene may contain only this sector;
        // every source remains the real saved local scene and canonical profile.
        private static RoaWorldMapSectorAppearance BuildSavedSector(RoaSectorSurface.Profile profile,Scene global,
            Transform parent,string repository,string currentSavedSurfaceVersion,Material groundMaterial,
            Material waterMaterial,string sectorAssets,out bool reusedLocal)
        {
            if(_pendingSector!=null)throw new InvalidOperationException("Nested sector generation is not supported");
            using var pending=new RoaWorldSurfacePendingAssets(sectorAssets);
            RoaWorldMapSectorAppearance candidate=null;Mesh previousBundle=_bundle;
            try
            {
                _pendingSector=pending;
                candidate=BuildSavedSectorUnpublished(profile,global,parent,repository,currentSavedSurfaceVersion,
                    groundMaterial,waterMaterial,sectorAssets,out reusedLocal);
                _bundle=pending.Publish("WorldSectorAssets_"+profile.zoneId);
                return candidate;
            }
            catch
            {
                if(candidate!=null)Object.DestroyImmediate(candidate.gameObject);
                _bundle=previousBundle;
                throw;
            }
            finally{_pendingSector=null;Saved.Clear();TransientMaterials.Clear();}
        }
        private static RoaWorldMapSectorAppearance BuildSavedSectorUnpublished(RoaSectorSurface.Profile profile,Scene global,
            Transform parent,string repository,string currentSavedSurfaceVersion,Material groundMaterial,
            Material waterMaterial,string sectorAssets,out bool reusedLocal)
        {
            reusedLocal=false;GameObject root=null;
            Scene local=EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.ScenePath(profile.locationId),OpenSceneMode.Additive);
            try
            {
                var location=local.GetRootGameObjects().SelectMany(g=>g.GetComponentsInChildren<RoaUnityLocationScene>(true)).Single();
                string definitionPath=profile.locationId==profile.zoneId?"data/zones/authored/"+profile.zoneId+".json":"data/locations/"+profile.locationId+".json";
                string definitionText=File.ReadAllText(Path.Combine(repository,definitionPath));
                var definition=JsonConvert.DeserializeObject<LocationDefinition>(definitionText);
                if(!HasCurrentSavedLocalSurface(profile,location,definitionText,currentSavedSurfaceVersion))
                {
                    if(Environment.GetEnvironmentVariable("ROA_REQUIRE_SAVED_SURFACES")=="1")throw new InvalidOperationException("Current saved local surface required; refusing terrain regeneration: "+profile.locationId+": "+SavedLocalSurfaceProblem(profile,location,definitionText,currentSavedSurfaceVersion));
                    reusedLocal=false;
                    var painter=new GameObject("WorldSectorBakePainter");SceneManager.MoveGameObjectToScene(painter,local);
                    painter.AddComponent<RoaLocalTerrain>().InitializeAuthoredSurface(definition,null,location.GroundRenderer);
                }
                else {reusedLocal=true;Debug.Log("[WORLD SURFACE SOURCE] "+profile.zoneId+"; current persistent local scene reused without repaint");}
                // Complete the existing temporary workshop preview before borrowing ancestor hierarchy snapshots.
                AddPublicWorkshopPreview(location, JObject.Parse(definitionText));
                // Build and validate all bank glyphs before creating/clearing a persistent container.
                using var bank=RoaWorldSurfaceBankSource.Preflight(profile,local);
                // The complete candidate remains transient until generation and local-scene cleanup succeed.
                Saved.Clear();TransientMaterials.Clear();_part=0;
                root=new GameObject(profile.zoneId+"_LocalAppearance");SceneManager.MoveGameObjectToScene(root,global);root.transform.SetParent(parent,false);
                root.transform.localPosition=new Vector3((profile.mapMinX+10-190)*.1f,profile.datum,(150-profile.mapMinY-10)*.1f);
                root.transform.localScale=Vector3.one/profile.gain;root.layer=RoaWorldMap3D.MapLayer;
                var appearance=root.AddComponent<RoaWorldMapSectorAppearance>();
                appearance.MapMin=new Vector2(profile.mapMinX,profile.mapMinY);appearance.MapMax=appearance.MapMin+Vector2.one*20;
                RoaGlobalMapRelief relief=Resources.Load<RoaGlobalMapRelief>(RoaGlobalMapRelief.ResourceKey);
                // Ground meshes below are the authoritative picking surface. Keep
                // the float-grid fallback empty to avoid ~12 MB of scene YAML.
                appearance.HeightSide=0;appearance.Heights=Array.Empty<float>();
                var desktop=new GameObject("DesktopDetail");desktop.transform.SetParent(root.transform,false);
                var mobile=new GameObject("MobileDetail");mobile.transform.SetParent(root.transform,false);
                appearance.DesktopDetail=desktop;appearance.MobileDetail=mobile;
                appearance.DesktopGround=AddGround(desktop.transform,profile,relief,groundMaterial,32,location.GroundRenderer);appearance.MobileGround=AddGround(mobile.transform,profile,relief,groundMaterial,16,location.GroundRenderer);
                int count=0;var significantRoots=new Dictionary<KromkaPlacedObjectAuthoring,bool>();var covers=new List<Mesh>();
                foreach(MeshRenderer source in local.GetRootGameObjects().SelectMany(g=>g.GetComponentsInChildren<MeshRenderer>(true)))
                {
                    if(source==location.GroundRenderer || source==location.GroundRenderer.GetComponent<RoaBridgeGroundCut>()?.VisualRenderer || !source.enabled || !source.gameObject.activeInHierarchy||IsTransientEditorPreview(source))continue;
                    // TextMesh also owns a MeshRenderer, but Unity returns a
                    // destroyed-object sentinel for its absent MeshFilter.
                    // Use Unity's null comparison before reading sharedMesh.
                    bool requiredBank=bank!=null&&bank.Contains(source);
                    MeshFilter filter=source.GetComponent<MeshFilter>();Mesh sourceMesh=requiredBank?bank.MeshFor(source):filter!=null?filter.sharedMesh:null;if(sourceMesh==null)continue;
                    bool infrastructure=source.GetComponentInParent<RoaSectorSurface>()!=null || Parents(source.transform).Any(t=>t.name=="SectorSurface_AUTHORED")
                        || source.GetComponentInParent<RoaDamRoadWaterProjection>()!=null || source.GetComponentInParent<RoaDamRoadRailProjection>()!=null
                        || source.GetComponentInParent<RoaSectorRailInfrastructure>()!=null
                        || source.GetComponentInParent<RoaOilExtraction>()!=null
                        || source.GetComponentInParent<RoaWaterCistern>()!=null;
                    infrastructure |= source.GetComponentInParent<RoaStvorHydraulicInfrastructure>()!=null;
                    infrastructure |= source.name=="SectorWater_DamFaceJoin"
                        &&location.GroundRenderer.GetComponent<RoaDamExcavationSource>()?.WaterJoin==sourceMesh;
                    var placed=source.GetComponentInParent<KromkaPlacedObjectAuthoring>();
                    bool landmark=false;
                    if(placed!=null&&!placed.GameplayTags.Contains("scatter"))
                    {
                        if(!significantRoots.TryGetValue(placed,out landmark))
                        {
                            var renderers=placed.GetComponentsInChildren<MeshRenderer>(true);
                            Bounds bounds=renderers.Length>0?renderers[0].bounds:new Bounds();
                            foreach(var part in renderers)bounds.Encapsulate(part.bounds);
                            landmark=placed.Role=="landmark"||placed.Role=="roof"||placed.GameplayTags.Contains("solar")||RoaOilExtraction.IsOilController(placed)||Mathf.Max(bounds.size.x,bounds.size.z)>4&&bounds.size.y>2;
                            significantRoots.Add(placed,landmark);
                        }
                    }
                    if(!requiredBank && !infrastructure && !landmark)continue;
                    var lod=source.GetComponentInParent<LODGroup>();
                    if(!requiredBank && lod!=null && lod.GetLODs().Length>0 && !lod.GetLODs().Last().renderers.Contains(source))continue;
                    if(!requiredBank && Parents(source.transform).Any(t=>t.name.Contains("Boundary")||t.name.Contains("EdgeFrame")))continue;
                    if(!requiredBank && (source.bounds.max.x< -profile.width/2 || source.bounds.min.x>profile.width/2 || source.bounds.max.z< -profile.depth/2 || source.bounds.min.z>profile.depth/2))continue;
                    bool water=source.name.StartsWith("TesmaRiver",StringComparison.Ordinal) || source.name.StartsWith("SectorWater",StringComparison.Ordinal);
                    var child=new GameObject(source.name+"_"+count++);child.transform.SetParent(root.transform,false);
                    child.transform.localPosition=source.transform.position;child.transform.localRotation=source.transform.rotation;child.transform.localScale=source.transform.lossyScale;
                    if(requiredBank&&!EditorUtility.IsPersistent(sourceMesh))Save(sourceMesh);
                    child.layer=RoaWorldMap3D.MapLayer;child.AddComponent<MeshFilter>().sharedMesh=sourceMesh;
                    var renderer=child.AddComponent<MeshRenderer>();renderer.sharedMaterials=water?new[]{waterMaterial}:source.sharedMaterials.Select(PersistMaterial).ToArray();
                    if(requiredBank)bank.PlaceAndRecord(source,child,root.transform);
                    if(source.name==RoaSectorRailInfrastructure.CoverName)
                    {
                        Mesh cover=Object.Instantiate(sourceMesh);_pendingSector?.Own(cover);cover.name="WorldTunnelCover_"+profile.zoneId;
                        Vector3[] vertices=cover.vertices;var uv=new Vector2[vertices.Length];
                        for(int i=0;i<vertices.Length;i++)
                        {
                            vertices[i]=source.transform.TransformPoint(vertices[i]);
                            Vector2 point=RoaSectorSurface.MapPoint(profile,vertices[i].x,vertices[i].z);uv[i]=new Vector2(point.x/380,point.y/300);
                        }
                        cover.vertices=vertices;cover.uv=uv;cover.RecalculateNormals();cover.RecalculateBounds();Save(cover);covers.Add(cover);
                        child.transform.localPosition=Vector3.zero;child.transform.localRotation=Quaternion.identity;child.transform.localScale=Vector3.one;
                        child.GetComponent<MeshFilter>().sharedMesh=cover;renderer.sharedMaterial=groundMaterial;
                        AddRoads(root.transform,profile,cover);
                    }
                    renderer.shadowCastingMode=ShadowCastingMode.Off;renderer.receiveShadows=true;
                }
                appearance.SurfaceCovers=covers.ToArray();appearance.SetMobile(false);
                bank?.Complete();
                MergeArchitecture(root.transform,bank?.Copies);
                RoaStvorOverviewMaterialFrame.Apply(profile,root.transform,Save);
                bank?.TransferGeneratedMeshes(_pendingSector.Own);
                Debug.Log("[WORLD SURFACE BAKE] "+profile.zoneId+"; overview meshes "+count);
                return appearance;
            }
            catch{if(root!=null)Object.DestroyImmediate(root);throw;}
            finally
            {
                try
                {
                    if(local.IsValid()&&local.isLoaded&&!EditorSceneManager.CloseScene(local,true))
                        throw new InvalidOperationException("Could not close the borrowed local scene");
                }
                catch{if(root!=null)Object.DestroyImmediate(root);throw;}
            }
        }

        internal static RoaWorldMapSectorAppearance BuildSavedSectorCandidate(RoaSectorSurface.Profile profile,
            Scene output,Transform parent,string candidateAssetPath)
        {
            if(!output.IsValid()||!output.isLoaded||parent==null||parent.gameObject.scene!=output
                ||!candidateAssetPath.StartsWith("Assets/Art/Kromka/WorldSectorSurfaces/BoundedStage_",StringComparison.Ordinal)
                ||File.Exists(candidateAssetPath)||File.Exists(candidateAssetPath+".meta"))
                throw new InvalidOperationException("Fresh owned sector candidate output required");
            if(Environment.GetEnvironmentVariable("ROA_REQUIRE_SAVED_SURFACES")!="1")
                throw new InvalidOperationException("Bounded candidate cannot repaint local terrain");
            Saved.Clear();TransientMaterials.Clear();_part=0;
            _roadMaterial=AssetDatabase.LoadAllAssetsAtPath(AssetPath).OfType<Material>()
                .SingleOrDefault(m=>m.name.StartsWith("WorldSectorDirtRoad_",StringComparison.Ordinal));
            if(_roadMaterial==null)throw new InvalidOperationException("Saved road material missing");
            var ground=AssetDatabase.LoadAssetAtPath<Material>("Assets/Art/Kromka/Materials/Kromka_GlobalTerrain_MEP.mat");
            var water=AssetDatabase.LoadAssetAtPath<Material>("Assets/Art/Kromka/Materials/Kromka_GlobalWater_Clean_MEP.mat");
            if(ground==null||water==null)throw new InvalidOperationException("Saved overview materials missing");
            string repository=Path.GetFullPath(Path.Combine(Application.dataPath,"../.."));
            try { return BuildSavedSector(profile,output,parent,repository,CurrentSavedSurfaceVersion(repository),
                ground,water,candidateAssetPath,out _); }
            finally { Saved.Clear();TransientMaterials.Clear();_bundle=null;_roadMaterial=null;_part=0; }
        }
        private static IEnumerable<Transform> Parents(Transform node){for(;node!=null;node=node.parent)yield return node;}
        // Public buildings are generated in the live city from the authored
        // defaults, so they are absent from its static editable scene. Include
        // that same default architecture in the overview, without saving it
        // into the local scene or copying gameplay collision to the map.
        private static void AddPublicWorkshopPreview(RoaUnityLocationScene location, JObject city)
        {
            if (!(city["cityPlan"]?["publicStations"] is JArray defaults)) return;
            var plots=((JArray)city["cityPlan"]["plots"]).OfType<JObject>().ToDictionary(p=>p.Value<string>("id"));
            var pads=((JArray)city["objects"]).OfType<JObject>().ToDictionary(p=>p.Value<string>("id"));
            var keys=new Dictionary<string,string>{{"weapon_bench","weapon"},{"ammo_bench","ammo"},{"tool_bench","tools"},{"energy_bench","energy"},{"chem_station","chem"},{"cooking_station","kitchen"}};
            foreach(var row in defaults.OfType<JObject>())
            {
                var plot=plots[row.Value<string>("plotId")];string id=plot.Value<string>("id");
                string prefab="Assets/Prefabs/Kromka/RecoveredEnvironment/plot_workshop_"+keys[row.Value<string>("station")]+".prefab";
                var asset=AssetDatabase.LoadAssetAtPath<GameObject>(prefab)??throw new InvalidOperationException("Missing public workshop "+prefab);
                var instance=(GameObject)PrefabUtility.InstantiatePrefab(asset,location.gameObject.scene);
                instance.transform.SetParent(location.transform,false);instance.name="PublicOverview_"+id;
                instance.AddComponent<KromkaPlacedObjectAuthoring>().Configure("overview_station_"+id,"cargoStack","landmark",new[]{"municipal-workshop"},false,false,false);
                float tx=plot.Value<float>("tx"),tz=plot.Value<float>("tz");
                Vector2 facing=Mathf.Abs(tx-40)>Mathf.Abs(tz-40)?new Vector2(tx>40?-1:1,0):new Vector2(0,tz>40?-1:1);
                instance.transform.SetPositionAndRotation(new Vector3(tx*2-79,pads[id+"_ground"]["position"].Value<float>("y"),tz*2-79),Quaternion.Euler(0,Mathf.Atan2(facing.x,facing.y)*Mathf.Rad2Deg,0));
                foreach(var collider in instance.GetComponentsInChildren<Collider>(true))collider.enabled=false;
                if(location.TryGetObject(id+"_ground",out GameObject pad))pad.SetActive(false);
                foreach(string side in new[]{"0-1","01","-10","10"})if(location.TryGetObject(id+"_edge"+side,out GameObject edge))edge.SetActive(false);
            }
        }
        private static void RemoveObsoleteNorthernDamPresentation(Transform map)
        {
            foreach(var node in map.GetComponentsInChildren<Transform>(true))
            {
                if(node.name!="NorthernSluices_DamComplex_MEP" && node.name!="NorthernReservoirs_3_REFERENCE"
                    && node.name!="NorthernDamCrowns_3_REFERENCE")continue;
                // Keep canonical renderer references valid for a repeat full bake.
                // This hierarchy represents the superseded three-lake hydro scheme.
                node.gameObject.SetActive(false);
            }
        }
        private static void MergeArchitecture(Transform root,IEnumerable<MeshRenderer> additional=null)
        {
            var sources=root.GetComponentsInChildren<MeshRenderer>(true).Where(r=>r.transform.parent==root)
                .Concat(additional??Enumerable.Empty<MeshRenderer>()).Distinct().ToArray();
            var parts=new Dictionary<Material,List<CombineInstance>>();
            foreach(var source in sources)
            {
                Mesh mesh=source.GetComponent<MeshFilter>().sharedMesh;
                for(int sub=0;sub<mesh.subMeshCount;sub++)
                {
                    Material material=source.sharedMaterials[Mathf.Min(sub,source.sharedMaterials.Length-1)];
                    if(material==null)continue;
                    if(!parts.TryGetValue(material,out var list))parts[material]=list=new List<CombineInstance>();
                    list.Add(new CombineInstance {mesh=mesh,subMeshIndex=sub,transform=root.worldToLocalMatrix*source.transform.localToWorldMatrix});
                }
            }
            foreach(var pair in parts)
            {
                var mesh=new Mesh {name="SectorArchitecture_"+pair.Key.name,indexFormat=IndexFormat.UInt32};
                _pendingSector?.Own(mesh);mesh.CombineMeshes(pair.Value.ToArray(),true,true);Save(mesh);
                var group=new GameObject(mesh.name);group.transform.SetParent(root,false);group.layer=RoaWorldMap3D.MapLayer;
                group.AddComponent<MeshFilter>().sharedMesh=mesh;var renderer=group.AddComponent<MeshRenderer>();renderer.sharedMaterial=pair.Key;renderer.shadowCastingMode=ShadowCastingMode.Off;
            }
            foreach(var source in sources)Object.DestroyImmediate(source.gameObject);
        }
        private static Mesh AddGround(Transform parent,RoaSectorSurface.Profile p,RoaGlobalMapRelief relief,Material material,int segments,Renderer localGround)
        {
            Mesh mesh=RoaDamGroundExcavation.Active(p)&&localGround.GetComponent<RoaDamExcavationSource>()?.Revision==RoaDamGroundExcavation.Revision
                ?Object.Instantiate(localGround.GetComponent<MeshFilter>().sharedMesh)
                :RoaWorldSurfaceGround.Build(p,relief,segments);
            _pendingSector?.Own(mesh);
            bool shoreSand=localGround.sharedMaterial.HasProperty("_ShoreSandEnabled")
                &&localGround.sharedMaterial.GetFloat("_ShoreSandEnabled")>.5f
                &&localGround.sharedMaterial.GetFloat("_ShoreOverviewReady")>.5f;
            if(shoreSand)
            {
                string path="Assets/Art/Kromka/ShoreSand/"+p.zoneId+(segments==16?"-world-mobile.mat":"-world-desktop.mat");
                Material prepared=AssetDatabase.LoadAssetAtPath<Material>(path);
                if(prepared==null)throw new InvalidOperationException("Prepared shoreline overview material absent: "+path);
                // Preserve the original UV frame of the source regional shader.
                if(p.useLocalGroundMaterialOnOverview)
                    mesh.uv=mesh.vertices.Select(v=>new Vector2(v.x/p.width+.5f,v.z/p.depth+.5f)).ToArray();
                material=PersistMaterial(prepared);
            }
            else if(p.useLocalGroundMaterialOnOverview)
            {
                // Map-wide UVs sample the old world colour atlas. These prepared
                // shores instead use the same earth texture as their local scene.
                mesh.uv=mesh.vertices.Select(v=>new Vector2(v.x/p.width+.5f,v.z/p.depth+.5f)).ToArray();
                Material source=localGround.sharedMaterial;
                Texture earth=source.GetTexture("_GroundAlbedo");
                if(earth==null)throw new InvalidOperationException("Missing local shore texture "+p.zoneId);
                var finish=new Material(Shader.Find("Universal Render Pipeline/Lit")){name="WorldShoreEarth_"+p.zoneId};
                finish.SetTexture("_BaseMap",earth);
                finish.SetTextureScale("_BaseMap",new Vector2(p.width,p.depth)/source.GetFloat("_GroundTiling"));
                finish.SetColor("_BaseColor",source.GetColor("_GroundTint"));
                finish.SetTexture("_BumpMap",source.GetTexture("_GroundNormal"));
                finish.SetFloat("_BumpScale",.45f);finish.SetFloat("_Smoothness",.05f);
                finish.EnableKeyword("_NORMALMAP");
                mesh.RecalculateTangents();material=PersistMaterial(finish);Object.DestroyImmediate(finish);
            }
            Save(mesh);
            var child=new GameObject(mesh.name);child.layer=RoaWorldMap3D.MapLayer;child.transform.SetParent(parent,false);
            Mesh visible=p.legacyDam?SavedGoldenVisibleGround(localGround,p):RoaSectorRailInfrastructure.VisibleTerrain(mesh,p);if(visible!=mesh)Save(visible);
            var bridgeCut=localGround.GetComponent<RoaBridgeGroundCut>();
            if(bridgeCut!=null)
            {
                if(!bridgeCut.SourcePairIntact())throw new InvalidOperationException("Saved bridge soil cut lost its native source pair");
                var owner=localGround.GetComponentInParent<RoaUnityLocationScene>().transform;
                var decks=RoaPreparedBridgeRoadExclusion.Collect(owner,owner,id=>bridgeCut.BridgeIds.Contains(id));
                if(decks.CoplanarDeckDigest()!=bridgeCut.FrozenDeckDigest)throw new InvalidOperationException("Saved bridge soil cut deck changed");
                visible=RoaWorldSurfaceMeshClip.SubtractCoplanarDeckGround(visible,parent,decks,bridgeCut.GuardMetres,bridgeCut.HeightTolerance);Save(visible);
            }
            child.AddComponent<MeshFilter>().sharedMesh=visible;var renderer=child.AddComponent<MeshRenderer>();renderer.sharedMaterial=material;renderer.shadowCastingMode=ShadowCastingMode.Off;
            AddRoads(parent,p,visible,localGround);
            return mesh;
        }
        // Golden's prepared renderer is already the native complementary outside
        // mesh of its tunnel cover. Clip neither an overview mesh nor a mesh
        // in the scaled global-map frame. Copy the actual saved local result
        // through its real source transform, then let the overview root scale it.
        private static Mesh SavedGoldenVisibleGround(Renderer ground,RoaSectorSurface.Profile profile)
        {
            Mesh source=ground!=null?ground.GetComponent<MeshFilter>()?.sharedMesh:null;
            if(!profile.legacyDam||ground==null||ground.GetComponent<RoaZoneReliefProjection>()==null
                ||source==null||!source.isReadable
                ||ground.GetComponent<MeshCollider>()?.sharedMesh==null)
                throw new InvalidOperationException("Actual saved Golden paired ground and frame required");
            Mesh physical=ground.GetComponent<MeshCollider>().sharedMesh;
            // Joining rail/ground normals clones the visual mesh only. Keep
            // the real physical pair with every vertex and index unchanged.
            if(!physical.isReadable||source!=physical&&(!source.vertices.SequenceEqual(physical.vertices)||!source.triangles.SequenceEqual(physical.triangles)))
                throw new InvalidOperationException("Golden visual/physical paired geometry differs");
            // The original Golden Project creates this paired input in memory.
            // Its clone is persisted below; input persistence is not a runtime
            // projection contract. Retain the original exact frame constraints.
            if(ground.transform.parent==null)throw new InvalidOperationException("Golden source ground frame required");
            var frame=ground.transform.localToWorldMatrix;
            if(frame.m01!=0||frame.m02!=0||frame.m10!=0||frame.m12!=0||frame.m20!=0||frame.m21!=0||frame.m00<=0||frame.m11<=0||frame.m22<=0)
                throw new InvalidOperationException("Golden paired terrain requires its authored positive axis-aligned frame");
            for(int i=0;i<16;i++)if(float.IsNaN(frame[i])||float.IsInfinity(frame[i]))throw new InvalidOperationException("Nonfinite Golden ground frame");
            Mesh visible=Object.Instantiate(source);visible.name="WorldSavedGoldenVisibleGround_"+profile.zoneId;
            Vector3[] vertices=visible.vertices,normals=visible.normals;var uv=new Vector2[vertices.Length];
            Matrix4x4 normalMatrix=ground.transform.localToWorldMatrix.inverse.transpose;
            for(int i=0;i<vertices.Length;i++)
            {
                vertices[i]=ground.transform.TransformPoint(vertices[i]);
                Vector2 point=RoaSectorSurface.MapPoint(profile,vertices[i].x,vertices[i].z);
                uv[i]=new Vector2(point.x/380,point.y/300);
                if(normals.Length==vertices.Length)normals[i]=normalMatrix.MultiplyVector(normals[i]).normalized;
            }
            visible.vertices=vertices;visible.uv=uv;
            if(normals.Length==vertices.Length)visible.normals=normals;else visible.RecalculateNormals();
            visible.RecalculateBounds();return visible;
        }
        private static void AddRoads(Transform parent,RoaSectorSurface.Profile p,Mesh surface,Renderer localGround=null)
        {
            var location=localGround?.GetComponentInParent<RoaUnityLocationScene>();
            var concrete=RoaPreparedConcreteRoadExclusion.Collect(location?.transform,location?.transform);
            var bridges=RoaPreparedBridgeRoadExclusion.Collect(location?.transform,location?.transform,
                id=>!RoaRoadPresentation.GroundedBridge(p.zoneId,id));
            Mesh road=BuildPreparedRoadMesh(p,surface,concrete,parent,false,bridges);
            if(road.vertexCount>0)
            {
                Save(road);var paths=new GameObject(road.name);paths.layer=RoaWorldMap3D.MapLayer;paths.transform.SetParent(parent,false);
                paths.AddComponent<MeshFilter>().sharedMesh=road;var roadRenderer=paths.AddComponent<MeshRenderer>();roadRenderer.sharedMaterial=_roadMaterial;roadRenderer.shadowCastingMode=ShadowCastingMode.Off;
            }
            else Object.DestroyImmediate(road);
        }

        /// <summary>
        /// Builds decorative roads on the supplied native ground and exact saved
        /// concrete. The returned transient mesh is owned by the caller. Dam
        /// cliff faces are not road surfaces; no physical mesh or route changes.
        /// A frame is needed only by the existing attribute-preserving clipper.
        /// </summary>
        public static Mesh BuildPreparedRoadMesh(RoaSectorSurface.Profile p,Mesh ground,
            RoaPreparedConcreteRoadExclusion concrete,Transform frame,bool connected=true,RoaPreparedBridgeRoadExclusion bridges=null)
        {
            bool dam=RoaDamGroundExcavation.Active(p)&&concrete!=null&&concrete.TriangleCount>0;
            Mesh support=ground,top=null,road;
            try
            {
                if(dam)
                {
                    top=concrete.CreateSupportMesh();
                    support=new Mesh{name="DamRoadSupport",indexFormat=IndexFormat.UInt32};
                    support.CombineMeshes(new[]{new CombineInstance{mesh=ground,transform=Matrix4x4.identity},
                        new CombineInstance{mesh=top,transform=Matrix4x4.identity}},true,true);
                }
                road=dam?RoaWorldSurfaceRoads.BuildPreparedFaces(p,support,connected)
                    :connected?RoaWorldSurfaceRoads.BuildConnected(p,support):RoaWorldSurfaceRoads.Build(p,support);
            }
            finally{if(support!=ground)Object.DestroyImmediate(support);if(top!=null)Object.DestroyImmediate(top);}
            if(concrete!=null&&concrete.TriangleCount>0)
            {
                Mesh bare=RoaWorldSurfaceMeshClip.SubtractWater(road,frame,frame,concrete.RoadCutTriangles());Object.DestroyImmediate(road);road=bare;
            }
            if(dam)
            {
                Mesh surface=FilterPreparedRoadFaces(road);Object.DestroyImmediate(road);road=surface;
            }
            if(bridges!=null&&bridges.TriangleCount>0)
            {
                Mesh bare=RoaWorldSurfaceMeshClip.SubtractBridgeDecks(road,frame,bridges);Object.DestroyImmediate(road);road=bare;
            }
            return road;
        }

        private static Mesh FilterPreparedRoadFaces(Mesh source)
        {
            var vertices=source.vertices;float minimumNormalY=Mathf.Cos(50*Mathf.Deg2Rad);
            var remap=new Dictionary<int,int>();var original=new List<int>();var submeshes=new List<int>[source.subMeshCount];
            int Add(int id){if(remap.TryGetValue(id,out int found))return found;int next=original.Count;remap.Add(id,next);original.Add(id);return next;}
            for(int sub=0;sub<submeshes.Length;sub++)
            {
                var output=submeshes[sub]=new List<int>();var indices=source.GetTriangles(sub);
                for(int i=0;i<indices.Length;i+=3)
                {
                    var a=vertices[indices[i]];var b=vertices[indices[i+1]];var c=vertices[indices[i+2]];
                    var normal=Vector3.Cross(b-a,c-a);float length=normal.magnitude;
                    // A draped strip down an excavated wall can be metres tall
                    // while its XZ area is tiny. Reject its actual 3D face slope.
                    if(length<=1e-10f||Mathf.Abs(normal.y)<minimumNormalY*length)continue;
                    output.Add(Add(indices[i]));output.Add(Add(indices[i+1]));output.Add(Add(indices[i+2]));
                }
            }
            var mesh=new Mesh{name=source.name,indexFormat=IndexFormat.UInt32};
            mesh.vertices=original.Select(i=>vertices[i]).ToArray();
            var normals=source.normals;if(normals.Length==vertices.Length)mesh.normals=original.Select(i=>normals[i]).ToArray();
            var tangents=source.tangents;if(tangents.Length==vertices.Length)mesh.tangents=original.Select(i=>tangents[i]).ToArray();
            var uv=source.uv;if(uv.Length==vertices.Length)mesh.uv=original.Select(i=>uv[i]).ToArray();
            var uv2=source.uv2;if(uv2.Length==vertices.Length)mesh.uv2=original.Select(i=>uv2[i]).ToArray();
            var colors=source.colors;if(colors.Length==vertices.Length)mesh.colors=original.Select(i=>colors[i]).ToArray();
            mesh.subMeshCount=submeshes.Length;for(int sub=0;sub<submeshes.Length;sub++)mesh.SetTriangles(submeshes[sub],sub);
            mesh.RecalculateBounds();return mesh;
        }
        private static void Save(Object asset)
        {
            asset.name+="_"+(++_part);
            if(_pendingSector!=null)_pendingSector.Save(asset);else AssetDatabase.AddObjectToAsset(asset,_bundle);
        }
        private static Mesh Persist(Mesh mesh)
        {
            if(AssetDatabase.Contains(mesh))return mesh;if(Saved.TryGetValue(mesh,out Object prior))return (Mesh)prior;
            Mesh copy=Object.Instantiate(mesh);Save(copy);Saved.Add(mesh,copy);return copy;
        }
        private static Material PersistMaterial(Material material)
        {
            if(material==null || AssetDatabase.Contains(material))return material;if(Saved.TryGetValue(material,out Object prior))return (Material)prior;
            string recipe=EditorJsonUtility.ToJson(material);
            if(TransientMaterials.TryGetValue(recipe,out Material shared)){Saved.Add(material,shared);return shared;}
            Material copy=Object.Instantiate(material);_pendingSector?.Own(copy);
            foreach(string property in copy.GetTexturePropertyNames())
                if(copy.GetTexture(property) is Texture2D texture && !AssetDatabase.Contains(texture))
                {
                    if(!Saved.TryGetValue(texture,out Object saved)){saved=Object.Instantiate(texture);Save(saved);Saved.Add(texture,saved);}copy.SetTexture(property,(Texture2D)saved);
                }
            Save(copy);Saved.Add(material,copy);TransientMaterials.Add(recipe,copy);return copy;
        }
    }
}
