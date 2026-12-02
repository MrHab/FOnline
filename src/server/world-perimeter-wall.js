'use strict';
const assert = require('node:assert/strict');
const { digest, verifyContour } = require('../../tools/lib/world-perimeter-plan');

function create(plan, graph) {
  const { contentSHA256, ...source } = plan;
  assert.equal(plan.schema, 'roa.worldPerimeterWall.v1');
  assert.equal(plan.closed, true);
  assert.equal(digest(source), contentSHA256, 'Stale outer wall plan');
  if (graph) verifyContour(plan, graph);
  const owners = new Map();
  for (const owner of plan.owners) {
    assert(!owners.has(owner.locationId));
    owners.set(owner.locationId, Object.freeze(owner.sections.map((s, i) => {
      for (const k of ['x', 'z', 'halfX', 'halfZ']) assert(Number.isFinite(s[k]));
      assert(s.halfX > 0 && s.halfZ > 0);
      return Object.freeze({ id: `world_perimeter:${s.edgeId}:${i}`, objectId: `world_perimeter:${s.edgeId}`,
        modelRef: 'world_perimeter_concrete', x: s.x, z: s.z, halfX: s.halfX, halfZ: s.halfZ, rotationY: 0 });
    })));
  }
  const empty = Object.freeze([]);
  return Object.freeze({ blockers: locationId => owners.get(locationId) || empty, contentSHA256 });
}
module.exports = { create };
