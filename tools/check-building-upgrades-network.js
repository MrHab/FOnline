#!/usr/bin/env node
'use strict';

// Production Socket.IO handlers, account wallets, bags, personal storage and
// the joint journal run in the disposable combat harness DATA_DIR only.
const assert = require('node:assert/strict');
const crypto = require('node:crypto');
const fs = require('node:fs');
const path = require('node:path');
const h = require('./check-combat-runtime');
const quantity = require('./lib/authoritative-quantity');
const { cityDefinition, cityWorld } = require('./lib/zone-walk');
const building = require('../src/server/building-tiers');
const personal = require('../src/server/personal-bases');
const plots = require('../src/server/crafting-plots');
const { readTieredCatalogs } = require('../src/server/kromka-tiers');
const { loadWorldEconomy } = require('../src/server/world-economy');
const baseCatalog = require('../data/kromka/base-building.json');
const clanCatalog = require('../data/kromka/clan-bases.json');
const root = path.resolve(__dirname, '..'), file = name => path.join(h.DATA_DIR, name);
const economy = loadWorldEconomy(path.join(root, 'data/kromka/economy.json'));
const tiered = readTieredCatalogs(path.join(root, 'data')), catalog = tiered.itemCatalog;
const items = new Map(catalog.items.map(row => [row.id, row]));
const recipes = new Map(tiered.recipeCatalog.recipes.map(row => [row.id, row]));
const copy = value => JSON.parse(JSON.stringify(value));
const read = name => JSON.parse(fs.readFileSync(file(name), 'utf8'));
const delay = ms => new Promise(resolve => setTimeout(resolve, ms));
const sumCost = (...rows) => rows.reduce((out, row) => {
  for (const [id, qty] of Object.entries(row || {})) out[id] = (out[id] || 0) + qty;
  return out;
}, {});
const allUpgradeCosts = (scope, typeId) => Object.values(building.DEFAULT_POLICY.profiles[building.DEFAULT_POLICY.types[scope][typeId]].costs);
const stateQty = (state, id) => Array.isArray(state.inventory)
  ? state.inventory.filter(row => row.id === id).reduce((n, row) => n + row.qty, 0) : Number(state.inventory?.[id] || 0);
const ok = (result, label) => { assert.equal(result.ok, true, `${label}: ${JSON.stringify({ error: result.error, reason: result.reason })}`); return result; };

async function stopAccounts(accounts) {
  for (const account of Object.values(accounts)) h.closeSocket(account);
  await delay(180);
  await h.stopServer();
}

async function setupFixture({ unity = false, scope = 'personal' } = {}) {
  const accounts = {}, suffix = crypto.randomBytes(4).toString('hex');
  await h.startServer();
  accounts.builder = await h.registerAccount('build', suffix);
  await h.connectAndJoin(accounts.builder); h.closeSocket(accounts.builder); await delay(550);
  for (let tier = 2; !unity && tier <= 5; tier++) {
    const account = { ...accounts.builder, role: `base${tier}`, characterId: `${accounts.builder.characterId}_t${tier}`, socket: null, join: null };
    accounts[`base${tier}`] = account;
    await h.connectAndJoin(account); h.closeSocket(account); await delay(120);
  }
  for (const role of ['guest', 'poor']) {
    accounts[role] = await h.registerAccount(role, suffix);
    await h.connectAndJoin(accounts[role]); h.closeSocket(accounts[role]); await delay(120);
  }
  await stopAccounts(accounts);

  const users = read('users.json'), saves = read('saves.json');
  const ownerId = users.users[accounts.builder.login].id;
  const userId = account => users.users[account.login].id;
  const rowFor = (save, account) => save.characters[userId(account)][account.characterId];
  const city = cityDefinition('scrapTown');
  const lots = city.cityPlan.plots.filter(row => row.open && row.district === 'workshop');
  assert(lots.length >= 2);
  const plotId = `scrapTown__${lots[0].id}`, legacyPlotId = `scrapTown__${lots[1].id}`;
  const spot = cityWorld('scrapTown', lots[0]);
  const benchCost = baseCatalog.objects.find(row => row.id === 'repair_bench').cost;
  const cityCost = plots.stationBuildCost(economy.plots, 'weapon_bench');
  const gateCost = clanCatalog.modules.find(row => row.id === 'reinforced_gate').cost;
  const workshopCost = clanCatalog.modules.find(row => row.id === 'field_workshop').cost;
  const workshopUpgrade = building.DEFAULT_POLICY.profiles.clanWorkshop.costs[2];
  const partsRecipe = recipes.get('weaponpartscraft');
  const builderCost = sumCost(benchCost, cityCost, gateCost, workshopCost, workshopUpgrade,
    partsRecipe.inputs,
    ...allUpgradeCosts('personal', 'repair_bench'), ...allUpgradeCosts('city', 'weapon_bench'),
    ...allUpgradeCosts('clan', 'reinforced_gate'));
  for (const [id, qty] of Object.entries(builderCost)) if (id !== 'silver')
    assert(qty <= items.get(id).stackLimit, `Fixture ${id} exceeds an actual bag stack`);

  const mainStorage = {};
  for (const account of Object.values(accounts)) {
    const inventory = account === accounts.builder ? builderCost
      : account === accounts.poor ? sumCost(baseCatalog.tiers[1].upgradeCost, partsRecipe.inputs)
        : account.role.startsWith('base') ? baseCatalog.tiers[Number(account.role.slice(4)) - 1].upgradeCost : {};
    const carriedItems = Object.entries(inventory).filter(([id]) => id !== 'silver').map(([id, qty]) => {
      const carried = Math.min(qty, items.get(id).stackLimit);
      if (account.role.startsWith('base') && carried < qty) mainStorage[id] = (mainStorage[id] || 0) + qty - carried;
      return { id, qty: carried };
    });
    h.seedCharacterState(account, { locationId: account === accounts.guest ? 'settlement' : 'personalBase',
      spawnX: 5, spawnZ: 5, special: { str: 10, per: 5, end: 10, cha: 5, int: 5, agi: 10, luck: 5 },
      carriedItems }, users, saves);
    const state = rowFor(saves, account).state;
    state.globalMap = { ...(state.globalMap || {}), onWorldMap: false };
    state.socialState = { clan: account === accounts.poor ? {} : { id: 'building_clan', name: 'Строители',
      role: account === accounts.guest ? 'Участник' : 'Основатель' } };
    users.users[account.login].kromkaTutorialCompletedAt = Date.now();
  }
  if (unity && scope !== 'personal') {
    const state = rowFor(saves, accounts.builder).state;
    state.currentLocationId = scope === 'city' ? 'scrapTown' : 'clanHydroNode2';
    state.serverLocationContext = { locationId: state.currentLocationId };
    if (scope === 'city') state.player = { ...state.player, x: spot.x, z: spot.z - 2 };
  }
  assert(Object.values(mainStorage).reduce((n, qty) => n + qty, 0) <= 500);
  const base = personal.createPersonalBase(ownerId, Date.now());
  base.rights = { granted: true, outcomeId: 'official', questId: 'personal_aktov_air_rights', grantedAt: Date.now() };
  base.tier = unity ? 2 : 1;
  base.objects = [{ id: 'legacy-personal-station', typeId: 'repair_bench', x: -5, z: 0 }];
  base.inventory = mainStorage;
  base.permissions[accounts.guest.characterId] = { visit: true, build: false, storage: false, stations: false };
  if (unity) base.objects = ['generator_small', 'storage_crate', 'repair_bench'].map((typeId, i) => ({
    id: `unity_building_${i}`, typeId, x: (i - 1) * 4, z: 0, ...building.normalizeBuildingState({}) }));
  saves.personalBases = { [ownerId]: base };
  const poorBase = personal.createPersonalBase(userId(accounts.poor), Date.now());
  poorBase.rights = { ...base.rights }; saves.personalBases[poorBase.accountId] = poorBase;
  saves.accounts ||= {};
  saves.accounts[ownerId] = { marks: 50000, sin: 0 };
  saves.accounts[userId(accounts.guest)] = { marks: 5000, sin: 0 };
  saves.accounts[userId(accounts.poor)] = { marks: 50, sin: 0 };

  const plotState = plots.normalizeCraftingPlotState({}, economy.plots);
  const currentPlot = plots.ensurePlot(plotState, economy.plots, { locationId: 'scrapTown', objectId: lots[0].id });
  Object.assign(currentPlot, { lessee: { characterId: accounts.builder.characterId, name: accounts.builder.name },
    leaseStartsAt: Date.now(), leaseEndsAt: Date.now() + 86400000 });
  if (unity) Object.assign(currentPlot, { station: 'weapon_bench', stationOwner: { ...currentPlot.lessee },
    stationCost: cityCost, ...building.normalizeBuildingState({}) });
  if (unity) plots.freezeStationRefund(currentPlot, economy.plots, id => items.get(id).basePrice, 'fixture:unity');
  plotState.plots[legacyPlotId] = { locationId: 'scrapTown', objectId: lots[1].id, station: 'weapon_bench' };
  saves.craftingPlots = plotState;
  saves.kromkaClans = { version: 1, clans: { building_clan: { id: 'building_clan', name: 'Строители', baseId: 'hydro2',
    members: Object.fromEntries(Object.values(accounts).filter(account => account !== accounts.poor).map(account => [account.characterId,
      { characterId: account.characterId, role: account === accounts.guest ? 'Участник' : 'Основатель' }])),
    storage: Object.fromEntries(Object.entries(partsRecipe.inputs).map(([id, qty]) => [id, qty * 9])),
    storageRuntime: {}, log: [], createdAt: Date.now(), lastActiveAt: Date.now() } },
    bases: { hydro2: { id: 'hydro2', ownerClanId: 'building_clan', modules: { gate_right: 'reinforced_gate', ...(unity ? { gate_left: 'reinforced_gate' } : {}) },
      lastUpkeepAt: Date.now(), lastWeeklyBenefitAt: Date.now(), history: [] } } };
  // Setup supplies are part of the initial observation. No wallet, item or
  // counter is edited after this boundary; later fixture edits move positions.
  delete saves.monetaryLedger; delete saves.itemCustodyOpening; delete saves.economyObservation;
  fs.writeFileSync(file('users.json'), JSON.stringify(users));
  fs.writeFileSync(file('saves.json'), JSON.stringify(saves));
  return { accounts, ownerId, userId, rowFor, plotId, legacyPlotId, spot, saves: () => read('saves.json') };
}

const personalAction = (account, data) => h.socketAck(account.socket, 'personalBaseAction', data);
const plotAction = (account, data) => h.socketAck(account.socket, 'craftingPlotAction', data);
const clanAction = (account, data) => h.socketAck(account.socket, 'kromkaClanAction', data);
const baseState = async account => ok(await h.socketAck(account.socket, 'requestPersonalBaseState', {}), 'personal state').state;
const self = async account => ok(await plotAction(account, { action: 'state' }), 'authoritative wallet read').self;

function assertPaid(before, after, cost, label, storedBefore = {}, storedAfter = {}) {
  for (const [id, amount] of Object.entries(cost)) {
    const previous = quantity(before, id) + (id === 'silver' ? 0 : storedBefore[id] || 0);
    const current = quantity(after, id) + (id === 'silver' ? 0 : storedAfter[id] || 0);
    assert.equal(previous - current, amount, `${label}: exact ${id} debit`);
  }
}

function installPrepareFaultHook() {
  const hook = file('building-persistence-hook.cjs'), flag = file('building-persistence-armed.json'), hit = file('building-persistence-hit.json');
  fs.writeFileSync(hook, `'use strict';\nconst fs=require('node:fs'),path=require('node:path');\nconst rename=fs.renameSync;\nfs.renameSync=function(from,to){\n` +
    `const flag=${JSON.stringify(flag)},hit=${JSON.stringify(hit)};\n` +
    `if(path.resolve(String(to))===path.resolve(${JSON.stringify(file('.kromka-state-transaction.json'))})&&fs.existsSync(flag)){\n` +
    `const requestId=JSON.parse(fs.readFileSync(flag,'utf8')).requestId;\n` +
    `if(fs.readFileSync(from,'utf8').includes(JSON.stringify(requestId))){fs.unlinkSync(flag);fs.writeFileSync(hit,JSON.stringify({requestId}));throw new Error('Injected building pre-journal failure');}}\n` +
    `return rename.apply(this,arguments);};\n`);
  const previous = process.env.NODE_OPTIONS;
  process.env.NODE_OPTIONS = `${previous || ''} --require="${hook.replace(/\\/g, '/')}"`.trim();
  return { arm: requestId => fs.writeFileSync(flag, JSON.stringify({ requestId })),
    hit: () => fs.existsSync(hit), restore: () => { if (previous === undefined) delete process.env.NODE_OPTIONS; else process.env.NODE_OPTIONS = previous; } };
}

async function runNetwork() {
  let fixture, fault;
  try {
    fixture = await setupFixture(); const { accounts, ownerId } = fixture;
    fault = installPrepareFaultHook();
    await h.startServer();
    assert.equal((await h.request('/health')).statusCode, 200);
    const owner = accounts.builder, poor = accounts.poor, guest = accounts.guest;
    await h.connectAndJoin(owner); await h.connectAndJoin(poor); await h.connectAndJoin(guest);
    const legacyBase = await baseState(owner);
    assert.equal(legacyBase.tier, 1); assert.equal(legacyBase.nextBaseUpgrade.level, 2);
    assert.equal(legacyBase.objects[0].id, 'legacy-personal-station');
    assert.equal(legacyBase.objects[0].buildingTier, 1); assert.equal(legacyBase.objects[0].legacyCraftMaxTier, 5);
    assert.equal(legacyBase.objects[0].effects.craftMaxTier, undefined);
    const poorBefore = await self(poor);
    const deniedMoney = await personalAction(poor, { action: 'upgrade', expectedFromTier: 1, requestId: 'poor-main' });
    assert.equal(deniedMoney.ok, false); assert.equal((await baseState(poor)).tier, 1);
    assert.deepEqual(await self(poor).then(state => state.inventory), poorBefore.inventory);
    assert.equal(quantity(await self(poor), 'silver'), 50);
    ok(await personalAction(guest, { action: 'enterGuest', ownerCharacterId: owner.characterId }), 'guest visit');
    assert.equal((await baseState(guest)).isOwner, false);
    assert.equal((await personalAction(guest, { action: 'upgrade', expectedFromTier: 1, requestId: 'guest-main' })).ok, false);
    assert.equal((await baseState(owner)).tier, 1);

    const buildRequest = { action: 'build', typeId: 'repair_bench', x: 1, z: 0, requestId: 'personal-build' };
    const beforeBuild = await self(owner), built = ok(await personalAction(owner, buildRequest), 'personal build');
    const object = built.state.objects.find(row => row.id !== 'legacy-personal-station'); assert(object);
    assert.equal(object.buildingTier, 1);
    assertPaid(beforeBuild, built.self, baseCatalog.objects.find(row => row.id === 'repair_bench').cost, 'personal build');
    const repeatedBuild = ok(await personalAction(owner, buildRequest), 'personal build replay');
    assert(repeatedBuild.replay || repeatedBuild.reused); assert.equal(repeatedBuild.state.objects.length, 2);
    assert.equal((await personalAction(guest, { action: 'upgradeObject', objectId: object.id, expectedFromTier: 1, requestId: 'guest-object' })).ok, false);
    const objectRequests = [];
    for (let fromTier = 1; fromTier < 5; fromTier++) {
      const state = await baseState(owner), current = state.objects.find(row => row.id === object.id), quote = current.nextUpgrade;
      assert.equal(quote.fromTier, fromTier); assert.equal(quote.toTier, fromTier + 1);
      const request = { action: 'upgradeObject', objectId: object.id, expectedFromTier: fromTier,
        requestId: fromTier === 1 ? 'network-fault-object' : `object-upgrade-${fromTier}` };
      objectRequests.push(request); const before = await self(owner), diskBefore = fixture.saves();
      if (fromTier === 1) {
        fault.arm(request.requestId);
        const failure = await personalAction(owner, request);
        assert.equal(failure.ok, false); assert(fault.hit(), 'The production journal fault hook was not exercised');
        assert.equal(fixture.saves().accounts[ownerId].marks, diskBefore.accounts[ownerId].marks, 'Pre-prepare failure changed the durable wallet');
      }
      const accepted = ok(await personalAction(owner, request), 'personal object upgrade');
      assert.equal(accepted.state.objects.find(row => row.id === object.id).buildingTier, fromTier + 1);
      assertPaid(before, accepted.self, quote.cost, 'personal object upgrade');
      const replay = ok(await personalAction(owner, request), 'personal object replay');
      assert(replay.replay || replay.reused); assert.equal(quantity(replay.self, 'silver'), quantity(accepted.self, 'silver'));
      assert.equal((await personalAction(owner, { ...request, requestId: `${request.requestId}-stale` })).ok, false);
    }
    h.closeSocket(owner); await delay(600);

    // Each character carries real capped stacks; a shared personal warehouse
    // carries the rest. Move actual leftovers back before the next paid stage.
    for (let tier = 2; tier <= 5; tier++) {
      const account = accounts[`base${tier}`]; await h.connectAndJoin(account);
      const state = await baseState(account), before = await self(account), cost = state.nextBaseUpgrade.upgradeCost;
      assert.equal(state.tier, tier - 1);
      assert.equal((await personalAction(account, { action: 'upgrade', requestId: `main-missing-${tier}` })).ok, false);
      const request = { action: 'upgrade', expectedFromTier: tier - 1, requestId: `main-${tier}` };
      const result = ok(await personalAction(account, request), `main T${tier}`);
      assert.equal(result.state.tier, tier);
      assertPaid(before, result.self, cost, `main T${tier}`, state.inventory, result.state.inventory);
      const replay = ok(await personalAction(account, request), `main T${tier} replay`);
      assert(replay.replay || replay.reused); assert.equal(quantity(replay.self, 'silver'), quantity(result.self, 'silver'));
      assert.equal((await personalAction(account, { ...request, requestId: `main-stale-${tier}` })).ok, false);
      const leftover = quantity(result.self, 'scrap');
      if (tier < 5 && leftover > 0) ok(await personalAction(account, { action: 'deposit', itemId: 'scrap', qty: leftover }), 'warehouse transfer');
      if (tier === 5) assert.equal(result.state.nextBaseUpgrade, null);
      h.closeSocket(account); await delay(550);
    }
    await stopAccounts(accounts);

    // Position-only fixture edit: no inventory, wallet, receipt or flow changes.
    const midway = fixture.saves();
    for (const account of [owner, guest]) {
      const state = fixture.rowFor(midway, account).state;
      state.currentLocationId = 'scrapTown'; state.serverLocationContext = { locationId: 'scrapTown' };
      state.player = { ...state.player, x: fixture.spot.x, z: fixture.spot.z - 2 };
    }
    fs.writeFileSync(file('saves.json'), JSON.stringify(midway));
    await h.startServer(); await h.connectAndJoin(owner); await h.connectAndJoin(guest);
    const cityState = ok(await plotAction(owner, { action: 'state' }), 'city state');
    assert.equal(cityState.plots.find(row => row.plotId === fixture.legacyPlotId).buildingTier, 5);
    assert.equal((await plotAction(guest, { action: 'upgrade', plotId: fixture.plotId, expectedFromTier: 1, requestId: 'guest-city' })).ok, false);
    const cityBuilt = ok(await plotAction(owner, { action: 'build', station: 'weapon_bench', plotId: fixture.plotId, requestId: 'city-build' }), 'city build');
    assert.equal(cityBuilt.plots.find(row => row.plotId === fixture.plotId).buildingTier, 1);
    for (let fromTier = 1; fromTier < 5; fromTier++) {
      const state = ok(await plotAction(owner, { action: 'state' }), 'city quote');
      const quote = state.plots.find(row => row.plotId === fixture.plotId).nextUpgrade;
      const request = { action: 'upgrade', plotId: fixture.plotId, expectedFromTier: fromTier, requestId: `city-${fromTier}` };
      const result = ok(await plotAction(owner, request), 'city upgrade');
      assertPaid(state.self, result.self, quote.cost, 'city upgrade');
      assert.equal(result.plots.find(row => row.plotId === fixture.plotId).effects.craftMaxTier, fromTier + 1);
      const replay = ok(await plotAction(owner, request), 'city replay'); assert(replay.replay || replay.reused);
      assert.equal(quantity(replay.self, 'silver'), quantity(result.self, 'silver'));
      assert.equal((await plotAction(owner, { ...request, requestId: `city-stale-${fromTier}` })).ok, false);
    }
    const clanState = ok(await h.socketAck(owner.socket, 'requestKromkaClanState', {}), 'clan state');
    const clanBase = clanState.state.bases.find(row => row.id === 'hydro2');
    assert.equal(clanBase.runtime.moduleTiers.gate_right.buildingTier, 1);
    assert.deepEqual(clanBase.runtime.moduleTiers.gate_right.upgradeMaterials, {});
    ok(await clanAction(owner, { action: 'installModule', baseId: 'hydro2', socketId: 'gate_left', moduleId: 'reinforced_gate', requestId: 'clan-install' }), 'clan install');
    assert.equal((await clanAction(guest, { action: 'upgradeModule', baseId: 'hydro2', socketId: 'gate_left', expectedFromTier: 1, requestId: 'guest-clan' })).ok, false);
    for (let fromTier = 1; fromTier < 5; fromTier++) {
      const state = ok(await h.socketAck(owner.socket, 'requestKromkaClanState', {}), 'clan quote').state;
      const quote = state.bases.find(row => row.id === 'hydro2').runtime.moduleTiers.gate_left.nextUpgrade;
      const before = await self(owner);
      const request = { action: 'upgradeModule', baseId: 'hydro2', socketId: 'gate_left', expectedFromTier: fromTier, requestId: `clan-${fromTier}` };
      const result = ok(await clanAction(owner, request), 'clan module upgrade');
      assertPaid(before, result.self, quote.cost, 'clan upgrade');
      assert.equal(result.state.bases.find(row => row.id === 'hydro2').runtime.moduleTiers.gate_left.buildingTier, fromTier + 1);
      const replay = ok(await clanAction(owner, request), 'clan replay'); assert(replay.replay || replay.reused);
      assert.equal(quantity(replay.self, 'silver'), quantity(result.self, 'silver'));
      assert.equal((await clanAction(owner, { ...request, requestId: `clan-stale-${fromTier}` })).ok, false);
    }

    // Every canonical clan base uses its existing authored workshop object,
    // preserving native transform/colliders while declaring one real station.
    for (const profile of clanCatalog.bases) {
      const location = JSON.parse(fs.readFileSync(path.join(root, 'data', 'locations', `${profile.locationId}.json`), 'utf8'));
      const markers = location.objects.filter(row => row.id === 'workshop');
      assert.equal(markers.length, 1); assert.equal(markers[0].model, 'workshopBench');
      assert.deepEqual(markers[0].interactive, { kind: 'craftingStation', station: 'weapon_bench', clanModule: 'field_workshop' });
      assert.deepEqual(markers[0].scale, { x: 1, y: 1, z: 1 });
    }
    await stopAccounts(accounts);
    const workshopSetup = fixture.saves();
    const authoredWorkshop = JSON.parse(fs.readFileSync(path.join(root, 'data/locations/clanHydroNode2.json'), 'utf8')).objects.find(row => row.id === 'workshop');
    for (const account of [owner, poor]) {
      const state = fixture.rowFor(workshopSetup, account).state;
      state.currentLocationId = 'clanHydroNode2'; state.serverLocationContext = { locationId: 'clanHydroNode2' };
      state.player = { ...state.player, x: authoredWorkshop.position.x, z: authoredWorkshop.position.z - 2 };
    }
    fs.writeFileSync(file('saves.json'), JSON.stringify(workshopSetup));
    await h.startServer(); await h.connectAndJoin(owner); await h.connectAndJoin(poor);
    const publicLocation = JSON.parse((await h.request('/api/locations/clanHydroNode2')).body).location;
    assert.deepEqual(publicLocation.objects.find(row => row.id === 'workshop').interactive, authoredWorkshop.interactive);
    const craft = (account, recipeId, requestId) => h.socketAck(account.socket, 'craftingStationUsed', {
      recipeId, requestId, station: 'weapon_bench', stationObjectId: 'workshop', locationId: 'clanHydroNode2', fee: recipes.get(recipeId).silverFee
    });
    const beforeModule = await self(owner);
    assert.equal((await craft(owner, 'weaponpartscraft', 'clan-no-workshop')).ok, false);
    assert.deepEqual((await self(owner)).inventory, beforeModule.inventory);
    assert.equal(quantity(await self(owner), 'silver'), quantity(beforeModule, 'silver'));
    const installed = ok(await clanAction(owner, { action: 'installModule', baseId: 'hydro2', socketId: 'yard', moduleId: 'field_workshop', requestId: 'workshop-install' }), 'workshop install');
    assertPaid(beforeModule, installed.self, clanCatalog.modules.find(row => row.id === 'field_workshop').cost, 'workshop install');
    const beforeGate = await self(owner), gateRefusal = await craft(owner, 'knifecraftT5', 'clan-tier-refusal');
    assert.equal(gateRefusal.ok, false); assert.equal(gateRefusal.requiredBuildingTier, 5);
    assert.deepEqual((await self(owner)).inventory, beforeGate.inventory);
    assert.equal(quantity(await self(owner), 'silver'), quantity(beforeGate, 'silver'));
    const outsiderBefore = await self(poor);
    assert(quantity(outsiderBefore, 'silver') >= recipes.get('weaponpartscraft').silverFee);
    for (const [id, qty] of Object.entries(recipes.get('weaponpartscraft').inputs)) assert(quantity(outsiderBefore, id) >= qty);
    assert.equal((await craft(poor, 'weaponpartscraft', 'clan-outsider')).ok, false);
    assert.deepEqual((await self(poor)).inventory, outsiderBefore.inventory);
    assert.equal(quantity(await self(poor), 'silver'), quantity(outsiderBefore, 'silver'));
    const workshopQuote = installed.state.bases.find(row => row.id === 'hydro2').runtime.moduleTiers.yard.nextUpgrade;
    const upgradedWorkshop = ok(await clanAction(owner, { action: 'upgradeModule', baseId: 'hydro2', socketId: 'yard', expectedFromTier: 1, requestId: 'workshop-tier2' }), 'workshop T2');
    assertPaid(beforeGate, upgradedWorkshop.self, workshopQuote.cost, 'workshop upgrade');
    const beforeBatches = await self(owner), recipe = recipes.get('weaponpartscraft');
    const storedBeforeBatches = copy(fixture.saves().kromkaClans.clans.building_clan.storage);
    let output = 0;
    for (let batch = 0; batch < 10; batch++) {
      // Supplies move from real clan custody in carry-safe batches. They were
      // observed at setup; no fixture edits add goods during the scenario.
      if (batch > 0) for (const [id, qty] of Object.entries(recipe.inputs))
        ok(await clanAction(owner, { action: 'withdraw', itemId: id, qty }), 'workshop supply withdrawal');
      const result = ok(await craft(owner, recipe.id, `workshop-batch-${batch}`), 'real workshop craft');
      assert.equal(result.fee, recipe.silverFee); output += result.output.qty;
      assert.equal(result.output.qty, batch < 9 ? recipe.output.qty : recipe.output.qty + 1);
      const replay = ok(await craft(owner, recipe.id, `workshop-batch-${batch}`), 'workshop craft replay');
      assert(replay.reused || replay.replay); assert.equal(quantity(replay.self, 'silver'), quantity(result.self, 'silver'));
      if (batch === 4) {
        assert.equal(fixture.saves().kromkaClans.bases.hydro2.benefitCredits['output:weaponParts'], .5);
        await stopAccounts(accounts); await h.startServer(); await h.connectAndJoin(owner);
        assert.equal(fixture.saves().kromkaClans.bases.hydro2.benefitCredits['output:weaponParts'], .5,
          'Restart lost accepted fractional workshop production');
        const replayAfterHalf = ok(await craft(owner, recipe.id, `workshop-batch-${batch}`), 'half-batch restart receipt');
        assert(replayAfterHalf.reused || replayAfterHalf.replay);
        assert.equal(quantity(replayAfterHalf.self, 'silver'), quantity(result.self, 'silver'));
      }
    }
    const afterBatches = await self(owner);
    assert.equal(output, 21); assert.equal(quantity(afterBatches, 'weaponParts') - quantity(beforeBatches, 'weaponParts'), 21);
    assertPaid(beforeBatches, afterBatches, { ...Object.fromEntries(Object.entries(recipe.inputs).map(([id, qty]) => [id, qty * 10])), silver: recipe.silverFee * 10 },
      'ten real workshop batches', storedBeforeBatches, fixture.saves().kromkaClans.clans.building_clan.storage);
    assert.equal(fixture.saves().kromkaClans.bases.hydro2.benefitCredits['output:weaponParts'], 0);
    const accepted = fixture.saves(), expectedMarks = accepted.accounts[ownerId].marks;
    const expectedFees = baseCatalog.tiers.slice(1).reduce((n, row) => n + row.upgradeCost.silver, 0)
      + allUpgradeCosts('personal', 'repair_bench').reduce((n, row) => n + row.silver, 0)
      + allUpgradeCosts('city', 'weapon_bench').reduce((n, row) => n + row.silver, 0)
      + allUpgradeCosts('clan', 'reinforced_gate').reduce((n, row) => n + row.silver, 0)
      + workshopQuote.cost.silver + recipes.get('weaponpartscraft').silverFee * 10;
    assert.equal(50000 - expectedMarks, expectedFees);
    assert.equal(accepted.monetaryLedger.sources['item-costs'].totals.burned, expectedFees);
    assert.equal(accepted.monetaryLedger.lastAudit.gap, 0);
    assert.equal(accepted.personalBases[ownerId].tier, 5);
    assert.equal(accepted.personalBases[ownerId].objects.find(row => row.id === object.id).buildingTier, 5);
    await stopAccounts(accounts);
    const repositioned = fixture.saves(), ownerState = fixture.rowFor(repositioned, owner).state;
    ownerState.currentLocationId = 'scrapTown'; ownerState.serverLocationContext = { locationId: 'scrapTown' };
    ownerState.player = { ...ownerState.player, x: fixture.spot.x, z: fixture.spot.z - 2 };
    fs.writeFileSync(file('saves.json'), JSON.stringify(repositioned));
    await h.startServer(); await h.connectAndJoin(owner);
    assert.equal(quantity(owner.join.self, 'silver'), expectedMarks);
    assert.equal((await baseState(owner)).tier, 5);
    const finalPlots = ok(await plotAction(owner, { action: 'state' }), 'restart city state');
    assert.equal(finalPlots.plots.find(row => row.plotId === fixture.plotId).buildingTier, 5);
    const finalClan = ok(await h.socketAck(owner.socket, 'requestKromkaClanState', {}), 'restart clan').state;
    assert.equal(finalClan.bases.find(row => row.id === 'hydro2').runtime.moduleTiers.gate_left.buildingTier, 5);
    assert.equal(finalClan.bases.find(row => row.id === 'hydro2').runtime.moduleTiers.yard.buildingTier, 2);
    assert.equal(fixture.saves().kromkaClans.bases.hydro2.benefitCredits['output:weaponParts'], 0);
    const replayedCraft = ok(await craft(owner, 'weaponpartscraft', 'workshop-batch-9'), 'restart workshop receipt');
    assert(replayedCraft.reused || replayedCraft.replay); assert.equal(quantity(replayedCraft.self, 'silver'), expectedMarks);
    assert.equal(quantity(replayedCraft.self, 'weaponParts'), quantity(afterBatches, 'weaponParts'));
    const replayAfterRestart = ok(await plotAction(owner, { action: 'upgrade', plotId: fixture.plotId, expectedFromTier: 1, requestId: 'city-1' }), 'restart receipt');
    assert(replayAfterRestart.replay || replayAfterRestart.reused); assert.equal(quantity(replayAfterRestart.self, 'silver'), expectedMarks);
    console.log(`Building upgrades network OK: /health and Socket.IO; main T1–T5 via real bag+warehouse, personal/city/clan T1–T5, ownership/manager/insufficient-money/stale-tier refusals, exact materials and ${expectedFees} marks burned once, replay+restart, legacy access/IDs preserved. Actual canonical clan workshop: missing-module/outsider/T1→T5 refusal before mutation, upgraded T2 ten batches→21 parts with60ore/50scrap/30marks once and durable fractional credit/receipts. Injected pre-journal failure retained all pending domain states, durable old head stayed unchanged, retry committed once.`);
  } finally {
    if (fixture) await stopAccounts(fixture.accounts); else await h.stopServer();
    fault?.restore(); h.cleanupSync();
  }
}

async function unityFixture() {
  const scope = process.argv.find(arg => arg.startsWith('--scope='))?.slice(8) || 'personal';
  assert(['personal', 'city', 'clan'].includes(scope));
  const fixture = await setupFixture({ unity: true, scope });
  await h.startServer();
  const directory = path.join(root, '.tmp', 'building-upgrades-unity'); fs.mkdirSync(directory, { recursive: true });
  const account = fixture.accounts.builder;
  const session = { baseUrl: h.baseUrl(), login: account.login, password: account.password, characterId: account.characterId,
    expectedLocationId: scope === 'city' ? 'scrapTown' : scope === 'clan' ? 'clanHydroNode2' : 'personalBase',
    scope, plotId: fixture.plotId, clanBaseId: 'hydro2', dataDir: h.DATA_DIR };
  fs.writeFileSync(path.join(directory, 'session.json'), JSON.stringify(session, null, 2));
  console.log(`Disposable Unity building fixture ready: ${path.join(directory, 'session.json')}`);
  await new Promise(() => {});
}

module.exports = { setupFixture, stopAccounts, personalAction, plotAction, clanAction, baseState, self };
if (require.main === module) (process.argv.includes('--unity-fixture') ? unityFixture() : runNetwork()).catch(error => {
  console.error(error); console.error(h.serverLogs().slice(-4000)); process.exitCode = 1; h.cleanupSync();
});
