#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Kromka;
using Kromka.Authoring;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object=UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    // Read-only, two-owner fault locator. This is diagnostic source geometry, never acceptance.
    public static class RoaUrbanProducerCollisionDiagnostic
    {
        static void Need(bool yes,string text){if(!yes)throw new InvalidOperationException(text);}
        static string Hash(string p){using(var h=SHA256.Create())using(var f=File.OpenRead(p))return BitConverter.ToString(h.ComputeHash(f)).Replace("-","").ToLowerInvariant();}
        static JObject V(Vector3 v)=>new JObject{{"x",v.x},{"y",v.y},{"z",v.z}};
        static JArray M(Matrix4x4 m)=>new JArray(Enumerable.Range(0,16).Select(i=>(double)m[i]));
        static string Key(Transform child,Transform root){var xs=new List<string>();while(child!=root){Need(child!=null,"Collider outside marker");xs.Add(child.name+"#"+child.GetSiblingIndex());child=child.parent;}xs.Reverse();return string.Join("/",xs);}
        static JObject Box(BoxCollider b,Transform root)=>new JObject{{"path",Key(b.transform,root)},{"center",V(b.center)},{"size",V(b.size)},{"frame",M(root.worldToLocalMatrix*b.transform.localToWorldMatrix)},{"enabled",b.enabled},{"active",b.gameObject.activeInHierarchy},{"trigger",b.isTrigger}};
        static JArray Boxes(Transform root)=>new JArray(root.GetComponentsInChildren<BoxCollider>(true).Where(c=>c.enabled&&c.gameObject.activeInHierarchy).Select(c=>Box(c,root)));
        static JObject Municipal(JObject request)
        {
            const string zone="z_03_08";var owner=((JArray)request["owners"]).OfType<JObject>().Single(o=>o.Value<string>("zoneId")==zone);
            string locationId=owner.Value<string>("locationId"),source=owner.Value<string>("sourceFile"),scene=KromkaLocationSceneCatalog.ScenePath(locationId);
            Need(Hash(source)==owner.Value<string>("sourceSHA256")&&Hash(scene)==owner.Value<string>("sceneSHA256"),"Municipal owner input changed");
            var definition=JObject.Parse(File.ReadAllText(source));var appearance=JObject.Parse(File.ReadAllText(Path.Combine(Path.GetFullPath(Path.Combine(Application.dataPath,"../..")),"data/kromka/city-appearance-layouts/scrapTown.json")));
            EditorSceneManager.OpenScene(scene);var location=Object.FindFirstObjectByType<RoaUnityLocationScene>();Need(location!=null&&location.LocationId==locationId,"Wrong municipal scene");RoaSectorSurface.RestoreSource(location.GroundRenderer);RoaCanonicalSourceTransforms.Apply(location,definition);
            var markers=location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true).ToArray();var selectedIds=new HashSet<string>(((JArray)owner["objectIds"]).Values<string>(),StringComparer.Ordinal);
            var selected=((JArray)definition["objects"]).OfType<JObject>().Where(r=>r.Value<string>("nativePrefab")!=null&&selectedIds.Contains(r.Value<string>("id"))).ToArray();Need(selected.Length==14,"Municipal ordinary replacement scope changed");var rows=new JArray();
            foreach(var sourceRow in selected)
            {
                string id=sourceRow.Value<string>("id");var marker=markers.Single(m=>m.StableObjectId==id);var recipe=((JArray)appearance["replacements"]).OfType<JObject>().Single(r=>r.Value<string>("id")==id);
                Need(recipe.Value<string>("prefab")==sourceRow.Value<string>("nativePrefab"),"Municipal source/recipe prefab changed "+id);
                string native=recipe.Value<string>("prefab");var reference=RoaCityAppearanceBaker.CaptureOrdinaryMunicipalReplacementReference(native,recipe.Value<string>("type"),marker.transform);
                try
                {
                    var actual=Boxes(marker.transform);var expected=Boxes(reference.transform);
                    var visual=marker.GetComponentsInChildren<MeshFilter>(true).FirstOrDefault(f=>f.gameObject.activeInHierarchy&&f.GetComponent<MeshRenderer>()?.enabled==true);
                    var refVisual=reference.GetComponentsInChildren<MeshFilter>(true).FirstOrDefault(f=>f.gameObject.activeInHierarchy&&f.GetComponent<MeshRenderer>()?.enabled==true);
                    rows.Add(new JObject{{"id",id},{"sourceRow",sourceRow.DeepClone()},{"recipe",recipe.DeepClone()},{"rootPosition",V(marker.transform.position)},{"rootRotation",new JObject{{"x",marker.transform.rotation.x},{"y",marker.transform.rotation.y},{"z",marker.transform.rotation.z},{"w",marker.transform.rotation.w}}},{"rootScale",V(marker.transform.lossyScale)},{"savedVisualFrame",visual==null?null:M(marker.transform.worldToLocalMatrix*visual.transform.localToWorldMatrix)},{"referenceVisualFrame",refVisual==null?null:M(reference.transform.worldToLocalMatrix*refVisual.transform.localToWorldMatrix)},{"savedColliders",actual},{"referenceColliders",expected}});
                }
                finally{Object.DestroyImmediate(reference);}
            }
            return new JObject{{"zoneId",zone},{"locationId",locationId},{"sourceFile",source},{"sourceSHA256",owner.Value<string>("sourceSHA256")},{"scene",scene},{"sceneSHA256",owner.Value<string>("sceneSHA256")},{"objects",rows}};
        }
        static JObject Cistern(JObject request)
        {
            const string zone="z_10_03",id="s33_k1";var owner=((JArray)request["owners"]).OfType<JObject>().Single(o=>o.Value<string>("zoneId")==zone);
            string locationId=owner.Value<string>("locationId"),source=owner.Value<string>("sourceFile"),scene=KromkaLocationSceneCatalog.ScenePath(locationId);Need(Hash(source)==owner.Value<string>("sourceSHA256")&&Hash(scene)==owner.Value<string>("sceneSHA256"),"Cistern owner input changed");
            var definition=JObject.Parse(File.ReadAllText(source));var sourceRow=((JArray)definition["objects"]).OfType<JObject>().Single(r=>r.Value<string>("id")==id);
            EditorSceneManager.OpenScene(scene);var location=Object.FindFirstObjectByType<RoaUnityLocationScene>();Need(location!=null&&location.LocationId==locationId,"Wrong cistern scene");RoaSectorSurface.RestoreSource(location.GroundRenderer);RoaCanonicalSourceTransforms.Apply(location,definition);
            var marker=location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true).Single(m=>m.StableObjectId==id);
            var saved=marker.GetComponentsInChildren<RoaWaterCistern>(true).Single(c=>c.name=="SmallWaterCistern_"+id&&c.transform.parent==marker.transform);
            var template=Resources.Load<GameObject>(RoaWaterCistern.ResourceKey);Need(template!=null,"Cistern template absent");
            var parts=saved.GetComponentsInChildren<MeshFilter>(true).Where(f=>f.sharedMesh!=null&&f.GetComponent<MeshRenderer>()?.enabled==true&&f.gameObject.activeInHierarchy).Select(f=>new JObject{{"key",Key(f.transform,saved.transform)},{"mesh",f.sharedMesh.name},{"vertices",f.sharedMesh.vertexCount},{"frame",M(saved.transform.worldToLocalMatrix*f.transform.localToWorldMatrix)}});
            return new JObject{{"zoneId",zone},{"locationId",locationId},{"id",id},{"sourceRow",sourceRow.DeepClone()},{"rootPosition",V(marker.transform.position)},{"savedBodyPosition",V(saved.transform.position)},{"soilContactCount",saved.SoilContacts?.Length??-1},{"templateAsset",AssetDatabase.GetAssetPath(template)},{"enabledParts",new JArray(parts)},{"savedColliders",Boxes(marker.transform)}};
        }
        public static void Run()
        {
            try
            {
                string file=Environment.GetEnvironmentVariable("ROA_URBAN_PRODUCER_DIAG_REQUEST"),output=Environment.GetEnvironmentVariable("ROA_URBAN_PRODUCER_DIAG_OUT");Need(!string.IsNullOrEmpty(file)&&!string.IsNullOrEmpty(output),"Explicit external diagnostic paths required");file=Path.GetFullPath(file);output=Path.GetFullPath(output);Need(!File.Exists(output),"Diagnostic output already exists");
                var request=JObject.Parse(File.ReadAllText(file));Need(request.Value<string>("schema")=="roa.urbanNativeBearingGeometryRequest.v1","Wrong bounded diagnostic source request");string requestSHA=Hash(file);
                var result=new JObject{{"schema","roa.urbanProducerCollisionDiagnostic.v1"},{"requestSHA256",requestSHA},{"municipal",Municipal(request)},{"cistern",Cistern(request)},{"sourceGeometryAccepted",false},{"nativeContactAccepted",false},{"worldAccepted",false}};
                Need(Hash(file)==requestSHA,"Diagnostic source request changed");File.WriteAllText(output,result.ToString(Newtonsoft.Json.Formatting.None)+"\n");Debug.Log("[URBAN PRODUCER COLLISION DIAGNOSTIC] Completed 14 municipal references and one cistern; no acceptance.");if(Application.isBatchMode)EditorApplication.Exit(0);
            }
            catch(Exception e){Debug.LogException(e);if(Application.isBatchMode)EditorApplication.Exit(1);else throw;}
        }
    }
}
#endif
