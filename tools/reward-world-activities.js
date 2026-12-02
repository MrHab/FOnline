'use strict';

// Optional V3 activities use explicit scenario events. Nothing here invents an
// event rate, injury, material endowment or a balancing payment. Native reward
// and plot modules own their counters; core API calls only move wallet custody.
const fs = require('node:fs');
const path = require('node:path');
const crypto = require('node:crypto');
const vm = require('node:vm');
const market = require('../src/server/reward-market');
const groups = require('../src/server/activity-reward-groups');
const plots = require('../src/server/crafting-plots');
const plotBudget = require('./reward-world-plot-budget');
const building = require('../src/server/building-tiers');
const construction = require('../src/server/base-construction');
const personal = require('../src/server/personal-bases');
const culinary = require('../src/server/culinary');
const artifacts = require('../src/server/artifact-instances');
const premium = require('../src/server/premium-rewards');
const quests = require('../src/server/kromka-quests');
const clans = require('../src/server/kromka-clans');
const clanBenefits = require('../src/server/kromka-clan-benefits');
const { loadWorldEconomy } = require('../src/server/world-economy');
const ROOT = path.resolve(__dirname, '..');
const serverSource = fs.readFileSync(path.join(ROOT, 'server.js'), 'utf8');
const serviceContext = vm.createContext({ Object });
const injuriesStart = serverSource.indexOf('function sanitizeInjuries(');
vm.runInContext(serverSource.slice(injuriesStart, serverSource.indexOf('\n}', injuriesStart) + 2), serviceContext);
const MEDIC_PER_HP = Number(serverSource.match(/const KROMKA_TERRITORY_MEDIC_PRICE_PER_HP = ([\d.]+);/)[1]);
const MEDIC_INJURY = Number(serverSource.match(/const KROMKA_TERRITORY_MEDIC_INJURY_PRICE = ([\d.]+);/)[1]);
const read = file => JSON.parse(fs.readFileSync(path.join(ROOT, file), 'utf8'));
const DATA = { economy: loadWorldEconomy(path.join(ROOT, 'data/kromka/economy.json')),
  quests: read('data/kromka/quests.json'), bases: read('data/kromka/base-building.json'),
  artifacts: read('data/artifacts.json'), clans: read('data/kromka/clan-bases.json'),
  events: read('data/kromka/public-events.json') };
const locations = new Map();
const clone = value => structuredClone(value);
const hash = value => crypto.createHash('sha256').update(JSON.stringify(value)).digest('hex');
function whole(value, name = 'quantity') {
  if (!Number.isSafeInteger(value) || value < 0) throw new RangeError(`Invalid activity ${name}`);
  return value;
}
function idOf(value) {
  if (typeof value !== 'string' || !/^[a-zA-Z0-9_:-]{1,150}$/.test(value)) throw new TypeError('Invalid activity identity');
  return value;
}
const rows = value => Array.isArray(value) ? clone(value) : Object.entries(value || {}).map(([id, qty]) => ({ id, qty }));
const physical = value => rows(value).filter(row => row.id !== 'silver');
const sum = values => values.reduce((n, value) => n + whole(value), 0);
function location(id) {
  idOf(id);
  if (!locations.has(id)) locations.set(id, read(`data/locations/${id}.json`));
  return locations.get(id);
}
function store(world) {
  if (world.activities?.version === 1) return world.activities;
  if (world.activities && Object.keys(world.activities).length) throw new Error('Unsupported world activities state');
  return world.activities = { version: 1, receipts: {}, pending: {}, completions: {}, bases: {}, artifacts: {},
    groups: {}, plots: plots.normalizeCraftingPlotState({}, DATA.economy.plots),
    clanStore: clans.sanitizeClanStore({}), extraIssued: 0, extraBurned: 0,
    monetary: { issued: 0, burned: 0, custody: 0 }, itemCustody: {}, outcomes: [], assumptions: [] };
}
function stockRequest(world, input, premiumBonus = false) {
  return new Map(premium.validateRows(input).filter(row => {
    const item = world.book._catalog?.get(row.id);
    return item && (['weapons', 'armor', 'tools', 'ammo', 'aid'].includes(item.category)
      || item.purpose === 'supply' || premiumBonus && premium.manufacturedItem(world.items.get(row.id)));
  }).map(row => [row.id, row.qty]));
}
function fulfillment(world, source, requested, drawn, agentId, stockRequested = new Map(), stockFulfilled = new Map()) {
  const actual = new Map((drawn.loot || []).map(row => [row.id, row.qty]));
  for (const row of premium.validateRows(requested)) {
    const event = { id: `activity_fulfillment_${world.sequence = (world.sequence || 0) + 1}`, kind: 'fulfillment',
      source, agentId, hour: world.lastPhase?.hour ?? world.hour, at: world.now, itemId: row.id,
      tier: world.items.get(row.id)?.tier || 1, requested: row.qty, fulfilled: actual.get(row.id) || 0,
      stockBacked: (stockRequested.get(row.id) || 0) === row.qty,
      stockRequested: stockRequested.get(row.id) || 0, stockFulfilled: stockFulfilled.get(row.id) || 0 };
    const events = world.events ||= [];
    if (events.length < (world.options?.maxEventsPerHour ?? 50000)) events.push(event);
    else world.eventsDropped = (world.eventsDropped || 0) + 1;
  }
}
function observedAuthoredDraw(world, source, input, options, agentId) {
  const extra = options.lootMultiplier > 1 ? premium.bonusLootRows(input, { ...options,
    namespace: options.namespace || 'authored-loot' }, id => world.items.get(id)) : [];
  const requested = premium.validateRows([...input, ...extra]), stockRequested = stockRequest(world, input);
  for (const [id, qty] of stockRequest(world, extra, true)) stockRequested.set(id, (stockRequested.get(id) || 0) + qty);
  const before = new Map(requested.map(row => [row.id, market.stockCount(world.book, row.id)]));
  const draw = market.drawAuthoredLoot(world.book, world.config, input, options);
  const taken = new Map(requested.map(row => [row.id, before.get(row.id) - market.stockCount(world.book, row.id)]));
  fulfillment(world, source, requested, draw, agentId, stockRequested, taken);
  return draw;
}
function refresh(world) {
  const s = store(world), clanRows = Object.values(s.clanStore.clans || {}).map(row => row.storage || {});
  s.monetary = { issued: s.extraIssued + s.plots.metrics.issued, burned: s.extraBurned + s.plots.metrics.burned,
    transferred: s.plots.metrics.transferred,
    custody: sum(Object.values(s.plots.payouts || {})) + sum(Object.values(s.plots.plots).map(row => row.bid?.amount || 0))
      + sum(clanRows.map(row => row.silver || 0)) };
  const custody = {};
  const add = value => { for (const row of physical(value)) custody[row.id] = whole((custody[row.id] || 0) + whole(row.qty)); };
  for (const list of Object.values(s.pending)) for (const draw of list) add(draw.loot);
  for (const base of Object.values(s.bases)) add(base.inventory);
  for (const stock of clanRows) add(stock);
  s.itemCustody = custody;
}
function canPay(a, cost) {
  return Object.entries(cost).every(([id, qty]) => whole(qty) <= (id === 'silver' ? a.wallet : a.inventory.get(id) || 0));
}
function pay(world, api, a, cost, source) {
  if (!canPay(a, cost)) return false;
  const items = physical(cost);
  if (items.length && api.consumeItems(world, a, items, source)?.ok === false) return false;
  const fee = cost.silver || 0;
  if (fee && api.burn(world, a, fee, { kind: 'issue', id: source, from: 'world-activities' })?.ok === false) return false;
  store(world).extraBurned += fee;
  return true;
}
function grant(world, api, a, drawn) {
  if (!drawn.loot?.length) return;
  const result = api.grantItems(world, a, drawn.loot, { source: null, drawn });
  if (result?.ok === false) (store(world).pending[a.id] ||= []).push(clone(drawn));
}
function walletReward(world, api, a, amount, source, from = 'reward-market') {
  const result = api.credit(world, a, amount, { kind: 'issue', id: source, from });
  if (result?.ok === false) throw new Error('Activity wallet credit rejected');
}
function settlePlots(world, api) {
  const s = store(world);
  plots.settleCraftingPlots(s.plots, DATA.economy.plots, world.now,
    { priceOf: id => world.items.get(id)?.basePrice || 0 });
  // Native server's periodic settlement creates payout liabilities, but does
  // not treat every saved model actor as online or claim all their balances.
  for (const [id, amount] of Object.entries(plotBudget.enabled(world) ? {} : s.plots.payouts || {})) {
    const a = world.agents.get(id); if (!a) continue;
    const paid = plots.takePayout(s.plots, id, amount);
    walletReward(world, api, a, paid, 'plot-payout', 'world-activities');
  }
  refresh(world);
}
function authoredRows(world, raw, tier) {
  const families = world.catalogs.config.families;
  return rows(raw).filter(row => world.items.has(row.id)).map(row => {
    const item = world.items.get(row.id), family = families.find(value => value.id === item.family);
    return family && item.tier === 1 && tier > 1
      ? { ...row, id: (item.materialKind === 'refined' ? family.refined.ids : family.raw.ids)[tier - 1] } : row;
  });
}
function personalReward(world, api, a, event, kind) {
  const s = store(world); let reward, key;
  if (kind === 'quest') {
    const quest = quests.allQuests(DATA.quests).find(row => row.id === event.questId);
    if (!quest) return { ok: false, reason: 'unknown-authored-quest' };
    const outcome = event.outcomeId ? (quest.outcomes || []).find(row => (typeof row === 'string' ? row : row.id) === event.outcomeId) : null;
    if (event.outcomeId && !outcome || quest.outcomes?.length && !outcome) return { ok: false, reason: 'quest-outcome-required' };
    reward = { ...quest.reward, ...(outcome?.reward || {}) }; key = hash(['quest', a.id, quest.id]);
  } else {
    const loc = location(event.locationId), def = (loc.containers || []).find(row => row.id === event.defId);
    if (def?.kind !== 'explorationCache' || def.rewardGate || def.bossLoot || def.publicEventId)
      return { ok: false, reason: 'not-authored-personal-cache' };
    reward = { items: authoredRows(world, def.loot, event.tier || a.tier) };
    key = hash(['cache', a.id, loc.id, def.id]);
  }
  if (s.receipts[key]) return { ok: true, replay: true };
  const items = rows(reward.items || {}).filter(row => world.items.has(row.id));
  const marks = (reward.silver || reward.caps || 0) + sum(items.filter(row => row.id === 'silver').map(row => row.qty));
  const result = market.awardActivity(world.book, world.config, { eventId: key, now: world.now, kind: kind === 'quest' ? 'quest' : 'cache',
    tier: event.tier || a.tier, mode: event.mode || 'pve', baseMarks: marks, baseXp: reward.xp || 0, allowGear: false,
    participants: [{ id: a.id, contribution: 1, marksMultiplier: a.premium ? 1.5 : 1,
      xpMultiplier: a.premium ? 1.5 : 1, lootMultiplier: a.premium ? 1.5 : 1 }] });
  if (result.replay) throw new Error('Native activity receipt without permanent person receipt');
  const draw = observedAuthoredDraw(world, kind, physical(items), { now: world.now, minCondition: 100,
    lootMultiplier: a.premium ? 1.5 : 1, eventId: `${key}:authored`, ownerId: a.id }, a.id);
  walletReward(world, api, a, result.awards[0].marks, kind); grant(world, api, a, draw);
  a.xp = (a.xp || 0) + result.awards[0].xp;
  s.receipts[key] = { at: world.now, agentId: a.id, kind, marks: result.awards[0].marks, drawn: clone(draw) };
  return { ok: true, marks: result.awards[0].marks, items: draw.loot };
}
function completion(world, api, a, event) {
  const s = store(world); let raw, tier = event.tier || a.tier, mode = event.mode || 'pve';
  if (event.kind === 'publicEvent') {
    const template = (DATA.events.events || DATA.events.templates || []).find(row => row.id === event.templateId);
    if (!template) return { ok: false, reason: 'unknown-public-event' };
    raw = rows(template.chest?.loot || []);
  } else {
    const loc = location(event.locationId); mode = event.mode || loc.pvpMode || mode;
    raw = (loc.containers || []).filter(row => row.rewardGate === 'locationClear').flatMap(row => authoredRows(world, row.loot, tier));
    if (!raw.length) return { ok: false, reason: 'no-authored-clearance-chests' };
  }
  const key = hash(['completion', event.kind, event.cycleId || event.id, event.templateId || event.locationId]);
  if (s.receipts[key]) return { ok: true, replay: true };
  const participants = [...new Map((event.participants || [{ agentId: a.id, contribution: 1 }]).map(row => {
    const player = world.agents.get(row.agentId); if (!player) throw new Error('Unknown completion participant');
    if (!Number.isFinite(row.contribution) || row.contribution <= 0) throw new Error('Invalid completion contribution');
    return [player.id, { id: player.id, contribution: row.contribution, lootMultiplier: player.premium ? 1.5 : 1,
      marksMultiplier: player.premium ? 1.5 : 1, xpMultiplier: player.premium ? 1.5 : 1 }];
  })).values()];
  const group = groups.stageGroup(s.groups, world.book, world.config, { eventId: key, now: world.now,
    kind: 'pveContainer', tier, mode, baseMarks: sum(raw.filter(row => row.id === 'silver').map(row => row.qty)),
    participants, premiumLoot: physical(raw), baseXp: 0 }).group;
  for (const award of Object.values(group.awards)) {
    const person = world.agents.get(award.id); groups.commitAward(group, world.book, person.id, world.now);
    const participant = participants.find(row => row.id === person.id), total = participants.reduce((n, row) => n + row.contribution, 0);
    const requested = premium.bonusLootRows(physical(raw), { eventId: key, ownerId: person.id,
      namespace: 'activity-authored', lootMultiplier: participant.lootMultiplier,
      share: participant.contribution / total }, id => world.items.get(id));
    const stockRequested = stockRequest(world, requested, true);
    fulfillment(world, event.kind, requested, award.bonusLoot, person.id, stockRequested,
      new Map((award.bonusLoot?.loot || []).filter(row => stockRequested.has(row.id)).map(row => [row.id, row.qty])));
    walletReward(world, api, person, award.marks, event.kind); grant(world, api, person, award.bonusLoot);
  }
  s.completions[event.id] = { key, rows: physical(raw), claimedBy: '', tier, mode };
  s.receipts[key] = { at: world.now, kind: event.kind };
  return { ok: true, awards: clone(group.awards) };
}
function plotFor(world, event) {
  const s = store(world);
  if (event.plotId) return s.plots.plots[event.plotId];
  const loc = location(event.locationId);
  if (DATA.economy.plots.excludedLocations.includes(loc.id) || ['clanBase', 'personalBase', 'tutorial'].includes(loc.kind) || loc.privateInstance)
    return null;
  if ((loc.cityPlan?.plots || []).some(row => row.id === event.objectId && row.open))
    return plots.ensurePlot(s.plots, DATA.economy.plots, { locationId: loc.id, objectId: event.objectId, station: '' });
  const object = (loc.objects || []).find(row => row.id === event.objectId);
  if (!object) return null;
  const station = object.craftingStation || object.interactive?.station || '';
  if (!DATA.economy.plots.stationCosts[station]) return null;
  return plots.ensurePlot(s.plots, DATA.economy.plots, { locationId: loc.id, objectId: object.id, station: '' });
}
function buildingAction(world, api, a, event) {
  const s = store(world), priceOf = id => world.items.get(id)?.basePrice || 0;
  if (event.kind.startsWith('plot')) {
    const plot = plotFor(world, event); if (!plot) return { ok: false, reason: 'unknown-authored-plot' };
    if (event.kind === 'plotBid') {
      whole(event.amount);
      if (a.wallet < event.amount) return { ok: false, reason: 'unaffordable' };
      const place = () => {
        const result = plots.placePlotBid(s.plots, DATA.economy.plots, plot.id, { characterId: a.id, name: a.id }, event.amount, world.now);
        if (!result.ok) return result;
        if (api.debit(world, a, event.amount, { kind: 'transfer', id: 'plot-escrow', from: 'world-activities' })?.ok === false)
          return { ok: false, reason: 'unaffordable' };
        refresh(world); return result;
      };
      // Open the payer cash boundary before moving money into native escrow,
      // then commit its gross debit before any later reply/backlog credit.
      const result = plotBudget.enabled(world) ? require('./reward-world-budget-operations').run(world, a, 'other-cash', place) : place();
      if (!result.ok) return result;
      if (plotBudget.enabled(world)) {
        refresh(world);
        if (result.refunded) plotBudget.deliverPayout(world,
          { payeeId: result.refunded.characterId, payerId: a.id, trigger: 'outbid-refund' }, api);
      } else settlePlots(world, api);
      return { ok: true, plotId: plot.id, escrow: event.amount };
    }
    if (!plots.leaseActive(plot, world.now) || plot.lessee.characterId !== a.id) return { ok: false, reason: 'plot-ownership' };
    if (event.kind === 'plotFee' && plotBudget.enabled(world))
      return plots.setPlotFee(s.plots, DATA.economy.plots, plot.id, a.id, event.feePct, world.now);
    if (event.kind === 'plotBuild') {
      const cost = plots.stationBuildCost(DATA.economy.plots, event.station);
      if (plot.station || !cost) return { ok: false, reason: 'invalid-station-build' };
      if (!pay(world, api, a, cost, 'station-construction')) return { ok: false, reason: 'unaffordable' };
      Object.assign(plot, { station: event.station, stationOwner: { characterId: a.id, name: a.id }, stationCost: clone(cost) }, building.normalizeBuildingState({}));
      plots.freezeStationRefund(plot, DATA.economy.plots, priceOf, `build:${event.id}`);
      return { ok: true, plotId: plot.id, cost };
    }
    if (event.kind === 'plotUpgrade') {
      const quote = building.previewUpgrade(plot, { scope: 'city', typeId: plot.station, expectedFromTier: event.expectedFromTier });
      if (!quote.ok) return quote;
      const applied = plots.applyStationUpgrade(plot, quote, { paidCost: quote.cost, config: DATA.economy.plots,
        priceOf, generation: `upgrade:${event.id}`, payer: { characterId: a.id, name: a.id } });
      if (!applied.ok) return applied;
      if (!pay(world, api, a, quote.cost, 'station-upgrade')) return { ok: false, reason: 'unaffordable' };
      s.plots.plots[plot.id] = applied.next; return { ok: true, cost: quote.cost, tier: quote.toTier };
    }
    if (event.kind === 'plotDemolish') {
      if (plot.stationOwner?.characterId !== a.id) return { ok: false, reason: 'station-ownership' };
      const refund = plots.stationRefundValue(plot); plots.creditPayout(s.plots, a.id, refund, { kind: 'issued' });
      plot.station = ''; plot.stationOwner = null; plot.stationCost = null; delete plot.stationRefund; delete plot.stationUpgradeRefunds;
      if (!plotBudget.enabled(world)) settlePlots(world, api);
      return { ok: true, refund };
    }
  }
  const base = s.bases[a.id] ||= personal.createPersonalBase(a.id, world.now);
  if (event.kind === 'baseRights') {
    if (base.rights.granted) return { ok: true, replay: true };
    const outcome = DATA.bases.rightsQuest.outcomes.find(row => row.id === event.outcomeId);
    if (!outcome || event.questCompleted !== true) return { ok: false, reason: 'rights-quest-proof-required' };
    if (!pay(world, api, a, outcome.cost, 'base-rights')) return { ok: false, reason: 'unaffordable' };
    base.rights = { granted: true, outcomeId: outcome.id, questId: DATA.bases.rightsQuest.id, grantedAt: world.now };
    return { ok: true, cost: outcome.cost };
  }
  if (!base.rights.granted) return { ok: false, reason: 'no-base-rights' };
  if (event.kind === 'baseUpgrade') {
    if (event.expectedFromTier !== base.tier) return { ok: false, reason: 'stale-tier' };
    const next = DATA.bases.tiers.find(row => row.level === base.tier + 1);
    if (!next) return { ok: false, reason: 'maximum-tier' };
    if (!pay(world, api, a, next.upgradeCost, 'base-upgrade')) return { ok: false, reason: 'unaffordable' };
    base.tier = next.level; return { ok: true, tier: base.tier, cost: next.upgradeCost };
  }
  if (event.kind === 'personalBuild') {
    const placed = construction.placeObject(base, event, DATA.bases, id => id === 'silver' ? a.wallet : a.inventory.get(id) || 0, world.now);
    if (!placed.ok) return placed;
    if (!pay(world, api, a, placed.cost, 'personal-construction')) return { ok: false, reason: 'unaffordable' };
    return { ok: true, objectId: placed.object.id, cost: placed.cost };
  }
  const index = base.objects.findIndex(row => row.id === event.objectId), object = base.objects[index];
  if (!object) return { ok: false, reason: 'unknown-personal-object' };
  const quote = building.previewUpgrade(object, { scope: 'personal', typeId: object.typeId, expectedFromTier: event.expectedFromTier });
  if (!quote.ok) return quote;
  const applied = building.applyUpgrade(object, quote, { scope: 'personal', typeId: object.typeId, paidCost: quote.cost });
  if (!applied.ok) return applied;
  if (!pay(world, api, a, quote.cost, 'personal-upgrade')) return { ok: false, reason: 'unaffordable' };
  base.objects[index] = applied.next; return { ok: true, cost: quote.cost, tier: quote.toTier };
}
function artifactAction(world, api, a, event) {
  const s = store(world), owned = s.artifacts[a.id] ||= {};
  if (event.kind === 'artifactFind') {
    const key = `artifact:${idOf(event.spawnId)}`;
    if (s.receipts[key]) return { ok: true, replay: true };
    const type = DATA.artifacts.types.find(row => row.id === event.typeId);
    if (!type || !Number.isInteger(event.tier) || event.tier < artifacts.baseTierOfType(type) || event.tier > 5)
      return { ok: false, reason: 'invalid-artifact' };
    const record = artifacts.sanitizeArtifactRecords([{ id: event.spawnId, itemId: type.itemId, typeId: type.id,
      tier: event.tier, seed: event.spawnId, ownerCharacterId: a.id, acquiredAt: world.now,
      recordVersion: artifacts.RECORD_VERSION, hot: true, stabilized: false }], DATA.artifacts)[0];
    const count = 1 + premium.bonusQuantity(1, { eventId: key, ownerId: a.id, namespace: 'field-artifact', itemId: type.itemId,
      lootMultiplier: a.premium ? 1.5 : 1 });
    const list = [record];
    if (count > 1) { const id = `premium_${crypto.createHash('sha256').update(`${event.spawnId}:${a.id}`).digest('hex').slice(0, 48)}`; list.push({ ...record, id, seed: id }); }
    for (const item of list) owned[item.id] = item;
    const draw = { loot: [{ id: type.itemId, qty: count }], itemRuntimeRecords: { [type.itemId]: list.map(artifact =>
      ({ id: artifact.id, baseId: type.itemId, artifact })) } };
    market.recordItemFlow(world.book, world.config, { world: draw.loot }, world.now); grant(world, api, a, draw);
    s.receipts[key] = { at: world.now, agentId: a.id }; return { ok: true, recordIds: list.map(row => row.id), items: draw.loot };
  }
  const held = [...(a.conditions?.values() || [])].flatMap(lots => lots.flatMap(lot => lot.record ? [lot.record] : lot.records || []))
    .find(row => row.artifact?.id === event.recordId);
  const record = held?.artifact;
  if (!record || !(a.inventory.get(record.itemId) > 0)) return { ok: false, reason: 'artifact-not-held' };
  if (record.stabilized && record.revealed) return { ok: false, reason: 'already-stabilized' };
  const cost = artifacts.stabilizationCost(record, DATA.artifacts);
  if (!pay(world, api, a, { silver: cost.silver, ...Object.fromEntries(cost.items.map(row => [row.id, row.qty])) }, 'artifact-stabilization'))
    return { ok: false, reason: 'unaffordable' };
  artifacts.stabilizeRecord(record);
  owned[record.id] = clone(record);
  for (const lot of a.conditions?.get(record.itemId) || []) for (const held of lot.record ? [lot.record] : lot.records || [])
    if (held.artifact?.id === record.id) held.artifact = clone(record);
  return { ok: true, cost };
}
function clanAction(world, api, a, event) {
  const s = store(world), context = clanBenefits.ownedClanBaseContext(s.clanStore, DATA.clans, event.clanId);
  if (!context || !context.clan.members?.[a.id]) return { ok: false, reason: 'clan-ownership' };
  if (context.profile.benefit?.weeklySine) return { ok: false, reason: 'clan-sin-custody-unmodeled' };
  let grantRows;
  if (event.kind === 'clanUpkeep') {
    if (!pay(world, api, a, context.profile.upkeep || {}, 'clan-upkeep')) return { ok: false, reason: 'unaffordable' };
    context.runtime.lastUpkeepAt = world.now;
    grantRows = clanBenefits.claimWeeklyBaseGrant(s.clanStore, DATA.clans, context.clan.id, world.now).grant || {};
  } else {
    const order = clanBenefits.benefitOrdersForProfile(context.profile, context.runtime, world.now).find(row => row.id === event.orderId);
    if (!order?.ready) return { ok: false, reason: 'clan-order-unavailable' };
    if (!pay(world, api, a, order.cost, 'clan-order-input')) return { ok: false, reason: 'unaffordable' };
    grantRows = order.reward; for (const [id, qty] of Object.entries(grantRows)) context.clan.storage[id] = (context.clan.storage[id] || 0) + qty;
    clanBenefits.markBenefitOrderCompleted(context.runtime, order, world.now);
  }
  s.extraIssued += grantRows.silver || 0;
  market.recordItemFlow(world.book, world.config, { world: physical(grantRows) }, world.now);
  return { ok: true, grant: grantRows, custody: 'clan-storage' };
}
function perform(world, api, event) {
  const s = store(world), a = world.agents.get(event.agentId);
  if (!a) return { ok: false, reason: 'unknown-agent' };
  const token = `event:${idOf(event.id)}`;
  if (event.kind !== 'plotPayout' && s.receipts[token]) return { ok: true, replay: true };
  let result;
  if (event.kind === 'plotPayout' && plotBudget.enabled(world)) {
    if (!world.phaseState?.activeIds?.includes(a.id) || a.active !== true || a.dead || !(a.hp > 0))
      return { ok: false, reason: 'plot-payout-caller-unavailable' };
    if (!require('./reward-world-station-plots').budgetLocation(world, event.locationId))
      return { ok: false, reason: 'plot-payout-location-unconfirmed' };
    result = { ok: true };
  } else if (['quest', 'cache'].includes(event.kind)) result = personalReward(world, api, a, event, event.kind);
  else if (['publicEvent', 'lab'].includes(event.kind)) result = completion(world, api, a, event);
  else if (event.kind === 'completionClaim') {
    const completion = s.completions[event.completionId];
    if (!completion || completion.claimedBy) return { ok: false, reason: 'completion-chest-unavailable' };
    const draw = observedAuthoredDraw(world, 'completion-chest', completion.rows, { now: world.now, minCondition: 100 }, a.id);
    grant(world, api, a, draw); completion.claimedBy = a.id; result = { ok: true, items: draw.loot };
  } else if (['baseRights', 'baseUpgrade', 'personalBuild', 'personalUpgrade', 'plotBid', 'plotBuild', 'plotUpgrade', 'plotDemolish'].includes(event.kind) || event.kind === 'plotFee' && plotBudget.enabled(world))
    result = buildingAction(world, api, a, event);
  else if (['artifactFind', 'artifactStabilize'].includes(event.kind)) result = artifactAction(world, api, a, event);
  else if (['clanUpkeep', 'clanOrder'].includes(event.kind)) result = clanAction(world, api, a, event);
  else if (event.kind === 'medic') {
    const health = event.observedState || a;
    if (!Number.isFinite(health.hp) || health.hp <= 0 || !Number.isFinite(health.maxHp) || health.maxHp <= 0)
      return { ok: false, reason: 'missing-health-state' };
    const missing = Math.max(0, Math.round(health.maxHp - health.hp));
    const injuryCount = Object.keys(serviceContext.sanitizeInjuries(health.injuries)).length;
    const cost = event.action === 'heal' ? missing > 0 ? Math.max(5, Math.ceil(missing * MEDIC_PER_HP)) : 0
      : event.action === 'cure' ? injuryCount * MEDIC_INJURY : 0;
    if (!cost) return { ok: false, reason: 'service-not-required' };
    if (!pay(world, api, a, { silver: cost }, 'medic')) return { ok: false, reason: 'unaffordable' };
    if (event.action === 'heal') a.hp = health.maxHp; else a.injuries = {};
    result = { ok: true, cost };
  } else if (event.kind === 'cook') {
    const recipe = [...world.recipes.values()].find(row => row.id === event.recipeId);
    if (!recipe || world.items.get(recipe.output.id)?.culinaryRole !== 'meal') return { ok: false, reason: 'not-cooking-recipe' };
    if (typeof api.craft !== 'function') return { ok: false, reason: 'native-craft-adapter-missing' };
    result = api.craft(world, a, recipe.output.id, { batches: 1, focus: event.focus === true });
  } else if (event.kind === 'foodUse') {
    if (!(a.inventory.get(event.itemId) > 0)) return { ok: false, reason: 'food-not-held' };
    const trial = clone({ hp: a.hp, maxHp: a.maxHp, foodBuff: a.foodBuff, dead: a.dead });
    result = culinary.consumeMeal(world.catalogs.culinaryConfig, trial, event.itemId, { now: world.now, maxHp: a.maxHp });
    if (result.ok && api.consumeItems(world, a, [{ id: event.itemId, qty: 1 }], 'food-use')?.ok !== false) Object.assign(a, trial);
    else if (result.ok) result = { ok: false, reason: 'food-consumption-rejected' };
  } else if (event.kind === 'claimPending') {
    const pending = s.pending[a.id] || []; delete s.pending[a.id];
    for (const draw of pending) grant(world, api, a, draw);
    result = { ok: true, remaining: s.pending[a.id]?.length || 0 };
  } else return { ok: false, reason: 'unmodeled-activity-kind' };
  if (result?.ok !== false && plotBudget.enabled(world) && plotBudget.isSupportedActivity(event.kind)) {
    refresh(world);
    const delivered = plotBudget.deliverPayout(world, { payeeId: a.id, payerId: a.id, trigger: 'plot-reply' }, api);
    if (event.kind === 'plotPayout') result = { ...result, amount: delivered.amount };
  }
  // State-style delivery drains authoritative pending custody. It needs no
  // permanent receipt that could suppress a later genuinely accrued backlog.
  if (result?.ok !== false && event.kind !== 'plotPayout') s.receipts[token] = { at: world.now, agentId: a.id, kind: event.kind };
  refresh(world); return result;
}
// Targeted financial primitives: no implicit all-plot settlement or all-owner
// claim. A full production state request also ticks leases before its reply;
// geography/socket permission and the frequency of requests are not modeled.
function performPlotAction(world, api, event) {
  if (!plotBudget.enabled(world) || !['plotBid', 'plotPayout', 'plotDemolish'].includes(event?.kind))
    return { ok: false, reason: 'unsupported-targeted-plot-action' };
  const actor = world.agents.get(event.agentId);
  if (!actor || actor.active !== true || !world.phaseState?.activeIds?.includes(actor.id) || actor.dead || !(actor.hp > 0))
    return { ok: false, reason: 'plot-payout-caller-unavailable' };
  if (typeof api.transaction !== 'function') throw new TypeError('Targeted plot action requires atomic transaction');
  return api.transaction(world, draft => plotBudget.runActivity(draft, { kind: event.kind, event }, () => perform(draft, api, event)));
}
function claimPlotPayout(world, api, owner, { id, locationId } = {}) {
  const actor = world.agents.get(typeof owner === 'string' ? owner : owner?.id);
  if (!actor) return { ok: false, reason: 'unknown-agent' };
  return performPlotAction(world, api, { id, kind: 'plotPayout', agentId: actor.id, locationId });
}
function applyHour(world, api, scenario = {}) {
  if (!plotBudget.enabled(world) && world.options?.budgetMode === 'native') require('./reward-world-budget')
    .invalidateScope(world, 'additional-activity-cost-adapters-unconfirmed');
  if (plotBudget.enabled(world)) plotBudget.validateOptions(world);
  if (typeof api.transaction !== 'function') throw new TypeError('World activities require the atomic core transaction API');
  const input = scenario.worldActivities || {}, hour = input.hourIndex ?? world.lastPhase?.hour ?? world.hour;
  store(world);
  if (plotBudget.enabled(world) && (input.openingClanStore || (input.events || []).some(event => event.hour === hour && !plotBudget.isSupportedActivity(event.kind))))
    require('./reward-world-budget').invalidateScope(world, 'additional-activity-cost-adapters-unconfirmed');
  if (input.openingClanStore && !store(world).openingClanStoreApplied) {
    if (world.hour > 1) throw new Error('Clan ownership must be an explicit opening endowment');
    const opening = clans.sanitizeClanStore(clone(input.openingClanStore)); clans.ensureBaseStates(opening, DATA.clans);
    if (Object.values(opening.clans).some(row => Object.values(row.storage || {}).some(qty => qty > 0)))
      throw new Error('Opening clan goods require core opening custody, not a free activities injection');
    store(world).clanStore = opening;
    store(world).openingClanStoreApplied = true;
  }
  refresh(world);
  const settled = api.transaction(world, draft => plotBudget.runActivity(draft, { kind: 'settlement' }, () => { settlePlots(draft, api); return { ok: true }; }));
  if (settled?.ok === false) throw new Error('Native plot settlement failed');
  const outcomes = [];
  for (const event of input.events || []) if (event.hour === hour) {
    let result;
    try { result = api.transaction(world, draft => plotBudget.enabled(draft) && plotBudget.isSupportedActivity(event.kind)
      ? plotBudget.runActivity(draft, { kind: event.kind, event }, () => perform(draft, api, event))
      : perform(draft, api, event)); }
    catch (error) { result = { ok: false, reason: 'rejected', error: error.message }; }
    const outcome = { id: event.id, agentId: event.agentId, kind: event.kind, hour, ...result };
    store(world).outcomes.push(outcome); outcomes.push(outcome);
  }
  store(world).assumptions = ['Only explicit schedule events create activity opportunities; no inferred event/injury frequencies.',
    'Quest/objective, encounter/clearance, anomaly discovery and clan acquisition are scenario completion/endowment assumptions, not simulated gameplay.',
    'Cooking uses core native crafting gates/time; buildings and services pay real held materials and money.',
    'Core grantItems currently has no carry/slot/geographic simulation; failed delivery is retained as pending physical custody.',
    'Shared completion base chests draw only on explicit completionClaim, without opener premium.',
    'No maintenanceFeePct is charged: current production exposes this field only as metadata.'];
  refresh(world); return { hour, applied: outcomes.filter(row => row.ok !== false && !row.replay).length,
    rejected: outcomes.filter(row => row.ok === false).length, events: outcomes, outcomes, coverage: coverage() };
}
function coverage() {
  return { version: 1, native: ['reward-market award/draw/finite stock/premium', 'activity-reward-groups contribution/frozen awards',
    'authored quest outcomes and personal cache rows', 'crafting-plots bids/rent/refunds/fixed material valuation',
    'base-construction placement and building-tiers sequential paid upgrades', 'artifact records/stabilization prices',
    'culinary consumeMeal; cooking delegated to core craft adapter', 'clan native weekly grants/order cooldowns/held storage'],
  missing: ['quest objectives/combat and completion frequencies', 'world-task dynamic generation', 'boss fight and vault activation',
    'individual carry/slots/geographic access and travel', 'clan siege/acquisition and weekly sin account custody',
    'medic scene/permission/AP and injury generation', 'personal base jobs/resident speed/input effects',
    'building ownership conversion, legacy price migration and every-server-action coverage'],
  accounting: { money: 'activities.monetary issued/burned/transferred/custody summed once; reward book counters retained separately',
    items: 'activities.itemCustody summed once; paid receipt/draw proofs and undrawn templates excluded' } };
}
function snapshot(world) { refresh(world); return clone(store(world)); }
function restart(world, raw) {
  if (raw?.version !== 1) throw new Error('Unsupported world activities snapshot');
  world.activities = clone(raw);
  world.activities.plots = plots.normalizeCraftingPlotState(raw.plots, DATA.economy.plots);
  world.activities.clanStore = clans.sanitizeClanStore(raw.clanStore);
  clans.ensureBaseStates(world.activities.clanStore, DATA.clans); refresh(world); return world.activities;
}
module.exports = { applyHour, coverage, snapshot, restart, performPlotAction, claimPlotPayout };
