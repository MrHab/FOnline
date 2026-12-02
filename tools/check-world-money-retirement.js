'use strict';

const assert = require('node:assert/strict');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const vm = require('node:vm');
const { createRequire } = require('node:module');
const money = require('../src/server/world-money-retirement');
const { createWastelandSimulation } = require('../src/server/wasteland-sim');
const { archiveUnplacedWorldSites } = require('../src/server/authored-world-sites');
const modulePath = path.resolve(__dirname, '../src/server/wasteland-sim.js');
const privateModule = { exports: {} };
const privateSource = fs.readFileSync(modulePath, 'utf8').replace('state: () => state', `state: () => state,
  retirementTestOperations: { retireWorldCaravans, retireHostileWorldParties,
    completeSiteSupportArrival, runSiteProduction, fundWorldTaskCapsRewardFromSite,
    buildPartyClashActors, normalizePartyClashZones }`);
vm.runInThisContext(`(function(require,module,exports,__filename,__dirname){${privateSource}\n})`, {
  filename: modulePath
})(createRequire(modulePath), privateModule, privateModule.exports, modulePath, path.dirname(modulePath));
const clone = value => structuredClone(value);
const actor = (id, silver, extra = {}) => ({ id, hp: 40, maxHp: 40, faction: 'uprava', role: 'guard',
  inventoryVersion: 3, inventory: silver ? [{ id: 'silver', qty: silver }] : [], ...extra });
const zone = (id, actors, extra = {}) => ({ id, status: 'active', kind: 'battle',
  locationId: 'randomAshGrove', createdHour: 0, expiresHour: 1000,
  details: { partyEncounter: true, actors }, ...extra });
const base = () => ({ worldHour: 0, sites: {}, parties: {}, worldZones: [],
  monetaryMetrics: { issued: 0, burned: 0, transferred: 0 } });

// Actual retained cash, epochs and receipts remain distinct over repeated IDs.
{
  const state = base(); state.worldZones = [zone('old', [actor('reused', 30)])];
  const before = money.snapshotOwners(state), oldEpoch = state.worldZones[0].details.actors[0].monetaryWalletEpoch;
  state.worldZones = [];
  assert.equal(money.retireMissingOwners(state, before, { policy: 'freeze', reason: 'revision' }), true);
  assert.equal(state.monetaryLifecycle.holdings[oldEpoch].silver, 30);
  assert.equal(state.monetaryMetrics.transferred, 30); assert.equal(state.monetaryMetrics.burned, 0);
  state.worldZones = [zone('new', [actor('reused', 7)])];
  const next = money.snapshotOwners(state), newEpoch = state.worldZones[0].details.actors[0].monetaryWalletEpoch;
  assert.notEqual(newEpoch, oldEpoch);
  state.worldZones = [];
  money.retireMissingOwners(state, next, { policy: 'burn' });
  money.retireMissingOwners(state, next, { policy: 'burn' });
  assert.equal(state.monetaryMetrics.burned, 7);
  assert.equal(state.monetaryLifecycle.holdings[oldEpoch].silver, 30);
  assert.equal(state.monetaryLifecycle.disposed[newEpoch].silver, 7);
  const restored = clone(state); money.lifecycle(restored);
  assert.deepEqual(restored.monetaryLifecycle, state.monetaryLifecycle);
}

// Final active balance migrates to a surviving party alias; never burn aliases.
{
  const state = base(), live = actor('member', 30), saved = actor('member', 10);
  state.worldZones = [zone('meeting', [live])]; state.parties.p = { id: 'p', actorSnapshots: [saved] };
  const before = money.snapshotOwners(state);
  assert.equal(saved.monetaryWalletEpoch, live.monetaryWalletEpoch);
  state.worldZones = [];
  money.retireMissingOwners(state, before);
  assert.equal(money.inventoryAmount(saved.inventory), 30);
  assert.equal(state.monetaryMetrics.burned, 0);
  assert.deepEqual(state.monetaryLifecycle.holdings, {});
}

// A live old generation is retained until release; a new actor with the same
// authored ID and a different epoch cannot keep that old pocket alive forever.
{
  const state = base(); state.worldZones = [zone('live', [actor('a', 19)])];
  const before = money.snapshotOwners(state), epoch = before[0].epoch;
  state.worldZones = [];
  const snapshots = [{ actorId: 'a', walletEpoch: epoch, inventory: [{ id: 'silver', qty: 19 }], inventoryVersion: 3 }];
  money.retireMissingOwners(state, before, { live: snapshots });
  assert.equal(state.monetaryLifecycle.holdings[epoch].status, 'awaitingLiveRelease');
  assert.equal(state.monetaryMetrics.burned, 0);
  assert.equal(money.settleRetiringOwners(state, snapshots), false);
  assert.equal(money.settleRetiringOwners(state, [{ ...snapshots[0], walletEpoch: 'other-generation' }]), true);
  assert.equal(state.monetaryMetrics.burned, 19);
  assert.equal(money.settleRetiringOwners(state, []), false);
}

// Malformed stored reserves fail closed. Invalid actual source money retains
// its complete raw representation and an unresolved diagnostic, not a fake0.
for (const malformed of [null, [], { holdings: [] }, { holdings: { bad: { silver: -1 } } },
  { nextEpoch: -1 }, { namespace: 'reset-me' }, { quarantine: {} }])
  assert.throws(() => money.lifecycle({ monetaryLifecycle: malformed }), /monetary|wallet|namespace|epoch/);
{
  const state = base(); state.worldZones = [zone('invalid', [actor('unsafe', 0, {
    inventory: [{ id: 'silver', qty: Number.MAX_SAFE_INTEGER + 1 }]
  })])];
  money.snapshotOwners(state);
  assert.equal(state.monetaryLifecycle.quarantine.length, 1);
  assert.equal(state.monetaryLifecycle.quarantine[0].raw.inventory[0].qty, Number.MAX_SAFE_INTEGER + 1);
  assert.equal(state.monetaryLifecycle.quarantine[0].silver, undefined);
  assert(state.monetaryDiagnostics.some(row => row.code === 'invalid_wallet_amount'));
}
// A stale epoch counter cannot recycle a real old holding; overflow rejects
// the complete disposition plan before any purse or receipt is altered.
{
  const state = base(); state.worldZones = [zone('epoch', [actor('epoch_a', 2), actor('epoch_b', 3)])];
  const before = money.snapshotOwners(state);
  state.worldZones = [];
  money.retireMissingOwners(state, before, { live: before.map(row => ({ actorId: row.ownerId,
    walletEpoch: row.epoch, inventory: [{ id: 'silver', qty: row.silver }] })) });
  state.monetaryLifecycle.nextEpoch = 0;
  state.worldZones = [zone('next', [actor('new', 1)])]; money.adoptOwnerEpochs(state);
  assert(!before.some(row => row.epoch === state.worldZones[0].details.actors[0].monetaryWalletEpoch));
  state.worldZones = []; state.monetaryMetrics.burned = Number.MAX_SAFE_INTEGER - 4;
  const old = clone(state);
  assert.throws(() => money.settleRetiringOwners(state, []), /overflow/);
  assert.deepEqual(state, old);
}

// Repeated archive IDs preserve separate real generations, including cargo.
{
  const state = base(), map = { worldRevision: 'kromka-1', nodes: [] };
  state.sites.old = { id: 'old', stockpile: { silver: 11 } };
  state.parties.p = { id: 'p', homeSiteId: 'old', cargo: { silver: 13 } };
  money.adoptOwnerEpochs(state); archiveUnplacedWorldSites(state, map);
  const oldEpoch = state.retiredWorldSites.sites.old.monetaryEpochs.treasury;
  state.sites.old = { id: 'old', stockpile: { silver: 17 } };
  state.parties.p = { id: 'p', homeSiteId: 'old', cargo: { silver: 23 } };
  money.adoptOwnerEpochs(state); archiveUnplacedWorldSites(state, map);
  assert.equal(Object.values(state.retiredWorldSites.sites).reduce((n, row) => n + row.stockpile.silver, 0), 28);
  assert.equal(Object.values(state.retiredWorldSites.parties).reduce((n, row) => n + row.cargo.silver, 0), 36);
  assert.equal(state.retiredWorldSites.sites.old.monetaryEpochs.treasury, oldEpoch);
  assert.equal(archiveUnplacedWorldSites(state, map), false);
  assert.deepEqual(state.monetaryLifecycle.holdings, {});
}

const parent = fs.realpathSync(os.tmpdir()), directory = fs.mkdtempSync(path.join(parent, 'roa-money-retirement-'));
try {
  let live = [], liveReads = 0;
  const map = { worldRevision: 'legacy', nodes: [], cells: {}, grid: { cols: 1, rows: 1, cellPoints: 1, cellKm: 10 } };
  function create(file, initial) {
    if (initial) fs.writeFileSync(file, JSON.stringify(initial));
    return privateModule.exports.createWastelandSimulation({ stateFile: file, getGlobalMap: () => map, worldSimulationConfig: {},
      sharedRewardMarket: true, getLiveMonetaryActors: () => { liveReads++; return live; }, itemIds: new Set(['silver', 'water', 'scrap']),
      economyRecipes: { scrap: { inputs: { silver: 2 }, outputQty: 1 } } });
  }
  {
    const sim = create(path.join(directory, 'pve-marker.json'));
    const marker = require('../src/server/pve-areas').pveAreaZone({ id: 'testDepot', locationId: 'settlement' });
    sim.upsertWorldZone(marker);
    const reads = liveReads, metrics = clone(sim.state().monetaryMetrics);
    const refreshed = sim.upsertWorldZone({ ...marker, title: 'Updated depot', expiresHour: 123 });
    assert.equal(refreshed.title, 'Updated depot');
    assert.equal(refreshed.expiresHour, 123);
    assert.equal(liveReads, reads, 'Refreshing a map marker enumerated live inventories');
    assert.deepEqual(sim.state().monetaryMetrics, metrics);
    sim.upsertWorldZone({ ...marker, details: { ...marker.details, actors: [actor('depot_guard', 17)] } });
    const before = sim.state().monetaryMetrics.burned;
    sim.upsertWorldZone({ ...marker, details: { ...marker.details, actors: [] } });
    assert.equal(sim.state().monetaryMetrics.burned - before, 17, 'Removing a marker actor bypassed wallet retirement');
  }
  // Retiring a legacy party and its scene is one graph removal: its shared
  // guard purse is frozen once along with actual party inventory/cargo.
  for (const kind of ['caravan', 'raider']) {
    const sim = create(path.join(directory, `party_${kind}.json`)), state = sim.state();
    state.parties.legacy_party = { id: 'legacy_party', kind, inventory: [{ id: 'silver', qty: 11 }],
      cargo: { silver: 13 }, actorSnapshots: [actor('legacy_guard', 17)] };
    sim.upsertWorldZone(zone('legacy_scene', [actor('legacy_guard', 17)], {
      kind: kind === 'caravan' ? 'caravan_battle' : 'battle', partyId: 'legacy_party'
    }));
    const operations = sim.retirementTestOperations;
    assert.equal(kind === 'caravan' ? operations.retireWorldCaravans() : operations.retireHostileWorldParties(), true);
    assert.equal(state.parties.legacy_party, undefined);
    assert.equal(state.worldZones.some(row => row.id === 'legacy_scene'), false);
    assert.equal(Object.values(state.monetaryLifecycle.holdings).reduce((sum, row) => sum + row.silver, 0), 41);
    assert.equal(state.monetaryMetrics.burned, 0);
    assert.equal(state.monetaryMetrics.transferred, 41);
    if (kind === 'caravan') operations.retireWorldCaravans(); else operations.retireHostileWorldParties();
    assert.equal(state.monetaryMetrics.transferred, 41);
  }
  // Arrival transfers only delivered cargo. The retired transport's distinct
  // remaining purse/snapshots are disposed, and histories are never owners.
  {
    const sim = create(path.join(directory, 'support.json')), state = sim.state(), operations = sim.retirementTestOperations;
    sim.upsertSite({ id: 'support_site', stockpile: { silver: 0 } });
    const party = { id: 'support_party', kind: 'support', supportSiteId: 'support_site',
      inventory: [{ id: 'silver', qty: 13 }], cargo: { silver: 11 },
      actorSnapshots: [actor('support_guard', 7)] };
    state.parties[party.id] = party;
    assert.equal(operations.completeSiteSupportArrival(party, state.sites.support_site), true);
    assert.equal(state.sites.support_site.stockpile.silver, 11);
    assert.equal(state.sites.support_site.supportDispatch.cargo.silver, 11);
    assert.equal(state.monetaryMetrics.transferred, 11); assert.equal(state.monetaryMetrics.burned, 20);
    assert.equal(operations.completeSiteSupportArrival(party, state.sites.support_site), false);
    const stock = { silver: 10, scrap: 0 };
    assert.deepEqual(operations.runSiteProduction(stock, { scrap: 3 }, 1, 1), {});
    assert.deepEqual(stock, { silver: 10, scrap: 0 });
  }
  // Real clash builders spread actor objects several times. Private seed
  // provenance survives those spreads, but never becomes persisted mint data.
  {
    const sim = create(path.join(directory, 'clash_seed.json')), state = sim.state();
    const left = { id: 'clash_left', kind: 'patrol', faction: 'uprava', members: 2, strength: 40,
      homeSiteId: 'settlement', inventory: [], cargo: {}, actorSnapshots: [] };
    const right = { ...left, id: 'clash_right', faction: 'contour' };
    state.parties[left.id] = left; state.parties[right.id] = right;
    const actors = sim.retirementTestOperations.buildPartyClashActors(left, right, null, []);
    const actual = actors.reduce((sum, row) => sum + money.inventoryAmount(row.inventory), 0);
    assert(actual > 0);
    const before = state.monetaryMetrics.issued;
    sim.upsertWorldZone(zone('clash_seed', actors, { partyId: left.id, threatPartyId: right.id }));
    assert.equal(state.monetaryMetrics.issued - before, actual);
    const epoch = state.worldZones.find(row => row.id === 'clash_seed').details.actors[0].monetaryWalletEpoch;
    sim.save(true);
    const restored = create(path.join(directory, 'clash_seed.json'));
    assert.equal(restored.state().monetaryMetrics.issued, state.monetaryMetrics.issued);
    assert.equal(restored.state().worldZones.find(row => row.id === 'clash_seed').details.actors[0].monetaryWalletEpoch, epoch);
  }
  // Compatibility caps freeze discarded zones. Every actual survivor pocket
  // stays in the party roster; the scene's presentation cap cannot drop cash.
  {
    const file = path.join(directory, 'normalize.json'), input = base();
    input.schema = 'realm.wastelandSim.v2'; input.worldRevision = 'legacy';
    input.worldZones = Array.from({ length: 81 }, (_, i) => zone(`saved_${i}`, [actor(`member_${i}`, 1)]));
    input.parties.p = { id: 'p', kind: 'patrol', actorSnapshots: Array.from({ length: 20 }, (_, i) => actor(`p_${i}`, 1)) };
    const sim = create(file, input), state = sim.state();
    assert.equal(state.parties.p.actorSnapshots.length, 20);
    assert.equal(Object.values(state.monetaryLifecycle.holdings).reduce((sum, row) => sum + row.silver, 0), 1);
    assert.equal(state.monetaryMetrics.transferred, 1); assert.equal(state.monetaryMetrics.burned, 0);
    sim.save(true);
    const restart = create(file), restored = restart.state();
    assert.equal(restored.parties.p.actorSnapshots.length, 20);
    assert.equal(Object.values(restored.monetaryLifecycle.holdings).reduce((sum, row) => sum + row.silver, 0), 1);
    assert.equal(restored.monetaryMetrics.transferred, 1);
  }
  // Real module zone removal protects a live purse. Final snapshot + proof
  // commits its exact burn once, then retiring an empty alias adds nothing.
  {
    const file = path.join(directory, 'live.json'), sim = create(file), state = sim.state();
    const z = sim.upsertWorldZone(zone('observed', [actor('observed_actor', 30)]));
    const epoch = z.details.actors[0].monetaryWalletEpoch;
    live = [{ actorId: 'observed_actor', walletEpoch: epoch, inventoryVersion: 3,
      inventory: [{ id: 'silver', qty: 30 }] }];
    assert.equal(sim.removeWorldZone(z.id), true);
    assert.equal(state.monetaryLifecycle.holdings[epoch].silver, 30);
    assert.equal(state.monetaryMetrics.burned, 0);
    const proof = { id: 'retiring_death', silver: 30, reason: 'reward_conversion', walletEpoch: epoch };
    assert.equal(sim.syncRetiringMonetaryActors([{ ...live[0], inventory: [], monetaryBurnProof: proof }]), true);
    assert.equal(sim.monetaryBurnReceipt(proof.id).walletEpoch, epoch);
    assert.equal(state.monetaryMetrics.burned, 30);
    live = []; assert.equal(sim.settleRetiringMonetaryOwners(), true);
    assert.equal(state.monetaryMetrics.burned, 30);
    sim.save(true); const restart = create(file);
    assert.equal(restart.state().monetaryMetrics.burned, 30);
    assert.equal(restart.settleRetiringMonetaryOwners(), false);
  }
  // Reused actor IDs are new generations; an explicitly retired old purse is
  // rejected, and commodity paths cannot mutate real currency.
  {
    const file = path.join(directory, 'guards.json'), sim = create(file), state = sim.state();
    const old = sim.upsertWorldZone(zone('old', [actor('guard', 9)]));
    const epoch = old.details.actors[0].monetaryWalletEpoch;
    sim.removeWorldZone(old.id);
    const next = sim.upsertWorldZone(zone('new', [actor('guard', 7)]));
    assert.notEqual(next.details.actors[0].monetaryWalletEpoch, epoch);
    const beforeBurn = state.monetaryMetrics.burned;
    sim.syncOnsitePartyActors({ worldZoneId: next.id, actors: [{ actorId: 'guard', walletEpoch: epoch,
      inventoryVersion: 3, inventory: [], hp: 0, dead: true }] });
    assert.equal(money.inventoryAmount(next.details.actors[0].inventory), 7);
    assert.equal(next.details.actors[0].dead, false);
    assert.equal(state.monetaryMetrics.burned, beforeBurn);
    assert.throws(() => sim.upsertWorldZone(zone('forbidden', [actor('guard', 9, { monetaryWalletEpoch: epoch })])), /retired wallet generation/);
    const issued = state.monetaryMetrics.issued;
    sim.upsertSite({ id: 'guard_site', type: 'resource', stockpile: { silver: 10 }, output: { silver: 20 } });
    assert.equal(state.monetaryMetrics.issued, issued + 10);
    sim.upsertSite({ id: 'guard_site', stockpile: { silver: 10 } });
    assert.equal(state.monetaryMetrics.issued, issued + 10);
    assert.equal(sim.performVisibleSiteWork('guard_site', { kind: 'harvest' }).error, 'currency_not_goods');
    assert.equal(sim.receiveTraderStock('none', [{ id: 'silver', qty: 5 }]).error, 'currency_not_goods');
    assert.equal(sim.consumeTraderStock('none', [{ id: 'silver', qty: 5 }]).error, 'currency_not_goods');
    assert.throws(() => sim.upsertSite({ id: 'guard_site', stockpile: { silver: -1 } }), /explicit admin currency/);
    assert.equal(state.sites.guard_site.stockpile.silver, 10);
    sim.upsertSite({ id: 'guard_site', stockpile: { silver: 4 } });
    assert.equal(state.monetaryMetrics.burned, 15);
    const overflow = sim.upsertWorldZone(zone('overflow', [actor('overflow_actor', 9)]));
    const burned = Number.MAX_SAFE_INTEGER - 5;
    state.monetaryMetrics.burned = burned;
    assert.throws(() => sim.removeWorldZone(overflow.id), /counter overflow/);
    assert.equal(state.worldZones.some(row => row.id === overflow.id), true);
    assert.equal(money.inventoryAmount(state.worldZones.find(row => row.id === overflow.id).details.actors[0].inventory), 9);
    assert.equal(state.monetaryMetrics.burned, burned);
  }
} finally {
  const resolved = fs.realpathSync(directory);
  assert.equal(path.dirname(resolved), parent); assert(path.basename(resolved).startsWith('roa-money-retirement-'));
  fs.rmSync(resolved, { recursive: true, force: true });
}
console.log('World money retirement OK: actual frozen custody, runtime burns once, live release/proof, generations, aliases, normalization caps/restart, archive generations, invalid raw quarantine and cash commodity/admin guards.');
