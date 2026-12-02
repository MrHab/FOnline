'use strict';
// Candidate target: tools/check-stvor-street-ground-network.js.
// Uses the existing isolated DATA_DIR/ephemeral-port server harness. Never reads
// Unity Logs, edits authored terrain or adds a runtime diagnostic API.
process.env.NODE_ENV='test';process.env.KROMKA_TEST_TRAVEL='1';
const assert=require('node:assert/strict'),fs=require('node:fs'),path=require('node:path'),vm=require('node:vm');
const {createRequire}=require('node:module');
const h=require('./check-combat-runtime');
const terrain=require('../src/server/sector-terrain');
terrain.prepareSavedGroundSupport();
const {createLocationCollision,circleBlockerPenalty}=require('../src/server/location-collision');
const root=path.resolve(__dirname,'..'),source=path.join(root,'src/server/sector-terrain.js');
const requireHere=createRequire(source),box={exports:{}};
// Existing support-cache check uses this exact pattern: expose the actual
// private provider without replacing any production function body.
vm.runInNewContext(fs.readFileSync(source,'utf8')+'\nmodule.exports.__savedStreetSupport=meshSupport;',{module:box,exports:box.exports,require:requireHere},{filename:source});
const profile=terrain.find('sluiceCity');
const golden=[{x:14.9,z:45,h:0.8696075081825256,slope:.1},{x:-37.7432556,z:10.8438492,h:-1.4059321880340576},{x:20.5,z:33.75,h:.4076269}];
for(const p of golden){const hit=box.exports.__savedStreetSupport(profile,p.x,p.z);assert(hit);assert(Math.abs(hit.height-p.h)<1e-6,`Actual movement provider differs from accepted saved-plane witness at${p.x},${p.z}`);if(p.slope!==undefined)assert(Math.abs(hit.slope-p.slope)<1e-6);}
const start={x:14.9,z:45},end={x:18.1,z:45};
const {locationObjectBlockers}=createLocationCollision({tile:2});
let actor;
async function walkPrecisely(state,target){
 for(let frame=0;frame<60;frame++){
  const dx=target.x-state.x,dz=target.z-state.z,distance=Math.hypot(dx,dz);
  if(distance<.05)return true;
  await new Promise(resolve=>setTimeout(resolve,58));
  const reply=await h.socketAck(actor.socket,'state',{seq:actor.movementSeq=(actor.movementSeq||0)+1,x:target.x,z:target.z,angle:Math.atan2(dx,dz),moving:true,turning:false,crouching:false,vx:5.5*dx/distance,vz:5.5*dz/distance});
  const self=reply?.self||reply;
  assert(Number.isFinite(self?.x)&&Number.isFinite(self?.z),'ordinary movement acknowledgement lacks position');
  state.x=self.x;state.z=self.z;
 }
 return false;
}
(async()=>{
 try{
  assert.notEqual(path.resolve(h.DATA_DIR),path.join(root,'data'),'never use authored/production saves');
  await h.startServer();const health=await h.request('/health');assert.equal(health.statusCode,200);assert.equal(JSON.parse(health.body).ok,true);
  const response=await h.request('/api/locations/sluiceCity');assert.equal(response.statusCode,200);const body=JSON.parse(response.body),city=body.location||body.definition||body;
  const blockers=[...terrain.staticBlockers('sluiceCity'),...(city.objects||[]).flatMap(locationObjectBlockers)];
  for(let i=0;i<=32;i++){const x=start.x+(end.x-start.x)*i/32,z=start.z;assert(!terrain.isWaterAt('sluiceCity',x,z,.48));assert(blockers.every(b=>circleBlockerPenalty(x,z,.48,b)<=.001),'actual authored route is obstructed; report it instead of changing fixture geometry');}
  actor=await h.registerAccount('stvorstreet',Date.now().toString(36));await h.connectAndJoin(actor);
  const ping=await h.socketAck(actor.socket,'networkPing',{clientTime:123});assert.equal(ping.ok,true);assert.equal(ping.clientTime,123);assert(Number.isFinite(ping.serverTime));
  const travel=await h.socketAck(actor.socket,'qaTravel',{to:'sluiceCity',x:start.x,z:start.z});assert.equal(travel.ok,true);
  // QA is only the initial placement; both legs use ordinary real state ACKs.
  const self=travel.self||travel;assert.equal(self.locationId,'sluiceCity');const state={x:Number(self.x),z:Number(self.z)};
  assert(Number.isFinite(state.x)&&Number.isFinite(state.z));
  // Transfers intentionally choose a safe tile centre. Reach the original
  // surveyed start through ordinary movement; never bypass spawn validation.
  assert.deepEqual(state,{x:15,z:45},'surveyed safe spawn tile changed');
  assert(await walkPrecisely(state,start),'ordinary movement could not reach the exact surveyed start');
  assert(await walkPrecisely(state,end),'real server rejected the outward authored street walk');
  assert(await walkPrecisely(state,start),'real server rejected the return authored street walk');
  console.log('PASS Stvor saved street support: actual production support-plane goldens; isolated real server /health + Socket.IO ping; ordinary packet street round trip; authored geometry unchanged.');
 }finally{if(actor)h.closeSocket(actor);await h.stopServer();h.cleanupSync();}
})().catch(error=>{console.error(error?.stack||error);console.error(h.serverLogs().slice(-3000));process.exitCode=1;});
