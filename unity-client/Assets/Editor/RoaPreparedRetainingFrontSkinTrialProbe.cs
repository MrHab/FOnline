#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object=UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    // One retained part, no source scene reopen or exact-near regeneration.
    public static class RoaPreparedRetainingFrontSkinTrialProbe
    {
        const string Folder="Assets/Art/Kromka/PreparedRetainingFrontSkinTrials";
        static void Need(bool ok,string why){if(!ok)throw new InvalidOperationException("Retaining front skin trial: "+why);}
        static string Hash(string p){using var h=SHA256.Create();using var s=File.OpenRead(p);return BitConverter.ToString(h.ComputeHash(s)).Replace("-","").ToLowerInvariant();}
        static bool SafePath(string p,string prefix)=>p!=null&&p.StartsWith(prefix,StringComparison.Ordinal)&&!p.Contains("..");
        public static string CurrentReportPath { get; private set; }
        public static void Run()
        {
            Need(Application.isBatchMode,"owned batch only");
            try { Build(); EditorApplication.Exit(0); } catch(Exception error) { Debug.LogException(error); EditorApplication.Exit(2); }
        }
        public static JObject Build()
        {
            Need(Application.isBatchMode,"owned batch only");
            string id=Guid.NewGuid().ToString("N"),root=Folder+"/"+id;
            string reportPath="Logs/game-quality-goal/retaining-frontskin-trial-"+id+".json";
            CurrentReportPath=reportPath;
            var report=new JObject{["schema"]="roa.retainingFrontSkinTrial.v1",["status"]="FAIL",["nearKey"]="c_000044",
                ["assetsRoot"]=root,["nearRebakeExecuted"]=false,["canonicalSceneOpenedOrSaved"]=false,["defaultBakeChanged"]=false,
                ["farReady"]=false,["full311Accepted"]=false,["productionStripAllowed"]=false,["actualPixelsAccepted"]=false,
                ["runtimeBudgetAccepted"]=false,["freshGuidDiskCertificateVerified"]=false};
            var files=new Dictionary<string,string>(StringComparer.Ordinal);var imports=new Dictionary<string,string>(StringComparer.Ordinal);
            var scenes=Enumerable.Range(0,SceneManager.sceneCount).Select(i=>SceneManager.GetSceneAt(i)).ToArray();
            var dirty=scenes.Select(s=>s.isDirty).ToArray();var loaded=scenes.Select(s=>s.isLoaded).ToArray();
            var active=SceneManager.GetActiveScene();var selection=Selection.objects;
            RoaWorldMapFarArchitectureBaker.FrontSkinResult result=null;string error=null,cleanupError=null;bool saved=false;
            void Pin(string path,string sha,string import=null)
            {
                Need(path!=null&&File.Exists(path)&&sha!=null&&System.Text.RegularExpressions.Regex.IsMatch(sha,"^[a-f0-9]{64}$"),"missing explicit file binding: "+path);
                Need(Hash(path)==sha,"file binding changed: "+path);
                if(files.TryGetValue(path,out var old))Need(old==sha,"file rebound: "+path);else files.Add(path,sha);
                if(import!=null){Need(System.Text.RegularExpressions.Regex.IsMatch(import,"^[a-f0-9]{32}$")&&AssetDatabase.GetAssetDependencyHash(path).ToString()==import,"import changed: "+path);imports[path]=import;}
            }
            try
            {
                Need(Application.isBatchMode&&Application.unityVersion=="6000.5.8f1"&&EditorUserBuildSettings.activeBuildTarget==BuildTarget.StandaloneWindows64
                    &&!EditorApplication.isCompiling&&!EditorApplication.isUpdating&&!EditorApplication.isPlayingOrWillChangePlaymode&&!BuildPipeline.isBuildingPlayer
                    &&!RoaWorldMapPreparedArchitectureAuthoring.IsRunning&&!RoaPreparedRetainingFarDerivationProbe.IsRunning,"idle owned Win64 batch required");
                string basePath=Environment.GetEnvironmentVariable("ROA_SEQUENTIAL_BASE_FAR_REPORT"),baseSHA=Environment.GetEnvironmentVariable("ROA_SEQUENTIAL_BASE_FAR_SHA256");
                Need(SafePath(basePath,"Logs/game-quality-goal/"),"unsafe prior far report");Pin(basePath,baseSHA);
                var basis=JObject.Parse(File.ReadAllText(basePath));
                Need((string)basis["status"]=="FAR_RAW_BUDGET_BLOCKED"&&(bool?)basis["cleanupVerified"]==true
                    &&(bool?)basis["sourceAndRetainedNearInputsUnchanged"]==true&&(bool?)basis["productionStripAllowed"]==false
                    &&(int?)basis["completedParts"]==88,"expected preserved actual 88-part budget refusal");
                string admissionPath=(string)basis["admissionPath"];Need(SafePath(admissionPath,"Logs/game-quality-goal/"),"unsafe near authority");Pin(admissionPath,(string)basis["admissionSHA256"]);
                var admission=JObject.Parse(File.ReadAllText(admissionPath));
                Need((string)admission["status"]=="PASS_EXACT_NEAR_FOUNDATION_ADMISSION_ONLY"&&(bool?)admission["admitted"]==true
                    &&(bool?)admission["sourceProjectionVerified"]==true&&(int?)admission["sourceMeshCount"]==33&&(long?)admission["sourceRawBytes"]==218788420L,"complete near33 authority required");
                string childPath=(string)admission["childPath"];Need(SafePath(childPath,"Logs/game-quality-goal/"),"unsafe authoring report");Pin(childPath,(string)admission["childSHA256"]);
                var child=JObject.Parse(File.ReadAllText(childPath));
                string producer=RoaWorldMapPreparedArchitectureAuthoring.RetainingFarNearProducer();
                Need((string)child["status"]=="PASS_EXACT_NEAR_FOUNDATION_ONLY"&&(string)child["producerFingerprint"]==producer
                    &&(string)basis["exactNearProducerFingerprint"]==producer&&(bool?)child["sourceBytesAndImportsUnchanged"]==true
                    &&(bool?)child["originalEditorStateRestored"]==true,"near producer/cleanup authority changed");
                string nearRoot=(string)child["assetsRoot"],recipePath=(string)admission["nearFoundationPath"];
                Need(nearRoot=="Assets/Art/Kromka/PreparedArchitecture/"+(string)child["publicationId"]&&recipePath==nearRoot+"/near-foundation.json","foreign near recipe");
                Pin(recipePath,(string)admission["nearFoundationSHA256"]);Need((string)basis["nearRecipePath"]==recipePath&&(string)basis["nearRecipeSHA256"]==Hash(recipePath),"far and near recipe differ");
                var recipe=JObject.Parse(File.ReadAllText(recipePath));
                Need((string)recipe["schema"]=="roa.twoHeavyExactNearFoundation.v1"&&(string)recipe["producerFingerprint"]==producer
                    &&(string)recipe["target"]=="StandaloneWindows64"&&(bool?)recipe["allExpandedRecordsAndFreshGuidDiskImportsVerified"]==true
                    &&(bool?)recipe["nativeRelativeTrsBoundsAndProbeContextVerified"]==true&&(bool?)recipe["productionStripAllowed"]==false,"near source oracle changed");
                foreach(var row in (JArray)recipe["sourceInputs"])Pin((string)row["path"],(string)row["sha256"]);
                var selected=((JArray)recipe["near"]).Single(r=>(string)r["key"]=="c_000044");var spec=selected["specificationWithoutTargetBundle"];
                Need((string)spec["ZoneId"]=="z_10_07"&&(string)spec["SourceGuid"]=="cf29aaf903138884e9b02756d2f82f4a"
                    &&(string)spec["SourceLocalId"]=="4525227063053564894"&&(int?)spec["FirstTriangle"]==0&&(int?)spec["TriangleCount"]==8192
                    &&(long?)spec["RawGeometryBytes"]==196608L,"selected real part tuple changed");
                foreach(string kind in new[]{"mesh","prefab"})
                {string path=(string)selected[kind+"Path"];Need(SafePath(path,nearRoot+"/"),"foreign selected derivative");Pin(path,(string)selected[kind+"SHA256"],(string)selected[kind+"ImportHash"]);Pin(path+".meta",(string)selected[kind+"MetaSHA256"]);}
                var material=((JArray)recipe["sharedMaterialDerivatives"]).Single(m=>(string)m["path"]==(string)selected["materialPath"]);
                string materialPath=(string)material["path"];Need(SafePath(materialPath,nearRoot+"/"),"foreign selected material");
                Pin(materialPath,(string)material["sha256"],(string)material["importHash"]);Pin(materialPath+".meta",(string)material["metaSHA256"]);
                foreach(string name in new[]{"RoaWorldMapFarArchitectureBaker.FrontSkinTrial","RoaPreparedRetainingFrontSkinTrialProbe"})
                {string path="Assets/Editor/"+name+".cs";Pin(path,Hash(path));Pin(path+".meta",Hash(path+".meta"));}
                var prefab=AssetDatabase.LoadAssetAtPath<GameObject>((string)selected["prefabPath"]);Need(prefab!=null&&!EditorUtility.IsDirty(prefab),"missing/dirty selected prefab");
                var filters=prefab.GetComponentsInChildren<MeshFilter>(true);var renderers=prefab.GetComponentsInChildren<MeshRenderer>(true);
                Need(filters.Length==1&&renderers.Length==1&&filters[0].gameObject==renderers[0].gameObject,"selected render leaf changed");
                var leaf=filters[0].transform;foreach(var node in prefab.GetComponentsInChildren<Transform>(true))
                    Need(node.childCount==(node==leaf?0:1)&&node.GetComponents<Component>().All(c=>c is Transform||node==leaf&&(c is MeshFilter||c is MeshRenderer)),"selected hierarchy has extra behavior");
                var mesh=filters[0].sharedMesh;Need(mesh!=null&&!mesh.isReadable&&!EditorUtility.IsDirty(mesh)&&mesh.vertexCount==6144&&mesh.subMeshCount==1
                    &&AssetDatabase.GetAssetPath(mesh)==(string)selected["meshPath"]&&!renderers[0].HasPropertyBlock()&&renderers[0].additionalVertexStreams==null
                    &&renderers[0].sharedMaterials.Length==1&&AssetDatabase.GetAssetPath(renderers[0].sharedMaterial)==materialPath,"selected mesh/material state changed");
                var prior=((JArray)basis["parts"]).Single(p=>(string)p["nearKey"]=="c_000044");
                var frame=RoaWorldMapPreparedArchitectureAuthoring.RelativeMapFrame(leaf,prefab.transform);
                Need(Enumerable.Range(0,16).All(i=>BitConverter.SingleToInt32Bits(frame[i])==(int)prior["localToMapColumnMajorBits"][i])
                    &&RoaWorldMapWebGlSceneBudget.ExactGeometryFingerprint(mesh)==(string)prior["sourcePartGeometryFingerprint"],"selected native frame/geometry changed");
                float epsilon=(float)basis["maximumRequestedMapDeviation"];
                Need((int?)basis["maximumPerAxisErrorPixels"]==4&&(int?)basis["maximumViewportHeightPixels"]==2160&&(int?)basis["sourceVerticalFovDegrees"]==40
                    &&(float?)basis["minimumCameraDepthMapUnits"]==8&&(float?)basis["maximumAspect"]==2.4f&&epsilon>0,"projection basis changed");
                string producerPath="Assets/Scripts/World/RoaSolvedDryRoadRetaining.cs";
                Pin(producerPath,Hash(producerPath));Pin(producerPath+".meta",Hash(producerPath+".meta"));
                report["prismProducerPath"]=producerPath;report["prismProducerSHA256"]=Hash(producerPath);report["prismProducerMetaSHA256"]=Hash(producerPath+".meta");
                report["sourceMeshPath"]=selected["meshPath"].DeepClone();report["sourceMeshSHA256"]=selected["meshSHA256"].DeepClone();
                report["sourceMeshMetaSHA256"]=selected["meshMetaSHA256"].DeepClone();report["sourceMeshImportHash"]=selected["meshImportHash"].DeepClone();
                report["sourcePartGeometryFingerprint"]=prior["sourcePartGeometryFingerprint"].DeepClone();
                report["sourcePrefabPath"]=selected["prefabPath"].DeepClone();report["sourcePrefabSHA256"]=selected["prefabSHA256"].DeepClone();
                report["sourceMaterialPath"]=materialPath;report["sourceMaterialSHA256"]=Hash(materialPath);
                report["priorProjectionContext"]=new JObject{["heightPixels"]=2160,["verticalFovDegrees"]=40,["maxAspect"]=2.4,["minimumDepth"]=8,
                    ["priorRequestedMapDeviation"]=epsilon,["frontSkinWholeSourceErrorBoundClaimed"]=false};
                result=RoaWorldMapFarArchitectureBaker.BakeFrontSkinTrial(mesh,frame);
                report["frontSkinCertificate"]=result.Certificate.DeepClone();
                report["wholeClosedSurfaceCoverageCertified"]=false;report["projectedWholeSourceErrorCertified"]=false;
                report["baselineClusteredRawBytes"]=prior["rawBytes"].DeepClone();report["nearRawBytes"]=196608;
                report["candidateRawBytes"]=(long)result.Certificate["outputRawBytes"];report["sourceFrameColumnMajorBits"]=prior["localToMapColumnMajorBits"].DeepClone();
                report["priorFarReportPath"]=basePath;report["priorFarReportSHA256"]=baseSHA;report["nearRecipePath"]=recipePath;report["nearRecipeSHA256"]=Hash(recipePath);
                Need(!Directory.Exists(root),"candidate output already exists");
                if(!AssetDatabase.IsValidFolder(Folder))Need(!string.IsNullOrEmpty(AssetDatabase.CreateFolder("Assets/Art/Kromka","PreparedRetainingFrontSkinTrials")),"parent folder creation failed");
                Need(!string.IsNullOrEmpty(AssetDatabase.CreateFolder(Folder,id)),"candidate folder creation failed");
                string candidatePath=root+"/c_000044.asset";
                result.Mesh.name="RetainingFrontSkin_c_000044";result.Mesh.UploadMeshData(true);AssetDatabase.CreateAsset(result.Mesh,candidatePath);saved=true;AssetDatabase.SaveAssetIfDirty(result.Mesh);
                // Recheck exact retained-face bytes in saved native data; no closed-solid or fresh-GUID disk claim.
                var certificate=RoaWorldMapFarArchitectureBaker.VerifyFrontSkinTrial(mesh,frame,result);
                Need((long)certificate["outputRawBytes"]==(long)result.Certificate["outputRawBytes"],"saved candidate native certificate changed");
                report["savedNativeCertificate"]=certificate.DeepClone();report["candidatePath"]=candidatePath;report["candidateSHA256"]=Hash(candidatePath);report["candidateMetaSHA256"]=Hash(candidatePath+".meta");
                string provenance=root+"/mapping.json";File.WriteAllText(provenance,new JObject{["SourceVertexForOutput"]=new JArray(result.SourceVertexForOutput)}.ToString()+"\n",new UTF8Encoding(false));
                report["mappingPath"]=provenance;report["mappingSHA256"]=Hash(provenance);report["inMemoryAndSavedNativeCertificateVerified"]=true;
                report["geometryOnlyCandidateComplete"]=true;
            }
            catch(Exception e){error=e.ToString();Debug.LogException(e);}
            finally
            {
                try
                {
                    if(result!=null&&!saved)result.Dispose();
                    foreach(var pair in files)Need(Hash(pair.Key)==pair.Value,"input changed during trial: "+pair.Key);
                    foreach(var pair in imports)Need(AssetDatabase.GetAssetDependencyHash(pair.Key).ToString()==pair.Value,"input import changed during trial: "+pair.Key);
                    Need(SceneManager.sceneCount==scenes.Length&&SceneManager.GetActiveScene()==active,"foreign scene set changed");
                    for(int i=0;i<scenes.Length;i++)Need(scenes[i].IsValid()&&scenes[i].isDirty==dirty[i]&&scenes[i].isLoaded==loaded[i],"foreign scene state changed");
                    Selection.objects=selection;Need(Selection.objects.SequenceEqual(selection),"foreign selection changed");report["cleanupVerified"]=true;report["sourceAndSelectedNearInputsUnchanged"]=true;
                }
                catch(Exception e){cleanupError=e.ToString();Debug.LogException(e);}
                report["status"]=error==null&&cleanupError==null?"PASS_ONE_PART_FIRST_FACE_FRONTSKIN_GEOMETRY_TRIAL_ONLY":"FAIL";
                report["error"]=error;report["cleanupError"]=cleanupError;report["completedUtc"]=DateTime.UtcNow.ToString("O");
                report["limitations"]=new JArray("One retained part only; authored normals are byte-exact, but omitted-face visual coverage is unaccepted. No full311/full197/runtime budget or pixels.",
                    "Only the first face of each prism remains. This deliberately omits sides/back, and has no whole-source closed-solid/distance/projected-error certificate.",
                    "Candidate saved data is natively rechecked, but this trial does not perform a fresh-GUID disk reimport. No GPU/100% A/B rendering has run.");
                Need(!File.Exists(reportPath),"historical report exists");File.WriteAllText(reportPath,report.ToString()+"\n",new UTF8Encoding(false));

            }
            if(error!=null||cleanupError!=null)throw new InvalidOperationException("Front skin build failed; report="+reportPath+"; "+error+"; "+cleanupError);
            return report;
        }
    }
}
#endif
