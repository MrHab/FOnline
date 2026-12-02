'use strict';
// Absolute millimetre coordinates match publicPlayerMovement's existing rounding.
// Keys are connection identities published reliably in publicPlayer snapshots.
const MAX_BYTES = 256 * 1024, MAGIC = 0x31414f52;
function putUint(bytes, n) {
  if (!Number.isSafeInteger(n) || n < 0) throw new RangeError('Invalid movement integer');
  do { const rest = n % 128; n = Math.floor(n / 128); bytes.push(rest + (n ? 128 : 0)); } while (n);
}
function fixed(n, scale) {
  const value = Math.round(n * scale);
  if (!Number.isFinite(n) || value < -2147483648 || value > 2147483647) throw new RangeError('Movement out of range');
  return value;
}
function encodeRows(rows, keyFor) {
  const bytes = []; putUint(bytes, rows.length);
  for (const row of rows) {
    const key = keyFor(row[0]); if (!Number.isSafeInteger(key) || key < 1) throw new RangeError('Missing movement identity');
    putUint(bytes, key); putUint(bytes, row[1]);
    for (let index = 2; index < 7; index++) {
      const value = fixed(row[index], index === 6 ? 10000 : 1000);
      putUint(bytes, value < 0 ? -value * 2 - 1 : value * 2);
    }
    if (!Number.isInteger(row[7]) || row[7] < 0 || row[7] > 7) throw new RangeError('Invalid movement flags');
    bytes.push(row[7]);
    if (bytes.length > MAX_BYTES - 1040) throw new RangeError('Movement frame too large');
  }
  return Buffer.from(bytes);
}
function decodeRows(buffer) {
  let at = 0;
  const uint = () => {
    let value = 0, factor = 1;
    for (let n = 0; n < 8; n++) {
      if (at >= buffer.length) throw new Error('Truncated movement integer');
      const byte = buffer[at++]; value += (byte & 127) * factor;
      if (!Number.isSafeInteger(value)) throw new Error('Movement integer overflow');
      if (!(byte & 128)) { if (n && byte === 0) throw new Error('Noncanonical movement integer'); return value; }
      factor *= 128;
    }
    throw new Error('Movement integer overflow');
  };
  const count = uint(), rows = [], keys = new Set();
  if (count > 32768 || count > buffer.length / 8) throw new Error('Invalid movement count');
  for (let n = 0; n < count; n++) {
    const key = uint(), seq = uint(); if (!key || keys.has(key)) throw new Error('Invalid movement identity'); keys.add(key);
    const row = [key, seq];
    for (let field = 0; field < 5; field++) {
      const zig = uint(), value = zig % 2 ? -(zig + 1) / 2 : zig / 2;
      if (value < -2147483648 || value > 2147483647) throw new Error('Movement out of range');
      row.push(value / (field === 4 ? 10000 : 1000));
    }
    if (at >= buffer.length || buffer[at] > 7) throw new Error('Invalid movement flags');
    row.push(buffer[at++]); rows.push(row);
  }
  if (at !== buffer.length) throw new Error('Trailing movement bytes');
  return rows;
}
function encodePacket(payload) {
  const room = Buffer.from(payload.roomId, 'utf8'), rows = Buffer.from(payload.playersBinary);
  if (room.length > 1024 || !Number.isSafeInteger(payload.t) || payload.t < 0
    || 16 + room.length + rows.length > MAX_BYTES) throw new Error('Invalid binary movement envelope');
  const packet = Buffer.allocUnsafe(16 + room.length + rows.length);
  packet.writeUInt32LE(MAGIC); packet.writeUInt16LE(room.length, 4);
  packet[6] = payload.reliable ? 1 : 0; packet[7] = 0; packet.writeDoubleLE(payload.t, 8);
  room.copy(packet, 16); rows.copy(packet, 16 + room.length); return packet;
}
function decodePacket(input) {
  const buffer = Buffer.isBuffer(input) ? input : Buffer.from(input);
  if (buffer.length < 17 || buffer.length > MAX_BYTES || buffer.readUInt32LE(0) !== MAGIC
    || buffer[6] > 1 || buffer[7] !== 0) throw new Error('Invalid binary movement packet');
  const length = buffer.readUInt16LE(4), t = buffer.readDoubleLE(8);
  if (length > 1024 || 16 + length >= buffer.length || !Number.isSafeInteger(t) || t < 0) throw new Error('Invalid movement envelope');
  const roomId = new TextDecoder('utf-8', { fatal: true }).decode(buffer.subarray(16, 16 + length));
  return { roomId, t, reliable: !!buffer[6], players: decodeRows(buffer.subarray(16 + length)) };
}
module.exports = { encodeRows, decodeRows, encodePacket, decodePacket, MAX_BYTES };
