using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Net;
using RealmOfAshes.World;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.Rendering.Universal;

namespace RealmOfAshes.Game
{
    /// <summary>Explicit standalone measurement scene; never attached by game bootstrap.</summary>
    public sealed class RoaCrowdPlayerProbe : MonoBehaviour
    {
        public bool BuiltWithFrameTimings;
        static void Need(bool condition,string message) { if(!condition) throw new InvalidOperationException(message); }
        static async Task Wait(Func<bool> condition,string message,int seconds=120)
        {
            float end=Time.realtimeSinceStartup+seconds;
            while(!condition()){Need(Time.realtimeSinceStartup<end,message);await Awaitable.NextFrameAsync();}
        }
        static GameObject GameplayHud(GameObject host,RoaSocketClient socket,RoaRemotePlayers remotes,
            RoaAuthClient auth,JObject fixture,Camera camera,out RoaMobileControls mobile,out RoaHud hud)
        {
            typeof(RoaGameBootstrap).GetProperty("ActiveBaseUrl").SetValue(null,fixture["baseUrl"].ToString());
            var ui=new GameObject("Actual gameplay HUD benchmark");ui.transform.SetParent(host.transform,false);ui.SetActive(false);
            hud=ui.AddComponent<RoaHud>();hud.Socket=socket;
            mobile=ui.AddComponent<RoaMobileControls>();mobile.CanvasDriven=true;
            var quickbar=ui.AddComponent<RoaQuickbar>();quickbar.Configure(auth,socket,null,null,mobile,null);
            var minimap=ui.AddComponent<RoaMinimap>();minimap.Configure(null,remotes,null,null);
            var marker=new GameObject("Local minimap anchor");marker.transform.SetParent(ui.transform,false);
            marker.transform.position=new Vector3(0,0,-22);var player=marker.AddComponent<RoaPlayerController>();player.enabled=false;minimap.SetPlayer(player);
            var nameplates=ui.AddComponent<RoaActorNameplates>();nameplates.Configure(socket,null,remotes,camera);
            nameplates.SetPlayer(player);nameplates.Hud=hud;nameplates.CanvasDriven=true;
            var canvas=ui.AddComponent<RoaHudCanvas>();canvas.Configure(hud,quickbar,minimap,null,mobile);
            // Chat reads the gameplay phase from bootstrap. Keep its lifecycle
            // inactive: the real socket below owns authentication and joining.
            var context=new GameObject("Joined UI context");context.transform.SetParent(ui.transform,false);context.SetActive(false);
            var bootstrap=context.AddComponent<RoaGameBootstrap>();bootstrap.enabled=false;bootstrap.MobileControls=mobile;bootstrap.Socket=socket;
            var stage=typeof(RoaGameBootstrap).GetField("_stage",BindingFlags.Instance|BindingFlags.NonPublic);
            stage.SetValue(bootstrap,Enum.Parse(stage.FieldType,"InWorld"));
            ui.AddComponent<RoaChatCanvas>().Configure(bootstrap,socket);ui.SetActive(true);
            var definition=fixture["locationDefinition"]?.ToObject<LocationDefinition>();
            Need(definition!=null,"HUD benchmark requires the actual server location definition");minimap.SetLocation(definition);
            return ui;
        }
        async void Start()
        {
            string work=Environment.GetEnvironmentVariable("ROA_CROWD_WORK");
            if(string.IsNullOrEmpty(work)){Application.Quit(1);return;}
            string output=Path.Combine(work,"standalone");Directory.CreateDirectory(output);
            var report=new JObject{["status"]="RUNNING",["startedUtc"]=DateTime.UtcNow.ToString("o"),["modes"]=new JArray(),
                ["cpu"]=SystemInfo.processorType,["gpu"]=SystemInfo.graphicsDeviceName,["unity"]=Application.unityVersion,
                ["graphicsApi"]=SystemInfo.graphicsDeviceType.ToString(),["developmentBuild"]=Debug.isDebugBuild};
            report["frameTimingEnabledAtBuild"]=BuiltWithFrameTimings;
            try
            {
                Application.runInBackground=true;Application.targetFrameRate=-1;QualitySettings.vSyncCount=0;
                var fixture=JObject.Parse(File.ReadAllText(Path.Combine(work,"unity-fixture.json")));
                var camera=new GameObject("Camera").AddComponent<Camera>();camera.tag="MainCamera";
                camera.orthographic=true;camera.orthographicSize=12;camera.transform.position=new Vector3(0,27,-43);
                camera.transform.LookAt(new Vector3(0,0,-22));camera.clearFlags=CameraClearFlags.SolidColor;camera.backgroundColor=new Color(.13f,.15f,.17f);
                var light=new GameObject("Light").AddComponent<Light>();light.type=LightType.Directional;light.intensity=1.5f;light.transform.rotation=Quaternion.Euler(50,-25,0);
                bool shadowTest=Environment.GetEnvironmentVariable("ROA_CROWD_SHADOWS")=="1";
                light.shadows=shadowTest?LightShadows.Soft:LightShadows.None;report["directionalShadowsRequested"]=shadowTest;
                var floor=GameObject.CreatePrimitive(PrimitiveType.Plane);floor.transform.position=new Vector3(0,-.01f,-22);floor.transform.localScale=Vector3.one*8;
                var material=new Material(Shader.Find("Universal Render Pipeline/Lit"));material.SetColor("_BaseColor",new Color(.25f,.22f,.18f));floor.GetComponent<Renderer>().sharedMaterial=material;
                var host=new GameObject("Crowd");host.SetActive(false);var socket=host.AddComponent<RoaSocketClient>();var remotes=host.AddComponent<RoaRemotePlayers>();
                remotes.Socket=socket;remotes.BaseUrl=fixture["baseUrl"].ToString();remotes.ConfigureMovementFx(null,camera);host.SetActive(true);
                report["presentationTarget"]="Visible window backbuffer";
                report["hudPresentation"]="Authored screen overlays at full window resolution";
                report["skinningMode"]=Resources.Load<TextAsset>("CrowdProbeSkinningMode")?.text??"unknown";
                int movements=0,vitals=0;socket.OnRemotePlayerMoved+=_=>movements++;socket.OnPlayerVitals+=_=>vitals++;
                var auth=new RoaAuthClient(remotes.BaseUrl);
                foreach(string key in new[]{"Token","DeviceId","ClientInstanceId"})
                    typeof(RoaAuthClient).GetProperty(key).SetValue(auth,fixture[char.ToLowerInvariant(key[0])+key.Substring(1)].ToString());
                GameObject gameplayUi=null;RoaMobileControls mobile=null;RoaHud hud=null;
                if(Environment.GetEnvironmentVariable("ROA_CROWD_HUD")=="1")
                    gameplayUi=GameplayHud(host,socket,remotes,auth,fixture,camera,out mobile,out hud);
                report["gameplayHud"]=gameplayUi!=null;
                report["actorNameplates"]=gameplayUi!=null;
                socket.Connect(remotes.BaseUrl,auth,fixture["characterId"].ToString());
                await Wait(()=>socket.Phase==RoaSocketClient.ConnectionPhase.Joined,"Actual join failed",45);
                if(hud!=null)Need(hud.HasState,"Gameplay HUD did not receive the real joined state");
                Need(remotes.Count==200,"Expected 200 remote players");
                await Wait(()=>host.GetComponentsInChildren<RoaCharacterView>(true).Count(v=>v.Ready&&!v.PendingEquipmentVisuals)==200,"Native crowd did not load",180);
                var views=host.GetComponentsInChildren<RoaCharacterView>(true);
                report["nativeAnimationActors"]=views.Count(v=>v.GetComponent<RoaApocalypseCharacterSkin>()?.NativeAnimation==true);
                Need((int)report["nativeAnimationActors"]==views.Length,"Some actors retained the duplicate source animation rig");
                await VerifyOffscreenPresentation(camera,views,()=>movements,report);
                report["legacyPosePhaseBuckets"]=new JArray(views.Select(v=>v.GetComponent<RoaApocalypseCharacterSkin>().GetEntityId().GetHashCode()&7)
                    .GroupBy(n=>n).OrderBy(g=>g.Key).Select(g=>new JObject{["bucket"]=g.Key,["actors"]=g.Count()}));
                bool soak=Environment.GetEnvironmentVariable("ROA_CROWD_SOAK")=="1";
                bool traceFrames=Environment.GetEnvironmentVariable("ROA_CROWD_TRACE")=="1";
                int soakQuality=int.TryParse(Environment.GetEnvironmentVariable("ROA_CROWD_QUALITY"),out int requestedQuality)?requestedQuality:2;
                Need(soakQuality>=0&&soakQuality<QualitySettings.names.Length,"Invalid probe quality");
                int frameLimit=int.TryParse(Environment.GetEnvironmentVariable("ROA_CROWD_FPS_LIMIT"),out int requestedLimit)?requestedLimit:-1;
                if(int.TryParse(Environment.GetEnvironmentVariable("ROA_CROWD_QUEUE_FRAMES"),out int queuedFrames))
                {Need(queuedFrames>=1&&queuedFrames<=3,"Invalid frame queue");QualitySettings.maxQueuedFrames=queuedFrames;}
                report["maxQueuedFrames"]=QualitySettings.maxQueuedFrames;report["frameLimit"]=frameLimit;
                foreach(string context in soak?new[]{"sluiceCity"}:new[]{"crowd","sluiceCity"})
                {
                    if(context=="sluiceCity")
                    {
                        floor.SetActive(false);var loading=SceneManager.LoadSceneAsync("sluiceCity",LoadSceneMode.Additive);
                        await Wait(()=>loading.isDone,"Authored city did not load");
                        await Wait(()=>{var batch=UnityEngine.Object.FindFirstObjectByType<RoaCityRenderBatches>();return batch!=null&&batch.Ready;},
                            "City presentation preparation did not finish",45);
                    }
                    foreach(int quality in soak?new[]{soakQuality}:new[]{2,1,0}) foreach(var size in soak?new[]{new Vector2Int(1280,720)}:new[]{new Vector2Int(1280,720),new Vector2Int(844,390)})
                    {
                        RoaGraphicsQuality.Apply(quality);QualitySettings.vSyncCount=0;Application.targetFrameRate=frameLimit;remotes.ForceMobilePresentation=size.x<1000;
                        if(mobile!=null)mobile.ForceVisible=size.x<1000;
                        Screen.SetResolution(size.x,size.y,false);
                        camera.targetTexture=null;camera.aspect=(float)size.x/size.y;
                        for(int i=0;i<60;i++)await Awaitable.NextFrameAsync();
                        Canvas.ForceUpdateCanvases();await Awaitable.NextFrameAsync();
                        var recorders=new Dictionary<string,ProfilerRecorder>();
                        foreach(string marker in new[]{"ROA.RemotePlayers","ROA.VisiblePose","ROA.VisibleAppearance","ROA.VisibleRetarget","ROA.CharacterPresentation","ROA.Nameplates","ROA.HudRefresh","ROA.NetworkInbox"})
                            recorders[marker]=ProfilerRecorder.StartNew(ProfilerCategory.Scripts,marker,512);
                        foreach(string marker in new[]{"Draw Calls Count","Batches Count","Standard Draw Calls Count","SRP Batcher Draw Calls Count","BRG Draw Calls Count","Standard Instanced Draw Calls Count","SetPass Calls Count","Triangles Count","Vertices Count"})
                            recorders[marker]=ProfilerRecorder.StartNew(ProfilerCategory.Render,marker,512);
                        foreach(string marker in new[]{"Main Thread","Render Thread","Gfx.WaitForPresentOnGfxThread","WaitForTargetFPS"})
                            recorders[marker]=ProfilerRecorder.StartNew(ProfilerCategory.Internal,marker,512);
                        int beforeMovement=movements,beforeVitals=vitals;
                        int peakFarStateUpdates=0;
                        using var canvasTrace=Environment.GetEnvironmentVariable("ROA_CROWD_CANVAS_TRACE")=="1"?new RoaCanvasCallbackTrace():null;
                        var trace=traceFrames?new RoaCrowdFrameTrace():null;
                        var gpuTiming=Environment.GetEnvironmentVariable("ROA_CROWD_GPU_TIMING")=="1"?new RoaCrowdGpuTrace():null;
                        report["gcSliceNs"]=UnityEngine.Scripting.GarbageCollector.incrementalTimeSliceNanoseconds;
                        report["gcIncremental"]=UnityEngine.Scripting.GarbageCollector.isIncremental;
                        report["allocationCounterAvailable"]=RoaFrameWorkTrace.AllocationCounterAvailable;
                        using var gcBudget=new RoaIncrementalGcLease();
                        if(ulong.TryParse(Environment.GetEnvironmentVariable("ROA_CROWD_GC_SLICE_NS"),out ulong gcSlice))
                            UnityEngine.Scripting.GarbageCollector.incrementalTimeSliceNanoseconds=gcSlice;
                        else gcBudget.SetActive(true);
                        report["gcSliceAppliedNs"]=UnityEngine.Scripting.GarbageCollector.incrementalTimeSliceNanoseconds;
                        var times=new List<double>(soak?50000:480);var clock=System.Diagnostics.Stopwatch.StartNew();double previous=clock.Elapsed.TotalMilliseconds;
                        bool rawProfile=Environment.GetEnvironmentVariable("ROA_CROWD_RAW_PROFILE")=="1";
                        if(rawProfile){UnityEngine.Profiling.Profiler.logFile=Path.Combine(output,"allocation-profile.raw");UnityEngine.Profiling.Profiler.enableBinaryLog=true;UnityEngine.Profiling.Profiler.enableAllocationCallstacks=true;UnityEngine.Profiling.Profiler.enabled=true;}
                        string cpuMode=Environment.GetEnvironmentVariable("ROA_CROWD_CPU_PROFILE");
                        var cpuTrace=cpuMode=="1"||cpuMode=="timing"?new RoaCrowdCpuTrace(output,cpuMode=="1"):null;
                        double soakSeconds=double.TryParse(Environment.GetEnvironmentVariable("ROA_CROWD_SOAK_SECONDS"),out var requested)?Math.Max(60,requested):60;
                        string priorityMode=Environment.GetEnvironmentVariable("ROA_CROWD_PRIORITY_TEST")??"on";
                        using var framePriority=new RoaMainThreadPriorityLease();
                        var priorityChanges=new List<(int Frame,double Elapsed,bool Enabled)>(32);
                        bool? priorityActive=null;
                        bool previousFocus=Application.isFocused;
                        int focusedFrames=0,focusedFramesOverBudget=0;
                        double focusedMs=0,focusedWorstMs=0;
                        for(int i=0;i<480||(soak&&clock.Elapsed.TotalSeconds<soakSeconds);i++)
                        {
                            bool requestedPriority=priorityMode=="on"||priorityMode=="alternate"&&((int)(clock.Elapsed.TotalSeconds/10)&1)==1;
                            if(priorityActive!=requestedPriority){framePriority.SetActive(requestedPriority);priorityActive=requestedPriority;priorityChanges.Add((Time.frameCount,clock.Elapsed.TotalMilliseconds,requestedPriority));}
                            await Awaitable.NextFrameAsync();double now=clock.Elapsed.TotalMilliseconds;
                            double frameMs=now-previous;bool currentFocus=Application.isFocused,focused=previousFocus&&currentFocus;
                            if(focused){focusedFrames++;focusedMs+=frameMs;focusedWorstMs=Math.Max(focusedWorstMs,frameMs);if(frameMs>1000.0/60)focusedFramesOverBudget++;}
                            times.Add(frameMs);trace?.Capture(now,frameMs,movements,vitals,focused);cpuTrace?.Capture(now);gpuTiming?.Capture(now);previous=now;previousFocus=currentFocus;
                            peakFarStateUpdates=Math.Max(peakFarStateUpdates,remotes.LastFrameFarStateUpdates);
                            if(rawProfile&&now>8000){UnityEngine.Profiling.Profiler.enabled=false;UnityEngine.Profiling.Profiler.enableBinaryLog=false;UnityEngine.Profiling.Profiler.enableAllocationCallstacks=false;rawProfile=false;}
                        }
                        framePriority.SetActive(false);
                        File.WriteAllText(Path.Combine(output,"frame-priority.json"),new JObject{["mode"]=priorityMode,["changes"]=new JArray(priorityChanges.Select(v=>new JObject{["frame"]=v.Frame,["elapsedMs"]=v.Elapsed,["enabled"]=v.Enabled}))}.ToString());
                        canvasTrace?.Save(output);
                        cpuTrace?.Save();
                        trace?.Save(Path.Combine(output,context+"-q"+quality+"-"+size.x+"x"+size.y));
                        gpuTiming?.Save(Path.Combine(output,context+"-q"+quality+"-"+size.x+"x"+size.y));
                        var cpu=new JObject();var renderCounts=new JObject();
                        foreach(var item in recorders)
                        {
                            var r=item.Value;r.Stop();var samples=r.Valid?r.ToArray():Array.Empty<ProfilerRecorderSample>();
                            bool counter=item.Key.EndsWith("Count",StringComparison.Ordinal);
                            (counter?renderCounts:cpu)[item.Key]=r.Valid&&samples.Length>0
                                ?(JToken)(samples.Average(s=>(double)s.Value)/(counter?1:1000000)):JValue.CreateNull();r.Dispose();
                        }
                        Need(socket.Phase==RoaSocketClient.ConnectionPhase.Joined&&remotes.Count==200,"Crowd disconnected");
                        Need(peakFarStateUpdates<=(size.x<1000||quality<=1?64:96),"Distant presentation exceeded its frame work limit");
                        Need(movements>beforeMovement+200&&vitals>beforeVitals,"Live movement/vitals stopped");
                        double slowestElapsedMs=0,elapsedMs=0,slowestMs=0;
                        int framesOver60Budget=0;
                        foreach(double frameMs in times)
                        {
                            elapsedMs+=frameMs;
                            if(frameMs>1000.0/60)framesOver60Budget++;
                            if(frameMs>slowestMs){slowestMs=frameMs;slowestElapsedMs=elapsedMs;}
                        }
                        times.Sort();await Awaitable.EndOfFrameAsync();
                        var texture=ScreenCapture.CaptureScreenshotAsTexture();
                        File.WriteAllBytes(Path.Combine(output,context+"-q"+quality+"-"+size.x+"x"+size.y+".png"),texture.EncodeToPNG());Destroy(texture);
                        var batches=UnityEngine.Object.FindFirstObjectByType<RoaCityRenderBatches>();
                        if(context=="sluiceCity")Need(batches!=null&&batches.Ready&&batches.BatchedRenderers>0&&batches.FailedBatches==0,
                            "Saved city did not activate fixed-prop batching cleanly");
                        var sceneRenderers=UnityEngine.Object.FindObjectsByType<MeshRenderer>(FindObjectsSortMode.None).Where(r=>r.gameObject.scene.name=="sluiceCity").ToArray();
                        bool countedTriangles=renderCounts["Triangles Count"]!=null && renderCounts["Triangles Count"].Type!=JTokenType.Null
                            && renderCounts["Triangles Count"].Value<double>()>0;
                        int visibleSkins=views.SelectMany(v=>v.GetComponentsInChildren<SkinnedMeshRenderer>(true)).Count(r=>r.enabled&&r.isVisible);
                        Need(countedTriangles || !Debug.isDebugBuild && visibleSkins>0,
                            "No real frames rendered; keep the interactive player window visible for FPS measurement");
                        var labels=gameplayUi!=null?gameplayUi.GetComponent<RoaActorNameplates>():null;
                        ((JArray)report["modes"]).Add(new JObject{["context"]=context,["quality"]=QualitySettings.names[quality],["width"]=size.x,["height"]=size.y,
                            ["actors"]=200,["movements"]=movements-beforeMovement,["vitals"]=vitals-beforeVitals,["frames"]=times.Count,["sampleSeconds"]=times.Sum()/1000,
                            ["peakFarLocomotionUpdates"]=peakFarStateUpdates,
                            ["crowdMeshActors"]=views.Count(v=>v.CrowdMeshDetail&&v.PresentationTier==RoaActorPresentationTier.Far),
                            ["visibleSkinnedRenderers"]=visibleSkins,["renderCountersAvailable"]=countedTriangles,
                            ["gameplayHud"]=gameplayUi!=null,["pendingNetworkActions"]=socket.PendingMainThreadActions,
                            ["deferredNetworkFrames"]=socket.DeferredNetworkFrames,
                            ["cityMeshRenderers"]=sceneRenderers.Length,["staticBatchedCityRenderers"]=sceneRenderers.Count(r=>r.isPartOfStaticBatch),
                            ["cityBatchGroups"]=batches!=null?batches.BatchCount:0,["cityBatchFailures"]=batches!=null?batches.FailedBatches:0,
                            ["cityMeshDetailGroups"]=batches!=null?batches.MeshDetailGroups:0,
                            ["sharedLabelGraphicBatches"]=labels!=null?labels.SharedGraphicBatches:0,["compactLabelPlates"]=labels!=null?labels.CompactPlateCount:0,
                            ["cachedTextPlates"]=labels!=null?labels.CachedTextPlateCount:0,
                            ["shownPlates"]=labels!=null?labels.ShownPlateCount:0,["suppressedPlates"]=labels!=null?labels.SuppressedPlateCount:0,
                            ["renderScale"]=(QualitySettings.renderPipeline as UniversalRenderPipelineAsset)?.renderScale,
                            ["cityShadowProps"]=batches!=null?batches.GetComponent<RoaCityPropShadows>()?.Tracked:0,
                            ["cityReducedShadowProps"]=batches!=null?batches.GetComponent<RoaCityPropShadows>()?.ReducedCount:0,
                            ["cityBatcherPresent"]=batches!=null,["cityBatcherReady"]=batches!=null&&batches.Ready,
                            ["cityBatchCandidates"]=batches!=null?batches.Candidates:0,["cityBatchEligible"]=batches!=null?batches.EligibleRenderers:0,
                            ["frameMsMedian"]=times[times.Count/2],["frameMsP95"]=times[(int)(times.Count*.95)],
                            ["frameMsP99"]=times[(int)(times.Count*.99)],["frameMsMax"]=times.Last(),
                            ["fpsAverage"]=times.Count*1000/elapsedMs,["fpsWorstFrame"]=1000/slowestMs,
                            ["slowestFrameElapsedMs"]=slowestElapsedMs,["framesOver60FpsBudget"]=framesOver60Budget,
                            ["sustained60FpsObserved"]=framesOver60Budget==0,
                            ["focusedFrames"]=focusedFrames,["focusedSampleSeconds"]=focusedMs/1000,
                            ["focusedWorstFrameMs"]=focusedFrames>0?(JToken)focusedWorstMs:JValue.CreateNull(),
                            ["focusedFramesOver60FpsBudget"]=focusedFramesOverBudget,
                            ["sustained60FpsWhileFocusedObserved"]=focusedFrames>0&&focusedFramesOverBudget==0,
                            ["fpsMedian"]=1000/times[times.Count/2],["cpuMsPerFrame"]=cpu,["renderCounters"]=renderCounts,["cpuSamplesMax"]=512,
                            ["detailedPoses"]=views.Count(v=>v.PresentationTier==RoaActorPresentationTier.Near)});
                        File.WriteAllText(Path.Combine(output,"report.json"),report.ToString());
                    }
                }
                report["status"]="PASS";
            }
            catch(Exception error){report["status"]="FAIL";report["error"]=error.ToString();Debug.LogException(error);}
            finally{File.WriteAllText(Path.Combine(output,"report.json"),report.ToString());File.WriteAllText(Path.Combine(work,"unity-stop"),report["status"].ToString());Application.Quit(report["status"].ToString()=="PASS"?0:1);}
        }
        static async Task VerifyOffscreenPresentation(Camera camera,RoaCharacterView[] views,Func<int> movements,JObject report)
        {
            Vector3 cameraPosition=camera.transform.position,actorPosition=views[0].transform.position;
            int before=movements();
            try
            {
                camera.transform.position+=Vector3.right*300;
                await Wait(()=>views.All(v=>v.PresentationTier==RoaActorPresentationTier.Hidden)
                    &&movements()>before&&(views[0].transform.position-actorPosition).sqrMagnitude>.0001f,
                    "Offscreen actors lost networking/movement or retained visible pose work",15);
                await Awaitable.EndOfFrameAsync();
                Need(views.All(v=>v.NativePoseSampleFrame<0),"Offscreen actor evaluated native animation bones");
                report["offscreenActorsWithoutBoneSamples"]=views.Length;
                report["offscreenMovementEvents"]=movements()-before;
            }
            finally{camera.transform.position=cameraPosition;}
            await Awaitable.EndOfFrameAsync();await Awaitable.EndOfFrameAsync();
            int returned=views.Count(v=>v.PresentationTier!=RoaActorPresentationTier.Hidden);
            Need(returned>=180,"Crowd did not return when camera returned");
            report["actorsReturnedToView"]=returned;
        }
    }

    /// <summary>Opt-in diagnostic only. Bounded raw files avoid multi-GB profiler imports.</summary>
    sealed class RoaCrowdCpuTrace
    {
        readonly string output;
        readonly bool recordProfile;
        readonly long[,] rows=new long[50000,6];
        readonly JArray files=new JArray();
        int count,index,firstFrame;
        double segmentStart;
        string path;
#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
        [System.Runtime.InteropServices.DllImport("kernel32.dll")] static extern IntPtr GetCurrentThread();
        [System.Runtime.InteropServices.DllImport("kernel32.dll")] static extern bool QueryThreadCycleTime(IntPtr handle,out ulong cycles);
        [System.Runtime.InteropServices.DllImport("kernel32.dll")] static extern bool GetThreadTimes(IntPtr handle,out long creation,out long exit,out long kernel,out long user);
#endif
        public RoaCrowdCpuTrace(string output,bool recordProfile)
        {
            this.output=output;this.recordProfile=recordProfile;
            if(recordProfile){Directory.CreateDirectory(Path.Combine(output,"cpu-profiles"));StartSegment(0);}
            Capture(0);
        }
        void StartSegment(double now)
        {
            segmentStart=now;firstFrame=Time.frameCount;
            path=Path.Combine(output,"cpu-profiles","cpu-"+(index++).ToString("D3")+".raw");
            UnityEngine.Profiling.Profiler.logFile=path;
            UnityEngine.Profiling.Profiler.enableAllocationCallstacks=false;
            UnityEngine.Profiling.Profiler.enableBinaryLog=true;UnityEngine.Profiling.Profiler.enabled=true;
        }
        void StopSegment(double now)
        {
            UnityEngine.Profiling.Profiler.enabled=false;UnityEngine.Profiling.Profiler.enableBinaryLog=false;
            files.Add(new JObject{["path"]=path,["firstFrame"]=firstFrame,["lastFrame"]=Time.frameCount,
                ["startElapsedMs"]=segmentStart,["endElapsedMs"]=now});
        }
        public void Capture(double now)
        {
            if(count>=rows.GetLength(0))throw new InvalidOperationException("CPU diagnostic capacity exceeded");
            long kernel=0,user=0;ulong cycles=0;
#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
            var thread=GetCurrentThread();long creation,exit;
            if(!QueryThreadCycleTime(thread,out cycles)||!GetThreadTimes(thread,out creation,out exit,out kernel,out user))
                throw new InvalidOperationException("Main-thread CPU accounting unavailable");
#endif
            rows[count,0]=Time.frameCount;rows[count,1]=(long)(now*1000000);rows[count,2]=System.Diagnostics.Stopwatch.GetTimestamp();
            rows[count,3]=(long)cycles;rows[count,4]=kernel;rows[count,5]=user;count++;
            if(recordProfile&&now-segmentStart>=6000){StopSegment(now);StartSegment(now);}
        }
        public void Save()
        {
            if(recordProfile)StopSegment(rows[count-1,1]/1000000.0);
            File.WriteAllText(Path.Combine(output,"cpu-profiles.json"),new JObject{["qpcFrequency"]=System.Diagnostics.Stopwatch.Frequency,
                ["rotationFramesMustBeExcluded"]=true,["files"]=files}.ToString());
            using(var writer=new StreamWriter(Path.Combine(output,"thread-frames.csv")))
            {
                writer.WriteLine("frame,elapsedNs,qpc,threadCycles,threadKernel100ns,threadUser100ns");
                for(int i=0;i<count;i++){for(int j=0;j<6;j++){if(j>0)writer.Write(',');writer.Write(rows[i,j]);}writer.WriteLine();}
            }
        }
    }

    /// <summary>Explicit probe only: bounded preallocated per-frame data, written after measurement.</summary>
    sealed class RoaCrowdFrameTrace
    {
        const int Capacity=50000;
        readonly string[] names;
        readonly ProfilerRecorder[] recorders;
        readonly long[,] values;
        readonly long[,] calls;
        const int FrameColumns=11;
        readonly double[,] frames=new double[Capacity,FrameColumns];
        readonly long[,] work=new long[Capacity,(int)RoaFrameWorkTrace.Stage.Count*3];
        readonly JArray inventory=new JArray();
        int count;
        public RoaCrowdFrameTrace()
        {
            RoaFrameWorkTrace.Enable();
            var available=new List<Unity.Profiling.LowLevel.Unsafe.ProfilerRecorderHandle>();
            Unity.Profiling.LowLevel.Unsafe.ProfilerRecorderHandle.GetAvailable(available);
            var selected=new List<string>();var running=new List<ProfilerRecorder>();
            foreach(var handle in available)
            {
                var d=Unity.Profiling.LowLevel.Unsafe.ProfilerRecorderHandle.GetDescription(handle);
                string n=d.Name;
                inventory.Add(new JObject{["name"]=n,["category"]=d.Category.Name,["unit"]=d.UnitType.ToString()});
                if(n.StartsWith("ROA.")||n.Contains("Canvas")||n.StartsWith("UI.")||n.StartsWith("TMP")||n=="Main Thread"||n=="Render Thread"||n=="GC Allocated In Frame"
                    ||n=="GC Used Memory"||n=="GC Reserved Memory"||n=="GC.Collect"||n=="GarbageCollector.CollectIncremental"
                    ||n=="GC.Incremental.Collect"||n=="GC.Alloc"||n=="PlayerLoop"||n=="Gfx.WaitForPresentOnGfxThread"
                    ||n=="Gfx.WaitForRenderThread"||n=="WaitForTargetFPS"||n=="Semaphore.WaitForSignal"
                    ||n=="DXGI.WaitOnSwapChain"||n.Contains("Present")||n=="TimeUpdate.WaitForLastPresentationAndUpdateTime"
                    ||n=="BufferD3D12.Reinitialize"||n=="CreateResourceWithTag"||n=="ScheduleGeometryJobs"
                    ||d.Category.Name=="PlayerLoop"||n=="RenderLoop"
                    ||n=="Animation.Update"||n=="MeshSkinning.Update"||n=="RenderLoop.Draw"||n=="Camera.Render")
                {
                    if(selected.Contains(n))continue;
                    selected.Add(n);running.Add(ProfilerRecorder.StartNew(d.Category,n,1));
                }
            }
            names=selected.ToArray();recorders=running.ToArray();values=new long[Capacity,recorders.Length];calls=new long[Capacity,recorders.Length];
        }
        public void Capture(double now,double elapsed,int movement,int vitals,bool focused)
        {
            if(count==Capacity)return;
            frames[count,0]=Time.frameCount;frames[count,1]=now;frames[count,2]=elapsed;
            frames[count,3]=GC.CollectionCount(0);frames[count,4]=GC.CollectionCount(1);frames[count,5]=GC.CollectionCount(2);
            frames[count,6]=movement;frames[count,7]=vitals;
            frames[count,8]=focused?1:0;frames[count,9]=QualitySettings.vSyncCount;frames[count,10]=Application.targetFrameRate;
            for(int i=0;i<(int)RoaFrameWorkTrace.Stage.Count;i++)for(int j=0;j<3;j++)
                work[count,i*3+j]=RoaFrameWorkTrace.Read(Time.frameCount-1,(RoaFrameWorkTrace.Stage)i,j);
            for(int i=0;i<recorders.Length;i++){values[count,i]=recorders[i].LastValue;calls[count,i]=recorders[i].Count>0?recorders[i].GetSample(recorders[i].Count-1).Count:0;}
            count++;
        }
        public void Save(string path)
        {
            RoaFrameWorkTrace.Enabled=false;
            for(int i=0;i<recorders.Length;i++){var r=recorders[i];r.Stop();r.Dispose();}
            var culture=System.Globalization.CultureInfo.InvariantCulture;
            using(var writer=new StreamWriter(path+"-frames.csv"))
            {
                var workNames=new List<string>();
                for(int i=0;i<(int)RoaFrameWorkTrace.Stage.Count;i++)foreach(string field in new[]{"ns","bytes","calls"})workNames.Add("work."+(RoaFrameWorkTrace.Stage)i+"."+field);
                writer.WriteLine("frame,elapsedMs,frameMs,gc0,gc1,gc2,movement,vitals,focused,vSyncCount,targetFrameRate,"+string.Join(",",names)+","+string.Join(",",names.Select(n=>"calls."+n))+","+string.Join(",",workNames));
                for(int row=0;row<count;row++)
                {
                    for(int column=0;column<FrameColumns;column++){if(column>0)writer.Write(',');writer.Write(frames[row,column].ToString("R",culture));}
                    for(int column=0;column<recorders.Length;column++){writer.Write(',');writer.Write(values[row,column]);}
                    for(int column=0;column<recorders.Length;column++){writer.Write(',');writer.Write(calls[row,column]);}
                    for(int column=0;column<work.GetLength(1);column++){writer.Write(',');writer.Write(work[row,column]);}writer.WriteLine();
                }
            }
            File.WriteAllText(path+"-markers.json",inventory.ToString());
        }
    }

    /// <summary>Explicit native probe only. GPU samples can lag the current frame; zero means unavailable.</summary>
    sealed class RoaCrowdGpuTrace
    {
        const int Capacity=50000;
        readonly FrameTiming[] latest=new FrameTiming[1];
        readonly double[,] rows=new double[Capacity,8];
        int count;
        public void Capture(double now)
        {
            FrameTimingManager.CaptureFrameTimings();
            if(count==Capacity||FrameTimingManager.GetLatestTimings(1,latest)==0)return;
            FrameTiming timing=latest[0];
            rows[count,0]=Time.frameCount;rows[count,1]=now;rows[count,2]=timing.gpuFrameTime;
            rows[count,3]=timing.cpuFrameTime;rows[count,4]=timing.cpuMainThreadFrameTime;
            rows[count,5]=timing.cpuRenderThreadFrameTime;rows[count,6]=timing.cpuMainThreadPresentWaitTime;
            rows[count,7]=timing.frameStartTimestamp;count++;
        }
        public void Save(string path)
        {
            using var writer=new StreamWriter(path+"-gpu.csv");
            writer.WriteLine("frame,elapsedMs,gpuMs,cpuMs,cpuMainMs,cpuRenderMs,cpuPresentWaitMs,sampleTimestamp");
            var culture=System.Globalization.CultureInfo.InvariantCulture;
            for(int i=0;i<count;i++){for(int j=0;j<8;j++){if(j>0)writer.Write(',');writer.Write(rows[i,j].ToString("R",culture));}writer.WriteLine();}
        }
    }
}
