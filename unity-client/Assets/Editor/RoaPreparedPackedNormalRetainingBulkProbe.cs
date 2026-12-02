#if UNITY_EDITOR
using System;
using System.Collections;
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
    public static class RoaPreparedPackedNormalRetainingBulkProbe
    {
        const string AdmissionPath="Logs/game-quality-goal/prepared-near-foundation-admission-cb0711b55f6d4d68acf3fc32f625c3dd.json";
        const string AdmissionSHA="3f749af175b73abe735ec31b0f65618138725e0a56d9e8788ca6b7aa209e918c";
        const string PriorFailure="Logs/game-quality-goal/retaining-far-derivation-a8292e56d29b47548fa623b972dcc5d8.json";
        const string PriorFailureSHA="82cb8e8d448cc07eb33906fdafba1fffa1fc0ec2b2339529187772020b80d6de";
        const string Parent="Assets/Art/Kromka/PreparedPackedNormalRetainingBulk";
        const long TrialCap=20L*1024*1024,ExpectedRaw=17186472;
        static Work _work;public static bool IsRunning=>_work!=null;
        public static bool LastSucceeded{get;private set;}public static string CurrentReportPath{get;private set;}
        static void Need(bool ok,string why){if(!ok)throw new InvalidOperationException("Packed retaining bulk: "+why);}
        static string Hash(string path){using var h=SHA256.Create();using var s=File.OpenRead(path);return BitConverter.ToString(h.ComputeHash(s)).Replace("-","").ToLowerInvariant();}
        public static void Run()=>Begin(true);
        public static void Begin(bool exitWhenDone=false)
        {
            Need(Application.isBatchMode&&!IsRunning&&!EditorApplication.isCompiling&&!EditorApplication.isUpdating&&!EditorApplication.isPlayingOrWillChangePlaymode
                &&!BuildPipeline.isBuildingPlayer&&!RoaWorldMapPreparedArchitectureAuthoring.IsRunning&&!RoaPreparedRetainingFarDerivationProbe.IsRunning
                &&Application.unityVersion=="6000.5.8f1"&&EditorUserBuildSettings.activeBuildTarget==BuildTarget.StandaloneWindows64,"idle owned Win64 batch required");
            _work=new Work(exitWhenDone);CurrentReportPath=_work.ReportPath;LastSucceeded=false;
            EditorApplication.update+=Tick;EditorApplication.quitting+=Abort;AssemblyReloadEvents.beforeAssemblyReload+=Abort;EditorApplication.playModeStateChanged+=Play;
        }
        static void Tick(){try{if(!_work.Step())Complete(null);}catch(Exception e){Complete(e);}}
        static void Abort(){if(_work!=null)Complete(new InvalidOperationException("owned bulk derivation interrupted"));}
        static void Play(PlayModeStateChange state){if(state==PlayModeStateChange.ExitingEditMode)Abort();}
        static void Complete(Exception failure)
        {
            var work=_work;if(work==null)return;_work=null;EditorApplication.update-=Tick;EditorApplication.quitting-=Abort;AssemblyReloadEvents.beforeAssemblyReload-=Abort;EditorApplication.playModeStateChanged-=Play;
            try{work.Cleanup();}catch(Exception e){failure=failure==null?e:new AggregateException(failure,e);}
            try{work.Finish(failure);LastSucceeded=failure==null;}catch(Exception e){Debug.LogException(e);failure=failure==null?e:new AggregateException(failure,e);LastSucceeded=false;}
            if(work.ExitWhenDone)EditorApplication.Exit(failure==null?0:2);
        }
        sealed class Part
        {public JObject Row;public Mesh Original;public Matrix4x4 Frame;public string Fingerprint,Candidate,Mapping;public RoaWorldMapFarArchitectureBaker.FrontSkinResult Result;public bool Saved;}
        sealed class Work
        {
            readonly string _id=Guid.NewGuid().ToString("N");readonly Dictionary<string,string> _pins=new Dictionary<string,string>(StringComparer.Ordinal),_imports=new Dictionary<string,string>(StringComparer.Ordinal);
            readonly Scene[] _scenes=Enumerable.Range(0,SceneManager.sceneCount).Select(i=>SceneManager.GetSceneAt(i)).ToArray();readonly bool[] _dirty,_loaded;
            readonly Scene _active=SceneManager.GetActiveScene();readonly UnityEngine.Object[] _selection=Selection.objects;
            readonly List<Part> _batch=new List<Part>();readonly JArray _parts=new JArray();readonly Stack<IEnumerator> _stack=new Stack<IEnumerator>();
            readonly double _deadline=EditorApplication.timeSinceStartup+1200;string _rootGuid,_recipePath,_producer;List<JObject> _rows;long _raw;int _editing,_batches;bool _stopFailed,_cleanup;
            public readonly bool ExitWhenDone;public string Root=>Parent+"/"+_id;string Proof=>"Library/PackedNormalRetainingBulk/"+_id;
            public string ReportPath=>"Logs/game-quality-goal/packed-normal-retaining-bulk-"+_id+".json";
            public Work(bool exit){ExitWhenDone=exit;_dirty=_scenes.Select(s=>s.isDirty).ToArray();_loaded=_scenes.Select(s=>s.isLoaded).ToArray();_stack.Push(Execute());}
            public bool Step()
            {
                Need(EditorApplication.timeSinceStartup<_deadline&&!EditorApplication.isPlayingOrWillChangePlaymode&&!BuildPipeline.isBuildingPlayer&&_editing==0,"owned deadline/state/import pause violation");
                while(_stack.Count>0){var e=_stack.Peek();if(!e.MoveNext()){_stack.Pop();(e as IDisposable)?.Dispose();continue;}if(e.Current is IEnumerator nested){_stack.Push(nested);continue;}return true;}return false;
            }
            void Pin(string path,string expected,string import=null)
            {
                Need(path!=null&&File.Exists(path)&&expected!=null&&System.Text.RegularExpressions.Regex.IsMatch(expected,"^[a-f0-9]{64}$")&&Hash(path)==expected,"source pin missing/changed: "+path);
                if(_pins.TryGetValue(path,out var old))Need(old==expected,"source rebound: "+path);else _pins.Add(path,expected);
                if(import!=null){Need(System.Text.RegularExpressions.Regex.IsMatch(import,"^[a-f0-9]{32}$")&&AssetDatabase.GetAssetDependencyHash(path).ToString()==import,"source import changed: "+path);_imports[path]=import;}
            }
            void CheckInputs()
            {
                Need(_producer==RoaWorldMapPreparedArchitectureAuthoring.RetainingFarNearProducer(),"accepted near producer changed");
                foreach(var p in _pins)Need(Hash(p.Key)==p.Value,"source bytes changed: "+p.Key);
                foreach(var p in _imports)Need(AssetDatabase.GetAssetDependencyHash(p.Key).ToString()==p.Value,"source import changed: "+p.Key);
            }
            static bool Under(string path,string root)=>path!=null&&path.StartsWith(root+"/",StringComparison.Ordinal)&&!path.Contains("..");
            void Preflight()
            {
                Pin(AdmissionPath,AdmissionSHA);Pin(PriorFailure,PriorFailureSHA);Need((string)JObject.Parse(File.ReadAllText(PriorFailure))["status"]=="FAR_RAW_BUDGET_BLOCKED","prior16MiB refusal changed");var admission=JObject.Parse(File.ReadAllText(AdmissionPath));
                Need((string)admission["status"]=="PASS_EXACT_NEAR_FOUNDATION_ADMISSION_ONLY"&&(bool?)admission["admitted"]==true&&(bool?)admission["sourceProjectionVerified"]==true
                    &&(int?)admission["sourceMeshCount"]==33&&(long?)admission["sourceRawBytes"]==218788420,"complete accepted near33 authority required");
                string childPath=(string)admission["childPath"];Need(Under(childPath,"Logs/game-quality-goal"),"foreign near child");Pin(childPath,(string)admission["childSHA256"]);
                var child=JObject.Parse(File.ReadAllText(childPath));_producer=RoaWorldMapPreparedArchitectureAuthoring.RetainingFarNearProducer();
                Need((string)child["status"]=="PASS_EXACT_NEAR_FOUNDATION_ONLY"&&(string)child["producerFingerprint"]==_producer&&(bool?)child["sourceBytesAndImportsUnchanged"]==true
                    &&(bool?)child["originalEditorStateRestored"]==true,"near source/cleanup authority changed");
                string nearRoot=(string)child["assetsRoot"];_recipePath=(string)admission["nearFoundationPath"];
                Need(nearRoot=="Assets/Art/Kromka/PreparedArchitecture/"+(string)child["publicationId"]&&_recipePath==nearRoot+"/near-foundation.json","foreign near recipe");
                Pin(_recipePath,(string)admission["nearFoundationSHA256"]);var recipe=JObject.Parse(File.ReadAllText(_recipePath));
                Need((string)recipe["schema"]=="roa.twoHeavyExactNearFoundation.v1"&&(string)recipe["producerFingerprint"]==_producer&&(string)recipe["target"]=="StandaloneWindows64"
                    &&(bool?)recipe["allExpandedRecordsAndFreshGuidDiskImportsVerified"]==true&&(bool?)recipe["nativeRelativeTrsBoundsAndProbeContextVerified"]==true&&(bool?)recipe["productionStripAllowed"]==false,"near recipe native proof changed");
                foreach(var row in (JArray)recipe["sourceInputs"])Pin((string)row["path"],(string)row["sha256"]);
                foreach(string name in new[]{"RoaWorldMapFarArchitectureBaker.PackedNormalRetainingBulk","RoaPreparedPackedNormalRetainingBulkProbe"})
                {string path="Assets/Editor/"+name+".cs";Pin(path,Hash(path));Pin(path+".meta",Hash(path+".meta"));}
                string[] guids={"cf29aaf903138884e9b02756d2f82f4a","acf4fe1be6ebd234ba989ae2dacc9339"},ids={"4525227063053564894","5639995187936872970"},zones={"z_10_07","z_15_10"};
                int[] counts={141,170},triangles={1153592,1392552};long[] raw={34607760,41776560};
                var all=(JArray)recipe["near"];Need(all.Count==721&&all.Select(r=>(string)r["key"]).Distinct(StringComparer.Ordinal).Count()==721,"complete near721 recipe changed");
                _rows=new List<JObject>();
                for(int source=0;source<2;source++)
                {
                    var sourceRow=((JArray)recipe["sourceRows"]).Single(r=>(string)r["sourceGuid"]==guids[source]&&(string)r["sourceLocalId"]==ids[source]);
                    Need((string)sourceRow["zoneId"]==zones[source]&&(long?)sourceRow["rawBytes"]==raw[source]&&(int?)sourceRow["chunks"]==counts[source],"two retaining source tuple changed");
                    var chosen=all.OfType<JObject>().Where(r=>(string)r["specificationWithoutTargetBundle"]["SourceGuid"]==guids[source]&&(string)r["specificationWithoutTargetBundle"]["SourceLocalId"]==ids[source])
                        .OrderBy(r=>(int)r["specificationWithoutTargetBundle"]["FirstTriangle"]).ToArray();Need(chosen.Length==counts[source],"retaining partition count changed");int cursor=0;
                    foreach(var row in chosen)
                    {
                        var spec=row["specificationWithoutTargetBundle"];int n=(int)spec["TriangleCount"];
                        Need((string)spec["ZoneId"]==zones[source]&&(string)spec["Role"]=="Near"&&(int?)spec["SubMesh"]==0&&(int?)spec["FirstTriangle"]==cursor&&n>0&&n<=8192&&n%8==0
                            &&(string)spec["GeometryFingerprint"]==(string)sourceRow["geometryFingerprint"]&&(string)spec["SourcePath"]==(string)sourceRow["sourcePath"]
                            &&System.Text.RegularExpressions.Regex.IsMatch((string)row["key"],"^c_[0-9]{6}$"),"retaining partition hole/identity changed");cursor+=n;
                        foreach(string kind in new[]{"mesh","prefab"}){string path=(string)row[kind+"Path"];Need(Under(path,nearRoot),"foreign near derivative");Pin(path,(string)row[kind+"SHA256"],(string)row[kind+"ImportHash"]);Pin(path+".meta",(string)row[kind+"MetaSHA256"]);}
                        var material=((JArray)recipe["sharedMaterialDerivatives"]).Single(m=>(string)m["path"]==(string)row["materialPath"]);Need(Under((string)material["path"],nearRoot),"foreign selected material");
                        Pin((string)material["path"],(string)material["sha256"],(string)material["importHash"]);Pin((string)material["path"]+".meta",(string)material["metaSHA256"]);_rows.Add(row);
                    }
                    Need(cursor==triangles[source],"whole retaining triangle range changed");
                }
                Need(_rows.Count==311,"exactly311 retaining source partitions required");CheckInputs();
            }
            Part Derive(JObject row)
            {
                var prefab=AssetDatabase.LoadAssetAtPath<GameObject>((string)row["prefabPath"]);Need(prefab!=null&&!EditorUtility.IsDirty(prefab),"near prefab missing/dirty");
                var filters=prefab.GetComponentsInChildren<MeshFilter>(true);var renderers=prefab.GetComponentsInChildren<MeshRenderer>(true);
                Need(filters.Length==1&&renderers.Length==1&&filters[0].gameObject==renderers[0].gameObject,"near render leaf changed");var leaf=filters[0].transform;
                foreach(var node in prefab.GetComponentsInChildren<Transform>(true))Need(node.childCount==(node==leaf?0:1)&&node.GetComponents<Component>().Length==(node==leaf?3:1)
                    &&node.GetComponents<Component>().All(c=>c is Transform||node==leaf&&(c is MeshFilter||c is MeshRenderer)),"near hierarchy has extra behavior");
                var original=filters[0].sharedMesh;Need(original!=null&&!original.isReadable&&!EditorUtility.IsDirty(original)&&AssetDatabase.GetAssetPath(original)==(string)row["meshPath"]
                    &&renderers[0].sharedMaterials.Length==1&&AssetDatabase.GetAssetPath(renderers[0].sharedMaterial)==(string)row["materialPath"]&&!renderers[0].HasPropertyBlock()&&renderers[0].additionalVertexStreams==null,"near native render state changed");
                var part=new Part{Row=row,Original=original,Frame=RoaWorldMapPreparedArchitectureAuthoring.RelativeMapFrame(leaf,prefab.transform),Fingerprint=RoaWorldMapWebGlSceneBudget.ExactGeometryFingerprint(original)};
                try
                {
                    part.Result=RoaWorldMapFarArchitectureBaker.BakePackedNormalRetainingPart(original,part.Frame);Need((long)part.Result.Certificate["sourceRawBytes"]==(long)row["specificationWithoutTargetBundle"]["RawGeometryBytes"],"near source raw count changed");
                    part.Candidate=Root+"/Meshes/"+(string)row["key"]+".asset";part.Mapping=Proof+"/"+(string)row["key"]+".mapping.bin";return part;
                }
                catch{part.Result?.Dispose();throw;}
            }
            void ImportBatch(Action action)
            {
                Need(_editing==0&&!_stopFailed,"import pause already active/failed");AssetDatabase.StartAssetEditing();_editing=1;
                try{action();}finally{try{AssetDatabase.StopAssetEditing();}catch{_stopFailed=true;throw;}finally{_editing=0;}}_batches++;
            }
            void SaveBatch()
            {
                Need(_batch.Count>0&&_batch.Count<=8,"bounded eight-part batch required");
                ImportBatch(()=>{foreach(var p in _batch){p.Result.Mesh.name="PackedRetaining_"+(string)p.Row["key"];p.Result.Mesh.UploadMeshData(true);AssetDatabase.CreateAsset(p.Result.Mesh,p.Candidate);p.Saved=true;AssetDatabase.SaveAssetIfDirty(p.Result.Mesh);}});
                foreach(var p in _batch)
                {
                    var proof=RoaWorldMapFarArchitectureBaker.VerifyPackedNormalRetainingPart(p.Original,p.Frame,p.Result);
                    Need(RoaWorldMapWebGlSceneBudget.ExactGeometryFingerprint(p.Original)==p.Fingerprint,"near native source changed while saving");
                    using(var writer=new BinaryWriter(File.Open(p.Mapping,FileMode.CreateNew))){writer.Write(0x504E4631);writer.Write(p.Result.SourceVertexForOutput.Length);foreach(int vertex in p.Result.SourceVertexForOutput)writer.Write(vertex);}
                    long raw=(long)proof["rawBytes"];_raw=checked(_raw+raw);Need(_raw<=TrialCap,"explicit20MiB TRIAL raw cap exceeded; no runtime admission");
                    _parts.Add(new JObject{["nearKey"]=p.Row["key"].DeepClone(),["specificationWithoutTargetBundle"]=p.Row["specificationWithoutTargetBundle"].DeepClone(),
                        ["nearMeshPath"]=p.Row["meshPath"].DeepClone(),["nearMeshSHA256"]=p.Row["meshSHA256"].DeepClone(),["nearPrefabPath"]=p.Row["prefabPath"].DeepClone(),["materialPath"]=p.Row["materialPath"].DeepClone(),
                        ["localToMapColumnMajorBits"]=new JArray(Enumerable.Range(0,16).Select(i=>BitConverter.SingleToInt32Bits(p.Frame[i]))),["sourcePartGeometryFingerprint"]=p.Fingerprint,
                        ["candidatePath"]=p.Candidate,["candidateSHA256"]=Hash(p.Candidate),["candidateMetaSHA256"]=Hash(p.Candidate+".meta"),["candidateImportHash"]=AssetDatabase.GetAssetDependencyHash(p.Candidate).ToString(),
                        ["mappingPath"]=p.Mapping,["mappingSHA256"]=Hash(p.Mapping),["rawBytes"]=raw,["savedNativeCertificate"]=proof});
                    p.Result.SourceVertexForOutput=null;p.Result=null;p.Original=null;
                }
                _batch.Clear();
            }
            IEnumerator Execute()
            {
                Preflight();Need(!Directory.Exists(Root)&&!Directory.Exists(Proof),"owned output must be fresh");
                if(!AssetDatabase.IsValidFolder(Parent))Need(!string.IsNullOrEmpty(AssetDatabase.CreateFolder("Assets/Art/Kromka","PreparedPackedNormalRetainingBulk")),"parent folder create failed");
                Need(!string.IsNullOrEmpty(AssetDatabase.CreateFolder(Parent,_id)),"owned root create failed");_rootGuid=AssetDatabase.AssetPathToGUID(Root);Need(!string.IsNullOrEmpty(AssetDatabase.CreateFolder(Root,"Meshes")),"owned meshes folder create failed");Directory.CreateDirectory(Proof);
                Progress();yield return null;
                foreach(var row in _rows){_batch.Add(Derive(row));if(_batch.Count==8){SaveBatch();Progress();yield return null;}}
                if(_batch.Count>0)SaveBatch();Need(_parts.Count==311&&_raw==ExpectedRaw&&_parts.Sum(p=>(int)p["savedNativeCertificate"]["triangles"])==318268,"full311 exact expected packed extent changed");CheckInputs();Progress();
            }
            void Progress()=>File.WriteAllText(ReportPath+".progress.json",new JObject{["completedParts"]=_parts.Count,["expectedParts"]=311,["rawBytes"]=_raw,["trialRawCapBytes"]=TrialCap,["utc"]=DateTime.UtcNow.ToString("O")}.ToString()+"\n");
            public void Cleanup()
            {
                while(_stack.Count>0)(_stack.Pop() as IDisposable)?.Dispose();Need(_editing==0&&!_stopFailed,"owned import pause did not drain");
                foreach(var p in _batch)if(p.Result!=null&&!p.Saved&&p.Result.Mesh!=null&&!EditorUtility.IsPersistent(p.Result.Mesh))p.Result.Dispose();_batch.Clear();
                Need(!Directory.Exists(Root)||AssetDatabase.AssetPathToGUID(Root)==_rootGuid,"owned output identity changed");
                Need(SceneManager.sceneCount==_scenes.Length&&SceneManager.GetActiveScene()==_active,"foreign scene set changed");
                for(int i=0;i<_scenes.Length;i++)Need(_scenes[i].IsValid()&&_scenes[i].isDirty==_dirty[i]&&_scenes[i].isLoaded==_loaded[i],"foreign scene state changed");
                Selection.objects=_selection;Need(Selection.objects.SequenceEqual(_selection),"selection did not restore");CheckInputs();_cleanup=true;
            }
            public void Finish(Exception error)
            {
                var report=new JObject{["schema"]="roa.packedNormalRetainingBulk.v1",["status"]=error==null?"PASS_311_PACKED_NORMAL_RETAINING_FRONTSKIN_OFFLINE_ONLY":"FAIL",
                    ["completedUtc"]=DateTime.UtcNow.ToString("O"),["admissionPath"]=AdmissionPath,["admissionSHA256"]=AdmissionSHA,["nearRecipePath"]=_recipePath,["nearRecipeSHA256"]=_recipePath!=null?Hash(_recipePath):null,
                    ["producerFingerprint"]=_producer,["assetsRoot"]=Root,["assetsRootGuid"]=_rootGuid,["proofRoot"]=Proof,["completedParts"]=_parts.Count,["expectedParts"]=311,["packedRawBytes"]=_raw,
                    ["explicitTrialRawCapBytes"]=TrialCap,["prior16MiBTargetRetainedAsFailure"]=true,["prior16MiBFailurePath"]=PriorFailure,["prior16MiBFailureSHA256"]=PriorFailureSHA,["prior16MiBTargetExceededByBytes"]=Math.Max(0,_raw-16L*1024*1024),["parts"]=_parts,
                    ["pins"]=new JArray(_pins.Select(p=>new JObject{["path"]=p.Key,["sha256"]=p.Value,["nativeImportHash"]=_imports.TryGetValue(p.Key,out var value)?value:null})),
                    ["cleanupVerified"]=_cleanup,["sourceAndNearInputsUnchanged"]=_cleanup,["ownedImportPauseDepth"]=_editing,["importBatches"]=_batches,["stopFailed"]=_stopFailed,
                    ["nearRebakeExecuted"]=false,["canonicalSceneOpenedOrSaved"]=false,["freshGuidCopiesCreated"]=0,["savedCandidatesPreservedOnFailure"]=true,
                    ["wholeClosedSourceOrProjectedErrorCertified"]=false,["actualPixelsAccepted"]=false,["all33Or197Accepted"]=false,["farReady"]=false,["productionStripAllowed"]=false,["runtime96MiBBudgetAccepted"]=false,["runtime96MiBCapChanged"]=false,
                    ["limits"]=new JArray("Two retaining source tuples only. First source face per prism; sides/back omitted. Exact Float32 positions; normals intentionally quantized<=.4deg.","20MiB is an explicit offline experimental cap. Prior16MiBtarget failure, global96MiB cache/pending/shared limits and visual gates remain open.","Native saved data verified; no hundreds of fresh-GUID proof copies, bundle build, runtime integration or GPU screenshots in this stage."),["error"]=error?.ToString()};
                Need(!File.Exists(ReportPath),"historical report exists");File.WriteAllText(ReportPath,report.ToString()+"\n");
            }
        }
    }
}
#endif
