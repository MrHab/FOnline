'use strict';

const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const { createHash } = require('node:crypto');
const legacyLootCurrency = require('../src/server/legacy-loot-currency');
const { accountFor: sinAccountFor } = require('../src/server/account-sin');
const explorationCaches = require('../src/server/exploration-caches');
const { createRuntime, clone } = require('./check-world-economic-mutation');
const source = fs.readFileSync(path.join(__dirname, '../server.js'), 'utf8').replace(/\r\n/g, '\n');
function production(name) {
  const start = source.indexOf(`function ${name}(`), end = source.indexOf('\n}', start);
  assert(start >= 0 && end > start, name);
  return source.slice(start, end + 2);
}

for (const fault of ['', 'before-journal', 'before-saves', 'after-saves']) {
  const r = createRuntime({ playerMarks: 10, secondMarks: 20 });
  try {
    const c = r.context, saved = r.savesDb;
    saved.characters.user_one.char_alt = { state: { inventory: {} } };
    saved.characters.offline = { char_offline: { state: { inventory: {} } } };
    saved.accounts.offline = { marks: 999999998, sin: 0, premiumUntil: Date.now() + 3600000 };
    const key = createHash('sha256').update(JSON.stringify([
      'roa.explorationCache.v1', 'character:char_alt', 'site', 'cache'
    ])).digest('hex');
    saved.explorationCaches = { version: 1, entries: { [key]: {
      ownerId: 'character:char_alt', locationId: 'site', defId: 'cache', openedAt: 100,
      loot: [{ id: 'silver', qty: 13 }, { id: 'water', qty: 2 }]
    } } };
    saved.lootBags = { site: [
      { id: 'personal', sourceType: 'player', sourceId: 'char_offline', createdAt: 200,
        expiresAt: Date.now() + 3600000, loot: [{ id: 'silver', qty: 7 }] },
      { id: 'unknown', sourceType: 'npc', sourceId: 'socket_not_character', createdAt: 200,
        expiresAt: Date.now() + 3600000, loot: [{ id: 'silver', qty: 17 }] }
    ] };
    Object.assign(c, { legacyLootCurrency, sinAccountFor, serverAccountSinActive: () => true,
      ZONE_RUNTIME: { cityOf: id => id === 'settlement' ? {} : null },
      serverAuctionStore: () => saved.market, marketCreditShelfSilver: (book, owner, marks) => {
        const shelf = book.shelves[owner] ||= { silver: 0, items: [] }; shelf.silver += marks;
      } });
    for (const name of ['serverSinAccountFor', 'serverPayMarketProceeds', 'serverQueueMonetaryRecipient',
      'serverReleaseLegacyCurrencyCredits']) vm.runInContext(production(name), c);
    const migration = legacyLootCurrency.stageMigration({ saves: saved, world: r.world, now: 300 });
    assert.equal(migration.flows.transferred, 37);
    assert.equal(migration.credits.length, 2);
    Object.assign(saved, migration.saves);
    c.persistSaves();
    const beforeLedger = clone(saved.monetaryLedger.totals);
    if (fault) r.fault(fault);
    const pay = () => c.serverRunWorldEconomicMutation([], () => ({ paid: c.serverReleaseLegacyCurrencyCredits() }));
    if (fault === 'before-journal') {
      assert.throws(pay, /Injected/);
      assert.equal(r.player.inventory.find(row => row.id === 'silver').qty, 23);
      assert.equal(r.read('saves').accounts.user_one.marks, 10);
      assert.equal(legacyLootCurrency.pendingCredits(saved.legacyCurrencyMigration).length, 0);
      r.clearFault(); c.persistSaves();
    } else {
      assert.equal(pay().paid, 2);
      r.clearFault(); c.serverRequireStateRecovery();
    }
    const disk = r.read('saves');
    assert.equal(disk.accounts.user_one.marks, 23, 'Alternate participating character pays the live account holder');
    assert.equal(disk.accounts.offline.marks, 1000000000);
    assert.equal(disk.market.shelves.char_offline.silver, 5, 'Actual overflow remains on its own shelf');
    assert.equal(Object.values(disk.legacyCurrencyMigration.holds).reduce((sum, hold) => sum + hold.heldMarks, 0), 17);
    assert.equal(disk.monetaryLedger.totals.issued, beforeLedger.issued, 'Legacy transfer must not create money');
    assert.equal(disk.monetaryLedger.totals.burned, beforeLedger.burned);
    assert.equal(disk.monetaryLedger.totals.transferred - beforeLedger.transferred, 20);
    assert.equal(c.serverReleaseLegacyCurrencyCredits(), 0, 'Saved and live replay cannot repay');
    assert.equal(disk.explorationCaches.entries[key].loot[0].id, 'water');
    assert.equal(disk.explorationCaches.entries[key].loot[0].qty, 2);
    assert.equal(r.read('saves').accounts.user_one.marks, 23);
  } finally { r.cleanup(); }
}
{
  const r = createRuntime({ playerMarks: 0 });
  try {
    const c = r.context;
    Object.assign(c, { migrateAccountMarks: require('../src/server/account-marks-migration').migrateAccountMarks,
      ZONE_RUNTIME: { cityOf: id => id === 'settlement' ? {} : null },
      serverAuctionStore: () => r.savesDb.market, serverSavedEquipment: () => ({ weapon: 'water' }),
      marketCreditShelfSilver: require('../src/server/faction-market').creditShelfSilver });
    for (const name of ['serverBagInventoryFromSavedState', 'serverInventorySetRows', 'serverLoadAccountMarks'])
      vm.runInContext(production(name), c);
    r.savesDb.accounts.user_one.marks = 900000000;
    r.player.marksOnAccount = false;
    r.player.inventory = c.serverBagInventoryFromSavedState({ inventory: [
      { id: 'silver', qty: 600000000 }, { id: 'silver', qty: 600000000 }, { id: 'water', qty: 2 }
    ] });
    assert.equal(c.serverExactLegacyMarks(r.player.inventory), 1200000000,
      'Raw currency must survive item sanitizer and equipment subtraction');
    r.savesDb.monetaryLedger = c.monetaryLedger.initialize(c.serverMonetaryCustody(),
      c.serverMonetaryCounterSources(), Date.now());
    assert.equal(c.serverLoadAccountMarks(r.player), true);
    assert.equal(r.read('saves').accounts.user_one.marks, 1000000000);
    assert.equal(r.read('saves').market.shelves.char_one.silver, 1100000000);
    assert.equal(c.serverExactLegacyMarks(r.player.inventory), 1000000000);
    assert.equal(c.serverLoadAccountMarks(r.player), true);
    c.persistSaves({ audit: true });
    assert.equal(r.savesDb.monetaryLedger.lastAudit.gap, 0);
    assert.throws(() => c.serverBagInventoryFromSavedState({ inventory: { silver: 1.5 } }), /safe balance/);
  } finally { r.cleanup(); }
}
console.log('Legacy cash persistence OK: real payout and loading adapters, exact raw money above stack limit, offline/alternate holder, overflow, no premium/issuance, pending retry, journal faults and replay.');
