'use strict';
process.env.NODE_ENV = 'test';
process.env.COMBAT_RUNTIME_WAIT_MS ||= '120000';
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const h = require('./check-combat-runtime');
const mutants = require('../data/mutants.json').types;
const wait = ms => new Promise(resolve => setTimeout(resolve, ms));
const ids = (process.env.MONSTER_MELEE_SPECIES || 'listener,gari,fold,rykhlyak,lantern,dustling').split(',');

(async () => {
  const accounts = [], traces = [];
  try {
    await h.startServer();
    for (const species of ids) {
      const account = await h.registerAccount('melee' + species, Date.now().toString(36));
      account.species = species; accounts.push(account);
      await h.connectAndJoin(account); h.closeSocket(account);
    }
    await wait(300); await h.stopServer();
    const users = JSON.parse(fs.readFileSync(path.join(h.DATA_DIR, 'users.json')));
    const savesFile = path.join(h.DATA_DIR, 'saves.json'), saves = JSON.parse(fs.readFileSync(savesFile));
    const source = require('../data/locations/oldDepot.json');
    const template = source.objects.find(row => row.id === 'depot_raider_01');
    fs.mkdirSync(path.join(h.DATA_DIR, 'locations'), { recursive: true });
    for (const account of accounts) {
      const kind = mutants.find(row => row.id === account.species);
      assert(kind);
      const location = { ...source, id: account.species + 'MeleeArena', pvpMode: 'pve',
        objects: [{ ...template, id: 'melee_' + account.species, model: kind.modelKey,
          name: kind.displayName, position: { x: 0, y: 0, z: -17 }, tags: ['npc', 'enemy', 'animal'],
          entity: { kind: 'npc', role: 'animal', species: account.species, creatureTypeId: account.species,
            faction: kind.faction, hostileToPlayer: true, npcId: 'melee_' + account.species,
            hp: 2000, atk: 4, speed: kind.stats.speed, loot: [] } }] };
      for (const key of ['worldSiteId', 'siteId', 'privateInstance', 'pveArea']) delete location[key];
      fs.writeFileSync(path.join(h.DATA_DIR, 'locations', location.id + '.json'), JSON.stringify(location));
      h.seedCharacterState(account, { locationId: location.id, level: 50,
        special: { str: 5, per: 10, end: 10, cha: 5, int: 5, agi: 10, luck: 10 },
        weapon: 'shotgun', weaponRuntimeId: 'ui_shotgun_melee_' + account.species,
        ammoType: 'shotgunShell', loaded: 6, reserveAmmo: 30 }, users, saves);
    }
    fs.writeFileSync(savesFile, JSON.stringify(saves));
    await h.startServer();
    assert.equal((await h.request('/health')).statusCode, 200);
    for (const account of accounts) {
      await h.connectAndJoin(account, { enemyFrameVersion: 1 });
      const trace = { species: account.species, swings: [], hits: [], positions: [], startedAt: Date.now() };
      traces.push(trace); account.trace = trace;
      account.position = { x: account.join.x, z: account.join.z };
      const monster = (account.join.enemies || account.join.worldState?.enemies || [])
        .find(row => row.creatureTypeId === account.species);
      assert(monster, 'Missing monster ' + account.species); account.enemyId = monster.id;
      account.socket.on('enemyMelee', payload => trace.swings.push({ ...payload, receivedAt: Date.now() }));
      account.socket.on('enemyAttack', payload => trace.hits.push(payload));
      account.socket.on('enemySnapshot', payload => {
        const actor = payload.enemies?.find(row => row.id === monster.id);
        if (actor) trace.positions.push({ x: actor.x, z: actor.z, state: actor.aiState,
          distance: Math.hypot(actor.x - account.position.x, actor.z - account.position.z), t: Date.now() });
      });
      const shot = await h.socketAck(account.socket, 'enemyHit', { weapon: 'shotgun', enemyId: monster.id,
        mode: 'single', shotDirX: monster.x - account.position.x, shotDirZ: monster.z - account.position.z,
        attackToken: 'melee_provoke_' + account.species + '_' + Date.now() });
      assert(shot.ok && !shot.killed, JSON.stringify(shot));
    }
    await wait(18000);
    for (const account of accounts) {
      const trace = account.trace;
      console.log(JSON.stringify({ phase: 'stationary', species: account.species, swings: trace.swings.length,
        hits: trace.hits.length, positions: trace.positions.slice(-12) }));
      assert(trace.swings.length >= 2 && trace.hits.length >= 1,
        account.species + ' must approach and repeatedly attack a stationary player');
      account.stationarySwings = trace.swings.length;
    }
    // Real movement updates: a slow lateral walk must not force exact slot
    // arrival forever. The player stays within a small, open test arena.
    for (let tick = 0; tick < 100; tick++) {
      await Promise.all(accounts.map(async account => {
        const direction = tick % 40 < 20 ? 1 : -1;
        const ack = await h.socketAck(account.socket, 'state', { seq: tick + 1,
          x: account.position.x + direction * .1, z: account.position.z, angle: direction * Math.PI / 2,
          moving: true, turning: false, crouching: false, vx: direction, vz: 0 });
        const self = ack.self || ack;
        if (Number.isFinite(self.x)) account.position = { x: self.x, z: self.z };
      }));
      await wait(100);
    }
    for (const account of accounts) {
      const swings = account.trace.swings.length - account.stationarySwings;
      console.log('Moving target: ' + account.species + ' swings=' + swings);
      assert(swings >= 1, account.species + ' must attack a walking target rather than orbit it forever');
    }
    console.log('PASS actual monster pursuit, stationary and moving player attacks, health and Socket.IO: ' + ids.join(', '));
  } finally {
    for (const account of accounts) h.closeSocket(account);
    await h.stopServer(); h.cleanupSync();
  }
})().catch(error => { console.error(error); console.error(h.serverLogs().slice(-2000)); process.exitCode = 1; });
