'use strict';

// One writer (network worker), one reader (authoritative world). A sequence
// lock protects each snapshot; readers never wait for a stalled writer.
const CONTROL_WORDS = 4, VALUES = 8;
const KEYS = ['seq', 'x', 'z', 'vx', 'vz', 'angle', 'moving', 'crouching', 'turning'];
function compactMovement(data) {
  return data && Object.getPrototypeOf(data) === Object.prototype
    && Object.keys(data).length === KEYS.length + (Object.hasOwn(data, 'invisible') && data.invisible === false ? 1 : 0)
    && ownsMovementFields(data)
    && Number.isSafeInteger(data.seq) && data.seq > 0
    && Number.isFinite(data.x) && Number.isFinite(data.z) && Number.isFinite(data.vx)
    && Number.isFinite(data.vz) && Number.isFinite(data.angle)
    && typeof data.moving === 'boolean' && typeof data.crouching === 'boolean' && typeof data.turning === 'boolean';
}
function ownsMovementFields(data) {
  for (const key of KEYS) if (!Object.hasOwn(data, key)) return false;
  return true;
}
function movementFlags(data) {
  // Unity includes its legacy invisible=false field in ordinary movement.
  // Keep its presence across the mailbox just as on the ordered action path.
  return (data.moving ? 1 : 0) | (data.crouching ? 2 : 0) | (data.turning ? 4 : 0)
    | (data.invisible === false ? 8 : 0);
}
class SharedMovementMailbox {
  constructor(capacity = 8192, buffers, { observe = false, observerOnWrite = true } = {}) {
    if (!Number.isInteger(capacity) || capacity < 1 || capacity > 65536) throw new Error('Invalid movement mailbox capacity');
    this.capacity = capacity;
    this.controls = new Int32Array(buffers?.controls || new SharedArrayBuffer(capacity * CONTROL_WORDS * 4));
    this.values = new Float64Array(buffers?.values || new SharedArrayBuffer(capacity * VALUES * 8));
    const words = Math.ceil(capacity / 32), groups = Math.ceil(words / 32);
    this.changed = new Int32Array(buffers?.changed || new SharedArrayBuffer(words * 4));
    this.changedGroups = new Int32Array(buffers?.changedGroups || new SharedArrayBuffer(groups * 4));
    this.wake = new Int32Array(buffers?.wake || new SharedArrayBuffer(8));
    // Independent read cursor/dirty bits for optional speculative geometry.
    // The observer never consumes authoritative movement notifications.
    if (buffers?.observer || observe) this.observer = new SharedMovementMailbox(capacity,
      buffers?.observer || { controls: this.controls.buffer, values: this.values.buffer });
    this.observerOnWrite = buffers?.observerOnWrite ?? observerOnWrite;
    this.groupCursor = 0; this.groupBits = 0; this.slotBits = 0;
    if (this.controls.length !== capacity * CONTROL_WORDS || this.values.length !== capacity * VALUES
      || this.changed.length !== words || this.changedGroups.length !== groups || this.wake.length !== 2) throw new Error('Invalid movement mailbox buffers');
  }
  buffers() { return { controls: this.controls.buffer, values: this.values.buffer,
    changed: this.changed.buffer, changedGroups: this.changedGroups.buffer, wake: this.wake.buffer,
    ...(this.observer ? { observer: this.observer.buffers(), observerOnWrite: this.observerOnWrite } : {}) }; }
  markChanged(slot) {
    const word = slot >>> 5;
    // The consumer claims the group before clearing its words. A nonempty
    // word therefore already has either a shared or consumer-owned group bit.
    if (Atomics.or(this.changed, word, 1 << (slot & 31)) === 0)
      Atomics.or(this.changedGroups, word >>> 5, 1 << (word & 31));
    Atomics.add(this.wake, 0, 1);
    if (Atomics.load(this.wake, 1) && Atomics.exchange(this.wake, 1, 0)) Atomics.notify(this.wake, 0, 1);
    if (this.observer && this.observerOnWrite) this.observer.markChanged(slot);
  }
  wakeVersion() { return Atomics.load(this.wake, 0); }
  waitForChanges(version) {
    if (typeof Atomics.waitAsync !== 'function') return null;
    Atomics.store(this.wake, 1, 1);
    // Capture version BEFORE draining change bits. A writer between the empty
    // check and this wait changes the expected value, so registration cannot
    // miss its notification even when it happened before we started waiting.
    const wait = Atomics.waitAsync(this.wake, 0, version);
    if (!wait.async) Atomics.store(this.wake, 1, 0);
    return wait;
  }
  cancelWait() {
    Atomics.store(this.wake, 1, 0); Atomics.add(this.wake, 0, 1); Atomics.notify(this.wake, 0, 1);
  }
  // Clear each bit before reading its snapshot. A concurrent write then either
  // belongs to this read or leaves a fresh bit for a later read; it cannot be lost.
  // Local masks survive time-slice yields, and groups rotate for crowd fairness.
  takeChangedSlot() {
    let scanned = 0;
    for (;;) {
      if (this.slotBits) {
        const bit = this.slotBits & -this.slotBits; this.slotBits &= ~bit;
        return this.slotWord * 32 + 31 - Math.clz32(bit);
      }
      if (this.groupBits) {
        const bit = this.groupBits & -this.groupBits; this.groupBits &= ~bit;
        this.slotWord = this.activeGroup * 32 + 31 - Math.clz32(bit);
        this.slotBits = Atomics.exchange(this.changed, this.slotWord, 0);
        continue;
      }
      if (scanned++ >= this.changedGroups.length) return -1;
      this.activeGroup = this.groupCursor;
      this.groupCursor = (this.groupCursor + 1) % this.changedGroups.length;
      this.groupBits = Atomics.exchange(this.changedGroups, this.activeGroup, 0);
    }
  }
  write(slot, generation, barrier, ordinal, data) {
    this.writeValues(slot, generation, barrier, ordinal, data.seq, data.x, data.z, data.vx, data.vz, data.angle, movementFlags(data));
  }
  writeValues(slot, generation, barrier, ordinal, seq, x, z, vx, vz, angle, flags) {
    const c = slot * CONTROL_WORDS, v = slot * VALUES;
    Atomics.add(this.controls, c, 1);
    this.values[v] = ordinal; this.values[v+1] = seq; this.values[v+2] = x; this.values[v+3] = z;
    this.values[v+4] = vx; this.values[v+5] = vz; this.values[v+6] = angle; this.values[v+7] = flags;
    Atomics.store(this.controls, c + 1, generation);
    Atomics.store(this.controls, c + 2, barrier);
    Atomics.add(this.controls, c, 1);
    this.markChanged(slot);
  }
  // Publish a reliable-action barrier immediately, before forwarding the action.
  // New movement cannot overtake an action still waiting in the world queue.
  fence(slot, generation, barrier) {
    const c = slot * CONTROL_WORDS;
    Atomics.add(this.controls, c, 1);
    if (Atomics.load(this.controls, c + 1) !== generation || Atomics.load(this.controls, c + 2) !== barrier)
      this.values[slot * VALUES] = 0;
    Atomics.store(this.controls, c + 1, generation);
    Atomics.store(this.controls, c + 2, barrier);
    Atomics.add(this.controls, c, 1);
  }
  readInto(slot, generation, barrier, after, snapshot) {
    const c = slot * CONTROL_WORDS, v = slot * VALUES;
    for (let attempt = 0; attempt < 3; attempt++) {
      const stamp = Atomics.load(this.controls, c);
      if (stamp & 1) continue;
      if (Atomics.load(this.controls, c + 1) !== generation || Atomics.load(this.controls, c + 2) !== barrier) return 0;
      const ordinal = this.values[v];
      if (ordinal <= after) return 0;
      const seq = this.values[v+1], x = this.values[v+2], z = this.values[v+3];
      const vx = this.values[v+4], vz = this.values[v+5], angle = this.values[v+6], flags = this.values[v+7];
      if (Atomics.load(this.controls, c) === stamp) {
        snapshot.ordinal = ordinal;
        // Event payloads stay independent: asynchronous middleware/listeners may
        // retain a previous data object after this private wrapper is reused.
        snapshot.data = { seq, x, z, vx, vz, angle, moving: !!(flags & 1), crouching: !!(flags & 2), turning: !!(flags & 4) };
        if (flags & 8) snapshot.data.invisible = false;
        return 1;
      }
    }
    return -1;
  }
  read(slot, generation, barrier, after = 0) {
    const snapshot = {};
    return this.readInto(slot, generation, barrier, after, snapshot) === 1 ? snapshot : null;
  }
}
module.exports = { SharedMovementMailbox, compactMovement, movementFlags };
