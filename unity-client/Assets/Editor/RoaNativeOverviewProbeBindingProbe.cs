#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using Kromka;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    // Diagnostic context only. This does not admit a multi-material renderer,
    // publish assets, rerun CombineMeshes, or certify rendered pixels.
    public static class RoaNativeOverviewProbeBindingProbe
    {
        const string Prior = "Logs/game-quality-goal/shared-instance-reconstruction-9144345c966f4cd292f3ca4ed848700b.json";
        const string PriorSHA = "688d5d4eb14d845e817983a0bf854561fd563a4f22601d96c91c7f30fd2903fa";
        const string Selector = "Assets/Editor/RoaPreparedSharedInstanceReconstructionProbe.cs";
        const string SelectorSHA = "64b9f2a3f4c6fe32d9953a130bf72b6a07134db588acf271d014740fdbfd4dab";
        const string LightingSHA = "cc5944e7a20fa7b299f4cd5b953c1974e9160f51e8c0d4f9c4abcce2a86faa56";
        const BindingFlags PrivateStatic = BindingFlags.Static | BindingFlags.NonPublic;
        const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;
        public static bool IsRunning => _run != null;
        public static bool LastSucceeded { get; private set; }
        public static string CurrentReportPath { get; private set; }
        static IEnumerator _run;
        static bool _exit;
        static double _deadline;
        static JObject _report, _prior;
        static Scene _map, _local, _working;
        static SceneSetup[] _setup;
        static Object[] _selection;
        static readonly List<Object> Owned = new List<Object>();
        static readonly Dictionary<Mesh,string> Meshes = new Dictionary<Mesh,string>();
        static readonly Dictionary<Material,string> Materials = new Dictionary<Material,string>();
        static readonly List<(Scene scene, bool dirty)> SceneState = new List<(Scene,bool)>();
        static int _wetHits, _uncorrectedDifferences, _pairs, _sourceCases;
        static bool _managedVsNativeWorldMismatchObserved;
        static string Hash(string path)
        { using var h=SHA256.Create(); using var s=File.OpenRead(path); return BitConverter.ToString(h.ComputeHash(s)).Replace("-","").ToLowerInvariant(); }
        static void Need(bool ok,string why) { if(!ok)throw new InvalidOperationException("Native probe binding: "+why); }
        static void Save() { Directory.CreateDirectory(Path.GetDirectoryName(CurrentReportPath)); File.WriteAllText(CurrentReportPath,_report+"\n"); }
        static int Bits(float x)=>BitConverter.SingleToInt32Bits(x);
        static bool Same(Vector3 a,Vector3 b)=>Bits(a.x)==Bits(b.x)&&Bits(a.y)==Bits(b.y)&&Bits(a.z)==Bits(b.z);
        static bool Same(Quaternion a,Quaternion b)=>Bits(a.x)==Bits(b.x)&&Bits(a.y)==Bits(b.y)&&Bits(a.z)==Bits(b.z)&&Bits(a.w)==Bits(b.w);
        static bool Same(Bounds a,Bounds b)=>Same(a.center,b.center)&&Same(a.extents,b.extents);
        static JArray MatrixBits(Matrix4x4 value)=>JArray.FromObject(Enumerable.Range(0,16).Select(i=>Bits(value[i])));
        static JArray MatrixDifferences(Matrix4x4 managed,Matrix4x4 native)
        {
            var rows=new JArray();
            for(int i=0;i<16;i++)if(Bits(managed[i])!=Bits(native[i]))
                rows.Add(new JObject {["index"]=i,["managedBits"]=Bits(managed[i]),["nativeBits"]=Bits(native[i])});
            return rows;
        }
        static JArray Components(Vector3 value)=>JArray.FromObject(new[]{Bits(value.x),Bits(value.y),Bits(value.z)});
        static JArray Components(Quaternion value)=>JArray.FromObject(new[]{Bits(value.x),Bits(value.y),Bits(value.z),Bits(value.w)});
        static bool Same(Matrix4x4 a,Matrix4x4 b) { for(int i=0;i<16;i++)if(Bits(a[i])!=Bits(b[i]))return false;return true; }
        static JArray Box(Bounds b)=>JArray.FromObject(new[]{b.center.x,b.center.y,b.center.z,b.extents.x,b.extents.y,b.extents.z});
        static JArray SH(Vector3 at,Renderer renderer)
        { LightProbes.GetInterpolatedProbe(at,renderer,out SphericalHarmonicsL2 sh);var a=new JArray();for(int c=0;c<3;c++)for(int k=0;k<9;k++)a.Add(Bits(sh[c,k]));return a; }
        static JArray Probes(Renderer renderer,ReflectionProbe wet)
        { var list=new List<ReflectionProbeBlendInfo>();renderer.GetClosestReflectionProbes(list);return new JArray(list.Select(x=>new JObject {
            ["id"]=x.probe==null?null:x.probe.GetEntityId().ToString(),["wet"]=x.probe==wet,["weightBits"]=Bits(x.weight)})); }
        static JObject State(MeshRenderer renderer)
        {
            var outer=JObject.Parse(EditorJsonUtility.ToJson(renderer));
            Need(outer["MeshRenderer"] is JObject&&outer.Properties().Count()==1,"unexpected renderer JSON envelope");
            var body=(JObject)outer["MeshRenderer"].DeepClone();
            // Unknown render fields stay strict. Anchor is compared independently.
            foreach(string key in new[]{"m_GameObject","m_CorrespondingSourceObject","m_PrefabInstance","m_PrefabAsset","m_Materials","m_ProbeAnchor"})body.Remove(key);
            body["actualEnabled"]=renderer.enabled;body["actualForceRenderingOff"]=renderer.forceRenderingOff;
            body["actualLayer"]=renderer.gameObject.layer;body["actualActiveSelf"]=renderer.gameObject.activeSelf;
            body["actualActiveInHierarchy"]=renderer.gameObject.activeInHierarchy;
            body["actualStaticFlags"]=(int)GameObjectUtility.GetStaticEditorFlags(renderer.gameObject);
            body["actualLightmapIndex"]=renderer.lightmapIndex;body["actualRealtimeLightmapIndex"]=renderer.realtimeLightmapIndex;
            body["actualShadowCasting"]=(int)renderer.shadowCastingMode;body["actualReceiveShadows"]=renderer.receiveShadows;
            body["actualLightProbeUsage"]=(int)renderer.lightProbeUsage;body["actualReflectionProbeUsage"]=(int)renderer.reflectionProbeUsage;
            return body;
        }
        static void GuardInputs()
        {
            foreach(var row in (JArray)_prior["sourceFileInputs"])
                Need(Hash(row.Value<string>("path"))==row.Value<string>("sha256"),"prior proven source bytes changed: "+row["path"]);
            foreach(var property in ((JObject)_prior["sourceImportInputs"]).Properties())
                Need(AssetDatabase.GetAssetDependencyHash(property.Name).ToString()==property.Value.Value<string>(),"prior import changed: "+property.Name);
            foreach(var pair in Materials)Need(pair.Key!=null&&!EditorUtility.IsDirty(pair.Key)&&EditorJsonUtility.ToJson(pair.Key)==pair.Value,"source material changed");
            foreach(var pair in Meshes)Need(pair.Key!=null&&!EditorUtility.IsDirty(pair.Key)&&RoaWorldMapWebGlSceneBudget.ExactGeometryFingerprint(pair.Key)==pair.Value,"source raw geometry changed");
        }
        static void Remember(Mesh mesh)
        {
            if(Meshes.ContainsKey(mesh))return;
            string path=AssetDatabase.GetAssetPath(mesh),actual=RoaWorldMapWebGlSceneBudget.ExactGeometryFingerprint(mesh);
            var matches=((JArray)_prior["sourceMeshInputs"]).Where(x=>x.Value<string>("path")==path&&x.Value<string>("name")==mesh.name).ToArray();
            Need(matches.Length==1&&matches[0].Value<string>("geometrySHA256")==actual&&!EditorUtility.IsDirty(mesh),"mesh is not the prior exact source: "+path+"/"+mesh.name);
            Meshes.Add(mesh,actual);
        }
        static void Remember(Material material)
        { if(Materials.ContainsKey(material))return;Need(material!=null&&AssetDatabase.Contains(material)&&!EditorUtility.IsDirty(material),"required material is missing/transient/dirty");Materials.Add(material,EditorJsonUtility.ToJson(material)); }
        static T Own<T>(T value)where T:Object {value.hideFlags=HideFlags.HideAndDontSave;Owned.Add(value);return value;}
        static Transform CloneChain(Transform original,Transform parent,int depth=0)
        {
            Need(depth<64,"unbounded authored parent chain");
            if(original.parent!=null)parent=CloneChain(original.parent,parent,depth+1);
            var node=Own(new GameObject("Context frame "+original.name));SceneManager.MoveGameObjectToScene(node,_working);node.transform.SetParent(parent,false);
            node.transform.localPosition=original.localPosition;node.transform.localRotation=original.localRotation;node.transform.localScale=original.localScale;
            node.SetActive(original.gameObject.activeSelf);
            return node.transform;
        }
        static MeshRenderer Leaf(MeshRenderer template,Mesh mesh,Material[] materials,Transform parent,Vector3 position,Quaternion rotation,Vector3 scale)
        {
            var node=Own(new GameObject("Owned native probe context"));SceneManager.MoveGameObjectToScene(node,_working);node.SetActive(false);node.transform.SetParent(parent,false);
            node.transform.localPosition=position;node.transform.localRotation=rotation;node.transform.localScale=scale;node.layer=template.gameObject.layer;
            node.AddComponent<MeshFilter>().sharedMesh=mesh;var renderer=node.AddComponent<MeshRenderer>();EditorUtility.CopySerialized(template,renderer);renderer.sharedMaterials=materials;
            renderer.enabled=template.enabled;renderer.forceRenderingOff=template.forceRenderingOff;
            GameObjectUtility.SetStaticEditorFlags(node,GameObjectUtility.GetStaticEditorFlags(template.gameObject));
            node.SetActive(template.gameObject.activeSelf);
            Need(JToken.DeepEquals(State(template),State(renderer)),"copied renderer state differs");return renderer;
        }
        public static void Run()=>Begin(true);
        public static void Begin(bool exitWhenDone=false)
        {
            Need(!IsRunning&&!EditorApplication.isPlayingOrWillChangePlaymode&&!EditorApplication.isCompiling,"idle Edit mode required");
            LastSucceeded=false;_exit=exitWhenDone;_deadline=EditorApplication.timeSinceStartup+180;
            CurrentReportPath="Logs/game-quality-goal/native-overview-probe-binding-"+Guid.NewGuid().ToString("N")+".json";
            _report=new JObject{["status"]="RUNNING",["scope"]="Actual source renderer context only; no pixel/production/memory/FPS acceptance",["cases"]=new JArray(),
                ["geometryOraclesRerun"]=0,["sourceMeshesOrMaterialsModified"]=false,["multiMaterialProductionAdmitted"]=false,["actualPixelsMeasured"]=false,
                ["inactiveCommitProven"]=false,["automaticShaderProbeSelectionProven"]=false,
                ["combinedMeshOrGpuVertexEqualityProven"]=false,
                ["nativeFrameWitnessScope"]="Separate Transform-only source TRS under a separately cloned original owner chain; native API matrix equality, not managed-kernel or combined-mesh/GPU vertex equality",
                ["sphericalHarmonicsScope"]="Explicit GetInterpolatedProbe query equality at the same original-group center; zero native probe count means ambient fallback, not nontrivial spatial SH coverage",
                ["reflectionPlacementScope"]="Production probe dimensions/settings; synthetic center/boundary positions in an owned preview scene, not the runtime origin"};Save();
            _setup=EditorSceneManager.GetSceneManagerSetup();_selection=Selection.objects;SceneState.Clear();
            for(int i=0;i<SceneManager.sceneCount;i++){var s=SceneManager.GetSceneAt(i);SceneState.Add((s,s.isDirty));}
            _wetHits=_uncorrectedDifferences=_pairs=_sourceCases=0;_managedVsNativeWorldMismatchObserved=false;Meshes.Clear();Materials.Clear();
            _run=Execute();EditorApplication.update+=Tick;AssemblyReloadEvents.beforeAssemblyReload+=Abort;
        }
        static void Tick()
        {try{Need(EditorApplication.timeSinceStartup<_deadline,"owned context deadline exceeded");if(_run.MoveNext()){EditorApplication.QueuePlayerLoopUpdate();return;}Finish(null);}catch(Exception error){Finish(error);}}
        static void Abort()=>Finish(new OperationCanceledException("Context probe interrupted by assembly reload"));
        static IEnumerator Execute()
        {
            Need(Hash(Prior)==PriorSHA&&Hash(Selector)==SelectorSHA&&Hash("Assets/Scripts/Game/RoaWorldLighting.cs")==LightingSHA,"prior proof/selector/lighting SHA changed");
            _prior=JObject.Parse(File.ReadAllText(Prior));Need(_prior.Value<bool>("cleanupComplete")&&_prior.Value<bool>("fullSourceBoundaryVerified")
                &&_prior.Value<string>("status")=="ACCOUNTING_COMPLETE_NO_NATIVE_RECONSTRUCTION_ADMITTED","prior exact proof incomplete");GuardInputs();
            _map=EditorSceneManager.OpenPreviewScene(KromkaLocationSceneCatalog.WorldMapScenePath);
            var map=_map.GetRootGameObjects().SelectMany(x=>x.GetComponentsInChildren<RoaUnityGlobalMapScene>(true)).Single();
            Need(map.SectorAppearances.Length==197,"current map source incomplete");
            var type=typeof(RoaPreparedSharedInstanceReconstructionProbe);var headers=(Array)type.GetMethod("ReadHeaders",PrivateStatic).Invoke(null,null);
            // The pinned selector's Job field initializers own managed collections,
            // snapshots and a clock only. SelectSources touches none of its fields;
            // no Execute/Dispose/Save or geometry-oracle path is invoked here.
            var jobType=type.GetNestedType("Job",BindingFlags.NonPublic);var selectorJob=Activator.CreateInstance(jobType,true);
            var select=jobType.GetMethod("SelectSources",PrivateInstance);Need(select!=null,"reviewed exact selector missing");
            foreach(string zone in new[]{"z_10_07","z_15_10"})
            {
                object header=headers.Cast<object>().Single(x=>(string)x.GetType().GetField("zoneId").GetValue(x)==zone);
                string location=(string)header.GetType().GetField("locationId").GetValue(header);
                _local=EditorSceneManager.OpenPreviewScene(KromkaLocationSceneCatalog.ScenePath(location));
                var local=_local.GetRootGameObjects().SelectMany(x=>x.GetComponentsInChildren<RoaUnityLocationScene>(true)).Single();
                string definition=location==zone?"../data/zones/authored/"+zone+".json":"../data/locations/"+location+".json";
                typeof(RoaWorldSurfaceBaker).GetMethod("AddPublicWorkshopPreview",PrivateStatic).Invoke(null,new object[]{local,JObject.Parse(File.ReadAllText(definition))});
                var sources=(List<MeshRenderer>)select.Invoke(selectorJob,new[]{header,(object)local,_local});
                var expected=((JArray)_prior["sourceSelections"]).Single(x=>x.Value<string>("zone")==zone);
                Need(sources.Count==expected.Value<int>("selectedSourceRenderers"),"unchanged selector source count differs");
                var owner=map.SectorAppearances.Single(x=>x.name==zone+"_LocalAppearance");
                var accepted=owner.GetComponentsInChildren<MeshRenderer>(true).Where(x=>x.transform.parent==owner.transform&&x.name.StartsWith("SectorArchitecture_",StringComparison.Ordinal)).ToArray();
                var eligible=sources.Where(x=>x.GetComponent<MeshFilter>().sharedMesh!=null&&AssetDatabase.GetAssetPath(x.GetComponent<MeshFilter>().sharedMesh).StartsWith("Assets/Synty/",StringComparison.Ordinal)).ToArray();
                foreach(int submeshes in new[]{1,2})
                {
                    var source=eligible.FirstOrDefault(x=>x.GetComponent<MeshFilter>().sharedMesh.subMeshCount==submeshes&&x.sharedMaterials.Length==submeshes
                        &&x.sharedMaterials.All(m=>m!=null&&accepted.Count(a=>a.sharedMaterials.Length==1&&a.sharedMaterial==m)==1));
                    Need(source!=null,"missing actual selected "+submeshes+"-submesh native fixture: "+zone);_sourceCases++;
                    Mesh mesh=source.GetComponent<MeshFilter>().sharedMesh;Remember(mesh);foreach(var material in source.sharedMaterials)Remember(material);
                    var sourceMatrix=source.transform.localToWorldMatrix;var sourceMaterials=source.sharedMaterials;
                    foreach(var material in sourceMaterials.Distinct())
                    {
                        var original=accepted.Single(x=>x.sharedMaterials.Length==1&&x.sharedMaterial==material);Remember(original.GetComponent<MeshFilter>().sharedMesh);Remember(material);_pairs++;
                        var group=((JArray)((JArray)_prior["zones"]).Single(x=>x.Value<string>("zone")==zone)["groups"]).Single(x=>x.Value<string>("savedRenderer")==original.name);
                        Need(group.Value<bool>("oracleFullRawEqual"),"selected accepted group lacks prior exact geometry proof");
                        Need(original.lightProbeUsage==LightProbeUsage.BlendProbes&&original.reflectionProbeUsage==ReflectionProbeUsage.BlendProbes
                            &&original.probeAnchor==null&&original.lightProbeProxyVolumeOverride==null&&!original.isPartOfStaticBatch
                            &&!original.HasPropertyBlock()&&original.additionalVertexStreams==null
                            &&original.gameObject.activeInHierarchy&&original.enabled&&!original.forceRenderingOff
                            &&GameObjectUtility.GetStaticEditorFlags(original.gameObject)==0&&original.shadowCastingMode==ShadowCastingMode.Off
                            &&original.lightmapIndex==-1&&original.realtimeLightmapIndex==-1
                            &&Same(original.localBounds,original.GetComponent<MeshFilter>().sharedMesh.bounds),"unsupported original spatial state");
                        _working=EditorSceneManager.NewPreviewScene();
                        var epoch=Own(new GameObject("Owned map transform epoch"));SceneManager.MoveGameObjectToScene(epoch,_working);
                        var frame=CloneChain(original.transform.parent,epoch.transform);
                        Need(Same(frame.localToWorldMatrix,original.transform.parent.localToWorldMatrix)
                            &&frame.gameObject.activeInHierarchy==original.transform.parent.gameObject.activeInHierarchy,"cloned original owner frame/activation differs");
                        var saved=Leaf(original,original.GetComponent<MeshFilter>().sharedMesh,original.sharedMaterials,frame,original.transform.localPosition,original.transform.localRotation,original.transform.localScale);
                        Need(Same(saved.localToWorldMatrix,original.localToWorldMatrix)&&Same(saved.bounds,original.bounds),"original exact world frame was not reproduced");
                        var candidate=Leaf(original,mesh,sourceMaterials,frame,source.transform.position,source.transform.rotation,source.transform.lossyScale);
                        var unbound=Leaf(original,mesh,sourceMaterials,frame,source.transform.position,source.transform.rotation,source.transform.lossyScale);
                        // Root anchor avoids a world->local->world roundtrip under a rotated map epoch.
                        var anchor=Own(new GameObject("Owned original-group probe anchor"));SceneManager.MoveGameObjectToScene(anchor,_working);
                        var authoredPosition=source.transform.position;var authoredRotation=source.transform.rotation;var authoredScale=source.transform.lossyScale;
                        var authoredLocalMatrix=Matrix4x4.TRS(authoredPosition,authoredRotation,authoredScale);
                        // Independently reconstruct the exact producer's native TRS without Leaf(), a renderer or geometry.
                        var witnessFrame=CloneChain(original.transform.parent,epoch.transform);
                        var witnessNode=Own(new GameObject("Independent native source TRS-only witness"));SceneManager.MoveGameObjectToScene(witnessNode,_working);
                        var nativeWitness=witnessNode.transform;nativeWitness.SetParent(witnessFrame,false);
                        nativeWitness.localPosition=source.transform.position;nativeWitness.localRotation=source.transform.rotation;nativeWitness.localScale=source.transform.lossyScale;
                        Need(witnessFrame!=frame&&nativeWitness.parent==witnessFrame&&witnessNode.GetComponents<Component>().Length==1,
                            "native witness must use a separate owner chain and Transform only");
                        var cube=Own(new Cubemap(1,TextureFormat.RGBA32,false));for(int f=0;f<6;f++)cube.SetPixels(new[]{new Color(.3f,.4f,.5f,1)},(CubemapFace)f);cube.Apply(false,false);
                        var wetNode=Own(new GameObject("Owned runtime wet reflection context"));SceneManager.MoveGameObjectToScene(wetNode,_working);var wet=wetNode.AddComponent<ReflectionProbe>();
                        wet.mode=ReflectionProbeMode.Custom;wet.customBakedTexture=cube;wet.importance=10;wet.boxProjection=false;wet.blendDistance=0;wet.size=new Vector3(4000,3,4000);wet.center=new Vector3(0,RoaWorldLighting.WetReflectionTop-1.5f,0);wet.intensity=1;
                        for(int e=0;e<2;e++)
                        {
                            if(e==1){var old=candidate.bounds;epoch.transform.SetPositionAndRotation(new Vector3(17,4,-11),Quaternion.Euler(0,23,0));Need(Same(candidate.bounds,old)&&!Same(candidate.bounds,saved.bounds),"world-bounds override unexpectedly tracked the transformed map frame");}
                            // Native Transform is the strict frame oracle. Managed Matrix4x4 multiplication is
                            // retained as a diagnostic because its kernel has an observed last-bit difference.
                            var managedWorld=frame.localToWorldMatrix*authoredLocalMatrix;
                            var managedCombine=frame.worldToLocalMatrix*managedWorld;
                            var nativeWorld=nativeWitness.localToWorldMatrix;
                            var nativeCombine=witnessFrame.worldToLocalMatrix*nativeWorld;
                            var actualCombine=frame.worldToLocalMatrix*candidate.localToWorldMatrix;
                            bool managedWorldEqual=Same(managedWorld,nativeWorld);
                            if(!managedWorldEqual)_managedVsNativeWorldMismatchObserved=true;
                            var matrixWitness=new JObject {["zone"]=zone,["source"]=source.name,["mesh"]=mesh.name,["savedGroup"]=original.name,["epoch"]=e,
                                ["authoredPositionBits"]=Components(authoredPosition),["authoredRotationBits"]=Components(authoredRotation),["authoredScaleBits"]=Components(authoredScale),
                                ["candidatePositionBits"]=Components(candidate.transform.localPosition),["candidateRotationBits"]=Components(candidate.transform.localRotation),
                                ["candidateScaleBits"]=Components(candidate.transform.localScale),["nativeWitnessPositionBits"]=Components(nativeWitness.localPosition),
                                ["nativeWitnessRotationBits"]=Components(nativeWitness.localRotation),["nativeWitnessScaleBits"]=Components(nativeWitness.localScale),
                                ["authoredLocalMatrixBits"]=MatrixBits(authoredLocalMatrix),["managedWorldMatrixBits"]=MatrixBits(managedWorld),
                                ["actualWorldMatrixBits"]=MatrixBits(candidate.localToWorldMatrix),["nativeExpectedWorldMatrixBits"]=MatrixBits(nativeWorld),
                                ["managedCombineFrameBits"]=MatrixBits(managedCombine),["actualCombineFrameBits"]=MatrixBits(actualCombine),
                                ["nativeExpectedCombineFrameBits"]=MatrixBits(nativeCombine),
                                ["managedVsNativeWorldBitEquality"]=managedWorldEqual,["managedVsNativeCombineBitEquality"]=Same(managedCombine,nativeCombine),
                                ["managedVsNativeWorldDifferences"]=MatrixDifferences(managedWorld,nativeWorld),
                                ["managedVsNativeCombineDifferences"]=MatrixDifferences(managedCombine,nativeCombine)};
                            _report["currentMatrixWitness"]=matrixWitness;_report["managedVsNativeWorldBitMismatchObserved"]=_managedVsNativeWorldMismatchObserved;Save();
                            Need(Same(witnessFrame.localToWorldMatrix,frame.localToWorldMatrix)
                                &&Same(witnessFrame.worldToLocalMatrix,frame.worldToLocalMatrix)
                                &&witnessFrame.gameObject.activeInHierarchy==frame.gameObject.activeInHierarchy
                                &&Same(candidate.transform.localPosition,authoredPosition)&&Same(candidate.transform.localRotation,authoredRotation)
                                &&Same(candidate.transform.localScale,authoredScale)&&Same(nativeWitness.localPosition,authoredPosition)
                                &&Same(nativeWitness.localRotation,authoredRotation)&&Same(nativeWitness.localScale,authoredScale)
                                &&Same(candidate.localToWorldMatrix,nativeWorld)&&Same(actualCombine,nativeCombine)
                                &&Same(unbound.localToWorldMatrix,nativeWorld),"candidate authored components/independent native world/CombineFrame differ before binding");
                            Bounds bounds=saved.bounds;anchor.transform.position=bounds.center;candidate.probeAnchor=anchor.transform;candidate.bounds=bounds;
                            Need(Same(candidate.bounds,bounds)&&Same(candidate.probeAnchor.position,bounds.center)&&candidate.lightProbeUsage==saved.lightProbeUsage&&candidate.reflectionProbeUsage==saved.reflectionProbeUsage,"spatial binding differs");
                            for(int weather=0;weather<3;weather++)
                            {
                                wet.enabled=weather!=0;wet.transform.position=new Vector3(bounds.center.x,bounds.center.y+(weather==2?-.049f:1.45f),bounds.center.z);
                                // Permit native Editor/probe systems to synchronize;
                                // this is not Camera.Render and creates no pixels.
                                yield return null;yield return null;
                                var a=Probes(saved,wet);var b=Probes(candidate,wet);var c=Probes(unbound,wet);
                                Need(JToken.DeepEquals(a,b),"saved/native closest reflection probe IDs or exact weights differ");
                                var sha=SH(bounds.center,saved);var shb=SH(candidate.probeAnchor.position,candidate);Need(JToken.DeepEquals(sha,shb),"native interpolated SH differs at original anchor");
                                bool hit=a.Any(x=>x.Value<bool>("wet"));if(hit)_wetHits++;if(!JToken.DeepEquals(a,c))_uncorrectedDifferences++;
                                ((JArray)_report["cases"]).Add(new JObject{["zone"]=zone,["source"]=source.name,["mesh"]=mesh.name,["submeshCount"]=submeshes,["savedGroup"]=original.name,
                                    ["epoch"]=e,["weather"]=weather,["weatherPlacement"]=weather==0?"dry-disabled":weather==1?"synthetic-wet-center":"synthetic-wet-boundary",
                                    ["worldBounds"]=Box(bounds),["matrixWitness"]=matrixWitness.DeepClone(),["probeIdsAndWeights"]=a,["unboundProbeIdsAndWeights"]=c,["sphericalHarmonicBits"]=sha,
                                    ["nativeLightProbeCount"]=LightmapSettings.lightProbes==null?0:LightmapSettings.lightProbes.count,
                                    ["nontrivialLightProbeFieldCovered"]=LightmapSettings.lightProbes!=null&&LightmapSettings.lightProbes.count>0,
                                    ["wetObserved"]=hit,["productionAdmission"]=false});Save();
                            }
                        }
                        Need(Same(source.transform.localToWorldMatrix,sourceMatrix)&&source.sharedMaterials.SequenceEqual(sourceMaterials),"actual local source renderer was changed");
                        DestroyOwned();EditorSceneManager.ClosePreviewScene(_working);_working=default;GuardInputs();
                    }
                }
                EditorSceneManager.ClosePreviewScene(_local);_local=default;
            }
            Need(_sourceCases==4&&_pairs>=4&&_wetHits>0&&_uncorrectedDifferences>0,"context fixture did not observe actual wet selection and an unbound spatial counterexample");
            _report["sourceCases"]=_sourceCases;_report["originalGroupPairs"]=_pairs;_report["wetSelectionObservations"]=_wetHits;_report["uncorrectedSelectionDifferences"]=_uncorrectedDifferences;
        }
        static void DestroyOwned(){for(int i=Owned.Count-1;i>=0;i--)if(Owned[i]!=null)Object.DestroyImmediate(Owned[i]);Owned.Clear();}
        static void Finish(Exception failure)
        {
            if(_run==null)return;EditorApplication.update-=Tick;AssemblyReloadEvents.beforeAssemblyReload-=Abort;
            (_run as IDisposable)?.Dispose();_run=null;
            try{DestroyOwned();if(_working.IsValid())EditorSceneManager.ClosePreviewScene(_working);if(_local.IsValid())EditorSceneManager.ClosePreviewScene(_local);if(_map.IsValid())EditorSceneManager.ClosePreviewScene(_map);
                if(_prior!=null)GuardInputs();var now=EditorSceneManager.GetSceneManagerSetup();Need(now.Length==_setup.Length&&now.Select((x,i)=>x.path==_setup[i].path&&x.isActive==_setup[i].isActive&&x.isLoaded==_setup[i].isLoaded).All(x=>x)
                    &&Selection.objects.SequenceEqual(_selection)&&SceneState.All(x=>x.scene.IsValid()&&x.scene.isLoaded&&x.scene.isDirty==x.dirty),"original Editor scene state changed");}
            catch(Exception cleanup){failure=failure==null?cleanup:new AggregateException(failure,cleanup);}
            LastSucceeded=failure==null;_report["status"]=LastSucceeded?"PASS_NATIVE_PROBE_CONTEXT_ONLY":"FAIL";_report["finishedUtc"]=DateTime.UtcNow.ToString("o");
            if(failure!=null){_report["error"]=failure.ToString();Debug.LogException(failure);}Save();
            Meshes.Clear();Materials.Clear();_prior=null;_map=_local=_working=default;
            if(_exit)EditorApplication.Exit(LastSucceeded?0:1);
        }
    }
}
#endif
