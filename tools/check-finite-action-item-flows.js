#!/usr/bin/env node
'use strict';

// Production action adapters and the real item book share the real saves journal.
// Runtime identity, authored costs and presentation are small isolated fixtures.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const vm = require('node:vm');
const { createRuntime } = require('./check-world-economic-mutation');
const residents = require('../src/server/base-residents');
const construction = require('../src/server/base-construction');
const sin = require('../src/server/account-sin');
const { createWeaponModifications } = require('../src/server/weapon-modifications');
const source = fs.readFileSync(require('node:path').join(__dirname, '../server.js'), 'utf8');
const copy = value => structuredClone(value);
function production(name) {
  const start = source.indexOf(`function ${name}(`), end = source.indexOf('\n}', start);
  assert(start >= 0 && end > start, name);
  return source.slice(start, end + 2);
}
function load(c, names) { for (const name of names) vm.runInContext(production(name), c); }
const qty = (rows, id) => (rows || []).filter(row => row.id === id).reduce((sum, row) => sum + row.qty, 0);
const flow = (r, id, field) => r.savesDb.blackMarket.itemFlows.byItem[id]?.[field] || 0;
const savedFlow = (r, id, field) => r.read('saves').blackMarket.itemFlows.byItem[id]?.[field] || 0;
function runtime() {
  const r = createRuntime(), c = r.context, caps = {};
  Object.assign(c, {
    serverItemStackLimit: id => caps[id] ?? 1000000000,
    serverMarkBlackMarketDirty: () => {},
    serverInventoryWeightWithEquipment: () => 0, serverCarryCapacity: () => 100,
    serverItemWeight: () => 1, sanitizeCarrySnapshot: () => {},
    syncServerInventorySnapshot: p => copy(p.inventory),
    mergeAuthoritativeCharacterState: (before, _client, p) => ({ ...before, ...copy(p) })
  });
  for (const id of ['pistol', 'ammo9', 'ore', 'weaponParts', 'electronics', 'blue']) c.SERVER_ITEM_IDS.add(id);
  load(c, ['serverRecordItemFlow', 'serverInventorySetRows', 'serverInventoryMergeRows',
    'serverOwnedItemQty', 'serverInventoryHasRequirements']);
  r.caps = caps;
  return r;
}
function persistMutation(r, mutate) {
  return r.context.serverRunWorldEconomicMutation([r.player], () => {
    const result = mutate(); r.context.persistActivePlayerState(r.player); return result;
  });
}

for (const fault of ['before-journal', 'before-saves']) {
  const r = runtime(), c = r.context, p = r.player;
  try {
    p.kromkaOnboarding = { issuedSupplies: {}, evidence: {} };
    const rows = [{ id: 'water', qty: 5 }, { id: 'silver', qty: 2 }];
    Object.assign(c, { buildTutorialSupplies: () => rows,
      emitKromkaOnboardingState: () => {}, emitAuthoritativePlayerState: () => {} });
    load(c, ['serverTakeTutorialSupplies']);
    r.caps.water = 2;
    const previousBook = r.savesDb.blackMarket, previousPlayer = copy(p);
    const previousFlow = flow(r, 'water', 'world');
    const actor = { kromkaOnboardingNpcId: 'yard_quartermaster' };
    const options = { plan: { version: 1, baseline: {}, legacyAllowance: {} }, blocked: true };
    r.fault(fault, true);
    const result = c.serverTakeTutorialSupplies(p, actor, rows, options);
    if (fault === 'before-journal') {
      assert.equal(result.ok, false);
      assert.equal(r.savesDb.blackMarket, previousBook, 'starter rollback retained a new COW item book');
      assert.deepEqual(JSON.parse(JSON.stringify(p)), JSON.parse(JSON.stringify(previousPlayer)));
      assert.equal(flow(r, 'water', 'world'), previousFlow);
      r.clearFault();
      assert.equal(c.serverTakeTutorialSupplies(p, actor, rows, options).ok, true);
    } else {
      assert.equal(result.ok, true);
      assert.equal(r.store.needsRecovery(), true);
      r.clearFault(); c.serverRequireStateRecovery();
    }
    assert.equal(qty(p.inventory, 'water'), 2);
    assert.equal(savedFlow(r, 'water', 'world') - previousFlow, 2, 'starter counted refused stack overflow');
    assert.equal(r.read('saves').monetaryLedger.sources.starter.totals.issued, 2);
    const book = r.savesDb.blackMarket;
    assert.equal(c.serverTakeTutorialSupplies(p, actor, [], options).issued.length, 0);
    assert.equal(r.savesDb.blackMarket, book, 'starter no-op rewrote its item book');
    assert.equal(flow(r, 'water', 'world') - previousFlow, 2);
  } finally { r.cleanup(); }
}

{
  const r = runtime(), c = r.context, p = r.player;
  try {
    Object.assign(c, { QUEST_DEFINITIONS: { delivery: { requirements: { items: { ore: 4, silver: 3 } },
      reward: { silver: 0, xp: 0, items: [] }, unlocks: [] } }, SERVER_QUEST_NEGOTIATION: {},
      sanitizeServerNpcQuestState: copy, serverNpcQuestRewardMultiplier: () => 1,
      serverGrantActivityReward: () => ({ marks: 0, xp: 0, items: [], shelved: [] }), publicEnemy: copy });
    load(c, ['performServerNpcQuestAction']);
    p.npcQuests = { delivery: 'active' }; p.inventory.push({ id: 'ore', qty: 2 });
    const request = { action: 'complete', questId: 'delivery' }, before = r.savesDb.blackMarket;
    assert.equal(c.performServerNpcQuestAction(p, {}, request).ok, false);
    assert.equal(r.savesDb.blackMarket, before);
    c.serverInventoryAdd(p, 'ore', 3);
    r.fault('before-journal');
    assert.throws(() => persistMutation(r, () => c.performServerNpcQuestAction(p, {}, request)), /before-journal/);
    assert.equal(qty(p.inventory, 'ore'), 1);
    assert.equal(qty(p.inventory, 'silver'), 97);
    assert.equal(flow(r, 'ore', 'consumed'), 4);
    assert.equal(before.itemFlows.byItem.ore?.consumed || 0, 0, 'quest mutated the old item book');
    assert.equal(savedFlow(r, 'ore', 'consumed'), 0);
    assert.equal(c.performServerNpcQuestAction(p, {}, request).ok, false, 'quest completion replay consumed twice');
    r.clearFault(); c.persistActivePlayerState(p);
    assert.equal(savedFlow(r, 'ore', 'consumed'), 4);
    assert.equal(r.read('saves').monetaryLedger.sources['item-costs'].totals.burned, 3);
    assert.equal(c.serverSyncMonetaryLedger([], true).lastAudit.gap, 0);
    assert.equal(r.savesDb.blackMarket.itemFlows.rates.ore.demandSamples, 4);
  } finally { r.cleanup(); }
}

{
  const r = runtime(), c = r.context, p = r.player;
  try {
    const weapon = { id: 'pistol', ammoType: 'ammo9', magSize: 30 };
    Object.assign(c, { SERVER_WEAPONS: { pistol: weapon },
      SERVER_WEAPON_MODIFICATION_SLOTS: new Set(['magazine']),
      SERVER_WEAPON_MODIFICATION_CATALOG: { compact: { id: 'compact', slot: 'magazine',
        cost: { water: 2, ammo9: 1, silver: 3 } } },
      serverWeaponModificationCompatible: () => true,
      serverRuntimeItemKey: id => id, serverResolveWeaponRuntimeRequest: (_p, id) => id,
      serverEquippedWeaponRuntimeEntries: () => [{ baseId: 'pistol', itemKey: 'pistol-runtime' }],
      serverCanonicalWeaponInventoryPresentation: () => ({}),
      serverEnsureCombatState: current => current.serverCombat,
      serverPlayerItemCondition: () => 100, sanitizeServerWeaponModifications: value => ({ ...value }),
      serverApplyWeaponModificationEffects: (_weapon, mods) => ({ ...weapon, magSize: mods.magazine ? 10 : 30 }),
      serverActiveWeaponSlot: () => 'weapon', serverActiveWeaponId: () => 'pistol',
      serverWeaponDef: () => weapon, serverCombatAck: () => ({}) });
    load(c, ['performServerModifyWeapon']);
    p.equipment = { weapon: 'pistol' };
    p.serverCombat = { weapons: { 'pistol-runtime': { loaded: 15, weaponMods: {}, condition: 100 } } };
    p.inventory.push({ id: 'water', qty: 4 }, { id: 'ammo9', qty: 10 });
    const request = { itemId: 'pistol', itemRuntimeId: 'pistol-runtime', modSlot: 'magazine', modificationId: 'compact' };
    const before = r.savesDb.blackMarket;
    r.caps.ammo9 = 12;
    assert.equal(c.performServerModifyWeapon(p, request).ok, false, 'full returned-ammo stack must refuse modification');
    assert.equal(qty(p.inventory, 'water'), 4);
    assert.equal(qty(p.inventory, 'silver'), 100);
    assert.equal(r.savesDb.blackMarket, before);
    r.caps.ammo9 = 100;
    r.fault('before-journal');
    assert.throws(() => persistMutation(r, () => c.performServerModifyWeapon(p, request)), /before-journal/);
    assert.equal(qty(p.inventory, 'water'), 2);
    assert.equal(qty(p.inventory, 'ammo9'), 14);
    assert.equal(flow(r, 'ammo9', 'consumed'), 1, 'returned magazine ammo hid the actual modification cost');
    assert.equal(flow(r, 'water', 'consumed'), 2);
    assert.equal(before.itemFlows.byItem.water?.consumed || 0, 0);
    assert.equal(c.performServerModifyWeapon(p, request).changed, false);
    assert.equal(flow(r, 'ammo9', 'consumed'), 1);
    r.clearFault(); c.persistActivePlayerState(p);
    assert.equal(savedFlow(r, 'water', 'consumed'), 2);
    assert.equal(r.read('saves').monetaryLedger.sources['item-costs'].totals.burned, 3);
    assert.equal(c.serverSyncMonetaryLedger([], true).lastAudit.gap, 0);
  } finally { r.cleanup(); }
}

{
  const r = runtime(), c = r.context, p = r.player;
  try {
    const base = { accountId: p.userId, tier: 1, rights: { granted: true },
      residentStates: { helper: { recruited: true, personalQuestStarted: true } },
      objects: [{ id: 'fixture-object', typeId: 'fixture-building' }] };
    r.savesDb.personalBases = { [p.userId]: base };
    p.locationId = 'personalBase'; p.roomId = `personalBase#${p.userId}`;
    p.inventory.push({ id: 'water', qty: 5 });
    const handlers = new Map();
    Object.assign(c, { socket: { id: p.id, on: (name, handler) => handlers.set(name, handler) },
      serverPersonalBaseForAccount: () => base, serverPersonalBaseHostAccountId: () => p.userId,
      serverPersonalBaseAccess: () => ({ isOwner: true, visit: true }),
      KROMKA_BASE_RESIDENT_CATALOG: { residents: [{ id: 'helper', questRequirement: { itemId: 'water', qty: 3 } }] },
      KROMKA_BASE_BUILDING_CATALOG: { objects: [{ id: 'fixture-building', cost: { water: 10, scrap: 6 } }] },
      serverApplyResidentAction: residents.applyResidentAction, serverRemoveBaseObject: construction.removeObject,
      emitServerPersonalBaseState: () => ({}), publicServerPersonalBase: () => ({}),
      serverForgetResidentBonuses: () => {}, serverApplyDerivedVitals: () => {} });
    load(c, ['serverGrantItems']);
    const start = source.indexOf("  socket.on('personalBaseAction',"), end = source.indexOf('\n  });', start);
    assert(start >= 0 && end > start);
    vm.runInContext(source.slice(start, end + '\n  });'.length), c);
    const invoke = data => { let result; handlers.get('personalBaseAction')(data, value => { result = value; }); return result; };
    const request = { action: 'resident', residentAction: 'completeQuest', residentId: 'helper' };
    r.fault('before-journal');
    assert.throws(() => invoke(request), /before-journal/);
    assert.equal(qty(p.inventory, 'water'), 2);
    assert.equal(flow(r, 'water', 'consumed'), 3);
    assert.equal(invoke(request).ok, false);
    assert.equal(flow(r, 'water', 'consumed'), 3);
    r.clearFault(); c.persistActivePlayerState(p);
    assert.equal(savedFlow(r, 'water', 'consumed'), 3);
    r.caps.water = 4; r.caps.scrap = 1;
    assert.equal(invoke({ action: 'remove', objectId: 'fixture-object' }).ok, true);
    assert.equal(qty(p.inventory, 'water'), 4);
    assert.equal(qty(p.inventory, 'scrap'), 1);
    assert.equal(savedFlow(r, 'water', 'recycled'), 2, 'demolition counted unplaced refund overflow');
    assert.equal(savedFlow(r, 'scrap', 'recycled'), 1);
    assert.equal(invoke({ action: 'remove', objectId: 'fixture-object' }).ok, false);
    assert.equal(flow(r, 'water', 'recycled'), 2);
  } finally { r.cleanup(); }
}

for (const fault of ['before-journal', 'before-saves']) {
  const r = runtime(), c = r.context, p = r.player;
  try {
    Object.assign(c, { serverAccountSinActive: () => true, creditSin: sin.creditSin });
    load(c, ['serverConvertSinCassettes']);
    r.savesDb.accounts[p.userId].ledger = [];
    p.inventory.push({ id: 'blue', qty: 4 });
    const before = r.savesDb.blackMarket;
    r.fault(fault, true);
    const credited = c.serverConvertSinCassettes(p);
    if (fault === 'before-journal') {
      assert.equal(credited, 0);
      assert.equal(qty(p.inventory, 'blue'), 4);
      assert.equal(r.savesDb.accounts[p.userId].sin, 0);
      assert.equal(r.savesDb.blackMarket, before, 'failed account conversion retained the item counter');
      r.clearFault(); assert.equal(c.serverConvertSinCassettes(p), 4);
    } else {
      assert.equal(credited, 4); assert.equal(r.store.needsRecovery(), true);
      r.clearFault(); c.serverRequireStateRecovery();
    }
    assert.equal(savedFlow(r, 'blue', 'systemConsumed'), 4);
    assert.equal(savedFlow(r, 'blue', 'consumed'), 0);
    assert.equal(r.savesDb.blackMarket.itemFlows.rates.blue.demandSamples, 0);
    assert.equal(r.read('saves').accounts[p.userId].sin, 4);
    assert.equal(c.serverConvertSinCassettes(p), 0);
    assert.equal(flow(r, 'blue', 'systemConsumed'), 4);
  } finally { r.cleanup(); }
}

{
  const r = runtime(), c = r.context, p = r.player;
  try {
    Object.assign(c, { KROMKA_ITEM_INDEXES: { byId: { water: {}, pistol: {} } },
      SERVER_PHYSICAL_WEAPON_MODS: createWeaponModifications({ slots: [{ id: 'barrel' }], modifications: [],
        weapons: [], legacy: { retired: { cost: { water: 3 } } } }, [{ id: 'pistol' }, { id: 'water' }]) });
    load(c, ['serverWeaponModRefundMap', 'migrateSavedPhysicalWeaponMods', 'serverClaimWeaponModRefunds']);
    const state = { inventory: { pistol: 1 }, itemRuntime: { pistol: { baseId: 'pistol', weaponMods: { barrel: 'retired' } } } };
    c.migrateSavedPhysicalWeaponMods(state); c.migrateSavedPhysicalWeaponMods(state);
    assert.deepEqual(copy(state.weaponModificationRefunds), { water: 3 });
    assert.equal(flow(r, 'water', 'recycled'), 0, 'pending migration entitlement became a second physical owner');
    p.weaponModificationRefunds = copy(state.weaponModificationRefunds);
    p.inventory.push({ id: 'water', qty: 2 });
    r.caps.water = 3;
    r.fault('before-journal');
    assert.throws(() => persistMutation(r, () => c.serverClaimWeaponModRefunds(p)), /before-journal/);
    assert.equal(qty(p.inventory, 'water'), 3);
    assert.deepEqual(copy(p.weaponModificationRefunds), { water: 2 });
    assert.equal(flow(r, 'water', 'recycled'), 1);
    assert.deepEqual(copy(c.serverClaimWeaponModRefunds(p)), {});
    r.clearFault(); c.persistActivePlayerState(p);
    p.weaponModificationRefunds = copy(r.read('saves').characters[p.userId][p.characterId].state.weaponModificationRefunds);
    c.serverInventoryRemove(p, 'water', 2);
    assert.deepEqual(copy(c.serverClaimWeaponModRefunds(p)), { water: 2 });
    c.persistActivePlayerState(p);
    assert.equal(savedFlow(r, 'water', 'recycled'), 3);
    assert.deepEqual(copy(p.weaponModificationRefunds), {});
    assert.deepEqual(copy(c.serverClaimWeaponModRefunds(p)), {});
    assert.equal(flow(r, 'water', 'recycled'), 3);
  } finally { r.cleanup(); }
}

console.log('Finite action item flows OK: actual starter source, quest/mod/resident consumption, cassette system conversion, demolition and migration refunds, capped placement, refusal/replay, COW rollback and real journal recovery.');
