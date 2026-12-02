#!/usr/bin/env node
'use strict';

const assert = require('node:assert/strict');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const { createWastelandSimulation } = require('../src/server/wasteland-sim');
const { writeJsonAtomic } = require('../src/server/wasteland-sim-utils');
const copy = value => JSON.parse(JSON.stringify(value));
const map = { worldRevision: 'kromka-1', sitePlacement: 'unity-authored', nodes: [
  { id: 'settlement', locationId: 'settlement', x: 10, y: 10 }
] };
const parent = fs.realpathSync(os.tmpdir());
const temporary = fs.mkdtempSync(path.join(parent, 'roa-world-persist-'));
const options = name => ({ stateFile: path.join(temporary, `${name}.json`),
  getGlobalMap: () => map, worldSimulationConfig: {}, sharedRewardMarket: true });
const event = id => ({ id, kind: 'event', status: 'active', x: 10, y: 10,
  locationId: 'randomAshGrove', details: {} });
const actor = (id, side, silver = 0) => ({ id, side, role: 'guard', faction: 'uprava',
  hp: 60, maxHp: 60, inventory: silver ? [{ id: 'silver', qty: silver }] : [], inventoryVersion: 1 });
const money = actor => (actor.inventory || []).filter(row => row.id === 'silver')
  .reduce((total, row) => total + row.qty, 0);
const read = filename => JSON.parse(fs.readFileSync(filename, 'utf8'));

async function main() {
  const legacyOptions = options('legacy'), legacy = createWastelandSimulation(legacyOptions);
  assert(fs.existsSync(legacyOptions.stateFile), 'Default legacy writer stopped saving its world file');
  assert.deepEqual(read(legacyOptions.stateFile), copy(legacy.state()));
  assert.equal(legacy.persistenceSnapshot(), null);
  assert.equal(legacy.save(), false, 'A clean ordinary save changed its previous contract');
  assert.equal(legacy.persistenceSnapshot({ force: true }), legacy.state());
  legacy.upsertWorldZone(event('legacy_dirty'));
  assert.equal(legacy.persistenceSnapshot(), legacy.state());
  assert(legacy.save(true));
  assert.equal(legacy.persistenceSnapshot(), null);
  assert(read(legacyOptions.stateFile).worldZones.some(zone => zone.id === 'legacy_dirty'));
  const legacyRestart = createWastelandSimulation(legacyOptions);
  assert(legacyRestart.state().worldZones.some(zone => zone.id === 'legacy_dirty'));
  assert.deepEqual(legacyRestart.state().monetaryMetrics, legacy.state().monetaryMetrics);

  const customOptions = options('custom'), calls = [];
  let failWriter = false, rejectWriter = false, initialized = false;
  const writer = snapshot => {
    calls.push({ snapshot, bootstrap: !initialized, body: copy(snapshot) });
    if (failWriter) throw new Error('Injected failure before durable preparation');
    if (rejectWriter) return false;
    writeJsonAtomic(customOptions.stateFile, snapshot);
    return true;
  };
  const custom = createWastelandSimulation({ ...customOptions, persistSnapshot: writer });
  initialized = true;
  assert(calls.length > 0 && calls.every(call => call.bootstrap));
  assert(calls.every(call => call.snapshot === custom.state()), 'Constructor callback did not receive the exact state reference');
  assert(calls.every(call => call.body.monetaryMetrics), 'Bootstrap callback lacked monetary heads');
  assert.equal(custom.persistenceSnapshot(), null);
  let count = calls.length;
  const value = custom.withDeferredPersistence(() => {
    custom.upsertWorldZone(event('deferred_outer'));
    assert.equal(custom.save(true), false);
    const inner = custom.withDeferredPersistence(() => {
      custom.upsertWorldZone(event('deferred_inner'));
      assert.equal(custom.save(true), false);
      assert.equal(custom.save(false), false);
      assert.equal(calls.length, count);
      return 'inner result';
    });
    assert.equal(inner, 'inner result');
    assert.equal(calls.length, count);
    return 42;
  });
  assert.equal(value, 42);
  assert.equal(calls.length, count, 'Leaving nested deferred scopes flushed automatically');
  assert.equal(custom.persistenceSnapshot(), custom.state());
  const dirtyBody = copy(custom.state());
  assert.throws(() => custom.acknowledgePersistenceSnapshot(copy(custom.state())), /exact current/);
  assert.throws(() => custom.acknowledgePersistenceSnapshot(legacy.state()), /exact current/);
  assert.equal(custom.persistenceSnapshot(), custom.state(), 'Acknowledging a foreign/copy snapshot cleared dirty');
  assert.deepEqual(copy(custom.state()), dirtyBody);
  const pending = custom.persistenceSnapshot();
  assert(writer(pending));
  assert.equal(custom.persistenceSnapshot(), pending, 'A writer call alone cleared domain dirty before acknowledgement');
  assert(custom.acknowledgePersistenceSnapshot(pending));
  assert.equal(custom.persistenceSnapshot(), null);
  assert.equal(calls.length, count + 1);
  custom.upsertWorldZone(event('throttled'));
  count = calls.length;
  assert.equal(custom.save(false), false, 'Acknowledgement did not update the normal save interval');
  assert.equal(calls.length, count);
  assert.equal(custom.persistenceSnapshot(), custom.state());
  assert(custom.save(true));
  assert.equal(calls.length, count + 1);

  count = calls.length;
  assert.throws(() => custom.withDeferredPersistence(() => {
    custom.upsertWorldZone(event('scope_failure'));
    custom.withDeferredPersistence(() => {
      custom.save(true);
      throw new Error('Injected synchronous frame failure');
    });
  }), /frame failure/);
  assert.equal(calls.length, count, 'Exceptional deferred exit flushed automatically');
  assert.equal(custom.persistenceSnapshot(), custom.state(), 'An outer frame failure discarded its dirty draft');
  assert(custom.save(true), 'Exceptional nested exit left persistence permanently deferred');
  let asyncEntered = false;
  assert.throws(() => custom.withDeferredPersistence(async () => { asyncEntered = true; }), /synchronous/);
  assert.equal(asyncEntered, false, 'An async frame was invoked before rejection');
  assert.throws(() => custom.withDeferredPersistence(() => Promise.resolve(1)), /asynchronous/);
  assert.throws(() => custom.withDeferredPersistence(null), /synchronous/);
  custom.upsertWorldZone(event('after_async_rejection'));
  assert(custom.save(true), 'Invalid callback left deferral depth unbalanced');

  custom.upsertWorldZone(event('writer_retry'));
  const retryBody = copy(custom.state()), retryDisk = read(customOptions.stateFile);
  failWriter = true;
  assert.throws(() => custom.save(true), /durable preparation/);
  failWriter = false;
  assert.equal(custom.persistenceSnapshot(), custom.state());
  assert.deepEqual(copy(custom.state()), retryBody, 'Failed direct save discarded the current world draft');
  assert.deepEqual(read(customOptions.stateFile), retryDisk);
  rejectWriter = true;
  assert.throws(() => custom.save(true), /synchronously return true/);
  rejectWriter = false;
  assert.equal(custom.persistenceSnapshot(), custom.state());
  assert.deepEqual(copy(custom.state()), retryBody);
  assert(custom.save(true));
  assert.equal(custom.persistenceSnapshot(), null);
  assert(read(customOptions.stateFile).worldZones.some(zone => zone.id === 'writer_retry'));
  const customRestart = createWastelandSimulation({ ...customOptions, persistSnapshot: writer });
  assert.deepEqual(customRestart.state().monetaryMetrics, custom.state().monetaryMetrics);
  assert(customRestart.state().worldZones.some(zone => zone.id === 'writer_retry'));

  const deathOptions = options('deferred_death'), deathCalls = [];
  const deathWriter = snapshot => { deathCalls.push(copy(snapshot)); writeJsonAtomic(deathOptions.stateFile, snapshot); return true; };
  const death = createWastelandSimulation({ ...deathOptions, persistSnapshot: deathWriter });
  death.upsertWorldZone({ ...event('death_zone'), kind: 'battle', details: { simBattle: true, actors: [
    actor('death_guard', 'defender', 17), actor('defender', 'defender'), actor('attacker', 'attacker')
  ] } });
  death.save(true);
  count = deathCalls.length;
  const proof = { id: 'deferred_death_proof', silver: 17, reason: 'reward_conversion' };
  death.withDeferredPersistence(() => {
    assert(death.syncBattleZoneActors({ worldZoneId: 'death_zone', actors: [{ actorId: 'death_guard',
      inventory: [], inventoryVersion: 1, hp: 0, dead: true, monetaryBurnProof: proof }] }));
    assert.equal(deathCalls.length, count, 'An internal first-proof force-save escaped the root frame');
    assert.equal(death.state().monetaryMetrics.burned, 17);
    const oldDisk = read(deathOptions.stateFile);
    assert.equal(oldDisk.monetaryMetrics.burned, 0);
    assert.equal(money(oldDisk.worldZones.find(zone => zone.id === 'death_zone').details.actors[0]), 17);
    const snapshot = death.persistenceSnapshot();
    assert.equal(snapshot, death.state());
    assert(deathWriter(snapshot));
    death.acknowledgePersistenceSnapshot(snapshot);
    assert.equal(death.persistenceSnapshot(), null);
  });
  assert.equal(deathCalls.length, count + 1, 'Common accepted save was followed by a second automatic writer');
  const savedDeath = read(deathOptions.stateFile);
  assert.equal(savedDeath.monetaryMetrics.burned, 17);
  assert.equal(money(savedDeath.worldZones.find(zone => zone.id === 'death_zone').details.actors[0]), 0);
  assert.deepEqual(savedDeath.monetaryBurnReceipts[proof.id], death.monetaryBurnReceipt(proof.id));
  const deathRestart = createWastelandSimulation({ ...deathOptions, persistSnapshot: deathWriter });
  assert.equal(deathRestart.state().monetaryMetrics.burned, 17);
  deathRestart.syncBattleZoneActors({ worldZoneId: 'death_zone', actors: [{ actorId: 'death_guard',
    inventory: [], inventoryVersion: 1, hp: 0, dead: true, monetaryBurnProof: proof }] });
  assert.equal(deathRestart.state().monetaryMetrics.burned, 17);

  // Acceptance can be a durable prepared journal, with file recovery pending.
  // A true result is never treated as a pre-prepare failure by domain rollback.
  const preparedOptions = options('prepared'), journal = path.join(temporary, 'prepared-journal.json');
  const prepareWriter = snapshot => { writeJsonAtomic(journal, { snapshot }); return true; };
  const prepared = createWastelandSimulation({ ...preparedOptions, persistSnapshot: prepareWriter });
  assert(!fs.existsSync(preparedOptions.stateFile), 'Provided writer unexpectedly fell back to the raw world file');
  prepared.state().sites.settlement.stockpile = { silver: 100, water: 10 };
  const offer = prepared.applyTraderSupply('test', { caps: 10, stock: [{ id: 'water', qty: 4, price: 5 }] },
    { siteId: 'settlement' });
  const previousCash = prepared.state().sites.settlement.retailMarkets[offer.marketKey].caps;
  assert(prepared.applyRetailTransaction('settlement', { marketKey: offer.marketKey,
    buys: [{ id: 'water', qty: 1 }], silverDelta: 5 }).ok);
  assert.equal(prepared.state().sites.settlement.retailMarkets[offer.marketKey].caps, previousCash + 5);
  assert.equal(prepared.persistenceSnapshot(), null);
  const accepted = read(journal).snapshot;
  assert.equal(accepted.sites.settlement.retailMarkets[offer.marketKey].caps, previousCash + 5);
  assert.deepEqual(accepted.monetaryMetrics, prepared.state().monetaryMetrics);
  writeJsonAtomic(preparedOptions.stateFile, accepted); // isolated prepared-journal recovery
  const recovered = createWastelandSimulation({ ...preparedOptions, persistSnapshot: prepareWriter });
  assert.deepEqual(recovered.state().monetaryMetrics, prepared.state().monetaryMetrics);
  assert.equal(recovered.state().sites.settlement.retailMarkets[offer.marketKey].caps, previousCash + 5);
  assert.throws(() => createWastelandSimulation({ ...options('invalid_option'), persistSnapshot: true }), /synchronous persistence/);
  let asyncWriterEntered = false;
  assert.throws(() => createWastelandSimulation({ ...options('async_writer'), persistSnapshot: async () => {
    asyncWriterEntered = true; return true;
  } }), /synchronous persistence/);
  assert.equal(asyncWriterEntered, false, 'An async persistence writer was invoked before rejection');

  // Exercise the production due-write predicate with an injected clock only;
  // no timer wait and no replacement of the persistence/business rules.
  const originalNow = Date.now;
  let clock = originalNow();
  Date.now = () => clock;
  try {
    const timedOptions = { ...options('timed'), saveIntervalMs: 3000 }, timedCalls = [];
    const timedWriter = snapshot => { timedCalls.push(copy(snapshot)); writeJsonAtomic(timedOptions.stateFile, snapshot); return true; };
    const timed = createWastelandSimulation({ ...timedOptions, persistSnapshot: timedWriter });
    assert.equal(timed.deferredPersistenceRequestSequence(), 0, 'Ordinary constructor writes advanced a deferred request counter');
    const initialWrites = timedCalls.length;
    timed.upsertWorldZone(event('already_dirty'));
    timed.withDeferredPersistence(() => {
      assert.equal(timed.save(false), false);
      assert.equal(timed.deferredPersistenceRequestSequence(), 0);
      assert.equal(timed.persistenceSnapshot(), timed.state());
    });
    assert.equal(timedCalls.length, initialWrites);
    assert.equal(timed.deferredPersistenceRequestSequence(), 0,
      'Preexisting dirty but throttled movement requested a root write');
    timed.withDeferredPersistence(() => {
      timed.save(true);
      assert.equal(timed.deferredPersistenceRequestSequence(), 1);
      timed.withDeferredPersistence(() => {
        timed.save(true);
        assert.equal(timed.deferredPersistenceRequestSequence(), 2);
        timed.save(false);
        assert.equal(timed.deferredPersistenceRequestSequence(), 2, 'Nested throttled save counted as a due request');
      });
      timed.save(true);
      assert.equal(timed.deferredPersistenceRequestSequence(), 3);
    });
    assert.equal(timedCalls.length, initialWrites, 'Nested requests flushed without the root commit');
    const timedSnapshot = timed.persistenceSnapshot();
    assert(timedWriter(timedSnapshot)); timed.acknowledgePersistenceSnapshot(timedSnapshot);
    assert.equal(timed.deferredPersistenceRequestSequence(), 3, 'Acknowledgement reset the monotonic request sequence');
    timed.upsertWorldZone(event('new_dirty_throttled'));
    clock += 2999;
    timed.withDeferredPersistence(() => timed.save(false));
    assert.equal(timed.deferredPersistenceRequestSequence(), 3);
    clock += 1;
    timed.withDeferredPersistence(() => {
      timed.save(false);
      assert.equal(timed.deferredPersistenceRequestSequence(), 4, 'New due ordinary write was not requested');
      timed.withDeferredPersistence(() => timed.save(false));
      assert.equal(timed.deferredPersistenceRequestSequence(), 5, 'Nested due request was not monotonic');
      const snapshot = timed.persistenceSnapshot();
      assert(timedWriter(snapshot)); timed.acknowledgePersistenceSnapshot(snapshot);
      timed.upsertWorldZone(event('after_joint_ack'));
      timed.save(false);
      assert.equal(timed.deferredPersistenceRequestSequence(), 5,
        'Accepted root commit did not restart save throttling');
    });
    assert.equal(timedCalls.length, initialWrites + 2);
    timed.save(true);
    assert.equal(timed.deferredPersistenceRequestSequence(), 5, 'Nondeferred write advanced a root frame request sequence');
  } finally { Date.now = originalNow; }
  const dayMs = 2400000, target = Date.now();
  const sliced = createWastelandSimulation({ ...options('sliced'), gameDayRealMs: dayMs });
  const initialHour = sliced.state().worldHour;
  const start = target - dayMs * 3.5 / 24;
  sliced.state().lastTickAt = start;
  let commits = 0, ioTurns = 0;
  Date.now = () => target;
  try {
    assert(await sliced.tickInSlices(target, step => {
      assert.equal(ioTurns, commits, 'Socket I/O must get a turn between economic transactions');
      const advanced = sliced.withDeferredPersistence(step);
      commits++;
      assert.equal(sliced.state().lastTickAt, start + (target - start) * commits / 4);
      setTimeout(() => { ioTurns++; }, 0);
      return advanced;
    }));
    assert.equal(commits, 4);
    assert.equal(sliced.state().worldHour, initialHour + 3.5);
    assert.equal(sliced.state().stats.worldLife.catchupSteps, 4);
    assert.equal(sliced.state().stats.worldLife.deferredHours, 0);
    assert.equal(await sliced.tickInSlices(target, step => step()), false);
  } finally { Date.now = originalNow; }
  console.log('World catch-up OK: 3.5 game hours committed in four ordered transactions, with I/O admitted between steps and no time lost or replayed.');
  console.log('World persistence API OK: exact constructor snapshot callback, legacy writer/restart, synchronous nested deferral/no automatic flush, dirty retries/exact acknowledgement, async rejection/finally cleanup, deferred first-death common commit, accepted prepared-journal recovery, monotonic due-write requests excluding prior dirty throttled ticks, force/nested requests and acknowledgement restoring throttling.');
}

main().finally(() => {
  const resolved = path.resolve(temporary);
  if (path.dirname(resolved) !== parent || !path.basename(resolved).startsWith('roa-world-persist-'))
    throw new Error('Unexpected isolated persistence cleanup path');
  fs.rmSync(resolved, { recursive: true, force: true });
}).catch(error => { console.error(error); process.exitCode = 1; });
