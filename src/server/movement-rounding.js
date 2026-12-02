'use strict';
// Preserve Number(value.toFixed(digits)) exactly. Away from decimal ties the
// rounded integer is unambiguous; near ties retain the JS decimal conversion,
// including its handling of binary representations such as 1.005.
function roundMovement(value, digits) {
  const factor = digits === 3 ? 1000 : 10000;
  if (typeof value !== 'number' || !Number.isFinite(value)) return Number(value.toFixed(digits));
  if (value === 0) return 0; // toFixed removes the sign of an actual -0.
  const scaled = Math.abs(value) * factor;
  if (scaled >= Number.MAX_SAFE_INTEGER / 2
    || Math.abs(scaled - Math.floor(scaled) - .5) <= scaled * Number.EPSILON * 2)
    return Number(value.toFixed(digits));
  const integer = Math.floor(scaled + .5);
  return (value < 0 ? -integer : integer) / factor;
}
module.exports = { roundMovement };
