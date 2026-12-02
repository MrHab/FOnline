'use strict';
const parser = require('socket.io-parser');
const { encodePacket, decodePacket } = require('./player-frame-binary');
class Encoder extends parser.Encoder {
  encode(packet) {
    if (packet.type === 2 && packet.nsp === '/' && packet.data?.[0] === 'playerFrame'
      && packet.data[1]?.playersBinary) return [encodePacket(packet.data[1])];
    return super.encode(packet);
  }
}
class Decoder extends parser.Decoder {
  add(packet) {
    if (typeof packet !== 'string' && !this.reconstructor) {
      const buffer = Buffer.from(packet);
      if (buffer.length >= 4 && buffer.readUInt32LE(0) === 0x31414f52) {
        this.emitReserved('decoded', { type: 2, nsp: '/', data: ['playerFrame', decodePacket(buffer)] }); return;
      }
    }
    super.add(packet);
  }
}
module.exports = { ...parser, Encoder, Decoder, serverParser: { ...parser, Encoder } };
