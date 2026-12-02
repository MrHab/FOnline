'use strict';

const rewardMarket = require('./reward-market');

function awardId(siteId, generation, characterId) {
  return `${String(siteId || '')}:${Math.max(1, Math.floor(Number(generation || 1)))}:${String(characterId || '')}`;
}

function stageAwards(ledger, siteId, generation, contributions, totalXp, options = {}) {
  const rows = ledger && typeof ledger === 'object' ? ledger : {};
  const entries = Object.entries(contributions || {}).filter(([characterId, value]) =>
    characterId && Number(value) > 0);
  if (!entries.length) return [];
  const config = options.config || rewardMarket.normalizeConfig();
  const allowed = new Set(entries.map(([id]) => id));
  const participants = (options.participants || entries.map(([id, contribution]) => ({ id, contribution })))
    .filter(row => allowed.has(row.id));
  // Use the same bounded, exact-sum allocation as other PvE. This calculation
  // has no marks or stock: only the durable capture ledger owns these XP awards.
  const result = rewardMarket.awardActivity(rewardMarket.normalizeState({}, config), config, {
    eventId: `capture_${siteId}_${generation}`, baseXp: totalXp, baseMarks: 0,
    tier: options.tier || 1, mode: options.mode || 'peaceful',
    participants, allowGear: false, now: options.completedAt });
  const inserted = [];
  for (const award of result.awards) {
    if (award.xp <= 0) continue;
    const characterId = award.id;
    const key = awardId(siteId, generation, characterId);
    if (rows[key]) continue;
    rows[key] = { id: key, siteId, generation, characterId,
      xp: award.xp, baseXp: award.baseXp, premiumApplied: true,
      tier: result.tier, mode: result.mode, completedAt: Number(options.completedAt || Date.now()), appliedAt: 0 };
    inserted.push(key);
  }
  return inserted;
}

function pendingAwards(ledger, characterId) {
  return Object.values(ledger || {}).filter(row => row && row.characterId === characterId
    && Number(row.xp) > 0 && !Number(row.appliedAt));
}

module.exports = { awardId, stageAwards, pendingAwards };
