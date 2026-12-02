'use strict';
const crypto = require('node:crypto');
const net = require('node:net');
const PREFIX = 'x-roa-private-';

function publicHeaders(headers) {
  return Object.fromEntries(Object.entries(headers).filter(([key]) => !key.toLowerCase().startsWith(PREFIX)));
}
function proxyHeaders(req, secret) {
  return { ...publicHeaders(req.headers),
    [PREFIX + 'token']: secret,
    [PREFIX + 'address']: req.socket.remoteAddress,
    [PREFIX + 'port']: String(req.socket.remotePort || 0) };
}
function privateHttpHandler(app, secret) {
  const wanted = Buffer.from(secret);
  return (req, res) => {
    const supplied = Buffer.from(String(req.headers[PREFIX + 'token'] || ''));
    const address = req.headers[PREFIX + 'address'];
    if (supplied.length !== wanted.length || !crypto.timingSafeEqual(supplied, wanted)
      || !['127.0.0.1', '::ffff:127.0.0.1', '::1'].includes(req.socket.remoteAddress)
      || typeof address !== 'string' || !net.isIP(address)) {
      res.writeHead(403); res.end(); return;
    }
    const remotePort = Number(req.headers[PREFIX + 'port']) || 0;
    // A per-request view: never mutate a keep-alive socket shared by different
    // external clients. Express trust-proxy and DEV access see the real peer.
    const rawSocket = req.socket;
    const socket = new Proxy(rawSocket, { get(target, key) {
      if (key === 'remoteAddress') return address;
      if (key === 'remotePort') return remotePort;
      const value = Reflect.get(target, key, target);
      return typeof value === 'function' ? value.bind(target) : value;
    } });
    Object.defineProperty(req, 'socket', { value: socket, configurable: true, writable: true });
    Object.defineProperty(req, 'connection', { value: socket, configurable: true, writable: true });
    req.headers = publicHeaders(req.headers);
    req.rawHeaders = req.rawHeaders.flatMap((value, i, rows) => i % 2 === 0 && !value.toLowerCase().startsWith(PREFIX) ? [value, rows[i+1]] : []);
    app(req, res);
  };
}
module.exports = { privateHttpHandler, proxyHeaders, publicHeaders };
