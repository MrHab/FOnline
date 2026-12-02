'use strict';
const assert=require('node:assert/strict');
const {phasedInterval,createPeriodicTaskQueue}=require('../src/server/phased-interval');
let now=0,id=0;const timers=new Map();
const clock={setTimeout:(fn,ms)=>{const key=++id;timers.set(key,{fn,at:now+ms,period:0});return key;},
  setInterval:(fn,ms)=>{const key=++id;timers.set(key,{fn,at:now+ms,period:ms});return key;},
  clearTimeout:key=>timers.delete(key),clearInterval:key=>timers.delete(key)};
clock.enqueue=createPeriodicTaskQueue({schedule:fn=>clock.setTimeout(fn,0)}).enqueue;
function until(end){for(;;){const next=[...timers].filter(([,t])=>t.at<=end).sort((a,b)=>a[1].at-b[1].at)[0];if(!next)break;
  const [key,t]=next;now=t.at;if(t.period)t.at+=t.period;else timers.delete(key);t.fn();}now=end;}
const events=[];const jobs=[650,850,1450,2750].map(phase=>phasedInterval(()=>events.push({phase,at:now}),5000,phase,clock));
until(5000);assert.equal(events.length,0);
until(17750);assert.deepEqual(events.map(e=>e.at),[5650,5850,6450,7750,10650,10850,11450,12750,15650,15850,16450,17750]);
for(const phase of [650,850,1450,2750]){const times=events.filter(e=>e.phase===phase).map(e=>e.at);assert.equal(times[1]-times[0],5000);}
jobs.forEach(job=>job.clear());until(30000);assert.equal(events.length,12);
const cancelled=phasedInterval(()=>assert.fail('Cancelled first run executed'),1000,200,clock);cancelled.clear();until(32000);
assert.throws(()=>phasedInterval(()=>{},0,1),TypeError);
assert.throws(()=>phasedInterval(()=>{},1000,NaN),TypeError);
const turns=[],ready=[],queue=createPeriodicTaskQueue({schedule:fn=>ready.push(fn)});
const first=()=>turns.push('first'),second=()=>turns.push('second');
queue.enqueue(first);queue.enqueue(second);queue.enqueue(second);
assert.equal(ready.length,1);ready.shift()();assert.deepEqual(turns,['first']);
turns.push('socket I/O');ready.shift()();assert.deepEqual(turns,['first','socket I/O','second']);
assert.equal(queue.metrics().completed,2);assert.equal(queue.metrics().coalesced,1);assert.equal(queue.metrics().pending,0);
let queued;
const cancelledQueued=phasedInterval(()=>assert.fail('Cancelled queued world job executed'),1000,0,{...clock,enqueue:fn=>{queued=fn;}});
until(33000);cancelledQueued.clear();queued();
console.log('Phased intervals OK: separate world deadlines, unchanged recurring cadence, cancellation before/after first run and invalid arguments.');
