#!/usr/bin/env node
'use strict';

// Execute the actual background retirement/reform closures against isolated
// world files. Only the persistence writer is replaced to inject a disk fault.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const vm = require('node:vm');
const { createRequire } = require('node:module');
const { collectMonetaryCustody } = require('../src/server/monetary-custody');

const modulePath = path.resolve(__dirname, '../src/server/wasteland-sim.js');
const moduleRequire = createRequire(modulePath);
const utils = moduleRequire('./wasteland-sim-utils');
let failWrites = false;
let source = fs.readFileSync(modulePath, 'utf8');
source = source.replace('state: () => state', `state: () => state,
  monetaryProbe: { retireWorldCaravans, retireHostileWorldParties, reformDestroyedParties }`);
const mod = { exports: {} };
vm.runInThisContext(`(function(require,module,exports,__filename,__dirname){${source}\n})`, {
  filename: modulePath
})(id => id === './wasteland-sim-utils' ? { ...utils, writeJsonAtomic(...args) {
  if (failWrites) throw new Error('isolated-write-fault');
  return utils.writeJsonAtomic(...args);
} } : moduleRequire(id), mod, mod.exports, modulePath, path.dirname(modulePath));

const tempRoot = fs.realpathSync(os.tmpdir());
const dir = fs.mkdtempSync(path.join(tempRoot, 'roa-autonomous-money-'));
const map = { worldRevision: 'kromka-1', sitePlacement: 'unity-authored', nodes: [
  { id: 'settlement', locationId: 'settlement', x: 10, y: 10 }
] };
const create = name => mod.exports.createWastelandSimulation({
  stateFile: path.join(dir, `${name}.json`), getGlobalMap: () => map,
  worldSimulationConfig: {}, sharedRewardMarket: true
});
const cash = world => collectMonetaryCustody({ world, now: 1 });
const balance = world => cash(world).total;
const metrics = world => ({ ...world.monetaryMetrics });
const copy = value => structuredClone(value);

try {
  const retired = create('retired'), state = retired.state();
  state.parties.legacy_caravan = { id: 'legacy_caravan', kind: 'caravan', state: 'moving',
    homeSiteId: 'settlement', destinationSiteId: 'settlement', faction: 'caravans',
    cargo: { silver: 11 }, inventory: [{ id: 'silver', qty: 7 }],
    actorSnapshots: [{ id: 'legacy_guard', role: 'guard', inventory: [{ id: 'silver', qty: 5 }],
      inventoryVersion: 1, hp: 40, maxHp: 40 }], members: 1, strength: 5, route: [] };
  retired.save(true);
  const before = balance(state), beforeMetrics = metrics(state);
  assert.equal(retired.monetaryProbe.retireWorldCaravans(), true);
  assert.equal(state.parties.legacy_caravan, undefined);
  assert.equal(balance(state), before, 'Retired caravan cash was lost instead of frozen');
  assert.equal(state.monetaryMetrics.issued, beforeMetrics.issued);
  assert.equal(state.monetaryMetrics.burned, beforeMetrics.burned);
  assert.equal(state.monetaryMetrics.transferred - beforeMetrics.transferred, 23,
    'Frozen caravan owners must be recorded as a transfer');
  const retirementHead = metrics(state);
  const oldDisk = fs.readFileSync(path.join(dir, 'retired.json'), 'utf8');
  failWrites = true;
  assert.throws(() => retired.save(true), /isolated-write-fault/);
  failWrites = false;
  assert.equal(fs.readFileSync(path.join(dir, 'retired.json'), 'utf8'), oldDisk);
  retired.save(true);
  const revived = create('retired');
  assert.equal(balance(revived.state()), before);
  assert.deepEqual(metrics(revived.state()), retirementHead);
  assert.equal(revived.monetaryProbe.retireWorldCaravans(), false);
  assert.equal(balance(revived.state()), before);

  const hostile = create('hostile'), hostileState = hostile.state();
  hostileState.parties.legacy_raider = { id: 'legacy_raider', kind: 'raider', state: 'moving',
    homeSiteId: 'settlement', destinationSiteId: 'settlement', faction: 'raiders',
    cargo: { silver: 13 }, inventory: [{ id: 'silver', qty: 2 }], members: 2,
    strength: 6, route: [] };
  hostile.save(true);
  const hostileBefore = balance(hostileState);
  assert.equal(hostile.monetaryProbe.retireHostileWorldParties(), true);
  assert.equal(hostileState.parties.legacy_raider, undefined);
  assert.equal(balance(hostileState), hostileBefore);
  hostile.save(true);
  const hostileRestart = create('hostile');
  assert.equal(balance(hostileRestart.state()), hostileBefore);
  assert.equal(hostileRestart.monetaryProbe.retireHostileWorldParties(), false);

  const reform = create('reform'), reformState = reform.state();
  reformState.worldHour = 25;
  reformState.parties.patrol = { id: 'patrol', name: 'Patrol', kind: 'patrol', state: 'destroyed',
    destroyed: true, destroyedAtHour: 0, reformAtHour: 24, homeSiteId: 'settlement',
    destinationSiteId: 'settlement', faction: 'uprava', cargo: { silver: 17 }, inventory: [],
    actorSnapshots: [{ id: 'old_patrol_guard', role: 'guard', inventory: [{ id: 'silver', qty: 9 }],
      inventoryVersion: 1, hp: 0, dead: true, maxHp: 40 }], members: 1, strength: 5, route: [] };
  reform.save(true);
  const reformBefore = balance(reformState), burnBefore = reformState.monetaryMetrics.burned;
  reform.monetaryProbe.reformDestroyedParties();
  assert.equal(reformState.parties.patrol.destroyed, false);
  assert.equal(reformState.parties.patrol.cargo.silver || 0, 0);
  assert.equal(reformState.parties.patrol.actorSnapshots.length, 0);
  assert.equal(reformState.monetaryMetrics.burned - burnBefore, reformBefore - balance(reformState),
    'Autonomous roster reform did not burn exactly its retired cash');
  const afterReform = copy(reformState.monetaryMetrics);
  reform.save(true);
  const reformRestart = create('reform');
  reformRestart.monetaryProbe.reformDestroyedParties();
  assert.deepEqual(reformRestart.state().monetaryMetrics, afterReform,
    'Restart repeated destroyed-party cash burn');
  console.log('Autonomous world cash OK: caravan/hostile retirement preserves frozen owners; failed file write and restart do not remint; destroyed patrol reform burns exact retained cash once.');
} finally {
  failWrites = false;
  const resolved = path.resolve(dir);
  if (path.dirname(resolved) !== tempRoot || !path.basename(resolved).startsWith('roa-autonomous-money-'))
    throw new Error('Unexpected isolated cleanup target');
  fs.rmSync(resolved, { recursive: true, force: true });
}
