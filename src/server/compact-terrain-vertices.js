'use strict';

// The authored JSON stays unchanged. Its immutable runtime vertices use one
// exact Float64 buffer instead of retaining millions of small GC objects.
// Keep the array read interface used by the shared mesh algorithms and hashes.
const metadata = new WeakMap();
const packed = new WeakSet();
function jsonVertices() {
  const row = metadata.get(this), vertices = new Array(row.length);
  for (let index = 0; index < row.length; index++) {
    const offset = row.start + index * 3;
    vertices[index] = { x: row.data[offset], z: row.data[offset + 1], h: row.data[offset + 2] };
  }
  return vertices;
}
function arrayIndex(key, length) {
  if (typeof key !== 'string' || !/^(0|[1-9]\d*)$/.test(key)) return -1;
  const index = Number(key);
  return index < length ? index : -1;
}
const handler = {
  get(target, key, receiver) {
    const row = metadata.get(target);
    if (key === 'length') return row.length;
    if (key === 'toJSON') return jsonVertices;
    const index = arrayIndex(key, row.length);
    if (index < 0) return Reflect.get(target, key, receiver);
    const offset = row.start + index * 3;
    return Object.freeze({ x: row.data[offset], z: row.data[offset + 1], h: row.data[offset + 2] });
  },
  has(target, key) {
    return arrayIndex(key, metadata.get(target).length) >= 0 || Reflect.has(target, key);
  },
  ownKeys(target) {
    return Array.from({ length: metadata.get(target).length }, (_, index) => String(index)).concat('length');
  },
  getOwnPropertyDescriptor(target, key) {
    const row = metadata.get(target);
    if (key === 'length') return { value: row.length, writable: true, enumerable: false, configurable: false };
    if (arrayIndex(key, row.length) < 0) return Reflect.getOwnPropertyDescriptor(target, key);
    return { value: handler.get(target, key, target), writable: false, enumerable: true, configurable: true };
  },
  set() { throw new TypeError('Runtime terrain vertices are immutable'); },
  deleteProperty() { throw new TypeError('Runtime terrain vertices are immutable'); },
  defineProperty() { throw new TypeError('Runtime terrain vertices are immutable'); },
  preventExtensions() { throw new TypeError('Runtime terrain vertices are immutable'); }
};

function compactSectorPatchVertices(catalog) {
  const patches = [];
  let coordinates = 0;
  for (const profile of catalog.profiles || []) for (const patch of profile.surfacePatches || []) {
    const vertices = patch.vertices;
    if (!Array.isArray(vertices) || packed.has(vertices) || !vertices.length
      || !vertices.every(row => row && Object.keys(row).join(',') === 'x,z,h'
        && Number.isFinite(row.x) && Number.isFinite(row.z) && Number.isFinite(row.h))) continue;
    patches.push(patch);
    coordinates += vertices.length * 3;
  }
  const data = new Float64Array(coordinates);
  let offset = 0;
  for (const patch of patches) {
    const vertices = patch.vertices, start = offset;
    for (const vertex of vertices) {
      data[offset++] = vertex.x; data[offset++] = vertex.z; data[offset++] = vertex.h;
    }
    const target = [];
    metadata.set(target, { data, start, length: vertices.length });
    const view = new Proxy(target, handler);
    metadata.set(view, metadata.get(target));
    packed.add(view);
    patch.vertices = view;
  }
  return Object.freeze({ arrays: patches.length, vertices: coordinates / 3, packedBytes: data.byteLength });
}

module.exports = { compactSectorPatchVertices };
