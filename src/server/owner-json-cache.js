'use strict';

// A revision is an explicit promise from the owner adapter: advance it before
// exposing a saved owner to mutation, and again after a rollback. Unknown
// owners supply undefined and always use ordinary native serialization.
class OwnerJsonVersions {
  constructor() { this.enabled = false; this.tokens = new WeakMap(); }
  enable() { this.enabled = true; this.invalidate(); }
  invalidate() { this.tokens = new WeakMap(); }
  touch(value) {
    if (value && typeof value === 'object') this.tokens.set(value, {});
  }
  version(value) {
    if (!this.enabled || !value || typeof value !== 'object') return undefined;
    let token = this.tokens.get(value);
    if (!token) this.tokens.set(value, token = {});
    return token;
  }
}

class OwnerJsonCache {
  constructor({ verify = false, maxBytes = 16 * 1024 * 1024, maxEntries = 4096 } = {}) {
    if (!Number.isSafeInteger(maxBytes) || maxBytes < 1 || !Number.isSafeInteger(maxEntries) || maxEntries < 1)
      throw new TypeError('Positive owner JSON cache limits are required');
    this.verify = verify; this.maxBytes = maxBytes; this.maxEntries = maxEntries;
    this.partitions = new WeakMap(); this.lru = new Map(); this.bytes = 0; this.utf8Bytes = 0;
    this.stats = { hits: 0, misses: 0, bypasses: 0, mismatches: 0, evictions: 0 };
  }
  remove(entry) {
    entry.rows.delete(entry.key); this.lru.delete(entry); this.bytes -= entry.bytes;
    if (entry.utf8) this.utf8Bytes -= entry.bytes;
  }
  output(entry, asBytes) {
    if (!asBytes) return entry.text;
    if (!entry.utf8) { entry.utf8 = Buffer.from(entry.text, 'utf8'); this.utf8Bytes += entry.bytes; }
    return entry.utf8;
  }
  field(partition, key, value, revision, encode, asBytes = false) {
    if (revision === undefined || revision === null) { this.stats.bypasses++; return encode(); }
    let rows = this.partitions.get(partition);
    if (!rows) this.partitions.set(partition, rows = new Map());
    const existing = rows.get(key);
    if (existing && existing.value === value && existing.revision === revision) {
      this.stats.hits++; this.lru.delete(existing); this.lru.set(existing, true);
      if (!this.verify) return this.output(existing, asBytes);
      const actual = encode();
      if (actual === existing.text) return this.output(existing, asBytes);
      // Verification mode remains correct even if an adapter missed a write.
      // The mismatch is visible, never permission to publish stale bytes.
      this.stats.mismatches++; this.remove(existing);
      return this.insert(rows, key, value, revision, actual, asBytes);
    }
    this.stats.misses++;
    if (existing) this.remove(existing);
    return this.insert(rows, key, value, revision, encode(), asBytes);
  }
  insert(rows, key, value, revision, text, asBytes) {
    const bytes = Buffer.byteLength(text, 'utf8');
    if (!text || bytes > this.maxBytes) return text;
    while (this.lru.size && (this.bytes + bytes > this.maxBytes || this.lru.size >= this.maxEntries)) {
      this.remove(this.lru.keys().next().value); this.stats.evictions++;
    }
    const entry = { rows, key, value, revision, text, bytes };
    rows.set(key, entry); this.lru.set(entry, true); this.bytes += bytes;
    return this.output(entry, asBytes);
  }
  metrics() { return { ...this.stats, entries: this.lru.size, bytes: this.bytes,
    utf8Bytes: this.utf8Bytes, verify: this.verify }; }
}
module.exports = { OwnerJsonCache, OwnerJsonVersions };
