'use strict';
const assert = require('node:assert/strict');
const h = require('./check-combat-runtime');
const accounts = {};
const delay = ms => new Promise(resolve => setTimeout(resolve, ms));
(async () => {
  await h.bootstrapCharacters(accounts); await h.startServer();
  await h.connectAndJoin(accounts.target); await h.assertStrictServerAp(accounts);
  const a = accounts.persistence; await h.connectAndJoin(a);
  const reload = await h.socketAck(a.socket, 'reloadWeapon', { weapon: 'laserPistol', take: 12, skillRanks: {}, talentRanks: {} });
  assert.equal(reload.ok, true, JSON.stringify(reload));
  assert.equal(reload.combat.loaded, 12); assert.equal(reload.combat.reserveAmmo, 4);
  const first = await h.sendEquipmentAction(a, 'knife', { requestId: 'network_order_equip' });
  assert.equal(first.ack.ok, true, JSON.stringify(first.ack));
  const replay = await h.sendEquipmentAction(a, 'knife', { payload: first.payload });
  assert.equal(replay.ack.ok, true, JSON.stringify(replay.ack));
  assert.equal(replay.ack.equipmentRevision, first.ack.equipmentRevision, 'Replay charged a second equipment revision');
  const restored = await h.sendEquipmentAction(a, a.weaponRuntimeId, { requestId: 'network_order_restore' });
  assert.equal(restored.ack.ok, true, JSON.stringify(restored.ack));
  assert.equal(restored.ack.combat.loaded, 12); assert.equal(restored.ack.combat.reserveAmmo, 4);
  Object.values(accounts).forEach(h.closeSocket); await delay(400); await h.stopServer();
  await h.startServer(); await h.connectAndJoin(a);
  assert.equal(a.join.combat.loaded, 12); assert.equal(a.join.combat.reserveAmmo, 4);
  assert.equal(a.join.combat.weaponRuntimeId, a.weaponRuntimeId);
  assert.equal(JSON.parse((await h.request('/health')).body).networkIo.mode, process.env.NETWORK_IO_MODE || 'worker');
  console.log('Network game actions OK: real /health + Socket.IO, authoritative reload/AP/attack rejection and funded shot, ordered equipment/replay, magazine conservation and restart persistence.');
})().catch(error => { console.error(error); console.error(h.serverLogs().slice(-3000)); process.exitCode = 1; })
  .finally(async () => { Object.values(accounts).forEach(h.closeSocket); await h.stopServer(); h.cleanupSync(); });
