'use strict';
// New isolated behavior only. A physical workspace supplies the SAME candidate
// source version to strict and explicit-scope branches; there are no FS aliases.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const crypto = require('node:crypto');
const childProcess = require('node:child_process');
const guard = require('./reward-world-source-guard');
const core = require('./reward-world-model');
const budget = require('./reward-world-budget');
const activities = require('./reward-world-activities');
const stations = require('./reward-world-station-plots');
const plots = require('../src/server/crafting-plots');
const runner = require('./analyze-reward-world');
const ROOT = path.resolve(__dirname, '..');
const hash = bytes => crypto.createHash('sha256').update(bytes).digest('hex');
const sha = file => hash(fs.readFileSync(file));
const MARKER = 'source-guard-disposable.json', PIN_FILE = 'source-guard-pins.json', RESULT_FILE = 'source-guard-result.json';
function disposable() {
  const root = fs.realpathSync(ROOT), markerFile = path.join(root, MARKER);
  assert(fs.existsSync(markerFile), 'Source fault checks require a disposable workspace marker');
  assert.equal(path.dirname(fs.realpathSync(markerFile)), root, 'Disposable marker must be local');
  const marker = JSON.parse(fs.readFileSync(markerFile, 'utf8'));
  assert.equal(marker.schema, 'roa.sourceGuardDisposable.v1');
  assert.equal(marker.root, root);
  const sourceRoot = fs.realpathSync(marker.sourceRoot), relative = path.relative(sourceRoot, root);
  assert.equal(path.dirname(relative), '.tmp', 'Fault writes require an own .tmp child, never the source root');
  assert.match(path.basename(relative), /^source-guard-check-[a-zA-Z0-9]+$/u);
  assert.notEqual(root, sourceRoot);
  assert.equal(marker.pinFile, PIN_FILE);
  const pinFile = path.join(root, PIN_FILE);
  assert.equal(path.dirname(fs.realpathSync(pinFile)), root, 'Disposable pins must be local');
  assert.equal(sha(pinFile), marker.pinsSha256, 'Disposable pin file changed');
  return { root, pinFile, resultFile: path.join(root, RESULT_FILE), pins: JSON.parse(fs.readFileSync(pinFile, 'utf8')) };
}
function sourcePath(file) {
  assert.equal(typeof file, 'string');
  assert(!path.isAbsolute(file) && !file.includes('\\') && !file.includes('\0')
    && file.split('/').every(part => part && part !== '.' && part !== '..'), 'Invalid source closure path');
  const unity = new Set(['RoaSectorGroundLatticeExport', 'RoaWorldSurfaceGround', 'RoaDamRoadWaterProjection',
    'RoaGlobalMapRelief', 'RoaSectorRailInfrastructure', 'RoaSectorSurface', 'RoaSectorWaterMesh', 'RoaSurfaceCellPatches']);
  const permitted = /^(?:src|tools)\/.+\.js$/u.test(file) || /^data\/.+\.json$/u.test(file)
    || ['server.js', 'package-lock.json', 'public/assets/models/wasteland/model-colliders.json'].includes(file)
    || /^unity-client\/Assets\/(?:Editor|Scripts\/World)\//u.test(file) && unity.has(path.basename(file, '.cs')) && file.endsWith('.cs');
  assert(permitted, 'Source closure contains an unsupported non-source input: ' + file);
  assert(!/^data\/(?:.*\/)?(?:accounts?|users?|saves?|runtime|backups?|logs?|secrets?|vps)(?:[._/-]|$)/iu.test(file),
    'Never copy runtime/user/secret data: ' + file);
  const absolute = path.join(ROOT, file), relative = path.relative(fs.realpathSync(ROOT), fs.realpathSync(absolute));
  assert(relative !== '..' && !relative.startsWith('..' + path.sep) && !path.isAbsolute(relative)
    && fs.statSync(absolute).isFile(), 'Source input must be an actual in-root regular file');
  return absolute;
}
function runIsolated({ checkFile = 'tools/check-reward-world-source-guard.js' } = {}) {
  assert.equal(Number(process.versions.node.split('.')[0]), 22);
  assert(['tools/check-reward-world-source-guard.js', 'tools/check-reward-world-plot-descriptor.js'].includes(checkFile),
    'Unsupported isolated source consumer');
  if (checkFile === 'tools/check-reward-world-plot-descriptor.js') require('./check-reward-world-plot-descriptor');
  const sourceRoot = fs.realpathSync(ROOT), sources = runner.sourceHashes({ authoredResources: true, nativePlots: true });
  assert(Object.hasOwn(sources, 'tools/reward-world-source-guard.js'));
  assert(Object.hasOwn(sources, 'tools/check-reward-world-source-guard.js'));
  assert(Object.hasOwn(sources, checkFile));
  for (const [file, expected] of Object.entries(sources)) {
    assert.match(expected, /^[a-f0-9]{64}$/u); assert.equal(sha(sourcePath(file)), expected);
  }
  const scratch = path.join(sourceRoot, '.tmp'); fs.mkdirSync(scratch, { recursive: true });
  const root = fs.realpathSync(fs.mkdtempSync(path.join(scratch, 'source-guard-check-')));
  for (const [file, expected] of Object.entries(sources)) {
    const destination = path.join(root, file); fs.mkdirSync(path.dirname(destination), { recursive: true });
    const bytes = fs.readFileSync(sourcePath(file)); assert.equal(hash(bytes), expected, 'Source changed before copy: ' + file);
    fs.writeFileSync(destination, bytes, { flag: 'wx' }); assert.equal(sha(destination), expected);
  }
  assert.deepEqual(runner.sourceHashes({ authoredResources: true, nativePlots: true }), sources, 'Source closure changed during copy');
  const pinsFile = path.join(root, PIN_FILE);
  fs.writeFileSync(pinsFile, JSON.stringify(sources, null, 2) + '\n', { flag: 'wx' });
  fs.writeFileSync(path.join(root, MARKER), JSON.stringify({ schema: 'roa.sourceGuardDisposable.v1', root, sourceRoot,
    pinFile: PIN_FILE, pinsSha256: sha(pinsFile) }, null, 2) + '\n', { flag: 'wx' });
  const args = [path.join(root, checkFile), '--isolated', '--pins=' + pinsFile,
    '--result=' + path.join(root, RESULT_FILE)];
  fs.writeFileSync(path.join(root, 'source-guard-launch.json'), JSON.stringify({ schema: 'roa.sourceGuardLaunch.v1',
    node: process.execPath, nodeVersion: process.version, args, cwd: root, checkFile, aliases: false, sourceHashes: sources }, null, 2) + '\n', { flag: 'wx' });
  const child = childProcess.spawnSync(process.execPath, args, { cwd: root, encoding: 'utf8', maxBuffer: 16 * 1024 * 1024 });
  fs.writeFileSync(path.join(root, 'source-guard-stdout.log'), child.stdout || '', { flag: 'wx' });
  fs.writeFileSync(path.join(root, 'source-guard-stderr.log'), child.stderr || '', { flag: 'wx' });
  const after = runner.sourceHashes({ authoredResources: true, nativePlots: true });
  const changed = [...new Set([...Object.keys(sources), ...Object.keys(after)])].filter(file => sources[file] !== after[file]);
  fs.writeFileSync(path.join(root, 'source-guard-wrapper.json'), JSON.stringify({ schema: 'roa.sourceGuardWrapper.v1',
    root, sourceRoot, checkFile, status: child.status === 0 && !child.error && !changed.length ? 'pass' : 'failed',
    exitCode: child.status, signal: child.signal, error: child.error?.message || null, sourceCount: Object.keys(sources).length,
    sourceChanged: changed, sourceHashesAfter: after }, null, 2) + '\n', { flag: 'wx' });
  if (child.stdout) process.stdout.write(child.stdout); if (child.stderr) process.stderr.write(child.stderr);
  console.log('Source-guard disposable evidence retained: ' + root);
  assert.deepEqual(changed, [], 'Original source closure changed during isolated check');
  if (child.error) throw child.error;
  assert.equal(child.status, 0, 'Disposable source-guard child failed');
  const result = JSON.parse(fs.readFileSync(path.join(root, RESULT_FILE), 'utf8'));
  assert.equal(result.status, 'pass'); assert.deepEqual(result.sourceChanged, []);
  return { root, result };
}
const wire = w => JSON.parse(JSON.stringify(core.snapshot(w)));
const exact = w => {
  const value = core.conservation(w);
  assert.equal(value.cash.difference, 0); assert.equal(value.items.difference, 0);
  assert.equal(value.runtimeInstances.duplicates, 0); return value;
};
function run({ pins } = {}) {
  // This guard precedes every source-fault fixture write, including direct
  // exported run() calls. The normal checkout is never a fault-test target.
  const isolation = disposable();
  pins ??= isolation.pins; assert.deepEqual(pins, isolation.pins);
  assert.equal(Number(process.versions.node.split('.')[0]), 22);
  const closure = () => runner.sourceHashes({ authoredResources: true, nativePlots: true });
  const beforeSources = closure();
  pins ??= beforeSources;
  for (const [file, expected] of Object.entries(beforeSources)) assert.equal(pins[file], expected, 'Unpinned actual source ' + file);
  assert(Object.hasOwn(pins, 'tools/reward-world-source-guard.js'));
  const results = [];
  function group(name, fn) { const facts = fn(); results.push({ name, ok: true, ...(facts || {}) }); }
  const ownedDir = fs.mkdtempSync(path.join(ROOT, '.source-guard-owned-'));
  const ownedFile = path.join(ownedDir, 'proof.txt');
  const ownedRelative = path.relative(ROOT, ownedFile).replaceAll(path.sep, '/');
  const initial = Buffer.from('owned source proof\n'); fs.writeFileSync(ownedFile, initial);
  const smallPins = () => ({ [ownedRelative]: hash(initial) });
  const clean = () => assert.equal(guard.lookup([ownedRelative]), null);
  const restored = () => guard.withPinnedSources(smallPins(), () => guard.lookup([ownedRelative]));
  let base;
  try {
    group('strict lookup, input validation and own data properties', () => {
      clean(); let invoked = false;
      for (const bad of [null, [], {}, { '../escape': 'a'.repeat(64) }, { 'a\\b': 'a'.repeat(64) },
        { 'C:/escape': 'a'.repeat(64) }, { '/escape': 'a'.repeat(64) }, { [ownedRelative]: 'A'.repeat(64) }]) {
        assert.throws(() => guard.withPinnedSources(bad, () => { invoked = true; })); clean();
      }
      const accessor = Object.defineProperty({}, ownedRelative, { enumerable: true, get() { throw Error('getter invoked'); } });
      assert.throws(() => guard.withPinnedSources(accessor, () => {}), /Invalid pinned source digest/);
      assert.equal(invoked, false); assert.deepEqual(restored(), smallPins()); clean();
    });
    group('private cloned pins, fresh copies and exact missing-consumed refusal', () => {
      const input = smallPins();
      guard.withPinnedSources(input, () => {
        input[ownedRelative] = '0'.repeat(64);
        const first = guard.lookup([ownedRelative]); first[ownedRelative] = 'f'.repeat(64);
        assert.deepEqual(guard.lookup([ownedRelative]), smallPins());
        assert.throws(() => guard.lookup(['not-pinned.js']), /Consumed source is not pinned/);
      }); clean(); assert.deepEqual(restored(), smallPins());
    });
    group('nested and async/thenable refusals clean scope without invoking then', () => {
      guard.withPinnedSources(smallPins(), () => {
        assert.throws(() => guard.withPinnedSources(smallPins(), () => {}), /Nested/);
        assert.deepEqual(guard.lookup([ownedRelative]), smallPins());
      });
      let invoked = false;
      assert.throws(() => guard.withPinnedSources(smallPins(), async () => { invoked = true; }), /synchronous callback/);
      assert.equal(invoked, false); clean();
      assert.throws(() => guard.withPinnedSources(smallPins(), () => Promise.resolve(1)), /Promise or thenable/); clean();
      assert.throws(() => guard.withPinnedSources(smallPins(), () => ({ then() { invoked = true; } })), /Promise or thenable/);
      assert.equal(invoked, false); clean();
      const sentinel = Error('then-getter-fault');
      assert.throws(() => guard.withPinnedSources(smallPins(), () => Object.defineProperty({}, 'then', { get() { throw sentinel; } })), e => e === sentinel);
      clean(); assert.deepEqual(restored(), smallPins());
    });
    group('callback error and thrown undefined both clear context', () => {
      const sentinel = Error('callback-fault');
      assert.throws(() => guard.withPinnedSources(smallPins(), () => { throw sentinel; }), e => e === sentinel); clean();
      let caught = false;
      try { guard.withPinnedSources(smallPins(), () => { throw undefined; }); }
      catch (e) { caught = true; assert.equal(e, undefined); }
      assert(caught); clean(); assert.deepEqual(restored(), smallPins());
    });
    group('entry mismatch and missing file never invoke callback; exit missing file refuses result', () => {
      let invoked = false;
      fs.writeFileSync(ownedFile, 'changed');
      try { assert.throws(() => guard.withPinnedSources(smallPins(), () => { invoked = true; }), /Pinned source changed/); }
      finally { fs.writeFileSync(ownedFile, initial); }
      fs.unlinkSync(ownedFile);
      try { assert.throws(() => guard.withPinnedSources(smallPins(), () => { invoked = true; }), /ENOENT/); }
      finally { fs.writeFileSync(ownedFile, initial); }
      assert.equal(invoked, false); clean();
      try { assert.throws(() => guard.withPinnedSources(smallPins(), () => { fs.unlinkSync(ownedFile); return 42; }), /ENOENT/); }
      finally { fs.writeFileSync(ownedFile, initial); }
      clean(); assert.deepEqual(restored(), smallPins());
    });
    group('exit detects every expected file and preserves callback plus source fault', () => {
      try { assert.throws(() => guard.withPinnedSources(smallPins(), () => { fs.writeFileSync(ownedFile, 'exit-change'); return 42; }), /Pinned source changed/); }
      finally { fs.writeFileSync(ownedFile, initial); }
      const callbackError = Error('callback-and-source-fault');
      try {
        assert.throws(() => guard.withPinnedSources(smallPins(), () => { fs.writeFileSync(ownedFile, 'exit-change'); throw callbackError; }),
          e => e instanceof AggregateError && e.errors[0] === callbackError && /Pinned source changed/.test(e.errors[1].message));
      } finally { fs.writeFileSync(ownedFile, initial); }
      clean(); assert.deepEqual(restored(), smallPins());
    });
    group('boundary validation is not a lock or arbitrary callback rollback', () => {
      let mutated = 0;
      try { assert.throws(() => guard.withPinnedSources(smallPins(), () => { mutated++; fs.writeFileSync(ownedFile, 'changed'); return 42; }), /Pinned source changed/); }
      finally { fs.writeFileSync(ownedFile, initial); }
      assert.equal(mutated, 1, 'Wrapper must not promise rollback of arbitrary callback effects');
      assert.equal(guard.withPinnedSources(smallPins(), () => {
        fs.writeFileSync(ownedFile, 'transient'); fs.writeFileSync(ownedFile, initial); return 7;
      }), 7, 'Transient edit reverted between checks is explicitly outside detection'); clean();
    });
    group('one actual paid plot setup with native chronological idle clock', () => {
      // Prepare ONE leased/built station. Both strict/scoped branches below use
      // this exact accepted snapshot; neither repeats a 24h waiting experiment.
      base = guard.withPinnedSources(pins, () => {
        const cost = plots.stationBuildCost(core.economy.plots, 'tool_bench');
        const recipe = core.recipes.get('axe'); assert(recipe && recipe.station === 'tool_bench');
        const w = core.createWorld({ sourceMode: 'authored', resourceLocationIds: ['settlement'], seedProfile: 'none',
          budgetMode: 'native', stationAccessMode: 'native-plots', plotBudgetMode: 'native', budgetMarketHubLocationId: 'settlement',
          progressionMode: 'native', strategyMode: 'maintained', clockMode: 'native', referenceMode: 'authored',
          intentMode: 'legacy', premiumShare: 0, actionBudgetSeconds: 10, agents: [
            { id: 'owner', tier: 1, role: 'producer', wallet: 1000, professionTier: 1,
              inventory: Object.entries(cost).filter(([id]) => id !== 'silver').map(([id, qty]) => ({ id, qty })) },
            { id: 'user', tier: 1, role: 'producer', wallet: 2000, professionTier: 1,
              inventory: [...Object.entries(recipe.inputs).filter(([id]) => id !== 'silver').map(([id, qty]) => ({ id, qty: qty * 2 })),
                { id: 'pistol', qty: 1, condition: 67 }] }
          ] });
        const lot = stations.location(core.catalogs, 'settlement').cityPlan.plots.find(p => p.open); assert(lot);
        const plotId = plots.plotIdFor('settlement', lot.id);
        const apply = event => {
          const r = activities.applyHour(w, core, { worldActivities: { hourIndex: w.hour,
            events: event ? [{ hour: w.hour, ...event }] : [] } });
          assert.equal(r.rejected, 0); exact(w); return r;
        };
        assert.equal(apply({ id: 'guard_bid', kind: 'plotBid', agentId: 'owner', locationId: 'settlement', objectId: lot.id, amount: 100 }).applied, 1);
        const due = w.activities.plots.plots[plotId].auctionEndsAt;
        assert(due > w.now && due - w.now <= 24 * core.HOUR);
        while (w.now < due) core.step(w, { activeIds: [] });
        apply();
        assert.equal(apply({ id: 'guard_build', kind: 'plotBuild', agentId: 'owner', plotId, station: 'tool_bench' }).applied, 1);
        const object = stations.stationObjects(w, 'settlement').find(o => o.interactive?.plotId === lot.id
          && stations.matchesStation(core.catalogs, o, 'tool_bench')); assert(object);
        w.agents.get('user').stationRefs = { tool_bench: { locationId: 'settlement', objectId: object.id, plotId } };
        assert(core.resolveStation(w, 'user', 'axe').quote.fee > 0);
        assert.equal(budget.coverage(w).complete, true); exact(w);
        return wire(w);
      });
      clean(); return { preparedHours: base.hour, idleClockTicks: base.clock.marketTicks, openingMarks: base.openingMarks };
    });
    function exercise() {
      let w = core.restore(base); assert.deepEqual(wire(w), base);
      core.step(w, { activeIds: ['user'], reservedIds: ['user'], maxEvents: 0 });
      const start = { wallet: w.agents.get('user').wallet, qty: w.agents.get('user').inventory.get('axe') || 0,
        clock: w.clock.marketTicks, records: structuredClone(w.agents.get('user').conditions.get('pistol')) };
      const actor = w.agents.get('user'), phase = w.phaseState;
      const result = core.craft(w, 'user', 'axe'); assert(result.pending);
      assert.equal(w.agents.get('user'), actor); assert.equal(w.phaseState, phase);
      w.phaseState.queue.push({ at: result.finishAt, order: ++w.phaseState.order, agentId: 'user', round: 1, complete: true });
      w.phaseState.queue.sort((a, b) => a.at - b.at || a.order - b.order);
      const pending = wire(w); w = core.restore(JSON.parse(JSON.stringify(pending)));
      assert.deepEqual(wire(w), pending); assert.equal(typeof w.book._moneyBudgetPolicy, 'function');
      const restoredActor = w.agents.get('user'), restoredPhase = w.phaseState;
      core.step(w, { maxEvents: 1 }); assert.equal(w.pendingActions.user, undefined);
      assert.equal(w.agents.get('user'), restoredActor); assert.equal(w.phaseState, restoredPhase);
      const crafts = w.events.filter(e => e.kind === 'craft'); assert.equal(crafts.length, 1);
      assert(crafts[0].fee > 0); assert.equal(w.agents.get('user').wallet, start.wallet - crafts[0].cashCost);
      assert.equal(w.agents.get('user').inventory.get('axe'), start.qty + crafts[0].qty);
      assert.deepEqual(w.agents.get('user').conditions.get('pistol'), start.records);
      const completed = wire(w);
      // Test schedules one craft only; suppress subsequent actor strategy jobs,
      // preserving the genuine native background job and its exact deadline.
      w.phaseState.queue = w.phaseState.queue.filter(job => job.economyClock);
      core.step(w, { maxEvents: 1 }); assert.equal(w.clock.marketTicks, start.clock + 1);
      const clocked = wire(w); assert.deepEqual(wire(core.restore(clocked)), clocked);
      return { pending, completed, clocked, conservation: exact(w) };
    }
    let strict, scoped;
    group('strict versus scoped exact paid pending craft, JSON restart, native clock/RNG/IDs', () => {
      strict = exercise(); scoped = guard.withPinnedSources(pins, exercise);
      assert.deepEqual(scoped, strict); clean();
      return { pendingStateHash: hash(JSON.stringify(strict.pending)), finalStateHash: hash(JSON.stringify(strict.clocked)),
        fee: strict.completed.events.find(e => e.kind === 'craft').fee, cashGap: 0, itemGap: 0 };
    });
    group('actual budget restore refuses missing consumed pin without filesystem fallback', () => {
      const missing = { ...pins }; assert(Object.hasOwn(missing, 'tools/reward-world-runtime.js'));
      delete missing['tools/reward-world-runtime.js'];
      assert.throws(() => guard.withPinnedSources(missing, () => core.restore(base)), /Consumed source is not pinned: tools\/reward-world-runtime\.js/);
      clean(); assert.deepEqual(wire(core.restore(base)), base);
    });
    group('strict current-source restore rejects real owned fixture tamper; scoped exit also rejects', () => {
      const source = path.join(ROOT, 'data/kromka/quests.json'), bytes = fs.readFileSync(source);
      try {
        fs.appendFileSync(source, '\n');
        assert.throws(() => core.restore(base), /source files changed since the accepted opening/);
      } finally { fs.writeFileSync(source, bytes); }
      assert.deepEqual(wire(core.restore(base)), base); clean();
      try {
        assert.throws(() => guard.withPinnedSources(pins, () => {
          fs.appendFileSync(source, '\n');
          // Cached lookup is conditional on immutable-run discipline. It may
          // return in-scope, but a changed exit cannot accept the result.
          return core.restore(base);
        }), /Pinned source changed: data\/kromka\/quests\.json/);
      } finally { fs.writeFileSync(source, bytes); }
      clean(); assert.deepEqual(wire(core.restore(base)), base);
      assert.deepEqual(guard.withPinnedSources(pins, () => wire(core.restore(base))), base);
    });
    const afterSources = closure(); assert.deepEqual(afterSources, beforeSources);
    for (const [file, expected] of Object.entries(pins)) assert.equal(sha(path.join(ROOT, file)), expected);
    return { schema: 'roa.rewardWorldSourceGuardCheck.v1', status: 'pass', node: process.version,
      groups: results, count: results.length, sourceHashes: beforeSources, sourceHashesAfter: afterSources,
      sourceChanged: [], candidateVersion: { guard: sha(path.join(ROOT, 'tools/reward-world-source-guard.js')),
        budget: sha(path.join(ROOT, 'tools/reward-world-budget.js')) },
      interpretation: 'Scoped source lookup preserves exact current-version native behavior. Not a speed measurement, filesystem lock, arbitrary callback rollback, security guarantee or equilibrium evidence.' };
  } finally {
    // Exact known files only; never recursively clean Temp or a workspace.
    if (fs.existsSync(ownedFile)) fs.unlinkSync(ownedFile);
    fs.rmdirSync(ownedDir);
  }
}
module.exports = { run, runIsolated, disposable };
if (require.main === module) {
  if (!process.argv.includes('--isolated')) {
    assert.equal(process.argv.length, 2, 'Default check isolates itself; --pins/--result are child-only');
    runIsolated();
  } else {
    const isolation = disposable();
    const pinsFile = process.argv.find(arg => arg.startsWith('--pins='))?.slice(7);
    const resultFile = process.argv.find(arg => arg.startsWith('--result='))?.slice(9);
    assert(pinsFile && resultFile, 'Isolated child requires its pins and result paths');
    assert.equal(fs.realpathSync(path.resolve(pinsFile)), isolation.pinFile);
    assert.equal(path.resolve(resultFile), path.join(isolation.root, RESULT_FILE));
    const result = run({ pins: JSON.parse(fs.readFileSync(isolation.pinFile, 'utf8')) });
    fs.writeFileSync(path.resolve(resultFile), JSON.stringify(result, null, 2) + '\n', { flag: 'wx' });
    console.log(`check-reward-world-source-guard: PASS (${result.count} new behavioral groups; exact strict/scoped native state)`);
  }
}
