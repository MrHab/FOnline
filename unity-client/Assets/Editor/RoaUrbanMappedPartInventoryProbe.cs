#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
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
using Object=UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    // Private source-geometry diagnostic. It lists every selected object's
    // actual renderer/mesh ownership; mismatch rows are observations, not
    // native acceptance or a replacement for the strict geometry exporter.
    public static class RoaUrbanMappedPartInventoryProbe
    {
        static void Need(bool ok,string message){if(!ok)throw new InvalidOperationException(message);}
        static string Hash(string file){using(var sha=SHA256.Create())return BitConverter.ToString(sha.ComputeHash(File.ReadAllBytes(file))).Replace("-","").ToLowerInvariant();}
        static string Full(string file)=>Path.GetFullPath(file);
        static JObject V(Vector3 p)=>new JObject{{"x",p.x},{"y",p.y},{"z",p.z}};
        static JObject Q(Quaternion q)=>new JObject{{"x",q.x},{"y",q.y},{"z",q.z},{"w",q.w}};
        static void Field(JsonWriter writer,string name,object value){writer.WritePropertyName(name);writer.WriteValue(value);}
        static JArray Matrix(Matrix4x4 m)=>new JArray(Enumerable.Range(0,16).Select(i=>m[i]));
        static int[] Triangles(Mesh mesh)
        {
            var result=new List<int>();
            using(var data=Mesh.AcquireReadOnlyMeshData(mesh))for(int i=0;i<mesh.subMeshCount;i++)
            {
                var sub=data[0].GetSubMesh(i);
                Need(sub.topology==MeshTopology.Triangles&&sub.indexCount%3==0,"Actual mesh uses nontriangular topology");
                for(int j=0;j<sub.indexCount;j++)
                {
                    int at=sub.indexStart+j;
                    int index=mesh.indexFormat==IndexFormat.UInt16?data[0].GetIndexData<ushort>()[at]:(int)data[0].GetIndexData<uint>()[at];
                    result.Add(index+sub.baseVertex);
                }
            }
            return result.ToArray();
        }
        static JArray Positions(Mesh mesh,Transform part,Transform root)
        {
            var points=RoaDryRoadNativePhysicalCapture.NativePositionsForSemanticFixture(mesh);
            return new JArray(points.Select(v=>V(root.InverseTransformPoint(part.TransformPoint(v)))));
        }
        static JObject Geometry(Mesh mesh,Transform part,Transform root)
        {
            var file=AssetDatabase.GetAssetPath(mesh);
            return new JObject{{"meshAsset",file},{"meshGuid",string.IsNullOrEmpty(file)?null:AssetDatabase.AssetPathToGUID(file)},
                {"verticesInMarkerFrame",Positions(mesh,part,root)},
                {"triangleIndices",JArray.FromObject(Triangles(mesh))},
                {"partToMarker",Matrix(root.worldToLocalMatrix*part.localToWorldMatrix)}};
        }
        static JObject PhysicalCollider(Collider collider,Transform root)
        {
            var row=new JObject{{"path",Key(collider.transform,root)},
                {"type",collider.GetType().FullName},{"enabled",collider.enabled},
                {"active",collider.gameObject.activeInHierarchy},{"isTrigger",collider.isTrigger},
                {"partToMarker",Matrix(root.worldToLocalMatrix*collider.transform.localToWorldMatrix)}};
            if(collider is MeshCollider mesh)
            {
                Need(mesh.sharedMesh!=null,"Enabled MeshCollider has no mesh");
                row["meshGeometry"]=Geometry(mesh.sharedMesh,collider.transform,root);
                row["convex"]=mesh.convex;
                row["cookingOptions"]=(int)mesh.cookingOptions;
            }
            else if(collider is BoxCollider box){row["center"]=V(box.center);row["size"]=V(box.size);}
            else if(collider is SphereCollider sphere){row["center"]=V(sphere.center);row["radius"]=sphere.radius;}
            else if(collider is CapsuleCollider capsule){row["center"]=V(capsule.center);row["radius"]=capsule.radius;row["height"]=capsule.height;row["direction"]=capsule.direction;}
            else row["unsupportedPhysicalColliderType"]=true;
            return row;
        }
        static string Key(Transform node,Transform root)
        {
            var parts=new List<string>();
            while(node!=root){Need(node!=null,"Part lies outside selected root");parts.Add(node.name+"#"+node.GetSiblingIndex());node=node.parent;}
            parts.Reverse();return string.Join("/",parts);
        }
        static Dictionary<string,string> Bind(JObject request)
        {
            var rows=request["bindings"] as JArray;Need(rows!=null&&rows.Count>0,"Missing complete native input closure");
            var result=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            foreach(JObject row in rows)
            {
                string file=Full(row.Value<string>("file")),expected=row.Value<string>("sha256");
                Need(!result.ContainsKey(file)&&expected!=null&&expected.Length==64&&Hash(file)==expected,"Changed/duplicate native input "+file);
                result.Add(file,expected);
            }
            return result;
        }
        static void Bound(Dictionary<string,string> bindings,string file,string expected)
        {
            file=Full(file);
            Need(bindings.TryGetValue(file,out string bound)&&bound==expected&&Hash(file)==bound,"Unbound owner source or scene "+file);
        }
        static JObject Part(MeshFilter filter,Transform root)
        {
            var mesh=filter.sharedMesh;var renderer=filter.GetComponent<MeshRenderer>();
            string asset=AssetDatabase.GetAssetPath(mesh);
            return new JObject{{"path",Key(filter.transform,root)},{"meshName",mesh.name},
                {"meshAsset",asset},{"meshGuid",string.IsNullOrEmpty(asset)?null:AssetDatabase.AssetPathToGUID(asset)},
                {"vertices",mesh.vertexCount},{"subMeshes",mesh.subMeshCount},
                {"active",filter.gameObject.activeInHierarchy},{"rendererEnabled",renderer!=null&&renderer.enabled},
                {"localPosition",V(filter.transform.localPosition)},{"localRotation",Q(filter.transform.localRotation)},
                {"localScale",V(filter.transform.localScale)},
                {"actualGeometry",Geometry(mesh,filter.transform,root)}};
        }
        static JObject Diagnose(KromkaPlacedObjectAuthoring marker,JObject source)
        {
            string id=source.Value<string>("id"),prefabKey=source.Value<string>("prefab"),modelKey=source.Value<string>("model");
            var prefab=RoaApocalypseModels.EnvironmentForSource(prefabKey,modelKey);
            Need(prefab!=null,"No exact mapped source prefab "+id+"/"+prefabKey+"/"+modelKey);
            var visual=marker.transform.Find(RoaApocalypseVisuals.ChildName);
            var expected=prefab.GetComponentsInChildren<MeshFilter>(true)
                .Where(f=>f.sharedMesh!=null&&f.GetComponent<MeshRenderer>()?.enabled==true).ToArray();
            var actual=marker.GetComponentsInChildren<MeshFilter>(true)
                .Where(f=>f.sharedMesh!=null&&f.GetComponent<MeshRenderer>()?.enabled==true&&f.gameObject.activeInHierarchy).ToArray();
            var inside=visual==null?Array.Empty<MeshFilter>():actual.Where(f=>f.transform==visual||f.transform.IsChildOf(visual)).ToArray();
            var outside=actual.Except(inside).ToArray();
            var nested=marker.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true).Where(m=>m!=marker).ToArray();
            var expectedParts=new JArray(expected.Select(f=>new JObject{{"path",Key(f.transform,prefab.transform)},
                {"meshAsset",AssetDatabase.GetAssetPath(f.sharedMesh)},{"vertices",f.sharedMesh.vertexCount}}));
            var actualParts=new JArray(actual.Select(f=>Part(f,marker.transform)));
            var ownedParts=new JArray(inside.Select(f=>Key(f.transform,visual)));
            var colliders=marker.GetComponentsInChildren<Collider>(true)
                .Where(c=>c.enabled&&c.gameObject.activeInHierarchy).ToArray();
            var physicalColliders=new JArray(colliders.Where(c=>!c.isTrigger).Select(c=>PhysicalCollider(c,marker.transform)));
            var triggerColliders=new JArray(colliders.Where(c=>c.isTrigger).Select(c=>new JObject{{"path",Key(c.transform,marker.transform)},
                {"type",c.GetType().FullName}}));
            bool countMatches=actual.Length==expected.Length;
            var unexpected=new JArray();
            foreach(var filter in actual)
            {
                if(visual==null||!(filter.transform==visual||filter.transform.IsChildOf(visual))){unexpected.Add(new JObject{{"path",Key(filter.transform,marker.transform)},{"reason","outside canonical imported visual"}});continue;}
                string relative=Key(filter.transform,visual);
                var same=expected.Where(f=>Key(f.transform,prefab.transform)==relative&&f.sharedMesh==filter.sharedMesh).ToArray();
                if(same.Length!=1){unexpected.Add(new JObject{{"path",relative},{"reason","mapped path or exact Mesh object differs"}});continue;}
                var actualMatrix=RoaApocalypseVisuals.ImportedPartMatrix(filter.transform,visual);
                var expectedMatrix=RoaApocalypseVisuals.ImportedPartMatrix(same[0].transform,prefab.transform);
                if(Enumerable.Range(0,16).Any(cell=>Mathf.Abs(actualMatrix[cell]-expectedMatrix[cell])>.00002f))
                    unexpected.Add(new JObject{{"path",relative},{"reason","imported part matrix differs"}});
                if((filter.transform.lossyScale-same[0].transform.lossyScale).sqrMagnitude>1e-8f)
                    unexpected.Add(new JObject{{"path",relative},{"reason","imported model was resized"}});
            }
            return new JObject{{"id",id},{"model",modelKey},{"prefab",prefabKey},{"sourceNativePrefab",source["nativePrefab"]?.DeepClone()},
                {"sourcePosition",source["surfaceSourcePosition"]?.DeepClone()??source["position"]?.DeepClone()},
                {"sourceRotation",source["rotation"]?.DeepClone()},{"sourceScale",source["scale"]?.DeepClone()},
                {"actualRootPosition",V(marker.transform.position)},{"actualRootScale",V(marker.transform.lossyScale)},
                {"actualRootRotation",Q(marker.transform.rotation)},{"actualRootLocalToWorldMatrix",Matrix(marker.transform.localToWorldMatrix)},
                {"mappedPrefabAsset",AssetDatabase.GetAssetPath(prefab)},
                {"actualMarkerArchetypeId",marker.ServerArchetypeId},
                {"visualPresent",visual!=null},{"actualEnabledPartCount",actual.Length},
                {"canonicalVisualPartCount",inside.Length},{"outsideVisualPartCount",outside.Length},
                {"mappedExpectedPartCount",expected.Length},{"nestedMarkerIds",new JArray(nested.Select(m=>m.StableObjectId))},
                {"expectedParts",expectedParts},{"actualParts",actualParts},{"insideVisualParts",ownedParts},
                {"physicalColliders",physicalColliders},{"triggerColliders",triggerColliders},
                {"unexpectedParts",unexpected},{"inventoryMatchesCurrentStrictExporter",countMatches&&unexpected.Count==0}};
        }
        public static void Run()
        {
            try
            {
                string requestFile=Environment.GetEnvironmentVariable("ROA_URBAN_BEARING_GEOMETRY_REQUEST");
                string output=Environment.GetEnvironmentVariable("ROA_URBAN_PART_INVENTORY_OUT");
                Need(!string.IsNullOrEmpty(requestFile)&&!string.IsNullOrEmpty(output),"Explicit inventory request/output required");
                requestFile=Full(requestFile);output=Full(output);
                var repo=Full(Path.Combine(Application.dataPath,"../.."));
                Need(!output.StartsWith(repo+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)&&!File.Exists(output),"Inventory output must be new/external");
                string requestHash=Hash(requestFile);var request=JObject.Parse(File.ReadAllText(requestFile));
                Need(request.Value<string>("schema")=="roa.urbanNativeBearingGeometryRequest.v1","Unknown actual selected geometry request");
                var bindings=Bind(request);
                var owners=request["owners"] as JArray;
                Need(owners!=null&&owners.Count>0,"No selected owners");
                var checkpoints=new List<KeyValuePair<string,string>>();
                int mismatches=0,canonicalErrors=0;
                foreach(JObject owner in owners)
                {
                    string zone=owner.Value<string>("zoneId"),locationId=owner.Value<string>("locationId");
                    Need(owner.Value<bool?>("requireMappedImportedPrefab")==true,"Diagnostic requires current mapped imported prefab identity");
                    string sourceFile=Full(owner.Value<string>("sourceFile")),scene=KromkaLocationSceneCatalog.ScenePath(locationId);
                    Bound(bindings,sourceFile,owner.Value<string>("sourceSHA256"));
                    Bound(bindings,scene,owner.Value<string>("sceneSHA256"));
                    EditorSceneManager.OpenScene(scene);
                    var location=Object.FindFirstObjectByType<RoaUnityLocationScene>();
                    Need(location!=null&&location.LocationId==locationId,"Wrong actual owner scene "+locationId);
                    RoaSectorSurface.RestoreSource(location.GroundRenderer);
                    var definition=JObject.Parse(File.ReadAllText(sourceFile));
                    var restored=owner["restoreArchivedObjectIds"] as JArray;
                    if(restored!=null)
                    {
                        Need(owner.Value<bool?>("requireMappedImportedPrefab")==true&&restored.Count>0,"Archive source requires mapped prefab");
                        var wanted=restored.Values<string>().ToArray();
                        Need(wanted.Distinct(StringComparer.Ordinal).Count()==wanted.Length,"Duplicate archived ID");
                        var archive=(definition["surfaceSource"]?["removedObjects"] as JArray??new JArray()).OfType<JObject>().ToArray();
                        var retired=RoaCanonicalSourceTransforms.AuthoredRetiredObjects(definition);
                        var present=new HashSet<string>(location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true).Select(m=>m.StableObjectId),StringComparer.Ordinal);
                        foreach(string id in wanted)
                        {
                            var matches=archive.Where(r=>r.Value<string>("id")==id).ToArray();
                            Need(matches.Length==1&&!retired.ContainsKey(id)&&!present.Contains(id),"Archived selected native identity invalid "+id);
                            var r=matches[0];Need((r["entity"]==null||r["entity"].Type==JTokenType.Null)
                                &&(r["interactive"]==null||r["interactive"].Type==JTokenType.Null)
                                &&r.Value<bool?>("nativeSupport")!=true&&r.Value<string>("role")!="roof","Archived selected row needs own producer "+id);
                        }
                        string scratch=Full(owner.Value<string>("archiveScratchDefinition"));
                        Need(!scratch.StartsWith(repo+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)
                            &&Path.GetDirectoryName(scratch)==Path.GetDirectoryName(output)&&!File.Exists(scratch),"Archive scratch must be new/external beside output");
                        var transient=new RoaSectorSurface.Profile{placements=wanted.Select(id=>new RoaSectorSurface.Placement{id=id,remove=false}).ToArray()};
                        RoaSectorSurfaceBaker.RestoreArchivedOptionalObjects(location,transient,definition,scratch);
                        Need(File.Exists(scratch)&&JToken.DeepEquals(JObject.Parse(File.ReadAllText(scratch)),definition),"Archive source changed during actual restoration");
                    }
                    bool canonicalRestorationCompleted=true;
                    string canonicalRestorationError=null;
                    try{RoaCanonicalSourceTransforms.Apply(location,definition);}
                    catch(Exception error)
                    {
                        // The source producer may own a replacement visual, or a
                        // genuine canonical preparation defect may remain. This
                        // private diagnostic records the saved state either way;
                        // none of its geometry becomes a canonical source proof.
                        canonicalRestorationCompleted=false;
                        canonicalRestorationError=error.GetType().Name+": "+error.Message;
                    }
                    var ids=((JArray)owner["objectIds"]).Values<string>().ToArray();
                    Need(ids.Length>0&&ids.Distinct(StringComparer.Ordinal).Count()==ids.Length,"Duplicate or empty object scope");
                    var markers=location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true)
                        .Where(m=>m.transform.parent?.GetComponentInParent<KromkaPlacedObjectAuthoring>()==null).ToArray();
                    var rows=new JArray();
                    foreach(string id in ids)
                    {
                        try
                        {
                            var source=((JArray)definition["objects"]).OfType<JObject>().Single(r=>r.Value<string>("id")==id);
                            Need(source.Value<bool?>("nativeSupport")!=true&&source.Value<string>("role")!="roof","Nonordinary source object");
                            var marker=markers.Single(m=>m.StableObjectId==id);
                            Need(marker.gameObject.activeInHierarchy,"Inactive marker");
                            rows.Add(Diagnose(marker,source));
                        }
                        catch(Exception error){rows.Add(new JObject{{"id",id},{"diagnosticError",error.GetType().Name+": "+error.Message},{"inventoryMatchesCurrentStrictExporter",false}});}
                    }
                    Bound(bindings,sourceFile,owner.Value<string>("sourceSHA256"));Bound(bindings,scene,owner.Value<string>("sceneSHA256"));
                    var ownerRow=new JObject{{"zoneId",zone},{"locationId",locationId},{"sourceFile",sourceFile},
                        {"sourceSHA256",owner["sourceSHA256"]?.DeepClone()},{"sceneSHA256",owner["sceneSHA256"]?.DeepClone()},
                        {"canonicalRestorationCompleted",canonicalRestorationCompleted},
                        {"canonicalRestorationError",canonicalRestorationError},
                        {"requestedObjectCount",ids.Length},{"observedObjectCount",rows.Count},{"objects",rows}};
                    mismatches+=rows.OfType<JObject>().Count(o=>o.Value<bool?>("inventoryMatchesCurrentStrictExporter")!=true);
                    if(!canonicalRestorationCompleted)canonicalErrors++;
                    string checkpoint=Path.Combine(Path.GetDirectoryName(output),zone+".inventory-diagnostic.json");
                    Need(!File.Exists(checkpoint),"Inventory owner checkpoint already exists "+checkpoint);
                    using(var stream=new FileStream(checkpoint,FileMode.CreateNew,FileAccess.Write))
                    using(var text=new StreamWriter(stream,new UTF8Encoding(false)))
                    using(var writer=new JsonTextWriter(text))
                    {
                        writer.WriteStartObject();Field(writer,"schema","roa.privateActualMappedPartInventoryOwner.v1");
                        Field(writer,"requestSHA256",requestHash);Field(writer,"zoneId",zone);
                        writer.WritePropertyName("owner");ownerRow.WriteTo(writer);
                        Field(writer,"strictOrdinaryCaptureAccepted",false);Field(writer,"nativeContactAccepted",false);
                        writer.WriteEndObject();writer.Flush();text.WriteLine();
                    }
                    checkpoints.Add(new KeyValuePair<string,string>(checkpoint,Hash(checkpoint)));
                    // The full owner geometry now lives in its immutable file.
                    // Keep no previous JToken tree or scene alive while loading
                    // the next owner; the final report streams these same tokens.
                    ownerRow=null;rows=null;markers=null;location=null;definition=null;
                    EditorSceneManager.NewScene(NewSceneSetup.EmptyScene,NewSceneMode.Single);
                    EditorUtility.UnloadUnusedAssetsImmediate(true);
                    GC.Collect();GC.WaitForPendingFinalizers();GC.Collect();
                }
                Bind(request);Need(Hash(requestFile)==requestHash,"Inventory request changed during actual run");
                Directory.CreateDirectory(Path.GetDirectoryName(output));
                using(var stream=new FileStream(output,FileMode.CreateNew,FileAccess.Write))
                using(var text=new StreamWriter(stream,new UTF8Encoding(false)))
                using(var writer=new JsonTextWriter(text))
                {
                    writer.WriteStartObject();Field(writer,"schema","roa.privateActualMappedPartInventory.v1");
                    Field(writer,"requestSHA256",requestHash);Field(writer,"actualUnityVersion",Application.unityVersion);
                    Field(writer,"inputBindingsVerifiedBeforeAndAfter",bindings.Count);
                    writer.WritePropertyName("owners");writer.WriteStartArray();
                    foreach(var checkpoint in checkpoints)
                    {
                        Need(Hash(checkpoint.Key)==checkpoint.Value,"Inventory owner file changed");
                        using(var textReader=new StreamReader(checkpoint.Key))
                        using(var reader=new JsonTextReader(textReader))
                        {
                            bool found=false;
                            while(reader.Read())if(reader.TokenType==JsonToken.PropertyName&&(string)reader.Value=="owner"&&reader.Depth==1)
                            {Need(reader.Read()&&reader.TokenType==JsonToken.StartObject,"Malformed owner checkpoint");writer.WriteToken(reader);found=true;break;}
                            Need(found,"Missing owner checkpoint payload");
                        }
                        Need(Hash(checkpoint.Key)==checkpoint.Value,"Inventory owner file changed while streaming");
                    }
                    writer.WriteEndArray();Field(writer,"mismatchCount",mismatches);Field(writer,"canonicalRestorationErrorCount",canonicalErrors);
                    Field(writer,"diagnosticCompleted",true);Field(writer,"strictOrdinaryCaptureAccepted",false);
                    Field(writer,"nativeContactAccepted",false);Field(writer,"sceneAccepted",false);Field(writer,"worldAccepted",false);
                    writer.WriteEndObject();writer.Flush();text.WriteLine();
                }
                Debug.Log("[URBAN MAPPED PART INVENTORY] DIAGNOSTIC COMPLETE: "+mismatches+" mismatches; no source acceptance.");
                if(Application.isBatchMode)EditorApplication.Exit(0);
            }
            catch(Exception error){Debug.LogException(error);if(Application.isBatchMode)EditorApplication.Exit(1);}
        }
    }
}
#endif
