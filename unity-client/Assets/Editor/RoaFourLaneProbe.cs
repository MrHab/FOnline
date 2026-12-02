#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using RealmOfAshes.Net;
using RealmOfAshes.Net.SocketIo;
using RealmOfAshes.World;
using UnityEngine;
using UnityEngine.UI;

namespace RealmOfAshes.EditorTools
{
    public static class RoaFourLaneProbe
    {
        const BindingFlags Private=BindingFlags.Instance|BindingFlags.NonPublic;
        static void Need(bool ok,string message){if(!ok)throw new InvalidOperationException(message);}
        public static void Build(){Run();RoaCrowdPlayerProbeBuild.Build();}
        public static void VerifyNetwork(){CheckNetwork();Debug.Log("[FOUR LANES NETWORK] PASS: pooled/fallback ownership, malformed packets, streaming fields and room guards.");}
        public static void Run()
        {
            CheckHeight();CheckGeometry();CheckNetwork();CheckSockets();
            RoaFrameSpikeProbe.Run();RoaFpsUiStateProbe.Run();RoaMeshDetailProbe.Run();
            RoaWorldMapHeightCacheProbe.Verify();RoaNativeAnimationProbe.Run();RoaNativeEquipmentProbe.Run();
            Debug.Log("[FOUR LANES] PASS: precise indexed heights, packed UI attributes, pooled movement ownership, streaming vitals, authored weapon sockets, native clips/equipment and height-cache contracts.");
        }
        static void CheckHeight()
        {
            var random=new System.Random(71831);var vertices=new List<Vector3>();var indices=new List<int>();
            for(int layer=0;layer<2;layer++)
            {
                int offset=vertices.Count;
                for(int z=0;z<=32;z++)for(int x=0;x<=32;x++)vertices.Add(new Vector3(x-16,layer*10+(float)random.NextDouble(),z-16));
                for(int z=0;z<32;z++)for(int x=0;x<32;x++)
                {
                    if(x==5&&z==7)continue; // A hole must remain a hole.
                    int a=offset+z*33+x;indices.AddRange(new[]{a,a+33,a+1,a+1,a+33,a+34});
                }
            }
            // Narrow steep faces and a degenerate triangle exercise serialized edges.
            int start=vertices.Count;vertices.AddRange(new[]{new Vector3(5,0,5),new Vector3(5.0001f,20,5),new Vector3(5,0,6),Vector3.zero});
            indices.AddRange(new[]{start,start+1,start+2,start+3,start+3,start+3});
            var v=vertices.ToArray();var t=indices.ToArray();var surface=new RoaMeshSurfaceHeight(v,t);
            var buckets=(Dictionary<int,List<int>>)typeof(RoaMeshSurfaceHeight).GetField("_buckets",Private).GetValue(surface);
            void Compare(float x,float z)
            {
                bool expected=ReferenceHeight(v,t,buckets,surface.Bounds,x,z,out float a),actual=surface.TryHeight(x,z,out float b);
                Need(expected==actual&&(!expected||Mathf.Abs(a-b)<=.00002f),$"Height changed at {x:R},{z:R}: {expected}/{a:R}, {actual}/{b:R}");
            }
            for(int i=0;i<25000;i++)Compare((float)random.NextDouble()*34-17,(float)random.NextDouble()*34-17);
            foreach(var p in v){Compare(p.x,p.z);Compare(p.x+.000005f,p.z-.000005f);}
            for(int i=0;i<100;i++)Compare(5+i*.000001f,5.5f);
            Need(surface.EstimatedStorageBytes>=v.Length*12L+t.Length*4L+t.Length/3*24L,"Height cache does not account for the query data");
        }
        static bool ReferenceHeight(Vector3[] v,int[] t,Dictionary<int,List<int>> buckets,Bounds bounds,float x,float z,out float height)
        {
            height=0;if(x<bounds.min.x-.00001f||x>bounds.max.x+.00001f||z<bounds.min.z-.00001f||z>bounds.max.z+.00001f)return false;
            int X=Mathf.Clamp(Mathf.FloorToInt((x-bounds.min.x)/bounds.size.x*32),0,31),Z=Mathf.Clamp(Mathf.FloorToInt((z-bounds.min.z)/bounds.size.z*32),0,31);
            if(!buckets.TryGetValue(Z*32+X,out var candidates))return false;
            bool found=false,contained=false;
            foreach(int index in candidates)
            {
                Vector3 a=v[t[index]],b=v[t[index+1]],c=v[t[index+2]];
                double az=(double)a.z-c.z,ax=(double)a.x-c.x,bz=(double)b.z-c.z,bx=(double)b.x-c.x,qx=(double)x-c.x,qz=(double)z-c.z;
                double den=bz*ax-bx*az;if(Math.Abs(den)<.0000001)continue;
                double u=(bz*qx-bx*qz)/den,w=(-az*qx+ax*qz)/den;
                if(u<-.00002f||w<-.00002f||u+w>1.00002f)continue;
                bool inside=u>=-1e-10&&w>=-1e-10&&u+w<=1+1e-10;
                float hit=(float)(u*a.y+w*b.y+(1-u-w)*c.y);
                if(contained&&!inside)continue;
                if(inside&&!contained){height=hit;found=true;contained=true;continue;}
                if(!found||hit>height)height=hit;found=true;
            }
            return found;
        }
        static void CheckGeometry()
        {
            var host=new GameObject("Packed UI attribute probe",typeof(RectTransform));
            try
            {
                var batch=host.AddComponent<RoaNameplateBatchGraphic>();var vertex=UIVertex.simpleVert;
                vertex.position=new Vector3(8,12,0);vertex.color=new Color32(32,64,128,200);
                vertex.uv0=new Vector4(.8f,.6f,.4f,2);vertex.uv1=new Vector4(3,4,5,6);
                var shape=new[]{vertex,vertex,vertex};int[] indices={0,1,2};
                var update=typeof(RoaNameplateBatchGraphic).GetMethod("UpdateGeometry",Private);
                for(int i=0;i<4;i++)
                {
                    batch.Begin();batch.Append(shape,indices,new Vector2(i,2),.5f,i<2?.5f:.25f,0,0);batch.End();update.Invoke(batch,null);
                    var mesh=(Mesh)typeof(RoaNameplateBatchGraphic).GetField("_mesh",Private).GetValue(batch);
                    var uv=new List<Vector4>();mesh.GetUVs(0,uv);var uv1=new List<Vector4>();mesh.GetUVs(1,uv1);
                    Need(mesh.vertexCount>=3&&mesh.GetSubMesh(0).vertexCount==3&&Mathf.Abs(mesh.vertices[0].x-(i+(i<2?4:2)))<.0001f,"Packed UI moved a glyph");
                    Need(mesh.colors32[0].Equals(new Color32(32,64,128,100)),"Packed UI changed its color or alpha");
                    Need(uv[0].w==2&&uv1[0]==vertex.uv1&&mesh.normals[0]==vertex.normal&&mesh.tangents[0]==vertex.tangent,"Packed UI lost SDF/normal/tangent attributes");
                }
            }
            finally{UnityEngine.Object.DestroyImmediate(host);}
        }
        static void CheckNetwork()
        {
            string file=Path.GetFullPath(Path.Combine(Application.dataPath,"../../tools/fixtures/player-frame-binary.json"));
            var fixture=JObject.Parse(File.ReadAllText(file));byte[] bytes=Convert.FromBase64String(fixture["packet"].Value<string>());
            var binary=typeof(RoaSocketIoConnection).GetMethod("HandleBinaryFrame",Private);
            var leaseCount=typeof(RoaPlayerFrameBinary).GetField("BorrowedLeases",BindingFlags.Static|BindingFlags.NonPublic);
            var inbox=new RoaBinaryPlayerFrameInbox();RoaPlayerFrameBinary.Frame borrowed=null;
            using(var connection=new RoaSocketIoConnection("http://127.0.0.1:3000",null))
            {
                Action<RoaPlayerFrameBinary.Frame> sink=frame=>{borrowed=frame;Need((int)leaseCount.GetValue(null)==1,"Pooled frame was not leased");inbox.Offer(frame);};
                typeof(RoaSocketIoConnection).GetEvent("OnBorrowedMovement",Private).GetAddMethod(true).Invoke(connection,new object[]{sink});
                for(int i=0;i<100;i++){binary.Invoke(connection,new object[]{bytes});Need((int)leaseCount.GetValue(null)==0&&borrowed.Rows==null,"Movement lease escaped its callback");}
                var retained=inbox.Take(out string room);Need(retained.Length==((JArray)fixture["payload"]["players"]).Count&&room==fixture["payload"]["roomId"].Value<string>(),"Pooled capacity leaked dummy players");
                foreach(var bad in fixture["invalid"])binary.Invoke(connection,new object[]{Convert.FromBase64String(bad.Value<string>())});
                Need((int)leaseCount.GetValue(null)==0,"Malformed movement leaked pooled rows");
                typeof(RoaSocketIoConnection).GetEvent("OnBorrowedMovement",Private).GetRemoveMethod(true).Invoke(connection,new object[]{sink});
                Action<RoaPlayerFrameBinary.Frame> fail=_=>throw new InvalidOperationException("intentional callback failure");
                typeof(RoaSocketIoConnection).GetEvent("OnBorrowedMovement",Private).GetAddMethod(true).Invoke(connection,new object[]{fail});
                try{binary.Invoke(connection,new object[]{bytes});throw new Exception("Callback failure was swallowed");}catch(TargetInvocationException error){Need(error.InnerException is InvalidOperationException,"Unexpected callback failure");}
                Need((int)leaseCount.GetValue(null)==0,"Throwing movement callback leaked pooled rows");
                typeof(RoaSocketIoConnection).GetEvent("OnBorrowedMovement",Private).GetRemoveMethod(true).Invoke(connection,new object[]{fail});
                int copies=0;Action<RoaPlayerFrameBinary.Frame> copySink=_=>copies++;
                typeof(RoaSocketIoConnection).GetEvent("OnBorrowedMovement",Private).GetAddMethod(true).Invoke(connection,new object[]{copySink});
                RoaPlayerFrameBinary.Frame owned=null;connection.OnBinaryMovement+=frame=>owned=frame;
                binary.Invoke(connection,new object[]{bytes});var ownedRows=owned.Rows;
                binary.Invoke(connection,new object[]{bytes});
                Need(copies==2&&ownedRows!=null&&!ReferenceEquals(ownedRows,owned.Rows)&&(int)leaseCount.GetValue(null)==0,"A public movement listener lost ownership of its retained snapshot");
            }
            var rows=new JArray();for(int i=0;i<200;i++)rows.Add(new JArray("actor-"+i,100-i,200,i+.25,100,i&7,1700000000000L+i,i%2==0?"wood":""));
            var payload=new JObject{["roomId"]="room-a",["players"]=rows,["futureMetadata"]=new JObject{["ignored"]=true}};
            string body=new JArray("playerVitals",payload,new JObject{["extra"]=1}).ToString(Formatting.None);
            var typed=RoaPlayerVitalsFrame.Read(body,0);Need(typed.Players.Count==200,"Streaming vitals lost players");
            for(int i=0;i<200;i++){var p=typed.Players[i];Need(p.Id=="actor-"+i&&p.Hp==100-i&&p.MaxHp==200&&p.Ap==i+.25f&&p.MaxAp==100&&p.Dead==((i&1)!=0)&&p.Downed==((i&2)!=0)&&p.Invisible==((i&4)!=0)&&p.DownedUntil==1700000000000L+i&&p.Gathering==(i%2==0?"wood":""),"Streaming vitals changed a field");}
            Need(RoaPlayerVitalsFrame.Read("123"+body,3).Players.Count==200,"Ack prefix broke streaming vitals");
            using(var connection=new RoaSocketIoConnection("http://127.0.0.1:3000",null))
            {
                int dispatches=0,legacy=0;Action<RoaPlayerVitalsFrame.Frame> sink=frame=>{dispatches++;Need(frame.Players.Count==200,"Typed transport lost vitals");};
                connection.On("playerVitals",_=>legacy++);
                typeof(RoaSocketIoConnection).GetEvent("OnTypedVitals",Private).GetAddMethod(true).Invoke(connection,new object[]{sink});
                typeof(RoaSocketIoConnection).GetMethod("DispatchEvent",Private).Invoke(connection,new object[]{body});
                Need(dispatches==1&&legacy==0,"Typed transport built/dispatched another JSON tree");
                int errors=0;connection.OnError+=_=>errors++;
                var malformed=new JArray("playerVitals",new JObject{["roomId"]="room-a",["players"]=new JArray{new JArray("short",1)}}).ToString(Formatting.None);
                typeof(RoaSocketIoConnection).GetMethod("DispatchEvent",Private).Invoke(connection,new object[]{malformed});
                Need(errors==1&&dispatches==1,"Malformed vitals reached gameplay callbacks");
                typeof(RoaSocketIoConnection).GetMethod("DispatchEvent",Private).Invoke(connection,new object[]{body});
                Need(dispatches==2,"Streaming serializer did not recover after a malformed event");
                typeof(RoaSocketIoConnection).GetMethod("DispatchEvent",Private).Invoke(connection,new object[]{body.Replace("[\"playerVitals\"","[ \"playerVitals\"")});
                Need(legacy==1&&dispatches==2,"Legacy JSON formatting lost its fallback");
            }
            var host=new GameObject("Typed vitals room probe");host.SetActive(false);
            try
            {
                var client=host.AddComponent<RoaSocketClient>();client.ApplyServerRoomTransfer(JObject.Parse("{\"roomId\":\"room-a\",\"locationId\":\"room-a\",\"players\":[]}"));
                int delivered=0;client.OnPlayerVitals+=_=>delivered++;
                var apply=typeof(RoaSocketClient).GetMethod("ApplyTypedPlayerVitalsFrame",Private);apply.Invoke(client,new object[]{typed});Need(delivered==200,"Current room rejected typed vitals");
                typed.RoomId="old-room";apply.Invoke(client,new object[]{typed});Need(delivered==200,"Old-room vitals crossed a transition");
            }
            finally{UnityEngine.Object.DestroyImmediate(host);}
        }
        static void CheckSockets()
        {
            var root=new GameObject("Authored socket probe");var socket=new GameObject("socket");socket.transform.SetParent(root.transform,false);
            socket.transform.localPosition=new Vector3(.4f,.2f,-.3f);socket.transform.localRotation=Quaternion.Euler(20,30,40);
            var cache=new RoaAuthoredSocketPose();
            try
            {
                for(int i=0;i<20;i++)
                {
                    root.transform.SetPositionAndRotation(new Vector3(i,2*i,3*i),Quaternion.Euler(i*2,i*7,i*3));
                    var local=root.transform.worldToLocalMatrix*socket.transform.localToWorldMatrix;
                    var expected=Matrix4x4.TRS(local.GetColumn(3),local.rotation,Vector3.one).inverse;var actual=cache.Inverse(root.transform,socket.transform);
                    for(int j=0;j<16;j++)Need(Mathf.Abs(expected[j]-actual[j])<.00002f,"Cached weapon socket changed its authored mount");
                }
                var animated=new GameObject("Animated socket");animated.transform.SetParent(root.transform,false);animated.AddComponent<Animation>();
                cache.Inverse(root.transform,animated.transform);animated.transform.localPosition=Vector3.right;
                Need(Mathf.Abs(cache.Inverse(root.transform,animated.transform).m03+1)<.00002f,"Animated socket was incorrectly cached");
            }
            finally{UnityEngine.Object.DestroyImmediate(root);}
        }
    }
}
#endif
