'use strict';
// Test preload: /health is a route, never a public file. Fail an actual server
// request if static middleware tries to look it up before serving diagnostics.
const fs = require('node:fs'), path = require('node:path');
const target = path.resolve(__dirname, '../../public/health').toLowerCase();
const api = path.resolve(__dirname, '../../public/api').toLowerCase();
for (const method of ['stat', 'statSync', 'access', 'accessSync']) {
  const original = fs[method];
  fs[method] = function(file, ...args) {
    const resolved = typeof file === 'string' ? path.resolve(file).toLowerCase() : '';
    if (resolved === target || resolved === api || resolved.startsWith(api + path.sep))
      throw new Error('An API/health route attempted a public-file lookup');
    return original.call(this, file, ...args);
  };
}
