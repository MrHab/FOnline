'use strict';
process.env.NODE_ENV='test'; process.env.KROMKA_TEST_TRAVEL='1';
const assert=require('node:assert/strict');
const h=require('./check-combat-runtime');
const {SPAN}=require('../src/server/movement-arrival-sequence');
const delay=ms=>new Promise(r=>setTimeout(r,ms));
let account;
const state=(seq,at)=>({seq,x:at.x,z:at.z,vx:0,vz:0,angle:0,moving:false,crouching:false,turning:false});
const xy=row=>({x:Number(row.x),z:Number(row.z)});
const ack=(event,data)=>h.socketAck(account.socket,event,data,20000);
async function place(to,at){const r=await ack('qaTravel',{to,...at});assert.equal(r.ok,true,r.error);return r;}
async function main(){
 try{
  await h.startServer();assert.equal((await h.request('/health')).statusCode,200);
  account=await h.registerAccount('arrivalseq',Date.now().toString(36));
  const {join:joined}=await h.connectAndJoin(account,{movementSequenceVersion:1});
  let previousBase=joined.self.movementSequenceBase;
  assert.equal(previousBase,SPAN);
  // Delayed old-room frames, and a same-room teleport, must retain arrival.
  for(const [to,at] of [['sluiceCity',{x:-29,z:31}],['sluiceCity',{x:15,z:47}],['stvorBank',{x:0,z:-6}]]){
   const r=await place(to,at);const base=r.self.movementSequenceBase;
   assert.equal(base,previousBase+SPAN);
   const arrival=xy(r.self);
   await delay(100);
   for(const seq of [previousBase+100,base+SPAN+1,0]){
    const s=await ack('state',state(seq,{x:arrival.x+20,z:arrival.z+20}));
    assert.equal(s.ok,true,s.error);assert.deepEqual(xy(s.self),arrival,'Old/future/missing movement shifted arrival');
   }
   // Flood the actual compact worker/coalescing path, not only reliable acks.
   for(let i=1;i<=30;i++)account.socket.emit('state',state(previousBase+200+i,{x:arrival.x+20,z:arrival.z+20}));
   await delay(150);
   const s=await ack('state',state(base+1,arrival));assert.equal(s.ok,true,s.error);
   assert.deepEqual(xy(s.self),arrival);
   if(to==='stvorBank'){
    await delay(100);
    const moved={x:arrival.x,z:arrival.z+.15};
    const step=await ack('state',state(base+2,moved));assert.equal(step.ok,true,step.error);
    assert.deepEqual(xy(step.self),moved,'Valid new-arrival movement must still work');
   }
   previousBase=base;
  }
  const bank=require('../data/locations/stvorBank.json');const portal=bank.transitions.find(t=>t.to==='sluiceCity');assert.ok(portal);
  const at={x:(portal.tx-bank.map.width/4+.5)*2,z:(portal.tz-bank.map.depth/4+.5)*2};
  const near=await place('stvorBank',at);const oldBase=near.self.movementSequenceBase;
  const exited=await ack('changeLocation',{locationId:'sluiceCity',entryKey:portal.entryKey});
  assert.equal(exited.ok,true,exited.error);assert.equal(exited.self.movementSequenceBase,oldBase+SPAN);
  const arrival=xy(exited.self);await delay(100);
  const stale=await ack('state',state(oldBase+999,{x:0,z:0}));assert.deepEqual(xy(stale.self),arrival);
  const current=await ack('state',state(exited.self.movementSequenceBase+1,arrival));assert.equal(current.ok,true);
  assert.deepEqual(xy(current.self),arrival);
  assert.equal(current.self.movementSequenceAccepted,exited.self.movementSequenceBase+1);
  console.log('Movement arrival network PASS: health, real Socket.IO, same/different-room transfers, stale compact burst, future/missing sequence rejection and normal bank exit.');
 }finally{h.closeSocket(account);await delay(50);await h.stopServer();h.cleanupSync();}
}
main().catch(e=>{console.error(e);process.exitCode=1;});
