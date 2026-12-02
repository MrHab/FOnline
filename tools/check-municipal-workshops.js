'use strict';

const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const crypto = require('node:crypto');
const municipal = require('../src/server/municipal-workshops');
const plots = require('../src/server/crafting-plots');
const { createZoneRuntime } = require('../src/server/zone-runtime');
const { readTieredCatalogs } = require('../src/server/kromka-tiers');
const h = require('./check-combat-runtime');
const qty = require('./lib/authoritative-quantity');
const city = require('../data/locations/sluiceCity.json');
const config = plots.normalizeCraftingPlotConfig(require('../data/kromka/economy.json').plots);
const graph = require('../data/kromka/zone-graph.json');
const catalog = readTieredCatalogs(path.resolve(__dirname, '../data'));
const runtime = createZoneRuntime({ graph, zonesDir: path.resolve(__dirname, '../data/zones'), normalize: value => value });
const defaults = municipal.defaultsFor(city);
const expectedTypes = Object.keys(config.stationCosts).sort();
assert.equal(defaults.length, 6);
assert.deepEqual(defaults.map(row => row.station).sort(), expectedTypes);
const baseline = JSON.stringify(city);
const emptyCity = runtime.cityDefinition(city.id, city, []);
const actualStations = value => value.objects.filter(row => row.interactive?.kind === 'workshopDecoration'
  && row.id.startsWith('station_plot_'));
assert.equal(actualStations(emptyCity).length, 6);
for (const station of actualStations(emptyCity)) {
  assert.equal(station.buildingTier, 5);
  assert.equal(station.interactive.municipal, true);
  assert.equal(station.interactive.craftingStations, undefined);
  const master = emptyCity.objects.find(row => row.id === station.interactive.craftingNpcId);
  assert.equal(master.entity.craftingStations.length, 1);
}
assert.equal(JSON.stringify(city), baseline, 'Rendering municipal defaults must not mutate authored content.');

const owner = { characterId: 'owner', name: 'Owner' };
const store = plots.normalizeCraftingPlotState({}, config);
const slot = defaults.find(row => row.station === 'weapon_bench');
const id = `${city.id}__${slot.plotId}`;
const saved = plots.ensurePlot(store, config, { locationId: city.id, objectId: slot.plotId });
Object.assign(saved, { lessee: owner, leaseStartsAt: 1, leaseEndsAt: Date.now() + 86400000, feePct: .3 });
const before = structuredClone(store);
const effective = municipal.craftingPlot(city, saved);
const shown = municipal.publicView(city, saved, config, owner.characterId, Date.now());
assert.equal(shown.mine, true, 'A municipal fallback must not hide the tenant right to build.');
assert.equal(shown.municipal, true);
assert.equal(shown.stationMine, false);
assert.equal(shown.buildingTier, 5);
assert.equal(shown.effects.craftMaxTier, 5);
assert.equal(shown.nextUpgrade, null);
const charge = plots.plotCraftFee(effective, config, owner.characterId, 100, 1, Date.now());
assert(charge.fee > 0, 'Even the lessee must pay to use the city-owned default.');
assert.equal(charge.payee, null, 'A free municipal workshop must never generate lessee income.');
assert.deepEqual(store, before, 'Public craft quotes must never turn an empty saved plot into a purchased station.');
const paid = { plotId: slot.plotId, station: 'tool_bench', buildingTier: 2 };
const replaced = runtime.cityDefinition(city.id, city, [paid]);
assert.equal(actualStations(replaced).length, 6);
for (const station of actualStations(replaced)) {
  if (station.id === `station_${slot.plotId}`) {
    assert.equal(station.interactive.municipal, undefined);
    assert.equal(station.interactive.craftingStations, undefined);
    assert.deepEqual(replaced.objects.find(row => row.id === station.interactive.craftingNpcId).entity.craftingStations, ['tool_bench']);
    assert.equal(station.buildingTier, 2);
  } else {
    assert.equal(station.interactive.municipal, true);
    assert.equal(station.buildingTier, 5);
    const original = actualStations(emptyCity).find(row => row.id === station.id);
    assert.deepEqual(station, original, 'Building on one slot must not alter another municipal workshop.');
  }
}
assert.deepEqual(store, before, 'Building a city view must not mutate saved ownership or invent paid costs.');

async function network() {
  let account;
  try {
    await h.startServer();
    assert.equal((await h.request('/health')).statusCode, 200);
    account = await h.registerAccount('municipal', crypto.randomBytes(4).toString('hex'));
    await h.connectAndJoin(account);
    h.closeSocket(account);
    await new Promise(resolve => setTimeout(resolve, 250));
    await h.stopServer();
    const users = JSON.parse(fs.readFileSync(path.join(h.DATA_DIR, 'users.json')));
    const savesPath = path.join(h.DATA_DIR, 'saves.json');
    const saves = JSON.parse(fs.readFileSync(savesPath));
    const master = emptyCity.objects.find(row => row.id === `master_${slot.plotId}`);
    assert(master, 'The network fixture must approach the real workshop entrance.');
    h.seedCharacterState(account, { locationId: city.id, spawnX: master.position.x, spawnZ: master.position.z,
      special: { str: 8, per: 5, end: 5, cha: 5, int: 5, agi: 7, luck: 5 },
      carriedItems: [{ id: 'silver', qty: 2000 }, { id: 'metalBar', qty: 20 }, { id: 'plank', qty: 12 }, { id: 'weaponParts', qty: 6 }] }, users, saves);
    saves.craftingPlots = plots.normalizeCraftingPlotState({}, config);
    const leased = plots.ensurePlot(saves.craftingPlots, config, { locationId: city.id, objectId: slot.plotId });
    Object.assign(leased, { lessee: { characterId: account.characterId, name: account.name },
      leaseStartsAt: Date.now() - 1000, leaseEndsAt: Date.now() + 86400000, feePct: .3 });
    fs.writeFileSync(savesPath, JSON.stringify(saves));
    await h.startServer();
    assert.equal((await h.request('/health')).statusCode, 200);
    await h.connectAndJoin(account);
    const state = await h.socketAck(account.socket, 'craftingPlotAction', { action: 'state' });
    assert(state.ok, state.error);
    const publicSlot = state.plots.find(row => row.plotId === id);
    assert(publicSlot?.municipal && publicSlot.mine && !publicSlot.stationMine);
    assert.equal(publicSlot.effects.craftMaxTier, 5);
    const location = await (await fetch(`${h.baseUrl()}/api/locations/${city.id}`)).json();
    assert.equal(actualStations(location.location).length, 6);
    const knife = catalog.itemCatalog.items.find(row => row.id === 'knife');
    const recipe = catalog.recipeCatalog.recipes.find(row => row.id === 'knifecraft');
    const fee = plots.plotCraftFee(municipal.craftingPlot(city, leased), config, account.characterId,
      knife.basePrice * recipe.output.qty, recipe.silverFee, Date.now()).fee;
    const beforeSilver = qty(state.self, 'silver');
    const liveMaster = account.join.worldState.enemies.find(row => row.stationObjectId === `station_${slot.plotId}`);
    assert(liveMaster, 'A living corresponding master is required.');
    const request = { recipeId: 'knifecraft', station: 'weapon_bench', stationObjectId: `station_${slot.plotId}`,
      locationId: city.id, fee, useFocus: false };
    const noMaster = await h.socketAck(account.socket, 'craftingStationUsed', { ...request, requestId: 'municipal-decoration-only' });
    assert.equal(noMaster.error, 'crafting_npc_required', 'Direct craft through the decorative building must fail.');
    const otherMaster = account.join.worldState.enemies.find(row => row.stationObjectId && row.id !== liveMaster.id);
    assert(otherMaster);
    const wrongMaster = await h.socketAck(account.socket, 'craftingStationUsed', { ...request, requestId: 'municipal-foreign-master', craftingNpcId: otherMaster.id });
    assert.equal(wrongMaster.error, 'crafting_npc_unavailable');
    const wrongRecipe = await h.socketAck(account.socket, 'craftingStationUsed', { ...request, requestId: 'municipal-wrong-profession', craftingNpcId: liveMaster.id,
      recipeId: 'ammo9craft', station: 'ammo_bench' });
    assert.equal(wrongRecipe.error, 'wrong_workshop_master');
    const crafted = await h.socketAck(account.socket, 'craftingStationUsed', { requestId: 'municipal-craft',
      recipeId: 'knifecraft', station: 'weapon_bench', stationObjectId: `station_${slot.plotId}`,
      craftingNpcId: liveMaster.id,
      locationId: city.id, fee, useFocus: false });
    assert(crafted.ok, JSON.stringify({ error: crafted.error, requiredFee: crafted.requiredFee, join: account.join.self.locationId }));
    assert.equal(crafted.fee, fee);
    assert(fee > 0);
    assert.equal(qty(crafted.self, 'silver'), beforeSilver - fee,
      'Municipal craft fee must be spent even by the tenant.');
    const after = await h.socketAck(account.socket, 'craftingPlotAction', { action: 'state' });
    assert(after.ok);
    assert.equal(after.payout, 0, 'The municipal craft fee must not return as a payout.');
    assert(after.plots.find(row => row.plotId === id)?.municipal);
    h.closeSocket(account);
    await h.stopServer();
    const persisted = JSON.parse(fs.readFileSync(savesPath)).craftingPlots;
    assert.equal(persisted.plots[id].station, '', 'Crafting must not persist a bought workshop in an empty slot.');
    assert.equal(persisted.plots[id].stationOwner, null);
    assert.equal(persisted.plots[id].stationCost, null);
    assert.equal(persisted.plots[id].lessee.characterId, account.characterId);
    assert(persisted.metrics.burned >= fee);
    assert.equal(persisted.payouts[account.characterId] || 0, 0);
    console.log('PASS municipal workshops: six real T5 city definitions; nonmutating paid replacement and preserved ownership; isolated /health + Socket.IO + leased municipal crafting, city fee and empty persisted station verified.');
  } finally {
    if (account) h.closeSocket(account);
    await h.stopServer();
    h.cleanupSync();
  }
}
network().catch(error => { console.error(error.stack || error.message); const logs = h.serverLogs();
  if (logs) console.error(logs.slice(-1600)); process.exitCode = 1; });
