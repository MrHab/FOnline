#!/usr/bin/env node
'use strict';

const assert = require('node:assert/strict');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const { createWastelandSimulation } = require('../src/server/wasteland-sim');
const parent = fs.realpathSync(os.tmpdir());
const temporary = fs.mkdtempSync(path.join(parent, 'roa-world-wallet-life-'));
const stateFile = path.join(temporary, 'world.json');
const map = { worldRevision: 'kromka-1', sitePlacement: 'unity-authored', nodes: [
  { id: 'settlement', locationId: 'settlement', x: 10, y: 10 }
] };
const create = () => createWastelandSimulation({ stateFile, getGlobalMap: () => map,
  worldSimulationConfig: {}, sharedRewardMarket: true });
const money = actor => (actor.inventory || []).filter(row => row.id === 'silver')
  .reduce((sum, row) => sum + row.qty, 0);
const head = sim => ({ ...sim.state().monetaryMetrics });

try {
  const sim = create(), state = sim.state();
  state.parties.test_caravan = { id: 'test_caravan', name: 'Test caravan', kind: 'caravan',
    faction: 'caravans', state: 'moving', homeSiteId: 'settlement', destinationSiteId: 'settlement',
    x: 10, y: 10, members: 3, strength: 40, cargo: {}, inventory: [], route: [] };
  const quotedHead = head(sim), preview = sim.partyEncounterSnapshot('test_caravan');
  assert(preview.actors.some(actor => actor.role === 'merchant' && money(actor) === 240));
  assert.deepEqual(head(sim), quotedHead, 'Read-only preview issued canonical wallet currency');
  const opened = sim.beginPartyEncounterZone({ partyId: 'test_caravan' });
  assert(opened.ok);
  const total = opened.zone.details.actors.reduce((sum, actor) => sum + money(actor), 0);
  assert.equal(head(sim).issued - quotedHead.issued, total,
    'Caravan merchant plus guards lacked actual first-insertion issuance');
  const bornHead = head(sim);
  assert.equal(sim.beginPartyEncounterZone({ partyId: 'test_caravan' }).zone.id, opened.zone.id);
  assert.deepEqual(head(sim), bornHead, 'Reopening an active encounter minted a second purse');
  const merchant = opened.zone.details.actors.find(actor => actor.role === 'merchant');
  sim.syncOnsitePartyActors({ worldZoneId: opened.zone.id, actors: [{ actorId: merchant.id,
    inventory: [{ id: 'silver', qty: 1 }], inventoryVersion: 1, hp: merchant.hp }] });
  assert.equal(money(opened.zone.details.actors.find(actor => actor.id === merchant.id)), 1);
  assert.deepEqual(head(sim), bornHead, 'A possible trade/transfer was counted as issuance or burn');
  const finished = sim.finishPartyEncounterZone({ worldZoneId: opened.zone.id,
    actors: opened.zone.details.actors.map(actor => ({ actorId: actor.id, ...actor })) });
  assert(finished.ok && finished.partyAlive);
  assert.equal(money(state.parties.test_caravan.actorSnapshots.find(actor => actor.id === merchant.id)), 1);
  const reopened = sim.beginPartyEncounterZone({ partyId: 'test_caravan' });
  assert(reopened.ok);
  assert.equal(money(reopened.zone.details.actors.find(actor => actor.id === merchant.id)), 1,
    'Returning from the map reminted the same surviving merchant wallet');
  assert.deepEqual(head(sim), bornHead, 'Map↔encounter lifecycle reissued surviving personal money');
  sim.finishPartyEncounterZone({ worldZoneId: reopened.zone.id, actors: reopened.zone.details.actors });
  state.parties.test_caravan.members = 4;
  const reinforced = sim.beginPartyEncounterZone({ partyId: 'test_caravan' });
  assert(reinforced.ok);
  assert.equal(reinforced.zone.details.actors.length, 3);
  assert(!reinforced.zone.details.actors.some(actor => actor.id.endsWith('_guard_2')),
    'Changing abstract member count must not refill an authoritative actor roster on entry');
  assert.deepEqual(head(sim), bornHead);
  const reinforcedHead = head(sim);
  sim.save(true);
  const restarted = create();
  assert.deepEqual(head(restarted), reinforcedHead);
  const existing = restarted.beginPartyEncounterZone({ partyId: 'test_caravan' });
  assert(existing.ok);
  assert.equal(money(existing.zone.details.actors.find(actor => actor.id === merchant.id)), 1);
  assert.deepEqual(head(restarted), reinforcedHead, 'Restart repeated caravan merchant/guard seeds');
  console.log('World wallet lifecycle OK: actual caravan merchant/guard sources, read-only preview, active reentry, spent purse preserved across return/reentry, no implicit roster refill, restart without remint.');
} finally {
  const resolved = path.resolve(temporary);
  if (path.dirname(resolved) !== parent || !path.basename(resolved).startsWith('roa-world-wallet-life-'))
    throw new Error('Unexpected isolated lifecycle cleanup path');
  fs.rmSync(resolved, { recursive: true, force: true });
}
