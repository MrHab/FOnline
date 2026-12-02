'use strict';
// Stat lookups share normalization while all raw values are unchanged. Read
// each value again: authoring/runtime callers may mutate SPECIAL in place.
function createSpecialStatSnapshot(keys, sanitize) {
  const cache = new WeakMap();
  return input => {
    if (!input || typeof input !== 'object') return sanitize(input);
    const previous = cache.get(input);
    if (previous) {
      let same = true;
      for (let i = 0; i < keys.length; i++) if (!Object.is(input[keys[i]], previous.raw[i])) { same = false; break; }
      if (same) return previous.value;
    }
    const raw = keys.map(key => input[key]);
    const value = Object.freeze(sanitize(input));
    cache.set(input, { raw, value }); return value;
  };
}
module.exports = { createSpecialStatSnapshot };
