#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace RealmOfAshes.EditorTools
{
    public static class RoaPreparedPackedNormalFrontSkinTrialProbe
    {
        const string AcceptedPath="Logs/game-quality-goal/retaining-frontskin-trial-d75de92292404eeea989c7e98700545f.json";
        const string AcceptedSHA="08b99882f49f7c1212aca59c0715125f53c16fd5c572126fa6389ecb2d978fa3";
        const string Parent="Assets/Art/Kromka/PreparedPackedNormalFrontSkinTrials";
        public static string CurrentReportPath{get;private set;}
        static void Need(bool ok,string why){if(!ok)throw new InvalidOperationException("Packed normal frontskin: "+why);}
        static string Hash(string path){using var h=SHA256.Create();using var stream=File.OpenRead(path);return BitConverter.ToString(h.ComputeHash(stream)).Replace("-","").ToLowerInvariant();}
        public static void Run(){Need(Application.isBatchMode,"owned batch only");try{Build();EditorApplication.Exit(0);}catch(Exception e){Debug.LogException(e);EditorApplication.Exit(2);}}
        public static void RunVisual()
        {
            Need(Application.isBatchMode,"owned batch only");
            try{var report=Build();RoaPreparedOnePartVisualTrial.Execute((string)report["candidatePath"],(string)report["candidateSHA256"],CurrentReportPath,Hash(CurrentReportPath));EditorApplication.Exit(0);}
            catch(Exception e){Debug.LogException(e);EditorApplication.Exit(2);}
        }
        public static JObject Build()
        {
            Need(Application.isBatchMode,"owned batch only");string id=Guid.NewGuid().ToString("N"),root=Parent+"/"+id;
            CurrentReportPath="Logs/game-quality-goal/packed-normal-frontskin-trial-"+id+".json";
            var report=new JObject{["schema"]="roa.packedNormalFrontSkinTrial.v1",["status"]="FAIL",["nearKey"]="c_000044",["assetsRoot"]=root,
                ["acceptedFrontSkinReportPath"]=AcceptedPath,["acceptedFrontSkinReportSHA256"]=AcceptedSHA,["nearRebakeExecuted"]=false,
                ["sourceModelsResized"]=false,["positionQuantizationOrGeometryCollapse"]=false,["farReady"]=false,["productionStripAllowed"]=false,
                ["full311Or197Accepted"]=false,["actualPixelsAccepted"]=false,["runtimeBudgetAccepted"]=false,["freshGuidDiskCertificateVerified"]=false,
                ["twoSourcePackedRawArithmeticBytes"]=17186472,["prior16MiBSubsetTargetExceededByBytes"]=409256};
            var pins=new Dictionary<string,string>(StringComparer.Ordinal);var imports=new Dictionary<string,string>(StringComparer.Ordinal);
            var scenes=Enumerable.Range(0,SceneManager.sceneCount).Select(i=>SceneManager.GetSceneAt(i)).ToArray();var dirty=scenes.Select(s=>s.isDirty).ToArray();var loaded=scenes.Select(s=>s.isLoaded).ToArray();
            var active=SceneManager.GetActiveScene();var selection=Selection.objects;
            RoaWorldMapFarArchitectureBaker.FrontSkinResult result=null;bool saved=false;Exception failure=null;
            void Pin(string path,string expected,string import=null)
            {
                Need(path!=null&&File.Exists(path)&&expected!=null&&System.Text.RegularExpressions.Regex.IsMatch(expected,"^[a-f0-9]{64}$")&&Hash(path)==expected,"missing/changed source pin: "+path);
                if(pins.TryGetValue(path,out var old))Need(old==expected,"source rebound: "+path);else pins.Add(path,expected);
                if(import!=null){Need(System.Text.RegularExpressions.Regex.IsMatch(import,"^[a-f0-9]{32}$")&&AssetDatabase.GetAssetDependencyHash(path).ToString()==import,"native import changed: "+path);imports[path]=import;}
            }
            try
            {
                Need(Application.unityVersion=="6000.5.8f1"&&EditorUserBuildSettings.activeBuildTarget==BuildTarget.StandaloneWindows64&&!EditorApplication.isCompiling
                    &&!EditorApplication.isUpdating&&!EditorApplication.isPlayingOrWillChangePlaymode&&!BuildPipeline.isBuildingPlayer
                    &&!RoaWorldMapPreparedArchitectureAuthoring.IsRunning&&!RoaPreparedRetainingFarDerivationProbe.IsRunning,"idle owned Win64 batch required");
                Pin(AcceptedPath,AcceptedSHA);var accepted=JObject.Parse(File.ReadAllText(AcceptedPath));
                Need((string)accepted["status"]=="PASS_ONE_PART_FIRST_FACE_FRONTSKIN_GEOMETRY_TRIAL_ONLY"&&(bool?)accepted["cleanupVerified"]==true
                    &&(bool?)accepted["sourceAndSelectedNearInputsUnchanged"]==true&&(bool?)accepted["geometryOnlyCandidateComplete"]==true
                    &&(string)accepted["nearKey"]=="c_000044"&&(long?)accepted["candidateRawBytes"]==79872,"accepted exact-position frontskin authority changed");
                string recipePath=(string)accepted["nearRecipePath"];Need(recipePath!=null&&recipePath.StartsWith("Assets/Art/Kromka/PreparedArchitecture/",StringComparison.Ordinal)&&!recipePath.Contains(".."),"foreign near recipe");
                Pin(recipePath,(string)accepted["nearRecipeSHA256"]);var recipe=JObject.Parse(File.ReadAllText(recipePath));
                string producer=RoaWorldMapPreparedArchitectureAuthoring.RetainingFarNearProducer();
                Need((string)recipe["producerFingerprint"]==producer&&(string)recipe["target"]=="StandaloneWindows64"&&(bool?)recipe["allExpandedRecordsAndFreshGuidDiskImportsVerified"]==true
                    &&(bool?)recipe["nativeRelativeTrsBoundsAndProbeContextVerified"]==true&&(bool?)recipe["productionStripAllowed"]==false,"near producer/native source authority changed");
                foreach(var row in (JArray)recipe["sourceInputs"])Pin((string)row["path"],(string)row["sha256"]);
                var near=((JArray)recipe["near"]).Single(r=>(string)r["key"]=="c_000044");var spec=near["specificationWithoutTargetBundle"];
                Need((string)spec["SourceGuid"]=="cf29aaf903138884e9b02756d2f82f4a"&&(string)spec["SourceLocalId"]=="4525227063053564894"
                    &&(int?)spec["FirstTriangle"]==0&&(int?)spec["TriangleCount"]==8192,"source part identity changed");
                foreach(string kind in new[]{"mesh","prefab"}){Pin((string)near[kind+"Path"],(string)near[kind+"SHA256"],(string)near[kind+"ImportHash"]);Pin((string)near[kind+"Path"]+".meta",(string)near[kind+"MetaSHA256"]);}
                var material=((JArray)recipe["sharedMaterialDerivatives"]).Single(m=>(string)m["path"]==(string)near["materialPath"]);
                Pin((string)material["path"],(string)material["sha256"],(string)material["importHash"]);Pin((string)material["path"]+".meta",(string)material["metaSHA256"]);
                Pin((string)accepted["prismProducerPath"],(string)accepted["prismProducerSHA256"]);Pin((string)accepted["prismProducerPath"]+".meta",(string)accepted["prismProducerMetaSHA256"]);
                foreach(string name in new[]{"RoaWorldMapFarArchitectureBaker.PackedNormalFrontSkinTrial","RoaPreparedPackedNormalFrontSkinTrialProbe"})
                {string path="Assets/Editor/"+name+".cs";Pin(path,Hash(path));Pin(path+".meta",Hash(path+".meta"));}
                string frontPath=(string)accepted["candidatePath"],mappingPath=(string)accepted["mappingPath"];
                Need(frontPath!=null&&frontPath.StartsWith("Assets/Art/Kromka/PreparedRetainingFrontSkinTrials/",StringComparison.Ordinal)&&!frontPath.Contains("..")
                    &&mappingPath==Path.GetDirectoryName(frontPath).Replace('\\','/')+"/mapping.json","foreign accepted frontskin paths");
                Pin(frontPath,(string)accepted["candidateSHA256"]);Pin(frontPath+".meta",(string)accepted["candidateMetaSHA256"]);Pin(mappingPath,(string)accepted["mappingSHA256"]);
                var original=AssetDatabase.LoadAssetAtPath<Mesh>((string)near["meshPath"]);var front=AssetDatabase.LoadAssetAtPath<Mesh>(frontPath);
                Need(original!=null&&front!=null&&!original.isReadable&&!front.isReadable&&!EditorUtility.IsDirty(original)&&!EditorUtility.IsDirty(front),"missing/dirty/readable source meshes");
                var prefab=AssetDatabase.LoadAssetAtPath<GameObject>((string)near["prefabPath"]);Need(prefab!=null&&!EditorUtility.IsDirty(prefab),"source prefab missing/dirty");
                var filters=prefab.GetComponentsInChildren<MeshFilter>(true);var renderers=prefab.GetComponentsInChildren<MeshRenderer>(true);
                Need(filters.Length==1&&renderers.Length==1&&filters[0].gameObject==renderers[0].gameObject&&filters[0].sharedMesh==original
                    &&renderers[0].sharedMaterials.Length==1&&AssetDatabase.GetAssetPath(renderers[0].sharedMaterial)==(string)near["materialPath"]
                    &&!renderers[0].HasPropertyBlock()&&renderers[0].additionalVertexStreams==null,"source render context changed");
                var frame=RoaWorldMapPreparedArchitectureAuthoring.RelativeMapFrame(filters[0].transform,prefab.transform);
                Need(Enumerable.Range(0,16).All(i=>BitConverter.SingleToInt32Bits(frame[i])==(int)accepted["sourceFrameColumnMajorBits"][i]),"source native TRS changed");
                var mapping=JObject.Parse(File.ReadAllText(mappingPath))["SourceVertexForOutput"].Values<int>().ToArray();
                var exact=new RoaWorldMapFarArchitectureBaker.FrontSkinResult{Mesh=front,SourceVertexForOutput=mapping};
                var exactCertificate=RoaWorldMapFarArchitectureBaker.VerifyFrontSkinTrial(original,frame,exact);
                result=RoaWorldMapFarArchitectureBaker.BakePackedNormalFrontSkinTrial(original,frame,exact);
                report["acceptedFirstFaceCertificate"]=exactCertificate;report["certificate"]=result.Certificate.DeepClone();
                report["sourceMeshPath"]=near["meshPath"].DeepClone();report["sourceMeshSHA256"]=near["meshSHA256"].DeepClone();
                report["sourceFrontSkinPath"]=frontPath;report["sourceFrontSkinSHA256"]=accepted["candidateSHA256"].DeepClone();
                report["sourceFrameColumnMajorBits"]=accepted["sourceFrameColumnMajorBits"].DeepClone();report["nearRecipePath"]=recipePath;report["nearRecipeSHA256"]=Hash(recipePath);
                report["normalMaximumDegrees"]=result.Certificate["maximumNativeDecodedNormalDirectionAngleDegreesDouble"].DeepClone();
                Need(!Directory.Exists(root),"fresh packed output already exists");if(!AssetDatabase.IsValidFolder(Parent))Need(!string.IsNullOrEmpty(AssetDatabase.CreateFolder("Assets/Art/Kromka","PreparedPackedNormalFrontSkinTrials")),"parent folder create failed");
                Need(!string.IsNullOrEmpty(AssetDatabase.CreateFolder(Parent,id)),"fresh output folder create failed");string pathOut=root+"/c_000044.asset";
                result.Mesh.UploadMeshData(true);AssetDatabase.CreateAsset(result.Mesh,pathOut);saved=true;AssetDatabase.SaveAssetIfDirty(result.Mesh);
                report["savedNativeCertificate"]=RoaWorldMapFarArchitectureBaker.VerifyPackedNormalFrontSkinTrial(original,frame,exact,result);
                report["candidatePath"]=pathOut;report["candidateSHA256"]=Hash(pathOut);report["candidateMetaSHA256"]=Hash(pathOut+".meta");report["candidateRawBytes"]=55296;
                string mapOut=root+"/mapping.json";File.WriteAllText(mapOut,new JObject{["SourceVertexForOutput"]=new JArray(result.SourceVertexForOutput)}.ToString()+"\n");
                report["mappingPath"]=mapOut;report["mappingSHA256"]=Hash(mapOut);report["geometryOnlyCandidateComplete"]=true;
            }
            catch(Exception e){failure=e;report["error"]=e.ToString();Debug.LogException(e);}
            finally
            {
                try
                {
                    if(result!=null&&!saved)result.Dispose();foreach(var pin in pins)Need(Hash(pin.Key)==pin.Value,"source bytes changed: "+pin.Key);
                    foreach(var pin in imports)Need(AssetDatabase.GetAssetDependencyHash(pin.Key).ToString()==pin.Value,"source import changed: "+pin.Key);
                    Need(SceneManager.sceneCount==scenes.Length&&SceneManager.GetActiveScene()==active,"foreign scene set changed");
                    for(int i=0;i<scenes.Length;i++)Need(scenes[i].IsValid()&&scenes[i].isDirty==dirty[i]&&scenes[i].isLoaded==loaded[i],"foreign scene state changed");
                    Selection.objects=selection;Need(Selection.objects.SequenceEqual(selection),"selection did not restore");report["cleanupVerified"]=true;report["sourceAndSelectedNearInputsUnchanged"]=true;
                }
                catch(Exception e){report["cleanupError"]=e.ToString();failure=failure==null?e:new AggregateException(failure,e);}
                report["pins"]=new JArray(pins.Select(p=>new JObject{["path"]=p.Key,["sha256"]=p.Value,["nativeImportHash"]=imports.TryGetValue(p.Key,out var value)?value:null}));
                report["completedUtc"]=DateTime.UtcNow.ToString("O");report["status"]=failure==null?"PASS_ONE_PART_EXACT_POSITION_PACKED_NORMAL_FRONTSKIN_TRIAL_ONLY":"FAIL";
                report["limits"]=new JArray("First-face frontskin still omits backs/sides. Exact Float32 positions and indices; normals are intentionally quantized with measured native readback <=.4deg.",
                    "Only c_000044. No new fresh-GUID disk proof, full311/all197/runtime96MiB or prior16MiBtarget acceptance; 17,186,472B whole-two-source arithmetic exceeds16MiB.");
                Need(!File.Exists(CurrentReportPath),"historical report already exists");File.WriteAllText(CurrentReportPath,report.ToString()+"\n");
            }
            if(failure!=null)throw new InvalidOperationException("Packed normal frontskin failed; "+CurrentReportPath,failure);return report;
        }
    }
}
#endif
