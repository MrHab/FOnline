'use strict';
const { performance } = require('node:perf_hooks');
const {runtimeWorkScheduler}=require('./runtime-work-scheduler');

// Yield only between complete actor/room updates. No second sweep can enter
// while a yielded sweep owns the tick; stale timer signals are coalesced.
function createCooperativeTicker({ run, intervalMs, budgetMs = 3, yieldDeadlineMs = Infinity, deadlineMs=intervalMs,
  workScheduler=runtimeWorkScheduler,onError = console.error,
  now = () => performance.now(), defer, schedule = setInterval, cancel = clearInterval }) {
  let running = false, closed = false, pendingStart=null;
  const stats = { completed: 0, coalesced: 0, failures: 0, yields: 0, deadlineCompletions: 0, lastMs: 0, maxMs: 0, maxSliceMs: 0,
    executionMs: 0, yieldWaitMs: 0, lastExecutionMs: 0, lastYieldWaitMs: 0, maxYieldWaitMs: 0 };
  async function tick() {
    if (closed) return;
    if (running) { stats.coalesced++; return; }
    running = true;
    const started = now(); let sliceAt = started, completionPriority = false, executionMs = 0, yieldWaitMs = 0, pausedAt = null;
    const slice = (at = now()) => { const ms = at - sliceAt; stats.maxSliceMs = Math.max(stats.maxSliceMs, ms); return ms; };
    try {
      await run({ due: () => {
        if (slice() < budgetMs) return false;
        // I/O between slices may itself be congested. Time-sensitive sweeps
        // must eventually finish, rather than extending effect updates forever.
        if (yieldDeadlineMs !== Infinity && now() - started >= yieldDeadlineMs) {
          if (!completionPriority) { completionPriority = true; stats.deadlineCompletions++; }
          return false;
        }
        return true;
      }, pause: () => {
        const at = now(); executionMs += slice(at); pausedAt = at;
        const resume=resolve=>() => {
          const resumed = now(), wait = resumed - at;
          yieldWaitMs += wait; stats.maxYieldWaitMs = Math.max(stats.maxYieldWaitMs, wait);
          stats.yields++; pausedAt = null; sliceAt = resumed; resolve();
        };
        return new Promise(resolve => {
          if(defer)defer(resume(resolve));
          else workScheduler.enqueue(resume(resolve),{deadline:started+deadlineMs,label:'tick-resume'});
        });
      } });
      stats.completed++;
    } catch (error) { stats.failures++; onError(error); }
    finally {
      const finishedAt = now();
      if (pausedAt === null) executionMs += slice(finishedAt); else yieldWaitMs += finishedAt - pausedAt;
      stats.lastExecutionMs = executionMs; stats.lastYieldWaitMs = yieldWaitMs;
      stats.executionMs += executionMs; stats.yieldWaitMs += yieldWaitMs;
      stats.lastMs = finishedAt - started; stats.maxMs = Math.max(stats.maxMs, stats.lastMs); running = false;
    }
  }
  const timer = schedule(() => {
    if(defer)return tick();
    if(closed)return;
    if(running||pendingStart){stats.coalesced++;return;}
    pendingStart=workScheduler.enqueue(()=>{pendingStart=null;tick();},
      {deadline:now()+deadlineMs,label:'tick-start'});
  }, intervalMs);
  return { tick, metrics: () => ({ ...stats, running }), close() {
    closed = true; cancel(timer);if(pendingStart)workScheduler.cancel(pendingStart);pendingStart=null;
  } };
}

module.exports = { createCooperativeTicker };
