#!/usr/bin/env node
'use strict';

const assert = require('node:assert/strict');
const fs = require('node:fs');
const http = require('node:http');
const path = require('node:path');
const h = require('./check-combat-runtime');
const { placeInZone } = require('./lib/zone-walk');
const lairPresentation = require('../src/server/lair-presentation');

const token = 'alife-site-territory-check-0123456789abcdef';
process.env.DEV_API_MODE = 'token';
process.env.DEV_ADMIN_TOKEN = token;
const root = path.resolve(__dirname, '..');
const authored = JSON.parse(fs.readFileSync(path.join(root, 'data/kromka/open-world-alife.json'), 'utf8'));
const economy = JSON.parse(fs.readFileSync(path.join(root, 'data/kromka/economy.json'), 'utf8'));
economy.worldModel.dangerEcology = true;
const scratch = path.join(h.DATA_DIR, 'site-territory-economy.json');
fs.writeFileSync(scratch, JSON.stringify(economy));
process.env.KROMKA_ECONOMY_FILE = scratch;

const zoneId = 'z_04_07';
const lair = authored.lairAnchors.find(row => row.locationId === zoneId);
const hunt = authored.huntingGrounds.find(row => row.locationId === zoneId);
assert(lair && hunt);
const accounts = {};
const delay = ms => new Promise(resolve => setTimeout(resolve, ms));
const withinOutline = (x, z, outline) => {
  let inside = false;
  for (let i = 0, j = outline.length - 1; i < outline.length; j = i++) {
    const [xi, zi] = outline[i];
    const [xj, zj] = outline[j];
    // publicEnemy transmits millimetres; points on the authored boundary are
    // inside, with only the network rounding tolerance (not a metre of slack).
    const dx = xj - xi, dz = zj - zi;
    const t = Math.max(0, Math.min(1, ((x - xi) * dx + (z - zi) * dz) / (dx * dx + dz * dz)));
    if (Math.hypot(x - xi - dx * t, z - zi - dz * t) <= 0.002) return true;
    if ((zi > z) !== (zj > z) && x < (xj - xi) * (z - zi) / (zj - zi) + xi) inside = !inside;
  }
  return inside;
};
const devGet = route => new Promise((resolve, reject) => {
  http.get(h.baseUrl() + route, { headers: { 'x-dev-token': token } }, res => {
    let body = '';
    res.on('data', chunk => { body += chunk; });
    res.on('end', () => {
      try { resolve(JSON.parse(body)); } catch (error) { reject(error); }
    });
  }).on('error', reject);
});

(async () => {
  await h.bootstrapCharacters(accounts);
  // Наблюдатель стоит далеко от обоих участков и не вызывает боевую погоню.
  placeInZone(h, accounts, 'untargeted', zoneId, { x: 104, z: -103 });
  // Стрелок подходит со стороны постов у выхода из логова. Дистанция до
  // центра заставляет часть охраны выйти за границу мирного патруля.
  const { guard } = lairPresentation.definition(lair.speciesId);
  const approach = lairPresentation.point(lair, guard.x, Math.sign(guard.z) * 23);
  placeInZone(h, accounts, 'harvest', zoneId, approach);
  // Третий игрок появляется за восточной гранью угодья только после проверки
  // мирного патруля, чтобы само присутствие не выманивало мутантов раньше боя.
  placeInZone(h, accounts, 'progression', zoneId, { x: hunt.x + 28, z: hunt.z });
  const users = JSON.parse(fs.readFileSync(path.join(h.DATA_DIR, 'users.json'), 'utf8'));
  const savesPath = path.join(h.DATA_DIR, 'saves.json');
  const saves = JSON.parse(fs.readFileSync(savesPath, 'utf8'));
  for (const role of ['harvest', 'progression']) {
    const hunter = saves.characters[users.users[accounts[role].login].id][accounts[role].characterId].state;
    hunter.inventory = { ...hunter.inventory, rifle: 1, ammo556: 20 };
    hunter.equipment = { ...hunter.equipment, weapon: 'rifle' };
    hunter.itemRuntime = { ...hunter.itemRuntime,
      rifle: { baseId: 'rifle', condition: 100, loaded: 8, createdAt: Date.now() } };
  }
  fs.writeFileSync(savesPath, JSON.stringify(saves));
  await h.startServer();
  try {
    await h.connectAndJoin(accounts.untargeted);
    await h.connectAndJoin(accounts.harvest);
    assert.equal((await devGet('/health')).ok, true);
    const read = async () => {
      const near = (await devGet('/api/dev/danger-ecology?sx=4&sy=7&radius=0')).near;
      const snapshot = await h.socketAck(accounts.untargeted.socket, 'requestWorldState', { reason: 'exactSitePositions' });
      assert(snapshot.ok, 'observer receives precise authoritative positions');
      // The diagnostic endpoint rounds to whole metres. Those coordinates
      // cannot decide containment beside a sloping pentagon edge.
      return near.map(group => ({ ...group, actors: (snapshot.state?.enemies || [])
        .filter(actor => actor.siteId === group.lairId)
        .map(actor => ({ ...actor, memberId: actor.id })) }));
    };
    let rows = [];
    for (let i = 0; i < 30; i += 1) {
      rows = await read();
      if (rows.some(row => row.lairId === lair.id && row.actors.length)
        && rows.some(row => row.lairId === hunt.id && row.actors.length >= 12)) break;
      await delay(500);
    }
    const check = rows => {
      const denActors = rows.find(row => row.lairId === lair.id)?.actors || [];
      const huntActors = rows.find(row => row.lairId === hunt.id)?.actors || [];
      assert(denActors.length > 0, 'fixed lair guards materialize');
      assert(huntActors.length >= 12, `hunting area distributes most of its 15 members: ${huntActors.length}`);
      for (const actor of denActors) assert(Math.hypot(actor.x - lair.x, actor.z - lair.z) <= 14.8,
        `lair guard ${actor.memberId} left its post: ${actor.x},${actor.z}`);
      for (const actor of huntActors) assert(Math.hypot(actor.x - hunt.x, actor.z - hunt.z) <= hunt.radius - 0.8,
        `hunting member ${actor.memberId} left the territory: ${actor.x},${actor.z}`);
      for (const actor of huntActors) assert(withinOutline(actor.x - hunt.x, actor.z - hunt.z, hunt.outline),
        `hunting member ${actor.memberId} left the visible pentagon: ${actor.x},${actor.z}`);
      return { denActors, huntActors };
    };
    const first = check(rows);
    const world = await devGet('/api/world-map');
    const zone = world.map?.zones?.find(row => row.id === zoneId);
    const denMarker = zone?.alifeSites?.find(row => row.id === lair.id);
    assert(denMarker && denMarker.kind === 'lair' && denMarker.active,
      'occupied lair is visible on the global map');
    assert.equal(denMarker.u, (lair.x + 160) / 320);
    assert.equal(denMarker.v, (160 - lair.z) / 320);
    assert(denMarker.speciesId && denMarker.displayName?.startsWith('Логово:'),
      'global lair marker carries its species and readable name');
    let second = first;
    for (let i = 0; i < 7; i += 1) {
      await delay(1000);
      second = check(await read());
    }
    assert(second.huntActors.some(actor => first.huntActors.some(before => before.memberId === actor.memberId
      && Math.hypot(before.x - actor.x, before.z - actor.z) >= 1)),
    'hunting members patrol inside the territory');
    const attacker = accounts.harvest;
    const worldBefore = await h.socketAck(attacker.socket, 'requestWorldState', { reason: 'lairGuardAi' });
    assert(worldBefore.ok, 'attacker receives the lair guards');
    const guards = (worldBefore.state?.enemies || []).filter(row => row.siteId === lair.id && !row.dead);
    assert(guards.length >= 2, `at least two lair guards are present: ${guards.length}`);
    const self = { x: Number(attacker.join.x), z: Number(attacker.join.z) };
    const victim = guards.sort((a, b) => Math.hypot(a.x - self.x, a.z - self.z)
      - Math.hypot(b.x - self.x, b.z - self.z))[0];
    let shot = null;
    for (let attempt = 0; attempt < 4 && !shot?.hit; attempt += 1) {
      const aimWorld = await h.socketAck(attacker.socket, 'requestWorldState', { reason: 'lairGuardAim' });
      const aim = (aimWorld.state?.enemies || []).find(row => row.id === victim.id && !row.dead) || victim;
      shot = await h.socketAck(attacker.socket, 'enemyHit', {
        weapon: 'rifle', enemyId: victim.id, mode: 'single',
        attackToken: `lair_guard_${Date.now().toString(36)}_${attempt}`,
        shotDirX: aim.x - self.x, shotDirZ: aim.z - self.z,
        skillRanks: {}, talentRanks: {}
      });
      if (!shot?.hit) await delay(1200);
    }
    assert(shot?.ok && shot.hit, `attacker hits a lair guard: ${JSON.stringify(shot).slice(0, 300)}`);
    await delay(450);
    const worldAfter = await h.socketAck(attacker.socket, 'requestWorldState', { reason: 'lairGuardAlert' });
    const alerted = (worldAfter.state?.enemies || []).filter(row => row.siteId === lair.id && !row.dead);
    assert(alerted.some(row => row.id !== victim.id), 'another lair guard survived the alert');
    assert(alerted.every(row => ['chase', 'attack', 'tactical', 'pressure', 'reload', 'stagger', 'grenade'].includes(row.aiState)),
      `all surviving lair guards react to the attack: ${alerted.map(row => `${row.aiState}@${row.x},${row.z}`).join(' ')}`);
    await delay(5000);
    const pursuit = await h.socketAck(attacker.socket, 'requestWorldState', { reason: 'lairGuardSpacing' });
    const spread = (pursuit.state?.enemies || []).filter(row => row.siteId === lair.id && !row.dead);
    assert(spread.some(row => Math.hypot(row.x - lair.x, row.z - lair.z) > 14.3),
      `a lair guard pursues outside its patrol radius: ${spread.map(row => `${row.aiState}@${row.x},${row.z}`).join(' ')}`);
    if (spread.length >= 2) {
      let widest = 0;
      for (let i = 0; i < spread.length; i += 1) {
        for (let j = i + 1; j < spread.length; j += 1) {
          widest = Math.max(widest, Math.hypot(spread[i].x - spread[j].x, spread[i].z - spread[j].z));
        }
      }
      assert(widest >= 3, `lair guards keep separate pursuit positions: ${spread.map(row => `${row.x},${row.z}`).join(' ')}`);
    }
    h.closeSocket(accounts.harvest);
    await h.connectAndJoin(accounts.progression);
    const huntAttacker = accounts.progression;
    const huntSelf = { x: Number(huntAttacker.join.x), z: Number(huntAttacker.join.z) };
    assert(!withinOutline(huntSelf.x - hunt.x, huntSelf.z - hunt.z, hunt.outline),
      'hunting attacker starts beyond the visible territory');
    const huntingWorld = await h.socketAck(huntAttacker.socket, 'requestWorldState', { reason: 'huntingPursuit' });
    const mutants = (huntingWorld.state?.enemies || []).filter(row => row.siteId === hunt.id && !row.dead);
    assert(mutants.length >= 12, `hunting members are visible to attacker: ${mutants.length}`);
    const nearest = mutants.sort((a, b) => Math.hypot(a.x - huntSelf.x, a.z - huntSelf.z)
      - Math.hypot(b.x - huntSelf.x, b.z - huntSelf.z))[0];
    let huntShot = null;
    for (let attempt = 0; attempt < 4 && !huntShot?.hit; attempt += 1) {
      const latest = await h.socketAck(huntAttacker.socket, 'requestWorldState', { reason: 'huntingAim' });
      const aim = (latest.state?.enemies || []).find(row => row.id === nearest.id && !row.dead) || nearest;
      huntShot = await h.socketAck(huntAttacker.socket, 'enemyHit', {
        weapon: 'rifle', enemyId: nearest.id, mode: 'single',
        attackToken: `hunting_pursuit_${Date.now().toString(36)}_${attempt}`,
        shotDirX: aim.x - huntSelf.x, shotDirZ: aim.z - huntSelf.z,
        skillRanks: {}, talentRanks: {}
      });
      if (!huntShot?.hit) await delay(1200);
    }
    assert(huntShot?.ok && huntShot.hit,
      `attacker hits a hunting mutant: ${JSON.stringify(huntShot).slice(0, 300)}`);
    let beyondOutline = null;
    for (let i = 0; i < 30 && !beyondOutline; i += 1) {
      const moving = (await read()).find(row => row.lairId === hunt.id)?.actors || [];
      beyondOutline = moving.find(actor => !withinOutline(actor.x - hunt.x, actor.z - hunt.z, hunt.outline)) || null;
      if (!beyondOutline) await delay(500);
    }
    assert(beyondOutline,
      'a hunting mutant pursues an attacker beyond the authored pentagon');
    h.closeSocket(accounts.progression);
    let returned = false;
    for (let i = 0; i < 90 && !returned; i += 1) {
      const sites = await read();
      const den = sites.find(row => row.lairId === lair.id)?.actors || [];
      const ground = sites.find(row => row.lairId === hunt.id)?.actors || [];
      returned = den.length > 0 && ground.length >= 12
        && den.every(actor => Math.hypot(actor.x - lair.x, actor.z - lair.z) <= 14.8)
        && ground.every(actor => withinOutline(actor.x - hunt.x, actor.z - hunt.z, hunt.outline));
      if (!returned) await delay(500);
    }
    assert(returned, 'lair guards and hunting mutants return inside their sites after losing attackers: '
      + JSON.stringify(await read()));
    console.log('PASS lair and hunting pursuit beyond territory, return home, idle bounds, Socket.IO and /health');
  } finally {
    h.closeSocket(accounts.untargeted);
    h.closeSocket(accounts.harvest);
    h.closeSocket(accounts.progression);
    await h.stopServer();
    h.cleanupSync();
  }
})().catch(async error => {
  console.error(error);
  console.error(h.serverLogs().slice(-3000));
  await h.stopServer();
  h.cleanupSync();
  process.exitCode = 1;
});
