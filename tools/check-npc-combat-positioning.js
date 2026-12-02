#!/usr/bin/env node
'use strict';

const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const positioning = require('../src/server/npc-combat-positioning');
const ai = require('../src/server/enemy-ai');
const pathing = require('../src/server/enemy-pathing');
const { NpcCombatPositions, npcBodyBlocksShot, noteNpcMovementProgress } = positioning;

// Exercise the spatial reservations against an exact full scan, including
// unusually large actors, shared cells, releases and lease expiration.
const positions = new NpcCombatPositions();
let accepted = 0;
for (let i = 0; i < 1000; i++) {
  const point = { x: (i * 17 % 79) - 40, z: (i * 31 % 83) - 40 };
  const radius = i % 11 === 0 ? 2.5 : 0.45;
  const exact = [...positions.rows.values()].every(other =>
    Math.hypot(point.x - other.x, point.z - other.z) >= radius + other.radius + 0.12);
  assert.equal(positions.available(`a${i}`, point.x, point.z, radius, 1000), exact);
  if (positions.claim(`a${i}`, 'target', point, radius, 1000)) accepted++;
}
assert(accepted > 100);
positions.prune(3000);
assert.equal(positions.rows.size, 0);
assert.equal(positions.cells.size, 0);
positions.claim('old', 'old-target', { x: 0, z: 0 }, 1, 4000);
positions.prune(4200, () => false);
assert(positions.available('new', 0, 0, 1, 4200), 'dead/retargeted actors release their space');

assert(npcBodyBlocksShot({ x: 0, z: 0 }, { x: 10, z: 0 }, { x: 4, z: 0.3 }, 0.5));
assert(!npcBodyBlocksShot({ x: 0, z: 0 }, { x: 10, z: 0 }, { x: 4, z: 1 }, 0.5));
assert(!npcBodyBlocksShot({ x: 0, z: 0 }, { x: 10, z: 0 }, { x: 11, z: 0 }, 0.5));

const oscillating = { x: 0, z: 0 };
let recovered = false;
for (let tick = 0; tick < 20; tick++) {
  oscillating.z = tick % 2 ? 0.07 : -0.07;
  recovered ||= noteNpcMovementProgress(oscillating, { x: 10, z: 0 }, 2, 0.1, 1000 + tick * 100);
}
assert(recovered, 'small successful sidesteps must not mask a stuck actor');
const moving = { x: 0, z: 0 };
for (let tick = 0; tick < 40; tick++) {
  moving.x += 0.1;
  assert(!noteNpcMovementProgress(moving, { x: 10, z: 0 }, 1, 0.1, 1000 + tick * 100));
}
assert(!noteNpcMovementProgress(moving, moving, 1, 0.1, 6000), 'a completed move is not a stuck move');

// Execute the production adapters and locomotion, with a deterministic room.
// Geometry/perception callbacks are room fixtures; no string-presence checks.
const source = fs.readFileSync(path.join(__dirname, '../server.js'), 'utf8');
function body(name) {
  const start = source.indexOf(`function ${name}(`);
  assert(start >= 0, `function ${name} must load`);
  const end = source.indexOf('\nfunction ', start + 1);
  return source.slice(start, end < 0 ? undefined : end);
}
let now = 10000;
let wall = false;
const radius = actor => actor.radius || 0.42;
const walk = (room, x, z, r = 0.32) => Math.abs(x) < 30 - r && Math.abs(z) < 30 - r
  && !(wall && Math.abs(x) < r + 0.5 && Math.abs(z) < 3 + r);
const pathBounds = { minX: 0, minZ: 0, maxX: 29, maxZ: 29 };
const pathLocation = { id: 'positioning', version: 1 };
const clearBlockers = [], wallBlockers = [{}];
const context = vm.createContext({
  npcPathPlanner:{invalidate(){}},serverPlanNpcPath:()=>({status:'fallback'}),
  npcPathTileCache: new (require('../src/server/npc-path-tile-cache').NpcPathTileCache)(),
  roomLocation: () => pathLocation,
  normalizedLocationPlayableBounds: () => pathBounds,
  roomStaticCollisionObjects: () => wall ? wallBlockers : clearBlockers,
  sectorTerrain: { find: () => null },
  npcDoctrine: require('../src/server/npc-combat-doctrine'),
  lairPresentation: require('../src/server/lair-presentation'),
  ...positioning, ...ai, Map, Set, Math, Number, Date: { now: () => now },
  clamp: (x, lo, hi) => Math.max(lo, Math.min(hi, x)),
  TILE: 2, PLAYER_COLLISION_RADIUS: 0.4,
  enemyBodyRadius: radius,
  roomEnemySpatialCandidates: room => [...room.enemies.values()],
  ensureRoomEnemySpatialIndex: () => {},
  enemySeparationVector: () => ({ x: 0, z: 0 }),
  serverEnemyStepEntersSafeSite: () => false,
  serverFactionsHostile: (a, b) => a.faction !== b.faction,
  serverActorHostileToPlayer: (a, b) => a.faction !== b.faction,
  serverNpcAttackRange: actor => actor.range || 1.8,
  serverNpcRangedComfortMin: () => 2.5,
  roomHasHighLineOfSight: () => true,
  serverLineOfFireClearFrom: () => true,
  roomTileHasAdjacentLowCover: () => false,
  roomNpcPointHasCover: () => false,
  isRoomWalkableWorld: walk,
  isRoomWalkableTile: (room, x, z) => x >= 0 && z >= 0 && x < 30 && z < 30
    && walk(room, (x - 15) * 2, (z - 15) * 2),
  roomTileDims: () => ({ w: 30, h: 30 }),
  worldToTile: (x, z) => ({ tx: Math.round(x / 2) + 15, tz: Math.round(z / 2) + 15 }),
  tileToWorld: (x, z) => ({ x: (x - 15) * 2, z: (z - 15) * 2 }),
  findGridPath: pathing.findGridPath, nearestOpenPathTile: pathing.nearestOpenTile,
  roomStaticCollisionBlocksSegment: (room, ax, az, bx, bz, r) => {
    for (let t = 0; t <= 1; t += 0.1)
      if (!walk(room, ax + (bx - ax) * t, az + (bz - az) * t, r)) return true;
    return false;
  }
});
const names = [
  'serverNpcLineOfFireClear', 'serverNpcAlliedFireLaneClear',
  'isEnemyBodyBlockedAt', 'roomPlayerCollisionMoveAllowed',
  'enemyEcologyTerritoryContains', 'enemyEcologyTerritoryStepAllowed', 'ecologyPointInsideOutline',
  'isEnemyStepOpen', 'stableEnemyUnit', 'roomNpcCombatPositions', 'enemyCombatPointOpen',
  'enemyReservedMeleePoint', 'claimEnemyCombatPoint', 'activeMeleeFormationActorIds',
  'roomMeleeFormationReservation', 'enemyMeleeGoalNearTarget', 'enemyFactionMeleeGoalNearTarget', 'enemyPackFlankPoint',
  'clearEnemyTacticalGoal', 'setEnemyLookAt', 'enemyTacticalGoalIsFresh',
  'scoreRangedNpcTacticalTile', 'findRangedNpcTacticalGoal', 'updateRangedNpcTacticalMovement',
  'enemyPathKey', 'isEnemyPathTileOpen', 'findNearestWalkablePathTile', 'findEnemyGridPath',
  'invalidateEnemyPath', 'moveEnemyDirectStep', 'moveEnemyTowards', 'moveEnemyTowardsMeleeSlot'
];
vm.runInContext(names.map(body).join('\n'), context);
const room = { enemies: new Map(), enemyAiPlayers: [], rng: () => 0.5 };
const target = { id: 'player', x: 0, z: 0, faction: 'player', hp: 100 };
room.enemyAiPlayers.push(target);
for (let i = 0; i < 99; i++) room.enemyAiPlayers.push({ ...target, id: `crowd${i}` });
for (let i = 0; i < 15; i++) {
  const a = i * Math.PI * 2 / 15;
  const actor = { id: `melee${i}`, targetId: target.id, x: Math.cos(a) * 10,
    z: Math.sin(a) * 10, hp: 100, faction: 'raider', radius: 0.42 };
  room.enemies.set(actor.id, actor);
  const goal = context.enemyMeleeGoalNearTarget(room, actor, target);
  assert(Math.hypot(goal.x, goal.z) > 0.8, 'never select the target centre');
}
let rows = [...room.npcCombatPositions.rows.values()];
assert.equal(rows.length, 15, 'every attacker receives a distinct intention');
for (let i = 0; i < rows.length; i++)
  for (let j = i + 1; j < rows.length; j++)
    assert(Math.hypot(rows[i].x - rows[j].x, rows[i].z - rows[j].z) >= rows[i].radius + rows[j].radius + 0.12);
const first = room.enemies.get('melee0');
const held = context.enemyMeleeGoalNearTarget(room, first, target);
room.enemies.get('melee1').dead = true;
now += 210;
const retained = context.enemyMeleeGoalNearTarget(room, first, target);
assert.equal(retained.x, held.x);
assert.equal(retained.z, held.z, 'a neighbour dying must not shuffle surviving positions');
for (let tick = 0; tick < 180; tick++) {
  now += 100;
  for (const actor of room.enemies.values()) {
    if (actor.dead) continue;
    const goal = context.enemyMeleeGoalNearTarget(room, actor, target);
    const before = { x: actor.x, z: actor.z };
    context.moveEnemyTowardsMeleeSlot(room, actor, goal, 2, 0.1, { ignoreEcologyTerritory: true });
    assert(Math.hypot(actor.x - before.x, actor.z - before.z) <= 0.201);
    assert(Math.hypot(actor.x - target.x, actor.z - target.z) >= 0.42 + 0.4 + 0.079);
  }
}
assert([...room.enemies.values()].filter(actor => !actor.dead && Math.hypot(actor.x, actor.z) < 4).length >= 10,
  'the group must actually approach its distributed positions, not just reserve them');

// Same reservations for NPC-vs-NPC combat and a physically larger boss.
const foe = { id: 'foe', x: 15, z: 0, hp: 100, radius: 1.2, faction: 'other' };
room.enemies.set(foe.id, foe);
first.targetId = ''; first.factionTargetId = foe.id; first.radius = 1.4;
const bossGoal = context.enemyFactionMeleeGoalNearTarget(room, first, foe, 3);
assert(Math.hypot(bossGoal.x - foe.x, bossGoal.z - foe.z) >= first.radius + foe.radius);

// The precise ring point shares a grid cell with the target. Visiting that
// cell's centre first collides with the player forever; finish on the point.
const contactRoom = { enemies: new Map(), enemyAiPlayers: [target] };
const close = { id: 'contact', x: 2.8, z: 0, radius: .91, hp: 100 };
contactRoom.enemies.set(close.id, close);
const contactGoal = { x: 1.5, z: 0 };
for (let tick = 0; tick < 35; tick++) {
  now += 100;
  context.moveEnemyTowardsMeleeSlot(contactRoom, close, contactGoal, 2.8, .1);
  assert(close.x >= close.radius + .4 + .079, 'last approach still respects player collision');
}
assert(Math.hypot(close.x - contactGoal.x, close.z - contactGoal.z) < .1,
  'last approach reaches the real ring point without an occupied grid-centre detour');

// An allied body blocks the actual shot predicate and candidate scoring.
room.enemies.clear(); room.npcCombatPositions = null;
const shooter = { id: 'rifle', x: 8, z: 0, targetId: target.id, range: 12, faction: 'raider', speed: 2 };
const ally = { id: 'ally', x: 4, z: 0, faction: 'raider', radius: 0.5 };
room.enemies.set(shooter.id, shooter); room.enemies.set(ally.id, ally);
assert(!context.serverNpcLineOfFireClear(room, shooter, target));
context.updateRangedNpcTacticalMovement(room, shooter, target, { ammoType: 'ammo' }, 0.1);
assert(Number.isFinite(shooter.tacticalGoalX), 'a blocked rifleman chooses a new firing position');
assert(context.serverNpcAlliedFireLaneClear(room, shooter, target, shooter.tacticalGoalX, shooter.tacticalGoalZ));
ally.dead = true;
assert(context.serverNpcLineOfFireClear(room, shooter, target));

// A completely obstructed battlefield has bounded search work and a short
// retry delay. No fallback to the shared target centre, no busy loop at 20Hz.
const oldWalk = context.isRoomWalkableWorld;
context.isRoomWalkableWorld = () => false;
shooter.tacticalGoalUntil = 0; shooter.x = 18;
let scored = 0;
const originalScore = context.scoreRangedNpcTacticalTile;
context.scoreRangedNpcTacticalTile = (...args) => { scored++; return originalScore(...args); };
context.updateRangedNpcTacticalMovement(room, shooter, target, {}, 0.1);
assert(scored <= 56 && scored > 0, 'candidate search is bounded');
const firstScored = scored;
context.updateRangedNpcTacticalMovement(room, shooter, target, {}, 0.1);
assert.equal(scored, firstScored, 'failed searches wait before retrying');
assert.equal(shooter.vx, 0);
context.isRoomWalkableWorld = oldWalk;

// Physical movement around a wall, through the production A* and collision
// adapters. A peaceful actor uses the same navigation without gaining aggro.
wall = true; room.enemies.clear(); room.enemyAiPlayers = []; room.npcCombatPositions = null;
const walker = { id: 'peaceful', x: -6, z: 0, radius: 0.42, hp: 100, aiState: 'return' };
room.enemies.set(walker.id, walker);
for (let tick = 0; tick < 150; tick++) {
  now += 100;
  const before = { x: walker.x, z: walker.z };
  context.moveEnemyTowards(room, walker, 6, 0, 2, 0.1);
  assert(walk(room, walker.x, walker.z, 0.42 * 0.92));
  assert(Math.hypot(walker.x - before.x, walker.z - before.z) <= 0.201, 'recovery never teleports');
}
assert(Math.hypot(walker.x - 6, walker.z) < 0.3, 'walker must complete the detour');
assert.equal(walker.targetId, undefined, 'navigation recovery does not invent hostility');
console.log(`NPC combat positioning OK: ${accepted} spatial claims, 15 melee guards, retained slots, large boss, allied fire lane, no-teleport detour and oscillation recovery`);
