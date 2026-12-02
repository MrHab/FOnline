#!/usr/bin/env node
'use strict';

// Сетевая проверка марок на счёте аккаунта (экономика v3) на настоящем
// сервере: марки из старого сохранения персонажа при входе добавляются к
// счёту, снимок игрока показывает общий баланс, марки нельзя выбросить или
// положить в хранилище фракции, траты уходят со счёта, сохранение держит
// марки на счёте, а не в персонаже, и второй персонаж того же аккаунта видит
// тот же баланс.

const fs = require('node:fs');
const path = require('node:path');
const assert = require('node:assert/strict');
const h = require('./check-combat-runtime');
const accounts = {};

const qty = require('./lib/authoritative-quantity');
assert.equal(qty({ account: { marks: 0 }, inventory: [{ id: 'silver', qty: 99 }] }, 'silver'), 0);
assert.equal(qty({ inventory: [{ id: 'silver', qty: 23 }] }, 'silver'), 23, 'NPC/legacy cash fallback');
// Створ — город-сектор: аукционер стоит в банке, где его поставил конструктор.
const sluice = require('./lib/zone-walk').cityDefinition('sluiceCity');
const auctioneer = (sluice.objects || []).find(object => (object.entity || {}).service === 'auction');
assert(auctioneer, 'в Створе нет аукционера');
const delay = ms => new Promise(resolve => setTimeout(resolve, ms));
const bank = require('../data/locations/stvorBank.json');
const vault = bank.objects.find(object => object.interactive?.role === 'storage');
assert(vault, 'в банке Створа нет личного хранилища');

(async () => {
  await h.bootstrapCharacters(accounts);
  const users = JSON.parse(fs.readFileSync(path.join(h.DATA_DIR, 'users.json')));
  const savesPath = path.join(h.DATA_DIR, 'saves.json');
  const saves = JSON.parse(fs.readFileSync(savesPath));
  const account = accounts.trade;
  const userId = users.users[account.login].id;
  const store = saves.characters[userId];
  const first = store[account.characterId];
  // Персонаж со старыми марками в рюкзаке стоит у аукционера Створа.
  first.state.currentLocationId = 'sluiceCity';
  first.state.serverLocationContext = { locationId: 'sluiceCity' };
  first.state.inventory.silver = 500;
  // Точка находится в свободном проходе перед стойкой банка.
  first.state.player = { ...(first.state.player || {}), x: Number(auctioneer.position.x), z: Number(auctioneer.position.z) - 2 };
  // На счёте аккаунта уже 1000 марок.
  saves.accounts = { [userId]: { sin: 0, marks: 1000 } };
  // Второй персонаж того же аккаунта: без марок в рюкзаке.
  const secondId = `${account.characterId}_alt`;
  const second = JSON.parse(JSON.stringify(first));
  second.id = secondId;
  second.state.characterProfile = { ...(second.state.characterProfile || {}), serverCharacterId: secondId, name: 'Второй' };
  delete second.state.inventory.silver;
  second.state.inventory.culinaryHerbs = 1;
  // Второй персонаж стоит у хранилища Управы.
  second.state.currentLocationId = bank.id;
  second.state.serverLocationContext = { locationId: bank.id };
  second.state.player = { ...(second.state.player || {}), x: vault.position.x, z: vault.position.z - 1.8 };
  if (second.summary) second.summary = { ...second.summary, id: secondId, name: 'Второй', locationId: bank.id };
  store[secondId] = second;
  fs.writeFileSync(savesPath, JSON.stringify(saves));
  const readSaves = () => JSON.parse(fs.readFileSync(savesPath));

  await h.startServer();
  try {
    await h.connectAndJoin(account);
    const joined = account.join.self;
    assert((joined.inventory || []).every(row => row.id !== 'silver'), 'Account money leaked into the player backpack wire');
    assert.equal(qty(joined, 'silver'), 1500, 'the old backpack marks joined the account: ' + qty(joined, 'silver'));
    assert.equal(joined.account.marks, 1500, 'the player snapshot shows the account marks');
    await delay(300);
    let saved = readSaves();
    assert.equal(saved.accounts[userId].marks, 1500, 'the migration is saved on the account');
    assert(!Number(saved.characters[userId][account.characterId].state.inventory?.silver || 0), 'the character save keeps no marks');
    console.log('PASS old backpack marks move onto the account on join');

    const dropped = await h.socketAck(account.socket, 'dropItem', { itemId: 'silver', qty: 10 });
    assert.equal(dropped.ok, false);
    assert.match(dropped.error, /счёте/);
    console.log('PASS marks cannot be dropped');

    // Ордер на выкуп замораживает марки: они уходят со счёта.
    const bid = await h.socketAck(account.socket, 'auctionAction', {
      action: 'buy', itemId: 'ammo9', qty: 10, price: 20, durationHours: 24, requestId: 'marks-bid'
    });
    assert(bid.ok, JSON.stringify(bid).slice(0, 300));
    const spent = bid.escrow + bid.spent + bid.setupFee;
    assert.equal(qty(bid.self, 'silver'), 1500 - spent);
    assert.equal(bid.self.account.marks, 1500 - spent);
    assert((bid.self.inventory || []).every(row => row.id !== 'silver'), 'Spending returned a currency item instead of a balance');
    console.log(`PASS spending takes marks from the account (${spent})`);

    h.closeSocket(account);
    await delay(800);
    saved = readSaves();
    assert.equal(saved.accounts[userId].marks, 1500 - spent, 'the account keeps the spent balance');
    assert(!Number(saved.characters[userId][account.characterId].state.inventory?.silver || 0), 'the character save still keeps no marks');

    // Второй персонаж аккаунта видит тот же счёт.
    const alt = { ...account, characterId: secondId, socket: null, join: null };
    await h.connectAndJoin(alt);
    assert.equal(alt.join.self.locationId, bank.id);
    assert.equal(qty(alt.join.self, 'silver'), 1500 - spent, 'the second character shares the account marks');
    assert.equal(alt.join.self.account.marks, 1500 - spent);
    assert((alt.join.self.inventory || []).every(row => row.id !== 'silver'), 'The second character received a currency item');
    console.log('PASS the second character of the account shares the marks');

    const stored = await h.socketAck(alt.socket, 'storageTransfer', {
      direction: 'deposit', rows: [{ id: 'silver', qty: 10 }], requestId: 'marks-storage'
    });
    // Хранилище фракции марок не принимает вовсе: строка марок отбрасывается.
    assert.equal(stored.ok, false, JSON.stringify(stored).slice(0, 300));
    assert.equal(qty(stored.self, 'silver'), 1500 - spent, 'the marks stay on the account');
    // Проба: обычный предмет в то же хранилище ложится — отказ именно про марки.
    const control = await h.socketAck(alt.socket, 'storageTransfer', {
      direction: 'deposit', rows: [{ id: 'culinaryHerbs', qty: 1 }], requestId: 'marks-storage-control'
    });
    assert(control.ok, 'the storage itself works: ' + JSON.stringify(control).slice(0, 300));
    h.closeSocket(alt);
    console.log('PASS the vault accepts herbs and keeps marks on the account');
  } finally {
    for (const row of Object.values(accounts)) h.closeSocket(row);
    await h.stopServer();
    h.cleanupSync();
  }
  console.log('Account marks network OK: old backpack marks join the account, marks cannot be dropped or stored, spending uses the account, saves keep marks on the account and every character of the account shares them.');
})().catch(error => {
  console.error(error);
  console.error(h.serverLogs?.().slice(-3000));
  process.exit(1);
});
