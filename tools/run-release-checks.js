#!/usr/bin/env node
'use strict';

// Preserve the order of the existing npm checks within each independent runner.
// The timings of long scenarios matter much more than the number of commands.
const { spawnSync } = require('node:child_process');
const path = require('node:path');
const { parseArgs } = require('node:util');

const root = path.resolve(__dirname, '..');
const groups = ['gameplay', 'zones', 'sites', 'simulation'];
const assignment = new Map([
  ['check:mechanics', 'gameplay'],
  ['check:kromka-lore', 'gameplay'],
  ['check:zones', 'zones'],
  ['check:sector-utilities', 'zones'],
  ['check:storage', 'zones'],
  ['check:danger-ecology', 'simulation'],
  ['check:account-sin', 'simulation'],
  ['check:creature-combat', 'simulation'],
  ['check:weather', 'simulation'],
  ['check:network-io', 'simulation'],
  ['check:player-frame-binary', 'simulation'],
  ['tools/check-zone-sites-network.js', 'sites'],
  ['tools/check-global-exit-reachability.js', 'zones'],
  ['tools/check-combat-runtime.js', 'zones'],
  ['tools/check-dev-access.js', 'zones'],
  ['tools/smoke-check.js', 'zones'],
]);

// Only expand the project's simple "npm run ..." and "node ..." chains.
// Reject new shell syntax and lifecycle hooks instead of silently omitting work.
function plan(scripts) {
  const commands = new Map();
  const stack = new Set();

  function expand(name, inherited) {
    if (stack.has(name)) throw new Error('Recursive npm script: ' + name);
    if (!Object.hasOwn(scripts, name)) throw new Error('Missing npm script: ' + name);
    if (scripts['pre' + name] || scripts['post' + name]) throw new Error('Unsupported npm hook for ' + name);
    stack.add(name);
    const group = assignment.get(name) || inherited;
    for (const part of scripts[name].split('&&')) {
      const command = part.trim();
      const nested = /^npm run (check(?:[:\w-]+)?)$/.exec(command);
      if (nested) {
        expand(nested[1], group);
        continue;
      }
      const node = /^node (?:--check )?((?:tools\/)?[\w/-]+\.[cm]?js)(?: --[\w-]+)*$/.exec(command);
      if (!node) throw new Error('Unsupported check in ' + name + ': ' + command);
      if (!commands.has(command)) commands.set(command, assignment.get(node[1]) || group);
    }
    stack.delete(name);
  }

  expand('check', 'sites');
  expand('check:network-io', 'simulation');
  expand('check:player-frame-binary', 'simulation');
  commands.set('node tools/check-special-stat-snapshot.js', 'simulation');
  return commands;
}

function select(commands, group) {
  if (group !== undefined && !groups.includes(group)) throw new Error('Unknown group: ' + group);
  const rows = [...commands].filter(([, owner]) => group === undefined || owner === group);
  if (!rows.length) throw new Error('Empty group: ' + group);
  return rows;
}

function validateMatrix(group, index, count) {
  if (index === undefined && count === undefined) return;
  if (String(groups.length) !== count || String(groups.indexOf(group)) !== index || !groups.includes(group)) {
    throw new Error('Matrix must run these groups in order: ' + groups.join(', '));
  }
}

function run(rows) {
  for (const [command, group] of rows) {
    console.log('\n[' + group + '] ' + command);
    const start = performance.now();
    const result = spawnSync(process.execPath, command.split(' ').slice(1), { cwd: root, stdio: 'inherit' });
    if (result.error) throw result.error;
    const elapsed = ((performance.now() - start) / 1000).toFixed(1);
    if (result.status !== 0) {
      console.error('Failed after ' + elapsed + 's: ' + command + ' (' + (result.signal || result.status) + ')');
      return result.status || 1;
    }
    console.log('Passed in ' + elapsed + 's');
  }
  return 0;
}

if (require.main === module) {
  const { values } = parseArgs({ options: { group: { type: 'string' }, list: { type: 'boolean' } } });
  validateMatrix(values.group, process.env.CHECK_GROUP_INDEX, process.env.CHECK_GROUP_COUNT);
  const commands = plan(require('../package.json').scripts);
  const rows = select(commands, values.group);
  console.log('Release checks: ' + rows.length + ' of ' + commands.size + ' (' + (values.group || 'all') + ')');
  if (values.list) {
    for (const [command, group] of rows) console.log(group + '\t' + command);
  } else {
    process.exitCode = run(rows);
  }
}

module.exports = { groups, plan, select, validateMatrix, run };
