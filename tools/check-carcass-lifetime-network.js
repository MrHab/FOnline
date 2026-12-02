'use strict';
process.env.NODE_ENV = 'test';
process.env.COMBAT_RUNTIME_WAIT_MS ||= '120000';
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const h = require('./check-combat-runtime');
const wait = ms => new Promise(resolve => setTimeout(resolve, ms));

async function until(label, predicate, timeout = 10000) {
  const start = Date.now();
  while (Date.now() - start < timeout) {
    const result = predicate();
    if (result) return result;
    await wait(100);
  }
  throw new Error('Timed out: ' + label);
}
function watch(account) {
  const view = { enemies: new Map((account.join.enemies || account.join.worldState?.enemies || []).map(row => [row.id, row])),
    resources: new Map((account.join.worldState?.resources || []).map(row => [row.id, row])), kills: [] };
  account.socket.on('enemySnapshot', payload => {
    view.enemies = new Map((payload.enemies || []).map(row => [row.id, row]));
  });
  account.socket.on('enemyKilled', payload => view.kills.push(payload));
  account.socket.on('resourceUpdated', payload => {
    const row = payload.resource;
    if (row?.hp > 0) view.resources.set(row.id, row);
    else if (row) view.resources.delete(row.id);
  });
  account.socket.on('worldState', payload => {
    if (payload.state?.resources) view.resources = new Map(payload.state.resources.filter(row => row.hp > 0).map(row => [row.id, row]));
  });
  return view;
}

async function approach(account, target) {
  let self = account.position || { x: account.join.x, z: account.join.z };
  for (let step = 0; step < 120 && Math.hypot(self.x - target.x, self.z - target.z) > 2.5; step++) {
    const dx = target.x - self.x, dz = target.z - self.z, length = Math.hypot(dx, dz);
    const ack = await h.socketAck(account.socket, 'state', { seq: account.seq = (account.seq || 0) + 1,
      x: target.x - dx / length * 2, z: target.z - dz / length * 2,
      angle: Math.atan2(dx, dz), moving: true, turning: false, crouching: false,
      vx: 5.5 * dx / length, vz: 5.5 * dz / length });
    self = ack.self || ack;
    await wait(60);
  }
  account.position = self;
  assert(Math.hypot(self.x - target.x, self.z - target.z) <= 3.2,
    'walk to the actual carcass: ' + JSON.stringify({ self, target }));
  await h.socketAck(account.socket, 'state', { seq: ++account.seq, x: self.x, z: self.z,
    angle: 0, moving: false, turning: false, crouching: false, vx: 0, vz: 0 });
}

(async () => {
  const accounts = [];
  try {
    await h.startServer();
    for (const role of ['skinner', 'observer']) {
      const account = await h.registerAccount(role, Date.now().toString(36));
      accounts.push(account);
      await h.connectAndJoin(account); h.closeSocket(account);
    }
    await wait(300); await h.stopServer();
    const usersFile = path.join(h.DATA_DIR, 'users.json'), savesFile = path.join(h.DATA_DIR, 'saves.json');
    const users = JSON.parse(fs.readFileSync(usersFile)), saves = JSON.parse(fs.readFileSync(savesFile));
    const source = require('../data/locations/oldDepot.json');
    const template = source.objects.find(row => row.id === 'depot_raider_01');
    const location = { ...source, id: 'carcassLifetimeArena', pvpMode: 'pve', objects: [-1, 1].map((x, i) => ({
      ...template, id: 'skinnable_' + i, model: 'kromkaGari', name: 'Skinning beast ' + i,
      tags: ['npc', 'enemy', 'animal'], position: { x, y: 0, z: -20 },
      entity: { kind: 'npc', role: 'animal', species: 'gari', creatureTypeId: 'gari',
        faction: 'monsters', hostileToPlayer: true, npcId: 'skinnable_' + i,
        stationary: true, atk: 0, hp: 1, loot: [] }
    })) };
    for (const key of ['worldSiteId', 'siteId', 'privateInstance', 'pveArea']) delete location[key];
    fs.mkdirSync(path.join(h.DATA_DIR, 'locations'), { recursive: true });
    fs.writeFileSync(path.join(h.DATA_DIR, 'locations', location.id + '.json'), JSON.stringify(location));
    for (const account of accounts) h.seedCharacterState(account, { locationId: location.id, level: 50,
      special: { str: 5, per: 10, end: 10, cha: 5, int: 5, agi: 10, luck: 10 },
      weapon: 'shotgun', weaponRuntimeId: 'ui_shotgun_skinning_' + account.role,
      ammoType: 'shotgunShell', loaded: 6, reserveAmmo: 30 }, users, saves);
    fs.writeFileSync(savesFile, JSON.stringify(saves));
    await h.startServer();
    assert.equal((await h.request('/health')).statusCode, 200);
    const [skinner, observer] = accounts;
    await h.connectAndJoin(skinner);
    const view = watch(skinner);
    const beasts = [...view.enemies.values()].filter(row => row.creatureTypeId === 'gari');
    assert.equal(beasts.length, 2, 'two real skinnable creatures spawned');
    for (const beast of beasts) {
      let killed = false;
      for (let shot = 0; shot < 8 && !killed; shot++) {
        const ack = await h.socketAck(skinner.socket, 'enemyHit', { weapon: 'shotgun', enemyId: beast.id, mode: 'single',
          shotDirX: beast.x - skinner.join.x, shotDirZ: beast.z - skinner.join.z,
          attackToken: 'skinning_' + Date.now() + '_' + shot }, 20000);
        assert(ack.ok, JSON.stringify(ack));
        killed = ack.killed;
        await wait(1300);
      }
      assert(killed, 'actual weapon must kill the beast');
    }
    await until('two carcasses', () => view.kills.length === 2);
    const [early, timed] = view.kills;
    assert(early.carcassId && timed.carcassId);
    await h.connectAndJoin(observer);
    const other = watch(observer);
    for (const kill of [early, timed]) {
      assert(other.enemies.get(kill.enemyId)?.dead, 'a new observer sees the dead model');
      assert(other.resources.has(kill.carcassId), 'a new observer sees its skinning resource');
    }
    const release = await h.socketAck(skinner.socket, 'releaseCorpseLoot', { enemyId: early.enemyId });
    assert(!release.removed, 'closing loot cannot remove a skinnable model');
    await approach(skinner, view.resources.get(early.carcassId));
    const start = await h.socketAck(skinner.socket, 'startGather', { id: early.carcassId });
    assert(start.ok, JSON.stringify(start));
    let remaining = start.resource.hp;
    while (remaining > 0) {
      await wait(start.cycleMs + 50);
      const harvest = await h.socketAck(skinner.socket, 'harvestResource', { id: early.carcassId });
      assert(harvest.ok, JSON.stringify(harvest));
      assert(harvest.item.id.startsWith('hide') && harvest.item.qty > 0);
      remaining = harvest.resource.hp;
      if (remaining > 0) {
        await wait(250);
        assert(view.enemies.get(early.enemyId)?.dead && other.enemies.get(early.enemyId)?.dead,
          'partial gathering retains the model for both players');
      }
    }
    await until('depleted body removed for both clients', () => !view.enemies.has(early.enemyId)
      && !other.enemies.has(early.enemyId) && !view.resources.has(early.carcassId) && !other.resources.has(early.carcassId));
    console.log('PASS actual kill, late observer, partial skinning and full depletion remove both model and hide for two clients');
    await approach(skinner, view.resources.get(timed.carcassId));
    const deadline = Number(timed.t) + 60000;
    await wait(Math.max(0, deadline - Date.now() - 2000));
    assert(view.enemies.get(timed.enemyId)?.dead && other.enemies.get(timed.enemyId)?.dead,
      'unskinned corpse remains just before the minute');
    const lastStart = await h.socketAck(skinner.socket, 'startGather', { id: timed.carcassId });
    assert(lastStart.ok, JSON.stringify(lastStart));
    await until('60 second expiry', () => !view.enemies.has(timed.enemyId) && !other.enemies.has(timed.enemyId)
      && !view.resources.has(timed.carcassId) && !other.resources.has(timed.carcassId), 12000);
    assert(Date.now() >= deadline, 'cleanup may not run early');
    const lateHarvest = await h.socketAck(skinner.socket, 'harvestResource', { id: timed.carcassId });
    const lateStart = await h.socketAck(skinner.socket, 'startGather', { id: timed.carcassId });
    assert(!lateHarvest.ok && !lateStart.ok, 'expired carcasses cannot be harvested or restarted');
    console.log('PASS real 60 second expiry during gathering, no late reward; /health and Socket.IO');
  } finally {
    for (const account of accounts) h.closeSocket(account);
    await h.stopServer(); h.cleanupSync();
  }
})().catch(error => { console.error(error); console.error(h.serverLogs().slice(-2000)); process.exitCode = 1; });
