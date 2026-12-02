#!/usr/bin/env node
'use strict';
const fs = require('node:fs');
const path = require('node:path');
const root = path.resolve(__dirname, '..');
const catalog = require('../data/kromka/npcs.json');

function syncAppearance(definition, npcs = catalog.npcs) {
  const result = structuredClone(definition);
  const byId = new Map(npcs.map(n => [n.id, n]));
  const changed = [];
  for (const row of result.objects || []) {
    const canonical = byId.get(row.id);
    const sex = canonical?.appearance?.sex;
    if (!['male', 'female'].includes(sex) || row.entity?.kind !== 'npc') continue;
    if (row.entity.appearance?.sex === sex) continue;
    row.entity.appearance = { ...(row.entity.appearance || {}), sex };
    changed.push(row.id);
  }
  return { definition: result, changed };
}

if (require.main === module) {
  const apply = process.argv.includes('--apply');
  const changes = [];
  for (const file of fs.readdirSync(path.join(root, 'data/locations')).filter(f => f.endsWith('.json')).sort()) {
    const full = path.join(root, 'data/locations', file);
    const source = fs.readFileSync(full, 'utf8');
    const { definition, changed } = syncAppearance(JSON.parse(source));
    if (!changed.length) continue;
    changes.push({ locationId: definition.id, ids: changed });
    if (apply) fs.writeFileSync(full, JSON.stringify(definition, null, 2) + '\n');
  }
  console.log(JSON.stringify({ status: apply ? 'APPLIED' : 'PLAN', changes }, null, 2));
}
module.exports = { syncAppearance };
