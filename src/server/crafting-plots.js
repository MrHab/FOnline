'use strict';

const buildingTiers = require('./building-tiers');
const retiredRepairStation = require('./retired-repair-station');

/**
 * Участки поселений экономики v3 (библия 14.5, KRM-22): каждый станок
 * поселения — столицы, аванпоста или мастерской — участок, которым владеет
 * поселение. Право аренды разыгрывается на торгах:
 * ставки открыты, пока участок свободен или до конца аренды осталось меньше
 * срока торгов; победитель получает участок на leaseDays, ставка сгорает, а
 * перебитые ставки возвращаются владельцам. Арендатор назначает плату за
 * пользование станком — долю стоимости результата, она уходит ему; сам он
 * работает бесплатно. Станок строит сам арендатор за материалы; при переходе
 * участка к другому игроку станок остаётся на месте, а строителю город
 * возвращает долю авторской стоимости затраченных материалов, зафиксированную
 * при постройке, — один
 * раз, тому, кто за него платил. Свободный участок берёт высокую плату
 * поселения, и она сгорает. Станок участка возвращает часть материалов:
 * 1 − 1/(1 + бонус/100), бонус участка 18, профильный регион +15.
 *
 * Модуль не знает о сервере: время, цены и случайность передаются снаружи.
 */

const CRAFTING_PLOTS_VERSION = 2;
const HOUR_MS = 3600000;

function monetaryValue(value = 0) {
  const amount = Math.floor(Number(value));
  return Number.isSafeInteger(amount) && amount >= 0 ? amount : 0;
}

function monetaryMetrics(input = {}) {
  return { ...(input && typeof input === 'object' && !Array.isArray(input) ? input : {}),
    issued: monetaryValue(input?.issued), burned: monetaryValue(input?.burned),
    transferred: monetaryValue(input?.transferred) };
}

function moneySum(left, right) {
  if (!Number.isSafeInteger(left) || left < 0 || !Number.isSafeInteger(right) || right < 0
    || !Number.isSafeInteger(left + right)) throw new RangeError('Plot currency exceeds the safe integer range');
  return left + right;
}

function nextMonetaryMetrics(state, delta = {}) {
  const metrics = monetaryMetrics(state.metrics);
  for (const field of ['issued', 'burned', 'transferred']) metrics[field] = moneySum(metrics[field], delta[field] || 0);
  return metrics;
}

function payoutPlan(state, credits, burned = 0) {
  let issued = 0, transferred = 0;
  const totals = new Map();
  for (const row of credits) {
    const field = row.kind === 'issued' ? 'issued' : 'transferred';
    if (field === 'issued') issued = moneySum(issued, row.amount);
    else transferred = moneySum(transferred, row.amount);
    totals.set(row.characterId, moneySum(totals.get(row.characterId) || 0, row.amount));
  }
  for (const [characterId, amount] of totals) moneySum(monetaryValue(state.payouts?.[characterId]), amount);
  return nextMonetaryMetrics(state, { issued, transferred, burned });
}

const DEFAULT_CONFIG = Object.freeze({
  leaseDays: 7,
  auctionHours: 24,
  // Ставка в последние минуты продлевает торги, чтобы участок не уводили в
  // последнюю секунду.
  extendMinutes: 5,
  minBid: 100,
  bidStepPct: 0.05,
  defaultFeePct: 0.05,
  maxFeePct: 0.3,
  unleasedFeePct: 0.15,
  plotBonus: 18,
  regionBonus: 15,
  premiumFocusBonus: 59,
  // Доля авторской стоимости материалов, которую город возвращает строителю,
  // когда участок со станком уходит к другому игроку.
  stationRefundPct: 0.5,
  stationCosts: Object.freeze({}),
  regions: Object.freeze({}),
  excludedLocations: Object.freeze(['tutorialCaravanYard', 'personalBase'])
});

function finite(value, fallback, min, max) {
  const number = Number(value);
  if (!Number.isFinite(number)) return fallback;
  return Math.min(max, Math.max(min, number));
}

function safeId(value = '', limit = 64) {
  return String(value || '').replace(/[^a-zA-Z0-9_-]/g, '').slice(0, limit);
}

function normalizeCraftingPlotConfig(input = {}) {
  const src = input && typeof input === 'object' ? input : {};
  const regions = {};
  for (const [locationId, stations] of Object.entries(src.regions && typeof src.regions === 'object' ? src.regions : {})) {
    const id = safeId(locationId);
    const list = (Array.isArray(stations) ? stations : []).map(value => safeId(value, 32)).filter(Boolean);
    if (id && list.length) regions[id] = Object.freeze(list);
  }
  const stationCosts = {};
  for (const [station, cost] of Object.entries(src.stationCosts && typeof src.stationCosts === 'object' ? src.stationCosts : {})) {
    const id = safeId(station, 32);
    const rows = {};
    for (const [itemId, qty] of Object.entries(cost && typeof cost === 'object' ? cost : {})) {
      const item = safeId(itemId, 64);
      const amount = Math.floor(finite(qty, 0, 0, 1e6));
      if (item && amount > 0) rows[item] = amount;
    }
    if (id && Object.keys(rows).length) stationCosts[id] = Object.freeze(rows);
  }
  const excluded = Array.isArray(src.excludedLocations) ? src.excludedLocations : DEFAULT_CONFIG.excludedLocations;
  const maxFeePct = finite(src.maxFeePct, DEFAULT_CONFIG.maxFeePct, 0, 5);
  return Object.freeze({
    leaseDays: finite(src.leaseDays, DEFAULT_CONFIG.leaseDays, 0.01, 365),
    auctionHours: finite(src.auctionHours, DEFAULT_CONFIG.auctionHours, 0.01, 24 * 30),
    extendMinutes: finite(src.extendMinutes, DEFAULT_CONFIG.extendMinutes, 0, 120),
    minBid: Math.floor(finite(src.minBid, DEFAULT_CONFIG.minBid, 1, 1e9)),
    bidStepPct: finite(src.bidStepPct, DEFAULT_CONFIG.bidStepPct, 0, 10),
    defaultFeePct: finite(src.defaultFeePct, DEFAULT_CONFIG.defaultFeePct, 0, maxFeePct),
    maxFeePct,
    unleasedFeePct: finite(src.unleasedFeePct, DEFAULT_CONFIG.unleasedFeePct, 0, 5),
    plotBonus: finite(src.plotBonus, DEFAULT_CONFIG.plotBonus, 0, 1000),
    regionBonus: finite(src.regionBonus, DEFAULT_CONFIG.regionBonus, 0, 1000),
    premiumFocusBonus: finite(src.premiumFocusBonus, DEFAULT_CONFIG.premiumFocusBonus, 0, 1000),
    stationRefundPct: finite(src.stationRefundPct, DEFAULT_CONFIG.stationRefundPct, 0, 1),
    stationCosts: Object.freeze(stationCosts),
    regions: Object.freeze(regions),
    excludedLocations: Object.freeze(excluded.map(value => safeId(value)).filter(Boolean))
  });
}

function plotIdFor(locationId = '', objectId = '') {
  const location = safeId(locationId);
  const object = safeId(objectId, 96);
  return location && object ? `${location}__${object}` : '';
}

function cleanPerson(input = null) {
  const characterId = safeId(input?.characterId, 96);
  if (!characterId) return null;
  return { characterId, name: String(input?.name || '').slice(0, 48) };
}

function cleanTime(value) {
  return Math.max(0, Math.floor(Number(value) || 0));
}

function cleanCost(input = null) {
  const rows = {};
  for (const [itemId, qty] of Object.entries(input && typeof input === 'object' ? input : {})) {
    const item = safeId(itemId, 64);
    const amount = Math.max(0, Math.floor(Number(qty) || 0));
    if (item && amount > 0) rows[item] = amount;
  }
  return Object.keys(rows).length ? rows : null;
}

function cleanStationRefund(input, plotId = '') {
  const generation = typeof input?.generation === 'string' && input.generation.length > 0
    && input.generation.length <= 200 && /^[a-zA-Z0-9_:-]+$/.test(input.generation)
    ? input.generation : `invalid:${plotId}`;
  const prices = {};
  let invalid = input?.invalid === true || input?.version !== 1
    || !Number.isSafeInteger(input?.amount) || input.amount < 0
    || generation !== input?.generation
    || !['builtAuthored', 'legacyAuthored'].includes(input?.source)
    || !input?.prices || typeof input.prices !== 'object' || Array.isArray(input.prices);
  for (const [id, price] of Object.entries(input?.prices || {})) {
    if (safeId(id) !== id || !id || !Number.isSafeInteger(price) || price < 0) invalid = true;
    else prices[id] = price;
  }
  // A damaged saved entitlement is a tombstone, not an invitation to calculate
  // a new legacy payout. Keep the generation and fail closed after restart.
  return { version: 1, amount: invalid ? 0 : input.amount, generation,
    prices, source: invalid ? 'invalid' : input.source, ...(invalid ? { invalid: true } : {}) };
}

function freezeStationRefund(plot, config, priceOf = null, generation = null) {
  if (!plot?.station || !plot.stationOwner || !plot.stationCost) return null;
  if (Object.prototype.hasOwnProperty.call(plot, 'stationRefund')) return plot.stationRefund;
  // A normalizer without the authored catalog must leave a legacy entitlement
  // unresolved rather than permanently freezing it at zero.
  if (typeof priceOf !== 'function') return null;
  const token = generation ?? `legacy:${plot.id}`;
  if (typeof token !== 'string' || token.length === 0 || token.length > 200 || !/^[a-zA-Z0-9_:-]+$/.test(token))
    throw new TypeError('Station compensation requires a stable build generation');
  const prices = {};
  let worth = 0;
  for (const [id, qty] of Object.entries(plot.stationCost)) {
    if (id === 'silver') continue;
    const price = priceOf(id, plot);
    if (!Number.isSafeInteger(qty) || qty <= 0 || !Number.isSafeInteger(price) || price < 0)
      throw new TypeError('Station compensation requires safe authored quantities and prices');
    const line = qty * price;
    if (!Number.isSafeInteger(line) || !Number.isSafeInteger(worth + line))
      throw new RangeError('Station compensation value exceeds the safe integer range');
    worth += line;
    prices[id] = price;
  }
  const pct = config.stationRefundPct;
  const amount = Math.floor(worth * pct);
  if (!Number.isFinite(pct) || pct < 0 || pct > 1 || !Number.isSafeInteger(amount) || amount < 0)
    throw new RangeError('Station compensation amount must be finite and safe');
  plot.stationRefund = { version: 1, amount, generation: token, prices,
    source: generation === null ? 'legacyAuthored' : 'builtAuthored' };
  return plot.stationRefund;
}

function sanitizePlot(input = {}, id = '', config = DEFAULT_CONFIG) {
  const src = retiredRepairStation.cityPlot(input && typeof input === 'object' ? input : {});
  const lessee = cleanPerson(src.lessee);
  const bidder = cleanPerson(src.bid);
  const amount = monetaryValue(src.bid?.amount);
  const plot = {
    id,
    locationId: safeId(src.locationId),
    objectId: safeId(src.objectId, 96),
    station: safeId(src.station, 32),
    // Строитель станка и материалы, которые он на него потратил: по ним город
    // считает возврат, когда участок переходит к другому игроку.
    stationOwner: src.station ? cleanPerson(src.stationOwner) : null,
    stationCost: src.station ? cleanCost(src.stationCost) : null,
    lessee,
    leaseStartsAt: lessee ? cleanTime(src.leaseStartsAt) : 0,
    leaseEndsAt: lessee ? cleanTime(src.leaseEndsAt) : 0,
    feePct: finite(src.feePct, config.defaultFeePct, 0, config.maxFeePct),
    bid: bidder && amount > 0 ? { ...bidder, amount, at: cleanTime(src.bid.at) } : null,
    auctionEndsAt: bidder && amount > 0 ? cleanTime(src.auctionEndsAt) : 0,
    earned: monetaryValue(src.earned)
  };
  if (plot.station && plot.stationOwner && plot.stationCost
    && Object.prototype.hasOwnProperty.call(src, 'stationRefund'))
    plot.stationRefund = cleanStationRefund(src.stationRefund, id);
  Object.assign(plot, buildingTiers.normalizeBuildingState(src, { legacyTier: plot.station ? 5 : 1 }));
  if (plot.station && plot.stationOwner && plot.stationCost && Object.prototype.hasOwnProperty.call(src, 'stationUpgradeRefunds')) {
    if (!Array.isArray(src.stationUpgradeRefunds) || src.stationUpgradeRefunds.length > 4)
      throw new TypeError('Invalid station upgrade compensation history');
    plot.stationUpgradeRefunds = src.stationUpgradeRefunds.map(row => cleanStationRefund(row, id));
  }
  return plot;
}

function normalizeCraftingPlotState(input = {}, config = DEFAULT_CONFIG, priceOf = null) {
  const src = input && typeof input === 'object' && !Array.isArray(input) ? input : {};
  const plots = {};
  for (const [rawId, row] of Object.entries(src.plots && typeof src.plots === 'object' ? src.plots : {})) {
    const id = String(rawId || '').replace(/[^a-zA-Z0-9_-]/g, '').slice(0, 170);
    if (id) {
      plots[id] = sanitizePlot(row, id, config);
      freezeStationRefund(plots[id], config, priceOf);
    }
  }
  const payouts = {};
  for (const [characterId, amount] of Object.entries(src.payouts && typeof src.payouts === 'object' ? src.payouts : {})) {
    const key = safeId(characterId, 96);
    const value = monetaryValue(amount);
    if (key && value > 0) payouts[key] = value;
  }
  return { version: CRAFTING_PLOTS_VERSION, plots, payouts, metrics: monetaryMetrics(src.metrics) };
}

/** Участок станка: создаётся при первом обращении, владелец — поселение. */
function ensurePlot(state, config, { locationId = '', objectId = '', station = '' } = {}) {
  station = retiredRepairStation.canonicalStation(station);
  const id = plotIdFor(locationId, objectId);
  if (!id) return null;
  if (!state.plots[id]) {
    state.plots[id] = sanitizePlot({ locationId, objectId, station, ...buildingTiers.normalizeBuildingState({}) }, id, config);
  } else if (station && !state.plots[id].station) {
    state.plots[id].station = safeId(station, 32);
    Object.assign(state.plots[id], buildingTiers.normalizeBuildingState({}));
  }
  return state.plots[id];
}

function leaseActive(plot, now = Date.now()) {
  return !!plot?.lessee && Number(plot.leaseEndsAt) > Number(now);
}

/** Торги открыты, пока участок свободен или аренда кончается в пределах срока торгов. */
function auctionOpen(plot, config, now = Date.now()) {
  if (!plot) return false;
  if (!leaseActive(plot, now)) return true;
  return Number(plot.leaseEndsAt) - Number(now) <= config.auctionHours * HOUR_MS;
}

function minNextBid(plot, config) {
  if (!plot?.bid) return config.minBid;
  return Math.max(config.minBid, Math.ceil(plot.bid.amount * (1 + config.bidStepPct)), plot.bid.amount + 1);
}

function creditPayout(state, characterId = '', amount = 0, options = {}) {
  const key = safeId(characterId, 96);
  const value = Math.max(0, Math.floor(Number(amount) || 0));
  if (!Number.isSafeInteger(value) || value < 0) throw new RangeError('Plot payout must be a safe nonnegative integer');
  if (!key || value <= 0) return 0;
  const metrics = payoutPlan(state, [{ characterId: key, amount: value, kind: options.kind }]);
  state.payouts[key] = moneySum(monetaryValue(state.payouts[key]), value);
  state.metrics = metrics;
  return value;
}

/** Забрать выплаты игрока (не больше limit). Возвращает сумму. */
function takePayout(state, characterId = '', limit = Infinity) {
  const key = safeId(characterId, 96);
  const pending = key ? state.payouts[key] || 0 : 0;
  const requested = limit === Infinity ? pending : Math.floor(Number(limit));
  if (!Number.isSafeInteger(requested) || requested < 0) return 0;
  const amount = Math.max(0, Math.min(pending, requested));
  if (amount <= 0) return 0;
  const metrics = nextMonetaryMetrics(state, { transferred: amount });
  if (amount >= pending) delete state.payouts[key];
  else state.payouts[key] = pending - amount;
  state.metrics = metrics;
  return amount;
}

// The server calls this only AFTER actually charging an unleased workshop's
// craft fee. plotCraftFee() is a quote and cannot prove that a payment occurred.
function recordUnleasedCraftFee(state, amount = 0) {
  const value = Math.floor(Number(amount) || 0);
  if (!Number.isSafeInteger(value) || value < 0) throw new RangeError('Workshop fee must be a safe nonnegative integer');
  if (value > 0) state.metrics = nextMonetaryMetrics(state, { burned: value });
  return value;
}

/**
 * Ставка на аренду. Марки ставки сервер уже снял с игрока; перебитая ставка
 * возвращается прежнему участнику выплатой. Возвращает { ok, plot, refunded }.
 */
function placePlotBid(state, config, plotId = '', bidder = {}, amount = 0, now = Date.now()) {
  const plot = state.plots[plotId];
  const person = cleanPerson(bidder);
  const value = Math.floor(Number(amount) || 0);
  if (!plot) return { ok: false, error: 'Такого участка нет.' };
  if (!person) return { ok: false, error: 'Участник торгов не опознан.' };
  if (!Number.isSafeInteger(value) || value <= 0) return { ok: false, error: 'Ставка должна быть безопасным положительным целым.' };
  if (!auctionOpen(plot, config, now)) {
    return { ok: false, error: 'Торги откроются за сутки до конца нынешней аренды.' };
  }
  if (plot.bid?.characterId === person.characterId) return { ok: false, error: 'Ваша ставка уже лидирует.' };
  const minimum = minNextBid(plot, config);
  if (value < minimum) return { ok: false, error: `Ставка не меньше ${minimum} марок.` };
  const metrics = nextMonetaryMetrics(state, { transferred: moneySum(value, plot.bid?.amount || 0) });
  let refunded = null;
  if (plot.bid) {
    creditPayout(state, plot.bid.characterId, plot.bid.amount);
    refunded = { characterId: plot.bid.characterId, amount: plot.bid.amount };
  }
  const baseEnd = leaseActive(plot, now) ? Number(plot.leaseEndsAt) : Number(now) + config.auctionHours * HOUR_MS;
  const extendMs = config.extendMinutes * 60000;
  let endsAt = plot.auctionEndsAt > 0 ? plot.auctionEndsAt : baseEnd;
  if (extendMs > 0 && endsAt - Number(now) < extendMs) endsAt = Number(now) + extendMs;
  plot.bid = { ...person, amount: value, at: Math.floor(Number(now)) };
  plot.auctionEndsAt = Math.floor(endsAt);
  state.metrics = metrics;
  return { ok: true, plot, refunded };
}

/** Арендатор меняет плату за пользование станком. */
function setPlotFee(state, config, plotId = '', characterId = '', feePct = 0, now = Date.now()) {
  const plot = state.plots[plotId];
  if (!plot) return { ok: false, error: 'Такого участка нет.' };
  if (!leaseActive(plot, now) || plot.lessee.characterId !== safeId(characterId, 96)) {
    return { ok: false, error: 'Плату назначает только арендатор участка.' };
  }
  const value = Number(feePct);
  if (!Number.isFinite(value) || value < 0 || value > config.maxFeePct) {
    return { ok: false, error: `Плата — от 0 до ${Math.round(config.maxFeePct * 100)}% стоимости изделия.` };
  }
  plot.feePct = Number(value.toFixed(4));
  return { ok: true, plot };
}

/** Материалы станка по настройкам: сколько и чего стоит его постройка. */
function stationBuildCost(config, station = '') {
  const cost = config.stationCosts?.[safeId(station, 32)];
  return cost ? { ...cost } : null;
}

/**
 * Read the existing compensation. Prices and percentages cannot revalue it
 * during handover; the author valuation was frozen when materials were spent.
 */
function stationRefundValue(plot) {
  if (!plot?.station || !plot.stationOwner || !plot.stationCost) return 0;
  if (!Object.prototype.hasOwnProperty.call(plot, 'stationRefund'))
    throw new Error('Station compensation must be frozen with authored prices before settlement');
  const refund = cleanStationRefund(plot.stationRefund, plot.id);
  return (plot.stationUpgradeRefunds || []).reduce((amount, row) => {
    const extra = cleanStationRefund(row, plot.id);
    return moneySum(amount, extra.invalid ? 0 : extra.amount);
  }, refund.invalid ? 0 : refund.amount);
}

function stationEffects(plot = {}, policy = buildingTiers.DEFAULT_POLICY) {
  if (!plot.station || !policy.types.city?.[plot.station]) return {};
  const state = buildingTiers.normalizeBuildingState(plot, { legacyTier: 5 });
  return buildingTiers.effectsFor(policy, { scope: 'city', typeId: plot.station, tier: state.buildingTier });
}

// The owner wrapper has already collected paidCost. Every material tranche is
// valued once at that payment's prices; fees never enter compensation.
function applyStationUpgrade(plot, quote, { policy = buildingTiers.DEFAULT_POLICY, paidCost,
  config = DEFAULT_CONFIG, priceOf, generation, payer = null } = {}) {
  const owner = cleanPerson(payer || plot.stationOwner);
  if (!owner || plot.stationOwner && plot.stationOwner.characterId !== owner.characterId)
    return { ok: false, reason: 'refund-owner-conflict', error: 'Не подтверждён владелец материалов станка.' };
  let current;
  try { current = { ...plot, ...buildingTiers.normalizeBuildingState(plot, { legacyTier: 5 }) }; }
  catch (_) { return { ok: false, reason: 'invalid-state', error: 'Повреждено состояние улучшения станка.' }; }
  const applied = buildingTiers.applyUpgrade(current, quote, { policy, scope: 'city', typeId: plot.station, paidCost });
  if (!applied.ok) return applied;
  try {
    if (typeof priceOf !== 'function' || typeof generation !== 'string' || !/^[a-zA-Z0-9_:-]{1,180}$/.test(generation))
      throw new TypeError('Missing upgrade compensation evidence');
    const next = applied.next;
    if (!plot.stationOwner) {
      next.stationOwner = owner;
      next.stationCost = {};
      next.stationRefund = { version: 1, amount: 0, generation: `${generation}:foundation`, prices: {}, source: 'builtAuthored' };
      next.stationUpgradeRefunds = [];
    } else {
      freezeStationRefund(next, config, priceOf);
      if (next.stationRefund?.invalid) throw new TypeError('Invalid original station compensation');
      next.stationUpgradeRefunds = [...(plot.stationUpgradeRefunds || [])];
    }
    const tranche = { id: plot.id, station: plot.station, stationOwner: owner, stationCost: applied.materials };
    freezeStationRefund(tranche, config, priceOf, generation);
    if (next.stationUpgradeRefunds.length >= 4 || next.stationUpgradeRefunds.some(row => row.generation === generation))
      throw new TypeError('Duplicate station upgrade compensation');
    next.stationUpgradeRefunds.push(tranche.stationRefund);
    next.stationCost = buildingTiers.mergeMaterials(next.stationCost || {}, applied.materials);
    return { ...applied, next };
  } catch (_) { return { ok: false, reason: 'refund-evidence-unconfirmed', error: 'Не подтверждена компенсация материалов улучшения.' }; }
}

/**
 * Участки мест, которые перестали быть городами («Баланс», библия 4.4):
 * аукциона участков там больше нет. Ставка возвращается участнику, строитель
 * станка получает возврат, как при смене арендатора, а сам участок исчезает.
 * Возвращает список изменений.
 */
function retireLocationPlots(state, config, locationIds = [], priceOf = null) {
  const retired = new Set(locationIds.map(id => safeId(id)).filter(Boolean));
  const changes = [];
  const credits = [];
  for (const plot of Object.values(state.plots)) if (retired.has(plot.locationId)) {
    freezeStationRefund(plot, config, priceOf);
    const refund = stationRefundValue(plot);
    if (plot.bid) credits.push({ characterId: plot.bid.characterId, amount: plot.bid.amount });
    if (refund > 0) credits.push({ characterId: plot.stationOwner.characterId, amount: refund, kind: 'issued' });
  }
  const metrics = payoutPlan(state, credits);
  for (const [id, plot] of Object.entries(state.plots)) {
    if (!retired.has(plot.locationId)) continue;
    freezeStationRefund(plot, config, priceOf);
    const refund = stationRefundValue(plot);
    if (plot.bid) {
      creditPayout(state, plot.bid.characterId, plot.bid.amount);
      changes.push({ plotId: id, kind: 'bidReturned', characterId: plot.bid.characterId, refund: plot.bid.amount });
    }
    if (refund > 0) {
      creditPayout(state, plot.stationOwner.characterId, refund, { kind: 'issued' });
      changes.push({ plotId: id, kind: 'stationRefunded', characterId: plot.stationOwner.characterId, refund });
    }
    changes.push({ plotId: id, kind: 'retired', characterId: plot.lessee?.characterId || '' });
    delete state.plots[id];
  }
  state.metrics = metrics;
  return changes;
}

/**
 * Итоги торгов и конец аренды. Победитель получает участок: если он уже
 * арендатор — продлевает, иначе аренда начинается сейчас (или с конца
 * текущей). Возвращает список изменений.
 */
function settleCraftingPlots(state, config, now = Date.now(), options = {}) {
  const changes = [];
  const leaseMs = config.leaseDays * 24 * HOUR_MS;
  let burned = 0;
  const credits = [];
  for (const plot of Object.values(state.plots)) if (plot.bid && Number(plot.auctionEndsAt) <= Number(now)) {
    burned = moneySum(burned, plot.bid.amount);
    if (plot.lessee?.characterId !== plot.bid.characterId && plot.station && plot.stationOwner
      && plot.stationOwner.characterId !== plot.bid.characterId) {
      freezeStationRefund(plot, config, options.priceOf);
      const refund = stationRefundValue(plot);
      if (refund > 0) credits.push({ characterId: plot.stationOwner.characterId, amount: refund, kind: 'issued' });
    }
  }
  const metrics = payoutPlan(state, credits, burned);
  for (const plot of Object.values(state.plots)) {
    if (plot.bid && Number(plot.auctionEndsAt) <= Number(now)) {
      const winner = plot.bid;
      const renewing = plot.lessee?.characterId === winner.characterId;
      // Продление идёт от конца нынешней аренды, новая аренда — не раньше неё.
      const start = Math.max(Number(now), leaseActive(plot, now) ? Number(plot.leaseEndsAt) : 0);
      if (renewing) {
        plot.leaseEndsAt = Math.floor(Math.max(Number(plot.leaseEndsAt), Number(now)) + leaseMs);
      } else {
        // Станок остаётся на участке, но платил за него прежний строитель:
        // город возвращает ему зафиксированную стоимость — один раз.
        if (plot.station && plot.stationOwner && plot.stationOwner.characterId !== winner.characterId) {
          freezeStationRefund(plot, config, options.priceOf);
          const refund = stationRefundValue(plot);
          if (refund > 0) creditPayout(state, plot.stationOwner.characterId, refund, { kind: 'issued' });
          changes.push({
            plotId: plot.id, kind: 'stationRefunded', characterId: plot.stationOwner.characterId, refund
          });
          plot.stationOwner = null;
          plot.stationCost = null;
          delete plot.stationRefund;
          delete plot.stationUpgradeRefunds;
        }
        plot.lessee = { characterId: winner.characterId, name: winner.name };
        plot.leaseStartsAt = Math.floor(start);
        plot.leaseEndsAt = Math.floor(start + leaseMs);
        plot.feePct = config.defaultFeePct;
      }
      plot.bid = null;
      plot.auctionEndsAt = 0;
      changes.push({ plotId: plot.id, kind: renewing ? 'renewed' : 'leased', characterId: winner.characterId, rent: winner.amount });
      continue;
    }
    if (plot.lessee && !leaseActive(plot, now) && !plot.bid) {
      changes.push({ plotId: plot.id, kind: 'expired', characterId: plot.lessee.characterId });
      plot.lessee = null;
      plot.leaseStartsAt = 0;
      plot.leaseEndsAt = 0;
      plot.feePct = config.defaultFeePct;
    }
  }
  state.metrics = metrics;
  return changes;
}

/**
 * Плата за один заказ на станке участка. value — стоимость изделия по базовой
 * цене, baseFee — прежняя комиссия рецепта. Возвращает { fee, payee, leased }:
 * payee — кому уходит плата (null — сгорает).
 */
// Доля стоимости с округлением вверх; произведение сначала округляется до
// миллионных, чтобы 15 × 0,2 не превращалось в 3,0000000000000004 → 4.
function shareOf(worth, pct) {
  return Math.ceil(Number((worth * pct).toFixed(6)));
}

function plotCraftFee(plot, config, userCharacterId = '', value = 0, baseFee = 0, now = Date.now()) {
  const worth = Math.max(0, Number(value) || 0);
  const floor = Math.max(0, Math.floor(Number(baseFee) || 0));
  if (plot && leaseActive(plot, now)) {
    if (plot.lessee.characterId === safeId(userCharacterId, 96)) return { fee: 0, payee: null, leased: true, own: true };
    return { fee: Math.max(floor, shareOf(worth, plot.feePct)), payee: plot.lessee.characterId, leased: true, own: false };
  }
  return { fee: Math.max(floor, shareOf(worth, config.unleasedFeePct)), payee: null, leased: false, own: false };
}

/**
 * Доля возвращённых материалов: 1 − 1/(1 + бонус/100). Профильный бонус даёт
 * станок профиля города или ремесло города (specialized — переработка
 * семейства, которого нет в его угодьях).
 */
function plotReturnRate(config, locationId = '', station = '', premium = false, specialized = false) {
  const regional = specialized || (config.regions[safeId(locationId)] || []).includes(safeId(station, 32));
  const bonus = config.plotBonus + (regional ? config.regionBonus : 0) + (premium ? config.premiumFocusBonus : 0);
  return bonus > 0 ? 1 - 1 / (1 + bonus / 100) : 0;
}

/** Возврат материалов: целая часть гарантирована, дробная — шансом. */
function rollPlotReturns(requirements = [], rate = 0, random = Math.random) {
  const out = [];
  for (const row of Array.isArray(requirements) ? requirements : []) {
    const id = safeId(row?.id);
    const qty = Math.max(0, Number(row?.qty) || 0);
    if (!id || id === 'silver' || qty <= 0 || rate <= 0) continue;
    const exact = qty * rate;
    const amount = Math.floor(exact) + (random() < exact - Math.floor(exact) ? 1 : 0);
    if (amount > 0) out.push({ id, qty: amount });
  }
  return out;
}

/** Публичный вид участка для игрока viewer. */
function publicPlot(plot, config, viewerCharacterId = '', now = Date.now(), policy = buildingTiers.DEFAULT_POLICY) {
  const viewer = safeId(viewerCharacterId, 96);
  const active = leaseActive(plot, now);
  return {
    plotId: plot.id,
    objectId: plot.objectId,
    station: plot.station,
    buildingTier: plot.station ? buildingTiers.tierOf(plot, { legacyTier: 5 }) : 0,
    effects: stationEffects(plot, policy),
    nextUpgrade: plot.station ? buildingTiers.previewUpgrade({ ...plot,
      ...buildingTiers.normalizeBuildingState(plot, { legacyTier: 5 }) }, { policy, scope: 'city', typeId: plot.station }) : null,
    // Станок не принадлежит участку: у него есть строитель, и только ему город
    // вернёт половину, когда участок уйдёт другому.
    stationMine: !!plot.station && plot.stationOwner?.characterId === viewer,
    leased: active,
    lesseeName: active ? plot.lessee.name : '',
    mine: active && plot.lessee.characterId === viewer,
    leaseEndsAt: active ? plot.leaseEndsAt : 0,
    feePct: active ? plot.feePct : config.unleasedFeePct,
    unleasedFeePct: config.unleasedFeePct,
    maxFeePct: config.maxFeePct,
    returnRate: Number(plotReturnRate(config, plot.locationId, plot.station).toFixed(4)),
    // Возврат заказа с фокусом премиума — для переключателя в окне станка.
    focusReturnRate: Number(plotReturnRate(config, plot.locationId, plot.station, true).toFixed(4)),
    auction: {
      open: auctionOpen(plot, config, now),
      highestBid: plot.bid ? plot.bid.amount : 0,
      leading: !!plot.bid && plot.bid.characterId === viewer,
      bidderName: plot.bid ? plot.bid.name : '',
      endsAt: plot.bid ? plot.auctionEndsAt : 0,
      minBid: minNextBid(plot, config)
    }
  };
}

module.exports = {
  CRAFTING_PLOTS_VERSION,
  DEFAULT_CRAFTING_PLOT_CONFIG: DEFAULT_CONFIG,
  normalizeCraftingPlotConfig,
  normalizeCraftingPlotState,
  plotIdFor,
  ensurePlot,
  leaseActive,
  auctionOpen,
  minNextBid,
  creditPayout,
  takePayout,
  recordUnleasedCraftFee,
  placePlotBid,
  setPlotFee,
  settleCraftingPlots,
  retireLocationPlots,
  plotCraftFee,
  stationBuildCost,
  freezeStationRefund,
  stationRefundValue,
  stationEffects,
  applyStationUpgrade,
  plotReturnRate,
  rollPlotReturns,
  publicPlot
};
