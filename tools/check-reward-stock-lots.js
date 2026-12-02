'use strict';
const assert = require('node:assert/strict');
const fs = require('node:fs');
const market = require('../src/server/reward-market');
const { performance } = require('node:perf_hooks');
const raw = JSON.parse(fs.readFileSync('data/kromka/economy.json'));
const config = market.normalizeConfig({ ...raw.blackMarket, ...raw.rewardMarket });
const items = require('../src/server/kromka-tiers').readTieredCatalogs('data').itemCatalog.items;
const create = state => market.attachCatalog(market.normalizeState(state, config, 1000), items);
const legacyRows = Array.from({ length: 25000 }, (_, i) => ({ c: 100, t: i, source: 'player' }));
const migrated = create({ version: 2, stock: { ammo9: legacyRows } });
assert.equal(migrated.version, 3);
assert.equal(market.stockCount(migrated, 'ammo9'), 25000);
assert.equal(migrated.stock.ammo9.length, 1, 'unit stock was not migrated to a compact lot');
const reload = create(JSON.parse(JSON.stringify(migrated)));
assert.equal(market.stockCount(reload, 'ammo9'), 25000, 'lot quantity lost on restart');
const staged = market.stageTransaction(reload, ['ammo9']);
market.takeStock(staged, 'ammo9', 15);
assert.equal(market.stockCount(staged, 'ammo9'), 24985);
assert.equal(market.stockCount(reload, 'ammo9'), 25000, 'partial lot withdrawal mutated uncommitted stock');
const mixed = create({ stock: { leather: [{ c: 75, qty: 1 }, { c: 90, qty: 4 }] } });
assert.deepEqual(market.takeStock(mixed, 'leather', 3).map(row => [row.c, row.qty]), [[75, 1], [90, 2]]);
assert.equal(market.stockCount(mixed, 'leather'), 2);
assert.equal(market.stockCount(mixed, 'leather', { minCondition: 100 }), 0);
assert.deepEqual(market.takeStock(mixed, 'leather', 1, { minCondition: 100 }), []);
assert.equal(market.stockCount(mixed, 'leather'), 2, 'quest quality filtering destroyed legacy damaged stock');
market.noteDemand(mixed, config, 'leather', 1);
assert.ok(market.availableOrder(mixed, config, 'leather').qty > 0,
  'damaged legacy stock blocked procurement for fully repaired quest rewards');
const record = n => ({ id: `ui_rifle_lotcheck_${n}`, baseId: 'rifle', loaded: n,
  condition: 100, weaponMods: { scope: 'scope_reflex' } });
const weapons = create({ stock: { rifle: [1, 2].map(n => ({ c: 100, qty: 1, record: record(n) })) } });
assert.equal(weapons.stock.rifle.length, 2, 'different weapon instances were merged');
assert.deepEqual(market.takeStock(weapons, 'rifle', 1)[0].record, record(1));
assert.deepEqual(weapons.stock.rifle[0].record, record(2));
assert.throws(() => create({ stock: { rifle: [{ qty: 2, record: record(1) }] } }), /exactly one/,
  'one persisted instance ID was allowed to represent multiple owned weapons');
const start = performance.now();
const scale = create();
market.bootstrap(scale, config, [{ id: 'ammo9', qty: 10000 * 1000 }], 'large-fixture', 1000);
assert.equal(scale.stock.ammo9.length, 1);
assert.equal(market.supplyOffers(scale, config, 'pve').find(row => row.id === 'ammo9').qty, 10000000);
const before = market.stockCount(scale, 'ammo9');
for (let i = 0; i < 10000; i++) {
  const quote = market.buySupplies(scale, config, [{ id: 'ammo9', qty: 10 }], 'pve');
  assert.ok(quote.ok);
  assert.ok(market.applySupplyPurchase(scale, config, quote, 1000).ok);
}
assert.equal(market.stockCount(scale, 'ammo9'), before - 100000);
assert.equal(scale.stock.ammo9.length, 1);
const bytes = Buffer.byteLength(JSON.stringify(scale));
assert.ok(bytes < 5000, `10 million units required ${bytes} serialized bytes`);
console.log(`Reward stock lots OK: v1/v2/v3 conservation, exact weapon identity, partial staged withdrawal, 10 million units / 10000 supply operations; ${bytes} bytes, ${Math.round(performance.now() - start)} ms. This is a module scale check, not concurrent network clients.`);
