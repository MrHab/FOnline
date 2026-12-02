#!/usr/bin/env node
'use strict';
const assert = require('node:assert/strict');
const d = require('../src/server/npc-combat-doctrine');
const { npcAttackTelegraph } = require('../src/server/enemy-ai');
const target = { id: 'target', x: 0, z: 0, hp: 100 };
const gari = slot => ({ id: `g${slot}`, creatureTypeId: 'gari', x: -8, z: 0 });
const front = gari(0), left = gari(1), right = gari(2);
assert.equal(d.packFlankGoal(front, target, 0, Math.PI, 1000), null);
const lp = d.packFlankGoal(left, target, 1, Math.PI, 1000);
const rp = d.packFlankGoal(right, target, 2, Math.PI, 1000);
assert(lp.z * rp.z < 0, 'flankers approach opposite sides');
assert(Math.hypot(lp.x, lp.z) > 3, 'flanks do not select the target centre');
assert.deepEqual(d.packFlankGoal(left, target, 1, Math.PI, 1200), lp);
assert.equal(d.packFlankGoal(left, target, 1, Math.PI, 6000), null, 'blocked flank expires');
right.x = rp.x; right.z = rp.z;
assert.equal(d.packFlankGoal(right, target, 2, Math.PI, 1500), null, 'reached flank switches to contact');
const actors = ['a','b','c','d'].map(id => ({ id }));
const roles = d.reconcileRoles(null, actors);
const survivors = d.reconcileRoles(roles, actors.filter(a => a.id !== 'b'));
assert.equal(survivors.get('c'), roles.get('c'));
assert.equal(d.reconcileRoles(survivors, [...actors.filter(a => a.id !== 'b'), { id: 'new' }]).get('new'), 1);

const heavy = () => ({ id: 'heavy', creatureTypeId: 'rykhlyak', x: -1.5, z: 0, hp: 100, targetId: target.id });
const attack = { id: 'bone_charge', telegraphMs: 820, cooldownMs: 2600 };
const r = heavy();
assert(d.beginHeavyAttack(r, target, attack, 2, 1000));
assert.equal(d.heavyAttackPhase(r, target, 1500), 'windup');
assert.equal(d.heavyAttackPhase(r, target, 1820), 'strike');
assert.equal(d.heavyAttackPhase(r, { ...target, x: -1.5, z: 1.5 }, 1820), 'miss', 'sidestep evades locked direction');
assert.equal(d.heavyAttackPhase(r, { ...target, x: 3 }, 1820), 'miss', 'out of range');
assert.equal(d.heavyAttackPhase(r, target, 1820, false), 'miss', 'wall prevents strike');
assert.equal(d.heavyAttackPhase(r, target, 1400, true, true), 'miss', 'stagger interrupts');
r.aiState = 'attack'; r.attackTimer = .82;
assert.equal(npcAttackTelegraph(r, { id: 'fists' }, { windowMs: 820 }).remainingMs, 820);
const factionHeavy = { ...r, targetId: '', factionTargetId: target.id };
assert.equal(npcAttackTelegraph(factionHeavy, { id: 'fists' }, { windowMs: 820 }).targetId, target.id);
d.finishHeavyAttack(r, 1820, false);
assert.equal(d.heavyAttackPhase(r, target, 2000), 'recover');
assert.equal(d.recoveryDamageMultiplier(r, 2000), 1.25);
assert.equal(d.recoveryDamageMultiplier(r, 3520), 1);
assert(!d.beginHeavyAttack(r, target, attack, 2, 2100));
assert(d.beginHeavyAttack(r, target, attack, 2, 3520));
d.finishHeavyAttack(r, 4340, true);
assert.equal(r.creatureRecoverUntil, 5440, 'successful strike has shorter recovery');

const listener = { creatureTypeId: 'listener' };
assert(!d.listenerCanDetect(listener, target, 2));
assert(d.listenerCanDetect(listener, { ...target, moving: true }, 2));
assert(!d.listenerCanDetect(listener, { ...target, moving: true, crouching: true }, 2));
assert(d.listenerCanDetect(listener, target, 1));
const listenerRadius = require('../src/server/model-colliders').modelColliderRadius(
  require('../src/server/model-colliders').loadModelColliderCatalog(
    require('node:path').join(__dirname, '../public/assets/models/wasteland/model-colliders.json')),
  'npc_kromka_listener.glb', .96);
const contact = listenerRadius + .4;
assert(contact + .08 > d.config.listener.stillDetectionRange, 'fixture reproduces the collider/detection mismatch');
assert(d.listenerCanDetect(listener, target, contact + .12, contact),
  'a stationary player at physical contact must be detectable');
assert(!d.listenerCanDetect(listener, target, contact + 1, contact),
  'touch detection must not turn a blind listener into a long range visual tracker');
assert(d.listenerCanDetect(listener, { ...target, moving: true, crouching: true }, contact + .12, contact),
  'crouching does not hide somebody touching the creature');
assert(d.listenerCanDetect({ creatureTypeId: 'gari' }, target, 8));
assert(!d.hasPoint({ x: null, z: null }, 'x', 'z'));
assert(d.hasPoint({ x: 0, z: 0 }, 'x', 'z'), 'an authored origin remains valid');
// Execute the actual search gate: null legacy coordinates must not create a
// fabricated investigation at the world origin for an idle/returning actor.
const fs = require('node:fs'), vm = require('node:vm');
const source = fs.readFileSync(require('node:path').join(__dirname, '../server.js'), 'utf8');
const start = source.indexOf('function updateEnemySearch(');
const body = source.slice(start, source.indexOf('\nfunction ', start + 1));
const context = vm.createContext({ npcDoctrine: d, Number, Array,
  beginEnemySearchAt: () => { throw Error('idle actor invented a noise point'); } });
vm.runInContext(body, context);
assert.equal(context.updateEnemySearch({}, { aiState: 'idle', investigateX: null, investigateZ: null, searchPoints: null }, .1, 1000), false);
const mutants = require('../data/mutants.json');
let time = 10000, wall = false;
const events = [], player = { ...target, x: 0, z: 0 };
Object.assign(context, {
  Date: { now: () => time }, Map, Math, Set,
  KROMKA_MUTANT_BY_ID: Object.fromEntries(mutants.types.map(row => [row.id, row])),
  clamp: (v, lo, hi) => Math.max(lo, Math.min(hi, v)),
  players: new Map([[player.id, player]]),
  npcHitStaggerActive: a => time < Number(a.hitStaggerUntil || 0),
  roomHasHighLineOfSight: () => !wall,
  setEnemyLookAt: (a, p) => { a.lookX = p.x; a.lookZ = p.z; },
  emitEnemySnapshot: () => {}, finishEnemyMeleeCommit: () => {},
  emitServerNpcMelee: (room, a, p, w, opts) => events.push({ id: a.id, ...opts }),
  io: { to: () => ({ emit: (name, value) => events.push({ name, ...value }) }) },
  serverNpcArmorProfile: () => ({}), serverEnemyArmorProfile: () => ({}),
  resolveDamageMitigation: raw => ({ damage: Math.round(raw) }),
  enemyVisionRange: () => 15, targetInsideVisionArc: () => true,
  enemyBodyRadius: actor => actor.creatureTypeId === 'listener' ? listenerRadius : .42,
  PLAYER_COLLISION_RADIUS: .4,
  serverSkillNorm: () => 0, serverTalentLevel: () => 0,
  enemyChaseMemoryMs: () => 6000,
  invalidateEnemyPath: () => {}, stableEnemyUnit: () => .5
});
for (const name of ['serverCreatureAttackFor','serverCommitCreatureAttack', 'serverBeginHeavyAttack',
  'serverFinishHeavyAttack','updateServerCreatureCommit','serverMitigateNpcDamage', 'serverMitigateEnemyDamage',
  'enemyCanSeePlayer','refreshEnemyTrackToMovingTarget']) {
  const start = source.indexOf(`function ${name}(`);
  vm.runInContext(source.slice(start, source.indexOf('\nfunction ', start + 1)), context);
}
const actual = heavy(), room = { enemies: new Map([[actual.id, actual]]), enemyAiPlayers: [player] };
assert(context.serverBeginHeavyAttack(room, actual, player, 2, time));
assert.equal(actual.attackTimer, .82);
time += 400;
assert(context.updateServerCreatureCommit(room, actual, time));
assert.equal(actual.lookX, 0);
assert.equal(actual.vx, 0);
player.z = 1.5;
time += 500;
assert(context.updateServerCreatureCommit(room, actual, time));
assert(events.some(e => e.name === 'enemyAttackMiss' && e.evaded));
assert.equal(actual.aiState, 'recover');
assert.equal(context.serverMitigateEnemyDamage(100, actual).damage, 125);
assert.equal(context.serverMitigateNpcDamage(100, actual).damage, 125);
time += 2000;
assert.equal(context.serverMitigateEnemyDamage(100, actual).damage, 100);
player.z = 0;
assert(context.serverBeginHeavyAttack(room, actual, player, 2, time));
time += 1200;
assert.equal(context.updateServerCreatureCommit(room, actual, time), false);
assert(actual.creatureStrikeReady, 'contact is released only after the full authored windup');
assert(context.serverBeginHeavyAttack(room, actual, { ...player, id: 'other-player' }, 2, time),
  'a released heavy strike cannot be redirected to a different actor');
context.serverFinishHeavyAttack(actual, time, true);
assert.equal(actual.aiState, 'recover');
// Hidden movement cannot refresh the actual production tracking adapter.
wall = true;
const listening = { creatureTypeId: 'listener', x: -1.5, z: 0, lastKnownX: 0, lastKnownZ: 0,
  trackingUntil: time + 6000, nextTrackRefreshAt: 0 };
player.x = 8; player.z = 5;
context.refreshEnemyTrackToMovingTarget(room, listening, player, time);
assert.equal(listening.lastKnownX, 0); assert.equal(listening.lastKnownZ, 0);
wall = false;
context.refreshEnemyTrackToMovingTarget(room, listening, player, time);
assert.equal(listening.lastKnownX, 0, 'blind listener does not see a distant still target even without a wall');
const hearing = { id: 'listener', creatureTypeId: 'listener', x: 0, z: 0, hp: 100 };
const gunner = { id: 'gunner', x: 12, z: 4, hp: 100 };
const noiseRoom = { npcHasListeners: true, enemies: new Map([[hearing.id, hearing],[gunner.id,gunner]]) };
Object.assign(context, { roomEnemySpatialCandidates: room => [...room.enemies.values()],
  serverFactionsHostile: () => true, enemyHearingRange: () => 22 });
let fnStart=source.indexOf('function serverListenersHearNpcShot(');
vm.runInContext(source.slice(fnStart,source.indexOf('\nfunction ',fnStart+1)),context);
context.serverListenersHearNpcShot(noiseRoom,gunner,time);
assert.equal(hearing.factionTargetId,gunner.id);
assert.equal(hearing.lastKnownX,12); assert.equal(hearing.lastKnownZ,4);
gunner.x=17;
assert.equal(hearing.lastKnownX,12, 'movement after an NPC shot does not update the heard point');
context.serverListenersHearNpcShot(noiseRoom,gunner,time+1000);
assert.equal(hearing.lastKnownX,17, 'a new shot can update the heard point');
console.log('NPC doctrine stage 2 OK: stable pack roles, bounded flanks, locked heavy strike, miss/interruption, recovery vulnerability, listener still/moving/crouching detection.');
