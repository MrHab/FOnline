#!/usr/bin/env node
'use strict';
// Temporary local server for the native game-entry probe. Never uses user saves.
process.env.NODE_ENV = 'test';
process.env.KROMKA_TEST_TRAVEL = '1';
const fs = require('node:fs');
const path = require('node:path');
const assert = require('node:assert/strict');
const h = require('./check-combat-runtime');
const zoneWalk = require('./lib/zone-walk');
const folder = path.resolve(__dirname, '../unity-client/Library/GameEntryProbe');
const fixture = path.join(folder, 'server.json');
const stop = path.join(folder, 'stop');
const locationId = process.env.GAME_ENTRY_LOCATION || 'sluiceCity';
const sleep = ms => new Promise(resolve => setTimeout(resolve, ms));
(async () => {
  let account;
  try {
    fs.mkdirSync(folder, { recursive: true });
    if (fs.existsSync(fixture)) throw new Error('An entry fixture already exists; do not start a duplicate');
    if (fs.existsSync(stop)) fs.unlinkSync(stop);
    await h.startServer();
    account = await h.registerAccount('entry', Date.now().toString(36));
    await h.connectAndJoin(account);
    h.closeSocket(account); await sleep(200);
    const logout = await h.request('/api/auth/logout', { method: 'POST', headers: { Authorization: `Bearer ${account.token}`, 'X-Device-Id': account.deviceId, 'X-Client-Instance-Id': account.clientInstanceId }, json: {} });
    assert.equal(logout.statusCode, 200);
    const locationResponse = await h.request('/api/locations/' + encodeURIComponent(locationId));
    assert.equal(locationResponse.statusCode, 200);
    const definition = JSON.parse(locationResponse.body).location;
    const focus = process.env.GAME_ENTRY_ROAD;
    const road = focus && definition.objects.find(row => row.id === focus && row.model === 'roadTile' && row.tags?.includes('city-street'));
    if (focus) assert(road, 'Requested entry road is not an authored city street');
    let spawn = road?.position || definition.entryFromWorld || definition.spawn;
    if (process.env.GAME_ENTRY_POINT) {
      const point = process.env.GAME_ENTRY_POINT.split(',').map(Number);
      assert.equal(point.length, 2, 'GAME_ENTRY_POINT must contain x,z');
      assert(point.every(Number.isFinite), 'GAME_ENTRY_POINT coordinates must be finite');
      assert(Math.abs(point[0]) < definition.map.width / 2 && Math.abs(point[1]) < definition.map.depth / 2,
        'GAME_ENTRY_POINT must be inside the location');
      spawn = { x: point[0], z: point[1] };
    }
    assert(Number.isFinite(spawn?.x) && Number.isFinite(spawn?.z), 'Missing authored entry for the fixture');
    await h.stopServer();
    // The centre of a sector may be a lake: use its actual authored arrival.
    zoneWalk.placeInZone(h, { entry: account }, 'entry', locationId, spawn);
    const users = JSON.parse(fs.readFileSync(path.join(h.DATA_DIR, 'users.json')));
    const savesFile = path.join(h.DATA_DIR, 'saves.json');
    const saves = JSON.parse(fs.readFileSync(savesFile));
    const row = saves.characters[users.users[account.login].id][account.characterId];
    if (process.argv.includes('--artifacts')) {
      row.state.kromkaOnboarding = { version: 2, phase: 'complete', stepId: '', tutorialCompleted: true, missionCompleted: true };
      Object.assign(row.state.inventory, { artifactBelt4: 1, artifactSpring: 1, artifactShell: 1, artifactMemory: 1 });
      row.state.equipment.artifactBelt = 'artifactBelt4';
      row.state.artifactRecords = ['spring', 'shell', 'memory'].map(type => ({
        id: 'flow_' + type, typeId: type, itemId: 'artifact' + type[0].toUpperCase() + type.slice(1),
        tier: 2, stabilized: true, revealed: true, hot: false
      }));
      row.state.artifactSlots = process.argv.includes('--targeted') ? ['flow_shell', 'flow_spring', 'flow_memory'] : ['flow_shell'];
      row.state.artifactRuntime = {};
      row.state.quickbarSlots = process.argv.includes('--targeted') ? ['flow_shell', 'flow_spring', 'flow_memory'] : [];
    }
    row.summary = { ...row.summary, locationId };
    fs.writeFileSync(savesFile, JSON.stringify(saves));
    await h.startServer();
    assert.equal((await h.request('/health')).statusCode, 200);
    fs.writeFileSync(fixture, JSON.stringify({ baseUrl: h.baseUrl(), login: account.login, password: account.password, location: locationId }));
    console.log('Isolated game-entry fixture ready; /health 200; temporary account, data and ephemeral port.');
    const end = Date.now() + 20 * 60 * 1000;
    let traced = 0, lastHealthAt = Date.now();
    while (Date.now() < end && !fs.existsSync(stop)) {
      if (process.env.GAME_ENTRY_TRACE_LOGS === '1') {
        const logs = h.serverLogs();
        if (logs.length > traced) { process.stdout.write(logs.slice(traced)); traced = logs.length; }
      }
      if (Date.now() - lastHealthAt >= 5000) {
        try { assert.equal((await h.request('/health')).statusCode, 200); }
        catch (error) { throw new Error('Isolated server stopped during browser review: ' + error.message); }
        lastHealthAt = Date.now();
      }
      await sleep(500);
    }
  } finally {
    h.closeSocket(account); await h.stopServer(); h.cleanupSync();
    if (fs.existsSync(fixture)) fs.unlinkSync(fixture);
    if (fs.existsSync(stop)) fs.unlinkSync(stop);
  }
})().catch(error => { console.error(error.message); console.error(h.serverLogs().slice(-3000)); process.exitCode = 1; });
