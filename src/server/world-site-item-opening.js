'use strict';

// Finite current holdings at adapter activation, then first authored imports.
// These counters are opening, never production or currency issuance.
const decimals = require('./world-item-flows');
const record = value => value && typeof value === 'object' && !Array.isArray(value);
const idOf = value => typeof value === 'string' && /^[a-zA-Z0-9_-]{1,128}$/.test(value);
const LEGACY_FRACTION_REASON = 'legacy_site_opening_fraction_unverified';
function normalizeTotals(raw = {}) {
  if (!record(raw)) throw new TypeError('Invalid world site item opening totals');
  const result = {};
  for (const [id, qty] of Object.entries(raw)) {
    if (!idOf(id) || !Number.isSafeInteger(qty) || qty < 0 || id === 'silver')
      throw new TypeError('Invalid world site item opening quantity');
    result[id] = qty;
  }
  return result;
}
function normalizeDecimals(raw = {}) {
  if (!record(raw)) throw new TypeError('Invalid world site fractional opening totals');
  const result = {};
  for (const [id, value] of Object.entries(raw)) {
    if (!idOf(id) || id === 'silver') throw new TypeError('Invalid world site fractional opening item');
    const qty = decimals.quantity(value);
    if (qty !== '0') result[id] = qty;
  }
  return result;
}
function capture(raw, sites = {}, { legacyFractionsKnown = false, legacyItems = [] } = {}) {
  if (raw !== undefined && (!record(raw) || ![1, 2].includes(raw.version) || !record(raw.seenSites)))
    throw new TypeError('Invalid world site item opening state');
  const seenSites = { ...(raw?.seenSites || {}) }, totals = normalizeTotals(raw?.totals);
  const fractionalTotals = normalizeDecimals(raw?.fractionalTotals), fractionalHead = normalizeDecimals(raw?.fractionalHead);
  const unresolvedItems = { ...(raw?.unresolvedItems || {}) };
  for (const [id, reason] of Object.entries(unresolvedItems))
    if (!idOf(id) || id === 'silver' || reason !== LEGACY_FRACTION_REASON)
      throw new TypeError('Invalid world site fractional opening blocker');
  for (const [id, value] of Object.entries(seenSites)) if (!idOf(id) || value !== true)
    throw new TypeError('Invalid world site item opening identity');
  const legacy = raw?.version === 1;
  // A v1 snapshot kept only floor(quantity). Current stock can contain already
  // recorded production, so its present fraction cannot reconstruct the old
  // opening. Even a current integer does not prove the old fraction was zero.
  if (legacy && !legacyFractionsKnown) for (const id of [...Object.keys(totals), ...legacyItems]) {
    if (!idOf(id) || id === 'silver') throw new TypeError('Invalid legacy site opening item');
    unresolvedItems[id] = LEGACY_FRACTION_REASON;
  }
  for (const [id, site] of Object.entries(sites)) {
    if (!idOf(id) || !record(site)) throw new TypeError('Invalid world site item opening owner');
    const seen = !!seenSites[id];
    if (seen && !legacy) continue;
    for (const [sku, value] of Object.entries(site.stockpile || {})) {
      if (sku === 'silver') continue;
      if (!idOf(sku))
        throw new TypeError('Invalid world site item opening stockpile');
      let exact;
      try { exact = decimals.quantity(value); }
      catch { throw new TypeError('Invalid world site item opening stockpile'); }
      const qty = decimals.floor(exact);
      if (seen && !legacyFractionsKnown) { unresolvedItems[sku] = LEGACY_FRACTION_REASON; continue; }
      if (!seen) {
        const next = (totals[sku] || 0) + qty;
        if (!Number.isSafeInteger(next)) throw new RangeError('World site item opening exceeds safe range');
        if (qty) totals[sku] = next;
      }
      const fraction = decimals.subtract(exact, String(qty));
      if (fraction !== '0') fractionalTotals[sku] = decimals.add(fractionalTotals[sku] || '0', fraction);
    }
    seenSites[id] = true;
  }
  // The old integer totals/head keep their existing server adapter. Only the
  // residual goes through world.itemFlowMetrics and its exact source head.
  fractionalDelta({ fractionalTotals, fractionalHead });
  return { version: 2, seenSites, totals, fractionalTotals, fractionalHead, unresolvedItems };
}
function fractionalDelta(raw = {}) {
  const current = normalizeDecimals(raw.fractionalTotals), previous = normalizeDecimals(raw.fractionalHead), rows = [];
  for (const id of new Set([...Object.keys(current), ...Object.keys(previous)])) {
    const qty = decimals.subtract(current[id] || '0', previous[id] || '0');
    if (qty !== '0') rows.push({ id, qty });
  }
  return { rows, head: current };
}
function delta(totals, head) {
  const current = normalizeTotals(totals), previous = normalizeTotals(head), rows = [];
  for (const id of new Set([...Object.keys(current), ...Object.keys(previous)])) {
    if ((current[id] || 0) < (previous[id] || 0)) throw new Error('World site item opening counter reset');
    const qty = (current[id] || 0) - (previous[id] || 0);
    if (qty) rows.push({ id, qty });
  }
  return { rows, head: current };
}
module.exports = { capture, delta, fractionalDelta, normalizeTotals, LEGACY_FRACTION_REASON };
