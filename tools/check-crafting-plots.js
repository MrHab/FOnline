#!/usr/bin/env node
'use strict';

// Участки столиц экономики v3 (библия 14.5): торги за аренду станка, возврат
// перебитых ставок, продление и смена арендатора, плата за пользование
// (арендатору, а на свободном участке — сгорает), возврат материалов по
// формуле 1 − 1/(1 + бонус/100) и нормализация сохранения.

const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const plots = require('../src/server/crafting-plots');
const { loadWorldEconomy } = require('../src/server/world-economy');
const auction = require('../src/server/faction-market');
const { readTieredCatalogs } = require('../src/server/kromka-tiers');

const HOUR = 3600000;
const DAY = 24 * HOUR;
const economy = loadWorldEconomy(path.join(__dirname, '..', 'data', 'kromka', 'economy.json'));
const config = economy.plots;
const plain = value => JSON.parse(JSON.stringify(value));

// --- настройки ------------------------------------------------------------------------
assert.equal(economy.worldModel.npcStations, false, 'v3 turns NPC stations into plots');
assert.equal(config.leaseDays, 7);
assert.equal(config.auctionHours, 24);
assert.equal(config.plotBonus, 18);
assert.equal(config.regionBonus, 15);
assert(config.excludedLocations.includes('tutorialCaravanYard') && config.excludedLocations.includes('personalBase'));
assert.equal(plots.plotIdFor('scrapTown', 'capital_station_scrap_union_weapon_bench'), 'scrapTown__capital_station_scrap_union_weapon_bench');
assert.equal(plots.plotIdFor('', 'x'), '');

// --- возврат материалов --------------------------------------------------------------
{
  const base = plots.plotReturnRate(config, 'settlement', 'weapon_bench');
  assert.equal(Number(base.toFixed(4)), Number((1 - 1 / 1.18).toFixed(4)), 'a plot returns 15.25% of materials');
  const regionalLocation = Object.keys(config.regions)[0];
  const regionalStation = config.regions[regionalLocation][0];
  assert.equal(Number(plots.plotReturnRate(config, regionalLocation, regionalStation).toFixed(4)), Number((1 - 1 / 1.33).toFixed(4)),
    'a profile region adds +15 bonus');
  assert.equal(Number(plots.plotReturnRate(config, 'x', 'y', true).toFixed(4)), Number((1 - 1 / 1.77).toFixed(4)), 'premium focus adds +59');
  // Ремесло города (угодья, библия 4.5): переработка его семейства — профильный бонус на любом станке.
  assert.equal(Number(plots.plotReturnRate(config, 'settlement', 'tool_bench', false, true).toFixed(4)), Number((1 - 1 / 1.33).toFixed(4)),
    'the city craft adds the profile bonus on any bench');
  const rows = plots.rollPlotReturns([{ id: 'ore', qty: 10 }, { id: 'silver', qty: 5 }, { id: 'wood', qty: 1 }], 0.25, () => 0.4);
  assert.deepEqual(plain(rows), [{ id: 'ore', qty: 3 }], '2.5 ore → 2 + roll; marks never return; 0.25 wood fails the roll');
}

// --- торги ---------------------------------------------------------------------------------
{
  const t0 = 10 * DAY;
  const state = plots.normalizeCraftingPlotState(null, config);
  const plot = plots.ensurePlot(state, config, { locationId: 'scrapTown', objectId: 'bench', station: 'weapon_bench' });
  assert.equal(plots.auctionOpen(plot, config, t0), true, 'a free plot is open for bids');
  assert.equal(plots.placePlotBid(state, config, plot.id, { characterId: 'a', name: 'А' }, config.minBid - 1, t0).ok, false, 'a bid below the minimum is refused');
  const first = plots.placePlotBid(state, config, plot.id, { characterId: 'a', name: 'А' }, config.minBid, t0);
  assert(first.ok && first.refunded === null);
  assert.equal(plot.auctionEndsAt, t0 + config.auctionHours * HOUR, 'the auction of a free plot runs for a day from the first bid');
  assert.equal(plots.placePlotBid(state, config, plot.id, { characterId: 'a', name: 'А' }, 999, t0 + 1).ok, false, 'the leader does not outbid itself');
  const need = plots.minNextBid(plot, config);
  assert.equal(need, Math.ceil(config.minBid * (1 + config.bidStepPct)));
  const second = plots.placePlotBid(state, config, plot.id, { characterId: 'b', name: 'Б' }, need, t0 + 2);
  assert.deepEqual(plain(second.refunded), { characterId: 'a', amount: config.minBid }, 'the outbid mark returns to its owner');
  assert.equal(state.payouts.a, config.minBid);
  assert.equal(plots.takePayout(state, 'a', 10), 10, 'a payout can be taken in part');
  assert.equal(plots.takePayout(state, 'a'), config.minBid - 10);
  assert.equal(state.payouts.a, undefined);
  // Ставка в последние минуты продлевает торги.
  const late = plot.auctionEndsAt - 60000;
  plots.placePlotBid(state, config, plot.id, { characterId: 'c', name: 'В' }, plots.minNextBid(plot, config), late);
  assert.equal(plot.auctionEndsAt, late + config.extendMinutes * 60000, 'a late bid extends the auction');
  // Итоги: победитель арендует участок, ставка сгорает.
  assert.deepEqual(plots.settleCraftingPlots(state, config, plot.auctionEndsAt - 1), []);
  const settleAt = plot.auctionEndsAt;
  const changes = plots.settleCraftingPlots(state, config, settleAt);
  assert.equal(changes[0].kind, 'leased');
  assert.equal(plot.lessee.characterId, 'c');
  assert.equal(plot.leaseEndsAt, settleAt + config.leaseDays * DAY);
  assert.equal(plot.bid, null);
  assert.equal(state.payouts.b, need, 'the second bidder got the stake back as well');
  // Во время аренды торги закрыты, за сутки до конца — открыты.
  assert.equal(plots.auctionOpen(plot, config, settleAt + DAY), false);
  assert.equal(plots.placePlotBid(state, config, plot.id, { characterId: 'd', name: 'Г' }, 5000, settleAt + DAY).ok, false);
  const renewAt = plot.leaseEndsAt - 2 * HOUR;
  assert.equal(plots.auctionOpen(plot, config, renewAt), true);
  // Арендатор продлевает: торги кончаются вместе с арендой.
  assert(plots.placePlotBid(state, config, plot.id, { characterId: 'c', name: 'В' }, config.minBid, renewAt).ok);
  assert.equal(plot.auctionEndsAt, plot.leaseEndsAt, 'a leased plot auction ends with the lease');
  plots.setPlotFee(state, config, plot.id, 'c', 0.12, renewAt);
  const oldEnd = plot.leaseEndsAt;
  assert.equal(plots.settleCraftingPlots(state, config, oldEnd)[0].kind, 'renewed');
  assert.equal(plot.leaseEndsAt, oldEnd + config.leaseDays * DAY, 'the renewal continues from the end of the lease');
  assert.equal(plot.feePct, 0.12, 'a renewing lessee keeps its fee');
  // Никто не продлил — аренда кончается, участок снова свободен.
  const expire = plots.settleCraftingPlots(state, config, plot.leaseEndsAt);
  assert.equal(expire[0].kind, 'expired');
  assert.equal(plot.lessee, null);
  assert.equal(plot.feePct, config.defaultFeePct);
}

// --- плата арендатора ------------------------------------------------------------------
{
  const now = 50 * DAY;
  const state = plots.normalizeCraftingPlotState({
    plots: {
      p1: { locationId: 'scrapTown', objectId: 'bench', station: 'tool_bench', lessee: { characterId: 'owner', name: 'Хозяин' },
        leaseStartsAt: now - DAY, leaseEndsAt: now + DAY, feePct: 0.1 }
    }
  }, config);
  const plot = state.plots.p1;
  assert.equal(plots.setPlotFee(state, config, 'p1', 'stranger', 0.2, now).ok, false, 'only the lessee sets the fee');
  assert.equal(plots.setPlotFee(state, config, 'p1', 'owner', config.maxFeePct + 0.01, now).ok, false);
  assert.equal(plots.setPlotFee(state, config, 'p1', 'owner', 0.2, now).ok, true);
  assert.deepEqual(plain(plots.plotCraftFee(plot, config, 'guest', 90, 2, now)), { fee: 18, payee: 'owner', leased: true, own: false });
  assert.deepEqual(plain(plots.plotCraftFee(plot, config, 'owner', 90, 2, now)), { fee: 0, payee: null, leased: true, own: true },
    'the lessee works for free');
  assert.equal(plots.plotCraftFee(plot, config, 'guest', 5, 2, now).fee, 2, 'the recipe fee is the floor');
  const free = plots.plotCraftFee(plot, config, 'guest', 90, 2, now + 2 * DAY);
  assert.deepEqual(plain(free), { fee: Math.ceil(90 * config.unleasedFeePct), payee: null, leased: false, own: false },
    'an unleased plot charges the settlement rate, which burns');
  const view = plots.publicPlot(plot, config, 'owner', now);
  assert.equal(view.mine, true);
  assert.equal(view.feePct, 0.2);
  assert(!JSON.stringify(view).includes('"owner"'), 'the public view never leaks character ids');
  assert.equal(plots.publicPlot(plot, config, 'guest', now).mine, false);
}

// --- испорченное сохранение ----------------------------------------------------------
{
  const state = plots.normalizeCraftingPlotState({
    plots: { 'bad id!': { lessee: { characterId: '' }, bid: { characterId: 'x', amount: -5 }, feePct: 99 } },
    payouts: { good: 12, bad: -3, '': 7 }
  }, config);
  const row = state.plots.badid;
  assert(row && row.lessee === null && row.bid === null && row.feePct === config.maxFeePct);
  assert.deepEqual(plain(state.payouts), { good: 12 });
}

// --- участки бывшего города («Баланс») закрываются с возвратами ------------------------
{
  const state = plots.normalizeCraftingPlotState(null, config);
  const plot = plots.ensurePlot(state, config, { locationId: 'balanceBunker', objectId: 'yard', station: 'weapon_bench' });
  plot.stationOwner = { characterId: 'builder', name: 'Строитель' };
  plot.stationCost = { ore: 20, weaponParts: 6 };
  assert(plots.placePlotBid(state, config, plot.id, { characterId: 'bidder', name: 'Ставящий' }, config.minBid, DAY).ok);
  const kept = plots.ensurePlot(state, config, { locationId: 'scrapTown', objectId: 'bench', station: 'tool_bench' });
  const changes = plots.retireLocationPlots(state, config, ['balanceBunker'], () => 2);
  assert.deepEqual(changes.map(row => row.kind), ['bidReturned', 'stationRefunded', 'retired']);
  assert.equal(state.payouts.bidder, config.minBid, 'the bid returns to the bidder');
  assert.equal(state.payouts.builder, Math.floor(26 * 2 * config.stationRefundPct), 'the builder gets the station refund');
  assert.deepEqual(Object.keys(state.plots), [kept.id], 'only plots of the former city disappear');
  assert.deepEqual(plots.retireLocationPlots(state, config, ['balanceBunker'], () => 2), [], 'a second start changes nothing');
}

// --- fixed authored compensation, genuine server price callback and restart -----------
{
  const catalogs = readTieredCatalogs(path.join(__dirname, '..', 'data'));
  const basePrices = Object.fromEntries(catalogs.itemCatalog.items.map(item => [item.id, item.basePrice]));
  for (const id of ['ore', 'weaponParts'])
    assert(Number.isSafeInteger(basePrices[id]) && basePrices[id] > 0, `${id} must have an actual positive catalog price`);
  const book = auction.normalizeMarketStore();
  const forged = auction.placeBuyOrder(book, { ownerCharacterId: 'price-spoofer', ownerName: 'Bidder',
    itemId: 'ore', qty: 1, price: 100000, durationMs: 86400000 }, undefined, DAY);
  assert.equal(forged.ok, true);
  assert.equal(auction.bestPrice(book, 'ore', 'buy', DAY), 100000, 'fixture has an unexecuted high bid');
  const source = fs.readFileSync(path.join(__dirname, '..', 'server.js'), 'utf8');
  const context = vm.createContext({ Number, String, Math,
    KROMKA_ITEM_INDEXES: { basePrices }, serverBaseItemId: id => id,
    WORLD_ECONOMY: { ...economy, worldModel: { ...economy.worldModel, cityAuctions: true } },
    normalizeLocationId: id => id, serverAuctionStore: () => book,
    marketBestPrice: (store, id, side) => auction.bestPrice(store, id, side, DAY) });
  for (const name of ['serverPlotAuthoredMaterialPrice', 'serverPlotMaterialPrice']) {
    const start = source.indexOf(`function ${name}(`);
    assert(start >= 0, `The production price helper ${name} is unavailable`);
    vm.runInContext(source.slice(start, source.indexOf('\n}', start) + 2), context);
  }
  assert.equal(context.serverPlotMaterialPrice('scrapTown', 'ore'), basePrices.ore,
    'unexecuted bid does not alter the actual server valuation');
  const t0 = 50 * DAY;
  const state = plots.normalizeCraftingPlotState(null, config, context.serverPlotAuthoredMaterialPrice);
  const plot = plots.ensurePlot(state, config, { locationId: 'scrapTown', objectId: 'compensation', station: 'weapon_bench' });
  plot.stationOwner = { characterId: 'builder', name: 'Builder' };
  plot.stationCost = { ore: 20, weaponParts: 6 };
  plot.lessee = { ...plot.stationOwner };
  plot.leaseStartsAt = t0;
  plot.leaseEndsAt = t0 + DAY;
  const expected = Math.floor((20 * basePrices.ore + 6 * basePrices.weaponParts) * config.stationRefundPct);
  const frozen = plots.freezeStationRefund(plot, config, context.serverPlotAuthoredMaterialPrice, 'build:paid-one');
  assert.deepEqual(frozen, { version: 1, amount: expected, generation: 'build:paid-one',
    prices: { ore: basePrices.ore, weaponParts: basePrices.weaponParts }, source: 'builtAuthored' });
  assert.strictEqual(plots.freezeStationRefund(plot, { ...config, stationRefundPct: 1 }, () => 999999,
    'build:replacement'), frozen, 'an existing entitlement is neither repriced nor replaced');
  assert.equal(plots.stationRefundValue(plot), expected);
  const restarted = plots.normalizeCraftingPlotState(plain(state), { ...config, stationRefundPct: 1 }, () => 1);
  assert.deepEqual(restarted.plots[plot.id].stationRefund, frozen, 'saved valuation survives price/config changes');
  const row = restarted.plots[plot.id];
  assert(plots.placePlotBid(restarted, config, row.id, row.lessee, config.minBid, row.leaseEndsAt - 1).ok);
  const renewedAt = row.auctionEndsAt;
  assert.equal(plots.settleCraftingPlots(restarted, config, renewedAt, { priceOf: () => 100000 })[0].kind, 'renewed');
  assert.equal(restarted.payouts.builder, undefined, 'renewal does not pay construction compensation');
  assert.deepEqual(row.stationRefund, frozen, 'renewal retains the original entitlement');
  assert(plots.placePlotBid(restarted, config, row.id, { characterId: 'heir', name: 'Heir' },
    config.minBid, row.leaseEndsAt - 1).ok);
  const transferAt = row.auctionEndsAt;
  const changes = plots.settleCraftingPlots(restarted, config, transferAt, { priceOf: () => 100000 });
  assert.equal(changes.find(change => change.kind === 'stationRefunded').refund, expected);
  assert.equal(row.station, 'weapon_bench');
  assert.equal(row.stationOwner, null);
  assert.equal(row.stationCost, null);
  assert.equal(row.stationRefund, undefined, 'handover consumes the compensation entitlement');
  assert.deepEqual(plots.settleCraftingPlots(restarted, config, transferAt + 1), []);
  const paid = plots.normalizeCraftingPlotState(plain(restarted), config, () => 999999);
  assert.equal(plots.takePayout(paid, 'builder', 1), 1);
  const partial = plots.normalizeCraftingPlotState(plain(paid), config, () => 999999);
  assert.equal(plots.takePayout(partial, 'builder'), expected - 1);
  assert.equal(plots.takePayout(partial, 'builder'), 0);
  assert.equal(partial.plots[row.id].stationRefund, undefined, 'restart does not recreate a consumed entitlement');

  const legacy = plain(state);
  delete legacy.plots[plot.id].stationRefund;
  legacy.version = 1;
  const deferred = plots.normalizeCraftingPlotState(legacy, config);
  assert.equal(deferred.plots[plot.id].stationRefund, undefined, 'missing author prices cannot freeze a zero legacy payment');
  const migrated = plots.normalizeCraftingPlotState(legacy, config, context.serverPlotAuthoredMaterialPrice);
  assert.equal(migrated.plots[plot.id].stationRefund.amount, expected);
  assert.equal(migrated.plots[plot.id].stationRefund.source, 'legacyAuthored');
  assert.equal(migrated.plots[plot.id].stationRefund.generation, `legacy:${plot.id}`);
  const secondMigration = plots.normalizeCraftingPlotState(plain(migrated), { ...config, stationRefundPct: 1 }, () => 100000);
  assert.deepEqual(secondMigration.plots[plot.id].stationRefund, migrated.plots[plot.id].stationRefund);
  assert.equal(plots.retireLocationPlots(secondMigration, config, ['scrapTown'], () => 100000)
    .find(change => change.kind === 'stationRefunded').refund, expected);
  assert.equal(plots.takePayout(secondMigration, 'builder'), expected);
  assert.deepEqual(plots.retireLocationPlots(secondMigration, config, ['scrapTown'], () => 100000), []);

  for (const badRefund of [null, { ...frozen, amount: Infinity }, { ...frozen, amount: 1.5 },
    { ...frozen, amount: Number.MAX_SAFE_INTEGER + 1 }, { ...frozen, version: 0 },
    { ...frozen, prices: { ore: -1 } }, { ...frozen, generation: '' }]) {
    const corrupted = plain(state);
    corrupted.plots[plot.id].stationRefund = badRefund;
    const blocked = plots.normalizeCraftingPlotState(corrupted, config, () => 100000);
    assert.equal(blocked.plots[plot.id].stationRefund.invalid, true);
    assert.equal(plots.stationRefundValue(blocked.plots[plot.id]), 0);
    const again = plots.normalizeCraftingPlotState(plain(blocked), config, context.serverPlotAuthoredMaterialPrice);
    assert.equal(again.plots[plot.id].stationRefund.invalid, true, 'damaged entitlement cannot be reminted as legacy');
    plots.retireLocationPlots(again, config, ['scrapTown'], context.serverPlotAuthoredMaterialPrice);
    assert.equal(plots.takePayout(again, 'builder'), 0, 'damaged compensation cannot be paid');
  }
  const overflowPlot = () => ({ id: 'safe', station: 'weapon_bench', stationOwner: { characterId: 'owner' },
    stationCost: { ore: Number.MAX_SAFE_INTEGER } });
  for (const price of [Infinity, 1.5, -1, 2]) {
    const unsafe = overflowPlot();
    assert.throws(() => plots.freezeStationRefund(unsafe, config, () => price, 'build:bad'));
    assert.equal(unsafe.stationRefund, undefined, 'failed valuation does not create an entitlement');
  }
  const unsafeTotal = overflowPlot();
  unsafeTotal.stationCost.weaponParts = 1;
  assert.throws(() => plots.freezeStationRefund(unsafeTotal, config, () => 1, 'build:bad'), /safe integer/);
}

console.log('Crafting plots OK: lease auctions/refunds, guest fees and returns unchanged; fixed authored construction compensation, unexecuted bid immunity, renewal, one-time handover/retirement, legacy normalization/restart and safe fail-closed entitlements.');
