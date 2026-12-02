#!/usr/bin/env node
'use strict';

const assert = require('assert');
const crypto = require('node:crypto');
const fs = require('fs');
const path = require('path');

const root = path.resolve(__dirname, '..');
const read = relative => fs.readFileSync(path.join(root, relative), 'utf8');
const models = read('unity-client/Assets/Scripts/Game/RoaEnemyModels.cs');
const enemies = read('unity-client/Assets/Scripts/Game/RoaEnemies.cs');
const presentation = read('unity-client/Assets/Scripts/Game/RoaKromkaMutantPresentation.cs');

const ids = ['Burned', 'Fold', 'Gari', 'Rykhlyak', 'Dustling', 'Listener', 'Mourner', 'Lantern'];
for (const id of ids) {
  const review = id === 'Lantern' ? 'lantern-cow' : `creatures-v1/${id.toLowerCase()}`;
  const model = JSON.parse(read(`art/models/${review}/technical-report.json`));
  assert(models.includes(`{ "kromka${id}", Wasteland + "${model.file}" }`), `${id}: Unity must use the reviewed runtime model`);
  const bytes = fs.readFileSync(path.join(root, 'public/assets/models/wasteland', model.file));
  assert.equal(crypto.createHash('sha256').update(bytes).digest('hex'), model.sha256,
    `${id}: runtime model no longer matches its technical review`);
  assert(enemies.includes(`case "kromka${id}"`), `Unity collision body lacks kromka${id}`);
  assert(presentation.includes(`Build${id}()`), `Unity silhouette lacks ${id}`);
}
assert(enemies.includes('mutantPresentation.Configure(row["creatureTypeId"]'),
  'Unity creatures must receive their species identity from server state');
assert(presentation.includes('PrimitiveType') && presentation.includes('LightType.Point')
  && presentation.includes('Renderer') && presentation.includes('Destroy(collider)'),
  'Lore silhouette layer must be visible without changing authoritative collision');
assert(/guid:\s*[0-9a-f]{32}/i.test(read('unity-client/Assets/Scripts/Game/RoaKromkaMutantPresentation.cs.meta')),
  'Kromka mutant presentation has no Unity GUID');

console.log('Unity Kromka mutants OK: eight reviewed runtime models, procedural fallbacks and server species identity');
