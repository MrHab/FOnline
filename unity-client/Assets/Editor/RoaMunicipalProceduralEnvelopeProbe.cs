#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Kromka;
using Kromka.Authoring;
using Kromka.EditorTools;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object=UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    // Saved-source geometry envelope only. Not a body, bearing or motion proof.
    public static class RoaMunicipalProceduralEnvelopeProbe
    {
        static void Need(bool v,string message){if(!v)throw new InvalidOperationException("Municipal procedural envelope HOLD: "+message);}
        static string SHA(string f){using(var s=SHA256.Create())return BitConverter.ToString(s.ComputeHash(File.ReadAllBytes(f))).Replace("-","").ToLowerInvariant();}
        static JObject V(Vector3 p)=>new JObject{{"x",p.x},{"y",p.y},{"z",p.z}};
        static Vector3 Vec(JToken v,Vector3 fallback)=>v==null||v.Type==JTokenType.Null?fallback:new Vector3(v.Value<float>("x"),v.Value<float>("y"),v.Value<float>("z"));
        static string Key(Transform t,Transform root){var keys=new List<string>();while(t!=root){Need(t!=null,"part leaves selected marker");keys.Add(t.name+"#"+t.GetSiblingIndex());t=t.parent;}keys.Reverse();return string.Join("/",keys);}
        static Dictionary<string,string> Bind(JObject request)
        {
            Need(request["bindings"] is JArray,"missing parent bindings");
            var bound=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            foreach(JObject row in (JArray)request["bindings"])
            {
                string file=Path.GetFullPath(row.Value<string>("file"));
                string sha=row.Value<string>("sha256");
                Need(bound.TryAdd(file,sha)&&File.Exists(file)&&SHA(file)==sha,"duplicate/unbound/changed file "+file);
            }
            return bound;
        }
        static void BoundFile(Dictionary<string,string> bound,string file,string sha)
        {
            file=Path.GetFullPath(file);
            Need(bound.TryGetValue(file,out var expected)&&expected==sha&&File.Exists(file)&&SHA(file)==sha,
                "unbound/changed file "+file);
        }
        static string Ref(Dictionary<string,string> bound,JObject reference){Need(reference!=null,"missing explicit source reference");string f=Path.GetFullPath(reference.Value<string>("file"));BoundFile(bound,f,reference.Value<string>("sha256"));return f;}
        static void SourceFrame(Transform t,JObject row){Vector3 p=Vec(row["surfaceSourcePosition"]??row["position"],Vector3.zero),r=Vec(row["rotation"],Vector3.zero),s=Vec(row["scale"],Vector3.one);Need(t.position.x.Equals(p.x)&&t.position.y.Equals(p.y)&&t.position.z.Equals(p.z)&&Quaternion.Angle(t.rotation,Quaternion.Euler(r*Mathf.Rad2Deg))<.001f&&(t.lossyScale-s).sqrMagnitude<1e-9f,"canonical root TRS differs "+row.Value<string>("id"));}
        static void Finite(Vector3 v){Need(!float.IsNaN(v.x)&&!float.IsInfinity(v.x)&&!float.IsNaN(v.y)&&!float.IsInfinity(v.y)&&!float.IsNaN(v.z)&&!float.IsInfinity(v.z),"nonfinite actual geometry");}
        static void Points(Bounds b,Action<Vector3> add){for(int x=0;x<2;x++)for(int y=0;y<2;y++)for(int z=0;z<2;z++)add(new Vector3(x==0?b.min.x:b.max.x,y==0?b.min.y:b.max.y,z==0?b.min.z:b.max.z));}
        static JArray Dependencies(Dictionary<string,string> bound,string asset){var rows=new JArray();if(string.IsNullOrEmpty(asset))return rows;foreach(string a in AssetDatabase.GetDependencies(asset,true).OrderBy(s=>s,StringComparer.Ordinal)){if(a.StartsWith("Resources/unity_builtin_extra",StringComparison.Ordinal)||a.StartsWith("Library/unity default resources",StringComparison.Ordinal)){rows.Add(new JObject{{"asset",a},{"builtinUnityVersion",Application.unityVersion}});continue;}string f;if(a.StartsWith("Packages/",StringComparison.Ordinal)){var p=UnityEditor.PackageManager.PackageInfo.FindForAssetPath(a);Need(p!=null,"unresolved native package");f=Path.Combine(p.resolvedPath,a.Substring(("Packages/"+p.name+"/").Length));}else f=Path.GetFullPath(a);BoundFile(bound,f,SHA(f));if(File.Exists(f+".meta"))BoundFile(bound,f+".meta",SHA(f+".meta"));rows.Add(new JObject{{"asset",a},{"file",f},{"sha256",SHA(f)},{"metaSHA256",File.Exists(f+".meta")?SHA(f+".meta"):null}});}return rows;}
        static Vector3[] Positions(Mesh mesh)=>RoaDryRoadNativePhysicalCapture.NativePositionsForSemanticFixture(mesh);
        public static JObject Capture(JObject request)
        {
            var property=request.Property("proceduralEnvelopes",StringComparison.Ordinal);if(property==null)return null;
            var config=property.Value as JObject;Need(config!=null&&config.Value<string>("schema")=="roa.municipalProceduralEnvelopeRequest.v1","invalid optional request");var bound=Bind(request);
            string inventoryFile=Ref(bound,config["inventory"] as JObject);var inventory=JObject.Parse(File.ReadAllText(inventoryFile));Need(inventory.Value<string>("schema")=="roa.ordinaryNativeSourceInventory.v1","unknown canonical inventory");
            var expected=((JArray)inventory["owners"]).OfType<JObject>().Where(o=>((JArray)o["objects"]).OfType<JObject>().Any(r=>r.Value<string>("kind")=="custom-producer-no-model")).ToArray();Need(expected.Length==3&&expected.Sum(o=>((JArray)o["objects"]).OfType<JObject>().Count(r=>r.Value<string>("kind")=="custom-producer-no-model"))==83,"exact 83 canonical producer inventory required");
            Need(config.Properties().Select(p=>p.Name).OrderBy(s=>s,StringComparer.Ordinal).SequenceEqual(new[]{"inventory","owners","schema"}),"unknown/missing optional envelope request keys");var owners=(config["owners"] as JArray)?.OfType<JObject>().ToArray();Need(owners!=null&&owners.Length==3&&owners.Select(o=>o.Value<string>("zoneId")).Distinct(StringComparer.Ordinal).Count()==3,"exact three owners required");var results=new JArray();int total=0;
            foreach(var owner in owners)
            {
                string zone=owner.Value<string>("zoneId"),locationId=owner.Value<string>("locationId");var old=expected.Single(o=>o.Value<string>("zoneId")==zone&&o.Value<string>("locationId")==locationId);Need(JToken.DeepEquals(owner["source"],old["source"])&&JToken.DeepEquals(owner["scene"],old["scene"]),"canonical inventory source/scene reference differs");string source=Ref(bound,owner["source"] as JObject),scene=Ref(bound,owner["scene"] as JObject);Need(string.Equals(Path.GetFullPath(scene),Path.GetFullPath(KromkaLocationSceneCatalog.ScenePath(locationId)),StringComparison.OrdinalIgnoreCase),"wrong saved scene");var ids=((JArray)old["objects"]).OfType<JObject>().Where(r=>r.Value<string>("kind")=="custom-producer-no-model").Select(r=>r.Value<string>("id")).OrderBy(s=>s,StringComparer.Ordinal).ToArray();Need((owner["objectIds"] as JArray)?.Values<string>().OrderBy(s=>s,StringComparer.Ordinal).SequenceEqual(ids)==true,"incomplete or extra procedural ID selection");var definition=JObject.Parse(File.ReadAllText(source));EditorSceneManager.OpenScene(scene);var location=Object.FindFirstObjectByType<RoaUnityLocationScene>();Need(location!=null&&location.LocationId==locationId,"wrong actual saved owner");RoaSectorSurface.RestoreSource(location.GroundRenderer);RoaCanonicalSourceTransforms.Apply(location,definition);var markers=location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true).Where(m=>m.transform.parent?.GetComponentInParent<KromkaPlacedObjectAuthoring>()==null).ToArray();var rows=new JArray();
                foreach(string id in ids)
                {
                    var row=((JArray)definition["objects"]).OfType<JObject>().Single(r=>r.Value<string>("id")==id);Need(string.IsNullOrEmpty(row.Value<string>("model"))&&row["entity"]==null&&row.Value<bool?>("nativeSupport")!=true&&row.Value<string>("role")!="roof","not an ordinary no-model source");var marker=markers.Single(m=>m.StableObjectId==id);Need(string.IsNullOrEmpty(marker.ServerArchetypeId),"procedural marker has unexpected mapped identity");SourceFrame(marker.transform,row);Bounds box=default;bool initialized=false;Action<Vector3> add=v=>{Finite(v);if(!initialized){box=new Bounds(v,Vector3.zero);initialized=true;}else box.Encapsulate(v);};var parts=new JArray();bool dynamic=false;int vertexCount=0;
                    foreach(var filter in marker.GetComponentsInChildren<MeshFilter>(true)){Need(filter.sharedMesh!=null,"MeshFilter has no geometry");var mesh=filter.sharedMesh;var vertices=Positions(mesh);Need(vertices.Length>0,"empty actual procedural mesh");foreach(var v in vertices)add(filter.transform.TransformPoint(v));vertexCount+=vertices.Length;parts.Add(new JObject{{"kind","MeshFilter"},{"key",Key(filter.transform,marker.transform)},{"enabled",filter.GetComponent<Renderer>()?.enabled??false},{"activeInHierarchy",filter.gameObject.activeInHierarchy},{"vertices",vertices.Length},{"dependencies",Dependencies(bound,AssetDatabase.GetAssetPath(mesh))}});}
                    foreach(var skin in marker.GetComponentsInChildren<SkinnedMeshRenderer>(true)){Need(skin.sharedMesh!=null,"missing skinned source mesh");var baked=new Mesh();try{skin.BakeMesh(baked);var vertices=Positions(baked);Need(vertices.Length>0,"empty actual skin");foreach(var v in vertices)add(skin.transform.TransformPoint(v));vertexCount+=vertices.Length;}finally{Object.DestroyImmediate(baked);}Points(skin.bounds,add);dynamic=true;parts.Add(new JObject{{"kind","SkinnedMeshRenderer"},{"key",Key(skin.transform,marker.transform)},{"enabled",skin.enabled},{"activeInHierarchy",skin.gameObject.activeInHierarchy},{"futureDeformationEnvelopeUnproven",true},{"dependencies",Dependencies(bound,AssetDatabase.GetAssetPath(skin.sharedMesh))}});}
                    foreach(var renderer in marker.GetComponentsInChildren<Renderer>(true)){if(renderer is MeshRenderer){Need(renderer.GetComponent<MeshFilter>()?.sharedMesh!=null,"renderer has no captured native mesh");continue;}if(renderer is SkinnedMeshRenderer)continue;Points(renderer.bounds,add);dynamic=true;parts.Add(new JObject{{"kind",renderer.GetType().FullName},{"key",Key(renderer.transform,marker.transform)},{"futureDynamicEnvelopeUnproven",true}});}
                    foreach(var collider in marker.GetComponentsInChildren<Collider>(true)){if(collider.isTrigger)continue;var colliderDependencies=new JArray();Action<Vector3> local=v=>add(collider.transform.TransformPoint(v));if(collider is MeshCollider mc){Need(mc.sharedMesh!=null,"nontrigger mesh collider lacks mesh");foreach(var v in Positions(mc.sharedMesh))local(v);colliderDependencies=Dependencies(bound,AssetDatabase.GetAssetPath(mc.sharedMesh));}else if(collider is BoxCollider bc)Points(new Bounds(bc.center,bc.size),local);else if(collider is SphereCollider sc)Points(new Bounds(sc.center,Vector3.one*sc.radius*2),local);else if(collider is CapsuleCollider cc){Vector3 size=Vector3.one*(cc.radius*2);size[cc.direction]=Mathf.Max(cc.height,cc.radius*2);Points(new Bounds(cc.center,size),local);}else throw new InvalidOperationException("Unaccounted nontrigger collider "+collider.GetType().FullName);parts.Add(new JObject{{"kind",collider.GetType().FullName},{"key",Key(collider.transform,marker.transform)},{"enabled",collider.enabled},{"activeInHierarchy",collider.gameObject.activeInHierarchy},{"isTrigger",false},{"dependencies",colliderDependencies}});}
                    Need(initialized&&parts.Count>0,"no actual complete geometry inventory");dynamic|=marker.GetComponentsInChildren<Animator>(true).Length>0||marker.GetComponentsInChildren<Rigidbody>(true).Any(b=>!b.isKinematic);rows.Add(new JObject{{"id",id},{"sourceRowSHA256",HashJSON(row)},{"sourceRow",row.DeepClone()},{"actualRootPosition",V(marker.transform.position)},{"actualRootScale",V(marker.transform.lossyScale)},{"allPartsIncludingHiddenAndLOD",parts},{"actualVertexCount",vertexCount},{"actualWorldAABB",new JObject{{"min",V(box.min)},{"max",V(box.max)}}},{"offsetAABB",new JObject{{"min",V(box.min-marker.transform.position)},{"max",V(box.max-marker.transform.position)}}},{"dynamicEnvelopeUnproven",dynamic},{"mappedIdentityClaimed",false},{"bodyContactAccepted",false},{"outsideNoninterferenceStillRequiresProposedBIncidentDomain",true}});total++;
                }
                Ref(bound,owner["source"] as JObject);Ref(bound,owner["scene"] as JObject);results.Add(new JObject{{"zoneId",zone},{"locationId",locationId},{"source",owner["source"].DeepClone()},{"scene",owner["scene"].DeepClone()},{"objects",rows}});
            }
            Need(total==83,"incomplete procedural inventory");Bind(request);var result=new JObject{{"schema","roa.actualMunicipalProceduralSourceEnvelopes.v1"},{"inventorySHA256",SHA(inventoryFile)},{"actualUnityVersion",Application.unityVersion},{"owners",results},{"actualObjectCount",total},{"sourcePoseOnly",true},{"allHiddenAndLODMeshFiltersAccounted",true},{"allNontriggerCollidersAccounted",true},{"outsideNoninterferenceAccepted",false},{"contactAccepted",false},{"mappedIdentityAccepted",false},{"motionAccepted",false},{"sceneSaved",false}};return result;
        }
        static string HashJSON(JObject row){using(var s=SHA256.Create())return BitConverter.ToString(s.ComputeHash(System.Text.Encoding.UTF8.GetBytes(row.ToString(Formatting.None)))).Replace("-","").ToLowerInvariant();}
    }
}
#endif
