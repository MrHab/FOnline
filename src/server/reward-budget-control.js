'use strict';

// Prospective permissions, never a wallet. Active production admissions require
// a complete source/custody audit and accepted route-cost evidence. Simulation
// proofs explicitly cover only their exercised cohort sources.
const crypto = require('node:crypto');
const observation = require('./economy-observation');
const incomeAttribution = require('./reward-income-attribution');
const HOUR = 3600000, BPS = 10000;
const LIQUID = Object.freeze(['accountMarks', 'characterWallets', 'characterStorage',
  'personalBases', 'clanStorage', 'marketShelves', 'plotPayouts']);
const OWNED = Object.freeze([...LIQUID, 'marketEscrow', 'plotEscrow', 'siegePledges']);
const copy = value => structuredClone(value);
const safe = (n, label) => {
  if (!Number.isSafeInteger(n) || n < 0) throw new TypeError(`Invalid budget-control ${label}`);
  return n;
};
const checked = n => {
  if (n < 0n || n > BigInt(Number.MAX_SAFE_INTEGER)) throw new RangeError('Budget-control quantity exceeds safe range');
  return Number(n);
};
const sum = rows => checked(rows.reduce((n, value) => n + BigInt(safe(value, 'sum')), 0n));
const mulDiv = (a, b, divisor) => checked(BigInt(a) * BigInt(b) / BigInt(divisor));
const ceilDiv = (a, divisor) => checked((BigInt(a) + BigInt(divisor) - 1n) / BigInt(divisor));
function sourceSetHash(ledger) {
  return crypto.createHash('sha256').update(JSON.stringify(Object.keys(ledger?.sources || {}).sort())).digest('hex');
}
function normalizeConfig(raw = {}) {
  const integer = (key, fallback, low, high) => Math.min(high, Math.max(low,
    Number.isSafeInteger(raw[key]) ? raw[key] : fallback));
  if (raw.mode && !['dry-run', 'simulation', 'active'].includes(raw.mode)) throw new Error('Budget control supports dry-run, active, or explicit simulation only');
  // Hour buckets include the current partial hour. A one-hour window can never
  // accumulate the default60-minute proof at an hour boundary; keep>=2hours.
  const windowHours = integer('windowHours', 24, 2, 168);
  return Object.freeze({ mode: raw.mode || 'dry-run', windowHours,
    historyHours: Math.max(windowHours, integer('historyHours', 48, 24, 336)), targetGrowthBps: integer('targetGrowthBps', 0, 0, 1000),
    maxChangeBpsPerHour: integer('maxChangeBpsPerHour', 250, 1, 2000),
    emaHalfLifeMinutes: integer('emaHalfLifeMinutes', 120, 1, 1440),
    maxAuditAgeMinutes: integer('maxAuditAgeMinutes', 2, 1, 60),
    decisionMinutes: integer('decisionMinutes', 1, 1, 60),
    maxQuoteAgeMinutes: integer('maxQuoteAgeMinutes', 2, 1, 60),
    minObservationMinutes: Math.min(windowHours * 60, integer('minObservationMinutes', 60, 1, 1440)),
    maxSampleGapMinutes: integer('maxSampleGapMinutes', 60, 1, 1440) });
}
function normalizeState(raw, now = 0) {
  safe(now, 'time');
  if (!raw) return { version: 1, revision: 0, policyRevision: 0, factorBps: BPS, smoothedTargetBps: BPS,
    evaluatedAt: now, samples: [], window: null };
  if (raw.version !== 1 || !Array.isArray(raw.samples) || raw.samples.length > 338)
    throw new Error('Unsupported or unbounded reward budget control');
  const next = copy(raw);
  next.policyRevision ??= 0; safe(next.policyRevision, 'policy revision');
  safe(next.revision, 'revision'); safe(next.evaluatedAt, 'decision time');
  for (const id of ['factorBps', 'smoothedTargetBps']) if (!Number.isFinite(next[id]) || next[id] < 0 || next[id] > BPS)
    throw new Error('Invalid budget factor');
  if (!Number.isInteger(next.factorBps)) throw new Error('Budget factor must be whole basis points');
  let previous = -1;
  for (const row of next.samples) {
    for (const key of ['at', 'liquid', 'owned', 'controlledIssued']) safe(row[key], key);
    if (row.at <= previous || row.at > now) throw new Error('Invalid budget custody history');
    previous = row.at;
  }
  if (next.evaluatedAt > now) throw new Error('Budget-control time moved backwards');
  if (next.window) {
    for (const key of ['id', 'allowance', 'reserved']) safe(next.window[key], key);
    if (next.window.reserved > next.window.allowance) throw new Error('Budget permission was overcommitted');
    if (next.liveVersion === 1) {
      for (const key of ['authoredAdmissionUpper', 'mandatoryPersonalReserved', 'fundingPermissionReserved', 'targetShortfall', 'targetAllowance'])
        safe(next.window[key], key);
      if (next.window.reserved > next.window.authoredAdmissionUpper
        || sum([next.window.mandatoryPersonalReserved, next.window.fundingPermissionReserved]) !== next.window.reserved)
        throw new Error('Live budget reservation differs from accepted admissions');
    }
  }
  if (next.custodyContinuity !== undefined) {
    const meta = next.custodyContinuity;
    if (!meta || typeof meta !== 'object' || Array.isArray(meta) || meta.version !== 1
      || Object.keys(meta).some(key => !['version', 'checkedAt', 'lastValidAt', 'scopeKey'].includes(key))
      || !/^[a-f0-9]{64}$/.test(meta.scopeKey || '')) throw new Error('Unsupported custody continuity');
    safe(meta.checkedAt, 'custody continuity checked time');
    if (meta.checkedAt > now) throw new Error('Custody continuity time moved backwards');
    if (meta.lastValidAt !== null) {
      safe(meta.lastValidAt, 'custody continuity valid time');
      if (meta.lastValidAt > meta.checkedAt || next.samples.some(row => row.at > meta.lastValidAt))
        throw new Error('Invalid custody continuity history');
    } else if (next.samples.length) throw new Error('Unconfirmed custody history was retained');
  }
  return next;
}
function humanCustody(custody) {
  const get = keys => sum(keys.map(key => safe(custody?.byCustody?.[key]?.circulating ?? 0, `custody ${key}`)));
  return { liquid: get(LIQUID), owned: get(OWNED) };
}

// This scalar head is updated only by an actual controller invocation with
// currently valid native audit/observation/custody. It is NOT a background job.
function custodyHistory(state, { valid, latest, coverage, ledger, evaluator, config: cfg, now }) {
  const scopeKey = crypto.createHash('sha256').update(JSON.stringify({ evaluator,
    mode: cfg.mode, scope: coverage?.scope || 'global', manifestHash: coverage?.manifestHash || null,
    sourceSetHash: sourceSetHash(ledger), windowHours: cfg.windowHours, historyHours: cfg.historyHours,
    minObservationMinutes: cfg.minObservationMinutes, maxAuditAgeMinutes: cfg.maxAuditAgeMinutes,
    maxSampleGapMinutes: cfg.maxSampleGapMinutes })).digest('hex');
  let samples = state.samples.filter(row => now - row.at <= cfg.historyHours * HOUR);
  const previous = state.custodyContinuity, reasons = [];
  if (!valid) return { samples: [], reasons,
    custodyContinuity: { version: 1, checkedAt: now, lastValidAt: null, scopeKey } };
  if ((!previous && state.samples.length) || previous && previous.scopeKey !== scopeKey) {
    samples = []; reasons.push('custody-continuity-unconfirmed');
  } else if (previous?.lastValidAt !== null && previous?.lastValidAt !== undefined
    && now - previous.lastValidAt > cfg.maxSampleGapMinutes * 60000) {
    samples = []; reasons.push('custody-gap');
  }
  if (!samples.length || Math.floor(samples.at(-1).at / HOUR) !== Math.floor(now / HOUR))
    samples.push(latest);
  return { samples, reasons, custodyContinuity: { version: 1, checkedAt: now, lastValidAt: now, scopeKey } };
}

// Cash actually emitted and permission for a future purchase are different.
// The authored treasury split and premium's original50% remain unchanged. Bounds cover
// an unknown funding remainder and ordering of premium participants. A fully
// reserved base budget is never a lower bound on actual monetary issuance:
// unfilled procurement permission has no cash custodian.
function budgetProof({ baselineBudget, activityCount, premiumCount = 0, fundingShareBps = 2000 }, factorBps = BPS) {
  safe(baselineBudget, 'baseline budget'); safe(activityCount, 'activity count'); safe(premiumCount, 'premium count');
  safe(fundingShareBps, 'funding share');
  if (fundingShareBps > BPS) throw new Error('Invalid treasury funding share');
  if (premiumCount > activityCount || !Number.isInteger(factorBps) || factorBps < 0 || factorBps > BPS)
    throw new Error('Invalid prospective reward population/factor');
  const perActivityBudget = mulDiv(baselineBudget, factorBps, BPS);
  const baseBudget = checked(BigInt(perActivityBudget) * BigInt(activityCount));
  const fundingFloor = value => mulDiv(value, fundingShareBps, BPS);
  const fundingCeiling = value => checked((BigInt(value) * BigInt(fundingShareBps) + BigInt(BPS - 1)) / BigInt(BPS));
  const futureFundingPermissionUpper = fundingCeiling(baseBudget);
  const cashUpperPerActivity = perActivityBudget - fundingFloor(perActivityBudget);
  const premiumCashUpper = checked(BigInt(cashUpperPerActivity) * BigInt(premiumCount));
  const premiumBonusUpper = Math.floor(premiumCashUpper / 2);
  const premiumBonusLower = checked(BigInt(Math.floor((perActivityBudget - fundingCeiling(perActivityBudget)) / 2))
    * BigInt(premiumCount));
  const basePersonalCashLower = baseBudget - futureFundingPermissionUpper;
  const basePersonalCashUpper = baseBudget - fundingFloor(baseBudget);
  const personalCashLower = sum([basePersonalCashLower, premiumBonusLower]);
  const personalCashUpper = sum([basePersonalCashUpper, premiumBonusUpper]);
  return { perActivityBudget, baseBudget, fundingShareBps, futureFundingPermissionUpper,
    basePersonalCashLower, basePersonalCashUpper, premiumBonusLower, premiumBonusUpper,
    personalCashLower, personalCashUpper,
    mandatoryPersonalEmissionLower: personalCashLower,
    mandatoryPersonalEmissionUpper: personalCashUpper,
    fullReservationLower: sum([baseBudget, premiumBonusLower]),
    maxNewPermissionReservation: sum([baseBudget, premiumBonusUpper]) };
}
function viabilityProof(routes = []) {
  const scope = { basis: 'cash-only-policy', includesRealizedLootSales: false,
    includesOpeningLiquidity: false, provesUniversalEconomicInfeasibility: false };
  if (!Array.isArray(routes) || !routes.length) return { complete: false, floorBps: BPS,
    mandatoryPersonalEmissionLower: 0, baselineFullReservationUpper: 0,
    ...scope, reasons: ['viability-missing'], routes: [] };
  const out = [], reasons = [];
  let floorBps = 0, necessaryFloorBps = 0;
  for (const row of routes) {
    const incomePolicy = row.cashOnlyIncomePolicy || 'actual-cohort';
    if (!['actual-cohort', 'nonpremium'].includes(incomePolicy)) throw new Error('Invalid cash-only income policy');
    const cash = (proof, bound) => proof[incomePolicy === 'nonpremium'
      ? `basePersonalCash${bound}` : `personalCash${bound}`];
    const supplies = row.supplies || [];
    if (!supplies.length) reasons.push('supply-proof-missing');
    let ready = true;
    const cost = sum(supplies.map(supply => {
      for (const id of ['requiredQty', 'availableQty', 'unitPrice', 'makerUnitCostMicros', 'makerNetUnitPriceMicros']) safe(supply[id], id);
      if (supply.availableQty < supply.requiredQty) { ready = false; reasons.push('supply-unavailable'); }
      if (supply.makerNetUnitPriceMicros < supply.makerUnitCostMicros) { ready = false; reasons.push('supply-maker-unprofitable'); }
      return checked(BigInt(supply.requiredQty) * BigInt(supply.unitPrice));
    }).concat([safe(row.otherCashCost ?? 0, 'other viability cost')]));
    const baseline = budgetProof(row);
    if (!row.activityCount || cash(baseline, 'Lower') < cost) reasons.push('author-budget-below-cash-only-policy');
    let lo = 0, hi = BPS;
    while (lo < hi) { const mid = Math.floor((lo + hi) / 2);
      if (cash(budgetProof(row, mid), 'Lower') >= cost) hi = mid; else lo = mid + 1; }
    floorBps = Math.max(floorBps, lo);
    let necessaryLo = 0, necessaryHi = BPS;
    while (necessaryLo < necessaryHi) { const mid = Math.floor((necessaryLo + necessaryHi) / 2);
      if (cash(budgetProof(row, mid), 'Upper') >= cost) necessaryHi = mid; else necessaryLo = mid + 1; }
    necessaryFloorBps = Math.max(necessaryFloorBps, necessaryLo);
    out.push({ activityCount: row.activityCount, premiumCount: row.premiumCount || 0,
      baselineBudget: row.baselineBudget, fundingShareBps: row.fundingShareBps ?? 2000, cost, ready, incomePolicy,
      minimumFactorBps: lo, necessaryFactorBps: necessaryLo });
  }
  return { complete: reasons.length === 0, floorBps, necessaryFloorBps,
    ...scope,
    mandatoryPersonalEmissionLower: sum(out.map(row => budgetProof(row, row.necessaryFactorBps).mandatoryPersonalEmissionLower)),
    minimumFullReservationLower: sum(out.map(row => budgetProof(row, row.necessaryFactorBps).fullReservationLower)),
    uniformMinimumFullReservationLower: sum(out.map(row => budgetProof(row, necessaryFloorBps).fullReservationLower)),
    sufficientFullReservation: sum(out.map(row => budgetProof(row, floorBps).maxNewPermissionReservation)),
    baselineFullReservationUpper: sum(out.map(row => budgetProof(row).maxNewPermissionReservation)),
    reasons: [...new Set(reasons)], routes: out };
}

function evaluate({ state: raw, ledger, observation: observed, custody, viability,
  commitments = {}, coverage, config: cfg = normalizeConfig(), now = Date.now() }) {
  const state = normalizeState(raw, now), human = humanCustody(custody);
  const controlledIssued = safe(ledger?.sources?.['reward-market']?.totals?.issued ?? 0, 'controlled issue');
  const latest = { at: now, ...human, controlledIssued };
  const obsConfig = observation.normalizeConfig({ ...cfg, windowHours: cfg.windowHours, historyHours: cfg.historyHours });
  const view = observation.publicState(observed, ledger, obsConfig, now);
  const proof = viabilityProof(viability?.routes);
  const reasons = [];
  if (!['money-growth', 'money-contraction', 'balanced-observed'].includes(view.status)) reasons.push(view.status);
  const validCoverage = coverage?.complete === true && coverage.sourceSetHash === sourceSetHash(ledger)
    && Number.isSafeInteger(coverage.from) && coverage.from <= view.from
    && Number.isSafeInteger(coverage.through) && coverage.through >= now
    && (coverage.scope === 'global' && ledger?.lastAudit?.coverageComplete === true
      || cfg.mode === 'simulation' && coverage.scope === 'exercised-cohorts');
  if (!validCoverage) reasons.push('coverage-incomplete');
  const auditedHuman = humanCustody({ byCustody: ledger?.lastAudit?.byCustody });
  const validCustody = !custody?.unresolved?.length && ledger?.lastAudit?.actualTotal === custody?.total
    && human.owned === auditedHuman.owned && human.liquid === auditedHuman.liquid;
  if (!validCustody) reasons.push('custody-unconfirmed');
  const history = custodyHistory(state, { valid: validCoverage && validCustody && ledger?.lastAudit?.reconciled === true
    && ['warming-up', 'money-growth', 'money-contraction', 'balanced-observed'].includes(view.status),
    latest, coverage, ledger, evaluator: 'evaluate', config: cfg, now });
  const samples = history.samples, next = { ...state, samples, custodyContinuity: history.custodyContinuity };
  reasons.push(...history.reasons);
  if (!Number.isSafeInteger(viability?.at) || viability.at > now || now - viability.at > cfg.maxAuditAgeMinutes * 60000)
    reasons.push('viability-stale');
  reasons.push(...proof.reasons);
  const previous = samples.find(row => row.at >= view.from) || latest;
  const elapsed = now - previous.at;
  if (elapsed < cfg.minObservationMinutes * 60000) reasons.push('custody-warming-up');
  if (controlledIssued < previous.controlledIssued) reasons.push('controlled-counter-reset');
  const flow = Math.max(0, controlledIssued - previous.controlledIssued);
  const humanGrowth = human.owned - previous.owned;
  const allowedGrowth = mulDiv(previous.owned, cfg.targetGrowthBps, BPS);
  // NPC/frozen-only increases and transfers without net issuance never cut a
  // player's reward. Locked player escrow stays human-owned across transfers.
  const excess = Math.min(Math.max(0, view.net), Math.max(0, humanGrowth - allowedGrowth));
  const observedAllowance = Math.max(0, flow - excess);
  const period = cfg.windowHours * HOUR;
  const normalizeWindow = amount => elapsed > 0 ? mulDiv(amount, period, elapsed) : 0;
  const oldPromises = sum([safe(commitments.pendingPersonal ?? 0, 'old pending promises'),
    safe(commitments.futureProcurement ?? 0, 'old procurement promises')]);
  const targetAllowance = Math.max(0, normalizeWindow(observedAllowance) - oldPromises);
  // This is a cash-only policy, not a proof that PvE must fund itself solely
  // through personal cash. Already sold loot and opening liquidity may finance
  // supplies too; this adapter cannot credit them without source attribution.
  // Separately expose the chosen policy of reserving all potential20% funding.
  const mandatoryPersonalEmissionLower = normalizeWindow(proof.mandatoryPersonalEmissionLower);
  const minimumFullReservationLower = normalizeWindow(proof.minimumFullReservationLower || 0);
  const uniformMinimumFullReservationLower = normalizeWindow(proof.uniformMinimumFullReservationLower || 0);
  const sufficientFullReservation = normalizeWindow(proof.sufficientFullReservation || 0);
  const baselineFullReservationUpper = normalizeWindow(proof.baselineFullReservationUpper);
  const financialProofReady = reasons.every(reason => ['supply-unavailable', 'supply-maker-unprofitable',
    'author-budget-below-cash-only-policy'].includes(reason));
  const canCompare = financialProofReady && elapsed > 0 && flow > 0 && excess > 0;
  const emissionPolicyInfeasible = canCompare && targetAllowance < mandatoryPersonalEmissionLower;
  const reservationPolicyInfeasible = canCompare && targetAllowance < minimumFullReservationLower;
  if (emissionPolicyInfeasible) reasons.push('infeasible-cash-only-personal-emission-floor');
  else if (reservationPolicyInfeasible) reasons.push('infeasible-full-reservation-policy');
  else if (financialProofReady && excess > 0 && targetAllowance < uniformMinimumFullReservationLower)
    reasons.push('uniform-policy-insufficient');
  else if (financialProofReady && excess > 0 && targetAllowance < sufficientFullReservation)
    reasons.push('viability-rounding-unconfirmed');
  if (!flow && proof.baselineFullReservationUpper > 0) reasons.push('no-controllable-flow');
  const elapsedPolicyMinutes = Math.max(0, now - state.evaluatedAt) / 60000;
  if (proof.floorBps > state.factorBps + Math.floor(cfg.maxChangeBpsPerHour * elapsedPolicyMinutes / 60))
    reasons.push('viability-floor-jump');
  const canRecommend = reasons.length === 0;
  const desired = excess > 0 && flow > 0 ? Math.floor(state.factorBps * Math.max(0, flow - excess) / flow) : BPS;
  let factor = state.factorBps, smoothed = state.smoothedTargetBps;
  if (canRecommend && now - state.evaluatedAt >= 60000) {
    const minutes = Math.max(0, now - state.evaluatedAt) / 60000;
    const alpha = 1 - Math.exp(-Math.LN2 * minutes / cfg.emaHalfLifeMinutes);
    smoothed += (Math.max(proof.floorBps, desired) - smoothed) * alpha;
    const step = Math.floor(cfg.maxChangeBpsPerHour * minutes / 60);
    factor = Math.max(proof.floorBps, Math.min(BPS,
      Math.max(state.factorBps - step, Math.min(state.factorBps + step, Math.round(smoothed)))));
  }
  const transitionAllowance = normalizeWindow(sum((proof.routes || [])
    .map(row => budgetProof(row, factor).maxNewPermissionReservation)));
  const automaticChanges = canRecommend && cfg.mode === 'simulation';
  // A failed proof freezes policy, but may retain fresh aggregate samples.
  if (automaticChanges) {
    next.factorBps = factor; next.smoothedTargetBps = smoothed;
    if (now - state.evaluatedAt >= 60000) next.evaluatedAt = now;
    const id = Math.floor(now / period);
    next.window = state.window?.id === id ? copy(state.window) : { id, allowance: transitionAllowance, reserved: 0 };
    if (next.factorBps !== state.factorBps || next.evaluatedAt !== state.evaluatedAt || state.window?.id !== id) {
      next.revision = safe(state.revision + 1, 'next revision');
      next.policyRevision = safe(state.policyRevision + 1, 'next policy revision');
    }
  }
  const status = emissionPolicyInfeasible ? 'infeasible-cash-only-personal-emission-floor'
    : reservationPolicyInfeasible ? 'infeasible-full-reservation-policy'
      : reasons[0] || (cfg.mode === 'dry-run' ? 'dry-run-ready' : 'ready');
  const validUntil = Number([BigInt(Number.MAX_SAFE_INTEGER), BigInt(now) + BigInt(cfg.maxAuditAgeMinutes * 60000),
    (BigInt(Math.floor(now / period)) + 1n) * BigInt(period)].reduce((min, value) => value < min ? value : min));
  return { state: next, status, at: now, validUntil, policyRevision: next.policyRevision,
    frozen: !automaticChanges, automaticChanges,
    appliedFactorBps: automaticChanges ? factor : state.factorBps, recommendedFactorBps: factor,
    targetFactorBps: desired, viabilityFloorBps: proof.floorBps,
    human: { ...human, growth: humanGrowth, allowedGrowth },
    money: { observedControllableIssue: flow, realBurned: view.burned, excess,
      observedMilliseconds: elapsed, prospectiveWindowHours: cfg.windowHours,
      realBurnedNormalizedToWindow: normalizeWindow(view.burned),
      targetAllowance, transitionAllowance, mandatoryPersonalEmissionLower,
      minimumFullReservationLower, uniformMinimumFullReservationLower,
      sufficientFullReservation, baselineFullReservationUpper,
      oldPromises, pendingAndProcurementArePermissions: true },
    viabilityPolicy: { basis: proof.basis, incomePolicies: [...new Set(proof.routes.map(row => row.incomePolicy))],
      includesRealizedLootSales: false, includesOpeningLiquidity: false,
      reservesAllPotentialProcurement: true, provesUniversalEconomicInfeasibility: false },
    proofScope: validCoverage ? coverage.scope : 'unconfirmed', reasons: [...new Set(reasons)],
    priceInflationMeasured: false };
}

// Stage with the domain receipt, never after it. The domain's durable activity
// receipt is the replay authority; revision rejects repeating this reservation.
function planNewBudget(state, decision, batch) {
  const proof = budgetProof(batch, decision.appliedFactorBps);
  if (!decision.automaticChanges || !state.window) return { ok: false, status: decision.status, proof };
  if (!Number.isSafeInteger(batch.at) || batch.at < decision.at || batch.at >= decision.validUntil)
    return { ok: false, status: 'budget-proof-expired', proof };
  if (state.policyRevision !== decision.policyRevision) return { ok: false, status: 'budget-policy-changed', proof };
  if (batch.expectedRevision !== state.revision) return { ok: false, status: 'budget-revision-changed', proof };
  if (proof.personalCashLower < safe(batch.requiredPersonalCash ?? 0, 'new activity floor'))
    return { ok: false, status: 'cash-only-personal-floor-not-covered', proof };
  const reserved = sum([state.window.reserved, proof.maxNewPermissionReservation]);
  if (reserved > state.window.allowance) return { ok: false, status: 'prospective-window-exhausted', proof };
  return { ok: true, status: 'reserved-prospective-permission', proof,
    state: { ...state, revision: safe(state.revision + 1, 'next revision'), window: { ...state.window, reserved } } };
}

// Live pressure is independent of route readiness. A missing/expensive route
// must not disable discounts for every other route. The target is soft; actual
// proven viability and the authored ceiling are hard admission constraints.
function recommendLive({ controlState, ledger, observation: observed, custody, coverageAssessment,
  commitments = {}, config: cfg = normalizeConfig(), now = Date.now() }) {
  const state = normalizeState(controlState, now), human = humanCustody(custody);
  const view = observation.publicState(observed, ledger, observation.normalizeConfig(cfg), now);
  const coverage = coverageAssessment, reasons = [];
  const simulation = cfg.mode === 'simulation' && coverage?.scope === 'exercised-cohorts';
  const covered = coverage?.complete === true && /^[a-f0-9]{64}$/.test(coverage.manifestHash || '')
    && coverage.sourceSetHash === sourceSetHash(ledger) && Number.isSafeInteger(coverage.from) && coverage.from >= 0
    && Number.isSafeInteger(coverage.through) && coverage.from <= view.from && coverage.through >= now
    && Array.isArray(coverage.unresolved) && !coverage.unresolved.length
    && (simulation || ledger?.lastAudit?.coverageComplete === true);
  if (!covered) reasons.push('coverage-incomplete');
  if (!['money-growth', 'money-contraction', 'balanced-observed'].includes(view.status)) reasons.push(view.status);
  const audit = ledger?.lastAudit, auditedHuman = humanCustody({ byCustody: audit?.byCustody });
  const validCustody = !custody?.unresolved?.length && audit?.actualTotal === custody?.total
    && human.owned === auditedHuman.owned && human.liquid === auditedHuman.liquid;
  if (!validCustody) reasons.push('custody-unconfirmed');
  const controlledIssued = safe(ledger?.sources?.['reward-market']?.totals?.issued || 0, 'live source');
  const history = custodyHistory(state, { valid: covered && validCustody && audit?.reconciled === true
    && ['warming-up', 'money-growth', 'money-contraction', 'balanced-observed'].includes(view.status),
    latest: { at: now, ...human, controlledIssued }, coverage, ledger, evaluator: 'recommendLive', config: cfg, now });
  const samples = history.samples;
  reasons.push(...history.reasons);
  const first = samples.find(row => row.at >= view.from), elapsed = first ? now - first.at : 0;
  if (elapsed < cfg.minObservationMinutes * 60000) reasons.push('custody-warming-up');
  if (first && controlledIssued < first.controlledIssued) reasons.push('controlled-counter-reset');
  const flow = first ? Math.max(0, controlledIssued - first.controlledIssued) : 0;
  const humanGrowth = first ? human.owned - first.owned : 0;
  const allowedGrowth = first ? mulDiv(first.owned, cfg.targetGrowthBps, BPS) : 0;
  const excess = Math.min(Math.max(0, view.net), Math.max(0, humanGrowth - allowedGrowth));
  const desired = flow > 0 && excess > 0 ? Math.floor(state.factorBps * Math.max(0, flow - excess) / flow) : BPS;
  const elapsedMinutes = (now - state.evaluatedAt) / 60000;
  let factor = state.factorBps, smoothed = state.smoothedTargetBps;
  const ready = reasons.length === 0;
  const due = elapsedMinutes >= cfg.decisionMinutes;
  if (ready && due) {
    const alpha = 1 - Math.exp(-Math.LN2 * elapsedMinutes / cfg.emaHalfLifeMinutes);
    smoothed += (desired - smoothed) * alpha;
    const step = Math.floor(cfg.maxChangeBpsPerHour * elapsedMinutes / 60);
    factor = Math.max(0, Math.min(BPS, Math.max(state.factorBps - step,
      Math.min(state.factorBps + step, Math.round(smoothed)))));
  }
  const canApply = ready && ['active', 'simulation'].includes(cfg.mode);
  const period = cfg.windowHours * HOUR, windowId = Math.floor(now / period);
  const oldPromises = sum([safe(commitments.pendingPersonal || 0, 'old personal commitments'),
    safe(commitments.futureProcurement || 0, 'old procurement commitments')]);
  const targetAllowance = Math.max(0, (elapsed ? mulDiv(Math.max(0, flow - excess), period, elapsed) : 0) - oldPromises);
  const next = { ...state, samples, custodyContinuity: history.custodyContinuity, liveVersion: 1 };
  if (canApply && due) {
    next.factorBps = factor; next.smoothedTargetBps = smoothed; next.evaluatedAt = now;
    next.revision = addRevision(state.revision); next.policyRevision = addRevision(state.policyRevision);
  }
  const window = state.liveVersion === 1 && state.window?.id === windowId ? { ...state.window }
    : { id: windowId, allowance: 0, reserved: 0, authoredAdmissionUpper: 0,
      mandatoryPersonalReserved: 0, fundingPermissionReserved: 0, targetShortfall: 0 };
  window.targetAllowance = targetAllowance;
  next.window = window;
  const validUntil = Math.min(Number.MAX_SAFE_INTEGER, now + cfg.maxAuditAgeMinutes * 60000, (windowId + 1) * period);
  return { controlState: next, decision: { version: 1, at: now, validUntil,
    policyRevision: next.policyRevision, ready, canApply, factorBps: canApply ? next.factorBps : BPS,
    mode: cfg.mode, status: reasons[0] || (canApply ? 'active-ready' : 'dry-run-ready'),
    reasons: [...new Set(reasons)], sourceSetHash: sourceSetHash(ledger), manifestHash: coverage?.manifestHash || '',
    money: { controlledIssued: flow, realBurned: view.burned, excess, humanGrowth,
      targetAllowance, oldPromises, targetIsSoft: true }, priceInflationMeasured: false } };
}
function addRevision(value) { return safe(value + 1, 'revision'); }

// A completed activity can use the actual cash basis of its own consumed lots.
// This says nothing about future production, replacement supply or profit.
// The independent expected epoch/head comes from the same staged owner record
// that the server consumes; an episode alone is not an admission authority.
function activityCostEvidence(proof) {
  const fields = ['usedQty', 'knownQty', 'unknownQty', 'cashBasisMicros'];
  const valid = value => Number.isSafeInteger(value) && value >= 0;
  const resourceTotals = new Map(), owners = new Map();
  let acceptedEpisodes = 0, rejectedEpisodes = 0;
  for (const row of proof?.current || []) {
    if (owners.has(row.ownerKey)) throw new Error('Duplicate reward activity cost owner');
    const measured = Object.entries(row.resources || {});
    const unknown = Object.fromEntries(measured.map(([id, qty]) => [id,
      { usedQty: safe(qty, 'consumed resource'), knownQty: 0, unknownQty: qty, cashBasisMicros: 0 }]));
    let resources = unknown, accepted = false;
    const episode = row.selfProvision, expected = row.selfProvisionExpected;
    if (episode) {
      try {
        if (episode.version !== 1 || episode.ownerKey !== row.ownerKey || episode.eventId !== proof.eventId
          || !expected || !['fromEpoch', 'throughEpoch', 'eventHead'].every(key => valid(expected[key])
            && episode[key] === expected[key]) || expected.eventHead === 0 || expected.fromEpoch > expected.throughEpoch
          || typeof episode.complete !== 'boolean' || !episode.resources || Array.isArray(episode.resources)
          || Object.keys(episode.resources).length !== measured.length || measured.length > 64)
          throw new Error('Unbound self-provision episode');
        const totals = Object.fromEntries(fields.map(key => [key, 0]));
        for (const [id, qty] of measured) {
          const part = Object.hasOwn(episode.resources, id) ? episode.resources[id] : null;
          if (!part || !fields.every(key => valid(part[key])) || part.usedQty !== qty
            || sum([part.knownQty, part.unknownQty]) !== qty || !part.knownQty && part.cashBasisMicros)
            throw new Error('Self-provision use differs from accepted activity');
          for (const key of fields) totals[key] = sum([totals[key], part[key]]);
        }
        if (!fields.every(key => valid(episode[key]) && episode[key] === totals[key])
          || totals.usedQty > 0 && expected.throughEpoch <= expected.fromEpoch
          || episode.complete && totals.unknownQty > 0)
          throw new Error('Self-provision totals differ from accepted activity');
        resources = Object.fromEntries(measured.map(([id]) => [id,
          Object.fromEntries(fields.map(key => [key, episode.resources[id][key]]))]));
        accepted = true; acceptedEpisodes++;
      } catch { rejectedEpisodes++; }
    }
    const total = key => sum(Object.values(resources).map(part => part[key]));
    owners.set(row.ownerKey, { resources, accepted, usedQty: total('usedQty'), knownQty: total('knownQty'),
      unknownQty: total('unknownQty'), cashBasisMicros: total('cashBasisMicros') });
    for (const [id, part] of Object.entries(resources)) {
      const previous = resourceTotals.get(id) || Object.fromEntries(fields.map(key => [key, 0]));
      resourceTotals.set(id, Object.fromEntries(fields.map(key => [key, sum([previous[key], part[key]])])));
    }
  }
  for (const [id, micros] of Object.entries(proof?.minimumQtyMicros || {})) {
    safe(micros, 'resource micros');
    if (!resourceTotals.has(id)) resourceTotals.set(id, Object.fromEntries(fields.map(key => [key, 0])));
  }
  const externalDemand = [];
  let statisticalUnknownQtyMicros = 0;
  for (const [id, row] of resourceTotals) {
    row.minimumQtyMicros = safe(proof?.minimumQtyMicros?.[id] || 0, 'resource micros');
    const usedMicros = BigInt(row.usedQty) * 1000000n, knownMicros = BigInt(row.knownQty) * 1000000n;
    row.externalQtyMicros = checked((usedMicros > BigInt(row.minimumQtyMicros) ? usedMicros : BigInt(row.minimumQtyMicros)) - knownMicros);
    const statistical = BigInt(row.minimumQtyMicros) - knownMicros;
    row.statisticalUnknownQtyMicros = statistical > 0n ? checked(statistical) : 0;
    statisticalUnknownQtyMicros = sum([statisticalUnknownQtyMicros, row.statisticalUnknownQtyMicros]);
    if (row.externalQtyMicros) externalDemand.push({ id, qty: ceilDiv(row.externalQtyMicros, 1000000) });
  }
  const total = key => sum([...owners.values()].map(row => row[key]));
  return { owners, resources: resourceTotals, externalDemand,
    summary: { version: 1, scope: 'completed-activity-cash-cost', futureSupplyProven: false,
      usedQty: total('usedQty'), knownQty: total('knownQty'), unknownQty: total('unknownQty'),
      cashBasisMicros: total('cashBasisMicros'), statisticalUnknownQtyMicros,
      externalQuoteQty: sum(externalDemand.map(row => row.qty)), acceptedEpisodes, rejectedEpisodes } };
}
function planActivity({ controlState, telemetryState, decision, event, previewMoney,
  viabilitySnapshot = {}, config: cfg = normalizeConfig() }) {
  const state = controlState, at = safe(event.now, 'activity time'), authoredBudget = safe(event.authoredBudget, 'authored budget');
  const original = previewMoney(authoredBudget);
  const context = event.economyContext || {}, proof = viabilitySnapshot.proof;
  let cashCostBasis;
  const fallback = reason => ({ moneyBudget: authoredBudget, controlState: state, telemetryState,
    meta: { version: 1, status: 'authored-fallback', reason, authoredBudget, moneyBudget: authoredBudget,
      actualPersonal: original.actualPersonal, fundingPermission: original.funding,
      noNewControlReservation: true, ...(cashCostBasis ? { cashCostBasis } : {}) } });
  if (!state || state.liveVersion !== 1 || !decision?.canApply) return fallback(decision?.status || 'policy-unavailable');
  if (at < decision.at || at >= decision.validUntil) return fallback('policy-stale');
  if (state.policyRevision !== decision.policyRevision) return fallback('policy-revision-changed');
  if (state.window?.id !== Math.floor(at / (cfg.windowHours * HOUR))) return fallback('policy-window-changed');
  if (!proof || proof.version !== 1 || proof.eventId !== event.eventId || proof.at !== at
    || proof.routeKey !== context.routeKey || proof.profileKey !== context.profileKey) return fallback('route-proof-missing');
  if (!proof.complete) return fallback(proof.reasons?.[0] || 'route-proof-incomplete');
  if (proof.profileHash !== viabilitySnapshot.profileHash) return fallback('profile-version-mismatch');
  const participants = event.participants || [], weights = participants.reduce((n, row) => n + Number(row.contribution || 0), 0);
  if (!participants.length || !(weights > 0) || !Number.isFinite(weights)) return fallback('participants-unconfirmed');
  if (participants.some(p => !p.id || !Number.isFinite(p.contribution) || p.contribution <= 0)
    || new Set(participants.map(p => p.id)).size !== participants.length
    || new Set(participants.map(p => p.ownerKey || p.id)).size !== participants.length)
    return fallback('participants-unconfirmed');
  const supply = new Map((viabilitySnapshot.supplies || []).map(row => [row.id, row]));
  const perOwner = new Map();
  for (const row of proof.current || []) {
    if (perOwner.has(row.ownerKey)) return fallback('duplicate-cost-owner');
    perOwner.set(row.ownerKey, row);
  }
  if (perOwner.size !== participants.length) return fallback('cost-owners-differ');
  const evidence = activityCostEvidence(proof);
  cashCostBasis = evidence.summary;
  let canonicalCost = 0;
  for (const [id, resource] of evidence.resources) {
    // Known actual use covers only its physical quantity. A statistical floor
    // above it must still fund the additional externally priced quantity.
    if (resource.minimumQtyMicros)
      canonicalCost = sum([canonicalCost, ceilDiv(resource.cashBasisMicros, 1000000)]);
    const micros = resource.externalQtyMicros;
    if (!micros) continue;
    const q = supply.get(id);
    if (!q || !Number.isSafeInteger(q.sourceRevision) || !q.sourceId
      || !Number.isSafeInteger(q.quoteAt) || q.quoteAt > at || at - q.quoteAt > cfg.maxQuoteAgeMinutes * 60000
      || !Number.isSafeInteger(q.quoteExpiresAt) || q.quoteExpiresAt <= at) return fallback('supply-quote-unconfirmed');
    for (const field of ['ownedQty', 'offerQty', 'unitAsk', 'makerUnitCostMicros', 'makerNetPriceMicros']) safe(q[field], field);
    if (!q.unitAsk || q.makerNetPriceMicros < q.makerUnitCostMicros) return fallback('supply-maker-unprofitable');
    if (sum([q.ownedQty, q.offerQty]) < ceilDiv(micros, 1000000)) return fallback('supply-unavailable');
    const minimum = resource.statisticalUnknownQtyMicros;
    canonicalCost = sum([canonicalCost, ceilDiv(checked(BigInt(minimum) * BigInt(q.unitAsk)), 1000000)]);
  }
  const required = new Map(); let verifiedIncomeCredit = 0;
  for (const p of participants) {
    const ownerKey = p.ownerKey || p.id, measured = perOwner.get(ownerKey);
    if (!measured) return fallback('cost-owner-missing');
    const own = evidence.owners.get(ownerKey);
    let cost = sum([safe(measured.cashServiceCost, 'cash service cost'),
      ceilDiv(safe(measured.wearLiabilityMicros, 'wear liability'), 1000000), ceilDiv(own.cashBasisMicros, 1000000)]);
    for (const [id, resource] of Object.entries(own.resources)) {
      const qty = resource.unknownQty; if (!qty) continue;
      const q = supply.get(id); if (!q) return fallback('supply-quote-unconfirmed');
      cost = sum([cost, checked(BigInt(qty) * BigInt(q.unitAsk))]);
    }
    cost = Math.max(cost, Math.ceil(canonicalCost * Number(p.contribution) / weights));
    // A module-minted scope binds this owner's actual capture and cash head.
    // Unknown flows remain unknown; an untrusted global flag grants no credit.
    const verified = incomeAttribution.verifiedCredit(viabilitySnapshot.scopedIncomeCredits,
      proof, ownerKey, own.resources, measured.cashServiceCost, at);
    const credit = verified.verified ? Math.min(cost, verified.amount) : 0;
    verifiedIncomeCredit = sum([verifiedIncomeCredit, credit]);
    required.set(p.id, cost - credit);
  }
  const satisfies = preview => preview.awards.every(row => row.marks >= (required.get(row.id) ?? Number.MAX_SAFE_INTEGER))
    && preview.awards.length === participants.length && (!original.actualPersonal || preview.actualPersonal > 0);
  if (!satisfies(original)) return fallback('author-budget-below-confirmed-cost');
  // Weighted integer allocation need not be monotone for each participant.
  // This search finds a verified sufficient bound, not a claimed exact minimum.
  // Every final candidate is checked again with the actual production preview.
  let lo = 0, hi = authoredBudget;
  while (lo < hi) { const mid = Math.floor((lo + hi) / 2); if (satisfies(previewMoney(mid))) hi = mid; else lo = mid + 1; }
  const floorBudget = hi;
  const requested = mulDiv(authoredBudget, decision.factorBps, BPS);
  const monotone = safe(viabilitySnapshot.monotoneMinimumBudget || 0, 'monotone family floor');
  const moneyBudget = Math.max(requested, floorBudget, monotone);
  if (moneyBudget > authoredBudget) return fallback('monotone-family-floor-exceeds-author');
  const preview = previewMoney(moneyBudget);
  if (!satisfies(preview)) return fallback('allocation-rounding-unconfirmed');
  const reservation = sum([safe(preview.actualPersonal, 'actual personal preview'), safe(preview.funding, 'funding permission')]);
  const authorReservation = sum([safe(original.actualPersonal, 'authored personal preview'), safe(original.funding, 'authored funding preview')]);
  if (reservation > authorReservation) return fallback('premium-allocation-ceiling');
  const window = { ...state.window };
  window.reserved = sum([window.reserved, reservation]);
  window.allowance = Math.max(window.allowance, window.reserved);
  window.authoredAdmissionUpper = sum([window.authoredAdmissionUpper, authorReservation]);
  window.mandatoryPersonalReserved = sum([window.mandatoryPersonalReserved, preview.actualPersonal]);
  window.fundingPermissionReserved = sum([window.fundingPermissionReserved, preview.funding]);
  window.targetShortfall = Math.max(0, window.reserved - window.targetAllowance);
  if (window.reserved > window.authoredAdmissionUpper) throw new Error('Live budget reservations exceed actual authored admissions');
  const limited = moneyBudget > requested || window.targetShortfall > 0;
  const next = { ...state, revision: addRevision(state.revision), window };
  return { moneyBudget, controlState: next, telemetryState,
    meta: { version: 1, status: limited ? 'active-viability-limited' : 'active', authoredBudget, moneyBudget,
      factorBps: decision.factorBps, routeFloorBudget: floorBudget, monotoneMinimumBudget: monotone,
      actualPersonal: preview.actualPersonal, fundingPermission: preview.funding, reservation,
      targetShortfall: window.targetShortfall, targetIsSoft: true, balancedClaimed: false,
      profileHash: proof.profileHash, routeKey: proof.routeKey, profileKey: proof.profileKey,
      sourceSetHash: decision.sourceSetHash, manifestHash: decision.manifestHash,
      cashCostBasis,
      incomeAttributionUsed: verifiedIncomeCredit > 0, verifiedIncomeCredit,
      costHeadsHash: crypto.createHash('sha256').update(JSON.stringify(proof.current.map(row =>
        [row.ownerKey, row.fromHead, row.throughHead]))).digest('hex') } };
}

module.exports = { normalizeConfig, normalizeState, sourceSetHash, humanCustody,
  budgetProof, viabilityProof, evaluate, planNewBudget, recommendLive, activityCostEvidence, planActivity };
