'use strict';

// Actual production world completion + server NPC removal + custody/ledger.
// A saved inactive wallet is still physical cash until a proven disposition.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const { createRuntime, clone } = require('./check-world-economic-mutation');
const monetaryLedger = require('../src/server/monetary-ledger');
const npcItemProvenance = require('../src/server/npc-item-provenance');
const source = fs.readFileSync(path.join(__dirname, '../server.js'), 'utf8').replace(/\r\n/g, '\n');
const production = name => {
  const start = source.indexOf(`function ${name}(`), end = source.indexOf('\n}', start);
  assert(start >= 0 && end > start, name);
  return source.slice(start, end + 2);
};
const r = createRuntime();
try {
  const c = r.context;
  Object.assign(c, { markRoomEnemyStructureDirty: () => {}, npcItemProvenance });
  for (const name of ['serverNpcItemProofSnapshot', 'serverBurnDiscardedNpcWallet', 'serverRetireLocalNpcItems', 'roomEnemyDelete']) vm.runInContext(production(name), c);
  const zone = r.sim.upsertWorldZone({ id: 'inactive_survivor', kind: 'battle', status: 'active',
    locationId: 'randomAshGrove', details: { simBattle: true, actors: [
      { id: 'site_survivor', side: 'defender', faction: 'uprava', hp: 40, maxHp: 40,
        inventoryVersion: 3, inventory: [{ id: 'silver', qty: 7 }] },
      { id: 'defeated_zero', side: 'attacker', faction: 'raiders', hp: 40, maxHp: 40,
        inventoryVersion: 3, inventory: [] }
    ] } });
  const owned = zone.details.actors[0];
  Object.assign(r.actor, { worldBattleActorId: owned.id, monetaryWalletEpoch: owned.monetaryWalletEpoch,
    worldZoneId: zone.id, dead: false, hp: 40, maxHp: 40, inventoryVersion: 3, inventory: clone(owned.inventory) });
  r.savesDb.monetaryLedger = monetaryLedger.initialize(c.serverMonetaryCustody(), c.serverMonetaryCounterSources(), Date.now());
  r.sim.withDeferredPersistence(() => r.sim.save(true)); c.persistSaves({ audit: true });
  const opening = clone(c.serverMonetaryCustody()), heads = clone(r.world.monetaryMetrics);
  assert.equal(opening.byCustody.npcWallets.total, 7);
  c.serverRunWorldEconomicMutation([], () => {
    assert.equal(r.sim.syncBattleZoneActors({ worldZoneId: zone.id, actors: [{ actorId: 'defeated_zero',
      monetaryWalletEpoch: zone.details.actors[1].monetaryWalletEpoch, hp: 0, dead: true }] }), true);
    r.sim.save(true); c.persistSaves({ audit: true });
  });
  assert.equal(zone.status, 'resolved');
  assert.equal(c.serverMonetaryCustody().byCustody.npcWallets.total, 7);
  c.serverRunWorldEconomicMutation([], () => {
    assert.equal(c.roomEnemyDelete(r.room, r.actor.id), true);
    r.sim.save(true); c.persistSaves({ audit: true });
  });
  c.serverSyncMonetaryLedger([], true);
  const observed = c.serverMonetaryCustody(), actualActor = r.world.worldZones.find(row => row.id === zone.id).details.actors[0];
  assert.equal(actualActor.inventory[0].qty, 7, 'The actual canonical purse was not discarded');
  assert.deepEqual(r.world.monetaryMetrics, heads, 'No operation issued or burned the retained purse');
  const report = { before: opening.byCustody.npcWallets, after: observed.byCustody.npcWallets,
    canonicalCash: actualActor.inventory[0].qty, gap: r.savesDb.monetaryLedger.lastAudit.gap,
    unresolved: observed.unresolved, excluded: observed.excluded };
  console.log(JSON.stringify(report));
  assert.equal(observed.total, opening.total, 'Removing only the live mirror excluded a real inactive canonical wallet');
  assert.equal(r.savesDb.monetaryLedger.lastAudit.gap, 0, 'Status alone is not a cash disposal proof');
} finally { r.cleanup(); }
console.log('Inactive world wallet custody OK: actual battle completion and mirror removal retain canonical money until explicit retirement.');
