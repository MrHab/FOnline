'use strict';

const culinary = require('./culinary');

const sum = (a, b) => {
  const value = Number(a) + Number(b);
  if (!Number.isFinite(value) || value > Number.MAX_SAFE_INTEGER) throw new Error('Culinary migration quantity overflow');
  return value;
};
const merge = (a, b) => {
  if (Array.isArray(a) && Array.isArray(b)) return a.concat(b);
  if (typeof a === 'number' && typeof b === 'number') return sum(a, b);
  if (a && b && typeof a === 'object' && typeof b === 'object') {
    const result = { ...a };
    for (const [key, value] of Object.entries(b)) {
      if (!(key in result)) result[key] = value;
      else if (['sampledAt', 'lastAt', 'demandAt'].includes(key)) result[key] = Math.max(result[key], value);
      else result[key] = merge(result[key], value);
    }
    return result;
  }
  if (a !== b) throw new Error('Incompatible culinary migration records');
  return a;
};

// Only exact culinary SKU references change. Receipt/event/order identities and
// quest progress are not rewritten. The input is copied before any mutation.
function migrateReferences(config, raw) {
  let changed = false;
  const visit = value => {
    if (typeof value === 'string') {
      const next = culinary.canonicalItemId(config, value);
      changed ||= next !== value;
      return next;
    }
    if (Array.isArray(value)) return value.map(visit);
    if (!value || typeof value !== 'object') return value;
    const out = {};
    for (const [key, child] of Object.entries(value)) {
      const nextKey = culinary.canonicalItemId(config, key);
      changed ||= nextKey !== key;
      const nextValue = visit(child);
      out[nextKey] = nextKey in out ? merge(out[nextKey], nextValue) : nextValue;
    }
    return out;
  };
  const value = visit(raw);
  return { value, changed };
}

function migrateSaves(config, raw, catalog, now = Date.now()) {
  const copy = JSON.parse(JSON.stringify(raw));
  let changed = false;
  const books = [copy.market, copy.factionAuctions, ...Object.values(copy.markets?.books || {})].filter(Boolean);
  // A buyer did not bid for a lower-tier substitute. Cancel old orders and
  // return their actual escrow/stock before mapping the owned goods.
  for (const book of books) for (const [key, order] of Object.entries(book.orders || {})) {
    if (culinary.canonicalItemId(config, order.itemId) === order.itemId) continue;
    const shelves = book.shelves ||= {};
    const shelf = shelves[order.ownerCharacterId] ||= { silver: 0, items: [], sales: 0 };
    if (order.side === 'buy') shelf.silver = sum(shelf.silver || 0, order.escrow || 0);
    else (shelf.items ||= []).push({ itemId: order.itemId, qty: order.qty,
      records: order.records || [], reason: 'returned', at: now });
    delete book.orders[key]; changed = true;
  }
  for (const book of books) for (const field of ['referenceTrades', 'history']) {
    for (const id of Object.keys(book[field] || {})) {
      if (culinary.canonicalItemId(config, id) !== id) { delete book[field][id]; changed = true; }
    }
  }
  // Unfilled system demand and reference prices are not physical custody.
  // Supply reserves, stock lots and flow counters are merged by the walker.
  for (const field of ['orders', 'reference']) for (const id of Object.keys(copy.blackMarket?.[field] || {})) {
    if (culinary.canonicalItemId(config, id) !== id) { delete copy.blackMarket[field][id]; changed = true; }
  }
  for (const store of Object.values(copy.characters || {})) for (const row of Object.values(store || {})) {
    if (row?.state?.foodBuff && culinary.canonicalItemId(config, row.state.foodBuff.itemId) !== row.state.foodBuff.itemId) {
      // Already consumed legacy food cannot retain a forbidden higher-tier buff.
      row.state.foodBuff = null; changed = true;
    }
  }
  const migrated = migrateReferences(config, copy);
  const value = migrated.value;
  const byId = new Map((catalog.items || []).map(item => [item.id, item]));
  for (const store of Object.values(value.characters || {})) for (const [characterId, row] of Object.entries(store || {})) {
    const state = row?.state;
    if (!state) continue;
    const key = items => JSON.stringify(Object.entries(items || {}).sort(([a], [b]) => a.localeCompare(b)));
    const storageIsMirror = state.storage && Object.values(state.factionStorages || {})
      .some(items => key(items) === key(state.storage));
    for (const inventory of [state.inventory, state.storage, ...Object.values(state.factionStorages || {})]) {
      if (!inventory || Array.isArray(inventory)) continue;
      for (const [id, qty] of Object.entries(inventory)) {
        const item = byId.get(id);
        if (!['meal', 'trophy'].includes(item?.culinaryRole) || qty <= item.stackLimit) continue;
        const extra = qty - item.stackLimit;
        inventory[id] = item.stackLimit;
        if (inventory === state.storage && storageIsMirror) continue;
        const book = value.market ||= { orders: {}, shelves: {} };
        const shelf = (book.shelves ||= {})[characterId] ||= { silver: 0, items: [], sales: 0 };
        (shelf.items ||= []).push({ itemId: id, qty: extra, records: [], reason: 'returned', at: now });
        changed = true;
      }
    }
  }
  return { value, changed: changed || migrated.changed };
}

module.exports = { migrateReferences, migrateSaves };
