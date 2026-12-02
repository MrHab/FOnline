#!/usr/bin/env node
'use strict';

const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const progression = require('../src/server/building-tiers');
const construction = require('../src/server/base-construction');
const personal = require('../src/server/personal-bases');
const jobs = require('../src/server/base-jobs');
const plots = require('../src/server/crafting-plots');
const clans = require('../src/server/kromka-clans');
const benefits = require('../src/server/kromka-clan-benefits');
const siege = require('../src/server/siege-resolution');
const { loadWorldEconomy } = require('../src/server/world-economy');
const tiers = require('../src/server/kromka-tiers');
const ROOT = path.join(__dirname, '..'), copy = value => JSON.parse(JSON.stringify(value));
const policy = progression.DEFAULT_POLICY;
const baseCatalog = require('../data/kromka/base-building.json');
const clanCatalog = require('../data/kromka/clan-bases.json');
const economy = loadWorldEconomy(path.join(ROOT, 'data/kromka/economy.json'));
const itemPrices = new Map(tiers.readTieredCatalogs(path.join(ROOT, 'data')).itemCatalog.items.map(row => [row.id, row.basePrice]));
const materialValue = (cost, priceOf) => Object.entries(cost).filter(([id]) => id !== 'silver')
  .reduce((sum, [id, qty]) => sum + qty * priceOf(id), 0);
function upgrade(entity, scope, typeId, target = 5) {
  let current = entity;
  while (progression.tierOf(current) < target) {
    const quote = progression.previewUpgrade(current, { scope, typeId, expectedFromTier: progression.tierOf(current) });
    assert(quote.ok, JSON.stringify(quote)); const before = copy(current);
    const result = progression.applyUpgrade(current, quote, { scope, typeId, paidCost: quote.cost });
    assert(result.ok, JSON.stringify(result)); assert.deepEqual(copy(current), before, 'Pure apply mutated its source');
    assert.equal(result.next.buildingTier, quote.fromTier + 1); current = result.next;
    assert.equal(progression.applyUpgrade(current, quote, { scope, typeId, paidCost: quote.cost }).reason, 'stale-tier');
  }
  return current;
}

assert.deepEqual(Object.keys(policy.types.city).sort(), ['weapon_bench', 'ammo_bench', 'tool_bench',
  'energy_bench', 'chem_station', 'cooking_station'].sort());
assert.deepEqual(Object.keys(policy.types.personal).sort(), baseCatalog.objects.map(row => row.id).sort());
assert.deepEqual(Object.keys(policy.types.clan).sort(), clanCatalog.modules.map(row => row.id).sort());
for (const profile of Object.values(policy.profiles)) for (const cost of Object.values(profile.costs)) {
  assert(cost.silver > 0);
  for (const [id, qty] of Object.entries(cost)) {
    assert(itemPrices.has(id), `Unknown upgrade material ${id}`); assert(Number.isSafeInteger(qty) && qty > 0);
  }
}
assert(Object.isFrozen(policy.profiles.cityStation.costs[5]));

// New city stations start atT1; all old unversioned stations retain T5 access.
// Four physical tranches are separately frozen at the prices paid then, and
// every silver fee is excluded from both their basis and compensation.
for (const station of Object.keys(policy.types.city)) {
  let state = plots.normalizeCraftingPlotState({}, economy.plots);
  let plot = plots.ensurePlot(state, economy.plots, { locationId: 'scrapTown', objectId: station, station });
  assert.equal(plot.buildingTier, 1); assert.equal(plots.stationEffects(plot).craftMaxTier, 1);
  const legacy = plots.normalizeCraftingPlotState({ plots: { legacy: { station, locationId: 'scrapTown', objectId: 'legacy' } } }, economy.plots);
  assert.equal(legacy.plots.legacy.buildingTier, 5); assert.equal(plots.stationEffects(legacy.plots.legacy).craftMaxTier, 5);
  assert.deepEqual(legacy.plots.legacy.upgradeMaterials, {}); assert.equal(legacy.plots.legacy.upgradeFees, 0);
  plot.stationOwner = { characterId: 'builder', name: 'Builder' };
  plot.stationCost = { ...plots.stationBuildCost(economy.plots, station), silver: 77 };
  plots.freezeStationRefund(plot, economy.plots, id => itemPrices.get(id), `build:${station}`);
  const originalRefund = copy(plot.stationRefund); assert.equal(Object.hasOwn(originalRefund.prices, 'silver'), false);
  let expectedRefund = originalRefund.amount, materials = progression.costOf(plot.stationCost, { currency: false }), fees = 0;
  for (let tier = 2; tier <= 5; tier++) {
    const quote = progression.previewUpgrade(plot, { scope: 'city', typeId: station, expectedFromTier: tier - 1 });
    assert(quote.ok); assert.equal(quote.toTier, tier); assert.equal(quote.effects.craftMaxTier, tier);
    assert.equal(quote.effects.maintenanceFeePct, [0, .005, .01, .015, .02][tier - 1]);
    const before = copy(plot), priceOf = id => itemPrices.get(id) * tier;
    const result = plots.applyStationUpgrade(plot, quote, { paidCost: quote.cost, config: economy.plots,
      priceOf, generation: `upgrade:${station}:${tier}`, payer: plot.stationOwner });
    assert(result.ok, JSON.stringify(result)); assert.deepEqual(copy(plot), before);
    expectedRefund += Math.floor(materialValue(quote.cost, priceOf) * economy.plots.stationRefundPct);
    fees += quote.cost.silver; materials = progression.mergeMaterials(materials, quote.cost); plot = result.next;
    assert.deepEqual(plot.stationRefund, originalRefund); assert.deepEqual(plot.stationCost, materials);
    assert.equal(plots.stationRefundValue(plot), expectedRefund); assert.equal(plot.upgradeFees, fees);
    assert.equal(Object.hasOwn(plot.upgradeMaterials, 'silver'), false);
    state.plots[plot.id] = plot;
    state = plots.normalizeCraftingPlotState(copy(state), economy.plots, () => 999999);
    plot = state.plots[plot.id]; assert.equal(plots.stationRefundValue(plot), expectedRefund);
  }
  assert.equal(plot.stationUpgradeRefunds.length, 4);
  const view = plots.publicPlot(plot, economy.plots, 'builder', 100);
  assert.equal(view.buildingTier, 5); assert.equal(view.effects.craftMaxTier, 5); assert.equal(view.nextUpgrade.reason, 'maximum-tier');
  assert.equal(plots.plotCraftFee(plot, economy.plots, 'guest', 100, 0, 100).fee, 15,
    'Metadata-only maintenance unexpectedly charged an ongoing fee');
  const retired = plots.retireLocationPlots(state, economy.plots, ['scrapTown'], () => 999999);
  assert.equal(retired.find(row => row.kind === 'stationRefunded').refund, expectedRefund);
  assert.equal(plots.takePayout(state, 'builder'), expectedRefund); assert.equal(plots.takePayout(state, 'builder'), 0);
  assert.deepEqual(plots.retireLocationPlots(plots.normalizeCraftingPlotState(copy(state), economy.plots), economy.plots, ['scrapTown']), []);
}

// An inherited city station has already compensated its previous builder.
// Only the new payer's additional material tranche becomes their entitlement.
{
  const state = plots.normalizeCraftingPlotState({}, economy.plots);
  let plot = plots.ensurePlot(state, economy.plots, { locationId: 'scrapTown', objectId: 'inherited', station: 'weapon_bench' });
  plot.stationOwner = { characterId: 'old' }; plot.stationCost = { ore: 20 };
  plots.freezeStationRefund(plot, economy.plots, id => itemPrices.get(id), 'build:old');
  plot.lessee = { characterId: 'old' }; plot.leaseStartsAt = 1; plot.leaseEndsAt = 1000;
  assert(plots.placePlotBid(state, economy.plots, plot.id, { characterId: 'new' }, 100, 999).ok);
  const at = plot.auctionEndsAt, original = plots.stationRefundValue(plot);
  plots.settleCraftingPlots(state, economy.plots, at, { priceOf: () => 999999 });
  assert.equal(plots.takePayout(state, 'old'), original); assert.equal(plot.stationOwner, null);
  const quote = progression.previewUpgrade(plot, { scope: 'city', typeId: plot.station });
  const result = plots.applyStationUpgrade(plot, quote, { paidCost: quote.cost, payer: { characterId: 'new' },
    config: economy.plots, priceOf: id => itemPrices.get(id), generation: 'upgrade:inherited' });
  assert(result.ok, JSON.stringify(result)); plot = result.next;
  assert.deepEqual(plot.stationCost, progression.costOf(quote.cost, { currency: false }));
  assert.equal(plot.stationRefund.amount, 0);
  assert.equal(plots.stationRefundValue(plot), Math.floor(materialValue(quote.cost, id => itemPrices.get(id)) * .5));
}

// Every authored personal object can advance sequentially without changing
// identity, geometry or outputs. Demolition returns half physical materials,
// including accepted upgrades, and never returns the paid currency fees.
for (const profile of baseCatalog.objects) {
  const base = personal.createPersonalBase('owner', 1); base.tier = 5;
  const built = construction.placeObject(base, { typeId: profile.id, x: 0, z: 0 }, baseCatalog, () => 100000, 2);
  assert(built.ok); assert.equal(built.object.buildingTier, 1);
  const id = built.object.id; base.objects[0] = upgrade(built.object, 'personal', profile.id);
  const expected = progression.mergeMaterials(built.object.paidMaterials, base.objects[0].upgradeMaterials);
  const restarted = personal.sanitizePersonalBase(copy(base), 'owner', baseCatalog, 100);
  assert.equal(restarted.objects[0].id, id); assert.equal(restarted.objects[0].buildingTier, 5);
  assert.deepEqual(restarted.objects[0].upgradeMaterials, base.objects[0].upgradeMaterials);
  const view = personal.publicPersonalBase(restarted, baseCatalog, 100);
  assert.equal(view.objects[0].nextUpgrade.reason, 'maximum-tier'); assert(view.objects[0].effects);
  const removed = construction.removeObject(restarted, id, baseCatalog, 101); assert(removed.ok);
  assert.deepEqual(removed.refund, Object.fromEntries(Object.entries(expected).map(([sku, qty]) => [sku, Math.floor(qty / 2)]).filter(([, qty]) => qty)));
  assert.equal(Object.hasOwn(removed.refund, 'silver'), false);
  assert.equal(construction.removeObject(restarted, id, baseCatalog, 102).ok, false);
}

// Legacy personal stations retain access and accepted offline jobs keep their
// original deadlines; upgrades speed only newly started batches.
{
  const legacy = personal.sanitizePersonalBase({ objects: [{ id: 'old-station', typeId: 'repair_bench' }] }, 'owner', baseCatalog, 1);
  assert.equal(legacy.objects[0].buildingTier, 1);
  assert.equal(legacy.objects[0].legacyCraftMaxTier, 5);
  assert.equal(personal.personalObjectEffects(legacy.objects[0]).craftMaxTier, undefined);
  const old = jobs.startBaseJob(legacy, 'parts', baseCatalog, () => 1000, 10); assert(old.ok);
  const oldDeadline = old.record.completesAt;
  legacy.objects[0] = upgrade(legacy.objects[0], 'personal', 'tool_bench');
  const fresh = jobs.startBaseJob(legacy, 'parts', baseCatalog, () => 1000, 20); assert(fresh.ok);
  assert.equal(fresh.record.completesAt - 20, Math.ceil(baseCatalog.jobs.find(row => row.id === 'parts').durationMs / 1.4));
  assert.equal(old.record.completesAt, oldDeadline);
  const roundtrip = personal.sanitizePersonalBase(copy(legacy), 'owner', baseCatalog, 30);
  assert.equal(roundtrip.jobs[0].completesAt, oldDeadline);
  assert.equal(roundtrip.jobs[1].stationObjectId, 'old-station'); assert.equal(roundtrip.jobs[1].stationTier, 5);
  assert.equal(jobs.claimBaseJob(roundtrip, fresh.record.id, baseCatalog, fresh.record.completesAt - 1).ok, false);
  assert.deepEqual(jobs.claimBaseJob(roundtrip, fresh.record.id, baseCatalog, fresh.record.completesAt).output, { weaponParts: 2 });
  assert.equal(jobs.claimBaseJob(roundtrip, fresh.record.id, baseCatalog, fresh.record.completesAt).ok, false);
}

{
  const base = personal.createPersonalBase('effects', 1); base.tier = 5;
  base.objects = ['generator_small', 'water_collector', 'storage_crate', 'wall_scrap', 'bed_fold', 'tool_bench'].map((typeId, i) =>
    upgrade({ id: `effects_${i}`, typeId, ...progression.normalizeBuildingState({}) }, 'personal', typeId));
  const view = personal.publicPersonalBase(base, baseCatalog, 10);
  assert.equal(view.energy, 13.6); assert.equal(view.water, 14); assert.equal(view.capacity.storage, 2000);
  assert.equal(view.capacity.objects, 224); assert.equal(view.capacity.queueBonus, 2);
  for (let i = 0; i < 6; i++) assert(jobs.startBaseJob(base, 'parts', baseCatalog, () => 1000, 100 + i).ok);
  assert.equal(jobs.startBaseJob(base, 'parts', baseCatalog, () => 1000, 200).ok, false);
  base.objects.push(...Array.from({ length: 20 }, (_, i) => ({ ...base.objects.find(row => row.typeId === 'wall_scrap'), id: `wall_${i}` })));
  base.objects.push(...Array.from({ length: 10 }, (_, i) => ({ ...base.objects.find(row => row.typeId === 'bed_fold'), id: `bed_${i}` })));
  assert.equal(personal.personalBuildingCapacity(base, baseCatalog).objectBonus, 20);
  assert.equal(personal.personalBuildingCapacity(base, baseCatalog).queueBonus, 4);
}

// Utilities support actual future production at a bounded total rate. T1
// changes no duration, duplicate utility rows cannot push the sum beyond10%,
// and accepted job timestamps survive later upgrades and JSON restart.
{
  const base = personal.createPersonalBase('utility-speed', 1);
  base.objects = ['tool_bench', 'generator_small', 'water_collector', 'lamp_cage'].map((typeId, i) => ({
    id: `support_${i}`, typeId, ...progression.normalizeBuildingState({}) }));
  const duration = baseCatalog.jobs.find(row => row.id === 'parts').durationMs;
  const original = jobs.startBaseJob(base, 'parts', baseCatalog, () => 1000, 10); assert(original.ok);
  assert.equal(original.record.completesAt - 10, duration);
  for (let fromTier = 1; fromTier < 5; fromTier++) {
    base.objects = base.objects.map(row => upgrade(row, 'personal', row.typeId, fromTier + 1));
    const view = personal.publicPersonalBase(base, baseCatalog, 11);
    assert.equal(view.supportJobSpeed, Number((1 + Math.min(.1, fromTier * .03)).toFixed(6)));
    const current = jobs.startBaseJob(base, 'parts', baseCatalog, () => 1000, 100 + fromTier, { queueLimit: 10 }); assert(current.ok);
    const speed = Math.min(1.54, (1 + fromTier * .1) * view.supportJobSpeed);
    assert.equal(current.record.completesAt - 100 - fromTier, Math.ceil(duration / speed));
    assert.equal(original.record.completesAt - 10, duration);
  }
  base.objects.push(...Array.from({ length: 10 }, (_, i) => ({ ...base.objects[1], id: `duplicate_support_${i}` })));
  assert.equal(personal.personalJobSupportSpeed(base), 1.1);
  const restarted = personal.sanitizePersonalBase(copy(base), 'utility-speed', baseCatalog, 1000);
  assert.equal(restarted.jobs[0].completesAt, original.record.completesAt);
  assert.equal(personal.publicPersonalBase(restarted, baseCatalog, 1000).supportJobSpeed, 1.1);
}

// Real clan APIs preserve socket→moduleId strings, require the current owner's
// manager on every application, and publish only a pure next runtime.
{
  const now = 1800000000000, store = clans.sanitizeClanStore({});
  clans.ensureBaseStates(store, clanCatalog, now);
  clans.ensureClan(store, { id: 'def', name: 'Defenders', role: 'Основатель' }, { characterId: 'founder' }, now);
  assert(clans.claimBase(store, 'def', 'hydro2', 'founder', clanCatalog, now).ok);
  const options = { clanId: 'def', baseId: 'hydro2', characterId: 'founder', catalog: clanCatalog };
  for (const profile of clanCatalog.modules) for (const socketId of profile.allowedSockets) {
    assert(clans.installModule(store, 'def', 'hydro2', socketId, profile.id, 'founder', clanCatalog, now).ok);
    assert.equal(store.bases.hydro2.modules[socketId], profile.id);
    assert.equal(store.bases.hydro2.moduleTiers[socketId].buildingTier, 1);
    if (profile.id === 'field_workshop') assert.equal(store.bases.hydro2.moduleTiers[socketId].legacyCraftMaxTier, undefined);
    for (let fromTier = 1; fromTier < 5; fromTier++) {
      const args = { ...options, socketId, expectedFromTier: fromTier };
      const quote = clans.previewClanModuleUpgrade(store, args), before = copy(store), prior = store.bases.hydro2;
      assert(quote.ok, JSON.stringify(quote));
      assert.equal(clans.applyClanModuleUpgrade(store, quote, { ...args, paidCost: {} }).reason, 'payment-unconfirmed');
      assert.equal(clans.applyClanModuleUpgrade(store, quote, { ...args, characterId: 'outsider', paidCost: quote.cost }).reason, 'permission');
      assert.equal(clans.applyClanModuleUpgrade(store, { ...quote, cost: { ...quote.cost, silver: 1 } }, { ...args, paidCost: quote.cost }).reason, 'stale-cost');
      assert.deepEqual(copy(store), before, 'A rejected clan upgrade mutated its owner');
      const result = clans.applyClanModuleUpgrade(store, quote, { ...args, paidCost: quote.cost, now: now + fromTier });
      assert(result.ok, JSON.stringify(result)); assert.deepEqual(copy(store), before, 'Pure clan upgrade mutated its source');
      assert.equal(result.next.modules[socketId], profile.id); assert.equal(result.next.moduleTiers[socketId].buildingTier, fromTier + 1);
      assert.equal(Object.hasOwn(result.next.moduleTiers[socketId].upgradeMaterials, 'silver'), false);
      store.bases.hydro2 = result.next;
      assert.equal(prior.moduleTiers[socketId].buildingTier, fromTier, 'An accepted upgrade changed an old COW reference');
      assert.equal(clans.applyClanModuleUpgrade(store, quote, { ...args, paidCost: quote.cost }).reason, 'stale-tier');
      const restarted = clans.sanitizeClanStore(copy(store));
      assert.deepEqual(restarted.bases.hydro2.moduleTiers, store.bases.hydro2.moduleTiers);
    }
    assert.equal(clans.previewClanModuleUpgrade(store, { ...options, socketId }).reason, 'maximum-tier');
  }
  const view = clans.publicClanState(store, 'def', clanCatalog).bases.find(row => row.id === 'hydro2').runtime;
  assert.equal(view.moduleTiers.yard.buildingTier, 5); assert.equal(view.moduleTiers.yard.effects.productionMultiplier, 1.2);
  assert.equal(view.moduleTiers.yard.nextUpgrade.reason, 'maximum-tier');
  assert.deepEqual(view.modules, store.bases.hydro2.modules);
  assert.deepEqual(clans.clanModuleEffects(store.bases.hydro2), { defenseMultiplier: 1.5, productionMultiplier: 1.2, craftMaxTier: 5 });
  assert.equal(view.moduleTiers.yard.effects.jobSpeed, undefined);

  // Legacy modules retain previous access without fabricated paid upgrades.
  const legacy = clans.sanitizeClanStore({ bases: { hydro2: { id: 'hydro2', modules: { yard: 'field_workshop' } } } }).bases.hydro2;
  assert.equal(legacy.moduleTiers.yard.buildingTier, 1); assert.equal(legacy.moduleTiers.yard.legacyCraftMaxTier, 5);
  assert.deepEqual(legacy.moduleTiers.yard.upgradeMaterials, {}); assert.equal(legacy.moduleTiers.yard.upgradeFees, 0);
  assert.equal(clans.clanModuleEffects(legacy).productionMultiplier, 1);
  assert.equal(clans.clanModuleEffects(legacy).craftMaxTier, 5);
  assert.equal(clans.clanModuleEffects({ id: 'hydro2', modules: { yard: 'field_workshop' },
    moduleTiers: { yard: { id: 'hydro2:yard', moduleId: 'field_workshop', ...progression.normalizeBuildingState({}) } } }).craftMaxTier, 1);
  assert.equal(clans.clanModuleEffects({}).craftMaxTier, 0);

  // Workshop production composes additively with the real territory bonus,
  // persists fractional progress, and does not manufacture a whole unit early.
  const runtime = store.bases.hydro2;
  let preview = benefits.previewClanCraftBenefit({}, runtime, 'partscraft', {}, { id: 'weaponParts', qty: 3 });
  assert.equal(preview.output.qty, 3); assert.equal(preview.credits['output:weaponParts'], .6);
  assert.deepEqual(runtime.benefitCredits, {});
  benefits.commitClanCraftBenefit(runtime, preview);
  const restartedRuntime = clans.sanitizeClanStore(copy(store)).bases.hydro2;
  preview = benefits.previewClanCraftBenefit({}, restartedRuntime, 'partscraft', {}, { id: 'weaponParts', qty: 3 });
  assert.equal(preview.output.qty, 4); assert.equal(preview.credits['output:weaponParts'], .2);
  const oreProfile = clanCatalog.bases.find(row => row.id === 'ore_exchange');
  const combined = benefits.previewClanCraftBenefit(oreProfile, { ...runtime, benefitCredits: {} }, 'partscraft', {}, { id: 'weaponParts', qty: 20 });
  assert.equal(combined.output.qty, 29, 'Territory25% plus workshop20% must total45%, without compounding');
  assert.equal(benefits.previewClanCraftBenefit({}, runtime, 'ammunition', {}, { id: 'ammo', qty: 20 }).output.qty, 20);

  // A real siege receives at most50% gate protection, snapshots it at creation,
  // and uses ordinary gate damage. Capture discards both module maps once.
  const siegeConfig = require('../data/kromka/sieges.json');
  const spec = { id: 'tier-siege', baseId: 'hydro2', defenderClanId: 'def', startAt: now, defenderBase: runtime };
  const event = siege.createSiegeEvent(spec, siegeConfig, now - 1);
  assert.equal(event.gateMaxHp, siegeConfig.gateHp * 1.5); assert.equal(event.moduleDefenseMultiplier, 1.5);
  event.status = 'active'; event.phase = 'breach'; event.qualifiedAttackerClanId = 'atk';
  const roundtripEvent = copy(event);
  for (let i = 0; i < 40; i++) assert(siege.applyObjective(roundtripEvent, { action: 'damageGate', clanId: 'atk', characterId: `a${i}` }, now + 1000, siegeConfig).ok);
  assert.equal(roundtripEvent.phase, 'breach'); assert.equal(roundtripEvent.gateHp, 500);
  for (let i = 0; i < 20; i++) assert(siege.applyObjective(roundtripEvent, { action: 'damageGate', clanId: 'atk', characterId: `b${i}` }, now + 2000, siegeConfig).ok);
  assert.equal(roundtripEvent.phase, 'core'); assert.equal(roundtripEvent.gateHp, 0);
  assert.equal(siege.createSiegeEvent({ ...spec, defenderClanId: 'unrelated' }, siegeConfig, now).gateMaxHp, siegeConfig.gateHp);
  clans.ensureClan(store, { id: 'atk', name: 'Attackers', role: 'Основатель' }, { characterId: 'attacker' }, now);
  Object.assign(roundtripEvent, { status: 'resolved', winnerClanId: 'atk', resolvedAt: now + 3000 });
  assert(siege.applyResolutionOnce(roundtripEvent, store, siegeConfig, now + 3000).captured);
  assert.deepEqual(store.bases.hydro2.modules, {}); assert.deepEqual(store.bases.hydro2.moduleTiers, {});
  assert(siege.applyResolutionOnce(roundtripEvent, store, siegeConfig, now + 3001).duplicate);
  assert(clans.installModule(store, 'atk', 'hydro2', 'yard', 'field_workshop', 'attacker', clanCatalog, now + 4000).ok);
  assert.equal(clans.releaseInactiveBases(store, clanCatalog, now + clanCatalog.inactiveReturnMs + 5000).length, 1);
  assert.deepEqual(store.bases.hydro2.modules, {}); assert.deepEqual(store.bases.hydro2.moduleTiers, {});
  assert.equal(clans.previewClanModuleUpgrade(store, { ...options, socketId: 'yard' }).reason, 'ownership');
}

// Stale/skipped tiers, changed prices, missing/partial payment and overflow
// reject before any mutable owner state or refundable material is published.
{
  const entity = { id: 'safe', ...progression.normalizeBuildingState({}) }, before = copy(entity);
  const quote = progression.previewUpgrade(entity, { scope: 'personal', typeId: 'wall_scrap', expectedFromTier: 1 });
  for (const changed of [{ ...quote, toTier: 5 }, { ...quote, entityId: 'other' }, { ...quote, cost: { ...quote.cost, silver: 1 } }])
    assert.equal(progression.applyUpgrade(entity, changed, { scope: 'personal', typeId: 'wall_scrap', paidCost: quote.cost }).ok, false);
  assert.equal(progression.applyUpgrade(entity, quote, { scope: 'personal', typeId: 'wall_scrap', paidCost: {} }).ok, false);
  assert.equal(progression.previewUpgrade(entity, { scope: 'personal', typeId: 'wall_scrap', expectedFromTier: 4 }).reason, 'stale-tier');
  const overflow = { ...entity, upgradeMaterials: { metalBarT2: Number.MAX_SAFE_INTEGER } };
  assert.equal(progression.applyUpgrade(overflow, quote, { scope: 'personal', typeId: 'wall_scrap', paidCost: quote.cost }).ok, false);
  assert.deepEqual(entity, before);
  const invalid = JSON.parse(fs.readFileSync(path.join(ROOT, 'data/kromka/building-tiers.json'), 'utf8'));
  invalid.profiles.structure.costs[2].silver = .5;
  assert.throws(() => progression.normalizePolicy(invalid), /cost/);
}
assert.equal(baseCatalog.tiers.length, 5); assert.equal(baseCatalog.tiers[4].level, 5);
assert(baseCatalog.tiers[4].objectLimit > baseCatalog.tiers[3].objectLimit);
for (const row of baseCatalog.tiers.slice(1)) {
  assert(row.upgradeCost.silver > 0);
  for (const [id, qty] of Object.entries(row.upgradeCost)) assert(itemPrices.has(id) && Number.isSafeInteger(qty) && qty > 0);
}

console.log('Building tiers OK: all current city stations, personal objects and clan modules upgrade sequentially T1–T5; exact paid safe costs/COW/permission/stale rejection, legacy cityT5/personal access, frozen cumulative material-only refunds once, resource/capacity/queue/job-speed effects, durable offline deadlines and main-baseT5. Actual clan workshop fractional output/restart/additive territory bonus, bounded siege gateHP and capture/release both-map reset verified.');
