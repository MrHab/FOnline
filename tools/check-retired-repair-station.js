'use strict';

const assert = require('node:assert/strict');
const path = require('node:path');
const retirement = require('../src/server/retired-repair-station');
const personal = require('../src/server/personal-bases');
const construction = require('../src/server/base-construction');
const jobs = require('../src/server/base-jobs');
const plots = require('../src/server/crafting-plots');
const buildingTiers = require('../src/server/building-tiers');
const { readTieredCatalogs } = require('../src/server/kromka-tiers');
const catalog = require('../data/kromka/base-building.json');
const economy = require('../data/kromka/economy.json');
const recipes = require('../data/economy-recipes.json').recipes;
const oldRecipeIds = ['repairKit', 'leather', 'metalArmor', 'ballisticVest', 'combatArmor', 'heavyArmor', 'helmet',
  'tacticalHelmet', 'assaultHelmet', 'reinforcedBoots', 'motorcycle', 'moped', 'pickup', 'armyTruck'];

assert(!catalog.objects.some(row => row.id === 'repair_bench'));
assert(!Object.hasOwn(economy.plots.stationCosts, 'repair_bench'));
assert(!Object.hasOwn(buildingTiers.DEFAULT_POLICY.types.city, 'repair_bench'));
assert(!Object.hasOwn(buildingTiers.DEFAULT_POLICY.types.personal, 'repair_bench'));
for (const id of oldRecipeIds) assert.equal(recipes[id].station, 'tool_bench', `${id} must remain craftable at the tool workshop`);
const generated = readTieredCatalogs(path.resolve(__dirname, '../data'));
const field = generated.fieldRecipes || generated.recipeCatalog;
assert(field, 'The authoritative expanded field recipe catalog must exist.');
for (const row of field.recipes) assert.notEqual(row.station, 'repair_bench', `${row.id}: retired requirement reintroduced by tier expansion`);
assert(field.recipes.some(row => row.output?.id === 'weaponParts'), 'Weapon parts must retain their normal recipe.');
assert.equal(catalog.jobs.find(row => row.id === 'parts').stationTypeId, 'tool_bench');

const owner = { characterId: 'builder', name: 'Builder' };
const accepted = { id: 'accepted-parts', typeId: 'parts', stationObjectId: 'paid-bench', stationTier: 5,
  startedAt: 10, completesAt: 10000, claimed: false };
const source = {
  personalBases: { account: { objects: [{ id: 'paid-bench', typeId: 'repair_bench', x: 7, z: -3, rotation: 90,
    builtAt: 9, buildingTierVersion: 1, buildingTier: 5, paidMaterials: { metalBar: 5, electronics: 3 },
    upgradeMaterials: { metalBarT5: 15, electronics: 12 }, upgradeFees: 100 }], jobs: [accepted],
    inventory: { weaponParts: 8 }, residentStates: { platon_bolt: { recruited: true } } } },
  craftingPlots: { plots: { plot: { id: 'plot', locationId: 'sluiceCity', objectId: 'preserved-id', station: 'repair_bench',
    lessee: owner, stationOwner: owner, stationCost: { metalBar: 5, electronics: 3 },
    stationRefund: { version: 1, amount: 400, generation: 'original:1', prices: { metalBar: 100, electronics: 100 }, source: 'builtAuthored' },
    buildingTierVersion: 1, buildingTier: 5, upgradeMaterials: { metalBarT5: 50 }, feePct: .12, earned: 420,
    leaseStartsAt: 1, leaseEndsAt: 90000, bid: { characterId: 'bidder', amount: 900 }, auctionEndsAt: 60000 } },
    payouts: { previous: 123 }, metrics: { issued: 11, transferred: 22, burned: 33 } },
  characters: { account: { character: { state: { inventory: { silver: 777 }, characterProfile: { factionId: 'uprava' } } } } }
};
const untouched = structuredClone(source);
const result = retirement.stageMigration({ saves: source });
assert(result.changed);
assert.deepEqual(source, untouched, 'Staging must not mutate live saves before durable commit.');
assert.deepEqual(result.converted, { personal: 1, plots: 1 });
const expected = structuredClone(source);
expected.personalBases.account.objects[0].typeId = 'tool_bench';
expected.craftingPlots.plots.plot.station = 'tool_bench';
assert.deepEqual(result.saves, expected, 'Every paid/owned/timed field must survive exactly.');
assert.equal(retirement.stageMigration({ saves: result.saves }).changed, false, 'Restart must not reapply or mint a refund.');

const base = personal.sanitizePersonalBase(result.saves.personalBases.account, 'account', catalog, 100);
assert.equal(base.objects[0].id, 'paid-bench');
assert.equal(base.objects[0].typeId, 'tool_bench');
assert.deepEqual(base.jobs[0], accepted);
assert(!jobs.claimBaseJob(base, accepted.id, catalog, 9999).ok);
assert.deepEqual(jobs.claimBaseJob(base, accepted.id, catalog, 10000).output, { weaponParts: 2 });
assert(!jobs.claimBaseJob(base, accepted.id, catalog, 10000).ok);
const fresh = jobs.startBaseJob(base, 'parts', catalog, () => 999, 20000);
assert(fresh.ok, 'Replacement must retain new weaponParts production.');
assert.equal(fresh.record.stationObjectId, 'paid-bench');
assert.equal(fresh.record.stationTier, 5);
assert(!construction.validatePlacement(base, { typeId: 'repair_bench', x: 0, z: 0 }, catalog).ok,
  'Clients cannot build the retired station.');

const bare = personal.sanitizePersonalBase({ objects: [{ id: 'old', typeId: 'repair_bench' }] }, 'account', catalog, 1);
assert.equal(bare.objects[0].typeId, 'tool_bench');
assert.deepEqual(bare.objects[0].paidMaterials, { metalBar: 5, electronics: 3 }, 'Absent historical basis must not acquire the new tool workshop cost.');
const plotConfig = plots.normalizeCraftingPlotConfig(economy.plots);
const plot = plots.normalizeCraftingPlotState(source.craftingPlots, plotConfig, () => 1).plots.plot;
assert.equal(plot.station, 'tool_bench');
assert.deepEqual(plot.stationRefund, source.craftingPlots.plots.plot.stationRefund, 'Frozen refund must not be repriced.');
assert.deepEqual(plot.stationCost, source.craftingPlots.plots.plot.stationCost);
assert.deepEqual(plot.stationOwner, owner);
assert.equal(plot.buildingTier, 5);
assert.equal(plot.leaseEndsAt, 90000);
console.log('PASS retired repair workshop: recipes/refining/weaponParts remain available; paid bases/plots, T5 upgrades, leases, frozen refunds and accepted jobs preserved; restart idempotent and old construction refused.');
