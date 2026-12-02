#!/usr/bin/env node
'use strict';
const fs = require('node:fs');
const assert = require('node:assert/strict');
const path = require('node:path');
const crypto = require('node:crypto');
const plan = require('../data/kromka/world-perimeter-wall.json');
const root = path.resolve(__dirname, '..');
const work = 'D:/FOnline-work-runtime/world-perimeter-wall';
const records = text => new Map(text.split(/(?=--- !u!)/).map(s => {
  const m = s.match(/^--- !u!(\d+) &(-?\d+)/); return m ? [m[2], { type: m[1], text: s }] : null;
}).filter(Boolean));
const childBlock = text => text.match(/^  m_Children:(?: \[\])?\n(?:  - \{fileID: -?\d+\}\n)*/m)?.[0];
const sha = file => new Promise((resolve, reject) => {
  const hash = crypto.createHash('sha256'); const stream = fs.createReadStream(file);
  stream.on('data', bytes => hash.update(bytes)); stream.on('error', reject); stream.on('end', () => resolve(hash.digest('hex')));
});
(async () => {
  const changedScenes = new Set(); let originalRecords = 0, changedParents = 0;
  for (const owner of plan.owners) {
    const rel = 'unity-client/Assets/Scenes/Kromka/Locations/' + owner.locationId + '.unity'; changedScenes.add(rel);
    const before = records(fs.readFileSync(path.join(work, 'before', owner.locationId + '.unity'), 'utf8'));
    const text = fs.readFileSync(path.join(root, rel), 'utf8'); const after = records(text);
    assert.equal([...after.values()].filter(v => v.type === '1' && /^  m_Name: WorldPerimeterWall_AUTHORED$/m.test(v.text)).length, 1, 'Duplicate perimeter root');
    for (const [id, original] of before) {
      const current = after.get(id); assert(current, 'An original scene object was removed: ' + rel + '/' + id); originalRecords++;
      if (current.text === original.text) continue;
      assert.equal(original.type, '4', 'An unrelated authored component changed: ' + rel + '/' + id);
      const a = childBlock(original.text), b = childBlock(current.text); assert(a && b);
      assert.equal(original.text.replace(a, ''), current.text.replace(b, ''), 'Original transform changed');
      const children = s => [...s.matchAll(/fileID: (-?\d+)/g)].map(m => m[1]);
      const oldChildren = children(a), newChildren = children(b);
      assert.deepEqual(newChildren.slice(0, oldChildren.length), oldChildren, 'Original hierarchy changed');
      assert.equal(newChildren.length, oldChildren.length + 1, 'Unexpected additions to original hierarchy'); changedParents++;
    }
  }
  const baseline = JSON.parse(fs.readFileSync('D:/FOnline-work-runtime/vredefort-backdrop/protected-before.json', 'utf8'));
  let protectedFiles = 0;
  for (const [rel, expected] of Object.entries(baseline)) {
    if (changedScenes.has(rel)) continue;
    assert.equal(await sha(path.join(root, rel)), expected, 'Protected terrain/source or unrelated scene changed: ' + rel); protectedFiles++;
  }
  const report = { status: 'PASS', intentionallyExtendedScenes: changedScenes.size, originalRecordsUnchanged: originalRecords,
    extendedRootTransforms: changedParents, protectedFilesUnchanged: protectedFiles };
  fs.writeFileSync(path.join(work, 'preservation.json'), JSON.stringify(report, null, 2)); console.log(JSON.stringify(report));
})().catch(e => { console.error(e); process.exitCode = 1; });
