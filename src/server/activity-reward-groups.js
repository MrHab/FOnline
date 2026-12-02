'use strict';
const market = require('./reward-market');

// The owning saves snapshot contains this ledger, player balances and market.
// Its durable paid flags remain independent of the rolling receipt cache.
function stageGroup(ledger, state, config, input) {
  const key = String(input.eventId || '');
  if (!key) throw new Error('Group reward requires an authoritative event ID');
  if (ledger[key]) return { group: ledger[key], replay: true };
  const previouslyClaimed = new Set(input.previouslyClaimed || []);
  const participants = (input.participants || []).map(row => previouslyClaimed.has(row.id)
    ? { ...row, lootMultiplier: 1 } : row);
  const result = market.awardActivity(state, config, { ...input, participants, allowGear: false, deferPayment: true });
  if (result.replay) throw new Error('Group receipt exists without its durable award ledger');
  // Deliveries may remove runtime records from a temporary draw. Their durable
  // owner and receipt must retain separate copies until the joint commit.
  const awards = Object.fromEntries(result.awards.map(row => [row.id, { ...structuredClone(row), paidAt: 0 }]));
  const group = { version: 1, eventId: key, taskId: String(input.taskId || ''),
    completedAt: Number(input.now || Date.now()), tier: result.tier, mode: result.mode,
    budget: result.budget || 0, funding: result.funding || 0, awards,
    participants: structuredClone(participants) };
  if (result.budgetPolicy !== undefined) {
    group.authoredBudget = result.authoredBudget;
    group.budgetPolicy = structuredClone(result.budgetPolicy);
  }
  for (const id of input.previouslyClaimed || []) if (awards[id]) {
    market.recordDeferredPayment(state, awards[id], { historical: true });
    awards[id].paidAt = group.completedAt;
  }
  ledger[key] = group;
  return { group, replay: false };
}

function pendingAward(group, characterId) {
  const award = group?.awards?.[characterId];
  return award && !award.paidAt ? award : null;
}

function commitAward(group, state, characterId, now = Date.now()) {
  const award = pendingAward(group, characterId);
  if (!award) return false;
  market.recordDeferredPayment(state, award);
  award.paidAt = Math.max(1, Number(now));
  return true;
}

module.exports = { stageGroup, pendingAward, commitAward };
