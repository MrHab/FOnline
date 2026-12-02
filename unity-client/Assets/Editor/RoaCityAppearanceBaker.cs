using System;
using System.Collections.Generic;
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
    /// <summary>Native municipal architecture; plot identity and service metadata remain authored.</summary>
    public static class RoaCityAppearanceBaker
    {
        private const string Folder="Assets/Art/Kromka/CityAppearances";
        private static Mesh _bundle;
        private static int _part;
        // Rebuilds only owned ground geometry after an urban layout change.
        // Appearance recipes contain historic municipal placements and must not be replayed here.
        public static void RunPavingOnly()
        {
            try
            {
                string repository=Path.GetFullPath(Path.Combine(Application.dataPath,"../.."));
                string[] cities={"settlement","caravanCamp","scrapTown","relayStation","sluiceCity","secondHaven"};
                string requested=Environment.GetEnvironmentVariable("ROA_CITY");
                if(!string.IsNullOrWhiteSpace(requested) && !cities.Contains(requested))throw new InvalidOperationException("Unknown municipal paving location "+requested);
                foreach(string id in cities.Where(c=>string.IsNullOrWhiteSpace(requested)||c==requested))
                {
                    JObject definition=JObject.Parse(File.ReadAllText(Path.Combine(repository,"data/locations/"+id+".json")));
                    var scene=EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.ScenePath(id));
                    var location=Object.FindFirstObjectByType<RoaUnityLocationScene>();
                    RoaSectorSurface.RestoreSource(location.GroundRenderer);
                    RoaCanonicalSourceTransforms.Apply(location,definition);
                    if(!AssetDatabase.IsValidFolder(Folder))AssetDatabase.CreateFolder("Assets/Art/Kromka","CityAppearances");
                    string path=Folder+"/"+id+"_Paving.asset";_bundle=AssetDatabase.LoadAssetAtPath<Mesh>(path);_part=0;
                    if(_bundle==null){_bundle=new Mesh{name=id+"_PavingAssets"};AssetDatabase.CreateAsset(_bundle,path);}
                    else foreach(Object old in AssetDatabase.LoadAllAssetsAtPath(path))if(old!=_bundle)Object.DestroyImmediate(old,true);
                    var rows=((JArray)definition["objects"]).OfType<JObject>().ToDictionary(r=>r.Value<string>("id"),StringComparer.Ordinal);
                    var markers=location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true).ToDictionary(m=>m.StableObjectId,StringComparer.Ordinal);
                    Material paving=CreatePaving(id);BakePaving(rows,markers,paving);
                    if(rows.Values.Count(r=>r.Value<string>("model")=="roadTile")!=121 || location.GetComponentsInChildren<RoaUrbanGroundPresentation>(true).Length!=0)
                        throw new InvalidOperationException("Expected retained municipal IDs without obsolete street overlays: "+id);
                    AssetDatabase.SaveAssets();EditorSceneManager.MarkSceneDirty(scene);
                    if(!EditorSceneManager.SaveScene(scene))throw new InvalidOperationException("Could not save paving scene "+id);
                    EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.ScenePath(id));
                    location=Object.FindFirstObjectByType<RoaUnityLocationScene>();
                    foreach(var street in location.GetComponentsInChildren<RoaUrbanGroundPresentation>(true))
                    {
                        var mesh=street.GetComponent<MeshFilter>()?.sharedMesh;
                        if(mesh==null || !AssetDatabase.Contains(mesh) || Mathf.Abs(mesh.bounds.size.x-street.Footprint.x)>.001f || Mathf.Abs(mesh.bounds.size.z-street.Footprint.y)>.001f)
                            throw new InvalidOperationException("Paving source footprint did not survive reload: "+id+"/"+street.name);
                    }
                    Debug.Log("[CITY PAVING] Saved and reloaded "+id+": 121 source IDs; obsolete street graphics removed");
                }
                if(Application.isBatchMode)EditorApplication.Exit(0);
            }
            catch(Exception error){Debug.LogException(error);if(Application.isBatchMode)EditorApplication.Exit(1);else throw;}
        }
        private static Material CreatePaving(string id)
        {
            Material paving=new Material(Shader.Find("Universal Render Pipeline/Lit")){name=id+"_LevelPaving",color=new Color(.40f,.36f,.28f)};
            paving.SetFloat("_Smoothness",.04f);Save(paving);return paving;
        }
        private static void BakePaving(Dictionary<string,JObject> rows,Dictionary<string,KromkaPlacedObjectAuthoring> markers,Material paving)
        {
            foreach(var pair in rows.Where(pair=>pair.Value.Value<string>("model")=="roadTile"))
            {
                if(!markers.TryGetValue(pair.Key,out var marker))throw new InvalidOperationException("Missing municipal floor marker "+pair.Key);
                Vector2 size=new Vector2(pair.Value["footprint"].Value<float>("x"),pair.Value["footprint"].Value<float>("z"));
                ClearVisual(marker.gameObject);
                if(marker.GameplayTags.Contains("city-street"))
                {
                    var retired=marker.GetComponent<RoaUrbanGroundPresentation>();
                    if(retired!=null)Object.DestroyImmediate(retired);
                    pair.Value["nativeSupport"]=true;
                    continue;
                }
                Mesh mesh=RoaUrbanGroundPresentation.CreateFootprintMesh(marker.transform,size);Save(mesh);
                marker.gameObject.AddComponent<MeshFilter>().sharedMesh=mesh;marker.gameObject.AddComponent<MeshRenderer>().sharedMaterial=paving;
                // Stvor's actual terrain already covers the plots. Preserve the authored
                // floor/support identity without reintroducing dark rectangular overlays.
                if(paving.name=="sluiceCity_LevelPaving" && marker.StableObjectId.StartsWith("plot_",StringComparison.Ordinal))
                    marker.GetComponent<MeshRenderer>().enabled=false;
                var street=marker.GetComponent<RoaUrbanGroundPresentation>();
                if(marker.GameplayTags.Contains("city-street"))
                {if(street==null)street=marker.gameObject.AddComponent<RoaUrbanGroundPresentation>();street.Configure(size);}
                else if(street!=null)Object.DestroyImmediate(street);
                marker.Configure(marker.StableObjectId,marker.ServerArchetypeId,marker.Role,marker.GameplayTags.ToArray(),marker.ServerAuthoritative,false,false);
                pair.Value["nativeSupport"]=true;
            }
        }
        public static void Run()
        {
            try
            {
                string repository=Path.GetFullPath(Path.Combine(Application.dataPath,"../.."));
                string requested=Environment.GetEnvironmentVariable("ROA_CITY");
                foreach(string file in Directory.GetFiles(Path.Combine(repository,"data/kromka/city-appearance-layouts"),"*.json").OrderBy(f=>f,StringComparer.Ordinal))
                {
                    JObject recipe=JObject.Parse(File.ReadAllText(file));string id=recipe.Value<string>("id");
                    if(!string.IsNullOrWhiteSpace(requested) && requested!=id)continue;
                    Bake(repository,recipe);
                }
                Debug.Log("[CITY APPEARANCE] PASS: native municipal models and level plot supports saved.");
                if(Application.isBatchMode)EditorApplication.Exit(0);
            }
            catch(Exception error){Debug.LogException(error);if(Application.isBatchMode)EditorApplication.Exit(1);else throw;}
        }
        private static void Bake(string repository,JObject recipe)
        {
            string id=recipe.Value<string>("id"),definitionPath=Path.Combine(repository,"data/locations/"+id+".json");
            JObject definition=JObject.Parse(File.ReadAllText(definitionPath));
            var scene=EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.ScenePath(id));
            var location=Object.FindFirstObjectByType<RoaUnityLocationScene>();RoaAuthoredIdentity.Configure(location,definition);RoaSectorSurface.RestoreSource(location.GroundRenderer);
            RoaCanonicalSourceTransforms.Apply(location,definition);
            if(!AssetDatabase.IsValidFolder(Folder))AssetDatabase.CreateFolder("Assets/Art/Kromka","CityAppearances");
            string assetPath=Folder+"/"+id+".asset";_bundle=AssetDatabase.LoadAssetAtPath<Mesh>(assetPath);_part=0;
            if(_bundle==null){_bundle=new Mesh {name=id+"_MunicipalAssets"};AssetDatabase.CreateAsset(_bundle,assetPath);}
            else foreach(Object old in AssetDatabase.LoadAllAssetsAtPath(assetPath))if(old!=_bundle)Object.DestroyImmediate(old,true);
            var markers=location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true).ToDictionary(m=>m.StableObjectId,StringComparer.Ordinal);
            var rows=((JArray)definition["objects"]).OfType<JObject>().ToDictionary(r=>r.Value<string>("id"),StringComparer.Ordinal);
            Material paving=CreatePaving(id);BakePaving(rows,markers,paving);
            float[] tint=recipe["color"].ToObject<float[]>();Material facade=new Material(Shader.Find("Universal Render Pipeline/Lit")){name=id+"_MunicipalFacade",color=new Color(tint[0],tint[1],tint[2])};facade.SetFloat("_Smoothness",.08f);Save(facade);
            foreach(var marker in markers.Values.Where(m=>m.GameplayTags.Contains("city-building") && rows[m.StableObjectId].Value<string>("model")!="roadTile"))
                foreach(Renderer renderer in marker.GetComponentsInChildren<Renderer>(true))
                {renderer.sharedMaterials=renderer.sharedMaterials.Select(_=>facade).ToArray();PrefabUtility.RecordPrefabInstancePropertyModifications(renderer);}
            foreach(string remove in recipe["remove"]?.ToObject<string[]>()??Array.Empty<string>())
            {if(rows.TryGetValue(remove,out var row) && (row["interactive"]!=null || row["entity"]!=null))throw new InvalidOperationException("Cannot remove functional city row "+remove);if(markers.TryGetValue(remove,out var marker))Object.DestroyImmediate(marker.gameObject);rows.Remove(remove);}
            foreach(JObject row in ((JArray)recipe["replacements"]).OfType<JObject>())
            {
                string objectId=row.Value<string>("id");if(!markers.TryGetValue(objectId,out var marker))throw new InvalidOperationException("Missing municipal marker "+objectId);
                Vector3 position=marker.transform.position;position.x=row.Value<float?>("x")??position.x;position.z=row.Value<float?>("z")??position.z;position.y=row.Value<float?>("y")??position.y;
                ClearVisual(marker.gameObject);marker.transform.localScale=Vector3.one;marker.transform.position=position;
                Native(marker.gameObject,row.Value<string>("prefab"));rows[objectId]["nativePrefab"]=row["prefab"].DeepClone();rows[objectId].Remove("surfaceSourcePosition");
                if(row.Value<string>("type")=="marketStall")MarketStall(marker.gameObject,facade);
                marker.Configure(objectId,marker.ServerArchetypeId,marker.Role,marker.GameplayTags.ToArray(),marker.ServerAuthoritative,KromkaWalkCollision.BlocksWalking(marker.gameObject),true);
            }
            BankRoof(location,markers,rows,facade);
            foreach(JObject row in ((JArray)recipe["additions"]).OfType<JObject>())
            {
                string objectId=row.Value<string>("id");if(markers.TryGetValue(objectId,out var old))Object.DestroyImmediate(old.gameObject);
                var holder=new GameObject(objectId);holder.transform.SetParent(location.transform.Find("StaticContent_EDITABLE")??location.transform,false);
                holder.transform.position=new Vector3(row.Value<float>("x"),row.Value<float?>("y")??0,row.Value<float>("z"));holder.transform.rotation=Quaternion.Euler(0,row.Value<float>("rotY"),0);
                string additionType=row.Value<string>("type");
                if(additionType=="civicCanopy")CivicCanopy(holder,facade);
                else
                {
                    Native(holder,row.Value<string>("prefab"));
                    if(additionType=="marketStall")MarketStall(holder,facade);
                }
                if(row["civicCaption"]!=null)CivicFascia(holder,row["civicCaption"].ToObject<string[]>(),additionType=="marketStall"?-2.4f:0);
                bool visibleWall=holder.GetComponentsInChildren<Renderer>(true).Any(r=>r.bounds.max.y>1.8f);
                holder.AddComponent<KromkaPlacedObjectAuthoring>().Configure(objectId,string.Empty,"structure",new[]{"city-kit","municipal-detail"}.Concat(row["tags"]?.ToObject<string[]>()??Array.Empty<string>()).Distinct().ToArray(),false,KromkaWalkCollision.BlocksWalking(holder),visibleWall);holder.AddComponent<RoaUnityLocationObject>().Configure(objectId);
                rows[objectId]=new JObject { ["id"]=objectId,["model"]="cargoStack",["name"]=row.Value<string>("name")??objectId };
                if(row["prefab"]!=null)rows[objectId]["nativePrefab"]=row["prefab"].DeepClone();
            }
            definition["objects"]=new JArray(rows.Values.OrderBy(r=>r.Value<string>("id"),StringComparer.Ordinal));
            definition["cityAppearanceTheme"]=recipe["theme"].DeepClone();File.WriteAllText(definitionPath,definition.ToString(Formatting.Indented)+"\n");
            AssetDatabase.SaveAssets();EditorSceneManager.MarkSceneDirty(scene);EditorSceneManager.SaveScene(scene);KromkaWorldSceneExporter.ExportLocationScene(scene);
            Debug.Log("[CITY APPEARANCE] Saved "+id+"; plot IDs and NPC/service rows retained.");
        }
        internal static void Native(GameObject holder,string name)
        {
            bool authoredRoom=name.EndsWith(".prefab",StringComparison.Ordinal) && !name.Contains("..") &&
                new[]{"Assets/Art/Kromka/BunkerInteriors/","Assets/Art/Kromka/RailRooms/","Assets/Art/Kromka/RaidRoomInfrastructure/","Assets/Art/Kromka/CircuitEnvelope/","Assets/Art/Kromka/CircuitLab/","Assets/Art/Kromka/CircuitEntrance/"}
                    .Any(folder=>name.StartsWith(folder,StringComparison.Ordinal));
            string path=(authoredRoom || name.StartsWith("Assets/Art/Kromka/SiteInfrastructure/",StringComparison.Ordinal) && name.EndsWith(".prefab",StringComparison.Ordinal))?name:
                AssetDatabase.FindAssets(name+" t:Prefab",new[]{"Assets/Synty/PolygonApocalypse/Prefabs"}).Select(AssetDatabase.GUIDToAssetPath).SingleOrDefault(p=>Path.GetFileNameWithoutExtension(p)==name)
                    ??throw new InvalidOperationException("Missing native appearance prefab: "+name);
            GameObject asset=AssetDatabase.LoadAssetAtPath<GameObject>(path)??throw new InvalidOperationException("Missing native appearance asset: "+path);
            GameObject visual=(GameObject)PrefabUtility.InstantiatePrefab(asset,holder.scene);visual.transform.SetParent(holder.transform,false);
            // These generated room kits have an authored floor origin and their
            // own colliders. Recentering their bounds would raise buried slabs,
            // move earthwork anchors, and flatten separate wall collisions.
            if(authoredRoom)return;
            Bounds bounds=new Bounds();bool first=true;foreach(Renderer renderer in visual.GetComponentsInChildren<Renderer>(true)){if(first){bounds=renderer.bounds;first=false;}else bounds.Encapsulate(renderer.bounds);}
            Vector3 localCenter=holder.transform.InverseTransformPoint(bounds.center);
            Vector3 offset=new Vector3(-localCenter.x,holder.transform.position.y-bounds.min.y,-localCenter.z);visual.transform.localPosition+=offset;
            PrefabUtility.RecordPrefabInstancePropertyModifications(visual.transform);
            foreach(Collider collider in visual.GetComponentsInChildren<Collider>(true)){collider.enabled=false;PrefabUtility.RecordPrefabInstancePropertyModifications(collider);}
            var collision=new GameObject("Collision");collision.transform.SetParent(holder.transform,false);
            foreach(var shape in KromkaSiteBuilder.Slice(path,asset,holder.transform.position.y+offset.y)){BoxCollider box=collision.AddComponent<BoxCollider>();box.center=shape.Center+offset;box.size=shape.Size;}
        }
        // Transient geometry reference for an already authored municipal replacement.
        // Uses the same Native/MarketStall producer and root frame as Bake, without
        // saving a scene or replacing the actual imported asset.
        internal static GameObject CaptureOrdinaryMunicipalReplacementReference(string prefabName,string type,Transform actualRoot)
        {
            if(string.IsNullOrEmpty(prefabName)||actualRoot==null||(type!=null&&type!="marketStall"))
                throw new InvalidOperationException("Invalid exact municipal replacement reference");
            var holder=new GameObject("MunicipalReference");
            try
            {
                holder.transform.position=actualRoot.position;
                holder.transform.rotation=actualRoot.rotation;
                holder.transform.localScale=actualRoot.lossyScale;
                Native(holder,prefabName);
                if(type=="marketStall")MarketStall(holder,null);
                return holder;
            }
            catch{Object.DestroyImmediate(holder);throw;}
        }
        internal static void ClearVisual(GameObject holder)
        {
            foreach(Transform child in holder.transform.Cast<Transform>().ToArray())Object.DestroyImmediate(child.gameObject);
            foreach(Collider collider in holder.GetComponents<Collider>())Object.DestroyImmediate(collider);
            foreach(Renderer renderer in holder.GetComponents<Renderer>())Object.DestroyImmediate(renderer);
            foreach(MeshFilter filter in holder.GetComponents<MeshFilter>())Object.DestroyImmediate(filter);
        }
        private static void MarketStall(GameObject holder,Material material)
        {
            // The cloth is a native 4.68 x 4.33 m asset. Posts are authored
            // geometry; no imported building is reduced to fit a city plot.
            foreach(float x in new[]{-2.1f,2.1f})foreach(float z in new[]{-1.9f,1.9f})
            {
                var post=GameObject.CreatePrimitive(PrimitiveType.Cube);post.name="StallSupport";post.transform.SetParent(holder.transform,false);
                post.transform.localPosition=new Vector3(x,-1.2f,z);post.transform.localScale=new Vector3(.12f,2.4f,.12f);post.GetComponent<Renderer>().sharedMaterial=material;
            }
        }
        private static void BankRoof(RoaUnityLocationScene location,Dictionary<string,KromkaPlacedObjectAuthoring> markers,Dictionary<string,JObject> rows,Material material)
        {
            const string id="city_bank_roof";
            if(markers.TryGetValue(id,out var old))Object.DestroyImmediate(old.gameObject);
            var holder=new GameObject(id);holder.transform.SetParent(location.transform.Find("StaticContent_EDITABLE")??location.transform,false);holder.transform.position=new Vector3(37,3.42f,37);
            var slab=GameObject.CreatePrimitive(PrimitiveType.Cube);slab.name="BankSheetRoof";slab.transform.SetParent(holder.transform,false);slab.transform.localScale=new Vector3(28.8f,.16f,28.8f);Object.DestroyImmediate(slab.GetComponent<Collider>());slab.GetComponent<Renderer>().sharedMaterial=material;
            for(int i=0;i<15;i++)
            {
                var seam=GameObject.CreatePrimitive(PrimitiveType.Cube);seam.name="RoofStandingSeam";seam.transform.SetParent(holder.transform,false);seam.transform.localPosition=new Vector3(-14+i*2,.11f,0);seam.transform.localScale=new Vector3(.07f,.12f,28.8f);Object.DestroyImmediate(seam.GetComponent<Collider>());seam.GetComponent<Renderer>().sharedMaterial=material;
            }
            holder.AddComponent<KromkaPlacedObjectAuthoring>().Configure(id,string.Empty,"roof",new[]{"city-kit","city-building","city-roof","roof-cutaway","bank"},false,false,false);holder.AddComponent<RoaUnityLocationObject>().Configure(id);
            rows[id]=new JObject { ["id"]=id,["model"]="cargoStack",["name"]="Крыша городского банка" };
        }
        // Civic composition is owned geometry. Imported cloth and furniture retain unit scale.
        private static void CivicCanopy(GameObject holder,Material material)
        {
            foreach(float x in new[]{-2.1f,2.1f})foreach(float z in new[]{-1.9f,1.9f})
                CivicBox(holder,"CivicCanopyPost",new Vector3(x,1.2f,z),new Vector3(.12f,2.4f,.12f),material,true);
            CivicBox(holder,"CivicCanopyRoof",new Vector3(0,2.46f,0),new Vector3(4.68f,.12f,4.33f),material,false);
            foreach(float x in new[]{-2.1f,2.1f})
                CivicBox(holder,"CivicCanopyBeam",new Vector3(x,2.3f,0),new Vector3(.15f,.2f,4.1f),material,false);
        }
        private static void CivicBox(GameObject holder,string name,Vector3 center,Vector3 size,Material material,bool collision)
        {
            var box=GameObject.CreatePrimitive(PrimitiveType.Cube);box.name=name;
            box.transform.SetParent(holder.transform,false);box.transform.localPosition=center;box.transform.localScale=size;
            box.GetComponent<Renderer>().sharedMaterial=material;
            if(!collision)Object.DestroyImmediate(box.GetComponent<Collider>());
        }
        private static readonly Dictionary<char,string[]> CivicGlyphs=new Dictionary<char,string[]>
        {
            ['А']=new[]{"01110","10001","10001","11111","10001","10001","10001"},
            ['Б']=new[]{"11111","10000","10000","11110","10001","10001","11110"},
            ['В']=new[]{"11110","10001","10001","11110","10001","10001","11110"},
            ['И']=new[]{"10001","10001","10011","10101","11001","10001","10001"},
            ['К']=new[]{"10001","10010","10100","11000","10100","10010","10001"},
            ['Н']=new[]{"10001","10001","10001","11111","10001","10001","10001"},
            ['О']=new[]{"01110","10001","10001","10001","10001","10001","01110"},
            ['П']=new[]{"11111","10001","10001","10001","10001","10001","10001"},
            ['Р']=new[]{"11110","10001","10001","11110","10000","10000","10000"},
            ['У']=new[]{"10001","10001","10001","01111","00001","00001","11110"},
            ['Ц']=new[]{"10010","10010","10010","10010","10010","11111","00001"}
        };
        private static void CivicFascia(GameObject holder,string[] lines,float floorOffset)
        {
            if(lines==null||lines.Length<1||lines.Length>3||lines.Any(line=>string.IsNullOrEmpty(line)||line.Length>12||line.Any(letter=>!CivicGlyphs.ContainsKey(letter))))
                throw new InvalidOperationException("Invalid civic fascia caption");
            var panel=new Material(Shader.Find("Universal Render Pipeline/Lit"));panel.name="CivicIvorySign";
            panel.color=new Color(.78f,.75f,.61f);Save(panel);
            var ink=new Material(Shader.Find("Universal Render Pipeline/Lit"));ink.name="CivicCharcoalLetter";
            ink.color=new Color(.07f,.085f,.08f);Save(ink);
            CivicBox(holder,"CivicServiceFascia",new Vector3(-2.39f,floorOffset+2.5f,0),new Vector3(.08f,.94f,3.9f),panel,false);
            foreach(float z in new[]{-1.9f,1.9f})
                CivicBox(holder,"CivicSignMount",new Vector3(-2.24f,floorOffset+2.35f,z),new Vector3(.4f,.1f,.12f),material:panel,collision:false);
            // The unchanged bank paving is at +.015m. These opaque paint strips
            // sit at +.020..028m and mark a 1.2m waiting lane; they have no collider.
            foreach(float x in new[]{-4.4f,-3.2f})
                CivicBox(holder,"CivicQueuePaint",new Vector3(x,floorOffset+.024f,-3.5f),new Vector3(.08f,.008f,3),material:panel,collision:false);
            var vertices=new List<Vector3>();var triangles=new List<int>();var uv=new List<Vector2>();
            float cell=lines.Length==3 ? .04f : .055f,lineHeight=lines.Length==3 ? .30f : .45f;
            for(int line=0;line<lines.Length;line++)
            {
                string text=lines[line];float startX=-(text.Length*6-1)*cell*.5f;
                float top=(lines.Length-1)*lineHeight*.5f+cell*3.5f-line*lineHeight;
                for(int letter=0;letter<text.Length;letter++)for(int row=0;row<7;row++)for(int column=0;column<5;column++)
                {
                    if(CivicGlyphs[text[letter]][row][column]!='1')continue;
                    float x=startX+(letter*6+column)*cell,y=top-row*cell;int index=vertices.Count;
                    vertices.Add(new Vector3(x,y-cell,0));vertices.Add(new Vector3(x+cell,y-cell,0));
                    vertices.Add(new Vector3(x+cell,y,0));vertices.Add(new Vector3(x,y,0));
                    uv.Add(new Vector2(x,y-cell));uv.Add(new Vector2(x+cell,y-cell));uv.Add(new Vector2(x+cell,y));uv.Add(new Vector2(x,y));
                    triangles.AddRange(new[]{index,index+2,index+1,index,index+3,index+2});
                }
            }
            var mesh=new Mesh {name="CivicServiceCaption"};mesh.SetVertices(vertices);mesh.SetTriangles(triangles,0);mesh.SetUVs(0,uv);mesh.RecalculateNormals();mesh.RecalculateBounds();Save(mesh);
            var label=new GameObject("CivicServiceCaption");label.transform.SetParent(holder.transform,false);
            label.transform.localPosition=new Vector3(-2.436f,floorOffset+2.5f,0);label.transform.localRotation=Quaternion.Euler(0,90,0);
            label.AddComponent<MeshFilter>().sharedMesh=mesh;label.AddComponent<MeshRenderer>().sharedMaterial=ink;
        }

        private static List<Object> _captureAssets;
        internal sealed class NativeBearingReference:IDisposable
        {
            internal GameObject Root;internal string Kind;internal List<Object> Assets;
            public void Dispose(){if(Root!=null)Object.DestroyImmediate(Root);foreach(var a in Assets??new List<Object>())if(a!=null)Object.DestroyImmediate(a);}
        }
        // Transient invocation of the SAME producer, never an asset rebuild.
        // Save remains byte-for-byte the ordinary producer path outside this scope.
        internal static NativeBearingReference CaptureBearingReference(string kind,JObject recipe)
        {
            if(_captureAssets!=null)throw new InvalidOperationException("Nested native reference capture");
            var result=new NativeBearingReference{Root=new GameObject("NativeBearingReference"),Kind=kind,Assets=new List<Object>()};_captureAssets=result.Assets;
            try
            {
                if(kind=="bankRoof")
                {
                    var location=result.Root.AddComponent<RoaUnityLocationScene>();var markers=new Dictionary<string,KromkaPlacedObjectAuthoring>();var rows=new Dictionary<string,JObject>();BankRoof(location,markers,rows,null);
                    var roof=result.Root.transform.Find("city_bank_roof").gameObject;roof.transform.SetParent(null,false);Object.DestroyImmediate(result.Root);result.Root=roof;roof.transform.SetPositionAndRotation(Vector3.zero,Quaternion.identity);
                }
                else if(kind=="authoredImportedPrefab")
                {
                    string name=recipe?.Value<string>("prefab");
                    if(!RoaNativeBearingSemantics.KnownImportedAppearanceRecipe(recipe))throw new InvalidOperationException("Unknown authored imported bearing reference");
                    Native(result.Root,name);
                }
                else if(kind=="civicCanopy")CivicCanopy(result.Root,null);
                else if(kind=="marketStall"){Native(result.Root,recipe.Value<string>("prefab")??throw new InvalidOperationException("Missing stall native prefab"));MarketStall(result.Root,null);}
                else throw new InvalidOperationException("Unknown native support producer kind");
                if(recipe?["civicCaption"]!=null)CivicFascia(result.Root,recipe["civicCaption"].ToObject<string[]>(),kind=="marketStall"?-2.4f:0);
                return result;
            }
            catch{result.Dispose();throw;}
            finally{_captureAssets=null;}
        }
        private static void Save(Object asset){if(_captureAssets!=null){_captureAssets.Add(asset);return;}asset.name+="_"+(++_part);AssetDatabase.AddObjectToAsset(asset,_bundle);}
    }
}
