#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Kromka;
using Kromka.Authoring;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object=UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    // Read-only whole-family enclosure. This does not certify terrain contact.
    public static class RoaFacilityNativeEnvelopeProbe
    {
        static void Need(bool value,string message){if(!value)throw new InvalidOperationException(message);}
        static string Hash(string file){using(var stream=File.OpenRead(file))using(var hash=SHA256.Create())return BitConverter.ToString(hash.ComputeHash(stream)).Replace("-","").ToLowerInvariant();}
        static JObject V(Vector3 v)=>new JObject{{"x",v.x},{"y",v.y},{"z",v.z}};
        static JArray Matrix(Matrix4x4 m)=>new JArray(Enumerable.Range(0,16).Select(i=>m[i]));
        static bool Finite(float x)=>!float.IsNaN(x)&&!float.IsInfinity(x);
        static JObject Box(Bounds bounds)
        {
            Need(new[]{bounds.min.x,bounds.min.y,bounds.min.z,bounds.max.x,bounds.max.y,bounds.max.z}.All(Finite),"Nonfinite actual native envelope");
            Need(bounds.size.x>=0&&bounds.size.y>=0&&bounds.size.z>=0,"Invalid actual envelope size");
            return new JObject{{"min",V(bounds.min)},{"max",V(bounds.max)}};
        }
        static string Key(Transform t,Transform root)
        {
            var parts=new List<string>();while(t!=root){Need(t!=null,"Part escapes family marker");parts.Add(t.name+"#"+t.GetSiblingIndex());t=t.parent;}parts.Reverse();return string.Join("/",parts);
        }
        static Bounds TransformBox(Bounds local,Transform transform)
        {
            var first=transform.TransformPoint(local.min);var result=new Bounds(first,Vector3.zero);
            for(int x=0;x<2;x++)for(int y=0;y<2;y++)for(int z=0;z<2;z++)result.Encapsulate(transform.TransformPoint(new Vector3(x==0?local.min.x:local.max.x,y==0?local.min.y:local.max.y,z==0?local.min.z:local.max.z)));
            return result;
        }
        static Bounds ColliderBounds(Collider c,JObject data,Action<string> asset)
        {
            Bounds local;
            if(c is BoxCollider box){data["center"]=V(box.center);data["size"]=V(box.size);local=new Bounds(box.center,box.size);}
            else if(c is SphereCollider sphere){data["center"]=V(sphere.center);data["radius"]=sphere.radius;local=new Bounds(sphere.center,Vector3.one*sphere.radius*2);}
            else if(c is CapsuleCollider capsule){data["center"]=V(capsule.center);data["radius"]=capsule.radius;data["height"]=capsule.height;data["direction"]=capsule.direction;var size=Vector3.one*capsule.radius*2;size[capsule.direction]=Mathf.Max(capsule.height,capsule.radius*2);local=new Bounds(capsule.center,size);}
            else if(c is MeshCollider mesh){Need(mesh.sharedMesh!=null,"Missing native collider mesh");string file=AssetDatabase.GetAssetPath(mesh.sharedMesh);Need(!string.IsNullOrEmpty(file),"Unbound generated collider requires its typed producer");asset(file);data["meshAsset"]=file;var positions=RoaDryRoadNativePhysicalCapture.NativePositionsForSemanticFixture(mesh.sharedMesh);Need(positions.Length>0,"Empty collider mesh");local=new Bounds(positions[0],Vector3.zero);foreach(var point in positions)local.Encapsulate(point);}
            else throw new InvalidOperationException("Unclassified facility collider "+c.GetType().Name);
            var result=TransformBox(local,c.transform);
            if(c is SphereCollider||c is CapsuleCollider){var matrix=c.transform.localToWorldMatrix;float square=0;for(int row=0;row<3;row++)for(int column=0;column<3;column++)square+=matrix[row,column]*matrix[row,column];float radius=local.extents.magnitude*Mathf.Sqrt(square);result.Encapsulate(new Bounds(c.transform.TransformPoint(local.center),Vector3.one*radius*2));}
            if(c.enabled&&c.gameObject.activeInHierarchy)result.Encapsulate(c.bounds);return result;
        }
        public static void Run()
        {
            try
            {
                string requestFile=Path.GetFullPath(Environment.GetEnvironmentVariable("ROA_FACILITY_ENVELOPE_REQUEST")??throw new InvalidOperationException("Explicit request required"));
                string requestSHA=Hash(requestFile);var request=JObject.Parse(File.ReadAllText(requestFile));
                Need(request.Value<string>("schema")=="roa.facilityNativeEnvelopeRequest.v1","Wrong facility request");
                string output=Path.GetFullPath(request.Value<string>("output")),repo=Path.GetFullPath(Path.Combine(Application.dataPath,"../.."));
                Need(!output.StartsWith(repo+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)&&!File.Exists(output),"Fresh external output required");
                var bindings=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
                foreach(JObject row in (JArray)request["bindings"]){string f=Path.GetFullPath(row.Value<string>("file")),h=row.Value<string>("sha256");Need(!bindings.ContainsKey(f)&&h!=null&&Hash(f)==h,"Changed/duplicate bound input "+f);bindings.Add(f,h);}
                Action<string> bound=f=>{f=Path.GetFullPath(f);Need(bindings.ContainsKey(f)&&Hash(f)==bindings[f],"Unbound actual native dependency "+f);};
                Action<string> asset=path=>{if(string.IsNullOrEmpty(path)||path.StartsWith("Resources/unity_builtin_extra",StringComparison.Ordinal)||path.StartsWith("Library/unity default resources",StringComparison.Ordinal))return;
                    foreach(string dep in AssetDatabase.GetDependencies(path,true)){if(dep.StartsWith("Resources/unity_builtin_extra",StringComparison.Ordinal)||dep.StartsWith("Library/unity default resources",StringComparison.Ordinal))continue;
                        string f;if(dep.StartsWith("Packages/",StringComparison.Ordinal)){var package=UnityEditor.PackageManager.PackageInfo.FindForAssetPath(dep);Need(package!=null,"Unresolved package "+dep);f=Path.Combine(package.resolvedPath,dep.Substring(("Packages/"+package.name+"/").Length));}else f=Path.GetFullPath(dep);
                        bound(f);if(File.Exists(f+".meta"))bound(f+".meta");}};
                var owners=(JArray)request["owners"];Need(owners.Count==5,"Exact three canonical owners and two plant owners required");var result=new JArray();
                foreach(JObject owner in owners)
                {
                    string zone=owner.Value<string>("zoneId"),locationId=owner.Value<string>("locationId"),prefix=owner.Value<string>("prefix"),source=Path.GetFullPath(owner.Value<string>("sourceFile"));
                    Need(new[]{"z_09_03","z_10_02","z_10_03","z_02_08","z_04_08"}.Contains(zone),"Unexpected canonical/plant owner");
                    string scene=KromkaLocationSceneCatalog.ScenePath(locationId);bound(source);bound(scene);
                    var definition=JObject.Parse(File.ReadAllText(source));var plants=((JArray)owner["plantIds"]).Values<string>().ToArray();
                    var family=((JArray)definition["objects"]).OfType<JObject>().Where(r=>prefix!=null&&r.Value<string>("id").StartsWith(prefix,StringComparison.Ordinal)).ToArray();
                    Need(family.Length==owner.Value<int>("familyObjects"),"Whole canonical family count changed");var ids=((JArray)owner["objectIds"]).Values<string>().ToArray();Need(ids.Distinct().Count()==ids.Length&&ids.Length==owner.Value<int>("objects")&&ids.Length>0,"Duplicate/incomplete capture scope");
                    if(owner.Value<bool?>("wholeCanonicalOwner")==true)
                    {
                        string original=Path.GetFullPath(owner.Value<string>("originalSourceFile"));bound(original);Need(Hash(original)==owner.Value<string>("originalSourceSHA256"),"Original authored source hash changed");var authored=JObject.Parse(File.ReadAllText(original));var retired=RoaCanonicalSourceTransforms.AuthoredRetiredObjects(authored);var canonical=((JArray)authored["objects"]).OfType<JObject>().ToDictionary(r=>r.Value<string>("id"),StringComparer.Ordinal);
                        foreach(var row in (authored["surfaceSource"]?["removedObjects"] as JArray??new JArray()).OfType<JObject>()){string id=row.Value<string>("id");if(!retired.ContainsKey(id)&&!canonical.ContainsKey(id))canonical.Add(id,row);}
                        Need(new HashSet<string>(ids).SetEquals(canonical.Keys),"Incomplete original plus archived canonical owner");Need(new HashSet<string>(ids).SetEquals(((JArray)definition["objects"]).OfType<JObject>().Select(r=>r.Value<string>("id"))),"Incomplete whole canonical source owner");foreach(var row in ((JArray)definition["objects"]).OfType<JObject>())Need(JToken.DeepEquals(row,canonical[row.Value<string>("id")]),"Changed canonical source row");
                    }
                    EditorSceneManager.OpenScene(scene);var location=Object.FindFirstObjectByType<RoaUnityLocationScene>();Need(location!=null&&location.LocationId==locationId,"Wrong family scene");
                    RoaSectorSurface.RestoreSource(location.GroundRenderer);
                    var present=new HashSet<string>(location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true).Select(m=>m.StableObjectId));var restored=ids.Where(id=>!present.Contains(id)).ToArray();
                    if(restored.Length>0){var archive=(definition["surfaceSource"]?["removedObjects"] as JArray??new JArray()).OfType<JObject>().ToArray();foreach(string id in restored)Need(archive.Count(r=>r.Value<string>("id")==id)==1,"Missing literal archived canonical source "+id);string scratch=Path.Combine(Path.GetDirectoryName(output),zone+".archive-scratch.json");Need(!File.Exists(scratch),"Fresh actual archive scratch required");RoaSectorSurfaceBaker.RestoreArchivedOptionalObjects(location,new RoaSectorSurface.Profile{placements=restored.Select(id=>new RoaSectorSurface.Placement{id=id,remove=false}).ToArray()},definition,scratch);}
                    var rows=((JArray)definition["objects"]).OfType<JObject>().Where(r=>ids.Contains(r.Value<string>("id"))).ToArray();Need(rows.Length==ids.Length,"Actual source omitted selected object");
                    RoaCanonicalSourceTransforms.Apply(location,definition);Physics.SyncTransforms();
                    var markers=location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true).Where(m=>ids.Contains(m.StableObjectId)).ToArray();
                    Need(markers.Length==rows.Length&&markers.Select(m=>m.StableObjectId).Distinct().Count()==rows.Length&&markers.All(m=>rows.Any(r=>r.Value<string>("id")==m.StableObjectId)),"Native/source whole family inventory differs");
                    var objects=new JArray();bool any=false;Bounds union=default;
                    foreach(var row in rows)
                    {
                        string id=row.Value<string>("id");var marker=markers.Single(m=>m.StableObjectId==id);
                        var renderers=new JArray();var colliders=new JArray();
                        foreach(var renderer in marker.GetComponentsInChildren<Renderer>(true))
                        {
                            Need(renderer is MeshRenderer,"Nonstatic facility renderer requires own producer "+id+"/"+renderer.GetType().Name);
                            var filter=renderer.GetComponent<MeshFilter>();Need(filter!=null&&filter.sharedMesh!=null,"Missing actual static mesh "+id);
                            string mesh=AssetDatabase.GetAssetPath(filter.sharedMesh);Need(!string.IsNullOrEmpty(mesh),"Generated renderer mesh requires typed source provenance "+id);asset(mesh);foreach(var material in renderer.sharedMaterials)if(material!=null)asset(AssetDatabase.GetAssetPath(material));
                            var positions=RoaDryRoadNativePhysicalCapture.NativePositionsForSemanticFixture(filter.sharedMesh);Need(positions.Length>0,"Empty actual facility mesh");var world=positions.Select(filter.transform.TransformPoint).ToArray();var b=new Bounds(world[0],Vector3.zero);foreach(var point in world)b.Encapsulate(point);
                            var entry=new JObject{{"path",Key(renderer.transform,marker.transform)},{"meshAsset",mesh},{"vertices",positions.Length},{"enabled",renderer.enabled},{"active",renderer.gameObject.activeInHierarchy},{"partToMarker",Matrix(marker.transform.worldToLocalMatrix*renderer.transform.localToWorldMatrix)},{"bounds",Box(b)}};
                            if(plants.Contains(id))entry["actualVertexOffsets"]=new JArray(world.Select(v=>V(v-marker.transform.position)));
                            renderers.Add(entry);if(!any){union=b;any=true;}else union.Encapsulate(b);
                        }
                        foreach(var collider in marker.GetComponentsInChildren<Collider>(true))
                        {
                            var entry=new JObject{{"path",Key(collider.transform,marker.transform)},{"type",collider.GetType().FullName},{"enabled",collider.enabled},{"active",collider.gameObject.activeInHierarchy},{"isTrigger",collider.isTrigger},{"partToMarker",Matrix(marker.transform.worldToLocalMatrix*collider.transform.localToWorldMatrix)}};
                            var b=ColliderBounds(collider,entry,asset);entry["bounds"]=Box(b);colliders.Add(entry);if(!any){union=b;any=true;}else union.Encapsulate(b);
                        }
                        objects.Add(new JObject{{"id",id},{"sourceRow",row.DeepClone()},{"rootActive",marker.gameObject.activeInHierarchy},{"rootPosition",V(marker.transform.position)},{"rootRotation",new JArray(marker.transform.rotation.x,marker.transform.rotation.y,marker.transform.rotation.z,marker.transform.rotation.w)},{"rootScale",V(marker.transform.lossyScale)},{"rootLocalToWorld",Matrix(marker.transform.localToWorldMatrix)},{"renderers",renderers},{"colliders",colliders}});
                    }
                    Need(any,"Empty whole native enclosure");result.Add(new JObject{{"zoneId",zone},{"prefix",prefix},{"plantIds",new JArray(plants)},{"restoredArchivedIds",new JArray(restored)},{"sourceSHA256",Hash(source)},{"sceneSHA256",Hash(scene)},{"objects",objects},{"unionBounds",Box(union)},{"canonicalSourceRestored",true},{"disabledAndLODPartsIncluded",true},{"allActiveRenderersAndCollidersIncluded",true}});
                    EditorSceneManager.NewScene(NewSceneSetup.EmptyScene,NewSceneMode.Single);EditorUtility.UnloadUnusedAssetsImmediate(true);GC.Collect();
                }
                foreach(var pair in bindings)Need(Hash(pair.Key)==pair.Value,"Native input changed during enclosure capture "+pair.Key);Need(Hash(requestFile)==requestSHA,"Request changed during capture");
                var final=new JObject{{"schema","roa.actualWholeFacilityNativeEnvelopes.v1"},{"requestSHA256",requestSHA},{"actualUnityVersion",Application.unityVersion},{"owners",result},{"coordinateFrame","owner native world axes after actual canonical source restoration"},{"sceneFilesWritten",false},{"nativeContactAccepted",false},{"worldAccepted",false}};
                using(var stream=new FileStream(output,FileMode.CreateNew,FileAccess.Write))using(var writer=new StreamWriter(stream))writer.Write(final.ToString(Formatting.None));
                EditorApplication.Exit(0);
            }
            catch(Exception error){Debug.LogException(error);EditorApplication.Exit(1);}
        }
    }
}
#endif
