#!/usr/bin/env node
'use strict';

// Real authoritative cooking, inventory, profession and economic flow boundary.
// The harness isolates accounts and saves under a guarded temporary DATA_DIR.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const tiers = require('../src/server/kromka-tiers');
const culinary = require('../src/server/culinary');
const building = require('../src/server/building-tiers');
const h = require('./check-combat-runtime');

const ROOT = path.resolve(__dirname, '..');
const CITY = 'settlement';
const accounts = {};
const wait = ms => new Promise(resolve => setTimeout(resolve, ms));
const { config, recipeCatalog, culinaryConfig } = tiers.readTieredCatalogs(path.join(ROOT, 'data'));
const economy = JSON.parse(fs.readFileSync(path.join(ROOT, 'data', 'kromka', 'economy.json'), 'utf8'));
const recipeFor = itemId => {
  const row = recipeCatalog.recipes.find(recipe => recipe.output?.id === itemId && recipe.station === 'cooking_station');
  assert.ok(row, `No authored cooking recipe for ${itemId}`);
  return row;
};
const qty = require('./lib/authoritative-quantity');
const saved = () => JSON.parse(fs.readFileSync(path.join(h.DATA_DIR, 'saves.json'), 'utf8'));
const flow = (store, id, kind) => Number(store.blackMarket?.itemFlows?.byItem?.[id]?.[kind] || 0);
const readCity = async () => {
  const response = await h.request(`/api/locations/${CITY}`, { timeoutMs: 10000 });
  assert.equal(response.statusCode, 200, 'City definition endpoint unavailable');
  return JSON.parse(response.body).location;
};

function addRecipeInputs(inventory, recipe) {
  for (const [id, amount] of Object.entries(recipe.inputs)) inventory[id] = (inventory[id] || 0) + amount;
}

async function main() {
  try {
    await h.startServer();
    const health = await h.request('/health');
    assert.equal(health.statusCode, 200, '/health unavailable');
    const published = await h.request('/api/kromka/items');
    assert.equal(published.statusCode, 200);
    const payload = JSON.parse(published.body), retiredIds = new Set(['water', 'scrap', 'ammoParts']);
    assert(payload.catalog.items.every(item => !retiredIds.has(item.id)), 'Retired items leaked into the Unity catalog');
    assert(payload.fieldRecipes.recipes.every(recipe => !retiredIds.has(recipe.output.id)
      && Object.keys(recipe.inputs).every(id => !retiredIds.has(id))), 'Retired ingredients leaked into published recipes');
    for (const id of ['ammo9', 'ammo556', 'energyCell', 'napalm', 'shotgunShell', 'rocketAmmo'])
      assert(payload.catalog.items.some(item => item.id === id), `Actual ammunition ${id} disappeared`);
    const city = await readCity();
    assert(!city.objects.some(object => object.interactive?.craftingStations?.includes('cooking_station')),
      'An unbuilt city must not provide a free cooking station');
    const campfire = city.objects.find(object => object.id === 'homes_fire');
    assert.equal(campfire.model, 'campfireRest');
    assert.equal(campfire.interactive, undefined, 'The residential campfire is not a kitchen');
    const plot = city.cityPlan.plots.find(row => row.open && row.district === 'workshop');
    assert.ok(plot, 'City needs a free workshop plot');
    const plotId = `${CITY}__${plot.id}`;
    const kitchen = { id: `station_${plot.id}`, position: {
      x: (plot.tx - city.map.width / 4 + 0.5) * 2,
      z: (plot.tz - city.map.depth / 4 + 0.5) * 2
    } };
    const plannedMaster = require('../src/server/city-builder').cityStationObjects(
      { cityId: CITY, plots: [plot] }, [{ plotId: plot.id, station: 'cooking_station' }],
      require('../data/zones/kit.json').prefabs).find(row => row.id === `master_${plot.id}`);
    assert(plannedMaster, 'Kitchen needs an authored NPC master');
    const facing = { x: Math.sin(plannedMaster.rotation.y), z: Math.cos(plannedMaster.rotation.y) };
    const buildCost = economy.plots.stationCosts.cooking_station;
    assert.ok(buildCost, 'Kitchen construction needs an authored cost');
    for (const [role, name] of [['chef', 'Повар'], ['master', 'Кулинар'], ['far', 'Путник']]) {
      const account = accounts[role] = await h.registerAccount(`cook${role}`, Date.now().toString(36));
      account.name = name;
      await h.connectAndJoin(account);
      h.closeSocket(account);
    }
    await wait(250);
    await h.stopServer();
    const users = JSON.parse(fs.readFileSync(path.join(h.DATA_DIR, 'users.json'), 'utf8'));
    const store = saved();
    const stateFor = role => store.characters[users.users[accounts[role].login].id][accounts[role].characterId].state;
    const rat = recipeFor('meal_rat');
    const gari = recipeFor('meal_gari');
    const expertRecipes = [2, 3, 4, 5].map(tier => recipeFor(`meal_gariT${tier}`));
    for (const role of Object.keys(accounts)) {
      h.seedCharacterState(accounts[role], {
        locationId: CITY,
        spawnX: plannedMaster.position.x + (role === 'far' ? 12 : facing.x * 1.5 + facing.z * (role === 'master' ? -.8 : .8)),
        spawnZ: plannedMaster.position.z + (role === 'far' ? 0 : facing.z * 1.5 - facing.x * (role === 'master' ? -.8 : .8)),
        special: { str: 10, per: 5, end: 5, cha: 5, int: 5, agi: 5, luck: 5 }
      }, users, store);
      const state = stateFor(role);
      state.inventory = { silver: role === 'chef' ? 10000 : 1000 };
      state.equipment = { weapon: 'fists', offhand: '', armor: '', helmet: '', boots: '', backpack: '', artifactBelt: '' };
      state.itemRuntime = {};
      state.professionXp = role === 'master' ? { craftCooking: tiers.professionXpForLevel(config, 80) } : {};
      state.player.hp = state.player.maxHp - 40;
      state.player.dead = false;
      state.foodBuff = null;
      if (role === 'chef') {
        for (const [id, amount] of Object.entries(buildCost)) state.inventory[id] = amount;
        // Explicit fixture endowment for real paid station upgrades, not a
        // free T5 kitchen or a claim about acquiring these resources in play.
        for (const cost of Object.values(building.DEFAULT_POLICY.profiles.cityStation.costs))
          for (const [id, amount] of Object.entries(cost)) if (id !== 'silver')
            state.inventory[id] = (state.inventory[id] || 0) + amount;
        addRecipeInputs(state.inventory, rat);
        addRecipeInputs(state.inventory, gari);
        addRecipeInputs(state.inventory, expertRecipes[0]);
      } else if (role === 'master') {
        for (const recipe of expertRecipes) addRecipeInputs(state.inventory, recipe);
      } else addRecipeInputs(state.inventory, rat);
    }
    // Recreate a genuine pre-cutover save in this disposable server only.
    delete store.retiredMaterialsMigration;
    stateFor('far').factionStorages = { uprava: { trophy_ratT5: 8, meal_ratT2: 2, trophy_listener: 3,
      water: 3, scrap: 5, ammoParts: 4 } };
    stateFor('far').foodBuff = { itemId: 'meal_ratT5', consumedAt: Date.now(), expiresAt: Date.now() + 600000 };
    fs.writeFileSync(path.join(h.DATA_DIR, 'saves.json'), JSON.stringify(store));
    await h.startServer();
    for (const account of Object.values(accounts)) await h.connectAndJoin(account);
    const migratedState = saved().characters[users.users[accounts.far.login].id][accounts.far.characterId].state;
    assert.equal(migratedState.factionStorages.uprava.trophy_rat, 8, 'Startup lost retired rat meat');
    assert.equal(migratedState.factionStorages.uprava.meal_rat, 2, 'Startup lost retired rat food');
    assert.equal(migratedState.factionStorages.uprava.trophy_listenerT2, 3, 'Startup lost retired listener trophy');
    assert.equal(migratedState.factionStorages.uprava.trophy_ratT5, undefined);
    assert.equal(migratedState.foodBuff, null, 'Startup kept a forbidden T5 rat buff');
    assert.equal(migratedState.factionStorages.uprava.culinaryHerbs, 6, 'Water must become two herbs per unit');
    assert.equal(migratedState.factionStorages.uprava.ore, 5, 'Scrap must become ore without cash compensation');
    assert.equal(migratedState.factionStorages.uprava.water, undefined);
    assert.equal(migratedState.factionStorages.uprava.scrap, undefined);
    assert.equal(migratedState.factionStorages.uprava.wood, 4, 'Retired ammunition parts must preserve their value as wood');
    assert.equal(migratedState.factionStorages.uprava.ammoParts, undefined);
    assert.equal(saved().retiredMaterialsMigration.version, 2, 'Joint startup cutover must persist its receipt');
    let masterActorId = '';
    const refreshMaster = async () => {
      h.closeSocket(accounts.far); await h.connectAndJoin(accounts.far);
      const actor = (accounts.far.join.worldState?.enemies || []).find(row => row.stationObjectId === kitchen.id && row.service === 'stationMaster');
      assert(actor && actor.hp > 0 && !actor.dead && actor.hostileToPlayer === false, 'Kitchen has no living friendly master');
      assert(Math.hypot(actor.x - plannedMaster.position.x, actor.z - plannedMaster.position.z) < 1,
        'Kitchen master did not spawn at the authored work place');
      masterActorId = actor.id;
      return actor;
    };
    const craft = (role, recipe, requestId, extra = {}) => h.socketAck(accounts[role].socket, 'craftingStationUsed', {
      requestId, recipeId: recipe.id, station: recipe.station, stationObjectId: kitchen.id,
      locationId: CITY, craftingNpcId: masterActorId, fee: 100, useFocus: false, ...extra
    });
    const plotAction = (role, data) => h.socketAck(accounts[role].socket, 'craftingPlotAction', data);
    const plotOf = state => state.plots.find(row => row.plotId === plotId);
    const emptyCraft = await craft('chef', rat, 'culinary_unbuilt');
    assert.equal(emptyCraft.ok, false, 'Cooking on an unbuilt plot was accepted');
    assert.equal(emptyCraft.error, 'missing_station');
    const freeCampfire = await craft('chef', rat, 'culinary_free_campfire', { stationObjectId: 'homes_fire' });
    assert.equal(freeCampfire.ok, false, 'An ordinary residential campfire was accepted as a kitchen');
    assert.equal(freeCampfire.error, 'missing_station');
    const freePlot = plotOf(await plotAction('chef', { action: 'state' }));
    assert.equal(freePlot.station, '');
    const bid = await plotAction('chef', { action: 'bid', plotId, amount: 100, requestId: 'culinary_plot_bid' });
    assert.ok(bid.ok, bid.error);
    assert.equal(plotOf(bid).auction.leading, true, 'The kitchen owner must win the normal plot auction');
    Object.values(accounts).forEach(h.closeSocket);
    await wait(250);
    await h.stopServer();
    const auction = saved();
    assert.equal(auction.craftingPlots.plots[plotId].bid.amount, 100);
    // Advance only the temporary fixture's auction clock, as if a day elapsed.
    auction.craftingPlots.plots[plotId].auctionEndsAt = Date.now() - 1000;
    fs.writeFileSync(path.join(h.DATA_DIR, 'saves.json'), JSON.stringify(auction));
    await h.startServer();
    for (const account of Object.values(accounts)) await h.connectAndJoin(account);
    const lease = await plotAction('chef', { action: 'state' });
    assert.equal(plotOf(lease).mine, true);
    const refusedBuild = await plotAction('master', { action: 'build', plotId, station: 'cooking_station', requestId: 'culinary_guest_build' });
    assert.equal(refusedBuild.ok, false, 'A guest built on another player\'s plot');
    const beforeBuildFlow = saved();
    const buildingRequest = { action: 'build', plotId, station: 'cooking_station', requestId: 'culinary_build' };
    const built = await plotAction('chef', buildingRequest);
    assert.ok(built.ok, built.error);
    assert.equal(plotOf(built).station, 'cooking_station');
    for (const [id, amount] of Object.entries(buildCost)) {
      assert.equal(qty(built.self, id), qty(lease.self, id) - amount, `Kitchen building cost ${id} was not charged`);
    }
    const builtReplay = await plotAction('chef', buildingRequest);
    assert.ok(builtReplay.ok, builtReplay.error);
    for (const id of Object.keys(buildCost)) assert.equal(qty(builtReplay.self, id), qty(built.self, id), 'Building replay charged materials twice');
    const afterBuildFlow = saved();
    for (const [id, amount] of Object.entries(buildCost)) {
      assert.equal(flow(afterBuildFlow, id, 'consumed') - flow(beforeBuildFlow, id, 'consumed'), amount,
        `Construction did not account for actual consumed material ${id}`);
    }
    const builtCity = await readCity();
    const station = builtCity.objects.find(row => row.id === kitchen.id);
    assert.equal(station.prefab, 'plot_workshop_kitchen', 'Cooking needs a real kitchen building');
    assert.equal(station.model, 'craftStationKitchen');
    assert.deepEqual(station.scale, { x: 1, y: 1, z: 1 }, 'Kitchen assets keep their authored dimensions');
    assert.equal(station.interactive.kind, 'workshopDecoration');
    assert.equal(station.interactive.craftingStations, undefined, 'The workshop shell must not own recipes');
    const masterObject = builtCity.objects.find(row => row.id === station.interactive.craftingNpcId);
    assert(masterObject && masterObject.entity?.service === 'stationMaster');
    assert.equal(masterObject.entity.stationObjectId, kitchen.id);
    assert.deepEqual(masterObject.entity.craftingStations, ['cooking_station']);
    assert.equal(station.interactive.plotId, plot.id);
    assert.ok(station.collisionParts.length >= 3, 'Walls and kitchen furniture need physical collision');
    assert.notEqual(builtCity.revision, city.revision, 'Building invalidates the location cache');
    assert.deepEqual(builtCity.objects.find(row => row.id === 'homes_fire'), campfire, 'Building a kitchen changes no residential campfire');
    const masterActor = await refreshMaster();
    assert.ok(Math.hypot(built.self.x - masterActor.x, built.self.z - masterActor.z) <= 4.6,
      'The kitchen master must have a reachable interaction point');
    const noMaster = await craft('chef', rat, 'culinary_without_master', { craftingNpcId: '' });
    assert.equal(noMaster.ok, false); assert.equal(noMaster.error, 'crafting_npc_required');
    const fakeMaster = await craft('chef', rat, 'culinary_fake_master', { craftingNpcId: 'homes_fire' });
    assert.equal(fakeMaster.ok, false); assert.equal(fakeMaster.error, 'crafting_npc_unavailable');
    const lowerTier = await craft('master', expertRecipes[0], 'culinary_before_station_upgrade');
    assert.equal(lowerTier.ok, false, 'Profession level must not bypass the T1 kitchen');
    // Spend the explicitly endowed building stock before ordinary cooking;
    // carrying the full T1–T5 construction batch must not bypass craft weight.
    for (let tier = 2; tier <= 5; tier++) {
      const beforeUpgrade = await plotAction('chef', { action: 'state' });
      const upgraded = await plotAction('chef', { action: 'upgrade', plotId,
        expectedFromTier: tier - 1, requestId: `culinary_upgrade_${tier}` });
      assert.ok(upgraded.ok, `Upgrade T${tier}: ${upgraded.error}`);
      assert.equal(upgraded.buildingTier, tier);
      for (const [id, amount] of Object.entries(upgraded.cost))
        assert.equal(qty(upgraded.self, id), qty(beforeUpgrade.self, id) - amount, `Upgrade cost ${id}`);
    }
    await refreshMaster();
    const tooFar = await craft('far', rat, 'culinary_far');
    assert.equal(tooFar.ok, false, 'Cooking at a distance was accepted');
    assert.equal(tooFar.error, 'too_far_from_station');
    const wrongStation = await craft('chef', rat, 'culinary_wrong_station', { station: 'weapon_bench' });
    assert.equal(wrongStation.ok, false);
    assert.equal(wrongStation.error, 'wrong_station');
    const fakeStation = await craft('chef', rat, 'culinary_fake_station', { stationObjectId: 'plaza_well' });
    assert.equal(fakeStation.ok, false, 'An ordinary object was accepted as a kitchen');
    assert.equal(fakeStation.error, 'missing_station');
    const lowSkill = await craft('chef', expertRecipes[0], 'culinary_low_skill', { professionXp: { craftCooking: 999999999 } });
    assert.equal(lowSkill.ok, false, 'The client opened T2 cooking by inventing profession XP');
    const retired = await craft('master', { id: 'meal_ratT5cook', station: 'cooking_station' }, 'culinary_retired_recipe');
    assert.equal(retired.ok, false, 'A client requested the removed T5 rat recipe');
    const missing = await craft('chef', recipeFor('meal_lantern'), 'culinary_missing');
    assert.equal(missing.ok, false, 'Cooking without the species trophy was accepted');
    const beforeFlow = saved();
    const first = await craft('chef', rat, 'culinary_rat');
    assert.ok(first.ok, first.error);
    assert.equal(first.fee, 0, 'The plot owner cooks without a rental fee');
    assert.equal(qty(first.self, 'meal_rat'), 1);
    assert.equal(qty(first.self, 'trophy_rat'), Number(first.returned?.find(row => row.id === 'trophy_rat')?.qty || 0),
      'Rat recipe consumes its own trophy less actual plot returns');
    assert.equal(qty(first.self, 'trophy_gari'), gari.inputs.trophy_gari, 'Cooking cannot substitute another monster trophy');
    assert.equal(qty(first.self, 'trophy_gariT2'), expertRecipes[0].inputs.trophy_gariT2, 'Cooking cannot consume another tier trophy');
    assert.ok(first.self.professions.find(row => row.id === 'craftCooking').xp > 0, 'Cooking did not train its profession');
    const craftReplay = await craft('chef', rat, 'culinary_rat');
    assert.ok(craftReplay.ok, craftReplay.error);
    assert.equal(qty(craftReplay.self, 'meal_rat'), 1, 'Craft replay minted a second dish');
    const second = await craft('chef', gari, 'culinary_gari');
    assert.ok(second.ok, second.error);
    assert.equal(qty(second.self, 'meal_gari'), 1);
    assert.equal(qty(second.self, 'trophy_gari'), Number(second.returned?.find(row => row.id === 'trophy_gari')?.qty || 0));
    const afterCraft = saved();
    for (const id of new Set([...Object.keys(rat.inputs), ...Object.keys(gari.inputs)])) {
      const returned = [...(first.returned || []), ...(second.returned || [])]
        .filter(row => row.id === id).reduce((sum, row) => sum + row.qty, 0);
      const consumed = Number(rat.inputs[id] || 0) + Number(gari.inputs[id] || 0) - returned;
      assert.equal(flow(afterCraft, id, 'consumed') - flow(beforeFlow, id, 'consumed'), consumed,
        `Cooking did not account for actual economic consumption of ${id}`);
    }
    assert.equal(flow(afterCraft, 'meal_rat', 'crafted') - flow(beforeFlow, 'meal_rat', 'crafted'), 1);
    assert.equal(flow(afterCraft, 'meal_gari', 'crafted') - flow(beforeFlow, 'meal_gari', 'crafted'), 1);
    const meal = culinary.mealDefinition(culinaryConfig, 'meal_gari');
    const eatPayload = { action: 'eat', itemId: meal.itemId, requestId: 'culinary_eat',
      heal: 999999, effects: { physicalResist: 0.99, moveSpeedPct: 999 },
      foodBuff: { itemId: 'meal_ratT5', consumedAt: 0, expiresAt: Number.MAX_SAFE_INTEGER } };
    const eaten = await h.socketAck(accounts.chef.socket, 'inventoryItemAction', eatPayload);
    assert.ok(eaten.ok, eaten.error);
    assert.equal(qty(eaten.self, meal.itemId), 0);
    assert.equal(qty(eaten.self, 'meal_rat'), 1, 'Eating another dish consumed the uneaten meal');
    assert.equal(eaten.self.hp - second.self.hp, meal.heal, 'Client fields altered authored healing');
    assert.deepEqual(eaten.self.foodEffects, meal.effects, 'Client fields altered authored food effects');
    assert.equal(eaten.self.artifactEffects.resistances.ballistic,
      Number(second.self.artifactEffects.resistances.ballistic || 0) + meal.effects.physicalResist,
      'Food protection did not reach the authoritative kinetic damage channel');
    assert.equal(eaten.self.foodBuff.expiresAt - eaten.self.foodBuff.consumedAt, meal.durationMs);
    const eatReplay = await h.socketAck(accounts.chef.socket, 'inventoryItemAction', eatPayload);
    assert.ok(eatReplay.ok, eatReplay.error);
    assert.equal(eatReplay.self.hp, eaten.self.hp, 'Eating replay healed a second time');
    assert.deepEqual(eatReplay.self.foodBuff, eaten.self.foodBuff, 'Eating replay restarted the buff');
    const blocked = await h.socketAck(accounts.chef.socket, 'inventoryItemAction', {
      action: 'eat', itemId: 'meal_rat', requestId: 'culinary_cooldown'
    });
    assert.equal(blocked.ok, false, 'Food cooldown did not block a second meal');
    assert.equal(qty(blocked.self, 'meal_rat'), 1, 'Rejected eating consumed a meal');
    assert.deepEqual(blocked.self.foodBuff, eaten.self.foodBuff, 'Rejected eating replaced an active buff');
    const afterEat = saved();
    assert.equal(flow(afterEat, 'meal_gari', 'consumed') - flow(beforeFlow, 'meal_gari', 'consumed'), 1,
      'Eating must account for one actual dish, including replay');
    for (const recipe of expertRecipes) {
      const ownerBefore = await plotAction('chef', { action: 'state' });
      const result = await craft('master', recipe, `culinary_tier_${recipe.tier}`);
      assert.ok(result.ok, `T${recipe.tier}: ${result.error}`);
      assert.equal(qty(result.self, recipe.output.id), 1, `T${recipe.tier} output missing`);
      assert.ok(result.fee > 0, 'Guests pay the kitchen owner for cooking');
      const ownerAfter = await plotAction('chef', { action: 'state' });
      assert.equal(qty(ownerAfter.self, 'silver') - qty(ownerBefore.self, 'silver'), result.fee,
        'The guest cooking fee is transferred to the plot owner');
    }
    Object.values(accounts).forEach(h.closeSocket);
    await wait(250);
    await h.stopServer();
    const persisted = saved();
    const chefState = persisted.characters[users.users[accounts.chef.login].id][accounts.chef.characterId].state;
    assert.deepEqual(chefState.foodBuff, eaten.self.foodBuff, 'Buff identity and timestamps were not persisted');
    // A legacy/untrusted effects member must never become server authority.
    chefState.foodBuff.effects = { physicalResist: 0.99, moveSpeedPct: 999 };
    fs.writeFileSync(path.join(h.DATA_DIR, 'saves.json'), JSON.stringify(persisted));
    await h.startServer();
    await h.connectAndJoin(accounts.chef);
    const restartedCity = await readCity();
    const retiredAfterRestart = saved().characters[users.users[accounts.far.login].id][accounts.far.characterId].state.factionStorages.uprava;
    assert.equal(retiredAfterRestart.culinaryHerbs, 6, 'Restart duplicated migrated water');
    assert.equal(retiredAfterRestart.ore, 5, 'Restart duplicated migrated scrap');
    assert.equal(retiredAfterRestart.wood, 4, 'Restart duplicated migrated ammunition parts');
    const persistedKitchen = restartedCity.objects.find(row => row.id === kitchen.id);
    assert.equal(persistedKitchen.prefab, 'plot_workshop_kitchen', 'Player-built kitchen did not survive restart');
    assert.equal(plotOf(await plotAction('chef', { action: 'state' })).buildingTier, 5, 'Paid T5 kitchen did not survive restart');
    assert.equal(plotOf(await plotAction('chef', { action: 'state' })).mine, true, 'Kitchen lease did not survive restart');
    assert.deepEqual(accounts.chef.join.self.foodEffects, meal.effects, 'Restart trusted an injected food effects member');
    assert.deepEqual(accounts.chef.join.self.foodBuff, eaten.self.foodBuff, 'Restart changed the food timer');
    assert.equal(qty(accounts.chef.join.self, 'meal_rat'), 1, 'Restart removed the uneaten dish');
    const replayAfterRestart = await h.socketAck(accounts.chef.socket, 'inventoryItemAction', eatPayload);
    assert.ok(replayAfterRestart.ok, replayAfterRestart.error);
    assert.equal(qty(replayAfterRestart.self, 'meal_rat'), 1, 'Persistent action replay consumed the uneaten dish');
    assert.deepEqual(replayAfterRestart.self.foodBuff, eaten.self.foodBuff, 'Persistent replay restarted the effect');
    assert.equal(flow(saved(), 'meal_gari', 'consumed') - flow(beforeFlow, 'meal_gari', 'consumed'), 1,
      'Restart replay counted a second consumption');
    console.log('Culinary network OK: /health + Socket.IO, real plot auction and player-built kitchen, material costs/owner/guest fees/restart, no free campfire cooking, reachable placement, server distance/station/skill/resources, distinct species and tiers T1–T5, profession XP, net economic craft/food flows, trusted healing/effects, cooldown and durable replay, restart and uneaten meals.');
  } finally {
    Object.values(accounts).forEach(h.closeSocket);
    await wait(100);
    await h.stopServer();
    h.cleanupSync();
  }
}

main().catch(error => {
  console.error(error.stack);
  const logs = h.serverLogs();
  if (logs.includes('failed:')) console.error(logs.slice(-3000));
  process.exitCode = 1;
});
