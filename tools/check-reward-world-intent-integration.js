#!/usr/bin/env node
'use strict';

// Optional RAM candidate execution leaves both frozen model source graphs
// untouched. Without --candidates this checks the applied local model.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const Module = require('node:module');
const vm = require('node:vm');
const crypto = require('node:crypto');
const ROOT = path.resolve(__dirname, '..'), hash = bytes => crypto.createHash('sha256').update(bytes).digest('hex');
const argument = process.argv.find(arg => arg.startsWith('--candidates='))?.slice(13);
let manifest = null, core, control;
if (argument) {
  manifest = JSON.parse(fs.readFileSync(path.resolve(ROOT, argument)));
  for (const [file, expected] of [[manifest.realFile, manifest.originalSha256], [manifest.candidate, manifest.candidateSha256],
    [manifest.helper, manifest.helperSha256]]) assert.equal(hash(fs.readFileSync(file)), expected, `Changed input ${file}`);
  const mod = new Module(manifest.realFile, module); mod.filename = manifest.realFile;
  mod.paths = Module._nodeModulePaths(path.dirname(mod.filename));
  const ordinary = Module.createRequire(mod.filename), local = request => request === './reward-world-intents'
    ? require(manifest.helper) : ordinary(request);
  local.resolve = ordinary.resolve; local.cache = require.cache;
  new vm.Script(Module.wrap(fs.readFileSync(manifest.candidate, 'utf8')), { filename: mod.filename })
    .runInThisContext().call(mod.exports, mod.exports, local, mod, mod.filename, path.dirname(mod.filename));
  core = mod.exports; control = ordinary('./reward-world-model');
} else core = require('./reward-world-model');
const resolveNative = file => manifest ? require(path.join(manifest.baseRoot, file)) : require(path.join(ROOT, file));
const reward = resolveNative('src/server/reward-market');
const gathering = resolveNative('src/server/gathering');
const plots = resolveNative('src/server/crafting-plots');
const intents = require('./reward-world-intents');
const evidence = [];
function recordEvidence(row) { evidence.push(row); console.log(JSON.stringify(row)); }
const wire = value => JSON.parse(JSON.stringify(value)), snapshot = world => wire(core.snapshot(world));
const actor = world => world.agents.get('maker'), qty = (world, id) => actor(world).inventory.get(id) || 0;
function fixture(agent = {}, options = {}) {
  const world = core.createWorld({ sourceMode: 'authored', resourceLocationIds: [], seedProfile: 'none',
    intentMode: 'persistent', progressionMode: 'fixed', budgetMode: 'native', maxActionsPerHour: 30,
    agents: [{ id: 'maker', tier: 1, role: 'producer', premium: false, wallet: 1000, inventory: [], ...agent }], ...options });
  for (const owner of world.agents.values()) owner.timeRemainingMs = core.HOUR;
  return world;
}
function node(world, itemId, mode = 'peaceful') {
  const item = core.items.get(itemId), family = core.catalogs.config.families.find(row => row.raw.ids.includes(itemId));
  const definition = core.runtime.resourceDefs[family.resourceType];
  world.resources.push({ id: `intent_fixture_${itemId}`, itemId, tier: item.tier, mode, type: family.resourceType,
    toolId: definition.toolId, locationId: 'focused-intent-node', charges: 100, maxCharges: 100,
    respawnMs: core.runtime.resourceRespawnMs });
}
function demand(world, itemId, n = 10) {
  reward.noteDemand(world.book, world.config, itemId, n, world.now);
  reward.maintenanceProcurement(world.book, world.config, id => core.items.get(id)?.basePrice || 0, world.now);
  const row = reward.availableOrder(world.book, world.config, itemId, core.items.get(itemId).basePrice);
  assert(row.qty > 0, `${itemId}: fixture needs an actual backed native bid`); return row;
}
function completePending(world, oneCell = false) {
  const pending = world.pendingActions.maker; assert(pending);
  const phase = world.phaseState;
  phase.queue.push({ at: pending.finishAt, order: ++phase.order, agentId: 'maker',
    round: world.options.maxActionsPerHour, complete: true });
  core.step(world, oneCell ? { maxEvents: 1 } : {}); return world;
}
function phase(world) {
  world.phaseState = { hour: world.hour, from: world.now, through: world.now + core.HOUR,
    activeIds: ['maker'], reservedIds: [], queue: [], order: 0 };
}
function fee(world, id, batches = 1) {
  const recipe = core.recipes.get(id);
  return plots.plotCraftFee(null, core.economy.plots, 'maker', core.items.get(id).basePrice * recipe.output.qty,
    recipe.silverFee, world.now).fee * batches;
}

// Legacy remains the default and preserves actual named-operation results,
// cash/items/RNG/native budget evidence against the frozen combined control.
if (control) {
  const options = { sourceMode: 'authored', resourceLocationIds: [], seedProfile: 'none', budgetMode: 'native',
    agents: [{ id: 'maker', role: 'producer', tier: 1, wallet: 1000, premium: false,
      inventory: [{ id: 'ore', qty: 8 }, { id: 'pickaxe', qty: 1 }] }] };
  const old = control.createWorld(options), next = core.createWorld(options);
  assert.equal(next.options.intentMode, 'legacy');
  const comparable = (api, world) => {
    const value = wire(api.snapshot(world));
    for (const key of ['intentMode', 'intentDeadlineMs', 'intentMissingBidGraceMs']) delete value.options[key];
    delete value.coverage.intentMode; delete value.coverage.productionIntents; return value;
  };
  for (const [api, world] of [[control, old], [core, next]]) { actor(world).timeRemainingMs = core.HOUR; node(world, 'ore'); }
  assert.deepEqual(core.craft(next, 'maker', 'metalBar'), control.craft(old, 'maker', 'metalBar'));
  assert.deepEqual(core.gather(next, 'maker', 'ore'), control.gather(old, 'maker', 'ore'));
  assert.deepEqual(comparable(core, next), comparable(control, old));
}

// A fixed-price native T5 reservation permits an honest multi-hour parent.
// This fixture explicitly seeds funding permission through the native fund
// API; it is not a claim about market bootstrap or player profitability.
for (const initialOwnCash of [10000, 1000]) {
  let world = fixture({ tier: 5, stationTier: 5, professionTier: 5, wallet: initialOwnCash,
    inventory: [{ id: 'pistolT5', qty: 1, condition: 55 }, { id: 'pickaxeT5', qty: 1 }, { id: 'metalBarT5', qty: 1 },
      { id: 'metalBarT4', qty: 1 }, { id: 'weaponParts', qty: 1 }] }, { maxActionsPerHour: 5 });
  node(world, 'oreT5'); reward.fund(world.book, world.config, 100000, 5);
  const backed = demand(world, 'pistolT5', 1); assert(backed.reservationId);
  assert.equal(core.step(world, { maxEvents: 1 }).complete, false);
  const first = actor(world).productionIntents.active, parentId = first.id, frozen = wire(first.bid);
  assert.equal(first.itemId, 'pistolT5'); assert.equal(first.deliveredQty, 0);
  assert.equal(world.pendingActions.maker.kind, 'gather'); assert.equal(world.pendingActions.maker.productionIntentId, parentId);
  assert(qty(world, 'metalBarT5') < 2); assert.equal(qty(world, 'pistolT5'), 1);
  assert.equal(first.maxOwnCash, initialOwnCash);
  const held = { inventory: [...actor(world).inventory], wallet: actor(world).wallet, time: actor(world).timeRemainingMs,
    worked: actor(world).workedMs, resources: wire(world.resources), pending: wire(world.pendingActions) };
  assert.equal(core.actProducer(world, 'maker').pending, true, 'Repeat attempted another child while the first was pending');
  assert.deepEqual({ inventory: [...actor(world).inventory], wallet: actor(world).wallet, time: actor(world).timeRemainingMs,
    worked: actor(world).workedMs, resources: wire(world.resources), pending: wire(world.pendingActions) }, held);
  assert.equal(actor(world).productionIntents.metrics.started, 1);
  let restarted = core.restore(snapshot(world)); assert.deepEqual(snapshot(restarted), snapshot(world));
  // Another backed SKU appears after parent selection. Neither child completion
  // nor hourly candidate rotation can replace the already selected parent.
  demand(world, 'knifeT5', 1); demand(restarted, 'knifeT5', 1);
  for (let cells = 0; cells < 60 && actor(world).productionIntents.metrics.completed === 0; cells++) {
    core.step(world, { maxEvents: 1 }); core.step(restarted, { maxEvents: 1 });
    assert.deepEqual(snapshot(restarted), snapshot(world));
    const state = actor(world).productionIntents;
    if (state.active) { assert.equal(state.active.id, parentId); assert.equal(state.active.itemId, 'pistolT5');
      assert.deepEqual(state.active.bid, frozen); assert.equal(state.active.maxOwnCash, initialOwnCash); }
    if (!world.phaseState && state.metrics.completed === 0) {
      assert(world.hour >= 1); assert.equal(state.metrics.cancelled, 0,
        JSON.stringify({ hour: world.hour, closed: state.lastClosed, stops: world.stops }));
      restarted = core.restore(snapshot(restarted));
    }
  }
  const state = actor(world).productionIntents;
  assert.equal(state.metrics.completed, 1, JSON.stringify({ state, stops: world.stops, hour: world.hour }));
  assert.equal(state.metrics.started, 1); assert.equal(state.lastClosed.id, parentId); assert.equal(state.lastClosed.deliveredQty, 1);
  assert.equal(state.lastClosed.reason, 'actual-delivery'); assert.equal(state.metrics.cancelled, 0);
  assert(world.hour >= 1, 'Fixture did not exercise hourly retention');
  const costs = world.events.filter(row => row.kind === 'production-cost' && row.intentId === parentId);
  assert(costs.length > 0); assert.equal(state.metrics.spent, 897); assert.equal(state.metrics.spent, state.lastClosed.spent);
  assert.equal(actor(world).wallet, initialOwnCash - 897 + state.lastClosed.proceeds,
    'Intent spending differs from actual native wallet debits and settlement');
  assert.equal(reward.stockCount(world.book, 'pistolT5'), 1);
  assert.equal(qty(world, 'pistolT5'), 1); assert.equal(actor(world).conditions.get('pistolT5')[0].c, 55);
  const settled = world.events.filter(row => row.kind === 'procurement' && row.intentId === parentId);
  assert.equal(settled.length, 1); assert.equal(settled[0].qty, 1);
  assert.equal(core.sellToBook(world, 'maker', 'pistolT5', 1, { surplus: true }).ok, false);
  assert.equal(actor(world).productionIntents.metrics.completed, 1);
  assert.equal(reward.stockCount(world.book, 'pistolT5'), 1); core.conservation(world);
  recordEvidence({ parentRetentionFixture: true, initialOwnCash, actualSpent: state.metrics.spent,
    deliveredQty: state.metrics.deliveredQty, hoursReached: world.hour,
    actualProceeds: state.lastClosed.proceeds, retainedPersonalCondition: actor(world).conditions.get('pistolT5')[0].c,
    meaning: 'Finite existing-material endowment; not production margin or endogenous market proof' });
}

// The same chain with only800 initial cash is not a source-impossibility
// claim. Actual child+parent fees leave insufficient owned allowance for the
// mandatory native repair; cap is never enlarged to make the plan succeed.
for (const [initialOwnCash, explicitCap, failure] of [[800, undefined, 'insufficient-personal-cash'],
  [1000, 800, 'production-intent-cash-cap']]) {
  const world = fixture({ tier: 5, stationTier: 5, professionTier: 5, wallet: initialOwnCash,
    inventory: [{ id: 'pistolT5', qty: 1, condition: 55 }, { id: 'pickaxeT5', qty: 1 },
      { id: 'metalBarT5', qty: 1 }, { id: 'metalBarT4', qty: 1 }, { id: 'weaponParts', qty: 1 }] },
  explicitCap === undefined ? {} : { intentMaxOwnCash: explicitCap });
  node(world, 'oreT5'); reward.fund(world.book, world.config, 100000, 5); demand(world, 'pistolT5', 1);
  core.step(world);
  const state = actor(world).productionIntents, spent = fee(world, 'metalBarT5') + fee(world, 'pistolT5');
  assert.equal(spent, 630); assert.equal(state.metrics.spent, spent); assert.equal(state.metrics.completed, 0);
  const cap = explicitCap ?? initialOwnCash;
  assert.equal(state.active.maxOwnCash, cap); assert.equal(actor(world).wallet, initialOwnCash - spent);
  assert(world.stops[failure] > 0);
  const spare = core.personalSurplus(world, 'maker', 'pistolT5').lots[0]; assert(spare && spare.c < 100);
  const repair = core.runtime.repairPrice('pistolT5', spare.c, actor(world).profile);
  assert(repair > cap - spent); assert.equal(reward.stockCount(world.book, 'pistolT5'), 0);
  assert.equal(actor(world).conditions.get('pistolT5')[0].c, 55);
  recordEvidence({ capitalShortageFixture: true, initialOwnCash, cap, actualFees: spent,
    mandatoryRepairQuote: repair, remainingOwnCash: initialOwnCash - spent, remainingAllowance: cap - spent,
    failure, manufacturedQty: 1, deliveredQty: 0,
    meaning: 'Separate declared cash/allowance shortage; not an absent-source or equilibrium conclusion' });
  core.conservation(world);
}

// Competitor actually fills the finite bid while a child gather is pending.
// The maker still owns its genuine gathered input; no crafted sale is invented.
{
  let world = fixture({}, { agents: [{ id: 'maker', role: 'producer', tier: 1, premium: false, wallet: 1000,
    inventory: [{ id: 'pickaxe', qty: 1 }] }, { id: 'competitor', role: 'producer', tier: 1, premium: false,
    wallet: 1000, inventory: [{ id: 'metalBar', qty: 500 }] }] });
  node(world, 'ore'); const bid = demand(world, 'metalBar', 1); phase(world);
  const started = core.actProducer(world, 'maker'); assert(started.pending);
  const target = actor(world).productionIntents.active.id;
  const competitor = core.sellToBook(world, 'competitor', 'metalBar', bid.qty, { surplus: true }); assert(competitor.ok);
  assert.equal(reward.availableOrder(world.book, world.config, 'metalBar', core.items.get('metalBar').basePrice).qty, 0);
  world = core.restore(snapshot(world)); completePending(world);
  const obtained = qty(world, 'ore'); assert(obtained > 0);
  actor(world).timeRemainingMs = core.HOUR;
  assert.equal(core.actProducer(world, 'maker').reason, 'production-intent-cancelled');
  const state = actor(world).productionIntents;
  assert.equal(state.active, null); assert.equal(state.lastClosed.id, target); assert.equal(state.lastClosed.status, 'cancelled');
  assert.equal(state.metrics.completed, 0); assert.equal(state.metrics.cancelled, 1); assert.equal(qty(world, 'ore'), obtained);
  assert.equal(qty(world, 'metalBar'), 0); core.conservation(world);
}

// Exact fee cap is checked before inputs/RNG or the native auction are touched,
// including authored mode where no native-budget envelope can hide a late guard.
for (const budgetMode of ['authored', 'native']) {
  const world = fixture({}, { budgetMode, intentMaxOwnCash: 0,
    agents: [{ id: 'maker', role: 'producer', tier: 1, premium: false, wallet: 100,
      inventory: [{ id: 'ore', qty: 4 }, { id: 'weaponParts', qty: 1 }] },
    { id: 'seller', role: 'producer', tier: 1, premium: false, wallet: 100, inventory: [{ id: 'metalBar', qty: 2 }] }] });
  assert(core.list(world, 'seller', 'metalBar', 2, 11).ok); demand(world, 'pistol', 1);
  const auction = wire(world.auction), inputs = [...actor(world).inventory], wallet = actor(world).wallet, rng = world.randomState;
  const result = core.actProducer(world, 'maker'); assert.equal(result.reason, 'production-intent-cash-cap');
  assert.deepEqual(wire(world.auction), auction, 'Cap was checked after native auction fill');
  assert.deepEqual([...actor(world).inventory], inputs, 'Cap was checked after input destruction');
  assert.equal(actor(world).wallet, wallet); assert.equal(world.randomState, rng);
  assert.equal(actor(world).productionIntents.metrics.spent, 0); assert.equal(qty(world, 'pistol'), 0);
  assert.equal(Object.keys(world.pendingActions).length, 0); core.conservation(world);
}

// An intent deadline may pass during a finite paid child. The native gather
// still commits once, then the parent cancels before another craft/payment.
{
  const world = fixture({ inventory: [{ id: 'pickaxe', qty: 1 }] }, { intentDeadlineMs: 1 });
  node(world, 'ore'); demand(world, 'metalBar', 1); phase(world);
  assert.equal(core.actProducer(world, 'maker').pending, true);
  const intentId = actor(world).productionIntents.active.id;
  completePending(world, true); const obtained = qty(world, 'ore'); assert(obtained > 0);
  assert.equal(core.actProducer(world, 'maker').reason, 'production-intent-cancelled');
  const state = actor(world).productionIntents;
  assert.equal(state.lastClosed.id, intentId); assert.equal(state.lastClosed.reason, 'deadline-or-bid-expired');
  assert.equal(state.metrics.cancelled, 1); assert.equal(state.metrics.completed, 0);
  assert.equal(state.metrics.spent, 0); assert.equal(qty(world, 'ore'), obtained); assert.equal(qty(world, 'metalBar'), 0);
  core.conservation(world);
}

// A real hide-production fallback needs hunting ammunition. Finite native
// caravan stock is available, but zero parent allowance cannot debit it first
// and refuse the payment afterwards, with or without a budget COW envelope.
for (const budgetMode of ['authored', 'native']) {
  const world = fixture({ inventory: [{ id: 'pistol', qty: 1 }, { id: 'skinningKnife', qty: 1 },
    { id: 'medkit', qty: 1 }] }, { budgetMode, intentMaxOwnCash: 0 });
  reward.bootstrap(world.book, world.config, [{ id: 'ammo9', qty: 20 }], 'finite-intent-supply-fixture', world.now);
  demand(world, 'tannedHide', 1);
  assert(reward.supplyOffers(world.book, world.config, actor(world).mode, () => [], world.now).some(row => row.id === 'ammo9'));
  const reserve = wire(world.book.supplyReserve), wallet = actor(world).wallet, inventory = [...actor(world).inventory];
  core.actProducer(world, 'maker');
  assert.equal(reward.stockCount(world.book, 'ammo9'), 20); assert.deepEqual(wire(world.book.supplyReserve), reserve);
  assert.equal(actor(world).wallet, wallet); assert.deepEqual([...actor(world).inventory], inventory);
  assert.equal(actor(world).productionIntents.metrics.spent, 0); assert.equal(actor(world).huntHead, 0); core.conservation(world);
}

// Real child fees consume the fixed allowance. A later real credit cannot
// erase gross observed payments or enlarge the parent's initial risk budget.
{
  const pricing = fixture();
  const childFee = fee(pricing, 'metalBar', 2), parentFee = fee(pricing, 'pistol');
  const maxOwnCash = childFee + parentFee - 1; assert(childFee > 0 && parentFee > 0);
  const world = fixture({ inventory: [{ id: 'ore', qty: 4 }, { id: 'weaponParts', qty: 1 }] }, { intentMaxOwnCash: maxOwnCash });
  demand(world, 'pistol', 1); phase(world);
  assert.equal(core.actProducer(world, 'maker').pending, true); completePending(world, true);
  assert.equal(actor(world).productionIntents.metrics.spent, childFee);
  assert(core.credit(world, 'maker', 1000, { kind: 'issue', id: 'explicit-fixture-credit' }).ok);
  const before = snapshot(world), result = core.actProducer(world, 'maker');
  assert.equal(result.reason, 'production-intent-cash-cap');
  assert.equal(actor(world).productionIntents.active.maxOwnCash, maxOwnCash);
  assert.equal(actor(world).productionIntents.metrics.spent, childFee);
  assert.equal(intents.preview(actor(world).productionIntents, actor(world).wallet).spendAllowance, parentFee - 1);
  assert.deepEqual([...actor(world).inventory], before.agents.find(row => row.id === 'maker').inventory);
  assert.equal(world.randomState, before.randomState); assert.equal(qty(world, 'pistol'), 0); core.conservation(world);
}

if (manifest) for (const [file, expected] of [[manifest.realFile, manifest.originalSha256], [manifest.helper, manifest.helperSha256],
  [manifest.candidate, manifest.candidateSha256]])
  assert.equal(hash(fs.readFileSync(file)), expected, `Frozen source changed ${file}`);
const result = { ok: true, check: 'reward-world-intent-integration', candidateOnly: !!manifest,
  scope: ['persistent actual native parent across partial materials/hour/pending/restart', 'unique actual delivery',
    'competing finite bid/deadline cancellation', 'pre-mutation native purchase/craft/repair cost caps', 'gross actual spending despite credit', 'legacy operation parity'],
  assumptions: ['Initial own-wallet cap and 24h deadline are explicit risk-budget scenario choices',
    'T5 fixture explicitly seeds native funding permission; no bootstrap/profitability/retention claim'],
  frozenSourcesUnchanged: !!manifest };
if (manifest) fs.writeFileSync(path.join(path.dirname(path.resolve(ROOT, argument)), 'check-evidence.json'),
  JSON.stringify({ applied: false, source: manifest, checkSha256: hash(fs.readFileSync(__filename)), evidence, result }, null, 2) + '\n');
console.log(JSON.stringify(result));
