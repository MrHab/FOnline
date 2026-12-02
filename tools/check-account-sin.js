#!/usr/bin/env node
'use strict';

// Синь и премиум экономики v3 (библия 14.5): счёт аккаунта, зачисление и
// списание, покупка и продление премиума, фокус — копится только под
// премиумом, не выше предела, и тратится на заказы у станков.

const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const sin = require('../src/server/account-sin');
const { migrateAccountMarks } = require('../src/server/account-marks-migration');
const { loadWorldEconomy, normalizeWorldEconomy } = require('../src/server/world-economy');

const DAY = 24 * 3600000;
const economy = loadWorldEconomy(path.join(__dirname, '..', 'data', 'kromka', 'economy.json'));
const config = economy.accountSin;
const plain = value => JSON.parse(JSON.stringify(value));

// --- настройки ------------------------------------------------------------------------
assert.equal(normalizeWorldEconomy({}).worldModel.accountSin, false, 'without settings sin stays a backpack item');
assert.equal(economy.worldModel.accountSin, true, 'v3 keeps sin on the account');
assert.equal(config.itemId, 'blue', 'sin cassettes are the blue item');
assert.equal(config.premium.auctionTaxPct, 0.04);
assert.equal(config.premium.xpMultiplier, 1.5);
assert.equal(config.premium.npcMarksMultiplier, 1.5);
assert.equal(config.premium.lootMultiplier, 1.5);
assert.equal(config.premium.gatherMultiplier, 1.5);
assert.equal(config.focus.perDay, 10000);
assert.equal(config.focus.cap, 30000);
assert.equal(economy.auctions.premiumTaxPct, config.premium.auctionTaxPct, 'the auction and the premium agree on the tax');

// --- счёт -----------------------------------------------------------------------------
{
  const store = sin.normalizeAccountStore({ 'bad id!': { sin: -5 }, good: { sin: 12.7, premiumUntil: 'x' } }, config);
  assert.deepEqual(Object.keys(store).sort(), ['badid', 'good']);
  assert.equal(store.badid.sin, 0);
  assert.equal(store.good.sin, 12);
  assert.equal(store.good.premiumUntil, 0);
  const account = sin.accountFor(store, 'player-1', config);
  assert.equal(sin.accountFor(store, 'player-1', config), account, 'one account per id');
  assert.equal(sin.accountFor(store, '', config), null);
  assert.equal(sin.creditSin(account, config, 500, 'grant', 1), 500);
  assert.equal(sin.creditSin(account, config, -3, 'bad', 2), 0);
  assert.equal(sin.spendSin(account, config, 600, 'x', 3).ok, false, 'no overdraft');
  assert.equal(account.sin, 500);
  assert.deepEqual(plain(sin.spendSin(account, config, 200, 'siege', 4)), { ok: true, spent: 200 });
  assert.equal(account.sin, 300);
  assert.deepEqual(account.ledger.map(row => [row.delta, row.reason]), [[500, 'grant'], [-200, 'siege']]);
}

// --- премиум и фокус --------------------------------------------------------------------
{
  const store = {};
  const account = sin.accountFor(store, 'p', config);
  const t0 = 100 * DAY;
  sin.creditSin(account, config, config.premium.priceSin * 2, 'grant', t0);
  assert.equal(sin.premiumActive(account, t0), false);
  assert.equal(sin.spendFocus(account, config, 1, t0), false, 'no focus without premium');
  const first = sin.buyPremium(account, config, t0);
  assert(first.ok && account.premiumUntil === t0 + config.premium.days * DAY);
  assert.equal(sin.premiumActive(account, t0 + DAY), true);
  const second = sin.buyPremium(account, config, t0 + DAY);
  assert.equal(second.premiumUntil, t0 + 2 * config.premium.days * DAY, 'a renewal extends from the end of the term');
  assert.equal(sin.buyPremium(account, config, t0 + DAY).ok, false, 'premium costs sin');
  // Фокус: сутки премиума — суточная норма, не выше предела.
  assert.equal(Math.round(sin.refreshFocus(account, config, t0 + 2 * DAY)), config.focus.perDay * 2);
  assert.equal(sin.refreshFocus(account, config, t0 + 10 * DAY), config.focus.cap, 'focus stops at the cap');
  const cost = sin.focusCostFor(config, 15);
  assert.equal(cost, Math.max(config.focus.minCost, 15 * config.focus.costPerValue));
  assert.equal(sin.spendFocus(account, config, cost, t0 + 10 * DAY), true);
  assert.equal(Math.round(account.focus), config.focus.cap - cost);
  // Премиум кончился — фокус больше не копится и не тратится.
  const end = account.premiumUntil;
  const left = account.focus;
  sin.refreshFocus(account, config, end + 5 * DAY);
  assert(account.focus <= config.focus.cap && account.focus >= left, 'focus accrues only up to the premium end');
  assert.equal(sin.spendFocus(account, config, 1, end + 5 * DAY), false);
  // Показ фокуса учитывает накопленное, не меняя счёт.
  {
    const shown = sin.accountFor({}, 'shown', config);
    shown.premiumUntil = t0 + 30 * DAY;
    shown.focusUpdatedAt = t0;
    assert.equal(sin.publicAccount(shown, config, t0 + 2 * DAY).focus, 2 * config.focus.perDay, 'the shown focus includes the accrual');
    assert.equal(shown.focus, 0, 'showing does not change the account');
    assert.equal(Math.round(sin.focusAt(shown, config, t0 + DAY)), config.focus.perDay);
  }
  const view = sin.publicAccount(account, config, end + 5 * DAY);
  assert.deepEqual(Object.keys(view).sort(), ['focus', 'focusCap', 'focusCostPerValue', 'focusMinCost', 'lootMultiplier', 'marks', 'premium', 'premiumDays', 'premiumPriceSin', 'premiumUntil', 'sin']);
  assert.equal(view.lootMultiplier, 1);
  assert.equal(view.premium, false);
  assert.equal(view.premiumUntil, 0);
}

// --- перенос марок не меняет счёт при неудачной записи -------------------------------
{
  const account = { marks: 1000 };
  const player = { inventory: [{ id: 'silver', qty: 500 }, { id: 'scrap', qty: 2 }], marksOnAccount: false };
  const before = plain(player);
  const options = {
    maxMarks: config.maxMarks,
    inventoryQty: (rows, id) => rows.filter(row => row.id === id).reduce((sum, row) => sum + row.qty, 0),
    inventorySetRows: (rows, id, qty) => [...rows.filter(row => row.id !== id), { id, qty }]
  };
  assert.equal(migrateAccountMarks(player, account, { ...options, persist: () => false }), false);
  assert.deepEqual(player, before, 'a rejected save restores the character inventory and account flag');
  assert.equal(account.marks, 1000, 'a rejected save restores the account balance');
  let reported = false;
  assert.equal(migrateAccountMarks(player, account, {
    ...options,
    persist: () => { throw new Error('write failed'); },
    onError: error => { reported = error.message === 'write failed'; }
  }), false);
  assert(reported, 'a failed write is reported');
  assert.deepEqual(player, before, 'a thrown save restores the character');
  assert.equal(account.marks, 1000, 'a thrown save restores the account');
  assert.equal(migrateAccountMarks(player, account, {
    ...options,
    persist: () => {
      assert.equal(account.marks, 1500);
      assert.equal(options.inventoryQty(player.inventory, 'silver'), 1500);
      assert.equal(player.marksOnAccount, true);
      return true;
    }
  }), true);
  assert.equal(account.marks, 1500, 'retry credits legacy marks exactly once');
}

// Execute actual production premium/XP helpers; function extraction supplies
// behavior to the VM, never an assertion that a source spelling still exists.
{
  const vm = require('node:vm');
  const server = fs.readFileSync(path.join(__dirname, '..', 'server.js'), 'utf8');
  const extract = name => {
    const start = server.indexOf(`function ${name}(`), end = server.indexOf('\n}', start);
    assert.ok(start >= 0 && end > start); return server.slice(start, end + 2);
  };
  const context = vm.createContext({ Number, Math, WORLD_ECONOMY: economy,
    serverPlayerHasPremium: player => !!player?.premium,
    enforceServerProgressionBudget() {}, serverUpdateFreeProgressionPoints() {}, serverApplyDerivedVitals() {} });
  vm.runInContext(extract('serverPremiumMultiplier') + '\n' + extract('serverGrantXp'), context);
  for (const key of ['xpMultiplier', 'npcMarksMultiplier', 'lootMultiplier', 'gatherMultiplier', 'baseJobSpeedMultiplier']) {
    assert.equal(context.serverPremiumMultiplier({ premium: true }, key), 1.5);
    assert.equal(context.serverPremiumMultiplier({ premium: false }, key), 1);
  }
  const player = { premium: true, xp: 0, xpNeeded: 100, level: 1 };
  assert.equal(context.serverGrantXp(player, 10).gained, 15);
  assert.equal(context.serverGrantXp(player, 15, { premiumApplied: true }).gained, 15,
    'frozen premium XP was multiplied a second time');
}
console.log('Account sin OK: an account balance with a ledger and no overdraft, premium bought and extended with sin, focus that accrues only under premium, caps and pays for crafting returns, and the premium bonuses wired into the server.');
