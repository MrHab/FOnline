'use strict';
const assert=require('node:assert/strict');
const {RoomGeometryCache}=require('../src/server/room-geometry-cache');
const cache=new RoomGeometryCache();
let computations=0;
const compute=loc=>{computations++;return {minX:loc.playableBounds.minX,minZ:loc.playableBounds.minZ,
  width:loc.playableBounds.width||loc.localWidthTiles,maxX:10,maxZ:20};};
const loc={id:'zone',version:1,playableBounds:{minX:1,minZ:2,width:30,height:40},
  transitions:[{type:'zoneGate',to:'east',direction:'east'}]},room={},dims={w:160,h:160};
const first=cache.playable(loc,dims,compute);
for(let i=0;i<100;i++)assert.strictEqual(cache.playable(loc,dims,compute),first);
assert.equal(computations,1);
for(const field of ['minX','minZ','width','height']) {
  const old=cache.playable(loc,dims,compute);loc.playableBounds[field]++;
  assert.notStrictEqual(cache.playable(loc,dims,compute),old,field+' edit reused old bounds');
}
let old=cache.playable(loc,dims,compute);dims.w++;
assert.notStrictEqual(cache.playable(loc,dims,compute),old,'Changed dimensions reused old bounds');
loc.playableBounds.width=0;loc.localWidthTiles=25;
old=cache.playable(loc,dims,compute);loc.localWidthTiles++;
assert.notStrictEqual(cache.playable(loc,dims,compute),old,'Fallback size edit reused old bounds');
let edgeComputations=0;
const edges=loc=>{edgeComputations++;return new Set(loc.transitions.filter(t=>t.type==='zoneGate'&&t.to!=='city').map(t=>t.direction));};
const bounds={minX:0,maxX:159,minZ:0,maxZ:159};
const query=(radius=.48)=>cache.closed(room,loc,bounds,dims,radius,2,2,edges);
const closed=query();assert.strictEqual(query(),closed);assert.equal(edgeComputations,1);
assert.equal(closed.maxX,(160-dims.w/2)*2-.48-.001);
assert.equal(closed.minX,(2-dims.w/2)*2+.48);
const hull=query(0);assert.strictEqual(query(0),hull);assert.notStrictEqual(hull,closed);
for(const [field,value]of [['to','city'],['type','portal'],['direction','west']]) {
  const old=query();loc.transitions[0][field]=value;assert.notStrictEqual(query(),old,'Transition '+field+' edit reused old geometry');
}
for(let i=0;i<100;i++)query(i/1000);
assert(cache.closedRows.get(room).radii.size<=4,'Variable capsule radii grew an unbounded cache');
const oldClosed=query();loc.version++;assert.notStrictEqual(query(),oldClosed);
loc.transitions.length=3;
const sparse=query();assert.strictEqual(query(),sparse,'Sparse transition arrays changed the prior filter semantics');
const source={id:'test',version:1,seed:2,objects:[{}]},world={placementRevision:1};room.environmentVersion=3;
const warm=()=>{
  const key=cache.staticKey(room,source,world),row=cache.staticRows.get(room);
  for(let i=0;i<100;i++) {
    assert.equal(cache.staticKey(room,source,world),key);
    assert.strictEqual(cache.staticRows.get(room),row,'Unchanged metadata rebuilt the static key');
  }
  return key;
};
warm();
for(const mutate of [()=>source.version++,()=>source.seed++,()=>source.objects.push({}),
  ()=>room.environmentVersion++,()=>world.placementRevision++,()=>source.id='other']) {
  const old=warm();mutate();assert.notEqual(warm(),old);
}
assert.notEqual(cache.staticKey(room,source,null),warm(),'Ecology activation did not invalidate blockers');
assert.equal(cache.staticKey(null,null,null),cache.staticKey({}, {}, null));
room.environmentVersion='unique-world-site-layouts-v780';
warm();
for(const field of ['version','seed']) {
  const keys=new Set();
  for(const value of ['release-a','release-b','v:1',Infinity,-Infinity,1,2]) {
    source[field]=value;keys.add(warm());
  }
  assert.equal(keys.size,7,field+' revisions collapsed into the same key');
}
const environmentKeys=new Set();
for(const value of ['unique-world-site-layouts-v780','unique-world-site-layouts-v781','revision:with:colons',Infinity,-Infinity]) {
  room.environmentVersion=value;environmentKeys.add(warm());
}
assert.equal(environmentKeys.size,5,'Textual environment versions collided');
// Colons in adjacent revision fields must not alias a different tuple.
room.environmentVersion='v:a';world.placementRevision='b';const colonKey=warm();
room.environmentVersion='v';world.placementRevision='a:b';assert.notEqual(warm(),colonKey);
for(const value of [undefined,null,0,NaN,'']) { room.environmentVersion=value;warm(); }

// Exercise the production caller: a live environment revision must rebuild its
// actual blocker list and spatial index even when the object count is unchanged.
const fs=require('node:fs'),vm=require('node:vm');
const server=fs.readFileSync(require.resolve('../server'),'utf8');
const authored={id:'zone',version:1,seed:1,objects:[{id:'wall-a',x:1}]};
let builds=0;
const context=vm.createContext({roomGeometryCache:new RoomGeometryCache(),dangerEcologyState:null,
  roomLocation:()=>authored,sectorStaticBlockers:{get:()=>[]},worldPerimeterWall:{blockers:()=>[]},
  roomStaticCollisionBlockersFromTrader:()=>[],locationObjectResourceType:()=>null,
  roomStaticCollisionBlockersFromObject:object=>[{id:object.id,x:object.x}],Map,Array,
  rebuildRoomStaticCollisionSpatialIndex:(r,b)=>{builds++;r.staticCollisionSpatialSource=b;}});
for(const name of ['roomStaticCollisionCacheKey','roomStaticCollisionObjects']) {
  const at=server.indexOf('\nfunction '+name+'(');
  assert(at>=0,name);vm.runInContext(server.slice(at+1,server.indexOf('\n}',at)+2),context);
}
const live={environmentVersion:'unique-world-site-layouts-v780'};
const initial=context.roomStaticCollisionObjects(live);
assert.equal(initial[0].x,1);
for(let i=0;i<100;i++)assert.strictEqual(context.roomStaticCollisionObjects(live),initial);
assert.equal(builds,1);
authored.objects[0]={id:'wall-b',x:9};live.environmentVersion='unique-world-site-layouts-v781';
const updated=context.roomStaticCollisionObjects(live);
assert.notStrictEqual(updated,initial);assert.equal(updated[0].x,9);assert.equal(builds,2);
assert.strictEqual(context.roomStaticCollisionObjects(live),updated);assert.equal(builds,2);
live.staticCollisionKey='';authored.objects[0].x=12;
assert.equal(context.roomStaticCollisionObjects(live)[0].x,12,'Explicit invalidation did not rebuild blockers');
assert.equal(builds,3);
console.log('Room geometry cache PASS: bounds/transitions, bounded radii, stable warm rows, numeric/textual revisions, tuple separation, null inputs and production blocker/index invalidation.');
