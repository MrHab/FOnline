#!/usr/bin/env node
'use strict';
process.env.NODE_ENV = 'test'; process.env.KROMKA_TEST_TRAVEL = '1';
const fs = require('node:fs'); const path = require('node:path'); const assert = require('node:assert/strict');
const h = require('./check-combat-runtime'); const walk = require('./lib/zone-walk');
const folder = path.resolve(__dirname, '../unity-client/Library/StvorPopulationProbe');
const fixture = path.join(folder, 'server.json'), stop = path.join(folder, 'stop'), reload = path.join(folder, 'reload');
const delay = ms => new Promise(r => setTimeout(r, ms));
(async () => {
  let account;
  try {
    fs.mkdirSync(folder, { recursive: true });
    if (fs.existsSync(fixture)) throw new Error('Stvor fixture already exists');
    if (fs.existsSync(stop)) fs.unlinkSync(stop);
    await h.startServer(); account = await h.registerAccount('stvor', Date.now().toString(36));
    await h.connectAndJoin(account); h.closeSocket(account); await delay(200);
    const logout = await h.request('/api/auth/logout', { method: 'POST', headers: { Authorization: `Bearer ${account.token}`, 'X-Device-Id': account.deviceId, 'X-Client-Instance-Id': account.clientInstanceId }, json: {} });
    assert.equal(logout.statusCode, 200); await h.stopServer();
    const city = require('../data/locations/sluiceCity.json');
    let reviewSpawn = city.spawn;
    if (process.argv.includes('--west-gate')) {
      // Seed only the disposable review save. The browser still walks to and
      // activates the real gate; no qaTravel shortcut is used for acceptance.
      const profile = JSON.parse(fs.readFileSync(path.resolve(__dirname,
        '../unity-client/Assets/Resources/RealmOfAshes/RuntimeSectors/sluiceCity.json')));
      const gate = profile.gates.find(g => g.side === 'west');
      assert.equal(profile.locationId, 'sluiceCity');
      assert.ok(Number.isFinite(gate?.entry?.x) && Number.isFinite(gate?.entry?.z));
      reviewSpawn = { x: gate.entry.x + 8, z: gate.entry.z };
    }
    walk.placeInZone(h, { stvor: account }, 'stvor', 'sluiceCity', reviewSpawn);
    const users = JSON.parse(fs.readFileSync(path.join(h.DATA_DIR, 'users.json')));
    const savesPath = path.join(h.DATA_DIR, 'saves.json'), saves = JSON.parse(fs.readFileSync(savesPath));
    const userId = users.users[account.login].id;
    const row = saves.characters[userId][account.characterId];
    const state = row.state;
    if (process.argv.includes('--frontend')) {
      state.characterProfile.appearance = { schema: 'realm.character-appearance.v1', sex: 'male', hairId: 'short_crop', skinToneId: 'skin_03', hairColorId: 'hair_03' };
      row.summary.appearance = state.characterProfile.appearance;
      state.equipment = { ...state.equipment, weapon: 'ui_pistol_frontend_123', armor: 'leather', helmet: 'helmet', boots: 'boots', backpack: 'backpack' };
      state.inventory = { ...state.inventory, ui_pistol_frontend_123: 1, leather: 1, helmet: 1, boots: 1, backpack: 1 };
      state.itemRuntime = { ...state.itemRuntime, ui_pistol_frontend_123: { baseId: 'pistol', condition: 100, loaded: 0, createdAt: Date.now() } };
      const femaleId = account.characterId + '_f';
      const female = structuredClone(row);
      female.id = femaleId;
      female.state.characterProfile.serverCharacterId = femaleId;
      female.state.characterProfile.name = 'Марина';
      female.state.characterProfile.appearance = { ...state.characterProfile.appearance, sex: 'female' };
      female.state.equipment = { ...state.equipment, weapon: 'knife' };
      female.state.inventory = { ...state.inventory, knife: 1 };
      female.summary = { ...female.summary, id: femaleId, name: 'Марина', appearance: female.state.characterProfile.appearance };
      saves.characters[userId][femaleId] = female;
    }
    // Municipal review uses an experienced character. Tutorial rendering is a
    // separate contract; the authoritative fixture must not present caravan
    // lessons while the reviewer is already standing in Stvor.
    state.kromkaOnboarding = { version: 2, phase: 'complete', stepId: '', tutorialCompleted: true, missionCompleted: true };
    row.summary = { ...row.summary, locationId: 'sluiceCity' };
    saves.accounts[userId].marks = 10000;
    state.inventory = { ...state.inventory, boots: Math.max(1, Number(state.inventory?.boots || 0)) };
    if (process.argv.includes('--bank')) {
      state.inventory.culinaryHerbs = 3;
      state.factionStorages = { ...state.factionStorages, uprava: { culinaryHerbs: 2 } };
    }
    if (process.argv.includes('--workshop-crafting')) Object.assign(state.inventory, { metalBar: 4, plank: 4 });
    delete state.inventory.silver;
    state.player.itemConditions = { ...state.player.itemConditions, boots: 45 };
    state.player.hp = Math.max(1, Number(state.player.maxHp || 100) - 20);
    state.player.injuries = { brokenArm: true };
    fs.writeFileSync(savesPath, JSON.stringify(saves));
    await h.startServer(); assert.equal((await h.request('/health')).statusCode, 200);
    // Prove the seeded save can really join before spending a Unity run on it.
    const login = await h.request('/api/auth/login', { method: 'POST', json: { login: account.login, password: account.password, deviceId: account.deviceId, clientInstanceId: account.clientInstanceId } });
    assert.equal(login.statusCode, 200); account.token = JSON.parse(login.body).token;
    await h.connectAndJoin(account); assert.equal(account.join.self.locationId, 'sluiceCity');
    if (process.argv.includes('--west-gate')) {
      assert.ok(Math.hypot(account.join.self.x - reviewSpawn.x, account.join.self.z - reviewSpawn.z) < 2,
        'Review character did not join at the authored west-gate approach');
    }
    h.closeSocket(account); await delay(200);
    const endPreflight = await h.request('/api/auth/logout', { method: 'POST', headers: { Authorization: `Bearer ${account.token}`, 'X-Device-Id': account.deviceId, 'X-Client-Instance-Id': account.clientInstanceId }, json: {} });
    assert.equal(endPreflight.statusCode, 200);
    fs.writeFileSync(fixture, JSON.stringify({ baseUrl: h.baseUrl(), login: account.login, password: account.password }));
    console.log('Stvor temporary server ready: /health 200; isolated saves and ephemeral port.');
    const deadline = Date.now() + 120 * 60 * 1000;
    while (Date.now() < deadline && !fs.existsSync(stop)) {
      if (fs.existsSync(reload)) {
        fs.unlinkSync(reload);
        await h.stopServer(); await h.startServer();
        assert.equal((await h.request('/health')).statusCode, 200);
        fs.writeFileSync(fixture, JSON.stringify({ baseUrl: h.baseUrl(), login: account.login, password: account.password }));
        console.log('Stvor owned fixture reloaded: isolated saves preserved, fresh ephemeral port.');
      }
      fs.writeFileSync(path.join(folder, 'server.log'), h.serverLogs());
      await delay(500);
    }
  } finally {
    h.closeSocket(account); await h.stopServer(); h.cleanupSync();
    if (fs.existsSync(fixture)) fs.unlinkSync(fixture); if (fs.existsSync(stop)) fs.unlinkSync(stop); if (fs.existsSync(reload)) fs.unlinkSync(reload);
  }
})().catch(e => { console.error(e.stack); console.error(h.serverLogs().slice(-2500)); process.exitCode = 1; });
