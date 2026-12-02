'use strict';

// This is a durable record of actual non-restored NPC wallets at the last
// commit, not another wallet. Restart destroys those actors. The same commit
// that records that explicit burn replaces this record with an empty snapshot.
const VERSION = 1;
function amount(value) {
  if (!Number.isSafeInteger(value) || value < 0) throw new TypeError('Invalid ephemeral cash quantity');
  return value;
}
function checked(total) {
  if (total > BigInt(Number.MAX_SAFE_INTEGER)) throw new RangeError('Ephemeral cash exceeds safe integer range');
  return Number(total);
}
function normalize(raw) {
  if (raw == null) return { version: VERSION, capturedAt: 0, wallets: {}, total: 0 };
  if (raw.version !== VERSION || !raw.wallets || typeof raw.wallets !== 'object' || Array.isArray(raw.wallets))
    throw new TypeError('Invalid ephemeral cash snapshot');
  const wallets = {};
  let total = 0n;
  for (const [key, value] of Object.entries(raw.wallets)) {
    let identity;
    try { identity = JSON.parse(key); } catch { throw new TypeError('Invalid ephemeral owner'); }
    if (!Array.isArray(identity) || identity.length !== 2
      || identity.some(id => typeof id !== 'string' || !id.length || id.length > 512))
      throw new TypeError('Invalid ephemeral owner');
    const current = amount(value);
    if (current > 0) { Object.defineProperty(wallets, key, { enumerable: true, value: current }); total += BigInt(current); }
  }
  const sum = checked(total);
  if (amount(raw.total) !== sum) throw new TypeError('Ephemeral cash snapshot total is inconsistent');
  return { version: VERSION, capturedAt: amount(raw.capturedAt), wallets, total: sum };
}
function snapshot(rooms, { custodyOf, marksOf, now = Date.now() }) {
  const wallets = {};
  let total = 0n;
  for (const room of rooms.values()) for (const actor of room.enemies?.values() || []) {
    if (custodyOf(room, actor) !== 'ephemeral') continue;
    if (!room.id || !actor.id) throw new TypeError('Missing ephemeral owner identity');
    const current = amount(marksOf(actor));
    if (current <= 0) continue;
    const key = JSON.stringify([room.id, actor.id]);
    if (Object.hasOwn(wallets, key)) throw new Error('Duplicate ephemeral owner');
    Object.defineProperty(wallets, key, { enumerable: true, value: current });
    total += BigInt(current);
  }
  return normalize({ version: VERSION, capturedAt: amount(now), wallets, total: checked(total) });
}
module.exports = { VERSION, normalize, snapshot };
