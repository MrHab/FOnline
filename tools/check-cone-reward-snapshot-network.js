'use strict';
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const h = require('./check-combat-runtime');
const marks = self => Number(self?.account?.marks ?? (self?.inventory || [])
  .filter(row => row.id === 'silver').reduce((sum, row) => sum + row.qty, 0));
const wait = ms => new Promise(resolve => setTimeout(resolve, ms));

(async () => {
  let account;
  try {
    await h.startServer();
    account = await h.registerAccount('conereward', Date.now().toString(36));
    await h.connectAndJoin(account); h.closeSocket(account);
    await wait(300); await h.stopServer();
    const usersFile = path.join(h.DATA_DIR, 'users.json'), savesFile = path.join(h.DATA_DIR, 'saves.json');
    const users = JSON.parse(fs.readFileSync(usersFile)), saves = JSON.parse(fs.readFileSync(savesFile));
    const source = require('../data/locations/oldDepot.json');
    const template = source.objects.find(row => row.id === 'depot_raider_01');
    const location = { ...source, id: 'coneRewardArena', pvpMode: 'pvp', objects: [0, 1, 2, 3].map(i => ({
      ...template, id: 'cone_reward_' + i, name: 'Reward cone ' + i,
      position: { x: (i % 2 ? 1 : -1) * .3, y: 0, z: -16 + i * .4 },
      entity: { ...template.entity, npcId: 'cone_reward_' + i, stationary: true, atk: 0, hp: 1 }
    })) };
    for (const key of ['worldSiteId', 'siteId', 'privateInstance', 'pveArea']) delete location[key];
    fs.mkdirSync(path.join(h.DATA_DIR, 'locations'), { recursive: true });
    fs.writeFileSync(path.join(h.DATA_DIR, 'locations', location.id + '.json'), JSON.stringify(location));
    h.seedCharacterState(account, { locationId: location.id, level: 50,
      special: { str: 5, per: 10, end: 10, cha: 5, int: 5, agi: 10, luck: 10 },
      weapon: 'shotgun', weaponRuntimeId: 'ui_shotgun_cone_reward', ammoType: 'shotgunShell', loaded: 6,
      reserveAmmo: 30, carriedItems: [{ id: 'silver', qty: 50000 }] }, users, saves);
    fs.writeFileSync(savesFile, JSON.stringify(saves));
    await h.startServer();
    assert.equal((await h.request('/health')).statusCode, 200);
    await h.connectAndJoin(account);
    const observed = [], snapshots = [];
    account.socket.on('authoritativePlayerState', self => { observed.push(marks(self)); snapshots.push(self); });
    const start = marks(account.join.self);
    let multipleKills = false;
    for (let i = 0; i < 6 && !multipleKills; i++) {
      if (i) await wait(1300);
      const first = observed.length;
      const ack = await h.socketAck(account.socket, 'combatAttack', {
        weapon: 'shotgun', mode: 'single', x: account.join.x, z: account.join.z,
        targetX: 0, targetZ: -14, attackToken: 'cone_reward_' + i + '_' + Date.now()
      }, 20000);
      assert(ack.ok, JSON.stringify(ack));
      const killed = (ack.enemyResults || []).filter(result => result.killed);
      if (killed.length < 2) continue;
      multipleKills = true;
      const confirmed = observed.slice(first);
      assert(confirmed.length > 0, 'No committed reward snapshots received');
      assert.equal(marks(ack.self), confirmed.at(-1),
        'Cone acknowledgement rolled the wallet back after the committed rewards');
      assert(marks(ack.self) > start, 'Raider deaths did not credit the real wallet');
      // The client applies the death broadcasts, then this acknowledgement.
      const sequence = [...confirmed, marks(ack.self)];
      assert(sequence.every((balance, at) => at === 0 || balance >= sequence[at - 1]),
        'Receiving a cone acknowledgement would produce a false spend notification');
      if (process.env.CONE_REWARD_CAPTURE) {
        const file = path.resolve(process.env.CONE_REWARD_CAPTURE);
        fs.mkdirSync(path.dirname(file), { recursive: true });
        fs.writeFileSync(file, JSON.stringify({ before: account.join.self, broadcasts: snapshots.slice(first), ack }));
      }
      console.log('PASS cone kill wallet: ' + killed.length + ' actual raider deaths, committed balances '
        + sequence.join(' → ') + '; final acknowledgement matches, no phantom debit; health and Socket.IO');
    }
    assert(multipleKills, 'Fixture did not exercise multiple deaths in one cone');
  } finally {
    if (account) h.closeSocket(account); await h.stopServer(); h.cleanupSync();
  }
})().catch(error => { console.error(error); console.error(h.serverLogs().slice(-1600)); process.exitCode = 1; });
