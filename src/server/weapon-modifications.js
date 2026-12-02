'use strict';

function sanitizePaidCosts(input = {}) {
  if (!input || typeof input !== 'object' || Array.isArray(input)) throw new TypeError('Invalid weapon modification paid costs');
  const output = {};
  for (const [id, cost] of Object.entries(input)) {
    if (!/^[a-zA-Z0-9_-]{1,96}$/.test(id) || !cost || typeof cost !== 'object' || Array.isArray(cost))
      throw new TypeError('Invalid weapon modification paid cost identity');
    const row = {};
    for (const [material, qty] of Object.entries(cost)) {
      if (!/^[a-zA-Z0-9_-]{1,96}$/.test(material) || material === 'silver' || !Number.isSafeInteger(qty) || qty <= 0)
        throw new TypeError('Invalid weapon modification paid material');
      row[material] = qty;
    }
    output[id] = row;
  }
  return output;
}

function createWeaponModifications(catalog, items = []) {
  const modifications = new Map(catalog.modifications.map(row => [row.id, row]));
  const profiles = new Map(catalog.weapons.map(row => [row.id, row]));
  const itemIndex = new Map(items.map(row => [row.id, row]));
  const profileFor = id => {
    const visited = new Set();
    while (id && !visited.has(id)) {
      if (profiles.has(id)) return profiles.get(id);
      visited.add(id);
      id = itemIndex.get(id)?.variantOf;
    }
    return null;
  };
  const compatible = (modId, weaponId) => {
    const mod = modifications.get(modId);
    const profile = profileFor(weaponId);
    return !!mod && !!profile?.placements?.[modId]
      && (profile.slots[mod.slot] || []).includes(modId);
  };
  const sanitize = (input = {}, weaponId) => {
    const output = {};
    for (const slot of catalog.slots.map(row => row.id)) {
      const id = typeof input?.[slot] === 'string' ? input[slot] : '';
      if (modifications.get(id)?.slot === slot && compatible(id, weaponId)) output[slot] = id;
    }
    return output;
  };
  const migrate = (input = {}, weaponId, options = {}) => {
    const mods = sanitize(input, weaponId);
    const refund = {}, retained = {}, refunded = new Set();
    const supplied = Object.hasOwn(options, 'paidCosts'), paidCosts = supplied ? sanitizePaidCosts(options.paidCosts) : {};
    for (const [slot, id] of Object.entries(input || {})) {
      if (mods[slot] === id) { if (paidCosts[id]) retained[id] = paidCosts[id]; continue; }
      const legacy = catalog.legacy?.[id];
      const replacement = legacy?.replacement;
      if (replacement && modifications.get(replacement)?.slot === slot && compatible(replacement, weaponId)) {
        mods[slot] = replacement;
        if (paidCosts[id]) retained[replacement] = paidCosts[id];
        continue;
      }
      if (refunded.has(id)) continue;
      refunded.add(id);
      const cost = paidCosts[id] || legacy?.cost || modifications.get(id)?.cost || {};
      for (const [material, qty] of Object.entries(cost)) {
        if (!Number.isSafeInteger(qty) || qty < 0 || !Number.isSafeInteger((refund[material] || 0) + qty))
          throw new TypeError('Invalid weapon modification refund material');
        refund[material] = (refund[material] || 0) + qty;
      }
    }
    return { mods, refund, ...(supplied ? { paidCosts: retained } : {}) };
  };
  return { catalog, modifications, profiles, profileFor, compatible, sanitize, migrate };
}

module.exports = { createWeaponModifications, sanitizePaidCosts };
