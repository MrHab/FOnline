'use strict';
const fs=require('node:fs'),path=require('node:path'),assert=require('node:assert/strict');
const active=require('../src/server/artifact-active');
const h=require('./check-combat-runtime');
const accounts={};
const wait=ms=>new Promise(r=>setTimeout(r,ms));
const work=process.env.ROA_ARTIFACT_DIRECTION_WORK||path.join(h.DATA_DIR,'direction-evidence');
const req=(key,event,data)=>h.socketAck(accounts[key].socket,event,data);
const types=['spring','vein','warmer','thunderer'];
function geometry(){
 const origin={x:0,z:0},aim=active.directionAim(origin,{x:100,z:0},5);
 assert.equal(aim.x,5);assert.equal(aim.z,0);assert.equal(aim.angle,Math.PI/2);
 assert.equal(active.directionAim(origin,{x:0,z:0},5),null);
 assert.equal(active.directionAim(origin,{x:null,z:0},5),null);
 assert.equal(active.directionAim(origin,{x:Infinity,z:0},5),null);
 assert(active.directionAim(origin,{x:.01,z:0},5));
 const near={id:'near',x:2,z:0},far={id:'far',x:4,z:0},off={id:'off',x:1,z:2},back={id:'back',x:-1,z:0};
 assert.equal(active.firstDirectionalTarget(origin,aim,5,[off,far,back,near],()=>true),near);
 assert.equal(active.firstDirectionalTarget(origin,aim,5,[far,near],x=>x!==2),far);
 assert.equal(active.firstDirectionalTarget(origin,aim,5,[off,back],()=>true),null);
 assert.deepEqual(active.directionalEnd(origin,aim,5,x=>x<3),{x:2.75,z:0});
}
async function cast(key,type,point,extra={}){
 const relay=new Promise((resolve,reject)=>{
  const timer=setTimeout(()=>reject(new Error('No artifact relay: '+key)),5000);
  accounts[key].socket.once('artifactAbilityUsed',value=>{clearTimeout(timer);resolve(value);});
 });
 const ack=await req(key,'useArtifactAbility',{recordId:type,...point,...extra});
 assert.equal(ack.ok,true,JSON.stringify(ack));return {ack,relay:await relay};
}
(async()=>{
 geometry();fs.mkdirSync(work,{recursive:true});await h.startServer();
 const roles=['empty','hit','chain','offaxis','flame','hot','spring','vein','unity'];
 const suffix=Date.now().toString(36);
 for(const key of roles){accounts[key]=await h.registerAccount('dir_'+key,suffix);await h.connectAndJoin(accounts[key]);h.closeSocket(accounts[key]);await wait(80);}
 await wait(200);await h.stopServer();
 const users=JSON.parse(fs.readFileSync(path.join(h.DATA_DIR,'users.json'))),saveFile=path.join(h.DATA_DIR,'saves.json'),saves=JSON.parse(fs.readFileSync(saveFile));
 const base=JSON.parse(fs.readFileSync(path.resolve(__dirname,'../data/locations/oldDepot.json')));
 const locdir=path.join(h.DATA_DIR,'locations');fs.mkdirSync(locdir,{recursive:true});
 for(const key of roles){
  const id='artifactDirection_'+(['chain','offaxis'].includes(key)?'hit':key==='hot'?'flame':key);
  const loc={...base,id,name:id,pvpMode:'pvp',safe:false,privateInstance:false,pveArea:false,objects:[],enemyCap:0,spawnCount:0,spawn:{x:0,z:-22},entryFromWorld:{x:0,z:-22}};
  delete loc.worldSiteId;delete loc.siteId;
  fs.writeFileSync(path.join(locdir,id+'.json'),JSON.stringify(loc));
  h.seedCharacterState(accounts[key],{locationId:id,spawnX:key==='chain'?6:key==='offaxis'?8:key==='hot'?-3:0,spawnZ:key==='offaxis'?-20:-22,level:50,special:{str:5,per:5,end:10,cha:5,int:5,agi:5,luck:5}},users,saves);
  const state=saves.characters[users.users[accounts[key].login].id][accounts[key].characterId].state;
  Object.assign(state.inventory,{artifactBelt4:1});state.equipment.artifactBelt='artifactBelt4';
  state.artifactRecords=types.map(typeId=>({id:typeId,typeId,itemId:'artifact'+typeId[0].toUpperCase()+typeId.slice(1),tier:2,stabilized:true,revealed:true,hot:false}));
  state.artifactSlots=types.slice();state.artifactRuntime={};
  for(const r of state.artifactRecords)state.inventory[r.itemId]=1;
 }
 fs.writeFileSync(saveFile,JSON.stringify(saves));await h.startServer();
 for(const key of roles)if(key!=='unity')await h.connectAndJoin(accounts[key]);
 const report={status:'RUNNING',geometry:'PASS',cases:[]};
 // No hovered actor and no target ID: still casts, relays along +X, and spends one cooldown.
 const point=(key,dx)=>({x:accounts[key].join.self.x+dx,z:accounts[key].join.self.z});
 let result=await cast('empty','thunderer',point('empty',100),{targetId:accounts.chain.socket.id});
 assert.deepEqual(result.ack.hitIds,[]);assert.equal(result.relay.hitPoints.length,0);
 assert(result.relay.targetX-result.relay.castX>5 && result.relay.targetX-result.relay.castX<=15);assert(Math.abs(result.relay.targetZ-result.relay.castZ)<.001);assert(Math.abs(result.relay.angle-Math.PI/2)<.001);
 const cooldown=result.ack.cooldownUntil;assert(cooldown>Date.now()+50000);
 const repeated=await req('empty','useArtifactAbility',{recordId:'thunderer',...point('empty',100)});assert.equal(repeated.ok,false);assert.equal(repeated.self.artifactRuntime.activeCooldowns.thunderer,cooldown);
 report.cases.push('empty directional lightning, no target ID, forged ID ignored, cooldown once');
 result=await cast('hit','thunderer',point('hit',100));
 assert.equal(result.ack.hitIds[0],accounts.chain.socket.id);assert.equal(result.ack.hitIds[1],accounts.offaxis.socket.id);
 const victim=(await req('chain','state',{profileOnly:true})).self;assert(victim.hp<accounts.chain.join.self.hp,'Directionally selected player was not damaged');
 report.cases.push('first actor on ray and existing chain jumps without target ID');
 // The cone hits a player left of the caster despite the caster facing +Z.
 result=await cast('flame','warmer',point('flame',-100));assert.equal(result.ack.hitCount,1);assert(Math.abs(result.relay.angle+Math.PI/2)<.001);
 assert((await req('hot','state',{profileOnly:true})).self.hp<accounts.hot.join.self.hp,'Flame ignored cursor direction');
 report.cases.push('flame damage and visual angle use cursor rather than facing');
 for(const type of ['spring','vein']){
  const rejected=await req(type,'useArtifactAbility',{recordId:type,x:null,z:0});assert.equal(rejected.ok,false);
  result=await cast(type,type,point(type,100));const dx=result.ack.self.x-accounts[type].join.self.x;
  assert(dx>1 && dx<=6,'Distant cursor bypassed or rejected the movement range');assert(Math.abs(result.ack.self.z-accounts[type].join.self.z)<.05);
  if(type==='vein')assert.equal(result.ack.hitCount,0);
  report.cases.push(type+' moves toward empty distant point, clamped to range; invalid input does not consume skill');
 }
 report.status='PASS';fs.writeFileSync(path.join(work,'network-report.json'),JSON.stringify(report,null,2));console.log('Artifact direction network PASS: /health, Socket.IO, empty casts, chain, facing, movement range and cooldown.');
 if(process.argv.includes('--serve-unity')){
  const account=accounts.unity;
  fs.writeFileSync(path.join(work,'unity-fixture.json'),JSON.stringify({baseUrl:h.baseUrl(),token:account.token,deviceId:account.deviceId,clientInstanceId:account.clientInstanceId,characterId:account.characterId}));
  console.log('Isolated Unity artifact fixture ready.');
  const until=Date.now()+12*60*1000;while(Date.now()<until&&!fs.existsSync(path.join(work,'Stop')))await wait(400);
 }
})().catch(error=>{console.error(error);console.error(h.serverLogs().slice(-1800));process.exitCode=1;}).finally(async()=>{
 Object.values(accounts).forEach(h.closeSocket);await h.stopServer();h.cleanupSync();
 const fixture=path.join(work,'unity-fixture.json');if(fs.existsSync(fixture))fs.unlinkSync(fixture);
});
