'use strict';

const assert=require('node:assert/strict');
const fs=require('node:fs');
const crypto=require('node:crypto');
const terrain=require('../src/server/sector-terrain');
const mesh=require('../src/server/sector-mesh-patches');
const geometry=require('../src/server/sector-surface');
const lattice=require('../src/server/sector-ground-lattice');
const catalog=require('../data/kromka/sector-surfaces.json');
const location=require('../data/locations/secondHaven.json');
const fingerprint=()=>crypto.createHash('sha256').update(fs.readFileSync('data/kromka/sector-surfaces.json')).digest('hex');
const before=fingerprint(),profile=terrain.find(location.id);
assert.equal(profile.zoneId,'z_14_03');
assert.equal(lattice.active(profile),false,'This regression must exercise the actual uncached regular ground.');

// Measured seam next to the arrival search: regular cell (34,101) borders
// an 8-way refined cell. Its seven shared vertices are on the unshifted
// outdoor plane. The retired 0.05 * gain / 160 offset creates a 25 mm crack.
const patch=mesh.patchCell(profile,35,101);
assert(patch,'The real refined bank cell must exist.');
const a={x:-36.25,z:46.25},b={x:-36.25,z:47.5};
const ha=geometry.outdoorGroundHeight(profile,catalog.relief,a.x,a.z);
const hb=geometry.outdoorGroundHeight(profile,catalog.relief,b.x,b.z);
const edge=patch.vertices.filter(q=>Math.abs(q.x-a.x)<1e-8&&q.z>a.z&&q.z<b.z);
assert.equal(edge.length,7);
for(const q of edge){
 const t=(q.z-a.z)/(b.z-a.z),expected=ha+(hb-ha)*t;
 assert(Math.abs(q.h-expected)<.000005,'Serialized refined edge must match the real native datum.');
 assert(Math.abs(q.h-(expected-.05*profile.gain/160))>.0249,
  'The old rendering offset must reproduce the measured 25 mm discrepancy.');
}
for(const [ax,az,bx,bz] of [
 [-36.7,46.875,-36.1,46.875],[-36.1,46.875,-36.7,46.875],
 [location.spawn.x,location.spawn.z,location.spawn.x+.5,location.spawn.z],
 [location.spawn.x,location.spawn.z,location.spawn.x,location.spawn.z+.5],
 [location.entryFromWorld.x,location.entryFromWorld.z,location.entryFromWorld.x-.5,location.entryFromWorld.z]
]){
 let blocked;
 assert.doesNotThrow(()=>{blocked=terrain.steepUphill(location.id,ax,az,bx,bz);},
  'Actual arrival and bank-edge support must not throw a manufactured shoreline seam.');
 assert.equal(typeof blocked,'boolean');
}

// A genuine authored discontinuity must still be rejected. Mutate only this
// process-local test vertex, restore it, and never rewrite protected terrain.
const vertex=edge.find(q=>q.z===46.875),height=vertex.h;
try{
 vertex.h=height+.01;
 assert.throws(()=>terrain.steepUphill(location.id,-36.7,46.875,-36.1,46.875),
  /Nonplanar shoreline patch seam/,'A real 10 mm mismatch must not be caught or flattened.');
}finally{vertex.h=height;}
assert.doesNotThrow(()=>terrain.steepUphill(location.id,-36.7,46.875,-36.1,46.875));
assert.equal(fingerprint(),before,'The protected terrain catalog must remain byte-identical.');
console.log('PASS secondHaven arrival: actual 7-vertex refined seam uses the shared native datum, spawn queries work in both directions, a genuine 10mm discontinuity still fails, protected terrain unchanged.');
