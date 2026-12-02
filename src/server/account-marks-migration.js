'use strict';

// The account balance and legacy character inventory are staged together.
// The caller persists both in one save transaction before the migration is
// considered complete. A failed write restores the live account and player.
function migrateAccountMarks(player, account, options = {}) {
  if (!player || !account) return false;
  if (player.marksOnAccount === true) return true;
  const { inventoryQty, inventorySetRows, persist, onError } = options;
  if (typeof inventoryQty !== 'function' || typeof inventorySetRows !== 'function' || typeof persist !== 'function') {
    throw new TypeError('inventoryQty, inventorySetRows and persist are required');
  }
  const legacy = inventoryQty(player.inventory || [], 'silver');
  const previousMarks = account.marks || 0;
  const previousInventory = player.inventory;
  const hadFlag = Object.hasOwn(player, 'marksOnAccount');
  const previousFlag = player.marksOnAccount;
  const maxMarks = Math.max(0, Number(options.maxMarks) || 0);
  const total = previousMarks + legacy;
  if (![legacy, previousMarks, maxMarks, total].every(value => Number.isSafeInteger(value) && value >= 0))
    throw new TypeError('Account marks migration requires safe integer balances');
  const nextMarks = Math.min(maxMarks, total), overflow = total - nextMarks;
  // The caller stages a real shelf/reserve in the same durable intent. Without
  // that owner, refusing before mutation is safer than clipping existing money.
  if (overflow > 0 && typeof options.reserveOverflow !== 'function') return false;
  const nextInventory = inventorySetRows(player.inventory || [], 'silver', nextMarks);
  let rollbackOverflow = null;
  if (overflow > 0) {
    rollbackOverflow = options.reserveOverflow(overflow);
    if (typeof rollbackOverflow !== 'function')
      throw new TypeError('reserveOverflow must return a rollback function');
  }
  account.marks = nextMarks;
  player.inventory = nextInventory;
  player.marksOnAccount = true;
  if (legacy <= 0 && overflow <= 0) return true;

  let saved = false;
  try {
    saved = persist(player) === true;
  } catch (error) {
    if (typeof onError === 'function') {
      try { onError(error); } catch (_) { /* reporting cannot prevent rollback */ }
    }
  }
  if (saved) return true;
  try { if (rollbackOverflow) rollbackOverflow(); }
  finally {
    account.marks = previousMarks;
    player.inventory = previousInventory;
    if (hadFlag) player.marksOnAccount = previousFlag;
    else delete player.marksOnAccount;
  }
  return false;
}

module.exports = { migrateAccountMarks };
