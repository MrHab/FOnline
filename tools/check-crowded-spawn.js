#!/usr/bin/env node
'use strict';

// The production spawn search and occupancy predicates run against an authored
// synthetic room. The reference differs only in the former predicate order.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');

const source = fs.readFileSync(path.join(__dirname, '../server.js'), 'utf8');
function production(name) {
  const start = source.indexOf(`function ${name}(`), end = source.indexOf('\n}', start);
  assert(start >= 0 && end > start, name);
  return source.slice(start, end + 2);
}

function makeFixture(formerOrder = false, size = 60) {
  const dims = { w: size, h: size };
  const map = Array.from({ length: size }, () => Array(size).fill(0));
  const key = (tx, tz) => `${tx},${tz}`;
  const water = new Set([key(28, 30)]), staticSlope = new Set([key(30, 29)]);
  const blockedExit = new Set([key(32, 30)]), rejectedByAccept = key(29, 29);
  const staticCircles = [], blockedExitPositions = new Set();
  const room = { id: 'fixture', locationId: 'fixture', tileDims: dims, map,
    resources: new Map([['resource', { id: 'resource', tx: 30, tz: 30, hp: 1 }]]),
    containers: new Map([['container', { id: 'container', tx: 31, tz: 30 }]]),
    enemies: new Map(), players: new Map() };
  let geometryProbes = 0, waterProbes = 0, exitProbes = 0;
  const c = vm.createContext({ Math, Number, String, Array, Map, Set,
    TILE: 2, DEFAULT_TILE_DIMS: dims, PLAYER_COLLISION_RADIUS: 0.48,
    TILE_TYPES: { TREE: 1, WATER: 2, ORE: 3, WOOD: 4, OIL: 5 },
    roomLocation: () => ({ id: 'fixture' }),
    normalizedLocationPlayableBounds: () => ({ minX: 0, maxX: size - 1, minZ: 0, maxZ: size - 1 }),
    livePlayersInRoom: current => [...current.players.values()].filter(player => player.live !== false),
    roomStaticCollisionBlocksCircle: (_room, x, z, radius) => {
      const tx = Math.floor(x / 2 + size / 2), tz = Math.floor(z / 2 + size / 2);
      return staticSlope.has(key(tx, tz)) || staticCircles.some(obstacle =>
        Math.hypot(x - obstacle.x, z - obstacle.z) < radius + obstacle.radius);
    },
    roomStaticCollisionMoveAllowed: () => true,
    sectorTerrain: {
      find: () => ({ locationId: 'fixture' }),
      isWaterAt: (_id, x, z) => {
        waterProbes++;
        return water.has(key(Math.floor(x / 2 + size / 2), Math.floor(z / 2 + size / 2)));
      },
      crossesWater: () => false,
      steepUphill: (_id, x, z) => {
        exitProbes++;
        return blockedExitPositions.has(key(x, z))
          || blockedExit.has(key(Math.floor(x / 2 + size / 2), Math.floor(z / 2 + size / 2)));
      }
    }
  });
  for (const name of ['roomTileDims', 'tileToWorld', 'worldToTile', 'inBounds', 'solidTileValue',
    'isRoomWalkableTile', 'isRoomTerrainWalkableTile', 'isRoomTerrainWalkableWorld', 'isRoomWalkableWorld',
    'roomTileHasResource', 'roomTileHasContainer', 'roomHasEnemyNearPosition', 'roomHasPlayerNearPosition',
    'isRoomSpawnSafeTile', 'roomHasShortWalkableExit', 'findRoomSafeSpawnTile', 'findRoomSafeSpawnWorld'])
    vm.runInContext(production(name), c);
  const actualWorldWalkable = c.isRoomWalkableWorld;
  c.isRoomWalkableWorld = (...args) => { geometryProbes++; return actualWorldWalkable(...args); };
  const actualSpawnPredicate = c.isRoomSpawnSafeTile;
  if (formerOrder) c.isRoomSpawnSafeTile = (current, rawTx, rawTz, opts = {}, position = null) => {
    const tx = Math.round(Number(rawTx || 0)), tz = Math.round(Number(rawTz || 0));
    if (!c.isRoomWalkableTile(current, tx, tz)) return false;
    const pos = position ?? c.tileToWorld(tx, tz, c.roomTileDims(current));
    if (!c.isRoomWalkableWorld(current, pos.x, pos.z, Number(opts.radius ?? 0.42))) return false;
    if (opts.requireShortExit && !c.roomHasShortWalkableExit(current, pos.x, pos.z,
      Number(opts.radius ?? 0.42))) return false;
    if (opts.acceptPosition && !opts.acceptPosition(pos)) return false;
    if (c.roomTileHasResource(current, tx, tz, Number(opts.resourceClearance ?? 0))) return false;
    if (c.roomTileHasContainer(current, tx, tz, Number(opts.containerClearance ?? 0))) return false;
    if (c.roomHasEnemyNearPosition(current, pos, Number(opts.minEnemyDistance ?? 0), opts.ignoreEnemyId || '')) return false;
    if (c.roomHasPlayerNearPosition(current, pos, Number(opts.minPlayerDistance ?? 0), opts.ignorePlayerId || '')) return false;
    return true;
  };
  const opts = { maxRadius: 20, radius: 0.48, minEnemyDistance: 1.35,
    minPlayerDistance: 1.15, resourceClearance: 0, containerClearance: 0,
    requireShortExit: true,
    acceptPosition: pos => {
      const tile = c.worldToTile(pos.x, pos.z, dims);
      return key(tile.tx, tile.tz) !== rejectedByAccept;
    } };
  return { c, room, opts, actualSpawnPredicate, key, water, staticCircles, blockedExitPositions,
    counters: () => ({ geometryProbes, waterProbes, exitProbes }) };
}

function checkRestrictions(fixture) {
  const { c, room, opts } = fixture;
  assert.equal(c.isRoomSpawnSafeTile(room, 30, 30, opts), false, 'Resource tile allowed');
  assert.equal(c.isRoomSpawnSafeTile(room, 31, 30, opts), false, 'Container tile allowed');
  assert.equal(c.isRoomSpawnSafeTile(room, 28, 30, opts), false, 'Water tile allowed');
  assert.equal(c.isRoomSpawnSafeTile(room, 30, 29, opts), false, 'Static slope tile allowed');
  assert.equal(c.isRoomSpawnSafeTile(room, 32, 30, opts), false, 'Tile without short exit allowed');
  assert.equal(c.isRoomSpawnSafeTile(room, 29, 29, opts), false, 'Acceptance gate ignored');
  const enemyPos = c.tileToWorld(33, 30, room.tileDims);
  room.enemies.set('enemy', { id: 'enemy', ...enemyPos });
  assert.equal(c.isRoomSpawnSafeTile(room, 33, 30, opts), false, 'Enemy spacing ignored');
  assert.equal(c.isRoomSpawnSafeTile(room, 33, 30, { ...opts, ignoreEnemyId: 'enemy' }), true,
    'Enemy ignore filter no longer works');
  room.enemies.clear();
  const playerPos = c.tileToWorld(34, 30, room.tileDims);
  room.players.set('player', { id: 'player', ...playerPos });
  assert.equal(c.isRoomSpawnSafeTile(room, 34, 30, opts), false, 'Player spacing ignored');
  assert.equal(c.isRoomSpawnSafeTile(room, 34, 30, { ...opts, ignorePlayerId: 'player' }), true,
    'Player ignore filter no longer works');
  room.players.clear();
}

function simulateHundred(fixture) {
  const { c, room, opts } = fixture, positions = [];
  for (let index = 0; index < 100; index++) {
    const pos = c.findRoomSafeSpawnWorld(room, 0, 0, opts);
    assert(pos, `No safe spawn for arrival ${index}`);
    const tile = c.worldToTile(pos.x, pos.z, room.tileDims);
    assert.equal(c.isRoomSpawnSafeTile(room, tile.tx, tile.tz, opts), true,
      `Arrival ${index} selected a blocked position`);
    for (const previous of positions)
      assert(Math.hypot(previous.x - pos.x, previous.z - pos.z) >= opts.minPlayerDistance,
        `Arrivals overlapped at ${index}`);
    positions.push(pos);
    room.players.set(`player_${index}`, { id: `player_${index}`, ...pos });
  }
  assert.equal(new Set(positions.map(pos => `${pos.x},${pos.z}`)).size, 100);
  return positions;
}

function plainPosition(position) {
  return position ? { x: position.x, z: position.z } : null;
}

function checkExactPositionRestore() {
  const point = { x: 8.25, z: 8.75 }, cases = [];
  const tileFor = fixture => fixture.c.worldToTile(point.x, point.z, fixture.room.tileDims);
  const spawn = (fixture, position = point, exact = true) => plainPosition(
    fixture.c.findRoomSafeSpawnWorld(fixture.room, position.x, position.z,
      { ...fixture.opts, preferExactPosition: exact }));
  function preserved(name, fixture, position = point) {
    assert.deepEqual(spawn(fixture, position), position, `${name}: safe saved coordinates changed`);
    cases.push(name);
  }
  function rejected(name, fixture, position = point) {
    const fallback = spawn(fixture, position, false);
    assert(fallback, `${name}: fixture has no safe fallback`);
    assert.notDeepEqual(fallback, position, `${name}: fixture already selects the saved coordinates`);
    assert.deepEqual(spawn(fixture, position), fallback, `${name}: exact restore changed the safe fallback`);
    cases.push(name);
  }

  const clear = makeFixture();
  assert.deepEqual(spawn(clear, point, false), { x: 9, z: 9 },
    'Opting out must keep the original tile-centre selection');
  preserved('clear-fractional-position', clear);

  // Reproduce the observed coordinate jump with a small synthetic blocker.
  // This isolates selection behaviour; it does not certify the authored dam.
  const fence = makeFixture(false, 160);
  const saved = { x: 119.17882054261602, z: 104.94669547104228 };
  fence.staticCircles.push({ x: 118.5, z: 105, radius: 0.04 });
  assert.equal(fence.c.isRoomWalkableWorld(fence.room, saved.x, saved.z, .48), true);
  assert.equal(fence.c.isRoomWalkableWorld(fence.room, 119, 105, .48), false);
  assert.deepEqual(spawn(fence, saved, false), { x: 119, z: 103 },
    'The fixture must exhibit the original two-metre snap across the blocker');
  preserved('saved-dam-coordinates-synthetic-blocker', fence, saved);

  for (const kind of ['resource', 'container', 'water-mask', 'solid-tile', 'circle-radius',
    'short-exit', 'accept-position', 'playable-bounds']) {
    const fixture = makeFixture(), { tx, tz } = tileFor(fixture);
    if (kind === 'resource') fixture.room.resources.set('exact', { tx, tz, hp: 1 });
    if (kind === 'container') fixture.room.containers.set('exact', { x: point.x, z: point.z });
    if (kind === 'water-mask') fixture.water.add(fixture.key(tx, tz));
    if (kind === 'solid-tile') fixture.room.map[tz][tx] = fixture.c.TILE_TYPES.ORE;
    if (kind === 'circle-radius') {
      fixture.staticCircles.push({ x: point.x - .45, z: point.z, radius: .05 });
      assert.equal(fixture.c.isRoomWalkableWorld(fixture.room, point.x, point.z, .35), true,
        'The smaller radius must fit, proving this case exercises the requested .48 clearance');
      assert.equal(fixture.c.isRoomWalkableWorld(fixture.room, point.x, point.z, .48), false);
    }
    if (kind === 'short-exit') {
      fixture.blockedExitPositions.add(fixture.key(point.x, point.z));
      assert.equal(fixture.c.roomHasShortWalkableExit(fixture.room, point.x, point.z, .48), false);
      // Sector arrivals require an exit even when the caller omits the option.
      delete fixture.opts.requireShortExit;
    }
    if (kind === 'accept-position') fixture.opts.acceptPosition = position =>
      position.x !== point.x || position.z !== point.z;
    if (kind === 'playable-bounds') fixture.c.normalizedLocationPlayableBounds = () =>
      ({ minX: 0, maxX: fixture.room.tileDims.w - 1, minZ: 0, maxZ: tz - 1 });
    rejected(kind, fixture);
  }

  for (const [kind, collection, minimum] of [['enemy', 'enemies', 1.35], ['player', 'players', 1.15]]) {
    const nearExact = makeFixture();
    nearExact.room[collection].set('near', { id: 'near', x: point.x - minimum + .1, z: point.z });
    assert.deepEqual(spawn(nearExact, point, false), { x: 9, z: 9 },
      `${kind}: the tile centre must be safe although the saved point is occupied`);
    rejected(`${kind}-distance-from-exact-point`, nearExact);

    const nearCentre = makeFixture();
    nearCentre.room[collection].set('near', { id: 'near', x: 10, z: 9 });
    assert.notDeepEqual(spawn(nearCentre, point, false), { x: 9, z: 9 },
      `${kind}: the tile centre must be occupied although the saved point is safe`);
    preserved(`${kind}-near-centre-safe-exact-point`, nearCentre);
  }

  const peaceful = makeFixture();
  peaceful.c.roomLocation = () => ({ id: 'fixture', safe: true });
  peaceful.room.enemies.set('npc', { id: 'npc', ...point, hostileToPlayer: false });
  rejected('peaceful-friendly-npc-still-occupies-space', peaceful);

  const dead = makeFixture();
  dead.room.enemies.set('dead', { id: 'dead', ...point, dead: true });
  preserved('dead-enemy-does-not-block', dead);
  const ignoredEnemy = makeFixture();
  ignoredEnemy.room.enemies.set('ignored', { id: 'ignored', ...point });
  ignoredEnemy.opts.ignoreEnemyId = 'ignored';
  preserved('explicitly-ignored-enemy', ignoredEnemy);
  const own = makeFixture();
  own.room.players.set('self', { id: 'self', ...point });
  own.opts.ignorePlayerId = 'self';
  preserved('own-player-does-not-block', own);
  const offline = makeFixture();
  offline.room.players.set('offline', { id: 'offline', ...point, live: false });
  preserved('disconnected-player-excluded-by-live-room-query', offline);

  const depleted = makeFixture(), { tx, tz } = tileFor(depleted);
  depleted.room.resources.set('empty', { tx, tz, hp: 0 });
  depleted.room.resources.set('carcass', { tx, tz, hp: 1, carcass: true });
  preserved('depleted-resource-and-carcass-do-not-block', depleted);

  for (const x of [NaN, Infinity, '8.25']) {
    const fixture = makeFixture(), input = { x, z: point.z };
    assert.deepEqual(spawn(fixture, input), spawn(fixture, input, false),
      'A non-finite or non-number input bypassed the original fallback');
    cases.push(`invalid-exact-x-${String(x)}`);
  }
  return cases;
}

const exactCases = checkExactPositionRestore();
console.log(`PASS exact-position spawn ${JSON.stringify({ cases: exactCases.length, checks: exactCases })}`);

const oldOrder = makeFixture(true), newOrder = makeFixture(false);
checkRestrictions(oldOrder); checkRestrictions(newOrder);
const oldPositions = simulateHundred(oldOrder), newPositions = simulateHundred(newOrder);
assert.equal(JSON.stringify(newPositions), JSON.stringify(oldPositions),
  'Changing predicate order changed the chosen coordinates for crowded arrivals');
const before = oldOrder.counters(), after = newOrder.counters();
assert(after.geometryProbes < before.geometryProbes / 2,
  `Occupied candidates still trigger too much geometry: ${JSON.stringify({ before, after })}`);
assert(after.waterProbes < before.waterProbes / 2,
  'Occupied candidates still trigger terrain water probes');
console.log(`PASS crowded spawn ${JSON.stringify({ arrivals: 100,
  uniquePositions: newPositions.length, before, after })}`);
