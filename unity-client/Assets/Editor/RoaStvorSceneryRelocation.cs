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
    public static partial class RoaStvorSceneryClearance
    {
        const string FootingName="Saved scenery soil-contact footing";
        const string FootingFolder="Assets/Art/Kromka/StvorSceneryFootings";
        static readonly (string id,float x,float z,bool indoors)[] Moves={
            ("plaza_well",-12,55,false),("records",-7,44,false),("stvor_townhall_bench",-21.5f,38.5f,true)};
        static float Cross(Vector2 a,Vector2 b,Vector2 c)=>(b.x-a.x)*(c.y-a.y)-(b.y-a.y)*(c.x-a.x);
        static Vector2[] Polygon(JArray values)=>values.OfType<JObject>().Select(p=>new Vector2(p.Value<float>("x"),p.Value<float>("z"))).ToArray();
        static Rect Extent(IReadOnlyList<Vector2> p)=>Rect.MinMaxRect(p.Min(v=>v.x),p.Min(v=>v.y),p.Max(v=>v.x),p.Max(v=>v.y));
        static Vector2[] Rectangle(Rect r)=>new[]{new Vector2(r.xMin,r.yMin),new Vector2(r.xMax,r.yMin),new Vector2(r.xMax,r.yMax),new Vector2(r.xMin,r.yMax)};
        static float EdgeDistance(Vector2 p,Vector2 a,Vector2 b){var d=b-a;return (p-(a+d*Mathf.Clamp01(Vector2.Dot(p-a,d)/Mathf.Max(d.sqrMagnitude,1e-12f)))).magnitude;}
        static bool Contains(IReadOnlyList<Vector2> polygon,Vector2 p)
        {
            bool positive=false,negative=false;for(int i=0;i<polygon.Count;i++){float d=Cross(polygon[i],polygon[(i+1)%polygon.Count],p);positive|=d>1e-6f;negative|=d< -1e-6f;}return !(positive&&negative);
        }
        static float Separation(IReadOnlyList<Vector2> a,IReadOnlyList<Vector2> b)
        {
            if(a.Count<3||b.Count<3)return float.PositiveInfinity;if(Contains(a,b[0])||Contains(b,a[0]))return 0;float minimum=float.PositiveInfinity;
            for(int i=0;i<a.Count;i++)for(int j=0;j<b.Count;j++)
            {
                var p=a[i];var q=a[(i+1)%a.Count];var r=b[j];var s=b[(j+1)%b.Count];
                float c1=Cross(p,q,r),c2=Cross(p,q,s),c3=Cross(r,s,p),c4=Cross(r,s,q);
                if(c1*c2< -1e-10f&&c3*c4< -1e-10f)return 0;
                minimum=Mathf.Min(minimum,EdgeDistance(p,r,s),EdgeDistance(q,r,s),EdgeDistance(r,p,q),EdgeDistance(s,p,q));
            }
            return minimum;
        }
        static List<Vector3> BodyPoints(GameObject root,bool includeFooting=false)=>root.GetComponentsInChildren<MeshRenderer>(true).Where(r=>r.enabled&&r.gameObject.activeInHierarchy&&(includeFooting||r.transform.name!=FootingName)).SelectMany(r=>
        {
            var f=r.GetComponent<MeshFilter>();return f==null?Enumerable.Empty<Vector3>():RoaStvorFixtureMountAudit.Read(f.sharedMesh).vertices.Select(r.transform.TransformPoint);
        }).ToList();
        static KromkaPlacedObjectAuthoring Marker(RoaUnityLocationScene location,string id)=>location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true).Single(m=>m.StableObjectId==id);
        static string ProtectedNative(RoaUnityLocationScene location,HashSet<string> owned)
        {
            var all=new JArray();foreach(var entry in location.GetComponentsInChildren<RoaUnityLocationObject>(true).OrderBy(e=>e.ObjectId,StringComparer.Ordinal).Where(e=>!owned.Contains(e.ObjectId)))
            {
                var parts=new JArray();foreach(var t in entry.GetComponentsInChildren<Transform>(true))
                {
                    var part=new JObject{{"path",Relative(t,entry.transform)},{"active",t.gameObject.activeSelf},{"position",V(t.localPosition)},{"rotation",new JArray(t.localRotation.x,t.localRotation.y,t.localRotation.z,t.localRotation.w)},{"scale",V(t.localScale)}};
                    var renderer=t.GetComponent<Renderer>();if(renderer!=null)part["renderer"]=new JObject{{"enabled",renderer.enabled},{"bounds",B(renderer.bounds)},{"materials",new JArray(renderer.sharedMaterials.Select(m=>m==null?null:AssetDatabase.GetAssetPath(m)+"#"+m.name))}};
                    var filter=t.GetComponent<MeshFilter>();if(filter!=null&&filter.sharedMesh!=null)part["mesh"]=AssetDatabase.GetAssetPath(filter.sharedMesh)+"#"+filter.sharedMesh.name;
                    part["colliders"]=new JArray(t.GetComponents<Collider>().Select(c=>new JObject{{"type",c.GetType().Name},{"enabled",c.enabled},{"trigger",c.isTrigger},{"bounds",B(c.bounds)}}));parts.Add(part);
                }
                all.Add(new JObject{{"id",entry.ObjectId},{"parts",parts}});
            }
            return all.ToString(Formatting.None);
        }
        static string MeshDigest(Mesh mesh)
        {
            using var stream=new MemoryStream();using var writer=new BinaryWriter(stream);var data=RoaStvorFixtureMountAudit.Read(mesh);foreach(var p in data.vertices){writer.Write(p.x);writer.Write(p.y);writer.Write(p.z);}foreach(int i in data.indices)writer.Write(i);
            using var sha=SHA256.Create();return Convert.ToBase64String(sha.ComputeHash(stream.ToArray()));
        }
        static JObject ProtectedCity(JObject city,HashSet<string> owned){var copy=(JObject)city.DeepClone();copy["objects"]=new JArray(city["objects"].OfType<JObject>().Where(r=>!owned.Contains(r.Value<string>("id"))).OrderBy(r=>r.Value<string>("id"),StringComparer.Ordinal).Select(r=>r.DeepClone()));return copy;}
        static JObject FitFooting(GameObject root,RoaStvorConformingPavement soil)
        {
            var old=root.transform.Find(FootingName);if(old!=null)Object.DestroyImmediate(old.gameObject);
            var body=BodyPoints(root);var outline=Polygon(Hull(body));var clipped=new List<(Vector3 a,Vector3 b,Vector3 c)>();float minimum=float.PositiveInfinity,maximum=float.NegativeInfinity;
            soil.Clip(outline,0,(a,b,c)=>{clipped.Add((a,b,c));minimum=Mathf.Min(minimum,a.y,b.y,c.y);maximum=Mathf.Max(maximum,a.y,b.y,c.y);});
            if(clipped.Count==0||!float.IsFinite(maximum)||maximum-minimum>.65f)throw new InvalidOperationException("Scenery needs a different engineered foundation: "+root.name);
            float top=maximum+.02f;root.transform.position+=Vector3.up*(top-body.Min(p=>p.y));
            var vertices=new List<Vector3>();var indices=new List<int>();
            void Triangle(Vector3 a,Vector3 b,Vector3 c){int n=vertices.Count;vertices.Add(root.transform.InverseTransformPoint(a));vertices.Add(root.transform.InverseTransformPoint(b));vertices.Add(root.transform.InverseTransformPoint(c));indices.Add(n);indices.Add(n+1);indices.Add(n+2);}
            foreach(var prism in clipped)
            {
                var a=prism.a;var b=prism.b;var c=prism.c;if(Vector3.Cross(b-a,c-a).y<0){var swap=b;b=c;c=swap;}
                var low=new[]{a-Vector3.up*.08f,b-Vector3.up*.08f,c-Vector3.up*.08f};var high=new[]{new Vector3(a.x,top,a.z),new Vector3(b.x,top,b.z),new Vector3(c.x,top,c.z)};
                Triangle(high[0],high[1],high[2]);Triangle(low[2],low[1],low[0]);
                for(int i=0;i<3;i++){int j=(i+1)%3;Triangle(low[i],low[j],high[j]);Triangle(low[i],high[j],high[i]);}
            }
            if(!AssetDatabase.IsValidFolder(FootingFolder))AssetDatabase.CreateFolder("Assets/Art/Kromka","StvorSceneryFootings");
            string assetPath=FootingFolder+"/"+root.name+".asset";var mesh=AssetDatabase.LoadAssetAtPath<Mesh>(assetPath);
            if(mesh==null){mesh=new Mesh{name=root.name+"_soil_contact"};AssetDatabase.CreateAsset(mesh,assetPath);}else{mesh.Clear();RoaStvorFixtureMountAudit.cache.Remove(mesh);}
            mesh.indexFormat=UnityEngine.Rendering.IndexFormat.UInt32;mesh.SetVertices(vertices);mesh.SetTriangles(indices,0);mesh.RecalculateNormals();mesh.RecalculateBounds();EditorUtility.SetDirty(mesh);
            var footing=new GameObject(FootingName);footing.transform.SetParent(root.transform,false);footing.AddComponent<MeshFilter>().sharedMesh=mesh;
            footing.AddComponent<MeshRenderer>().sharedMaterial=AssetDatabase.LoadAssetAtPath<Material>("Assets/Resources/RealmOfAshes/StvorFormworkConcreteCrest.mat")??throw new InvalidOperationException("Missing authored concrete footing material");
            return new JObject{{"type","terrain-fitted-filled-pedestal"},{"soilMinimumY",minimum},{"soilMaximumY",maximum},{"topY",top},{"groundEmbed",.08},{"nativeBaseContactTolerance",.002},{"clippedSavedGroundTriangles",clipped.Count},{"newBlockingColliders",0},{"mesh",assetPath}};
        }
        static JObject VerifySavedSupport(RoaUnityLocationScene location,string id)
        {
            var root=Marker(location,id).gameObject;float nativeBottom=BodyPoints(root).Min(p=>p.y);var footing=root.transform.Find(FootingName);
            if(footing==null){if(id!="stvor_townhall_bench"||Mathf.Abs(nativeBottom-.75f)>.002f)throw new InvalidOperationException("Scenery does not contact its existing civic floor: "+id);return new JObject{{"type","existing-civic-floor"},{"actualNativeBaseY",nativeBottom},{"floorY",.75},{"contactError",Mathf.Abs(nativeBottom-.75f)}};}
            if(footing.GetComponentsInChildren<Collider>(true).Length!=0)throw new InvalidOperationException("Scenery footing added a gameplay barrier");
            var filter=footing.GetComponent<MeshFilter>();var points=RoaStvorFixtureMountAudit.Read(filter.sharedMesh).vertices.Select(footing.TransformPoint).ToArray();float top=points.Max(p=>p.y);
            if(Mathf.Abs(top-nativeBottom)>.002f)throw new InvalidOperationException("Saved native body floats above its real pedestal: "+id);
            var groundFilter=location.GroundRenderer.GetComponent<MeshFilter>();var soil=new RoaMeshSurfaceHeight(groundFilter.sharedMesh);int embedded=0;float minEmbed=float.PositiveInfinity,maxEmbed=float.NegativeInfinity,minTopClearance=float.PositiveInfinity;
            foreach(var point in points)
            {
                var q=groundFilter.transform.InverseTransformPoint(point);if(!soil.TryHeight(q.x,q.z,out float h))throw new InvalidOperationException("Saved pedestal has no native soil below it: "+id);
                float actual=groundFilter.transform.TransformPoint(new Vector3(q.x,h,q.z)).y;
                if(point.y<top-.05f){float embed=actual-point.y;minEmbed=Mathf.Min(minEmbed,embed);maxEmbed=Mathf.Max(maxEmbed,embed);embedded++;if(Mathf.Abs(embed-.08f)>.002f)throw new InvalidOperationException("Pedestal bottom does not fit real native soil: "+id);}
                else{minTopClearance=Mathf.Min(minTopClearance,point.y-actual);if(point.y-actual<.018f)throw new InvalidOperationException("Saved pedestal top is below the native soil: "+id);}
            }
            if(embedded==0)throw new InvalidOperationException("Saved pedestal has no native soil-bearing vertices: "+id);
            return new JObject{{"type","saved-native-terrain-fitted-pedestal"},{"actualNativeBaseY",nativeBottom},{"actualPedestalTopY",top},{"contactError",Mathf.Abs(top-nativeBottom)},{"actualBottomVertexSamples",embedded},{"minimumGroundEmbed",minEmbed},{"maximumGroundEmbed",maxEmbed},{"minimumTopClearanceAboveSoil",minTopClearance},{"blockingColliders",0},{"mesh",AssetDatabase.GetAssetPath(filter.sharedMesh)}};
        }
        static JObject VerifyClearance(RoaUnityLocationScene location,JObject blueprint,IEnumerable<string> ids)
        {
            var surface=location.GroundRenderer;string path=AssetDatabase.GetAssetPath(surface.sharedMaterial.GetTexture("_SurfaceMask"));var texture=new Texture2D(2,2,TextureFormat.RGBA32,false,true);var road=new List<Vector2[]>();float roadMargin;
            try{if(!texture.LoadImage(File.ReadAllBytes(path),false)||texture.width!=texture.height)throw new InvalidOperationException("Bad saved road material mask");int size=texture.width;float pixel=160f/(size-1);roadMargin=.25f+pixel/2;var pixels=texture.GetPixels32();for(int z=0;z<size;z++)for(int x=0;x<size;x++)if(pixels[z*size+x].r>1)road.Add(Rectangle(Rect.MinMaxRect(Mathf.Max(-80,(x-.5f)*pixel-80),Mathf.Max(-80,(z-.5f)*pixel-80),Mathf.Min(80,(x+.5f)*pixel-80),Mathf.Min(80,(z+.5f)*pixel-80))));}finally{Object.DestroyImmediate(texture);}
            var floors=new List<Vector2[]>();foreach(var marker in location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true).Where(m=>m.gameObject.activeInHierarchy&&(m.StableObjectId.Contains("_walk_")||m.StableObjectId.Contains("_apron_"))))foreach(var floor in marker.GetComponentsInChildren<RoaAuthoredWalkFloor>(true))
            {
                var filter=floor.GetComponent<MeshFilter>();if(filter==null||filter.sharedMesh==null)throw new InvalidOperationException("Saved pavement floor missing");var data=RoaStvorFixtureMountAudit.Read(filter.sharedMesh);for(int i=0;i<data.indices.Length;i+=3){var p=Enumerable.Range(0,3).Select(j=>floor.transform.TransformPoint(data.vertices[data.indices[i+j]])).ToArray();if(Vector3.Cross(p[1]-p[0],p[2]-p[0]).y>1e-6f)floors.Add(p.Select(v=>new Vector2(v.x,v.z)).ToArray());}
            }
            var results=new JArray();foreach(string id in ids)
            {
                var root=Marker(location,id).gameObject;var points=BodyPoints(root,true);var outline=Polygon(Hull(points));var regions=new List<Vector2[]>{outline};regions.AddRange(Blocking(root).OfType<JArray>().Select(Polygon));
                float roadDistance=float.PositiveInfinity,walkDistance=float.PositiveInfinity;
                foreach(var polygon in regions)
                {
                    Rect bounds=Extent(polygon);foreach(var cell in road){var other=Extent(cell);if(other.xMax<bounds.xMin-roadMargin||other.xMin>bounds.xMax+roadMargin||other.yMax<bounds.yMin-roadMargin||other.yMin>bounds.yMax+roadMargin)continue;float distance=Separation(polygon,cell);roadDistance=Mathf.Min(roadDistance,distance);if(distance<roadMargin-1e-4f)throw new InvalidOperationException("Scenery enters saved road mask/clearance: "+id);}
                    foreach(var triangle in floors){var other=Extent(triangle);if(other.xMax<bounds.xMin-.25f||other.xMin>bounds.xMax+.25f||other.yMax<bounds.yMin-.25f||other.yMin>bounds.yMax+.25f)continue;float distance=Separation(polygon,triangle);walkDistance=Mathf.Min(walkDistance,distance);if(distance<.25f-1e-4f)throw new InvalidOperationException("Scenery enters actual saved pavement/clearance: "+id);}
                    foreach(var plot in blueprint["protected"]["plots"].OfType<JObject>()){float x=plot["center"].Value<float>("x"),z=plot["center"].Value<float>("z"),hx=plot.Value<float>("halfX"),hz=plot.Value<float>("halfZ");if(Separation(polygon,Rectangle(Rect.MinMaxRect(x-hx,z-hz,x+hx,z+hz)))<.01f)throw new InvalidOperationException("Scenery enters protected parcel: "+id);}
                    foreach(var gate in blueprint["gates"].OfType<JObject>()){var r=gate["corridor"];if(Separation(polygon,Rectangle(Rect.MinMaxRect(r.Value<float>("minX"),r.Value<float>("minZ"),r.Value<float>("maxX"),r.Value<float>("maxZ"))))<.01f)throw new InvalidOperationException("Scenery enters gate corridor: "+id);}
                }
                results.Add(new JObject{{"id",id},{"actualWholeGeometryHullIncludingFooting",Hull(points)},{"actualBlockingPolygons",Blocking(root)},{"actualRoadMaskClearanceAtLeast",roadMargin},{"actualPavementClearanceAtLeast",.25},{"nativePosition",V(root.transform.position)},{"nativeScale",V(root.transform.localScale)}});
            }
            return new JObject{{"mask",path},{"maskSHA256",Sha(path)},{"floorTriangleCount",floors.Count},{"objects",results}};
        }
        [MenuItem("Realm of Ashes/Stvor/Relocate scenery off roads and pavements")]
        public static void RelocateMenu()
        {
            Directory.CreateDirectory(Work);try
            {
                if(EditorApplication.isPlayingOrWillChangePlaymode)throw new InvalidOperationException("Exit Play before scenery relocation");for(int i=0;i<UnityEngine.SceneManagement.SceneManager.sceneCount;i++)if(UnityEngine.SceneManagement.SceneManager.GetSceneAt(i).isDirty)throw new InvalidOperationException("Save open scenes first");
                string repository=Path.GetFullPath(Path.Combine(Application.dataPath,"../..")),dataPath=repository+"/data/locations/sluiceCity.json",layoutPath=repository+"/data/kromka/stvor-civic-layout.json",blueprintPath=repository+"/data/kromka/stvor-infrastructure-layout.json";
                var city=JObject.Parse(File.ReadAllText(dataPath));var layout=JObject.Parse(File.ReadAllText(layoutPath));var blueprint=JObject.Parse(File.ReadAllText(blueprintPath));var owned=new HashSet<string>(Moves.Select(m=>m.id));var protectedCity=ProtectedCity(city,owned);
                var scene=EditorSceneManager.OpenScene(ScenePath);var location=Object.FindFirstObjectByType<RoaUnityLocationScene>();var ground=location.GroundRenderer.GetComponent<MeshFilter>();string terrain=MeshDigest(ground.sharedMesh),nativeOthers=ProtectedNative(location,owned);var soil=new RoaStvorConformingPavement(ground.sharedMesh,ground.transform);var proofs=new JArray();
                string backup=Work+"/before-"+DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff");Directory.CreateDirectory(backup);File.Copy(ScenePath,backup+"/sluiceCity.unity");File.Copy(dataPath,backup+"/sluiceCity.json");File.Copy(layoutPath,backup+"/stvor-civic-layout.json");
                foreach(var move in Moves)
                {
                    var row=city["objects"].OfType<JObject>().Single(r=>r.Value<string>("id")==move.id);if(row["entity"]!=null||row["interactive"]!=null)throw new InvalidOperationException("Unexpected interactive scenery: "+move.id);
                    var marker=Marker(location,move.id);var root=marker.gameObject;var rotation=root.transform.rotation;var scale=root.transform.localScale;var childTrs=root.GetComponentsInChildren<Transform>(true).Where(t=>t!=root.transform&&t.name!=FootingName).Select(t=>(t,t.localPosition,t.localRotation,t.localScale)).ToArray();
                    var position=root.transform.position;position.x=move.x;position.z=move.z;if(move.indoors)position.y=.75f;root.transform.position=position;
                    JObject support=move.indoors?new JObject{{"type","existing-civic-floor"},{"floorY",.75}}:FitFooting(root,soil);
                    if(root.transform.rotation!=rotation||root.transform.localScale!=scale||childTrs.Any(t=>t.t.localPosition!=t.localPosition||t.t.localRotation!=t.localRotation||t.t.localScale!=t.localScale))throw new InvalidOperationException("Scenery relocation changed the native assembly TRS: "+move.id);
                    var placement=root.GetComponent<RoaTerrainPlacement>()??root.AddComponent<RoaTerrainPlacement>();placement.GroundOffset=root.transform.position.y;
                    row["position"]=new JObject{{"x",Math.Round(root.transform.position.x,6)},{"y",Math.Round(root.transform.position.y,6)},{"z",Math.Round(root.transform.position.z,6)}};row["surfaceSourcePosition"]=new JObject{{"x",move.x},{"y",0},{"z",move.z}};
                    foreach(var property in KromkaWorldSceneExporter.ExportedCollision(marker,row).Properties())row[property.Name]=property.Value.DeepClone();row["scenerySupport"]=support.DeepClone();
                    if(move.indoors){var prop=layout["props"].OfType<JObject>().Single(r=>r.Value<string>("id")==move.id);prop["x"]=move.x;prop["z"]=move.z;}
                    else{var spec=layout["move"].OfType<JObject>().SingleOrDefault(r=>r.Value<string>("id")==move.id);if(spec==null){spec=new JObject{{"id",move.id}};((JArray)layout["move"]).Add(spec);}spec["x"]=move.x;spec["z"]=move.z;spec["yaw"]=root.transform.eulerAngles.y;spec["floor"]=root.transform.position.y;}
                    proofs.Add(new JObject{{"id",move.id},{"position",V(root.transform.position)},{"rotationPreserved",true},{"scalePreserved",true},{"assemblyLocalTrsPreserved",true},{"support",support}});
                }
                Physics.SyncTransforms();location.RebuildIndex();VerifyClearance(location,blueprint,owned);
                if(!JToken.DeepEquals(protectedCity,ProtectedCity(city,owned))||terrain!=MeshDigest(ground.sharedMesh)||nativeOthers!=ProtectedNative(location,owned))throw new InvalidOperationException("Scenery relocation modified unrelated city rows/native objects or terrain");
                File.WriteAllText(dataPath,city.ToString(Formatting.Indented)+"\n");File.WriteAllText(layoutPath,layout.ToString(Formatting.Indented)+"\n");AssetDatabase.SaveAssets();EditorSceneManager.MarkSceneDirty(scene);if(!EditorSceneManager.SaveScene(scene))throw new InvalidOperationException("Cannot save relocated scenery");
                EditorSceneManager.OpenScene(ScenePath);location=Object.FindFirstObjectByType<RoaUnityLocationScene>();if(terrain!=MeshDigest(location.GroundRenderer.GetComponent<MeshFilter>().sharedMesh)||nativeOthers!=ProtectedNative(location,owned))throw new InvalidOperationException("Saved relocation changed unrelated native scene content");
                var saved=VerifyClearance(location,blueprint,owned);foreach(var proof in proofs.OfType<JObject>())proof["actualSavedSupport"]=VerifySavedSupport(location,proof.Value<string>("id"));saved["status"]="SAVED_GEOMETRY_MOVEMENT_AND_CRITIC_PENDING";saved["placements"]=proofs;saved["terrainUnchanged"]=true;saved["unrelatedRowsAndNativeObjectsUnchanged"]=true;saved["sceneSHA256"]=Sha(ScenePath);saved["locationSHA256"]=Sha(dataPath);File.WriteAllText(Work+"/saved.json",saved.ToString());
                RoaStvorInfrastructureEvidence.Write(ScenePath,dataPath,blueprintPath,location);SurveyMenu();Debug.Log("[STVOR SCENERY] Saved/reopened three moved props; actual road/pavement clearance passed; movement and critic remain");
            }
            catch(Exception error){File.WriteAllText(Work+"/relocation-error.json",new JObject{{"status","FAIL"},{"error",error.ToString()}}.ToString());Debug.LogException(error);}
        }
    }
}
#endif
