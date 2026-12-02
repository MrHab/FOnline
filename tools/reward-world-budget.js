'use strict';

// Opt-in native policy adapter for scoped individual-world experiments.
// A caller stages domain mutations and these sidecars in the SAME world draft.
// These records are evidence/permissions, never another wallet or item owner.
const fs = require('node:fs');
const path = require('node:path');
const crypto = require('node:crypto');
const sourceGuard = require('./reward-world-source-guard');
const reward = require('../src/server/reward-market');
const control = require('../src/server/reward-budget-control');
const telemetry = require('../src/server/reward-budget-telemetry');
const production = require('../src/server/reward-budget-production');
const view = require('../src/server/reward-budget-server-view');
const income = require('../src/server/reward-income-attribution');
const basis = require('../src/server/self-provision-basis');
const money = require('../src/server/monetary-ledger');
const observation = require('../src/server/economy-observation');
const { collectMonetaryCustody } = require('../src/server/monetary-custody');
const { createRuntime } = require('./reward-world-runtime');

const ROOT = path.resolve(__dirname, '..'), VERSION = 1, MICRO = 1000000;
const REQUIRED_OPERATIONS = Object.freeze(['gather', 'craft', 'purchase', 'use', 'sale', 'service', 'transfer', 'grant', 'other-cash']);
const bindings = new WeakMap(), operations = new WeakMap(), acceptedAudits = new WeakMap(), runtimeCache = new WeakMap();
const clone = value => structuredClone(value);
const hash = value => crypto.createHash('sha256').update(JSON.stringify(value)).digest('hex');
const own = (value, key) => Object.prototype.hasOwnProperty.call(value || {}, key);
const ownValue = (value, key, fallback) => own(value, key) ? value[key] : fallback;
const define = (value, key, row) => Object.defineProperty(value, key,
  { value: row, writable: true, configurable: true, enumerable: true });
const sum = values => values.reduce((n, value) => whole(n + whole(value)), 0);
function whole(value) {
  if (!Number.isSafeInteger(value) || value < 0) throw new TypeError('Invalid world budget evidence integer');
  return value;
}
function id(value) {
  if (typeof value !== 'string' || !value || value.length > 160 || /[\u0000-\u001f\u007f]/u.test(value))
    throw new TypeError('Invalid world budget evidence identity');
  return value;
}
const accountOf = actor => id(actor.accountId || actor.id);
const rowKey = row => JSON.stringify([row.slot || 'bag', row.id]);
function actorOf(world, actor) {
  const key = typeof actor === 'string' ? actor : actor?.id, current = world.agents.get(key);
  if (!current || current.id !== key || typeof actor === 'object' && current !== actor)
    throw new Error('World budget actor is not the canonical owner');
  return current;
}
function rowsOf(actor) {
  return [...actor.inventory].filter(([sku, qty]) => sku !== 'silver' && whole(qty))
    .map(([sku, qty]) => ({ id: id(sku), slot: 'bag', qty })).sort((a, b) => rowKey(a).localeCompare(rowKey(b)));
}
function conditionsOf(actor) {
  const rows = [];
  for (const [sku, lots] of actor.conditions || []) for (const [index, lot] of lots.entries()) {
    const key = lot.record?.itemRuntimeId || lot.record?.id || `${sku}:${index}`;
    rows.push({ itemId: sku, wearKey: key, condition: lot.c, qty: lot.qty,
      loaded: lot.record?.loaded ?? lot.record?.loadedAmmo ?? 0 });
  }
  return rows;
}
function supplyActor(world, actor, runtime) {
  const inventory = [], unresolvedItems = [];
  for (const row of rowsOf(actor)) {
    const item = world.items.get(row.id), lots = actor.conditions?.get(row.id) || [];
    if (item?.conditionMode === 'none' && !lots.length) { inventory.push({ ...row, condition: 100 }); continue; }
    let actual = 0;
    for (const lot of lots) {
      if (!Number.isSafeInteger(lot.qty) || lot.qty <= 0 || !Number.isFinite(lot.c) || lot.c < 0 || lot.c > 100
        || lot.record && (lot.qty !== 1 || lot.record.condition !== undefined && lot.record.condition !== lot.c)) {
        unresolvedItems.push({ id: row.id, reason: 'owned-condition-unconfirmed' }); continue;
      }
      actual = whole(actual + lot.qty);
      inventory.push({ ...row, qty: lot.qty, condition: lot.c, ...(lot.record ? { records: [clone(lot.record)] } : {}) });
      if (lot.record) {
        const loaded = lot.record.loaded ?? lot.record.loadedAmmo ?? 0;
        if (!Number.isSafeInteger(loaded) || loaded < 0 || loaded > 0) {
          const ammo = runtime.weapon(row.id)?.ammoType || lot.record.ammoType;
          unresolvedItems.push({ id: ammo || row.id, reason: 'loaded-ammo-unmodeled' });
        }
      }
    }
    if (actual !== row.qty) unresolvedItems.push({ id: row.id, reason: 'owned-condition-quantity-unconfirmed' });
  }
  // The model preserves loaded runtime metadata through custody/trade, but it
  // does not move physical ammunition into magazines. Never add those display
  // quantities to owned supply; an observed nonzero magazine blocks its SKU.
  return { actor: { ...actor, characterId: actor.id, inventory, rewardBudgetLoaded: [] }, unresolvedItems };
}
function ownerState(raw, key) {
  const shard = crypto.createHash('sha256').update(key).digest('hex').slice(0, 2);
  return { shard, state: ownValue(raw?.selfProvisionShards?.[shard], key, undefined) };
}
function putOwner(raw, key, next) {
  const { shard, state } = ownerState(raw, key);
  return { ...raw, selfProvisionOwnerCount: whole((raw.selfProvisionOwnerCount || 0) + (state ? 0 : 1)),
    selfProvisionShards: { ...raw.selfProvisionShards, [shard]: { ...raw.selfProvisionShards?.[shard], [key]: next } } };
}
function publish(world, next) {
  const staged = reward.stageTransaction(world.book, []);
  staged.budgetTelemetry = next;
  world.book = reward.commitTransaction(staged, world.book);
}
function configs(world) {
  return { control: control.normalizeConfig({ ...world.config.budgetControl, mode: 'simulation' }),
    telemetry: telemetry.normalizeConfig(world.config.budgetTelemetry || {}),
    observation: observation.normalizeConfig(world.config.monetaryObservation || {}) };
}
function runtimeFor(world) {
  if (!runtimeCache.has(world.catalogs)) runtimeCache.set(world.catalogs,
    createRuntime(world.catalogs, world.economy, JSON.parse(fs.readFileSync(path.join(ROOT, 'data/kromka/economy.json'), 'utf8'))));
  return runtimeCache.get(world.catalogs);
}
function sourceFiles(world) {
  const files = ['tools/reward-world-budget.js', 'tools/reward-world-source-guard.js', 'tools/reward-world-runtime.js', 'server.js',
    ...['reward-market', 'reward-budget-control', 'reward-budget-telemetry', 'reward-budget-production',
      'reward-budget-server-view', 'reward-income-attribution', 'self-provision-basis',
      'monetary-ledger', 'monetary-custody', 'economy-observation'].map(name => `src/server/${name}.js`),
    'data/kromka/economy.json', 'data/kromka/items.json', 'data/kromka/tiers.json', 'data/kromka/field-recipes.json',
    'data/kromka/culinary.json', 'data/kromka/quests.json', 'data/quests.json'];
  if (world?.options.plotBudgetMode === 'native') {
    const adapter = require('./reward-world-station-budget-view').createAdapter({ runtime: runtimeFor(world) });
    files.push(...require('./reward-world-plot-budget').sourceFiles(), ...adapter.sourceFiles(world));
  }
  return world?.options.plotBudgetMode === 'native' ? [...new Set(files.map(file => path.isAbsolute(file) ? path.relative(ROOT, file).replaceAll(path.sep, '/') : file))].sort() : files;
}
function fingerprints(world) {
  const files = sourceFiles(world), pinned = sourceGuard.lookup(files);
  if (pinned !== null) return pinned;
  return Object.fromEntries(files.map(file => [file,
    crypto.createHash('sha256').update(fs.readFileSync(path.join(ROOT, file))).digest('hex')]));
}

function heads(world, book = world.book) {
  const metric = raw => Object.fromEntries(['issued', 'burned', 'transferred'].map(key => [key, whole(raw?.[key] ?? 0)]));
  return {
    'reward-market': { issued: sum([book.metrics.issued, book.metrics.procurementIssued]), burned: whole(book.metrics.burned),
      transferred: sum([book.metrics.procurementTransferred, book.metrics.supplyReserved]) },
    'auction:world': metric(world.auction.metrics),
    'world:external': { issued: whole(world.cash.externalIssued), burned: whole(world.cash.externalBurned),
      transferred: whole(world.cash.externalTransferred) },
    'world:activities': metric(world.activities?.monetary)
  };
}
function custody(world, book = world.book) {
  const accounts = {}, duplicateAccounts = new Set();
  for (const actor of world.agents.values()) {
    const key = accountOf(actor);
    if (own(accounts, key)) duplicateAccounts.add(key);
    define(accounts, key, { marks: whole(actor.wallet) });
  }
  const activities = world.activities || {};
  const result = collectMonetaryCustody({ saves: { accounts, blackMarket: book,
    markets: { books: { world: world.auction } }, craftingPlots: activities.plots,
    personalBases: activities.bases, kromkaClans: activities.clanStore,
    activityRewardGroups: activities.groups }, now: whole(world.now) });
  for (const key of duplicateAccounts) result.unresolved.push({ source: 'accountMarks', reason: 'multiple-modeled-wallets-for-account', owner: key });
  const activityTotal = sum(['personalBases', 'clanStorage', 'plotEscrow', 'plotPayouts'].map(key => result.byCustody[key].total));
  if (activityTotal !== whole(activities.monetary?.custody || 0))
    result.unresolved.push({ source: 'world:activities', reason: 'aggregate-custody-differs-from-typed-owners' });
  return result;
}
function coverage(world) {
  const state = world.budget, manifest = state?.manifest, unresolved = [...(manifest?.unresolved || [])];
  for (const name of REQUIRED_OPERATIONS) if (!manifest?.operations?.includes(name)) unresolved.push(`operation-adapter-unconfirmed:${name}`);
  if (!state || state.version !== VERSION || state.scope !== 'exercised-cohorts') unresolved.push('adapter-state-unconfirmed');
  if (state && state.configHash !== hash({ config: world.config, profiles: world.catalogs.config })) unresolved.push('authored-config-changed');
  if (state && state.manifestHash !== hash(manifest)) unresolved.push('scope-manifest-changed');
  const plotPolicy = manifest?.plotBudget;
  if (plotPolicy || world.options.plotBudgetMode === 'native') {
    const required = { budgetMode: 'native', stationAccessMode: 'native-plots', progressionMode: 'native', sourceMode: 'authored' };
    if (world.options.plotBudgetMode !== 'native' || plotPolicy?.version !== 1
      || plotPolicy.scope !== 'exercised-cohorts/native-plots'
      || plotPolicy.hubLocationId !== world.options.budgetMarketHubLocationId
      || Object.entries(required).some(([key,value]) => world.options[key] !== value))
      unresolved.push('native-plot-policy-identity-changed');
  }
  if (world.auction.monetaryDiagnostics?.length || world.auction.monetaryQuarantine?.length) unresolved.push('auction-accounting-unresolved');
  return { version: VERSION, scope: 'exercised-cohorts', complete: !unresolved.length,
    fullServerCoverage: false, unresolved: [...new Set(unresolved)],
    missing: ['unmodeled production monetary families and owners', 'full incoming combat/death',
      'geography/carry and actual station access unless independently bound', 'loaded magazine quantities unless actually modeled',
      'quest/completion frequencies and body damage remain scenario assumptions'],
    manifestHash: state?.manifestHash || '', sourceSetHash: state?.ledger ? control.sourceSetHash(state.ledger) : '' };
}
function invalidateScope(world, reason) {
  id(reason);
  if (world.budget?.version !== VERSION) throw new Error('World budget scope is not initialized');
  const previous = world.budget.manifest;
  if (previous.unresolved.includes(reason)) return world.budget;
  const manifest = { ...previous, unresolved: [...previous.unresolved, reason].sort() };
  world.budget = { ...world.budget, manifest, manifestHash: hash(manifest) };
  return world.budget;
}
function audit(world, { now = world.now, book = world.book } = {}) {
  if (now !== world.now) throw new Error('World budget audit must use the canonical event clock');
  const current = custody(world, book), currentHeads = heads(world, book), cfg = configs(world), scope = coverage(world);
  const synced = money.syncCumulative(world.budget.ledger, currentHeads, now);
  // No production registry certificate is supplied. Reconciliation proves only
  // the explicit modeled source set, even when its gap is exactly zero.
  const ledger = money.audit(synced, current, now);
  const observed = observation.sample(world.budget.observation, ledger, cfg.observation, now);
  world.budget = { ...world.budget, ledger, observation: observed };
  const evidence = { ledger, observation: observed, custody: current,
    coverage: { complete: scope.complete && ledger.lastAudit.reconciled, scope: 'exercised-cohorts',
      manifestHash: scope.manifestHash, sourceSetHash: control.sourceSetHash(ledger), from: ledger.initializedAt, through: now,
      unresolved: [...scope.unresolved, ...current.unresolved.map(row => row.reason || 'custody-unconfirmed')] } };
  acceptedAudits.set(ledger.lastAudit, evidence);
  return { audit: clone(ledger.lastAudit), observation: observation.publicState(observed, ledger, cfg.observation, now), coverage: coverage(world) };
}

function validatePlotBudgetManifest(world, manifest) {
  const mode = world.options.plotBudgetMode;
  if (mode !== undefined && !['legacy', 'native'].includes(mode)) throw new Error('Invalid plot budget mode');
  if (mode === 'native') {
    const adapter = require('./reward-world-plot-budget');
    adapter.validateOptions(world);
    if (!manifest?.plotBudget || hash(manifest.plotBudget) !== hash(adapter.descriptor(world))) throw new Error('Unconfirmed native plot budget policy identity');
  } else if (manifest?.plotBudget) throw new Error('Saved native plot budget mode changed');
}
function initialize(world, { scopeManifest = {}, ...options } = {}) {
  if (world.budget !== undefined) throw new Error('World budget opening already exists; restore it instead');
  const cfg = configs(world), at = whole(world.now);
  const manifest = { version: VERSION, scope: 'exercised-cohorts', operations: [...new Set(scopeManifest.operations || [])].sort(),
    unresolved: [...new Set(scopeManifest.unresolved || [])].sort(), assumptions: clone(scopeManifest.assumptions || []),
    ...(scopeManifest.hooks ? { hooks: clone(scopeManifest.hooks) } : {}),
    ...(scopeManifest.plotBudget ? { plotBudget: clone(scopeManifest.plotBudget) } : {}),
    sources: ['reward-market', 'auction:world', 'world:external', 'world:activities'], sourceHashes: fingerprints(world) };
  validatePlotBudgetManifest(world, manifest);
  world.budget = { version: VERSION, scope: 'exercised-cohorts', initializedAt: at, manifest,
    manifestHash: hash(manifest), configHash: hash({ config: world.config, profiles: world.catalogs.config }),
    cashHeads: {}, diagnostics: {}, lastDecision: null,
    ledger: money.initialize(custody(world), heads(world), at), observation: null };
  let next = telemetry.normalizeState(world.book.budgetTelemetry, cfg.telemetry);
  for (const actor of world.agents.values()) {
    const before = rowsOf(actor), epoch = ownerState(next, actor.id).state?.epoch || 0;
    if (!ownerState(next, actor.id).state) next = putOwner(next, actor.id, basis.transition(null, {
      ownerKey: actor.id, operationId: `opening:${actor.id}`, beforeEpoch: epoch, afterEpoch: epoch + 1,
      before, after: before, action: { kind: 'unknown' } }).state);
    const key = accountOf(actor);
    if (!own(world.budget.cashHeads, key)) define(world.budget.cashHeads, key, 0);
    next = { ...next, incomeAttribution: income.accountBoundary(next.incomeAttribution,
      { cashOwnerKey: key, head: world.budget.cashHeads[key], balance: actor.wallet, at }, cfg.telemetry) };
  }
  publish(world, next); bind(world, options); audit(world); return world.budget;
}

function beginOperation(world, actor, { operationId } = {}) {
  actor = actorOf(world, actor); id(operationId);
  if (!bindings.has(world)) throw new Error('World budget adapter is not bound');
  const token = Object.freeze({ version: VERSION, operationId });
  operations.set(token, { world, actor, operationId, before: rowsOf(actor), wallet: whole(actor.wallet),
    conditions: conditionsOf(actor), epoch: ownerState(world.book.budgetTelemetry, actor.id).state?.epoch || 0,
    cashHead: whole(ownValue(world.budget.cashHeads, accountOf(actor), 0)), used: false });
  return token;
}
function actualUse(before, after) {
  const remaining = new Map(after.map(row => [rowKey(row), row.qty]));
  return before.flatMap(row => { const qty = row.qty - (remaining.get(rowKey(row)) || 0); return qty > 0 ? [{ ...row, qty }] : []; });
}
function sameRows(a, b) { return hash(a) === hash(b); }
function sameItemRows(a, b) {
  const canonical = rows => {
    const map = new Map();
    for (const row of rows) map.set(rowKey(row), whole((map.get(rowKey(row)) || 0) + whole(row.qty)));
    return [...map].filter(([, qty]) => qty).sort(([a], [b]) => a.localeCompare(b));
  };
  return sameRows(canonical(a), canonical(b));
}
function commitOperation(world, token, result, evidence = {}) {
  const start = operations.get(token);
  if (!start || start.world !== world) throw new Error('Untrusted or restored operation capability');
  if (start.used) return { ok: false, reason: 'operation-already-accepted' };
  const actor = actorOf(world, start.actor), after = rowsOf(actor), conditions = conditionsOf(actor), account = accountOf(actor);
  const unchanged = sameRows(start.before, after) && start.wallet === actor.wallet && sameRows(start.conditions, conditions);
  if (result?.ok === false && unchanged || result?.replay && unchanged) return { ok: true, ignored: true };
  const old = ownerState(world.book.budgetTelemetry, actor.id).state;
  if ((old?.epoch || 0) !== start.epoch || ownValue(world.budget.cashHeads, account, 0) !== start.cashHead)
    throw new Error('Concurrent world budget operation changed owner heads');
  start.used = true;
  const cfg = configs(world), now = whole(world.now), delta = start.wallet - whole(actor.wallet), faults = [];
  const previousConditions = new Map(start.conditions.map(row => [row.wearKey, row]));
  const classifiedWear = new Set((evidence.wear || []).map(row => row.wearKey));
  for (const row of conditions) {
    const previous = previousConditions.get(row.wearKey);
    if (previous && previous.condition !== row.condition && !classifiedWear.has(row.wearKey))
      faults.push('wear-change-unclassified');
  }
  let action = result?.ok === false ? { kind: 'unknown' } : evidence.basisAction || { kind: 'unknown' };
  if (world.options.plotBudgetMode === 'native' && action.kind === 'craft') {
    const proof = require('./reward-world-plot-budget').takeCraftEvidence(world, evidence.plotCraftCapability, token, actor);
    if (!proof || proof.basisAction?.kind !== 'craft') throw new Error('Unconfirmed native plot craft payment');
    action = proof.basisAction;
  }
  const use = evidence.uses?.items || [];
  if (use.length && (!sameItemRows(use, actualUse(start.before, after)) || action.kind !== 'use'))
    faults.push('actual-use-delta-unconfirmed');
  // Paid basis may contain only the actually debited purchase/production fee.
  if (action.kind === 'purchase' && (delta <= 0 || action.cashCostMicros !== delta * MICRO)
    || action.kind === 'craft' && action.cashFeeMicros !== Math.max(0, delta) * MICRO) faults.push('actual-paid-basis-unconfirmed');
  if (faults.length) action = { kind: 'unknown' };
  let transitioned;
  try { transitioned = basis.transition(old, { ownerKey: actor.id, operationId: start.operationId,
    beforeEpoch: start.epoch, afterEpoch: start.epoch + 1, before: start.before, after, action }); }
  catch { transitioned = basis.transition(old, { ownerKey: actor.id, operationId: start.operationId,
    beforeEpoch: start.epoch, afterEpoch: start.epoch + 1, before: start.before, after, action: { kind: 'unknown' } });
    faults.push('item-basis-unconfirmed'); }
  let next = world.book.budgetTelemetry || telemetry.normalizeState(null, cfg.telemetry);
  const call = (method, input) => { next = telemetry[method](next,
    { ...input, ownerKey: actor.id, cashOwnerKey: account, at: now }, cfg.telemetry); };
  if (use.length || faults.length) call('recordUse', { acceptedOperationId: `${start.operationId}:use`,
    items: faults.length ? [] : use, unresolved: faults });
  const runtime = bindings.get(world).runtime;
  let settled = 0; const settledRows = [];
  for (const requested of evidence.wear || []) {
    const before = previousConditions.get(requested.wearKey), afterCondition = conditions.find(row => row.wearKey === requested.wearKey);
    if (!before || !afterCondition || before.itemId !== requested.itemId || afterCondition.itemId !== requested.itemId
      || before.qty !== 1 || afterCondition.qty !== 1 || ![before.condition, afterCondition.condition].every(Number.isFinite)) {
      call('recordUse', { acceptedOperationId: `${start.operationId}:wear-invalid`, unresolved: ['wear-condition-unconfirmed'] }); continue;
    }
    const previous = runtime.repairPrice(requested.itemId, before.condition, actor.profile);
    const current = runtime.repairPrice(requested.itemId, afterCondition.condition, actor.profile);
    const liability = Math.max(0, current - previous), retired = Math.max(0, previous - current);
    if (before.loaded || afterCondition.loaded) call('recordUse', { acceptedOperationId: `${start.operationId}:loaded`, unresolved: ['loaded-ammo-unmodeled'] });
    if (liability) call('recordUse', { acceptedOperationId: `${start.operationId}:wear:${requested.wearKey}`,
      wearKey: requested.wearKey, wearLiabilityMicros: whole(liability * MICRO) });
    if (retired) {
      settled = whole(settled + retired); settledRows.push({ wearKey: requested.wearKey, amount: retired });
      if (!evidence.service) call('recordUse', { acceptedOperationId: `${start.operationId}:settled:${requested.wearKey}`,
        wearKey: requested.wearKey, wearSettledMicros: whole(retired * MICRO) });
    }
  }
  const service = evidence.service;
  if (service && delta > 0) {
    const nativeRepair = (evidence.wear || []).length && settled === delta;
    const acceptedQuote = Number.isSafeInteger(result?.cost) && result.cost === delta && service.nativeResult === true;
    if (!nativeRepair && !acceptedQuote) call('recordUse', { acceptedOperationId: `${start.operationId}:service-invalid`, unresolved: ['service-debit-unconfirmed'] });
    else if (nativeRepair) for (const [index, row] of settledRows.entries()) call('recordCashSpend', {
      operationId: `${start.operationId}:service:${index}`, purpose: 'service', amount: row.amount,
      wearKey: row.wearKey, wearSettledMicros: whole(row.amount * MICRO) });
    else call('recordCashSpend', { operationId: `${start.operationId}:service`, purpose: 'service', amount: delta });
  }
  const beforeByKey = new Map(start.before.map(row => [rowKey(row), row]));
  const afterByKey = new Map(after.map(row => [rowKey(row), row]));
  for (const key of new Set([...beforeByKey.keys(), ...afterByKey.keys()])) {
    const from = beforeByKey.get(key)?.qty || 0, to = afterByKey.get(key)?.qty || 0, row = afterByKey.get(key) || beforeByKey.get(key);
    if (from !== to) call('recordGoods', { operationId: `${start.operationId}:goods:${hash(key).slice(0, 24)}`,
      id: row.id, slot: row.slot, beforeQty: from, afterQty: to });
  }
  let incomeAction = faults.length ? { kind: 'unknown' } : evidence.incomeAction
    || (['purchase', 'use', 'transfer'].includes(action.kind) ? action
      : sameRows(start.before, after) ? { kind: 'ordinary' } : { kind: 'unknown' });
  const cashChanged = start.wallet !== actor.wallet;
  const cashHead = start.cashHead + (cashChanged ? 1 : 0);
  const cash = cashChanged ? { beforeHead: start.cashHead, afterHead: cashHead, beforeMarks: start.wallet, afterMarks: actor.wallet,
    kind: delta > 0 ? 'debit' : incomeAction.kind === 'sale' ? 'sale' : 'unknown',
    purpose: service ? 'service' : evidence.cashPurpose || 'other', amount: Math.max(0, delta) } : undefined;
  const attributed = income.transition(next.incomeAttribution, { ownerKey: actor.id, cashOwnerKey: account,
    operationId: start.operationId, at: now, beforeInventoryHead: start.epoch, afterInventoryHead: start.epoch + 1,
    before: start.before, after, cash, action: incomeAction }, cfg.telemetry);
  next = putOwner({ ...next, incomeAttribution: attributed.state }, actor.id, transitioned.state);
  publish(world, next);
  world.budget = { ...world.budget, cashHeads: { ...world.budget.cashHeads, [account]: cashHead } };
  return { ok: true, trusted: transitioned.trusted, incomeTrusted: attributed.trusted, reason: faults[0] || transitioned.reason || attributed.reason };
}

// Original natural corpse custody only. JSON receipts cannot mint capabilities.
// The caller must use the accepted native draw/corpse owner, never an authored
// unopened template or a reward-market receipt as a second physical source.
function registerNaturalSource(world, input) {
  const cfg = configs(world), current = world.book.budgetTelemetry;
  const next = income.registerNaturalSource(current.incomeAttribution, input, cfg.telemetry);
  publish(world, { ...current, incomeAttribution: next });
}
function takeNaturalSource(world, token, input) {
  const start = operations.get(token);
  if (!start || start.world !== world || start.used) throw new Error('Natural handoff requires the current owner operation');
  const current = world.book.budgetTelemetry;
  const taken = income.takeNaturalSource(current.incomeAttribution, { ...input, ownerKey: start.actor.id,
    inventoryHead: start.epoch + 1, at: world.now });
  publish(world, { ...current, incomeAttribution: taken.state });
  return taken.receipts.length ? { kind: 'pveGrant', receipts: taken.receipts,
    outputs: input.rows.map(row => ({ ...row, slot: 'bag' })) } : { kind: 'unknown' };
}

function contextFor(world, input) {
  const raw = input.economyContext || {}, knownQuests = new Set(['onboarding:completion', 'onboarding:prologue']);
  const authored = JSON.parse(fs.readFileSync(path.join(ROOT, 'data/kromka/quests.json'), 'utf8'));
  for (const list of Object.values(authored)) if (Array.isArray(list)) for (const row of list)
    if (row?.id) knownQuests.add(`kromkaQuest:${row.id}`);
  for (const key of Object.keys(JSON.parse(fs.readFileSync(path.join(ROOT, 'data/quests.json'), 'utf8')).quests || {})) knownQuests.add(`npcQuest:${key}`);
  for (const key of world.config.budgetTelemetry?.worldTaskTypes || []) knownQuests.add(`worldTask:${key}`);
  return production.routeContext({ family: raw.family || input.kind, species: raw.species || input.creatureTypeId,
    questId: raw.questId, tier: input.tier || 1, mode: input.mode || 'peaceful',
    knownFamilies: [...Object.keys(world.config.activityMarks), 'cache', 'quest', 'worldTask', 'pveContainer'],
    knownSpecies: Object.keys(world.catalogs.config.enemies.species), knownQuestIds: knownQuests });
}
function capture(world, raw, input, context) {
  const cfg = configs(world), eventId = input.eventId;
  const captured = telemetry.captureActivity(raw, { ownerKeys: input.participants.map(row => row.ownerKey || row.id),
    eventId, routeKey: context.routeKey, profileKey: context.profileKey, now: world.now }, cfg.telemetry);
  for (const row of captured.proof.current) {
    const previous = ownerState(captured.state, row.ownerKey).state;
    if (!previous) continue;
    const actor = world.agents.get(row.ownerKey);
    const canonical = actor && rowsOf(actor).sort((a, b) => rowKey(a) < rowKey(b) ? -1 : rowKey(a) > rowKey(b) ? 1 : 0);
    if (!canonical || previous.snapshotHash !== hash(canonical)) {
      captured.proof.complete = false;
      captured.proof.reasons = [...new Set([...captured.proof.reasons, 'owner-inventory-head-unconfirmed'])];
    }
    const used = basis.consumeEpisode(previous, { ownerKey: row.ownerKey, eventId, eventHead: previous.eventHead + 1 });
    captured.state = putOwner(captured.state, row.ownerKey, used.state);
    if (used.episode) Object.assign(row, { selfProvisionExpected: { fromEpoch: previous.consumedEpoch,
      throughEpoch: previous.epoch, eventHead: previous.eventHead + 1 }, selfProvision: used.episode });
  }
  const capturedIncome = income.capture(captured.state.incomeAttribution, { proof: captured.proof, now: world.now,
    bindings: captured.proof.current.flatMap(row => {
      const actor = world.agents.get(row.ownerKey); if (!actor) return [];
      return [{ ownerKey: row.ownerKey, cashOwnerKey: accountOf(actor),
        inventoryHead: ownerState(captured.state, row.ownerKey).state?.epoch,
        cashHead: ownValue(world.budget.cashHeads, accountOf(actor), 0), cashMarks: actor.wallet, inventoryRows: rowsOf(actor) }];
    }) }, cfg.telemetry);
  captured.state = { ...captured.state, incomeAttribution: capturedIncome.state };
  captured.scope = capturedIncome.scope;
  return captured;
}
function plan(world, { state, input, eventId, authoredBudget, previewMoney }) {
  const fallback = reason => ({ moneyBudget: authoredBudget, meta: { version: 1, status: 'authored-fallback', reason,
    authoredBudget, moneyBudget: authoredBudget, actualPersonal: previewMoney(authoredBudget).actualPersonal,
    fundingPermission: previewMoney(authoredBudget).funding, noNewControlReservation: true } });
  if (input.now !== world.now) return fallback('event-clock-unconfirmed');
  if (!authoredBudget) return fallback('authored-zero');
  const context = contextFor(world, input);
  if (!context.ok) return fallback(context.reason);
  audit(world, { book: state });
  const evidence = acceptedAudits.get(world.budget.ledger.lastAudit);
  if (!evidence) return fallback('audit-unavailable');
  const cfg = configs(world);
  const recommendation = control.recommendLive({ controlState: state.budgetControl, ledger: evidence.ledger,
    observation: evidence.observation, custody: evidence.custody, coverageAssessment: evidence.coverage,
    commitments: { pendingPersonal: state.metrics.pendingIssued,
      futureProcurement: sum([state.treasury, ...Object.values(state.supplyReserve || {})]) }, config: cfg.control, now: world.now });
  world.budget = { ...world.budget, lastDecision: clone(recommendation.decision) };
  const captured = capture(world, state.budgetTelemetry, { ...input, eventId }, context);
  const readView = bindings.get(world).view?.(world, input) || {};
  const actors = new Map(), unresolvedItems = [];
  for (const participant of input.participants) {
    const actor = world.agents.get(participant.ownerKey || participant.id);
    if (!actor) continue;
    const supplied = supplyActor(world, actor, bindings.get(world).runtime);
    actors.set(participant.id, supplied.actor); unresolvedItems.push(...supplied.unresolvedItems);
  }
  const snapshot = view.buildSnapshot({ ...readView, context, proof: captured.proof, participants: input.participants,
    book: state, config: cfg.telemetry, now: world.now, scopedIncomeCredits: captured.scope,
    books: readView.books || [['world', world.auction]], cities: readView.cities || ['world'],
    recipes: [...world.recipes.values()],
    actorOf: key => actors.get(key),
    unresolvedItems: [...Object.values(state.itemFlowBlockers || {}).flatMap(rows => Object.keys(rows || {})), ...unresolvedItems] });
  const grid = Object.entries(world.config.dangerMoney).flatMap(([mode, dangerMultiplier]) => world.config.tierMoney
    .map((tierMultiplier, index) => ({ familyKey: context.familyKey, tier: index + 1, mode, tierMultiplier, dangerMultiplier,
      authoredBudget: reward.activityMoneyBudget(world.config, { ...input, tier: index + 1, mode }) })));
  const lattice = production.monotoneMinimumBudget({ ...context, grid });
  if (!lattice.ok) return { ...fallback(lattice.reason), controlState: recommendation.controlState, telemetryState: captured.state };
  snapshot.monotoneMinimumBudget = lattice.moneyBudget;
  const result = control.planActivity({ controlState: recommendation.controlState, telemetryState: captured.state,
    decision: recommendation.decision, event: { ...input, eventId, now: world.now, authoredBudget, economyContext: context },
    previewMoney, viabilitySnapshot: snapshot, config: cfg.control });
  if (snapshot.unresolvedItems?.length) result.meta.unresolvedItems = snapshot.unresolvedItems;
  return result;
}
function bind(world, { view: viewOf } = {}) {
  if (world.options.plotBudgetMode === 'native') {
    if (viewOf) throw new Error('Native plot budget requires its authoritative view adapter');
    const adapter = require('./reward-world-station-budget-view').createAdapter({ runtime: runtimeFor(world) });
    adapter.validateOptions(world);
    viewOf = (current, input) => adapter.view(current, input);
  }
  if (world.budget?.version !== VERSION) throw new Error('Initialize or restore world budget before binding');
  const previous = bindings.get(world);
  bindings.set(world, { runtime: previous?.runtime || runtimeFor(world), view: viewOf || previous?.view });
  reward.attachMoneyBudgetPolicy(world.book, args => plan(world, args));
  return world;
}
// Prepare every throwable part while the complete domain is still a draft.
// The returned private closure installs only an already validated binding.
function prepareAdoption(target, draft) {
  bind(draft);
  const prepared = bindings.get(draft);
  reward.attachMoneyBudgetPolicy(draft.book, args => plan(target, args));
  return () => bindings.set(target, prepared);
}
function captureBinding(world) {
  const previous = bindings.get(world);
  return () => { if (previous) bindings.set(world, previous); else bindings.delete(world); };
}
function snapshot(world) { return clone(world.budget); }
function restore(world, raw, options = {}) {
  if (raw?.version !== VERSION || raw.scope !== 'exercised-cohorts') throw new Error('Unsupported world budget snapshot');
  const next = clone(raw), cfg = configs(world);
  validatePlotBudgetManifest(world, next.manifest);
  if (next.manifestHash !== hash(next.manifest) || next.configHash !== hash({ config: world.config, profiles: world.catalogs.config }))
    throw new Error('World budget snapshot changed policy or source manifest');
  if (hash(next.manifest.sourceHashes) !== hash(fingerprints(world)))
    throw new Error('World budget native source files changed since the accepted opening');
  // Restore validates the accepted history without sampling a new clock or
  // ingesting monetary heads. Native plan/audit advances it at an explicit
  // event on both uninterrupted and restored worlds.
  money.normalize(next.ledger); observation.normalize(next.observation);
  for (const value of Object.values(next.cashHeads)) whole(value);
  const current = telemetry.normalizeState(world.book.budgetTelemetry, cfg.telemetry);
  for (const owners of Object.values(current.selfProvisionShards || {})) for (const row of Object.values(owners)) basis.normalizeState(row);
  if (world.book.budgetControl) control.normalizeState(world.book.budgetControl, world.now);
  world.budget = next; bind(world, options); return world;
}

module.exports = { VERSION, REQUIRED_OPERATIONS, initialize, bind, prepareAdoption, captureBinding, beginOperation, commitOperation,
  registerNaturalSource, takeNaturalSource, audit, snapshot, restore, coverage, invalidateScope, sourceFiles };
