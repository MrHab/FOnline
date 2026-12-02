'use strict';
process.env.NODE_ENV='test';process.env.KROMKA_TEST_TRAVEL='1';process.env.PLAYER_INTEREST_MODE='spatial';
process.env.PLAYER_FRAME_BINARY='1';
process.env.KROMKA_TEST_SKIP_ONBOARDING='1';
const assert=require('node:assert/strict'),h=require('./check-combat-runtime');
const {playerFrameRows}=require('./lib/player-frame-decoder');
const accounts={},delay=ms=>new Promise(resolve=>setTimeout(resolve,ms));
async function main(){
 await h.startServer();
 const suffix=Date.now().toString(36);
 for(const [role,name] of [['actor','Дозорный'],['near','Дозор'],['far','Следопыт']]) {
  const account=accounts[role]=await h.registerAccount(role,suffix);
  account.name=name;
  await h.connectAndJoin(account,{playerFrameVersion:1,playerFrameBinaryVersion:1,playerSnapshotVersion:1});
 }
 const {actor,near,far}=accounts;
 const move=async(p,x)=>{
  const r=await h.socketAck(p.socket,'qaTravel',{to:'sluiceCity',x,z:0});assert(r.ok,r.error);return r;
 };
 const a=await move(actor,-60),n=await move(near,-60),f=await move(far,60);
 assert(Math.abs(a.x-n.x)<10);assert(Math.abs(a.x-f.x)>96,'Fixture is not outside the near cells');
 const ids=new Map([actor,near,far].map(p=>[p.join.self.movementWireId,p.socket.id]));
 const received=new Map([[near,[]],[far,[]]]);
 for(const [p,frames]of received)p.socket.on('playerFrame',packet=>{
  for(const row of playerFrameRows(packet,ids))if(row[0]===actor.socket.id)frames.push({row,reliable:packet.reliable,at:Date.now()});
 });
 const state=async(seq,moving=true)=>h.socketAck(actor.socket,'state',{seq,x:a.x,z:a.z,vx:0,vz:0,angle:seq*.02,moving,crouching:false,turning:false});
 await state(1);await delay(250);for(const frames of received.values())frames.length=0;
 const started=Date.now();
 for(let seq=2;seq<=31;seq++){assert((await state(seq)).ok);await delay(50);}
 await delay(100);
 const nearFrames=received.get(near),farFrames=received.get(far);
 assert(nearFrames.length>=20,'Nearby cadence was reduced');assert(farFrames.length>=5,'Far updates disappeared');
 assert(farFrames.length<nearFrames.length*.6,
  `Far updates were not grouped (${nearFrames.length} near, ${farFrames.length} far in ${Date.now()-started} ms)`);
 const stopped=Date.now();await state(32,false);await delay(120);
 assert(farFrames.some(frame=>frame.row[1]===32&&frame.reliable&&frame.row[7]===0&&frame.at-stopped<150),'Reliable far stop was delayed');
 assert(nearFrames.some(frame=>frame.row[1]===32&&frame.reliable));
 assert(JSON.parse((await h.request('/health')).body).ok);
 console.log(`Player interest network PASS: real city positions, nearby ${nearFrames.length} / far ${farFrames.length} updates, reliable stop, actual /health and Socket.IO.`);
}
main().catch(error=>{console.error(error);console.error(h.serverLogs().slice(-2000));process.exitCode=1;})
 .finally(async()=>{for(const p of Object.values(accounts))h.closeSocket(p);await h.stopServer();h.cleanupSync();});
