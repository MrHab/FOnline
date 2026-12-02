#!/usr/bin/env node
'use strict';

// Real local NPC deletion/clear, physical sink validation, accepted save
// witnesses and joint journal recovery. Scene presentation is fixture data.
const assert = require('node:assert/strict');
const vm = require('node:vm');
const fs = require('node:fs');
const ephemeralItems = require('../src/server/ephemeral-items');
const npcItemProvenance = require('../src/server/npc-item-provenance');
const { consumeNpcAmmo } = require('../src/server/npc-inventory');
const rewardMarket = require('../src/server/reward-market');
const tiers = require('../src/server/kromka-tiers');
const { createKromkaStateStore } = require('../src/server/kromka-state-store');
const { runtime: groundRuntime, production } = require('./check-ground-item-economy');
const catalogs = tiers.readTieredCatalogs(require('node:path').join(__dirname, '../data'));
const copy = value => JSON.parse(JSON.stringify(value));
const row = (id, qty) => ({ id, qty });
const record = (id, loaded) => ({ id, itemRuntimeId: id, baseId: 'smg', loaded, condition: 70,
  weaponMods: {}, createdAt: Date.now() - 1000 });

// Pure witnesses retain exact raw evidence and exclude currency, templates,
// persistent owners and transferred bag contents. Their JSON copies are detached.
{
  const live = { id: 'live', inventory: [row('silver', 9), row('cloth', 2)], loot: [row('medkit', 99)] };
  const corpse = { id: 'corpse', dead: true, corpseLootPrepared: true,
    inventory: [row('medkit', 5)], loot: [row('medkit', 2)], itemRuntimeRecords: {} };
  const persistent = { id: 'world', persistent: true, inventory: [row('cloth', 100)] };
  const bagSource = { id: 'moved', dead: true, corpseLootPrepared: true, lootBagId: 'bag', inventory: [], loot: [] };
  const unknown = { id: 'unknown', inventory: [row('retiredItem', 2.5)], itemRuntimeRecords: { smg: [{ loaded: '3' }] } };
  const room = { id: 'room', enemies: new Map([live, corpse, persistent, bagSource, unknown].map(actor => [actor.id, actor])) };
  const input = copy([...room.enemies.values()]);
  const state = ephemeralItems.snapshot(new Map([[room.id, room]]), {
    custodyOf: (_room, actor) => actor.persistent ? 'persistent' : 'ephemeral', now: 100
  });
  assert.deepEqual(copy([...room.enemies.values()]), input);
  assert.deepEqual(state.owners[JSON.stringify(['room', 'live'])].rows, [row('cloth', 2)]);
  assert.deepEqual(state.owners[JSON.stringify(['room', 'corpse'])].rows, [row('medkit', 2)]);
  assert.equal(state.owners[JSON.stringify(['room', 'world'])], undefined);
  assert.equal(state.owners[JSON.stringify(['room', 'moved'])], undefined);
  assert.equal(state.owners[JSON.stringify(['room', 'unknown'])].rows[0].qty, 2.5);
  assert.equal(state.owners[JSON.stringify(['room', 'unknown'])].runtimeRecords.smg[0].loaded, '3');
  assert(state.owners[JSON.stringify(['room', 'live'])].inventoryAmmo);
  const restored = ephemeralItems.normalize(copy(state));
  live.inventory[1].qty = 9; unknown.itemRuntimeRecords.smg[0].loaded = 100;
  assert.deepEqual(restored, state, 'A later live edit changed an accepted witness');
  assert.throws(() => ephemeralItems.normalize({ ...state, capturedAt: -1 }), /snapshot/);
  assert.throws(() => ephemeralItems.normalize({ ...state, version: 99 }), /snapshot/);
  assert.throws(() => ephemeralItems.normalize({ version: 1, capturedAt: 0,
    owners: { invalid: { rows: [], runtimeRecords: {} } } }), /identity/);
  assert.throws(() => ephemeralItems.snapshot(new Map([['one', room], ['two', room]]), {
    custodyOf: () => 'ephemeral', now: 100
  }), /Duplicate ephemeral item owner/);
}

// Accepted evidence must stay detached even for malformed raw quantities and
// nested runtime metadata. Validation limits also apply to the live producer.
{
  const rawQty = { forensic: [2.5] };
  const actor = { id: 'capture', inventory: [row('cloth', rawQty)],
    itemRuntimeRecords: { smg: [{ loaded: 3, weaponMods: { sight: { quality: 7 } } }] } };
  const room = { id: 'capture-room', enemies: new Map([[actor.id, actor]]) };
  const rooms = new Map([[room.id, room]]), options = { custodyOf: () => 'ephemeral', now: 100 };
  const state = ephemeralItems.snapshot(rooms, options), key = JSON.stringify([room.id, actor.id]);
  const accepted = copy(state);
  rawQty.forensic.push(99); actor.itemRuntimeRecords.smg[0].weaponMods.sight.quality = 999;
  assert.deepEqual(state, accepted, 'Live nested values leaked into accepted evidence');
  const restored = ephemeralItems.normalize(state);
  state.owners[key].runtimeRecords.smg[0].loaded = 100;
  state.owners[key].rows[0].qty.forensic[0] = 123;
  assert.deepEqual(restored, accepted, 'Disk normalization retained its input rows/records');
  assert.equal(Object.getOwnPropertyDescriptor(state.owners, key).writable, false);
  for (const now of [-1, NaN, Infinity, 0.5])
    assert.throws(() => ephemeralItems.snapshot(rooms, { ...options, now }), /snapshot/);
  actor.inventory = Array.from({ length: 4097 }, () => row('cloth', 1));
  assert.throws(() => ephemeralItems.snapshot(rooms, options), /holdings/);
  actor.inventory = [row('cloth', 1)]; actor.itemRuntimeRecords = [];
  assert.throws(() => ephemeralItems.snapshot(rooms, options), /holdings/);
  actor.itemRuntimeRecords = {}; actor.id = '';
  assert.throws(() => ephemeralItems.snapshot(rooms, options), /owner/);
}

function runtime() {
  const r = groundRuntime(), c = r.c;
  Object.assign(c, { npcItemProvenance, consumeNpcAmmo });
  for (const name of ['serverNpcItemProofSnapshot', 'serverStageNpcItemTransition', 'serverNpcConsumeCombatAmmo',
    'markRoomEnemyStructureDirty', 'serverRetireLocalNpcItems', 'serverRetireRestartNpcItems',
    'serverBurnDiscardedNpcWallet', 'roomEnemyDelete', 'clearRoomEnemies']) vm.runInContext(production(name), c);
  function actor(id, inventory, extra = {}) {
    const value = { id, dead: false, hp: 40, maxHp: 40, inventory: copy(inventory), loot: [], ...extra };
    r.room.enemies.set(id, value); return value;
  }
  function loadAccepted(disk) {
    for (const key of Object.keys(r.savesDb)) delete r.savesDb[key];
    Object.assign(r.savesDb, copy(disk)); rewardMarket.attachCatalog(r.savesDb.blackMarket, catalogs.itemCatalog.items);
    c.rooms.clear(); r.room.enemies.clear(); c.rooms.set(r.room.id, r.room);
    c.serverMonetaryReady = false;
  }
  return { ...r, actor, loadAccepted };
}

// Delete and clear use remaining physical inventory exactly once. Prepared
// corpse loot replaces its old inventory; future loot templates are excluded.
{
  const r = runtime(), { c, room } = r;
  try {
    const flat = r.actor('flat', [row('smg', 1), row('ammo9', 6)]);
    const instanced = r.actor('instance', [row('smg', 1), row('ammo9', 2)],
      { itemRuntimeRecords: { smg: [record('ui_smg_local_1', 3)] } });
    const template = r.actor('template', [row('food', 1)], { loot: [row('medkit', 99)] });
    const corpse = r.actor('corpse', [row('medkit', 5)],
      { dead: true, corpseLootPrepared: true, loot: [row('medkit', 2)] });
    r.opening();
    const witness = r.read('saves').ephemeralItemCustody;
    assert.equal(witness.owners[JSON.stringify([room.id, flat.id])].rows.length, 2);
    const oldBook = r.savesDb.blackMarket, old = copy(oldBook);
    assert(c.roomEnemyDelete(room, flat.id)); assert.equal(c.roomEnemyDelete(room, flat.id), false);
    assert.equal(c.serverRetireLocalNpcItems(room, flat), false);
    assert.equal(r.count('smg'), 1); assert.equal(r.count('ammo9'), 6);
    assert.equal(r.savesDb.blackMarket.itemFlowBlockers?.groundDrops?.ammo9, undefined,
      'A flat NPC kit fabricated a missing hidden magazine');
    assert.deepEqual(copy(oldBook), old);
    assert(c.clearRoomEnemies(room)); assert.equal(c.clearRoomEnemies(room), false);
    assert.equal(r.count('smg'), 2); assert.equal(r.count('ammo9'), 11);
    assert.equal(r.count('food'), 1); assert.equal(r.count('medkit'), 2);
    for (const removed of [flat, instanced, template, corpse]) {
      assert.deepEqual(copy(removed.inventory), []); assert.deepEqual(copy(removed.itemRuntimeRecords || {}), {});
    }
    c.persistSaves({ audit: true });
    assert.equal(Object.keys(r.read('saves').ephemeralItemCustody.owners).length, 0);
    for (const id of ['smg', 'ammo9', 'food', 'medkit']) {
      assert.equal(r.count(id, 'consumed'), 0); assert.equal(r.count(id, 'systemConsumed'), 0);
    }
  } finally { r.cleanup(); }
}

// Combat consumes the flat NPC inventory. Its magazine UI fields are mirrors,
// so retirement destroys only the remaining inventory rounds after that use.
{
  const r = runtime(), { c, room } = r;
  try {
    const local = r.actor('spent_flat', [row('smg', 1), row('ammo9', 6)], {
      equipment: { weapon: 'smg' }, weapon: 'smg', npcMagazineWeaponId: 'smg', npcMagazineLoaded: 6
    });
    const weapon = vm.runInContext('SERVER_WEAPONS.smg', c);
    assert.equal(c.serverNpcConsumeCombatAmmo(local, weapon).consumed, 1);
    assert.equal(local.npcMagazineLoaded, 5); assert.equal(r.count('ammo9', 'consumed'), 1);
    assert(c.roomEnemyDelete(room, local.id));
    assert.equal(r.count('ammo9'), 5, 'NPC magazine mirror duplicated flat inventory rounds');
    assert.equal(r.count('smg'), 1);
  } finally { r.cleanup(); }
}

// A canonical world actor remains owned by the world after a visible mirror
// disappears. It is excluded from both local retirement and restart witnesses.
{
  const r = runtime(), { c, room } = r;
  try {
    const zone = r.sim.upsertWorldZone({ id: 'persistent-physical', kind: 'battle', status: 'active',
      locationId: 'randomAshGrove', details: { partyEncounter: true, actors: [
        { id: 'world_actor', hp: 40, maxHp: 40, faction: 'uprava', inventoryVersion: 3,
          inventory: [row('cloth', 12)], loot: [] }
      ] } });
    const canonical = zone.details.actors[0];
    const mirror = r.actor('world_mirror', canonical.inventory, { worldBattleActorId: canonical.id,
      monetaryWalletEpoch: canonical.monetaryWalletEpoch, worldZoneId: zone.id, inventoryVersion: 3 });
    r.opening(); assert.equal(c.serverNpcWalletCustody(room, mirror), 'persistent');
    assert.equal(c.serverRetireLocalNpcItems(room, mirror), false);
    assert.equal(r.read('saves').ephemeralItemCustody.owners[JSON.stringify([room.id, mirror.id])], undefined);
    assert(c.roomEnemyDelete(room, mirror.id)); assert.equal(r.count('cloth'), 0);
    assert.deepEqual(copy(canonical.inventory), [row('cloth', 12)]);
    c.persistSaves({ audit: true }); assert.equal(r.count('cloth'), 0);
  } finally { r.cleanup(); }
}

// A rejected save restores the last accepted witness. Startup consumes that
// exact head, rather than a later uncommitted live edit, and does not respawn it.
{
  const r = runtime(), { c, room } = r;
  try {
    const local = r.actor('last_accepted', [row('cloth', 5)]); r.opening();
    const accepted = r.read('saves'), witness = r.savesDb.ephemeralItemCustody;
    local.inventory[0].qty = 99; r.fault('before-journal', true);
    assert.throws(() => c.persistSaves({ audit: true }), /before-journal failure/);
    assert.equal(r.savesDb.ephemeralItemCustody, witness);
    assert.equal(r.read('saves').ephemeralItemCustody.owners[JSON.stringify([room.id, local.id])].rows[0].qty, 5);
    r.clearFault(); r.loadAccepted(accepted);
    const before = r.savesDb.blackMarket, beforeCopy = copy(before);
    assert.equal(c.serverRetireRestartNpcItems(), 1); assert.equal(r.count('cloth'), 5);
    assert.equal(c.serverRetireRestartNpcItems(), 0); assert.equal(r.count('cloth'), 5);
    assert.deepEqual(copy(before), beforeCopy); assert.equal(room.enemies.size, 0);
    assert.equal(r.count('cloth', 'world'), 0); assert.equal(r.count('cloth', 'crafted'), 0);
    c.persistSaves(); assert.equal(Object.keys(r.read('saves').ephemeralItemCustody.owners).length, 0);
  } finally { r.cleanup(); }
}

// Invalid or unknown source proof is retained for diagnosis. Explicit bad
// instance records stay strict even on a flat-ammo NPC, without invented rounds.
{
  const r = runtime(), { c, room } = r;
  try {
    const local = r.actor('unproven', [row('retiredLocalItem', 2), row('cloth', 1.5), row('smg', 1), row('ammo9', 4)],
      { itemRuntimeRecords: { smg: [record('ui_smg_badlocal_1', 1000)] } });
    r.opening(); assert(c.roomEnemyDelete(room, local.id)); c.persistSaves();
    assert.equal(r.count('smg'), 1); assert.equal(r.count('ammo9'), 4);
    assert.equal(r.count('cloth'), 0); assert.equal(r.count('retiredLocalItem'), 0);
    const blocker = r.read('saves').blackMarket.itemFlowBlockers.groundDrops;
    assert(blocker.retiredLocalItem); assert(blocker.cloth); assert(blocker.ammo9);
    const forensic = Object.values(r.read('saves').physicalItemDestructionForensics).find(value => value.ownerId === local.id);
    assert(forensic); assert.equal(forensic.raw.rows.find(value => value.id === 'cloth').qty, 1.5);
    assert.equal(forensic.raw.runtimeRecords.smg[0].loaded, 1000);
    r.savesDb.ephemeralItemCustody = { version: 99, capturedAt: 0, owners: {} };
    const before = copy(r.savesDb);
    assert.throws(() => c.serverRetireRestartNpcItems(), /snapshot/);
    assert.deepEqual(copy(r.savesDb), before, 'Corrupt restart proof cleared its head or changed counters');
  } finally { r.cleanup(); }
}

for (const method of ['delete', 'restart']) for (const fault of ['before-journal', 'after-journal', 'before-world', 'before-saves']) {
  const r = runtime(), { c, room } = r;
  try {
    const local = r.actor('fault_local', [row('cloth', 5)]); r.opening();
    if (method === 'restart') r.loadAccepted(r.read('saves'));
    r.fault(fault, true);
    const retire = () => c.serverRunWorldEconomicMutation([], () => {
      if (method === 'delete') assert(c.roomEnemyDelete(room, local.id));
      else assert.equal(c.serverRetireRestartNpcItems(), 1);
      c.persistSaves(); r.world.sites.fixture.stockpile.water += 1; r.sim.save(true);
    });
    if (fault === 'before-journal') assert.throws(retire, /before-journal failure/);
    else { retire(); assert(r.store.needsRecovery()); }
    assert.equal(r.count('cloth'), 5);
    if (method === 'delete') assert.equal(c.roomEnemyDelete(room, local.id), false);
    else assert.equal(c.serverRetireRestartNpcItems(), 0);
    r.clearFault(); c.persistSaves({ audit: true });
    const disk = r.read('saves'); assert.equal(disk.blackMarket.itemFlows.byItem.cloth.destroyed, 5);
    assert.equal(Object.keys(disk.ephemeralItemCustody.owners).length, 0);
    assert.equal(r.read('world').sites.fixture.stockpile.water, 11);
    const reboot = createKromkaStateStore({ fs, writeJsonAtomic: (file, value) => fs.writeFileSync(file, JSON.stringify(value)),
      journalFile: r.files.journal, savesFile: r.files.saves, worldFile: r.files.world,
      usersFile: r.files.users, dangerEcologyFile: r.files.dangerEcology });
    assert.equal(reboot.recover(), false);
    r.loadAccepted(disk); assert.equal(c.serverRetireRestartNpcItems(), 0);
    assert.equal(r.count('cloth'), 5, `${method}/${fault}: restart counted local destruction twice`);
    assert.equal(room.enemies.size, 0);
  } finally { r.cleanup(); }
}

console.log('Ephemeral items OK: exact detached per-owner witnesses, actual delete/clear once, persistent-world exclusion, prepared corpse versus future template, flat/instanced ammo, accepted-head startup retirement, COW/forensics, and real joint journal faults/retry/restart without respawn or duplicate destruction.');
