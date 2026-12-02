'use strict';
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const { apply, plan } = require('../src/server/stvor-warehouse-parking');
const terrain = require('../src/server/sector-terrain');
terrain.prepareSavedGroundSupport();
const { createLocationCollision, circleBlockerPenalty } = require('../src/server/location-collision');
const { readMarkerColliders } = require('./kromka-scene-markers');
const { walkCollisionParts } = require('./kromka-walk-collision');
const city = require('../data/locations/sluiceCity.json');
assert.deepEqual(plan, JSON.parse(fs.readFileSync(path.join(__dirname, '../unity-client/Assets/Resources/RealmOfAshes/StvorWarehouseParking.json'))));
for (const id of ['settlement', 'caravanCamp', 'scrapTown', 'relayStation', 'secondHaven'])
  for (let x = 0; x <= 60; x += 2) assert.equal(apply(id, x, 31.8, 123.456), 123.456);
for (const [x,z] of [[16.49,31.8],[33.51,31.8],[25,29.09],[25,34.51],[38,45],[50,20]])
  assert.equal(apply('sluiceCity',x,z,9.5),9.5);
// Independent surveyed road and warehouse levels, and continuous shoulder joins.
assert(Math.abs(apply('sluiceCity',18,31.8,20)-.4076269)<1e-7);
assert(Math.abs(apply('sluiceCity',26.5,31.8,20)-1.04704495)<1e-7);
assert(Math.abs(apply('sluiceCity',32.5,31.8,20)-1.686463)<1e-7);
for (const x of [18,25,32,33]) for (const z of [29.1,29.6,34,34.5])
  assert(Math.abs(apply('sluiceCity',x,z-.000001,2)-apply('sluiceCity',x,z+.000001,2))<.00002);

const moved = new Set(['stvor_infra_lamp_4','stvor_infra_lamp_9']);
const owns = id => id.startsWith('stvor_warehouse_park_') || id.startsWith('stvor_dress_unload_') || moved.has(id);
const colliders = readMarkerColliders(path.join(__dirname,'../unity-client/Assets/Scenes/Kromka/Locations/sluiceCity.unity'));
const close = (a,b) => Math.abs((a||0)-(b||0))<=.0015;
const same = (a,b) => close(a.center.x,b.center.x)&&close(a.center.z,b.center.z)&&close(a.rotationY,b.rotationY)
  && (a.radius!==undefined ? close(a.radius,b.radius) : b.size&&close(a.size.x,b.size.x)&&close(a.size.z,b.size.z));
for (const row of city.objects.filter(r=>owns(r.id))) {
  const expected = walkCollisionParts(colliders.get(row.id)||[],row), actual = row.collisionParts||[];
  assert.equal(actual.length,expected.length,`${row.id}: collision part count`);
  assert(expected.every(p=>actual.some(a=>same(p,a))),`${row.id}: native/server collision mismatch`);
}
const truck = city.objects.find(r=>r.id==='stvor_warehouse_park_truck');
assert.deepEqual(truck.scale,{x:1,y:1,z:1});
const { locationObjectBlockers } = createLocationCollision();
const blockers = city.objects.flatMap(locationObjectBlockers);
const routes = [
  [[15,31.8],[38,31.8]],
  [[38,31.8],[51.9,31.8],[54,38.5],[54,45],[45,45]],
  [[24,36],[24,45],[31,45]],
  [[54,45],[54,55.2],[39,55.2],[39,60]]
];
let samples=0;
for (const route of routes) for(let j=1;j<route.length;j++) {
  const a=route[j-1],b=route[j],steps=Math.ceil(Math.hypot(b[0]-a[0],b[1]-a[1])/.1);
  for(let i=0;i<=steps;i++) {
    const x=a[0]+(b[0]-a[0])*i/steps,z=a[1]+(b[1]-a[1])*i/steps;
    const hit=blockers.find(blocker=>circleBlockerPenalty(x,z,.48,blocker)>.002);
    assert(!hit,`Server walking capsule blocked at ${x},${z} by ${hit?.objectId}`); samples++;
  }
}
for (const z of [30.1,31.8,33.5]) for(let x=16.5;x<37.9;x+=.1) {
  assert(!terrain.steepUphill('sluiceCity',x,z,x+.1,z),`Server rejects ramp uphill ${x},${z}`);
  assert(!terrain.steepUphill('sluiceCity',x+.1,z,x,z),`Server rejects ramp downhill ${x},${z}`);
}
assert(blockers.some(b=>b.objectId===truck.id&&circleBlockerPenalty(46,35.95,.48,b)>0),'Truck must remain solid');
console.log(`PASS warehouse parking: shared grade, boundaries, native collision parity, ${samples} authoritative capsule samples, uphill/downhill approach and solid native-scale truck.`);
