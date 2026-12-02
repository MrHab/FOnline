'use strict';
const { timingSafeEqual } = require('node:crypto');
const HEADER = 24, STRIDE = 11, MAX_ROWS = 512;
function createMovementReceiver() {
  return require('node:dgram').createSocket({ type: 'udp4', recvBufferSize: 4 * 1024 * 1024 });
}
function encodeMovementDatagram(rows, owner, secret) {
  if (!(rows instanceof Float64Array) || !rows.length || rows.length % STRIDE || rows.length > MAX_ROWS * STRIDE
    || !Buffer.isBuffer(secret) || secret.length !== 16 || !Number.isInteger(owner) || owner < 0 || owner >= 4)
    throw new Error('Invalid movement datagram rows');
  const packet = Buffer.allocUnsafe(HEADER + rows.length * 8);
  secret.copy(packet); packet.writeUInt32LE(owner, 16); packet.writeUInt32LE(0, 20);
  for (let i = 0; i < rows.length; i++) packet.writeDoubleLE(rows[i], HEADER + i * 8);
  return packet;
}
function decodeMovementDatagram(packet, secret, processes) {
  if (!Buffer.isBuffer(packet) || packet.length <= HEADER || packet.length > HEADER + MAX_ROWS * STRIDE * 8
    || (packet.length - HEADER) % (STRIDE * 8) || secret.length !== 16
    || !timingSafeEqual(packet.subarray(0, 16), secret)) return null;
  const owner = packet.readUInt32LE(16);
  if (owner >= processes || packet.readUInt32LE(20) !== 0) return null;
  const rows = new DataView(packet.buffer, packet.byteOffset + HEADER, packet.length - HEADER);
  return { owner, rows, count: (packet.length - HEADER) / (STRIDE * 8) };
}
module.exports = { encodeMovementDatagram, decodeMovementDatagram, createMovementReceiver, STRIDE, MAX_ROWS };
