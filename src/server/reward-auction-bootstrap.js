'use strict';
const { bootstrapRows } = require('./reward-market');

// System lots expire into the system shelf and are relisted from those same
// units. The persistent marker prevents replenishment after purchase/restart.
function seedAuction(book, items, config, hubId, createRecord, now = Date.now()) {
  book.bootstrap ||= {};
  const first = !book.bootstrap.rewardMarket;
  const owner = 'system_bootstrap';
  const shelf = book.shelves[owner];
  const rows = first ? bootstrapRows(items, config, 'auction')
    : (shelf?.items || []).map(row => ({ id: row.itemId, qty: row.qty, records: row.records }));
  if (!rows.length && !first) return false;
  const index = new Map(items.map(item => [item.id, item]));
  const hubKey = String(hubId).toLowerCase().replace(/[^a-z0-9]/g, '');
  for (const row of rows) {
    const item = index.get(row.id); if (!item) continue;
    const units = item.conditionMode === 'runtime' ? Array(row.qty).fill(1) : [row.qty];
    for (let i = 0; i < units.length; i++) {
      const counter = ++book.counter;
      const id = `seed_${hubId}_${counter}`;
      const records = item.conditionMode === 'runtime'
        ? [row.records?.[i] || createRecord(row.id, `ui_${row.id}_seed_${hubKey}x${counter.toString(36)}`)] : [];
      book.orders[id] = { id, side: 'sell', itemId: row.id, category: item.category,
        qty: units[i], filled: 0, price: Math.max(1, Math.ceil(item.basePrice * 1.15)),
        escrow: 0, records: records.filter(Boolean), ownerCharacterId: owner,
        ownerName: 'Стартовый запас', taxPct: 0, createdAt: now, updatedAt: 0,
        durationMs: 30 * 24 * 3600000, expiresAt: now + 30 * 24 * 3600000 };
    }
  }
  if (shelf) { shelf.items = []; shelf.silver = 0; }
  book.bootstrap.rewardMarket = book.bootstrap.rewardMarket || now || 1;
  return true;
}


// Explicit staged source for joint auction + item-flow publication. The legacy
// boolean API above intentionally remains base-only for existing callers.
const crypto = require('node:crypto');
const STARTER_VERSION = 1;
const DAY = 24 * 3600000;
const clone = value => {
  if (Array.isArray(value)) return value.map(clone);
  if (value && typeof value === 'object') {
    const proto = Object.getPrototypeOf(value);
    if (proto === Object.prototype || proto === null) {
      const result = Object.create(proto);
      for (const [key, child] of Object.entries(value)) Object.defineProperty(result, key, { value: clone(child), enumerable: true, writable: true, configurable: true });
      return result;
    }
  }
  return structuredClone(value);
};
const whole = (value, label, min = 0) => {
  if (!Number.isSafeInteger(value) || value < min) throw new RangeError(`Invalid auction seed ${label}`);
  return value;
};
const identity = (value, label) => {
  if (typeof value !== 'string' || !/^[a-zA-Z0-9_-]{1,96}$/.test(value)) throw new TypeError(`Invalid auction seed ${label}`);
  return value;
};
const plain = value => value && typeof value === 'object' && !Array.isArray(value)
  && [Object.prototype, null].includes(Object.getPrototypeOf(value));
const quantities = rows => {
  const totals = new Map();
  for (const row of rows) totals.set(row.id, whole((totals.get(row.id) || 0) + whole(row.qty, 'quantity', 1), 'quantity total', 1));
  return [...totals].sort(([a], [b]) => a.localeCompare(b)).map(([id, qty]) => ({ id, qty }));
};
function starterPolicy(items, config, hubId) {
  const raw = config.bootstrap?.constructionStarter;
  if (raw === undefined || raw === null) return null;
  if (!plain(raw) || Object.keys(raw).sort().join() !== ['id', 'items', 'version'].join()
    || raw.version !== STARTER_VERSION || !plain(raw.items) || !Object.keys(raw.items).length)
    throw new TypeError('Invalid construction starter policy');
  const id = identity(raw.id, 'construction identity'), rows = [];
  for (const [sku, qty] of Object.entries(raw.items)) {
    identity(sku, 'construction SKU'); whole(qty, 'construction quantity', 1);
    const item = items.find(item => item.id === sku);
    if (!item || item.category !== 'materials' || item.conditionMode !== 'none')
      throw new TypeError(`Unsupported construction starter SKU: ${sku}`);
    whole(item.basePrice, 'construction price', 1);
    whole(Math.ceil(item.basePrice * 1.15), 'construction ask', 1);
    rows.push({ id: sku, qty });
  }
  const sorted = quantities(rows), values = Object.fromEntries(sorted.map(row => [row.id, row.qty]));
  const policyHash = crypto.createHash('sha256').update(JSON.stringify({ id, version: STARTER_VERSION, items: values })).digest('hex');
  return { id, version: STARTER_VERSION, sourceId: `auction-construction:${hubId}:${id}:v${STARTER_VERSION}`,
    policyHash, items: values, rows: sorted };
}
// Declared finite-source rows for read-only graphs, never an emission receipt.
function constructionStarterRows(items, config, hubId = 'world') {
  if (!Array.isArray(items) || !plain(config)) throw new TypeError('Invalid construction starter inputs');
  identity(hubId, 'hub identity');
  const policy = starterPolicy(items, config, hubId);
  return policy ? clone(policy.rows) : [];
}
function hasStarter(book, policy) {
  if (!policy || !Object.hasOwn(book.bootstrap || {}, 'constructionStarter')) return false;
  const saved = book.bootstrap.constructionStarter;
  if (!plain(saved) || Object.keys(saved).sort().join() !== ['at', 'id', 'items', 'policyHash', 'sourceId', 'version'].join()
    || saved.id !== policy.id || saved.version !== policy.version || saved.sourceId !== policy.sourceId
    || saved.policyHash !== policy.policyHash || !plain(saved.items)) throw new Error('Conflicting construction starter source');
  whole(saved.at, 'construction source time');
  const rows = quantities(Object.entries(saved.items).map(([id, qty]) => ({ id, qty })));
  if (JSON.stringify(rows) !== JSON.stringify(policy.rows)) throw new Error('Conflicting construction starter quantities');
  return true;
}
function stageAuctionSeed(book, items, config, hubId, createRecord, now = Date.now()) {
  if (!plain(book) || !Array.isArray(items) || !plain(config)) throw new TypeError('Invalid auction seed inputs');
  if (book.bootstrap !== undefined && !plain(book.bootstrap) || book.shelves !== undefined && !plain(book.shelves))
    throw new TypeError('Invalid auction seed container');
  if (book.shelves?.system_bootstrap !== undefined && !plain(book.shelves.system_bootstrap))
    throw new TypeError('Invalid system bootstrap shelf');
  identity(hubId, 'hub identity'); whole(now, 'time'); whole(now + 30 * DAY, 'expiry');
  const policy = starterPolicy(items, config, hubId), already = hasStarter(book, policy);
  const first = !book.bootstrap?.rewardMarket, shelf = book.shelves?.system_bootstrap;
  const relist = shelf?.items || [];
  if (!Array.isArray(relist)) throw new TypeError('Invalid system bootstrap shelf');
  // Do not scan/clone the complete order book or infer shortages on daily reads.
  if (!first && (!policy || already) && !relist.length)
    return { changed: false, book, openingRows: [], sources: [], relistedRows: [] };
  const draft = clone(book);
  draft.orders ||= {}; draft.shelves ||= {}; draft.bootstrap ||= {};
  if (!plain(draft.orders) || !plain(draft.shelves) || !plain(draft.bootstrap)) throw new TypeError('Invalid auction seed store');
  whole(draft.counter ??= 0, 'counter');
  const index = new Map(items.map(item => [item.id, item]));
  if (index.size !== items.length) throw new TypeError('Duplicate auction seed catalog identity');
  const hubKey = hubId.toLowerCase().replace(/[^a-z0-9]/g, '');
  function append(rows, relocating = false) {
    const added = [];
    for (const row of rows) {
      const item = index.get(row.id);
      if (!item) { if (relocating) throw new Error(`Unknown bootstrap shelf SKU: ${row.id}`); continue; }
      const qty = whole(row.qty, 'lot quantity', 1), price = whole(Math.max(1, Math.ceil(item.basePrice * 1.15)), 'ask', 1);
      whole(qty * price, 'lot value', 1);
      const records = row.records || [];
      if (!Array.isArray(records) || records.length > qty) throw new TypeError('Ambiguous bootstrap runtime records');
      if (relocating && (item.conditionMode === 'runtime' && records.length !== qty
        || item.conditionMode !== 'runtime' && records.length
        || row.condition !== undefined && row.condition !== 100 && item.conditionMode !== 'runtime'))
        throw new Error('Unrepresentable bootstrap shelf condition/records');
      if (relocating && records.some(record => !plain(record) || typeof (record.itemRuntimeId || record.id) !== 'string' || !(record.itemRuntimeId || record.id)))
        throw new Error('Missing bootstrap runtime identity');
      const units = item.conditionMode === 'runtime' ? Array(qty).fill(1) : [qty];
      for (let i = 0; i < units.length; i++) {
        const counter = draft.counter = whole(draft.counter + 1, 'counter', 1), id = `seed_${hubId}_${counter}`;
        if (Object.hasOwn(draft.orders, id)) throw new Error('Auction seed order identity collision');
        const held = item.conditionMode === 'runtime'
          ? [records[i] || createRecord(row.id, `ui_${row.id}_seed_${hubKey}x${counter.toString(36)}`)] : [];
        draft.orders[id] = { id, side: 'sell', itemId: row.id, category: item.category, qty: units[i], filled: 0, price,
          escrow: 0, records: held.filter(Boolean), ownerCharacterId: 'system_bootstrap', ownerName: 'Стартовый запас',
          taxPct: 0, createdAt: now, updatedAt: 0, durationMs: 30 * DAY, expiresAt: now + 30 * DAY };
      }
      added.push({ id: row.id, qty });
    }
    return quantities(added);
  }
  const sources = [], opening = [];
  if (first) {
    const rows = append(bootstrapRows(items, config, 'auction'));
    if (rows.length) { sources.push({ sourceId: `auction-base:${hubId}:rewardMarket-v1`, kind: 'base', rows }); opening.push(...rows); }
  }
  // A shelf already contains physical units. Move them even on a legacy book
  // with no base marker; never erase those units while adding a new source.
  const relistedRows = append(relist.map(row => ({ ...row, id: row.itemId })), true);
  if (draft.shelves.system_bootstrap) draft.shelves.system_bootstrap.items = [];
  draft.bootstrap.rewardMarket = draft.bootstrap.rewardMarket || now || 1;
  if (policy && !already) {
    const rows = append(policy.rows);
    sources.push({ sourceId: policy.sourceId, kind: 'construction', rows }); opening.push(...rows);
    draft.bootstrap.constructionStarter = { id: policy.id, version: policy.version, sourceId: policy.sourceId,
      at: now, policyHash: policy.policyHash, items: clone(policy.items) };
  }
  return { changed: true, book: draft, openingRows: quantities(opening), sources, relistedRows };
}
module.exports = { seedAuction, stageAuctionSeed, constructionStarterRows };
