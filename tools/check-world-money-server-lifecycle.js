'use strict';

const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const crypto = require('node:crypto');
const npcItemProvenance = require('../src/server/npc-item-provenance');
const { createRuntime, clone } = require('./check-world-economic-mutation');
const source = fs.readFileSync(path.join(__dirname, '../server.js'), 'utf8').replace(/\r\n/g, '\n');
const production = name => {
  const start = source.indexOf(`function ${name}(`), end = source.indexOf('\n}', start);
  assert(start >= 0 && end > start, name);
  return source.slice(start, end + 2);
};

for (const method of ['roomEnemyDelete', 'clearRoomEnemies']) {
  const r = createRuntime();
  try {
    const c = r.context;
    Object.assign(c, { crypto, npcItemProvenance, markRoomEnemyStructureDirty: () => {} });
    for (const name of ['serverNpcItemProofSnapshot', 'serverBurnDiscardedNpcWallet', 'serverBurnNpcRewardWallet',
      'serverRetireLocalNpcItems', 'roomEnemyDelete', 'clearRoomEnemies']) vm.runInContext(production(name), c);
    const zone = r.sim.upsertWorldZone({ id: 'retiring', kind: 'battle', status: 'active',
      locationId: 'randomAshGrove', details: { partyEncounter: true, actors: [
        { id: 'reused', faction: 'uprava', hp: 40, maxHp: 40, inventoryVersion: 0, inventory: [], caps: 30 }
      ] } });
    assert(zone);
    const owned = r.world.worldZones.find(row => row.id === zone.id).details.actors[0];
    Object.assign(r.actor, { worldBattleActorId: owned.id, monetaryWalletEpoch: owned.monetaryWalletEpoch,
      inventoryVersion: 3, inventory: clone(owned.inventory) });
    // The fixture imports an existing historical purse, not a new NPC reward.
    r.savesDb.monetaryLedger = c.monetaryLedger.initialize(c.serverMonetaryCustody(),
      c.serverMonetaryCounterSources(), Date.now());
    c.persistSaves({ audit: true });
    const openingBurn = r.world.monetaryMetrics.burned;
    r.sim.removeWorldZone(zone.id);
    const epoch = r.actor.monetaryWalletEpoch;
    assert.equal(r.world.monetaryLifecycle.holdings[epoch].status, 'awaitingLiveRelease');
    assert.equal(r.world.monetaryMetrics.burned, openingBurn, 'Live wallet must survive canonical removal');
    assert.equal(c.serverMonetaryCustody().byCustody.npcWallets.total, 30);
    // Reject a final snapshot whose conversion proof disagrees with the owner.
    r.actor.inventory = [];
    r.actor.monetaryBurnProof = { id: 'wrong_proof', silver: 29, reason: 'reward_conversion', walletEpoch: epoch };
    assert.throws(() => c[method](r.room, r.actor.id), /final snapshot was not accepted/);
    assert.equal(r.room.enemies.has(r.actor.id), true, 'Rejected sync must keep the actual actor');
    assert.equal(r.world.monetaryMetrics.burned, openingBurn);
    r.actor.inventory = [{ id: 'silver', qty: 30 }];
    delete r.actor.monetaryBurnProof;
    assert.equal(c[method](r.room, r.actor.id), true);
    assert.equal(r.world.monetaryMetrics.burned, openingBurn + 30);
    assert.equal(r.world.monetaryLifecycle.holdings[epoch], undefined);
    assert.equal(r.world.monetaryLifecycle.disposed[epoch].silver, 30);
    c.persistSaves({ audit: true });
    assert.equal(r.savesDb.monetaryLedger.lastAudit.gap, 0, JSON.stringify({ audit: r.savesDb.monetaryLedger.lastAudit,
      totals: r.savesDb.monetaryLedger.totals, worldMetrics: r.world.monetaryMetrics }));
    assert.equal(c[method](r.room, r.actor.id), false);
    assert.equal(r.read('world').monetaryMetrics.burned, openingBurn + 30);
  } finally { r.cleanup(); }
}
console.log('World wallet server lifecycle OK: actual live observer, deferred canonical retirement, final snapshot rejection preserves actor, delete/clear burn once and joint persistence conservation.');
