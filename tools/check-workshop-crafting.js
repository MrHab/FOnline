'use strict';
const assert = require('node:assert/strict');
const { cityStationObjects } = require('../src/server/city-builder');
const { resolveWorkshopCrafting } = require('../src/server/workshop-crafting');
const kit = require('../data/zones/kit.json').prefabs;
const catalogs = require('../src/server/kromka-tiers').readTieredCatalogs(require('node:path').resolve(__dirname, '../data'));
const recipes = catalogs.recipeCatalog.recipes;
const types = ['weapon_bench', 'ammo_bench', 'tool_bench', 'energy_bench', 'chem_station', 'cooking_station'];
const plan = { cityId: 'testCity', plots: types.map((_, i) => ({ id: `plot_${i}`, tx: 20 + i, tz: 20, district: 'workshop' })) };
const built = types.map((station, i) => ({ plotId: `plot_${i}`, station, buildingTier: 5, municipal: i === 0 }));
const objects = cityStationObjects(plan, built, kit);
assert.equal(objects.length, 12);
for (let i = 0; i < types.length; i++) {
  const building = objects.find(o => o.id === `station_plot_${i}`);
  const master = objects.find(o => o.id === `master_plot_${i}`);
  assert.equal(building.interactive.kind, 'workshopDecoration');
  assert.equal(building.interactive.craftingStations, undefined);
  assert(!building.tags.includes('crafting-station') && !building.tags.includes(types[i]));
  assert.equal(building.interactive.craftingNpcId, master.id);
  assert.deepEqual(master.entity.craftingStations, [types[i]]);
  const actor = { id: `live_${i}`, hp: 100, dead: false, service: 'stationMaster',
    stationObjectId: building.id, authoredLocationObjectId: master.id, x: master.position.x, z: master.position.z };
  const actors = new Map([[actor.id, actor]]);
  const resolve = overrides => resolveWorkshopCrafting({ building, objects, actors, npcId: actor.id, station: types[i], ...overrides });
  assert.deepEqual(resolve().point, { x: actor.x, z: actor.z });
  const ownRecipes = recipes.filter(r => r.station === types[i]);
  assert(ownRecipes.length > 0);
  for (const recipe of ownRecipes) assert(resolve({ station: recipe.station }).ok, recipe.id);
  assert.equal(resolve({ npcId: '' }).error, 'crafting_npc_required');
  assert.equal(resolve({ npcId: 'other_master' }).error, 'crafting_npc_unavailable');
  assert.equal(resolve({ station: types[(i + 1) % types.length] }).error, 'wrong_workshop_master');
  for (const bad of [{ dead: true }, { hp: 0 }, { service: 'repair' }, { stationObjectId: 'foreign_building' }, { authoredLocationObjectId: 'foreign_author' }, { hostileToPlayer: true }, { x: NaN }]) {
    actors.set(actor.id, { ...actor, ...bad }); assert.equal(resolve().ok, false, JSON.stringify(bad));
  }
}
assert.equal(resolveWorkshopCrafting({ building: { interactive: { kind: 'craftingStation' } } }), null,
  'Existing field/tutorial/clan stations keep their own authoritative contract.');
assert.deepEqual(objects, cityStationObjects(plan, built, kit), 'City workshop output remains deterministic.');
console.log('PASS six workshop professions: recipes only on masters; decorations expose no craft action; live/dead/foreign master and recipe binding verified.');
if (process.argv.includes('--unity-fixture')) {
  const fs = require('node:fs'), path = require('node:path');
  const folder = path.resolve(__dirname, '../unity-client/Library/WorkshopCraftingProbe');
  fs.mkdirSync(folder, { recursive: true });
  fs.writeFileSync(path.join(folder, 'location.json'), JSON.stringify({ id: plan.cityId, map: { width: 160, depth: 160 }, objects }));
  fs.writeFileSync(path.join(folder, 'items.json'), JSON.stringify(catalogs.itemCatalog));
  fs.writeFileSync(path.join(folder, 'recipes.json'), JSON.stringify(catalogs.recipeCatalog));
}
