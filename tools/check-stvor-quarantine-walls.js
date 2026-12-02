#!/usr/bin/env node
'use strict';
const assert = require('node:assert/strict');
const fs = require('node:fs');
const crypto = require('node:crypto');
const { createLocationCollision, circleBlockerPenalty } = require('../src/server/location-collision');
const { build } = require('./build-stvor-quarantine-wall-layout');
const root = require('node:path').resolve(__dirname,'..');
const read = file => JSON.parse(fs.readFileSync(file,'utf8'));
const hash = file => crypto.createHash('sha256').update(fs.readFileSync(file)).digest('hex');
const folder = 'D:/FOnline-work-runtime/stvor-quarantine-walls';
const city = read(root+'/data/locations/sluiceCity.json');
const layout = read(root+'/data/kromka/stvor-infrastructure-layout.json');
const saved = read(folder+'/saved.json');
const native = read('D:/FOnline-work-runtime/stvor-infrastructure/native-built.json');
assert.equal(saved.status,'SAVED_REOPENED_NOT_MOVEMENT_OR_CRITIC_ACCEPTED');
assert.equal(native.sceneSHA256,hash(root+'/unity-client/'+native.scenePath));
assert.equal(native.blueprintSHA256,hash(root+'/data/kromka/stvor-infrastructure-layout.json'));
assert.equal(native.locationSHA256,hash(root+'/data/locations/sluiceCity.json'));
assert.deepEqual(build(layout),layout,'Layout generation must remain idempotent');
assert.equal(saved.panels,108);assert.equal(saved.columns,112);assert.equal(saved.joinedCorners,4);
const { locationObjectBlockers } = createLocationCollision();
const active = city.objects.filter(row=>row.id.startsWith('wall_quarantine_'));
assert.equal(active.length,220);
const blockers = active.flatMap(locationObjectBlockers);
assert.equal(blockers.length,220,'Every independently grounded module must export its actual body');
for (const module of saved.modules) {
  assert.equal(module.nativeScalePreserved,true);assert.equal(module.groundContact,true);
  assert(module.bodyFootingOverlap>=.024&&module.exportedBodyShapes>0,module.id);
  const row=active.find(row=>row.id===module.id);assert(row);
  assert(Math.abs(row.position.y-module.rootGroundOffset)<.001,module.id+' ground band mismatch');
  assert.deepEqual(row.scale,{x:1,y:1,z:1});
}
const old = read(folder+'/before/city.json');
const unrelated = data=>data.objects.filter(row=>!/^wall_\d+$/.test(row.id)&&!row.id.startsWith('wall_quarantine_')).sort((a,b)=>a.id<b.id?-1:1);
assert.deepEqual(unrelated(city),unrelated(old),'Unrelated authoring was modified');
for (const row of old.objects.filter(row=>/^wall_\d+$/.test(row.id))) {
  const retained=city.objects.find(candidate=>candidate.id===row.id);
  assert(retained);assert.equal(retained.collision,'none');assert.equal(retained.urbanPlacement.active,false);
}
let solidSamples=0,gateSamples=0;
for (const spec of layout.walls.filter(row=>row.nativeModules?.[0]?.role==='panel')) {
  const {from,to}=spec.nativeModules[0];
  for (let t=0;t<=1.00001;t+=.1) {
    const x=from.x+(to.x-from.x)*t,z=from.z+(to.z-from.z)*t;
    assert(blockers.some(blocker=>circleBlockerPenalty(x,z,.22,blocker)>.01),'Server wall contains a passable seam: '+spec.id);
    solidSamples++;
  }
}
for (const gate of layout.gates) {
  const vertical=gate.direction==='east'||gate.direction==='west';
  const axis=gate.center[vertical?'z':'x'];const sign=['north','east'].includes(gate.direction)?1:-1;
  for(let across=-.8;across<=.801;across+=.8)for(let along=74;along<=79.001;along+=.2) {
    const x=vertical?sign*along:axis+across,z=vertical?axis+across:sign*along;
    assert(!blockers.some(blocker=>circleBlockerPenalty(x,z,.22,blocker)>0),'Server wall blocks '+gate.direction+' corridor');gateSamples++;
  }
}
console.log(`Quarantine walls PASS: 220 independent bodies, 68 retained IDs; ${solidSamples} actual server wall/seam and ${gateSamples} gate samples; unrelated rows preserved`);
