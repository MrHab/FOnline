#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditorInternal;
using UnityEngine;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Offline analysis of an explicitly supplied diagnostic player capture.</summary>
    public static class RoaCrowdCpuProfile
    {
        public static void RunSet()
        {
            string inputs=Environment.GetEnvironmentVariable("ROA_CPU_PROFILES");
            if(string.IsNullOrEmpty(inputs))throw new InvalidOperationException("Explicit CPU profile set required");
            foreach(string input in inputs.Split('|'))
            {
                Environment.SetEnvironmentVariable("ROA_CPU_PROFILE",input);Run();
                ProfilerDriver.ClearAllFrames();GC.Collect();
            }
        }
        public static void Run()
        {
            string input=Environment.GetEnvironmentVariable("ROA_CPU_PROFILE");
            string csv=Environment.GetEnvironmentVariable("ROA_CPU_PROFILE_CSV");
            if(string.IsNullOrEmpty(input)||!File.Exists(input)||string.IsNullOrEmpty(csv)||!File.Exists(csv))
                throw new InvalidOperationException("Explicit CPU profile and matching frame CSV are required");
            var rows=File.ReadLines(csv).Skip(1).Select(l=>l.Split(',')).ToArray();
            int firstMeasured=(int)double.Parse(rows.First(r=>double.Parse(r[1],CultureInfo.InvariantCulture)>=5000)[0],CultureInfo.InvariantCulture);
            int lastMeasured=(int)double.Parse(rows.Last()[0],CultureInfo.InvariantCulture);
            ProfilerDriver.LoadProfile(input,false);
            var frames=new JArray();
            for(int frame=ProfilerDriver.firstFrameIndex;frame<=ProfilerDriver.lastFrameIndex;frame++)
            {
                using(var data=ProfilerDriver.GetRawFrameDataView(frame,0))
                {
                    if(!data.valid)continue;
                    frames.Add(new JObject{["frame"]=frame,["startMs"]=data.frameStartTimeMs,["ms"]=data.frameTimeMs,
                        ["threadId"]=data.threadId,["samples"]=data.sampleCount});
                }
            }
            bool chunk=Path.GetFileName(input).StartsWith("cpu-",StringComparison.Ordinal);
            var selected=frames.OfType<JObject>().Where(f=>chunk
                    ?(int)f["frame"]>ProfilerDriver.firstFrameIndex+3&&(int)f["frame"]<ProfilerDriver.lastFrameIndex-3
                    :(int)f["frame"]>=firstMeasured&&(int)f["frame"]<=lastMeasured)
                .OrderByDescending(f=>(double)f["ms"]).Take(12).Select(f=>(int)f["frame"]).ToArray();
            var details=new JArray();
            foreach(int frame in selected.SelectMany(f=>new[]{f-1,f,f+1}).Distinct().OrderBy(f=>f))
            {
                var threads=new JArray();
                for(int thread=0;thread<64;thread++)
                using(var data=ProfilerDriver.GetRawFrameDataView(frame,thread))
                {
                    if(!data.valid)break;
                    if(thread>0&&data.threadName!="Render Thread")continue;
                    var samples=new JArray();var parents=new Stack<(int index,int end)>();
                    for(int i=0;i<data.sampleCount;i++)
                    {
                        while(parents.Count>0&&i>parents.Peek().end)parents.Pop();
                        int parent=parents.Count>0?parents.Peek().index:-1;
                        int end=i+data.GetSampleChildrenCountRecursive(i);
                        double ms=data.GetSampleTimeMs(i),self=ms;
                        for(int child=i+1;child<=end;child+=1+data.GetSampleChildrenCountRecursive(child))self-=data.GetSampleTimeMs(child);
                        if(ms>=.1||i==0)samples.Add(new JObject{["i"]=i,["parent"]=parent,["name"]=data.GetSampleName(i),
                            ["ms"]=ms,["selfMs"]=self,["startMs"]=data.GetSampleStartTimeMs(i),["descendants"]=end-i});
                        if(end>i)parents.Push((i,end));
                    }
                    threads.Add(new JObject{["name"]=data.threadName,["id"]=data.threadId,["startMs"]=data.frameStartTimeMs,
                        ["ms"]=data.frameTimeMs,["samples"]=samples});
                }
                details.Add(new JObject{["frame"]=frame,["threads"]=threads});
            }
            var report=new JObject{["input"]=input,["firstFrame"]=ProfilerDriver.firstFrameIndex,["lastFrame"]=ProfilerDriver.lastFrameIndex,
                ["firstMeasuredFrame"]=firstMeasured,["lastMeasuredFrame"]=lastMeasured,["frames"]=frames,["details"]=details};
            File.WriteAllText(input+".cpu.json",report.ToString());
            Debug.Log("[CROWD CPU PROFILE] "+frames.Count+" frames; "+input+".cpu.json");
        }
    }
}
#endif
