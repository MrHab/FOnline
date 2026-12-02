#!/usr/bin/env node
'use strict';
const assert = require('node:assert/strict');
const path = require('node:path');
const city = require('../data/locations/sluiceCity.json');
const layout = require('../data/kromka/stvor-infrastructure-layout.json');
const { measureGateOpening, syncGateTransitionBounds } = require('./lib/stvor-gate-openings');
const { readMarkerColliders } = require('./kromka-scene-markers');
const { walkCollisionParts } = require('./kromka-walk-collision');
const { containsBounds } = require('../src/server/transition-bounds');
const colliders = readMarkerColliders(path.resolve(__dirname, '../unity-client/Assets/Scenes/Kromka/Locations/sluiceCity.unity'));
const close = (a, b) => Math.abs(a - b) < .0015;
for (const gate of layout.gates) {
  const opening = measureGateOpening(city, layout, gate.direction);
  assert.deepEqual(gate.transitionOpening, opening, `${gate.direction}: stale measured aperture`);
  assert(opening.width > 19 && opening.width < 20, `${gate.direction}: use the actual quarantine aperture, not its narrower road corridor`);
  for (const jamb of opening.jambs) {
    const row = city.objects.find(o => o.id === jamb.id);
    const native = walkCollisionParts(colliders.get(row.id) || [], row);
    assert(native.length > 0, `${row.id}: no saved-scene native body`);
    assert.equal(native.length, row.collisionParts.length);
    for (let i = 0; i < native.length; i++) {
      const a = native[i], b = row.collisionParts[i];
      assert(close(a.center.x, b.center.x) && close(a.center.z, b.center.z)
        && close(a.size.x, b.size.x) && close(a.size.z, b.size.z), `${row.id}: scene/server jamb faces differ`);
    }
  }
  const bounds = city.cityPlan.gates.find(row => row.dir === gate.direction).activationBounds;
  const min = opening.axis === 'x' ? bounds.minX : bounds.minZ, max = opening.axis === 'x' ? bounds.maxX : bounds.maxZ;
  assert.equal(min, opening.min); assert.equal(max, opening.max);
  const center = { x: (bounds.minX + bounds.maxX) / 2, z: (bounds.minZ + bounds.maxZ) / 2 };
  for (const at of [min + .001, max - .001]) assert(containsBounds(bounds, { ...center, [opening.axis]: at }, gate.direction));
  for (const at of [min - .001, max + .001]) assert(!containsBounds(bounds, { ...center, [opening.axis]: at }, gate.direction, 1), 'Depth slack cannot admit through a jamb');
  const moved = structuredClone(city), low = moved.objects.find(row => row.id === opening.jambs[0].id);
  low.position[opening.axis] += .2;
  const changed = measureGateOpening(moved, layout, gate.direction);
  assert(close(changed.min, min + .2) && close(changed.max, max), 'A moved native jamb must move only its own aperture edge');
  assert(close(changed.width, opening.width - .2), 'Aperture measurement ignored native geometry');
}
const synced = syncGateTransitionBounds(city, layout);
assert.deepEqual(synced, { city, layout }, 'Authored gate bounds are not synchronized');
assert.deepEqual(synced.city.objects, city.objects, 'Gate width synchronization changed native objects');
for (let i = 0; i < layout.gates.length; i++) {
  const before = layout.gates[i], after = synced.layout.gates[i];
  assert.deepEqual(after.center, before.center); assert.equal(after.clearWidth, before.clearWidth);
  assert.deepEqual(after.corridor, before.corridor);
}
console.log('PASS Stvor gate apertures: eight saved-scene native jamb faces, four full-width activation strips, jamb movement response, strict side bounds; native objects and road corridors preserved.');
