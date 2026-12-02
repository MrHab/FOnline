'use strict';

// Synthetic accepted-receipt/event data only: no core/native module imports,
// world creation, driver launch or economy simulation.
const assert = require('node:assert/strict');
const diagnostics = require('./reward-world-money-diagnostics');
const HOUR = 3600000, START = 1780000000000;
function fixture() {
  const items = new Map([['pistol', { id: 'pistol', category: 'weapons' }], ['ammo9', { id: 'ammo9', category: 'ammo' }]]);
  return { options: { budgetMode: 'native' }, hour: 0, now: START, sequence: 0, agents: new Map([['a', { id: 'a', huntHead: 0 }]]), items,
    book: { metrics: {}, itemFlows: { byItem: {} } }, auction: { metrics: {} }, cash: {}, activities: { monetary: {} },
    events: [], eventsDropped: 0, lastPhase: null };
}
function policy(status, reason) {
  const base = { version: 1, status, authoredBudget: 27, moneyBudget: status === 'authored-fallback' ? 27 : 22,
    actualPersonal: status === 'authored-fallback' ? 22 : 18, fundingPermission: status === 'authored-fallback' ? 5 : 4 };
  return status === 'authored-fallback' ? { ...base, reason } : { ...base, factorBps: 5000,
    routeFloorBudget: 22, monotoneMinimumBudget: 22, targetShortfall: 0, verifiedIncomeCredit: 0,
    incomeAttributionUsed: false, cashCostBasis: { version: 1, scope: 'completed-activity-cash-cost', futureSupplyProven: false,
      usedQty: 4, knownQty: 2, unknownQty: 2, cashBasisMicros: 6000000, statisticalUnknownQtyMicros: 1000000,
      externalQuoteQty: 2, acceptedEpisodes: 1, rejectedEpisodes: 0 } };
}
function hunt(status, reason) { const p = policy(status, reason); return { kind: 'hunt', agentId: 'a', budgetPolicy: p,
  marks: p.actualPersonal, budget: p.moneyBudget, authoredBudget: p.authoredBudget }; }
function hour(world, events, procurementTransferred = 0) {
  const oldHour = world.hour;
  world.events = events.map(e => {
    const seq = ++world.sequence, row = { ...e, id: `world_tx_${seq}`, txnId: `world_tx_${seq}`, hour: oldHour, at: world.now + 1000 };
    if (e.kind === 'hunt') {
      row.eventId = `world_a_hunt_${++world.agents.get('a').huntHead}`;
      world.book.metrics.issued = (world.book.metrics.issued || 0) + e.marks;
      world.book.metrics.funded = (world.book.metrics.funded || 0) + e.budgetPolicy.fundingPermission;
    }
    if (e.kind === 'craft') {
      const flow = world.book.itemFlows.byItem[e.itemId] ||= {};
      flow.crafted = (flow.crafted || 0) + e.qty;
    }
    return row;
  });
  const paid = events.filter(e => e.kind === 'procurement').reduce((n, e) => n + e.paid, 0);
  for (const [key, n] of Object.entries({ paid, procurementIssued: paid - procurementTransferred, procurementTransferred }))
    world.book.metrics[key] = (world.book.metrics[key] || 0) + n;
  world.lastPhase = { hour: oldHour, eventsDropped: 0 }; world.hour++; world.now += HOUR;
}
function observePure(world, state) {
  const before = structuredClone(world); diagnostics.observe(world, state); assert.deepEqual(world, before, 'Observer mutated domain input');
  const summary = diagnostics.summarize(world, state); assert.deepEqual(world, before, 'Summary mutated domain input'); return summary;
}
function run() {
  let groups = 0;
  const pass = name => console.log(`PASS ${++groups}: ${name}`);
  const w = fixture(), s = diagnostics.begin(w, { maxHours: 72, maxSkuRows: 1, maxReasonRows: 1 });
  w.auction.metrics.burned = 3; w.cash.externalBurned = 4; w.activities.monetary.burned = 100;
  hour(w, [hunt('authored-fallback', 'warming-up'),
    { kind: 'procurement', source: 'reward-market', sellerId: 'a', itemId: 'pistol', qty: 1, paid: 60 },
    { kind: 'craft', agentId: 'a', itemId: 'pistol', qty: 1 },
    { kind: 'procurement', source: 'reward-market', sellerId: 'a', itemId: 'pistol', qty: 1, paid: 60 },
    { kind: 'production-intent', action: 'started', agentId: 'a', intentId: 'production_a_1' },
    { kind: 'craft', agentId: 'a', itemId: 'pistol', qty: 1, intentId: 'production_a_1' },
    { kind: 'procurement', source: 'reward-market', sellerId: 'a', itemId: 'pistol', qty: 1, paid: 60, intentId: 'production_a_1' },
    hunt('active-viability-limited')], 60);
  const first = observePure(w, s); assert(first.eventsComplete); const t = first.totals;
  assert.equal(t.hunts.personalIssued, 40); assert.equal(t.hunts.fundingPermission, 9);
  assert.equal(t.byFallbackReason['warming-up'].personalIssued, 22);
  assert.equal(t.byFloorEquality['route-and-monotone-equal-applied'].personalIssued, 18);
  assert.equal(t.reportedViabilityLimited, 1); assert.equal(t.requestedFactorBps.min, 5000);
  assert.equal(t.requestedFactorBps.max, 5000); assert.equal(t.cashCostBasis.unknownQty, 2);
  assert.equal(t.cashCostBasis.withEvidence, 1); assert.equal(t.cashCostBasis.withoutEvidence, 1);
  assert.equal(first.unavailable.causalBindingProven, false); assert.equal(first.unavailable.unknownManufacturerFloorMicros, null);
  pass('actual personal/funding by reason and floor equality; ties never imply causal binding');

  assert.deepEqual(t.procurement.bySkuCraftObservation['gear-no-recorded-craft-sku'], { events: 1, qty: 1, paid: 60 });
  assert.deepEqual(t.procurement.bySkuCraftObservation['gear-with-recorded-craft-sku'], { events: 2, qty: 2, paid: 120 });
  assert.equal(t.procurement.matchingParentCraftAssociation.paid, 60);
  assert.equal(first.unavailable.exactNewlyManufacturedProcurementPaid, null);
  assert.equal(first.unavailable.exactOpeningGearProcurementPaid, null);
  assert.equal(t.cashHeads.procurementIssued, 120); assert.equal(t.cashHeads.procurementTransferred, 60);
  assert.equal(t.procurement.paid, 180); assert.equal(t.moneySources.auctionBurned, 3);
  assert.equal(t.moneySources.externalBurned, 4); assert.equal(t.moneySources.activitiesBurned, 100);
  pass('same SKU before/after craft remains qualified; parent association and reserve transfer are not origin/issuance');

  hour(w, [hunt('authored-fallback', 'custody-warming-up'),
    { kind: 'procurement', source: 'reward-market', sellerId: 'a', itemId: 'ammo9', qty: 4, paid: 12 }]);
  const second = observePure(w, s); assert(second.eventsComplete); assert(second.reasonRowsTruncated);
  assert.equal(second.totals.byFallbackReason.__other__.personalIssued, 22);
  assert.equal(Object.keys(second.totals.procurement.bySku).length, 1); assert.equal(second.totals.procurement.omittedSkuRows, 1);
  assert.equal(second.totals.procurement.paid, 192);
  assert.equal(second.totals.procurement.omittedSkuTotals.paid + Object.values(second.totals.procurement.bySku).reduce((n, r) => n + r.paid, 0), 192);
  pass('bounded reason/SKU detail reports omission and preserves exact aggregate payments');

  while (w.hour < 36) { hour(w, []); observePure(w, s); }
  const saved = JSON.parse(JSON.stringify(s)), beforeRestore = structuredClone(w), restored = diagnostics.restore(w, saved);
  assert.deepEqual(restored, s); assert.deepEqual(diagnostics.summarize(w, restored), diagnostics.summarize(w, s));
  assert.deepEqual(w, beforeRestore); const corrupt = structuredClone(saved); corrupt.previous.cash.issued++;
  assert.throws(() => diagnostics.restore(w, corrupt), /boundary differs/); assert.deepEqual(w, beforeRestore);
  while (w.hour < 72) { hour(w, []); observePure(w, restored); }
  assert.equal(restored.hourly.length, 72); const beforeCap = structuredClone(restored), domainBeforeCap = structuredClone(w);
  assert.throws(() => diagnostics.observe(w, restored), /hour cap/); assert.deepEqual(restored, beforeCap); assert.deepEqual(w, domainBeforeCap);
  pass('72h bounded JSON sidecar retains exact counters across h36 and rejects changed heads/cap without mutation');

  const bad = fixture(), badState = diagnostics.begin(bad); hour(bad, []); bad.eventsDropped = 1;
  const partial = observePure(bad, badState); assert.equal(partial.eventsComplete, false); assert.equal(partial.totals, null);
  assert.equal(partial.diagnostics['events-dropped'], 1); assert(partial.observedPartial);
  const mismatch = fixture(), mismatchState = diagnostics.begin(mismatch); hour(mismatch, []); mismatch.book.metrics.procurementIssued = 1;
  const mismatchReport = observePure(mismatch, mismatchState); assert.equal(mismatchReport.eventsComplete, false);
  assert.equal(mismatchReport.diagnostics['procurement-payment-head-differs'], 1);
  pass('dropped events or monetary-head mismatch fail closed with explicit partial totals');

  const duplicate = fixture(), duplicateState = diagnostics.begin(duplicate);
  hour(duplicate, [hunt('authored-fallback', 'warming-up'), hunt('authored-fallback', 'warming-up')]);
  duplicate.events[1].eventId = duplicate.events[0].eventId;
  const dup = observePure(duplicate, duplicateState); assert.equal(dup.eventsComplete, false);
  assert.equal(dup.diagnostics['duplicate-hunt-event'], 1); assert.equal(dup.diagnostics['hunt-event-count-differs'], 1);
  pass('unique txn IDs cannot hide duplicate completed-hunt heads');
  console.log(JSON.stringify({ status: 'pass', groups, syntheticReceiptOnly: true, modelImports: false,
    worldsCreated: 0, simulationsRun: 0, domainMutation: false }));
}
if (require.main === module) run();
module.exports = { run };
