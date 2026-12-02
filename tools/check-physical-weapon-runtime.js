'use strict';
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const harness = require('./check-combat-runtime');
const delay = ms => new Promise(resolve => setTimeout(resolve, ms));
const accounts = {};
const row = (self, id) => (self.weaponModifications || []).find(r => (r.itemRuntimeId || r.id) === id);

async function main() {
  try {
    await harness.startServer();
    for (const role of ['modification', 'receiver', 'migration']) {
      const account = await harness.registerAccount(role, Date.now().toString(36));
      account.name = role === 'modification' ? 'Мастер' : role === 'receiver' ? 'Покупец' : 'Мигрант';
      accounts[role] = account;
      await harness.connectAndJoin(account); harness.closeSocket(account);
      await delay(150);
    }
    await delay(300); await harness.stopServer();
    const users = JSON.parse(fs.readFileSync(path.join(harness.DATA_DIR, 'users.json')));
    const savesPath = path.join(harness.DATA_DIR, 'saves.json');
    const saves = JSON.parse(fs.readFileSync(savesPath));
    const stateFor = account => saves.characters[users.users[account.login].id][account.characterId].state;
    for (const [role, account] of Object.entries(accounts)) {
      harness.seedCharacterState(account, {
        locationId: 'settlement', spawnX: 0, spawnZ: 0,
        special: { str: 10, per: 5, end: 5, cha: 5, int: 5, agi: 10, luck: 5 },
        weapon: 'assaultRifle', weaponRuntimeId: `ui_assaultRifle_${role}_1`,
        additionalWeapons: [{ baseId: 'assaultRifle', runtimeId: `ui_assaultRifle_${role}_2`, loaded: 2 }],
        ammoType: 'ammo556', loaded: 30, reserveAmmo: 20,
        carriedItems: [{ id: 'metalBar', qty: 20 }, { id: 'weaponParts', qty: 20 }, { id: 'electronics', qty: 10 }]
      }, users, saves);
    }
    const migrated = stateFor(accounts.migration);
    migrated.itemRuntime[accounts.migration.weaponRuntimeId].weaponMods = { forend: 'forend_bipod' };
    migrated.inventory.ui_flamethrower_migration_3 = 1;
    migrated.itemRuntime.ui_flamethrower_migration_3 = { baseId: 'flamethrower', condition: 100,
      loaded: 0, weaponMods: { barrel: 'barrel_nozzle' } };
    const migrationOreBefore = Number(migrated.inventory.ore || 0);
    fs.writeFileSync(savesPath, JSON.stringify(saves));
    await harness.startServer();
    // Existing focused scenario: costs, invalid identity/compatibility, ammo conservation, reconnect.
    await harness.assertWeaponModificationAuthority(accounts);
    await harness.connectAndJoin(accounts.modification);
    await harness.connectAndJoin(accounts.receiver);
    const a = accounts.modification, b = accounts.receiver;
    const first = a.weaponRuntimeId, second = a.weaponRuntimeIds[1];
    assert.equal(row(a.join.self, second)?.weaponMods?.barrel, undefined);
    assert.equal(row(b.join.self, b.weaponRuntimeId)?.weaponMods?.barrel, undefined);
    assert.equal(a.join.self.weaponVisuals.weapon.itemRuntimeId, first);
    assert.equal(a.join.self.weaponVisuals.weapon.weaponMods.barrel, 'barrel_suppressor');
    const snapshot = new Promise((resolve, reject) => {
      const timer = setTimeout(() => reject(new Error('remote visual snapshot missing')), 4000);
      b.socket.on('snapshot', packet => {
        const player = packet.players?.find(p => p.id === a.socket.id);
        if (player?.weaponVisuals?.weapon?.weaponMods?.scope === 'scope_reflex') {
          clearTimeout(timer); resolve(player);
        }
      });
    });
    snapshot.catch(() => {});
    const installed = await harness.socketAck(a.socket, 'inventoryItemAction', {
      requestId: 'physical_scope', action: 'modifyWeapon', itemId: 'assaultRifle', itemRuntimeId: first,
      modSlot: 'scope', modificationId: 'scope_reflex'
    });
    assert.equal(installed.ok, true, JSON.stringify(installed));
    await snapshot;
    assert.equal((await harness.sendEquipmentAction(a, second)).ack.ok, true);
    const dropped = await harness.socketAck(a.socket, 'dropItem', { itemId: 'assaultRifle', itemRuntimeId: first, qty: 1 });
    assert.equal(dropped.ok, true, JSON.stringify(dropped));
    assert.equal(dropped.bag.itemRuntimeRecords[0].weaponMods.barrel, 'barrel_suppressor');
    const picked = await harness.socketAck(b.socket, 'lootWorldContainer', { containerId: dropped.bag.id, mode: 'all' });
    assert.equal(picked.ok, true, JSON.stringify(picked));
    const transferred = (picked.self.weaponModifications || []).find(r => r.weaponMods?.barrel === 'barrel_suppressor');
    assert.ok(transferred, JSON.stringify(picked.self.weaponModifications));
    assert.equal(transferred.weaponMods.scope, 'scope_reflex');
    assert.equal(row(picked.self, b.weaponRuntimeId)?.weaponMods?.barrel, undefined);
    assert.equal((await harness.sendEquipmentAction(b, transferred.itemRuntimeId || transferred.id)).ack.ok, true);
    harness.closeSocket(b); await delay(650); await harness.connectAndJoin(b);
    assert.equal(b.join.self.weaponVisuals.weapon.weaponMods.barrel, 'barrel_suppressor');
    await harness.connectAndJoin(accounts.migration);
    const m = accounts.migration;
    assert.equal(row(m.join.self, m.weaponRuntimeId)?.weaponMods.forend, 'forend_grip');
    assert.equal(row(m.join.self, 'ui_flamethrower_migration_3')?.weaponMods?.barrel, undefined);
    const refundOre = harness.inventoryRowQty(m.join.self.inventory, 'ore');
    assert.equal(refundOre, migrationOreBefore + 3, 'discontinued modification ore refund was incorrect');
    assert.equal(harness.inventoryRowQty(m.join.self.inventory, 'weaponParts'), 22,
      'discontinued modification parts refund was incorrect: ' + JSON.stringify({ carry: m.join.self.carry, pending: m.join.self.weaponModificationRefunds }));
    harness.closeSocket(m); await delay(650); await harness.connectAndJoin(m);
    assert.equal(harness.inventoryRowQty(m.join.self.inventory, 'ore'), refundOre, 'ore refund duplicated');
    assert.equal(harness.inventoryRowQty(m.join.self.inventory, 'weaponParts'), 22, 'parts refund duplicated');
    console.log('Physical weapon runtime OK: /health + Socket.IO; exact instance costs/ammo, remote visuals, transfer/reconnect, legacy replacement/refund once.');
  } finally {
    Object.values(accounts).forEach(harness.closeSocket);
    await delay(100); await harness.stopServer(); harness.cleanupSync();
  }
}
main().catch(error => { console.error(error.stack); process.exitCode = 1; });

