'use strict';

// Only the isolated native tutorial adapter. No world simulation, server,
// account, production save, sockets or resource geometry is created here.
const assert = require('node:assert/strict');
const path = require('node:path');
const tiers = require('../src/server/kromka-tiers');
const loadout = require('../src/server/starting-loadout');
const { createWeaponModifications } = require('../src/server/weapon-modifications');
const modificationData = require('../data/generated/kromka/weapon-modifications.json');
const { createRuntime } = require('./reward-world-runtime');
const catalogs = tiers.readTieredCatalogs(path.join(__dirname, '../data'));
const runtime = createRuntime(catalogs, {}, {});
const physicalMods = createWeaponModifications(modificationData, catalogs.itemCatalog.items);
const validMod = modificationData.modifications.find(row => physicalMods.compatible(row.id, 'pistol'));
assert.ok(validMod, 'Replay fixture needs a real compatible pistol modification');
const clone = value => JSON.parse(JSON.stringify(value));
const now = 1780000000000;

for (const traits of [[], ['porterStart'], ['traderStart']]) {
  const input = { ownerId: 'first-owner', now, traits }, before = clone(input);
  const result = runtime.tutorialEndowment(input);
  assert.deepEqual(input, before, 'Adapter mutated caller input');
  const native = loadout.buildTutorialSupplies({ traits });
  assert.deepEqual(result.inventory.map(({ id, qty }) => ({ id, qty })), native.filter(row => row.id !== 'silver'));
  assert.equal(result.wallet, native.find(row => row.id === 'silver').qty);
  assert.equal(result.wallet, traits.includes('traderStart') ? 18 : 6);
  assert.deepEqual(result.issued, native);
  assert.deepEqual(result.effects.world, native.filter(row => row.id !== 'silver'));
  assert.equal(result.effects.marksIssued, result.wallet);
  assert.equal(result.fixtureState.kromkaOnboarding.evidence.suppliesTaken, 1);
  assert.equal(result.fixtureState.kromkaOnboarding.supplyGrantVersion, 1);
  assert.equal(result.fixtureState.equipment.weapon, 'fists', 'Issue silently equipped the weapon');
  const pistol = result.inventory.find(row => row.id === 'pistol');
  assert.equal(pistol.condition, 55);
  assert.equal(pistol.records.length, 1);
  assert.equal(pistol.records[0].condition, 55);
  assert.equal(pistol.records[0].loaded, 0);
  assert.deepEqual(pistol.records[0].weaponMods, {});
  assert.equal(pistol.records[0].updatedAt, now);
  assert.equal(pistol.records[0].nativeKey, 'pistol');
  assert.equal(Object.hasOwn(pistol.records[0], 'id'), false, 'Base combat key was misrepresented as unique identity');
  assert.equal(result.coverage.serverSourceHash, runtime.sourceHash);
  for (const excluded of ['carry', 'lessonProgression', 'actorInteraction', 'persistence', 'liveAccount'])
    assert.equal(result.coverage[excluded], false);
  assert.deepEqual(runtime.tutorialEndowment(input), result, 'Same isolated issue was nondeterministic');

  // A real previous grant and a subsequently worn/loaded pistol must survive
  // both a no-op replay and issuance of a different missing supply row.
  const previous = clone(result.fixtureState);
  previous.itemConditions.pistol = 23;
  Object.assign(previous.serverCombat.weapons.pistol, { condition: 23, loaded: 7, weaponMods: { [validMod.slot]: validMod.id } });
  const replayInput = { ownerId: 'first-owner', previous, now: now + 1000 }, replayBefore = clone(replayInput);
  const replay = runtime.tutorialEndowment(replayInput);
  assert.deepEqual(replayInput, replayBefore);
  assert.deepEqual(replay.fixtureState, previous, 'Replay rewrote already-issued gear or onboarding state');
  assert.deepEqual(replay.issued, []);
  assert.deepEqual(replay.effects, { marksIssued: 0, world: [] });
  assert.equal(replay.inventory.find(row => row.id === 'pistol').condition, 23);
  assert.equal(replay.inventory.find(row => row.id === 'pistol').records[0].loaded, 7);

  const partial = clone(previous);
  partial.inventory = partial.inventory.filter(row => row.id !== 'knife');
  partial.kromkaOnboarding.issuedSupplies.knife = 0;
  const otherIssue = runtime.tutorialEndowment({ previous: partial, now: now + 2000 });
  assert.deepEqual(otherIssue.issued, [{ id: 'knife', qty: 1 }]);
  assert.deepEqual(otherIssue.effects, { marksIssued: 0, world: [{ id: 'knife', qty: 1 }] });
  assert.deepEqual(otherIssue.fixtureState.serverCombat.weapons.pistol, previous.serverCombat.weapons.pistol,
    'Partial issue reset an earlier pistol');
  assert.equal(otherIssue.fixtureState.itemConditions.pistol, 23);

  // The endowment adapter intentionally models the durable skip plan, not
  // repeatable tutorial practice recovery after ammunition was consumed.
  const spent = clone(previous);
  spent.inventory = spent.inventory.filter(row => row.id !== 'ammo9');
  spent.kromkaOnboarding.practiceSpent.ammo9 = 24;
  spent.serverCombat.weapons.pistol.loaded = 0;
  assert.deepEqual(runtime.tutorialEndowment({ previous: spent, now: now + 3000 }).issued, []);
  assert.throws(() => runtime.tutorialEndowment({ ownerId: 'other-owner', previous }), /cannot change owner/);
}

// Existing native instance keys are retained, never rebased or reissued by
// the fixture. A fresh base-key record requires the model's own ID allocator.
const previous = runtime.tutorialEndowment({ ownerId: 'runtime-owner', now }).fixtureState;
const nativeId = 'ui_pistol_alpha_beta';
previous.serverCombat.weapons[nativeId] = { ...previous.serverCombat.weapons.pistol, loaded: 3 };
delete previous.serverCombat.weapons.pistol;
previous.equipment.weapon = 'pistol'; previous.equipmentRuntime = { weapon: nativeId };
const identity = runtime.tutorialEndowment({ previous, now: now + 1 }).inventory.find(row => row.id === 'pistol').records[0];
assert.equal(identity.id, nativeId); assert.equal(identity.nativeKey, nativeId); assert.equal(identity.loaded, 3);
assert.deepEqual(runtime.tutorialEndowment(), runtime.tutorialEndowment(), 'Default fixture must be deterministic');
for (const bad of [0, -1, NaN, Infinity, 1.5])
  assert.throws(() => runtime.tutorialEndowment({ now: bad }), /positive safe integer/);
console.log('World tutorial endowment OK: full native grant/condition/combat/inventory + native plan/build, exact starter quantities and trait cash, pistol55/loaded0, no fake unique IDs, deterministic isolated fixtures, replay/partial issue preserve worn loaded gear and no repeated cash/items.');
