#!/usr/bin/env node
'use strict';

// Execute production cache withdrawal/commit, physical weapon restoration, live
// basis wrappers and the real joint journal. The cache is already opened; access,
// carrying capacity and public presentation are fixture boundaries.
const assert = require('node:assert/strict');
const vm = require('node:vm');
const path = require('node:path');
const rewardMarket = require('../src/server/reward-market');
const explorationCaches = require('../src/server/exploration-caches');
const { createWeaponModifications } = require('../src/server/weapon-modifications');
const modifications = require('../data/generated/kromka/weapon-modifications.json');
const tiers = require('../src/server/kromka-tiers');
const { runtime: basisRuntime, production } = require('./check-server-self-provision');
const copy = value => JSON.parse(JSON.stringify(value));
const catalogs = tiers.readTieredCatalogs(path.join(__dirname, '../data'));

function runtime() {
  const r = basisRuntime(), { c, p } = r;
  const identity = { ownerId: p.characterId, locationId: 'fixture', defId: 'fixture_basis_cache' };
  const container = { id: 'fixture_cache', managedRewardContainer: true, cacheOwnerId: identity.ownerId,
    cacheJournalDefId: identity.defId, cacheOpened: true, x: 0, z: 0,
    loot: [{ id: 'medkit', qty: 1 }, { id: 'pistol', qty: 1 }] };
  Object.assign(c, { explorationCaches, KROMKA_ARTIFACT_INDEXES: { byItem: {} },
    SERVER_PHYSICAL_WEAPON_MODS: createWeaponModifications(modifications, catalogs.itemCatalog.items),
    SERVER_WEAPON_MODIFICATION_CATALOG: Object.fromEntries(modifications.modifications.map(row => [row.id, row])),
    serverLimitItemsByCarry: (_player, _data, rows) => ({ items: rows }),
    sanitizeLootRequest: () => [], publicWorldContainer: value => value });
  for (const name of ['serverWeaponModRefundMap', 'sanitizeServerWeaponModifications', 'serverApplyWeaponModificationEffects',
    'sanitizeServerWeaponRuntimeRecord', 'serverRestoreWeaponRuntimeRecords', 'serverCanonicalWeaponInventoryPresentation',
    'serverExplorationAccessError', 'serverOpenExplorationCache', 'serverCommitExplorationTransaction',
    'serverLootExplorationCache']) vm.runInContext(production(name), c);
  r.savesDb.explorationCaches = explorationCaches.stageOpen(explorationCaches.normalizeState(), { ...identity,
    loot: container.loot, itemRecords: { pistol: [{ id: 'ui_pistol_cache_1', baseId: 'pistol', loaded: 2,
      condition: 100, weaponMods: {}, createdAt: Date.now() }] }, now: Date.now() }).state;
  function take() { return c.serverLootExplorationCache(p, r.room, copy(container), { mode: 'all' }); }
  const entry = () => explorationCaches.getEntry(r.savesDb.explorationCaches, ...Object.values(identity));
  const goods = (id, slot = 'bag') => r.own()?.goods[JSON.stringify([slot, id])];
  const qty = id => c.serverInventoryQty(p.inventory, id);
  function seed() {
    r.gather('ammo9', 4); assert(c.serverConsumeOwnedItem(p, 'ammo9', 1));
    assert.equal(r.own().pending.knownQty, 1); c.persistActivePlayerState(p);
  }
  function assertTaken() {
    assert.equal(c.players.get(p.id), p, 'A draft replaced the authoritative player identity');
    assert(entry().claimedAt > 0); assert.equal(entry().loot.length, 0);
    assert.equal(qty('medkit'), 1); assert.equal(qty('pistol'), 1);
    assert.equal(goods('medkit'), undefined); assert.equal(goods('pistol'), undefined);
    assert.equal(p.serverCombat.weapons.ui_pistol_cache_1.loaded, 2);
    assert.equal(c.serverItemBasisSnapshot(p).find(row => row.slot === 'mag:ui_pistol_cache_1').qty, 2);
    assert.equal(goods('ammo9', 'mag:ui_pistol_cache_1'), undefined, 'Found ammunition acquired invented basis');
    assert.equal(goods('ammo9').qty, 3, 'Cache draft adoption lost unrelated known rounds');
    assert.equal(r.own().pending.knownQty, 1); assert.equal(r.own().pending.unknownQty, 0);
    assert.equal(r.own().eventHead, 0, 'Cache withdrawal consumed an activity cost episode');
  }
  function assertReplay() {
    const before = copy(r.savesDb.blackMarket), player = copy(p), journal = copy(r.savesDb.explorationCaches);
    assert.equal(take().ok, false, 'An already claimed cache was withdrawn twice');
    assert.deepEqual(copy(r.savesDb.blackMarket), before); assert.deepEqual(copy(p), player);
    assert.deepEqual(copy(r.savesDb.explorationCaches), journal);
  }
  return { ...r, identity, take, entry, goods, qty, seed, assertTaken, assertReplay };
}

function restart(saved) {
  const r = runtime(), { c, p } = r, state = saved.characters[p.userId][p.characterId].state;
  Object.assign(p, copy(state), { inventory: [{ id: 'silver', qty: saved.accounts[p.userId].marks }, ...copy(state.inventory)] });
  for (const field of ['accounts', 'characters', 'rewardSettlements', 'monetaryLedger', 'economyObservation', 'explorationCaches'])
    if (saved[field] !== undefined) r.savesDb[field] = copy(saved[field]);
  r.savesDb.blackMarket = rewardMarket.attachCatalog(rewardMarket.normalizeState(saved.blackMarket,
    c.WORLD_ECONOMY.blackMarket), catalogs.itemCatalog.items);
  return r;
}

function assertDurable(r) {
  const saved = r.read('saves'), { c, p } = r, state = saved.characters[p.userId][p.characterId].state;
  assert.deepEqual(copy(c.serverItemBasisOwner(saved.blackMarket.budgetTelemetry, p.characterId).state), copy(r.own()));
  assert.deepEqual(state.inventory, copy(p.inventory).filter(row => row.id !== 'silver'));
  assert.equal(state.serverCombat.weapons.ui_pistol_cache_1.loaded, 2);
  assert(explorationCaches.getEntry(saved.explorationCaches, ...Object.values(r.identity)).claimedAt > 0);
  return saved;
}

function verifyRestart(saved) {
  const reboot = restart(saved);
  try {
    reboot.assertTaken(); reboot.assertReplay();
    assert(reboot.c.serverConsumeOwnedItem(reboot.p, 'ammo9', 1));
    assert.equal(reboot.own().pending.knownQty, 2); assert.equal(reboot.own().pending.unknownQty, 0);
    assert.equal(reboot.own().pending.complete, true, 'A restored loaded magazine invalidated unrelated known ammo');
    assert(reboot.c.serverConsumeOwnedItem(reboot.p, 'medkit', 1));
    assert.equal(reboot.own().pending.unknownQty, 1, 'Found medicine acquired invented basis');
  } finally { reboot.cleanup(); }
}

{
  const r = runtime();
  try {
    r.seed(); const previous = r.savesDb.blackMarket, before = copy(previous), epoch = r.own().epoch;
    assert(r.take().ok); r.assertTaken();
    assert(r.own().epoch > epoch, 'The accepted draft had no durable inventory transition');
    assert.deepEqual(copy(previous), before, 'Cache adoption mutated the prior committed book');
    const saved = assertDurable(r); r.assertReplay(); verifyRestart(saved);
  } finally { r.cleanup(); }
}

for (const stage of ['before-journal', 'after-journal', 'before-world', 'before-saves']) {
  const r = runtime();
  try {
    r.seed(); const previous = r.savesDb.blackMarket, before = copy(previous), oldDisk = r.read('saves');
    const player = copy(r.p), journal = r.savesDb.explorationCaches;
    r.world.sites.fixture.stockpile.water += 1;
    r.sim.withDeferredPersistence(() => r.sim.save(true)); r.fault(stage, true);
    const result = r.take();
    if (stage === 'before-journal') {
      assert.equal(result.ok, false); assert.match(result.error, /сохранить/);
      assert.deepEqual(copy(r.p), player, 'A direct unprepared failure left a draft adopted live');
      assert.equal(r.savesDb.blackMarket, previous); assert.equal(r.savesDb.explorationCaches, journal);
      assert.deepEqual(r.read('saves'), oldDisk);
      r.clearFault(); assert(r.take().ok, 'A rolled-back direct transaction could not retry');
    } else {
      assert(result.ok, JSON.stringify(result)); assert(r.store.needsRecovery());
      r.clearFault(); r.c.persistActivePlayerState(r.p);
    }
    r.assertTaken(); assert.deepEqual(copy(previous), before);
    const saved = assertDurable(r); assert.equal(r.read('world').sites.fixture.stockpile.water, 11);
    r.assertReplay(); verifyRestart(saved);
  } finally { r.cleanup(); }
}

// Outer-frame preparation occurs after the cache helper returns. Keep every
// pending domain mutation, including a later independent actor, for one retry.
{
  const r = runtime(), { c, p, second } = r;
  try {
    Object.assign(second, { equipment: { weapon: 'pistol', offhand: '' }, equipmentRuntime: { weapon: 'ui_pistol_second' },
      itemConditions: {}, serverCombat: { weapons: { ui_pistol_second: { weaponId: 'pistol', loaded: 0, condition: 100 } },
        spentTokens: {} } });
    r.seed(); c.persistActivePlayerState(second);
    const oldDisk = r.read('saves'), previous = r.savesDb.blackMarket, before = copy(previous);
    r.fault('before-journal', true);
    assert.throws(() => c.serverRunWorldEconomicMutation([p, second], () => {
      assert(r.take().ok); c.serverInventoryAdd(second, 'ore', 1, { kind: 'gather' });
      c.serverInventoryRemove(second, 'silver', 3); c.serverRecordMonetaryFlow('fixture-cache-batch', { burned: 3 });
      c.persistActivePlayerState(second); r.world.sites.fixture.stockpile.water += 1; r.sim.save(true);
    }), /before-journal failure/);
    r.assertTaken(); assert.equal(c.serverInventoryQty(second.inventory, 'silver'), 17);
    const later = copy(c.serverItemBasisOwner(r.savesDb.blackMarket.budgetTelemetry, second.characterId).state);
    assert.equal(later.goods[JSON.stringify(['bag', 'ore'])].qty, 1);
    assert.deepEqual(r.read('saves'), oldDisk); assert.deepEqual(copy(previous), before);
    r.clearFault(); assert(c.persistActivePlayerStates([p, second]));
    const saved = assertDurable(r);
    assert.equal(saved.accounts[second.userId].marks, 17);
    assert.deepEqual(copy(c.serverItemBasisOwner(saved.blackMarket.budgetTelemetry, second.characterId).state), later,
      'An earlier cache rollback erased a later independent basis head');
    assert.equal(saved.characters[second.userId][second.characterId].state.inventory.find(row => row.id === 'ore').qty, 1);
    assert.equal(r.read('world').sites.fixture.stockpile.water, 11);
    r.assertReplay(); verifyRestart(saved);
  } finally { r.cleanup(); }
}

console.log('Exploration item basis OK: real cache draft adoption and loaded magazines persist with the live owner basis; unrelated ammo stays known and found items unknown; COW, replay and four joint-journal fault/retry/restart stages; direct unprepared rollback and outer-frame pending mutations (including later wallet/basis heads) retain their distinct contracts.');
