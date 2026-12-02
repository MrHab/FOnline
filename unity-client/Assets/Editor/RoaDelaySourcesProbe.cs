#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Reflection;
using RealmOfAshes.Game;
using RealmOfAshes.Net;
using RealmOfAshes.Net.SocketIo;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEditorInternal;
using UnityEngine;
using UnityEngine.UI;

namespace RealmOfAshes.EditorTools
{
    public static class RoaDelaySourcesProbe
    {
        const BindingFlags Private=BindingFlags.Instance|BindingFlags.NonPublic;
        static void Need(bool ok,string message){if(!ok)throw new InvalidOperationException(message);}
        public static void InspectBaseline(){VerifyGeometry();RoaCrowdAllocationProfile.Run();ProfilerDriver.ClearAllFrames();}
        public static void BuildCanvas(){VerifyScheduling();VerifyGeometry();RoaFpsUiStateProbe.Run();RoaCrowdPlayerProbeBuild.Build();}
        static void VerifyScheduling()
        {
#if UNITY_EDITOR_WIN
            Exception failure=null;
            var thread=new System.Threading.Thread(()=>
            {
                var original=System.Threading.Thread.CurrentThread.Priority;
                try
                {
                    System.Threading.Thread.CurrentThread.Priority=System.Threading.ThreadPriority.Normal;
                    using(var lease=new RoaMainThreadPriorityLease())
                    {
                        lease.SetActive(true);lease.SetActive(true);
                        Need(lease.Raised&&System.Threading.Thread.CurrentThread.Priority==System.Threading.ThreadPriority.Highest,"Frame thread priority did not apply");
                        lease.SetActive(false);lease.SetActive(false);
                        Need(System.Threading.Thread.CurrentThread.Priority==System.Threading.ThreadPriority.Normal,"Focus loss did not restore priority");
                        lease.SetActive(true);
                    }
                    Need(System.Threading.Thread.CurrentThread.Priority==System.Threading.ThreadPriority.Normal,"Disposal did not restore priority");
                    System.Threading.Thread.CurrentThread.Priority=System.Threading.ThreadPriority.Highest;
                    using(var lease=new RoaMainThreadPriorityLease()){lease.SetActive(true);Need(!lease.Raised,"Already-raised thread was claimed");}
                    Need(System.Threading.Thread.CurrentThread.Priority==System.Threading.ThreadPriority.Highest,"Existing priority was overwritten");
                    System.Threading.Thread.CurrentThread.Priority=System.Threading.ThreadPriority.Normal;
                    using(var lease=new RoaMainThreadPriorityLease()){lease.SetActive(true);System.Threading.Thread.CurrentThread.Priority=System.Threading.ThreadPriority.AboveNormal;}
                    Need(System.Threading.Thread.CurrentThread.Priority==System.Threading.ThreadPriority.AboveNormal,"Later external priority was overwritten");
                }
                catch(Exception error){failure=error;}
                finally{System.Threading.Thread.CurrentThread.Priority=original;}
            });
            thread.Start();Need(thread.Join(10000),"Scheduling probe timed out");if(failure!=null)throw failure;
#endif
            Debug.Log("[CANVAS SCHEDULING] PASS: foreground priority, repeated activation, focus loss, disposal and external-owner restoration.");
        }
        public static void Build(){VerifyGeometry();VerifySnapshot();VerifyAnimation();VerifyFragments();RoaFpsUiStateProbe.Run();RoaFourLaneProbe.VerifyNetwork();RoaCrowdPlayerProbeBuild.Build();}
        static void VerifySnapshot()
        {
            var players=new JArray();
            for(int i=0;i<200;i++)players.Add(new JObject{["id"]="player-"+i,["movementWireId"]=i+1,["name"]="Странник \"Ёж\" 😄 "+i,["hp"]=100-i,["maxHp"]=200,["x"]=i+.125,["z"]=-i,
                ["appearance"]=new JObject{["sex"]="female",["date"]="2026-11-08T00:00:00Z"},["equipment"]=new JObject{["armor"]=new JObject{["itemId"]="armor",["mods"]=new JArray(1,2,3)}}});
            var payload=new JObject{["roomId"]="room-a",["players"]=players,["future"]=new JObject{["ignored"]=true}};
            string packet=new JArray("snapshot",payload,new JObject{["extra"]=1}).ToString(Formatting.None);
            var expected=JObject.Parse(payload.ToString(Formatting.None))["players"].ToObject<System.Collections.Generic.List<PublicPlayer>>();
            var actual=RoaRoomSnapshotFrame.Read("42123"+packet,5);
            Need(JToken.DeepEquals(JToken.FromObject(expected),JToken.FromObject(actual.Players)),"Streaming snapshot changed DTO or nested JSON fields");
            using(var connection=new RoaSocketIoConnection("http://127.0.0.1:3000",null))
            {
                var handle=typeof(RoaSocketIoConnection).GetMethod("HandleFrame",Private);int count=0,legacy=0,errors=0;
                RoaRoomSnapshotFrame.Frame first=null;
                Action<RoaRoomSnapshotFrame.Frame> sink=f=>{count++;if(first==null)first=f;};
                typeof(RoaSocketIoConnection).GetEvent("OnTypedSnapshot",Private).GetAddMethod(true).Invoke(connection,new object[]{sink});
                connection.On("snapshot",_=>legacy++);connection.OnError+=_=>errors++;
                handle.Invoke(connection,new object[]{"42123"+packet});handle.Invoke(connection,new object[]{"42"+packet});
                Need(count==2&&legacy==0&&first.Players[0].Name==actual.Players[0].Name,"Snapshot ownership or Engine.IO/ACK prefix routing broke");
                handle.Invoke(connection,new object[]{"42[\"snapshot\",{\"players\":17}]"});
                Need(errors==1&&count==2,"Malformed snapshot reached gameplay");
                handle.Invoke(connection,new object[]{"42"+packet});Need(count==3,"Snapshot reader did not recover after malformed data");
                handle.Invoke(connection,new object[]{"42"+packet.Replace("[\"snapshot\"","[ \"snapshot\"")});Need(legacy==1,"Legacy snapshot formatting lost its handler");
                handle.Invoke(connection,new object[]{"42"+packet+"{}"});Need(errors==2&&count==3,"Trailing snapshot data was accepted");
                int generic=0;connection.On("probe",a=>{generic++;Need(a.Count==1&&a[0]["text"].Value<string>()=="Ёж 😄","JSON slice lost Unicode or argument ownership");});
                handle.Invoke(connection,new object[]{"42[\"probe\",{\"text\":\"Ёж 😄\"}]"});Need(generic==1,"Generic event routing was lost");
            }
            var host=new GameObject("Streaming snapshot room probe");host.SetActive(false);
            try
            {
                var socket=host.AddComponent<RoaSocketClient>();socket.ApplyServerRoomTransfer(JObject.Parse("{\"roomId\":\"room-a\",\"locationId\":\"room-a\",\"players\":[]}"));
                int count=0;socket.OnRoomSnapshot+=p=>count+=p.Count;
                var apply=typeof(RoaSocketClient).GetMethod("ApplyTypedRoomSnapshotFrame",Private);
                apply.Invoke(socket,new object[]{actual});Need(count==200,"Current room rejected the streaming snapshot");
                actual.RoomId="old-room";apply.Invoke(socket,new object[]{actual});Need(count==200,"Stale room snapshot reached gameplay");
            }
            finally{UnityEngine.Object.DestroyImmediate(host);}
            Debug.Log("[DELAY SOURCES] Snapshot PASS: all DTO/nested fields, Unicode, packet/ACK prefixes, ownership, malformed/recovery/trailing data, legacy/generic events and room isolation.");
        }
        static void VerifyAnimation()
        {
            var host=new GameObject("Cached animation state names probe");var walk=new AnimationClip{legacy=true,name="source_walk"};var idle=new AnimationClip{legacy=true,name="source_idle"};
            try
            {
                walk.SetCurve("",typeof(Transform),"localPosition.x",AnimationCurve.Linear(0,0,1,1));idle.SetCurve("",typeof(Transform),"localPosition.x",AnimationCurve.Linear(0,0,1,0));
                var animation=host.AddComponent<Animation>();animation.AddClip(walk,"walk_alias");animation.AddClip(idle,"idle_alias");animation.Play("walk_alias");
                var clock=new RoaNativeAnimationClock(animation,1);clock.SetManual(true,"walk_alias",0);clock.Advance(.2);
                Need(Mathf.Abs(animation["walk_alias"].time-.2f)<.001f,"Cached clip key lost its animation phase");
                clock.CrossFade("idle_alias",.1f,.3);clock.Advance(.41);
                Need(animation["idle_alias"].weight>.999f&&!animation["walk_alias"].enabled,"Cached alias broke crossfade completion");
                float before=animation["idle_alias"].time;clock.CrossFade("idle_alias",.1f,.5);clock.Advance(.61);
                Need(Mathf.Abs(animation["idle_alias"].time-before-.2f)<.001f,"Repeated crossfade duplicated an active clip");
                clock.SetManual(false,"idle_alias",.7);Need(animation.enabled&&!clock.Manual,"Native animation did not resume");
            }
            finally{UnityEngine.Object.DestroyImmediate(host);UnityEngine.Object.DestroyImmediate(walk);UnityEngine.Object.DestroyImmediate(idle);}
            Debug.Log("[DELAY SOURCES] Animation PASS: authored aliases, phase, repeat crossfade and automatic playback restoration.");
        }
        static void VerifyFragments()
        {
            string file=Environment.GetEnvironmentVariable("ROA_FRAGMENT_FIXTURE");
            if(string.IsNullOrEmpty(file))throw new InvalidOperationException("Explicit fragmented WebSocket fixture required");
            int port=JObject.Parse(System.IO.File.ReadAllText(file))["port"].Value<int>();
            var text=new System.Threading.Tasks.TaskCompletionSource<string>();var complete=new System.Threading.Tasks.TaskCompletionSource<bool>();var packets=new System.Collections.Generic.List<byte[]>();
            using(var transport=new RoaNativeWebSocket())using(var token=new System.Threading.CancellationTokenSource(15000))
            {
                transport.OnMessage+=s=>text.TrySetResult(s);transport.OnBinaryMessage+=b=>{packets.Add(b);if(packets.Count==2)complete.TrySetResult(true);};transport.OnError+=e=>{text.TrySetException(e);complete.TrySetException(e);};
                transport.ConnectAsync(new Uri("ws://127.0.0.1:"+port),token.Token).GetAwaiter().GetResult();
                Need(text.Task.Wait(15000)&&complete.Task.Wait(15000),"Fragmented WebSocket receive timed out");
                Need(text.Task.Result==new string('x',16383)+"я😄"+new string('y',40),"UTF-8 split between receive fragments was corrupted");
                Need(packets[0].Length==64&&packets[1].Length==64&&!ReferenceEquals(packets[0],packets[1])&&packets[0][0]==1&&packets[1][0]==2,"Native transport reused an owned binary snapshot");
            }
            Debug.Log("[DELAY SOURCES] Transport PASS: real fragmented WebSocket with split UTF-8 and independently retained binary packets.");
        }
        public static void VerifyGeometry()
        {
            var host=new GameObject("Reserved actor UI buffer probe",typeof(RectTransform));
            var update=typeof(RoaNameplateBatchGraphic).GetMethod("UpdateGeometry",Private);
            var populate=typeof(RoaNameplateBatchGraphic).GetMethod("OnPopulateMesh",Private,null,new[]{typeof(VertexHelper)},null);
            var meshField=typeof(RoaNameplateBatchGraphic).GetField("_mesh",Private);
            try
            {
                var batch=host.AddComponent<RoaNameplateBatchGraphic>();
                var shape=new UIVertex[4];
                for(int i=0;i<4;i++){shape[i]=UIVertex.simpleVert;shape[i].position=new Vector3((i&1)*8,(i>>1)*12,0);shape[i].uv0=new Vector4((i&1),i>>1,.4f,2);shape[i].uv1=new Vector4(3,4,5,6);}
                int[] indices={0,1,2,2,1,3};Mesh previous=null;int capacity=0;
                foreach(int count in new[]{0,100,99,65,0,65,100,101,200,150,0,200})
                {
                    batch.Begin();for(int i=0;i<count;i++)batch.Append(shape,indices,new Vector2(i*9,3),.5f,.25f,0,0);batch.End();update.Invoke(batch,null);
                    var mesh=(Mesh)meshField.GetValue(batch);
                    if(previous!=null)Need(ReferenceEquals(mesh,previous),"UI mesh was recreated when actor count changed");
                    Need(mesh.vertexCount>=count*4&&mesh.vertexCount>=capacity&&mesh.vertexCount<=60000,"UI vertex buffer shrank or exceeded the Canvas limit");
                    var section=mesh.GetSubMesh(0);Need(section.vertexCount==count*4&&section.indexCount==count*6,"Unused UI buffer capacity became drawable geometry");
                    using(var helper=new VertexHelper())
                    {
                        populate.Invoke(batch,new object[]{helper});var expected=new Mesh();
                        try
                        {
                            helper.FillMesh(expected);var actualVertices=mesh.vertices;var expectedVertices=expected.vertices;
                            var actualUv=new List<Vector4>();mesh.GetUVs(0,actualUv);var expectedUv=new List<Vector4>();expected.GetUVs(0,expectedUv);
                            var actualUv1=new List<Vector4>();mesh.GetUVs(1,actualUv1);var expectedUv1=new List<Vector4>();expected.GetUVs(1,expectedUv1);
                            var actualColors=mesh.colors32;var expectedColors=expected.colors32;
                            for(int i=0;i<expected.vertexCount;i++)Need(Vector3.Distance(actualVertices[i],expectedVertices[i])<.0001f&&actualColors[i].Equals(expectedColors[i])&&actualUv[i]==expectedUv[i]&&actualUv1[i]==expectedUv1[i],"Reserved UI changed glyph position/color/SDF/UV attributes");
                            var actual=mesh.GetTriangles(0);var oracle=expected.GetTriangles(0);Need(actual.Length==oracle.Length,"Reserved UI drew stale indices");
                            for(int i=0;i<actual.Length;i++)Need(actual[i]==oracle[i]&&actual[i]<count*4,"Reserved UI referenced inactive vertices");
                            foreach(var position in actualVertices)Need(!float.IsNaN(position.x)&&!float.IsInfinity(position.x),"Uninitialized spare UI vertices");
                        }
                        finally{UnityEngine.Object.DestroyImmediate(expected);}
                    }
                    if(count<=100&&capacity>=400)Need(mesh.vertexCount==capacity,"Native vertex capacity changed while labels entered/left its reserve");
                    previous=mesh;capacity=mesh.vertexCount;
                }
                batch.Begin();for(int i=0;i<15001;i++)batch.Append(shape,indices,Vector2.zero,1,1,0,0);batch.End();
                update.Invoke(batch,null);var overflow=(RoaNameplateBatchGraphic)typeof(RoaNameplateBatchGraphic).GetField("_overflow",Private).GetValue(batch);
                try
                {
                    update.Invoke(overflow,null);var primary=(Mesh)meshField.GetValue(batch);var extra=(Mesh)meshField.GetValue(overflow);
                    Need(primary.vertexCount<=60000&&primary.GetSubMesh(0).vertexCount==60000&&extra.GetSubMesh(0).vertexCount==4,"Canvas overflow lost geometry or exceeded its vertex limit");
                }
                finally{UnityEngine.Object.DestroyImmediate(overflow.gameObject);}
            }
            finally{UnityEngine.Object.DestroyImmediate(host);}
            Debug.Log("[DELAY SOURCES] Geometry PASS: oracle attributes/indices, visible-count churn, empty/refill, retained capacity, and 60000-vertex overflow.");
        }
    }
}
#endif
