'use strict';
const assert = require('node:assert/strict');
const g = require('../src/server/sector-surface');
const catalog = require('../data/kromka/sector-surfaces.json');
// The preceding narrow phase remains the oracle. Compare decisions, including
// shoreline/radius and deck contact; a broad phase may reject only dry queries.
function reference(p, x, z, radius) {
  if (g.bridgeAt(p, x, z, radius)) return false;
  if (!p.waterIndices?.length && !p.waterEdges?.length) return false;
  const wet = (px,pz) => {
    const w=g.waterAt(p,px,pz);
    return (w.inside || w.distance<=.00001) && g.groundHeight(p,catalog.relief,px,pz,false,w)<w.height+.02*p.gain/160;
  };
  if(wet(x,z))return true;
  for(let i=0;i<8&&radius>0;i++)if(wet(x+radius*Math.cos(i*Math.PI/4),z+radius*Math.sin(i*Math.PI/4)))return true;
  return false;
}
let checked=0, seed=41;
const rand=()=>{seed=(Math.imul(seed,1664525)+1013904223)>>>0;return seed/4294967296;};
function check(p,x,z,r){assert.equal(g.isWaterAt(p,x,z,r,catalog.relief),reference(p,x,z,r),JSON.stringify({id:p.locationId,x,z,r}));checked++;}
for(const p of catalog.profiles){
  for(let i=0;i<80;i++)check(p,(rand()-.5)*p.width,(rand()-.5)*p.depth,[0,.48,2,33][i%4]);
  for(const e of (p.waterEdges||[]).filter((_,i)=>i%Math.max(1,Math.floor((p.waterEdges||[]).length/12))===0))
    for(const t of [0,.5,1])for(const d of [-.48001,-.48,0,.48,.48001])check(p,e.a.x+(e.b.x-e.a.x)*t+d,e.a.z+(e.b.z-e.a.z)*t,.48);
  for(const b of (p.bridges||[]))for(const point of [b.points?.[0],b.points?.at(-1)].filter(Boolean))check(p,point.x,point.z,.48);
}
console.log(`Water footprint OK: ${checked} exact decisions across ${catalog.profiles.length} locations, shores, bridge contacts, capsule radii and large-radius fallback.`);
