'use strict';
const assert = require('node:assert/strict');
const market = require('../src/server/reward-market');
const { readTieredCatalogs } = require('../src/server/kromka-tiers');
const { loadWorldEconomy } = require('../src/server/world-economy');
const config = loadWorldEconomy('data/kromka/economy.json').blackMarket;
const catalog = readTieredCatalogs('data').itemCatalog.items;
for (const deferReceipts of [false, true]) {
  const original = market.attachCatalog(market.normalizeState({}, config), catalog);
  const input = { eventId: 'permanent_test', now: Date.now(), baseMarks: 10, baseXp: 1,
    allowGear: false, participants: [{ id: 'person', contribution: 1 }] };
  market.awardActivity(original, config, { ...input, eventId: 'prior' });
  const before = JSON.stringify(original);
  const stage = market.stageTransaction(original, [], { deferReceipts });
  const award = market.awardActivity(stage, config, input);
  assert.equal(award.replay, false);
  const committed = market.commitTransaction(stage, original);
  assert.equal(JSON.stringify(original), before, 'Publishing receipts mutated the rollback target');
  assert.equal(original.receipts.permanent_test, undefined);
  assert.deepEqual(original.receiptOrder, ['prior']);
  assert.ok(committed.receipts.permanent_test);
  assert.deepEqual(committed.receiptOrder, ['prior', 'permanent_test']);
  assert.equal(Object.keys(committed).includes('_receiptOrigin'), false);
  // A caller can abandon an unsuccessful disk write and retry against the
  // unchanged live book. The eventual receipt blocks a successful repeat.
  const retry = market.stageTransaction(original, [], { deferReceipts });
  assert.equal(market.awardActivity(retry, config, input).replay, false);
  const final = market.commitTransaction(retry, original);
  assert.equal(market.awardActivity(final, config, input).replay, true);
  assert.deepEqual(final.metrics, committed.metrics);
}
console.log('Reward transaction rollback OK: deferred/direct receipt COW, preserved rollback target, retry once and successful replay protection.');
