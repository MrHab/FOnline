#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Kromka.Authoring;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using UnityEngine;

namespace RealmOfAshes.EditorTools
{
    // Explicit known producer semantics. No generic city-assembly exemption.
    internal sealed class RoaNativeBearingSemantics
    {
        private readonly JObject table,appearance,measurement,municipalRadioVisualSnapshot;private readonly string tableSHA,appearanceSHA,measurementSHA,producerSHA;
        private readonly HashSet<string> currentFittedBoundaryIds=new HashSet<string>(StringComparer.Ordinal);
        private readonly JObject backedBoundarySourceSuccessor;
        private static void Need(bool ok,string text){if(!ok)throw new InvalidOperationException("Native bearing semantic HOLD: "+text);}
        private static Vector3 V(JToken t)=>new Vector3(t.Value<float>("x"),t.Value<float>("y"),t.Value<float>("z"));
        private static JObject JV(Vector3 v)=>new JObject{{"x",v.x},{"y",v.y},{"z",v.z}};
        internal RoaNativeBearingSemantics(JObject context,Func<JObject,string> bound,string definitionFile,string zoneId,string locationId,JObject originalMunicipalRadioVisual=null)
        {
            Need(context?.Value<string>("schema")=="roa.nativeBearingSemanticsContext.v1","unknown context");
            string tf=bound(context["urbanSupports"] as JObject),af=bound(context["appearanceRecipe"] as JObject),mf=bound(context["nativeMeasurement"] as JObject),pf=bound(context["appearanceProducer"] as JObject),nf=bound(context["nativeCatalog"] as JObject);
            measurement=JObject.Parse(File.ReadAllText(mf));table=JObject.Parse(File.ReadAllText(tf));appearance=JObject.Parse(File.ReadAllText(af));tableSHA=context["urbanSupports"].Value<string>("sha256");appearanceSHA=context["appearanceRecipe"].Value<string>("sha256");measurementSHA=context["nativeMeasurement"].Value<string>("sha256");producerSHA=context["appearanceProducer"].Value<string>("sha256");
            Need(table.Value<string>("nativeMeasurementSHA256")==measurementSHA,"actual native measurement binding differs");
            Need(table.Value<string>("nativeCatalogSourceHash")==JObject.Parse(File.ReadAllText(nf)).Value<string>("sourceHash"),"native catalog source differs");
            var city=((JArray)table["cities"]).OfType<JObject>().Single(c=>c.Value<string>("zoneId")==zoneId&&c.Value<string>("locationId")==locationId);
            string canonicalSHA=SemanticFileHash(definitionFile);
            if(city.Value<string>("sourceSHA256")!=canonicalSHA)
            {
                backedBoundarySourceSuccessor=context["backedBoundarySourceSuccessor"] as JObject;
                foreach(string id in ValidateCurrentBackedBoundarySource(backedBoundarySourceSuccessor,bound,definitionFile,zoneId,locationId,city.Value<string>("sourceSHA256")))currentFittedBoundaryIds.Add(id);
            }
            Need(appearance.Value<string>("schema")=="roa.cityAppearance.v1"&&appearance.Value<string>("id")==locationId,"appearance owner differs");
            municipalRadioVisualSnapshot=originalMunicipalRadioVisual==null?null:(JObject)originalMunicipalRadioVisual.DeepClone();
            if(municipalRadioVisualSnapshot==null&&context["originalMunicipalRadioBearings"] is JObject originalBearingRef)
            {
                var originalBearing=JObject.Parse(File.ReadAllText(bound(originalBearingRef)));
                Need(originalBearing.Value<string>("schema")=="roa.nativeProtectedBearingVolumes.v1"&&originalBearing.Value<bool>("actualNativeGeometry"),"original municipal source snapshot is not an actual native bearing capture");
                municipalRadioVisualSnapshot=((JArray)originalBearing["originalMunicipalRadioVisualSnapshots"]).OfType<JObject>().Single(r=>r.Value<string>("locationId")==locationId);
            }
            if(municipalRadioVisualSnapshot!=null)Need(municipalRadioVisualSnapshot.Value<string>("schema")=="roa.originalMunicipalRadioVisualSnapshot.v1"&&municipalRadioVisualSnapshot.Value<string>("locationId")==locationId&&municipalRadioVisualSnapshot["canonicalDefinition"].Value<string>("sha256")==canonicalSHA,"original municipal source snapshot owner/canonical epoch differs");
            // This is a dependency identity, not permission for arbitrary source code.
            Need(Path.GetFullPath(pf)==Path.GetFullPath(Path.Combine(Application.dataPath,"Editor/RoaCityAppearanceBaker.cs")),"reference producer is not current compiled source");
            Need(JObject.Parse(File.ReadAllText(mf))["profiles"]!=null||JObject.Parse(File.ReadAllText(mf))["locations"]!=null,"unrecognized measured native inventory");
        }

        private static string SemanticFileHash(string file)
        {
            using(var stream=File.OpenRead(file))using(var sha=System.Security.Cryptography.SHA256.Create())return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-","").ToLowerInvariant();
        }
        // A finite pose-only continuation of the already authenticated east boundary.
        // Historical measurements stay historical; current renderer geometry is checked below.
        private static string[] ValidateCurrentBackedBoundarySource(JObject reference,Func<JObject,string> bound,string definitionFile,string zoneId,string locationId,string previousSHA)
        {
            Need(reference!=null,"missing current boundary source proof");
            var proof=JObject.Parse(File.ReadAllText(bound(reference)));
            if(proof.Value<string>("schema")=="roa.actualBackedFittedBoundarySourceSuccessor.v1")return ValidateBackedBoundarySource(reference,bound,definitionFile,zoneId,locationId,previousSHA);
            Need(zoneId=="z_15_10"&&locationId=="relayStation"&&proof.Value<string>("schema")=="roa.actualBackedThreeWallPoseSourceSuccessor.v1"&&proof.Value<string>("status")=="ACTUAL_AUTHORING_SOURCE_SUCCESSOR_NO_MEASUREMENT_RETAG","unknown three-wall canonical source continuation");
            var parentRef=proof["parentSourceProof"] as JObject;Need(parentRef?.Value<string>("sha256")=="7d42849db2aa078f2038a960f254cf374bfa3eab6a3ff01446327fcc013a1966","foreign parent boundary authoring proof");
            var parent=JObject.Parse(File.ReadAllText(bound(parentRef)));string parentDefinition=bound(parent["currentDefinition"] as JObject);
            var inherited=ValidateBackedBoundarySource(parentRef,bound,parentDefinition,zoneId,locationId,previousSHA);
            Need(SemanticFileHash(parentDefinition)=="22e286bf78005972fa7e4052279197beb30aa93415bb960319e5f9ea68f31a2e","parent canonical source is not the accepted eleven-wall epoch");
            string canonicalTarget=Path.GetFullPath(Path.Combine(Application.dataPath,"../../data/locations/relayStation.json"));
            Need(Path.GetFullPath(proof.Value<string>("originalCanonicalTarget"))==canonicalTarget,"foreign three-wall canonical target");
            var application=JObject.Parse(File.ReadAllText(bound(proof["application"] as JObject)));
            Need(application.Value<string>("schema")=="roa.finalSourceBatchApplied.v1"&&application.Value<string>("status")=="APPLIED_SOURCE_ONLY","three-wall authoring was not actually applied");
            var rows=((JArray)application["rows"]).OfType<JObject>().ToArray();
            var expectedTargets=new[]{canonicalTarget,Path.GetFullPath(Path.Combine(Application.dataPath,"../../tools/lib/city-urban-layouts.js")),Path.GetFullPath(Path.Combine(Application.dataPath,"Editor/RoaNativeBearingSemantics.cs")),Path.GetFullPath(Path.Combine(Application.dataPath,"../../data/kromka/surveyed-soil-publications.json"))};
            Need(rows.Length==4&&rows.Select(r=>Path.GetFullPath(r.Value<string>("target"))).OrderBy(v=>v,StringComparer.OrdinalIgnoreCase).SequenceEqual(expectedTargets.OrderBy(v=>v,StringComparer.OrdinalIgnoreCase),StringComparer.OrdinalIgnoreCase),"three-wall compound source target scope differs");
            var row=rows.Single(r=>Path.GetFullPath(r.Value<string>("target"))==canonicalTarget);
            string previousFile=bound(proof["previousDefinition"] as JObject),currentFile=bound(proof["currentDefinition"] as JObject);
            Need(row.Value<string>("beforeSHA256")==SemanticFileHash(parentDefinition)&&SemanticFileHash(previousFile)==row.Value<string>("beforeSHA256")&&Path.GetFullPath(previousFile)==Path.GetFullPath(row.Value<string>("backup"))&&SemanticFileHash(currentFile)==row.Value<string>("afterSHA256")&&SemanticFileHash(definitionFile)==row.Value<string>("afterSHA256"),"three-wall canonical before/after/application backup differs");
            var compiledRow=rows.Single(r=>Path.GetFullPath(r.Value<string>("target"))==Path.GetFullPath(Path.Combine(Application.dataPath,"Editor/RoaNativeBearingSemantics.cs")));
            Need(compiledRow.Value<string>("afterSHA256")==SemanticFileHash(Path.Combine(Application.dataPath,"Editor/RoaNativeBearingSemantics.cs")),"three-wall compiled semantic source differs from its actual application");
            var previous=JObject.Parse(File.ReadAllText(previousFile));var current=JObject.Parse(File.ReadAllText(definitionFile));
            Need(JToken.DeepEquals(previous,JObject.Parse(File.ReadAllText(parentDefinition)))&&JToken.DeepEquals(current,JObject.Parse(File.ReadAllText(currentFile))),"three-wall bound canonical snapshots differ");
            var ids=new[]{"wall_0","wall_7","wall_8"};Need(((JArray)proof["affectedIds"]).Values<string>().SequenceEqual(ids)&&!inherited.Intersect(ids).Any(),"three-wall pose source scope differs");
            var oldRows=((JArray)previous["objects"]).OfType<JObject>().ToDictionary(r=>r.Value<string>("id"),StringComparer.Ordinal);var currentRows=((JArray)current["objects"]).OfType<JObject>().ToArray();
            Need(currentRows.Length==oldRows.Count&&currentRows.Select(r=>r.Value<string>("id")).Distinct().Count()==currentRows.Length,"three-wall source added, removed or duplicated an object");
            foreach(string id in ids)
            {
                var old=oldRows[id];var value=currentRows.Single(r=>r.Value<string>("id")==id);var permitted=(JObject)old.DeepClone();
                foreach(string field in new[]{"position","surfaceSourcePosition","rotation"}){Need(value[field]!=null,"three-wall pose field absent "+id+"/"+field);permitted[field]=value[field].DeepClone();}
                Need(JToken.DeepEquals(permitted,value),"three-wall source changed a non-pose field "+id);
                var at=V(value["position"]);var rotation=V(value["rotation"]);var scale=V(value["scale"]);
                Need(value.Value<string>("model")=="scrapWallSegment"&&JToken.DeepEquals(value["surfaceSourcePosition"],value["position"])&&at.y==0f&&rotation.x==0f&&rotation.z==0f&&scale.x==1f&&scale.y==1f&&scale.z==1f&&new[]{at.x,at.y,at.z,rotation.y}.All(v=>!float.IsNaN(v)&&!float.IsInfinity(v)),"three-wall source changed native size, source height or yaw-only frame "+id);
            }
            var restored=(JObject)current.DeepClone();restored["objects"]=new JArray(currentRows.Select(r=>ids.Contains(r.Value<string>("id"))?oldRows[r.Value<string>("id")].DeepClone():r.DeepClone()));
            Need(JToken.DeepEquals(restored,previous),"three-wall continuation changed unrelated canonical data");
            return inherited.Concat(ids).ToArray();
        }
        private static string[] ValidateBackedBoundarySource(JObject reference,Func<JObject,string> bound,string definitionFile,string zoneId,string locationId,string previousSHA)
        {
            Need(reference!=null&&zoneId=="z_15_10"&&locationId=="relayStation","unknown canonical source epoch continuation");
            var proof=JObject.Parse(File.ReadAllText(bound(reference)));
            Need(proof.Value<string>("schema")=="roa.actualBackedFittedBoundarySourceSuccessor.v1"&&proof.Value<string>("status")=="ACTUAL_AUTHORING_SOURCE_SUCCESSOR_NO_MEASUREMENT_RETAG","unknown fitted boundary source proof");
            var appRef=proof["application"] as JObject;Need(appRef?.Value<string>("sha256")=="ac65b945148b8bd27aa5b3c158f316ddfbb9e0017b85deb1c381f12571ba9a64","foreign fitted boundary authoring application");
            var application=JObject.Parse(File.ReadAllText(bound(appRef)));Need(application.Value<string>("status")=="APPLIED_SOURCE_ONLY"&&((JArray)application["rows"]).Count==8,"fitted boundary source was not actually applied");
            string canonicalTarget=Path.GetFullPath(Path.Combine(Application.dataPath,"../../data/locations/relayStation.json"));Need(Path.GetFullPath(proof.Value<string>("originalCanonicalTarget"))==canonicalTarget,"foreign fitted boundary canonical target");
            var row=((JArray)application["rows"]).OfType<JObject>().Single(r=>Path.GetFullPath(r.Value<string>("target"))==canonicalTarget);
            var previousRef=proof["previousDefinition"] as JObject;string previousFile=bound(previousRef),currentFile=bound(proof["currentDefinition"] as JObject);
            Need(previousSHA==row.Value<string>("beforeSHA256")&&previousSHA==SemanticFileHash(previousFile)&&Path.GetFullPath(previousFile)==Path.GetFullPath(row.Value<string>("backup"))&&SemanticFileHash(currentFile)==row.Value<string>("afterSHA256")&&SemanticFileHash(definitionFile)==row.Value<string>("afterSHA256"),"fitted boundary canonical before/after/backup differs");
            var previous=JObject.Parse(File.ReadAllText(previousFile));var current=JObject.Parse(File.ReadAllText(definitionFile));Need(JToken.DeepEquals(current,JObject.Parse(File.ReadAllText(currentFile))),"fitted boundary bound canonical snapshot differs");
            var ids=new[]{"wall_26","wall_27","wall_28","wall_29","wall_3","wall_30","wall_31","wall_32","wall_33","wall_east_lower_infill_0","wall_east_lower_infill_1"};var additions=ids.Skip(9).ToArray();
            Need(((JArray)proof["affectedIds"]).Values<string>().SequenceEqual(ids),"fitted boundary source scope differs");
            var oldRows=((JArray)previous["objects"]).OfType<JObject>().ToDictionary(r=>r.Value<string>("id"),StringComparer.Ordinal);var currentRows=((JArray)current["objects"]).OfType<JObject>().ToArray();
            Need(currentRows.Length==oldRows.Count+2&&currentRows.Select(r=>r.Value<string>("id")).Distinct().Count()==currentRows.Length&&additions.All(id=>!oldRows.ContainsKey(id)),"fitted boundary source ID count differs");
            var tagged=currentRows.Where(r=>(r["tags"] as JArray??new JArray()).Values<string>().Contains("urban-native-fitted-boundary")).Select(r=>r.Value<string>("id")).OrderBy(id=>id,StringComparer.Ordinal);
            Need(tagged.SequenceEqual(ids.OrderBy(id=>id,StringComparer.Ordinal)),"fitted boundary tag scope differs");
            var restored=(JObject)current.DeepClone();restored["objects"]=new JArray(currentRows.Where(r=>!additions.Contains(r.Value<string>("id"))).Select(r=>ids.Contains(r.Value<string>("id"))?oldRows[r.Value<string>("id")].DeepClone():r.DeepClone()));
            var order=restored["surfaceSource"]?["objectOrder"] as JArray;Need(order!=null&&additions.All(id=>order.Values<string>().Count(x=>x==id)==1),"fitted boundary source ordering differs");restored["surfaceSource"]["objectOrder"]=new JArray(order.Values<string>().Where(id=>!additions.Contains(id)));
            Need(JToken.DeepEquals(restored,previous),"fitted boundary source changed unrelated canonical data");return ids;
        }
        private static string CurrentRendererKey(Transform child,Transform root)
        {
            var path=new List<string>();while(child!=root){Need(child!=null,"current boundary renderer leaves source root");int ordinal=0;for(int i=0;i<child.GetSiblingIndex();i++)if(child.parent.GetChild(i).name==child.name)ordinal++;path.Add(child.name+"#"+ordinal);child=child.parent;}path.Reverse();return string.Join("/",path);
        }
        private static JObject CurrentBoundaryRendererReference(JObject source,KromkaPlacedObjectAuthoring marker)
        {
            GameObject prefab=RoaZoneKitCatalog.Instance?.Find(source.Value<string>("prefab")??source.Value<string>("model"));Need(prefab!=null,"current fitted boundary production prefab absent");GameObject reference=null;
            try
            {
                reference=UnityEngine.Object.Instantiate(prefab);reference.hideFlags=HideFlags.HideAndDontSave;reference.transform.SetPositionAndRotation(marker.transform.position,marker.transform.rotation);reference.transform.localScale=V(source["scale"]);
                RealmOfAshes.Game.RoaApocalypseVisuals.EnsureRecoveredMappedNativePose(reference.transform,source.Value<string>("model"),source.Value<string>("prefab"));
                foreach(var size in reference.GetComponentsInChildren<RealmOfAshes.Game.RoaApocalypseNativeScale>(true))size.EnsureNativeSize();
                Func<Transform,Renderer[]> population=root=>root.GetComponentsInChildren<Renderer>(true).Where(r=>!(r is ParticleSystemRenderer)&&!(r is TrailRenderer)&&!(r is LineRenderer)).ToArray();
                var actual=population(marker.transform).ToDictionary(r=>CurrentRendererKey(r.transform,marker.transform),StringComparer.Ordinal);var expected=population(reference.transform).ToDictionary(r=>CurrentRendererKey(r.transform,reference.transform),StringComparer.Ordinal);
                Need(actual.Count>0&&actual.Keys.OrderBy(k=>k,StringComparer.Ordinal).SequenceEqual(expected.Keys.OrderBy(k=>k,StringComparer.Ordinal)),"current boundary complete renderer population differs actual="+string.Join(",",actual.Keys)+" reference="+string.Join(",",expected.Keys));Bounds envelope=default;bool first=true;var rows=new JArray();
                foreach(string key in actual.Keys.OrderBy(k=>k,StringComparer.Ordinal))
                {
                    var a=actual[key];var b=expected[key];Need(a.GetType()==b.GetType()&&a.enabled==b.enabled&&a.gameObject.activeSelf==b.gameObject.activeSelf,"current boundary renderer state differs "+key+" actual="+a.GetType().Name+"/"+a.enabled+"/"+a.gameObject.activeSelf+" reference="+b.GetType().Name+"/"+b.enabled+"/"+b.gameObject.activeSelf);
                    var am=a.GetComponent<MeshFilter>()?.sharedMesh;var bm=b.GetComponent<MeshFilter>()?.sharedMesh;Need(am!=null&&am==bm&&SameTopology(am,bm),"current boundary renderer mesh differs "+key+" actual="+UnityEditor.AssetDatabase.GetAssetPath(am)+"/"+(am==null?"null":am.name)+" reference="+UnityEditor.AssetDatabase.GetAssetPath(bm)+"/"+(bm==null?"null":bm.name));
                    var local=RealmOfAshes.Game.RoaApocalypseVisuals.ImportedPartMatrix(a.transform,marker.transform);var referenceLocal=RealmOfAshes.Game.RoaApocalypseVisuals.ImportedPartMatrix(b.transform,reference.transform);for(int i=0;i<16;i++)Need(Mathf.Abs(local[i]-referenceLocal[i])<=.00002f,"current boundary renderer child frame differs "+key+" cell="+i+" actual="+local[i].ToString("R")+" reference="+referenceLocal[i].ToString("R"));
                    Need((a.localBounds.center-b.localBounds.center).sqrMagnitude<.003f*.003f&&(a.localBounds.extents-b.localBounds.extents).sqrMagnitude<.003f*.003f,"current boundary renderer local bounds differ "+key+" actual="+a.localBounds.center.ToString("R")+"/"+a.localBounds.extents.ToString("R")+" reference="+b.localBounds.center.ToString("R")+"/"+b.localBounds.extents.ToString("R"));
                    Bounds expectedWorld=default;bool firstCorner=true;var rb=b.localBounds;for(int x=0;x<2;x++)for(int y=0;y<2;y++)for(int z=0;z<2;z++){var point=a.transform.localToWorldMatrix.MultiplyPoint3x4(new Vector3(x==0?rb.min.x:rb.max.x,y==0?rb.min.y:rb.max.y,z==0?rb.min.z:rb.max.z));if(firstCorner){expectedWorld=new Bounds(point,Vector3.zero);firstCorner=false;}else expectedWorld.Encapsulate(point);}
                    Need((a.bounds.center-expectedWorld.center).sqrMagnitude<.003f*.003f&&(a.bounds.extents-expectedWorld.extents).sqrMagnitude<.003f*.003f,"current boundary actual/reference renderer world bounds differ "+key+" actual="+a.bounds.center.ToString("R")+"/"+a.bounds.extents.ToString("R")+" reference="+expectedWorld.center.ToString("R")+"/"+expectedWorld.extents.ToString("R"));
                    if(first){envelope=a.bounds;first=false;}else envelope.Encapsulate(a.bounds);rows.Add(new JObject{{"key",key},{"enabled",a.enabled},{"actualMin",JV(a.bounds.min)},{"actualMax",JV(a.bounds.max)},{"referenceBoundsVerified",true}});
                }
                return new JObject{{"actualMinimum",JV(envelope.min)},{"actualMaximum",JV(envelope.max)},{"referencePrefab",UnityEditor.AssetDatabase.GetAssetPath(prefab)},{"allOriginalRendererPopulationChecked",true},{"renderers",rows}};
            }
            finally{if(reference!=null)UnityEngine.Object.DestroyImmediate(reference);}
        }
        private static MeshFilter[] Filters(Transform root)=>root.GetComponentsInChildren<MeshFilter>(true).Where(f=>f.sharedMesh!=null&&f.GetComponent<MeshRenderer>()?.enabled==true&&f.gameObject.activeInHierarchy).ToArray();
        private static string Key(Transform child,Transform root){var keys=new List<string>();while(child!=root){keys.Add(child.name+"#"+child.GetSiblingIndex());child=child.parent;Need(child!=null,"part outside source root");}keys.Reverse();return string.Join("/",keys);}
        internal static void Frame(Transform root,JObject row,float y)
        {
            var source=row["sourceTRS"] as JObject;Need(source!=null,"missing measured canonical TRS");Vector3 p=V(source["position"]),r=V(source["rotation"]),s=V(source["scale"]);p.y=y;
            Need((root.position-p).sqrMagnitude<.00000005f&&Quaternion.Angle(root.rotation,Quaternion.Euler(r*Mathf.Rad2Deg))<.001f&&(root.lossyScale-s).sqrMagnitude<1e-9f,"actual canonical root frame differs");
        }
        private static bool SameTopology(Mesh a,Mesh b)
        {
            if(a.subMeshCount!=b.subMeshCount||a.indexFormat!=b.indexFormat)return false;
            using(var ad=Mesh.AcquireReadOnlyMeshData(a))using(var bd=Mesh.AcquireReadOnlyMeshData(b))
            {
                for(int i=0;i<a.subMeshCount;i++){var x=ad[0].GetSubMesh(i);var y=bd[0].GetSubMesh(i);if(x.indexStart!=y.indexStart||x.indexCount!=y.indexCount||x.baseVertex!=y.baseVertex||x.topology!=y.topology)return false;}
                if(a.indexFormat==UnityEngine.Rendering.IndexFormat.UInt16)return ad[0].GetIndexData<ushort>().ToArray().SequenceEqual(bd[0].GetIndexData<ushort>().ToArray());
                return ad[0].GetIndexData<uint>().ToArray().SequenceEqual(bd[0].GetIndexData<uint>().ToArray());
            }
        }
        private void Measured(Transform root,string zoneId,string id,Func<Mesh,Vector3[]> positions,bool originalBoundaryRendererPopulation=false)
        {
            var profile=((JArray)measurement["profiles"]).OfType<JObject>().Single(r=>r.Value<string>("zoneId")==zoneId);
            var row=((JArray)profile["objects"]).OfType<JObject>().Single(r=>r.Value<string>("id")==id);
            var parts=Filters(root);Need(parts.Length>0,"measured object has no current geometry");
            // Source identity matches the original envelope publisher; physical feet still use active Filters/Base/Contact.
            bool cistern=root.GetComponentInChildren<RoaWaterCistern>(true)!=null;Renderer[] measuredRenderers=root.GetComponentsInChildren<Renderer>(true).Where(r=>!(r is ParticleSystemRenderer)&&!(r is TrailRenderer)&&!(r is LineRenderer)&&(!cistern||(r.enabled&&r.gameObject.activeInHierarchy))).ToArray();Need(measuredRenderers.Length>0,"measured source renderer inventory absent");Bounds bounds=measuredRenderers[0].bounds;foreach(var renderer in measuredRenderers.Skip(1))bounds.Encapsulate(renderer.bounds);Vector3 delta=bounds.center-root.position;
            // Original RoaSectorVisualClearanceProbe measures renderer world AABB,
            // not inverse-rotated root AABB or a tighter triangle vertex envelope.
            Need(Mathf.Abs(delta.x-row.Value<float>("centerX"))<.003f&&Mathf.Abs(delta.z-row.Value<float>("centerZ"))<.003f&&Mathf.Abs(bounds.extents.x-row.Value<float>("halfX"))<.003f&&Mathf.Abs(bounds.extents.z-row.Value<float>("halfZ"))<.003f&&Mathf.Abs(bounds.min.y-root.position.y-row.Value<float>("minY"))<.003f&&Mathf.Abs(bounds.max.y-root.position.y-row.Value<float>("maxY"))<.003f,"actual native geometry differs from bound measured envelope "+id);
        }
        private static Vector3[] Base(Transform root,MeshFilter f,Func<Mesh,Vector3[]> positions)
        {
            var world=positions(f.sharedMesh).Select(v=>f.transform.TransformPoint(v)).ToArray();var local=world.Select(root.InverseTransformPoint).ToArray();float y=local.Min(v=>v.y);return world.Where((v,i)=>local[i].y<=y+.001f).ToArray();
        }
        internal static void Contact(IEnumerable<Vector3> points,RoaMeshSurfaceHeight ground,string id)
        {
            var rows=points.ToArray();Need(rows.Length>=3,"empty real foot patch "+id);foreach(var p in rows){Need(ground.TryHeight(p.x,p.z,out float y),"foot outside actual ground "+id);Need(Mathf.Abs(p.y-y)<=.04f,"actual foot contact "+id+" delta="+(p.y-y));}
        }
        // Match ALL actual vertices to the actual producer reference before
        // deciding which known parts carry load. Names alone never authorize it.
        internal static Vector3[] ReferenceFeet(Transform actual,string kind,JObject recipe,Func<Mesh,Vector3[]> positions)
        {
            if(kind=="authoredImportedPrefab")return ImportedAppearanceFeet(actual,recipe,positions);
            using(var reference=RoaCityAppearanceBaker.CaptureBearingReference(kind,recipe))
            {
                var a=Filters(actual).ToDictionary(f=>Key(f.transform,actual),StringComparer.Ordinal);var b=Filters(reference.Root.transform).ToDictionary(f=>Key(f.transform,reference.Root.transform),StringComparer.Ordinal);Need(a.Keys.OrderBy(x=>x,StringComparer.Ordinal).SequenceEqual(b.Keys.OrderBy(x=>x,StringComparer.Ordinal)),"producer part inventory differs");
                var feet=new List<Vector3>();int structuralFeet=0;
                foreach(string key in a.Keys)
                {
                    var av=positions(a[key].sharedMesh).Select(RealmOfAshes.Game.RoaApocalypseVisuals.ImportedPartMatrix(a[key].transform,actual).MultiplyPoint3x4).ToArray();var bv=positions(b[key].sharedMesh).Select(RealmOfAshes.Game.RoaApocalypseVisuals.ImportedPartMatrix(b[key].transform,reference.Root.transform).MultiplyPoint3x4).ToArray();
                    Need(av.Length==bv.Length&&av.Zip(bv,(x,y)=>(x-y).sqrMagnitude<=1e-8f).All(v=>v),"actual/reference vertex geometry differs "+key);
                    Need(SameTopology(a[key].sharedMesh,b[key].sharedMesh),"actual/reference native topology differs");
                    // Native mesh instances can be nonreadable. Their imported mesh
                    // identity is checked by the caller's actual AssetProof closure.
                    string name=a[key].name;bool structural=name==(kind=="marketStall"?"StallSupport":"CivicCanopyPost");
                    if(structural){structuralFeet++;feet.AddRange(Base(actual,a[key],positions));}
                    if(name=="CivicQueuePaint")feet.AddRange(Base(actual,a[key],positions));
                }
                Need(kind=="bankRoof"?structuralFeet==0:structuralFeet==4,"known producer requires all four real support posts");return feet.ToArray();
            }
        }
        // Three exact authored prefab producers carry their original glass/door
        // children on one structural building/shelf mesh. All children must still
        // match the complete actual reference, including every vertex and index.
        internal static bool KnownImportedAppearanceRecipe(JObject recipe)
        {
            if(recipe==null||!string.IsNullOrEmpty(recipe.Value<string>("type")))return false;
            string name=recipe.Value<string>("prefab");return name=="SM_Bld_House_03"||name=="SM_Prop_Shelf_01_Combined"||name=="SM_Bld_Industrial_Small_01"||name=="SM_Bld_Trailer_01"||name=="SM_Prop_Generator_01"||name=="SM_Prop_Pipes_Valves_01";
        }
        internal static Vector3[] ImportedAppearanceFeet(Transform actual,JObject recipe,Func<Mesh,Vector3[]> positions)
        {
            Need(KnownImportedAppearanceRecipe(recipe),"unknown exact imported appearance producer");string name=recipe.Value<string>("prefab");
            string[] expected=name=="SM_Prop_Generator_01"||name=="SM_Prop_Pipes_Valves_01"?new[]{name}:name=="SM_Bld_House_03"?new[]{name,name+"_Glass_01"}:name=="SM_Prop_Shelf_01_Combined"?new[]{name,name+"_Glass"}:name=="SM_Bld_Trailer_01"?new[]{name,"SM_Bld_Trailer_Glass_01","SM_Bld_Trailer_Interior_01","SM_Bld_Trailer_Interior_Door_01","SM_Bld_Trailer_Skirt_01"}:new[]{name,name+"_Barricades_01",name+"_Door_01"};
            using(var reference=RoaCityAppearanceBaker.CaptureBearingReference("authoredImportedPrefab",recipe))
            {
                var a=Filters(actual).ToDictionary(f=>Key(f.transform,actual),StringComparer.Ordinal);var b=Filters(reference.Root.transform).ToDictionary(f=>Key(f.transform,reference.Root.transform),StringComparer.Ordinal);
                Need(b.Values.Select(f=>f.name).OrderBy(x=>x,StringComparer.Ordinal).SequenceEqual(expected.OrderBy(x=>x,StringComparer.Ordinal)),"exact imported reference part inventory differs");
                Need(a.Keys.OrderBy(x=>x,StringComparer.Ordinal).SequenceEqual(b.Keys.OrderBy(x=>x,StringComparer.Ordinal)),"actual imported part inventory/hierarchy differs");
                var main=b.Values.Single(f=>f.name==name);string mainKey=Key(main.transform,reference.Root.transform),asset="Assets/Synty/PolygonApocalypse/Models/"+name+".fbx";
                if(name=="SM_Prop_Generator_01"||name=="SM_Prop_Pipes_Valves_01")Need(positions(a[mainKey].sharedMesh).Length==(name=="SM_Prop_Generator_01"?1317:2759),"exact municipal native support mesh revision differs");
                foreach(string key in a.Keys)
                {
                    Need(UnityEditor.AssetDatabase.GetAssetPath(a[key].sharedMesh)==asset&&UnityEditor.AssetDatabase.GetAssetPath(b[key].sharedMesh)==asset,"exact imported native asset identity differs");
                    var am=RealmOfAshes.Game.RoaApocalypseVisuals.ImportedPartMatrix(a[key].transform,actual);var bm=RealmOfAshes.Game.RoaApocalypseVisuals.ImportedPartMatrix(b[key].transform,reference.Root.transform);
                    for(int cell=0;cell<16;cell++)Need(Mathf.Abs(am[cell]-bm[cell])<=.00002f,"actual imported authored child matrix differs "+key);
                    var av=positions(a[key].sharedMesh).Select(RealmOfAshes.Game.RoaApocalypseVisuals.ImportedPartMatrix(a[key].transform,actual).MultiplyPoint3x4).ToArray();var bv=positions(b[key].sharedMesh).Select(RealmOfAshes.Game.RoaApocalypseVisuals.ImportedPartMatrix(b[key].transform,reference.Root.transform).MultiplyPoint3x4).ToArray();
                    Need(av.Length==bv.Length&&av.Zip(bv,(x,y)=>(x-y).sqrMagnitude<=1e-8f).All(v=>v),"actual imported reference vertices/child transform differ "+key);
                    Need(SameTopology(a[key].sharedMesh,b[key].sharedMesh),"actual imported reference topology differs "+key);
                    if(key!=mainKey){bool attached=false;for(var t=b[key].transform.parent;t!=null&&t!=reference.Root.transform;t=t.parent)if(t==main.transform)attached=true;Need(attached,"carried imported child is not attached to structural main");}
                }
                var structural=name=="SM_Bld_Trailer_01"?new[]{a[mainKey],a.Values.Single(f=>f.name=="SM_Bld_Trailer_Skirt_01")}:new[]{a[mainKey]};
                var feet=structural.SelectMany(f=>Base(actual,f,positions)).ToArray();
                if(name=="SM_Bld_Trailer_01"){float nativeBottom=feet.Min(v=>actual.InverseTransformPoint(v).y);feet=feet.Where(v=>actual.InverseTransformPoint(v).y<=nativeBottom+.001f).ToArray();}
                Need(feet.Length>=3,"empty actual imported structural base");return feet;
            }
        }
        // Read only the independently loaded, bound source scene before any projection.
        internal static JObject SnapshotOriginalMunicipalRadio(RoaUnityLocationScene location,JObject source,JObject recipe,JObject sceneRef,JObject definitionRef,JObject recipeRef)
        {
            const string nativeName="SM_Bld_RadioTower_01";
            Need(source.Value<string>("id")=="plaza_landmark"&&source.Value<string>("model")=="relayAntenna"&&source.Value<string>("prefab")=="relay_antenna"&&source.Value<string>("nativePrefab")==nativeName&&source["urbanPlacement"]?.Value<string>("kind")=="municipal-object"&&(V(source["scale"])-Vector3.one).sqrMagnitude<1e-10f,"original municipal radio source identity differs");
            Need(recipe.Value<string>("id")=="plaza_landmark"&&recipe.Value<string>("prefab")==nativeName&&string.IsNullOrEmpty(recipe.Value<string>("type")),"original municipal radio recipe differs");
            var marker=location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true).Single(m=>m.StableObjectId=="plaza_landmark");
            var trs=new JObject{{"position",(source["surfaceSourcePosition"]??source["position"]).DeepClone()},{"rotation",source["rotation"].DeepClone()},{"scale",source["scale"].DeepClone()}};Frame(marker.transform,new JObject{{"sourceTRS",trs}},V(trs["position"]).y);
            var visual=marker.transform.Find(nativeName);var prefab=RealmOfAshes.Game.RoaApocalypseModels.Environment("scrapWatchTower");
            Need(visual!=null&&marker.transform.Find(RealmOfAshes.Game.RoaApocalypseVisuals.ChildName)==null&&prefab!=null&&UnityEditor.AssetDatabase.GetAssetPath(prefab)=="Assets/Synty/PolygonApocalypse/Prefabs/Buildings/SM_Bld_RadioTower_01.prefab"&&UnityEditor.PrefabUtility.GetCorrespondingObjectFromSource(visual.gameObject)==prefab,"original municipal native prefab/root differs");
            var actualParts=Filters(marker.transform).ToDictionary(f=>Key(f.transform,visual),StringComparer.Ordinal);var referenceParts=prefab.GetComponentsInChildren<MeshFilter>(true).Where(f=>f.sharedMesh!=null&&f.GetComponent<MeshRenderer>()?.enabled==true).ToDictionary(f=>Key(f.transform,prefab.transform),StringComparer.Ordinal);
            Need(actualParts.Count==2&&actualParts.Keys.OrderBy(k=>k).SequenceEqual(referenceParts.Keys.OrderBy(k=>k)),"original municipal radio complete two-part inventory differs");
            foreach(string key in actualParts.Keys)
            {
                var a=actualParts[key];var b=referenceParts[key];Need(a.sharedMesh==b.sharedMesh&&SameTopology(a.sharedMesh,b.sharedMesh),"original municipal radio mesh/topology differs");
                var am=RealmOfAshes.Game.RoaApocalypseVisuals.ImportedPartMatrix(a.transform,visual);var bm=RealmOfAshes.Game.RoaApocalypseVisuals.ImportedPartMatrix(b.transform,prefab.transform);for(int cell=0;cell<16;cell++)Need(Mathf.Abs(am[cell]-bm[cell])<=.00002f,"original municipal radio part frame differs");Need((a.transform.lossyScale-b.transform.lossyScale).sqrMagnitude<=1e-8f,"original municipal radio imported size differs");
            }
            Need(actualParts[""].sharedMesh.vertexCount==976&&actualParts.Single(p=>p.Key!="").Value.sharedMesh.vertexCount==341,"original municipal radio mesh revision differs");
            JObject T(Transform t)=>new JObject{{"position",JV(t.localPosition)},{"rotation",new JObject{{"x",t.localRotation.x},{"y",t.localRotation.y},{"z",t.localRotation.z},{"w",t.localRotation.w}}},{"scale",JV(t.localScale)}};
            JObject Historical(JObject r)=>new JObject{{"originalFile",r["file"].DeepClone()},{"sha256",r["sha256"].DeepClone()}};
            return new JObject{{"schema","roa.originalMunicipalRadioVisualSnapshot.v1"},{"locationId",location.LocationId},{"stableObjectId",marker.StableObjectId},{"sourceScene",Historical(sceneRef)},{"canonicalDefinition",Historical(definitionRef)},{"appearanceRecipe",Historical(recipeRef)},{"nativePrefab",UnityEditor.AssetDatabase.GetAssetPath(prefab)},{"sourceTRS",trs},{"originalRootWorldPosition",JV(marker.transform.position)},{"originalRootWorldRotation",new JObject{{"x",marker.transform.rotation.x},{"y",marker.transform.rotation.y},{"z",marker.transform.rotation.z},{"w",marker.transform.rotation.w}}},{"originalRootScale",JV(marker.transform.lossyScale)},{"visualTRS",T(visual)},{"capturedBeforeRestoreCanonicalOrProjection",true},{"nativePhysicalContactEvaluated",false}};
        }
        // This exact imported radio-tower reference is a carried two-part assembly.
        // Upper vertices still enter the complete protected geometry inventory.
        internal static Vector3[] ImportedTowerFeet(Transform actual,Func<Mesh,Vector3[]> positions,JObject municipalRecipe=null,JObject municipalSourceTRS=null,JObject originalVisualSnapshot=null)
        {
            var prefab=RealmOfAshes.Game.RoaApocalypseModels.Environment("scrapWatchTower");Need(prefab!=null,"known imported radio tower reference absent");
            GameObject municipalReference=null,municipalSourceFrame=null;
            try
            {
            Transform referenceVisual=prefab.transform;var visual=actual.Find(RealmOfAshes.Game.RoaApocalypseVisuals.ChildName);
            if(municipalRecipe!=null)
            {
                const string nativeName="SM_Bld_RadioTower_01";
                Need(municipalRecipe.Value<string>("id")=="plaza_landmark"&&municipalRecipe.Value<string>("prefab")==nativeName&&string.IsNullOrEmpty(municipalRecipe.Value<string>("type")),"unknown municipal radio producer recipe");
                Need(UnityEditor.AssetDatabase.GetAssetPath(prefab)=="Assets/Synty/PolygonApocalypse/Prefabs/Buildings/SM_Bld_RadioTower_01.prefab"&&visual==null,"municipal radio exact prefab/producer differs");
                Need(municipalSourceTRS!=null,"municipal radio authored source frame absent");
                // Native centers world renderer bounds at authoring time, before terrain projection.
                // Recreate that bound source frame; the actual child remains untouched.
                municipalSourceFrame=new GameObject("MunicipalRadioAuthoredSourceFrame");
                // Bake applies the exact replacement coordinates before Native centers its visual.
                Vector3 authoringPosition=V(municipalSourceTRS["position"]);
                authoringPosition.x=municipalRecipe.Value<float?>("x")??authoringPosition.x;
                authoringPosition.z=municipalRecipe.Value<float?>("z")??authoringPosition.z;
                authoringPosition.y=municipalRecipe.Value<float?>("y")??authoringPosition.y;
                municipalSourceFrame.transform.position=authoringPosition;
                municipalSourceFrame.transform.rotation=Quaternion.Euler(V(municipalSourceTRS["rotation"])*Mathf.Rad2Deg);
                municipalSourceFrame.transform.localScale=V(municipalSourceTRS["scale"]);
                municipalReference=RoaCityAppearanceBaker.CaptureOrdinaryMunicipalReplacementReference(nativeName,null,municipalSourceFrame.transform);
                visual=actual.Find(nativeName);referenceVisual=municipalReference.transform.Find(nativeName);
                Need(visual!=null&&referenceVisual!=null,"exact municipal radio native visual absent");
                Need(originalVisualSnapshot!=null&&originalVisualSnapshot.Value<string>("schema")=="roa.originalMunicipalRadioVisualSnapshot.v1"&&originalVisualSnapshot.Value<string>("stableObjectId")=="plaza_landmark"&&originalVisualSnapshot.Value<string>("nativePrefab")==UnityEditor.AssetDatabase.GetAssetPath(prefab)&&originalVisualSnapshot.Value<bool>("capturedBeforeRestoreCanonicalOrProjection")&&(V(originalVisualSnapshot["sourceTRS"]["position"])-V(municipalSourceTRS["position"])).sqrMagnitude<1e-10f&&(V(originalVisualSnapshot["sourceTRS"]["rotation"])-V(municipalSourceTRS["rotation"])).sqrMagnitude<1e-10f&&(V(originalVisualSnapshot["sourceTRS"]["scale"])-V(municipalSourceTRS["scale"])).sqrMagnitude<1e-10f,"independent original municipal visual snapshot absent/different");
                // The bound authored scene owns centering; a fresh world-AABB recenter is not historical placement authority.
                var originalTRS=originalVisualSnapshot["visualTRS"];var originalRotation=originalTRS["rotation"];
                referenceVisual.localPosition=V(originalTRS["position"]);referenceVisual.localRotation=new Quaternion(originalRotation.Value<float>("x"),originalRotation.Value<float>("y"),originalRotation.Value<float>("z"),originalRotation.Value<float>("w"));referenceVisual.localScale=V(originalTRS["scale"]);
                var actualVisual=RealmOfAshes.Game.RoaApocalypseVisuals.ImportedPartMatrix(visual,actual);var expectedVisual=RealmOfAshes.Game.RoaApocalypseVisuals.ImportedPartMatrix(referenceVisual,municipalReference.transform);
                for(int cell=0;cell<16;cell++)Need(Mathf.Abs(actualVisual[cell]-expectedVisual[cell])<=.00002f,"municipal radio producer visual transform differs cell="+cell+" actual="+actualVisual[cell].ToString("R")+" expected="+expectedVisual[cell].ToString("R")+" sourcePosition="+municipalSourceFrame.transform.position.ToString("R"));
            }
            Need(visual!=null,"known radio visual root absent");
            Need(Quaternion.Angle(visual.localRotation,Quaternion.identity)<.001f,"known radio AttachStatic authored visual rotation differs");
            var a=Filters(actual).ToDictionary(f=>Key(f.transform,visual),StringComparer.Ordinal);
            var b=referenceVisual.GetComponentsInChildren<MeshFilter>(true).Where(f=>f.sharedMesh!=null&&f.GetComponent<MeshRenderer>()?.enabled==true).ToDictionary(f=>Key(f.transform,referenceVisual),StringComparer.Ordinal);
            Need(a.Count==2&&b.Count==2&&a.Keys.OrderBy(k=>k).SequenceEqual(b.Keys.OrderBy(k=>k)),"known radio exact two-part inventory differs");
            foreach(var key in a.Keys)
            {
                var f=a[key];var r=b[key];Need(f.sharedMesh==r.sharedMesh&&SameTopology(f.sharedMesh,r.sharedMesh),"known radio imported mesh/topology differs");
                Need(UnityEditor.AssetDatabase.GetAssetPath(f.sharedMesh).EndsWith("/SM_Bld_RadioTower_01.fbx",StringComparison.Ordinal),"known radio actual imported asset differs");
                var am=RealmOfAshes.Game.RoaApocalypseVisuals.ImportedPartMatrix(f.transform,visual);var bm=RealmOfAshes.Game.RoaApocalypseVisuals.ImportedPartMatrix(r.transform,referenceVisual);
                for(int cell=0;cell<16;cell++)Need(Mathf.Abs(am[cell]-bm[cell])<=.00002f,"known radio imported child transform differs");
                Need((f.transform.lossyScale-r.transform.lossyScale).sqrMagnitude<=1e-8f,"known radio imported size differs");
                var av=positions(f.sharedMesh).Select(am.MultiplyPoint3x4).ToArray();var bv=positions(r.sharedMesh).Select(bm.MultiplyPoint3x4).ToArray();Need(av.Length==bv.Length&&av.Zip(bv,(x,y)=>(x-y).sqrMagnitude<=1e-8f).All(v=>v),"known radio all imported vertices differ");
                for(var t=r.transform;t!=null;t=t.parent){Need(t.gameObject.activeSelf,"known radio reference part inactive");if(t==referenceVisual)break;}
            }
            Need(a.ContainsKey(""),"known radio actual main root part absent");var main=a[""];var upper=a.Single(kv=>kv.Key!="").Value;
            Need(positions(main.sharedMesh).Length==976&&positions(upper.sharedMesh).Length==341,"known radio reference geometry revision requires review");
            var vertices=positions(main.sharedMesh).Select(main.transform.TransformPoint).ToArray();var indices=new List<int>();
            using(var data=Mesh.AcquireReadOnlyMeshData(main.sharedMesh))for(int si=0;si<main.sharedMesh.subMeshCount;si++)
            {
                var sub=data[0].GetSubMesh(si);Need(sub.topology==MeshTopology.Triangles,"known radio support is not actual triangles");
                for(int j=0;j<sub.indexCount;j++){int at=sub.indexStart+j;indices.Add((main.sharedMesh.indexFormat==UnityEngine.Rendering.IndexFormat.UInt16?data[0].GetIndexData<ushort>()[at]:(int)data[0].GetIndexData<uint>()[at])+sub.baseVertex);}
            }
            var seats=Base(actual,upper,positions);Need(seats.Length>=3,"known radio upper real seat patch absent");
            foreach(var seat in seats)
            {
                bool supported=false;for(int i=0;i<indices.Count;i+=3)
                {
                    var x=vertices[indices[i]];var y=vertices[indices[i+1]];var z=vertices[indices[i+2]];float den=(y.z-z.z)*(x.x-z.x)+(z.x-y.x)*(x.z-z.z);if(Mathf.Abs(den)<1e-9f)continue;
                    float u=((y.z-z.z)*(seat.x-z.x)+(z.x-y.x)*(seat.z-z.z))/den,v=((z.z-x.z)*(seat.x-z.x)+(x.x-z.x)*(seat.z-z.z))/den,w=1-u-v;
                    if(Mathf.Min(u,Mathf.Min(v,w))>=-.00002f&&Mathf.Abs(u*x.y+v*y.y+w*z.y-seat.y)<=.02f){supported=true;break;}
                }Need(supported,"known radio upper actual base misses main structural triangles");
            }
            return Base(actual,main,positions);
            }
            finally{if(municipalReference!=null)UnityEngine.Object.DestroyImmediate(municipalReference);if(municipalSourceFrame!=null)UnityEngine.Object.DestroyImmediate(municipalSourceFrame);}
        }
        internal static bool TryImportedRigidBaseFeet(JObject source,KromkaPlacedObjectAuthoring marker,RoaMeshSurfaceHeight ground,Func<Mesh,Vector3[]> positions,out Vector3[] feet,out JObject proof)
        {
            feet=null;proof=null;string model=source.Value<string>("model"),asset=null,sourcePrefab=null;int count=0;
            switch(model)
            {
                case "storageChest":asset="SM_Prop_Crate_01.fbx";count=300;break;
                case "jobBoard":asset="SM_Prop_Blackboard_01.fbx";count=272;break;
                case "rustBarrelV1":asset="SM_Prop_Barrel_Old_01.fbx";count=614;break;
                case "cotBed":if(source.Value<string>("prefab")!="cot_bed"||!string.IsNullOrEmpty(source.Value<string>("nativePrefab")))return false;sourcePrefab="cot_bed";asset="SM_Prop_Bedframe_01.fbx";count=436;break;
                case "waterTank":if(source.Value<string>("prefab")!="water_tank"||!string.IsNullOrEmpty(source.Value<string>("nativePrefab"))||RoaWaterCistern.Supports(source.ToObject<LocationObject>())||marker.GetComponentInChildren<RoaWaterCistern>(true)!=null)return false;sourcePrefab="water_tank";asset="SM_Bld_WaterTank_01.fbx";count=1371;break;
                default:return false;
            }
            void RigidNeed(bool ok,string text)=>Need(ok,text+" id="+marker.StableObjectId+" model="+model+" asset="+asset);
            RigidNeed(marker.StableObjectId==source.Value<string>("id")&&marker.ServerArchetypeId==model,"known rigid base source/marker differs");
            if(sourcePrefab==null){sourcePrefab=model=="storageChest"?"storage_chest":model=="jobBoard"?"job_board":"rust_barrel_v1";RigidNeed(source.Value<string>("prefab")==sourcePrefab,"known rigid base authored prefab key differs");}
            else RigidNeed(source.Value<string>("prefab")==sourcePrefab&&string.IsNullOrEmpty(source.Value<string>("nativePrefab")),"known rigid base exact source prefab differs");
            var prefab=RealmOfAshes.Game.RoaApocalypseModels.EnvironmentForSource(sourcePrefab,model);RigidNeed(prefab!=null,"known rigid base reference absent");
            var visual=marker.transform.Find(RealmOfAshes.Game.RoaApocalypseVisuals.ChildName);RigidNeed(visual!=null&&Quaternion.Angle(visual.localRotation,prefab.transform.localRotation)<.001f,"known rigid base visual frame differs");
            var actual=Filters(marker.transform);var reference=prefab.GetComponentsInChildren<MeshFilter>(true).Where(f=>f.sharedMesh!=null&&f.GetComponent<MeshRenderer>()?.enabled==true).ToArray();
            RigidNeed(actual.Length==1&&reference.Length==1,"known rigid base complete native part inventory differs");
            var a=actual[0];var b=reference[0];RigidNeed(a.sharedMesh==b.sharedMesh&&SameTopology(a.sharedMesh,b.sharedMesh)&&positions(a.sharedMesh).Length==count,"known rigid base native mesh/topology differs");
            RigidNeed(UnityEditor.AssetDatabase.GetAssetPath(a.sharedMesh).EndsWith("/"+asset,StringComparison.Ordinal),"known rigid base imported asset differs");
            RigidNeed(Key(a.transform,visual)==Key(b.transform,prefab.transform),"known rigid base native hierarchy differs");
            var am=RealmOfAshes.Game.RoaApocalypseVisuals.ImportedPartMatrix(a.transform,visual);var bm=RealmOfAshes.Game.RoaApocalypseVisuals.ImportedPartMatrix(b.transform,prefab.transform);
            for(int cell=0;cell<16;cell++)RigidNeed(Mathf.Abs(am[cell]-bm[cell])<=.00002f,"known rigid base imported child frame differs");
            RigidNeed((a.transform.lossyScale-b.transform.lossyScale).sqrMagnitude<=1e-8f,"known rigid base imported size differs");
            // The complete authored underside/rim of every actual part carries
            // this exact rigid prefab. Higher casing/bevel vertices are body,
            // not feet; the complete body still enters protected geometry.
            var actualSoleTriangles=new JArray();
            if(model=="jobBoard")
            {
                // This exact A-frame has four tilted sole quads. Its absolute minima
                // are only collinear front edges; retain every real higher rear foot.
                int[] soleVertices={120,121,122,123,124,125,126,127,256,257,258,259,260,261,262,263};int[] soleTriangles={84,85,86,87,176,177,178,179};
                var raw=positions(a.sharedMesh);var indices=new List<int>();
                using(var data=Mesh.AcquireReadOnlyMeshData(a.sharedMesh))for(int si=0;si<a.sharedMesh.subMeshCount;si++)
                {
                    var sub=data[0].GetSubMesh(si);RigidNeed(sub.topology==MeshTopology.Triangles,"known board sole topology is not triangular");for(int j=0;j<sub.indexCount;j++){int at=sub.indexStart+j;indices.Add((a.sharedMesh.indexFormat==UnityEngine.Rendering.IndexFormat.UInt16?data[0].GetIndexData<ushort>()[at]:(int)data[0].GetIndexData<uint>()[at])+sub.baseVertex);}
                }
                RigidNeed(indices.Count==552,"known board sole index revision differs");var rootMatrix=RealmOfAshes.Game.RoaApocalypseVisuals.ImportedPartMatrix(a.transform,marker.transform);
                for(int quad=0;quad<4;quad++)
                {
                    var expected=new HashSet<int>(soleVertices.Skip(quad*4).Take(4));var found=new HashSet<int>();
                    for(int face=0;face<2;face++)
                    {
                        int ordinal=soleTriangles[quad*2+face];var ids=new[]{indices[ordinal*3],indices[ordinal*3+1],indices[ordinal*3+2]};RigidNeed(ids.Distinct().Count()==3&&ids.All(expected.Contains),"known board complete sole quad topology differs");foreach(int index in ids)found.Add(index);
                        var authored=ids.Select(i=>rootMatrix.MultiplyPoint3x4(raw[i])).ToArray();var normal=Vector3.Cross(authored[1]-authored[0],authored[2]-authored[0]);RigidNeed(normal.sqrMagnitude>1e-12f&&normal.normalized.y<=-.5f,"known board sole is not an actual finite downward face");
                        var world=ids.Select(i=>a.transform.TransformPoint(raw[i])).ToArray();RigidNeed(ground.TryHeightRange(world.Min(v=>v.x),world.Max(v=>v.x),world.Min(v=>v.z),world.Max(v=>v.z),out float low,out float high),"known board sole leaves actual indexed soil");
                        RigidNeed(world.Min(v=>v.y)-high>=-.04f&&world.Max(v=>v.y)-low<=.04f,"known board complete sole contact HOLD triangle="+ordinal+" gap["+(world.Min(v=>v.y)-high)+","+(world.Max(v=>v.y)-low)+"]");
                        actualSoleTriangles.Add(new JObject{{"nativeTriangleOrdinal",ordinal},{"actualVertices",new JArray(world.Select(JV))},{"minimumIndexedSoil",low},{"maximumIndexedSoil",high}});
                    }
                    RigidNeed(found.SetEquals(expected),"known board sole quad omits an authored corner");
                }
                feet=soleVertices.Select(i=>a.transform.TransformPoint(raw[i])).ToArray();
            }
            else
            {
                feet=actual.SelectMany(f=>Base(marker.transform,f,positions)).Distinct().ToArray();RigidNeed(feet.Length>=3,"known rigid base authored underside absent");
                var local=feet.Select(marker.transform.InverseTransformPoint).ToArray();bool area=false;for(int i=1;i<local.Length&&!area;i++)for(int j=i+1;j<local.Length;j++){var x=local[i]-local[0];var y=local[j]-local[0];if(Mathf.Abs(x.x*y.z-x.z*y.x)>1e-8f){area=true;break;}}
                RigidNeed(area,"known rigid base must have a finite underside/ring, not one root tip");
            }
            Contact(feet,ground,marker.StableObjectId);
            proof=new JObject{{"kind","importedRigidNativeBase"},{"model",model},{"actualReferencePrefab",UnityEditor.AssetDatabase.GetAssetPath(prefab)},{"actualReferenceMesh",UnityEditor.AssetDatabase.GetAssetPath(a.sharedMesh)},{"actualNativeVertexCount",count},{"allActualPartAuthoredBaseVertices",new JArray(feet.Select(JV))},{"actualNativeSoleTriangles",actualSoleTriangles},{"allImportedPartsAndTopologyVerified",true},{"allAuthoredPartFeetChecked",true},{"notGlobalFourCentimetreCasingBand",true},{"allNativeGeometryStillProtected",true},{"blanketAssemblyExemption",false}};return true;
        }

        internal static Vector3[] ImportedFenceFeet(Transform root,RoaMeshSurfaceHeight ground,Func<Mesh,Vector3[]> positions,out JObject proof)
        {
            string bearingId=root.GetComponent<KromkaPlacedObjectAuthoring>()?.StableObjectId??root.name;void FenceNeed(bool ok,string text)=>Need(ok,text+" id="+bearingId+" asset=SM_Prop_Fence_Wood_Straight_01.fbx");
            var prefab=RealmOfAshes.Game.RoaApocalypseModels.Environment("fenceSegment");FenceNeed(prefab!=null,"known imported fence reference absent");var visual=root.Find(RealmOfAshes.Game.RoaApocalypseVisuals.ChildName);FenceNeed(visual!=null&&Quaternion.Angle(visual.localRotation,Quaternion.identity)<.001f,"known fence visual frame differs");
            var actual=Filters(root);var reference=prefab.GetComponentsInChildren<MeshFilter>(true).Where(f=>f.sharedMesh!=null&&f.GetComponent<MeshRenderer>()?.enabled==true).ToArray();FenceNeed(actual.Length==1&&reference.Length==1,"known fence exact native part inventory differs");var a=actual[0];var b=reference[0];FenceNeed(a.sharedMesh==b.sharedMesh&&SameTopology(a.sharedMesh,b.sharedMesh)&&positions(a.sharedMesh).Length==1096,"known fence native mesh/topology differs");FenceNeed(UnityEditor.AssetDatabase.GetAssetPath(a.sharedMesh).EndsWith("/SM_Prop_Fence_Wood_Straight_01.fbx",StringComparison.Ordinal),"known fence imported asset differs");FenceNeed(Key(a.transform,visual)==Key(b.transform,prefab.transform),"known fence native hierarchy differs");var am=RealmOfAshes.Game.RoaApocalypseVisuals.ImportedPartMatrix(a.transform,visual);var bm=RealmOfAshes.Game.RoaApocalypseVisuals.ImportedPartMatrix(b.transform,prefab.transform);
            for(int cell=0;cell<16;cell++)FenceNeed(Mathf.Abs(am[cell]-bm[cell])<=.00002f,"known fence imported child frame differs");FenceNeed((a.transform.lossyScale-b.transform.lossyScale).sqrMagnitude<=1e-8f,"known fence imported size differs");
            var world=positions(a.sharedMesh).Select(a.transform.TransformPoint).ToArray();var local=world.Select(root.InverseTransformPoint).ToArray();var indices=new List<int>();using(var data=Mesh.AcquireReadOnlyMeshData(a.sharedMesh))for(int si=0;si<a.sharedMesh.subMeshCount;si++){var sub=data[0].GetSubMesh(si);FenceNeed(sub.topology==MeshTopology.Triangles,"known fence requires native triangle topology");for(int j=0;j<sub.indexCount;j++){int at=sub.indexStart+j;indices.Add((a.sharedMesh.indexFormat==UnityEngine.Rendering.IndexFormat.UInt16?data[0].GetIndexData<ushort>()[at]:(int)data[0].GetIndexData<uint>()[at])+sub.baseVertex);}}FenceNeed(indices.Count==1944,"known fence reference index revision requires review");
            var raw=positions(a.sharedMesh);
            string NativeHash(string text){using(var digest=System.Security.Cryptography.SHA256.Create())return BitConverter.ToString(digest.ComputeHash(System.Text.Encoding.UTF8.GetBytes(text))).Replace("-","").ToLowerInvariant();}
            // This is the identical actual654 producer serialization, not rounded world offsets.
            FenceNeed(NativeHash(Newtonsoft.Json.JsonConvert.SerializeObject(raw.Select(JV)))=="715521bc98b9d79233d709d836d9ca62e8fb1430bfbf8711f6aa4361fe7a5384"&&NativeHash(Newtonsoft.Json.JsonConvert.SerializeObject(indices))=="8478920f0775443aa320ee53458520e7559bc22443de72f53a0e155403df0b1b","known fence complete reference geometry revision differs");
            int[,] connections={{30,138,370,21,76,72,450,0,3},{55,395,796,669,5,366,367,0,4},{69,209,165,494,42,34,38,1,4},{69,359,38,42,243,654,655,1,5},{102,383,249,662,55,47,49,2,5},{104,186,55,59,162,125,163,2,4},{136,385,450,63,812,249,224,3,5},{138,187,76,72,622,162,163,3,4},{482,500,317,844,250,255,256,4,6}};
            double[] Delta(int x,int y)=>new[]{(double)raw[x].x-raw[y].x,(double)raw[x].y-raw[y].y,(double)raw[x].z-raw[y].z};
            double[] Cross(double[] x,double[] y)=>new[]{x[1]*y[2]-x[2]*y[1],x[2]*y[0]-x[0]*y[2],x[0]*y[1]-x[1]*y[0]};double Dot(double[] x,double[] y)=>x[0]*y[0]+x[1]*y[1]+x[2]*y[2];
            bool Intersects(int x,int y,int p,int q,int r,out double t,out double u,out double v)
            {
                t=u=v=0;var direction=Delta(y,x);var e1=Delta(q,p);var e2=Delta(r,p);var h=Cross(direction,e2);double determinant=Dot(e1,h);if(determinant==0)return false;var offset=Delta(x,p);u=Dot(offset,h)/determinant;if(u<0||u>1)return false;var cross=Cross(offset,e1);v=Dot(direction,cross)/determinant;if(v<0||u+v>1)return false;t=Dot(e2,cross)/determinant;return t>=0&&t<=1;
            }
            int[] connected={0,1,2,3,4,5,6};int Component(int x){while(connected[x]!=x)x=connected[x];return x;}var graphProof=new JArray();
            for(int link=0;link<connections.GetLength(0);link++)
            {
                int ta=connections[link,0],tb=connections[link,1],x=connections[link,2],y=connections[link,3],p=connections[link,4],q=connections[link,5],r=connections[link,6];var firstTriangle=indices.Skip(ta*3).Take(3).ToArray();var secondTriangle=indices.Skip(tb*3).Take(3).ToArray();
                FenceNeed((firstTriangle.Contains(x)&&firstTriangle.Contains(y)&&new HashSet<int>(secondTriangle).SetEquals(new[]{p,q,r}))||(secondTriangle.Contains(x)&&secondTriangle.Contains(y)&&new HashSet<int>(firstTriangle).SetEquals(new[]{p,q,r})),"known fence structural witness topology differs");
                FenceNeed(Intersects(x,y,p,q,r,out double t,out double u,out double v),"known fence actual structural members do not intersect link="+link);int ca=connections[link,7],cb=connections[link,8];connected[Component(ca)]=Component(cb);graphProof.Add(new JObject{{"componentA",ca},{"componentB",cb},{"triangleA",ta},{"triangleB",tb},{"segmentT",t},{"barycentricU",u},{"barycentricV",v}});
            }
            FenceNeed(Enumerable.Range(0,7).All(i=>Component(i)==Component(0)),"known fence complete structural support graph disconnected");
            var soilSupport=new HashSet<int>{26,27,201,202,351,352,375,376,492,493,516,517};
            var ordinals=new List<int>();var feet=new List<Vector3>();var caps=new JArray();var carriedCaps=new JArray();float nextUnderside=float.PositiveInfinity;
            for(int i=0;i<indices.Count;i+=3)
            {
                var x=local[indices[i]];var y=local[indices[i+1]];var z=local[indices[i+2]];var normal=Vector3.Cross(y-x,z-x);if(normal.sqrMagnitude<1e-12f||normal.normalized.y>=-.5f)continue;
                if(Mathf.Max(x.y,y.y,z.y)>=.1f){nextUnderside=Mathf.Min(nextUnderside,Mathf.Min(x.y,y.y,z.y));continue;}
                ordinals.Add(i/3);var triangle=new[]{world[indices[i]],world[indices[i+1]],world[indices[i+2]]};if(!soilSupport.Contains(i/3)){carriedCaps.Add(new JObject{{"triangle",i/3},{"actualVertices",new JArray(triangle.Select(JV))},{"connectedStructuralSupportVerified",true}});continue;}float minX=triangle.Min(v=>v.x),maxX=triangle.Max(v=>v.x),minZ=triangle.Min(v=>v.z),maxZ=triangle.Max(v=>v.z);FenceNeed(ground.TryHeightRange(minX,maxX,minZ,maxZ,out float low,out float high),"actual finite fence cap leaves indexed soil");
                // A rectangular soil envelope is deliberately conservative for
                // the whole cap: an interior ridge cannot escape a vertex test.
                float minimumGap=triangle.Min(v=>v.y)-high,maximumGap=triangle.Max(v=>v.y)-low;FenceNeed(minimumGap>=-.04f&&maximumGap<=.04f,"actual finite fence cap contact HOLD triangle "+i/3+" gap["+minimumGap+","+maximumGap+"]");feet.AddRange(triangle);caps.Add(new JObject{{"triangle",i/3},{"vertices",new JArray(triangle.Select(JV))},{"minimumConservativeGap",minimumGap},{"maximumConservativeGap",maximumGap}});
            }
            FenceNeed(ordinals.SequenceEqual(new[]{26,27,189,190,196,197,201,202,343,344,351,352,363,364,375,376,492,493,504,505,516,517})&&nextUnderside>.15f,"known fence complete low cap inventory differs");Contact(feet,ground,bearingId);proof=new JObject{{"kind","importedParcelFence"},{"actualReferencePrefab",UnityEditor.AssetDatabase.GetAssetPath(prefab)},{"actualFiniteCapTriangles",caps},{"allElevenNativeCapsClassifiedAndSixSoilSupportsChecked",true},{"actualCarriedPicketCaps",carriedCaps},{"actualStructuralIntersectionGraph",graphProof},{"allSevenNativeStructuralComponentsConnected",true},{"conservativeFiniteCapSoilAABBRanges",true},{"notOnlyGlobalLowestVertexBand",true},{"nextNonBearingUnderside",nextUnderside},{"allNativeGeometryStillProtected",true},{"blanketAssemblyExemption",false}};return feet.Distinct().ToArray();
        }
        private static Vector3[] ConcreteBoundaryWallFeet(RoaSectorSurface.Profile profile,RoaSectorSurface.BoundaryWallFooting plan,JObject source,KromkaPlacedObjectAuthoring marker,RoaMeshSurfaceHeight ground,Bounds bounds,float minimum,float maximum,MeshFilter[] nativeParts,Func<Mesh,Vector3[]> positions,out JObject proof)
        {
            RoaSectorSurface.ValidateNativeBoundaryWallFooting(profile,plan,marker,bounds);
            var surface=UnityEngine.Object.FindObjectsByType<RoaSectorSurface>(FindObjectsInactive.Include,FindObjectsSortMode.None).Single(s=>s.Sector==profile);var filter=surface.NativeBoundaryWallFooting(plan.id);
            Need(filter!=null&&filter.sharedMesh!=null,"planned native concrete mesh absent");var collider=filter.GetComponent<MeshCollider>();var renderer=filter.GetComponent<MeshRenderer>();
            Need(collider!=null&&collider.enabled&&!collider.isTrigger&&collider.sharedMesh==filter.sharedMesh&&renderer!=null&&renderer.enabled&&renderer.sharedMaterial!=null&&renderer.sharedMaterial.name=="SectorBridge"&&renderer.sharedMaterial.GetTexture("_GroundAlbedo")!=null,"planned concrete collider/material differs");
            Need(filter.sharedMesh.vertexCount==8&&filter.sharedMesh.triangles.SequenceEqual(RoaSectorSurface.BoundaryWallFootingIndices()),"planned concrete is not the exact closed8vertex prism");
            var vertices=filter.sharedMesh.vertices.Select(filter.transform.TransformPoint).ToArray();float targetBottom=Mathf.Max(minimum-plan.footEmbed,maximum+plan.minimumExposedHeight-bounds.size.y),cap=targetBottom+plan.footEmbed,bottom=minimum-plan.groundEmbed;Quaternion yaw=Quaternion.Euler(0,plan.yawRadians*Mathf.Rad2Deg,0);
            var local=new[]{new Vector3(-plan.halfX,bottom,-plan.halfZ),new Vector3(plan.halfX,bottom,-plan.halfZ),new Vector3(plan.halfX,bottom,plan.halfZ),new Vector3(-plan.halfX,bottom,plan.halfZ),new Vector3(-plan.halfX,cap,-plan.halfZ),new Vector3(plan.halfX,cap,-plan.halfZ),new Vector3(plan.halfX,cap,plan.halfZ),new Vector3(-plan.halfX,cap,plan.halfZ)};
            Need(source.Value<string>("id")==plan.objectId&&source.Value<string>("model")==plan.model&&source.Value<string>("collision")=="solid"&&Mathf.Abs(source["position"].Value<float>("x")-plan.x)<.0001f&&Mathf.Abs(source["position"].Value<float>("z")-plan.z)<.0001f&&source["position"].Value<float>("y")==0f&&source["rotation"].Value<float>("x")==0f&&source["rotation"].Value<float>("z")==0f&&Mathf.Abs(source["rotation"].Value<float>("y")-plan.yawRadians)<.00001f&&source["scale"].Value<float>("x")==1f&&source["scale"].Value<float>("y")==1f&&source["scale"].Value<float>("z")==1f,"canonical native wall source/TRS differs");
            var collision=(source["collisionParts"] as JArray)?.OfType<JObject>().ToArray();Need(collision?.Length==1&&collision[0]["center"].Value<float>("x")==0f&&collision[0]["center"].Value<float>("z")==0f&&Mathf.Abs(collision[0]["size"].Value<float>("x")-7.2f)<.00001f&&Mathf.Abs(collision[0]["size"].Value<float>("z")-.66f)<.00001f,"canonical wall blocker differs");
            for(int i=0;i<8;i++){Vector3 expected=yaw*new Vector3(local[i].x,0,local[i].z)+new Vector3(plan.x,local[i].y,plan.z);Need((vertices[i]-expected).sqrMagnitude<1e-8f,"actual closed concrete vertex differs");Need(Mathf.Abs(local[i].x)<plan.canonicalBlockerHalfX&&Mathf.Abs(local[i].z)<plan.canonicalBlockerHalfZ,"concrete leaves existing server blocker");Need(!RoaSectorSurface.IsWaterAt(profile,vertices[i].x,vertices[i].z),"concrete footing enters water");}
            var body= nativeParts.SelectMany(f=>positions(f.sharedMesh).Select(f.transform.TransformPoint)).ToArray();float low=body.Min(v=>v.y);var feet=body.Where(v=>v.y<=low+.001f).ToArray();Need(feet.Length>=3,"all actual native low caps absent");float minGap=float.PositiveInfinity,maxGap=float.NegativeInfinity;
            var realBoxes=marker.GetComponentsInChildren<BoxCollider>(true).Where(c=>c.enabled&&!c.isTrigger).ToArray();Need(realBoxes.Length>0,"existing native wall BoxCollider footprint missing");
            Need(realBoxes.Any(c=>vertices.All(vertex=>{Vector3 v=c.transform.InverseTransformPoint(vertex)-c.center;return Mathf.Abs(v.x)<=c.size.x*.5f+.00001f&&Mathf.Abs(v.z)<=c.size.z*.5f+.00001f;})),"whole concrete slab leaves one actual convex native collider XZ footprint");
            foreach(var foot in feet){Vector3 flat=Quaternion.Inverse(yaw)*(foot-new Vector3(plan.x,0,plan.z));Need(Mathf.Abs(flat.x)<plan.halfX&&Mathf.Abs(flat.z)<plan.halfZ,"actual native foot leaves concrete cap");float gap=foot.y-cap;minGap=Mathf.Min(minGap,gap);maxGap=Mathf.Max(maxGap,gap);Need(Mathf.Abs(gap+plan.footEmbed)<.0015f,"actual native cap/contact differs");}
            Need(Mathf.Abs(bounds.min.y-targetBottom)<.0015f&&bounds.max.y-maximum>=1.2f,"planned concrete seating hides native wall");
            proof=new JObject{{"schema","roa.actualKnownProducerBearing.v1"},{"kind","urbanBoundaryWallConcreteFooting"},{"planId",plan.id},{"minimumSoil",minimum},{"maximumSoil",maximum},{"actualBottom",bounds.min.y},{"minimumVisibleNativeHeight",bounds.max.y-maximum},{"actualSupportVertices",new JArray(vertices.Select(JV))},{"actualSupportIndices",JArray.FromObject(filter.sharedMesh.triangles)},{"actualSupportColliderAndMaterialVerified",true},{"allActualNativeFeetSeatedOnVerifiedConcrete",true},{"nativeFootMinimumGapToCap",minGap},{"nativeFootMaximumGapToCap",maxGap},{"plinthBottom",bottom},{"plinthCap",cap},{"canonicalAndNativeColliderXZContainment",true},{"allNativeGeometryStillProtected",true},{"blanketAssemblyExemption",false}};return feet;
        }
        internal static Vector3[] BoundaryWallFeet(JObject source,KromkaPlacedObjectAuthoring marker,RoaMeshSurfaceHeight ground,Func<Mesh,Vector3[]> positions,out JObject proof,RoaSectorSurface.Profile profile=null)
        {
            Need(source.Value<string>("model")=="scrapWallSegment"&&source["urbanPlacement"]?.Value<string>("kind")=="dry-boundary-wall"&&source["urbanPlacement"]?.Value<string>("support")=="individual-terrain-contact"&&(source["tags"] as JArray)?.Values<string>().Contains("urban-dry-boundary")==true,"unknown individual wall producer");
            Need(marker.StableObjectId==source.Value<string>("id")&&marker.GameplayTags.Contains("urban-dry-boundary"),"actual wall marker/source differs");
            Vector3 rotation=V(source["rotation"]);Need(Mathf.Abs(rotation.x)<1e-6f&&Mathf.Abs(rotation.z)<1e-6f,"pitched boundary wall requires separate stepped support");
            var trs=new JObject{["sourceTRS"]=new JObject{["position"]=(source["surfaceSourcePosition"]??source["position"]).DeepClone(),["rotation"]=source["rotation"].DeepClone(),["scale"]=source["scale"].DeepClone()}};Frame(marker.transform,trs,marker.transform.position.y);
            var prefab=RealmOfAshes.Game.RoaApocalypseModels.Environment("scrapWallSegment");Need(prefab!=null,"known imported wall reference absent");var visual=marker.transform.Find(RealmOfAshes.Game.RoaApocalypseVisuals.ChildName);Need(visual!=null&&Quaternion.Angle(visual.localRotation,Quaternion.identity)<.001f,"known wall native visual frame differs");
            var actual=Filters(marker.transform).ToDictionary(f=>Key(f.transform,visual),StringComparer.Ordinal);var reference=prefab.GetComponentsInChildren<MeshFilter>(true).Where(f=>f.sharedMesh!=null&&f.GetComponent<MeshRenderer>()?.enabled==true).ToDictionary(f=>Key(f.transform,prefab.transform),StringComparer.Ordinal);
            Need(actual.Count>0&&actual.Keys.OrderBy(k=>k).SequenceEqual(reference.Keys.OrderBy(k=>k)),"known wall complete imported part inventory differs");
            foreach(string key in actual.Keys)
            {
                var a=actual[key];var b=reference[key];Need(a.sharedMesh==b.sharedMesh&&SameTopology(a.sharedMesh,b.sharedMesh),"known wall imported mesh/topology differs");var am=RealmOfAshes.Game.RoaApocalypseVisuals.ImportedPartMatrix(a.transform,visual);var bm=RealmOfAshes.Game.RoaApocalypseVisuals.ImportedPartMatrix(b.transform,prefab.transform);
                for(int cell=0;cell<16;cell++)Need(Mathf.Abs(am[cell]-bm[cell])<=.00002f,"known wall native child transform differs");Need((a.transform.lossyScale-b.transform.lossyScale).sqrMagnitude<=1e-8f,"known wall imported size differs");
            }
            var renderers=marker.GetComponentsInChildren<Renderer>(true).Where(r=>r.enabled&&!(r is ParticleSystemRenderer)&&!(r is LineRenderer)&&!(r is TrailRenderer)).ToArray();Need(renderers.Length==actual.Count&&renderers.All(r=>r.gameObject.activeInHierarchy),"unaccounted boundary wall rendering geometry");Bounds bounds=renderers[0].bounds;foreach(var r in renderers.Skip(1))bounds.Encapsulate(r.bounds);
            int nx=Mathf.Max(1,Mathf.CeilToInt(bounds.size.x/.5f)),nz=Mathf.Max(1,Mathf.CeilToInt(bounds.size.z/.5f));Need(nx*nz<=1024,"unclassified large urban boundary structure");float minimum=float.PositiveInfinity,maximum=float.NegativeInfinity;
            for(int x=0;x<=nx;x++)for(int z=0;z<=nz;z++){float px=Mathf.Lerp(bounds.min.x,bounds.max.x,x/(float)nx),pz=Mathf.Lerp(bounds.min.z,bounds.max.z,z/(float)nz);Need(ground.TryHeight(px,pz,out float h),"actual boundary wall leaves indexed soil");minimum=Mathf.Min(minimum,h);maximum=Mathf.Max(maximum,h);}
            Need(ground.TryHeightRange(bounds.min.x,bounds.max.x,bounds.min.z,bounds.max.z,out minimum,out maximum),"actual clipped indexed wall support absent");
            var concretePlans=(profile?.boundaryWallFootings??Array.Empty<RoaSectorSurface.BoundaryWallFooting>()).Where(f=>f.objectId==marker.StableObjectId).ToArray();Need(concretePlans.Length<=1,"duplicate concrete footing source plan");
            if(concretePlans.Length==1)return ConcreteBoundaryWallFeet(profile,concretePlans[0],source,marker,ground,bounds,minimum,maximum,actual.Values.ToArray(),positions,out proof);
            Need(maximum-minimum<=bounds.size.y-1.2f,"actual boundary slope requires stepped wall sections");Need(Mathf.Abs(bounds.min.y-(minimum-.025f))<=.0015f,"actual boundary wall does not match minimum-soil seating producer");
            var vertices=actual.Values.SelectMany(f=>positions(f.sharedMesh).Select(f.transform.TransformPoint)).ToArray();float bottom=vertices.Min(v=>v.y);var feet=vertices.Where(v=>v.y<=bottom+.001f).ToArray();Need(feet.Length>=3,"actual wall bottom patch absent");
            foreach(var foot in feet){Need(ground.TryHeight(foot.x,foot.z,out float h),"actual wall foot leaves soil");Need(foot.y-h<=.04f,"actual wall foot floats above soil");}
            proof=new JObject{{"schema","roa.actualKnownProducerBearing.v1"},{"kind","urbanBoundaryWall"},{"actualReferencePrefab",UnityEditor.AssetDatabase.GetAssetPath(prefab)},{"minimumSoil",minimum},{"maximumSoil",maximum},{"actualBottom",bounds.min.y},{"actualVisibleHeightAboveHighSoil",bounds.max.y-maximum},{"sourceProducerUnembeddedHeightAllowance",1.2f},{"lowSideEmbed",.025f},{"actualSamplingCount",(nx+1)*(nz+1)},{"clippedIndexedTriangleExtremaChecked",true},{"minimumSoilSeatChecked",true},{"intentionalHighSideEmbed",true},{"allNativeGeometryStillProtected",true},{"blanketAssemblyExemption",false}};return feet;
        }
        // Exact imported root cones are soil-penetrating solids, not flat props.
        // A closed native triangle fan joins one buried tip to a complete exposed
        // upper ring. Actual edge/soil intersections form the contact curve.
        internal static bool TryRootedTreeFeet(RoaSectorSurface.Profile profile,JObject source,KromkaPlacedObjectAuthoring marker,RoaMeshSurfaceHeight ground,Func<Mesh,Vector3[]> positions,out Vector3[] feet,out JObject proof)
        {
            feet=null;proof=null;string model=source.Value<string>("model"),name=model=="deadwood"||model=="deadTreeA"?"SM_Env_Tree_Dead_01":model=="deadTreeB"?"SM_Env_Tree_Dead_02":model=="deadTreeC"?"SM_Env_Tree_Dead_03":null;if(name==null)return false;
            void TreeNeed(bool ok,string text)=>Need(ok,text+" id="+marker.StableObjectId+" model="+model+" asset="+name);
            string sourcePrefab=model=="deadwood"?"deadwood":model=="deadTreeA"?"dead_tree_a":model=="deadTreeB"?"dead_tree_b":"dead_tree_c";
            TreeNeed(source.Value<string>("prefab")==sourcePrefab&&source.Value<string>("role")=="scenery"&&source.Value<string>("collision")=="none"&&source.Value<bool?>("nativeSupport")!=true&&source["entity"]==null,"unknown rooted tree source producer");
            TreeNeed(marker.StableObjectId==source.Value<string>("id")&&marker.ServerArchetypeId==model&&marker.ServerAuthoritative&&!marker.BlocksMovement,"rooted tree marker/source identity differs");
            if(source["resourceType"]!=null)TreeNeed(source.Value<string>("resourceType")=="wood"&&source.Value<int?>("hp")>0&&source.Value<int?>("maxHp")>=source.Value<int?>("hp")&&marker.GameplayTags.Contains("resource")&&marker.GameplayTags.Contains("wood"),"rooted tree resource identity differs");
            Vector3 authored=V(source["surfaceSourcePosition"]??source["position"]),rotation=V(source["rotation"]),scale=V(source["scale"]);TreeNeed(rotation.x==0&&rotation.z==0&&scale.x>0&&scale.x==scale.y&&scale.x==scale.z,"rooted tree authored frame is unsupported");
            var changes=(profile.placements??Array.Empty<RoaSectorSurface.Placement>()).Where(p=>p.id==marker.StableObjectId).ToArray();TreeNeed(changes.Length<=1&&!changes.Any(p=>p.remove),"ambiguous rooted tree placement");float x=changes.Length==1?changes[0].x:authored.x,z=changes.Length==1?changes[0].z:authored.z;
            TreeNeed(Mathf.Abs(marker.transform.position.x-x)<.0001f&&Mathf.Abs(marker.transform.position.z-z)<.0001f&&Quaternion.Angle(marker.transform.rotation,Quaternion.Euler(rotation*Mathf.Rad2Deg))<.001f&&(marker.transform.localScale-scale).sqrMagnitude<1e-8f,"actual rooted tree source frame differs");
            var prefab=model=="deadwood"?RealmOfAshes.Game.RoaApocalypseModels.EnvironmentForSource(sourcePrefab,model):RealmOfAshes.Game.RoaApocalypseModels.Environment(model);TreeNeed(prefab!=null&&prefab.name==name&&UnityEditor.AssetDatabase.GetAssetPath(prefab).EndsWith("/Environment/"+name+".prefab",StringComparison.Ordinal),"unknown rooted tree native prefab");
            var visual=marker.transform.Find(RealmOfAshes.Game.RoaApocalypseVisuals.ChildName);TreeNeed(visual!=null&&Quaternion.Angle(visual.localRotation,Quaternion.identity)<.001f,"rooted tree native visual frame differs");
            bool ReferenceActive(Transform part){for(var t=part;t!=null;t=t.parent){if(!t.gameObject.activeSelf)return false;if(t==prefab.transform)return true;}return false;}
            var actual=Filters(marker.transform);var reference=prefab.GetComponentsInChildren<MeshFilter>(true).Where(f=>f.sharedMesh!=null&&f.GetComponent<MeshRenderer>()?.enabled==true&&ReferenceActive(f.transform)).ToArray();TreeNeed(actual.Length==1&&reference.Length==1,"rooted tree complete native part inventory differs: actual="+actual.Length+", reference="+reference.Length);var a=actual[0];var b=reference[0];
            TreeNeed(a.sharedMesh==b.sharedMesh&&SameTopology(a.sharedMesh,b.sharedMesh)&&UnityEditor.AssetDatabase.GetAssetPath(a.sharedMesh).EndsWith("/Models/"+name+".fbx",StringComparison.Ordinal),"rooted tree actual mesh/topology reference differs");var am=RealmOfAshes.Game.RoaApocalypseVisuals.ImportedPartMatrix(a.transform,visual);var bm=RealmOfAshes.Game.RoaApocalypseVisuals.ImportedPartMatrix(b.transform,prefab.transform);
            for(int cell=0;cell<16;cell++)TreeNeed(Mathf.Abs(am[cell]-bm[cell])<.00002f,"rooted tree native part frame differs");TreeNeed((a.transform.lossyScale-b.transform.lossyScale).sqrMagnitude<1e-8f,"rooted tree imported native size differs");
            var native=positions(a.sharedMesh);var refNative=positions(b.sharedMesh);TreeNeed(native.Length==refNative.Length&&native.Zip(refNative,(u,v)=>u.Equals(v)).All(v=>v),"rooted tree all native vertices differ");var world=native.Select(a.transform.TransformPoint).ToArray();TreeNeed(world.All(v=>float.IsFinite(v.x)&&float.IsFinite(v.y)&&float.IsFinite(v.z)),"nonfinite rooted tree native mesh");
            var triangles=new List<int>();using(var data=Mesh.AcquireReadOnlyMeshData(a.sharedMesh))for(int si=0;si<a.sharedMesh.subMeshCount;si++){var sub=data[0].GetSubMesh(si);TreeNeed(sub.topology==UnityEngine.MeshTopology.Triangles&&sub.indexCount%3==0,"rooted native topology is not triangles");for(int j=0;j<sub.indexCount;j++){int q=sub.indexStart+j;triangles.Add((a.sharedMesh.indexFormat==UnityEngine.Rendering.IndexFormat.UInt16?data[0].GetIndexData<ushort>()[q]:(int)data[0].GetIndexData<uint>()[q])+sub.baseVertex);}}
            bool nativeBasal=model=="deadwood";var classification=nativeBasal?native:world;float plane=nativeBasal?(native.Min(v=>v.y)+native.Where(v=>v.y>native.Min(q=>q.y)).Min(v=>v.y))*.5f:marker.transform.position.y;var fans=new Dictionary<Vector3,List<Vector3[]>>();for(int i=0;i<triangles.Count;i+=3){var t=new[]{classification[triangles[i]],classification[triangles[i+1]],classification[triangles[i+2]]};var low=t.Where(v=>v.y<plane).Distinct().ToArray();var high=t.Where(v=>v.y>plane).Distinct().ToArray();if(low.Length==1&&high.Length==2){if(!fans.TryGetValue(low[0],out var fan))fans[low[0]]=fan=new List<Vector3[]>();fan.Add(high);}}
            var candidates=new List<(Vector3 tip,Vector3[] ring,double area)>();foreach(var entry in fans)
            {
                var edges=entry.Value;var vertices=edges.SelectMany(v=>v).Distinct().ToArray();if(vertices.Length<3||edges.Count!=vertices.Length)continue;var adjacency=vertices.ToDictionary(v=>v,v=>new List<Vector3>());foreach(var edge in edges){adjacency[edge[0]].Add(edge[1]);adjacency[edge[1]].Add(edge[0]);}if(adjacency.Values.Any(v=>v.Count!=2||v[0].Equals(v[1])))continue;
                var ordered=new List<Vector3>();Vector3 start=vertices[0],current=start,previous=default;bool first=true;do{if(ordered.Contains(current))break;ordered.Add(current);var next=adjacency[current];Vector3 following=first||!next[0].Equals(previous)?next[0]:next[1];previous=current;current=following;first=false;}while(!current.Equals(start));if(!current.Equals(start)||ordered.Count!=vertices.Length)continue;
                double area=0;bool positive=false,negative=false;for(int i=0;i<ordered.Count;i++){var u=ordered[i];var v=ordered[(i+1)%ordered.Count];area+=(double)u.x*v.z-(double)v.x*u.z;double side=((double)v.x-u.x)*((double)entry.Key.z-u.z)-((double)v.z-u.z)*((double)entry.Key.x-u.x);positive|=side>0;negative|=side<0;}
                // Check convexity independently of winding; a self-crossing or
                // folded upper ring cannot define the proved native root cone.
                bool convex=true;for(int i=0;i<ordered.Count;i++){var u=ordered[i];var v=ordered[(i+1)%ordered.Count];bool pos=false,neg=false;foreach(var q in ordered){double cross=((double)v.x-u.x)*((double)q.z-u.z)-((double)v.z-u.z)*((double)q.x-u.x);pos|=cross>0;neg|=cross<0;}if(pos&&neg)convex=false;}
                if(!convex||positive&&negative||Math.Abs(area)<=1e-10)continue;candidates.Add((entry.Key,ordered.ToArray(),Math.Abs(area)*.5));
            }
            TreeNeed(candidates.Count>0,"actual native root-plane has no closed convex lower cone");var ranked=candidates.OrderByDescending(v=>v.area).ToArray();var cone=ranked[0];TreeNeed(!ranked.Skip(1).Any(c=>Math.Abs(c.area-cone.area)<=1e-10),"ambiguous native main root cone");
            if(nativeBasal)
            {
                TreeNeed(source.Value<string>("resourceType")=="wood"&&source.Value<int?>("hp")>0&&source.Value<int?>("maxHp")>=source.Value<int?>("hp"),"exact deadwood resource identity differs");
                TreeNeed(RoaSectorSurface.TryNativeDeadwoodRootPoints(marker,positions,out var actualTip,out var actualRing),"exact deadwood native root reference absent");
                TreeNeed(cone.tip.Equals(native[2])&&new HashSet<Vector3>(cone.ring).SetEquals(new[]{native[0],native[1],native[13],native[9],native[6],native[3]}),"actual lower cone differs from exact closed six-edge native reference");
                plane=a.transform.TransformPoint(new Vector3(cone.tip.x,plane,cone.tip.z)).y;var mappedRing=cone.ring.Select(a.transform.TransformPoint).ToArray();var mappedTip=a.transform.TransformPoint(cone.tip);
                TreeNeed(mappedTip.Equals(actualTip)&&new HashSet<Vector3>(mappedRing).SetEquals(actualRing),"actual native cone mapping differs");double area=0;for(int i=0;i<mappedRing.Length;i++){var u=mappedRing[i];var v=mappedRing[(i+1)%mappedRing.Length];area+=(double)u.x*v.z-(double)v.x*u.z;}cone=(mappedTip,mappedRing,Math.Abs(area)*.5);
            }
            TreeNeed(cone.tip.y<plane&&cone.ring.All(v=>v.y>plane),"actual root-plane does not cut native closed cone");TreeNeed(ground.TryHeight(cone.tip.x,cone.tip.z,out float tipSoil)&&tipSoil>cone.tip.y+.00001f,"actual native trunk tip is not embedded in indexed soil");
            TreeNeed(ground.TryHeightRange(cone.ring.Min(v=>v.x),cone.ring.Max(v=>v.x),cone.ring.Min(v=>v.z),cone.ring.Max(v=>v.z),out float minimum,out float maximum)&&cone.ring.Min(v=>v.y)>maximum+.00001f,"indexed soil buries the actual native upper root ring");
            var contacts=new List<Vector3>();foreach(var upper in cone.ring){Vector3 lower=cone.tip,high=upper;for(int iteration=0;iteration<28;iteration++){Vector3 mid=Vector3.Lerp(lower,high,.5f);TreeNeed(ground.TryHeight(mid.x,mid.z,out float soil),"actual native root leaves indexed soil");if(mid.y>soil)high=mid;else lower=mid;}Vector3 contact=Vector3.Lerp(lower,high,.5f);TreeNeed(ground.TryHeight(contact.x,contact.z,out float h)&&Mathf.Abs(contact.y-h)<.001f,"native cone/soil intersection did not converge");contacts.Add(contact);}
            feet=contacts.ToArray();Contact(feet,ground,marker.StableObjectId);proof=new JObject{{"schema","roa.actualKnownProducerBearing.v1"},{"kind","rootedImportedTreeSolidIntersection"},{"actualReferencePrefab",UnityEditor.AssetDatabase.GetAssetPath(prefab)},{"actualReferenceMesh",UnityEditor.AssetDatabase.GetAssetPath(a.sharedMesh)},{"actualNativeRootPlane",plane},{"actualClosedConeTip",JV(cone.tip)},{"actualClosedUpperRing",new JArray(cone.ring.Select(JV))},{"actualClosedUpperRingProjectedArea",cone.area},{"actualTipSoil",tipSoil},{"actualUpperFootprintMinimumSoil",minimum},{"actualUpperFootprintMaximumSoil",maximum},{"actualSoilIntersectionContacts",new JArray(feet.Select(JV))},{"fullActualNativeGeometryProtected",true},{"pivotOnlyAcceptance",false},{"blanketNegativeCapExemption",false}};return true;
        }
        internal static bool TryRootedBushFeet(RoaSectorSurface.Profile profile,JObject source,KromkaPlacedObjectAuthoring marker,RoaMeshSurfaceHeight ground,Func<Mesh,Vector3[]> positions,out Vector3[] feet,out JObject proof)
        {
            feet=null;proof=null;if(source.Value<string>("model")!="dryBush")return false;
            Need(source.Value<string>("prefab")=="dry_bush"&&source.Value<string>("role")=="scenery"&&source.Value<string>("collision")=="none"&&source["resourceType"]==null&&source["entity"]==null&&source.Value<bool?>("nativeSupport")!=true,"unknown native multistem source");
            var tags=(source["tags"] as JArray??new JArray()).Values<string>().ToArray();Need(tags.Contains("scatter")&&tags.Contains("zone-kit")&&marker.StableObjectId==source.Value<string>("id"),"native multistem source identity differs");Vector3 authored=V(source["surfaceSourcePosition"]??source["position"]),rotation=V(source["rotation"]),scale=V(source["scale"]);Need(authored.y==0&&rotation.x==0&&rotation.z==0&&scale.x>0&&scale.x==scale.y&&scale.y==scale.z,"unsupported native multistem authored frame");
            var moves=(profile.placements??Array.Empty<RoaSectorSurface.Placement>()).Where(p=>p.id==marker.StableObjectId).ToArray();Need(moves.Length<=1&&!moves.Any(p=>p.remove),"ambiguous native plant placement");float x=moves.Length==1?moves[0].x:authored.x,z=moves.Length==1?moves[0].z:authored.z;Need(Mathf.Abs(marker.transform.position.x-x)<.0001f&&Mathf.Abs(marker.transform.position.z-z)<.0001f&&Quaternion.Angle(marker.transform.rotation,Quaternion.Euler(rotation*Mathf.Rad2Deg))<.001f&&(marker.transform.localScale-scale).sqrMagnitude<1e-8f,"actual native multistem frame differs");
            Need(RoaSectorSurface.TryNativeBushStemPoints(marker,positions,out var caps,out var rings,out var edges),"actual native multistem reference absent");var prefab=RealmOfAshes.Game.RoaApocalypseModels.Environment("dryBush");var actual=Filters(marker.transform);Need(actual.Length==1&&UnityEditor.AssetDatabase.GetAssetPath(prefab).EndsWith("/Environment/SM_Env_Bushes_01.prefab",StringComparison.Ordinal)&&UnityEditor.AssetDatabase.GetAssetPath(actual[0].sharedMesh).EndsWith("/Models/SM_Env_Bushes_01.fbx",StringComparison.Ordinal),"actual native multistem asset differs");
            var contacts=new List<Vector3>();float minimumBurial=float.PositiveInfinity,minimumExposure=float.PositiveInfinity;for(int s=0;s<6;s++)
            {
                Need(ground.TryHeightRange(caps[s].Min(v=>v.x),caps[s].Max(v=>v.x),caps[s].Min(v=>v.z),caps[s].Max(v=>v.z),out float capMinimum,out float capMaximum),"native root cap leaves actual saved ground");float burial=capMinimum-caps[s].Max(v=>v.y);Need(burial>.00001f,"actual native stem cap is not fully embedded");minimumBurial=Mathf.Min(minimumBurial,burial);
                Need(ground.TryHeightRange(rings[s].Min(v=>v.x),rings[s].Max(v=>v.x),rings[s].Min(v=>v.z),rings[s].Max(v=>v.z),out float minimum,out float maximum),"native upper stem leaves actual saved ground");float exposed=rings[s].Min(v=>v.y)-maximum;Need(exposed>.00001f,"indexed soil buries an actual upper stem ring");minimumExposure=Mathf.Min(minimumExposure,exposed);
            }
            foreach(var edge in edges)
            {
                Vector3 lower=edge[0],upper=edge[1];Need(ground.TryHeight(lower.x,lower.z,out float lowSoil)&&lower.y<lowSoil&&ground.TryHeight(upper.x,upper.z,out float highSoil)&&upper.y>highSoil,"actual native stem side does not cross soil");for(int i=0;i<28;i++){Vector3 middle=Vector3.Lerp(lower,upper,.5f);Need(ground.TryHeight(middle.x,middle.z,out float h),"actual native stem side leaves soil");if(middle.y>h)upper=middle;else lower=middle;}Vector3 at=Vector3.Lerp(lower,upper,.5f);Need(ground.TryHeight(at.x,at.z,out float soil)&&Mathf.Abs(at.y-soil)<.001f,"actual native stem/soil intersection did not converge");contacts.Add(at);
            }
            feet=contacts.ToArray();Contact(feet,ground,marker.StableObjectId);proof=new JObject{{"schema","roa.actualKnownProducerBearing.v1"},{"kind","nativeMultistemBushSolidIntersection"},{"actualReferencePrefab",UnityEditor.AssetDatabase.GetAssetPath(prefab)},{"actualReferenceMesh",UnityEditor.AssetDatabase.GetAssetPath(actual[0].sharedMesh)},{"actualStemCount",6},{"actualRootCapVertices",new JArray(caps.SelectMany(v=>v).Select(JV))},{"actualUpperRingVertices",new JArray(rings.SelectMany(v=>v).Select(JV))},{"actualNativeSideSoilIntersections",new JArray(feet.Select(JV))},{"minimumWholeCapBurial",minimumBurial},{"minimumUpperRingExposure",minimumExposure},{"actualNativeTopologyAndRawReferenceVerified",true},{"nonReadableRuntimeMeshReadRequired",false},{"fullActualNativeGeometryProtected",true},{"pivotOnlyAcceptance",false},{"terrainFlattenedOrNativeSizeChanged",false}};return true;
        }
        private static Vector3[] BankCrateFeet(Transform root,Func<Mesh,Vector3[]> positions)
        {
            // Same conservative per-part bases plus global low band as the
            // default capture. Only real placement changes; contact stays strict.
            var parts=Filters(root);Need(parts.Length>0,"actual native bank cargo absent");var actual=parts.SelectMany(f=>positions(f.sharedMesh).Select(f.transform.TransformPoint)).ToArray();float bottom=actual.Min(v=>v.y);
            return parts.SelectMany(f=>Base(root,f,positions)).Concat(actual.Where(v=>v.y<=bottom+.04f)).Distinct().ToArray();
        }
        internal bool TryFeet(RoaSectorSurface.Profile p,JObject source,KromkaPlacedObjectAuthoring marker,IReadOnlyDictionary<string,KromkaPlacedObjectAuthoring> markers,RoaMeshSurfaceHeight ground,Func<Mesh,Vector3[]> positions,out Vector3[] feet,out JObject proof)
        {
            if(source["urbanPlacement"]?.Value<string>("kind")=="dry-boundary-wall")
            {
                feet=BoundaryWallFeet(source,marker,ground,positions,out proof,p);
                if(currentFittedBoundaryIds.Contains(source.Value<string>("id")))
                {
                    proof["currentRendererEnvelope"]=CurrentBoundaryRendererReference(source,marker);proof["currentFullReferenceVerified"]=true;proof["oldWorldAABBCompared"]=false;proof["backedBoundarySourceSuccessor"]=backedBoundarySourceSuccessor.DeepClone();proof["historicalNativeMeasurementSHA256"]=measurementSHA;
                }
                else{Measured(marker.transform,p.zoneId,source.Value<string>("id"),positions,true);proof["originalBoundaryRendererEnvelopePopulationVerified"]=true;proof["nativeMeasurementSHA256"]=measurementSHA;}
                proof["tableSHA256"]=tableSHA;return true;
            }
            feet=null;proof=null;string id=source.Value<string>("id");var recipes=new[]{appearance["additions"] as JArray,appearance["replacements"] as JArray}.Where(a=>a!=null).SelectMany(a=>a.OfType<JObject>()).Where(r=>r.Value<string>("id")==id).ToArray();Need(recipes.Length<=1,"duplicate producer owner recipe");JObject recipe=recipes.SingleOrDefault();string kind=recipe?.Value<string>("type");if(KnownImportedAppearanceRecipe(recipe))kind="authoredImportedPrefab";if(recipe?.Value<string>("prefab")=="SM_Prop_Generator_01"||recipe?.Value<string>("prefab")=="SM_Prop_Pipes_Valves_01")Need(source.Value<string>("model")=="cargoStack"&&source.Value<string>("nativePrefab")==recipe.Value<string>("prefab")&&string.IsNullOrEmpty(source.Value<string>("prefab")),"exact municipal support source/recipe differs");if(id=="city_bank_roof")kind="bankRoof";if(source.Value<string>("model")=="scrapWatchTower"||source.Value<string>("model")=="relayAntenna")kind="importedRadioTower";
            if(source.Value<string>("model")=="fenceSegment")kind="importedParcelFence";
            if(id=="bank_crates"){Need(source.Value<string>("model")=="cargoStack"&&source.Value<string>("prefab")=="cargo_stack"&&source["urbanPlacement"]?.Value<string>("kind")=="bank-assembly"&&source["urbanPlacement"]?.Value<string>("support")=="local-bank-footing","unknown native bank cargo source");kind="nativeBankCrateFloorSeating";}
            if(kind!="bankRoof"&&kind!="marketStall"&&kind!="civicCanopy"&&kind!="importedRadioTower"&&kind!="importedParcelFence"&&kind!="authoredImportedPrefab"&&kind!="nativeBankCrateFloorSeating")return false;
            if(kind=="importedRadioTower"&&recipe!=null)Need(id=="plaza_landmark"&&recipe.Value<string>("id")==id&&source.Value<string>("model")=="relayAntenna"&&source.Value<string>("prefab")=="relay_antenna"&&source.Value<string>("nativePrefab")=="SM_Bld_RadioTower_01"&&source["urbanPlacement"]?.Value<string>("kind")=="municipal-object"&&(V(source["scale"])-Vector3.one).sqrMagnitude<1e-10f,"municipal radio bound source/producer differs");
            var attachment=((JArray)table["assemblies"]).OfType<JObject>().SingleOrDefault(r=>r.Value<string>("zoneId")==p.zoneId&&r.Value<string>("objectId")==id);var root=((JArray)table["rows"]).OfType<JObject>().SingleOrDefault(r=>r.Value<string>("zoneId")==p.zoneId&&r.Value<string>("objectId")==id);
            Need(attachment!=null||root!=null,"known geometry has no actual measured support row");
            JObject authored=attachment??root;var sourceTRS=authored["sourceTRS"];Need((V(sourceTRS["position"])-V(source["surfaceSourcePosition"]??source["position"])).sqrMagnitude<1e-10f&&(V(sourceTRS["rotation"])-V(source["rotation"])).sqrMagnitude<1e-10f&&(V(sourceTRS["scale"])-V(source["scale"])).sqrMagnitude<1e-10f,"measured/source TRS differs");
            string parentId=null;RoaSectorSurface.Foundation footing=null;float y,bankDelta=0;
            if(attachment!=null)
            {
                parentId=attachment.Value<string>("parentObjectId");Need(attachment.Value<string>("seating")=="parent-root-relative-sourceY","unknown attachment policy");var parent=((JArray)table["rows"]).OfType<JObject>().Single(r=>r.Value<string>("zoneId")==p.zoneId&&r.Value<string>("objectId")==parentId);
                footing=p.foundations.Single(f=>!f.foreign&&f.nativeRoot&&f.id=="urban_support_"+parentId);Need(footing.assemblyRoots?.Count(a=>a.id==id&&Mathf.Abs(a.relativeY-attachment.Value<float>("relativeY"))<1e-6f)==1,"actual foundation attachment differs");
                Need(markers.TryGetValue(parentId,out var parentMarker)&&parentMarker.gameObject.activeInHierarchy,"actual parent geometry absent");bankDelta=parentId=="bank_ground"?RoaSectorSurface.NativeBankFloorSeatDelta(p,footing,parentMarker,ground):0;float py=RoaSectorSurface.NativeUrbanRootHeight(p,footing)+bankDelta;Frame(parentMarker.transform,parent,py);Measured(parentMarker.transform,p.zoneId,parentId,positions);
                // Parent ownership is not itself contact proof: every actual parent
                // part base must still meet the AFTER indexed native ground.
                Contact(Filters(parentMarker.transform).SelectMany(f=>Base(parentMarker.transform,f,positions)),ground,parentId);y=kind=="nativeBankCrateFloorSeating"?RoaSectorSurface.NativeBankCrateRootHeight(p,footing,attachment.Value<float>("relativeY"),marker,marker.transform.position)+bankDelta:py+attachment.Value<float>("relativeY");
            }
            else{footing=p.foundations.Single(f=>!f.foreign&&f.nativeRoot&&f.id=="urban_support_"+id);y=RoaSectorSurface.NativeUrbanRootHeight(p,footing);}
            JObject effectiveFrame=authored;
            if(kind=="nativeBankCrateFloorSeating"){Need(parentId=="bank_ground","native bank crate parent changed");var parentRow=((JArray)table["rows"]).OfType<JObject>().Single(r=>r.Value<string>("zoneId")==p.zoneId&&r.Value<string>("objectId")==parentId);Need((V(sourceTRS["position"])-V(parentRow["sourceTRS"]["position"])).sqrMagnitude<1e-10f&&sourceTRS["position"].Value<float>("y")==0f,"native bank crate canonical source differs from parent floor");var changes=(p.placements??Array.Empty<RoaSectorSurface.Placement>()).Where(c=>c.id==id).ToArray();Need(changes.Length<=1&&!changes.Any(c=>c.remove),"ambiguous native bank cargo placement");effectiveFrame=(JObject)authored.DeepClone();if(changes.Length==1){effectiveFrame["sourceTRS"]["position"]["x"]=changes[0].x;effectiveFrame["sourceTRS"]["position"]["z"]=changes[0].z;}}
            Frame(marker.transform,effectiveFrame,y);Measured(marker.transform,p.zoneId,id,positions,kind=="nativeBankCrateFloorSeating");JObject fenceProof=null;feet=kind=="nativeBankCrateFloorSeating"?BankCrateFeet(marker.transform,positions):kind=="importedParcelFence"?ImportedFenceFeet(marker.transform,ground,positions,out fenceProof):kind=="importedRadioTower"?ImportedTowerFeet(marker.transform,positions,recipe,authored["sourceTRS"] as JObject,municipalRadioVisualSnapshot):ReferenceFeet(marker.transform,kind,recipe,positions);if(kind!="bankRoof")Contact(feet,ground,id);else Need(parentId=="bank_ground"&&source.Value<string>("role")=="roof"&&Mathf.Abs(attachment.Value<float>("relativeY")-3.42f)<1e-6f,"roof parent/source meaning differs");
            var roofSeats=new JArray();
            if(kind=="bankRoof")
            {
                // The measured municipal sheet rests on fourteen real bank wall
                // assemblies, not in the air above a metadata-only paving plane.
                var slab=Filters(marker.transform).Single(f=>f.name=="BankSheetRoof");float underside=positions(slab.sharedMesh).Min(v=>slab.transform.TransformPoint(v).y);var seatPoints=new List<Vector3>();
                for(int wi=0;wi<14;wi++)
                {
                    string wallId="bank_w"+wi;var wallRow=((JArray)table["assemblies"]).OfType<JObject>().Single(r=>r.Value<string>("zoneId")==p.zoneId&&r.Value<string>("objectId")==wallId&&r.Value<string>("parentObjectId")==parentId);
                    Need(markers.TryGetValue(wallId,out var wall)&&wall.gameObject.activeInHierarchy,"real bank roof bearing wall absent "+wallId);float wallY=RoaSectorSurface.NativeUrbanRootHeight(p,footing,wallRow.Value<float>("relativeY"))+bankDelta;Frame(wall.transform,wallRow,wallY);Measured(wall.transform,p.zoneId,wallId,positions);var parts=Filters(wall.transform);Contact(parts.SelectMany(f=>Base(wall.transform,f,positions)),ground,wallId);
                    var wv=parts.SelectMany(f=>positions(f.sharedMesh).Select(f.transform.TransformPoint)).ToArray();float top=wv.Max(v=>v.y);Need(Mathf.Abs(top-underside)<=.04f,"roof/wall actual vertical seat gap "+wallId);var high=wv.Where(v=>v.y>=top-.001f).ToArray();Need(high.Length>0&&high.All(v=>{var q=slab.transform.InverseTransformPoint(v);return q.x>=-.501f&&q.x<=.501f&&q.z>=-.501f&&q.z<=.501f;}),"actual bank wall misses roof underside XZ "+wallId);seatPoints.AddRange(high);roofSeats.Add(new JObject{{"wallId",wallId},{"actualTop",top},{"roofUnderside",underside},{"actualTopVertices",new JArray(high.Select(JV))}});
                }
                Need(seatPoints.Select(v=>v.x).Max()-seatPoints.Select(v=>v.x).Min()>1&&seatPoints.Select(v=>v.z).Max()-seatPoints.Select(v=>v.z).Min()>1,"roof support seats degenerate");
            }
            proof=new JObject{{"schema","roa.actualKnownProducerBearing.v1"},{"kind",kind},{"parentObjectId",parentId},{"tableSHA256",tableSHA},{"appearanceSHA256",appearanceSHA},{"nativeMeasurementSHA256",measurementSHA},{"producerSHA256",producerSHA},{"sourceTRS",sourceTRS.DeepClone()},{"actualBearingVertices",new JArray(feet.Select(JV))},{"actualRoofWallSeats",roofSeats},{"actualFiniteFenceCapProof",fenceProof},{"originalMunicipalRadioVisualSnapshot",kind=="importedRadioTower"&&recipe!=null?municipalRadioVisualSnapshot?.DeepClone():null},{"sourceAndParentFrameChecked",true},{"allNativeGeometryStillProtected",true},{"blanketAssemblyExemption",false}};return true;
        }
    }
}
#endif
