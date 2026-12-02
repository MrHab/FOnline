#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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
    public static partial class RoaStvorQuarantineWalls
    {
        sealed class NativeAsset
        {
            public string path;public GameObject prefab;public Vector3[] vertices;public Bounds bounds;
        }
        sealed class Module
        {
            public JObject source;public string id,role;public NativeAsset native,wire;public Vector3 center,pivot,wirePivot;
            public Quaternion rotation;public Bounds body;public float seat,low,high;public string[] adjacent;
        }
        static readonly Dictionary<string,NativeAsset> NativeAssets=new Dictionary<string,NativeAsset>();
        static readonly Dictionary<string,Module> Modules=new Dictionary<string,Module>();
        static RoaMeshSurfaceHeight preparedGround;static MeshFilter preparedFilter;static string preparedLayoutSha;
        static Vector3 Point(JToken token)=>new Vector3(token.Value<float>("x"),0,token.Value<float>("z"));
        static void Assert(bool condition,string message){if(!condition)throw new InvalidOperationException(message);}
        static NativeAsset Asset(string name)
        {
            if(NativeAssets.TryGetValue(name,out var cached))return cached;
            string path=AssetDatabase.FindAssets(name+" t:Prefab",new[]{AssetRoot}).Select(AssetDatabase.GUIDToAssetPath).Single(p=>Path.GetFileNameWithoutExtension(p)==name);
            var prefab=AssetDatabase.LoadAssetAtPath<GameObject>(path);Assert(Vector3.Distance(prefab.transform.localScale,Vector3.one)<.000001f,"Unexpected authored native scale: "+name);
            var vertices=prefab.GetComponentsInChildren<MeshRenderer>(true).Where(r=>r.enabled&&r.gameObject.activeSelf)
                .SelectMany(r=>r.GetComponent<MeshFilter>().sharedMesh.vertices.Select(r.transform.TransformPoint)).ToArray();
            var asset=new NativeAsset{path=path,prefab=prefab,vertices=vertices,bounds=BoundsOf(vertices)};NativeAssets[name]=asset;return asset;
        }
        static Bounds TransformedBounds(Bounds bounds,Vector3 pivot,Quaternion rotation)
        {
            var points=new List<Vector3>();for(int i=0;i<8;i++)points.Add(pivot+rotation*(bounds.center+Vector3.Scale(bounds.extents,new Vector3((i&1)==0?-1:1,(i&2)==0?-1:1,(i&4)==0?-1:1))));return BoundsOf(points);
        }
        static void GroundRange(Bounds bounds,out float low,out float high)
        {
            Assert(preparedGround.TryHeightRange(bounds.min.x,bounds.max.x,bounds.min.z,bounds.max.z,out low,out high),"Native wall footprint leaves saved ground: "+bounds);
        }
        public static void Prepare(JObject layout,MeshFilter savedGround)
        {
            preparedFilter=savedGround;preparedGround=new RoaMeshSurfaceHeight(savedGround.sharedMesh.vertices.Select(savedGround.transform.TransformPoint).ToArray(),savedGround.sharedMesh.triangles);Modules.Clear();
            foreach(var spec in layout["walls"].OfType<JObject>())foreach(var source in (spec["nativeModules"] as JArray??new JArray()).OfType<JObject>())
            {
                string id=source.Value<string>("id")??spec.Value<string>("id");Assert(id==spec.Value<string>("id"),"Each module must have a separate authoritative wall row");
                var module=new Module{id=id,source=source,role=source.Value<string>("role"),native=Asset(source.Value<string>("prefab"))};Modules.Add(id,module);
            }
            foreach(var module in Modules.Values.Where(m=>m.role=="panel"))
            {
                Vector3 from=Point(module.source["from"]),to=Point(module.source["to"]),direction=(to-from).normalized;
                Assert(Mathf.Abs(Vector3.Distance(from,to)-module.native.bounds.size.z)<.005f,"Native panel does not match five metre endpoints: "+module.id);
                module.rotation=Quaternion.LookRotation(-direction,Vector3.up);var outward=Point(module.source["outward"]).normalized;Assert(Vector3.Dot(module.rotation*Vector3.right,outward)>.999f,"Panel ordering reverses native outward face: "+module.id);
                module.center=(from+to)/2;module.pivot=from-outward*module.native.bounds.center.x;
                var planBounds=TransformedBounds(module.native.bounds,module.pivot,module.rotation);GroundRange(planBounds,out module.low,out module.high);module.seat=module.high-.025f;module.center.y=module.seat;module.pivot.y=module.seat-module.native.bounds.min.y;module.body=TransformedBounds(module.native.bounds,module.pivot,module.rotation);
                module.wire=Asset(module.source.Value<string>("wirePrefab")??"SM_Prop_Wall_Quarantine_BarbedWire_01");module.wirePivot=new Vector3(module.center.x,0,module.center.z)-module.rotation*new Vector3(module.wire.bounds.center.x,0,module.wire.bounds.center.z);module.wirePivot.y=module.body.max.y-.03f-module.wire.bounds.min.y;
            }
            foreach(var module in Modules.Values.Where(m=>m.role=="column"))
            {
                module.rotation=Quaternion.Euler(0,module.source.Value<float?>("yaw")??0,0);module.center=Point(module.source["position"]);module.adjacent=module.source["adjacentPanelIds"].Values<string>().ToArray();Assert(module.adjacent.Length>=1&&module.adjacent.All(Modules.ContainsKey),"Column has missing panel neighbours: "+module.id);
                module.pivot=module.center-module.rotation*new Vector3(module.native.bounds.center.x,0,module.native.bounds.center.z);var planBounds=TransformedBounds(module.native.bounds,module.pivot,module.rotation);GroundRange(planBounds,out module.low,out module.high);
                module.seat=Mathf.Max(module.high-.025f,module.adjacent.Max(id=>Modules[id].seat));module.center.y=module.seat;module.pivot.y=module.seat-module.native.bounds.min.y;module.body=TransformedBounds(module.native.bounds,module.pivot,module.rotation);
            }
            Assert(Modules.Values.All(m=>m.role=="panel"||m.role=="column"),"Unsupported native perimeter role");
            string path=Path.GetFullPath(Path.Combine(Application.dataPath,"../../data/kromka/stvor-infrastructure-layout.json"));preparedLayoutSha=Sha(path);
        }
        static void EnsurePrepared(GameObject root)
        {
            var location=root.GetComponentInParent<RoaUnityLocationScene>();Assert(location!=null,"Native perimeter requires a saved location ground");var filter=location.GroundRenderer.GetComponent<MeshFilter>();string path=Path.GetFullPath(Path.Combine(Application.dataPath,"../../data/kromka/stvor-infrastructure-layout.json"));
            if(preparedFilter!=filter||preparedGround==null||preparedLayoutSha!=Sha(path))Prepare(JObject.Parse(File.ReadAllText(path)),filter);
        }
        static GameObject InstantiateNative(GameObject owner,NativeAsset asset,string name,Vector3 pivot,Quaternion rotation)
        {
            var frame=new GameObject(name);frame.transform.SetParent(owner.transform,false);frame.transform.SetPositionAndRotation(pivot,rotation);var native=(GameObject)PrefabUtility.InstantiatePrefab(asset.prefab,owner.scene);native.transform.SetParent(frame.transform,false);
            Assert(Vector3.Distance(native.transform.localScale,asset.prefab.transform.localScale)<.000001f,"Native instance scale changed");
            foreach(var collider in native.GetComponentsInChildren<Collider>(true)){collider.enabled=false;PrefabUtility.RecordPrefabInstancePropertyModifications(collider);}return frame;
        }
        static void Collider(GameObject root,string name,Vector3 center,Quaternion rotation,Vector3 size)
        {
            var child=new GameObject(name);child.transform.SetParent(root.transform,false);child.transform.SetPositionAndRotation(center,rotation);var box=child.AddComponent<BoxCollider>();box.size=size;
        }
        static void Footing(GameObject root,Module module,MeshSink sink)
        {
            var bounds=module.native.bounds;int count=module.role=="panel"?10:2;float top=module.seat+.025f;
            for(int i=0;i<count;i++)
            {
                float z=bounds.min.z+bounds.size.z*(i+.5f)/count;var center=module.pivot+module.rotation*new Vector3(bounds.center.x,0,z);var size=new Vector3(bounds.size.x,0,bounds.size.z/count);var localBounds=new Bounds(new Vector3(bounds.center.x,0,z),new Vector3(size.x,0,size.z));var world=TransformedBounds(localBounds,module.pivot,module.rotation);GroundRange(world,out float low,out _);float bottom=low-.12f;
                if(top>bottom+.01f)sink.Box(new Vector3(center.x,(bottom+top)/2,center.z),new Vector3(size.x,top-bottom,size.z),module.rotation);
            }
            float floor=module.low-.12f;if(top>floor+.01f)Collider(root,"Supported native footing",new Vector3(module.body.center.x,(floor+top)/2,module.body.center.z),module.rotation,new Vector3(bounds.size.x,top-floor,bounds.size.z));
        }
        static Vector3 WireEnd(Module panel,Vector3 joint,bool upper)
        {
            var local=Quaternion.Inverse(panel.rotation)*(joint-panel.wirePivot);bool positive=local.z>panel.wire.bounds.center.z;float extreme=positive?panel.wire.bounds.max.z:panel.wire.bounds.min.z;var edge=panel.wire.vertices.Where(p=>Mathf.Abs(p.z-extreme)<.02f).ToArray();Assert(edge.Length>0,"Native wire has no measured terminal");float y=upper?edge.Max(p=>p.y):edge.Min(p=>p.y);var level=edge.Where(p=>Mathf.Abs(p.y-y)<.003f).ToArray();var point=level.Aggregate(Vector3.zero,(sum,p)=>sum+p)/level.Length;return panel.wirePivot+panel.rotation*point;
        }
        public static void BuildWall(GameObject root,JObject spec,RoaStvorInfrastructureGeometry.Materials materials,Action<Object> save)
        {
            EnsurePrepared(root);string id=spec.Value<string>("id");Assert(Modules.TryGetValue(id,out var module),"Unprepared native wall: "+id);root.transform.SetPositionAndRotation(module.center,Quaternion.identity);root.transform.localScale=Vector3.one;
            (root.GetComponent<RoaTerrainPlacement>()??root.AddComponent<RoaTerrainPlacement>()).GroundOffset=module.seat;
            InstantiateNative(root,module.native,"Native wall body",module.pivot,module.rotation);
            Collider(root,"Native solid body",module.pivot+module.rotation*module.native.bounds.center,module.rotation,module.native.bounds.size);
            var footing=new MeshSink(root);Footing(root,module,footing);footing.Flush("Native grounded footing",materials.darkConcrete,save);
            if(module.role=="panel")InstantiateNative(root,module.wire,"Native barbed wire",module.wirePivot,module.rotation);
            else
            {
                var metal=new MeshSink(root);Vector3 cap=new Vector3(module.body.center.x,module.body.max.y,module.body.center.z);Vector3 outward=Point(module.source["outward"]).normalized;Vector3 anchor=cap+outward*.06f;
                metal.Box(cap+Vector3.up*.013f,new Vector3(.16f,.026f,.16f),module.rotation);metal.Rod(anchor-Vector3.up*.025f,anchor+Vector3.up*.57f,.021f);
                foreach(string panelId in module.adjacent)for(int level=0;level<2;level++)metal.Rod(WireEnd(Modules[panelId],Point(module.source["jointPosition"]??module.source["position"]),level==1),anchor+Vector3.up*(level==1?.51f:-.03f),.009f);
                metal.Flush("Measured wire joint connections",materials.metal,save);
            }
        }
        sealed class MeshSink
        {
            readonly GameObject root;readonly List<Vector3> vertices=new List<Vector3>();readonly List<Vector2> uv=new List<Vector2>();readonly List<int> triangles=new List<int>();
            public MeshSink(GameObject owner){root=owner;}
            void Quad(Vector3 a,Vector3 b,Vector3 c,Vector3 d)
            {
                int i=vertices.Count;foreach(var p in new[]{a,b,c,d})vertices.Add(root.transform.InverseTransformPoint(p));float w=Vector3.Distance(a,b),h=Vector3.Distance(b,c);uv.AddRange(new[]{Vector2.zero,new Vector2(w,0),new Vector2(w,h),new Vector2(0,h)});triangles.AddRange(new[]{i,i+1,i+2,i,i+2,i+3});
            }
            public void Box(Vector3 center,Vector3 size,Quaternion rotation)
            {
                var p=new Vector3[8];for(int i=0;i<8;i++)p[i]=center+rotation*Vector3.Scale(size*.5f,new Vector3((i&1)==0?-1:1,(i&2)==0?-1:1,(i&4)==0?-1:1));
                foreach(var face in new[]{new[]{0,4,6,2},new[]{1,3,7,5},new[]{0,1,5,4},new[]{2,6,7,3},new[]{0,2,3,1},new[]{4,5,7,6}})Quad(p[face[0]],p[face[1]],p[face[2]],p[face[3]]);
            }
            public void Rod(Vector3 a,Vector3 b,float radius)
            {
                if(Vector3.Distance(a,b)<.001f)return;var direction=(b-a).normalized;var x=Vector3.Cross(direction,Mathf.Abs(direction.y)>.95f?Vector3.right:Vector3.up).normalized*radius;var y=Vector3.Cross(direction,x).normalized*radius;
                for(int i=0;i<8;i++){float p=i*Mathf.PI/4,q=(i+1)*Mathf.PI/4;Vector3 u=x*Mathf.Cos(p)+y*Mathf.Sin(p),v=x*Mathf.Cos(q)+y*Mathf.Sin(q);Quad(a+u,a+v,b+v,b+u);}
            }
            public void Flush(string name,Material material,Action<Object> save)
            {
                if(vertices.Count==0)return;var mesh=new Mesh{name=name};if(vertices.Count>65535)mesh.indexFormat=UnityEngine.Rendering.IndexFormat.UInt32;mesh.SetVertices(vertices);mesh.SetUVs(0,uv);mesh.SetTriangles(triangles,0);mesh.RecalculateNormals();mesh.RecalculateBounds();save(mesh);var child=new GameObject(name);child.transform.SetParent(root.transform,false);child.AddComponent<MeshFilter>().sharedMesh=mesh;child.AddComponent<MeshRenderer>().sharedMaterial=material;
            }
        }
        public static JObject Inspect(RoaUnityLocationScene location,JObject layout)
        {
            var markers=location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true).ToDictionary(m=>m.StableObjectId);var measured=new JArray();var towers=location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true).Where(m=>m.StableObjectId.StartsWith("gate_tower_",StringComparison.Ordinal)).SelectMany(m=>m.GetComponentsInChildren<MeshRenderer>(true)).Where(r=>r.enabled&&r.gameObject.activeInHierarchy).ToArray();
            int corners=0;float minimumTowerClearance=float.PositiveInfinity;var gates=layout["gates"].OfType<JObject>().ToArray();
            foreach(var module in Modules.Values.OrderBy(m=>m.id,StringComparer.Ordinal))
            {
                Assert(markers.TryGetValue(module.id,out var marker),"Saved native wall marker missing: "+module.id);Assert(marker.gameObject.activeInHierarchy&&marker.BlocksMovement,"Saved native wall is not blocking: "+module.id);var root=marker.gameObject;var placement=root.GetComponent<RoaTerrainPlacement>();Assert(placement!=null&&Mathf.Abs(placement.GroundOffset-module.seat)<.001f,"Module walking band uses the wrong ground offset: "+module.id);
                var solids=root.GetComponentsInChildren<Collider>(true).Where(c=>c.enabled&&!c.isTrigger&&c.gameObject.activeInHierarchy).ToArray();Assert(solids.Length==2&&solids.All(c=>c is BoxCollider),"Native wall must have exactly supported body and footing boxes: "+module.id);Assert(KromkaWalkCollision.Shapes(root).Count>=1,"Native body absent from exported walking band: "+module.id);
                var nativeRoots=root.GetComponentsInChildren<Transform>(true).Where(t=>PrefabUtility.IsAnyPrefabInstanceRoot(t.gameObject)).ToArray();Assert(nativeRoots.Length==(module.role=="panel"?2:1),"Unexpected native prefab count: "+module.id);foreach(var native in nativeRoots){var source=PrefabUtility.GetCorrespondingObjectFromSource(native.gameObject);Assert(source!=null&&Vector3.Distance(native.localScale,source.transform.localScale)<.000001f&&Vector3.Distance(native.lossyScale,Vector3.one)<.000001f,"Native wall was resized: "+module.id);}
                var bodyFrame=root.transform.Find("Native wall body");Assert(bodyFrame!=null,"Saved native body frame missing: "+module.id);var actualBody=BoundsOf(bodyFrame.GetComponentsInChildren<MeshFilter>(true).Where(f=>f.sharedMesh!=null).SelectMany(f=>f.sharedMesh.vertices.Select(f.transform.TransformPoint)));Assert(Vector3.Distance(actualBody.min,module.body.min)<.002f&&Vector3.Distance(actualBody.max,module.body.max)<.002f,"Saved native wall pose differs from prepared native geometry: "+module.id);
                var footing=root.transform.Find("Native grounded footing");Assert(footing!=null,"Saved native footing missing: "+module.id);var footingMesh=footing.GetComponent<MeshFilter>();var actualFooting=BoundsOf(footingMesh.sharedMesh.vertices.Select(footing.TransformPoint));Assert(actualFooting.min.y<=module.low-.119f&&Mathf.Abs(actualFooting.max.y-(module.seat+.025f))<.002f&&actualFooting.min.x>=actualBody.min.x-.002f&&actualFooting.max.x<=actualBody.max.x+.002f&&actualFooting.min.z>=actualBody.min.z-.002f&&actualFooting.max.z<=actualBody.max.z+.002f,"Saved footing floats or oversizes native footprint: "+module.id);
                var renderers=root.GetComponentsInChildren<MeshRenderer>(true).Where(r=>r.enabled&&r.gameObject.activeInHierarchy).ToArray();
                foreach(var renderer in renderers)
                {
                    var b=renderer.bounds;Assert(b.min.x>=-80&&b.max.x<=80&&b.min.z>=-80&&b.max.z<=80,"Native wall leaves city extent: "+module.id);
                    foreach(var gate in gates){var c=gate["corridor"];bool overlap=b.min.x<c.Value<float>("maxX")-.0001f&&b.max.x>c.Value<float>("minX")+.0001f&&b.min.z<c.Value<float>("maxZ")-.0001f&&b.max.z>c.Value<float>("minZ")+.0001f;Assert(!overlap,"Rendered native wall/footing enters protected "+gate["direction"]+" corridor: "+module.id);}
                    foreach(var tower in towers){Assert(!b.Intersects(tower.bounds),"Native wall volume intersects tower: "+module.id);float dx=Mathf.Max(0,Mathf.Max(b.min.x-tower.bounds.max.x,tower.bounds.min.x-b.max.x)),dz=Mathf.Max(0,Mathf.Max(b.min.z-tower.bounds.max.z,tower.bounds.min.z-b.max.z));minimumTowerClearance=Mathf.Min(minimumTowerClearance,Mathf.Sqrt(dx*dx+dz*dz));}
                }
                foreach(var collider in solids)foreach(var gate in gates){var b=collider.bounds;var c=gate["corridor"];Assert(!(b.min.x<c.Value<float>("maxX")-.0001f&&b.max.x>c.Value<float>("minX")+.0001f&&b.min.z<c.Value<float>("maxZ")-.0001f&&b.max.z>c.Value<float>("minZ")+.0001f),"Physical native wall enters protected gate: "+module.id);}
                if(module.role=="column")foreach(string adjacent in module.adjacent){var panel=Modules[adjacent];Assert(module.body.Intersects(panel.body),"Native panel does not join its real column: "+module.id+" / "+adjacent);}if(module.role=="column"&&module.adjacent.Length==2&&Mathf.Abs(Vector3.Dot(Modules[module.adjacent[0]].rotation*Vector3.forward,Modules[module.adjacent[1]].rotation*Vector3.forward))<.5f)corners++;
                measured.Add(new JObject{{"id",module.id},{"role",module.role},{"seat",module.seat},{"groundMinimum",module.low},{"groundMaximum",module.high},{"maximumFoundationHeight",module.seat-module.low+.025f},{"renderedNativeBody",B(actualBody)},{"actualFooting",B(actualFooting)},{"bodyFootingOverlap",actualFooting.max.y-actualBody.min.y},{"rootGroundOffset",placement.GroundOffset},{"exportedBodyShapes",KromkaWalkCollision.Shapes(root).Count},{"nativeInstances",nativeRoots.Length},{"nativeScalePreserved",true},{"groundContact",true},{"nativeMeshCollidersDisabled",true}});
            }
            Assert(corners==4,"Expected four joined native corner columns");return new JObject{{"status","MEASURED_NOT_MOVEMENT_OR_CRITIC_ACCEPTED"},{"panels",Modules.Values.Count(m=>m.role=="panel")},{"columns",Modules.Values.Count(m=>m.role=="column")},{"joinedCorners",corners},{"protectedGateCorridors",gates.Length},{"minimumRenderedTowerClearanceXZ",minimumTowerClearance},{"modules",measured}};
        }
    }

    public static partial class RoaStvorInfrastructureBaker
    {
        [MenuItem("Realm of Ashes/Stvor/Rebuild native quarantine perimeter only (keep editor open)")]
        public static void RepairNativeQuarantineWallsMenu()=>RepairNativeQuarantineWalls(true);
        [MenuItem("Realm of Ashes/Stvor/Measure native quarantine perimeter plan (read only)")]
        public static void MeasureNativeQuarantineWallsMenu()=>RepairNativeQuarantineWalls(false);
        static void RepairNativeQuarantineWalls(bool saveResult)
        {
            string folder="D:/FOnline-work-runtime/stvor-quarantine-walls";Directory.CreateDirectory(folder);
            var transient=new List<Object>();string output=folder+(saveResult?"/saved.json":"/planned.json");bool authoredSceneOpened=false;
            try
            {
                if(EditorApplication.isPlayingOrWillChangePlaymode)throw new InvalidOperationException("Exit Play first");for(int i=0;i<UnityEngine.SceneManagement.SceneManager.sceneCount;i++)if(UnityEngine.SceneManagement.SceneManager.GetSceneAt(i).isDirty)throw new InvalidOperationException("Save open scenes first");
                string repository=Path.GetFullPath(Path.Combine(Application.dataPath,"../..")),dataPath=repository+"/data/locations/sluiceCity.json",blueprintPath=repository+"/data/kromka/stvor-infrastructure-layout.json";city=JObject.Parse(File.ReadAllText(dataPath));layout=JObject.Parse(File.ReadAllText(blueprintPath));rows=((JArray)city["objects"]).OfType<JObject>().ToDictionary(r=>r.Value<string>("id"));var specs=layout["walls"].OfType<JObject>().ToArray();var own=new HashSet<string>(specs.Select(s=>s.Value<string>("id")).Concat(rows.Keys.Where(id=>id.StartsWith("wall_quarantine_",StringComparison.Ordinal))));string protectedRows=ProtectedRows(own.Contains);var top=(JObject)city.DeepClone();top.Remove("objects");
                string backup=folder+"/before-save-"+DateTime.UtcNow.ToString("yyyyMMddTHHmmssfff");Directory.CreateDirectory(backup);File.Copy(ScenePath,backup+"/scene.unity");File.Copy(dataPath,backup+"/city.json");
                var scene=EditorSceneManager.OpenScene(ScenePath);authoredSceneOpened=true;location=Object.FindFirstObjectByType<RoaUnityLocationScene>();infrastructure=location.transform.Find("StvorInfrastructure")??throw new InvalidOperationException("Saved infrastructure root is missing");string protectedGeometry=QuarantineProtectedGeometry(own);var ground=location.GroundRenderer.GetComponent<MeshFilter>();string terrain=MeshHash(ground.sharedMesh);groundFrame=ground.transform;groundHeight=new RoaMeshSurfaceHeight(ground.sharedMesh);RoaStvorQuarantineWalls.Prepare(layout,ground);
                string bundlePath=Art+"/InfrastructureGeometry.asset";bundle=AssetDatabase.LoadAssetAtPath<Mesh>(bundlePath)??throw new InvalidOperationException("Saved infrastructure asset missing");part=AssetDatabase.LoadAllAssetsAtPath(bundlePath).Length;var savedMaterials=AssetDatabase.LoadAllAssetsAtPath(bundlePath).OfType<Material>().ToArray();materials=new RoaStvorInfrastructureGeometry.Materials{darkConcrete=savedMaterials.Single(m=>m.name.Contains("Dark concrete joints")),metal=savedMaterials.Single(m=>m.name.Contains("Uprava blue steel"))};
                var oldMeshes=new HashSet<Mesh>();foreach(var marker in location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true).Where(m=>own.Contains(m.StableObjectId)).ToArray()){foreach(var filter in marker.GetComponentsInChildren<MeshFilter>(true))if(filter.sharedMesh!=null&&AssetDatabase.GetAssetPath(filter.sharedMesh)==bundlePath)oldMeshes.Add(filter.sharedMesh);Object.DestroyImmediate(marker.gameObject);}if(saveResult)foreach(var mesh in oldMeshes)Object.DestroyImmediate(mesh,true);
                Action<Object> saveMesh=saveResult?Save:(Action<Object>)(asset=>transient.Add(asset));
                foreach(var spec in specs)
                {
                    string id=spec.Value<string>("id");if((spec["nativeModules"] as JArray)?.Count!=1){Retire(id);continue;}var holder=Holder(id,Vector3.zero,0);RoaStvorQuarantineWalls.BuildWall(holder,spec,materials,saveMesh);Finish(holder,Existing(id,"scrapWallSegment"),"wall");rows[id]["nativeWallModule"]=spec["nativeModules"][0].DeepClone();
                }
                foreach(string stale in own.Where(id=>!specs.Any(s=>s.Value<string>("id")==id)))Retire(stale);
                location.RebuildIndex();Physics.SyncTransforms();var measured=RoaStvorQuarantineWalls.Inspect(location,layout);if(ProtectedRows(own.Contains)!=protectedRows||QuarantineProtectedGeometry(own)!=protectedGeometry||MeshHash(ground.sharedMesh)!=terrain)throw new InvalidOperationException("Wall-only repair changed unrelated authored rows, native geometry or saved ground");var afterTop=(JObject)city.DeepClone();afterTop.Remove("objects");if(!JToken.DeepEquals(top,afterTop))throw new InvalidOperationException("Wall repair changed unrelated city contracts");
                if(!saveResult){measured["status"]="MEASURED_READ_ONLY_NOT_PLACEMENT_ACCEPTED";measured["terrainUnchanged"]=true;measured["unrelatedRowsAndGeometryUnchanged"]=true;File.WriteAllText(output,measured.ToString());Debug.Log("[STVOR QUARANTINE WALLS] Read-only native plan measured; scene/data not saved");return;}
                city["objects"]=new JArray(rows.Values.OrderBy(r=>r.Value<string>("id"),StringComparer.Ordinal));File.WriteAllText(dataPath,city.ToString(Formatting.Indented)+"\n");AssetDatabase.SaveAssets();EditorSceneManager.MarkSceneDirty(scene);if(!EditorSceneManager.SaveScene(scene))throw new InvalidOperationException("Native perimeter scene save failed");
                EditorSceneManager.OpenScene(ScenePath);location=Object.FindFirstObjectByType<RoaUnityLocationScene>();RoaStvorQuarantineWalls.Prepare(layout,location.GroundRenderer.GetComponent<MeshFilter>());Physics.SyncTransforms();measured=RoaStvorQuarantineWalls.Inspect(location,layout);if(QuarantineProtectedGeometry(own)!=protectedGeometry||MeshHash(location.GroundRenderer.GetComponent<MeshFilter>().sharedMesh)!=terrain)throw new InvalidOperationException("Saved/reopened wall repair changed unrelated scene geometry");
                RoaStvorInfrastructureEvidence.Write(ScenePath,dataPath,blueprintPath,location);measured["status"]="SAVED_REOPENED_NOT_MOVEMENT_OR_CRITIC_ACCEPTED";measured["terrainUnchanged"]=true;measured["unrelatedRowsAndGeometryUnchanged"]=true;measured["retiredOldWallIds"]=specs.Count(s=>!(s["nativeModules"] as JArray).Any());File.WriteAllText(folder+"/saved.json",measured.ToString());Debug.Log("[STVOR QUARANTINE WALLS] Saved/reopened native perimeter only; gates, corners, native scale, walking export and tower clearances measured");
            }
            catch(Exception error){File.WriteAllText(output,new JObject{{"status","FAIL"},{"error",error.ToString()}}.ToString());Debug.LogException(error);}
            finally{if(!saveResult&&authoredSceneOpened)EditorSceneManager.OpenScene(ScenePath);foreach(var asset in transient)if(asset!=null)Object.DestroyImmediate(asset);}
        }
        static string QuarantineProtectedGeometry(HashSet<string> own)
        {
            var records=new JArray();foreach(var marker in location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true).Where(m=>!own.Contains(m.StableObjectId)).OrderBy(m=>m.StableObjectId,StringComparer.Ordinal))foreach(var t in marker.GetComponentsInChildren<Transform>(true))
            {
                string AssetId(Object asset){if(asset==null)return null;return AssetDatabase.TryGetGUIDAndLocalFileIdentifier(asset,out string guid,out long local)?guid+":"+local:asset.name;}
                var item=new JObject{{"id",marker.StableObjectId},{"node",AnimationUtility.CalculateTransformPath(t,marker.transform)},{"position",V(t.position)},{"rotation",V(t.eulerAngles)},{"scale",V(t.lossyScale)},{"active",t.gameObject.activeSelf}};var filter=t.GetComponent<MeshFilter>();if(filter!=null)item["mesh"]=AssetId(filter.sharedMesh);var renderer=t.GetComponent<Renderer>();if(renderer!=null){item["rendererEnabled"]=renderer.enabled;item["materials"]=new JArray(renderer.sharedMaterials.Select(AssetId));}
                item["colliders"]=new JArray(t.GetComponents<Collider>().Select(c=>{var shape=new JObject{{"type",c.GetType().Name},{"enabled",c.enabled},{"trigger",c.isTrigger}};if(c is BoxCollider box){shape["center"]=V(box.center);shape["size"]=V(box.size);}else if(c is CapsuleCollider capsule){shape["center"]=V(capsule.center);shape["radius"]=capsule.radius;shape["height"]=capsule.height;shape["direction"]=capsule.direction;}else if(c is SphereCollider sphere){shape["center"]=V(sphere.center);shape["radius"]=sphere.radius;}else if(c is MeshCollider mesh){shape["mesh"]=AssetId(mesh.sharedMesh);shape["convex"]=mesh.convex;}return shape;}));records.Add(item);
            }return records.ToString(Formatting.None);
        }
    }
}
#endif
