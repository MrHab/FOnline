'use strict';

const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const { setTimeout: delay } = require('node:timers/promises');
const h = require('./check-combat-runtime');
const quantity = require('./lib/authoritative-quantity');
const { createPersonalBase } = require('../src/server/personal-bases');
const catalog = require('../data/kromka/base-building.json');

const parts = catalog.jobs.find(job => job.id === 'parts');
const inputId = Object.keys(parts.input)[0], outputId = Object.keys(parts.output)[0];
const startingQuantity = parts.input[inputId] * 3 + 4;
const file = name => path.join(h.DATA_DIR, name);
const read = name => JSON.parse(fs.readFileSync(file(name), 'utf8'));
const write = (name, data) => fs.writeFileSync(file(name), JSON.stringify(data));
let owner;

async function close() {
  h.closeSocket(owner);
  await delay(150);
  await h.stopServer();
}

async function prepare() {
  await h.startServer();
  owner = await h.registerAccount('receipts', Date.now().toString(36));
  await h.connectAndJoin(owner);
  await close();
  const users = read('users.json'), saves = read('saves.json');
  const user = users.users[owner.login];
  h.seedCharacterState(owner, {
    locationId: 'personalBase', spawnX: 0, spawnZ: -3,
    special: { str: 8, per: 5, end: 6, cha: 5, int: 5, agi: 7, luck: 5 },
    carriedItems: [{ id: inputId, qty: startingQuantity }]
  }, users, saves);
  user.kromkaTutorialCompletedAt = Date.now();
  saves.characters[user.id][owner.characterId].state.globalMap = { onWorldMap: false };
  const base = createPersonalBase(user.id);
  base.rights.granted = true;
  base.objects.push({ id: 'existing-bench', typeId: parts.stationTypeId, x: 4, z: 2, rotation: 0 });
  // This previously paid, completed order tests the claim path without waiting for its offline timer.
  base.jobs.push({ id: 'finished-order', typeId: parts.id, startedAt: 1, completesAt: 2, claimed: false });
  saves.personalBases ||= {};
  saves.personalBases[user.id] = base;
  write('users.json', users);
  write('saves.json', saves);
  await h.startServer();
  assert.equal((await h.request('/health')).statusCode, 200);
  await h.connectAndJoin(owner);
}

const submit = data => h.socketAck(owner.socket, 'personalBaseAction', data);
async function accepted(request) {
  const result = await submit(request);
  assert(result.ok, result.error);
  return result;
}
function counts(result) {
  return [quantity(result.self, inputId), result.state.inventory[inputId] || 0,
    result.state.inventory[outputId] || 0, result.state.jobs.length];
}

async function main() {
  try {
    await prepare();
    const deposit = { action: 'deposit', itemId: inputId, qty: 2, requestId: 'deposit' };
    const withdraw = { action: 'withdraw', itemId: inputId, qty: 1, requestId: 'withdraw' };
    const start = { action: 'startJob', typeId: parts.id, requestId: 'start' };
    const claim = { action: 'claimJob', jobId: 'finished-order', requestId: 'claim' };
    const remaining = startingQuantity - 1 - parts.input[inputId];
    const inventoryAfterClaim = parts.output[outputId];
    const cases = [
      [deposit, [startingQuantity - 2, 2, 0, 1]],
      [withdraw, [startingQuantity - 1, 1, 0, 1]],
      [start, [remaining, 1, 0, 2]],
      [claim, [remaining, 1, inventoryAfterClaim, 2]]
    ];
    for (const [request, expected] of cases) {
      const pair = await Promise.all([accepted(request), accepted(request)]);
      assert.equal(pair.filter(r => r.replay).length, 1, request.action);
      for (const result of pair) assert.deepEqual(counts(result), expected, request.action);
    }
    assert.equal((await submit({ ...deposit, qty: 1 })).ok, false);
    await close();
    await h.startServer();
    await h.connectAndJoin(owner);
    for (const [request] of cases) {
      const replay = await accepted(request);
      assert(replay.replay, 'Missing persisted receipt for ' + request.action);
      assert.deepEqual(counts(replay), cases.at(-1)[1], request.action);
    }
    assert.equal((await submit({ ...claim, requestId: 'another-claim' })).ok, false);
    console.log('Personal base receipts PASS: real Socket.IO duplicates, exact warehouse/bag/output/queue, changed payload and durable replay after restart.');
  } finally {
    await close();
    h.cleanupSync();
  }
}

main().catch(error => { console.error(error); process.exitCode = 1; });
