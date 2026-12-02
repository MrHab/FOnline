#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Threading.Tasks;
using GLTFast;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    [InitializeOnLoad]
    public static class RoaHybridRagdollProbe
    {
        const string Key="Roa.HybridRagdollProbe";
        static string Root=>Path.GetFullPath(Path.Combine(Application.dataPath,"../.."));
        static int EquipmentPass=>SessionState.GetInt(Key+".HumanEquipmentPass",-1);
        static bool EquipmentRace=>SessionState.GetBool(Key+".EquipmentRace",false);
        static string HumanScenario=>SessionState.GetString(Key+".HumanScenario","");
        static string Output=>Path.Combine(Root,EquipmentRace
            ?"art/reviews/human-equipment-ragdoll/race"
            :HumanScenario=="wall"?"art/reviews/human-equipment-ragdoll/pass-"+EquipmentPass+"/wall-recapture"
            :EquipmentPass>=0
            ?"art/reviews/human-equipment-ragdoll/pass-"+EquipmentPass
            :SessionState.GetBool(Key+".HumanOnly",false)?"art/reviews/humanoid-ragdoll"
            :SessionState.GetBool(Key+".GariOnly",false)?"art/reviews/gari-gravity":"art/reviews/hybrid-ragdoll");
        sealed class Actor
        {
            public string species,scenario,sex,armorId,footwearId;
            public GameObject root,model;
            public RoaCharacterView view;
            public Animation animation;
            public RoaCorpseGrounding grounding;
            public Vector3 start;
            public bool isolatedSeen, blendSeen, anatomySeen;
            public float aliveHeight;
            public int skinSamples;
            public float maximumMovingStretch;
            public readonly JArray contactShapes=new JArray();
            public readonly JArray enabledMeshKeys=new JArray();
            public readonly Dictionary<SkinnedMeshRenderer,Matrix4x4> canonicalFrames=new Dictionary<SkinnedMeshRenderer,Matrix4x4>();
        }
        static readonly List<GltfImport> Imports=new List<GltfImport>();
        static readonly RaycastHit[] FloorHits=new RaycastHit[16];
        static string LowestContact;
        static RoaHybridRagdollProbe()
        {
            EditorApplication.playModeStateChanged+=state=>
            {
                if(state==PlayModeStateChange.EnteredPlayMode && SessionState.GetBool(Key,false))RunPlay();
                if(state==PlayModeStateChange.EnteredEditMode && SessionState.GetBool(Key+".Finished",false))RestoreEditor();
            };
        }
        [MenuItem("Realm of Ashes/Checks/Hybrid death human and Gari")]
        public static void RunBatch()
        {
            if(EditorApplication.isPlayingOrWillChangePlaymode)throw new InvalidOperationException("Exit Play Mode first");
            foreach(SceneSetup s in EditorSceneManager.GetSceneManagerSetup())
                if(s.isLoaded && !string.IsNullOrEmpty(s.path) && SceneManager.GetSceneByPath(s.path).isDirty)
                    throw new InvalidOperationException("Save open scenes first");
            Directory.CreateDirectory(Output);
            SessionState.SetString(Key+".Scenes",JsonConvert.SerializeObject(EditorSceneManager.GetSceneManagerSetup()));
            SessionState.SetString(Key+".Start",AssetDatabase.GetAssetPath(EditorSceneManager.playModeStartScene));
            SessionState.SetBool(Key,true);
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene,NewSceneMode.Single);
            EditorSceneManager.playModeStartScene=null;EditorApplication.EnterPlaymode();
        }
        [MenuItem("Realm of Ashes/Checks/Death weapon and tail details")]
        public static void RunDetailsBatch()
        {
            SessionState.SetInt(Key+".HumanEquipmentPass",-1);
            SessionState.SetBool(Key+".Details",true);RunBatch();
        }
        [MenuItem("Realm of Ashes/Checks/Gari gravity and limb support")]
        public static void RunGariBatch()
        {
            SessionState.SetInt(Key+".HumanEquipmentPass",-1);
            SessionState.SetBool(Key+".GariOnly",true);RunBatch();
        }
        [MenuItem("Realm of Ashes/Checks/Humanoid skin and physical death")]
        public static void RunHumanBatch()
        {
            int equipmentPass=-1;string[] args=Environment.GetCommandLineArgs();
            bool equipmentRace=Array.IndexOf(args,"-roaHumanEquipmentRace")>=0;
            string humanScenario="";
            for(int i=0;i<args.Length;i++)if(args[i]=="-roaHumanEquipmentPass")
            {
                Require(i+1<args.Length && int.TryParse(args[i+1],out equipmentPass) &&
                    equipmentPass>=0 && equipmentPass<=3,"-roaHumanEquipmentPass requires 0, 1, 2 or 3");
                break;
            }
            for(int i=0;i<args.Length;i++)if(args[i]=="-roaHumanScenario")
            {
                Require(i+1<args.Length && args[i+1]=="wall",
                    "-roaHumanScenario currently supports only wall");
                humanScenario=args[i+1];break;
            }
            SessionState.SetInt(Key+".HumanEquipmentPass",equipmentPass);
            if(equipmentRace)Require(equipmentPass==0,
                "-roaHumanEquipmentRace requires -roaHumanEquipmentPass 0");
            if(humanScenario!="")Require(equipmentPass>=0 && !equipmentRace,
                "Wall recapture requires an equipment pass without the equipment race");
            SessionState.SetBool(Key+".EquipmentRace",equipmentRace);
            SessionState.SetString(Key+".HumanScenario",humanScenario);
            SessionState.SetBool(Key+".HumanOnly",true);RunBatch();
        }
        static void RestoreEditor()
        {
            SessionState.SetBool(Key+".Finished",false);
            try
            {
                var scenes=JsonConvert.DeserializeObject<SceneSetup[]>(SessionState.GetString(Key+".Scenes","[]"));
                if(scenes!=null && scenes.Length>0)EditorSceneManager.RestoreSceneManagerSetup(scenes);
                EditorSceneManager.playModeStartScene=AssetDatabase.LoadAssetAtPath<SceneAsset>(SessionState.GetString(Key+".Start",""));
            }
            finally{SessionState.SetBool(Key+".GariOnly",false);SessionState.SetBool(Key+".HumanOnly",false);SessionState.SetBool(Key+".EquipmentRace",false);SessionState.SetString(Key+".HumanScenario","");SessionState.SetInt(Key+".HumanEquipmentPass",-1);if(Application.isBatchMode)EditorApplication.Exit(SessionState.GetInt(Key+".Code",1));}
        }
        static void Require(bool valid,string message){if(!valid)throw new InvalidOperationException(message);}
        static async void RunPlay()
        {
            SessionState.SetBool(Key,false);
            if(SessionState.GetBool(Key+".Details",false))
            {SessionState.SetBool(Key+".Details",false);RunDetailsPlay();return;}
            var report=new JObject{["status"]="RUNNING",["mode"]="Unity Play Mode; real skins, isolated PhysX, native camera",["actors"]=new JArray()};
            File.WriteAllText(Path.Combine(Output,"report.json"),report.ToString());
            var actors=new List<Actor>();
            bool gariOnly=SessionState.GetBool(Key+".GariOnly",false);
            bool humanOnly=SessionState.GetBool(Key+".HumanOnly",false);
            bool equipmentRace=EquipmentRace;
            string humanScenario=HumanScenario;
            int equipmentPass=EquipmentPass;
            if(equipmentPass>=0)report["equipmentPass"]=equipmentPass;
            if(humanScenario!="")
            {
                report["scenarioFilter"]=humanScenario;
                report["expectedActorCount"]=2;
                report["coverageScope"]="wall-only; not a full pass or four-pass union";
            }
            var issues=new JArray();report["issues"]=issues;
            var training=new JObject{["normal"]=new JArray(),["motion"]=new JArray(),["stress"]=new JArray()};
            var humanTraining=new JObject{["schema"]="roa-corpse-training-1",["species"]="human",
                ["source"]="unity-client/Assets/Synty/PolygonApocalypse/Models/Characters.fbx",["meshes"]=new JArray()};
            using(var sourceHash=SHA256.Create())humanTraining["sourceSHA256"]=BitConverter.ToString(sourceHash.ComputeHash(
                File.ReadAllBytes(Path.Combine(Root,(string)humanTraining["source"])))).Replace("-","").ToLowerInvariant();
            string humanTrainingPath=Path.Combine(Root,"unity-client/Library/",
                equipmentRace?"human-equipment-race.json":equipmentPass>=0
                    ?humanScenario=="wall"?"human-equipment-"+equipmentPass+"-wall-recapture.json"
                        :"human-equipment-"+equipmentPass+".json":"creature-skin-training-human.json");
            Action<Actor,string> exportHuman=(actor,kind)=>
            {
                if(!humanOnly)return;
                RoaCreatureRagdollProbe.ExportSnapshot(humanTraining,RoaHybridRagdoll.Find("human"),actor.root.transform,
                    actor.grounding.Hybrid,actor.model.GetComponentsInChildren<SkinnedMeshRenderer>(true),kind,actor.scenario,actor.canonicalFrames);
                File.WriteAllText(humanTrainingPath,humanTraining.ToString(Formatting.None));
            };
            Action<bool,string> check=(valid,message)=>{if(!valid)issues.Add(message);};
            float previousCaptureDelta=Time.captureDeltaTime;
            bool previousExperimental=RoaHybridRagdoll.AllowExperimentalSkin;
            bool previousCandidate=RoaHybridRagdoll.AllowCandidateSkin;
            RoaHybridRagdoll.AllowExperimentalSkin=Array.IndexOf(Environment.GetCommandLineArgs(),"-roaCorpseExperimentalSkin")>=0;
            RoaHybridRagdoll.AllowCandidateSkin=Array.IndexOf(Environment.GetCommandLineArgs(),"-roaCorpseCandidateSkin")>=0;
            if(gariOnly || humanOnly){Time.captureDeltaTime=1f/60f;report["captureStepSeconds"]=Time.captureDeltaTime;}
            try
            {
                if(!gariOnly)RoaRemoteDeathProbe.Run();
                int quality=QualitySettings.GetQualityLevel();
                for(int q=0;q<QualitySettings.names.Length;q++)
                {QualitySettings.SetQualityLevel(q,false);Require(QualitySettings.skinWeights==SkinWeights.Unlimited,"Quality preset truncates authored corpse skin");}
                QualitySettings.SetQualityLevel(quality,false);
                Camera camera=new GameObject("Ragdoll review camera").AddComponent<Camera>();camera.tag="MainCamera";
                camera.backgroundColor=new Color(.14f,.18f,.2f);camera.clearFlags=CameraClearFlags.SolidColor;
                camera.fieldOfView=43;camera.nearClipPlane=.03f;camera.farClipPlane=150;
                Frame(camera,new Vector3(18,0,0),new Vector3(0,12,-20));
                var light=new GameObject("Sun").AddComponent<Light>();light.type=LightType.Directional;light.intensity=1.25f;
                light.shadows=LightShadows.Soft;light.transform.rotation=Quaternion.Euler(48,-35,0);
                QualitySettings.shadows=ShadowQuality.All;QualitySettings.shadowDistance=100;
                RenderSettings.ambientLight=new Color(.65f,.65f,.65f);
                var fill=new GameObject("Review fill").AddComponent<Light>();fill.type=LightType.Directional;fill.intensity=.55f;
                fill.transform.rotation=Quaternion.Euler(40,145,0);
                Material ground=Material("Ground",new Color(.38f,.33f,.24f));
                Material concrete=Material("Concrete",new Color(.42f,.43f,.41f));
                for(int s=0;s<4;s++)
                {
                    float center=s*12;
                    Box("Ground:"+s,new Vector3(center,-.2f,0),new Vector3(11,.4f,10),ground);
                    if(s==1)Ramp(center,ground);
                    if(s==2)for(int i=0;i<6;i++)
                        Box("Step "+i,new Vector3(center,(i+1)*.1f,-1.8f+(i+.5f)*.6f),new Vector3(9,(i+1)*.2f,.6f),concrete);
                    if(s==3)Box("Wall",new Vector3(center,1.2f,-1.05f),new Vector3(10,2.4f,.3f),concrete);
                }
                Physics.SyncTransforms();
                string baseUrl=new Uri(Path.Combine(Root,"public")+Path.DirectorySeparatorChar).AbsoluteUri.TrimEnd('/');
                string gariFile=Path.Combine(Root,"public",RoaEnemyModels.Url("kromkaGari").TrimStart('/'));
                // This task changes death presentation, not the accepted Rodin
                // sculpture/skin. Prevent accidental publication of its rejected
                // Hunyuan predecessor while running this acceptance scene.
                using(var sha=SHA256.Create())
                    Require(BitConverter.ToString(sha.ComputeHash(File.ReadAllBytes(gariFile))).Replace("-","").ToLowerInvariant()
                        =="476828b14cd690197fb356dde072122a179d963bd34fb173e7713e18c098a44b","Wrong Gari asset: accepted Rodin runtime required");
                var gariImport=new GltfImport(deferAgent:new UninterruptedDeferAgent());Imports.Add(gariImport);
                Require(await RoaEnemyModels.LoadAuthoredSkin(gariImport,new Uri(gariFile).AbsoluteUri,
                    new ImportSettings{AnimationMethod=AnimationMethod.Legacy}),"Gari import failed");
                string[] scenarios={"ground","slope","stairs","wall"};
                string[] firstArmor={"leather","metalArmor","ballisticVest","combatArmor"};
                string[] secondArmor={"heavyArmor","hazmatSuit","energySuit",null};
                string[] footwear={"boots","scoutBoots","reinforcedBoots","assaultBoots"};
                var candidateKeys=new HashSet<string>();
                var runtimeCandidateKeys=new HashSet<string>();
                var dormantCandidateKeys=new JArray();
                string candidateManifestHash=null;
                if(equipmentPass>=0)
                {
                    string manifestPath=Path.Combine(Root,"unity-client/Library/human-corpse-bindings/final-candidates/manifest.json");
                    Require(File.Exists(manifestPath),"Human equipment candidates manifest is missing");
                    byte[] manifestBytes=File.ReadAllBytes(manifestPath);
                    using(var hash=SHA256.Create())candidateManifestHash=BitConverter.ToString(
                        hash.ComputeHash(manifestBytes)).Replace("-","").ToLowerInvariant();
                    JObject manifest=JObject.Parse(System.Text.Encoding.UTF8.GetString(manifestBytes));
                    foreach(JObject entry in (JArray)manifest["entries"])
                    {
                        string key=(string)entry["key"];
                        Require(candidateKeys.Add(key),"Duplicate candidate mesh key");
                        JObject installedCatalog=JObject.Parse(File.ReadAllText(Path.Combine(Root,
                            "unity-client/Assets/Resources/RealmOfAshes/CorpseBindings/catalog.json")));
                        JObject installed=null;
                        foreach(JObject item in (JArray)installedCatalog["entries"])
                            if((string)item["key"]==key){installed=item;break;}
                        Require(installed!=null,"Candidate is not installed: "+key);
                        string installedPath=Path.Combine(Root,"unity-client/Assets/Resources",(string)installed["path"]+".bytes");
                        using(var digest=SHA256.Create())Require(BitConverter.ToString(digest.ComputeHash(
                            File.ReadAllBytes(installedPath))).Replace("-","").ToLowerInvariant()==(string)entry["bindingSHA256"],
                            "Installed binding differs from final candidate: "+key);
                        // RefreshArmor always provides a full garment, so
                        // UpdateIdentityMesh selects base_no_feet for armor
                        // with and without boots. Plain base masks are authored
                        // but cannot become active through EquipItems.
                        bool dormant=(string)entry["kind"]=="mask" &&
                            ((string)entry["binding"]).Contains("-apocalypse_base_") &&
                            !((string)entry["binding"]).Contains("base_no_feet_");
                        if(dormant)dormantCandidateKeys.Add(key);
                        else runtimeCandidateKeys.Add(key);
                    }
                    Require(candidateKeys.Count==44,"Expected all 44 human binding candidates");
                    Require(runtimeCandidateKeys.Count==42 && dormantCandidateKeys.Count==2,
                        "Human runtime candidate catalog changed; re-evaluate equipment coverage");
                    report["candidateCatalogCount"]=candidateKeys.Count;
                    report["runtimeReachableCandidateCount"]=runtimeCandidateKeys.Count;
                    report["dormantMaskKeys"]=dormantCandidateKeys;
                    report["candidateManifestSHA256"]=candidateManifestHash;
                }
                for(int s=0;s<4;s++)foreach(string species in humanOnly?new[]{"human"}:gariOnly?new[]{"gari"}:new[]{"human","gari"})
                foreach(string sex in humanOnly?new[]{"male","female"}:new[]{s==1?"female":"male"})
                {
                    if(humanScenario!="" && scenarios[s]!=humanScenario)continue;
                    float y=s==1?.05f+3*Mathf.Tan(12*Mathf.Deg2Rad):s==2?1.2f:0;
                    var root=new GameObject(species+":"+scenarios[s]+(humanOnly?":"+sex:""));root.transform.position=new Vector3(s*12+(species=="human"?(humanOnly && sex=="female"?2:-2):2),y,0);
                    var model=new GameObject("View");model.transform.SetParent(root.transform,false);
                    var actor=new Actor{species=species,scenario=scenarios[s],sex=sex,root=root,model=model,
                        start=root.transform.position,
                        armorId=equipmentPass<0?null:equipmentPass<2?firstArmor[s]:secondArmor[s],
                        footwearId=equipmentPass>=0 && equipmentPass%2==1?footwear[s]:null};
                    if(species=="human")
                    {
                        actor.view=model.AddComponent<RoaCharacterView>();
                        await actor.view.Load(baseUrl,new JObject{["sex"]=sex,["skinToneId"]="skin_03",["hairId"]="short_crop"});
                        Require(actor.view.Ready,"Human failed to load");
                        await actor.view.EquipWeapon(baseUrl,"pistol");
                        Require(actor.view.HeldWeapon!=null && actor.view.HeldWeapon.Ready,"Weapon failed to load");
                        if(equipmentPass>=0)
                        {
                            var equipped=new JObject();
                            if(actor.armorId!=null)equipped["armor"]=actor.armorId;
                            if(actor.footwearId!=null)equipped["boots"]=actor.footwearId;
                            if(equipmentRace && s==0 && sex=="male")
                            {
                                // Real first-load GLB task, with death already
                                // past its animation prefix. No fake pending flag.
                                actor.view.PrepareDeath(root.transform.position+Vector3.forward*3);
                                actor.view.SetDead(true);
                                var raceGround=model.GetComponent<RoaCorpseGrounding>();
                                Require(raceGround!=null,"Race corpse grounding missing");
                                raceGround.enabled=false;
                                await Task.Delay(Mathf.CeilToInt(
                                    RoaHybridRagdoll.Find("human").animationSeconds*1000)+100);
                                Task loading=actor.view.EquipItems(baseUrl,equipped);
                                Require(!loading.IsCompleted && actor.view.PendingEquipmentVisuals,
                                    "Race fixture did not start an actual asynchronous outfit load");
                                raceGround.enabled=true;
                                bool observedPendingFrame=false;
                                for(int tick=0;tick<100 && !loading.IsCompleted;tick++)
                                {
                                    await Task.Delay(16);
                                    if(!actor.view.PendingEquipmentVisuals)continue;
                                    observedPendingFrame=true;
                                    Require(raceGround.Hybrid==null || !raceGround.Hybrid.Started,
                                        "Physical corpse built before initial gear finished");
                                }
                                Require(observedPendingFrame,
                                    "No Play Mode frame observed while actual outfit load was pending");
                                await loading;
                                Require(!actor.view.PendingEquipmentVisuals,
                                    "Outfit counter remained pending after completion");
                                var raceSkin=model.GetComponentInChildren<RoaApocalypseCharacterSkin>(true);
                                Require(raceSkin!=null,"Race outfit skin missing");
                                raceSkin.SyncPose();
                                Require(raceSkin.ActiveArmorId==actor.armorId,
                                    "Race corpse did not receive authoritative armor");
                                var readyKeys=new JArray();
                                foreach(var renderer in model.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                                    if(renderer.enabled && renderer.gameObject.activeInHierarchy && renderer.sharedMesh!=null)
                                        readyKeys.Add("human|"+RoaCorpseMeshes.Key(renderer.sharedMesh).Replace(" (physical corpse only)",string.Empty));
                                Require(readyKeys.Count==2 &&
                                    (((string)readyKeys[0]).Contains("apocalypse_base_") ||
                                     ((string)readyKeys[0]).Contains("apocalypse_base_no_feet_")) !=
                                    (((string)readyKeys[1]).Contains("apocalypse_base_") ||
                                     ((string)readyKeys[1]).Contains("apocalypse_base_no_feet_")),
                                    "Race corpse did not expose body and garment before build: "+readyKeys);
                                for(int tick=0;tick<240 && (raceGround.Hybrid==null ||
                                    !raceGround.Hybrid.Started);tick++)await Task.Delay(16);
                                Require(raceGround.Hybrid!=null && raceGround.Hybrid.Started &&
                                    raceGround.Hybrid.ReboundSkinCount==readyKeys.Count,
                                    "Physical corpse did not bind both loaded outfit skins");
                                var raceHybrid=raceGround.Hybrid;
                                for(int tick=0;tick<800 && !raceHybrid.Settled;tick++)
                                    await Task.Delay(16);
                                Require(raceHybrid.Settled && raceHybrid.DynamicBodyCount==0,
                                    "Delayed-equipment physical corpse did not settle");
                                JObject raceStretch=SkinStretch(model,true,raceHybrid);
                                Bounds raceBounds=SkinBounds(model,out float raceGroundGap,
                                    out _,false);
                                Require((float?)raceStretch["ratio"]<2f,
                                    "Delayed-equipment corpse stretched authored cloth: "+raceStretch);
                                Require(raceHybrid.MaximumAngularExcess<3f &&
                                    raceHybrid.MaximumJointError<.10f,
                                    "Delayed-equipment corpse violated anatomical joint limits");
                                Require(raceHybrid.SupportContacts>0 && raceGroundGap>-.10f &&
                                    raceHybrid.AnatomicalPenetration<.025f,
                                    "Delayed-equipment corpse lacks support or penetrates floor: "+raceGroundGap);
                                Require(raceHybrid.SkinRebindError<.0001f,
                                    "Delayed-equipment skin changed its loaded handoff surface");
                                report["equipmentRace"]=new JObject{
                                    ["actualAsyncLoad"]=true,["pendingFrameObserved"]=observedPendingFrame,
                                    ["readyMeshKeys"]=readyKeys,
                                    ["reboundSkinCount"]=raceHybrid.ReboundSkinCount,
                                    ["settled"]=raceHybrid.Settled,
                                    ["skinFromAuthoredRest"]=raceStretch,
                                    ["maximumAngularExcess"]=raceHybrid.MaximumAngularExcess,
                                    ["maximumJointError"]=raceHybrid.MaximumJointError,
                                    ["supportContacts"]=raceHybrid.SupportContacts,
                                    ["minimumGroundGap"]=raceGroundGap,
                                    ["anatomicalPenetration"]=raceHybrid.AnatomicalPenetration,
                                    ["skinRebindError"]=raceHybrid.SkinRebindError,
                                    ["settledBounds"]=raceBounds.size.ToString("F3")};
                                actor.view.SetDead(false);
                                await Task.Delay(50);
                                raceSkin.SyncPose();
                                var revivedKeys=new HashSet<string>();
                                foreach(var renderer in model.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                                    if(renderer.enabled && renderer.gameObject.activeInHierarchy && renderer.sharedMesh!=null)
                                        revivedKeys.Add("human|"+RoaCorpseMeshes.Key(renderer.sharedMesh));
                                var expectedRevived=new HashSet<string>();
                                foreach(JToken key in readyKeys)expectedRevived.Add((string)key);
                                Require(RoaHybridRagdoll.ActiveCount==0 && raceGround.Hybrid==null &&
                                    revivedKeys.SetEquals(expectedRevived) &&
                                    raceSkin.ActiveArmorId==actor.armorId,
                                    "Race revival retained a proxy/temporary mesh or lost the loaded outfit");
                                ((JObject)report["equipmentRace"])["revivalRestoredOriginalSkins"]=true;
                            }
                            else await actor.view.EquipItems(baseUrl,equipped);
                            var skin=model.GetComponentInChildren<RoaApocalypseCharacterSkin>(true);
                            Require(skin!=null,"Human outfit skin is unavailable");
                            skin.SyncPose();
                            Require(skin.ActiveArmorId==actor.armorId &&
                                skin.ActiveFootwearId==actor.footwearId,
                                "Requested human equipment did not reach the active skin: "+root.name);
                        }
                        actor.animation=model.GetComponentInChildren<Animation>(true);
                    }
                    else
                    {
                        Require(await gariImport.InstantiateMainSceneAsync(model.transform),"Gari instantiate failed");
                        RoaEnemyModels.RestoreApprovedScale("kromkaGari",model.transform);
                        actor.animation=model.GetComponentInChildren<Animation>();
                        actor.grounding=model.AddComponent<RoaCorpseGrounding>();actor.grounding.ConfigureHybrid("gari");
                        actor.animation.Play("idle");
                    }
                    foreach(var skin in model.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                    {skin.updateWhenOffscreen=true;actor.canonicalFrames[skin]=root.transform.worldToLocalMatrix*skin.transform.localToWorldMatrix;}
                    actors.Add(actor);
                }
                await Task.Delay(200);
                if(equipmentPass>=0)
                {
                    Require(actors.Count==(humanScenario=="wall"?2:8),
                        "Equipment pass actor count differs from its declared scenario scope");
                    var observed=new HashSet<string>();var extra=new HashSet<string>();
                    foreach(Actor actor in actors)
                    {
                        foreach(SkinnedMeshRenderer skin in actor.model.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                        {
                            if(!skin.enabled || !skin.gameObject.activeInHierarchy || skin.sharedMesh==null)continue;
                            string key="human|"+RoaCorpseMeshes.Key(skin.sharedMesh);
                            actor.enabledMeshKeys.Add(new JObject{["renderer"]=skin.name,["key"]=key,
                                ["candidate"]=candidateKeys.Contains(key)});
                            if(candidateKeys.Contains(key))observed.Add(key);else extra.Add(key);
                        }
                        Require(actor.enabledMeshKeys.Count>0,"Outfit has no enabled skinned mesh: "+actor.root.name);
                    }
                    var observedList=new List<string>(observed);observedList.Sort(StringComparer.Ordinal);
                    var extraList=new List<string>(extra);extraList.Sort(StringComparer.Ordinal);
                    var covered=new JArray();foreach(string key in observedList)covered.Add(key);
                    var uncatalogued=new JArray();foreach(string key in extraList)uncatalogued.Add(key);
                    int[] expectedWallCandidateCounts={4,6,2,4};
                    int expectedCandidateCount=humanScenario=="wall"
                        ?expectedWallCandidateCounts[equipmentPass]:equipmentPass%2==0?10:18;
                    report["equipmentCoverage"]=new JObject{["actors"]=actors.Count,
                        ["scenarioFilter"]=humanScenario,
                        ["fullPass"]=humanScenario=="",
                        ["candidateCatalogCount"]=candidateKeys.Count,
                        ["runtimeReachableCandidateCount"]=runtimeCandidateKeys.Count,
                        ["dormantMaskKeys"]=dormantCandidateKeys,
                        ["expectedPassCandidateCount"]=expectedCandidateCount,
                        ["observedCandidateCount"]=observed.Count,
                        ["observedCandidateKeys"]=covered,["otherEnabledSkinKeys"]=uncatalogued};
                    check(observed.Count==expectedCandidateCount,
                        "Equipment pass "+equipmentPass+" enabled "+observed.Count+
                        " candidate skins; expected "+expectedCandidateCount);
                    if(humanScenario=="")
                    {
                        var across=new HashSet<string>(observed);
                        var participating=new HashSet<int>{equipmentPass};
                        for(int other=0;other<4;other++)
                        {
                            if(other==equipmentPass)continue;
                            string path=Path.Combine(Root,"art/reviews/human-equipment-ragdoll/pass-"+other,"report.json");
                            if(!File.Exists(path))continue;
                            JObject prior=JObject.Parse(File.ReadAllText(path));
                            JArray priorKeys=prior["equipmentCoverage"]?["observedCandidateKeys"] as JArray;
                            if((string)prior["status"]!="PASS" ||
                                (string)prior["candidateManifestSHA256"]!=candidateManifestHash ||
                                priorKeys==null)
                                continue;
                            participating.Add(other);
                            foreach(JToken token in priorKeys)across.Add((string)token);
                        }
                        var sortedAcross=new List<string>(across);sortedAcross.Sort(StringComparer.Ordinal);
                        var sortedPasses=new List<int>(participating);sortedPasses.Sort();
                        report["equipmentCoverage"]["passesWithMatchingManifest"]=JArray.FromObject(sortedPasses);
                        report["equipmentCoverage"]["observedAcrossPasses"]=JArray.FromObject(sortedAcross);
                        report["equipmentCoverage"]["observedAcrossPassesCount"]=across.Count;
                        if(participating.Count==4)
                            check(across.SetEquals(runtimeCandidateKeys),
                                "Four equipment passes did not cover all 42 runtime reachable candidate skins");
                    }
                }
                foreach(Actor actor in actors)actor.aliveHeight=SkinBounds(actor.model,out _,out _,false).size.y;
                if(humanScenario=="")
                {
                    Frame(camera,new Vector3(0,.4f,0),new Vector3(5,3,-8));
                    Capture(camera,"ground-alive.png",1600,900);
                }
                else
                {
                    Frame(camera,new Vector3(36,.4f,0),new Vector3(5,3,8));
                    Capture(camera,"wall-alive.png",1600,900);
                }
                int mainColliders=Physics.OverlapBox(new Vector3(18,1,0),new Vector3(25,5,7)).Length;
                foreach(Actor actor in actors)
                {
                    if(actor.view!=null){actor.view.PrepareDeath(actor.root.transform.position+Vector3.forward*3);actor.view.SetDead(true);actor.grounding=actor.model.GetComponent<RoaCorpseGrounding>();}
                    else
                    {
                        actor.grounding.SetDead(true,actor.animation,actor.root.transform);
                        actor.animation["death"].wrapMode=WrapMode.ClampForever;actor.animation.Play("death",PlayMode.StopAll);
                    }
                }
                for(int frame=0;frame<360;frame++)
                {
                    if(frame==35)
                    {actors[0].root.SetActive(false);await Task.Delay(50);actors[0].root.SetActive(true);}
                    foreach(Actor actor in actors)
                    {
                        if(actor.view==null)actor.grounding.PreparePose(Vector3.zero);
                        var hybrid=actor.grounding.Hybrid;
                        if(hybrid!=null && hybrid.Started)
                        {
                            if(gariOnly && !actor.anatomySeen)
                            {hybrid.ContactProbe=(bone,shape)=>actor.contactShapes.Add(ContactShape(bone,shape));actor.anatomySeen=true;}
                            actor.isolatedSeen|=hybrid.Isolated;actor.blendSeen|=hybrid.Blending;
                            if((gariOnly || humanOnly) && hybrid.OwnsPose && actor.skinSamples<3 &&
                                hybrid.SimulatedSeconds>=(actor.skinSamples==0?.5f:actor.skinSamples==1?1f:2f))
                            {
                                JObject moving=SkinStretch(actor.model,humanOnly);float ratio=(float)moving["ratio"];
                                actor.maximumMovingStretch=Mathf.Max(actor.maximumMovingStretch,ratio);actor.skinSamples++;
                                check(ratio<2f,actor.root.name+" stretched during fall: "+moving);
                                if(gariOnly)((JArray)training["motion"]).Add(SkinTrainingPose(actor));
                                else exportHuman(actor,"motion");
                            }
                            if(actor.view!=null && hybrid.Isolated && !actor.anatomySeen)
                            {
                                foreach(var definition in RoaHybridRagdoll.Find("human").parts)
                                    for(int scene=0;scene<SceneManager.sceneCount;scene++)
                                    {
                                        Scene physical=SceneManager.GetSceneAt(scene);
                                        if(!physical.isLoaded || !physical.name.StartsWith("CorpsePhysics:"))continue;
                                        foreach(GameObject go in physical.GetRootGameObjects())
                                            if(go.name==definition.bone)
                                                Require(Mathf.Abs(go.GetComponentInChildren<CapsuleCollider>().radius-definition.radius)<.0001f,
                                                    "Outfit changed anatomical capsule "+definition.bone);
                                    }
                                actor.anatomySeen=true;
                            }
                        }
                    }
                    if(frame==24)
                    {
                        Frame(camera,new Vector3(humanScenario=="wall"?36:0,.4f,0),
                            humanScenario=="wall"?new Vector3(5,3,8):new Vector3(5,3,-8));
                        Capture(camera,humanScenario=="wall"?"wall-during-fall.png":"ground-during-fall.png",1600,900);
                    }
                    await Task.Delay(25);
                }
                foreach(Actor actor in actors)
                {
                    var h=actor.grounding.Hybrid;
                    Require(h!=null && h.Started,actor.root.name+" fell back instead of ragdoll");
                    check(h.Settled && h.DynamicBodyCount==0,actor.root.name+" did not freeze physics");
                    check(actor.isolatedSeen,actor.root.name+" used gameplay physics scene");
                    check(actor.blendSeen,actor.root.name+" did not blend from animation");
                    check(Vector3.Distance(actor.start,actor.root.transform.position)<.001f,"Authoritative root moved");
                    check(h.MaximumJointError<(actor.species=="gari"?.01f:.10f),actor.root.name+" joint separation "+h.MaximumJointError);
                    check(h.SupportContacts>0,actor.root.name+" froze without environmental contact");
                    check(h.MaximumSpeed<.3f || (h.RestWindowSeconds>=.35f && h.RestWindowDrift<.008f),
                        actor.root.name+" froze while pose still moving: "+h.MaximumSpeed+" drift "+h.RestWindowDrift);
                    check(h.MaximumAngularExcess<3f,actor.root.name+" exceeded anatomical limits: "+h.MaximumAngularExcess);
                    Bounds bounds=SkinBounds(actor.model,out float minGroundGap,out float wallGap,actor.scenario=="wall");
                    JObject stretch=SkinStretch(actor.model);
                    if(humanOnly)exportHuman(actor,"normal");
                    ((JArray)report["actors"]).Add(new JObject{["scenario"]=actor.scenario,["species"]=actor.species,["sex"]=actor.sex,
                        ["armorId"]=actor.armorId,["footwearId"]=actor.footwearId,
                        ["enabledMeshKeysBeforeDeath"]=actor.enabledMeshKeys,
                        ["bodies"]=h.BodyCount,["seconds"]=h.SimulatedSeconds,["maxJointError"]=h.MaximumJointError,
                        ["maxBoneLengthError"]=h.MaximumBoneLengthError,
                        ["initialAnchorError"]=h.InitialAnchorError,
                        ["massProperties"]=JArray.FromObject(h.Masses),
                        ["partSupports"]=JArray.FromObject(h.Supports),
                        ["contactShapes"]=actor.contactShapes,
                        ["finalSpeed"]=h.MaximumSpeed,
                        ["restWindowSeconds"]=h.RestWindowSeconds,["restWindowDrift"]=h.RestWindowDrift,
                        ["maxAngularExcess"]=h.MaximumAngularExcess,["jointAngles"]=JArray.FromObject(h.Angles),
                        ["fastestPart"]=h.FastestPart,
                        ["skinRebindError"]=h.SkinRebindError,["corpseSkins"]=h.ReboundSkinCount,
                        ["skinStretch"]=stretch,
                        ["skinFromAuthoredRest"]=SkinStretch(actor.model,true),
                        ["maximumMovingStretch"]=actor.maximumMovingStretch,
                        ["droppedWeapons"]=h.DroppedWeaponCount,["tailBodyPairs"]=h.TailCollisionPairs,
                        ["releasedWeaponBodyContacts"]=h.ReleasedWeaponBodyContacts,
                        ["tailPenetration"]=h.TailPenetration,["anatomicalPenetration"]=h.AnatomicalPenetration,
                        ["supportContacts"]=h.SupportContacts,["minSurfaceGap"]=minGroundGap,["wallGap"]=wallGap,
                        ["lowestContact"]=LowestContact,
                        ["bounds"]=bounds.size.ToString("F3"),["frozen"]=h.Settled,["environmentColliders"]=h.EnvironmentColliderCount});
                    // Height above the supporting surface, not world AABB
                    // height: a fallen body spans several different stair levels.
                    float supportY=actor.start.y;
                    if(Physics.Raycast(bounds.center+Vector3.up*3,Vector3.down,out RaycastHit support,8))supportY=support.point.y;
                    check(bounds.max.y-supportY<1.25f,actor.root.name+" remained upright above support: "+(bounds.max.y-supportY));
                    if(actor.species=="gari" || humanOnly)
                    {
                        check(h.MaximumBoneLengthError<.015f,actor.root.name+" changed skeletal lengths: "+h.MaximumBoneLengthError);
                        check(h.InitialAnchorError<.001f,actor.root.name+" separated initial joint anchors: "+h.InitialAnchorError);
                        JObject extension=humanOnly?SkinStretch(actor.model,true):stretch;
                        check((float?)extension["ratio"]<2f,actor.root.name+" stretched skin: "+extension);
                    }
                    if(gariOnly)
                    {
                        JObject paws=PawGroundGaps(actor.model);
                        ((JObject)((JArray)report["actors"])[((JArray)report["actors"]).Count-1])["paws"]=paws;
                        foreach(var paw in paws)
                        {
                            var pawSupport=h.Supports.Find(p=>p.bone==paw.Key);
                            bool supported=pawSupport!=null && (pawSupport.staticContacts>0 || pawSupport.dynamicContacts>0);
                            check((float)paw.Value<.08f || supported,actor.root.name+" unsupported paw "+paw.Key+": "+paw.Value);
                        }
                        foreach(var mass in h.Masses)check(mass.gravity && !mass.kinematic && mass.kilograms>0,actor.root.name+" non-gravitating part "+mass.bone);
                    }
                    check(h.SkinRebindError<.0001f,actor.root.name+" corpse skin changed accepted handoff geometry");
                    check(h.AnatomicalPenetration<.025f,actor.root.name+" anatomical volume penetrates environment: "+h.AnatomicalPenetration);
                    if(actor.view!=null)
                    {
                        check(actor.anatomySeen,actor.root.name+" anatomy colliders not inspected");
                        check(h.DroppedWeaponCount==1,actor.root.name+" did not release weapon");
                        check(h.ReleasedWeaponBodyContacts>0,actor.root.name+" weapon cannot collide with corpse");
                        foreach(Transform original in actor.view.DeathDropVisuals())
                            foreach(Renderer renderer in original.GetComponentsInChildren<Renderer>())
                                check(!renderer.enabled || renderer.forceRenderingOff,actor.root.name+" weapon still visible in hand");
                        foreach(Transform weapon in h.DroppedWeaponVisuals)
                        {
                            Bounds w=default;bool first=true;
                            foreach(Renderer r in weapon.GetComponentsInChildren<Renderer>())
                            {if(first){w=r.bounds;first=false;}else w.Encapsulate(r.bounds);}
                            check(!first && Physics.Raycast(w.center+Vector3.up,Vector3.down,out RaycastHit hit,3) && w.min.y-hit.point.y<.1f,
                                actor.root.name+" dropped weapon floating above floor");
                        }
                    }
                    else
                    {
                        check(h.TailCollisionPairs==4,actor.root.name+" tail/body collision filter disabled");
                        check(h.TailPenetration<.012f,actor.root.name+" tail penetrates body: "+h.TailPenetration);
                        check(minGroundGap>-.10f,actor.root.name+" penetrates floor: "+minGroundGap);
                        check(actor.scenario!="wall" || wallGap>-.10f,actor.root.name+" penetrates wall: "+wallGap);
                    }
                }
                check(RoaHybridRagdoll.ActiveCount==0,"Settled ragdolls retain simulation slots");
                if(gariOnly)
                {
                    var names=new JArray();foreach(var part in RoaHybridRagdoll.Find("gari").parts)names.Add(part.bone);
                    training["bones"]=names;
                    training["triangles"]=JArray.FromObject(actors[0].model.GetComponentInChildren<SkinnedMeshRenderer>().sharedMesh.triangles);
                    foreach(var actor in actors)((JArray)training["normal"]).Add(SkinTrainingPose(actor));
                    File.WriteAllText(Path.Combine(Root,"unity-client/Library/gari-skin-training.json"),training.ToString(Formatting.None));
                }
                Require(mainColliders==Physics.OverlapBox(new Vector3(18,1,0),new Vector3(25,5,7)).Length,"Ragdolls changed gameplay colliders");
                for(int s=0;s<4;s++)
                {
                    if(humanScenario!="" && scenarios[s]!=humanScenario)continue;
                    float y=s==1?.5f:s==2?.5f:0;
                    Vector3 offset=s==3?new Vector3(6,4,7):new Vector3(5,4,-8);
                    Frame(camera,new Vector3(s*12+(gariOnly?2:0),y,0),offset*(gariOnly?.48f:.72f));
                    await Task.Delay(200);
                    Capture(camera,scenarios[s]+"-desktop.png",1600,900);Capture(camera,scenarios[s]+"-mobile.png",844,390);
                    Frame(camera,new Vector3(s*12+(gariOnly?2:0),y,0),new Vector3(-4,3,6)*(gariOnly?.65f:1));
                    Capture(camera,scenarios[s]+"-front.png",1600,900);
                }
                var unchanged=new List<Bounds>();foreach(Actor actor in actors)unchanged.Add(SkinBounds(actor.model,out _,out _,false));
                if(humanOnly)foreach(var actor in actors)
                {
                    Bounds body=SkinBounds(actor.model,out _,out _,false);
                    Frame(camera,body.center,new Vector3(4,3,actor.scenario=="wall"?6:-6)*.48f);
                    Capture(camera,actor.sex+"-"+actor.scenario+"-desktop.png",1600,900);
                    Capture(camera,actor.sex+"-"+actor.scenario+"-mobile.png",844,390);
                    Frame(camera,body.center,new Vector3(-4,2,6)*.48f);
                    Capture(camera,actor.sex+"-"+actor.scenario+"-front.png",1600,900);
                }
                if(gariOnly)
                {
                    foreach(var actor in actors)
                    {
                        Vector3 local=actor.model.transform.localPosition;
                        Vector3 before=SkinBounds(actor.model,out _,out _,false).center;
                        actor.model.transform.localPosition+=Vector3.up*.15f;
                        actor.grounding.Hybrid.Tick(actor.animation,actor.root.transform,20,0);
                        Require(Vector3.Distance(before,SkinBounds(actor.model,out _,out _,false).center)<.001f,
                            actor.root.name+" frozen skin moved with visual root reset");
                        actor.model.transform.localPosition=local;
                        actor.grounding.Hybrid.Tick(actor.animation,actor.root.transform,20,0);
                        Require(Vector3.Distance(before,SkinBounds(actor.model,out _,out _,false).center)<.001f,
                            actor.root.name+" frozen skin failed root frame restoration");
                    }
                    report["frozenVisualFramePreserved"]=true;
                }
                actors[0].root.SetActive(false);await Task.Delay(150);actors[0].root.SetActive(true);await Task.Delay(300);
                for(int i=0;i<actors.Count;i++)
                    Require(Vector3.Distance(unchanged[i].center,SkinBounds(actors[i].model,out _,out _,false).center)<.015f,"Frozen pose drifted/replayed after activation");
                foreach(Actor actor in actors)
                {
                    if(actor.view!=null)actor.view.SetDead(false);
                    else {actor.grounding.SetDead(false,actor.animation,actor.root.transform);actor.animation.Play("idle",PlayMode.StopAll);}
                }
                // Wait for the idle crossfade and visible-skin LateUpdate, not
                // only a wall-clock delay that can expire inside one slow frame.
                for(int frame=0;frame<40;frame++)
                {
                    await Task.Delay(25);bool standing=true;
                    foreach(Actor actor in actors)standing&=SkinBounds(actor.model,out _,out _,false).size.y>actor.aliveHeight*.85f;
                    if(standing)break;
                }
                var revival=new JArray();report["revival"]=revival;
                foreach(Actor actor in actors)
                {
                    Require(!actor.grounding.HybridOwnsPose,"Revival retained physical bones");
                    revival.Add(new JObject{["actor"]=actor.root.name,["height"]=SkinBounds(actor.model,out _,out _,false).size.y,
                        ["aliveHeight"]=actor.aliveHeight,["animationEnabled"]=actor.animation.enabled,
                        ["culling"]=actor.animation.cullingType.ToString(),["idleTime"]=actor.animation["idle"].time,
                        ["idleWeight"]=actor.animation["idle"].weight,["deathWeight"]=actor.animation["death"].weight,
                        ["idleEnabled"]=actor.animation["idle"].enabled,["deathEnabled"]=actor.animation["death"].enabled});
                    if(SkinBounds(actor.model,out _,out _,false).size.y<=actor.aliveHeight*.85f)
                    {Frame(camera,actor.start+Vector3.up*.5f,new Vector3(3,2,-5));Capture(camera,"revival-"+actor.species+"-"+actor.scenario+".png",1600,900);}
                    Require(SkinBounds(actor.model,out _,out _,false).size.y>actor.aliveHeight*.85f,
                        actor.root.name+" revival did not restore standing animation");
                }
                Require(RoaHybridRagdoll.ActiveCount==0,"Revival leaked physics scene");
                // A second fall stresses the real joint frames on all axes;
                // natural final poses alone do not exercise every angular stop.
                var kicked=new HashSet<Rigidbody>();var stress=new JArray();report["angularStress"]=stress;
                foreach(Actor actor in actors)
                {
                    if(actor.view!=null)actor.view.SetDead(true);
                    else
                    {
                        actor.grounding.SetDead(true,actor.animation,actor.root.transform);
                        actor.animation["death"].speed=1;actor.animation["death"].time=0;
                        actor.animation.Play("death",PlayMode.StopAll);
                    }
                }
                for(int frame=0;frame<440;frame++)
                {
                    foreach(Actor actor in actors)if(actor.view==null)actor.grounding.PreparePose(Vector3.zero);
                    for(int scene=0;scene<SceneManager.sceneCount;scene++)
                    {
                        Scene physical=SceneManager.GetSceneAt(scene);
                        if(!physical.isLoaded || !physical.name.StartsWith("CorpsePhysics:"))continue;
                        foreach(GameObject go in physical.GetRootGameObjects())
                            if(go.TryGetComponent<Rigidbody>(out var body) && kicked.Add(body))
                                body.angularVelocity=new Vector3(4,-4,4)*(kicked.Count%2==0?1:-1);
                    }
                    await Task.Delay(25);
                    bool done=true;foreach(Actor actor in actors)done&=actor.grounding.Hybrid!=null && actor.grounding.Hybrid.Settled;
                    if(done)break;
                }
                int expected=0;
                foreach(Actor actor in actors)
                {
                    var hybrid=actor.grounding.Hybrid;expected+=hybrid.BodyCount+hybrid.DroppedWeaponCount;
                    stress.Add(new JObject{["scenario"]=actor.scenario,["species"]=actor.species,["sex"]=actor.sex,["settled"]=hybrid.Settled,
                        ["maxAngularExcess"]=hybrid.MaximumAngularExcess,["jointAngles"]=JArray.FromObject(hybrid.Angles),
                        ["tailPenetration"]=hybrid.TailPenetration,["maxJointError"]=hybrid.MaximumJointError});
                    if(gariOnly || humanOnly)
                    {
                        JObject surface=SkinStretch(actor.model);
                        ((JObject)stress[stress.Count-1])["skinStretch"]=surface;
                        ((JObject)stress[stress.Count-1])["skinFromAuthoredRest"]=SkinStretch(actor.model,true);
                        JObject extension=humanOnly?SkinStretch(actor.model,true):surface;
                        check((float)extension["ratio"]<2f,actor.root.name+" stretched under angular stress: "+extension);
                        check(hybrid.MaximumJointError<.01f,actor.root.name+" stressed joint separation "+hybrid.MaximumJointError);
                        float floor=actor.scenario=="slope" || actor.scenario=="stairs"?.5f:0;
                        Frame(camera,new Vector3(actor.start.x,floor,actor.start.z),
                            new Vector3(5,4,actor.scenario=="wall"?8:-8)*.48f);
                        Capture(camera,(humanOnly?actor.sex+"-":"")+actor.scenario+"-stress.png",1600,900);
                    }
                    if(gariOnly)((JArray)training["stress"]).Add(SkinTrainingPose(actor));
                    if(humanOnly)exportHuman(actor,"stress");
                    Require(hybrid.TailPenetration<.012f,actor.root.name+" stressed tail penetrated torso");
                    Require(hybrid.Settled && hybrid.MaximumAngularExcess<3f,actor.root.name+" angular stress exceeded limits or failed to settle");
                    if(actor.view!=null)actor.view.SetDead(false);
                    else {actor.grounding.SetDead(false,actor.animation,actor.root.transform);actor.animation.Play("idle",PlayMode.StopAll);}
                }
                Require(kicked.Count==expected,"Angular stress did not reach every physical body: "+kicked.Count+"/"+expected);
                if(gariOnly)File.WriteAllText(Path.Combine(Root,"unity-client/Library/gari-skin-training.json"),training.ToString(Formatting.None));
                Require(RoaHybridRagdoll.ActiveCount==0,"Angular stress leaked physics scenes");
                if(gariOnly)
                {
                    await Task.Delay(30);
                    var temporary=Object.Instantiate(actors[0].model);
                    actors[0].root.SetActive(false);
                    temporary.name="Gari handoff and rollback";
                    temporary.transform.position=camera.transform.position+camera.transform.forward*2;
                    var animation=temporary.GetComponentInChildren<Animation>();
                    var skin=temporary.GetComponentInChildren<SkinnedMeshRenderer>();
                    Mesh original=skin.sharedMesh,invalid=Object.Instantiate(original);SkinQuality originalQuality=skin.quality;
                    var vertices=invalid.vertices;vertices[0]+=Vector3.up*.003f;invalid.vertices=vertices;skin.sharedMesh=invalid;
                    animation.Play("death",PlayMode.StopAll);animation["death"].time=.12f;animation.Sample();animation.enabled=true;
                    var transforms=temporary.GetComponentsInChildren<Transform>(true);
                    var positions=new Vector3[transforms.Length];var rotations=new Quaternion[transforms.Length];
                    for(int i=0;i<transforms.Length;i++){positions[i]=transforms[i].localPosition;rotations[i]=transforms[i].localRotation;}
                    using(var invalidPhysics=new RoaHybridRagdoll(temporary.transform,RoaHybridRagdoll.Find("gari"),Vector3.zero))
                        Require(!invalidPhysics.Tick(animation,temporary.transform,.2f,0),"Invalid skin unexpectedly accepted");
                    Require(animation.enabled && skin.sharedMesh==invalid,"Failed build did not restore animation/mesh");
                    for(int i=0;i<transforms.Length;i++)
                        Require(Vector3.Distance(positions[i],transforms[i].localPosition)<.0001f &&
                            Quaternion.Angle(rotations[i],transforms[i].localRotation)<.01f,"Failed build left displaced rig");
                    Require(RoaHybridRagdoll.ActiveCount==0,"Failed build leaked physics");
                    skin.sharedMesh=original;Object.Destroy(invalid);
                    temporary.transform.position=actors[0].start+Vector3.forward*2;
                    animation.Play("death",PlayMode.StopAll);animation["death"].time=1.1f;animation.Sample();
                    using(var late=new RoaHybridRagdoll(temporary.transform,RoaHybridRagdoll.Find("gari"),Vector3.zero))
                    {
                        Require(late.Tick(animation,temporary.transform,1.1f,0),"Late handoff failed");
                        Require(late.InitialAnchorError<.001f && late.SkinRebindError<.0001f,"Late handoff separated anchors or changed surface");
                        report["lateHandoffAnchorError"]=late.InitialAnchorError;report["lateHandoffSkinError"]=late.SkinRebindError;
                        var queued=Object.Instantiate(actors[0].model);
                        queued.transform.position=temporary.transform.position+Vector3.right*2;
                        var queuedAnimation=queued.GetComponentInChildren<Animation>();queuedAnimation.Play("death",PlayMode.StopAll);
                        using(var waiting=new RoaHybridRagdoll(queued.transform,RoaHybridRagdoll.Find("gari"),Vector3.zero))
                        {
                            queuedAnimation["death"].time=.2f;queuedAnimation.Sample();
                            Require(!waiting.Tick(queuedAnimation,queued.transform,.2f,0),"Build-slot reservation did not queue Gari");
                            queuedAnimation["death"].time=1.1f;queuedAnimation.Sample();
                            Require(!waiting.Tick(queuedAnimation,queued.transform,1.1f,0) &&
                                Mathf.Abs(queuedAnimation["death"].time-.12f)<.001f,"Queued Gari advanced legacy death pose");
                            int previousFrame=Time.frameCount;
                            for(int frame=0;frame<20 && Time.frameCount==previousFrame;frame++)await Task.Delay(25);
                            Require(waiting.Tick(queuedAnimation,queued.transform,1.2f,0) && waiting.InitialAnchorError<.001f &&
                                waiting.SkinRebindError<.0001f,"Queued Gari failed physical handoff");
                            report["queuedPrefixPreserved"]=true;
                        }
                        Object.Destroy(queued);
                        for(int step=0;step<610 && !late.Settled;step++)
                            Require(late.Tick(animation,temporary.transform,1.1f+step/60f,1f/60f),"Late physical fall fell back");
                        JObject lateSurface=SkinStretch(temporary,false,late);
                        JObject lateRest=SkinStretch(temporary,true,late);
                        report["lateFall"]=new JObject{["settled"]=late.Settled,["maxJointError"]=late.MaximumJointError,
                            ["skinStretch"]=lateSurface,["skinFromAuthoredRest"]=lateRest,["repairedSkins"]=late.RepairedSkinCount};
                        check(late.Settled && late.SupportContacts>0 && late.MaximumJointError<.01f,"Late physical fall failed support/joint checks");
                        check((float)lateSurface["ratio"]<2f,"Late physical fall stretched surface: "+lateSurface);
                        check(late.RepairedSkinCount>0 && (float)lateRest["ratio"]<2f,
                            "Late legacy distortion was retained: "+lateRest);
                        Frame(camera,temporary.transform.position+Vector3.up*.35f,new Vector3(5,4,-8)*.48f);
                        Capture(camera,"late-fall.png",1600,900);
                    }
                    Require(animation.enabled && skin.sharedMesh==original && skin.quality==originalQuality,"Late disposal did not restore model/quality");
                    Object.Destroy(temporary);report["failedBuildRollback"]=true;
                }
                Require(issues.Count==0,"Physical acceptance failed: "+issues.ToString(Formatting.None));
                report["status"]="PASS";
                report["checks"]=(humanScenario=="wall"?"Human male/female; wall only"
                    :(gariOnly?"Gari mass distribution, gravity and individual paw support":"Human male/female and Gari")+
                        "; ground/slope/stairs/wall")+
                    "; animated prefix/blend; isolated physical bodies/joints; contact; frozen pose; unchanged authority and gameplay colliders; reactivation; revival; angular stress; desktop/mobile";
                Debug.Log("[HybridRagdollProbe] PASS");
            }
            catch(Exception e){report["status"]="FAIL";report["error"]=e.ToString();Debug.LogException(e);}
            finally
            {
                RoaHybridRagdoll.AllowExperimentalSkin=previousExperimental;
                RoaHybridRagdoll.AllowCandidateSkin=previousCandidate;
                Time.captureDeltaTime=previousCaptureDelta;
                report["at"]=DateTime.UtcNow.ToString("o");File.WriteAllText(Path.Combine(Output,"report.json"),report.ToString());
                SessionState.SetInt(Key+".Code",report["status"].ToString()=="PASS"?0:1);
                SessionState.SetBool(Key+".Finished",true);EditorApplication.ExitPlaymode();
            }
        }

        static async void RunDetailsPlay()
        {
            var report=new JObject{["status"]="RUNNING",["scope"]="Dual weapons: independent fall and revival; Gari tail close views"};
            try
            {
                var camera=new GameObject("Detail camera").AddComponent<Camera>();camera.tag="MainCamera";
                camera.clearFlags=CameraClearFlags.SolidColor;camera.backgroundColor=new Color(.14f,.18f,.2f);
                camera.fieldOfView=43;camera.nearClipPlane=.03f;
                Frame(camera,new Vector3(0,.7f,0),new Vector3(0,3,-7));
                var sun=new GameObject("Sun").AddComponent<Light>();sun.type=LightType.Directional;sun.intensity=1.25f;
                sun.shadows=LightShadows.Soft;sun.transform.rotation=Quaternion.Euler(48,-35,0);
                RenderSettings.ambientLight=new Color(.65f,.65f,.65f);
                Box("Ground",new Vector3(0,-.2f,0),new Vector3(12,.4f,10),Material("Ground",new Color(.38f,.33f,.24f)));
                string url=new Uri(Path.Combine(Root,"public")+Path.DirectorySeparatorChar).AbsoluteUri.TrimEnd('/');
                var humanRoot=new GameObject("Dual weapon actor");humanRoot.transform.position=Vector3.left*2;
                var human=new GameObject("View");human.transform.SetParent(humanRoot.transform,false);
                var view=human.AddComponent<RoaCharacterView>();
                await view.Load(url,new JObject{["sex"]="male",["skinToneId"]="skin_03",["hairId"]="short_crop"});
                await view.EquipWeapon(url,"pistol");await view.EquipItems(url,new JObject{["offhand"]="pistol"});
                Require(view.HeldWeapon.Ready && view.OffhandWeaponReady,"Dual weapon load failed");
                var originalRenderers=new List<Renderer>();
                foreach(Transform weapon in view.DeathDropVisuals())originalRenderers.AddRange(weapon.GetComponentsInChildren<MeshRenderer>());
                var gari=new GameObject("Approved Gari");gari.transform.position=Vector3.right*2;
                var import=new GltfImport(deferAgent:new UninterruptedDeferAgent());Imports.Add(import);
                string path=Path.Combine(Root,"public",RoaEnemyModels.Url("kromkaGari").TrimStart('/'));
                Require(await RoaEnemyModels.LoadAuthoredSkin(import,new Uri(path).AbsoluteUri,
                    new ImportSettings{AnimationMethod=AnimationMethod.Legacy}),"Gari load failed");
                Require(await import.InstantiateMainSceneAsync(gari.transform),"Gari instantiate failed");
                RoaEnemyModels.RestoreApprovedScale("kromkaGari",gari.transform);
                var animation=gari.GetComponentInChildren<Animation>();animation.Play("idle");
                var grounding=gari.AddComponent<RoaCorpseGrounding>();grounding.ConfigureHybrid("gari");
                await Task.Delay(200);
                view.SetDead(true);grounding.SetDead(true,animation,gari.transform);animation.Play("death",PlayMode.StopAll);
                RoaHybridRagdoll humanPhysics=null;var starts=new Dictionary<Transform,Vector3>();
                float movement=0;bool fallCaptured=false,releaseCaptured=false;
                for(int frame=0;frame<440;frame++)
                {
                    await Task.Delay(25);
                    humanPhysics=human.GetComponent<RoaCorpseGrounding>().Hybrid;
                    if(humanPhysics!=null && humanPhysics.Started)
                    {
                        foreach(Transform weapon in humanPhysics.DroppedWeaponVisuals)
                        {
                            if(!starts.ContainsKey(weapon))starts.Add(weapon,weapon.position);
                            movement=Mathf.Max(movement,Vector3.Distance(starts[weapon],weapon.position));
                        }
                        if(!releaseCaptured)
                        {
                            Frame(camera,humanRoot.transform.position+new Vector3(0,.6f,0),new Vector3(2,1.4f,-2.5f));
                            Capture(camera,"weapon-release.png",1600,900);releaseCaptured=true;
                        }
                        if(!fallCaptured && humanPhysics.SimulatedSeconds>.3f)
                        {
                            Capture(camera,"weapon-falling.png",1600,900);fallCaptured=true;
                        }
                        if(humanPhysics.Settled && grounding.Hybrid!=null && grounding.Hybrid.Settled)break;
                    }
                }
                Require(humanPhysics!=null && humanPhysics.Settled && grounding.Hybrid.Settled,"Detail fall did not settle");
                Require(humanPhysics.DroppedWeaponCount==2 && movement>.2f,"Weapons did not fall independently: "+movement);
                foreach(var renderer in originalRenderers)Require(!renderer.enabled || renderer.forceRenderingOff,"Original weapon retained in hand: "+renderer.name);
                report["droppedWeapons"]=humanPhysics.DroppedWeaponCount;report["maximumTravelMetres"]=movement;
                report["releasedWeaponBodyContacts"]=humanPhysics.ReleasedWeaponBodyContacts;
                Require(humanPhysics.ReleasedWeaponBodyContacts>0,"Weapons retained release collision suppression");
                report["tailPenetration"]=grounding.Hybrid.TailPenetration;
                Frame(camera,humanRoot.transform.position+new Vector3(0,.25f,-.3f),new Vector3(1.8f,1.4f,-2.1f));
                Capture(camera,"weapon-landed.png",1600,900);Capture(camera,"weapon-landed-mobile.png",844,390);
                Vector3 tail=Vector3.zero;foreach(Transform bone in gari.GetComponentsInChildren<Transform>())if(bone.name=="Tail1")tail=bone.position;
                Frame(camera,tail,new Vector3(1.1f,.9f,-1.5f));Capture(camera,"tail-contact.png",1600,900);
                Capture(camera,"tail-contact-mobile.png",844,390);
                Frame(camera,tail,new Vector3(-1.1f,.65f,-1.3f));Capture(camera,"tail-contact-reverse.png",1600,900);
                view.SetDead(false);grounding.SetDead(false,animation,gari.transform);
                // Destroy is deferred until the end of the Unity frame; a
                // wall-clock delay can expire inside a slow capture frame.
                int remaining=0;
                for(int frame=0;frame<20;frame++)
                {
                    await Task.Delay(25);remaining=0;
                    foreach(Transform child in human.GetComponentsInChildren<Transform>(true))
                        if(child.name=="Dropped weapon visual")remaining++;
                    if(remaining==0)break;
                }
                foreach(var renderer in originalRenderers)Require(!renderer.forceRenderingOff,"Revival hid original weapon");
                report["droppedVisualsAfterRevival"]=remaining;
                Require(remaining==0,"Dropped weapon visuals leaked after revival");
                Require(RoaHybridRagdoll.ActiveCount==0,"Detail fall leaked physics worlds");
                report["status"]="PASS";report["revivalRestoredWeapons"]=true;
            }
            catch(Exception e){report["status"]="FAIL";report["error"]=e.ToString();Debug.LogException(e);}
            finally
            {
                report["at"]=DateTime.UtcNow.ToString("o");File.WriteAllText(Path.Combine(Output,"details.json"),report.ToString());
                SessionState.SetInt(Key+".Code",report["status"].ToString()=="PASS"?0:1);
                SessionState.SetBool(Key+".Finished",true);EditorApplication.ExitPlaymode();
            }
        }

        static JObject SkinTrainingPose(Actor actor)
        {
            Require(actor.grounding.Hybrid!=null && actor.grounding.Hybrid.ReboundSkinCount>0,
                actor.root.name+" has no physical corpse skin to export");
            var skin=actor.model.GetComponentInChildren<SkinnedMeshRenderer>();
            var mesh=new Mesh();skin.BakeMesh(mesh);
            var before=new JArray();foreach(var p in skin.sharedMesh.vertices)before.Add(new JArray(p.x,p.y,p.z));
            var after=new JArray();foreach(var p in mesh.vertices)after.Add(new JArray(p.x,p.y,p.z));
            var matrices=new JArray();var initialFrames=new JArray();var bones=skin.bones;var bind=skin.sharedMesh.bindposes;
            foreach(var part in RoaHybridRagdoll.Find("gari").parts)
            {
                int index=Array.FindIndex(bones,b=>b.name==part.bone);
                Matrix4x4 matrix=skin.transform.worldToLocalMatrix*bones[index].localToWorldMatrix*bind[index];
                var values=new JArray();for(int row=0;row<4;row++)for(int column=0;column<4;column++)values.Add(matrix[row,column]);
                matrices.Add(values);
                Matrix4x4 initial=bind[index].inverse;
                var frame=new JArray();for(int row=0;row<4;row++)for(int column=0;column<4;column++)frame.Add(initial[row,column]);
                initialFrames.Add(frame);
            }
            Object.Destroy(mesh);
            var joints=new JArray();
            foreach(var point in actor.grounding.Hybrid.InitialJointPositions(skin))joints.Add(new JArray(point.x,point.y,point.z));
            return new JObject{["scenario"]=actor.scenario,["seconds"]=actor.grounding.Hybrid.SimulatedSeconds,
                ["vertices"]=before,["rendered"]=after,["matrices"]=matrices,["joints"]=joints,["initialFrames"]=initialFrames,
                ["parents"]=JArray.FromObject(actor.grounding.Hybrid.InitialJointParents())};
        }
        static JObject PawGroundGaps(GameObject model)
        {
            var gaps=new Dictionary<string,float>{{"FrontFoot.L",float.PositiveInfinity},{"FrontFoot.R",float.PositiveInfinity},
                {"RearFoot.L",float.PositiveInfinity},{"RearFoot.R",float.PositiveInfinity}};
            var mesh=new Mesh();
            foreach(var skin in model.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                if(!skin.enabled || skin.sharedMesh==null)continue;
                skin.BakeMesh(mesh);var vertices=mesh.vertices;var weights=skin.sharedMesh.boneWeights;
                for(int v=0;v<vertices.Length;v++)
                {
                    BoneWeight w=weights[v];string bone=skin.bones[w.boneIndex0].name;
                    if(!gaps.ContainsKey(bone))continue;
                    Vector3 point=skin.transform.TransformPoint(vertices[v]);
                    if(Physics.Raycast(new Vector3(point.x,4,point.z),Vector3.down,out RaycastHit hit,8,~0,QueryTriggerInteraction.Ignore))
                        gaps[bone]=Mathf.Min(gaps[bone],point.y-hit.point.y);
                }
            }
            Object.Destroy(mesh);var result=new JObject();foreach(var pair in gaps)result[pair.Key]=pair.Value;return result;
        }

        static JObject SkinStretch(GameObject model,bool originalReference=false,RoaHybridRagdoll physical=null)
        {
            var result=new JObject();float worst=0;var bake=new Mesh();
            foreach(var skin in model.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                if(!skin.enabled || !skin.sharedMesh.isReadable)continue;
                var hybrid=physical??model.GetComponentInChildren<RoaCorpseGrounding>(true)?.Hybrid;
                skin.BakeMesh(bake);var handoff=hybrid?.HandoffCorpseVertices(skin)??skin.sharedMesh.vertices;var after=bake.vertices;var triangles=skin.sharedMesh.triangles;
                var original=((physical??model.GetComponentInChildren<RoaCorpseGrounding>(true)?.Hybrid)?.OriginalCorpseMesh(skin)??skin.sharedMesh).vertices;
                var before=originalReference?original:handoff;
                var weights=skin.sharedMesh.boneWeights;
                for(int i=0;i<triangles.Length;i++)
                {
                    int a=triangles[i],b=triangles[i-i%3+(i+1)%3];
                    float length=Vector3.Distance(before[a],before[b]);if(length<.02f)continue;
                    float ratio=Vector3.Distance(after[a],after[b])/length;
                    if(ratio<=worst)continue;worst=ratio;
                    var w=weights[a];var v=weights[b];
                    result=new JObject{["ratio"]=ratio,["reference"]=originalReference?"authoredRest":"handoff",["from"]=before[a].ToString(),["to"]=before[b].ToString(),
                        ["indexA"]=a,["indexB"]=b,["originalA"]=original[a].ToString("F5"),["originalB"]=original[b].ToString("F5"),
                        ["mesh"]=skin.name,["pivotA"]=skin.transform.InverseTransformPoint(skin.bones[w.boneIndex0].position).ToString("F5"),
                        ["bindA"]=skin.sharedMesh.bindposes[w.boneIndex0].inverse.GetColumn(3).ToString("F5"),
                        ["pivotB"]=skin.transform.InverseTransformPoint(skin.bones[v.boneIndex0].position).ToString("F5"),
                        ["bindB"]=skin.sharedMesh.bindposes[v.boneIndex0].inverse.GetColumn(3).ToString("F5"),
                        ["originalLength"]=Vector3.Distance(original[a],original[b]),["handoffLength"]=Vector3.Distance(handoff[a],handoff[b]),
                        ["a"]=skin.bones[w.boneIndex0].name+":"+w.weight0+"/"+skin.bones[w.boneIndex1].name+":"+w.weight1,
                        ["b"]=skin.bones[v.boneIndex0].name+":"+v.weight0+"/"+skin.bones[v.boneIndex1].name+":"+v.weight1};
                }
            }
            Object.Destroy(bake);return result;
        }
        static Bounds SkinBounds(GameObject model,out float gap,out float wallGap,bool wall)
        {
            var mesh=new Mesh();Bounds result=default;bool found=false;gap=wallGap=float.PositiveInfinity;
            LowestContact="";
            foreach(var skin in model.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                if(!skin.enabled || !skin.gameObject.activeInHierarchy)continue;
                skin.BakeMesh(mesh);
                var vertices=mesh.vertices;var weights=skin.sharedMesh.boneWeights;
                for(int vertex=0;vertex<vertices.Length;vertex++)
                {
                    Vector3 local=vertices[vertex];
                    Vector3 p=skin.transform.TransformPoint(local);
                    if(!found){result=new Bounds(p,Vector3.zero);found=true;}else result.Encapsulate(p);
                    float floor=float.NegativeInfinity;
                    int count=Physics.RaycastNonAlloc(new Vector3(p.x,4,p.z),Vector3.down,FloorHits,8,~0,QueryTriggerInteraction.Ignore);
                    for(int i=0;i<count;i++)if(FloorHits[i].point.y<=model.transform.parent.position.y+1.5f)
                        floor=Mathf.Max(floor,FloorHits[i].point.y);
                    if(!float.IsNegativeInfinity(floor) && p.y-floor<gap)
                    {
                        gap=p.y-floor;LowestContact=skin.name+" vertex "+vertex+" local "+local.ToString("F3")+" world "+p.ToString("F3");
                        if(weights!=null && vertex<weights.Length)LowestContact+=" bone "+skin.bones[weights[vertex].boneIndex0].name;
                    }
                    if(wall && p.y>0 && p.y<2.4f)wallGap=Mathf.Min(wallGap,p.z+.9f);
                }
            }
            Object.Destroy(mesh);return result;
        }
        static JObject ContactShape(string bone,Collider shape)
        {
            var result=new JObject{["bone"]=bone,["shape"]=shape.GetType().Name,["enabled"]=shape.enabled,
                ["position"]=shape.transform.position.ToString("F5"),["bounds"]=shape.bounds.ToString("F5")};
            if(shape is MeshCollider hull)
            {
                float outside=0,gap=float.PositiveInfinity;Vector3 lowest=default;
                foreach(Vector3 local in hull.sharedMesh.vertices)
                {
                    Vector3 p=hull.transform.TransformPoint(local);
                    outside=Mathf.Max(outside,Vector3.Distance(p,hull.ClosestPoint(p)));
                    int count=Physics.RaycastNonAlloc(new Vector3(p.x,4,p.z),Vector3.down,FloorHits,8,~0,QueryTriggerInteraction.Ignore);
                    for(int i=0;i<count;i++)if(FloorHits[i].point.y<=2.4f && p.y-FloorHits[i].point.y<gap)
                    {gap=p.y-FloorHits[i].point.y;lowest=p;}
                }
                result["cloudOutsideCookedHull"]=outside;result["cloudSurfaceGap"]=gap;result["lowestCloudPoint"]=lowest.ToString("F5");
            }
            return result;
        }
        static Material Material(string name,Color color)
        {
            var mat=new Material(Shader.Find("Universal Render Pipeline/Lit")){name=name};mat.SetColor("_BaseColor",color);return mat;
        }
        static void Box(string name,Vector3 at,Vector3 size,Material mat)
        {
            var go=GameObject.CreatePrimitive(PrimitiveType.Cube);go.name=name;go.transform.position=at;go.transform.localScale=size;go.GetComponent<Renderer>().sharedMaterial=mat;
        }
        static void Ramp(float x,Material mat)
        {
            var go=new GameObject("Slope 12 degrees");go.transform.position=new Vector3(x,0,0);
            float high=.05f+6*Mathf.Tan(12*Mathf.Deg2Rad);
            var mesh=new Mesh();mesh.vertices=new[]{new Vector3(-5,0,-3),new Vector3(5,0,-3),new Vector3(-5,0,3),new Vector3(5,0,3),
                new Vector3(-5,.05f,-3),new Vector3(5,.05f,-3),new Vector3(-5,high,3),new Vector3(5,high,3)};
            mesh.triangles=new[]{4,6,5,5,6,7,0,4,1,1,4,5,2,3,6,3,7,6,0,2,4,2,6,4,1,5,3,3,5,7};
            mesh.RecalculateNormals();mesh.RecalculateBounds();go.AddComponent<MeshFilter>().sharedMesh=mesh;go.AddComponent<MeshRenderer>().sharedMaterial=mat;go.AddComponent<MeshCollider>().sharedMesh=mesh;
        }
        static void Frame(Camera camera,Vector3 at,Vector3 offset){camera.transform.position=at+offset;camera.transform.LookAt(at);}
        static void Capture(Camera camera,string name,int width,int height)
        {
            var rt=RenderTexture.GetTemporary(width,height,24);var old=camera.targetTexture;var active=RenderTexture.active;
            try
            {
                camera.targetTexture=rt;camera.Render();RenderTexture.active=rt;
                var image=new Texture2D(width,height,TextureFormat.RGB24,false);image.ReadPixels(new Rect(0,0,width,height),0,0);image.Apply();
                File.WriteAllBytes(Path.Combine(Output,name),image.EncodeToPNG());Object.Destroy(image);
            }
            finally{camera.targetTexture=old;RenderTexture.active=active;RenderTexture.ReleaseTemporary(rt);}
        }
    }
}
#endif

