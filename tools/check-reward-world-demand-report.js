#!/usr/bin/env node
'use strict';
const assert = require('node:assert/strict');
const path = require('node:path');
const { spawnSync } = require('node:child_process');
const { runScenario } = require('./analyze-reward-world');
const flags = ['--suite=calibration', '--budget=native', '--clock=native', '--intents=persistent',
  '--demand=funded', '--demand-hours=24', '--demand-poll-seconds=60'];
const cli = args => spawnSync(process.execPath, [path.join(__dirname, 'analyze-reward-world.js'), ...args],
  { encoding: 'utf8', maxBuffer: 4 * 1024 * 1024 });
const plan = cli(flags);
assert.equal(plan.status, 0, plan.stderr);
const parsed = JSON.parse(plan.stdout);
assert(parsed.scenarios.length > 0);
for (const row of parsed.scenarios) {
  assert.equal(row.demandMode, 'funded');
  assert.equal(row.demandBidDurationMs, 24 * 3600000);
  assert.equal(row.demandPollMs, 60000);
}
for (const invalid of [flags.filter(arg => !arg.startsWith('--demand-hours=')),
  flags.filter(arg => !arg.startsWith('--intents=')),
  flags.map(arg => arg.startsWith('--demand-hours=') ? '--demand-hours=1' : arg),
  flags.map(arg => arg.startsWith('--demand-poll-seconds=') ? '--demand-poll-seconds=3601' : arg),
  flags.map(arg => arg.startsWith('--demand-poll-seconds=') ? '--demand-poll-seconds=0' : arg),
  ['--suite=calibration', '--demand-hours=24']]) {
  assert.notEqual(cli(invalid).status, 0, 'Incoherent demand plan must be rejected');
}
const historical = cli(['--suite=calibration']);
assert.equal(historical.status, 0, historical.stderr);
assert(JSON.parse(historical.stdout).scenarios.every(row => row.demandMode === undefined
  && row.demandBidDurationMs === undefined && row.demandPollMs === undefined));

const scenario = { id: 'funded-report-shortage', hours: 1, profile: 'established',
  sourceMode: 'authored', resourceLocationIds: [], seedProfile: 'none', strategyMode: 'maintained',
  budgetMode: 'native', clockMode: 'native', intentMode: 'persistent', demandMode: 'funded',
  demandBidDurationMs: 24 * 3600000, demandPollMs: 60000, maxActionsPerHour: 10,
  maxEventsPerHour: 10000,
  agents: [{ id: 'hunter', role: 'hunter', tier: 1, mode: 'peaceful', species: 'dustling',
    premium: false, wallet: 1000, inventory: [{ id: 'pistol', qty: 1 }] }] };
const full = runScenario(scenario);
assert.equal(full.playerDemand.applicable, true);
assert.equal(full.playerDemand.mode, 'funded');
assert(full.playerDemand.metrics.bids > 0, 'Actual shortage must place a paid bid');
assert.equal(full.supply.completedHunts, 0, 'Resting order is not ammunition or medicine');
assert.equal(full.conservation.cash.difference, 0);
assert.equal(full.conservation.items.difference, 0);
assert.equal(full.evidence.eventsComplete, true);
const truncated = runScenario({ ...scenario, maxEventsPerHour: 1 });
assert.deepEqual(truncated.conservation, full.conservation);
assert.equal(truncated.evidence.eventsComplete, false);
assert.equal(truncated.evidence.accountingReconciled, true);
console.log('PASS funded demand report: validated CLI plan, actual paid shortage, no phantom hunt, exact accounting and truncated evidence refusal');
