'use strict';

const assert = require('node:assert/strict');
const { createHash } = require('node:crypto');
const { canonicalObject, digest: canonicalDigest } = require('./sector-authored-road-bypass');
const { gradeRoad } = require('./sector-grading');
const { attachObstacles } = require('./sector-obstacles');

const digest = value => createHash('sha256').update(JSON.stringify(value)).digest('hex');

function applyGateWestBenches(profile, field, recipe, definition, nativeBounds) {
  const key = 'z_11_07/gate_west';
  assert(profile.zoneId === 'z_11_07' && recipe.zone === profile.zoneId && recipe.road === 'gate_west', `Wrong road bench owner ${key}`);
  assert(profile.width === 320 && profile.depth === 320 && recipe.targetGrade === .18
    && recipe.halfWidth === 4 && recipe.blend === 4 && recipe.boundaryMargin === 14, `Invalid road bench dimensions ${key}`);
  const roads = profile.roads.filter(road => road.id === recipe.road);
  const corridors = profile.corridors.filter(corridor => corridor.id === `${profile.zoneId}_${recipe.road}`);
  assert(roads.length === 1 && corridors.length === 1, `Missing unique road or corridor ${key}`);
  const [road] = roads;
  assert(road.type === 'track' && road.halfWidth === 2.5 && !road.blocked, `Invalid road bench track ${key}`);
  assert.equal(digest(road), recipe.sourceRoadSHA256, `Road points changed ${key}`);
  assert.equal(canonicalDigest(definition.objects.map(canonicalObject).sort((a, b) => a.id.localeCompare(b.id))), recipe.sourceObjectTRSSHA256, `Source object poses changed ${key}`);
  assert.equal(digest(nativeBounds), recipe.nativeBoundsSHA256, `Native object bounds changed ${key}`);
  const route = recipe.route.map(([x, z]) => ({ x, z }));
  assert.deepEqual(route, road.points, `Road bench must preserve the complete actual route ${key}`);
  assert.deepEqual(route[0], road.a, `Road start changed ${key}`);
  assert.deepEqual(route.at(-1), road.b, `Road end changed ${key}`);

  const benches = [[recipe.finiteBench, 'gate_west_contained_landscape_ramp', 226, 354, .09]];
  if (recipe.earlyFiniteBench) benches.push([recipe.earlyFiniteBench, 'gate_west_early_landscape_ramp', 106, 143, recipe.targetGrade]);
  const added = [];
  for (const [bench, id, first, last, centreGrade] of benches) {
    assert(bench?.schema === 'roa.containedRoadPavementBench.v1' && bench.formationId === id
      && bench.firstSourcePointIndex === first && bench.lastSourcePointIndex === last
      && last < route.length - 1 && bench.centreGrade === centreGrade, `Invalid finite road bench source ${key}/${id}`);
    assert.equal(digest(corridors[0]), bench.existingCorridorSHA256, `Source corridor changed ${key}/${id}`);
    const installed = profile.foundations.filter(foundation => foundation.id === id);
    if (installed.length) {
      assert(installed.length === 1 && digest(installed[0]) === bench.expectedFoundationSHA256, `Installed road bench differs ${key}/${id}`);
      continue;
    }

    const points = route.slice(first, last + 1);
    const benchRoad = { ...road, id, a: points[0], b: points.at(-1), points };
    attachObstacles(profile, definition, field);
    const centreline = gradeRoad(profile, field, benchRoad, centreGrade, 0, true, 0, true).points;
    const left = [], right = [];
    for (let i = 0; i < centreline.length; i++) {
      const point = centreline[i], previous = centreline[Math.max(0, i - 1)], next = centreline[Math.min(centreline.length - 1, i + 1)];
      const dx = next.x - previous.x, dz = next.z - previous.z, run = Math.hypot(dx, dz);
      assert(run > 0, `Degenerate finite road bench ${key}/${id}`);
      if (i > 0) {
        const segmentLength = Math.hypot(point.x - previous.x, point.z - previous.z);
        assert(Math.abs(point.h - previous.h) <= centreGrade * segmentLength + 1e-7, `Bench missed its design grade ${key}/${id}`);
      }
      left.push({ x: point.x - dz / run * recipe.halfWidth, z: point.z + dx / run * recipe.halfWidth });
      right.push({ x: point.x + dz / run * recipe.halfWidth, z: point.z - dx / run * recipe.halfWidth });
    }
    const foundation = {
      id, shape: 'polygon', points: [...left, ...right.toReversed()], levelPoints: centreline,
      height: centreline[0].h, blend: recipe.blend, afterRoads: true, dryApproachPavementSubbase: true,
    };
    assert(foundation.points.every(point =>
      Math.abs(point.x) + foundation.blend <= profile.width / 2 - recipe.boundaryMargin
      && Math.abs(point.z) + foundation.blend <= profile.depth / 2 - recipe.boundaryMargin), `Bench reaches sector boundary ${key}/${id}`);
    assert.equal(digest(foundation), bench.expectedFoundationSHA256, `Bench design changed ${key}/${id}`);
    added.push(foundation);
  }
  profile.foundations.push(...added);
}

module.exports = { applyGateWestBenches };
