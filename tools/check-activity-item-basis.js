#!/usr/bin/env node
'use strict';

// Execute the real finite reward grant, policy capture, bag/basis wrappers and
// joint journal. Authored quest identity, carry presentation and XP are fixtures.
const assert = require('node:assert/strict');
const vm = require('node:vm');
const crypto = require('node:crypto');
const rewardMarket = require('../src/server/reward-market');
const auction = require('../src/server/faction-market');
const lootBags = require('../src/server/loot-bags');
const { createWeaponModifications } = require('../src/server/weapon-modifications');
const modifications = require('../data/generated/kromka/weapon-modifications.json');
const tiers = require('../src/server/kromka-tiers');
const { runtime: basisRuntime, production } = require('./check-server-self-provision');
const copy = value => JSON.parse(JSON.stringify(value));
const catalogs = tiers.readTieredCatalogs(require('node:path').join(__dirname, '../data'));
const key = 'kromkaQuest:fixture_basis_reward';
function runtime({ weaponReward = false } = {}) {
  const r = basisRuntime(), { c, p } = r, shelf = auction.normalizeMarketStore();
  Object.assign(c, { lootBags, serverPremiumMultiplier: () => 1,
    serverKromkaQuestById: id => ({ id }), serverGrantXp: () => ({ gained: 0 }),
    serverAuctionStore: () => shelf, marketCreditShelfItems: auction.creditShelfItems,
    marketCreditShelfSilver: auction.creditShelfSilver,
    KROMKA_ARTIFACT_INDEXES: { byItem: {} },
    SERVER_PHYSICAL_WEAPON_MODS: createWeaponModifications(modifications, catalogs.itemCatalog.items),
    SERVER_WEAPON_MODIFICATION_CATALOG: Object.fromEntries(modifications.modifications.map(row => [row.id, row])),
    serverLimitItemsByCarry: (_player, _data, rows) => ({ items: rows }) });
  c.ZONE_RUNTIME.cityOf = () => ({ title: 'Fixture' });
  for (const name of ['serverWeaponModRefundMap', 'sanitizeServerWeaponModifications', 'serverApplyWeaponModificationEffects',
    'sanitizeServerWeaponRuntimeRecord', 'serverRestoreWeaponRuntimeRecords', 'serverCanonicalWeaponInventoryPresentation',
    'serverPayMarketProceeds', 'serverQueueMonetaryRecipient', 'serverDeliverEconomicRewardItems',
    'serverGrantActivityReward']) vm.runInContext(production(name), c);
  rewardMarket.bootstrap(r.savesDb.blackMarket, c.WORLD_ECONOMY.blackMarket, [{ id: 'medkit', qty: 1 },
    ...(weaponReward ? [{ id: 'pistol', qty: 1, records: [{ id: 'ui_pistol_reward_1', baseId: 'pistol', loaded: 2,
      condition: 100, weaponMods: {}, createdAt: Date.now() }] }] : [])], 'fixture-grant');
  rewardMarket.attachMoneyBudgetPolicy(r.savesDb.blackMarket, c.serverPlanActivityMoneyBudget);
  function grant(sequence = 1, touchWorld = false) {
    let result;
    c.serverRunWorldEconomicMutation([p], () => {
      c.serverSyncMonetaryLedger([p], true);
      result = c.serverGrantActivityReward(p, { key, sequence, tier: 1, mode: 'pve', baseMarks: 100,
        items: sequence === 1 ? { medkit: 1, ...(weaponReward ? { pistol: 1 } : {}) } : {} });
      c.persistActivePlayerState(p);
      if (touchWorld) { r.world.sites.fixture.stockpile.water += 1; r.sim.save(true); }
    });
    return result;
  }
  const eventId = sequence => crypto.createHash('sha256').update(`${p.characterId}:${key}:${sequence}`).digest('hex');
  const goods = id => r.own().goods[JSON.stringify(['bag', id])];
  const qty = id => c.serverInventoryQty(p.inventory, id);
  function seed() {
    r.gather('ammo9', 4); assert(c.serverConsumeOwnedItem(p, 'ammo9', 1));
    assert.equal(r.own().pending.knownQty, 1); assert.equal(goods('ammo9').qty, 3);
    c.persistActivePlayerState(p);
  }
  function assertGranted(sequence = 1) {
    const capture = r.captures.get(eventId(sequence));
    assert(capture, 'The real policy did not consume the accepted cost episode');
    const owner = capture.current.find(row => row.ownerKey === p.characterId);
    assert.equal(owner.selfProvision.knownQty, 1); assert.equal(owner.selfProvision.usedQty, 1);
    assert.equal(owner.selfProvision.unknownQty, 0); assert.equal(owner.resources.ammo9, 1);
    assert.equal(r.own().eventHead, sequence);
    assert.equal(r.own().pending.usedQty, 0, 'A grant resurrected the captured use episode');
    assert.equal(r.own().pending.cashBasisMicros, 0);
    assert.equal(qty('medkit'), 1); assert.equal(goods('medkit'), undefined, 'Reward became a known paid/gathered acquisition');
    assert(goods('ammo9'), 'Unrelated known ammunition lost its basis during reward delivery');
    assert.equal(goods('ammo9').lots[0].cashBasisMicros, 0);
  }
  return { ...r, grant, eventId, goods, qty, seed, assertGranted };
}
function restart(saved) {
  const r = runtime(), { c, p } = r, state = saved.characters[p.userId][p.characterId].state;
  Object.assign(p, copy(state), { inventory: [{ id: 'silver', qty: saved.accounts[p.userId].marks }, ...copy(state.inventory)] });
  r.savesDb.accounts = copy(saved.accounts);
  r.savesDb.rewardSettlements = copy(saved.rewardSettlements);
  r.savesDb.monetaryLedger = copy(saved.monetaryLedger);
  r.savesDb.economyObservation = copy(saved.economyObservation);
  r.savesDb.blackMarket = rewardMarket.attachCatalog(rewardMarket.normalizeState(saved.blackMarket,
    c.WORLD_ECONOMY.blackMarket), catalogs.itemCatalog.items);
  rewardMarket.attachMoneyBudgetPolicy(r.savesDb.blackMarket, c.serverPlanActivityMoneyBudget);
  return r;
}

function checks() {
{
  const r = runtime(); let reboot;
  try {
    r.seed(); const { c, p } = r;
    const previous = r.savesDb.blackMarket, before = copy(previous), epoch = r.own().epoch;
    const result = r.grant(); assert.equal(result.replay, false); r.assertGranted();
    assert(r.own().epoch > epoch, 'Reward inventory writes were replaced by an older basis head');
    assert.deepEqual(copy(previous), before, 'Reward publication mutated the old committed book');
    assert.equal(r.goods('ammo9').qty, 3); assert.equal(rewardMarket.stockCount(r.savesDb.blackMarket, 'medkit'), 0);
    const receipt = r.savesDb.blackMarket.receipts[r.eventId(1)], settled = copy(r.own());
    const inventory = copy(p.inventory), issued = r.savesDb.blackMarket.metrics.issued;
    assert(r.grant().replay); assert.deepEqual(copy(r.own()), settled); assert.deepEqual(copy(p.inventory), inventory);
    assert.equal(r.savesDb.blackMarket.metrics.issued, issued);
    const saved = r.read('saves'); assert.equal(saved.blackMarket.receipts[r.eventId(1)].budget, receipt.budget);
    reboot = restart(saved); assert(reboot.grant().replay);
    assert.equal(reboot.own().eventHead, 1); assert.equal(reboot.own().pending.usedQty, 0);
    assert.equal(reboot.qty('medkit'), 1); assert.equal(reboot.goods('ammo9').qty, 3);
    assert(reboot.c.serverConsumeOwnedItem(reboot.p, 'ammo9', 1));
    assert.equal(reboot.own().pending.knownQty, 1); assert.equal(reboot.own().pending.unknownQty, 0);
    assert.equal(reboot.own().pending.complete, true); assert.equal(reboot.goods('ammo9').qty, 2);
    assert.equal(reboot.grant(2).replay, false); reboot.assertGranted(2);
    assert.equal(reboot.goods('ammo9').qty, 2);
    assert(reboot.c.serverConsumeOwnedItem(reboot.p, 'medkit', 1));
    assert.equal(reboot.own().pending.unknownQty, 1, 'Granted medicine acquired invented cash basis');
    assert.equal(reboot.own().pending.knownQty, 0);
  } finally { reboot?.cleanup(); r.cleanup(); }
}

{
  const r = runtime({ weaponReward: true });
  try {
    r.seed(); assert.equal(r.grant().replay, false); r.assertGranted();
    assert.equal(r.qty('pistol'), 1);
    assert.equal(r.p.serverCombat.weapons.ui_pistol_reward_1.loaded, 2);
    assert.equal(r.c.serverItemBasisSnapshot(r.p).find(row => row.slot === 'mag:ui_pistol_reward_1').qty, 2);
    assert.equal(r.own().goods[JSON.stringify(['mag:ui_pistol_reward_1', 'ammo9'])], undefined,
      'A reward weapon magazine acquired invented paid basis');
    assert(r.c.serverConsumeOwnedItem(r.p, 'ammo9', 1));
    assert.equal(r.own().pending.knownQty, 1); assert.equal(r.own().pending.unknownQty, 0);
    assert.equal(r.own().pending.complete, true, 'Restoring a loaded reward outside the basis snapshot lost unrelated known rounds');
  } finally { r.cleanup(); }
}

for (const stage of ['before-journal', 'after-journal', 'before-world', 'before-saves']) {
  const r = runtime({ weaponReward: true }); let reboot;
  try {
    r.seed(); const acceptedBook = r.savesDb.blackMarket, before = copy(acceptedBook), oldDisk = r.read('saves');
    r.fault(stage, true);
    if (stage === 'before-journal') {
      assert.throws(() => r.grant(1, true), /before-journal failure/);
      assert.deepEqual(r.read('saves'), oldDisk, 'Unprepared reward published only part of its state');
    } else { assert.equal(r.grant(1, true).replay, false); assert(r.store.needsRecovery()); }
    r.assertGranted(); assert.equal(r.goods('ammo9').qty, 3);
    assert.deepEqual(copy(acceptedBook), before, 'A fault mutated the prior accepted book');
    r.clearFault(); r.c.persistActivePlayerState(r.p);
    const durable = r.read('saves');
    assert.equal(durable.blackMarket.receipts[r.eventId(1)].eventId, r.eventId(1));
    assert.equal(durable.characters[r.p.userId][r.p.characterId].state.inventory.find(row => row.id === 'medkit').qty, 1);
    assert.equal(r.read('world').sites.fixture.stockpile.water, 11);
    const settled = copy(r.own()), issued = durable.blackMarket.metrics.issued, inventory = copy(r.p.inventory);
    assert(r.grant().replay); assert.deepEqual(copy(r.own()), settled); assert.deepEqual(copy(r.p.inventory), inventory);
    assert.equal(r.savesDb.blackMarket.metrics.issued, issued);
    reboot = restart(durable); assert(reboot.grant().replay);
    assert.equal(reboot.own().eventHead, 1); assert.equal(reboot.own().pending.usedQty, 0);
    assert.equal(reboot.qty('medkit'), 1); assert.equal(rewardMarket.stockCount(reboot.savesDb.blackMarket, 'medkit'), 0);
    assert.equal(reboot.qty('pistol'), 1); assert.equal(reboot.p.serverCombat.weapons.ui_pistol_reward_1.loaded, 2);
    assert(reboot.c.serverConsumeOwnedItem(reboot.p, 'ammo9', 1));
    assert.equal(reboot.own().pending.knownQty, 1); assert.equal(reboot.own().pending.unknownQty, 0);
    assert.equal(reboot.own().pending.complete, true);
  } finally { reboot?.cleanup(); r.cleanup(); }
}

console.log('Activity item basis OK: actual finite grant publishes captured heads before bag writes, unrelated known ammo survives, awarded medicine stays unknown, captured use is not resurrected, COW and replay, and joint-journal fault/retry/restart once.');
}
module.exports = { runtime, restart };
if (require.main === module) checks();
