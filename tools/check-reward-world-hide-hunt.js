'use strict';

// Pure target selection only; the strategy integration check owns real hunt
// costs, pending actions, native corpse/gather output and exact replay.
const assert = require('node:assert/strict');
const { findHideHunt } = require('./reward-world-sources');
const tiers = require('../src/server/kromka-tiers');
const path = require('node:path');
const { config } = tiers.readTieredCatalogs(path.join(__dirname, '../data'));
const creatures = new Map(require('../data/mutants.json').types.map(row => [row.id, row]));
const hide = config.families.find(row => row.resourceType === 'hide').raw.ids;
function fixture({ species = 'dustling', tier = 1, mode = 'pve', strategyMode = 'maintained', sourceMode = 'authored' } = {}) {
  return { options: { sourceMode, strategyMode }, agents: new Map([['owner', { id: 'owner', species, tier, mode,
    wallet: 123, inventory: new Map(), timeRemainingMs: 0 }]]), now: 1000, randomState: 17,
  resources: [], pendingActions: {}, book: { treasury: 3000, stock: {}, receipts: {} } };
}
for (const sourceMode of ['legacy-v3', 'unrecognized'])
  assert.equal(findHideHunt(fixture({ sourceMode }), 'owner', hide[0]), null);
for (const strategyMode of ['baseline', 'unrecognized', null])
  assert.equal(findHideHunt(fixture({ strategyMode }), 'owner', hide[0]), null);
const unversioned = fixture(); delete unversioned.options.strategyMode;
assert.equal(findHideHunt(unversioned, 'owner', hide[0]), null);
for (const itemId of ['ore', 'leather', 'skin', 'hideT0', 'hideT6', undefined])
  assert.equal(findHideHunt(fixture(), 'owner', itemId), null);
assert.equal(findHideHunt(fixture(), 'foreign-owner', hide[0]), null);

for (let tier = 1; tier <= 5; tier++) {
  const world = fixture({ species: 'dustling', tier: 5, mode: 'pvpBlack' }), before = structuredClone(world);
  const chosen = findHideHunt(world, 'owner', hide[tier - 1]);
  assert(chosen); assert.equal(chosen.tier, tier); assert.equal(chosen.itemId, hide[tier - 1]);
  assert.equal(chosen.species, 'gari');
  assert.equal(chosen.mode, ['pve', 'pve', 'pvp', 'pvpFullDrop', 'pvpBlack'][tier - 1]);
  const creature = creatures.get(chosen.species);
  assert.equal(creature.hostileByDefault, true); assert.notEqual(creature.classification, 'human');
  assert(config.hideDrops.species.includes(chosen.species));
  assert(config.enemies.species[chosen.species].tiers.includes(tier));
  assert.equal(chosen.selectionCoverage.geography, false); assert.equal(chosen.selectionCoverage.spawnPopulation, false);
  assert.equal(Object.hasOwn(chosen, 'qty'), false, 'Target selection claimed delivered hide');
  assert.deepEqual(world, before, 'Pure target selection changed resources, cash, RNG or clock');
}
for (const species of ['rat', 'lantern', 'burned', 'mourner', 'dustling', 'not-native']) {
  const chosen = findHideHunt(fixture({ species }), 'owner', hide[0]);
  assert.equal(chosen.species, 'gari', `Ineligible ${species} was selected`);
}
const current = fixture({ species: 'listener', tier: 2, mode: 'pvp' });
assert.equal(findHideHunt(current, { id: 'owner', species: 'rat' }, hide[1]).species, 'listener',
  'An untrusted owner argument replaced the real world actor');
assert.equal(findHideHunt(current, 'owner', hide[1]).mode, 'pvp');
assert.equal(findHideHunt(current, 'owner', hide[1]).modeBasis, 'agent-route');
assert.equal(findHideHunt(current, 'owner', hide[0]).species, 'gari', 'Listener fabricated a nonexistent native T1 route');
assert.equal(findHideHunt(current, 'owner', hide[0]).modeBasis, 'tier-profile-assumption');
assert.equal(findHideHunt(fixture({ mode: 'invalid' }), 'owner', hide[0]), null);
console.log('Hide hunt selection OK: pure maintained/authored targets, native hostile species/tier, no harmless/human/unknown routes, current-route preference and explicit lower-tier mode assumption. No combat or resource output is simulated by this helper.');
