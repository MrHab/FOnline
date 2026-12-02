'use strict';

// Supply evidence is derived from native cumulative item flows and completed
// actions. Missing actions and retained opening gifts are never replenishment.
const assert = require('node:assert/strict');
const TRACKED = ['ammo9', 'medkit', 'repairKit', 'culinaryHerbs', 'fiber', 'metalBar', 'chemicals', 'medicine',
  'electronics', 'weaponParts', 'ore', 'wood', 'oil'];
const FIELDS = ['opening', 'world', 'crafted', 'recycled', 'consumed', 'destroyed', 'systemConsumed'];
const copy = value => structuredClone(value);
const sum = values => values.reduce((total, n) => total + n, 0);

function flows(world) {
  return Object.fromEntries(TRACKED.map(id => [id, Object.fromEntries(FIELDS.map(key =>
    [key, world.book.itemFlows.byItem[id]?.[key] || 0]))]));
}
function hunts(world) { return Object.fromEntries([...world.agents.values()].map(a => [a.id, a.huntHead])); }
function begin(world) {
  return { version: 1, atHour: world.hour, previous: { flows: flows(world), hunts: hunts(world) },
    firstHourBeyondOpening: {}, hourly: [], procurement: {}, eventsComplete: true };
}
function observe(world, state) {
  assert.equal(world.hour, state.atHour + 1, 'Supply observation requires each completed hour once');
  const current = flows(world), heads = hunts(world), completed = {};
  for (const [id, n] of Object.entries(heads)) {
    const delta = n - (state.previous.hunts[id] || 0); assert.ok(delta >= 0, 'Completed kills regressed');
    if (delta) completed[id] = delta;
  }
  const items = {};
  for (const [id, row] of Object.entries(current)) {
    items[id] = Object.fromEntries(FIELDS.map(key => {
      const delta = row[key] - state.previous.flows[id][key]; assert.ok(delta >= 0, 'Native item counter regressed');
      return [key, delta];
    }));
    if (row.consumed > row.opening && state.firstHourBeyondOpening[id] === undefined)
      state.firstHourBeyondOpening[id] = world.hour;
  }
  state.eventsComplete &&= !world.eventsDropped;
  for (const event of world.events) if (event.kind === 'procurement') {
    const row = state.procurement[event.itemId] ||= { units: 0, marks: 0 };
    row.units += event.qty; row.marks += event.paid;
  }
  state.hourly.push({ hour: world.hour, completedHunts: sum(Object.values(completed)),
    huntingOwners: Object.keys(completed).length, items });
  state.previous = { flows: current, hunts: heads }; state.atHour = world.hour;
  return state;
}
function summarize(world, state) {
  const current = flows(world), items = {};
  for (const [id, row] of Object.entries(current)) items[id] = { ...row,
    consumedBeyondAllOpeningUnits: Math.max(0, row.consumed - row.opening),
    firstHourBeyondOpening: state.firstHourBeyondOpening[id] ?? null,
    meaning: 'Opening includes every initial market and personal unit. Consumed beyond opening proves new supply was used; crafted counts alone do not prove continued hunting.' };
  const tiers = {};
  for (let tier = 1; tier <= 5; tier++) {
    const gear = [...world.items.values()].filter(item => item.tier === tier && ['weapons', 'armor'].includes(item.category));
    const byItem = Object.fromEntries(gear.map(item => {
      const native = world.book.itemFlows.byItem[item.id] || {};
      const personalInventoryByRole = {};
      for (const a of world.agents.values()) personalInventoryByRole[a.role] = (personalInventoryByRole[a.role] || 0) + (a.inventory.get(item.id) || 0);
      return [item.id, { opening: native.opening || 0, crafted: native.crafted || 0,
        recycled: native.recycled || 0, procurementUnits: state.procurement[item.id]?.units || 0,
        procurementMarks: state.procurement[item.id]?.marks || 0, personalInventoryByRole }];
    }));
    tiers[tier] = { craftedGearUnits: sum(Object.values(byItem).map(row => row.crafted)),
      craftedGearProducts: Object.values(byItem).filter(row => row.crafted > 0).length,
      procurementUnits: sum(Object.values(byItem).map(row => row.procurementUnits)), byItem };
  }
  const materialFamilies = Object.fromEntries((world.catalogs.config.families || []).map(family => [family.id,
    Object.fromEntries([1, 2, 3, 4, 5].map(tier => [tier,
      Object.fromEntries(['raw', 'refined'].map(stage => {
        const id = family[stage].ids[tier - 1], native = world.book.itemFlows.byItem[id] || {};
        const row = Object.fromEntries(FIELDS.map(key => [key, native[key] || 0]));
        return [stage, { id, ...row, consumedBeyondAllOpeningUnits: Math.max(0, row.consumed - row.opening) }];
      }))]))]));
  return { sourceMode: world.options.sourceMode, initialMarketProfile: world.options.seedProfile,
    items, tiers, materialFamilies, hourly: copy(state.hourly), completedHunts: sum(state.hourly.map(row => row.completedHunts)),
    sourceMetrics: copy(world.sources?.metrics || {}), procurementComplete: state.eventsComplete,
    productionProvesEquilibrium: false,
    limitations: ['Actual geographic travel and incoming combat damage are not simulated.',
      'Hourly supply tracking covers named base SKUs. Final material-family heads cover authored raw/refined T1–T5; they do not prove every recipe chain, delivery goal or cooking input is replenished.',
      'Personal inventory by role excludes auction escrow/shelves and activity/base/clan custody.',
      'The core hunting scenario consumes one medkit per hunting hour; this is an explicit demand assumption.',
      'Procurement is circulation and may repeatedly include the same physical item; it is not manufacturing.'] };
}
module.exports = { TRACKED, begin, observe, summarize };
