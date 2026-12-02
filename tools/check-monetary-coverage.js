#!/usr/bin/env node
'use strict';

const assert = require('node:assert/strict');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const vm = require('node:vm');
const ledger = require('../src/server/monetary-ledger');
const coverage = require('../src/server/monetary-coverage');
const { collectMonetaryCustody } = require('../src/server/monetary-custody');
const { createWastelandSimulation } = require('../src/server/wasteland-sim');
const { loadWorldEconomy } = require('../src/server/world-economy');

const clone = value => structuredClone(value);
const zero = () => ({ issued: 0, burned: 0, transferred: 0 });
const heads = Object.fromEntries(coverage.CUMULATIVE.map(id => [id, zero()]));
heads['auction:settlement'] = zero();
const owners = Object.fromEntries(coverage.OWNERS.map(id => [id,
  { circulating: 0, frozen: 0, total: 0 }]));
const custody = { total: 0, circulating: 0, frozen: 0, pending: 0,
  byCustody: owners, unresolved: [], excluded: [] };
assert.deepEqual(Object.keys(collectMonetaryCustody({ now: 1 }).byCustody),
  coverage.OWNERS, 'The production custody collector changed owner classes');
const state = ledger.initialize(custody, heads, 1);
const adapters = Object.fromEntries(coverage.FAMILIES.map(row => [row.id, coverage.VERSION]));
const worldModel = { ...coverage.REQUIRED_WORLD_MODEL };
const base = { ledger: state, custody, cumulativeHeads: heads, worldModel,
  adapters, authoredWorldSites: true, auctionBookIds: ['settlement'] };
const blocked = (input, expected) => {
  const report = coverage.assess(input);
  assert.equal(report.coverageComplete, false);
  assert(report.blockers.includes(expected), JSON.stringify(report));
  return report;
};

// The two explicit unverified branches keep a clean arithmetic snapshot from
// being misrepresented as exhaustive source coverage.
const clean = coverage.assess(base);
const pendingFamilies = coverage.FAMILIES.filter(row => !row.verified);
assert.equal(clean.coverageComplete, pendingFamilies.length === 0, JSON.stringify(clean));
for (const family of pendingFamilies)
  assert(clean.blockers.includes(`unverified-family:${family.id}`));
assert.equal(ledger.audit(state, custody, 2).lastAudit.gap, 0);

blocked({ ...base, adapters: { ...adapters, 'npc-and-world': undefined } },
  'missing-adapter:npc-and-world');
blocked({ ...base, adapters: { ...adapters, invented: 1 } }, 'unknown-adapter:invented');
blocked({ ...base, worldModel: { ...worldModel, npcTraders: true } },
  'unsupported-world-model:npcTraders');
blocked({ ...base, worldModel: { ...worldModel, futureMoneyMode: true } },
  'unknown-world-model:futureMoneyMode');
blocked({ ...base, authoredWorldSites: false }, 'unsupported-admin-site-policy');
blocked({ ...base, custody: { ...custody, byCustody: { ...owners, invented: owners.accountMarks } } },
  'unknown-owner:invented');
const missingOwner = clone(custody); delete missingOwner.byCustody.npcWallets;
blocked({ ...base, custody: missingOwner }, 'missing-owner:npcWallets');
blocked({ ...base, custody: { ...custody, unresolved: [{ source: 'npcWallets', reason: 'conflict' }] } },
  'unresolved-custody');
const badOpening = clone(state); badOpening.opening.byCustody.invented = owners.accountMarks;
blocked({ ...base, ledger: badOpening }, 'unknown-opening-owner:invented');
const unknownOpening = clone(state);
unknownOpening.opening.unresolved = [{ source: 'npcWallets', reason: 'legacy' }];
blocked({ ...base, ledger: unknownOpening }, 'unresolved-opening');
const stale = ledger.syncCumulative(state, { 'world-sim': { issued: 1, burned: 0, transferred: 0 } }, 3);
blocked({ ...base, ledger: stale }, 'stale-head:world-sim');
blocked({ ...base, cumulativeHeads: { ...heads, unexpected: zero() } },
  'unknown-cumulative-source:unexpected');
blocked({ ...base, auctionBookIds: [] }, 'unknown-auction-book:auction:settlement');
blocked({ ...base, auctionBookIds: undefined }, 'missing-auction-book-contract');
const missingBook = { ...heads }; delete missingBook['auction:settlement'];
blocked({ ...base, cumulativeHeads: missingBook }, 'missing-head:auction:settlement');
const unknownDirect = ledger.record(state, 'invented', { transferred: 1 }, 3);
blocked({ ...base, ledger: unknownDirect }, 'unknown-direct-source:invented');
assert.throws(() => coverage.assertKnownDirectSource('invented'), /Unknown monetary direct source/);
assert.equal(coverage.assertKnownDirectSource('legacy-currency-reserve'), 'legacy-currency-reserve');

// Each registered physical owner and direct source has an explicitly named
// family. The test checks the data contract, while runtime cases test actions.
const declaredOwners = new Set(coverage.FAMILIES.flatMap(row => row.owners));
const declaredSources = new Set(coverage.FAMILIES.flatMap(row => row.sources));
for (const id of coverage.OWNERS) assert(declaredOwners.has(id), `Undeclared owner ${id}`);
for (const id of coverage.DIRECT) assert(declaredSources.has(id), `Undeclared direct source ${id}`);
for (const id of coverage.CUMULATIVE) assert(declaredSources.has(id), `Undeclared cumulative source ${id}`);

// Execute both disabled production paths. A declaration of false in a config
// file alone would not prove that a legacy cash writer is unreachable.
const economy = loadWorldEconomy(path.join(__dirname, '../data/kromka/economy.json'));
const serverText = fs.readFileSync(path.join(__dirname, '../server.js'), 'utf8');
const start = serverText.indexOf('function serverNpcTradeOpen(');
const end = serverText.indexOf('\n}', start);
assert(start >= 0 && end > start);
const tradeContext = vm.createContext({ WORLD_ECONOMY: economy, LOCATIONS: { settlement: { id: 'settlement' } },
  serverNpcIsNaturalCreature: () => false, serverNpcHasQuestDialogue: () => false,
  serverIsBlackMarketActor: () => false, normalizeLocationId: id => id,
  locationIsFactionCapital: () => true });
vm.runInContext(serverText.slice(start, end + 2), tradeContext);
assert.equal(tradeContext.serverNpcTradeOpen({ role: 'merchant', hostileToPlayer: false }, 'settlement'), false);
assert.equal(tradeContext.serverNpcTradeOpen({ role: 'merchant', ecologyCaravanMerchant: true,
  hostileToPlayer: false, dead: false }, 'settlement'), true);
const tempParent = fs.realpathSync(os.tmpdir());
const tempDir = fs.mkdtempSync(path.join(tempParent, 'roa-cash-policy-'));
try {
  const sim = createWastelandSimulation({ stateFile: path.join(tempDir, 'world.json'),
    getGlobalMap: () => ({ worldRevision: 'kromka-1', sitePlacement: 'unity-authored',
      nodes: [{ id: 'settlement', locationId: 'settlement', x: 10, y: 10 }] }),
    worldSimulationConfig: {}, sharedRewardMarket: true });
  assert.throws(() => sim.upsertSite({ id: 'new_cash_site', stockpile: { silver: 9 } }),
    /authored in Unity/);
} finally {
  const resolved = path.resolve(tempDir);
  assert.equal(path.dirname(resolved), tempParent);
  assert(path.basename(resolved).startsWith('roa-cash-policy-'));
  fs.rmSync(resolved, { recursive: true, force: true });
}

console.log('Monetary coverage gate OK: concrete family/owner/source registry, zero-gap not sufficient, unknown source/owner, missing adapter, unsupported world/admin policy and stale cumulative head blocked.');
