#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using RealmOfAshes.Net;
using UnityEngine;

namespace RealmOfAshes.EditorTools
{
    public static class RoaFrameSpikeProbe
    {
        static void Need(bool ok,string message){if(!ok)throw new InvalidOperationException(message);}
        public static void Build(){Run();RoaFpsUiStateProbe.Build();}
        public static void Run()
        {
            RoaPlayerFrameBinaryProbe.Run();
            var state=JsonConvert.DeserializeObject<PlayerStateEvent>("{\"roomId\":\"room\",\"player\":{\"id\":\"actor\",\"seq\":42,\"x\":1.25,\"vz\":-2,\"moving\":true,\"crouching\":true}}");
            Need(state.Player.HasValue&&state.Player.Value.Seq==42&&state.Player.Value.Moving&&state.Player.Value.Crouching,"Legacy movement JSON changed");
            Need(!JsonConvert.DeserializeObject<PlayerStateEvent>("{}").Player.HasValue&&!JsonConvert.DeserializeObject<PlayerStateEvent>("{\"player\":null}").Player.HasValue,"Missing movement became a default actor");
            var retained=state.Player.Value;var copy=retained;copy.X=99;
            Need(retained.X==1.25f,"A retained movement sample changed after later delivery");
            var inbox=new RoaBinaryPlayerFrameInbox();var buffer=new List<RoaPlayerFrameBinary.Row>(256);
            for(int seq=1;seq<=100;seq++)
            {
                var rows=new RoaPlayerFrameBinary.Row[200];
                for(int i=0;i<rows.Length;i++)rows[i]=new RoaPlayerFrameBinary.Row(i+1,seq,seq,0,1,0,0,1);
                Need(inbox.Offer(new RoaPlayerFrameBinary.Frame{RoomId="a",Rows=rows})==(seq==1),"Binary inbox queued duplicate callbacks");
            }
            inbox.Offer(new RoaPlayerFrameBinary.Frame{RoomId="a",Rows=new[]{new RoaPlayerFrameBinary.Row(1,50,999,0,0,0,0,0)}});
            inbox.Take(buffer,out string room);
            Need(room=="a"&&buffer.Count==200&&buffer.Capacity==256,"Reusable inbox lost actors or reallocated its buffer");
            foreach(var row in buffer)Need(row.Seq==100&&row.X==100,"A stale transform replaced the newest row");
            var saved=buffer[0];inbox.Take(buffer,out _);Need(buffer.Count==0&&saved.Seq==100,"Draining changed a retained row");
            inbox.Offer(new RoaPlayerFrameBinary.Frame{RoomId="old",Rows=new[]{saved}});
            inbox.Offer(new RoaPlayerFrameBinary.Frame{RoomId="new",Rows=new[]{new RoaPlayerFrameBinary.Row(999,1,0,0,0,0,0,0)}});
            inbox.Take(buffer,out room);Need(room=="new"&&buffer.Count==1&&buffer[0].Key==999,"Room transfer mixed buffered actors");
            string fixture=System.IO.File.ReadAllText(System.IO.Path.GetFullPath(System.IO.Path.Combine(Application.dataPath,"../../tools/fixtures/player-frame-binary.json")));
            var data=Newtonsoft.Json.Linq.JObject.Parse(fixture);byte[] bytes=Convert.FromBase64String(data["packet"].Value<string>());
            var jobs=new Task[4];
            for(int worker=0;worker<jobs.Length;worker++)jobs[worker]=Task.Run(()=>
            {
                for(int i=0;i<100;i++)
                {
                    Need(RoaPlayerFrameBinary.TryRead(bytes,out var packet),"Worker scratch rejected a valid frame");
                    Need(packet.Rows.Length>0,"Worker scratch lost rows");
                    foreach(var bad in data["invalid"])Need(!RoaPlayerFrameBinary.TryRead(Convert.FromBase64String(bad.Value<string>()),out _),"Reused key scratch accepted a malformed frame");
                }
            });
            Task.WaitAll(jobs);
            var host=new GameObject("Strafe clip allocation probe");
            try
            {
                var view=host.AddComponent<RoaCharacterView>();
                var method=typeof(RoaCharacterView).GetMethod("StrafeClip",BindingFlags.Instance|BindingFlags.NonPublic);
                var clips=(HashSet<string>)typeof(RoaCharacterView).GetField("_clips",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(view);
                clips.Add("strafe_run_right");
                foreach(int sign in new[]{-1,1})foreach(float speed in new[]{0f,20f})
                {
                    string a=(string)method.Invoke(view,new object[]{sign,speed}),b=(string)method.Invoke(view,new object[]{sign,speed});
                    string expected=sign<0?"strafe_left":speed>0?"strafe_run_right":"strafe_right";
                    Need(a==expected&&ReferenceEquals(a,b),"Strafe clip changed semantics or allocated another identical name");
                }
            }
            finally{UnityEngine.Object.DestroyImmediate(host);}
            Debug.Log("[FRAME SPIKES] PASS: legacy/typed movement values, immutable samples, reusable inbox coalescing and room transfer, concurrent duplicate-key validation, allocation-free strafe names.");
        }
    }
}
#endif
