#!/usr/bin/env node
'use strict';

const assert = require('node:assert/strict');
const reward = require('../src/server/reward-market');
const groups = require('../src/server/activity-reward-groups');
const { loadWorldEconomy } = require('../src/server/world-economy');
const { readTieredCatalogs } = require('../src/server/kromka-tiers');
const { createRuntime } = require('./check-world-economic-mutation');
const config = loadWorldEconomy('data/kromka/economy.json').blackMarket;
const catalog = readTieredCatalogs('data').itemCatalog.items;
const create = raw => reward.attachCatalog(reward.normalizeState(raw, config, 1000), catalog);
const plain = value => JSON.parse(JSON.stringify(value));
const one = [{ id: 'char_one', contribution: 1 }];
const input = (eventId, participants = one) => ({ eventId, now: 1001, baseMarks: 100,
  baseXp: 37, allowGear: false, participants });

// Preview uses the same integer allocation, premium and saved funding carry as
// actual production. It neither draws random loot nor touches any book state.
for (const carry of [0, .2, .999999999999]) for (const amount of [0, 1, 4, 5, 101, 10000]) {
  const state = create({ fundingRemainder: carry });
  const participants = Array.from({ length: 13 }, (_, i) => ({ id: `c_${i}`,
    contribution: i + 1, marksMultiplier: i % 2 ? 1.5 : 1 }));
  const event = { ...input(`preview_${amount}`, participants), baseMarks: amount };
  const before = JSON.stringify(state), preview = reward.previewActivityMoney(state, config, event);
  assert.equal(JSON.stringify(state), before);
  const paid = reward.awardActivity(state, config, event);
  assert.deepEqual(preview.awards, paid.awards.map(({ id, marks, baseMarks }) => ({ id, marks, baseMarks })));
  assert.equal(preview.funding, paid.funding);
  assert.equal(preview.actualPersonal, paid.awards.reduce((n, row) => n + row.marks, 0));
  assert.equal(preview.nextFundingRemainder, state.fundingRemainder);
}

// A trusted policy only reduces a NEW money budget; XP, RNG draws, physical
// warehouse draws and 80:20 splitting still use production's existing rules.
{
  const ordinary = create(), controlled = create();
  for (const state of [ordinary, controlled])
    reward.bootstrap(state, config, reward.bootstrapRows(catalog, config, 'reward'), 'reward', 1000);
  let calls = 0, randomA = 0, randomB = 0;
  reward.attachMoneyBudgetPolicy(controlled, ({ authoredBudget, previewMoney }) => {
    calls++;
    const chosen = Math.floor(authoredBudget / 2), preview = previewMoney(chosen);
    return { moneyBudget: chosen, meta: { version: 1, expected: preview },
      controlState: { admitted: chosen }, telemetryState: { consumedHead: 'once' } };
  });
  const event = { ...input('controlled', [{ ...one[0], marksMultiplier: 1.5, xpMultiplier: 1.5 }]),
    allowGear: true, baseXp: 10000, priceOf: () => 1 };
  const a = reward.awardActivity(ordinary, config, { ...event, random: () => { randomA++; return 0; } });
  const b = reward.awardActivity(controlled, config, { ...event, random: () => { randomB++; return 0; } });
  assert.equal(b.budget, 50); assert.equal(b.authoredBudget, 100); assert.equal(b.funding, 10);
  assert.deepEqual(b.awards.map(row => row.xp), a.awards.map(row => row.xp));
  assert.deepEqual(b.loot, a.loot); assert.equal(randomA, randomB);
  assert.deepEqual(controlled.stock, ordinary.stock);
  assert.equal(b.awards[0].marks, 60);
  assert.equal(calls, 1);
  const before = JSON.stringify(controlled);
  reward.attachMoneyBudgetPolicy(controlled, () => { throw new Error('Replay invoked new policy'); });
  assert.equal(reward.awardActivity(controlled, config, event).replay, true);
  assert.equal(JSON.stringify(controlled), before);
  const restarted = create(plain(controlled));
  reward.attachMoneyBudgetPolicy(restarted, () => { throw new Error('Cold replay invoked new policy'); });
  assert.equal(reward.awardActivity(restarted, config, event).budget, 50);
  assert.deepEqual(restarted.budgetControl, { admitted: 50 });
  assert.equal(Object.keys(controlled).includes('_moneyBudgetPolicy'), false);
}

for (const moneyBudget of [-1, .5, 101, NaN, undefined]) {
  const state = create(), before = JSON.stringify(state);
  reward.attachMoneyBudgetPolicy(state, () => ({ moneyBudget }));
  assert.throws(() => reward.awardActivity(state, config, input('invalid')), /Money budget policy/);
  assert.equal(JSON.stringify(state), before, 'Rejected policy changed money or receipt');
}
{
  const state = create(), before = JSON.stringify(state);
  reward.attachMoneyBudgetPolicy(state, () => { throw new Error('No participants invoked policy'); });
  assert.equal(reward.awardActivity(state, config, input('empty', [])).funding, 0);
  assert.equal(JSON.stringify(state), before);
}

// The handler binding survives COW staging but is never serialized. Abandoning
// a stage leaves both reserve and telemetry heads on the old book unchanged.
for (const deferReceipts of [false, true]) {
  const state = create({ budgetControl: { admitted: 0 }, budgetTelemetry: { consumedHead: 0 } });
  let calls = 0;
  reward.attachMoneyBudgetPolicy(state, ({ state: book }) => {
    calls++;
    return { moneyBudget: 40, meta: { admitted: 40 },
      controlState: { admitted: book.budgetControl.admitted + 40 },
      telemetryState: { consumedHead: book.budgetTelemetry.consumedHead + 1 } };
  });
  const before = JSON.stringify(state), stage = reward.stageTransaction(state, [], { deferReceipts });
  reward.awardActivity(stage, config, input('cow'));
  assert.equal(JSON.stringify(state), before);
  const retry = reward.stageTransaction(state, [], { deferReceipts });
  reward.awardActivity(retry, config, input('cow'));
  const committed = reward.commitTransaction(retry, state);
  assert.equal(committed.budgetControl.admitted, 40);
  assert.equal(committed.budgetTelemetry.consumedHead, 1);
  assert.equal(reward.awardActivity(committed, config, input('cow')).replay, true);
  assert.equal(calls, 2);
}

// Durable group awards keep the accepted budget after rolling receipt eviction
// and pay the fixed pending amounts, independent of a later policy change.
{
  const state = create(), ledger = {};
  reward.attachMoneyBudgetPolicy(state, () => ({ moneyBudget: 40, meta: { admitted: 40 } }));
  const first = groups.stageGroup(ledger, state, config, input('group'));
  assert.equal(first.group.authoredBudget, 100); assert.equal(first.group.budget, 40);
  assert.equal(first.group.budgetPolicy.admitted, 40);
  delete state.receipts.group; state.receiptOrder = [];
  reward.attachMoneyBudgetPolicy(state, () => { throw new Error('Durable group invoked new policy'); });
  assert.equal(groups.stageGroup(ledger, state, config, input('group')).replay, true);
  assert.equal(groups.commitAward(first.group, state, 'char_one', 1002), true);
  assert.equal(groups.commitAward(first.group, state, 'char_one', 1003), false);
  assert.equal(state.metrics.issued, 32); assert.equal(state.metrics.pendingIssued, 0);
}

// Actual economic frame and joint journal: policy state, receipt, world and
// wallet are either pending together or recover from the same accepted intent.
for (const fault of ['before-journal', 'before-saves']) {
  const r = createRuntime();
  try {
    let calls = 0;
    r.savesDb.blackMarket = create();
    reward.attachMoneyBudgetPolicy(r.savesDb.blackMarket, () => {
      calls++;
      return { moneyBudget: 40, meta: { admitted: 40 }, controlState: { admitted: 40 },
        telemetryState: { consumedHead: 1 } };
    });
    r.context.persistSaves({ audit: true });
    r.fault(fault, true);
    const mutate = () => r.context.serverRunWorldEconomicMutation([r.player], () => {
      const book = reward.stageTransaction(r.savesDb.blackMarket, [], { deferReceipts: true });
      const result = reward.awardActivity(book, config, input(`joint_${fault}`));
      if (!result.replay) {
        r.context.serverInventoryAdd(r.player, 'silver', result.awards[0].marks);
        r.world.sites.fixture.stockpile.water += 1;
        r.sim.save(true);
        r.savesDb.blackMarket = reward.commitTransaction(book, r.savesDb.blackMarket);
        r.context.persistActivePlayerState(r.player);
      }
      return result;
    });
    if (fault === 'before-journal') {
      assert.throws(mutate, /Injected before-journal/);
      assert.equal(r.read('saves').accounts.user_one.marks, 100);
      assert.equal(r.read('saves').blackMarket.budgetControl, undefined);
      assert.equal(r.player.inventory.find(row => row.id === 'silver').qty, 132);
      r.clearFault();
      r.context.persistSaves({ audit: true });
    } else {
      assert.doesNotThrow(mutate); assert.equal(r.store.needsRecovery(), true);
      r.clearFault(); r.context.serverRequireStateRecovery();
    }
    const saved = r.read('saves');
    assert.equal(saved.accounts.user_one.marks, 132);
    assert.equal(saved.blackMarket.budgetControl.admitted, 40);
    assert.equal(saved.blackMarket.budgetTelemetry.consumedHead, 1);
    assert.equal(saved.blackMarket.receipts[`joint_${fault}`].budgetPolicy.admitted, 40);
    assert.equal(r.read('world').sites.fixture.stockpile.water, 11);
    const restarted = create(saved.blackMarket);
    reward.attachMoneyBudgetPolicy(restarted, () => { throw new Error('Restart re-reserved'); });
    assert.equal(reward.awardActivity(restarted, config, input(`joint_${fault}`)).replay, true);
    assert.equal(mutate().replay, true); assert.equal(calls, 1);
  } finally { r.cleanup(); }
}
console.log('Reward money policy OK: exact allocation preview, premium/carry, unchanged XP and physical loot, bounded new budget, replay, COW abandonment, durable groups and joint-journal fault recovery.');
