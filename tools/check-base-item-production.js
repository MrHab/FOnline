#!/usr/bin/env node
'use strict';

const assert = require('node:assert/strict');
const fs = require('node:fs');
const vm = require('node:vm');
const { createRuntime } = require('./check-world-economic-mutation');
const { sanitizePersonalBase } = require('../src/server/personal-bases');
const { sanitizeResidentState, calculateResidentBonuses } = require('../src/server/base-residents');
const { claimBaseJob } = require('../src/server/base-jobs');
const monetaryLedger = require('../src/server/monetary-ledger');
const source = fs.readFileSync('server.js', 'utf8');
function production(name) {
  const start = source.indexOf(`function ${name}(`), end = source.indexOf('\n}', start);
  assert(start >= 0 && end > start, name);
  return source.slice(start, end + 2);
}
for (const fault of ['before-journal', 'before-saves']) {
  const r = createRuntime(), c = r.context;
  let now = Date.now() + 1000;
  try {
    const baseCatalog = { tiers: [{ level: 1 }], rightsQuest: { outcomes: [{ id: 'official' }] },
      jobs: [{ id: 'filters', output: { chemicals: 4, silver: 3 } }] };
    const residentCatalog = { residents: [{ id: 'worker', bonus: { orePerHour: 10, filterOutputPct: .5 } }] };
    Object.assign(c, { sanitizePersonalBase, sanitizeResidentState, calculateResidentBonuses,
      KROMKA_BASE_BUILDING_CATALOG: baseCatalog, KROMKA_BASE_RESIDENT_CATALOG: residentCatalog,
      sanitizeServerWeaponRuntimeStore: records => records, serverMarkBlackMarketDirty: () => {},
      Date: class extends Date { static now() { return now; } },
      serverItemStackLimit: id => id === 'ore' ? 100 : 1e9 });
    for (const name of ['serverRecordItemFlow', 'serverPersonalBaseForAccount',
      'serverApplyResidentPassiveProduction', 'serverApplyBaseJobOutput'])
      vm.runInContext(production(name), c);
    r.savesDb.personalBases = { user_one: { inventory: { ore: 98, silver: 5 },
      lastResidentProductionAt: now, rights: { granted: true, outcomeId: 'official' },
      residentStates: { worker: { recruited: true, assigned: true, loyalty: 100 } },
      jobs: [{ id: 'job1', typeId: 'filters', completesAt: now, claimed: false }] } };
    const base = c.serverPersonalBaseForAccount('user_one');
    r.savesDb.monetaryLedger = monetaryLedger.initialize(c.serverMonetaryCustody(), c.serverMonetaryCounterSources(), now);
    c.persistSaves({ audit: true });
    assert.equal(r.read('saves').blackMarket.itemFlows.byItem.ore.opening, 98);
    assert.equal(r.read('saves').blackMarket.itemFlows.byItem.silver, undefined);
    assert.equal(base.itemFlowOpeningVersion, 1);
    const opening = r.savesDb.blackMarket.itemFlows.byItem.ore.opening;
    assert.equal(c.serverPersonalBaseForAccount('user_one'), base);
    assert.equal(r.savesDb.blackMarket.itemFlows.byItem.ore.opening, opening);
    now += 3600000;
    r.fault(fault, true);
    const apply = () => c.serverRunWorldEconomicMutation([], () => {
      c.serverPersonalBaseForAccount('user_one');
      const result = claimBaseJob(base, 'job1', baseCatalog, now);
      assert.equal(result.ok, true);
      c.serverApplyBaseJobOutput(base, result.output, calculateResidentBonuses(base, residentCatalog), now, result.record.typeId);
      c.persistSaves();
    });
    if (fault === 'before-journal') {
      assert.throws(apply, /before-journal/);
      assert.equal(r.read('saves').personalBases.user_one.inventory.ore, 98);
      assert.equal(r.read('saves').personalBases.user_one.jobs[0].claimed, false);
      r.clearFault(); c.persistSaves({ audit: true });
    } else {
      assert.doesNotThrow(apply); assert.equal(r.store.needsRecovery(), true);
      r.clearFault(); c.serverRequireStateRecovery();
    }
    const saved = r.read('saves'), physical = saved.personalBases.user_one;
    assert.equal(physical.inventory.ore, 100);
    assert.equal(physical.inventory.chemicals, 6);
    assert.equal(physical.inventory.silver, 8);
    assert.equal(saved.blackMarket.itemFlows.byItem.ore.crafted, 2,
      'Production counted a theoretical ten units despite a capped stack');
    assert.equal(saved.blackMarket.itemFlows.byItem.chemicals.crafted, 6);
    assert.equal(saved.monetaryLedger.sources['base-production'].totals.issued, 3);
    assert.equal(saved.monetaryLedger.lastAudit.gap, 0);
    assert.equal(claimBaseJob(base, 'job1', baseCatalog, now).ok, false);
    now += 3600000;
    c.serverPersonalBaseForAccount('user_one');
    c.persistSaves({ audit: true });
    assert.equal(r.read('saves').blackMarket.itemFlows.byItem.ore.crafted, 2,
      'A full stack manufactured a second item-flow source');
    // Reloading the saved base preserves its one-time opening marker and
    // production timestamp; it cannot relabel the current stock as new goods.
    r.savesDb.personalBases.user_one = JSON.parse(JSON.stringify(r.read('saves').personalBases.user_one));
    c.serverPersonalBaseForAccount('user_one');
    c.persistSaves({ audit: true });
    assert.equal(r.read('saves').blackMarket.itemFlows.byItem.ore.opening, 98);
    assert.equal(r.read('saves').blackMarket.itemFlows.byItem.chemicals.crafted, 6);
    const overCap = { inventory: { ore: 105 }, lastResidentProductionAt: now - 3600000,
      residentStates: { worker: { recruited: true, assigned: true, loyalty: 100 } } };
    c.serverApplyResidentPassiveProduction(overCap, now);
    assert.equal(overCap.inventory.ore, 105, 'A capped producer deleted pre-existing legacy goods');
    assert.equal(r.savesDb.blackMarket.itemFlows.byItem.ore.crafted, 2);
  } finally { r.cleanup(); }
}
console.log('Base production item adapter OK: one-time physical opening, actual capped passive output, resident job multiplier, distinct cash/item legs, replay, JSON reload and joint-journal failure recovery.');
