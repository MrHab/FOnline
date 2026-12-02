#!/usr/bin/env node
'use strict';
const assert = require('node:assert/strict'), fs = require('node:fs'), vm = require('node:vm');
const doctrine = require('../src/server/npc-combat-doctrine');
const geometry = require('../src/server/enemy-ai');
const { circleBlockerPenalty } = require('../src/server/location-collision');
const source = fs.readFileSync(require('node:path').join(__dirname, '../server.js'), 'utf8');
const actors = ['a','b','c','d'].map((id,i) => ({ id, x: -8, z: -3+i*2, hp: 100,
  faction: 'patrol', speed: 2, targetId: 'player', vx: 0, vz: 0 }));
const room = { enemies: new Map(actors.map(a => [a.id,a])) };
const target = { id: 'player', x: 0, z: 0, faction: 'player' };
let now = 10000, queries = 0, ammo = true, line = true;
const moves = [];
const barrier = { modelRef: 'barrelCluster', x: 0, z: 0, halfX: 1, halfZ: .7, rotationY: 0 };
const context = vm.createContext({ npcDoctrine: doctrine, Map, Set, Math, Number,
  Date: { now: () => now },
  serverNpcIsNaturalCreature: a => !!a.creatureTypeId,
  serverNpcIsQuietService: () => false, serverCombatFactionGroup: v => v,
  roomEnemySpatialCandidates: r => { queries++; return [...r.enemies.values()]; },
  serverNpcWeaponDef: () => ({ id: 'rifle', ammoType: 'ammo' }), enemyVisionRange: () => 15,
  roomHasHighLineOfSight: () => line, npcHitStaggerActive: () => false,
  serverNpcCombatWeaponReady: () => ({ ready: ammo }), serverNpcAttackRange: () => 12,
  serverNpcLineOfFireClear: () => line, enemyCombatPointOpen: () => true,
  claimEnemyCombatPoint: (r,a,t,p) => p, invalidateEnemyPath: () => {},
  setEnemyLookAt: (a,t) => { a.lookX=t.x; a.lookZ=t.z; },
  findRangedNpcTacticalGoal: (r,a) => {
    const tactic = a.squadTactic;
    if (tactic.role === 'cover') return { x: a.x, z: a.z, kind: 'cover' };
    const angle = tactic.anchor + tactic.side * doctrine.config.squad.flankAngle;
    return { x: Math.cos(angle)*8, z: Math.sin(angle)*8, kind: 'flank' };
  },
  moveEnemyTowards: (r,a,x,z) => { moves.push({ id: a.id,x,z }); },
  serverFactionsHostile: (a,b) => a.faction !== b.faction, enemyMemoryMs: () => 4000,
  roomStaticCollisionCandidates: () => [barrier],
  serverBlockerIsLowBallisticCover: b => b.modelRef === 'barrelCluster',
  circleIntersectsRotatedBlocker: (x,z,r,b) => circleBlockerPenalty(x,z,r,b) > .0001,
  segmentIntersectsRotatedBlocker: geometry.segmentIntersectsRotatedBlocker,
  stableEnemyUnit: () => 0,
  roomTileDims:()=>({}), worldToTile:(x,z)=>({tx:x,tz:z}),
  isCrouchedTargetHiddenBehindLowCover:()=>false
});
for (const name of ['roomNpcSquadPlan','updateNpcSquadManeuver','enemyTacticalGoalIsFresh',
  'clearEnemyTacticalGoal','findNearestFactionFoe','roomNpcPointHasCover','updateNpcSquadCoverHold']) {
  const start = source.indexOf(`function ${name}(`);
  vm.runInContext(source.slice(start, source.indexOf('\nfunction ', start+1)), context);
}
const plans = actors.map(a => context.roomNpcSquadPlan(room,a,target,now));
assert.equal(queries,1, 'one spatial membership query per squad refresh');
assert.equal(plans.filter(p=>p.role==='flank').length,2);
assert.equal(plans.filter(p=>p.role==='cover').length,2);
const cover = actors[0], left = actors[1], right = actors[2];
assert(!context.updateNpcSquadManeuver(room,cover,target,{},.1,now), 'cover can continue normal authoritative fire');
assert(context.updateNpcSquadManeuver(room,left,target,{},.1,now));
assert(context.updateNpcSquadManeuver(room,right,target,{},.1,now));
assert.equal(left.aiState,'flank'); assert.equal(right.aiState,'flank');
assert(moves[0].z * moves[1].z < 0, 'opposite approaches');
assert.equal(doctrine.squadPositionScore({role:'cover'},target,target,true),.7);
const tactic = {role:'flank',side:1,anchor:Math.PI};
assert(doctrine.squadPositionScore(tactic,{x:-4,z:-6},target,false)
  > doctrine.squadPositionScore(tactic,{x:-4,z:6},target,false), 'directional scoring respects assigned side');
ammo=false; now+=100;
assert(!context.updateNpcSquadManeuver(room,left,target,{},.1,now), 'lost covering fire immediately releases ordinary combat');
assert.equal(left.tacticalGoalUntil,0);
ammo=true; cover.dead=true; actors[3].dead=true; now+=700;
const after=context.roomNpcSquadPlan(room,left,target,now);
assert.equal(after.role,'cover', 'survivor replaces lost cover');
assert.equal(context.roomNpcSquadPlan(room,right,target,now).role,'flank');
const singleton = { enemies:new Map([[left.id,left]]) };
assert.equal(context.roomNpcSquadPlan(singleton,left,target,now),null, 'a solo NPC keeps normal tactics');
line=false;
const foe={id:'foe',x:8,z:5,hp:100,faction:'enemy'};
const watcher={id:'watcher',x:0,z:0,hp:100,faction:'patrol',factionTargetId:'foe',
  lastKnownX:4,lastKnownZ:0,lastFactionSenseAt:now-1000};
const hiddenRoom={enemies:new Map([[foe.id,foe],[watcher.id,watcher]])};
let found=context.findNearestFactionFoe(hiddenRoom,watcher,null,null,now);
assert.equal(found.visible,false);assert.equal(found.distance,4);
assert.equal(watcher.lastKnownX,4);assert.equal(watcher.lastKnownZ,0);
assert.equal(watcher.lastFactionSenseAt,now-1000, 'hidden target cannot renew memory');
now+=4100;
assert.equal(context.findNearestFactionFoe(hiddenRoom,watcher,null,null,now).foe,null,'memory expires');
line=true;
found=context.findNearestFactionFoe(hiddenRoom,watcher,null,null,now);
assert.equal(found.visible,true);assert.equal(watcher.lastKnownX,8);assert.equal(watcher.lastKnownZ,5);
const protectedPoint={id:'protected',x:0,z:-2,squadRole:'cover',hp:100};
const incoming={id:'incoming',x:0,z:5,hp:100};
assert(context.roomNpcPointHasCover(room,protectedPoint,incoming));
assert(!context.roomNpcPointHasCover(room,{x:0,z:2},incoming),'cover must lie between actor and target');
assert(!context.roomNpcPointHasCover(room,{x:8,z:-2},incoming),'distant obstacle is not personal cover');
assert(context.updateNpcSquadCoverHold(room,protectedPoint,incoming,{},2000));
assert(protectedPoint.crouching);assert.equal(protectedPoint.aiState,'coverHold');
assert(!context.updateNpcSquadCoverHold(room,protectedPoint,incoming,{},2800),'peek interval releases normal fire');
// Run the real firing predicate: standing target is visible over low cover;
// the same target crouching is shielded by its actual static collider.
Object.assign(context, { worldToTile:()=>({tx:0,tz:0}), roomTileDims:()=>({}),
  enemyBodyRadius:()=>.42,
  isCrouchedTargetHiddenBehindLowCover:()=>false, roomBlockingDistanceOnRay:(r,x,z,dx,dz,d)=>d,
  roomStaticCollisionBlocksSegment:(r,x,z,tx,tz,rad,opts)=>!opts.ignoreLowCover
    && geometry.segmentIntersectsRotatedBlocker(x,z,tx,tz,barrier,rad,opts) });
let start=source.indexOf('function serverLineOfFireClearFrom(');
vm.runInContext(source.slice(start,source.indexOf('\nfunction ',start+1)),context);
protectedPoint.crouching=false;
assert(context.serverLineOfFireClearFrom(room,0,5,protectedPoint));
protectedPoint.crouching=true;
assert(!context.serverLineOfFireClearFrom(room,0,5,protectedPoint));
Object.assign(context, { actorHostilityKeys:()=>null, serverCreatureAttackFor:()=>null,
  npcAttackTelegraph:()=>null, serverNpcWeaponDef:()=>({id:'rifle',ammoType:'ammo'}) });
start=source.indexOf('function publicEnemyFrame(');
vm.runInContext(source.slice(start,source.indexOf('\nfunction ',start+1)),context);
const crouched=context.publicEnemyFrame({...protectedPoint,aiState:'coverHold',vx:0,vz:0},null,now);
assert(crouched.flags&256, 'compact frame carries the real crouched posture');
const standing=context.publicEnemyFrame({...protectedPoint,crouching:false},null,now);
assert(!(standing.flags&256), 'next absolute frame clears crouching without a separate event');
const corpse=context.publicEnemyFrame({...protectedPoint,dead:true},null,now);
assert(!(corpse.flags&256), 'death clears the posture flag');
console.log('NPC squad stage 3 OK: bounded cached membership, 2/2 cover and opposite flanks, no cover/ammo stall, casualty promotion, solo fallback and non-omniscient faction memory.');
