'use strict';
const assert = require('node:assert/strict'), fs = require('node:fs'), vm = require('node:vm');
const { geometryMask, roomGeometry, FULL_STEP_ONLY } = require('../src/server/movement-geometry-kernel');
const { circleBlockerPenalty } = require('../src/server/location-collision');
const empty = roomGeometry('fixture', []);
let crosses = 0, wet = 0, uphill = 0;
const clear = { crossesWater: () => { crosses++; return false; },
  isWaterAt: () => { wet++; return false; }, steepUphill: () => { uphill++; return false; } };
assert.equal(geometryMask(clear, empty, 0, 0, 1, 1, .48, true), FULL_STEP_ONLY);
assert.deepEqual([crosses, wet, uphill], [1, 1, 1], 'A clear full step unnecessarily calculated axes');
crosses = wet = uphill = 0;
assert.equal(geometryMask(clear, empty, 0, 0, 1, 1, .48), 0);
assert.deepEqual([crosses, wet, uphill], [3, 3, 3]);
const blocked = { ...clear, crossesWater: (_id, _ax, _az, x, z) => x > 0 && z > 0 };
assert.equal(geometryMask(blocked, empty, 0, 0, 1, 1, .48, true),
  geometryMask(blocked, empty, 0, 0, 1, 1, .48), 'A blocked full step must retain all axis results');
const invalid = roomGeometry('fixture', [{ x: 0, z: 0, halfX: 1, halfZ: 1, rotationY: Infinity }]);
const invalidResult = geometryMask(clear, invalid, 0, 0, 1, 1, .48, true);
assert.notEqual(invalidResult, FULL_STEP_ONLY);
assert(invalidResult & 8, 'Non-finite static collision must not certify a clear full step');

const source = fs.readFileSync(require.resolve('../server'), 'utf8');
function production(name) {
  const start = source.indexOf('\nfunction ' + name + '('); assert(start >= 0, name);
  return source.slice(start + 1, source.indexOf('\n}', start) + 2);
}
const room = { dims: { w: 10, h: 10 }, loc: { id: 'fixture', bounds: { minX: 0, minZ: 0, maxX: 9, maxZ: 9 } },
  map: Array.from({ length: 10 }, () => Array(10).fill(0)), blockers: [], sectorWaterTiles: new Set(),
  bounds: { minX: -9, minZ: -9, maxX: 9, maxZ: 9 }, body: true };
const rooms = new Map([['room', room]]);
let axisWater = false, axisSlope = false, axisCrossing = false, axisQueries = 0;
const isXAxis = (x, z) => x > 0 && z === 0;
const terrain = { find: () => ({ locationId: 'fixture' }),
  crossesWater: (_id, _ax, _az, x, z) => { if (isXAxis(x, z)) axisQueries++; return axisCrossing && isXAxis(x, z); },
  isWaterAt: (_id, x, z) => { if (isXAxis(x, z)) axisQueries++; return axisWater && isXAxis(x, z); },
  steepUphill: (_id, _ax, _az, x, z) => { if (x === 0 && z > 0) axisQueries++; return axisSlope && x === 0 && z > 0; } };
const c = vm.createContext({ rooms, PLAYER_SPEED: 4, PLAYER_COLLISION_RADIUS: .48, TILE: 2,
  TILE_TYPES: { TREE: 1, WATER: 3, ORE: 6, WOOD: 7, OIL: 9 },
  clamp: (v, a, b) => Math.max(a, Math.min(b, v)), isArtifactStunned: () => false,
  serverArtifactEffects: () => ({ speedPct: 0 }), playerWorldExtent: () => 10000,
  serverClosedLocationMovementBounds: () => room.bounds,
  serverPointInsideClosedLocationBounds: (x, z, b) => x >= b.minX && x <= b.maxX && z >= b.minZ && z <= b.maxZ,
  roomLocation: r => r.loc, roomTileDims: r => r.dims, normalizedLocationPlayableBounds: l => l.bounds,
  roomStaticCollisionObjects: r => r.blockers, roomStaticCollisionCandidates: r => r.blockers,
  circleRotatedBlockerPenalty: circleBlockerPenalty,
  roomEnemyCollisionMoveAllowed: (r, ax, az, bx, bz) => !r.body || !(bx > ax && bz > az),
  sectorTerrain: terrain, io: {}, vehicleHullCircles: () => [], serverVehicleHullPenalty: () => 0 });
for (const name of ['isRoomTerrainWalkableWorld', 'roomStaticCollisionPenaltyAt', 'roomStaticCollisionMoveAllowed', 'serverApplyMovementProposal'])
  vm.runInContext(production(name), c);
const plain = x => JSON.parse(JSON.stringify(x));
function compare(target = { x: 1, z: 1 }) {
  const original = { id: 'p', roomId: 'room', x: 0, z: 0, angle: 0, lastMovementProposalAt: 1000 };
  const a = plain(original), b = plain(original);
  c.io = {}; const expected = c.serverApplyMovementProposal(a, target, 1750);
  c.io = { movementGeometry: { lookup: () => FULL_STEP_ONLY } };
  const actual = c.serverApplyMovementProposal(b, target, 1750);
  assert.deepEqual(plain({ player: b, result: actual }), plain({ player: a, result: expected }));
  return b;
}
axisWater = axisSlope = true;
assert.deepEqual([compare().x, compare().z], [0, 0], 'Unknown wet/uphill axes were treated as clear after a live body rejected the full step');
axisWater = axisSlope = false; axisCrossing = true;
const crossed = compare(); assert.equal(crossed.x, 0); assert.equal(crossed.z, 1);
axisCrossing = false;
room.blockers = [{ x: 1, z: 0, halfX: .05, halfZ: .05, rotationY: 0 }];
const solid = compare(); assert.equal(solid.x, 0); assert.equal(solid.z, 1, 'Unknown axis skipped current static collision');
room.blockers = []; room.body = false; room.bounds.maxZ = .6; axisWater = true;
const bounded = compare(); assert.equal(bounded.x, 0); assert.equal(bounded.z, 0, 'Boundary fallback skipped axis geometry');
room.bounds.maxZ = 9; axisWater = false; room.body = true; room.map[5][6] = 3;
const mapBlocked = compare({ x: 3, z: 3 }); assert.equal(mapBlocked.x, 0); assert.equal(mapBlocked.z, 3);
room.map[5][6] = 0; room.body = false;
axisQueries = 0;
c.io = { movementGeometry: { lookup: () => FULL_STEP_ONLY } };
const moving = { id: 'p', roomId: 'room', x: 0, z: 0, lastMovementProposalAt: 1000 };
c.serverApplyMovementProposal(moving, { x: 1, z: 1 }, 1750);
assert.equal(axisQueries, 0, 'An accepted full step performed deferred axis work');
assert.equal(moving.x, 1); assert.equal(moving.z, 1);
console.log('Partial geometry PASS: one full candidate when clear; blocked full retains axes; actual proposal fallback checks water, slope, static collision, live map/bodies and bounds');
