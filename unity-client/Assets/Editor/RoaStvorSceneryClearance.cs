#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Kromka.Authoring;
using Kromka.EditorTools;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using UnityEditor;
using UnityEngine;
using Object=UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Read-only measurements of every saved city row, including scenery outside the infrastructure baker.</summary>
    public static partial class RoaStvorSceneryClearance
    {
        const string Work="D:/FOnline-work-runtime/stvor-scenery-clearance";
        const string ScenePath="Assets/Scenes/Kromka/Locations/sluiceCity.unity";
        static JObject V(Vector3 p)=>new JObject{{"x",p.x},{"y",p.y},{"z",p.z}};
        static JObject P(Vector3 p)=>new JObject{{"x",p.x},{"z",p.z}};
        static JObject B(Bounds b)=>new JObject{{"min",V(b.min)},{"max",V(b.max)}};
        static string Sha(string path){using var sha=SHA256.Create();return BitConverter.ToString(sha.ComputeHash(File.ReadAllBytes(path))).Replace("-","").ToLowerInvariant();}
        static JArray Hull(IEnumerable<Vector3> points)
        {
            var sorted=points.Select(p=>new Vector2(p.x,p.z)).Distinct().OrderBy(p=>p.x).ThenBy(p=>p.y).ToList();var hull=new List<Vector2>();
            float Cross(Vector2 a,Vector2 b,Vector2 c)=>(b.x-a.x)*(c.y-a.y)-(b.y-a.y)*(c.x-a.x);
            foreach(var p in sorted){while(hull.Count>=2&&Cross(hull[hull.Count-2],hull[hull.Count-1],p)<=0)hull.RemoveAt(hull.Count-1);hull.Add(p);}int lower=hull.Count;
            for(int i=sorted.Count-2;i>=0;i--){var p=sorted[i];while(hull.Count>lower&&Cross(hull[hull.Count-2],hull[hull.Count-1],p)<=0)hull.RemoveAt(hull.Count-1);hull.Add(p);}if(hull.Count>1)hull.RemoveAt(hull.Count-1);
            return new JArray(hull.Select(p=>new JObject{{"x",p.x},{"z",p.y}}));
        }
        static bool Owns(Component part,Transform root)=>part.GetComponentInParent<RoaUnityLocationObject>()?.transform==root||part.GetComponentInParent<KromkaPlacedObjectAuthoring>()?.transform==root;
        static string Relative(Transform transform,Transform root){var path=new List<string>();while(transform!=root&&transform!=null){path.Add(transform.name);transform=transform.parent;}path.Reverse();return string.Join("/",path);}
        static JArray Blocking(GameObject root)
        {
            var result=new JArray();foreach(var shape in KromkaWalkCollision.Shapes(root))
            {
                var polygon=new JArray();if(shape.Round){for(int i=0;i<32;i++){double angle=i*Math.PI/16;polygon.Add(new JObject{{"x",shape.X+Math.Cos(angle)*shape.Radius},{"z",shape.Z+Math.Sin(angle)*shape.Radius}});}}
                else foreach(var corner in new[]{new Vector2(-1,-1),new Vector2(1,-1),new Vector2(1,1),new Vector2(-1,1)}){double x=corner.x*shape.SizeX/2,z=corner.y*shape.SizeZ/2;polygon.Add(new JObject{{"x",shape.X+x*Math.Cos(shape.Yaw)+z*Math.Sin(shape.Yaw)},{"z",shape.Z-x*Math.Sin(shape.Yaw)+z*Math.Cos(shape.Yaw)}});}result.Add(polygon);
            }
            return result;
        }
        [MenuItem("Realm of Ashes/Stvor/Survey scenery clearance (read only)")]
        public static void SurveyMenu()
        {
            Directory.CreateDirectory(Work);try
            {
                if(EditorApplication.isPlayingOrWillChangePlaymode)throw new InvalidOperationException("Scenery survey requires edit mode");var location=Object.FindFirstObjectByType<RoaUnityLocationScene>();
                if(location==null||location.gameObject.scene.path!=ScenePath||location.gameObject.scene.isDirty)throw new InvalidOperationException("Open the clean saved Stvor scene for read-only survey");
                string repository=Path.GetFullPath(Path.Combine(Application.dataPath,"../..")),dataPath=repository+"/data/locations/sluiceCity.json",blueprintPath=repository+"/data/kromka/stvor-infrastructure-layout.json";
                string sceneHash=Sha(ScenePath),dataHash=Sha(dataPath);var city=JObject.Parse(File.ReadAllText(dataPath));var rows=city["objects"].OfType<JObject>().ToArray();
                var markers=location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true).ToDictionary(m=>m.StableObjectId);var entries=location.GetComponentsInChildren<RoaUnityLocationObject>(true).GroupBy(e=>e.ObjectId).ToDictionary(g=>g.Key,g=>g.First());
                var npcs=location.GetComponentsInChildren<KromkaNpcAuthoring>(true).ToDictionary(n=>n.NpcId);var filter=location.GroundRenderer.GetComponent<MeshFilter>();var ground=new RoaMeshSurfaceHeight(filter.sharedMesh);
                float Height(Vector3 p){var q=filter.transform.InverseTransformPoint(p);if(!ground.TryHeight(q.x,q.z,out float h))throw new InvalidOperationException("No native ground under "+p);return filter.transform.TransformPoint(new Vector3(q.x,h,q.z)).y;}
                var measured=new JArray();int active=0;Physics.SyncTransforms();
                foreach(var row in rows)
                {
                    string id=row.Value<string>("id");GameObject root=markers.TryGetValue(id,out var marker)?marker.gameObject:entries.TryGetValue(id,out var entry)?entry.gameObject:npcs.TryGetValue(id,out var npc)?npc.gameObject:null;
                    var record=new JObject{{"id",id},{"row",row.DeepClone()},{"scenePresent",root!=null},{"active",root!=null&&root.activeInHierarchy}};
                    if(root==null||!root.activeInHierarchy){measured.Add(record);continue;}active++;record["position"]=V(root.transform.position);record["rotation"]=V(root.transform.eulerAngles);record["scale"]=V(root.transform.localScale);
                    var rendererParts=new JArray();var allPoints=new List<Vector3>();var walkTriangles=new JArray();var instances=new JArray();
                    foreach(var renderer in root.GetComponentsInChildren<MeshRenderer>(true).Where(r=>r.enabled&&r.gameObject.activeInHierarchy&&Owns(r,root.transform)))
                    {
                        var meshFilter=renderer.GetComponent<MeshFilter>();
                        if(meshFilter==null)
                        {
                            if(renderer.GetComponent<TextMesh>()==null)throw new InvalidOperationException("Renderer lacks mesh or text: "+id+" / "+renderer.name);
                            rendererParts.Add(new JObject{{"path",Relative(renderer.transform,root.transform)},{"textRenderer",true},{"bounds",B(renderer.bounds)},{"scope","Text glyph bounds, not a physical scenery footprint"}});continue;
                        }
                        var mesh=meshFilter.sharedMesh;if(mesh==null)throw new InvalidOperationException("Native renderer has no mesh: "+id);
                        var points=RoaStvorFixtureMountAudit.Read(mesh).vertices.Select(renderer.transform.TransformPoint).ToArray();allPoints.AddRange(points);
                        rendererParts.Add(new JObject{{"path",Relative(renderer.transform,root.transform)},{"footprintXZ",Hull(points)},{"bounds",B(renderer.bounds)},{"vertexCount",points.Length}});
                    }
                    foreach(var floor in root.GetComponentsInChildren<RoaAuthoredWalkFloor>(true).Where(f=>f.gameObject.activeInHierarchy&&Owns(f,root.transform)))
                    {
                        var floorFilter=floor.GetComponent<MeshFilter>();if(floorFilter==null||floorFilter.sharedMesh==null)throw new InvalidOperationException("Authored floor lacks native mesh: "+id);
                        var data=RoaStvorFixtureMountAudit.Read(floorFilter.sharedMesh);var vertices=data.vertices;var triangles=data.indices;
                        for(int i=0;i<triangles.Length;i+=3){var a=floor.transform.TransformPoint(vertices[triangles[i]]);var b=floor.transform.TransformPoint(vertices[triangles[i+1]]);var c=floor.transform.TransformPoint(vertices[triangles[i+2]]);if(Vector3.Cross(b-a,c-a).y>.000001f)walkTriangles.Add(new JArray(P(a),P(b),P(c)));}
                    }
                    foreach(var t in root.GetComponentsInChildren<Transform>(true).Where(t=>PrefabUtility.IsAnyPrefabInstanceRoot(t.gameObject)))
                    {
                        var asset=PrefabUtility.GetCorrespondingObjectFromSource(t.gameObject);if(asset!=null)instances.Add(new JObject{{"path",AssetDatabase.GetAssetPath(asset)},{"nativeScale",V(asset.transform.localScale)},{"actualScale",V(t.localScale)},{"actualWorldScale",V(t.lossyScale)},{"parentWorldScale",V(t.parent==null?Vector3.one:t.parent.lossyScale)}});
                    }
                    var physics=new JArray();foreach(var collider in root.GetComponentsInChildren<Collider>(true).Where(c=>c.enabled&&!c.isTrigger&&c.gameObject.activeInHierarchy&&Owns(c,root.transform)))physics.Add(new JObject{{"path",Relative(collider.transform,root.transform)},{"type",collider.GetType().Name},{"bounds",B(collider.bounds)}});
                    record["renderers"]=rendererParts;record["footprintXZ"]=Hull(allPoints);record["solidFootprintsXZ"]=Blocking(root);record["colliderBounds"]=physics;record["walkTrianglesXZ"]=walkTriangles;record["nativeInstances"]=instances;
                    var footing=new JArray();foreach(var point in new[]{root.transform.position}.Concat(allPoints.Count==0?Enumerable.Empty<Vector3>():Hull(allPoints).OfType<JObject>().Select(p=>new Vector3(p.Value<float>("x"),root.transform.position.y,p.Value<float>("z")))))footing.Add(new JObject{{"x",point.x},{"z",point.z},{"groundY",Height(point)}});record["savedGroundSamples"]=footing;measured.Add(record);
                }
                if(location.gameObject.scene.isDirty||sceneHash!=Sha(ScenePath)||dataHash!=Sha(dataPath))throw new InvalidOperationException("Read-only survey unexpectedly changed the saved project");
                var report=new JObject{{"status","MEASURED_READ_ONLY_NOT_ACCEPTED"},{"sceneSHA256",sceneHash},{"locationSHA256",dataHash},{"blueprintSHA256",Sha(blueprintPath)},{"rowsMeasured",rows.Length},{"activeNativeRoots",active},{"objects",measured}};
                File.WriteAllText(Work+"/native-all-city.json",report.ToString());Debug.Log("[STVOR SCENERY] Read-only native survey complete: "+rows.Length+" rows, "+active+" active roots");
            }
            catch(Exception error){File.WriteAllText(Work+"/survey-error.json",new JObject{{"status","FAIL"},{"error",error.ToString()}}.ToString());Debug.LogException(error);}
        }
    }
}
#endif
