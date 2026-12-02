'use strict';

// Only equipped visual IDs belong in an authenticated character-list response.
// This helper is also safe during legacy-save loading, before gameplay catalogs
// have finished initializing. It never returns inventory or item-instance data.
const VISUAL_SLOTS = Object.freeze([
  'weapon', 'offhand', 'armor', 'helmet', 'boots', 'backpack', 'detector', 'artifactBelt'
]);

function characterPresentationEquipment(equipment) {
  const source = equipment && typeof equipment === 'object' ? equipment : {};
  return Object.fromEntries(VISUAL_SLOTS.map(slot => {
    const raw = typeof source[slot] === 'string' ? source[slot].trim() : '';
    const id = /^[a-zA-Z0-9_:.-]{1,96}$/.test(raw) ? raw : '';
    return [slot, id || (slot === 'weapon' ? 'fists' : '')];
  }));
}

module.exports = { VISUAL_SLOTS, characterPresentationEquipment };
