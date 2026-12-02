'use strict';
const fs = require('node:fs');
const path = require('node:path');
const assert = require('node:assert/strict');
const root = path.resolve(__dirname, '..');
// Store packs installed per machine and ignored by Git: a clean checkout, CI included, has none of their models.
// Recovered environment prefabs stay tracked. Direct PolygonApocalypse scene
// instances are accepted only when their GUID and expected pack path are listed
// in the authored manifest below.
const LOCAL_PACKS = ['unity-client/Assets/MEP', 'unity-client/Assets/TerrainSampleAssets',
  'unity-client/Assets/ThirdParty/AtomicRealmPostApocalyptic'];
const LOCAL_PREFAB_REFS = require('./data/local-pack-prefab-references.json').prefabs;
const localPrefabRefs = new Map();
for (const row of LOCAL_PREFAB_REFS) {
  assert(/^[0-9a-f]{32}$/.test(row.guid), `Invalid local prefab GUID: ${row.guid}`);
  assert(row.path.startsWith('unity-client/Assets/Synty/'), `Unexpected local prefab path: ${row.path}`);
  assert(!localPrefabRefs.has(row.guid), `Duplicate local prefab GUID: ${row.guid}`);
  localPrefabRefs.set(row.guid, row.path);
}
const localPack = file => LOCAL_PACKS.find(pack => `${path.relative(root, file).replaceAll('\\', '/')}/`.startsWith(`${pack}/`));
function files(dir, skip = () => false, visited = new Set()) {
  const real = fs.realpathSync(dir);
  if (visited.has(real)) return [];
  visited.add(real);
  return fs.readdirSync(dir, { withFileTypes: true }).flatMap(e => {
    const file = path.join(dir, e.name);
    const directory = e.isDirectory() || (e.isSymbolicLink() && fs.statSync(file).isDirectory());
    return directory ? (skip(file) ? [] : files(file, skip, visited)) : [file];
  });
}
function inventory() {
  const metas = new Map();
  for (const dir of ['unity-client/Assets', 'public/assets/models']) {
    for (const file of files(path.join(root, dir), localPack).filter(f => f.endsWith('.meta'))) {
      const guid = fs.readFileSync(file, 'utf8').match(/^guid:\s*(\w+)/m)?.[1];
      if (guid && fs.existsSync(file.slice(0, -5))) metas.set(guid, path.relative(root, file.slice(0,-5)).replaceAll('\\','/'));
    }
  }
  const sceneRoots = ['Kromka/Locations', 'Frontend'];
  const scenes = sceneRoots.flatMap(dir => files(path.join(root, 'unity-client/Assets/Scenes', dir)))
    .filter(file => file.endsWith('.unity'));
  const missing = new Map(); const usedLocalRefs = new Set(); let instances = 0;
  for (const scene of scenes) {
    const text = fs.readFileSync(scene,'utf8');
    const blocks = text.split(/(?=^--- !u!)/m);
    for (const block of blocks) {
      const source = block.match(/m_SourcePrefab: \{fileID: \d+, guid: (\w+)/);
      if (!source) continue;
      instances++;
      if (localPrefabRefs.has(source[1])) { usedLocalRefs.add(source[1]); continue; }
      const installedPath = metas.get(source[1]);
      if (installedPath && !installedPath.startsWith('unity-client/Assets/Synty/')) continue;
      const guid = source[1], instanceId = block.match(/^--- !u!1001 &(\d+)/)?.[1];
      const refs = blocks.filter(b => b.includes(`m_PrefabInstance: {fileID: ${instanceId}}`));
      const gameObjects = refs.filter(b => /^--- !u!1 /m.test(b)).map(b => b.match(/^--- !u!1 &(\d+)/)[1]);
      const components = blocks.filter(b => gameObjects.some(id => b.includes(`m_GameObject: {fileID: ${id}}`)));
      const name = block.match(/propertyPath: m_Name\r?\n\s+value: (.*)/)?.[1] || '';
      const fields = components.join('\n').split(/\r?\n/).filter(l => /^  _(stableObjectId|serverArchetypeId|role|objectId):/.test(l));
      if (!missing.has(guid)) missing.set(guid, {guid, instances:[], sourceIds:[]});
      const row=missing.get(guid);
      row.instances.push({scene:path.basename(scene),name,fields});
      for (const ref of refs) {
        const type=ref.match(/^--- !u!(\d+)/)?.[1], id=ref.match(/m_CorrespondingSourceObject: \{fileID: (\d+)/)?.[1];
        if(id&&!row.sourceIds.some(r=>r.type===type&&r.id===id))row.sourceIds.push({type,id});
      }
    }
  }
  return { scenes:scenes.length, instances, missing:[...missing.values()], metas, usedLocalRefs };
}
function validateLocalPrefabRefs(result) {
  assert.equal(result.usedLocalRefs.size, localPrefabRefs.size,
    'The local prefab manifest contains an unused or missing scene reference');
  const packRoot = path.join(root, 'unity-client/Assets/Synty');
  if (!fs.existsSync(packRoot)) return;
  for (const row of LOCAL_PREFAB_REFS) {
    const asset = path.join(root, row.path);
    assert(fs.existsSync(asset), `Missing installed local prefab: ${row.path}`);
    const installedGuid = fs.readFileSync(`${asset}.meta`, 'utf8').match(/^guid:\s*(\w+)/m)?.[1];
    assert.equal(installedGuid, row.guid, `Installed prefab GUID changed: ${row.path}`);
  }
}
function validateRecovery(result) {
  const manifest = require('./data/local-prefab-recovery.json');
  const guids = new Set();
  const overrideTargets = new Map();
  const syntyPack = 'unity-client/Assets/Synty';
  const hasRenderer = yaml => /^(?:MeshRenderer|SkinnedMeshRenderer):/m.test(yaml);
  let uninstalled = 0;
  for (const row of manifest.prefabs) {
    assert(!guids.has(row.guid), `Duplicate recovery GUID: ${row.guid}`);
    guids.add(row.guid);
    const expected = `unity-client/Assets/Prefabs/Kromka/RecoveredEnvironment/${row.key}.prefab`;
    assert.equal(result.metas.get(row.guid), expected, `Missing or misplaced recovered prefab ${row.key}`);
    const yaml = fs.readFileSync(path.join(root, expected), 'utf8').replaceAll('\r\n', '\n');
    assert(yaml.includes(`--- !u!1 &${row.rootGameObjectId}\n`), `${row.key}: root GameObject ID changed`);
    assert(yaml.includes(`--- !u!4 &${row.rootTransformId}\n`), `${row.key}: root Transform ID changed`);
    const rootBlock = yaml.match(new RegExp(`--- !u!1 &${row.rootGameObjectId}\\n([\\s\\S]*?)(?=--- !u!|$)`))?.[1] || '';
    assert(rootBlock.includes('m_PrefabInstance: {fileID: 0}')
      && rootBlock.includes('m_CorrespondingSourceObject: {fileID: 0}'),
    `${row.key}: recovered root must remain native; nested PolygonApocalypse prefabs are allowed`);
    const nested = new Set([...yaml.matchAll(/m_SourcePrefab: \{fileID: \d+, guid: ([0-9a-f]{32})/g)].map(match => match[1]));
    const expectsNestedRenderer = row.parts.some(part => part.guid && nested.has(part.guid));
    assert(hasRenderer(yaml) || expectsNestedRenderer, `${row.key}: restored prefab has no visual geometry`);
    const anchors = new Set([...yaml.matchAll(/^--- !u!\d+ &(-?\d+)/gm)].map(m => m[1]));
    overrideTargets.set(row.guid, anchors);
    for (const match of yaml.matchAll(/\{fileID: (-?\d+)\}/g))
      assert(match[1] === '0' || anchors.has(match[1]), `${row.key}: dangling internal fileID ${match[1]}`);
    for (const part of row.parts) {
      const source = path.join(root, 'unity-client', part.asset);
      const pack = part.asset.startsWith('Assets/Synty/') ? syntyPack : localPack(source);
      // Recovered prefabs may be built from store-pack meshes; without the pack (CI) only the committed prefab is checked.
      if (pack && !fs.existsSync(path.join(root, pack))) { uninstalled++; continue; }
      assert(fs.existsSync(source), `${row.key}: missing source ${part.asset}`);
      if (part.guid) {
        assert(nested.has(part.guid), `${row.key}: missing declared nested prefab`);
        assert.equal(fs.readFileSync(`${source}.meta`, 'utf8').match(/^guid:\s*(\w+)/m)?.[1], part.guid);
        assert(hasRenderer(fs.readFileSync(source, 'utf8')), `${row.key}: nested prefab has no visual geometry`);
      }
    }
  }
  // Preserve the original root IDs and any actual nested objects referenced by scene overrides.
  for (const scene of files(path.join(root, 'unity-client/Assets/Scenes/Kromka/Locations')).filter(f => f.endsWith('.unity'))) {
    const yaml = fs.readFileSync(scene, 'utf8');
    for (const match of yaml.matchAll(/(?:target|m_CorrespondingSourceObject): \{fileID: (-?\d+), guid: (\w+)/g)) {
      const targets = overrideTargets.get(match[2]);
      if (targets) assert(targets.has(match[1]), `${path.basename(scene)}: missing recovered prefab override target ${match[1]}`);
    }
  }
  console.log(`Recovery integrity: ${guids.size} native prefabs, root IDs and scene override targets intact`
    + (uninstalled ? `; ${uninstalled} sources in store packs not installed here were not checked` : ''));
}
if(require.main===module){
  const result=inventory();
  if(process.argv.includes('--report')){
    const output=path.join(root,'Build/LocalPrefabRepair');fs.mkdirSync(output,{recursive:true});
    fs.writeFileSync(path.join(output,'missing-before.json'),JSON.stringify({...result,metas:undefined},null,2)+'\n');
  }
  console.log(`Local prefab references: ${result.scenes} scenes, ${result.instances} instances, ${result.missing.length} unresolved GUIDs`);
  for(const m of result.missing)console.log(m.guid,m.instances.length,m.instances[0].name,JSON.stringify(m.sourceIds),m.instances[0].fields.join(' '));
  if(result.missing.length)process.exitCode=1;
  else { validateLocalPrefabRefs(result); validateRecovery(result); }
}
module.exports={inventory,validateLocalPrefabRefs,validateRecovery};
