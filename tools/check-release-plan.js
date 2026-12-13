'use strict';

const assert = require('node:assert/strict');
const { groups, plan, select, validateMatrix } = require('./run-release-checks');

const fixture = {
  check: 'npm run check:kromka-lore && node tools/common.js && node --check server.js',
  'check:kromka-lore': 'npm run check:zones && node tools/common.js',
  'check:zones': 'node tools/check-zone-sites-network.js && node tools/roads.js --check',
  'check:network-io': 'node tools/socket.js',
  'check:player-frame-binary': 'node tools/socket.js --binary',
};
const expected = [
  ['node tools/check-zone-sites-network.js', 'sites'],
  ['node tools/roads.js --check', 'zones'],
  ['node tools/common.js', 'gameplay'],
  ['node --check server.js', 'sites'],
  ['node tools/socket.js', 'simulation'],
  ['node tools/socket.js --binary', 'simulation'],
  ['node tools/check-special-stat-snapshot.js', 'simulation'],
];
assert.deepEqual(select(plan(fixture)), expected);
assert.throws(() => select(plan(fixture), 'missing'), /Unknown group/);
assert.throws(() => plan({ ...fixture, check: 'npm run check' }), /Recursive/);
assert.throws(() => plan({ ...fixture, check: 'npm run check:absent' }), /Missing/);
assert.throws(() => plan({ ...fixture, check: 'node tools/task.js || true' }), /Unsupported/);
assert.throws(() => plan({ ...fixture, precheck: 'node tools/setup.js' }), /hook/);

groups.forEach((g, i) => validateMatrix(g, String(i), String(groups.length)));
assert.throws(() => validateMatrix(groups[0], '1', String(groups.length)), /Matrix/);
assert.throws(() => validateMatrix(groups[0], '0', String(groups.length - 1)), /Matrix/);

// Compare the union against the actual npm graph using independent expansion.
const { scripts } = require('../package.json');
function leaves(name) {
  return scripts[name].split(' && ').flatMap(command =>
    command.startsWith('npm run ') ? leaves(command.slice(8)) : [command]);
}
const all = new Set([...leaves('check'), ...leaves('check:network-io'), ...leaves('check:player-frame-binary'),
  'node tools/check-special-stat-snapshot.js']);
const commands = plan(scripts);
const actual = groups.flatMap(group => select(commands, group).map(([command]) => command));
assert.equal(actual.length, all.size);
assert.deepEqual(new Set(actual), all);
console.log('Release plan OK. ' + all.size + ' unique checks across ' + groups.length + ' groups.');
