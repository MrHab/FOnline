'use strict';

// Experiment assumptions live here, never in authored game data. Amounts and
// reward contents are resolved by the native adapters at execution time.
const fs = require('node:fs');
const path = require('node:path');
const crypto = require('node:crypto');
const ROOT = path.resolve(__dirname, '..');
const DAY = 24;
const rank = (domain, scenario, id) => crypto.createHash('sha256').update(`${domain}:${scenario.seed}:${id}`).digest('hex');
function definitions(suite = 'standard') {
  const common = { seed: 17, premiumShare: .5, producerShare: .3, hybridShare: .1,
    profile: 'established', seedProfile: 'finite', killsPerHour: 30,
    actionBudgetSeconds: 3600, startingMarks: 1000 };
  const make = (id, population, hours, extra = {}) => ({ ...common, id, population, hours, ...extra });
  const suites = {
    quick: [make('quick-individual', 4, 8), make('quick-activities', 4, 8, { activities: true, activityParticipants: 4 })],
    standard: [
      make('solo-young-week', 1, 168, { profile: 'young', producerShare: 0, hybridShare: 1,
        killsPerHour: 15, dailyActiveHours: 8, activities: true, activityParticipants: 1 }),
      make('young-ten-week', 10, 168, { profile: 'young', dailyActiveHours: 8,
        activities: true, activityParticipants: 10 }),
      make('established-hundred-week', 100, 168, { dailyActiveHours: 8,
        activities: true, activityParticipants: 20 }),
      make('online-shock-retained-wealth', 100, 72, { onlineShock: true }),
      make('ten-no-producers', 10, 72, { producerShare: 0, hybridShare: 0 }),
      make('ten-premium-zero', 10, 72, { premiumShare: 0 }),
      make('ten-premium-all', 10, 72, { premiumShare: 1 })
    ],
    long: [make('ten-established-month', 10, 720, { dailyActiveHours: 8,
      activities: true, activityParticipants: 10 })],
    scale: [make('thousand-individual-day', 1000, 24),
      make('ten-thousand-individual-hour', 10000, 1)],
    calibration: [
      ...[1, 10, 100].flatMap(population => ['young', 'established'].flatMap(profile =>
        ['none', 'finite'].flatMap(seedProfile => [0, 1].map(premiumShare =>
          make(`cal-${population}-${profile}-${seedProfile}-p${premiumShare}`, population, 48, {
            profile, seedProfile, premiumShare, sourceMode: 'authored', dailyActiveHours: 8,
            ...(population === 1 ? { producerShare: 0, hybridShare: 1, tierDistribution: [1, 0, 0, 0, 0] } : {}),
            killsPerHour: profile === 'young' ? 15 : 30,
            comparisonGroup: `cal-${population}-${profile}`
          }))))),
      ...['none', 'finite'].flatMap(seedProfile => [0, 1].map(premiumShare =>
        make(`cal-mixed-five-tiers-${seedProfile}-p${premiumShare}`, 10, 48, {
          seedProfile, premiumShare, sourceMode: 'authored', dailyActiveHours: 8,
          producerShare: .5, hybridShare: 0, comparisonGroup: 'cal-mixed-five-tiers',
          agents: Array.from({ length: 5 }, (_, index) => ['producer', 'hunter'].map(role => ({
            id: `${role}_t${index + 1}`, role, tier: index + 1, premium: premiumShare === 1,
            stationTier: index + 1, professionTier: index + 1 }))).flat()
        })))
    ],
    supply: [
      make('solo-young-cold', 1, 48, { profile: 'young', seedProfile: 'none', producerShare: 0,
        hybridShare: 1, killsPerHour: 15 }),
      make('ten-young-finite', 10, 24, { profile: 'young' }),
      make('hundred-established-finite', 100, 24),
      make('five-established-producers-cold', 5, 24, { seedProfile: 'none', producerShare: 1, hybridShare: 0,
        agents: Array.from({ length: 5 }, (_, index) => ({ id: `producer_t${index + 1}`, role: 'producer',
          tier: index + 1, premium: false, stationTier: index + 1, professionTier: index + 1 })) })
    ].flatMap(row => ['legacy-v3', 'authored'].map(sourceMode => ({ ...row,
      id: `${row.id}-${sourceMode}`, pairId: row.id, sourceMode })))
  };
  suites.strategy = suites.calibration.flatMap(row => ['baseline', 'maintained'].map(strategyMode => ({
    ...row, id: `${row.id}-${strategyMode}`, strategyMode, strategyPairId: row.id,
    comparisonGroup: `${row.comparisonGroup}-${strategyMode}`
  })));
  // Controller effects are measured against fresh maintained actors, with the
  // same fixed profession/station endowment. Progression is a separate axis.
  const regulationCases = suites.calibration.filter(row =>
    row.population === 1 && row.profile === 'young'
    || row.population === 10 && row.profile === 'established' && row.seedProfile === 'finite');
  suites.regulation = regulationCases.flatMap(row => ['authored', 'native'].map(budgetMode => ({
    ...row, id: `${row.id}-budget-${budgetMode}`, strategyMode: 'maintained',
    progressionMode: 'fixed', budgetMode, budgetPairId: row.id,
    comparisonGroup: undefined
  })));
  if (suite === 'all') return [...suites.standard, ...suites.long, ...suites.scale];
  if (!suites[suite]) throw new Error(`Unknown world-model suite: ${suite}`);
  return suites[suite];
}

function activeIds(world, scenario, hour) {
  const ids = [...world.agents.keys()];
  if (scenario.dailyActiveHours !== undefined && hour % DAY >= scenario.dailyActiveHours) return [];
  if (scenario.onlineShock && hour >= 24 && hour < 48) return ids.sort((a, b) =>
    rank('online-shock', scenario, a).localeCompare(rank('online-shock', scenario, b)))
    .slice(0, Math.max(1, Math.floor(ids.length / 10)));
  return ids;
}

function choices() {
  let cache = null;
  for (const file of fs.readdirSync(path.join(ROOT, 'data/locations')).filter(file => file.endsWith('.json')).sort()) {
    const loc = JSON.parse(fs.readFileSync(path.join(ROOT, 'data/locations', file), 'utf8'));
    const def = (loc.containers || []).find(row => row.kind === 'explorationCache' && !row.rewardGate && !row.bossLoot);
    if (def) { cache = { locationId: loc.id, defId: def.id }; break; }
  }
  return { cache, artifactTypeId: 'spring', publicEventTemplateId: 'raider_base', labLocationId: 'coreLabAlloy' };
}

function schedule(world, scenario) {
  if (!scenario.activities) return [];
  const selected = [...world.agents.values()].sort((a, b) =>
    rank('extra-activities', scenario, a.id).localeCompare(rank('extra-activities', scenario, b.id)))
    .slice(0, scenario.activityParticipants || world.agents.size);
  const authored = choices(), events = [];
  const push = (a, hour, kind, data = {}) => {
    if (hour >= scenario.hours || !activeIds(world, scenario, hour).includes(a.id)) return;
    events.push({ id: `${scenario.id}:${a.id}:${hour}:${kind}`, agentId: a.id, hour, kind, ...data });
  };
  for (const a of selected) {
    // Completion is a declared scenario achievement, not an assertion that
    // the model has simulated campaign objectives, travel or boss combat.
    push(a, 0, 'quest', { questId: 'side_quiet_squeak' });
    if (authored.cache) push(a, 1, 'cache', authored.cache);
    push(a, 2, 'baseRights', { outcomeId: 'witness', questCompleted: true });
    push(a, 3, 'personalBuild', { typeId: 'storage_crate', x: 8, z: 8 });
    for (let day = 0; day * DAY < scenario.hours; day++) {
      const h = day * DAY, spawnId = `${scenario.id}_${a.id}_artifact_${day}`;
      push(a, h + 4, 'artifactFind', { typeId: authored.artifactTypeId, tier: a.tier, spawnId });
      push(a, h + 5, 'artifactStabilize', { recordId: spawnId });
      push(a, h + 6, 'medic', { action: 'heal', observedState: { hp: 70, maxHp: 100, injuries: [] } });
      // Material/skill/access constraints decide success; no cooking inputs
      // or construction resources are supplied to make the scenario pass.
      const food = [...world.recipes.values()].find(recipe => recipe.profession === 'craftCooking'
        && recipe.tier === a.tier && recipe.output.id.startsWith('meal_dustling'));
      if (food && day > 0) {
        push(a, h + 2, 'cook', { recipeId: food.id });
        push(a, h + 3, 'foodUse', { itemId: food.output.id });
      }
    }
  }
  if (selected.length) {
    const leader = selected[0];
    for (let day = 0; day * DAY < scenario.hours; day++) {
      const hour = day * DAY + 7;
      const participants = selected.slice(0, Math.min(3, selected.length)).map(a => ({ agentId: a.id, contribution: 1 }));
      const event = { id: `${scenario.id}:event:${day}`, agentId: leader.id, hour,
        kind: day % 2 ? 'lab' : 'publicEvent', participants, cycleId: `${scenario.id}:cycle:${day}`,
        ...(day % 2 ? { locationId: authored.labLocationId } : { templateId: authored.publicEventTemplateId }) };
      if (hour < scenario.hours && activeIds(world, scenario, hour).includes(leader.id)) events.push(event);
      const claimHour = (day + 1) * DAY + 1;
      push(leader, claimHour, 'completionClaim', { completionId: event.id });
    }
  }
  return events.sort((a, b) => a.hour - b.hour || a.id.localeCompare(b.id));
}

function reservedIds(events, hour, onlineIds) {
  const online = new Set(onlineIds), ids = new Set();
  for (const event of events.filter(row => row.hour === hour)) {
    if (online.has(event.agentId)) ids.add(event.agentId);
    for (const participant of event.participants || []) if (online.has(participant.agentId)) ids.add(participant.agentId);
  }
  return [...ids];
}

const assumptions = [
  'Frequencies, attendance, activity achievements and observed injuries are explicit experiment assumptions, not live telemetry.',
  'Each scheduled participant reserves its full online hour; it cannot also perform ordinary hunting/gathering/crafting in that hour.',
  'Rewards, fees, resources and item quantities come from current authored/native rules; a rejected action contributes no imaginary sink.',
  'Initial marks, equipment, tools and established access are explicit endowment. The young profile starts at T1; a multiweek run does not prove automatic profession progression.',
  'Extra activities exercise a declared seeded sample independent of role/tier/premium. Other agents retain independent wallets; sampling is not extrapolated to full-server source coverage.',
  'Deaths, movement, anomaly damage, geographical travel, true resource competition and player strategy are covered only where an adapter explicitly says so.',
  'Scheduled boss/lab completion reserves time but does not measure its combat ammunition/healing costs; those completion margins are optimistic.',
  'Offline owners remain in custody and wealth distributions. An online count decrease never deletes money or physical goods.',
  'No game coefficient, NPC reward, premium rule, recipe or procurement policy is retuned by these scenarios.',
  'Supply pairs rerun both source modes from scratch. Authored includes native base XP parity and chronological completion, so its money delta is not the effect of a single policy coefficient.'
];
module.exports = { definitions, activeIds, schedule, reservedIds, choices, assumptions };
