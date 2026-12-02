'use strict';
const fs = require('node:fs'), assert = require('node:assert/strict');
const { apply, digest } = require('./lib/river133-crossing-plan');
const lattice = require('../src/server/sector-ground-lattice'), surface = require('../src/server/sector-surface');
const catalog = require('../data/kromka/sector-surfaces.json'), plan = require('../data/kromka/river133-crossing.json');
const p = catalog.profiles.find(p => p.zoneId === plan.zoneId);
assert.equal(fs.readFileSync('data/kromka/sector-surfaces.json', 'utf8'), fs.readFileSync('unity-client/Assets/Resources/RealmOfAshes/SectorSurfaces.json', 'utf8'));
assert.equal(apply(structuredClone(catalog), plan), false, 'Published plan must be repeatable');
assert.equal(p.bridges.length, 1);
const bridge = p.bridges[0], ends = [bridge.a, bridge.b], length = Math.hypot(ends[1].x - ends[0].x, ends[1].z - ends[0].z);
for (const point of bridge.points || ends)
  assert(surface.segmentDistance(point.x, point.z, ...ends).distance < .0001, 'Bridge bends away from its straight centre line');
assert(length > 80 && length < 110);
for (const relocation of plan.relocations) {
  assert(!surface.isWaterAt(p, relocation.x, relocation.z, relocation.id === 's47_p1' ? 4 : 2, catalog.relief), 'Resource still in river: ' + relocation.id);
  const approach=p.interactionApproaches.find(a=>a.id===relocation.id); assert(approach);
  assert.equal(approach.target.x,relocation.x);assert.equal(approach.target.z,relocation.z);
  assert(Math.hypot(approach.x-relocation.x,approach.z-relocation.z)<=approach.radius);
}
const definition=require('../data/zones/authored/z_10_09.json');
const nav=definition.zone.nav,byId=new Map(nav.nodes.map(n=>[n.id,n]));
for(const [a,b] of nav.links) {
  const start=byId.get(a),end=byId.get(b);assert(start&&end);
  const steps=Math.ceil(Math.hypot(end.x-start.x,end.z-start.z));
  for(let i=0;i<=steps;i++) {
    const t=steps?i/steps:0;
    assert(!surface.isWaterAt(p,start.x+(end.x-start.x)*t,start.z+(end.z-start.z)*t,.48,catalog.relief),'Authored NPC route crosses water: '+a+' -> '+b);
  }
}
for(const gate of ['north','south','east','west']) {
  const {zoneRoadRoute}=require('../src/server/zone-road-route');
  assert(zoneRoadRoute(nav,byId.get('hub'),'gate_'+gate).length>1,'Server traveller cannot reach '+gate);
}
lattice.assertCatalog(catalog, { expectedZones: catalog.groundLatticeZones });
// Follow water on the actual native Float32 terrain, including beneath the
// bridge. Road masks are deliberately irrelevant to this continuity test.
const vertices = lattice.decode(p).map(v => [v.x, v.h, v.z]);
const n = p.groundLattice.segments, indices = [];
for (let z = 0; z < n; z++) for (let x = 0; x < n; x++) {
  const i = z * (n + 1) + x;
  indices.push(i, i + n + 1, i + 1, i + 1, i + n + 1, i + n + 2);
}
const native = require('./lib/saved-road-ground').sampler({ vertices, indices });
if(fs.existsSync('D:/FOnline-work-runtime/river133/native-after.json')) {
  const saved=JSON.parse(fs.readFileSync('D:/FOnline-work-runtime/river133/native-after.json'));
  assert.equal(saved.vertices.length,vertices.length);
  saved.vertices.forEach((v,i)=>v.forEach((c,j)=>assert.equal(Math.fround(c),vertices[i][j],'Saved Unity ground differs from the authoritative lattice')));
}
const wet = new Set(), step = 2, minX = -120, maxX = 60, minZ = -150, maxZ = 20;
for (let x = minX; x <= maxX; x += step) for (let z = minZ; z <= maxZ; z += step) {
  const water = surface.waterAt(p, x, z), h = native.height(x, z);
  if (water && (water.inside || water.distance < .001) && Number.isFinite(h) && h < water.height - .05) wet.add(x + ',' + z);
}
const groups = [];
while (wet.size) {
  const seed = wet.values().next().value, queue = [seed]; wet.delete(seed);
  for (let i = 0; i < queue.length; i++) {
    const [x, z] = queue[i].split(',').map(Number);
    for (const [dx, dz] of [[step, 0], [-step, 0], [0, step], [0, -step]]) {
      const key = (x + dx) + ',' + (z + dz); if (wet.delete(key)) queue.push(key);
    }
  }
  groups.push(queue.map(key => key.split(',').map(Number)));
}
assert(groups.some(g => g.some(([x,z]) => z > -30 && x < -60) && g.some(([x,z]) => z < -130 && x > -30)), 'North and south river reaches remain disconnected on the saved native ground');
console.log(JSON.stringify({ status: 'PASS', sector: p.zoneId, straightBridges: 1, bridgeLength: length,
  resourcesOnDryLand: plan.relocations.length, nativeRiverConnected: true, planSHA256: digest(plan) }));
