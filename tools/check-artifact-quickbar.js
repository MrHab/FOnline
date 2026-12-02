'use strict';

const assert = require('node:assert/strict');
const { sanitizeQuickbarSlots } = require('../src/server/quickbar-slots');
const options = {
  baseItemId: id => id,
  itemIds: new Set(['medkit']),
  artifactItems: new Set(['artifactSpring'])
};
const sanitize = (slots, state) => sanitizeQuickbarSlots(slots, state, options);
const record = { id: 'art_owned_1', itemId: 'artifactSpring', stabilized: true, hot: false };
const state = {
  inventory: { medkit: 2 },
  equipment: {},
  artifactRecords: [record],
  artifactSlots: ['art_owned_1']
};

assert.deepEqual(Array.from(sanitize(['art_owned_1', 'medkit', 'art_forged'], state)),
  ['art_owned_1', 'medkit', null]);
state.artifactSlots = [];
assert.equal(sanitize(['art_owned_1'], state)[0], 'art_owned_1',
  'assignment survives unequip and is disabled at activation until re-equipped');
record.hot = true;
assert.equal(sanitize(['art_owned_1'], state)[0], null, 'hot artifacts cannot occupy a shortcut');
record.hot = false;
record.stabilized = false;
assert.equal(sanitize(['art_owned_1'], state)[0], null, 'unstabilized artifacts cannot occupy a shortcut');
record.stabilized = true;
assert.equal(sanitize(['art_unknown'], state)[0], null, 'forged artifact record is rejected');
assert.equal(sanitize([null, null, null, null, null, null, 'art_owned_1'], state)[0], 'art_owned_1',
  'legacy slots migrate into an available slot');
assert.equal(sanitize(['artifactSpring'], state)[0], record.id, 'Legacy artifact kind resolves to the owned instance');
const second = { ...record, id: 'second_spring' };
state.artifactRecords.push(second);
assert.equal(sanitize(['artifactSpring'], state)[0], null, 'Do not guess among different bag instances');
state.artifactSlots = [second.id];
assert.equal(sanitize(['artifactSpring'], state)[0], second.id, 'The equipped instance wins legacy migration');
second.hot = true;
assert.equal(sanitize([second.id], state)[0], null, 'A hot instance cannot be assigned explicitly');

console.log('Artifact quickbar persistence OK: instance identity, ownership, stabilization, unequip and six-slot migration');
