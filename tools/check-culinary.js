#!/usr/bin/env node
'use strict';

const assert = require('assert/strict');
const path = require('path');
const culinary = require('../src/server/culinary');
const tiers = require('../src/server/kromka-tiers');
const { itemCatalogIndexes, fieldRecipeCatalogIndexes } = require('../src/server/kromka-items');
const { config, itemCatalog, recipeCatalog, culinaryConfig } = tiers.readTieredCatalogs(path.join(__dirname, '../data'));
const items = itemCatalogIndexes(itemCatalog).byId;
const recipes = fieldRecipeCatalogIndexes(recipeCatalog).byId;
const trophies = itemCatalog.items.filter(row => row.culinaryRole === 'trophy');
const meals = itemCatalog.items.filter(row => row.culinaryRole === 'meal');
const expectedRanges = {
  rat: [1], lantern: [1, 2, 3, 4, 5], gari: [1, 2, 3, 4, 5], dustling: [1, 2, 3],
  listener: [2, 3, 4, 5], rykhlyak: [3, 4, 5], mourner: [3, 4, 5]
};
const expectedVariants = Object.values(expectedRanges).reduce((sum, allowed) => sum + allowed.length, 0);
assert.equal(expectedVariants, 24);
assert.equal(trophies.length, expectedVariants);
assert.equal(meals.length, expectedVariants);
assert.equal(recipeCatalog.recipes.filter(row => row.profession === 'craftCooking').length, expectedVariants);
assert.deepEqual([...new Set(meals.map(row => row.tier))].sort(), [1, 2, 3, 4, 5], 'cooking as a whole covers T1–T5');
assert.deepEqual(culinary.readCulinaryConfig(path.join(__dirname, '../data')), culinaryConfig, 'direct and full catalog loaders share enemy tiers');
assert.equal(new Set(trophies.map(row => row.name)).size, 7, 'each species has its own named trophy');
assert.equal(new Set(meals.map(row => row.name)).size, 7, 'each species has its own named dish');
assert.equal(new Set(trophies.map(row => `${row.name}:${row.tier}`)).size, expectedVariants, 'tier distinguishes owned trophies');
assert.equal(new Set(meals.map(row => `${row.name}:${row.tier}`)).size, expectedVariants, 'tier distinguishes owned meals');
assert(items.food && items.trophy, 'legacy food and trophy remain valid owned inventory');
assert.equal(items.culinaryHerbs.materialKind, 'raw');
assert.equal(items.culinaryHerbs.acquisition.includes('resource'), true);
assert.equal(tiers.professionForCraftLine(config, 'cooking').id, 'craftCooking');
const wood = config.families.find(row => row.id === 'wood');
for (const species of culinaryConfig.species) {
  assert.deepEqual(species.tiers, expectedRanges[species.id], `${species.id}: culinary tiers match its actual enemy range`);
  assert.deepEqual(species.tiers, config.enemies.species[species.id].tiers);
  assert(Object.isFrozen(species.tiers), 'authoritative tier range cannot be mutated');
  for (let tier = 1; tier <= 5; tier += 1) {
    const suffix = tier === 1 ? '' : `T${tier}`;
    const trophyId = `trophy_${species.id}${suffix}`;
    const mealId = `meal_${species.id}${suffix}`;
    const recipe = recipes[`${mealId}cook`];
    const actualTier = tiers.enemyTier(config, species.id, tier);
    const actualSuffix = actualTier === 1 ? '' : `T${actualTier}`;
    assert.deepEqual(culinary.trophyLoot(culinaryConfig, species.id, tier, 2), [{ id: `trophy_${species.id}${actualSuffix}`, qty: 2 }]);
    assert.equal(culinary.canonicalItemId(culinaryConfig, trophyId), `trophy_${species.id}${actualSuffix}`);
    assert.equal(culinary.canonicalItemId(culinaryConfig, mealId), `meal_${species.id}${actualSuffix}`);
    if (!species.tiers.includes(tier)) {
      assert.equal(items[trophyId], undefined, `${trophyId} is not an obtainable item`);
      assert.equal(items[mealId], undefined, `${mealId} is not an obtainable item`);
      assert.equal(recipe, undefined, `${mealId} has no unusable recipe`);
      assert.equal(culinary.mealDefinition(culinaryConfig, mealId), null);
      continue;
    }
    assert.equal(items[trophyId].tier, tier);
    assert.equal(items[trophyId].materialKind, 'trophy');
    assert.equal(items[mealId].materialKind, 'cooked');
    assert.equal(items[mealId].visualId, 'food');
    assert.equal(recipe.station, 'cooking_station');
    assert.equal(recipe.profession, 'craftCooking');
    assert.equal(recipe.level, [0, 10, 30, 55, 80][tier - 1]);
    assert.deepEqual(recipe.inputs, { [trophyId]: 2, culinaryHerbs: 1, [wood.raw.ids[tier - 1]]: 1 });
    assert.deepEqual(recipe.output, { id: mealId, qty: 1 });
    const cost = Object.entries(recipe.inputs).reduce((sum, [id, qty]) => sum + items[id].basePrice * qty, recipe.silverFee);
    assert(items[mealId].basePrice >= cost, `${mealId} reference price covers inputs and fee`);
    const definition = culinary.mealDefinition(culinaryConfig, mealId);
    assert.deepEqual(items[mealId].food, { heal: definition.heal, durationSeconds: definition.durationMs / 1000, effects: definition.effects });
    assert.equal(definition.heal, [10, 15, 20, 25, 30][tier - 1]);
    assert(Object.values(definition.effects).some(value => value > 0), 'every dish has a real effect besides healing');
    assert.deepEqual(culinary.trophyLoot(culinaryConfig, species.id, tier, 2), [{ id: trophyId, qty: 2 }]);
    const need = tiers.professionXpForLevel(config, recipe.level);
    assert.equal(tiers.professionAllowsTier(config, need, tier), true);
    if (need) assert.equal(tiers.professionAllowsTier(config, need - 1, tier), false);
  }
}
for (const id of ['raider', 'burned', 'fold', 'guard', 'human', 'listenerT5']) {
  assert.deepEqual(culinary.trophyLoot(culinaryConfig, id, 5), [], 'human or unknown species cannot create edible beast trophies');
}
assert.equal(culinary.mealDefinition(culinaryConfig, 'meal_ratT1'), null, 'T1 has only its canonical unsuffixed id');
assert.equal(culinary.canonicalItemId(culinaryConfig, 'meal_ratT1'), 'meal_rat', 'retired explicit T1 suffix migrates to the canonical id');
assert.equal(culinary.canonicalItemId(culinaryConfig, 'meal_ratT6'), 'meal_ratT6', 'unrecognized ids are not invented culinary aliases');
assert.equal(culinary.canonicalItemId(culinaryConfig, 'rifleT5'), 'rifleT5');
const legacyRows = [
  { id: 'trophy_rat', qty: 80 }, { id: 'trophy_ratT5', qty: 500 }, { id: 'trophy_ratT2', qty: 230 },
  { id: 'meal_listener', qty: 2 }, { id: 'meal_listenerT2', qty: 4 },
  { id: 'meal_rykhlyakT2', qty: 3 }, { id: 'meal_rykhlyakT3', qty: 5 },
  { id: 'meal_dustlingT4', qty: 7 }, { id: 'meal_dustlingT5', qty: 11 },
  { id: 'wood', qty: 220 }, { id: 'wood', qty: 3 }, { id: 'food', qty: 1 }
];
const migrated = culinary.migrateItemRows(culinaryConfig, legacyRows);
assert.deepEqual(migrated, [
  { id: 'trophy_rat', qty: 810 }, { id: 'meal_listenerT2', qty: 6 },
  { id: 'meal_rykhlyakT3', qty: 8 }, { id: 'meal_dustlingT3', qty: 18 },
  { id: 'wood', qty: 223 }, { id: 'food', qty: 1 }
]);
assert.equal(migrated.reduce((sum, row) => sum + row.qty, 0), legacyRows.reduce((sum, row) => sum + row.qty, 0), 'migration preserves every valid unit without a stack cap');
assert.deepEqual(culinary.migrateItemRows(culinaryConfig, migrated), migrated, 'migration is idempotent');
assert.deepEqual(culinary.migrateItemRows(culinaryConfig, [
  null, { id: '', qty: 1 }, { id: 'meal_rat', qty: Infinity }, { id: 'meal_rat', qty: NaN },
  { id: 'meal_rat', qty: -1 }, { id: 'meal_rat', qty: 0 }, { id: 'meal_rat', qty: 1.1 },
  { id: 'meal_rat', qty: Number.MAX_SAFE_INTEGER + 1 }, { id: 'meal_rat', qty: 1 }
]), [{ id: 'meal_rat', qty: 1 }], 'invalid and unsafe quantities never grow inventory');
assert.deepEqual(culinary.migrateItemRows(culinaryConfig, [{ id: 'meal_ratT5', qty: Number.MAX_SAFE_INTEGER }]), [{ id: 'meal_rat', qty: Number.MAX_SAFE_INTEGER }]);
assert.throws(() => culinary.migrateItemRows(culinaryConfig, [
  { id: 'meal_ratT5', qty: Number.MAX_SAFE_INTEGER }, { id: 'meal_rat', qty: 1 }
]), /quantity overflow/, 'unsafe aggregate cannot silently lose quantity');
assert.equal(culinary.consumeMeal(culinaryConfig, { hp: 50 }, 'meal_ratT5', { now: 1000, maxHp: 100 }).error, 'not_meal', 'retired meals cannot bypass the new tiers');
const xp = {};
const firstTierWork = tiers.grantProfessionXp(config, xp, 'craftCooking', 1e6, { tier: 1 });
assert.equal(firstTierWork.level, 10);
assert.equal(firstTierWork.capTier, 2);
assert.equal(tiers.grantProfessionXp(config, xp, 'craftCooking', 1e6, { tier: 1 }).gained, 0);
assert(tiers.grantProfessionXp(config, xp, 'craftCooking', 30, { tier: 2 }).gained > 0);

const now = 1000000;
const player = { hp: 45 };
const ate = culinary.consumeMeal(culinaryConfig, player, 'meal_rat', { now, maxHp: 50 });
assert.equal(ate.ok, true);
assert.equal(ate.heal, 5);
assert.equal(player.hp, 50);
assert.deepEqual(ate.effects, { moveSpeedPct: 3, carryKg: 1 });
const before = JSON.stringify(player);
assert.deepEqual(culinary.consumeMeal(culinaryConfig, player, 'meal_gariT5', { now: now + 29999, maxHp: 100 }), {
  ok: false, error: 'meal_cooldown', retryAt: now + 30000
});
assert.equal(JSON.stringify(player), before, 'cooldown changes neither health nor previous meal');
assert.equal(culinary.consumeMeal(culinaryConfig, player, 'meal_gariT5', { now: now + 30000, maxHp: 100 }).heal, 30);
assert.deepEqual(culinary.foodEffects(culinaryConfig, player, now + 30001), { physicalResist: 0.06 }, 'a meal replaces the old bonuses');
const restored = JSON.parse(JSON.stringify(player));
assert.deepEqual(culinary.foodEffects(culinaryConfig, restored, now + 60000), { physicalResist: 0.06 }, 'restart preserves only authored meal effects');
restored.foodBuff.effects = { physicalResist: 0.99, moveSpeedPct: 999 };
assert.deepEqual(culinary.foodEffects(culinaryConfig, restored, now + 60000), { physicalResist: 0.06 }, 'stored/client bonus fields never override authored bonuses');
assert.deepEqual(culinary.foodEffects(culinaryConfig, restored, restored.foodBuff.expiresAt), {}, 'effects cease at exact expiry');
assert.equal(culinary.sanitizeFoodBuff(culinaryConfig, { ...restored.foodBuff, expiresAt: restored.foodBuff.expiresAt + 1 }, now + 60000), null);
assert.equal(culinary.sanitizeFoodBuff(culinaryConfig, { ...restored.foodBuff, consumedAt: now + 1e6 }, now), null);
assert.equal(culinary.consumeMeal(culinaryConfig, { hp: 0 }, 'meal_rat', { now, maxHp: 100 }).error, 'dead');
assert.equal(culinary.consumeMeal(culinaryConfig, player, 'trophy_rat', { now, maxHp: 100 }).error, 'not_meal');
const healingBlocked = { hp: 25 };
assert.equal(culinary.consumeMeal(culinaryConfig, healingBlocked, 'meal_mournerT5', { now, maxHp: 100, healingDisabled: true }).heal, 0);
assert.equal(healingBlocked.hp, 25);
assert.deepEqual(culinary.foodEffects(culinaryConfig, healingBlocked, now + 1), { healthRegenPerSec: 0.06 });
console.log(`Culinary OK: ${expectedVariants} beast trophies and recipes/meals in their actual species tiers, retired-variant quantity migration, skill gates/progression, healing, cooldown, replacement, expiry and trusted restart buffs.`);
