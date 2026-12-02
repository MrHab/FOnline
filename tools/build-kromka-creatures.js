#!/usr/bin/env node
'use strict';

const { spawnSync } = require('node:child_process');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const root = path.resolve(__dirname, '..');
const species = ['listener', 'mourner', 'fold', 'gari', 'rykhlyak', 'dustling', 'lantern', 'burned'];
const selection = process.argv.find(v => v.startsWith('--species='));
const selected = selection ? selection.slice('--species='.length).split(',') : species;
if (selected.some(id => !species.includes(id))) throw new Error('Unknown creature species');
const blender = process.env.BLENDER_PATH || path.join(os.homedir(), '.codex', 'tool-cache', 'blender', 'blender-4.5.12-windows-x64', 'blender.exe');
const args = ['--background', '--threads', '4', '--python', path.join(__dirname, 'blender/build_kromka_creatures.py'), '--', '--root', root];
args.push('--species', ...selected);
if (process.argv.includes('--render')) args.push('--render');
if (!process.argv.includes('--catalog-only')) {
  const started = Date.now();
  const result = spawnSync(blender, args, { stdio: 'inherit' });
  if (result.error) throw result.error;
  if (result.status !== 0) process.exit(result.status || 1);
  for (const id of selected) {
    const report = path.join(root, 'art/models/creatures-v1', id, 'technical-report.json');
    if (!fs.existsSync(report) || fs.statSync(report).mtimeMs < started)
      throw new Error(`Blender did not complete ${id}; refusing stale output`);
  }
}
if (!process.argv.includes('--catalog-only')) {
  const result = spawnSync(blender, ['--background', '--threads', '4', '--python',
    path.join(__dirname, 'blender/build_creature_combat_animations.py'), '--', '--root', root,
    '--species', selected.join(',')], { stdio: 'inherit' });
  if (result.error) throw result.error;
  if (result.status !== 0) process.exit(result.status || 1);
}
// Blender can exit zero after a Python exception. Require fresh reports and
// matching file hashes in the behavioral validator before publishing a catalog.
fs.copyFileSync(path.join(root, 'data/kromka/creature-animations.json'),
  path.join(root, 'unity-client/Assets/Resources/RealmOfAshes/CreatureAnimations.json'));
const check = spawnSync(process.execPath, [path.join(__dirname, 'check-kromka-creature-models.js'), '--species=' + selected.join(',')], { stdio: 'inherit' });
if (check.status !== 0) process.exit(check.status || 1);
const models = species.map(s => JSON.parse(fs.readFileSync(path.join(root, 'art/models/creatures-v1', s, 'technical-report.json'), 'utf8')));
fs.writeFileSync(path.join(root, 'public/assets/models/wasteland/kromka-creature-manifest.json'), JSON.stringify({
  schema: 'kromka.creature-models.v1', generator: 'tools/blender/build_kromka_creatures.py',
  units: 'metres', forward: '+Z in glTF/Unity', models
}, null, 2) + '\n');
const collision = spawnSync(process.execPath, [path.join(__dirname, 'build-model-colliders.js'),
  '--files=' + models.filter(m => selected.includes(m.species)).map(m => m.file).join(',')], { stdio: 'inherit' });
if (collision.status !== 0) process.exit(collision.status || 1);
