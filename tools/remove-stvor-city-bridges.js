'use strict';

// Bounded removal of the three obsolete city decks. The saved soil is a
// separate asset: this producer must fail rather than relabel changed ground
// as an unchanged native lattice. It never exports/accepts native evidence.
const fs = require('node:fs');
const path = require('node:path');
const crypto = require('node:crypto');
const assert = require('node:assert/strict');

const ROOT = path.resolve(__dirname, '..');
const WORK = 'D:/FOnline-work-runtime/stvor-bridge-removal';
const MAIN = 'data/kromka/sector-surfaces.json';
const MIRROR = 'unity-client/Assets/Resources/RealmOfAshes/SectorSurfaces.json';
const ENGINEERING = 'data/kromka/sector-engineering.json';
const OWNERS = ['z_07_13', 'z_08_13', 'z_09_13', 'z_08_14'];
const BRIDGES = ['stvor_command_dam_approach', 'stvor_south_service_approach', 'stvor_east_service_approach'];
const CUTS = ['stvor_south_deck_ground_clearance', 'stvor_north_dry_deck_surface_clearance'];
const RECIPE = 'roa.retainedStvorCityBridgeEarthworks.v1';
const MARKER = 'roa.stvorCityBridgeRemoval.v1';
const RECIPE_KEY = 'retainedStvorCityBridgeEarthworks';
const MARKER_KEY = 'stvorCityBridgeRemoval';
const FRAMES = ['zoneId', 'locationId', 'width', 'depth', 'mapMinX', 'mapMinY', 'mapSpan', 'gain', 'datum'];
const HEX = /^[0-9a-f]{64}$/;
const hash = value => crypto.createHash('sha256').update(typeof value === 'string' || Buffer.isBuffer(value) ? value : JSON.stringify(value)).digest('hex');
const omit = (value, keys) => Object.fromEntries(Object.entries(value).filter(([key]) => !keys.includes(key)));
const read = file => fs.readFileSync(path.join(ROOT, file));
const json = file => JSON.parse(read(file));
const frame = profile => Object.fromEntries(FRAMES.map(key => [key, profile[key]]));
const foundationKey = (profile, foundation) => foundation.worldKey || profile.zoneId + '_' + foundation.id;
const isRetained = foundation => BRIDGES.some(id => foundation.id === id + '_abutment' || foundation.id === id + '_drycut') || CUTS.includes(foundation.id);
const phaseOf = foundation => CUTS.includes(foundation.id) ? 'bridge-clearance' : 'crossings';

function groundHash(meshes) {
  const digest = crypto.createHash('sha256');
  const bytes = Buffer.allocUnsafe(12);
  // Same order/encoding as BinaryWriter in the native ground capture. This
  // task has one ground mesh per location; do not hash JSON float spellings.
  for (const mesh of meshes) {
    for (const vertex of mesh.vertices) {
      assert(Array.isArray(vertex) && vertex.length === 3 && vertex.every(Number.isFinite), 'Malformed saved ground vertex');
      vertex.forEach((number, i) => bytes.writeFloatLE(number, i * 4));
      digest.update(bytes);
    }
    for (const index of mesh.indices) {
      assert(Number.isInteger(index) && index >= 0 && index < mesh.vertices.length, 'Malformed saved ground index');
      bytes.writeInt32LE(index, 0);
      digest.update(bytes.subarray(0, 4));
    }
  }
  return digest.digest('hex');
}

function packetFor(profile, sourceHash) {
  const file = 'unity-client/Library/StvorBridgeRemoval/' + profile.locationId + '.json';
  const bytes = read(file), packet = JSON.parse(bytes);
  assert.equal(packet.schema, 'roa.stvorBridgeRemovalGroundPacket.v1');
  assert.equal(packet.zoneId, profile.zoneId);
  assert.equal(packet.locationId, profile.locationId);
  assert.equal(packet.sourceHash, sourceHash, 'Saved ground packet belongs to another catalogue');
  assert(Array.isArray(packet.meshes) && packet.meshes.length === 1, 'Exactly one saved native ground is required');
  const mesh = packet.meshes[0];
  assert.equal(mesh.name, 'Ground_EDITABLE');
  assert(Array.isArray(mesh.vertices) && mesh.vertices.length > 1000 && Array.isArray(mesh.indices) && mesh.indices.length >= 3 && mesh.indices.length % 3 === 0);
  assert.equal(packet.groundSHA256, groundHash(packet.meshes), 'Saved ground binary SHA mismatch');
  for (const v of mesh.vertices) assert(Math.abs(v[0]) <= profile.width / 2 + .01 && Math.abs(v[2]) <= profile.depth / 2 + .01, 'Ground packet is not in the actual location coordinate frame');
  return {file, bytesSHA256: hash(bytes), packet};
}

function validateRecipe(recipe) {
  assert(recipe && recipe.schema === RECIPE, 'Unknown retained city earthworks recipe');
  assert.equal(recipe.id, 'stvor_city_decks_removed_existing_soil_retained');
  for (const key of ['sourceFieldSHA256', 'sourceGeometrySHA256', 'sourceCatalogueSHA256', 'sourceEngineeringSHA256', 'bodySHA256']) assert(HEX.test(recipe[key]), 'Unbound retained earthworks ' + key);
  assert.equal(recipe.bodySHA256, hash(omit(recipe, ['bodySHA256'])), 'Retained earthworks recipe changed');
  assert.deepEqual(recipe.bridgeIds, BRIDGES);
  assert.deepEqual(recipe.owners.map(row => row.zoneId), OWNERS);
  assert.equal(recipe.originalCrossings.length, 3);
  assert.deepEqual(recipe.originalCrossings.map(row => row.id).sort(), [...BRIDGES].sort());
  assert.equal(recipe.originalBridgeGroundCuts.length, 2);
  assert.deepEqual(recipe.originalBridgeGroundCuts.map(row => row.id).sort(), [...CUTS].sort());
  let count = 0;
  for (const owner of recipe.owners) {
    assert.equal(owner.frame.zoneId, owner.zoneId);
    assert(HEX.test(owner.groundSHA256) && HEX.test(owner.packetSHA256));
    assert.equal(owner.foundationsSHA256, hash(owner.foundations), 'Retained numeric foundation source changed');
    const seen = new Set();
    for (const f of owner.foundations) {
      assert(!f.foreign && isRetained(f), 'Only explicit original owner earthworks may be replayed');
      assert.equal(f.worldKey, owner.zoneId + '_' + f.id);
      assert(!seen.has(f.id)); seen.add(f.id); count++;
      assert(['x', 'z', 'halfX', 'halfZ', 'blend', 'height'].every(key => Number.isFinite(f[key])));
      assert(f.halfX > 0 && f.halfZ > 0 && f.blend > 0);
      assert(['ellipse', 'polygon', 'rectangle'].includes(f.shape));
      assert(Array.isArray(f.levelPoints) && f.levelPoints.length >= 2 && f.levelPoints.every(p => ['x', 'z', 'h'].every(key => Number.isFinite(p[key]))));
      if (f.solvedCrossingDryFormation) {
        // Keep the actual typed constructor's policies and fingerprints. Raw
        // addFoundations intentionally rejects these fields; do not strip them.
        assert.equal(f.crossingId, 'stvor_east_service_approach');
        assert.equal(f.crossingOwnerZoneId, owner.zoneId);
        for (const key of ['crossingFormationSourceSHA256', 'crossingFormationRecipeSHA256', 'crossingFormationGeometrySHA256']) assert(HEX.test(f[key]));
        assert(['bearing-seat', 'dry-span-cut'].includes(f.crossingFormationRole));
      }
      if (CUTS.includes(f.id)) assert(f.cutOnly === true && f.afterRoads === true);
    }
  }
  assert.equal(count, 10, 'Retained earthwork coverage changed');
  return recipe;
}

// The normal shareFoundations module also imports the entire legacy routing
// pipeline. Reproduce its coordinate transform only for these ten archived
// operations; unrelated owner and foreign foundations are not regenerated.
function shareRetainedEarthworks(profiles, recipe, phase) {
  const {mapPoint} = require('../src/server/sector-surface');
  const metadata = ['dryApproachPavementSubbase', 'pavementId', 'pavementOwnerZoneId', 'crossingId', 'pavementSourceSHA256', 'pavementGeometryHash', 'pavementRoadControlsSHA256', 'solvedCrossingDryFormation', 'crossingFormationRole', 'crossingOwnerZoneId', 'crossingFormationSourceSHA256', 'crossingFormationRecipeSHA256', 'crossingFormationGeometrySHA256'];
  const pads = [];
  for (const owner of recipe.owners) {
    const p = profiles.find(p => p.zoneId === owner.zoneId);
    for (const f of owner.foundations.filter(f => phaseOf(f) === phase)) {
      pads.push({worldKey: f.worldKey, owner: p.zoneId, ...mapPoint(p, f.x, f.z), halfX: f.halfX / p.width * 20, halfY: f.halfZ / p.depth * 20, blend: f.blend / p.width * 20, height: p.datum + f.height / p.gain, shape: f.shape, afterHydro: f.afterHydro, afterRoads: f.afterRoads, fillWater: f.fillWater, cutOnly: f.cutOnly,
        ...Object.fromEntries(metadata.filter(k => f[k] !== undefined).map(k => [k, f[k]])), points: f.points?.map(v => mapPoint(p, v.x, v.z)), levelPoints: f.levelPoints?.map(v => ({...mapPoint(p, v.x, v.z), h: p.datum + v.h / p.gain}))});
    }
  }
  const keys = new Set(pads.map(p => p.worldKey));
  for (const p of profiles) {
    const owned = pads.some(f => f.owner === p.zoneId), beforeCount = p.foundations.length;
    p.foundations = p.foundations.filter(f => !f.foreign || !keys.has(f.worldKey));
    let changed = owned || beforeCount !== p.foundations.length;
    for (const f of pads.filter(f => f.owner !== p.zoneId)) {
      const reach = f.blend, bx = f.shape === 'ellipse' ? reach * f.halfX / Math.min(f.halfX, f.halfY) : reach, by = f.shape === 'ellipse' ? reach * f.halfY / Math.min(f.halfX, f.halfY) : reach;
      if (f.x + f.halfX + bx < p.mapMinX || f.x - f.halfX - bx > p.mapMinX + 20 || f.y + f.halfY + by < p.mapMinY || f.y - f.halfY - by > p.mapMinY + 20) continue;
      p.foundations.push({worldKey: f.worldKey, foreign: true, x: (f.x - p.mapMinX - 10) / 20 * p.width, z: (p.mapMinY + 10 - f.y) / 20 * p.depth, halfX: f.halfX / 20 * p.width, halfZ: f.halfY / 20 * p.depth, blend: f.blend / 20 * p.width, height: (f.height - p.datum) * p.gain, shape: f.shape, afterHydro: f.afterHydro, afterRoads: f.afterRoads, fillWater: f.fillWater, cutOnly: f.cutOnly,
        ...Object.fromEntries(metadata.filter(k => f[k] !== undefined).map(k => [k, f[k]])), points: f.points?.map(v => ({x: (v.x - p.mapMinX - 10) / 20 * p.width, z: (p.mapMinY + 10 - v.y) / 20 * p.depth})), levelPoints: f.levelPoints?.map(v => ({x: (v.x - p.mapMinX - 10) / 20 * p.width, z: (p.mapMinY + 10 - v.y) / 20 * p.depth, h: (v.h - p.datum) * p.gain}))});
      changed = true;
    }
    if (changed) p.foundations.sort((a, b) => (a.worldKey || p.zoneId + '_' + (a.id || '')).localeCompare(b.worldKey || p.zoneId + '_' + (b.id || '')));
  }
}

// Called by the normal source generator after the respective original stage.
// These are archived, source-bound NUMERIC EARTHWORKS, not bridge carriers or
// new raw recipes pretending to be solved-crossing construction evidence.
function applyRetainedEarthworks(profiles, field, engineering, phase = 'crossings') {
  const recipe = engineering[RECIPE_KEY];
  if (recipe === undefined) return {unchanged: true, rows: 0};
  validateRecipe(recipe);
  assert(['crossings', 'bridge-clearance'].includes(phase));
  assert.equal(hash(field), recipe.sourceFieldSHA256, 'Retained earthworks require the original relief');
  assert(!engineering.crossings.some(row => BRIDGES.includes(row.id)), 'Retired crossing recipe would restore a bridge');
  assert(!(engineering.bridgeGroundCuts || []).some(row => CUTS.includes(row.id)), 'Retired bridge-dependent cut was restored');
  let rows = 0;
  for (const owner of recipe.owners) {
    const profile = profiles.find(p => p.zoneId === owner.zoneId);
    assert(profile && !profile.hasGroundLattice && !profile.surfacePatches?.length, 'Replay belongs to the real unbaked source stage');
    assert.deepEqual(frame(profile), owner.frame, 'Retained earthwork source frame changed');
    assert(!profile.bridges.some(row => BRIDGES.includes(row.id)), 'Retired bridge was regenerated');
    for (const f of owner.foundations.filter(f => phaseOf(f) === phase)) {
      const found = profile.foundations.filter(v => !v.foreign && foundationKey(profile, v) === f.worldKey);
      assert(found.length <= 1, 'Duplicate retained source footing');
      if (found.length) assert.deepEqual(found[0], f, 'Existing retained earthwork differs');
      else profile.foundations.push(structuredClone(f));
      rows++;
    }
  }
  shareRetainedEarthworks(profiles, recipe, phase);
  return {schema: RECIPE, rows, phase, soilOnly: true, nativeAccepted: false};
}

function retainedRecipe(catalogue, engineering, packets, originalBytes) {
  const recipe = {
    schema: RECIPE, id: 'stvor_city_decks_removed_existing_soil_retained',
    purpose: 'Удалены только настилы трёх городских мостов. Существующие численные грунтовые работы сохраняются без создания переправ.',
    sourceFieldSHA256: hash(catalogue.relief),
    sourceGeometrySHA256: require('../src/server/sector-ground-lattice').geometryHash(catalogue),
    sourceCatalogueSHA256: hash(originalBytes.get(MAIN)), sourceEngineeringSHA256: hash(originalBytes.get(ENGINEERING)),
    bridgeIds: BRIDGES,
    originalCrossings: engineering.crossings.filter(row => BRIDGES.includes(row.id)),
    originalBridgeGroundCuts: engineering.bridgeGroundCuts.filter(row => CUTS.includes(row.id)),
    owners: OWNERS.map(zoneId => {
      const p = catalogue.profiles.find(p => p.zoneId === zoneId), survey = packets.get(zoneId);
      const foundations = p.foundations.filter(f => !f.foreign && isRetained(f)).map(f => structuredClone(f));
      return {zoneId, frame: frame(p), groundSHA256: survey.packet.groundSHA256, packetSHA256: survey.bytesSHA256, foundations, foundationsSHA256: hash(foundations)};
    })
  };
  recipe.bodySHA256 = hash(recipe);
  return validateRecipe(recipe);
}

function measureSoilDelta(before, after, relief, survey) {
  const surface = require('../src/server/sector-surface');
  let samples = 0, changed = 0, maximumDelta = 0, first = null;
  for (const mesh of survey.packet.meshes) for (const vertex of mesh.vertices) {
    const [x, , z] = vertex, a = surface.outdoorGroundHeight(before, relief, x, z), b = surface.outdoorGroundHeight(after, relief, x, z);
    assert(Number.isFinite(a) && Number.isFinite(b), 'Nonfinite soil source');
    const delta = Math.abs(b - a); samples++;
    if (delta !== 0) { changed++; maximumDelta = Math.max(maximumDelta, delta); first ||= {x, z, beforeHeight: a, afterHeight: b, delta}; }
  }
  const report = {zoneId: before.zoneId, samples, changed, maximumDelta, first, groundSHA256: survey.packet.groundSHA256, packetSHA256: survey.bytesSHA256};
  return report;
}

function assertSoilInvariant(before, after, relief, survey) {
  const report = measureSoilDelta(before, after, relief, survey);
  assert.equal(report.changed, 0, 'Removing the deck changes genuine outdoor soil: ' + JSON.stringify(report));
  return report;
}

function dryRoutes(catalogue) {
  const surface = require('../src/server/sector-surface'), rows = [];
  for (const zoneId of ['z_08_12', ...OWNERS]) {
    const p = catalogue.profiles.find(p => p.zoneId === zoneId);
    const sides = zoneId === 'z_08_13' ? ['north', 'south', 'east', 'west'] : [{z_08_12: 'south', z_07_13: 'east', z_09_13: 'west', z_08_14: 'north'}[zoneId]];
    for (const side of sides) {
      const road = p.roads.find(row => row.id === 'gate_' + side);
      assert(road, 'Existing dry gate road missing');
      const points = road.points?.length ? road.points : [road.a, road.b];
      let samples = 0;
      for (let i = 1; i < points.length; i++) {
        const a = points[i - 1], b = points[i], n = Math.max(1, Math.ceil(Math.hypot(b.x - a.x, b.z - a.z) / .4));
        for (let j = 0; j <= n; j++) {
          const x = a.x + (b.x - a.x) * j / n, z = a.z + (b.z - a.z) * j / n;
          assert(!surface.isWaterAt(p, x, z, .45, catalogue.relief), 'Existing approach becomes wet ' + zoneId + '/' + side + ':' + x + ',' + z); samples++;
        }
      }
      rows.push({zoneId, side, samples, dry: true, nativeMovementAccepted: false});
    }
  }
  return rows;
}

function format(value, original) {
  const text = original.toString('utf8'), indent = /\r?\n( +)"/.exec(text)?.[1].length;
  return (JSON.stringify(value, null, indent) + '\n').replace(/\n/g, text.includes('\r\n') ? '\r\n' : '\n');
}

// Native regeneration path. Only these three owners actually change soil. The
// valley is proven at every saved vertex and keeps all 687 existing patches.
const REBUILD = ['z_07_13', 'z_08_13', 'z_08_14'];
const PREPARE_SCHEMA = 'roa.stvorCityBridgeRemovalPrepare.v1';
const PREPARE_FILE = path.join(WORK, 'prepare.json');
const INPUT_FILE = path.join(WORK, 'native-input.json');
const ENGINEERING_FILE = path.join(WORK, 'engineering-candidate.json');
function externalJSON(file) { return JSON.parse(fs.readFileSync(file)); }
function externalWrite(file, bytes) {
  fs.mkdirSync(path.dirname(file), {recursive: true});
  if (fs.existsSync(file)) assert(fs.readFileSync(file).equals(Buffer.isBuffer(bytes) ? bytes : Buffer.from(bytes)), 'Previous staged bytes differ: ' + file);
  else fs.writeFileSync(file, bytes);
}
function withoutBindings(p) {
  return {...p, ...(p.groundLattice ? {groundLattice: omit(p.groundLattice, ['geometryHash', 'profileGeometryHash'])} : {}),
    ...(p.soilGrading ? {soilGrading: omit(p.soilGrading, ['parentSHA256', 'geometrySHA256'])} : {})};
}
function rebindNumericalSources(c, original) {
  const L = require('../src/server/sector-ground-lattice'), soil = require('./lib/sector-soil-grading-producer'), G = require('../src/server/sector-soil-grading');
  const oldProfiles = new Map(original.profiles.map(p => [p.zoneId, p]));
  const bindings = soil.currentSourceBindings(c);
  for (const p of c.profiles) if (p.soilGrading) {
    const old = oldProfiles.get(p.zoneId);
    assert(old.soilGrading && !REBUILD.includes(p.zoneId), 'Unexpected new/changed surveyed owner');
    assert.equal(hash(soil.sourceProfile(p)), hash(soil.sourceProfile(old)), 'Changed a surveyed soil source');
    assert.equal(bindings.profiles.get(p.zoneId).profileSHA256, p.soilGrading.profileSHA256);
    const numerical = hash(omit(p.soilGrading, ['parentSHA256', 'geometrySHA256']));
    p.soilGrading = {...p.soilGrading, parentSHA256: bindings.parentSHA256}; Object.assign(p.soilGrading, G.hashes(p.soilGrading));
    assert.equal(hash(omit(p.soilGrading, ['parentSHA256', 'geometrySHA256'])), numerical);
  }
  const geometryHash = L.geometryHash(c);
  for (const p of c.profiles) if (p.groundLattice) {
    const old = oldProfiles.get(p.zoneId);
    if (!REBUILD.includes(p.zoneId)) assert.equal(hash(omit(p.groundLattice, ['geometryHash', 'profileGeometryHash'])), hash(omit(old.groundLattice, ['geometryHash', 'profileGeometryHash'])), 'Retained native vertices/code changed');
    p.groundLattice = {...p.groundLattice, geometryHash, profileGeometryHash: L.profileGeometryHash(p, geometryHash)};
  }
  const refinement = require('./refine-stvor-dam-shores');
  for (const row of c.stvorDamCleanupNativeRefinement.zones) {
    assert(!REBUILD.includes(row.zoneId), 'Existing refinement marker unexpectedly covers a rebuilt owner');
    row.fingerprint = refinement.fingerprint(c.profiles.find(p => p.zoneId === row.zoneId));
  }
  c.stvorDamCleanupNativeRefinement.geometryHash = geometryHash;
  return geometryHash;
}
function verifyPrepareSources(plan) {
  assert.equal(plan.schema, PREPARE_SCHEMA);
  assert.equal(plan.bodySHA256, hash(omit(plan, ['bodySHA256'])), 'Prepared manifest changed');
  const L = require('../src/server/sector-ground-lattice');
  assert.equal(plan.codeHash, L.codeHash(), 'Height/source code changed after prepare');
  for (const row of plan.sources) assert.equal(hash(read(row.file)), row.sha256, 'Live source changed: ' + row.file);
  for (const row of plan.packets) assert.equal(hash(read(row.file)), row.sha256, 'Saved ground packet changed');
  assert.equal(hash(fs.readFileSync(INPUT_FILE)), plan.inputSHA256, 'Prepared native input changed');
  assert.equal(hash(fs.readFileSync(ENGINEERING_FILE)), plan.engineeringSHA256, 'Prepared engineering changed');
  return plan;
}
function prepare() {
  const L = require('../src/server/sector-ground-lattice'), refinement = require('./refine-stvor-dam-shores'), B = require('./build-sector-ground-lattices');
  const originalBytes = new Map([[MAIN, read(MAIN)], [MIRROR, read(MIRROR)], [ENGINEERING, read(ENGINEERING)]]);
  assert(originalBytes.get(MAIN).equals(originalBytes.get(MIRROR)), 'Server/Unity source catalogues differ');
  const original = JSON.parse(originalBytes.get(MAIN));
  // Existing bounded native exports intentionally retain their historical
  // code bindings. Only the three new exports are bound to today's codeHash;
  // untouched vertexBits AND their original codeHash must remain identical.
  L.assertCatalog(original, {expectedZones: original.groundLatticeZones});
  assert(refinement.verifyMarker(original), 'Original native refinement is stale');
  if (original[MARKER_KEY]?.stage === 'native-applied') {
    validateRecipe(JSON.parse(originalBytes.get(ENGINEERING))[RECIPE_KEY]);
    const result = {unchanged: true, alreadyApplied: true, sourceHash: original.sourceHash}; console.log(JSON.stringify(result)); return result;
  }
  if (fs.existsSync(PREPARE_FILE)) {
    const plan = verifyPrepareSources(externalJSON(PREPARE_FILE));
    for (const row of plan.requests) assert.equal(hash(fs.readFileSync(row.requestFile)), row.requestSHA256);
    console.log(JSON.stringify({unchanged: true, prepared: true, requests: plan.requests})); return plan;
  }
  const c = structuredClone(original), engineering = JSON.parse(originalBytes.get(ENGINEERING));
  assert.equal(c[MARKER_KEY], undefined, 'Inspect an existing incomplete removal marker');
  assert.equal(engineering[RECIPE_KEY], undefined, 'Inspect an existing unbound retained recipe');
  const actualBridges = c.profiles.flatMap(p => p.bridges.filter(b => BRIDGES.includes(b.id)).map(b => ({zoneId: p.zoneId, id: b.id})));
  assert.equal(actualBridges.length, 6);
  const packets = new Map();
  for (const id of OWNERS) { const p = c.profiles.find(p => p.zoneId === id); packets.set(id, packetFor(p, original.sourceHash)); }
  const recipe = retainedRecipe(c, engineering, packets, originalBytes), soilChanges = [], retainedInvariance = [];
  for (const zoneId of OWNERS) {
    const p = c.profiles.find(p => p.zoneId === zoneId), before = original.profiles.find(p => p.zoneId === zoneId);
    p.bridges = p.bridges.filter(row => !BRIDGES.includes(row.id));
    const delta = measureSoilDelta(before, p, c.relief, packets.get(zoneId));
    if (REBUILD.includes(zoneId)) { assert(delta.changed > 0, 'Native rebuild scope no longer matches the actual changed source'); soilChanges.push(delta); }
    else { assert.equal(delta.changed, 0, 'Retained valley source height changed'); retainedInvariance.push(delta); }
    console.log(JSON.stringify({phase: 'source-comparison', zoneId, changed: delta.changed, samples: delta.samples, maximumDelta: delta.maximumDelta}));
  }
  engineering.crossings = engineering.crossings.filter(row => !BRIDGES.includes(row.id));
  engineering.bridgeGroundCuts = engineering.bridgeGroundCuts.filter(row => !CUTS.includes(row.id));
  engineering[RECIPE_KEY] = recipe;
  // Check actual archived typed operators, including an idempotent second run.
  const replay = c.profiles.map(p => ({...p, hasGroundLattice: false, groundLattice: undefined, surfacePatches: [], foundations: p.foundations.filter(f => !recipe.owners.some(o => o.foundations.some(v => v.worldKey === f.worldKey)))}));
  for (let repeat = 0; repeat < 2; repeat++) for (const phase of ['crossings', 'bridge-clearance']) applyRetainedEarthworks(replay, c.relief, engineering, phase);
  const retainedKeys = new Set(recipe.owners.flatMap(o => o.foundations.map(f => f.worldKey)));
  for (const p of c.profiles) for (const f of p.foundations.filter(f => retainedKeys.has(f.worldKey))) assert.deepEqual(JSON.parse(JSON.stringify(replay.find(q => q.zoneId === p.zoneId).foundations.find(q => q.worldKey === f.worldKey))), f, 'Archived owner/foreign earthwork replay changed a numerical value');
  const shore = require('./lib/sector-shore'), refinementRecipes = [];
  for (const zoneId of REBUILD) {
    const p = c.profiles.find(p => p.zoneId === zoneId), r = engineering.surfaceRefinements.find(r => r.zone === zoneId);
    assert(r?.nativeWetContour, 'Missing existing owner refinement recipe');
    refinementRecipes.push({zoneId, recipeSHA256: hash(r), originalPatchCount: p.surfacePatches?.length || 0});
    for (const field of ['groundLattice', 'hasGroundLattice', 'surfacePatches', 'physicalShore', 'roadBankContactWalls', 'hasRoadBankContactWalls', 'roadBankContactFootings', 'hasRoadBankContactFootings']) delete p[field];
    p.visibleShore = shore.visibleShore(p, c.relief);
    assert.equal(hash(omit(p, ['bridges', 'groundLattice', 'hasGroundLattice', 'surfacePatches', 'physicalShore', 'roadBankContactWalls', 'hasRoadBankContactWalls', 'roadBankContactFootings', 'hasRoadBankContactFootings', 'visibleShore'])), hash(omit(original.profiles.find(q => q.zoneId === zoneId), ['bridges', 'groundLattice', 'hasGroundLattice', 'surfacePatches', 'physicalShore', 'roadBankContactWalls', 'hasRoadBankContactWalls', 'roadBankContactFootings', 'hasRoadBankContactFootings', 'visibleShore'])), 'Changed authored nonbridge owner data');
  }
  c.groundLatticeZones = c.groundLatticeZones.filter(id => !REBUILD.includes(id));
  const geometryHash = rebindNumericalSources(c, original);
  for (const p of c.profiles) if (!OWNERS.includes(p.zoneId)) assert.equal(hash(withoutBindings(p)), hash(withoutBindings(original.profiles.find(q => q.zoneId === p.zoneId))), 'Changed unrelated owner numerical values');
  c[MARKER_KEY] = {schema: MARKER, stage: 'prepared-for-native-export', originalSourceHash: original.sourceHash, originalGeometryHash: L.geometryHash(original), retainedEarthworksSHA256: recipe.bodySHA256, removed: actualBridges, rebuiltOwners: REBUILD, soilChanges, retainedInvariance, nativeMovementAccepted: false, nativeVisualAccepted: false};
  L.assertCatalog(c, {expectedZones: c.groundLatticeZones}); assert(refinement.verifyMarker(c));
  const topology = require('./lib/road-network-topology').audit(c, json('data/kromka/zone-graph.json'));
  assert.equal(topology.components.length, 1); assert.equal(topology.unpairedGates.length, 0);
  const routes = dryRoutes(c);
  const {sourceHash: old, ...body} = c; c.sourceHash = hash(body);
  const inputBytes = Buffer.from(JSON.stringify(c) + '\n');
  const groups = new Map();
  for (const zoneId of REBUILD) { const p = c.profiles.find(p => p.zoneId === zoneId), relief = p.sourceReliefResource || 'RealmOfAshes/GlobalMapRelief'; if (!groups.has(relief)) groups.set(relief, []); groups.get(relief).push(zoneId); }
  const requests = [];
  for (const [relief, ids] of groups) {
    const name = relief.replace(/[^a-z0-9]+/gi, '-').toLowerCase(), requestFile = path.join(WORK, 'requests', name + '.json'), exportFile = path.join(WORK, 'exports', name + '.json');
    const request = B.requestFor(inputBytes, ids), bytes = Buffer.from(JSON.stringify(request));
    assert.equal(request.geometryHash, geometryHash); externalWrite(requestFile, bytes);
    requests.push({reliefResource: relief, zoneIds: ids, requestFile, exportFile, requestSHA256: hash(bytes)});
  }
  for (const id of OWNERS) { const p = c.profiles.find(p => p.zoneId === id), file = p.locationId === p.zoneId ? 'data/zones/authored/' + p.zoneId + '.json' : 'data/locations/' + p.locationId + '.json'; originalBytes.set(file, read(file)); }
  originalBytes.set('data/kromka/zone-graph.json', read('data/kromka/zone-graph.json'));
  const backupFolder = path.join(WORK, 'before', original.sourceHash);
  for (const [file, bytes] of originalBytes) externalWrite(path.join(backupFolder, file), bytes);
  externalWrite(INPUT_FILE, inputBytes); externalWrite(ENGINEERING_FILE, format(engineering, originalBytes.get(ENGINEERING)));
  const plan = {schema: PREPARE_SCHEMA, originalSourceHash: original.sourceHash, originalGeometryHash: L.geometryHash(original), geometryHash, codeHash: L.codeHash(), inputSHA256: hash(inputBytes), engineeringSHA256: hash(fs.readFileSync(ENGINEERING_FILE)), backupFolder, sources: [...originalBytes].map(([file, bytes]) => ({file, sha256: hash(bytes)})), packets: [...packets.values()].map(row => ({file: row.file, sha256: row.bytesSHA256})), requests, soilChanges, retainedInvariance, refinementRecipes, routes, nativeMovementAccepted: false, nativeVisualAccepted: false};
  plan.bodySHA256 = hash(plan); externalWrite(PREPARE_FILE, JSON.stringify(plan, null, 2) + '\n');
  verifyPrepareSources(plan);
  console.log(JSON.stringify({prepared: true, liveFilesWritten: false, inputFile: INPUT_FILE, requests, rebuiltOwners: REBUILD, retainedValleyVertices: retainedInvariance[0].samples}));
  return plan;
}

function apply({write = false} = {}) {
  const plan = verifyPrepareSources(externalJSON(PREPARE_FILE));
  const L = require('../src/server/sector-ground-lattice'), B = require('./build-sector-ground-lattices'), R = require('./lib/sector-surface-refinements'), W = require('./lib/sector-wet-retained'), banks = require('./lib/sector-road-bank'), refinement = require('./refine-stvor-dam-shores');
  const original = externalJSON(path.join(plan.backupFolder, MAIN)), c = externalJSON(INPUT_FILE), engineering = externalJSON(ENGINEERING_FILE);
  assert.equal(c[MARKER_KEY].stage, 'prepared-for-native-export'); validateRecipe(engineering[RECIPE_KEY]);
  const nativeRows = [], exportBindings = [];
  for (const row of plan.requests) {
    const requestBytes = fs.readFileSync(row.requestFile), exportBytes = fs.readFileSync(row.exportFile);
    assert.equal(hash(requestBytes), row.requestSHA256);
    const request = JSON.parse(requestBytes); B.assertRequest(fs.readFileSync(INPUT_FILE), request);
    const cache = B.cacheFor(request, JSON.parse(exportBytes));
    for (const native of cache.zones) {
      assert(REBUILD.includes(native.zoneId) && !nativeRows.some(r => r.zoneId === native.zoneId), 'Unexpected/duplicate exported native owner');
      const p = c.profiles.find(p => p.zoneId === native.zoneId);
      assert(!p.hasGroundLattice && !p.surfacePatches?.length);
      p.groundLattice = native; p.hasGroundLattice = true;
      const recipe = engineering.surfaceRefinements.find(r => r.zone === p.zoneId);
      assert.equal(hash(recipe), plan.refinementRecipes.find(r => r.zoneId === p.zoneId).recipeSHA256);
      const patches = R.buildSurfacePatches(p, c.relief, recipe);
      assert(patches.validation.ok && (!recipe.bankBand || patches.serializedValidation?.ok), 'Real rebuilt surface refinement failed');
      p.surfacePatches = patches.cells;
      if (recipe.nativeWetContour) p.physicalShore = W.buildRetainedWetContour(p, c.relief).edges;
      if (p.roadBankWalls?.length) { p.roadBankContactWalls = banks.fitRoadBankContactWalls(p); p.hasRoadBankContactWalls = true; p.roadBankContactFootings = banks.buildRoadBankContactFootings(p); p.hasRoadBankContactFootings = true; }
      nativeRows.push({zoneId: p.zoneId, latticeVertexSHA256: hash(native.vertexBits), patches: p.surfacePatches.length, originalPatches: plan.refinementRecipes.find(r => r.zoneId === p.zoneId).originalPatchCount, physicalShore: p.physicalShore?.length || 0, nativeExported: true, nativeSceneBaked: false});
    }
    exportBindings.push({requestFile: row.requestFile, requestSHA256: hash(requestBytes), exportFile: row.exportFile, exportSHA256: hash(exportBytes)});
  }
  assert.deepEqual(nativeRows.map(row => row.zoneId).sort(), [...REBUILD].sort());
  c.groundLatticeZones = [...new Set([...c.groundLatticeZones, ...REBUILD])].sort();
  const geometryHash = rebindNumericalSources(c, original); assert.equal(geometryHash, plan.geometryHash);
  for (const p of c.profiles) if (!REBUILD.includes(p.zoneId)) {
    const old = original.profiles.find(q => q.zoneId === p.zoneId);
    assert.equal(hash(omit(withoutBindings(p), OWNERS.includes(p.zoneId) ? ['bridges'] : [])), hash(omit(withoutBindings(old), OWNERS.includes(p.zoneId) ? ['bridges'] : [])), 'Retained owner numeric data changed ' + p.zoneId);
  }
  assert.equal(hash(c.relief), hash(original.relief));
  for (const p of c.profiles) { const old = original.profiles.find(q => q.zoneId === p.zoneId); for (const field of ['foundations', 'roads', 'gates', 'corridors', 'navigation', 'placements', 'interactionApproaches', 'functionalPlacements', 'boundaryWallFootings']) assert.deepEqual(p[field], old[field], 'Changed existing numerical source ' + p.zoneId + ':' + field); }
  c[MARKER_KEY] = {...c[MARKER_KEY], stage: 'native-applied', nativeExports: exportBindings, rebuilt: nativeRows, nativeMovementAccepted: false, nativeVisualAccepted: false};
  L.assertCatalog(c, {expectedZones: c.groundLatticeZones});
  for (const id of REBUILD) assert.equal(c.profiles.find(p => p.zoneId === id).groundLattice.codeHash, plan.codeHash, 'New native owner is not bound to actual current export code');
  assert(refinement.verifyMarker(c));
  const routes = dryRoutes(c), topology = require('./lib/road-network-topology').audit(c, json('data/kromka/zone-graph.json'));
  assert.equal(topology.components.length, 1); assert.equal(topology.unpairedGates.length, 0);
  const {sourceHash: oldSource, ...body} = c; c.sourceHash = hash(body);
  const text = JSON.stringify(c) + '\n', outputs = new Map([[MAIN, text], [MIRROR, text], [ENGINEERING, fs.readFileSync(ENGINEERING_FILE).toString('utf8')]]);
  for (const id of OWNERS) {
    const p = c.profiles.find(p => p.zoneId === id), file = p.locationId === p.zoneId ? 'data/zones/authored/' + p.zoneId + '.json' : 'data/locations/' + p.locationId + '.json';
    const bytes = fs.readFileSync(path.join(plan.backupFolder, file)), definition = JSON.parse(bytes); definition.sectorSurfaceVersion = c.sourceHash; outputs.set(file, format(definition, bytes));
  }
  const finalFolder = path.join(WORK, 'final-candidate');
  for (const [file, bytes] of outputs) externalWrite(path.join(finalFolder, file), bytes);
  verifyPrepareSources(plan);
  for (const row of exportBindings) assert.equal(hash(fs.readFileSync(row.exportFile)), row.exportSHA256, 'Native export changed while applying');
  if (write) { for (const [file, bytes] of outputs) fs.writeFileSync(path.join(ROOT, file), bytes); assert(read(MAIN).equals(read(MIRROR))); }
  const report = {schema: MARKER, written: write, sourceHash: c.sourceHash, geometryHash, rebuilt: nativeRows, retainedValley: plan.retainedInvariance, analyticalSoilChanges: plan.soilChanges, routes, exports: exportBindings, nativeMovementAccepted: false, nativeVisualAccepted: false, files: [...outputs.keys()]};
  fs.writeFileSync(path.join(WORK, write ? 'publication.json' : 'apply-preview.json'), JSON.stringify(report, null, 2) + '\n');
  console.log(JSON.stringify(report)); return report;
}

function run(mode = 'prepare', options = {}) { assert(['prepare', 'apply'].includes(mode), 'Usage: node tools/remove-stvor-city-bridges.js prepare | apply [--write]'); return mode === 'prepare' ? prepare() : apply(options); }
if (require.main === module) { try { run(process.argv[2], {write: process.argv.includes('--write')}); } catch (error) { console.error(error.stack); process.exitCode = 1; } }
module.exports = {run, prepare, apply, retainedRecipe, applyRetainedEarthworks, validateRecipe, groundHash, assertSoilInvariant, measureSoilDelta, dryRoutes, OWNERS, REBUILD, BRIDGES, CUTS, RECIPE_KEY, MARKER_KEY};
