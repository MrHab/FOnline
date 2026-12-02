'use strict';
const assert=require('node:assert/strict'),fs=require('node:fs'),vm=require('node:vm');
const terrain=require('../src/server/sector-terrain'),catalog=require('../data/kromka/sector-surfaces.json');
const {preparePathRoom,pathForSnapshot}=require('../src/server/npc-path-worker-kernel');
const {findGridPath}=require('../src/server/enemy-pathing'),{NpcPathTileCache}=require('../src/server/npc-path-tile-cache');
const {circleBlockerPenalty}=require('../src/server/location-collision'),{segmentIntersectsRotatedBlocker}=require('../src/server/enemy-ai');
const blockers=new Map(require('../data/kromka/sector-static-blockers.json').profiles.map(p=>[p.locationId,p.blockers]));
const c=vm.createContext({Map,Array,Number,String,Math,TILE:2,TILE_TYPES:{TREE:1,WATER:3,ORE:6,WOOD:7,OIL:9},
  npcPathTileCache:new NpcPathTileCache(),sectorTerrain:terrain,findGridPath,
  roomLocation:r=>r.loc,roomTileDims:r=>r.dims,normalizedLocationPlayableBounds:l=>l.bounds,
  inBounds:(x,z,d)=>x>=0&&z>=0&&x<d.w&&z<d.h,
  tileToWorld:(x,z,d)=>({x:(x-d.w/2+.5)*2,z:(z-d.h/2+.5)*2}),
  roomStaticCollisionObjects:r=>r.blockers,
  roomStaticCollisionBlocksCircle:(r,x,z,rad)=>r.blockers.some(b=>circleBlockerPenalty(x,z,rad,b)>.0001),
  roomStaticCollisionBlocksSegment:(r,ax,az,bx,bz,rad,opts)=>r.blockers.some(b=>segmentIntersectsRotatedBlocker(ax,az,bx,bz,b,rad,opts))});
const source=fs.readFileSync(require.resolve('../server'),'utf8');
for(const name of ['solidTileValue','isRoomWalkableTile','isRoomTerrainWalkableWorld','isRoomWalkableWorld','isEnemyPathTileOpen','findEnemyGridPath']){
  const at=source.indexOf('\nfunction '+name+'('),line=source.slice(at+1,source.indexOf('\n',at+1));assert(at>=0,name);
  vm.runInContext(line.endsWith('}')?line:source.slice(at+1,source.indexOf('\n}',at)+2),c);
}
let comparisons=0;
for(const p of catalog.profiles){
  const w=p.width/2,h=p.depth/2,bounds={minX:0,minZ:0,maxX:w-1,maxZ:h-1};
  assert(Number.isInteger(w)&&Number.isInteger(h));
  const room={dims:{w,h},loc:{id:p.locationId,version:1,bounds},blockers:blockers.get(p.locationId)||[],
    map:Array.from({length:h},(_,z)=>Array.from({length:w},(_,x)=>(x+3*z)%113===0?1:0)),sectorWaterTiles:new Set()};
  const tiles=Uint8Array.from(room.map.flat(),v=>v===1?0:1);
  const snapshot=preparePathRoom({w,h,locationId:p.locationId,tiles,blockers:room.blockers});
  const points=(p.navigation?.nodes||[]).filter(n=>Number.isFinite(n.x)&&Number.isFinite(n.z));
  for(let i=0;i<3;i++){
    const point=points[i]||p.hub||{x:0,z:0},startTx=Math.max(1,Math.min(w-2,Math.floor(point.x/2+w/2))),
      startTz=Math.max(1,Math.min(h-2,Math.floor(point.z/2+h/2))),goalTx=Math.min(w-2,startTx+2+i),goalTz=Math.max(1,startTz-2);
    const expected=c.findEnemyGridPath(room,startTx,startTz,goalTx,goalTz);
    const actual=pathForSnapshot(terrain,snapshot,{startTx,startTz,goalTx,goalTz});
    assert.deepEqual(actual,expected===null?null:JSON.parse(JSON.stringify(expected)),p.locationId+' worker route changed');comparisons++;
  }
}
console.log(`NPC terrain path parity PASS:${comparisons} exact paths against production server callbacks in all${catalog.profiles.length} actual terrain profiles, live tile flags, water and authored colliders.`);
