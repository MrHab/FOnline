'use strict';

const assert = require('node:assert/strict');
const { createLocationCollision } = require('../../src/server/location-collision');
const { locationObjectBlockers } = createLocationCollision();
const round = value => Number(value.toFixed(6));

// The road corridor is intentionally narrower and can have another centre.
// Measure the native terminal columns, not that old road authoring envelope.
function measureGateOpening(city, layout, direction) {
  const opening = layout.quarantinePerimeter.openings.find(row => row.direction === direction);
  assert(opening, `Missing quarantine opening: ${direction}`);
  const axis = opening.axis, normal = axis === 'x' ? 'z' : 'x';
  const plane = layout.quarantinePerimeter.halfExtent * (['north', 'east'].includes(direction) ? 1 : -1);
  const columns = layout.walls.flatMap(row => row.nativeModules || []).filter(row => row.role === 'column'
    && row.adjacentPanelIds.length === 1 && Math.abs(row.position[normal] - plane) < .001);
  function jamb(at, highFace) {
    const candidates = columns.filter(row => Math.abs(row.jointPosition[axis] - at) < .001);
    assert.equal(candidates.length, 1, `${direction}: unique native terminal column at ${at}`);
    const authored = city.objects.find(row => row.id === candidates[0].id);
    assert(authored, `${direction}: missing saved native column ${candidates[0].id}`);
    const parts = locationObjectBlockers(authored);
    assert(parts.length > 0 && parts.every(row => !row.round), `${direction}: measured rectangular native column bodies required`);
    const faces = parts.map(part => {
      const cos = Math.cos(part.rotationY || 0), sin = Math.sin(part.rotationY || 0);
      const extent = axis === 'x' ? Math.abs(cos) * part.halfX + Math.abs(sin) * part.halfZ
        : Math.abs(sin) * part.halfX + Math.abs(cos) * part.halfZ;
      return part[axis] + (highFace ? extent : -extent);
    });
    return { id: authored.id, innerFace: round(highFace ? Math.max(...faces) : Math.min(...faces)) };
  }
  const low = jamb(opening.from, true), high = jamb(opening.to, false);
  assert(high.innerFace > low.innerFace, `${direction}: native columns close the opening`);
  return { axis, min: low.innerFace, max: high.innerFace, width: round(high.innerFace - low.innerFace),
    center: round((low.innerFace + high.innerFace) / 2), jambs: [low, high] };
}

function syncGateTransitionBounds(source, layout) {
  const city = structuredClone(source), result = structuredClone(layout);
  assert.equal(city.id, 'sluiceCity');
  for (const gate of result.gates) {
    const measured = measureGateOpening(city, result, gate.direction);
    gate.transitionOpening = measured;
    const portal = city.cityPlan.gates.find(row => row.dir === gate.direction);
    assert(portal?.activationBounds, `${gate.direction}: existing activation depth required`);
    const bounds = portal.activationBounds;
    if (measured.axis === 'x') { bounds.minX = measured.min; bounds.maxX = measured.max; }
    else { bounds.minZ = measured.min; bounds.maxZ = measured.max; }
    portal.tx = round((bounds.minX + bounds.maxX) / 4 + city.map.width / 4 - .5);
    portal.tz = round((bounds.minZ + bounds.maxZ) / 4 + city.map.depth / 4 - .5);
  }
  return { city, layout: result };
}

module.exports = { measureGateOpening, syncGateTransitionBounds };
