#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Kromka;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Adds the same outside wall to saved local and overview scenes without projecting terrain.</summary>
    [InitializeOnLoad]
    public static partial class RoaWorldPerimeterWallBaker
    {
        const string RootName = "WorldPerimeterWall_AUTHORED";
        const string Folder = "Assets/Art/Kromka/WorldPerimeterWall";
        const string Output = "D:/FOnline-work-runtime/world-perimeter-wall";
        const string Prefabs = "Assets/Synty/PolygonApocalypse/Prefabs/Props/";
        static JObject plan;
        static Mesh bundle;
        static int part;
        static GameObject panelPrefab, columnPrefab, wirePrefab;
        static Bounds panelBounds, columnBounds, wireBounds;
        static Material concrete, metal;
        static double nextRequest;
        static RoaWorldPerimeterWallBaker() { if(!AssetDatabase.IsAssetImportWorkerProcess())EditorApplication.update+=Poll; }
        static void Poll()
        {
            if(EditorApplication.timeSinceStartup<nextRequest)return;nextRequest=EditorApplication.timeSinceStartup+1;
            string request=Path.GetFullPath(Application.dataPath+"/../Library/WorldPerimeterWall.request");
            if(!File.Exists(request)||EditorApplication.isCompiling||EditorApplication.isUpdating||EditorApplication.isPlayingOrWillChangePlaymode)return;
            string action=File.ReadAllText(request).Trim();File.Delete(request);
            try
            {
                if(action=="probe")ProbeSaved();else if(action=="webgl")RoaWebGlStagingBuild.Build();
                else if(action=="overview"){Initialize();BakeOverview();RoaWorldMapOverviewBaker.BakeSaved();ProbeOverview();}
                else if(action=="overview-probe"){Initialize();ProbeOverview();}
                else if(action=="release-memory")
                {
                    for(int i=0;i<SceneManager.sceneCount;i++)Need(!SceneManager.GetSceneAt(i).isDirty,"Save edited scenes before releasing memory");
                    EditorSceneManager.NewScene(NewSceneSetup.EmptyScene,NewSceneMode.Single);EditorUtility.UnloadUnusedAssetsImmediate();GC.Collect();
                }
                else if(action=="maps")
                {
                    var data=JObject.Parse(File.ReadAllText(Repo+"/data/kromka/world-perimeter-wall.json"));
                    RoaZoneMapBaker.RefreshLocationsFromFixture(Path.GetFullPath(Application.dataPath+"/../Library/GameEntryProbe/server.json"),data["owners"].Select(o=>o.Value<string>("locationId")).ToArray());
                }
                else if(action=="bake")Run();else throw new InvalidOperationException("Unknown perimeter action: "+action);
            }
            catch(Exception e){Directory.CreateDirectory(Output);File.WriteAllText(Output+"/request-error.json",new JObject{["status"]="FAIL",["action"]=action,["error"]=e.ToString()}.ToString());Debug.LogException(e);}
        }

        static void Need(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
        static string Repo => Path.GetFullPath(Application.dataPath + "/../..");
        static Vector2 P(JToken t) => new Vector2(t[0].Value<float>(), t[1].Value<float>());
        static Vector3 Outward(string side) => side == "north" ? Vector3.forward : side == "south" ? Vector3.back : side == "east" ? Vector3.right : Vector3.left;
        static Bounds NativeBounds(GameObject prefab)
        {
            Need(prefab != null && prefab.transform.localScale == Vector3.one, "Missing native scale-one wall module");
            var vertices = prefab.GetComponentsInChildren<MeshRenderer>(true).Where(r => r.enabled && r.gameObject.activeSelf)
                .SelectMany(r => r.GetComponent<MeshFilter>().sharedMesh.vertices.Select(r.transform.TransformPoint)).ToArray();
            var b = new Bounds(vertices[0], Vector3.zero); foreach (var v in vertices) b.Encapsulate(v); return b;
        }
        static void Initialize()
        {
            plan = JObject.Parse(File.ReadAllText(Repo + "/data/kromka/world-perimeter-wall.json"));
            Directory.CreateDirectory(Output); Directory.CreateDirectory(Folder); AssetDatabase.Refresh();
            panelPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(Prefabs + plan["panel"]["prefab"] + ".prefab");
            columnPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(Prefabs + plan["columns"] + ".prefab");
            wirePrefab = AssetDatabase.LoadAssetAtPath<GameObject>(Prefabs + plan["wire"] + ".prefab");
            panelBounds = NativeBounds(panelPrefab); columnBounds = NativeBounds(columnPrefab); wireBounds = NativeBounds(wirePrefab);
            Need(Mathf.Abs(panelBounds.size.z - 5) < .001f && Mathf.Abs(panelBounds.size.x - plan["panel"].Value<float>("thickness")) < .001f, "Native panel geometry changed");
            string materialPath = Folder + "/PerimeterConcrete.mat";
            concrete = AssetDatabase.LoadAssetAtPath<Material>(materialPath);
            if (concrete == null)
            {
                concrete = new Material(Shader.Find("Universal Render Pipeline/Lit")) { name = "Perimeter cast concrete" };
                concrete.SetColor("_BaseColor", new Color(.46f, .47f, .44f)); concrete.SetFloat("_Smoothness", .08f);
                // Foundation/joint finish shares the existing authored concrete texture.
                var source = AssetDatabase.FindAssets("Stvor t:Material", new[] { "Assets/Art/Kromka" }).Select(AssetDatabase.GUIDToAssetPath)
                    .Select(AssetDatabase.LoadAssetAtPath<Material>).FirstOrDefault(m => m.name.IndexOf("concrete", StringComparison.OrdinalIgnoreCase) >= 0 && m.HasProperty("_BaseMap") && m.GetTexture("_BaseMap") != null);
                if (source != null) concrete.SetTexture("_BaseMap", source.GetTexture("_BaseMap"));
                AssetDatabase.CreateAsset(concrete, materialPath);
            }
            string metalPath=Folder+"/PerimeterWireJoints.mat";metal=AssetDatabase.LoadAssetAtPath<Material>(metalPath);
            if(metal==null){metal=new Material(Shader.Find("Universal Render Pipeline/Lit")){name="Perimeter wire brackets"};metal.SetColor("_BaseColor",new Color(.16f,.18f,.17f));metal.SetFloat("_Metallic",.7f);AssetDatabase.CreateAsset(metal,metalPath);}
        }
        static void BeginBundle(string id)
        {
            string path = Folder + "/" + id + ".asset";
            bundle = AssetDatabase.LoadAssetAtPath<Mesh>(path); part = 0;
            if (bundle == null) { bundle = new Mesh { name = "PerimeterAssets_" + id }; AssetDatabase.CreateAsset(bundle, path); }
            else foreach (var item in AssetDatabase.LoadAllAssetsAtPath(path)) if (item != bundle) Object.DestroyImmediate(item, true);
        }
        static Mesh Save(Mesh mesh)
        {
            mesh.name = "Perimeter_" + (++part) + "_" + mesh.name; AssetDatabase.AddObjectToAsset(mesh, bundle); return mesh;
        }
        static GameObject Native(Transform parent, GameObject prefab, Vector3 pivot, Quaternion rotation)
        {
            var frame = new GameObject(prefab.name); frame.transform.SetParent(parent, false); frame.transform.SetPositionAndRotation(pivot, rotation);
            var item = (GameObject)PrefabUtility.InstantiatePrefab(prefab, parent.gameObject.scene); item.transform.SetParent(frame.transform, false);
            Need(item.transform.localScale == prefab.transform.localScale, "Resized imported module");
            foreach (var c in item.GetComponentsInChildren<Collider>(true)) { c.enabled = false; PrefabUtility.RecordPrefabInstancePropertyModifications(c); }
            return frame;
        }
        sealed class Boxes
        {
            readonly List<Vector3> vertices = new List<Vector3>(); readonly List<Vector2> uv = new List<Vector2>(); readonly List<int> indices = new List<int>();
            public void Add(Vector3 min, Vector3 max)
            {
                if (max.y - min.y < .001f) return;
                var v = new[] { new Vector3(min.x,min.y,min.z),new Vector3(max.x,min.y,min.z),new Vector3(max.x,min.y,max.z),new Vector3(min.x,min.y,max.z),new Vector3(min.x,max.y,min.z),new Vector3(max.x,max.y,min.z),new Vector3(max.x,max.y,max.z),new Vector3(min.x,max.y,max.z) };
                Shape(v);
            }
            public void Solid(BoxCollider box, Matrix4x4 frame)
            {
                var a=box.center-box.size/2;var b=box.center+box.size/2;
                Shape(new[]{new Vector3(a.x,a.y,a.z),new Vector3(b.x,a.y,a.z),new Vector3(b.x,a.y,b.z),new Vector3(a.x,a.y,b.z),new Vector3(a.x,b.y,a.z),new Vector3(b.x,b.y,a.z),new Vector3(b.x,b.y,b.z),new Vector3(a.x,b.y,b.z)}.Select(frame.MultiplyPoint3x4).ToArray());
            }
            void Shape(Vector3[] v)
            {
                foreach (var q in new[] { new[]{0,1,5,4},new[]{1,2,6,5},new[]{2,3,7,6},new[]{3,0,4,7},new[]{4,5,6,7},new[]{3,2,1,0} })
                {
                    int i = vertices.Count; foreach (int k in q) vertices.Add(v[k]);
                    float w = Vector3.Distance(v[q[0]], v[q[1]]), h = Vector3.Distance(v[q[1]], v[q[2]]);
                    uv.AddRange(new[] { Vector2.zero, new Vector2(w,0),new Vector2(w,h),new Vector2(0,h) }); indices.AddRange(new[] { i,i+2,i+1,i,i+3,i+2 });
                }
            }
            public void Rod(Vector3 a,Vector3 b,float radius)
            {
                float h=Vector3.Distance(a,b)/2;if(h<.0001f)return;var m=Matrix4x4.TRS((a+b)/2,Quaternion.FromToRotation(Vector3.up,(b-a).normalized),Vector3.one);
                Shape(new[]{new Vector3(-radius,-h,-radius),new Vector3(radius,-h,-radius),new Vector3(radius,-h,radius),new Vector3(-radius,-h,radius),new Vector3(-radius,h,-radius),new Vector3(radius,h,-radius),new Vector3(radius,h,radius),new Vector3(-radius,h,radius)}.Select(m.MultiplyPoint3x4).ToArray());
            }
            public Mesh Mesh(string name) { var m = new Mesh { name = name, indexFormat = IndexFormat.UInt32 }; m.SetVertices(vertices); m.SetUVs(0, uv); m.SetTriangles(indices, 0); m.RecalculateNormals(); m.RecalculateBounds(); return m; }
        }
        sealed class Ground
        {
            public RoaMeshSurfaceHeight sampler; public RoaSectorSurface.Profile profile; public Bounds bounds;
            public Ground(RoaUnityLocationScene location)
            {
                var f = location.GroundRenderer.GetComponent<MeshFilter>();
                sampler = new RoaMeshSurfaceHeight(f.sharedMesh.vertices.Select(f.transform.TransformPoint).ToArray(), f.sharedMesh.triangles); bounds = sampler.Bounds;
                profile = RoaSectorSurface.Find(location.LocationId);
            }
            public void Range(Vector3 a, Vector3 b, float halfX, float halfZ, out float low, out float high)
            {
                float x0 = Mathf.Clamp(Mathf.Min(a.x,b.x)-halfX,bounds.min.x,bounds.max.x), x1 = Mathf.Clamp(Mathf.Max(a.x,b.x)+halfX,bounds.min.x,bounds.max.x);
                float z0 = Mathf.Clamp(Mathf.Min(a.z,b.z)-halfZ,bounds.min.z,bounds.max.z), z1 = Mathf.Clamp(Mathf.Max(a.z,b.z)+halfZ,bounds.min.z,bounds.max.z);
                Need(sampler.TryHeightRange(x0,x1,z0,z1,out low,out high), "No actual saved footing support: " + profile.locationId);
            }
            public float Seat(Vector3 a, Vector3 b, float acrossX, float acrossZ, out float low)
            {
                Range(a,b,acrossX,acrossZ,out low,out float high);
                for(int i=0;i<=10;i++)
                {
                    Vector3 p=Vector3.Lerp(a,b,i/10f);var water=RoaSectorSurface.WaterAt(profile,p.x,p.z);
                    if(water.Inside)high=Mathf.Max(high,water.Height+.08f);
                }
                return high-.025f;
            }
            public bool Wet(Vector3 a,Vector3 b,float hx,float hz)
            {
                int count=Mathf.Max(1,Mathf.CeilToInt(Vector3.Distance(a,b)/.25f));
                for(int i=0;i<=count;i++)foreach(float dx in new[]{-hx,0,hx})foreach(float dz in new[]{-hz,0,hz})
                {
                    Vector3 point=Vector3.Lerp(a,b,i/(float)count)+new Vector3(dx,0,dz);var water=RoaSectorSurface.WaterAt(profile,point.x,point.z);
                    if(water.Inside&&sampler.TryHeight(point.x,point.z,out float floor)&&floor<water.Height+.02f)return true;
                }
                return false;
            }
        }
        static void Collider(Transform root, Vector3 a, Vector3 b, float halfX, float halfZ, float low, float top)
        {
            var box = new GameObject("Solid perimeter body").AddComponent<BoxCollider>(); box.transform.SetParent(root,false);
            Vector3 min = Vector3.Min(a,b)-new Vector3(halfX,0,halfZ), max = Vector3.Max(a,b)+new Vector3(halfX,0,halfZ);
            min.y=low-.12f;max.y=top;box.center=(min+max)/2;box.size=max-min;
        }
        static void Supported(Boxes foot, Ground ground, Vector3 a, Vector3 b, float halfX, float halfZ, float top)
        {
            int count=Mathf.Max(1,Mathf.CeilToInt(Vector3.Distance(a,b)/.5f));
            for(int i=0;i<count;i++)
            {
                var p=Vector3.Lerp(a,b,i/(float)count);var q=Vector3.Lerp(a,b,(i+1)/(float)count);
                ground.Range(p,q,halfX,halfZ,out float low,out _);
                var min=Vector3.Min(p,q)-new Vector3(halfX,0,halfZ);var max=Vector3.Max(p,q)+new Vector3(halfX,0,halfZ);
                min.y=low-.12f;max.y=top;foot.Add(min,max);
            }
        }
        static void Infill(Transform root, Boxes finish, Ground ground, Vector3 a, Vector3 b, float hx, float hz)
        {
            if(Vector3.Distance(a,b)<.0001f)return;
            float seat=ground.Seat(a,b,hx,hz,out float low),top=seat+panelBounds.size.y;
            if(ground.Wet(a,b,hx,hz)){WaterStop(root,a,b,hx,hz,low,top);return;}
            Supported(finish,ground,a,b,hx,hz,top);Collider(root,a,b,hx,hz,low,top);
        }
        static void WaterStop(Transform root,Vector3 a,Vector3 b,float hx,float hz,float low,float top)
        {
            Collider(root,a,b,hx,hz,low,top);var stop=root.GetChild(root.childCount-1).gameObject;stop.name="Water world boundary (no concrete)";stop.AddComponent<RoaWorldPerimeterWaterStop>();
        }
        static void Section(Transform root, JObject section, JObject owner, Ground ground, RoaWorldPerimeterWall marker, Boxes foot, Boxes joints, Boxes wires)
        {
            float x=section.Value<float>("x"),z=section.Value<float>("z"),hx=section.Value<float>("halfX"),hz=section.Value<float>("halfZ");
            var line=plan["lines"].OfType<JObject>().Single(l=>l.Value<string>("id")==section.Value<string>("edgeId"));
            Vector3 outward=Outward(line.Value<string>("side")),direction=Vector3.Cross(Vector3.up,outward);Quaternion rotation=Quaternion.LookRotation(-direction,Vector3.up);
            bool alongX=Mathf.Abs(direction.x)>.5f;float length=2*(alongX?hx:hz),cross=alongX?hz:hx;
            Vector3 centre=new Vector3(x,0,z),start=centre-direction*length/2,end=centre+direction*length/2;
            float ax=alongX?0:cross,az=alongX?cross:0;
            int count=section.Value<bool>("nativeOwner")?Mathf.FloorToInt((length+.0001f)/5):0;
            float margin=(length-count*5)/2;Vector3 from=start+direction*margin,to=end-direction*margin;
            if(count==0){Infill(root,joints,ground,start,end,ax,az);return;}
            Infill(root,joints,ground,start,from,ax,az);Infill(root,joints,ground,to,end,ax,az);
            var seats=new List<float>();
            for(int i=0;i<count;i++)
            {
                Vector3 a=from+direction*(i*5),b=a+direction*5;float seat=ground.Seat(a,b,ax,az,out float low);seats.Add(seat);
                if(ground.Wet(a,b,ax,az)){seats[seats.Count-1]=float.NaN;marker.WaterPanelsOmitted++;WaterStop(root,a,b,ax,az,low,seat+panelBounds.size.y);continue;}
                Vector3 pivot=a-outward*panelBounds.center.x;pivot.y=seat-panelBounds.min.y;Native(root,panelPrefab,pivot,rotation);marker.NativePanels++;
                Vector3 wire=(a+b)/2-rotation*new Vector3(wireBounds.center.x,0,wireBounds.center.z);wire.y=seat+panelBounds.size.y-.03f-wireBounds.min.y;Native(root,wirePrefab,wire,rotation);marker.NativeWires++;
                Supported(foot,ground,a,b,ax,az,seat+.025f);Collider(root,a,b,ax,az,low,seat+panelBounds.size.y);
            }
            for(int i=0;i<=count;i++)
            {
                Vector3 p=from+direction*(i*5);
                if(Mathf.Abs(p.x)>owner.Value<float>("width")/2-.6f||Mathf.Abs(p.z)>owner.Value<float>("depth")/2-.6f)continue;
                var adjacent=new[]{i-1,i}.Where(n=>n>=0&&n<count&&!float.IsNaN(seats[n])).ToArray();if(adjacent.Length==0)continue;
                float seat=adjacent.Max(n=>seats[n]);
                Vector3 post=p+Vector3.up*(seat+panelBounds.size.y);wires.Rod(post,post+Vector3.up*1.06f,.022f);
                float gap=(5-wireBounds.size.z)/2;
                foreach(int neighbour in adjacent)
                    foreach(float level in new[]{.08f,.98f})wires.Rod(p+direction*(neighbour<i?-gap:gap)+Vector3.up*(seats[neighbour]+panelBounds.size.y+level),post+Vector3.up*level,.009f);
                Vector3 pivot=p-rotation*new Vector3(columnBounds.center.x,0,columnBounds.center.z);pivot.y=seat-columnBounds.min.y;Native(root,columnPrefab,pivot,rotation);marker.NativeColumns++;
                ground.Range(p,p,.48f,.48f,out float low,out _);foot.Add(new Vector3(p.x-.48f,low-.12f,p.z-.48f),new Vector3(p.x+.48f,seat+.025f,p.z+.48f));
            }
        }
        static void Render(Transform root, Mesh mesh, Material material, string name)
        {
            if(mesh.vertexCount==0){Object.DestroyImmediate(mesh);return;}
            var child=new GameObject(name);child.transform.SetParent(root,false);child.AddComponent<MeshFilter>().sharedMesh=Save(mesh);child.AddComponent<MeshRenderer>().sharedMaterial=material;
        }
        static JObject BakeLocal(JObject owner)
        {
            string id=owner.Value<string>("locationId"),path=KromkaLocationSceneCatalog.ScenePath(id);
            var scene=EditorSceneManager.OpenScene(path);var location=Object.FindAnyObjectByType<RoaUnityLocationScene>();Need(location!=null&&location.LocationId==id,"Wrong saved scene: "+id);
            Need(location.transform.position==Vector3.zero&&location.transform.rotation==Quaternion.identity&&location.transform.lossyScale==Vector3.one,"Local perimeter requires the saved native location frame: "+id);
            var old=location.transform.Find(RootName);if(old!=null)Object.DestroyImmediate(old.gameObject);
            BeginBundle(id);var root=new GameObject(RootName);root.transform.SetParent(location.transform,false);
            var marker=root.AddComponent<RoaWorldPerimeterWall>();marker.SourceHash=plan.Value<string>("contentSHA256");marker.LocationId=id;marker.SectionIds=owner["sections"].Select(s=>s.Value<string>("edgeId")).ToArray();
            marker.WaterVisualPolicy="land-only-v1";
            var ground=new Ground(location);var foot=new Boxes();var joints=new Boxes();var wires=new Boxes();
            foreach(var section in owner["sections"].OfType<JObject>())Section(root.transform,section,owner,ground,marker,foot,joints,wires);
            Render(root.transform,foot.Mesh("GroundedFootings"),concrete,"Continuous grounded foundation");Render(root.transform,joints.Mesh("ClosedJointInfills"),concrete,"Closed concrete joints");
            Render(root.transform,wires.Mesh("SupportedWireJoints"),metal,"Attached wire posts and strands");
            RoaBoundaryStorm.Ensure(marker).Rebuild();
            AssetDatabase.SaveAssets();EditorSceneManager.MarkSceneDirty(scene);EditorSceneManager.SaveScene(scene);
            return new JObject{["locationId"]=id,["sections"]=marker.SectionIds.Length,["panels"]=marker.NativePanels,["columns"]=marker.NativeColumns,["wire"]=marker.NativeWires,["waterPanelsOmitted"]=marker.WaterPanelsOmitted};
        }
        static void BakeOverview()
        {
            var overview=EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.WorldMapScenePath);
            var authored=Object.FindAnyObjectByType<RoaUnityGlobalMapScene>();Need(authored!=null,"Saved overview missing");
            var old=authored.transform.Find(RootName);if(old!=null)Object.DestroyImmediate(old.gameObject);
            BeginBundle("Overview");var boxes=new Boxes();int solids=0;
            foreach(var owner in plan["owners"].OfType<JObject>())
            {
                var local=EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.ScenePath(owner.Value<string>("locationId")),OpenSceneMode.Additive);
                var location=local.GetRootGameObjects().SelectMany(r=>r.GetComponentsInChildren<RoaUnityLocationScene>(true)).Single();
                var wall=location.transform.Find(RootName);Need(wall!=null,"Missing saved local perimeter");
                float gain=owner.Value<float>("gain");
                var frame=Matrix4x4.TRS(new Vector3((owner.Value<float>("mapMinX")+10-190)*.1f,owner.Value<float>("datum"),(150-owner.Value<float>("mapMinY")-10)*.1f),Quaternion.identity,Vector3.one/gain);
                foreach(var solid in wall.GetComponentsInChildren<BoxCollider>(true).Where(c=>c.enabled&&!c.isTrigger))
                {
                    if(solid.GetComponent<RoaWorldPerimeterWaterStop>()!=null)continue;
                    // The overview retains each real solid's eight corners and
                    // stepped top/base. Native wire/facets are subpixel here.
                    boxes.Solid(solid,frame*location.transform.worldToLocalMatrix*solid.transform.localToWorldMatrix);solids++;
                }
                EditorSceneManager.CloseScene(local,true);
            }
            SceneManager.SetActiveScene(overview);var root=new GameObject(RootName);root.transform.SetParent(authored.transform,false);
            var mesh=boxes.Mesh("CompactOverviewSolids");Need(mesh.vertexCount==solids*24&&mesh.vertexCount<150000,"Overview wall exceeded the concrete proxy budget");
            Render(root.transform,mesh,concrete,"Saved concrete silhouettes");
            foreach(var t in root.GetComponentsInChildren<Transform>(true))t.gameObject.layer=30;
            var marker=root.AddComponent<RoaWorldPerimeterWall>();marker.SourceHash=plan.Value<string>("contentSHA256");RoaBoundaryStorm.Ensure(marker).Rebuild();
            AssetDatabase.SaveAssets();EditorSceneManager.MarkSceneDirty(overview);EditorSceneManager.SaveScene(overview);
            File.WriteAllText(Output+"/overview-budget.json",new JObject{["status"]="PASS",["savedSolids"]=solids,["vertices"]=mesh.vertexCount,["indices"]=mesh.GetIndexCount(0),["nativeOverviewVerticesBefore"]=10697368,["localScenesModified"]=false}.ToString());
        }
        [MenuItem("Realm of Ashes/World map/Bake closed concrete world perimeter")]
        public static void Run()
        {
            try
            {
                Need(!EditorApplication.isPlayingOrWillChangePlaymode,"Requires Edit mode");
                for(int i=0;i<SceneManager.sceneCount;i++)Need(!SceneManager.GetSceneAt(i).isDirty,"Save edited scenes first");
                Initialize();var rows=new JArray();
                foreach(var owner in plan["owners"].OfType<JObject>())
                {
                    string path=KromkaLocationSceneCatalog.ScenePath(owner.Value<string>("locationId"));string backup=Output+"/before/"+Path.GetFileName(path);Directory.CreateDirectory(Path.GetDirectoryName(backup));if(!File.Exists(backup))File.Copy(path,backup);
                    rows.Add(BakeLocal(owner));Debug.Log("[WORLD PERIMETER] Saved "+owner["locationId"]);
                }
                string global=KromkaLocationSceneCatalog.WorldMapScenePath; if(!File.Exists(Output+"/before-global.unity"))File.Copy(global,Output+"/before-global.unity");
                BakeOverview();RoaWorldMapOverviewBaker.BakeSaved();
                File.WriteAllText(Output+"/bake.json",new JObject{["status"]="PASS",["sourceHash"]=plan["contentSHA256"],["locations"]=rows}.ToString());
                Debug.Log("[WORLD PERIMETER] PASS saved local and global closed concrete walls");if(Application.isBatchMode)EditorApplication.Exit(0);
            }
            catch(Exception e){Debug.LogException(e);if(Application.isBatchMode)EditorApplication.Exit(1);else throw;}
        }
    }
}
#endif
