#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using Kromka;
using Kromka.Authoring;
using Kromka.EditorTools;
using RealmOfAshes.World;
using UnityEditor.SceneManagement;
using UnityEditor;
using UnityEngine;
namespace RealmOfAshes.EditorTools
{
    public static class RoaRetirementLiteralFixture
    {
        public static void Run()
        {
            try
            {
                string output=Environment.GetEnvironmentVariable("ROA_RETIREMENT_LITERAL_FIXTURE_OUT");
                if(string.IsNullOrEmpty(output)||File.Exists(output))throw new InvalidOperationException("New explicit retirement literal fixture output required");
                string fixtureRepo=Path.GetFullPath(Path.Combine(Application.dataPath,"../.."));
                if(!Path.IsPathRooted(output)||Path.GetFullPath(output).StartsWith(fixtureRepo+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))throw new InvalidOperationException("External retirement fixture output required");
                string repo=Path.GetFullPath(Path.Combine(Application.dataPath,"../..")),file=Path.Combine(repo,"data/zones/authored/z_09_13.json");var source=JObject.Parse(File.ReadAllText(file));var retired=RoaCanonicalSourceTransforms.AuthoredRetiredObjects(source);
                if(!retired.Keys.OrderBy(x=>x,StringComparer.Ordinal).SequenceEqual(new[]{"s32_b1","s32_b2"}))throw new InvalidOperationException("Actual two canonical literal rows not accepted");
                if(!RoaCanonicalSourceTransforms.SameCanonicalValue(JToken.Parse("{\"x\":1,\"a\":[0.0,2.792]}"),JToken.Parse("{\"a\":[0,2.792],\"x\":1.0}")))throw new InvalidOperationException("Finite numeric semantic equality differs");
                if(RoaCanonicalSourceTransforms.SameCanonicalValue(JToken.Parse("{\"x\":1}"),JToken.Parse("{\"x\":1,\"extra\":0}"))||RoaCanonicalSourceTransforms.SameCanonicalValue(JToken.Parse("[1,2]"),JToken.Parse("[2,1]")))throw new InvalidOperationException("Keyset/array identity weakened");
                var bad=(JObject)source.DeepClone();var decision=(JObject)bad["surfaceSource"]["authoredObjectRetirements"][0];decision["canonicalObjectJSON"]=decision.Value<string>("canonicalObjectJSON")+" ";bool literalHold=false;try{RoaCanonicalSourceTransforms.AuthoredRetiredObjects(bad);}catch(InvalidOperationException){literalHold=true;}if(!literalHold)throw new InvalidOperationException("Literal SHA mutation accepted");
                bad=(JObject)source.DeepClone();((JArray)bad["surfaceSource"]["removedObjects"]).OfType<JObject>().Single(r=>r.Value<string>("id")=="s32_b2")["scale"]["x"]=1.001;bool trsHold=false;try{RoaCanonicalSourceTransforms.AuthoredRetiredObjects(bad);}catch(InvalidOperationException){trsHold=true;}if(!trsHold)throw new InvalidOperationException("Archived real source TRS mutation accepted");
                // Genuine current saved imported prop, restored canonical pose;
                // this is transient identity validation, never a scene-save claim.
                EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.ScenePath("z_09_13"));var location=UnityEngine.Object.FindFirstObjectByType<RoaUnityLocationScene>();if(location?.GroundRenderer==null)throw new InvalidOperationException("Actual native z09 source scene unavailable");RoaSectorSurface.RestoreSource(location.GroundRenderer);
                var markers=location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true);var actual=markers.Single(m=>m.StableObjectId=="s32_b2");RoaCanonicalSourceTransforms.ValidateRetiredNativeRoot(actual,retired["s32_b2"]);
                var child=new GameObject("ExplicitFunctionalChildNegative");child.transform.SetParent(actual.transform,false);child.AddComponent<KromkaSpawnAuthoring>();bool childHold=false;try{RoaCanonicalSourceTransforms.ValidateRetiredNativeRoot(actual,retired["s32_b2"]);}catch(InvalidOperationException){childHold=true;}finally{UnityEngine.Object.DestroyImmediate(child);}if(!childHold)throw new InvalidOperationException("Retirement would delete an active functional child");
                child=new GameObject("ExplicitDormantFunctionalChildNegative");child.transform.SetParent(actual.transform,false);child.AddComponent<KromkaSpawnAuthoring>();child.SetActive(false);bool dormantHold=false;try{RoaCanonicalSourceTransforms.ValidateRetiredNativeRoot(actual,retired["s32_b2"]);}catch(InvalidOperationException){dormantHold=true;}finally{UnityEngine.Object.DestroyImmediate(child);}if(!dormantHold)throw new InvalidOperationException("Retirement would delete a dormant functional child");
                child=new GameObject("FunctionalChildBelowInactiveRetiredRootNegative");child.transform.SetParent(actual.transform,false);child.AddComponent<KromkaSpawnAuthoring>();bool rootWasActive=actual.gameObject.activeSelf;actual.gameObject.SetActive(false);bool inactiveRootHold=false;try{RoaCanonicalSourceTransforms.ValidateRetiredNativeRoot(actual,retired["s32_b2"]);}catch(InvalidOperationException){inactiveRootHold=true;}finally{actual.gameObject.SetActive(rootWasActive);UnityEngine.Object.DestroyImmediate(child);}if(!inactiveRootHold)throw new InvalidOperationException("Retirement would delete a functional child hidden by an inactive root");
                child=new GameObject("OtherCanonicalObjectNegative");child.transform.SetParent(actual.transform,false);child.AddComponent<KromkaPlacedObjectAuthoring>().Configure("fixture_other_canonical","barrelCluster","cover",Array.Empty<string>(),true,true,true);bool nestedHold=false;try{RoaCanonicalSourceTransforms.ValidateRetiredNativeRoot(actual,retired["s32_b2"]);}catch(InvalidOperationException){nestedHold=true;}finally{UnityEngine.Object.DestroyImmediate(child);}if(!nestedHold)throw new InvalidOperationException("Retirement would delete another canonical object");
                var stale=new RoaSectorSurface.Profile{placements=new[]{new RoaSectorSurface.Placement{id="s32_b2",remove=false}}};bool staleHold=false;try{RoaSectorSurfaceBaker.RestoreArchivedOptionalObjects(location,stale,(JObject)source.DeepClone(),file);}catch(InvalidOperationException e){staleHold=e.Message.Contains("Stale placement");}if(!staleHold)throw new InvalidOperationException("Late placement could resurrect retired source ID");
                var preserved=markers.Where(m=>!retired.ContainsKey(m.StableObjectId)).Select(m=>m.GetEntityId()).ToHashSet();RoaCanonicalSourceTransforms.Apply(location,source);var remaining=location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true);if(remaining.Any(m=>retired.ContainsKey(m.StableObjectId))||!preserved.SetEquals(remaining.Select(m=>m.GetEntityId())))throw new InvalidOperationException("Retirement removed a nonretired native instance or preserved retired root");
                var sourceBindings=new JArray();foreach(string dependency in new[]{file,Path.Combine(Application.dataPath,"Editor/RoaCanonicalSourceTransforms.cs"),Path.Combine(Application.dataPath,"Editor/RoaSectorSurfaceBaker.cs"),Path.Combine(Application.dataPath,"Editor/RoaRetirementLiteralFixture.cs"),Path.Combine(Application.dataPath,"..",KromkaLocationSceneCatalog.ScenePath("z_09_13"))})
                {
                    string absolute=Path.GetFullPath(dependency);using(var hash=System.Security.Cryptography.SHA256.Create())sourceBindings.Add(new JObject{{"file",absolute},{"sha256",BitConverter.ToString(hash.ComputeHash(File.ReadAllBytes(absolute))).Replace("-","").ToLowerInvariant()}});
                }
                var proof=new JObject{{"schema","roa.actualRetirementLiteralFixture.v1"},{"status","PASS"},{"actualUnityFixture",true},{"actualSourceDefinition",file},{"retiredObjectIds",new JArray(retired.Keys.OrderBy(x=>x,StringComparer.Ordinal))},{"cases",new JArray("actual-two-source-literals", "finite-numeric-semantic-equality", "keyset-and-array-identity", "literal-byte-mutation-reject", "archived-TRS-mutation-reject", "actual-saved-native-root-identity", "active-functional-child-reject", "dormant-functional-child-reject", "functional-child-under-inactive-root-reject", "other-canonical-object-reject", "stale-placement-resurrection-reject", "transient-retirement-preserves-other-native-instances")},{"sourceBindings",sourceBindings},{"savedNativeAbsenceAccepted",false},{"productionWorldAccepted",false}};
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output)));using(var stream=new FileStream(output,FileMode.CreateNew,FileAccess.Write))using(var writer=new StreamWriter(stream))writer.Write(proof.ToString());
                Debug.Log("[RETIREMENT LITERAL] PASS actual two Node literals SHA + archived numeric semantics + dormant functional child protection; saved native absence pending");EditorApplication.Exit(0);
            }
            catch(Exception error){Debug.LogException(error);EditorApplication.Exit(1);}
        }
    }
}
#endif
