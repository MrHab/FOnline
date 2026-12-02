'use strict';
// Isolated individual wallets and production modules. Core API bookkeeping is
// a fixture; native authored reward/plot/building/artifact/food behavior is real.
const assert = require('node:assert/strict');
const path = require('node:path');
const activities = require('./reward-world-activities');
const tiers = require('../src/server/kromka-tiers');
const market = require('../src/server/reward-market');
const { loadWorldEconomy } = require('../src/server/world-economy');
const baseData = require('../data/kromka/base-building.json');
const tierData = require('../data/kromka/building-tiers.json');
const catalogs = tiers.readTieredCatalogs(path.join(__dirname, '../data'));
const economy = loadWorldEconomy(path.join(__dirname, '../data/kromka/economy.json'));
const items = new Map(catalogs.itemCatalog.items.map(row => [row.id, row]));
const clone = value => structuredClone(value);
const total = map => [...map.values()].reduce((n, value) => n + value, 0);
function fixture() {
  const agents = new Map(['a', 'b'].map(id => [id, { id, wallet: 20000, inventory: new Map(), conditions: new Map(),
    tier: 3, premium: id === 'a', role: 'hunter', hp: 50, maxHp: 100, injuries: { brokenLeg: true } }]));
  const world = { agents, items, catalogs, recipes: new Map(catalogs.recipeCatalog.recipes.map(row => [row.output.id, row])),
    config: economy.blackMarket, book: market.attachCatalog(market.normalizeState({}, economy.blackMarket), catalogs.itemCatalog.items),
    hour: 0, now: 1792000000000, opening: 40000 };
  market.bootstrap(world.book, world.config, [{ id: 'medkit', qty: 100 }, { id: 'ammo9', qty: 100 }], 'activity-fixture');
  let eventSequence = 0;
  const api = {
    credit(w, a, amount) { assert(Number.isSafeInteger(amount) && amount >= 0); a.wallet += amount; return { ok: true }; },
    debit(w, a, amount) { if (a.wallet < amount) return { ok: false }; a.wallet -= amount; return { ok: true }; },
    burn(w, a, amount, source) { assert.equal(source.from, 'world-activities'); return api.debit(w, a, amount); },
    consumeItems(w, a, rows) {
      if (rows.some(row => (a.inventory.get(row.id) || 0) < row.qty)) return { ok: false };
      for (const row of rows) a.inventory.set(row.id, (a.inventory.get(row.id) || 0) - row.qty);
      market.recordItemFlow(w.book, w.config, { consumed: rows }, w.now); return { ok: true };
    },
    grantItems(w, a, rows, options) {
      assert.equal(options.source, null, 'A native draw was counted as a second source');
      if (a.blockDelivery) return { ok: false };
      for (const row of rows) {
        assert(w.items.has(row.id)); a.inventory.set(row.id, (a.inventory.get(row.id) || 0) + row.qty);
        const lots = a.conditions.get(row.id) || [];
        lots.push({ qty: row.qty, c: options.drawn?.itemConditions?.[row.id]?.[0] ?? 100,
          records: clone(options.drawn?.itemRuntimeRecords?.[row.id] || []) }); a.conditions.set(row.id, lots);
      }
      return { ok: true, items: clone(rows), accepted: clone(rows) };
    },
    transaction(w, mutate) {
      const draft = clone(w); market.attachCatalog(draft.book, draft.catalogs.itemCatalog.items);
      const result = mutate(draft); if (result?.ok === false) return result;
      audit(draft); Object.assign(w, draft); return result;
    }
  };
  function seed(a, values) {
    const rows = Object.entries(values).map(([id, qty]) => ({ id, qty }));
    for (const row of rows) a.inventory.set(row.id, (a.inventory.get(row.id) || 0) + row.qty);
    market.recordItemFlow(world.book, world.config, { opening: rows }, world.now);
  }
  function run(events, extra = {}) {
    const result = activities.applyHour(world, api, { worldActivities: { events: events.map((event, index) =>
      ({ id: `fixture_${++eventSequence}`, hour: world.hour, agentId: 'a', ...event })), ...extra } });
    audit(world); return result;
  }
  return { world, api, seed, run, a: () => world.agents.get('a'), b: () => world.agents.get('b') };
}
function audit(w) {
  const native = w.book.metrics, extra = w.activities?.monetary || { issued: 0, burned: 0, custody: 0 };
  assert.equal(total(new Map([...w.agents].map(([id, row]) => [id, row.wallet]))) + extra.custody,
    w.opening + native.issued + native.procurementIssued - native.burned + extra.issued - extra.burned, 'Actual individual cash did not conserve');
  for (const [id, row] of Object.entries(w.book.itemFlows.byItem)) {
    const held = [...w.agents.values()].reduce((n, a) => n + (a.inventory.get(id) || 0), 0)
      + market.stockCount(w.book, id) + (w.activities?.itemCustody?.[id] || 0);
    assert.equal(held, row.opening + row.world + row.crafted + row.recycled - row.consumed - row.destroyed - row.systemConsumed, id);
  }
}

{
  const f = fixture(), events = [{ id: 'quest-once', kind: 'quest', questId: 'campaign_prologue_twelfth' },
    { id: 'cache-once', kind: 'cache', locationId: 'wasteland', defId: 'wasteland_cache_3', tier: 1 }];
  const result = f.run(events); assert.equal(result.applied, 2); assert.equal(result.rejected, 0);
  assert(f.a().wallet > 20000); assert.equal(f.b().wallet, 20000);
  assert.equal(f.a().inventory.get('weaponParts'), 6); assert.equal(f.a().inventory.get('electronics'), 6);
  const settled = clone(f.world.book.metrics), wallet = f.a().wallet;
  assert(f.run(events).events.every(row => row.replay)); assert.deepEqual(f.world.book.metrics, settled); assert.equal(f.a().wallet, wallet);
  const saved = JSON.parse(JSON.stringify(activities.snapshot(f.world))); activities.restart(f.world, saved);
  f.a().premium = false; assert(f.run(events).events.every(row => row.replay)); assert.equal(f.a().wallet, wallet);
  // A second event ID cannot reopen the same personal cache.
  assert(f.run([{ ...events[1], id: 'new-attempt-id' }]).events[0].replay);
}
{
  const f = fixture(); f.a().blockDelivery = true;
  assert.equal(f.run([{ kind: 'cache', locationId: 'wasteland', defId: 'wasteland_cache_3', tier: 1 }]).applied, 1);
  assert.equal(f.a().inventory.get('weaponParts'), undefined); assert.equal(f.world.activities.itemCustody.weaponParts, 6);
  f.a().blockDelivery = false;
  assert.equal(f.run([{ kind: 'claimPending' }]).applied, 1); assert.equal(f.a().inventory.get('weaponParts'), 6);
  assert.equal(f.world.activities.itemCustody.weaponParts, undefined);
}
{
  const f = fixture(), participants = [{ agentId: 'a', contribution: 1 }, { agentId: 'b', contribution: 1 }];
  const completed = f.run([{ id: 'event-completion', kind: 'publicEvent', templateId: 'raider_base', participants }]);
  assert.equal(completed.applied, 1, JSON.stringify(completed.events));
  const pending = clone(f.world.book.metrics); f.a().premium = false; f.b().premium = true;
  assert(f.run([{ id: 'event-completion', kind: 'publicEvent', templateId: 'raider_base', participants }]).events[0].replay);
  assert.deepEqual(f.world.book.metrics, pending);
  assert.equal(f.run([{ kind: 'completionClaim', completionId: 'event-completion', agentId: 'b' }]).applied, 1);
  assert.equal(f.b().inventory.get('weaponParts'), 3, 'Premium opener amplified the original common chest');
  assert.equal(f.run([{ kind: 'completionClaim', completionId: 'event-completion' }]).rejected, 1);
}
{
  const f = fixture();
  assert.equal(f.run([{ kind: 'medic', action: 'heal' }, { kind: 'medic', action: 'cure' }]).applied, 2);
  assert.equal(f.a().wallet, 19910); assert.equal(f.world.activities.monetary.burned, 90);
  const before = clone(f.world);
  assert.equal(f.run([{ kind: 'medic', action: 'heal', observedState: { hp: 99, maxHp: 100 } }]).events[0].cost, 5);
  f.a().wallet = 0; f.world.opening -= 19905;
  const noMoney = f.a().wallet;
  assert.equal(f.run([{ kind: 'medic', action: 'heal', observedState: { hp: 1, maxHp: 100 } }]).rejected, 1);
  assert.equal(f.a().wallet, noMoney); assert.equal(f.world.activities.monetary.burned, before.activities.monetary.burned + 5);
}
{
  const f = fixture(); f.seed(f.a(), { chemicals: 100, electronics: 100, stabilizerCatalyst: 100 });
  const find = f.run([{ kind: 'artifactFind', typeId: 'spring', tier: 3, spawnId: 'actual-find' }]);
  assert.equal(find.applied, 1); assert(find.events[0].recordIds.includes('actual-find'));
  const cost = require('../src/server/artifact-instances').stabilizationCost(f.world.activities.artifacts.a['actual-find'], require('../data/artifacts.json'));
  assert.equal(f.run([{ kind: 'artifactStabilize', recordId: 'actual-find' }]).applied, 1);
  assert.equal(f.a().wallet, 20000 - cost.silver); assert(f.world.activities.artifacts.a['actual-find'].stabilized);
  assert.equal(f.run([{ kind: 'artifactFind', typeId: 'spring', tier: 3, spawnId: 'actual-find', agentId: 'b' }]).events[0].replay, true);
  assert.equal(f.b().inventory.get('artifactSpring'), undefined);
}
{
  const f = fixture();
  f.seed(f.a(), { metalBar: 500, wood: 300, electronics: 100, chemicals: 50, metalBarT2: 30, plankT2: 30 });
  assert.equal(f.run([{ kind: 'baseRights', outcomeId: 'official', questCompleted: true },
    { kind: 'baseUpgrade', expectedFromTier: 1 }, { kind: 'personalBuild', typeId: 'repair_bench', x: 0, z: 0 }]).applied, 3);
  const object = f.world.activities.bases.a.objects[0];
  assert.equal(f.run([{ kind: 'personalUpgrade', objectId: object.id, expectedFromTier: 1 }]).applied, 1);
  const accepted = clone(f.world.activities.bases.a), wallet = f.a().wallet;
  assert.equal(f.run([{ kind: 'personalUpgrade', objectId: object.id, expectedFromTier: 1 }]).rejected, 1);
  assert.deepEqual(f.world.activities.bases.a, accepted); assert.equal(f.a().wallet, wallet);
  const missing = f.run([{ kind: 'baseUpgrade', expectedFromTier: 2, agentId: 'b' }]);
  assert.equal(missing.rejected, 1); assert.equal(f.b().wallet, 20000);
}
{
  const f = fixture(); f.seed(f.a(), { metalBar: 100, weaponParts: 20, metalBarT2: 30, plankT2: 30, electronics: 10 });
  const bid = f.run([{ kind: 'plotBid', locationId: 'scrapTown', objectId: 'plot_0', amount: 100 }]);
  assert.equal(bid.applied, 1); const plotId = bid.events[0].plotId;
  assert.equal(f.world.activities.monetary.custody, 100); assert.equal(f.world.activities.monetary.burned, 0);
  // A higher bidder receives no free money; the original escrow is returned.
  assert.equal(f.run([{ kind: 'plotBid', locationId: 'scrapTown', objectId: 'plot_0', amount: 105, agentId: 'b' }]).applied, 1);
  assert.equal(f.a().wallet, 20000); assert.equal(f.world.activities.monetary.custody, 105);
  f.world.now += 25 * 3600000; f.world.hour = 25; f.run([]);
  assert.equal(f.world.activities.monetary.burned, 105); assert.equal(f.world.activities.monetary.custody, 0);
  assert.equal(f.run([{ kind: 'plotBuild', plotId, station: 'weapon_bench', agentId: 'a' }]).rejected, 1);
  f.seed(f.b(), { metalBar: 100, weaponParts: 20, metalBarT2: 30, plankT2: 30, electronics: 10 });
  assert.equal(f.run([{ kind: 'plotBuild', plotId, station: 'weapon_bench', agentId: 'b' }]).applied, 1);
  assert.equal(f.run([{ kind: 'plotUpgrade', plotId, expectedFromTier: 1, agentId: 'b' }]).applied, 1);
  const paidFee = tierData.profiles.cityStation.costs['2'].silver;
  const plot = f.world.activities.plots.plots[plotId], refund = require('../src/server/crafting-plots').stationRefundValue(plot);
  assert.equal(f.world.activities.monetary.burned, 105 + paidFee);
  const wallet = f.b().wallet;
  assert.equal(f.run([{ kind: 'plotDemolish', plotId, agentId: 'b' }]).applied, 1);
  assert.equal(f.b().wallet, wallet + refund); assert.equal(f.world.activities.monetary.issued, refund);
  assert.equal(f.run([{ kind: 'plotDemolish', plotId, agentId: 'b' }]).rejected, 1);
}
{
  const f = fixture(); f.seed(f.a(), { meal_rat: 2 });
  assert.equal(f.run([{ kind: 'foodUse', itemId: 'meal_rat' }]).applied, 1); assert.equal(f.a().hp, 60);
  assert.equal(f.run([{ kind: 'foodUse', itemId: 'meal_rat' }]).rejected, 1); assert.equal(f.a().inventory.get('meal_rat'), 1);
  assert.equal(f.run([{ kind: 'cook', recipeId: 'meal_ratcook' }]).events[0].reason, 'native-craft-adapter-missing');
}
{
  const opening = baseId => ({ clans: { own: { id: 'own', name: 'Opening ownership assumption', baseId,
    storage: {}, members: { a: { characterId: 'a', role: 'Основатель' } } } },
    bases: { [baseId]: { id: baseId, ownerClanId: 'own', modules: {}, history: [] } } });
  const f = fixture(); f.seed(f.a(), { wood: 24 });
  const event = { id: 'clan-upkeep-once', kind: 'clanUpkeep', clanId: 'own' };
  assert.equal(f.run([event], { openingClanStore: opening('bypass_depot') }).applied, 1);
  assert.equal(f.a().wallet, 19800); assert.equal(f.world.activities.monetary.issued, 140);
  assert.equal(f.world.activities.monetary.burned, 200); assert.equal(f.world.activities.monetary.custody, 140);
  assert.equal(f.world.activities.itemCustody.wood, 12); assert(f.run([event]).events[0].replay);
  const g = fixture(); g.seed(g.a(), { oil: 8, metalBar: 6 });
  assert.equal(g.run([{ kind: 'clanOrder', clanId: 'own', orderId: 'reverse_reagent_batch' }],
    { openingClanStore: opening('reverse_cycle') }).applied, 1);
  assert.equal(g.world.activities.monetary.issued, 45); assert.equal(g.world.activities.monetary.custody, 45);
  assert.equal(g.world.activities.itemCustody.chemicals, 18);
  assert.equal(g.run([{ kind: 'clanOrder', clanId: 'own', orderId: 'reverse_reagent_batch' }]).rejected, 1);
  assert.equal(g.a().inventory.get('metalBar'), 3); assert.equal(g.world.activities.monetary.issued, 45);
  const invalid = fixture(), forged = opening('bypass_depot'); forged.clans.own.storage.wood = 1;
  assert.throws(() => invalid.run([], { openingClanStore: forged }), /Opening clan goods/);
  assert.deepEqual(invalid.world.activities.clanStore.clans, {}, 'Rejected opening stock leaked into custody');
}
assert(activities.coverage().missing.includes('individual carry/slots/geographic access and travel'));
{
  // The public V3 core supplies the real transaction, native cooking adapter,
  // item conditions, snapshot and all custody conservation checks here.
  const core = require('./reward-world-model');
  let world = core.createWorld({ profile: 'young', seedProfile: 'none', agents: [{ id: 'actual', premium: true,
    wallet: 20000, inventory: [{ id: 'trophy_rat', qty: 2 },
      { id: 'culinaryHerbs', qty: 1 }, { id: 'wood', qty: 1 }, { id: 'chemicals', qty: 10 }] },
    { id: 'finder', premium: false, wallet: 0, inventory: [] }] });
  core.step(world, { activeIds: ['actual', 'finder'], reservedIds: ['actual', 'finder'] });
  const authored = [
    { id: 'actual-quiet', kind: 'quest', questId: 'side_quiet_squeak' },
    { id: 'actual-water', kind: 'quest', questId: 'campaign_ch1_water_owes_none' },
    { id: 'actual-cook', kind: 'cook', recipeId: 'meal_ratcook' },
    { id: 'actual-food', kind: 'foodUse', itemId: 'meal_rat' },
    { id: 'actual-lab', kind: 'lab', locationId: 'coreLabAlloy', tier: 3 },
    { id: 'actual-lab-claim', kind: 'completionClaim', completionId: 'actual-lab' }
  ].map(event => ({ hour: 0, agentId: 'actual', ...event }));
  const result = activities.applyHour(world, core, { worldActivities: { hourIndex: 0, events: authored } });
  assert.equal(result.rejected, 0, JSON.stringify(result.events)); assert.equal(result.applied, authored.length);
  assert.equal(world.agents.get('actual').workedMs, world.recipes.get('meal_rat').workSeconds * 1000);
  assert.equal(world.agents.get('actual').inventory.get('meal_rat'), undefined);
  const returnedTrophy = new Map(result.events.find(row => row.id === 'actual-cook').returned).get('trophy_rat') || 0;
  assert.equal(world.agents.get('actual').inventory.get('trophy_rat') || 0, returnedTrophy);
  assert.equal(world.book.itemFlows.byItem.trophy_rat.consumed, 2 - returnedTrophy);
  assert(world.events.some(row => row.kind === 'fulfillment' && row.source === 'quest' && row.requested > 0));
  const detector = world.events.find(row => row.kind === 'fulfillment' && row.itemId === 'artifactDetectorMk1');
  assert.equal(detector.requested, 1, 'Unique quest detector received an economic premium copy');
  assert.equal(detector.stockRequested, 1); assert.equal(detector.stockFulfilled, 0);
  const tier3Metal = world.catalogs.config.families.find(row => row.id === world.items.get('ore').family).raw.ids[2];
  const natural = world.events.find(row => row.kind === 'fulfillment' && row.source === 'completion-chest' && row.itemId === tier3Metal);
  assert(natural.fulfilled > 0); assert.equal(natural.stockRequested, 0); assert.equal(natural.stockFulfilled, 0);
  assert.equal(natural.stockBacked, false); assert.equal(natural.hour, 0);
  const accepted = { cash: core.conservation(world).cash, book: clone(world.book.metrics),
    inventory: clone(world.agents.get('actual').inventory), workedMs: world.agents.get('actual').workedMs,
    eventCount: world.events.length };
  world = core.restart(world);
  const replay = activities.applyHour(world, core, { worldActivities: { hourIndex: 0, events: authored } });
  assert.equal(replay.rejected, 0); assert(replay.events.every(row => row.replay));
  assert.deepEqual(core.conservation(world).cash, accepted.cash); assert.deepEqual(world.book.metrics, accepted.book);
  assert.deepEqual(world.agents.get('actual').inventory, accepted.inventory);
  assert.equal(world.agents.get('actual').workedMs, accepted.workedMs);
  assert.equal(world.events.length, accepted.eventCount, 'Replays fabricated new stock demand');
  const blocked = activities.applyHour(world, core, { worldActivities: { hourIndex: 0, events: [
    { id: 'actual-cook-no-inputs', hour: 0, agentId: 'actual', kind: 'cook', recipeId: 'meal_ratcook' }] } });
  assert.equal(blocked.rejected, 1); assert.equal(blocked.events[0].reason, 'insufficient-personal-items');
  assert.deepEqual(core.conservation(world).cash, accepted.cash);
  const find = activities.applyHour(world, core, { worldActivities: { hourIndex: 0, events: [
    { id: 'actual-artifact-find', hour: 0, agentId: 'finder', kind: 'artifactFind', typeId: 'spring', tier: 1, spawnId: 'actual-artifact-record' }] } });
  assert.equal(find.applied, 1); assert.equal(world.agents.get('finder').conditions.get('artifactSpring')[0].record.artifact.id, 'actual-artifact-record');
  assert.equal(core.transaction(world, draft => core.transferItems(draft, 'finder', 'actual', [{ id: 'artifactSpring', qty: 1 }])).ok, true);
  const stabilize = activities.applyHour(world, core, { worldActivities: { hourIndex: 0, events: [
    { id: 'actual-artifact-stabilize', hour: 0, agentId: 'actual', kind: 'artifactStabilize', recordId: 'actual-artifact-record' }] } });
  assert.equal(stabilize.applied, 1, JSON.stringify(stabilize.events));
  assert.equal(world.agents.get('actual').conditions.get('artifactSpring')[0].record.artifact.stabilized, true);
  assert.equal(world.activities.monetary.burned, stabilize.events[0].cost.silver);
  assert.equal(core.conservation(world).cash.difference, 0);
}
console.log('World activities OK: actual V3 native cooking/time, authored personal/group rewards and finite stock, pending custody and permanent replay/restart, native prices/conditions/artifacts/food, exact personal/city materials, escrow/rent/refunds without fee refund, individual affordability and all exercised money/items conserved. Carry/geography and scenario completion assumptions remain explicit gaps.');
