'use strict';

const flows = require('./world-item-flows');

// Projection is a counter bridge, not another owner of physical goods. A SKU
// with missing provenance stays pending at its last accepted exact head. It
// cannot disappear silently or influence automatic pricing while unresolved.
function plan({ source, head, catalogIds }) {
  const projected = flows.deltaProjection(source, head);
  const accepted = new Set(catalogIds), ready = new Set(), blockers = {};
  const byItem = { ...(head?.byItem || {}) };
  for (const [id, row] of Object.entries(projected.head.byItem)) {
    const reason = !accepted.has(id) ? 'unknown-world-item'
      : source?.unresolvedItems?.[id];
    if (reason) { blockers[id] = String(reason); continue; }
    ready.add(id); byItem[id] = row;
  }
  for (const [id, reason] of Object.entries(source?.unresolvedItems || {}))
    blockers[id] = String(reason);
  const input = {};
  for (const [field, rows] of Object.entries(projected.input)) {
    const approved = rows.filter(row => ready.has(row.id));
    if (approved.length) input[field] = approved;
  }
  return { input, head: { version: projected.head.version, epoch: projected.head.epoch, byItem },
    blockers, remainder: projected.remainder };
}

module.exports = { plan };
