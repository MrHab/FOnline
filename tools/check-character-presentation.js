#!/usr/bin/env node
'use strict';
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const { characterPresentationEquipment } = require('../src/server/character-presentation');
const h = require('./check-combat-runtime');

async function main() {
  const raw = { weapon: ' ui_pistol_frontend_123 ', armor: 'jacket', boots: 'boots', inventory: { secret: 99 }, vehicle: 'truck', helmet: '../private', backpack: 123 };
  const expected = { weapon: 'ui_pistol_frontend_123', offhand: '', armor: 'jacket', helmet: '', boots: 'boots', backpack: '', detector: '', artifactBelt: '' };
  assert.deepEqual(characterPresentationEquipment(raw), expected);
  assert.equal(raw.weapon, ' ui_pistol_frontend_123 ');
  assert.equal(characterPresentationEquipment(null).weapon, 'fists');
  let account;
  try {
    await h.startServer();
    account = await h.registerAccount('portrait', Date.now().toString(36));
    await h.connectAndJoin(account); h.closeSocket(account);
    await new Promise(resolve => setTimeout(resolve, 200));
    await h.stopServer();
    const users = JSON.parse(fs.readFileSync(path.join(h.DATA_DIR, 'users.json')));
    const file = path.join(h.DATA_DIR, 'saves.json');
    const saves = JSON.parse(fs.readFileSync(file));
    const rows = saves.characters[users.users[account.login].id];
    const row = rows[account.characterId];
    row.state.equipment = raw;
    row.summary.equipment = { weapon: 'knife' }; // a stale summary cannot replace the saved kit
    const legacy = structuredClone(row);
    legacy.id = account.characterId + '_legacy';
    legacy.state = null;
    legacy.summary.equipment = { weapon: 'knife', armor: 'jacket', inventory: { private: 7 } };
    rows[legacy.id] = legacy;
    fs.writeFileSync(file, JSON.stringify(saves));
    await h.startServer();
    assert.equal((await h.request('/health')).statusCode, 200);
    assert.equal((await h.request('/api/characters')).statusCode, 401);
    const login = await h.request('/api/auth/login', { method: 'POST', json: { login: account.login, password: account.password, deviceId: account.deviceId, clientInstanceId: account.clientInstanceId } });
    assert.equal(login.statusCode, 200);
    const auth = JSON.parse(login.body);
    assert.deepEqual(auth.characters.find(c => c.id === account.characterId).equipment, expected);
    const listed = await h.request('/api/characters', { headers: { Authorization: `Bearer ${auth.token}`, 'X-Device-Id': account.deviceId, 'X-Client-Instance-Id': account.clientInstanceId } });
    assert.equal(listed.statusCode, 200);
    const characters = JSON.parse(listed.body).characters;
    assert.deepEqual(characters.find(c => c.id === account.characterId).equipment, expected);
    const old = characters.find(c => c.id === legacy.id);
    assert.equal(old.equipment.weapon, 'knife');
    assert.equal(old.equipment.inventory, undefined);
    assert.equal(characters.find(c => c.id === account.characterId).state, undefined);
    console.log('Character presentation PASS: real authenticated login/list, live equipment precedence, legacy fallback, private data excluded, /health and Socket.IO join.');
  } finally { if (account) h.closeSocket(account); await h.stopServer(); h.cleanupSync(); }
}
main().catch(error => { console.error(error.message); process.exitCode = 1; });
