'use strict';

const fs = require('node:fs');
const Module = require('node:module');
const { createHash } = require('node:crypto');
const { StringDecoder } = require('node:string_decoder');

// Native JSON serialization supplies the containing key to a custom toJSON.
// Authored records are plain JSON; a caller can still have changed the live
// object (the compact vertex views also implement their own toJSON).
function sameValue(value, reference, key, arrayElement = false) {
  if (typeof reference?.toJSON === 'function') {
    const json = JSON.stringify({ [key]: reference });
    return arrayElement && json === '{}' ? value === null : JSON.stringify({ [key]: value }) === json;
  }
  const json = JSON.stringify(reference);
  return JSON.stringify(value) === (arrayElement && json === undefined ? 'null' : json);
}

// The largest authored profiles span tens of MiB. Read their arrays one
// patch at a time too; nested values still go through native JSON.parse.
class JsonFile {
  constructor(fd, chunkBytes, rawHash, runtimePacking = null) {
    this.runtimePacking = runtimePacking;
    this.fd = fd;
    this.buffer = Buffer.allocUnsafe(chunkBytes);
    this.decoder = new StringDecoder('utf8');
    this.text = '';
    this.offset = 0;
    this.eof = false;
    this.rawHash = rawHash;
  }

  refill() {
    while (this.offset === this.text.length && !this.eof) {
      const n = fs.readSync(this.fd, this.buffer, 0, this.buffer.length, null);
      if (this.rawHash && n) this.rawHash.update(this.buffer.subarray(0, n));
      this.eof = n === 0;
      this.text = this.eof ? this.decoder.end() : this.decoder.write(this.buffer.subarray(0, n));
      this.offset = 0;
    }
    return this.offset < this.text.length;
  }

  peek() {
    while (this.refill()) {
      const c = this.text.charCodeAt(this.offset);
      if (c !== 32 && c !== 9 && c !== 10 && c !== 13) return this.text[this.offset];
      this.offset++;
    }
    return '';
  }

  expect(delimiter) {
    if (this.peek() !== delimiter) throw new SyntaxError('Expected ' + delimiter + ' in sector catalog');
    this.offset++;
  }

  value(isName = false) {
    const chunks = [];
    let depth = 0, inString = false, escaped = false;
    for (;;) {
      const start = this.offset;
      while (this.offset < this.text.length) {
        const c = this.text.charCodeAt(this.offset);
        if (inString) {
          if (escaped) escaped = false;
          else if (c === 92) escaped = true;
          else if (c === 34) inString = false;
        } else if (c === 34) {
          inString = true;
        } else if (c === 123 || c === 91) {
          depth++;
        } else {
          if (depth === 0 && (c === 44 || c === 125 || c === 93 || (isName && c === 58))) {
            const tail = this.text.slice(start, this.offset);
            if (!chunks.length) return JSON.parse(tail);
            chunks.push(tail);
            return JSON.parse(chunks.join(''));
          }
          if (c === 125 || c === 93) depth--;
        }
        this.offset++;
      }
      if (start < this.offset) chunks.push(this.text.slice(start));
      if (!this.refill()) throw new SyntaxError('Unexpected end of sector catalog');
    }
  }

  elements(consume) {
    this.expect('[');
    let index = 0;
    if (this.peek() !== ']') {
      for (;;) {
        consume(index++);
        if (this.peek() !== ',') break;
        this.offset++;
      }
    }
    this.expect(']');
    return index;
  }

  array(profileList, patchList = false) {
    const values = [];
    this.elements(() => {
      const value = profileList && this.peek() === '{' ? this.object(false, true) : this.value();
      if (patchList && this.runtimePacking && value && typeof value === 'object' && !Array.isArray(value)) {
        const receipt = require('./compact-terrain-vertices').compactSectorPatchVertices({ profiles: [{ surfacePatches: [value] }] });
        this.runtimePacking.set(value, receipt);
      }
      values.push(value);
    });
    return values;
  }

  properties(consume) {
    this.expect('{');
    if (this.peek() !== '}') {
      for (;;) {
        if (this.peek() !== '"') throw new SyntaxError('Expected property name in sector catalog');
        const name = this.value(true);
        if (typeof name !== 'string') throw new SyntaxError('Invalid property name in sector catalog');
        this.expect(':');
        consume(name);
        if (this.peek() !== ',') break;
        this.offset++;
      }
    }
    this.expect('}');
  }

  object(isRoot, isProfile = false) {
    const result = {};
    this.properties(name => {
      const value = this.peek() === '[' ? this.array(isRoot && name === 'profiles', isProfile && name === 'surfacePatches') : this.value();
      // Defining data properties matches JSON.parse for "__proto__" and for
      // repeated names. Replacing a value preserves the original key order.
      Object.defineProperty(result, name, { value, enumerable: true, configurable: true, writable: true });
    });
    return result;
  }

  matchArray(reference, profileList, key) {
    if (typeof reference?.toJSON === 'function') return sameValue(this.array(profileList), reference, key);
    const array = Array.isArray(reference) ? reference : null;
    let matches = Boolean(array);
    const length = this.elements(index => {
      const expected = array?.[index];
      const equal = profileList && this.peek() === '{'
        ? this.matchObject(expected, false, String(index))
        : sameValue(this.value(), expected, String(index), true);
      if (!equal) matches = false;
    });
    return matches && length === array.length;
  }

  matchObject(reference, isRoot, key) {
    if (reference && (typeof reference.toJSON === 'function' ||
        (typeof reference === 'object' && ![null, Object.prototype, Array.prototype].includes(Object.getPrototypeOf(reference))))) {
      return sameValue(this.object(isRoot), reference, key);
    }
    const object = reference !== null && typeof reference === 'object' && !Array.isArray(reference)
      ? reference : null;
    // Keep only a boolean per key. A duplicate can replace an earlier mismatch.
    const fields = Object.create(null);
    this.properties(name => {
      const expected = object && Object.hasOwn(object, name) ? object[name] : undefined;
      fields[name] = this.peek() === '['
        ? this.matchArray(expected, isRoot && name === 'profiles', name)
        : sameValue(this.value(), expected, name);
    });
    if (!object) return false;
    const keys = Object.keys(fields);
    // JSON.stringify omits these values in objects. Authored JSON has none,
    // but the same check must also detect real changes to the live catalogue.
    const expectedKeys = Object.keys(object).filter(k => {
      const v = object[k], type = typeof v;
      if (typeof v?.toJSON === 'function') return JSON.stringify({ [k]: v }) !== '{}';
      return type !== 'undefined' && type !== 'function' && type !== 'symbol';
    });
    return keys.length === expectedKeys.length && keys.every((key, i) => fields[key] && key === expectedKeys[i]);
  }

  readDocument(readRoot) {
    if (this.refill() && this.text.charCodeAt(0) === 0xfeff) this.offset++;
    const result = readRoot(this);
    if (this.peek()) throw new SyntaxError('Unexpected data after sector catalog');
    return result;
  }
}

function readFileDocument(file, chunkBytes, rawHash, readRoot, runtimePacking = null) {
  if (!Number.isSafeInteger(chunkBytes) || chunkBytes <= 0) throw new RangeError('Invalid catalog chunk size');
  const fd = fs.openSync(file, 'r');
  try {
    return new JsonFile(fd, chunkBytes, rawHash, runtimePacking).readDocument(readRoot);
  } finally {
    fs.closeSync(fd);
  }
}

function readSectorCatalog(file, chunkBytes = 256 * 1024) {
  return readFileDocument(file, chunkBytes, null, reader => reader.object(true));
}

// Immutable runtime only: release each patch's parsed vertex objects before
// reading the next patch. Authoring callers keep the ordinary mutable reader.
function readPackedRuntimeSectorCatalog(file, chunkBytes = 256 * 1024) {
  const receipts = new WeakMap();
  const catalog = readFileDocument(file, chunkBytes, null, reader => reader.object(true), receipts);
  const storage = { arrays: 0, vertices: 0, packedBytes: 0 };
  // Duplicate JSON properties can discard earlier rows. Count only the final
  // reachable patches, just as JSON.parse resolves their values.
  for (const profile of Array.isArray(catalog?.profiles) ? catalog.profiles : []) {
    for (const patch of Array.isArray(profile?.surfacePatches) ? profile.surfacePatches : []) {
      const receipt = patch && receipts.get(patch);
      if (receipt) for (const key of Object.keys(storage)) storage[key] += receipt[key];
    }
  }
  return { catalog, storage: Object.freeze(storage) };
}

// Reopen the file for each verification. Hash the exact bytes being compared,
// so replacing a file cannot mix its content with another epoch's digest.
function verifiedCatalogSHA256(file, catalog, chunkBytes = 256 * 1024) {
  const rawHash = createHash('sha256');
  if (!readFileDocument(file, chunkBytes, rawHash, reader => reader.matchObject(catalog, true, ''))) {
    throw new Error('Loaded sector catalog differs from the current file');
  }
  return rawHash.digest('hex');
}

// Existing terrain helpers and tools also require the authored JSON directly.
// Keep one mutable object per Node isolate and publish it only after a full read.
const runtimeStorage = new WeakMap();
function loadCatalog(file, immutableRuntime) {
  const id = require.resolve(file);
  if (require.cache[id]) return require.cache[id].exports;
  const result = immutableRuntime ? readPackedRuntimeSectorCatalog(id) : { catalog: readSectorCatalog(id) };
  const value = result.catalog;
  const entry = new Module(id, module);
  entry.filename = id;
  entry.exports = value;
  entry.loaded = true;
  require.cache[id] = entry;
  if (immutableRuntime) runtimeStorage.set(value, result.storage);
  return value;
}
function loadSectorCatalog(file) {
  return loadCatalog(file, false);
}

// The geometry sources are also hashed as build inputs. Leave those modules
// and their authored JSON requires intact, including their startup validation.
function loadTerrain() {
  loadSectorCatalog(require.resolve('../../data/kromka/sector-surfaces.json'));
  return require('./sector-terrain');
}

function loadRuntimeTerrain() {
  const catalog = loadCatalog(require.resolve('../../data/kromka/sector-surfaces.json'), true);
  // An earlier ordinary caller may already own the mutable catalog. Preserve
  // that exact object; perform the existing packing once at the runtime boundary.
  if (!runtimeStorage.has(catalog)) {
    runtimeStorage.set(catalog, require('./compact-terrain-vertices').compactSectorPatchVertices(catalog));
  }
  return { terrain: require('./sector-terrain'), storage: runtimeStorage.get(catalog) };
}

module.exports = { readSectorCatalog, loadSectorCatalog, loadTerrain, verifiedCatalogSHA256,
  readPackedRuntimeSectorCatalog, loadRuntimeTerrain };
