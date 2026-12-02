'use strict';
const assert = require('node:assert/strict');
const catalog = require('../data/artifacts.json');
const radiation = require('../src/server/artifact-radiation');
const { activeAbility, commitActiveAbility } = require('../src/server/artifact-active');

const fields = [
  { x: 0, z: 0, radius: 3, tier: 2, active: true },
  { x: 1, z: 0, radius: 3, tier: 5, active: true },
  { x: 0, z: 0, radius: 3, tier: 5, active: false }
];
assert.equal(radiation.fieldRadiationRate(fields, 0, 0), 5);
assert.equal(radiation.fieldRadiationRate(fields, 10, 0), 0);
const storm = { strength: 2, sheltered: false, storm: { here: { inside: true, intensity: 0.8 } } };
assert.equal(radiation.stormRadiationRate(storm), 2.4000000000000004);
assert.equal(Math.max(radiation.fieldRadiationRate(fields, 0, 0), radiation.stormRadiationRate(storm)), 5);
assert.equal(Math.max(radiation.fieldRadiationRate(fields, 10, 0), radiation.stormRadiationRate(storm)), 2.4000000000000004);
assert.equal(radiation.stormRadiationRate({ ...storm, sheltered: true }), 0);
assert.equal(radiation.stormRadiationRate({ ...storm, storm: { here: { inside: false, intensity: 1 } } }), 0);
const now = 1000000;
const player = { radiation: 250, equipment: { armor: 'hazmatSuit' }, artifactRuntime: { radioprotectorUntil: now + 1000 } };
assert(Math.abs(radiation.doseResistance(player, { radiationDoseResistance: 0.4 }, now) - 0.748) < 1e-9);
radiation.applyRadiation(player, 5, { radiationDoseResistance: 0.4 }, 1, now);
assert(Math.abs(player.radiation - 251.26) < 1e-9);
assert.equal(radiation.effectiveMaxHp(100, 250), 75);
assert.equal(radiation.effectiveMaxHp(100, 500), 50);
assert.equal(radiation.effectiveMaxHp(100, 1000), 50);
player.artifactRuntime.sorbentUntil = now + 20000;
radiation.applyRadiation(player, 0, {}, 1, now);
assert(Math.abs(player.radiation - 246.26) < 1e-9);
assert.equal(radiation.useRadiationMedicine(player, 'sorbent', now).ok, false);
assert.equal(radiation.useRadiationMedicine(player, 'strongAntirad', now).radiation, 96.25999999999999);
assert.equal(radiation.useRadiationMedicine(player, 'strongAntirad', now).ok, false);

function artifactPlayer(tier, seed = '') {
  return {
    equipment: { artifactBelt: 'artifactBelt2' },
    inventory: [{ id: 'artifactSpring', qty: 1 }],
    artifactRecords: [{ id: 'a', typeId: 'spring', itemId: 'artifactSpring', tier, seed, stabilized: true }],
    artifactSlots: ['a'],
    artifactRuntime: {}
  };
}
for (const [tier, expected] of [[1, 4], [2, 5], [3, 5.8], [4, 6.5], [5, 7.3]]) {
  const owner = artifactPlayer(tier);
  const ability = activeAbility(owner, catalog, 'a', now);
  assert.equal(ability.ok, true);
  assert.equal(ability.strength(5, 1), expected);
  commitActiveAbility(owner, ability, now);
  assert.equal(activeAbility(owner, catalog, 'a', now + 1000).ok, false);
  assert.equal(activeAbility(owner, catalog, 'a', now + 35000).ok, true);
}
assert.equal(activeAbility(artifactPlayer(2), catalog, 'wrong', now).ok, false);
console.log('Artifact radiation/active OK: field overlap, stacked resistance, dose and max HP, medicines, tier strength and cooldown.');
