'use strict';

// Explicit synchronous model-run scope. This is neither a financial
// transaction nor a filesystem lock. Source bytes must stay immutable during
// the callback; a transient edit restored before the exit check is invisible.
const fs = require('node:fs');
const path = require('node:path');
const crypto = require('node:crypto');
const { types } = require('node:util');
const ROOT = path.resolve(__dirname, '..');
let busy = false, context = null;

function relativeFile(value) {
  if (typeof value !== 'string' || !value || value.includes('\\') || value.includes('\0')
    || path.isAbsolute(value) || value.split('/').some(part => !part || part === '.' || part === '..')
    || /^[a-z]:/iu.test(value)) throw new TypeError('Invalid pinned source path');
  return value;
}
function clonePins(expectedMap) {
  if (!expectedMap || typeof expectedMap !== 'object' || Array.isArray(expectedMap)
    || ![Object.prototype, null].includes(Object.getPrototypeOf(expectedMap)))
    throw new TypeError('Invalid pinned source map');
  const entries = Reflect.ownKeys(expectedMap).map(key => {
    relativeFile(key);
    const descriptor = Object.getOwnPropertyDescriptor(expectedMap, key);
    if (!descriptor.enumerable || !Object.hasOwn(descriptor, 'value')
      || typeof descriptor.value !== 'string' || !/^[a-f0-9]{64}$/u.test(descriptor.value))
      throw new TypeError('Invalid pinned source digest');
    return [key, descriptor.value];
  });
  if (!entries.length) throw new TypeError('Empty pinned source map');
  // This private Map is never exposed. Strings and entry arrays are copied.
  return new Map(entries);
}
function checkFiles(pins) {
  const root = fs.realpathSync(ROOT);
  for (const [file, expected] of pins) {
    const absolute = path.join(ROOT, file), real = fs.realpathSync(absolute);
    const relative = path.relative(root, real);
    if (relative === '..' || relative.startsWith('..' + path.sep) || path.isAbsolute(relative)
      || !fs.statSync(real).isFile()) throw new Error(`Pinned source is not an in-root file: ${file}`);
    const actual = crypto.createHash('sha256').update(fs.readFileSync(absolute)).digest('hex');
    if (actual !== expected) throw new Error(`Pinned source changed: ${file}`);
  }
}
function lookup(files) {
  if (!context) return null;
  if (!Array.isArray(files)) throw new TypeError('Invalid consumed source list');
  return Object.fromEntries(files.map(file => {
    relativeFile(file);
    if (!context.has(file)) throw new Error(`Consumed source is not pinned: ${file}`);
    return [file, context.get(file)];
  }));
}
function withPinnedSources(expectedMap, fn) {
  if (busy) throw new Error('Nested pinned source scope');
  if (typeof fn !== 'function' || types.isAsyncFunction(fn))
    throw new TypeError('Pinned source scope requires a synchronous callback');
  busy = true;
  let result, callbackError, exitError, failed = false, exitFailed = false;
  try {
    const pins = clonePins(expectedMap);
    checkFiles(pins);
    context = pins;
    try {
      result = fn();
      if (result !== null && ['object', 'function'].includes(typeof result)
        && typeof result.then === 'function') throw new TypeError('Pinned source callback returned a Promise or thenable');
    } catch (error) { callbackError = error; failed = true; }
    // Keep nested scopes forbidden during the final filesystem check too.
    context = null;
    try { checkFiles(pins); } catch (error) { exitError = error; exitFailed = true; }
    if (failed && exitFailed) throw new AggregateError([callbackError, exitError], 'Pinned source callback and exit validation failed');
    if (exitFailed) throw exitError;
    if (failed) throw callbackError;
    return result;
  } finally {
    context = null;
    busy = false;
  }
}

module.exports = { withPinnedSources, lookup };
