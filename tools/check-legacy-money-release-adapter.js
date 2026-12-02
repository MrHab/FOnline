#!/usr/bin/env node
'use strict';

// Exercise the production online release wrapper in its actual economic frame.
// The pure reserve/release proof is covered separately; this checks the joint
// holder+saves writer and its two failure boundaries.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const legacy = require('../src/server/legacy-loot-currency');
const caches = require('../src/server/exploration-caches');
const ledger = require('../src/server/monetary-ledger');
const { createRuntime, clone } = require('./check-world-economic-mutation');

const source = fs.readFileSync(path.join(__dirname, '../server.js'), 'utf8');
function production(name) {
  const start = source.indexOf(`function ${name}(`), end = source.indexOf('\n}', start);
  assert(start >= 0 && end > start, name);
  return source.slice(start, end + 2);
}
function fixture() {
  const r = createRuntime({ playerMarks: 100, secondMarks: 0, actorMarks: 0 });
  const c = r.context;
  c.legacyLootCurrency = legacy;
  c.ZONE_RUNTIME = { cityOf: id => id === 'settlement' ? { id } : null };
  c.serverAuctionStore = () => r.savesDb.market;
  for (const name of ['serverQueueMonetaryRecipient', 'serverPayMarketProceeds',
    'serverReleaseLegacyCurrencyCredits']) vm.runInContext(production(name), c);
  const opened = caches.stageOpen(caches.normalizeState(), {
    ownerId: 'character:char_one', locationId: 'lab_location', defId: 'personal',
    openedAt: 1000, claimedAt: 0, now: 1000,
    loot: [{ id: 'silver', qty: 15 }, { id: 'scrap', qty: 2 }]
  });
  r.savesDb.explorationCaches = opened.state;
  const stage = legacy.stageMigration({ saves: r.savesDb, world: r.world, ecology: {}, now: Date.now() });
  assert.equal(stage.flows.transferred, 15);
  assert.equal(stage.credits.length, 1);
  Object.assign(r.savesDb, stage.saves);
  r.savesDb.monetaryLedger = ledger.initialize(c.serverMonetaryCustody(), c.serverMonetaryCounterSources(), Date.now());
  c.persistSaves({ audit: true });
  r.writes.length = 0;
  return r;
}

for (const fault of ['before-journal', 'before-saves']) {
  const r = fixture(), c = r.context;
  try {
    const opening = r.read('saves');
    const walletBefore = r.player.inventory[0].qty;
    r.fault(fault, true);
    if (fault === 'before-journal') {
      assert.throws(() => c.serverRunWorldEconomicMutation([r.player], () =>
        c.serverReleaseLegacyCurrencyCredits(r.player)), /before-journal/);
      assert.deepEqual(r.read('saves'), opening);
      assert.equal(r.store.needsRecovery(), false);
      assert.equal(r.player.inventory[0].qty, walletBefore + 15,
        'Changed live wallet must remain pending after failed prepare');
      assert(r.context.SERVER_PENDING_PLAYER_PERSISTENCE.has(r.player));
      r.clearFault();
      c.persistSaves({ audit: true });
    } else {
      assert.equal(c.serverRunWorldEconomicMutation([r.player], () =>
        c.serverReleaseLegacyCurrencyCredits(r.player)), 1);
      assert.equal(r.store.needsRecovery(), true, 'Prepared journal was not accepted');
      assert.deepEqual(r.read('saves'), opening, 'A half-written saves component escaped the journal');
      r.clearFault();
      c.serverRequireStateRecovery();
    }
    const durable = r.read('saves');
    assert.equal(durable.accounts.user_one.marks, walletBefore + 15);
    assert.equal(durable.monetaryLedger.sources['legacy-currency-release'].totals.transferred, 15);
    assert.equal(durable.monetaryLedger.lastAudit.gap, 0);
    assert.equal(legacy.pendingCredits(durable.legacyCurrencyMigration).length, 0);
    const previous = clone(durable.monetaryLedger);
    assert.equal(c.serverRunWorldEconomicMutation([r.player], () =>
      c.serverReleaseLegacyCurrencyCredits(r.player)), 0);
    c.persistSaves({ audit: true });
    assert.deepEqual(clone(r.read('saves').monetaryLedger.sources['legacy-currency-release']),
      previous.sources['legacy-currency-release']);
  } finally { r.cleanup(); }
}
console.log('Legacy monetary release adapter OK: actual online holder, before-journal pending retry, accepted journal recovery, one-shot release and stable ledger head.');
