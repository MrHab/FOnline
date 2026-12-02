using System;
using System.IO;
using System.Reflection;
using System.Diagnostics;
using Unity.Profiling;
using UnityEngine;

namespace RealmOfAshes.Game
{
    /// <summary>Explicit benchmark only. Measures each existing Canvas callback without writing during frames.</summary>
    public sealed class RoaCanvasCallbackTrace : IDisposable
    {
        readonly Canvas.WillRenderCanvases[] original, wrapped;
        readonly string[] names;
        readonly long[,] rows=new long[200000,5];
        int count;
#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
        [System.Runtime.InteropServices.DllImport("kernel32.dll")] static extern IntPtr GetCurrentThread();
        [System.Runtime.InteropServices.DllImport("kernel32.dll")] static extern bool QueryThreadCycleTime(IntPtr thread,out ulong cycles);
#endif
        static ulong Cycles()
        {
#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
            if(!QueryThreadCycleTime(GetCurrentThread(),out var cycles))throw new InvalidOperationException("Canvas thread cycle accounting failed");
            return cycles;
#else
            return 0;
#endif
        }
        public RoaCanvasCallbackTrace()
        {
            var field=typeof(Canvas).GetField("willRenderCanvases",BindingFlags.Static|BindingFlags.NonPublic);
            if(field==null)throw new InvalidOperationException("Canvas callback field unavailable");
            var callbacks=((Delegate)field.GetValue(null))?.GetInvocationList()??Array.Empty<Delegate>();
            original=new Canvas.WillRenderCanvases[callbacks.Length];wrapped=new Canvas.WillRenderCanvases[callbacks.Length];names=new string[callbacks.Length];
            for(int i=0;i<callbacks.Length;i++)
            {
                int index=i;original[i]=(Canvas.WillRenderCanvases)callbacks[i];
                names[i]=callbacks[i].Method.DeclaringType.FullName+"."+callbacks[i].Method.Name;
                var marker=new ProfilerMarker("ROA.CanvasCallback."+names[i]);
                wrapped[i]=()=>
                {
                    ulong cycles=Cycles();long before=Stopwatch.GetTimestamp();
                    try{using(marker.Auto())original[index]();}
                    finally
                    {
                        long after=Stopwatch.GetTimestamp();ulong end=Cycles();
                        if(count<rows.GetLength(0)){rows[count,0]=Time.frameCount;rows[count,1]=index;rows[count,2]=before;rows[count,3]=after-before;rows[count,4]=(long)(end-cycles);count++;}
                    }
                };
            }
            foreach(var callback in original)Canvas.willRenderCanvases-=callback;
            foreach(var callback in wrapped)Canvas.willRenderCanvases+=callback;
        }
        public void Save(string output)
        {
            File.WriteAllLines(Path.Combine(output,"canvas-callbacks.txt"),names);
            File.WriteAllText(Path.Combine(output,"canvas-qpc-frequency.txt"),Stopwatch.Frequency.ToString());
            using(var writer=new StreamWriter(Path.Combine(output,"canvas-callbacks.csv")))
            {
                writer.WriteLine("frame,callback,qpc,wallTicks,threadCycles");
                for(int i=0;i<count;i++){for(int j=0;j<5;j++){if(j>0)writer.Write(',');writer.Write(rows[i,j]);}writer.WriteLine();}
            }
        }
        public void Dispose()
        {
            foreach(var callback in wrapped)Canvas.willRenderCanvases-=callback;
            foreach(var callback in original)Canvas.willRenderCanvases+=callback;
        }
    }
}
