'use strict';
const {performance}=require('node:perf_hooks');

function createPeriodicTaskQueue({schedule=setImmediate}={}) {
  const pending=[],known=new Set();
  let scheduled=false,completed=0,coalesced=0,maxTaskMs=0;
  function flush() {
    const task=pending.shift();known.delete(task);
    const started=performance.now();
    try { task(); }
    finally {
      maxTaskMs=Math.max(maxTaskMs,performance.now()-started);completed++;
      // A new check phase lets ready socket I/O run between world jobs.
      if(pending.length)schedule(flush);else scheduled=false;
    }
  }
  return {
    enqueue(task) {
      if(known.has(task)){coalesced++;return;}
      known.add(task);pending.push(task);
      if(!scheduled){scheduled=true;schedule(flush);}
    },
    metrics:()=>({pending:pending.length,completed,coalesced,maxTaskMs:Number(maxTaskMs.toFixed(3))})
  };
}
const housekeeping=createPeriodicTaskQueue();

// Separate periodic housekeeping deadlines so one timers phase cannot run all
// expensive world jobs before returning to socket I/O.
function phasedInterval(task, periodMs, phaseMs, clock = {}) {
  const period = Number(periodMs);
  if (typeof task !== 'function' || !Number.isFinite(period) || period < 1 || !Number.isFinite(Number(phaseMs)))
    throw new TypeError('A task, positive period and finite phase are required');
  const phase = Math.min(period-1,Math.max(0,Number(phaseMs)));
  const timeout = clock.setTimeout || setTimeout, interval = clock.setInterval || setInterval;
  const stopTimeout = clock.clearTimeout || clearTimeout, stopInterval = clock.clearInterval || clearInterval;
  const enqueue = clock.enqueue || housekeeping.enqueue;
  let repeated = null, stopped = false, unreferenced = false;
  const run = () => { if(!stopped)task(); };
  const first = timeout(() => {
    if (stopped) return;
    repeated = interval(()=>enqueue(run),period);
    if (unreferenced) repeated.unref?.();
    enqueue(run);
  },period+phase);
  return {
    clear() { stopped=true; stopTimeout(first); if(repeated!==null) stopInterval(repeated); },
    unref() { unreferenced=true; first.unref?.(); repeated?.unref?.(); return this; }
  };
}
module.exports = { phasedInterval, createPeriodicTaskQueue, housekeepingMetrics:housekeeping.metrics };
