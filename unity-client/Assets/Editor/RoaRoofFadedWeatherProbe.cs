#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using Unity.Profiling;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;
using Profiler = UnityEngine.Profiling.Profiler;

namespace RealmOfAshes.EditorTools
{
    // Behavioral fixture in actual Play Mode, not a natural camera/frame benchmark.
    [InitializeOnLoad]
    public static class RoaRoofFadedWeatherProbe
    {
        const string Key = "RoaRoofFadedWeatherProbe";
        const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        static readonly Color Dry = new Color(.65f, .55f, .38f, 1f);
        static readonly List<Object> Owned = new List<Object>();
        static readonly List<Material> DestroyPending = new List<Material>();
        static readonly JArray Cases = new JArray();
        static RoaRoofCutaway roof;
        static RoaWetSurfaces wet, other;
        static int clearFrame;
        static string Output => SessionState.GetString(Key + ".output", "");
        static bool Pending => SessionState.GetBool(Key, false);
        static string Stage => SessionState.GetString(Key + ".stage", "");
        static void Need(bool ok, string reason) { if (!ok) throw new InvalidOperationException(reason); }
        static object Read(object target, string field) => target.GetType().GetField(field,
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).GetValue(target);
        static void Put(object target, string field, object value) => target.GetType().GetField(field,
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).SetValue(target, value);
        static void Call(object target, string method, params object[] args) => target.GetType().GetMethod(method, Hidden).Invoke(target, args);
        static string Snapshot(Material source) => EditorJsonUtility.ToJson(source);
        static void Rgb(Color a, Color b, string label) => Need(Mathf.Abs(a.r-b.r)<.00001f
            && Mathf.Abs(a.g-b.g)<.00001f && Mathf.Abs(a.b-b.b)<.00001f, label);

        static RoaRoofFadedWeatherProbe()
        {
            if (AssetDatabase.IsAssetImportWorkerProcess()) return;
            EditorApplication.playModeStateChanged += Play;
            EditorApplication.update += Tick;
            AssemblyReloadEvents.beforeAssemblyReload += Reload;
            EditorApplication.quitting += Quit;
            Application.logMessageReceived += Log;
        }

        public static void RunBatch()
        {
            Need(!Pending && !EditorApplication.isPlayingOrWillChangePlaymode
                && !EditorApplication.isCompiling && !EditorApplication.isUpdating
                && !BuildPipeline.isBuildingPlayer && !AssetDatabase.IsAssetImportWorkerProcess(), "Idle primary Editor required");
            var setup = EditorSceneManager.GetSceneManagerSetup();
            for (int i=0; i<SceneManager.sceneCount; i++)
            {
                Scene scene = SceneManager.GetSceneAt(i);
                Need(!scene.isDirty, "Save scene edits before running this fixture");
                Need(!string.IsNullOrEmpty(scene.path) || (SceneManager.sceneCount==1 && scene.rootCount==0),
                    "Only an empty untitled scene can be safely restored");
            }
            string output = Environment.GetEnvironmentVariable("ROA_ROOF_WEATHER_OUTPUT");
            Need(!string.IsNullOrWhiteSpace(output), "Set a fresh ROA_ROOF_WEATHER_OUTPUT directory");
            output = Path.GetFullPath(output);
            Need(!Directory.Exists(output) || Directory.GetFileSystemEntries(output).Length==0, "Output must be new or empty");
            Directory.CreateDirectory(output);
            SessionState.SetString(Key+".output", output);
            SessionState.SetString(Key+".setup", new JArray(setup.Select(s=>new JObject {
                ["path"]=s.path, ["loaded"]=s.isLoaded, ["active"]=s.isActive })).ToString());
            SessionState.SetString(Key+".startScene", AssetDatabase.GetAssetPath(EditorSceneManager.playModeStartScene));
            SessionState.SetString(Key+".deadline", DateTime.UtcNow.AddSeconds(90).ToString("O"));
            SessionState.SetString(Key+".errors", "[]");
            SessionState.SetString(Key+".result", "");
            SessionState.SetBool(Key+".profilerBefore",Profiler.enabled);
            SessionState.SetBool(Key+".profilerTouched",false);
            SessionState.SetString(Key+".stage", "entering");
            SessionState.SetBool(Key, true);
            try
            {
                EditorSceneManager.playModeStartScene = null;
                EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
                EditorApplication.isPlaying = true;
            }
            catch (Exception error) { Finish(error); }
        }

        static void Play(PlayModeStateChange state)
        {
            if (!Pending) return;
            if (state==PlayModeStateChange.EnteredPlayMode && Stage=="entering")
            {
                SessionState.SetString(Key+".stage", "running");
                try
                {
                    Need(Application.isPlaying, "Fixture must run in actual Play Mode");
                    Owned.Clear(); DestroyPending.Clear(); Cases.RemoveAll();
                    SessionState.SetBool(Key+".profilerTouched",true);
                    Profiler.enabled=true;
                    SessionState.SetInt(Key+".profilerEnableFrame",Time.frameCount);
                    SessionState.SetString(Key+".stage", "profiler-settle");
                }
                catch(Exception error) { Finish(error); }
            }
            else if(state==PlayModeStateChange.ExitingPlayMode && Stage!="exiting")
                Finish(new InvalidOperationException("Unexpected Play Mode exit"));
            else if(state==PlayModeStateChange.EnteredEditMode) RestoreAndReport();
        }

        static void Tick()
        {
            if (!Pending) return;
            try
            {
                if(DateTime.UtcNow > DateTime.Parse(SessionState.GetString(Key+".deadline", ""), null,
                    System.Globalization.DateTimeStyles.RoundtripKind)) throw new TimeoutException("Fixture exceeded 90 seconds");
                if(Stage=="profiler-settle" && Application.isPlaying
                    && Time.frameCount>SessionState.GetInt(Key+".profilerEnableFrame",int.MaxValue))
                {
                    Need(Profiler.enabled,"Profiler did not remain enabled across stabilization frame");
                    SessionState.SetString(Key+".stage","running");
                    Exercise(false);
                    Exercise(true);
                    clearFrame=Time.frameCount;
                    SessionState.SetString(Key+".stage","destroy-wait");
                }
                if(Stage=="destroy-wait" && Time.frameCount>clearFrame)
                {
                    Need(DestroyPending.All(m=>m==null), "Clear left live owned native materials after a frame boundary");
                    Cases.Add(new JObject { ["case"]="deferred native destruction", ["status"]="PASS" });
                    Finish(null);
                }
            }
            catch(Exception error) { Finish(error); }
        }

        static void Exercise(bool rainFirst)
        {
            var row=new JObject { ["case"]=rainFirst?"rain-first":"untracked dry-first", ["status"]="RUNNING",
                ["lastCompletedGate"]="fixture starting", ["profilerEnabledDuringExercise"]=Profiler.enabled };
            Cases.Add(row);
            // All assertions below run synchronously. Neither owner can run its global
            // Update/Scan between setup and assertions; no Rescan is invoked.
            var host = new GameObject("Roof weather owners"); Owned.Add(host);
            roof=host.AddComponent<RoaRoofCutaway>(); wet=host.AddComponent<RoaWetSurfaces>();
            var otherHost=new GameObject("Unrelated wet owner"); Owned.Add(otherHost);
            other=otherHost.AddComponent<RoaWetSurfaces>();
            wet.SetLocalWorldActive(true); other.SetLocalWorldActive(true);
            roof.Configure(null, null, null, wet);
            var update=(Action<float>)Delegate.CreateDelegate(typeof(Action<float>), roof,
                typeof(RoaRoofCutaway).GetMethod("UpdateOpacity", Hidden));
            Shader shader=Shader.Find("Universal Render Pipeline/Lit"); Need(shader!=null,"URP Lit missing");
            var source=new Material(shader) { name="Roof weather shared source" }; Owned.Add(source);
            source.SetColor("_BaseColor", Dry); source.SetFloat("_Smoothness", .35f); source.SetFloat("_Metallic",0f);
            source.SetFloat("_Surface",0f); source.renderQueue=2000;
            string sourceDry=Snapshot(source);
            var unrelated=new Material(source) { name="Other owner isolated source" }; Owned.Add(unrelated);
            Call(other,"Register",unrelated); other.SetWetness(.17f); other.ApplyNow();
            string unrelatedBefore=Snapshot(unrelated); int otherCount=other.MaterialCount;
            if(rainFirst) { Call(wet,"Register",source); wet.SetWetness(.6f); wet.ApplyNow(); wet.SetWetness(.9f); }
            string sourceBefore=Snapshot(source); // AFTER the allowed source weather write.
            var slab=GameObject.CreatePrimitive(PrimitiveType.Cube); Owned.Add(slab);
            var renderer=slab.GetComponent<Renderer>(); renderer.sharedMaterial=source;
            Call(roof,"AddRoof","weather-enclosure",slab,new List<Renderer>{renderer},null);
            object group=((IList)Read(roof,"_roofs"))[0];
            Need(!(bool)Read(group,"MaterialsPrepared"),"Registration allocated early");
            Put(group,"Faded",true); update(1f);
            var states=(IList)Read(group,"Materials"); Need(states.Count==1,"Wrong owned state count");
            object state=states[0]; var opaque=(Material)Read(state,"Material"); var fallback=(Material)Read(state,"CutawayFallback");
            Need(opaque!=source && fallback!=source && opaque!=fallback,"Owned material alias");
            Need(wet.TryGetDry(opaque,out Color baseline,out float smooth) && baseline==Dry && smooth==.35f,"Exact dry baseline missing");
            AssertFaded(renderer,opaque,fallback,rainFirst?.6f:0f,wet);
            Need(Snapshot(source)==sourceBefore,"First fade mutated shared source");
            float settled=(float)Read(group,"Opacity"); float alpha=fallback.GetColor("_BaseColor").a;
            foreach(float amount in new[]{1f,0f,.4f})
            {
                wet.SetWetness(amount); wet.ApplyNow(); sourceBefore=Snapshot(source);
                update(0f);
                AssertFaded(renderer,opaque,fallback,amount,wet);
                Need((float)Read(group,"Opacity")==settled && fallback.GetColor("_BaseColor").a==alpha,"RGB refresh changed opacity");
                Need(Snapshot(source)==sourceBefore,"Steady update mutated shared source");
                // Immediate reverse, without Rescan/manual clone registration.
                Put(group,"Faded",false); update(1f);
                AssertOpaque(renderer,opaque,amount);
                Need(Snapshot(source)==sourceBefore,"Reverse mutated shared source");
                Put(group,"Faded",true); update(1f);
                AssertFaded(renderer,opaque,fallback,amount,wet);
            }
            wet.RestoreAll(); sourceBefore=Snapshot(source); update(0f);
            AssertFaded(renderer,opaque,fallback,0f,wet);
            Need(Snapshot(source)==sourceBefore,"Reset refresh mutated shared source");
            Put(group,"Faded",false); update(1f); AssertOpaque(renderer,opaque,0f);
            Put(group,"Faded",true); update(1f);
            wet.SetWetness(.8f); wet.ApplyNow(); sourceBefore=Snapshot(source); update(0f);
            AssertFaded(renderer,opaque,fallback,.8f,wet);
            wet.enabled=false; // Actual Unity OnDisable, never reflected.
            Need(wet.MaterialCount==0,"Owner OnDisable did not restore/clear");
            sourceBefore=Snapshot(source); update(0f);
            Need(wet.MaterialCount==0,"Disabled owner was repopulated");
            Rgb(fallback.GetColor("_BaseColor"),Dry,"Disabled owner did not mirror dry RGB");
            Need(Snapshot(source)==sourceBefore,"Disabled owner refresh mutated source");
            wet.enabled=true; update(0f); AssertFaded(renderer,opaque,fallback,0f,wet);
            wet.ApplyNow(); sourceBefore=Snapshot(source); update(0f); AssertFaded(renderer,opaque,fallback,.8f,wet);
            wet.SetLocalWorldActive(false); sourceBefore=Snapshot(source); update(0f);
            Need(wet.MaterialCount==0,"Inactive local owner repopulated");
            Rgb(fallback.GetColor("_BaseColor"),Dry,"Inactive owner fallback not dry");
            Need(Snapshot(source)==sourceBefore,"Inactive refresh mutated source");
            wet.SetLocalWorldActive(true); update(0f); wet.ApplyNow(); sourceBefore=Snapshot(source); update(0f);
            AssertFaded(renderer,opaque,fallback,.8f,wet);
            roof.enabled=false; // Actual cutaway OnDisable must restore opaque.
            AssertOpaque(renderer,opaque,.8f); Need(roof.FadedCount==0,"Cutaway disable did not reset count");
            roof.enabled=true; Put(group,"Faded",true); update(1f); AssertFaded(renderer,opaque,fallback,.8f,wet);
            Need(Snapshot(source)==sourceBefore,"Cutaway disable/re-enable mutated source");
            Need((Material)Read(state,"Material")==opaque && (Material)Read(state,"CutawayFallback")==fallback,"Fade cycles reallocated pair");
            Need(other.MaterialCount==otherCount && Snapshot(unrelated)==unrelatedBefore
                && !other.TryGetDry(opaque,out _,out _) && !other.TryGetDry(fallback,out _,out _),"Configured copy entered unrelated owner");
            row["lastCompletedGate"]="dry/wet RGB, steady opacity, immediate reverse, resets, real owner/cutaway enable callbacks, source snapshots and exact owner routing";
            row["behaviorBeforeAllocation"]="PASS";
            // GC.Alloc is a timing marker. Raw values use the checked UnitType,
            // not allocation size. Count events/calls; calibrate exact one and two arrays.
            Action empty=()=>{};
            Action positiveOne=()=>{var sample=new byte[1024];GC.KeepAlive(sample);};
            Action positiveTwo=()=>{var first=new byte[1024];var second=new byte[1024];GC.KeepAlive(first);GC.KeepAlive(second);};
            Action steady=()=>{for(int i=0;i<128;i++) update(0f);};
            row["allocationWarmup"]=new JObject(); row["allocationCalibrationOne"]=new JObject();
            row["allocationCalibrationTwo"]=new JObject(); row["allocationNegative"]=new JObject();
            row["allocationSteady"]=new JObject();
            // Warm all delegate bodies outside every recorded interval.
            empty(); positiveOne(); positiveTwo(); steady();
            MeasureAllocations(empty,(JObject)row["allocationWarmup"]);
            AllocationSample one=MeasureAllocations(positiveOne,(JObject)row["allocationCalibrationOne"]);
            Need(one.Count==1 && one.MarkerCalls==1,"GC.Alloc one-array calibration failed: samples="+one.Count+", calls="+one.MarkerCalls);
            row["lastCompletedGate"]="one-array allocation calibration";
            AllocationSample two=MeasureAllocations(positiveTwo,(JObject)row["allocationCalibrationTwo"]);
            Need(two.Count==2 && two.MarkerCalls==2,"GC.Alloc two-array calibration failed: samples="+two.Count+", calls="+two.MarkerCalls);
            row["lastCompletedGate"]="two-array allocation calibration";
            AllocationSample negative=MeasureAllocations(empty,(JObject)row["allocationNegative"]);
            Need(negative.Count==0 && negative.MarkerCalls==0 && negative.RawValue==0,"GC.Alloc empty negative control recorded events");
            row["lastCompletedGate"]="empty allocation negative control";
            for(int i=0;i<64;i++) update(0f);
            AllocationSample measured=MeasureAllocations(steady,(JObject)row["allocationSteady"]);
            Need(measured.Count==0 && measured.MarkerCalls==0 && measured.RawValue==0,
                "Warmed registered steady UpdateOpacity recorded GC.Alloc events: samples="+measured.Count+", calls="+measured.MarkerCalls);
            row["lastCompletedGate"]="128 warmed registered steady calls recorded zero GC.Alloc events";
            AssertFaded(renderer,opaque,fallback,.8f,wet);
            Need(Snapshot(source)==sourceBefore,"Warmed updates mutated source");
            roof.Clear(); roof.Clear();
            Need(renderer.sharedMaterial==source && renderer.shadowCastingMode==ShadowCastingMode.On
                && renderer.GetComponent<Collider>().enabled,"Clear lost source/shadow/collision");
            DestroyPending.Add(opaque); DestroyPending.Add(fallback);
            wet.RestoreAll(); Need(Snapshot(source)==sourceDry,"Weather restore lost shared dry baseline");
            // Prove excluded-context routing through the same Configure/EnsureMaterials
            // path. Direct AddRoof is fixture classification setup, not a gameplay scan.
            for(int layer=0;layer<32;layer++)
                if((RoaWetSurfaces.ExcludedLayers & (1<<layer))!=0)
                    Excluded(renderer,slab,source,layer,false,update);
            Excluded(renderer,slab,source,0,true,update);
            Need(Snapshot(source)==sourceDry,"Excluded-context setup mutated source");
            // Keep both global scanners stopped during the later deferred-destroy frame.
            wet.SetLocalWorldActive(false); wet.enabled=false; other.SetLocalWorldActive(false); other.enabled=false; roof.enabled=false;
            row["status"]="PASS"; row["lastCompletedGate"]="clear/source restoration and excluded contexts";
            row["steadyCalls"]=128; row["ownedOpaque"]=1; row["ownedFallback"]=1;
            row["allocationCounter"]="ProfilerRecorder GC.Alloc current-thread unaggregated";
            row["recorderCapacity"]=256; row["actualOwnerDisableEnable"]=true;
            row["actualCutawayDisableEnable"]=true; row["rescanCalls"]=0;
        }

        readonly struct AllocationSample
        {
            public readonly int Count;
            public readonly long MarkerCalls, RawValue;
            public AllocationSample(int count,long markerCalls,long rawValue)
            { Count=count; MarkerCalls=markerCalls; RawValue=rawValue; }
        }

        static AllocationSample MeasureAllocations(Action action,JObject diagnostic)
        {
            // Explicit options omit Default, SumAllSamplesInFrame and wrapping.
            // Each synchronous GC.Alloc event is retained until Stop, on this thread only.
            using(var recorder=new ProfilerRecorder(ProfilerCategory.Internal,"GC.Alloc",256,
                ProfilerRecorderOptions.CollectOnlyOnCurrentThread))
            {
                diagnostic["validBefore"]=recorder.Valid;
                diagnostic["capacity"]=recorder.Capacity;
                Need(recorder.Valid && recorder.Capacity>=256,"GC.Alloc recorder unavailable");
                ProfilerMarkerDataUnit unit=recorder.UnitType;
                diagnostic["unitType"]=unit.ToString();
                Need(unit==ProfilerMarkerDataUnit.TimeNanoseconds,"Unexpected GC.Alloc marker unit: "+unit);
                recorder.Start();
                try { action(); }
                finally { recorder.Stop(); }
                // Assertions, reads and summation are all outside the recording window.
                diagnostic["validAfter"]=recorder.Valid;
                Need(recorder.Valid,"GC.Alloc recorder became unavailable");
                int count=recorder.Count;
                long rawValue=0,markerCalls=0;
                bool unaggregated=true,nonnegative=true;
                for(int i=0;i<count;i++)
                {
                    ProfilerRecorderSample sample=recorder.GetSample(i);
                    rawValue=checked(rawValue+sample.Value); markerCalls=checked(markerCalls+sample.Count);
                    unaggregated &= sample.Count==1; nonnegative &= sample.Value>=0;
                }
                diagnostic["count"]=count; diagnostic["markerCalls"]=markerCalls;
                diagnostic["rawValueSum"]=rawValue; diagnostic["unaggregated"]=unaggregated;
                diagnostic["nonnegative"]=nonnegative; diagnostic["saturated"]=count>=recorder.Capacity;
                Need(count<recorder.Capacity,"GC.Alloc recorder capacity saturated");
                Need(unaggregated && nonnegative,"GC.Alloc marker samples were aggregated or invalid");
                return new AllocationSample(count,markerCalls,rawValue);
            }
        }

        static void Excluded(Renderer renderer,GameObject slab,Material source,int layer,bool inactive,Action<float> update)
        {
            slab.layer=layer; slab.SetActive(!inactive); renderer.sharedMaterial=source;
            Call(roof,"AddRoof","excluded-context",slab,new List<Renderer>{renderer},null);
            object group=((IList)Read(roof,"_roofs"))[0]; Put(group,"Faded",true); update(1f);
            object state=((IList)Read(group,"Materials"))[0];
            var opaque=(Material)Read(state,"Material"); var fallback=(Material)Read(state,"CutawayFallback");
            Need(!wet.TryGetDry(opaque,out _,out _) && !wet.TryGetDry(fallback,out _,out _)
                && !other.TryGetDry(opaque,out _,out _) && !other.TryGetDry(fallback,out _,out _),"Excluded context entered registry");
            update(0f);
            Need(!wet.TryGetDry(opaque,out _,out _),"Steady excluded context entered registry");
            roof.Clear(); DestroyPending.Add(opaque); DestroyPending.Add(fallback);
            Need(renderer.sharedMaterial==source,"Excluded cleanup lost source reference");
            slab.SetActive(true); slab.layer=0;
        }

        static void AssertFaded(Renderer renderer,Material opaque,Material fallback,float applied,RoaWetSurfaces owner)
        {
            RoaWetSurfaces.WetValues(Dry,.35f,0f,applied,out Color expected,out float smoothness);
            Rgb(opaque.GetColor("_BaseColor"),expected,"Opaque wet RGB mismatch");
            Rgb(fallback.GetColor("_BaseColor"),expected,"Visible fallback wet RGB mismatch");
            Need(Mathf.Abs(opaque.GetFloat("_Smoothness")-smoothness)<.00001f,"Opaque wet smoothness mismatch");
            Need(renderer.sharedMaterial==fallback && renderer.shadowCastingMode==ShadowCastingMode.Off,"Not rendering fallback");
            Need(Mathf.Abs(fallback.GetColor("_BaseColor").a-RoaRoofCutaway.CutawayOpacity)<.00001f,"Fallback alpha mismatch");
            Need(owner.TryGetDry(opaque,out _,out _) && !owner.TryGetDry(fallback,out _,out _),"Wrong registry membership");
        }

        static void AssertOpaque(Renderer renderer,Material opaque,float applied)
        {
            RoaWetSurfaces.WetValues(Dry,.35f,0f,applied,out Color expected,out float smoothness);
            Rgb(opaque.GetColor("_BaseColor"),expected,"Immediate opaque reverse RGB mismatch");
            Need(renderer.sharedMaterial==opaque && opaque.renderQueue<2600 && opaque.GetColor("_BaseColor").a==1f
                && Mathf.Abs(opaque.GetFloat("_Smoothness")-smoothness)<.00001f
                && renderer.shadowCastingMode==ShadowCastingMode.On,"Immediate reverse state mismatch");
        }

        static void Log(string condition,string stack,LogType type)
        {
            if(!Pending || (type!=LogType.Error && type!=LogType.Exception && type!=LogType.Assert)) return;
            var errors=JArray.Parse(SessionState.GetString(Key+".errors","[]"));
            errors.Add(new JObject { ["message"]=condition, ["stack"]=stack });
            SessionState.SetString(Key+".errors",errors.ToString());
        }

        static void Finish(Exception failure)
        {
            if(!Pending || Stage=="exiting") return;
            string cleanup=null;
            foreach(JObject row in Cases.OfType<JObject>())
                if((string)row["status"]=="RUNNING") { row["status"]="FAIL"; row["error"]=failure?.ToString(); }
            try { RestoreProfiler(); } catch(Exception error) { cleanup=error.ToString(); }
            try
            {
                foreach(Object item in Owned)
                    if(item is GameObject go)
                    {
                        foreach(var cutaway in go.GetComponents<RoaRoofCutaway>()) cutaway.Clear();
                        foreach(var owner in go.GetComponents<RoaWetSurfaces>()) { owner.SetLocalWorldActive(false); owner.enabled=false; }
                    }
                foreach(Object item in Owned) if(item!=null) Object.DestroyImmediate(item);
            }
            catch(Exception error) { cleanup=(cleanup==null?"":cleanup+"\n")+error; }
            Owned.Clear();
            var result=new JObject { ["status"]="PENDING_CONTEXT_RESTORE", ["error"]=failure?.ToString(), ["cleanupError"]=cleanup,
                ["cases"]=Cases.DeepClone(), ["scope"]="Actual Play Mode material ownership, configured wet-owner routing and immediate enabled callbacks. Private AddRoof/Faded setup and bound actual UpdateOpacity delegate; no natural camera, gameplay transition, visual or frame-time acceptance. Zero GC.Alloc event claim covers only warmed registered steady calls, not first registration/reset. Raw marker values are nanoseconds, not allocated bytes; no byte-volume claim." };
            SessionState.SetString(Key+".result",result.ToString());
            SessionState.SetString(Key+".stage","exiting");
            if(EditorApplication.isPlayingOrWillChangePlaymode) EditorApplication.isPlaying=false;
            else RestoreAndReport();
        }

        static void RestoreAndReport()
        {
            if(!Pending) return;
            string saved=SessionState.GetString(Key+".result","");
            var result=string.IsNullOrEmpty(saved)?new JObject { ["error"]="Play Mode ended before a completed fixture result" }:JObject.Parse(saved);
            try
            {
                string start=SessionState.GetString(Key+".startScene","");
                EditorSceneManager.playModeStartScene=string.IsNullOrEmpty(start)?null:AssetDatabase.LoadAssetAtPath<SceneAsset>(start);
                Need(string.IsNullOrEmpty(start) || EditorSceneManager.playModeStartScene!=null,"Original play start scene is missing");
                var setup=JArray.Parse(SessionState.GetString(Key+".setup","[]")).Select(s=>new SceneSetup {
                    path=(string)s["path"],isLoaded=(bool)s["loaded"],isActive=(bool)s["active"] }).ToArray();
                if(setup.Length==0 || (setup.Length==1 && string.IsNullOrEmpty(setup[0].path)))
                {
                    EditorSceneManager.NewScene(NewSceneSetup.EmptyScene,NewSceneMode.Single);
                    Need(SceneManager.sceneCount==1 && SceneManager.GetActiveScene().rootCount==0,"Empty setup restoration failed");
                }
                else
                {
                    EditorSceneManager.RestoreSceneManagerSetup(setup);
                    SceneSetup[] current=EditorSceneManager.GetSceneManagerSetup();
                    Need(current.Length==setup.Length && current.Zip(setup,(a,b)=>a.path==b.path
                        && a.isLoaded==b.isLoaded && a.isActive==b.isActive).All(x=>x),"Exact scene setup restoration failed");
                }
                result["contextRestored"]=true;
            }
            catch(Exception error) { result["restoreError"]=error.ToString(); result["contextRestored"]=false; }
            try
            {
                RestoreProfiler();
                result["profilerEnabledBefore"]=SessionState.GetBool(Key+".profilerBefore",false);
                result["profilerEnabledAfter"]=Profiler.enabled;
                result["profilerStateRestored"]=Profiler.enabled==SessionState.GetBool(Key+".profilerBefore",false);
                Need((bool)result["profilerStateRestored"],"Profiler state was not exactly restored");
            }
            catch(Exception error) { result["profilerRestoreError"]=error.ToString(); result["profilerStateRestored"]=false; }
            var errors=JArray.Parse(SessionState.GetString(Key+".errors","[]")); result["unityErrors"]=errors;
            bool pass=result["error"]?.Type==JTokenType.Null && result["cleanupError"]?.Type==JTokenType.Null
                && result["contextRestored"]?.Value<bool>()==true && result["profilerStateRestored"]?.Value<bool>()==true && errors.Count==0;
            result["status"]=pass?"PASS":"FAIL";
            File.WriteAllText(Path.Combine(Output,"report.json"),result.ToString());
            SessionState.SetBool(Key,false); SessionState.EraseString(Key+".stage");
            if(Application.isBatchMode) EditorApplication.Exit(pass?0:1);
        }

        static void RestoreProfiler()
        {
            if(SessionState.GetBool(Key+".profilerTouched",false))
                Profiler.enabled=SessionState.GetBool(Key+".profilerBefore",false);
        }

        static void Reload() { if(Pending && (Stage=="profiler-settle" || Stage=="running" || Stage=="destroy-wait")) Finish(new InvalidOperationException("Unexpected assembly reload")); }
        static void Quit()
        {
            if(!Pending) return;
            // Never publish PASS when the owner terminates before restoration.
            string restoreError=null;
            try { RestoreProfiler(); } catch(Exception error) { restoreError=error.ToString(); }
            File.WriteAllText(Path.Combine(Output,"aborted.json"),new JObject { ["status"]="ABORTED",["stage"]=Stage,
                ["contextRestored"]=false,["profilerRestoreError"]=restoreError,
                ["profilerStateRestored"]=Profiler.enabled==SessionState.GetBool(Key+".profilerBefore",false) }.ToString());
        }
    }
}
#endif
