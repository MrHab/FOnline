#!/usr/bin/env node
'use strict';
const assert = require('node:assert/strict');
const fs = require('node:fs');
const vm = require('node:vm');
const { npcOccupationVisual } = require('../src/server/npc-occupation-presentation');
const city = require('../data/locations/sluiceCity.json');
const expected = {
  auctioneer: 'clerk', faction_registrar: 'clerk', marina_velskaya: 'clerk',
  medic: 'inspect', repairman: 'repair',
  stvor_resident_courtyard_a: 'converse', stvor_resident_courtyard_b: 'converse',
  stvor_resident_technical: 'repair', stvor_resident_workshop: 'inspect'
};
const actors = city.objects.filter(row => row.entity?.kind === 'npc').map(row => ({
  ...row.entity, authoredLocationId: city.id, authoredLocationObjectId: row.id,
  kromkaNamedNpcId: row.id === 'marina_velskaya' ? row.id : '',
  npcActivityType: row.entity.role === 'guard' ? 'guard' : 'work',
  npcActivityPhase: 'use', npcActivityVisualAction: 'work', aiState: 'work'
}));
for (const actor of actors) {
  const before = structuredClone(actor);
  const occupation = expected[actor.authoredLocationObjectId] || 'sentry';
  assert.equal(npcOccupationVisual(actor), occupation, actor.authoredLocationObjectId);
  assert.deepEqual(actor, before, 'Presentation must not mutate gameplay, equipment or services');
  assert.equal(npcOccupationVisual({ ...actor, aiState: 'dialogue' }), 'converse');
  for (const aiState of ['attack', 'combat', 'alarm', 'investigate', 'flee'])
    assert.equal(npcOccupationVisual({ ...actor, aiState }), 'work', `Keep ${aiState} priority`);
  for (const action of ['ability', 'grenade', 'heal', 'gather', 'mine', 'loot', 'cover', 'walk'])
    assert.equal(npcOccupationVisual(actor, action), action, `Do not replace explicit ${action}`);
  for (const override of [{ dead: true }, { hostileToPlayer: true }, { npcActivityPhase: 'travel' },
    { authoredLocationId: 'settlement' }])
    assert.equal(npcOccupationVisual({ ...actor, ...override }), 'work');
}
assert.equal(npcOccupationVisual({ ...actors[0], service: 'fastTravel' }, ''), 'converse');
assert.equal(npcOccupationVisual({ ...actors[0], service: 'stationMaster' }), 'inspect');
assert.equal(npcOccupationVisual({ ...actors[0], service: '', authoredLocationObjectId: 'unknown' }), 'work');

// Exercise the production delta serializer, not a duplicate of its wire format.
const source = fs.readFileSync(require.resolve('../server.js'), 'utf8');
const start = source.indexOf('function publicEnemyActivityDelta(');
const end = source.indexOf('\nfunction syncRoomEnemyActivityRevisions', start);
const context = vm.createContext({ npcOccupationVisual });
vm.runInContext(source.slice(start, end), context);
for (const actor of actors) {
  const delta = JSON.parse(JSON.stringify(context.publicEnemyActivityDelta({ ...actor, id: 'actor', npcActivityRevision: 7 })));
  assert.equal(delta.id, 'actor'); assert.equal(delta.a.length, 6);
  assert.equal(delta.a[0], 7); assert.equal(delta.a[3], npcOccupationVisual(actor));
  assert.equal(delta.a[1], actor.npcActivityType); assert.equal(delta.a[2], 'use');
}
console.log(`NPC occupation PASS: ${actors.length} authored actors, service/guard/dialogue mapping, interrupts and production activity delta`);
