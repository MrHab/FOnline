#!/usr/bin/env node
'use strict';

// New rule only: canonical family refining can use the preceding station tier.
// No server, saved world, network or Unity process is started by this check.
const assert = require('node:assert/strict');
const path = require('node:path');
const tiers = require('../src/server/kromka-tiers');
const items = require('../src/server/kromka-items');
const plots = require('../src/server/crafting-plots');
const ROOT = path.resolve(__dirname, '..');

function run() {
  const catalog = tiers.readTieredCatalogs(path.join(ROOT, 'data'));
  const { config, itemCatalog, recipeCatalog } = catalog;
  const byId = new Map(recipeCatalog.recipes.map(row => [row.id, row]));
  const before = structuredClone(recipeCatalog);
  const refiners = new Set();
  for (const family of config.families) for (let tier = 1; tier <= 5; tier++) {
    const recipe = byId.get(`${family.refined.ids[tier - 1]}refine`);
    assert(recipe, family.id + ' T' + tier);
    refiners.add(recipe.id);
    const required = tiers.requiredStationTier(config, recipe);
    assert.equal(required, Math.max(1, tier - 1));
    assert(required <= tier);
    if (tier >= 2) {
      assert.equal(recipe.inputs[family.raw.ids[tier - 1]], config.refining.rawPerTier[tier - 1]);
      assert.equal(recipe.inputs[family.refined.ids[tier - 2]], config.refining.previousRefined);
      assert.equal(tiers.professionAllowsTier(config, 0, tier), false,
        'A previous-tier station cannot replace the original refining profession threshold');
      const skillXp = tiers.professionXpForLevel(config, tiers.tierRow(config, tier).level);
      assert(tiers.professionAllowsTier(config, skillXp, tier));
    }
    assert.equal(recipe.output.qty, 1);
    assert.equal(recipe.silverFee, config.refining.silverFee[tier - 1]);
    assert.equal(recipe.workSeconds, config.refining.workSeconds[tier - 1]);
  }
  assert.equal(refiners.size, 25);
  let unchangedRecipes = 0;
  for (const recipe of recipeCatalog.recipes) if (!refiners.has(recipe.id)) {
    assert.equal(tiers.requiredStationTier(config, recipe), Math.max(1, recipe.tier || 1), recipe.id);
    unchangedRecipes++;
  }
  assert(unchangedRecipes > 400, 'Screen all actual non-refining equipment/component/cooking recipes');

  const high = byId.get('metalBarT5refine');
  const mutations = [
    { id: 'lookalikerefine' }, { station: 'weapon_bench' }, { profession: 'craftTools' },
    { recipeGroup: 'lookalikerefine' }, { output: { ...high.output, qty: 2 } },
    { inputs: { ...high.inputs, ore: 1 } }, { inputs: { oreT5: high.inputs.oreT5 } },
    { inputs: { ...high.inputs, oreT5: high.inputs.oreT5 + 1 } },
    { silverFee: high.silverFee - 1 }, { workSeconds: high.workSeconds - 1 }
  ];
  for (const mutation of mutations)
    assert.equal(tiers.requiredStationTier(config, { ...high, ...mutation, requiredStationTier: 1 }), 5,
      'Only the complete native family operation receives a lower station requirement');
  const tool = recipeCatalog.recipes.find(row => row.tier === 5 && row.profession === 'craftTools');
  assert(tool, 'Actual high-tier tool recipe');
  assert.equal(tiers.requiredStationTier(config, { ...tool, requiredStationTier: 1 }), 5);
  assert.equal(tiers.requiredStationTier(config, undefined), 1);
  assert.deepEqual(recipeCatalog, before, 'Pure access query cannot change recipe costs/output/metadata');

  const normalized = items.normalizeFieldRecipeCatalog({ recipes: [{ ...tool, requiredStationTier: 1 }] }, itemCatalog);
  assert.equal(Object.hasOwn(normalized.recipes[0], 'requiredStationTier'), false,
    'Untrusted authored/client requirement metadata is not a normalized authority');
  const dto = items.publicFieldRecipeCatalog(recipeCatalog, {
    requiredStationTierOf: recipe => tiers.requiredStationTier(config, recipe)
  });
  assert.equal(dto.recipes.length, recipeCatalog.recipes.length);
  for (let index = 0; index < dto.recipes.length; index++) {
    const { requiredStationTier, ...originalFields } = dto.recipes[index];
    assert.equal(requiredStationTier, tiers.requiredStationTier(config, recipeCatalog.recipes[index]));
    assert.deepEqual(originalFields, recipeCatalog.recipes[index]);
  }
  assert.deepEqual(items.publicFieldRecipeCatalog(recipeCatalog).recipes, recipeCatalog.recipes,
    'Existing callers without the computed DTO adapter keep their original data');
  for (const value of [0, 6, 1.5, NaN, null, '1'])
    assert.throws(() => items.publicFieldRecipeCatalog(recipeCatalog, { requiredStationTierOf: () => value }), /computed recipe station tier/);
  assert.throws(() => items.publicFieldRecipeCatalog(recipeCatalog, { requiredStationTierOf: 1 }), /computed by the server/);

  // The exception changes access only. Native rented/foreign/unleased quotes
  // remain actual native quotes; an expired lease does not destroy the bench.
  const plotConfig = plots.normalizeCraftingPlotConfig(require('../data/kromka/economy.json').plots);
  const now = 100000, plot = { station: 'tool_bench', lessee: { characterId: 'owner', name: 'owner' },
    leaseStartsAt: now - 1, leaseEndsAt: now + 1000, feePct: .1,
    buildingTierVersion: 1, buildingTier: 4, buildingTierUpdatedAt: 0 };
  assert.equal(plots.stationEffects(plot).craftMaxTier, 4);
  assert.equal(tiers.requiredStationTier(config, high), 4);
  const own = plots.plotCraftFee(plot, plotConfig, 'owner', 100, high.silverFee, now);
  const other = plots.plotCraftFee(plot, plotConfig, 'other', 100, high.silverFee, now);
  assert.equal(own.fee, 0); assert.equal(own.payee, null);
  assert(other.fee >= high.silverFee); assert.equal(other.payee, 'owner');
  plot.leaseEndsAt = now;
  const unleased = plots.plotCraftFee(plot, plotConfig, 'owner', 100, high.silverFee, now);
  assert.equal(unleased.payee, null); assert.equal(unleased.leased, false);
  assert(unleased.fee >= high.silverFee); assert.equal(plots.stationEffects(plot).craftMaxTier, 4);

  const result = { status: 'pass', canonicalRefiners: refiners.size,
    unchangedNonRefiningRecipes: unchangedRecipes, invalidLookalikes: mutations.length,
    dtoRecipes: dto.recipes.length, nativeFeesPreserved: true, mainServerExecuted: false,
    unityCompiled: false, modelIntegrated: false };
  console.log(JSON.stringify(result)); return result;
}
if (require.main === module) run();
module.exports = { run };
