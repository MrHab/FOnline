'use strict';

// Cash accounting is independent of procurement permissions and item values.
// Callers stage this object with the actual owning balances in the same commit.
const SCHEMA = 'roa.monetaryLedger.v1';
const counters = ['issued', 'burned', 'transferred'];
const copy = value => structuredClone(value);
const dictionary = value => value && typeof value === 'object' && !Array.isArray(value) ? value : {};

function amount(value, label = 'money') {
  if (!Number.isSafeInteger(value) || value < 0) throw new TypeError(`Invalid ${label} quantity`);
  return value;
}

function checked(value, label = 'money') {
  if (value < 0n || value > BigInt(Number.MAX_SAFE_INTEGER)) throw new RangeError(`${label} exceeds the safe integer range`);
  return Number(value);
}

function sourceId(value) {
  if (typeof value !== 'string' || !value.length || value.length > 512 || /[\u0000-\u001f\u007f]/u.test(value))
    throw new TypeError('A monetary source needs a complete trusted ID');
  return value;
}

function quantities(raw = {}) {
  return Object.fromEntries(counters.map(key => [key, amount(raw[key] ?? 0, key)]));
}

function time(value) { return amount(value, 'timestamp'); }

function custodySnapshot(raw) {
  const circulating = amount(raw?.circulating, 'circulating'), frozen = amount(raw?.frozen, 'frozen');
  const total = checked(BigInt(circulating) + BigInt(frozen));
  if (amount(raw?.total, 'custody total') !== total) throw new Error('Custody categories do not match their total');
  return { total, circulating, frozen, pending: amount(raw?.pending ?? 0, 'pending'),
    byCustody: copy(dictionary(raw?.byCustody)), unresolved: copy(raw?.unresolved || []),
    excluded: copy(raw?.excluded || []) };
}

function initialize(custody, cumulative = {}, now = Date.now()) {
  const opening = custodySnapshot(custody), sources = {};
  for (const [id, raw] of Object.entries(dictionary(cumulative))) {
    const head = quantities(raw);
    Object.defineProperty(sources, sourceId(id), { enumerable: true, writable: true, configurable: true,
      value: { kind: 'cumulative', baseline: copy(head), head, totals: quantities() } });
  }
  return { schema: SCHEMA, version: 1, initializedAt: time(now), updatedAt: time(now),
    opening, totals: quantities(), sources, lastAudit: null };
}

function normalize(raw) {
  if (raw == null) return null;
  if (raw.schema !== SCHEMA || raw.version !== 1) throw new Error('Unsupported monetary ledger');
  const sources = {};
  for (const [id, row] of Object.entries(dictionary(raw.sources))) {
    sourceId(id);
    if (!['cumulative', 'direct'].includes(row?.kind)) throw new Error('Invalid monetary source kind');
    const head = quantities(row.head), baseline = quantities(row.baseline), totals = quantities(row.totals);
    for (const key of counters) if (head[key] < baseline[key] || totals[key] !== head[key] - baseline[key])
      throw new Error('Monetary source history is inconsistent');
    Object.defineProperty(sources, id, { enumerable: true, writable: true, configurable: true,
      value: { kind: row.kind, baseline, head, totals } });
  }
  const totals = quantities(raw.totals);
  for (const key of counters) {
    const sum = Object.values(sources).reduce((n, row) => n + BigInt(row.totals[key]), 0n);
    if (checked(sum) !== totals[key]) throw new Error('Monetary source totals are inconsistent');
  }
  return { schema: SCHEMA, version: 1, initializedAt: time(raw.initializedAt), updatedAt: time(raw.updatedAt),
    opening: custodySnapshot(raw.opening), totals, sources,
    lastAudit: raw.lastAudit ? copy(raw.lastAudit) : null };
}

function withSource(state, id, row, delta, now) {
  const totals = Object.fromEntries(counters.map(key => [key,
    checked(BigInt(state.totals[key]) + BigInt(delta[key]), key)]));
  return { ...state, updatedAt: time(now), totals, sources: { ...state.sources, [id]: row } };
}

function syncCumulative(state, snapshots = {}, now = Date.now()) {
  let staged = state;
  for (const [rawId, values] of Object.entries(dictionary(snapshots))) {
    const id = sourceId(rawId), previous = Object.hasOwn(staged.sources, id) ? staged.sources[id] : null;
    if (previous && previous.kind !== 'cumulative') throw new Error('Monetary source kind changed');
    const head = quantities(values), oldHead = previous?.head || quantities();
    for (const key of counters) if (head[key] < oldHead[key]) throw new Error(`Monetary counter reset: ${id}/${key}`);
    const delta = Object.fromEntries(counters.map(key => [key, head[key] - oldHead[key]]));
    if (previous && counters.every(key => delta[key] === 0)) continue;
    const baseline = previous?.baseline || quantities();
    const row = { kind: 'cumulative', baseline, head,
      totals: Object.fromEntries(counters.map(key => [key, head[key] - baseline[key]])) };
    staged = withSource(staged, id, row, delta, now);
  }
  return staged;
}

// Direct mutations are counted only by the domain that knows the operation.
// Its existing durable operation/claim journal remains the replay authority.
function record(state, rawId, values = {}, now = Date.now()) {
  const id = sourceId(rawId), delta = quantities(values);
  if (counters.every(key => delta[key] === 0)) return state;
  const previous = Object.hasOwn(state.sources, id) ? state.sources[id] : null;
  if (previous && previous.kind !== 'direct') throw new Error('Monetary source kind changed');
  const head = Object.fromEntries(counters.map(key => [key,
    checked(BigInt(previous?.head[key] || 0) + BigInt(delta[key]), key)]));
  return withSource(state, id, { kind: 'direct', baseline: quantities(), head, totals: copy(head) }, delta, now);
}

function audit(state, rawCustody, now = Date.now(), coverageAssessment = null) {
  const custody = custodySnapshot(rawCustody);
  const expectedTotal = checked(BigInt(state.opening.total) + BigInt(state.totals.issued) - BigInt(state.totals.burned));
  const gap = Number(BigInt(custody.total) - BigInt(expectedTotal));
  if (!Number.isSafeInteger(gap)) throw new RangeError('Monetary discrepancy exceeds the safe integer range');
  const report = { at: time(now), expectedTotal, actualTotal: custody.total, gap,
    reconciled: gap === 0 && custody.unresolved.length === 0,
    circulating: custody.circulating, frozen: custody.frozen, pending: custody.pending,
    byCustody: custody.byCustody, unresolved: custody.unresolved, excluded: custody.excluded,
    // Equality alone is evidence for the exercised interval, not full coverage.
    // Only the production registry's explicit assessment can certify its
    // reviewed source set; a discrepancy still makes that proof unusable.
    coverageComplete: coverageAssessment?.registryVersion === 1
      && coverageAssessment.coverageComplete === true
      && Array.isArray(coverageAssessment.blockers) && coverageAssessment.blockers.length === 0
      && gap === 0 && custody.unresolved.length === 0 && state.opening.unresolved.length === 0,
    ...(coverageAssessment ? { coverageAssessment: copy(coverageAssessment) } : {}) };
  return { ...state, updatedAt: time(now), lastAudit: report };
}

module.exports = { SCHEMA, initialize, normalize, syncCumulative, record, audit };
