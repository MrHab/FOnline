#!/usr/bin/env node
'use strict';
const assert = require('node:assert/strict');
const libraries = process.argv.includes('--candidate') ? require('../.tmp/native-clock-integration/load-candidate')
  : { core: require('./reward-world-model'), reward: require('../src/server/reward-market'), budget: require('./reward-world-budget') };
const { core, reward, budget } = libraries;
const observation = require('../src/server/economy-observation');
const wire = world => JSON.parse(JSON.stringify(core.snapshot(world)));
let cases = 0;
if (libraries.baseline) {
  const exercise = api => {
    const world = api.createWorld({ budgetMode: 'native', sourceMode: 'legacy-v3', strategyMode: 'maintained',
      seedProfile: 'none', nodesPerFamilyTier: 0, maxActionsPerHour: 2,
      agents: [{ id: 'h', tier: 1, role: 'hunter', species: 'dustling', mode: 'peaceful', premium: false,
        wallet: 10000, inventory: [{ id: 'pistol', qty: 1 }] }] });
    world.options.sourceMode = 'authored';
    reward.bootstrap(world.book, world.config, [{ id: 'ammo9', qty: 20 }, { id: 'medkit', qty: 5 }], 'supply', world.now);
    assert(api.buySupply(world, 'h', 'ammo9', 20).ok); assert(api.buySupply(world, 'h', 'medkit', 5).ok);
    for (let hour = 0; hour < 3; hour++) api.step(world, { activeIds: hour < 2 ? ['h'] : [] });
    const snapshot = JSON.parse(JSON.stringify(api.snapshot(world)));
    delete snapshot.options.clockMode; delete snapshot.options.referenceMode; return snapshot;
  };
  assert.deepEqual(exercise(core), exercise(libraries.baseline), 'Default clock/reference flags changed old economics'); cases++;
}
function fixture({ clock = 'native', reference = 'authored', agents, stock = true } = {}) {
  const world = core.createWorld({ budgetMode: clock === 'native' ? 'native' : 'authored', sourceMode: 'legacy-v3',
    strategyMode: 'maintained', seedProfile: 'none', nodesPerFamilyTier: 0, maxActionsPerHour: 2,
    agents: agents || [{ id: 'hunter', tier: 1, role: 'hunter', species: 'dustling', mode: 'peaceful', premium: false,
      wallet: 100000, inventory: [{ id: 'pistol', qty: 1 }] }] });
  // Explicit fixture opportunities; no terrain/source-census claim.
  world.options.sourceMode = 'authored'; world.options.clockMode = clock; world.options.referenceMode = reference;
  if (stock) reward.bootstrap(world.book, world.config, [{ id: 'ammo9', qty: 250 }, { id: 'medkit', qty: 30 },
    { id: 'repairKit', qty: 30 }], 'supply', world.now);
  core.clockAdapter.initialize(world); return world;
}
{
  const base = core.createWorld({ seedProfile: 'none', sourceMode: 'legacy-v3', population: 1 });
  assert.equal(base.options.clockMode, 'event-only'); assert.equal(base.options.referenceMode, 'authored'); assert.equal(base.clock, undefined);
  assert.throws(() => core.createWorld({ clockMode: 'native', budgetMode: 'native', sourceMode: 'legacy-v3' }), /chronological/);
  assert.throws(() => core.createWorld({ clockMode: 'native', budgetMode: 'authored', sourceMode: 'authored' }), /native exercised/); cases++;
}

// Planned persistence samples even an unchanged/empty market, without money
// flows, retrospective gap filling or background controller recommendations.
{
  const world = fixture({ stock: false, agents: [{ id: 'idle', tier: 1, wallet: 100, inventory: [] }] });
  const initial = core.conservation(world), control = JSON.stringify(world.book.budgetControl);
  for (let hour = 0; hour < 24; hour++) core.step(world, { activeIds: [] });
  assert.equal(world.clock.monetarySamples, 1440); assert.equal(world.clock.marketTicks, 1440);
  assert(world.clock.marketChanged < world.clock.marketTicks);
  assert.equal(world.budget.observation.sampledAt, world.now); assert.equal(world.budget.ledger.lastAudit.at, world.now);
  assert.equal(world.budget.ledger.lastAudit.gap, 0); assert.deepEqual(world.budget.ledger.totals, { issued: 0, burned: 0, transferred: 0 });
  assert.equal(JSON.stringify(world.book.budgetControl), control); assert.deepEqual(core.conservation(world), initial);
  const status = observation.publicState(world.budget.observation, world.budget.ledger,
    observation.normalizeConfig(world.config.monetaryObservation), world.now);
  assert.notEqual(status.status, 'observation-gap'); assert.notEqual(status.status, 'audit-stale');
  const before = wire(world); assert.deepEqual(wire(core.restore(before)), before);
  assert.equal(world.coverage.economicClock.backgroundPersistenceMs, 60000);
  assert.equal(world.coverage.economicClock.fullServerCoverage, false); cases++;
}

// The same queue orders clock and player completion, survives in-flight JSON,
// and preserves the real admission-only control history throughout16h offline.
{
  const world = fixture(), actor = world.agents.get('hunter'); actor.timeRemainingMs = core.HOUR;
  for (const [id, n] of [['ammo9', 150], ['medkit', 20], ['repairKit', 20]]) assert(core.buySupply(world, actor, id, n).ok);
  assert.equal(core.step(world, { activeIds: ['hunter'], maxEvents: 1 }).complete, false);
  assert(world.pendingActions.hunter); assert.equal(actor.huntHead, 0);
  core.step(world, { maxEvents: 1 });
  assert.equal(actor.huntHead, 0); assert.equal(world.clock.monetarySamples, 1); assert.equal(world.book.budgetControl, undefined);
  const inFlight = wire(world), restored = core.restore(inFlight); assert.deepEqual(wire(restored), inFlight);
  core.step(world); core.step(restored); assert.deepEqual(wire(restored), wire(world));
  for (let hour = 1; hour < 8; hour++) core.step(world, { activeIds: ['hunter'] });
  assert.equal(actor.huntHead, 16); const acceptedControl = structuredClone(world.book.budgetControl);
  for (let hour = 8; hour < 24; hour++) core.step(world, { activeIds: [] });
  assert.deepEqual(world.book.budgetControl, acceptedControl);
  assert.equal(world.clock.monetarySamples, 1440); assert.equal(world.budget.observation.sampledAt, world.now);
  const before = wire(world), restart = core.restore(before); assert.deepEqual(wire(restart), before);
  core.step(world, { activeIds: ['hunter'] }); core.step(restart, { activeIds: ['hunter'] }); assert.deepEqual(wire(restart), wire(world));
  assert.equal(core.conservation(world).cash.difference, 0); assert.equal(core.conservation(world).items.difference, 0); cases++;
}

// Reference-only mode consumes actual successful native fills. It neither
// schedules money audits nor changes the authored valuation callbacks.
{
  const agents = Array.from({ length: 8 }, (_, index) => ({ id: `trade_${index}`, tier: 1, premium: false,
    wallet: 10000, inventory: index < 4 ? [{ id: 'medkit', qty: 6 }] : [] }));
  const world = fixture({ clock: 'event-only', reference: 'native', agents });
  const base = core.items.get('medkit').basePrice;
  for (let i = 0; i < 4; i++) {
    assert(core.list(world, agents[i].id, 'medkit', 6, base * 2).ok);
    for (let fill = 0; fill < 3; fill++) assert(core.buyAuction(world, agents[i + 4].id, 'medkit', 2).ok);
  }
  assert.equal(world.auction.referenceTrades.medkit.length, 12);
  core.step(world, { activeIds: [], maxEvents: 1 });
  assert.equal(world.clock.referenceTicks, 1); assert.equal(world.clock.marketTicks, 0); assert.equal(world.clock.monetarySamples, 0);
  assert.equal(world.book.reference.medkit.value, base * 1.05);
  const actor = world.agents.get(agents[4].id), cash = actor.wallet;
  const expected = Math.max(Math.ceil(base * 1.05 * world.config.caravanSell[actor.mode]), reward.itemPrice(world.book, world.config, 'medkit') + 1);
  assert(core.buySupply(world, actor, 'medkit', 1).ok); assert.equal(cash - actor.wallet, expected); assert.equal(core.items.get('medkit').basePrice, base);
  const before = wire(world); assert.deepEqual(wire(core.restore(before)), before);
  world.agents.get('trade_4').accountId = world.agents.get('trade_0').accountId;
  assert(core.clockAdapter.tradesOf(world, 'medkit').some(row => row.buyer === row.seller));
  const original = world.auction.referenceTrades.medkit[0];
  world.auction.referenceTrades.medkit.push({ ...original, buyer: 'missing-owner', seller: 'system_bootstrap' });
  const mapped = core.clockAdapter.tradesOf(world, 'medkit').at(-1); assert.equal(mapped.buyer, ''); assert.equal(mapped.seller, 'system_bootstrap');
  core.conservation(world); cases++;
}

// Missed intervals fail closed. Restore never invents past samples. A failed
// background publication preserves its native book/sidecars and queued retry.
{
  const world = fixture({ stock: false }), before = wire(world), due = core.clockAdapter.nextAt(world);
  world.now = due + 1; assert.throws(() => core.clockAdapter.runDue(world), /exact chronological/);
  assert.throws(() => core.restore(wire(world)), /cannot backfill/);
  const normal = core.restore(before), originalAudit = budget.audit;
  const acceptedBook = normal.book, acceptedBookWire = JSON.stringify(acceptedBook);
  try {
    budget.audit = () => { throw new Error('injected-clock-sample'); };
    assert.throws(() => core.step(normal, { activeIds: [] }), /injected-clock-sample/);
  } finally { budget.audit = originalAudit; }
  assert.equal(normal.clock.monetarySamples, 0); assert(normal.phaseState.queue.some(row => row.economyClock));
  assert.equal(normal.book, acceptedBook); assert.equal(JSON.stringify(acceptedBook), acceptedBookWire);
  assert.deepEqual(normal.book.metrics, before.book.metrics); assert.equal(normal.budget.observation.sampledAt, before.budget.observation.sampledAt);
  const pending = wire(normal); assert.deepEqual(wire(core.restore(pending)), pending);
  core.step(normal); assert.equal(normal.clock.monetarySamples, 60); cases++;
}
console.log(`PASS native world clock candidate: ${cases} behavioral scenarios; backgroundPersistenceMs=60000 assumption, no backfill or background admissions`);
