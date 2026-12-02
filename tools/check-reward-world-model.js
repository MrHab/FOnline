#!/usr/bin/env node
'use strict';
const assert = require('node:assert/strict');
const m = require('./reward-world-model');
const reward = require('../src/server/reward-market');
const auction = require('../src/server/faction-market');
const bootstrap = require('../src/server/reward-auction-bootstrap');
const gathering = require('../src/server/gathering');
const clone = value => structuredClone(value);
const stable = world => JSON.stringify(m.snapshot(world));
function fixture(agents, options = {}) {
  const world = m.createWorld({ agents: agents.map(agent => ({ role: 'hunter', tier: 1, premium: false,
    wallet: 1000, inventory: [], ...agent })), seedProfile: 'none', nodesPerFamilyTier: 1, ...options });
  for (const agent of world.agents.values()) agent.timeRemainingMs = m.HOUR;
  return world;
}

// Individual solvency: another owner's wealth cannot fund a failed action.
{
  const w = fixture([{ id: 'rich', wallet: 10000 }, { id: 'poor', wallet: 0 }]);
  const before = stable(w);
  assert.equal(m.burn(w, 'poor', 1, 'test-service').reason, 'insufficient-personal-cash');
  assert.equal(m.debit(w, 'poor', 1, 'test-escrow').reason, 'insufficient-personal-cash');
  assert.equal(stable(w), before);
  assert.ok(m.transferCash(w, 'rich', 'poor', 50).ok);
  assert.equal(w.agents.get('poor').wallet, 50); assert.equal(w.cash.externalTransferred, 50);
  assert.equal(m.conservation(w).cash.difference, 0);
  const funded = stable(w), owner = w.agents.get('rich');
  const aborted = m.transaction(w, draft => {
    m.burn(draft, 'rich', 10, 'test-service');
    m.grantItems(draft, 'rich', [{ id: 'ore', qty: 2 }], { source: 'world' });
    throw new Error('injected-after-two-sources');
  });
  assert.equal(aborted.ok, false); assert.equal(stable(w), funded);
  assert.ok(m.transaction(w, draft => m.transferCash(draft, 'rich', 'poor', 5)).ok);
  assert.equal(w.agents.get('rich'), owner, 'Successful transaction replaced live owner identity');
  const beforeInvalid = stable(w);
  assert.throws(() => m.grantItems(w, 'poor', [{ id: 'pistol', qty: 1 }], { source: 'opening', condition: NaN }), /condition/);
  assert.equal(stable(w), beforeInvalid);
  assert.equal(m.grantItems(w, 'poor', [{ id: 'pistol', qty: 1 }], { source: 'world' }).reason, 'manufactured-world-source');
}

// Native authored gather cycles/charges/tool restrictions; neither trophies nor
// medical components are made into a fictional infinite gathering source.
{
  const w = fixture([{ id: 'gatherer', role: 'producer' }]);
  const a = w.agents.get('gatherer'), ms = a.timeRemainingMs;
  const first = m.gather(w, a, 'ore'); assert.ok(first.ok);
  assert.equal(first.milliseconds, gathering.gatherCycleMs(m.catalogs.config, 1, 0));
  assert.equal(a.timeRemainingMs, ms - first.milliseconds);
  assert.equal(m.gather(w, a, 'trophy').reason, 'source-unmodeled');
  assert.equal(m.gather(w, a, 'medicine').reason, 'source-unmodeled');
  assert.equal(m.gather(w, a, 'oreT2').reason, 'missing-personal-tool');
  const charges = gathering.nodeCharges(m.catalogs.config, 1);
  for (let i = 1; i < charges; i++) assert.ok(m.gather(w, a, 'ore').ok);
  const depleted = stable(w); assert.equal(m.gather(w, a, 'ore').reason, 'resource-depleted');
  assert.equal(stable(w), depleted);
  w.now += m.runtime.resourceRespawnMs; m.step(w, { activeIds: [], reservedIds: [] });
  a.timeRemainingMs = m.HOUR; assert.ok(m.gather(w, a, 'ore').ok);
  assert.equal(m.conservation(w).items.difference, 0);
}

// Craft fee, authored work/output and actual materials belong to one owner.
{
  const w = fixture([{ id: 'maker', role: 'producer', inventory: [{ id: 'ore', qty: 5 }, { id: 'wood', qty: 5 }] },
    { id: 'poor', role: 'producer', wallet: 0, inventory: [{ id: 'ore', qty: 5 }, { id: 'wood', qty: 5 }] }]);
  const before = stable(w);
  assert.equal(m.craft(w, 'poor', 'ammo9').reason, 'insufficient-personal-cash'); assert.equal(stable(w), before);
  const recipe = m.recipes.get('ammo9'), result = m.craft(w, 'maker', 'ammo9');
  assert.ok(result.ok); assert.equal(result.qty, m.runtime.outputQty(recipe, w.agents.get('maker').profile));
  assert.equal(result.milliseconds, recipe.workSeconds * 1000);
  assert.equal(m.craft(w, 'maker', 'pistolT5').reason, 'station-tier-locked');
  const personalBefore = { wallet: w.agents.get('maker').wallet, inventory: [...w.agents.get('maker').inventory],
    time: w.agents.get('maker').timeRemainingMs };
  assert.equal(m.obtain(w, w.agents.get('maker'), 'pistolT5', 1).reason, 'station-tier-locked');
  assert.deepEqual({ wallet: w.agents.get('maker').wallet, inventory: [...w.agents.get('maker').inventory],
    time: w.agents.get('maker').timeRemainingMs }, personalBefore);
  assert.equal(m.conservation(w).cash.burned, result.fee); assert.equal(m.conservation(w).items.difference, 0);
}

// Real native market trade, seller-specific tax and exact physical runtime
// identity/condition/mods survive auction, offline shelf and JSON restart.
{
  const w = fixture([{ id: 'seller', premium: true }, { id: 'buyer' }]);
  const record = { id: 'ui_whole_fixture', itemRuntimeId: 'ui_whole_fixture', baseId: 'pistol', condition: 73,
    loaded: 7, weaponMods: { fixture: { exact: true } } };
  m.grantItems(w, 'seller', [{ id: 'pistol', qty: 1 }], { source: 'opening', drawn: {
    itemRuntimeRecords: { pistol: [record] } } });
  const beforeRepair = stable(w);
  assert.equal(m.list(w, 'seller', 'pistol', 1, 100).reason, 'repair-required');
  assert.equal(stable(w), beforeRepair, 'Rejected worn listing changed wallet/stock/book');
  const repaired = m.repair(w, 'seller', 'pistol'); assert.ok(repaired.ok);
  const listing = m.list(w, 'seller', 'pistol', 1, 100); assert.ok(listing.ok);
  const sellerBefore = w.agents.get('seller').wallet;
  assert.equal(m.buyAuction(w, 'seller', 'pistol', 1).qty, 0, 'Self-trade executed');
  const bought = m.buyAuction(w, 'buyer', 'pistol', 1); assert.equal(bought.qty, 1);
  assert.equal(w.agents.get('seller').wallet, sellerBefore, 'Offline seller was auto-paid into wallet');
  assert.deepEqual(w.agents.get('buyer').conditions.get('pistol')[0].record, { ...record, condition: 100 });
  assert.equal(auction.shelfFor(w.auction, 'seller').silver, 96);
  const cash = m.conservation(w).cash; assert.equal(cash.burned, repaired.cost + listing.setupFee + 4);
  const restarted = m.restart(w); assert.equal(stable(restarted), stable(w));
  assert.ok(m.claim(restarted, 'seller').ok); assert.equal(restarted.agents.get('seller').wallet, sellerBefore + 96);
  assert.equal(m.conservation(restarted).cash.difference, 0);
  const trade = restarted.events.find(row => row.kind === 'trade');
  assert.equal(trade.buyerAccountId, 'buyer'); assert.equal(trade.sellerAccountId, 'seller'); assert.ok(trade.txnId);
  assert.equal(restarted.agents.get('buyer').conditions.get('pistol')[0].record.loaded, 7);
  // Balanced SKU quantities cannot conceal an illegally cloned instance ID.
  m.grantItems(restarted, 'seller', [{ id: 'pistol', qty: 1 }], { source: 'opening',
    drawn: { itemRuntimeRecords: { pistol: [record] } } });
  assert.throws(() => m.conservation(restarted), /Duplicate runtime instance/);
}

// Native event award equivalence, real species quantity, premium once, stock
// ID availability and replay. No gear or gathered input gets a cash valuation.
for (const paid of [false, true]) {
  const w = fixture([{ id: 'hunter', premium: paid, inventory: [{ id: 'pistol', qty: 1 },
    { id: 'ammo9', qty: 100 }, { id: 'medkit', qty: 1 }, { id: 'repairKit', qty: 2 }] }]);
  const record = { id: 'ui_native_stock', itemRuntimeId: 'ui_native_stock', baseId: 'pistol', condition: 100, weaponMods: {} };
  reward.bootstrap(w.book, w.config, [{ id: 'pistol', qty: 1, records: [record] }], 'stock-fixture', w.now);
  const native = reward.attachCatalog(reward.normalizeState(clone(w.book), w.config, w.now), m.catalogs.itemCatalog.items);
  const a = w.agents.get('hunter'), route = m.runtime.route(a.species, a.tier, a.mode, a.weaponId);
  let rngState = w.randomState;
  const rng = () => { rngState ^= rngState << 13; rngState ^= rngState >>> 17; rngState ^= rngState << 5; return (rngState >>> 0) / 4294967296; };
  const natural = m.runtime.natural(a.species, a.tier, rng);
  assert.deepEqual(natural, [{ id: 'trophy_dustling', qty: 2 }]);
  const expected = reward.awardActivity(native, w.config, { eventId: 'world_hunter_hunt_1', tier: a.tier, mode: a.mode,
    baseMarks: route.baseMarks, baseXp: route.baseXp, priceOf: id => m.items.get(id)?.basePrice || 0,
    now: w.now, random: rng, naturalLoot: natural, premiumNaturalLoot: natural,
    participants: [{ id: a.id, contribution: 1, marksMultiplier: paid ? 1.5 : 1,
      xpMultiplier: paid ? 1.5 : 1, lootMultiplier: paid ? 1.5 : 1 }] });
  const actual = m.hunt(w, a); assert.ok(actual.ok);
  assert.equal(actual.marks, expected.awards[0].marks); assert.equal(actual.xp, expected.awards[0].xp);
  assert.deepEqual(actual.bonusLoot, expected.awards[0].bonusLoot);
  assert.deepEqual(actual.gear, expected.loot); assert.equal(w.book.metrics.funded, native.metrics.funded);
  assert.ok(a.conditions.get('pistol').some(lot => lot.record.id === record.id));
  const once = stable(w); assert.equal(m.hunt(w, a, { eventId: actual.eventId }).replay, true); assert.equal(stable(w), once);
  const restarted = m.restart(w), saved = stable(restarted);
  assert.equal(m.hunt(restarted, 'hunter', { eventId: actual.eventId }).replay, true); assert.equal(stable(restarted), saved);
  assert.equal(m.conservation(restarted).cash.difference, 0); assert.equal(m.conservation(restarted).items.difference, 0);
}
assert.deepEqual(m.runtime.natural('fold', 5, () => .9), [{ id: 'trophy', qty: 3 }]);

// A full-condition hybrid can hunt without buying a repair kit it does not yet
// need, including when no production offer exists in its first action slot.
{
  const w = fixture([{ id: 'hybrid', role: 'hybrid', inventory: [{ id: 'pistol', qty: 1 },
    { id: 'ammo9', qty: 100 }, { id: 'medkit', qty: 1 }] }], { actionBudgetSeconds: 120 });
  m.step(w); assert.equal(w.agents.get('hybrid').huntHead, 1);
  assert.equal(w.agents.get('hybrid').inventory.get('repairKit') || 0, 0);
  m.conservation(w);
}

// Offline ownership and reserved slots preserve money/items while accounting
// online time once. Restart never replenishes a purchased finite seed.
{
  let w = m.createWorld({ agents: [{ id: 'offline', role: 'hunter', tier: 1, premium: false },
    { id: 'reserved', role: 'producer', tier: 1, premium: true }], actionBudgetSeconds: 1 });
  const offline = clone(m.snapshot(w).agents.find(a => a.id === 'offline'));
  m.step(w, { activeIds: ['reserved'], reservedIds: ['reserved'] });
  assert.deepEqual(m.snapshot(w).agents.find(a => a.id === 'offline'), offline);
  assert.equal(w.agents.get('reserved').activeMs, 1000); assert.equal(w.agents.get('reserved').workedMs, 0);
  assert.deepEqual(w.lastPhase.reservedIds, ['reserved']);
  const stock = reward.stockCount(w.book, 'ammo9'); m.buySupply(w, 'reserved', 'ammo9', 1);
  w = m.restart(w); assert.equal(reward.stockCount(w.book, 'ammo9'), stock - 1);
  assert.equal(reward.bootstrap(w.book, w.config, reward.bootstrapRows(m.catalogs.itemCatalog.items, w.config, 'supply'), 'supply', w.now), false);
  assert.equal(bootstrap.seedAuction(w.auction, m.catalogs.itemCatalog.items, w.config, 'world', () => null, w.now), false);
  m.conservation(w);
}

// Exact role quotas, tier coverage inside each role and an independent premium
// permutation. A large producer population includes actual advanced owners.
{
  const w = m.createWorld({ population: 1000, seedProfile: 'none', actionBudgetSeconds: 0 });
  const agents = [...w.agents.values()], producers = agents.filter(a => a.role === 'producer');
  assert.equal(producers.length, 350); assert.equal(agents.filter(a => a.premium).length, 500);
  assert.equal(producers.filter(a => a.tier === 5).length, 7);
  assert.ok(producers.some(a => a.premium) && producers.some(a => !a.premium));
  assert.ok(agents.filter(a => a.tier === 5).some(a => a.premium));
  const young = m.createWorld({ population: 2, profile: 'young', seedProfile: 'none' });
  assert.ok([...young.agents.values()].every(a => a.tier === 1 && a.stationTier === 1 && !a.inventory.size && a.wallet === 0));
}

// A small complete engine run stays exact through JSON roundtrip and continues
// with identical RNG, distinct owners, native books and event stream.
{
  let a = m.createWorld({ population: 10, seed: 17 }); m.step(a);
  const b = m.restore(JSON.parse(JSON.stringify(m.snapshot(a))));
  m.step(a, { activeIds: ['agent_0', 'agent_1', 'agent_2'] });
  m.step(b, { activeIds: ['agent_0', 'agent_1', 'agent_2'] });
  assert.deepEqual(m.snapshot(a), m.snapshot(b)); m.conservation(a);
}
// The new source mode commits work at chronological completion. Two owners
// share a genuinely initialized native node; reserved charges cannot be spent
// twice and depleted nodes return after their native sub-hour respawn timer.
{
  const w = m.createWorld({ sourceMode: 'authored', resourceLocationIds: ['resourceIronMine'], seedProfile: 'none',
    agents: ['a', 'b'].map(id => ({ id, role: 'producer', tier: 1, premium: false, wallet: 1000,
      inventory: [{ id: 'wood', qty: 200 }] })) });
  const node = clone(w.resources.find(row => row.itemId === 'ore'));
  assert.ok(node.locationId && node.respawnMs === 900000 && node.mode);
  node.charges = 1; w.resources = [node]; // One remaining charge in an actual node.
  reward.noteDemand(w.book, w.config, 'ammo9', 1000, w.now);
  const first = m.step(w, { maxEvents: 1 }); assert.equal(first.complete, false);
  assert.equal(w.agents.get('a').inventory.get('ore') || 0, 0, 'Future resource was delivered early');
  assert.equal(w.resources[0].charges, 0); assert.equal(w.resources[0].reserved, 1);
  const pending = w.pendingActions.a; assert.equal(pending.kind, 'gather');
  assert.equal(w.resources[0].respawnAt, pending.finishAt + node.respawnMs);
  m.step(w, { maxEvents: 1 }); assert.equal(Object.keys(w.pendingActions).length, 1, 'One charge had two pending owners');
  const restored = m.restart(w);
  m.step(w); m.step(restored); assert.deepEqual(m.snapshot(w), m.snapshot(restored));
  const gathered = w.events.filter(row => row.kind === 'gather');
  assert.ok(gathered.length >= 2, 'Native sub-hour respawn never became available');
  assert.ok(gathered[0].at >= pending.finishAt);
  assert.ok(gathered[1].at >= pending.finishAt + node.respawnMs + pending.milliseconds);
  assert.ok(gathered.every(row => row.mode === node.mode));
  assert.ok([...w.agents.values()].every(a => a.workedMs <= m.HOUR));
  assert.ok(w.events.every((row, index, all) => !index || row.at >= all[index - 1].at));
  assert.equal(w.now, m.START + m.HOUR); m.conservation(w);
}

// Human rewards use only actual indexed NPC sources. A finite NPC is claimed
// once; its requested encounter equipment is not invented when the native
// faction supply catalog cannot provide it. Supply/gear bonuses stay native.
for (const paid of [false, true]) {
  const w = m.createWorld({ sourceMode: 'authored', resourceLocationIds: ['resourceIronMine'], seedProfile: 'none',
    agents: [{ id: 'humanHunter', tier: 1, role: 'hunter', premium: paid, wallet: 1000,
      inventory: [{ id: 'pistol', qty: 1 }, { id: 'ammo9', qty: 100 }, { id: 'medkit', qty: 1 }] }] });
  const a = w.agents.get('humanHunter'); a.timeRemainingMs = m.HOUR;
  const sourceId = 'encounter:ghoul_pack:0', expectedId = 'world_humanHunter_hunt_1';
  const native = reward.attachCatalog(reward.normalizeState(clone(w.book), w.config, w.now), m.catalogs.itemCatalog.items);
  let state = w.randomState;
  const rng = () => { state ^= state << 13; state ^= state >>> 17; state ^= state << 5; return (state >>> 0) / 4294967296; };
  const human = m.runtime.human('burned', 1, rng, { sourceId, seed: expectedId, mode: a.mode });
  reward.recordItemFlow(native, w.config, { world: human.inventory,
    destroyed: [...human.converted.destroyed, ...human.supplies], recycled: human.converted.recycled }, w.now);
  const route = m.runtime.route('burned', 1, a.mode, a.weaponId);
  const expected = reward.awardActivity(native, w.config, { eventId: expectedId, tier: 1, mode: a.mode,
    baseMarks: route.baseMarks, baseXp: m.runtime.rewardBaseXp('burned'), naturalLoot: [],
    premiumNaturalLoot: human.premiumNatural, premiumLoot: human.premiumAuthored, supplies: human.supplies,
    procurementLoot: human.corpse.filter(row => w.config.procurementSinks[row.id]),
    priceOf: id => m.items.get(id)?.basePrice || 0, now: w.now, random: rng,
    participants: [{ id: a.id, contribution: 1, marksMultiplier: paid ? 1.5 : 1,
      xpMultiplier: paid ? 1.5 : 1, lootMultiplier: paid ? 1.5 : 1 }] });
  const result = m.hunt(w, a, { species: 'burned', sourceId }); assert.ok(result.ok);
  assert.equal(result.marks, expected.awards[0].marks); assert.equal(result.xp, expected.awards[0].xp);
  assert.deepEqual(result.bonusLoot, expected.awards[0].bonusLoot); assert.deepEqual(result.gear, expected.loot);
  assert.equal(m.runtime.rewardBaseXp('fold'), 82, 'Reward XP must use frozen pre-tier spawn XP');
  const after = stable(w);
  assert.equal(m.hunt(w, a, { species: 'burned', sourceId }).reason, 'human-source-unavailable');
  assert.equal(stable(w), after);
  assert.equal(m.hunt(m.restart(w), a, { eventId: result.eventId }).replay, true);
  assert.equal(w.agents.get(a.id).inventory.get('knife') || 0, 0, 'Requested NPC gear became player loot');
  m.conservation(w);
}

// Chemicals acquire herbs only from actual fiber byproducts. Pending gather
// outputs and receipt heads commit once, with native charge/time/premium rules.
{
  const w = m.createWorld({ sourceMode: 'authored', resourceLocationIds: ['resourceIronMine', 'sluiceCity'], seedProfile: 'none',
    actionBudgetSeconds: 180,
    agents: [{ id: 'makerSource', role: 'producer', tier: 1, premium: false, wallet: 1000,
      inventory: [{ id: 'oil', qty: 4 }] }] });
  assert.ok(w.resources.some(row => row.type === 'fiber'));
  assert.ok(w.resources.every(row => row.itemId !== 'culinaryHerbs'));
  reward.noteDemand(w.book, w.config, 'chemicals', 100, w.now);
  m.step(w, { maxEvents: 1 });
  assert.equal(w.pendingActions.makerSource.kind, 'gather');
  assert.equal(w.pendingActions.makerSource.sourceContext.opportunity.id, 'gatherByproduct:culinaryHerbs');
  assert.equal(w.agents.get('makerSource').inventory.get('culinaryHerbs'), undefined);
  const resumed = m.restart(w); m.step(w); m.step(resumed);
  assert.deepEqual(m.snapshot(resumed), m.snapshot(w));
  const metric = w.sources.metrics.bySource['gatherByproduct:culinaryHerbs'];
  assert.ok(metric.accepted > 0 && metric.gained.culinaryHerbs > 0);
  assert.equal(w.sources.metrics.accepted, Object.keys(w.sources.receipts).length);
  assert.equal(w.events.filter(row => row.kind === 'source').length, metric.accepted);
  assert.equal(w.book.itemFlows.byItem.culinaryHerbs.world, metric.gained.culinaryHerbs);
  assert.ok(w.agents.get('makerSource').workedMs <= 180000);
  assert.deepEqual(m.snapshot(m.restart(w)), m.snapshot(w)); m.conservation(w);
}

console.log(JSON.stringify({ ok: true, version: 3, individualCashAndInventory: true, nativeRewardEquivalence: true,
  actualNaturalQty: true, actualStockAndRuntimeIdentity: true, nativeAuctionTaxAndOfflineShelf: true,
  authoredGatherCraftTimeAndAccess: true, atomicFailure: true, independentDemographics: true,
  finiteSeedAndExactRestart: true, chronologicalSourceCompletion: true, nativeSubhourRespawn: true,
  finiteHumanNativeRewards: true, delegatedSourceReceipts: true,
  fullServerCoverage: false, concurrentNetworkClients: 0 }));
