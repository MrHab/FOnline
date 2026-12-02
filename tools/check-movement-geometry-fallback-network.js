'use strict';
const assert=require('node:assert/strict'),http=require('node:http'),express=require('express');
const {once}=require('node:events'),{io:connect}=require('socket.io-client');
const {createNetworkServer}=require('../src/server/network-io');
const delay=ms=>new Promise(resolve=>setTimeout(resolve,ms));
async function until(predicate){for(let i=0;i<500;i++){if(predicate())return;await delay(10);}throw Error('Network geometry fallback deadline exceeded');}
function get(port){return new Promise((resolve,reject)=>{http.get({host:'127.0.0.1',port,path:'/health'},res=>{let body='';res.on('data',x=>body+=x);res.on('end',()=>resolve(JSON.parse(body)));}).on('error',reject);});}
async function run(batchLimit,expectedLimit){
 process.env.MOVEMENT_GEOMETRY_PREFETCH='1';
 if(batchLimit===undefined)delete process.env.MOVEMENT_GEOMETRY_BATCH_LIMIT;
 else process.env.MOVEMENT_GEOMETRY_BATCH_LIMIT=String(batchLimit);
 const app=express(),{server,io}=createNetworkServer(app,{transports:['websocket'],cors:{origin:true}},{mode:'worker',capacity:1024});
 assert.equal(io.metrics().movementStageLimit,expectedLimit,'Geometry batch limit parsing/bounds changed');
 app.get('/health',(_req,res)=>res.json({ok:true,network:io.metrics()}));
 let last=0,peer;
 io.on('connection',socket=>{peer=socket;socket.on('state',data=>{last=data.seq;});socket.on('action',(_data,ack)=>ack({last}));});
 let client;
 try{
  await new Promise(resolve=>server.listen(0,'127.0.0.1',resolve));
  const port=server.address().port;client=connect('http://127.0.0.1:'+port,{transports:['websocket'],forceNew:true,reconnection:false});
  await once(client,'connect');await until(()=>peer&&io.movementGeometry.stats.ready);
  const send=seq=>client.emit('state',{seq,x:seq/100,z:0,vx:1,vz:0,angle:0,moving:true,crouching:false,turning:false});
  const action=()=>new Promise((resolve,reject)=>client.timeout(5000).emit('action',{},(error,value)=>error?reject(error):resolve(value)));
  for(let seq=1;seq<=500;seq++)send(seq);
  await until(()=>io.metrics().movementStaged>0);
  assert.equal((await action()).last,500,'Staged motion was overtaken by an action');
  const exit=once(io.movementGeometry.worker,'exit');await io.movementGeometry.worker.terminate();await exit;
  assert.equal(io.movementGeometry.closed,true);
  const staged=io.metrics().movementStaged;
  for(let seq=501;seq<=1000;seq++)send(seq);
  assert.equal((await action()).last,1000,'Worker failure broke authoritative delivery');
  assert.equal(io.metrics().movementStaged,staged,'Failed worker kept adding a speculative scheduling turn');
  const health=await get(port);assert.equal(health.ok,true);assert.equal(health.network.geometryPrefetch.ready,false);
  console.log(`Geometry fallback network PASS (limit=${expectedLimit}): actual /health + Socket.IO, staged motion/action order, forced geometry worker exit, immediate ordinary delivery and ACK after failure.`);
 }finally{client?.disconnect();await new Promise(resolve=>server.close(resolve));}
}
(async()=>{
 for(const [value,expected] of [[undefined,128],[512,512],['invalid',128],[513,128]])await run(value,expected);
})().catch(error=>{console.error(error);process.exitCode=1;});
