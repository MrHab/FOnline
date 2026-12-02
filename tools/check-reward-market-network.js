'use strict';
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const h = require('./check-combat-runtime');
const { cityDefinition } = require('./lib/zone-walk');
const accounts = {};
const wait = ms => new Promise(resolve => setTimeout(resolve, ms));
const qty = require('./lib/authoritative-quantity');

async function main() {
  try {
    await h.startServer();
    const a = accounts.seller = await h.registerAccount('rewardmarket', Date.now().toString(36));
    a.name = 'Мастер'; await h.connectAndJoin(a); h.closeSocket(a);
    await wait(300); await h.stopServer();
    const savesPath = path.join(h.DATA_DIR, 'saves.json');
    const users = JSON.parse(fs.readFileSync(path.join(h.DATA_DIR, 'users.json')));
    const saves = JSON.parse(fs.readFileSync(savesPath));
    const state = saves.characters[users.users[a.login].id][a.characterId].state;
    const brokerPlacement = cityDefinition('settlement').objects.find(row => row.entity?.service === 'blackMarket');
    assert.ok(brokerPlacement?.entity?.stationary, 'Keys must have an authored stationary broker');
    h.seedCharacterState(a, { locationId: 'settlement', spawnX: brokerPlacement.position.x, spawnZ: brokerPlacement.position.z - 2,
      special: { str: 10, per: 5, end: 5, cha: 5, int: 5, agi: 10, luck: 5 },
      weapon: 'assaultRifle', weaponRuntimeId: 'ui_assaultRifle_rewardmarket_1',
      additionalWeapons: [{ baseId: 'assaultRifle', runtimeId: 'ui_assaultRifle_rewardmarket_2', loaded: 7 }],
      ammoType: 'ammo556', loaded: 30, reserveAmmo: 10,
      carriedItems: [{ id: 'trophy', qty: 2 }] }, users, saves);
    state.itemRuntime.ui_assaultRifle_rewardmarket_2.weaponMods = { scope: 'scope_reflex' };
    saves.blackMarket ||= {};
    saves.blackMarket.treasury = 3000;
    saves.blackMarket.orders ||= {};
    saves.blackMarket.orders.assaultRifle = { requested: 10, rate: 0, multiplier: 1, lastAt: Date.now(), sampledAt: Date.now() };
    saves.blackMarket.orders.trophy = { requested: 2, rate: 0, multiplier: 1,
      purpose: 'sink', demandAt: Date.now(), lastAt: Date.now(), sampledAt: Date.now() };
    delete saves.blackMarket.stock.assaultRifle;
    fs.writeFileSync(savesPath, JSON.stringify(saves));
    await h.startServer(); await h.connectAndJoin(a);
    const broker = a.join.worldState.enemies.find(e => e.service === 'blackMarket');
    assert.ok(broker, 'Keys broker missing');
    const townMerchants = a.join.worldState.enemies.filter(e => e.role === 'merchant' && !e.service && !(e.kromkaQuestIds || []).length && !e.ecologyCaravanMerchant);
    assert.equal(townMerchants.length, 0, 'ordinary city merchants remain');
    const view = await h.socketAck(a.socket, 'syncNpcTradeState', { enemyId: broker.id });
    assert.ok(view.ok, view.error);
    assert.equal(view.market.sharedRewardMarket, true);
    assert.equal(view.market.minCondition, 100);
    assert.ok(view.market.blackMarket.orders.find(o => o.itemId === 'assaultRifle').qty > 0);
    assert.ok(view.market.blackMarket.orders.reduce((sum, row) => sum + row.qty * row.fullPrice, 0) <= view.market.caps,
      'published network orders overcommit shared funds');
    const ammoBefore = qty(a.join.self, 'ammo556');
    const request = { requestId: 'reward_market_sale', enemyId: broker.id,
      marketRevision: view.market.blackMarket.revision, expectedBuyTotal: 0,
      expectedSellTotal: view.market.sellPricesByItem.ui_assaultRifle_rewardmarket_2 + view.market.sellPrices.trophy * 2,
      sells: [{ id: 'assaultRifle', itemRuntimeId: 'ui_assaultRifle_rewardmarket_2', qty: 1 },
        { id: 'trophy', qty: 2 }], buys: [] };
    const wrongPrice = await h.socketAck(a.socket, 'npcTradeExchange', { ...request,
      requestId: 'reward_market_wrong_price', expectedSellTotal: request.expectedSellTotal + 1 });
    assert.equal(wrongPrice.ok, false, 'a forged client total was accepted');
    assert.equal(qty(wrongPrice.self, 'ammo556'), ammoBefore, 'rejected quote unloaded the weapon');
    const refusedSave = JSON.parse(fs.readFileSync(savesPath));
    assert.equal(refusedSave.blackMarket.stock.assaultRifle, undefined, 'rejected quote transferred the item');
    const sold = await h.socketAck(a.socket, 'npcTradeExchange', request);
    assert.ok(sold.ok, JSON.stringify({ error: sold.error, inventory: a.join.self.inventory,
      runtime: a.join.self.weaponInventoryRuntime, requested: request.sells }));
    assert.equal(qty(sold.self, 'ammo556'), ammoBefore + 7, 'loaded ammunition not returned exactly once');
    const replay = await h.socketAck(a.socket, 'npcTradeExchange', request);
    assert.ok(replay.ok, replay.error);
    assert.equal(qty(replay.self, 'ammo556'), ammoBefore + 7, 'sale replay unloaded ammunition again');
    await wait(500);
    const after = JSON.parse(fs.readFileSync(savesPath));
    const stock = after.blackMarket.stock.assaultRifle;
    assert.equal(stock.length, 1);
    assert.equal(stock[0].record.id, 'ui_assaultRifle_rewardmarket_2');
    assert.equal(stock[0].record.weaponMods.scope, 'scope_reflex');
    assert.equal(stock[0].record.loaded, 0, 'stock duplicated refunded ammunition');
    assert.equal(after.blackMarket.metrics.consumedByItem.trophy, 2);
    assert.equal(after.blackMarket.stock.trophy, undefined, 'system trophy consumption left a reusable item');
    const books = after.markets.books;
    assert.ok(Object.values(books).some(book => Object.values(book.orders).some(o => o.ownerCharacterId === 'system_bootstrap')),
      'new world auction has no initial lots');
    const unitsBefore = Object.values(books).reduce((sum, book) => sum + Object.values(book.orders).reduce((n, o) => n + o.qty, 0), 0);
    const treasury = after.blackMarket.treasury;
    h.closeSocket(a); await wait(300); await h.stopServer(); await h.startServer();
    await h.connectAndJoin(a); await wait(300);
    const restarted = JSON.parse(fs.readFileSync(savesPath));
    assert.equal(restarted.blackMarket.treasury, treasury, 'restart refilled treasury');
    assert.equal(restarted.blackMarket.stock.assaultRifle.length, 1, 'restart replenished reward stock');
    assert.equal(restarted.blackMarket.metrics.consumedByItem.trophy, 2);
    assert.equal(Object.values(restarted.markets.books).reduce((sum, book) => sum + Object.values(book.orders).reduce((n, o) => n + o.qty, 0), 0), unitsBefore,
      'restart duplicated bootstrap auction units');
    console.log('Reward market network OK: /health + Socket.IO, jointly backed orders, forged-price rollback, exact sale/replay, mods + ammunition conservation, city merchants removed, finite bootstrap and restart.');
  } finally {
    Object.values(accounts).forEach(h.closeSocket); await wait(100); await h.stopServer(); h.cleanupSync();
  }
}
main().catch(error => { console.error(error.stack); process.exitCode = 1; });
