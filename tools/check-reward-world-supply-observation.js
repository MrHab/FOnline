'use strict';

const assert = require('node:assert/strict');
const core = require('./reward-world-model');
const supply = require('./reward-world-supply-observation');
const world = core.createWorld({ sourceMode: 'legacy-v3', seedProfile: 'none', agents: [
  { id: 'owner', role: 'producer', tier: 1, premium: false, wallet: 100,
    inventory: [{ id: 'ore', qty: 1 }, { id: 'wood', qty: 1 }, { id: 'ammo9', qty: 1 }] }
] });
const a = world.agents.get('owner'), state = supply.begin(world);
a.timeRemainingMs = 3600000;
assert.equal(core.craft(world, a, 'ammo9').ok, true);
assert.equal(core.consumeItems(world, a, [{ id: 'ammo9', qty: 3 }]).ok, true);
world.hour = 1;
supply.observe(world, state);
const result = supply.summarize(world, state);
assert.equal(result.items.ammo9.opening, 1);
assert.equal(result.items.ammo9.crafted, 8);
assert.equal(result.items.ammo9.consumed, 3);
assert.equal(result.items.ammo9.consumedBeyondAllOpeningUnits, 2);
assert.equal(result.items.ammo9.firstHourBeyondOpening, 1);
assert.equal(result.completedHunts, 0, 'Consumption must not invent completed hunting');
assert.equal(result.tiers[1].craftedGearUnits, 0, 'Ammo is not ready gear');
assert.throws(() => supply.observe(world, state), /each completed hour once/);

world.events = [{ kind: 'procurement', itemId: 'pistol', qty: 3, paid: 60 }];
world.hour = 2; world.eventsDropped = 1;
supply.observe(world, state);
const later = supply.summarize(world, state);
assert.equal(later.tiers[1].procurementUnits, 3);
assert.equal(later.tiers[1].craftedGearUnits, 0, 'Repeated circulation must not become manufacturing');
assert.equal(later.procurementComplete, false, 'Truncated events cannot prove complete procurement');
assert.equal(later.items.ammo9.firstHourBeyondOpening, 1);
assert.equal(later.hourly[1].items.ammo9.crafted, 0, 'Cumulative manufacture must not repeat next hour');
core.conservation(world);

// High-tier raw/refined heads must be visible even though hourly tracking has
// a deliberately small consumables basket. This uses real gather/craft/use.
{
  const recipe = core.recipes.get('metalBarT5');
  const high = core.createWorld({ sourceMode: 'legacy-v3', seedProfile: 'none', agents: [
    { id: 'high', role: 'producer', tier: 5, stationTier: 5, professionTier: 5, premium: false,
      wallet: 10000, inventory: [{ id: 'pickaxeT5', qty: 1 },
        ...Object.entries(recipe.inputs).map(([id, qty]) => ({ id, qty }))] }
  ] });
  const owner = high.agents.get('high'), observed = supply.begin(high);
  owner.timeRemainingMs = core.HOUR;
  const gathered = core.gather(high, owner, 'oreT5'); assert(gathered.ok);
  assert(core.craft(high, owner, 'metalBarT5').ok);
  const remaining = owner.inventory.get('oreT5') || 0;
  if (remaining) assert(core.consumeItems(high, owner, [{ id: 'oreT5', qty: remaining }]).ok);
  const made = owner.inventory.get('metalBarT5');
  assert(core.consumeItems(high, owner, [{ id: 'metalBarT5', qty: made }]).ok);
  high.hour = 1; supply.observe(high, observed);
  const report = supply.summarize(high, observed), metal = report.materialFamilies.metal[5];
  assert.equal(Object.keys(report.materialFamilies).length, 5);
  assert.equal(metal.raw.id, 'oreT5'); assert.equal(metal.raw.world, gathered.qty);
  assert.equal(metal.raw.consumedBeyondAllOpeningUnits, gathered.qty);
  assert.equal(metal.refined.id, 'metalBarT5'); assert.equal(metal.refined.crafted, made);
  assert.equal(metal.refined.consumedBeyondAllOpeningUnits, made);
  assert.equal(report.materialFamilies.hide[5].raw.id, 'hideT5');
  assert.equal(report.materialFamilies.hide[5].raw.world, 0, 'Absent hides cannot become supply');
  assert.equal(report.completedHunts, 0);
  core.conservation(high);
}
console.log('Supply observation OK: real crafted/consumed flows, all opening units, no invented hunts, circulation separated and dropped events disclosed.');
