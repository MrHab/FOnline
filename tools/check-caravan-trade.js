#!/usr/bin/env node
'use strict';

const assert = require('node:assert/strict');
const { TRADE_MS, COOLDOWN_MS, activeTrade, beginTrade, endTrade } = require('../src/server/caravan-trade');

const merchant = {};
const start = 100000;
assert.equal(TRADE_MS, 60000);
assert.equal(COOLDOWN_MS, 60000);
const first = beginTrade(merchant, 'player-a', start);
assert.equal(first.ok, true);
assert.equal(first.until, start + TRADE_MS);
assert.equal(activeTrade(merchant, start + TRADE_MS - 1), true);
assert.equal(beginTrade(merchant, 'player-b', start + 30000).ok, false);
assert.equal(beginTrade(merchant, 'player-a', start + 30000).until, first.until,
  'reopening the window cannot extend the deadline');
assert.equal(endTrade(merchant, start + 30000), 'player-a');
assert.equal(activeTrade(merchant, start + 30000), false);
assert.equal(beginTrade(merchant, 'player-a', start + 30000 + COOLDOWN_MS - 1).ok, false,
  'the same player cannot keep the caravan stopped');
assert.equal(beginTrade(merchant, 'player-b', start + 30000 + COOLDOWN_MS - 1).ok, false,
  'another player cannot bypass the caravan cooldown');
assert.equal(beginTrade(merchant, 'player-b', start + 30000 + COOLDOWN_MS).ok, true);
assert.equal(endTrade(merchant, start + 30000 + COOLDOWN_MS + TRADE_MS), 'player-b');
assert.equal(endTrade(merchant, start + 30000 + COOLDOWN_MS + TRADE_MS), '',
  'closing twice does not restart cooldown');
console.log('PASS caravan trade lease: fixed 60 s window, exclusive owner, 60 s cooldown');
