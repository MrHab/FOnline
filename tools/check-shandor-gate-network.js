'use strict';
process.env.NODE_ENV='test';process.env.KROMKA_TEST_TRAVEL='1';
const assert=require('node:assert/strict'),h=require('./check-combat-runtime');
const {frozenZoneProblems}=require('../src/server/zone-runtime');
const graph=require('../data/kromka/zone-graph.json');
const ids=['z_09_13','z_10_13'];
for(const id of ids)assert.deepEqual(frozenZoneProblems(graph,require('../data/zones/authored/'+id+'.json')),[]);
(async()=>{
 let account,sequence=0;
 try{
  await h.startServer();assert.equal((await h.request('/health')).statusCode,200);
  account=await h.registerAccount('shandor',Date.now().toString(36));await h.connectAndJoin(account);
  for(const device of ['desktop','mobile'])for(const[from,to,sign]of[[ids[0],ids[1],1],[ids[1],ids[0],-1]]){
   const response=await h.request('/api/locations/'+from,{timeoutMs:20000});assert.equal(response.statusCode,200);
   const definition=JSON.parse(response.body).location,transition=definition.transitions.find(t=>t.to===to);
   assert(transition,'Missing public paired transition '+from);
   const positioned=await h.socketAck(account.socket,'qaTravel',{to:from,x:sign*159,z:130},20000);
   assert(positioned.ok,JSON.stringify(positioned));assert.equal(positioned.locationId,from);
   assert(Math.abs(positioned.z-130)<3,'Source position escaped concrete gate');
   const state=await h.socketAck(account.socket,'state',{seq:++sequence,x:positioned.x,z:positioned.z,vx:0,vz:0,moving:false,angle:0},15000);assert(state.ok,JSON.stringify(state));
   const arrived=await h.socketAck(account.socket,'changeLocation',{locationId:to,entryKey:transition.entryKey,deviceType:device,controlType:device==='desktop'?'keyboard_mouse':'touch'},20000);
   assert(arrived.ok,JSON.stringify(arrived));assert.equal(arrived.locationId,to);assert.equal(arrived.worldState.roomId,arrived.roomId);
   assert(Number.isFinite(arrived.x)&&Number.isFinite(arrived.z));assert(Math.abs(arrived.z-130)<5,'Arrival left the concrete passage');
  }
  console.log('PASS Shandor–Stvor valley concrete gate: actual authoritative Socket.IO crossings in both directions on desktop and mobile; health and frozen definitions');
 }finally{if(account?.socket)h.closeSocket(account.socket);await h.stopServer();h.cleanupSync();}
})().catch(error=>{console.error(error);console.error(h.serverLogs().slice(-1500));process.exitCode=1;});
