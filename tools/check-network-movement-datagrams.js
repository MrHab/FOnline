'use strict';
const assert = require('node:assert/strict');
const { encodeMovementDatagram, decodeMovementDatagram, createMovementReceiver, MAX_ROWS } = require('../src/server/network-movement-datagrams');
const { SharedMovementMailbox } = require('../src/server/shared-movement-mailbox');
const secret = require('node:crypto').randomBytes(16);
for (const count of [1, 127, MAX_ROWS]) {
  const input = new Float64Array(count * 11);
  for (let i = 0; i < input.length; i++) input[i] = i / 7 - 100;
  const packet = encodeMovementDatagram(input, 1, secret);
  const decoded = decodeMovementDatagram(packet, secret, 2);
  assert.equal(decoded.owner, 1); assert.equal(decoded.count, count);
  for (let i = 0; i < input.length; i++) assert.equal(decoded.rows.getFloat64(i * 8, true), input[i]);
  assert.equal(decodeMovementDatagram(packet, Buffer.alloc(16), 2), null);
  assert.equal(decodeMovementDatagram(packet, secret, 1), null);
  for (const size of [0, 16, 24, packet.length - 1]) assert.equal(decodeMovementDatagram(packet.subarray(0, size), secret, 2), null);
  const damaged = Buffer.from(packet); damaged[0] ^= 1;
  assert.equal(decodeMovementDatagram(damaged, secret, 2), null);
  const reserved = Buffer.from(packet); reserved.writeUInt32LE(1, 20);
  assert.equal(decodeMovementDatagram(reserved, secret, 2), null);
}
assert.throws(() => encodeMovementDatagram(new Float64Array(11), 0, Buffer.alloc(8)));
assert.throws(() => encodeMovementDatagram(new Float64Array(12), 0, secret));
assert.throws(() => encodeMovementDatagram(new Float64Array(11 * (MAX_ROWS + 1)), 0, secret));
const mailbox = new SharedMovementMailbox(1);
mailbox.writeValues(0, 1, 2, 10, 10, 1, 2, 3, 4, .5, 5);
assert.equal(mailbox.read(0, 1, 2).data.seq, 10);
// A late reliable barrier must not re-label a future datagram as older motion.
mailbox.fence(0, 1, 1); assert.equal(mailbox.read(0, 1, 1), null);
mailbox.writeValues(0, 1, 1, 11, 11, 2, 3, 4, 5, .6, 3);
assert.equal(mailbox.read(0, 1, 1).data.seq, 11);
assert.equal(mailbox.read(0, 2, 1), null);
async function burst() {
  const receiver = createMovementReceiver();
  const senders = [0, 1].map(() => require('node:dgram').createSocket('udp4'));
  let timer;
  try {
    await new Promise(resolve => receiver.bind(0, '127.0.0.1', resolve));
    let rows = 0;
    const received = new Promise((resolve, reject) => {
      timer = setTimeout(() => reject(new Error('Concurrent movement burst lost packets')), 2000);
      receiver.on('message', packet => {
        const decoded = decodeMovementDatagram(packet, secret, 2);
        if (!decoded) { reject(new Error('Burst packet failed authentication')); return; }
        rows += decoded.count; if (rows === MAX_ROWS * 4) resolve();
      });
      receiver.once('error', reject);
    });
    await Promise.all(Array.from({ length: 4 }, (_, i) => new Promise((resolve, reject) => {
      const packet = encodeMovementDatagram(new Float64Array(MAX_ROWS * 11), i % 2, secret);
      senders[i % 2].send(packet, receiver.address().port, '127.0.0.1', error => error ? reject(error) : resolve());
    })));
    await received; assert.equal(rows, MAX_ROWS * 4);
  } finally {
    clearTimeout(timer); receiver.close(); for (const sender of senders) sender.close();
  }
}
burst().then(() => console.log('Private movement datagrams OK: exact numeric batches, secret/owner/length checks, concurrent 2048-row loopback burst and no future-sample re-labelling across reliable barriers.'))
  .catch(error => { console.error(error); process.exitCode = 1; });
