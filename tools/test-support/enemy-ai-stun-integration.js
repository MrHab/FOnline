'use strict';

const assert = require('node:assert/strict');
const vm = require('node:vm');
const { applyNpcHitStagger, npcHitStaggerActive, npcAttackHitChance } = require('../../src/server/enemy-ai');
const { applyArtifactElectricHit, isArtifactStunned } = require('../../src/server/artifact-runtime');

module.exports = function checkEnemyStunIntegration(source) {
  // Execute whole production functions, following check-npc-combat-doctrine's
  // VM pattern. Extraction is only a loader, never an assertion about AI syntax.
  function load(context, name) {
    const start = source.indexOf(`function ${name}(`);
    const end = source.indexOf('\nfunction ', start + 1);
    assert(start >= 0 && end > start, `Cannot load production function ${name}`);
    vm.runInContext(source.slice(start, end), context, { filename: `server.js:${name}` });
  }

  function fixture(mode) {
    let clock = 100000;
    const actor = { id: 'stun-enemy', hp: 100, maxHp: 100, x: 0, z: 0,
      homeX: 0, homeZ: 0, ecologyPatrolRadius: 8, speed: 2,
      vx: 1, vz: -1, attackTimer: 0, wanderTimer: 0, aiState: 'attack' };
    const target = { id: 'stun-target', hp: 100, maxHp: 100, x: 1, z: 0 };
    const room = { id: 'stun-room', enemies: new Map([[actor.id, actor]]), rng: () => 0 };
    const events = [], snapshots = [];
    let senses = 0, steps = 0, grenades = 0;
    const context = vm.createContext({
      Date: { now: () => clock }, Map, Set, Math, Number, Array,
      npcHitStaggerActive, isArtifactStunned, npcAttackHitChance,
      serverEconomicMutationFrame: {}, KROMKA_ONBOARDING_CATALOG: {},
      ENEMY_RETURN_HOME_DISTANCE: 20,
      roomLocation: () => ({ id: 'stun-fixture', noRespawn: true }), normalizeLocationId: id => id,
      // Boundary fixture: one ordinary NPC, no faction opponents, heavy windup,
      // services, ecology jobs or spawning. Spatial/collision backends are open
      // terrain; sensing supplies one visible contact or no contact. Actual
      // updateServerEnemies owns interruption, locomotion arithmetic, attack
      // timing, HP subtraction, grenade cancellation and finally cleanup.
      caravanCinematicHeld: () => false, ensureRoomWorld: () => false,
      rebuildRoomEnemySpatialIndex: () => {}, roomEnemySpatialMovementPadding: () => 0,
      updateEncounterFactionCombat: () => new Set(), rebuildRoomEnemyAiLookupCaches: () => {},
      locationIsFactionCapital: () => false, updateCityCritterSlots: () => false,
      serverNpcArtifactCombatAbility: () => false, serverNpcIsQuietService: () => false,
      serverNpcIsKromkaOnboardingProtected: () => false,
      updateOnsitePartyActorLifecycle: () => false, updateEcologyActorLifecycle: () => false,
      serverUpdateStalkerArtifactSearch: () => false, updateNpcDailySchedule: () => false,
      updateWastelandSiteWorkerLabor: () => false, updateTerritoryGarrisonActor: () => false,
      updateEnemySearch: () => false, completeDepartedOnsiteParties: () => {},
      chooseVisibleEnemyTarget: () => {
        senses++;
        return mode === 'attack' ? { target, distance: 1 } : { target: null, distance: Infinity };
      },
      enemySenseIntervalMs: () => 100, enemyChaseMemoryMs: () => 6000,
      isEnemyStepOpen: () => { steps++; return true; },
      serverUpdateMournerScream: () => false,
      serverNpcPrepareCombatWeapon: () => ({ id: 'fists' }),
      enemyMeleeGoalNearTarget: () => null, serverNpcAttackRange: () => 2,
      serverNpcIsNaturalCreature: () => true,
      serverNpcCombatWeaponReady: () => ({ ready: true }), reserveEnemyMeleeCommit: () => true,
      serverBeginHeavyAttack: () => false, finishEnemyMeleeCommit: () => {}, serverFinishHeavyAttack: () => {},
      serverNpcAttackCooldownSeconds: () => 1, serverPlayerHasProtectedClanRally: () => false,
      serverNpcDamageRoll: () => 10, serverNpcShotgunDamageMultiplier: () => 1,
      serverEnemyAttackProfile: () => ({ damageType: 'physical' }),
      serverMitigateDamage: damage => ({ damage, absorbed: 0, protection: 0, threshold: 0 }),
      serverApplyDerivedVitals: () => {}, serverTrySecondChance: () => false,
      serverCurrentHp: player => player.hp, serverApplyInjuriesFromHit: () => [],
      serverVehicleHitDismount: () => {}, serverApplyArtifactImpact: () => {},
      sanitizeInjuries: injuries => injuries, serverNpcEquipmentSnapshot: equipment => equipment,
      emitServerNpcMelee: () => events.push({ name: 'melee' }),
      io: { to: recipient => ({ emit: (name, payload) => events.push({ recipient, name, payload }) }) },
      emitEnemySnapshot: (value, force) => snapshots.push({ value, force }),
      // We observe dispatch, not grenade physics/damage. A positive control
      // proves this sink is reachable for an ordinary primed grenade.
      resolveServerNpcGrenade: () => { grenades++; return { state: 'windup' }; }
    });
    for (const name of ['ensureEnemyHome', 'enemyHomeRadius', 'enemyEcologyTerritoryContains',
      'clearEnemyTacticalGoal', 'clearEnemyLook', 'setEnemyLookAt',
      'updateServerCreatureCommit', 'updateServerEnemies']) load(context, name);
    return {
      actor, target, room, events, snapshots,
      get clock() { return clock; },
      get work() { return { senses, steps, grenades }; },
      tick(at) {
        clock = at;
        context.updateServerEnemies(room, 0.1, { players: mode === 'attack' ? [target] : [], allowSpawn: false });
        assert.equal(room.enemyAiPlayers, null, 'AI must release its per-tick player lookup');
        assert.equal(room.npcCreatureLocks, null, 'AI must release its per-tick creature locks');
      }
    };
  }

  function suspend(f, kind) {
    if (kind !== 'artifact') assert(applyNpcHitStagger(f.actor, 22, f.clock, { critical: true }) > 0);
    if (kind !== 'hit') {
      f.actor.artifactRuntime = { wetUntil: f.clock + 10000 };
      assert(applyArtifactElectricHit(f.actor, 'electric', { flags: { wetElectricStun: true } }, f.clock));
    }
    return Math.max(f.actor.hitStaggerUntil || 0, f.actor.artifactRuntime?.stunnedUntil || 0);
  }

  function seedReadyIntent(f) {
    // Helpers also stop velocity. Restore pending intent so the tick itself
    // must enforce the lock; otherwise testing only the helper could pass.
    Object.assign(f.actor, { aiState: 'attack', vx: 3, vz: -2, attackTimer: 0, wanderTimer: 0 });
  }

  function assertStopped(f, label) {
    assert.equal(f.actor.x, 0, `${label}: no movement on X`);
    assert.equal(f.actor.z, 0, `${label}: no movement on Z`);
    assert.equal(f.actor.vx, 0, `${label}: cancel velocity X`);
    assert.equal(f.actor.vz, 0, `${label}: cancel velocity Z`);
    assert.equal(f.actor.attackTimer, 0, `${label}: attack cooldown must not advance`);
    assert.equal(f.target.hp, 100, `${label}: target takes no damage`);
    assert.equal(f.events.length, 0, `${label}: no attack emissions`);
    assert.deepEqual(f.work, { senses: 0, steps: 0, grenades: 0 }, `${label}: interrupt before normal AI/grenade dispatch`);
  }

  function assertResumed(f, mode, label) {
    assert(f.work.senses > 0, `${label}: normal sensing resumes`);
    if (mode === 'attack') {
      assert.equal(f.actor.aiState, 'attack', `${label}: combat resumes`);
      assert.equal(f.target.hp, 90, `${label}: production tick applies one attack's damage`);
      assert.equal(f.events.filter(e => e.name === 'enemyAttack').length, 1, `${label}: one authoritative attack`);
    } else {
      assert.equal(f.actor.aiState, 'idle', `${label}: ordinary wandering resumes`);
      assert(f.actor.x > 0 && f.work.steps > 0, `${label}: production locomotion advances on open terrain`);
      assert.equal(f.target.hp, 100);
    }
  }

  for (const mode of ['wander', 'attack']) {
    const control = fixture(mode);
    control.tick(control.clock);
    assertResumed(control, mode, `unstunned ${mode} control`);
    for (const kind of ['hit', 'artifact', 'both']) {
      const f = fixture(mode), until = suspend(f, kind);
      for (const at of [f.clock, until - 1]) {
        seedReadyIntent(f);
        f.tick(at);
        assertStopped(f, `${kind}/${mode} at ${at}`);
        assert.equal(f.actor.aiState, kind === 'hit' ? 'stagger' : 'stunned');
      }
      f.tick(until);
      assertResumed(f, mode, `${kind}/${mode} exact expiry`);
    }
  }

  const grenadeControl = fixture('attack');
  grenadeControl.actor.npcGrenade = { until: grenadeControl.clock + 1000 };
  grenadeControl.tick(grenadeControl.clock);
  assert.equal(grenadeControl.work.grenades, 1, 'unstunned grenade reaches its resolver');
  assert.equal(grenadeControl.actor.aiState, 'grenade');
  for (const kind of ['hit', 'artifact']) {
    const f = fixture('attack'), until = suspend(f, kind);
    f.actor.npcGrenade = { until: f.clock + 1 };
    f.actor.ecologyVisualAction = 'grenade';
    seedReadyIntent(f);
    f.tick(f.clock);
    assertStopped(f, `${kind}/grenade`);
    assert.equal(f.actor.npcGrenade, null, 'immobilization cancels the primed grenade');
    assert.equal(f.actor.ecologyVisualAction, '', 'grenade animation is cancelled');
    assert.equal(f.snapshots.length, 1, 'cancellation publishes exactly one snapshot');
    assert.equal(f.snapshots[0].value, f.room);
    assert.equal(f.snapshots[0].force, true);
    f.tick(until - 1);
    assert.equal(f.snapshots.length, 1, 'later locked tick does not republish grenade cancellation');
    f.tick(until);
    assertResumed(f, 'attack', `${kind}/cancelled grenade expiry`);
    assert.equal(f.work.grenades, 0, 'cancelled grenade cannot resolve after the lock expires');
  }
};
