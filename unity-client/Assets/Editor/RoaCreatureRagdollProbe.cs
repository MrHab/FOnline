#if UNITY_EDITOR
// Candidate only. Copy into Assets/Editor only after the running Unity probe
// ends, then invoke -executeMethod RealmOfAshes.EditorTools.RoaCreatureRagdollProbe.RunBatch.
// This file has not itself passed a native Unity run.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using GLTFast;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Debug = UnityEngine.Debug;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    [InitializeOnLoad]
    public static class RoaCreatureRagdollProbe
    {
        const string Key="Roa.CreatureRagdollProbe";
        const int FloorLayer=30, WallLayer=29;
        static readonly string[] Scenarios={"ground","slope","stairs","wall"};
        static string Root=>Path.GetFullPath(Path.Combine(Application.dataPath,"../.."));
        static string Output=>Path.Combine(Root,"art/reviews/creature-ragdoll");
        static readonly RaycastHit[] Hits=new RaycastHit[24];
        static readonly List<Object> Owned=new List<Object>();
        static JObject Training;
        static string TrainingPath;
        sealed class SkinReference
        {
            public SkinnedMeshRenderer skin;
            public Mesh originalAsset;
            public SkinQuality originalQuality;
            public Vector3[] authored,handoff;
            public int[] triangles;
            public Matrix4x4 referenceMatrix,handoffReferenceMatrix,canonicalFromSource;
        }
        sealed class Actor
        {
            public string species,scenario;
            public GameObject root,model;
            public Animation animation;
            public RoaCorpseGrounding grounding;
            public RoaHybridRagdoll.Profile profile;
            public readonly List<SkinReference> skins=new List<SkinReference>();
            public Vector3 position,scale;
            public Quaternion rotation;
            public bool isolationSeen,blendSeen,handoffCaptured,reactivatedDuringFall;
            public float maximumAuthorityDrift,maximumAuthorityAngle,maximumAuthorityScale;
            public float aliveHeight,wallFace=float.NaN;
            public int defaultBodies,defaultColliders;
            public bool stress;
            public readonly JArray samples=new JArray(),shapes=new JArray();
            public readonly Queue<ObservedPose> observed=new Queue<ObservedPose>();
            public Mesh motionMesh;
        }
        sealed class ObservedPose { public float seconds;public Vector3[] vertices; }
        static RoaCreatureRagdollProbe()
        {
            EditorApplication.playModeStateChanged+=state=>
            {
                if(state==PlayModeStateChange.EnteredPlayMode && SessionState.GetBool(Key,false))RunPlay();
                if(state==PlayModeStateChange.EnteredEditMode && SessionState.GetBool(Key+".Finished",false))RestoreEditor();
            };
        }
        [MenuItem("Realm of Ashes/Checks/All creature hybrid deaths")]
        public static void RunBatch()
        {
            if(EditorApplication.isPlayingOrWillChangePlaymode)throw new InvalidOperationException("Exit Play Mode first");
            foreach(SceneSetup setup in EditorSceneManager.GetSceneManagerSetup())
                if(setup.isLoaded && !string.IsNullOrEmpty(setup.path) && SceneManager.GetSceneByPath(setup.path).isDirty)
                    throw new InvalidOperationException("Save open scenes first");
            Directory.CreateDirectory(Output);
            SessionState.SetString(Key+".Scenes",JsonConvert.SerializeObject(EditorSceneManager.GetSceneManagerSetup()));
            SessionState.SetString(Key+".StartScene",AssetDatabase.GetAssetPath(EditorSceneManager.playModeStartScene));
            SessionState.SetBool(Key,true);SessionState.SetBool(Key+".Finished",false);
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene,NewSceneMode.Single);
            EditorSceneManager.playModeStartScene=null;EditorApplication.EnterPlaymode();
        }
        static void RestoreEditor()
        {
            SessionState.SetBool(Key+".Finished",false);
            try
            {
                var saved=JsonConvert.DeserializeObject<SceneSetup[]>(SessionState.GetString(Key+".Scenes","[]"));
                if(saved!=null && saved.Length>0)EditorSceneManager.RestoreSceneManagerSetup(saved);
                EditorSceneManager.playModeStartScene=AssetDatabase.LoadAssetAtPath<SceneAsset>(SessionState.GetString(Key+".StartScene",""));
            }
            finally{if(Application.isBatchMode)EditorApplication.Exit(SessionState.GetInt(Key+".Code",1));}
        }
        static void Require(bool ok,string message){if(!ok)throw new InvalidOperationException(message);}
        static string Hash(byte[] bytes)
        {using(var hash=SHA256.Create())return BitConverter.ToString(hash.ComputeHash(bytes)).Replace("-","").ToLowerInvariant();}
        static JArray V(Vector3 p)=>new JArray(p.x,p.y,p.z);
        static JToken Finite(float value)=>float.IsNaN(value)||float.IsInfinity(value)?JValue.CreateNull():new JValue(value);
        static void Check(JArray issues,bool valid,string message){if(!valid)issues.Add(message);}
        static void Save(JObject report)
        {report["updatedAt"]=DateTime.UtcNow.ToString("o");File.WriteAllText(Path.Combine(Output,"report.json"),report.ToString());}
        static async Task NextFrame()
        {
            int start=Time.frameCount;var timer=Stopwatch.StartNew();
            while(Time.frameCount==start)
            {
                if(!EditorApplication.isPlaying)throw new OperationCanceledException("Play Mode ended");
                if(timer.Elapsed.TotalSeconds>15)throw new TimeoutException("Unity frame did not advance");
                await Task.Delay(5);
            }
        }
        static async Task Frames(int count)
        {for(int i=0;i<count;i++)await NextFrame();}
        static int MainBodies()
        {
            int count=0;foreach(var body in Object.FindObjectsByType<Rigidbody>(FindObjectsSortMode.None))
                if(body.gameObject.scene.GetPhysicsScene().Equals(Physics.defaultPhysicsScene))count++;
            return count;
        }
        static int MainColliders()
        {
            int count=0;foreach(var collider in Object.FindObjectsByType<Collider>(FindObjectsSortMode.None))
                if(collider.gameObject.scene.GetPhysicsScene().Equals(Physics.defaultPhysicsScene))count++;
            return count;
        }
        static void Authority(Actor actor)
        {
            actor.maximumAuthorityDrift=Mathf.Max(actor.maximumAuthorityDrift,Vector3.Distance(actor.position,actor.root.transform.position));
            actor.maximumAuthorityAngle=Mathf.Max(actor.maximumAuthorityAngle,Quaternion.Angle(actor.rotation,actor.root.transform.rotation));
            actor.maximumAuthorityScale=Mathf.Max(actor.maximumAuthorityScale,Vector3.Distance(actor.scale,actor.root.transform.localScale));
        }
        static async void RunPlay()
        {
            SessionState.SetBool(Key,false);float previousCaptureDelta=Time.captureDeltaTime;
            bool previousExperimental=RoaHybridRagdoll.AllowExperimentalSkin;
            bool previousCandidate=RoaHybridRagdoll.AllowCandidateSkin;
            RoaHybridRagdoll.AllowExperimentalSkin=Array.IndexOf(Environment.GetCommandLineArgs(),"-roaCorpseExperimentalSkin")>=0;
            RoaHybridRagdoll.AllowCandidateSkin=Array.IndexOf(Environment.GetCommandLineArgs(),"-roaCorpseCandidateSkin")>=0;
            var cases=new JArray();var issues=new JArray();
            var report=new JObject{["status"]="RUNNING",["mode"]="Native Unity Play Mode; sequential real creature skins and isolated PhysX",
                ["runId"]=Guid.NewGuid().ToString("N"),["startedAt"]=DateTime.UtcNow.ToString("o"),["cases"]=cases,["issues"]=issues,
                ["captureStepSeconds"]=1f/60f,["gates"]=new JObject{["skinEdgeMinimumMetres"]=.02f,["authoredRestStretchExclusiveMaximum"]=2f,["handoffStretch"]= "diagnostic only; compressed prefix may unfold without stretching authored geometry",
                    ["jointErrorMetres"]=.01f,["initialAnchorErrorMetres"]=.001f,["boneLengthErrorMetres"]=.015f,
                    ["angularExcessDegrees"]=1f,["speedMetresPerSecond"]=.18f,["handoffSurfaceErrorMetres"]=.0001f,
                    ["anatomicalPenetrationMetres"]=.025f,["visibleFloorAndWallPenetrationMetres"]=.10f,
                    ["frozenVertexDriftMetres"]=.015f},
                ["limitations"]=new JArray("Static images do not validate transition smoothness.","Visible floor/wall gate retains the existing creature probe 10cm tolerance; detailed gaps are reported, not hidden.",
                    "Normal falls and angular stress are separate; stress snapshots are held out of authoring fits.")};
            var unityErrors=new JArray();report["unityErrors"]=unityErrors;
            Application.LogCallback log=(condition,stack,type)=>
            {if(type==LogType.Error || type==LogType.Exception || type==LogType.Assert)unityErrors.Add(new JObject{["type"]=type.ToString(),["message"]=condition,["stack"]=stack});};
            Application.logMessageReceived+=log;
            Save(report);
            try
            {
                Time.captureDeltaTime=1f/60f;
                string recipePath=Path.Combine(Root,"art/models/creature-ragdoll/profiles.json");
                var recipe=JObject.Parse(File.ReadAllText(recipePath));report["recipeSHA256"]=Hash(File.ReadAllBytes(recipePath));
                var resource=Resources.Load<TextAsset>("RealmOfAshes/CreatureRagdolls");
                Require(resource!=null,"Install candidate CreatureRagdolls resource before running");
                report["runtimeCatalogSHA256"]=Hash(Encoding.UTF8.GetBytes(resource.text));
                Camera camera=CreateStage(out Collider wall);
                string speciesFilter=Argument("-roaCreatureSpecies");
                string scenarioFilter=Argument("-roaCorpseScenario");
                if(!string.IsNullOrEmpty(scenarioFilter))Require(Array.IndexOf(Scenarios,scenarioFilter)>=0,"Unknown scenario filter");
                report["scenarioFilter"]=scenarioFilter;
                foreach(JObject species in recipe["profiles"])
                {
                    string id=species["id"].Value<string>();if(!string.IsNullOrEmpty(speciesFilter) && id!=speciesFilter)continue;string key=species["modelKeys"][0].Value<string>();
                    var profile=RoaHybridRagdoll.Find(id);Require(profile!=null,"Missing runtime profile "+id);
                    Require(RoaHybridRagdoll.ForModel(key)?.id==id,"Runtime model routing mismatch: "+key);
                    string url=RoaEnemyModels.Url(key);Require(!string.IsNullOrEmpty(url),"Missing actual model URL: "+key);
                    string asset=Path.GetFullPath(Path.Combine(Root,"public",url.TrimStart('/')));
                    Require(asset==Path.GetFullPath(Path.Combine(Root,species["source"].Value<string>())),"Published model differs from frozen recipe: "+id);
                    string sourceHash=Hash(File.ReadAllBytes(asset));Require(sourceHash==species["sourceSHA256"].Value<string>(),"Source SHA mismatch: "+id);
                    Training=new JObject{["schema"]="roa-corpse-training-1",["species"]=id,["sourceSHA256"]=sourceHash,["source"]=species["source"].DeepClone(),["profile"]=JObject.Parse(JsonUtility.ToJson(profile)),["meshes"]=new JArray()};
                    TrainingPath=Path.Combine(Root,"unity-client/Library/creature-skin-training-"+id+".json");
                    var import=new GltfImport(deferAgent:new UninterruptedDeferAgent());
                    try
                    {
                        Require(await RoaEnemyModels.LoadAuthoredSkin(import,new Uri(asset).AbsoluteUri,new ImportSettings{AnimationMethod=AnimationMethod.Legacy}),"Import failed: "+id);
                        Directory.CreateDirectory(Path.Combine(Output,id));
                        for(int scene=0;scene<Scenarios.Length;scene++)for(int phase=0;phase<2;phase++)
                        {
                            if(!string.IsNullOrEmpty(scenarioFilter) && Scenarios[scene]!=scenarioFilter)continue;
                            report["progress"]=id+":"+Scenarios[scene]+(phase==1?":stress":"");Save(report);
                            JObject result;
                            try{result=await RunCase(import,profile,id,key,Scenarios[scene],scene,camera,wall,phase==1);}
                            catch(Exception error){result=new JObject{["species"]=id,["scenario"]=Scenarios[scene],["status"]="FAIL",["error"]=error.ToString()};}
                            result["sourceUrl"]=url;result["sourceSHA256"]=sourceHash;cases.Add(result);
                            if(result["status"]?.Value<string>()!="PASS")issues.Add(id+":"+Scenarios[scene]+" failed; inspect case issues/error");
                            Save(report);
                        }
                    }
                    finally{import.Dispose();}
                }
                report["expectedCases"]=(string.IsNullOrEmpty(speciesFilter)?((JArray)recipe["profiles"]).Count:1)*(string.IsNullOrEmpty(scenarioFilter)?8:2);
                Check(issues,cases.Count==(int)report["expectedCases"],"Incomplete case count");
                Check(issues,RoaHybridRagdoll.ActiveCount==0,"Physics slots leaked at end");
                Check(issues,unityErrors.Count==0,"Unity logged errors/exceptions during probe");
                report["status"]=issues.Count==0?"PASS":"FAIL";
            }
            catch(Exception error){report["status"]="FAIL";report["error"]=error.ToString();Debug.LogException(error);}
            finally
            {
                Time.captureDeltaTime=previousCaptureDelta;
                RoaHybridRagdoll.AllowExperimentalSkin=previousExperimental;
                RoaHybridRagdoll.AllowCandidateSkin=previousCandidate;
                Application.logMessageReceived-=log;
                foreach(var owned in Owned)if(owned!=null)Object.Destroy(owned);Owned.Clear();
                report["at"]=DateTime.UtcNow.ToString("o");Save(report);
                SessionState.SetInt(Key+".Code",report["status"]?.Value<string>()=="PASS"?0:1);
                SessionState.SetBool(Key+".Finished",true);EditorApplication.ExitPlaymode();
            }
        }
        static async Task<JObject> RunCase(GltfImport import,RoaHybridRagdoll.Profile profile,string species,string modelKey,string scenario,int scene,Camera camera,Collider wall,bool stress)
        {
            string capture=scenario+(stress?"-stress":"");
            var issues=new JArray();var result=new JObject{["species"]=species,["scenario"]=scenario,["stress"]=stress,["issues"]=issues,["profile"]=JObject.Parse(JsonUtility.ToJson(profile))};
            Actor actor=null;
            try
            {
                float x=scene*14;float ground=scene==1?.05f+3*Mathf.Tan(12*Mathf.Deg2Rad):scene==2?.8f:0;
                actor=new Actor{species=species,scenario=scenario,profile=profile,stress=stress,root=new GameObject(species+":"+capture)};
                actor.root.transform.position=new Vector3(x,ground+.025f,0);
                var authority=actor.root.AddComponent<Rigidbody>();authority.isKinematic=true;authority.useGravity=false;
                var authorityCollider=actor.root.AddComponent<CapsuleCollider>();authorityCollider.radius=.08f;authorityCollider.height=.25f;authorityCollider.isTrigger=true;
                actor.model=new GameObject("EnemyModel:"+modelKey);actor.model.transform.SetParent(actor.root.transform,false);
                Require(await import.InstantiateMainSceneAsync(actor.model.transform),"Instantiation failed");
                RoaEnemyModels.RestoreApprovedScale(modelKey,actor.model.transform);
                actor.animation=actor.model.GetComponentInChildren<Animation>(true);
                Require(actor.animation!=null && actor.animation["idle"]!=null && actor.animation["death"]!=null,"Missing required idle/death animation");
                actor.animation.cullingType=AnimationCullingType.AlwaysAnimate;actor.animation.wrapMode=WrapMode.Loop;
                actor.animation.Play("idle",PlayMode.StopAll);actor.animation["idle"].time=.1f;actor.animation.Sample();
                foreach(var skin in actor.model.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                {
                    skin.updateWhenOffscreen=true;if(!skin.enabled || !skin.gameObject.activeInHierarchy)continue;
                    Mesh mesh=RoaCorpseMeshes.Readable(skin.sharedMesh);Require(mesh!=null && mesh.isReadable,"No readable authored surface: "+skin.name);
                    actor.skins.Add(new SkinReference{skin=skin,originalAsset=skin.sharedMesh,originalQuality=skin.quality,
                        authored=mesh.vertices,triangles=mesh.triangles,referenceMatrix=RoaCorpseBindFrames.WorldFrame(skin),handoffReferenceMatrix=skin.transform.localToWorldMatrix,canonicalFromSource=actor.root.transform.worldToLocalMatrix*RoaCorpseBindFrames.WorldFrame(skin)});
                }
                Require(actor.skins.Count>0,"No visible skins");
                actor.grounding=actor.model.AddComponent<RoaCorpseGrounding>();actor.grounding.ConfigureHybrid(profile.id,stress?Vector3.left:Vector3.back);
                await Frames(3);
                Bounds alive=Surface(actor,out _,out _,out _);actor.aliveHeight=alive.size.y;
                result["aliveBoundsSize"]=V(alive.size);

                if(scene==3)
                {actor.wallFace=alive.min.z-.08f;wall.transform.position=new Vector3(x,1.6f,actor.wallFace-.15f);}
                Physics.SyncTransforms();
                Frame(camera,alive,new Vector3(5,3,-8));await Frames(3);
                actor.position=actor.root.transform.position;actor.rotation=actor.root.transform.rotation;actor.scale=actor.root.transform.localScale;
                actor.defaultBodies=MainBodies();actor.defaultColliders=MainColliders();
                result["authorityStart"]=V(actor.position);result["aliveHeight"]=actor.aliveHeight;
                actor.grounding.SetDead(true,actor.animation,actor.root.transform);
                actor.animation.Play("death",PlayMode.StopAll);actor.animation["death"].time=0;actor.animation["death"].speed=1;actor.animation["death"].wrapMode=WrapMode.ClampForever;
                var timer=Stopwatch.StartNew();int sampled=0;bool hooked=false,perturbed=false;
                for(int frame=0;frame<780 && timer.Elapsed.TotalSeconds<45;frame++)
                {
                    actor.grounding.PreparePose(Vector3.zero);await NextFrame();Authority(actor);
                    var hybrid=actor.grounding.Hybrid;
                    if(hybrid==null || !hybrid.Started)continue;
                    if(stress && !perturbed && hybrid.SimulatedSeconds>.2f)
                    {
                        for(int s=0;s<SceneManager.sceneCount;s++)
                        {
                            Scene physical=SceneManager.GetSceneAt(s);if(!physical.isLoaded || !physical.name.StartsWith("CorpsePhysics:"))continue;
                            foreach(var root in physical.GetRootGameObjects())foreach(var body in root.GetComponentsInChildren<Rigidbody>())
                                body.angularVelocity+=new Vector3(1.1f,.7f,-1.3f);
                        }
                        perturbed=true;
                    }
                    actor.isolationSeen|=hybrid.Isolated;actor.blendSeen|=hybrid.Blending;
                    if(hybrid.OwnsPose && !hybrid.Blending && hybrid.SimulatedSeconds>=2.7f)ObserveSurface(actor);
                    if(!hooked){hybrid.ContactProbe=(bone,shape)=>actor.shapes.Add(ContactShape(bone,shape));hooked=true;}
                    if(!actor.handoffCaptured)
                    {
                        foreach(var reference in actor.skins)
                        {
                            var handoff=hybrid.HandoffCorpseVertices(reference.skin);
                            Require(handoff!=null && handoff.Length==reference.authored.Length,"Missing exact pre-pivot handoff reference");
                            reference.handoff=(Vector3[])handoff.Clone();
                        }
                        actor.handoffCaptured=true;
                    }
                    if(sampled<3 && hybrid.SimulatedSeconds>=(sampled==0?.5f:sampled==1?1f:2f))
                    {actor.samples.Add(new JObject{["seconds"]=hybrid.SimulatedSeconds,["skin"]=Stretch(actor)});CaptureTraining(actor,"motion");sampled++;}
                    if(!actor.reactivatedDuringFall && hybrid.SimulatedSeconds>.55f && !hybrid.Settled)
                    {actor.root.SetActive(false);await Frames(3);actor.root.SetActive(true);actor.reactivatedDuringFall=true;}
                    if(hybrid.Settled)break;
                }
                var h=actor.grounding.Hybrid;Require(h!=null && h.Started,"Hybrid did not start; fallback is not acceptance");
                Require(actor.handoffCaptured,"Handoff surface was not captured");
                Bounds fallen=Surface(actor,out float gap,out float wallGap,out JObject lowest);JObject stretch=Stretch(actor);CaptureTraining(actor,"normal");
                result["bodies"]=h.BodyCount;result["seconds"]=h.SimulatedSeconds;result["settled"]=h.Settled;
                result["joints"]=new JObject{["initialAnchorError"]=h.InitialAnchorError,["initialAngles"]=JArray.FromObject(h.InitialAngles),["maximumAnchorError"]=h.MaximumJointError,
                    ["maximumBoneLengthError"]=h.MaximumBoneLengthError,["maximumAngularExcess"]=h.MaximumAngularExcess,["angles"]=JArray.FromObject(h.Angles),["parents"]=JArray.FromObject(h.InitialJointParents())};
                result["contact"]=new JObject{["supportContacts"]=h.SupportContacts,["supports"]=JArray.FromObject(h.Supports),["shapes"]=actor.shapes,
                    ["environmentColliders"]=h.EnvironmentColliderCount,["anatomicalPenetration"]=h.AnatomicalPenetration,["tailPenetration"]=h.TailPenetration,
                    ["tailBodyPairs"]=h.TailCollisionPairs,["minimumVisibleFloorGap"]=Finite(gap),["minimumVisibleWallGap"]=Finite(wallGap),["lowestVertex"]=lowest};
                result["massProperties"]=JArray.FromObject(h.Masses);result["skin"]=stretch;result["movingSamples"]=actor.samples;
                result["finalSpeed"]=h.MaximumSpeed;result["fastestPart"]=h.FastestPart;
                result["restWindowSeconds"]=h.RestWindowSeconds;result["restWindowDrift"]=h.RestWindowDrift;
                result["skinRebindError"]=h.SkinRebindError;result["corpseSkins"]=h.ReboundSkinCount;
                result["isolationSeen"]=actor.isolationSeen;result["blendSeen"]=actor.blendSeen;
                result["authorityMaximumPositionDrift"]=actor.maximumAuthorityDrift;result["authorityMaximumAngle"]=actor.maximumAuthorityAngle;result["authorityMaximumScaleDrift"]=actor.maximumAuthorityScale;
                Check(issues,h.BodyCount==profile.parts.Length,"Incomplete physical skeleton");Check(issues,h.Settled,"Body did not freeze; timeout/fallback is not accepted");
                Check(issues,actor.isolationSeen,"No isolated physics scene observed");Check(issues,actor.blendSeen,"No physical blend observed");
                Check(issues,actor.reactivatedDuringFall,"During-fall reactivation did not run");
                Check(issues,h.MaximumJointError<.01f,"Joint anchor separation exceeds1cm");Check(issues,h.InitialAnchorError<.001f,"Initial anchors exceed1mm");
                Check(issues,h.MaximumBoneLengthError<.015f,"Bone length changed >1.5cm");Check(issues,h.MaximumAngularExcess<1f,"Anatomical angle excess >=1degree");
                ObservedRest(actor,out float observedSeconds,out float observedDrift);
                Check(issues,h.MaximumSpeed<.18f || (observedSeconds>=.35f && observedDrift<.015f),
                    "Freeze retained visible movement: neither low speed nor a stable observed surface window");
                result["visibleRestWindow"]=new JObject{["seconds"]=observedSeconds,["maximumVertexDriftMetres"]=Finite(observedDrift),["samples"]=actor.observed.Count};
                Check(issues,h.SkinRebindError<.0001f,"Handoff changed visible surface");
                Check(issues,h.EnvironmentColliderCount>0 && h.SupportContacts>0,"No actual environment support");
                Check(issues,h.AnatomicalPenetration<.025f,"Anatomical proxy penetrates environment >2.5cm");
                Check(issues,!float.IsInfinity(gap) && gap>-.10f,"Visible mesh penetrates floor >10cm or floor not sampled");
                Check(issues,scene!=3 || (!float.IsInfinity(wallGap) && wallGap>-.10f),"Visible mesh penetrates wall >10cm");
                CheckStretch(issues,stretch,"final");foreach(JObject sample in actor.samples)CheckStretch(issues,(JObject)sample["skin"],"motion "+sample["seconds"]);
                foreach(var mass in h.Masses)Check(issues,mass.gravity && !mass.kinematic && mass.kilograms>0,"Part has no gravity/positive dynamic mass: "+mass.bone);
                Check(issues,actor.maximumAuthorityDrift<1e-5f && actor.maximumAuthorityAngle<.001f && actor.maximumAuthorityScale<1e-5f,"Authoritative actor transform moved");
                Check(issues,MainBodies()==actor.defaultBodies && MainColliders()==actor.defaultColliders,"Default physics scene changed");
                string folder=Path.Combine(Output,species);Frame(camera,fallen,new Vector3(5,3,scene==3?8:-8));
                Capture(camera,Path.Combine(folder,capture+"-desktop.png"),1600,900);Capture(camera,Path.Combine(folder,capture+"-mobile.png"),844,390);
                Frame(camera,fallen,new Vector3(-5,2,7));Capture(camera,Path.Combine(folder,capture+"-front.png"),1600,900);
                if(h.Settled)
                {
                    var frozen=WorldSurfaces(actor);actor.root.SetActive(false);await Frames(3);actor.root.SetActive(true);await Frames(6);
                    actor.grounding.PreparePose(Vector3.zero);await Frames(2);float drift=SurfaceDrift(actor,frozen);
                    result["frozenReactivationMaximumVertexDrift"]=drift;Check(issues,drift<.015f,"Frozen pose replayed/drifted after reactivation");
                }
                actor.grounding.SetDead(false,actor.animation,actor.root.transform);
                bool enabledBeforePlay=actor.animation.enabled;
                actor.animation.Play("idle",PlayMode.StopAll);await Frames(24);Authority(actor);
                Bounds revived=Surface(actor,out _,out _,out _);bool restored=true;
                foreach(var reference in actor.skins)restored&=reference.skin.sharedMesh==reference.originalAsset && reference.skin.quality==reference.originalQuality;
                result["revival"]=new JObject{["height"]=revived.size.y,["aliveHeight"]=actor.aliveHeight,["animationEnabledBeforePlay"]=enabledBeforePlay,
                    ["idleEnabled"]=actor.animation["idle"].enabled,["idleWeight"]=actor.animation["idle"].weight,["meshesAndQualityRestored"]=restored,
                    ["hybridOwnsPose"]=actor.grounding.HybridOwnsPose,["activePhysicsSlots"]=RoaHybridRagdoll.ActiveCount};
                Check(issues,enabledBeforePlay && actor.animation["idle"].enabled,"Revival did not restore enabled idle animation");
                Check(issues,revived.size.y>actor.aliveHeight*.85f,"Revival did not restore standing height");Check(issues,restored,"Revival did not restore original meshes/skin quality");
                Check(issues,!actor.grounding.HybridOwnsPose && RoaHybridRagdoll.ActiveCount==0,"Revival retained physics ownership/slots");
                Check(issues,Vector3.Distance(actor.position,actor.root.transform.position)<1e-5f,"Revival moved authoritative root");
                if(issues.Count>0){Frame(camera,revived,new Vector3(5,3,-8));Capture(camera,Path.Combine(folder,scenario+"-revival.png"),1600,900);}
                result["status"]=issues.Count==0?"PASS":"FAIL";
            }
            catch(Exception error)
            {
                result["status"]="FAIL";result["error"]=error.ToString();
                if(actor!=null && actor.skins.Count>0)
                {
                    try
                    {
                        Bounds failed=Surface(actor,out float failedGap,out float failedWall,out JObject failedLowest);
                        result["failedSurface"]=new JObject{["floorGap"]=Finite(failedGap),["wallGap"]=Finite(failedWall),["lowest"]=failedLowest};
                        Frame(camera,failed,new Vector3(5,3,-8));
                        Capture(camera,Path.Combine(Output,species,scenario+"-failed-desktop.png"),1600,900);
                        Capture(camera,Path.Combine(Output,species,scenario+"-failed-mobile.png"),844,390);
                    }
                    catch(Exception captureError){result["failedCaptureError"]=captureError.Message;}
                }
            }
            finally
            {
                if(actor!=null)
                {actor.grounding?.Hybrid?.Dispose();if(actor.motionMesh!=null)Object.Destroy(actor.motionMesh);if(actor.root!=null)Object.Destroy(actor.root);}
                if(EditorApplication.isPlaying)await Frames(3);
            }
            return result;
        }
        static void ObserveSurface(Actor actor)
        {
            var skins=actor.model.GetComponentsInChildren<SkinnedMeshRenderer>(true);int count=0;
            foreach(var skin in skins)if(skin.enabled && skin.gameObject.activeInHierarchy)count+=skin.sharedMesh.vertexCount;
            var pose=new ObservedPose{seconds=actor.grounding.Hybrid.SimulatedSeconds,vertices=new Vector3[count]};
            if(actor.motionMesh==null)actor.motionMesh=new Mesh();int offset=0;
            foreach(var skin in skins)
            {
                if(!skin.enabled || !skin.gameObject.activeInHierarchy)continue;
                RoaCorpseBindFrames.BakeLocal(skin,actor.motionMesh);var vertices=actor.motionMesh.vertices;
                foreach(var vertex in vertices)pose.vertices[offset++]=skin.transform.TransformPoint(vertex);
            }
            actor.observed.Enqueue(pose);
            while(actor.observed.Count>1 && pose.seconds-actor.observed.Peek().seconds>.4f)actor.observed.Dequeue();
        }
        static void ObservedRest(Actor actor,out float seconds,out float maximum)
        {
            seconds=0;maximum=float.PositiveInfinity;if(actor.observed.Count<2)return;
            var first=actor.observed.Peek();maximum=0;
            foreach(var pose in actor.observed)
            {
                if(pose.vertices.Length!=first.vertices.Length){maximum=float.PositiveInfinity;return;}
                seconds=pose.seconds-first.seconds;
                for(int i=0;i<pose.vertices.Length;i++)maximum=Mathf.Max(maximum,Vector3.Distance(pose.vertices[i],first.vertices[i]));
            }
        }
        static string Argument(string name)
        {var args=Environment.GetCommandLineArgs();for(int i=0;i+1<args.Length;i++)if(args[i]==name)return args[i+1];return null;}
        static JArray Matrix(Matrix4x4 matrix)
        {var result=new JArray();for(int r=0;r<4;r++)for(int c=0;c<4;c++)result.Add(matrix[r,c]);return result;}
        static string MeshFingerprint(Mesh mesh)
        {
            using(var stream=new MemoryStream())using(var writer=new BinaryWriter(stream))
            {
                var vertices=mesh.vertices;writer.Write(vertices.Length);foreach(var v in vertices){writer.Write(v.x);writer.Write(v.y);writer.Write(v.z);}
                var tri=mesh.triangles;writer.Write(tri.Length);foreach(int index in tri)writer.Write(index);
                var bind=mesh.bindposes;writer.Write(bind.Length);foreach(var matrix in bind)for(int r=0;r<4;r++)for(int c=0;c<4;c++)writer.Write(matrix[r,c]);
                writer.Flush();return Hash(stream.ToArray());
            }
        }
        static JArray Quaternions(Quaternion[] values)
        {var result=new JArray();foreach(var q in values)result.Add(new JArray(q.x,q.y,q.z,q.w));return result;}
        static JArray Points(Vector3[] points)
        {var result=new JArray();foreach(var point in points)result.Add(V(point));return result;}
        static void CaptureTraining(Actor actor,string kind)
        {
            var canonical=new Dictionary<SkinnedMeshRenderer,Matrix4x4>();var skins=new List<SkinnedMeshRenderer>();
            foreach(var reference in actor.skins){canonical.Add(reference.skin,reference.canonicalFromSource);skins.Add(reference.skin);}
            int count=ExportSnapshot(Training,actor.profile,actor.root.transform,actor.grounding.Hybrid,skins,actor.stress?"stress":kind,actor.scenario,canonical);
            if(count>0){Training["updatedAt"]=DateTime.UtcNow.ToString("o");File.WriteAllText(TrainingPath,Training.ToString(Formatting.None));}
        }
        // Shared by creature and human probes. Rest vertices and matrices share
        // actor-local metre coordinates; approved source scale is included in C.
        // Pass C captured before death when the renderer itself may move.
        public static int ExportSnapshot(JObject fixture,RoaHybridRagdoll.Profile profile,Transform authorityRoot,
            RoaHybridRagdoll hybrid,IEnumerable<SkinnedMeshRenderer> renderers,string kind,string scenario,
            IDictionary<SkinnedMeshRenderer,Matrix4x4> canonicalFromSource=null)
        {
            if(hybrid==null || !hybrid.OwnsPose || hybrid.ReboundSkinCount==0 || hybrid.Blending)return 0;
            Require(kind=="normal" || kind=="motion" || kind=="stress","Unknown training pose kind");
            var parts=hybrid.PhysicalBones();Require(parts.Length==profile.parts.Length,"Physical part count mismatch");
            if(fixture["meshes"]==null)fixture["meshes"]=new JArray();int exported=0;
            foreach(var skin in renderers)
            {
                if(skin==null || !skin.enabled || !skin.gameObject.activeInHierarchy)continue;
                Mesh active=skin.sharedMesh;bool blended=false;
                for(int b=0;b<active.blendShapeCount;b++)if(Mathf.Abs(skin.GetBlendShapeWeight(b))>.0001f)blended=true;
                if(blended)continue; // No LBS target until handoff blendshape has faded.
                Mesh source=hybrid.OriginalCorpseMesh(skin);Require(source!=null && source.isReadable,"Training requires readable authored source");
                var raw=source.vertices;var bind=source.bindposes;var sourceBones=skin.bones;
                Require(bind.Length==sourceBones.Length,"Original source bind/bone count mismatch");
                Matrix4x4 current=authorityRoot.worldToLocalMatrix*skin.transform.localToWorldMatrix;
                Matrix4x4 canonical=canonicalFromSource!=null && canonicalFromSource.TryGetValue(skin,out var saved)?saved:current;
                var physicalIndices=new int[parts.Length];
                for(int b=0;b<parts.Length;b++)
                {physicalIndices[b]=Array.IndexOf(sourceBones,parts[b]);
                    if(physicalIndices[b]<0)physicalIndices[b]=Array.FindIndex(sourceBones,bone=>bone!=null && bone.name==parts[b].name);
                    Require(physicalIndices[b]>=0,"Physical bone absent from source skin: "+parts[b].name);}
                string key=profile.id+"|"+RoaCorpseMeshes.Key(source);JObject entry=null;
                foreach(JObject candidate in fixture["meshes"])if((string)candidate["key"]==key){entry=candidate;break;}
                if(entry==null)
                {
                    var names=new JArray();foreach(var bone in sourceBones)names.Add(bone==null?"":bone.name);
                    var physicalNames=new JArray();var frames=new JArray();var joints=new JArray();var segments=new JArray();
                    for(int b=0;b<parts.Length;b++)
                    {
                        physicalNames.Add(parts[b].name);Matrix4x4 frame=canonical*(active.bindposes[physicalIndices[b]]*hybrid.CorpseRestFromSource(skin)).inverse;
                        frames.Add(Matrix(frame));Vector3 start=frame.MultiplyPoint3x4(Vector3.zero);joints.Add(V(start));
                        var def=profile.parts[b];Vector3 end=start+frame.rotation*Vector3.up*def.length;
                        Transform endBone=null;var human=skin.GetComponentInParent<RoaApocalypseCharacterSkin>();
                        if(human!=null && !string.IsNullOrEmpty(def.end))endBone=human.PhysicalBone(def.end);
                        if(!string.IsNullOrEmpty(def.end))for(int j=0;j<sourceBones.Length;j++)if(sourceBones[j]!=null && (sourceBones[j]==endBone || sourceBones[j].name==def.end))
                            {end=(canonical*bind[j].inverse).MultiplyPoint3x4(Vector3.zero);break;}
                        segments.Add(new JObject{["bone"]=def.bone,["start"]=V(start),["end"]=V(end),["radius"]=def.radius,["length"]=def.length});
                    }
                    var canonicalVertices=new Vector3[raw.Length];for(int v=0;v<raw.Length;v++)canonicalVertices[v]=canonical.MultiplyPoint3x4(raw[v]);
                    var counts=new JArray();var indexes=new JArray();var weights=new JArray();
                    using(var perVertex=active.GetBonesPerVertex())using(var all=active.GetAllBoneWeights())
                    {foreach(var count in perVertex)counts.Add(count);foreach(var weight in all){indexes.Add(weight.boneIndex);weights.Add(weight.weight);}}
                    var bindMatrices=new JArray();foreach(var matrix in bind)bindMatrices.Add(Matrix(matrix));
                    var contactOwners=hybrid.CorpseContactOwners(skin);var physicalOwners=new JArray();
                    if(contactOwners!=null)foreach(int owner in contactOwners)
                    {int part=Array.IndexOf(physicalIndices,owner);Require(part>=0,"Contact owner absent from physical parts");physicalOwners.Add(part);}
                    entry=new JObject{["key"]=key,["meshName"]=source.name,["profileId"]=profile.id,["profile"]=JObject.Parse(JsonUtility.ToJson(profile)),["vertexCount"]=raw.Length,["subMeshCount"]=source.subMeshCount,["geometrySHA256"]=MeshFingerprint(source),["profileSHA256"]=Hash(Encoding.UTF8.GetBytes(JsonUtility.ToJson(profile))),
                        ["sourceVertices"]=Points(raw),["vertices"]=Points(canonicalVertices),["triangles"]=JArray.FromObject(source.triangles),
                        ["canonicalFromSource"]=Matrix(canonical),["sourceBindposes"]=bindMatrices,["sourceBoneNames"]=names,["bones"]=physicalNames,
                        ["physicalSourceIndices"]=JArray.FromObject(physicalIndices),["initialFrames"]=frames,["joints"]=joints,["parents"]=JArray.FromObject(hybrid.InitialJointParents()),
                        ["partBindSegments"]=segments,["contactOwners"]=physicalOwners,["jointFrames"]=Quaternions(hybrid.PhysicalJointFrames()),["neutralRelatives"]=Quaternions(hybrid.PhysicalNeutralRelatives()),["baselineBinding"]=new JObject{["counts"]=counts,["sourceBoneIndices"]=indexes,["weights"]=weights},
                        ["normal"]=new JArray(),["motion"]=new JArray(),["stress"]=new JArray()};
                    ((JArray)fixture["meshes"]).Add(entry);
                }
                Require((int)entry["vertexCount"]==raw.Length,"Mesh key topology collision");
                Matrix4x4 common=new Matrix4x4();var values=(JArray)entry["canonicalFromSource"];
                for(int r=0;r<4;r++)for(int c=0;c<4;c++)common[r,c]=(float)values[r*4+c];
                float canonicalError=0;for(int r=0;r<4;r++)for(int c=0;c<4;c++)canonicalError=Mathf.Max(canonicalError,Mathf.Abs(canonical[r,c]-common[r,c]));
                Require(canonicalError<.0001f,"Initial renderer coordinate frame changed between scenarios");
                var activeBind=active.bindposes;
                for(int b=0;b<activeBind.Length;b++)activeBind[b]=activeBind[b]*hybrid.CorpseRestFromSource(skin);
                var sourceMatrices=new JArray();for(int b=0;b<sourceBones.Length;b++)
                    sourceMatrices.Add(Matrix(sourceBones[b]==null?Matrix4x4.identity:authorityRoot.worldToLocalMatrix*sourceBones[b].localToWorldMatrix*activeBind[b]*common.inverse));
                var matrices=new JArray();for(int b=0;b<parts.Length;b++)
                    matrices.Add(Matrix(authorityRoot.worldToLocalMatrix*sourceBones[physicalIndices[b]].localToWorldMatrix*activeBind[physicalIndices[b]]*common.inverse));
                var baked=new Mesh();Vector3[] rendered;
                try{RoaCorpseBindFrames.BakeLocal(skin,baked);rendered=baked.vertices;for(int v=0;v<rendered.Length;v++)rendered[v]=current.MultiplyPoint3x4(rendered[v]);}
                finally{Object.Destroy(baked);}
                var initial=hybrid.InitialJointPositions(skin);var initialCanonical=new Vector3[initial.Length];
                for(int j=0;j<initial.Length;j++)initialCanonical[j]=(common*hybrid.CorpseRestFromSource(skin).inverse).MultiplyPoint3x4(initial[j]);
                ((JArray)entry[kind]).Add(new JObject{["scenario"]=scenario,["seconds"]=hybrid.SimulatedSeconds,["matrices"]=matrices,["sourceMatrices"]=sourceMatrices,["rendered"]=Points(rendered),
                    ["actualHandoffJoints"]=Points(initialCanonical),["maximumJointError"]=hybrid.MaximumJointError,["jointAngles"]=JArray.FromObject(hybrid.Angles)});
                exported++;
            }
            return exported;
        }
        static void CheckStretch(JArray issues,JObject skin,string label)
        {
            Check(issues,(float?)skin["authoredRest"]?["ratio"]<2f,label+" authored-rest stretch >=2 or unavailable");
            Check(issues,skin["handoff"]?["ratio"]!=null,label+" exact handoff reference unavailable");
        }
        static JObject Stretch(Actor actor)
        {
            var authored=new JObject{["ratio"]=0f};var handoff=new JObject{["ratio"]=0f};float minimum=float.PositiveInfinity;int compressed=0,edges=0;var mesh=new Mesh();
            try
            {
                foreach(var reference in actor.skins)
                {
                    var skin=reference.skin;RoaCorpseBindFrames.BakeLocal(skin,mesh);var after=mesh.vertices;
                    Require(after.Length==reference.authored.Length && reference.handoff!=null,"Skin topology/reference changed");
                    Matrix4x4 now=skin.transform.localToWorldMatrix;int[] tri=reference.triangles;
                    for(int i=0;i<tri.Length;i++)
                    {
                        int a=tri[i],b=tri[i-i%3+(i+1)%3];float rendered=now.MultiplyVector(after[b]-after[a]).magnitude;
                        float rest=reference.referenceMatrix.MultiplyVector(reference.authored[b]-reference.authored[a]).magnitude;
                        float initial=reference.handoffReferenceMatrix.MultiplyVector(reference.handoff[b]-reference.handoff[a]).magnitude;
                        if(rest>=.02f)
                        {
                            float ratio=rendered/rest;minimum=Mathf.Min(minimum,ratio);edges++;if(ratio<.3f)compressed++;
                            if(ratio>(float)authored["ratio"])authored=new JObject{["ratio"]=ratio,["skin"]=skin.name,["indexA"]=a,["indexB"]=b,["referenceLengthMetres"]=rest,["renderedLengthMetres"]=rendered};
                        }
                        if(initial>=.02f && rendered/initial>(float)handoff["ratio"])
                            handoff=new JObject{["ratio"]=rendered/initial,["skin"]=skin.name,["indexA"]=a,["indexB"]=b,["referenceLengthMetres"]=initial,["renderedLengthMetres"]=rendered};
                    }
                }
            }
            finally{Object.Destroy(mesh);}
            return new JObject{["authoredRest"]=authored,["handoff"]=handoff,["minimumAuthoredEdgeRatio"]=Finite(minimum),["compressedDirectedEdgesUnder0_3"]=compressed,["authoredDirectedEdgesAtLeast2cm"]=edges,
                ["measurement"]= "world-metre edges with original approved scale; directed triangle edges, no training export"};
        }
        static JObject SkinningScale(Actor actor)
        {
            var result=new JArray();
            foreach(var reference in actor.skins)
            {
                var skin=reference.skin;var source=RoaCorpseMeshes.Readable(skin.sharedMesh);
                var vertices=source.vertices;var weights=source.boneWeights;var bind=source.bindposes;var bones=skin.bones;
                var matrices=new Matrix4x4[bind.Length];
                for(int b=0;b<bind.Length;b++)matrices[b]=bones[b].localToWorldMatrix*bind[b];
                var correct=new Mesh();var legacy=new Mesh();skin.BakeMesh(correct,true);skin.BakeMesh(legacy,false);
                float error=0,legacyError=0;Bounds actual=default,rest=default;
                var a=correct.vertices;var old=legacy.vertices;
                for(int v=0;v<vertices.Length;v++)
                {
                    var w=weights[v];Vector3 expected=matrices[w.boneIndex0].MultiplyPoint3x4(vertices[v])*w.weight0+
                        matrices[w.boneIndex1].MultiplyPoint3x4(vertices[v])*w.weight1+
                        matrices[w.boneIndex2].MultiplyPoint3x4(vertices[v])*w.weight2+
                        matrices[w.boneIndex3].MultiplyPoint3x4(vertices[v])*w.weight3;
                    error=Mathf.Max(error,Vector3.Distance(expected,skin.transform.TransformPoint(a[v])));
                    legacyError=Mathf.Max(legacyError,Vector3.Distance(expected,skin.transform.TransformPoint(old[v])));
                    Vector3 restPoint=RoaCorpseBindFrames.WorldFrame(skin).MultiplyPoint3x4(vertices[v]);
                    if(v==0){actual=new Bounds(expected,Vector3.zero);rest=new Bounds(restPoint,Vector3.zero);}
                    else{actual.Encapsulate(expected);rest.Encapsulate(restPoint);}
                }
                Object.Destroy(correct);Object.Destroy(legacy);
                result.Add(new JObject{["renderer"]=skin.name,["softwareLbsBoundsSize"]=V(actual.size),
                    ["authoredBindBoundsSize"]=V(rest.size),["correctedBakeMaximumErrorMetres"]=error,
                    ["legacyBakeMaximumErrorMetres"]=legacyError});
                Require(error<.0001f,"Corrected BakeMesh differs from independent source skinning");
            }
            return new JObject{["renderers"]=result,["contract"]="Independent four-influence source LBS in world space; source mesh and scale unchanged"};
        }

        static Bounds Surface(Actor actor,out float floorGap,out float wallGap,out JObject lowest)
        {
            Bounds bounds=default;bool found=false;floorGap=wallGap=float.PositiveInfinity;lowest=null;var mesh=new Mesh();
            try
            {
                foreach(var reference in actor.skins)
                {
                    RoaCorpseBindFrames.BakeLocal(reference.skin,mesh);var vertices=mesh.vertices;
                    for(int v=0;v<vertices.Length;v++)
                    {
                        Vector3 point=reference.skin.transform.TransformPoint(vertices[v]);
                        if(!found){bounds=new Bounds(point,Vector3.zero);found=true;}else bounds.Encapsulate(point);
                        int count=Physics.RaycastNonAlloc(point+Vector3.up*20,Vector3.down,Hits,40,1<<FloorLayer,QueryTriggerInteraction.Ignore);
                        float floor=float.NegativeInfinity;for(int i=0;i<count;i++)if(Hits[i].normal.y>.2f)floor=Mathf.Max(floor,Hits[i].point.y);
                        if(!float.IsNegativeInfinity(floor) && point.y-floor<floorGap)
                        {floorGap=point.y-floor;lowest=new JObject{["skin"]=reference.skin.name,["vertex"]=v,["world"]=V(point),["floorY"]=floor};}
                        if(!float.IsNaN(actor.wallFace) && point.y>=0 && point.y<=3.2f)wallGap=Mathf.Min(wallGap,point.z-actor.wallFace);
                    }
                }
            }
            finally{Object.Destroy(mesh);}
            Require(found,"No visible geometry");return bounds;
        }
        static List<Vector3[]> WorldSurfaces(Actor actor)
        {
            var result=new List<Vector3[]>();var mesh=new Mesh();
            try{foreach(var r in actor.skins){RoaCorpseBindFrames.BakeLocal(r.skin,mesh);var points=mesh.vertices;for(int i=0;i<points.Length;i++)points[i]=r.skin.transform.TransformPoint(points[i]);result.Add(points);}}
            finally{Object.Destroy(mesh);}return result;
        }
        static float SurfaceDrift(Actor actor,List<Vector3[]> before)
        {
            float drift=0;var after=WorldSurfaces(actor);if(before.Count!=after.Count)return float.PositiveInfinity;
            for(int s=0;s<before.Count;s++){if(before[s].Length!=after[s].Length)return float.PositiveInfinity;for(int i=0;i<before[s].Length;i++)drift=Mathf.Max(drift,Vector3.Distance(before[s][i],after[s][i]));}return drift;
        }
        static JObject ContactShape(string bone,Collider c)
        {
            var result=new JObject{["bone"]=bone,["shape"]=c.GetType().Name,["enabled"]=c.enabled,["position"]=V(c.transform.position),["boundsCenter"]=V(c.bounds.center),["boundsSize"]=V(c.bounds.size)};
            if(c is CapsuleCollider capsule){result["radius"]=capsule.radius;result["height"]=capsule.height;result["centerLocal"]=V(capsule.center);result["contactOffset"]=c.contactOffset;}
            return result;
        }
        static Material Material(string name,Color color)
        {var m=new Material(Shader.Find("Universal Render Pipeline/Lit")){name=name};m.SetColor("_BaseColor",color);Owned.Add(m);return m;}
        static Collider Box(string name,Vector3 at,Vector3 size,Material material,int layer=FloorLayer)
        {var go=GameObject.CreatePrimitive(PrimitiveType.Cube);go.name=name;go.layer=layer;go.transform.position=at;go.transform.localScale=size;go.GetComponent<Renderer>().sharedMaterial=material;return go.GetComponent<Collider>();}
        static Camera CreateStage(out Collider wall)
        {
            Camera camera=new GameObject("Creature review camera").AddComponent<Camera>();camera.tag="MainCamera";camera.fieldOfView=43;camera.nearClipPlane=.01f;camera.farClipPlane=120;
            camera.clearFlags=CameraClearFlags.SolidColor;camera.backgroundColor=new Color(.14f,.18f,.2f);
            var sun=new GameObject("Review sun").AddComponent<Light>();sun.type=LightType.Directional;sun.intensity=1.25f;sun.shadows=LightShadows.Soft;sun.transform.rotation=Quaternion.Euler(48,-35,0);
            var fill=new GameObject("Review fill").AddComponent<Light>();fill.type=LightType.Directional;fill.intensity=.55f;fill.transform.rotation=Quaternion.Euler(40,145,0);
            RenderSettings.ambientLight=new Color(.65f,.65f,.65f);QualitySettings.shadows=ShadowQuality.All;QualitySettings.shadowDistance=100;
            Material ground=Material("Ground",new Color(.38f,.33f,.24f)),concrete=Material("Concrete",new Color(.42f,.43f,.41f));
            for(int s=0;s<4;s++)
            {
                float x=s*14;Box("Floor:"+s,new Vector3(x,-.2f,0),new Vector3(12,.4f,11),ground);
                if(s==1)
                {
                    float high=.05f+6*Mathf.Tan(12*Mathf.Deg2Rad);var mesh=new Mesh();Owned.Add(mesh);
                    mesh.vertices=new[]{new Vector3(-6,0,-3),new Vector3(6,0,-3),new Vector3(-6,0,3),new Vector3(6,0,3),new Vector3(-6,.05f,-3),new Vector3(6,.05f,-3),new Vector3(-6,high,3),new Vector3(6,high,3)};
                    mesh.triangles=new[]{4,6,5,5,6,7,0,4,1,1,4,5,2,3,6,3,7,6,0,2,4,2,6,4,1,5,3,3,5,7};mesh.RecalculateNormals();mesh.RecalculateBounds();
                    var ramp=new GameObject("Slope12");ramp.layer=FloorLayer;ramp.transform.position=new Vector3(x,0,0);ramp.AddComponent<MeshFilter>().sharedMesh=mesh;ramp.AddComponent<MeshRenderer>().sharedMaterial=ground;ramp.AddComponent<MeshCollider>().sharedMesh=mesh;
                }
                if(s==2)for(int i=0;i<8;i++)Box("Step:"+i,new Vector3(x,(i+1)*.1f,-1.8f+(i+.5f)*.6f),new Vector3(10,(i+1)*.2f,.6f),concrete);
            }
            wall=Box("Wall",new Vector3(42,1.6f,-1.05f),new Vector3(12,3.2f,.3f),concrete,WallLayer);Physics.SyncTransforms();return camera;
        }
        static void Frame(Camera camera,Bounds bounds,Vector3 direction)
        {float size=Mathf.Max(.35f,bounds.size.magnitude);camera.transform.position=bounds.center+direction.normalized*size*1.8f;camera.transform.LookAt(bounds.center);}
        static void Capture(Camera camera,string file,int width,int height)
        {
            var rt=RenderTexture.GetTemporary(width,height,24);var old=camera.targetTexture;var active=RenderTexture.active;float aspect=camera.aspect;Texture2D image=null;
            try{camera.targetTexture=rt;camera.aspect=(float)width/height;camera.Render();RenderTexture.active=rt;image=new Texture2D(width,height,TextureFormat.RGB24,false);image.ReadPixels(new Rect(0,0,width,height),0,0);image.Apply();File.WriteAllBytes(file,image.EncodeToPNG());}
            finally{if(image!=null)Object.Destroy(image);camera.targetTexture=old;camera.aspect=aspect;RenderTexture.active=active;RenderTexture.ReleaseTemporary(rt);}
        }
    }
}
#endif
