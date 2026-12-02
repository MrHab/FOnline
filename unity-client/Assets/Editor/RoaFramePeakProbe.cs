using System;
using System.IO;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using RealmOfAshes.Net;
using RealmOfAshes.Net.SocketIo;
using UnityEditor;
using UnityEngine;

namespace RealmOfAshes.EditorTools
{
    public static class RoaFramePeakProbe
    {
        static byte[] allocationSentinel;
        static void Need(bool ok,string message) { if(!ok)throw new InvalidOperationException(message); }
        static long Allocated(Action action)
        {
            for(int i=0;i<10;i++)action();
            long before=GC.GetAllocatedBytesForCurrentThread();
            for(int i=0;i<200;i++)action();
            return GC.GetAllocatedBytesForCurrentThread()-before;
        }
        static JObject Network()
        {
            using(var connection=new RoaSocketIoConnection("http://127.0.0.1:1",null))
            {
                var dispatch=(Action<string>)typeof(RoaSocketIoConnection).GetMethod("DispatchEvent",BindingFlags.Instance|BindingFlags.NonPublic)
                    .CreateDelegate(typeof(Action<string>),connection);
                JArray received=null;int events=0,errors=0;
                connection.On("probe",a=>{received=a;events++;});connection.OnError+=_=>errors++;
                string multiple="97[\"probe\",{\"nested\":{\"n\":1234567890123,\"x\":1.23456789}},null,[true,2],\"текст\"]";
                dispatch(multiple);Need(events==1&&received.Count==4,"Socket.IO argument order/count changed");
                Need(received[0]["nested"]["n"].Value<long>()==1234567890123&&received[3].Value<string>()=="текст","JSON values changed");
                JArray first=received;((JObject)first[0]["nested"])["n"]=0;dispatch(multiple);
                Need(!ReferenceEquals(first,received)&&received[0]["nested"]["n"].Value<long>()==1234567890123,"Independent events shared mutable trees");
                Need(received[0].Parent==received&&received[2].Parent==received,"Transferred arguments have incorrect parents");
                dispatch("[\"probe\"]");Need(received.Count==0,"Zero-argument event changed");
                dispatch("[\"unregistered\",{}]");Need(events==3,"Unknown event reached a handler");
                dispatch("[\"probe\",{");Need(errors==1&&events==3,"Malformed JSON did not preserve error handling");
                var rows=new JArray();for(int i=0;i<200;i++)rows.Add(new JArray("p"+i,i,1.25,-2.75,.8,.4,.2,1));
                string body=new JArray("probe",new JObject{["roomId"]="crowd",["players"]=rows}).ToString(Formatting.None);
                Action legacy=()=>{var parsed=JArray.Parse(body);var args=new JArray();for(int i=1;i<parsed.Count;i++)args.Add(parsed[i]);received=args;};
                bool hasAllocationCounter=Allocated(()=>allocationSentinel=new byte[256])>0;
                long? legacyBytes=hasAllocationCounter?(long?)Allocated(legacy):null,currentBytes=hasAllocationCounter?(long?)Allocated(()=>dispatch(body)):null;
                if(hasAllocationCounter)Need(currentBytes<legacyBytes*.8,"Dispatch allocation comparison: before="+legacyBytes+", after="+currentBytes);
                dispatch(body);Need(received[0]["players"].Count()==200,"Crowd packet lost rows");
                var root=new GameObject("Packet representation probe");
                try
                {
                    var socket=root.AddComponent<RoaSocketClient>();
                    var method=typeof(RoaSocketClient).GetMethod("First",BindingFlags.Instance|BindingFlags.NonPublic);
                    var raw=(Func<JArray,JObject>)method.MakeGenericMethod(typeof(JObject)).CreateDelegate(typeof(Func<JArray,JObject>),socket);
                    var typed=(Func<JArray,PublicPlayer>)method.MakeGenericMethod(typeof(PublicPlayer)).CreateDelegate(typeof(Func<JArray,PublicPlayer>),socket);
                    JArray arguments=JArray.Parse(body);arguments.RemoveAt(0);
                    Need(ReferenceEquals(arguments[0],raw(arguments)),"Raw JSON event was cloned on the main thread");
                    JObject sink=null;var serializer=JsonSerializer.CreateDefault();
                    long? rawBefore=hasAllocationCounter?(long?)Allocated(()=>sink=arguments[0].ToObject<JObject>(serializer)):null;
                    long? rawAfter=hasAllocationCounter?(long?)Allocated(()=>sink=raw(arguments)):null;
                    if(hasAllocationCounter)Need(rawAfter==0&&rawBefore>100000,"Raw JSON reuse still allocates");
                    var p=typed(new JArray(new JObject{["id"]="typed",["x"]=12.5,["z"]=-3.75,["hp"]=42}));
                    Need(p.Id=="typed"&&p.X==12.5f&&p.Z==-3.75f&&p.Hp==42,"Typed protocol model conversion was bypassed");
                    Need(raw(null)==null&&raw(new JArray())==null&&raw(new JArray(JValue.CreateNull()))==null,"Empty/null payload semantics changed");
                    return new JObject{["perThreadAllocationCounterAvailable"]=hasAllocationCounter,
                        ["dispatchAllocatedBytesFor200PacketsBefore"]=legacyBytes,["dispatchAllocatedBytesFor200PacketsAfter"]=currentBytes,
                        ["rawJsonAllocatedBytesFor200ReadsBefore"]=rawBefore,["rawJsonAllocatedBytesFor200ReadsAfter"]=rawAfter,
                        ["allocationEvidence"]=hasAllocationCounter?"per-thread counter":"Use native per-frame GC counters; this Mono API returns zero even for a known allocation",
                        ["argumentsAndErrors"]="PASS"};
                }
                finally{UnityEngine.Object.DestroyImmediate(root);}
            }
        }
        static JObject Cadence()
        {
            const int actors=200;float interval=1f/15f;
            var clocks=new RoaRemotePoseCadence[actors];var samples=new int[actors];var legacyNext=new double[actors];var legacyStarted=new bool[actors];
            double now=0;int max=0,oldMax=0,afterStallMax=0;
            for(int frame=0;frame<1200;frame++)
            {
                bool stall=frame==180||frame==720;now += stall ? .35 : 1.0/120;
                int due=0,oldDue=0;
                for(int i=0;i<actors;i++)
                {
                    int seed=2000+i*8;
                    if(clocks[i].Due(now,interval,seed)){due++;samples[i]++;}
                    if(!legacyStarted[i]){legacyNext[i]=now+(seed&7)*interval/8;legacyStarted[i]=true;}
                    if(now>=legacyNext[i]){oldDue++;legacyNext[i]=Math.Max(legacyNext[i]+interval,now+.001);}
                }
                max=Math.Max(max,due);oldMax=Math.Max(oldMax,oldDue);if(frame>=180&&frame<300)afterStallMax=Math.Max(afterStallMax,due);
                if(stall)Need(due==0,"Far skeletons all caught up in the stalled frame");
            }
            Need(max<80&&afterStallMax<80&&oldMax==actors,"Pose work was not spread after a stall");
            Need(samples.Min()>130&&samples.Max()<=Math.Ceiling(now/interval)+2,"A phased actor starved or exceeded its sampling rate");
            var clock=new RoaRemotePoseCadence();Need(clock.Due(1000000,0,3),"Full-detail actor was throttled");
            Need(!clock.Due(1000000,.1f,3),"New far cadence did not phase its first sample");
            int largeTimeSamples=0;for(int i=1;i<=120;i++)if(clock.Due(1000000+i/120.0,.1f,3))largeTimeSamples++;
            Need(largeTimeSamples>=9&&largeTimeSamples<=11,"Cadence lost precision at long uptime");
            clock.Reset();Need(!clock.Due(2,.1f,3)&&!clock.Due(1,.1f,3),"Clock rewind did not reset cadence");
            var root=new GameObject("Hidden pose resume probe");
            try
            {
                var view=root.AddComponent<RoaCharacterView>();var skin=root.AddComponent<RoaApocalypseCharacterSkin>();
                typeof(RoaApocalypseCharacterSkin).GetField("_view",BindingFlags.Instance|BindingFlags.NonPublic).SetValue(skin,view);
                var late=(Action)typeof(RoaApocalypseCharacterSkin).GetMethod("LateUpdate",BindingFlags.Instance|BindingFlags.NonPublic).CreateDelegate(typeof(Action),skin);
                view.RemotePoseInterval=.1f;view.SetPresentationLod(RoaActorPresentationTier.Hidden);int before=skin.PoseSampleCount;late();
                Need(skin.PoseSampleCount==before,"Hidden actor sampled bones");view.SetPresentationLod(RoaActorPresentationTier.Far);late();
                Need(skin.PoseSampleCount==before+1,"Revealed actor did not restore immediately");
                view.RemotePoseInterval=0;view.SetPresentationLod(RoaActorPresentationTier.Near);late();late();
                Need(skin.PoseSampleCount==before+3,"Near actor was throttled");
            }
            finally{UnityEngine.Object.DestroyImmediate(root);}
            return new JObject{["legacyMaxActorsPerFrame"]=oldMax,["maxActorsPerFrame"]=max,["maxAfterStall"]=afterStallMax,
                ["minSamplesPerActor"]=samples.Min(),["maxSamplesPerActor"]=samples.Max(),["hiddenResumeAndLongUptime"]="PASS"};
        }
        public static void Run()
        {
            var report=new JObject();string path=Environment.GetEnvironmentVariable("ROA_FRAME_PEAK_PROBE_OUTPUT")??"Temp/FramePeakProbe.json";
            try{report["network"]=Network();report["cadence"]=Cadence();report["status"]="PASS";}
            catch(Exception error){report["status"]="FAIL";report["error"]=error.ToString();throw;}
            finally{File.WriteAllText(path,report.ToString());}
        }
    }
}
