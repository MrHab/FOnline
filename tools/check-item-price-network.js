#!/usr/bin/env node
'use strict';

// The actual server must publish the same priced catalog consumed by Unity.
// Isolated runtime data and an ephemeral port; never touches player saves.
const assert = require('node:assert/strict');
const { io } = require('socket.io-client');
const h = require('./check-combat-runtime');
const tiers = require('../src/server/kromka-tiers');

(async () => {
  let socket;
  try {
    await h.startServer();
    const health = await h.request('/health');
    assert.equal(health.statusCode, 200);
    assert.equal(JSON.parse(health.body).ok, true);
    const response = await h.request('/api/kromka/items');
    assert.equal(response.statusCode, 200);
    const body = JSON.parse(response.body), expected = tiers.readTieredCatalogs('data');
    assert.equal(body.ok, true);
    const prices = rows => Object.fromEntries(rows.map(row => [row.id, row.basePrice]));
    assert.deepEqual(prices(body.catalog.items), prices(expected.itemCatalog.items));
    assert.deepEqual(body.fieldRecipes.recipes.map(row => ({ id: row.id, inputs: row.inputs, output: row.output })),
      expected.recipeCatalog.recipes.map(row => ({ id: row.id, inputs: row.inputs, output: row.output })));
    await new Promise((resolve, reject) => {
      socket = io(h.baseUrl(), { transports: ['websocket'], reconnection: false, forceNew: true, timeout: 8000 });
      socket.once('connect', resolve);
      socket.once('connect_error', reject);
    });
    assert.ok(socket.connected);
    console.log(`Item price network OK: /health, actual Unity item API (${body.catalog.items.length} prices / ${body.fieldRecipes.recipes.length} recipes), Socket.IO connection; isolated runtime data.`);
  } finally {
    socket?.close();
    await h.stopServer();
    h.cleanupSync();
  }
})().catch(error => {
  console.error(error);
  console.error(h.serverLogs().slice(-4000));
  process.exitCode = 1;
});
