'use strict';

const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const { createHash } = require('node:crypto');
const { readSectorCatalog, verifiedCatalogSHA256 } = require('../src/server/sector-catalog');
const lattice = require('../src/server/sector-ground-lattice');
const { cacheFor } = require('./build-sector-ground-lattices');
const { visibleShore } = require('./lib/sector-shore');

const root = path.resolve(__dirname, '..');
const unity = path.join(root, 'unity-client');
const zoneIds = ['z_10_10', 'z_10_11', 'z_08_02', 'z_15_02', 'z_04_07', 'z_14_03'];
const hash = bytes => createHash('sha256').update(bytes).digest('hex');
const fileHash = file => hash(fs.readFileSync(file));

function authoredAsset(relative, digest) {
  assert.equal(typeof relative, 'string', 'Missing saved Unity asset path');
  const file = path.resolve(unity, relative);
  const inside = path.relative(path.join(unity, 'Assets'), file);
  assert(inside && !path.isAbsolute(inside) && inside.split(path.sep)[0] !== '..', 'Outside authored Unity assets');
  assert.equal(fileHash(file), digest, 'Saved Unity asset changed ' + relative);
}

function prepareFromCatalog(catalog, inputSha256) {
  const geometryHash = lattice.geometryHash(catalog);
  const codeHash = lattice.codeHash();
  const profiles = catalog.profiles.map(({ groundLattice, hasGroundLattice, ...profile }) => profile);
  const zones = zoneIds.map(zoneId => {
    const profile = profiles.find(row => row.zoneId === zoneId);
    assert(profile, 'Missing requested terrain owner ' + zoneId);
    const shore = visibleShore(profile, catalog.relief);
    if (profile.visibleShore !== undefined) assert.deepEqual(profile.visibleShore, shore, 'Stale visible shoreline ' + zoneId);
    profile.visibleShore = shore;
    return { zoneId, segments: profile.terrainSegments === 256 ? 256 : 128,
      profileGeometryHash: lattice.profileGeometryHash(profile, geometryHash) };
  });
  return { schema: lattice.REQUEST_SCHEMA, inputSha256, geometryHash, codeHash, zoneIds, zones,
    relief: catalog.relief, profiles, ...(catalog.naturalBanks ? { naturalBanks: catalog.naturalBanks } : {}) };
}

function qualifyGolden(profile, cache, source) {
  assert.equal(source.kind, 'actualLegacyProducerFromSavedAuthoredSource');
  assert.equal(source.vertices, cache.vertexBits.length / 3);
  authoredAsset(source.scenePath, source.sceneSHA256);
  const previous = profile.groundLattice;
  assert.equal(previous.segments, cache.segments);
  assert.equal(previous.vertexBits.length, cache.vertexBits.length);
  const expectedVertex = cache.segments + 1;
  let changed = 0;
  for (let i = 0; i < cache.vertexBits.length; i++) {
    if (cache.vertexBits[i] === previous.vertexBits[i]) continue;
    assert(Math.floor(i / 3) === expectedVertex && i % 3 !== 2,
      'Unexpected Golden native component change at ' + i);
    changed++;
  }
  assert(changed > 0, 'Golden export did not fix the displaced boundary vertex');
  const point = lattice.regularVertex({ ...profile, groundLattice: cache }, 0, 1);
  assert.equal(point.x, -profile.width / 2, 'Golden vertex is still displaced from the sector boundary');
  return { changedVertices: 1, changedComponents: changed };
}

function qualifySaved(profile, evidence) {
  assert.equal(evidence.locationId, profile.locationId);
  authoredAsset(evidence.scenePath, evidence.sceneSHA256);
  authoredAsset(evidence.savedAssetPath, evidence.savedAssetSHA256);
  assert.equal(evidence.sameIndexTopology, true);
  assert.equal(evidence.savedVertexCount, evidence.candidateVertexCount);
  assert(evidence.savedVertexCount > 0 && Number.isFinite(evidence.maximumWorldComponentDeltaMetres)
    && evidence.maximumWorldComponentDeltaMetres <= .00002, 'Saved native coordinates differ ' + profile.zoneId);
  return { vertices: evidence.savedVertexCount, maximumDeltaMetres: evidence.maximumWorldComponentDeltaMetres };
}

function* jsonParts(catalog) {
  yield '{';
  let separator = '';
  for (const [key, value] of Object.entries(catalog)) {
    yield separator + JSON.stringify(key) + ':';
    separator = ',';
    if (key !== 'profiles') { yield JSON.stringify(value); continue; }
    yield '[';
    for (let i = 0; i < value.length; i++) {
      if (i) yield ',';
      yield JSON.stringify(value[i]);
    }
    yield ']';
  }
  yield '}';
}

function writeDocument(catalog, output) {
  const temporary = output + '.tmp-' + process.pid;
  fs.mkdirSync(path.dirname(output), { recursive: true });
  const fd = fs.openSync(temporary, 'wx');
  try {
    for (const part of jsonParts(catalog)) fs.writeFileSync(fd, part);
    fs.writeFileSync(fd, '\n');
  } finally { fs.closeSync(fd); }
  fs.renameSync(temporary, output);
}

function prepare(input, output) {
  assert.notEqual(path.resolve(input).toLowerCase(), path.resolve(output).toLowerCase());
  const catalog = readSectorCatalog(input);
  const request = prepareFromCatalog(catalog, verifiedCatalogSHA256(input, catalog));
  writeDocument(request, output);
  return { output, zoneIds, inputSha256: request.inputSha256, geometryHash: request.geometryHash, codeHash: request.codeHash };
}

function writeCandidate(catalog, output) {
  const { sourceHash: previousSourceHash, ...body } = catalog;
  const digest = createHash('sha256');
  for (const part of jsonParts(body)) digest.update(part);
  const sourceHash = digest.digest('hex');
  writeDocument({ ...body, sourceHash }, output);
  return { previousSourceHash, sourceHash };
}

function qualify(input, requestFile, exportFile, output, rowsOnly = false) {
  const proofFile = exportFile + '.proof.json';
  output = path.resolve(output);
  assert(![input, requestFile, exportFile, proofFile, path.join(root, 'data/kromka/sector-surfaces.json'),
    path.join(unity, 'Assets/Resources/RealmOfAshes/SectorSurfaces.json')]
    .some(file => path.resolve(file).toLowerCase() === output.toLowerCase()), 'Separate candidate output required');

  const catalog = readSectorCatalog(input);
  const inputSha256 = verifiedCatalogSHA256(input, catalog);
  const request = prepareFromCatalog(catalog, inputSha256);
  const proofBytes = fs.readFileSync(proofFile);
  const proof = JSON.parse(proofBytes);
  const exportBytes = fs.readFileSync(exportFile);
  const exported = JSON.parse(exportBytes);
  for (const field of ['inputSha256', 'geometryHash', 'codeHash']) assert.equal(proof[field], request[field]);
  assert.equal(proof.status, 'PASS');
  assert.equal(proof.requestSHA256, verifiedCatalogSHA256(requestFile, request));
  assert.equal(proof.exportSHA256, hash(exportBytes));
  assert.equal(proof.goldenActualLegacyProducerCanonicalExport, true);
  assert.equal(proof.proofProducerSHA256, fileHash(path.join(unity, 'Assets/Editor/RoaRailTunnelAccessBaker.cs')));
  assert.deepEqual(proof.zoneIds, zoneIds);
  assert.deepEqual(proof.savedOwners.map(row => row.zoneId), zoneIds.slice(1));
  const cache = cacheFor(request, exported);
  const accepted = [], rejected = [], rows = [];
  for (const row of cache.zones) {
    const profile = catalog.profiles.find(p => p.zoneId === row.zoneId);
    const source = exported.zones.find(r => r.zoneId === row.zoneId).nativePrefixSource;
    let result;
    if (row.zoneId === 'z_10_10') {
      result = qualifyGolden(profile, row, source);
    } else {
      const evidence = proof.savedOwners.find(owner => owner.zoneId === row.zoneId);
      if (evidence.matches !== true) { rejected.push(evidence); continue; }
      result = qualifySaved(profile, evidence);
    }
    profile.visibleShore = request.profiles.find(p => p.zoneId === row.zoneId).visibleShore;
    profile.groundLattice = { ...profile.groundLattice, ...row };
    profile.hasGroundLattice = true;
    rows.push({ zoneId: profile.zoneId, visibleShore: profile.visibleShore,
      hasGroundLattice: true, groundLattice: profile.groundLattice });
    accepted.push({ zoneId: row.zoneId, ...result });
  }
  assert(accepted.some(row => row.zoneId === 'z_10_11'), 'South seam has no qualifying saved native ground');
  assert.equal(lattice.codeHash(), request.codeHash, 'Native producer changed during qualification');
  if (rowsOnly) {
    writeDocument({ schema: 'roa.damGroundSeamQualification.v1', inputSha256,
      geometryHash: request.geometryHash, codeHash: request.codeHash,
      requestSHA256: proof.requestSHA256, exportSHA256: proof.exportSHA256, proofSHA256: hash(proofBytes),
      accepted, rejected, rows }, output);
    return { output, accepted, rejected };
  }
  catalog.groundLatticeZones = [...new Set([...catalog.groundLatticeZones, ...accepted.map(row => row.zoneId)])].sort();
  lattice.assertCatalog(catalog, { expectedZones: catalog.groundLatticeZones });
  return { output, ...writeCandidate(catalog, output), accepted, rejected };
}

if (require.main === module) {
  if (process.argv[2] === 'prepare') {
    assert.equal(process.argv.length, 5, 'Usage: node tools/qualify-dam-ground-seams.js prepare input.json request.json');
    console.log(JSON.stringify(prepare(...process.argv.slice(3)), null, 2));
  } else if (process.argv[2] === 'qualify-rows') {
    assert.equal(process.argv.length, 7, 'Usage: node tools/qualify-dam-ground-seams.js qualify-rows input.json request.json export.json rows.json');
    console.log(JSON.stringify(qualify(...process.argv.slice(3), true), null, 2));
  } else {
    assert.equal(process.argv.length, 6, 'Usage: node tools/qualify-dam-ground-seams.js input.json request.json export.json candidate.json');
    console.log(JSON.stringify(qualify(...process.argv.slice(2)), null, 2));
  }
}
