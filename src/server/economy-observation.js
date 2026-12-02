'use strict';

// Advisory telemetry only. Sampling never changes a wallet, reward or price.
const HOUR = 3600000;
const VERSION = 1;
const FIELDS = ['issued', 'burned', 'transferred'];
const copy = value => structuredClone(value);
function amount(value, name) {
  if (!Number.isSafeInteger(value) || value < 0) throw new TypeError(`Invalid economy observation ${name}`);
  return value;
}
function checked(value) {
  if (value < 0n || value > BigInt(Number.MAX_SAFE_INTEGER)) throw new RangeError('Economy observation exceeds safe range');
  return Number(value);
}
const totals = raw => Object.fromEntries(FIELDS.map(id => [id, amount(raw?.[id] ?? 0, id)]));
function normalizeConfig(raw = {}) {
  if (!raw || typeof raw !== 'object' || Array.isArray(raw)) raw = {};
  const integer = (id, fallback, min, max) =>
    Math.min(max, Math.max(min, Number.isSafeInteger(raw[id]) ? raw[id] : fallback));
  const windowHours = integer('windowHours', 24, 1, 168);
  return Object.freeze({ windowHours, historyHours: integer('historyHours', 48, windowHours, 336),
    minObservationMinutes: integer('minObservationMinutes', 60, 1, windowHours * 60),
    maxAuditAgeMinutes: integer('maxAuditAgeMinutes', 2, 1, 60),
    maxSampleGapMinutes: integer('maxSampleGapMinutes', 60, 1, windowHours * 60) });
}
function normalize(raw) {
  if (raw == null) return null;
  if (raw.version !== VERSION || !Array.isArray(raw.buckets)) throw new Error('Unsupported economy observation');
  const initializedAt = amount(raw.initializedAt, 'initial time'), sampledAt = amount(raw.sampledAt, 'sample time');
  if (sampledAt < initializedAt) throw new Error('Economy observation time moved backwards');
  let previous = -1;
  const buckets = raw.buckets.map(row => {
    const hour = amount(row.hour, 'hour'), from = amount(row.from, 'interval start'), to = amount(row.to, 'interval end');
    if (hour <= previous || from < initializedAt || to < from || to > sampledAt || Math.floor(to / HOUR) !== hour)
      throw new Error('Invalid economy observation interval');
    previous = hour;
    return { hour, from, to, ...totals(row), coarse: row.coarse === true };
  });
  const head = totals(raw.head);
  for (const id of FIELDS) if (buckets.reduce((sum, row) => sum + BigInt(row[id]), 0n) > BigInt(head[id]))
    throw new Error('Economy observation history exceeds its counter head');
  return { version: VERSION, initializedAt, sampledAt, head, buckets };
}
function sample(raw, ledger, config = normalizeConfig(), now = Date.now()) {
  amount(now, 'timestamp');
  const head = totals(ledger?.totals), previous = normalize(raw);
  if (!previous) return { version: VERSION, initializedAt: now, sampledAt: now, head, buckets: [] };
  if (now < previous.sampledAt) throw new Error('Economy observation timestamp moved backwards');
  const delta = Object.fromEntries(FIELDS.map(id => {
    if (head[id] < previous.head[id]) throw new Error(`Economy observation counter reset: ${id}`);
    return [id, head[id] - previous.head[id]];
  }));
  const hour = Math.floor(now / HOUR), first = hour - config.historyHours + 1;
  const buckets = previous.buckets.filter(row => row.hour >= first).map(copy);
  if (FIELDS.some(id => delta[id] > 0)) {
    let bucket = buckets[buckets.length - 1];
    if (!bucket || bucket.hour !== hour) {
      bucket = { hour, from: previous.sampledAt, to: now, ...totals(), coarse: false };
      buckets.push(bucket);
    }
    bucket.to = now;
    bucket.coarse ||= now - previous.sampledAt > config.maxSampleGapMinutes * 60000;
    for (const id of FIELDS) bucket[id] = checked(BigInt(bucket[id]) + BigInt(delta[id]));
  }
  return { version: VERSION, initializedAt: previous.initializedAt, sampledAt: now, head, buckets };
}
function publicState(raw, ledger, config = normalizeConfig(), now = Date.now()) {
  amount(now, 'timestamp');
  const state = normalize(raw), audit = ledger?.lastAudit;
  const start = Math.floor(now / HOUR) - config.windowHours + 1;
  const from = state ? Math.max(state.initializedAt, start * HOUR) : now;
  const selected = state?.buckets.filter(row => row.hour >= start && row.hour <= Math.floor(now / HOUR)) || [];
  const flow = Object.fromEntries(FIELDS.map(id => [id,
    checked(selected.reduce((sum, row) => sum + BigInt(row[id]), 0n))]));
  const net = Number(BigInt(flow.issued) - BigInt(flow.burned));
  let status, recommendation;
  if (!audit || !Number.isSafeInteger(audit.at) || audit.at > now
    || now - audit.at > config.maxAuditAgeMinutes * 60000) {
    status = 'audit-stale'; recommendation = 'Нужна актуальная сверка общего денежного журнала.';
  } else if (audit.gap !== 0 || (audit.unresolved || []).length || audit.reconciled !== true) {
    status = 'accounting-unresolved'; recommendation = 'Сначала устранить расхождение и неизвестные владения денег.';
  } else if (!state || now < state.sampledAt || now - state.sampledAt > config.maxSampleGapMinutes * 60000
    || selected.some(row => row.coarse)) {
    status = 'observation-gap'; recommendation = 'Нужен непрерывный период наблюдения денежного оборота.';
  } else if (FIELDS.some(id => state.head[id] !== ledger.totals?.[id])) {
    status = 'observation-pending'; recommendation = 'Денежные изменения ожидают принятия общего сохранения.';
  } else if (now - from < config.minObservationMinutes * 60000) {
    status = 'warming-up'; recommendation = 'Накапливается история общего денежного оборота.';
  } else if (net > 0) {
    status = 'money-growth'; recommendation = 'Денежная масса растёт: проверить бюджеты наград и фактические стоки.';
  } else if (net < 0) {
    status = 'money-contraction'; recommendation = 'Денежная масса сокращается: проверить доходность PvE и доступность снабжения.';
  } else {
    status = 'balanced-observed'; recommendation = 'В наблюдаемом периоде выпуск совпадает со сжиганием; проверить цены и снабжение.';
  }
  return { mode: 'observe', status, recommendation, from, to: state?.sampledAt ?? now,
    observedMinutes: state ? Math.max(0, Math.floor((Math.min(now, state.sampledAt) - from) / 60000)) : 0,
    ...flow, net, priceInflationMeasured: false, automaticChanges: false,
    coverageComplete: audit?.coverageComplete === true };
}

module.exports = { VERSION, normalizeConfig, normalize, sample, publicState };
