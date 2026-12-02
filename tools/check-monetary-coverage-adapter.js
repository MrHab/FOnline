#!/usr/bin/env node
'use strict';

const assert = require('node:assert/strict');
const ledger = require('../src/server/monetary-ledger');
const { createRuntime } = require('./check-world-economic-mutation');
const r = createRuntime();
try {
  const c = r.context;
  c.GLOBAL_MAP = { worldRevision: 'kromka-1', sitePlacement: 'unity-authored' };
  c.ZONE_RUNTIME = { cities: () => [{ locationId: 'settlement' }] };
  r.savesDb.markets = { books: { settlement: { metrics: { issued: 0, burned: 0, transferred: 0 } } } };
  r.savesDb.sinExchange = { metrics: { issued: 0, burned: 0, transferred: 0 } };
  // The fixture activates a fresh audited source set; production fixes its
  // immutable opening after startup migrations, before listening for players.
  r.savesDb.monetaryLedger = ledger.initialize(c.serverMonetaryCustody(), c.serverMonetaryCounterSources(), Date.now());
  c.persistSaves({ audit: true });
  let audit = r.read('saves').monetaryLedger.lastAudit;
  assert.equal(audit.reconciled, true); assert.equal(audit.coverageComplete, true);
  assert.deepEqual(audit.coverageAssessment.blockers, []);
  assert.equal(Object.isFrozen(c.serverMonetaryAdapterContract()), true);
  c.serverRunWorldEconomicMutation([r.player], () => {
    c.serverInventoryAdd(r.player, 'silver', 7);
    c.serverRecordMonetaryFlow('item-grants', { issued: 7 });
    c.persistActivePlayerState(r.player);
  });
  c.persistSaves({ audit: true });
  assert.equal(r.read('saves').monetaryLedger.lastAudit.coverageComplete, true);
  // The ledger stays reconciled after a declared transfer, but a new owner
  // book must not grant itself coverage by appearing in saves.
  r.savesDb.markets.books.unknown = { metrics: { issued: 0, burned: 0, transferred: 0 } };
  c.persistSaves({ audit: true });
  audit = r.read('saves').monetaryLedger.lastAudit;
  assert.equal(audit.gap, 0); assert.equal(audit.coverageComplete, false);
  assert(audit.coverageAssessment.blockers.includes('unknown-auction-book:auction:unknown'));
  delete r.savesDb.markets.books.unknown;
  c.serverRecordMonetaryFlow('unreviewed-source', { transferred: 1 });
  c.persistSaves({ audit: true });
  audit = r.read('saves').monetaryLedger.lastAudit;
  assert.equal(audit.gap, 0); assert.equal(audit.reconciled, true);
  assert.equal(audit.coverageComplete, false);
  assert(audit.coverageAssessment.blockers.includes('unknown-direct-source:unreviewed-source'));
  // An otherwise valid assessment never masks a monetary discrepancy or an
  // imported unresolved owner; all three conditions are independent gates.
  const proof = { registryVersion: 1, coverageComplete: true, blockers: [] };
  const custody = c.serverMonetaryCustody();
  const wrong = { ...custody, total: custody.total + 1, circulating: custody.circulating + 1 };
  assert.equal(ledger.audit(r.savesDb.monetaryLedger, wrong, Date.now(), proof).lastAudit.coverageComplete, false);
  const openingUnresolved = structuredClone(r.savesDb.monetaryLedger);
  openingUnresolved.opening.unresolved = [{ source: 'legacy', reason: 'unproven' }];
  assert.equal(ledger.audit(openingUnresolved, custody, Date.now(), proof).lastAudit.coverageComplete, false);
  assert.equal(ledger.audit(r.savesDb.monetaryLedger, custody).lastAudit.coverageComplete, false);
} finally { r.cleanup(); }
console.log('Monetary production coverage adapter OK: explicit reviewed contracts, current authored books, accepted ledger proof, unknown source/book and unresolved/gap fail closed.');
