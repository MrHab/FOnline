#!/usr/bin/env node
'use strict';

// Real ground/bag removal, weapon-record validation, COW market item flows and
// the real joint state journal. The timer and scene presentation are fixtures.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const lootBags = require('../src/server/loot-bags');
const rewardMarket = require('../src/server/reward-market');
const monetaryLedger = require('../src/server/monetary-ledger');
const culinary = require('../src/server/culinary');
const tiers = require('../src/server/kromka-tiers');
const { createWeaponModifications } = require('../src/server/weapon-modifications');
const { createKromkaStateStore } = require('../src/server/kromka-state-store');
const { createRuntime } = require('./check-world-economic-mutation');
const source = fs.readFileSync(path.join(__dirname, '../server.js'), 'utf8');
const catalogs = tiers.readTieredCatalogs(path.join(__dirname, '../data'));
const modifications = require('../data/generated/kromka/weapon-modifications.json');
const copy = value => JSON.parse(JSON.stringify(value));
const TTL = 30 * 60 * 1000;
function production(name) {
  const start = source.indexOf(`function ${name}(`), end = source.indexOf('\n}', start);
  assert(start >= 0 && end > start, name); return source.slice(start, end + 2);
}
function runtime() {
  const r = createRuntime(), c = r.context;
  let timer = null;
  Object.assign(c, { lootBags, culinary,
    KROMKA_CULINARY_CATALOG: culinary.readCulinaryConfig(path.join(__dirname, '../data')),
    SERVER_ITEM_IDS: new Set(catalogs.itemCatalog.items.map(row => row.id)),
    KROMKA_ITEM_INDEXES: { byId: Object.fromEntries(catalogs.itemCatalog.items.map(row => [row.id, row])) },
    KROMKA_ARTIFACT_INDEXES: { byItem: {} },
    SERVER_PHYSICAL_WEAPON_MODS: createWeaponModifications(modifications, catalogs.itemCatalog.items),
    SERVER_WEAPON_MODIFICATION_CATALOG: Object.fromEntries(modifications.modifications.map(row => [row.id, row])),
    SERVER_GROUND_ITEM_TTL_MS: TTL,
    serverMarkBlackMarketDirty() {}, currentGameDayIndex: () => 1,
    securityDifficultyInfo: () => ({ difficulty: 0, id: 'fixture', label: 'Fixture', required: 0 }),
    emitWorldContainersSnapshot() {}
  });
  c.persistSaves.deferredWriter = require('../src/server/coalesced-writer').createCoalescedWriter(
    () => c.persistSaves(), { delayMs: 1500,
      setTimer: callback => { timer = callback; return { unref() {} }; },
      clearTimer: () => { timer = null; } });
  const weaponsStart = source.indexOf('const SERVER_WEAPONS = {'), weaponsEnd = source.indexOf('\n};', weaponsStart);
  assert(weaponsStart >= 0 && weaponsEnd > weaponsStart);
  vm.runInContext(source.slice(weaponsStart, weaponsEnd + 3), c);
  for (const name of ['serverBaseItemId', 'serverRuntimeItemKey', 'serverNewWeaponRuntimeId',
    'sanitizeServerWeaponModifications', 'serverWeaponModRefundMap', 'serverApplyWeaponModificationEffects',
    'sanitizeServerWeaponRuntimeRecord', 'serverRecordItemFlow', 'serverRecordPhysicalItemDestruction',
    'cleanupGroundItems', 'serverRemoveLootBag', 'serverAttachLootBags', 'serverDecorateLootBag',
    'serverGroundDropStore', 'serverLootBagStore', 'sanitizeServerGroundDropRecord',
    'scheduleServerGroundDropPersist', 'serverSyncRoomGroundDrops', 'serverRestoreRoomGroundDrops'])
    vm.runInContext(production(name), c);
  function room(id = r.room.id) {
    const value = id === r.room.id ? r.room : { id, enemies: new Map() };
    value.groundItems = new Map(); value.lootBags = new Map(); value.containers = new Map();
    c.rooms.set(id, value); return value;
  }
  room();
  function opening() {
    r.savesDb.monetaryLedger = monetaryLedger.initialize(c.serverMonetaryCustody(), c.serverMonetaryCounterSources(), Date.now());
    c.serverMonetaryAuditAt = 0; c.persistSaves({ audit: true });
    r.writes.length = 0; r.errors.length = 0;
  }
  function flush() { const callback = timer; timer = null; callback?.(); }
  return { ...r, c, opening, flush, freshRoom: room,
    count: (id, field = 'destroyed') => Number(r.savesDb.blackMarket.itemFlows.byItem[id]?.[field] || 0) };
}
const record = (id, loaded) => ({ id, itemRuntimeId: id, baseId: 'smg', loaded, condition: 73,
  weaponMods: {}, createdAt: Date.now() - 1000 });
function bag(id, now, kind = 'sack', rows = [], records = {}) {
  return lootBags.buildLootBag({ id, kind, now, rows, records, x: 0, z: 0, tx: 0, tz: 0,
    source: { type: 'npc', id: `npc_${id}` } });
}
function installBag(room, value) { room.lootBags.set(value.id, value); room.containers.set(value.id, value); return value; }
function noConsumption(r, ids) {
  for (const id of ids) { assert.equal(r.count(id, 'consumed'), 0); assert.equal(r.count(id, 'systemConsumed'), 0); }
}

function runChecks() {
// Live canonical owners disappear once. Alive bags retain their runtime records
// and kind TTL; an NPC source and its saved mirror are not additional losses.
{
  const r = runtime(), { c, room } = r;
  try {
    const now = Date.now(), expiredAt = now - TTL - 1;
    room.groundItems.set('cloth', { id: 'cloth', itemId: 'cloth', qty: 7, createdAt: expiredAt });
    room.groundItems.set('marks', { id: 'marks', itemId: 'silver', qty: 11, createdAt: expiredAt });
    const expired = installBag(room, bag('expired', now - 11 * 60000, 'sack',
      [{ id: 'silver', qty: 19 }, { id: 'smg', qty: 1 }, { id: 'ammo9', qty: 2 }, { id: 'medkit', qty: 2 }],
      { smg: [record('ui_smg_grounda_1', 3)] }));
    const alive = installBag(room, bag('alive', now - 11 * 60000, 'backpack', [{ id: 'smg', qty: 1 }],
      { smg: [record('ui_smg_groundb_1', 4)] }));
    const aliveBefore = copy(alive); r.actor.loot = [{ id: 'cloth', qty: 100 }];
    r.savesDb.groundDrops = { [room.id]: copy([...room.groundItems.values()]) };
    r.savesDb.lootBags = { [room.id]: [...room.lootBags.values()].map(lootBags.persistedLootBag) };
    r.opening();
    const oldBook = r.savesDb.blackMarket, oldSnapshot = copy(oldBook);
    assert(c.cleanupGroundItems(room, now)); r.flush();
    assert.equal(r.count('cloth'), 7); assert.equal(r.count('smg'), 1);
    assert.equal(r.count('ammo9'), 5); assert.equal(r.count('medkit'), 2);
    assert.equal(r.savesDb.monetaryLedger.totals.burned, 30);
    assert.deepEqual(copy(oldBook), oldSnapshot, 'Expiry mutated the committed COW market book');
    assert.deepEqual(copy(alive), aliveBefore, 'A living backpack or runtime magazine was changed');
    assert.equal(room.lootBags.get(alive.id), alive); assert.equal(room.containers.get(alive.id), alive);
    assert.deepEqual(r.actor.loot, [{ id: 'cloth', qty: 100 }], 'Bag expiry destroyed an NPC mirror');
    const settled = copy(r.savesDb.blackMarket.itemFlows);
    assert.equal(c.cleanupGroundItems(room, now), false); c.serverRemoveLootBag(room, expired, now);
    c.serverRemoveLootBag(room, { ...alive }, now);
    assert.equal(room.lootBags.get(alive.id), alive, 'A stale copy removed a different canonical bag');
    assert.deepEqual(copy(r.savesDb.blackMarket.itemFlows), settled);
    noConsumption(r, ['cloth', 'smg', 'ammo9', 'medkit']);
    const disk = r.read('saves'); assert.equal(disk.monetaryLedger.lastAudit.gap, 0);
    assert.equal(disk.groundDrops[room.id], undefined); assert.equal(disk.lootBags[room.id].length, 1);
  } finally { r.cleanup(); }
}

// Player withdrawals remove the transferred quantities and runtime records
// before empty-bag cleanup. Only a subsequently expired remainder is destroyed.
{
  const r = runtime(), { c, room } = r;
  try {
    const now = Date.now(), value = installBag(room, bag('partial', now, 'sack',
      [{ id: 'medkit', qty: 3 }, { id: 'smg', qty: 1 }], { smg: [record('ui_smg_partial_1', 2)] }));
    c.serverInventoryAdd(r.player, 'medkit', 1); value.loot[0].qty -= 1;
    c.serverInventoryAdd(r.player, 'smg', 1); lootBags.takeLootBagRecords(value, 'smg', 1);
    value.loot = value.loot.filter(row => row.id !== 'smg');
    c.serverRemoveLootBag(room, { ...value }, now);
    assert.equal(r.count('medkit'), 0); assert.equal(r.count('smg'), 0); assert.equal(r.count('ammo9'), 0);
    assert(c.cleanupGroundItems(room, value.expiresAt + 1));
    assert.equal(r.count('medkit'), 2); assert.equal(r.count('smg'), 0); assert.equal(r.count('ammo9'), 0);
    const empty = installBag(room, { id: 'empty', loot: [], itemRuntimeRecords: {}, expiresAt: now + 1000 });
    c.serverRemoveLootBag(room, empty, now); assert.equal(room.lootBags.has('empty'), false);
    assert.equal(r.count('medkit'), 2); noConsumption(r, ['medkit', 'smg', 'ammo9']);
  } finally { r.cleanup(); }
}

// Cold heads and live mirrors converge on one canonical owner. Kind TTL also
// caps a legacy bag whose raw expiresAt extends beyond the authored duration.
{
  const r = runtime(), { c, room } = r;
  try {
    const now = Date.now(), old = now - TTL - 1000;
    const rawBag = bag('coldbag', old, 'sack', [{ id: 'smg', qty: 1 }, { id: 'ammo9', qty: 1 }],
      { smg: [record('ui_smg_cold_1', 4)] });
    rawBag.expiresAt = now + TTL;
    r.savesDb.groundDrops = { [room.id]: [
      { id: 'cold', itemId: 'cloth', qty: 3, createdAt: old },
      { id: 'cold', itemId: 'cloth', qty: 3, createdAt: old },
      { id: 'mirror', itemId: 'medkit', qty: 99, createdAt: old },
      { id: 'freshmirror', itemId: 'food', qty: 99, createdAt: old }
    ] };
    r.savesDb.lootBags = { [room.id]: [copy(rawBag), copy(rawBag)] };
    room.groundItems.set('mirror', { id: 'mirror', itemId: 'medkit', qty: 2, createdAt: old });
    room.groundItems.set('freshmirror', { id: 'freshmirror', itemId: 'food', qty: 4, createdAt: now });
    r.opening(); assert.equal(c.serverRestoreRoomGroundDrops(room), 0); r.flush();
    assert.equal(r.count('cloth'), 3); assert.equal(r.count('medkit'), 2);
    assert.equal(r.count('smg'), 1); assert.equal(r.count('ammo9'), 5); assert.equal(r.count('food'), 0);
    assert.equal(room.groundItems.get('freshmirror').qty, 4);
    const counted = copy(r.savesDb.blackMarket.itemFlows);
    c.serverRestoreRoomGroundDrops(room); r.flush();
    assert.deepEqual(copy(r.savesDb.blackMarket.itemFlows), counted);
    assert.equal(r.read('saves').lootBags[room.id], undefined);
  } finally { r.cleanup(); }
}

// Exact row quantities are never rounded; ambiguous magazines never invent
// ammo. The raw source and SKU blockers survive even after the owner expires.
{
  const r = runtime(), { c, room } = r;
  try {
    const now = Date.now(), old = now - TTL - 1;
    room.groundItems.set('unknown', { id: 'unknown', itemId: 'retiredLegacyItem', qty: 3, createdAt: old });
    room.groundItems.set('fraction', { id: 'fraction', itemId: 'scrap', qty: 2.5, createdAt: old });
    const duplicate = record('ui_smg_duplicate_1', 3);
    installBag(room, bag('ambiguous', now - 11 * 60000, 'sack', [{ id: 'smg', qty: 2 }],
      { smg: [duplicate, copy(duplicate)] }));
    const badLoaded = record('ui_smg_invalid_1', 1000);
    installBag(room, bag('invalidmag', now - 11 * 60000, 'sack', [{ id: 'smg', qty: 1 }], { smg: [badLoaded] }));
    installBag(room, bag('missingmag', now - 11 * 60000, 'sack', [{ id: 'smg', qty: 1 }]));
    const oldBook = r.savesDb.blackMarket, previous = copy(oldBook);
    assert(c.cleanupGroundItems(room, now)); r.flush();
    assert.equal(r.count('smg'), 4); assert.equal(r.count('ammo9'), 0); assert.equal(r.count('scrap'), 0);
    assert.equal(r.count('retiredLegacyItem'), 0); assert.deepEqual(copy(oldBook), previous);
    const blockers = r.savesDb.blackMarket.itemFlowBlockers.groundDrops;
    assert(blockers.retiredLegacyItem); assert(blockers.scrap); assert(blockers.ammo9);
    const forensics = Object.values(r.savesDb.physicalItemDestructionForensics);
    assert.equal(forensics.length, 5);
    assert.equal(forensics.find(row => row.ownerId === 'fraction').raw.qty, 2.5);
    assert.equal(forensics.find(row => row.ownerId === 'ambiguous').raw.itemRuntimeRecords.smg.length, 2);
    assert.equal(forensics.find(row => row.ownerId === 'invalidmag').raw.itemRuntimeRecords.smg[0].loaded, 1000);
    assert.deepEqual(r.read('saves').blackMarket.itemFlowBlockers, copy(r.savesDb.blackMarket.itemFlowBlockers));
    assert.deepEqual(r.read('saves').physicalItemDestructionForensics, copy(r.savesDb.physicalItemDestructionForensics));
  } finally { r.cleanup(); }
}

for (const fault of ['before-journal', 'after-journal', 'before-world', 'before-saves']) {
  const r = runtime(), { c, room } = r;
  try {
    const now = Date.now();
    room.groundItems.set('fault', { id: 'fault', itemId: 'cloth', qty: 5, createdAt: now - TTL - 1 });
    r.savesDb.groundDrops = { [room.id]: copy([...room.groundItems.values()]) }; r.opening();
    r.fault(fault, true);
    const expire = () => c.serverRunWorldEconomicMutation([], () => {
      assert(c.cleanupGroundItems(room, now)); r.flush();
      r.world.sites.fixture.stockpile.water += 1; r.sim.save(true);
    });
    if (fault === 'before-journal') assert.throws(expire, /before-journal failure/);
    else { expire(); assert(r.store.needsRecovery()); }
    assert.equal(r.count('cloth'), 5);
    assert.equal(c.cleanupGroundItems(room, now), false);
    r.clearFault(); c.persistSaves({ audit: true });
    const disk = r.read('saves'), world = r.read('world');
    assert.equal(disk.blackMarket.itemFlows.byItem.cloth.destroyed, 5);
    assert.equal(disk.groundDrops[room.id], undefined);
    assert.equal(world.sites.fixture.stockpile.water, 11);
    const restartedStore = createKromkaStateStore({ fs, writeJsonAtomic: (file, value) => {
      fs.writeFileSync(file, JSON.stringify(value));
    }, journalFile: r.files.journal, savesFile: r.files.saves, worldFile: r.files.world,
    usersFile: r.files.users, dangerEcologyFile: r.files.dangerEcology });
    assert.equal(restartedStore.recover(), false);
    for (const key of Object.keys(r.savesDb)) delete r.savesDb[key];
    Object.assign(r.savesDb, disk); rewardMarket.attachCatalog(r.savesDb.blackMarket, catalogs.itemCatalog.items);
    const restartedRoom = r.freshRoom(room.id);
    assert.equal(c.serverRestoreRoomGroundDrops(restartedRoom), 0);
    assert.equal(r.count('cloth'), 5, `${fault}: restart counted expiry twice`);
  } finally { r.cleanup(); }
}

console.log('Ground item economy OK: exact remaining physical destruction, validated loaded magazines, COW book, kind TTL, canonical live/saved mirrors, empty/partial withdrawal, unknown legacy forensics/blockers, and real joint journal failure/retry/restart without duplicate sinks.');
}
if (require.main === module) runChecks();
module.exports = { runtime, production };
