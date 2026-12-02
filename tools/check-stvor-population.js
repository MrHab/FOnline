#!/usr/bin/env node
'use strict';
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const assert = require('node:assert/strict');
const { build, services, TAG } = require('./lib/stvor-population');
const root = path.resolve(__dirname, '..');
const city = JSON.parse(fs.readFileSync(path.join(root, 'data/locations/sluiceCity.json')));
const actors = city.objects.filter(o => o.entity?.kind === 'npc');
assert.equal(actors.length, 15);
assert.equal(actors.filter(o => o.entity.role === 'guard').length, 6);
assert.equal(actors.filter(o => o.id.startsWith('stvor_resident_')).length, 4);
assert(!city.objects.some(o => o.id === 'city_artifact_outfitter'));
assert.equal(new Set(city.objects.map(o => o.id)).size, city.objects.length);
for (const id of services) assert(actors.find(o => o.id === id)?.entity.stationary);
const marina = actors.find(o => o.id === 'marina_velskaya');
assert.equal(marina.entity.npcId, 'marina_velskaya');
assert.equal(marina.entity.spawnedBy, 'named');
for (const service of ['registrar', 'auction', 'medic', 'repair'])
  assert.equal(actors.filter(o => o.entity.service === service).length, 1);
for (const actor of actors.filter(o => o.tags.includes(TAG))) {
  assert.equal(actor.entity.canDialogue, false);
  assert.equal(actor.entity.tradeEnabled, false);
  assert.equal(actor.entity.caps, 0);
}
assert.deepEqual(build(city), city, 'Rebuilding must preserve native floor heights and collision data');
for (const prop of city.objects.filter(o => o.tags?.includes(TAG) && !o.entity))
  if (prop.footprint) assert(prop.collision === 'none' || prop.collisionParts?.length, 'Baked prop must not create a server-only whole-footprint wall: ' + prop.id);

const source = fs.readFileSync(path.join(root, 'server.js'), 'utf8');
const fn = name => {
  const start = source.indexOf('function ' + name + '(');
  assert(start >= 0);
  return source.slice(start, source.indexOf('\n}', start) + 2);
};
const context = vm.createContext({
  locationDefinitionObjectTags: o => o.tags || [], locationDefinitionObjectEntity: o => o.entity || {},
  locationDefinitionObjectRole: o => o.entity?.role || '', authoredNpcDefaultHostility: o => o.entity?.hostileToPlayer,
  guardPostTarget: require('../src/server/npc-guard-post').guardPostTarget, npcRoutineSlotType: s => s,
  serverNpcIsNaturalCreature: () => false,
  npcScheduleAnchor: () => ({ x: 999, z: 999 }), roomEnemyDelete: (room, id) => room.enemies.delete(id)
});
for (const name of ['authoredNpcCanDialogue', 'npcRoutineFallbackTarget', 'spawnWastelandSiteWorkers', 'ensureServerFriendlyNpcSocialState', 'serverNpcTradeOpen']) vm.runInContext(fn(name), context);
assert.equal(context.authoredNpcCanDialogue({ entity: { role: 'worker', hostileToPlayer: false, canDialogue: false } }), false);
assert.equal(context.authoredNpcCanDialogue({ entity: { role: 'npc', hostileToPlayer: false, canDialogue: true } }), true);
assert.equal(context.authoredNpcCanDialogue({ entity: { role: 'monster', canDialogue: true } }), false);
const background = { tradeEnabled: false, canDialogue: false, hostileToPlayer: false, role: 'guard', traderStock: [], caps: 0 };
const originalBackground = structuredClone(background);
assert.equal(context.ensureServerFriendlyNpcSocialState(background), false);
assert.equal(context.ensureServerFriendlyNpcSocialState(null), false);
assert.deepEqual(background, originalBackground, 'Social setup must preserve explicit background interaction policy');
assert.equal(context.serverNpcTradeOpen(background), false);
const at = context.npcRoutineFallbackTarget({}, {}, { stationary: true, authoredLocationObjectId: 'resident', homeX: 0, homeZ: -31, x: 4, z: 5 }, { type: 'social' });
assert.equal(at.x, 0); assert.equal(at.z, -31);
const room = { enemies: new Map([['generated', { wastelandSiteWorkerLocationId: 'sluiceCity' }], ['authored', { authoredLocationId: 'sluiceCity' }]]) };
assert.equal(context.spawnWastelandSiteWorkers(room, city), 0);
assert(!room.enemies.has('generated')); assert(room.enemies.has('authored'));
console.log('Stvor population OK: 15 authored NPCs, protected services/quest identity, repeatable native placement, fixed work points, explicit interaction policy and generated-crowd replacement.');
