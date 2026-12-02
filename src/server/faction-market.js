'use strict';

// Книга ордеров рынка; city-auctions.js хранит отдельную книгу каждой столицы.
// Торговля идёт не
// ставками, а встречными ордерами — как на бирже. Продавец выставляет ордер на
// продажу по цене за штуку, покупатель — ордер на выкуп; совпавшие ордера
// исполняются сразу, частями, по цене того ордера, который стоял в книге
// первым. Мгновенные «купить сейчас» и «продать сейчас» бьют по лучшей цене
// книги.
//
// Размещение ордера стоит сбора, состоявшаяся продажа — налога. Предметы и
// марки лежат на сервере: ордер на продажу держит товар, ордер на выкуп —
// марки. Всё, что пришло, пока торговца не было у стойки, ждёт на его полке.
// Время инжектируется — проверки без ожидания.

const STORE_VERSION = 4;
const { normalizeHistory, normalizeActivity, recordActivity, recordTrade,
  publicHistory, publicHistorySeries, publicActivity } = require('./market-history');

// Категории повторяют каталог предметов (src/server/kromka-items.js), чтобы
// сервер клал в ордер собственную категорию предмета без отдельной таблицы.
const CATEGORY_LABELS = Object.freeze({
  weapons: 'Оружие',
  armor: 'Броня',
  ammo: 'Патроны',
  aid: 'Медицина',
  artifacts: 'Артефакты',
  tools: 'Инструменты',
  materials: 'Материалы',
  strategic: 'Стратегическое',
  misc: 'Разное'
});
const CATEGORY_IDS = Object.freeze(Object.keys(CATEGORY_LABELS));
const DEFAULT_CATEGORY = 'misc';

const HOUR_MS = 3600000;

function monetaryValue(value = 0) {
  const amount = Math.floor(Number(value));
  return Number.isSafeInteger(amount) && amount >= 0 ? amount : 0;
}

function savedMoney(value) {
  if (!['number', 'string'].includes(typeof value) || (typeof value === 'string' && !value.trim())) return null;
  const amount = Number(value);
  return Number.isSafeInteger(amount) && amount >= 0 ? amount : null;
}

function quarantineSnapshot(value) {
  return JSON.parse(JSON.stringify(value, (_key, row) => typeof row === 'bigint'
    ? { unsupportedType: 'bigint', value: row.toString() }
    : typeof row === 'number' && !Number.isFinite(row) ? { unsupportedType: 'number', value: String(row) } : row));
}

function coveredBuyQty(order) {
  const escrow = savedMoney(order.escrow);
  if (escrow === null || !Number.isSafeInteger(order.price) || order.price <= 0)
    throw new RangeError('Buy order has invalid monetary collateral');
  return Math.min(order.qty, Number(BigInt(escrow) / BigInt(order.price)));
}

function monetaryMetrics(input = {}) {
  return { ...(input && typeof input === 'object' && !Array.isArray(input) ? input : {}),
    issued: monetaryValue(input?.issued), burned: monetaryValue(input?.burned),
    transferred: monetaryValue(input?.transferred) };
}

function moneySum(left, right) {
  if (!Number.isSafeInteger(left) || left < 0 || !Number.isSafeInteger(right) || right < 0
    || !Number.isSafeInteger(left + right)) throw new RangeError('Market currency exceeds the safe integer range');
  return left + right;
}

function nextMonetaryMetrics(store, delta = {}) {
  const metrics = monetaryMetrics(store.metrics);
  for (const field of ['issued', 'burned', 'transferred']) metrics[field] = moneySum(metrics[field], delta[field] || 0);
  return metrics;
}

// Gross currency legs, not turnover or wealth: each accepted seller entitlement,
// escrow deposit/refund and shelf withdrawal is counted separately. Taxes and
// fees are sinks; the full price of a system seed replaces its tax as the sink.
function fillMonetaryPlan(store, owner, itemId, side, qty, price, rules, now) {
  let remaining = qty, burned = 0, transferred = 0, systemBurned = 0;
  const shelfCredits = new Map();
  for (const order of bookSide(store, itemId, side === 'buy' ? 'sell' : 'buy', now)) {
    if (remaining <= 0 || (side === 'buy' ? order.price > price : order.price < price)) break;
    if (order.ownerCharacterId === owner) continue;
    const take = Math.min(remaining, order.qty, side === 'sell' ? coveredBuyQty(order) : order.qty);
    if (!take) continue;
    const value = take * order.price;
    if (!Number.isSafeInteger(value) || value < 0) throw new RangeError('Market fill value is unsafe');
    const tax = side === 'buy' ? orderSaleTax(order, value, rules) : saleTax(value, rules);
    const system = side === 'buy' && String(order.ownerCharacterId).startsWith('system_');
    burned = moneySum(burned, system ? value : tax);
    transferred = moneySum(transferred, system ? 0 : value - tax);
    if (system) systemBurned = moneySum(systemBurned, value);
    else if (side === 'buy') shelfCredits.set(order.ownerCharacterId,
      moneySum(shelfCredits.get(order.ownerCharacterId) || 0, value - tax));
    if (side === 'sell' && take === order.qty && order.escrow > value) {
      const surplus = order.escrow - value;
      transferred = moneySum(transferred, surplus);
      shelfCredits.set(order.ownerCharacterId, moneySum(shelfCredits.get(order.ownerCharacterId) || 0, surplus));
    }
    remaining -= take;
  }
  for (const [ownerId, amount] of shelfCredits)
    moneySum(monetaryValue(store.shelves?.[ownerId]?.silver), amount);
  moneySum(monetaryValue(store.systemBurned), systemBurned);
  return { remaining, burned, transferred };
}

const DEFAULT_RULES = Object.freeze({
  // Сроки ордера на выбор торговца: 6 часов, сутки, трое суток, неделя.
  durationChoicesMs: Object.freeze([6 * HOUR_MS, 24 * HOUR_MS, 72 * HOUR_MS, 168 * HOUR_MS]),
  listingLifetimeMs: 24 * HOUR_MS,
  maxOrdersPerTrader: 12,
  maxOrders: 600,
  // Налог берётся с состоявшейся продажи, сбор — за место в книге.
  taxPct: 0.05,
  setupFeePct: 0.015,
  minPrice: 1,
  maxPrice: 200000,
  maxQtyPerOrder: 500
});

function clamp(value, min, max) {
  return Math.max(min, Math.min(max, Number(value || 0)));
}

function cleanId(value = '', max = 64) {
  return String(value || '').replace(/[^a-zA-Z0-9_-]/g, '').slice(0, max);
}

function cleanCategory(value = '') {
  const id = cleanId(value, 24);
  return CATEGORY_IDS.includes(id) ? id : DEFAULT_CATEGORY;
}

function normalizeDurationChoices(input, fallback = DEFAULT_RULES.durationChoicesMs) {
  const list = (Array.isArray(input) ? input : [])
    .map(value => Math.floor(Number(value || 0)))
    .filter(value => Number.isFinite(value) && value >= 600000 && value <= 30 * 24 * HOUR_MS);
  const unique = [...new Set(list)].sort((a, b) => a - b);
  return unique.length ? Object.freeze(unique) : fallback;
}

function normalizeMarketRules(input = {}) {
  const src = input && typeof input === 'object' ? input : {};
  const durationChoicesMs = normalizeDurationChoices(src.durationChoicesMs);
  const listingLifetimeMs = Math.max(60000, Math.floor(Number(src.listingLifetimeMs || DEFAULT_RULES.listingLifetimeMs)));
  return {
    durationChoicesMs,
    // Срок по умолчанию всегда один из предложенных, иначе форма торговца
    // показала бы цифру, которую сервер не примет.
    listingLifetimeMs: durationChoicesMs.includes(listingLifetimeMs)
      ? listingLifetimeMs
      : durationChoicesMs[durationChoicesMs.length - 1],
    maxOrdersPerTrader: Math.max(1, Math.floor(Number(src.maxOrdersPerTrader || src.maxListingsPerSeller || DEFAULT_RULES.maxOrdersPerTrader))),
    maxOrders: Math.max(1, Math.floor(Number(src.maxOrders || src.maxOrdersPerFaction || src.maxListingsPerFaction || DEFAULT_RULES.maxOrders))),
    // feePct — имя прежнего сбора; авторские данные с ним продолжают работать.
    taxPct: clamp(Number(src.taxPct ?? src.feePct ?? DEFAULT_RULES.taxPct), 0, 0.5),
    setupFeePct: clamp(Number(src.setupFeePct ?? DEFAULT_RULES.setupFeePct), 0, 0.2),
    minPrice: Math.max(1, Math.floor(Number(src.minPrice || DEFAULT_RULES.minPrice))),
    maxPrice: Math.max(1, Math.floor(Number(src.maxPrice || DEFAULT_RULES.maxPrice))),
    maxQtyPerOrder: Math.max(1, Math.floor(Number(src.maxQtyPerOrder || src.maxQtyPerListing || DEFAULT_RULES.maxQtyPerOrder)))
  };
}

function sanitizeRecords(records = []) {
  return (Array.isArray(records) ? records : [])
    .filter(row => row && typeof row === 'object' && cleanId(row.id, 96))
    .map(row => JSON.parse(JSON.stringify(row)));
}

function sanitizeOrder(input = {}) {
  const id = cleanId(input?.id, 64);
  const itemId = cleanId(input?.itemId, 64);
  const ownerCharacterId = cleanId(input?.ownerCharacterId || input?.sellerCharacterId, 96);
  const side = input?.side === 'buy' ? 'buy' : 'sell';
  const qty = Math.max(0, Math.floor(Number(input?.qty || 0)));
  // Лоты прежнего аукциона знали цену выкупа или стартовую — обе становятся
  // ценой ордера на продажу.
  const price = Math.max(0, Math.floor(Number(input?.price ?? input?.buyoutPrice ?? input?.startPrice ?? 0)));
  if (!id || !itemId || !ownerCharacterId || !Number.isSafeInteger(qty) || qty <= 0
    || !Number.isSafeInteger(price) || price <= 0) return null;
  const createdAt = Math.max(0, Math.floor(Number(input?.createdAt || 0)));
  const expiresAt = Math.max(0, Math.floor(Number(input?.expiresAt || 0)));
  return {
    id,
    side,
    itemId,
    category: cleanCategory(input?.category),
    qty,
    filled: Math.max(0, Math.floor(Number(input?.filled || 0))),
    price,
    // Ордер на выкуп держит марки покупателя до исполнения, отмены или срока.
    escrow: side === 'buy' ? monetaryValue(input?.escrow) : 0,
    ownerCharacterId,
    ownerName: String(input?.ownerName || input?.sellerName || '').slice(0, 48),
    // Налог продавца фиксируется при выставлении: его премиум и жители базы
    // решают ставку, даже если ордер исполнят позже. Пусто — ставка книги.
    ...(side === 'sell' && Number.isFinite(Number(input?.taxPct)) && input?.taxPct !== null && input?.taxPct !== ''
      ? { taxPct: Math.min(1, Math.max(0, Number(input.taxPct))) }
      : {}),
    records: side === 'sell' ? sanitizeRecords(input?.records) : [],
    createdAt,
    updatedAt: Math.max(0, Math.floor(Number(input?.updatedAt) || 0)),
    durationMs: Math.max(0, Math.floor(Number(input?.durationMs || Math.max(0, expiresAt - createdAt)))),
    expiresAt
  };
}

function shelfItemCondition(input = {}) {
  if (!input || typeof input !== 'object' || !Object.hasOwn(input, 'condition')) return {};
  if (typeof input.condition !== 'number' || !Number.isFinite(input.condition)
    || input.condition < 0 || input.condition > 100) throw new TypeError('Invalid shelf item condition');
  return { condition: input.condition };
}

function sanitizeShelf(input = {}) {
  const src = input && typeof input === 'object' ? input : {};
  return {
    silver: monetaryValue(src.silver),
    items: (Array.isArray(src.items) ? src.items : [])
      .map(row => ({
        itemId: cleanId(row?.itemId, 64),
        qty: Math.max(0, Math.floor(Number(row?.qty || 0))),
        records: sanitizeRecords(row?.records),
        ...shelfItemCondition(row),
        reason: String(row?.reason || 'returned').slice(0, 16),
        at: Math.max(0, Math.floor(Number(row?.at || 0)))
      }))
      .filter(row => row.itemId && row.qty > 0),
    sales: Math.max(0, Math.floor(Number(src.sales || 0)))
  };
}

/**
 * Нормализация одной книги. Исторический формат фракций объединяется здесь;
 * city-auctions.js затем переносит его на полки городов без потери имущества.
 */
function normalizeMarketStore(input = {}) {
  const src = input && typeof input === 'object' && !Array.isArray(input) ? input : {};
  const orders = {};
  const shelves = {};
  const monetaryDiagnostics = (Array.isArray(src.monetaryDiagnostics) ? src.monetaryDiagnostics : []).map(quarantineSnapshot);
  const monetaryQuarantine = (Array.isArray(src.monetaryQuarantine) ? src.monetaryQuarantine : []).map(quarantineSnapshot);
  let migratedTransfers = 0;
  let counter = Math.max(0, Math.floor(Number(src.counter || 0)));

  const quarantine = (code, path, row, heldSilver = null) => {
    const originalValue = row && Object.prototype.hasOwnProperty.call(row, 'escrow') ? row.escrow
      : row && Object.prototype.hasOwnProperty.call(row, 'silver') ? row.silver : 'missing';
    monetaryDiagnostics.push({ code, path, originalValue: String(originalValue) });
    monetaryQuarantine.push({ kind: 'unresolvedMoney', code, path, row: quarantineSnapshot(row),
      ...(heldSilver !== null ? { heldSilver } : {}) });
  };
  const releaseEscrow = (owner, amount) => {
    if (!amount) return;
    if (!shelves[owner]) shelves[owner] = sanitizeShelf({});
    const capacity = Number.MAX_SAFE_INTEGER - shelves[owner].silver;
    const credited = Math.min(capacity, amount);
    shelves[owner].silver = moneySum(shelves[owner].silver, credited);
    if (credited < amount) quarantine('shelf_capacity_excess', `shelves.${owner}.silver`,
      { ownerCharacterId: owner, silver: amount - credited }, amount - credited);
    migratedTransfers = moneySum(migratedTransfers, amount);
  };

  const addOrder = (row, orderId, side = null) => {
    const input = { ...row, id: row?.id || orderId, ...(side ? { side } : {}) };
    const clean = sanitizeOrder(input);
    if (input.side === 'buy') {
      const escrow = savedMoney(input.escrow), owner = cleanId(input.ownerCharacterId || input.sellerCharacterId, 96);
      if (escrow === null) { quarantine('invalid_buy_escrow', `orders.${orderId}.escrow`, input); return null; }
      if (!owner) { quarantine('unresolved_buy_owner', `orders.${orderId}.ownerCharacterId`, input, escrow); return null; }
      if (!clean) {
        releaseEscrow(owner, escrow);
        monetaryDiagnostics.push({ code: 'invalid_buy_order_refunded', path: `orders.${orderId}`, refunded: escrow });
        return null;
      }
      // The promised price*quantity may exceed Number's safe range; collateral
      // coverage and the canonical reservation are calculated exactly.
      const covered = BigInt(escrow) / BigInt(clean.price);
      clean.qty = Number(covered < BigInt(clean.qty) ? covered : BigInt(clean.qty));
      clean.escrow = Number(BigInt(clean.qty) * BigInt(clean.price));
      const surplus = escrow - clean.escrow;
      releaseEscrow(owner, surplus);
      if (clean.qty !== Math.floor(Number(input.qty)) || surplus)
        monetaryDiagnostics.push({ code: 'buy_escrow_reconciled', path: `orders.${orderId}`,
          coveredQty: clean.qty, refunded: surplus });
      if (!clean.qty) return null;
    }
    if (clean) orders[clean.id] = clean;
    return clean;
  };
  const addShelf = (characterId, shelf) => {
    const key = cleanId(characterId, 96);
    if (!key) return;
    if (shelf && Object.prototype.hasOwnProperty.call(shelf, 'silver') && savedMoney(shelf.silver) === null)
      quarantine('invalid_shelf_money', `shelves.${characterId}.silver`, shelf);
    const clean = sanitizeShelf(shelf);
    if (!shelves[key]) { shelves[key] = clean; return; }
    // Один и тот же персонаж мог держать полку в нескольких фракциях.
    const capacity = Number.MAX_SAFE_INTEGER - shelves[key].silver;
    const credited = Math.min(capacity, clean.silver);
    shelves[key].silver = moneySum(shelves[key].silver, credited);
    if (credited < clean.silver) quarantine('shelf_capacity_excess', `shelves.${characterId}.silver`,
      { ownerCharacterId: key, silver: clean.silver - credited }, clean.silver - credited);
    shelves[key].sales += clean.sales;
    shelves[key].items = shelves[key].items.concat(clean.items);
  };

  for (const [orderId, row] of Object.entries(src.orders && typeof src.orders === 'object' ? src.orders : {})) {
    addOrder(row, orderId);
  }
  for (const [characterId, shelf] of Object.entries(src.shelves && typeof src.shelves === 'object' ? src.shelves : {})) {
    addShelf(characterId, shelf);
  }

  // Переезд с фракционных книг: ордера и полки сливаются, лоты самого первого
  // аукциона становятся ордерами на продажу, а марки непобедившей ставки
  // возвращаются претенденту на полку.
  for (const raw of Object.values(src.factions && typeof src.factions === 'object' ? src.factions : {})) {
    if (!raw || typeof raw !== 'object') continue;
    counter = Math.max(counter, Math.floor(Number(raw.counter || 0)));
    for (const [orderId, row] of Object.entries(raw.orders && typeof raw.orders === 'object' ? raw.orders : {})) {
      addOrder(row, orderId);
    }
    for (const [characterId, shelf] of Object.entries(raw.shelves && typeof raw.shelves === 'object' ? raw.shelves : {})) {
      addShelf(characterId, shelf);
    }
    for (const [listingId, row] of Object.entries(raw.listings && typeof raw.listings === 'object' ? raw.listings : {})) {
      addOrder(row, listingId, 'sell');
      const bidder = cleanId(row?.bidderCharacterId, 96);
      const bid = monetaryValue(row?.bidAmount);
      if (!bidder || bid <= 0) continue;
      if (!shelves[bidder]) shelves[bidder] = sanitizeShelf({});
      shelves[bidder].silver = moneySum(shelves[bidder].silver, bid);
    }
  }

  // Счётчик не должен выдать id уже существующего ордера после слияния.
  for (const id of Object.keys(orders)) {
    const tail = Number(String(id).split('_').pop());
    if (Number.isFinite(tail)) counter = Math.max(counter, tail);
  }
  let metrics;
  try { metrics = nextMonetaryMetrics({ metrics: src.metrics }, { transferred: migratedTransfers }); }
  catch (error) {
    metrics = monetaryMetrics(src.metrics);
    monetaryDiagnostics.push({ code: 'monetary_counter_overflow', path: 'metrics.transferred',
      unrecordedTransfer: String(migratedTransfers) });
  }
  return { version: STORE_VERSION, orders, shelves, counter, bootstrap: src.bootstrap || {},
    systemBurned: monetaryValue(src.systemBurned), metrics,
    monetaryDiagnostics, monetaryQuarantine,
    history: normalizeHistory(src.history), activity: normalizeActivity(src.activity),
    referenceTrades: Object.fromEntries(Object.entries(src.referenceTrades || {}).filter(([, rows]) => Array.isArray(rows))
      .map(([id, rows]) => [cleanId(id), rows.filter(row => Number.isFinite(row.price) && row.price > 0
        && Number.isFinite(row.at) && row.buyer && row.seller).slice(-256)])) };
}

function ensureBook(store = {}) {
  if (!store.orders || typeof store.orders !== 'object') store.orders = {};
  if (!store.shelves || typeof store.shelves !== 'object') store.shelves = {};
  if (!Number.isFinite(Number(store.counter))) store.counter = 0;
  if (!store.metrics) store.metrics = monetaryMetrics();
  return store;
}

function ensureShelf(store = {}, characterId = '') {
  const book = ensureBook(store);
  const key = cleanId(characterId, 96);
  if (!book.shelves[key]) book.shelves[key] = sanitizeShelf({});
  return book.shelves[key];
}

function activeOrders(store = {}, now = Date.now()) {
  const orders = store?.orders;
  if (!orders) return [];
  return Object.values(orders)
    .filter(row => row.expiresAt > Number(now) && row.qty > 0)
    .sort((a, b) => a.createdAt - b.createdAt);
}

// Встречная сторона книги по предмету: продажи от дешёвых, выкупы от дорогих,
// при равной цене первым стоит тот, кто встал в книгу раньше.
function bookSide(store = {}, itemId = '', side = 'sell', now = Date.now()) {
  const wanted = cleanId(itemId, 64);
  return Object.values(store?.orders || {}).filter(row => row.itemId === wanted && row.side === side
    && row.expiresAt > Number(now) && row.qty > 0)
    .sort((a, b) => (side === 'sell' ? a.price - b.price : b.price - a.price) || a.createdAt - b.createdAt);
}

function bestPrice(store = {}, itemId = '', side = 'sell', now = Date.now()) {
  const rows = bookSide(store, itemId, side, now);
  return rows.length ? rows[0].price : 0;
}

function setupFeeFor(qty = 0, price = 0, rules = DEFAULT_RULES) {
  return Math.floor(Math.max(0, Math.floor(Number(qty || 0))) * Math.max(0, Math.floor(Number(price || 0))) * rules.setupFeePct);
}

function saleTax(value = 0, rules = DEFAULT_RULES) {
  return Math.floor(Math.max(0, Math.floor(Number(value || 0))) * rules.taxPct);
}

// Налог с исполнения стоящего ордера на продажу — по ставке его продавца.
function orderSaleTax(order = {}, value = 0, rules = DEFAULT_RULES) {
  return Number.isFinite(Number(order?.taxPct))
    ? Math.floor(Math.max(0, Math.floor(Number(value || 0))) * Number(order.taxPct))
    : saleTax(value, rules);
}


function ordersOf(store = {}, characterId = '', now = Date.now()) {
  const owner = cleanId(characterId, 96);
  return Object.values(store?.orders || {}).filter(row => row.ownerCharacterId === owner
    && row.expiresAt > Number(now) && row.qty > 0).sort((a, b) => a.createdAt - b.createdAt);
}

function validateOrderRequest(store, input = {}, rules = DEFAULT_RULES, now = Date.now()) {
  const ownerCharacterId = cleanId(input.ownerCharacterId, 96);
  const itemId = cleanId(input.itemId, 64);
  const qty = Math.floor(Number(input.qty || 0));
  const price = Math.floor(Number(input.price || 0));
  const durationMs = Math.floor(Number(input.durationMs || rules.listingLifetimeMs));
  if (!ownerCharacterId) return { ok: false, error: 'Торговец не опознан.' };
  if (!itemId || !Number.isSafeInteger(qty) || qty <= 0) return { ok: false, error: 'Выберите предмет и количество.' };
  if (qty > rules.maxQtyPerOrder) return { ok: false, error: `Не больше ${rules.maxQtyPerOrder} в одном ордере.` };
  if (!Number.isSafeInteger(price) || price < rules.minPrice || price > rules.maxPrice) {
    return { ok: false, error: `Цена за штуку от ${rules.minPrice} до ${rules.maxPrice} марок.` };
  }
  if (!rules.durationChoicesMs.includes(durationMs)) return { ok: false, error: 'Такого срока ордера нет.' };
  if (!Number.isSafeInteger(qty * price)) return { ok: false, error: 'Стоимость ордера слишком велика.' };
  if (ordersOf(store, ownerCharacterId, now).length >= rules.maxOrdersPerTrader) {
    return { ok: false, error: `У вас уже ${rules.maxOrdersPerTrader} ордеров.` };
  }
  if (activeOrders(store, now).length >= rules.maxOrders) {
    return { ok: false, error: 'Книга ордеров переполнена.' };
  }
  return { ok: true, ownerCharacterId, itemId, qty, price, durationMs };
}

function newOrderId(book = {}, side = 'sell') {
  book.counter = Math.max(0, Math.floor(Number(book.counter || 0))) + 1;
  return `${side === 'buy' ? 'buy' : 'lot'}_${book.counter}`;
}

// Ордер на продажу. Предметы уже сняты сервером с продавца; сбор за размещение
// сервер берёт отдельно и только после ok.
function placeSellOrder(store = {}, input = {}, rules = DEFAULT_RULES, now = Date.now()) {
  const check = validateOrderRequest(store, input, rules, now);
  if (!check.ok) return check;
  const { ownerCharacterId, itemId, qty, price, durationMs } = check;
  const records = sanitizeRecords(input.records);
  if (records.length && qty !== 1) {
    return { ok: false, error: 'Предмет с собственным состоянием выставляется по одному.' };
  }
  const book = ensureBook(store);

  const fee = setupFeeFor(qty, price, rules);
  const money = fillMonetaryPlan(book, ownerCharacterId, itemId, 'sell', qty, price, rules, now);
  const metrics = nextMonetaryMetrics(book, { burned: moneySum(fee, money.burned), transferred: money.transferred });

  const fills = [];
  let remaining = qty;
  let proceeds = 0;
  let tax = 0;
  for (const buy of bookSide(store, itemId, 'buy', now)) {
    if (remaining <= 0 || buy.price < price) break;
    if (buy.ownerCharacterId === ownerCharacterId) continue;
    const take = Math.min(remaining, buy.qty, coveredBuyQty(buy));
    if (!take) continue;
    const value = take * buy.price;
    const fillTax = saleTax(value, rules);
    const buyerShelf = ensureShelf(store, buy.ownerCharacterId);
    buyerShelf.items.push({ itemId, qty: take, records, reason: 'bought', at: Number(now) });
    buy.qty -= take;
    buy.filled += take;
    buy.escrow = Math.max(0, buy.escrow - value);
    if (buy.qty <= 0) {
      if (buy.escrow > 0) {
        buyerShelf.silver = moneySum(buyerShelf.silver, buy.escrow);
        buy.escrow = 0;
      }
      delete book.orders[buy.id];
    }
    remaining -= take;
    proceeds += value - fillTax;
    tax += fillTax;
    recordTrade(book, itemId, take, buy.price, buy.ownerCharacterId, ownerCharacterId, fillTax, now);
    fills.push({ orderId: buy.id, buyerCharacterId: buy.ownerCharacterId, qty: take, price: buy.price, tax: fillTax });
  }
  if (fills.length) ensureShelf(store, ownerCharacterId).sales += fills.length;

  let order = null;
  if (remaining > 0) {
    order = sanitizeOrder({
      id: newOrderId(book, 'sell'),
      side: 'sell',
      itemId,
      category: input.category,
      qty: remaining,
      filled: qty - remaining,
      price,
      ownerCharacterId,
      ownerName: input.ownerName,
      records,
      taxPct: input.taxPct,
      createdAt: now,
      durationMs,
      expiresAt: Number(now) + durationMs
    });
    if (!order) return { ok: false, error: 'Ордер не удалось создать.' };
    book.orders[order.id] = order;
  }
  book.metrics = metrics;
  return {
    ok: true,
    order,
    fills,
    soldQty: qty - remaining,
    restingQty: remaining,
    proceeds,
    tax,
    setupFee: fee
  };
}

// Ордер на выкуп. Марки сервер снимает после ok: `spent` ушло встречным
// продавцам, `escrow` держит остаток ордера, `setupFee` — сбор книги.
function placeBuyOrder(store = {}, input = {}, rules = DEFAULT_RULES, now = Date.now()) {
  const check = validateOrderRequest(store, input, rules, now);
  if (!check.ok) return check;
  const { ownerCharacterId, itemId, qty, price, durationMs } = check;
  const book = ensureBook(store);

  const fee = setupFeeFor(qty, price, rules);
  const money = fillMonetaryPlan(book, ownerCharacterId, itemId, 'buy', qty, price, rules, now);
  const metrics = nextMonetaryMetrics(book, { burned: moneySum(fee, money.burned),
    transferred: moneySum(money.transferred, money.remaining * price) });

  const fills = [];
  const bought = [];
  let remaining = qty;
  let spent = 0;
  for (const sell of bookSide(store, itemId, 'sell', now)) {
    if (remaining <= 0 || sell.price > price) break;
    if (sell.ownerCharacterId === ownerCharacterId) continue;
    const take = Math.min(remaining, sell.qty);
    const value = take * sell.price;
    const fillTax = orderSaleTax(sell, value, rules);
    const sellerShelf = ensureShelf(store, sell.ownerCharacterId);
    if (!String(sell.ownerCharacterId).startsWith('system_')) sellerShelf.silver = moneySum(sellerShelf.silver, value - fillTax);
    else book.systemBurned = moneySum(monetaryValue(book.systemBurned), value);
    sellerShelf.sales += 1;
    sell.qty -= take;
    sell.filled += take;
    const records = sell.qty <= 0 ? sell.records : [];
    if (sell.qty <= 0) delete book.orders[sell.id];
    remaining -= take;
    spent += value;
    recordTrade(book, itemId, take, sell.price, ownerCharacterId, sell.ownerCharacterId, fillTax, now);
    bought.push({ itemId, qty: take, records, price: sell.price });
    fills.push({ orderId: sell.id, sellerCharacterId: sell.ownerCharacterId, qty: take, price: sell.price, tax: fillTax });
  }

  let order = null;
  let escrow = 0;
  if (remaining > 0) {
    escrow = remaining * price;
    order = sanitizeOrder({
      id: newOrderId(book, 'buy'),
      side: 'buy',
      itemId,
      category: input.category,
      qty: remaining,
      filled: qty - remaining,
      price,
      escrow,
      ownerCharacterId,
      ownerName: input.ownerName,
      createdAt: now,
      durationMs,
      expiresAt: Number(now) + durationMs
    });
    if (!order) return { ok: false, error: 'Ордер не удалось создать.' };
    book.orders[order.id] = order;
  }
  book.metrics = metrics;
  return {
    ok: true,
    order,
    fills,
    bought,
    boughtQty: qty - remaining,
    restingQty: remaining,
    spent,
    escrow,
    setupFee: fee
  };
}

// «Купить сейчас»: снять товар с конкретного ордера на продажу. Покупатель
// платит цену ордера, продавцу на полку ложится цена минус налог.
function takeSellOrder(store = {}, orderId = '', buyerCharacterId = '', qty = 0, rules = DEFAULT_RULES, now = Date.now()) {
  const order = store?.orders?.[cleanId(orderId, 64)];
  const buyer = cleanId(buyerCharacterId, 96);
  if (!order || order.side !== 'sell') return { ok: false, error: 'Ордер уже снят.' };
  if (order.expiresAt <= Number(now)) return { ok: false, error: 'Срок ордера истёк.' };
  if (order.ownerCharacterId === buyer) return { ok: false, error: 'Свой ордер можно только отменить.' };
  const take = Math.max(1, Math.min(Math.floor(Number(qty || 0)) || order.qty, order.qty));
  const cost = take * order.price;
  if (!Number.isSafeInteger(cost)) return { ok: false, error: 'Стоимость сделки слишком велика.' };
  const tax = orderSaleTax(order, cost, rules);
  const system = String(order.ownerCharacterId).startsWith('system_');
  const metrics = nextMonetaryMetrics(store, { burned: system ? cost : tax, transferred: system ? 0 : cost - tax });
  if (system) moneySum(monetaryValue(store.systemBurned), cost);
  else moneySum(monetaryValue(store.shelves?.[order.ownerCharacterId]?.silver), cost - tax);
  const sellerShelf = ensureShelf(store, order.ownerCharacterId);
  if (!system) sellerShelf.silver = moneySum(sellerShelf.silver, cost - tax);
  else store.systemBurned = moneySum(monetaryValue(store.systemBurned), cost);
  sellerShelf.sales += 1;
  order.qty -= take;
  order.filled += take;
  const records = order.qty <= 0 ? order.records : [];
  if (order.qty <= 0) delete store.orders[order.id];
  recordTrade(store, order.itemId, take, order.price, buyer, order.ownerCharacterId, tax, now);
  store.metrics = metrics;
  return { ok: true, order, qty: take, price: order.price, cost, tax, payout: cost - tax, records };
}

// «Продать сейчас»: отдать товар в конкретный ордер на выкуп. Продавец получает
// цену ордера минус налог, товар уходит покупателю на полку.
function takeBuyOrder(store = {}, orderId = '', sellerCharacterId = '', qty = 0, records = [], rules = DEFAULT_RULES, now = Date.now()) {
  const order = store?.orders?.[cleanId(orderId, 64)];
  const seller = cleanId(sellerCharacterId, 96);
  if (!order || order.side !== 'buy') return { ok: false, error: 'Ордер уже снят.' };
  if (order.expiresAt <= Number(now)) return { ok: false, error: 'Срок ордера истёк.' };
  if (order.ownerCharacterId === seller) return { ok: false, error: 'Свой ордер можно только отменить.' };
  const fundedQty = coveredBuyQty(order);
  if (!fundedQty) return { ok: false, error: 'Ордер не обеспечен марками.' };
  const take = Math.max(1, Math.min(Math.floor(Number(qty || 0)) || fundedQty, fundedQty));
  const value = take * order.price;
  if (!Number.isSafeInteger(value)) return { ok: false, error: 'Стоимость сделки слишком велика.' };
  const tax = saleTax(value, rules);
  const surplus = take === order.qty ? order.escrow - value : 0;
  const metrics = nextMonetaryMetrics(store, { burned: tax, transferred: moneySum(value - tax, surplus) });
  if (surplus) moneySum(monetaryValue(store.shelves?.[order.ownerCharacterId]?.silver), surplus);
  const buyerShelf = ensureShelf(store, order.ownerCharacterId);
  buyerShelf.items.push({ itemId: order.itemId, qty: take, records: sanitizeRecords(records), reason: 'bought', at: Number(now) });
  order.qty -= take;
  order.filled += take;
  order.escrow = Math.max(0, order.escrow - value);
  if (order.qty <= 0) {
    if (order.escrow > 0) { buyerShelf.silver = moneySum(buyerShelf.silver, order.escrow); order.escrow = 0; }
    delete store.orders[order.id];
  }
  ensureShelf(store, seller).sales += 1;
  recordTrade(store, order.itemId, take, order.price, order.ownerCharacterId, seller, tax, now);
  store.metrics = metrics;
  return { ok: true, order, qty: take, price: order.price, value, tax, proceeds: value - tax };
}

// Edit on an isolated copy: a rejected change must leave the old reservation,
// goods, history and price/time priority intact. Successful edits lose priority.
function updateOrder(store, orderId, ownerCharacterId, input, rules = DEFAULT_RULES, now = Date.now()) {
  const old = store?.orders?.[cleanId(orderId)];
  if (!old || old.expiresAt <= now) return { ok: false, error: 'Ордер уже снят или истёк.' };
  if (old.ownerCharacterId !== cleanId(ownerCharacterId, 96)) return { ok: false, error: 'Это не ваш ордер.' };
  const draft = normalizeMarketStore(JSON.parse(JSON.stringify(store)));
  delete draft.orders[old.id];
  const request = { ...old, qty: input.qty, price: input.price,
    durationMs: input.durationMs || rules.listingLifetimeMs, taxPct: rules.taxPct };
  const check = validateOrderRequest(draft, request, rules, now);
  if (!check.ok) return check;
  if (old.side === 'sell' && check.qty > old.qty) return { ok: false, error: 'Можно уменьшить остаток; дополнительные предметы выставьте новым ордером.' };
  const fee = setupFeeFor(check.qty, check.price, rules);
  const available = Number(input.availableSilver);
  const required = fee + (old.side === 'buy' ? check.qty * check.price - old.escrow : 0);
  if (!Number.isSafeInteger(available) || available < Math.max(0, required)) return { ok: false, error: 'Не хватает марок на изменение и сбор.' };
  const result = old.side === 'sell'
    ? placeSellOrder(draft, request, rules, now) : placeBuyOrder(draft, request, rules, now);
  if (!result.ok) return result;
  const balanceDelta = old.side === 'buy' ? old.escrow - result.spent - result.escrow - fee : result.proceeds - fee;
  if (old.side === 'buy') {
    // Rebooking the same escrow is not a new deposit. Count only its growth,
    // and an actual positive wallet refund after fills and the editing fee.
    draft.metrics.transferred -= result.escrow;
    draft.metrics = nextMonetaryMetrics(draft, { transferred: moneySum(
      Math.max(0, result.escrow - old.escrow), Math.max(0, balanceDelta)) });
  }
  if (old.side === 'sell' && check.qty < old.qty) creditShelfItems(draft, ownerCharacterId,
    [{ itemId: old.itemId, qty: old.qty - check.qty, records: [], reason: 'returned' }], now);
  if (old.side === 'buy' && result.bought.length) creditShelfItems(draft, ownerCharacterId, result.bought, now);
  if (result.order) {
    delete draft.orders[result.order.id];
    result.order.id = old.id;
    result.order.updatedAt = now;
    result.order.filled = old.filled + (result.soldQty || result.boughtQty || 0);
    draft.orders[old.id] = result.order;
  }
  recordActivity(draft, ownerCharacterId, 'updated', { ...old, qty: check.qty, price: check.price }, now);
  Object.assign(store, draft);
  return { ...result, itemId: old.itemId, side: old.side,
    balanceDelta };
}

// Отмена: ордер на продажу возвращает товар, ордер на выкуп — удержанные марки.
// Сбор за размещение не возвращается.
function cancelOrder(store = {}, orderId = '', ownerCharacterId = '', now = Date.now()) {
  const order = store?.orders?.[cleanId(orderId, 64)];
  if (!order) return { ok: false, error: 'Ордер уже снят.' };
  if (order.ownerCharacterId !== cleanId(ownerCharacterId, 96)) return { ok: false, error: 'Это не ваш ордер.' };
  const returned = order.side === 'buy' ? monetaryValue(order.escrow) : 0;
  const metrics = nextMonetaryMetrics(store, { transferred: returned });
  if (returned) moneySum(monetaryValue(store.shelves?.[order.ownerCharacterId]?.silver), returned);
  delete store.orders[order.id];
  const shelf = ensureShelf(store, order.ownerCharacterId);
  if (order.side === 'buy') shelf.silver = moneySum(shelf.silver, returned);
  else shelf.items.push({ itemId: order.itemId, qty: order.qty, records: order.records, reason: 'cancelled', at: Number(now) });
  recordActivity(store, order.ownerCharacterId, 'cancelled', order, now);
  store.metrics = metrics;
  return { ok: true, order };
}

// Конец срока: непроданный товар и неизрасходованные марки ложатся владельцу
// на полку. Вызывается по тику.
function expireOrders(store = {}, rules = DEFAULT_RULES, now = Date.now()) {
  const resolved = [];
  let returned = 0;
  const credits = new Map();
  for (const order of Object.values(store?.orders || {})) if (order.expiresAt <= Number(now) && order.side === 'buy') {
    const amount = monetaryValue(order.escrow);
    returned = moneySum(returned, amount);
    credits.set(order.ownerCharacterId, moneySum(credits.get(order.ownerCharacterId) || 0, amount));
  }
  const metrics = nextMonetaryMetrics(store, { transferred: returned });
  for (const [ownerId, amount] of credits) moneySum(monetaryValue(store.shelves?.[ownerId]?.silver), amount);
  for (const order of Object.values(store?.orders || {})) {
    if (order.expiresAt > Number(now)) continue;
    delete store.orders[order.id];
    const shelf = ensureShelf(store, order.ownerCharacterId);
    if (order.side === 'buy') shelf.silver = moneySum(shelf.silver, monetaryValue(order.escrow));
    else shelf.items.push({ itemId: order.itemId, qty: order.qty, records: order.records, reason: 'expired', at: Number(now) });
    resolved.push({ ...order, resolution: 'expired' });
    recordActivity(store, order.ownerCharacterId, 'expired', order, now);
  }
  store.metrics = metrics;
  return resolved;
}

// Положить на полку то, что не поместилось в рюкзак покупателя прямо сейчас:
// купленное по ордеру не может пропасть из-за веса.
function creditShelfItems(store = {}, characterId = '', rows = [], now = Date.now()) {
  const additions = [];
  for (const row of Array.isArray(rows) ? rows : []) {
    const itemId = cleanId(row?.itemId, 64);
    const qty = Math.max(0, Math.floor(Number(row?.qty || 0)));
    if (!itemId || qty <= 0) continue;
    additions.push({
      itemId,
      qty,
      records: sanitizeRecords(row?.records),
      ...shelfItemCondition(row),
      reason: String(row?.reason || 'bought').slice(0, 16),
      at: Number(now)
    });
  }
  const shelf = ensureShelf(store, characterId);
  shelf.items.push(...additions);
  return shelf;
}

// Марки, не поместившиеся в стопку продавца при встречном исполнении, ждут на
// полке: выручка не должна пропасть из-за предела марок в рюкзаке.
function creditShelfSilver(store = {}, characterId = '', amount = 0) {
  const value = Math.max(0, Math.floor(Number(amount) || 0));
  if (!Number.isSafeInteger(value) || value < 0) throw new RangeError('Shelf currency must be a safe nonnegative integer');
  const metrics = nextMonetaryMetrics(store, { transferred: value });
  moneySum(monetaryValue(store.shelves?.[cleanId(characterId, 96)]?.silver), value);
  const shelf = ensureShelf(store, characterId);
  shelf.silver = moneySum(shelf.silver, value);
  store.metrics = metrics;
  return shelf;
}

// Забрать полку целиком: сервер применяет rows/silver к инвентарю и вызывает
// commitShelfClaim только после успешного зачисления.
function shelfFor(store = {}, characterId = '') {
  const shelf = store?.shelves?.[cleanId(characterId, 96)];
  return shelf ? sanitizeShelf(shelf) : sanitizeShelf({});
}

function commitShelfClaim(store = {}, characterId = '', claimed = {}) {
  const before = monetaryValue(store?.shelves?.[cleanId(characterId, 96)]?.silver);
  const amount = Math.min(before, monetaryValue(claimed.silver));
  const metrics = nextMonetaryMetrics(store, { transferred: amount });
  const shelf = ensureShelf(store, characterId);
  shelf.silver -= amount;
  const claimedItems = Array.isArray(claimed.items) ? claimed.items : [];
  if (claimedItems.length) {
    const remaining = [];
    // Equal arrivals share a count only when their physical condition agrees.
    const itemKey = row => JSON.stringify([row.itemId, row.at, shelfItemCondition(row).condition ?? null]);
    const wanted = new Map();
    for (const row of claimedItems) {
      const key = itemKey(row);
      wanted.set(key, (wanted.get(key) || 0) + Math.max(0, Math.floor(Number(row.qty || 0))));
    }
    for (const row of shelf.items) {
      const key = itemKey(row);
      const take = wanted.get(key) || 0;
      if (take <= 0) { remaining.push(row); continue; }
      if (take >= row.qty) { wanted.set(key, take - row.qty); continue; }
      remaining.push({ ...row, qty: row.qty - take, records: (row.records || []).slice(take) });
      wanted.set(key, 0);
    }
    shelf.items = remaining;
  }
  store.metrics = metrics;
  return shelf;
}

/**
 * Состояние артефакта видно до покупки: вид, тир и признак стабилизации, а у
 * исследованного — его точные свойства. Проекцию передаёт сервер, чтобы модуль
 * рынка не знал про каталог артефактов; без неё остаётся только счётчик.
 */
function publicOrder(order = {}, now = Date.now(), viewerCharacterId = '', projectArtifact = null) {
  const artifactRows = (order.records || []).filter(row => row?.artifact);
  return {
    id: order.id,
    side: order.side,
    itemId: order.itemId,
    category: order.category,
    qty: order.qty,
    filled: order.filled,
    price: order.price,
    total: order.qty * order.price,
    ownerName: order.ownerName || 'Торговец',
    mine: order.ownerCharacterId === cleanId(viewerCharacterId, 96),
    remainingSeconds: Math.max(0, Math.round((Number(order.expiresAt) - Number(now)) / 1000)),
    durationHours: Math.max(1, Math.round(Number(order.durationMs || 0) / HOUR_MS)),
    artifactCount: artifactRows.length,
    artifacts: typeof projectArtifact === 'function'
      ? artifactRows.map(row => projectArtifact(row.artifact)).filter(Boolean)
      : []
  };
}

// Сводка книги по предметам: сколько предлагают и почём, сколько выкупают и
// почём. По ней экран строит список товаров, не пересчитывая ордера сам.
function marketItems(orders = []) {
  const rows = new Map();
  for (const order of orders) {
    let row = rows.get(order.itemId);
    if (!row) {
      row = { itemId: order.itemId, category: order.category, sellQty: 0, sellPrice: 0, buyQty: 0, buyPrice: 0, mine: false };
      rows.set(order.itemId, row);
    }
    if (order.mine) row.mine = true;
    if (order.side === 'sell') {
      row.sellQty += order.qty;
      row.sellPrice = row.sellPrice ? Math.min(row.sellPrice, order.price) : order.price;
    } else {
      row.buyQty += order.qty;
      row.buyPrice = Math.max(row.buyPrice, order.price);
    }
  }
  return [...rows.values()].sort((a, b) => b.sellQty + b.buyQty - (a.sellQty + a.buyQty));
}

function publicMarket(store = {}, viewerCharacterId = '', rules = DEFAULT_RULES, now = Date.now(), options = {}) {
  const shelf = shelfFor(store, viewerCharacterId);
  const projectArtifact = typeof options?.projectArtifact === 'function' ? options.projectArtifact : null;
  const orders = activeOrders(store, now)
    .map(row => publicOrder(row, now, viewerCharacterId, projectArtifact));
  const items = marketItems(orders);
  const listed = new Set(items.map(row => row.itemId));
  for (const row of options.catalog || []) {
    if (!listed.has(row.itemId)) items.push({ itemId: row.itemId, category: row.category,
      sellQty: 0, sellPrice: 0, buyQty: 0, buyPrice: 0, mine: false });
  }
  const counts = new Map();
  for (const row of items) counts.set(row.category, (counts.get(row.category) || 0) + 1);
  return {
    // Прежде книга была одна на всю пустошь; в экономике v3 у каждой столицы
    // своя, и сервер называет её.
    marketId: String(options?.marketId || 'wasteland'),
    marketName: String(options?.marketName || ''),
    taxPct: rules.taxPct,
    setupFeePct: rules.setupFeePct,
    listingLifetimeHours: Math.round(rules.listingLifetimeMs / HOUR_MS),
    durationChoicesHours: rules.durationChoicesMs.map(value => Math.round(value / HOUR_MS)),
    limits: {
      minPrice: rules.minPrice,
      maxPrice: rules.maxPrice,
      maxQtyPerOrder: rules.maxQtyPerOrder,
      maxOrdersPerTrader: rules.maxOrdersPerTrader
    },
    categories: CATEGORY_IDS.map(id => ({ id, label: CATEGORY_LABELS[id], count: counts.get(id) || 0 })),
    items,
    orders,
    mineCount: orders.filter(row => row.mine).length,
    historyItemId: cleanId(options.itemId),
    history: publicHistory(store, options.itemId, now),
    historySeries: publicHistorySeries(store, options.itemId, now),
    activity: publicActivity(store, cleanId(viewerCharacterId, 96)),
    shelf: {
      silver: shelf.silver,
      items: shelf.items.map(row => ({ itemId: row.itemId, qty: row.qty, reason: row.reason, at: row.at })),
      sales: shelf.sales
    }
  };
}

module.exports = {
  CATEGORY_IDS,
  CATEGORY_LABELS,
  DEFAULT_RULES,
  STORE_VERSION,
  activeOrders,
  bestPrice,
  bookSide,
  cancelOrder,
  commitShelfClaim,
  creditShelfItems,
  creditShelfSilver,
  expireOrders,
  marketItems,
  normalizeMarketRules,
  normalizeMarketStore,
  ordersOf,
  placeBuyOrder,
  placeSellOrder,
  publicMarket,
  publicOrder,
  orderSaleTax,
  saleTax,
  sanitizeShelf,
  setupFeeFor,
  shelfFor,
  takeBuyOrder,
  takeSellOrder,
  updateOrder
};
