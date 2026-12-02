#!/usr/bin/env node
'use strict';

// Production completion adapters + real reward modules and joint journal.
// Faults affect the writer, not replacement implementations of the payout.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const crypto = require('node:crypto');
const { createRuntime, clone } = require('./check-world-economic-mutation');
const rewardMarket = require('../src/server/reward-market');
const activityRewardGroups = require('../src/server/activity-reward-groups');
const explorationCaches = require('../src/server/exploration-caches');
const pveContainerActivity = require('../src/server/pve-container-activity');
const publicEvents = require('../src/server/public-events');
const monetaryLedger = require('../src/server/monetary-ledger');
const lootBags = require('../src/server/loot-bags');
const auction = require('../src/server/faction-market');
const { accountFor: sinAccountFor } = require('../src/server/account-sin');
const kromkaTiers = require('../src/server/kromka-tiers');
const source = fs.readFileSync(path.join(__dirname, '../server.js'), 'utf8');
const read = file => JSON.parse(fs.readFileSync(path.join(__dirname, '..', file), 'utf8'));
const catalogs = kromkaTiers.readTieredCatalogs(path.join(__dirname, '../data'));
function production(name) {
  const start = source.indexOf(`function ${name}(`), end = source.indexOf('\n}', start);
  assert(start >= 0 && end > start, name);
  return source.slice(start, end + 2);
}

function fixture() {
  const r = createRuntime({ playerMarks: 10, secondMarks: 20 }), c = r.context;
  let now = Date.now();
  const catalog = publicEvents.normalizePublicEventCatalog(read('data/kromka/public-events.json'));
  catalog.raiderBaseSites = [];
  const location = read('data/locations/coreLabSprout.json');
  location.containers = location.containers.slice(0, 2);
  const room = { id: location.id, locationId: location.id, sockets: new Set([r.player.id]),
    containers: new Map(), enemies: new Map(), publicEventsPlaced: new Set(), rng: () => .5 };
  for (const [index, definition] of location.containers.entries()) room.containers.set(`ctr_${index}`, {
    ...definition, id: `ctr_${index}`, defId: definition.id, locked: false, terminalLocked: false,
    loot: [{ id: 'silver', qty: index ? 23 : 17 }, { id: 'water', qty: 1 }], x: 0, z: 0
  });
  c.rooms.set(room.id, room);
  r.player.roomId = room.id; r.player.locationId = room.locationId; r.player.x = r.player.z = 0;
  r.savesDb.characters.user_one.char_alt = { state: { inventory: {}, lastVisitedSettlementId: 'settlement' } };
  r.savesDb.characters.user_offline = { char_offline: { state: { inventory: {} } } };
  r.savesDb.accounts.user_offline = { marks: 11, premiumUntil: now + 3600000, sin: 0 };
  Object.assign(c, { crypto, rewardMarket, activityRewardGroups, explorationCaches, pveContainerActivity, lootBags,
    ...publicEvents, sinAccountFor, Date: class extends Date { static now() { return now; } },
    KROMKA_PUBLIC_EVENT_CATALOG: catalog, LOCATIONS: { [location.id]: location },
    SERVER_MARKET_CHARACTER_ACCOUNTS: new Map(), SERVER_BLACK_MARKET_NORMALIZED: new WeakSet(),
    ZONE_RUNTIME: { cityOf: id => id === 'settlement' ? { title: 'Ключи' } : null, cities: () => [] },
    dangerEcologyState: null, serverAccountSinActive: () => true,
    serverRoomTier: () => 3, locationPvpMode: loc => loc.pvpMode,
    roomLocation: () => location, serverAuctionStore: () => c.savesDb.market,
    serverBlackMarketStore: () => rewardMarket.attachCatalog(c.savesDb.blackMarket, catalogs.itemCatalog.items),
    serverMarkBlackMarketDirty: () => {}, marketCreditShelfSilver: (book, ownerId, amount) => {
      const shelf = book.shelves[ownerId] ||= { silver: 0, items: [] }; shelf.silver += amount;
    },
    serverLabMechanicsForRoom: () => null, emitWorldContainersSnapshot: () => {},
    serverInteractionHasLineOfSight: () => true, applyContainerProgressionLoot: () => {},
    serverPremiumMultiplier: () => 1, serverGrantXp: () => {},
    SERVER_WEAPONS: {}, SERVER_REPAIRABLE_ITEM_IDS: new Set(),
    serverLimitItemsByCarry: (_player, _data, rows) => ({ items: rows }),
    serverRestoreWeaponRuntimeRecords: (_player, records) => assert.equal(records.length, 0),
    sanitizeCarrySnapshot: () => {}, marketCreditShelfItems: auction.creditShelfItems,
    scheduleServerPublicEventPersist: () => {}, serverEmitPublicEventState: () => {},
    serverHomePublicEvent: () => {}, serverSyncPublicEventZone: () => {},
    serverEnsurePublicEventEncounter: () => false, serverEnsurePublicEventBoss: () => false,
    serverEnsurePublicEventSupports: () => false, serverAdvancePublicEventScenario: () => false,
    serverSpawnPublicEventChest: () => null, serverAlifeEmitLocation: () => {},
    serverAdvanceChestOpening: () => false, serverClearPublicEventFromRoom: () => {},
    invalidateWastelandPublicCache: () => {}, serverPublicEventsInRoom: target => Object.values(c.savesDb.publicEvents.events)
      .filter(event => event.roomId === target.id), ensureRoomWorld: () => {},
    serverShouldRemoveCorpse: () => false
  });
  c.io.engine = { clientsCount: 0 };
  c.io.to = id => ({ emit: (event, payload) => r.notifications.push({ id, event, payload: clone(payload) }) });
  c.savesDb.publicEvents = publicEvents.normalizePublicEventStore({ startedAt: now, lastSpawnAt: now });
  c.savesDb.pveContainerActivities = pveContainerActivity.normalizeState();
  c.savesDb.explorationCaches = explorationCaches.normalizeState();
  c.savesDb.blackMarket = rewardMarket.attachCatalog(rewardMarket.normalizeState({}, c.WORLD_ECONOMY.blackMarket, now), catalogs.itemCatalog.items);
  for (const name of ['serverSinAccountFor', 'serverPayMarketProceeds', 'serverOwnedItemQty',
    'serverQueueMonetaryRecipient', 'serverDeliverEconomicRewardItems', 'serverActivityRewardParticipants',
    'serverPveBalanceEventId', 'serverPveBalanceCharacterOwner', 'serverPveBalanceCash', 'serverSettlePveBalance',
    'serverSettleLabCompletionBalance', 'serverSettlePublicEventBalance', 'serverNoteRewardDamage',
    'serverApplyPendingPveBalances',
    'locationDefinitionObjectEntity', 'locationDefinitionObjectTags', 'locationDefinitionObjectRole',
    'locationDefinitionObjectModel', 'locationDefinitionObjectIsNpc',
    'serverEnsurePveContainerActivity', 'serverRecordPveContainerDefeat', 'serverPublicEventStore',
    'serverPublicEventById', 'serverPublicEventHostilesAlive', 'serverTickPublicEvents',
    'serverCheckSettledNpcCurrency', 'serverExplorationAccessError', 'serverPublicEventChestError',
    'serverExplorationOwner', 'serverPlayerWorldContainer', 'serverCommitExplorationTransaction',
    'serverOpenExplorationCache']) vm.runInContext(production(name), c);
  c.savesDb.monetaryLedger = monetaryLedger.initialize(c.serverMonetaryCustody(), c.serverMonetaryCounterSources(), now);
  c.persistSaves({ audit: true });
  r.writes.length = 0;
  return { ...r, c, room, location, catalog, get now() { return now; }, advance(ms) { now += ms; },
    restart() {
      const saved = r.read('saves');
      Object.assign(c.savesDb, saved);
      c.savesDb.blackMarket = rewardMarket.attachCatalog(rewardMarket.normalizeState(saved.blackMarket,
        c.WORLD_ECONOMY.blackMarket, now), catalogs.itemCatalog.items);
      c.savesDb.publicEvents = publicEvents.normalizePublicEventStore(saved.publicEvents);
      c.savesDb.explorationCaches = explorationCaches.normalizeState(saved.explorationCaches);
      c.savesDb.pveContainerActivities = pveContainerActivity.normalizeState(saved.pveContainerActivities);
      for (const p of r.players.values()) p.inventory = [{ id: 'silver', qty: c.savesDb.accounts[p.userId].marks }];
    }
  };
}

// Real lab clearance pays before any container opens, including offline and
// alternate-character account holders. Evicted market receipts do not replay.
function checks() {
{
  const r = fixture();
  try {
    const c = r.c, activity = c.serverEnsurePveContainerActivity(r.room, r.now);
    for (const [index, id] of activity.requiredIds.entries()) {
      const participant = index === 0 ? 'char_alt' : index === 1 ? 'char_offline' : 'char_one';
      c.serverRecordPveContainerDefeat(r.room, { authoredLocationObjectId: id,
        rewardContributions: { [participant]: { damage: 10 } } }, r.now);
      if (index < activity.requiredIds.length - 1) assert.equal(c.savesDb.accounts.user_one.marks, 10);
    }
    const eventId = c.serverPveBalanceEventId('lab', activity.eventId), group = c.savesDb.activityRewardGroups[eventId];
    assert(group && Object.values(group.awards).every(row => row.paidAt > 0));
    assert.equal(group.tier, 3); assert.equal(group.mode, 'pvpBlack');
    assert.equal(c.savesDb.accounts.user_one.marks, 10 + group.awards.char_one.marks + group.awards.char_alt.marks);
    assert.equal(c.savesDb.accounts.user_offline.marks, 11 + group.awards.char_offline.marks);
    assert.equal(group.awards.char_offline.marks, Math.floor(group.awards.char_offline.baseMarks * 1.5));
    assert.deepEqual(clone(c.savesDb.explorationCaches.entries), {}, 'Currency completion opened a physical chest');
    assert.equal(c.savesDb.monetaryLedger.lastAudit.gap, 0);
    const paid = clone(c.savesDb.accounts), issued = c.savesDb.blackMarket.metrics.issued;
    c.savesDb.blackMarket.receipts = {};
    c.persistSaves(); r.restart();
    c.serverEnsurePveContainerActivity(r.room, r.now);
    assert.deepEqual(clone(c.savesDb.accounts), paid);
    assert.equal(c.savesDb.blackMarket.metrics.issued, issued);
    const template = r.room.containers.values().next().value;
    const descriptor = c.serverPlayerWorldContainer(r.player, r.room, template.id);
    const opened = c.serverRunWorldEconomicMutation([r.player], () => c.serverOpenExplorationCache(r.player, r.room, descriptor));
    assert.equal(opened.ok, true, JSON.stringify(opened));
    assert(!opened.container.loot.some(row => row.id === 'silver'));
    assert.deepEqual(clone(c.savesDb.accounts), paid, 'The first opener received completion money again');
    assert.equal(c.savesDb.blackMarket.metrics.issued, issued);
    c.serverBlackMarketStore = () => { throw new Error('Settled replay accessed the reward market'); };
    assert.equal(c.serverSettlePveBalance(r.room, { eventId }), c.savesDb.activityRewardGroups[eventId]);
  } finally { r.cleanup(); }
}

// Existing unpaid groups remain payable after the source room/cycle is gone;
// joining with a recovered account migration pays the frozen entitlement once.
{
  const r = fixture();
  try {
    r.player.marksOnAccount = false;
    r.c.savesDb.accounts.user_one.marks = 0;
    r.c.savesDb.monetaryLedger = monetaryLedger.initialize(r.c.serverMonetaryCustody(), r.c.serverMonetaryCounterSources(), r.now);
    const group = r.c.serverSettlePveBalance(r.room, { eventId: 'late_join_entitlement',
      now: r.now, baseMarks: 100, participantIds: [r.player.characterId] });
    assert.equal(group.awards.char_one.paidAt, 0);
    const earned = group.awards.char_one.marks;
    r.advance(600000); r.c.rooms.delete(r.room.id);
    r.player.marksOnAccount = true; r.c.savesDb.accounts.user_one.marks = 10;
    assert.equal(r.c.serverApplyPendingPveBalances(r.player), 1);
    assert.equal(r.c.savesDb.accounts.user_one.marks, 10 + earned);
    assert.equal(r.c.serverApplyPendingPveBalances(r.player), 0);
    assert.equal(r.c.savesDb.monetaryLedger.lastAudit.gap, 0);
  } finally { r.cleanup(); }
}

// A historical completion has no premium-start proof: a newer subscription
// cannot amplify it. Unowned character IDs are never recipients.
{
  const r = fixture();
  try {
    const group = r.c.serverSettlePveBalance(r.room, { eventId: 'historical_completion',
      now: r.now - 100000, historical: true, baseMarks: 100,
      participantIds: ['char_offline', 'unowned_forged_character'] });
    assert.equal(group.awards.char_offline.marks, group.awards.char_offline.baseMarks);
    assert.equal(group.awards.unowned_forged_character, undefined);
  } finally { r.cleanup(); }
}

// A rejected prepare retains the exact touched pending transaction for retry;
// no repeated reward arithmetic or premium issuance after recovery/restart.
{
  const r = fixture();
  try {
    const input = { eventId: 'failure_completion', now: r.now, baseMarks: 100,
      participantIds: ['char_one', 'char_offline'] };
    const diskBefore = r.read('saves');
    r.fault('before-journal', true);
    assert.throws(() => r.c.serverSettlePveBalance(r.room, input), /before-journal/);
    assert.deepEqual(r.read('saves'), diskBefore);
    const group = clone(r.c.savesDb.activityRewardGroups[input.eventId]);
    assert(Object.values(group.awards).every(row => row.paidAt));
    assert.equal(r.c.SERVER_PENDING_PLAYER_PERSISTENCE.size, 1);
    r.clearFault(); r.c.persistSaves({ audit: true }); r.restart();
    const paid = clone(r.c.savesDb.accounts), metrics = clone(r.c.savesDb.blackMarket.metrics);
    r.c.serverSettlePveBalance(r.room, input);
    assert.deepEqual(clone(r.c.savesDb.accounts), paid);
    assert.deepEqual(clone(r.c.savesDb.blackMarket.metrics), metrics);
    assert.equal(r.c.savesDb.monetaryLedger.lastAudit.gap, 0);
  } finally { r.cleanup(); }
}

// Damage is saved on the event, not its corpse. Both dead-body removal and a
// restart precede the final boss; actual tick completion pays those contributors.
{
  const r = fixture();
  try {
    const event = publicEvents.createPublicEvent(r.catalog.byId.raider_base,
      { id: 'event_removed_bodies', now: r.now, rules: r.catalog.rules, random: () => .5 });
    event.roomId = r.room.id; r.room.publicEventsPlaced.add(event.id);
    r.c.savesDb.publicEvents.events[event.id] = event;
    const early = { id: 'early_guard', publicEventId: event.id, hp: 100, maxHp: 100 };
    r.c.serverNoteRewardDamage(early, r.player, 25, r.now);
    r.c.persistSaves(); r.restart();
    const restored = r.c.savesDb.publicEvents.events[event.id];
    assert.equal(restored.rewardContributions.char_one, 25);
    assert.equal(r.room.enemies.size, 0);
    const late = { id: 'final_boss', publicEventId: event.id, hp: 100, maxHp: 100 };
    r.c.serverNoteRewardDamage(late, r.second, 75, r.now);
    restored.boss.killedAt = r.now;
    r.c.serverTickPublicEvents(r.now);
    assert(restored.cleared);
    const group = r.c.savesDb.activityRewardGroups[restored.balanceRewardEventId];
    assert(group.awards.char_one.paidAt && group.awards.char_two.paidAt);
    assert(group.awards.char_two.baseMarks >= group.awards.char_one.baseMarks * 3 - 3);
    const accounts = clone(r.c.savesDb.accounts), issued = r.c.savesDb.blackMarket.metrics.issued;
    r.restart(); r.c.serverTickPublicEvents(r.now);
    assert.deepEqual(clone(r.c.savesDb.accounts), accounts);
    assert.equal(r.c.savesDb.blackMarket.metrics.issued, issued);
    assert.equal(r.c.savesDb.monetaryLedger.lastAudit.gap, 0);
  } finally { r.cleanup(); }
}

// NPC-only clearance has an empty permanent completion group. An unrelated
// chest opener cannot create a cash award, even after old receipts are removed.
{
  const r = fixture();
  try {
    const event = publicEvents.createPublicEvent(r.catalog.byId.raider_base,
      { id: 'event_npc_only', now: r.now, rules: r.catalog.rules, random: () => .5 });
    event.roomId = r.room.id; event.boss.killedAt = r.now;
    r.c.savesDb.publicEvents.events[event.id] = event; r.room.publicEventsPlaced.add(event.id);
    r.c.serverTickPublicEvents(r.now);
    assert.deepEqual(clone(r.c.savesDb.activityRewardGroups[event.balanceRewardEventId].awards), {});
    const paid = clone(r.c.savesDb.accounts), issued = r.c.savesDb.blackMarket.metrics.issued;
    const template = { id: 'event_chest', defId: 'event_chest', publicEventId: event.id,
      loot: [{ id: 'silver', qty: 120 }, { id: 'water', qty: 1 }], x: 0, z: 0 };
    r.room.containers.set(template.id, template);
    event.chest.opensAt = r.now; event.chest.opening = { characterId: r.player.characterId,
      progressMs: r.catalog.rules.chestChannelMs };
    const container = r.c.serverPlayerWorldContainer(r.player, r.room, template.id);
    const opened = r.c.serverRunWorldEconomicMutation([r.player], () => r.c.serverOpenExplorationCache(r.player, r.room, container));
    assert.equal(opened.ok, true, JSON.stringify(opened));
    assert.deepEqual(clone(r.c.savesDb.accounts), paid);
    assert.equal(r.c.savesDb.blackMarket.metrics.issued, issued);
    assert(!opened.container.loot.some(row => row.id === 'silver'));
  } finally { r.cleanup(); }
}

// Exclude only the exact opened legacy template, not another unpaid budget.
// Unknown old physical money is preserved, while a proven converted alias retires.
{
  const r = fixture();
  try {
    const activity = r.c.serverEnsurePveContainerActivity(r.room, r.now);
    const first = r.room.containers.values().next().value;
    r.c.savesDb.explorationCaches = explorationCaches.stageOpen(r.c.savesDb.explorationCaches, {
      ownerId: `activity:${activity.eventId}`, locationId: r.room.locationId,
      defId: `${activity.eventId}:${first.defId}`, now: r.now,
      loot: [{ id: 'silver', qty: 7 }, { id: 'water', qty: 1 }] }).state;
    for (const id of activity.requiredIds) r.c.serverRecordPveContainerDefeat(r.room,
      { authoredLocationObjectId: id, rewardContributions: { char_one: { damage: 1 } } }, r.now);
    const group = r.c.savesDb.activityRewardGroups[r.c.serverPveBalanceEventId('lab', activity.eventId)];
    const expected = Math.floor(23 * r.c.WORLD_ECONOMY.blackMarket.tierMoney[2]
      * r.c.WORLD_ECONOMY.blackMarket.dangerMoney.pvpBlack);
    assert.equal(group.budget, expected);
    assert.deepEqual(clone(group.legacyTemplates), [first.defId]);
    assert.equal(explorationCaches.getEntry(r.c.savesDb.explorationCaches, `activity:${activity.eventId}`,
      r.room.locationId, `${activity.eventId}:${first.defId}`).loot.find(row => row.id === 'silver').qty, 7);
    const old = { id: 'old_settled_body', dead: true, rewardMarketSettled: true,
      loot: [{ id: 'silver', qty: 9 }], inventory: [{ id: 'silver', qty: 9 }] };
    assert.equal(r.c.serverCheckSettledNpcCurrency(r.room, old), false);
    assert.equal(old.loot[0].qty, 9);
    assert.equal(r.c.savesDb.legacyLootCurrency[`npc:${r.room.id}:${old.id}`].status, 'unresolved');
    old.worldBattleActorId = 'world_actor'; old.monetaryBurnProof = { id: 'proof', silver: 9, reason: 'reward_conversion' };
    r.world.monetaryBurnReceipts ||= {};
    r.world.monetaryBurnReceipts.proof = { actorId: 'world_actor', silver: 9, reason: 'reward_conversion' };
    const issued = r.c.savesDb.blackMarket.metrics.issued;
    assert.equal(r.c.serverCheckSettledNpcCurrency(r.room, old), true);
    assert.deepEqual(clone(old.loot), []); assert.deepEqual(clone(old.inventory), []);
    assert.equal(r.c.savesDb.blackMarket.metrics.issued, issued);
  } finally { r.cleanup(); }
}

console.log('PvE balance completion OK: production lab/event hooks, immediate live/offline/account-holder currency, durable contribution removal/restart, one permanent award, joint failure/retry, no bystander cash, exact legacy-template exclusions and conservative physical-money proof guard.');
}
module.exports = { fixture, production, catalogs };
if (require.main === module) checks();
