'use strict';

const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const { sceneAliases, synchronize } = require('./sync-unity-site-scenes');
const removedIds = ['coreBaseUprava', 'coreBaseArtels', 'coreBaseContour', 'coreBaseLeague', 'coreMarket'];
const root = path.resolve(__dirname, '..');
const read = name => JSON.parse(fs.readFileSync(path.join(root, name), 'utf8'));
const catalog = read('data/kromka/locations.json');
const graph = read('data/kromka/zone-graph.json');
const definitions = new Map(fs.readdirSync(path.join(root, 'data/locations'))
  .filter(name => name.endsWith('.json')).map(name => {
    const row = read('data/locations/' + name); return [row.id, row];
  }));
const aliases = sceneAliases(graph, definitions);
const sceneRoot = 'Assets/Scenes/Kromka/Locations/';
const scenePath = id => sceneRoot + (aliases.get(id) || (id === 'wasteland' ? 'KromkaGloomDetour' : id)) + '.unity';
const activeIds = [...catalog.locations.map(row => row.id), ...graph.zones.map(row => row.id), 'clanSiege'];
const expected = new Set(activeIds.map(scenePath));
const actual = fs.readdirSync(path.join(root, 'unity-client', sceneRoot))
  .filter(name => name.endsWith('.unity')).map(name => sceneRoot + name);
assert.deepEqual(new Set(actual), expected, 'Saved scenes must be exactly the active location/sector/private-arena set');
const build = fs.readFileSync(path.join(root, 'unity-client/ProjectSettings/EditorBuildSettings.asset'), 'utf8');
const buildPaths = [...build.matchAll(/enabled: 1\r?\n\s+path: (.+)/g)].map(match => match[1].trim());
const expectedBuild = new Set([...expected, 'Assets/Scenes/Wasteland.unity',
  'Assets/Scenes/Kromka/KromkaGlobalMap.unity', 'Assets/Scenes/Kromka/KromkaGlobalMapDetails.unity',
  'Assets/Scenes/Frontend/RoaFrontendLogin.unity', 'Assets/Scenes/Frontend/RoaFrontendSelection.unity']);
assert.deepEqual(new Set(buildPaths), expectedBuild, 'Build Settings lost active scenes or retained obsolete scenes');
assert.equal(new Set(buildPaths.map(file => path.basename(file).toLowerCase())).size, buildPaths.length);
for (const file of buildPaths) assert(fs.existsSync(path.join(root, 'unity-client', file)), 'Missing build asset: ' + file);
assert.equal(catalog.migrationLocations, undefined, 'Deleted locations must not retain migration metadata');
for (const id of removedIds) {
  assert(!definitions.has(id), 'Deleted definition remains: ' + id);
  assert(!catalog.locations.some(row => row.id === id));
  assert(!read('data/global-map.json').nodes.some(row => row.id === id));
  assert(!fs.existsSync(path.join(root, 'unity-client', sceneRoot + id + '.unity')));
}
for (const id of ['coreLabSprout', 'coreLabCircuit', 'coreLabAlloy', 'coreLabSpectrum',
  'coreLabCenterService', 'coreLabCenterResearch', 'coreLabCenterReactor', 'tutorialCaravanYard',
  'personalBase', 'randomAshGrove', 'randomDryBasin', 'randomRuinedRoad', 'randomEncounter', 'clanSiege']) {
  assert(expected.has(scenePath(id)), 'Required private/story/encounter scene lost: ' + id);
}
for (const [id] of aliases) assert(!fs.existsSync(path.join(root, 'unity-client', sceneRoot + id + '.unity')),
  'Obsolete alias source scene remains: ' + id);
assert(!fs.existsSync(path.join(root, 'unity-client/Assets/Scenes/Locations/OldKlimCaravan.unity')));
assert(!fs.existsSync(path.join(root, 'unity-client/Assets/Scenes/Locations/OldKlimCaravan')));
synchronize(root, { check: true });
console.log(`Location scene catalog PASS: ${expected.size} active scenes, no retired location definitions or migration aliases, ${buildPaths.length} build scenes; active labs and private instances retained`);
