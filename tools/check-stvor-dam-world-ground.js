'use strict';
// Verify the two saved overview LODs use the actual excavated local geometry.
const fs = require('node:fs');
const path = require('node:path');
const assert = require('node:assert/strict');
const { readMesh } = require('./lib/unity-authored-mesh');
const root = path.resolve(__dirname, '..');
const text = fs.readFileSync(path.join(root, 'unity-client/Assets/Scenes/Kromka/KromkaGlobalMap.unity'), 'utf8');
const sections = text.split(/^--- !u!/m).slice(1);
const names = new Map(sections.filter(s => s.startsWith('1 &')).map(s => [s.match(/^1 &(\d+)/)[1], s.match(/^  m_Name: (.+)$/m)?.[1]]));
const appearances = sections.filter(s => /^  DesktopGround:/m.test(s));
let vertices = 0, faces = 0;
for (const id of ['z_09_13', 'z_10_13']) {
  const file = path.join(root, 'unity-client/Assets/Art/Kromka/DamGroundExposure', id + '-soil.asset');
  const guid = fs.readFileSync(file + '.meta', 'utf8').match(/^guid: (\w+)/m)[1];
  const local = readMesh(`fileID: 4300000, guid: ${guid}`);
  const matches = appearances.filter(s => names.get(s.match(/m_GameObject: \{fileID: (\d+)\}/)[1]) === id + '_LocalAppearance');
  assert.equal(matches.length, 1, id + ': unique saved overview owner');
  for (const field of ['DesktopGround', 'MobileGround']) {
    const reference = matches[0].match(new RegExp('^  ' + field + ': \\{([^}]+)\\}', 'm'))?.[1];
    assert(reference, id + ': missing ' + field);
    const overview = readMesh(reference);
    assert(overview.vertices.length === local.vertices.length
      && overview.vertices.every((v, i) => v.every((n, axis) => n === local.vertices[i][axis])), id + '/' + field + ': ground vertices differ');
    assert(overview.indices.length === local.indices.length
      && overview.indices.every((n, i) => n === local.indices[i]), id + '/' + field + ': ground faces differ');
    vertices += overview.vertices.length; faces += overview.indices.length / 3;
  }
}
console.log(JSON.stringify({ status: 'PASS', sectors: 2, lods: 4, vertices, faces, savedLocalGeometryIdentical: true }));
