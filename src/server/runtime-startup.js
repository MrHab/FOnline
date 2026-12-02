'use strict';
const { performance } = require('node:perf_hooks');

// Wait until the module initialization stack has unwound. Its large temporary
// JSON strings and Buffers must not survive into the first occupied rooms.
function startRuntime({ warmup, listen, collectGarbage, schedule = setImmediate, memoryUsage = process.memoryUsage }) {
  const metrics = { ready:false, warmupMs:0, gcMs:0, manualGcAvailable:typeof collectGarbage==='function',
    heapBeforeGcBytes:0, heapAfterGcBytes:0 };
  schedule(() => {
    const started = performance.now();
    warmup();
    metrics.warmupMs = Number((performance.now()-started).toFixed(3));
    metrics.heapBeforeGcBytes = memoryUsage().heapUsed;
    const gcStarted = performance.now();
    if (metrics.manualGcAvailable) collectGarbage();
    metrics.gcMs = Number((performance.now()-gcStarted).toFixed(3));
    metrics.heapAfterGcBytes = memoryUsage().heapUsed;
    metrics.ready = true;
    listen();
  });
  return metrics;
}
module.exports = { startRuntime };
