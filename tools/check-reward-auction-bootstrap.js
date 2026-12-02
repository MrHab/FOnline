'use strict';
const assert = require('node:assert/strict');
const fs = require('node:fs');
const market = require('../src/server/reward-market');
const { seedAuction } = require('../src/server/reward-auction-bootstrap');
const auction = require('../src/server/faction-market');
const config = market.normalizeConfig(JSON.parse(fs.readFileSync('data/kromka/economy.json')).rewardMarket);
const items = require('../src/server/kromka-tiers').readTieredCatalogs('data').itemCatalog.items;
const record = (id, runtime) => ({ id: runtime, baseId: id, condition: 100, weaponMods: {} });
const now = 1000, book = auction.normalizeMarketStore();
assert.ok(seedAuction(book, items, config, 'settlement', record, now));
const initial = Object.values(book.orders).reduce((sum, row) => sum + row.qty, 0);
for (const row of Object.values(book.orders)) for (const instance of row.records)
  assert.match(instance.id, /^ui_[a-zA-Z0-9]+_[a-z0-9]+_[a-z0-9]+$/,
    'seeded instance ID cannot be read by the authoritative inventory');
const order = Object.values(book.orders).find(row => row.records.length);
assert.equal(order.qty, 1, 'runtime lots must preserve individual identity on partial purchases');
const bought = auction.takeSellOrder(book, order.id, 'buyer', 1, auction.normalizeMarketRules(), now);
assert.ok(bought.ok);
assert.equal(bought.records[0].id, order.records[0].id);
assert.equal(book.systemBurned, bought.cost);
assert.equal(book.shelves.system_bootstrap.silver, 0, 'system proceeds were not removed');
const restarted = auction.normalizeMarketStore(JSON.parse(JSON.stringify(book)));
assert.equal(seedAuction(restarted, items, config, 'settlement', record, now + 1), false);
assert.equal(Object.values(restarted.orders).reduce((sum, row) => sum + row.qty, 0), initial - 1);
const later = now + 31 * 24 * 3600000;
auction.expireOrders(restarted, undefined, later);
assert.ok(seedAuction(restarted, items, config, 'settlement', record, later));
assert.equal(Object.values(restarted.orders).reduce((sum, row) => sum + row.qty, 0), initial - 1,
  'expired bootstrap lots replenished bought stock');
assert.ok(!Object.values(restarted.orders).some(row => items.find(i => i.id === row.itemId).tier > 2));
console.log('Reward auction bootstrap OK: finite lots, individual runtime IDs, burned proceeds, restart/expiry without replenishment, T1–T2 only.');
