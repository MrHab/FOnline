'use strict';

// Compare the actual indexed terrain (or saved Unity MeshCollider rays) with
// the immutable pre-edit MeshCollider oracle, using Unity's sampling layout.
const fs = require('node:fs');
const assert = require('node:assert/strict');
const M = require('../src/server/sector-mesh-patches');
const L = require('../src/server/sector-ground-lattice');
const F = Math.fround;
const LANES = [-2.5, 0, 2.5];
const ROADS = [['z_14_10', 'gate_west'], ['z_14_09', 'gate_south'], ['z_14_09', 'gate_east']];
const LONGITUDINAL_ALLOWANCE = .002;
const CROSS_FALL_LIMIT = .06;
const CROSS_FALL_FLOAT_TOLERANCE = .00005;
const read = path => JSON.parse(fs.readFileSync(path, 'utf8'));

function matchingRow(rows, zoneId, roadId) {
  const matches = rows.filter(r => r.zoneId === zoneId && r.roadId === roadId);
  assert.equal(matches.length, 1, `Exactly one MC oracle required: ${zoneId}/${roadId}`);
  assert(Array.isArray(matches[0].actualColliderSamples));
  return matches[0];
}

function checkRoad(profile, road, before, after) {
  assert(profile.groundLattice && profile.hasGroundLattice, `Actual Native lattice required: ${profile.zoneId}`);
  const points = road.points?.length > 1 ? road.points : [road.a, road.b];
  assert(points.length > 1 && points.every(Boolean), 'Road sampling geometry missing');
  const stations = new Map(), laneReports = [], failures = [];
  let cursor = 0, maximumBefore = 0, maximumAfter = 0, peak = null;
  if (after) assert.equal(after.actualColliderSamples.length, before.actualColliderSamples.length, 'After MC sample count changed');
  for (const lane of LANES) {
    let laneBefore = 0, laneAfter = 0, count = 0;
    for (let segment = 1; segment < points.length; segment++) {
      const a = { x: F(points[segment - 1].x), z: F(points[segment - 1].z) };
      const b = { x: F(points[segment].x), z: F(points[segment].z) };
      const dx = F(b.x - a.x), dz = F(b.z - a.z);
      const run = F(Math.sqrt(F(F(dx * dx) + F(dz * dz))));
      if (run < 1e-6) continue;
      const ux = F(dx / run), uz = F(dz / run), n = Math.ceil(F(run / .25));
      const step = F(run / n);
      // C# resets last at every authored segment and every clipped sample.
      let previous = null;
      for (let k = 0; k <= n; k++) {
        const t = F(k / n);
        const x = F(F(a.x + F(dx * t)) + F(-uz * lane));
        const z = F(F(a.z + F(dz * t)) + F(ux * lane));
        if (Math.abs(x) > F(profile.width / 2 - .02) || Math.abs(z) > F(profile.depth / 2 - .02)) {
          previous = null;
          continue;
        }
        const old = before.actualColliderSamples[cursor];
        assert(old?.length === 3 && old.every(Number.isFinite), `Invalid original MC sample ${cursor}`);
        assert(Math.hypot(old[0] - x, old[1] - z) < .0001, `Original MC sampling layout changed at ${road.id}/${cursor}`);
        let height;
        if (after) {
          const next = after.actualColliderSamples[cursor];
          assert(next?.length === 3 && next.every(Number.isFinite), `Invalid after MC sample ${cursor}`);
          assert(Math.hypot(next[0] - old[0], next[1] - old[1]) < .0001, `After MC sampling layout changed at ${road.id}/${cursor}`);
          height = next[2];
        } else {
          const hit = M.sample(profile, old[0], old[1], (ix, iz) => L.regularVertex(profile, ix, iz));
          assert(hit && Number.isFinite(hit.height), `Actual Native triangle missing: ${road.id}/${cursor}`);
          height = hit.height;
        }
        const current = { index: cursor++, x: old[0], z: old[1], before: old[2], after: height };
        const key = `${segment}/${k}`;
        if (!stations.has(key)) stations.set(key, new Map());
        stations.get(key).set(lane, current);
        if (previous) {
          const oldGrade = Math.abs(current.before - previous.before) / step;
          const newGrade = Math.abs(current.after - previous.after) / step;
          laneBefore = Math.max(laneBefore, oldGrade);
          laneAfter = Math.max(laneAfter, newGrade);
          if (newGrade > maximumAfter) {
            maximumAfter = newGrade;
            peak = { lane, segment, k, fromIndex: previous.index, toIndex: current.index, x: current.x, z: current.z, grade: newGrade };
          }
          maximumBefore = Math.max(maximumBefore, oldGrade);
          count++;
        }
        previous = current;
      }
    }
    laneReports.push({ lane, segmentsSampled: count, maximumBefore: laneBefore, maximumAfter: laneAfter });
  }
  assert.equal(cursor, before.actualColliderSamples.length, `Unused original MC samples: ${road.id}`);
  assert(cursor > 100, `Insufficient actual samples: ${road.id}`);
  assert(Number.isFinite(before.maximumActualColliderGrade), 'Original MC grade receipt missing');
  assert(Math.abs(maximumBefore - before.maximumActualColliderGrade) <= .000002,
    `Original MC grade receipt/layout mismatch: ${road.id} ${maximumBefore} != ${before.maximumActualColliderGrade}`);
  if (maximumAfter > maximumBefore + LONGITUDINAL_ALLOWANCE) failures.push('longitudinal grade exceeds original + .002');
  let crossfallBefore = 0, crossfallAfter = 0, crossfallPeak = null, pairs = 0;
  for (const [station, lanes] of stations) for (const [left, right] of [[-2.5, 0], [0, 2.5]]) {
    const a = lanes.get(left), b = lanes.get(right);
    if (!a || !b) continue;
    crossfallBefore = Math.max(crossfallBefore, Math.abs(b.before - a.before) / 2.5);
    const grade = Math.abs(b.after - a.after) / 2.5;
    if (grade > crossfallAfter) {
      crossfallAfter = grade;
      crossfallPeak = { station, lanes: [left, right], indices: [a.index, b.index], grade };
    }
    pairs++;
  }
  const crossfallEnforced = profile.zoneId === 'z_14_09' && ['gate_south', 'gate_east'].includes(road.id);
  if (crossfallEnforced && crossfallAfter > CROSS_FALL_LIMIT + CROSS_FALL_FLOAT_TOLERANCE) failures.push('crossfall exceeds 6% + Float32 tolerance .00005');
  return { zoneId: profile.zoneId, roadId: road.id, samples: cursor, lanes: laneReports,
    maximumBefore, maximumAfter, longitudinalLimit: maximumBefore + LONGITUDINAL_ALLOWANCE, peak,
    crossfallBefore, crossfallAfter, crossfallPairs: pairs, crossfallEnforced,
    crossfallLimit: crossfallEnforced ? CROSS_FALL_LIMIT + CROSS_FALL_FLOAT_TOLERANCE : null, crossfallPeak, failures };
}

function main() {
  const input = process.env.ROA_SURFACE_INPUT || 'data/kromka/sector-surfaces.json';
  const beforePath = process.env.ROA_EAST_RAIL_BEFORE_MC || process.argv[2];
  assert(beforePath, 'Provide original MC oracle with ROA_EAST_RAIL_BEFORE_MC or the first path argument');
  const afterPath = process.env.ROA_EAST_RAIL_AFTER_MC;
  const catalog = read(input), before = read(beforePath), after = afterPath ? read(afterPath) : null;
  assert(Array.isArray(before) && (!after || Array.isArray(after)), 'MC oracle must be an array');
  const roads = ROADS.map(([zoneId, roadId]) => {
    const profile = catalog.profiles.find(p => p.zoneId === zoneId);
    assert(profile, `Profile missing: ${zoneId}`);
    const road = profile.roads.find(r => r.id === roadId);
    assert(road, `Road missing: ${zoneId}/${roadId}`);
    return checkRoad(profile, road, matchingRow(before, zoneId, roadId), after && matchingRow(after, zoneId, roadId));
  });
  const passed = roads.every(r => r.failures.length === 0);
  console.log(JSON.stringify({ status: passed ? 'PASS' : 'FAIL', mode: after ? 'saved-unity-mesh-collider' : 'actual-export-indexed-native',
    surfaceInput: input, originalColliderInput: beforePath, ...(afterPath ? { afterColliderInput: afterPath } : {}),
    longitudinalAllowance: LONGITUDINAL_ALLOWANCE, crossfallFloatTolerance: CROSS_FALL_FLOAT_TOLERANCE,
    roads, vehicleEngineeringAccepted: false }));
  if (!passed) process.exitCode = 1;
}

if (require.main === module) {
  try { main(); } catch (error) { console.error(error.stack || error.message); process.exitCode = 1; }
}
module.exports = { checkRoad };
