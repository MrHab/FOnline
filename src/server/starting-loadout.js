'use strict';

const rawCharacterProgression = require('../../data/kromka/character-progression.json');
const { normalizeCharacterProgressionCatalog } = require('./kromka-character-progression');

const characterProgression = normalizeCharacterProgressionCatalog(rawCharacterProgression);
const quickStartPreset = characterProgression.quickStarts.find(row => row.id === 'independentMercenary')
  || characterProgression.quickStarts[0];
if (!quickStartPreset) throw new Error('Character progression catalog has no quick-start preset.');
const QUICK_START_SPECIAL = Object.freeze({ ...quickStartPreset.special });
const QUICK_START_SKILLS = Object.freeze([...quickStartPreset.taggedSkills]);
const QUICK_START_TRAITS = Object.freeze([...quickStartPreset.traits]);

function exactSet(values = [], expected = []) {
  if (!Array.isArray(values) || values.length !== expected.length) return false;
  const actual = new Set(values.map(String));
  return actual.size === expected.length && expected.every(value => actual.has(value));
}

function isQuickStartBuild(input = {}) {
  const special = input?.special && typeof input.special === 'object' ? input.special : {};
  if (!Object.entries(QUICK_START_SPECIAL).every(([id, value]) => Number(special[id]) === value)) return false;
  return exactSet(input.taggedSkills, QUICK_START_SKILLS)
    && exactSet(input.traits, QUICK_START_TRAITS);
}

// A new character is created empty-handed.
function buildTutorialStartingLoadout() {
  return { inventory: [], itemRuntime: {}, equipment: {
    weapon: 'fists', offhand: '', armor: '', helmet: '', boots: '', backpack: ''
  } };
}

// Gleb issues this list directly; the skip-tutorial path uses the same durable
// quantities. Every build learns the
// same actions, including the quick start and custom melee builds. Old trader
// characters keep the original mark allotment if they still need supplies.
function buildTutorialSupplies(input = {}) {
  const traits = Array.isArray(input.traits) ? input.traits.map(String) : [];
  return [
    ['knife', 1], ['culinaryHerbs', 2], ['food', 1], ['medkit', 2], ['leather', 1], ['boots', 1],
    ['silver', traits.includes('traderStart') ? 18 : 6],
    ['pistol', 1], ['ammo9', 24], ['pickaxe', 1], ['axe', 1]
  ].map(([id, qty]) => ({ id, qty }));
}

const PRACTICE_ITEMS = ['ammo9', 'medkit'];

function tutorialPracticeTransferBlocked(player = {}, itemId = '') {
  return player.kromkaOnboarding?.phase === 'tutorial' && PRACTICE_ITEMS.includes(String(itemId));
}

function planTutorialSupplies(player = {}, catalog = {}, ownedQty = () => 0, options = {}) {
  const state = player.kromkaOnboarding || {}, supplies = buildTutorialSupplies(player);
  const rows = supplies.map(row => ({ id: row.id, qty: Math.max(0, row.qty - Number(state.issuedSupplies?.[row.id] || 0)) }))
    .filter(row => row.qty > 0);
  const baseline = { ...(state.practiceIssueBaseline || {}) };
  const legacyAllowance = { ...(state.practiceLegacyAllowance || {}) };
  const legacy = !Number(state.supplyGrantVersion || 0) && Object.values(state.issuedSupplies || {}).some(qty => qty > 0);
  for (const id of PRACTICE_ITEMS) {
    const initial = supplies.find(row => row.id === id).qty;
    const issued = Math.max(0, Math.floor(Number(state.issuedSupplies?.[id] || 0)));
    if (!baseline[id]) baseline[id] = Math.max(initial, legacy ? issued : initial);
    const finished = id === 'ammo9' ? state.evidence?.targetHit : state.evidence?.npcHealed;
    if (options.skip || state.phase !== 'tutorial' || !state.evidence?.suppliesTaken || finished || ownedQty(id) > 0) continue;
    // Old saves cannot prove why stock disappeared. This finite migration
    // allowance is explicitly separate from actual accepted consumption.
    if (legacy && !Object.prototype.hasOwnProperty.call(state.practiceSpent || {}, id)) legacyAllowance[id] = issued;
    const spent = Math.max(0, Number(state.practiceSpent?.[id] || 0)) + Math.max(0, Number(legacyAllowance[id] || 0));
    const budget = Math.max(0, Math.min(96, Math.floor(Number(catalog.tutorial?.supplyRecoveryBudget?.[id] || 0))));
    if (issued < initial || spent < issued || issued >= baseline[id] + budget) continue;
    rows.push({ id, qty: Math.min(initial, baseline[id] + budget - issued) });
  }
  return { rows, baseline, legacyAllowance, version: 1 };
}

function recordTutorialPracticeConsumption(player = {}, itemId = '', qty = 1) {
  const state = player.kromkaOnboarding;
  if (state?.phase !== 'tutorial' || player.locationId !== 'tutorialCaravanYard' || !PRACTICE_ITEMS.includes(itemId)) return false;
  const count = Math.max(0, Math.floor(Number(qty) || 0));
  if (!count) return false;
  state.practiceSpent ||= {};
  state.practiceSpent[itemId] = Math.min(999, Math.max(0, Number(state.practiceSpent[itemId] || 0)) + count);
  return true;
}

module.exports = {
  QUICK_START_SPECIAL,
  QUICK_START_SKILLS,
  QUICK_START_TRAITS,
  isQuickStartBuild,
  buildTutorialStartingLoadout,
  buildTutorialSupplies,
  tutorialPracticeTransferBlocked,
  planTutorialSupplies,
  recordTutorialPracticeConsumption
};
