#!/usr/bin/env node
'use strict';

// Real world adapter and joint state journal. An older saved world can lack a
// newly authored site; its finite stock is opening only once, not production.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const rewardMarket = require('../src/server/reward-market');
const worldSiteItemOpening = require('../src/server/world-site-item-opening');
const worldItemFlows = require('../src/server/world-item-flows');
const worldItemMarketBridge = require('../src/server/world-item-market-bridge');
const monetaryLedger = require('../src/server/monetary-ledger');
const { createWastelandSimulation } = require('../src/server/wasteland-sim');
const { loadWorldEconomy } = require('../src/server/world-economy');
const { createRuntime } = require('./check-world-economic-mutation');
const { readTieredCatalogs } = require('../src/server/kromka-tiers');
const items = readTieredCatalogs(path.join(__dirname, '../data')).itemCatalog.items;
const globalMap = require('../data/global-map.json');
const authoredEconomy = loadWorldEconomy(path.join(__dirname, '../data/kromka/economy.json'));
const source = fs.readFileSync(path.join(__dirname, '../server.js'), 'utf8');
const clone = value => structuredClone(value);

function production(name) {
  const start = source.indexOf(`function ${name}(`), end = source.indexOf('\n}', start);
  assert(start >= 0 && end > start, `Missing production adapter ${name}`);
  return source.slice(start, end + 2);
}

function fixture() {
  const r = createRuntime(), c = r.context;
  // createRuntime adds an administrative test site after world normalization;
  // account for that fixture site before modelling an authored-map restart.
  r.world.siteItemOpening = worldSiteItemOpening.capture(r.world.siteItemOpening, r.world.sites);
  r.sim.save(true);
  const book = rewardMarket.normalizeState({}, c.WORLD_ECONOMY.blackMarket, Date.now());
  book.treasury = 0;
  rewardMarket.attachCatalog(book, items);
  r.savesDb.blackMarket = book;
  c.rewardMarket = rewardMarket;
  c.worldSiteItemOpening = worldSiteItemOpening;
  c.serverBlackMarketStore = () => r.savesDb.blackMarket;
  c.serverMarkBlackMarketDirty = () => {};
  vm.runInContext(production('serverRecordItemFlow'), c);
  vm.runInContext(production('serverSyncWorldSiteItemOpening'), c);
  r.savesDb.monetaryLedger = monetaryLedger.initialize(c.serverMonetaryCustody(),
    c.serverMonetaryCounterSources(), Date.now());
  c.persistSaves({ audit: true });
  r.writes.length = 0;
  const activate = () => c.serverRunWorldEconomicMutation([], () => c.serverSyncWorldSiteItemOpening());
  const flow = (sku, field) => Number(r.read('saves').blackMarket.itemFlows.byItem?.[sku]?.[field] || 0);
  return { ...r, c, activate, flow, book };
}

function openingOnceAndConsumedStock() {
  const r = fixture();
  try {
    assert.equal(r.world.sites.settlement.stockpile.water, 18);
    assert.equal(r.world.siteItemOpening.totals.water > 0, true);
    const expected = clone(r.world.siteItemOpening.totals);
    const money = clone(r.read('saves').monetaryLedger.totals);
    const before = r.store.metrics().commits;
    assert.equal(r.activate(), true);
    assert.equal(r.store.metrics().commits, before + 1);
    assert.deepEqual(r.writes.map(row => row.component), ['journal', 'world', 'saves']);
    for (const [sku, qty] of Object.entries(expected)) assert.equal(r.flow(sku, 'opening'), qty, sku);
    assert.equal(r.flow('water', 'world'), 0);
    assert.equal(r.read('saves').blackMarket.itemFlows.rates.water?.supplySamples || 0, 0);
    assert.equal(r.read('saves').blackMarket.itemFlows.rates.water?.demandSamples || 0, 0);
    assert.equal(r.read('saves').blackMarket.itemFlows.byItem?.silver, undefined);
    assert.equal(r.flow('blue', 'opening'), expected.blue);
    assert(expected.blue > 0, 'Authored strategic blue stock was omitted from item opening');
    assert.deepEqual(r.read('saves').monetaryLedger.totals, money);
    assert.deepEqual(r.read('saves').worldSiteItemOpeningHead, expected);
    r.writes.length = 0;
    assert.equal(r.activate(), false);
    assert.equal(r.flow('water', 'opening'), expected.water,
      'Second startup adapter activation recounted opening');
    r.c.serverRunWorldEconomicMutation([], () => {
      r.world.sites.settlement.stockpile.water = 3;
      r.sim.save(true);
    });
    assert.equal(r.read('world').sites.settlement.stockpile.water, 3);
    const waterOpening = r.flow('water', 'opening');
    assert.equal(r.activate(), false);
    assert.equal(r.flow('water', 'opening'), waterOpening);
    assert.equal(r.read('world').sites.settlement.stockpile.water, 3,
      'Opening adapter replenished consumed site stock');
  } finally { r.cleanup(); }
}

function newAuthoredSiteOnce() {
  const r = fixture();
  try {
    assert.equal(globalMap.sitePlacement, 'unity-authored');
    assert(globalMap.nodes.some(node => node.id === 'roadOutpost' && node.locationId === 'roadOutpost'));
    // Model an older persisted map before roadOutpost was authored. The
    // stockpile source itself comes from the production default-site builder.
    const site = clone(r.world.sites.roadOutpost);
    assert.equal(site.stockpile.water, 6);
    assert.equal(site.stockpile.ammoParts, 4);
    delete r.world.sites.roadOutpost;
    delete r.world.siteItemOpening.seenSites.roadOutpost;
    for (const [sku, qty] of Object.entries(site.stockpile)) {
      if (sku === 'silver' || !qty) continue;
      r.world.siteItemOpening.totals[sku] -= Math.floor(qty);
      if (!r.world.siteItemOpening.totals[sku]) delete r.world.siteItemOpening.totals[sku];
    }
    // This is fixture construction, before activation and imported monetary
    // opening. It is not a production site deletion transaction.
    r.savesDb.monetaryLedger = monetaryLedger.initialize(r.c.serverMonetaryCustody(),
      r.c.serverMonetaryCounterSources(), Date.now());
    r.sim.save(true); r.c.persistSaves({ audit: true });
    r.writes.length = 0;
    assert.equal(r.activate(), true);
    const first = r.read('saves');
    assert.equal(first.blackMarket.itemFlows.byItem.water.opening,
      r.world.siteItemOpening.totals.water);
    const previousHead = clone(first.worldSiteItemOpeningHead);
    const money = clone(first.monetaryLedger.totals);
    // Reload the real world normalizer against the same authored map. The
    // missing default site returns with silver=0 and its authored item stock.
    let ready = false;
    const next = createWastelandSimulation({ stateFile: r.files.world,
      getGlobalMap: () => ({ nodes: [], cells: {}, grid: { cols: 1, rows: 1, cellPoints: 1, cellKm: 10 } }),
      worldSimulationConfig: {}, sharedRewardMarket: true,
      itemIds: new Set(items.map(row => row.id)),
      getLiveMonetaryActors: () => r.c.serverLiveMonetaryActors(),
      persistSnapshot: snapshot => ready ? r.c.serverPersistWorldSnapshot(snapshot) : true });
    ready = true;
    r.c.WASTELAND_SIM = next;
    assert.equal(next.state().sites.roadOutpost.stockpile.silver, 0);
    assert.equal(next.state().sites.roadOutpost.stockpile.water, 6);
    assert.equal(next.state().sites.roadOutpost.stockpile.ammoParts, 4);
    assert.equal(next.state().siteItemOpening.seenSites.roadOutpost, true);
    assert.equal(next.state().siteItemOpening.totals.water - previousHead.water, 6);
    assert.equal(next.state().siteItemOpening.totals.ammoParts - previousHead.ammoParts, 4);
    assert.equal(r.activate(), true);
    assert.equal(r.flow('water', 'opening'), previousHead.water + 6);
    assert.equal(r.flow('ammoParts', 'opening'), previousHead.ammoParts + 4);
    assert.deepEqual(r.read('saves').monetaryLedger.totals, money);
    assert.equal(r.activate(), false);
    assert.equal(r.flow('water', 'opening'), previousHead.water + 6);
  } finally { r.cleanup(); }
}

function journalFaults() {
  for (const stage of ['before-journal', 'after-journal']) {
    const r = fixture();
    try {
      const before = r.read('saves');
      r.fault(stage, true);
      if (stage === 'before-journal') {
        assert.throws(() => r.activate(), /before-journal/);
        assert.deepEqual(r.read('saves').blackMarket.itemFlows.byItem,
          before.blackMarket.itemFlows.byItem);
        assert.equal(r.read('saves').worldSiteItemOpeningHead, undefined);
        assert.equal(r.store.needsRecovery(), false);
        r.clearFault();
        r.c.persistSaves({ audit: true });
      } else {
        assert.doesNotThrow(() => r.activate());
        assert.equal(r.store.needsRecovery(), true);
        r.clearFault();
        r.c.serverRequireStateRecovery();
      }
      assert.equal(r.read('saves').blackMarket.itemFlows.byItem.water.opening,
        r.read('world').siteItemOpening.totals.water);
      assert.deepEqual(r.read('saves').worldSiteItemOpeningHead,
        r.read('world').siteItemOpening.totals);
      assert.equal(r.store.needsRecovery(), false);
      assert.equal(r.activate(), false);
      assert.equal(r.flow('water', 'opening'), r.read('world').siteItemOpening.totals.water);
    } finally { r.cleanup(); }
  }
}

function fractionalOpening() {
  const r = fixture();
  const reload = () => createWastelandSimulation({ stateFile: r.files.world,
    getGlobalMap: () => ({ nodes: [], cells: {}, grid: { cols: 1, rows: 1, cellPoints: 1, cellKm: 10 } }),
    worldSimulationConfig: {}, sharedRewardMarket: true,
    itemIds: new Set(items.map(row => row.id)) });
  const saveRaw = raw => fs.writeFileSync(r.files.world, JSON.stringify(raw), 'utf8');
  const fractionalSource = sim => sim.state().itemFlowMetrics.bySource.site_fractional_opening || {};
  try {
    const original = clone(r.read('world'));
    const raw = clone(original);
    raw.sites.settlement.stockpile.water = .1;
    raw.sites.roadOutpost.stockpile.water = .2;
    const initial = worldSiteItemOpening.capture(undefined, raw.sites);
    // An initial v1 activation has no production history to overlap. Its
    // current finite fractions are therefore an exact opening, not supply.
    raw.siteItemOpening = { version: 1, totals: initial.totals, seenSites: initial.seenSites };
    delete raw.itemFlowMetrics;
    saveRaw(raw);
    let sim = reload();
    assert.equal(sim.state().siteItemOpening.version, 2);
    assert.equal(sim.state().siteItemOpening.fractionalTotals.water, '0.3');
    assert.equal(sim.state().siteItemOpening.fractionalHead.water, '0.3');
    assert.equal(fractionalSource(sim).water.opening, '0.3');
    assert.equal(fractionalSource(sim).water.world, '0');
    assert.deepEqual(sim.state().siteItemOpening.totals, initial.totals,
      'Fraction migration changed the legacy integer source');
    assert.deepEqual(sim.state().itemFlowMetrics.unresolvedItems, {});
    const exactHead = worldItemFlows.snapshot(sim.state().itemFlowMetrics);
    // New authored/admin imports retain the same split: floor units use the
    // old adapter; only the exact residual enters world metrics.
    sim.upsertSite({ id: 'fraction_new', type: 'resource', locationId: 'randomAshGrove',
      stockpile: { water: .7, scrap: 2.4, silver: 0 } });
    assert.equal(fractionalSource(sim).water.opening, '1');
    assert.equal(fractionalSource(sim).scrap.opening, '0.4');
    assert.equal(sim.state().siteItemOpening.totals.scrap, (initial.totals.scrap || 0) + 2);
    const projected = worldItemMarketBridge.plan({ source: sim.state().itemFlowMetrics, head: exactHead,
      catalogIds: items.map(row => row.id) });
    assert.deepEqual(projected.input.opening, [{ id: 'water', qty: 1 }],
      'Two small openings were rounded separately or whole site units were counted twice');
    const accepted = clone(sim.state().siteItemOpening);
    const metrics = clone(sim.state().itemFlowMetrics);
    sim.state().sites.settlement.stockpile.water = .9;
    sim.save(true);
    sim = reload();
    assert.deepEqual(sim.state().siteItemOpening, accepted, 'Restart recaptured the present fraction');
    assert.deepEqual(sim.state().itemFlowMetrics, metrics, 'Restart repeated fractional opening');
    assert.equal(sim.state().sites.settlement.stockpile.water, .9);
    const resetHead = clone(sim.state());
    resetHead.siteItemOpening.fractionalHead.water = '0';
    saveRaw(resetHead);
    assert.throws(reload, /source head/, 'A reset source head imported accepted fractional stock a second time');

    const legacy = clone(original);
    legacy.siteItemOpening = { version: 1, totals: clone(original.siteItemOpening.totals),
      seenSites: clone(original.siteItemOpening.seenSites) };
    legacy.sites.settlement.stockpile.water = 1.5;
    legacy.sites.settlement.stockpile.scrap = 2;
    legacy.itemFlowMetrics = worldItemFlows.record(legacy.itemFlowMetrics,
      { source: 'site_harvest', world: [{ id: 'water', qty: '0.3' }] }).state;
    const previousMetrics = clone(legacy.itemFlowMetrics);
    saveRaw(legacy);
    sim = reload();
    assert.equal(sim.state().sites.settlement.stockpile.water, 1.5);
    assert.deepEqual(sim.state().siteItemOpening.totals, legacy.siteItemOpening.totals);
    assert.deepEqual(fractionalSource(sim), {}, 'Ambiguous old fractional stock invented opening');
    assert.deepEqual(sim.state().itemFlowMetrics.byItem, previousMetrics.byItem);
    for (const sku of ['water', 'scrap']) assert.equal(sim.state().itemFlowMetrics.unresolvedItems[sku],
      worldSiteItemOpening.LEGACY_FRACTION_REASON, `Legacy ${sku}, including current whole stock, was falsely proved`);
    assert.equal(sim.state().siteItemOpening.fractionalTotals.water, undefined);
    const ambiguous = clone(sim.state().siteItemOpening), diagnostic = clone(sim.state().itemFlowMetrics);
    sim.save(true); sim = reload();
    assert.deepEqual(sim.state().siteItemOpening, ambiguous);
    assert.deepEqual(sim.state().itemFlowMetrics, diagnostic, 'Restart lost or repeated the legacy diagnostic');
    const blocked = worldItemMarketBridge.plan({ source: sim.state().itemFlowMetrics,
      catalogIds: items.map(row => row.id) });
    assert.equal(blocked.blockers.water, worldSiteItemOpening.LEGACY_FRACTION_REASON);
    assert.equal(blocked.input.world?.some(row => row.id === 'water') || false, false);
  } finally { r.cleanup(); }
}

function fractionalJournalFaults() {
  for (const stage of ['before-journal', 'after-journal']) {
    const r = fixture();
    try {
      r.activate();
      const initial = r.flow('water', 'opening');
      r.fault(stage, true);
      const addFractions = () => r.c.serverRunWorldEconomicMutation([], () => {
        r.sim.upsertSite({ id: 'fraction_one', type: 'resource', stockpile: { water: .4, silver: 0 } });
        r.sim.upsertSite({ id: 'fraction_two', type: 'resource', stockpile: { water: .6, silver: 0 } });
      });
      if (stage === 'before-journal') {
        assert.throws(addFractions, /before-journal/);
        assert.equal(r.read('world').siteItemOpening.fractionalHead.water, undefined);
        assert.equal(r.flow('water', 'opening'), initial);
        r.clearFault(); r.c.persistSaves({ audit: true });
      } else {
        assert.doesNotThrow(addFractions);
        assert.equal(r.store.needsRecovery(), true);
        r.clearFault(); r.c.serverRequireStateRecovery();
      }
      const accepted = r.read('world');
      assert.equal(accepted.siteItemOpening.fractionalTotals.water, '1');
      assert.equal(accepted.siteItemOpening.fractionalHead.water, '1');
      assert.equal(accepted.itemFlowMetrics.bySource.site_fractional_opening.water.opening, '1');
      assert.equal(r.flow('water', 'opening'), initial + 1);
      assert.equal(r.activate(), false);
      assert.equal(r.flow('water', 'opening'), initial + 1, 'Fractional source/head replay repeated opening');
    } finally { r.cleanup(); }
  }
}

async function networkBootstrap() {
  const h = require('./check-combat-runtime');
  const file = name => path.join(h.DATA_DIR, name);
  const read = name => JSON.parse(fs.readFileSync(file(name), 'utf8'));
  const write = (name, value) => fs.writeFileSync(file(name), JSON.stringify(value), 'utf8');
  let account;
  const verify = () => {
    const world = read('wasteland-sim.json'), saves = read('saves.json');
    const opening = world.siteItemOpening;
    assert.equal(opening?.version, 2);
    assert.equal(opening.seenSites.settlement, true);
    assert.equal(opening.seenSites.roadOutpost, true);
    assert.deepEqual(saves.worldSiteItemOpeningHead, opening.totals);
    const expected = { ...opening.totals };
    const add = (rows, multiplier = 1) => {
      for (const row of rows) expected[row.id] = (expected[row.id] || 0) + row.qty * multiplier;
    };
    for (const kind of ['reward', 'supply']) if (saves.blackMarket?.bootstrap?.[kind])
      add(rewardMarket.bootstrapRows(items, authoredEconomy.blackMarket, kind));
    const auctionBooks = Object.values(saves.markets?.books || {})
      .filter(book => book?.bootstrap?.rewardMarket).length;
    add(rewardMarket.bootstrapRows(items, authoredEconomy.blackMarket, 'auction'), auctionBooks);
    for (const [sku, qty] of Object.entries(opening.totals)) {
      assert.equal(saves.blackMarket.itemFlows.byItem?.[sku]?.opening,
        expected[sku], `World site opening for ${sku} not present exactly once beside authored market/auction seed; head=${qty} seed=${expected[sku] - qty}`);
    }
    assert.equal(opening.totals.silver, undefined);
    assert(opening.totals.blue > 0);
    assert.equal(world.sites.roadOutpost.stockpile.water >= 0, true);
    return { world, saves, opening };
  };
  try {
    assert.equal(fs.existsSync(file('saves.json')), false);
    await h.startServer();
    assert.equal((await h.request('/health')).statusCode, 200);
    account = await h.registerAccount('opening', 'bootstrap');
    await h.connectAndJoin(account);
    h.closeSocket(account);
    const first = verify();
    await h.stopServer();
    const world = read('wasteland-sim.json');
    const currentWater = Number(world.sites.settlement.stockpile.water || 0);
    const consumedWater = Math.max(0, currentWater - 2);
    world.sites.settlement.stockpile.water = consumedWater;
    write('wasteland-sim.json', world);
    await h.startServer();
    assert.equal((await h.request('/health')).statusCode, 200);
    await h.connectAndJoin(account);
    const second = verify();
    assert.deepEqual(second.opening, first.opening,
      'Restart recaptured current stock instead of retaining the original site opening');
    assert.deepEqual(second.saves.worldSiteItemOpeningHead, first.saves.worldSiteItemOpeningHead);
    const openingRows = saves => Object.fromEntries(Object.entries(saves.blackMarket.itemFlows.byItem || {})
      .map(([sku, row]) => [sku, row.opening]));
    assert.deepEqual(openingRows(second.saves), openingRows(first.saves),
      'Restart added duplicate item opening');
    assert.equal(second.world.sites.settlement.stockpile.water, consumedWater,
      'Startup opening replenished a consumed authored stockpile');
    console.log('World site item opening network PASS: isolated /health + Socket.IO, authored sites, restart, no duplicate opening or stock replenishment.');
  } finally {
    h.closeSocket(account); await h.stopServer(); h.cleanupSync();
  }
}

function exactDecimalStockpile() {
  const sites = { exact: { stockpile: { ore: '0.30000000000000002', wood: '1.000000000000000000001',
    culinaryHerbs: '2.00000000000000002' } } };
  const value = worldSiteItemOpening.capture(undefined, sites);
  assert.deepEqual(value.totals, { wood: 1, culinaryHerbs: 2 });
  assert.deepEqual(value.fractionalTotals, { ore: '0.30000000000000002', wood: '0.000000000000000000001',
    culinaryHerbs: '0.00000000000000002' });
  assert.deepEqual(worldSiteItemOpening.capture(JSON.parse(JSON.stringify(value)), sites), value,
    'Restart duplicated exact decimal world stock');
  for (const qty of [NaN, Infinity, -1, '-0.1', '', 'invalid', true, {}])
    assert.throws(() => worldSiteItemOpening.capture(undefined, { invalid: { stockpile: { ore: qty } } }),
      /Invalid world site item opening stockpile/);
}

(async () => {
  exactDecimalStockpile();
  if (process.argv.includes('--exact-decimal-only')) {
    console.log('World site exact decimal stockpile OK: lossless fractions, JSON/restart, invalid quantities rejected.');
    return;
  }
  openingOnceAndConsumedStock();
  newAuthoredSiteOnce();
  journalFaults();
  fractionalOpening();
  fractionalJournalFaults();
  if (process.argv.includes('--network')) await networkBootstrap();
  console.log('World site item opening OK: actual adapter, finite current stock, v2 exact fractional opening/head, no integer double count, safe unresolved v1 migration, new site once/restart, no replenishment or money issuance, real journal faults/recovery.');
})().catch(error => { console.error(error.stack || error.message); process.exitCode = 1; });
