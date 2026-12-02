#!/usr/bin/env node
'use strict';
const assert = require('node:assert/strict');
const { runScenario } = require('./analyze-reward-world');
const scenario = { id: 'focused-event-coverage', hours: 1, profile: 'established',
  sourceMode: 'authored', resourceLocationIds: [], seedProfile: 'none',
  strategyMode: 'maintained', budgetMode: 'authored', maxActionsPerHour: 2,
  agents: [{ id: 'hunter', role: 'hunter', tier: 1, mode: 'peaceful', species: 'dustling',
    premium: false, wallet: 1000,
    inventory: [{ id: 'pistol', qty: 1 }, { id: 'ammo9', qty: 30 }, { id: 'medkit', qty: 5 }] }] };
const full = runScenario({ ...scenario, maxEventsPerHour: 10000 });
const truncated = runScenario({ ...scenario, maxEventsPerHour: 1 });
assert(full.supply.completedHunts > 0, 'The fixture must perform actual hunts');
assert.equal(full.evidence.eventsComplete, true);
assert.equal(truncated.evidence.eventsComplete, false);
assert(truncated.evidence.reasons.includes('request-events-incomplete'));
assert.equal(truncated.evidence.accountingReconciled, true);
assert.deepEqual(truncated.conservation, full.conservation,
  'A diagnostic limit must not change the real money, items, permissions or instance custody');
assert.equal(full.productionIntents.applicable, false);
assert.equal(full.productionIntents.totals, null);
console.log('PASS world report evidence: actual activity, exact accounting, truncated stream fails closed');
