#!/usr/bin/env node
'use strict';

// Production ledger/persistence adapters with the real joint state journal and
// world module. Domain mutations move finite fixture funds; file faults are real.
const assert = require('node:assert/strict');
const { createRuntime, clone } = require('./check-world-economic-mutation');

const r = createRuntime({ playerMarks: 6, secondMarks: 0, actorMarks: 9 });
try {
  const c = r.context, initial = r.savesDb.monetaryLedger;
  const oldAudit = c.serverMonetaryAuditAt, oldEphemeral = r.savesDb.ephemeralMonetaryCustody;
  const oldRow = r.savesDb.characters.user_one.char_one.state;
  const oldDisk = r.read('saves'), oldWorld = r.read('world');
  assert.equal(initial.opening.byCustody.npcWallets.total, 9);
  assert.equal(initial.opening.byCustody.accountMarks.total, 9);
  assert.ok(initial.opening.byCustody.siteStockpiles.total >= 200);
  const openingCash = initial.opening.total;
  assert.equal(openingCash, initial.opening.byCustody.siteStockpiles.total + 18,
    'NPC restart bookkeeping counted as another actual wallet');

  // Actual owning cash leaves the live wallet: two marks become buy escrow,
  // one mark is the book's setup fee. Both shared owners have one joint commit.
  c.serverInventoryRemove(r.player, 'silver', 3);
  r.savesDb.market.orders.order = { id: 'order', side: 'buy', ownerCharacterId: r.player.characterId,
    itemId: 'water', escrow: 2, qty: 1, price: 2 };
  r.savesDb.market.metrics = { issued: 0, burned: 1, transferred: 2 };
  r.fault('before-journal', true);
  assert.throws(() => c.persistActivePlayerStates([r.player], { audit: true }), /before-journal/);
  assert.equal(r.savesDb.monetaryLedger, initial, 'Failed prepare advanced a durable cumulative head');
  assert.equal(c.serverMonetaryAuditAt, oldAudit);
  assert.equal(r.savesDb.ephemeralMonetaryCustody, oldEphemeral);
  assert.equal(r.savesDb.characters.user_one.char_one.state, oldRow);
  assert.equal(r.savesDb.accounts.user_one.marks, 6, 'Failed staged account balance did not roll back');
  assert.deepEqual(r.read('saves'), oldDisk);
  assert.deepEqual(r.read('world'), oldWorld);
  assert.equal(c.SERVER_PENDING_PLAYER_PERSISTENCE.size, 1);
  r.clearFault();
  assert.equal(c.persistSaves({ audit: true }), true, 'Timer did not retry the failed owning player');
  const committed = clone(r.savesDb.monetaryLedger);
  assert.deepEqual(committed.totals, { issued: 0, burned: 1, transferred: 2 });
  assert.equal(committed.lastAudit.actualTotal, openingCash - 1);
  assert.equal(committed.lastAudit.gap, 0);
  assert.equal(committed.lastAudit.reconciled, true);
  assert.equal(committed.lastAudit.coverageComplete, false);
  assert.equal(committed.lastAudit.byCustody.marketEscrow.total, 2);
  assert.equal(committed.lastAudit.byCustody.accountMarks.total, 6);
  assert.equal(r.read('saves').accounts.user_one.marks, 3);
  assert.equal(r.read('saves').ephemeralMonetaryCustody.total, 9);
  assert.equal(c.SERVER_PENDING_PLAYER_PERSISTENCE.size, 0);
  c.persistSaves({ audit: true });
  assert.deepEqual(clone(r.savesDb.monetaryLedger.totals), committed.totals);
  assert.deepEqual(clone(r.savesDb.monetaryLedger.sources), committed.sources, 'Unchanged cumulative source counted twice');
  assert.deepEqual(clone(r.savesDb.monetaryLedger.opening), clone(initial.opening));

  // A canonical world owner and its cumulative source are journaled beside
  // saves. Failure writing a component after prepare accepts the exact intent;
  // a later recovery replays both owners, never a partial or recalculated head.
  const beforeWorldDisk = r.read('world'), beforeLedger = r.savesDb.monetaryLedger;
  r.world.sites.fixture.stockpile.silver += 7;
  r.world.monetaryMetrics.issued += 7;
  r.sim.withDeferredPersistence(() => r.sim.save(true));
  r.fault('before-world', true);
  assert.equal(c.persistSaves({ audit: true }), true, 'Prepared durable world+saves intent was rejected');
  assert.equal(r.store.needsRecovery(), true);
  assert.equal(r.sim.persistenceSnapshot(), null, 'Accepted exact owning snapshot was not acknowledged');
  assert.deepEqual(r.read('world'), beforeWorldDisk);
  const intent = r.read('journal');
  assert.deepEqual(intent.components, ['world', 'saves']);
  assert.equal(intent.world.sites.fixture.stockpile.silver, 207);
  assert.equal(intent.saves.monetaryLedger.totals.issued, 7);
  assert.equal(intent.saves.accounts.user_one.marks, 3);
  assert.notEqual(r.savesDb.monetaryLedger, beforeLedger);
  r.clearFault(); c.serverRequireStateRecovery();
  assert.equal(r.read('world').sites.fixture.stockpile.silver, 207);
  assert.equal(r.read('world').monetaryMetrics.issued, r.world.monetaryMetrics.issued);
  assert.equal(r.read('saves').monetaryLedger.sources['world-sim'].head.issued, r.world.monetaryMetrics.issued);
  assert.deepEqual(clone(r.savesDb.monetaryLedger.totals), { issued: 7, burned: 1, transferred: 2 });
  assert.equal(r.savesDb.monetaryLedger.lastAudit.actualTotal, openingCash + 6);
  assert.equal(r.savesDb.monetaryLedger.lastAudit.gap, 0);
  const worldCommitted = clone(r.savesDb.monetaryLedger);
  c.persistSaves({ audit: true });
  assert.deepEqual(clone(r.savesDb.monetaryLedger.sources), worldCommitted.sources);
  assert.deepEqual(clone(r.savesDb.monetaryLedger.totals), worldCommitted.totals);

  // A reset source cannot reach the journal or any owning component.
  const previousLedger = r.savesDb.monetaryLedger, previousWriteCount = r.writes.length;
  r.world.monetaryMetrics.issued -= 1;
  assert.throws(() => c.persistSaves({ audit: true }), /Monetary counter reset/);
  assert.equal(r.writes.length, previousWriteCount);
  assert.equal(r.savesDb.monetaryLedger, previousLedger);
  assert.equal(r.store.needsRecovery(), false);
  console.log('Monetary persistence OK: real production wrappers/world/joint journal; staged wallet dedupe, pre-prepare rollback, pending timer retry, exact owning world+saves durable intent, acknowledgment/recovery, replay once and source reset before IO.');
} finally { r.cleanup(); }
