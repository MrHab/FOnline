'use strict';
const { Sender } = require('ws');

// The pinned Socket.IO adapter precomputes text WS frames only. Extend that
// existing Engine.IO fast path to our single-frame binary movement packets.
// Engine.IO keeps its normal fallback for polling and per-message deflate.
function prepareMovementBroadcasts(io, mode = process.env.NETWORK_BINARY_FRAME_MODE || 'merged') {
  if (!['off','shared','merged'].includes(mode)) throw new Error('Invalid NETWORK_BINARY_FRAME_MODE');
  if (mode === 'off' || typeof Sender?.frame !== 'function') return;
  const Base = io.adapter();
  if (typeof Base.prototype._encode !== 'function') return;
  if (io.engine.clientsCount) throw new Error('Prepare movement broadcasts before accepting connections');
  const previous = [...io._nsps.values()].map(nsp => nsp.adapter);
  class PreparedMovementAdapter extends Base {
    constructor(...args) {
      super(...args);
      this.preparedMovementMetrics = { mode, frames: 0, payloadBytes: 0, textFrames: 0, oneWriteFrames: 0 };
    }
    _encode(packet, options) {
      const encoded = super._encode(packet, options), data = encoded[0];
      if (packet.type === 2 && packet.data?.[0] === 'playerFrame' && encoded.length === 1
        && Buffer.isBuffer(data) && data.length >= 17 && data.readUInt32LE(0) === 0x31414f52) {
        const frame = Sender.frame(data, { readOnly: true, mask: false, rsv1: false, opcode: 2, fin: true });
        // One copy per broadcast replaces per-recipient header allocation and
        // cork/writev work. The shared bytes are immutable for every receiver.
        options.wsPreEncodedFrame = frame;
        this.preparedMovementMetrics.frames++;
        this.preparedMovementMetrics.payloadBytes += data.length;
      }
      if (mode === 'merged' && options.wsPreEncodedFrame?.length === 2) {
        options.wsPreEncodedFrame = [Buffer.concat(options.wsPreEncodedFrame)];
        this.preparedMovementMetrics.oneWriteFrames++;
        if (typeof data === 'string') this.preparedMovementMetrics.textFrames++;
      }
      return encoded;
    }
  }
  io.adapter(PreparedMovementAdapter);
  for (const adapter of previous) adapter.close();
}
module.exports = { prepareMovementBroadcasts };
