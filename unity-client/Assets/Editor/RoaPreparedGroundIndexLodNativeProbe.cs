#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Newtonsoft.Json.Linq;
using Unity.Collections;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace RealmOfAshes.EditorTools
{
    public static class RoaPreparedGroundIndexLodNativeProbe
    {
        public const string DefaultRecipe="C:/Temp/kromka-ground-index-lod-9f2930375f89429297b139b750d61e537/recipe.json";
        public const string DefaultRecipeSHA256="d78a6ba511be7a097982db5b1089720076bb6bbd9afe369e0f096ec991730666";
        const string NearRecipe="Assets/Art/Kromka/PreparedArchitecture/6352d71dbe124b348b73ab6fac965820/near-foundation.json";
        const string NearSHA="468863fa5899318f108880d27b7368f6be4678345462d96a4e30c613e8c8d73e";
        const string Parent="Assets/Art/Kromka/PreparedGroundIndexLodTrials";
        static Work _work;public static bool IsRunning=>_work!=null;
        public static bool LastSucceeded{get;private set;}public static string CurrentReportPath{get;private set;}
        static void Need(bool ok,string why){if(!ok)throw new InvalidOperationException("Ground index LOD: "+why);}
        static string Hash(string path){using var h=SHA256.Create();using var s=File.OpenRead(path);return BitConverter.ToString(h.ComputeHash(s)).Replace("-","").ToLowerInvariant();}
        public static void Run()=>Begin(DefaultRecipe,DefaultRecipeSHA256,true);
        public static void Begin(string recipePath,string recipeSHA256,bool exitWhenDone=false)
        {
            Need(Application.isBatchMode&&!IsRunning&&!EditorApplication.isCompiling&&!EditorApplication.isUpdating&&!EditorApplication.isPlayingOrWillChangePlaymode
                &&!BuildPipeline.isBuildingPlayer&&!RoaWorldMapPreparedArchitectureAuthoring.IsRunning&&!RoaPreparedPackedNormalRetainingBulkProbe.IsRunning
                &&Application.unityVersion=="6000.5.8f1"&&EditorUserBuildSettings.activeBuildTarget==BuildTarget.StandaloneWindows64,"idle owned Win64 batch required");
            _work=new Work(recipePath,recipeSHA256,exitWhenDone);CurrentReportPath=_work.ReportPath;LastSucceeded=false;
            EditorApplication.update+=Tick;EditorApplication.quitting+=Abort;AssemblyReloadEvents.beforeAssemblyReload+=Abort;EditorApplication.playModeStateChanged+=Play;
        }
        static void Tick(){try{if(!_work.Step())Complete(null);}catch(Exception e){Complete(e);}}
        static void Abort(){if(_work!=null)Complete(new InvalidOperationException("owned ground import interrupted"));}
        static void Play(PlayModeStateChange state){if(state==PlayModeStateChange.ExitingEditMode)Abort();}
        static void Complete(Exception failure)
        {
            var w=_work;if(w==null)return;_work=null;EditorApplication.update-=Tick;EditorApplication.quitting-=Abort;AssemblyReloadEvents.beforeAssemblyReload-=Abort;EditorApplication.playModeStateChanged-=Play;
            try{w.Cleanup();}catch(Exception e){failure=failure==null?e:new AggregateException(failure,e);}
            try{w.Finish(failure);LastSucceeded=failure==null;}catch(Exception e){Debug.LogException(e);failure=failure==null?e:new AggregateException(failure,e);LastSucceeded=false;}
            if(w.ExitWhenDone)EditorApplication.Exit(failure==null?0:2);
        }
        sealed class Part{public JObject Row;public Mesh Original,Candidate;public int[] Map;public byte[] Bytes,Indices;public string Path;public bool Saved;}
        sealed class Work
        {
            readonly string _id=Guid.NewGuid().ToString("N"),_recipePath,_recipeSHA;
            readonly Dictionary<string,string> _pins=new Dictionary<string,string>(StringComparer.Ordinal),_imports=new Dictionary<string,string>(StringComparer.Ordinal);
            readonly Scene[] _scenes=Enumerable.Range(0,SceneManager.sceneCount).Select(SceneManager.GetSceneAt).ToArray();readonly bool[] _dirty,_loaded;
            readonly Scene _active=SceneManager.GetActiveScene();readonly UnityEngine.Object[] _selection=Selection.objects;
            readonly Stack<IEnumerator> _stack=new Stack<IEnumerator>();readonly List<Part> _batch=new List<Part>();readonly JArray _parts=new JArray();
            readonly double _deadline=EditorApplication.timeSinceStartup+1200;JObject _offline;string _rootGuid;bool _cleanup,_stopFailed;int _editing,_batches;long _raw;
            public readonly bool ExitWhenDone;string Root=>Parent+"/"+_id;
            public string ReportPath=>"Logs/game-quality-goal/ground-index-lod-native-"+_id+".json";
            public Work(string recipe,string sha,bool exit){_recipePath=recipe;_recipeSHA=sha;ExitWhenDone=exit;_dirty=_scenes.Select(s=>s.isDirty).ToArray();_loaded=_scenes.Select(s=>s.isLoaded).ToArray();_stack.Push(Execute());}
            public bool Step()
            {
                Need(EditorApplication.timeSinceStartup<_deadline&&!EditorApplication.isPlayingOrWillChangePlaymode&&!BuildPipeline.isBuildingPlayer&&_editing==0,"deadline/state/import pause violation");
                while(_stack.Count>0){var e=_stack.Peek();if(!e.MoveNext()){_stack.Pop();(e as IDisposable)?.Dispose();continue;}if(e.Current is IEnumerator nested){_stack.Push(nested);continue;}return true;}return false;
            }
            void Pin(string file,string expected)
            {
                Need(file!=null&&File.Exists(file)&&expected!=null&&System.Text.RegularExpressions.Regex.IsMatch(expected,"^[a-f0-9]{64}$")&&Hash(file)==expected,"missing/changed pinned file: "+file);
                if(_pins.TryGetValue(file,out var old))Need(old==expected,"file rebound");else _pins.Add(file,expected);
            }
            void Asset(string file){string value=AssetDatabase.GetAssetDependencyHash(file).ToString();if(_imports.TryGetValue(file,out var old))Need(old==value,"source import changed");else _imports.Add(file,value);}
            void CheckInputs(){foreach(var p in _pins)Need(Hash(p.Key)==p.Value,"source/raw bytes changed: "+p.Key);foreach(var p in _imports)Need(AssetDatabase.GetAssetDependencyHash(p.Key).ToString()==p.Value,"source import changed: "+p.Key);}
            byte[] Artifact(JObject row,string suffix)
            {
                string root=Path.GetFullPath((string)_offline["outputRoot"]).Replace('\\','/');var a=((JArray)row["artifacts"]).Single(r=>((string)r["path"]).EndsWith("."+suffix,StringComparison.Ordinal));
                string file=(string)a["path"];Need(Path.GetFullPath(file).Replace('\\','/')==root+"/parts/"+(string)row["nearKey"]+"."+suffix,"foreign raw candidate");Pin(file,(string)a["sha256"]);byte[] bytes=File.ReadAllBytes(file);Need(bytes.LongLength==(long)a["bytes"],"raw extent changed");return bytes;
            }
            static string Shown(JToken value)=>value==null?"<missing>":value.Type+":"+value.ToString(Newtonsoft.Json.Formatting.None);
            static void RowField(JObject row,string field,bool ok,JToken actual=null,JToken expected=null)
                =>Need(ok,(string)row["nearKey"]+"."+field+" changed; actual="+Shown(actual)+" expected="+Shown(expected));
            static void CanonicalSpecification(JObject row,JObject accepted)
            {
                const string name="specificationWithoutTargetBundle";
                var actual=row[name] as JObject;var expected=accepted[name] as JObject;
                RowField(row,name,actual!=null&&expected!=null,actual,expected);
                RowField(row,name+".properties",new HashSet<string>(actual.Properties().Select(p=>p.Name),StringComparer.Ordinal).SetEquals(expected.Properties().Select(p=>p.Name)),actual,expected);
                foreach(var property in expected.Properties())
                {
                    var value=actual[property.Name];
                    if(property.Name!="MapBounds"){RowField(row,name+"."+property.Name,JToken.DeepEquals(value,property.Value),value,property.Value);continue;}
                    var a=value as JArray;var b=property.Value as JArray;
                    RowField(row,name+".MapBounds",a!=null&&b!=null&&a.Count==6&&b.Count==6,a,b);
                    for(int i=0;i<6;i++)
                    {
                        bool numeric=(a[i].Type==JTokenType.Float||a[i].Type==JTokenType.Integer)&&(b[i].Type==JTokenType.Float||b[i].Type==JTokenType.Integer);
                        RowField(row,name+".MapBounds["+i+"].numeric",numeric,a[i],b[i]);float x=(float)a[i],y=(float)b[i];
                        // Chunk.MapBounds is float[6]: compare its exact native storage bits, not parser double intermediates.
                        RowField(row,name+".MapBounds["+i+"].float32Bits",!float.IsNaN(x)&&!float.IsInfinity(x)&&!float.IsNaN(y)&&!float.IsInfinity(y)&&BitConverter.SingleToInt32Bits(x)==BitConverter.SingleToInt32Bits(y),a[i],b[i]);
                    }
                }
                // Node JSON.stringify writes an integral MapBounds number as 2 instead of 2.0.
                // Native Float32 values were compared bit-exact above. Store the pinned canonical Near token form,
                // preserving the unchanged visual consumer's full specification DeepEquals contract.
                row[name]=expected.DeepClone();
            }
            void Preflight()
            {
                Pin(_recipePath,_recipeSHA);_offline=JObject.Parse(File.ReadAllText(_recipePath));
                Need((string)_offline["schema"]=="roa.ground294MeshoptimizerIndexOnly.v1"&&(string)_offline["status"]=="PASS_294_OFFLINE_INDEX_ONLY_GROUND_CANDIDATES_NOT_NATIVE_OR_PIXEL_ACCEPTANCE"
                    &&(int?)_offline["sourcePartCount"]==294&&(long?)_offline["originalNearRawBytes"]==54395806&&(long?)_offline["candidateRawBytes"]==14745250&&(bool?)_offline["sourcePinsUnchangedBeforeAfter"]==true
                    &&(string)_offline["recipeSHA256"]==NearSHA&&(string)_offline["meshoptimizerVersion"]=="1.3.0"&&(bool?)_offline["actualNativeReadback"]==false&&(bool?)_offline["farReady"]==false,"complete offline source authority required");
                var config=_offline["configuration"];Need(config["flags"].Values<string>().SequenceEqual(new[]{"LockBorder","ErrorAbsolute"})&&config["weights"].Values<double>().SequenceEqual(new[]{1d,1d,1d,1d,1d})
                    &&(double?)config["targetTriangleRatio"]==.25&&(double?)config["targetMapErrorParameter"]==.0005&&(bool?)config["pruneSloppyOrUpdateUsed"]==false,"unexpected offline algorithm options");
                foreach(var pin in (JArray)_offline["sourceInputs"])Pin((string)pin["path"],(string)pin["sha256"]);
                Pin(NearRecipe,NearSHA);var near=JObject.Parse(File.ReadAllText(NearRecipe));var rows=((JArray)near["near"]).OfType<JObject>().ToDictionary(r=>(string)r["key"],StringComparer.Ordinal);
                var sourceKeys=new HashSet<string>(((JArray)near["sourceRows"]).Where(r=>(string)r["kind"]=="base"&&((string)r["mesh"]).StartsWith("WorldSectorGround_",StringComparison.Ordinal)).Select(r=>(string)r["sourceGuid"]+"/"+(string)r["sourceLocalId"]),StringComparer.Ordinal);
                var required=rows.Values.Where(r=>sourceKeys.Contains((string)r["specificationWithoutTargetBundle"]["SourceGuid"]+"/"+(string)r["specificationWithoutTargetBundle"]["SourceLocalId"])).ToArray();var parts=((JArray)_offline["parts"]).OfType<JObject>().ToArray();
                Need(required.Length==294&&parts.Length==294&&new HashSet<string>(parts.Select(r=>(string)r["nearKey"]),StringComparer.Ordinal).SetEquals(required.Select(r=>(string)r["key"]))
                    &&parts.Sum(r=>(long)r["rawBytes"])==14745250,"exact complete ground294 key set required");
                foreach(var row in parts)
                {
                    var accepted=rows[(string)row["nearKey"]];CanonicalSpecification(row,accepted);
                    foreach(var names in new[]{new[]{"nearMeshPath","meshPath"},new[]{"nearMeshSHA256","meshSHA256"},new[]{"nearPrefabPath","prefabPath"},new[]{"materialPath","materialPath"}})
                        RowField(row,names[0],(string)row[names[0]]==(string)accepted[names[1]],row[names[0]],accepted[names[1]]);
                    RowField(row,"retained32ByteRecordsExact",(bool?)row["retained32ByteRecordsExact"]==true,row["retained32ByteRecordsExact"],new JValue(true));
                    foreach(string name in new[]{"missingProtectedEdges","missingComponents","unmappedCandidateTriangles"})
                        RowField(row,name,(int?)row[name]==0,row[name],new JValue(0));
                }
                const string self="Assets/Editor/RoaPreparedGroundIndexLodNativeProbe.cs";Pin(self,Hash(self));Pin(self+".meta",Hash(self+".meta"));CheckInputs();
            }
            static void BoundsExact(Bounds a,Bounds b){for(int i=0;i<3;i++)Need(BitConverter.SingleToInt32Bits(a.center[i])==BitConverter.SingleToInt32Bits(b.center[i])&&BitConverter.SingleToInt32Bits(a.extents[i])==BitConverter.SingleToInt32Bits(b.extents[i]),"source bounds changed");}
            void Verify(Part p)
            {
                var source=p.Original;var mesh=p.Candidate;Need(mesh.vertexCount==p.Map.Length&&mesh.indexFormat==IndexFormat.UInt16&&mesh.subMeshCount==1&&mesh.vertexBufferCount==1&&mesh.GetVertexBufferStride(0)==32
                    &&mesh.GetVertexAttributes().SequenceEqual(source.GetVertexAttributes())&&mesh.GetSubMesh(0).topology==MeshTopology.Triangles&&mesh.GetIndexCount(0)==(uint)p.Indices.Length/2,"native candidate layout/topology changed");
                BoundsExact(mesh.bounds,source.bounds);BoundsExact(mesh.GetSubMesh(0).bounds,source.GetSubMesh(0).bounds);
                using var original=MeshUtility.AcquireReadOnlyMeshData(source);using var candidate=MeshUtility.AcquireReadOnlyMeshData(mesh);
                var oldBytes=original[0].GetVertexData<byte>(0);var newBytes=candidate[0].GetVertexData<byte>(0);var indices=candidate[0].GetIndexData<byte>();
                Need(oldBytes.Length==source.vertexCount*32&&newBytes.Length==p.Bytes.Length&&indices.Length==p.Indices.Length,"native byte extent differs");
                for(int i=0;i<p.Map.Length;i++){Need(p.Map[i]>=0&&p.Map[i]<source.vertexCount,"source map out of range");for(int k=0;k<32;k++)Need(newBytes[i*32+k]==p.Bytes[i*32+k]&&newBytes[i*32+k]==oldBytes[p.Map[i]*32+k],"retained FULL32 source record differs");}
                for(int i=0;i<indices.Length;i++)Need(indices[i]==p.Indices[i],"native output index bytes differ");
            }
            Part Create(JObject row)
            {
                string meshPath=(string)row["nearMeshPath"];Asset(meshPath);var original=AssetDatabase.LoadAssetAtPath<Mesh>(meshPath);
                Need(original!=null&&!original.isReadable&&!EditorUtility.IsDirty(original)&&original.subMeshCount==1&&original.vertexBufferCount==1&&original.GetVertexBufferStride(0)==32&&original.vertexCount==(int)row["sourceVertices"]
                    &&original.indexFormat==IndexFormat.UInt16&&original.GetTopology(0)==MeshTopology.Triangles&&original.GetIndexCount(0)==(uint)row["sourceTriangles"]*3,"native original source changed");
                var attrs=original.GetVertexAttributes();Need(attrs.Length==3&&attrs.All(a=>a.stream==0&&a.format==VertexAttributeFormat.Float32)
                    &&attrs[0].attribute==VertexAttribute.Position&&attrs[0].dimension==3&&attrs[1].attribute==VertexAttribute.Normal&&attrs[1].dimension==3&&attrs[2].attribute==VertexAttribute.TexCoord0&&attrs[2].dimension==2,"source P/N/UV0 declaration changed");
                byte[] vertices=Artifact(row,"vertices.bin"),indices=Artifact(row,"indices.u16.bin"),mapping=Artifact(row,"source-vertex.u32.bin");int count=(int)row["vertices"];
                Need(count>0&&count<=65535&&vertices.Length==count*32&&mapping.Length==count*4&&indices.Length==(int)row["triangles"]*6&&vertices.LongLength+indices.LongLength==(long)row["rawBytes"],"candidate raw/map extent changed");
                var p=new Part{Row=row,Original=original,Bytes=vertices,Indices=indices,Map=Enumerable.Range(0,count).Select(i=>BitConverter.ToInt32(mapping,i*4)).ToArray(),Path=Root+"/Meshes/"+(string)row["nearKey"]+".asset"};
                Need(p.Map.Distinct().Count()==count,"duplicate compact records map");for(int i=0;i<indices.Length;i+=2)Need(BitConverter.ToUInt16(indices,i)<count,"candidate indices out of range");
                try
                {
                    p.Candidate=new Mesh{name="GroundIndexLOD_"+(string)row["nearKey"],indexFormat=IndexFormat.UInt16};p.Candidate.SetVertexBufferParams(count,attrs);
                    p.Candidate.SetVertexBufferData(vertices,0,0,vertices.Length,0,MeshUpdateFlags.DontRecalculateBounds|MeshUpdateFlags.DontValidateIndices);
                    p.Candidate.SetIndexBufferParams(indices.Length/2,IndexFormat.UInt16);p.Candidate.SetIndexBufferData(indices,0,0,indices.Length,MeshUpdateFlags.DontRecalculateBounds|MeshUpdateFlags.DontValidateIndices);
                    var sub=original.GetSubMesh(0);sub.indexStart=0;sub.indexCount=indices.Length/2;sub.baseVertex=0;sub.firstVertex=0;sub.vertexCount=count;
                    p.Candidate.subMeshCount=1;p.Candidate.SetSubMesh(0,sub,MeshUpdateFlags.DontRecalculateBounds|MeshUpdateFlags.DontValidateIndices);p.Candidate.bounds=original.bounds;Verify(p);return p;
                }
                catch{if(p.Candidate!=null)UnityEngine.Object.DestroyImmediate(p.Candidate);throw;}
            }
            void SaveBatch()
            {
                Need(_batch.Count>0&&_batch.Count<=8&&_editing==0,"owned8part batch required");AssetDatabase.StartAssetEditing();_editing=1;
                try{foreach(var p in _batch){p.Candidate.UploadMeshData(true);AssetDatabase.CreateAsset(p.Candidate,p.Path);p.Saved=true;AssetDatabase.SaveAssetIfDirty(p.Candidate);}}
                finally{try{AssetDatabase.StopAssetEditing();}catch{_stopFailed=true;throw;}finally{_editing=0;}}_batches++;
                foreach(var p in _batch)
                {
                    Verify(p);long raw=p.Bytes.LongLength+p.Indices.LongLength;_raw+=raw;
                    _parts.Add(new JObject{["nearKey"]=p.Row["nearKey"].DeepClone(),["specificationWithoutTargetBundle"]=p.Row["specificationWithoutTargetBundle"].DeepClone(),["nearMeshPath"]=p.Row["nearMeshPath"].DeepClone(),["nearMeshSHA256"]=p.Row["nearMeshSHA256"].DeepClone(),["nearPrefabPath"]=p.Row["nearPrefabPath"].DeepClone(),["materialPath"]=p.Row["materialPath"].DeepClone(),
                        ["candidatePath"]=p.Path,["candidateSHA256"]=Hash(p.Path),["candidateMetaSHA256"]=Hash(p.Path+".meta"),["candidateImportHash"]=AssetDatabase.GetAssetDependencyHash(p.Path).ToString(),["vertices"]=p.Map.Length,["triangles"]=p.Indices.Length/6,["rawBytes"]=raw,
                        ["nativeOriginalFull32ByteRecordsAndOutputIndicesExact"]=true,["sourceWholeAndSubmeshBoundsBitsExact"]=true,["offlineArtifacts"]=p.Row["artifacts"].DeepClone(),["approximateMeshoptErrorMap"]=p.Row["approximateMeshoptErrorMap"].DeepClone()});
                    p.Bytes=null;p.Indices=null;p.Map=null;p.Original=null;p.Candidate=null;
                }
                _batch.Clear();
            }
            IEnumerator Execute()
            {
                Preflight();Need(!Directory.Exists(Root),"owned root must be fresh");if(!AssetDatabase.IsValidFolder(Parent))Need(!string.IsNullOrEmpty(AssetDatabase.CreateFolder("Assets/Art/Kromka","PreparedGroundIndexLodTrials")),"create parent");
                Need(!string.IsNullOrEmpty(AssetDatabase.CreateFolder(Parent,_id)),"create owned root");_rootGuid=AssetDatabase.AssetPathToGUID(Root);Need(!string.IsNullOrEmpty(AssetDatabase.CreateFolder(Root,"Meshes")),"create meshes");
                foreach(var row in ((JArray)_offline["parts"]).OfType<JObject>()){_batch.Add(Create(row));if(_batch.Count==8){SaveBatch();Progress();yield return null;}}
                if(_batch.Count>0)SaveBatch();Need(_parts.Count==294&&_raw==14745250,"complete294 native result required");CheckInputs();Progress();
            }
            void Progress()=>File.WriteAllText(ReportPath+".progress.json",new JObject{["parts"]=_parts.Count,["expected"]=294,["rawBytes"]=_raw,["utc"]=DateTime.UtcNow.ToString("O")}.ToString()+"\n");
            public void Cleanup()
            {
                while(_stack.Count>0)(_stack.Pop() as IDisposable)?.Dispose();Need(_editing==0&&!_stopFailed,"import pause did not drain");foreach(var p in _batch)if(p.Candidate!=null&&!p.Saved&&!EditorUtility.IsPersistent(p.Candidate))UnityEngine.Object.DestroyImmediate(p.Candidate);_batch.Clear();
                Need(!Directory.Exists(Root)||AssetDatabase.AssetPathToGUID(Root)==_rootGuid,"owned root identity changed");Need(SceneManager.sceneCount==_scenes.Length&&SceneManager.GetActiveScene()==_active,"foreign scene set changed");for(int i=0;i<_scenes.Length;i++)Need(_scenes[i].IsValid()&&_scenes[i].isLoaded==_loaded[i]&&_scenes[i].isDirty==_dirty[i],"foreign scene state changed");
                Selection.objects=_selection;Need(Selection.objects.SequenceEqual(_selection),"selection restore failed");CheckInputs();_cleanup=true;
            }
            public void Finish(Exception error)
            {
                var r=new JObject{["schema"]="roa.groundIndexLodNative.v1",["status"]=error==null?"PASS_294_GROUND_INDEX_LOD_SAVED_NATIVE_BYTES_ONLY":"FAIL",["utc"]=DateTime.UtcNow.ToString("O"),["offlineRecipePath"]=_recipePath,["offlineRecipeSHA256"]=_recipeSHA,["nearRecipePath"]=NearRecipe,["nearRecipeSHA256"]=NearSHA,["producerFingerprint"]=_offline?["producer13Fingerprint"]?.DeepClone(),
                    ["assetsRoot"]=Root,["assetsRootGuid"]=_rootGuid,["parts"]=_parts,["completedParts"]=_parts.Count,["expectedParts"]=294,["rawBytes"]=_raw,["sourceNearRawBytes"]=54395806,["cleanupVerified"]=_cleanup,["sourceInputsUnchanged"]=_cleanup,["ownedImportPauseDepth"]=_editing,["stopFailed"]=_stopFailed,["importBatches"]=_batches,
                    ["pins"]=new JArray(_pins.Select(p=>new JObject{["path"]=p.Key,["sha256"]=p.Value,["nativeImportHash"]=_imports.TryGetValue(p.Key,out var value)?value:null})),["sourcePositionsNormalsUVsOrTRSModified"]=false,["canonicalSceneOpenedOrSaved"]=false,["nearGeometryRebaked"]=false,["freshGuidProofCopies"]=0,["savedCandidatesPreservedOnFailure"]=true,
                    ["continuousFacingOrProjectedErrorCertified"]=false,["actualPixelsAccepted"]=false,["farReady"]=false,["runtime96MiBBudgetAccepted"]=false,["productionStripAllowed"]=false,["error"]=error?.ToString(),["limits"]=new JArray("Source32-byte records and candidate index bytes verified in native MeshData before/after saving; source whole/submesh AABB exact.","Meshoptimizer weighted error is approximate; topology/interpolation and triangle order change. No continuous/facing/pixel certificate or implicit visual acceptance.","294 ground parts only, no bundle build, render material mutation, authored scale/TRS change, runtime96MiB/full197/WebGL/FPS/OOM acceptance.")};
                Need(!File.Exists(ReportPath),"historical report exists");File.WriteAllText(ReportPath,r.ToString()+"\n");
            }
        }
    }
}
#endif
