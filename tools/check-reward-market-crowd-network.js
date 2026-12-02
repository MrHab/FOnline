#!/usr/bin/env node
'use strict';

// Real Socket.IO contention in one authored city. All fixture state and the
// server journal live in check-combat-runtime's disposable DATA_DIR.
const assert = require('node:assert/strict');
const crypto = require('node:crypto');
const fs = require('node:fs');
const path = require('node:path');
const { performance } = require('node:perf_hooks');
const { io: createSocketClient } = require('socket.io-client');
const { createWastelandSimulation } = require('../src/server/wasteland-sim');
const h = require('./check-combat-runtime');
const { cityDefinition, driveTo } = require('./lib/zone-walk');
const qty = require('./lib/authoritative-quantity');

process.env.AUTH_RATE_IP_MAX_ATTEMPTS = '1000';
const PLAYER_COUNT = 100;
const SAVED_ACCOUNT_COUNT = Math.max(PLAYER_COUNT, Number(process.env.CROWD_SAVED_ACCOUNTS || 10000));
const LOT_QTY = 5;
const ROUNDS = 2;
const ITEM_ID = 'antibiotics';
const PRICE = 50;
const CITY_ID = 'sluiceCity';
const TASK_ID = 'crowd_reward_task';
const EVENT_ID = crypto.createHash('sha256').update(`worldTask:${TASK_ID}`).digest('hex');
const ROOT = path.resolve(__dirname, '..');
const accounts = [];
let eligibleBuyers = [];
let phase = 'startup';
const pause = ms => new Promise(resolve => setTimeout(resolve, ms));
const saveFile = path.join(h.DATA_DIR, 'saves.json');
const readSave = () => JSON.parse(fs.readFileSync(saveFile, 'utf8'));
const readUsers = () => JSON.parse(fs.readFileSync(path.join(h.DATA_DIR, 'users.json'), 'utf8'));
const stateFileTimes = () => Object.fromEntries([
  ['saves', saveFile], ['users', path.join(h.DATA_DIR, 'users.json')],
  ['world', path.join(h.DATA_DIR, 'wasteland-sim.json')]
].map(([name, file]) => [name, fs.existsSync(file) ? fs.statSync(file).mtimeMs : 0]));
const userId = (users, account) => users.users[account.login].id;

function distribution(rows) {
  const sorted = rows.slice().sort((a, b) => a - b);
  const pick = fraction => Number((sorted[Math.min(sorted.length - 1, Math.ceil(sorted.length * fraction) - 1)] || 0).toFixed(1));
  return { count: rows.length, p50Ms: pick(0.5), p95Ms: pick(0.95), maxMs: pick(1) };
}

async function health() {
  const response = await h.request('/health', { timeoutMs: 15000 });
  assert.equal(response.statusCode, 200, '/health did not answer');
  const body = JSON.parse(response.body);
  assert.equal(body.ok, true);
  return body;
}

async function measured(account, event, payload) {
  const start = performance.now();
  const result = await h.socketAck(account.socket, event, payload, 120000);
  return { result, elapsedMs: performance.now() - start, account, payload };
}

function connectSocketOnly() {
  return new Promise((resolve, reject) => {
    const client = createSocketClient(h.baseUrl(), {
      transports: ['websocket'], forceNew: true, reconnection: false, timeout: 15000
    });
    client.once('connect', () => resolve(client));
    client.once('connect_error', error => { client.close(); reject(error); });
  });
}

function clientJoinPayload(account) {
  return { token: account.token, deviceId: account.deviceId,
    clientInstanceId: account.clientInstanceId,
    deviceType: 'desktop', controlType: 'keyboard_mouse', characterId: account.characterId };
}

async function connectAndMeasureJoin(account) {
  const socket = await connectSocketOnly();
  const startedAt = performance.now();
  const join = await h.socketAck(socket, 'join', clientJoinPayload(account), 120000);
  const ackMs = performance.now() - startedAt;
  if (!join.ok || !join.self || !join.characterLeaseId) {
    socket.close();
    throw new Error(`Join failed for ${account.role}: ${JSON.stringify(join).slice(0, 400)}`);
  }
  account.socket = socket;
  account.join = join;
  account.joinAckMs = ackMs;
  account.equipmentRevision = Math.max(0, Math.floor(Number(join.self.equipmentRevision || 0)));
  return { socket, join, ackMs };
}

function balances(book, users) {
  return accounts.map(account => Number(book.accounts[userId(users, account)]?.marks || 0));
}

function marketBook(book) {
  return book.markets.books[CITY_ID];
}

function countItem(book, users, account) {
  return Number(book.characters[userId(users, account)][account.characterId].state.inventory?.[ITEM_ID] || 0);
}

function shelfSilver(book, characterId) {
  return Number(marketBook(book).shelves?.[characterId]?.silver || 0);
}

async function registerCrowdAccount(index) {
  const role = `crowd${String(index).padStart(3, '0')}`;
  const account = { role, login: `crowd_${role}`, password: `crowd-pass-${role}`,
    deviceId: `crowd_device_${role}`, clientInstanceId: `crowd_client_${role}`,
    characterId: `c_crowd_${role}`, name: `Путник${index}` };
  // Registration writes a growing save book. The generic combat fixture uses
  // a 2.5 s HTTP timeout, which is too short once this scenario reaches 100.
  const response = await h.request('/api/auth/register', { method: 'POST', timeoutMs: 30000,
    json: { login: account.login, email: `${account.login}@example.test`,
      password: account.password, deviceId: account.deviceId,
      deviceType: 'desktop', controlType: 'keyboard_mouse' } });
  assert.equal(response.statusCode, 200, `Registration ${index} failed: ${response.body.slice(0, 250)}`);
  const body = JSON.parse(response.body);
  assert(body.ok && body.token, `Registration ${index} returned no token`);
  account.token = body.token;
  return account;
}

async function createCharacters(count = PLAYER_COUNT) {
  phase = `register and create ${count} characters`;
  await h.startServer();
  try {
    for (let i = 0; i < count; i++) {
      phase = `register and create character ${i + 1}/${count}`;
      const account = await registerCrowdAccount(i);
      accounts.push(account);
      await h.connectAndJoin(account);
      h.closeSocket(account);
    }
  } finally { await h.stopServer(); }
}

async function brokerOnly() {
  await createCharacters(1);
  phase = 'seed broker-only large account book';
  const users = readUsers(), saves = readSave(), account = accounts[0], id = userId(users, account);
  h.seedCharacterState(account, { locationId: 'settlement', spawnX: -31, spawnZ: 28,
    special: { str: 7, per: 5, end: 6, cha: 5, int: 5, agi: 6, luck: 5 } }, users, saves);
  const example = saves.accounts[id];
  for (let i = Object.keys(saves.accounts).length; i < SAVED_ACCOUNT_COUNT; i++) {
    const key = `crowd_dormant_${String(i).padStart(5, '0')}`;
    saves.accounts[key] = { ...example, marks: 0, sin: 0 };
  }
  fs.writeFileSync(saveFile, JSON.stringify(saves));
  await h.startServer(); await h.connectAndJoin(account);
  const broker = account.join.worldState.enemies.find(row => row.service === 'blackMarket');
  assert(broker, 'Keys broker missing in broker-only run');
  const before = readSave(), beforeHealth = await health();
  const viewed = await measured(account, 'syncNpcTradeState', { enemyId: broker.id });
  assert(viewed.result.ok, `Broker sync failed: ${viewed.result.error}`);
  const regulation = viewed.result.market?.blackMarket?.regulation;
  assert(regulation?.mode === 'observe' && regulation.automaticChanges === false,
    `Broker regulation is not observation-only: ${JSON.stringify(regulation)}`);
  for (const field of ['issued', 'burned', 'transferred', 'net'])
    assert(Number.isFinite(regulation[field]), `Broker regulation omits ${field}`);
  const after = readSave(), afterHealth = await health();
  assert.equal(after.accounts[id].marks, before.accounts[id].marks);
  assert.deepEqual(after.blackMarket.metrics, before.blackMarket.metrics);
  console.log('PASS broker-only Socket.IO regulation view ' + JSON.stringify({
    savedAccounts: SAVED_ACCOUNT_COUNT, livePlayers: afterHealth.players,
    ackMs: Number(viewed.elapsedMs.toFixed(1)), regulation,
    writerCommits: afterHealth.kromka.persistence.commits - beforeHealth.kromka.persistence.commits }));
}

async function joinProbe() {
  await createCharacters(1);
  await h.startServer();
  const account = accounts[0];
  const before = await health();
  const result = await connectAndMeasureJoin(account);
  const after = await health();
  assert.equal(after.players, 1);
  assert.equal(result.join.characterId, account.characterId);
  const repeated = await h.socketAck(account.socket, 'join', clientJoinPayload(account), 30000);
  assert(repeated.ok && repeated.alreadyJoined, 'Repeated join on same socket was not idempotent');
  assert.equal(repeated.characterLeaseId, result.join.characterLeaseId);
  const second = await connectSocketOnly();
  try {
    const denied = await h.socketAck(second, 'join', clientJoinPayload(account), 30000);
    assert.equal(denied.ok, false, 'A second socket joined the same active character');
    assert.equal((await health()).players, 1);
  } finally { second.close(); }
  console.log('PASS measured Socket.IO join ' + JSON.stringify({
    ackMs: Number(result.ackMs.toFixed(1)), roomId: result.join.roomId,
    sameSocketReplay: repeated.alreadyJoined, secondSocketRejected: true,
    writerCommits: after.kromka.persistence.commits - before.kromka.persistence.commits,
    persistenceWrites: after.activePlayerPersistence.writeAttempts - before.activePlayerPersistence.writeAttempts
  }));
}

async function aliasJoinProbe() {
  await createCharacters(2);
  await h.startServer();
  const owner = accounts[0], other = accounts[1];
  await connectAndMeasureJoin(owner);
  const second = await connectSocketOnly();
  try {
    const request = { ...clientJoinPayload(other), characterId: owner.characterId,
      name: other.name,
      appearance: { schema: 'realm.character-appearance.v1', sex: 'male',
        hairId: 'short_crop', skinToneId: 'skin_03', hairColorId: 'hair_03' },
      special: { str: 5, per: 6, end: 6, cha: 5, int: 6, agi: 7, luck: 5 },
      traits: ['trainedEye'], taggedSkills: ['lightWeapons'] };
    const joined = await h.socketAck(second, 'join', request, 30000);
    assert(joined.ok, `Legacy ID collision join failed: ${joined.error}`);
    assert.notEqual(joined.characterId, owner.characterId);
    const repeated = await h.socketAck(second, 'join', request, 30000);
    assert(repeated.ok && repeated.alreadyJoined,
      `Legacy ID collision repeat was not idempotent: ${repeated.error}`);
    assert.equal(repeated.characterId, joined.characterId);
    assert.equal(repeated.characterLeaseId, joined.characterLeaseId);
    assert.equal((await health()).players, 2);
    console.log('PASS legacy character alias join ' + JSON.stringify({
      originalId: owner.characterId, assignedId: joined.characterId,
      sameSocketReplay: repeated.alreadyJoined, connectedPlayers: 2
    }));
  } finally { second.close(); }
}

function seedFixture() {
  const users = readUsers(), saves = readSave();
  const city = cityDefinition(CITY_ID);
  const auction = city.objects.find(row => row.entity?.service === 'auction');
  assert(auction?.position, 'Authored city auction service missing');
  const point = { x: Number(auction.position.x), z: Number(auction.position.z) - 2 };
  for (const account of accounts) {
    h.seedCharacterState(account, { locationId: CITY_ID, spawnX: point.x, spawnZ: point.z,
      special: { str: 7, per: 5, end: 6, cha: 5, int: 5, agi: 6, luck: 5 } }, users, saves);
    const id = userId(users, account), state = saves.characters[id][account.characterId].state;
    state.worldTaskAccepted = [TASK_ID];
    state.worldTaskRewardClaims = [];
    saves.accounts[id].marks = 1000;
    delete state.inventory.silver;
  }
  const seller = accounts[0];
  saves.characters[userId(users, seller)][seller.characterId].state.inventory[ITEM_ID] = LOT_QTY * ROUNDS;
  // Dormant accounts stress the real save book and custody audit. They have no
  // live socket and no currency, so cannot distort monetary conservation.
  const example = saves.accounts[userId(users, seller)];
  for (let i = Object.keys(saves.accounts).length; i < SAVED_ACCOUNT_COUNT; i++) {
    const key = `crowd_dormant_${String(i).padStart(5, '0')}`;
    saves.accounts[key] = { ...example, marks: 0, sin: 0 };
  }
  assert.equal(Object.keys(saves.accounts).length, SAVED_ACCOUNT_COUNT);
  fs.writeFileSync(saveFile, JSON.stringify(saves));
  const globalMap = JSON.parse(fs.readFileSync(path.join(ROOT, 'data/global-map.json'), 'utf8'));
  const sim = createWastelandSimulation({ stateFile: path.join(h.DATA_DIR, 'wasteland-sim.json'),
    getGlobalMap: () => globalMap, sharedRewardMarket: true });
  const completedAt = Date.now() - 60000;
  sim.state().worldTasks.push({ id: TASK_ID, key: TASK_ID, type: 'deliver_supplies', status: 'completed',
    title: 'Crowd reward fixture', createdHour: sim.state().worldHour,
    expiresHour: sim.state().worldHour + 100, completedAt,
    reward: { caps: 1000, xp: 1000, reputation: 0 }, details: {
      rewardCharacterIds: accounts.map(account => account.characterId),
      rewardEconomy: { version: 1, eventId: EVENT_ID, taskId: TASK_ID, now: completedAt,
        tier: 1, mode: 'peaceful', baseMarks: 1000, baseXp: 1000,
        participants: accounts.map(account => ({ id: account.characterId,
          userId: userId(users, account), contribution: 1, marksMultiplier: 1, xpMultiplier: 1 })) }
    } });
  sim.save(true);
  return { users, point };
}

async function ensureSellerAtAuction(users) {
  await connectAndMeasureJoin(accounts[0]);
  let state = await h.socketAck(accounts[0].socket, 'auctionAction', { action: 'state' }, 30000);
  if (state.ok) return state;
  const actor = accounts[0].join.worldState.enemies.find(row => row.service === 'auction');
  assert(actor, `Auction actor missing: ${state.error}`);
  const position = { x: Number(accounts[0].join.self.x), z: Number(accounts[0].join.self.z) };
  assert(await driveTo(h, accounts[0], position, Number(actor.x) + 1.4, Number(actor.z) + 1.4, 460),
    `Seller cannot reach auction: ${JSON.stringify({ position, actor })}`);
  state = await h.socketAck(accounts[0].socket, 'auctionAction', { action: 'state' }, 30000);
  assert(state.ok, `Auction remains unreachable: ${state.error}`);
  h.closeSocket(accounts[0]);
  await pause(300); await h.stopServer();
  const saves = readSave();
  for (const account of accounts) {
    const row = saves.characters[userId(users, account)][account.characterId].state;
    row.player.x = position.x; row.player.z = position.z;
  }
  fs.writeFileSync(saveFile, JSON.stringify(saves));
  await h.startServer();
  await connectAndMeasureJoin(accounts[0]);
  state = await h.socketAck(accounts[0].socket, 'auctionAction', { action: 'state' }, 30000);
  assert(state.ok, `Auction cannot be reached after reposition: ${state.error}`);
  return state;
}

async function connectCrowd(users) {
  phase = 'connect first city player';
  await h.startServer();
  await ensureSellerAtAuction(users);
  const before = await health(), savedBefore = readSave();
  for (let offset = 1; offset < accounts.length; offset += 10) {
    phase = `connect crowd ${offset + 1}-${Math.min(accounts.length, offset + 10)}/${PLAYER_COUNT}`;
    await Promise.all(accounts.slice(offset, offset + 10).map(account => connectAndMeasureJoin(account)));
  }
  assert(accounts.every(account => account.socket?.connected && account.join.roomId === CITY_ID),
    '100 sockets did not share the city room');
  assert.equal(new Set(accounts.map(account => account.socket.id)).size, PLAYER_COUNT,
    'Connected players do not have distinct Socket.IO identities');
  assert.equal(new Set(accounts.map(account => account.join.characterLeaseId)).size, PLAYER_COUNT,
    'Connected players do not have distinct character leases');
  for (const account of accounts) {
    const rows = account.join.worldState.enemies || [];
    assert.equal(new Set(rows.map(row => row.id)).size, rows.length,
      `Join view duplicates NPC identities for ${account.role}`);
  }
  assert.deepEqual(balances(readSave(), users), balances(savedBefore, users),
    'Joining the crowd changed account marks');
  const actor = accounts[0].join.worldState.enemies.find(row => row.service === 'auction');
  assert(actor, 'Auction actor missing from the shared city');
  const nearby = accounts.slice(1).filter(account =>
    Math.hypot(Number(account.join.self.x) - Number(actor.x),
      Number(account.join.self.z) - Number(actor.z)) < 4.8);
  const checks = await Promise.all(nearby.map(account => h.socketAck(account.socket,
    'auctionAction', { action: 'state' }, 30000)));
  eligibleBuyers = nearby.filter((_, index) => checks[index].ok);
  assert(eligibleBuyers.length > LOT_QTY,
    `Only ${eligibleBuyers.length} of 100 clustered players can reach the auction; `
    + `${nearby.length} are within 4.8m of its actor`);
  const live = await health();
  assert.equal(live.players, PLAYER_COUNT, 'The server does not see 100 live players');
  return { health: live, join: {
    ack: distribution(accounts.map(account => account.joinAckMs)),
    remaining99WriterCommits: live.kromka.persistence.commits - before.kromka.persistence.commits,
    remaining99PersistenceWrites: live.activePlayerPersistence.writeAttempts - before.activePlayerPersistence.writeAttempts,
    healthLagSamples: { beforeRemaining99: before.eventLoopLagMs, afterAll100: live.eventLoopLagMs }
  } };
}

async function claimReward(users) {
  phase = '100 concurrent reward claims';
  const before = readSave(), beforeBalances = balances(before, users), beforeHealth = await health();
  const samples = await Promise.all(accounts.map((account, index) => measured(account, 'worldTaskAction',
    { requestId: `crowd_claim_${index}`, action: 'claim', taskId: TASK_ID })));
  assert(samples.every(row => row.result.ok),
    `Reward claims failed: ${JSON.stringify(samples.filter(row => !row.result.ok).slice(0, 3).map(row => row.result))}`);
  const after = readSave(), afterBalances = balances(after, users), afterHealth = await health();
  const accepted = samples.reduce((sum, row) => sum + Number(row.result.reward.caps || 0), 0);
  assert(accepted > 0, 'Group reward issued no marks');
  assert.equal(afterBalances.reduce((sum, n, i) => sum + n - beforeBalances[i], 0), accepted,
    'ACKed reward marks differ from durable account balances');
  const group = after.activityRewardGroups[EVENT_ID];
  assert.equal(Object.keys(group.awards).length, PLAYER_COUNT);
  assert(Object.values(group.awards).every(row => row.paidAt > 0), 'A claimed group share remains pending');
  assert.equal(after.blackMarket.metrics.pendingIssued, 0);
  assert.equal(after.blackMarket.metrics.issued - before.blackMarket.metrics.issued, accepted,
    'Reward book issued a different amount from credited accounts');
  const replayFileTimes = stateFileTimes();
  const replay = await Promise.all(accounts.map((account, index) => measured(account, 'worldTaskAction',
    { requestId: `crowd_claim_${index}`, action: 'claim', taskId: TASK_ID })));
  assert(replay.every(row => row.result.ok), 'Idempotent claim replay rejected');
  const replayed = readSave();
  assert.deepEqual(balances(replayed, users), afterBalances, 'Claim replay issued money twice');
  const replayHealth = await health();
  const replayUpdatedFiles = stateFileTimes();
  return { ack: distribution(samples.map(row => row.elapsedMs)), replayAck: distribution(replay.map(row => row.elapsedMs)),
    issued: accepted, writerCommits: afterHealth.kromka.persistence.commits - beforeHealth.kromka.persistence.commits,
    persistenceWrites: afterHealth.activePlayerPersistence.writeAttempts - beforeHealth.activePlayerPersistence.writeAttempts,
    replayWriterCommits: replayHealth.kromka.persistence.commits - afterHealth.kromka.persistence.commits,
    replayPersistenceWrites: replayHealth.activePlayerPersistence.writeAttempts - afterHealth.activePlayerPersistence.writeAttempts,
    replayFilesRewritten: Object.keys(replayFileTimes).filter(name => replayUpdatedFiles[name] > replayFileTimes[name]),
    healthLagSamples: { before: beforeHealth.eventLoopLagMs,
      afterClaims: afterHealth.eventLoopLagMs, afterReplay: replayHealth.eventLoopLagMs } };
}

async function auctionRound(users, round) {
  phase = `limited auction round ${round}`;
  const seller = accounts[0];
  const before = readSave(), beforeBalances = balances(before, users);
  const beforeItems = accounts.map(account => countItem(before, users, account));
  const beforeShelf = shelfSilver(before, seller.characterId), beforeHealth = await health();
  const listed = await measured(seller, 'auctionAction', { action: 'sell', itemId: ITEM_ID,
    qty: LOT_QTY, price: PRICE, requestId: `crowd_list_${round}` });
  assert(listed.result.ok && listed.result.restingQty === LOT_QTY,
    `Limited lot listing failed: ${JSON.stringify(listed.result).slice(0, 400)}`);
  const orderId = listed.result.orderId;
  const samples = await Promise.all(accounts.slice(1).map((account, index) => measured(account, 'auctionAction',
    { action: 'buyNow', orderId, qty: 1, expectedPrice: PRICE,
      requestId: `crowd_buy_${round}_${index}` })));
  const bought = samples.filter(row => row.result.ok);
  assert.equal(bought.length, LOT_QTY, `Limited lot oversold or undersold: ${bought.length}/${LOT_QTY}`);
  assert(bought.every(row => row.result.qty === 1 && row.result.cost === PRICE), 'Accepted trade has wrong quantity or price');
  const after = readSave(), afterBalances = balances(after, users), afterHealth = await health();
  const afterItems = accounts.map(account => countItem(after, users, account));
  assert.equal(afterItems.reduce((sum, n) => sum + n, 0), beforeItems.reduce((sum, n) => sum + n, 0),
    'Finite supplies were minted or destroyed by the market');
  assert.equal(afterItems[0], beforeItems[0] - LOT_QTY, 'Seller inventory did not transfer into the lot');
  for (let i = 1; i < accounts.length; i++) {
    const purchase = bought.some(row => row.account === accounts[i]);
    assert.equal(afterItems[i], beforeItems[i] + Number(purchase), `Buyer ${i} item balance is wrong`);
    assert.equal(afterBalances[i], beforeBalances[i] - (purchase ? PRICE : 0), `Buyer ${i} money balance is wrong`);
  }
  const tax = bought.reduce((sum, row) => sum + Number(row.result.tax || 0), 0);
  assert.equal(shelfSilver(after, seller.characterId) - beforeShelf, bought.length * PRICE - tax,
    'Seller shelf does not hold exact after-tax proceeds');
  assert.equal(afterBalances[0], beforeBalances[0] - listed.result.setupFee, 'Seller listing fee was wrong');
  assert.equal(afterBalances.reduce((sum, n) => sum + n, 0) + shelfSilver(after, seller.characterId)
    - beforeBalances.reduce((sum, n) => sum + n, 0) - beforeShelf,
  -tax - listed.result.setupFee, 'Money conservation failed after tax and setup fee');
  assert(!marketBook(after).orders[orderId], 'Fully purchased lot remains in the order book');
  const replays = await Promise.all(bought.map(row => measured(row.account, 'auctionAction', row.payload)));
  assert(replays.every(row => row.result.ok), 'Accepted trade replay was rejected');
  const replayed = readSave();
  assert.deepEqual(balances(replayed, users), afterBalances, 'Trade replay charged buyers twice');
  assert.deepEqual(accounts.map(account => countItem(replayed, users, account)), afterItems,
    'Trade replay delivered supplies twice');
  return { round, ack: distribution(samples.map(row => row.elapsedMs)),
    rejected: samples.length - bought.length, accepted: bought.length,
    eligibleBuyers: eligibleBuyers.length,
    replayAck: distribution(replays.map(row => row.elapsedMs)),
    writerCommits: afterHealth.kromka.persistence.commits - beforeHealth.kromka.persistence.commits,
    persistenceWrites: afterHealth.activePlayerPersistence.writeAttempts - beforeHealth.activePlayerPersistence.writeAttempts,
    tax, setupFee: listed.result.setupFee };
}

(async () => {
  try {
    if (process.argv.includes('--alias-join-probe')) {
      await aliasJoinProbe();
      return;
    }
    if (process.argv.includes('--join-probe')) {
      await joinProbe();
      return;
    }
    if (process.argv.includes('--broker-only')) {
      await brokerOnly();
      return;
    }
    await createCharacters();
    phase = 'seed 100 characters and dormant accounts';
    const { users } = seedFixture();
    const joined = await connectCrowd(users);
    if (process.argv.includes('--joins-only')) {
      console.log('PASS real Socket.IO 100-player join crowd ' + JSON.stringify({
        connectedPlayers: PLAYER_COUNT, savedAccounts: SAVED_ACCOUNT_COUNT,
        roomId: CITY_ID, healthPlayers: joined.health.players,
        join: joined.join, eventLoopLagMs: joined.health.eventLoopLagMs,
        persistence: joined.health.activePlayerPersistence,
        writerCommits: joined.health.kromka.persistence.commits
      }));
      return;
    }
    const reward = await claimReward(users);
    const rounds = [];
    for (let round = 1; round <= ROUNDS; round++) rounds.push(await auctionRound(users, round));
    const finalHealth = await health();
    assert.equal(finalHealth.players, PLAYER_COUNT);
    console.log('PASS real Socket.IO crowd reward and finite market contention ' + JSON.stringify({
      connectedPlayers: PLAYER_COUNT, savedAccounts: SAVED_ACCOUNT_COUNT,
      roomId: CITY_ID, healthPlayers: finalHealth.players,
      eventLoopLagMs: finalHealth.eventLoopLagMs,
      network: finalHealth.realtimeNetwork,
      persistence: finalHealth.activePlayerPersistence,
      writerCommits: finalHealth.kromka.persistence.commits,
      reward, rounds,
      join: joined.join,
      initialLagMs: joined.health.eventLoopLagMs
    }));
  } finally {
    for (const account of accounts) h.closeSocket(account);
    await h.stopServer();
    h.cleanupSync();
  }
})().catch(error => {
  console.error(`Crowd scenario failed during ${phase}: ${error.stack || error}`);
  console.error(h.serverLogs().slice(-3000));
  process.exitCode = 1;
});
