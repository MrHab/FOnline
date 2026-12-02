#!/usr/bin/env node
'use strict';

// Execute the production adapters and socket callbacks with real authored lab
// data and reward modules. Persistence is an isolated in-memory save image;
// this does not substitute for a connected server or Unity visual check.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const crypto = require('node:crypto');
const pveContainerActivity = require('../src/server/pve-container-activity');
const explorationCaches = require('../src/server/exploration-caches');
const rewardMarket = require('../src/server/reward-market');
const activityRewardGroups = require('../src/server/activity-reward-groups');
const { loadWorldEconomy } = require('../src/server/world-economy');
const kromkaTiers = require('../src/server/kromka-tiers');
const { normalizeLabMechanics } = require('../src/server/lab-mechanics');
const { finalizeNpcDeathState } = require('../src/server/enemy-ai');
const ROOT = path.resolve(__dirname, '..');
const source = fs.readFileSync(path.join(ROOT, 'server.js'), 'utf8');
const read = file => JSON.parse(fs.readFileSync(path.join(ROOT, file), 'utf8'));
const plain = value => JSON.parse(JSON.stringify(value));
const catalogs = kromkaTiers.readTieredCatalogs(path.join(ROOT, 'data'));
const economy = loadWorldEconomy(path.join(ROOT, 'data/kromka/economy.json'));
const expected = { coreLabSprout: 5, coreLabCircuit: 4, coreLabSpectrum: 4,
  coreLabAlloy: 5, coreLabCenterService: 5, coreLabCenterResearch: 6 };
const definitions = Object.fromEntries(Object.keys(expected)
  .map(id => [id, read(`data/locations/${id}.json`)]));
const mechanics = Object.fromEntries(read('data/kromka/territory.json').labs
  .map(row => [row.id, normalizeLabMechanics(row.mechanics)]));
const indices = { byId: Object.fromEntries(catalogs.itemCatalog.items.map(row => [row.id, row])) };
const difficulty = { id: 'medium', difficulty: 45, label: 'Средний', required: 55 };
let now = 1791890000000, saveImage, writeFailure = false, characterWriteFailure = false;
let spawnSerial = 0, snapshotCount = 0;
const players = new Map(), rooms = new Map(), notices = [];
const failures = [];
const auction = { shelves: {} }, handlers = new Map();
const clock = class extends Date { static now() { return now; } };
const context = vm.createContext({ console: { ...console, error: (...args) => {
  failures.push(args.join(' ')); console.error(...args);
} }, crypto, Object, Number, String, Array, Map,
  Set, WeakSet, Math, Date: clock, structuredClone,
  pveContainerActivity, explorationCaches, rewardMarket, activityRewardGroups, kromkaTiers,
  WORLD_ECONOMY: economy, KROMKA_TIER_CONFIG: catalogs.config, KROMKA_ITEM_INDEXES: indices,
  serverRewardBudgetPolicyReady: false,
  SERVER_ITEM_IDS: new Set(catalogs.itemCatalog.items.map(row => row.id)),
  SERVER_WEAPONS: { pistol: { ammoType: 'ammo9' } }, SERVER_BLACK_MARKET_NORMALIZED: new WeakSet(),
  SERVER_MARKET_CHARACTER_ACCOUNTS: new Map(), serverEconomicMutationFrame: {},
  serverAccountMarksActive: () => false,
  serverAfterEconomicCommit: notify => notify(),
  SERVER_LAB_MECHANICS: mechanics, WORLD_ENVIRONMENT_VERSION: 1,
  ECONOMY_RULES: { randomLootTables: false, dailyContainerRestock: false },
  LOCATIONS: definitions, rooms, players, socket: { id: 'socket-a', on: (event, callback) => handlers.set(event, callback) },
  io: { to: scope => ({ emit: (event, payload) => { notices.push({ scope, event, payload }); } }) },
  savesDb: { pveContainerActivities: pveContainerActivity.normalizeState(),
    explorationCaches: explorationCaches.normalizeState(),
    blackMarket: rewardMarket.attachCatalog(rewardMarket.normalizeState({}, economy.blackMarket), catalogs.itemCatalog.items),
    characters: {} },
  persistSaves: () => {
    if (writeFailure) throw Error('fixture write failure');
    saveImage = plain(context.savesDb);
  },
  persistActivePlayerState: player => {
    if (characterWriteFailure) throw Error('fixture character write failure');
    context.savesDb.characters[player.userId] ||= {};
    context.savesDb.characters[player.userId][player.characterId] = { state: plain(player) };
    context.persistSaves();
    return true;
  },
  persistActivePlayerStates: rows => {
    for (const player of rows) {
      context.savesDb.characters[player.userId] ||= {};
      context.savesDb.characters[player.userId][player.characterId] = { state: plain(player) };
    }
    context.persistSaves(); return true;
  },
  emitAuthoritativePlayerState: () => {},
  serverOnWorldEconomicAction: (socket, event, callback) => socket.on(event, callback),
  roomLocation: room => definitions[room.locationId],
  normalizeLocationId: id => id,
  normalizeLocationPoint: row => ({ tx: row.tx || 10, tz: row.tz || 10 }),
  locationObjectPosition: row => ({ x: row.position?.x || 0, y: row.position?.y || 0, z: row.position?.z || 0 }),
  locationTileDims: () => ({ w: 38, h: 38 }), roomTileDims: () => ({ w: 38, h: 38 }),
  tileToWorld: (tx, tz, dims) => ({ x: (tx - dims.w / 2 + .5) * 2, z: (tz - dims.h / 2 + .5) * 2 }),
  inBounds: (tx, tz, dims) => tx >= 0 && tz >= 0 && tx < dims.w && tz < dims.h,
  clamp: (value, min, max) => Math.max(min, Math.min(max, value)),
  safeName: name => name, currentGameDayIndex: () => 1,
  clearSpawnArea: () => {}, serverAttachLootBags: () => {},
  serverBaseItemId: id => id, securityDifficultyInfo: () => difficulty,
  securityContainerDifficultyInfo: () => difficulty,
  serverRoomTier: () => 1, locationPvpMode: loc => loc.pvpMode,
  refreshRoomWorldState: room => { room.worldStateDirty = true; },
  emitWorldContainersSnapshot: () => { snapshotCount += 1; },
  serverInteractionHasLineOfSight: (room, player) => player.fixtureBlocked !== true,
  serverBossLootError: () => '', syncWastelandFactionWarehouseContainer: () => false,
  publicWeaponRuntimeRecord: record => record,
  serverFactionKey: value => value, serverCombatFactionGroup: value => value,
  locationIsFactionCapital: () => false, wastelandSitesForLocation: () => [],
  authoredNpcDefaultStock: () => ({ stock: [], buyInterests: [], caps: 0 }),
  roomEnemyDelete: (room, id) => room.enemies.delete(id),
  spawnServerEnemy: (room, options) => {
    const enemy = { ...options, id: `fixture_actor_${++spawnSerial}`, dead: false,
      hp: options.hp || 100, maxHp: options.hp || 100, x: 0, z: 0 };
    room.enemies.set(enemy.id, enemy);
    return enemy;
  },
  spawnEncounterActor: (room, tx, tz, options) => context.spawnServerEnemy(room, { ...options, tx, tz }),
  findRoomSafeSpawnTile: () => ({ tx: 19, tz: 19 }),
  isEnemyStepOpen: () => true, setNpcActivityState: () => {},
  authoredGuardPost: () => null, sanitizeCharacterAppearance: value => value,
  serverNpcIsNaturalCreature: () => false, normalizeServerNaturalCreatureState: () => {},
  materializeAuthoredNpcRoutine: () => {}, serverPrepareNpcCorpseLoot: () => {},
  serverSpawnFastTravelDispatcher: () => 0, finalizeNpcDeathState,
  damRoadRiver: { profile: { locationId: 'fixture-other', schema: 'fixture' } },
  sectorTerrain: { find: () => null }, locationUsesAuthoredRuntime: () => false,
  ensureWastelandSiteResourceNodes: () => {}, ensureTierResourceNodes: () => {},
  restockRoomWorldContainersIfNeeded: () => false,
  ZONE_RUNTIME: { cityOf: () => null },
  serverAuctionStore: () => auction,
  serverBlackMarketStore: () => rewardMarket.attachCatalog(context.savesDb.blackMarket, catalogs.itemCatalog.items),
  serverMarkBlackMarketDirty: () => {},
  serverPremiumMultiplier: player => player.premium ? 1.5 : 1,
  serverTalentLevel: () => 0,
  serverPayMarketProceeds: (player, book, ownerId, marks) => {
    assert.equal(ownerId, player.characterId);
    player.inventory.silver = (player.inventory.silver || 0) + marks;
  },
  serverGrantXp: (player, xp) => { player.xp = (player.xp || 0) + xp; },
  sanitizeLootRequest: data => data.items || [],
  serverLimitItemsByCarry: (player, data, rows) => ({ items: rows.map(row => ({ ...row })), blocked: false }),
  serverOwnedItemQty: (player, id) => player.inventory[id] || 0,
  serverInventoryAdd: (player, id, qty) => { player.inventory[id] = (player.inventory[id] || 0) + qty; },
  serverRestoreWeaponRuntimeRecords: (player, records) => {
    player.weaponRecords ||= [];
    player.weaponRecords.push(...structuredClone(records));
  },
  serverSetPlayerItemCondition: (player, id, condition) => {
    player.conditions ||= {}; player.conditions[id] = condition;
  },
  sanitizeCarrySnapshot: () => {}, syncServerInventorySnapshot: player => player.inventory,
  publicAuthoritativePlayerState: player => player
});
function functionSource(name) {
  const start = source.indexOf(`function ${name}(`);
  assert(start >= 0, `Production function ${name} is unavailable`);
  const end = source.indexOf('\n}', start);
  assert(end >= 0, `Production function ${name} is not terminated`);
  return source.slice(start, end + 2);
}
for (const name of [
  'serverReplacePlayerInventory', 'serverWithItemBasis', 'serverItemBasisActive',
  'locationDefinitionObjectTags', 'locationDefinitionObjectEntity', 'locationDefinitionObjectRole',
  'locationDefinitionObjectModel', 'locationDefinitionObjectIsNpc', 'locationDefinitionObjectIsTrader',
  'authoredNpcTypeIndex', 'authoredNpcVisual', 'authoredNpcCanDialogue', 'authoredNpcDefaultFaction',
  'authoredNpcDefaultHostility', 'authoredNpcDefaultRole', 'authoredNpcStationary',
  'authoredNpcMatchesWastelandOwner', 'spawnAuthoredLocationActors',
  'rollWorldContainerLootServer', 'serverLootRowsForTier', 'spawnRoomWorldContainers',
  'serverLabMechanicsForRoom', 'serverEnsureLabGuard', 'serverEnsurePveContainerActivity',
  'serverRecordPveContainerDefeat', 'serverFinalizeNpcDeathState', 'ensureRoomWorld',
  'serverActivityRewardParticipants', 'serverPveBalanceEventId', 'serverPveBalanceCharacterOwner',
  'serverPveBalanceCash', 'serverSettlePveBalance', 'serverSettleLabCompletionBalance',
  'serverExplorationOwner', 'serverPlayerWorldContainer', 'serverViewerWorldContainers',
  'serverExplorationAccessError', 'serverCommitExplorationTransaction', 'applyContainerProgressionLoot',
  'serverOpenExplorationCache', 'serverLootExplorationCache', 'publicWorldContainer'
]) vm.runInContext(functionSource(name), context);
for (const event of ['openWorldContainer', 'lootWorldContainer']) {
  let start = source.indexOf(`  socket.on('${event}',`);
  if (start < 0) start = source.indexOf(`  serverOnWorldEconomicAction(socket, '${event}',`);
  const end = source.indexOf('\n  });', start);
  assert(start >= 0 && end > start, `Production handler ${event} is unavailable`);
  vm.runInContext(source.slice(start, end + '\n  });'.length), context);
}
function makeRoom(locationId, suffix = '') {
  const room = { id: `${locationId}${suffix}`, locationId, enemies: new Map(), containers: new Map(),
    resources: new Map(), sockets: new Set(['socket-a', 'socket-b']),
    worldReady: true, environmentVersion: 1, rng: () => .5 };
  rooms.set(room.id, room);
  context.spawnRoomWorldContainers(room, { silent: true });
  room.containers.values().next().value.loot.push({ id: 'silver', qty: 100 });
  context.spawnAuthoredLocationActors(room, definitions[locationId]);
  context.serverEnsureLabGuard(room, mechanics[locationId]);
  return room;
}
function playerIn(room, characterId = 'character-a') {
  const userId = `user-${characterId}`;
  const old = context.savesDb.characters[userId]?.[characterId]?.state;
  const player = { id: characterId === 'character-a' ? 'socket-a' : 'socket-b',
    userId, characterId, roomId: room.id, locationId: room.locationId, x: 0, z: 0,
    inventory: plain(old?.inventory || {}), xp: 0, dead: false };
  context.savesDb.characters[userId] ||= {};
  context.savesDb.characters[userId][characterId] ||= { state: plain(player) };
  players.set(player.id, player);
  return player;
}
function invoke(event, player, data) {
  context.socket.id = player.id;
  let response;
  handlers.get(event)(data, value => { response = value; });
  assert(response, `No ${event} acknowledgement`);
  return response;
}
function defeat(room, enemy, contributions = { 'character-a': { damage: 1 } }) {
  enemy.rewardContributions = contributions;
  now += 10;
  context.serverFinalizeNpcDeathState(enemy, now);
  assert.equal(enemy.dead, true);
  assert.equal(enemy.hp, 0);
}
function restartState() {
  assert(saveImage, 'No committed save image');
  context.savesDb = plain(saveImage);
  context.savesDb.pveContainerActivities = pveContainerActivity.normalizeState(context.savesDb.pveContainerActivities);
  context.savesDb.explorationCaches = explorationCaches.normalizeState(context.savesDb.explorationCaches);
  context.savesDb.blackMarket = rewardMarket.attachCatalog(
    rewardMarket.normalizeState(context.savesDb.blackMarket, economy.blackMarket), catalogs.itemCatalog.items);
}

// Each room is black PvP but the reward gate is its authored PvE clearance.
for (const [locationId, count] of Object.entries(expected)) {
  const room = makeRoom(locationId), player = playerIn(room);
  const activity = context.serverEnsurePveContainerActivity(room, now);
  const hostiles = definitions[locationId].objects.filter(row => context.locationDefinitionObjectIsNpc(row)
    && context.locationDefinitionObjectEntity(row).hostileToPlayer === true);
  assert.equal(hostiles.length, count, `${locationId}: authored guard count changed`);
  assert.equal(definitions[locationId].pvpMode, 'pvpBlack');
  assert.equal(activity.requiredIds.length, count + (mechanics[locationId]?.guard ? 1 : 0));
  for (const row of hostiles) assert([...room.enemies.values()]
    .some(enemy => enemy.authoredLocationObjectId === row.id), `${locationId}/${row.id}: stable actor ID is missing`);
  const template = room.containers.values().next().value;
  assert.equal(template.rewardGate, 'locationClear');
  assert.equal(context.serverPlayerWorldContainer(player, room, template.id), null);
  assert.equal(context.serverViewerWorldContainers(room, player).length, 0);
  for (const event of ['openWorldContainer', 'lootWorldContainer']) {
    assert.equal(invoke(event, player, { id: template.id, mode: 'all',
      completedAt: now, participantIds: [player.characterId], rewardGate: '' }).ok, false,
    `${locationId}: client fields bypassed ${event} clearance`);
  }
  const first = [...room.enemies.values()].find(enemy => enemy.authoredLocationObjectId === hostiles[0].id);
  defeat(room, first, { 'character-a': { damage: 1 }, 'zero-damage': { damage: 0 } });
  const firstId = first.authoredLocationObjectId;
  room.enemies.delete(first.id);
  const beforeRestart = plain(context.serverEnsurePveContainerActivity(room, now));
  assert.deepEqual(beforeRestart.defeatedIds, [firstId]);
  assert.deepEqual(beforeRestart.participantIds, ['character-a']);
  restartState();
  const restoredRoom = makeRoom(locationId);
  player.roomId = restoredRoom.id;
  assert(![...restoredRoom.enemies.values()].some(enemy => enemy.authoredLocationObjectId === firstId),
    `${locationId}: deleted corpse respawned after restart`);
  assert.deepEqual(plain(context.serverEnsurePveContainerActivity(restoredRoom, now)), beforeRestart);
  const same = context.serverEnsurePveContainerActivity(restoredRoom, now);
  context.ensureRoomWorld(restoredRoom);
  assert.equal(context.serverEnsurePveContainerActivity(restoredRoom, now), same,
    `${locationId}: join/resync renewed the partial activity`);
  for (const enemy of [...restoredRoom.enemies.values()].filter(enemy => enemy.labGuard
    || beforeRestart.requiredIds.includes(enemy.authoredLocationObjectId))) {
    assert.equal(context.serverPlayerWorldContainer(player, restoredRoom, template.id), null,
      `${locationId}: reward appeared while an actual required defender remained`);
    defeat(restoredRoom, enemy, {});
  }
  const completed = context.serverEnsurePveContainerActivity(restoredRoom, now);
  assert(pveContainerActivity.canClaim(completed), `${locationId}: all actual guards did not grant clearance`);
  assert.equal(completed.participantIds.length, 1, 'NPC-assisted kills duplicated human participation');
  assert(player.inventory.silver > 0, 'Actual lab clearance did not pay currency before chest opening');
  assert(context.serverPlayerWorldContainer(player, restoredRoom, template.id));
  assert.equal(context.serverViewerWorldContainers(restoredRoom, player).length, room.containers.size);
  if (mechanics[locationId]?.guard) {
    for (const [id, enemy] of restoredRoom.enemies) if (enemy.labGuard) restoredRoom.enemies.delete(id);
    restoredRoom.labGuardSpawned = false;
    assert.equal(context.serverEnsureLabGuard(restoredRoom, mechanics[locationId]), false,
      'A defeated machine respawned during the same cycle');
  }
}
console.log('PASS six authored labs, actual NPC adapters and death hook, partial restart restoration, black-zone PvE gating and machine guard');

const npcOnly = makeRoom('coreLabSprout', ':npc-only');
const observer = playerIn(npcOnly);
for (const enemy of npcOnly.enemies.values()) defeat(npcOnly, enemy, {});
assert(pveContainerActivity.canClaim(context.serverEnsurePveContainerActivity(npcOnly, now)));
assert.equal(context.serverViewerWorldContainers(npcOnly, observer).length, 0,
  'NPC-only clearance exposed a reward without player participation');
assert.equal(invoke('openWorldContainer', observer,
  { id: npcOnly.containers.values().next().value.id }).ok, false);

const shared = rooms.get('coreLabCenterService');
const a = playerIn(shared), b = playerIn(shared, 'character-b');
const template = [...shared.containers.values()].find(row => !row.locked && !row.terminalLocked);
assert(template, 'No authored unlocked laboratory reward');
a.x = b.x = template.x; a.z = b.z = template.z;
const descriptorA = context.serverPlayerWorldContainer(a, shared, template.id);
const descriptorB = context.serverPlayerWorldContainer(b, shared, template.id);
assert.equal(descriptorA.cacheOwnerId, descriptorB.cacheOwnerId);
assert.equal(descriptorA.cacheJournalDefId, descriptorB.cacheJournalDefId,
  'A shared PvE chest created separate copies per character');
const originalLoot = plain(template.loot);
const weaponRecords = [
  { id: 'weapon_fixture_a', baseId: 'pistol', condition: 100, loaded: 3,
    weaponMods: { optic: 'fixture-a' }, createdAt: now },
  { id: 'weapon_fixture_b', baseId: 'pistol', condition: 100, loaded: 6,
    weaponMods: { optic: 'fixture-b' }, createdAt: now }
];
template.loot.push({ id: 'medkit', qty: 2 }, { id: 'pistol', qty: 2 }, { id: 'silver', qty: 100 });
rewardMarket.bootstrap(context.savesDb.blackMarket, economy.blackMarket,
  [{ id: 'medkit', qty: 2 }, { id: 'pistol', qty: 2, records: weaponRecords }], 'pve-check', now);
const issuedBefore = context.savesDb.blackMarket.metrics.issued;
const openedA = invoke('openWorldContainer', a, { id: template.id });
assert.equal(openedA.ok, true, JSON.stringify(openedA));
assert.equal(openedA.container.loot.find(row => row.id === 'medkit')?.qty, 2);
assert.equal(context.savesDb.blackMarket.stock.medkit, undefined, 'Manufactured loot did not leave shared stock');
assert.equal(context.savesDb.blackMarket.stock.pistol, undefined);
const issuedOnce = context.savesDb.blackMarket.metrics.issued;
assert.equal(issuedOnce, issuedBefore, 'Opening minted or paid completion currency again');
const openedB = invoke('openWorldContainer', b, { id: template.id });
assert.equal(openedB.ok, true);
assert.deepEqual(plain(openedB.container.loot), plain(openedA.container.loot));
assert.equal(context.savesDb.blackMarket.metrics.issued, issuedOnce, 'A second character repeated the reward settlement');
assert.equal(b.inventory.silver || 0, 0);

const single = openedA.container.loot.find(row => row.id === 'pistol');
assert(single, 'No partial reward fixture');
const partial = invoke('lootWorldContainer', a, { id: template.id, items: [{ id: single.id, qty: 1 }] });
assert.equal(partial.ok, true);
assert.equal(partial.removed, false);
assert.deepEqual(a.weaponRecords, [weaponRecords[0]],
  'First partial withdrawal did not pass the first exact instance to runtime restoration');
const remaining = plain(partial.container.loot);
assert.deepEqual(plain(invoke('openWorldContainer', b, { id: template.id }).container.loot), remaining,
  'The second character saw unspent original contents');
restartState();
const rebuilt = makeRoom('coreLabCenterService');
a.roomId = b.roomId = rebuilt.id;
assert.deepEqual(plain(invoke('openWorldContainer', b, { id: template.id }).container.loot), remaining,
  'Restart or authored reconstruction renewed partial reward contents');
assert.equal(context.savesDb.blackMarket.metrics.issued, issuedOnce);
const claimed = invoke('lootWorldContainer', b, { id: template.id, mode: 'all' });
assert.equal(claimed.ok, true);
assert.equal(claimed.removed, true);
for (const player of [a, b]) {
  assert.equal(context.serverPlayerWorldContainer(player, rebuilt, template.id), null);
  assert.equal(invoke('openWorldContainer', player, { id: template.id }).ok, false);
  assert.equal(invoke('lootWorldContainer', player, { id: template.id, mode: 'all' }).ok, false);
}
assert.equal((a.inventory.medkit || 0) + (b.inventory.medkit || 0), 2,
  'Shared manufactured reward was duplicated during partial withdrawal/restart');
assert.equal((a.inventory.pistol || 0) + (b.inventory.pistol || 0), 2);
assert.deepEqual(b.weaponRecords, [weaponRecords[1]],
  'Restart lost or duplicated the remaining weapon instance, magazine or modifications');
console.log('PASS shared physical journal, one settlement, finite warehouse, partial withdrawal/restart, and endpoint rejection after claim');

const cycle = context.serverEnsurePveContainerActivity(rebuilt, now);
const neutral = { id: 'neutral-fixture', authoredLocationId: rebuilt.locationId,
  authoredLocationObjectId: 'neutral-fixture', hostileToPlayer: false, hp: 100, dead: false };
definitions[rebuilt.locationId].objects.push({ id: neutral.authoredLocationObjectId,
  model: 'wastelandSettler', entity: { kind: 'npc', hostileToPlayer: false } });
rebuilt.enemies.set(neutral.id, neutral);
const oldBodies = [...rebuilt.enemies.keys()].filter(id => id !== neutral.id);
assert.equal(cycle.cycle, 1);
now = cycle.resetAt - 1;
context.ensureRoomWorld(rebuilt);
assert.equal(context.serverEnsurePveContainerActivity(rebuilt, now).cycle, 1);
now += 1;
context.ensureRoomWorld(rebuilt);
const renewed = context.serverEnsurePveContainerActivity(rebuilt, now);
assert.equal(renewed.cycle, 2);
assert.notEqual(renewed.eventId, cycle.eventId);
assert.equal(rebuilt.enemies.get(neutral.id), neutral, 'New cycle replaced a neutral actor');
assert(oldBodies.every(id => !rebuilt.enemies.has(id)), 'Old hostile actors survived the new cycle');
assert.equal([...rebuilt.enemies.values()].filter(row => row.hostileToPlayer).length, expected.coreLabCenterService);
assert.equal(context.serverPlayerWorldContainer(a, rebuilt, template.id), null,
  'An old reward receipt unlocked the new cycle before its clearance');
for (const enemy of [...rebuilt.enemies.values()].filter(row => row.hostileToPlayer)) defeat(rebuilt, enemy);
const fresh = context.serverPlayerWorldContainer(a, rebuilt, template.id);
assert(fresh);
assert.notEqual(fresh.cacheJournalDefId, descriptorA.cacheJournalDefId);
const freshOpen = invoke('openWorldContainer', a, { id: template.id });
assert.equal(freshOpen.ok, true, JSON.stringify(freshOpen));
assert.deepEqual(plain(freshOpen.container.loot), originalLoot.filter(row => row.id !== 'silver'),
  'New cycle reused the previous partial manufactured stock or journal');

const circuit = rooms.get('coreLabCircuit');
const circuitCycle = context.serverEnsurePveContainerActivity(circuit, now);
now = Math.max(now, circuitCycle.resetAt);
context.ensureRoomWorld(circuit);
assert.equal([...circuit.enemies.values()].filter(row => row.labGuard && !row.dead).length, 1,
  'A new circuit cycle did not respawn exactly one live machine guard');
assert.equal(context.serverEnsurePveContainerActivity(circuit, now).defeatedIds.length, 0);
console.log('PASS timed new cycles, fresh journal identities, hostile-only respawn and machine guard reset');

const failRoom = makeRoom('coreLabSpectrum', ':write-failure');
const failEnemy = [...failRoom.enemies.values()][0];
const savedActivity = context.savesDb.pveContainerActivities;
writeFailure = true;
defeat(failRoom, failEnemy);
writeFailure = false;
assert.equal(context.savesDb.pveContainerActivities, savedActivity,
  'Failed save left uncommitted PvE progression active in memory');
assert.equal(failRoom.pvePendingDefeats.size, 1, 'Uncommitted death was not retained for a durable retry');
const retried = context.serverEnsurePveContainerActivity(failRoom, now);
assert(retried.defeatedIds.includes(failEnemy.authoredLocationObjectId),
  'A legitimate death was lost after persistence became available');
assert.equal(failRoom.pvePendingDefeats.size, 0);
const remainingDefenders = [...failRoom.enemies.values()].filter(enemy => !enemy.dead);
for (const enemy of remainingDefenders.slice(0, -1)) defeat(failRoom, enemy);
const last = remainingDefenders.at(-1);
const beforeLast = context.savesDb.pveContainerActivities;
const snapshotBeforeRetry = snapshotCount;
writeFailure = true;
defeat(failRoom, last);
assert.equal(context.savesDb.pveContainerActivities, beforeLast);
assert.equal(pveContainerActivity.canClaim(context.serverEnsurePveContainerActivity(failRoom, now)), false,
  'A failed final receipt still unlocked the completed reward');
const blockedPlayer = playerIn(failRoom);
assert.equal(invoke('openWorldContainer', blockedPlayer,
  { id: failRoom.containers.values().next().value.id }).ok, false,
  'An endpoint paid a reward before the final receipt was saved');
writeFailure = false;
assert(pveContainerActivity.canClaim(context.serverEnsurePveContainerActivity(failRoom, now)),
  'Retry did not restore completion after the final legitimate death');
assert.equal(failRoom.pvePendingDefeats.size, 0);
assert(snapshotCount > snapshotBeforeRetry, 'Successful completion retry did not refresh visible containers');
const beforeCreationFailure = context.savesDb.pveContainerActivities;
const absentRoom = { id: 'coreLabAlloy:failed-create', locationId: 'coreLabAlloy' };
writeFailure = true;
assert.throws(() => context.serverEnsurePveContainerActivity(absentRoom, now), /fixture write failure/);
writeFailure = false;
assert.equal(context.savesDb.pveContainerActivities, beforeCreationFailure,
  'Failed activity creation was retained despite no durable save');

players.set(a.id, a);
const failureDescriptor = context.serverPlayerWorldContainer(a, rebuilt, fresh.id);
assert(failureDescriptor, 'The rollback scenario must use an accessible, opened reward');
const beforeWithdrawal = plain({ caches: context.savesDb.explorationCaches, inventory: a.inventory });
characterWriteFailure = true;
const failedTake = invoke('lootWorldContainer', a, { id: fresh.id, mode: 'all' });
characterWriteFailure = false;
assert.equal(failedTake.ok, false);
assert.equal(failedTake.error, 'Не удалось сохранить обыск тайника.',
  'The scenario failed before reaching the actual withdrawal transaction');
assert.deepEqual(plain({ caches: context.savesDb.explorationCaches, inventory: a.inventory }), beforeWithdrawal,
  'Failed withdrawal consumed shared loot or changed the live player');
a.fixtureBlocked = true;
assert(context.serverExplorationAccessError(a, rebuilt, failureDescriptor));
a.fixtureBlocked = false;
a.x = failureDescriptor.x + 4;
assert(context.serverExplorationAccessError(a, rebuilt, failureDescriptor));
assert(snapshotCount > 0 && notices.some(row => row.event === 'systemNotice'));
const expectedFailures = new Set([
  'PvE clearance persistence failed: fixture write failure',
  'Exploration cache withdrawal failed: fixture character write failure'
]);
assert(failures.every(message => expectedFailures.has(message)),
  `A fixture dependency failure masked an injected transaction failure: ${failures.join('; ')}`);
console.log('PvE container server checks passed: real authored adapters, death hook and socket handlers; durable clearance/remaining stock, shared journal, cooldown respawns, transactional failures and access limits.');
