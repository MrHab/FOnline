#!/usr/bin/env node
'use strict';
const assert = require('node:assert/strict');
const { withBoundedRepairObserver } = require('./analyze-item-money-balance');
const model = require('./simulate-reward-economy');
const reward = require('../src/server/reward-market');
const routeCash = require('./reward-route-cash');

const state = model.createModel({ name: 'bounded-repair-fixture', online: [100], seed: 17,
  premiumShare: .5, producerShare: .35, rareProducers: true });
assert.equal(state.routeCashState, undefined);
model.addGoods(state.producer, 'pistol', 2, 82);
model.addGoods(state.hunter, 'pistol', 1, 50);
reward.recordItemFlow(state.book, state.rewardConfig, { opening: [{ id: 'pistol', qty: 3 }] }, state.now);
const before = { ...state.wallets }, originalSpend = routeCash.spend;
const observed = withBoundedRepairObserver(() => {
  assert.equal(model.repairStock(state, 'producer', 'pistol', 2), 2);
  assert.equal(model.repairStock(state, 'hunter', 'pistol', 1), 1);
  assert.equal(state.routeCashState, undefined, 'Observer created full provenance state');
  return 'actual-paid-repairs';
});
assert.equal(observed.result, 'actual-paid-repairs');
assert.deepEqual(Object.keys(observed.repairByOwner).sort(), ['hunter', 'producer', 'solo']);
assert.equal(observed.repairByOwner.producer, before.producer - state.wallets.producer);
assert.equal(observed.repairByOwner.hunter, before.hunter - state.wallets.hunter);
assert.ok(observed.repairByOwner.producer > 0 && observed.repairByOwner.hunter > 0);
assert.equal(observed.repairByOwner.solo, 0);
assert.equal(observed.repairByOwner.producer + observed.repairByOwner.hunter, state.repairBurned);
assert.equal(model.conservation(state).sinks.repairman, state.repairBurned);
assert.equal(routeCash.spend, originalSpend, 'Observer did not restore callback');
assert.throws(() => withBoundedRepairObserver(() => { throw new Error('fixture-stop'); }), /fixture-stop/);
assert.equal(routeCash.spend, originalSpend, 'Throwing operation left observer attached');
console.log(JSON.stringify({ producerRepair: observed.repairByOwner.producer,
  hunterRepair: observed.repairByOwner.hunter, nativeRepairBurn: state.repairBurned,
  fullTraceStateUndefined: state.routeCashState === undefined, cohortHoursRun: 0 }));
console.log('Bounded repair observer OK: actual funded producer/hunter payments reconcile to native burn, no full trace state or event arrays, callback restored on success/failure.');
