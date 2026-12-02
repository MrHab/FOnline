'use strict';

const assert = require('node:assert/strict');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const vm = require('node:vm');
const { createRequire } = require('node:module');
const money = require('../src/server/world-money-retirement');
const { collectMonetaryCustody } = require('../src/server/monetary-custody');
const modulePath = path.resolve(__dirname, '../src/server/wasteland-sim.js'), loaded = { exports: {} };
// Exercise actual factories normally called by the simulation tick. Only their
// visibility changes; normalization, money accounting and persistence stay real.
const source = fs.readFileSync(modulePath, 'utf8').replace('state: () => state', `state: () => state,
  identityOperations: { siteDefenderActors, siteAttackerActors, createPartyClashZone,
    partyActorMembership, beginPartyOnsiteVisit, expireWorldTasks, cleanupFinishedTransientWorldZones,
    joinPartyToActiveBattle }`);
vm.runInThisContext(`(function(require,module,exports,__filename,__dirname){${source}\n})`, {
  filename: modulePath
})(createRequire(modulePath), loaded, loaded.exports, modulePath, path.dirname(modulePath));
const map = { worldRevision: 'legacy', width: 1200, height: 1200, nodes: [], cells: {},
  grid: { cols: 40, rows: 40, cellPoints: 30, cellKm: 10 } };
const parent = fs.realpathSync(os.tmpdir()), directory = fs.mkdtempSync(path.join(parent, 'roa-long-party-wallet-'));
function create(name) {
  return loaded.exports.createWastelandSimulation({ stateFile: path.join(directory, `${name}.json`),
    sharedRewardMarket: true, worldSimulationConfig: {}, getGlobalMap: () => map });
}
function party(sim, id, kind = 'patrol', extra = {}) {
  const row = { id, kind, faction: kind === 'raider' ? 'raiders' : kind === 'caravan' ? 'caravans' : 'old_klim',
    state: 'moving', members: 4, strength: 40, x: 1000, y: 1000, inventory: [], cargo: {}, actorSnapshots: [],
    dynamic: true, respawnDisabled: true, ...extra };
  sim.state().parties[id] = row;
  return row;
}
function walletState(actors) {
  return actors.map(actor => [actor.id, actor.monetaryWalletEpoch, money.inventoryAmount(actor.inventory)])
    .sort((a, b) => a[0].localeCompare(b[0]));
}
function unique(actors) {
  assert.equal(new Set(actors.map(actor => actor.id)).size, actors.length);
  assert(actors.every(actor => /^[a-zA-Z0-9_-]{1,64}$/.test(actor.id)));
}
function exactIssuance(sim, actors, previous) {
  const physical = actors.reduce((sum, actor) => sum + money.inventoryAmount(actor.inventory), 0);
  assert.equal(sim.state().monetaryMetrics.issued - previous, physical,
    'Every genuinely inserted generation counts its seed once');
  const custody = collectMonetaryCustody({ world: sim.state(), now: 1, accountMarksEnabled: false,
    isNaturalCreature: () => false }).byCustody.npcWallets.total;
  assert.equal(custody, physical);
}
try {
  // The original production failure: a valid64-character ID discarded every
  // member suffix. Also cover guards/merchant/hostile slots and deterministic
  // generation IDs across separate worlds, without renaming parent identities.
  for (const kind of ['patrol', 'caravan', 'raider']) {
    const id = `support_${'s'.repeat(55)}${kind[0]}`;
    assert.equal(id.length, 64);
    const sim = create(`fresh_${kind}`), owner = party(sim, id, kind);
    const before = sim.state().monetaryMetrics.issued;
    const result = sim.beginPartyEncounterZone({ partyId: id }); assert.equal(result.ok, true);
    unique(result.zone.details.actors);
    assert(result.zone.details.actors.every(actor => actor.sourcePartyId === id));
    assert.equal(owner.id, id); exactIssuance(sim, result.zone.details.actors, before);
    assert.equal(new Set(result.zone.details.actors.map(actor => actor.monetaryWalletEpoch)).size,
      result.zone.details.actors.length);
    const original = walletState(result.zone.details.actors), issued = sim.state().monetaryMetrics.issued;
    const clone = create(`deterministic_${kind}`); party(clone, id, kind);
    const second = clone.beginPartyEncounterZone({ partyId: id }); assert.equal(second.ok, true);
    assert.deepEqual(second.zone.details.actors.map(actor => actor.id), result.zone.details.actors.map(actor => actor.id));
    const membership = sim.identityOperations.partyActorMembership(result.zone);
    assert(result.zone.details.actors.every(actor => membership.get(actor) === id));
    // Exact legacy factory matching, even when a snapshot predates the new
    // sourcePartyId field, uses the same bounded factory IDs.
    result.zone.details.actors.forEach(actor => { delete actor.sourcePartyId; });
    const legacyMembership = sim.identityOperations.partyActorMembership(result.zone);
    assert(result.zone.details.actors.every(actor => legacyMembership.get(actor) === id));
    assert.equal(sim.finishPartyEncounterZone({ worldZoneId: result.zone.id }).ok, true);
    assert.deepEqual(walletState(owner.actorSnapshots), original); sim.save(true);
    const restored = create(`fresh_${kind}`);
    assert.deepEqual(walletState(restored.state().parties[id].actorSnapshots), original);
    const reentry = restored.beginPartyEncounterZone({ partyId: id }); assert.equal(reentry.ok, true);
    assert.deepEqual(walletState(reentry.zone.details.actors), original);
    assert.equal(restored.state().monetaryMetrics.issued, issued);
  }
  // Two valid parents differing beyond the old truncation boundary must keep
  // independent encounter owners, bodies and wallets throughout a restart.
  {
    const sim = create('two_parents'), prefix = 'p'.repeat(63);
    const owners = [party(sim, `${prefix}a`), party(sim, `${prefix}b`, 'caravan')];
    const entries = owners.map(owner => sim.beginPartyEncounterZone({ partyId: owner.id }));
    assert(entries.every(entry => entry.ok));
    assert.equal(new Set(entries.map(entry => entry.zone.id)).size, 2,
      'Distinct long party IDs must not replace each other through a truncated zone ID');
    assert(entries.every((entry, index) => entry.zone.partyId === owners[index].id));
    const expected = entries.map(entry => walletState(entry.zone.details.actors));
    const issued = sim.state().monetaryMetrics.issued;
    const beforeConflict = JSON.stringify(entries[0].zone), beforeHeads = structuredClone(sim.state().monetaryMetrics);
    assert.throws(() => sim.upsertWorldZone({ ...entries[0].zone, partyId: owners[1].id,
      details: { ...entries[0].zone.details, partyId: owners[1].id } }), error => error.code === 'world_scene_owner_collision');
    assert.equal(JSON.stringify(entries[0].zone), beforeConflict);
    assert.deepEqual(sim.state().monetaryMetrics, beforeHeads);
    sim.save(true); const restored = create('two_parents');
    owners.forEach((owner, index) => {
      const entry = restored.beginPartyEncounterZone({ partyId: owner.id }); assert.equal(entry.ok, true);
      assert.deepEqual(walletState(entry.zone.details.actors), expected[index]);
      assert.equal(restored.finishPartyEncounterZone({ worldZoneId: entry.zone.id }).ok, true);
      const again = restored.beginPartyEncounterZone({ partyId: owner.id }); assert.equal(again.ok, true);
      assert.deepEqual(walletState(again.zone.details.actors), expected[index]);
    });
    assert.equal(restored.state().monetaryMetrics.issued, issued);
  }
  // Onsite scenes hash both parents, and clashes include both participants and
  // time. Saved active scenes keep their already persisted IDs after restore.
  {
    const sim = create('onsite'), prefix = 'o'.repeat(63), siteId = 't'.repeat(64);
    const site = { id: siteId, owner: 'old_klim', type: 'resource', security: 40, workers: [],
      locationId: 'randomAshGrove', x: 1000, y: 1000, stockpile: {} };
    sim.state().sites[siteId] = site;
    const owners = [party(sim, `${prefix}a`), party(sim, `${prefix}b`, 'caravan')];
    const zones = owners.map(owner => sim.identityOperations.beginPartyOnsiteVisit(owner, site));
    assert(zones.every(Boolean)); assert.equal(new Set(zones.map(zone => zone.id)).size, 2);
    const expected = zones.map(zone => walletState(zone.details.actors)); sim.save(true);
    const restored = create('onsite');
    owners.forEach((owner, index) => {
      const saved = restored.state().worldZones.find(zone => zone.id === zones[index].id);
      assert(saved); assert.equal(saved.partyId, owner.id); assert.equal(saved.siteId, siteId);
      assert.deepEqual(walletState(saved.details.actors), expected[index]);
    });
    const battle = create('clashes'), battlePrefix = 'b'.repeat(63);
    const parties = ['a', 'b', 'c', 'd'].map((last, index) => party(battle, `${battlePrefix}${last}`, index % 2 ? 'raider' : 'patrol'));
    const clashes = [battle.identityOperations.createPartyClashZone(parties[0], parties[1]),
      battle.identityOperations.createPartyClashZone(parties[2], parties[3])];
    assert(clashes.every(Boolean)); assert.equal(new Set(clashes.map(zone => zone.id)).size, 2);
    const all = clashes.flatMap(zone => zone.details.actors); unique(all);
    assert(all.every(actor => parties.some(owner => owner.id === actor.sourcePartyId)));
    battle.save(true); const afterRestart = create('clashes');
    clashes.forEach(zone => assert.deepEqual(walletState(afterRestart.state().worldZones.find(row => row.id === zone.id).details.actors),
      walletState(zone.details.actors)));
    // This valid active long-party scene predates the bounded scene builder.
    // Lookup follows the saved owner and does not rename or duplicate it.
    const legacy = create('legacy_scene'), owner = party(legacy, 'z'.repeat(64));
    const entry = legacy.beginPartyEncounterZone({ partyId: owner.id }); assert.equal(entry.ok, true);
    const oldId = `party_encounter_${owner.id}`.slice(0, 64);
    entry.zone.id = oldId; owner.engagedZoneId = oldId;
    const expectedOld = walletState(entry.zone.details.actors); legacy.save(true);
    const oldRestart = create('legacy_scene'), oldEntry = oldRestart.beginPartyEncounterZone({ partyId: owner.id });
    assert.equal(oldEntry.ok, true); assert.equal(oldEntry.zone.id, oldId);
    assert.deepEqual(walletState(oldEntry.zone.details.actors), expectedOld);
  }
  // Keep short identities byte-for-byte, and all valid custom saved identities
  // and generations even when they do not use the current factory spelling.
  {
    const sim = create('short'), p = party(sim, 'short', 'caravan');
    const result = sim.beginPartyEncounterZone({ partyId: p.id });
    assert.deepEqual(result.zone.details.actors.map(actor => actor.id), ['short_merchant', 'short_guard_0', 'short_guard_1', 'short_guard_2']);
    const custom = create('custom'), id = 'c'.repeat(64), owner = party(custom, id, 'caravan');
    owner.actorRosterVersion = 1;
    owner.actorSnapshots = ['merchant', 'guard'].map((role, index) => ({ id: `legacy_${'l'.repeat(55)}${index}`,
      side: 'defender', sourcePartyId: id, role, faction: 'caravans', hp: 30, maxHp: 40,
      inventory: [{ id: 'silver', qty: index + 1 }], inventoryVersion: 1,
      monetaryWalletEpoch: money.allocateEpoch(custom.state()) }));
    const expected = walletState(owner.actorSnapshots), before = custom.state().monetaryMetrics.issued;
    const entry = custom.beginPartyEncounterZone({ partyId: id }); assert.equal(entry.ok, true);
    assert.deepEqual(walletState(entry.zone.details.actors), expected);
    assert.equal(custom.state().monetaryMetrics.issued, before);
    assert.equal(custom.finishPartyEncounterZone({ worldZoneId: entry.zone.id }).ok, true);
    custom.save(true); assert.deepEqual(walletState(create('custom').state().parties[id].actorSnapshots), expected);
  }
  // Long site identities cover defenders, protecting-city guards, specialized
  // workers and multiple attacker factions; all real wallets are inserted once.
  {
    const sim = create('site'), siteId = `site_${'a'.repeat(59)}`, protectorId = `city_${'b'.repeat(59)}`;
    sim.state().sites[protectorId] = { id: protectorId, owner: 'old_klim', security: 80, stockpile: {} };
    const site = { id: siteId, owner: 'old_klim', security: 80, protectionLevel: 80,
      protectedBySiteId: protectorId, workers: [{ role: 'medic', count: 2 }, { role: 'engineer', count: 2 }],
      activeConflict: { active: true, status: 'active', attackers: [{ faction: 'raiders', count: 3, power: 50 },
        { faction: 'mutants', count: 3, power: 50 }] } };
    sim.state().sites[siteId] = site;
    const actors = [...sim.identityOperations.siteDefenderActors(site), ...sim.identityOperations.siteAttackerActors(site)];
    unique(actors); assert(actors.some(actor => actor.id.endsWith('_defender_0')));
    assert(actors.some(actor => actor.id.endsWith('_protector_0')));
    assert(actors.some(actor => actor.id.endsWith('_worker_medic_1')));
    assert(actors.filter(actor => actor.side === 'attacker').length >= 4);
    const before = sim.state().monetaryMetrics.issued;
    const zone = sim.upsertWorldZone({ id: 'long_site_battle', kind: 'battle', details: { simBattle: true, actors } });
    unique(zone.details.actors); exactIssuance(sim, zone.details.actors, before);
  }
  // A unique legacy active actor can have the old clipped factory spelling.
  // Exact old-factory association preserves its body and epoch on merchant
  // lookups, restore and return; no new bounded template replaces that NPC.
  {
    const sim = create('old_merchant'), id = 'v'.repeat(64), owner = party(sim, id, 'caravan');
    const zone = sim.upsertWorldZone({ id: 'saved_long_merchant_scene', kind: 'caravan', partyId: id,
      x: 1000, y: 1000, expiresHour: 1000, details: { simBattle: true, partyEncounter: true, actors: [{
        id, role: 'merchant', faction: 'caravans', side: 'defender', hp: 40, maxHp: 40,
        inventory: [{ id: 'silver', qty: 9 }], inventoryVersion: 3 }] } });
    const expected = walletState(zone.details.actors), issued = sim.state().monetaryMetrics.issued;
    assert.equal(sim.activeBattleZoneForRoom(zone.roomId), zone);
    assert.deepEqual(walletState(zone.details.actors), expected);
    assert.equal(sim.identityOperations.partyActorMembership(zone).get(zone.details.actors[0]), id);
    sim.save(true); const restart = create('old_merchant');
    const saved = restart.activeBattleZoneForRoom(zone.roomId); assert(saved);
    assert.deepEqual(walletState(saved.details.actors), expected);
    assert.equal(restart.finishPartyEncounterZone({ worldZoneId: saved.id }).ok, true);
    assert.deepEqual(walletState(restart.state().parties[owner.id].actorSnapshots), expected);
    assert.equal(restart.state().monetaryMetrics.issued, issued);
  }
  // Ambiguous old saved generations remain actual custody. Do not choose one,
  // rename it, or reseed a new scene after restore or expiry.
  {
    const sim = create('legacy'), id = 'd'.repeat(64), owner = party(sim, id);
    owner.actorRosterVersion = 1;
    owner.actorSnapshots = [4, 5].map(qty => ({ id, faction: 'old_klim', role: 'guard', side: 'defender',
      hp: 40, maxHp: 40, inventory: [{ id: 'silver', qty }], inventoryVersion: 1,
      monetaryWalletEpoch: money.allocateEpoch(sim.state()) }));
    const expected = walletState(owner.actorSnapshots), issued = sim.state().monetaryMetrics.issued;
    sim.save(true); const restored = create('legacy');
    assert.deepEqual(walletState(restored.state().parties[id].actorSnapshots), expected);
    assert(restored.state().monetaryDiagnostics.some(row => row.code === 'duplicate_world_actor_identity'));
    assert.equal(restored.beginPartyEncounterZone({ partyId: id }).error, 'party_actor_identity_unresolved');
    assert.equal(restored.partyEncounterSnapshot(id), null);
    assert.equal(restored.state().monetaryMetrics.issued, issued);
    const duplicateZone = { id: 'old_duplicate_zone', status: 'active', kind: 'battle', expiresHour: 0,
      details: { simBattle: true, actors: structuredClone(owner.actorSnapshots) } };
    restored.state().worldZones.push(duplicateZone);
    restored.identityOperations.expireWorldTasks(); restored.identityOperations.cleanupFinishedTransientWorldZones();
    assert(restored.state().worldZones.includes(duplicateZone));
    assert.deepEqual(walletState(duplicateZone.details.actors), expected);
    assert.equal(restored.syncBattleZoneActors({ worldZoneId: duplicateZone.id, actors: [] }), false);
    restored.save(true); const restarted = create('legacy');
    assert.equal(restarted.state().monetaryMetrics.issued, issued);
    assert.equal(restarted.state().parties[id].actorSnapshots.length, 2);
  }
  // An incoming duplicate ID is rejected before scene insertion and currency
  // issuance, even if the two explicit generation tokens happen to differ.
  {
    const sim = create('new_duplicate'), before = sim.state().monetaryMetrics.issued;
    const actors = [7, 8].map(qty => ({ id: 'collision', faction: 'old_klim', role: 'guard', hp: 40,
      caps: qty, monetaryWalletEpoch: money.allocateEpoch(sim.state()) }));
    assert.throws(() => sim.upsertWorldZone({ id: 'must_not_exist', details: { simBattle: true, actors } }),
      error => error.code === 'world_actor_identity_collision');
    assert(!sim.state().worldZones.some(zone => zone.id === 'must_not_exist'));
    assert.equal(sim.state().monetaryMetrics.issued, before);
  }
} finally {
  const resolved = fs.realpathSync(directory); assert.equal(path.dirname(resolved), parent);
  assert(path.basename(resolved).startsWith('roa-long-party-wallet-'));
  fs.rmSync(resolved, { recursive: true, force: true });
}
console.log('Long world identities OK: unique deterministic actors, exact first issuance, preserved saved purses, legacy collisions retained without reseed.');
