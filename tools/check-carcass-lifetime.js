'use strict';

const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const gathering = require('../src/server/gathering');
const { config } = require('../src/server/kromka-tiers').readTieredCatalogs(path.join(__dirname, '../data'));
const source = fs.readFileSync(path.join(__dirname, '../server.js'), 'utf8');
function production(name) {
  const start = source.indexOf(`function ${name}(`), end = source.indexOf('\n}', start);
  assert(start >= 0 && end > start, `Missing production function ${name}`);
  return source.slice(start, end + 2);
}

const now = Date.now();
const room = { id: 'room', resources: new Map(), enemies: new Map(), lootBags: new Map([['bag', { hp: 1 }]]) };
const gatherers = [
  { roomId: room.id, gather: { resourceId: 'hide_beast' } },
  { roomId: room.id, gather: { resourceId: 'hide_beast' } },
  { roomId: room.id, gather: { resourceId: 'other' } }
];
const events = [];
const context = vm.createContext({
  Map, Date, Math, Number, String, KROMKA_TIER_CONFIG: config, gathering,
  CORPSE_LOOT_HOLD_MS: 45000, CORPSE_EMPTY_CLEANUP_MS: 500, CORPSE_FULL_CLEANUP_MS: 90000,
  serverNpcIsNaturalCreature: enemy => enemy.species === 'gari',
  worldToTile: () => ({ tx: 1, tz: 2 }), roomTileDims: () => ({}), serverRoomTier: () => 1,
  kromkaTiers: { enemyTier: () => 1 }, cityCritters: { hideCharges: () => 0 }, CITY_CRITTERS: {},
  players: new Map(gatherers.map((player, index) => [index, player])),
  serverEndGather: player => { player.gather = null; },
  serverSyncRetiringNpcWallets: () => true, serverRetireLocalNpcItems: () => {},
  serverBurnDiscardedNpcWallet: () => {}, markRoomEnemyStructureDirty: () => {}, WASTELAND_SIM: {},
  refreshRoomWorldState: () => events.push('world'),
  emitResourceUpdate: (_r, node) => events.push({ resource: node.id, hp: node.hp }),
  emitEnemySnapshot: () => events.push('enemies'),
  rooms: new Map([[room.id, room]]), ensureRoomWorld: () => {},
  findRoomResource: (r, data) => r.resources.get(data.id)
});
for (const name of ['roomEnemyDelete', 'serverSpawnCarcass', 'serverRemoveCarcass', 'serverTouchCorpseLootHold',
  'serverCorpseLootIsHeld', 'serverCorpseCleanupAgeMs', 'serverShouldRemoveCorpse', 'serverGatherContext'])
  vm.runInContext(production(name), context);

const enemy = { id: 'beast', species: 'gari', creatureTypeId: 'gari', dead: true, diedAt: now, looted: true };
room.rng = () => 0;
room.enemies.set(enemy.id, enemy);
const node = context.serverSpawnCarcass(room, enemy, now);
assert(node && node.hp >= 2);
assert.equal(node.expiresAt, now + 60000);
assert.equal(context.roomEnemyDelete(room, enemy.id), false, 'encounter cleanup may not remove an unskinned body early');
assert.equal(context.serverSpawnCarcass(room, enemy, now + 50000), null, 'a corpse cannot be spawned twice');
for (const at of [now + 501, now + 59000, now + 59999]) {
  context.serverTouchCorpseLootHold(enemy, 'player', at);
  assert.equal(context.serverShouldRemoveCorpse(enemy, at, room), false, 'unskinned model stays visible');
}
node.hp--;
assert.equal(context.serverShouldRemoveCorpse(enemy, now + 59999, room), false, 'partial skinning retains the body');
assert.equal(context.serverShouldRemoveCorpse(enemy, now + 60000, room), true, 'inspection cannot extend the minute');
node.hp = 0;
assert.equal(context.serverShouldRemoveCorpse(enemy, now + 10000, room), true, 'depletion permits early cleanup');
assert(context.serverRemoveCarcass(room, node, now + 10000));
assert(!room.enemies.has(enemy.id) && !room.resources.has(node.id), 'body and skin removed together');
assert.equal(gatherers[0].gather, null);
assert.equal(gatherers[1].gather, null);
assert(gatherers[2].gather, 'unrelated gathering continues');
assert.equal(room.lootBags.size, 1, 'ordinary bag loot is independent');
assert(events.some(event => event.resource === node.id && event.hp === 0));
assert(events.includes('enemies'));
assert.equal(context.serverRemoveCarcass(room, node), false, 'duplicate cleanup is harmless');

const emptyRat = { id: 'rat', species: 'gari', cityCritter: true };
assert.equal(context.serverSpawnCarcass(room, emptyRat, now), null);
assert(!emptyRat.carcassId && !emptyRat.carcassExpiresAt, 'zero hide charges never retain a model');
assert(emptyRat.carcassSpawned, 'zero charge rolls are not retried');
const human = { id: 'human', dead: true, diedAt: now, looted: true };
assert.equal(context.serverShouldRemoveCorpse(human, now + 500, room), false);
assert.equal(context.serverShouldRemoveCorpse(human, now + 501, room), true);
human.looted = false;
assert.equal(context.serverShouldRemoveCorpse(human, now + 90000, room), false);
assert.equal(context.serverShouldRemoveCorpse(human, now + 90001, room), true);
context.serverTouchCorpseLootHold(human, 'player', now + 90001);
assert.equal(context.serverShouldRemoveCorpse(human, now + 91000, room), false, 'human loot hold stays unchanged');

const expiredEnemy = { id: 'expired', dead: true, carcassId: 'hide_expired', carcassExpiresAt: Date.now() - 1 };
const expired = { id: 'hide_expired', carcass: true, carcassEnemyId: expiredEnemy.id, hp: 2, expiresAt: Date.now() - 1 };
room.enemies.set(expiredEnemy.id, expiredEnemy); room.resources.set(expired.id, expired);
const refused = context.serverGatherContext({ roomId: room.id, hp: 100 }, { id: expired.id });
assert(refused.error, 'late gather requests are refused before granting anything');
assert(!room.enemies.has(expiredEnemy.id) && !room.resources.has(expired.id));
console.log('PASS corpse lifetime: partial gathering, depletion, exact 60s deadline, late requests, observers, independent bags and human corpses');
