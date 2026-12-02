'use strict';
const fs = require('node:fs');
const path = require('node:path');
const assert = require('node:assert/strict');
const h = require('./check-combat-runtime');
const accounts = {};
const qty = require('./lib/authoritative-quantity');

(async () => {
  await h.bootstrapCharacters(accounts);
  const account = accounts.trade;
  const users = JSON.parse(fs.readFileSync(path.join(h.DATA_DIR, 'users.json')));
  const savesPath = path.join(h.DATA_DIR, 'saves.json');
  const saves = JSON.parse(fs.readFileSync(savesPath));
  const state = saves.characters[users.users[account.login].id][account.characterId].state;
  Object.assign(state.inventory, { artifactSpring: 1, artifactShell: 1, artifactBelt4: 1,
    sorbent: 1, strongAntirad: 1, radioprotector: 1 });
  state.equipment.artifactBelt = 'artifactBelt4';
  state.artifactRecords = [
    { id: 'spring', typeId: 'spring', itemId: 'artifactSpring', tier: 5, stabilized: true, revealed: true },
    { id: 'shell', typeId: 'shell', itemId: 'artifactShell', tier: 2, stabilized: true, revealed: true }
  ];
  state.artifactSlots = ['spring', 'shell'];
  state.radiation = 240;
  fs.writeFileSync(savesPath, JSON.stringify(saves));
  await h.startServer(); // Checks /health.
  await h.connectAndJoin(account); // Real Socket.IO.
  const ack = (event, data) => h.socketAck(account.socket, event, data);
  const characterHeaders = () => ({ Authorization: `Bearer ${account.token}`, 'X-Device-Id': account.deviceId,
    'X-Client-Instance-Id': account.clientInstanceId, 'X-Character-Lease-Id': account.join.characterLeaseId });
  const readCharacter = async () => {
    const response = await h.request(`/api/characters/${encodeURIComponent(account.characterId)}`, { headers: characterHeaders() });
    assert.equal(response.statusCode, 200, response.body);
    return JSON.parse(response.body).save;
  };
  const saved = await readCharacter();
  saved.quickbarSlots = ['spring', null, null, null, null, 'shell'];
  const savedResponse = await h.request(`/api/characters/${encodeURIComponent(account.characterId)}/save`, {
    method: 'POST', headers: characterHeaders(), json: { state: { ...saved,
      quickbarSlots: ['artifactSpring', null, null, null, null, 'artifactShell'] } }
  });
  assert.equal(savedResponse.statusCode, 200, savedResponse.body);
  assert.deepEqual((await readCharacter()).quickbarSlots, saved.quickbarSlots);
  const joined = account.join.self;
  assert(Math.abs(joined.artifactRuntime.serverTime - Date.now()) < 5000, 'Cooldown state must carry the server clock');
  // Equip through the same authoritative action used by the inventory menu.
  assert.equal((await ack('artifactLoadoutAction', { action: 'unequip', recordId: 'shell' })).ok, true);
  assert.equal((await readCharacter()).quickbarSlots[5], 'shell', 'Unequipping must retain the instance shortcut');
  assert.equal((await ack('useArtifactAbility', { recordId: 'shell' })).ok, false, 'Bagged artifacts cannot cast');
  const responseEquip = await ack('artifactLoadoutAction', { action: 'equip', recordId: 'shell', slotIndex: 1 });
  assert.equal(responseEquip.ok, true, JSON.stringify(responseEquip));
  assert.deepEqual(responseEquip.self.artifactSlots, ['spring', 'shell']);
  assert.equal(joined.radiation, 240);
  assert(joined.maxHp < 100, 'Accumulated dose must reduce effective max HP');
  const before = { x: joined.x, z: joined.z, hp: joined.hp };
  let response = await ack('useArtifactAbility', { recordId: 'spring', x: before.x, z: before.z });
  assert.equal(response.ok, false, JSON.stringify(response));
  response = await ack('state', { profileOnly: true });
  assert.equal(response.self.x, before.x);
  assert.equal(response.self.z, before.z);
  assert.equal(response.self.hp, before.hp);
  assert(!response.self.artifactRuntime.activeCooldowns.spring, 'Rejected jump must not start cooldown');
  const abilityRelay = new Promise(resolve => account.socket.once('artifactAbilityUsed', resolve));
  response = await ack('useArtifactAbility', { recordId: 'shell' });
  assert.equal(response.ok, true, JSON.stringify(response));
  const relay = await Promise.race([abilityRelay, new Promise((_, reject) => setTimeout(() => reject(new Error('No artifact visual relay')), 5000))]);
  assert.equal(relay.typeId, 'shell');
  assert.equal(relay.durationSeconds, 5);
  assert(Number.isFinite(relay.castX) && Number.isFinite(relay.castZ));
  assert(Number.isFinite(relay.x) && Number.isFinite(relay.z));
  const cooldown = response.cooldownUntil;
  assert.equal(response.self.artifactRuntime.activeCooldowns.shell, cooldown);
  assert(response.self.artifactRuntime.activeGlobalUntil > response.self.artifactRuntime.serverTime,
    'Other artifact slots must receive the shared cooldown');
  assert(cooldown > Date.now() + 80000);
  response = await ack('useArtifactAbility', { recordId: 'shell' });
  assert.equal(response.ok, false, 'Repeated use must be rejected');
  assert(response.retryAfterMs > 80000 && response.self.artifactRuntime.activeCooldowns.shell === cooldown,
    'Rejected cast must repair stale client timers without spending the ability again');
  response = await ack('useArtifactAbility', { recordId: 'spring', x: before.x, z: before.z });
  assert.equal(response.ok, false);
  assert(response.retryAfterMs > 0 && response.retryAfterMs <= 2000, 'A different artifact obeys the shared cooldown');
  assert(!response.self.artifactRuntime.activeCooldowns.spring, 'Shared cooldown refusal must not consume another ability');
  response = await ack('useRadiationMedicine', { itemId: 'sorbent' });
  assert.equal(response.ok, true, JSON.stringify(response));
  assert.equal(qty(response.self, 'sorbent'), 0);
  assert.equal((await ack('useRadiationMedicine', { itemId: 'sorbent' })).ok, false);
  response = await ack('useRadiationMedicine', { itemId: 'strongAntirad' });
  assert.equal(response.ok, true, JSON.stringify(response));
  assert(response.self.radiation <= 90);
  assert.equal(qty(response.self, 'strongAntirad'), 0);
  assert.equal((await ack('useRadiationMedicine', { itemId: 'strongAntirad' })).ok, false);
  const dose = response.self.radiation;
  h.closeSocket(account);
  await h.stopServer();
  await h.startServer();
  await h.connectAndJoin(account);
  assert(Math.abs(account.join.self.radiation - dose) < 1, 'Dose must survive reconnect');
  assert.equal(account.join.self.artifactRuntime.activeCooldowns.shell, cooldown,
    'Per-instance cooldown must survive reconnect');
  assert.deepEqual((await readCharacter()).quickbarSlots, saved.quickbarSlots, 'Instance slot assignments survive reconnect');
  assert.equal((await ack('useArtifactAbility', { recordId: 'shell' })).ok, false);
  console.log('Artifact active network OK: /health, Socket.IO, dose and cooldown persistence, medicine inventory, rejected jump, shield cooldown.');
})().catch(error => { console.error(error); process.exitCode = 1; }).finally(async () => {
  Object.values(accounts).forEach(h.closeSocket);
  await h.stopServer();
  h.cleanupSync();
});
