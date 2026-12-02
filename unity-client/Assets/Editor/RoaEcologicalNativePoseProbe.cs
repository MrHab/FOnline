#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Collections.Generic;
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
    // Measures real native seating against the current placement prefix. Scenes
    // remain unsaved; this is a dependency for later ecology and gameplay QA.
    public static class RoaEcologicalNativePoseProbe
    {
        private static readonly string[] ProjectionFiles=new string[]{
            "data/kromka/municipal-catchment-source.json","tools/lib/sector-municipal-source-controls.js",
            "data/kromka/hydraulic-ecological-actions.json","tools/lib/sector-hydraulic-curation.js",
            "src/server/sector-stvor-concrete-traffic.js",
            "tools/lib/sector-stvor-concrete-traffic.js",
            "unity-client/Assets/Scripts/World/RoaStvorConcreteTraffic.cs",
            "unity-client/Assets/Scripts/World/RoaStvorConcreteTraffic.cs.meta",
            "unity-client/Assets/Scripts/World/RoaStvorHydraulicInfrastructure.cs",
            "src/server/sector-soil-grading.js","tools/lib/sector-soil-grading-producer.js",
            "tools/lib/sector-soil-publication-loader.js","tools/lib/sector-soil-plan-assembler.js",
            "unity-client/Assets/Scripts/World/RoaSurveyedSoilGrading.cs","unity-client/Assets/Scripts/World/RoaSurveyedSoilGrading.cs.meta",
            "src/server/sector-hydraulic-boundary.js",
            "src/server/sector-retained-bridge-earthwork.js",
            "tools/lib/sector-dry-road-physical-bindings.js",
            "tools/lib/sector-native-projection-bindings.js",
            "tools/lib/sector-retained-bridge-earthwork-producer.js",
            "tools/lib/sector-retaining-physical-bindings.js",
            "unity-client/Assets/Editor/RoaCanonicalSourceTransforms.cs",
            "unity-client/Assets/Editor/RoaCityAppearanceBaker.cs",
            "unity-client/Assets/Editor/RoaDryRoadNativePhysicalCapture.cs",
            "unity-client/Assets/Editor/RoaEcologicalNativePoseProbe.cs",
            "unity-client/Assets/Editor/RoaNativeBearingSemantics.cs",
            "unity-client/Assets/Editor/RoaSolvedAbutmentNativeStage.cs",
            "unity-client/Assets/Editor/RoaSolvedAbutmentRetainingProducer.cs",
            "unity-client/Assets/Editor/RoaSolvedDryRoadRetainingNativeStage.cs",
            "unity-client/Assets/Editor/RoaSolvedDryRoadRetainingProducer.cs",
            "unity-client/Assets/Scripts/Kromka/Authoring/KromkaPlacedObjectAuthoring.cs",
            "unity-client/Assets/Scripts/Kromka/Authoring/KromkaSpawnAuthoring.cs",
            "unity-client/Assets/Scripts/World/RoaCoords.cs",
            "unity-client/Assets/Scripts/World/RoaDamRoadRailProjection.cs",
            "unity-client/Assets/Scripts/World/RoaDamRoadWaterProjection.cs",
            "unity-client/Assets/Scripts/World/RoaDryApproachPavement.cs",
            "unity-client/Assets/Scripts/World/RoaFiniteRoadFormation.cs",
            "unity-client/Assets/Scripts/World/RoaGlobalMapRelief.cs",
            "unity-client/Assets/Scripts/World/RoaMeshSurfaceHeight.cs",
            "unity-client/Assets/Scripts/World/RoaNaturalBanks.cs",
            "unity-client/Assets/Scripts/World/RoaRetainedBridgeEarthwork.cs",
            "unity-client/Assets/Scripts/World/RoaRuntimeSectorCatalog.cs",
            "unity-client/Assets/Scripts/World/RoaSectorRailInfrastructure.cs",
            "unity-client/Assets/Scripts/World/RoaSectorSurface.cs",
            "unity-client/Assets/Scripts/World/RoaSectorWaterMesh.cs",
            "unity-client/Assets/Scripts/World/RoaSolvedAbutmentRetaining.cs",
            "unity-client/Assets/Scripts/World/RoaSolvedDryRoadRetaining.cs",
            "unity-client/Assets/Scripts/World/RoaSurfaceCellPatches.cs",
            "unity-client/Assets/Scripts/World/RoaTerrainPlacement.cs",
            "unity-client/Assets/Scripts/World/RoaUrbanGroundPresentation.cs",
            "unity-client/Assets/Scripts/World/RoaZoneReliefProjection.cs"
        }.OrderBy(file=>file,StringComparer.Ordinal).ToArray();
        private static void VerifyProjectionBindings(JObject request,string repository)
        {
            if(!(request["projectionBindings"] is JArray bindings)||bindings.Count!=ProjectionFiles.Length)
                throw new InvalidOperationException("Missing native projection dependency closure");
            var canonical=new JArray();
            for(int i=0;i<ProjectionFiles.Length;i++)
            {
                string file=bindings[i].Value<string>("file"),sha=bindings[i].Value<string>("sha256");
                if(file!=ProjectionFiles[i]||Digest(Path.Combine(repository,file))!=sha)
                    throw new InvalidOperationException("Native projection dependency changed or omitted: "+ProjectionFiles[i]);
                canonical.Add(new JObject{["file"]=file,["sha256"]=sha});
            }
            if(DigestBytes(Encoding.UTF8.GetBytes(canonical.ToString(Formatting.None)))!=request.Value<string>("projectionBindingsSHA256"))
                throw new InvalidOperationException("Native projection dependency hash mismatch");
        }
        // Cross-language guard regression: consumes an actual JS-created
        // manifest, without projecting or saving a world scene.
        public static void VerifyCurrentProjectionClosure()
        {
            try
            {
                string input=Environment.GetEnvironmentVariable("ROA_PROJECTION_CLOSURE_INPUT"),output=Environment.GetEnvironmentVariable("ROA_PROJECTION_CLOSURE_OUT");
                if(string.IsNullOrWhiteSpace(input)||string.IsNullOrWhiteSpace(output)||File.Exists(output))throw new InvalidOperationException("New projection fixture input/output required");
                string repository=Path.GetFullPath(Path.Combine(Application.dataPath,"../.."));var request=JObject.Parse(File.ReadAllText(input));
                VerifyProjectionBindings(request,repository);int cases=1;
                void Reject(Action<JObject> edit){var changed=(JObject)request.DeepClone();edit(changed);try{VerifyProjectionBindings(changed,repository);}catch(InvalidOperationException){cases++;return;}throw new InvalidOperationException("Projection closure accepted changed native dependency");}
                Reject(q=>((JArray)q["projectionBindings"]).RemoveAt(0));
                Reject(q=>q["projectionBindings"][0]["file"]="tools/lib/unbound-native-helper.js");
                Reject(q=>q["projectionBindings"][0]["sha256"]=new string('0',64));
                Reject(q=>q["projectionBindingsSHA256"]=new string('0',64));
                var result=new JObject{["schema"]="roa.actualProjectionClosureRegression.v1",["status"]="PASS",["cases"]=cases,["actualDependencies"]=ProjectionFiles.Length,["inputSHA256"]=Digest(input),["sceneProjected"]=false,["worldNativeAccepted"]=false};
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output)));using(var stream=new FileStream(output,FileMode.CreateNew,FileAccess.Write))using(var writer=new StreamWriter(stream,new UTF8Encoding(false)))writer.Write(result.ToString(Formatting.None)+"\n");
                if(Application.isBatchMode)EditorApplication.Exit(0);
            }
            catch(Exception e){Debug.LogException(e);if(Application.isBatchMode)EditorApplication.Exit(1);else throw;}
        }
        public static void Run()
        {
            try
            {
                string requestFile=Environment.GetEnvironmentVariable("ROA_ECOLOGICAL_POSE_REQUEST");
                string output=Environment.GetEnvironmentVariable("ROA_ECOLOGICAL_POSE_OUT");
                if(string.IsNullOrWhiteSpace(requestFile)||string.IsNullOrWhiteSpace(output))throw new InvalidOperationException("Native pose request/output required");
                JObject request=JObject.Parse(File.ReadAllText(requestFile));
                if(request.Value<string>("schema")!="roa.ecologicalNativePoseRequest.v1")throw new InvalidOperationException("Unknown native pose request");
                string physical=request.Value<string>("nativePhysicalGeometrySHA256");
                if(physical==null||physical.Length!=64||physical.Any(c=>!Uri.IsHexDigit(c)))throw new InvalidOperationException("Missing physical geometry binding");
                string repository=Path.GetFullPath(Path.Combine(Application.dataPath,"../.."));
                string requestSHA256=Digest(requestFile);
                VerifyProjectionBindings(request,repository);
                var sources=new Dictionary<string,string>(StringComparer.Ordinal);
                string preview=Environment.GetEnvironmentVariable("ROA_SURFACE_PREVIEW_INPUT");
                if(string.IsNullOrWhiteSpace(preview)||Path.GetFullPath(preview)!=Path.GetFullPath(request.Value<string>("previewCatalogPath"))
                    ||Digest(preview)!=request.Value<string>("previewCatalogSHA256"))throw new InvalidOperationException("Native pose preview differs from the prepared prefix");
                string code=Path.Combine(Application.dataPath,"Scripts/World/RoaSectorSurface.cs");
                if(Digest(code)!=request.Value<string>("projectionCodeSHA256"))throw new InvalidOperationException("Native seating code changed after request");
                var zones=new JArray();
                foreach(JObject zone in ((JArray)request["zones"]).OfType<JObject>())
                {
                    string id=zone.Value<string>("locationId");
                    var profile=RoaSectorSurface.Find(id);if(profile==null||profile.legacyDam)throw new InvalidOperationException("Unknown native pose owner "+id);
                    EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.ScenePath(id));
                    var location=Object.FindFirstObjectByType<RoaUnityLocationScene>();
                    if(location?.GroundRenderer==null)throw new InvalidOperationException("No native ground "+id);
                    RoaSectorSurface.RestoreSource(location.GroundRenderer);
                    string relative=id==profile.zoneId?"data/zones/authored/"+id+".json":"data/locations/"+id+".json";
                    string sourceFile=Path.Combine(repository,relative),sourceSHA256=zone.Value<string>("sourceSHA256");
                    if(zone.Value<string>("sourceFile")!=relative||Digest(sourceFile)!=sourceSHA256)
                        throw new InvalidOperationException("Native canonical source changed after pose request: "+id);
                    sources[sourceFile]=sourceSHA256;
                    RoaCanonicalSourceTransforms.Apply(location,JObject.Parse(File.ReadAllText(sourceFile)));
                    var markers=location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true).Where(m=>m.transform.parent?.GetComponentInParent<KromkaPlacedObjectAuthoring>()==null).ToDictionary(m=>m.StableObjectId);
                    // Canonical source poses prevent previously baked Y from
                    // being added twice. The actual Project method then seats
                    // wood/native bases and applies prefix placement records.
                    foreach(JObject row in ((JArray)zone["objects"]).OfType<JObject>())
                    {
                        if(!markers.TryGetValue(row.Value<string>("id"),out var marker))continue;
                        var p=row["position"];marker.transform.position=new Vector3(p.Value<float>("x"),p.Value<float>("y"),p.Value<float>("z"));
                    }
                    if(!RoaSectorSurface.Project(id,location.GroundRenderer))throw new InvalidOperationException("Native seating projection failed "+id);
                    var rows=new JArray();
                    foreach(var marker in markers.Values.OrderBy(m=>m.StableObjectId,StringComparer.Ordinal))
                    {
                        if(!marker.gameObject.activeInHierarchy)continue;
                        Vector3 p=marker.transform.position;
                        if(float.IsNaN(p.y)||float.IsInfinity(p.y))throw new InvalidOperationException("Nonfinite native pose "+marker.StableObjectId);
                        rows.Add(new JObject{["id"]=marker.StableObjectId,["x"]=p.x,["z"]=p.z,["height"]=p.y});
                    }
                    zones.Add(new JObject{["zoneId"]=zone["zoneId"],["sourceObjectsFingerprint"]=zone["sourceObjectsFingerprint"],
                        ["sourceFile"]=relative,["sourceSHA256"]=sourceSHA256,["objects"]=rows});
                }
                if(Digest(preview)!=request.Value<string>("previewCatalogSHA256"))throw new InvalidOperationException("Pose prefix changed during native projection");
                VerifyProjectionBindings(request,repository);
                if(Digest(requestFile)!=requestSHA256||sources.Any(s=>Digest(s.Key)!=s.Value))throw new InvalidOperationException("Native pose request/source changed during measurement");
                var report=new JObject{["schema"]="roa.ecologicalNativePoses.v1",["sourceGeometrySHA256"]=request["sourceGeometrySHA256"],
                    ["nativePhysicalGeometrySHA256"]=request["nativePhysicalGeometrySHA256"],
                    ["nativeBoundsFingerprint"]=request["nativeBoundsFingerprint"],["projectionCodeSHA256"]=request["projectionCodeSHA256"],
                    ["projectionBindings"]=request["projectionBindings"].DeepClone(),["projectionBindingsSHA256"]=request["projectionBindingsSHA256"],
                    ["requestSHA256"]=requestSHA256,["zones"]=zones};
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output)));File.WriteAllText(output,report.ToString()+"\n");
                Debug.Log("[ECOLOGICAL NATIVE POSES] Exported actual seating for "+zones.Count+" profiles; source scenes unchanged");
                if(Application.isBatchMode)EditorApplication.Exit(0);
            }
            catch(Exception error){Debug.LogException(error);if(Application.isBatchMode)EditorApplication.Exit(1);else throw;}
        }
        private static string Digest(string file)=>DigestBytes(File.ReadAllBytes(file));
        private static string DigestBytes(byte[] bytes){using(var hash=SHA256.Create())return BitConverter.ToString(hash.ComputeHash(bytes)).Replace("-","").ToLowerInvariant();}
    }
}
#endif
