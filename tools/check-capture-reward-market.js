'use strict';
const assert = require('node:assert/strict');
const fs = require('node:fs');
const vm = require('node:vm');
const capture = require('../src/server/alife-capture-awards');
const market = require('../src/server/reward-market');
const config = market.normalizeConfig();
const ledger = {};
capture.stageAwards(ledger, 'outpost', 2, { first: 2, second: 1 }, 100, {
  config, tier: 3, mode: 'pvpFullDrop', completedAt: 1000,
  participants: [{ id: 'first', contribution: 2, xpMultiplier: 1.5 },
    { id: 'second', contribution: 1, xpMultiplier: 1 }] });
assert.equal(ledger['outpost:2:first'].xp, 540);
assert.equal(ledger['outpost:2:second'].xp, 180);
assert.equal(ledger['outpost:2:first'].premiumApplied, true);
const restarted = JSON.parse(JSON.stringify(ledger));
assert.equal(capture.stageAwards(restarted, 'outpost', 2, { first: 2, second: 1 }, 100).length, 0);
const crowd = Object.fromEntries(Array.from({ length: 10000 }, (_, i) => [`hunter_${i}`, 1]));
const crowded = {};
capture.stageAwards(crowded, 'small', 1, crowd, 100);
assert.equal(Object.values(crowded).reduce((sum, row) => sum + row.xp, 0), 100,
  'one minimum XP per contributor multiplied a small capture budget');
assert.equal(Object.keys(crowded).length, 100, 'capture persisted thousands of empty personal awards');
const source = fs.readFileSync('server.js', 'utf8');
const start = source.indexOf('function serverAlifeApplyCaptureAwards(');
const body = source.slice(start, source.indexOf('\n}', start) + 2);
let persisted = 0;
const stored = { state: { xp: 0 }, summary: {}, updatedAt: 0 };
const context = vm.createContext({ console, structuredClone, Date, Math, Number, String,
  serverAlifeCaptureAwardLedger: () => restarted, pendingAlifeCaptureAwards: capture.pendingAwards,
  ensureUserCharacterStore: () => ({ first: stored }),
  serverGrantXp: (p, xp, options) => { p.xp += xp * (options?.premiumApplied ? 1 : 1.5); },
  mergeAuthoritativeCharacterState: (_a, _b, trial) => ({ xp: trial.xp }),
  summarizeState: value => value, persistSaves: () => { persisted++; },
  socketIsLive: () => false, emitAuthoritativePlayerState: () => {} });
vm.runInContext(body, context);
const player = { characterId: 'first', userId: 'account', xp: 0 };
assert.equal(context.serverAlifeApplyCaptureAwards(player), 1);
assert.equal(player.xp, 540, 'premium was applied for a second time at claim');
assert.equal(stored.state.xp, 540);
assert.equal(context.serverAlifeApplyCaptureAwards(player), 0);
assert.equal(persisted, 1);
// Legacy awards keep the old interpretation; new and old entries can coexist.
restarted['legacy:first'] = { characterId: 'first', xp: 10, appliedAt: 0 };
assert.equal(context.serverAlifeApplyCaptureAwards(player), 1);
assert.equal(player.xp, 555);
const errors = [];
context.console = { error: message => errors.push(message) };
context.KROMKA_STATE_STORE = { metrics: () => ({ pendingRecovery: false }) };
context.persistSaves = () => { throw new Error('Fixture save rejected'); };
restarted['failure:first'] = { characterId: 'first', xp: 5, premiumApplied: true, appliedAt: 0 };
assert.equal(context.serverAlifeApplyCaptureAwards(player), 0);
assert.equal(player.xp, 555, 'failed save exposed uncommitted capture XP');
assert.equal(stored.state.xp, 555, 'failed save retained the staged character snapshot');
assert.equal(restarted['failure:first'].appliedAt, 0, 'failed save consumed the durable award');
assert.equal(errors.length, 1);
console.log('Capture reward market OK: frozen tier/danger/premium, exact crowd budget, durable once-only application and legacy awards.');
