#!/usr/bin/env node
'use strict';

// Production Socket.IO handler and durable saves, using only a disposable DATA_DIR.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const h = require('./check-combat-runtime');
const qty = require('./lib/authoritative-quantity');
const locationId = 'containerIncomeFixture';
let account;
const read = name => JSON.parse(fs.readFileSync(path.join(h.DATA_DIR, name), 'utf8'));
const write = (name, value) => fs.writeFileSync(path.join(h.DATA_DIR, name), JSON.stringify(value));
const pause = ms => new Promise(resolve => setTimeout(resolve, ms));

(async () => {
  try {
    await h.startServer();
    account = await h.registerAccount('income', Date.now().toString(36));
    await h.connectAndJoin(account);
    h.closeSocket(account); await pause(200); await h.stopServer();
    const users = read('users.json'), saves = read('saves.json');
    h.seedCharacterState(account, { locationId, spawnX: 0, spawnZ: 0,
      special: { str: 6, per: 6, end: 6, cha: 5, int: 5, agi: 6, luck: 5 } }, users, saves);
    const userId = users.users[account.login].id;
    saves.characters[userId][account.characterId].state.kromkaOnboarding = {
      version: 2, phase: 'complete', stepId: '', tutorialCompleted: true, missionCompleted: true
    };
    write('saves.json', saves);
    fs.mkdirSync(path.join(h.DATA_DIR, 'locations'), { recursive: true });
    write(`locations/${locationId}.json`, { schema: 'realm.location.v1', version: 1, id: locationId,
      name: 'Container income regression', safe: true, pvpMode: 'pve', noRespawn: true,
      enemyCap: 0, spawnCount: 0, map: { width: 80, depth: 80, origin: 'center' },
      ground: { preset: 'dryDirt' }, spawn: { x: 0, z: 0 }, objects: [],
      containers: [{ id: 'authored_box', kind: 'pveReward', name: 'Fixture box', tier: 'basic',
        tx: 20, tz: 20, x: 1, z: 0, sceneVisual: true, locked: false,
        loot: [{ id: 'ammo9', qty: 4 }] }] });
    await h.startServer();
    assert.equal((await h.request('/health')).statusCode, 200);
    assert(!h.serverLogs().includes('Sector static blocker cache unavailable'), 'Fresh cache must be accepted at startup');
    await h.connectAndJoin(account);
    assert.equal(account.join.locationId, locationId);
    const box = account.join.worldState.containers.find(row => row.defId === 'authored_box');
    assert(box, 'Authored fixture box reaches the actual client');
    const opened = await h.socketAck(account.socket, 'openWorldContainer', { id: box.id });
    assert(opened.ok, opened.error);
    assert.deepEqual(opened.container.loot, [{ id: 'ammo9', qty: 4 }]);
    const beforeAmmo = qty(account.join.self, 'ammo9');
    const partial = await h.socketAck(account.socket, 'lootWorldContainer', {
      id: box.id, requested: [{ id: 'ammo9', qty: 1 }]
    });
    assert(partial.ok, `${partial.error}; ${h.serverLogs().slice(-1200)}`);
    assert.equal(qty(partial.self, 'ammo9'), beforeAmmo + 1);
    assert.deepEqual(partial.container.loot, [{ id: 'ammo9', qty: 3 }]);
    const all = await h.socketAck(account.socket, 'lootWorldContainer', { id: box.id, mode: 'all' });
    assert(all.ok, all.error);
    assert.equal(qty(all.self, 'ammo9'), beforeAmmo + 4);
    assert.equal(all.empty, true);
    const replay = await h.socketAck(account.socket, 'lootWorldContainer', { id: box.id, mode: 'all' });
    assert.equal(replay.ok, false, 'An empty source cannot be claimed twice');
    h.closeSocket(account); await pause(200); await h.stopServer();
    await h.startServer(); await h.connectAndJoin(account);
    assert.equal(qty(account.join.self, 'ammo9'), beforeAmmo + 4);
    // This plain authored fixture has no PvE activity journal. The restart
    // contract here is the accepted character inventory; persistent bag-source
    // ownership is covered by check-legacy-npc-corpse-loot.js.
    assert(!/incomeSourceBefore is not defined|container is not defined|persistence failed/.test(h.serverLogs()));
    console.log('PASS container income network: /health, Socket.IO, partial/all claims, exact inventory deltas, same-room replay rejection, player inventory after restart, accepted static cache.');
  } finally {
    h.closeSocket(account); await h.stopServer(); h.cleanupSync();
  }
})().catch(error => { console.error(error.stack); console.error(h.serverLogs().slice(-2000)); process.exitCode = 1; });
