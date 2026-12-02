#!/usr/bin/env node
'use strict';

const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const native = require('../src/server/kromka-tiers');
const { createProgressionAdapter } = require('./reward-world-progression');
const ROOT = path.resolve(__dirname, '..');
const catalogs = native.readTieredCatalogs(path.join(ROOT, 'data'));
const config = catalogs.config, items = catalogs.itemCatalog.items, recipes = catalogs.recipeCatalog.recipes;
const itemById = new Map(items.map(row => [row.id, row]));
const recipeIdFor = itemId => recipes.find(row => row.output.id === itemId).id;
const source = fs.readFileSync(path.join(ROOT, 'server.js'), 'utf8');
function fn(name) {
  const start = source.indexOf(`function ${name}(`), end = source.indexOf('\n}', start);
  if (start < 0 || end <= start) throw new Error(`Missing native XP function ${name}`);
  return source.slice(start, end + 2);
}
const context = vm.createContext({ Math, Number, Object, kromkaTiers: native, KROMKA_TIER_CONFIG: config,
  KROMKA_ITEM_INDEXES: { byId: Object.fromEntries(itemById) },
  serverPremiumMultiplier: p => p.premiumXp, enforceServerProgressionBudget: () => {},
  serverUpdateFreeProgressionPoints: () => {}, serverApplyDerivedVitals: () => {} });
vm.runInContext(['serverHarvestXp', 'serverGrantXp', 'serverPlayerProfessionXp', 'serverGrantProfessionXp',
  'serverCraftTierMaterialUnits'].map(fn).join('\n'), context);
const harvestStart = source.indexOf('    const workUnits = Math.max(1, Math.round(qty / premiumGather));');
const harvestEnd = source.indexOf('    const activityUpdate =', harvestStart);
if (harvestStart < 0 || harvestEnd <= harvestStart) throw new Error('Missing native harvest XP behavior');
vm.runInContext(`function nativeGather(input) {
  const p = { professionXp: {...input.professionXp}, premiumXp: input.premiumXp, level:1, xp:0, xpNeeded:100 };
  const qty=input.actualQty,premiumGather=input.premiumGather,resourceTier=input.tier,gatherSkill=input.skill;
  ${source.slice(harvestStart, harvestEnd)}
  return {nextProfessionXp:p.professionXp,professionAward:profession,workUnits,characterXpAward:xp};
}`, context);
const adapter = createProgressionAdapter({ tierConfig: config, items, recipes, harvestXp: context.serverHarvestXp });
const plain = value => JSON.parse(JSON.stringify(value));
let gatherCases = 0;
for (const family of config.families.filter(row => row.resourceType)) for (const itemId of family.raw.ids) {
  const item = itemById.get(itemId), skill = native.professionForFamily(config, 'gather', family.id);
  for (const actualQty of [1, 2, 3, 5, 9]) for (const premiumGather of [1, 1.5]) for (const premiumXp of [1, 1.5]) {
    const input = { professionXp: { unrelatedSavedSkill: 7 }, itemId, actualQty, premiumGather, premiumXp };
    const before = structuredClone(input), result = adapter.gather(input);
    const expected = plain(context.nativeGather({ ...input, tier: item.tier, skill }));
    assert.deepEqual(result.nextProfessionXp, expected.nextProfessionXp);
    assert.deepEqual(result.professionAward, expected.professionAward);
    assert.equal(result.workUnits, expected.workUnits); assert.equal(result.characterXpAward, expected.characterXpAward);
    assert.deepEqual(input, before, 'Preparing completed-work XP mutated an owner');
    assert.deepEqual(adapter.gather(input), result, 'A retry with the same frozen action inputs changed its XP packet');
    gatherCases++;
  }
}
let craftCases = 0;
for (const recipe of recipes) {
  const requirementsByBatch = [recipe.inputs, { ...recipe.inputs, silver: recipe.silverFee || 0 }];
  const input = { professionXp: {}, recipeId: recipe.id, requirementsByBatch };
  const before = structuredClone(input), result = adapter.craft(input), expected = {}, tier = recipe.tier || 1;
  let units = 0, gained = 0;
  for (const requirements of requirementsByBatch) {
    const work = context.serverCraftTierMaterialUnits(requirements); units += work;
    if (recipe.profession) gained += context.serverGrantProfessionXp({ professionXp: expected }, recipe.profession,
      native.professionXpForWork(config, tier, work), tier).gained;
  }
  assert.deepEqual(result.nextProfessionXp, expected, `${recipe.id}: native XP mismatch`);
  assert.equal(result.workUnits, units); assert.equal(result.professionAward?.gained || 0, gained);
  assert.equal(result.characterXpAward, 0, 'Crafting invented general character XP');
  assert.deepEqual(input, before); craftCases++;
}

// Native per-profession cap, skill isolation and exact pre-return work basis.
{
  let xp = {};
  for (let i = 0; i < 63; i++) xp = adapter.craft({ professionXp: xp, recipeId: 'metalBarrefine',
    requirementsByBatch: [{ ore: 2, silver: 1 }] }).nextProfessionXp;
  assert.equal(xp.refineMetal, 2500); assert.equal(native.professionLevel(config, xp.refineMetal), 10);
  assert.equal(adapter.craft({ professionXp: xp, recipeId: 'metalBarrefine',
    requirementsByBatch: [{ ore: 2 }] }).professionAward.gained, 0);
  assert.equal(adapter.access({ professionXp: xp, recipeId: 'metalBarT2refine', stationCraftMaxTier: 2 }).allowed, true);
  assert.equal(adapter.access({ professionXp: xp, recipeId: recipeIdFor('pistolT2'), stationCraftMaxTier: 5 }).professionAllowed, false);
  const preReturn = adapter.craft({ recipeId: 'metalBarrefine', requirementsByBatch: [{ ore: 2 }] });
  assert.equal(preReturn.professionAward.gained, 40, 'Actual plot returns must not subtract performed native work');
  const full = { craftFirearms: native.professionXpForLevel(config, 80) };
  assert.equal(adapter.access({ professionXp: full, recipeId: recipeIdFor('pistolT5'), stationCraftMaxTier: 5 }).allowed, true);
  assert.equal(adapter.access({ professionXp: full, recipeId: recipeIdFor('pistolT5'), stationCraftMaxTier: 1 }).stationAllowed, false);
  assert.deepEqual(adapter.access({ professionXp: full, recipeId: recipeIdFor('pistolT5') }).reasons, ['station-access-unproved']);
  assert.deepEqual(full, { craftFirearms: 160000 }, 'XP query upgraded a station or changed the actor');
}
assert.equal(adapter.access({ itemId: 'oreT2' }).professionAllowed, true);
assert.equal(adapter.access({ itemId: 'oreT3' }).professionAllowed, false);
assert.equal(adapter.access({ itemId: 'oreT3', professionXp: { gatherMetal: 2500 } }).professionAllowed, true);
assert.equal(adapter.access({ itemId: 'hideT3', professionXp: { gatherMetal: 2500 } }).professionAllowed, false);
for (let tier = 1; tier <= 5; tier++) {
  const recipe = recipes.find(row => row.profession === 'refineMetal' && row.tier === tier);
  const cap = native.professionXpCapForTier(config, tier), xp = { refineMetal: cap - 10, gatherMetal: 123 };
  const packet = adapter.craft({ professionXp: xp, recipeId: recipe.id,
    requirementsByBatch: [recipe.inputs, recipe.inputs] });
  assert.equal(packet.nextProfessionXp.refineMetal, cap);
  assert.equal(packet.professionAward.gained, 10); assert.equal(packet.nextProfessionXp.gatherMetal, 123);
  assert.equal(xp.refineMetal, cap - 10);
}
{
  const custom = createProgressionAdapter({ tierConfig: config, items,
    recipes: [{ id: 'untagged-batch-fixture', profession: 'craftFirearms', tier: 1,
      inputs: { weaponParts: 1 }, output: { id: 'pistol', qty: 1 } }], harvestXp: context.serverHarvestXp });
  const requirements = { weaponParts: 1 };
  assert.equal(context.serverCraftTierMaterialUnits(requirements), 1);
  const packet = custom.craft({ recipeId: 'untagged-batch-fixture',
    requirementsByBatch: [requirements, requirements, requirements] });
  assert.equal(packet.workUnits, 3, 'Native minimum-one work applies per actual batch, not once to the aggregate');
  assert.equal(packet.professionAward.gained, 60);
}
assert.equal(adapter.craft({ recipeId: 'medkitcraft', requirementsByBatch: [recipes.find(row => row.id === 'medkitcraft').inputs] }).professionAward, null);
assert.deepEqual(adapter.summary({}), native.publicProfessions(config, {}));
const noApply = { professionXp: {}, wallet: 6, inventory: { ore: 2 }, stationTier: 1, tier: 1 };
const noApplyBefore = structuredClone(noApply);
adapter.craft({ ...noApply, recipeId: 'metalBarrefine', requirementsByBatch: [{ ore: 2 }] });
assert.deepEqual(noApply, noApplyBefore, 'A preview/pending caller received XP, money, items or access before committing work');
for (const actualQty of [0, -.1, 1.2, Infinity, NaN])
  assert.throws(() => adapter.gather({ itemId: 'ore', actualQty }), /progression/);
for (const premiumGather of [0, .5, Infinity, NaN])
  assert.throws(() => adapter.gather({ itemId: 'ore', actualQty: 1, premiumGather }), /progression/);
assert.throws(() => adapter.gather({ itemId: 'culinaryHerbs', actualQty: 1 }), /main gather/);
assert.throws(() => adapter.craft({ recipeId: 'metalBarrefine', requirementsByBatch: [{ ore: 3 }] }), /Unproved/);
assert.throws(() => adapter.craft({ recipeId: 'metalBarrefine', requirementsByBatch: [] }), /completed batch/);
assert.throws(() => adapter.access({ itemId: 'ore', recipeId: 'metalBarrefine' }), /Choose one/);
assert.throws(() => adapter.access({ recipeId: 'metalBarrefine', stationCraftMaxTier: 6 }), /station tier/);
console.log(JSON.stringify({ ok: true, check: 'reward-world-progression', gatherCases, craftCases,
  professionRecipes: recipes.filter(row => row.profession).length, nativeTier1RefinesToTier2: 63,
  scope: 'pure native XP/cap proposals and profession/declared-station access; no model integration, owner mutation or new event ledger' }));
