'use strict';

// Player marks are an account balance. NPC wallets and legacy payloads still
// carry physical silver rows, so only an explicit numeric account field wins.
module.exports = function authoritativeQuantity(state, itemId) {
  const marks = state?.account?.marks;
  if (itemId === 'silver' && typeof marks === 'number' && Number.isFinite(marks))
    return Math.max(0, Math.floor(marks));
  return (state?.inventory || []).filter(row => row.id === itemId)
    .reduce((sum, row) => sum + Number(row.qty || 0), 0);
};
