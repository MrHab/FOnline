'use strict';
const assert = require('node:assert/strict');
const surface = require('../src/server/sector-surface');
const catalog = require('../data/kromka/sector-surfaces.json');

// Deliberately calculate the complete bank profile, without either dry-point
// rejection. This is the original authoritative nine-point water contract.
function reference(profile, x, z, radius = 0, field = catalog.relief) {
  if (!profile.waterIndices?.length && !profile.waterEdges?.length) return false;
  if (surface.bridgeAt(profile, x, z, radius)) return false;
  const wet = (px, pz) => {
    const water = surface.waterAt(profile, px, pz);
    return (water.inside || water.distance <= 0.00001)
      && surface.groundHeight(profile, field, px, pz, false, water) < water.height + .02 * profile.gain / 160;
  };
  if (wet(x, z)) return true;
  for (let i = 0; i < 8 && radius > 0; i++)
    if (wet(x + radius * Math.cos(i * Math.PI / 4), z + radius * Math.sin(i * Math.PI / 4))) return true;
  return false;
}

function run() {
  let queries = 0, wet = 0, dry = 0, bridges = 0;
  const check = (profile, x, z, radius) => {
    const expected = reference(profile, x, z, radius);
    assert.equal(surface.isWaterAt(profile, x, z, radius, catalog.relief), expected,
      `${profile.zoneId}: ${x},${z}, radius ${radius}`);
    queries++; expected ? wet++ : dry++;
  };
  for (const profile of catalog.profiles) {
    for (let ix = 0; ix <= 8; ix++) for (let iz = 0; iz <= 8; iz++) {
      const x = (ix / 8 - .5) * profile.width, z = (iz / 8 - .5) * profile.depth;
      for (const radius of [0, .48, 1.2]) check(profile, x, z, radius);
    }
    // Every authored edge: exact endpoints and both sides of the 10um contact
    // threshold, including points across 16m bucket boundaries.
    for (const edge of profile.waterEdges || []) {
      const dx = edge.b.x - edge.a.x, dz = edge.b.z - edge.a.z, length = Math.hypot(dx, dz) || 1;
      const x = (edge.a.x + edge.b.x) / 2, z = (edge.a.z + edge.b.z) / 2;
      for (const offset of [-.000010001, -.000009999, 0, .000009999, .000010001])
        check(profile, x - dz / length * offset, z + dx / length * offset, 0);
      check(profile, edge.a.x, edge.a.z, .48);
    }
    // The relaxed barycentric triangle threshold is intentionally retained.
    const vertices = profile.waterVertices || [], indices = profile.waterIndices || [];
    for (let i = 0; i < indices.length; i += 3) {
      const [a, b, c] = indices.slice(i, i + 3).map(id => vertices[id]);
      for (const u of [-1.00001e-7, -.99999e-7, 1 / 3]) {
        const v = (1 - u) / 2;
        check(profile, u * a.x + v * b.x + (1 - u - v) * c.x,
          u * a.z + v * b.z + (1 - u - v) * c.z, 0);
      }
    }
    for (const bridge of profile.bridges || []) {
      const points = bridge.points?.length ? bridge.points : [bridge.a, bridge.b];
      for (let i = 1; i < points.length; i++) {
        check(profile, (points[i - 1].x + points[i].x) / 2, (points[i - 1].z + points[i].z) / 2, .48);
        bridges++;
      }
    }
  }
  assert(wet > 0 && dry > 0 && bridges > 0);
  console.log(`Water query prefilter PASS: ${queries} exact comparisons in all ${catalog.profiles.length} sectors; ${wet} wet, ${dry} dry, ${bridges} bridge samples; shoreline contact and triangle tolerances preserved.`);
}
if (require.main === module) run();
module.exports = { reference };
