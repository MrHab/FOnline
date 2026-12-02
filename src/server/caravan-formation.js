'use strict';

function caravanLeader(actors, groupId) {
  if (!groupId) return null;
  const alive = [...actors].filter(actor => actor && !actor.dead && actor.ecologyGroupId === groupId);
  return alive.find(actor => actor.ecologyCaravanMerchant === true)
    || alive.sort((a, b) => String(a.ecologyMemberId || a.id)
      .localeCompare(String(b.ecologyMemberId || b.id)))[0] || null;
}

module.exports = { caravanLeader };
