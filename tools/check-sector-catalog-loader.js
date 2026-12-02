'use strict';
const fs = require('node:fs');
const path = require('node:path');
const assert = require('node:assert/strict');
const { createHash } = require('node:crypto');
const { readSectorCatalog, loadSectorCatalog, verifiedCatalogSHA256,
  readPackedRuntimeSectorCatalog, loadRuntimeTerrain } = require('../src/server/sector-catalog');
const { compactSectorPatchVertices } = require('../src/server/compact-terrain-vertices');

const dir = fs.mkdtempSync(path.join(require('node:os').tmpdir(), 'roa-sector-json-'));
const file = path.join(dir, 'sector.json');
const parsedCases = [
  '{}', ' \n { "gateBindings":[],"profiles":[{},[]],"relief":{"profiles":["пусто",null]}} \t',
  '{"a" :1,"a":3,"__proto__":{"own":true},"10":-0,"7":{"escaped":"}", "data":[true,false,null]}}',
  '{"n":[-0, -1e2, 1e+400,6.250E-2], "s":["\uD83D\uDE80","русский","中","}",",","[",":"]}',
  JSON.stringify({ ['x"\\}']: ['a\\"', 'line\n\r\t', {}, { a: [{ b: [] }] }] }),
  '{"profiles":[null,1,"mixed",[],{},{"other":[{},4],"surfacePatches":[],"__proto__":"safe"}]}',
  '{"profiles":[{"10":9,"3":12,"a":1,"a":2,"a/b~0":[1],"x":[3,{"name":"} ] \\" :"}]}]}',
  '{"profiles":[{"locationId":"s","surfacePatches":[{"vertices":[{"x":-0,"z":2,"h":3}]}]}]}'
];
const invalidCases = [
  '', '{', '[]','null','{}{}','{},','{\u00a0}','{a:1}','{"x":}','{"x":[1,]}','{"x":[,1]}',
  '{"a":1 "b":2}','{"x":null,}','{"a": [ [1,] ] }', '{"x":01}','{"x":truex}','{"x":"bad\nraw"}',
  '{"x":"unterminated}', '{"x":[{"z":3]}]}', '{"x":{} "no":2}', '{"a""x":1}', '{"a":{}]','{"a": [1]','{"a":true}x',
  '{"profiles":[{"x":[1,]}]}', '{"profiles":[{"x":1,}]}', '{"profiles":[{"x"::1}]}',
  '{"profiles":[{"x":[00]}]}', '{"profiles":[{"x":[{} {}]}]}'
];
let comparisons = 0;
try {
  for (const text of parsedCases) for (const chunk of [1, 2, 3, 7, 16, 64, 1024]) {
    fs.writeFileSync(file, '\ufeff' + text);
    const wanted = JSON.parse(text);
    const got = readSectorCatalog(file, chunk);
    assert.deepEqual(got, wanted);
    assert.deepEqual(Object.keys(got), Object.keys(wanted));
    const raw = createHash('sha256').update('\ufeff' + text).digest('hex');
    assert.equal(verifiedCatalogSHA256(file, wanted, chunk), raw);
    const runtime = readPackedRuntimeSectorCatalog(file, chunk);
    assert.equal(JSON.stringify(runtime.catalog), JSON.stringify(wanted));
    assert.equal(verifiedCatalogSHA256(file, runtime.catalog, chunk), raw);
    comparisons++;
  }
  for (const text of invalidCases) for (const chunk of [1, 5, 32]) {
    fs.writeFileSync(file,text);
    assert.throws(() => readSectorCatalog(file,chunk),SyntaxError);
    assert.throws(() => readPackedRuntimeSectorCatalog(file,chunk),SyntaxError);
    assert.throws(() => verifiedCatalogSHA256(file,{},chunk),SyntaxError);
    comparisons++;
  }
  const geometric=parsedCases.at(-1);
  fs.writeFileSync(file,'{');
  assert.throws(()=>loadSectorCatalog(file),SyntaxError);
  assert.equal(require.cache[file],undefined);
  fs.writeFileSync(file,geometric);
  const catalog=loadSectorCatalog(file);
  assert.strictEqual(require(file),catalog);
  assert.strictEqual(loadSectorCatalog(file),catalog);
  const vertex = catalog.profiles[0].surfacePatches[0].vertices[0];
  vertex.h++;
  assert.throws(() => verifiedCatalogSHA256(file,catalog),/differs/);
  vertex.h--;
  const equivalent = geometric.replace('"x":-0','"x":1,"x":0.0');
  fs.writeFileSync(file,equivalent);
  assert.equal(verifiedCatalogSHA256(file,catalog), createHash('sha256').update(equivalent).digest('hex'));
  fs.writeFileSync(file,geometric.replace('"h":3','"h":4'));
  assert.throws(() => verifiedCatalogSHA256(file,catalog),/differs/);
  fs.writeFileSync(file,geometric);
  assert.equal(compactSectorPatchVertices(catalog).vertices,1);
  assert(Object.is(catalog.profiles[0].surfacePatches[0].vertices[0].x,-0));
  assert.equal(JSON.stringify(catalog),JSON.stringify(JSON.parse(geometric)));
  assert.equal(verifiedCatalogSHA256(file,catalog),createHash('sha256').update(geometric).digest('hex'));
  delete require.cache[file];
  const fromExistingCaller=require(file);
  assert.strictEqual(loadSectorCatalog(file),fromExistingCaller);
  fromExistingCaller.profiles[0].surfacePatches[0].vertices[0].h++;
  assert.equal(fromExistingCaller.profiles[0].surfacePatches[0].vertices[0].h,4,'Public load became immutable');
  const duplicateCases = [
    '{"profiles":[' + JSON.stringify(JSON.parse(geometric).profiles[0]) + '],"profiles":[]}',
    '{"profiles":[{"surfacePatches":' + JSON.stringify(JSON.parse(geometric).profiles[0].surfacePatches) + ',"surfacePatches":[]}]}',
    '{"profiles":[],"profiles":' + JSON.stringify(JSON.parse(geometric).profiles) + '}'
  ];
  for (const [index,text] of duplicateCases.entries()) {
    fs.writeFileSync(file,text);
    const runtime=readPackedRuntimeSectorCatalog(file,1);
    assert.equal(JSON.stringify(runtime.catalog),JSON.stringify(JSON.parse(text)));
    assert.equal(runtime.storage.vertices,index===2?1:0,'Discarded duplicate rows counted as live storage');
    assert.equal(runtime.storage.packedBytes,runtime.storage.vertices*24);
  }
  // A public caller may load first. Runtime preparation must retain that exact
  // catalog identity, pack only once and leave custom terrain modules unrelated.
  const realCatalog=require.resolve('../data/kromka/sector-surfaces.json');
  const realTerrain=require.resolve('../src/server/sector-terrain');
  const oldCatalog=require.cache[realCatalog],oldTerrain=require.cache[realTerrain];
  try {
    const fixture=JSON.parse(geometric),terrain={fixture:true};
    require.cache[realCatalog]={exports:fixture};require.cache[realTerrain]={exports:terrain};
    assert.strictEqual(loadSectorCatalog(realCatalog),fixture);
    const runtime=loadRuntimeTerrain(),again=loadRuntimeTerrain();
    assert.strictEqual(runtime.terrain,terrain);
    assert.strictEqual(require(realCatalog),fixture);
    assert.strictEqual(loadSectorCatalog(realCatalog),fixture);
    assert.strictEqual(again.storage,runtime.storage);
    assert.deepEqual(runtime.storage,{arrays:1,vertices:1,packedBytes:24});
    assert(Object.is(fixture.profiles[0].surfacePatches[0].vertices[0].x,-0));
    assert.throws(()=>{fixture.profiles[0].surfacePatches[0].vertices[0].h=99;},TypeError);
  } finally {
    if(oldCatalog)require.cache[realCatalog]=oldCatalog;else delete require.cache[realCatalog];
    if(oldTerrain)require.cache[realTerrain]=oldTerrain;else delete require.cache[realTerrain];
  }
  console.log(JSON.stringify({comparisons,runtimeParserComparisons:comparisons,duplicateRuntimeReceipts:3,
    sharedIdentity:true,publicMutable:true,lateRuntimeIdentity:true,invalidFileNotCached:true,packedCoordinatesExact:true}));
} finally {
  delete require.cache[file];
  if(fs.existsSync(file))fs.unlinkSync(file);
  fs.rmdirSync(dir);
}
