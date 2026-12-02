#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using RealmOfAshes.Net;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Unity.Profiling;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;

namespace RealmOfAshes.EditorTools
{
    [InitializeOnLoad]
    public static class RoaCrowdNetworkProbe
    {
        const string Pending = "RoaCrowdNetworkProbe.Pending";
        static RoaCrowdNetworkProbe()
        {
            EditorApplication.playModeStateChanged += state => {
                if (state == PlayModeStateChange.EnteredPlayMode && SessionState.GetBool(Pending, false))
                { SessionState.SetBool(Pending, false); RunAsync(); }
            };
        }
        [MenuItem("Realm of Ashes/Checks/200 player network and rendering")]
        public static void Run()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode) throw new InvalidOperationException("Start outside Play");
            if (Application.isBatchMode) EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            SessionState.SetBool(Pending, true); EditorApplication.isPlaying = true;
        }
        static void Need(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
        static JObject CheckRetarget(RoaCharacterView[] views)
        {
            var type = typeof(RoaApocalypseCharacterSkin);
            var retarget = type.GetMethod("RetargetBones", BindingFlags.Instance | BindingFlags.NonPublic);
            var bonesField = type.GetField("_bones", BindingFlags.Instance | BindingFlags.NonPublic);
            int checkedBones = 0, localBones = 0; float maxError = 0;
            foreach (var view in views.Take(3))
            {
                var skin = view.GetComponent<RoaApocalypseCharacterSkin>();
                var bones = (System.Collections.IEnumerable)bonesField.GetValue(skin);
                Quaternion savedRotation = view.transform.rotation;
                foreach (float yaw in new[]{0f,37f,179f,273f})
                {
                    view.transform.rotation = Quaternion.Euler(7,yaw,-4);
                    retarget.Invoke(skin,null);
                    foreach (object pair in bones)
                    {
                        var pairType = pair.GetType();
                        Transform source = (Transform)pairType.GetField("Source").GetValue(pair);
                        Transform target = (Transform)pairType.GetField("Target").GetValue(pair);
                        var offset = (Quaternion)pairType.GetField("Offset").GetValue(pair);
                        float error = Quaternion.Angle(source.rotation * offset,target.rotation);
                        maxError = Mathf.Max(maxError,error); checkedBones++;
                        if ((bool)pairType.GetField("UseLocalRotation").GetValue(pair)) localBones++;
                        Need(error < .12f,"Local retarget changed a visible bone's world rotation: " + target.name + " " + error);
                    }
                }
                view.transform.rotation = savedRotation; skin.SyncPose();
            }
            Need(localBones > checkedBones / 2,"Native skeletons did not use the cheaper local path");
            return new JObject { ["checkedBones"]=checkedBones,["localBones"]=localBones,["maxWorldRotationErrorDegrees"]=maxError };
        }
        static async Task Wait(Func<bool> ready, string message, float seconds = 120)
        {
            float end = Time.realtimeSinceStartup + seconds;
            while (!ready()) { if (Time.realtimeSinceStartup > end) throw new TimeoutException(message); await Awaitable.NextFrameAsync(); }
        }
        static async Task CheckVitalsAndEquipment(RoaSocketClient socket,RoaRemotePlayers remotes,GameObject stage)
        {
            var original=socket.Session.Players.First(p=>p.Id!=socket.Session.Id);
            Need(remotes.TryGetCharacterView(original.Id,out var view),"Missing actor for vitals probe");
            var snapshot=typeof(RoaRemotePlayers).GetMethod("HandleSnapshot",BindingFlags.Instance|BindingFlags.NonPublic);
            int revision=view.VisualRevision;
            for(int i=0;i<12;i++)snapshot.Invoke(remotes,new object[]{new List<PublicPlayer>{original}});
            Need(view.VisualRevision==revision && !view.PendingEquipmentVisuals,"An unchanged snapshot rebuilt remote equipment: weapon="+original.Weapon+", ready="+view.WeaponReady+", revision="+revision+"->"+view.VisualRevision+", pending="+view.PendingEquipmentVisuals);
            var changed=JObject.FromObject(original).ToObject<PublicPlayer>();
            changed.Equipment=changed.Equipment!=null?(JObject)changed.Equipment.DeepClone():new JObject();changed.Equipment["helmet"]="assaultHelmet";
            changed.Weapon="pistol";changed.Equipment["weapon"]="pistol";
            snapshot.Invoke(remotes,new object[]{new List<PublicPlayer>{changed}});
            await Wait(()=>!view.PendingEquipmentVisuals&&view.WeaponReady&&view.HasLoadedEquipment("helmet","assaultHelmet"),"Changed remote equipment was suppressed");
            revision=view.VisualRevision;
            for(int i=0;i<12;i++)snapshot.Invoke(remotes,new object[]{new List<PublicPlayer>{changed}});
            Need(view.VisualRevision==revision&&!view.PendingEquipmentVisuals,"Unchanged armed loadout rebuilt remote equipment");
            view.GetComponent<RoaApocalypseCharacterSkin>().SyncPose();
            Need(view.GetComponent<RoaApocalypseCharacterSkin>().ActiveHelmetPrefab==RoaApocalypseModels.Item("assaultHelmet"),"Changed helmet stayed on the legacy rig");
            snapshot.Invoke(remotes,new object[]{new List<PublicPlayer>{original}});await Wait(()=>!view.PendingEquipmentVisuals,"Equipment restore failed");
            view.GetComponent<RoaApocalypseCharacterSkin>().SyncPose();
            var hudGo=new GameObject("Vitals HUD probe");hudGo.transform.SetParent(stage.transform,false);hudGo.SetActive(false);
            var hud=hudGo.AddComponent<RoaHud>();hud.Socket=socket;hud.CanvasDriven=true;hudGo.SetActive(true);
            typeof(RoaHud).GetMethod("HandleJoined",BindingFlags.Instance|BindingFlags.NonPublic).Invoke(hud,new object[]{socket.Session});
            var apply=typeof(RoaSocketClient).GetMethod("ApplyPlayerVitalsFrame",BindingFlags.Instance|BindingFlags.NonPublic);
            var restore=new JArray(original.Id,original.Hp,original.MaxHp,original.Ap,original.MaxAp,0,0,original.Gathering??string.Empty);
            apply.Invoke(socket,new object[]{new JObject{["roomId"]=socket.Session.RoomId,["players"]=new JArray{
                new JArray(original.Id,75,120,33.5,100,6,123,"wood"),new JArray(socket.Session.Id,73,130,12.5,123,0,0,""),new JArray("short")}}});
            Need(hud.Hp==73&&hud.MaxHp==130&&Mathf.Abs(hud.Ap-12.5f)<.0001f&&hud.MaxAp==123,"Compact self vitals did not reach HUD");
            Need(view.Dead&&!remotes.TryGetTargetable(original.Id,out _,out _),"Compact downed/invisible state did not reach the actor");
            apply.Invoke(socket,new object[]{new JObject{["roomId"]="other-room",["players"]=new JArray{new JArray(socket.Session.Id,1,1,0,1,0,0,"")}}});
            Need(hud.Hp==73,"Vitals leaked across rooms");
            apply.Invoke(socket,new object[]{new JObject{["roomId"]=socket.Session.RoomId,["players"]=new JArray{restore}}});
            Need(!view.Dead && remotes.TryGetTargetable(original.Id,out _,out _),"Revealed/revived actor did not recover");
            UnityEngine.Object.Destroy(hudGo);
        }
        static async Task<string> CheckReferenceEquipment()
        {
            string file = Path.GetFullPath(Path.Combine(Application.dataPath,"../Temp/ApocalypseEquipmentProbe.txt"));
            RoaApocalypseEquipmentProbe.Run();
            var field = typeof(RoaApocalypseCharacterSkin).GetField("_bones",BindingFlags.Instance|BindingFlags.NonPublic);
            var revision = typeof(RoaApocalypseCharacterSkin).GetField("_appearanceRevision",BindingFlags.Instance|BindingFlags.NonPublic);
            float until = Time.realtimeSinceStartup + 180;
            while (!File.Exists(file))
            {
                Need(Time.realtimeSinceStartup<until,"Reference equipment probe timed out");
                foreach (var skin in UnityEngine.Object.FindObjectsByType<RoaApocalypseCharacterSkin>(FindObjectsInactive.Include,FindObjectsSortMode.None))
                {
                    var bones = (System.Collections.IList)field.GetValue(skin);
                    for(int i=0;i<bones.Count;i++)
                    {
                        object pair=bones[i]; pair.GetType().GetField("UseLocalRotation").SetValue(pair,false); bones[i]=pair;
                    }
                    revision.SetValue(skin,-1);
                }
                await Awaitable.NextFrameAsync();
            }
            return File.ReadAllText(file);
        }
        static async void RunAsync()
        {
            string work = Environment.GetEnvironmentVariable("ROA_CROWD_WORK") ?? "D:/tmp/kromka-crowd";
            string output = Path.GetFullPath(Path.Combine(Application.dataPath, "../Library/CrowdNetworkProbe")); Directory.CreateDirectory(output);
            var report = new JObject { ["status"] = "RUNNING", ["startedUtc"] = DateTime.UtcNow.ToString("o"), ["modes"] = new JArray() };
            File.WriteAllText(Path.Combine(output,"report.json"),report.ToString());
            var stage = new GameObject("Crowd probe"); Material material = null; RenderTexture target = null;
            int previousVsync = QualitySettings.vSyncCount, previousRate = Application.targetFrameRate;
            int previousQuality = QualitySettings.GetQualityLevel();
            var previousPipeline = QualitySettings.renderPipeline;
            try
            {
                QualitySettings.vSyncCount = 0; Application.targetFrameRate = -1;
                if (Environment.GetEnvironmentVariable("ROA_CROWD_EQUIPMENT_ONLY")=="1")
                {
                    string file = Path.GetFullPath(Path.Combine(Application.dataPath,"../Temp/ApocalypseEquipmentProbe.txt"));
                    RoaApocalypseEquipmentProbe.Run();
                    await Wait(()=>File.Exists(file),"Equipment probe did not complete",180);
                    report["maleFemaleEquipment"]=File.ReadAllText(file);
                    Need(File.ReadAllText(file).StartsWith("PASS:"),File.ReadAllText(file));
                    report["status"]="PASS"; return;
                }
                if (Environment.GetEnvironmentVariable("ROA_CROWD_EQUIPMENT_REFERENCE")=="1")
                {
                    report["referenceEquipmentResult"] = await CheckReferenceEquipment();
                    report["status"] = "DIAGNOSTIC"; return;
                }
                JObject fixture = JObject.Parse(File.ReadAllText(Path.Combine(work, "unity-fixture.json")));
                var cameraGo = new GameObject("Camera"); cameraGo.transform.SetParent(stage.transform, false); cameraGo.tag = "MainCamera";
                Camera camera = cameraGo.AddComponent<Camera>(); camera.orthographic = true; camera.orthographicSize = 12;
                camera.transform.position = new Vector3(0, 27, -43); camera.transform.LookAt(new Vector3(0, 0, -22));
                camera.clearFlags = CameraClearFlags.SolidColor; camera.backgroundColor = new Color(.13f,.15f,.17f);
                var lightGo = new GameObject("Light"); lightGo.transform.SetParent(stage.transform, false); var light = lightGo.AddComponent<Light>();
                light.type = LightType.Directional; light.intensity = 1.5f; light.transform.rotation = Quaternion.Euler(50,-25,0);
                var floor = GameObject.CreatePrimitive(PrimitiveType.Plane); floor.transform.SetParent(stage.transform, false);
                floor.transform.position = new Vector3(0,-.01f,-22); floor.transform.localScale = Vector3.one * 8;
                material = new Material(Shader.Find("Universal Render Pipeline/Lit")); material.SetColor("_BaseColor",new Color(.25f,.22f,.18f)); floor.GetComponent<Renderer>().sharedMaterial = material;
                var host = new GameObject("200 remote players"); host.transform.SetParent(stage.transform,false); host.SetActive(false);
                var socket = host.AddComponent<RoaSocketClient>(); var remotes = host.AddComponent<RoaRemotePlayers>();
                remotes.Socket = socket; remotes.BaseUrl = fixture["baseUrl"].ToString(); remotes.ConfigureMovementFx(null, camera);
                int updates = 0; socket.OnRemotePlayerMoved += _ => updates++;
                host.SetActive(true);
                var auth = new RoaAuthClient(remotes.BaseUrl);
                foreach (string key in new[]{"Token","DeviceId","ClientInstanceId"})
                    typeof(RoaAuthClient).GetProperty(key).SetValue(auth,fixture[char.ToLowerInvariant(key[0])+key.Substring(1)].ToString());
                socket.Connect(remotes.BaseUrl, auth, fixture["characterId"].ToString());
                await Wait(() => socket.Phase == RoaSocketClient.ConnectionPhase.Joined, "Actual Socket.IO join failed", 45);
                Need(remotes.Count == 200, "The real join did not contain 200 other players");
                Need(host.GetComponentsInChildren<RoaCharacterView>(true).Count(v=>v.Ready)<200,"Join instantiated every native rig in one frame");
                await Wait(() => host.GetComponentsInChildren<RoaCharacterView>(true).Count(v => v.Ready && !v.PendingEquipmentVisuals) == 200,
                    "200 actual character/equipment models did not load", 180);
                Need(updates > 0, "The real network delivered no remote movement");
                await CheckVitalsAndEquipment(socket,remotes,stage);
                report["compactVitalsAndEquipment"]="PASS";
                var apply = typeof(RoaSocketClient).GetMethod("ApplyPlayerFrame",BindingFlags.Instance|BindingFlags.NonPublic);
                PlayerMovement decoded = default; Action<PlayerMovement> capture = p => { if(p.Id == "codec-probe") decoded=p; };
                socket.OnRemotePlayerMoved += capture;
                apply.Invoke(socket,new object[]{new PlayerFrameEvent { RoomId=socket.Session.RoomId, Players=new JArray(
                    new JArray("codec-probe", 123, 1.25, -2.5, .4, -.3, .75, 7),
                    new JArray(socket.Session.Id, 124, 1, 2, 0, 0, 0, 0), new JArray("short")) }});
                Need(decoded.Id != null && decoded.Seq == 123 && decoded.Moving && decoded.Crouching && decoded.Turning
                    && Mathf.Abs(decoded.X-1.25f)<.0001f && Mathf.Abs(decoded.Vz+.3f)<.0001f,"Compact row decode changed motion semantics");
                decoded=default; apply.Invoke(socket,new object[]{new PlayerFrameEvent { RoomId="other-room",Players=new JArray(new JArray("codec-probe",125,0,0,0,0,0,0)) }});
                Need(decoded.Id==null,"Movement leaked from another location"); socket.OnRemotePlayerMoved -= capture;
                var inbox=new RoaPlayerFrameInbox();
                for(int seq=1;seq<=100;seq++)
                {
                    var rows=new JArray();for(int i=0;i<200;i++)rows.Add(new JArray("p"+i,seq,seq*.1,0,1,0,0,1));
                    Need(inbox.Offer("crowd",rows)==(seq==1),"A busy render thread accumulated multiple network callbacks");
                }
                inbox.Offer("crowd",new JArray { new JArray("p0",50,999,0,1,0,0,1) });
                var latest=inbox.Take(out string pendingRoom);
                Need(pendingRoom=="crowd" && latest.Count==200 && latest.All(r=>r[1].Value<int>()==100),"Queued obsolete or stale transforms survived coalescing");
                Need(inbox.Take(out _).Count==0,"Inbox retained drained transforms");
                inbox.Offer("old",new JArray { new JArray("old-p",1,0,0,0,0,0,0) });
                inbox.Offer("new",new JArray { new JArray("new-p",1,0,0,0,0,0,0) });
                Need(inbox.Take(out pendingRoom).Single()[0].Value<string>()=="new-p" && pendingRoom=="new","Location change mixed actor transforms");
                var views=host.GetComponentsInChildren<RoaCharacterView>(true);
                // Dense crowds cannot all request expensive procedural poses.
                remotes.ConfigureMovementFx(null,null);
                foreach(bool mobile in new[]{false,true})
                {
                    remotes.ForceMobilePresentation=mobile;
                    for(int i=0;i<3;i++)await Awaitable.NextFrameAsync();
                    Need(views.Count(v=>v.PresentationTier==RoaActorPresentationTier.Near)==(mobile?12:24),"Detailed crowd pose budget failed");
                }
                remotes.ConfigureMovementFx(null,camera);
                Need(RoaGraphicsQuality.RecommendedIndex(false,8192,2048,4,2)==0
                    && RoaGraphicsQuality.RecommendedIndex(false,16384,8192,8,2)==2
                    && RoaGraphicsQuality.RecommendedIndex(false,0,0,0,2)==2
                    && RoaGraphicsQuality.RecommendedIndex(true,8192,4096,8,2)==1,"Initial hardware quality selection failed");
                var authoredPipeline = (QualitySettings.renderPipeline ?? GraphicsSettings.defaultRenderPipeline) as UniversalRenderPipelineAsset;
                float authoredScale = authoredPipeline != null ? authoredPipeline.renderScale : 1f;
                float authoredShadows = authoredPipeline != null ? authoredPipeline.shadowDistance : 0f;
                RoaGraphicsQuality.Apply(0);
                var veryLow = QualitySettings.renderPipeline as UniversalRenderPipelineAsset;
                Need(veryLow!=null && veryLow!=authoredPipeline && veryLow.renderScale==1f && veryLow.shadowDistance==0f,
                    "Very Low did not apply an independent cheap URP profile");
                RoaGraphicsQuality.Apply(previousQuality); QualitySettings.vSyncCount=0;
                foreach(string context in Environment.GetEnvironmentVariable("ROA_CROWD_CITY")=="1" ? new[]{"crowd","sluiceCity"} : new[]{"crowd"})
                {
                if(context=="sluiceCity")
                {
                    floor.SetActive(false);
                    var loading = EditorSceneManager.LoadSceneAsyncInPlayMode("Assets/Scenes/Kromka/Locations/sluiceCity.unity",new LoadSceneParameters(LoadSceneMode.Additive));
                    await Wait(()=>loading.isDone,"Authored city did not load",120);
                }
                foreach(int quality in new[]{previousQuality,1}.Distinct())
                {
                RoaGraphicsQuality.Apply(quality); QualitySettings.vSyncCount=0;
                var pipeline = QualitySettings.renderPipeline as UniversalRenderPipelineAsset;
                if(quality<=1) Need(pipeline!=null && pipeline.shadowDistance==0f && pipeline.renderScale==1f
                    && !pipeline.supportsHDR && pipeline.msaaSampleCount==1,"Low URP quality did not reduce rendering cost");
                foreach(var size in new[]{new Vector2Int(1280,720),new Vector2Int(844,390)})
                {
                    remotes.ForceMobilePresentation=size.x<1000;
                    if(target!=null){camera.targetTexture=null;target.Release();UnityEngine.Object.Destroy(target);}
                    target=new RenderTexture(size.x,size.y,24);camera.targetTexture=target;camera.aspect=(float)size.x/size.y;
                    for(int i=0;i<20;i++)await Awaitable.NextFrameAsync();
                    var recorders = new Dictionary<string, ProfilerRecorder>();
                    foreach (string marker in new[]{"ROA.RemotePlayers","ROA.VisiblePose","ROA.VisibleAppearance","ROA.VisibleRetarget","ROA.VisibleFeet","ROA.CharacterPresentation"})
                        recorders.Add(marker, ProfilerRecorder.StartNew(ProfilerCategory.Scripts, marker, 128));
                    var times=new List<double>();var clock=System.Diagnostics.Stopwatch.StartNew();double previous=clock.Elapsed.TotalMilliseconds;
                    int startUpdates=updates;long allocated=GC.GetAllocatedBytesForCurrentThread();
                    var sampledView=views.First(v=>v.RemotePoseInterval>0);
                    var sampledSkin=sampledView.GetComponentInChildren<RoaApocalypseCharacterSkin>(true);
                    int startPoses=sampledSkin.PoseSampleCount;
                    for(int i=0;i<240;i++){await Awaitable.NextFrameAsync();double now=clock.Elapsed.TotalMilliseconds;times.Add(now-previous);previous=now;}
                    allocated=GC.GetAllocatedBytesForCurrentThread()-allocated;times.Sort();
                    var cpu = new JObject();
                    foreach (var item in recorders)
                    {
                        var recorder = item.Value; recorder.Stop();
                        cpu[item.Key] = recorder.Valid ? (JToken)(recorder.ToArray().Average(s => (double)s.Value) / 1000000) : JValue.CreateNull();
                        recorder.Dispose();
                    }
                    int poses=sampledSkin.PoseSampleCount-startPoses;
                    Need(poses>0 && poses<=Math.Ceiling(times.Sum()/1000/sampledView.RemotePoseInterval)+2,
                        "Far skin exceeded its pose sampling frequency");
                    Need(updates>startUpdates+200,"Motion stopped while rendering the crowd");
                    Need(socket.Phase==RoaSocketClient.ConnectionPhase.Joined && remotes.Count==200,"Crowd disconnected during rendering");
                    camera.Render();var image=new Texture2D(size.x,size.y,TextureFormat.RGB24,false);var before=RenderTexture.active;
                    RenderTexture.active=target;image.ReadPixels(new Rect(0,0,size.x,size.y),0,0);image.Apply();File.WriteAllBytes(Path.Combine(output,context+"-q"+quality+"-"+size.x+"x"+size.y+".png"),image.EncodeToPNG());RenderTexture.active=before;UnityEngine.Object.Destroy(image);
                    ((JArray)report["modes"]).Add(new JObject { ["context"]=context,["quality"]=QualitySettings.names[quality],
                        ["renderScale"]=pipeline!=null?pipeline.renderScale:1f,["shadowDistance"]=pipeline!=null?pipeline.shadowDistance:0f,
                        ["width"]=size.x,["height"]=size.y,["actors"]=200,["updates"]=updates-startUpdates,
                        ["editorFrameMsMedian"]=times[120],["editorFrameMsP95"]=times[228],
                        ["farPoseSamples"]=poses,["detailedPoses"]=views.Count(v=>v.PresentationTier==RoaActorPresentationTier.Near),
                        ["scriptCpuMsPerFrame"]=cpu,["drawCalls"]=UnityStats.drawCalls,["triangles"]=UnityStats.triangles,
                        ["managedBytesPerFrame"]=allocated>0?(JToken)(allocated/240):JValue.CreateNull() });
                    File.WriteAllText(Path.Combine(output,"report.json"),report.ToString());
                }
                }
                }
                if(SceneManager.GetSceneByName("sluiceCity").isLoaded)
                {
                    var unloading=SceneManager.UnloadSceneAsync("sluiceCity");
                    await Wait(()=>unloading.isDone,"Authored city did not unload");
                }
                RoaGraphicsQuality.Apply(previousQuality); QualitySettings.vSyncCount=0;
                Need(authoredPipeline==null || (authoredPipeline.renderScale==authoredScale && authoredPipeline.shadowDistance==authoredShadows),
                    "Runtime quality changed the authored pipeline asset");
                report["graphicsQualityIsolation"]="PASS";
                var rejoin=typeof(RoaRemotePlayers).GetMethod("HandleJoined",BindingFlags.Instance|BindingFlags.NonPublic);
                report["retargetEquivalence"] = CheckRetarget(views);
                var sampleView = views[0]; var sampleSkin = sampleView.GetComponent<RoaApocalypseCharacterSkin>();
                sampleSkin.SyncPose(); int appearanceCount = sampleSkin.AppearanceRefreshCount;
                for(int i=0;i<40;i++) sampleSkin.SyncPose();
                Need(sampleSkin.AppearanceRefreshCount==appearanceCount,"Unchanged equipment was rebuilt with every pose");
                var late = typeof(RoaApocalypseCharacterSkin).GetMethod("LateUpdate",BindingFlags.Instance|BindingFlags.NonPublic);
                sampleView.SetPresentationLod(RoaActorPresentationTier.Hidden); int hiddenCount=sampleSkin.PoseSampleCount;
                for(int i=0;i<10;i++) late.Invoke(sampleSkin,null);
                Need(sampleSkin.PoseSampleCount==hiddenCount,"Fog-hidden actors still retarget their skeleton");
                sampleView.SetPresentationLod(RoaActorPresentationTier.Far); late.Invoke(sampleSkin,null);
                Need(sampleSkin.PoseSampleCount==hiddenCount+1,"A revealed actor did not restore its current pose immediately");
                report["unchangedEquipment"]="PASS"; report["hiddenPoseResume"]="PASS";
                remotes.Clear();rejoin.Invoke(remotes,new object[]{socket.Session});await Awaitable.NextFrameAsync();
                remotes.Clear();rejoin.Invoke(remotes,new object[]{socket.Session});
                await Wait(()=>host.GetComponentsInChildren<RoaCharacterView>(true).Count(v=>v.Ready&&!v.PendingEquipmentVisuals)==200,"Queued model loads did not recover after a room reset",120);
                Need(remotes.Count==200,"Old queued actors leaked into the new room");
                report["queuedModelLoading"]="PASS";report["roomResetDuringLoad"]="PASS";
                remotes.Clear();
                string wardrobe = Path.GetFullPath(Path.Combine(Application.dataPath,"../Temp/ApocalypseEquipmentProbe.txt"));
                RoaApocalypseEquipmentProbe.Run();
                await Wait(()=>File.Exists(wardrobe),"Male/female wardrobe probe did not complete",180);
                Need(File.ReadAllText(wardrobe).StartsWith("PASS:"),File.ReadAllText(wardrobe));
                report["maleFemaleEquipment"]=File.ReadAllText(wardrobe);
                report["status"]="PASS"; Debug.Log("[CROWD] PASS: actual network, 200 loaded avatars, desktop/mobile frames and room isolation");
            }
            catch(Exception error){report["status"]="FAIL";report["error"]=error.ToString();Debug.LogException(error);}
            finally
            {
                File.WriteAllText(Path.Combine(output,"report.json"),report.ToString());
                File.WriteAllText(Path.Combine(work,"unity-stop"),report["status"].ToString());
                QualitySettings.SetQualityLevel(previousQuality,true); QualitySettings.renderPipeline=previousPipeline;
                QualitySettings.vSyncCount=previousVsync;Application.targetFrameRate=previousRate;
                if(target!=null){target.Release();UnityEngine.Object.Destroy(target);}if(material!=null)UnityEngine.Object.Destroy(material);UnityEngine.Object.Destroy(stage);
                EditorApplication.isPlaying=false;if(Application.isBatchMode)EditorApplication.Exit(report["status"].ToString()=="PASS"?0:1);
            }
        }
    }
}
#endif
