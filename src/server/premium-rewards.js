'use strict';

const crypto = require('node:crypto');
const MAX = Number.MAX_SAFE_INTEGER;
const EXCLUSION_FLAGS = Object.freeze(['questItem', 'isQuestItem', 'storyItem', 'storyKey', 'unique', 'uniqueItem', 'nonEconomic']);
const EXCLUSION_KINDS = Object.freeze(['quest', 'story', 'key']);
function fraction(value, name, minimum = 0, maximum = 1) {
  if (typeof value !== 'number' || !Number.isFinite(value) || value < minimum || value > maximum)
    throw new RangeError(`Invalid premium reward ${name}`);
  return value;
}
const multiplier = value => value === undefined ? 1 : fraction(value, 'multiplier', 1, 1.5);
const unitFraction = (value, name) => fraction(value === undefined ? 1 : value, name);
function seedPart(value, name, maximum = 256) {
  if (typeof value !== 'string' || !value || value.length > maximum || /[\u0000-\u001f\u007f]/u.test(value))
    throw new TypeError(`Premium reward requires trusted ${name}`);
  return value;
}
function seed(context) {
  return [seedPart(context.eventId, 'event ID'), seedPart(context.ownerId, 'owner ID'),
    seedPart(context.namespace, 'namespace', 96), seedPart(context.itemId, 'item ID', 128)];
}
function roll(context) {
  const bytes = crypto.createHash('sha256').update(JSON.stringify(['premium-rewards-v1', ...seed(context)])).digest();
  return bytes.readUIntBE(0, 6) / 281474976710656;
}
function random(context) {
  const parts = seed(context); let cursor = 0;
  return () => crypto.createHash('sha256').update(JSON.stringify(['premium-rewards-v1', ...parts, cursor++]))
    .digest().readUIntBE(0, 6) / 281474976710656;
}
function roundedQuantity(expectedQty, context) {
  fraction(expectedQty, 'quantity', 0, MAX); seed(context);
  const whole = Math.floor(expectedQty), rest = expectedQty - whole;
  const value = whole + (rest > 0 && roll(context) < rest ? 1 : 0);
  if (!Number.isSafeInteger(value)) throw new RangeError('Premium reward quantity exceeds safe range');
  return value;
}
function bonusChance(chance, context) {
  return fraction(chance, 'base chance') * (multiplier(context.lootMultiplier) - 1)
    * unitFraction(context.share, 'personal share') * unitFraction(context.participation, 'participation');
}
function bonusQuantity(baseQty, context) {
  fraction(baseQty, 'base quantity', 0, MAX);
  const expected = baseQty * (multiplier(context.lootMultiplier) - 1)
    * unitFraction(context.share, 'personal share') * unitFraction(context.participation, 'participation');
  return roundedQuantity(expected, context);
}
function eligibleItem(item, row = {}) {
  if (!item || ['silver', 'blue', 'fists'].includes(item.id) || item.category === 'currency') return false;
  if (EXCLUSION_KINDS.includes(item.category) || EXCLUSION_KINDS.includes(row.kind)) return false;
  if (EXCLUSION_FLAGS.some(key => item[key] === true || row[key] === true)) return false;
  if (/^(?:quest|story)|^key(?:_|[A-Z])|(?:Quest|Story|Key)$/.test(item.id)) return false;
  return !(item.acquisition?.length === 1 && item.acquisition[0] === 'quest');
}
function manufacturedItem(item) {
  return !!item && (['weapons', 'armor', 'tools', 'ammo', 'aid'].includes(item.category)
    || ['refined', 'cooked'].includes(item.materialKind));
}
function validateRows(rows) {
  if (!Array.isArray(rows)) throw new TypeError('Premium reward rows must be an array');
  const totals = new Map();
  for (const row of rows) {
    seedPart(row?.id, 'item ID', 128); fraction(row.qty, 'base quantity', 0, MAX);
    if (!Number.isSafeInteger(row.qty)) throw new RangeError('Premium reward physical quantity must be a safe whole unit');
    const previous = totals.get(row.id), qty = (previous?.qty || 0) + row.qty;
    fraction(qty, 'aggregate quantity', 0, MAX);
    const merged = { ...row, qty };
    for (const key of EXCLUSION_FLAGS) if (previous?.[key] === true || row[key] === true) merged[key] = true;
    if (EXCLUSION_KINDS.includes(previous?.kind)) merged.kind = previous.kind;
    totals.set(row.id, merged);
  }
  return [...totals.values()];
}
function bonusLootRows(rows, context, itemOf) {
  multiplier(context.lootMultiplier); unitFraction(context.share, 'personal share');
  unitFraction(context.participation, 'participation');
  seed({ ...context, itemId: 'rows' });
  return validateRows(rows).filter(row => eligibleItem(itemOf(row.id), row)).map(row =>
    ({ id: row.id, qty: bonusQuantity(row.qty, { ...context, itemId: row.id }) })).filter(row => row.qty > 0);
}
function scaleLootRows(rows, context, itemOf) {
  const normalized = validateRows(rows), extra = new Map(bonusLootRows(normalized, context, itemOf).map(row => [row.id, row.qty]));
  return normalized.map(row => {
    const qty = row.qty + (extra.get(row.id) || 0); fraction(qty, 'scaled quantity', 0, MAX);
    return { ...row, qty };
  });
}
module.exports = { EXCLUSION_FLAGS, EXCLUSION_KINDS, multiplier, fraction, roll, random, roundedQuantity, bonusChance, bonusQuantity,
  eligibleItem, manufacturedItem, validateRows, bonusLootRows, scaleLootRows };
