#!/usr/bin/env node
'use strict';
const assert = require('node:assert/strict');
const reward = require('../src/server/reward-market');
const control = require('../src/server/reward-budget-control');
const telemetry = require('../src/server/reward-budget-telemetry');
const basis = require('./reward-cohort-cost-basis');
const model = require('./simulate-reward-economy');
const rarityCalibration = require('./analyze-reward-t5-rarity');
const clone = value => structuredClone(value);
const create = carry => reward.normalizeState({ fundingRemainder: carry }, model.config, model.START);
const equivalenceMax = Math.min(99, reward.activityMoneyBudget(model.config, {
  baseMarks: model.routeProfiles[2].baseMarks, tier: model.routeProfiles[2].tier, mode: model.routeProfiles[2].mode }));

// The model's deterministic mean demand is checked against real awardActivity
// threshold decisions under a stratified phase-wheel sampler. This proves mean
// and fractional carry across partial batches, not random fight variance.
{
  const fallback = reward.normalizeConfig({ ...model.config, dropChance: .17, dropChanceByTier: undefined });
  for (const tier of [1, 2, 3, 4, 5]) assert.equal(reward.dropChanceForTier(fallback, tier), .17);
  const explicit = reward.normalizeConfig({ ...model.config, dropChance: .17, dropChanceByTier: { 5: .02 } });
  for (const tier of [1, 2, 3, 4]) assert.equal(reward.dropChanceForTier(explicit, tier), .17);
  assert.equal(reward.dropChanceForTier(explicit, 5), .02);
  const authored = { rewardMarket: { dropChance: .3, speciesMarks: { fold: 60 } }, plots: { fee: 1 } };
  const semanticHash = require('node:crypto').createHash('sha256').update(JSON.stringify(authored)).digest('hex');
  assert.equal(rarityCalibration.baselineEconomyCompatibility(authored, semanticHash).exactEconomySemanticEqual, true);
  const promoted = clone(authored); promoted.rewardMarket.dropChanceByTier = { 5: .02 };
  const compatibility = rarityCalibration.baselineEconomyCompatibility(promoted, semanticHash);
  assert.equal(compatibility.exactEconomySemanticEqual, false);
  assert.equal(compatibility.economyExceptTierOverrideSemanticEqual, true);
  assert.deepEqual(compatibility.normalizedAuthoredTierOverride, { 5: .02 });
  const changedOtherTier = clone(promoted); changedOtherTier.rewardMarket.dropChanceByTier = { 1: .1, 5: .02 };
  assert.throws(() => rarityCalibration.baselineEconomyCompatibility(changedOtherTier, semanticHash), /exactly tier5/);
  const changedMoney = clone(promoted); changedMoney.rewardMarket.speciesMarks.fold = 30;
  assert.throws(() => rarityCalibration.baselineEconomyCompatibility(changedMoney, semanticHash), /changed beyond/);
  const changedRecipe = clone(promoted); changedRecipe.recipeInputs = { ore: 1 };
  assert.throws(() => rarityCalibration.baselineEconomyCompatibility(changedRecipe, semanticHash), /changed beyond/);
  for (const chance of [.01, .02, .03]) for (const tier of [1, 2, 3, 4, 5]) {
    const s = model.createModel({ name: `tier-drop-${tier}-${chance}`, online: [100], premiumShare: .5, premiumLootMultiplier: 1,
      producerShare: .35, rareProducers: true, seed: 17, rewardConfigOverrides: { dropChanceByTier: { 5: chance } } });
    const cfg = s.rewardConfig, route = s.routes[tier - 1], effective = tier === 5 ? chance : model.config.dropChance;
    assert.equal(reward.dropChanceForTier(cfg, tier), effective);
    assert.equal(cfg.dropChance, model.config.dropChance);
    for (const key of ['activityMarks', 'speciesMarks', 'tierMoney', 'dangerMoney', 'treasuryShare', 'procurementShares'])
      assert.deepEqual(cfg[key], model.config[key], `Tier drop override altered ${key}`);
    const budget = Math.max(cfg.minBudget, route.baseXp * cfg.budgetPerXp)
      * cfg.gearTierMoney[tier - 1] * cfg.dangerMoney[route.mode];
    const id = s.book._rewards.get(tier).find(row => model.items.get(row.id).basePrice <= budget).id;
    const actual = reward.attachCatalog(reward.normalizeState({}, cfg, model.START), model.catalogs.itemCatalog.items);
    reward.bootstrap(actual, cfg, [{ id, qty: 1000 }], 'phase-probe', model.START);
    reward.bootstrap(s.book, cfg, [{ id, qty: 1000 }], 'phase-probe', model.START);
    const numerator = Math.round(effective * 100); let events = 0, dropped = 0;
    for (const count of [37, 41, 22]) {
      for (let i = 0; i < count; i++) {
        const value = (99.5 - (events * numerator % 100)) / 100;
        const result = reward.awardActivity(actual, cfg, { eventId: `tier_phase_${events++}`, tier, mode: route.mode,
          baseMarks: route.baseMarks, baseXp: route.baseXp, now: model.START,
          participants: [{ id: 'phase_actor', contribution: 1 }],
          priceOf: sku => model.items.get(sku).basePrice, random: () => value });
        if (result.loot) dropped++;
      }
      model.drawRewardGear(s, route, count);
      assert.equal(s.gearWanted[tier - 1], dropped, `Tier${tier} p${chance} partial${events}`);
      assert.equal(s.gearReceived[tier - 1], dropped);
      assert.ok(Math.abs(s.gearFractions[tier - 1] - (events * numerator % 100) / 100) < 1e-8);
    }
    assert.equal(dropped, numerator);
  }
}

// Exact cohort settlement is compared with individual production policy-hook
// awards, rather than assuming that group-level premium rounding is equivalent.
for (const carry of [0, .2, .4, .6, .8]) for (const premium of [false, true]) for (const count of [1, 2, 5, 6, 37, 1001]) {
  const ordinary = create(carry), aggregate = create(carry), route = model.routeProfiles[2], amount = equivalenceMax;
  reward.attachMoneyBudgetPolicy(ordinary, () => ({ moneyBudget: amount }));
  for (let i = 0; i < count; i++) reward.awardActivity(ordinary, model.config, {
    eventId: `cohort_equivalence_${i}`, tier: route.tier, mode: route.mode,
    baseMarks: route.baseMarks, allowGear: false, participants: [{ id: 'c', contribution: 1, marksMultiplier: premium ? 1.5 : 1 }] });
  model.awardCohort(aggregate, route, count, premium, model.START, model.config, amount);
  for (const field of ['issued', 'premium', 'funded', 'activities']) assert.equal(aggregate.metrics[field], ordinary.metrics[field],
    `${field}: count${count} premium${premium} carry${carry}`);
  assert.equal(aggregate.treasury, ordinary.treasury);
  assert.ok(Math.abs(aggregate.fundingRemainder - ordinary.fundingRemainder) < 1e-8);
}

// A cohort count is expanded into identical actual events; it is never passed
// as a larger authored reward or an aggregate premium rounding shortcut.
for (const carry of [0, .2, .4, .6, .8]) for (const count of [1, 2, 5, 37, 1001])
  for (const premiumCount of [...new Set([0, Math.floor(count / 2), count])]) for (const amount of [0, 1, 4, 5, 18, equivalenceMax]) {
    const route = model.routeProfiles[2], ordinary = create(carry);
    reward.attachMoneyBudgetPolicy(ordinary, () => ({ moneyBudget: amount }));
    for (let i = 0; i < count; i++) reward.awardActivity(ordinary, model.config, {
      eventId: `weighted_${i}`, tier: route.tier, mode: route.mode, baseMarks: route.baseMarks,
      allowGear: false, participants: [{ id: basis.OWNER, contribution: count,
        marksMultiplier: i >= count - premiumCount ? 1.5 : 1 }] });
    const preview = model.previewCohortMoney({ now: model.START, rewardConfig: model.config,
      book: { fundingRemainder: carry } }, route, count, premiumCount, amount);
    assert.equal(preview.actualPersonal, ordinary.metrics.issued);
    assert.equal(preview.funding, ordinary.metrics.funded);
    assert.ok(Math.abs(preview.fundingRemainder - ordinary.fundingRemainder) < 1e-8);
    assert.deepEqual(preview.awards, [{ id: basis.OWNER, marks: ordinary.metrics.issued }]);
  }

// Private receipt owners keep the production bound unchanged: hundreds of
// actual receipt lots across200 actors are two FIFO lots per owner, with exact
// committed cash and quantity sums. Restart retains independent epochs/heads.
{
  const actors = Array.from({ length: 200 }, (_, i) => ({ basisOwnerKey: `actual_owner_${i}` }));
  const s = { solo: false, hunter: new Map(), producer: new Map(), equipment: [actors] };
  s.cohortCostBasis = basis.create(s); basis.setRoute(s, actors, { ammo9: 2 });
  let actualPaid = 0, provenCost = 0;
  for (let i = 0; i < 400; i++) {
    const cost = (i % 2 + 1) * 1000000, before = basis.begin(s);
    s.hunter.set('ammo9', (s.hunter.get('ammo9') || 0) + 1); actualPaid += cost;
    basis.end(s, before, { kind: 'purchase', cashCostMicros: cost,
      outputs: [{ id: 'ammo9', qty: 1, slot: 'hunter', totalCostMicros: cost }] });
  }
  assert.equal(basis.summary(s).ownerCount, 200); assert.equal(basis.summary(s).maxOwnerLots, 2);
  assert.equal(basis.summary(s).capacityLosses, 0); basis.audit(s);
  for (const actor of actors) for (const expectedCost of [1000000, 2000000]) {
    basis.selectActor(s, actor); const before = basis.begin(s);
    const left = s.hunter.get('ammo9') - 1;
    if (left) s.hunter.set('ammo9', left); else s.hunter.delete('ammo9');
    basis.end(s, before, { kind: 'use', items: [{ id: 'ammo9', qty: 1, slot: 'hunter' }] });
    const eventId = `${actor.basisOwnerKey}_${expectedCost}`, episode = basis.episode(s, eventId, actor.basisOwnerKey);
    assert.equal(episode.selfProvision.cashBasisMicros, expectedCost);
    assert.equal(episode.selfProvision.unknownQty, 0); provenCost += expectedCost;
    assert.equal(control.activityCostEvidence({ eventId, current: [episode] }).summary.acceptedEpisodes, 1);
  }
  assert.equal(provenCost, actualPaid); basis.audit(s);
  const saved = [...s.cohortCostBasis.owners].map(([id, row]) => [id, structuredClone(row.state)]);
  basis.restart(s);
  assert.deepEqual([...s.cohortCostBasis.owners].map(([id, row]) => [id, row.state]), saved);
}

// A mixed owner's ordinary and premium events can be separated by other
// owners. Independent segment phases preserve actual per-event premium floors.
for (const standardCarry of [0, .2, .4, .6, .8]) for (const premiumCarry of [0, .2, .4, .6, .8])
  for (const amount of [1, 4, 18, equivalenceMax]) {
    const route = model.routeProfiles[2], row = { ownerKey: 'mixed_owner', count: 7, premiumCount: 3 };
    const fixture = { now: model.START, rewardConfig: model.config, book: { fundingRemainder: standardCarry } };
    const ordinary = create(standardCarry), premium = create(premiumCarry);
    for (const book of [ordinary, premium]) reward.attachMoneyBudgetPolicy(book, () => ({ moneyBudget: amount }));
    for (const [book, count, multiplier] of [[ordinary, 4, 1], [premium, 3, 1.5]])
      for (let i = 0; i < count; i++) reward.awardActivity(book, model.config, { eventId: `mixed_segment_${i}`,
        tier: route.tier, mode: route.mode, baseMarks: route.baseMarks, allowGear: false,
        participants: [{ id: row.ownerKey, contribution: row.count, marksMultiplier: multiplier }] });
    const preview = model.previewOwnerMoney(fixture, route, row, amount, standardCarry, premiumCarry);
    assert.equal(preview.actualPersonal, ordinary.metrics.issued + premium.metrics.issued);
    assert.equal(preview.funding, ordinary.metrics.funded + premium.metrics.funded);
    assert.deepEqual(preview.awards, [{ id: row.ownerKey, marks: ordinary.metrics.issued + premium.metrics.issued }]);
  }

// Sharing actual physical supplies between owners never relabels the donor's
// historical debit as the recipient's purchase or claims a zero-cost gift.
{
  const actors = [{ basisOwnerKey: 'donor' }, { basisOwnerKey: 'borrower' }];
  const s = { solo: false, hunter: new Map(), equipment: [actors] };
  s.cohortCostBasis = basis.create(s); basis.setRoute(s, actors, { ammo9: 2 });
  let before = basis.begin(s); s.hunter.set('ammo9', 2);
  basis.end(s, before, { kind: 'purchase', cashCostMicros: 6000000,
    outputs: [{ id: 'ammo9', qty: 2, slot: 'hunter', totalCostMicros: 6000000 }] });
  basis.selectActor(s, actors[1]); before = basis.begin(s); s.hunter.set('ammo9', 1);
  basis.end(s, before, { kind: 'use', items: [{ id: 'ammo9', qty: 1, slot: 'hunter' }] });
  const used = basis.episode(s, 'borrowed_use', 'borrower');
  assert.equal(used.selfProvision.unknownQty, 1); assert.equal(used.selfProvision.cashBasisMicros, 0);
  assert.equal(basis.summary(s).capacityLosses, 0); basis.audit(s);
}

// Real committed gather/craft/transfer/purchase/use operations carry exact
// actual cash basis. An untracked addition becomes an unknown FIFO barrier.
{
  const s = { solo: true, producer: new Map(), hunter: new Map() };
  s.cohortCostBasis = basis.create(s);
  let before = basis.begin(s); s.producer.set('ore', 10);
  basis.end(s, before, { kind: 'gather', outputs: [{ id: 'ore', qty: 10, slot: 'producer' }] });
  before = basis.begin(s); s.producer.delete('ore'); s.producer.set('ammo9', 4);
  basis.end(s, before, { kind: 'craft', inputs: [{ id: 'ore', qty: 10, slot: 'producer' }],
    output: { id: 'ammo9', qty: 4, slot: 'producer' }, cashFeeMicros: 3000000 });
  before = basis.begin(s); s.producer.delete('ammo9'); s.hunter.set('ammo9', 4);
  basis.end(s, before, { kind: 'transfer', id: 'ammo9', qty: 4, fromSlot: 'producer', toSlot: 'hunter' });
  before = basis.begin(s); s.hunter.set('ammo9', 6);
  basis.end(s, before, { kind: 'purchase', outputs: [{ id: 'ammo9', qty: 2, slot: 'hunter', totalCostMicros: 10000000 }], cashCostMicros: 10000000 });
  before = basis.begin(s); s.hunter.delete('ammo9');
  basis.end(s, before, { kind: 'use', items: [{ id: 'ammo9', qty: 6, slot: 'hunter' }] });
  const first = basis.episode(s, 'actual_complete');
  assert.equal(first.selfProvision.complete, true); assert.equal(first.selfProvision.cashBasisMicros, 13000000);
  const proof = { eventId: 'actual_complete', current: [{ ownerKey: basis.OWNER, resources: { ammo9: 6 }, ...first }] };
  assert.equal(control.activityCostEvidence(proof).summary.knownQty, 6);
  s.hunter.set('ammo9', 1); before = basis.begin(s); s.hunter.delete('ammo9');
  basis.end(s, before, { kind: 'use', items: [{ id: 'ammo9', qty: 1, slot: 'hunter' }] });
  const unknown = basis.episode(s, 'unknown_complete');
  assert.equal(unknown.selfProvision.complete, false); assert.equal(unknown.selfProvision.unknownQty, 1);
  assert.equal(unknown.selfProvision.cashBasisMicros, 0);
  basis.restart(s);
}

const args = { name: 'live-cohort-contract', online: [100, 100, 100], premiumShare: .5, premiumLootMultiplier: 1,
  producerShare: .35, rareProducers: true, seed: 17 };
const base = model.simulate(args);
const enabled = model.simulate({ ...args, rewardBudgetControl: { mode: 'simulation', live: true } });
const individualOwners = model.simulate({ ...args, individualOwnerPolicyProbes: true,
  rewardBudgetControl: { mode: 'simulation', live: true } });
assert.deepEqual(individualOwners.money, enabled.money, 'Equivalent owner cost signatures changed actual money');
assert.deepEqual(individualOwners.series, enabled.series, 'Equivalent owner cost signatures changed physical throughput');
assert.deepEqual(individualOwners.crafted, enabled.crafted);
assert.equal(base.budgetControl, undefined);
assert.equal(base.parameters.productionPriority, 'rotate'); assert.equal(enabled.parameters.productionPriority, 'rotate');
assert.equal(enabled.money.difference, 0); assert.equal(enabled.items.difference, 0);
// Different actual cash receipts can change finite purchases/production. Exact
// physical equivalence is required above for the identical owner policy, not
// between an uncontrolled cash policy and its controlled counterfactual.
for (const row of [base, enabled]) assert.ok(row.kills > 0 && row.kills <= row.plannedKills);
assert.equal(enabled.budgetControl.fullServerCoverage, false);
assert.equal(enabled.budgetControl.livePolicy, true); assert.ok(enabled.budgetControl.reducedActivities > 0);
assert.ok(enabled.money.issuedPersonal < base.money.issuedPersonal);
assert.ok(enabled.budgetControl.decisions.some(row => row.canApply && row.factorBps < 10000));
for (const row of enabled.budgetControl.admissions) {
  assert.ok(row.moneyBudget > 0 && row.moneyBudget <= row.authoredBudget);
  assert.equal(row.targetIsSoft, true);
  assert.ok(row.moneyBudget >= row.monotoneMinimumBudget);
  assert.equal(row.cashCostBasis.rejectedEpisodes, 0);
}
for (const row of enabled.budgetControl.costEvidence) {
  assert.equal(row.cashCostBasis.usedQty, row.resources.reduce((n, part) => n + part.qty, 0));
  assert.ok(row.cashCostBasis.acceptedEpisodes >= 1);
  assert.equal(row.quotes.length, 0, 'Known consumed lots invented external maker quotes');
}
assert.ok(enabled.budgetControl.selfProvisionOperations.purchase > 0);
assert.ok(enabled.budgetControl.selfProvisionOperations.use > 0);
assert.equal(enabled.budgetControl.ownerSidecars.ownerCount, 65);
assert.equal(enabled.budgetControl.ownerSidecars.capacityLosses, 0);
assert.ok(enabled.budgetControl.ownerSidecars.maxOwnerLots < 128);
// Owned physical quantity alone cannot invent an external ask/maker profit.
{
  const s = model.createModel({ ...args, rewardBudgetControl: { mode: 'simulation', live: true } });
  const route = s.routes[0], ctx = model.liveContext(route);
  model.addGoods(s.hunter, 'ammo9', 10);
  const proof = { version: 1, eventId: 'untracked', at: s.now, routeKey: ctx.routeKey,
    profileKey: ctx.profileKey, current: [{ ownerKey: basis.OWNER, resources: { ammo9: 1 } }] };
  const snapshot = model.liveSupplySnapshot(s, route, proof);
  assert.equal(snapshot.supplies.length, 0);
  assert.equal(snapshot.profileHash, s.budgetControlRuntime.telemetryConfig.profileHash);
  assert.equal(control.activityCostEvidence(proof).summary.unknownQty, 1);
}
const solo = model.simulate({ ...args, online: [1, 1, 1], rewardBudgetControl: { mode: 'simulation', live: true } });
for (const action of ['gather', 'craft', 'transfer', 'use']) assert.ok(solo.budgetControl.selfProvisionOperations[action] > 0, action);
assert.equal(solo.money.difference, 0); assert.equal(solo.items.difference, 0);
assert.ok(enabled.budgetControl.fallbacks['warming-up'] > 0);
assert.deepEqual(enabled.budgetControl.coveredSources, ['auction', 'crafting-plots', 'repair-service', 'reward-market', 'site-crafting']);
assert.match(enabled.budgetControl.sourceSetHash, /^[a-f0-9]{64}$/);

// Saved live evidence and permissions normalize without invented money. A
// change of profile version invalidates only that route's readiness.
{
  const s = model.createModel({ ...args, rewardBudgetControl: { mode: 'simulation', live: true } });
  for (const n of args.online) model.step(s, n);
  const r = s.budgetControlRuntime;
  assert.deepEqual(control.normalizeState(clone(r.state), s.now), r.state);
  assert.deepEqual(telemetry.normalizeState(clone(r.telemetry), r.telemetryConfig), r.telemetry);
  const old = clone(r.telemetryConfig);
  old.profiles['combat-v1'].version = 'changed';
  const next = telemetry.normalizeConfig(old);
  const capture = telemetry.captureActivity(r.telemetry, { ownerKeys: ['cohort_1'], eventId: 'changed_profile',
    routeKey: model.liveContext(s.routes[0]).routeKey, profileKey: 'combat-v1', now: s.now }, next);
  assert.equal(capture.proof.complete, false); assert.ok(capture.proof.reasons.includes('route-warming-up'));
  const used = telemetry.recordUse(capture.state, { ownerKey: basis.OWNER, at: s.now,
    acceptedOperationId: 'changed_route_use', items: [{ id: 'ammo9', qty: 1 }] }, next);
  const changed = telemetry.captureActivity(used, { ownerKeys: [basis.OWNER], eventId: 'changed_other_route',
    routeKey: model.liveContext(s.routes[1]).routeKey, profileKey: 'combat-v1', now: s.now }, next);
  assert.equal(changed.proof.complete, false, 'Shared production profile version failed to invalidate its other routes');
  const route = s.routes[2], ordinary = create(s.book.fundingRemainder);
  const baseline = reward.activityMoneyBudget(model.config, { baseMarks: route.baseMarks, tier: route.tier, mode: route.mode });
  const allocations = [{ ownerKey: 'settle_a', count: 3, premiumCount: 1, moneyBudget: 5, status: 'active' },
    { ownerKey: 'settle_b', count: 6, premiumCount: 3, moneyBudget: 7, status: 'active' },
    { ownerKey: 'settle_c', count: 2, premiumCount: 1, moneyBudget: null, status: 'fallback' }];
  let money = baseline, event = 0;
  reward.attachMoneyBudgetPolicy(ordinary, () => ({ moneyBudget: money }));
  for (const premium of [false, true]) for (const row of allocations) {
    money = row.moneyBudget ?? baseline;
    for (let i = 0; i < (premium ? row.premiumCount : row.count - row.premiumCount); i++)
      reward.awardActivity(ordinary, model.config, { eventId: `settle_individual_${event++}`,
        tier: route.tier, mode: route.mode, baseMarks: route.baseMarks, allowGear: false,
        participants: [{ id: row.ownerKey, contribution: 1, marksMultiplier: premium ? 1.5 : 1 }] });
  }
  const before = { issued: s.book.metrics.issued, funded: s.book.metrics.funded,
    premium: s.book.metrics.premium, activities: s.book.metrics.activities };
  model.settleOwnerCohort(s, route, { baseline, allocations });
  for (const field of Object.keys(before)) assert.equal(s.book.metrics[field] - before[field], ordinary.metrics[field]);
  assert.ok(Math.abs(s.book.fundingRemainder - ordinary.fundingRemainder) < 1e-8);
  model.conservation(s);
}
console.log(JSON.stringify({ defaultNet: base.money.netMoneyAdded, liveNet: enabled.money.netMoneyAdded,
  reduction: base.money.netMoneyAdded - enabled.money.netMoneyAdded, completed: enabled.completedActivityFraction,
  reducedActivities: enabled.budgetControl.reducedActivities, gap: enabled.money.difference,
  targetStillExceeded: enabled.budgetControl.admissions.some(row => row.targetShortfall > 0),
  scope: 'exercised-cohorts', actualClientsVerified: 0 }));
console.log('Live cohort OK: five carry phases and mixed premium counts match individual policy-hook awards; independent bounded owner FIFO receipts/use/cash and restart reconcile to actual communal quantities, unknown borrowing stays unknown, production profile/strict supply view and same-family floors apply; no equilibrium, individual wallet or client-load claim.');
