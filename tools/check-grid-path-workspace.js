'use strict';
const assert = require('node:assert/strict');
const { findGridPath } = require('../src/server/enemy-pathing');

let blocked = new Set();
const dims = { gridWidth: 32, gridHeight: 24 };
const base = { isOpen: (x, z) => x >= 0 && z >= 0 && x < 32 && z < 24 && !blocked.has(`${x},${z}`),
  toWorld: (x, z) => ({ x: x * 2 - 32, z: z * 2 - 24 }),
  startTx: 0, startTz: 0, goalTx: 31, goalTz: 23, maxIterations: 4000 };
const search = extra => findGridPath({ ...base, ...dims, cacheOpen: true, ...extra });
const compare = extra => {
  const expected = findGridPath({ ...base, ...extra });
  const actual = search(extra);
  assert.deepEqual(actual, expected, 'Reusable numeric workspace preserves the generic route and tie order');
  return actual;
};
assert(compare()?.length);
assert.deepEqual(search({ goalTx: 0, goalTz: 0 }), []);
assert.equal(compare({ maxIterations: 2 }), null);
for (let z = 0; z < 24; z++) if (z !== 12) blocked.add(`16,${z}`);
const detour = compare();
assert(detour.some(p => p.tx === 16 && p.tz === 12));
for (const step of detour) assert(base.isOpen(step.tx, step.tz));
blocked.add('16,12');
assert.equal(compare(), null, 'A later search must observe a newly sealed passage');
blocked.clear();
assert(compare()?.length, 'Clearing the wall must clear all previous closed/open search marks');
blocked.add('31,23');
assert(compare()?.length, 'A blocked destination still snaps to a nearby open cell');
blocked.clear();

const queried = new Set();
search({ isOpen: (x, z) => {
  assert(!queried.has(`${x},${z}`), 'Open geometry is evaluated once per search tile');
  queried.add(`${x},${z}`); return base.isOpen(x, z);
} });
assert(queried.size > 30);

let nested = false;
const nestedPath = search({ isOpen: (x, z) => {
  if (!nested) {
    nested = true;
    assert.deepEqual(search({ startTx: 31, startTz: 23, goalTx: 0, goalTz: 0 }),
      findGridPath({ ...base, startTx: 31, startTz: 23, goalTx: 0, goalTz: 0 }));
  }
  return base.isOpen(x, z);
} });
assert(nested);
assert.deepEqual(nestedPath, findGridPath(base), 'A nested search must not overwrite its caller');
assert.throws(() => search({ isOpen: () => { throw new Error('geometry failed'); } }), /geometry failed/);
assert(compare()?.length, 'An exception releases the workspace');

for (const size of [8, 9, 10, 11, 12, 13, 14, 15]) {
  const path = search({ gridWidth: size, gridHeight: size, goalTx: size - 1, goalTz: size - 1 });
  assert.equal(path.length, size - 1);
}
assert(compare()?.length, 'Workspace eviction cannot retain another grid size');
for (const invalid of [{ gridWidth: 1.5 }, { gridHeight: 0 }, { gridWidth: 100000, gridHeight: 100000 }])
  assert.deepEqual(search(invalid), findGridPath(base), 'Unsupported sizes retain generic search');

const unbounded = { isOpen: () => true, toWorld: (x, z) => ({ x, z }), startTx: -4, startTz: -3, goalTx: 0, goalTz: 0 };
assert.equal(findGridPath(unbounded).at(-1).tx, 0, 'Generic search still supports negative coordinates');
assert.deepEqual(findGridPath({ ...unbounded, cacheOpen: true }), findGridPath(unbounded));

const bodyBlocked = (ax, az, bx, bz) => !(ax === 3 && az === 3 && bx === 4 && bz === 3);
const swept = compare({ startTx: 3, startTz: 3, goalTx: 7, goalTz: 3, isStepOpen: bodyBlocked });
assert(swept?.length);
let previous = { tx: 3, tz: 3 };
for (const next of swept) {
  assert(bodyBlocked(previous.tx, previous.tz, next.tx, next.tz)); previous = next;
}
console.log('Grid path workspace PASS: stable routes, zero index, caps, live map changes, one geometry query per cell, '
  + 'nested search, exception release, eviction, invalid dimensions, negative generic coordinates and swept edges');
