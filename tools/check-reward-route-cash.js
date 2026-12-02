'use strict';

// Real offline market/condition/death mutators plus an observational sidecar.
// These are not concurrent clients, measured fights or guaranteed future sales.
const assert = require('node:assert/strict');
const model = require('./simulate-reward-economy');
const cash = require('./reward-route-cash');
const reward = require('../src/server/reward-market');
const fs = require('node:fs'), path = require('node:path'), crypto = require('node:crypto');
const sourceHashes = Object.fromEntries(['tools/simulate-reward-economy.js', 'tools/reward-route-cash.js',
  'src/server/reward-market.js', 'data/kromka/economy.json'].map(file =>
  [file, crypto.createHash('sha256').update(fs.readFileSync(path.resolve(__dirname, '..', file))).digest('hex')]));
const clone = value => structuredClone(value), sum = rows => rows.reduce((n, v) => n + v, 0);
const standard = { name: 'attribution', online: [100], premiumShare: .5,
  producerShare: .35, rareProducers: true, seed: 17 };
const fixture = (options = {}) => model.createModel({ ...standard, premiumLootMultiplier: 1, ...options,
  routeCashAttribution: { enabled: true, ...options.routeCashAttribution } });
const price = id => model.items.get(id)?.basePrice || 0;
function exactReward(state, qty = 1, condition = 100) {
  state.random = () => 0;
  // Production takeLoot actually removes finite stock; the receipt is not a
  // made-up PvE weapon or a valuation of an unavailable/unfilled reward.
  const before = state.hunter.get('pistol') || 0;
  model.drawRewardGear(state, state.routes[0], Math.ceil(qty / state.rewardConfig.dropChance), 0);
  const received = (state.hunter.get('pistol') || 0) - before;
  assert.equal(received, qty);
  if (condition !== 100) {
    const lots = model.takeGoods(state.hunter, 'pistol', qty);
    model.addGoods(state.hunter, 'pistol', qty, condition, lots.flatMap(row => row.provenance));
  }
  return 'pistol';
}
function demand(state, id, qty = 1000) {
  reward.noteDemand(state.book, state.rewardConfig, id, qty, state.now);
  assert.ok(reward.availableOrder(state.book, state.rewardConfig, id, price(id)).qty > 0, 'fixture has no funded order');
}
function retirePermissions(state) {
  state.book.metrics.retiredFunding += state.book.treasury; state.book.treasury = 0;
}
function restartMetadata(state) {
  state.hunter = model.restoreInventory(JSON.parse(JSON.stringify(model.snapshotInventory(state.hunter))));
  state.producer = model.restoreInventory(JSON.parse(JSON.stringify(model.snapshotInventory(state.producer))));
  state.equipment = JSON.parse(JSON.stringify(state.equipment));
  state.deathBags = state.deathBags.map(row => ({ ...row,
    inventory: model.restoreInventory(JSON.parse(JSON.stringify(model.snapshotInventory(row.inventory)))) }));
  state.routeCashState = JSON.parse(JSON.stringify(state.routeCashState));
}

// Causal single-use net credit and finite opening cash are source allocations,
// never a second wallet credit. Rejected repair losses stay actual cash costs.
{
  const state = cash.create({ hunter: 7 });
  const origin = { origin: 'reward', routeId: 'T1:fixture', acquiredAt: 1, recoveryCount: 0, qty: 1, c: 100 };
  cash.repairExpense(state, { owner: 'hunter', itemId: 'pistol', chunks: [origin], unitCost: 3, at: 10, attempt: 1 });
  const input = { owner: 'hunter', itemId: 'pistol', at: 10, attempt: 1, qty: 1,
    paid: 23, issued: 18, transferred: 5, chunks: [origin] };
  const sale = cash.settleSale(state, input);
  assert.equal(sale.net, 20); assert.equal(sale.paid, sale.issued + sale.transferred);
  cash.assertCash(state, { hunter: 27 });
  const saved = clone(state);
  assert.throws(() => cash.spend(state, { owner: 'hunter', routeId: 'T1:fixture', amount: 1, at: 9 }), /backwards/);
  assert.deepEqual(state, saved, 'a past debit consumed a future receipt');
  cash.spend(state, { owner: 'hunter', routeId: 'T1:fixture', amount: 22, at: 11 });
  cash.spend(state, { owner: 'hunter', routeId: 'T1:fixture', amount: 5, at: 12 });
  // Ten incoming personal marks are real but intentionally do not masquerade
  // as loot-sale income or replenish the once-only opening source.
  cash.spend(state, { owner: 'hunter', routeId: 'T1:fixture', amount: 10, at: 13 });
  cash.assertCash(state, { hunter: 0 });
  const report = cash.summary(state).routes['T1:fixture'];
  assert.equal(report.cashCost, 37); assert.equal(report.netRealizedOtherIncomeUsed, 20);
  assert.equal(report.allocatedOpeningDraw, 7); assert.equal(report.netPersonalNeed, 10);
  const after = JSON.parse(JSON.stringify(state));
  cash.settleSale(after, input); assert.deepEqual(after, state, 'restart/replayed receipt credited twice');
  assert.throws(() => cash.settleSale(after, { ...input, paid: 24, issued: 19 }), /replay conflict/);
  const failed = cash.create({ hunter: 0 });
  cash.repairExpense(failed, { owner: 'hunter', itemId: 'pistol', chunks: [origin], unitCost: 3, at: 10, attempt: 1 });
  cash.settleSale(failed, { owner: 'hunter', itemId: 'pistol', at: 10, attempt: 1, qty: 0, paid: 0, issued: 0, transferred: 0 });
  const loss = cash.summary(failed).routes['T1:fixture'];
  assert.equal(loss.netPersonalNeed, 3); assert.equal(loss.rejectedSaleRepair, 3);
  assert.equal(loss.realizedNetSaleCash, -3);
  const separated = cash.create({ hunter: 0, producer: 0 });
  cash.spend(separated, { owner: 'hunter', routeId: 'T1:fixture', amount: 10, at: 1 });
  cash.spend(separated, { owner: 'producer', routeId: 'T1:fixture', amount: 3, at: 1 });
  const owners = cash.summary(separated).routes;
  assert.equal(owners['T1:fixture'].netPersonalNeed, 10);
  assert.equal(owners['producer:T1:fixture'].netPersonalNeed, 3, 'producer fee subsidized a different owner');
}

// Same-SKU opening/reward/purchased lots remain separate through partial
// movement, recovery and JSON restart. Recovery changes no acquisition origin.
{
  const from = model.newInventory(true), to = model.newInventory(true);
  const origins = ['opening', 'reward', 'purchased'].map(origin => ({ origin,
    routeId: origin === 'reward' ? 'T1:fixture' : null, acquiredAt: 1, recoveryCount: 0, qty: 1 }));
  model.addGoods(from, 'pistol', 3, 82, origins);
  model.moveGoods(from, to, 'pistol', 2, true);
  const restored = model.restoreInventory(JSON.parse(JSON.stringify(model.snapshotInventory(to))));
  assert.deepEqual(restored.provenance.get('pistol').map(row => [row.origin, row.qty, row.recoveryCount]),
    [['opening', 1, 1], ['reward', 1, 1]]);
  assert.deepEqual(from.provenance.get('pistol').map(row => [row.origin, row.qty]), [['purchased', 1]]);
  const bad = model.snapshotInventory(restored); bad.provenance[0][1][0].qty++;
  assert.throws(() => model.restoreInventory(bad), /provenance custody/);
}

// Unsold/unbacked actual gear is worth zero cash to the diagnostic. One
// accepted unit repairs only its actual attempted quantity; a remainder stays.
{
  const state = fixture(), id = exactReward(state, 2, 82), before = state.wallets.hunter;
  assert.equal(state.routeCashState.credits.length, 0);
  demand(state, id);
  const issuedBefore = state.book.metrics.procurementIssued, transferredBefore = state.book.metrics.procurementTransferred;
  const result = model.sellInventoryToBook(state, 'hunter', id, 1, false);
  const sale = state.routeCashState.sales.at(-1), repair = model.production.repairmanPrice(id, 82);
  assert.equal(result.qty, 1); assert.equal(sale.qty, 1); assert.equal(sale.incrementalRepair, repair);
  assert.equal(state.wallets.hunter - before, result.paid - repair);
  assert.equal(sale.issued, state.book.metrics.procurementIssued - issuedBefore);
  assert.equal(sale.transferred, state.book.metrics.procurementTransferred - transferredBefore);
  assert.equal(sale.issued, sale.paid, 'gear sale unexpectedly recycled an unrelated supply reserve');
  assert.equal(state.hunter.get(id), 1); assert.equal(state.hunter.conditions.get(id)[0].c, 82);
  assert.equal(state.hunter.provenance.get(id)[0].qty, 1);
  retirePermissions(state);
  const stopped = clone(state.routeCashState), wallet = state.wallets.hunter;
  assert.deepEqual(model.sellInventoryToBook(state, 'hunter', id, 1, false), { qty: 0, paid: 0 });
  assert.deepEqual(state.routeCashState, stopped); assert.equal(state.wallets.hunter, wallet);
  model.conservation(state);
}

// A real repair followed by a rejected quote is not rolled out of observation.
// A subsequent accepted sale does not charge repair again or erase that loss.
for (const rejectedFunction of ['quoteSale', 'applySale']) {
  const state = fixture(), id = exactReward(state, 1, 82); demand(state, id);
  const before = state.wallets.hunter, repair = model.production.repairmanPrice(id, 82);
  const original = reward[rejectedFunction];
  try {
    reward[rejectedFunction] = () => ({ ok: false, error: 'fixture rejected after repair' });
    assert.throws(() => model.sellInventoryToBook(state, 'hunter', id, 1, false), /rejected after repair/);
  } finally { reward[rejectedFunction] = original; }
  assert.equal(state.wallets.hunter, before - repair);
  const rejected = state.routeCashState.sales.at(-1);
  assert.equal(rejected.qty, 0); assert.equal(rejected.paid, 0); assert.equal(rejected.net, -repair);
  assert.equal(state.routeCashState.credits.length, 0);
  assert.equal(state.hunter.conditions.get(id)[0].c, 100);
  restartMetadata(state); model.conservation(state);
  const receipt = model.sellInventoryToBook(state, 'hunter', id, 1, false);
  assert.equal(state.wallets.hunter - before, receipt.paid - repair);
  assert.equal(state.routeCashState.sales.at(-1).incrementalRepair, 0);
  const route = cash.summary(state.routeCashState).routes[model.routeIdOf(state.routes[0])];
  assert.equal(route.rejectedSaleRepair, repair); assert.equal(route.realizedNetSaleCash, receipt.paid - repair);
  model.conservation(state);
}

// An actual earned reward transferred by a red death keeps its earning route
// through the real bag restore/recovery path; no duplicate receipt is created.
{
  const state = fixture({ bagRecoveryShare: 1 }); state.activeHunters = 1;
  exactReward(state); const receipts = state.routeCashState.receipts.length;
  model.dropActorInventory(state, state.equipment[3][0], state.routes[3]);
  restartMetadata(state); model.recoverAndExpireBags(state, state.now);
  const rows = state.hunter.provenance.get('pistol');
  assert.equal(sum(rows.map(row => row.qty)), 1);
  assert.ok(rows.every(row => row.origin === 'reward' && row.routeId === model.routeIdOf(state.routes[0]) && row.recoveryCount === 1));
  assert.equal(state.routeCashState.receipts.length, receipts, 'recovery became a second acquisition');
  demand(state, 'pistol'); model.sellInventoryToBook(state, 'hunter', 'pistol', 1, false);
  assert.ok(state.routeCashState.credits.length > 0);
  model.conservation(state);
}

// Opening gear survives the real black-death/recovery path as opening gear,
// including its actual dropped condition. Selling it cannot become PvE income.
{
  const state = fixture({ bagRecoveryShare: 1 }); state.activeHunters = 1; state.random = () => .99;
  const actor = state.equipment[0][0], route = { ...state.routes[0], mode: 'pvpBlack' };
  model.dropActorInventory(state, actor, route);
  assert.equal(actor.gear.length, 0); assert.equal(state.deathFlows.trashed, 0);
  restartMetadata(state);
  model.recoverAndExpireBags(state, state.now); restartMetadata(state);
  assert.ok(state.hunter.provenance.get('pistol').every(row => row.origin === 'opening' && row.recoveryCount === 1));
  demand(state, 'pistol'); model.sellInventoryToBook(state, 'hunter', 'pistol', 1, false);
  assert.equal(state.routeCashState.credits.length, 0, 'recovered opening item became new PvE cash');
  model.conservation(state);
}

// A real supply reserve is a transfer, not a second issue. Purchased goods
// preserve their source, and their resale cannot masquerade as a PvE receipt.
{
  const state = fixture(); model.buySupplies(state, 'ammo9', 20, 'pve');
  const reserve = state.book.supplyReserve.ammo9;
  assert.ok(reserve > 0); assert.equal(state.hunter.provenance.get('ammo9')[0].origin, 'purchased');
  demand(state, 'ammo9', 2000);
  const before = state.book.metrics.procurementTransferred;
  model.sellInventoryToBook(state, 'hunter', 'ammo9', 20, false);
  const rows = state.routeCashState.sales;
  assert.ok(sum(rows.map(row => row.transferred)) > 0);
  assert.equal(sum(rows.map(row => row.transferred)), state.book.metrics.procurementTransferred - before);
  assert.ok(sum(rows.map(row => row.transferred)) <= reserve);
  assert.equal(state.routeCashState.credits.length, 0);
  model.conservation(state);
}

// Trophies have no hidden sell channel. Explicit opt-in only executes already
// funded real orders; it neither invents buyers nor turns unsold goods to cash.
for (const enabled of [false, true]) {
  const state = fixture({ routeCashAttribution: { enabled: true, trophySales: enabled } });
  model.receiveTrophies(state, state.routes[1], 3);
  const id = [...state.hunter.keys()].find(id => model.items.get(id).materialKind === 'trophy');
  assert.ok(id); demand(state, id, 3);
  const wallet = state.wallets.hunter;
  model.sellTrophies(state);
  assert.equal(state.wallets.hunter > wallet, enabled);
  assert.equal(state.routeCashState.sales.length > 0, enabled);
  if (enabled) assert.ok(state.routeCashState.sales.every(row => row.origins.every(origin => origin.origin === 'world-trophy')));
  else assert.equal(state.hunter.get(id), 3);
  model.conservation(state);
}
{
  const state = fixture({ routeCashAttribution: { enabled: true, trophySales: true } });
  model.receiveTrophies(state, state.routes[1], 3); retirePermissions(state);
  const id = [...state.hunter.keys()].find(id => model.items.get(id).materialKind === 'trophy');
  reward.noteDemand(state.book, state.rewardConfig, id, 3, state.now);
  const before = clone(state.routeCashState), wallet = state.wallets.hunter;
  model.sellTrophies(state);
  assert.deepEqual(state.routeCashState, before); assert.equal(state.wallets.hunter, wallet);
  assert.equal(state.hunter.get(id), 3); model.conservation(state);
}

// One short opt-in cohort, not the old4-population matrix. Production policy,
// RNG, physical flow, XP/premium and actual wallet writes must remain identical.
const args = { ...standard, online: [100, 100, 100] };
const ordinary = model.simulate(args), observed = model.simulate({ ...args, routeCashAttribution: { enabled: true } });
for (const field of ['money', 'series', 'crafted', 'gear', 'deaths', 'conditions', 'kills'])
  assert.deepEqual(observed[field], ordinary[field], `sidecar changed default ${field}`);
assert.equal(ordinary.routeCashAttribution, undefined);
const report = observed.routeCashAttribution;
assert.equal(report.automaticControllerCredits, false); assert.equal(report.trophySales, false);
assert.equal(sum(report.sales.map(row => row.issued)), observed.money.issuedProcurement);
assert.equal(sum(report.sales.map(row => row.transferred)), observed.money.transferredProcurement);
assert.equal(sum(report.receipts.filter(row => row.origin === 'reward').map(row => row.qty)), sum(observed.gear.map(row => row.received)));
assert.ok(report.sales.every(row => row.origins.every(origin => origin.origin !== 'world-trophy')));
const sales = new Map(report.sales.map(row => [row.sequence, row]));
const spent = new Map();
for (const debit of report.debits) for (const draw of debit.incomeDraw) {
  const sale = sales.get(draw.saleSequence);
  assert.ok(sale.sequence < debit.sequence && sale.availableAt <= debit.at, 'future sale financed an earlier expense');
  spent.set(sale.sequence, (spent.get(sale.sequence) || 0) + draw.amount);
}
for (const [sequence, amount] of spent) assert.ok(amount <= sales.get(sequence).paid, 'sale cash spent twice');
assert.ok(sum([...spent.values()]) > 0, 'no actual prior sale financed later expenses');
for (const row of Object.values(report.routes)) assert.equal(row.netPersonalNeed,
  Math.max(0, row.cashCost - row.netRealizedOtherIncomeUsed - row.allocatedOpeningDraw));
assert.ok(sum(report.debits.filter(row => row.owner === 'hunter').map(row => row.openingDraw)) <= 65000);
if (process.argv.includes('--report')) {
  const destination = path.resolve(__dirname, '../.tmp/reward-economy-sensitivity/route-cash.json');
  fs.mkdirSync(path.dirname(destination), { recursive: true });
  fs.writeFileSync(destination, JSON.stringify({ schema: 'roa.rewardRouteCashShortCohort.v1', sourceHashes,
    scenario: observed.parameters, scope: '3-hour100-user offline cohort, not network load',
    defaultPolicyUnchanged: true, money: observed.money, kills: observed.kills,
    assumptions: report.assumptions, attribution: report }, null, 2) + '\n');
}
console.log(JSON.stringify({ scope: '3-hour100-user offline cohort, not network load', moneyGap: observed.money.difference,
  baselineUnchanged: true, sales: report.sales.length, expenses: report.expenses.length,
  priorSalesActuallySpent: sum([...spent.values()]), routes: report.routes }));
console.log('Route cash attribution OK: opt-in only; finite received origins/quantity; death/recovery/restart preservation; actual paid/emitted/transferred and repair costs including rejected/partial sales; causal single-use net cash/opening; unsold0; explicit trophy channel; no controller or wallet writes.');
