'use strict';

// The saved private arena and the authoritative collision export must admit
// every actual siege wave lane through the relay, breach and core phases.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const { createLocationCollision } = require('../src/server/location-collision');
const { readPlacedObjectMarkers, readMarkerColliders } = require('./kromka-scene-markers');
const { colliderShapes, walkCollisionParts } = require('./kromka-walk-collision');

const root = path.resolve(__dirname, '..');
const arena = JSON.parse(fs.readFileSync(path.join(root, 'data/locations/clanSiege.json')));
const world = JSON.parse(fs.readFileSync(path.join(root, 'data/kromka/locations.json')));
const scenePath = 'Assets/Scenes/Kromka/Locations/clanSiege.unity';
assert.equal(arena.id, 'clanSiege');
assert.equal(arena.map.width, 80);
assert.equal(arena.map.depth, 80);
assert.equal(arena.privateInstance, true);
assert.equal(arena.noGlobalMap, true);
assert.equal(arena.pvpMode, 'pvp');
assert.equal(arena.respawnAllowed, false);
assert.equal(arena.unityScene, scenePath);
assert.ok(fs.existsSync(path.join(root, 'unity-client', scenePath)));
assert.ok(!world.locations.some(row => row.id === 'clanSiege'), 'a private siege has no global marker');

const original = {
  wall_n: [0, 26], wall_w: [-26, 10], wall_e: [26, 10],
  relay_a: [-17, -13], relay_b: [0, -9], relay_c: [17, -13],
  siege_gate: [0, 3], command_core: [0, 19],
  attacker_rally: [0, -30], defender_rally: [0, 31]
};
assert.equal(arena.objects.length, Object.keys(original).length);
const rows = new Map(arena.objects.map(row => [row.id, row]));
for (const [id, point] of Object.entries(original)) {
  const row = rows.get(id);
  assert.ok(row, `missing ${id}`);
  assert.deepEqual([row.position.x, row.position.z], point, `authored XZ ${id}`);
  assert.deepEqual(row.scale, { x: 1, y: 1, z: 1 }, `native scale ${id}`);
  if (id.startsWith('wall_') || id === 'siege_gate') {
    assert.equal(row.collision, 'solid');
    assert.ok(row.collisionParts.length >= 6, `segmented wall ${id}`);
  }
}

const collision = createLocationCollision({ tile: 2 });
const blockers = arena.objects.flatMap(row => collision.locationObjectBlockers(row));
assert.ok(blockers.length > 40, 'the server sees the native sections');
const radius = 0.48;
function blocked(x, z, ignoredId = '') {
  return blockers.some(part => {
    if (part.objectId === ignoredId) return false;
    const angle = (part.rotationY || 0) * Math.PI / 180;
    const dx = x - part.x;
    const dz = z - part.z;
    const lx = dx * Math.cos(angle) + dz * Math.sin(angle);
    const lz = -dx * Math.sin(angle) + dz * Math.cos(angle);
    const excessX = Math.max(0, Math.abs(lx) - part.halfX);
    const excessZ = Math.max(0, Math.abs(lz) - part.halfZ);
    return excessX * excessX + excessZ * excessZ < radius * radius;
  });
}

// Half-metre cells and quarter-metre edge samples resolve 25 cm native wall
// sections; this cannot jump a solid wall between two free cell centres.
const step = 0.5;
const side = 157;
const coord = index => -39 + index * step;
const cell = value => Math.round((value + 39) / step);
function reachable(from, target) {
  const sx = cell(from[0]), sz = cell(from[1]);
  const queue = [[sx, sz]];
  const seen = new Uint8Array(side * side);
  seen[sz * side + sx] = 1;
  let head = 0;
  while (head < queue.length) {
    const [ix, iz] = queue[head++];
    const x = coord(ix), z = coord(iz);
    if (Math.hypot(x - target[0], z - target[1]) <= 3.4) return true;
    for (const [ox, oz] of [[1, 0], [-1, 0], [0, 1], [0, -1]]) {
      const nx = ix + ox, nz = iz + oz;
      if (nx < 0 || nz < 0 || nx >= side || nz >= side) continue;
      const key = nz * side + nx;
      if (seen[key]) continue;
      const xx = coord(nx), zz = coord(nz);
      if (blocked(xx, zz) || blocked((x + xx) / 2, (z + zz) / 2)) continue;
      seen[key] = 1;
      queue.push([nx, nz]);
    }
  }
  return false;
}

const objectives = ['relay_a', 'relay_b', 'relay_c', 'siege_gate', 'command_core'];
let paths = 0;
for (const faction of ['attacker', 'defender']) {
  const z = faction === 'attacker' ? -30 : 31;
  for (let lane = 0; lane < 7; lane++) {
    const start = [(lane - 3) * 2.2, z];
    assert.equal(blocked(...start), false, `${faction} lane ${lane} must be open`);
    for (const id of objectives) {
      const target = original[id];
      assert.ok(reachable(start, target), `${faction} lane ${lane} cannot contest ${id}`);
      paths++;
    }
  }
}

assert.equal(blocked(0, 3), false, 'the breach stays physically open through all phases');
assert.equal(blocked(0, 26), false, 'the rear passage does not rely on ignoring a wall');
const nativeScene = path.join(root, 'unity-client', scenePath);
const markers = readPlacedObjectMarkers(nativeScene);
const nativeColliders = readMarkerColliders(nativeScene);
assert.equal(markers.size, 11, 'ten gameplay roots and one terrain marker');
assert.equal((nativeColliders.get('') || []).length, 0, 'no unowned native collider');
for (const row of arena.objects) {
  const marker = markers.get(row.id);
  assert.ok(marker, `native marker ${row.id}`);
  assert.equal(marker.blocksMovement, row.collision === 'solid', `native collision flag ${row.id}`);
  assert.deepEqual(marker.tags, row.tags, `native gameplay tags ${row.id}`);
  const shapes = (nativeColliders.get(row.id) || []).flatMap(colliderShapes);
  const nativeParts = walkCollisionParts(nativeColliders.get(row.id) || [], row);
  const rowParts = row.collisionParts || [];
  assert.equal(nativeParts.length, rowParts.length, `native collision part count ${row.id}`);
  for (const part of nativeParts) assert.ok(rowParts.some(other =>
    Math.abs(part.center.x - other.center.x) < .002
    && Math.abs(part.center.z - other.center.z) < .002
    && Math.abs(part.size.x - other.size.x) < .002
    && Math.abs(part.size.z - other.size.z) < .002), `native collision part ${row.id}`);
  const server = collision.locationObjectBlockers(row);
  assert.equal(shapes.length, server.length, `native/server blocker count ${row.id}`);
  for (const shape of shapes) assert.ok(server.some(other =>
    Math.hypot(shape.x - other.x, shape.z - other.z) < .02
    && Math.abs(shape.sizeX - other.halfX * 2) < .02
    && Math.abs(shape.sizeZ - other.halfZ * 2) < .02), `native/server blocker ${row.id}`);
}
console.log(`[SIEGE ARENA] ${paths} spawn-to-objective routes, 14 clear lanes, 10 preserved IDs, 0 global markers.`);
