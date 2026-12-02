'use strict';

// The last accepted physical contents of non-restored local NPCs. This is a
// witness for explicit restart losses, never a second owner or spawn template.
const VERSION = 1, MAX_OWNERS = 65536, MAX_ROWS = 4096;
const object = value => value && typeof value === 'object' && !Array.isArray(value);
function identity(value) {
  if (typeof value !== 'string' || !value.length || value.length > 512)
    throw new TypeError('Invalid ephemeral item owner');
  return value;
}
function validateSnapshot(raw) {
  if (raw.version !== VERSION || !object(raw.owners) || Object.keys(raw.owners).length > MAX_OWNERS
    || !Number.isSafeInteger(raw.capturedAt) || raw.capturedAt < 0)
    throw new TypeError('Invalid ephemeral item snapshot');
}
function copyOwner(owner, runtimeDetached = false) {
  if (!object(owner) || !Array.isArray(owner.rows) || owner.rows.length > MAX_ROWS
    || !object(owner.runtimeRecords || {})) throw new TypeError('Invalid ephemeral item holdings');
  return {
    rows: structuredClone(owner.rows),
    runtimeRecords: runtimeDetached ? owner.runtimeRecords : structuredClone(owner.runtimeRecords || {}),
    inventoryAmmo: owner.inventoryAmmo === true
  };
}
function normalize(raw) {
  if (raw == null) return { version: VERSION, capturedAt: 0, owners: {} };
  validateSnapshot(raw);
  const owners = {};
  for (const [key, owner] of Object.entries(raw.owners)) {
    let ids;
    try { ids = JSON.parse(key); } catch { throw new TypeError('Invalid ephemeral item identity'); }
    if (!Array.isArray(ids) || ids.length !== 2 || !ids.every(id => identity(id)))
      throw new TypeError('Invalid ephemeral item holdings');
    Object.defineProperty(owners, key, { enumerable: true, value: copyOwner(owner) });
  }
  return { version: VERSION, capturedAt: raw.capturedAt, owners };
}
function actorContents(actor) {
  // Unprepared loot can be a future reward template. Only a prepared corpse
  // replaces its live inventory; a loot bag owns its transferred contents.
  const source = actor.dead && actor.corpseLootPrepared === true
    ? actor.loot || [] : Array.isArray(actor.inventory) ? actor.inventory : [];
  return { rows: source.filter(row => row?.id !== 'silver' && row?.id !== 'fists')
    .map(row => ({ id: row?.id || row?.itemId || '', qty: row?.qty })),
  runtimeRecords: structuredClone(actor.itemRuntimeRecords || {}), inventoryAmmo: true };
}
function snapshot(rooms, { custodyOf, now = Date.now() }) {
  const owners = {};
  for (const room of rooms.values()) for (const actor of room.enemies?.values() || []) {
    if (custodyOf(room, actor) !== 'ephemeral') continue;
    const contents = actorContents(actor);
    if (!contents.rows.length && !Object.keys(contents.runtimeRecords).length) continue;
    const key = JSON.stringify([identity(room.id), identity(actor.id)]);
    if (Object.hasOwn(owners, key)) throw new Error('Duplicate ephemeral item owner');
    // actorContents already detached runtime records. Clone the evidence rows
    // once, preserving raw values, and validate exactly as for a disk owner.
    // Generated identities do not need a JSON decode and a second owner pass.
    Object.defineProperty(owners, key, { enumerable: true, value: copyOwner(contents, true) });
  }
  const result = { version: VERSION, capturedAt: now, owners };
  validateSnapshot(result);
  return result;
}
module.exports = { VERSION, normalize, actorContents, snapshot };
