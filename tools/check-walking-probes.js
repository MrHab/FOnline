'use strict';
const assert=require('node:assert/strict'),fs=require('node:fs'),vm=require('node:vm');
const source=fs.readFileSync(require.resolve('../server'),'utf8');
function code(name){const start=source.indexOf('function '+name+'('),end=source.indexOf('\n}',start);assert(start>=0&&end>start);return source.slice(start,end+2);}
let current;
const c=vm.createContext({TILE:2,TILE_TYPES:{WATER:3,TREE:2},
  roomLocation:()=>current.location,roomTileDims:()=>current.dims,
  normalizedLocationPlayableBounds:()=>current.bounds,
  inBounds:(x,z,d)=>x>=0&&z>=0&&x<d.w&&z<d.h,
  sectorTerrain:{find:()=>current.projected?{locationId:'zone'}:null,isWaterAt:(id,x,z,r)=>x*x+z*z<(2+r)*(2+r)}});
vm.runInContext(code('isRoomTerrainWalkableTile')+'\n'+code('isRoomTerrainWalkableWorld'),c);
let seed=4,n=0;const rand=()=>{seed=(Math.imul(seed,1664525)+1013904223)>>>0;return seed/4294967296;};
for(let roomIndex=0;roomIndex<50;roomIndex++){
  const w=8+Math.floor(rand()*32),h=8+Math.floor(rand()*32);
  current={location:{id:roomIndex%2?'settlement':'zone'},dims:{w,h},
    bounds:{minX:1,minZ:1,maxX:w-2,maxZ:h-2},projected:roomIndex%3===0};
  const room={map:Array.from({length:h},()=>Array.from({length:w},()=>Math.floor(rand()*5))),sectorWaterTiles:new Set()};
  for(let i=0;i<w*h;i++)if(rand()<.3)room.sectorWaterTiles.add(i);
  for(let i=0;i<1000;i++){
    const x=(rand()-.5)*(w+4)*2,z=(rand()-.5)*(h+4)*2,r=[0,.35,.48,2,5,-.2][i%6];
    const wet=current.projected&&x*x+z*z<(2+r)*(2+r);
    const expected=!wet&&[[x-r,z-r],[x+r,z-r],[x-r,z+r],[x+r,z+r],[x,z]]
      .every(([a,b])=>c.isRoomTerrainWalkableTile(room,Math.floor(a/2+w/2),Math.floor(b/2+h/2),current.projected));
    assert.equal(c.isRoomTerrainWalkableWorld(room,x,z,r),expected);n++;
  }
}
console.log(`Walking probes OK: ${n} exact five-probe decisions, shared tiles, cities, borders, water masks and varying capsule radii.`);
