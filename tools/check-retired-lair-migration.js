'use strict';
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const eco = require('../src/server/danger-ecology');
const alife = require('../src/server/open-world-alife');
const terrain = require('../src/server/sector-terrain');
const catalog = alife.normalizeCatalog(require('../data/kromka/open-world-alife.json'));
const anchor = catalog.lairAnchorsById.lair_z_10_13_0;
assert(anchor.retireImmediately && anchor.enabled === false);
assert(!terrain.isWaterAt(anchor.locationId, anchor.x, anchor.z, .6), 'Retired reward fallback must be dry');
const config = eco.normalizeEcologyConfig(require('../data/kromka/danger-ecology.json'));
const state = eco.emptyEcologyState('old');
const old = { id: anchor.id, speciesId: 'dustling_brood', enabled: true,
  sx: 10, sy: 13, mode: 'pve', kind: 'lair', slot: 0, tx: 151, tz: 123, x: 143, z: 87,
  refillAt: Date.now() + 600000, destroyedAt: Date.now(), lootClaimed: false,
  loot: [{ id: 'ore', qty: 3 }], rewardMarketSettled: true,
  blackMarketLoot: { reward: 'retained' }, itemRuntimeRecords: { retained: { provenance: 'same' } },
  pendingPlacement: { ...anchor, speciesId: 'dustling_brood' } };
state.lairs.set(old.id, structuredClone(old));
const group = eco.spawnGroup(state, config, old, Date.now(), () => .5, () => ({ maxHp: 100 }));
group.members.forEach((m, i) => { m.hp = 15 + i; });
const beforeGroup = structuredClone(group);
state.lairs.set('ordinary', { ...structuredClone(old), id: 'ordinary' });
const ordinary = structuredClone(state.lairs.get('ordinary'));
assert(alife.reconcileRetiredLairs(state, catalog.lairAnchors) > 0);
const retired = state.lairs.get(old.id);
assert.equal(retired.enabled, false); assert(!retired.pendingPlacement);
assert.deepEqual([retired.x, retired.z], [anchor.x, anchor.z]);
for (const key of ['refillAt', 'destroyedAt', 'lootClaimed', 'loot', 'rewardMarketSettled', 'blackMarketLoot', 'itemRuntimeRecords'])
  assert.deepEqual(retired[key], old[key], 'Lost retired reward state: ' + key);
assert.deepEqual(group, { ...beforeGroup, lairId: '' });
assert.deepEqual(state.lairs.get('ordinary'), ordinary);
assert.equal(alife.reconcileRetiredLairs(state, catalog.lairAnchors), 0, 'Retirement must be idempotent');
retired.tx = 0; retired.tz = 0;
assert(alife.reconcileRetiredLairs(state, catalog.lairAnchors) > 0);
assert.deepEqual([retired.tx, retired.tz], [anchor.tx, anchor.tz], 'Reward tile must follow its world position');
if (process.argv.includes('--unit-only')) {
  console.log('PASS immediate lair retirement: dry fallback, matching reward tile, resident HP, full reward ledger and idempotence');
  process.exit(0);
}

const h = require('./check-combat-runtime');
const { io } = require('socket.io-client');
const economy = structuredClone(require('../data/kromka/economy.json'));
economy.worldModel.dangerEcology = true;
const economyFile = path.join(h.DATA_DIR, 'retirement-economy.json');
fs.writeFileSync(economyFile, JSON.stringify(economy));
process.env.KROMKA_ECONOMY_FILE = economyFile;
const ecologyFile = path.join(h.DATA_DIR, 'danger-ecology.json');
const seed = eco.emptyEcologyState('before-retirement');
seed.lairs.set(old.id, { ...structuredClone(old), loot: [], blackMarketLoot: null, itemRuntimeRecords: {} });
const resident = eco.spawnGroup(seed, config, old, Date.now(), () => .5, () => ({ maxHp: 100 }));
resident.members.forEach((m, i) => { m.hp = 15 + i; });
fs.writeFileSync(ecologyFile, JSON.stringify(eco.serializeEcologyState(seed)));
(async () => {
  try {
    await h.startServer();
    assert.equal((await fetch(h.baseUrl() + '/health')).status, 200);
    await new Promise((resolve, reject) => {
      const socket = io(h.baseUrl(), { transports: ['websocket'], reconnection: false });
      socket.once('connect', () => { socket.close(); resolve(); });
      socket.once('connect_error', error => { socket.close(); reject(error); });
    });
    const response = await fetch(h.baseUrl() + '/api/locations/z_10_13');
    assert.equal(response.status, 200);
    const location = (await response.json()).location;
    assert(!location.zone.lairs.some(row => row.id === anchor.id), 'Retired underwater model still sent to Unity');
    let saved;
    const deadline = Date.now() + 40000;
    do {
      saved = JSON.parse(fs.readFileSync(ecologyFile));
      if (saved.lairs.find(row => row.id === anchor.id)?.enabled === false) break;
      await new Promise(resolve => setTimeout(resolve, 250));
    } while (Date.now() < deadline);
    const site = saved.lairs.find(row => row.id === anchor.id);
    assert.equal(site.enabled, false); assert(!site.pendingPlacement);
    const roaming = saved.groups.find(row => row.id === resident.id);
    assert(roaming, 'Retirement deleted live residents');
    assert.equal(roaming.lairId, '');
    assert.deepEqual(roaming.members.map(m => [m.id, m.hp]), resident.members.map(m => [m.id, m.hp]));
    console.log('PASS retired Shandor lair: no underwater model, dry reward fallback, live HP and reward ledger preserved, ordinary migrations unchanged; real server, health and Socket.IO');
  } finally { await h.stopServer(); h.cleanupSync(); }
})().catch(error => { console.error(error); console.error(h.serverLogs().slice(-1500)); process.exitCode = 1; });
