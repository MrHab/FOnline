'use strict';

function sanitizeQuickbarSlots(slots = [], state = {}, options = {}) {
  if (!Array.isArray(slots)) return [];
  const allowed = new Set([
    ...Object.keys(state.inventory || {}),
    ...Object.values(state.equipment || {}).filter(Boolean)
  ].map(String));
  const records = new Map((Array.isArray(state.artifactRecords) ? state.artifactRecords : [])
    .filter(record => record && typeof record === 'object' && typeof record.id === 'string')
    .map(record => [record.id, record]));
  const sanitize = itemId => {
    const id = String(itemId || '').trim();
    if (!id) return null;
    const artifact = records.get(id);
    if (artifact) return artifact.stabilized === true && artifact.hot !== true
      && options.artifactItems?.has(String(artifact.itemId || ''))
      ? id : null;
    if (options.artifactItems?.has(id)) {
      // Older bars stored the artifact kind instead of its owned instance.
      // Prefer the instance actually worn; never guess among multiple bag copies.
      const candidates = [...records.values()].filter(row => row.itemId === id && row.stabilized === true && row.hot !== true);
      const worn = candidates.filter(row => Array.isArray(state.artifactSlots) && state.artifactSlots.includes(row.id));
      return worn.length === 1 ? worn[0].id : candidates.length === 1 ? candidates[0].id : null;
    }
    if (!allowed.has(id)) return null;
    const base = options.baseItemId(id);
    return base && options.itemIds.has(base) ? id : null;
  };
  const migrated = slots.slice(0, 6).map(sanitize);
  for (const itemId of slots.slice(6)) {
    const empty = migrated.findIndex(value => !value);
    if (empty < 0) break;
    const valid = sanitize(itemId);
    if (valid) migrated[empty] = valid;
  }
  return migrated;
}

module.exports = { sanitizeQuickbarSlots };
