#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.Rendering;
using Object=UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Existing21 meshes/prefabs, one owned native22-bundle mirror. No geometry bake or authored scene save.</summary>
    public static class RoaWorldMapRoadConsumerProbe
    {
        static readonly Stack<IEnumerator> Work=new Stack<IEnumerator>();
        static readonly List<RoaWorldMapPreparedRenderCache> Caches=new List<RoaWorldMapPreparedRenderCache>();
        static readonly HashSet<string> BundleNames=new HashSet<string>(StringComparer.Ordinal);
        static RoaWorldMapRoadBuildPolicy.Inputs _inputs;
        static RoaWorldMapRoadConsumer _consumer;
        static RoaWorldMapPreparedRenderCatalog.Document _mirror;
        static Scene _preview,_active;
        static (Scene scene,bool dirty)[] _scenes;
        static Object[] _selection;
        static Object _activeSelection;
        static GameObject _root;
        static Camera _camera,_otherCamera;
        static string _id,_folder,_path,_outcome;
        static JObject _report;
        static bool _running,_cleanup,_locked,_exit;
        static double _deadline,_cleanupDeadline;
        public static bool IsRunning=>_running;
        public static bool LastSucceeded{get;private set;}
        public static string CurrentReportPath=>_path;
        static void Need(bool value,string why){if(!value)throw new InvalidOperationException("Road21 probe: "+why);}
        static void Write()=>File.WriteAllText(_path,_report.ToString()+"\n");
        static void Row(string name,JObject detail=null){detail??=new JObject();detail["case"]=name;detail["outcome"]="PASS";((JArray)_report["cases"]).Add(detail);Write();}
        public static void Run(){Need(Application.isBatchMode,"owned batch only");Begin(true);}
        public static void Begin(bool exitWhenDone=false)
        {
            Need(!_running&&!EditorApplication.isPlayingOrWillChangePlaymode&&!EditorApplication.isCompiling&&!EditorApplication.isUpdating&&!BuildPipeline.isBuildingPlayer,"idle Edit mode required");
            Need(Application.platform==RuntimePlatform.WindowsEditor&&EditorUserBuildSettings.activeBuildTarget==BuildTarget.StandaloneWindows64,"explicit Win64 target required; no switch performed");
            Need(RoaWorldMapPreparedRenderCache.GlobalAccountedBytes==0&&RoaWorldMapPreparedRenderCache.GlobalNativeOperations==0&&RoaWorldMapPreparedRenderCache.GlobalRetirementJobs==0,"foreign cache ownership exists");
            _id=Guid.NewGuid().ToString("N");_folder=Path.GetFullPath("Library/Road21NativeProbe/"+_id);Directory.CreateDirectory(_folder);
            Directory.CreateDirectory("Logs/game-quality-goal");_path="Logs/game-quality-goal/road21-native-consumer-"+_id+".json";
            _active=SceneManager.GetActiveScene();_scenes=Enumerable.Range(0,SceneManager.sceneCount).Select(i=>SceneManager.GetSceneAt(i)).Select(s=>(s,s.isDirty)).ToArray();
            _selection=Selection.objects;_activeSelection=Selection.activeObject;_exit=exitWhenDone;LastSucceeded=false;_cleanup=false;Caches.Clear();BundleNames.Clear();Work.Clear();
            _report=new JObject{["status"]="RUNNING",["runId"]=_id,["cases"]=new JArray(),["geometryRebaked"]=false,["sourceMeshLoadsZero"]=false,
                ["previewCoverage"]="selected2source ancestry only; full canonical197 alias validation still required at real callback95",
                ["productionWebGLBindingUnchanged"]=true,["playerEndOfFrameOrWebGLOrMapPixelsOrOomAccepted"]=false};Write();
            _running=true;_deadline=EditorApplication.timeSinceStartup+600;EditorApplication.LockReloadAssemblies();_locked=true;
            EditorApplication.update+=Tick;AssemblyReloadEvents.beforeAssemblyReload+=Reload;EditorApplication.quitting+=Quit;EditorApplication.playModeStateChanged+=Play;
            Work.Push(Exercise());
        }
        static void Reload()=>StartCleanup("ABORTED","assembly reload requested");
        static void Quit()=>StartCleanup("ABORTED","editor shutdown requested");
        static void Play(PlayModeStateChange state){if(state==PlayModeStateChange.ExitingEditMode)StartCleanup("ABORTED","play transition requested");}
        static void Observe()
        {
            RoaWorldMapPreparedRenderCache.PumpNativeRetirementsForProbe();
            if(_consumer?.CacheForProbe!=null&&!Caches.Contains(_consumer.CacheForProbe))Caches.Add(_consumer.CacheForProbe);
            Need(RoaWorldMapPreparedRenderCache.GlobalNativeOperations<=1&&RoaWorldMapPreparedRenderCache.GlobalAccountedBytes<=RoaWorldMapPreparedRenderCache.DefaultBudgetBytes,"global native/reservation bound exceeded");
            Need(Caches.Sum(c=>c.AccountedBytes)==RoaWorldMapPreparedRenderCache.GlobalAccountedBytes,"global/accounted owners differ");
        }
        static void Tick()
        {
            EditorApplication.QueuePlayerLoopUpdate();if(_cleanup){CleanupTick();return;}
            try
            {
                Need(EditorApplication.timeSinceStartup<_deadline,"deadline exceeded");Observe();
                for(int burst=0;Work.Count!=0;burst++)
                {
                    Need(burst<256&&Work.Count<8,"unbounded fixture iterator work");var work=Work.Peek();
                    if(!work.MoveNext()){Work.Pop();(work as IDisposable)?.Dispose();continue;}
                    Observe();if(work.Current is IEnumerator child){Work.Push(child);continue;}Need(work.Current==null,"unexpected yield type");return;
                }
                StartCleanup("PASS_ROAD21_NATIVE_CONSUMER_SELECTED_SOURCE_ONLY",null);
            }
            catch(Exception e){Debug.LogException(e);StartCleanup("FAIL",e.ToString());}
        }
        static IEnumerator Drain()
        {
            double until=EditorApplication.timeSinceStartup+45;
            while(Caches.Any(c=>!c.IsDrained)||RoaWorldMapPreparedRenderCache.GlobalNativeOperations!=0||RoaWorldMapPreparedRenderCache.GlobalRetirementJobs!=0)
            {Observe();Need(EditorApplication.timeSinceStartup<until,"native callbacks did not drain");yield return null;}
        }
        static void BuildMirror()
        {
            _mirror=RoaWorldMapPreparedRenderCatalog.Clone(_inputs.Document);_mirror.Target="StandaloneWindows64";_mirror.PublicationId=_id;
            _mirror.Chunks=_mirror.Chunks.Where(c=>RoaWorldMapRoadConsumer.RoadKeys.Contains(c.Key)).ToArray();_mirror.Shared=_mirror.Shared.Where(s=>s.Key=="s_00022").ToArray();
            var builds=new List<AssetBundleBuild>();
            foreach(var shared in _mirror.Shared)builds.Add(new AssetBundleBuild{assetBundleName=shared.File,assetNames=shared.AssetNames.Select(ResolveAssetCase).ToArray()});
            foreach(var chunk in _mirror.Chunks)builds.Add(new AssetBundleBuild{assetBundleName=chunk.Bundle.File,assetNames=new[]{(string)_inputs.Parts.Single(p=>(string)p["key"]==chunk.Key)["prefabPath"]}});
            Need(!AssetBundle.GetAllLoadedAssetBundles().Any(b=>b!=null&&builds.Any(plan=>plan.assetBundleName==b.name)),"foreign native bundle uses a mirror name");
            string bundles=Path.Combine(_folder,"bundles");Directory.CreateDirectory(bundles);
            var native=RoaPreparedRenderBundleBuildPolicy.Build(bundles,builds.ToArray(),BuildTarget.StandaloneWindows64);Need(native!=null,"native bundle build failed");
            foreach(var bundle in _mirror.Shared.Concat(_mirror.Chunks.Select(c=>c.Bundle)))
            {
                string path=Path.Combine(bundles,bundle.File);bundle.Bytes=new FileInfo(path).Length;bundle.SHA256=RoaWorldMapRoadBuildPolicy.Hash(path);
                Need(BuildPipeline.GetCRCForAssetBundle(path,out uint crc),"native CRC unavailable");bundle.Crc=crc;bundle.NativeReservationBytes=bundle.Bytes;BundleNames.Add(bundle.File);
            }
            var sharedBundle=_mirror.Shared.Single();sharedBundle.NativeReservationBytes=Math.Max(_inputs.Document.Shared.Single(s=>s.Key=="s_00022").NativeReservationBytes,checked(sharedBundle.Bytes*3+262144));
            Need(native.GetAllDependencies(sharedBundle.File).Length==0,"shared material has an unknown bundle dependency");
            foreach(var chunk in _mirror.Chunks)
            {
                chunk.NativeReservationBytes=Math.Max(_inputs.Document.Chunks.Single(c=>c.Key==chunk.Key).NativeReservationBytes,checked(chunk.RawGeometryBytes*2+chunk.Bundle.Bytes+65536));
                Need(native.GetAllDependencies(chunk.Bundle.File).SequenceEqual(new[]{sharedBundle.File}),"native dependency closure differs: "+chunk.Key);
            }
            RoaWorldMapPreparedRenderCatalog.Validate(_mirror);RoaWorldMapRoadBuildPolicy.VerifyPins(_inputs);
            File.WriteAllText(Path.Combine(_folder,"native-mirror.json"),JsonUtility.ToJson(_mirror,true)+"\n");
            Row("existing21prefabs-plus1shared-native-mirror",new JObject{["chunks"]=21,["geometryRebaked"]=false,["totalReservationBytes"]=_mirror.Chunks.Sum(c=>c.NativeReservationBytes)+sharedBundle.NativeReservationBytes});
        }
        static string ResolveAssetCase(string lower)=>_inputs.Parts.Select(p=>(string)p["materialPath"]).Distinct(StringComparer.Ordinal).Single(p=>p.ToLowerInvariant()==lower);
        static string Trs(Transform t)
        {var p=t.localPosition;var q=t.localRotation;var s=t.localScale;return string.Join(",",new[]{p.x,p.y,p.z,q.x,q.y,q.z,q.w,s.x,s.y,s.z}.Select(BitConverter.SingleToInt32Bits));}
        static void MakeSelectedSourcePreview()
        {
            _preview=EditorSceneManager.NewPreviewScene();_root=new GameObject("Road21 selected authored context");SceneManager.MoveGameObjectToScene(_root,_preview);_root.transform.localScale=new Vector3(20,20,20);
            foreach(string zone in new[]{"z_10_07","z_15_10"})
            {
                var spec=_inputs.Document.Chunks.First(c=>c.ZoneId==zone&&RoaWorldMapRoadConsumer.RoadKeys.Contains(c.Key));var row=_inputs.Parts.Single(p=>(string)p["key"]==spec.Key);
                var prefab=AssetDatabase.LoadAssetAtPath<GameObject>((string)row["prefabPath"]);var peer=prefab.GetComponentInChildren<MeshRenderer>(true);
                var chain=new Stack<Transform>();for(var t=peer.transform;t!=prefab.transform;t=t.parent)chain.Push(t);var parent=_root.transform;
                while(chain.Count!=0)
                {
                    var expected=chain.Pop();var node=parent.Find(expected.name);
                    if(node==null){node=new GameObject(expected.name).transform;node.SetParent(parent,false);node.localPosition=expected.localPosition;node.localRotation=expected.localRotation;node.localScale=expected.localScale;node.gameObject.layer=expected.gameObject.layer;node.gameObject.SetActive(expected.name=="MobileDetail"?false:expected.gameObject.activeSelf);}
                    Need(Trs(node)==Trs(expected),"selected source chain mismatch");parent=node;
                }
                var mesh=AssetDatabase.LoadAllAssetsAtPath(spec.SourcePath).OfType<Mesh>().Single(m=>AssetDatabase.TryGetGUIDAndLocalFileIdentifier(m,out string guid,out long id)&&guid==spec.SourceGuid&&id.ToString(System.Globalization.CultureInfo.InvariantCulture)==spec.SourceLocalId);
                parent.gameObject.AddComponent<MeshFilter>().sharedMesh=mesh;var mr=parent.gameObject.AddComponent<MeshRenderer>();EditorUtility.CopySerialized(peer,mr);
                string materialPath=AssetDatabase.GUIDToAssetPath(RoaWorldMapRoadBuildPolicy.OriginalMaterialGuid);
                mr.sharedMaterial=AssetDatabase.LoadAllAssetsAtPath(materialPath).OfType<Material>().Single(m=>AssetDatabase.TryGetGUIDAndLocalFileIdentifier(m,out string guid,out long id)&&guid==RoaWorldMapRoadBuildPolicy.OriginalMaterialGuid&&id.ToString(System.Globalization.CultureInfo.InvariantCulture)==RoaWorldMapRoadBuildPolicy.OriginalMaterialId);
            }
            var cameraObject=new GameObject("Owned disabled map camera");SceneManager.MoveGameObjectToScene(cameraObject,_preview);_camera=cameraObject.AddComponent<Camera>();_camera.enabled=false;
            var otherObject=new GameObject("Owned disabled second camera");SceneManager.MoveGameObjectToScene(otherObject,_preview);_otherCamera=otherObject.AddComponent<Camera>();_otherCamera.enabled=false;
        }
        static IEnumerator Prepare(bool checkConcurrentCamera=false)
        {
            var work=_consumer.PrepareFor(_camera);IEnumerator second=null;bool sawPartial=false;
            try
            {
                while(work.MoveNext())
                {
                    Observe();Need(!_camera.enabled,"camera enabled during prepare");var cache=_consumer.CacheForProbe;
                    if(cache!=null&&cache.PendingCount>0)
                    {
                        Need(!_consumer.CanPresent&&cache.LiveCount==0,"incomplete group presented a partial road set");sawPartial=true;
                        if(checkConcurrentCamera&&second==null){second=_consumer.PrepareFor(_otherCamera);Need(second.MoveNext(),"second camera did not wait on pending prepare");}
                    }
                    yield return work.Current;
                }
                Need(_consumer.LastIssue==null&&_consumer.CanPresent&&sawPartial&&_consumer.CacheForProbe.LiveCount==21,"complete21 readiness failed: "+_consumer.LastIssue);
                if(checkConcurrentCamera)
                {
                    Need(second!=null,"camera wait branch was not exercised");bool refused=false;
                    try{second.MoveNext();}catch(InvalidOperationException e){refused=e.Message.Contains("another camera");}
                    Need(refused&&_consumer.CanPresent,"post-wait camera identity refusal failed");Row("different-camera-afterwait-refused");
                }
            }
            finally{(second as IDisposable)?.Dispose();(work as IDisposable)?.Dispose();}
        }
        static void FingerprintVector(BinaryWriter writer,Vector3 v)
        {writer.Write(BitConverter.SingleToInt32Bits(v.x));writer.Write(BitConverter.SingleToInt32Bits(v.y));writer.Write(BitConverter.SingleToInt32Bits(v.z));}
        static void FingerprintBounds(BinaryWriter writer,Bounds b){FingerprintVector(writer,b.center);FingerprintVector(writer,b.extents);}
        static byte[] ReadGpuBytes(GraphicsBuffer buffer,int logicalBytes,bool index)
        {
            Need(buffer!=null&&buffer.IsValid()&&logicalBytes>0&&logicalBytes<=RoaWorldMapPreparedRenderCatalog.MaximumChunkRawBytes,"invalid/bounded GPU readback");
            long capacity=checked((long)buffer.count*buffer.stride);
            // Some backends align the physical index allocation to 4 bytes. Such allocation padding is not a Mesh index record.
            Need(capacity==logicalBytes||index&&capacity==((logicalBytes+3L)&~3L),"GPU buffer capacity differs from logical source record bytes");
            var bytes=new byte[logicalBytes];buffer.GetData(bytes,0,0,bytes.Length);return bytes;
        }
        static string GpuGeometryFingerprint(string key,Mesh mesh)
        {
            Need(mesh!=null&&!mesh.isReadable&&BitConverter.IsLittleEndian&&SystemInfo.graphicsDeviceType!=GraphicsDeviceType.Null,"actual non-readable graphics Mesh required");
            Need(_consumer.CacheForProbe.InFlight==0&&_consumer.CacheForProbe.RetiringCount==0&&RoaWorldMapPreparedRenderCache.GlobalNativeOperations==0,"native ownership changed before GPU readback");
            var identity=mesh.GetEntityId();long rawBytes=0;var capacities=new JArray();
            using var sha=SHA256.Create();using var stream=new CryptoStream(Stream.Null,sha,CryptoStreamMode.Write);
            using(var writer=new BinaryWriter(stream,System.Text.Encoding.UTF8,true))
            {
                // Identical roa.exactMapRenderMesh.v1 header/field ordering; only raw byte acquisition differs from the existing producer13 helper.
                writer.Write("roa.exactMapRenderMesh.v1");writer.Write(mesh.name);writer.Write(mesh.vertexCount);writer.Write((int)mesh.indexFormat);
                FingerprintBounds(writer,mesh.bounds);var attributes=mesh.GetVertexAttributes();writer.Write(attributes.Length);
                foreach(var attribute in attributes)
                {writer.Write((int)attribute.attribute);writer.Write((int)attribute.format);writer.Write(attribute.dimension);writer.Write(attribute.stream);writer.Write(mesh.GetVertexAttributeOffset(attribute.attribute));}
                writer.Write(mesh.vertexBufferCount);writer.Write(mesh.subMeshCount);
                for(int i=0;i<mesh.subMeshCount;i++)
                {var sub=mesh.GetSubMesh(i);writer.Write(sub.indexStart);writer.Write(sub.indexCount);writer.Write((int)sub.topology);writer.Write(sub.baseVertex);writer.Write(sub.firstVertex);writer.Write(sub.vertexCount);FingerprintBounds(writer,sub.bounds);}
                var bindposes=mesh.bindposes;writer.Write(bindposes.Length);foreach(var matrix in bindposes)for(int i=0;i<16;i++)writer.Write(BitConverter.SingleToInt32Bits(matrix[i]));
                writer.Write(mesh.blendShapeCount);for(int shape=0;shape<mesh.blendShapeCount;shape++)
                {writer.Write(mesh.GetBlendShapeName(shape));int frames=mesh.GetBlendShapeFrameCount(shape);writer.Write(frames);for(int frame=0;frame<frames;frame++)writer.Write(BitConverter.SingleToInt32Bits(mesh.GetBlendShapeFrameWeight(shape,frame)));}
                for(int i=0;i<mesh.vertexBufferCount;i++)
                {
                    int stride=mesh.GetVertexBufferStride(i),length=checked(mesh.vertexCount*stride);writer.Write(stride);
                    using(var buffer=mesh.GetVertexBuffer(i))
                    {Need(buffer!=null,"native vertex buffer missing");var bytes=ReadGpuBytes(buffer,length,false);writer.Write(bytes.Length);writer.Write(bytes);rawBytes=checked(rawBytes+bytes.Length);capacities.Add(new JObject{["stream"]=i,["logicalBytes"]=length,["allocationBytes"]=(long)buffer.count*buffer.stride});}
                }
                // These pinned Near parts own exactly one compact index range; no unused source indices are discarded.
                Need(mesh.subMeshCount==1&&mesh.GetSubMesh(0).indexStart==0,"unsupported unowned index ranges in road Near part");
                int width=mesh.indexFormat==IndexFormat.UInt16?2:4,indexLength=checked((int)mesh.GetIndexCount(0)*width);
                using(var buffer=mesh.GetIndexBuffer())
                {Need(buffer!=null,"native index buffer missing");var bytes=ReadGpuBytes(buffer,indexLength,true);writer.Write(bytes.Length);writer.Write(bytes);rawBytes=checked(rawBytes+bytes.Length);capacities.Add(new JObject{["stream"]="indices",["logicalBytes"]=indexLength,["allocationBytes"]=(long)buffer.count*buffer.stride});}
                writer.Flush();
            }
            stream.FlushFinalBlock();string hash=BitConverter.ToString(sha.Hash).Replace("-","").ToLowerInvariant();
            Need(mesh!=null&&mesh.GetEntityId()==identity&&!mesh.isReadable&&_consumer.CacheForProbe.InFlight==0&&_consumer.CacheForProbe.RetiringCount==0
                &&RoaWorldMapPreparedRenderCache.GlobalNativeOperations==0&&rawBytes==_mirror.Chunks.Single(c=>c.Key==key).RawGeometryBytes,"GPU readback changed Mesh ownership/readability/raw count");
            var witnesses=_report["gpuReadbacks"] as JArray;if(witnesses==null){witnesses=new JArray();_report["gpuReadbacks"]=witnesses;}
            witnesses.Add(new JObject{["key"]=key,["meshIdentity"]=identity.ToString(),["rawBytes"]=rawBytes,["fingerprint"]=hash,["buffersDisposedSynchronously"]=true,["buffers"]=capacities});Write();return hash;
        }
        static void AssertInstances()
        {
            foreach(var row in _inputs.Parts)
            {
                string key=(string)row["key"];Need(_consumer.CacheForProbe.TryGetInstance(key,out var instance),"missing live instance: "+key);
                var prefab=AssetDatabase.LoadAssetAtPath<GameObject>((string)row["prefabPath"]);var expected=prefab.GetComponentsInChildren<Transform>(true);var actual=instance.GetComponentsInChildren<Transform>(true);
                Need(expected.Length==actual.Length&&actual.All(t=>t.gameObject.layer==RoaWorldMap3D.MapLayer),"native hierarchy/layer differs");
                for(int i=0;i<actual.Length;i++)Need(Trs(actual[i])==Trs(expected[i])&&actual[i].gameObject.activeSelf==expected[i].gameObject.activeSelf,"native local TRS/activation differs: "+key);
                var sourceMesh=prefab.GetComponentInChildren<MeshFilter>(true).sharedMesh;var nativeMesh=instance.GetComponentInChildren<MeshFilter>(true).sharedMesh;
                Need(!nativeMesh.isReadable&&GpuGeometryFingerprint(key,nativeMesh)==RoaWorldMapWebGlSceneBudget.ExactGeometryFingerprint(sourceMesh),"native raw geometry/bounds changed: "+key);
                var a=instance.GetComponentInChildren<MeshRenderer>(true);var b=prefab.GetComponentInChildren<MeshRenderer>(true);
                Need(RoaWorldMapRoadBuildPolicy.RendererState(a)==RoaWorldMapRoadBuildPolicy.RendererState(b)&&a.sharedMaterial.name==b.sharedMaterial.name
                    &&a.sharedMaterial.shader.name==b.sharedMaterial.shader.name&&a.sharedMaterial.shaderKeywords.OrderBy(k=>k).SequenceEqual(b.sharedMaterial.shaderKeywords.OrderBy(k=>k)),"native renderer/material context differs: "+key);
            }
        }
        static IEnumerator Exercise()
        {
            _inputs=RoaWorldMapRoadBuildPolicy.ReadInputs(true);BuildMirror();MakeSelectedSourcePreview();
            var originalFilters=_root.GetComponentsInChildren<MeshFilter>(true);Mesh original=originalFilters[0].sharedMesh;
            var alias=new GameObject("Owned serialized alias refusal");alias.transform.SetParent(_root.transform,false);alias.AddComponent<SkinnedMeshRenderer>().sharedMesh=original;
            Mesh[] exactReferencesBefore=originalFilters.Select(f=>f.sharedMesh).ToArray();string aliasGuardMessage=null;
            bool refused=false;try{RoaWorldMapRoadBuildPolicy.ApplyForOwnedPreview(_preview,_root.transform,_inputs);}catch(UnityEditor.Build.BuildFailedException e){aliasGuardMessage=e.Message;refused=e.Message.Contains("another serialized");}
            bool exact2ReferencesIntact=originalFilters.Length==2&&originalFilters.Select((f,i)=>f!=null&&f.sharedMesh==exactReferencesBefore[i]).All(ok=>ok);
            bool consumerAbsent=_root.GetComponent<RoaWorldMapRoadConsumer>()==null;
            _report["aliasRefusalDiagnostic"]=new JObject{["caughtBuildFailedException"]=aliasGuardMessage,["expectedAliasGuardMatched"]=refused,
                ["sourceFilterCount"]=originalFilters.Length,["exact2OriginalMeshReferencesIntact"]=exact2ReferencesIntact,["consumerAbsent"]=consumerAbsent};Write();
            Need(refused&&exact2ReferencesIntact&&consumerAbsent,"alias refusal did not reach expected guard or mutated source; inspect aliasRefusalDiagnostic");Object.DestroyImmediate(alias);Row("serialized-alias-refused-beforestrip");
            var stripped=RoaWorldMapRoadBuildPolicy.ApplyForOwnedPreview(_preview,_root.transform,_inputs);_consumer=stripped.Consumer;_report["strip"]=stripped.Receipt;
            Need(originalFilters.All(f=>f.sharedMesh==null&&!f.GetComponent<MeshRenderer>().enabled),"2source refs were not removed");
            _consumer.ConfigureNativeMirrorForProbe(_mirror,Path.Combine(_folder,"bundles"));Row("exact2-source-preview-strip-and-marker");
            yield return Prepare(true);AssertInstances();Row("all21-inactive-stage-then-sameframe-commit");
            _camera.enabled=true;refused=false;try{_consumer.StopForClose();}catch(InvalidOperationException e){refused=e.Message.Contains("disable map camera");}
            Need(refused&&_consumer.CanPresent,"visible camera retirement guard failed");_camera.enabled=false;_consumer.StopForClose();yield return Drain();Row("cameraoff-before-close-realnative-drain");
            var oldCache=_consumer.CacheForProbe;yield return Prepare();Need(_consumer.CacheForProbe!=oldCache&&oldCache.IsDrained,"reopen reused undrained cache");AssertInstances();Row("reopen-freshcache-exact21-afterdrain");
            _consumer.StopForClose();yield return Drain();var interrupted=_consumer.PrepareFor(_camera);Need(interrupted.MoveNext(),"cancellation did not begin");Observe();(interrupted as IDisposable)?.Dispose();yield return Drain();
            Need(!_consumer.CanPresent&&_consumer.LastIssue!=null,"interrupted iterator did not release group");Row("interruptedprepare-cancels-and-drains");
            var unsafePrepare=_consumer.PrepareFor(_camera);Need(unsafePrepare.MoveNext(),"camera failure did not begin");Observe();_camera.enabled=true;
            while(unsafePrepare.MoveNext())yield return unsafePrepare.Current;(unsafePrepare as IDisposable)?.Dispose();yield return Drain();Need(!_camera.enabled&&!_consumer.CanPresent&&_consumer.LastIssue!=null,"premature camera enable did not fail closed");Row("premature-camera-enablement-failsclosed");
            originalFilters[0].sharedMesh=original;var invalid=_consumer.PrepareFor(_camera);while(invalid.MoveNext())yield return invalid.Current;(invalid as IDisposable)?.Dispose();
            Need(_consumer.LastIssue!=null&&_consumer.LastIssue.Contains("reattached"),"reattached original Mesh was accepted");originalFilters[0].sharedMesh=null;yield return Drain();Row("reattached-original-refused");
        }
        static void StartCleanup(string outcome,string error)
        {
            if(!_running||_cleanup)return;_cleanup=true;_outcome=outcome;if(error!=null)_report["error"]=error;
            if(_camera!=null)_camera.enabled=false;while(Work.Count!=0){try{(Work.Pop() as IDisposable)?.Dispose();}catch(Exception e){_report["iteratorCleanupError"]=e.ToString();_outcome="FAIL";}}
            if(_consumer!=null){try{_consumer.StopForClose();}catch(Exception e){_report["consumerCleanupError"]=e.ToString();_outcome="FAIL";}}
            foreach(var cache in Caches)cache.Dispose();_cleanupDeadline=EditorApplication.timeSinceStartup+45;Write();
        }
        static void CleanupTick()
        {
            try
            {
                Observe();if(Caches.Any(c=>!c.IsDrained)||RoaWorldMapPreparedRenderCache.GlobalRetirementJobs!=0){Need(EditorApplication.timeSinceStartup<_cleanupDeadline,"cleanup callback drain timed out");return;}
                Need(!AssetBundle.GetAllLoadedAssetBundles().Any(b=>b!=null&&BundleNames.Contains(b.name)),"owned native bundle remains loaded");
                if(_preview.IsValid())EditorSceneManager.ClosePreviewScene(_preview);
                if(_inputs!=null)RoaWorldMapRoadBuildPolicy.VerifyPins(_inputs);Selection.objects=_selection;Selection.activeObject=_activeSelection;
                bool scenes=SceneManager.GetActiveScene()==_active&&SceneManager.sceneCount==_scenes.Length&&_scenes.All(s=>s.scene.IsValid()&&s.scene.isLoaded&&s.scene.isDirty==s.dirty);
                Need(scenes&&RoaWorldMapPreparedRenderCache.GlobalAccountedBytes==0&&RoaWorldMapPreparedRenderCache.GlobalNativeOperations==0,"scene/native boundary not restored");
                _report["cleanup"]=new JObject{["state"]="PASS",["allNativeOwnersDrained"]=true,["globalAccountedBytes"]=0,["globalNativeOperations"]=0,["globalRetirementJobs"]=0,
                    ["originalFilesAndImportsUnchanged"]=_inputs!=null,["userScenesAndSelectionRestored"]=scenes,["ownedPreviewClosed"]=true,["ownedLibraryBundlesRetainedForInspection"]=true};
                if(_inputs!=null)_report["pins"]=JObject.FromObject(_inputs.Pins);Finish();
            }
            catch(Exception e){_outcome="FAIL";_report["cleanupError"]=e.ToString();Finish();}
        }
        static void Finish()
        {
            _report["status"]=_outcome;_report["finishedUtc"]=DateTime.UtcNow.ToString("o");Write();LastSucceeded=_outcome=="PASS_ROAD21_NATIVE_CONSUMER_SELECTED_SOURCE_ONLY";
            _running=false;EditorApplication.update-=Tick;AssemblyReloadEvents.beforeAssemblyReload-=Reload;EditorApplication.quitting-=Quit;EditorApplication.playModeStateChanged-=Play;
            if(_locked){_locked=false;EditorApplication.UnlockReloadAssemblies();}if(_exit&&Application.isBatchMode)EditorApplication.Exit(LastSucceeded?0:1);
        }
    }
}
#endif
