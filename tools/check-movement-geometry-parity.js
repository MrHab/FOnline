'use strict';
const assert=require('node:assert/strict'),fs=require('node:fs'),vm=require('node:vm');
const terrain=require('../src/server/sector-terrain');
terrain.prepareSavedGroundSupport();
const {circleBlockerPenalty}=require('../src/server/location-collision');
const {roomGeometry,geometryMask}=require('../src/server/movement-geometry-kernel');
const source=fs.readFileSync(require.resolve('../server'),'utf8');
function fn(name){const at=source.indexOf('\nfunction '+name+'(');assert(at>=0,name);return source.slice(at+1,source.indexOf('\n}',at)+2);}
const rooms=new Map();let hits=0;
const context=vm.createContext({Map,Set,Math,Number,Object,Array,
 rooms,PLAYER_SPEED:4,PLAYER_COLLISION_RADIUS:.48,TILE:2,
 TILE_TYPES:{GRASS:0,TREE:1,WATER:3,ORE:6,WOOD:7,OIL:9},
 clamp:(v,a,b)=>Math.max(a,Math.min(b,v)),isArtifactStunned:()=>false,
 serverArtifactEffects:()=>({speedPct:0}),playerWorldExtent:()=>10000,
 serverClosedLocationMovementBounds:(_p,r)=>r.bounds,
 serverPointInsideClosedLocationBounds:(x,z,b)=>x>=b.minX&&x<=b.maxX&&z>=b.minZ&&z<=b.maxZ,
 roomLocation:r=>r.loc,roomTileDims:r=>r.dims,normalizedLocationPlayableBounds:l=>l.bounds,
 roomStaticCollisionObjects:r=>r.blockers,roomStaticCollisionCandidates:r=>r.blockers,
 circleRotatedBlockerPenalty:circleBlockerPenalty,
 roomEnemyCollisionMoveAllowed:(r,ax,az,bx,bz)=>!r.dynamicBody||!(bx>ax&&bz>az),
 sectorTerrain:terrain,io:{},vehicleHullCircles:()=>[],serverVehicleHullPenalty:()=>0
});
for(const name of ['isRoomTerrainWalkableWorld','roomStaticCollisionPenaltyAt','roomStaticCollisionMoveAllowed','serverApplyMovementProposal'])
 vm.runInContext(fn(name),context);
const plain=v=>JSON.parse(JSON.stringify(v));
let comparisons=0;
for(const profile of require('../data/kromka/sector-surfaces.json').profiles){
 const w=profile.width/2,h=profile.depth/2;
 const room={dims:{w,h},loc:{id:profile.locationId,bounds:{minX:0,minZ:0,maxX:w-1,maxZ:h-1}},
  map:Array.from({length:h},()=>Array(w).fill(0)),sectorWaterTiles:new Set(),
  bounds:{minX:-profile.width/2+.48,maxX:profile.width/2-.481,minZ:-profile.depth/2+.48,maxZ:profile.depth/2-.481}};
 rooms.set('fixture',room);
 for(let i=0;i<12;i++){
  const x=((i*37+11)%Math.max(10,w)-w/2)*2+.5,z=((i*53+29)%Math.max(10,h)-h/2)*2+.5;
  room.blockers=i%3?[{x:x+.55,z:z+.15,halfX:1,halfZ:.3,rotationY:i*.3}]:[];
  room.dynamicBody=i%4===0;
  const geometry=roomGeometry(profile.locationId,room.blockers);
  const original={id:'p',roomId:'fixture',x,z,angle:.2,lastMovementProposalAt:1000};
  const request={x:x+(i%2?.25:1.5),z:z+.2,angle:.3};
  if(i===11)original.mountedVehicle={speed:8,hull:{length:3}};
  const a=plain(original);
  context.io={};const expected=context.serverApplyMovementProposal(a,request,1050);
  for(const partial of [false,true]){
  const b=plain(original);
  context.io={movementGeometry:{lookup:(_id,r,blockers,ax,az,bx,bz,radius)=>{
    assert.equal(r,room);assert.equal(blockers,room.blockers);hits++;
    return geometryMask(terrain,geometry,ax,az,bx,bz,radius,partial);
  }}};
  const actual=context.serverApplyMovementProposal(b,request,1050);
  assert.deepEqual(plain({player:b,result:actual}),plain({player:a,result:expected}),profile.locationId+'/'+i);
  comparisons++;
  }
 }
}
assert.equal(comparisons,197*12*2);assert.equal(hits,197*11*2,'Vehicle used pedestrian geometry cache');
const ordinary={id:'p',roomId:'fixture',x:0,z:0,angle:0,lastMovementProposalAt:1000},request={x:.2,z:.1,angle:.1};
context.io={};const before=plain(ordinary),expected=context.serverApplyMovementProposal(before,request,1050);
context.io={movementGeometry:{closed:true,lookup:()=>{throw Error('Failed geometry worker was queried');}}};
const after=plain(ordinary),actual=context.serverApplyMovementProposal(after,request,1050);
assert.deepEqual(plain({player:after,result:actual}),plain({player:before,result:expected}));
console.log(`Movement geometry parity PASS: ${comparisons} production proposal comparisons over 197 sectors, authoritative map/bounds/live body checks, blocked sliding, uphill/water and vehicle fallback.`);
