#!/usr/bin/env node
'use strict';

// Execute the production event/container socket adapters, reward warehouse,
// character write rollback and atomic save store. Time and room geometry are
// controlled fixtures; this is not a concurrent-player or Unity visual test.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const vm = require('node:vm');
const crypto = require('node:crypto');
const { performance } = require('node:perf_hooks');
const publicEvents = require('../src/server/public-events');
const explorationCaches = require('../src/server/exploration-caches');
const rewardMarket = require('../src/server/reward-market');
const activityRewardGroups = require('../src/server/activity-reward-groups');
const { loadWorldEconomy } = require('../src/server/world-economy');
const { readTieredCatalogs } = require('../src/server/kromka-tiers');
const { createKromkaStateStore } = require('../src/server/kromka-state-store');
const ROOT = path.resolve(__dirname, '..');
const source = fs.readFileSync(path.join(ROOT, 'server.js'), 'utf8');
const catalog = publicEvents.normalizePublicEventCatalog(JSON.parse(fs.readFileSync(
  path.join(ROOT, 'data', 'kromka', 'public-events.json'), 'utf8')));
const economy = loadWorldEconomy(path.join(ROOT, 'data', 'kromka', 'economy.json'));
const items = readTieredCatalogs(path.join(ROOT, 'data')).itemCatalog.items;
const plain = value => JSON.parse(JSON.stringify(value));
const TEMP_PREFIX = 'kromka-event-container-rewards-';
const tempRoot = path.resolve(os.tmpdir());
const scratch = fs.mkdtempSync(path.join(tempRoot, TEMP_PREFIX));
const savesFile = path.join(scratch, 'saves.json');
const journalFile = path.join(scratch, '.kromka-state-transaction.json');
const usersFile = path.join(scratch, 'users.json');
let now = 1791900000000, rejectWrite = false, snapshotCount = 0, scheduledWrites = 0;
const players = new Map(), rooms = new Map(), handlers = new Map();
const difficulties = { id: 'veryEasy', difficulty: 10, label: 'Лёгкий', required: 0 };
const clock = class extends Date { static now() { return now; } };
const auction = { shelves: {} };
const location = { id: 'eventContainerArena', safe: false, pvpMode: 'pvp', tier: 3,
  map: { width: 320, depth: 320 }, spawn: { tx: 80, tz: 80 }, zone: { eventAnchors: [{ tx: 80, tz: 80 }] } };
const fileSystem = { ...fs, writeFileSync: (...args) => {
  if (rejectWrite === true) throw Error('fixture atomic write rejected before journal publication');
  if (rejectWrite === 'save' && args[0] === `${savesFile}.tmp`)
    throw Error('fixture save write rejected after journal publication');
  return fs.writeFileSync(...args);
} };
const context = vm.createContext({
  console, crypto, performance, fs: fileSystem, path, Object, Number, String, Array, Map, Set, WeakSet,
  Math, Date: clock, structuredClone, explorationCaches, rewardMarket, activityRewardGroups,
  ...publicEvents, KROMKA_PUBLIC_EVENT_CATALOG: catalog, WORLD_ECONOMY: economy,
  SERVER_ITEM_IDS: new Set(items.map(row => row.id)), SERVER_WEAPONS: {},
  SERVER_BLACK_MARKET_NORMALIZED: new WeakSet(),
  SERVER_MARKET_CHARACTER_ACCOUNTS: new Map(),
  SERVER_DEFERRED_PLOT_PAYOUTS: new WeakMap(), SERVER_DEFERRED_PLOT_PAYERS: new WeakMap(),
  SERVER_PENDING_PLAYER_PERSISTENCE: new Set(),
  serverMonetaryReady: false, serverMonetaryAuditAt: 0,
  serverWorldPersistenceReady: false, serverEconomicMutationFrame: null,
  serverRewardBudgetPolicyReady: false,
  serverEcologyPersistenceReady: false, serverEcologyPersistenceRequested: false,
  dangerEcologyState: null,
  WASTELAND_SIM: { deferredPersistenceRequestSequence: () => 0,
    withDeferredPersistence: callback => callback(), persistenceSnapshot: () => null },
  // These scenarios cover container transactions; the production economic
  // socket frame and its real world writer are covered by the completion test.
  serverOnWorldEconomicAction: (socket, event, callback) => socket.on(event, callback),
  players, rooms, PUBLIC_EVENT_SITE_RADIUS_M: 48,
  LOCATIONS: { [location.id]: location },
  savesDb: { publicEvents: publicEvents.normalizePublicEventStore(),
    explorationCaches: explorationCaches.normalizeState(), characters: {},
    blackMarket: rewardMarket.attachCatalog(rewardMarket.normalizeState({ treasury: 1000,
      stock: { ammo9: [{ c: 100, qty: 2, t: now, source: 'finite_fixture' }] }
    }, economy.blackMarket, now), items) },
  socket: { id: 'socket-a', on: (event, handler) => handlers.set(event, handler) },
  io: { to: () => ({ emit: () => {} }) },
  ensureRoomWorld: () => {},
  ensureZoneLocation: id => id === location.id ? location : null,
  ecologyHash01: () => .5,
  roomLocation: () => location, roomTileDims: () => ({ w: 160, h: 160 }),
  findRoomSafeSpawnTile: (_room, tx, tz) => ({ tx, tz }),
  tileToWorld: (tx, tz, dims) => ({ x: (tx - dims.w / 2 + .5) * 2, z: (tz - dims.h / 2 + .5) * 2 }),
  securityDifficultyInfo: () => difficulties, securityContainerDifficultyInfo: () => difficulties,
  safeName: value => value, currentGameDayIndex: () => 1,
  refreshRoomWorldState: room => { room.worldStateDirty = true; },
  emitWorldContainersSnapshot: () => { snapshotCount++; },
  livePlayersInRoom: room => [...players.values()].filter(player => player.roomId === room.id),
  serverPlayersAllied: (a, b) => a.party && a.party === b.party,
  scheduleServerPublicEventPersist: () => { scheduledWrites++; },
  serverEmitPublicEventState: () => {},
  serverPublicEventPayload: event => plain(event),
  serverPublicEventNear: room => Object.values(context.savesDb.publicEvents.events)
    .find(event => event.roomId === room.id && event.status !== 'expired'),
  serverInteractionHasLineOfSight: (_room, player) => !player.fixtureBlocked,
  syncWastelandFactionWarehouseContainer: () => false,
  publicWeaponRuntimeRecord: value => value,
  ZONE_RUNTIME: { cityOf: () => null },
  serverAuctionStore: () => auction,
  serverBlackMarketStore: () => rewardMarket.attachCatalog(context.savesDb.blackMarket, items),
  serverMarkBlackMarketDirty: () => {},
  serverRoomTier: () => 3, locationPvpMode: () => location.pvpMode,
  serverPremiumMultiplier: player => player.premium ? 1.5 : 1,
  serverPayMarketProceeds: (player, book, ownerId, marks) => {
    assert.equal(player.characterId, ownerId);
    player.inventory.silver = (player.inventory.silver || 0) + marks;
  },
  serverGrantXp: (player, xp) => { player.xp = (player.xp || 0) + xp; },
  sanitizeLootRequest: data => data.requested || [],
  serverLimitItemsByCarry: (_player, _data, rows) => ({ items: plain(rows), blocked: false }),
  serverOwnedItemQty: (player, id) => player.inventory[id] || 0,
  serverInventoryAdd: (player, id, qty) => { player.inventory[id] = (player.inventory[id] || 0) + qty; },
  serverRestoreWeaponRuntimeRecords: (player, records) => {
    player.weaponRecords ||= []; player.weaponRecords.push(...structuredClone(records));
  },
  serverSetPlayerItemCondition: (player, id, condition) => {
    player.conditions ||= {}; player.conditions[id] = condition;
  },
  sanitizeCarrySnapshot: () => {}, syncServerInventorySnapshot: player => player.inventory,
  publicAuthoritativePlayerState: player => player,
  emitAuthoritativePlayerState: () => {},
  normalizeCharacterId: value => String(value || ''),
  ensureUserCharacterStore: userId => context.savesDb.characters[userId] ||= {},
  serverAccountMarksActive: () => false,
  mergeAuthoritativeCharacterState: (_previous, _client, player) => structuredClone(player),
  summarizeState: state => ({ characterId: state.characterId, locationId: state.locationId }),
  activePlayerPersistenceMetrics: { writeAttempts: 0, rowsStaged: 0, coalescedWritesAvoided: 0,
    writeTotalMs: 0, writeMaxMs: 0, writeFailures: 0 },
  rollWorldContainerLootServer: (_room, definition) => structuredClone(definition.loot)
});
function functionSource(name) {
  const start = source.indexOf(`function ${name}(`), end = source.indexOf('\n}', start);
  assert(start >= 0 && end > start, `Production function ${name} is unavailable`);
  return source.slice(start, end + 2);
}
for (const name of ['serverItemBasisActive', 'serverWithItemBasis',
  'writeJsonAtomic', 'persistSaves', 'persistActivePlayerStates', 'persistActivePlayerState',
  'serverRequireStateRecovery', 'serverQueueEconomicParticipants', 'serverAfterEconomicCommit',
  'serverRunWorldEconomicMutation', 'serverActivityRewardParticipants',
  'serverPveBalanceEventId', 'serverPveBalanceCharacterOwner', 'serverPveBalanceCash',
  'serverSettlePveBalance', 'serverSettlePublicEventBalance',
  'serverPublicEventStore', 'serverPublicEventById', 'serverPublicEventAnchor', 'serverPublicEventChestId',
  'serverPublicEventChestContainer', 'serverSpawnPublicEventChest', 'serverAdvanceChestOpening',
  'serverPublicEventChestError', 'serverExplorationOwner', 'serverPlayerWorldContainer',
  'serverViewerWorldContainers', 'serverExplorationAccessError', 'serverCommitExplorationTransaction',
  'serverOpenExplorationCache', 'serverExplorationSecurityAction', 'serverLootExplorationCache',
  'publicWorldContainer']) vm.runInContext(functionSource(name), context);
context.KROMKA_STATE_STORE = createKromkaStateStore({ fs: fileSystem, writeJsonAtomic: context.writeJsonAtomic,
  journalFile, usersFile, savesFile });
for (const event of ['publicEventAction', 'openWorldContainer', 'lootWorldContainer', 'pickLock', 'hackTerminal']) {
  let start = source.indexOf(`  socket.on('${event}',`);
  if (start < 0) start = source.indexOf(`  serverOnWorldEconomicAction(socket, '${event}',`);
  const end = source.indexOf('\n  });', start);
  assert(start >= 0 && end > start, `Production callback ${event} is unavailable`);
  vm.runInContext(source.slice(start, end + '\n  });'.length), context);
}
function invoke(event, player, data = {}) {
  context.socket.id = player.id;
  let response;
  handlers.get(event)(data, result => { response = result; });
  assert(response, `Missing ${event} acknowledgement`);
  return response;
}
function makeRoom() {
  const room = { id: location.id, locationId: location.id, enemies: new Map(),
    containers: new Map(), sockets: new Set(['socket-a', 'socket-b']) };
  rooms.set(room.id, room);
  return room;
}
function makePlayer(id, characterId, x = 1) {
  const player = { id, userId: `user-${characterId}`, characterId, name: characterId,
    roomId: location.id, locationId: location.id, x, z: 1, hp: 100, dead: false,
    inventory: {}, xp: 0, lastVisitedSettlementId: 'settlement' };
  players.set(id, player);
  context.ensureUserCharacterStore(player.userId)[characterId] = { state: structuredClone(player), updatedAt: now };
  return player;
}
function makeEvent(id) {
  const event = publicEvents.createPublicEvent(catalog.byId.raider_base, { id, now, rules: catalog.rules, random: () => .5 });
  event.roomId = location.id;
  context.savesDb.publicEvents.events[id] = event;
  return event;
}
function getEntry(event) {
  return explorationCaches.getEntry(context.savesDb.explorationCaches, `event:${event.id}`,
    location.id, `${event.id}:event_chest`);
}
function view(player, room, event) {
  return context.serverPlayerWorldContainer(player, room, context.serverPublicEventChestId(event));
}
function restart() {
  context.savesDb = JSON.parse(fs.readFileSync(savesFile, 'utf8'));
  context.savesDb.publicEvents = publicEvents.normalizePublicEventStore(context.savesDb.publicEvents);
  context.savesDb.explorationCaches = explorationCaches.normalizeState(context.savesDb.explorationCaches);
  context.savesDb.blackMarket = rewardMarket.attachCatalog(rewardMarket.normalizeState(
    context.savesDb.blackMarket, economy.blackMarket, now), items);
  for (const [id, player] of players) {
    const row = context.savesDb.characters[player.userId][player.characterId];
    if (row) players.set(id, structuredClone(row.state));
  }
  return makeRoom();
}

try {
  let room = makeRoom(), a = makePlayer('socket-a', 'character-a'), b = makePlayer('socket-b', 'character-b', 100);
  let event = makeEvent('pubev_reward_fixture_1');
  const id = context.serverPublicEventChestId(event);
  const raw = context.serverSpawnPublicEventChest(room, event, now);
  assert(raw, 'Production chest creation failed');
  context.persistSaves();
  const initial = plain(context.savesDb);
  assert.equal(view(a, room, event), null, 'Reward appeared before PvE clearance');
  for (const endpoint of ['openWorldContainer', 'lootWorldContainer', 'pickLock', 'hackTerminal']) {
    assert.equal(invoke(endpoint, a, { id, mode: 'all', cleared: true, progressMs: 8000 }).ok, false,
      `A forged ${endpoint} payload bypassed PvE clearance`);
  }
  assert.deepEqual(plain(context.savesDb), initial, 'Rejected access changed the reward or claim');
  assert(publicEvents.notePublicEventCleared(event, catalog.rules, now, () => 0));
  event.rewardContributions = { [a.characterId]: 1 };
  context.serverSettlePublicEventBalance(room, event, now);
  assert(a.inventory.silver > 0, 'Currency was not paid immediately at clearance');
  assert.equal(invoke('publicEventAction', a, { action: 'open' }).ok, false, 'The post-clear delay was bypassed');
  assert.equal(invoke('openWorldContainer', a, { id }).ok, false);
  assert.equal(event.chest.claimedBy, '');
  now = event.chest.opensAt + 1;
  assert(invoke('publicEventAction', a, { action: 'open' }).ok);
  assert.equal(event.chest.opening.progressMs, 0);
  assert.equal(invoke('openWorldContainer', a, { id, progressMs: 8000 }).ok, false, 'Client progress claimed the chest');
  for (const endpoint of ['pickLock', 'hackTerminal']) {
    assert.equal(invoke(endpoint, a, { id }).ok, false, `${endpoint} claimed an event chest without reward settlement`);
  }
  assert.equal(event.chest.claimedBy, '');
  now += 2000; context.serverAdvanceChestOpening(room, event, now);
  assert.equal(event.chest.opening.progressMs, 2000);
  b.x = 1;
  now += 3000; context.serverAdvanceChestOpening(room, event, now);
  assert.equal(event.chest.opening.progressMs, 2000, 'A contested chest continued opening');
  b.x = 100;
  now += 5999; context.serverAdvanceChestOpening(room, event, now);
  assert.equal(event.chest.opening.progressMs, 7999);
  assert.equal(invoke('openWorldContainer', a, { id }).ok, false, 'Claim succeeded a millisecond before the full channel');
  now += 1; context.serverAdvanceChestOpening(room, event, now);
  assert.equal(event.chest.opening.progressMs, 8000);
  context.persistSaves();
  const beforeFailure = plain(context.savesDb), playerBefore = plain(a), chestBefore = plain(event.chest);
  const diskBefore = fs.readFileSync(savesFile, 'utf8'), shelvesBefore = plain(auction.shelves);
  rejectWrite = true;
  assert.equal(invoke('openWorldContainer', a, { id }).ok, false, 'A rejected durable write reported a successful claim');
  rejectWrite = false;
  assert.deepEqual(plain(context.savesDb), beforeFailure, 'Failed first claim changed warehouse, journal, event or saved character');
  assert.deepEqual(plain(a), playerBefore, 'Failed first claim paid the live player');
  assert.deepEqual(plain(event.chest), chestBefore, 'Failed first claim consumed its opening and ownership');
  assert.deepEqual(plain(auction.shelves), shelvesBefore);
  assert.equal(fs.readFileSync(savesFile, 'utf8'), diskBefore, 'Failed first claim changed the durable save');
  assert.equal(fs.existsSync(journalFile), false, 'Rejected prepublication write left a recoverable partial claim');
  assert.equal(context.activePlayerPersistenceMetrics.writeFailures, 1, 'Actual character persistence rollback was not exercised');

  const opened = invoke('openWorldContainer', a, { id });
  assert(opened.ok, JSON.stringify(opened));
  assert.equal(event.chest.claimedBy, a.characterId);
  assert.equal(opened.container.loot.find(row => row.id === 'ammo9')?.qty, 2, 'Empty warehouse minted the rest of forty authored cartridges');
  assert(!opened.container.loot.some(row => row.id === 'silver'), 'Settled event cash remained in the physical chest');
  assert.equal(rewardMarket.stockCount(context.savesDb.blackMarket, 'ammo9'), 0);
  assert(a.inventory.silver > 0, 'Event award did not pay confirmed cash');
  const issueAfterClaim = context.savesDb.blackMarket.metrics.issued;
  assert.equal(issueAfterClaim, beforeFailure.blackMarket.metrics.issued, 'Opening paid completion currency again');
  const activitiesAfterClaim = context.savesDb.blackMarket.metrics.activities;
  assert.equal(activitiesAfterClaim - beforeFailure.blackMarket.metrics.activities, 1);
  assert.equal(view(b, room, event), null, 'A different character sees the claimed chest');
  for (const endpoint of ['openWorldContainer', 'lootWorldContainer', 'pickLock', 'hackTerminal']) {
    assert.equal(invoke(endpoint, b, { id, mode: 'all' }).ok, false, `Another character bypassed event ownership through ${endpoint}`);
  }
  const repeated = invoke('openWorldContainer', a, { id });
  assert(repeated.ok);
  assert.deepEqual(plain(repeated.container.loot), plain(opened.container.loot));
  assert.equal(context.savesDb.blackMarket.metrics.issued, issueAfterClaim, 'Reopening paid event cash twice');
  const partial = invoke('lootWorldContainer', a, { id, requested: [{ id: 'ammo9', qty: 1 }] });
  assert(partial.ok && !partial.removed, JSON.stringify(partial));
  assert.equal(a.inventory.ammo9, 1);
  assert.equal(getEntry(event).loot.find(row => row.id === 'ammo9').qty, 1);
  const remainder = plain(getEntry(event).loot);
  const persisted = JSON.parse(fs.readFileSync(savesFile, 'utf8'));
  assert.equal(persisted.publicEvents.events[event.id].chest.claimedBy, a.characterId);
  assert.equal(persisted.characters[a.userId][a.characterId].state.inventory.ammo9, 1);
  console.log('PASS PvE/delay/8 s channel gates, contention, security bypass rejection, finite stock and failed atomic first-claim rollback');

  room = restart();
  a = players.get('socket-a'); b = players.get('socket-b');
  event = context.savesDb.publicEvents.events[event.id];
  assert(context.serverSpawnPublicEventChest(room, event, now), 'Claimed but partially looted event did not restore its chest');
  assert.deepEqual(plain(view(a, room, event).loot), remainder, 'Restart redrew partial event loot');
  assert.equal(view(b, room, event), null);
  assert.equal(context.savesDb.blackMarket.metrics.issued, issueAfterClaim);
  const afterRestart = invoke('openWorldContainer', a, { id });
  assert(afterRestart.ok);
  assert.deepEqual(plain(afterRestart.container.loot), remainder);
  assert.equal(context.savesDb.blackMarket.metrics.activities, activitiesAfterClaim, 'Restart settled the same event twice');
  const taken = invoke('lootWorldContainer', a, { id, mode: 'all' });
  assert(taken.ok && taken.removed, JSON.stringify(taken));
  assert.equal(a.inventory.ammo9, 2, 'Partial plus final loot did not conserve both real stock cartridges');
  assert(getEntry(event).claimedAt > 0);
  assert.equal(view(a, room, event), null);
  assert(!context.serverViewerWorldContainers(room, a).some(row => row.id === id), 'Full event claim remained visible');
  for (const endpoint of ['openWorldContainer', 'lootWorldContainer', 'pickLock', 'hackTerminal']) {
    assert.equal(invoke(endpoint, a, { id, mode: 'all' }).ok, false, `Fully taken chest revived through ${endpoint}`);
  }
  room = restart(); a = players.get('socket-a'); event = context.savesDb.publicEvents.events[event.id];
  assert.equal(context.serverSpawnPublicEventChest(room, event, now), null, 'A fully taken event respawned after a second restart');
  assert.equal(context.savesDb.blackMarket.metrics.issued, issueAfterClaim);
  const legacy = makeEvent('pubev_reward_legacy_claim');
  publicEvents.notePublicEventCleared(legacy, catalog.rules, now, () => 0);
  legacy.chest.claimedBy = a.characterId; legacy.chest.claimedAt = now;
  assert.equal(context.serverSpawnPublicEventChest(room, legacy, now), null, 'Legacy claim without known remaining loot reminted authored rewards');

  delete context.savesDb.publicEvents.events[legacy.id];
  event.status = 'expired'; event.expiredAt = now;
  const next = makeEvent('pubev_reward_fixture_2');
  const nextRaw = context.serverSpawnPublicEventChest(room, next, now);
  publicEvents.notePublicEventCleared(next, catalog.rules, now, () => 0);
  next.rewardContributions = { [a.characterId]: 1 };
  context.serverSettlePublicEventBalance(room, next, now);
  now = next.chest.opensAt + 1;
  assert(invoke('publicEventAction', a, { action: 'open' }).ok);
  now += catalog.rules.chestChannelMs;
  context.serverAdvanceChestOpening(room, next, now);
  const nextOpened = invoke('openWorldContainer', a, { id: nextRaw.id });
  assert(nextOpened.ok, JSON.stringify(nextOpened));
  assert(!nextOpened.container.loot.some(row => row.id === 'ammo9'), 'A later event refilled the empty reward warehouse');
  assert(context.savesDb.blackMarket.metrics.issued > issueAfterClaim, 'A genuinely new cleared event did not earn its own award');
  assert(getEntry(next).openedAt > 0 && !getEntry(next).claimedAt);
  const afterNext = plain(context.savesDb.blackMarket.metrics);
  next.status = 'expired'; next.expiredAt = now;
  for (const endpoint of ['openWorldContainer', 'lootWorldContainer']) {
    assert.equal(invoke(endpoint, a, { id: nextRaw.id, mode: 'all' }).ok, false, 'Expired event remained transferable through a stale ID');
  }
  assert.deepEqual(plain(context.savesDb.blackMarket.metrics), afterNext, 'Expired/repeated access changed issuance');
  const recovering = makeEvent('pubev_reward_fixture_recovery');
  const recoveryRaw = context.serverSpawnPublicEventChest(room, recovering, now);
  publicEvents.notePublicEventCleared(recovering, catalog.rules, now, () => 0);
  recovering.rewardContributions = { [a.characterId]: 1 };
  context.serverSettlePublicEventBalance(room, recovering, now);
  now = recovering.chest.opensAt + 1;
  assert(invoke('publicEventAction', a, { action: 'open' }).ok);
  now += catalog.rules.chestChannelMs;
  context.serverAdvanceChestOpening(room, recovering, now);
  context.persistSaves();
  const beforePublishedFailure = plain(context.savesDb), liveBeforePublishedFailure = plain(a);
  rejectWrite = 'save';
  assert.equal(invoke('openWorldContainer', a, { id: recoveryRaw.id }).ok, false);
  rejectWrite = false;
  assert.deepEqual(plain(context.savesDb), beforePublishedFailure,
    'Failure after publishing the durable intent changed live or character state before recovery');
  assert.deepEqual(plain(a), liveBeforePublishedFailure);
  assert(fs.existsSync(journalFile), 'Postpublication failure discarded the atomic recovery intent');
  assert(context.KROMKA_STATE_STORE.recover(), 'Actual atomic save recovery did not replay the intent');
  assert.equal(fs.existsSync(journalFile), false);
  room = restart(); a = players.get('socket-a');
  const recovered = context.savesDb.publicEvents.events[recovering.id];
  assert.equal(recovered.chest.claimedBy, a.characterId, 'Recovery lost event ownership');
  assert(getEntry(recovered)?.openedAt > 0, 'Recovery lost the persisted physical remainder');
  assert.equal(a.inventory.silver, liveBeforePublishedFailure.inventory.silver,
    'Opening recovery paid completion currency a second time');
  assert(context.serverSpawnPublicEventChest(room, recovered, now), 'Recovered partial chest did not reconstruct');
  const recoveredIssued = context.savesDb.blackMarket.metrics.issued;
  assert(invoke('openWorldContainer', a, { id: recoveryRaw.id }).ok);
  assert.equal(context.savesDb.blackMarket.metrics.issued, recoveredIssued, 'Recovered opening paid the same event again');
  assert(snapshotCount > 0 && scheduledWrites > 0);
  console.log('Public event container rewards OK: actual server callbacks, clearance and 8 s opening, atomic save failure rollback/recovery, partial restarts, single claimant, finite manufactured stock, permanent full claim, conservative legacy claims, expiry rejection and fresh event identity.');
} finally {
  const resolved = path.resolve(scratch);
  assert(resolved.startsWith(`${tempRoot}${path.sep}`) && path.basename(resolved).startsWith(TEMP_PREFIX),
    'Refusing cleanup outside the isolated fixture directory');
  fs.rmSync(resolved, { recursive: true, force: true });
}
