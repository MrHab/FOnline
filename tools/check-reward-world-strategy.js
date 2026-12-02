#!/usr/bin/env node
'use strict';

const assert = require('node:assert/strict');
const core = require('./reward-world-model');
const sources = require('./reward-world-sources');
const reward = require('../src/server/reward-market');
const gathering = require('../src/server/gathering');
const clone = value => structuredClone(value);
const stable = world => JSON.stringify(core.snapshot(world));
const itemAt = (group, tier) => [...core.items.values()].find(row => row.tierGroup === group && row.tier === tier).id;
const qty = (a, id) => a.inventory.get(id) || 0;
function fixture(agent = {}, options = {}) {
  const world = core.createWorld({ sourceMode: 'authored', resourceLocationIds: [], seedProfile: 'none',
    agents: [{ id: 'owner', role: 'producer', tier: 1, premium: false, wallet: 10000,
      inventory: [], ...agent }], ...options });
  for (const a of world.agents.values()) a.timeRemainingMs = core.HOUR;
  return world;
}
function node(world, id, mode = 'pve') {
  const item = core.items.get(id), family = core.catalogs.config.families.find(row => row.raw.ids.includes(id));
  const charges = gathering.nodeCharges(core.catalogs.config, item.tier);
  const row = { id: `focused_${id}`, itemId: id, tier: item.tier, type: family.resourceType,
    toolId: family.harvestTool === 'ore' ? 'pickaxe' : family.harvestTool,
    locationId: 'focused-gather-state', mode, charges, maxCharges: charges, respawnMs: core.runtime.resourceRespawnMs };
  world.resources = [row]; return row;
}
function demand(world, id, n = 100) {
  reward.noteDemand(world.book, world.config, id, n, world.now);
  reward.maintenanceProcurement(world.book, world.config, key => core.items.get(key)?.basePrice || 0, world.now);
  assert(reward.availableOrder(world.book, world.config, id, core.items.get(id).basePrice).qty > 0,
    `${id}: fixture needs actual backed native demand`);
}
function heldRecords(world, id) {
  const records = [];
  for (const a of world.agents.values()) for (const lot of a.conditions.get(id) || []) if (lot.record) records.push(lot.record);
  for (const lot of world.book.stock[id] || []) if (lot.record) records.push(lot.record);
  for (const order of Object.values(world.auction.orders)) if (order.itemId === id) records.push(...(order.records || []));
  for (const shelf of Object.values(world.auction.shelves)) for (const row of shelf.items || [])
    if (row.itemId === id) records.push(...(row.records || []));
  return records;
}

// Authored worlds opt into the repaired policy; the original strategy remains
// an explicit, persistent comparison mode rather than a hidden price retune.
{
  const maintained = fixture(), baseline = fixture({}, { strategyMode: 'baseline' });
  assert.equal(maintained.options.strategyMode, 'maintained');
  assert.equal(baseline.options.strategyMode, 'baseline');
  assert.equal(core.restart(baseline).options.strategyMode, 'baseline');
  assert.equal(core.restart(maintained).options.strategyMode, 'maintained');
}

// Protect the pinned actual weapon independently of FIFO lot order. Repair
// and sale must choose the same spare record, including its loaded/mod data.
{
  const nativeTemplate = { baseId: 'pistol', loaded: 0, ammoType: 'ammo9', weaponMods: { fixture: { exact: true } } };
  const opening = { id: 'pistol', qty: 1, condition: 55, records: [nativeTemplate] };
  const before = clone(opening);
  const w = fixture({}, { agents: ['first', 'second'].map(id => ({ id, role: 'hunter', tier: 1,
    premium: false, wallet: 6, inventory: [opening] })) });
  assert.deepEqual(opening, before, 'Opening adapter mutated its native template');
  const ids = [];
  for (const a of w.agents.values()) {
    const lot = a.conditions.get('pistol')[0];
    assert.equal(lot.c, 55); assert.equal(lot.record.condition, 55);
    assert.equal(lot.record.loaded, 0); assert.equal(lot.record.ammoType, 'ammo9');
    assert.deepEqual(lot.record.weaponMods, nativeTemplate.weaponMods);
    assert.equal(a.personalKit.weapon.runtimeId, lot.record.id);
    ids.push(lot.record.id);
  }
  assert.equal(new Set(ids).size, 2, 'Native base-key templates became shared runtime IDs');
  assert.deepEqual(core.snapshot(core.restart(w)), core.snapshot(w)); core.conservation(w);
}

for (const reverse of [false, true]) {
  let w = fixture({ inventory: [{ id: 'pistol', qty: 2 }] });
  let a = w.agents.get('owner');
  const [active, spare] = a.conditions.get('pistol');
  active.c = active.record.condition = 55;
  spare.c = spare.record.condition = 72;
  active.record.loaded = 7; active.record.weaponMods = { pin: { exact: 'active' } };
  spare.record.loaded = 3; spare.record.weaponMods = { pin: { exact: 'spare' } };
  const activeId = active.record.id, spareId = spare.record.id;
  assert.equal(a.personalKit.weapon.runtimeId, activeId);
  if (reverse) a.conditions.get('pistol').reverse();
  const beforeQuote = stable(w), surplus = core.personalSurplus(w, a, 'pistol');
  assert.equal(stable(w), beforeQuote, 'Surplus selection changed a native owner/book/RNG');
  assert.equal(surplus.qty, 1); assert.equal(surplus.lots[0].record.id, spareId);
  const repairCost = core.runtime.repairPrice('pistol', 72, a.profile), wallet = a.wallet;
  assert(repairCost > 0);
  assert(core.repair(w, a, 'pistol', { surplus: true }).ok);
  assert.equal(a.wallet, wallet - repairCost);
  assert.equal(active.c, 55); assert.equal(active.record.condition, 55);
  assert.equal(spare.c, 100); assert.equal(spare.record.loaded, 3);
  assert.equal(w.cash.externalBurned, repairCost);
  demand(w, 'pistol'); core.liquidateSpare(w, a);
  assert.equal(qty(a, 'pistol'), 1);
  assert.equal(a.conditions.get('pistol')[0].record.id, activeId);
  assert.equal(a.conditions.get('pistol')[0].c, 55);
  const transferred = heldRecords(w, 'pistol').find(record => record.id === spareId);
  assert(transferred); assert.equal(transferred.condition, 100); assert.equal(transferred.loaded, 3);
  assert.deepEqual(transferred.weaponMods, { pin: { exact: 'spare' } });
  const after = stable(w); core.liquidateSpare(w, a); assert.equal(stable(w), after, 'Repeat liquidation touched the retained weapon');
  w = core.restart(w); a = w.agents.get('owner');
  assert.equal(a.personalKit.weapon.runtimeId, activeId);
  assert.equal(core.personalSurplus(w, a, 'pistol').qty, 0);
  core.conservation(w);
}

// A whole first spare must not hide the next worn spare or cause the repair
// loop to repeatedly select a zero-cost100% item.
{
  const w = fixture({ inventory: [{ id: 'pistol', qty: 3 }] }), a = w.agents.get('owner');
  const [active, whole, worn] = a.conditions.get('pistol');
  active.c = active.record.condition = 55; worn.c = worn.record.condition = 72;
  const activeBefore = clone(active), wholeBefore = clone(whole), wallet = a.wallet;
  const cost = core.runtime.repairPrice('pistol', 72, a.profile);
  assert(core.repair(w, a, 'pistol', { surplus: true }).ok);
  assert.equal(worn.c, 100); assert.equal(worn.record.condition, 100);
  assert.deepEqual(active, activeBefore); assert.deepEqual(whole, wholeBefore);
  assert.equal(a.wallet, wallet - cost); assert.equal(w.cash.externalBurned, cost);
  core.conservation(w);
}

// Autonomous production repairs/sells its selected spare, never the pin.
{
  const w = fixture({ inventory: [{ id: 'pistol', qty: 2 }] }), a = w.agents.get('owner');
  const [active, spare] = a.conditions.get('pistol');
  active.c = active.record.condition = 55; spare.c = spare.record.condition = 72;
  const activeId = active.record.id, spareId = spare.record.id;
  const expectedRepair = core.runtime.repairPrice('pistol', 72, a.profile), wallet = a.wallet;
  a.conditions.get('pistol').reverse(); demand(w, 'pistol');
  const sold = core.actProducer(w, a); assert(sold.ok);
  assert.equal(a.wallet, wallet - expectedRepair + sold.paid);
  assert.equal(w.cash.externalBurned, expectedRepair);
  assert.equal(qty(a, 'pistol'), 1); assert.equal(a.conditions.get('pistol')[0].record.id, activeId);
  assert.equal(a.conditions.get('pistol')[0].c, 55);
  assert(heldRecords(w, 'pistol').some(record => record.id === spareId && record.condition === 100));
  core.conservation(w);
}

// A failed selected-spare repair cannot heal the pin or mutate its owner.
// No production offer may take the sole personal gathering implement.
{
  const w = fixture({ wallet: 0, inventory: [{ id: 'pistol', qty: 2 }] });
  const a = w.agents.get('owner'), lots = a.conditions.get('pistol');
  lots[0].c = lots[0].record.condition = 55; lots[1].c = lots[1].record.condition = 72;
  const before = stable(w); assert.equal(core.repair(w, a, 'pistol', { surplus: true }).ok, false);
  assert.equal(stable(w), before);
}
{
  const pickaxe = itemAt('pickaxe', 1);
  const w = fixture({ inventory: [{ id: pickaxe, qty: 1 }, { id: 'leather', qty: 1 }, { id: 'boots', qty: 1 }] });
  const a = w.agents.get('owner'); demand(w, pickaxe);
  const before = { wallet: a.wallet, kit: clone(a.personalKit), inventory: [...a.inventory] };
  core.actProducer(w, a);
  assert.equal(qty(a, pickaxe), 1); assert.equal(qty(a, 'leather'), 1); assert.equal(qty(a, 'boots'), 1);
  assert.deepEqual(a.personalKit, before.kit);
  assert.equal(reward.stockCount(w.book, pickaxe), 0);
  assert.equal(a.wallet, before.wallet, 'Unavailable production sold or repaired the sole personal tool');
  core.conservation(w);
  const baseline = fixture({ inventory: [{ id: pickaxe, qty: 1 }] }, { strategyMode: 'baseline' });
  demand(baseline, pickaxe); assert(core.actProducer(baseline, baseline.agents.get('owner')).ok);
  assert.equal(qty(baseline.agents.get('owner'), pickaxe), 0,
    'Baseline must retain the former sole-tool sale so paired runs isolate the strategy change');
  assert.equal(reward.stockCount(baseline.book, pickaxe), 1); core.conservation(baseline);
}

// T(N-1) tools unlock T(N) gathering without helping, wear or a repair bill.
// Even an equal-tier worn tool is usable natively with reduced bonus: lack of
// cash must not become a fabricated gathering prohibition or a free heal.
for (const lowerTier of [true, false]) {
  const toolId = itemAt('pickaxe', lowerTier ? 4 : 5);
  const w = fixture({ tier: 5, wallet: 0, inventory: [{ id: toolId, qty: 1 }] });
  const a = w.agents.get('owner'), lot = a.conditions.get(toolId)[0]; lot.c = 1;
  const resource = node(w, 'oreT5', 'pvpBlack'), wallet = a.wallet;
  const result = core.obtain(w, a, 'oreT5', 1); assert(result.ok);
  assert.equal(a.wallet, wallet); assert.equal(w.cash.externalBurned, 0); assert.equal(lot.c, 1);
  assert.equal(resource.charges, resource.maxCharges - 1);
  assert.equal(result.milliseconds ?? a.workedMs,
    gathering.gatherCycleMs(core.catalogs.config, 5, lowerTier ? 4 : 5));
  assert(qty(a, 'oreT5') > 0); core.conservation(w);
}
{
  const toolId = itemAt('pickaxe', 5), w = fixture({ tier: 5, inventory: [{ id: toolId, qty: 1 }] });
  const a = w.agents.get('owner'), lot = a.conditions.get(toolId)[0]; lot.c = 1;
  node(w, 'oreT5', 'pvpBlack');
  const cost = core.runtime.repairPrice(toolId, 1, a.profile), wallet = a.wallet, time = a.timeRemainingMs;
  assert(core.obtain(w, a, 'oreT5', 1).ok);
  assert.equal(a.wallet, wallet - cost); assert.equal(w.cash.externalBurned, cost);
  assert(lot.c > 1 && lot.c < 100, 'Repaired tool must still receive native wear from the actual cycle');
  assert(a.timeRemainingMs < time); assert(qty(a, 'oreT5') > 0); core.conservation(w);
  const b = fixture({ tier: 5, inventory: [{ id: toolId, qty: 1 }] }, { strategyMode: 'baseline' });
  b.agents.get('owner').conditions.get(toolId)[0].c = 1; node(b, 'oreT5');
  assert.equal(core.gather(b, 'owner', 'oreT5').reason, 'personal-tool-broken');
}

// A high-tier owner may need a lower-tier hide ingredient in a recursive
// recipe. Enemy, reward and carcass tier/mode follow that actual target; the
// owner's progression, weapon pin and native ammunition cost remain personal.
{
  const weapon = itemAt('pistol', 5);
  const w = fixture({ tier: 5, inventory: [{ id: weapon, qty: 1 }, { id: 'ammo9', qty: 100 },
    { id: 'medkit', qty: 2 }, { id: 'repairKit', qty: 2 }] });
  const a = w.agents.get('owner'), identity = clone(a.personalKit), offer = sources.findHideHunt(w, a, 'hide');
  assert(offer && offer.tier === 1 && offer.mode === 'pve');
  const route = core.runtime.route(offer.species, 1, offer.mode, weapon), before = stable(w);
  sources.findHideHunt(w, a, 'hide'); assert.equal(stable(w), before, 'Target selection changed RNG/clock/custody');
  assert(core.obtain(w, a, 'hide', 1).ok);
  assert.equal(a.tier, 5); assert.deepEqual(a.personalKit, identity); assert.equal(a.huntHead, 1);
  assert.equal(w.book.itemFlows.byItem.ammo9.consumed, route.shotsPerKill);
  assert.equal(w.book.itemFlows.byItem.medkit.consumed, 1);
  assert.equal(qty(a, 'ammo9'), 100 - route.shotsPerKill);
  assert(qty(a, 'hide') > 0); assert.equal(qty(a, 'hideT5'), 0);
  const carcass = w.resources.find(row => row.expiresAt);
  assert.equal(carcass.itemId, 'hide'); assert.equal(carcass.mode, offer.mode);
  assert.equal(w.events.find(row => row.kind === 'hunt').tier, 1);
  assert.equal(w.events.find(row => row.kind === 'gather').mode, offer.mode);
  assert(a.workedMs >= Math.ceil(core.HOUR / w.options.killsPerHour) + gathering.gatherCycleMs(core.catalogs.config, 1, 0));
  const completed = stable(w);
  assert(core.hunt(w, a, { eventId: a.lastHunt.eventId, tier: 1, mode: offer.mode }).replay);
  assert.equal(stable(w), completed, 'Retry consumed another cartridge or generated another carcass');
  core.conservation(w);
}
for (const inventory of [[], [{ id: 'pistol', qty: 1 }, { id: 'ammo9', qty: 10 }]]) {
  const w = fixture({ wallet: 0, inventory }), a = w.agents.get('owner');
  const before = { wallet: a.wallet, inventory: [...a.inventory], conditions: clone([...a.conditions]),
    workedMs: a.workedMs, time: a.timeRemainingMs, metrics: clone(w.book.metrics), resources: clone(w.resources) };
  assert.equal(core.obtain(w, a, 'hide', 1).ok, false);
  assert.deepEqual({ wallet: a.wallet, inventory: [...a.inventory], conditions: [...a.conditions],
    workedMs: a.workedMs, time: a.timeRemainingMs, metrics: w.book.metrics, resources: w.resources }, before,
  'Unavailable targeted hunt charged cash, ammo, healing, time or weapon wear');
  assert.equal(a.huntHead, 0); core.conservation(w);
}

// An actual autonomous producer pauses during the paid hunt, persists the
// target and pin, and resumes exactly once after a JSON restart.
{
  const w = fixture({ tier: 5, inventory: [{ id: itemAt('pistol', 5), qty: 1 }, { id: 'ammo9', qty: 100 },
    { id: 'medkit', qty: 2 }, { id: 'repairKit', qty: 2 }] }, { maxActionsPerHour: 4 });
  demand(w, 'tannedHide');
  assert.equal(core.step(w, { maxEvents: 1 }).complete, false);
  const pending = w.pendingActions.owner;
  assert.equal(pending.kind, 'hunt'); assert.equal(pending.args.tier, 1);
  assert.equal(pending.args.mode, 'pve'); assert.equal(w.agents.get('owner').tier, 5);
  assert.equal(w.agents.get('owner').huntHead, 0); assert.equal(qty(w.agents.get('owner'), 'hide'), 0);
  const restored = core.restart(w); assert.deepEqual(core.snapshot(restored), core.snapshot(w));
  core.step(w); core.step(restored); assert.deepEqual(core.snapshot(restored), core.snapshot(w));
  assert(w.agents.get('owner').huntHead > 0); assert(w.events.some(row => row.kind === 'gather' && row.itemId === 'hide'));
  assert.equal(w.agents.get('owner').tier, 5);
  assert.equal(w.agents.get('owner').personalKit.weapon.itemId, itemAt('pistol', 5));
  assert.equal(Object.keys(w.pendingActions).length, 0);
  core.conservation(w); core.conservation(restored);
}

console.log(JSON.stringify({ ok: true, check: 'reward-world-strategy',
  scope: ['persisted personal kit IDs', 'selected surplus repair/sale', 'native lower-tier and worn-tool gathering',
    'paid tool maintenance', 'target-tier hide hunt costs/carcass', 'failed preflight atomicity', 'pending JSON restart parity'],
  boundaries: ['No geography/spawn population claim', 'No extra game coefficients, currency, items or time'] }));
