#!/usr/bin/env node
'use strict';

const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const { setTimeout: delay } = require('node:timers/promises');
const h = require('./check-combat-runtime');
const { rememberEnemyAimPose, recentEnemyAimPose } = require('../src/server/combat-aim-history');

// The nearer player draws the NPC across the attacker's aim. Leave time for
// the attack request before the 500 ms history window closes.
const cases = [
  { room: 'combatMovingRanged', weapon: 'laserPistol', shooter: 'cadence', bait: 'persistence',
    start: { x: 0.2, z: -17.8 }, shooterX: 5.5, shooterZ: -17.8, baitX: 0, baitZ: -22,
    side: 0.62, maxDrift: 2.2, range: 9 },
  { room: 'combatMovingMelee', weapon: 'knife', shooter: 'target', bait: 'untargeted',
    start: { x: 7, z: -17.25 }, shooterX: 4.35, shooterZ: -17.25, baitX: 7, baitZ: -19.65,
    side: 0.66, maxDrift: 1.25, range: 2.95 },
];

function checkRecentPositions() {
  const npc = { x: 2, z: 0 };
  rememberEnemyAimPose(npc, 1000);
  npc.z = 1;
  rememberEnemyAimPose(npc, 1150);
  assert.equal(recentEnemyAimPose(npc, 2, 0, 0.65, 1300)?.z, 0);
  assert.equal(recentEnemyAimPose(npc, 2, -1, 0.65, 1300), null);
  assert.equal(recentEnemyAimPose(npc, 2, 0, 0.65, 1501), null);
  npc.dead = true;
  rememberEnemyAimPose(npc, 1320);
  assert.equal(recentEnemyAimPose(npc, 2, 0, 0.65, 1320), null);
}

function seed(accounts) {
  const folder = path.join(h.DATA_DIR, 'locations');
  const base = JSON.parse(fs.readFileSync(path.join(folder, 'combatRuntimeArena.json'), 'utf8'));
  const template = require('../data/locations/oldDepot.json').objects.find(row => row.id === 'depot_raider_01');
  const users = JSON.parse(fs.readFileSync(path.join(h.DATA_DIR, 'users.json'), 'utf8'));
  const file = path.join(h.DATA_DIR, 'saves.json');
  const saves = JSON.parse(fs.readFileSync(file, 'utf8'));
  for (const scenario of cases) {
    const { room, start, baitX, shooter, shooterZ, bait, weapon } = scenario;
    const npc = { ...template, id: 'moving_aim_npc', name: 'Moving aim witness',
      position: { ...start, y: 0 },
      entity: { ...template.entity, npcId: 'moving_aim_npc', stationary: false,
        // Leave enough travel within 450 ms even if the NPC changes target.
        // The slow fixture could stop one step short of the lateral threshold.
        role: 'monster', equipment: {}, speed: 5, hp: 850, atk: 1 } };
    fs.writeFileSync(path.join(folder, room + '.json'), JSON.stringify({
      ...base, id: room, name: room, objects: [npc]
    }));
    for (const [which, x, z] of [[shooter, scenario.shooterX ?? 0, shooterZ], [bait, baitX, scenario.baitZ]]) {
      const account = accounts[which];
      const state = saves.characters[users.users[account.login].id][account.characterId].state;
      state.currentLocationId = room;
      state.serverLocationContext = { locationId: room };
      Object.assign(state.player, { x, z });
      if (which === shooter) state.equipment.weapon = weapon;
    }
  }
  fs.writeFileSync(file, JSON.stringify(saves));
}

function aimAcrossMovement(shooter, old, current, maxRange) {
  const dx = current.x - old.x, dz = current.z - old.z;
  const length = Math.hypot(dx, dz);
  const acrossX = -dz / length, acrossZ = dx / length;
  const projection = (shooter.x - old.x) * acrossX + (shooter.z - old.z) * acrossZ;
  const distance = Math.min(maxRange, Math.max(0.9, Math.abs(projection)));
  const signed = projection < 0 ? -distance : distance;
  const origin = { x: old.x + acrossX * signed, z: old.z + acrossZ * signed };
  // A client pose within the normal movement compensation envelope. Using
  // the perpendicular lets either NPC approach direction produce the same test.
  return Math.hypot(origin.x - shooter.x, origin.z - shooter.z) <= 2.8 ? origin : null;
}

async function exercise(accounts, scenario) {
  const shooter = accounts[scenario.shooter];
  const bait = accounts[scenario.bait];
  await h.connectAndJoin(bait);
  await h.connectAndJoin(shooter);
  assert.equal(shooter.join.locationId, scenario.room);
  assert.equal(bait.join.roomId, shooter.join.roomId);
  const where = { x: shooter.join.x, z: shooter.join.z };
  console.log('Spawns', scenario.weapon, where, { x: bait.join.x, z: bait.join.z });
  const snapshots = [];
  const deadline = Date.now() + 5000;
  let witness;
  while (!witness && Date.now() < deadline) {
    const reply = await h.socketAck(shooter.socket, 'requestWorldState', { reason: 'movingAim' });
    const live = reply.state?.enemies?.find(row => row.name === 'Moving aim witness');
    assert(live && live.hp > 0, 'The moving test NPC is missing');
    const now = Date.now();
    const current = { x: live.x, z: live.z, hp: live.hp, at: now };
    for (const old of snapshots) {
      const moved = Math.hypot(current.x - old.x, current.z - old.z);
      if (now - old.at > 450 || moved <= scenario.side || moved > scenario.maxDrift) continue;
      const origin = aimAcrossMovement(where, old, current, scenario.range);
      if (!origin) continue;
      witness = { old, current, origin, moved, id: live.id };
      break;
    }
    snapshots.push(current);
    if (!witness) await delay(25);
  }
  assert(witness, 'The NPC did not leave the visible aim at a valid distance: ' + JSON.stringify({ where, snapshots: snapshots.filter((_, i) => i % 15 === 0) }));
  const result = await h.socketAck(shooter.socket, 'combatAttack', {
    ...witness.origin, weapon: scenario.weapon, mode: 'single', attackToken: `moving_aim_${scenario.weapon}`,
    targetX: witness.old.x, targetZ: witness.old.z,
  });
  console.log(JSON.stringify({ weapon: scenario.weapon, where, witness, result: {
    ok: result.ok, error: result.error, enemy: result.enemy?.id, chance: result.chance, damage: result.damage,
    hp: result.enemy?.hp, loaded: result.combat?.loaded, apCost: result.apCost,
  } }));
  assert(result.ok && result.enemy?.id === witness.id && result.chance > 0,
    'The attack spent resources without resolving the enemy from the recent server position');
  assert(result.combat && result.combat.ap < shooter.join.self.ap, 'The attack must spend action points');
  if (scenario.weapon === 'laserPistol') assert.equal(result.combat.loaded, 7, 'The shot must spend one round');
  if (result.hit) assert(result.damage > 0 && result.enemy.hp < witness.current.hp, 'Confirmed hit must reduce HP');
  h.closeSocket(shooter);
  h.closeSocket(bait);
}

async function main() {
  checkRecentPositions();
  const accounts = {};
  try {
    await h.bootstrapCharacters(accounts);
    seed(accounts);
    await h.startServer();
    for (const scenario of cases) {
      if (process.argv.length === 2 || process.argv.includes(scenario.weapon)) await exercise(accounts, scenario);
    }
  } finally {
    for (const account of Object.values(accounts)) h.closeSocket(account);
    await h.stopServer();
    h.cleanupSync();
  }
}

main().catch(error => { console.error(error); process.exitCode = 1; });
