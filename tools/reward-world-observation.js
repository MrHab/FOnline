'use strict';

// Pure reporting for the modeled world. Treasury is procurement permission;
// catalog prices, quoted orders and starting wallets never become trade volume.
const HOUR = 3600000, MAX_HOURS = 720, MAX_PARTICIPANTS = 32, VERSION = 1;
const crypto = require('node:crypto');
const DEFAULT_BASKET = [
  { itemId: 'ammo9', weight: .25 }, { itemId: 'medkit', weight: .25 },
  { itemId: 'culinaryHerbs', weight: .15 }, { itemId: 'ore', weight: .35 }
];
const copy = value => structuredClone(value);
function amount(value, name) {
  if (!Number.isSafeInteger(value) || value < 0) throw new TypeError(`Invalid observation ${name}`);
  return value;
}
function checked(value) {
  if (value < 0n || value > BigInt(Number.MAX_SAFE_INTEGER)) throw new RangeError('Observation exceeds safe integer range');
  return Number(value);
}
const sum = values => checked(values.reduce((total, value) => total + BigInt(amount(value, 'sum')), 0n));
const counter = (row, id) => amount(row?.[id] ?? 0, id);
const total = rows => ({ issued: counter(rows, 'issued'), burned: counter(rows, 'burned'), transferred: counter(rows, 'transferred') });
const dict = value => value instanceof Map ? [...value] : Object.entries(value || {});
const tierOf = item => Math.max(1, Math.min(5, Number.isSafeInteger(item?.tier) ? item.tier : 1));
const ratio = (numerator, denominator) => denominator > 0 ? numerator / denominator : null;
const ownerHash = id => crypto.createHash('sha256').update(String(id)).digest('hex').slice(0, 16);
function quantile(sorted, p) {
  if (!sorted.length) return null;
  const index = (sorted.length - 1) * p, lower = Math.floor(index), upper = Math.ceil(index);
  return sorted[lower] + (sorted[upper] - sorted[lower]) * (index - lower);
}
function distribution(values) {
  const sorted = values.map(value => amount(value, 'owner cash')).sort((a, b) => a - b);
  const wealth = sum(sorted), n = sorted.length;
  let weighted = 0n;
  for (let i = 0; i < n; i++) weighted += BigInt(2 * i + 1 - n) * BigInt(sorted[i]);
  return { owners: n, total: wealth, gini: n ? wealth ? Number(weighted) / (n * wealth) : 0 : null,
    p10: quantile(sorted, .1), p50: quantile(sorted, .5), p90: quantile(sorted, .9),
    top10Share: wealth ? sum(sorted.slice(-Math.max(1, Math.ceil(n * .1)))) / wealth : n ? 0 : null,
    zeroCashOwners: sorted.filter(value => value === 0).length };
}
function policy(world) {
  const raw = world.observation || {}, rows = raw.basket || DEFAULT_BASKET;
  if (!Array.isArray(rows) || !rows.length || rows.length > 64) throw new Error('Observation needs 1..64 fixed basket products');
  const seen = new Set();
  const basket = rows.map(row => {
    if (typeof row?.itemId !== 'string' || !row.itemId || seen.has(row.itemId)
      || !Number.isFinite(row.weight) || row.weight <= 0) throw new Error('Invalid fixed trade basket');
    seen.add(row.itemId); return { itemId: row.itemId, weight: row.weight };
  }).sort((a, b) => a.itemId.localeCompare(b.itemId));
  const weight = basket.reduce((value, row) => value + row.weight, 0);
  if (!Number.isFinite(weight)) throw new RangeError('Unsafe trade basket weight');
  const threshold = (key, fallback) => {
    const value = raw[key] ?? fallback;
    if (!Number.isSafeInteger(value) || value < 1 || key === 'minParticipants' && value > MAX_PARTICIPANTS)
      throw new Error(`Invalid observation ${key}`);
    return value;
  };
  const coverage = raw.minCoverage ?? .6;
  if (!Number.isFinite(coverage) || coverage <= 0 || coverage > 1) throw new Error('Invalid basket coverage');
  return { basket: basket.map(row => ({ ...row, weight: row.weight / weight })),
    minTrades: threshold('minTrades', 3), minVolume: threshold('minVolume', 5),
    minParticipants: threshold('minParticipants', 4), minCoverage: coverage };
}
function agentsOf(world) {
  const agents = world.agentsMap || world.agents;
  if (!(agents instanceof Map)) throw new TypeError('Observation requires canonical individual agents Map');
  for (const [id, agent] of agents) if (typeof agent?.id !== 'string' || !agent.id || String(id) !== agent.id)
    throw new Error('Observation agent identity differs from its canonical owner key');
  return [...agents.values()];
}
function moneySnapshot(world, agents) {
  const native = world.book?.metrics || {}, auction = world.auction || {}, cash = world.cash || {};
  const activity = (world.activities || world.worldActivities)?.monetary || {};
  // bySource contains wallet-side mirrors of native book operations too.
  // Preserve those heads as diagnostics, never add them a second time.
  const walletAdapterHeads = Object.fromEntries(dict(cash.bySource).map(([id, row]) => [id,
    { ...total(row), from: row?.from || null }]));
  const external = { issued: counter(cash, 'externalIssued'), burned: counter(cash, 'externalBurned'),
    transferred: counter(cash, 'externalTransferred') };
  const bySource = {
    rewardPersonal: { issued: counter(native, 'issued'), burned: 0, transferred: 0 },
    procurement: { issued: counter(native, 'procurementIssued'), burned: 0, transferred: counter(native, 'procurementTransferred') },
    supplies: { issued: 0, burned: counter(native, 'burned'), transferred: 0 },
    auction: total(auction.metrics), external, activities: total(activity)
  };
  const issued = sum(Object.values(bySource).map(row => row.issued));
  const burned = sum(Object.values(bySource).map(row => row.burned));
  const transfersComplete = cash.externalTransferred !== undefined;
  const transferred = transfersComplete ? sum(Object.values(bySource).map(row => row.transferred)) : null;
  const wallets = sum(agents.map(agent => amount(agent.wallet, 'agent wallet')));
  const supplyReserve = sum(dict(world.book?.supplyReserve).map(([, value]) => amount(value, 'supply reserve')));
  const buyEscrow = sum(dict(auction.orders).filter(([, row]) => row.side === 'buy').map(([, row]) => counter(row, 'escrow')));
  const shelves = sum(dict(auction.shelves).map(([, row]) => counter(row, 'silver')));
  const activityCustody = counter(activity, 'custody');
  const custody = sum([wallets, supplyReserve, buyEscrow, shelves, activityCustody]);
  const opening = world.openingMarks === undefined ? null : amount(world.openingMarks, 'opening marks');
  const expected = opening === null ? null : Number(BigInt(opening) + BigInt(issued) - BigInt(burned));
  if (expected !== null && !Number.isSafeInteger(expected)) throw new RangeError('Unsafe expected money custody');
  return { opening, issued, burned, transferred, netCreated: issued - burned, custody,
    difference: expected === null ? null : expected - custody, bySource, walletAdapterHeads, transfersComplete,
    holdings: { wallets, supplyReserve, buyEscrow, shelves, activities: activityCustody },
    treasuryPermission: counter(world.book, 'treasury'), fundedPermission: counter(native, 'funded'),
    pendingRewardLiability: counter(native, 'pendingIssued'),
    scope: 'modeled-world', complete: false };
}
function ownerSnapshot(world, agents) {
  const auction = world.auction || {}, owned = new Map(agents.map(agent => [String(agent.id), amount(agent.wallet, 'wallet')]));
  let unattributedAuctionCash = 0;
  const credit = (id, value) => {
    if (owned.has(String(id))) owned.set(String(id), sum([owned.get(String(id)), value]));
    else unattributedAuctionCash = sum([unattributedAuctionCash, value]);
  };
  for (const [id, shelf] of dict(auction.shelves)) credit(id, counter(shelf, 'silver'));
  for (const [, order] of dict(auction.orders)) if (order.side === 'buy') credit(order.ownerCharacterId, counter(order, 'escrow'));
  const active = agents.filter(agent => agent.active === true), retained = agents.filter(agent => agent.active !== true);
  const timeKnown = agents.every(agent => Number.isSafeInteger(agent.activeMs) && agent.activeMs >= 0);
  const workKnown = agents.every(agent => Number.isSafeInteger(agent.workedMs) && agent.workedMs >= 0);
  return { persistentOwners: agents.length, activeOwners: active.length, persistentRetainedOwners: retained.length,
    onlineActiveHours: timeKnown ? sum(agents.map(agent => agent.activeMs)) / HOUR : null,
    workedHours: workKnown ? sum(agents.map(agent => agent.workedMs)) / HOUR : null,
    activityTimeComplete: timeKnown, unattributedAuctionCash,
    wealth: distribution([...owned.values()]), activeWealth: distribution(active.map(agent => owned.get(String(agent.id)))),
    retainedWealth: distribution(retained.map(agent => owned.get(String(agent.id)))),
    activeWalletLiquidity: distribution(active.map(agent => agent.wallet)),
    retainedWalletCash: sum(retained.map(agent => agent.wallet)),
    wealthBasis: 'Owned currency only: wallets + attributable auction escrow/shelves; no catalog-valued items',
    activityTimeBasis: 'Cumulative online allocation includes shortage waiting; worked time is separate' };
}
function emptyTrade(config) {
  return { executedTransactions: 0, units: 0, grossValue: 0, tax: 0, fees: 0, sellerNet: 0,
    products: [], byBasketItem: {}, config: copy(config), complete: true,
    excluded: { selfTrades: 0, unexecuted: 0, duplicates: 0, nonAuction: 0 }, droppedEvents: 0 };
}
function mergeParticipants(left, right) { return [...new Set([...left, ...right])].sort().slice(0, MAX_PARTICIPANTS); }
function tradeSnapshot(world, events, config, eventHour) {
  const trade = emptyTrade(config), products = new Set(), seen = new Set();
  const basketIds = new Set(config.basket.map(row => row.itemId));
  const tiers = Object.fromEntries([1, 2, 3, 4, 5].map(tier => [tier,
    { requested: 0, fulfilled: 0, requests: 0, nonStockRequested: 0, nonStockFulfilled: 0,
      unclassifiedRequested: 0, procuredGearUnits: 0, fulfillmentComplete: true }]));
  const items = world.items instanceof Map ? world.items : new Map((world.catalogs?.itemCatalog?.items || []).map(row => [row.id, row]));
  for (const event of events) {
    if (event.hour !== undefined && event.hour !== eventHour) continue;
    if (event.kind === 'fulfillment') {
      const requested = amount(event.requested, 'requested units'), fulfilled = amount(event.fulfilled, 'fulfilled units');
      if (fulfilled > requested) throw new Error('Fulfillment exceeds requested physical units');
      const item = items.get(event.itemId), tier = item ? tierOf(item) : event.tier;
      if (!Number.isSafeInteger(tier) || tier < 1 || tier > 5) throw new Error('Stock request needs its actual product tier');
      const row = tiers[tier];
      let stockRequested, stockFulfilled;
      if (event.stockRequested !== undefined || event.stockFulfilled !== undefined) {
        stockRequested = amount(event.stockRequested, 'stock-only requested'); stockFulfilled = amount(event.stockFulfilled, 'stock-only fulfilled');
        if (stockRequested > requested || stockFulfilled > fulfilled || stockFulfilled > stockRequested)
          throw new Error('Stock-only fulfillment exceeds its actual request/draw');
      } else if (event.stockBacked === true || ['reward', 'supply', 'auction'].includes(event.source)) {
        stockRequested = requested; stockFulfilled = fulfilled;
      } else if (event.stockBacked === false) { stockRequested = 0; stockFulfilled = 0; }
      else {
        row.unclassifiedRequested = sum([row.unclassifiedRequested, requested]);
        row.fulfillmentComplete &&= requested === 0;
        continue;
      }
      row.requested = sum([row.requested, stockRequested]); row.fulfilled = sum([row.fulfilled, stockFulfilled]);
      row.requests += stockRequested > 0 ? 1 : 0;
      row.nonStockRequested = sum([row.nonStockRequested, requested - stockRequested]);
      row.nonStockFulfilled = sum([row.nonStockFulfilled, fulfilled - stockFulfilled]);
      continue;
    }
    if (event.kind === 'procurement') {
      const item = items.get(event.itemId);
      if (['weapons', 'armor'].includes(item?.category)) {
        const row = tiers[tierOf(item)]; row.procuredGearUnits = sum([row.procuredGearUnits, amount(event.qty, 'procured gear units')]);
      }
      continue;
    }
    if (event.kind !== 'trade') continue;
    if (event.executed === false || event.qty === 0) { trade.excluded.unexecuted++; continue; }
    const buyer = event.buyerAccountId || event.buyerId, seller = event.sellerAccountId || event.sellerId;
    if (!buyer || !seller) throw new Error('Executed trade needs its actual buyer and seller');
    if (String(buyer) === String(seller)) { trade.excluded.selfTrades++; continue; }
    if (event.source !== 'auction') { trade.excluded.nonAuction++; continue; }
    if (event.txnId !== undefined) {
      const key = String(event.txnId);
      if (seen.has(key)) { trade.excluded.duplicates++; continue; }
      seen.add(key);
    } else trade.complete = false;
    const qty = amount(event.qty, 'executed trade qty'), price = amount(event.unitPrice, 'executed unit price');
    if (!qty || !price || typeof event.itemId !== 'string' || !event.itemId) throw new Error('Invalid executed product trade');
    const gross = checked(BigInt(qty) * BigInt(price)), tax = counter(event, 'tax'), fees = counter(event, 'fee');
    if (tax > gross) throw new Error('Trade tax exceeds executed gross value');
    trade.executedTransactions++; trade.units = sum([trade.units, qty]); trade.grossValue = sum([trade.grossValue, gross]);
    trade.tax = sum([trade.tax, tax]); trade.fees = sum([trade.fees, fees]); trade.sellerNet = sum([trade.sellerNet, gross - tax]);
    products.add(event.itemId);
    if (!basketIds.has(event.itemId) || String(buyer).startsWith('system_') || String(seller).startsWith('system_')) continue;
    const row = trade.byBasketItem[event.itemId] ||= { trades: 0, units: 0, grossValue: 0, participants: [] };
    row.trades++; row.units = sum([row.units, qty]); row.grossValue = sum([row.grossValue, gross]);
    row.participants = mergeParticipants(row.participants, [ownerHash(buyer), ownerHash(seller)]);
  }
  trade.droppedEvents = Math.max(amount(world.lastPhase?.eventsDropped ?? 0, 'phase dropped event count'),
    amount(world.eventsDropped ?? 0, 'current dropped event count'));
  if (trade.droppedEvents) trade.complete = false;
  trade.products = [...products].sort();
  for (const row of Object.values(tiers)) row.fulfillmentComplete &&= !trade.droppedEvents;
  return { trade, tiers };
}
function basketPrices(trade) {
  const config = trade.config, prices = {}, samples = {};
  let coverage = 0;
  for (const entry of config.basket) {
    const row = trade.byBasketItem[entry.itemId];
    const eligible = trade.complete && row?.trades >= config.minTrades && row.units >= config.minVolume
      && row.participants.length >= config.minParticipants;
    samples[entry.itemId] = { trades: row?.trades || 0, units: row?.units || 0, participantsAtLeast: row?.participants.length || 0, eligible: !!eligible };
    if (eligible) { prices[entry.itemId] = row.grossValue / row.units; coverage += entry.weight; }
  }
  return { prices, samples, coverage, eligible: coverage + 1e-12 >= config.minCoverage,
    complete: trade.complete, source: 'Executed non-self player auction fills only' };
}
function priceIndex(before, after) {
  const sameBasket = JSON.stringify(before.config.basket) === JSON.stringify(after.config.basket);
  if (!sameBasket) return { value: null, changePct: null, coverage: 0, reason: 'basket-changed' };
  const a = basketPrices(before), b = basketPrices(after);
  let coverage = 0, weighted = 0;
  for (const entry of before.config.basket) if (a.prices[entry.itemId] > 0 && b.prices[entry.itemId] > 0) {
    coverage += entry.weight; weighted += entry.weight * b.prices[entry.itemId] / a.prices[entry.itemId];
  }
  const minimum = Math.max(before.config.minCoverage, after.config.minCoverage);
  const value = a.complete && b.complete && coverage + 1e-12 >= minimum ? 100 * weighted / coverage : null;
  return { value, changePct: value === null ? null : value - 100, coverage,
    reason: value === null ? !a.complete || !b.complete ? 'event-coverage-incomplete' : 'insufficient-executed-trades' : 'measured',
    method: 'Fixed weight mean of matched SKU executed VWAP price relatives; excludes absent basket weight' };
}
function observe(world, events = world.events || []) {
  if (!Array.isArray(events)) throw new TypeError('Observation events must be an executed event array');
  const agents = agentsOf(world), config = policy(world);
  const hour = amount(world.hour ?? 0, 'world hour'), at = amount(world.now, 'world timestamp');
  const eventHour = world.lastPhase?.hour ?? hour;
  const event = tradeSnapshot(world, events, config, eventHour), money = moneySnapshot(world, agents);
  const owners = ownerSnapshot(world, agents), production = {};
  const items = world.items instanceof Map ? world.items : new Map((world.catalogs?.itemCatalog?.items || []).map(row => [row.id, row]));
  for (let tier = 1; tier <= 5; tier++) production[tier] = { manufacturedUnits: 0, manufacturedProducts: 0,
    manufacturedGearUnits: 0, manufacturedGearProducts: 0,
    recycledMaterialUnits: 0, stockUnits: 0, stockProducts: 0, ...event.tiers[tier] };
  for (const [id, row] of dict(world.book?.itemFlows?.byItem)) {
    const item = items.get(id); if (!item) continue;
    const tier = production[tierOf(item)], crafted = counter(row, 'crafted');
    tier.manufacturedUnits = sum([tier.manufacturedUnits, crafted]); tier.manufacturedProducts += crafted > 0 ? 1 : 0;
    if (['weapons', 'armor'].includes(item.category)) {
      tier.manufacturedGearUnits = sum([tier.manufacturedGearUnits, crafted]); tier.manufacturedGearProducts += crafted > 0 ? 1 : 0;
    }
    tier.recycledMaterialUnits = sum([tier.recycledMaterialUnits, counter(row, 'recycled')]);
  }
  for (const [id, lots] of dict(world.book?.stock)) {
    const tier = production[tierOf(items.get(id))], units = sum((lots || []).map(row => amount(row.qty ?? 1, 'warehouse stock')));
    tier.stockUnits = sum([tier.stockUnits, units]); tier.stockProducts += units > 0 ? 1 : 0;
  }
  for (const row of Object.values(production)) row.fulfillmentRate = row.fulfillmentComplete ? ratio(row.fulfilled, row.requested) : null;
  return { version: VERSION, hour, at, eventHour, money, owners, production,
    trade: { ...event.trade, basket: basketPrices(event.trade) },
    moneyPerActiveHour: { netCreated: ratio(money.netCreated, owners.onlineActiveHours),
      emitted: ratio(money.issued, owners.onlineActiveHours), burned: ratio(money.burned, owners.onlineActiveHours) } };
}
function boundedHistory(history, current) {
  const rows = Array.isArray(history) ? history : history?.samples || [];
  if (!Array.isArray(rows)) throw new TypeError('Invalid persisted observation history');
  const byHour = new Map();
  for (const row of [...rows, current]) {
    if (row?.version !== VERSION) throw new Error('Unsupported observation history');
    amount(row.hour, 'history hour'); amount(row.at, 'history timestamp');
    if (row.hour > current.hour || row.at > current.at) throw new Error('Observation history is from the future');
    if (row.hour >= current.hour - MAX_HOURS) byHour.set(row.hour, copy(row));
  }
  const samples = [...byHour.values()].sort((a, b) => a.hour - b.hour);
  for (let i = 1; i < samples.length; i++) if (samples[i].at < samples[i - 1].at) throw new Error('Observation clock moved backwards');
  return { version: VERSION, samples: samples.slice(-(MAX_HOURS + 1)), maxHours: MAX_HOURS };
}
function mergeTrades(rows, config) {
  const trade = emptyTrade(config), products = new Set();
  for (const row of rows) {
    if (JSON.stringify(row.trade.config) !== JSON.stringify(config)) throw new Error('Fixed price basket policy changed within observation history');
    const input = row.trade;
    for (const field of ['executedTransactions', 'units', 'grossValue', 'tax', 'fees', 'sellerNet', 'droppedEvents'])
      trade[field] = sum([trade[field], amount(input[field], field)]);
    trade.complete &&= input.complete;
    for (const [key, value] of Object.entries(input.excluded)) trade.excluded[key] = sum([trade.excluded[key], value]);
    for (const id of input.products) products.add(id);
    for (const [id, item] of Object.entries(input.byBasketItem)) {
      const out = trade.byBasketItem[id] ||= { trades: 0, units: 0, grossValue: 0, participants: [] };
      for (const key of ['trades', 'units', 'grossValue']) out[key] = sum([out[key], item[key]]);
      out.participants = mergeParticipants(out.participants, item.participants);
    }
  }
  trade.products = [...products].sort(); return { ...trade, basket: basketPrices(trade) };
}
function windowSummary(samples, hours, current) {
  const firstHour = current.hour - hours;
  const baseline = samples.filter(row => row.hour <= firstHour).at(-1) || samples[0];
  const rows = samples.filter(row => row.hour > baseline.hour);
  const completeHours = rows.length === current.hour - baseline.hour && rows.every((row, index) => row.hour === baseline.hour + index + 1);
  const delta = field => {
    if (current.money[field] === null || baseline.money[field] === null) return null;
    const value = current.money[field] - baseline.money[field];
    if (value < 0 && ['issued', 'burned', 'transferred'].includes(field)) throw new Error(`Cumulative monetary counter reset: ${field}`);
    return value;
  };
  const money = { issued: delta('issued'), burned: delta('burned'), transferred: delta('transferred'),
    custodyChange: delta('custody'), transfersComplete: current.money.transfersComplete && baseline.money.transfersComplete };
  money.netCreated = money.issued - money.burned; money.difference = money.netCreated - money.custodyChange;
  money.bySource = Object.fromEntries(Object.entries(current.money.bySource).map(([id, head]) => [id,
    Object.fromEntries(['issued', 'burned', 'transferred'].map(key => {
      const value = head[key] - (baseline.money.bySource[id]?.[key] || 0);
      if (value < 0) throw new Error(`Monetary source reset: ${id}/${key}`);
      return [key, value];
    }))]));
  const activeHours = current.owners.onlineActiveHours !== null && baseline.owners.onlineActiveHours !== null
    ? current.owners.onlineActiveHours - baseline.owners.onlineActiveHours : null;
  if (activeHours !== null && activeHours < 0) throw new Error('Cumulative individual activity time reset');
  const trade = mergeTrades(rows, current.trade.config);
  trade.complete &&= completeHours;
  trade.basket = basketPrices(trade);
  const production = Object.fromEntries([1, 2, 3, 4, 5].map(tier => {
    const row = { requested: sum(rows.map(snapshot => snapshot.production[tier].requested)),
      fulfilled: sum(rows.map(snapshot => snapshot.production[tier].fulfilled)),
      requests: sum(rows.map(snapshot => snapshot.production[tier].requests)),
      nonStockRequested: sum(rows.map(snapshot => snapshot.production[tier].nonStockRequested)),
      nonStockFulfilled: sum(rows.map(snapshot => snapshot.production[tier].nonStockFulfilled)),
      unclassifiedRequested: sum(rows.map(snapshot => snapshot.production[tier].unclassifiedRequested)),
      procuredGearUnits: sum(rows.map(snapshot => snapshot.production[tier].procuredGearUnits)),
      manufacturedUnits: current.production[tier].manufacturedUnits - baseline.production[tier].manufacturedUnits,
      manufacturedGearUnits: current.production[tier].manufacturedGearUnits - baseline.production[tier].manufacturedGearUnits,
      recycledMaterialUnits: current.production[tier].recycledMaterialUnits - baseline.production[tier].recycledMaterialUnits,
      stockUnits: current.production[tier].stockUnits, stockProducts: current.production[tier].stockProducts,
      manufacturedProductsCumulative: current.production[tier].manufacturedProducts,
      manufacturedGearProductsCumulative: current.production[tier].manufacturedGearProducts,
      fulfillmentComplete: completeHours && rows.every(snapshot => snapshot.production[tier].fulfillmentComplete) };
    if (row.manufacturedUnits < 0 || row.recycledMaterialUnits < 0) throw new Error('Cumulative production counter reset');
    row.fulfillmentRate = row.fulfillmentComplete ? ratio(row.fulfilled, row.requested) : null;
    return [tier, row];
  }));
  const split = Math.floor(rows.length / 2);
  const measured = rows.length >= 2 && completeHours
    ? { ...priceIndex(mergeTrades(rows.slice(0, split), current.trade.config), mergeTrades(rows.slice(split), current.trade.config)),
      referenceHours: [rows[0].hour, rows[split - 1].hour], currentHours: [rows[split].hour, rows.at(-1).hour] }
    : { value: null, changePct: null, coverage: 0, reason: 'two-distinct-qualified-periods-required' };
  return { requestedHours: hours, observedHours: current.hour - baseline.hour,
    fromHour: baseline.hour, throughHour: current.hour, continuousHourlyCoverage: completeHours,
    fullWindow: completeHours && current.hour - baseline.hour >= hours, activeHours,
    money, moneyPerActiveHour: { emitted: ratio(money.issued, activeHours), burned: ratio(money.burned, activeHours),
      netCreated: ratio(money.netCreated, activeHours) },
    trade: { ...trade, grossPerActiveHour: ratio(trade.grossValue, activeHours), priceIndex: measured }, production };
}
function summarize(world, history = []) {
  const current = observe(world), retained = boundedHistory(history, current);
  return { version: VERSION, current, history: retained,
    windows: { '7d': windowSummary(retained.samples, 168, current), '30d': windowSummary(retained.samples, 720, current) },
    semantics: [
      'Emissions, burns and transfers are separate cumulative native heads; funded treasury is procurement permission, excluded from custody.',
      'Retained/offline owners keep their currency. Their wealth is not spendable liquidity of an active poor owner.',
      'Manufactured units and distinct manufactured SKU counts come from crafted item flows; accepted/repeated procurement is circulation, never new production.',
      'Turnover is gross value/units of executed non-self auction fills; price measurements additionally require fixed basket coverage and distinct participant/sample guards.',
      'At most 720 hourly intervals plus one starting counter boundary are retained. Gaps and dropped event streams are explicit; this report does not assert full game coverage.'
    ] };
}
function compare(a, b) {
  const left = a.current || a, right = b.current || b;
  if (!left.money || !right.money || !left.trade || !right.trade) throw new Error('Comparison requires observation snapshots or summaries');
  const leftTrades = a.windows?.['30d']?.trade || left.trade, rightTrades = b.windows?.['30d']?.trade || right.trade;
  const leftProduction = a.windows?.['30d']?.production || left.production;
  const rightProduction = b.windows?.['30d']?.production || right.production;
  return { money: { issued: right.money.issued - left.money.issued, burned: right.money.burned - left.money.burned,
      transferred: left.money.transferred === null || right.money.transferred === null ? null : right.money.transferred - left.money.transferred,
      custody: right.money.custody - left.money.custody },
    owners: { persistent: right.owners.persistentOwners - left.owners.persistentOwners,
      active: right.owners.activeOwners - left.owners.activeOwners,
      retained: right.owners.persistentRetainedOwners - left.owners.persistentRetainedOwners },
    wealth: { gini: left.owners.wealth.gini === null || right.owners.wealth.gini === null ? null : right.owners.wealth.gini - left.owners.wealth.gini,
      p50: left.owners.wealth.p50 === null || right.owners.wealth.p50 === null ? null : right.owners.wealth.p50 - left.owners.wealth.p50,
      p90: left.owners.wealth.p90 === null || right.owners.wealth.p90 === null ? null : right.owners.wealth.p90 - left.owners.wealth.p90,
      top10Share: left.owners.wealth.top10Share === null || right.owners.wealth.top10Share === null
        ? null : right.owners.wealth.top10Share - left.owners.wealth.top10Share },
    turnover: { grossValue: rightTrades.grossValue - leftTrades.grossValue, units: rightTrades.units - leftTrades.units },
    production: Object.fromEntries([1, 2, 3, 4, 5].map(tier => [tier, {
      stockUnits: rightProduction[tier].stockUnits - leftProduction[tier].stockUnits,
      fulfillmentRateA: leftProduction[tier].fulfillmentRate, fulfillmentRateB: rightProduction[tier].fulfillmentRate,
      manufacturedGearUnits: rightProduction[tier].manufacturedGearUnits - leftProduction[tier].manufacturedGearUnits,
      procuredGearUnits: rightProduction[tier].procuredGearUnits - leftProduction[tier].procuredGearUnits }])),
    priceIndex: priceIndex(leftTrades, rightTrades) };
}
module.exports = { VERSION, MAX_HOURS, observe, summarize, compare, distribution };
