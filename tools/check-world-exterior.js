'use strict';

// Inspect saved Unity geometry. This does not run Unity or rebuild any assets.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const crypto = require('node:crypto');
const {readMesh} = require('./lib/unity-authored-mesh');
const root = path.resolve(__dirname, '..');
const read = file => fs.readFileSync(path.resolve(root, file), 'utf8').replace(/\r\n/g, '\n');
const json = file => JSON.parse(read(file));
const sha = file => crypto.createHash('sha256').update(fs.readFileSync(file)).digest('hex');
const scriptGuid = file => read(file + '.meta').match(/^guid: ([a-f0-9]+)$/m)?.[1];
const field = (text, name) => text.match(new RegExp('^  ' + name + ': (.+)$', 'm'))?.[1];
const refId = value => value?.match(/fileID: (-?\d+)/)?.[1];
const finite = value => typeof value === 'number' && Number.isFinite(value);
const tolerance = 0.001; // Canonical map points; accounts for saved Float32 XZ.

function parseScene(file) {
  const docs = new Map();
  for (const text of read(file).split(/^--- !u!/m).slice(1)) {
    const header = text.match(/^(\d+) &(-?\d+)/);
    if (header) docs.set(header[2], {id: header[2], type: Number(header[1]), text});
  }
  const transforms = new Map();
  for (const doc of docs.values()) if (doc.type === 4) {
    doc.go = refId(field(doc.text, 'm_GameObject'));
    doc.father = refId(field(doc.text, 'm_Father'));
    transforms.set(doc.go, doc);
  }
  const component = guid => [...docs.values()].filter(d => d.type === 114 &&
    field(d.text, 'm_Script')?.includes('guid: ' + guid));
  const descends = (go, ancestor) => {
    let transform = transforms.get(go), limit = docs.size;
    while (transform && limit-- > 0) {
      if (transform.go === ancestor) return true;
      transform = docs.get(transform.father);
    }
    return false;
  };
  const vector = value => Object.fromEntries([...String(value).matchAll(/([xyzw]): ([^,}]+)/g)]
    .map(m => [m[1], Number(m[2])]));
  const identityTo = (go, ancestor) => {
    let transform = transforms.get(go), limit = docs.size;
    while (transform && transform.go !== ancestor && limit-- > 0) {
      const p = vector(field(transform.text, 'm_LocalPosition'));
      const s = vector(field(transform.text, 'm_LocalScale'));
      const q = vector(field(transform.text, 'm_LocalRotation'));
      assert.deepEqual(p, {x: 0, y: 0, z: 0}, 'Exterior mesh has a translated frame');
      assert.deepEqual(s, {x: 1, y: 1, z: 1}, 'Exterior mesh has a scaled frame');
      assert(q.x === 0 && q.y === 0 && q.z === 0 && Math.abs(q.w) === 1,
        'Exterior mesh has a rotated frame');
      transform = docs.get(transform.father);
    }
    assert(transform?.go === ancestor, 'Exterior mesh is outside the authored map hierarchy');
  };
  return {docs, transforms, component, descends, identityTo};
}

function clip(polygon, axis, bound, keepAbove) {
  const out = [];
  for (let i = 0; i < polygon.length; i++) {
    const a = polygon[i], b = polygon[(i + 1) % polygon.length];
    const da = (a[axis] - bound) * (keepAbove ? 1 : -1);
    const db = (b[axis] - bound) * (keepAbove ? 1 : -1);
    if (da >= 0) out.push(a);
    if ((da < 0) !== (db < 0)) {
      const t = da / (da - db);
      out.push([a[0] + (b[0] - a[0]) * t, a[1] + (b[1] - a[1]) * t]);
    }
  }
  return out;
}

function strictlyInside(point, polygon) {
  let inside = false;
  for (let i = 0, j = polygon.length - 1; i < polygon.length; j = i++) {
    const a = polygon[j], b = polygon[i], dx = b[0] - a[0], dy = b[1] - a[1];
    const lengthSquared = dx * dx + dy * dy;
    const t = lengthSquared === 0 ? 0 : Math.max(0, Math.min(1,
      ((point[0] - a[0]) * dx + (point[1] - a[1]) * dy) / lengthSquared));
    if (Math.hypot(point[0] - a[0] - t * dx, point[1] - a[1] - t * dy) <= 1e-6) return false;
    if ((a[1] > point[1]) !== (b[1] > point[1]) &&
      point[0] < (b[0] - a[0]) * (point[1] - a[1]) / (b[1] - a[1]) + a[0]) inside = !inside;
  }
  return inside;
}

function mappedMesh(reference, label) {
  const mesh = readMesh(reference);
  assert(mesh.vertices.length >= 3 && mesh.indices.length >= 3, label + ' is empty');
  assert(mesh.indices.length % 3 === 0 && mesh.indices.every(i => Number.isInteger(i) && i >= 0 && i < mesh.vertices.length), label + ' has invalid indices');
  assert(mesh.vertices.every(v => v.length === 3 && v.every(finite)), label + ' has nonfinite vertices');
  return {label, vertices: mesh.vertices.map(v => [v[0] * 10 + 190, 150 - v[2] * 10, v[1]]), indices: mesh.indices};
}

function excludePrepared(mesh, cells) {
  for (let i = 0; i < mesh.indices.length; i += 3) {
    const tri = mesh.indices.slice(i, i + 3).map(j => mesh.vertices[j]);
    const minX = Math.min(...tri.map(v => v[0])), maxX = Math.max(...tri.map(v => v[0]));
    const minY = Math.min(...tri.map(v => v[1])), maxY = Math.max(...tri.map(v => v[1]));
    for (let y = Math.floor(minY / 20); y <= Math.floor(maxY / 20); y++) {
      for (let x = Math.floor(minX / 20); x <= Math.floor(maxX / 20); x++) {
        const cell = cells.get(x + ',' + y);
        if (!cell) continue;
        const loX = cell.mapMinX + tolerance, hiX = cell.mapMinX + 20 - tolerance;
        const loY = cell.mapMinY + tolerance, hiY = cell.mapMinY + 20 - tolerance;
        if (maxX <= loX || minX >= hiX || maxY <= loY || minY >= hiY) continue;
        let polygon = tri.map(v => [v[0], v[1]]);
        for (const [axis, bound, above] of [[0, loX, true], [0, hiX, false], [1, loY, true], [1, hiY, false]]) {
          polygon = clip(polygon, axis, bound, above);
          if (polygon.length < 3) break;
        }
        let area = 0;
        for (let n = 1; n + 1 < polygon.length; n++) {
          area += Math.abs((polygon[n][0] - polygon[0][0]) * (polygon[n + 1][1] - polygon[0][1]) -
            (polygon[n][1] - polygon[0][1]) * (polygon[n + 1][0] - polygon[0][0])) / 2;
        }
        assert(area < 1e-7, `${mesh.label} triangle ${i / 3} enters ${cell.zoneId}: overlap ${area} map points squared`);
      }
    }
  }
}

// Index query stations rather than the very large ground mesh. Each mesh is
// scanned once and only triangles near the two actual routes are sampled.
function heightsAt(mesh, queries) {
  const size = 4, buckets = new Map(), heights = new Array(queries.length).fill(null);
  queries.forEach((q, i) => {
    const key = Math.floor(q[0] / size) + ',' + Math.floor(q[1] / size);
    if (!buckets.has(key)) buckets.set(key, []);
    buckets.get(key).push(i);
  });
  for (let t = 0; t < mesh.indices.length; t += 3) {
    const [a, b, c] = mesh.indices.slice(t, t + 3).map(i => mesh.vertices[i]);
    const minX = Math.min(a[0], b[0], c[0]), maxX = Math.max(a[0], b[0], c[0]);
    const minY = Math.min(a[1], b[1], c[1]), maxY = Math.max(a[1], b[1], c[1]);
    const den = (b[1] - c[1]) * (a[0] - c[0]) + (c[0] - b[0]) * (a[1] - c[1]);
    if (Math.abs(den) < 1e-12) continue;
    for (let y = Math.floor(minY / size); y <= Math.floor(maxY / size); y++) {
      for (let x = Math.floor(minX / size); x <= Math.floor(maxX / size); x++) {
        for (const i of buckets.get(x + ',' + y) || []) {
          const q = queries[i];
          if (q[0] < minX - tolerance || q[0] > maxX + tolerance || q[1] < minY - tolerance || q[1] > maxY + tolerance) continue;
          const u = ((b[1] - c[1]) * (q[0] - c[0]) + (c[0] - b[0]) * (q[1] - c[1])) / den;
          const v = ((c[1] - a[1]) * (q[0] - c[0]) + (a[0] - c[0]) * (q[1] - c[1])) / den;
          if (u < -1e-6 || v < -1e-6 || u + v > 1 + 1e-6) continue;
          const h = u * a[2] + v * b[2] + (1 - u - v) * c[2];
          heights[i] = heights[i] === null ? h : Math.max(heights[i], h);
        }
      }
    }
  }
  return heights;
}

function main() {
  const args = process.argv.slice(2);
  assert(args.length === 0 || args.length === 2 && args[0] === '--before', 'Usage: node tools/check-world-exterior.js [--before protected-before.json]');
  const config = json('data/kromka/world-exterior-landscape.json');
  assert.equal(config.schema, 'roa.worldExteriorLandscape.v1');
  assert.equal(config.frame.mapPointsPerUnit, 10, 'Unsupported exterior coordinate frame');
  const profiles = json('data/kromka/sector-surfaces.json').profiles;
  assert.equal(profiles.length, 197);
  const cells = new Map(profiles.map(p => [p.mapMinX / 20 + ',' + p.mapMinY / 20, p]));
  assert.equal(cells.size, 197);
  const scene = parseScene('unity-client/Assets/Scenes/Kromka/KromkaGlobalMap.unity');
  const surfaces = scene.component(scriptGuid('unity-client/Assets/Scripts/World/RoaWorldExteriorSurface.cs'));
  const maps = scene.component(scriptGuid('unity-client/Assets/Scripts/World/RoaUnityGlobalMapScene.cs'));
  assert.equal(surfaces.length, 1, 'Expected one saved exterior component');
  assert.equal(maps.length, 1, 'Expected one saved authored map');
  const surface = surfaces[0], exteriorGo = refId(field(surface.text, 'm_GameObject'));
  const mapGo = refId(field(maps[0].text, 'm_GameObject'));
  assert.equal(field(scene.docs.get(exteriorGo).text, 'm_Name'), 'WorldExterior_AUTHORED');
  scene.identityTo(exteriorGo, mapGo);
  const visibleFilter = filter => [...scene.docs.values()].some(d => d.type === 23 &&
    field(d.text, 'm_GameObject') === field(filter.text, 'm_GameObject') && field(d.text, 'm_Enabled') === '1');
  const waterFilters = [...scene.docs.values()].filter(d => d.type === 33 &&
    scene.descends(refId(field(d.text, 'm_GameObject')), exteriorGo) &&
    field(scene.docs.get(refId(field(d.text, 'm_GameObject'))).text, 'm_Name') === 'Rivers through eroded ridge gaps');
  assert.equal(waterFilters.length, 1, 'Saved exterior water mesh filter is missing or duplicated');
  assert(visibleFilter(waterFilters[0]), 'Saved exterior water renderer is disabled or absent');
  scene.identityTo(refId(field(waterFilters[0].text, 'm_GameObject')), mapGo);
  const water = mappedMesh(field(waterFilters[0].text, 'm_Mesh'), 'Exterior water');
  excludePrepared(water, cells);
  assert(Array.isArray(config.waterJunctions) && config.waterJunctions.length > 0, 'Water junction coverage sources are missing');
  const waterQueries = [], junctions = [];
  for (const junction of config.waterJunctions) {
    assert(finite(junction.level) && Array.isArray(junction.points) && junction.points.length >= 3 &&
      junction.points.every(p => p.length === 2 && p.every(finite)), 'Invalid water junction ' + junction.id);
    const minX = Math.min(...junction.points.map(p => p[0])), maxX = Math.max(...junction.points.map(p => p[0]));
    const minY = Math.min(...junction.points.map(p => p[1])), maxY = Math.max(...junction.points.map(p => p[1]));
    const begin = waterQueries.length;
    for (let iy = Math.ceil(minY * 2); iy <= Math.floor(maxY * 2); iy++) {
      for (let ix = Math.ceil(minX * 2); ix <= Math.floor(maxX * 2); ix++) {
        const point = [ix / 2, iy / 2];
        if (strictlyInside(point, junction.points)) waterQueries.push({point, level: junction.level, junction: junction.id});
      }
    }
    assert(waterQueries.length > begin, 'Water junction has no interior half-point coverage stations: ' + junction.id);
    junctions.push({id: junction.id, level: junction.level, samples: waterQueries.length - begin});
  }
  // Keep explicit regressions for the dry triangle discovered between the
  // two southern ribbons; they must remain covered by an authored junction.
  for (const point of [[221, 280.5], [223, 280.5], [225, 280.5]]) {
    assert(waterQueries.some(q => q.point[0] === point[0] && q.point[1] === point[1]),
      'Southern confluence regression station leaves the authored junction: ' + point);
  }
  const waterHeights = heightsAt(water, waterQueries.map(q => q.point));
  let maximumWaterLevelError = 0;
  waterQueries.forEach((q, i) => {
    assert(waterHeights[i] !== null, `Saved water surface has a dry gap in ${q.junction} at ${q.point}`);
    const error = Math.abs(waterHeights[i] - q.level);
    maximumWaterLevelError = Math.max(maximumWaterLevelError, error);
    assert(error <= .002, `Saved junction water level differs in ${q.junction} at ${q.point}: ${error}`);
  });
  const variants = [];
  assert(Array.isArray(config.roads) && config.roads.length === 2 && new Set(config.roads.map(r => r.id)).size === 2, 'Expected two unique road continuations');
  for (const variant of ['Desktop', 'Mobile']) {
    const detail = refId(field(surface.text, variant + 'Detail'));
    assert(scene.docs.get(detail)?.type === 1 && scene.descends(detail, exteriorGo), variant + ' detail is missing');
    scene.identityTo(detail, mapGo);
    const groundReference = field(surface.text, variant + 'Mesh');
    const filters = [...scene.docs.values()].filter(d => d.type === 33 && scene.descends(refId(field(d.text, 'm_GameObject')), detail));
    const groundFilters = filters.filter(d => field(d.text, 'm_Mesh') === groundReference);
    assert.equal(groundFilters.length, 1, variant + ' ground component has no unique detail mesh filter');
    assert(visibleFilter(groundFilters[0]), variant + ' saved ground renderer is disabled or absent');
    scene.identityTo(refId(field(groundFilters[0].text, 'm_GameObject')), mapGo);
    const ground = mappedMesh(groundReference, variant + ' ground');
    const junctionGround = heightsAt(ground, waterQueries.map(q => q.point));
    let maximumJunctionGroundAboveWater = -Infinity;
    waterQueries.forEach((q, i) => {
      assert(junctionGround[i] !== null, `${variant} junction has no saved ground in ${q.junction} at ${q.point}`);
      const difference = junctionGround[i] - waterHeights[i];
      maximumJunctionGroundAboveWater = Math.max(maximumJunctionGroundAboveWater, difference);
      assert(difference <= .002, `${variant} ground emerges above junction water in ${q.junction} at ${q.point}: ${difference}`);
    });
    const roadFilters = filters.filter(d => field(scene.docs.get(refId(field(d.text, 'm_GameObject'))).text, 'm_Name') === 'Two accepted tract continuations');
    assert.equal(roadFilters.length, 1, variant + ' saved road renderer is missing or duplicated');
    assert(visibleFilter(roadFilters[0]), variant + ' saved road renderer is disabled or absent');
    scene.identityTo(refId(field(roadFilters[0].text, 'm_GameObject')), mapGo);
    const road = mappedMesh(field(roadFilters[0].text, 'm_Mesh'), variant + ' road');
    excludePrepared(ground, cells);
    excludePrepared(road, cells);
    const queries = [], routes = [];
    for (const route of config.roads) {
      assert(finite(route.halfWidth) && route.halfWidth > 0 && Array.isArray(route.points) && route.points.length >= 2, 'Invalid road source ' + route.id);
      assert(route.points.every(p => p.length === 2 && p.every(finite)), 'Nonfinite road source ' + route.id);
      const start = route.points[0];
      const connections = profiles.flatMap(p => p.roads.flatMap(r => [r.a, r.b].filter(Boolean).map(q => ({
        owner: p.zoneId, road: r.id,
        x: p.mapMinX + (q.x / p.width + .5) * 20,
        y: p.mapMinY + (.5 - q.z / p.depth) * 20
      })))).filter(p => Math.hypot(p.x - start[0], p.y - start[1]) < tolerance);
      assert(connections.length, route.id + ' does not join an authored sector road endpoint');
      const begin = queries.length;
      for (let s = 1; s < route.points.length; s++) {
        const a = route.points[s - 1], b = route.points[s];
        const length = Math.hypot(b[0] - a[0], b[1] - a[1]);
        assert(length > 0, route.id + ' has a zero-length segment');
        const count = Math.ceil(length / .5), nx = -(b[1] - a[1]) / length, ny = (b[0] - a[0]) / length;
        // Test the centre and both sides across 80% of the real road width.
        // Avoid exact miter vertices and the sector boundary by half a station.
        for (let j = 0; j < count; j++) {
          const t = (j + .5) / count;
          for (const side of [-.8, 0, .8]) queries.push([
            a[0] + (b[0] - a[0]) * t + nx * route.halfWidth * side,
            a[1] + (b[1] - a[1]) * t + ny * route.halfWidth * side
          ]);
        }
      }
      routes.push({id: route.id, samples: queries.length - begin, joins: connections});
    }
    const groundHeights = heightsAt(ground, queries), roadHeights = heightsAt(road, queries);
    let maximumRoadHeightError = 0;
    queries.forEach((q, i) => {
      assert(groundHeights[i] !== null, `${variant} route has no ground at ${q}`);
      assert(roadHeights[i] !== null, `${variant} road ribbon has a gap at ${q}`);
      const error = Math.abs(roadHeights[i] - groundHeights[i] - .002);
      maximumRoadHeightError = Math.max(maximumRoadHeightError, error);
      assert(error < .0005, `${variant} road does not follow its saved ground at ${q}: ${error}`);
    });
    variants.push({variant, groundVertices: ground.vertices.length, groundTriangles: ground.indices.length / 3,
      roadTriangles: road.indices.length / 3, routes, maximumRoadHeightError,
      waterJunctionGroundSamples: waterQueries.length, maximumJunctionGroundAboveWater});
  }
  let protectedFiles = null;
  if (args.length) {
    const before = JSON.parse(fs.readFileSync(path.resolve(args[1]), 'utf8'));
    const entries = Object.entries(before);
    assert.equal(entries.length, 792, 'Expected the complete 792-file protected snapshot');
    for (const [file, expected] of entries) {
      assert(/^[a-f0-9]{64}$/.test(expected), 'Invalid protected digest: ' + file);
      const absolute = path.resolve(root, file);
      assert(absolute.startsWith(root + path.sep), 'Protected path leaves repository: ' + file);
      assert.equal(sha(absolute), expected, 'Protected file changed: ' + file);
    }
    protectedFiles = entries.length;
  }
  console.log(JSON.stringify({passed: true, scope: 'saved exterior ground, road and junction water meshes; both detail variants',
    preparedCells: cells.size, exclusionToleranceMapPoints: tolerance, variants, protectedFiles,
    waterTriangles: water.indices.length / 3, junctions, maximumWaterLevelError,
    verificationGap: 'Does not replace native Unity rendering, camera picking, complete river topology or movement probes'}, null, 2));
}

if (require.main === module) {
  try { main(); } catch (error) { console.error('[WORLD EXTERIOR] FAIL: ' + error.message); process.exitCode = 1; }
}
