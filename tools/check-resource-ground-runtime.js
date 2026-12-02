'use strict';
// Real isolated server and Socket.IO joins; never touches the user's saves.
const fs=require('node:fs'),path=require('node:path'),assert=require('node:assert/strict');
const H=require('./check-combat-runtime'),{createResourceGroundPolicy}=require('../src/server/resource-ground-placement');
const terrain=require('../src/server/sector-terrain');
const work=process.env.ROA_RESOURCE_GROUND_WORK||'D:/FOnline-work-runtime/resource-ground-oct25';
const ids=['caravanCamp','secondHaven','settlement','scrapTown','relayStation','sluiceCity','z_10_13'];
async function run(){const accounts=[];try{
 await H.startServer();
 for(let i=0;i<ids.length;i++){const a=await H.registerAccount('soil'+i,Date.now().toString(36));await H.connectAndJoin(a);H.closeSocket(a);accounts.push(a);}
 await H.stopServer();
 const users=JSON.parse(fs.readFileSync(path.join(H.DATA_DIR,'users.json'))),file=path.join(H.DATA_DIR,'saves.json'),saves=JSON.parse(fs.readFileSync(file));
 for(let i=0;i<accounts.length;i++){
  const id=ids[i],d=JSON.parse(fs.readFileSync(path.join(__dirname,'..',id.startsWith('z_')?'data/zones/authored':'data/locations',id+'.json')));
  const s=saves.characters[users.users[accounts[i].login].id][accounts[i].characterId].state,p=terrain.find(id),spawn=d.spawn||{};
  s.currentLocationId=id;s.serverLocationContext={locationId:id};s.player.x=spawn.x??((spawn.tx??(p.width/4))+.5)*2-p.width/2;s.player.z=spawn.z??((spawn.tz??(p.depth/4))+.5)*2-p.depth/2;
 }
 fs.writeFileSync(file,JSON.stringify(saves));await H.startServer();assert.equal((await H.request('/health')).statusCode,200);const rows=[],blocked=[];
 for(let i=0;i<accounts.length;i++){
  const a=accounts[i],id=ids[i];let join;try{({join}=await H.connectAndJoin(a));}catch(e){blocked.push({locationId:id,error:e.message,server:H.serverLogs().slice(-1200)});continue;}assert.equal(join.worldState.locationId,id,JSON.stringify(Object.keys(join.worldState)));
  const d=JSON.parse(fs.readFileSync(path.join(__dirname,'..',id.startsWith('z_')?'data/zones/authored':'data/locations',id+'.json'))),p=terrain.find(id);
  const policy=createResourceGroundPolicy({profile:p,definition:d,isWaterAt:(x,z,r)=>terrain.isWaterAt(id,x,z,r)}),authored=new Map((d.objects||[]).filter(o=>o.resourceType).map(o=>[o.id,o]));
  let procedural=0;const resources=join.worldState.resources;assert(Array.isArray(resources)&&resources.length>0,'No resources '+id);
  for(const r of resources){if(r.carcass)continue;const o=authored.get(r.id);let x,z;if(o){({x,z}=o.position);}else{x=(r.tx+.5)*2-p.width/2;z=(r.tz+.5)*2-p.depth/2;procedural++;}
   assert.equal(policy.reason(x,z,o?.footprint?Math.max(o.footprint.x||0,o.footprint.z||0)*.5:1.4,{objectId:o?.id}),null,`${id}/${r.id} at ${x},${z}`);
  }
  rows.push({locationId:id,resources:resources.length,procedural});H.closeSocket(a);
 }
 fs.writeFileSync(work+'/runtime.json',JSON.stringify({health:true,socketIo:rows.length>0,isolatedSaves:true,rows,blocked},null,2));console.log(JSON.stringify({rows,blocked}));assert.equal(blocked.length,0,'Room joins blocked; see runtime.json');
 }finally{for(const a of accounts)H.closeSocket(a);await H.stopServer();H.cleanupSync();}}
run().catch(e=>{console.error(e.stack);console.error(H.serverLogs().slice(-6500));process.exitCode=1;});
