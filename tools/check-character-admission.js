#!/usr/bin/env node
'use strict';

// Production admission and economic frame with a real temporary durable
// journal. Only the large join transport/auth payload is replaced by a stub.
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

function createAdmissionRuntime() {
  const r = createRuntime(), c = r.context;
  const sockets = new Map(), timers = [];
  r.players.delete(r.player.id);
  r.room.sockets = new Set();
  r.room.emptySince = 123;
  c.activeAccountSockets = new Map();
  c.activeCharacterSockets = new Map();
  c.recentCharacterLeases = new Map();
  c.normalizeClientInstanceId = value => String(value || '');
  c.makeCharacterLeaseId = (() => { let next = 0; return () => `lease_${++next}`; })();
  c.socketIsLive = id => sockets.get(id)?.connected === true;
  c.setTimeout = (callback, delay) => {
    assert.equal(delay, 16);
    timers.push(callback);
    return { unref() {} };
  };
  vm.runInContext('const serverEconomicActionBatchQueue = []; '
    + 'const serverEconomicActionsQueuedBySocket = new Map(); '
    + 'let serverEconomicActionBatchTimer = null;', c);
  for (const name of ['serverQueueWorldEconomicActionBatch', 'serverFlushWorldEconomicActionBatch'])
    vm.runInContext(production(name), c);
  c.usersDb = { version: 1, users: { one: { id: 'user_one' } },
    sessions: { token_one: { login: 'one', activeSocketId: '',
      deviceType: 'desktop', controlType: 'keyboard_mouse', lastSeenAt: 1 } } };
  const auth = { login: 'one', user: c.usersDb.users.one, session: c.usersDb.sessions.token_one };
  for (const name of ['persistUsers', 'setActiveCharacterLock', 'serverBeginCharacterAdmission'])
    vm.runInContext(production(name), c);
  c.persistSaves({ includeUsers: true, audit: true });
  r.writes.length = 0;

  function socket(id) {
    const handlers = new Map(), events = [];
    const row = { id, connected: true, handlers, events,
      on(name, handler) { handlers.set(name, handler); },
      join(roomId) { events.push({ type: 'socket.join', roomId }); },
      to(roomId) { return { emit(name, payload) { events.push({ type: name, roomId, payload }); } }; }
    };
    sockets.set(id, row);
    return row;
  }

  function registerJoin(sock, onAdmitted = () => {}, options = {}) {
    c.serverOnWorldEconomicAction(sock, 'join', (_data, ack) => {
      const existing = r.players.get(sock.id);
      if (existing) return ack({ ok: true, alreadyJoined: true, leaseId: existing.characterLeaseId });
      const other = c.activeAccountSockets.get(auth.login);
      if (other && other !== sock.id && c.socketIsLive(other))
        return ack({ ok: false, code: 'session-busy' });
      const admission = c.serverBeginCharacterAdmission(sock, auth, r.room, 'char_one',
        'token_one', `instance_${sock.id}`, 'desktop', 'keyboard_mouse');
      const p = { id: sock.id, userId: 'user_one', characterId: 'char_one',
        characterLeaseId: admission.characterLeaseId, marksOnAccount: true,
        inventory: [{ id: 'silver', qty: Number(r.savesDb.accounts.user_one.marks) }],
        roomId: r.room.id };
      admission.register(p);
      onAdmitted(p);
      ack({ ok: true, leaseId: p.characterLeaseId,
        marks: c.serverInventoryQty(p.inventory, 'silver') });
      c.serverAfterEconomicCommit(() => sock.to(r.room.id).emit('playerJoined', { id: p.id }));
    }, options);
    return callback => sock.handlers.get('join')({}, callback);
  }

  return { ...r, c, auth, sockets, socket, registerJoin,
    flush() { assert(timers.length, 'No queued join flush'); timers.shift()(); } };
}

function beforePrepareAndRetry() {
  const r = createAdmissionRuntime(), replies = [], first = r.socket('first');
  try {
    const oldSession = { ...r.auth.session };
    const start = r.store.metrics().commits;
    const sendFirst = r.registerJoin(first, p => {
      r.c.serverInventoryRemove(p, 'silver', 10);
      r.world.sites.fixture.stockpile.silver += 10;
      r.sim.save(true);
    });
    r.fault('before-journal', true);
    sendFirst(payload => replies.push(payload));
    assert.equal(replies.length, 1);
    assert.equal(replies[0].ok, false);
    assert.equal(first.events.length, 0, 'Failed admission published success');
    assert.equal(r.players.has(first.id), false, 'Failed admission left a visible player');
    assert.equal(r.room.sockets.has(first.id), false, 'Failed admission left room membership');
    assert.equal(r.room.emptySince, 123);
    assert.equal(r.c.activeAccountSockets.size, 0);
    assert.equal(r.c.activeCharacterSockets.size, 0);
    assert.deepEqual(r.auth.session, oldSession);
    assert.equal(r.store.metrics().commits, start);
    assert.equal(r.read('users').sessions.token_one.activeSocketId, '');
    assert.equal(r.read('saves').accounts.user_one.marks, 100);
    assert.equal(r.read('world').sites.fixture.stockpile.silver, 200);
    assert.equal(r.c.SERVER_PENDING_PLAYER_PERSISTENCE.size, 1);
    const pending = [...r.c.SERVER_PENDING_PLAYER_PERSISTENCE][0];
    assert.equal(r.c.serverInventoryQty(pending.inventory, 'silver'), 90);
    r.clearFault();

    const retry = r.socket('retry');
    let sawDurableMarks = -1, sawDurableWorld = -1;
    const sendRetry = r.registerJoin(retry, p => {
      sawDurableMarks = r.read('saves').accounts.user_one.marks;
      sawDurableWorld = r.read('world').sites.fixture.stockpile.silver;
      assert.equal(r.c.serverInventoryQty(p.inventory, 'silver'), 90);
    });
    sendRetry(payload => replies.push(payload));
    assert.equal(sawDurableMarks, 90, 'Retry loaded stale account before detached holder drained');
    assert.equal(sawDurableWorld, 210, 'Retry loaded stale world before detached holder drained');
    assert.equal(replies[1].ok, true);
    assert.equal(replies[1].marks, 90);
    assert.equal(retry.events.filter(row => row.type === 'socket.join').length, 1);
    assert.equal(retry.events.filter(row => row.type === 'playerJoined').length, 1);
    assert.equal(r.read('users').sessions.token_one.activeSocketId, retry.id);
    assert.equal(r.read('saves').accounts.user_one.marks, 90);
    assert.equal(r.read('world').sites.fixture.stockpile.silver, 210);
    assert.equal(r.c.SERVER_PENDING_PLAYER_PERSISTENCE.size, 0);
    assert.equal(r.store.metrics().commits, start + 2,
      'Retry should drain pending holder then commit admission, with no second debit');
    return { failedAck: 1, pendingDrainCommits: 1, admittedMarks: 90 };
  } finally { r.cleanup(); }
}

function acceptedJournalRecovery(stage) {
  const r = createAdmissionRuntime(), replies = [], sock = r.socket('accepted');
  try {
    const send = r.registerJoin(sock, p => {
      r.c.serverInventoryRemove(p, 'silver', 10);
      r.world.sites.fixture.stockpile.silver += 10;
      r.sim.save(true);
    });
    r.fault(stage, true);
    send(payload => replies.push(payload));
    assert.equal(replies.length, 1);
    assert.equal(replies[0].ok, true, 'Accepted journal was rejected');
    assert.equal(r.store.needsRecovery(), true);
    assert.equal(sock.events.filter(row => row.type === 'socket.join').length, 1);
    assert.equal(sock.events.filter(row => row.type === 'playerJoined').length, 1);
    assert.equal(r.read('users').sessions.token_one.activeSocketId, '',
      'Admission session was published outside the accepted journal');
    assert.equal(r.read('saves').accounts.user_one.marks, stage === 'before-users' ? 90 : 100);
    const journal = JSON.parse(fs.readFileSync(r.files.journal, 'utf8'));
    assert.deepEqual(journal.components, ['world', 'saves', 'users'],
      'Admission journal omitted a joint state component');
    r.clearFault();
    r.c.serverRequireStateRecovery();
    assert.equal(r.store.needsRecovery(), false);
    assert.equal(r.read('users').sessions.token_one.activeSocketId, sock.id);
    assert.equal(r.read('saves').accounts.user_one.marks, 90);
    assert.equal(r.read('world').sites.fixture.stockpile.silver, 210);
    assert.equal(r.c.SERVER_PENDING_PLAYER_PERSISTENCE.size, 0);
    return { stage, acceptedAck: 1, recoveredMarks: 90 };
  } finally { r.cleanup(); }
}

function liveLeaseAndIdempotentSocket() {
  const r = createAdmissionRuntime(), replies = [], first = r.socket('first'), second = r.socket('second');
  try {
    const sendFirst = r.registerJoin(first);
    const sendSecond = r.registerJoin(second);
    sendFirst(payload => replies.push(payload));
    sendFirst(payload => replies.push(payload));
    sendSecond(payload => replies.push(payload));
    assert.equal(replies[0].ok, true);
    assert.equal(replies[1].ok, true);
    assert.equal(replies[1].alreadyJoined, true);
    assert.equal(replies[1].leaseId, replies[0].leaseId);
    assert.equal(replies[2].ok, false);
    assert.equal(replies[2].code, 'session-busy');
    assert.equal(r.players.size, 3);
    assert.equal(r.c.activeAccountSockets.get('one'), first.id);
    assert.equal(r.c.activeCharacterSockets.get('char_one').socketId, first.id);
    assert.equal(first.events.filter(row => row.type === 'socket.join').length, 1);
    assert.equal(second.events.length, 0);
    assert.equal(r.read('users').sessions.token_one.activeSocketId, first.id);
    return { sameSocketReplay: true, competingSocketRejected: true };
  } finally { r.cleanup(); }
}

function disconnectedQueuedJoin() {
  const r = createAdmissionRuntime(), replies = [], sock = r.socket('queued');
  try {
    let entered = 0;
    const send = r.registerJoin(sock, () => { entered++; }, { batched: true });
    const before = r.store.metrics().commits;
    send(payload => replies.push(payload));
    assert.equal(entered, 0);
    sock.connected = false;
    r.flush();
    assert.equal(entered, 0, 'Disconnected queued join entered admission');
    assert.equal(replies.length, 0, 'Disconnected socket received an ACK');
    assert.equal(sock.events.length, 0);
    assert.equal(r.players.has(sock.id), false);
    assert.equal(r.room.sockets.has(sock.id), false);
    assert.equal(r.c.activeAccountSockets.size, 0);
    assert.equal(r.c.activeCharacterSockets.size, 0);
    assert.equal(r.store.metrics().commits, before);
    sock.connected = true;
    send(payload => replies.push(payload));
    r.flush();
    assert.equal(entered, 1);
    assert.equal(replies.length, 1);
    assert.equal(replies[0].ok, true);
    assert.equal(sock.events.filter(row => row.type === 'socket.join').length, 1);
    return { disconnectedSkipped: true, subsequentJoinAccepted: true };
  } finally { r.cleanup(); }
}

function hundredBatchedAdmissions() {
  const r = createAdmissionRuntime(), replies = [];
  try {
    const sends = [];
    for (let index = 0; index < 100; index++) {
      const id = `crowd_socket_${index}`, userId = `crowd_user_${index}`;
      const characterId = `crowd_character_${index}`, token = `crowd_token_${index}`;
      const login = `crowd_login_${index}`, sock = r.socket(id);
      r.savesDb.accounts[userId] = { marks: 10, sin: 0 };
      r.savesDb.characters[userId] = { [characterId]: {
        state: { inventory: {} }, updatedAt: 1, summary: {} } };
      const user = { id: userId }, session = { login, activeSocketId: '' };
      r.c.usersDb.users[login] = user;
      r.c.usersDb.sessions[token] = session;
      const auth = { login, user, session };
      r.c.serverOnWorldEconomicAction(sock, 'join', (_data, ack) => {
        const admission = r.c.serverBeginCharacterAdmission(sock, auth, r.room,
          characterId, token, `instance_${index}`, 'desktop', 'keyboard_mouse');
        const p = { id, userId, characterId, characterLeaseId: admission.characterLeaseId,
          marksOnAccount: true, inventory: [{ id: 'silver', qty: 10 }], roomId: r.room.id };
        admission.register(p);
        ack({ ok: true, id, marks: 10, leaseId: p.characterLeaseId });
        r.c.serverAfterEconomicCommit(() => sock.to(r.room.id).emit('playerJoined', { id }));
      }, { batched: true });
      sends.push(() => sock.handlers.get('join')({}, payload => replies.push(payload)));
    }
    r.c.persistSaves({ includeUsers: true, audit: true });
    const before = r.store.metrics().commits;
    sends.forEach(send => send());
    assert.equal(replies.length, 0);
    assert.equal(r.room.sockets.size, 0);
    assert.equal(r.c.activeAccountSockets.size, 0);
    r.flush();
    assert.equal(replies.length, 64);
    assert.equal(r.store.metrics().commits, before + 1);
    r.flush();
    assert.equal(replies.length, 100);
    assert.equal(r.store.metrics().commits, before + 2);
    assert(replies.every(row => row.ok && row.marks === 10));
    assert.equal(new Set(replies.map(row => row.leaseId)).size, 100);
    assert.equal(r.room.sockets.size, 100);
    assert.equal(r.c.activeAccountSockets.size, 100);
    assert.equal(r.c.activeCharacterSockets.size, 100);
    const saves = r.read('saves'), users = r.read('users');
    for (let index = 0; index < 100; index++) {
      const id = `crowd_socket_${index}`, userId = `crowd_user_${index}`;
      const token = `crowd_token_${index}`, sock = r.sockets.get(id);
      assert.equal(saves.accounts[userId].marks, 10);
      assert.equal(users.sessions[token].activeSocketId, id);
      assert.equal(sock.events.filter(row => row.type === 'socket.join').length, 1);
      assert.equal(sock.events.filter(row => row.type === 'playerJoined').length, 1);
    }
    return { admissions: 100, commits: 2, groupSizes: [64, 36] };
  } finally { r.cleanup(); }
}

function failedBatchedAdmissions() {
  const r = createAdmissionRuntime(), replies = [];
  try {
    const sends = [];
    for (let index = 0; index < 3; index++) {
      const id = `failed_socket_${index}`, userId = `failed_user_${index}`;
      const characterId = `failed_character_${index}`, token = `failed_token_${index}`;
      const login = `failed_login_${index}`, sock = r.socket(id);
      r.savesDb.accounts[userId] = { marks: 10, sin: 0 };
      r.savesDb.characters[userId] = { [characterId]: {
        state: { inventory: {} }, updatedAt: 1, summary: {} } };
      const user = { id: userId }, session = { login, activeSocketId: '' };
      r.c.usersDb.users[login] = user;
      r.c.usersDb.sessions[token] = session;
      const auth = { login, user, session };
      r.c.serverOnWorldEconomicAction(sock, 'join', (_data, ack) => {
        const admission = r.c.serverBeginCharacterAdmission(sock, auth, r.room,
          characterId, token, `instance_${index}`, 'desktop', 'keyboard_mouse');
        const p = { id, userId, characterId, characterLeaseId: admission.characterLeaseId,
          marksOnAccount: true, inventory: [{ id: 'silver', qty: 10 }], roomId: r.room.id };
        admission.register(p);
        ack({ ok: true, id });
        r.c.serverAfterEconomicCommit(() => sock.to(r.room.id).emit('playerJoined', { id }));
      }, { batched: true });
      sends.push(() => sock.handlers.get('join')({}, payload => replies.push(payload)));
    }
    r.c.persistSaves({ includeUsers: true, audit: true });
    const before = r.store.metrics().commits;
    r.fault('before-journal', true);
    sends.forEach(send => send());
    r.flush();
    assert.equal(replies.length, 3);
    assert(replies.every(row => row.ok === false));
    assert.equal(r.store.metrics().commits, before);
    assert.equal(r.room.sockets.size, 0);
    assert.equal(r.c.activeAccountSockets.size, 0);
    assert.equal(r.c.activeCharacterSockets.size, 0);
    assert.equal(r.c.SERVER_PENDING_PLAYER_PERSISTENCE.size, 3);
    for (let index = 0; index < 3; index++) {
      const sock = r.sockets.get(`failed_socket_${index}`);
      assert.equal(sock.events.length, 0);
      assert.equal(r.players.has(sock.id), false);
      assert.equal(r.c.usersDb.sessions[`failed_token_${index}`].activeSocketId, '');
    }
    r.clearFault();
    sends.forEach(send => send());
    r.flush();
    assert.equal(replies.length, 6);
    assert(replies.slice(3).every(row => row.ok));
    assert.equal(r.store.metrics().commits, before + 2,
      'Three rejected holders should drain in one commit before one admission commit');
    assert.equal(r.c.SERVER_PENDING_PLAYER_PERSISTENCE.size, 0);
    return { failed: 3, pendingDrainCommits: 1, retryAdmissionCommits: 1 };
  } finally { r.cleanup(); }
}

const result = { beforePrepareAndRetry: beforePrepareAndRetry(),
  acceptedJournalRecovery: ['before-saves', 'before-users'].map(acceptedJournalRecovery),
  liveLeaseAndIdempotentSocket: liveLeaseAndIdempotentSocket(),
  disconnectedQueuedJoin: disconnectedQueuedJoin(),
  hundredBatchedAdmissions: hundredBatchedAdmissions(),
  failedBatchedAdmissions: failedBatchedAdmissions() };
console.log(`PASS character admission ${JSON.stringify(result)}`);
