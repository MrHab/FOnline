#!/usr/bin/env node
'use strict';

const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const { io } = require('socket.io-client');
const h = require('./check-combat-runtime');

const root = path.resolve(__dirname, '..');
const economy = JSON.parse(fs.readFileSync(path.join(root, 'data/kromka/economy.json'), 'utf8'));
economy.worldModel.dangerEcology = true;
const economyFile = path.join(h.DATA_DIR, 'migration-economy.json');
fs.writeFileSync(economyFile, JSON.stringify(economy));
process.env.KROMKA_ECONOMY_FILE = economyFile;

const siteId = 'lair_z_06_10_1';
const destroyedAt = Date.now();
const startupBudget = Number(process.env.COMBAT_RUNTIME_WAIT_MS || 30000);
// Both cold starts must happen before the fixture's cooldown. The later
// step expires it explicitly and checks the move to the new anchor.
const refillAt = destroyedAt + Math.max(5 * 60000, 2 * startupBudget + 60000);
const old = { id: siteId, speciesId: 'raider_band', sx: 6, sy: 10,
  mode: 'pvpFullDrop', region: 'ore_arc', slot: 1, kind: 'lair',
  tx: 88, tz: 9, x: 17, z: -141, radius: 12,
  destroyedAt, refillAt,
  lootClaimed: false, loot: [{ id: 'ore', qty: 3 }], claimRoomId: '' };
const file = path.join(h.DATA_DIR, 'danger-ecology.json');
fs.writeFileSync(file, JSON.stringify({ version: 1, mapRevision: 'before-authored-anchors',
  nextId: 1, lairs: [old], groups: [] }));

const delay = ms => new Promise(resolve => setTimeout(resolve, ms));
const read = () => JSON.parse(fs.readFileSync(file, 'utf8'));
const connect = () => new Promise((resolve, reject) => {
  const socket = io(h.baseUrl(), { transports: ['websocket'], forceNew: true,
    reconnection: false, timeout: 3000 });
  socket.once('connect', () => { socket.close(); resolve(); });
  socket.once('connect_error', reject);
});

(async () => {
  await h.startServer();
  try {
    await connect();
    assert.equal((await fetch(`${h.baseUrl()}/health`)).status, 200);
    let state = null;
    for (let i = 0; i < 30; i++) {
      state = read();
      if (state.mapRevision !== 'before-authored-anchors') break;
      await delay(500);
    }
    assert(state && state.mapRevision !== 'before-authored-anchors',
      'The server migrates lairs to the new authored anchor revision.');
    const migrated = state.lairs.find(row => row.id === siteId);
    const authored = require('../data/kromka/open-world-alife.json').lairAnchors.find(row => row.id === siteId);
    assert(migrated && authored);
    const response = await fetch(`${h.baseUrl()}/api/locations/z_06_10`);
    assert.equal(response.status, 200);
    const publicZone = (await response.json()).location;
    const visible = publicZone.zone.lairs.find(row => row.id === siteId);
    assert.equal(publicZone.zone.lairs.length, 2, 'both fixed lairs have visible Unity dressing anchors');
    assert.deepEqual([visible.tx, visible.tz, visible.x, visible.z],
      [old.tx, old.tz, old.x, old.z], 'the unclaimed reward keeps its previous visible position until refill');
    assert.deepEqual([migrated.tx, migrated.tz, migrated.x, migrated.z],
      [old.tx, old.tz, old.x, old.z]);
    assert.deepEqual([migrated.pendingPlacement.tx, migrated.pendingPlacement.tz, migrated.pendingPlacement.speciesId],
      [authored.tx, authored.tz, authored.speciesId]);
    assert.equal(migrated.speciesId, old.speciesId);
    assert.equal(migrated.destroyedAt, old.destroyedAt);
    assert.equal(migrated.refillAt, old.refillAt);
    assert.deepEqual(migrated.loot, old.loot);
    assert.equal(state.lairs.filter(row => row.kind === 'lair').length, 239);
    await h.stopServer();
    await h.startServer();
    await connect();
    const restarted = read().lairs.find(row => row.id === siteId);
    assert.deepEqual([restarted.speciesId, restarted.tx, restarted.tz,
      restarted.destroyedAt, restarted.refillAt, restarted.loot],
    [old.speciesId, old.tx, old.tz, old.destroyedAt, old.refillAt, old.loot]);
    assert.deepEqual(restarted.pendingPlacement,migrated.pendingPlacement);
    await h.stopServer();
    const due=read();due.lairs.find(row=>row.id===siteId).refillAt=Date.now()-1;fs.writeFileSync(file,JSON.stringify(due));
    await h.startServer();await connect();
    let refilled;
    for(let i=0;i<30;i++){refilled=read().lairs.find(row=>row.id===siteId);if(!refilled.pendingPlacement)break;await delay(500);}
    assert(!refilled.pendingPlacement);
    assert.deepEqual([refilled.tx,refilled.tz,refilled.speciesId],[authored.tx,authored.tz,authored.speciesId]);
    const updated=(await (await fetch(`${h.baseUrl()}/api/locations/z_06_10`)).json()).location.zone.lairs.find(row=>row.id===siteId);
    assert.deepEqual([updated.tx,updated.tz,updated.speciesId],[authored.tx,authored.tz,authored.speciesId]);
    assert.equal(read().groups.filter(group=>group.lairId===siteId).length,1);
    console.log('PASS 239 stable lair IDs: deferred species/position, loot and cooldown across two starts; one group at the authored site after refill; health and Socket.IO');
  } finally {
    await h.stopServer();
    h.cleanupSync();
  }
})().catch(async error => {
  console.error(error);
  console.error(h.serverLogs().slice(-3000));
  await h.stopServer();
  h.cleanupSync();
  process.exitCode = 1;
});
