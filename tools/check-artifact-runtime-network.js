'use strict';
const fs = require('node:fs');
const path = require('node:path');
const assert = require('node:assert/strict');
const h = require('./check-combat-runtime');
const accounts = {};
const qty = require('./lib/authoritative-quantity');

(async () => {
  await h.bootstrapCharacters(accounts);
  const users = JSON.parse(fs.readFileSync(path.join(h.DATA_DIR, 'users.json')));
  const savesPath = path.join(h.DATA_DIR, 'saves.json');
  const saves = JSON.parse(fs.readFileSync(savesPath));
  const account = accounts.trade;
  const state = saves.characters[users.users[account.login].id][account.characterId].state;
  Object.assign(state.inventory, { food: 3, stim: 3, radioprotector: 1, artifactDew: 1, artifactSpring: 1, artifactBelt4: 1 });
  state.equipment.artifactBelt = 'artifactBelt4';
  state.artifactRecords = [
    { id: 'network_dew', typeId: 'dew', itemId: 'artifactDew', stabilized: true },
    // Экземпляр с тиром и раскрытыми свойствами: его id, тир и состояние
    // обязаны пережить перезапуск сервера без потерь.
    { id: 'network_spring', typeId: 'spring', itemId: 'artifactSpring', tier: 4, seed: 'network:spring:4', hot: false, stabilized: true, revealed: true, recordVersion: 2 }
  ];
  state.artifactSlots = ['network_dew'];
  state.player.hp = 20;
  state.radiation = 35;
  state.artifactRuntime = {};
  fs.writeFileSync(savesPath, JSON.stringify(saves));
  await h.startServer(); // startServer checks /health; connectAndJoin uses real Socket.IO.
  await h.connectAndJoin(account);
  const req = async (event, data, ok = true) => {
    const response = await h.socketAck(account.socket, event, data);
    assert.equal(response.ok, ok, `${event}: ${JSON.stringify(response)}`);
    return response;
  };
  const selfId = account.join.self.id;
  assert(account.join.self.artifactEffects.flags.foodHealingDisabled);
  assert.equal(account.join.self.radiation, 35);
  assert(!Object.hasOwn(account.join.self.artifactRuntime, 'hydration'), 'Retired hydration must not return in public state');
  await req('healPlayer', { targetId: selfId, itemId: 'food' }, false);
  let response = await req('state', { profileOnly: true,
    radiation: 500, artifactRuntime: { hydration: 100, stimUntil: Date.now() + 86400000 },
    artifactEffects: { flags: { foodHealingDisabled: false }, stimDurationPct: 99 } });
  assert.equal(qty(response.self, 'food'), 3, 'Rejected food must not be consumed');
  assert.equal(response.self.radiation, 35, 'Client cannot overwrite the saved dose');
  assert(!Object.hasOwn(response.self.artifactRuntime, 'hydration'), 'Client cannot inject retired hydration');
  assert.equal(response.self.artifactRuntime.stimSeconds, 0, 'Client cannot inject buffs');
  response = await req('useRadiationMedicine', { itemId: 'radioprotector' });
  assert(response.self.artifactRuntime.radioprotectorSeconds > 299);
  assert.equal(qty(response.self, 'radioprotector'), 0);
  assert.equal((await req('useRadiationMedicine', { itemId: 'radioprotector' }, false)).ok, false);
  response = await req('healPlayer', { targetId: selfId, itemId: 'stim' });
  assert(response.healed > 0, 'Existing instant heal stays intact');
  assert(response.self.artifactRuntime.stimSeconds > 11 && response.self.artifactRuntime.stimSeconds <= 12);
  const duration = response.self.artifactRuntime.stimSeconds;
  assert.equal(qty(response.self, 'stim'), 2);
  await req('artifactLoadoutAction', { action: 'unequip', recordId: 'network_dew' });
  response = await req('healPlayer', { targetId: selfId, itemId: 'food' });
  assert.equal(response.healed, 10);
  assert.equal(qty(response.self, 'food'), 2);
  await req('healPlayer', { targetId: 'missing', itemId: 'water' }, false);
  response = await req('state', { profileOnly: true });
  assert.equal(response.self.radiation, 35);
  const hp = response.self.hp;
  h.closeSocket(account);
  await h.stopServer();
  await h.startServer();
  await h.connectAndJoin(account);
  const restored = account.join.self;
  assert.equal(restored.radiation, 35, 'Accumulated dose survives restart');
  assert(restored.artifactRuntime.radioprotectorSeconds > 0, 'Radioprotector timer survives restart');
  assert(restored.artifactRuntime.stimSeconds < duration, 'Restart must not restart stim timer');
  assert.equal(restored.hp, hp);
  assert.equal(qty(restored, 'food'), 2);
  assert.equal(qty(restored, 'radioprotector'), 0);
  assert.equal(qty(restored, 'stim'), 2);
  assert.deepEqual(restored.artifactSlots, []);

  // Личность экземпляра переживает перезапуск: тот же id, тир и состояние
  // стабилизации, а seed по-прежнему не покидает сервер.
  const restoredSpring = (restored.artifactRecords || []).find(row => row.id === 'network_spring');
  assert(restoredSpring, 'The instance survives the restart: ' + JSON.stringify((restored.artifactRecords || []).map(row => row.id)));
  assert.equal(restoredSpring.tier, 4, 'The tier survives the restart');
  assert.equal(restoredSpring.typeId, 'spring', 'The kind survives the restart');
  assert.equal(restoredSpring.stabilized, true, 'The stabilization state survives the restart');
  assert(!('seed' in restoredSpring), 'The seed never leaves the server, not even after a restart');
  assert(restoredSpring.properties, 'A stabilized instance keeps its revealed properties: ' + JSON.stringify(restoredSpring).slice(0, 200));
  console.log('Artifact network OK: /health + Socket.IO, usable provisions, Dew restrictions/duration, forged state rejection, medicine timer, dose, belt removal and restart persistence.');
})().catch(error => { console.error(error); process.exitCode = 1; }).finally(async () => {
  Object.values(accounts).forEach(h.closeSocket);
  await h.stopServer();
  h.cleanupSync();
});
