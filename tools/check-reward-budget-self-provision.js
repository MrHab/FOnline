#!/usr/bin/env node
'use strict';
const assert = require('node:assert/strict');
const basis = require('../src/server/self-provision-basis');
const control = require('../src/server/reward-budget-control');
const view = require('../src/server/reward-budget-server-view');
const reward = require('../src/server/reward-market');
const auction = require('../src/server/faction-market');
const path = require('node:path');
const catalogs = require('../src/server/kromka-tiers').readTieredCatalogs(path.join(__dirname, '../data'));
const NOW = Date.UTC(2026, 9, 14), MICRO = 1000000, clone = value => structuredClone(value);
const config = reward.normalizeConfig({ startingTreasury: 0 });
const cfg = control.normalizeConfig({ mode: 'active', windowHours: 2 });
const route = { ok: true, routeKey: 'route', profileKey: 'combat-v1' };
const profileHash = 'a'.repeat(64);
const row = (id, qty) => ({ id, qty });

// Produce the evidence with actual gather/craft/use transitions. One completed
// fee buys eight rounds; one consumed round carries exactly125000cashmicros.
function episode({ opening = 0, used = 1, eventId = 'event' } = {}) {
  const ownerKey = 'one';
  let state, epoch = 0, inventory = opening ? [row('ammo9', opening)] : [];
  function step(action, after) {
    const result = basis.transition(state, { ownerKey, operationId: `op_${epoch + 1}`,
      beforeEpoch: epoch, afterEpoch: ++epoch, before: inventory, after, action });
    assert.equal(result.trusted, true); state = result.state; inventory = after;
  }
  const initial = clone(inventory);
  step({ kind: 'gather', outputs: [row('ore', 1), row('wood', 1)] },
    initial.concat(row('ore', 1), row('wood', 1)));
  step({ kind: 'craft', inputs: [row('ore', 1), row('wood', 1)],
    output: row('ammo9', 8), cashFeeMicros: MICRO }, [row('ammo9', opening + 8)]);
  step({ kind: 'use', items: [row('ammo9', used)] }, [row('ammo9', opening + 8 - used)]);
  const expected = { fromEpoch: state.consumedEpoch, throughEpoch: state.epoch, eventHead: state.eventHead + 1 };
  const consumed = basis.consumeEpisode(state, { ownerKey, eventId, eventHead: expected.eventHead });
  return { episode: consumed.episode, expected };
}
function fixture(options = {}) {
  const e = episode(options), used = options.used || 1;
  const proof = { version: 1, eventId: options.eventId || 'event', at: NOW,
    complete: true, reasons: [], profileHash, ...route, minimumQtyMicros: {}, current: [{
      ownerKey: 'one', fromHead: 0, throughHead: 1, resources: { ammo9: used },
      cashServiceCost: 0, wearLiabilityMicros: 0, confirmedNetIncomeConsumed: 0,
      selfProvision: e.episode, selfProvisionExpected: e.expected
    }] };
  const participants = [{ id: 'one', contribution: 1 }];
  const input = { eventId: proof.eventId, now: NOW, baseMarks: 100, baseXp: 37,
    authoredBudget: 100, tier: 1, mode: 'peaceful', allowGear: false, participants, economyContext: route };
  const book = reward.normalizeState({}, config, NOW);
  const state = { ...control.normalizeState(null, NOW), liveVersion: 1,
    window: { id: Math.floor(NOW / (2 * 3600000)), allowance: 0, reserved: 0, targetAllowance: 0,
      authoredAdmissionUpper: 0, mandatoryPersonalReserved: 0, fundingPermissionReserved: 0, targetShortfall: 0 } };
  const decision = { canApply: true, at: NOW, validUntil: NOW + 60000, policyRevision: 0,
    factorBps: 0, sourceSetHash: 'b'.repeat(64), manifestHash: 'c'.repeat(64) };
  const args = { controlState: state, telemetryState: null, decision, event: input,
    config: cfg, previewMoney: amount => reward.previewActivityMoney(book, config, input, amount),
    viabilitySnapshot: { proof, profileHash, supplies: [], incomeAttributionComplete: false } };
  const snapshot = () => view.buildSnapshot({ context: route, proof, participants, config: { profileHash }, now: NOW });
  return { proof, input, book, args, snapshot };
}
function supply(qty, unitAsk = 10) {
  return { id: 'ammo9', ownedQty: 0, offerQty: qty, unitAsk, makerUnitCostMicros: MICRO,
    makerNetPriceMicros: 9 * MICRO, sourceId: 'real_auction_quote', sourceRevision: 1,
    quoteAt: NOW, quoteExpiresAt: NOW + 60000 };
}

{
  const f = fixture(), old = clone(f.proof), snapshot = f.snapshot();
  assert.deepEqual(snapshot.supplies, []);
  assert.deepEqual(snapshot.allocations, []);
  assert.deepEqual(snapshot.unresolvedItems, []);
  assert.equal(f.proof.current[0].selfProvision.cashBasisMicros, 125000);
  assert.equal(f.proof.current[0].selfProvision.complete, true);
  f.args.viabilitySnapshot = snapshot;
  const plan = control.planActivity(f.args);
  assert.equal(plan.moneyBudget, 1);
  assert.equal(plan.meta.cashCostBasis.knownQty, 1);
  assert.equal(plan.meta.cashCostBasis.unknownQty, 0);
  assert.equal(plan.meta.cashCostBasis.cashBasisMicros, 125000);
  assert.equal(plan.meta.cashCostBasis.externalQuoteQty, 0);
  assert.equal(plan.meta.cashCostBasis.scope, 'completed-activity-cash-cost');
  assert.equal(plan.meta.cashCostBasis.futureSupplyProven, false);
  assert.equal(plan.meta.incomeAttributionUsed, false);
  assert.deepEqual(f.proof, old, 'Read-only cost admission mutated a staged episode');
  reward.attachMoneyBudgetPolicy(f.book, ({ previewMoney }) => control.planActivity({ ...f.args, previewMoney }));
  const accepted = reward.awardActivity(f.book, config, f.input);
  assert.equal(accepted.budget, 1);
  assert.equal(accepted.funding, 0);
  assert.equal(accepted.awards[0].xp, 37);
  const stable = clone(f.book);
  assert.equal(reward.awardActivity(f.book, config, f.input).replay, true);
  assert.deepEqual(f.book, stable);
}

// Partial unknown FIFO remains payable at a real current ask. The known shot
// never needs an external quote or gets priced a second time at that ask.
{
  const f = fixture({ opening: 1, used: 2 });
  assert.equal(f.proof.current[0].selfProvision.complete, false);
  const evidence = control.activityCostEvidence(f.proof);
  assert.deepEqual(evidence.externalDemand, [{ id: 'ammo9', qty: 1 }]);
  const missing = control.planActivity(f.args);
  assert.equal(missing.moneyBudget, 100);
  assert.equal(missing.meta.reason, 'supply-quote-unconfirmed');
  assert.equal(missing.meta.cashCostBasis.knownQty, 1);
  assert.equal(missing.meta.cashCostBasis.unknownQty, 1);
  f.args.viabilitySnapshot.supplies = [supply(1)];
  const accepted = control.planActivity(f.args);
  assert.equal(accepted.moneyBudget, 13);
  assert.equal(f.args.previewMoney(accepted.moneyBudget).awards[0].marks, 11);
  assert.equal(accepted.meta.cashCostBasis.externalQuoteQty, 1);
  const market = auction.normalizeMarketStore(), rules = auction.normalizeMarketRules();
  for (const [itemId, price] of [['ammo9', 10], ['ore', 1], ['wood', 1]]) {
    const order = auction.placeSellOrder(market, { ownerCharacterId: `maker_${itemId}`,
      itemId, qty: 1, price, category: 'materials' }, rules, NOW);
    assert(order.ok, order.error);
  }
  const raw = view.buildSnapshot({ context: route, proof: f.proof, participants: f.input.participants,
    config: { profileHash }, now: NOW, books: [['capital', market]], cities: ['capital'],
    locations: { capital: { id: 'capital', objects: [{ id: 'physical_ammo_station', station: 'ammo_bench' }] } },
    recipes: catalogs.recipeCatalog.recipes, actorOf: () => ({ characterId: 'one', inventory: [] }),
    stationMatches: (object, station) => object.station === station,
    stationFee: ({ recipe }) => recipe.silverFee,
    outputQty: recipeId => catalogs.recipeCatalog.recipes.find(recipe => recipe.id === recipeId).output.qty,
    professionAllowed: () => true, saleFeesOf: () => ({ setupFee: 0, tax: 0 }) });
  assert.equal(raw.unresolvedItems.length, 0);
  assert.equal(raw.allocations[0].demandQty, 1);
  assert.equal(raw.allocations[0].finishedOffers[0].qty, 1,
    'Already used known lot duplicated the external finished supply demand');
  f.args.viabilitySnapshot = raw;
  assert.equal(control.planActivity(f.args).moneyBudget, 13);
  assert(fixture().snapshot().unresolvedItems.length === 0, 'One unknown route poisoned a fully known route');
}

// A statistical minimum larger than the consumed known lot proves only that
// known unit. The unconsumed remainder still requires current physical supply.
{
  const f = fixture(); f.proof.minimumQtyMicros.ammo9 = 4 * MICRO;
  const evidence = control.activityCostEvidence(f.proof);
  assert.deepEqual(evidence.externalDemand, [{ id: 'ammo9', qty: 3 }]);
  assert.equal(evidence.summary.statisticalUnknownQtyMicros, 3 * MICRO);
  assert.equal(control.planActivity(f.args).moneyBudget, 100);
  f.args.viabilitySnapshot.supplies = [supply(3)];
  const plan = control.planActivity(f.args);
  assert(f.args.previewMoney(plan.moneyBudget).awards[0].marks >= 31);
  f.args.viabilitySnapshot.supplies[0].offerQty = 2;
  assert.equal(control.planActivity(f.args).meta.reason, 'supply-unavailable');
}

// No zero-cost admission can be manufactured with another event/owner/epoch,
// altered totals, negative/unsafe quantities or an episode missing its anchor.
for (const mutate of [
  f => { delete f.proof.current[0].selfProvision; },
  f => { delete f.proof.current[0].selfProvisionExpected; },
  f => { f.proof.current[0].selfProvision.ownerKey = 'other'; },
  f => { f.proof.current[0].selfProvision.eventId = 'other'; },
  f => { f.proof.current[0].selfProvision.eventHead = 0; },
  f => { f.proof.current[0].selfProvision.fromEpoch = 999; },
  f => { f.proof.current[0].selfProvision.throughEpoch++; },
  f => { f.proof.current[0].selfProvision.resources.ammo9.usedQty = 0; },
  f => { f.proof.current[0].selfProvision.resources.ammo9.cashBasisMicros = -1; },
  f => { f.proof.current[0].selfProvision.resources.ammo9.knownQty = Number.MAX_SAFE_INTEGER + 1; },
  f => { f.proof.current[0].selfProvision.resources.extra = { usedQty: 0, knownQty: 0, unknownQty: 0, cashBasisMicros: 0 }; },
  f => { f.proof.current[0].selfProvision.cashBasisMicros++; }
]) {
  const f = fixture(); mutate(f);
  const result = control.planActivity(f.args);
  assert.equal(result.moneyBudget, 100);
  assert.equal(result.meta.reason, 'supply-quote-unconfirmed');
  assert.equal(result.meta.cashCostBasis.knownQty, 0);
  assert.equal(result.meta.cashCostBasis.unknownQty, 1);
  assert.deepEqual(control.activityCostEvidence(f.proof).externalDemand, [{ id: 'ammo9', qty: 1 }]);
}

// Existing market-backed admissions retain their quote/profit/quantity gates.
{
  const f = fixture(); delete f.proof.current[0].selfProvision;
  f.args.viabilitySnapshot.supplies = [supply(1)];
  const plan = control.planActivity(f.args);
  assert.equal(f.args.previewMoney(plan.moneyBudget).awards[0].marks, 10);
  f.args.viabilitySnapshot.supplies[0].makerNetPriceMicros = 0;
  assert.equal(control.planActivity(f.args).meta.reason, 'supply-maker-unprofitable');
}
console.log('Completed self-provision cost admission OK: real gather/craft/use fee1÷8, no external asks for known actual use, mixed unknown/history remainder quotes, anchored owner/event/epoch/totals, unchanged market path, cash-only floor and replay.');
