#!/usr/bin/env node
'use strict';

const fs = require('fs');
const path = require('path');
const harness = require('./check-combat-runtime');

function assert(condition, message, result) {
  if (!condition) throw new Error(`${message}: ${JSON.stringify(result)}`);
}

async function waitForLaserShot(combat) {
  assert(Number.isFinite(combat?.ap) && Number.isFinite(combat?.maxAp),
    'Shot did not return authoritative action points', combat);
  // Use the refill rate with a broken leg and also respect the weapon cooldown.
  // A fixed delay can leave too few points when an NPC injures the shooter.
  const refillMs = Math.ceil(Math.max(0, combat.maxAp - combat.ap) * 1000 / (1.8 * 0.78));
  const waitMs = Math.max(refillMs, Number(combat.cooldownRemainingMs || 0)) + 150;
  await new Promise(resolve => setTimeout(resolve, waitMs));
}

async function main() {
  const accounts = {};
  try {
    await harness.bootstrapCharacters(accounts);
    const locationFile = path.join(harness.DATA_DIR, 'locations', 'combatRuntimeArena.json');
    const location = JSON.parse(fs.readFileSync(locationFile, 'utf8'));
    const source = JSON.parse(fs.readFileSync(path.join(__dirname, '..', 'data', 'locations', 'oldDepot.json'), 'utf8'));
    const raider = source.objects.find(row => row.id === 'depot_raider_01');
    assert(raider, 'Missing test NPC template', null);
    const actor = (id, name, x, z) => ({
      ...raider, id, name, position: { x, y: 0, z },
      entity: { ...raider.entity, npcId: id, stationary: true, atk: 0, hp: 200 }
    });
    const lantern = {
      ...actor('free_aim_lantern', 'Peaceful lantern', 4, -17),
      model: 'kromkaLantern', tags: ['npc', 'animal'],
      entity: {
        kind: 'npc', npcId: 'free_aim_lantern', creatureTypeId: 'lantern',
        role: 'animal', faction: 'fonarniki', hostileToPlayer: false,
        stationary: true, hp: 200, atk: 4
      }
    };
    location.objects.push(
      actor('free_aim_front', 'Front interceptor', 0, -17),
      actor('free_aim_rear', 'Rear intended target', 0, -12),
      actor('free_aim_fog', 'Unselected fog target', 7, -17),
      lantern
    );
    fs.writeFileSync(locationFile, JSON.stringify(location));
    const usersFile = path.join(harness.DATA_DIR, 'users.json');
    const savesFile = path.join(harness.DATA_DIR, 'saves.json');
    const users = JSON.parse(fs.readFileSync(usersFile, 'utf8'));
    const saves = JSON.parse(fs.readFileSync(savesFile, 'utf8'));
    const meleeAccount = accounts.target;
    const meleeState = saves.characters[users.users[meleeAccount.login].id][meleeAccount.characterId].state;
    meleeState.player.x = 7;
    meleeState.player.z = -19;
    meleeState.equipment.weapon = 'knife';
    const coneAccount = accounts.untargeted;
    const coneState = saves.characters[users.users[coneAccount.login].id][coneAccount.characterId].state;
    coneState.inventory.shotgun = 1;
    coneState.inventory.shotgunShell = 12;
    coneState.equipment.weapon = 'shotgun';
    coneState.itemRuntime.shotgun = { baseId: 'shotgun', condition: 100, loaded: 3, createdAt: Date.now() };
    fs.writeFileSync(savesFile, JSON.stringify(saves));

    await harness.startServer();
    const shooter = accounts.cadence;
    await harness.connectAndJoin(shooter);
    const lanternAtJoin = (shooter.join.worldState?.enemies || shooter.join.enemies || [])
      .find(row => row.name === 'Peaceful lantern');
    assert(lanternAtJoin && lanternAtJoin.creatureTypeId === 'lantern'
      && lanternAtJoin.hostileToPlayer === false,
      'The peaceful lantern did not spawn in the combat arena', lanternAtJoin || null);
    const base = {
      weapon: 'laserPistol', mode: 'single',
      x: Number(shooter.join.x), z: Number(shooter.join.z),
      equipment: { weapon: 'laserPistol' }
    };
    const fire = async (targetX, targetZ) => {
      const token = `free_aim_${Date.now()}_${Math.random().toString(36).slice(2)}`;
      return harness.socketAck(shooter.socket, 'combatAttack', {
        ...base, targetX, targetZ, attackToken: token
      });
    };

    const intercepted = await fire(0, -12);
    assert(intercepted.ok && intercepted.enemy?.name === 'Front interceptor',
      'Shot passed through the first NPC', intercepted);
    await waitForLaserShot(intercepted.combat);
    const blind = await fire(7, -17);
    assert(blind.ok && blind.enemy?.name === 'Unselected fog target',
      'Free aim could not resolve an NPC without selecting it', blind);
    assert(Number(blind.combat?.loaded) === Number(intercepted.combat?.loaded) - 1,
      'Blind shot did not spend exactly one round', { intercepted, blind });
    let hunted = false;
    let previousShot = blind;
    const lanternShots = [];
    for (let shot = 0; shot < 5 && !hunted; shot++) {
      await waitForLaserShot(previousShot.combat);
      const current = await harness.socketAck(shooter.socket, 'requestWorldState', { reason: 'freeAimLantern' });
      const lanternNow = (current.state?.enemies || []).find(row => row.id === lanternAtJoin.id && !row.dead);
      assert(current.ok && lanternNow, 'The living lantern disappeared from the combat arena', lanternNow || null);
      const result = await fire(Number(lanternNow.x), Number(lanternNow.z));
      assert(result.ok, 'Server rejected the funded free-aim shot',
        { error: result.error, combat: result.combat });
      previousShot = result;
      lanternShots.push({ x: lanternNow.x, z: lanternNow.z, target: result.enemy?.name, hit: result.hit });
      // A valid free-aim ray can miss a moving actor or hit one in front of it.
      // Protection is only meaningful once the ray actually resolves the lantern.
      if (result.enemy?.id !== lanternNow.id) continue;
      assert(!result.protected,
        'A peaceful lantern was treated as an invulnerable protected NPC', {
          protected: result.protected,
          protectedReason: result.protectedReason,
          enemy: result.enemy && {
            id: result.enemy.id, name: result.enemy.name, hp: result.enemy.hp,
            creatureTypeId: result.enemy.creatureTypeId, role: result.enemy.role
          }
        });
      hunted = Number(result.enemy.hp) < Number(lanternNow.hp);
    }
    assert(hunted, 'Free aim did not wound the peaceful lantern', lanternShots);
    harness.closeSocket(shooter);
    await harness.connectAndJoin(meleeAccount);
    const melee = await harness.socketAck(meleeAccount.socket, 'combatAttack', {
      weapon: 'knife', mode: 'single',
      x: Number(meleeAccount.join.x), z: Number(meleeAccount.join.z),
      targetX: 7, targetZ: -17,
      attackToken: `free_aim_melee_${Date.now()}`
    });
    assert(melee.ok && melee.enemy?.name === 'Unselected fog target',
      'Free melee swing did not resolve an unselected NPC', melee);
    await harness.connectAndJoin(coneAccount);
    // Authored NPCs can be relocated to safe ground at spawn. Aim between
    // their authoritative positions rather than the original template point,
    // which can put one of the live actors outside the shotgun's cone.
    const coneTargets = (coneAccount.join.worldState?.enemies || coneAccount.join.enemies || [])
      .filter(row => ['Front interceptor', 'Rear intended target'].includes(row.name));
    assert(coneTargets.length === 2 && coneTargets.every(row => Number(row.hp) > 0),
      'Both live shotgun targets must be present', coneTargets.map(row => ({
        name: row.name, x: row.x, z: row.z, hp: row.hp
      })));
    const coneAim = {
      x: (Number(coneTargets[0].x) + Number(coneTargets[1].x)) / 2,
      z: (Number(coneTargets[0].z) + Number(coneTargets[1].z)) / 2
    };
    const cone = await harness.socketAck(coneAccount.socket, 'combatAttack', {
      weapon: 'shotgun', mode: 'single',
      x: Number(coneAccount.join.x), z: Number(coneAccount.join.z),
      targetX: coneAim.x, targetZ: coneAim.z,
      attackToken: `free_aim_cone_${Date.now()}`
    });
    const coneNames = new Set((cone.enemyResults || []).map(row => row.enemy?.name));
    assert(cone.ok && coneNames.has('Front interceptor') && coneNames.has('Rear intended target'),
      'Shotgun cone omitted unselected NPCs', {
        ok: cone.ok, error: cone.error, loaded: cone.combat?.loaded,
        origin: { x: coneAccount.join.x, z: coneAccount.join.z },
        aim: coneAim,
        enemiesAtJoin: (coneAccount.join.worldState?.enemies || coneAccount.join.enemies || [])
          .filter(row => ['Front interceptor', 'Rear intended target'].includes(row.name))
          .map(row => ({ name: row.name, x: row.x, z: row.z, hp: row.hp })),
        results: (cone.enemyResults || []).map(row => ({
          name: row.enemy?.name, x: row.enemy?.x, z: row.enemy?.z,
          ok: row.ok, error: row.error
        }))
      });
    assert(Number(cone.combat?.loaded) === 2, 'Shotgun cone spent more than one shell', cone);
    console.log('Free aim combat OK: first NPC intercepted a shot, unselected NPC resolved in fog for ranged and melee attacks, a peaceful lantern took damage, shotgun cone hit both NPCs and spent one shell.');
  } finally {
    for (const account of Object.values(accounts)) harness.closeSocket(account);
    await harness.stopServer();
    harness.cleanupSync();
  }
}

main().catch(error => {
  console.error(`Free aim combat check failed: ${error.message}`);
  console.error(harness.serverLogs().slice(-4000));
  process.exitCode = 1;
});
