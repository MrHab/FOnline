const crypto = require('crypto');
const fs = require('fs');
const os = require('os');
const path = require('path');
const assert = require('node:assert/strict');
const { zoneLocationId } = require('../src/server/zone-graph');

const root = path.resolve(__dirname, '..');
const publicDir = path.join(root, 'public');
const authoredDataDir = path.join(root, 'data');
const serverSourceDir = path.join(root, 'src', 'server');
const unityScriptsDir = path.join(root, 'unity-client', 'Assets', 'Scripts');
// public/unity — генерируемая сборка WebGL (меню «Кромка → Build WebGL»), в git не
// входит и локально может отставать от исходников. Её страница проверяется по
// исходному шаблону в unity-client/Assets/WebGLTemplates.
const generatedUnityBuildDir = path.join(publicDir, 'unity');
// RoaWebGlStagingBuild publishes this whole directory with the WebGL player.
const generatedWorldMapDir = path.join(publicDir, 'assets', 'world-map');
const generatedWorldMapManifest = path.join(generatedWorldMapDir, 'manifest.json');
const worldMapNeedsBuild = !fs.existsSync(generatedWorldMapDir);
const unityWebGlTemplatesDir = path.join(root, 'unity-client', 'Assets', 'WebGLTemplates');
const checkedExtensions = new Set(['.html', '.css', '.js']);
const manifestListKeys = new Set(['files', 'bundled_files']);
const manifestAssetKeys = new Set([
  'base',
  'normal',
  'roughness',
  'ao',
  'height',
  'metallic',
  'emissive',
  'opacity',
  'alpha',
  'map',
  'file',
  'url'
]);
const runtimeAssetExtensions = new Set([
  '.avif',
  '.fbx',
  '.gif',
  '.glb',
  '.gltf',
  '.ico',
  '.jpeg',
  '.jpg',
  '.mp3',
  '.ogg',
  '.png',
  '.svg',
  '.webp',
  '.woff',
  '.woff2'
]);
const knownDynamicRoutes = new Set([
  '/socket.io/socket.io.js'
]);

function walkFiles(dir, out = [], extensionFilter = checkedExtensions) {
  for (const entry of fs.readdirSync(dir, { withFileTypes: true })) {
    const full = path.join(dir, entry.name);
    if (entry.isDirectory()) walkFiles(full, out, extensionFilter);
    else if (entry.isFile() && (!extensionFilter || extensionFilter.has(path.extname(entry.name)))) out.push(full);
  }
  return out;
}

function cleanUrl(raw) {
  let url = String(raw || '').trim();
  if (!url) return '';
  if ((url.startsWith('"') && url.endsWith('"')) || (url.startsWith("'") && url.endsWith("'"))) {
    url = url.slice(1, -1).trim();
  }
  url = url.split('#')[0].split('?')[0].trim();
  return url;
}

function shouldCheck(url) {
  if (!url || knownDynamicRoutes.has(url)) return false;
  if (/^(?:data:|https?:|blob:|mailto:|javascript:)/i.test(url)) return false;
  if (url.includes('${') || url.includes('`')) return false;
  return url.startsWith('/')
    || url.startsWith('./')
    || url.startsWith('../')
    || /^(?:assets|css|js)\//.test(url);
}

function publicPathFor(url, sourceFile) {
  // Generator provenance uses repository paths; runtime entries use URLs.
  if (/^public\/(?:assets|css|js)\//.test(url)) {
    return path.resolve(root, url);
  }
  if (url.startsWith('/')) return path.join(publicDir, url.slice(1).replace(/[\\/]+/g, path.sep));
  if (/^(?:assets|css|js)\//.test(url)) {
    return path.join(publicDir, url.replace(/[\\/]+/g, path.sep));
  }
  return path.resolve(path.dirname(sourceFile), url);
}

function collectRefs(file, source) {
  const refs = [];
  const ext = path.extname(file);
  const addMatches = regex => {
    for (const match of source.matchAll(regex)) refs.push(cleanUrl(match[1]));
  };

  if (ext === '.css') {
    addMatches(/url\(\s*(['"]?[^'")]+['"]?)\s*\)/g);
    addMatches(/@import\s+(?:url\()?['"]([^'"]+)['"]\)?/g);
  }

  if (ext === '.html') {
    addMatches(/\b(?:src|href)=["']([^"']+)["']/g);
    // Встроенные <script> dev-редакторов ссылаются на текстуры строковыми литералами.
    for (const script of source.matchAll(/<script\b[^>]*>([\s\S]*?)<\/script>/gi)) {
      for (const match of script[1].matchAll(/['"`](\/?(?:assets|css|js)\/[^'"`]+)['"`]/g)) {
        refs.push(cleanUrl(match[1]));
      }
    }
  }

  if (ext === '.js') {
    addMatches(/['"`](\/?(?:assets|css|js)\/[^'"`]+)['"`]/g);
    addMatches(/['"`](\/(?:vendor\/three\.min\.js|vendor\/GLTFLoader\.js|socket\.io\/socket\.io\.js))['"`]/g);
  }

  return refs.filter(shouldCheck);
}

// Unity C#: полные пути "/assets/…" — литералом или склейкой с константой файла
// (`private const string Wasteland = "/assets/models/wasteland/";` +
// `Wasteland + "npc_ghoul.glb"`). Префиксы без расширения
// ("/assets/models/weapons/weapon_" + id + ".glb") собираются во время игры и
// здесь не проверяются; их файлы должны быть учтены другими источниками.
function collectUnityRefs(source) {
  const constants = new Map();
  for (const match of source.matchAll(/\bconst\s+string\s+([A-Za-z_]\w*)\s*=\s*"([^"\\]*)"\s*;/g)) {
    constants.set(match[1], match[2]);
  }
  const refs = [...source.matchAll(/"(\/assets\/[^"\\]*)"/g)].map(match => match[1]);
  for (const match of source.matchAll(/\b([A-Za-z_]\w*)\s*\+\s*"([^"\\]*)"/g)) {
    if (constants.has(match[1])) refs.push(constants.get(match[1]) + match[2]);
  }
  return refs
    .map(cleanUrl)
    .filter(url => url.startsWith('/assets/') && /\.[A-Za-z0-9]+$/.test(url));
}

function shouldCheckManifestRef(url) {
  if (!url || knownDynamicRoutes.has(url)) return false;
  if (/^(?:data:|https?:|blob:)/i.test(url)) return false;
  return /\.(?:png|webp|jpe?g|gif|fbx|glb|gltf|json|txt)$/i.test(url);
}

// Снимки зон (RoaZoneMapBaker): клиент строит адрес из id зоны — <id>.jpg рядом
// с манифестом, — а значение ключа только добавляет к адресу как ?v=хэш.
const zoneMapsSchema = 'kromka.zoneMaps.v1';
const worldIdentitiesSchema = 'roa.worldRebuildIdentities.v1';
const donorCatalogSchemas = new Set([
  'realm.free-equipment-catalog.v2', 'realm.layered-suits.v2', 'realm.vehicle-model-manifest.v1'
]);
const buildMetadataFields = new Map([
  ['roa.municipalCatchmentSourceControls.v1', ['sourceInputs', 'routeSourceAuthoring', 'priorSourceAuthoring']],
  ['roa.sectorEngineering.v1', ['municipalCatchmentSource']],
  ['roa.solvedConnectedRailSource.v1', ['provenance']],
  ['roa.stvorDamBody.v1', ['inputs']],
  ['roa.urbanSupports.v1', ['bindings']],
  ['roa.terrainPreservedSavedTransportRoads.v1', ['physicalSourceReplay']]
]);

// Identity baselines refer to authored repository definitions, not HTTP assets.
// Validate those references separately; nested runtime assets keep normal checks.
function authoredIdentityProblems(manifest, repoRoot = root) {
  const problems = [];
  if (manifest?.schema !== worldIdentitiesSchema
    || typeof manifest.sourceRef !== 'string' || !manifest.sourceRef.trim()
    || !Array.isArray(manifest.definitions) || !manifest.definitions.length) {
    return ['invalid world-rebuild identity schema'];
  }
  const seen = new Set();
  const dataRoot = fs.realpathSync(path.join(repoRoot, 'data'));
  for (const row of manifest.definitions) {
    if (!row || typeof row.id !== 'string' || !row.id
      || row.flags?.id !== row.id || !Array.isArray(row.objects)
      || !Array.isArray(row.spawns) || !Array.isArray(row.transitions)
      || typeof row.file !== 'string'
      || !/^data\/(?:locations|zones\/authored)\/[^/\\]+\.json$/.test(row.file)) {
      problems.push('invalid authored definition row/path');
      continue;
    }
    if (seen.has(row.file)) problems.push(`${row.file}: duplicate authored definition`);
    seen.add(row.file);
    const target = path.resolve(repoRoot, row.file);
    if (!fs.existsSync(target) || !fs.statSync(target).isFile()) {
      problems.push(`${row.file}: missing authored definition`);
      continue;
    }
    const actual = fs.realpathSync(target);
    if (!actual.startsWith(dataRoot + path.sep)) {
      problems.push(`${row.file}: escapes authored data/`);
      continue;
    }
    try {
      if (JSON.parse(fs.readFileSync(target, 'utf8')).id !== row.id) {
        problems.push(`${row.file}: authored id differs from identity row`);
      }
    } catch (err) {
      problems.push(`${row.file}: invalid authored JSON: ${err.message}`);
    }
  }
  return problems;
}

function collectManifestRefs(node, key = '', sourceProvenance = '') {
  if (node?.schema === worldIdentitiesSchema) {
    return (node.definitions || []).flatMap(({ file, ...definition }) =>
      collectManifestRefs(definition));
  }
  if (node?.schema === zoneMapsSchema) {
    return Object.keys(node.zones || {}).map(id => `${id}.jpg`);
  }
  const refs = [];
  if (donorCatalogSchemas.has(node?.schema)
    || node?.schema === 'kromka.lair-presentation.v1' || node?.schema === 'realm.location.v1') {
    sourceProvenance = node.schema;
  }
  if (Array.isArray(node)) {
    for (const item of node) {
      if (typeof item === 'string' && manifestListKeys.has(key)) refs.push(cleanUrl(item));
      else refs.push(...collectManifestRefs(item, key, sourceProvenance));
    }
    return refs;
  }
  if (!node || typeof node !== 'object') return refs;
  const buildMetadata = buildMetadataFields.get(node.schema);
  for (const [childKey, value] of Object.entries(node)) {
    // Donor filenames are relative to source-assets, not served URLs. Their
    // existence/hash/license is checked by the corresponding model check.
    if (donorCatalogSchemas.has(sourceProvenance) && (childKey === 'source' || childKey === 'sources')) continue;
    if (sourceProvenance === 'realm.layered-suits.v2' && childKey === 'retainedReference') continue;
    // Build receipts record generator inputs, including local authoring artefacts.
    if (buildMetadata?.includes(childKey)) continue;
    if (sourceProvenance === 'realm.location.v1' && key === 'nativeGround' && childKey === 'file'
      && value === 'golden-native-ground.json' && typeof node.sourceSceneDependencyHash === 'string') continue;
    // Each lair creature has a filename and an explicit served URL for that file.
    if (sourceProvenance === 'kromka.lair-presentation.v1' && key === 'creatures' && childKey === 'file'
      && typeof node.url === 'string' && node.url.startsWith('/assets/') && path.posix.basename(cleanUrl(node.url)) === value) continue;
    if (typeof value === 'string' && manifestAssetKeys.has(childKey)) {
      refs.push(cleanUrl(value));
    } else {
      refs.push(...collectManifestRefs(value, childKey, sourceProvenance));
    }
  }
  return refs.filter(shouldCheckManifestRef);
}

// Хэш — первые 5 байт SHA-1 снимка (RoaZoneMapBaker.Hash). Если снимок
// перезапекли без манифеста, игроки получат старую картинку из кэша; снимок
// зоны, которой нет в мире, клиент не запросит никогда.
function zoneMapProblems(manifest, dir, mapLocationIds) {
  const problems = [];
  for (const [id, hash] of Object.entries(manifest.zones || {})) {
    if (!mapLocationIds.has(id)) {
      problems.push(`${id}: not an authored map location`);
      continue;
    }
    const image = path.join(dir, `${id}.jpg`);
    // Отсутствующий снимок уже отмечен обходом ссылок манифеста.
    if (!fs.existsSync(image)) continue;
    const actual = crypto.createHash('sha1').update(fs.readFileSync(image)).digest('hex').slice(0, 10);
    if (hash !== actual) problems.push(`${id}.jpg: manifest hash ${hash}, file SHA-1 prefix ${actual}`);
  }
  return problems;
}

function manifestFiles() {
  return walkFiles(path.join(publicDir, 'assets'), [], new Set(['.json']))
    .filter(file => {
      const basename = path.basename(file).toLowerCase();
      return path.extname(file) === '.json'
        && (basename.includes('manifest') || basename === 'approved-humanoid-assets.json');
    });
}

// Resolution regressions: never confuse generator inputs with runtime files,
// and retain traversal checks and ordinary manifest source validation.
const fixtureManifest = path.join(publicDir, 'assets/models/fixture/manifest.json');
assert.equal(publicPathFor('public/assets/models/test.glb', fixtureManifest),
  path.join(publicDir, 'assets/models/test.glb'));
assert.equal(publicPathFor('test.glb', fixtureManifest),
  path.join(publicDir, 'assets/models/fixture/test.glb'));
assert(!publicPathFor('public/assets/../../../outside.glb', fixtureManifest)
  .startsWith(publicDir + path.sep));
assert.deepEqual(collectManifestRefs({ schema: 'realm.free-equipment-catalog.v2',
  files: [{ file: '/assets/result.glb', source: { file: 'donor.glb' },
    retainedReference: { file: 'public/assets/original.glb' } }] }),
['/assets/result.glb', 'public/assets/original.glb']);
assert.deepEqual(collectManifestRefs({ source: { file: 'ordinary.glb' } }), ['ordinary.glb']);
assert.deepEqual(collectManifestRefs({ schema: 'roa.urbanSupports.v1', bindings: [{ file: 'data/locations/settlement.json' }],
  preview: { file: '/assets/preview.webp' } }), ['/assets/preview.webp']);
assert.deepEqual(collectManifestRefs({ schema: 'realm.layered-suits.v2', files: [
  { file: '/assets/suit.glb', source: { file: 'Build/donor.gltf' },
    retainedReference: { file: 'docs/review.glb' },
    bodyReference: { file: 'public/assets/body.glb' } }
] }), ['/assets/suit.glb', 'public/assets/body.glb']);
assert.deepEqual(collectManifestRefs({ schema: zoneMapsSchema, pixels: 512,
  zones: { z_01_05: '0000000000', caravanCamp: '0000000000' } }), ['z_01_05.jpg', 'caravanCamp.jpg']);
{
  const dir = fs.mkdtempSync(path.join(os.tmpdir(), 'kromka-authored-refs-'));
  try {
    fs.mkdirSync(path.join(dir, 'data', 'locations'), { recursive: true });
    fs.writeFileSync(path.join(dir, 'data', 'locations', 'fixture.json'), '{"id":"fixture"}');
    const row = { file: 'data/locations/fixture.json', id: 'fixture', flags: { id: 'fixture' },
      objects: [], spawns: [], transitions: [] };
    const manifest = { schema: worldIdentitiesSchema, sourceRef: 'fixture', definitions: [row] };
    assert.deepEqual(authoredIdentityProblems(manifest, dir), []);
    assert(authoredIdentityProblems({ ...manifest, schema: 'unknown' }, dir).length);
    for (const file of ['../outside.json', 'data/locations/../outside.json', 'data/locations/missing.json']) {
      assert(authoredIdentityProblems({ ...manifest, definitions: [{ ...row, file }] }, dir).length);
    }
    assert(authoredIdentityProblems({ ...manifest, definitions: [{ ...row, id: 'other', flags: { id: 'other' } }] }, dir).length);
    assert.deepEqual(collectManifestRefs({ ...manifest, definitions: [{ ...row,
      objects: [{ file: '/assets/runtime.glb' }] }] }), ['/assets/runtime.glb']);
  } finally {
    fs.rmSync(dir, { recursive: true, force: true });
  }
}
{
  const dir = fs.mkdtempSync(path.join(os.tmpdir(), 'kromka-zone-maps-'));
  try {
    fs.writeFileSync(path.join(dir, 'fresh.jpg'), 'fresh');
    fs.writeFileSync(path.join(dir, 'stale.jpg'), 'rebaked');
    const sha = text => crypto.createHash('sha1').update(text).digest('hex').slice(0, 10);
    assert.deepEqual(zoneMapProblems({ zones: {
      fresh: sha('fresh'), stale: sha('before'), absent: sha('absent'), removed: sha('removed')
    } }, dir, new Set(['fresh', 'stale', 'absent'])), [
      `stale.jpg: manifest hash ${sha('before')}, file SHA-1 prefix ${sha('rebaked')}`,
      'removed: not an authored map location'
    ]);
  } finally {
    fs.rmSync(dir, { recursive: true, force: true });
  }
}

const mapLocationIds = new Set(JSON.parse(fs.readFileSync(path.join(authoredDataDir, 'kromka', 'zone-graph.json'), 'utf8'))
  .zones.map(zoneLocationId));
for (const file of fs.readdirSync(path.join(authoredDataDir, 'locations')).filter(name => name.endsWith('.json'))) {
  const location = JSON.parse(fs.readFileSync(path.join(authoredDataDir, 'locations', file), 'utf8'));
  if (location.id) mapLocationIds.add(location.id);
}
const missing = [];
const zoneMapIssues = [];
let zoneMapCount = 0;
const referencedAssets = new Set();
let refCount = 0;
let manifestRefCount = 0;
let authoredRefCount = 0;
let serverRefCount = 0;
let unityRefCount = 0;

function rememberAssetReference(target) {
  const resolved = path.resolve(target);
  const assetsDir = path.join(publicDir, 'assets');
  if (resolved === assetsDir || resolved.startsWith(assetsDir + path.sep)) {
    referencedAssets.add(resolved.toLowerCase());
  }
}

for (const file of walkFiles(publicDir)) {
  if (file.startsWith(generatedUnityBuildDir + path.sep)) continue;
  const source = fs.readFileSync(file, 'utf8');
  for (const ref of collectRefs(file, source)) {
    refCount += 1;
    const target = publicPathFor(ref, file);
    if (!target.startsWith(publicDir + path.sep) && target !== publicDir) {
      missing.push(`${path.relative(root, file)} -> ${ref} escapes public/`);
      continue;
    }
    if (!fs.existsSync(target)) {
      missing.push(`${path.relative(root, file)} -> ${ref}`);
    } else {
      rememberAssetReference(target);
    }
  }
}

for (const file of [
  path.join(root, 'server.js'),
  ...walkFiles(serverSourceDir, [], new Set(['.js']))
]) {
  const source = fs.readFileSync(file, 'utf8');
  for (const ref of collectRefs(file, source)) {
    // /assets/models-lite — виртуальный маршрут (генерируемые копии GLB с фолбэком на оригинал).
    if (/^\/assets\/models-lite(\/|$)/.test(ref)) continue;
    serverRefCount += 1;
    const target = publicPathFor(ref, file);
    if (worldMapNeedsBuild && target === generatedWorldMapManifest) continue;
    if (!target.startsWith(publicDir + path.sep) && target !== publicDir) {
      missing.push(`${path.relative(root, file)} -> ${ref} escapes public/`);
      continue;
    }
    if (!fs.existsSync(target)) {
      missing.push(`${path.relative(root, file)} -> ${ref}`);
    } else {
      rememberAssetReference(target);
    }
  }
}

// Unity-клиент грузит модели по HTTP с того же сервера: его пути тоже ссылки на
// public/, и GLB, нужные только Unity (NPC пустоши), считаются используемыми.
// Шаблон WebGL отдаётся как /unity/index.html; относительные пути и {{{ … }}}
// заполняет сборка Unity, поэтому из него проверяются только абсолютные ссылки.
const unitySources = [
  ...walkFiles(unityScriptsDir, [], new Set(['.cs']))
    .map(file => [file, collectUnityRefs(fs.readFileSync(file, 'utf8'))]),
  ...walkFiles(unityWebGlTemplatesDir, [], new Set(['.html']))
    .map(file => [file, collectRefs(file, fs.readFileSync(file, 'utf8'))
      .filter(url => url.startsWith('/') && !url.includes('{{{'))])
];
for (const [file, refs] of unitySources) {
  for (const ref of refs) {
    // /assets/models-lite — виртуальный маршрут (генерируемые копии GLB с фолбэком на оригинал).
    if (/^\/assets\/models-lite(\/|$)/.test(ref)) continue;
    unityRefCount += 1;
    const target = publicPathFor(ref, file);
    if (worldMapNeedsBuild && target === generatedWorldMapManifest) continue;
    if (!target.startsWith(publicDir + path.sep) && target !== publicDir) {
      missing.push(`${path.relative(root, file)} -> ${ref} escapes public/`);
      continue;
    }
    if (!fs.existsSync(target)) {
      missing.push(`${path.relative(root, file)} -> ${ref}`);
    } else {
      rememberAssetReference(target);
    }
  }
}

for (const file of walkFiles(authoredDataDir, [], new Set(['.json']))) {
  let authoredData;
  try {
    authoredData = JSON.parse(fs.readFileSync(file, 'utf8'));
  } catch (err) {
    missing.push(`${path.relative(root, file)} is not valid JSON: ${err.message}`);
    continue;
  }
  if (path.basename(file) === 'world-rebuild-identities.json'
    || authoredData?.schema === worldIdentitiesSchema) {
    const problems = authoredIdentityProblems(authoredData);
    missing.push(...problems.map(problem => `${path.relative(root, file)} -> ${problem}`));
    if (problems.length) continue;
  }
  for (const ref of collectManifestRefs(authoredData)) {
    authoredRefCount += 1;
    const target = publicPathFor(ref, file);
    if (!target.startsWith(publicDir + path.sep) && target !== publicDir) {
      missing.push(`${path.relative(root, file)} -> ${ref} escapes public/`);
      continue;
    }
    if (!fs.existsSync(target)) {
      missing.push(`${path.relative(root, file)} -> ${ref}`);
    } else {
      rememberAssetReference(target);
    }
  }
}

for (const file of manifestFiles()) {
  let manifest;
  try {
    manifest = JSON.parse(fs.readFileSync(file, 'utf8'));
  } catch (err) {
    missing.push(`${path.relative(root, file)} is not valid JSON: ${err.message}`);
    continue;
  }
  for (const ref of collectManifestRefs(manifest)) {
    manifestRefCount += 1;
    const target = publicPathFor(ref, file);
    if (!target.startsWith(publicDir + path.sep) && target !== publicDir) {
      missing.push(`${path.relative(root, file)} -> ${ref} escapes public/`);
      continue;
    }
    if (!fs.existsSync(target)) {
      missing.push(`${path.relative(root, file)} -> ${ref}`);
    } else {
      rememberAssetReference(target);
    }
  }
  if (manifest?.schema === zoneMapsSchema) {
    zoneMapCount += Object.keys(manifest.zones || {}).length;
    zoneMapIssues.push(...zoneMapProblems(manifest, path.dirname(file), mapLocationIds)
      .map(problem => `${path.relative(root, file)} -> ${problem}`));
  }
  if (file === generatedWorldMapManifest) {
    const relative = path.relative(root, file);
    if (!Array.isArray(manifest?.tiles) || !manifest.tiles.length) {
      missing.push(`${relative} has no generated world map tiles`);
      continue;
    }
    for (const tile of manifest.tiles) {
      const bundle = tile?.bundle;
      if (typeof bundle !== 'string' || !/^map-[0-9]+-[0-9]+-[a-f0-9]{32}\.bundle$/.test(bundle)) {
        missing.push(`${relative} has an invalid world map bundle name: ${bundle}`);
      } else if (!fs.statSync(path.join(generatedWorldMapDir, bundle), { throwIfNoEntry: false })?.isFile()) {
        missing.push(`${relative} -> ${bundle}`);
      }
    }
  }
}

if (missing.length) {
  throw new Error(`Missing static asset reference(s):\n${missing.map(row => `- ${row}`).join('\n')}`);
}

// public/assets/models-lite — генерируемые копии GLB (npm run build:models-lite), в git не входят
// и на них ссылаются по маршруту /assets/models-lite/* с фолбэком на оригинал.
const assetFiles = walkFiles(path.join(publicDir, 'assets'), [], null)
  .filter(file => !path.relative(publicDir, file).split(path.sep).includes('models-lite'));
const emptyAssets = assetFiles
  .filter(file => fs.statSync(file).size === 0)
  .map(file => path.relative(root, file));
const orphanedRuntimeAssets = assetFiles
  .filter(file => runtimeAssetExtensions.has(path.extname(file).toLowerCase()))
  .filter(file => !referencedAssets.has(path.resolve(file).toLowerCase()))
  .map(file => path.relative(root, file));

if (emptyAssets.length || orphanedRuntimeAssets.length || zoneMapIssues.length) {
  const rows = [];
  if (emptyAssets.length) {
    rows.push('Empty asset file(s):', ...emptyAssets.map(file => `- ${file}`));
  }
  if (zoneMapIssues.length) {
    rows.push('Zone map manifest out of date (rebake: Realm of Ashes → Zones → Bake zone maps):',
      ...zoneMapIssues.map(row => `- ${row}`));
  }
  if (orphanedRuntimeAssets.length) {
    rows.push('Unreferenced runtime asset file(s):', ...orphanedRuntimeAssets.map(file => `- ${file}`));
  }
  throw new Error(rows.join('\n'));
}

console.log(
  `Static asset references OK: ${refCount} public URL(s), ${serverRefCount} server URL(s), `
  + `${unityRefCount} Unity URL(s), `
  + `${authoredRefCount} authored-data reference(s), ${manifestRefCount} manifest reference(s), `
  + `${zoneMapCount} zone map hash(es), ${referencedAssets.size} runtime asset file(s) checked`
);
