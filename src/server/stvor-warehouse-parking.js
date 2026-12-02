'use strict';
const plan = require('../../data/kromka/stvor-warehouse-parking.json');
function apply(locationId, x, z, base) {
  if (locationId !== plan.locationId) return base;
  const g = plan.grading, d = Math.abs(z - g.centerZ);
  if (x < g.minX || x > g.endX + g.endBlend || d >= g.halfWidth + g.blend) return base;
  const clamp = v => Math.max(0, Math.min(1, v));
  const edge = clamp((d - g.halfWidth) / g.blend);
  const along = clamp((x - g.endX) / g.endBlend);
  const weight = (1 - edge * edge * (3 - 2 * edge)) * (1 - along * along * (3 - 2 * along));
  const target = g.startY + (g.endY - g.startY) * clamp((x - g.riseStartX) / (g.endX - g.riseStartX));
  return base + (target - base) * weight;
}
module.exports = { apply, plan };
