'use strict';

const fs = require('node:fs');
const path = require('node:path');
const folder = path.resolve(__dirname, '../data/kromka/room-appearance-layouts');
const prefix = 'camera-cutaway-renderer:';

// These foreground walls obscure the actor in the native gallery witnesses.
// Select individual renderers: floor trays and equipment remain opaque.
function apply() {
  for (const id of ['coreLabSpectrum', 'vectorLab']) {
    const file = path.join(folder, id + '.json');
    const recipe = JSON.parse(fs.readFileSync(file, 'utf8'));
    const selectors = {
      [`room_${id}_sanitary_entry`]: ['SealedSideWall-1'],
      [`room_${id}_sealed_link_2`]: ['Wall-1'],
      [`room_${id}_sealed_link_8`]: ['Wall-1'],
    };
    for (const [objectId, names] of Object.entries(selectors)) {
      const row = recipe.additions.find(item => item.id === objectId);
      if (!row) throw new Error(`Missing lab camera wall ${objectId}`);
      row.tags = [...(row.tags || []).filter(tag => tag !== 'camera-cutaway' && !tag.startsWith(prefix)),
        'camera-cutaway', ...names.map(name => prefix + name)];
    }
    const text = JSON.stringify(recipe, null, 2) + '\n';
    if (fs.readFileSync(file, 'utf8') !== text) fs.writeFileSync(file, text);
  }
}

if (require.main === module) apply();
module.exports = {apply};
