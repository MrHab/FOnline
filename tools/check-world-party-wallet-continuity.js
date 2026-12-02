'use strict';

const assert = require('node:assert/strict');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const vm = require('node:vm');
const { createRequire } = require('node:module');
const money = require('../src/server/world-money-retirement');
const modulePath = path.resolve(__dirname, '../src/server/wasteland-sim.js');
const loaded = { exports: {} };
// Expose production operations whose normal caller is the world tick; all
// business rules, actor factories, receipts and persistence remain real.
const source = fs.readFileSync(modulePath, 'utf8').replace('state: () => state', `state: () => state,
  continuityOperations: { createPartyClashZone, joinPartyToActiveBattle, normalizePartyClashZones,
    reformDestroyedParties, destroyWorldParty, expireWorldTasks, cleanupFinishedTransientWorldZones,
    beginPartyOnsiteVisit }`);
vm.runInThisContext(`(function(require,module,exports,__filename,__dirname){${source}\n})`, {
  filename: modulePath
})(createRequire(modulePath), loaded, loaded.exports, modulePath, path.dirname(modulePath));
const clone = value => structuredClone(value);
const silver = actor => money.inventoryAmount(actor.inventory);
const purse = amount => amount ? [{ id: 'silver', qty: amount }] : [];
const map = { worldRevision: 'legacy', width: 1200, height: 1200, nodes: [], cells: {},
  grid: { cols: 40, rows: 40, cellPoints: 30, cellKm: 10 } };
const parent = fs.realpathSync(os.tmpdir());
const directory = fs.mkdtempSync(path.join(parent, 'roa-party-wallet-continuity-'));
let live = [];
function create(name, options = {}) {
  return loaded.exports.createWastelandSimulation({ stateFile: path.join(directory, `${name}.json`),
    getGlobalMap: () => map, worldSimulationConfig: {}, sharedRewardMarket: true,
    getLiveMonetaryActors: () => live, itemIds: new Set(['silver', 'water', 'scrap']), ...options });
}
function party(sim, id, faction = 'old_klim', extra = {}) {
  const row = { id, name: id, kind: 'patrol', faction, members: 3, strength: 40, state: 'moving',
    x: 1000, y: 1000, inventory: [], cargo: {}, actorSnapshots: [], homeSiteId: 'settlement',
    dynamic: true, respawnDisabled: true, ...extra };
  sim.state().parties[id] = row;
  return row;
}
function cashSnapshot(actor, next) {
  return { actorId: actor.id, monetaryWalletEpoch: actor.monetaryWalletEpoch,
    inventory: purse(next), inventoryVersion: actor.inventoryVersion };
}
function spend(sim, actors, nextAmounts) {
  const snapshots = actors.map((actor, index) => cashSnapshot(actor, nextAmounts[index]));
  const ids = new Set(actors.map(actor => actor.id));
  const zone = sim.state().worldZones.find(row => (row.details?.actors || []).some(actor => ids.has(actor.id)));
  assert(zone);
  // Simulate an already authorized cash expenditure reported by the server;
  // this test exercises returning the exact resulting wallets, not new NPC loot.
  assert.equal(zone.details.simBattle
    ? sim.syncBattleZoneActors({ worldZoneId: zone.id, actors: snapshots })
    : sim.syncOnsitePartyActors({ worldZoneId: zone.id, actors: snapshots }), true);
  return zone.details.actors.filter(actor => ids.has(actor.id));
}
function walletState(actors) {
  return actors.map(actor => [actor.id, actor.monetaryWalletEpoch, silver(actor)]).sort((a, b) => a[0].localeCompare(b[0]));
}
try {
  // Actual server battle completion keeps every surviving pocket, including
  // zero cash, and never fills a dead slot from the next encounter template.
  {
    const sim = create('victory'), winner = party(sim, 'winner', 'raiders'), loser = party(sim, 'loser', 'old_klim');
    const zone = sim.continuityOperations.createPartyClashZone(winner, loser);
    assert(zone && !zone.siteId);
    let winningActors = zone.details.actors.filter(actor => actor.sourcePartyId === winner.id);
    assert.equal(winningActors.length, 3);
    winningActors = spend(sim, winningActors, [0, 1, 2]);
    const surviving = winningActors.slice(0, 2), expected = walletState(surviving);
    const issued = sim.state().monetaryMetrics.issued;
    assert.equal(sim.syncBattleZoneActors({ worldZoneId: zone.id, actors: zone.details.actors.map(actor => ({
      actorId: actor.id, monetaryWalletEpoch: actor.monetaryWalletEpoch,
      hp: actor.sourcePartyId === winner.id && actor.id !== winningActors[2].id ? actor.hp : 0,
      dead: actor.sourcePartyId !== winner.id || actor.id === winningActors[2].id
    })) }), true);
    assert.equal(zone.status, 'resolved'); assert.equal(winner.destroyed, undefined);
    assert.equal(winner.actorRosterVersion, 1); assert.deepEqual(walletState(winner.actorSnapshots), expected);
    assert.equal(sim.syncBattleZoneActors({ worldZoneId: zone.id, actors: [] }), false);
    const beforeRemoval = sim.state().monetaryMetrics.burned;
    const removedCash = zone.details.actors.filter(actor => actor.dead).reduce((sum, actor) => sum + silver(actor), 0);
    assert.equal(sim.removeWorldZone(zone.id), true);
    assert.equal(sim.state().monetaryMetrics.burned - beforeRemoval, removedCash);
    sim.save(true);
    const restored = create('victory'), restoredWinner = restored.state().parties.winner;
    assert.deepEqual(walletState(restoredWinner.actorSnapshots), expected);
    const entry = restored.beginPartyEncounterZone({ partyId: winner.id }); assert.equal(entry.ok, true);
    assert.deepEqual(walletState(entry.zone.details.actors), expected);
    assert.equal(entry.zone.details.actors.length, 2);
    assert.equal(restored.state().monetaryMetrics.issued, issued);
    assert.equal(restored.finishPartyEncounterZone({ worldZoneId: entry.zone.id }).ok, true);
    assert.equal(restored.beginPartyEncounterZone({ partyId: winner.id }).ok, true);
    assert.equal(restored.state().monetaryMetrics.issued, issued);
  }
  // Radius invalidation returns both participants, using exact legacy factory
  // IDs when an older saved battle has no sourcePartyId.
  {
    const sim = create('radius'), left = party(sim, 'radius_left'), right = party(sim, 'radius_right', 'raiders');
    const zone = sim.continuityOperations.createPartyClashZone(left, right);
    spend(sim, zone.details.actors, zone.details.actors.map((_, index) => index));
    const leftExpected = walletState(zone.details.actors.filter(actor => actor.sourcePartyId === left.id));
    const rightExpected = walletState(zone.details.actors.filter(actor => actor.sourcePartyId === right.id));
    for (const actor of zone.details.actors) delete actor.sourcePartyId;
    right.x += 100;
    const heads = clone(sim.state().monetaryMetrics);
    assert.equal(sim.continuityOperations.normalizePartyClashZones(), true);
    assert.equal(zone.details.invalidatedByRadius, true);
    assert.deepEqual(walletState(left.actorSnapshots), leftExpected);
    assert.deepEqual(walletState(right.actorSnapshots), rightExpected);
    assert.equal(sim.continuityOperations.normalizePartyClashZones(), false);
    sim.continuityOperations.cleanupFinishedTransientWorldZones();
    assert.deepEqual(sim.state().monetaryMetrics, heads);
    sim.save(true);
    const restarted = create('radius');
    assert.deepEqual(walletState(restarted.beginPartyEncounterZone({ partyId: left.id }).zone.details.actors), leftExpected);
    assert.deepEqual(walletState(restarted.beginPartyEncounterZone({ partyId: right.id }).zone.details.actors), rightExpected);
    assert.deepEqual(restarted.state().monetaryMetrics, heads);
  }
  // An actual late battle entrant issues first wallets exactly once. A
  // previously materialized roster larger than16 survives display admission.
  {
    const sim = create('joined'), left = party(sim, 'join_left'), right = party(sim, 'join_right', 'raiders');
    const zone = sim.continuityOperations.createPartyClashZone(left, right);
    const joined = party(sim, 'join_new');
    const issued = sim.state().monetaryMetrics.issued;
    assert.equal(sim.continuityOperations.joinPartyToActiveBattle(joined, zone), true);
    const joinedActors = zone.details.actors.filter(actor => actor.sourcePartyId === joined.id);
    const joinedCash = joinedActors.reduce((sum, actor) => sum + silver(actor), 0);
    assert(joinedCash > 0); assert.equal(sim.state().monetaryMetrics.issued - issued, joinedCash);
    assert(joinedActors.every(actor => money.validEpoch(actor.monetaryWalletEpoch)));
    assert.equal(sim.continuityOperations.joinPartyToActiveBattle(joined, zone), false);
    const big = party(sim, 'join_big', 'old_klim', { members: 30, actorRosterVersion: 1 });
    const holders = sim.upsertWorldZone({ id: 'big_roster_seed', kind: 'visit', locationId: 'randomAshGrove',
      x: 1000, y: 1000, expiresHour: 1000, details: { partyEncounter: true, actors: Array.from({ length: 30 }, (_, index) => ({
        id: `big_saved_${index}`, sourcePartyId: big.id, hp: 40, maxHp: 40, faction: big.faction,
        inventory: purse(index), inventoryVersion: 3
      })) } });
    big.actorSnapshots = clone(holders.details.actors);
    sim.removeWorldZone(holders.id);
    const expected = walletState(big.actorSnapshots), beforeJoin = clone(sim.state().monetaryMetrics);
    assert.equal(sim.continuityOperations.joinPartyToActiveBattle(big, zone), true);
    assert(zone.details.actors.length <= 24);
    assert.equal(zone.details.actors.filter(actor => actor.sourcePartyId === big.id).length, 15);
    assert.deepEqual(sim.state().monetaryMetrics, beforeJoin);
    sim.syncBattleZoneActors({ worldZoneId: zone.id, actors: zone.details.actors.filter(actor => actor.sourcePartyId === right.id)
      .map(actor => ({ actorId: actor.id, monetaryWalletEpoch: actor.monetaryWalletEpoch, hp: 0, dead: true })) });
    assert.equal(big.actorRosterVersion, 1); assert.equal(big.actorSnapshots.length, 30);
    assert.deepEqual(walletState(big.actorSnapshots), expected);
    assert.deepEqual(walletState(joined.actorSnapshots), walletState(joinedActors));
    sim.save(true);
    const restart = create('joined');
    assert.equal(restart.state().parties.join_big.actorSnapshots.length, 30);
    assert.deepEqual(walletState(restart.state().parties.join_big.actorSnapshots), expected);
    const after = clone(restart.state().monetaryMetrics);
    const reentry = restart.beginPartyEncounterZone({ partyId: big.id }).zone;
    assert.equal(reentry.details.actors.length, 24);
    assert(reentry.details.actors.every(actor => expected.some(row => row[0] === actor.id
      && row[1] === actor.monetaryWalletEpoch && row[2] === silver(actor))));
    restart.finishPartyEncounterZone({ worldZoneId: reentry.id });
    assert.deepEqual(walletState(restart.state().parties.join_big.actorSnapshots), expected);
    assert.deepEqual(restart.state().monetaryMetrics, after);
  }
  // A killed merchant is not restored by lookup or reentry with surviving
  // guards. Explicit destroyed-party reform starts a fresh roster generation.
  {
    const sim = create('merchant'), caravan = party(sim, 'merchant_party', 'caravans', { kind: 'caravan' });
    const entry = sim.beginPartyEncounterZone({ partyId: caravan.id }); assert.equal(entry.ok, true);
    const merchant = entry.zone.details.actors.find(actor => actor.role === 'merchant'); assert(merchant);
    const oldEpoch = merchant.monetaryWalletEpoch;
    sim.finishPartyEncounterZone({ worldZoneId: entry.zone.id, actors: [{ actorId: merchant.id,
      monetaryWalletEpoch: oldEpoch, hp: 0, dead: true }] });
    assert(!caravan.actorSnapshots.some(actor => actor.role === 'merchant'));
    const issued = sim.state().monetaryMetrics.issued;
    const returnEntry = sim.beginPartyEncounterZone({ partyId: caravan.id }); assert.equal(returnEntry.ok, true);
    returnEntry.zone.details.simBattle = true; returnEntry.zone.kind = 'caravan';
    sim.activeBattleZoneForRoom(returnEntry.zone.roomId);
    assert(!returnEntry.zone.details.actors.some(actor => actor.role === 'merchant'));
    assert.equal(sim.state().monetaryMetrics.issued, issued);
    const fresh = party(sim, 'reform_party', 'old_klim', { dynamic: false, respawnDisabled: false, respawnHours: 1 });
    const freshEntry = sim.beginPartyEncounterZone({ partyId: fresh.id });
    sim.finishPartyEncounterZone({ worldZoneId: freshEntry.zone.id });
    const old = walletState(fresh.actorSnapshots);
    sim.continuityOperations.destroyWorldParty(fresh); sim.removeWorldZone(freshEntry.zone.id);
    sim.state().worldHour = fresh.reformAtHour + 1;
    sim.continuityOperations.reformDestroyedParties();
    assert.equal(fresh.actorRosterVersion, 0); assert.deepEqual(fresh.actorSnapshots, []);
    const newborn = sim.beginPartyEncounterZone({ partyId: fresh.id }).zone.details.actors;
    assert(newborn.every(actor => !old.some(row => row[1] === actor.monetaryWalletEpoch)));
    assert(newborn.every(actor => silver(actor) > 0));
  }
  // TTL is another physical return path. Expiry snapshots the party before
  // removing its scene, so movement's later release cannot lose the purses.
  {
    const sim = create('ttl'), p = party(sim, 'ttl_party');
    const entry = sim.beginPartyEncounterZone({ partyId: p.id });
    spend(sim, entry.zone.details.actors, [0, 1, 2]);
    const expected = walletState(entry.zone.details.actors), heads = clone(sim.state().monetaryMetrics);
    sim.state().worldHour = entry.zone.expiresHour + 1;
    sim.continuityOperations.expireWorldTasks();
    assert.equal(p.state, 'moving'); assert.equal(p.actorRosterVersion, 1);
    assert.deepEqual(walletState(p.actorSnapshots), expected);
    assert(!sim.state().worldZones.some(zone => zone.id === entry.zone.id));
    assert.deepEqual(sim.state().monetaryMetrics, heads);
    sim.save(true);
    const restarted = create('ttl');
    assert.deepEqual(walletState(restarted.beginPartyEncounterZone({ partyId: p.id }).zone.details.actors), expected);
    assert.deepEqual(restarted.state().monetaryMetrics, heads);
  }
  // Site return saves only that party's NPCs, rather than attaching every
  // friendly faction defender to its mobile roster.
  {
    const sim = create('onsite');
    sim.upsertSite({ id: 'visited_site', type: 'pointOfInterest', locationId: 'randomAshGrove',
      owner: 'old_klim', x: 1000, y: 1000, stockpile: { silver: 0 } });
    const p = party(sim, 'onsite_party');
    const zone = sim.continuityOperations.beginPartyOnsiteVisit(p, sim.state().sites.visited_site);
    assert(zone && zone.details.onsiteParty);
    spend(sim, zone.details.actors, zone.details.actors.map((_, index) => index));
    const expected = walletState(zone.details.actors), heads = clone(sim.state().monetaryMetrics);
    const result = sim.completeOnsitePartyDeparture({ worldZoneId: zone.id });
    assert.equal(result.ok, true); assert.deepEqual(walletState(p.actorSnapshots), expected);
    const next = sim.continuityOperations.beginPartyOnsiteVisit(p, sim.state().sites.visited_site);
    assert(next); assert.deepEqual(walletState(next.details.actors), expected);
    assert.deepEqual(sim.state().monetaryMetrics, heads);
  }
  // Party sides can be swapped by site affiliation. Site defenders remain
  // site-owned and do not join the winning party's exact-generation roster.
  {
    const sim = create('site_sides');
    sim.upsertSite({ id: 'clash_site', type: 'outpost', locationId: 'randomAshGrove', owner: 'old_klim',
      x: 1000, y: 1000, security: 40, stockpile: { silver: 0 } });
    const attacker = party(sim, 'site_attacker', 'raiders'), defender = party(sim, 'site_defender');
    const zone = sim.continuityOperations.createPartyClashZone(attacker, defender);
    assert.equal(zone.details.siteId, 'clash_site'); assert.equal(zone.details.partySides[attacker.id], 'attacker');
    assert.equal(zone.details.partySides[defender.id], 'defender');
    const defenders = zone.details.actors.filter(actor => actor.sourcePartyId === defender.id);
    const expected = walletState(spend(sim, defenders, [0, 1, 2]));
    assert(zone.details.actors.some(actor => !actor.sourcePartyId));
    const heads = clone(sim.state().monetaryMetrics);
    sim.syncBattleZoneActors({ worldZoneId: zone.id, actors: zone.details.actors.filter(actor => actor.sourcePartyId === attacker.id)
      .map(actor => ({ actorId: actor.id, monetaryWalletEpoch: actor.monetaryWalletEpoch, hp: 0, dead: true })) });
    assert.equal(attacker.destroyed, true); assert.equal(defender.destroyed, undefined);
    assert.deepEqual(walletState(defender.actorSnapshots), expected);
    assert.equal(defender.actorSnapshots.length, 3); assert.deepEqual(sim.state().monetaryMetrics, heads);
  }
  // A stale generation cannot kill a current survivor. A valid death proof
  // is bound to its epoch, saved once, and cannot resurrect a refunded slot.
  {
    const sim = create('proof'), left = party(sim, 'proof_left'), right = party(sim, 'proof_right', 'raiders');
    const zone = sim.continuityOperations.createPartyClashZone(left, right);
    const target = zone.details.actors.find(actor => actor.sourcePartyId === left.id), amount = silver(target);
    sim.syncBattleZoneActors({ worldZoneId: zone.id, actors: [{ actorId: target.id,
      monetaryWalletEpoch: 'old_generation', hp: 0, dead: true, inventory: [], inventoryVersion: 3 }] });
    assert.equal(zone.details.actors.find(actor => actor.id === target.id).dead, false);
    const proof = { id: 'continuity_death', reason: 'reward_conversion', silver: amount, walletEpoch: target.monetaryWalletEpoch };
    const snapshots = [{ actorId: target.id, monetaryWalletEpoch: target.monetaryWalletEpoch,
      hp: 0, dead: true, inventory: [], inventoryVersion: 3, monetaryBurnProof: proof }];
    const before = sim.state().monetaryMetrics.burned;
    sim.syncBattleZoneActors({ worldZoneId: zone.id, actors: snapshots });
    assert.equal(sim.state().monetaryMetrics.burned - before, amount);
    assert.equal(sim.monetaryBurnReceipt(proof.id).walletEpoch, target.monetaryWalletEpoch);
    sim.syncBattleZoneActors({ worldZoneId: zone.id, actors: snapshots });
    assert.equal(sim.state().monetaryMetrics.burned - before, amount);
    right.x += 100; sim.continuityOperations.normalizePartyClashZones();
    assert(!left.actorSnapshots.some(actor => actor.id === target.id));
    sim.save(true); const restored = create('proof');
    const entry = restored.beginPartyEncounterZone({ partyId: left.id });
    assert(entry.ok); assert(!entry.zone.details.actors.some(actor => actor.id === target.id));
    assert.equal(restored.state().monetaryMetrics.burned - before, amount);
  }
  // Ambiguous legacy factory IDs are never assigned by faction. The old
  // scene retains actual cash and blocks reentry until ownership is resolved.
  {
    const sim = create('ambiguous'), left = party(sim, 'ambiguous', 'caravans', { kind: 'caravan' });
    const right = party(sim, 'ambiguous_guard', 'raiders', { x: 1100 });
    const zone = sim.upsertWorldZone({ id: 'ambiguous_scene', kind: 'battle', sourceType: 'party_clash',
      partyId: left.id, threatPartyId: right.id, x: 1050, y: 1000, locationId: 'randomAshGrove', expiresHour: 1000,
      details: { simBattle: true, actors: [{ id: 'ambiguous_guard_0', hp: 40, maxHp: 40,
        faction: 'raiders', inventory: purse(9), inventoryVersion: 3 }] } });
    left.state = right.state = 'engaged'; left.engagedZoneId = right.engagedZoneId = zone.id;
    const heads = clone(sim.state().monetaryMetrics);
    assert.equal(sim.continuityOperations.normalizePartyClashZones(), true);
    assert.equal(zone.details.monetaryPartyOwnershipUnresolved, true);
    assert.equal(left.actorSnapshots.length, 0); assert.equal(right.actorSnapshots.length, 0);
    sim.continuityOperations.cleanupFinishedTransientWorldZones();
    assert(sim.state().worldZones.some(row => row.id === zone.id));
    assert.equal(silver(zone.details.actors[0]), 9); assert.deepEqual(sim.state().monetaryMetrics, heads);
    assert.equal(sim.beginPartyEncounterZone({ partyId: right.id }).error, 'party_actor_ownership_unresolved');
    sim.save(true); const restart = create('ambiguous');
    assert.equal(silver(restart.state().worldZones.find(row => row.id === zone.id).details.actors[0]), 9);
    assert.deepEqual(restart.state().monetaryMetrics, heads);
  }
} finally {
  live = [];
  const resolved = fs.realpathSync(directory);
  assert.equal(path.dirname(resolved), parent); assert(path.basename(resolved).startsWith('roa-party-wallet-continuity-'));
  fs.rmSync(resolved, { recursive: true, force: true });
}
console.log('World party wallet continuity OK: battle winners/joined/radius/TTL/onsite/site side swap, all survivors/restart/reentry, bounded display admission, no dead-slot or merchant refill, explicit reform epochs, strict/replayed death proof and retained ambiguous legacy ownership.');
