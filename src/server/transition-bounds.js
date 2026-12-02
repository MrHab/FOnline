'use strict';

function validBounds(b) {
  return b && ['minX', 'maxX', 'minZ', 'maxZ'].every(k => Number.isFinite(b[k]))
    && (b.yawDegrees === undefined || Number.isFinite(b.yawDegrees))
    && b.maxX > b.minX && b.maxZ > b.minZ;
}

// Movement packets can trail behind the client along the crossing direction.
// Never extend that tolerance sideways into the solid gate jambs.
function containsBounds(b, p, direction, depthSlack = 0) {
  if (!validBounds(b) || !Number.isFinite(p.x) || !Number.isFinite(p.z)) return false;
  const xSlack = direction === 'east' || direction === 'west' ? depthSlack : 0;
  const zSlack = direction === 'north' || direction === 'south' ? depthSlack : 0;
  if (b.yawDegrees) {
    // Undo the Unity Y rotation around the doorway centre before testing its local extents.
    const yaw = b.yawDegrees * Math.PI / 180;
    const cos = Math.cos(yaw), sin = Math.sin(yaw);
    const dx = p.x - (b.minX + b.maxX) / 2, dz = p.z - (b.minZ + b.maxZ) / 2;
    const localX = cos * dx - sin * dz, localZ = sin * dx + cos * dz;
    return Math.abs(localX) <= (b.maxX - b.minX) / 2 + xSlack + 1e-9
      && Math.abs(localZ) <= (b.maxZ - b.minZ) / 2 + zSlack + 1e-9;
  }
  return p.x >= b.minX - xSlack && p.x <= b.maxX + xSlack
    && p.z >= b.minZ - zSlack && p.z <= b.maxZ + zSlack;
}

module.exports = { validBounds, containsBounds };
