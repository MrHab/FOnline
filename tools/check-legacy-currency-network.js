#!/usr/bin/env node
'use strict';

// Only the harness's isolated runtime directory and random local port are used.
const fs = require('node:fs');
const path = require('node:path');
const assert = require('node:assert/strict');
const h = require('./check-combat-runtime');
const caches = require('../src/server/exploration-caches');
const legacy = require('../src/server/legacy-loot-currency');
const accounts = {};
const delay = ms => new Promise(resolve => setTimeout(resolve, ms));

(async () => {
  try {
    await h.bootstrapCharacters(accounts);
    const users = JSON.parse(fs.readFileSync(path.join(h.DATA_DIR, 'users.json')));
    const savesPath = path.join(h.DATA_DIR, 'saves.json');
    const saves = JSON.parse(fs.readFileSync(savesPath));
    const account = accounts.trade, userId = users.users[account.login].id;
    const characterId = account.characterId, now = Date.now();
    delete saves.characters[userId][characterId].state.inventory.silver;
    saves.accounts[userId] = { sin: 0, marks: 100, premiumUntil: now + 3600000 };
    const opened = caches.stageOpen(caches.normalizeState(), { ownerId: `character:${characterId}`,
      locationId: 'legacy_fixture_room', defId: 'legacy_cache', now: now - 1000,
      loot: [{ id: 'silver', qty: 13 }, { id: 'water', qty: 2 }] });
    assert(opened.state && Object.keys(opened.state.entries).length === 1);
    saves.explorationCaches = opened.state;
    saves.lootBags.legacy_fixture_room = [{ id: 'legacy_player_bag', sourceType: 'player', sourceId: characterId,
      createdAt: now - 500, expiresAt: now + 3600000, loot: [{ id: 'silver', qty: 29 }, { id: 'water', qty: 1 }] }];
    saves.worldBosses = { legacy_boss: { defeatedAt: now - 500,
      reward: { contents: { cache: { loot: [{ id: 'silver', qty: 7 }, { id: 'water', qty: 3 }] } } } } };
    delete saves.legacyCurrencyMigration;
    delete saves.monetaryLedger; // Explicit imported opening for the authored fixture's new cash.
    fs.writeFileSync(savesPath, JSON.stringify(saves));
    const ecologyFile = path.join(h.DATA_DIR, 'danger-ecology.json');
    fs.writeFileSync(ecologyFile, JSON.stringify({ version: 1, groups: [], lairs: [
      { id: 'legacy_lair', destroyedAt: 0, lootClaimed: false,
        loot: [...Array.from({ length: 18 }, () => ({ id: 'water', qty: 1 })), { id: 'silver', qty: 20000 }] }
    ] }));
    for (let run = 0; run < 2; run++) {
      await h.startServer(); // Includes an actual /health request.
      await h.connectAndJoin(account); // Actual Socket.IO authentication and join.
      assert.equal(account.join.self.account.marks, 142, 'Historical 42 marks must be transferred exactly once without premium');
      assert(!account.join.self.inventory.some(row => row.id === 'silver'));
      await delay(200);
      const disk = JSON.parse(fs.readFileSync(savesPath));
      assert.equal(disk.accounts[userId].marks, 142);
      assert.equal(legacy.pendingCredits(disk.legacyCurrencyMigration).length, 0);
      const held = Object.values(disk.legacyCurrencyMigration.holds);
      const rawLair = Object.values(disk.legacyCurrencyMigration.sourceQuarantine)
        .find(row => row.rawOrigin.sourceId === 'legacy_lair');
      assert.equal(rawLair.heldMarks, 20000, 'Unproven raw cash beyond the old loot limit must survive normalization');
      assert.equal(held.find(row => row.origin.kind === 'boss').heldMarks, 7);
      assert.deepEqual(disk.lootBags.legacy_fixture_room[0].loot, [{ id: 'water', qty: 1 }]);
      const entry = Object.values(disk.explorationCaches.entries)[0];
      assert.deepEqual(entry.loot, [{ id: 'water', qty: 2 }]);
      h.closeSocket(account);
      await h.stopServer();
    }
    const overflowSaves = JSON.parse(fs.readFileSync(savesPath));
    overflowSaves.accounts[userId].marks = 1100000000;
    overflowSaves.characters[userId][characterId].state.inventory = [
      { id: 'silver', qty: 600000000 }, { id: 'silver', qty: 600000000 }
    ];
    delete overflowSaves.monetaryLedger; // New explicit imported opening for this independent overflow fixture.
    fs.writeFileSync(savesPath, JSON.stringify(overflowSaves));
    for (let run = 0; run < 2; run++) {
      await h.startServer(); await h.connectAndJoin(account);
      assert.equal(account.join.self.account.marks, 1000000000);
      const disk = JSON.parse(fs.readFileSync(savesPath));
      const books = Object.values(disk.markets?.books || {});
      if (disk.market) books.push(disk.market);
      const shelves = books.reduce((sum, book) => sum + Number(book.shelves?.[characterId]?.silver || 0), 0);
      assert.equal(shelves, 1300000000, 'Both raw account and duplicate bag rows must survive the cap exactly once');
      h.closeSocket(account); await h.stopServer();
    }
    console.log('Legacy currency network OK: /health + real Socket.IO, account142 without premium, unknown raw20000 retained before normalization, account1b+shelf1.3b preserves raw balances, cold restarts without repayment.');
  } finally {
    for (const account of Object.values(accounts)) h.closeSocket(account);
    await h.stopServer(); h.cleanupSync();
  }
})().catch(error => {
  console.error(error.stack || error);
  const logs = h.serverLogs(); if (logs) console.error(logs.slice(-3000));
  process.exitCode = 1;
});
