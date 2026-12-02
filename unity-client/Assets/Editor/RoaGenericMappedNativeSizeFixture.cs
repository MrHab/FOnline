#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Kromka;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.Compilation;
using UnityEngine;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    public static class RoaGenericMappedNativeSizeFixture
    {
        private static void Need(bool value,string reason){if(!value)throw new InvalidOperationException(reason);}
        private static string Hash(string path){using(var h=SHA256.Create())return BitConverter.ToString(h.ComputeHash(File.ReadAllBytes(path))).Replace("-","").ToLowerInvariant();}
        private static void Near(float a,float b,float tolerance,string reason){Need(Mathf.Abs(a-b)<=tolerance,reason+" "+a+" vs "+b);}
        private static Bounds Visible(Transform root)
        {
            var rs=root.GetComponentsInChildren<Renderer>(true).Where(r=>r.enabled&&!r.forceRenderingOff&&r.gameObject.activeInHierarchy).ToArray();
            Need(rs.Length>0,"No actual active imported renderers");Bounds b=rs[0].bounds;foreach(var r in rs)b.Encapsulate(r.bounds);return b;
        }
        private static string Key(Transform part,Transform root)
        {
            var names=new List<string>();for(var at=part;at!=root;at=at.parent){Need(at!=null,"Imported part outside mapped visual");names.Add(at.name+"#"+at.GetSiblingIndex());}names.Reverse();return string.Join("/",names);
        }
        private static void Parts(Transform visual,GameObject mapped)
        {
            var actual=visual.GetComponentsInChildren<MeshFilter>(true);var expected=mapped.GetComponentsInChildren<MeshFilter>(true);
            Need(actual.Length>0&&actual.Length==expected.Length,"Imported part inventory changed");
            foreach(var part in actual)
            {
                var matches=expected.Where(q=>Key(q.transform,mapped.transform)==Key(part.transform,visual)).ToArray();
                Need(matches.Length==1&&part.sharedMesh!=null&&part.sharedMesh==matches[0].sharedMesh,"Imported part path/mesh changed");
                var a=RoaApocalypseVisuals.ImportedPartMatrix(part.transform,visual);var b=RoaApocalypseVisuals.ImportedPartMatrix(matches[0].transform,mapped.transform);
                for(int i=0;i<16;i++)Near(a[i],b[i],.00002f,"Imported part local matrix changed");
            }
        }
        private static bool HasImportedSourceAsset(GameObject visual,GameObject mapped,string zoneAsset,string mappedAsset)
        {
            // A recovered prefab can flatten its nested imported instance. Unity then
            // reports the recovered prefab, not the FBX, as the visual's source object.
            // Bind the serialized dependency and every actual imported part instead.
            string importedGuid=AssetDatabase.AssetPathToGUID(mappedAsset);
            Need(!string.IsNullOrEmpty(importedGuid)&&
                AssetDatabase.GetDependencies(zoneAsset,true).Any(path=>
                    string.Equals(AssetDatabase.AssetPathToGUID(path),importedGuid,StringComparison.OrdinalIgnoreCase)),
                "Recovered authored prefab does not depend on exact imported palette asset");
            Parts(visual.transform,mapped);
            var actual=visual.GetComponentsInChildren<MeshFilter>(true);
            var expected=mapped.GetComponentsInChildren<MeshFilter>(true);
            foreach(var part in actual)
            {
                var source=expected.Single(q=>Key(q.transform,mapped.transform)==Key(part.transform,visual.transform));
                Need(part.sharedMesh!=null&&part.sharedMesh==source.sharedMesh&&
                    !string.IsNullOrEmpty(AssetDatabase.GetAssetPath(part.sharedMesh)),
                    "Recovered imported part mesh lacks exact palette identity");
            }
            return true;
        }
        private static void Reject(Action action,string reason)
        {
            bool rejected=false;try{action();}catch(InvalidOperationException){rejected=true;}Need(rejected,"Invalid imported part accepted: "+reason);
        }
        private static Vector3 Point(JToken row){return new Vector3(row.Value<float>("x"),row.Value<float>("y"),row.Value<float>("z"));}
        private static int CompiledInputs(JObject request)
        {
            string assets=Path.GetFullPath(Application.dataPath)+Path.DirectorySeparatorChar;
            string project=Path.GetFullPath(Path.Combine(Application.dataPath,".."));
            var names=new HashSet<string>(new[]{typeof(RoaApocalypseVisuals).Assembly.GetName().Name,typeof(RoaGenericMappedNativeSizeFixture).Assembly.GetName().Name},StringComparer.Ordinal);
            var found=new HashSet<string>(StringComparer.Ordinal);var files=new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach(var assembly in CompilationPipeline.GetAssemblies(AssembliesType.Editor))if(names.Contains(assembly.name))
            {
                found.Add(assembly.name);
                foreach(string source in assembly.sourceFiles)
                {
                    string full=Path.GetFullPath(Path.IsPathRooted(source)?source:Path.Combine(project,source));
                    Need(full.StartsWith(assets,StringComparison.OrdinalIgnoreCase)&&File.Exists(full),"Actual compiled source escapes/missing from Assets: "+full);
                    Need(File.Exists(full+".meta"),"Actual compiled source meta missing: "+full);
                    files.Add(full);files.Add(full+".meta");
                }
            }
            Need(found.SetEquals(names)&&files.Count>2,"Actual runtime/editor compilation closure missing");
            foreach(string file in files)
            {
                var rows=((JArray)request["bindings"]).OfType<JObject>().Where(q=>string.Equals(Path.GetFullPath(q.Value<string>("file")),file,StringComparison.OrdinalIgnoreCase)).ToArray();
                Need(rows.Length==1&&Hash(file)==rows[0].Value<string>("sha256"),"Compiled source or meta not uniquely bound: "+file);
            }
            return files.Count;
        }
        private static void Pose(Transform root,JObject row,bool canonicalSourcePosition)
        {
            root.position=Point(canonicalSourcePosition?row["surfaceSourcePosition"]??row["position"]:row["position"]);root.rotation=Quaternion.Euler(Point(row["rotation"])*Mathf.Rad2Deg);root.localScale=Point(row["scale"]);
        }
        private static JObject Prove(JObject request)
        {
            string source=request.Value<string>("sourceFile"),id=request.Value<string>("objectId");
            Need(id=="s37_r2"&&File.Exists(source)&&Hash(source)==request.Value<string>("sourceSHA256"),"Wrong genuine rubble source binding");
            var doc=JObject.Parse(File.ReadAllText(source));var current=((JArray)doc["objects"]).OfType<JObject>().Single(r=>r.Value<string>("id")==id);
            var archived=((JArray)doc["surfaceSource"]["removedObjects"]).OfType<JObject>().Single(r=>r.Value<string>("id")==id);
            Need(current.Value<string>("model")==archived.Value<string>("model")&&current.Value<string>("prefab")==archived.Value<string>("prefab"),"Archived/current model or prefab differs");
            var entry=JsonConvert.DeserializeObject<LocationObject>(current.ToString(Formatting.None));
            Need(entry!=null&&entry.Model==current.Value<string>("model")&&entry.Prefab==current.Value<string>("prefab"),"Source/entry identity differs");
            var kit=RoaZoneKitCatalog.Instance;Need(kit!=null,"Current ZoneKit missing");var zonePrefab=kit.Find(entry.Prefab);Need(zonePrefab!=null,"Actual recovered ZoneKit prefab missing");
            var mapped=RoaApocalypseModels.EnvironmentForSource(entry.Prefab,entry.Model);Need(mapped!=null,"Current exact authored imported prefab missing");
            string zoneAsset=AssetDatabase.GetAssetPath(zonePrefab),mappedAsset=AssetDatabase.GetAssetPath(mapped);
            Need(!string.IsNullOrEmpty(zoneAsset)&&!string.IsNullOrEmpty(mappedAsset),"ZoneKit/imported assets not serialized");
            GameObject holder=null;RoaZoneAssembler assembler=null;
            try
            {
                holder=new GameObject("ActualGenericMappedNativeSizeFixture");
                var raw=Object.Instantiate(zonePrefab,holder.transform);Pose(raw.transform,current,true);
                Transform visual=raw.transform.Find(RoaApocalypseVisuals.ChildName);Need(visual!=null,"Actual ZoneKit has no mapped visual child");
                Need(raw.GetComponentsInChildren<RoaApocalypseNativeScale>(true).Length==0,"Fixture must cover absent native-size component");
                Need((raw.transform.localScale-Vector3.one).sqrMagnitude>.000001f,"Fixture source root is not scaled");
                Bounds original=Visible(visual);Matrix4x4 sourceRoot=raw.transform.localToWorldMatrix;
                var rootColliders=raw.GetComponentsInChildren<Collider>(true).Where(c=>c.enabled&&!c.isTrigger&&!c.transform.IsChildOf(visual)).ToArray();
                var colliderBounds=rootColliders.Select(c=>c.bounds).ToArray();
                bool changed=RoaApocalypseVisuals.EnsureRecoveredMappedNativePose(raw.transform,entry.Model,entry.Prefab);
                Need(changed,"Real imported visual was already native-sized before source repair");
                Near((visual.lossyScale-mapped.transform.localScale).magnitude,0,.00001f,"Imported native scale changed");
                Bounds fixedBounds=Visible(visual);Near(fixedBounds.min.y,original.min.y,.00002f,"Visible source-ground contact shifted");
                Near(fixedBounds.center.x,original.center.x,.00002f,"Visible source X center shifted");Near(fixedBounds.center.z,original.center.z,.00002f,"Visible source Z center shifted");
                for(int i=0;i<16;i++)Near(raw.transform.localToWorldMatrix[i],sourceRoot[i],.00002f,"Source root TRS changed");
                for(int i=0;i<rootColliders.Length;i++)
                {
                    Near(rootColliders[i].bounds.center.x,colliderBounds[i].center.x,.00002f,"Gameplay collider X changed");
                    Near(rootColliders[i].bounds.center.y,colliderBounds[i].center.y,.00002f,"Gameplay collider Y changed");
                    Near(rootColliders[i].bounds.center.z,colliderBounds[i].center.z,.00002f,"Gameplay collider Z changed");
                    Near((rootColliders[i].bounds.size-colliderBounds[i].size).magnitude,0,.00002f,"Gameplay collider size changed");
                }
                Parts(visual,mapped);
                Vector3 visualLocal=visual.localPosition,visualScale=visual.localScale;raw.SetActive(false);
                Need(!RoaApocalypseVisuals.EnsureRecoveredMappedNativePose(raw.transform,entry.Model,entry.Prefab)&&visual.localPosition==visualLocal&&visual.localScale==visualScale,"Inactive repeat changed imported pose");raw.SetActive(true);
                var first=visual.GetComponentsInChildren<MeshFilter>(true).First();
                var extra=new GameObject("UnexpectedImportedChild");extra.transform.SetParent(visual,false);extra.AddComponent<MeshFilter>().sharedMesh=first.sharedMesh;
                Reject(()=>RoaApocalypseVisuals.EnsureRecoveredMappedNativePose(raw.transform,entry.Model,entry.Prefab),"extra child");Object.DestroyImmediate(extra);
                Mesh prior=first.sharedMesh;var wrong=GameObject.CreatePrimitive(PrimitiveType.Cube);first.sharedMesh=wrong.GetComponent<MeshFilter>().sharedMesh;
                Reject(()=>RoaApocalypseVisuals.EnsureRecoveredMappedNativePose(raw.transform,entry.Model,entry.Prefab),"wrong mesh");first.sharedMesh=prior;Object.DestroyImmediate(wrong);
                Parts(visual,mapped);
                Object.DestroyImmediate(raw);
                var producerRaw=Object.Instantiate(zonePrefab,holder.transform);Pose(producerRaw.transform,current,false);
                Matrix4x4 producerRoot=producerRaw.transform.localToWorldMatrix;Bounds producerOriginal=Visible(producerRaw.transform.Find(RoaApocalypseVisuals.ChildName));
                Object.DestroyImmediate(producerRaw);
                assembler=holder.AddComponent<RoaZoneAssembler>();var placed=assembler.Place(kit,entry,holder.transform);
                Need(placed!=null,"Actual RoaZoneAssembler.Place failed");var actualVisual=placed.transform.Find(RoaApocalypseVisuals.ChildName);
                Need(actualVisual!=null,"Actual producer omitted mapped visual");Parts(actualVisual,mapped);
                var actualBoxes=placed.GetComponents<BoxCollider>().Where(b=>b.enabled&&!b.isTrigger).ToArray();
                int requiredBoxes=string.Equals(entry.Collision,"solid",StringComparison.OrdinalIgnoreCase)?(entry.CollisionParts?.Count??0):0;
                Need(actualBoxes.Length==requiredBoxes,"Actual authored collision-part inventory differs");
                var actualBounds=actualBoxes.Select(b=>b.bounds).ToArray();
                Need(!RoaApocalypseVisuals.EnsureRecoveredMappedNativePose(placed.transform,entry.Model,entry.Prefab),"Actual producer is not idempotently native-sized");
                for(int i=0;i<actualBoxes.Length;i++)
                {
                    Near((actualBoxes[i].bounds.center-actualBounds[i].center).magnitude,0,.00002f,"Actual gameplay collision moved");
                    Near((actualBoxes[i].bounds.size-actualBounds[i].size).magnitude,0,.00002f,"Actual gameplay collision resized");
                }
                Near((actualVisual.lossyScale-mapped.transform.localScale).magnitude,0,.00001f,"Actual producer changed imported scale");
                for(int i=0;i<16;i++)Near(placed.transform.localToWorldMatrix[i],producerRoot[i],.00002f,"Actual producer changed source TRS");
                Bounds produced=Visible(actualVisual);Near(produced.min.y,producerOriginal.min.y,.00002f,"Actual producer changed visible ground");
                Near(produced.center.x,producerOriginal.center.x,.00002f,"Actual producer changed visual X center");Near(produced.center.z,producerOriginal.center.z,.00002f,"Actual producer changed visual Z center");
                return new JObject{["schema"]="roa.genericMappedNativeSizeFixture.v527",["zoneId"]=request.Value<string>("zoneId"),["objectId"]=id,["model"]=entry.Model,["zoneKitPrefabAsset"]=zoneAsset,["mappedImportedAsset"]=mappedAsset,["sourceSHA256"]=Hash(source),["sourceRootTRSPreserved"]=true,["authoredGameplayColliderParts"]=actualBoxes.Length,["enabledGameplayColliderBoundsPreserved"]=true,["completeImportedPartIdentityPreserved"]=true,["mappedNativeWorldScalePreserved"]=true,["sourceGroundAndCentrePreserved"]=true,["inactiveRepeatIdempotent"]=true,["wrongPartAndMeshRejected"]=true,["actualZoneAssemblerPlaced"]=true,["nativeGeometryCapturePending"]=true,["savedSceneChanged"]=false};
            }
            finally{if(assembler!=null)assembler.ReleaseAll();if(holder!=null)Object.DestroyImmediate(holder);}
        }
        private static JObject ProveAuthoredPrefabAlias(JObject request,JObject alias)
        {
            string source=alias.Value<string>("sourceFile"),id=alias.Value<string>("objectId");
            Need(id=="bank_vault"&&File.Exists(source)&&Hash(source)==alias.Value<string>("sourceSHA256"),
                "Wrong genuine authored-prefab alias source binding");
            var bound=((JArray)request["bindings"]).OfType<JObject>()
                .Where(b=>string.Equals(Path.GetFullPath(b.Value<string>("file")),Path.GetFullPath(source),StringComparison.OrdinalIgnoreCase)).ToArray();
            Need(bound.Length==1&&bound[0].Value<string>("sha256")==alias.Value<string>("sourceSHA256"),
                "Authored-prefab alias source absent from compiled/native request bindings");
            var doc=JObject.Parse(File.ReadAllText(source));
            var row=((JArray)doc["objects"]).OfType<JObject>().Single(r=>r.Value<string>("id")==id);
            Need(row.Value<string>("model")=="storageChest"&&row.Value<string>("prefab")=="storage_chest",
                "Genuine authored model/prefab alias changed");
            var entry=JsonConvert.DeserializeObject<LocationObject>(row.ToString(Formatting.None));
            Need(entry!=null&&entry.Model=="storageChest"&&entry.Prefab=="storage_chest",
                "Authored-prefab alias entry does not deserialize exactly");
            var kit=RoaZoneKitCatalog.Instance;Need(kit!=null,"Current ZoneKit missing");
            var zonePrefab=kit.Find(entry.Prefab);
            var mapped=RoaApocalypseModels.EnvironmentForSource(entry.Prefab,entry.Model);
            var collidingAlias=RoaApocalypseModels.EnvironmentForSource("storageChest",entry.Model);
            Need(zonePrefab!=null&&mapped!=null&&collidingAlias!=null&&mapped!=collidingAlias,
                "Both distinct exact palette aliases and the authored recovered prefab are required");
            Need(RoaApocalypseModels.EnvironmentForSource("missing_exact_storage_chest",entry.Model)==null,
                "Unknown explicit prefab key silently fell back to the model/category");
            string zoneAsset=AssetDatabase.GetAssetPath(zonePrefab),mappedAsset=AssetDatabase.GetAssetPath(mapped);
            string aliasAsset=AssetDatabase.GetAssetPath(collidingAlias);
            Need(!string.IsNullOrEmpty(zoneAsset)&&!string.IsNullOrEmpty(mappedAsset)&&
                !string.IsNullOrEmpty(aliasAsset)&&mappedAsset!=aliasAsset,
                "Genuine distinct imported palette assets are unavailable");
            GameObject holder=null;RoaZoneAssembler assembler=null;
            try
            {
                holder=new GameObject("ActualAuthoredPrefabAliasFixture");
                var raw=Object.Instantiate(zonePrefab,holder.transform);Pose(raw.transform,row,true);
                var visual=raw.transform.Find(RoaApocalypseVisuals.ChildName);
                Need(visual!=null,"Genuine recovered storage visual missing");
                Need(HasImportedSourceAsset(visual.gameObject,mapped,zoneAsset,mappedAsset),
                    "Recovered visual does not originate in exact authored prefab palette asset");
                Parts(visual,mapped);
                var before=Visible(visual);var rootMatrix=raw.transform.localToWorldMatrix;
                var rootColliders=raw.GetComponentsInChildren<Collider>(true)
                    .Where(c=>c.enabled&&!c.isTrigger&&!c.transform.IsChildOf(visual)).ToArray();
                var colliderBounds=rootColliders.Select(c=>c.bounds).ToArray();
                RoaApocalypseVisuals.EnsureRecoveredMappedNativePose(raw.transform,entry.Model,entry.Prefab);
                Parts(visual,mapped);
                Need((visual.lossyScale-mapped.transform.localScale).magnitude<=.00001f,
                    "Authored storage imported model native size changed");
                var after=Visible(visual);
                Near(after.min.y,before.min.y,.00002f,"Authored storage visual ground changed");
                Near(after.center.x,before.center.x,.00002f,"Authored storage X center changed");
                Near(after.center.z,before.center.z,.00002f,"Authored storage Z center changed");
                for(int i=0;i<16;i++)Near(raw.transform.localToWorldMatrix[i],rootMatrix[i],.00002f,
                    "Authored storage source TRS changed");
                for(int i=0;i<rootColliders.Length;i++)
                {
                    Near((rootColliders[i].bounds.center-colliderBounds[i].center).magnitude,0,.00002f,
                        "Authored storage gameplay collider moved");
                    Near((rootColliders[i].bounds.size-colliderBounds[i].size).magnitude,0,.00002f,
                        "Authored storage gameplay collider resized");
                }
                Vector3 localPosition=visual.localPosition,localScale=visual.localScale;
                raw.SetActive(false);
                Need(!RoaApocalypseVisuals.EnsureRecoveredMappedNativePose(raw.transform,entry.Model,entry.Prefab)
                    &&visual.localPosition==localPosition&&visual.localScale==localScale,
                    "Inactive exact-prefab repeat was not idempotent");
                raw.SetActive(true);
                Reject(()=>RoaApocalypseVisuals.EnsureRecoveredMappedNativePose(raw.transform,entry.Model,"storageChest"),
                    "wrong explicit palette alias selected over authored prefab");
                Reject(()=>RoaApocalypseVisuals.EnsureRecoveredMappedNativePose(raw.transform,entry.Model,"missing_exact_storage_chest"),
                    "unknown explicit palette alias silently accepted");
                Need(visual.localPosition==localPosition&&visual.localScale==localScale,
                    "Rejected alias changed imported pose");
                Parts(visual,mapped);
                Object.DestroyImmediate(raw);
                var producerRaw=Object.Instantiate(zonePrefab,holder.transform);Pose(producerRaw.transform,row,false);
                Matrix4x4 producerRoot=producerRaw.transform.localToWorldMatrix;
                Bounds producerBefore=Visible(producerRaw.transform.Find(RoaApocalypseVisuals.ChildName));
                Object.DestroyImmediate(producerRaw);
                assembler=holder.AddComponent<RoaZoneAssembler>();
                var placed=assembler.Place(kit,entry,holder.transform);
                Need(placed!=null,"Actual ZoneAssembler omitted authored storage entry");
                var producedVisual=placed.transform.Find(RoaApocalypseVisuals.ChildName);
                Need(producedVisual!=null,"Actual ZoneAssembler omitted imported storage visual");
                Parts(producedVisual,mapped);
                var boxes=placed.GetComponents<BoxCollider>().Where(b=>b.enabled&&!b.isTrigger).ToArray();
                Need(boxes.Length==(entry.CollisionParts?.Count??0),
                    "Authored storage gameplay collision parts changed");
                var producerColliderBounds=boxes.Select(b=>b.bounds).ToArray();
                Need(!RoaApocalypseVisuals.EnsureRecoveredMappedNativePose(placed.transform,entry.Model,entry.Prefab),
                    "Actual producer did not already resolve authored exact prefab idempotently");
                for(int i=0;i<boxes.Length;i++)
                {
                    Near((boxes[i].bounds.center-producerColliderBounds[i].center).magnitude,0,.00002f,
                        "Actual producer storage gameplay collider moved on repeat");
                    Near((boxes[i].bounds.size-producerColliderBounds[i].size).magnitude,0,.00002f,
                        "Actual producer storage gameplay collider resized on repeat");
                }
                Need((producedVisual.lossyScale-mapped.transform.localScale).magnitude<=.00001f,
                    "Actual producer changed authored imported size");
                for(int i=0;i<16;i++)Near(placed.transform.localToWorldMatrix[i],producerRoot[i],.00002f,
                    "Actual producer changed storage source TRS");
                var produced=Visible(producedVisual);
                Near(produced.min.y,producerBefore.min.y,.00002f,"Producer storage visual ground changed");
                Near(produced.center.x,producerBefore.center.x,.00002f,"Producer storage visual X center changed");
                Near(produced.center.z,producerBefore.center.z,.00002f,"Producer storage visual Z center changed");
                return new JObject{["schema"]="roa.authoredPrefabAliasProof.v1",["objectId"]=id,
                    ["model"]=entry.Model,["prefab"]=entry.Prefab,["zoneKitPrefabAsset"]=zoneAsset,
                    ["authoredImportedAsset"]=mappedAsset,["collidingModelAliasAsset"]=aliasAsset,
                    ["authoredImportedGuid"]=AssetDatabase.AssetPathToGUID(mappedAsset),
                    ["collidingModelAliasGuid"]=AssetDatabase.AssetPathToGUID(aliasAsset),
                    ["sourceSHA256"]=Hash(source),["sourceTRSPreserved"]=true,
                    ["sourceGroundAndCentrePreserved"]=true,["completeImportedPartIdentityPreserved"]=true,
                    ["gameplayColliderParts"]=boxes.Length,["gameplayColliderBoundsPreserved"]=true,
                    ["wrongExplicitAndUnknownAliasRejected"]=true,["inactiveRepeatIdempotent"]=true,
                    ["actualZoneAssemblerPlaced"]=true,["savedSceneChanged"]=false};
            }
            finally{if(assembler!=null)assembler.ReleaseAll();if(holder!=null)Object.DestroyImmediate(holder);}
        }
        public static void RunThenCapture()
        {
            try
            {
                string requestFile=Environment.GetEnvironmentVariable("ROA_NATIVE_SIZE_FIXTURE_REQUEST");
                Need(!string.IsNullOrEmpty(requestFile)&&File.Exists(requestFile),"Explicit native-size fixture request required");
                string requestSHA=Environment.GetEnvironmentVariable("ROA_NATIVE_SIZE_FIXTURE_REQUEST_SHA256");
                Need(!string.IsNullOrEmpty(requestSHA)&&Hash(requestFile)==requestSHA,"Native-size fixture request changed");
                var request=JObject.Parse(File.ReadAllText(requestFile));Need(request.Value<string>("schema")=="roa.genericMappedNativeSizeFixtureRequest.v1","Native-size request schema differs");
                foreach(JObject b in (JArray)request["bindings"])Need(Hash(b.Value<string>("file"))==b.Value<string>("sha256"),"Native-size fixture input changed: "+b.Value<string>("file"));
                int compilationInputs=CompiledInputs(request);
                string capture=Environment.GetEnvironmentVariable("ROA_URBAN_BEARING_GEOMETRY_REQUEST");
                Need(!string.IsNullOrEmpty(capture)&&Path.GetFullPath(capture)==Path.GetFullPath(request.Value<string>("captureRequestFile"))&&Hash(capture)==request.Value<string>("captureRequestSHA256"),"Full actual native geometry request differs");
                string output=request.Value<string>("output");Need(!string.IsNullOrEmpty(output)&&!File.Exists(output),"New external native-size fixture output required");
                var report=Prove(request);
                if(request["authoredPrefabAlias"] is JObject authoredPrefabAlias)
                    report["actualAuthoredPrefabAliasProof"]=ProveAuthoredPrefabAlias(request,authoredPrefabAlias);
                report["requestSHA256"]=requestSHA;report["actualCompiledSourceAndMetaInputs"]=compilationInputs;
                File.WriteAllText(output,report.ToString(Formatting.None)+"\n",new System.Text.UTF8Encoding(false));
                RoaMunicipalAppearanceBodyGeometryProbe.Capture();
                RoaUrbanNativeBearingGeometryProbe.Run();
            }
            catch(Exception e){Debug.LogException(e);if(Application.isBatchMode)EditorApplication.Exit(1);else throw;}
        }
    }
}
#endif
