#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Kromka;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using RealmOfAshes.Game;
using Unity.Collections;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;
namespace RealmOfAshes.EditorTools
{
    /// <summary>One serialized real Mesh-free owner and one complete canonical policy pass. No player acceptance.</summary>
    public static class RoaWorldMapPackedHeightMetadataProbe
    {
        const string Key="Roa.PackedHeightMetadataProbe", Receipt="Assets/Art/Kromka/PackedMapHeights/publication.json";
        const string Success="PASS_METADATA32_CANONICAL_AND_ONE_NATIVE_SERIALIZED_OWNER_ONLY";
        const string ConsumerSuccess="PASS_METADATA32_CONSUMER_IDENTITIES_ONLY";
        const string CombinedSuccess="PASS_METADATA32_CONSUMERS_AND_ONE_NATIVE_SERIALIZED_OWNER_ONLY";
        static readonly Stack<IEnumerator> Work=new Stack<IEnumerator>();
        static readonly Dictionary<string,string> Files=new Dictionary<string,string>(StringComparer.Ordinal), Dependencies=new Dictionary<string,string>(StringComparer.Ordinal);
        static readonly List<TextAsset> LoadedAssets=new List<TextAsset>();
        static readonly List<Expected> Samples=new List<Expected>();
        static JObject _report;
        static string _id,_library,_assetFolder,_prefab,_previousRoot,_ownerName,_selectedPairName;
        static bool _locked,_cleaning,_ownsCaches,_consumerOnly,_combined,_noSampledRaiseFallback;
        static double _deadline,_cleanupDeadline;
        static int _leaseBaseline,_borrowedBaseline,_preflightCount;
        static long _nativeFallbackBaseline;
        static Scene _preview,_active;
        static (Scene scene,bool loaded,bool dirty)[] _scenes;
        static Object[] _selection; static Object _activeSelection;
        static string[] _bundlesBefore,_contexts,_payloadPaths;
        static IDisposable _npcScope;
        static RoaWorldMapWebGlSceneBudget.RewriteResult _rewrite;
        static RoaWorldMapHeightCatalog.Document _original;
        static RoaWorldMapPackedHeightCatalog.Document _published,_native;
        static RoaWorldMapSectorAppearance _owner;
        static Mesh _sourceGround; static Mesh[] _sourceCovers;
        static Vector2 _minimum,_maximum,_inside; static Vector3 _position,_scale; static Quaternion _rotation;
        public static bool IsRunning {get;private set;}
        public static bool LastSucceeded {get;private set;}
        public static string CurrentReportPath {get;private set;}
        sealed class Expected {public Vector2 Point;public bool Found;public int Height;public bool[] SourceFound;public int[] SourceHeights;}
        static void Need(bool valid,string reason){if(!valid)throw new InvalidOperationException("Packed metadata fixture: "+reason);}
        static int Bits(float x)=>BitConverter.SingleToInt32Bits(x);
        static string SHA(string path){using var h=SHA256.Create();using var f=File.OpenRead(path);return BitConverter.ToString(h.ComputeHash(f)).Replace("-","").ToLowerInvariant();}
        static string SHA(NativeArray<byte> data)
        {
            using var h=SHA256.Create();var scratch=new byte[65536];
            for(int at=0;at<data.Length;){int n=Math.Min(scratch.Length,data.Length-at);NativeArray<byte>.Copy(data,at,scratch,0,n);h.TransformBlock(scratch,0,n,scratch,0);at+=n;}
            h.TransformFinalBlock(Array.Empty<byte>(),0,0);return BitConverter.ToString(h.Hash).Replace("-","").ToLowerInvariant();
        }
        static void Preserve(string path)
        {
            if(string.IsNullOrEmpty(path)||!File.Exists(path)||Files.ContainsKey(path))return;
            Files.Add(path,SHA(path));if(File.Exists(path+".meta"))Files.Add(path+".meta",SHA(path+".meta"));
            if(path.StartsWith("Assets/",StringComparison.Ordinal))Dependencies[path]=AssetDatabase.GetAssetDependencyHash(path).ToString();
        }
        static string[] Bundles()=>AssetBundle.GetAllLoadedAssetBundles().Where(b=>b!=null).Select(b=>b.GetEntityId().ToString()).OrderBy(x=>x,StringComparer.Ordinal).ToArray();
        static JObject State()=>new JObject{["entries"]=RoaWorldMapPackedHeightCache.Count,["accountedBytes"]=RoaWorldMapPackedHeightCache.AccountedBytes,
            ["retiringBytes"]=RoaWorldMapPackedHeightCache.RetiringBytes,["loads"]=RoaWorldMapPackedHeightCache.PendingLoads,["unloads"]=RoaWorldMapPackedHeightCache.PendingUnloads,
            ["residentOwners"]=RoaWorldMapPackedHeightCache.ResidentOwnerCount,["readers"]=RoaWorldMapPackedHeightIndex.LiveReaders,
            ["geometryLeases"]=RoaWorldMapMeshHeightIndex.LiveGeometryLeases,["borrowedLeases"]=RoaBorrowedSurfaceHeight.LiveGeometryLeases,
            ["legacyReaders"]=RoaWorldMapHeightCache.Count,["budget"]=RoaWorldMapPackedHeightCache.ActiveBudgetBytes,["maxEntries"]=RoaWorldMapPackedHeightCache.ActiveMaximumEntries};
        static bool Drained=>RoaWorldMapPackedHeightCache.Count==0&&RoaWorldMapPackedHeightCache.AccountedBytes==0&&RoaWorldMapPackedHeightCache.PendingLoads==0&&RoaWorldMapPackedHeightCache.PendingUnloads==0&&RoaWorldMapPackedHeightIndex.LiveReaders==0;
        static void Write()=>File.WriteAllText(CurrentReportPath,_report.ToString()+"\n");
        static void Row(string name,JObject value=null){value??=new JObject();value["case"]=name;value["outcome"]="PASS";value["state"]=State();((JArray)_report["cases"]).Add(value);Write();}
        static void Reject(Action action,string label,string requiredMessage=null)
        {
            string message=null;try{action();}catch(InvalidOperationException e){message=e.Message;}
            Need(message!=null&&(requiredMessage==null||message.Contains(requiredMessage)),"negative guard not reached: "+label);
            Row(label,new JObject{["refusal"]=message,["insideMapQueryUsedUnlessCaptureOrSwitch"]=true});
        }
        public static void Begin(string expectedCatalogSHA256,string expectedReceiptSHA256) => BeginInternal(expectedCatalogSHA256,expectedReceiptSHA256,false,false);
        /// <summary>One canonical preflight and identity-only consumer checks. Does not repeat native IO or serialization.</summary>
        public static void BeginConsumers(string expectedCatalogSHA256,string expectedReceiptSHA256) => BeginInternal(expectedCatalogSHA256,expectedReceiptSHA256,true,false);
        public static void BeginConsumersAndNativePair(string expectedCatalogSHA256,string expectedReceiptSHA256) => BeginInternal(expectedCatalogSHA256,expectedReceiptSHA256,true,true);
        static void BeginInternal(string expectedCatalogSHA256,string expectedReceiptSHA256,bool consumerOnly,bool combined)
        {
            Need(!IsRunning&&!SessionState.GetBool(Key,false)&&!EditorApplication.isPlayingOrWillChangePlaymode&&!EditorApplication.isCompiling&&!EditorApplication.isUpdating&&!BuildPipeline.isBuildingPlayer&&!AssetDatabase.IsAssetImportWorkerProcess(),"idle primary Edit mode required");
            Need(EditorUserBuildSettings.activeBuildTarget==BuildTarget.StandaloneWindows64&&RoaWorldMapPackedHeightCatalog.RuntimeTarget=="StandaloneWindows64","owned Win64 Editor required");
            Need(RoaWorldMapHeightCache.Count==0&&Drained&&RoaWorldMapPackedHeightCache.ResidentOwnerCount==0&&!RoaWorldMapPackedHeightCache.IsResidentRetirementPending&&RoaWorldMapPackedHeightCache.ActiveBudgetBytes==RoaWorldMapPackedHeightCache.BudgetBytes&&RoaWorldMapMeshHeightIndex.LiveGeometryLeases==0&&RoaBorrowedSurfaceHeight.LiveGeometryLeases==0,"foreign height ownership must be empty");
            foreach(Type type in typeof(RoaWorldMapPackedHeightMetadataProbe).Assembly.GetTypes())if(type!=typeof(RoaWorldMapPackedHeightMetadataProbe)&&type.Namespace=="RealmOfAshes.EditorTools")
                foreach(var f in type.GetFields(System.Reflection.BindingFlags.Static|System.Reflection.BindingFlags.Public|System.Reflection.BindingFlags.NonPublic))if(f.IsLiteral&&f.FieldType==typeof(string)&&f.Name.EndsWith("Key",StringComparison.Ordinal))
                {string key=f.GetRawConstantValue() as string;Need(string.IsNullOrEmpty(key)||!SessionState.GetBool(key,false),"another Editor probe active: "+type.Name);}
            Need(expectedCatalogSHA256?.Length==64&&expectedReceiptSHA256?.Length==64,"explicit current publication SHA required");
            _id=Guid.NewGuid().ToString("N");_library=Path.GetFullPath("Library/PackedMetadataProbe_"+_id);_assetFolder="Assets/__RoaPackedMetadataProbe_"+_id;_prefab=_assetFolder+"/owner.prefab";
            string dir="Logs/game-quality-goal/packed-height-metadata-proof/"+_id;Directory.CreateDirectory(dir);CurrentReportPath=dir+"/report.json";
            _consumerOnly=consumerOnly;_combined=combined;
            _report=new JObject{["status"]="RUNNING",["runId"]=_id,["startedUtc"]=DateTime.UtcNow.ToString("o"),["cases"]=new JArray(),
                ["scope"]=combined?"Canonical214 policy and32 consumer identities plus one selected real native serialized pair":consumerOnly?"Canonical214 policy and exact32 metadata consumer identities; no native IO or serialization rerun":"Full canonical WebGL policy plus exactly one real ground+cover owner serialized and reloaded with owned Win64 V2 IO",
                ["consumerOnly"]=consumerOnly&&!combined,["combinedConsumersAndNativePair"]=combined,["nativeIORequested"]=!consumerOnly||combined,["serializationRequested"]=!consumerOnly||combined,
                ["canonicalSourceMeshesLoaded"]=true,["sourceMeshLoadsZeroClaimed"]=false,["completeGeometryPreflightRuns"]=0,["productionCaptureWebGlOnly"]=true,
                ["nativeTargetBypassInPlayer"]=false,["productionPublicationWrites"]=0,["canonicalSceneSaves"]=0,["terrainPaintRuns"]=0,
                ["browserAccepted"]=false,["fpsAccepted"]=false,["wholeMapOOMResolved"]=false,["all214MeshRefsRemoved"]=false,["actualQuitCanaryProof"]=false};
            Files.Clear();Dependencies.Clear();LoadedAssets.Clear();Samples.Clear();Work.Clear();_cleaning=false;_ownsCaches=true;_preflightCount=0;
            _sourceGround=null;_sourceCovers=null;_owner=null;_rewrite=null;_preview=default;_native=null;_selectedPairName=null;_noSampledRaiseFallback=false;
            _leaseBaseline=RoaWorldMapMeshHeightIndex.LiveGeometryLeases;_borrowedBaseline=RoaBorrowedSurfaceHeight.LiveGeometryLeases;
            _active=SceneManager.GetActiveScene();_scenes=Enumerable.Range(0,SceneManager.sceneCount).Select(SceneManager.GetSceneAt).Select(s=>(s,s.isLoaded,s.isDirty)).ToArray();
            _selection=Selection.objects;_activeSelection=Selection.activeObject;_bundlesBefore=Bundles();_previousRoot=RoaWorldMapPackedHeightCache.BundleRootForProbe;
            _npcScope=KromkaNpcPreview.SuspendForAudit();IsRunning=true;LastSucceeded=false;SessionState.SetBool(Key,true);EditorApplication.LockReloadAssemblies();_locked=true;_deadline=EditorApplication.timeSinceStartup+900;
            Work.Push(consumerOnly?ExerciseConsumers(expectedCatalogSHA256,expectedReceiptSHA256):Exercise(expectedCatalogSHA256,expectedReceiptSHA256));Write();EditorApplication.update+=Tick;EditorApplication.quitting+=Quit;AssemblyReloadEvents.beforeAssemblyReload+=Reload;EditorApplication.playModeStateChanged+=Play;
        }
        static void Quit()=>Cleanup("ABORTED","Editor quit before explicit completion");
        static void Reload()=>Cleanup("ABORTED","assembly reload requested");
        static void Play(PlayModeStateChange s){if(s==PlayModeStateChange.ExitingEditMode)Cleanup("ABORTED","Play requested");}
        static void Tick()
        {
            if(_cleaning){CleanupTick();return;}
            try
            {
                Need(EditorApplication.timeSinceStartup<_deadline,"900s fixture deadline");int burst=0;
                while(Work.Count>0){Need(++burst<10000,"unbounded work");var e=Work.Peek();if(!e.MoveNext()){Work.Pop();(e as IDisposable)?.Dispose();continue;}if(e.Current is IEnumerator child){Work.Push(child);Need(Work.Count<16,"recursive work");continue;}Need(e.Current==null,"unsupported wait");return;}
                Cleanup(_combined?CombinedSuccess:_consumerOnly?ConsumerSuccess:Success);
            }catch(Exception e){Cleanup("FAIL",e.ToString());Debug.LogException(e);}
        }
        static IEnumerator Drain(){double deadline=EditorApplication.timeSinceStartup+30;while(!Drained){Need(EditorApplication.timeSinceStartup<deadline,"owned native IO did not drain");yield return null;}}
        static void ClosePreview()
        {
            if(_preview.IsValid()){EditorSceneManager.ClosePreviewScene(_preview);_preview=default;}_rewrite?.Dispose();_rewrite=null;_owner=null;
            // Empty at admission; readers introduced while our isolated previews are open belong to this fixture.
            RoaWorldMapHeightCache.Clear();
        }
        static T Copy<T>(T value)=>JsonUtility.FromJson<T>(JsonUtility.ToJson(value));
        static Vector2 Inside=>_inside;
        static void InspectMeshFree(RoaWorldMapSectorAppearance owner)
        {
            Need(owner!=null&&owner.PackedMetadata!=null&&owner.MobileGround==null&&owner.DesktopGround==null&&(owner.SurfaceCovers==null||owner.SurfaceCovers.All(m=>m==null))&&!owner.HasCapturedMeshReferencesForProbe,"Mesh captured/retained in owner");
            for(int i=0;i<3;i++)Need(Bits(owner.transform.localPosition[i])==Bits(_position[i])&&Bits(owner.transform.localScale[i])==Bits(_scale[i]),"serialized authored local position/scale bits changed");
            for(int i=0;i<4;i++)Need(Bits(owner.transform.localRotation[i])==Bits(_rotation[i]),"serialized authored local rotation bits changed");
            using var so=new SerializedObject(owner);var p=so.GetIterator();while(p.Next(true))Need(p.propertyType!=SerializedPropertyType.ObjectReference||!(p.objectReferenceValue is Mesh),"serialized Mesh ref in reloaded component");
        }
        static void SetMetadataString(string relative,string value)
        {
            using var so=new SerializedObject(_owner);var p=so.FindProperty("PackedMetadata."+relative);Need(p!=null&&p.propertyType==SerializedPropertyType.String,"serialized managed reference property absent: "+relative);p.stringValue=value;so.ApplyModifiedPropertiesWithoutUndo();
        }
        static IEnumerator Exercise(string catalogSHA,string receiptSHA)
        {
            string catalog=RoaWorldMapPackedHeightCatalog.CatalogAssetPath;
            Preserve(catalog);Preserve(Receipt);Preserve(RoaWorldMapHeightCatalog.CatalogAssetPath);Preserve(KromkaLocationSceneCatalog.WorldMapScenePath);
            foreach(string path in Directory.GetFiles("ProjectSettings"))Preserve(path.Replace('\\','/'));
            Need(Files[catalog]==catalogSHA&&Files[Receipt]==receiptSHA,"publication changed before preflight");
            _original=RoaWorldMapHeightCatalog.Parse(File.ReadAllText(RoaWorldMapHeightCatalog.CatalogAssetPath));
            _published=RoaWorldMapPackedHeightCatalog.Parse(File.ReadAllText(catalog));Need(_published.Target=="WebGL"&&_published.Entries.Length==214,"full current WebGL publication required");
            var receipt=JObject.Parse(File.ReadAllText(Receipt));var outputs=((JArray)receipt["outputs"]).OfType<JObject>().ToDictionary(o=>(string)o["bundle"],StringComparer.Ordinal);
            _preview=EditorSceneManager.OpenPreviewScene(KromkaLocationSceneCatalog.WorldMapScenePath);
            var before=RoaWorldMapWebGlSceneBudget.DirectMeshReferences(_preview);
            foreach(var reference in before)Preserve(AssetDatabase.GetAssetPath(reference.Mesh));
            foreach(var renderer in _preview.GetRootGameObjects().SelectMany(root=>root.GetComponentsInChildren<Renderer>(true)))
                foreach(var material in renderer.sharedMaterials)if(material!=null)Preserve(AssetDatabase.GetAssetPath(material));
            Need(RoaWorldMapWebGlSceneBudget.ApplyBuildPolicyForProbe(_preview,BuildTarget.StandaloneWindows64)==null,"native production scene was changed");
            Need(RoaWorldMapWebGlSceneBudget.DirectMeshReferences(_preview).Select(x=>(x.Owner,x.Property,x.Mesh)).SequenceEqual(before.Select(x=>(x.Owner,x.Property,x.Mesh))),"non-WebGL refs changed");
            _preflightCount++;_report["completeGeometryPreflightRuns"]=_preflightCount;
            _rewrite=RoaWorldMapWebGlSceneBudget.ApplyBuildPolicyForProbe(_preview,BuildTarget.WebGL);
            Need(_rewrite!=null&&_rewrite.PackedBindings==214&&_rewrite.Surfaces==198&&_rewrite.Metadata!=null,"complete policy metadata proof absent");
            var stripped=_rewrite.Metadata;
            Need(stripped.Owners.Count==16&&stripped.RemovedReferences==32&&stripped.RemovedUniqueMeshes==32&&stripped.RemovedRawVertexIndexBytes==12220428,"current height-only source boundary changed; review actual counts");
            _report["canonicalPolicy"]=_rewrite.Describe();

            yield return NativePairContinuation(stripped,outputs,before.Length);
        }
        static IEnumerator NativePairContinuation(RoaWorldMapWebGlSceneBudget.MetadataStripResult stripped,Dictionary<string,JObject> outputs,int referenceCount)
        {
            var chosen=_selectedPairName==null?SelectNativePair(stripped.Owners,outputs):stripped.Owners.Single(o=>o.name==_selectedPairName);
            _ownerName=chosen.name;_minimum=chosen.MapMin;_maximum=chosen.MapMax;_position=chosen.transform.localPosition;_rotation=chosen.transform.localRotation;_scale=chosen.transform.localScale;
            string Context(string role)=>RoaWorldMapHeightCatalog.SectorContext(chosen.name,chosen.MapMin,chosen.MapMax,role);
            _sourceGround=stripped.Sources[Context(RoaWorldMapHeightCatalog.MobileRole)];_sourceCovers=new Mesh[chosen.SurfaceCovers?.Length??0];
            for(int i=0;i<_sourceCovers.Length;i++)if(stripped.Sources.TryGetValue(Context(RoaWorldMapHeightCatalog.CoverRole(i)),out var mesh))_sourceCovers[i]=mesh;
            Need(_sourceCovers.Count(m=>m!=null)==1,"pinned actual fixture expects exactly one real cover");
            _contexts=chosen.PackedMetadata.CapturedContexts();Need(_contexts.Length==2,"one actual ground+cover required");
            var entries=_published.Entries.ToDictionary(e=>e.Context,StringComparer.Ordinal);
            _payloadPaths=_contexts.Select(context=>(string)outputs[entries[context].BundleFile]["asset"]).ToArray();
            for(int i=0;i<_payloadPaths.Length;i++)
            {
                Need(_payloadPaths[i].ToLowerInvariant()==entries[_contexts[i]].AssetName,"actual payload identity differs");
                Preserve(_payloadPaths[i]);Need(Files[_payloadPaths[i]]==(string)outputs[entries[_contexts[i]].BundleFile]["assetSHA256"],"actual selected payload SHA differs");
            }
            Row("one full214 preflight and exact32 height-only reference removal",new JObject{["owners"]=16,["meshes"]=32,["rawVertexIndexBytes"]=12220428,
                ["renderRefsTrsMaterialsVerifiedByProductionPolicy"]=true,["allSourceMeshReferencesBefore"]=referenceCount,["selectedOwner"]=_ownerName});
            stripped=null;chosen=null;
            ClosePreview();Need(RoaWorldMapMeshHeightIndex.LiveGeometryLeases==_leaseBaseline,"canonical preview lease survived");yield return null;
            Directory.CreateDirectory(_library);
            var builds=_payloadPaths.Select((path,i)=>new AssetBundleBuild{assetBundleName="meta_"+_id+"_"+i+".bundle",assetNames=new[]{path}}).ToArray();
            var manifest=BuildPipeline.BuildAssetBundles(_library,builds,BuildAssetBundleOptions.ChunkBasedCompression|BuildAssetBundleOptions.StrictMode,BuildTarget.StandaloneWindows64);
            Need(manifest!=null,"owned selected native bundle build failed");
            try
            {
                _native=new RoaWorldMapPackedHeightCatalog.Document{Target="StandaloneWindows64",SourceSceneFingerprint=_published.SourceSceneFingerprint,
                    HeightCatalogSHA256=_published.HeightCatalogSHA256,ProducerFingerprint=_published.ProducerFingerprint,Entries=_contexts.Select(context=>Copy(entries[context])).ToArray()};
                for(int i=0;i<_native.Entries.Length;i++)
                {
                    Need(manifest.GetAllDependencies(builds[i].assetBundleName).Length==0,"native metadata bundle acquired dependencies");
                    Need(BuildPipeline.GetCRCForAssetBundle(_library+"/"+builds[i].assetBundleName,out uint crc),"owned native manifest CRC absent");
                    _native.Entries[i].BundleFile=builds[i].assetBundleName;_native.Entries[i].Crc=crc;
                }
            }
            finally{Object.DestroyImmediate(manifest);}
            RoaWorldMapPackedHeightCatalog.Validate(_native);BuildExpectedSamples();
            _preview=EditorSceneManager.OpenPreviewScene(KromkaLocationSceneCatalog.WorldMapScenePath);
            foreach(var root in _preview.GetRootGameObjects())Object.DestroyImmediate(root);RoaWorldMapHeightCache.Clear();
            var host=new GameObject(_ownerName);host.SetActive(false);SceneManager.MoveGameObjectToScene(host,_preview);
            host.transform.localPosition=_position;host.transform.localRotation=_rotation;host.transform.localScale=_scale;
            _owner=host.AddComponent<RoaWorldMapSectorAppearance>();_owner.enabled=false;_owner.MapMin=_minimum;_owner.MapMax=_maximum;
            _owner.PackedHeights=true;_owner.MobileGround=_sourceGround;_owner.SurfaceCovers=_sourceCovers;
            var originals=_original.Entries.ToDictionary(e=>e.Context,StringComparer.Ordinal);var natives=_native.Entries.ToDictionary(e=>e.Context,StringComparer.Ordinal);
            Reject(()=>RoaWorldMapPackedHeightMetadataBinding.CaptureForBuild(_owner,_original,_native,originals,natives),"production capture rejects native target","production capture is WebGL-only");
            _owner.PackedMetadata=RoaWorldMapPackedHeightMetadataBinding.CaptureForNativeProbe(_owner,_original,_native,originals,natives);
            _owner.MobileGround=null;_owner.SurfaceCovers=new Mesh[_sourceCovers.Length];_sourceGround=null;_sourceCovers=null;_owner.SetMobile(true);InspectMeshFree(_owner);
            Need(RoaWorldMapWebGlSceneBudget.DirectMeshReferences(_preview).Length==0,"Mesh-free native preview retained a direct Mesh");
            _nativeFallbackBaseline=RoaWorldMapHeightCache.SamplerBuildCount;
            RoaWorldMapPackedHeightCache.BundleRootForProbe=_library;RoaWorldMapPackedHeightCatalog.InstallForProbe(_native);
            yield return Prefetch();AssertSamples("before prefab serialization");
            Need(!AssetDatabase.IsValidFolder(_assetFolder)&&!Directory.Exists(_assetFolder)&&!File.Exists(_assetFolder+".meta"),"owned prefab folder exists");
            Need(!string.IsNullOrEmpty(AssetDatabase.CreateFolder("Assets",Path.GetFileName(_assetFolder))),"owned prefab folder creation failed");
            var saved=PrefabUtility.SaveAsPrefabAsset(host,_prefab);Need(saved!=null,"actual prefab save failed");
            Need(!EditorUtility.CollectDependencies(new Object[]{saved}).OfType<Mesh>().Any(),"saved prefab dependency retained a Mesh");
            Object.DestroyImmediate(host);_owner=null;
            var first=PrefabUtility.LoadPrefabContents(_prefab);
            try{InspectMeshFree(first.GetComponent<RoaWorldMapSectorAppearance>());}finally{PrefabUtility.UnloadPrefabContents(first);}
            AssetDatabase.ImportAsset(_prefab,ImportAssetOptions.ForceSynchronousImport|ImportAssetOptions.ForceUpdate);
            string prefabSHA=SHA(_prefab);var reloaded=PrefabUtility.LoadPrefabContents(_prefab);GameObject instance=null;
            try{InspectMeshFree(reloaded.GetComponent<RoaWorldMapSectorAppearance>());instance=Object.Instantiate(reloaded);SceneManager.MoveGameObjectToScene(instance,_preview);}
            finally{PrefabUtility.UnloadPrefabContents(reloaded);}
            Need(instance!=null,"reloaded prefab was not instantiated");instance.name=_ownerName;_owner=instance.GetComponent<RoaWorldMapSectorAppearance>();
            _owner.SetMobile(true);InspectMeshFree(_owner);Need(RoaWorldMapWebGlSceneBudget.DirectMeshReferences(_preview).Length==0,"reloaded owner retained Mesh refs");
            AssertSamples("after actual prefab unload/reimport/reload");
            Row("SerializeReference prefab native reloaded into canonical preview",new JObject{["prefabSHA256"]=prefabSHA,["savedSourceMeshes"]=0,
                ["sourcePrivateMeshCachesEmpty"]=true,["prefabActuallyUnloadedReimportedReloaded"]=true,["nativeContexts"]=new JArray(_contexts)});
            Negatives();RoaWorldMapPackedHeightCache.Clear();yield return Drain();Need(LoadedAssets.All(a=>a==null),"native TextAsset survived owned clear");
            foreach(string change in new[]{"missing-ground","changed-payload","changed-bounds","changed-source-scene"})
            {
                var altered=Copy(_native);
                if(change=="missing-ground")altered.Entries=altered.Entries.Skip(1).ToArray();
                if(change=="changed-payload")altered.Entries[0].PayloadFingerprint=new string('a',64);
                if(change=="changed-bounds")altered.Entries[0].Bounds[0]+=.125f;
                if(change=="changed-source-scene")altered.SourceSceneFingerprint=new string('a',64);
                Need(JsonUtility.ToJson(altered)!=JsonUtility.ToJson(_native),"stale metadata mutation was vacuous");
                int revision=RoaWorldMapPackedHeightCatalog.Revision;RoaWorldMapPackedHeightCatalog.InstallForProbe(altered);
                Need(RoaWorldMapPackedHeightCatalog.Revision!=revision,"catalog revision did not change");
                Reject(()=>_owner.TryHeight(Inside,out _),"stale metadata refusal: "+change,change=="changed-source-scene"?"publication target/source scene changed":"catalog changed");
            }
            var changedSource=Copy(_original);changedSource.SourceSceneFingerprint=new string('b',64);RoaWorldMapPackedHeightCatalog.InstallForProbe(_native);
            using(RoaWorldMapHeightCatalog.InstallForProbe(changedSource,new Dictionary<string,TextAsset>()))
                Reject(()=>_owner.TryHeight(Inside,out _),"changed original source catalog refusal","publication target/source scene changed");
            RoaWorldMapPackedHeightCatalog.InstallForProbe(_native);yield return Prefetch();AssertSamples("same captured metadata after identical catalog reload");
            Need(RoaWorldMapHeightCache.SamplerBuildCount==_nativeFallbackBaseline&&!_owner.HasCapturedMeshReferencesForProbe,"meshless query triggered geometry fallback");
            Row("identical publication reload rebinds and changed publication refuses",new JObject{["actualQueries"]=Samples.Count,["legacySamplerBuildDelta"]=0});
            Need(_preflightCount==1,"complete source preflight repeated");
        }
        static IEnumerator ExerciseConsumers(string catalogSHA,string receiptSHA)
        {
            string catalog=RoaWorldMapPackedHeightCatalog.CatalogAssetPath;
            Preserve(catalog);Preserve(Receipt);Preserve(RoaWorldMapHeightCatalog.CatalogAssetPath);Preserve(KromkaLocationSceneCatalog.WorldMapScenePath);
            foreach(string path in Directory.GetFiles("ProjectSettings"))Preserve(path.Replace('\\','/'));
            Need(Files[catalog]==catalogSHA&&Files[Receipt]==receiptSHA,"publication changed before consumer preflight");
            _original=RoaWorldMapHeightCatalog.Parse(File.ReadAllText(RoaWorldMapHeightCatalog.CatalogAssetPath));
            _published=RoaWorldMapPackedHeightCatalog.Parse(File.ReadAllText(catalog));
            Need(_published.Target=="WebGL"&&_published.Entries.Length==214,"full current WebGL publication required");
            _preview=EditorSceneManager.OpenPreviewScene(KromkaLocationSceneCatalog.WorldMapScenePath);
            var before=RoaWorldMapWebGlSceneBudget.DirectMeshReferences(_preview);
            foreach(var reference in before)Preserve(AssetDatabase.GetAssetPath(reference.Mesh));
            foreach(var renderer in _preview.GetRootGameObjects().SelectMany(root=>root.GetComponentsInChildren<Renderer>(true)))
                foreach(var material in renderer.sharedMaterials)if(material!=null)Preserve(AssetDatabase.GetAssetPath(material));
            Need(RoaWorldMapWebGlSceneBudget.ApplyBuildPolicyForProbe(_preview,BuildTarget.StandaloneWindows64)==null,"native production scene was changed");
            Need(RoaWorldMapWebGlSceneBudget.DirectMeshReferences(_preview).Select(x=>(x.Owner,x.Property,x.Mesh)).SequenceEqual(before.Select(x=>(x.Owner,x.Property,x.Mesh))),"non-WebGL refs changed");
            var authored=_preview.GetRootGameObjects().SelectMany(root=>root.GetComponentsInChildren<RoaUnityGlobalMapScene>(true)).Single();
            if(_combined)
            {
                var receipt=JObject.Parse(File.ReadAllText(Receipt));
                var outputs=((JArray)receipt["outputs"]).OfType<JObject>().ToDictionary(o=>(string)o["bundle"],StringComparer.Ordinal);
                SelectNativePair(authored.SectorAppearances.Where(o=>o!=null&&o.MobileGround!=null&&o.SurfaceCovers!=null&&o.SurfaceCovers.Any(m=>m!=null)),outputs);
                _report["candidateSelectionBeforeCanonicalPreflight"]=true;
            }
            var identityHost=new GameObject("Owned metadata consumer identity probe");identityHost.SetActive(false);SceneManager.MoveGameObjectToScene(identityHost,_preview);
            var map=identityHost.AddComponent<RoaWorldMap3D>();var relief=Resources.Load<RoaGlobalMapRelief>(RoaGlobalMapRelief.ResourceKey);
            Need(relief!=null,"canonical relief unavailable");Preserve(AssetDatabase.GetAssetPath(relief));
            map.PrepareStaticOverlayAuthoring(authored.transform,true,380,300,relief);
            // The existing authoring bake has already proven this saved source fingerprint.
            // Reuse its strict current-scene/catalog/producer validation instead of opening V4 meshes again.
            RoaWorldMapStaticOverlayAuthoring.ValidateFresh();
            var referenceOverlay=AssetDatabase.LoadAssetAtPath<RoaWorldMapStaticOverlay>(RoaWorldMapStaticOverlayAuthoring.AssetPath(true));
            Need(referenceOverlay!=null&&!EditorUtility.IsDirty(referenceOverlay)&&referenceOverlay.Validate(out _)&&referenceOverlay.Mobile&&referenceOverlay.WorldWidth==380f&&referenceOverlay.WorldHeight==300f&&referenceOverlay.ZoneKm==20f&&referenceOverlay.Cells.Length==197&&!string.IsNullOrEmpty(referenceOverlay.SourceFingerprint),"fresh saved mobile overlay oracle absent");
            string originalFingerprint=referenceOverlay.SourceFingerprint;
            _report["consumerBaselineOracle"]="Existing saved mobile static overlay SourceFingerprint after strict existing ValidateFresh; old/new complete payload equality bound by parent, no duplicate V4 source binding.";
            Need(map.BakedSectorArchitectureForMetadataProbe(),"original197 architecture guard false");
            _preflightCount++;_report["completeGeometryPreflightRuns"]=_preflightCount;
            _rewrite=RoaWorldMapWebGlSceneBudget.ApplyBuildPolicyForProbe(_preview,BuildTarget.WebGL);
            Need(_rewrite!=null&&_rewrite.PackedBindings==214&&_rewrite.Surfaces==198&&_rewrite.Metadata!=null,"complete policy metadata proof absent");
            var stripped=_rewrite.Metadata;
            Need(stripped.Owners.Count==16&&stripped.RemovedReferences==32&&stripped.RemovedUniqueMeshes==32&&stripped.RemovedRawVertexIndexBytes==12220428,"current height-only source boundary changed; review actual counts");
            _report["canonicalPolicy"]=_rewrite.Describe();
            VerifyMetadataOverlayIdentity(map,authored.transform,relief,stripped,originalFingerprint);
            Need(_preflightCount==1&&Samples.Count==0&&LoadedAssets.Count==0&&_native==null&&!Directory.Exists(_library)&&!Directory.Exists(_assetFolder),"consumer-only scope expanded into native IO or serialization");
            Row("one canonical214 preflight; exact32 consumer-only boundary",new JObject{["owners"]=16,["references"]=32,["rawVertexIndexBytes"]=12220428,
                ["phase"]="before optional native continuation",["preflightCount"]=1,["nativePayloadIO"]=false,["serializationRerun"]=false,["nativeBundleBuild"]=false,["groundBake"]=false,["packedRepack"]=false,
                ["renderRefsTrsMaterialsVerifiedByProductionPolicy"]=true,["sourceMeshLoadsZeroClaimed"]=false});
            if(_combined)
            {
                var receipt=JObject.Parse(File.ReadAllText(Receipt));
                var outputs=((JArray)receipt["outputs"]).OfType<JObject>().ToDictionary(o=>(string)o["bundle"],StringComparer.Ordinal);
                yield return NativePairContinuation(stripped,outputs,before.Length);
            }
        }
        static void VerifyMetadataOverlayIdentity(RoaWorldMap3D map,Transform root,RoaGlobalMapRelief relief,
            RoaWorldMapWebGlSceneBudget.MetadataStripResult stripped,string originalFingerprint)
        {
            // Metadata-only native target view: no bundles are loaded and the production RuntimeTarget guard remains intact.
            var view=Copy(_published);view.Target="StandaloneWindows64";
            var sourceEntries=_original.Entries.ToDictionary(e=>e.Context,StringComparer.Ordinal);
            var packedEntries=view.Entries.ToDictionary(e=>e.Context,StringComparer.Ordinal);
            var saved=stripped.Owners.ToDictionary(owner=>owner,owner=>owner.PackedMetadata);
            long samplerBuilds=RoaWorldMapHeightCache.SamplerBuildCount;
            try
            {
                RoaWorldMapPackedHeightCatalog.InstallForProbe(view);
                foreach(var owner in stripped.Owners)
                {
                    string Context(string role)=>RoaWorldMapHeightCatalog.SectorContext(owner.name,owner.MapMin,owner.MapMax,role);
                    int length=owner.SurfaceCovers?.Length??0;owner.PackedMetadata=null;
                    owner.MobileGround=stripped.Sources[Context(RoaWorldMapHeightCatalog.MobileRole)];owner.SurfaceCovers=new Mesh[length];
                    for(int i=0;i<length;i++)if(stripped.Sources.TryGetValue(Context(RoaWorldMapHeightCatalog.CoverRole(i)),out var mesh))owner.SurfaceCovers[i]=mesh;
                    owner.PackedMetadata=RoaWorldMapPackedHeightMetadataBinding.CaptureForNativeProbe(owner,_original,view,sourceEntries,packedEntries);
                    owner.MobileGround=null;owner.SurfaceCovers=new Mesh[length];
                }
                map.PrepareStaticOverlayAuthoring(root,true,380,300,relief);
                string current=map.StaticOverlaySourceFingerprintForMetadataProbe();Need(current==originalFingerprint,"source identity/fingerprint changed after32-reference removal");
                Need(map.BakedSectorArchitectureForMetadataProbe(),"metadata-bound197 architecture guard false");
                foreach(var owner in stripped.Owners)foreach(string context in owner.PackedMetadata.CapturedContexts())
                {
                    bool got=owner.PackedMetadata.TryGetSourceMetadata(owner,true,context,out var currentEntry);
                    Need(got&&RoaWorldMapHeightCatalog.TryGetMetadata(context,out var catalogEntry)&&ReferenceEquals(currentEntry,catalogEntry),"identity API exposed a frozen or foreign catalog entry");
                }
                var selected=stripped.Owners[0];var original=selected.PackedMetadata;selected.PackedMetadata=Copy(original);
                try{Need(!map.StaticOverlaySourcesMatchForMetadataProbe(),"metadata reference replacement did not invalidate cached snapshot");}
                finally{selected.PackedMetadata=original;}
                Need(map.StaticOverlaySourcesMatchForMetadataProbe()&&map.StaticOverlaySourceFingerprintForMetadataProbe()==originalFingerprint,"restored identity snapshot did not recover");
                selected.PackedHeights=false;
                try{Reject(()=>selected.PackedMetadata.TryGetSourceMetadata(selected,true,original.CapturedContexts()[0],out _),"source identity API validates packed flag before reuse","readable/grid fallback forbidden");}
                finally{selected.PackedHeights=true;}
                string groundContext=RoaWorldMapHeightCatalog.SectorContext(selected.name,selected.MapMin,selected.MapMax,RoaWorldMapHeightCatalog.MobileRole);
                selected.MobileGround=stripped.Sources[groundContext];
                try
                {
                    map.PrepareStaticOverlayAuthoring(root,true,380,300,relief);
                    Reject(()=>map.StaticOverlaySourceFingerprintForMetadataProbe(),"overlay rejects reattached source even with a fresh snapshot","source Mesh was reattached");
                }
                finally{selected.MobileGround=null;map.PrepareStaticOverlayAuthoring(root,true,380,300,relief);}
                Need(map.StaticOverlaySourceFingerprintForMetadataProbe()==originalFingerprint,"fingerprint did not recover after source reattach refusal");
                VerifyLabelConsumerContext(map,root,selected,view);
                Need(RoaWorldMapHeightCache.SamplerBuildCount==samplerBuilds&&RoaWorldMapPackedHeightCache.Count==0&&RoaWorldMapPackedHeightIndex.LiveReaders==0,"identity-only test sampled/loaded geometry");
                Row("exact original versus32-stripped static-overlay fingerprint and current metadata API",new JObject{
                    ["originalFingerprint"]=originalFingerprint,["strippedFingerprint"]=current,["metadataOwners"]=16,["contextEntries"]=32,
                    ["metadataTargetViewOnly"]=true,["payloadIO"]=false,["returnedCurrentCatalogRecords"]=true,["metadataReferenceGuard"]=true,["samplerBuildDelta"]=0,
                    ["actualUseBakedSectorArchitectureOriginal197"]=true,["actualUseBakedSectorArchitectureMetadata197"]=true});
            }
            finally
            {
                foreach(var pair in saved)
                {pair.Key.PackedMetadata=pair.Value;pair.Key.MobileGround=null;pair.Key.SurfaceCovers=new Mesh[pair.Key.SurfaceCovers?.Length??0];}
                RoaWorldMapPackedHeightCatalog.Reload();
            }
        }
        static void VerifyLabelConsumerContext(RoaWorldMap3D map,Transform root,RoaWorldMapSectorAppearance selected,RoaWorldMapPackedHeightCatalog.Document view)
        {
            var host=new GameObject("Owned metadata label context probe");host.SetActive(false);SceneManager.MoveGameObjectToScene(host,_preview);
            var labels=host.AddComponent<RoaWorldOverviewCanvas>();var type=typeof(RoaWorldOverviewCanvas);
            const System.Reflection.BindingFlags flags=System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic;
            void Set(string field,object value){var member=type.GetField(field,flags);Need(member!=null,"label context field absent: "+field);member.SetValue(labels,value);}
            var update=type.GetMethod("UpdateStaticLabelAnchorContext",flags);Need(update!=null,"label context method absent");
            void Refresh()=>update.Invoke(labels,null);
            Set("_map3D",map);Set("_labelSource",root.GetComponent<RoaUnityGlobalMapScene>());
            Set("_labelSectors",root.GetComponentsInChildren<RoaWorldMapSectorAppearance>(true));Set("_labelExteriors",root.GetComponentsInChildren<RoaWorldExteriorSurface>(true));
            var original=selected.PackedMetadata;bool packed=selected.PackedHeights;
            try
            {
                Refresh();int initial=labels.StaticLabelAnchorInvalidations;Refresh();Need(labels.StaticLabelAnchorInvalidations==initial,"unchanged label context invalidated");
                int revision=RoaWorldMapPackedHeightCatalog.Revision;RoaWorldMapPackedHeightCatalog.InstallForProbe(view);
                Need(RoaWorldMapPackedHeightCatalog.Revision!=revision,"identical catalog install did not advance revision");Refresh();Need(labels.StaticLabelAnchorInvalidations==initial+1,"catalog revision did not invalidate label stamp");
                selected.PackedMetadata=Copy(original);Refresh();Need(labels.StaticLabelAnchorInvalidations==initial+2,"metadata replacement did not invalidate label stamp");
                selected.PackedHeights=!packed;Refresh();Need(labels.StaticLabelAnchorInvalidations==initial+3,"packed flag did not invalidate label stamp");
                selected.PackedMetadata=original;selected.PackedHeights=packed;Refresh();Need(labels.StaticLabelAnchorInvalidations==initial+4,"restored label context did not invalidate");
                Refresh();Need(labels.StaticLabelAnchorInvalidations==initial+4&&labels.StaticLabelHeightQueries==0,"label context stability or no-query scope violated");
                Row("actual overview label context invalidation",new JObject{["initialInvalidations"]=initial,["additionalInvalidations"]=4,["unchangedContextStable"]=true,
                    ["identicalCatalogRevision"]=true,["metadataReferenceIdentity"]=true,["packedFlag"]=true,["heightQueries"]=0,["inactiveEditModeComponent"]=true});
            }
            finally{selected.PackedMetadata=original;selected.PackedHeights=packed;Object.DestroyImmediate(host);}
        }
        static IEnumerator Prefetch()
        {
            foreach(var entry in _native.Entries)
            {
                yield return RoaWorldMapPackedHeightCache.Prefetch(entry);
                var bundle=AssetBundle.GetAllLoadedAssetBundles().SingleOrDefault(b=>b!=null&&b.name==entry.BundleFile);
                Need(bundle!=null,"owned native bundle not loaded");var asset=bundle.LoadAsset<TextAsset>(entry.AssetName);
                Need(asset!=null&&asset.GetData<byte>().Length==entry.IndexBytes,"native V2 TextAsset unavailable");
                int index=Array.IndexOf(_native.Entries,entry);Need(SHA(asset.GetData<byte>())==Files[_payloadPaths[index]],"native metadata payload SHA differs");LoadedAssets.Add(asset);
            }
            Need(RoaWorldMapPackedHeightCache.Count==2&&RoaWorldMapMeshHeightIndex.LiveGeometryLeases==_leaseBaseline,"native pair not hot or source Mesh leased");
        }
        static RoaWorldMapSectorAppearance SelectNativePair(IEnumerable<RoaWorldMapSectorAppearance> owners,Dictionary<string,JObject> outputs)
        {
            var candidates=new JArray();var entries=_published.Entries.ToDictionary(e=>e.Context,StringComparer.Ordinal);
            RoaWorldMapSectorAppearance selected=null,fallback=null;int bestRaises=-1,bestCoverHits=-1;
            foreach(var owner in owners.OrderBy(o=>o.name,StringComparer.Ordinal))
            {
                _ownerName=owner.name;_minimum=owner.MapMin;_maximum=owner.MapMax;_position=owner.transform.localPosition;_rotation=owner.transform.localRotation;_scale=owner.transform.localScale;
                string Context(string role)=>RoaWorldMapHeightCatalog.SectorContext(owner.name,owner.MapMin,owner.MapMax,role);
                _contexts=owner.PackedMetadata!=null?owner.PackedMetadata.CapturedContexts():new[]{Context(RoaWorldMapHeightCatalog.MobileRole)}.Concat(Enumerable.Range(0,owner.SurfaceCovers?.Length??0).Where(i=>owner.SurfaceCovers[i]!=null).Select(i=>Context(RoaWorldMapHeightCatalog.CoverRole(i)))).ToArray();
                Need(_contexts.Length==2,"candidate must be one real ground plus one cover");
                _payloadPaths=_contexts.Select(context=>(string)outputs[entries[context].BundleFile]["asset"]).ToArray();
                for(int i=0;i<_payloadPaths.Length;i++)
                {Need(_payloadPaths[i].ToLowerInvariant()==entries[_contexts[i]].AssetName,"candidate payload identity differs");Preserve(_payloadPaths[i]);Need(Files[_payloadPaths[i]]==(string)outputs[entries[_contexts[i]].BundleFile]["assetSHA256"],"candidate receipt SHA differs");}
                _native=Copy(_published);_native.Target="StandaloneWindows64";_native.Entries=_contexts.Select(c=>Copy(entries[c])).ToArray();
                bool eligible=BuildExpectedSamples(true);var row=(JObject)_report["selectedReferenceCoverage"].DeepClone();row["owner"]=_ownerName;row["eligible"]=eligible;
                row["selectionOnlyDirectV2Readers"]=true;row["allCoverTriangleCentroids"]=true;row["continuousSurfaceRelationProved"]=false;candidates.Add(row);
                _report["nativePairCandidateSelection"]=candidates;Write();
                int raises=(int)row["coverRaises"],coverHits=(int)row["coverHits"];
                if(eligible&&raises>0&&raises>bestRaises){selected=owner;bestRaises=raises;}
                if(eligible&&coverHits>bestCoverHits){fallback=owner;bestCoverHits=coverHits;}
            }
            Need(candidates.Count==16,"complete current16 candidate selection required");
            _noSampledRaiseFallback=selected==null;selected??=fallback;
            Need(selected!=null,"No real pair with ground/cover/ground-only-or-hole and strictly interior sample among16; full distribution retained, no native bundles built.");
            _selectedPairName=selected.name;_report["selectedNativePair"]=selected.name;_report["candidateSelectionBeforeNativeBundleIO"]=true;
            _report["selectedPairReason"]=_noSampledRaiseFallback?"No qualifying sampled cover-winning pair among all16; choose actual authored pair with strongest cover-hit sample coverage. This is not continuous equality or positive max-branch acceptance.":"Actual authored pair with most sampled cover raises among all16 qualifying pairs.";
            _report["positiveCoverMaxBranchRequiredOrClaimed"]=!_noSampledRaiseFallback;_report["priorFailedFixturePID"]=10244;
            _report["candidateSampling"]="17x17 ground bounds grid, up to128 ground-triangle centroids, every cover-triangle centroid, through exact production coordinate roundtrip. Finite samples, not a continuous-surface proof.";
            _native=null;Samples.Clear();Write();return selected;
        }
        static bool BuildExpectedSamples(bool candidateOnly=false)
        {
            bool eligible=false;Samples.Clear();var assets=new List<TextAsset>();var readers=new List<RoaWorldMapPackedHeightIndex>();var points=new List<Vector2>();
            try
            {
                foreach(string path in _payloadPaths)
                {var a=new TextAsset(new ReadOnlySpan<byte>(File.ReadAllBytes(path)));assets.Add(a);Need(SHA(a.GetData<byte>())==Files[path],"direct V2 candidate payload SHA differs");readers.Add(RoaWorldMapPackedHeightIndex.Open(a,_native.Entries[readers.Count].GeometryFingerprint));}
                Bounds ground=_native.Entries[0].SourceBounds;
                for(int z=0;z<=16;z++)for(int x=0;x<=16;x++)points.Add(new Vector2(Mathf.Lerp(ground.min.x,ground.max.x,x/16f),Mathf.Lerp(ground.min.z,ground.max.z,z/16f)));
                for(int source=0;source<assets.Count;source++)
                {
                    var storage=new RoaWorldMapCompactHeightStorage(assets[source],_native.Entries[source].GeometryFingerprint);int count=source==0?Math.Min(128,readers[source].TriangleCount):readers[source].TriangleCount;
                    for(int i=0;i<count;i++)
                    {int face=count==1?0:(int)((long)i*(readers[source].TriangleCount-1)/(count-1));Vector3 a=storage.Vertex(storage.TriangleIndex(face*3)),b=storage.Vertex(storage.TriangleIndex(face*3+1)),c=storage.Vertex(storage.TriangleIndex(face*3+2));Vector3 centre=(a+b+c)/3;points.Add(new Vector2(centre.x,centre.z));}
                }
                int groundHits=0,groundMisses=0,coverHits=0,coverRaises=0,coverEqual=0,coverBelow=0,groundOnly=0;
                foreach(var local in points)
                {
                    var point=new Vector2(Mathf.Lerp(_minimum.x,_maximum.x,(local.x-ground.min.x)/(ground.max.x-ground.min.x)),Mathf.Lerp(_minimum.y,_maximum.y,(ground.max.z-local.y)/(ground.max.z-ground.min.z)));
                    if(point.x<_minimum.x||point.x>_maximum.x||point.y<_minimum.y||point.y>_maximum.y)continue;
                    float x=Mathf.Lerp(ground.min.x,ground.max.x,(point.x-_minimum.x)/(_maximum.x-_minimum.x));
                    float z=Mathf.Lerp(ground.max.z,ground.min.z,(point.y-_minimum.y)/(_maximum.y-_minimum.y));
                    var sample=new Expected{Point=point,SourceFound=new bool[readers.Count],SourceHeights=new int[readers.Count]};float top=0;
                    for(int i=0;i<readers.Count;i++)
                    {sample.SourceFound[i]=readers[i].TryHeight(x,z,out float h);sample.SourceHeights[i]=Bits(h);if(i==0)top=h;else if(sample.SourceFound[0]&&sample.SourceFound[i]){if(h>top)coverRaises++;else if(h<top)coverBelow++;else coverEqual++;top=Mathf.Max(top,h);}}
                    if(sample.SourceFound[0])groundHits++;else groundMisses++;if(sample.SourceFound[1])coverHits++;if(sample.SourceFound[0]&&!sample.SourceFound[1])groundOnly++;
                    sample.Found=sample.SourceFound[0];sample.Height=sample.Found?Bits(_position.y+top*_scale.y):Bits(0);Samples.Add(sample);
                }
                _report["selectedReferenceCoverage"]=new JObject{["samples"]=Samples.Count,["groundHits"]=groundHits,["groundMisses"]=groundMisses,["groundOnly"]=groundOnly,["coverHits"]=coverHits,["coverRaises"]=coverRaises,["coverEqualsGround"]=coverEqual,["coverBelowGround"]=coverBelow,
                    ["groundHoleCoverage"]=groundMisses>0,["coverRaiseCoverage"]=coverRaises>0,["sourceMeshOracleReexecuted"]=false,["oracle"]="independent V2 file readers and exact source float records; prior full reverse-byte proof inherited"};
                Write();
                var interior=Samples.FirstOrDefault(s=>s.Found&&s.Point.x>_minimum.x+.002f&&s.Point.x<_maximum.x-.002f&&s.Point.y>_minimum.y+.002f&&s.Point.y<_maximum.y-.002f);
                eligible=groundHits>0&&coverHits>0&&coverRaises+coverEqual+coverBelow>0&&(groundOnly>0||groundMisses>0)&&Samples.Count>289&&interior!=null;
                if(!candidateOnly)Need(eligible&&(coverRaises>0||_noSampledRaiseFallback),"real pair coverage changed after all16 candidate selection");
                if(interior!=null)_inside=interior.Point;
                if(interior!=null)_report["negativeQueryPoint"]=new JObject{["x"]=_inside.x,["y"]=_inside.y,["knownFound"]=true,["expectedHeightBits"]=interior.Height};
            }
            finally{foreach(var reader in readers)reader.Dispose();foreach(var asset in assets)if(asset!=null)Object.DestroyImmediate(asset);}
            Need(RoaWorldMapPackedHeightIndex.LiveReaders==0,"reference reader survived before actual IO");return eligible;
        }
        static void AssertSamples(string phase)
        {
            foreach(var sample in Samples)
            {
                Bounds ground=_native.Entries[0].SourceBounds;
                float x=Mathf.Lerp(ground.min.x,ground.max.x,(sample.Point.x-_minimum.x)/(_maximum.x-_minimum.x));
                float z=Mathf.Lerp(ground.max.z,ground.min.z,(sample.Point.y-_minimum.y)/(_maximum.y-_minimum.y));
                for(int i=0;i<_native.Entries.Length;i++)
                {Need(RoaWorldMapPackedHeightCache.TryQuery(_native.Entries[i],x,z,out bool found,out float h)&&found==sample.SourceFound[i]&&Bits(h)==sample.SourceHeights[i],"individual native source bits changed: "+phase);}
                bool actual=_owner.TryHeight(sample.Point,out float height);Need(actual==sample.Found&&Bits(height)==sample.Height,"combined owner height bits changed: "+phase);
            }
            InspectMeshFree(_owner);Row(phase,new JObject{["samples"]=Samples.Count,["exactGroundCoverAndOwnerBits"]=true});
        }
        static void Negatives()
        {
            _owner.PackedHeights=false;try{Reject(()=>_owner.TryHeight(Inside,out _),"packed flag off cannot reach grid fallback","readable/grid fallback forbidden");}finally{_owner.PackedHeights=true;}
            Reject(()=>_owner.SetMobile(false),"desktop switch refused","desktop fallback forbidden");
            Vector2 minimum=_owner.MapMin;_owner.MapMin+=Vector2.one*.001f;try{Reject(()=>_owner.TryHeight(Inside,out _),"changed MapRect refused","owner context changed");}finally{_owner.MapMin=minimum;}
            string name=_owner.name;_owner.name+="_changed";try{Reject(()=>_owner.TryHeight(Inside,out _),"changed owner name refused","owner context changed");}finally{_owner.name=name;}
            var covers=_owner.SurfaceCovers;_owner.SurfaceCovers=new Mesh[covers.Length+1];try{Reject(()=>_owner.TryHeight(Inside,out _),"changed slot count refused","slots changed");}finally{_owner.SurfaceCovers=covers;}
            SetMetadataString("_target","WebGL");try{Reject(()=>_owner.TryHeight(Inside,out _),"serialized wrong-target metadata refused","publication target/source scene changed");}finally{SetMetadataString("_target","StandaloneWindows64");}
            var source=_original.Entries.Single(e=>e.Context==_contexts[0]);Mesh ground=null;
            foreach(var asset in AssetDatabase.LoadAllAssetsAtPath(source.SourcePath).OfType<Mesh>())
                if(AssetDatabase.TryGetGUIDAndLocalFileIdentifier(asset,out string guid,out long id)&&guid==source.SourceGuid&&id==source.SourceLocalId){ground=asset;break;}
            Need(ground!=null,"actual source for negative reference-reattach case unavailable");_owner.MobileGround=ground;
            try{Reject(()=>_owner.TryHeight(Inside,out _),"reattached real ground Mesh refused","source Mesh was reattached");}finally{_owner.MobileGround=null;}
            Need(!_owner.HasCapturedMeshReferencesForProbe,"negative Mesh reattachment polluted private original cache");AssertSamples("restored owner after local negative cases");
        }
        static void Cleanup(string status,string error=null)
        {
            if(!IsRunning||_cleaning)return;_cleaning=true;_report["status"]=status;if(error!=null)_report["error"]=error;
            while(Work.Count>0)try{(Work.Pop() as IDisposable)?.Dispose();}catch(Exception e){_report["iteratorCleanupError"]=e.ToString();}
            try{ClosePreview();}catch(Exception e){_report["previewCleanupError"]=e.ToString();_report["status"]="FAIL";}
            _sourceGround=null;_sourceCovers=null;if(_ownsCaches)RoaWorldMapPackedHeightCache.Clear();_cleanupDeadline=EditorApplication.timeSinceStartup+30;Write();
        }
        static void RemoveOwnedOutputs()
        {
            Need(_assetFolder=="Assets/__RoaPackedMetadataProbe_"+_id&&Path.GetFullPath(_assetFolder).StartsWith(Path.GetFullPath("Assets")+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase),"unsafe prefab cleanup path");
            if(Directory.Exists(_assetFolder))
            {
                var allowed=new HashSet<string>(new[]{Path.GetFullPath(_prefab),Path.GetFullPath(_prefab+".meta")},StringComparer.OrdinalIgnoreCase);
                Need((File.GetAttributes(_assetFolder)&FileAttributes.ReparsePoint)==0&&!Directory.EnumerateDirectories(_assetFolder).Any()
                    &&Directory.EnumerateFiles(_assetFolder).All(f=>allowed.Contains(Path.GetFullPath(f))&&(File.GetAttributes(f)&FileAttributes.ReparsePoint)==0),"foreign prefab output encountered");
                if(File.Exists(_prefab))Need(AssetDatabase.DeleteAsset(_prefab),"owned prefab deletion failed");
                Need(!Directory.EnumerateFileSystemEntries(_assetFolder).Any()&&AssetDatabase.DeleteAsset(_assetFolder),"owned empty prefab folder deletion failed");
            }
            Need(_library==Path.GetFullPath("Library/PackedMetadataProbe_"+_id),"unsafe bundle cleanup path");
            if(Directory.Exists(_library))
            {
                Need((File.GetAttributes(_library)&FileAttributes.ReparsePoint)==0&&!Directory.EnumerateDirectories(_library).Any(),"unexpected native output directory");
                foreach(string f in Directory.EnumerateFiles(_library)){Need((File.GetAttributes(f)&FileAttributes.ReparsePoint)==0,"native output reparse point");File.Delete(f);}Directory.Delete(_library,false);
            }
        }
        static void CleanupTick()
        {
            try
            {
                Need(EditorApplication.timeSinceStartup<_cleanupDeadline,"owned cleanup drain deadline");if(!Drained)return;
                Need(LoadedAssets.All(a=>a==null)&&Bundles().SequenceEqual(_bundlesBefore),"native TextAssets/bundles survived or foreign ownership changed");
                RoaWorldMapPackedHeightCache.BundleRootForProbe=_previousRoot;RoaWorldMapPackedHeightCatalog.Reload();_ownsCaches=false;
                RemoveOwnedOutputs();_npcScope?.Dispose();_npcScope=null;
                foreach(var pair in Files)Need(File.Exists(pair.Key)&&SHA(pair.Key)==pair.Value,"frozen source file changed: "+pair.Key);
                foreach(var pair in Dependencies)Need(AssetDatabase.GetAssetDependencyHash(pair.Key).ToString()==pair.Value,"source import dependency changed: "+pair.Key);
                Need(SceneManager.sceneCount==_scenes.Length&&_scenes.All(s=>s.scene.IsValid()&&s.scene.isLoaded==s.loaded&&s.scene.isDirty==s.dirty),"original scene state changed");
                if(_active.IsValid()&&_active.isLoaded&&SceneManager.GetActiveScene()!=_active)Need(SceneManager.SetActiveScene(_active),"active scene did not restore");
                Selection.objects=_selection;Selection.activeObject=_activeSelection;Need(Selection.objects.SequenceEqual(_selection)&&Selection.activeObject==_activeSelection,"selection did not restore");
                Need(RoaWorldMapHeightCache.Count==0&&RoaWorldMapMeshHeightIndex.LiveGeometryLeases==_leaseBaseline&&RoaBorrowedSurfaceHeight.LiveGeometryLeases==_borrowedBaseline&&RoaWorldMapPackedHeightCache.ResidentOwnerCount==0&&RoaWorldMapPackedHeightCache.ActiveBudgetBytes==RoaWorldMapPackedHeightCache.BudgetBytes,"height ownership/default budget not restored");
                _report["cleanup"]=new JObject{["state"]=State(),["nativeAssetsDestroyed"]=true,["foreignBundlesUnchanged"]=true,["previewClosedOwnedClonesDisposed"]=true,
                    ["catalogProbeOverrideRemoved"]=true,["bundleRootRestored"]=true,["ownedPrefabAndNativeOutputsRemoved"]=true,["sourceFilesAndImportsUnchanged"]=true,["originalSceneStateAndSelectionRestored"]=true};
                _report["immutableInputs"]=new JArray(Files.Select(k=>new JObject{["path"]=k.Key,["sha256"]=k.Value}));Finish();
            }
            catch(Exception e){_report["status"]="FAIL";_report["cleanupError"]=e.ToString();_npcScope?.Dispose();_npcScope=null;Finish();}
        }
        static void Finish()
        {
            _report["finishedUtc"]=DateTime.UtcNow.ToString("o");LastSucceeded=(string)_report["status"]==(_combined?CombinedSuccess:_consumerOnly?ConsumerSuccess:Success);Write();IsRunning=false;
            EditorApplication.update-=Tick;EditorApplication.quitting-=Quit;AssemblyReloadEvents.beforeAssemblyReload-=Reload;EditorApplication.playModeStateChanged-=Play;
            SessionState.EraseBool(Key);if(_locked){_locked=false;EditorApplication.UnlockReloadAssemblies();}
        }
    }
}
#endif
