'use strict';

// Independent bounded acceptance of the modeled-world adapters. No authored
// or production writes, no cohorts and no previously passing suite reruns.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const crypto = require('node:crypto');
const core = require('./reward-world-model');
const activities = require('./reward-world-activities');
const runner = require('./analyze-reward-world');
const scenarios = require('./reward-world-scenarios');
const observation = require('./reward-world-observation');
const root = path.resolve(__dirname, '..');
const snap = world => JSON.stringify(core.snapshot(world));
function fixture(agents, options = {}) {
  const world = core.createWorld({ seedProfile: 'none', nodesPerFamilyTier: 1, actionBudgetSeconds: 60,
    agents: agents.map(row => ({ role: 'hunter', tier: 1, inventory: [], wallet: 1000, premium: false, ...row })), ...options });
  for (const agent of world.agents.values()) agent.timeRemainingMs = 60000;
  return world;
}
function economicSnapshot(world) {
  const saved = core.snapshot(world);
  // Attempt/replay diagnostics are deliberately append-only, not extra goods.
  if (saved.activities) {
    delete saved.activities.outcomes;
    for (const id of Object.keys(saved.activities.receipts || {})) if (id.startsWith('event:')) delete saved.activities.receipts[id];
  }
  return JSON.stringify(saved);
}

// Production auction policy requires a whole condition before listing. A failed
// request cannot charge fees, remove the selected instance or create an order.
{
  const world = fixture([{ id: 'seller' }, { id: 'buyer' }]);
  const record = { id: 'ui_acceptance_whole', itemRuntimeId: 'ui_acceptance_whole', baseId: 'pistol',
    condition: 73, loaded: 1, weaponMods: { preserved: { value: 'exact' } }, createdAt: 123 };
  core.grantItems(world, 'seller', [{ id: 'pistol', qty: 1 }], { source: 'opening', drawn: {
    itemRuntimeRecords: { pistol: [record] } } });
  const before = snap(world);
  assert.equal(core.list(world, 'seller', 'pistol', 1, 100).reason, 'repair-required');
  assert.equal(snap(world), before, 'failed worn listing changed economic state');
  const repair = core.repair(world, 'seller', 'pistol'); assert.ok(repair.ok && repair.cost > 0);
  const repaired = { ...record, condition: 100 };
  const listed = core.list(world, 'seller', 'pistol', 1, 100); assert.ok(listed.ok);
  assert.equal(core.buyAuction(world, 'buyer', 'pistol', 1).qty, 1);
  assert.deepEqual(world.agents.get('buyer').conditions.get('pistol')[0].record, repaired);
  const owned = snap(world), liveOwner = world.agents.get('seller');
  const cloneAttempt = core.transaction(world, draft => core.grantItems(draft, 'seller', [{ id: 'pistol', qty: 1 }],
    { source: 'opening', drawn: { itemRuntimeRecords: { pistol: [repaired] } } }));
  assert.equal(cloneAttempt.ok, false); assert.match(cloneAttempt.error, /Duplicate runtime instance/);
  assert.equal(snap(world), owned); assert.equal(world.agents.get('seller'), liveOwner);
  const audit = core.conservation(world);
  assert.equal(audit.cash.burned, repair.cost + world.auction.metrics.burned);
  assert.equal(audit.runtimeInstances.duplicates, 0); assert.equal(audit.runtimeInstances.uniqueHeldIds, 1);
  assert.equal(audit.runtimeInstances.embeddedAmmoQuantityCovered, false);
  assert.equal(snap(core.restart(world)), snap(world));
}

// Check actual failure boundaries and explicit transaction rollback. Preparing
// materials by a successful gather/purchase is not treated as a failed craft.
{
  const world = fixture([{ id: 'poor', wallet: 0, role: 'producer', inventory: [{ id: 'ore', qty: 4 }, { id: 'wood', qty: 4 }] },
    { id: 'rich', wallet: 5000 }]);
  for (const invoke of [
    () => core.craft(world, 'poor', 'ammo9'),
    () => core.burn(world, 'poor', 1, 'service'),
    () => core.transferCash(world, 'poor', 'rich', 1),
    () => core.transferItems(world, 'poor', 'rich', [{ id: 'ore', qty: 5 }])
  ]) {
    const before = snap(world); assert.equal(invoke().ok, false); assert.equal(snap(world), before);
  }
  const beforeFault = snap(world);
  const rejected = core.transaction(world, draft => {
    assert.ok(core.burn(draft, 'rich', 10, 'injected-service').ok);
    assert.ok(core.grantItems(draft, 'rich', [{ id: 'ore', qty: 1 }], { source: 'world' }).ok);
    throw new Error('acceptance fault after money and goods');
  });
  assert.equal(rejected.ok, false); assert.equal(snap(world), beforeFault);
  assert.equal(core.conservation(world).cash.difference, 0);
}

// Supplemental native rewards must not appear again in external emission.
// Same quest under another request ID, JSON restart and a paid-service refusal
// preserve all ownership. Reserved hours do not also run the normal agent loop.
{
  const world = fixture([{ id: 'premium', premium: true, wallet: 0 }, { id: 'rich', wallet: 5000 }]);
  core.step(world, { activeIds: ['premium'], reservedIds: ['premium'] });
  activities.applyHour(world, core, { worldActivities: { events: [], hourIndex: 0 } });
  const request = { id: 'native-quest', hour: 0, agentId: 'premium', kind: 'quest', questId: 'campaign_prologue_twelfth' };
  const granted = activities.applyHour(world, core, { worldActivities: { events: [request], hourIndex: 0 } });
  assert.equal(granted.applied, 1); assert.equal(granted.rejected, 0);
  assert.equal(world.cash.externalIssued, 0); assert.equal(world.book.metrics.issued > 0, true);
  assert.equal(world.agents.get('premium').huntHead, 0); assert.equal(world.agents.get('premium').workedMs, 0);
  assert.equal(world.agents.get('premium').activeMs, 60000);
  const first = economicSnapshot(world), issued = world.book.metrics.issued;
  const repeat = activities.applyHour(world, core, { worldActivities: { events: [{ ...request, id: 'same-quest-new-request' }], hourIndex: 0 } });
  assert.equal(repeat.events[0].replay, true); assert.equal(economicSnapshot(world), first);
  const restored = core.restart(world);
  restored.agents.get('premium').premium = false;
  const saved = economicSnapshot(restored);
  assert.equal(activities.applyHour(restored, core, { worldActivities: { events: [request], hourIndex: 0 } }).events[0].replay, true);
  assert.equal(economicSnapshot(restored), saved); assert.equal(restored.book.metrics.issued, issued);
  // Insufficient-personal-cash is checked with a distinct empty owner; rich
  // offline custody cannot pay for that owner's declared observed injury.
  const poor = fixture([{ id: 'poor', wallet: 0 }, { id: 'rich', wallet: 5000 }]);
  core.step(poor, { activeIds: ['poor'], reservedIds: ['poor'] });
  activities.applyHour(poor, core, { worldActivities: { events: [], hourIndex: 0 } });
  const before = economicSnapshot(poor);
  const rejected = activities.applyHour(poor, core, { worldActivities: { hourIndex: 0, events: [
    { id: 'medic-poor', hour: 0, agentId: 'poor', kind: 'medic', action: 'heal', observedState: { hp: 1, maxHp: 100, injuries: [] } }
  ] } });
  assert.equal(rejected.rejected, 1); assert.equal(rejected.events[0].reason, 'unaffordable');
  assert.equal(economicSnapshot(poor), before);
  const report = observation.observe(restored), cash = core.conservation(restored).cash;
  assert.equal(report.money.issued, cash.issued); assert.equal(report.money.burned, cash.burned);
  assert.equal(report.money.difference, 0); assert.equal(core.conservation(restored).items.difference, 0);
}

// Independent role/tier/premium permutations and activity sampling. The sample
// is explicit and finite; it is not extrapolated to full-server completion rates.
{
  const options = { population: 100, seed: 17, producerShare: .3, hybridShare: .1, premiumShare: .37,
    seedProfile: 'none', actionBudgetSeconds: 0 };
  const world = core.createWorld(options), agents = [...world.agents.values()];
  assert.equal(agents.filter(a => a.role === 'producer').length, 30);
  assert.equal(agents.filter(a => a.role === 'hybrid').length, 10); assert.equal(agents.filter(a => a.premium).length, 37);
  for (const role of ['producer', 'hybrid', 'hunter']) {
    const group = agents.filter(a => a.role === role);
    let edge = 0;
    for (let tier = 1; tier <= 5; tier++) {
      const lower = edge; edge += world.options.tierDistribution[tier - 1];
      const expected = group.filter((_a, index) => (index + .5) / group.length >= lower && (index + .5) / group.length < edge).length;
      assert.equal(group.filter(a => a.tier === tier).length, expected, `${role}/T${tier} lost its configured representation`);
    }
  }
  const alternate = core.createWorld({ ...options, producerShare: .8, hybridShare: 0 });
  assert.deepEqual([...alternate.agents.values()].filter(a => a.premium).map(a => a.id), agents.filter(a => a.premium).map(a => a.id));
  const scenario = { id: 'acceptance-sampling', seed: 17, hours: 2, activities: true, activityParticipants: 12 };
  const selected = w => scenarios.schedule(w, scenario).filter(event => event.kind === 'quest').map(event => event.agentId).sort();
  assert.equal(selected(world).length, 12); assert.deepEqual(selected(alternate), selected(world));
}

// A three-hour actual runner scenario reaches native quest/cache/rights actions
// without normal hunting in their reserved slots. No final report is written.
{
  const result = runner.runScenario({ id: 'acceptance-runner', population: 2, seed: 17, hours: 3,
    profile: 'young', seedProfile: 'none', producerShare: 0, hybridShare: 1, premiumShare: .5,
    actionBudgetSeconds: 60, activities: true, activityParticipants: 2 }, { returnWorld: true });
  assert.equal(result.conservation.cash.difference, 0); assert.equal(result.conservation.items.difference, 0);
  assert.equal(result.completeGameCoverage, false); assert.equal(result.equilibriumProven, false);
  assert.equal(result.networkClients, 0); assert.deepEqual(result.modelCoverage, result.world.coverage);
  assert.equal(result.modelCoverage.liveBudgetController, false);
  for (const agent of result.world.agents.values()) { assert.equal(agent.huntHead, 0); assert.equal(agent.activeMs, 180000); }
  const hashes = runner.sourceHashes();
  for (const file of ['data/kromka/public-events.json', 'data/loot-tables.json'])
    assert.equal(hashes[file], crypto.createHash('sha256').update(fs.readFileSync(path.join(root, file))).digest('hex'),
      `Consumed authored input missing from final source freeze: ${file}`);
  assert.equal(result.observation.current.money.difference, 0);
}
console.log('World V3 independent acceptance OK: repair before auction, exact unique instances, failed operation/fault atomicity, native-only issuance and repeat/restart, reserved clock, independent demographics, actual small runner and consumed-input hashes. Scope remains authored asks/declared achievements; no live controller, death/progression or full game equilibrium proof.');
