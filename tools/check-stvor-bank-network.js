#!/usr/bin/env node
'use strict';
process.env.NODE_ENV = 'test';
process.env.KROMKA_TEST_TRAVEL = '1';
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const h = require('./check-combat-runtime');
const delay = ms => new Promise(r => setTimeout(r, ms));
const qty = (rows, id) => (rows || []).filter(r => r.id === id).reduce((n, r) => n + Number(r.qty || 0), 0);
const accounts = [];
const storedWeapon = 'ui_assaultRifle_bank_saved';
const ok = r => { assert.equal(r?.ok, true, JSON.stringify(r).slice(0, 500)); return r; };
async function ack(a, event, data) { return h.socketAck(a.socket, event, data); }
async function place(a, to, x, z) { return ok(await ack(a, 'qaTravel', { to, x, z })); }
async function main() {
  try {
    await h.startServer();
    for (const role of ['bankowner', 'bankguest']) {
      const a = await h.registerAccount(role, Date.now().toString(36)); accounts.push(a);
      await h.connectAndJoin(a); h.closeSocket(a); await delay(200);
    }
    await h.stopServer();
    const users = JSON.parse(fs.readFileSync(path.join(h.DATA_DIR, 'users.json')));
    const savesPath = path.join(h.DATA_DIR, 'saves.json');
    const saves = JSON.parse(fs.readFileSync(savesPath));
    accounts.forEach((a, i) => {
      h.seedCharacterState(a, { locationId: i ? 'settlement' : 'sluiceCity', spawnX: 15, spawnZ: 47,
        special: { str: 10, per: 5, end: 5, cha: 5, int: 5, agi: 10, luck: 5 },
        weapon: 'assaultRifle', ammoType: 'ammo556', loaded: 12, reserveAmmo: 10,
        carriedItems: [{ id: 'culinaryHerbs', qty: 5 }] }, users, saves);
      const s = saves.characters[users.users[a.login].id][a.characterId].state;
      s.kromkaOnboarding = { version: 2, phase: 'complete', tutorialCompleted: true, missionCompleted: true };
      s.factionStorages = { uprava: { culinaryHerbs: i ? 9 : 2, ...(!i ? { assaultRifle: 1 } : {}) }, contour: { culinaryHerbs: 3 } };
      s.factionStorageRuntime = !i ? { uprava: { [storedWeapon]: { baseId: 'assaultRifle', condition: 61, loaded: 7,
        weaponMods: { barrel: 'barrel_suppressor' } } } } : {};
      if (i) { s.storage = { culinaryHerbs: 9 }; delete s.factionStorages; }
    });
    fs.writeFileSync(savesPath, JSON.stringify(saves));
    await h.startServer(); assert.equal((await h.request('/health')).statusCode, 200);
    const city = JSON.parse((await h.request('/api/locations/sluiceCity')).body);
    const bank = JSON.parse((await h.request('/api/locations/stvorBank')).body);
    const definition = r => r.location || r.definition || r;
    const c = definition(city), b = definition(bank);
    assert(!c.storage, 'street storage must not regenerate');
    assert(!c.objects.some(r => r.id === 'capital_storage_uprava' || r.id === 'bank_vault'));
    assert(b.objects.some(r => r.id === 'stvor_bank_vault' && r.interactive?.role === 'storage'));
    assert.equal(b.storage.storageFaction, 'uprava'); assert.equal(b.safe, true); assert.equal(b.respawnAllowed, false);
    assert.equal(b.indoor, true); assert.equal(b.underground, true); assert(!b.exit, 'interior must not duplicate its explicit exit portal');
    const [owner, guest] = accounts;
    for (const a of accounts) await h.connectAndJoin(a);
    assert.equal((await ack(owner, 'changeLocation', { locationId: 'stvorBank' })).ok, false, 'far city entry forbidden');
    assert.equal((await ack(guest, 'changeLocation', { locationId: 'stvorBank' })).ok, false, 'unconnected location entry forbidden');
    assert.equal((await ack(owner, 'storageTransfer', { direction: 'withdraw', rows: [{ id: 'culinaryHerbs', qty: 1 }] })).ok, false, 'no street access');
    await place(owner, 'sluiceCity', -29, 31);
    const entered = ok(await ack(owner, 'changeLocation', { locationId: 'stvorBank', entryKey: 'entryFromStvor' }));
    assert.equal(entered.self.locationId, 'stvorBank'); assert.equal(entered.self.storageFaction, 'uprava');
    assert.equal(qty(entered.self.storage, 'culinaryHerbs'), 2, JSON.stringify({storage:entered.self.storage,seed:saves.characters[users.users[owner.login].id][owner.characterId].state.factionStorages,persisted:h.readSavedCharacterState(owner).factionStorages})); assert.equal(qty(entered.self.storage, 'assaultRifle'), 1);
    assert.equal((await ack(owner, 'storageTransfer', { direction: 'withdraw', rows: [{ id: 'culinaryHerbs', qty: 1 }] })).ok, false, 'remote vault access forbidden');
    await place(owner, 'stvorBank', 0, 6);
    const request = { direction: 'deposit', rows: [{ id: 'culinaryHerbs', qty: 1 }], requestId: 'bank-deposit-one' };
    const deposited = ok(await ack(owner, 'storageTransfer', request)); assert.equal(qty(deposited.storage, 'culinaryHerbs'), 3);
    const replay = ok(await ack(owner, 'storageTransfer', request)); assert.equal(qty(replay.storage, 'culinaryHerbs'), 3, 'replay must not duplicate');
    const weaponOut = ok(await ack(owner, 'storageTransfer', { direction: 'withdraw', rows: [{ id: 'assaultRifle', itemRuntimeId: storedWeapon, qty: 1 }], requestId: 'bank-weapon-out' }));
    assert(weaponOut.self.weaponModifications.some(r => (r.itemRuntimeId || r.id) === storedWeapon), 'withdrawn weapon identity retained');
    const weaponBack = ok(await ack(owner, 'storageTransfer', { direction: 'deposit', rows: [{ id: 'assaultRifle', itemRuntimeId: storedWeapon, qty: 1 }], requestId: 'bank-weapon-back' }));
    const runtime = weaponBack.storageWeaponRuntime.find(r => (r.id || r.itemRuntimeId) === storedWeapon);
    assert(runtime, 'weapon identity retained'); assert.equal(runtime.loaded, 7); assert.equal(runtime.condition, 61); assert.equal(runtime.weaponMods.barrel, 'barrel_suppressor');
    await place(guest, 'stvorBank', 0, 6);
    const privateView = ok(await ack(guest, 'storageTransfer', { direction: 'withdraw', rows: [{ id: 'culinaryHerbs', qty: 1 }], requestId: 'guest-water' }));
    assert.equal(qty(privateView.storage, 'culinaryHerbs'), 8); assert.equal(qty(privateView.storage, 'assaultRifle'), 0, 'private inventories isolated');
    await place(owner, 'stvorBank', 0, -8);
    const exited = ok(await ack(owner, 'changeLocation', { locationId: 'sluiceCity', entryKey: 'entryFromBank' }));
    assert.equal(exited.self.locationId, 'sluiceCity'); assert.equal(exited.self.x, -29); assert.equal(exited.self.z, 29);
    assert.equal((await ack(owner, 'storageTransfer', request)).ok, false, 'old open UI cannot access storage outside bank');
    for (const a of accounts) h.closeSocket(a); await delay(800); await h.stopServer(); await h.startServer();
    await h.connectAndJoin(owner); await place(owner, 'sluiceCity', -29, 31);
    const restored = ok(await ack(owner, 'changeLocation', { locationId: 'stvorBank' }));
    assert.equal(qty(restored.self.storage, 'culinaryHerbs'), 3); assert.equal(qty(restored.self.storage, 'assaultRifle'), 1);
    const disk = JSON.parse(fs.readFileSync(savesPath));const state = disk.characters[users.users[owner.login].id][owner.characterId].state;
    assert.equal(state.factionStorages.contour.culinaryHerbs, 3, 'other faction ledger unchanged');
    console.log('PASS Stvor bank: normal entrance/return, remote/street rejection, existing and legacy uprava ledgers, private accounts, deposit/replay, loaded modified weapon round trip, reconnect and server restart.');
  } finally { for (const a of accounts) h.closeSocket(a); await h.stopServer(); h.cleanupSync(); }
}
main().catch(e => { console.error(e.stack); console.error(h.serverLogs().slice(-2000)); process.exitCode = 1; });
