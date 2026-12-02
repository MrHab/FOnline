'use strict';
const assert=require('node:assert/strict'),http=require('node:http'),path=require('node:path');
const {fork}=require('node:child_process'),{io:connect}=require('socket.io-client');
const {createNetworkServer}=require('../src/server/network-io');
const delay=ms=>new Promise(resolve=>setTimeout(resolve,ms));
const message=(child,type)=>new Promise((resolve,reject)=>{
  const timer=setTimeout(()=>reject(new Error('Origin probe timed out')),6000);
  child.once('error',e=>{clearTimeout(timer);reject(e);});
  const receive=row=>{if(row.type!==type)return;clearTimeout(timer);child.off('message',receive);resolve(row);};
  child.on('message',receive);
});
async function attempt(url,origin){
  const socket=connect(url,{transports:['websocket'],extraHeaders:{Origin:origin},forceNew:true,reconnection:false,timeout:2000});
  try{return await new Promise(resolve=>{socket.once('connect',()=>resolve(true));socket.once('connect_error',()=>resolve(false));});}
  finally{socket.close();}
}
(async()=>{
  for(const mode of ['worker','pool']) {
    let callbacks=0;
    const {server,io}=createNetworkServer((req,res)=>res.end('ok'),{cors:{origin:(origin,done)=>{callbacks++;done(new Error('Generic callback must not run for an explicit policy'));}}},
      {mode,capacity:12,processes:2,allowedOrigins:['http://allowed.test']});
    await new Promise(resolve=>server.listen(0,'127.0.0.1',resolve));
    const url='http://127.0.0.1:'+server.address().port;
    let child;
    try {
      assert(await attempt(url,'http://allowed.test'));assert(!await attempt(url,'http://denied.test'));
      child=fork(path.join(__dirname,'lib/network-origin-probe-client.js'),[],{stdio:['ignore','ignore','inherit','ipc']});
      await message(child,'ready');const result=message(child,'result');
      const armed=message(child,'armed');
      child.send({type:'go',url,origin:'http://allowed.test'});
      await armed;
      // Simulate a busy world without using CPU or blocking the network process.
      const blockedAt=Date.now();
      Atomics.wait(new Int32Array(new SharedArrayBuffer(4)),0,0,700);
      const unblockedAt=Date.now();
      const connection=await result;assert(connection.ok,connection.error);
      assert(connection.startedAt>=blockedAt&&connection.startedAt<unblockedAt,'Client did not start during the world block');
      assert(connection.ms<500,'Handshake waited for the blocked authoritative world: '+connection.ms);
      io.setAllowedOrigins(['http://new.test']);await delay(50);
      assert(!await attempt(url,'http://allowed.test'));assert(await attempt(url,'http://new.test'));
      io.setAllowedOrigins(['*']);await delay(50);assert(await attempt(url,'http://anything.test'));
      assert.equal(callbacks,0);assert.throws(()=>io.setAllowedOrigins([null]),/Invalid origin policy/);
      console.log(`${mode} origin policy PASS: denied/allowed/wildcard/update, no origin RPC, handshake ${connection.ms.toFixed(1)} ms started during a proven 700 ms world block.`);
    }finally{if(child?.connected)child.disconnect();if(child&&child.exitCode===null)child.kill();await new Promise(resolve=>server.close(resolve));}
  }
})().catch(e=>{console.error(e);process.exitCode=1;});
