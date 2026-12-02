#!/usr/bin/env node
'use strict';

const assert = require('node:assert/strict');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const { migrateAccountMarks } = require('../src/server/account-marks-migration');
const market = require('../src/server/faction-market');
const { createKromkaStateStore } = require('../src/server/kromka-state-store');
const CAP = 1000000000, PREFIX = 'roa-account-overflow-';
const root = path.resolve(os.tmpdir()), directory = fs.mkdtempSync(path.join(root, PREFIX));
const clone = value => structuredClone(value);
const quantity = (rows, id) => rows.filter(row => row.id === id).reduce((sum, row) => sum + row.qty, 0);
const setRows = (rows, id, qty) => [...rows.filter(row => row.id !== id), ...(qty ? [{ id, qty }] : [])];

function fixture({ accountMarks = 900000000, legacy = 200000000, flag = false } = {}) {
  const account = { marks: accountMarks, sin: 4 }, player = {
    inventory: [{ id: 'silver', qty: legacy }, { id: 'scrap', qty: 2 }], marksOnAccount: flag };
  const book = market.normalizeMarketStore({ shelves: { fixture_character: { silver: 7, items: [] } } });
  let calls = 0, reserved = 0, rolledBack = 0;
  const options = { maxMarks: CAP, inventoryQty: quantity, inventorySetRows: setRows,
    reserveOverflow(amount) {
      calls++; reserved += amount;
      const previous = book.shelves;
      book.shelves = clone(book.shelves);
      market.creditShelfSilver(book, 'fixture_character', amount);
      return () => { rolledBack++; book.shelves = previous; };
    } };
  return { account, player, book, options, stats: () => ({ calls, reserved, rolledBack }) };
}
function shelf(f) { return market.shelfFor(f.book, 'fixture_character').silver; }
function persisted(f) {
  return { accounts: { fixture_user: clone(f.account) }, characters: { fixture_user: {
    fixture_character: { state: { inventory: Object.fromEntries(f.player.inventory
      .filter(row => !f.player.marksOnAccount || row.id !== 'silver').map(row => [row.id, row.qty])) } }
  } }, markets: { books: { fixture_city: clone(f.book) } } };
}
function totalSaved(value) {
  return value.accounts.fixture_user.marks
    + Number(value.characters.fixture_user.fixture_character.state.inventory.silver || 0)
    + value.markets.books.fixture_city.shelves.fixture_character.silver;
}

try {
  // No reserve adapter must refuse rather than erase known physical currency.
  {
    const f = fixture(), before = clone({ player: f.player, account: f.account, book: f.book });
    let persisted = false;
    const { reserveOverflow, ...options } = f.options;
    assert.equal(migrateAccountMarks(f.player, f.account, { ...options,
      persist: () => { persisted = true; return true; } }), false);
    assert.equal(persisted, false);
    assert.deepEqual(clone({ player: f.player, account: f.account, book: f.book }), before);
  }

  // A false result or thrown pre-prepare write restores every staged owner.
  for (const throwing of [false, true]) {
    const f = fixture(), inventory = f.player.inventory, shelves = f.book.shelves;
    delete f.player.marksOnAccount;
    let errorReported = false;
    assert.equal(migrateAccountMarks(f.player, f.account, { ...f.options,
      persist() { if (throwing) throw new Error('before prepare'); return false; },
      onError() { errorReported = true; throw new Error('reporter failed'); } }), false);
    assert.equal(f.account.marks, 900000000);
    assert.equal(f.player.inventory, inventory); assert.equal(f.book.shelves, shelves);
    assert.equal(Object.hasOwn(f.player, 'marksOnAccount'), false);
    assert.equal(shelf(f), 7); assert.equal(f.stats().rolledBack, 1);
    assert.equal(errorReported, throwing);
    assert.equal(migrateAccountMarks(f.player, f.account, { ...f.options, persist: () => true }), true);
    assert.equal(f.account.marks, CAP); assert.equal(quantity(f.player.inventory, 'silver'), CAP);
    assert.equal(shelf(f), 100000007); assert.equal(totalSaved(persisted(f)), 1100000007);
    const after = clone(persisted(f)), callbacks = f.stats().calls;
    assert.equal(migrateAccountMarks(f.player, f.account, { ...f.options,
      persist: () => { throw new Error('already migrated'); } }), true);
    assert.equal(f.stats().calls, callbacks); assert.deepEqual(persisted(f), after);
    assert.equal(f.book.metrics.issued, 0, 'A reserved transfer was counted as new issuance');
  }

  // Publish a real joint intent, then block the recipient-file replacement.
  // Accepted prepare preserves all staged owners; cold replay completes them.
  {
    const f = fixture(), savesFile = path.join(directory, 'saves.json');
    const journalFile = path.join(directory, 'journal.json'), usersFile = path.join(directory, 'users.json');
    const initial = persisted(f); fs.writeFileSync(savesFile, JSON.stringify(initial));
    let blocked = true;
    function writer(file, data) {
      const tmp = `${file}.tmp`; fs.writeFileSync(tmp, JSON.stringify(data));
      try {
        if (blocked && file === savesFile) throw new Error('after prepare');
        fs.renameSync(tmp, file);
      } finally { if (fs.existsSync(tmp)) fs.unlinkSync(tmp); }
    }
    const store = createKromkaStateStore({ fs, writeJsonAtomic: writer, journalFile, usersFile, savesFile,
      durableIntent: true });
    assert.equal(migrateAccountMarks(f.player, f.account, { ...f.options,
      persist: () => store.commit({ saves: persisted(f) }, 'account-marks-overflow') }), true);
    assert.equal(store.needsRecovery(), true); assert.equal(f.stats().rolledBack, 0);
    assert.deepEqual(JSON.parse(fs.readFileSync(savesFile)), initial);
    assert.equal(f.account.marks, CAP); assert.equal(shelf(f), 100000007);
    blocked = false;
    const cold = createKromkaStateStore({ fs, writeJsonAtomic: writer, journalFile, usersFile, savesFile,
      durableIntent: true });
    assert.equal(cold.recover(), true); assert.equal(fs.existsSync(journalFile), false);
    const restored = JSON.parse(fs.readFileSync(savesFile));
    assert.equal(totalSaved(restored), totalSaved(initial));
    assert.equal(restored.accounts.fixture_user.marks, CAP);
    assert.equal(restored.characters.fixture_user.fixture_character.state.inventory.silver, undefined);
    assert.equal(restored.markets.books.fixture_city.shelves.fixture_character.silver, 100000007);
    const returning = { inventory: [{ id: 'scrap', qty: 2 }] };
    assert.equal(migrateAccountMarks(returning, restored.accounts.fixture_user, { ...f.options,
      persist: () => { throw new Error('No new legacy cash on restart'); } }), true);
    assert.equal(f.stats().calls, 1); assert.equal(quantity(returning.inventory, 'silver'), CAP);
  }

  // An over-cap saved account with no character cash also needs a real reserve.
  {
    const f = fixture({ accountMarks: 1100000000, legacy: 0 }); let persisted = false;
    assert.equal(migrateAccountMarks(f.player, f.account, { ...f.options,
      persist: () => { persisted = true; return true; } }), true);
    assert(persisted); assert.equal(f.account.marks, CAP); assert.equal(shelf(f), 100000007);
  }
  // Existing ordinary migrations keep their previous interface and balances.
  {
    const f = fixture({ accountMarks: 1000, legacy: 500 });
    const { reserveOverflow, ...options } = f.options;
    assert.equal(migrateAccountMarks(f.player, f.account, { ...options, persist: () => true }), true);
    assert.equal(f.account.marks, 1500); assert.equal(shelf(f), 7);
  }
  {
    const f = fixture({ accountMarks: Number.MAX_SAFE_INTEGER, legacy: 1 });
    const before = clone({ player: f.player, account: f.account, book: f.book });
    assert.throws(() => migrateAccountMarks(f.player, f.account, { ...f.options, persist: () => true }), /safe integer/);
    assert.deepEqual(clone({ player: f.player, account: f.account, book: f.book }), before);
    assert.equal(f.stats().calls, 0);
  }
  console.log('Account marks overflow OK: actual shelf reserve, exact money conservation, refusal without reserve, pre-prepare rollback/retry, accepted journal/restart, no recredit, legacy-free over-cap account and unchanged ordinary migration.');
} finally {
  const resolved = path.resolve(directory);
  if (path.dirname(resolved) !== root || !path.basename(resolved).startsWith(PREFIX))
    throw new Error('Unsafe fixture cleanup path');
  fs.rmSync(resolved, { recursive: true, force: true });
}
