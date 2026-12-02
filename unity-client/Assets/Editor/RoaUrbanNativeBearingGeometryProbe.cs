#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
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
using Object=UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Actual imported part-base geometry for external source design.
    /// Does not validate contact, terrain, motion or saved-world acceptance.</summary>
    public static class RoaUrbanNativeBearingGeometryProbe
    {
        static void Need(bool value,string message){if(!value)throw new InvalidOperationException(message);}
        static string Hash(byte[] bytes){using(var s=SHA256.Create())return BitConverter.ToString(s.ComputeHash(bytes)).Replace("-","").ToLowerInvariant();}
        static string FileHash(string file)
        {
            using(var sha=SHA256.Create())using(var input=File.OpenRead(file))
                return BitConverter.ToString(sha.ComputeHash(input)).Replace("-","").ToLowerInvariant();
        }
        static void Field(JsonWriter writer,string name,object value){writer.WritePropertyName(name);writer.WriteValue(value);}
        // Archive identity may survive an authored planar move; every non-position field stays exact.
        static bool SameArchivedIdentityAtCurrentXZ(JObject active,JObject archived)
        {
            var currentPosition=active["position"] as JObject;
            var archivedPosition=archived["position"] as JObject;
            if(currentPosition==null||archivedPosition==null)return false;
            foreach(string axis in new[]{"x","z"})
            {
                foreach(var position in new[]{currentPosition,archivedPosition})
                {
                    var value=position[axis];
                    if(value==null||(value.Type!=JTokenType.Integer&&value.Type!=JTokenType.Float))return false;
                    double coordinate=value.Value<double>();
                    if(double.IsNaN(coordinate)||double.IsInfinity(coordinate))return false;
                }
            }
            var normalized=(JObject)active.DeepClone();
            var normalizedPosition=(JObject)normalized["position"];
            normalizedPosition["x"]=archivedPosition["x"].DeepClone();
            normalizedPosition["z"]=archivedPosition["z"].DeepClone();
            return JToken.DeepEquals(normalized,archived);
        }
        static void Remember(Dictionary<string,JObject> found,JArray dependencies)
        {
            foreach(JObject row in dependencies)
            {
                string file=row.Value<string>("file");if(file==null)continue;
                file=Path.GetFullPath(file);
                if(found.TryGetValue(file,out var previous))Need(JToken.DeepEquals(previous,row),"Changed native dependency within one capture "+file);
                else found.Add(file,(JObject)row.DeepClone());
            }
        }
        static JObject V(Vector3 v)=>new JObject{{"x",v.x},{"y",v.y},{"z",v.z}};
        static string Key(Transform child,Transform root){var parts=new List<string>();while(child!=root){Need(child!=null,"Native mesh outside selected marker");parts.Add(child.name+"#"+child.GetSiblingIndex());child=child.parent;}parts.Reverse();return string.Join("/",parts);}
        sealed class MunicipalReferenceScope:IDisposable
        {
            public GameObject Root {get;private set;}
            public MunicipalReferenceScope(GameObject root){Root=root??throw new InvalidOperationException("Missing municipal reference");}
            public void Dispose(){if(Root!=null)Object.DestroyImmediate(Root);Root=null;}
        }
        static int[] Triangles(Mesh mesh)
        {
            var result=new List<int>();using(var data=Mesh.AcquireReadOnlyMeshData(mesh))for(int i=0;i<mesh.subMeshCount;i++)
            {
                var sub=data[0].GetSubMesh(i);Need(sub.topology==MeshTopology.Triangles&&sub.indexCount%3==0,"Native structural reference requires actual triangles");
                for(int j=0;j<sub.indexCount;j++){int at=sub.indexStart+j,index=mesh.indexFormat==UnityEngine.Rendering.IndexFormat.UInt16?data[0].GetIndexData<ushort>()[at]:(int)data[0].GetIndexData<uint>()[at];result.Add(index+sub.baseVertex);}
            }return result.ToArray();
        }
        static JArray ActualPhysicalColliders(KromkaPlacedObjectAuthoring marker,
            Dictionary<string,JObject> discovered)
        {
            var rows=new JArray();
            foreach(var collider in marker.GetComponentsInChildren<Collider>(true))
            {
                if(!collider.enabled||!collider.gameObject.activeInHierarchy||collider.isTrigger)continue;
                var frame=marker.transform.worldToLocalMatrix*collider.transform.localToWorldMatrix;
                var matrix=new JArray();for(int r=0;r<4;r++)for(int c=0;c<4;c++)matrix.Add(frame[r,c]);
                var row=new JObject{{"path",Key(collider.transform,marker.transform)},
                    {"colliderType",collider.GetType().Name},{"markerLocalFrame",matrix},
                    {"enabled",collider.enabled},{"active",collider.gameObject.activeInHierarchy},
                    {"isTrigger",collider.isTrigger}};
                if(collider is BoxCollider box)
                {row["center"]=V(box.center);row["size"]=V(box.size);}
                else if(collider is SphereCollider sphere)
                {row["center"]=V(sphere.center);row["radius"]=sphere.radius;}
                else if(collider is CapsuleCollider capsule)
                {row["center"]=V(capsule.center);row["radius"]=capsule.radius;
                 row["height"]=capsule.height;row["direction"]=capsule.direction;}
                else if(collider is MeshCollider meshCollider)
                {
                    var mesh=meshCollider.sharedMesh;Need(mesh!=null,"Physical mesh collider has no mesh");
                    string asset=AssetDatabase.GetAssetPath(mesh);
                    var dependencies=Dependencies(asset);Remember(discovered,dependencies);
                    var positions=RoaDryRoadNativePhysicalCapture.NativePositionsForSemanticFixture(mesh);
                    Need(positions.Length>0,"Physical mesh collider is empty");
                    row["meshAsset"]=asset;row["convex"]=meshCollider.convex;
                    row["actualVertexOffsets"]=new JArray(positions.Select(v=>V(collider.transform.TransformPoint(v)-marker.transform.position)));
                    row["actualTriangleIndices"]=JArray.FromObject(Triangles(mesh));
                    row["dependencies"]=dependencies;
                }
                else throw new InvalidOperationException("Unknown enabled physical collider "+
                    collider.GetType().Name+" on "+marker.StableObjectId);
                rows.Add(row);
            }
            return rows;
        }
        static void Bind(JObject request)
        {
            var bindings=request["bindings"] as JArray;Need(bindings!=null&&bindings.Count>0,"Missing bound source inputs");var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach(JObject row in bindings){string file=Path.GetFullPath(row.Value<string>("file"));Need(seen.Add(file)&&FileHash(file)==row.Value<string>("sha256"),"Changed native geometry input "+file);}
        }
        static void Bound(JObject request,string file,string sha)
        {Need(((JArray)request["bindings"]).OfType<JObject>().Count(r=>string.Equals(Path.GetFullPath(r.Value<string>("file")),Path.GetFullPath(file),StringComparison.OrdinalIgnoreCase)&&r.Value<string>("sha256")==sha)==1&&FileHash(file)==sha,"Unbound native owner source "+file);}
        static JArray Dependencies(string asset)
        {
            var rows=new JArray();if(string.IsNullOrEmpty(asset))return rows;
            foreach(string dependency in AssetDatabase.GetDependencies(asset,true).OrderBy(p=>p,StringComparer.Ordinal))
            {
                if(dependency.StartsWith("Resources/unity_builtin_extra",StringComparison.Ordinal)||dependency.StartsWith("Library/unity default resources",StringComparison.Ordinal)){rows.Add(new JObject{{"asset",dependency},{"builtinUnityVersion",Application.unityVersion}});continue;}
                string file;if(dependency.StartsWith("Packages/",StringComparison.Ordinal)){var package=UnityEditor.PackageManager.PackageInfo.FindForAssetPath(dependency);Need(package!=null,"Unresolved native package "+dependency);file=Path.Combine(package.resolvedPath,dependency.Substring(("Packages/"+package.name+"/").Length));}else file=Path.GetFullPath(dependency);
                Need(File.Exists(file),"Missing native geometry dependency "+dependency);rows.Add(new JObject{{"asset",dependency},{"file",file},{"sha256",FileHash(file)},{"metaSHA256",File.Exists(file+".meta")?FileHash(file+".meta"):null}});
            }return rows;
        }
        public static void Run()
        {
            try
            {
                string file=Environment.GetEnvironmentVariable("ROA_URBAN_BEARING_GEOMETRY_REQUEST");Need(!string.IsNullOrEmpty(file),"Explicit native geometry request required");file=Path.GetFullPath(file);string requestSHA=FileHash(file);var request=JObject.Parse(File.ReadAllText(file));Need(request.Value<string>("schema")=="roa.urbanNativeBearingGeometryRequest.v1","Unknown native geometry request");Bind(request);
                string output=Path.GetFullPath(request.Value<string>("output")),repo=Path.GetFullPath(Path.Combine(Application.dataPath,"../.."));Need(!output.StartsWith(repo+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)&&!File.Exists(output),"Native design geometry output must be new and external");
                var owners=request["owners"] as JArray;Need(owners!=null&&owners.Count>0,"Missing selected native geometry owners");var checkpoints=new List<KeyValuePair<string,string>>();var discovered=new Dictionary<string,JObject>(StringComparer.OrdinalIgnoreCase);
                foreach(JObject owner in owners)
                {
                    string id=owner.Value<string>("locationId"),source=Path.GetFullPath(owner.Value<string>("sourceFile")),scene=KromkaLocationSceneCatalog.ScenePath(id);Bound(request,source,owner.Value<string>("sourceSHA256"));Bound(request,scene,owner.Value<string>("sceneSHA256"));
                    EditorSceneManager.OpenScene(scene);var location=Object.FindFirstObjectByType<RoaUnityLocationScene>();Need(location!=null&&location.LocationId==id,"Wrong actual native owner scene");RoaSectorSurface.RestoreSource(location.GroundRenderer);var definition=JObject.Parse(File.ReadAllText(source));
                    var restoreProperty=owner.Property("restoreArchivedObjectIds",StringComparison.Ordinal);
                    if(restoreProperty!=null)
                    {
                        Need(owner.Value<bool?>("requireMappedImportedPrefab")==true,"Restored native geometry requires current mapped imported prefab identity");
                        var selected=restoreProperty.Value as JArray;
                        Need(selected!=null&&selected.Count>0&&selected.All(t=>t.Type==JTokenType.String),"Malformed selected archived native geometry IDs");
                        string[] requested=selected.Values<string>().ToArray();Need(requested.Distinct(StringComparer.Ordinal).Count()==requested.Length,"Duplicate selected archived native geometry ID");
                        var measured=((JArray)owner["objectIds"]).Values<string>().ToArray();Need(requested.All(v=>measured.Contains(v,StringComparer.Ordinal)),"Archived restoration leaves selected geometry scope");
                        var archive=(definition["surfaceSource"]?["removedObjects"] as JArray??new JArray()).OfType<JObject>().ToArray();
                        var retired=RoaCanonicalSourceTransforms.AuthoredRetiredObjects(definition);
                        var present=new HashSet<string>(location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true).Select(m=>m.StableObjectId),StringComparer.Ordinal);
                        foreach(string objectId in requested)
                        {
                            var matches=archive.Where(r=>r.Value<string>("id")==objectId).ToArray();Need(matches.Length==1&&!retired.ContainsKey(objectId)&&!present.Contains(objectId),"Archived native geometry missing/retired/already present: "+objectId);
                            var row=matches[0];Need((row["entity"]==null||row["entity"].Type==JTokenType.Null)&&(row["interactive"]==null||row["interactive"].Type==JTokenType.Null)&&row.Value<bool?>("nativeSupport")!=true&&row.Value<string>("role")!="roof","Archived geometry must use ordinary source prefab semantics");
                            var active=(definition["objects"] as JArray??new JArray()).OfType<JObject>().Where(r=>r.Value<string>("id")==objectId).ToArray();Need(active.Length<=1&&(active.Length==0||SameArchivedIdentityAtCurrentXZ(active[0],row)),"Archived/active canonical source row or TRS differs: "+objectId);
                        }
                        Need(owner["archiveScratchDefinition"]?.Type==JTokenType.String,"Missing/string-only external archived geometry scratch");
                        string scratch=Path.GetFullPath(owner.Value<string>("archiveScratchDefinition"));
                        Need(!scratch.StartsWith(repo+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)&&Path.GetDirectoryName(scratch)==Path.GetDirectoryName(output)&&!File.Exists(scratch),"Archived geometry scratch must be new and external beside the output");
                        var transient=new RoaSectorSurface.Profile{placements=requested.Select(v=>new RoaSectorSurface.Placement{id=v,remove=false}).ToArray()};
                        RoaSectorSurfaceBaker.RestoreArchivedOptionalObjects(location,transient,definition,scratch);
                        var restored=location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true).ToArray();
                        foreach(string objectId in requested)Need(restored.Count(m=>m.StableObjectId==objectId)==1,"Actual archived native producer omitted/duplicated "+objectId);
                        Need(restored.Length==present.Count+requested.Length&&restored.All(m=>present.Contains(m.StableObjectId)||requested.Contains(m.StableObjectId,StringComparer.Ordinal)),"Actual archive producer changed unselected native scope");
                        Need(File.Exists(scratch)&&JToken.DeepEquals(JObject.Parse(File.ReadAllText(scratch)),definition),"Actual archive constructor/source scratch differ");
                    }
                    RoaCanonicalSourceTransforms.Apply(location,definition);
                    var ids=((JArray)owner["objectIds"]).Values<string>().ToArray();Need(ids.Length>0&&ids.Distinct(StringComparer.Ordinal).Count()==ids.Length,"Duplicate/empty selected native object IDs");
                    var markers=location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true).Where(m=>m.transform.parent?.GetComponentInParent<KromkaPlacedObjectAuthoring>()==null).ToArray();var rows=new JArray();
                    foreach(string objectId in ids)
                    {
                        var original=((JArray)definition["objects"]).OfType<JObject>().Single(r=>r.Value<string>("id")==objectId);Need(original.Value<bool?>("nativeSupport")!=true&&original.Value<string>("role")!="roof","Procedural surfaces/known roof require their own real producer semantics");
                        var marker=markers.Single(m=>m.StableObjectId==objectId);Need(marker.gameObject.activeInHierarchy,"Inactive selected native marker "+objectId);Need(!marker.GetComponentsInChildren<SkinnedMeshRenderer>(true).Any(s=>s.enabled&&s.gameObject.activeInHierarchy),"Unaccounted deforming native skin");
                        var filters=marker.GetComponentsInChildren<MeshFilter>(true).Where(f=>f.sharedMesh!=null&&f.GetComponent<MeshRenderer>()?.enabled==true&&f.gameObject.activeInHierarchy).ToArray();Need(filters.Length>0,"Missing actual enabled native geometry "+objectId);var parts=new JArray();var all=new List<Vector3>();var partBases=new List<Vector3>();
                        bool mapped=owner.Value<bool?>("requireMappedImportedPrefab")==true;string prefabAsset=null;
                        bool facility=(owner["facilitySourceIdentity"]?["objectIds"] as JArray)?.Values<string>().Contains(objectId,StringComparer.Ordinal)==true;
                        Need(!facility||mapped,"Facility identity requires strict source verification");
                        JObject facilityIdentity=null;
                        bool municipal=!facility&&original.Value<string>("nativePrefab")!=null;
                        bool cistern=original.Value<string>("model")=="waterTank"&&RoaWaterCistern.Supports(original.ToObject<LocationObject>());
                        Need(!municipal||!cistern,"Conflicting native source producers "+objectId);
                        if(facility)
                        {
                            Need(!cistern,"Conflicting facility/cistern source producer");
                            facilityIdentity=RoaDryRoadNativePhysicalCapture.BoundFacilitySourceIdentityForGeometry(owner.Value<string>("zoneId"),marker,original,request,owner);
                        }
                        else if(mapped&&cistern)
                        {
                            Need(marker.ServerArchetypeId==original.Value<string>("model"),"Cistern source/model identity differs "+objectId);
                            var visual=marker.transform.Find(RoaApocalypseVisuals.ChildName);
                            Need(visual!=null&&visual.GetComponentsInChildren<Renderer>(true).All(r=>!r.enabled),
                                "Cistern old native visual was not deliberately disabled "+objectId);
                            var saved=marker.GetComponentsInChildren<RoaWaterCistern>(true)
                                .Where(c=>c.transform.parent==marker.transform&&c.name=="SmallWaterCistern_"+objectId).ToArray();
                            Need(saved.Length==1&&saved[0].gameObject.activeInHierarchy&&saved[0].StableObjectId==objectId&&
                                saved[0].SoilContacts!=null&&saved[0].SoilContacts.Length==8,"Exact saved cistern replacement absent "+objectId);
                            var template=Resources.Load<GameObject>(RoaWaterCistern.ResourceKey);
                            Need(template!=null&&template.GetComponent<RoaWaterCistern>()!=null,"Cistern resource template absent");
                            prefabAsset=AssetDatabase.GetAssetPath(template);
                            Need(prefabAsset=="Assets/Resources/Kromka/SmallWaterCistern.prefab","Cistern template asset differs");
                            Bound(request,prefabAsset,FileHash(prefabAsset));Bound(request,prefabAsset+".meta",FileHash(prefabAsset+".meta"));
                            var expected=template.GetComponentsInChildren<MeshFilter>(true)
                                .Where(f=>f.sharedMesh!=null&&f.GetComponent<MeshRenderer>()?.enabled==true).ToArray();
                            var actualBody=saved[0].GetComponentsInChildren<MeshFilter>(true)
                                .Where(f=>!f.name.StartsWith("GroundedConcreteSaddle_",StringComparison.Ordinal)&&
                                    f.sharedMesh!=null&&f.GetComponent<MeshRenderer>()?.enabled==true&&f.gameObject.activeInHierarchy).ToArray();
                            Need(expected.Length==2&&actualBody.Length==expected.Length&&filters.Length==expected.Length+2,
                                "Cistern actual enabled body/saddle inventory differs "+objectId);
                            foreach(var part in actualBody)
                            {
                                string key=Key(part.transform,saved[0].transform);
                                var peer=expected.Where(f=>Key(f.transform,template.transform)==key).ToArray();
                                Need(peer.Length==1&&peer[0].sharedMesh==part.sharedMesh,
                                    "Cistern actual resource mesh/path differs "+objectId+"/"+key);
                                var am=RoaApocalypseVisuals.ImportedPartMatrix(part.transform,saved[0].transform);
                                var bm=RoaApocalypseVisuals.ImportedPartMatrix(peer[0].transform,template.transform);
                                for(int cell=0;cell<16;cell++)Need(Mathf.Abs(am[cell]-bm[cell])<=.00002f,
                                    "Cistern actual resource child frame differs "+objectId+"/"+key);
                            }
                            var saddles=saved[0].GetComponentsInChildren<MeshFilter>(true)
                                .Where(f=>f.transform.parent==saved[0].transform&&
                                    f.name.StartsWith("GroundedConcreteSaddle_",StringComparison.Ordinal)).ToArray();
                            Need(saddles.Length==2&&saddles.All(f=>f.sharedMesh!=null&&f.sharedMesh.vertexCount==36&&
                                f.sharedMesh.subMeshCount==1&&f.sharedMesh.GetIndexCount(0)==36&&
                                f.GetComponent<MeshRenderer>()?.enabled==true&&f.gameObject.activeInHierarchy),
                                "Cistern authored soil saddle inventory differs "+objectId);
                            Need(Vector3.Distance(saved[0].transform.lossyScale,Vector3.one)<.00002f&&
                                Quaternion.Angle(saved[0].transform.localRotation,Quaternion.identity)<.0001f,
                                "Cistern native scale/rotation differs "+objectId);
                            Remember(discovered,Dependencies(prefabAsset));
                        }
                        else if(mapped&&municipal)
                        {
                            Need(id=="scrapTown"&&marker.ServerArchetypeId==original.Value<string>("model"),"Municipal source/model identity differs "+objectId);
                            string appearanceFile=Path.Combine(repo,"data/kromka/city-appearance-layouts/"+id+".json");
                            string appearanceSHA=FileHash(appearanceFile);Bound(request,appearanceFile,appearanceSHA);
                            var appearance=JObject.Parse(File.ReadAllText(appearanceFile));
                            var recipes=(appearance["replacements"] as JArray??new JArray()).OfType<JObject>()
                                .Where(r=>r.Value<string>("id")==objectId).ToArray();
                            Need(recipes.Length==1&&recipes[0].Value<string>("prefab")==original.Value<string>("nativePrefab"),
                                "Municipal exact replacement recipe/source differs "+objectId);
                            string nativeName=recipes[0].Value<string>("prefab"),type=recipes[0].Value<string>("type");
                            Need(type==null||type=="marketStall","Unaccounted municipal producer type "+objectId);
                            string[] assets=AssetDatabase.FindAssets(nativeName+" t:Prefab",new[]{"Assets/Synty/PolygonApocalypse/Prefabs"})
                                .Select(AssetDatabase.GUIDToAssetPath).Where(path=>Path.GetFileNameWithoutExtension(path)==nativeName).ToArray();
                            Need(assets.Length==1,"Municipal exact native prefab is ambiguous "+objectId);prefabAsset=assets[0];
                            Bound(request,prefabAsset,FileHash(prefabAsset));Bound(request,prefabAsset+".meta",FileHash(prefabAsset+".meta"));
                            using(var unused=new MunicipalReferenceScope(RoaCityAppearanceBaker.CaptureOrdinaryMunicipalReplacementReference(nativeName,type,marker.transform)))
                            {
                                var reference=unused.Root.transform;
                                var expected=reference.GetComponentsInChildren<MeshFilter>(true)
                                    .Where(f=>f.sharedMesh!=null&&f.GetComponent<MeshRenderer>()?.enabled==true&&f.gameObject.activeInHierarchy).ToArray();
                                Need(expected.Length==filters.Length&&expected.Length>0,"Municipal actual/reference part count differs "+objectId);
                                var available=expected.ToList();
                                foreach(var actual in filters)
                                {
                                    string key=Key(actual.transform,marker.transform);
                                    var peers=available.Where(f=>Key(f.transform,reference)==key&&f.sharedMesh==actual.sharedMesh).ToArray();
                                    Need(peers.Length==1,"Municipal native mesh/path differs "+objectId+"/"+key);
                                    var peer=peers[0];available.Remove(peer);
                                    var am=marker.transform.worldToLocalMatrix*actual.transform.localToWorldMatrix;
                                    var bm=reference.worldToLocalMatrix*peer.transform.localToWorldMatrix;
                                    for(int cell=0;cell<16;cell++)Need(Mathf.Abs(am[cell]-bm[cell])<=.00002f,"Municipal native part frame differs "+objectId+"/"+key);
                                }
                                Need(available.Count==0,"Extra municipal reference part "+objectId);
                                // Native() adds the same offset to its imported visual root
                                // and to every generated Collision box. Compare the slice
                                // shape in that shared visual frame; the imported part frame
                                // is checked independently above.
                                var actualNativeRoots=marker.transform.GetComponentsInChildren<Transform>(true)
                                    .Where(t=>t.parent==marker.transform&&t.name==nativeName).ToArray();
                                var expectedNativeRoots=reference.GetComponentsInChildren<Transform>(true)
                                    .Where(t=>t.parent==reference&&t.name==nativeName).ToArray();
                                Need(actualNativeRoots.Length==1&&expectedNativeRoots.Length==1,
                                    "Municipal imported visual root differs "+objectId);
                                var actualNativeRoot=actualNativeRoots[0];var expectedNativeRoot=expectedNativeRoots[0];
                                var actualCollisionRoots=marker.transform.GetComponentsInChildren<Transform>(true)
                                    .Where(t=>t.parent==marker.transform&&t.name=="Collision").ToArray();
                                var expectedCollisionRoots=reference.GetComponentsInChildren<Transform>(true)
                                    .Where(t=>t.parent==reference&&t.name=="Collision").ToArray();
                                Need(actualCollisionRoots.Length==1&&expectedCollisionRoots.Length==1,
                                    "Municipal generated collision root differs "+objectId);
                                var actualColliders=marker.GetComponentsInChildren<Collider>(true).Where(c=>c.enabled&&c.gameObject.activeInHierarchy).ToArray();
                                var expectedColliders=reference.GetComponentsInChildren<Collider>(true).Where(c=>c.enabled&&c.gameObject.activeInHierarchy).ToList();
                                Need(actualColliders.Length==expectedColliders.Count,"Municipal collision slice count differs "+objectId);
                                foreach(var collider in actualColliders)
                                {
                                    var a=collider as BoxCollider;Need(a!=null,"Unaccounted municipal collider type "+objectId);
                                    string key=Key(a.transform,marker.transform);
                                    bool generated=a.transform==actualCollisionRoots[0];
                                    var actualCenter=generated?a.center-actualNativeRoot.localPosition:a.center;
                                    var peers=expectedColliders.OfType<BoxCollider>().Where(c=>Key(c.transform,reference)==key&&
                                        (c.transform==expectedCollisionRoots[0])==generated&&
                                        ((generated?c.center-expectedNativeRoot.localPosition:c.center)-actualCenter).sqrMagnitude<1e-12f&&
                                        (c.size-a.size).sqrMagnitude<1e-12f).ToArray();
                                    Need(peers.Length>0,"Municipal real collision slice differs "+objectId+"/"+key);
                                    var peer=peers[0];expectedColliders.Remove(peer);
                                    var am=marker.transform.worldToLocalMatrix*a.transform.localToWorldMatrix;
                                    var bm=reference.worldToLocalMatrix*peer.transform.localToWorldMatrix;
                                    for(int cell=0;cell<16;cell++)Need(Mathf.Abs(am[cell]-bm[cell])<=.00002f,"Municipal collider frame differs "+objectId+"/"+key);
                                }
                                Need(expectedColliders.Count==0,"Extra municipal reference collider "+objectId);
                            }
                            Remember(discovered,Dependencies(prefabAsset));
                        }
                        else if(mapped)
                        {
                            Need(marker.ServerArchetypeId==original.Value<string>("model"),"Actual marker/model identity differs "+objectId);var prefab=RoaApocalypseModels.EnvironmentForSource(original.Value<string>("prefab"),original.Value<string>("model"));Need(prefab!=null,"Missing current mapped imported source prefab");prefabAsset=AssetDatabase.GetAssetPath(prefab);Need(!string.IsNullOrEmpty(prefabAsset),"Mapped source has no actual imported asset identity");
                            var expected=prefab.GetComponentsInChildren<MeshFilter>(true).Where(f=>f.sharedMesh!=null&&f.GetComponent<MeshRenderer>()?.enabled==true).ToArray();Need(expected.Length==filters.Length,"Actual/mapped imported part inventory differs "+objectId);
                            foreach(var group in filters.GroupBy(f=>f.sharedMesh)){var refs=expected.Where(f=>f.sharedMesh==group.Key).ToArray();Need(refs.Length==group.Count(),"Actual enabled mesh is not current mapped source "+objectId);foreach(var f in group)Need(refs.Any(r=>(f.transform.lossyScale-r.transform.lossyScale).sqrMagnitude<=1e-8f),"Actual imported model was resized "+objectId);}
                            var visual=marker.transform.Find(RoaApocalypseVisuals.ChildName);Need(visual!=null,"Missing canonical imported visual root "+objectId);
                            foreach(var f in filters)
                            {
                                string partKey=Key(f.transform,visual);var refs=expected.Where(r=>Key(r.transform,prefab.transform)==partKey).ToArray();Need(refs.Length==1&&refs[0].sharedMesh==f.sharedMesh,"Actual imported child path/mesh differs "+objectId+"/"+partKey);
                                var actualMatrix=RoaApocalypseVisuals.ImportedPartMatrix(f.transform,visual);var expectedMatrix=RoaApocalypseVisuals.ImportedPartMatrix(refs[0].transform,prefab.transform);
                                for(int cell=0;cell<16;cell++)Need(Mathf.Abs(actualMatrix[cell]-expectedMatrix[cell])<=.00002f,"Actual imported child transform differs "+objectId+"/"+partKey);
                                for(var t=refs[0].transform;t!=null;t=t.parent){Need(t.gameObject.activeSelf,"Mapped imported child is inactive "+objectId);if(t==prefab.transform)break;}
                            }
                            Remember(discovered,Dependencies(prefabAsset));
                        }
                        bool complete=((JArray)owner["completeGeometryObjectIds"]??new JArray()).Values<string>().Contains(objectId,StringComparer.Ordinal);
                        foreach(var filter in filters)
                        {
                            var mesh=filter.sharedMesh;var positions=RoaDryRoadNativePhysicalCapture.NativePositionsForSemanticFixture(mesh);Need(positions.Length>0,"Empty actual native mesh");var world=positions.Select(filter.transform.TransformPoint).ToArray();var authored=world.Select(marker.transform.InverseTransformPoint).ToArray();float bottom=authored.Min(v=>v.y);var baseWorld=world.Where((v,i)=>authored[i].y<=bottom+.001f).ToArray();Need(baseWorld.Length>0,"Actual part base absent");all.AddRange(world);partBases.AddRange(baseWorld);
                            string asset=AssetDatabase.GetAssetPath(mesh);var dependencies=Dependencies(asset);Remember(discovered,dependencies);
                            var part=new JObject{{"key",Key(filter.transform,marker.transform)},{"meshAsset",asset},{"importDependencyHash",string.IsNullOrEmpty(asset)?null:AssetDatabase.GetAssetDependencyHash(asset).ToString()},{"positionsSHA256",Hash(Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(positions.Select(V))))},{"vertices",positions.Length},{"authoredRootFrameBottom",bottom},{"actualBaseOffsets",new JArray(baseWorld.Select(v=>V(v-marker.transform.position)))},{"dependencies",dependencies}};
                            if(complete){part["actualVertexOffsets"]=new JArray(world.Select(v=>V(v-marker.transform.position)));part["actualTriangleIndices"]=JArray.FromObject(Triangles(mesh));}parts.Add(part);
                        }
                        float globalBottom=all.Min(v=>v.y);var band=partBases.Concat(all.Where(v=>v.y<=globalBottom+.04f)).Distinct().ToArray();Need(band.Length>0,"Actual conservative base candidates absent");
                        rows.Add(new JObject{{"id",objectId},{"model",original["model"]?.DeepClone()},{"prefab",original["prefab"]?.DeepClone()},{"sourceNativePrefab",original["nativePrefab"]?.DeepClone()},{"sourceProducerKind",facility?"authoredFacility":mapped?(municipal?"municipalNative":cistern?"authoredWaterCistern":"mappedImported"):"unverified"},{"resolvedImportedPrefabKey",original["prefab"]?.DeepClone()??original["model"]?.DeepClone()},{"actualMarkerArchetypeId",marker.ServerArchetypeId},{"mappedImportedPrefabIdentityVerified",mapped&&!municipal&&!cistern&&!facility},{"municipalNativePrefabIdentityVerified",mapped&&municipal},{"cisternProducerIdentityVerified",mapped&&cistern},{"municipalNativeProducer",mapped&&municipal?"RoaCityAppearanceBaker.Native":null},{"mappedImportedPrefabAsset",mapped&&!municipal&&!cistern&&!facility?prefabAsset:null},{"municipalNativePrefabAsset",mapped&&municipal?prefabAsset:null},{"cisternTemplatePrefabAsset",mapped&&cistern?prefabAsset:null},{"canonicalImportedChildHierarchyVerified",mapped&&!municipal&&!cistern&&!facility},{"facilityNativeProducerIdentityVerified",facility&&facilityIdentity!=null},{"facilityNativeProducer",facilityIdentity},{"actualEnabledTriggerCount",marker.GetComponentsInChildren<Collider>(true).Count(c=>c.enabled&&c.gameObject.activeInHierarchy&&c.isTrigger)},{"completeGeometryExported",complete},{"sourceTRS",new JObject{{"position",(original["surfaceSourcePosition"]??original["position"])?.DeepClone()},{"rotation",original["rotation"]?.DeepClone()},{"scale",original["scale"]?.DeepClone()}}},{"actualRootPosition",V(marker.transform.position)},{"actualRootEulerRadians",V(marker.transform.eulerAngles*Mathf.Deg2Rad)},{"actualRootScale",V(marker.transform.lossyScale)},{"actualBaseOffsets",new JArray(band.Select(v=>V(v-marker.transform.position)))},{"allEnabledNativeParts",parts},{"actualPhysicalColliders",complete?ActualPhysicalColliders(marker,discovered):null},{"actualNativeVertices",all.Count},{"actualNativeBaseCandidates",band.Length},{"contactAccepted",false}});
                    }
                    Bound(request,source,owner.Value<string>("sourceSHA256"));Bound(request,scene,owner.Value<string>("sceneSHA256"));
                    var ownerRow=new JObject{{"zoneId",owner["zoneId"]?.DeepClone()},{"locationId",id},{"sourceFile",source},{"sourceSHA256",owner["sourceSHA256"]?.DeepClone()},{"savedSceneSHA256",owner["sceneSHA256"]?.DeepClone()},{"objects",rows},{"savedSceneChanged",false}};
                    string checkpoint=Path.Combine(Path.GetDirectoryName(output),owner.Value<string>("zoneId")+".ordinary-native-owner.json");
                    Need(!File.Exists(checkpoint),"Native geometry owner checkpoint already exists "+checkpoint);
                    using(var stream=new FileStream(checkpoint,FileMode.CreateNew,FileAccess.Write))
                    using(var text=new StreamWriter(stream,new UTF8Encoding(false)))
                    using(var writer=new JsonTextWriter(text)){ownerRow.WriteTo(writer);writer.Flush();text.WriteLine();}
                    checkpoints.Add(new KeyValuePair<string,string>(checkpoint,FileHash(checkpoint)));
                    ownerRow=null;rows=null;markers=null;location=null;definition=null;
                    EditorSceneManager.NewScene(NewSceneSetup.EmptyScene,NewSceneMode.Single);
                    EditorUtility.UnloadUnusedAssetsImmediate(true);
                    GC.Collect();GC.WaitForPendingFinalizers();GC.Collect();
                }
                Bind(request);Need(FileHash(file)==requestSHA,"Native geometry request changed during capture");
                foreach(JObject row in discovered.Values){string path=row.Value<string>("file");Need(FileHash(path)==row.Value<string>("sha256")&&((string)row["metaSHA256"]==null||FileHash(path+".meta")==row.Value<string>("metaSHA256")),"Actual imported source changed during native geometry capture");}
                Directory.CreateDirectory(Path.GetDirectoryName(output));
                using(var stream=new FileStream(output,FileMode.CreateNew,FileAccess.Write))
                using(var text=new StreamWriter(stream,new UTF8Encoding(false)))
                using(var writer=new JsonTextWriter(text))
                {
                    writer.WriteStartObject();Field(writer,"schema","roa.urbanActualNativeBearingGeometry.v1");
                    Field(writer,"requestSHA256",requestSHA);Field(writer,"actualUnityVersion",Application.unityVersion);
                    Field(writer,"actualNativeGeometry",true);Field(writer,"sourcePoseOnly",true);
                    Field(writer,"coordinateFrame","owner-native-world-axes offsets from canonical source root; includes authored native rotation and scale");
                    writer.WritePropertyName("owners");writer.WriteStartArray();
                    foreach(var checkpoint in checkpoints)
                    {
                        Need(FileHash(checkpoint.Key)==checkpoint.Value,"Native owner checkpoint changed");
                        using(var input=new StreamReader(checkpoint.Key))using(var reader=new JsonTextReader(input))
                        {Need(reader.Read()&&reader.TokenType==JsonToken.StartObject,"Malformed native owner checkpoint");writer.WriteToken(reader);}
                        Need(FileHash(checkpoint.Key)==checkpoint.Value,"Native owner checkpoint changed while streaming");
                    }
                    writer.WriteEndArray();Field(writer,"contactAccepted",false);Field(writer,"motionAccepted",false);
                    Field(writer,"savedSceneAccepted",false);Field(writer,"projectWrites",false);
                    writer.WriteEndObject();writer.Flush();text.WriteLine();
                }
                Bind(request);Need(FileHash(file)==requestSHA,"Native geometry request changed while writing output");
                Debug.Log("[URBAN NATIVE BASE GEOMETRY] PASS: actual enabled native part bases exported for source design; contact and gameplay acceptance remain pending.");if(Application.isBatchMode)EditorApplication.Exit(0);
            }
            catch(Exception e){Debug.LogException(e);if(Application.isBatchMode)EditorApplication.Exit(1);else throw;}
        }
    }
}
#endif
