#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEditorInternal;
using UnityEngine;

namespace RealmOfAshes.EditorTools
{
    public static class RoaGpuBufferOriginProbe
    {
        public static void Run()
        {
            string input=Environment.GetEnvironmentVariable("ROA_BUFFER_PROFILE"),output=Environment.GetEnvironmentVariable("ROA_BUFFER_ORIGINS");
            if(string.IsNullOrEmpty(input)||!File.Exists(input)||string.IsNullOrEmpty(output))throw new InvalidOperationException("Explicit buffer profile and output required");
            ProfilerDriver.LoadProfile(input,false);
            var totals=new Dictionary<string,(int Calls,double Ms,double Max,int Frame)>();
            int frames=0;
            for(int frame=ProfilerDriver.firstFrameIndex;frame<=ProfilerDriver.lastFrameIndex;frame++)
            {
                frames++;
                for(int thread=0;thread<64;thread++)using(var data=ProfilerDriver.GetRawFrameDataView(frame,thread))
                {
                    if(!data.valid)break;
                    var parents=new Stack<(int Index,int End)>();
                    for(int i=0;i<data.sampleCount;i++)
                    {
                        while(parents.Count>0&&i>parents.Peek().End)parents.Pop();
                        string name=data.GetSampleName(i);
                        if(name=="BufferD3D12.Reinitialize"||name=="CreateResourceWithTag"||name=="DXGI.WaitOnSwapChain")
                        {
                            string context=data.threadName+" / "+string.Join(" / ",parents.Reverse().Select(v=>data.GetSampleName(v.Index)))+" / "+name;
                            double ms=data.GetSampleTimeMs(i);totals.TryGetValue(context,out var old);
                            totals[context]=(old.Calls+1,old.Ms+ms,Math.Max(old.Max,ms),ms>old.Max?frame:old.Frame);
                        }
                        int end=i+data.GetSampleChildrenCountRecursive(i);if(end>i)parents.Push((i,end));
                    }
                }
            }
            File.WriteAllText(output,new JObject{["frames"]=frames,["input"]=input,["origins"]=new JArray(totals.OrderByDescending(v=>v.Value.Ms).Select(v=>new JObject{["context"]=v.Key,["calls"]=v.Value.Calls,["totalMs"]=v.Value.Ms,["maxMs"]=v.Value.Max,["maxFrame"]=v.Value.Frame}))}.ToString());
            ProfilerDriver.ClearAllFrames();Debug.Log("[GPU BUFFER ORIGIN] "+frames+" frames analyzed.");
        }
    }
}
#endif
