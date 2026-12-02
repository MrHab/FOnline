#!/usr/bin/env node
'use strict';

const assert = require('node:assert/strict');
const { createHash } = require('node:crypto');
const fs = require('node:fs');
const path = require('node:path');
const { sceneDocuments } = require('./kromka-scene-markers');

const project = path.resolve(__dirname, '../unity-client');
const destination = path.join(__dirname, 'data/imported-prefab-collisions.json');
const documentFields = /^  (?:m_CorrespondingSourceObject|m_PrefabInstance|m_SourcePrefab|m_ParentPrefab|m_IsPrefabParent|m_GameObject|m_Name|m_IsActive|m_Father|m_LocalPosition|m_LocalRotation|m_LocalScale|m_Enabled|m_IsTrigger|m_Center|m_Size|m_Radius|m_Height|m_Direction|m_Convex|m_Mesh):/;

function collisionDocuments(file) {
  return sceneDocuments(file).map(({ classId, fileId, stripped, text }) => {
    const fields = text.split(/\r?\n/).filter(line => documentFields.test(line));
    if (classId === 1001) {
      const modification = /^  m_Modification:\s*\r?\n([\s\S]*?)(?=^  \w|$(?![\s\S]))/m.exec(text);
      if (modification) {
        // Nested instance pose, removals and component overrides determine inherited physics.
        fields.push('  m_Modification:', ...modification[1].trimEnd().split(/\r?\n/));
      }
    }
    return [classId, fileId, stripped, fields];
  });
}

const args = process.argv.slice(2);
assert(args.length === 0 || args.length === 1 && args[0] === '--check' || args.length === 2 && args[0] === '--source-list');
const assets = args[0] === '--source-list'
  ? fs.readFileSync(args[1], 'utf8').trim().split(/\r?\n/)
  : Object.values(JSON.parse(fs.readFileSync(destination, 'utf8')).sources).map(source => source.asset);
const entries = assets.map(asset => {
  assert(/^Assets\/Synty\/.+\.(?:prefab|fbx)$/i.test(asset) && !asset.split('/').includes('..'), asset);
  const file = path.join(project, asset);
  const meta = fs.readFileSync(file + '.meta');
  const guid = /^guid: ([a-f0-9]{32})\r?$/m.exec(meta.toString('utf8'))?.[1];
  assert(guid, 'Missing prefab GUID: ' + asset);
  if (path.extname(file).toLowerCase() === '.fbx') {
    assert(/^\s+addColliders: 0\r?$/m.test(meta.toString('utf8')), 'Imported model enables colliders: ' + asset);
    return [guid, { asset, sourceSHA256: createHash('sha256').update(meta).digest('hex'), collisionFreeModel: true }];
  }
  return [guid, { asset, sourceSHA256: createHash('sha256').update(fs.readFileSync(file)).digest('hex'), documents: collisionDocuments(file) }];
}).sort(([left], [right]) => left.localeCompare(right));
assert(new Set(entries.map(([guid]) => guid)).size === entries.length, 'Duplicate prefab GUID');
const data = {
  schema: 'roa.importedPrefabCollisions.v1',
  sources: Object.fromEntries(entries)
};
const contents = JSON.stringify(data, null, 2) + '\n';
if (args[0] === '--check') assert.equal(contents, fs.readFileSync(destination, 'utf8'));
else fs.writeFileSync(destination, contents);
console.log(`Imported prefab collision data: ${entries.length} source prefabs.`);
