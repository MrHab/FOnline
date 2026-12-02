'use strict';
const assert = require('node:assert/strict');
const ledger = require('../src/server/monetary-ledger');
const reward = require('../src/server/reward-market');
const { loadWorldEconomy } = require('../src/server/world-economy');
const items = require('../src/server/kromka-tiers').readTieredCatalogs('data').itemCatalog.items;
const config = loadWorldEconomy('data/kromka/economy.json').blackMarket;
const now = 1791970000000;
const custody = (circulating, frozen = 100, pending = 0) => ({ circulating, frozen,
  total: circulating + frozen, pending, byCustody: {}, unresolved: [] });
const counters = book => ({ issued: book.metrics.issued + book.metrics.procurementIssued,
  burned: book.metrics.burned, transferred: book.metrics.procurementTransferred });
const book = reward.attachCatalog(reward.normalizeState({}, config, now), items);
book.metrics.issued = 123; // Imported history is not fresh issuance at activation.
let state = ledger.initialize(custody(400), { rewards: counters(book) }, now);
const opening = structuredClone(state);
const granted = reward.awardActivity(book, config, { eventId: 'money_ledger_fixture', now,
  tier: 1, mode: 'peaceful', baseMarks: 100, baseXp: 0, allowGear: false,
  participants: [{ id: 'character', contribution: 1, marksMultiplier: 1.5 }] });
assert.equal(granted.awards[0].marks, 120);
assert.equal(granted.funding, 20);
state = ledger.syncCumulative(state, { rewards: counters(book) }, now + 1);
assert.equal(state.totals.issued, 120, 'Virtual procurement backing was counted as actual cash');
assert.equal(opening.totals.issued, 0, 'Preparing a ledger changed the original state');
state = ledger.audit(state, custody(520), now + 2);
assert.equal(state.lastAudit.reconciled, true);
assert.equal(state.lastAudit.coverageComplete, false);
const replay = ledger.syncCumulative(state, { rewards: counters(book) }, now + 3);
assert.equal(replay, state, 'Unchanged cumulative metrics generated another event');
let restarted = ledger.normalize(JSON.parse(JSON.stringify(state)));
assert.deepEqual(restarted.opening, opening.opening, 'Restart recalculated opening');
assert.equal(ledger.syncCumulative(restarted, { rewards: counters(book) }), restarted);

state = ledger.record(state, 'auction-fees', { burned: 15, transferred: 70 }, now + 4);
state = ledger.audit(state, custody(505, 100, 60), now + 5);
assert.equal(state.lastAudit.reconciled, true);
assert.equal(state.lastAudit.pending, 60, 'Future liabilities became a cash balance');
state = ledger.audit(state, custody(505 + 9), now + 6);
assert.equal(state.lastAudit.gap, 9);
assert.equal(state.lastAudit.reconciled, false, 'A missing source was silently reclassified as issuance');
assert.equal(state.totals.issued, 120);
state = ledger.audit(state, { ...custody(505), unresolved: [{ source: 'npcWallets', reason: 'conflict', count: 1 }] }, now + 7);
assert.equal(state.lastAudit.gap, 0);
assert.equal(state.lastAudit.reconciled, false, 'Arithmetic equality hid an unresolved owner');
assert.equal(ledger.normalize(JSON.parse(JSON.stringify(state))).totals.burned, 15);
const before = JSON.stringify(state);
assert.throws(() => ledger.syncCumulative(state, { rewards: { issued: 1 } }), /counter reset/);
assert.equal(JSON.stringify(state), before);
assert.throws(() => ledger.record(state, 'bad', { issued: -1 }), /Invalid/);
assert.throws(() => ledger.record(state, 'bad', { issued: .5 }), /Invalid/);
assert.throws(() => ledger.record(state, 'bad', { issued: Number.MAX_SAFE_INTEGER }), /safe integer range/);
assert.throws(() => ledger.audit(state, { ...custody(500), total: 0 }), /categories/);
assert.throws(() => ledger.normalize({ ...state, totals: { ...state.totals, issued: 999 } }), /inconsistent/);

const large = ledger.initialize(custody(3000000001, 2000000000), {}, now);
assert.equal(ledger.audit(large, custody(3000000001, 2000000000)).lastAudit.reconciled, true);
const proto = ledger.record(large, '__proto__', { issued: 1 }, now + 1);
assert.equal(Object.hasOwn(proto.sources, '__proto__'), true);
assert.equal(ledger.normalize(JSON.parse(JSON.stringify(proto))).totals.issued, 1);
console.log('Monetary ledger OK: actual reward issuance versus virtual backing, immutable opening, restart/replay, transfers, burns, liabilities, discrepancy/unresolved reporting, COW rollback, safe integers and source identity.');
