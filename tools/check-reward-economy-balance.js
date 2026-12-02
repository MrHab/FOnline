'use strict';
const assert = require('node:assert/strict');
const fs = require('node:fs');
const vm = require('node:vm');
const tiers = require('../src/server/kromka-tiers');
const rewards = require('../src/server/reward-market');
const analysis = require('../src/server/reward-economy-analysis');
const { loadWorldEconomy } = require('../src/server/world-economy');
const raw = JSON.parse(fs.readFileSync('data/kromka/economy.json'));
const economy = loadWorldEconomy('data/kromka/economy.json');
const catalogs = tiers.readTieredCatalogs('data');
const items = new Map(catalogs.itemCatalog.items.map(item => [item.id, item]));
const creatures = JSON.parse(fs.readFileSync('data/mutants.json')).types;
const source = fs.readFileSync('server.js', 'utf8');
// Execute the production definitions instead of maintaining copied weapon or
// creature stats. Assertions below concern income and production, not source text.
const context = vm.createContext({ Object, String, Number, Array, Math,
  clamp: (value, min, max) => Math.min(max, Math.max(min, value)),
  KROMKA_MUTANT_BY_ID: Object.fromEntries(creatures.map(row => [row.id, row])),
  KROMKA_MUTANT_TYPE_ORDER: creatures.map(row => row.id) });
const typeStart = source.indexOf('function serverEnemyTypeFromKromkaCreature(');
vm.runInContext(source.slice(typeStart, source.indexOf('\n}', typeStart) + 2), context);
vm.runInContext(source.match(/^const SERVER_WEAPONS = \{[\s\S]*?^\};/m)[0] + '\nglobalThis.weapons = SERVER_WEAPONS;', context);
vm.runInContext(source.match(/^const SERVER_ENEMY_TYPES = \[[\s\S]*?^\];/m)[0] + '\nglobalThis.enemies = SERVER_ENEMY_TYPES;', context);
const profile = raw.rewardMarket.balanceProfile, modes = ['pve', 'pve', 'pvp', 'pvpFullDrop', 'pvpBlack'];
const routes = [];
for (const enemy of context.enemies) {
  const species = enemy.creatureTypeId || 'raider';
  if (rewards.baseActivityMarks(economy.blackMarket, { kind: species === 'raider' ? 'enemy' : 'mutant', creatureTypeId: species }) === 0) continue;
  const allowed = catalogs.config.enemies.species[species]?.tiers || [1];
  for (const tier of allowed) for (const premium of [false, true]) {
    const result = analysis.huntingRoute(economy.blackMarket, catalogs.config, items, enemy,
      context.weapons[profile.weaponId], { ...profile, tier, mode: modes[tier - 1], premium });
    routes.push(result);
    assert.ok(result.net > 0, `nonviable route ${species} T${tier} premium=${premium}: ${JSON.stringify(result)}`);
  }
}
for (let i = 0; i < routes.length; i += 2) {
  assert.ok(routes[i + 1].cash > routes[i].cash);
  assert.equal(routes[i + 1].funding, routes[i].funding, 'premium multiplied procurement backing');
  assert.deepEqual(routes[i + 1].costs, routes[i].costs, 'premium hid combat costs');
}
const production = [];
for (const id of ['ammo9', 'ammo556', 'medkit', 'antibiotics', 'repairKit']) {
  const recipe = catalogs.recipeCatalog.recipes.find(row => row.output.id === id);
  assert.ok(recipe, id + ' has no self-production path');
  const normal = analysis.craftCost(recipe, items, economy.plots, { locationId: 'caravanCamp' });
  const focus = analysis.craftCost(recipe, items, economy.plots, { locationId: 'caravanCamp', focus: true });
  assert.ok(normal.available && normal.unitCost > 0);
  assert.ok(focus.unitCost < normal.unitCost);
  const auctionNet = items.get(id).basePrice * (1 - raw.auctions.taxPct - raw.auctions.setupFeePct);
  assert.ok(auctionNet > normal.unitCost, `non-premium ${id} production loses money after auction costs`);
  production.push({ id, ordinaryCost: +normal.unitCost.toFixed(2), focusedCost: +focus.unitCost.toFixed(2),
    auctionNet: +auctionNet.toFixed(2) });
}
const beginner = routes.filter(row => row.tier === 1 && !row.premium);
console.log(JSON.stringify({ evidence: 'economic-estimate; not measured combat or a 10000-connection load test',
  profile, beginner: beginner.map(row => ({ species: row.species, cash: row.cash,
    cost: +(row.cash - row.net).toFixed(2), net: +row.net.toFixed(2) })), production }));
console.log(`Reward economy balance OK: ${routes.length} authored species/tier/premium routes fund their modeled costs without equipment drops; ${production.length} consumable production paths cover materials and fees.`);
