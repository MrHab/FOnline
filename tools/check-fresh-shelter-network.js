#!/usr/bin/env node
'use strict';

const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const catalog = require('../data/kromka/base-building.json');
const h = require('./check-combat-runtime');

async function main() {
  let account;
  try {
    const started = Date.now();
    await h.startServer();
    const startupMs = Date.now() - started;
    const health = await h.request('/health');
    assert.equal(health.statusCode, 200);
    assert.equal(JSON.parse(health.body).ok, true);
    account = await h.registerAccount('shelter', Date.now().toString(36));
    await h.connectAndJoin(account);
    const savedFile = path.join(h.DATA_DIR, 'saves.json');
    const bases = () => JSON.parse(fs.readFileSync(savedFile)).personalBases || {};
    const initialBases = bases();
    assert.deepEqual(initialBases, {});
    const verify = state => {
      assert.equal(state.available, false);
      assert.equal(state.rights.granted, false);
      assert.equal(state.rights.questId, catalog.rightsQuest.id);
      assert.deepEqual(state.catalog, { rightsQuest: catalog.rightsQuest });
    };
    verify(account.join.self.personalBase);
    for (let i = 0; i < 2; i++) {
      const update = new Promise((resolve, reject) => {
        const timer = setTimeout(() => reject(Error('Missing personalBaseState push')), 5000);
        account.socket.once('personalBaseState', value => { clearTimeout(timer); resolve(value); });
      });
      const [push, ack] = await Promise.all([update, h.socketAck(account.socket, 'requestPersonalBaseState', {})]);
      assert.equal(ack.ok, true);
      assert.equal(ack.reason, 'request');
      assert.deepEqual(ack.state, push.state);
      verify(ack.state);
    }
    h.closeSocket(account);
    await h.stopServer();
    assert.deepEqual(bases(), initialBases);
    console.log(JSON.stringify({health:200, startupMs, socketIO:true, joined:true, reads:2, pushAndAckMatched:true,
      outcomes:catalog.rightsQuest.outcomes.map(({id, cost})=>({id, cost})), initialBaseRecords:0, closedBaseRecords:0}));
  } finally {
    h.closeSocket(account);
    await h.stopServer();
    h.cleanupSync();
  }
}
main().catch(error => { console.error(error.message); process.exitCode = 1; });
