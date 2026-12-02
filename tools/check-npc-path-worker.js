'use strict';
const assert=require('node:assert/strict'),fs=require('node:fs'),os=require('node:os'),path=require('node:path'),vm=require('node:vm');
const {preparePathRoom,pathForSnapshot}=require('../src/server/npc-path-worker-kernel');
const {NpcPathPlanner}=require('../src/server/npc-path-planner');
const {findGridPath}=require('../src/server/enemy-pathing');
const {circleBlockerPenalty}=require('../src/server/location-collision');
const {segmentIntersectsRotatedBlocker}=require('../src/server/enemy-ai');
const terrain={isWaterAt:(_id,x,z)=>Math.abs(x)<2&&z>3&&z<8};
let seed=719;const random=()=>((seed=(Math.imul(seed,1664525)+1013904223)>>>0)/4294967296);
let comparisons=0;
for(const size of [20,38,80,160])for(let i=0;i<80;i++){
  const tiles=new Uint8Array(size*size).fill(1);
  for(let n=0;n<size;n++)tiles[Math.floor(random()*tiles.length)]=0;
  const blockers=[{x:1,z:1,halfX:.5,halfZ:5,rotationY:i*7,round:i%3===0}];
  const room=preparePathRoom({w:size,h:size,tiles,blockers,locationId:'fixture'}),
    request={startTx:1, startTz:1,goalTx:Math.min(size-2,10+i%5),goalTz:Math.min(size-2,7+i%9)};
  const toWorld=(x,z)=>({x:(x-size/2+.5)*2,z:(z-size/2+.5)*2});
  const expected=findGridPath({gridWidth:size,gridHeight:size,cacheOpen:true,...request,toWorld,
    isOpen:(x,z)=>{
      if(x<0||z<0||x>=size||z>=size||!tiles[z*size+x])return false;
      const p=toWorld(x,z);return !terrain.isWaterAt('fixture',p.x,p.z,.32)
        &&!blockers.some(b=>circleBlockerPenalty(p.x,p.z,.32,b)>.0001);
    },isStepOpen:(ax,az,bx,bz)=>{const a=toWorld(ax,az),b=toWorld(bx,bz);
      return !blockers.some(c=>segmentIntersectsRotatedBlocker(a.x,a.z,b.x,b.z,c,.32,{startPadding:0,endPadding:0}));}});
  assert.deepEqual(pathForSnapshot(terrain,room,request),expected);comparisons++;
}
const source=fs.readFileSync(require.resolve('../server'),'utf8');
const capture=name=>{const at=source.indexOf('\nfunction '+name+'(');assert(at>=0,name);return source.slice(at+1,source.indexOf('\n}',at)+2);};
let answer={status:'complete',path:[{tx:2,tz:1,x:2,z:1}]},blocked=false,body=false;
const c=vm.createContext({npcPathPlanner:{plan:()=>answer,recordValidation(){}},roomLocation:()=>({id:'fixture'}),
  npcPathTileCache:{tiles:()=>null},sectorTerrain:{find:()=>null},
  roomTileDims:()=>({w:20,h:20}),normalizedLocationPlayableBounds:()=>({}),roomStaticCollisionObjects:()=>[],
  isRoomWalkableTile:()=>true,isEnemyPathTileOpen:()=>!blocked,roomStaticCollisionBlocksSegment:()=>blocked,
  tileToWorld:(x,z)=>({x,z}),isEnemyBodyBlockedAt:(_r,_e,x,z)=>typeof body==='function'?body(x,z):body,roomPlayerCollisionMoveAllowed:()=>true});
vm.runInContext(capture('serverPlanNpcPath'),c);
const query=recover=>c.serverPlanNpcPath({map:[]},{id:'npc'},1,1,2,1,recover);
assert.equal(query(null).status,'complete');blocked=true;assert.equal(query(null).status,'fallback');blocked=false;
body=true;assert.equal(query({}).status,'fallback');body=false;
answer={status:'complete',path:null};assert.equal(query(null).status,'fallback');
answer={status:'complete',path:[{tx:2,tz:1,x:999,z:1}]};assert.equal(query(null).status,'fallback');
answer={status:'complete',path:[{tx:2,tz:2,x:2,z:2}]};body=(x,z)=>x===2&&z===1;
assert.equal(c.serverPlanNpcPath({map:[]},{id:'npc'},1,1,2,2,{}).status,'fallback','Recovery path cut a diagonal through a live body');
body=false;assert.equal(query(null).status,'fallback','Wrong goal endpoint was accepted');

(async()=>{
  const root=fs.mkdtempSync(path.join(os.tmpdir(),'roa-path-worker-'));
  const moduleFile=path.join(root,'terrain.cjs');fs.writeFileSync(moduleFile,'module.exports={isWaterAt:()=>false};');
  const planner=new NpcPathPlanner({terrainModule:moduleFile});
  try{
    const room={},actor={id:'npc'},descriptor={map:[],blockers:[],location:'fixture',version:1,environment:1,bounds:{},w:20,h:20};
    const snapshot=()=>({w:20,h:20,locationId:'fixture',tiles:new Uint8Array(400).fill(1),blockers:[]});
    const a={startTx:1,startTz:1,goalTx:12,goalTz:10},b={...a,goalTx:8};
    assert.equal(planner.plan(actor,room,descriptor,a,snapshot).status,'fallback');
    const wait=async ready=>{const deadline=Date.now()+5000;while(!ready()){assert(Date.now()<deadline,'Worker did not complete');await new Promise(r=>setTimeout(r,5));}};
    await wait(()=>planner.stats.ready);
    assert.equal(planner.plan(actor,room,descriptor,a,snapshot).status,'pending');
    assert.equal(planner.plan(actor,room,descriptor,b,snapshot).status,'pending');
    let result;await wait(()=>{result=planner.plan(actor,room,descriptor,b,snapshot);return result.status==='complete';});
    assert.equal(result.path.at(-1).tx,8,'Previous target result was accepted');
    descriptor.blockers=[];assert.equal(planner.plan(actor,room,descriptor,a,snapshot).status,'pending');
    planner.invalidate(actor);assert.equal(planner.plan(actor,room,descriptor,b,snapshot).status,'pending');
    await wait(()=>{result=planner.plan(actor,room,descriptor,b,snapshot);return result.status==='complete';});
    assert(planner.stats.stale>0);assert(planner.stats.completed>0);
    await planner.worker.terminate();await wait(()=>planner.closed);
    assert.equal(planner.plan(actor,room,descriptor,a,snapshot).status,'fallback','Crashed worker disabled authoritative fallback');
  }finally{planner.close();const resolved=path.resolve(root);assert(resolved.startsWith(path.resolve(os.tmpdir())+path.sep)&&path.basename(root).startsWith('roa-path-worker-'));fs.rmSync(root,{recursive:true,force:true});}
  console.log(`NPC path worker PASS:${comparisons} exact A* comparisons, actual background thread, target/geometry/invalidation rejection, current terrain/body/segment validation and worker-exit fallback.`);
})().catch(e=>{console.error(e);process.exitCode=1;});
