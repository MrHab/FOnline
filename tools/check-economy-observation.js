#!/usr/bin/env node
'use strict';
const assert = require('node:assert/strict');
const observation = require('../src/server/economy-observation');
const monetary = require('../src/server/monetary-ledger');
const { createRuntime, clone } = require('./check-world-economic-mutation');
const HOUR = 3600000, start = Date.UTC(2026, 9, 14), config = observation.normalizeConfig();
assert.equal(observation.normalizeConfig({ windowHours: 168 }).historyHours, 168);
assert.deepEqual(observation.normalizeConfig(null), config);
const custody = total => ({ total, circulating: total, frozen: 0, pending: 0,
  byCustody: {}, unresolved: [], excluded: [] });
let ledger = monetary.initialize(custody(1000), {}, start);
ledger = monetary.record(ledger, 'historical-award', { issued: 100 }, start);
ledger = monetary.audit(ledger, custody(1100), start);
let state = observation.sample(null, ledger, config, start);
assert.deepEqual(state.buckets, [], 'Migration reconstructed unknown historical flow');
ledger = monetary.record(ledger, 'world-sim', { issued: 120 }, start + 300000);
ledger = monetary.record(ledger, 'repair', { burned: 30 }, start + 300000);
ledger = monetary.record(ledger, 'auction', { burned: 5, transferred: 500 }, start + 300000);
state = observation.sample(state, ledger, config, start + 300000);
const saved = clone(state);
state = observation.sample(observation.normalize(clone(state)), monetary.normalize(clone(ledger)), config, start + 300000);
assert.deepEqual(state, saved, 'Repeat or cold normalization sampled money twice');
ledger = monetary.audit(ledger, custody(1185), start + HOUR);
const view = observation.publicState(state, ledger, config, start + HOUR);
assert.equal(view.status, 'money-growth');
assert.deepEqual([view.issued, view.burned, view.transferred, view.net], [120, 35, 500, 85]);
assert.equal(view.automaticChanges, false);
assert.equal(view.priceInflationMeasured, false);
assert.equal(view.coverageComplete, false);
assert.equal(observation.publicState(state, ledger, config, start + HOUR + 180000).status, 'audit-stale');
assert.equal(observation.publicState(state, { ...ledger, lastAudit: { ...ledger.lastAudit, gap: 1 } }, config,
  start + HOUR).status, 'accounting-unresolved');
assert.equal(observation.publicState(state, { ...ledger, lastAudit: { ...ledger.lastAudit, unresolved: ['unproven'] } }, config,
  start + HOUR).status, 'accounting-unresolved');
assert.equal(observation.publicState(saved, monetary.record(ledger, 'pending', { issued: 1 }, start + HOUR), config,
  start + HOUR).status, 'observation-pending');
assert.throws(() => observation.sample(state, { ...ledger, totals: { ...ledger.totals, issued: 0 } }, config, start + HOUR), /counter reset/);
assert.throws(() => observation.sample(state, ledger, config, start - 1), /moved backwards/);
const corrupt = clone(state); corrupt.buckets[0].issued = 99999;
assert.throws(() => observation.normalize(corrupt), /exceeds its counter head/);
assert.deepEqual(state, saved);

let transferLedger = monetary.audit(monetary.initialize(custody(100), {}, start), custody(100), start);
let transferState = observation.sample(null, transferLedger, config, start);
transferLedger = monetary.record(transferLedger, 'bank-transfer', { transferred: 3000000001 }, start + HOUR);
transferLedger = monetary.audit(transferLedger, custody(100), start + HOUR);
transferState = observation.sample(transferState, transferLedger, config, start + HOUR);
assert.equal(observation.publicState(transferState, transferLedger, config, start + HOUR).status, 'balanced-observed');
assert.equal(observation.publicState(transferState, transferLedger, config, start + HOUR).net, 0);
assert.equal(observation.publicState(transferState, transferLedger, config, start + HOUR).transferred, 3000000001);
transferLedger = monetary.record(transferLedger, 'late', { issued: 1 }, start + 3 * HOUR);
transferLedger = monetary.audit(transferLedger, custody(101), start + 3 * HOUR);
transferState = observation.sample(transferState, transferLedger, config, start + 3 * HOUR);
assert.equal(observation.publicState(transferState, transferLedger, config, start + 3 * HOUR).status, 'observation-gap');
transferState = observation.sample(transferState, transferLedger, config, start + 60 * HOUR);
assert.equal(transferState.buckets.length, 0, 'Retention kept unbounded old history');

// The observation is saved with actual holders. Faults before acceptance
// restore its old head; accepted intent recovers that same sample once.
for (const stage of ['before-journal', 'after-journal', 'before-world', 'before-saves']) {
  const r = createRuntime(), c = r.context;
  try {
    const prior = r.savesDb.economyObservation, head = clone(prior.head);
    r.fault(stage, true);
    const mutate = () => {
      c.serverInventoryAdd(r.player, 'silver', 7);
      c.serverInventoryRemove(r.player, 'silver', 7);
      r.world.sites.fixture.stockpile.silver += 5;
      c.serverRecordMonetaryFlow('observation-fixture', { issued: 7, burned: 2, transferred: 5 });
      r.sim.save(true);
      c.persistActivePlayerState(r.player);
    };
    if (stage === 'before-journal') {
      assert.throws(() => c.serverRunWorldEconomicMutation([r.player], mutate), /before-journal/);
      assert.equal(r.savesDb.economyObservation, prior, 'Rejected save advanced the observation');
    } else assert.doesNotThrow(() => c.serverRunWorldEconomicMutation([r.player], mutate));
    r.clearFault();
    c.persistSaves({ audit: true });
    const accepted = r.read('saves').economyObservation;
    assert.deepEqual(Object.fromEntries(['issued', 'burned', 'transferred'].map(id =>
      [id, accepted.head[id] - head[id]])), { issued: 7, burned: 2, transferred: 5 });
    assert.equal(r.read('saves').monetaryLedger.lastAudit.gap, 0);
    assert.equal(r.read('world').sites.fixture.stockpile.silver, 205);
    c.persistSaves({ audit: true });
    assert.deepEqual(r.read('saves').economyObservation.buckets, accepted.buckets, 'Accepted recovery sampled twice');
  } finally { r.cleanup(); }
}
console.log('Global economy observation OK: exact all-source flows, transfers are not sinks, historical baseline, replay/restart, safe wide quantities, stale/gap/unresolved guards, pending head, bounded history and joint fault recovery once; no automatic reward/price changes.');
