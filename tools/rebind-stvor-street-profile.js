'use strict';

const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const { createHash } = require('node:crypto');
const savedGround = require('../src/server/stvor-street-ground');
const lattice = require('../src/server/sector-ground-lattice');
const { sceneDocuments, fieldReader, reference } = require('./kromka-scene-markers');
const { readMesh } = require('./lib/unity-authored-mesh');
const { meshBytes } = require('./lib/stvor-bank-closure-ground-continuity');

const root = path.resolve(__dirname, '..');
const file = name => path.join(root, name);
const hash = bytes => createHash('sha256').update(bytes).digest('hex');
const json = bytes => JSON.parse(bytes.toString('utf8').replace(/^\uFEFF/, ''));
const digest = value => hash(JSON.stringify(value));

function savedCollider(scenePath, meshReference) {
  const rows = sceneDocuments(scenePath).map(row => ({ ...row, get: fieldReader(row.text) }));
  const objects = new Map(rows.filter(row => row.classId === 1).map(row => [row.fileId, row]));
  const grounds = [...objects.values()].filter(row => row.get('m_Name') === 'Ground_EDITABLE');
  assert.equal(grounds.length, 1, 'Expected one saved editable ground');
  const owner = grounds[0].fileId;
  const components = rows.filter(row => reference(row.get('m_GameObject')) === owner);
  const colliders = components.filter(row => row.classId === 64 && row.get('m_Enabled') === '1' && row.get('m_IsTrigger') === '0');
  assert.equal(colliders.length, 1, 'Expected one enabled solid ground collider');
  assert.equal(colliders[0].get('m_Mesh'), meshReference, 'Current ground collider has a different native mesh');
  const transforms = new Map(rows.filter(row => row.classId === 4).map(row => [row.fileId, row]));
  const visited = new Set();
  let node = components.find(row => row.classId === 4);
  assert(node, 'Saved ground collider lacks its transform');
  while (node) {
    assert(!visited.has(node.fileId), 'Cyclic saved ground transform');
    visited.add(node.fileId);
    assert.equal(objects.get(reference(node.get('m_GameObject')))?.get('m_IsActive'), '1');
    assert.equal(node.get('m_LocalPosition'), '{x: 0, y: 0, z: 0}');
    assert.equal(node.get('m_LocalRotation'), '{x: 0, y: 0, z: 0, w: 1}');
    assert.equal(node.get('m_LocalScale'), '{x: 1, y: 1, z: 1}');
    const parent = reference(node.get('m_Father'));
    if (parent === '0') break;
    node = transforms.get(parent);
    assert(node, 'Missing a saved ground parent');
  }
  return { ownerFileId: owner, transformLineage: [...visited], colliderFileId: colliders[0].fileId, meshReference };
}

function ownerProfile(catalog) {
  const rows = catalog.profiles.filter(row => row.zoneId === 'z_08_13');
  assert.equal(rows.length, 1);
  assert.equal(rows[0].locationId, 'sluiceCity');
  return rows[0];
}

function priorOwner(beforeFile) {
  const bytes = fs.readFileSync(beforeFile);
  const catalog = json(bytes);
  return { profile: ownerProfile(catalog), sourceHash: catalog.sourceHash, fileSHA256: hash(bytes) };
}

function rebind({ beforeCatalog, output, install = false }) {
  assert.equal(process.versions.node.split('.')[0], '22');
  assert(path.isAbsolute(output) && !fs.existsSync(output), 'A new external output directory is required');
  const outputRelative = path.relative(root, path.resolve(output));
  assert(path.isAbsolute(outputRelative) || outputRelative.startsWith('..' + path.sep), 'Keep authoring evidence outside the repository');
  const recipePath = file('data/kromka/stvor-street-support-source.json');
  const groundPath = file('data/kromka/stvor-street-ground.json');
  const worldPath = file('data/kromka/sector-surfaces.json');
  const inputs = new Map();
  function read(sourcePath) {
    const bytes = fs.readFileSync(sourcePath);
    inputs.set(sourcePath, hash(bytes));
    return bytes;
  }
  const recipeBytes = read(recipePath), recipe = json(recipeBytes);
  const oldGroundBytes = read(groundPath), oldGround = json(oldGroundBytes);
  assert.equal(recipe.schema, 'roa.authoredStvorSavedGroundSource.v1');
  assert.equal(oldGround.source.authoredRecipeSHA256, hash(recipeBytes));
  assert.equal(recipe.ownerZoneId, 'z_08_13');
  assert.equal(recipe.ownerLocationId, 'sluiceCity');
  for (const key of ['scene', 'meshAsset', 'profileResource', 'meshIdentity', 'frameBits', 'fullNativeGroundFingerprint'])
    assert.deepEqual(oldGround.source[key], recipe[key], `Original authored proof pin differs ${key}`);

  const old = priorOwner(beforeCatalog);
  inputs.set(beforeCatalog, old.fileSHA256);
  assert.equal(digest(old.profile), recipe.profileResource.sha256, 'The older catalogue has a different literal ground profile');
  const data = Object.fromEntries(Object.entries(recipe.dataInputFiles).map(([key, name]) => [key, json(read(file(name)))]));
  savedGround.requirePublishedAuthority(oldGround);
  savedGround.validateAuthoredInputs(oldGround, data);
  const oldQuery = savedGround.createPositionIndex(oldGround, old.profile);

  const catalog = json(read(worldPath)), current = ownerProfile(catalog);
  const runtimePath = file(recipe.profileResource.path), runtimeBytes = read(runtimePath);
  assert.equal(hash(runtimeBytes), digest(current), 'The current packed client profile differs from the authoritative catalogue');
  assert(old.profile.hasGroundLattice && current.hasGroundLattice, 'Expected an existing authoritative lattice at both epochs');
  const { geometryHash, profileGeometryHash, ...oldLattice } = old.profile.groundLattice;
  const { geometryHash: nextGeometry, profileGeometryHash: nextProfile, ...newLattice } = current.groundLattice;
  assert.notEqual(geometryHash, nextGeometry, 'No derived world fingerprint transition');
  assert.deepEqual(newLattice, oldLattice, 'Native vertex bits or producer changed');
  assert.equal(digest(current), digest({ ...old.profile, groundLattice: { ...old.profile.groundLattice,
    geometryHash: nextGeometry, profileGeometryHash: nextProfile } }), 'The city profile changed beyond the two derived lattice fingerprints');
  assert.equal(lattice.profileGeometryHash(old.profile, geometryHash), profileGeometryHash);
  assert.equal(lattice.geometryHash(catalog), nextGeometry, 'The final ground catalogue has a different world fingerprint');
  assert.equal(lattice.profileGeometryHash(current, nextGeometry), nextProfile);

  const scenePath = file(recipe.scene.path), sceneBytes = read(scenePath);
  const meshAsset = file(recipe.meshAsset.path);
  assert.equal(hash(read(meshAsset)), recipe.meshAsset.sha256, 'The original native ground asset changed');
  const collider = savedCollider(scenePath, recipe.meshReference);
  const originalGuid = read(meshAsset + '.meta').toString('utf8').match(/^guid: ([a-f0-9]+)\r?$/m)?.[1];
  assert.equal(recipe.meshReference.match(/guid: ([a-f0-9]+)/)?.[1], originalGuid, 'Current collider does not own the original native asset');
  const actual = readMesh(recipe.meshReference);
  assert.equal(actual.vertices.length, 192699);
  assert.equal(actual.indices.length, 409899);
  const { positions, indices } = meshBytes(actual);
  assert.equal(hash(positions), oldGround.positionBytesSHA256, 'The saved collider has different Float32 vertices');
  assert.equal(hash(indices), oldGround.indexBytesSHA256, 'The saved collider has different triangle indices');

  const selectedProfileSHA256 = savedGround.profileHash(current);
  const candidate = { ...oldGround, selectedProfileSHA256, authority: { ...oldGround.authority, selectedProfileSHA256 } };
  savedGround.requirePublishedAuthority(candidate);
  savedGround.validateAuthoredInputs(candidate, data);
  const query = savedGround.createPositionIndex(candidate, current);
  for (const [x, z] of [[14.9, 45], [-37.7432556, 10.8438492], [20.5, 33.75], [-81, 0]])
    assert.deepEqual(query(x, z), oldQuery(x, z));
  const candidateBytes = Buffer.from(JSON.stringify(candidate) + '\n');
  const receipt = {
    schema: 'roa.stvorStreetProfileFingerprintContinuation.v1', status: 'PASS_EXACT_LATTICE_PROFILE_FINGERPRINT_CONTINUATION',
    historicalRecipeSHA256: hash(recipeBytes), historicalProfileResourceSHA256: recipe.profileResource.sha256,
    historicalSceneSHA256: recipe.scene.sha256, currentSceneSHA256: hash(sceneBytes),
    currentRuntimeProfileSHA256: hash(runtimeBytes), previousSelectedProfileSHA256: oldGround.selectedProfileSHA256,
    selectedProfileSHA256, previousWorldSourceHash: old.sourceHash, currentWorldSourceHash: catalog.sourceHash,
    before: { geometryHash, profileGeometryHash }, after: { geometryHash: nextGeometry, profileGeometryHash: nextProfile },
    changedRuntimeFields: ['groundLattice.geometryHash', 'groundLattice.profileGeometryHash'],
    changedPublishedFields: ['selectedProfileSHA256', 'authority.selectedProfileSHA256'],
    collider, vertexCount: actual.vertices.length, indexCount: actual.indices.length,
    positionBytesSHA256: hash(positions), indexBytesSHA256: hash(indices), meshAssetSHA256: recipe.meshAsset.sha256,
    originalReproductionRecipePreserved: true, newNativeTerrainReplay: false, proofLimitedToCurrentSavedCollider: true,
    candidateGroundSHA256: hash(candidateBytes), inputSHA256: Object.fromEntries(inputs),
  };
  for (const [sourcePath, expected] of inputs) assert.equal(hash(fs.readFileSync(sourcePath)), expected, `Source changed during verification ${sourcePath}`);
  fs.mkdirSync(output);
  fs.writeFileSync(path.join(output, 'previous-ground.json'), oldGroundBytes, { flag: 'wx' });
  fs.writeFileSync(path.join(output, 'previous-source.json'), recipeBytes, { flag: 'wx' });
  fs.writeFileSync(path.join(output, 'candidate-ground.json'), candidateBytes, { flag: 'wx' });
  fs.writeFileSync(path.join(output, 'continuity.json'), JSON.stringify(receipt, null, 2) + '\n', { flag: 'wx' });
  if (install) {
    const temporary = groundPath + '.tmp-profile-rebind-' + process.pid;
    fs.writeFileSync(temporary, candidateBytes, { flag: 'wx' });
    assert.equal(hash(fs.readFileSync(groundPath)), hash(oldGroundBytes), 'Concurrent Stvor ground publication');
    fs.renameSync(temporary, groundPath);
  }
  console.log(JSON.stringify({ status: receipt.status, installed: install, output, selectedProfileSHA256, vertexCount: receipt.vertexCount, indexCount: receipt.indexCount }));
  return receipt;
}

if (require.main === module) {
  const argv = process.argv.slice(2);
  const option = name => { const i = argv.indexOf(name); return i >= 0 ? argv[i + 1] : null; };
  assert(option('--before-catalog') && option('--output'), 'Required: --before-catalog <file> --output <new external directory>');
  rebind({ beforeCatalog: path.resolve(option('--before-catalog')), output: path.resolve(option('--output')), install: argv.includes('--install') });
}

module.exports = { rebind };
