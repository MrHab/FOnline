'use strict';
const assert = require('node:assert/strict');
const fs = require('node:fs');
const { artifactIndexes, prepareArtifactCatalog } = require('../src/server/artifact-instances');
const { calculateArtifactEffects } = require('../src/server/artifact-effects');
const mutable = JSON.parse(fs.readFileSync(require('node:path').join(__dirname, '../data/artifacts.json')));
const prepared = prepareArtifactCatalog(structuredClone(mutable));
assert.strictEqual(artifactIndexes(prepared), artifactIndexes(prepared));
assert.throws(() => { prepared.types[0].id = 'changed'; }, TypeError);
const dynamic = { types: [{ id: 'a', itemId: 'ia' }] };
artifactIndexes(dynamic); dynamic.types.push({ id: 'b', itemId: 'ib' });
assert(artifactIndexes(dynamic).byId.b, 'Mutable tools must not use stale catalogue indexes');
const emptyPlayer = { equipment: {}, inventory: [], artifactRecords: [], artifactSlots: [] };
const emptyEffects = calculateArtifactEffects(emptyPlayer, prepared);
assert.equal(emptyEffects.speedPct, 0); assert.equal(emptyEffects.carryKg, 0);
assert.deepEqual(emptyEffects.resistances, {});
const pristine = structuredClone(emptyEffects);
emptyEffects.speedPct = 10; emptyEffects.resistances.toxic = 1; emptyEffects.flags.test = true;
emptyEffects.caps.speedPct = 10; emptyEffects.artifactTypeIds.push('phantom');
assert.deepEqual(calculateArtifactEffects(emptyPlayer, prepared), pristine, 'Empty loadouts must return independent mutable effects');
for (const key of ['artifactRecordIds', 'artifactTiers']) emptyEffects[key].push('phantom');
assert.deepEqual(calculateArtifactEffects(emptyPlayer, prepared), pristine);
const changingRules = { rules: { maxSpeedBonusPct: 0.18, maxCarryBonusKg: 30 } };
calculateArtifactEffects(emptyPlayer, changingRules);
changingRules.rules.maxSpeedBonusPct = 0.32;
changingRules.rules.maxCarryBonusKg = -5;
assert.equal(calculateArtifactEffects(emptyPlayer, changingRules).caps.speedPct, 0.32);
assert.equal(calculateArtifactEffects(emptyPlayer, changingRules).carryKg, -5);
Object.freeze(changingRules); // A frozen outer wrapper does not freeze its rules.
calculateArtifactEffects(emptyPlayer, changingRules);
changingRules.rules.maxCarryBonusKg = -7;
assert.equal(calculateArtifactEffects(emptyPlayer, changingRules).carryKg, -7);
const unusualRules = { rules: { maxSpeedBonusPct: -0.2, maxCarryBonusKg: -8,
  maxRegenHpPerSecond: -1, secondarySimilarEffectMultiplier: 2 } };
const frozenUnusual = prepareArtifactCatalog(structuredClone(unusualRules));
assert.deepEqual(calculateArtifactEffects(emptyPlayer, frozenUnusual), calculateArtifactEffects(emptyPlayer, unusualRules));
assert.deepEqual(calculateArtifactEffects(emptyPlayer, frozenUnusual), calculateArtifactEffects(emptyPlayer, unusualRules));
for (const type of mutable.types) for (let tier = 1; tier <= 5; tier++) {
  const record = { id: 'r', typeId: type.id, itemId: type.itemId, tier, seed: `seed-${tier}`,
    stabilized: true, revealed: true, hot: false, recordVersion: 2 };
  const player = { equipment: { artifactBelt: mutable.belts.at(-1).itemId }, artifactRecords: [record],
    artifactSlots: ['r'], inventory: [{ id: type.itemId, qty: 1 }] };
  const check = () => assert.deepEqual(calculateArtifactEffects(player, prepared), calculateArtifactEffects(player, mutable));
  check(); player.artifactSlots = []; check(); player.artifactSlots = ['r'];
  record.hot = true; check(); record.hot = false; record.stabilized = false; check();
  record.stabilized = true; record.seed += '-changed'; check(); player.inventory = []; check();
  player.inventory = [{ id: type.itemId, qty: 1 }]; player.equipment.artifactBelt = ''; check();
}
console.log('Artifact catalogue cache OK: immutable lookup reuse; mutable tools and all 65 tier/kind effects remain exact after loadout changes.');
