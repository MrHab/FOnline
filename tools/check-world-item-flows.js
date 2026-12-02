#!/usr/bin/env node
'use strict';

const assert = require('node:assert/strict');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const vm = require('node:vm');
const { createRequire } = require('node:module');
const flows = require('../src/server/world-item-flows');
const clone = value => JSON.parse(JSON.stringify(value));
const modulePath = path.resolve(__dirname, '../src/server/wasteland-sim.js');
const moduleRequire = createRequire(modulePath);
const loaded = { exports: {} };
const source = fs.readFileSync(modulePath, 'utf8').replace('state: () => state', `state: () => state,
  privateOperations: { takeWorldStockpile, craftIntoStockpile, runSiteProduction, completeSiteSupportArrival,
    deleteWorldParty, applyExpiredWorldTaskConsequences, reformDestroyedParties, retireWorldCaravans,
    captureSiteFromConflict, repelSiteConflict, dispatchSiteSupportFromCapital,
    cleanupFinishedTransientWorldZones, preservePartySurvivorRoster, commitZoneActors }`);
vm.runInThisContext(`(function(require,module,exports,__filename,__dirname){${source}\n})`, { filename: modulePath })(
  moduleRequire, loaded, loaded.exports, modulePath, path.dirname(modulePath));
const tempParent = fs.realpathSync(os.tmpdir());
const temporary = fs.mkdtempSync(path.join(tempParent, 'roa-world-items-'));
const map = { worldRevision: 'kromka-1', sitePlacement: 'unity-authored', nodes: [
  { id: 'settlement', locationId: 'settlement', label: 'Ключи', x: 10, y: 10 }
] };
let failWrites = false;
function create(name, extra = {}) {
  const stateFile = path.join(temporary, `${name}.json`);
  return loaded.exports.createWastelandSimulation({ stateFile, getGlobalMap: () => map,
    worldSimulationConfig: {}, sharedRewardMarket: true,
    economyRecipes: { widget: { station: 'workbench', inputs: { ore: 1 } },
      repairKit: { station: 'workbench', inputs: { scrap: 2, electronics: .25 } } },
    itemIds: new Set(['water', 'ore', 'scrap', 'widget', 'electronics', 'repairKit', 'medicine', 'food',
      'weaponParts', 'ammo556', 'ammo9', 'ammoParts', 'energyCell', 'blue']),
    persistSnapshot(snapshot) {
      if (failWrites) throw new Error('Injected item snapshot failure');
      fs.writeFileSync(stateFile, JSON.stringify(snapshot)); return true;
    }, ...extra });
}
const amount = (sim, sku, field) => sim.state().itemFlowMetrics.byItem[sku]?.[field] || '0';
const zeroFlows = sim => flows.snapshot(sim.state().itemFlowMetrics);
const actor = (id, inventory, extra = {}) => ({ id, side: 'defender', faction: 'uprava',
  role: 'guard', hp: 60, maxHp: 60, inventoryVersion: 3, inventory, ...extra });
const zone = (id, actors, extra = {}) => ({ id, status: 'active', kind: 'battle', x: 10, y: 10,
  locationId: 'randomAshGrove', details: { simBattle: true, actors }, ...extra });

function decimalCounters() {
  const start = flows.normalize();
  let current = start;
  for (let i = 0; i < 1000; i++) current = flows.record(current, { source: 'tiny_harvest', world: [{ id: 'ore', qty: .001 }] }).state;
  assert.equal(current.byItem.ore.world, '1');
  assert.deepEqual(start.byItem, {});
  let first = flows.deltaProjection(current);
  assert.deepEqual(first.input, { world: [{ id: 'ore', qty: 1 }] });
  assert.deepEqual(flows.deltaProjection(current, first.head).input, {});
  current = flows.record(current, { source: 'fraction', world: [{ id: 'blue', qty: '0.0000000000000000001' }] }).state;
  assert.equal(flows.deltaProjection(current, first.head).remainder.blue.world, '0.0000000000000000001');
  const before = clone(current);
  for (const qty of [-1, NaN, Infinity, 'junk', '1e999', Number.MAX_SAFE_INTEGER + 1])
    assert.throws(() => flows.record(current, { source: 'invalid', world: [{ id: 'ore', qty }] }));
  assert.throws(() => flows.record(current, { source: 'cash', world: [{ id: 'silver', qty: 1 }] }), /Currency/);
  assert.throws(() => flows.deltaProjection(flows.normalize(), first.head), /decreased/);
  assert.throws(() => flows.deltaProjection({ ...current, epoch: 'other' }, first.head), /epoch/);
  assert.deepEqual(current, before);
  const high = flows.record(null, { source: 'overflow', consumed: [{ id: 'ore', qty: Number.MAX_SAFE_INTEGER }] }).state;
  assert.throws(() => flows.record(high, { source: 'overflow', consumed: [{ id: 'ore', qty: 1 }] }), /overflow/);
  const stock = { ore: 3.25, blue: .5 };
  assert.deepEqual(flows.takePreserving(stock, { ore: 2, blue: 1 }), { ore: 2 });
  assert.deepEqual(stock, { ore: 1.25, blue: .5 });
}

function harvestCraftAndTransfers() {
  const sim = create('production'), state = sim.state(), site = state.sites.settlement;
  site.stockpile = { silver: 100, ore: 0, water: .25 };
  state.sites.harvest_fixture = { id: 'harvest_fixture', type: 'resource', owner: 'uprava',
    stockpile: { ore: .125 }, output: { ore: 1 }, resourceRichness: 80, workforce: 50, security: 50 };
  const harvest = state.sites.harvest_fixture;
  const before = harvest.stockpile.ore;
  for (let i = 0; i < 80; i++) assert(sim.performVisibleSiteWork(harvest.id, { kind: 'harvest' }).ok);
  assert.equal(flows.add(String(before), amount(sim, 'ore', 'world')), String(harvest.stockpile.ore));
  assert.equal(amount(sim, 'ore', 'consumed'), '0');
  const stock = { ore: .0016 };
  assert.equal(sim.privateOperations.craftIntoStockpile(stock, 'widget', 1), .001);
  assert(stock.ore > 0 && stock.ore < .0007, 'Rounding created an unfunded second thousandth');
  assert.equal(amount(sim, 'widget', 'crafted'), '.001'.replace(/^\./, '0.'));
  assert.equal(flows.add(String(stock.ore), amount(sim, 'ore', 'consumed')), '0.0016');
  const unchanged = zeroFlows(sim);
  site.stockpile.water = 10.25;
  const offer = sim.applyTraderSupply('test', { caps: 5, stock: [{ id: 'water', qty: 4, price: 2 }] }, { siteId: site.id });
  assert.equal(site.stockpile.water + site.retailMarkets[offer.marketKey].stock.find(row => row.id === 'water').qty, 10.25);
  assert(sim.applyRetailTransaction(site.id, { marketKey: offer.marketKey, buys: [{ id: 'water', qty: 1 }], silverDelta: 2 }).ok);
  assert(sim.applyRetailTransaction(site.id, { marketKey: offer.marketKey, sells: [{ id: 'water', qty: 1 }], silverDelta: -1 }).ok);
  assert.deepEqual(zeroFlows(sim), unchanged, 'Warehouse/retail/player transfers became supply or demand');
  const market = site.retailMarkets[offer.marketKey];
  market.bootstrapVersion = 0; market.stock = [{ id: 'water', qty: 7, price: 2 }];
  const total = site.stockpile.water + 7;
  sim.applyTraderSupply('test', { caps: 0, stock: [{ id: 'water', qty: 4, price: 2 }] }, { siteId: site.id });
  assert.equal(site.stockpile.water + site.retailMarkets[offer.marketKey].stock.find(row => row.id === 'water').qty, total,
    'Legacy retail bootstrap erased real goods');
  assert.deepEqual(zeroFlows(sim), unchanged);
  sim.save(true);
  assert.deepEqual(zeroFlows(create('production')), unchanged, 'Restart recounted production or fractional carry');
  const batchStock = { ore: 3, scrap: 4, electronics: 1 };
  sim.state().itemFlowMetrics = flows.record(sim.state().itemFlowMetrics, { source: 'counter_fixture',
    crafted: [{ id: 'repairKit', qty: Number.MAX_SAFE_INTEGER }] }).state;
  const beforeStock = clone(batchStock), beforeMetrics = clone(sim.state().itemFlowMetrics);
  assert.throws(() => sim.privateOperations.runSiteProduction(batchStock, { widget: 1, repairKit: 1 }), /overflow/);
  assert.deepEqual(batchStock, beforeStock, 'A failed second recipe committed the first recipe without its batch');
  assert.deepEqual(sim.state().itemFlowMetrics, beforeMetrics);
}

function traderCraftRollback() {
  const sim = create('trade'), state = sim.state(), site = state.sites.settlement;
  site.stockpile = { silver: 100, ore: 5.25, scrap: 10.75, electronics: 2.125 };
  site.retailMarkets = {};
  let before = clone(state);
  assert.equal(sim.applyRetailTransaction(site.id, { buys: [{ id: 'widget', qty: 9999 }] }).ok, false);
  assert.deepEqual(clone(state), before, 'Rejected craft trade advanced stock or counters');
  failWrites = true;
  assert.throws(() => sim.applyRetailTransaction(site.id, { buys: [{ id: 'widget', qty: 1 }], silverDelta: 2 }), /snapshot failure/);
  failWrites = false;
  assert.deepEqual(clone(state), before, 'Failed craft trade did not restore its owning stock and metrics');
  assert(sim.applyRetailTransaction(site.id, { buys: [{ id: 'widget', qty: 1 }], silverDelta: 2 }).ok);
  assert.equal(site.stockpile.ore, 4.25);
  assert.equal(amount(sim, 'widget', 'crafted'), '1'); assert.equal(amount(sim, 'ore', 'consumed'), '1');
  const head = zeroFlows(sim);
  assert(sim.receiveTraderStock('x', [{ id: 'ore', qty: 1 }], { siteId: site.id }).ok);
  assert.equal(site.stockpile.ore, 5.25); assert.deepEqual(zeroFlows(sim), head);
}

function lossAndSupport() {
  const sim = create('losses'), state = sim.state(), ops = sim.privateOperations;
  const stock = { silver: 7, ore: 3.25 };
  assert.deepEqual(ops.takeWorldStockpile(stock, { ore: 2, silver: 2 }), { ore: 2, silver: 2 });
  assert.equal(stock.ore, 1.25); assert.equal(amount(sim, 'ore', 'destroyed'), '2');
  state.parties.escort = { id: 'escort', kind: 'caravan', cargo: { ore: 101.25 }, members: 6, strength: 50, homeSiteId: 'settlement' };
  ops.applyExpiredWorldTaskConsequences({ id: 'expired', type: 'escort_caravan', partyId: 'escort', priority: 2 });
  assert.equal(state.parties.escort.cargo.ore, 81.25); assert.equal(amount(sim, 'ore', 'destroyed'), '22');
  assert(ops.deleteWorldParty('escort')); assert.equal(amount(sim, 'ore', 'destroyed'), '103.25');
  assert.equal(ops.deleteWorldParty('escort'), false); assert.equal(amount(sim, 'ore', 'destroyed'), '103.25');
  const site = state.sites.settlement; site.stockpile.ore = .125;
  state.parties.support_fixture = { id: 'support_fixture', kind: 'support', supportSiteId: site.id,
    homeSiteId: site.id, cargo: { ore: 3.25 }, supportWorkers: [], members: 1, strength: 10 };
  const before = zeroFlows(sim);
  assert(ops.completeSiteSupportArrival(state.parties.support_fixture, site));
  assert.equal(site.stockpile.ore, 3.375); assert.deepEqual(zeroFlows(sim), before, 'Support arrival was counted as disposal');
  const target = state.sites.support_target = { id: 'support_target', type: 'resource', owner: 'old_klim', name: 'Fixture', x: 11, y: 10 };
  site.stockpile = { water: 20.25, food: 20.125, medicine: 20, weaponParts: 20, ammo556: 200 };
  const initial = clone(site.stockpile), first = ops.dispatchSiteSupportFromCapital(state, target, 'old_klim');
  assert(first.ok); const itemHead = zeroFlows(sim);
  for (const [id, old] of Object.entries(initial)) {
    const consumed = amount(sim, id, 'systemConsumed');
    assert.equal(flows.add(flows.add(String(site.stockpile[id] || 0), String(first.party.cargo[id] || 0)), consumed), String(old), id);
  }
  assert(ops.dispatchSiteSupportFromCapital(state, target, 'old_klim').ok);
  assert.deepEqual(zeroFlows(sim), itemHead, 'Restoring a dispatch consumed another kit');
  sim.save(true); assert.deepEqual(zeroFlows(create('losses')), itemHead);
}

function actorOwnership() {
  let live = [];
  const sim = create('actors', { getLiveMonetaryActors: () => live }), state = sim.state();
  const visible = sim.upsertWorldZone(zone('actor_owner', [actor('owner', [{ id: 'ore', qty: 3 }])]));
  const current = visible.details.actors[0];
  const head = zeroFlows(sim);
  state.parties.mirror = { id: 'mirror', kind: 'patrol', actorSnapshots: [clone(current)], inventory: [], cargo: {} };
  assert(sim.privateOperations.deleteWorldParty('mirror'));
  assert.deepEqual(zeroFlows(sim), head, 'Removing a roster mirror destroyed a physical copy');
  state.parties.mirror = { id: 'mirror', kind: 'patrol', actorSnapshots: [clone(current)], inventory: [], cargo: {} };
  current.inventory = [{ id: 'ore', qty: 2 }];
  assert(sim.removeWorldZone('actor_owner'));
  assert.equal(state.parties.mirror.actorSnapshots[0].inventory.find(row => row.id === 'ore').qty, 2,
    'Closing an observed scene restored stale roster goods');
  assert.deepEqual(zeroFlows(sim), head);
  assert(sim.privateOperations.deleteWorldParty('mirror')); assert.equal(amount(sim, 'ore', 'destroyed'), '2');
  const second = sim.upsertWorldZone(zone('live_owner', [actor('live', [{ id: 'ore', qty: 4 }])])).details.actors[0];
  live = [{ ...clone(second), actorId: second.id }];
  const before = zeroFlows(sim);
  assert(sim.removeWorldZone('live_owner')); assert.deepEqual(zeroFlows(sim), before);
  const holding = state.itemRetirementHoldings[second.monetaryWalletEpoch];
  assert.equal(holding.status, 'awaitingLiveRelease'); assert.equal(holding.goods[0].qty, '4');
  assert.equal(sim.settleRetiringItemOwners(), false);
  live[0].inventory = [{ id: 'ore', qty: 1 }];
  assert(sim.syncRetiringItemActors(live));
  live = [];
  assert(sim.settleRetiringItemOwners()); assert.equal(amount(sim, 'ore', 'destroyed'), '3');
  assert.equal(sim.settleRetiringItemOwners(), false);
  sim.save(true); const resumed = create('actors');
  assert.deepEqual(zeroFlows(resumed), zeroFlows(sim));
}

function trustedActorProofs() {
  const sim = create('proofs'), state = sim.state();
  const active = sim.upsertWorldZone({ ...zone('proof_scene', []), details: { partyEncounter: true, actors: [actor('proved', [])] } });
  const source = active.details.actors[0], epoch = source.monetaryWalletEpoch;
  const proof = { version: 1, sequence: 1, reason: 'server_accounted', actorId: source.id, walletEpoch: epoch,
    eventId: 'actual_root_kit_1', previous: [], next: [{ id: 'ore', qty: 3 }] };
  const snapshot = { actorId: source.id, inventory: [{ id: 'ore', qty: 3 }], inventoryVersion: 3, itemFlowProof: proof };
  const staleMirror = clone(source);
  assert(sim.syncOnsitePartyActors({ worldZoneId: active.id, actors: [snapshot] }));
  assert.equal(sim.itemFlowReceipt(proof.eventId).next[0].qty, '3');
  assert.deepEqual(state.itemFlowMetrics.unresolvedItems, {});
  assert.equal(amount(sim, 'ore', 'world'), '0', 'A root-accounted kit was issued again by world sync');
  state.worldZones.unshift(zone('stale_owner_mirror', [staleMirror]));
  const canonicalActor = clone(active.details.actors[0]);
  sim.privateOperations.commitZoneActors(active, [canonicalActor]);
  assert.equal(active.details.actors[0].inventory[0].qty, 3,
    'refreshing an accepted owner restored an older same-epoch mirror');
  state.worldZones = state.worldZones.filter(row => row.id !== 'stale_owner_mirror');
  const head = zeroFlows(sim), receipt = clone(sim.itemFlowReceipt(proof.eventId));
  assert.equal(sim.syncOnsitePartyActors({ worldZoneId: active.id, actors: [snapshot] }), false);
  assert.deepEqual(sim.itemFlowReceipt(proof.eventId), receipt); assert.deepEqual(zeroFlows(sim), head);
  const consumption = { ...proof, sequence: 2, eventId: 'actual_root_consume_2', previous: [{ id: 'ore', qty: 3 }], next: [{ id: 'ore', qty: 1 }] };
  assert(sim.syncOnsitePartyActors({ worldZoneId: active.id, actors: [{ ...snapshot, inventory: [{ id: 'ore', qty: 1 }], itemFlowProof: consumption }] }));
  assert.equal(sim.itemFlowReceipt(consumption.eventId).next[0].qty, '1');
  assert.equal(sim.itemFlowReceipt(proof.eventId), null);
  assert.equal(Object.keys(sim.state().itemFlowReceipts).length, 1);
  assert.throws(() => sim.syncOnsitePartyActors({ worldZoneId: active.id, actors: [snapshot] }), /exact physical/);
  assert.equal(state.worldZones.find(row => row.id === active.id).details.actors[0].inventory.find(row => row.id === 'ore').qty, 1,
    'A stale receipt overwrote later physical goods');
  assert.equal(state.itemFlowMetrics.unresolvedItems.ore, 'invalid_actor_goods_proof');
  sim.save(true); const restarted = create('proofs');
  assert.deepEqual(restarted.itemFlowReceipt(consumption.eventId), sim.itemFlowReceipt(consumption.eventId));
  assert.equal(restarted.syncOnsitePartyActors({ worldZoneId: active.id, actors: [{ ...snapshot,
    inventory: [{ id: 'ore', qty: 1 }], itemFlowProof: consumption }] }), false);
  const view = restarted.itemFlowReceipt(consumption.eventId); view.next[0].qty = '100';
  assert.equal(restarted.itemFlowReceipt(consumption.eventId).next[0].qty, '1');
  const roundtrip = { ...consumption, eventId: 'actual_root_refill_3', sequence: 3,
    previous: [{ id: 'ore', qty: 1 }], next: [{ id: 'ore', qty: 3 }] };
  assert(restarted.syncOnsitePartyActors({ worldZoneId: active.id, actors: [{ ...snapshot,
    inventory: [{ id: 'ore', qty: 3 }], itemFlowProof: roundtrip }] }));
  assert.throws(() => restarted.syncOnsitePartyActors({ worldZoneId: active.id, actors: [{ ...snapshot,
    inventory: [{ id: 'ore', qty: 1 }], itemFlowProof: consumption }] }), /exact physical/,
  'Cyclic quantities admitted an old proof after receipt compaction');
  assert.equal(restarted.latestItemFlowReceipt(epoch).sequence, 3);
  assert.equal(Object.keys(restarted.state().itemFlowReceipts).length, 1);

  const failure = create('proof_failure');
  const old = failure.upsertWorldZone({ ...zone('corpse_proof', []), details: { partyEncounter: true, actors: [actor('receipt_failure', [])] } }).details.actors[0];
  const seed = { ...proof, actorId: old.id, walletEpoch: old.monetaryWalletEpoch, eventId: 'failure_seed', previous: [], next: [{ id: 'ore', qty: 3 }] };
  failure.syncOnsitePartyActors({ worldZoneId: 'corpse_proof', actors: [{ actorId: old.id, inventoryVersion: 3,
    inventory: [{ id: 'ore', qty: 3 }], itemFlowProof: seed }] });
  failure.save(true);
  const original = clone(failure.state());
  const death = { ...seed, sequence: 2, eventId: 'failed_item_conversion', previous: [{ id: 'ore', qty: 3 }], next: [{ id: 'ore', qty: 1 }] };
  const input = { actorId: old.id, monetaryWalletEpoch: old.monetaryWalletEpoch, actor: { actorId: old.id,
    monetaryWalletEpoch: old.monetaryWalletEpoch, inventoryVersion: 3, inventory: [{ id: 'ore', qty: 1 }],
    loot: [{ id: 'ore', qty: 1 }], dead: true, hp: 0, corpseLootPrepared: true, itemFlowProof: death } };
  failWrites = true;
  assert.throws(() => failure.syncNpcCorpseActor(input), /snapshot failure/);
  failWrites = false;
  assert.deepEqual(clone(failure.state()), original, 'Failed corpse sync retained an item receipt or lost physical goods');
  assert.equal(failure.itemFlowReceipt(death.eventId), null);
  assert(failure.syncNpcCorpseActor(input).ok);
  assert.equal(create('proof_failure').itemFlowReceipt(death.eventId).next[0].qty, '1');
}

function conflictsReformAndCompatibility() {
  const sim = create('lifecycle'), state = sim.state(), ops = sim.privateOperations;
  const site = state.sites.conflict_fixture = { id: 'conflict_fixture', name: 'Fixture', type: 'resource',
    owner: 'old_klim', stockpile: { ore: 100.25 }, workers: [], output: {}, security: 30, danger: 1 };
  site.activeConflict = { id: 'attack', active: true, status: 'active', attackers: [{ faction: 'raiders', power: 100 }],
    attackersPower: 100, defendersPower: 0, progress: 20 };
  ops.captureSiteFromConflict(site);
  assert.equal(site.owner, 'raiders'); assert.equal(site.stockpile.ore, 64.25);
  assert.equal(amount(sim, 'ore', 'destroyed'), '36');
  site.activeConflict = { id: 'repelled', active: true, status: 'active', attackers: [{ faction: 'old_klim', power: 10 }],
    attackersPower: 10, defendersPower: 80, progress: 1.8 };
  ops.repelSiteConflict(site);
  assert.equal(site.stockpile.ore, 58.25); assert.equal(amount(sim, 'ore', 'destroyed'), '42');
  state.parties.reform_fixture = { id: 'reform_fixture', kind: 'patrol', faction: 'old_klim', state: 'destroyed',
    destroyed: true, reformAtHour: state.worldHour, homeSiteId: 'settlement', cargo: { ore: 3.125 }, inventory: [],
    actorSnapshots: [actor('old_roster', [{ id: 'water', qty: 2 }])] };
  ops.reformDestroyedParties();
  assert.equal(amount(sim, 'ore', 'destroyed'), '45.125'); assert.equal(amount(sim, 'water', 'destroyed'), '2');
  const afterReform = zeroFlows(sim); ops.reformDestroyedParties(); assert.deepEqual(zeroFlows(sim), afterReform);
  state.parties.deprecated = { id: 'deprecated', kind: 'caravan', faction: 'caravans', inventory: [], cargo: { ore: 2.25 }, actorSnapshots: [] };
  ops.retireWorldCaravans();
  assert.deepEqual(zeroFlows(sim), afterReform, 'Frozen retirement became simulated demand');
  const held = Object.values(state.itemRetirementHoldings).find(row => row.ownerId === 'deprecated' && row.ownerKind === 'partyCargo');
  assert(held); assert.equal(held.status, 'frozen'); assert.equal(held.goods[0].qty, '2.25');
  sim.save(true); assert.deepEqual(zeroFlows(create('lifecycle')), afterReform);

  const legacy = create('legacy'), raw = clone(legacy.state());
  delete raw.itemFlowMetrics;
  raw.worldZones = [zone('legacy_body', [actor('legacy_large', [{ id: 'ore', qty: 20000 }])])];
  fs.writeFileSync(path.join(temporary, 'legacy.json'), JSON.stringify(raw));
  const migrated = create('legacy'), migratedState = migrated.state();
  assert.equal(amount(migrated, 'ore', 'opening'), '20000');
  const actual = migratedState.worldZones.find(row => row.id === 'legacy_body').details.actors[0]
    .inventory.find(row => row.id === 'ore').qty;
  const reserved = Object.values(migratedState.itemRetirementHoldings).flatMap(row => row.goods || [])
    .filter(row => row.id === 'ore').reduce((sum, row) => flows.add(sum, row.qty), '0');
  assert.equal(flows.add(String(actual), reserved), '20000', 'Legacy normalization silently clamped physical goods');
  const head = zeroFlows(migrated); migrated.save(true);
  const resumed = create('legacy'); assert.deepEqual(zeroFlows(resumed), head);
  assert.deepEqual(resumed.state().itemRetirementHoldings, migratedState.itemRetirementHoldings);
}

function naturalRetirement() {
  const sim = create('natural'), state = sim.state();
  const active = sim.upsertWorldZone({ ...zone('natural_source', []), details: { partyEncounter: true,
    actors: [actor('natural_guard', [{ id: 'ore', qty: 4 }], { faction: 'wild', species: 'rat', itemRuntimeRecords: { physical: { id: 'physical' } } })] } });
  const source = active.details.actors[0], epoch = source.monetaryWalletEpoch;
  const input = { actorId: source.id, walletEpoch: epoch, previous: [{ id: 'ore', qty: 4 }], remaining: [],
    sourceId: 'legacy_natural_owned_1', itemRuntimeRecords: { physical: { id: 'physical' } } };
  sim.save(true); const before = clone(state), head = zeroFlows(sim), money = clone(state.monetaryMetrics);
  failWrites = true; assert.throws(() => sim.freezeNaturalCreatureRemovedGoods(input), /snapshot failure/); failWrites = false;
  assert.deepEqual(clone(state), before);
  assert(sim.freezeNaturalCreatureRemovedGoods(input).ok);
  assert.equal(sim.itemRetirementReceipt(input.sourceId).goods[0].qty, '4');
  assert.equal(source.inventory.length, 0); assert.deepEqual(zeroFlows(sim), head); assert.deepEqual(state.monetaryMetrics, money);
  let held = Object.values(state.itemRetirementHoldings).find(row => row.sourceId === input.sourceId);
  assert.equal(held.goods[0].qty, '4'); assert.equal(held.itemRuntimeRecords.physical.id, 'physical');
  assert.equal(sim.freezeNaturalCreatureRemovedGoods(input).changed, false);
  assert.equal(sim.freezeNaturalCreatureRemovedGoods({ ...input, previous: [{ id: 'ore', qty: 7 }] }).ok, false);
  const resumed = create('natural'); assert.deepEqual(resumed.itemRetirementReceipt(input.sourceId), sim.itemRetirementReceipt(input.sourceId));
  assert.equal(resumed.freezeNaturalCreatureRemovedGoods(input).changed, false);
  const view = resumed.itemRetirementReceipt(input.sourceId); view.goods[0].qty = '9';
  assert.equal(resumed.itemRetirementReceipt(input.sourceId).goods[0].qty, '4');
  const next = sim.upsertWorldZone({ ...zone('natural_pending', []), details: { partyEncounter: true,
    actors: [actor('pending_natural', [{ id: 'water', qty: 2 }], { faction: 'wild' })] } }).details.actors[0];
  const marker = { version: 1, source: 'legacy_natural_strip', sourceId: 'pending_legacy_natural_2',
    previous: [{ id: 'water', qty: 2 }], remaining: [], goods: [{ id: 'water', qty: 2 }] };
  assert(sim.syncOnsitePartyActors({ worldZoneId: 'natural_pending', actors: [{ actorId: next.id,
    inventory: [], inventoryVersion: 0, legacyNaturalRetirement: marker }] }));
  assert.equal(sim.itemRetirementReceipt(marker.sourceId).goods[0].qty, '2');
  held = Object.values(state.itemRetirementHoldings).find(row => row.sourceId === marker.sourceId);
  assert.equal(held.goods[0].qty, '2');
}

try {
  decimalCounters(); harvestCraftAndTransfers(); traderCraftRollback(); lossAndSupport(); actorOwnership(); trustedActorProofs(); conflictsReformAndCompatibility(); naturalRetirement();
  console.log('World item flows OK: exact fractional carry, projection/replay/overflow, production funding, finite retail transfers/bootstrap, trade failure rollback, raids/escort/support costs and transfers, canonical actor mirrors/TTL/live-release, restart. Cosmetic loadouts and unproven actor snapshot additions are not issuance.');
} finally {
  failWrites = false;
  const resolved = path.resolve(temporary);
  if (path.dirname(resolved) !== tempParent || !path.basename(resolved).startsWith('roa-world-items-')) throw new Error('Unexpected item test cleanup path');
  fs.rmSync(resolved, { recursive: true, force: true });
}
