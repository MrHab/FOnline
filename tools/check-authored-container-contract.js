#!/usr/bin/env node
'use strict';

// Validate playable authored definitions through the real zone loader and NPC
// adapters. No terrain, scene, account or save is written by this check.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const { createZoneRuntime } = require('../src/server/zone-runtime');
const { buildZone } = require('../src/server/zone-builder');
const { zoneRecipe } = require('../src/server/zone-graph');
const { loadZoneCatalog } = require('../src/server/zone-chunks');

const root = path.resolve(__dirname, '..');
const read = file => JSON.parse(fs.readFileSync(path.join(root, file), 'utf8'));
const source = fs.readFileSync(path.join(root, 'server.js'), 'utf8');
const adapters = vm.createContext({ Math, Number, String, Array, Object });
for (const name of ['locationDefinitionObjectTags', 'locationDefinitionObjectEntity',
  'locationDefinitionObjectModel', 'locationDefinitionObjectIsNpc']) {
  const start = source.indexOf(`function ${name}(`);
  assert(start >= 0, `The active NPC adapter ${name} is unavailable`);
  vm.runInContext(source.slice(start, source.indexOf('\n}', start) + 2), adapters);
}

const definitions = fs.readdirSync(path.join(root, 'data/locations')).filter(file => file.endsWith('.json'))
  .sort().map(file => read(`data/locations/${file}`));
const named = definitions.flatMap(location => (location.containers || []).map(container => ({ location, container })));
const discoveryIds = new Set([
  ...Array.from({ length: 8 }, (_, i) => `coreZone/outskirts_cache_${i + 1}`),
  ...Array.from({ length: 4 }, (_, i) => `coreZone/middle_cache_${i + 1}`),
  'coreZone/center_cache_a', 'coreZone/center_cache_b', 'wasteland/wasteland_cache_3'
]);
const activities = ['coreLabAlloy', 'coreLabCircuit', 'coreLabSpectrum', 'coreLabSprout',
  'coreLabCenterService', 'coreLabCenterResearch'];
const sku = new Map(read('data/kromka/items.json').items.map(item => [item.id, item]));
const seen = new Set();
let namedDiscoveries = 0, rewards = 0;

function inspectContainer(location, container) {
  const key = `${location.id}/${container.id}`;
  assert(container.id && /^[a-zA-Z0-9_-]+$/.test(container.id), `${key}: stable authored ID`);
  assert(!seen.has(key), `${key}: duplicate authored identity`);
  seen.add(key);
  for (const row of container.loot || []) {
    assert(sku.has(row.id), `${key}: unknown loot SKU ${row.id}`);
    assert(Number.isSafeInteger(row.qty) && row.qty > 0, `${key}: finite positive quantity`);
  }
  assert(['explorationCache', 'pveReward'].includes(container.kind), `${key}: uncategorized free loot`);
  if (container.kind === 'explorationCache') {
    assert.equal(container.hidden, true, `${key}: discoveries are hidden`);
    assert.equal(container.discoveryRadius, 2.6, `${key}: authored detection radius`);
    assert(Number.isFinite(container.tx) && Number.isFinite(container.tz), `${key}: authored placement`);
    assert(!container.factionWarehouseSiteId && !container.lootBag, `${key}: owned custody cannot become discovery loot`);
    return;
  }
  assert.notEqual(container.hidden, true, `${key}: reward locker is not a disguised discovery`);
  if (container.bossLoot) {
    assert.equal(container.bossLoot, location.lab?.worldBoss?.id, `${key}: actual boss gate`);
    return;
  }
  assert.equal(container.rewardGate, 'locationClear', `${key}: confirmed PvE clearance required`);
  assert.equal(location.pveActivity?.id, `${location.id}_clearance`, `${key}: stable activity ID`);
  const hostiles = (location.objects || []).filter(row => adapters.locationDefinitionObjectIsNpc(row)
    && adapters.locationDefinitionObjectEntity(row).hostileToPlayer === true);
  assert(hostiles.length > 0, `${key}: no actual server-spawnable hostile objective`);
  assert.equal(new Set(hostiles.map(row => row.id)).size, hostiles.length, `${key}: stable distinct guard IDs`);
}

for (const entry of named) {
  inspectContainer(entry.location, entry.container);
  if (entry.container.kind === 'explorationCache') {
    namedDiscoveries++;
    assert(discoveryIds.delete(`${entry.location.id}/${entry.container.id}`), 'Unexpected named discovery');
  } else if (entry.container.kind === 'pveReward') rewards++;
}
assert.equal(namedDiscoveries, 15);
assert.equal(discoveryIds.size, 0);
assert.equal(rewards, 18);
for (const id of ['balanceBunker', 'vectorLab', 'tutorialCaravanYard'])
  assert.deepEqual(definitions.find(row => row.id === id).containers, [], `${id}: removed free loot must not return`);
for (const id of activities) {
  const location = definitions.find(row => row.id === id);
  assert.equal(location.pveActivity.resetMs, 300000, `${id}: five-minute author cooldown`);
}
for (const [locationId, component] of [['coreLabSprout', 'bioReagent'], ['coreLabCircuit', 'circuitModule'],
  ['coreLabAlloy', 'alloyPlate'], ['coreLabSpectrum', 'spectrumSample']]) {
  assert(named.some(row => row.location.id === locationId && row.container.kind === 'pveReward'
    && row.container.loot.some(item => item.id === component)), `${locationId}: progression supply lost`);
}

const graph = read('data/kromka/zone-graph.json');
const runtime = createZoneRuntime({ graph, zonesDir: path.join(root, 'data/zones'), normalize: row => row });
const locations = {};
let zones = 0, sectorDiscoveries = 0;
for (const zone of graph.zones.filter(row => !row.city)) {
  const definition = runtime.ensure(locations, zone.id);
  assert(definition && !definition.zoneStub, `${zone.id}: actual loader must return the full definition`);
  const authoredFile = path.join(root, 'data/zones/authored', `${zone.id}.json`);
  if (!fs.existsSync(authoredFile)) continue;
  zones++;
  const authored = JSON.parse(fs.readFileSync(authoredFile, 'utf8'));
  assert.deepEqual(definition.containers, authored.containers, `${zone.id}: loader dropped or changed authored containers`);
  for (const container of definition.containers || []) {
    inspectContainer(definition, container);
    assert.equal(container.kind, 'explorationCache');
    assert.equal(container.site, undefined, `${zone.id}/${container.id}: free site crate survived`);
    sectorDiscoveries++;
  }
}
assert.equal(sectorDiscoveries, 704, 'The existing authored sector discoveries must remain available');

// A future freeze must keep the same contract. Generate in memory only.
const generated = buildZone(zoneRecipe(graph, graph.zones.find(row => !row.city && row.mode !== 'peaceful').id),
  loadZoneCatalog(path.join(root, 'data/zones')));
assert(generated.containers.length > 0, 'Generation fixture has no discoveries');
for (const container of generated.containers) {
  assert.equal(container.kind, 'explorationCache');
  assert.equal(container.hidden, true);
  assert.equal(container.discoveryRadius, 2.6);
}

// Exercise the real territory authoring script with writes redirected to memory.
// This verifies future regeneration without touching authored geometry on disk.
const territoryOutput = new Map();
const memoryRoot = path.join(root, '__container_contract_memory__');
const territoryContext = vm.createContext({
  __dirname: path.join(root, 'tools'),
  process: { argv: ['node', 'territory-author', `--out=${memoryRoot}`] },
  console: { log() {} },
  require(id) {
    if (id === 'path') return path;
    if (id === 'fs') return {
      readFileSync: fs.readFileSync,
      existsSync: file => !String(file).startsWith(memoryRoot) && fs.existsSync(file),
      writeFileSync: (file, content) => territoryOutput.set(path.basename(file, '.json'), JSON.parse(content))
    };
    throw new Error(`Unexpected generator dependency: ${id}`);
  }
});
vm.runInContext(fs.readFileSync(path.join(root, 'tools/build-kromka-territory-locations.js'), 'utf8'), territoryContext);
let regeneratedContainers = 0;
for (const location of territoryOutput.values()) for (const container of location.containers || []) {
  const current = named.find(row => row.location.id === location.id && row.container.id === container.id)?.container;
  assert(current, `${location.id}/${container.id}: generator restored a removed free container`);
  for (const field of ['kind', 'hidden', 'discoveryRadius', 'rewardGate', 'bossLoot']) {
    assert.equal(container[field], current[field], `${location.id}/${container.id}: generator dropped ${field}`);
  }
  regeneratedContainers++;
}
assert.equal(regeneratedContainers, 32);
for (const id of activities) assert.equal(territoryOutput.get(id).pveActivity.resetMs, 300000);
console.log(`Authored containers OK: ${namedDiscoveries} named + ${sectorDiscoveries} sector hidden discoveries through ${zones} real loaded zones; ${rewards} gated rewards, six five-minute activities, no tutorial/free loot container, stable guard IDs and retained family components. Runtime clearance/ownership is checked separately.`);
