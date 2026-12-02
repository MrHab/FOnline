'use strict';
const fs = require('node:fs');
const path = require('node:path');
const assert = require('node:assert/strict');
const h = require('./check-combat-runtime');
const accounts = {};
const delay = ms => new Promise(resolve => setTimeout(resolve, ms));
const ack = (account, event, data = {}) => h.socketAck(account.socket, event, data);
const invisible = async account => (await ack(account, 'state', { profileOnly: true })).self.invisible;

(async () => {
  await h.bootstrapCharacters(accounts);
  const users = JSON.parse(fs.readFileSync(path.join(h.DATA_DIR, 'users.json')));
  const savesPath = path.join(h.DATA_DIR, 'saves.json');
  const saves = JSON.parse(fs.readFileSync(savesPath));
  const cases = ['untargeted', 'cadence', 'strictAp', 'equipmentAp', 'legacyMix', 'trade'];
  for (const key of [...cases, 'target']) {
    const account = accounts[key];
    const state = saves.characters[users.users[account.login].id][account.characterId].state;
    Object.assign(state.inventory, { artifactHusher: 1, artifactDew: 1, artifactMemory: 1, artifactShell: 1,
      artifactBelt4: 1, radioprotector: 2, strongAntirad: 1, medkit: 2, food: 2, energyCell: 12 });
    state.equipment.artifactBelt = 'artifactBelt4';
    state.artifactRecords = ['husher', 'dew', 'memory', 'shell'].map(typeId => ({
      id: typeId, typeId, itemId: 'artifact' + typeId[0].toUpperCase() + typeId.slice(1),
      tier: 5, stabilized: true, revealed: true
    }));
    state.artifactSlots = key === 'equipmentAp' ? ['husher', 'memory', 'shell'] : ['husher', 'dew', 'memory', 'shell'];
    if (key === 'strictAp') state.radiation = 200;
    state.player.hp = Math.floor(state.player.maxHp / 2);
    state.player.ap = state.player.maxAp;
    state.artifactRuntime = {};
    // Keep the reload fixture partly loaded and the air-shot fixture ready.
    for (const item of Object.values(state.itemRuntime || {})) if (item.baseId === 'laserPistol') item.loaded = 3;
  }
  fs.writeFileSync(savesPath, JSON.stringify(saves));
  await h.startServer(); // Isolated data, /health.
  let sequence = 0;
  for (const [index, key] of cases.entries()) {
    const account = accounts[key];
    await h.connectAndJoin(account);
    const observer = accounts.target;
    if (index === 0) await h.connectAndJoin(observer);
    let oldAttack;
    for (const kind of (index === 3 ? ['husher'] : ['husher', 'dew'])) {
      const concealed = await ack(account, 'useArtifactAbility', { recordId: kind });
      assert.equal(concealed.ok, true, JSON.stringify(concealed));
      assert.equal(concealed.self.invisible, true);
      // A rejected use must leave both kinds of concealment intact.
      assert.equal((await ack(account, 'useRadiationMedicine', { itemId: 'missing' })).ok, false);
      assert.equal(await invisible(account), true);
      if (index === 0 && kind === 'husher') {
        const echo = await ack(observer, 'useArtifactAbility', { recordId: 'memory' });
        assert.equal(echo.ok, true, JSON.stringify(echo));
        assert(echo.revealed.some(row => row.id === account.socket.id), 'Echo must mark an invisible hostile player');
        assert.equal(await invisible(account), true, 'Echo does not dispel invisibility');
      }
      let reveal;
      const recloaked = [];
      const onRecloak = snapshot => {
        if ((snapshot.players || []).some(row => row.id === account.socket.id && row.invisible === true)) recloaked.push(true);
      };
      if (index === 0 && kind === 'dew') observer.socket.on('snapshot', onRecloak);
      if (index === 0) {
        reveal = new Promise((resolve, reject) => {
          const timeout = setTimeout(() => { observer.socket.off('snapshot', onSnapshot); reject(new Error('Reveal was not relayed')); }, 3000);
          function onSnapshot(snapshot) {
            if (!(snapshot.players || []).some(row => row.id === account.socket.id && row.invisible === false)) return;
            clearTimeout(timeout); observer.socket.off('snapshot', onSnapshot); resolve();
          }
          observer.socket.on('snapshot', onSnapshot);
        });
      }
      let result;
      if (index === 0) {
        if (oldAttack) {
          const replay = await ack(account, 'combatAttack', oldAttack);
          assert.equal(replay.reused, true, JSON.stringify(replay));
          assert.equal(await invisible(account), true, 'Replayed attack must not break a new invisibility');
        }
        oldAttack = { attackToken: 'stealth-air-' + (++sequence), mode: 'single' };
        result = await ack(account, 'combatAttack', oldAttack);
        assert.equal(result.reused, false);
      } else if (index === 1) result = await ack(account, 'reloadWeapon', { take: 1 });
      else if (index === 2) result = await ack(account, 'useRadiationMedicine', { itemId: kind === 'husher' ? 'radioprotector' : 'strongAntirad' });
      else if (index === 3) result = await ack(account, 'healPlayer', { itemId: 'food', targetId: account.socket.id });
      else if (index === 4) result = await ack(account, 'healPlayer', { itemId: 'medkit', targetId: account.socket.id });
      else result = await ack(account, 'throwBolt', { x: concealed.self.x + 1, z: concealed.self.z });
      assert.equal(result.ok, true, JSON.stringify(result));
      assert.equal(await invisible(account), false, key + '/' + kind + ' must break invisibility');
      if (reveal) await reveal;
      if (kind === 'dew') {
        await delay(1150);
        assert.equal(await invisible(account), true, key + ': active cloud must recloak after reveal delay');
        if (index === 0) {
          observer.socket.off('snapshot', onRecloak);
          assert(recloaked.length, 'Recloak must be relayed to other players');
        }
      }
      if (kind === 'husher') await delay(2050);
    }
    h.closeSocket(account);
    if (index === 0) h.closeSocket(observer);
  }
  // Another successful artifact ability is also an item use. Rejection on global cooldown is harmless.
  await h.connectAndJoin(accounts.target);
  let result = await ack(accounts.target, 'useArtifactAbility', { recordId: 'husher' });
  assert.equal(result.ok, true, JSON.stringify(result));
  assert.equal((await ack(accounts.target, 'useArtifactAbility', { recordId: 'shell' })).ok, false);
  assert.equal(await invisible(accounts.target), true);
  await delay(2050);
  result = await ack(accounts.target, 'useArtifactAbility', { recordId: 'shell' });
  assert.equal(result.ok, true, JSON.stringify(result));
  assert.equal(result.self.invisible, false);
  console.log('Artifact stealth network OK: /health, Socket.IO, both invisibilities, air attacks, replay/rejection, echo, remote reveal/recloak, cloud recovery, reload, medicine, food, medkit, bolt and artifact use.');
})().catch(error => { console.error(error); process.exitCode = 1; }).finally(async () => {
  Object.values(accounts).forEach(h.closeSocket);
  await h.stopServer();
  h.cleanupSync();
});
