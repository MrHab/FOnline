'use strict';

// Source declarations come from enabled server paths and authored definitions.
// Acquisition labels and disabled random tables are not renewable supplies.
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const crypto = require('node:crypto');
const tiers = require('../src/server/kromka-tiers');
const gathering = require('../src/server/gathering');
const market = require('../src/server/reward-market');
const auctionBootstrap = require('../src/server/reward-auction-bootstrap');
const baseJobs = require('../src/server/base-jobs');
const residents = require('../src/server/base-residents');
const artifact = require('../src/server/artifact-instances');
const culinary = require('../src/server/culinary');
const materialRecycling = require('../src/server/material-recycling');
const quests = require('../src/server/kromka-quests');
const activities = require('./reward-world-activities');
const { loadWorldEconomy } = require('../src/server/world-economy');
const ROOT = path.resolve(__dirname, '..');
const read = file => JSON.parse(fs.readFileSync(path.join(ROOT, file), 'utf8'));
const source = fs.readFileSync(path.join(ROOT, 'server.js'), 'utf8');
const catalogs = tiers.readTieredCatalogs(path.join(ROOT, 'data'));
const items = new Map(catalogs.itemCatalog.items.map(row => [row.id, row]));
const recipes = new Map(catalogs.recipeCatalog.recipes.map(row => [row.output.id, row]));
const economy = loadWorldEconomy(path.join(ROOT, 'data/kromka/economy.json'));
const baseCatalog = read('data/kromka/base-building.json'), residentCatalog = read('data/base-residents.json');
const artifactCatalog = read('data/artifacts.json'), eventCatalog = read('data/kromka/public-events.json');
const encounterCatalog = read('data/encounters.json'), tierConfig = catalogs.config;
const hideHuntCreatures = new Map(read('data/mutants.json').types.map(row => [row.id, row]));
const clone = value => structuredClone(value);
const safe = value => Number.isSafeInteger(value) && value >= 0;
const rows = value => Array.isArray(value) ? clone(value) : Object.entries(value || {}).map(([id, qty]) => ({ id, qty }));
const physical = value => rows(value).filter(row => row.id !== 'silver');
function functionSource(name) {
  const start = source.indexOf(`function ${name}(`), end = source.indexOf('\n}', start);
  if (start < 0 || end < start) throw new Error(`Missing native source formula ${name}`);
  return source.slice(start, end + 2);
}
const native = vm.createContext({ Object, Number, Math, String,
  clamp: (n, a, b) => Math.max(a, Math.min(b, n)), serverBaseItemId: id => id,
  serverSkillNorm: (a, id) => Number(a.profile?.[`${id}Norm`] || 0),
  serverTalentLevel: (a, id) => Number(a.profile?.talentRanks?.[id] || 0),
  serverPlayerItemCondition: (a, id) => a.conditions?.get(id)?.[0]?.c ?? null,
  calculateResidentBonuses: residents.calculateResidentBonuses, KROMKA_BASE_RESIDENT_CATALOG: residentCatalog,
  serverItemStackLimit: id => items.get(id)?.stackLimit || 1 });
vm.runInContext(source.match(/^const ECONOMY_RULES = Object.freeze\(\{[\s\S]*?^\}\);/m)[0]
  + '\nglobalThis.rules=ECONOMY_RULES;\n'
  + source.match(/^const SERVER_SALVAGE_RULES = \{[\s\S]*?^\};/m)[0]
  + '\n' + source.match(/^const SERVER_WEAPONS = \{[\s\S]*?^\};/m)[0] + '\n'
  + functionSource('serverSalvageChance') + '\nglobalThis.salvageRules=SERVER_SALVAGE_RULES;', native);
let corpus, cachedGraph, recyclingPolicy;
function recycling(api) {
  if (!recyclingPolicy) {
    const byId = new Map(catalogs.recipeCatalog.recipes.map(row => [row.id, row]));
    recyclingPolicy = materialRecycling.createNativeMaterialRecycling({ items: catalogs.itemCatalog.items,
      recipes: catalogs.recipeCatalog.recipes, plotConfig: economy.plots,
      clanCatalog: read('data/kromka/clan-bases.json'), progression: read('data/kromka/character-progression.json'),
      outputQty: (id, actor) => api.runtime.outputQty(byId.get(id), actor) });
  }
  return recyclingPolicy;
}
const baseSourceFiles = ['server.js', 'src/server/reward-auction-bootstrap.js', 'src/server/gathering.js', 'src/server/base-jobs.js', 'src/server/base-residents.js',
  'src/server/pve-container-activity.js', 'src/server/zone-builder.js', 'src/server/zone-runtime.js',
  'src/server/world-economy.js', 'src/server/artifact-instances.js', 'src/server/material-recycling.js',
  'src/server/crafting-plots.js', 'src/server/kromka-clan-benefits.js', 'src/server/kromka-clans.js',
  'src/server/building-tiers.js', 'data/kromka/building-tiers.json', 'data/kromka/clan-bases.json',
  'data/kromka/character-progression.json', 'data/kromka/tiers.json',
  'data/kromka/economy.json', 'data/kromka/base-building.json', 'data/base-residents.json',
  'data/artifacts.json', 'data/encounters.json', 'data/kromka/public-events.json', 'data/kromka/quests.json', 'data/loot-tables.json',
  'data/kromka/zone-graph.json', 'data/kromka/items.json', 'data/kromka/field-recipes.json', 'data/kromka/culinary.json', 'data/mutants.json'];
function tierRows(input, tier) {
  return rows(input).map(row => {
    const item = items.get(row.id), family = tierConfig.families.find(value => value.id === item?.family);
    return family && item.tier === 1 && tier > 1
      ? { ...row, id: (item.materialKind === 'refined' ? family.refined.ids : family.raw.ids)[tier - 1] } : row;
  });
}
function buildCorpus() {
  if (corpus) return corpus;
  const sources = {}, sourceFiles = [...baseSourceFiles], disabled = [], human = {};
  const add = row => { sources[row.id] = row; };
  for (const family of tierConfig.families.filter(row => row.resourceType)) for (let tier = 1; tier <= 5; tier++)
    add({ id: `gather:${family.raw.ids[tier - 1]}`, kind: 'gather', classification: 'renewableEnabled',
      itemId: family.raw.ids[tier - 1], yieldRows: [{ id: family.raw.ids[tier - 1], qty: null }],
      conditions: ['actual shared node/carcass charge', 'native profession/tool/condition/cycle gates'],
      refs: ['server.js:SERVER_RESOURCE_DEFS', 'server.js:harvestResource', 'data/kromka/tiers.json'],
      modelMissing: ['geographic travel and final zoneGrounds node count normalization'] });
  add({ id: `gatherByproduct:${catalogs.culinaryConfig.herbs.id}`, kind: 'gatherByproduct', classification: 'renewableEnabled',
    yieldRows: [{ id: catalogs.culinaryConfig.herbs.id, qty: null }], chance: catalogs.culinaryConfig.herbs.gatherChance,
    conditions: ['native successful fiber cycle and byproduct roll', 'actual shared fiber charge and time/tool gates'],
    refs: ['server.js:harvestResource', 'data/kromka/culinary.json'] });
  for (const creature of read('data/mutants.json').types.filter(row => row.classification !== 'human'))
    for (const tier of tierConfig.enemies.species[creature.id]?.tiers || []) {
      const qty = Math.max(0, Math.floor(Number(creature.loot?.trophyQty || 0)));
      const edible = culinary.trophyLoot(catalogs.culinaryConfig, creature.id, tier, Math.max(1, qty));
      const yielded = edible.length ? edible : qty > 0 ? [{ id: 'trophy', qty }] : [];
      if (yielded.length) add({ id: `hunt:${creature.id}:${tier}`, kind: 'natural', classification: 'renewableEnabled',
        species: creature.id, tier, yieldRows: yielded, conditions: ['actual creature kill and native trophy rows',
          'scenario combat cadence and authored ecological availability; no disabled extra loot-table rows'],
        refs: ['data/mutants.json', 'data/kromka/tiers.json', 'server.js:rollServerNaturalCreatureLoot'] });
    }
  const resourceFile = path.join(__dirname, 'reward-world-resources.js');
  const scope = fs.existsSync(resourceFile) ? require(resourceFile).buildLocationScope() : null;
  const enabled = scope ? new Set(scope.enabledLocationIds) : null;
  const zoneGraph = read('data/kromka/zone-graph.json'), parentTiers = new Map();
  for (const zone of zoneGraph.zones) {
    parentTiers.set(zone.id, zone.difficulty); if (zone.city) parentTiers.set(zone.city, zone.difficulty);
    for (const place of zone.places || []) parentTiers.set(place.locationId, zone.difficulty);
  }
  if (scope) sourceFiles.push(...scope.sourceFiles.map(file => path.relative(ROOT, file).replaceAll('\\', '/')));
  for (const directory of ['data/locations', 'data/zones/authored']) for (const file of fs.readdirSync(path.join(ROOT, directory)).filter(name => name.endsWith('.json')).sort()) {
    const ref = `${directory}/${file}`, loc = read(ref); sourceFiles.push(ref);
    if (enabled && !enabled.has(loc.id)) continue;
    const tier = Math.max(1, Math.min(5, loc.tier || tierConfig.locationTiers[loc.id] || loc.zone?.difficulty || parentTiers.get(loc.id) || 1));
    const rewardChests = [];
    for (const container of loc.containers || []) {
      if (!['explorationCache', 'pveReward'].includes(container.kind) || container.factionWarehouseSiteId) {
        if (container.loot?.length) disabled.push({ id: `container:${loc.id}:${container.id}`, reason: 'not-runtime-reward-container', ref });
        continue;
      }
      const yielded = tierRows(container.loot || container.items || container.inventory || [], tier).filter(row => items.has(row.id));
      if (container.rewardGate === 'locationClear' && loc.pveActivity) { rewardChests.push(...yielded); continue; }
      if (container.kind !== 'explorationCache' || container.rewardGate || container.bossLoot) continue;
      add({ id: `cache:${loc.id}:${container.id}`, kind: 'cache', classification: 'oneOff', locationId: loc.id,
        defId: container.id, tier, mode: loc.pvpMode || 'pve', yieldRows: yielded,
        locked: container.locked === true, terminalLocked: container.terminalLocked === true,
        conditions: ['once per character durable exploration journal', 'discovery/range/line of sight',
          ...(container.locked || container.terminalLocked ? ['native security success required; no invented unlock'] : [])],
        refs: [ref, 'server.js:serverPlayerWorldContainer', 'server.js:serverOpenExplorationCache'],
        modelMissing: container.locked || container.terminalLocked ? ['security action execution'] : ['scenario access/travel time'] });
    }
    if (rewardChests.length) add({ id: `lab:${loc.id}`, kind: 'lab', classification: 'renewableEnabled', locationId: loc.id,
      tier, mode: loc.pvpMode, yieldRows: rewardChests, resetMs: loc.pveActivity.resetMs,
      requiredIds: (loc.objects || []).filter(row => row.entity?.kind === 'npc' && row.entity.hostileToPlayer === true).map(row => row.id),
      conditions: ['all native required NPC defeats and participant proof', 'native reset deadline', 'individual chest security', 'shared base chest, personal premium at completion'],
      refs: [ref, 'src/server/pve-container-activity.js', 'server.js:serverEnsurePveContainerActivity'],
      modelMissing: ['full authored encounter combat and security execution; no automatic completion'] });
    for (const row of loc.objects || []) if (row.entity?.kind === 'npc' && row.entity.hostileToPlayer === true) {
      const definition = { ...row.entity, ...(row.equipment ? { equipment: row.equipment } : {}) };
      if (['raider', 'human', 'burned'].includes(definition.creatureTypeId || definition.species)) {
        const id = `location:${loc.id}:${row.id}`; human[id] = { ...definition, id: row.id };
        add({ id, kind: 'human', classification: loc.pveActivity ? 'renewableEnabled' : 'oneOff', locationId: loc.id,
          yieldRows: [{ id: 'ore', qty: null }, { id: 'weaponParts', qty: null }],
          conditions: ['native fresh NPC inventory and actual retained gear', 'actual hostile authored actor', 'shared world actor; no unproved respawn', 'scenario encounter availability'],
          refs: [ref, 'server.js:serverNpcPhysicalLootRows'], modelMissing: ['live faction supply snapshot/encounter population'] });
      }
    }
  }
  for (const [key, encounter] of Object.entries(encounterCatalog.encounters || encounterCatalog.templates || {}))
    for (const [index, actor] of (encounter.actors || []).entries()) if (actor.hostileToPlayer === true && (actor.role === 'raider' || ['raider', 'burned'].includes(actor.creatureTypeId))) {
      const id = `encounter:${key}:${index}`; human[id] = clone(actor);
      add({ id, kind: 'human', classification: 'renewableEnabled', species: actor.creatureTypeId || 'raider',
        yieldRows: [{ id: 'ore', qty: null }, { id: 'weaponParts', qty: null }],
        conditions: ['native fresh actor inventory/equipment and stochastic remnant retention', 'scenario encounter availability'],
        refs: ['data/encounters.json', 'server.js:serverNpcPhysicalLootRows'], modelMissing: ['live faction supply/encounter ecology'] });
    }
  for (const event of eventCatalog.templates || []) add({ id: `event:${event.id}`, kind: 'publicEvent', classification: 'renewableEnabled',
    templateId: event.id, yieldRows: rows(event.chest?.loot), conditions: ['actual spawned event/boss clear', 'shared chest channel/open deadline', 'personal contribution/premium frozen on completion'],
    refs: ['data/kromka/public-events.json', 'server.js:serverSettlePublicEventBalance'],
    modelMissing: ['full spawned event combat/support mechanics and opening clock'] });
  for (const job of baseCatalog.jobs) add({ id: `baseJob:${job.id}`, kind: 'baseJob', classification: 'renewableEnabled',
    jobId: job.id, stationTypeId: job.stationTypeId, costRows: physical(job.input), cashCost: job.input.silver || 0,
    yieldRows: rows(job.output), durationMs: job.durationMs,
    conditions: ['real owned paid base and actual station', 'actual held inputs', 'native queue/speed/due-time/claim', 'output stays in personal base storage until withdrawal'],
    refs: ['data/kromka/base-building.json', 'src/server/base-jobs.js', 'server.js:personalBaseAction'] });
  for (const resident of residentCatalog.residents) if (resident.bonus?.orePerHour)
    add({ id: `resident:${resident.id}`, kind: 'resident', classification: 'renewableEnabled', residentId: resident.id,
      yieldRows: [{ id: 'ore', qty: null }], ratePerHour: resident.bonus.orePerHour,
      conditions: ['actual recruited/assigned/loyal resident and required constructed objects', 'native elapsed clock and 72h cap', 'native ore stack cap'],
      refs: ['data/base-residents.json', 'src/server/base-residents.js', 'server.js:serverApplyResidentPassiveProduction'] });
  for (const [id, rule] of Object.entries(native.salvageRules)) add({ id: `salvage:${id}`, kind: 'salvage', classification: 'renewableEnabled',
    inputId: id, costRows: [{ id, qty: 1 }], yieldRows: rows(rule.out), chance: rule.chance,
    conditions: ['destroy actual held bag unit on an accepted attempt, even if its roll fails', 'recycler perk',
      'native condition/skills/perks chance capped by verified minimum consumed primary-material value',
      'missing manufacturing basis refuses before destruction; finite input custody is required'],
    refs: ['server.js:SERVER_SALVAGE_RULES', 'server.js:performServerSalvageItem', 'src/server/material-recycling.js'] });
  for (const type of artifactCatalog.types || []) for (let tier = artifact.baseTierOfType(type); tier <= 5; tier++) add({
    id: `artifactSalvage:${type.id}:${tier}`, kind: 'artifactSalvage', classification: 'renewableEnabled', typeId: type.id, tier,
    inputId: type.itemId, costRows: [{ id: type.itemId, qty: 1 }], yieldRows: artifact.salvageYields({ typeId: type.id, tier }, artifactCatalog),
    conditions: ['actual identified unique artifact instance', 'actual field discovery prerequisite; no artifact generation'],
    refs: ['data/artifacts.json', 'src/server/artifact-instances.js', 'server.js:salvageArtifact'] });
  for (const quest of quests.allQuests(read('data/kromka/quests.json'))) for (const [variant, reward] of [['base', quest.reward], ...(quest.outcomes || []).filter(row => typeof row === 'object').map(row => [row.id, row.reward])])
    if (reward?.items) add({ id: `quest:${quest.id}:${variant}`, kind: 'quest', classification: 'oneOff', questId: quest.id,
      yieldRows: rows(reward.items), conditions: ['actual per-character quest completion/outcome proof'],
      refs: ['data/kromka/quests.json', 'server.js:serverGrantActivityReward'], modelMissing: ['quest objective execution; scheduled activity only'] });
  for (const kind of ['reward', 'supply', 'auction']) for (const row of market.bootstrapRows(catalogs.itemCatalog.items, economy.blackMarket, kind)) add({
    id: `bootstrap:${kind}:${row.id}`, kind: 'bootstrap', classification: 'finiteBootstrap', yieldRows: [row],
    conditions: ['finite opening profile only; never replenished as a world source'], refs: ['data/kromka/economy.json', 'src/server/reward-market.js:bootstrapRows'] });
  for (const row of auctionBootstrap.constructionStarterRows(catalogs.itemCatalog.items, economy.blackMarket, 'world')) add({
    id: `bootstrap:construction:${economy.blackMarket.bootstrap.constructionStarter.id}:v${economy.blackMarket.bootstrap.constructionStarter.version}:${row.id}`,
    kind: 'bootstrap', classification: 'finiteBootstrap', yieldRows: [row],
    conditions: ['finite construction opening source once per actual auction book; model has one book',
      'never replenished by shortage, restart, expiry, or a new participant'],
    refs: ['data/kromka/economy.json', 'src/server/reward-auction-bootstrap.js:stageAuctionSeed'] });
  disabled.push({ id: 'randomLootTables', reason: native.rules.randomLootTables ? 'enabled' : 'disabled-in-production', ref: 'server.js:ECONOMY_RULES' },
    { id: 'dailyContainerRestock', reason: native.rules.dailyContainerRestock ? 'enabled' : 'disabled-in-production', ref: 'server.js:ECONOMY_RULES' });
  corpus = { sources, human, sourceFiles: [...new Set(sourceFiles)].sort(), disabled,
    locationScope: scope ? { enabledLocationIds: scope.enabledLocationIds, excludedLocations: scope.excludedLocations } : null };
  return corpus;
}
function graph() {
  if (cachedGraph) return clone(cachedGraph);
  const c = buildCorpus(), byItem = {}, targets = new Set(['medicine', 'chemicals', 'electronics', 'ore', 'culinaryHerbs', 'ammo9', 'medkit', 'repairKit']);
  for (const item of items.values()) if (item.culinaryRole === 'meal' || item.tier >= 1 && item.tier <= 5 && (item.category === 'weapons' || item.category === 'armor' || item.conditionMode !== 'none')) targets.add(item.id);
  function visit(id) {
    if (byItem[id]) return;
    const recipe = recipes.get(id), matches = Object.values(c.sources).filter(row => row.yieldRows?.some(value => value.id === id));
    byItem[id] = { itemId: id, recipes: recipe ? [clone(recipe)] : [], jobs: [], roots: { renewableEnabled: [], oneOff: [], finiteBootstrap: [], modelMissing: [], gameMissing: [] },
      conditions: [], refs: [], recipeInputIds: recipe ? Object.keys(recipe.inputs) : [], sourceInputIds: [] };
    for (const match of matches) {
      byItem[id].roots[match.classification].push(match.id);
      if (match.modelMissing?.length) byItem[id].roots.modelMissing.push({ sourceId: match.id, reasons: match.modelMissing });
      byItem[id].conditions.push({ sourceId: match.id, requirements: match.conditions });
      if (match.kind === 'baseJob') byItem[id].jobs.push(clone(baseCatalog.jobs.find(row => row.id === match.jobId)));
      byItem[id].refs.push(...match.refs);
      for (const input of match.costRows || []) { byItem[id].sourceInputIds.push(input.id); visit(input.id); }
    }
    if (recipe) for (const input of Object.keys(recipe.inputs)) visit(input);
    if (!recipe && !matches.some(row => row.classification === 'renewableEnabled'))
      byItem[id].roots.gameMissing.push('no-enabled-renewable-primary-source-confirmed');
    byItem[id].refs = [...new Set(byItem[id].refs)].sort();
    byItem[id].sourceInputIds = [...new Set(byItem[id].sourceInputIds)].sort();
  }
  for (const id of targets) visit(id);
  cachedGraph = { version: 1, targets: [...targets].sort(), byItem, sources: clone(c.sources), sourceFiles: c.sourceFiles,
    disabledSources: c.disabled, locationScope: c.locationScope, rules: clone(native.rules), coverage: coverage() };
  return clone(cachedGraph);
}
function closurePaths(itemId, { maxDepth = 8 } = {}) {
  const g = cachedGraph || graph();
  if (!g.byItem[itemId]) return null;
  const walk = (id, trail) => {
    if (trail.includes(id)) return { itemId: id, cycle: [...trail.slice(trail.indexOf(id)), id], executable: false };
    if (trail.length >= maxDepth) return { itemId: id, truncated: true, executable: false };
    const row = g.byItem[id]; if (!row) return { itemId: id, missing: true, executable: false };
    const next = [...trail, id];
    return { itemId: id, executable: null, executionRequires: 'actual-world inventory, ownership, gates and clock preflight',
      recipes: row.recipes.map(recipe => ({ recipeId: recipe.id, station: recipe.station, tier: recipe.tier,
        silverFee: recipe.silverFee, workSeconds: recipe.workSeconds, output: recipe.output,
        inputs: Object.entries(recipe.inputs).map(([input, qty]) => ({ qty, path: walk(input, next) })) })),
      jobs: row.jobs.map(job => ({ jobId: job.id, stationTypeId: job.stationTypeId, durationMs: job.durationMs, output: job.output,
        prerequisite: 'owned base with constructed station and paid inputs; no free base',
        inputs: Object.entries(job.input).map(([input, qty]) => ({ qty, path: walk(input, next) })) })),
      renewableAlternatives: row.roots.renewableEnabled.map(key => ({ sourceId: key, kind: g.sources[key].kind,
        costs: g.sources[key].costRows || [], conditions: g.sources[key].conditions,
        modelMissing: g.sources[key].modelMissing || [] })),
      oneOff: row.roots.oneOff, finiteBootstrap: row.roots.finiteBootstrap, gameMissing: row.roots.gameMissing };
  };
  return walk(itemId, []);
}
function state(world) {
  const s = world.sources ||= {};
  if (s.version && s.version !== 1) throw new Error('Unsupported source state');
  s.version = 1; s.heads ||= {}; s.receipts ||= {}; s.cacheClaims ||= {}; s.sharedTargets ||= {};
  s.metrics ||= { attempts: 0, accepted: 0, bySource: {} }; return s;
}
function random(world) {
  let value = world.randomState >>> 0; value ^= value << 13; value ^= value >>> 17; value ^= value << 5;
  world.randomState = value >>> 0; return world.randomState / 4294967296;
}
function assumptions(world) { return world.options?.sourceAssumptions || {}; }
function agentOf(world, a) { return world.agents.get(typeof a === 'string' ? a : a?.id); }
// Selection only. The core must pay for and complete a native hunt before a
// transient carcass exists; this helper never grants hide or reserves a beast.
function findHideHunt(world, owner, itemId) {
  if (world?.options?.sourceMode !== 'authored' || world.options.strategyMode !== 'maintained'
    || typeof world.agents?.get !== 'function') return null;
  const a = agentOf(world, owner), family = tierConfig.families.find(row => row.resourceType === 'hide');
  const tier = (family?.raw.ids || []).indexOf(itemId) + 1;
  if (!a || !tier || !Number.isInteger(a.tier) || a.tier < 1 || a.tier > 5
    || !(tierConfig.hideDrops.qty || []).some(qty => qty > 0)) return null;
  const eligible = tierConfig.hideDrops.species.filter(species => {
    const creature = hideHuntCreatures.get(species);
    return creature && creature.classification !== 'human' && creature.hostileByDefault === true
      && Number(creature.stats?.hp) > 0 && Number(creature.stats?.attack) > 0
      && tierConfig.enemies.species[species]?.tiers.includes(tier);
  });
  const current = eligible.includes(a.species), species = current ? a.species : eligible[0];
  if (!species) return null;
  const sameTier = tier === a.tier;
  const mode = sameTier ? a.mode : ['pve', 'pve', 'pvp', 'pvpFullDrop', 'pvpBlack'][tier - 1];
  if (!Object.hasOwn(economy.blackMarket.dangerMoney, mode)) return null;
  return { species, tier, itemId, mode, sourceKind: 'native-hide-hunt',
    selectionBasis: current ? 'current-species' : 'authored-fallback',
    modeBasis: sameTier ? 'agent-route' : 'tier-profile-assumption',
    selectionCoverage: { nativeSpeciesAndTier: true, geography: false, spawnPopulation: false,
      encounterAvailability: 'scenario-assumption' } };
}
function operation(world, a, input) {
  return { ...input, operationId: `${a.id}:${input.id}:${(world.sources?.heads?.[a.id] || 0) + 1}` };
}
function opportunities(world, owner, itemId, needed = 1) {
  const a = agentOf(world, owner); if (!a || !items.has(itemId) || !safe(needed) || !needed) return [];
  const c = buildCorpus(), result = [], base = world.activities?.bases?.[a.id];
  const add = op => result.push(operation(world, a, { itemId, needed, cashCost: 0, costRows: [], milliseconds: 0, ...op }));
  if (base?.rights?.granted) {
    if (base.inventory[itemId] > 0) add({ id: `baseWithdraw:${itemId}`, kind: 'baseWithdraw', qty: Math.min(needed, base.inventory[itemId]) });
    for (const job of baseCatalog.jobs.filter(row => row.output[itemId])) {
      const running = (base.jobs || []).find(row => row.typeId === job.id && !row.claimed);
      if (running) add({ id: `baseJobClaim:${running.id}`, kind: 'baseJobClaim', jobId: running.id, nextAvailableAt: running.completesAt });
      else {
        const bonuses = residents.calculateResidentBonuses(clone(base), residentCatalog);
        const quoted = baseJobs.startBaseJob(clone(base), job.id, baseCatalog, id => a.inventory.get(id) || 0, world.now,
          { queueLimit: 4 + Math.max(0, Math.min(4, Math.floor(bonuses.extraOrders || 0))),
            inputSavingPct: { culinaryHerbs: Math.max(0, Math.min(.9, Number(bonuses.herbInputSavingPct || 0))) } });
        const speed = (1 + Math.max(0, Math.min(.6, bonuses.productionSpeedPct || 0))) * (a.premium ? economy.accountSin.premium.baseJobSpeedMultiplier : 1);
        if (quoted.ok) add({ id: `baseJobStart:${job.id}`, kind: 'baseJobStart', jobId: job.id, costRows: physical(quoted.input),
          asyncDurationMs: speed > 1 ? Math.round(Math.max(1000, quoted.record.completesAt - quoted.record.startedAt) / speed)
            : quoted.record.completesAt - quoted.record.startedAt });
      }
    }
    if (itemId === 'ore') {
      const bonuses = residents.calculateResidentBonuses(clone(base), residentCatalog);
      if (bonuses.orePerHour > 0) add({ id: 'resident:ore', kind: 'resident', nextAvailableAt: (base.lastResidentProductionAt || world.now) + Math.ceil(3600000 / bonuses.orePerHour) });
    }
  }
  const gather = c.sources[`gather:${itemId}`];
  if (gather && world.resources?.some(row => row.itemId === itemId && row.charges > 0 && (!row.expiresAt || row.expiresAt > world.now)))
    add({ ...gather, delegated: true });
  if (itemId === catalogs.culinaryConfig.herbs.id) {
    const family = tierConfig.families.find(row => row.resourceType === 'fiber');
    const nodes = (world.resources || []).filter(row => family.raw.ids.includes(row.itemId)
      && (!row.expiresAt || row.expiresAt > world.now) && (row.charges > 0 || row.respawnAt > world.now))
      .filter(row => { const tier = items.get(row.itemId).tier || 1;
        const toolTier = Math.max(0, ...[...a.inventory].filter(([id, n]) => n > 0
          && (items.get(id)?.tierGroup || id) === row.toolId).map(([id]) => items.get(id).tier || 1));
        const skill = tiers.professionForFamily(tierConfig, 'gather', family.id);
        const maxTier = world.options.progressionMode === 'native'
          ? tiers.professionGatherMaxTier(tierConfig, a.professionXp?.[skill.id] || 0)
          : a.professionTier + tierConfig.gathering.skillTierAhead;
        return tier <= maxTier && gathering.toolAllowsNode(tierConfig, { tier: toolTier }, tier); })
      .sort((left, right) => (left.charges ? 0 : left.respawnAt) - (right.charges ? 0 : right.respawnAt)
        || (items.get(left.itemId).tier || 1) - (items.get(right.itemId).tier || 1));
    const node = nodes[0];
    if (node) add({ ...c.sources[`gatherByproduct:${itemId}`], kind: 'gather', gatherItemId: node.itemId,
      ...(node.charges ? {} : { nextAvailableAt: node.respawnAt }), delegated: true });
  }
  for (const species of new Set([a.species, ...(assumptions(world).naturalSpecies || [])])) {
    const row = c.sources[`hunt:${species}:${a.tier}`];
    if (row?.yieldRows.some(value => value.id === itemId)) add({ ...row, delegated: true });
  }
  for (const id of assumptions(world).personalCaches || []) {
    const row = c.sources[id];
    if (row?.kind !== 'cache' || row.locked || row.terminalLocked || !row.yieldRows.some(value => value.id === itemId)
      || world.sources?.cacheClaims?.[`${a.id}:${id}`]) continue;
    const milliseconds = assumptions(world).cacheAccessMs;
    if (safe(milliseconds) && milliseconds > 0) add({ ...row, milliseconds, frequencyBasis: 'explicit scenario travel/access allocation; no authored movement simulation' });
  }
  for (const id of assumptions(world).humanSourceIds || []) if (c.sources[id]?.yieldRows.some(row => row.id === itemId)) {
    const target = world.sources?.sharedTargets?.[id];
    if (target?.reservedBy && target.reservedBy !== a.id || target?.claimedAt && !(safe(target.nextAvailableAt) && target.nextAvailableAt <= world.now)) continue;
    add({ ...c.sources[id], delegated: true });
  }
  if ((a.profile?.talentRanks?.recycler || 0) > 0) for (const [id, rule] of Object.entries(native.salvageRules))
    if (rule.out[itemId] && a.inventory.get(id) > 0) add({ ...c.sources[`salvage:${id}`] });
  for (const lots of a.conditions?.values() || []) {
    const record = lots[0]?.record?.artifact; if (!record || !record.revealed) continue;
    const key = `artifactSalvage:${record.typeId}:${record.tier}`, row = c.sources[key];
    if (row?.yieldRows.some(value => value.id === itemId)) add({ ...row, recordId: record.id });
  }
  return result.sort((left, right) => (left.nextAvailableAt || world.now) - (right.nextAvailableAt || world.now));
}
function findSource(world, a, itemId, needed = 1) { return opportunities(world, a, itemId, needed)[0] || null; }
function resolveHumanSource(op) { return clone(buildCorpus().human[typeof op === 'string' ? op : op?.id] || null); }
function refresh(world) { if (world.activities?.version === 1) activities.snapshot(world); }
function advanceSources(world, api, throughTime = world.now) {
  if (!safe(throughTime) || throughTime > world.now) throw new RangeError('Source clock cannot advance beyond world time');
  let accepted = 0;
  const ctx = vm.createContext({ Math, Number, calculateResidentBonuses: residents.calculateResidentBonuses,
    KROMKA_BASE_RESIDENT_CATALOG: residentCatalog, serverItemStackLimit: id => items.get(id)?.stackLimit || 1,
    serverRecordItemFlow: (flow, now) => market.recordItemFlow(world.book, world.config, flow, now) });
  vm.runInContext(functionSource('serverApplyResidentPassiveProduction'), ctx);
  for (const base of Object.values(world.activities?.bases || {})) accepted += ctx.serverApplyResidentPassiveProduction(base, throughTime);
  if (accepted > 0 && world.options?.budgetMode === 'native') require('./reward-world-budget')
    .invalidateScope(world, 'nondelegated-source-cost-adapters-unconfirmed');
  refresh(world); return { ok: true, accepted };
}
function execute(world, api, a, op) {
  const s = state(world), base = world.activities?.bases?.[a.id];
  if (op.nextAvailableAt > world.now) return { ok: false, pending: true, reason: 'source-not-ready', readyAt: op.nextAvailableAt };
  if (op.kind === 'gather') return api.gather(world, a, op.gatherItemId || op.itemId);
  if (op.kind === 'natural') return api.hunt(world, a, { species: op.species });
  if (op.kind === 'human') return api.hunt(world, a, { species: op.species || resolveHumanSource(op)?.creatureTypeId || 'raider', sourceId: op.id });
  if (op.kind === 'baseWithdraw') {
    const granted = api.grantItems(world, a, [{ id: op.itemId, qty: op.qty }], { source: null });
    if (granted.ok === false) return granted;
    base.inventory[op.itemId] -= op.qty; if (!base.inventory[op.itemId]) delete base.inventory[op.itemId]; refresh(world);
    return { ok: true, items: [{ id: op.itemId, qty: op.qty }] };
  }
  if (op.kind === 'baseJobStart') {
    const bonuses = residents.calculateResidentBonuses(base, residentCatalog);
    const started = baseJobs.startBaseJob(base, op.jobId, baseCatalog, id => a.inventory.get(id) || 0, world.now,
      { queueLimit: 4 + Math.max(0, Math.min(4, Math.floor(bonuses.extraOrders || 0))),
        inputSavingPct: { culinaryHerbs: Math.max(0, Math.min(.9, Number(bonuses.herbInputSavingPct || 0))) } });
    if (!started.ok) return { ok: false, reason: started.error };
    const speed = (1 + Math.max(0, Math.min(.6, bonuses.productionSpeedPct || 0))) * (a.premium ? economy.accountSin.premium.baseJobSpeedMultiplier : 1);
    if (speed > 1) started.record.completesAt = world.now + Math.round(Math.max(1000, started.record.completesAt - world.now) / speed);
    started.record.id = `source_job_${crypto.createHash('sha256').update(op.operationId).digest('hex').slice(0, 40)}`;
    const spent = api.consumeItems(world, a, physical(started.input), 'base-job-input'); if (!spent.ok) return spent;
    refresh(world); return { ok: true, pending: true, reason: 'native-base-job-running', readyAt: started.record.completesAt, jobId: started.record.id, inputs: started.input };
  }
  if (op.kind === 'baseJobClaim') {
    const claimed = baseJobs.claimBaseJob(base, op.jobId, baseCatalog, world.now); if (!claimed.ok) return { ok: false, reason: claimed.error };
    const bonuses = residents.calculateResidentBonuses(base, residentCatalog);
    const ctx = vm.createContext({ Object, Number, Math,
      serverRecordItemFlow: (flow, now) => market.recordItemFlow(world.book, world.config, flow, now),
      serverRecordMonetaryFlow: () => { throw new Error('Unexpected base job cash output'); } });
    vm.runInContext(functionSource('serverApplyBaseJobOutput'), ctx);
    ctx.serverApplyBaseJobOutput(base, claimed.output, bonuses, world.now, claimed.record?.typeId || ''); refresh(world);
    return { ok: true, items: rows(claimed.output), custody: 'base-storage' };
  }
  if (op.kind === 'resident') { advanceSources(world, api); return { ok: true, custody: 'base-storage' }; }
  if (op.kind === 'cache') {
    const spent = api.spendTime(world, a, op.milliseconds); if (!spent.ok) return spent;
    const ownerId = `character:${a.id}`, eventId = crypto.createHash('sha256')
      .update(JSON.stringify(['exploration', ownerId, op.locationId, op.defId])).digest('hex');
    const marks = op.yieldRows.filter(row => row.id === 'silver').reduce((n, row) => n + row.qty, 0);
    const reward = market.awardActivity(world.book, world.config, { eventId, now: world.now, kind: 'cache',
      tier: op.tier, mode: op.mode, baseMarks: marks, baseXp: 0, allowGear: false,
      participants: [{ id: a.id, contribution: 1, marksMultiplier: a.premium ? 1.5 : 1,
        xpMultiplier: a.premium ? 1.5 : 1, lootMultiplier: a.premium ? 1.5 : 1 }] });
    if (reward.replay) return { ok: false, reason: 'native-cache-receipt-without-person-claim' };
    const drawn = market.drawAuthoredLoot(world.book, world.config, physical(op.yieldRows), { now: world.now, minCondition: 100,
      lootMultiplier: a.premium ? 1.5 : 1, eventId: `${eventId}:authored`, ownerId });
    const grant = api.grantItems(world, a, drawn.loot, { source: null, drawn }); if (!grant.ok) return grant;
    api.credit(world, a, reward.awards[0].marks, { kind: 'issue', id: 'personal-cache', from: 'reward-market' });
    s.cacheClaims[`${a.id}:${op.id}`] = world.now;
    return { ok: true, items: drawn.loot, marks: reward.awards[0].marks };
  }
  if (op.kind === 'salvage' || op.kind === 'artifactSalvage') {
    if (typeof api.destroyItems !== 'function') return { ok: false, reason: 'native-destruction-api-unavailable' };
    let output, success = true, chance = 1;
    if (op.kind === 'artifactSalvage') {
      const held = [...a.conditions.values()].flatMap(lots => lots.map(lot => lot.record)).find(record => record?.artifact?.id === op.recordId);
      if (!held?.artifact?.revealed) return { ok: false, reason: 'identified-artifact-not-held' };
      output = artifact.salvageYields(held.artifact, artifactCatalog);
    } else {
      const record = a.conditions.get(op.inputId)?.[0]?.record;
      if (record && Number(record.loadedAmmo || record.loaded || 0) > 0) return { ok: false, reason: 'loaded-salvage-runtime-unmodeled' };
      const quote = recycling(api).quote({ itemId: op.inputId, outputs: rows(native.salvageRules[op.inputId].out),
        nativeChance: native.serverSalvageChance(a, op.inputId) });
      if (!quote.complete || quote.chance <= 0) return { ok: false, reason: 'recycling-basis-unconfirmed' };
      chance = quote.chance; success = random(world) < chance;
      output = success ? quote.outputs : [];
    }
    const destroyed = api.destroyItems(world, a, [{ id: op.inputId, qty: 1 }], op.id); if (!destroyed.ok) return destroyed;
    const granted = api.grantItems(world, a, physical(output), { source: 'recycled' }); if (!granted.ok) return granted;
    return { ok: true, success, chance, items: physical(output), marks: 0 };
  }
  return { ok: false, reason: 'source-adapter-unimplemented' };
}
function performSource(world, api, owner, requested) {
  const a = agentOf(world, owner); if (!a || !requested) return { ok: false, reason: 'unknown-source-owner' };
  const previous = world.sources?.receipts?.[requested.operationId]; if (previous) return { ...clone(previous), replay: true };
  const op = opportunities(world, a, requested.itemId, requested.needed).find(row => row.id === requested.id);
  if (!op || op.operationId !== requested.operationId) return { ok: false, reason: 'stale-or-unavailable-source' };
  // Delegated core actions have their own native timing and atomic boundaries.
  const run = draft => {
    const agent = agentOf(draft, a), before = new Map(agent.inventory), wallet = agent.wallet;
    if (!op.delegated && draft.options?.budgetMode === 'native') require('./reward-world-budget')
      .invalidateScope(draft, 'nondelegated-source-cost-adapters-unconfirmed');
    const result = execute(draft, api, agent, op); if (result.ok === false) return result;
    return acceptDelegated(draft, api, agent, op, result, { inventory: [...before], wallet });
  };
  return op.delegated ? run(world) : api.transaction(world, run);
}
function acceptDelegated(world, api, owner, op, result, before) {
  const agent = agentOf(world, owner); if (!agent || result?.ok === false) return result || { ok: false, reason: 'no-native-source-result' };
  const s = state(world), previous = s.receipts[op.operationId]; if (previous) return { ...clone(previous), replay: true };
  const inventory = before.inventory instanceof Map ? before.inventory : new Map(before.inventory);
  const accepted = { ...result, sourceId: op.id, operationId: op.operationId, milliseconds: result.milliseconds ?? op.milliseconds,
    walletDelta: agent.wallet - before.wallet, inventoryDelta: [...new Set([...inventory.keys(), ...agent.inventory.keys()])]
      .map(id => ({ id, qty: (agent.inventory.get(id) || 0) - (inventory.get(id) || 0) })).filter(row => row.qty) };
  s.heads[agent.id] = (s.heads[agent.id] || 0) + 1; s.receipts[op.operationId] = clone(accepted);
  s.metrics.attempts++; s.metrics.accepted++;
  const metric = s.metrics.bySource[op.id] ||= { accepted: 0, milliseconds: 0, spentMarks: 0, gained: {} };
  metric.accepted++; metric.milliseconds += accepted.milliseconds || 0; metric.spentMarks += Math.max(0, -accepted.walletDelta);
  for (const row of accepted.inventoryDelta) if (row.qty > 0) metric.gained[row.id] = (metric.gained[row.id] || 0) + row.qty;
  world.sourceMetrics = clone(s.metrics); refresh(world); return accepted;
}
function coverage() {
  return { complete: false, noInventedSupply: true, nativeAdapters: ['accepted finite gather nodes', 'authored hostile human via core native hunt',
    'paid personal base jobs, storage withdrawal and assigned resident elapsed production', 'held-item/identified-artifact salvage', 'explicit unlocked personal cache access'],
    missing: ['full lab/event combat, locks/terminals and public chest opening clock',
      'geographic movement/carry/slots', 'live faction supply and encounter population',
      'automatic resident recruitment/acquisition'],
    assumptions: ['No encounter, cache-access or injury frequency inferred.', 'personalCaches/humanSourceIds are explicit scenario allowlists.',
      'cacheAccessMs is a declared scenario travel/access allocation, not measured native movement.',
      'Lab/event renewable rewards are not granted without an implemented combat/gate adapter.',
      'randomLootTables=false and dailyContainerRestock=false; acquisition metadata does not prove a source.'] };
}
module.exports = { graph, closurePaths, coverage, opportunities, findSource, performSource, acceptDelegated, advanceSources, resolveHumanSource,
  findHideHunt,
  sourceFiles: () => [...buildCorpus().sourceFiles] };
