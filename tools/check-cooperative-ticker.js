'use strict';
const assert = require('node:assert/strict');
const { createCooperativeTicker } = require('../src/server/cooperative-ticker');
(async () => {
  let time=0, running=0, maxRunning=0, scheduled, cancelled=false;
  const deferred=[], events=[], errors=[];
  const ticker=createCooperativeTicker({ intervalMs:50,budgetMs:3,now:()=>time,
    defer: fn=>deferred.push(fn),schedule:fn=>{scheduled=fn;return 9;},cancel:id=>{assert.equal(id,9);cancelled=true;},
    onError:error=>errors.push(error.message),run:async sweep=>{
      running++;maxRunning=Math.max(maxRunning,running);
      for(let i=0;i<5;i++){if(sweep.due())await sweep.pause();events.push(i);time+=2;}
      running--;
    }});
  const pending=scheduled();assert.deepEqual(events,[0,1]);
  await ticker.tick();assert.equal(ticker.metrics().coalesced,1);
  events.push('network');deferred.shift()();await Promise.resolve();
  assert.deepEqual(events,[0,1,'network',2,3]);
  deferred.shift()();await pending;
  assert.deepEqual(events,[0,1,'network',2,3,4]);assert.equal(maxRunning,1);
  assert.equal(ticker.metrics().completed,1);assert.equal(ticker.metrics().yields,2);
  assert.equal(ticker.metrics().failures,0);assert.equal(errors.length,0);
  assert.equal(ticker.metrics().lastExecutionMs,10);assert.equal(ticker.metrics().lastYieldWaitMs,0);
  ticker.close();await ticker.tick();assert(cancelled);assert.equal(ticker.metrics().completed,1);
  const failed=createCooperativeTicker({intervalMs:1,schedule:()=>0,cancel:()=>{},onError:e=>errors.push(e.message),
    run:async()=>{throw new Error('injected');}});
  await failed.tick();assert.equal(failed.metrics().failures,1);assert.equal(failed.metrics().running,false);
  assert.deepEqual(errors,['injected']);failed.close();
  let deadlineClock = 0, resume, finished = false;
  const order = [];
  const bounded = createCooperativeTicker({intervalMs:50,budgetMs:3,yieldDeadlineMs:10,
    now:()=>deadlineClock,schedule:()=>0,cancel:()=>{},defer:fn=>{resume=fn;},
    run:async sweep=>{for(let i=0;i<10;i++){if(sweep.due())await sweep.pause();order.push(i);deadlineClock+=2;}finished=true;}});
  const boundedRun = bounded.tick();
  assert.deepEqual(order,[0,1]); assert.equal(finished,false);
  deadlineClock += 100; order.push('slow network'); resume(); await boundedRun;
  assert.deepEqual(order,[0,1,'slow network',2,3,4,5,6,7,8,9]);
  assert.equal(finished,true);assert.equal(bounded.metrics().yields,1);
  assert.equal(bounded.metrics().deadlineCompletions,1);
  assert.equal(bounded.metrics().lastExecutionMs,20);assert.equal(bounded.metrics().lastYieldWaitMs,100);
  assert.equal(bounded.metrics().maxYieldWaitMs,100);
  assert(bounded.metrics().maxSliceMs>=16, 'The forced completion cost must remain visible');bounded.close();
  console.log('Cooperative ticker OK: yields between complete updates, bounded yielding under stalled I/O, no overlapping sweeps, timer coalescing, close and failure recovery.');
})().catch(error=>{console.error(error);process.exitCode=1;});
