#!/usr/bin/env node
'use strict';

// Закреплённые зоны: файл data/zones/authored/<id>.json заменяет генератор,
// его ревизия идёт от содержимого (правка файла видна клиентам), а файл,
// разошедшийся с графом (ворота не туда, нет точки входа или портала места),
// сервер не принимает. Все закреплённые зоны игры сверяются с графом.

const assert = require('node:assert/strict');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const { createZoneRuntime, frozenZoneProblems } = require('../src/server/zone-runtime');
const { zoneRecipe } = require('../src/server/zone-graph');
const { loadZoneCatalog } = require('../src/server/zone-chunks');
const { buildZone } = require('../src/server/zone-builder');

const root = path.resolve(__dirname, '..');
const graph = JSON.parse(fs.readFileSync(path.join(root, 'data', 'kromka', 'zone-graph.json'), 'utf8'));
const catalog = loadZoneCatalog(path.join(root, 'data', 'zones'));
// Use a real dungeon portal: nearby sectors can have no places, while integrated
// sites intentionally have no separate arrival entry to remove in this fixture.
const home = graph.zones.find(zone => !zone.city && zone.edges?.north?.to
  && zoneRecipe(graph, zone.id).places.some(place => !place.site && !place.hidden));
assert(home, 'The freeze fixture needs an actual portal place and a northern neighbour');
const portalPlace = zoneRecipe(graph, home.id).places.find(place => !place.site && !place.hidden);

// Временный каталог зон с тем же набором и кусками и одной закреплённой зоной.
const scratch = fs.mkdtempSync(path.join(os.tmpdir(), 'kromka-zone-freeze-'));
try {
  fs.copyFileSync(path.join(root, 'data', 'zones', 'kit.json'), path.join(scratch, 'kit.json'));
  // This catalog is flat. Copying each chunk avoids a native Windows crash in
  // fs.cpSync on the project's Node 22 runtime.
  const sourceChunks = path.join(root, 'data', 'zones', 'chunks');
  const scratchChunks = path.join(scratch, 'chunks');
  fs.mkdirSync(scratchChunks);
  for (const name of fs.readdirSync(sourceChunks)) {
    fs.copyFileSync(path.join(sourceChunks, name), path.join(scratchChunks, name));
  }
  fs.mkdirSync(path.join(scratch, 'authored'));
  const generated = buildZone(zoneRecipe(graph, home.id), catalog);
  assert.deepEqual(frozenZoneProblems(graph, generated), [], 'a zone of the constructor fits the graph');
  const edited = JSON.parse(JSON.stringify(generated));
  edited.name = 'Ключевая пустошь (правка)';
  edited.objects = edited.objects.slice(0, 10);
  fs.writeFileSync(path.join(scratch, 'authored', `${home.id}.json`), JSON.stringify(edited));

  const runtime = createZoneRuntime({ graph, zonesDir: scratch, normalize: row => row });
  const locations = {};
  runtime.registerStubs(locations);
  const loaded = runtime.ensure(locations, home.id);
  assert.equal(loaded.name, 'Ключевая пустошь (правка)', 'the frozen file replaces the constructor');
  assert.equal(loaded.objects.length, 10);
  assert(loaded.frozen === true && /^f-[0-9a-f]{8}$/.test(loaded.revision), 'a frozen zone gets a content revision: ' + loaded.revision);
  assert.notEqual(loaded.revision, generated.revision, 'an edit changes the revision');
  const other = runtime.ensure(locations, home.edges.north.to);
  assert(!other.frozen, 'other zones still come from the constructor');

  const broken = JSON.parse(JSON.stringify(generated));
  broken.transitions = broken.transitions.filter(row => row.direction !== 'north');
  const problems = frozenZoneProblems(graph, broken);
  assert(problems.some(text => /north gate/.test(text)), 'a missing gate is caught: ' + problems.join('; '));
  const place = portalPlace.locationId;
  delete broken[`entryFromPlace_${place}`.slice(0, 32)];
  assert(frozenZoneProblems(graph, broken).some(text => new RegExp('exit point from ' + place).test(text)), 'a missing place exit is caught');
  fs.writeFileSync(path.join(scratch, 'authored', `${home.id}.json`), JSON.stringify(broken));
  const strict = createZoneRuntime({ graph, zonesDir: scratch, normalize: row => row });
  const fresh = {};
  strict.registerStubs(fresh);
  assert.throws(() => strict.ensure(fresh, home.id), /no longer fits the graph/, 'the server refuses a frozen zone that left the graph');
} finally {
  fs.rmSync(scratch, { recursive: true, force: true });
}

// Закреплённые зоны самой игры.
const authoredDir = path.join(root, 'data', 'zones', 'authored');
const frozen = fs.existsSync(authoredDir) ? fs.readdirSync(authoredDir).filter(name => name.endsWith('.json')) : [];
for (const name of frozen) {
  const definition = JSON.parse(fs.readFileSync(path.join(authoredDir, name), 'utf8'));
  assert.equal(`${definition.id}.json`, name, `${name} is named after its zone`);
  assert.deepEqual(frozenZoneProblems(graph, definition), [], `${name} fits the graph`);
  // Сектор правят в Unity, а не в файле: без сцены его нечем открыть, и клиент
  // снова собирал бы его из определения вместо авторской геометрии.
  const scene = String(definition.unityScene || '');
  assert.equal(scene, `Assets/Scenes/Kromka/Locations/${definition.id}.unity`,
    `${name} must point at its own Unity scene`);
  assert(fs.existsSync(path.join(root, 'unity-client', scene)), `${name}: ${scene} is missing`);
}

// Мир Кромки правится руками: каждый сектор графа закреплён в своей сцене, и
// конструктор зон остаётся только первой раскладкой для нового сектора.
const sectors = graph.zones.filter(zone => !zone.city).map(zone => zone.id);
assert.deepEqual(sectors.filter(id => !frozen.includes(`${id}.json`)), [],
  'sectors still assembled by the constructor; lay them into scenes: node tools/bake-zone-scene.js --all');

console.log(`Zone freeze OK: a frozen file replaces the constructor with a content revision, a file that left the graph is refused, ${frozen.length} frozen sectors of the game fit the graph and carry their own Unity scene.`);
