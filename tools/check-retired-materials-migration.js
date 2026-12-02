'use strict';
const assert = require('node:assert/strict');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const vm = require('node:vm');
const migration = require('../src/server/retired-materials-migration');
const tiers = require('../src/server/kromka-tiers');
const market = require('../src/server/reward-market');
const plots = require('../src/server/crafting-plots');
const jobs = require('../src/server/base-jobs');
const bases = require('../src/server/personal-bases');
const worldFlows = require('../src/server/world-item-flows');
const opening = require('../src/server/item-custody-opening');
const weaponMods = require('../src/server/weapon-modifications');
const reservations = require('../src/server/procurement-reservations');
const { createKromkaStateStore } = require('../src/server/kromka-state-store');
const { loadWorldEconomy } = require('../src/server/world-economy');
const catalogs = tiers.readTieredCatalogs(path.join(__dirname, '../data'));
const economy = loadWorldEconomy(path.join(__dirname, '../data/kromka/economy.json'));
const baseCatalog = require('../data/kromka/base-building.json');
const modCatalog = require('../data/generated/kromka/weapon-modifications.json');
const now = 1792000000000, clone = value => structuredClone(value);
const serverSource = fs.readFileSync(path.join(__dirname, '../server.js'), 'utf8');
function production(name) {
  const start = serverSource.indexOf(`function ${name}(`), end = serverSource.indexOf('\n}', start);
  assert(start >= 0 && end > start, name); return serverSource.slice(start, end + 2);
}
const legacyPrices = new Map(Object.entries(require('../data/kromka/material-retirement-prices.json').legacyPricing));
let legacyPriceLoads = 0;
const startupContext = vm.createContext({ Object, Map, Number, path, retiredMaterialsMigration: migration,
  WORLD_ECONOMY: economy, normalizeCraftingPlotState: plots.normalizeCraftingPlotState,
  SERVER_FACTION_STORAGE_IDS: new Set(['uprava', 'free_artels', 'contour', 'tract_league', 'seconds', 'city']),
  BUNDLED_DATA_DIR: path.join(__dirname, '../data'), KROMKA_ITEMS_FILE: path.join(__dirname, '../data/kromka/items.json'),
  KROMKA_FIELD_RECIPES_FILE: path.join(__dirname, '../data/kromka/field-recipes.json'), KROMKA_TIERS_FILE: path.join(__dirname, '../data/kromka/tiers.json'),
  readJson: file => { legacyPriceLoads++; return JSON.parse(fs.readFileSync(file, 'utf8')); }, serverBaseItemId: id => String(id || '') });
Object.assign(startupContext, { SERVER_ITEM_IDS: new Set(catalogs.itemCatalog.items.map(row => row.id)),
  SERVER_ITEM_STACK_LIMITS: Object.fromEntries(catalogs.itemCatalog.items.map(row => [row.id, row.stackLimit])),
  clamp: (value, min, max) => Math.min(max, Math.max(min, value)) });
vm.runInContext(production('serverCanonicalFactionStorageId'), startupContext);
vm.runInContext(production('serverNormalizeStartupCraftingPlots'), startupContext);
for (const name of ['serverItemStackLimit', 'sanitizeServerInventorySnapshot', 'serverFactionStoragesFromState'])
  vm.runInContext(production(name), startupContext);
const normalizeLegacyPlots = input => startupContext.serverNormalizeStartupCraftingPlots(input);
const canonicalStorageFaction = startupContext.serverCanonicalFactionStorageId;
function fixture() {
  const inventory = { scrap: 100, ore: 200, water: 120, culinaryHerbs: 190, pistol: 1 };
  const state = { inventory, storage: { water: 100, culinaryHerbs: 190 }, factionStorages: { uprava: { water: 100, culinaryHerbs: 190 } },
    equipment: { weapon: 'gun-identity' }, currentLocationId: 'scrapTown', faction: 'scrap',
    itemRuntime: { 'gun-identity': { id: 'gun-identity', baseId: 'pistol', condition: 73, loaded: 4,
      weaponMods: { barrel: 'barrel_suppressor' } } }, weaponModificationRefunds: { scrap: 4, water: 2 },
    scenery: [{ id: 'water', qty: 55 }], water: 90 };
  const book = { orders: {
    oldBuy: { id: 'oldBuy', ownerCharacterId: 'hero', side: 'buy', itemId: 'water', price: 10, qty: 9, escrow: 17 },
    oldSell: { id: 'oldSell', ownerCharacterId: 'hero', side: 'sell', itemId: 'scrap', price: 4, qty: 8, records: [], expiresAt: now + 1000 },
    kept: { id: 'kept', ownerCharacterId: 'other', side: 'buy', itemId: 'ore', price: 3, qty: 4, escrow: 12 }
  }, shelves: { hero: { silver: 5, items: [{ itemId: 'water', qty: 3, reason: 'purchased', at: now - 1, condition: 45 }], sales: 0 } },
  metrics: { issued: 11, burned: 13, transferred: 0 } };
  const marketBook = market.normalizeState({}, economy.blackMarket, now);
  marketBook.stock = { water: [{ qty: 5, c: 100, t: now - 2, source: 'old' }], culinaryHerbs: [{ qty: 7, c: 100, t: now - 3, source: 'current' }],
    scrap: [{ qty: 2, c: 100, t: now - 1, source: 'old' }] };
  marketBook.supplyReserve = { water: 23, scrap: 19, culinaryHerbs: 11, ore: 13 };
  const holds = reservations.copy(undefined, now - 1);
  reservations.add(holds, 'water', 2, 7, 7, now - 1, 10000);
  reservations.add(holds, 'pistolT5', 1, 1000, 1000, now - 1, 10000);
  marketBook.procurementReservations = reservations.normalize(holds, marketBook.treasury);
  marketBook.receipts = { frozenPaid: { eventId: 'frozenPaid', awards: [{ id: 'hero', marks: 6, bonusLoot: { loot: [{ id: 'water', qty: 3 }] } }] } };
  const saves = { characters: { account: { hero: { state } } }, markets: { migratedAt: 1, books: { settlement: book }, legacyShelves: {} },
    accounts: { account: { marks: 200, blue: 7 } }, blackMarket: marketBook,
    personalBases: { account: { accountId: 'account', tier: 1, rights: { granted: true, outcomeId: 'official', questId: 'personal_aktov_air_rights', grantedAt: now - 1000 },
      inventory: { water: 4, scrap: 9 }, objects: [{ id: 'oldbench', typeId: 'medical_bench', x: 0, z: 0, rotation: 0 }],
      jobs: [{ id: 'paid-filter', typeId: 'filters', startedAt: now - 1000, completesAt: now + 1000, claimed: false },
        { id: 'claimed-filter', typeId: 'filters', startedAt: now - 3000, completesAt: now - 1000, claimed: true }], residents: [], permissions: {} } },
    kromkaClans: { clans: { clan: { id: 'clan', storage: { water: 2, scrap: 4, silver: 8 } } } },
    activityRewardGroups: { done: { eventId: 'done', awards: { hero: { id: 'hero', paidAt: now - 2, bonusLoot: { loot: [{ id: 'water', qty: 99 }], itemRuntimeRecords: {} } } } },
      pending: { eventId: 'pending', awards: { hero: { id: 'hero', paidAt: 0, bonusLoot: { loot: [{ id: 'water', qty: 3 }, { id: 'scrap', qty: 2 }], itemRuntimeRecords: {}, itemConditions: {} } } } } },
    groundDrops: { room: [{ id: 'drop-id', itemId: 'scrap', qty: 3, createdAt: now - 100 }] },
    lootBags: { room: [{ id: 'bag-id', loot: [{ id: 'water', qty: 2 }], expiresAt: now + 100000, itemRuntimeRecords: {} }] },
    craftingPlots: { plots: {
      legacy: { id: 'legacy', station: 'weapon_bench', stationOwner: { characterId: 'hero', name: 'Hero' }, stationCost: { scrap: 20, weaponParts: 2 } },
      frozen: { id: 'frozen', station: 'weapon_bench', stationOwner: { characterId: 'hero', name: 'Hero' }, stationCost: { scrap: 100 },
        stationRefund: { version: 1, amount: 333, generation: 'already-frozen', source: 'builtAuthored', prices: { scrap: 3 } },
        stationUpgradeRefunds: [{ version: 1, amount: 44, generation: 'already-upgraded', source: 'builtAuthored', prices: { scrap: 3 } }] }
    }, payouts: { hero: 77 }, metrics: { issued: 77, burned: 0, transferred: 0 } } };
  const world = { sites: { mine: { id: 'mine', stockpile: { water: .5, scrap: 2, silver: 10 }, output: { water: 1 }, water: 12 } }, parties: {},
    itemFlowMetrics: worldFlows.record(null, { source: 'fixture', opening: [{ id: 'water', qty: '.5'.replace('.', '0.') }, { id: 'scrap', qty: 2 }] }).state };
  const ecology = { lairs: { den: { loot: [{ id: 'scrap', qty: 1 }], itemRuntimeRecords: {}, lootClaimed: false } } };
  saves.itemCustodyOpening = opening.capture(undefined, { saves, world, dangerEcology: ecology, now,
    isItem: () => true, baseIdOf: (id, record) => record?.baseId || id });
  return { saves, world, ecology };
}
const input = fixture(), untouched = clone(input);
const result = migration.stageMigration({ ...input, catalog: catalogs.itemCatalog, plotConfig: economy.plots,
  normalizeLegacyPlots, canonicalStorageFaction, weaponModLegacyCosts: modCatalog.legacyCosts, now });
assert.equal(legacyPriceLoads, 1, 'Legacy refund prices must be loaded only for missing snapshots');
assert.equal(result.changed, true); assert.deepEqual(input, untouched, 'Migration changed accepted COW source');
assert.notEqual(result.saves.blackMarket, input.saves.blackMarket);
const state = result.saves.characters.account.hero.state;
assert.equal(state.inventory.water, undefined); assert.equal(state.inventory.scrap, undefined);
assert.equal(state.inventory.ore, 250); assert.equal(state.inventory.culinaryHerbs, 200);
const shelf = result.saves.markets.books.settlement.shelves.hero;
assert.equal(shelf.silver, 22, 'Returned promised price*qty instead of actual escrow');
assert.equal(result.saves.markets.books.settlement.orders.oldBuy, undefined);
assert.equal(result.saves.markets.books.settlement.orders.oldSell, undefined);
assert.deepEqual(result.saves.markets.books.settlement.orders.kept, input.saves.markets.books.settlement.orders.kept);
assert.equal(result.saves.markets.books.settlement.metrics.issued, 11);
assert.equal(result.saves.markets.books.settlement.metrics.burned, 13);
assert.equal(result.saves.markets.books.settlement.metrics.transferred, 17);
assert.deepEqual(result.saves.accounts, input.saves.accounts);
assert.deepEqual(result.saves.blackMarket.supplyReserve, { culinaryHerbs: 34, ore: 32 }, 'Reserve marks were multiplied by the physical conversion ratio');
assert.equal(Object.values(result.saves.blackMarket.supplyReserve).reduce((a, b) => a + b, 0),
  Object.values(input.saves.blackMarket.supplyReserve).reduce((a, b) => a + b, 0));
assert.equal(result.saves.blackMarket.treasury, input.saves.blackMarket.treasury, 'Removing a procurement permission issued or destroyed treasury marks');
assert.equal(reservations.total(result.saves.blackMarket.procurementReservations), reservations.total(input.saves.blackMarket.procurementReservations) - 14);
assert.deepEqual(result.saves.blackMarket.procurementReservations.byItem.pistolT5, input.saves.blackMarket.procurementReservations.byItem.pistolT5);
assert.deepEqual(reservations.normalize(result.saves.blackMarket.procurementReservations, result.saves.blackMarket.treasury), result.saves.blackMarket.procurementReservations);
assert.equal(shelf.items.filter(row => row.itemId === 'ore').reduce((n, row) => n + row.qty, 0), 58);
assert.equal(shelf.items.filter(row => row.itemId === 'culinaryHerbs').reduce((n, row) => n + row.qty, 0), 426);
assert.deepEqual(state.storage, state.factionStorages.uprava, 'Storage projection drifted from its physical owner');
assert.equal(state.currentLocationId, 'scrapTown'); assert.equal(state.faction, 'scrap'); assert.equal(state.water, 90);
assert.deepEqual(state.scenery, input.saves.characters.account.hero.state.scenery);
assert.equal(result.world.sites.mine.water, 12); assert.equal(result.world.sites.mine.stockpile.culinaryHerbs, 1);
assert.equal(result.world.sites.mine.stockpile.ore, 2);
assert.deepEqual(result.saves.itemCustodyOpening, input.saves.itemCustodyOpening);
assert.deepEqual(result.saves.blackMarket.receipts, input.saves.blackMarket.receipts);
assert.deepEqual(result.saves.activityRewardGroups.done, input.saves.activityRewardGroups.done);
assert.equal(result.saves.activityRewardGroups.pending.awards.hero.bonusLoot.loot[0].id, 'culinaryHerbs');
assert.equal(result.saves.activityRewardGroups.pending.awards.hero.bonusLoot.loot[0].qty, 6);
assert.equal(state.itemRuntime['gun-identity'].id, 'gun-identity'); assert.equal(state.itemRuntime['gun-identity'].condition, 73);
assert.equal(state.itemRuntime['gun-identity'].loaded, 4);
assert.deepEqual(state.weaponModificationRefunds, { ore: 4, culinaryHerbs: 4 });
assert.deepEqual(state.itemRuntime['gun-identity'].weaponModPaidCosts.barrel_suppressor, modCatalog.legacyCosts.barrel_suppressor);
assert.equal(result.saves.craftingPlots.plots.frozen.stationRefund.amount, 333);
assert.equal(result.saves.craftingPlots.plots.frozen.stationUpgradeRefunds[0].amount, 44);
assert.equal(result.saves.craftingPlots.payouts.hero, 77);
assert.equal(result.saves.craftingPlots.plots.legacy.stationRefund.amount,
  Math.floor((20 * 3 + 2 * legacyPrices.get('weaponParts')) * economy.plots.stationRefundPct));
const base = bases.sanitizePersonalBase(result.saves.personalBases.account, 'account', baseCatalog, now);
assert.deepEqual(base.objects[0].paidMaterials, { ore: 12, medicine: 8, chemicals: 4 });
const paid = base.jobs.find(row => row.id === 'paid-filter');
assert.equal(paid.completesAt, now + 1000); assert.equal(paid.typeId, 'filters');
assert.equal(jobs.claimBaseJob(base, paid.id, { jobs: [] }, now).ok, false);
assert.deepEqual(jobs.claimBaseJob(base, paid.id, { jobs: [] }, now + 1000).output, { culinaryHerbs: 8 });
assert.equal(jobs.claimBaseJob(base, paid.id, baseCatalog, now + 1000).ok, false);
assert.equal(result.saves.personalBases.account.jobs.find(row => row.id === 'claimed-filter').retiredMaterialOutput, undefined);
const restarted = migration.stageMigration({ saves: JSON.parse(JSON.stringify(result.saves)), world: result.world, ecology: result.ecology,
  catalog: catalogs.itemCatalog, plotConfig: economy.plots, weaponModLegacyCosts: modCatalog.legacyCosts, now: now + 1000 });
assert.equal(restarted.changed, false); assert.deepEqual(restarted.saves.blackMarket.itemFlows, result.saves.blackMarket.itemFlows);
assert.deepEqual(restarted.saves.blackMarket.supplyReserve, { culinaryHerbs: 34, ore: 32 });
assert.equal(result.saves.blackMarket.itemFlows.byItem.water.destroyed, 239);
assert.equal(result.world.itemFlowMetrics.byItem.water.destroyed, '0.5');
assert.deepEqual(result.saves.worldItemFlowHead, worldFlows.snapshot(result.world.itemFlowMetrics));
const durableCases = [{ name: 'initial', before: input, after: result }];

{
  const raw = { characters: { u: { hero: { state: { inventory: { water: 1, scrap: 1, ammoParts: 2 } } } } } };
  const changed = migration.stageMigration({ saves: raw, catalog: catalogs.itemCatalog, now });
  const state = changed.saves.characters.u.hero.state;
  assert.equal(changed.receipt.version, 2); assert.equal(changed.receipt.previous, undefined);
  assert.equal(state.inventory.culinaryHerbs, 2);
  assert.equal((state.inventory.ore || 0) + (changed.saves.market?.shelves.hero?.items || [])
    .filter(row => row.itemId === 'ore').reduce((sum, row) => sum + row.qty, 0), 1);
  assert.equal((state.inventory.wood || 0) + (changed.saves.market?.shelves.hero?.items || [])
    .filter(row => row.itemId === 'wood').reduce((sum, row) => sum + row.qty, 0), 2);
  for (const id of ['water', 'scrap', 'ammoParts']) assert.equal(state.inventory[id], undefined);
}

{
  const old = { characters: { u: { hero: { state: { inventory: {},
    factionStorages: { uprava: { water: 60 }, old_klim: { water: 60 } } } } } } };
  const converted = migration.stageMigration({ saves: old, catalog: catalogs.itemCatalog, canonicalStorageFaction, now });
  const storage = converted.saves.characters.u.hero.state.factionStorages;
  assert.deepEqual(Object.keys(storage), ['uprava', 'old_klim'], 'Faction identifiers were renamed');
  assert.deepEqual(storage, { uprava: { culinaryHerbs: 120 }, old_klim: { culinaryHerbs: 80 } });
  assert.equal(converted.saves.market.shelves.hero.items[0].qty, 40, 'Alias stack overflow was lost before native join');
  assert.deepEqual(clone(startupContext.serverFactionStoragesFromState(converted.saves.characters.u.hero.state).uprava),
    [{ id: 'culinaryHerbs', qty: 200 }], 'Native join clipped migrated alias goods');
  const v1 = { retiredMaterialsMigration: { version: 1, mapping: migration.MAPPINGS[1], completedAt: now },
    characters: { u: { hero: { state: { inventory: {}, factionStorages: {
      uprava: { culinaryHerbs: 120 }, old_klim: { culinaryHerbs: 120 } } } } } } };
  const rescued = migration.stageMigration({ saves: v1, catalog: catalogs.itemCatalog, canonicalStorageFaction, now: now + 1 });
  assert.equal(rescued.saves.market.shelves.hero.items[0].qty, 40, 'V1 alias overflow was not preserved during V2 upgrade');
  assert.deepEqual(clone(startupContext.serverFactionStoragesFromState(rescued.saves.characters.u.hero.state).uprava),
    [{ id: 'culinaryHerbs', qty: 200 }]);
  assert.equal(rescued.saves.blackMarket.itemFlows.byItem.water, undefined, 'Rescuing owned overflow reran V1 conversion');
}

{
  const legacy = { saves: clone(result.saves), world: clone(result.world), ecology: clone(result.ecology) };
  legacy.saves.retiredMaterialsMigration = { ...clone(result.receipt), version: 1, mapping: migration.MAPPINGS[1] };
  delete legacy.saves.retiredMaterialsMigration.quantities.ammoParts;
  const priorReceipt = clone(legacy.saves.retiredMaterialsMigration);
  const state = legacy.saves.characters.account.hero.state;
  state.inventory = { ammoParts: 200, wood: 40, ammo9: 9, pistol: 1 };
  state.storage = { ammoParts: 98 };
  state.factionStorages = { uprava: { ammoParts: 100, wood: 50 }, old_klim: { ammoParts: 100, wood: 50 } };
  state.weaponModificationRefunds = { ammoParts: 6, wood: 1 };
  state.itemRuntime['gun-identity'].weaponModPaidCosts = { barrel_suppressor: { metalBar: 3 } };
  const marketBook = legacy.saves.markets.books.settlement;
  marketBook.orders.ammoBuy = { id: 'ammoBuy', ownerCharacterId: 'hero', side: 'buy', itemId: 'ammoParts', qty: 40, price: 8, escrow: 9 };
  marketBook.orders.ammoSell = { id: 'ammoSell', ownerCharacterId: 'hero', side: 'sell', itemId: 'ammoParts', qty: 4, price: 4, records: [] };
  marketBook.shelves.hero.items.push({ itemId: 'ammoParts', qty: 5, at: now, reason: 'purchased' });
  legacy.saves.blackMarket.stock.ammoParts = [{ qty: 3, c: 100, t: now, source: 'old' }];
  legacy.saves.blackMarket.supplyReserve.ammoParts = 17; legacy.saves.blackMarket.supplyReserve.wood = 5;
  legacy.saves.personalBases.account.inventory.ammoParts = 4;
  const paidBase = legacy.saves.personalBases.account;
  paidBase.objects.push({ id: 'new-structure', typeId: 'wall_scrap', paidMaterials: { metalBar: 3 } });
  paidBase.jobs[0].retiredMaterialOutput.version = 1;
  paidBase.jobs.push({ id: 'new-filters', typeId: 'filters', startedAt: now - 1, completesAt: now, claimed: false });
  legacy.saves.kromkaClans.clans.clan.storage.ammoParts = 6;
  legacy.saves.activityRewardGroups.pending.awards.hero.bonusLoot.loot.push({ id: 'ammoParts', qty: 2 });
  legacy.saves.groundDrops.room.push({ id: 'ammo-drop', itemId: 'ammoParts', qty: 7, createdAt: now });
  legacy.saves.lootBags.room.push({ id: 'ammo-bag', loot: [{ id: 'ammoParts', qty: 8 }], expiresAt: now + 100000, itemRuntimeRecords: {} });
  legacy.ecology.lairs.den.loot.push({ id: 'ammoParts', qty: 9 });
  legacy.world.sites.mine.stockpile.ammoParts = .25;
  legacy.world.itemFlowMetrics = worldFlows.record(legacy.world.itemFlowMetrics, { source: 'legacy-ammo', opening: [{ id: 'ammoParts', qty: '.25'.replace('.', '0.') }] }).state;
  const before = clone(legacy), loads = legacyPriceLoads;
  const upgraded = migration.stageMigration({ ...legacy, catalog: catalogs.itemCatalog, plotConfig: economy.plots,
    normalizeLegacyPlots, canonicalStorageFaction, weaponModLegacyCosts: modCatalog.legacyCosts, now: now + 1 });
  assert.deepEqual(legacy, before, 'V1→V2 changed an uncommitted owner');
  assert.equal(upgraded.receipt.version, 2); assert.deepEqual(upgraded.receipt.previous, priorReceipt);
  assert.equal(legacyPriceLoads, loads, 'V1→V2 revalued existing paid stations');
  assert.equal(upgraded.receipt.details.frozenJobs + upgraded.receipt.details.frozenObjects + upgraded.receipt.details.frozenPlots, 0);
  const after = upgraded.saves.characters.account.hero.state, ownerShelf = upgraded.saves.markets.books.settlement.shelves.hero;
  const wood = catalogs.itemCatalog.items.find(row => row.id === 'wood');
  const retainedWood = Math.floor((200 * .18 + 40 * wood.weight) / wood.weight + 1e-9);
  assert.equal(after.inventory.wood, retainedWood, 'Heavier wood violated the accepted carried weight');
  assert.equal(after.inventory.ammo9, 9); assert.equal(after.inventory.pistol, 1);
  assert.deepEqual(after.factionStorages, { uprava: { wood: 150 }, old_klim: { wood: 100 } });
  assert.deepEqual(clone(startupContext.serverFactionStoragesFromState(after).uprava), [{ id: 'wood', qty: 250 }]);
  const woodShelf = ownerShelf.items.filter(row => row.itemId === 'wood').reduce((sum, row) => sum + row.qty, 0);
  assert.equal(woodShelf, 50 + 240 - retainedWood + 5 + 4, 'Carry/alias/sell escrow overflow was lost or duplicated');
  assert.equal(ownerShelf.silver, 31, 'Ammo order returned its promised total rather than actual 9-mark escrow');
  assert.deepEqual(upgraded.saves.blackMarket.supplyReserve, { culinaryHerbs: 34, ore: 32, wood: 22 });
  assert.deepEqual(after.weaponModificationRefunds, { wood: 7 });
  assert.deepEqual(after.itemRuntime['gun-identity'].weaponModPaidCosts, { barrel_suppressor: { metalBar: 3 } });
  assert.deepEqual(upgraded.saves.personalBases.account.objects.at(-1).paidMaterials, { metalBar: 3 });
  assert.equal(upgraded.saves.personalBases.account.jobs.at(-1).retiredMaterialOutput, undefined, 'New paid work inherited an old output');
  const normalized = bases.sanitizePersonalBase(upgraded.saves.personalBases.account, 'account', baseCatalog, now + 1000);
  assert.equal(normalized.jobs[0].retiredMaterialOutput.version, 1);
  assert.deepEqual(jobs.claimBaseJob(normalized, normalized.jobs[0].id, baseCatalog, now + 1000).output, { culinaryHerbs: 8 });
  assert.deepEqual(jobs.claimBaseJob(normalized, 'new-filters', baseCatalog, now + 1000).output,
    baseCatalog.jobs.find(row => row.id === 'filters').output, 'New work used a pre-retirement profile');
  assert.deepEqual(upgraded.saves.craftingPlots, legacy.saves.craftingPlots);
  assert.equal(upgraded.saves.blackMarket.itemFlows.byItem.water.destroyed, result.saves.blackMarket.itemFlows.byItem.water.destroyed);
  assert.equal(upgraded.saves.blackMarket.itemFlows.byItem.scrap.destroyed, result.saves.blackMarket.itemFlows.byItem.scrap.destroyed);
  assert.equal(upgraded.saves.blackMarket.itemFlows.byItem.ammoParts.destroyed, 448);
  assert.equal(upgraded.world.itemFlowMetrics.byItem.ammoParts.destroyed, '0.25');
  assert.equal(upgraded.world.sites.mine.stockpile.wood, .25);
  assert.deepEqual(upgraded.saves.accounts, legacy.saves.accounts);
  assert.equal(migration.stageMigration({ saves: clone(upgraded.saves), world: upgraded.world, ecology: upgraded.ecology,
    catalog: catalogs.itemCatalog, now: now + 2 }).changed, false);
  durableCases.push({ name: 'v1-v2', before: legacy, after: upgraded });
}

for (const reverseKeys of [false, true]) {
  const raw = fixture();
  const entries = [['scrap', 0.10000000000000002], ['ore', 0.2], ['ammoParts', 1e-21], ['wood', 1],
    ['water', '1.00000000000000001']];
  raw.world.sites.mine.stockpile = Object.fromEntries(reverseKeys ? entries.reverse() : entries);
  const before = clone(raw), converted = migration.stageMigration({ ...raw, catalog: catalogs.itemCatalog,
    plotConfig: economy.plots, normalizeLegacyPlots, canonicalStorageFaction,
    weaponModLegacyCosts: modCatalog.legacyCosts, now });
  assert.deepEqual(raw, before, 'Fractional conversion mutated an uncommitted source');
  const stock = converted.world.sites.mine.stockpile;
  assert.equal(stock.ore, '0.30000000000000002', 'Merged world stock lost decimal precision');
  assert.equal(stock.wood, '1.000000000000000000001', 'Small converted world stock disappeared');
  assert.equal(stock.culinaryHerbs, '2.00000000000000002', 'Conversion multiplier rounded world stock');
  const roundTrip = JSON.parse(JSON.stringify(converted));
  assert.deepEqual(roundTrip.world.sites.mine.stockpile, stock);
  assert.equal(migration.stageMigration({ saves: roundTrip.saves, world: roundTrip.world,
    ecology: roundTrip.ecology, catalog: catalogs.itemCatalog, now: now + 1 }).changed, false);
  const custody = opening.capture(undefined, { saves: converted.saves, world: converted.world,
    dangerEcology: converted.ecology, now, isItem: () => true });
  const prior = opening.capture(undefined, { saves: raw.saves, world: raw.world,
    dangerEcology: raw.ecology, now, isItem: () => true });
  for (const [oldId, to] of Object.entries(migration.REPLACEMENTS)) {
    const expected = to.qty === 2 ? worldFlows.add(prior.byItem[oldId], prior.byItem[oldId]) : prior.byItem[oldId];
    assert.equal(worldFlows.subtract(custody.byItem[to.id], prior.byItem[to.id] || '0'), expected);
  }
  durableCases.push({ name: `fractional-${reverseKeys ? 'target-first' : 'legacy-first'}`, before, after: converted });
}

{
  const saved = { characters: { u: { hero: { state: { inventory: {}, storage: { water: 119, culinaryHerbs: 190 },
    factionStorages: { uprava: { water: 120, culinaryHerbs: 190 } } } } } } };
  const before = clone(saved), migrated = migration.stageMigration({ saves: saved, catalog: catalogs.itemCatalog, now });
  assert.deepEqual(saved, before);
  const state = migrated.saves.characters.u.hero.state;
  assert.deepEqual(state.factionStorages.uprava, { culinaryHerbs: 200 });
  assert.deepEqual(state.storage, { culinaryHerbs: 200 });
  assert.equal(migrated.saves.market.shelves.hero.items.reduce((sum, row) => sum + row.qty, 0), 230,
    'Stale storage projection created a second physical overflow entitlement');
  assert.equal(migrated.saves.blackMarket.itemFlows.byItem.water.destroyed, 120);
  assert.equal(migration.stageMigration({ saves: clone(migrated.saves), catalog: catalogs.itemCatalog, now: now + 1 }).changed, false);
}

{
  const startup = serverSource.match(/\r?\n\{\r?\n  \/\/ Convert physical custody and paid entitlements[\s\S]*?\r?\n\}/)?.[0];
  assert(startup, 'Actual retirement startup block');
  const live = clone(input.saves); let disk = clone(input.saves), fail = true;
  const context = vm.createContext({ ...startupContext, savesDb: live, KROMKA_ITEM_CATALOG: catalogs.itemCatalog,
    WASTELAND_SIM_FILE: 'fixture-world', DANGER_ECOLOGY_STATE_FILE: 'fixture-ecology', Date: { now: () => now },
    readJson: file => file === 'fixture-world' ? clone(input.world) : file === 'fixture-ecology' ? clone(input.ecology)
      : JSON.parse(fs.readFileSync(file, 'utf8')),
    KROMKA_STATE_STORE: { commit: transaction => {
      if (fail) throw new Error('Injected startup pre-journal failure');
      disk = clone(transaction.saves);
      assert.deepEqual(clone(transaction.world), result.world); assert.deepEqual(clone(transaction.dangerEcology), result.ecology);
    }, needsRecovery: () => false } });
  vm.runInContext(production('serverNormalizeStartupCraftingPlots'), context);
  assert.throws(() => vm.runInContext(startup, context), /pre-journal failure/);
  assert.deepEqual(live, input.saves, 'Production startup published unaccepted migration state');
  assert.deepEqual(disk, input.saves);
  fail = false; vm.runInContext(startup, context);
  assert.deepEqual(live, result.saves); assert.deepEqual(disk, result.saves);
  const loads = legacyPriceLoads; vm.runInContext(startup, context);
  assert.equal(legacyPriceLoads, loads, 'Receipt replay reloaded legacy prices');
}

{
  const profile = { slots: [{ id: 'barrel' }], modifications: [{ id: 'paid', slot: 'barrel', cost: { metalBar: 1 } }],
    legacy: {}, weapons: [{ id: 'pistol', placements: {}, slots: { barrel: [] } }] };
  const mods = weaponMods.createWeaponModifications(profile);
  assert.deepEqual(mods.migrate({ barrel: 'paid' }, 'pistol', { paidCosts: { paid: { ore: 3 } } }).refund, { ore: 3 });
  assert.deepEqual(mods.migrate({ barrel: 'paid' }, 'pistol', { paidCosts: { paid: { metalBar: 1 } } }).refund, { metalBar: 1 });
  assert.deepEqual(mods.migrate({}, 'pistol', { paidCosts: { paid: { ore: 3 } } }).refund, {});
  const context = vm.createContext({ Object, Set, Number, RangeError, retiredMaterialsMigration: migration,
    KROMKA_ITEM_INDEXES: { byId: { ore: {}, culinaryHerbs: {}, metalBar: {}, wood: {} } },
    serverBaseItemId: id => id, SERVER_PHYSICAL_WEAPON_MODS: mods });
  for (const name of ['serverWeaponModRefundMap', 'migrateSavedPhysicalWeaponMods']) vm.runInContext(production(name), context);
  const old = { inventory: { unique: 1 }, itemRuntime: { unique: { id: 'unique', baseId: 'pistol', condition: 61, loaded: 4,
    weaponMods: { barrel: 'paid' }, weaponModPaidCosts: { paid: { scrap: 3, water: 2, ammoParts: 4 } }, weaponModCostVersion: 1 } },
    weaponModificationRefunds: { ore: 2 } };
  context.migrateSavedPhysicalWeaponMods(old);
  assert.deepEqual(clone(old.weaponModificationRefunds), { ore: 5, culinaryHerbs: 4, wood: 4 });
  assert.deepEqual(Object.keys(old.itemRuntime.unique.weaponMods), []);
  assert.equal(old.itemRuntime.unique.loaded, 4); assert.equal(old.itemRuntime.unique.condition, 61);
  assert.deepEqual(Object.keys(old.itemRuntime.unique.weaponModPaidCosts), []);
  const accepted = clone(old); context.migrateSavedPhysicalWeaponMods(old); assert.deepEqual(clone(old), accepted, 'Production refund hook replayed its entitlement');
  const future = { inventory: { unique: 1 }, itemRuntime: { unique: { baseId: 'pistol', weaponMods: { barrel: 'paid' },
    weaponModPaidCosts: { paid: { metalBar: 1 } }, weaponModCostVersion: 1 } } };
  context.migrateSavedPhysicalWeaponMods(future);
  assert.deepEqual(clone(future.weaponModificationRefunds), { metalBar: 1 }, 'Future paid mod inherited legacy material entitlement');
}
{
  const invalid = fixture(); invalid.saves.characters.account.hero.state.inventory.water = Number.MAX_SAFE_INTEGER;
  const before = clone(invalid);
  assert.throws(() => migration.stageMigration({ ...invalid, catalog: catalogs.itemCatalog, now }), /(?:retired material|safe integer overflow)/);
  assert.deepEqual(invalid, before);
}
for (const testCase of durableCases) for (const fault of ['beforeJournal', 'afterJournal', 'beforeWorld', 'beforeSaves']) {
  const dir = fs.mkdtempSync(path.join(os.tmpdir(), 'roa-material-retirement-'));
  const files = { journalFile: path.join(dir, 'intent.json'), usersFile: path.join(dir, 'users.json'),
    savesFile: path.join(dir, 'saves.json'), worldFile: path.join(dir, 'world.json'), dangerEcologyFile: path.join(dir, 'ecology.json') };
  try {
    for (const [file, value] of [[files.savesFile, testCase.before.saves], [files.worldFile, testCase.before.world], [files.dangerEcologyFile, testCase.before.ecology]]) fs.writeFileSync(file, JSON.stringify(value));
    let inject = true;
    const writer = (file, value) => {
      if (inject && (fault === 'beforeJournal' && file === files.journalFile || fault === 'beforeWorld' && file === files.worldFile || fault === 'beforeSaves' && file === files.savesFile)) { inject = false; throw new Error(fault); }
      fs.writeFileSync(file, JSON.stringify(value));
      if (inject && fault === 'afterJournal' && file === files.journalFile) { inject = false; throw new Error(fault); }
    };
    const store = createKromkaStateStore({ fs, writeJsonAtomic: writer, ...files, durableIntent: true });
    const commit = () => store.commit({ saves: testCase.after.saves, world: testCase.after.world, dangerEcology: testCase.after.ecology }, 'retired-materials-v2');
    if (fault === 'beforeJournal') { assert.throws(commit, /beforeJournal/); assert.deepEqual(JSON.parse(fs.readFileSync(files.savesFile)), testCase.before.saves); commit(); }
    else { commit(); assert.equal(store.needsRecovery(), true); }
    const recover = createKromkaStateStore({ fs, writeJsonAtomic: writer, ...files, durableIntent: true }); recover.recover();
    const saved = JSON.parse(fs.readFileSync(files.savesFile)), external = JSON.parse(fs.readFileSync(files.worldFile));
    assert.deepEqual(saved, testCase.after.saves); assert.deepEqual(external, testCase.after.world);
    assert.equal(migration.stageMigration({ saves: saved, world: external, ecology: testCase.after.ecology, catalog: catalogs.itemCatalog, now: now + 1000 }).changed, false);
    assert.equal(saved.markets.books.settlement.shelves.hero.silver, testCase.after.saves.markets.books.settlement.shelves.hero.silver);
  } finally {
    for (const file of Object.values(files)) if (fs.existsSync(file)) fs.unlinkSync(file);
    fs.rmdirSync(dir);
  }
}
console.log('Retired material migration V2 OK: fresh and V1→V2 physical conversion, actual canonical alias join/overflow, heavier wood carry, exact escrow/reserve marks, old and new paid rights, COW/immutable proofs, decimal world bridge and both paths × four joint fault/restart cases once.');
