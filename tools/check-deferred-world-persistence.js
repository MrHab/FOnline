'use strict';
const assert = require('node:assert/strict'), fs = require('node:fs'), path = require('node:path'), vm = require('node:vm');
const { createRuntime } = require('./check-world-economic-mutation');
const { createCoalescedWriter } = require('../src/server/coalesced-writer');
const source = fs.readFileSync(path.join(__dirname, '../server.js'), 'utf8');
const names = ['scheduleServerGroundDropPersist', 'scheduleServerArtifactBirthPersist',
  'scheduleServerPublicEventPersist', 'scheduleServerTerritoryPersist'];
function fixture() {
  const r = createRuntime(), c = r.context, timers = new Map(), errors = [];
  let now = 0, serial = 0;
  c.persistSaves.deferredWriter = createCoalescedWriter(() => c.persistSaves(), { delayMs: 1500,
    setTimer(fn, ms) { const id = { serial: ++serial, unref() {} }; timers.set(id, { at: now + ms, fn }); return id; },
    clearTimer(id) { timers.delete(id); }, onDeferredError: error => errors.push(error.message) });
  for (const name of names) {
    const start = source.indexOf('\nfunction ' + name + '('), end = source.indexOf('\n}', start);
    assert(start >= 0 && end > start); vm.runInContext(source.slice(start + 1, end + 2), c);
  }
  return { ...r, c, timers, errors,
    advance(ms) { now += ms; for (const [id, t] of [...timers]) if (t.at <= now) { timers.delete(id); t.fn(); } },
    scheduleAll() { for (const name of names) c[name](); },
    journalWrites: () => r.writes.filter(row => row.component === 'journal').length };
}
{
  const r = fixture(); try {
    r.c.scheduleServerGroundDropPersist(); r.advance(600);
    for (const name of names.slice(1)) r.c[name]();
    r.savesDb.deferredFixture = { ground: 1, artifacts: 2, events: 3, territory: 4 };
    assert.equal(r.timers.size, 1, 'Domains queued duplicate complete snapshots');
    r.advance(899); assert.equal(r.journalWrites(), 0);
    r.advance(1); assert.equal(r.journalWrites(), 1, 'A later request extended the first deadline');
    assert.deepEqual(r.read('saves').deferredFixture, r.savesDb.deferredFixture);
    r.advance(1500); assert.equal(r.journalWrites(), 1);
  } finally { r.cleanup(); }
}
{
  const r = fixture(); try {
    r.scheduleAll(); r.c.persistSaves();
    assert.equal(r.timers.size, 0, 'An accepted complete snapshot left a redundant deferred write');
    assert.equal(r.journalWrites(), 1); r.advance(2000); assert.equal(r.journalWrites(), 1);
  } finally { r.cleanup(); }
}
{
  const r = fixture(); try {
    r.scheduleAll(); r.fault('before-journal', true);
    assert.throws(() => r.c.persistSaves(), /Injected/);
    assert.equal(r.timers.size, 1, 'An unaccepted commit discarded pending world changes');
    r.clearFault(); r.advance(1500); assert.equal(r.journalWrites(), 1); assert.equal(r.errors.length, 0);
  } finally { r.cleanup(); }
}
{
  const r = fixture(); try {
    r.savesDb.deferredFixture = { accepted: 'journal', value: 9 };
    r.scheduleAll(); r.fault('before-saves');
    assert.equal(r.c.persistSaves(), true, 'A durable prepared intent was rejected');
    assert.equal(r.store.needsRecovery(), true); assert.equal(r.timers.size, 0);
    r.clearFault(); r.c.serverRequireStateRecovery();
    assert.equal(r.store.needsRecovery(), false);
    assert.deepEqual(r.read('saves').deferredFixture, r.savesDb.deferredFixture);
    r.advance(2000); assert.equal(r.journalWrites(), 1, 'Recovery created another economic intent');
  } finally { r.cleanup(); }
}
{
  const r = fixture(); try {
    r.scheduleAll();
    r.c.serverRunWorldEconomicMutation([], () => {
      r.c.persistSaves();
      assert.equal(r.timers.size, 1, 'An uncommitted economic frame cancelled persistence early');
      assert.equal(r.journalWrites(), 0);
    });
    assert.equal(r.journalWrites(), 1); assert.equal(r.timers.size, 0);
  } finally { r.cleanup(); }
}
{
  const r = fixture(); try {
    r.scheduleAll(); r.fault('before-journal', true); r.advance(1500);
    assert.equal(r.errors.length, 1); assert.equal(r.journalWrites(), 0);
    r.clearFault(); r.scheduleAll(); r.advance(1500); assert.equal(r.journalWrites(), 1);
  } finally { r.cleanup(); }
}
console.log('Deferred world persistence PASS: four domains share the earliest deadline; accepted complete saves cancel duplicates, rejected/unfinished frames retain pending writes, durable intent recovery and deferred error retry preserve exact disk snapshots.');
