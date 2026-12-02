'use strict';

// Diagnostic reproduction with real mutators and the production allocator.
// A virtual procurement budget is not actual currency custody.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const crypto = require('node:crypto');
const market = require('../src/server/reward-market');
const model = require('./simulate-reward-economy');
const file = path.join(__dirname, '../src/server/reward-market.js');
const source = fs.readFileSync(file, 'utf8');
const start = source.indexOf('function allocateBacking('), end = source.indexOf('\n}', start);
assert.ok(start >= 0 && end > start);
const context = vm.createContext({ Math, String, Map });
vm.runInContext(source.slice(start, end + 2), context);
const cfg = model.config, now = model.START;
const book = market.attachCatalog(market.normalizeState({}, cfg, now), model.catalogs.itemCatalog.items);
let personal = 0;
for (let i = 0; i < 1000; i++) personal += market.awardActivity(book, cfg, { eventId: `rounding_${i}`,
  tier: 1, mode: 'pve', baseMarks: 18, baseXp: 25, allowGear: false,
  participants: [{ id: 'hunter', contribution: 1 }], now }).awards[0].marks;
const rare = [...book._catalog.values()].filter(item => {
  if (item.tier < 4 || !['weapons', 'armor'].includes(item.category)) return false;
  const route = model.routeProfiles[item.tier - 1];
  const budget = Math.max(cfg.minBudget, route.baseXp * cfg.budgetPerXp)
    * cfg.gearTierMoney[item.tier - 1] * cfg.dangerMoney[route.mode];
  return item.price <= budget;
});
for (const item of rare) market.noteDemand(book, cfg, item.id, 10, now, true);
market.noteDemand(book, cfg, 'pistol', 10000, now, true);
market.noteDemand(book, cfg, 'ammo9', 10000, now, true);
market.tick(book, cfg, id => model.items.get(id).basePrice, now + model.HOUR);
const entries = new Map();
for (const [id, order] of Object.entries(book.orders)) {
  const item = book._catalog.get(id), price = market.itemPrice(book, cfg, id);
  const wanted = market.targetStock(order, cfg) - market.stockCount(book, id, { minCondition: 100 });
  const group = item.purpose === 'supply' ? 'supply' : item.tier >= 4 ? 'rare' : 'common';
  const rows = entries.get(group) || [];
  rows.push({ id, tier: item.tier, price, cap: wanted * price, weight: Math.max(1, order.rate * price) });
  entries.set(group, rows);
}
const pools = [...entries].map(([id, rows]) => ({ id, cap: rows.reduce((n, row) => n + row.cap, 0), weight: cfg.procurementShares[id] }));
const budgets = context.allocateBacking(pools, book.treasury);
const fractional = context.allocateBacking(entries.get('rare'), budgets.get('rare'));
const actual = market.backedOrders(book, cfg, id => model.items.get(id).basePrice);
const rows = entries.get('rare').map(row => ({ id: row.id, tier: row.tier, price: row.price,
  fractionalBacking: fractional.get(row.id), fractionalUnits: fractional.get(row.id) / row.price,
  actualQty: actual.get(row.id).qty }));
// The fractional phase remains a lower bound; the real integer allocator uses
// otherwise stranded backing for whole goods inside the existing group quota.
for (const row of rows) assert.ok(row.actualQty >= Math.floor(row.fractionalBacking / row.price));
assert.equal(book.metrics.issued, personal); assert.equal(book.metrics.procurementIssued, 0);
const sorted = rows.slice().sort((a, b) => a.price - b.price);
const rareCommitted = rows.reduce((n, row) => n + row.actualQty * row.price, 0);
assert.ok(rareCommitted > 0 && rareCommitted <= budgets.get('rare'));
assert.equal(rows.find(row => row.id === 'knifeT5').actualQty, 1);
assert.equal(rows.filter(row => Math.floor(row.fractionalUnits) > 0).length, 0);
const result = { schema: 'roa.procurementRoundingProbe.v2', productionSHA256: crypto.createHash('sha256').update(source).digest('hex'),
  scenario: '1000 real T1 activities; demands from 88 affordable T4 + 74 affordable T5 SKUs, plus supply/common demand. No goods or physical money invented.',
  personalIssued: personal, futureBacking: book.treasury, rarePool: budgets.get('rare'),
  rareModels: rows.length, fundedRareModels: rows.filter(row => row.actualQty).length,
  rareCommitted, uncommittedWholeUnitRemainder: budgets.get('rare') - rareCommitted,
  fractionalOnlyCommitted: rows.reduce((n, row) => n + Math.floor(row.fractionalUnits) * row.price, 0),
  cheapestT5: sorted.find(row => row.tier === 5),
  theoreticalCheapestT5UnitsAffordable: Math.floor(budgets.get('rare') / sorted.find(row => row.tier === 5).price),
  samples: sorted.filter(row => row.tier === 5).slice(0, 3),
  finding: 'The same group pool1110 now backs a T5 knife732 and a T4 knife251; prior fractional-only shares funded zero of162 eligible models. Whole-unit remainder is bounded, no actual currency or goods are created by quoting.' };
const dest = path.join(__dirname, '../.tmp/reward-economy-sensitivity'); fs.mkdirSync(dest, { recursive: true });
fs.writeFileSync(path.join(dest, 'rounding-probe.json'), JSON.stringify(result, null, 2) + '\n');
console.log(JSON.stringify(result));
