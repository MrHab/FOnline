#!/usr/bin/env node
'use strict';
// Accepted production source/pickup/sale/buy/reload/use/capture functions and
// the real journal; geometry, transport and authenticated fixture identity only.
const assert = require('node:assert/strict');
const vm = require('node:vm');
const { runtime, production } = require('./check-server-self-provision');
const income = require('../src/server/reward-income-attribution');
const telemetry = require('../src/server/reward-budget-telemetry');
const control = require('../src/server/reward-budget-control');
const reward = require('../src/server/reward-market');
const lootBags = require('../src/server/loot-bags');
const clone = value => structuredClone(value), plain = value => JSON.parse(JSON.stringify(value));
function setup() {
  const r = runtime(), { c, p } = r;
  Object.assign(c, { lootBags, rewardIncomeAttribution: income, serverRewardIncomeCommodity: undefined,
    locationPvpMode: () => 'pve', serverRewardMarketTrades: () => [],
    quoteBlackMarketSale: reward.quoteSale, applyBlackMarketSale: reward.applySale,
    serverValidateWeaponRuntimeRemoval: () => ({ ok: true, runtimeIds: [], ammoReturns: [] }),
    serverCaptureWeaponRuntimeRecords: () => [], serverFinalizeWeaponRuntimeRemoval: () => {},
    serverCarryCapacityAfterRuntimeRemovals: () => 100, serverBlackMarketTradeMarket: () => ({}),
    publicEnemy: actor => ({ id: actor.id }), scheduleServerPublicEventPersist: () => {}, refreshRoomWorldState: () => {},
    serverNpcIsNaturalCreature: enemy => enemy.natural === true, serverNpcHoldsTraderBalance: () => false,
    serverCheckSettledNpcCurrency: () => {}, isRoomWalkableWorld: () => true,
    roomTileDims: () => ({ w: 10, h: 10 }), worldToTile: () => ({ tx: 0, tz: 0 }),
    serverPlaceLootBag: (room, bag) => { room.lootBags ||= new Map(); room.lootBags.set(bag.id, bag); return bag; }
  });
  for (const name of ['serverRewardIncomeCommodity', 'serverRewardIncomeSourceKey', 'serverRegisterNpcIncomeSource',
    'serverTakeNaturalIncomeSource', 'serverReceiveNaturalIncomeRows', 'serverBlackMarketAccepts', 'serverBlackMarketItemPrice',
    'serverRequestedWeaponRuntimeIds', 'serverTradeRequestRows', 'serverWeaponRuntimeReturnedAmmoRows',
    'serverBuildTradeInventory', 'performServerBlackMarketSale', 'serverFinishNpcBagSource', 'serverDropNpcLootBag'])
    vm.runInContext(production(name), c);
  const config = c.WORLD_ECONOMY.blackMarket;
  const caravan = { id: 'caravan', ecologyCaravanMerchant: true };
  const qty = id => c.serverInventoryQty(p.inventory || [], id);
  function trade(buys, sells) {
    const book = r.savesDb.blackMarket, now = Date.now(); reward.maintenanceProcurement(book, config, c.serverBlackMarketItemPrice, now);
    const staged = reward.stageTransaction(book, [...buys, ...sells].map(row => row.id));
    const sell = sells.length ? reward.quoteSale(staged, config, sells, c.serverBlackMarketItemPrice,
      c.serverBlackMarketAccepts, { coefficient: config.caravanBuy.pve, now }) : { ok: true, total: 0 };
    assert(sell.ok, JSON.stringify(sell)); if (sells.length) assert(reward.applySale(staged, config, sell, c.serverBlackMarketItemPrice, now).ok);
    const buy = reward.buySupplies(staged, config, buys, 'pve', () => [], now); assert(buy.ok);
    let result; c.serverRunWorldEconomicMutation([p], () => {
      result = c.performServerBlackMarketSale(r.room, caravan, { buys, sells, marketRevision: book.revision,
        expectedBuyTotal: buy.total, expectedSellTotal: sell.total }, p); assert(result.ok, JSON.stringify(result));
    });
    return result;
  }
  function pickup({ natural = true } = {}) {
    const enemy = { id: `natural_${natural}`, natural, rewardMarketSettled: true, x: 0, z: 0,
      generatedNaturalLoot: [{ id: 'trophy_rat', qty: 8 }], loot: [{ id: 'trophy_rat', qty: 8 }],
      inventory: [{ id: 'trophy_rat', qty: 8 }] };
    const bag = c.serverDropNpcLootBag(r.room, enemy); assert(bag); assert.equal(enemy.inventory.length, 0);
    const before = plain(bag.loot), rows = plain(bag.loot); bag.loot = [];
    c.serverRunWorldEconomicMutation([p], () => {
      c.serverReceiveNaturalIncomeRows(p, r.room, bag, before, bag.loot, rows); c.persistActivePlayerState(p);
    });
    return bag;
  }
  return { ...r, qty, config, trade, pickup };
}
function run({ restart = false, natural = true, unrelatedDebit = false } = {}) {
  const r = setup();
  try {
    const { c, p, config } = r;
    const tcfg = c.serverRewardTelemetryConfig(), now = Date.now();
    // Actual accepted history is separate from current consumption.
    let warm;
    for (let n = 0; n < tcfg.minCompletions; n++) {
      const at = now - 3600000 + Math.floor(n * 3500000 / tcfg.minCompletions);
      warm = telemetry.recordUse(warm, { ownerKey: p.characterId, at,
        acceptedOperationId: `warm:${n}`, items: [{ id: 'ammo9', qty: 1 }] }, tcfg);
      warm = telemetry.captureActivity(warm, { ownerKeys: [p.characterId], eventId: `warm:${n}`,
        routeKey: 'income-route', profileKey: 'combat-v1', now: at }, tcfg).state;
    }
    r.savesDb.blackMarket.budgetTelemetry = warm;
    r.pickup({ natural });
    reward.noteDemand(r.savesDb.blackMarket, config, 'trophy_rat', 8);
    const marks = r.qty('silver'), sale = r.trade([], [{ id: 'trophy_rat', qty: 8 }]);
    assert.equal(r.qty('silver'), marks + sale.sellTotal); assert(sale.sellTotal > 0);
    if (unrelatedDebit) c.serverInventoryRemove(p, 'silver', sale.sellTotal);
    r.savesDb.blackMarket.stock.ammo9 = [{ qty: 8, c: 100, t: Date.now(), source: 'actual-fixture-stock' }];
    const bought = r.trade([{ id: 'ammo9', qty: 2 }], []), unitCost = bought.buyTotal / 2;
    assert(Number.isInteger(unitCost));
    const paidHead = r.savesDb.accounts[p.userId].rewardIncomeCashHead;
    if (restart) {
      const saved = r.read('saves');
      r.savesDb.blackMarket = reward.attachCatalog(reward.normalizeState(saved.blackMarket, config), c.KROMKA_ITEM_CATALOG?.items
        || require('../src/server/kromka-tiers').readTieredCatalogs('data').itemCatalog.items);
      r.savesDb.accounts[p.userId] = require('../src/server/account-sin').normalizeAccountStore({
        [p.userId]: saved.accounts[p.userId] })[p.userId];
      assert.equal(r.savesDb.accounts[p.userId].rewardIncomeCashHead, paidHead);
    }
    const shotAt = Date.now(); assert(c.serverApplyReload(p, {}, shotAt).ok); assert(r.shot('income-paid-round', shotAt + 100).ok);
    const completedAt = Math.max(Date.now(), shotAt + 200);
    c.Date = class extends Date { static now() { return completedAt; } };
    const captured = c.serverCaptureItemBasis(telemetry.captureActivity(r.savesDb.blackMarket.budgetTelemetry, {
      ownerKeys: [p.characterId], eventId: 'income-event', routeKey: 'income-route', profileKey: 'combat-v1', now: completedAt
    }, tcfg), 'income-event');
    const proof = captured.proof, measured = proof.current[0];
    assert.equal(measured.resources.ammo9, 1); assert.equal(measured.selfProvision.knownQty, 1);
    assert.equal(measured.selfProvision.cashBasisMicros, unitCost * 1000000);
    const known = control.activityCostEvidence(proof).owners.get(p.characterId).resources;
    const credit = income.verifiedCredit(captured.scopedIncomeCredits, proof, p.characterId, known, 0, proof.at);
    assert.equal(credit.amount, natural && !unrelatedDebit ? Math.min(unitCost, sale.sellTotal) : 0);
    // Same real native preview, same accepted cost proof: only the minted scope
    // may lower the owner floor. No global completeness declaration is made.
    assert.equal(proof.complete, true, JSON.stringify(proof.reasons));
    const at = proof.at, cfg = control.normalizeConfig({ mode: 'active', windowHours: 2 });
    const state = { ...control.normalizeState(null, at), liveVersion: 1,
      window: { id: Math.floor(at / 7200000), allowance: 0, reserved: 0, targetAllowance: 0,
        authoredAdmissionUpper: 0, mandatoryPersonalReserved: 0, fundingPermissionReserved: 0, targetShortfall: 0 } };
    const event = { eventId: proof.eventId, now: at, authoredBudget: 100, baseMarks: 100,
      tier: 1, mode: 'pve', participants: [{ id: p.characterId, contribution: 1 }],
      economyContext: { routeKey: proof.routeKey, profileKey: proof.profileKey } };
    event.authoredBudget = reward.activityMoneyBudget(config, event);
    const args = { controlState: state, telemetryState: captured.state, event, config: cfg,
      decision: { canApply: true, at, validUntil: at + 60000, policyRevision: 0, factorBps: 0 },
      previewMoney: amount => reward.previewActivityMoney(r.savesDb.blackMarket, config, event, amount),
      viabilitySnapshot: { proof, profileHash: proof.profileHash, supplies: [], scopedIncomeCredits: captured.scopedIncomeCredits } };
    const scoped = control.planActivity(args), uncredited = control.planActivity({ ...args,
      viabilitySnapshot: { ...args.viabilitySnapshot, scopedIncomeCredits: undefined } });
    assert.equal(scoped.meta.verifiedIncomeCredit, credit.amount);
    assert(scoped.moneyBudget <= uncredited.moneyBudget);
    if (credit.amount) assert(scoped.moneyBudget < uncredited.moneyBudget);
    const current = r.savesDb.blackMarket, staged = reward.stageTransaction(current, []);
    reward.attachMoneyBudgetPolicy(staged, ({ previewMoney, authoredBudget }) => {
      assert.equal(authoredBudget, event.authoredBudget);
      return control.planActivity({ ...args, previewMoney });
    });
    const actual = reward.awardActivity(staged, config, { ...event, allowGear: false });
    assert.equal(actual.budget, scoped.moneyBudget); assert.equal(actual.budgetPolicy.verifiedIncomeCredit, credit.amount);
    r.savesDb.blackMarket = reward.commitTransaction(staged, current);
    c.serverRunWorldEconomicMutation([p], () => {
      c.serverInventoryAdd(p, 'silver', actual.awards[0].marks); c.persistActivePlayerState(p);
    });
    const saved = r.read('saves'); assert.equal(saved.blackMarket.receipts[event.eventId].budget, scoped.moneyBudget);
    income.normalizeState(saved.blackMarket.budgetTelemetry.incomeAttribution, tcfg);
    reward.attachMoneyBudgetPolicy(r.savesDb.blackMarket, () => { throw new Error('Receipt replay invoked attribution twice'); });
    assert(reward.awardActivity(r.savesDb.blackMarket, config, event).replay);
    assert.equal(income.verifiedCredit(plain(captured.scopedIncomeCredits), proof, p.characterId, known, 0, at).amount, 0);
    telemetry.normalizeState(captured.state, tcfg);
    return { sale: sale.sellTotal, costPerRound: unitCost, consumedCredit: credit.amount,
      cashOnlyBudget: uncredited.moneyBudget, scopedBudget: scoped.moneyBudget, cashHead: paidHead };
  } finally { r.cleanup(); }
}
const results = [run(), run({ restart: true }), run({ natural: false }), run({ unrelatedDebit: true })];
function servicesAndFaults() {
  const r = setup();
  try {
    const { c, p, config } = r;
    r.pickup(); reward.noteDemand(r.savesDb.blackMarket, config, 'trophy_rat', 8);
    const sale = r.trade([], [{ id: 'trophy_rat', qty: 8 }]);
    p.serverCombat.weapons.ui_pistol_one.condition = 50;
    let repaired;
    c.serverRunWorldEconomicMutation([p], () => {
      repaired = c.serverRepairmanRepair(p, { action: 'repairAll', requestId: 'verified-service' });
      assert(repaired.ok); c.persistActivePlayerState(p);
    });
    const cfg = c.serverRewardTelemetryConfig(), proofInput = { ownerKeys: [p.characterId],
      eventId: 'service-activity', routeKey: 'service-route', profileKey: 'service-profile', now: Date.now() };
    const captured = c.serverCaptureItemBasis(telemetry.captureActivity(r.savesDb.blackMarket.budgetTelemetry, proofInput, cfg), proofInput.eventId);
    assert.equal(captured.proof.current[0].cashServiceCost, repaired.cost);
    const credit = income.verifiedCredit(captured.scopedIncomeCredits, captured.proof, p.characterId, {}, repaired.cost, proofInput.now);
    assert.equal(credit.amount, Math.min(repaired.cost, sale.sellTotal));
    // Durable intent failure/recovery includes sidecar AND the independent
    // account cash head. No second debit is issued during journal recovery.
    r.savesDb.blackMarket.budgetTelemetry = captured.state;
    c.persistActivePlayerState(p);
    const beforeHead = r.savesDb.accounts[p.userId].rewardIncomeCashHead, beforeMarks = r.qty('silver');
    r.fault('before-saves', true);
    assert.doesNotThrow(() => c.serverRunWorldEconomicMutation([p], () => {
      c.serverInventoryRemove(p, 'silver', 1); c.serverRecordMonetaryFlow('income-fixture-cost', { burned: 1 });
      c.persistActivePlayerState(p);
    }));
    assert(r.store.needsRecovery());
    let ran = false;
    assert.throws(() => c.serverRunWorldEconomicMutation([p], () => { ran = true; }), /before-saves/);
    assert.equal(ran, false);
    assert.equal(r.savesDb.accounts[p.userId].rewardIncomeCashHead, beforeHead + 1);
    r.clearFault(); c.serverRequireStateRecovery();
    const durable = r.read('saves');
    assert.equal(durable.accounts[p.userId].marks, beforeMarks - 1);
    assert.equal(durable.accounts[p.userId].rewardIncomeCashHead, beforeHead + 1);
    income.normalizeState(durable.blackMarket.budgetTelemetry.incomeAttribution, cfg);
    assert.equal(r.store.recover(), false); assert.equal(r.qty('silver'), beforeMarks - 1);
    return { actualServiceCost: repaired.cost, actualConsumedCredit: credit.amount, recoveredCashHead: beforeHead + 1 };
  } finally { r.cleanup(); }
}
function accountLoadBoundary() {
  for (const failure of [false, true]) {
    const r = setup();
    try {
      const { c, p } = r, account = r.savesDb.accounts[p.userId], accepted = r.savesDb.blackMarket;
      Object.assign(c, { migrateAccountMarks: require('../src/server/account-marks-migration').migrateAccountMarks });
      vm.runInContext(production('serverLoadAccountMarks'), c);
      p.marksOnAccount = false; p.inventory = [{ id: 'silver', qty: 5 }]; account.marks = 100;
      if (failure) r.fault('before-journal', true);
      assert.equal(c.serverLoadAccountMarks(p), !failure);
      if (failure) {
        assert.strictEqual(r.savesDb.blackMarket, accepted);
        assert.equal(account.rewardIncomeCashHead, undefined); assert.equal(account.marks, 100);
        assert.equal(r.qty('silver'), 5); assert.equal(p.marksOnAccount, false);
      } else {
        assert.equal(r.qty('silver'), 105); assert.equal(account.rewardIncomeCashHead, 1);
        assert.equal(r.read('saves').accounts[p.userId].rewardIncomeCashHead, 1);
        income.normalizeState(r.read('saves').blackMarket.budgetTelemetry.incomeAttribution, c.serverRewardTelemetryConfig());
      }
    } finally { r.cleanup(); }
  }
  return 'accepted/failed migration preserves cash head and sidecar atomically';
}
console.log(JSON.stringify({ status: 'PASS', actualServerIncome: results, servicesAndFaults: servicesAndFaults(),
  accountLoadBoundary: accountLoadBoundary(), globalIncomeComplete: false, cohortRuns: 0 }));
