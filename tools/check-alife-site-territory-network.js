#!/usr/bin/env node
'use strict';

const assert = require('node:assert/strict');
const fs = require('node:fs');
const http = require('node:http');
const path = require('node:path');
const h = require('./check-combat-runtime');
const { placeInZone } = require('./lib/zone-walk');
const lairPresentation = require('../src/server/lair-presentation');
const { loadModelColliderCatalog, modelColliderRadius } = require('../src/server/model-colliders');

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
const colliders = loadModelColliderCatalog(path.join(root, 'public/assets/models/wasteland/model-colliders.json'));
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
const insideHuntingGround = actor => withinOutline(actor.x - hunt.x, actor.z - hunt.z, hunt.outline);
const huntingSpots = ['progression', 'cadence', 'target', 'modification', 'trade'].map((role, i) => {
  const [ax, az] = hunt.outline[i];
  const [bx, bz] = hunt.outline[(i + 1) % hunt.outline.length];
  const x = (ax + bx) / 2;
  const z = (az + bz) / 2;
  const outward = 1 + 3.5 / Math.hypot(x, z);
  return { role, x: hunt.x + x * outward, z: hunt.z + z * outward };
});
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
  // The hunting player only joins after the idle patrol check, selecting an
  // edge based on the live patrol positions.
  for (const spot of huntingSpots) placeInZone(h, accounts, spot.role, zoneId, spot);
  const users = JSON.parse(fs.readFileSync(path.join(h.DATA_DIR, 'users.json'), 'utf8'));
  const savesPath = path.join(h.DATA_DIR, 'saves.json');
  const saves = JSON.parse(fs.readFileSync(savesPath, 'utf8'));
  for (const [role, weapon, ammunition] of [
    ['harvest', 'rifle', 'ammo556'], ...huntingSpots.map(spot => [spot.role, 'smg', 'ammo9'])
  ]) {
    const hunter = saves.characters[users.users[accounts[role].login].id][accounts[role].characterId].state;
    hunter.inventory = { ...hunter.inventory, [weapon]: 1, [ammunition]: 20 };
    hunter.equipment = { ...hunter.equipment, weapon };
    hunter.itemRuntime = { ...hunter.itemRuntime,
      [weapon]: { baseId: weapon, condition: 100, loaded: 8, createdAt: Date.now() } };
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
    let guardsAtShot = new Set();
    for (let attempt = 0; attempt < 4 && !shot?.hit; attempt += 1) {
      const aimWorld = await h.socketAck(attacker.socket, 'requestWorldState', { reason: 'lairGuardAim' });
      assert(aimWorld.ok, 'attacker receives current guard positions');
      const currentGuards = (aimWorld.state?.enemies || []).filter(row => row.siteId === lair.id && !row.dead);
      guardsAtShot = new Set(currentGuards.map(row => row.id));
      const aim = currentGuards.find(row => row.id === victim.id) || victim;
      shot = await h.socketAck(attacker.socket, 'enemyHit', {
        weapon: 'rifle', enemyId: victim.id, mode: 'single',
        attackToken: `lair_guard_${Date.now().toString(36)}_${attempt}`,
        shotDirX: aim.x - self.x, shotDirZ: aim.z - self.z,
        skillRanks: {}, talentRanks: {}
      });
      if (!shot?.hit) await delay(1200);
    }
    assert(shot?.ok && shot.hit, `attacker hits a lair guard: ${JSON.stringify(shot).slice(0, 300)}`);
    const combatStates = new Set(['chase', 'attack', 'tactical', 'pressure', 'reload', 'stagger', 'grenade']);
    let alerted = [];
    for (let i = 0; i < 10; i += 1) {
      await delay(400);
      const worldAfter = await h.socketAck(attacker.socket, 'requestWorldState', { reason: 'lairGuardAlert' });
      assert(worldAfter.ok, 'attacker receives the guard response');
      // Guards can emerge in later ticks. Only those present when the shot
      // happened could receive that alert.
      alerted = (worldAfter.state?.enemies || []).filter(row => guardsAtShot.has(row.id) && !row.dead);
      if (alerted.length >= 2 && alerted.every(row => combatStates.has(row.aiState))) break;
    }
    assert(alerted.some(row => row.id !== victim.id), 'another lair guard survived the alert');
    assert(alerted.every(row => combatStates.has(row.aiState)),
      `all surviving guards present at the shot react: ${alerted.map(row => `${row.aiState}@${row.x},${row.z}`).join(' ')}`);
    let spread = [];
    let leftPatrol = false;
    for (let i = 0; i < 20; i += 1) {
      await delay(500);
      const pursuit = await h.socketAck(attacker.socket, 'requestWorldState', { reason: 'lairGuardSpacing' });
      assert(pursuit.ok, 'attacker receives the pursuit positions');
      spread = (pursuit.state?.enemies || []).filter(row => row.siteId === lair.id && !row.dead);
      leftPatrol = spread.some(row => Math.hypot(row.x - lair.x, row.z - lair.z) > 14.3);
      if (leftPatrol) break;
    }
    assert(leftPatrol,
      `a lair guard pursues outside its patrol radius: ${spread.map(row => `${row.aiState}@${row.x},${row.z}`).join(' ')}`);
    assert(spread.length >= 2, 'at least two guards remain alive during pursuit');
    const bodyRadii = spread.map(actor => {
      const model = lairPresentation.catalog.creatures.find(row => row.modelKey === actor.modelKey);
      const radius = modelColliderRadius(colliders, model?.file, actor.scale);
      assert(radius > 0, `missing collider for guard model ${actor.modelKey}`);
      return radius;
    });
    for (let i = 0; i < spread.length; i += 1) {
      for (let j = i + 1; j < spread.length; j += 1) {
        const distance = Math.hypot(spread[i].x - spread[j].x, spread[i].z - spread[j].z);
        // NPC movement allows 8% collider overlap and publishes millimetre-rounded positions.
        const minimum = (bodyRadii[i] + bodyRadii[j]) * 0.92 - 0.002;
        assert(distance >= minimum,
          `lair guards overlap during pursuit: ${spread[i].id}/${spread[j].id} ${distance.toFixed(3)}m < ${minimum.toFixed(3)}m`);
      }
    }
    h.closeSocket(accounts.harvest);
    const activeMutants = async () => (await read()).find(row => row.lairId === hunt.id)?.actors
      .filter(actor => !actor.dead) || [];
    const distance = (a, b) => Math.hypot(a.x - b.x, a.z - b.z);
    const patrol = (await activeMutants()).filter(insideHuntingGround);
    assert(patrol.length >= 12, `hunting members are visible to observer: ${patrol.length}`);
    const rankedSpots = huntingSpots.map(spot => ({ ...spot,
      nearest: Math.min(...patrol.map(actor => distance(spot, actor)))
    })).sort((a, b) => a.nearest - b.nearest);
    const attempts = [];
    let beyondOutline = null;
    for (const spot of rankedSpots) {
      const hunter = accounts[spot.role];
      await h.connectAndJoin(hunter);
      try {
        const origin = { x: Number(hunter.join.x), z: Number(hunter.join.z) };
        const observation = { origin, nearest: null, hit: null, pursuer: null };
        attempts.push(observation);
        if (insideHuntingGround(origin)) continue;
        let provokedId = null;
        for (let shot = 0; shot < 3 && !provokedId; shot += 1) {
          const target = (await activeMutants()).filter(insideHuntingGround)
            .sort((a, b) => distance(a, origin) - distance(b, origin))[0];
          observation.nearest = target ? distance(target, origin) : null;
          if (!target || observation.nearest > 13) break;
          const hit = await h.socketAck(hunter.socket, 'enemyHit', {
            weapon: 'smg', enemyId: target.id, mode: 'single',
            attackToken: `hunting_pursuit_${spot.role}_${Date.now().toString(36)}_${shot}`,
            shotDirX: target.x - origin.x, shotDirZ: target.z - origin.z,
            skillRanks: {}, talentRanks: {}
          });
          observation.hit = { ok: hit.ok, error: hit.error, damage: hit.damage, killed: hit.killed };
          if (hit.ok && hit.hit && !hit.killed) provokedId = target.id;
          else if (hit.ok) await delay(3100);
          else break;
        }
        // The same live mutant must start inside and cross the authored polygon.
        for (let i = 0; provokedId && i < 24; i += 1) {
          const actor = (await activeMutants()).find(row => row.id === provokedId);
          observation.pursuer = actor && { x: actor.x, z: actor.z, state: actor.aiState };
          if (actor && !insideHuntingGround(actor)) {
            beyondOutline = actor;
            break;
          }
          await delay(400);
        }
      } finally {
        h.closeSocket(hunter);
      }
      if (beyondOutline) break;
    }
    assert(attempts.some(row => row.hit?.ok && row.hit.damage > 0 && !row.hit.killed),
      `attacker provokes a living hunting mutant: ${JSON.stringify(attempts)}`);
    assert(beyondOutline,
      `a hunting mutant pursues beyond the authored pentagon: ${JSON.stringify(attempts)}`);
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
    for (const account of Object.values(accounts)) h.closeSocket(account);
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
