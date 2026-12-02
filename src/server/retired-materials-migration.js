'use strict';

// One durable physical conversion. This never credits marks, resets a reward
// receipt, revalues an already frozen payout, or renames world/location IDs.
const crypto = require('node:crypto');
const itemOpening = require('./item-custody-opening');
const itemFlows = require('./economic-item-flows');
const worldFlows = require('./world-item-flows');
const worldBridge = require('./world-item-market-bridge');
const selfBasis = require('./self-provision-basis');
const VERSION = 2;
const MAPPINGS = Object.freeze({ 1: 'water:culinaryHerbs:2;scrap:ore:1', 2: 'water:culinaryHerbs:2;scrap:ore:1;ammoParts:wood:1' });
const RETIRED_ITEMS = Object.freeze([
  Object.freeze({ id: 'water', basePrice: 6, weight: 1, stackLimit: 120, category: 'misc', conditionMode: 'none' }),
  Object.freeze({ id: 'scrap', basePrice: 3, weight: 1.4, stackLimit: 250, category: 'materials', conditionMode: 'none' }),
  Object.freeze({ id: 'ammoParts', basePrice: 2, weight: .18, stackLimit: 250, category: 'materials', conditionMode: 'none' })
]);
const REPLACEMENTS = Object.freeze({ water: Object.freeze({ id: 'culinaryHerbs', qty: 2 }), scrap: Object.freeze({ id: 'ore', qty: 1 }),
  ammoParts: Object.freeze({ id: 'wood', qty: 1 }) });
const LEGACY_OBJECT_COSTS = Object.freeze({ wall_scrap: { scrap: 6 }, door_scrap: { scrap: 8, wood: 2 },
  bed_fold: { scrap: 3, wood: 5 }, lamp_cage: { scrap: 2, electronics: 1 },
  generator_small: { scrap: 20, electronics: 5, oil: 4 }, water_collector: { scrap: 14, chemicals: 3 },
  storage_crate: { scrap: 8, wood: 8 }, repair_bench: { scrap: 18, electronics: 3 },
  medical_bench: { scrap: 12, medicine: 8, chemicals: 4 }, artifact_stabilizer: { scrap: 22, electronics: 10, chemicals: 6 },
  radio_table: { scrap: 15, electronics: 8 }, garden_tray: { scrap: 6, wood: 8, water: 4 } });
const LEGACY_JOB_OUTPUTS = Object.freeze({ filters: { water: 4 }, medicine: { medicine: 3 }, parts: { weaponParts: 2 }, food: { food: 5 } });
const SKIP = new Set(['retiredMaterialsMigration', 'itemCustodyOpening', 'itemFlows', 'itemFlowMetrics', 'worldItemFlowHead',
  'worldSiteItemOpeningHead', 'siteItemOpening', 'itemFlowReceipts', 'itemFlowHighwater', 'itemFlowLatest',
  'monetaryLedger', 'monetaryMetrics', 'economyObservation', 'receipts', 'receiptOrder', 'history', 'log',
  'referenceTrades', 'inventoryMutationLedger', 'criticalActionLedger', 'budgetControl', 'budgetTelemetry',
  'ephemeralItemCustody', 'legacyNaturalRetirementEvidence', 'naturalCreatureRetirementEvidence',
  'legacyCurrencyMigration', 'supplyReserve', 'metrics', 'itemFlowBlockers', 'procurementRefusals']);
const GOODS_FIELDS = new Set(['inventory', 'storage', 'stockpile', 'cargo', 'goods', 'loot', 'items', 'stock',
  'paidMaterials', 'upgradeMaterials', 'stationCost', 'refund', 'weaponModificationRefunds', 'pledge',
  'input', 'output', 'cost', 'requirements', 'supplies', 'premiumLoot', 'premiumNaturalLoot', 'premiumCorpseRewardLoot', 'groundDrops']);
const copy = value => structuredClone(value);
const object = value => value && typeof value === 'object' && !Array.isArray(value);
const own = (value, key) => Object.hasOwn(value || {}, key);
function whole(value, name = 'quantity') {
  if (!Number.isSafeInteger(value) || value < 0) throw new TypeError(`Invalid retired material ${name}`);
  return value;
}
const add = (a, b) => whole(whole(a) + whole(b), 'sum');
const factor = (qty, n) => worldFlows.add('0', String(qty)) === '0' ? '0'
  : n === 1 ? worldFlows.quantity(qty) : worldFlows.add(qty, qty);
function physicalWorldQuantity(value) {
  const exact = worldFlows.quantity(value), numeric = Number(exact);
  // Most world quantities remain numbers. Keep an exact decimal when the
  // converted sum cannot survive a Number/JSON round trip without losing goods.
  return numeric <= Number.MAX_SAFE_INTEGER && worldFlows.quantity(numeric) === exact ? numeric : exact;
}
function accountingCatalog(items = []) {
  const all = new Map(items.map(row => [row.id, row]));
  for (const row of RETIRED_ITEMS) all.set(row.id, row);
  return [...all.values()];
}
function mappedOutput(input) {
  if (!object(input)) throw new TypeError('Invalid frozen base job output');
  const out = {};
  for (const [id, qty] of Object.entries(input)) {
    whole(qty); const to = REPLACEMENTS[id] || { id, qty: 1 };
    out[to.id] = add(out[to.id] || 0, whole(qty * to.qty));
  }
  return out;
}
function frozenJobOutput(raw) {
  if (!object(raw) || ![1, VERSION].includes(raw.version) || !object(raw.output)) throw new TypeError('Invalid retired material job entitlement');
  const output = mappedOutput(raw.output);
  if (JSON.stringify(output) !== JSON.stringify(raw.output) || !Object.keys(output).length)
    throw new TypeError('Unconverted retired material job entitlement');
  return { version: raw.version, output };
}
function stageMigration({ saves = {}, world = {}, ecology = {}, catalog = { items: [] }, plotConfig = null, normalizeLegacyPlots = null,
  canonicalStorageFaction = id => id, weaponModLegacyCosts = {}, now = Date.now() } = {}) {
  whole(now, 'time');
  if (!now) throw new TypeError('Retired material migration needs a positive time');
  const prior = saves.retiredMaterialsMigration;
  if (prior !== undefined) {
    if (![1, VERSION].includes(prior?.version) || prior?.mapping !== MAPPINGS[prior.version] || !whole(prior.completedAt))
      throw new TypeError('Invalid retired material migration receipt');
    if (prior.version === VERSION) return { changed: false, saves, world, ecology, receipt: prior };
  }
  const legacyCutover = prior === undefined;
  const replacements = legacyCutover ? REPLACEMENTS : { ammoParts: REPLACEMENTS.ammoParts };
  const targets = [...new Set(Object.values(replacements).map(row => row.id))];
  const overflowTargets = [...new Set(Object.values(REPLACEMENTS).map(row => row.id))];
  if (typeof canonicalStorageFaction !== 'function') throw new TypeError('Missing canonical faction storage callback');
  const staged = { saves: copy(saves), world: copy(world), ecology: copy(ecology) };
  const catalogItems = accountingCatalog(catalog.items || catalog), byId = new Map(catalogItems.map(row => [row.id, row]));
  for (const id of targets) if (!byId.has(id)) throw new TypeError(`Missing replacement material ${id}`);
  const details = { convertedPaths: 0, cancelledOrders: 0, escrowReturned: 0, overflowRows: 0, frozenJobs: 0, frozenObjects: 0, frozenPlots: 0, rekeyedSupplyReserves: 0 };
  const census = (saved, external, danger) => itemOpening.capture(undefined, { saves: saved, world: external,
    dangerEcology: danger, now, isItem: id => byId.has(id), baseIdOf: (id, record) => record?.baseId || id });
  const before = census(saves, world, ecology), worldBefore = census({}, world, {});
  function quantity(value, multiplier, fractional) {
    if (fractional) return physicalWorldQuantity(factor(worldFlows.quantity(value), multiplier));
    return whole(whole(value) * multiplier);
  }
  function goodsMap(input, fractional) {
    if (!object(input)) return input;
    const out = {};
    for (const [id, value] of Object.entries(input)) {
      const to = replacements[id];
      if (!to) { out[id] = value; continue; }
      if (typeof value !== 'number' && !(fractional && typeof value === 'string')) throw new TypeError('Invalid retired material owned map');
      const amount = quantity(value, to.qty, fractional);
      if (own(out, to.id)) out[to.id] = fractional ? physicalWorldQuantity(worldFlows.add(out[to.id], amount)) : add(out[to.id], amount);
      else out[to.id] = amount;
      details.convertedPaths++;
    }
    // A replacement key can precede or follow the legacy key in JSON.
    for (const [id, value] of Object.entries(input)) if (!replacements[id] && Object.values(replacements).some(row => row.id === id)) {
      const legacy = Object.entries(input).filter(([old]) => replacements[old]?.id === id)
        .reduce((total, [old, qty]) => fractional ? physicalWorldQuantity(worldFlows.add(total, quantity(qty, replacements[old].qty, true)))
          : add(total, quantity(qty, replacements[old].qty, false)), 0);
      out[id] = fractional ? physicalWorldQuantity(worldFlows.add(value, legacy)) : add(value, legacy);
    }
    return out;
  }
  function row(input, fractional) {
    if (!object(input)) return input;
    const id = input.itemId || input.id, to = replacements[id];
    if (!to || !own(input, 'qty') && !own(input, 'count')) return input;
    const field = own(input, 'qty') ? 'qty' : 'count', out = { ...input, [field]: quantity(input[field], to.qty, fractional) };
    if (input.itemId === id) out.itemId = to.id;
    if (input.id === id) out.id = to.id;
    details.convertedPaths++; return out;
  }
  function walk(value, fractional = false, physicalContext = false) {
    if (Array.isArray(value)) return value.map(child => walk(physicalContext ? row(child, fractional) : child, fractional, false));
    if (!object(value)) return value;
    if (value.paidAt || value.claimedAt && (value.eventId || value.ownerId)) return value; // Immutable paid proof.
    if (legacyCutover && object(value.weaponMods) && !own(value, 'weaponModPaidCosts')) {
      const costs = {};
      for (const id of Object.values(value.weaponMods)) if (weaponModLegacyCosts[id]) costs[id] = mappedOutput(weaponModLegacyCosts[id]);
      if (Object.keys(costs).length) { value.weaponModPaidCosts = costs; value.weaponModCostVersion = 1; }
    }
    const out = {};
    for (const [key, child] of Object.entries(value)) {
      if (SKIP.has(key)) { out[key] = child; continue; }
      if (key === 'factionStorages') out[key] = Object.fromEntries(Object.entries(child || {}).map(([id, stock]) => [id, walk(goodsMap(stock, fractional), fractional)]));
      else if (GOODS_FIELDS.has(key) && object(child) && Object.keys(replacements).some(id => own(child, id))) {
        // Stock lots are physical arrays rather than a quantity dictionary.
        if (key === 'stock' && Object.entries(child).some(([id, lots]) => replacements[id] && Array.isArray(lots))) {
          const stock = {};
          for (const [id, lots] of Object.entries(child)) {
            const to = replacements[id] || { id, qty: 1 };
            if (!Array.isArray(lots)) throw new TypeError('Invalid retired reward stock');
            (stock[to.id] ||= []).push(...lots.map(lot => ({ ...lot, qty: quantity(lot.qty, to.qty, false) })));
            if (replacements[id]) details.convertedPaths++;
          }
          out[key] = stock;
        } else out[key] = walk(goodsMap(child, fractional), fractional, true);
      } else out[key] = walk(child, fractional, GOODS_FIELDS.has(key) || physicalContext);
    }
    return out;
  }
  function shelf(book, owner) {
    if (!owner || typeof owner !== 'string') throw new TypeError('Unowned retired material liability');
    return (book.shelves ||= {})[owner] ||= { silver: 0, items: [], sales: 0 };
  }
  function cancelBook(book) {
    if (!object(book)) return;
    for (const [id, order] of Object.entries(book.orders || {})) {
      if (!replacements[order.itemId]) continue;
      const target = shelf(book, order.ownerCharacterId || order.sellerCharacterId);
      if (order.side === 'buy') {
        const amount = whole(order.escrow || 0, 'escrow'); target.silver = add(target.silver || 0, amount);
        details.escrowReturned = add(details.escrowReturned, amount);
        book.metrics ||= {}; book.metrics.transferred = add(book.metrics.transferred || 0, amount);
      } else {
        whole(order.qty); (target.items ||= []).push({ itemId: order.itemId, qty: order.qty,
          records: copy(order.records || []), ...(own(order, 'condition') ? { condition: order.condition } : {}), reason: 'returned', at: now });
      }
      delete book.orders[id]; details.cancelledOrders++;
    }
    for (const child of Object.values(book.factions || {})) cancelBook(child);
  }
  for (const book of [staged.saves.market, staged.saves.factionAuctions, ...Object.values(staged.saves.markets?.books || {})]) cancelBook(book);
  // Freeze contractual outputs/materials before current profiles can replace
  // them. Neither old paid silver nor a changed current recipe becomes goods.
  if (legacyCutover) for (const base of Object.values(staged.saves.personalBases || {})) {
    for (const object of base.objects || []) if (!own(object, 'paidMaterials') && LEGACY_OBJECT_COSTS[object.typeId]) {
      object.paidMaterials = copy(LEGACY_OBJECT_COSTS[object.typeId]); details.frozenObjects++;
    }
    for (const job of base.jobs || []) if (!job.claimed && !own(job, 'retiredMaterialOutput') && LEGACY_JOB_OUTPUTS[job.typeId]) {
      job.retiredMaterialOutput = { version: VERSION, output: mappedOutput(LEGACY_JOB_OUTPUTS[job.typeId]) }; details.frozenJobs++;
    }
  }
  if (legacyCutover && plotConfig) {
    const unvalued = Object.values(staged.saves.craftingPlots?.plots || {}).filter(plot =>
      plot.station && plot.stationOwner && plot.stationCost && !own(plot, 'stationRefund'));
    if (unvalued.length) {
      // The caller reconstructs the complete old authored price catalog lazily.
      // Current prices, even with the two retired anchors restored, would
      // revalue the other already paid construction materials.
      if (typeof normalizeLegacyPlots !== 'function') throw new TypeError('Missing legacy station price normalizer');
      staged.saves.craftingPlots = normalizeLegacyPlots(staged.saves.craftingPlots);
      details.frozenPlots = unvalued.length;
    }
  }
  // These are unfilled requests/reference samples, not owned physical units.
  for (const field of ['orders', 'reference']) for (const id of Object.keys(replacements)) if (staged.saves.blackMarket?.[field]) delete staged.saves.blackMarket[field][id];
  // Supply reserves are actual marks held for a SKU. Preserve every mark,
  // including an existing target reserve, without applying a goods ratio.
  const reserve = staged.saves.blackMarket?.supplyReserve;
  if (reserve) for (const [id, to] of Object.entries(replacements)) if (own(reserve, id)) {
    reserve[to.id] = add(reserve[to.id] || 0, whole(reserve[id], 'supply reserve'));
    delete reserve[id]; details.rekeyedSupplyReserves++;
  }
  // Procurement holds authorize existing treasury; they are not another
  // wallet. Removing retired permissions neither returns nor issues cash.
  if (staged.saves.blackMarket?.procurementReservations?.byItem) for (const id of Object.keys(replacements)) delete staged.saves.blackMarket.procurementReservations.byItem[id];
  staged.saves = walk(staged.saves); staged.world = walk(staged.world, true); staged.ecology = walk(staged.ecology);
  function ownerShelf(owner) {
    if (staged.saves.markets?.migratedAt) return shelf((staged.saves.markets.books ||= {}).settlement ||= { orders: {}, shelves: {}, metrics: {} }, owner);
    return shelf(staged.saves.market ||= { orders: {}, shelves: {}, metrics: {} }, owner);
  }
  function overflow(owner, id, qty) {
    if (!qty) return; (ownerShelf(owner).items ||= []).push({ itemId: id, qty: whole(qty), records: [], reason: 'returned', at: now });
    details.overflowRows++;
  }
  function mapRows(input) { return Array.isArray(input) ? input : Object.entries(input || {}).map(([id, qty]) => ({ id, qty })); }
  function limits(input, owner, { mirror = false, previous = null } = {}) {
    if (!input) return input;
    const amounts = new Map();
    for (const row of mapRows(input)) amounts.set(row.id, add(amounts.get(row.id) || 0, whole(row.qty)));
    for (const id of overflowTargets) if (amounts.has(id)) {
      const limit = whole(byId.get(id).stackLimit), amount = amounts.get(id), extra = Math.max(0, amount - limit);
      if (extra && !mirror) overflow(owner, id, extra); amounts.set(id, amount - extra);
    }
    if (previous && !mirror) {
      const unitWeight = id => BigInt(Math.round(Number(byId.get(id)?.weight || 0) * 1000000));
      const weight = list => [...list].reduce((n, [id, qty]) => n + unitWeight(id) * BigInt(qty), 0n);
      const priorAmounts = new Map(); for (const row of mapRows(previous)) priorAmounts.set(row.id, add(priorAmounts.get(row.id) || 0, whole(row.qty)));
      let increase = weight(amounts) - weight(priorAmounts);
      // Retain at most the previously accepted carried weight. The actual
      // carry gate still applies when claiming the owner's overflow shelf.
      // Move only converted heavier goods, preserving unrelated owned rows.
      for (const [from, to] of Object.entries(replacements)) {
        const unit = unitWeight(to.id);
        if (increase <= 0n || unit <= 0n || unit * BigInt(to.qty) <= unitWeight(from)) continue;
        const converted = whole((priorAmounts.get(from) || 0) * to.qty);
        const extra = Math.min(amounts.get(to.id) || 0, converted, Number((increase + unit - 1n) / unit));
        overflow(owner, to.id, extra); amounts.set(to.id, (amounts.get(to.id) || 0) - extra);
        increase -= BigInt(extra) * unit;
      }
      if (increase > 0n) throw new Error('Retired material conversion cannot preserve accepted carry weight');
    }
    const result = [...amounts].filter(([, qty]) => qty > 0);
    return Array.isArray(input) ? result.map(([id, qty]) => ({ id, qty })) : Object.fromEntries(result);
  }
  for (const [userId, characters] of Object.entries(staged.saves.characters || {})) for (const [id, character] of Object.entries(characters || {})) {
    const state = character.state; if (!state) continue;
    const old = saves.characters?.[userId]?.[id]?.state || {};
    // The saved active-storage row is always a projection when canonical
    // faction storage exists, including a stale projection after disconnect.
    const mirror = object(old.factionStorages);
    state.inventory = limits(state.inventory, id, { previous: old.inventory });
    state.storage = limits(state.storage, id, { mirror });
    for (const [faction, stock] of Object.entries(state.factionStorages || {})) state.factionStorages[faction] = limits(stock, id);
    // Native join merges historical aliases into one faction stack. Apply
    // the same canonical grouping before its sanitizer can clip the total;
    // retain the original faction keys and move only actual excess to shelf.
    const grouped = new Map();
    for (const [faction, stock] of Object.entries(state.factionStorages || {})) {
      const canonical = canonicalStorageFaction(faction);
      if (typeof canonical !== 'string') throw new TypeError('Invalid canonical faction storage identity');
      const key = canonical || `unsupported:${faction}`;
      const used = grouped.get(key) || new Map(); grouped.set(key, used);
      const kept = [];
      for (const row of mapRows(stock)) {
        if (!overflowTargets.includes(row.id)) { kept.push([row.id, row.qty]); continue; }
        const capacity = canonical ? Math.max(0, whole(byId.get(row.id).stackLimit) - (used.get(row.id) || 0)) : 0;
        const take = Math.min(row.qty, capacity);
        used.set(row.id, add(used.get(row.id) || 0, take));
        overflow(id, row.id, row.qty - take);
        if (take) kept.push([row.id, take]);
      }
      state.factionStorages[faction] = Array.isArray(stock) ? kept.map(([id, qty]) => ({ id, qty })) : Object.fromEntries(kept);
    }
    const telemetry = staged.saves.blackMarket?.budgetTelemetry;
    const shard = crypto.createHash('sha256').update(id).digest('hex').slice(0, 2);
    const priorBasis = telemetry?.selfProvisionShards?.[shard]?.[id];
    if (priorBasis && JSON.stringify(old.inventory) !== JSON.stringify(state.inventory)) {
      try {
        const snapshot = inventory => mapRows(inventory).map(row => ({ id: row.id, qty: row.qty, slot: 'bag' }));
        const transition = selfBasis.transition(priorBasis, { ownerKey: id, operationId: `retired-materials:v${VERSION}:${id}`,
          beforeEpoch: priorBasis.epoch, afterEpoch: priorBasis.epoch + 1,
          before: snapshot(old.inventory), after: snapshot(state.inventory), action: { kind: 'unknown' } });
        telemetry.selfProvisionShards[shard][id] = transition.state;
      } catch {
        // Bad old proof cannot justify retaining a discount; it is retained as
        // immutable forensic evidence rather than relabeled as a purchase.
        (staged.saves.retiredMaterialProofs ||= {})[id] = copy(priorBasis);
        delete telemetry.selfProvisionShards[shard][id];
        telemetry.selfProvisionOwnerCount = Math.max(0, Number(telemetry.selfProvisionOwnerCount || 0) - 1);
      }
    }
  }
  const after = census(staged.saves, staged.world, staged.ecology);
  for (const [oldId, to] of Object.entries(replacements)) {
    if (after.byItem[oldId]) throw new Error(`Retired material still has physical custody: ${oldId}`);
    const expected = factor(before.byItem[oldId] || '0', to.qty);
    if (worldFlows.subtract(after.byItem[to.id] || '0', before.byItem[to.id] || '0') !== expected)
      throw new Error(`Retired material owner conversion mismatch: ${oldId}`);
  }
  const flowCatalog = new Map(catalogItems.map(row => [row.id, row]));
  const book = staged.saves.blackMarket ||= {};
  function bookFlow(input) { book.itemFlows = itemFlows.record(book.itemFlows, flowCatalog, input, now).state; }
  // Import any prior unbridged world counter first; then append only actual
  // conversion legs. Both the world counter and accepted bridge head commit.
  if (world.itemFlowMetrics) {
    const plan = worldBridge.plan({ source: world.itemFlowMetrics, head: saves.worldItemFlowHead, catalogIds: flowCatalog.keys() });
    bookFlow(plan.input); staged.saves.worldItemFlowHead = plan.head;
  }
  const local = { destroyed: [], recycled: [] }, worldInput = { source: `retired-materials-v${VERSION}`, destroyed: [], recycled: [] };
  for (const [oldId, to] of Object.entries(replacements)) {
    const outside = worldBefore.byItem[oldId] || '0', inside = worldFlows.subtract(before.byItem[oldId] || '0', outside);
    if (worldFlows.quantity(inside) !== String(worldFlows.floor(inside))) throw new Error('Fractional server-owned retired material');
    const quantity = worldFlows.floor(inside); if (quantity) { local.destroyed.push({ id: oldId, qty: quantity }); local.recycled.push({ id: to.id, qty: whole(quantity * to.qty) }); }
    if (outside !== '0') { worldInput.destroyed.push({ id: oldId, qty: outside }); worldInput.recycled.push({ id: to.id, qty: factor(outside, to.qty) }); }
  }
  bookFlow(local);
  if (worldInput.destroyed.length) {
    staged.world.itemFlowMetrics = worldFlows.record(staged.world.itemFlowMetrics, worldInput).state;
    const plan = worldBridge.plan({ source: staged.world.itemFlowMetrics, head: staged.saves.worldItemFlowHead, catalogIds: flowCatalog.keys() });
    bookFlow(plan.input); staged.saves.worldItemFlowHead = plan.head;
  }
  const receipt = { version: VERSION, mapping: MAPPINGS[VERSION], completedAt: now,
    ...(prior ? { previous: copy(prior) } : {}),
    quantities: Object.fromEntries(Object.keys(replacements).map(id => [id, before.byItem[id] || '0'])), details };
  staged.saves.retiredMaterialsMigration = receipt;
  return { changed: true, ...staged, receipt };
}
module.exports = { VERSION, MAPPINGS, RETIRED_ITEMS, REPLACEMENTS, LEGACY_OBJECT_COSTS, LEGACY_JOB_OUTPUTS,
  accountingCatalog, mappedOutput, frozenJobOutput, stageMigration };
