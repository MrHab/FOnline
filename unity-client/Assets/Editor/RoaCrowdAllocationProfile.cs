#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditorInternal;
using UnityEngine;

namespace RealmOfAshes.EditorTools
{
    public static class RoaCrowdAllocationProfile
    {
        public static void Run()
        {
            string input=Environment.GetEnvironmentVariable("ROA_ALLOCATION_PROFILE");
            if(string.IsNullOrEmpty(input)||!File.Exists(input))throw new InvalidOperationException("Explicit raw profile required");
            ProfilerDriver.LoadProfile(input,false);
            var totals=new Dictionary<string,(long bytes,int calls)>();
            var addresses=new List<ulong>();
            var resolved=new Dictionary<ulong,string>();
            int samples=0;
            for(int frame=ProfilerDriver.firstFrameIndex;frame<=ProfilerDriver.lastFrameIndex;frame++)
            for(int thread=0;thread<64;thread++)
            {
                using(var data=ProfilerDriver.GetRawFrameDataView(frame,thread))
                {
                    if(!data.valid)break;
                    for(int i=0;i<data.sampleCount;i++)
                    {
                        if(data.GetSampleName(i)!="GC.Alloc")continue;
                        samples++;addresses.Clear();data.GetSampleCallstack(i,addresses);
                        string stack=string.Join("\n",addresses.Select(a=>
                        {
                            if(resolved.TryGetValue(a,out string cached))return cached;
                            object method=data.ResolveMethodInfo(a);
                            if(method==null)return a.ToString("X");
                            string name=string.Join(" ",method.GetType().GetFields(BindingFlags.Public|BindingFlags.Instance).Select(f=>f.Name+"="+f.GetValue(method)));
                            resolved[a]=name;return name;
                        }));
                        string key=data.threadName+"\n"+stack;
                        long bytes=data.GetSampleMetadataCount(i)>0?data.GetSampleMetadataAsLong(i,0):0;
                        totals.TryGetValue(key,out var previous);totals[key]=(previous.bytes+bytes,previous.calls+1);
                    }
                }
            }
            var report=new JObject{["firstFrame"]=ProfilerDriver.firstFrameIndex,["lastFrame"]=ProfilerDriver.lastFrameIndex,["allocationSamples"]=samples,
                ["stacks"]=new JArray(totals.OrderByDescending(p=>p.Value.bytes).Take(60).Select(p=>new JObject{["stack"]=p.Key,["bytes"]=p.Value.bytes,["calls"]=p.Value.calls}))};
            File.WriteAllText(input+".json",report.ToString());Debug.Log("[CROWD ALLOCATION PROFILE] "+samples+" samples; "+input+".json");
        }
    }
}
#endif
