#!/usr/bin/env node
'use strict';

// Run against the isolated integration workspace until the opt-in core patch is
// accepted. These are actual native core calls, with explicit fixture openings.
const assert = require('node:assert/strict');
const core = require('./reward-world-model');
const budget = require('./reward-world-budget');
const reward = require('../src/server/reward-market');
const operations = require('./reward-world-budget-operations');
const clone = value => structuredClone(value), MICRO = 1000000, MINUTE = 60000;
const owner = world => world.agents.get('hunter');
const wire = world => JSON.parse(JSON.stringify(core.snapshot(world)));
const basis = world => Object.values(world.book.budgetTelemetry.selfProvisionShards).flatMap(Object.values)
  .find(row => row.ownerKey === 'hunter');
const actorTelemetry = world => Object.values(world.book.budgetTelemetry.ownerShards)
  .find(rows => rows.hunter)?.hunter;
let scenarios = 0;
function fixture(options = {}) {
  const world = core.createWorld({ budgetMode: 'native', sourceMode: 'legacy-v3', strategyMode: 'maintained',
    seedProfile: 'none', killsPerHour: 30, agents: [{ id: 'hunter', tier: 1, role: 'hunter', species: 'dustling',
      mode: 'peaceful', wallet: 100000, inventory: [{ id: 'pistol', qty: 1 }, { id: 'pickaxe', qty: 1 }],
      ...options.agent }, { id: 'maker', tier: 1, role: 'producer', wallet: 10000,
      inventory: [{ id: 'ore', qty: 100 }, { id: 'wood', qty: 100 }] }], ...options.world });
  reward.bootstrap(world.book, world.config, [{ id: 'ammo9', qty: 250 }, { id: 'medkit', qty: 30 },
    { id: 'repairKit', qty: 30 }], 'supply', world.now);
  owner(world).timeRemainingMs = core.HOUR; world.agents.get('maker').timeRemainingMs = core.HOUR;
  assert.equal(typeof world.book._moneyBudgetPolicy, 'function');
  assert.equal(world.budget.manifest.hooks.buySupply, 'actual-paid-basis');
  assert.equal(world.budget.manifest.hooks.sourceAction, undefined);
  return world;
}
function prepare(world) {
  for (const [id, n] of [['ammo9', 150], ['medkit', 20], ['repairKit', 20]])
    assert(core.buySupply(world, owner(world), id, n).ok, `Actual ${id} purchase`);
  core.conservation(world);
}
function kill(world, at = world.now) {
  world.now = at; world.hour = Math.floor((at - core.START) / core.HOUR); owner(world).timeRemainingMs = core.HOUR;
  const result = core.hunt(world, owner(world)); assert(result.ok, result.reason);
  core.conservation(world); budget.audit(world); return result;
}
function warm(world) {
  prepare(world); let result;
  for (let i = 0; i <= 10; i++) result = kill(world, core.START + i * 6 * MINUTE);
  return result;
}

// Optional means the old authored default has neither sidecar nor callback.
{
  const world = core.createWorld({ sourceMode: 'legacy-v3', seedProfile: 'none', population: 1 });
  assert.equal(world.options.budgetMode, 'authored'); assert.equal(world.budget, undefined);
  assert.equal(world.book._moneyBudgetPolicy, undefined);
  assert.equal(core.hunt(world, 'missing').reason, 'unknown-agent');
  const native = fixture(); assert.equal(core.hunt(native, 'missing').reason, 'unknown-agent');
  assert.equal(core.transferCash(native, 'hunter', 'hunter', 1).reason, 'self-transfer');
  assert.equal(core.transferItems(native, 'hunter', 'missing', []).reason, 'unknown-agent');
  scenarios++;
}

// Actual payment and exact current-shot consumption precede policy capture.
for (const premium of [false, true]) {
  const world = fixture({ agent: { premium } }), config = clone(world.config), result = warm(world);
  assert(result.budgetPolicy, 'Hunt must expose the actual native decision');
  assert(result.budget <= result.authoredBudget, JSON.stringify(result.budgetPolicy));
  const cost = result.budgetPolicy.cashCostBasis;
  assert(cost.knownQty > 0); assert.equal(cost.unknownQty, 0); assert.equal(cost.externalQuoteQty, 0);
  const current = world.book.receipts[result.eventId].budgetPolicy;
  assert.deepEqual(current, result.budgetPolicy);
  const route = core.runtime.route('dustling', 1, 'peaceful', 'pistol');
  assert.equal(cost.knownQty, route.shotsPerKill + 1, 'Current hour medkit and current kill shots, no later-use lag');
  assert.equal(basis(world).pending.usedQty, 0, 'Accepted reward consumes its own episode once');
  const hunt = world.events.filter(row => row.kind === 'hunt').at(-1);
  for (const key of ['eventId', 'budget', 'authoredBudget', 'budgetPolicy', 'marks']) assert.deepEqual(hunt[key], result[key]);
  assert.deepEqual(world.config, config); assert.equal(budget.audit(world).audit.gap, 0);
  assert.equal(budget.coverage(world).fullServerCoverage, false);
  const next = kill(world, world.now + 6 * MINUTE);
  assert(['active', 'active-viability-limited'].includes(next.budgetPolicy.status));
  assert.equal(next.budgetPolicy.cashCostBasis.knownQty, route.shotsPerKill);
  assert.equal(next.budgetPolicy.cashCostBasis.unknownQty, 0);
  assert.equal(basis(world).pending.usedQty, 0);
  const accepted = wire(world), replay = core.hunt(world, owner(world), { eventId: next.eventId });
  assert(replay.replay); assert.deepEqual(wire(world), accepted, 'Replay must not reroll, consume or advance any head');
  scenarios++;
}

// Scheduler-only fixture uses the existing explicit nodes, not a claim of
// authored geographic coverage. The real pending/finish loop pays exactly once
// and persists an in-flight action without costs or XP at admission.
{
  const world = fixture({ world: { maxActionsPerHour: 1 } }); prepare(world); budget.audit(world);
  world.options.sourceMode = 'authored';
  const beforeAmmo = owner(world).inventory.get('ammo9'), beforeMarks = owner(world).wallet;
  const head = world.budget.operationSequence, issued = world.book.metrics.issued;
  const first = core.step(world, { activeIds: ['hunter'], maxEvents: 1 });
  assert.equal(first.complete, false); assert(world.pendingActions.hunter);
  assert.equal(owner(world).huntHead, 0); assert.equal(owner(world).xp, 0);
  assert.equal(owner(world).wallet, beforeMarks); assert.equal(owner(world).inventory.get('ammo9'), beforeAmmo);
  assert.equal(world.budget.operationSequence, head); assert.equal(world.book.metrics.issued, issued);
  const resumed = core.restore(wire(world));
  core.step(world, { maxEvents: 1 }); core.step(resumed, { maxEvents: 1 });
  assert.equal(owner(world).huntHead, 1); assert.equal(owner(resumed).huntHead, 1);
  assert.deepEqual(wire(resumed), wire(world));
  const result = owner(world).lastHunt;
  assert.equal(result.eventId, 'world_hunter_hunt_1');
  assert.equal(basis(world).pending.usedQty, 0);
  assert.equal(beforeAmmo - owner(world).inventory.get('ammo9'), core.runtime.route('dustling', 1, 'peaceful', 'pistol').shotsPerKill);
  scenarios++;
}

// Longer accepted shot sequences exercise multiple field repairs even though
// the current authored single-target routes need fewer shots. Only the batch
// grouping changes: compare against the exact old native per-shot sequence.
{
  const original = fixture({ agent: { inventory: [{ id: 'pistol', qty: 1, condition: 9.95 }] } }); prepare(original);
  const saved = wire(original), grouped = core.restore(saved), sequential = core.restore(saved), shots = 150;
  const restoreQty = core.runtime.fieldRepairRestore(owner(grouped).profile, 'pistol');
  const shotWear = core.runtime.shotWear(owner(grouped).profile), brokenBelow = core.economy.zones.brokenBelowCondition;
  const before = owner(grouped).inventory.get('repairKit'), sequenceBefore = grouped.budget.operationSequence;
  operations.personal(grouped, owner(grouped), (draft, actor) => {
    operations.huntCosts(draft, actor, { ammunition: 'ammo9', shots, med: 1, weaponId: 'pistol',
      weaponLot: actor.conditions.get('pistol')[0], restoreQty, shotWear, brokenBelow }, core);
    return { ok: true };
  });
  operations.personal(sequential, owner(sequential), (draft, actor) => {
    const lot = actor.conditions.get('pistol')[0];
    operations.run(draft, actor, 'use', () => core.consumeItems(draft, actor, [{ id: 'medkit', qty: 1 }], 'hunt-use'));
    for (let index = 0; index < shots; index++) {
      if (lot.c < brokenBelow) operations.run(draft, actor, 'use', () => {
        const result = core.consumeItems(draft, actor, [{ id: 'repairKit', qty: 1 }], 'hunt-use');
        lot.c = Math.min(100, lot.c + restoreQty); lot.record.condition = lot.c; return result;
      });
      operations.run(draft, actor, 'use', () => {
        const result = core.consumeItems(draft, actor, [{ id: 'ammo9', qty: 1 }], 'hunt-use');
        lot.c = Math.max(1, lot.c - shotWear); lot.record.condition = lot.c; return result;
      });
    }
    return { ok: true };
  });
  const kits = before - owner(grouped).inventory.get('repairKit'); assert(kits > 1);
  assert.deepEqual([...owner(grouped).inventory], [...owner(sequential).inventory]);
  assert.deepEqual([...owner(grouped).conditions], [...owner(sequential).conditions]);
  assert.deepEqual(grouped.book.itemFlows, sequential.book.itemFlows);
  assert.deepEqual(basis(grouped).pending, basis(sequential).pending, 'FIFO paid basis must be exactly additive across burst grouping');
  for (const key of ['resources', 'cashServiceCost', 'wearLiabilityMicros', 'wearByKey', 'unresolved'])
    assert.deepEqual(actorTelemetry(grouped).pending[key], actorTelemetry(sequential).pending[key]);
  assert(grouped.budget.operationSequence - sequenceBefore <= 2 * kits + 2,
    'One frame per uninterrupted shot burst, not per bullet');
  const eventId = 'world_hunter_burst-fixture_1', used = basis(grouped).pending.usedQty;
  const award = reward.awardActivity(grouped.book, grouped.config, { eventId, now: grouped.now,
    kind: 'enemy', creatureTypeId: 'dustling', tier: 1, mode: 'peaceful', baseMarks: 22, baseXp: 25,
    allowGear: false, participants: [{ id: 'hunter', contribution: 1 }] });
  core.credit(grouped, owner(grouped), award.awards[0].marks, { kind: 'issue', id: 'burst-fixture-award', from: 'reward-market' });
  assert.equal(used, shots + kits + 1); assert.equal(basis(grouped).pending.usedQty, 0);
  const accepted = wire(grouped); assert(reward.awardActivity(grouped.book, grouped.config, { eventId }).replay);
  assert.deepEqual(wire(grouped), accepted); core.conservation(grouped); scenarios++;
}

// Actual core transactions must retain the sidecar and bind callbacks to the
// canonical adopted world, including following independent mutations.
{
  const world = fixture(); warm(world);
  const oldOwner = owner(world), before = wire(world);
  assert(core.transaction(world, () => ({ ok: true })).ok);
  assert.equal(owner(world), oldOwner); assert.equal(typeof world.book._moneyBudgetPolicy, 'function');
  assert.deepEqual(wire(world), before);
  const accepted = wire(world), rejected = core.transaction(world, draft => {
    core.credit(draft, owner(draft), 77, 'explicit-fixture-income');
    assert(core.buySupply(draft, owner(draft), 'ammo9', 1).ok);
    return { ok: false, reason: 'explicit-discard' };
  });
  assert.equal(rejected.reason, 'explicit-discard'); assert.deepEqual(wire(world), accepted);
  assert(core.transaction(world, draft => {
    core.credit(draft, owner(draft), 77, 'explicit-fixture-income');
    return core.buySupply(draft, owner(draft), 'ammo9', 1);
  }).ok);
  assert.equal(typeof world.book._moneyBudgetPolicy, 'function');
  core.burn(world, owner(world), 3, 'independent-other-payment');
  const result = kill(world, world.now + 6 * MINUTE);
  assert.notEqual(result.budgetPolicy.reason, 'audit-unavailable'); assert.equal(budget.audit(world).audit.gap, 0);
  assert.equal(world.budget.ledger.lastAudit.actualTotal, core.conservation(world).cash.custody);
  const saved = wire(world), restarted = core.restore(saved);
  assert.equal(typeof restarted.book._moneyBudgetPolicy, 'function');
  assert.equal(restarted.budget.operationSequence, world.budget.operationSequence);
  const next = world.now + 6 * MINUTE;
  assert.deepEqual(kill(restarted, next), kill(world, next));
  assert.deepEqual(wire(restarted), wire(world)); scenarios++;
}

// No full-world JSON clone per kill; failure after the actual native award
// discards shot/medical/kit costs, RNG, reward stock, heads and pending proofs.
{
  const world = fixture(); prepare(world);
  const lot = owner(world).conditions.get('pistol')[0]; lot.c = 1; lot.record.condition = 1;
  const before = wire(world), oldBook = world.book, oldBookWire = JSON.stringify(world.book);
  const originalAward = reward.awardActivity;
  try {
    reward.awardActivity = (...args) => { originalAward(...args); throw new Error('injected-after-native-award'); };
    assert.throws(() => core.hunt(world, owner(world)), /injected-after-native-award/);
  } finally { reward.awardActivity = originalAward; }
  assert.deepEqual(wire(world), before); assert.equal(world.book, oldBook); assert.equal(JSON.stringify(oldBook), oldBookWire);
  const ammo = owner(world).inventory.get('ammo9'), kits = owner(world).inventory.get('repairKit');
  const result = kill(world); assert(result.ok);
  assert(owner(world).inventory.get('ammo9') < ammo); assert(owner(world).inventory.get('repairKit') < kits);
  assert.equal(oldBook.metrics.issued, before.book.metrics.issued, 'Accepted COW must not mutate old book');
  const accepted = wire(world); assert(core.hunt(world, owner(world), { eventId: result.eventId }).replay);
  assert.deepEqual(wire(world), accepted); scenarios++;
}

// Gross issue and gross purchase are independent accepted frames. Actual
// native auction inputs + exact native production fee carry into later use.
{
  const world = fixture(), hunter = owner(world), maker = world.agents.get('maker');
  assert(core.transaction(world, draft => {
    core.credit(draft, owner(draft), 100, 'fixture-issue'); return core.buySupply(draft, owner(draft), 'ammo9', 3);
  }).ok);
  let goods = Object.values(basis(world).goods).find(row => row.id === 'ammo9');
  assert.equal(goods.qty, 3); assert(goods.lots[0].cashBasisMicros > 0);
  assert(core.consumeItems(world, hunter, [{ id: 'ammo9', qty: 3 }]).ok);
  for (const id of ['ore', 'wood']) {
    assert(core.list(world, maker, id, 10, 5).ok);
    assert(core.buyAuction(world, hunter, id, 10).ok);
  }
  const sellerCash = maker.wallet, claimed = core.claim(world, maker);
  assert(claimed.ok && claimed.silver > 0); assert.equal(maker.wallet - sellerCash, claimed.silver);
  const claimedCash = maker.wallet; assert.equal(core.claim(world, maker).silver, 0); assert.equal(maker.wallet, claimedCash);
  const crafted = core.craft(world, hunter, 'ammo9'); assert(crafted.ok, crafted.reason);
  goods = Object.values(basis(world).goods).find(row => row.id === 'ammo9');
  const recipe = core.recipes.get('ammo9'), returns = new Map(crafted.returned);
  const inputPaid = Object.entries(recipe.inputs).reduce((total, [id, n]) => total + (n - (returns.get(id) || 0)) * 5, 0);
  assert.equal(goods.lots.at(-1).cashBasisMicros, (inputPaid + crafted.fee) * MICRO);
  assert(core.consumeItems(world, hunter, [{ id: 'ammo9', qty: crafted.qty }]).ok);
  assert(basis(world).pending.knownQty >= 3 + crafted.qty);
  assert(core.transferItems(world, maker, hunter, [{ id: 'ore', qty: 1 }]).ok);
  assert(core.transferCash(world, maker, hunter, 10).ok);
  assert.equal(budget.audit(world).audit.gap, 0); core.conservation(world); scenarios++;
}

// Actual eligible natural goods sale has native issued/transferred heads.
// Only that sale's cash, spent on and then consuming paid supply, earns a
// private scoped credit; opening items sold through the same book earn none.
{
  const world = fixture({ agent: { premium: false } }), hunter = owner(world);
  assert(core.buySupply(world, hunter, 'ammo9', 44).ok); assert(core.buySupply(world, hunter, 'medkit', 2).ok);
  for (let i = 0; i <= 10; i++) kill(world, core.START + i * 6 * MINUTE);
  assert.equal(hunter.inventory.get('ammo9') || 0, 0);
  reward.noteDemand(world.book, world.config, 'trophy_dustling', 10, world.now);
  const issued = world.book.metrics.procurementIssued, transferred = world.book.metrics.procurementTransferred;
  const wallet = hunter.wallet, sold = core.sellToBook(world, hunter, 'trophy_dustling', 10); assert(sold.ok, sold.reason);
  assert.equal(hunter.wallet - wallet, sold.paid);
  assert.equal(world.book.metrics.procurementIssued - issued + world.book.metrics.procurementTransferred - transferred, sold.paid);
  assert(core.buySupply(world, hunter, 'ammo9', 4).ok);
  const result = kill(world); assert.equal(result.budgetPolicy.incomeAttributionUsed, true);
  assert(result.budgetPolicy.verifiedIncomeCredit > 0 && result.budgetPolicy.verifiedIncomeCredit <= sold.paid);
  assert.equal(result.budgetPolicy.cashCostBasis.knownQty, 4);
  assert.equal(result.budgetPolicy.cashCostBasis.unknownQty, 0);
  assert.equal(budget.audit(world).audit.gap, 0);
  const unknown = fixture({ agent: { premium: false,
    inventory: [{ id: 'pistol', qty: 1 }, { id: 'trophy_dustling', qty: 2 }] } }), other = owner(unknown);
  reward.noteDemand(unknown.book, unknown.config, 'trophy_dustling', 2, unknown.now);
  assert(core.sellToBook(unknown, other, 'trophy_dustling', 2).ok);
  assert(core.buySupply(unknown, other, 'ammo9', 4).ok);
  assert(core.consumeItems(unknown, other, [{ id: 'ammo9', qty: 4 }]).ok);
  const tracked = Object.values(unknown.book.budgetTelemetry.incomeAttribution.owners).find(rows => rows.hunter).hunter;
  assert.deepEqual(tracked.resourceCredit, {}, 'Opening commodity sale must not become certified earned PvE income');
  assert.equal(budget.audit(unknown).audit.gap, 0); scenarios++;
}

// Gathering derives wear only from the actual accepted tool condition change.
// Native repair settles its actual price; construction cash remains other.
{
  const world = fixture({ agent: { profile: { repairNorm: .8, scienceNorm: .65,
    talentRanks: { repairman: 2 }, residentBonuses: { repairCostPct: -.15 } } } }), hunter = owner(world);
  const before = hunter.conditions.get('pickaxe')[0].c;
  const result = core.gather(world, hunter, 'ore'); assert(result.ok, result.reason);
  const lot = hunter.conditions.get('pickaxe')[0];
  assert(lot.c < before); const telemetry = actorTelemetry(world);
  assert(telemetry.pending.wearLiabilityMicros > 0);
  assert.equal(telemetry.pending.wearLiabilityMicros, core.runtime.repairPrice('pickaxe', lot.c, hunter.profile) * MICRO);
  const cash = hunter.wallet, repair = core.repair(world, hunter, 'pickaxe'); assert(repair.ok);
  assert.equal(cash - hunter.wallet, repair.cost); assert.equal(hunter.conditions.get('pickaxe')[0].c, 100);
  const settled = actorTelemetry(world); assert.equal(settled.pending.wearLiabilityMicros, 0);
  assert.equal(settled.pending.cashServiceCost, repair.cost);
  core.burn(world, hunter, 100, 'explicit-other-cash');
  assert.equal(actorTelemetry(world).pending.cashServiceCost, repair.cost);
  core.conservation(world); scenarios++;
}

// Unknown gifted supply keeps an honest authored fallback; additional activity
// paths are explicitly outside this named core-operation certification.
{
  const world = fixture(); warm(world);
  assert(core.grantItems(world, owner(world), [{ id: 'ammo9', qty: 3 }], { source: 'opening' }).ok);
  const result = kill(world, world.now + 6 * MINUTE);
  assert.equal(result.budgetPolicy.status, 'authored-fallback');
  assert(result.budgetPolicy.cashCostBasis.unknownQty > 0);
  const unconfirmed = fixture({ world: { activities: true } }); prepare(unconfirmed);
  assert.equal(budget.coverage(unconfirmed).complete, false);
  assert(budget.coverage(unconfirmed).unresolved.includes('additional-activity-cost-adapters-unconfirmed'));
  scenarios++;
}

// Activity entry itself disables unsupported cost certification, including a
// dynamically invoked real quest without options.activities. The immutable
// changed manifest remains verifiable across JSON and cannot be silently reset.
{
  const world = fixture(), activities = require('./reward-world-activities');
  const before = world.budget.manifest, hash = world.budget.manifestHash;
  assert.equal(budget.coverage(world).complete, true); assert.equal(world.options.activities, undefined);
  const result = activities.applyHour(world, core, { worldActivities: { events: [{ id: 'undeclared-quest', hour: 0,
    agentId: 'hunter', kind: 'quest', questId: 'side_quiet_squeak' }] } });
  assert.equal(result.applied, 1); assert.equal(result.rejected, 0);
  assert.equal(budget.coverage(world).complete, false);
  assert.notEqual(world.budget.manifestHash, hash); assert.deepEqual(before.unresolved, []);
  const saved = wire(world), restored = core.restore(saved);
  assert.equal(budget.coverage(restored).complete, false);
  assert(budget.coverage(restored).unresolved.includes('additional-activity-cost-adapters-unconfirmed'));
  assert.equal(restored.budget.manifestHash, world.budget.manifestHash);
  const unchanged = restored.budget;
  budget.invalidateScope(restored, 'additional-activity-cost-adapters-unconfirmed'); assert.equal(restored.budget, unchanged);
  assert.equal(budget.audit(restored).audit.gap, 0); scenarios++;
}

// Native domain acceptance and evidence publication share one synchronous
// envelope. A publication failure AFTER native telemetry acceptance restores
// assets, RNG, touched resource metadata, auction custody and all proof heads.
for (const kind of ['supply-purchase', 'auction-purchase', 'sale', 'gather', 'repair', 'craft', 'use', 'grant', 'cash', 'transfer']) {
  const world = fixture(), hunter = owner(world), maker = world.agents.get('maker'); prepare(world);
  if (kind === 'sale') {
    reward.noteDemand(world.book, world.config, 'ammo9', 3, world.now);
    reward.maintenanceProcurement(world.book, world.config, id => core.items.get(id).basePrice, world.now);
  }
  if (kind === 'auction-purchase') assert(core.list(world, maker, 'ore', 1, 5).ok);
  if (kind === 'repair') assert(core.gather(world, hunter, 'ore').ok);
  if (kind === 'craft') for (const id of ['ore', 'wood']) assert(core.transferItems(world, maker, hunter, [{ id, qty: 2 }]).ok);
  const native = {
    'supply-purchase': () => core.buySupply(world, hunter, 'ammo9', 1),
    'auction-purchase': () => core.buyAuction(world, hunter, 'ore', 1),
    sale: () => core.sellToBook(world, hunter, 'ammo9', 1),
    gather: () => core.gather(world, hunter, 'ore'), repair: () => core.repair(world, hunter, 'pickaxe'),
    craft: () => core.craft(world, hunter, 'ammo9'), use: () => core.consumeItems(world, hunter, [{ id: 'ammo9', qty: 1 }]),
    grant: () => core.grantItems(world, hunter, [{ id: 'ore', qty: 1 }], { source: 'opening' }),
    cash: () => core.burn(world, hunter, 1, 'actual-other-payment'),
    transfer: () => core.transferItems(world, maker, hunter, [{ id: 'ore', qty: 1 }])
  }[kind];
  const before = wire(world), oldBook = world.book, oldBookWire = JSON.stringify(oldBook), originalCommit = budget.commitOperation;
  let commits = 0;
  try {
    budget.commitOperation = (...args) => {
      const result = originalCommit(...args); commits++;
      if (kind !== 'transfer' || commits === 2) throw new Error('injected-after-proof-publication');
      return result;
    };
    assert.throws(native, /injected-after-proof-publication/, kind);
  } finally { budget.commitOperation = originalCommit; }
  assert.deepEqual(wire(world), before, kind + ' split domain from its cost proof');
  assert.equal(owner(world), hunter); assert.equal(world.agents.get('maker'), maker);
  assert.equal(world.book, oldBook); assert.equal(JSON.stringify(oldBook), oldBookWire);
  assert.equal(typeof world.book._moneyBudgetPolicy, 'function');
  assert(native().ok, kind + ' retry failed'); assert.equal(JSON.stringify(oldBook), oldBookWire, kind + ' accepted mutation changed prior book');
  core.conservation(world); assert.equal(budget.audit(world).audit.gap, 0);
  scenarios++;
}
{
  const world = fixture(); world.options.sourceMode = 'authored';
  world.phaseState = { hour: world.hour, from: world.now, through: world.now + core.HOUR,
    activeIds: ['hunter'], reservedIds: [], queue: [], order: 0 };
  const before = wire(world), originalOwner = owner(world);
  assert.throws(() => operations.run(world, originalOwner, 'gather', () => {
    const result = core.gather(world, originalOwner, 'ore'); assert(result.pending);
    throw new Error('injected-after-pending-admission');
  }, { resourceId: 'ore' }), /injected-after-pending-admission/);
  assert.deepEqual(wire(world), before, 'Rolled-back admission must not leave orphan pending state');
  assert.equal(owner(world), originalOwner);
  assert(core.gather(world, originalOwner, 'ore').pending);
  assert.equal(Object.keys(world.pendingActions).length, 1); scenarios++;
}
{
  const world = fixture(); prepare(world);
  const before = wire(world), actor = owner(world), oldBook = world.book, original = reward.commitTransaction;
  try {
    reward.commitTransaction = (...args) => { original(...args); throw new Error('injected-native-finalization'); };
    assert.throws(() => core.buySupply(world, actor, 'ammo9', 1), /injected-native-finalization/);
  } finally { reward.commitTransaction = original; }
  assert.deepEqual(wire(world), before); assert.equal(owner(world), actor); assert.equal(world.book, oldBook);
  assert(core.buySupply(world, actor, 'ammo9', 1).ok); scenarios++;
}
console.log(`PASS native world budget integration: ${scenarios} behavioral scenarios`);
