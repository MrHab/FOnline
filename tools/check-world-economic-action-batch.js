#!/usr/bin/env node
'use strict';

// Exercises the production Socket.IO wrapper, batch scheduler and joint
// journal against disposable files. Only sockets and timer scheduling are fake.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const { createRuntime } = require('./check-world-economic-mutation');

const source = fs.readFileSync(path.join(__dirname, '../server.js'), 'utf8');
function production(name) {
  const start = source.indexOf(`function ${name}(`), end = source.indexOf('\n}', start);
  assert(start >= 0 && end > start, name);
  return source.slice(start, end + 2);
}

function createRuntimeVM() {
  const r = createRuntime();
  const c = r.context;
  const timers = [];
  c.setTimeout = (callback, delay) => {
    assert.equal(delay, 16);
    timers.push(callback);
    return { unref() {} };
  };
  vm.runInContext('const serverEconomicActionBatchQueue = []; '
    + 'const serverEconomicActionsQueuedBySocket = new Map(); '
    + 'let serverEconomicActionBatchTimer = null;', c);
  for (const name of ['serverQueueWorldEconomicActionBatch', 'serverFlushWorldEconomicActionBatch',
    'serverWorldTaskReplaySim'])
    vm.runInContext(production(name), c);
  return {
    ...r, timers,
    flush() {
      assert(timers.length, 'No scheduled batch');
      timers.shift()();
    },
    pending() { return vm.runInContext('serverEconomicActionBatchQueue.length', c); },
    socketCount(id) { return vm.runInContext(`serverEconomicActionsQueuedBySocket.get(${JSON.stringify(id)}) || 0`, c); }
  };
}

function addPlayer(r, index) {
  const id = `socket_batch_${index}`, userId = `user_batch_${index}`, characterId = `char_batch_${index}`;
  const player = { id, userId, characterId, marksOnAccount: true,
    inventory: [{ id: 'silver', qty: 10 }] };
  r.players.set(id, player);
  r.savesDb.accounts[userId] = { marks: 10, sin: 0 };
  r.savesDb.characters[userId] = { [characterId]: {
    state: { inventory: {} }, updatedAt: 1, summary: {} } };
  r.context.io.sockets.sockets.set(id, { emit() {} });
  return player;
}

function registerPayout(r, player, replies, claimed) {
  const handlers = new Map(), socket = { id: player.id, on: (event, handler) => handlers.set(event, handler) };
  r.context.serverOnWorldEconomicAction(socket, 'worldTaskAction', (_data, ack) => {
    if (claimed.has(player.id)) {
      ack({ ok: true, replay: true, amount: 1, sim: r.context.serverWorldTaskReplaySim() });
      return;
    }
    claimed.add(player.id);
    player.inventory[0].qty++;
    r.world.sites.fixture.stockpile.silver--;
    r.sim.save(true);
    r.context.persistActivePlayerState(player);
    ack({ ok: true, amount: 1 });
  }, { batched: true, persistSuccessfulAck: false });
  return () => handlers.get('worldTaskAction')({ action: 'claim', requestId: player.id }, payload => {
    replies.push({ player, payload });
  });
}

function assertSavedPayouts(r, players) {
  const saved = r.read('saves');
  for (const player of players) {
    assert.equal(saved.accounts[player.userId].marks, 11, player.id);
    assert.equal(player.inventory[0].qty, 11, player.id);
  }
  assert.equal(r.read('world').sites.fixture.stockpile.silver, 200 - players.length);
  assert.equal(saved.monetaryLedger.totals.issued, 0);
  assert.equal(saved.monetaryLedger.totals.burned, 0);
}

function tickCohort() {
  const r = createRuntimeVM();
  try {
    const players = Array.from({ length: 32 }, (_, index) => addPlayer(r, index));
    r.context.persistSaves({ audit: true });
    const before = r.store.metrics().commits;
    let notified = 0;
    r.context.serverRunWorldEconomicMutation([], () => {
      for (const player of players) {
        player.inventory[0].qty++;
        r.world.sites.fixture.stockpile.silver--;
        r.sim.save(true);
        r.context.persistActivePlayerState(player);
        r.context.serverAfterEconomicCommit(() => {
          notified++;
          assert.equal(r.read('saves').accounts[player.userId].marks, 11);
          assert.equal(r.read('world').sites.fixture.stockpile.silver, 168);
        });
      }
      assert.equal(notified, 0, 'Tick notification escaped before joint acceptance');
      assert.equal(r.store.metrics().commits, before);
    });
    assert.equal(r.store.metrics().commits, before + 1);
    assert.equal(notified, 32);
    assertSavedPayouts(r, players);
    return { players: 32, commits: 1, notificationsAfterCommit: 32 };
  } finally { r.cleanup(); }
}

function hundredClaims() {
  const r = createRuntimeVM(), replies = [], claimed = new Set();
  try {
    const players = Array.from({ length: 100 }, (_, index) => addPlayer(r, index));
    r.context.persistSaves({ audit: true });
    r.writes.length = 0;
    const before = r.store.metrics().commits;
    const sends = players.map(player => registerPayout(r, player, replies, claimed));
    sends.forEach(send => send());
    assert.equal(r.pending(), 100);
    assert.equal(replies.length, 0, 'ACK escaped before journal acceptance');
    assert.equal(r.store.metrics().commits, before);
    r.flush();
    assert.equal(r.pending(), 36);
    assert.equal(replies.length, 64);
    assert.equal(r.store.metrics().commits, before + 1);
    for (const { player, payload } of replies) {
      assert.equal(payload.ok, true);
      assert.equal(payload.amount, 1);
      assert.equal(r.read('saves').accounts[player.userId].marks, 11);
    }
    r.flush();
    assert.equal(replies.length, 100);
    assert.equal(r.store.metrics().commits, before + 2);
    assert.equal(r.context.activePlayerPersistenceMetrics.rowsStaged, 100);
    assertSavedPayouts(r, players);
    const writes = r.writes.length, commits = r.store.metrics().commits;
    let replayBuilds = 0;
    const publicState = r.sim.publicState.bind(r.sim);
    r.sim.publicState = () => { replayBuilds++; return publicState(); };
    sends.forEach(send => send());
    assert.equal(replies.length, 100);
    r.flush(); r.flush();
    assert.equal(replies.length, 200);
    assert(replies.slice(100).every(row => row.payload.ok && row.payload.replay));
    assert.equal(r.writes.length, writes, 'Cached replay wrote files');
    assert.equal(r.store.metrics().commits, commits, 'Cached replay committed state');
    assert.equal(replayBuilds, 2, '100 replay packets must build one public world state per 64-job batch');
    assertSavedPayouts(r, players);
    return { players: players.length, commits: commits - before, replayCommits: 0,
      replayPublicBuilds: replayBuilds,
      stagedRows: r.context.activePlayerPersistenceMetrics.rowsStaged };
  } finally { r.cleanup(); }
}

function replayCacheInvalidation() {
  const r = createRuntimeVM(), replies = [];
  try {
    const player = addPlayer(r, 0);
    const handlers = new Map(), socket = { id: player.id,
      on: (event, handler) => handlers.set(event, handler) };
    let builds = 0;
    const publicState = r.sim.publicState.bind(r.sim);
    r.sim.publicState = () => { builds++; return publicState(); };
    r.context.serverOnWorldEconomicAction(socket, 'worldTaskAction', (data, ack) => {
      if (data.action === 'replay') {
        ack({ ok: true, sim: r.context.serverWorldTaskReplaySim() });
      } else if (data.action === 'saveWorld') {
        r.world.sites.fixture.stockpile.silver++;
        r.sim.save(true);
        ack({ ok: true });
      } else if (data.action === 'freshInvalidation') {
        // The production fresh world-task branch clears a cached replay view
        // before running a new action, even when no save was requested yet.
        r.context.serverEconomicMutationFrame.worldTaskReplaySim = null;
        ack({ ok: true });
      }
    }, { batched: true, persistSuccessfulAck: false });
    const send = action => handlers.get('worldTaskAction')({ action }, payload => replies.push(payload));
    const before = r.store.metrics().commits;
    for (const action of ['replay', 'replay', 'saveWorld', 'replay',
      'freshInvalidation', 'replay', 'replay']) send(action);
    assert.equal(replies.length, 0);
    r.flush();
    assert.equal(replies.length, 7);
    assert(replies.every(row => row.ok));
    assert.equal(builds, 3, 'World revision and fresh action must each invalidate the replay view');
    assert.equal(replies[0].sim, replies[1].sim, 'Same revision rebuilt the replay view');
    assert.notEqual(replies[1].sim, replies[3].sim, 'World save reused stale replay view');
    assert.notEqual(replies[3].sim, replies[5].sim, 'Fresh action reused stale replay view');
    assert.equal(replies[5].sim, replies[6].sim, 'Unchanged final replay view rebuilt');
    assert.equal(r.store.metrics().commits, before + 1);
    assert.equal(r.read('world').sites.fixture.stockpile.silver, 201);
    return { sameRevisionBuilds: 1, afterWorldSaveBuilds: 1, afterFreshActionBuilds: 1 };
  } finally { r.cleanup(); }
}

function preprepareFailure() {
  const r = createRuntimeVM(), replies = [], claimed = new Set();
  try {
    const players = Array.from({ length: 3 }, (_, index) => addPlayer(r, index));
    r.context.persistSaves({ audit: true });
    const sends = players.map(player => registerPayout(r, player, replies, claimed));
    const before = r.store.metrics().commits;
    r.fault('before-journal', true);
    sends.forEach(send => send());
    assert.equal(replies.length, 0);
    r.flush();
    assert.equal(replies.length, 3);
    assert(replies.every(row => row.payload.ok === false));
    assert.equal(r.store.metrics().commits, before);
    assert.equal(r.context.SERVER_PENDING_PLAYER_PERSISTENCE.size, 3);
    assert.equal(r.read('world').sites.fixture.stockpile.silver, 200);
    assert.equal(r.read('saves').accounts[players[0].userId].marks, 10);
    r.clearFault();
    const oldReplies = replies.length;
    sends.forEach(send => send());
    r.flush();
    assert.equal(replies.length, oldReplies + 3);
    assert(replies.slice(oldReplies).every(row => row.payload.ok && row.payload.replay));
    assert.equal(r.store.metrics().commits, before + 1, 'Pending batch retry must be one joint write');
    assert.equal(r.context.SERVER_PENDING_PLAYER_PERSISTENCE.size, 0);
    assertSavedPayouts(r, players);
    return { rejected: 3, retryCommits: 1 };
  } finally { r.cleanup(); }
}

function acceptedJournalFault() {
  const r = createRuntimeVM(), replies = [], claimed = new Set();
  try {
    const players = Array.from({ length: 3 }, (_, index) => addPlayer(r, index));
    r.context.persistSaves({ audit: true });
    const sends = players.map(player => registerPayout(r, player, replies, claimed));
    r.fault('before-saves', true);
    sends.forEach(send => send());
    r.flush();
    assert.equal(replies.length, 3);
    assert(replies.every(row => row.payload.ok && !row.payload.replay));
    assert.equal(r.store.needsRecovery(), true);
    assert.equal(r.read('saves').accounts[players[0].userId].marks, 10);
    r.clearFault();
    sends.forEach(send => send());
    r.flush();
    assert.equal(r.store.needsRecovery(), false);
    assert(replies.slice(3).every(row => row.payload.ok && row.payload.replay));
    assertSavedPayouts(r, players);
    assert.equal(r.context.SERVER_PENDING_PLAYER_PERSISTENCE.size, 0);
    return { accepted: 3, replayed: 3 };
  } finally { r.cleanup(); }
}

function staleHolderBarrier() {
  const r = createRuntimeVM(), replies = [], claimed = new Set();
  try {
    const player = addPlayer(r, 0);
    r.context.persistSaves({ audit: true });
    const send = registerPayout(r, player, replies, claimed);
    r.fault('before-journal', true);
    send(); r.flush();
    assert.equal(replies[0].payload.ok, false);
    r.players.delete(player.id);
    r.clearFault();
    const handlers = new Map(), socket = { id: 'reconnected_reader', on: (name, handler) => handlers.set(name, handler) };
    r.context.serverOnWorldEconomicAction(socket, 'worldTaskAction', (_data, ack) => {
      ack({ ok: true, replay: true, seenMarks: r.savesDb.accounts[player.userId].marks });
    }, { batched: true, persistSuccessfulAck: false });
    handlers.get('worldTaskAction')({}, payload => replies.push({ player, payload }));
    r.flush();
    assert.equal(replies[1].payload.seenMarks, 11);
    assert.equal(r.read('saves').accounts[player.userId].marks, 11);
    assert.equal(r.read('world').sites.fixture.stockpile.silver, 199);
    assert.equal(r.context.SERVER_PENDING_PLAYER_PERSISTENCE.size, 0);
    return { seenMarks: 11 };
  } finally { r.cleanup(); }
}

function queueBoundsAndSync() {
  const r = createRuntimeVM(), replies = [];
  try {
    const initialCommits = r.store.metrics().commits;
    const register = id => {
      const handlers = new Map(), socket = { id, on: (event, handler) => handlers.set(event, handler) };
      r.context.serverOnWorldEconomicAction(socket, 'worldTaskAction', (_data, ack) => ack({ ok: true }),
        { batched: true, persistSuccessfulAck: false });
      return () => handlers.get('worldTaskAction')({}, payload => replies.push(payload));
    };
    const first = register('socket_0');
    for (let i = 0; i < 8; i++) first();
    assert.equal(r.socketCount('socket_0'), 8);
    first();
    assert.equal(replies.length, 1);
    assert.equal(replies[0].ok, false);
    for (let index = 1; index < 128; index++) {
      const send = register(`socket_${index}`);
      for (let i = 0; i < 8; i++) send();
    }
    assert.equal(r.pending(), 1024);
    register('socket_overflow')();
    assert.equal(replies.length, 2);
    assert.equal(replies[1].ok, false);
    r.flush();
    assert.equal(r.pending(), 960);
    assert.equal(replies.length, 66, 'A batch exceeded 64 jobs');
    while (r.pending()) r.flush();
    assert.equal(replies.length, 1026);
    assert.equal(replies.filter(row => row.ok === true).length, 1024);
    assert.equal(r.store.metrics().commits, initialCommits, 'Read-only queue emitted a write');

    const handlers = new Map(), socket = { id: 'socket_promise', on: (event, handler) => handlers.set(event, handler) };
    r.context.serverOnWorldEconomicAction(socket, 'worldTaskAction', (_data, ack) => {
      ack({ ok: true });
      return Promise.resolve();
    }, { batched: true, persistSuccessfulAck: false });
    const before = replies.length;
    handlers.get('worldTaskAction')({}, payload => replies.push(payload));
    r.flush();
    assert.equal(replies.length, before + 1);
    assert.equal(replies[before].ok, false, 'Promise handler ACKed as committed');
    assert.equal(r.store.metrics().commits, initialCommits);
    return { perSocket: 8, global: 1024, perFrame: 64, rejectedPromises: 1 };
  } finally { r.cleanup(); }
}

const result = { tickCohort: tickCohort(), hundredClaims: hundredClaims(), preprepareFailure: preprepareFailure(),
  acceptedJournalFault: acceptedJournalFault(), staleHolderBarrier: staleHolderBarrier(),
  queueBoundsAndSync: queueBoundsAndSync(), replayCacheInvalidation: replayCacheInvalidation() };
console.log(`PASS world economic action batch ${JSON.stringify(result)}`);
