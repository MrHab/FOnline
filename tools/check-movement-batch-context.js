'use strict';
const assert=require('node:assert/strict'),fs=require('node:fs'),vm=require('node:vm');
const {MovementBatchContext}=require('../src/server/movement-batch-context');
const batch=new MovementBatchContext(),loc={id:'zone',version:1,seed:2,objects:[],playableBounds:{minX:0,minZ:0,width:40,height:40}};
const room={locationId:'zone',tileDims:{w:40,h:40},map:Array.from({length:40},()=>Array(40).fill(0)),
  sectorWaterTiles:new Set(),environmentVersion:'v1',staticCollisionKey:'key',staticCollisionObjects:[]};
let boundsReads=0;
const context=vm.createContext({movementBatchContext:batch,LOCATIONS:{zone:loc,settlement:loc},
  normalizeLocationId:id=>id,roomLocation:r=>r.pvpModeOverride?{...loc,pvpMode:r.pvpModeOverride}:loc,
  roomTileDims:r=>r.tileDims,normalizedLocationPlayableBounds:l=>{boundsReads++;return {minX:l.playableBounds.minX,
    minZ:l.playableBounds.minZ,maxX:l.playableBounds.width-1,maxZ:l.playableBounds.height-1};},
  roomStaticCollisionObjects:r=>r.staticCollisionObjects,sectorTerrain:{find:()=>null},String,Math,TILE:2,
  TILE_TYPES:{WATER:3,TREE:7}});
const source=fs.readFileSync(require.resolve('../server'),'utf8');
for(const name of ['prepareMovementRoom','isRoomTerrainWalkableWorld']){
  const at=source.indexOf('\nfunction '+name+'(');assert(at>=0,name);
  vm.runInContext(source.slice(at+1,source.indexOf('\n}',at)+2),context);
}
const cases=Array.from({length:800},(_,i)=>({x:(i%40-20)*2+.1,z:(Math.floor(i/40)-10)*2+.2,radius:i%3*.25}));
room.map[20][20]=3;
const expected=cases.map(p=>context.isRoomTerrainWalkableWorld(room,p.x,p.z,p.radius));
batch.begin();context.prepareMovementRoom(room);boundsReads=0;
assert.deepEqual(cases.map(p=>context.isRoomTerrainWalkableWorld(room,p.x,p.z,p.radius)),expected);
assert.equal(boundsReads,0,'Batch re-read normalized bounds for each movement');
for(const mutate of [()=>loc.version++,()=>loc.objects=[],()=>loc.objects.push({}),()=>loc.seed++,
  ()=>room.environmentVersion='v2',()=>room.map=room.map.map(r=>[...r]),()=>room.staticCollisionKey='new',
  ()=>room.staticCollisionObjects=[],()=>loc.playableBounds.width--,()=>loc.playableBounds.minX++,
  ()=>room.tileDims={w:40,h:40},()=>room.pvpModeOverride='pve']){
  const old=room.movementContext.read();mutate();assert.notStrictEqual(room.movementContext.read(),old);
}
// A cloned PvP view must still notice scalar edits to the underlying document.
let old=room.movementContext.read();loc.version++;assert.notStrictEqual(room.movementContext.read(),old);
room.map[10][10]=3;assert.equal(context.isRoomTerrainWalkableWorld(room,-19,-19,.1),false,'Live tile edits were cached');
batch.end();assert.equal(room.movementContext,undefined);
assert.equal(batch.entries,null);assert(batch.metrics().reused>=800);
console.log('Movement batch PASS:800 decisions match independent per-query preparation, shared bounds, live tiles, map/environment/definition/blocker/dimension invalidation, PvP views and end-of-slice cleanup.');
